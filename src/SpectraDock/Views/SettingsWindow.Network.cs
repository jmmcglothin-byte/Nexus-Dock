using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SpectraDock.NetworkIntelligence;
using SpectraDock.Services;

namespace SpectraDock.Views;

internal static partial class NetworkSession
{
    static string FileName => Path.Combine(Log.Folder, "network.json");
    static MonitorEngine engine;
    public static volatile string LastReport;
    public static PolicyTrial Trial { get; private set; }
    static Window overlay;
    static readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    public static Options Current { get; private set; } = new();
    public static Report Latest => engine?.Latest ?? new("", "Off");

    static Action<string> notify;
    public static void Approve(string key) => engine?.Approve(key);

    public static async Task Elevate(Activity selected,bool standard)
    {
        var snapshot = engine;
        var helper = await Task.Run(() => NetworkHelper.Launch(selected.Pid, selected.App, standard || Current.TraceUdp,sessionCounters:standard));
        try
        {
            if (snapshot != engine || Latest.Dashboard?.Traffic.Pid != selected.Pid)
                throw new InvalidOperationException("Selection changed. Helper closed.");
            Trial.Helper?.Dispose();
            Trial.Attach(helper);
        }
        catch { helper.Dispose(); throw; }
    }

    public static void Disconnect()
    {
        Trial?.Stop();
        if (Trial?.Helper is not NetworkHelper helper) return;
        Trial.Helper = null;
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 40 && Trial.Busy; i++) await Task.Delay(250);
            helper.Dispose();
        });
    }

    public static void Start(DockWindow dock)
    {
        notify = message =>
        {
            if (!dock.Dispatcher.HasShutdownStarted)
                dock.Dispatcher.BeginInvoke(new Action(() => dock.Notify(message)));
        };
        timer.Tick += (_, _) =>
        {
            try { RefreshOverlay(); }
            catch (Exception ex) { timer.Stop(); Log.Error("Network overlay", ex); }
        };
        try
        {
            Trial = new PolicyTrial(Log.Folder);
            if (File.Exists(FileName) && JsonSerializer.Deserialize<Options>(File.ReadAllText(FileName)) is { Valid:true } saved)
                Apply(saved, false);
        }
        catch (Exception ex) { Log.Error("Network startup", ex); }
        Trial?.Recover();
    }

    public static void Apply(Options options, bool save = true)
    {
        if (!options.Valid) throw new ArgumentException("Enter a valid unicast IP address and application name.");
        if (save)
        {
            File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(options));
            File.Move(FileName + ".tmp", FileName, true);
        }
        if (engine != null && options == (Current with { Overlay = options.Overlay }))
        {
            Current = options;
            if (options.Overlay && options.Mode != Monitoring.Off) timer.Start();
            else { timer.Stop(); overlay?.Close(); overlay = null; }
            return;
        }
        Stop();
        Current = options;
        engine = new MonitorEngine(options, history: Path.Combine(Log.Folder, "network-history.json"),
            trial: Trial, sessions: Path.Combine(Log.Folder, "network-sessions.json"), notify: notify, diagnostics: Log.Info);
        if (options.Overlay && options.Mode != Monitoring.Off) timer.Start();
    }

    public static void Stop(bool exiting = false)
    {
        timer.Stop();
        Disconnect();
        overlay?.Close();
        overlay = null;
        engine?.Dispose();
        if (engine != null)
            _ = engine.Completion.ContinueWith((_, state) =>
            {
                var report = ((MonitorEngine)state).LastReport;
                if (report != null) LastReport = report;
            }, engine, TaskScheduler.Default);
        if (exiting && engine != null)
            try { engine.Completion.Wait(1500); } catch (Exception ex) { Log.Error("Network shutdown", ex); }
        engine = null;
    }

    public static string Format(NetworkProbe.Sample sample)
    {
        string Ms(double? v) => v.HasValue ? $"{v:0.#} ms" : "--";
        return sample == null ? "No measurements yet" :
            $"RTT  {Ms(sample.MeanRttMs)}     Jitter  {Ms(sample.MeanRttVariationMs)}     ICMP loss  {sample.ProbeLossPercent:0}%";
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    static void RefreshOverlay()
    {
        var report = Latest;
        if (report.Status != "Monitoring" || report.App == "")
        {
            overlay?.Hide();
            return;
        }
        if (overlay == null)
        {
            overlay = new Window {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, ShowActivated = false,
                Background = Brushes.Transparent, ShowInTaskbar = false, Topmost = true,
                SizeToContent = SizeToContent.WidthAndHeight, Left = 16, Top = 16,
                ResizeMode = ResizeMode.NoResize, Focusable = false,
                Content = new TextBlock { Foreground = Ui.Text, Background = new SolidColorBrush(Color.FromArgb(200,12,24,30)),
                    Padding = new Thickness(12,6,12,6) }
            };
            overlay.SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(overlay).Handle;
                SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x080000A0);
            };
        }
        ((TextBlock)overlay.Content).Text = report.Game?.Received > 0 ?
            $"Game server ping  {report.Game.MeanRttMs:0} ms" : "General ping (" + Current.Target + ")    " + Format(report.Sample);
        if (!overlay.IsVisible) overlay.Show();
    }
}

