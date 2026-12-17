using System.Diagnostics;
using System.Text.Json;
using SpectraDock.NetworkIntelligence;

internal static class WanPractice
{
    const string Name="PredecessorClient-Win64-Shipping";
    static bool Single(int pid)
    {
        var games=Process.GetProcessesByName(Name);
        try { return games.Length==1 && games[0].Id==pid; }
        finally { foreach(var game in games) game.Dispose(); }
    }

    internal static bool StopForDelay(double baseline, long? reply) =>
        !reply.HasValue || reply.Value >= baseline+50 || reply.Value >= 150;

    // The size limit counts requested HTTP bodies, including interrupted requests.
    static async Task Download(bool sustained,CancellationToken token)
    {
        using var client=new HttpClient(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false});
        int size=sustained ? 1500000 : 950000;
        var buffer=new byte[32768];
        int bytes=0;
        var clock=Stopwatch.StartNew();
        try
        {
            for(int i=0;i<(sustained ? 120 : 60);i++)
            {
                var pace=Task.Delay(500,token);
                using var response=await client.GetAsync("https://speed.cloudflare.com/__down?bytes="+size,
                    HttpCompletionOption.ResponseHeadersRead,token);
                response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength>size) throw new IOException("Unexpected response length");
                using var stream=await response.Content.ReadAsStreamAsync(token);
                int remaining=size;
                while(remaining>0)
                {
                    int n=await stream.ReadAsync(buffer.AsMemory(0,Math.Min(remaining,buffer.Length)),token);
                    if(n==0) throw new IOException("Short download");
                    remaining-=n;
                    bytes+=n;
                }
                await pace;
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) {}
        catch(Exception e) {Console.WriteLine("Download stopped. "+e.GetBaseException().Message);}
        finally {Console.WriteLine($"Download body {bytes} bytes over {clock.Elapsed.TotalSeconds:F2} s");}
    }

    public static async Task<int> Run(bool allow,bool download,bool sustained,bool external,bool alternate=false)
    {
        if (external && (download || sustained)) throw new ArgumentException("External observation cannot generate load.");
        using var game=Process.GetProcessesByName(Name).Single();
        const string app=Name+".exe";
        var folder=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"wan-practice"));
        var policy=new PolicyTrial(folder.FullName);
        if(policy.RecoveryPending) throw new IOException("Existing practice journal. No changes made.");
        using var helper=await NetworkHelper.Launch(game.Id,app,true);
        policy.Attach(helper);
        var history=new SessionHistory(null);
        var options=new Options(Monitoring.Auto,Target:alternate?"8.8.8.8":"1.1.1.1",Application:app,OptimizationMode:Optimization.Autonomous,
            AuthorizedApp:app,TraceUdp:true,Tune:allow,AutoUdp:allow);
        var coach=new Coach(options,policy,history,Console.WriteLine) {RequireTransfer=true};
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(external?165:sustained?150:100));
        using var loadLimit=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        Task transfer=null;
        string selected=null;
        double reference=0;
        void Guard(long? reply)
        {
            if(transfer is {IsCompleted:false} && !loadLimit.IsCancellationRequested && StopForDelay(reference,reply))
            {
                loadLimit.Cancel();
                coach.Disable();
                Console.WriteLine("Download stopped by latency guard.");
            }
        }
        int usable=0, loaded=0, paired=0, steady=0, affected=0, streak=0, longest=0;
        bool baselineReady=false;
        Peer previous=null;
        var duration=Stopwatch.StartNew();
        try
        {
            for(int i=1;i<=(external?30:sustained?27:18) && (!external || duration.Elapsed.TotalSeconds<120);i++)
            {
                var wait=Task.Delay(4000,limit.Token);
                var gateway=external ? EndpointProbes.Gateway() : null;
                var local=EndpointProbes.Measure(gateway,limit.Token);
                var gameProbe=EndpointProbes.Measure(previous?.Address,limit.Token);
                var sample=await NetworkProbe.MeasureAsync(options.Target,5,limit.Token,Guard);
                await wait;
                if(game.HasExited || !Single(game.Id)) throw new IOException("Game process changed");
                var w=JsonSerializer.Deserialize<UdpWindow>(await helper.Request("Timing"));
                w=w with { Gateway=await local };
                var picked=EndpointDiscovery.Select(w.Peers);
                var reply=await gameProbe;
                if(external && (i<=4 || i%5==0 || picked?.Remote!=previous?.Remote))
                {
                    var server=picked;
                    Console.WriteLine($"PID {game.Id} {w.TraceStatus} peers={w.Peers?.Length} gameplay={server}");
                    if(server==null) Console.WriteLine(string.Join(" | ",w.Peers.Take(4).Select(p=>p.ToString())));
                    if(server!=null)
                    {
                        Console.WriteLine(EndpointProbes.Describe(server,reply,options.Target,gateway,w.Gateway));
                    }
                }
                previous=picked;
                if(transfer!=null && (selected!=w.Flow || w.Variation>35))
                {
                    loadLimit.Cancel();
                    coach.Disable();
                }
                if(w.Flow!=null) usable++;
                bool busy=w.Flow!=null && w.Background.Kind!=TrafficLoad.Light;
                if(busy) loaded++;
                var a=new SpectraDock.NetworkIntelligence.Activity(app,game.Id,"Practice UDP","","",Udp:w.Flow==null?0:1,Datagram:w);
                // Leave room for both policy transitions and three windows on each side.
                if(external && duration.Elapsed.TotalSeconds>80 && !policy.Busy) coach.Disable();
                var view=coach.Update(a,sample,"");
                var path=coach.ProbePath;
                if(path.Sustained) paired++;
                if(path.StablePressure) steady++;
                if(path.StablePressure && w.Variation>=12) affected++;
                streak=busy ? streak+1 : 0;
                longest=Math.Max(longest,streak);
                if(external && !baselineReady && !busy && w.Rate>=20 && w.Flow!=null &&
                    path.Reference.HasValue && path.Current.HasValue)
                {
                    baselineReady=true;
                    Console.WriteLine("BASELINE READY. Start the external transfer.");
                }
                if((download || sustained) && transfer==null && i<=9 && !busy && w.Rate>=20 && w.Flow!=null &&
                    path.Reference is >0 and <100 && path.Current.HasValue && !StopForDelay(path.Reference.Value,(long)path.Current.Value))
                {
                    reference=path.Reference.Value;
                    selected=w.Flow;
                    loadLimit.CancelAfter(TimeSpan.FromSeconds(sustained?60:30));
                    transfer=Download(sustained,loadLimit.Token);
                    Console.WriteLine("Starting bounded transfer after reference.");
                }
                Console.WriteLine($"{i}  UDP {w.Rate:F1}/s variation {(w.Flow==null?"n/a":w.Variation.ToString("F2"))} ms  " +
                    $"other up/down {w.Background.Up:F0}/{w.Background.Down:F0} kB/s  ICMP {sample.Received}/5 {sample.MeanRttMs:F1} ms  " +
                    $"{path.Detail}  {view.Decision}");
            }
        }
        finally
        {
            loadLimit.Cancel();
            coach.Finish();
            policy.Stop();
            using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            while(policy.Busy) await Task.Delay(100,cleanup.Token);
            if(transfer!=null) await transfer;
            Console.WriteLine("Final policy state "+policy.Message);
            if(policy.RecoveryPending) throw new IOException("Check pending practice journal");
        }
        Console.WriteLine($"Usable {usable}, loaded {loaded}, sustained probe delay {paired}. "+coach.LastReport);
        Console.WriteLine($"Longest loaded run {longest} windows, stable delay {steady}, coincident elevated UDP {affected}");
        if(!external) return usable<3?2:paired==0?3:0;
        var row=history.Rows.SingleOrDefault();
        return usable<3 || !baselineReady ? 2 : steady==0 ? 3 : row?.AfterIntervals==3 ? 0 : 4;
    }
}
