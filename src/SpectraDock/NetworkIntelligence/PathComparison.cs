using System;
using System.Collections.Generic;
using System.Linq;

namespace SpectraDock.NetworkIntelligence;

// Correlation only. The configured probe and the application's UDP peer may take different paths.
internal sealed record TransferSummary(int Light, int Loaded, int Delayed, double LightProbe,
    double LoadedProbe, double LightUdp, double LoadedUdp)
{
    public override string ToString() =>
        $"Untreated intervals   Light {Light}   Transfers {Loaded}   Sustained probe delay {Delayed}\n"+
        $"ICMP mean   Light {LightProbe:0.#} ms   Transfers {LoadedProbe:0.#} ms\n"+
        $"UDP arrival variation   Light {LightUdp:0.#} ms   Transfers {LoadedUdp:0.#} ms";
}

internal sealed class PathComparison
{
    readonly Queue<(long Time,double Rtt)> quiet = new();
    readonly Queue<(long Time,double Rtt)> gatewayQuiet = new();
    string gateway;
    public bool LocalDelay { get; private set; }
    readonly Queue<double> pressure = new();
    public double? LoadedMedian { get; private set; }
    public double DelayThreshold { get; private set; }
    public bool StablePressure { get; private set; }
    int lightCount, transferCount, delayedCount;
    double lightProbe, transferProbe, lightUdp, transferUdp;
    // Session-wide descriptive summary only. Decisions use the same-flow rolling reference.
    public TransferSummary Summary => lightCount>0 && transferCount>0
        ? new(lightCount,transferCount,delayedCount,lightProbe/lightCount,transferProbe/transferCount,
            lightUdp/lightCount,transferUdp/transferCount) : null;
    string flow, target;
    double rate;
    BackgroundRate load;
    DateTimeOffset latest;
    public double? Reference { get; private set; }
    public double? Current { get; private set; }
    public int Elevated { get; private set; }
    public bool Sustained => Elevated >= 3;
    public string Detail { get; private set; } = "";

    public void Observe(UdpWindow w, NetworkProbe.Sample sample, long now, bool untreated)
    {
        StablePressure=LocalDelay=false;
        if (gateway!=w?.Gateway?.Target)
        {
            gateway=w?.Gateway?.Target;
            gatewayQuiet.Clear();
            Elevated=0;
        }
        LoadedMedian=null;
        Current = null;
        Detail = "";
        if (w?.Flow == null || w.Rate <= 0 || w.Flow != flow || Math.Abs(w.Rate-rate)>rate*.2 ||
            (sample!=null && sample.Target!=target))
        {
            gatewayQuiet.Clear();
            quiet.Clear();
            Elevated = 0;
            Reference = null;
            flow = w?.Flow;
            rate = w?.Rate ?? 0;
            target = sample?.Target;
        }
        if (w?.Flow == null || w.Rate <= 0) return;
        while (quiet.Count>0 && now-quiet.Peek().Time>120000) quiet.Dequeue();
        if (sample is not { Sent:5, Received:5, MeanRttMs: >= 0 } || sample.Timestamp<=latest ||
            sample.Timestamp>DateTimeOffset.UtcNow || DateTimeOffset.UtcNow-sample.Timestamp>TimeSpan.FromSeconds(12))
        {
            Elevated = 0;
            Detail = "ICMP comparison unavailable. Five fresh replies required.";
            return;
        }
        latest = sample.Timestamp;
        Current = sample.MeanRttMs;
        bool light = w.Background.Kind==TrafficLoad.Light;
        while(gatewayQuiet.Count>0 && now-gatewayQuiet.Peek().Time>120000) gatewayQuiet.Dequeue();
        bool paired=w.Gateway is {Received:>=2,MeanRttMs:>=0} g && Math.Abs((sample.Timestamp-g.Timestamp).TotalSeconds)<5;
        if(paired && light && untreated)
        {
            gatewayQuiet.Enqueue((now,w.Gateway.MeanRttMs.Value));
            if(gatewayQuiet.Count>9) gatewayQuiet.Dequeue();
        }
        if (light && untreated)
        {
            lightCount++;
            lightProbe+=Current.Value;
            lightUdp+=w.Variation;
            quiet.Enqueue((now,Current.Value));
            if (quiet.Count>9) quiet.Dequeue();
        }
        if (!light && untreated)
        {
            transferCount++;
            transferProbe+=Current.Value;
            transferUdp+=w.Variation;
        }
        if (quiet.Count<3)
        {
            Elevated=0;
            Reference=null;
            Detail=$"ICMP light-traffic reference {quiet.Count}/3";
            return;
        }
        var sorted=quiet.Select(x=>x.Rtt).OrderBy(x=>x).ToArray();
        Reference=(sorted[sorted.Length/2]+sorted[(sorted.Length-1)/2])/2;
        double delta=Current.Value-Reference.Value;
        if (!load.ComparableForTrial(w.Background)) Elevated=0;
        if (Elevated==0) load=w.Background;
        // Avoid treating a noisy reference or a single high transfer sample as a stable comparison.
        var deviation=sorted.Select(x=>Math.Abs(x-Reference.Value)).OrderBy(x=>x).ToArray();
        DelayThreshold=Math.Max(Math.Max(10,Reference.Value*.25),3*deviation[deviation.Length/2]);
        bool localized=paired && gatewayQuiet.Count>=3;
        LocalDelay=localized && w.Gateway.MeanRttMs.Value-gatewayQuiet.Select(x=>x.Rtt).OrderBy(x=>x).ElementAt(gatewayQuiet.Count/2)
            >=Math.Max(5,delta*.5);
        if (!light && !LocalDelay && delta>=DelayThreshold)
        {
            if (Elevated==0) pressure.Clear();
            Elevated++;
            pressure.Enqueue(Current.Value);
            if (pressure.Count>3) pressure.Dequeue();
            if (pressure.Count==3)
            {
                var recent=pressure.OrderBy(x=>x).ToArray();
                LoadedMedian=recent[1];
                StablePressure=recent[2]-recent[0]<=Math.Max(8,(recent[1]-Reference.Value)*.5);
            }
        }
        else Elevated=0;
        if (untreated && Sustained) delayedCount++;
        Detail=$"ICMP light median {Reference:0.#} ms   Current {Current:0.#} ms   " +
            (light ? "Light traffic" : Sustained ? (StablePressure ? "Steady probe delay during transfers" : "Transfer delay fluctuating") :
            Elevated>0 ? $"Elevated probe delay {Elevated}/3" : LocalDelay ? "Gateway delay also elevated. WAN attribution withheld." : "No sustained probe delay")+
            (Sustained ? localized ? " · Possible WAN pressure, gateway stable" : " · Gateway comparison unavailable, location unknown" : "");
    }
}
