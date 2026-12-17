using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using LibreHardwareMonitor.Hardware;
using SpectraDock.Interop;

namespace SpectraDock.Services
{
    public class SensorData
    {
        public double? CpuTemp { get; set; }
        public double? CpuLoad { get; set; }
        public double? CpuClockGhz { get; set; }
        public double? GpuTemp { get; set; }
        public double? GpuLoad { get; set; }
        public double? RamLoad { get; set; }
        public double? RamUsedGb { get; set; }
        public double? RamTotalGb { get; set; }
        public double? RamTemp { get; set; }
        public string CpuName { get; set; }
        public string GpuName { get; set; }
        /// <summary>True when there's a CPU but no temperature because the PawnIO driver isn't installed.</summary>
        public bool CpuNeedsPawnIo { get; set; }
        /// <summary>Where the CPU temperature came from when the processor's own sensor couldn't be read:
        /// "motherboard" (the board's CPU sensor) or "acpi" (Windows' thermal zone, an estimate). Null for the CPU's own.</summary>
        public string CpuTempSource { get; set; }
    }

    /// <summary>Runs in the elevated helper process (SpectraDock.exe --sensors).</summary>
    public static class SensorHost
    {
        public const string PipeName = "NexusDockSensors";

        private class UpdateVisitor : IVisitor
        {
            public void VisitComputer(IComputer computer)
            {
                // The motherboard is used only for fallback CPU temperature.
                foreach (var h in computer.Hardware)
                    if (h.HardwareType != HardwareType.Motherboard) h.Accept(this);
            }
            public void VisitHardware(IHardware hardware)
            {
                hardware.Update();
                foreach (IHardware sub in hardware.SubHardware) sub.Accept(this);
            }
            public void VisitSensor(ISensor sensor) { }
            public void VisitParameter(IParameter parameter) { }
        }

        public static int Run()
        {
            using var quit = QuitSignal.Listen(() => _quitAsked = true, reset: false);
            Log.Info("Sensor helper starting");
            UpdateService.RememberExe();
            // Already running as admin: set up the sign-in task now, so this PC never asks for admin again.
            try
            {
                if (!StartupService.SensorTaskIsOurs())
                    Log.Info("Sensor sign-in task set to this copy: " + (StartupService.InstallSensorTask() == 0 ? "yes" : "failed"));
            }
            catch (Exception ex) { Log.Error("Sensor task", ex); }
            Computer computer = OpenComputer();
            DateTime lastTrim = DateTime.Now;
            bool firstReport = true;
            bool pawnAtOpen = PawnIoInstalled();
            bool logged = false;
            DateTime lastPawnCheck = DateTime.Now;

            var visitor = new UpdateVisitor();
            DateTime lastDockSeen = DateTime.Now;

            while (true)
            {
                NamedPipeServerStream server = null;
                try
                {
                    var security = new PipeSecurity();
                    security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                        PipeAccessRights.ReadWrite, AccessControlType.Allow));
                    var me = WindowsIdentity.GetCurrent().User;
                    if (me != null)
                        security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, AccessControlType.Allow));

