using System;
using System.Diagnostics;
using System.Net;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SpectraDock.NetworkIntelligence;

internal enum Monitoring { Off, Auto, AlwaysOn }
internal sealed record Options(Monitoring Mode = Monitoring.Off, string Target = "1.1.1.1",
    string Application = "", bool Overlay = false, bool Learn = false, Optimization OptimizationMode = Optimization.Interactive,
    string AuthorizedApp = "", bool TraceUdp = false, bool CollectTcp = false, bool Continuous = false, bool Tune = true, bool AutoUdp = false)
{
    public bool Valid => Enum.IsDefined(Mode) && Enum.IsDefined(OptimizationMode) && Application != null && Application.Length <= 128
        && IPAddress.TryParse(Target, out var address) && address.ToString() == Target
        && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any)
        && !address.IsIPv6Multicast && (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || address.GetAddressBytes()[0] < 224);

    public bool Active(string app) => Mode == Monitoring.AlwaysOn ||
        (Mode == Monitoring.Auto && app.Length > 0 &&
        (Application.Length == 0 || Application.Equals(app, StringComparison.OrdinalIgnoreCase)));

    // Choosing a monitoring target never transfers another executable's QoS consent.
    public Options Prioritize(string app)
    {
        bool reset = OptimizationMode == Optimization.Autonomous &&
            !string.Equals(app, AuthorizedApp, StringComparison.OrdinalIgnoreCase);
        return this with { Application = app, Mode = Mode == Monitoring.Off ? Monitoring.Auto : Mode,
            AuthorizedApp = reset ? "" : AuthorizedApp,
            OptimizationMode = reset ? Optimization.Interactive : OptimizationMode };
    }
}

internal sealed record Report(string App, string Status, NetworkProbe.Sample Sample = null, string Advice = "", Dashboard Dashboard = null,
    NetworkProbe.Sample Game = null, LagReport Lag = null);

// One line a minute in the app's own log, so a match can be reviewed afterwards. Never includes addresses.
internal sealed class MeasurementLog
{
    readonly Action<string> write;
    long next;
    int windows, traced, flows, targets, gameSent, gameReceived, generalSent, generalReceived, routerSent, routerReceived;
    double variation, gameRtt, generalRtt, routerRtt;
    string app;
    public MeasurementLog(Action<string> output) => write = output;
    public void Add(Activity a, bool connected, string trace, Peer server, NetworkProbe.Sample game, NetworkProbe.Sample general, string session, NetworkProbe.Sample router = null)
    {
        if (write == null || a.Pid <= 0) return;
        long now = Environment.TickCount64;
        if (app != a.App) { Clear(); app = a.App; next = now + 60000; }
        windows++;
        if (connected) traced++;
        if (a.Datagram?.Flow != null) { flows++; variation += a.Datagram.Variation; }
        if (server != null) targets++;
        if (game != null) { gameSent += game.Sent; gameReceived += game.Received; gameRtt += (game.MeanRttMs ?? 0) * game.Received; }
        if (general != null) { generalSent += general.Sent; generalReceived += general.Received; generalRtt += (general.MeanRttMs ?? 0) * general.Received; }
        if (router != null) { routerSent += router.Sent; routerReceived += router.Received; routerRtt += (router.MeanRttMs ?? 0) * router.Received; }
        if (now < next) return;
        static string Ping(int sent, int received, double sum) => received == 0 ? $"no replies ({sent} sent)" : $"{sum / received:0.#} ms ({received}/{sent})";
        write($"Network: {app}, {windows} windows, traced {traced}, UDP flow {flows}" + (flows == 0 ? "" : $" (variation {variation / flows:0.#} ms)") +
            $", server known {targets}, server ping {Ping(gameSent, gameReceived, gameRtt)}, general ping {Ping(generalSent, generalReceived, generalRtt)}, router ping {Ping(routerSent, routerReceived, routerRtt)}" +
            (a.Rtt is double rtt ? $", TCP RTT {rtt:0.#} ms" : "") + (connected ? $". Trace {trace}" : ". " + session));
        Clear();
        next = now + 60000;
    }
    void Clear()
    {
        windows = traced = flows = targets = gameSent = gameReceived = generalSent = generalReceived = routerSent = routerReceived = 0;
        variation = gameRtt = generalRtt = routerRtt = 0;
    }
}

