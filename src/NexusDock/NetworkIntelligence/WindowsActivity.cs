using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace NexusDock.NetworkIntelligence;

internal record Flow(int Pid, string Local, string Remote, uint Count = 0, uint Sum = 0, long? Bytes = null)
{
    public bool Tcp => Remote != null;
    public string Key => $"{Pid}/{Local}/{Remote}";
}
internal record Activity(string App, int Pid, string Profile, string Details, string Competition,
    string FlowKey = "", double? Rtt = null, int Tcp = 0, int Udp = 0);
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

    // Windows exposes these counters only when the corresponding ESTATS collection is enabled.
    // Never enable collection or change another process's connection.
    static byte[] Stats(IntPtr row, int type, int length)
    {
        var enabled = new byte[1];
        var data = new byte[length];
        return GetPerTcpConnectionEStats(row, type, enabled, 0, 1, IntPtr.Zero, 0, 0, data, 0, (uint)length) == 0
            && enabled[0] != 0 ? data : null;
    }

    static string Endpoint(IntPtr row, int offset, bool v6)
    {
        var bytes = new byte[v6 ? 16 : 4];
        Marshal.Copy(row + offset, bytes, 0, bytes.Length);
        var address = v6 ? new IPAddress(bytes, (uint)Marshal.ReadInt32(row, offset + 16)) : new IPAddress(bytes);
        int port = (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(row, offset + (v6 ? 20 : 4)));
        return new IPEndPoint(address, port).ToString();
    }

    internal static List<Flow> Read(bool tcp, bool v6, bool statistics = true)
    {
        int size = 0, family = v6 ? 23 : 2;
        uint Query(IntPtr p) => tcp ? GetExtendedTcpTable(p, ref size, false, family, 5, 0)
            : GetExtendedUdpTable(p, ref size, false, family, 1, 0);
        var flows = new List<Flow>();
        if (Query(IntPtr.Zero) != 122 || size < 4 || size > 16777216) return flows;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            int stride = tcp ? (v6 ? 56 : 24) : (v6 ? 28 : 12);
            if (Query(buffer) != 0) return flows;
            int count = Math.Min(Marshal.ReadInt32(buffer), (size - 4) / stride);
            for (int i = 0; i < count; i++)
            {
                var row = buffer + 4 + i * stride;
                if (tcp && Marshal.ReadInt32(row, v6 ? 48 : 0) != 5) continue;
                int pid = Marshal.ReadInt32(row, stride - 4);
                string local = Endpoint(row, tcp && !v6 ? 4 : 0, v6);
                string remote = tcp ? Endpoint(row, v6 ? 24 : 12, v6) : null;
                byte[] path = null, data = null;
                if (statistics && tcp && !v6 && flows.Count < 512)
                {
                    path = Stats(row, 3, 160);
                    data = Stats(row, 1, 96);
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
    public Activity Capture(string filter, string foreground)
    {
        var flows = Read(true, false).Concat(Read(true, true)).Concat(Read(false, false)).Concat(Read(false, true))
            .Where(f => f.Pid > 4 && f.Pid != Environment.ProcessId).ToArray();
        var apps = new Dictionary<int, string>();
        foreach (var id in flows.Select(f => f.Pid).Distinct())
        {
            try
            {
                using var p = Process.GetProcessById(id);
                if (p.SessionId != 0) apps[id] = p.ProcessName + ".exe";
            }
            catch (Exception) { } // Exited or protected.
        }
        return Select(flows, apps, filter, foreground, Environment.TickCount64);
    }

    internal Activity Select(Flow[] flows, Dictionary<int,string> apps, string filter, string foreground, long now)
    {
        bool Known(Flow f) => apps.ContainsKey(f.Pid);
        double? Rtt(Flow f) => previous.TryGetValue(f.Key, out var old) && old.Count > 0 &&
            f.Count > old.Count && f.Sum >= old.Sum ? (double)(f.Sum - old.Sum) / (f.Count - old.Count) : null;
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
            .Select(g => (Name: apps[g.Key], Rate: g.Sum(Delta) / Math.Max(1d, now - last),
                New: g.Count(f => !previous.ContainsKey(f.Key)))).OrderByDescending(x => x.Rate).ThenByDescending(x => x.New).FirstOrDefault();
        string competition = last == 0 ? "" : other.Rate >= 125 ? $"{other.Name}  {other.Rate:0} kB/s TCP" :
            other.New >= 3 ? $"{other.Name} opened {other.New} TCP connections (volume unknown)" : "";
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
        return $"IPv4 TCP since boot   {ip.SegmentsResent} retransmitted   RTO {ip.MinimumTransmissionTimeout}-{ip.MaximumTransmissionTimeout} ms\n" +
            string.Join("\n", links);
    }
}
