using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SpectraDock.NetworkIntelligence;

internal record Flow(int Pid, string Local, string Remote, uint Count = 0, uint Sum = 0, long? Bytes = null)
{
    public bool Tcp => Remote != null;
    public string Key => $"{Pid}/{Local}/{Remote}";
}
internal record Activity(string App, int Pid, string Profile, string Details, string Competition,
    string FlowKey = "", double? Rtt = null, int Tcp = 0, int Udp = 0, UdpWindow Datagram = null, string Discovery = "");
internal record RunningApplication(string Name, int Processes, int Tcp, int Udp)
{
    public override string ToString() => Name + (Processes > 1 ? $"  ({Processes})" : "") +
        (Tcp + Udp == 0 ? "     Running" : $"     TCP {Tcp}   UDP {Udp}");
}

internal sealed class WindowsActivity
{
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int type, int reserved);
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool sort, int family, int type, int reserved);
    [DllImport("iphlpapi.dll")]
    static extern uint GetPerTcpConnectionEStats(IntPtr row, int type, [Out] byte[] rw, uint version, uint length,
        IntPtr ros, uint rv, uint rl, [Out] byte[] rod, uint dv, uint dl);

    [DllImport("iphlpapi.dll")]
    static extern uint GetPerTcp6ConnectionEStats(IntPtr row, int type, [Out] byte[] rw, uint version, uint length,
        IntPtr ros, uint rv, uint rl, [Out] byte[] rod, uint dv, uint dl);
    [DllImport("iphlpapi.dll")]
    static extern uint SetPerTcpConnectionEStats(IntPtr row, int type, byte[] rw, uint version, uint size, uint offset);
    [DllImport("iphlpapi.dll")]
    static extern uint SetPerTcp6ConnectionEStats(IntPtr row, int type, byte[] rw, uint version, uint size, uint offset);

    // The IPv6 owner table puts State last, MIB_TCP6ROW puts it first.
    static byte[] Stats(IntPtr row, bool v6, int type, int length, TcpCounters counters, string key)
    {
        var enabled = new byte[1];
        var data = new byte[length];
        uint code = v6 ? GetPerTcp6ConnectionEStats(row,type,enabled,0,1,IntPtr.Zero,0,0,data,0,(uint)length) :
            GetPerTcpConnectionEStats(row,type,enabled,0,1,IntPtr.Zero,0,0,data,0,(uint)length);
        if (type == 3 && counters != null)
        {
            counters.Visit(key, code, enabled[0] != 0, value =>
                v6 ? SetPerTcp6ConnectionEStats(row,3,new[]{value},0,1,0) :
                    SetPerTcpConnectionEStats(row,3,new[]{value},0,1,0));
        }
        return code == 0 && enabled[0] != 0 ? data : null;
    }

    internal sealed class TcpCounters : IDisposable
    {
        public readonly int Pid;
        public Flow[] Snapshot { get; private set; } = Array.Empty<Flow>();
        readonly HashSet<string> owned = new();
        readonly HashSet<string> seen = new();
        bool closing;
        int available;
        uint error;
        public TcpCounters(int pid) => Pid = pid;
        internal void Visit(string key, uint code, bool enabled, Func<byte,uint> change)
        {
            seen.Add(key);
            if (code != 0) { error = code; return; }
            if (enabled) available++;
            if (closing ? !owned.Contains(key) || !enabled : enabled || owned.Count >= 64) return;
            uint result = change(closing ? (byte)0 : (byte)1);
            if (result != 0) error = result;
            else if (!closing) owned.Add(key);
        }
        public string Scan()
        {
            seen.Clear(); available = 0; error = 0;
            Snapshot = Read(true,false,true,this).Concat(Read(true,true,true,this))
                .Where(f=>f.Count>0).Take(64).ToArray();
            owned.IntersectWith(seen);
            return $"TCP path counters   {available}/{seen.Count} readable   {owned.Count} enabled by SNI" +
                (error == 0 ? "" : $"   Windows error {error}");
        }
        public void Dispose() { closing = true; if (owned.Count > 0) Scan(); }
    }

    static string Endpoint(IntPtr row, int offset, bool v6)
    {
        var bytes = new byte[v6 ? 16 : 4];
        Marshal.Copy(row + offset, bytes, 0, bytes.Length);
        var address = v6 ? new IPAddress(bytes, (uint)Marshal.ReadInt32(row, offset + 16)) : new IPAddress(bytes);
        int port = (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(row, offset + (v6 ? 20 : 4)));
        return new IPEndPoint(address, port).ToString();
    }

    internal static List<Flow> Read(bool tcp, bool v6, bool statistics = true, TcpCounters counters = null)
    {
        int size = 0, family = v6 ? 23 : 2;
        uint Query(IntPtr p) => tcp ? GetExtendedTcpTable(p, ref size, false, family, 5, 0)
            : GetExtendedUdpTable(p, ref size, false, family, 1, 0);
        var flows = new List<Flow>();
        if (Query(IntPtr.Zero) != 122 || size < 4 || size > 16777216)
        {
            if (counters != null) throw new InvalidOperationException("TCP owner table unavailable");
            return flows;
        }
        size += 65536;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            int stride = tcp ? (v6 ? 56 : 24) : (v6 ? 28 : 12);
            if (Query(buffer) != 0)
            {
                if (counters != null) throw new InvalidOperationException("TCP owner table changed");
                return flows;
            }
            int count = Math.Min(Marshal.ReadInt32(buffer), (size - 4) / stride);
            for (int i = 0; i < count; i++)
            {
                var row = buffer + 4 + i * stride;
                if (tcp && Marshal.ReadInt32(row, v6 ? 48 : 0) != 5) continue;
                int pid = Marshal.ReadInt32(row, stride - 4);
                if (counters != null && counters.Pid != pid) continue;
                string local = Endpoint(row, tcp && !v6 ? 4 : 0, v6);
                string remote = tcp ? Endpoint(row, v6 ? 24 : 12, v6) : null;
                byte[] path = null, data = null;
                if (statistics && tcp && (flows.Count < 512 || counters != null))
                {
                    var native = row;
                    try
                    {
                        if (v6)
                        {
                            native = Marshal.AllocHGlobal(52);
                            Marshal.WriteInt32(native, 5);
                            for (int k = 0; k < 48; k += 4)
                                Marshal.WriteInt32(native, k + 4, Marshal.ReadInt32(row,k));
                        }
                        path = Stats(native,v6,3,160,counters,counters == null ? null : local + "/" + remote);
                        if (counters == null) data = Stats(native,v6,1,96,null,null);
                    }
                    finally { if (native != row) Marshal.FreeHGlobal(native); }
                }
                flows.Add(new Flow(pid, local, remote, path == null ? 0 : BitConverter.ToUInt32(path, 128),
                    path == null ? 0 : BitConverter.ToUInt32(path, 124),
                    data == null ? null : BitConverter.ToInt64(data, 0) + BitConverter.ToInt64(data, 16)));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return flows;
    }

    public static RunningApplication[] Applications()
    {
        using var current = Process.GetCurrentProcess();
        int session = current.SessionId;
        var sockets = Read(true,false,false).Concat(Read(true,true,false))
            .Concat(Read(false,false,false)).Concat(Read(false,true,false)).ToLookup(f => f.Pid);
        var apps = new List<(string Name, int Tcp, int Udp, bool Visible)>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            try
            {
                if (p.Id == current.Id || p.SessionId != session) continue;
                var endpoints = sockets[p.Id];
                apps.Add((p.ProcessName + ".exe", endpoints.Count(f => f.Tcp),
                    endpoints.Count(f => !f.Tcp), p.MainWindowHandle != IntPtr.Zero));
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        return apps.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Any(p => p.Visible))
            .ThenByDescending(g => g.Any(p => p.Tcp + p.Udp > 0))
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new RunningApplication(g.Key,g.Count(),g.Sum(p => p.Tcp),g.Sum(p => p.Udp))).ToArray();
    }

    Dictionary<string, Flow> previous = new();
    int selected;
    string selectedFlow;
    long last;
    public Activity Capture(string filter, string foreground, Flow[] snapshot = null, int selectedPid = 0, bool preview = false)
    {
        var flows = Read(true, false).Concat(Read(true, true)).Concat(Read(false, false)).Concat(Read(false, true))
            .Where(f => f.Pid > 4 && f.Pid != Environment.ProcessId).ToArray();
        var apps = new Dictionary<int, string>();
        if (snapshot?.Length > 0)
        {
            var byKey = snapshot.ToDictionary(f => f.Key);
            for (int i = 0; i < flows.Length; i++)
                if (flows[i].Count == 0 && byKey.TryGetValue(flows[i].Key, out var fromHelper))
                    flows[i] = fromHelper;
        }
        foreach (var id in flows.Select(f => f.Pid).Distinct())
        {
            try
            {
                using var p = Process.GetProcessById(id);
                if (p.SessionId != 0) apps[id] = p.ProcessName + ".exe";
            }
            catch (Exception) { } // Exited or protected.
        }
        if(selectedPid>0) flows=flows.Where(f=>f.Pid==selectedPid || !apps.TryGetValue(f.Pid,out var name) ||
            !name.Equals(filter,StringComparison.OrdinalIgnoreCase)).ToArray();
        return (preview ? new WindowsActivity { selected=selected } : this).Select(flows, apps, filter, foreground, Environment.TickCount64);
    }

    internal Activity Select(Flow[] flows, Dictionary<int,string> apps, string filter, string foreground, long now)
    {
        bool Known(Flow f) => apps.ContainsKey(f.Pid);
        double? Rtt(Flow f) => previous.TryGetValue(f.Key, out var old) && old.Count > 0 &&
            f.Count is < uint.MaxValue && f.Sum is < uint.MaxValue && f.Count > old.Count && f.Sum >= old.Sum ? (double)(f.Sum - old.Sum) / (f.Count - old.Count) : null;
        long Delta(Flow f) => previous.TryGetValue(f.Key, out var old) && f.Bytes > old.Bytes ?
            f.Bytes.Value - old.Bytes.Value : 0;
        var candidates = flows.Where(Known).GroupBy(f => f.Pid)
            .Where(g => filter == "" || apps[g.Key].Equals(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(g => apps[g.Key].Equals(foreground, StringComparison.OrdinalIgnoreCase)).ThenByDescending(g => g.Key == selected)
            .ThenByDescending(g => g.Any(f => Rtt(f) != null)).ThenByDescending(g => g.Count(f => f.Tcp)).ToArray();
        var group = candidates.FirstOrDefault();
        selected = group?.Key ?? 0;
        var best = group?.Where(f => f.Tcp).OrderByDescending(f => Rtt(f) != null)
            .ThenByDescending(f => f.Key == selectedFlow).ThenByDescending(Delta).FirstOrDefault();
        selectedFlow = best?.Key;
        var other = flows.Where(f => Known(f) && f.Pid != selected && f.Tcp).GroupBy(f => f.Pid)
            .Select(g => (Name: apps[g.Key], Rate: g.Sum(Delta) / Math.Max(1d, now - last)))
            .OrderByDescending(x => x.Rate).FirstOrDefault();
        string competition = last == 0 ? "" : other.Rate >= 125 ? $"{other.Name}  {other.Rate:0} kB/s TCP" :
            "";
        int tcp = group?.Count(f => f.Tcp) ?? 0, udp = (group?.Count() ?? 0) - tcp;
        var result = new Activity(group == null ? "" : apps[selected], selected,
            tcp > 0 ? (udp > 0 ? "Mixed TCP / UDP" : "Connected TCP") : udp > 0 ? "UDP binding" : "Waiting for sockets",
            $"TCP {tcp} established   UDP {udp} bound   " + (best == null ? "" : $"TCP peer {best.Remote}  ") +
            (udp > 0 ? "UDP local " + group.First(f => !f.Tcp).Local : ""), competition, selectedFlow,
            best == null ? null : Rtt(best), tcp, udp);
        previous = flows.DistinctBy(f => f.Key).ToDictionary(f => f.Key);
        last = now;
        return result;
    }

    public static async Task<string> TcpSettings(CancellationToken token)
    {
        try
        {
            var info = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory,
                @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-NonInteractive");
            info.ArgumentList.Add("-Command");
            info.ArgumentList.Add("""
                $ErrorActionPreference = 'Stop'
                $tcp = Get-NetTCPSetting -SettingName Internet
                $offload = Get-NetOffloadGlobalSetting
                "Internet profile   Auto-tuning $($tcp.AutoTuningLevelLocal)   Congestion $($tcp.CongestionProvider)   ECN $($tcp.EcnCapability)   Timestamps $($tcp.Timestamps)"
                "RSS $($offload.ReceiveSideScaling)   Receive segment coalescing $($offload.ReceiveSegmentCoalescing)"
                $best = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
                    Sort-Object { $_.RouteMetric + $_.InterfaceMetric } | Select-Object -First 1
                $cards = @(Get-NetAdapter -Physical | Where-Object Status -eq Up | ForEach-Object {
                    $card = $_
                    $props = @($card | Get-NetAdapterAdvancedProperty -ErrorAction SilentlyContinue |
                        Where-Object RegistryKeyword -ne NetworkAddress | ForEach-Object {
                            [pscustomobject]@{Key=$_.RegistryKeyword; Name=$_.DisplayName; Value=$_.DisplayValue; Choices=@($_.ValidDisplayValues)}
                        })
                    [pscustomobject]@{Name=$card.Name; Model=$card.InterfaceDescription; Provider=$card.DriverProvider;
                        Driver=$card.DriverVersion; Media=[string]$card.PhysicalMediaType; Primary=($card.ifIndex -eq $best.ifIndex);
                        Properties=$props}
                })
                '---SNI---'
                ConvertTo-Json -InputObject $cards -Depth 6 -Compress
                """);
            using var child = Process.Start(info);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var output = child.StandardOutput.ReadToEndAsync();
            var errors = child.StandardError.ReadToEndAsync();
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!child.HasExited) child.Kill();
                return "Extended TCP audit cancelled or timed out.";
            }
            string error = await errors;
            return child.ExitCode == 0 ? (await output).Trim() : "TCP settings unavailable. " + error.Split('\n')[0];
        }
        catch (Exception ex) { return "TCP settings unavailable. " + ex.Message; }
    }

    internal static string TimeoutText(long value) => value is >0 and <uint.MaxValue ? $"{value} ms" : "unavailable";
    public static string Audit()
    {
        var ip = IPGlobalProperties.GetIPGlobalProperties().GetTcpIPv4Statistics();
        var links = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
            n.NetworkInterfaceType != NetworkInterfaceType.Loopback).Select(n =>
        {
            var p = n.GetIPProperties();
            var v4 = n.Supports(NetworkInterfaceComponent.IPv4) ? p.GetIPv4Properties() : null;
            return $"{n.Name}   {n.Speed / 1000000} Mbps   MTU {v4?.Mtu}   DHCP {(OperatingSystem.IsWindows() ? v4?.IsDhcpEnabled : null)}   " +
                (p.GatewayAddresses.Count == 0 ? "No gateway" : "Gateway set") +
                (p.DnsAddresses.Count == 0 ? "   No DNS servers" : $"   DNS servers {p.DnsAddresses.Count}");
        });
        return $"IPv4 TCP since boot   {ip.SegmentsResent} retransmitted   RTO minimum {TimeoutText(ip.MinimumTransmissionTimeout)}, maximum {TimeoutText(ip.MaximumTransmissionTimeout)}\n" +
            string.Join("\n", links);
    }
}
