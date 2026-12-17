using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SpectraDock.NetworkIntelligence;

internal enum Optimization { Silent, Interactive, Autonomous }
internal enum RestartRequirement { None, NewConnection, Application, Adapter, Windows }
internal record PriorityProfile(string Executable, string Protocol, double ReviewAtMs,
    RestartRequirement Restart, bool Automatic)
{
    public static PriorityProfile For(Activity app, SessionHistory history)
    {
        var prior = history.Rows.Where(x => x.App == app.App && x.Baseline.HasValue)
            .Select(x => x.Baseline.Value).TakeLast(10).ToArray();
        double threshold = prior.Length >= 3 ? Math.Max(30, prior.Average() * 1.3) : 80;
        // Both supported DSCP policies are transient. UDP bindings have no peer RTT.
        return new(app.App, app.Tcp > 0 ? "TCP" : "UDP", threshold, RestartRequirement.None,
            app.Tcp > 0 && PolicyTrial.SafeName(app.App));
    }
}
internal record SessionResult(string App, DateTimeOffset Started, int Seconds, double? Baseline, double? During,
    string Issues, string Actions, bool Competition, string Profile, int TrialSamples = 0, double? ProbeMean = null,
    double? UdpBaseline = null, double? UdpDuring = null, int UdpIntervals = 0,
    double UdpRate = 0, UdpOutcome UdpOutcome = UdpOutcome.Inconclusive, TrafficLoad UdpLoad = TrafficLoad.Unknown, double? QuietVariation = null, TransferSummary Transfers = null, double? UdpAfter = null, int AfterIntervals = 0, double? TcpAfter = null)
{
    public static string Ms(double? value) => value.HasValue ? $"{value:0.#} ms" : "unavailable";
    public override string ToString() => $"{App}   {Started.LocalDateTime:g}   {TimeSpan.FromSeconds(Seconds):g}   {Profile}\n" +
        $"TCP baseline {Ms(Baseline)}   During priority {Ms(During)} ({TrialSamples} intervals)" + (TcpAfter.HasValue ? $"   After removal {Ms(TcpAfter)}" : "") + "\n" +
        (UdpBaseline.HasValue ? $"UDP arrival variation   Baseline {Ms(UdpBaseline)}   During priority {Ms(UdpDuring)} ({UdpIntervals} intervals)   {UdpOutcome}   Background {UdpLoad}\n" : "") +
        (UdpAfter.HasValue ? $"After priority removal   UDP variation {Ms(UdpAfter)} ({AfterIntervals}/3 matched intervals)\n" : "") +
        (QuietVariation.HasValue ? $"Same-flow light-traffic median {Ms(QuietVariation)}\n" : "") +
        (Transfers==null ? "" : Transfers+"\n") +
        $"ICMP mean {Ms(ProbeMean)}\n{Issues}\n{Actions}";
}

internal sealed class SessionHistory
{
    static readonly object gate = new();
    readonly string file;
    public List<SessionResult> Rows { get; private set; } = new();
    public string Warning = "";
    public SessionHistory(string path)
    {
        file = path;
        if (path == null) return;
        lock (gate)
        {
            try { Rows = Load(); }
            catch { Warning = "Session history unreadable. Using memory only."; file = null; }
        }
    }

    List<SessionResult> Load() => File.Exists(file) ?
        (JsonSerializer.Deserialize<List<SessionResult>>(File.ReadAllText(file)) ?? new()).Where(x => x != null).TakeLast(256).ToList() : new();

    public void Add(SessionResult result)
    {
        lock (gate)
        {
            try
            {
                if (file != null) Rows = Load();
                Rows.Add(result);
                if (Rows.Count > 256) Rows.RemoveAt(0);
                if (file == null) return;
                File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(Rows));
                File.Move(file + ".tmp", file, true);
            }
            catch { Warning = "Session history could not be saved."; }
        }
    }

    // Trials start when latency is high, so the baseline alone overstates any gain.
    static double Untreated(SessionResult x) => x.TcpAfter is >0 ? (x.Baseline.Value + x.TcpAfter.Value) / 2 : x.Baseline.Value;

    // Local k-nearest-neighbors regression. Cold starts have no prediction.
    public double? Predict(string app, double baseline, bool competing)
    {
        var matches = Rows.Where(x => x.App == app && x.Baseline > 0 && x.During.HasValue && x.Competition == competing)
            .OrderBy(x => Math.Abs(x.Baseline.Value - baseline)).Take(5).ToArray();
        return matches.Length < 3 ? null : matches.Average(x => 100 * (1 - x.During.Value / Untreated(x)));
    }
}

