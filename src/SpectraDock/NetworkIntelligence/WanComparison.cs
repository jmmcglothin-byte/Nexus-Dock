using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace SpectraDock.NetworkIntelligence;

internal static class WanComparison
{
    internal record Result(string Adapter, int Replies, double MeanMs);

    public static string Summarize(Result[] paths)
    {
        if (paths.Length < 2) return "Two active IPv4 adapters with gateways are required.";
        var ranked = paths.OrderByDescending(p => p.Replies).ThenBy(p => p.MeanMs).ToArray();
        string rows = string.Join(Environment.NewLine, ranked.Select(p =>
            $"{p.Adapter}   {p.Replies}/3 connected" + (p.Replies == 0 ? "" : $"   {p.MeanMs:0.#} ms")));
        return rows + Environment.NewLine + (ranked[0].Replies < 3 ? "No consistently reachable path." :
            ranked[1].Replies == 3 && ranked[1].MeanMs - ranked[0].MeanMs < 5 ?
            "Similar connection times. Keep the current path." :
            $"Prefer {ranked[0].Adapter} for this endpoint.");
    }

    public static async Task<string> CompareAsync(CancellationToken token)
    {
        var links = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .Select(n => (n.Name, Properties: n.GetIPProperties()))
            .Where(n => n.Properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .Select(n => (n.Name, Address: n.Properties.UnicastAddresses
                .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address,
                Index: n.Properties.GetIPv4Properties()?.Index))
            .Where(n => n.Address != null && n.Index.HasValue).Take(2).ToArray();
        if (links.Length < 2) return Summarize(Array.Empty<Result>());
        return Summarize(await Task.WhenAll(links.Select(n => Measure(n.Name, n.Address, n.Index.Value, token))));
    }

    static async Task<Result> Measure(string name, IPAddress source, int index, CancellationToken token)
    {
        int replies = 0;
        double sum = 0;
        for (int i = 0; i < 3; ++i)
        {
            token.ThrowIfCancellationRequested();
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            // Windows IP_UNICAST_IF expects an IPv4 interface index in network byte order.
            socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(index));
            socket.Bind(new IPEndPoint(source, 0));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(2000);
            try
            {
                var watch = Stopwatch.StartNew();
                await socket.ConnectAsync(IPAddress.Parse("1.1.1.1"), 443, timeout.Token);
                sum += watch.Elapsed.TotalMilliseconds;
                replies++;
            }
            catch (SocketException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }
        return new Result(name, replies, sum / Math.Max(1, replies));
    }
}
