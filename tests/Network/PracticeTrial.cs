using System.Diagnostics;
using System.Text.Json;
using SpectraDock.NetworkIntelligence;

// Explicit single comparison for practice mode. No probes, load generation or renewals.
internal static class PracticeTrial
{
    const string Name = "PredecessorClient-Win64-Shipping";
    static bool Single(int pid)
    {
        var games=Process.GetProcessesByName(Name);
        try { return games.Length==1 && games[0].Id==pid; }
        finally { foreach(var game in games) game.Dispose(); }
    }

    static async Task Wait(Func<bool> done)
    {
        using var limit=new CancellationTokenSource(20000);
        while (!done()) await Task.Delay(100,limit.Token);
    }

    public static async Task<int> Run(int adapter=0)
    {
        using var game=Process.GetProcessesByName(Name).Single();
        var folder=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"practice"));
        var trial=new PolicyTrial(folder.FullName);
        if(trial.RecoveryPending) throw new IOException("Pending practice journal. No trial started.");
        using var helper=await NetworkHelper.Launch(game.Id,Name+".exe",true);
        trial.Attach(helper);
        UdpWindow first=null;
        bool Matches(UdpWindow w) => w.Flow!=null && w.Flow==first.Flow &&
            Math.Abs(w.Rate-first.Rate)<=first.Rate*.25 && first.Background.Matches(w.Background);
        async Task<UdpWindow> Sample(string phase)
        {
            await Task.Delay(4000);
            if(game.HasExited || !Single(game.Id)) throw new IOException("Game process changed");
            var w=JsonSerializer.Deserialize<UdpWindow>(await helper.Request("Timing"));
            Console.WriteLine($"{phase}   sent {w.Sent} received {w.Received}   {w.Rate:F1}/s   variation {w.Variation:F2} ms   other up/down {w.Background.Up:F1}/{w.Background.Down:F1} kB/s");
            return w;
        }
        var baseline=new List<double>();
        for(int i=0;i<12 && baseline.Count<3;i++)
        {
            var w=await Sample("Baseline");
            if(w.Flow==null || w.Rate<20) { baseline.Clear(); first=null; continue; }
            if(first==null || !Matches(w)) { baseline.Clear(); first=w; }
            baseline.Add(w.Variation);
        }
        if(baseline.Count<3) { Console.WriteLine("No comparable baseline. Policy withheld."); return 2; }
        var headers=GameHeaders.Parse(first.Flow);
        if(adapter>0)
        {
            if(headers==null || !await headers.Check(adapter,game.Id,"Baseline",0)) return 8;
            var check=JsonSerializer.Deserialize<UdpWindow>(await helper.Request("Timing"));
            if(check.Flow!=first.Flow) return 8;
        }
        int result=0;
        var active=new List<double>();
        try
        {
            if(!Single(game.Id) || !trial.TryStart(Name+".exe","UDP")) return 3;
            await Wait(()=>trial.Verified || !trial.Busy);
            Console.WriteLine(trial.Message);
            if(!trial.Verified) return 4;
            if(adapter>0 && !await headers.Check(adapter,game.Id,"Priority",34)) result=9;
            for(int i=0;result==0 && i<=3;i++)
            {
                var w=await Sample(i==0 ? "Transition" : "Priority");
                if(!trial.Verified || !Matches(w)) { Console.WriteLine("Conditions changed. Stopping."); result=5; break; }
                if(i==0) continue;
                active.Add(w.Variation);
                if(w.Variation > baseline.Average()*1.25) { Console.WriteLine("Regression guard. Stopping."); result=6; break; }
            }
        }
        finally
        {
            trial.Stop();
            await Wait(()=>!trial.Busy);
            Console.WriteLine("Cleanup "+trial.Message);
            if(trial.RecoveryPending || trial.Message!="No active trial") throw new IOException("Check practice journal");
        }
        if(adapter>0)
        {
            if(!await headers.Check(adapter,game.Id,"Removed",0)) return 10;
            var check=JsonSerializer.Deserialize<UdpWindow>(await helper.Request("Timing"));
            if(check.Flow!=first.Flow) return 10;
            if(result!=9) Console.WriteLine("Local 0/34/0 marking sequence observed. Timing assessed separately.");
        }
        if(result!=0) return result;
        var after=new List<double>();
        for(int i=0;i<=3;i++)
        {
            var w=await Sample(i==0 ? "Transition" : "Removed");
            if(!Matches(w)) return 7;
            if(i>0) after.Add(w.Variation);
        }
        Console.WriteLine($"Arrival variation {baseline.Average():F2} / {active.Average():F2} / {after.Average():F2} ms. No RTT or loss inferred.");
        return 0;
    }
}