internal enum SniState { Disabled, Idle, Monitoring, Detected, Discovery, Analysis, Optimizing, Recommendation, Success, Rollback, Degraded }

internal record Dashboard(Activity Traffic, string Audit, string Events, string LastReport, string Decision,
    string ApprovalKey, int? Health, double[] Trend, string TrialStatus, AdapterReview Adapter = null, SniState State = SniState.Idle, int Recommendations = 0);

internal sealed class Coach
{
    readonly Options options;
    readonly ITrial trial;
    SessionHistory history;
    readonly object gate = new();
    bool disabled;
    public void Disable()
    {
        lock (gate) { disabled = true; trial?.Stop(); }
    }
    public void LoadHistory(string file)
    {
        history = new SessionHistory(file);
        lastReport = history.Rows.LastOrDefault()?.ToString();
    }
    readonly Action<string> notify;
    readonly Queue<string> events = new();
    readonly Queue<double> trend = new();
    readonly List<double> before = new(), during = new();
    readonly HashSet<string> issues = new();
    readonly List<string> actions = new();
    Activity active;
    DateTimeOffset started;
    string key, decision = "", pending, lastReport, lastTrial = "";
    bool attempted, running, measuring, competition, warned, completed;
    int missing;
    bool udpTrial, comparingAfter, removedTransition;
    // Set after a removal check confirms a benefit and continuous priority restarts.
    bool confirmed;
    double? control;
    readonly List<double> after = new(3);
    UdpDecision udpDecision;
    UdpOutcome udpOutcome;
    string udpKey;
    PathComparison path = new();
    internal PathComparison ProbePath => path;
    internal bool RequireTransfer { get; init; }
    double? loadedRtt, referenceRtt;
    bool rolledBack, suggested;
    string observedPeer;
    readonly UdpDecision.QuietReference quiet = new();
    double? quietVariation;
    BackgroundRate udpLoad;
    double udpRate, udpTotal;
    double? udpMix;
    int udpIntervals;
    readonly Queue<double> udpBefore = new();
    double trialTotal;
    int trialCount;
    double sum;
    int batches;
    public string LastReport => lastReport;
    public volatile string Approval;

    public Coach(Options settings, ITrial policy, SessionHistory store, Action<string> notification)
    {
        options = settings;
        trial = policy;
        history = store;
        notify = notification;
        lastReport = history.Rows.LastOrDefault()?.ToString();
    }

    void Log(string message, bool important = false, bool action = false)
    {
        events.Enqueue($"{DateTime.Now:T}   {message}");
        if (events.Count > 10) events.Dequeue();
        if (action) actions.Add(message);
        if (important && options.OptimizationMode != Optimization.Silent) notify?.Invoke(message);
    }

    public static int? Score(NetworkProbe.Sample s) => s == null || s.Sent == 0 ? null :
        s.Received == 0 ? 0 : (int)Math.Round(100 - Math.Min(40, (s.MeanRttMs ?? 0) / 5) -
            Math.Min(20, s.MeanRttVariationMs ?? 20) - Math.Min(40, s.ProbeLossPercent * 2));