public partial class SettingsWindow
{
    Action _refreshNetwork;
    bool advancedNetwork;
    Options pendingNetwork;

    void SniPreferences()
    {
        SubSection("SNI dock indicators");
        Hint("Hiding or moving the module leaves monitoring unchanged. Metric shows the first enabled item. Expanded shows all selected items in the tooltip if space is limited.");
        Pills("Display",new[]{"Icon","Metric","Expanded"},S.SniDisplay,v=>{S.SniDisplay=v;Changed();Rebuild();});
        Group(S.SniDisplay=="Icon","Select Metric or Expanded to display values.",()=>
        {
            for(int i=0;i<SniDisplay.Labels.Length;i++)
            {
                int bit=1<<i;
                Toggle(SniDisplay.Labels[i],(S.SniIndicators & bit)!=0,v=>{
                    S.SniIndicators=v ? S.SniIndicators|bit : S.SniIndicators & ~bit;
                    Changed();
                });
            }
        });
        SubSection("Network icon");
        bool motion=S.AnimateIcons && SystemParameters.ClientAreaAnimation;
        Locked(Toggle("Enable animated icon",S.SniAnimate,v=>{S.SniAnimate=v;Changed();Rebuild();}),
            !motion,"Enable icon animations in Appearance and animation effects in Windows.");
        Group(!motion || !S.SniAnimate,"Enable animated icons and Windows motion effects first.",()=>
        {
            SliderRow("Animation intensity",10,100,S.SniIntensity,v=>$"{v:0}%",v=>{S.SniIntensity=(int)v;Changed();});
            SliderRow("Animation speed",50,200,S.SniSpeed,v=>$"{v/100:0.00}×",v=>{S.SniSpeed=(int)v;Changed();});
            Toggle("Intelligent state animations",S.SniIntelligent,v=>{S.SniIntelligent=v;Changed();});
        });
        Toggle("Recommendation badge",S.SniBadge,v=>{S.SniBadge=v;Changed();});
        Toggle("Network health feedback",S.SniColors,v=>{S.SniColors=v;Changed();},
            "Show a warning pattern for low probe health or sustained degradation. Probe health measures the configured ICMP target.");
        Hint("The icon follows dock appearance and the existing SignalRGB edge lighting.");
    }