internal sealed class MonitorEngine : IDisposable
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);

    static string Foreground()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        if (pid <= 0 || pid == Environment.ProcessId) return "";
        using var process = Process.GetProcessById(pid);
        return process.ProcessName + ".exe";
    }

    readonly CancellationTokenSource stop = new();

    readonly Coach coach;
    readonly ITrial policy;
    public volatile Report Latest = new("", "Off");
    public void Approve(string key) { if (coach != null) coach.Approval = key; }
    public Task Completion { get; } = Task.CompletedTask;
    public string LastReport => coach?.LastReport;

    public MonitorEngine(Options options, Func<string> detector = null, string history = null,
        ITrial trial = null, string sessions = null, Action<string> notify = null,
        Action<string> diagnostics = null)
    {
        if (!options.Valid) throw new ArgumentException("Invalid network settings");
        if (options.Mode == Monitoring.Off) return;
        Latest = new("", "Detecting running applications");
        policy = trial;
        var token = stop.Token;
        coach = new Coach(options, trial, new SessionHistory(null), notify);
        Completion = Task.Run(async () =>
        {
            var monitor = new WindowsActivity();
            using var udp = new UdpActivity(options.TraceUdp && detector == null);
            var advisor = new LocalAdvisor(options.Learn ? history : null);
            var audit = "";
            var tcp = detector == null ? WindowsActivity.TcpSettings(token) : Task.FromResult("");
            var nextAudit = DateTime.MinValue;
            var nextDriverAudit = DateTime.UtcNow.AddMinutes(10);
            var topology = "";
            Peer selectedServer = null;
            var target = new TargetTracker();
            using var service = new TraceClient();
            var summary = new MeasurementLog(diagnostics);
            string tracedServer = null, pathText = "";
            Task<PathTrace.Hop[]> tracing = null;
            PathTrace.Hop[] route = null;
            LagReport lag = null;
            var serverPing = new RecentPing();
            var routerPing = new RecentPing();
            int serverPid = 0;
            try
            {
                if (options.Learn) coach.LoadHistory(sessions);
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        if (detector == null && DateTime.UtcNow >= nextAudit)
                        {
                            try
                            {
                                audit = WindowsActivity.Audit();
                                string links = audit.Substring(audit.IndexOf('\n') + 1);
                                if (tcp.IsCompleted && (DateTime.UtcNow >= nextDriverAudit || topology != "" && topology != links))
                                {
                                    tcp = WindowsActivity.TcpSettings(token);
                                    nextDriverAudit = DateTime.UtcNow.AddMinutes(10);
                                }
                                topology = links;
                            }
                            catch (Exception ex) { audit = "Audit unavailable. " + ex.Message; }
                            nextAudit = DateTime.UtcNow.AddMinutes(1);
                        }
                        string preferred = options.OptimizationMode == Optimization.Autonomous &&
                            PolicyTrial.SafeName(options.AuthorizedApp) ? options.AuthorizedApp : null;
                        ITelemetry helper = (policy as PolicyTrial)?.Helper;
                        Flow[] snapshot = null;
                        bool collectTcp=options.CollectTcp || helper?.SessionCounters==true;
                        string telemetry = collectTcp ? "Enable the session helper for TCP path counters." : "";
                        if (helper?.Connected == true)
                        {
                            try
                            {
                                if (collectTcp)
                                {
                                    telemetry = await helper.Request("Path");
                                    snapshot = System.Text.Json.JsonSerializer.Deserialize<Flow[]>(await helper.Request("Samples"));
                                }
                                else await helper.Request("State");
                            }
                            catch (Exception) { helper = null; }
                        }
                        else helper = null;
                        Activity Capture(bool preview=false) => detector == null ? monitor.Capture(helper?.App ?? options.Application, preferred ?? Foreground(),snapshot,helper?.Pid??0,preview) :
                            new Activity(detector(), 1, "Test", "", "");
                        var a = Capture(true);
                        bool automatic = false;
                        if (helper == null && detector == null && a.Pid > 0 && (options.TraceUdp || options.CollectTcp) && options.Active(a.App))
                        {
                            helper = await service.Follow(a.Pid, a.App, token);
                            automatic = helper != null;
                        }
                        udp.Select(a.Pid);
                        NetworkProbe.Sample sample = null;
                        string failure = null;
                        string gateway = null;
                        NetworkProbe.Sample game=null, local=null;
                        if (options.Active(a.App))
                        {
                            gateway = detector==null ? EndpointProbes.Gateway() : null;
                            var gatewayProbe=EndpointProbes.Measure(gateway,token);
                            var gameProbe=EndpointProbes.Measure(serverPid==a.Pid ? selectedServer?.Address : null,token);
                            try { sample = await NetworkProbe.MeasureAsync(options.Target, 5, token); }
                            catch (System.Net.NetworkInformation.PingException ex)
                            {
                                failure = "ICMP unavailable. " + ex.GetBaseException().Message;
                            }
                            game=await gameProbe;
                            local=await gatewayProbe;
                            if (detector == null)
                            {
                                if (collectTcp && helper != null)
                                {
                                    try
                                    {
                                        telemetry = await helper.Request("Path");
                                        snapshot = System.Text.Json.JsonSerializer.Deserialize<Flow[]>(await helper.Request("Samples"));
                                    }
                                    catch (Exception) { helper = null; snapshot = null; telemetry = "TCP path counters disconnected."; }
                                }
                                var fresh = Capture();
                                if (fresh.Pid != a.Pid) sample = null;
                                a = fresh;
                            }
                        }
                        token.ThrowIfCancellationRequested();
                        udp.Select(a.Pid);
                        var window = udp.ReadWindow();
                        if (helper?.Tracing==true && helper.Pid == a.Pid && helper.Connected)
                        {
                            try { window = System.Text.Json.JsonSerializer.Deserialize<UdpWindow>(await helper.Request("Timing")); }
                            catch (Exception) { window = new("Network tracing disconnected"); }
                        }
                        var next = target.Update(options.Active(a.App) ? a.Pid : 0, options.Active(a.App) ? window.Peers : null, Environment.TickCount64);
                        if (next?.Remote!=selectedServer?.Remote || serverPid!=a.Pid) game=null;
                        selectedServer=next;
                        serverPid=a.Pid;
                        if (next != null && detector == null && next.Address != tracedServer && tracing is not { IsCompleted: false })
                        {
                            tracedServer = next.Address;
                            pathText = "Measuring the route to the game server";
                            route = null;
                            serverPing.Clear();
                            tracing = Task.Run(async () =>
                            {
                                try
                                {
                                    var hops = await PathTrace.Measure(next.Address, token);
                                    diagnostics?.Invoke("Network route: " + PathTrace.Describe(hops) + "   Hops " + PathTrace.Line(hops));
                                    return hops;
                                }
                                catch (Exception ex) when (ex is System.Net.NetworkInformation.PingException or OperationCanceledException or InvalidOperationException) { return Array.Empty<PathTrace.Hop>(); }
                            });
                        }
                        if (tracing?.IsCompletedSuccessfully == true)
                        {
                            route = tracing.Result;
                            pathText = PathTrace.Describe(route);
                        }
                        routerPing.Add(local);
                        if (next != null) serverPing.Add(game);
                        if (next != null && route != null)
                            lag = LagReport.Build(route, routerPing.Mean, serverPing.Mean, EndpointProbes.Wired(), serverPing.Sent, serverPing.Received) ?? lag;
                        string session=helper==null ? options.TraceUdp ? "Automatic tracing unavailable. "+service.Problem : "Tracing off" :
                            automatic ? "Automatic tracing" : "Administrator helper connected";
                        string trace=window.TraceStatus ?? window.Detail;
                        if(trace=="Per-app UDP tracing off") trace="off · enable endpoint discovery for this session";
                        if(trace=="UDP trace active") trace="active · UDP and TCP telemetry permitted";
                        string peers=window.Peers?.Length>0 ? string.Join("\n",window.Peers.Select(p=>p.ToString())) : "No remote ETW events in this window.";
                        string discovery=$"{a.App}   PID {a.Pid}   {session}\nEndpoint discovery · ETW   {trace}\n"+
                            EndpointProbes.Describe(next,game,options.Target,gateway,local,target.Quiet)+(next==null || pathText=="" ? "" : "\nWhere the delay is   "+pathText)+"\n"+peers;
                        if (a.Rtt==null) telemetry+="\nTCP RTT unavailable. "+(a.Tcp==0 ? "No established TCP flow." :
                            !collectTcp ? "TCP counters disabled." : "Waiting for a fresh same-flow RTT counter delta.");
                        a = a with { Discovery=discovery, Datagram = window with { Gateway=local }, Details = a.Details + "\n" + udp.Summary(window.Detail) +
                            (telemetry == "" ? "" : "\n" + telemetry) };
                        string advice = sample == null ? "" : advisor.Evaluate(a.App, sample, options.Learn);
                        var dashboard = coach.Update(a, sample, audit + "\n" +
                            (tcp.IsCompletedSuccessfully ? tcp.Result : "Reading Windows TCP settings..."));
                        Latest = new(a.App, failure ?? (sample == null ? "Auto paused" : "Monitoring"), sample,
                            advice + " " + advisor.StorageWarning, dashboard, game, lag);
                        if (options.Active(a.App)) summary.Add(a, helper != null, trace, next, game, sample, session, local);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                    catch (Exception ex)
                    {
                        policy?.Stop();
                        Latest = new("", "Retrying - " + ex.GetBaseException().Message);
                    }
                    await Task.Delay(2000, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { Latest = new("", "Stopped - " + ex.Message); }
            finally { coach.Finish(); }
        });
    }

    public void Dispose()
    {
        stop.Cancel();
        coach?.Disable();
        stop.Dispose();
    }
}