    public void Finish()
    {
        if (active == null) return;
        if (running) { trial.Stop(); Log("Session ended. Rollback requested.", false, true); }
        if (comparingAfter) Log("Post-removal comparison incomplete at session end.",false,true);
        var result = new SessionResult(active.App, started, (int)(DateTimeOffset.UtcNow - started).TotalSeconds,
            before.Count == 0 ? null : before.Average(), trialCount == 0 ? null : trialTotal / trialCount,
            issues.Count == 0 ? "No issues observed" : string.Join(" / ", issues),
            actions.Count == 0 ? "No adjustments" : string.Join(" / ", actions), competition, active.Profile,
            trialCount, batches == 0 ? null : sum / batches,
            udpTrial ? udpBefore.Average() : null, udpIntervals == 0 ? null : udpTotal / udpIntervals, udpIntervals,
            udpTrial ? udpRate : 0, udpOutcome, udpTrial ? udpLoad.Kind : TrafficLoad.Unknown,
            udpTrial && udpLoad.Kind != TrafficLoad.Light ? quietVariation : null, path.Summary,
            udpTrial && after.Count>0 ? after.Average() : null, after.Count,
            !udpTrial && after.Count>=3 ? after.Average() : null);
        history.Add(result);
        lastReport = result.ToString();
        Log($"Session report ready for {active.App}.");
        active = null;
        running = false;
        pending = Approval = null;
    }

    public Dashboard Update(Activity a, NetworkProbe.Sample sample, string audit)
    {
        bool detected = a.Pid>0 && (a.Pid!=active?.Pid || a.App!=active?.App);
        bool wasComplete = completed && !detected;
        rolledBack=suggested=false;
        if (active?.Pid != a.Pid || active?.App != a.App)
        {
            Finish();
            if (a.App.Length != 0)
            {
                active = a;
                started = DateTimeOffset.UtcNow;
                issues.Clear(); actions.Clear(); before.Clear(); during.Clear(); trend.Clear();
                attempted = measuring = competition = warned = completed = false;
                udpTotal = udpIntervals = 0;
                after.Clear();
                comparingAfter = removedTransition = confirmed = false;
                control = null;
                udpTrial = false;
                udpOutcome = UdpOutcome.Inconclusive;
                udpDecision = null;
                path = new();
                observedPeer=null;
                loadedRtt = referenceRtt = null;
                quiet.Clear();
                quietVariation = null;
                udpBefore.Clear();
                missing = 0;
                trialCount = 0;
                trialTotal = 0;
                sum = batches = 0;
                key = a.FlowKey;
                decision = "";
                Log($"{a.App} detected. {a.Profile} profile. {history.Rows.Count(x => x.App == a.App)} prior sessions.");
                Log(audit.StartsWith("Audit unavailable") ? audit : "Adapter and TCP audit completed. No global settings changed.");
            }
        }
        if (trial != null && lastTrial != trial.Message)
        {
            lastTrial = trial.Message;
            if (lastTrial != "No active trial" || actions.Count > 0)
                Log(lastTrial, lastTrial.StartsWith("Trial failed"), active != null);
        }
        if (active != null)
        {
            if (active.Profile != a.Profile)
            {
                active = a;
                Log("Profile changed to " + a.Profile);
            }
            if (sample?.MeanRttMs is double value)
            {
                sum += value;
                batches++;
                trend.Enqueue(value);
                if (trend.Count > 36) trend.Dequeue();
            }
            if (sample?.ProbeLossPercent > 0 && issues.Add("Missing ICMP replies"))
                Log("Missing ICMP replies. Check target filtering or congestion.", true);
            if (sample?.MeanRttVariationMs > 15 && issues.Add("Elevated ICMP jitter"))
                Log("Probe jitter exceeded 15 ms. Check competing transfers.");
            if (a.Competition != "" && !competition)
            {
                competition = true;
                issues.Add("Concurrent TCP activity");
                Log("Possible contention. " + a.Competition, true);
            }
            path.Observe(a.Datagram, sample, Environment.TickCount64, !running && !comparingAfter && trial?.Busy!=true);
            if (path.Detail.Length>0) a=a with { Details=a.Details+"\n"+path.Detail };
            if (path.Sustained && issues.Add("Sustained ICMP delay during transfers"))
                Log(path.Detail+". This may indicate contention. Game RTT is unknown.");
            if (!running && !attempted) ObserveUdp(a);
            if (options.Tune) Evaluate(a);
            else decision = "Monitoring only. Auto-Tune is off.";
        }
        var adapter = AdapterReview.Evaluate(audit,a,PriorityProfile.For(a,history).ReviewAtMs,before.Count,udpBefore.Count);
        string peer=a.Datagram?.Flow ?? (a.Tcp>0 ? a.FlowKey : null);
        bool discovered=!string.IsNullOrEmpty(peer) && peer!=observedPeer;
        if (!detected) observedPeer=peer;
        int recommendations=adapter.Items.Length+(pending!=null || suggested ? 1 : 0);
        var state=rolledBack ? SniState.Rollback :
            active!=null && completed && !wasComplete ? SniState.Success :
            comparingAfter ? (trial?.Busy==true ? SniState.Rollback : SniState.Analysis) :
            trial?.Busy==true ? SniState.Optimizing :
            detected ? SniState.Detected :
            Score(sample)<45 || active!=null && (path.Sustained || udpBefore.Count>=3) ? SniState.Degraded :
            recommendations>0 ? SniState.Recommendation :
            discovered || a.Udp>0 && options.TraceUdp && a.Datagram is {Flow:null, Sent:>0} ? SniState.Discovery :
            active!=null && !attempted && (before.Count is 1 or 2 || udpBefore.Count is 1 or 2 || path.Elevated>0) ? SniState.Analysis :
            sample!=null || active!=null ? SniState.Monitoring : SniState.Idle;
        return new Dashboard(a, adapter.Details, string.Join("\n", events.Reverse()), lastReport,
            (active == null ? "Waiting for a network application" : decision) + " " + history.Warning,
            pending, Score(sample), trend.ToArray(), trial?.Message, adapter, state, recommendations);
    }

