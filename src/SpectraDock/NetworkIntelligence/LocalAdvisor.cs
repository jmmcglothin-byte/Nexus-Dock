using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SpectraDock.NetworkIntelligence;

// Providers get aggregated diagnostics only. No remote provider or entitlement is enabled.
internal enum Capability { CloudAdvice, MultiPath }
internal interface IEntitlements { bool Allows(Capability capability); }
internal sealed class FreeTier : IEntitlements { public bool Allows(Capability capability) => false; }
internal record Metrics(double Rtt, double? Jitter, double Loss);
internal interface ICloudAdvisor
{
    Task<string> RecommendAsync(Metrics metrics, CancellationToken token);
}

internal sealed class LocalAdvisor
{
    public record Model(int Count, double Mean, double Deviation);
    readonly Dictionary<string, Model> models = new();
    readonly string file;

    public LocalAdvisor(string path)
    {
        file = path;
        if (path == null || !File.Exists(path)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, Model>>(File.ReadAllText(path));
            if (saved is { Count: <= 128 }) models = saved;
        }
        catch (Exception) { StorageWarning = "History unreadable. Learning in memory."; file = null; }
    }

    public string StorageWarning { get; private set; }

    public string Evaluate(string app, NetworkProbe.Sample sample, bool learn)
    {
        if (sample.Received == 0) return "No ICMP replies. Check connectivity or try another target.";
        if (sample.ProbeLossPercent > 0) return "Missing replies. Compare a wired connection and check ICMP filtering.";
        if (sample.MeanRttVariationMs > 15) return "High jitter. Pause competing uploads and retest.";
        if (!learn || app.Length == 0) return "No loss or high jitter in this batch.";
        string key = app.ToLowerInvariant() + "|" + sample.Target;
        double rtt = sample.MeanRttMs.Value;
        if (!models.TryGetValue(key, out var prior) || prior == null)
        {
            if (models.Count >= 128) models.Clear();
            prior = new Model(0, rtt, 0);
        }
        double delta = rtt - prior.Mean;
        bool unusual = prior.Count >= 5 && delta > Math.Max(10, 3 * prior.Deviation);
        var next = new Model(prior.Count + 1, prior.Mean + delta * .15,
            prior.Deviation * .85 + Math.Abs(delta) * .15);
        models[key] = next;
        if (file != null && (next.Count == 5 || next.Count % 15 == 0))
        {
            try
            {
                File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(models));
                File.Move(file + ".tmp", file, true);
                StorageWarning = null;
            }
            catch (Exception) { StorageWarning = "Could not save local history."; }
        }
        if (unusual) return $"Latency is {delta:0} ms above the usual value for {app}. Check background transfers.";
        return next.Count < 5 ? $"Learning typical latency for {app} ({next.Count}/5)." :
            $"Typical latency for {app} is {next.Mean:0.#} ms.";
    }
}