    void PageNetwork(Func<Report> read = null, RunningApplication[] preview = null, Action<Options> applyPreview = null)
    {
        Section("Network intelligence");
        var draft = pendingNetwork ?? NetworkSession.Current;
        var original = NetworkSession.Current;
        pendingNetwork = null;
        Pills("Settings", new[] { "Standard", "Advanced" }, advancedNetwork ? "Advanced" : "Standard",
            v => { pendingNetwork = draft; advancedNetwork = v == "Advanced"; Rebuild(); });
        var state = Hint("");
        state.FontSize = 16;
        state.Foreground = Ui.Text;
        var lag = new LagPanel();
        _root.Children.Add(lag);
        var tune = Ui.Button("Find what's causing my lag");
        tune.HorizontalAlignment = HorizontalAlignment.Stretch;
        tune.FontSize = 17;
        tune.Padding = new Thickness(12);
        tune.Foreground = Mint;
        tune.BorderBrush = Mint;
        _root.Children.Add(tune);
        Hint("Finds your game and its server, then measures the way there while you play. Keeps app names and timings on this PC. It doesn't change any network settings.");
        var decision = Hint("");
        decision.Foreground = Ui.Text;
        var approval = Ui.Button("Approve 60-second TCP priority trial");
        _root.Children.Add(approval);
        var stopTune = Ui.Button("Stop monitoring and roll back");
        _root.Children.Add(stopTune);
        var error = Hint("");
        error.Visibility = Visibility.Collapsed;
        void Save(Options next)
        {
            if (applyPreview != null) { applyPreview(next); return; }
            try { NetworkSession.Apply(next); Rebuild(); }
            catch (Exception ex) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
        }
        tune.Click += (_, _) => Save(NetworkSession.Current with { Mode = Monitoring.Auto, Learn = true, Tune = true, TraceUdp = true, CollectTcp = true });
        stopTune.Click += (_, _) => Save(NetworkSession.Current with { Mode = Monitoring.Off, AuthorizedApp = "" });
        approval.Click += (_, _) =>
        {
            var current = NetworkSession.Latest;
            var key = current.Dashboard?.ApprovalKey;
            if (key != null && MessageBox.Show(this,
                $"Mark outbound TCP traffic for every {current.App} process with DSCP 34 for up to 60 seconds? No restart. Windows QoS permissions required.",
                "Temporary priority", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                NetworkSession.Approve(key);
        };
        Section("Detected applications");
        var priority = Hint("Priority application    " + (NetworkSession.Current.Application.Length == 0 ?
            "Automatic detection" : NetworkSession.Current.Application));
        priority.Foreground = Mint;
        var search = DarkTextBox("", 195);
        search.ToolTip = "Filter by executable name";
        LabeledRow("Find a running app", search);
        var apps = new ListBox
        {
            Height = 108, Foreground = Ui.Text, Background = new SolidColorBrush(Color.FromArgb(50,0,0,0)),
            BorderBrush = Ui.Line, SelectedValuePath = nameof(RunningApplication.Name),
            Padding = new Thickness(3), FontSize = 13
        };
        _root.Children.Add(apps);
        var choose = Ui.Button("Set priority application");
        var automatic = Ui.Button("Use automatic detection");
        var buttons = new WrapPanel();
        buttons.Children.Add(choose);
        buttons.Children.Add(automatic);
        _root.Children.Add(buttons);
        var info = Hint("Selection starts monitoring if off. TCP counts established connections and UDP counts bound ports. Priority trials still require approval.");
        var running = preview ?? Array.Empty<RunningApplication>();
        void Filter()
        {
            string selected = apps.SelectedValue as string ?? NetworkSession.Current.Application;
            apps.ItemsSource = running.Where(p => p.Name.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            apps.SelectedValue = selected;
            choose.IsEnabled = apps.SelectedItem != null;
        }
        apps.SelectionChanged += (_, _) => choose.IsEnabled = apps.SelectedItem != null;
        search.TextChanged += (_, _) => Filter();
        choose.Click += (_, _) =>
        {
            if (apps.SelectedItem is RunningApplication pick)
                Save(NetworkSession.Current.Prioritize(pick.Name));
        };
        automatic.IsEnabled = NetworkSession.Current.Application != "";
        automatic.Click += (_, _) => Save(NetworkSession.Current.Prioritize(""));
        Filter();
        long nextRefresh = 0;
        bool reading = false;
        async void RefreshApps()
        {
            if (preview != null || !apps.IsLoaded || reading || Environment.TickCount64 < nextRefresh || apps.IsMouseOver) return;
            reading = true;
            try
            {
                var list = await Task.Run(WindowsActivity.Applications).ConfigureAwait(false);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (apps.IsLoaded && !list.SequenceEqual(running)) { running = list; Filter(); }
                    reading = false;
                    nextRefresh = Environment.TickCount64 + 8000;
                });
            }
            catch (Exception ex)
            {
                if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (apps.IsLoaded) info.Text = "Could not refresh applications. " + ex.Message;
                    reading = false;
                    nextRefresh = Environment.TickCount64 + 8000;
                }));
            }
        }
        apps.Loaded += (_,_) => RefreshApps();
        Section("Network health");
        var metrics = Hint("");
        metrics.Foreground = Mint;
        metrics.FontSize = 16;
        var chart = new System.Windows.Shapes.Polyline { Stroke = Mint, StrokeThickness = 2, Height = 66,
            Stretch = Stretch.Fill, Margin = new Thickness(2, 5, 2, 5) };
        _root.Children.Add(chart);
        var scale = Hint("");
        Hint("ICMP only. Start at 100. Deduct RTT / 5 (max 40), jitter in ms (max 20, unknown 20), and twice loss % (max 40). No replies scores zero. These are not game-server metrics.");
        var advice = Hint("");
        Section("Automatic endpoint intelligence");
        var discovery=Hint("");
        var traffic = Hint("");
        Section("Adapter recommendations");
        var recommendations = Hint("");
        var recovery = Ui.Button("Verify and clean up pending policy as administrator");
        recovery.Click += async (_,_) =>
        {
            if (NetworkSession.Trial is PolicyTrial trial)
                await Task.Run(trial.RetryCleanupAsync);
        };
        _root.Children.Add(recovery);
        Section("Optimizer activity");
        Hint("Local rules and, after three comparable trials, nearest-neighbor predictions. No cloud AI.");
        var events = Hint("");
        Section("Last session");
        var reportText = Hint("");
        var audit = advancedNetwork ? Hint("") : null;
        _refreshNetwork = () =>
        {
            if (original != NetworkSession.Current && read == null) { pendingNetwork = null; Rebuild(); return; }
            RefreshApps();
            var report = read?.Invoke() ?? NetworkSession.Latest;
            var panel = report.Dashboard;
            var a = panel?.Traffic;
            lag.Show(report.Lag);
            recommendations.Text = panel?.Adapter == null ? "Start monitoring to inspect active adapters." :
                panel.Adapter.Link + "   " + panel.Adapter.Summary;
            recovery.Visibility=NetworkSession.Trial?.RecoveryPending==true ? Visibility.Visible : Visibility.Collapsed;
            if (recovery.Visibility==Visibility.Visible)
                recommendations.Text+="\nCleanup pending. A one-time Windows prompt can verify removal even with monitoring off.";
            state.Text = $"{report.Status}   {report.App}   {a?.Profile}   {NetworkSession.Current.OptimizationMode}";
            decision.Text = string.Join("\n", new[] { panel?.Decision, NetworkSession.Trial?.Status }
                .Where(v => !string.IsNullOrWhiteSpace(v) && v != "No active trial"));
            decision.Visibility = decision.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            approval.Visibility = panel?.ApprovalKey == null ? Visibility.Collapsed : Visibility.Visible;
            stopTune.Visibility = NetworkSession.Current.Mode == Monitoring.Off ? Visibility.Collapsed : Visibility.Visible;
            metrics.Text = (panel?.Health == null ? "" : $"{panel.Health}/100    ") + NetworkSession.Format(report.Sample);
            var points = panel?.Trend;
            chart.Visibility = points?.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (points?.Length > 1)
                chart.Points = new PointCollection(points.Select((y, i) => new Point(i * 10, -y)));
            scale.Text = $"General ICMP to {NetworkSession.Current.Target}   " + (points?.Length > 1 ?
                $"RTT trend   {points.Min():0.#} to {points.Max():0.#} ms" : "");
            advice.Text = report.Advice;
            traffic.Text = a == null ? "" : $"Application TCP RTT   {SessionResult.Ms(a.Rtt)}   {a.Details}\n" +
                (a.Competition != "" ? "Possible competing traffic   " + a.Competition :
                    a.Datagram?.Background.Kind is TrafficLoad.Upload or TrafficLoad.Download or TrafficLoad.Both ?
                    "Concurrent transfers detected. Link saturation unknown." : "No measured contention signal");
            discovery.Text=(a?.Discovery??"Start monitoring and choose an application.")+"\n"+NetworkSession.Trial?.Permission;
            events.Text = panel?.Events ?? "Waiting for measurements";
            reportText.Text = panel?.LastReport ?? NetworkSession.LastReport ?? "Sessions end when the selected app changes or its sockets close.";
            if (audit != null) audit.Text = "Windows configuration audit\n" + panel?.Audit;
        };
        _refreshNetwork();
        var result = Hint("");
        if(advancedNetwork && NetworkSession.Trial!=null)
        {
            Section("Optional administrator helper");
            Hint("Only needed for priority trials. Game server discovery works without it. Choose a priority app above. Windows will ask once. The helper can trace that process if endpoint tracing is enabled and run authorized 60-second priority trials for its executable name. Applying settings closes it.");
            var access = Ui.Button("Enable for this session");
            var disconnect = Ui.Button("Disconnect and roll back");
            _root.Children.Add(access);
            _root.Children.Add(disconnect);
            var helperState = Hint("");
            bool launching = false;
            _refreshNetwork += () =>
            {
                var helper = NetworkSession.Trial.Helper;
                var selected = NetworkSession.Latest.Dashboard?.Traffic;
                bool connected = helper?.Connected == true;
                access.IsEnabled = !launching && !connected && !NetworkSession.Trial.Busy &&
                    selected?.Pid > 0 && PolicyTrial.SafeName(selected.App);
                disconnect.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
                helperState.Text = connected ? $"Connected to {helper.App} (PID {helper.Pid})" :
                    launching ? "Waiting for Windows approval" : $"Not elevated   {selected?.App}";
            };
            access.Click += async (_, _) =>
            {
                var selected = NetworkSession.Latest.Dashboard?.Traffic;
                if (selected == null || launching) return;
                launching = true;
                _refreshNetwork();
                try { await NetworkSession.Elevate(selected,false); result.Text = "Session helper ready"; }
                catch (Exception ex) { result.Text = "Helper unavailable. " + ex.Message; }
                finally { launching = false; _refreshNetwork?.Invoke(); }
            };
            disconnect.Click += (_, _) => NetworkSession.Disconnect();
            _refreshNetwork();
        }
        if (!advancedNetwork) return;
        if (networkOnly) SniPreferences();
        Section("Optimization");
        Pills("Behavior", Enum.GetNames<Optimization>(), draft.OptimizationMode.ToString(),
            v => { pendingNetwork = draft with { OptimizationMode = Enum.Parse<Optimization>(v) }; Rebuild(); });
        Toggle("Auto-Tune decisions",draft.Tune,v=>draft=draft with {Tune=v});
        Toggle("Collect TCP path counters",draft.CollectTcp,v=>draft=draft with {CollectTcp=v},
            "With the administrator helper, enable temporary RTT counters on the selected process only. Leave existing counters in place.");
        Locked(Toggle("Continuous verified priority",draft.Continuous,v=>draft=draft with {Continuous=v},
            "First confirm the benefit by removing priority and measuring again. Then renew for 60 seconds while fresh same-flow TCP RTT or UDP arrival variation stays at least 10% better."),
            draft.OptimizationMode!=Optimization.Autonomous,"Requires Autonomous mode and approval for a named executable.");
        Hint("Silent monitors without notifications or automatic changes. Interactive requests approval. Autonomous may trial TCP and optionally UDP priority only for the authorized executable. Other apps still need approval.");
        if (string.IsNullOrEmpty(draft.AuthorizedApp) && PolicyTrial.SafeName(draft.Application))
            draft = draft with { AuthorizedApp = draft.Application };
        TextRow("Authorize for (example.exe)", draft.AuthorizedApp, v => draft = draft with { AuthorizedApp = v });
        Section("Monitoring");
        Pills("Mode", Enum.GetNames<Monitoring>(), draft.Mode.ToString(),
            v => draft = draft with { Mode = Enum.Parse<Monitoring>(v) }, v => v == "AlwaysOn" ? "Always On" : v);
        Hint("Auto follows running apps with sockets. Always On also probes when none are detected." +
            (draft.Application.Length == 0 ? "" : " Auto filter: " + draft.Application));
        Toggle("Learn local baselines", draft.Learn, v => draft = draft with { Learn = v },
            "Saves executable names and target latency summaries on this PC.");
        Toggle("Trace UDP and TCP endpoints", draft.TraceUdp, v => draft = draft with { TraceUdp = v },
            "Uses the SpectraDock service, so no prompt is needed for each game. Ranks active UDP peers and measures ICMP separately. No payloads or saved peers.");
        Toggle("Allow autonomous UDP priority", draft.AutoUdp, v => draft = draft with { AutoUdp = v },
            "Requires Autonomous mode and app UDP events. Tests DSCP 34 after three stable, elevated intervals, then removes it and measures again before reporting a benefit. Renewal requires a consistent drop of at least 10% (15% during transfers) and the baseline range. During transfers, trials require a recent light-traffic reference and three steady ICMP intervals above it by at least 10 ms, 25% and three median absolute deviations. Shifting transfers end the comparison. Learning pauses retries after three similar unsuccessful trials within 24 hours. Server pacing can affect this metric. It does not measure game latency or loss.");
        Toggle("Network overlay", draft.Overlay, v => draft = draft with { Overlay = v },
            "Top left of the primary screen for windowed and borderless apps.");
        if (advancedNetwork)
        {
            TextRow("Probe IP", draft.Target, v => draft = draft with { Target = v });
            TextRow("Auto filter (example.exe or blank)", draft.Application, v => draft = draft with { Application = v });
        }
        var apply = Ui.Button("Apply monitoring settings");
        _root.Children.Add(apply);
        apply.Click += (_, _) =>
        {
            if (draft.OptimizationMode == Optimization.Autonomous)
            {
                if (!PolicyTrial.SafeName(draft.AuthorizedApp)) { result.Text = "Enter one .exe name for authorization."; return; }
                if (draft.AutoUdp && !draft.TraceUdp) { result.Text = "Enable app UDP events or turn off automatic UDP priority."; return; }
                string protocols = draft.AutoUdp ? "TCP or UDP" : "TCP";
                string duration = draft.Continuous ? "renewable while beneficial until session end" : "up to 60 seconds per session";
                if (MessageBox.Show(this, $"Allow automatic {protocols} DSCP 34 trials for all {draft.AuthorizedApp} processes, {duration}, including future sessions? No restart.",
                    "Authorize automatic priority", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            }
            else draft = draft with { AuthorizedApp = "" };
            Save(draft);
        };
        if (!advancedNetwork || NetworkSession.Trial == null) return;
        Section("Experimental: temporary priority");
        Hint("No test so far has shown this lowers ping. It can only help when traffic is queuing. Uses the selected priority app. Marks outbound packets with DSCP 34 for up to 60 seconds. Requires Windows QoS permissions. Routers may ignore markings. No restart for TCP or UDP. Manual trials expire automatically and do not establish improvement. Applying settings ends the trial.");
        string protocol = "UDP";
        Pills("Protocol", new[] { "UDP", "TCP" }, protocol, v => protocol = v);
        var start = Ui.Button("Try priority for 60 seconds");
        var stop = Ui.Button("Roll back");
        var row = new WrapPanel();
        row.Children.Add(start);
        row.Children.Add(stop);
        _root.Children.Add(row);
        var trial = NetworkSession.Trial;
        var status = Hint(trial.Status);
        _refreshNetwork += () => status.Text = trial.Status;
        start.Click += (_, _) =>
        {
            var app = NetworkSession.Current.Application;
            var report = NetworkSession.Latest;
            if (!trial.ReadyFor(app,report.Dashboard?.Traffic.Pid??0)) { result.Text=trial.Permission; return; }
            if (!app.Equals(report.App, StringComparison.OrdinalIgnoreCase) ||
                !PolicyTrial.Eligible(app, protocol, report.Sample))
            {
                result.Text = "Choose a priority app with active sockets above and wait for five successful probes.";
                return;
            }
            if (MessageBox.Show(this, $"Apply temporary {protocol} priority to all processes named {app}?",
                "Network intelligence", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                try { trial.Begin(app, protocol, report.Sample); result.Text = ""; }
                catch (Exception ex) { result.Text = ex.Message; }
            }
        };
        stop.Click += (_, _) => trial.Stop();
        Section("Dual-WAN comparison");
        Hint("Makes three TCP connections to 1.1.1.1 on port 443 through each of the first two eligible Ethernet or Wi-Fi adapters. Both may share one ISP. Routes stay unchanged.");
        var compare = Ui.Button("Compare connections");
        _root.Children.Add(compare);
        var comparison = Hint("");
        compare.Click += async (_, _) =>
        {
            using var cancellation = new CancellationTokenSource();
            void Cancel(object sender, RoutedEventArgs args) => cancellation.Cancel();
            compare.Unloaded += Cancel;
            compare.IsEnabled = false;
            comparison.Text = "Comparing paths...";
            try { comparison.Text = await Task.Run(() => WanComparison.CompareAsync(cancellation.Token)); }
            catch (OperationCanceledException) { comparison.Text = "Cancelled"; }
            catch (Exception ex) { comparison.Text = ex.Message; }
            finally { compare.Unloaded -= Cancel; compare.IsEnabled = true; }
        };
    }
}