    bool Comparable(UdpWindow w) => w?.Flow != null && w.Flow == udpKey && udpLoad.ComparableForTrial(w.Background) &&
        w.Rate > 0 && Math.Abs(w.Rate - udpRate) <= udpRate * .25 &&
        (udpLoad.Kind==TrafficLoad.Light || w.SimilarMix(udpMix));

    void ObserveUdp(Activity a)
    {
        var w = a.Datagram;
        quietVariation = quiet.Observe(trial?.Busy == true || a.Udp == 0 ? null : w, Environment.TickCount64);
        if (!Comparable(w) || trial?.Busy == true || a.Udp == 0 || w.Variation < 12)
        {
            udpBefore.Clear();
            udpLoad = w?.Background ?? default;
            udpKey = w?.Flow;
            udpRate = w?.Rate ?? 0;
            udpMix = w?.SendsPerReceive;
        }
        if (w?.Flow == null || w.Variation < 12 || a.Udp == 0 || trial?.Busy == true) return;
        udpBefore.Enqueue(w.Variation);
        if (udpBefore.Count > 3) udpBefore.Dequeue();
        if (udpBefore.Count == 3 && issues.Add("Elevated UDP arrival variation"))
            Log("UDP arrival variation sustained above 12 ms. Server pacing can contribute.");
    }