                    server = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous, 0, 0, security);

                    // Wait for the dock, but give up (and exit) when no dock has been running for a while.
                    var wait = server.WaitForConnectionAsync();
                    while (!wait.Wait(2000))
                    {
                        if (_quitAsked)
                        {
                            Log.Info("Sensor helper exiting: asked by the installer");
                            computer.Close();
                            return 0;
                        }
                        if (UpdateService.ExeReplaced())
                        {
                            Log.Info("Sensor helper exiting: SpectraDock was updated");
                            computer.Close();
                            return 0;
                        }
                        if (DockIsRunning()) lastDockSeen = DateTime.Now;
                        else
                        {
                            TaskbarService.RestoreFromLockFile();
                            if ((DateTime.Now - lastDockSeen).TotalSeconds > 60)
                            {
                                Log.Info("Sensor helper exiting: no dock running");
                                computer.Close();
                                return 0;
                            }
                        }
                    }

                    using var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
                    while (server.IsConnected && !UpdateService.ExeReplaced() && !_quitAsked)
                    {
                        computer.Accept(visitor);
                        var data = Read(computer, visitor);
                        if (!logged) { logged = true; LogInventory(computer, data, pawnAtOpen); }
                        writer.WriteLine(JsonSerializer.Serialize(data));
                        Thread.Sleep(1000);

                        // New sensors can appear later (a GPU waking up), so switch history off again now and then.
                        // If memory still climbs past a sane size, start the sensor library over.
                        if ((DateTime.Now - lastTrim).TotalMinutes >= 10)
                        {
                            lastTrim = DateTime.Now;
                            NoHistory(computer);
                            TrimAndReport(ref firstReport);
                            using var self = System.Diagnostics.Process.GetCurrentProcess();
                            if (self.PrivateMemorySize64 > 220L * 1048576)
                            {
                                Log.Info($"Sensor helper at {self.PrivateMemorySize64 / 1048576} MB; reopening sensors");
                                try { computer.Close(); } catch { }
                                computer = OpenComputer();
                                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                            }
                        }

                        // PawnIO was just installed: reopen the sensors so the CPU temperature appears without a restart.
                        if (!pawnAtOpen && (DateTime.Now - lastPawnCheck).TotalSeconds > 10)
                        {
                            lastPawnCheck = DateTime.Now;
                            if (PawnIoInstalled())
                            {
                                Log.Info("PawnIO is now installed; reopening sensors");
                                try { computer.Close(); } catch { }
                                computer = OpenComputer();
                                pawnAtOpen = true;
                                logged = false;
                            }
                        }
                    }
                }
                catch (IOException) { /* dock disconnected */ }
                catch (Exception ex) { Log.Error("Sensor helper loop", ex); Thread.Sleep(2000); }
                finally { try { server?.Dispose(); } catch { } }

                if (!DockIsRunning()) TaskbarService.RestoreFromLockFile();
            }
        }

        private static volatile bool _quitAsked;
        public const string DockMutexName = "Local\\NexusDock_Dock";

        /// <summary>Every 10 minutes: memory before and after a full clean-up of the helper's own data, so the log
        /// shows how much of its size is reclaimable garbage and how much is the hardware libraries themselves.</summary>
        private static void TrimAndReport(ref bool first)
        {
            try
            {
                static long Private() { using var p = System.Diagnostics.Process.GetCurrentProcess(); return p.PrivateMemorySize64 / 1048576; }
                long before = Private();
                long heapBefore = GC.GetGCMemoryInfo().HeapSizeBytes / 1048576;
                long committedBefore = GC.GetGCMemoryInfo().TotalCommittedBytes / 1048576;
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                GC.WaitForPendingFinalizers();
                long after = Private();
                var info = GC.GetGCMemoryInfo();
                Log.Info($"Helper memory: {before} MB -> {after} MB after clean-up (.NET heap {heapBefore} -> {info.HeapSizeBytes / 1048576} MB, " +
                         $"committed {committedBefore} -> {info.TotalCommittedBytes / 1048576} MB)");
                if (first) { first = false; Log.LogMemoryBreakdown(); }
            }
            catch (Exception ex) { Log.Error("Helper memory report", ex); }
        }

        private static Computer OpenComputer()
        {
            // The motherboard too: its own CPU sensor is the backup on processors the library can't read directly.
            var c = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true, IsMotherboardEnabled = true };
            try { c.Open(); }
            catch (Exception ex) { Log.Error("LibreHardwareMonitor failed to open", ex); }
            NoHistory(c);
            return c;
        }

        /// <summary>LibreHardwareMonitor keeps a history of every reading (a day's worth by default) for every sensor,
        /// for its own graphs. The dock only needs the current value, so turn that history off: it was the helper's
        /// slow memory climb.</summary>
        private static void NoHistory(Computer c)
        {
            try
            {
                foreach (var h in c.Hardware)
                    foreach (var s in AllSensors(h))
                    {
                        s.ValuesTimeWindow = TimeSpan.Zero;
                        s.ResetMin(); s.ResetMax();
                    }
            }
            catch (Exception ex) { Log.Error("Sensor history", ex); }
        }

        /// <summary>LibreHardwareMonitor reads CPU temperatures through the PawnIO driver (Windows now blocks the
        /// old WinRing0 driver). It's a separate install; this checks whether its driver service exists.</summary>
        public static bool PawnIoInstalled()
        {
            try
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
                return k != null;
            }
            catch { return false; }
        }

        /// <summary>One line per device with its temperature sensors, so a missing reading can be traced from the log.</summary>
        private static void LogInventory(Computer computer, SensorData d, bool pawn)
        {
            try
            {
                Log.Info($"Sensors: PawnIO {(pawn ? "installed" : "not installed")}; CPU {d.CpuName ?? "none"} {Fmt(d.CpuTemp)}, GPU {d.GpuName ?? "none"} {Fmt(d.GpuTemp)}, RAM {Fmt(d.RamTemp)}");
                foreach (var h in computer.Hardware)
                {
                    var temps = AllSensors(h).Where(s => s.SensorType == SensorType.Temperature)
                        .Select(s => $"{s.Name}={(s.Value.HasValue ? s.Value.Value.ToString("0.#") : "null")}").ToList();
                    if (temps.Count > 0) Log.Info($"  {h.HardwareType} {h.Name}: {string.Join(", ", temps.Take(12))}");
                }
            }
            catch (Exception ex) { Log.Error("Sensor inventory", ex); }
        }

        private static string Fmt(double? t) => t.HasValue ? $"{t:0}°C" : "no reading";

        /// <summary>A believable temperature: without its driver LibreHardwareMonitor can report 0.</summary>
        /// <summary>A memory stick's actual temperature, not the limits it also reports (High Limit 55, Critical 85…).</summary>
        private static bool DimmTemp(ISensor s) => Real(s)
            && s.Name.IndexOf("Limit", StringComparison.OrdinalIgnoreCase) < 0
            && s.Name.IndexOf("Resolution", StringComparison.OrdinalIgnoreCase) < 0;

        /// <summary>Graphics card first: NVIDIA, then AMD Radeon RX/Pro cards, then CPU-built-in graphics.</summary>
        private static int GpuRank(IHardware h)
        {
            string n = h.Name ?? "";
            bool builtIn = n.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase)
                || n.Equals("AMD Radeon Graphics", StringComparison.OrdinalIgnoreCase)
                || n.Contains("Vega", StringComparison.OrdinalIgnoreCase) && !n.Contains("RX", StringComparison.Ordinal);
            return h.HardwareType switch
            {
                HardwareType.GpuNvidia => 3,
                HardwareType.GpuAmd => builtIn ? 1 : 2,
                _ => n.Contains("Arc", StringComparison.OrdinalIgnoreCase) ? 2 : 0
            };
        }

        private static bool Real(ISensor s) => s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value > 1 && s.Value < 150;

        private static bool DockIsRunning()
        {
            try
            {
                if (Mutex.TryOpenExisting(DockMutexName, out Mutex m)) { m.Dispose(); return true; }
                return false;
            }
            catch (UnauthorizedAccessException) { return true; }
            catch { return false; }
        }

        private static SensorData Read(Computer computer, UpdateVisitor visitor)
        {
            var d = new SensorData();
            IHardware cpu = null, gpu = null, mem = null;
            foreach (var h in computer.Hardware)
            {
                switch (h.HardwareType)
                {
                    case HardwareType.Cpu: cpu ??= h; break;
                    case HardwareType.GpuNvidia:
                    case HardwareType.GpuAmd:
                    case HardwareType.GpuIntel:
                        // Prefer the graphics card over the graphics built into the CPU (e.g. an RTX 5080 over a Ryzen's "Radeon(TM) Graphics").
                        if (gpu == null || GpuRank(h) > GpuRank(gpu)) gpu = h; break;
                    case HardwareType.Memory: mem ??= h; break;
                }
            }

            if (cpu != null)
            {
                d.CpuName = cpu.Name;
                var temps = AllSensors(cpu).Where(Real).ToList();
                var pick = temps.FirstOrDefault(s => s.Name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase))
                        ?? temps.FirstOrDefault(s => s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase))
                        ?? temps.FirstOrDefault(s => s.Name.Contains("Core Average", StringComparison.OrdinalIgnoreCase))
                        ?? temps.OrderByDescending(s => s.Value).FirstOrDefault();
                d.CpuTemp = pick?.Value;
                d.CpuNeedsPawnIo = d.CpuTemp == null && !PawnIoInstalled();
                if (d.CpuTemp == null) BackupCpuTemp(computer, d, visitor);
                d.CpuLoad = AllSensors(cpu).FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "CPU Total")?.Value;
                var clocks = AllSensors(cpu).Where(s => s.SensorType == SensorType.Clock && s.Name.StartsWith("Core #") && s.Value > 0).ToList();
                if (clocks.Count > 0) d.CpuClockGhz = clocks.Average(s => s.Value.Value) / 1000.0;
            }

            if (gpu != null)
            {
                d.GpuName = gpu.Name;
                var temps = AllSensors(gpu).Where(Real).ToList();
                d.GpuTemp = (temps.FirstOrDefault(s => s.Name == "GPU Core") ?? temps.FirstOrDefault())?.Value;
                d.GpuLoad = AllSensors(gpu).FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "GPU Core")?.Value;
            }

            if (mem != null)
            {
                var all = AllSensors(mem).ToList();
                d.RamLoad = all.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "Memory")?.Value;
                double? used = all.FirstOrDefault(s => s.SensorType == SensorType.Data && s.Name == "Memory Used")?.Value;
                double? avail = all.FirstOrDefault(s => s.SensorType == SensorType.Data && s.Name == "Memory Available")?.Value;
                d.RamUsedGb = used;
                if (used.HasValue && avail.HasValue) d.RamTotalGb = used + avail;
                // DIMM temperature sensors only exist on modules with a thermal sensor (most DDR5).
                var dimm = all.Where(DimmTemp).ToList();
                if (dimm.Count > 0) d.RamTemp = dimm.Max(s => s.Value.Value);
            }
            // Some LHM versions expose DIMMs as separate memory devices.
            if (d.RamTemp == null)
            {
                var dimmTemps = computer.Hardware.Where(h => h.HardwareType == HardwareType.Memory)
                    .SelectMany(h => AllSensors(h)).Where(DimmTemp).ToList();
                if (dimmTemps.Count > 0) d.RamTemp = dimmTemps.Max(s => s.Value.Value);
            }
            return d;
        }

        private static DateTime _acpiAt = DateTime.MinValue;
        private static double? _acpiTemp;

        /// <summary>When the processor's own sensor can't be read (an unsupported or very new CPU, or no PawnIO yet):
        /// first the motherboard's CPU sensor, then Windows' ACPI thermal zone, which is a rougher estimate.</summary>
        private static void BackupCpuTemp(Computer computer, SensorData d, UpdateVisitor visitor)
        {
            try
            {
                foreach (var h in computer.Hardware)
                    if (h.HardwareType == HardwareType.Motherboard) h.Accept(visitor);
                var board = computer.Hardware.Where(h => h.HardwareType == HardwareType.Motherboard)
                    .SelectMany(AllSensors).Where(Real).ToList();
                var cpuSensor = board.FirstOrDefault(s => s.Name.Equals("CPU", StringComparison.OrdinalIgnoreCase))
                    ?? board.FirstOrDefault(s => s.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase) && !s.Name.Contains("VRM", StringComparison.OrdinalIgnoreCase));
                if (cpuSensor != null) { d.CpuTemp = cpuSensor.Value; d.CpuTempSource = "motherboard"; return; }
            }
            catch (Exception ex) { Log.Error("Motherboard CPU sensor", ex); }

            // ACPI thermal zone (asked every 5 seconds: it's a WMI query).
            if ((DateTime.Now - _acpiAt).TotalSeconds >= 5)
            {
                _acpiAt = DateTime.Now;
                _acpiTemp = null;
                try
                {
                    using var q = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
                    foreach (System.Management.ManagementObject o in q.Get())
                    {
                        double c = Convert.ToDouble(o["CurrentTemperature"]) / 10.0 - 273.15;
                        if (c > 15 && c < 115 && (_acpiTemp == null || c > _acpiTemp)) _acpiTemp = c;
                    }
                }
                catch { /* not every PC has a thermal zone */ }
            }
            if (_acpiTemp.HasValue) { d.CpuTemp = Math.Round(_acpiTemp.Value, 1); d.CpuTempSource = "acpi"; }
        }

        private static System.Collections.Generic.IEnumerable<ISensor> AllSensors(IHardware h)
        {
            foreach (var s in h.Sensors) yield return s;
            foreach (var sub in h.SubHardware)
                foreach (var s in AllSensors(sub)) yield return s;
        }
    }

    /// <summary>Runs in the dock: starts the helper and reads its data, falling back to RAM-only stats.</summary>
    public sealed class SensorClient : IDisposable
    {
        public event Action<SensorData> Updated;
        public bool HelperConnected { get; private set; }
        public string HelperStatus { get; private set; } = "Starting sensors…";
        private volatile bool _stop;
        private Thread _thread;

        public void Start()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "SensorClient" };
            _thread.Start();
        }

        public static void LaunchHelper()
        {
            string exe = Environment.ProcessPath;
            try
            {
                // Preferred: the scheduled task (no UAC prompt). If it starts a different copy (an old portable one,
                // before installing), ask for admin once instead: this copy's helper then points the task at itself.
                if (!StartupService.SensorTaskIsOurs()) throw new InvalidOperationException("The sign-in task starts another copy: " + (StartupService.SensorTaskTarget() ?? "none"));
                var task = Process.Start(new ProcessStartInfo("schtasks.exe", "/run /tn \"NexusDockSensors\"")
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
                task.WaitForExit(5000);
                if (task.ExitCode == 0) { Log.Info("Sensor helper started via scheduled task"); return; }
            }
            catch (Exception ex) { Log.Info("Sensor helper: " + ex.Message); }

            try
            {
                Process.Start(new ProcessStartInfo(exe, "--sensors") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                Log.Info("Sensor helper started with UAC prompt");
            }
            catch (Win32Exception) { Log.Info("User declined the sensor helper UAC prompt"); }
            catch (Exception ex) { Log.Error("Could not start sensor helper", ex); }
        }

        private void Loop()
        {
            bool launched = false;
            while (!_stop)
            {
                try
                {
                    using var pipe = new NamedPipeClientStream(".", SensorHost.PipeName, PipeDirection.In);
                    try { pipe.Connect(1500); }
                    catch (TimeoutException)
                    {
                        if (!launched) { launched = true; LaunchHelper(); }
                        HelperConnected = false;
                        HelperStatus = "Temperatures need the admin sensor helper (Settings > Startup)";
                        Publish(Fallback());
                        continue;
                    }

                    HelperConnected = true;
                    HelperStatus = "Sensors connected";
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    string line;
                    while (!_stop && (line = reader.ReadLine()) != null)
                    {
                        var d = JsonSerializer.Deserialize<SensorData>(line);
                        if (d != null)
                        {
                            if (d.RamLoad == null) MergeRam(d);
                            Publish(d);
                        }
                    }
                }
                catch (Exception ex) { Log.Error("Sensor client", ex); Thread.Sleep(1000); }
                HelperConnected = false;
            }
        }

        private static SensorData Fallback()
        {
            var d = new SensorData();
            MergeRam(d);
            return d;
        }

        private static void MergeRam(SensorData d)
        {
            var m = new Native.MEMORYSTATUSEX();
            if (Native.GlobalMemoryStatusEx(m))
            {
                d.RamLoad = m.dwMemoryLoad;
                d.RamTotalGb = m.ullTotalPhys / 1073741824.0;
                d.RamUsedGb = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
            }
        }

        private void Publish(SensorData d)
        {
            try { Updated?.Invoke(d); } catch (Exception ex) { Log.Error("Sensor update handler", ex); }
        }

        public void Dispose() => _stop = true;
    }
}
