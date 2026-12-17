using System;
using System.Collections.Generic;
using System.Linq;

namespace SpectraDock.NetworkIntelligence;

// Splits the ping to the game server into home, provider and the rest of the way, in plain words.
internal sealed record LagReport(double Home, double Provider, double Onward, double Total, string Headline, string Advice)
{
    public static LagReport Build(PathTrace.Hop[] hops, double? router, double? server, bool wired, int sent = 0, int received = 0)
    {
        hops ??= Array.Empty<PathTrace.Hop>();
        double? reached = server ?? hops.LastOrDefault(h => h.Server)?.Ms;
        if (reached is not double total || total <= 0) return null;
        var edge = PathTrace.HomeEdge(hops);
        double home = Math.Clamp(router ?? edge?.Ms ?? 0, 0, total);
        var beyond = hops.Where(h => h.Ms != null && !h.Server && h.Number > (edge?.Number ?? 0)).ToArray();
        // Some providers carry traffic through private routers first. Their part ends at the first public one.
        var inside = beyond.LastOrDefault(h => h.Home);
        var exit = beyond.FirstOrDefault(h => !h.Home && h.Number > (inside?.Number ?? 0)) ?? inside;
        double leaves = Math.Clamp(exit?.Ms ?? home, home, total);
        double provider = leaves - home, onward = total - leaves;

        string headline, advice = "";
        if (total < 40) headline = "Your connection to the game server is fast.";
        else if (home >= provider && home >= onward)
        {
            headline = "Most of your ping is added inside your home.";
            if (!wired) advice = "A cable to the router usually fixes this.";
        }
        else if (exit != null && provider >= onward)
        {
            headline = "The biggest part of your ping is added inside your internet provider's network.";
            advice = "No PC or game setting can remove this. Fiber and cable usually add less than 5G, satellite or DSL.";
        }
        else
        {
            headline = exit == null ? "Most of your ping is added outside your home." : "The biggest part of your ping is the trip from your provider to the game server.";
            advice = "Check whether the game lets you choose a closer server region.";
        }
        if (wired && home >= 3) advice += $" Your link to the router adds {home:0} ms, which is high for a cable. A mesh or extender in between is the usual reason.";
        else if (!wired && home >= 8) advice += $" Wi-Fi adds about {home:0} ms.";
        if (sent >= 50 && received < sent * .98) advice += $" {100d * (sent - received) / sent:0}% of pings to the server got no reply, so some traffic may be getting lost.";
        return new(home, provider, onward, total, headline, advice.Trim());
    }
}

// Steadies a reading across recent samples.
internal sealed class RecentPing
{
    readonly Queue<NetworkProbe.Sample> samples = new();
    public void Clear() => samples.Clear();
    public void Add(NetworkProbe.Sample sample)
    {
        if (sample == null || sample.Sent == 0) return;
        samples.Enqueue(sample);
        if (samples.Count > 20) samples.Dequeue();
    }
    public int Sent => samples.Sum(s => s.Sent);
    public int Received => samples.Sum(s => s.Received);
    public double? Mean => Received == 0 ? null : samples.Sum(s => (s.MeanRttMs ?? 0) * s.Received) / Received;
}