    void EvaluateUdp(Activity a)
    {
        pending = Approval = null;
        before.Clear();
        if (!running)
        {
            decision = $"UDP arrival variation baseline {udpBefore.Count}/3 elevated intervals";
            if (udpBefore.Count < 3 || trial == null || trial.Busy) return;
            if (RequireTransfer && udpLoad.Kind == TrafficLoad.Light)
            {
                decision = "Waiting for background traffic. No priority requested.";
                return;
            }
            if (udpLoad.Kind != TrafficLoad.Light && (!path.StablePressure || quietVariation==null))
            {
                decision = "UDP priority withheld. Need a same-flow light baseline and three stable elevated probe intervals during transfers.";
                return;
            }
            udpDecision = UdpDecision.Assess(udpBefore, options.Learn ? history.Rows : Array.Empty<SessionResult>(),
                a.App, udpRate, DateTimeOffset.UtcNow, udpLoad.Kind, quietVariation);
            if (udpDecision.Hold != null)
            {
                decision = udpDecision.Hold;
                if (issues.Add(udpDecision.SimilarToQuiet ? "Similar UDP variation with and without background traffic" : decision)) Log(decision);
                return;
            }
            if (trial is PolicyTrial real && !real.ReadyFor(a.App,a.Pid))
            {
                decision=real.Permission;
                return;
            }
            lock (gate)
            {
                if (disabled) return;
                attempted = true;
                if (!trial.TryStart(a.App, "UDP"))
                {
                    decision = "UDP trial unavailable. " + trial.Message;
                    Log(decision, false, true);
                    return;
                }
                loadedRtt = path.LoadedMedian;
                referenceRtt = path.Reference;
                running = udpTrial = true;
                decision = $"Requested UDP DSCP 34 for {a.App}. Background {udpLoad.Kind}. Baseline variation {udpDecision.Baseline:0.#} ms. Required drop {udpDecision.RequiredDrop:0.#} ms.";
                if (udpLoad.Kind != TrafficLoad.Light && quietVariation.HasValue)
                    decision += $" Light-traffic median {quietVariation:0.#} ms. ICMP light {path.Reference:0.#} ms, loaded {loadedRtt:0.#} ms.";
                Log(decision, false, true);
            }
            return;
        }
        if (!trial.Busy)
        {
            running = false;
            decision = "UDP trial ended. " + trial.Message;
            Log(decision, true, true);
            return;
        }
        if (a.Udp == 0 || !Comparable(a.Datagram))
        {
            udpOutcome = UdpOutcome.Inconclusive;
            Rollback(a.Datagram?.Flow != null && !udpLoad.ComparableForTrial(a.Datagram.Background)
                ? "Background traffic changed. UDP comparison inconclusive"
                : "UDP flow, send/receive mix, rate or sample quality changed");
            return;
        }
        if (loadedRtt.HasValue && !PressureMatches())
        {
            udpOutcome=UdpOutcome.Inconclusive;
            Rollback("ICMP delay changed or evidence expired. UDP comparison inconclusive");
            return;
        }
        if (!trial.Verified)
        {
            if (measuring) { udpOutcome = UdpOutcome.Inconclusive; Rollback("UDP policy verification lost"); }
            else decision = "Waiting for UDP policy verification";
            return;
        }
        if (!measuring)
        {
            measuring = true;
            decision = "UDP policy verified. Skipping transition interval.";
            Log(decision, false, true);
            return;
        }
        double baseline = udpDecision.Baseline;
        udpTotal += a.Datagram.Variation;
        udpIntervals++;
        during.Add(a.Datagram.Variation);
        if (during.Count > 5) during.RemoveAt(0);
        double mean = during.Average();
        decision = $"UDP arrival variation {baseline:0.#} → {mean:0.#} ms ({during.Count} intervals).";
        if (a.Datagram.Variation > baseline * 1.25 || during.Count >= 3 && !udpDecision.Improved(during))
        {
            udpOutcome = UdpOutcome.Insufficient;
            Rollback("Insufficient improvement. " + decision);
            return;
        }
        if (during.Count < 3) return;
        if (!confirmed)
        {
            // An apparent gain can also come from changing server cadence.
            udpOutcome=UdpOutcome.Inconclusive;
            BeginRemovalCheck();
            return;
        }
        udpOutcome = UdpOutcome.LowerVariation;
        trial.Renew();
        decision += " Continuous priority under review";
    }

    // Trials begin when a measurement is poor, and poor measurements often recover unaided.
    // Withdraw once and measure again before recording any benefit.
    void BeginRemovalCheck()
    {
        comparingAfter=true;
        missing=0;
        Rollback(decision+" Checking performance after priority removal");
    }

    // Every treated interval must beat every untreated one, and both averages must clear the margin.
    internal static bool Confirms(IReadOnlyCollection<double> before, IReadOnlyCollection<double> treated,
        IReadOnlyCollection<double> after, double margin) => before.Count>=3 && treated.Count>=3 && after.Count>=3 &&
        treated.Max()<Math.Min(before.Min(),after.Min()) &&
        Math.Min(before.Average(),after.Average())-treated.Average()>=margin;

