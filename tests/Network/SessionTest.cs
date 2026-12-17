using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using SpectraDock.NetworkIntelligence;

internal static class SessionTest
{
    public static async Task Run(bool telemetryOnly = false, bool elevated = true)
    {
        const string app="SpectraDockBench.exe";
        if (Path.GetFileName(Environment.ProcessPath)!=app || Process.GetProcessesByName("SpectraDockBench").Length!=1)
            throw new InvalidOperationException("Use the dedicated apphost");
        using var helper=await NetworkHelper.Launch(Environment.ProcessId,app,false,elevated);
        if (telemetryOnly) { await Telemetry(helper); return; }
        var dir=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N")));
        string journal=Path.Combine(dir.FullName,"network-trial.id");
        File.WriteAllText(journal,Guid.NewGuid().ToString("N"));
        var policy=new PolicyTrial(dir.FullName);
        policy.Attach(helper);
        async Task Wait(Func<bool> ready)
        {
            using var limit=new CancellationTokenSource(20000);
            while(!ready()) await Task.Delay(150,limit.Token);
        }
        await Wait(()=>!policy.Busy);
        Console.WriteLine("Legacy journal: "+policy.Status);
        if(File.Exists(journal)) throw new Exception("Recovery pending");
        try { await Telemetry(helper); }
        catch(Exception ex){Console.WriteLine("TCP telemetry check: "+ex.Message);}
        await Renew(policy,app,journal,dir);
    }
    static async Task Telemetry(NetworkHelper helper)
    {
            using var timeout=new CancellationTokenSource(12000);
            using var peer=new TcpClient(AddressFamily.InterNetwork);
            await peer.ConnectAsync(IPAddress.Parse("1.1.1.1"),443,timeout.Token);
            var address=peer.Client.LocalEndPoint.ToString();
            Flow Read() => WindowsActivity.Read(true,false).Single(f=>f.Pid==Environment.ProcessId && f.Local==address);
            Console.WriteLine(await helper.Request("Path"));
            var initial=Read();
            using var stream=new SslStream(peer.GetStream());
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="one.one.one.one"},timeout.Token);
            var first=Read();
            Console.WriteLine(await helper.Request("Path"));
            var prev=System.Text.Json.JsonSerializer.Deserialize<Flow[]>(await helper.Request("Samples")).FirstOrDefault(f=>f.Local==address);
            await stream.WriteAsync("HEAD / HTTP/1.1\r\nHost: one.one.one.one\r\nConnection: keep-alive\r\n\r\n"u8.ToArray(),timeout.Token);
            await stream.ReadAsync(new byte[2048],timeout.Token);
            Console.WriteLine(await helper.Request("Path"));
            var second=Read();
            var now=System.Text.Json.JsonSerializer.Deserialize<Flow[]>(await helper.Request("Samples")).FirstOrDefault(f=>f.Local==address);
            Console.WriteLine($"Helper count {prev?.Count} -> {now?.Count}, sums {prev?.Sum}/{now?.Sum} ms");
            Console.WriteLine($"TCP path count {initial.Count} -> {first.Count} -> {second.Count}, sums {initial.Sum}/{first.Sum}/{second.Sum} ms");
    }
    static async Task Renew(PolicyTrial policy,string app,string journal,DirectoryInfo dir)
    {
        async Task Wait(Func<bool> ready)
        {
            using var limit=new CancellationTokenSource(20000);
            while(!ready()) await Task.Delay(150,limit.Token);
        }
        if(!policy.TryStart(app)) throw new Exception("Trial refused");
        try
        {
            await Wait(()=>policy.Verified || !policy.Busy);
            Console.WriteLine(policy.Status);
            if(!policy.Verified) throw new Exception("Trial unverified");
            var clock=Stopwatch.StartNew();
            while(clock.Elapsed.TotalSeconds<65)
            {
                await Task.Delay(5000);
                if(!policy.Verified) throw new Exception("Unexpected expiry");
                if(clock.Elapsed.TotalSeconds<30) policy.Renew();
            }
            Console.WriteLine("PASS renewed benchmark priority past 60 seconds");
        }
        finally { policy.Stop(); await Wait(()=>!policy.Busy); }
        if(File.Exists(journal) || policy.Status!="No active trial") throw new Exception("Cleanup failed");
        Console.WriteLine("PASS verified removal and journal cleanup");
        dir.Delete();
    }
}
