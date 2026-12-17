using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SpectraDock.NetworkIntelligence;

// Two on/off comparisons. Only the named benchmark host can request a policy.
internal static class UdpComparison
{
    const string Name = "SpectraDockBench.exe";
    const int Count = 8;
    static UdpClient Open()
    {
        var socket = new UdpClient(AddressFamily.InterNetwork);
        socket.Connect(IPAddress.Parse("1.1.1.1"),53);
        return socket;
    }
    static int Port(UdpClient client) => ((IPEndPoint)client.Client.LocalEndPoint).Port;

    static async Task<bool> Measure(string adapter, string phase, UdpClient existing, bool priority)
    {
        using var fresh = Open();
        var clients = new[]{existing,fresh};
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Wireshark","tshark.exe")) { RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true };
        string filter = $"dst host 1.1.1.1 and udp dst port 53 and (udp src port {Port(existing)} or udp src port {Port(fresh)})";
        foreach (var arg in new[]{"-n","-p","-i",adapter,"-a","duration:9","-s","42","-f",filter,
            "-T","fields","-e","udp.srcport","-e","ip.dsfield.dscp"}) start.ArgumentList.Add(arg);
        using var capture = Process.Start(start);
        var output = capture.StandardOutput.ReadToEndAsync();
        var error = capture.StandardError.ReadToEndAsync();
        await Task.Delay(1800);
        var samples = new[]{new List<double>(),new List<double>()};
        var query = Convert.FromHexString("000001000001000000000000076578616D706C6503636F6D0000010001");
        for(int i=0;i<Count*2;i++)
        {
            var client = clients[i%2];
            Random.Shared.NextBytes(query.AsSpan(0,2));
            using var limit = new CancellationTokenSource(600);
            var clock = Stopwatch.StartNew();
            await client.SendAsync(query,query.Length);
            try
            {
                var data = (await client.ReceiveAsync(limit.Token)).Buffer;
                double elapsed = clock.Elapsed.TotalMilliseconds;
                if(data.Length>=12 && data[0]==query[0] && data[1]==query[1] && (data[2]&128)!=0 &&
                    (data[3]&15)==0 && (data[6]!=0 || data[7]!=0)) samples[i%2].Add(elapsed);
            }
            catch(OperationCanceledException) { }
            await Task.Delay(300);
        }
        await capture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(16));
        var headers = (await output).Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
            .Select(x=>x.Split('\t')).Where(x=>x.Length==2).ToArray();
        if(headers.Length==0) Console.WriteLine("No headers. "+await error);
        bool ok = capture.ExitCode==0;
        for(int i=0;i<2;i++)
        {
            var marks=headers.Where(x=>x[0]==Port(clients[i]).ToString()).Select(x=>x[1]).ToArray();
            var times=samples[i];
            times.Sort();
            var median=times.Count==0 ? double.NaN : (times[(times.Count-1)/2]+times[times.Count/2])/2;
            Console.WriteLine($"{phase} {(i==0 ? "existing" : "new")}   DNS {times.Count}/{Count} median {median:F2} ms   DSCP " +
                string.Join(", ",marks.GroupBy(x=>x).Select(g=>$"{g.Key} x {g.Count()}")));
            ok &= times.Count==Count && marks.Length==Count && marks.All(x=>x==(priority ? "34" : "0"));
        }
        return ok;
    }

    static async Task Wait(Func<bool> done)
    {
        using var limit=new CancellationTokenSource(25000);
        while(!done()) await Task.Delay(100,limit.Token);
    }

    public static async Task<int> Run(string adapter, bool elevate)
    {
        if(Path.GetFileName(Environment.ProcessPath)!=Name || Process.GetProcessesByName("SpectraDockBench").Length!=1 ||
            !int.TryParse(adapter,out int index) || index<1) return 2;
        using var existing=Open();
        if(!await Measure(adapter,"Baseline",existing,false)) return 3;
        if(!elevate) return 0;
        var dir=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"udp-comparison"));
        var policy=new PolicyTrial(dir.FullName);
        if(policy.RecoveryPending) throw new IOException("Resolve prior benchmark journal before testing.");
        using var helper=await NetworkHelper.Launch(Environment.ProcessId,Name,false);
        policy.Attach(helper);
        bool ok=true;
        for(int round=1;round<=2;round++)
        {
            try
            {
                if(!policy.TryStart(Name,"UDP")) throw new IOException("Trial refused");
                await Wait(()=>policy.Verified || !policy.Busy);
                Console.WriteLine(policy.Message);
                if(!policy.Verified) return 4;
                ok &= await Measure(adapter,"Active "+round,existing,true);
                if(!policy.Verified) throw new IOException("Policy verification lost");
            }
            finally
            {
                policy.Stop();
                await Wait(()=>!policy.Busy);
                Console.WriteLine("Cleanup "+policy.Message);
                if(policy.RecoveryPending || policy.Message!="No active trial") throw new IOException("Check recovery journal");
            }
            if(!await Measure(adapter,"Removed "+round,existing,false)) return 5;
        }
        return ok ? 0 : 6;
    }
}