    bool PressureMatches() => loadedRtt is double anchor && referenceRtt is double light &&
        path.StablePressure && path.Current is double current &&
        Math.Abs(current-anchor)<=Math.Max(5,(anchor-light)*.30);

    void CompareAfter(Activity a)
    {
        if (trial.Busy && !removedTransition) return;
        bool matched=udpTrial ? a.Udp>0 && Comparable(a.Datagram) && (!loadedRtt.HasValue || PressureMatches()) :
            a.FlowKey==key && (!removedTransition || a.Rtt.HasValue || ++missing<2);
        if (trial.Busy || trial is PolicyTrial {RecoveryPending:true} || !matched)
        {
            comparingAfter=false;
            decision="Removal, flow or load could not be matched. Comparison inconclusive.";
            Log(decision,false,true);
            return;
        }
        if (!removedTransition)
        {
            removedTransition=true;
            decision="Priority removed. Skipping the transition interval.";
            return;
        }
        if (!udpTrial && a.Rtt==null) return;
        missing=0;
        after.Add(udpTrial ? a.Datagram.Variation : a.Rtt.Value);
        decision=$"After priority removal   {after.Count}/3 matched intervals";
        if (after.Count<3) return;
        comparingAfter=false;
        double mean=after.Average();
        double treated=during.Average();
        double initial=udpTrial ? udpDecision.Baseline : before.Average();
        bool lower=udpTrial ? Confirms(udpBefore,during,after,udpDecision.RequiredDrop) : Confirms(before,during,after,initial*.10);
        if (udpTrial) udpOutcome=lower ? UdpOutcome.LowerVariation : UdpOutcome.Inconclusive;
        completed=lower;
        decision=$"{(udpTrial ? "UDP arrival variation" : "TCP RTT")} before {initial:0.#}, during {treated:0.#}, after {mean:0.#} ms. "+
            (lower ? udpTrial ? "Lower variation during priority." : "Lower RTT during priority." : "No consistent advantage over both controls.");
        Log(decision,true,true);
        if (lower) ResumeContinuous(a,mean);
    }

    void ResumeContinuous(Activity a, double untreated)
    {
        if (!options.Continuous || options.OptimizationMode != Optimization.Autonomous ||
            !a.App.Equals(options.AuthorizedApp, StringComparison.OrdinalIgnoreCase)) return;
        lock (gate)
        {
            if (disabled || !trial.TryStart(a.App, udpTrial ? "UDP" : "TCP")) return;
            confirmed=running=true;
            measuring=false;
            missing=0;
            during.Clear();
            control=untreated;
            if (udpTrial) udpDecision=udpDecision with { Baseline=untreated };
            Log("Benefit confirmed. Continuous priority resumed under review.",false,true);
        }
    }

