using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SpectraDock.NetworkIntelligence;

// Test-only, local Ethernet IPv4 observation. Never save packets or print peer identifiers.
internal sealed record GameHeaders(int Local, IPEndPoint Peer)
{
    internal static GameHeaders Parse(string flow)
    {
        var fields=flow?.Split('/');
        if(fields?.Length!=2 || !ushort.TryParse(fields[0],out var port) || port==0 ||
            !IPEndPoint.TryParse(fields[1],out var peer) || peer.Port==0 ||
            peer.AddressFamily!=AddressFamily.InterNetwork || IPAddress.IsLoopback(peer.Address)) return null;
        return new(port,peer);
    }

    internal bool Owned(int pid, IEnumerable<Flow> rows) =>
        rows.Where(f=>!f.Tcp && IPEndPoint.TryParse(f.Local,out var ep) && ep.Port==Local)
            .Select(f=>f.Pid).Distinct().SequenceEqual(new[]{pid});

    internal static bool Verified(string[] marks,int expected) =>
        marks.Length>=10 && marks.All(m=>m==expected.ToString());

    public async Task<bool> Check(int adapter,int pid,string phase,int expected)
    {
        bool GameOwnsPort() => Owned(pid,WindowsActivity.Read(false,false,false));
        if(!GameOwnsPort()) { Console.WriteLine("Missing or shared UDP port."); return false; }
        var start=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Wireshark","tshark.exe")) {RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        string filter=$"ip and udp src port {Local} and dst host {Peer.Address} and udp dst port {Peer.Port}";
        foreach(var arg in new[]{"-n","-p","-i",adapter.ToString(),"-a","duration:3","-s","42","-f",filter,
            "-T","fields","-e","ip.dsfield.dscp"}) start.ArgumentList.Add(arg);
        using var capture=Process.Start(start);
        var output=capture.StandardOutput.ReadToEndAsync();
        var error=capture.StandardError.ReadToEndAsync();
        await capture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
        await error;
        var marks=(await output).Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
        Console.WriteLine($"{phase} local DSCP "+string.Join(", ",marks.GroupBy(x=>x).Select(g=>$"{g.Key} x {g.Count()}")));
        return capture.ExitCode==0 && GameOwnsPort() && Verified(marks,expected);
    }
}
