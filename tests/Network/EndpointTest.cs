using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using SpectraDock.NetworkIntelligence;

internal static class EndpointTest
{
    public static async Task Echo()
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(80));
        using var first=new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"),0));
        using var second=new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.3"),0));
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        Console.WriteLine($"{first.Client.LocalEndPoint} {second.Client.LocalEndPoint} {listener.LocalEndpoint}");
        async Task Loop(UdpClient socket)
        {
            while(true)
            {
                var data=await socket.ReceiveAsync(stop.Token);
                await socket.SendAsync(data.Buffer,data.RemoteEndPoint,stop.Token);
            }
        }
        var a=Loop(first);
        var b=Loop(second);
        using var tcp=await listener.AcceptTcpClientAsync(stop.Token);
        var stream=tcp.GetStream();
        var buffer=new byte[512];
        while(await stream.ReadAsync(buffer,stop.Token)>0) { }
        stop.Cancel();
    }

    public static async Task Run()
    {
        const string app="SpectraDockBench.exe";
        if(Path.GetFileName(Environment.ProcessPath)!=app || Process.GetProcessesByName("SpectraDockBench").Length!=1)
            throw new InvalidOperationException("Dedicated benchmark required");
        var folder=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"endpoints"));
        var policy=new PolicyTrial(folder.FullName);
        if(policy.RecoveryPending) throw new IOException("Pending journal");
        using var helper=await NetworkHelper.Launch(Environment.ProcessId,app,true);
        policy.Attach(helper);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(75));
        using var other=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"Network.exe"),"--local-echo")
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true});
        var peers=(await other.StandardOutput.ReadLineAsync(stop.Token)).Split(' ').Select(IPEndPoint.Parse).ToArray();
        using var tcp=new TcpClient();
        await tcp.ConnectAsync(peers[2],stop.Token);
        Console.WriteLine(await helper.Request("Path"));
        int correct=0;
        foreach(var server in peers.Take(2))
        {
            using var client=new UdpClient(0);
            client.Connect(server);
            var buf=new byte[128];
            for(int window=0;window<3;window++)
            {
                for(int i=0;i<78;i++)
                {
                    await client.SendAsync(buf,stop.Token);
                    await client.ReceiveAsync(stop.Token);
                    await tcp.GetStream().WriteAsync(buf,stop.Token);
                    await Task.Delay(30,stop.Token);
                }
                var data=JsonSerializer.Deserialize<UdpWindow>(await helper.Request("Timing"));
                var selected=EndpointDiscovery.Select(data.Peers,true);
                Console.WriteLine(data.TraceStatus+" "+string.Join(" | ",data.Peers.Select(x=>x.ToString())));
                if(selected!=null && selected.Remote==server.ToString())
                {
                    var reply=await EndpointProbes.Measure(selected.Address,stop.Token);
                    Console.WriteLine(EndpointProbes.Describe(selected,reply,"general",null,null));
                    if(reply?.Received>0) correct++;
                    break;
                }
            }
        }
        Console.WriteLine(await helper.Request("Path"));
        try
        {
            if(!policy.TryStart(app,"UDP")) throw new Exception(policy.Message);
            while(policy.Busy && !policy.Verified) await Task.Delay(100,stop.Token);
            Console.WriteLine(policy.Message);
            if(!policy.Verified) throw new Exception("No verified priority");
        }
        finally
        {
            policy.Stop();
            using var cleanup=new CancellationTokenSource(25000);
            while(policy.Busy) await Task.Delay(100,cleanup.Token);
            Console.WriteLine($"Cleanup {policy.Message} pending={policy.RecoveryPending}");
        }
        if(policy.RecoveryPending || policy.Message!="No active trial" || correct!=2)
            throw new Exception($"Matched {correct}/2 local servers");
    }
}