    void Evaluate(Activity a)
    {
        if (comparingAfter) { CompareAfter(a); return; }
        if (udpTrial && !running) return;
        if (udpTrial || (!running && !attempted && options.AutoUdp && options.TraceUdp &&
            options.OptimizationMode == Optimization.Autonomous && PolicyTrial.SafeName(a.App) &&
            a.App.Equals(options.AuthorizedApp, StringComparison.OrdinalIgnoreCase) && udpBefore.Count > 0))
        {
            EvaluateUdp(a);
            return;
        }
        if (running)
        {
            if (!trial.Busy)
            {
                running = false;
                Log("Trial ended. " + trial.Message, true, true);
                decision = "Trial ended";
                return;
            }
            if (a.FlowKey != key) { Rollback("TCP connection changed"); return; }
            if (!trial.Verified)
            {
                if (measuring) Rollback("Policy verification lost");
                else decision = "Waiting for policy verification";
                return;
            }
            if (!measuring)
            {
                measuring = true;
                Log("Verified TCP DSCP 34. Skipping the transition interval.", false, true);
                decision = "Measuring the same TCP connection";
                return;
            }
            if (a.Rtt == null)
            {
                if (++missing >= 2) Rollback("Missing fresh application RTT");
                return;
            }
            missing = 0;
            during.Add(a.Rtt.Value);
            trialTotal += a.Rtt.Value;
            trialCount++;
            if (during.Count > 5) during.RemoveAt(0);
            var baseline = control ?? before.Average();
            var measured = during.Average();
            decision = $"TCP baseline {baseline:0.#} ms   During priority {measured:0.#} ms";
            if (a.Rtt > baseline * 1.25 + 5 || (during.Count >= 3 && measured > baseline * .9))
                Rollback("Insufficient improvement. " + decision);
            else if (during.Count >= 3)
            {
                if (!confirmed) { BeginRemovalCheck(); return; }
                trial.Renew();
                decision += "   Continuous priority under review";
            }
            return;
        }
        if (attempted) return;
        if (a.Datagram?.Flow != null)
        {
            before.Clear(); pending = Approval = null;
            decision = "This game plays over UDP. TCP priority would only affect its background services." +
                (options.AutoUdp ? " Watching UDP conditions." : " Automatic UDP priority is off.");
            return;
        }
        if (a.FlowKey != key)
        {
            before.Clear(); pending = Approval = null; key = a.FlowKey;
        }
        if (a.Rtt == null || trial == null || trial.Busy)
        {
            before.Clear();
            pending = Approval = null;
            decision = trial?.Busy == true ? trial.Message : a.Datagram?.Flow!=null ?
                "UDP timing available. "+(options.AutoUdp ? "Monitoring UDP trial conditions independently of TCP RTT." : "Automatic UDP priority is off.") : a.Tcp == 0 ?
                "UDP binding only. No peer RTT available for validation." :
                "No fresh Windows TCP RTT. Automatic changes withheld.";
            if (!warned) { Log(decision); warned = true; }
            return;
        }
        before.Add(a.Rtt.Value);
        if (before.Count > 5) before.RemoveAt(0);
        if (before.Count < 3) { decision = $"Collecting TCP baseline {before.Count}/3"; return; }
        double mean = before.Average();
        var predicted = history.Predict(a.App, mean, competition);
        var profile = PriorityProfile.For(a, history);
        double threshold = profile.ReviewAtMs;
        if (mean < threshold || predicted < 10 || !profile.Automatic || profile.Restart != RestartRequirement.None)
        {
            pending = Approval = null;
            decision = predicted < 10 ? $"Local model predicts {predicted:0.#}% reduction. Skipping trial." :
                $"No supported adjustment indicated. TCP {mean:0.#} ms, review threshold {threshold:0.#} ms.";
            return;
        }
        if (issues.Add("Elevated TCP RTT")) Log($"TCP {mean:0.#} ms exceeds {threshold:0.#} ms. Consider temporary priority.", true);
        decision = $"Recommend TCP DSCP 34 for {a.App}. " + (predicted.HasValue ?
            $"Local nearest-neighbor estimate {predicted:0.#}% reduction." : "Insufficient trial history for prediction.");
        if (options.OptimizationMode == Optimization.Silent) { suggested=true; return; }
        if (trial is PolicyTrial real && !real.ReadyFor(a.App,a.Pid))
        {
            pending=Approval=null;
            decision+=" "+real.Permission;
            return;
        }
        pending ??= Guid.NewGuid().ToString("N");
        bool approved = options.OptimizationMode == Optimization.Autonomous &&
            string.Equals(options.AuthorizedApp, a.App, StringComparison.OrdinalIgnoreCase);
        if (!approved && Approval != pending) return;
        Approval = pending = null;
        lock (gate)
        {
            if (disabled) return;
            if (!trial.TryStart(a.App))
            {
                attempted = true;
                decision = "Trial unavailable. " + trial.Message;
                Log(decision, false, true);
                return;
            }
            attempted = running = true;
            Log($"Authorized TCP priority requested for {a.App}. No restart.", false, true);
        }
    }

    void Rollback(string reason)
    {
        rolledBack = true;
        trial.Stop();
        running = false;
        decision = reason + ". Rollback requested.";
        Log(decision, true, true);
    }
}
