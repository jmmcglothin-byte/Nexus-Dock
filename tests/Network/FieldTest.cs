using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading.Channels;
using SpectraDock.NetworkIntelligence;

// Local observation only. No capture files, payload output, or synthetic WAN load.
internal static class FieldTest
{
    const string Name = "SpectraDockBench.exe";
    static readonly IPAddress PublicDns = IPAddress.Parse("1.1.1.1");
    static async Task Sample(string adapter, bool tcp, string label)
    {
        string protocol = tcp ? "tcp" : "udp";
        var target = new IPEndPoint(PublicDns, tcp ? 443 : 53);
        var sockets = new List<Socket>();
        try
        {
            for (int i=0;i<6;i++)
            {
                var socket = new Socket(AddressFamily.InterNetwork, tcp ? SocketType.Stream : SocketType.Dgram,
                    tcp ? ProtocolType.Tcp : ProtocolType.Udp);
                socket.Bind(new IPEndPoint(IPAddress.Any, 0));
                sockets.Add(socket);
            }
            string ports = string.Join(" or ", sockets.Select(s => $"{protocol} src port {((IPEndPoint)s.LocalEndPoint).Port}"));
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Wireshark","tshark.exe")) { RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true };
            foreach (string arg in new[]{"-n","-p","-i",adapter,"-a","duration:8","-s","64","-f",
                $"dst host {PublicDns} and {protocol} dst port {target.Port} and ({ports})","-T","fields","-e","ip.dsfield.dscp"})
                start.ArgumentList.Add(arg);
            using var capture=Process.Start(start);
            var output=capture.StandardOutput.ReadToEndAsync();
            var err=capture.StandardError.ReadToEndAsync();
            await Task.Delay(2000);
            var times=new List<double>();
            var handshakes=new List<double>();
            var pending=new List<Task>();
            async Task Probe(Socket socket)
            {
                using var limit=new CancellationTokenSource(3000);
                var token=limit.Token;
                try
                {
                    var watch=Stopwatch.StartNew();
                    await socket.ConnectAsync(target,token);
                    double connect=watch.Elapsed.TotalMilliseconds;
                    if(tcp)
                    {
                        using var ssl=new SslStream(new NetworkStream(socket,false));
                        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="one.one.one.one"},token);
                        lock(times) handshakes.Add(watch.Elapsed.TotalMilliseconds);
                    }
                    else
                    {
                        byte[] query=Convert.FromHexString("000001000001000000000000076578616D706C6503636F6D0000010001");
                        Random.Shared.NextBytes(query.AsSpan(0,2));
                        byte[] reply=new byte[1500];
                        watch.Restart();
                        await socket.SendAsync(query,SocketFlags.None,token);
                        int size=await socket.ReceiveAsync(reply,SocketFlags.None,token);
                        connect=watch.Elapsed.TotalMilliseconds;
                        if(size<12 || reply[0]!=query[0] || reply[1]!=query[1] || (reply[2]&128)==0 || (reply[3]&15)!=0)
                            throw new IOException("Invalid DNS answer");
                    }
                    lock(times) times.Add(connect);
                }
                catch(Exception ex) { Console.WriteLine($"{protocol} {ex.GetBaseException().Message}"); }
            }
            foreach(var socket in sockets) {pending.Add(Probe(socket)); await Task.Delay(300);}
            await Task.WhenAll(pending);
            await capture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var marks=(await output).Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries);
            if(marks.Length==0) Console.WriteLine("No headers. "+await err);
            static string Median(List<double> data)
            {
                data.Sort();
                return data.Count==0 ? "N/A" : ((data[(data.Count-1)/2]+data[data.Count/2])/2).ToString("F2");
            }
            Console.WriteLine($"{label} {protocol} {times.Count}/6 median {Median(times)} ms" +
                (tcp ? $" incl TLS {Median(handshakes)} ms" : "") + " DSCP " +
                string.Join(", ",marks.GroupBy(m=>m).Select(g=>$"{g.Key} x {g.Count()}")));
        }
        finally { foreach(var socket in sockets) socket.Dispose(); }
    }

    // Fixed-rate local service queue. The real TCP echo includes application queue delay.
    // Only this harness supplies application RTT to Coach. No game or WAN link is loaded.
    static async Task Congestion(PolicyTrial policy, string adapter)
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var client=new TcpClient { NoDelay=true };
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var server=await listener.AcceptTcpClientAsync();
        server.NoDelay=true;
        var queue=Channel.CreateBounded<bool>(16);
        var service=Task.Run(async () =>
        {
            await foreach(bool echo in queue.Reader.ReadAllAsync())
            {
                await Task.Delay(12);
                if(echo) await server.GetStream().WriteAsync(new byte[]{1});
            }
        });
        async Task<double> Echo(int backlog)
        {
            using var timeout=new CancellationTokenSource(3000);
            var buffer=new byte[1];
            for(int i=0;i<backlog;i++) await queue.Writer.WriteAsync(false);
            var sw=Stopwatch.StartNew();
            await client.GetStream().WriteAsync(buffer,timeout.Token);
            await server.GetStream().ReadExactlyAsync(buffer,timeout.Token);
            await queue.Writer.WriteAsync(true);
            await client.GetStream().ReadExactlyAsync(buffer,timeout.Token);
            return sw.Elapsed.TotalMilliseconds;
        }
        var history=new SessionHistory(null);
        var coach=new Coach(new Options(Monitoring.Auto,OptimizationMode:Optimization.Autonomous,AuthorizedApp:Name),policy,history,Console.WriteLine);
        async Task Step()
        {
            var rtt=await Echo(9);
            var state=coach.Update(new SpectraDock.NetworkIntelligence.Activity(Name,Environment.ProcessId,"Local queue","","Local backlog","echo",rtt,1),null,"");
            Console.WriteLine($"Queued application echo {rtt:F2} ms. {state.Decision}");
        }
        try
        {
            Console.WriteLine($"Idle echo {await Echo(0):F2} ms");
            for(int i=0;i<3;i++) await Step();
            await Wait(()=>policy.Verified || !policy.Busy);
            Console.WriteLine(policy.Message);
            if(!policy.Verified) return;
            await Step();
            await Sample(adapter,true,"Active");
            if(!policy.Verified) throw new Exception("Lost TCP verification");
            for(int i=0;i<3;i++) await Step();
            Console.WriteLine("Automatic rollback requested: "+!policy.Verified);
        }
        finally
        {
            coach.Finish();
            policy.Stop();
            queue.Writer.Complete();
            await service;
            await Wait(()=>!policy.Busy);
            Console.WriteLine("TCP cleanup "+policy.Message);
        }
    }

    static async Task Wait(Func<bool> done)
    {
        using var limit=new CancellationTokenSource(30000);
        while(!done()) await Task.Delay(100,limit.Token);
    }

    public static async Task Run(string adapter,bool elevate)
    {
        if(Path.GetFileName(Environment.ProcessPath)!=Name || Process.GetProcessesByName("SpectraDockBench").Length!=1 ||
            !int.TryParse(adapter,out int index) || index<1) throw new InvalidOperationException("Dedicated apphost and capture adapter required.");
        using var helper=await NetworkHelper.Launch(Environment.ProcessId,Name,false,elevate);
        Console.WriteLine($"Helper elevated: {elevate}");
        var dir=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"field"));
        var policy=new PolicyTrial(dir.FullName);
        policy.Attach(helper);
        await Wait(()=>!policy.Busy);
        await Sample(adapter,true,"Baseline");
        await Sample(adapter,false,"Baseline");
        if(!elevate) return;
        try
        {
            policy.Begin(Name,"UDP",await NetworkProbe.MeasureAsync("127.0.0.1",5,CancellationToken.None));
            await Wait(()=>policy.Verified || !policy.Busy);
            Console.WriteLine(policy.Message);
            if(policy.Verified) await Sample(adapter,false,"Active");
            Console.WriteLine("UDP verified through sample: "+policy.Verified);
        }
        finally { policy.Stop(); await Wait(()=>!policy.Busy); Console.WriteLine("UDP cleanup "+policy.Message); }
        await Sample(adapter,false,"Removed");
        await Congestion(policy,adapter);
        await Sample(adapter,true,"Removed");
        if(File.Exists(Path.Combine(dir.FullName,"network-trial.id"))) throw new Exception("Unresolved recovery journal");
    }
}
