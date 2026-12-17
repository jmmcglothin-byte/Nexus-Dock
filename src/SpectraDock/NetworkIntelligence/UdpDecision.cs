using System;
using System.Collections.Generic;
using System.Linq;

namespace SpectraDock.NetworkIntelligence;

// Local evidence gates for a short reversible comparison. No endpoint identifiers are stored.
internal enum UdpOutcome { Inconclusive, LowerVariation, Insufficient }

internal record UdpDecision(double Baseline, double RequiredDrop, string Hold, bool SimilarToQuiet = false)
{
    // Recent untreated windows from this flow only. Never persist the peer identifier.
    internal sealed class QuietReference
    {
        readonly Queue<(long At,double Variation)> samples = new();
        string flow;
        double rate;

        public void Clear() { samples.Clear(); flow = null; }

        public double? Observe(UdpWindow window, long now)
        {
            if (window?.Flow == null || window.Rate <= 0) { Clear(); return null; }
            while (samples.Count > 0 && now - samples.Peek().At > 120000) samples.Dequeue();
            if (flow != window.Flow || Math.Abs(window.Rate-rate) > rate*.20)
            {
                Clear();
                flow = window.Flow;
                rate = window.Rate;
            }
            if (window.Background.Kind == TrafficLoad.Light)
            {
                samples.Enqueue((now,window.Variation));
                if (samples.Count > 9) samples.Dequeue();
            }
            if (samples.Count < 3) return null;
            var sorted = samples.Select(x=>x.Variation).OrderBy(x=>x).ToArray();
            return (sorted[(sorted.Length-1)/2]+sorted[sorted.Length/2])/2;
        }
    }

    public static UdpDecision Assess(IEnumerable<double> observations, IEnumerable<SessionResult> history,
        string app, double rate, DateTimeOffset now, TrafficLoad load = TrafficLoad.Light, double? quiet = null)
    {
        var values = observations.ToArray();
        double mean = values.Average();
        double span = values.Max() - values.Min();
        // Require stronger evidence when other transfers could explain the change.
        double required = Math.Max(mean * (load == TrafficLoad.Light ? .10 : .15), span);
        if (span > mean * .25)
            return new(mean, required, "UDP baseline unstable. Waiting for consistent arrival timing.");

        if (load != TrafficLoad.Light && quiet is double reference &&
            mean < reference + Math.Max(2,reference*.25))
            return new(mean,required,$"UDP priority withheld. Loaded variation {mean:0.#} ms is close to the same flow's light-traffic median {reference:0.#} ms.", SimilarToQuiet:true);

        // Avoid retrying a recently ineffective experiment at similar pacing and severity.
        var matches = history.Where(x => string.Equals(x.App,app,StringComparison.OrdinalIgnoreCase) &&
            x.UdpOutcome is UdpOutcome.LowerVariation or UdpOutcome.Insufficient &&
            x.UdpLoad == load && x.UdpIntervals >= 3 && x.UdpDuring.HasValue && x.UdpRate > 0 &&
            Math.Abs(x.UdpRate - rate) <= rate * .20 && x.UdpBaseline is double baseline &&
            Math.Abs(baseline - mean) <= mean * .20 && x.Started <= now && x.Started > now.AddHours(-24))
            .OrderByDescending(x => x.Started).Take(3).ToArray();
        if (matches.Length == 3 && matches.All(x => x.UdpOutcome == UdpOutcome.Insufficient))
            return new(mean, required, "UDP priority paused. Three similar trials in the past 24 hours showed insufficient improvement.");
        return new(mean, required, null);
    }

    public bool Improved(List<double> recent)
    {
        double target = Baseline - RequiredDrop;
        return recent.Count >= 3 && recent.Average() <= target &&
            recent.Count(x => x <= target) > recent.Count / 2;
    }
}
