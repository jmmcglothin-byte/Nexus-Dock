using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

namespace SpectraDock.Services
{
    /// <summary>
    /// Installs the temperature helper as a Windows service under Program Files, where only administrators can
    /// change it. The dock itself stays in the user's folder and never runs elevated.
    ///
    /// A service is used rather than a sign-in task because a task running as the user inherits the user's
    /// environment, and variables such as TEMP decide where a single-file .NET program loads libraries from.
    /// The service has its own environment, set here, pointing at a protected folder.
    /// </summary>
    internal static class HelperInstall
    {
        public const string ServiceName = "SpectraDockSensors";
        /// <summary>Raise this when the helper itself changes. The dock then asks for approval once to update it.</summary>
        public const int HelperVersion = 2;
        public const int Ok = 0, Failed = 1, NeedsAdmin = 5, NotPackaged = 6, Declined = 1223;

        private const string OldTask = "NexusDockSensors";
        private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\" + ServiceName;
        // System and administrators: full control. Signed-in users: query and start only.
        private const string Access = "D:(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPLORC;;;IU)";

        public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SpectraDock");
        public static string Folder => Path.Combine(Root, "Helper");
        private static string Exe => Path.Combine(Folder, "SpectraDock.exe");
        private static string Runtime => Path.Combine(Folder, "runtime");

        /// <summary>True for the published single-file exe. A plain build has loose files beside it and can't be installed.</summary>
        public static bool Packaged
        {
#pragma warning disable IL3000 // an empty location is exactly what identifies a single-file build
            get => string.IsNullOrEmpty(typeof(HelperInstall).Assembly.Location);
#pragma warning restore IL3000
        }

        public static bool Installed => Version() != null;
        public static bool Current => Version() >= HelperVersion;

        private static int? Version()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(ServiceKey + @"\Parameters");
                return key?.GetValue("HelperVersion") as int?;
            }
            catch { return null; }
        }

        public static bool Elevated()
        {
            using var me = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);
        }

        /// <summary>In the dock: asks Windows for approval once, then installs. Returns one of the codes above.</summary>
        public static int RequestInstall()
        {
            if (!Packaged) return NotPackaged;
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--install-helper")
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                return p.WaitForExit(90000) ? p.ExitCode : Failed;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return Declined; }
            catch (Exception ex) { Log.Error("Request helper install", ex); return Failed; }
        }

        /// <summary>In the dock: starts the installed service. Signed-in users are allowed to.</summary>
        public static bool Start()
        {
            int code = Sc("start", ServiceName);
            if (code is 0 or 1056) return true; // 1056: already running
            Log.Info("Sensor service did not start, code " + code);
            return false;
        }

        /// <summary>Runs elevated.</summary>
        public static int Install()
        {
            if (!Elevated()) return NeedsAdmin;
            if (!Packaged) { Log.Info("Sensor helper not installed: this is a development build. Use dotnet publish."); return NotPackaged; }
            using var one = new Mutex(false, @"Local\SpectraDock_HelperInstall");
            bool owned = false;
            try
            {
                try { owned = one.WaitOne(60000); } catch (AbandonedMutexException) { owned = true; }
                if (!owned) return Failed;

                Directory.CreateDirectory(Runtime);
                Sc("stop", ServiceName);
                string staged = Exe + ".new";
                File.Copy(Environment.ProcessPath, staged, true);
                Retry(() => File.Move(staged, Exe, true));

                string command = "\"" + Exe + "\" --sensor-service";
                int code = Sc("create", ServiceName, "binPath=", command, "start=", "demand", "DisplayName=", "SpectraDock sensor and network helper");
                if (code == 1073) // already exists
                    code = Sc("config", ServiceName, "binPath=", command, "start=", "demand", "obj=", "LocalSystem");
                if (code != 0) throw new InvalidOperationException("The service could not be registered, code " + code);
                code = Sc("sdset", ServiceName, Access);
                if (code != 0) throw new InvalidOperationException("Service permissions could not be set, code " + code);
                Sc("description", ServiceName, "Reads hardware temperatures and network timing for SpectraDock. Starts with the dock and stops after it closes.");

                using (var key = Registry.LocalMachine.OpenSubKey(ServiceKey, true))
                {
                    key.SetValue("Environment", new[] { "DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + Runtime, "DOTNET_EnableDiagnostics=0" }, RegistryValueKind.MultiString);
                    using var parameters = key.CreateSubKey("Parameters");
                    parameters.SetValue("HelperVersion", HelperVersion, RegistryValueKind.DWord);
                }
                RemoveOldTask();
                Log.Info("Sensor helper installed in " + Folder);
                return Start() ? Ok : Failed;
            }
            catch (Exception ex) { Log.Error("Sensor helper install", ex); return Failed; }
            finally { if (owned) one.ReleaseMutex(); }
        }

        /// <summary>Runs elevated, from the uninstaller.</summary>
        public static int Remove()
        {
            if (!Elevated()) return NeedsAdmin;
            try
            {
                RemoveOldTask();
                Sc("stop", ServiceName);
                int code = Sc("delete", ServiceName);
                if (code is not (0 or 1060)) Log.Info("Sensor service removal returned " + code); // 1060: not installed
                Retry(() => { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); });
                if (Directory.Exists(Root) && Directory.GetFileSystemEntries(Root).Length == 0) Directory.Delete(Root);
                return Ok;
            }
            catch (Exception ex) { Log.Error("Sensor helper removal", ex); return Failed; }
        }

        /// <summary>Runs elevated. The old task started a program any of the user's software could replace.</summary>
        public static int RemoveOldTask()
        {
            if (!StartupService.OldSensorTaskExists()) return Ok;
            int code = Run("schtasks.exe", "/delete", "/f", "/tn", OldTask);
            Log.Info(code == 0 ? "Old sensor sign-in task removed" : "Old sensor sign-in task could not be removed, code " + code);
            return code == 0 ? Ok : Failed;
        }

        // The service needs a moment to let go of its files after a stop request.
        private static void Retry(Action change)
        {
            for (int i = 0; ; i++)
            {
                try { change(); return; }
                catch (Exception ex) when (i < 40 && ex is (IOException or UnauthorizedAccessException)) { Thread.Sleep(500); }
            }
        }

        private static int Sc(params string[] args) => Run("sc.exe", args);

        /// <summary>Runs a Windows tool by its full path, so a program with the same name elsewhere is never used.</summary>
        internal static int Run(string tool, params string[] args)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool))
            { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var p = Process.Start(info);
            if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } return -1; }
            return p.ExitCode;
        }
    }
}
