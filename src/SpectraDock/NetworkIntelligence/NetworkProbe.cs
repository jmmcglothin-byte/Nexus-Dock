using System;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace SpectraDock.NetworkIntelligence
{
    // Read-only alpha foundation. Probe results are not game-server telemetry.
    internal static class NetworkProbe
    {
        internal sealed record Sample(DateTimeOffset Timestamp, string Target,
            int Sent, int Received, double? MeanRttMs, double? MeanRttVariationMs)
        {
            public double ProbeLossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
        }

        public static bool IsApplicationRunning(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return false;
            var processes = Process.GetProcessesByName(processName);
            try { return processes.Length != 0; }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        public static async Task<Sample> MeasureAsync(string target, int count,
            CancellationToken cancellationToken, Action<long?> observeReply = null)
        {
            if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("Target required.", nameof(target));
            if (count < 2 || count > 20) throw new ArgumentOutOfRangeException(nameof(count));
            using var ping = new Ping();
            int received = 0, pairs = 0;
            double sum = 0, variation = 0;
            long? previous = null;
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var reply = await ping.SendPingAsync(target, 1000).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                observeReply?.Invoke(reply.Status == IPStatus.Success ? reply.RoundtripTime : null);
                if (reply.Status == IPStatus.Success)
                {
                    received++;
                    sum += reply.RoundtripTime;
                    if (previous.HasValue)
                    {
                        variation += Math.Abs(reply.RoundtripTime - previous.Value);
                        pairs++;
                    }
                    previous = reply.RoundtripTime;
                }
                else previous = null;
                if (i + 1 < count)
                    await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
            return new Sample(DateTimeOffset.UtcNow, target, count, received,
                received == 0 ? null : sum / received,
                pairs == 0 ? null : variation / pairs);
        }
    }
}
