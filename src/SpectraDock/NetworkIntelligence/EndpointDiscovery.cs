using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SpectraDock.NetworkIntelligence;

internal record Peer(string Protocol, string Address, int Port, int Outgoing, int Incoming, long Bytes,
    double Frequency, int Windows, string Role, int Confidence)
{
    public string Remote => new IPEndPoint(IPAddress.Parse(Address),Port).ToString();
    public override string ToString() => $"{Protocol} {Remote}   ↑{Outgoing} ↓{Incoming}   {Bytes} B   {Frequency:0.#} events/s   {Windows} windows   {Role} ({Confidence}/100)";
}

// In-memory observations. Scores rank evidence, not statistical probabilities.
internal sealed class EndpointDiscovery
{
    sealed class Counts
    {
        public int Outgoing, Incoming;
        public long Bytes;
        public double First, Last;
    }
    readonly Dictionary<(bool Tcp,IPAddress Ip,int Port),Counts> current = new();
    // Persistence survives short silences such as loading screens. Silent is milliseconds without traffic.
    internal const int QuietLimitMs=45000;
    Dictionary<(bool Tcp,IPAddress Ip,int Port),(int Windows,double Silent)> streak = new();

    public void Record(bool tcp, IPAddress ip, int port, bool send, uint bytes, double time)
    {
        if (ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
        if (port==0 || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6Multicast ||
            (ip.AddressFamily==AddressFamily.InterNetwork && ip.GetAddressBytes()[0]>=224)) return;
        var key=(tcp,ip,port);
        if (!current.TryGetValue(key,out var c))
        {
            if(current.Count>=64 && !DropBriefContact()) return;
            current[key]=c=new Counts {First=time};
        }
        if(send) c.Outgoing++; else c.Incoming++;
        c.Bytes+=bytes;
        c.Last=time;
    }

    // Server browsers and peer discovery can touch many addresses before the match starts.
    bool DropBriefContact()
    {
        var brief=current.Where(x=>x.Value.Outgoing+x.Value.Incoming<=2 && !streak.ContainsKey(x.Key))
            .OrderBy(x=>x.Value.Outgoing+x.Value.Incoming).ThenBy(x=>x.Value.Last).Select(x=>x.Key).Take(1).ToArray();
        return brief.Length==1 && current.Remove(brief[0]);
    }

    public void Clear() { current.Clear(); streak.Clear(); }
    public Peer[] Drain(double elapsed)
    {
        var next=new Dictionary<(bool,IPAddress,int),(int Windows,double Silent)>();
        var peers=new List<Peer>();
        foreach(var (key,c) in current)
        {
            int n=Math.Min(10000,streak.GetValueOrDefault(key).Windows+1);
            next[key]=(n,0);
            double hz=1000d*(c.Incoming+c.Outgoing)/Math.Max(elapsed,c.Last-c.First);
            bool both=c.Outgoing>0 && c.Incoming>0;
            bool sustained=both && n>=2 && c.Last-c.First>=800;
            var (role,score)=key.Port switch
            {
                53 or 853 => ("Likely DNS",90),
                123 => ("Likely time service",85),
                80 or 443 when c.Bytes>=200000 && c.Incoming>3*c.Outgoing => ("Possible CDN / download",65),
                _ when !key.Tcp && sustained && c.Incoming>=12 && c.Outgoing>=4 && hz>=10 =>
                    ("Likely gameplay",Math.Min(98,68+Math.Min(n,5)*3+(hz>=30?10:0)+(c.Incoming>=30?5:0)-(key.Port==443?15:0))),
                80 or 443 when both => ("Possible web / authentication",40),
                _ when !both => ("One-way / possible telemetry",25),
                _ when !key.Tcp && hz<10 => ("Possible matchmaking / control",30),
                _ => ("Unclassified",10)
            };
            peers.Add(new(key.Tcp?"TCP":"UDP",key.Ip.ToString(),key.Port,c.Outgoing,c.Incoming,c.Bytes,hz,n,role,score));
        }
        foreach(var (key,old) in streak)
            if(!next.ContainsKey(key) && !key.Tcp && old.Windows>=2 && old.Silent+elapsed<=QuietLimitMs && next.Count<256)
                next[key]=(old.Windows,old.Silent+elapsed);
        current.Clear();
        streak=next;
        return peers.OrderByDescending(x=>x.Role=="Likely gameplay").ThenByDescending(x=>x.Confidence)
            .ThenByDescending(x=>x.Frequency).ThenByDescending(x=>x.Bytes).ToArray();
    }

    public static Peer Select(Peer[] peers,bool allowLoopback=false) =>
        peers?.FirstOrDefault(p=>Qualifies(p,allowLoopback));
    internal static bool Qualifies(Peer p,bool allowLoopback=false) => p.Role=="Likely gameplay" && p.Confidence>=74 &&
        (allowLoopback || !IPAddress.IsLoopback(IPAddress.Parse(p.Address)));
}

// Keeps one gameplay target steady. A quiet target is held briefly. A qualifying replacement takes over
// only once the current target no longer qualifies.
internal sealed class TargetTracker
{
    int pid;
    long seen;
    public Peer Current { get; private set; }
    public bool Quiet { get; private set; }
    public Peer Update(int owner,Peer[] peers,long now)
    {
        if(owner!=pid) { pid=owner; Current=null; }
        var next=peers?.FirstOrDefault(p=>p.Remote==Current?.Remote && EndpointDiscovery.Qualifies(p)) ?? EndpointDiscovery.Select(peers);
        if(next!=null) { Current=next; seen=now; }
        else if(now-seen>EndpointDiscovery.QuietLimitMs) Current=null;
        Quiet=Current!=null && next==null;
        return Current;
    }
}

internal static class EndpointProbes
{
    [DllImport("iphlpapi.dll")]
    static extern uint GetBestInterface(uint destination,out uint index);
    static NetworkInterface Default()
    {
        if(GetBestInterface(0x01010101,out uint index)!=0) return null;
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.Supports(NetworkInterfaceComponent.IPv4))
            .FirstOrDefault(n=>n.GetIPProperties().GetIPv4Properties()?.Index==index);
    }
    public static bool Wired()
    {
        try { return Default()?.NetworkInterfaceType==NetworkInterfaceType.Ethernet; }
        catch(NetworkInformationException) { return false; }
    }
    public static string Gateway()
    {
        try
        {
            return Default()?.GetIPProperties().GatewayAddresses.Select(g=>g.Address).FirstOrDefault(ip=>ip.AddressFamily==AddressFamily.InterNetwork && !ip.Equals(IPAddress.Any))?.ToString();
        }
        catch(Exception) { return null; }
    }
    public static async Task<NetworkProbe.Sample> Measure(string ip,CancellationToken token)
    {
        if(ip==null) return null;
        try { return await NetworkProbe.MeasureAsync(ip,2,token); }
        catch(Exception ex) when(ex is PingException or SocketException or ArgumentException or InvalidOperationException) { return new(DateTimeOffset.UtcNow,ip,0,0,null,null); }
    }
    public static string Describe(Peer selected,NetworkProbe.Sample game,string internet,string gateway,NetworkProbe.Sample local,bool quiet=false)
    {
        static string Reading(NetworkProbe.Sample sample) => sample?.MeanRttMs is double ms ?
            $"{ms:0.#} ms, {sample.Received}/{sample.Sent} replies" : "unavailable (no usable ICMP replies)";
        string target=selected==null ? $"Gameplay target pending. Using {internet} for general ICMP only. No persistent high-confidence bidirectional UDP peer." :
            $"Selected gameplay server   {selected.Remote}   {selected.Confidence}/100 · {(quiet ? "quiet, holding target briefly" : "persistent bidirectional UDP")}\nGame ICMP target   {selected.Address}   "+
            (game?.Target==selected.Address ? Reading(game) : "awaiting replies");
        return target+"\nGeneral ICMP   "+internet+"   Gateway ICMP   "+(gateway==null?"unavailable":gateway+"   "+Reading(local));
    }
}
