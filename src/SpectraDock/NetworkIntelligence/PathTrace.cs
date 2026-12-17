using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace SpectraDock.NetworkIntelligence;

// Shows where delay builds up between this PC and the game server, by asking each router on the way to answer.
// Timings only. Router addresses are used to tell home from provider equipment, then discarded.
internal static class PathTrace
{
    internal record Hop(int Number, double? Ms, bool Home, bool Server);

    public static async Task<Hop[]> Measure(string server, CancellationToken token, int limit = 24)
    {
        var target = IPAddress.Parse(server);
        var hops = new List<Hop>();
        var payload = new byte[32];
        int silent = 0;
        for (int ttl = 1; ttl <= limit && silent < 6; ttl++)
        {
            double? best = null;
            bool home = false, arrived = false;
            for (int i = 0; i < 3; i++)
            {
                token.ThrowIfCancellationRequested();
                using var ping = new Ping();
                var clock = Stopwatch.StartNew(); // Windows reports no round trip for an expired probe
                var reply = await ping.SendPingAsync(target, 800, payload, new PingOptions(ttl, true)).ConfigureAwait(false);
                double ms = clock.Elapsed.TotalMilliseconds;
                if (reply.Status is not (IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimeExceeded)) continue;
                best = Math.Min(best ?? double.MaxValue, ms);
                home = Private(reply.Address);
                arrived |= reply.Status == IPStatus.Success;
                await Task.Delay(50, token).ConfigureAwait(false);
            }
            silent = best == null ? silent + 1 : 0;
            hops.Add(new Hop(ttl, best, home, arrived));
            if (arrived) break;
        }
        return hops.ToArray();
    }

    internal static bool Private(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and <= 31;
    }

    // Providers use private addresses too. Home ends at the first gap in replies or jump in delay.
    internal static Hop HomeEdge(Hop[] hops)
    {
        Hop home = null;
        foreach (var hop in hops)
        {
            if (hop.Ms is not double ms || !hop.Home || hop.Server || home != null && ms - home.Ms > 10) break;
            home = hop;
        }
        return home;
    }

    // Home router, then the first provider router that answers, then the furthest point reached.
    public static string Describe(Hop[] hops)
    {
        var seen = hops.Where(h => h.Ms != null).ToArray();
        if (seen.Length == 0) return "No router on the way answered.";
        var home = HomeEdge(hops);
        var provider = seen.FirstOrDefault(h => h.Number > (home?.Number ?? 0) && !h.Server);
        var end = seen[^1];
        return (home == null ? "Home network not visible" : $"Home network {home.Ms:0.#} ms") +
            (provider == null ? "" : $"   Internet provider {provider.Ms:0.#} ms") +
            (end.Server ? $"   Game server {end.Ms:0.#} ms" : $"   Last router that answered {end.Ms:0.#} ms (hop {end.Number})");
    }

    public static string Line(Hop[] hops) => string.Join(" ", hops.Select(h => h.Number + ":" + (h.Ms is double ms ? $"{ms:0.#}" + (h.Home ? "p" : "") + (h.Server ? "*" : "") : "-")));
}
