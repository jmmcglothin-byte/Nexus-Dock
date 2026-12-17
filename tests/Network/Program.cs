using SpectraDock.NetworkIntelligence;

if (args.FirstOrDefault() == "--network-helper") { Environment.ExitCode = NetworkHelper.Serve(args); return; }
if(args.SequenceEqual(new[]{"--local-echo"})) { await EndpointTest.Echo(); return; }
if(args.SequenceEqual(new[]{"--endpoint-test","--elevate"})) { await EndpointTest.Run(); return; }
if (args.FirstOrDefault()=="--wan-practice" && args.Contains("--elevate"))
{
    Environment.ExitCode=await WanPractice.Run(args.Contains("--allow-priority"),args.Contains("--capped-download"),args.Contains("--sustained-download"),args.Contains("--external-load"),args.Contains("--alternate-reference"));
    return;
}
if (args.SequenceEqual(new[]{"--udp-withdrawal"})) { await QueueComparison.Run(true); return; }
if (args.SequenceEqual(new[]{"--udp-queue"})) { await QueueComparison.Run(); return; }
if (args.Length==3 && args[0]=="--practice-dscp" && int.TryParse(args[1],out int adapterIndex) &&
    adapterIndex>0 && args[2]=="--elevate")
{
    Environment.ExitCode=await PracticeTrial.Run(adapterIndex);
    return;
}
if (args.SequenceEqual(new[]{"--practice-qos","--elevate"}))
{
    Environment.ExitCode = await PracticeTrial.Run();
    return;
}
if (args.FirstOrDefault() == "--udp-comparison")
{
    Environment.ExitCode = await UdpComparison.Run(args[1],args.Contains("--elevate"));
    return;
}
if (args.FirstOrDefault() == "--observe-loopback")
{
    Environment.ExitCode = await GameObservation.Loopback(args.Contains("--elevate"));
    return;
}
if (args.FirstOrDefault() == "--observe-game" && args.Length >= 2)
{
    Environment.ExitCode = await GameObservation.Run(args[1],args.Contains("--elevate"));
    return;
}
if (args.Contains("--session-test")) { await SessionTest.Run(); return; }
if (args.Contains("--path-test")) { await SessionTest.Run(true,args.Contains("--elevate")); return; }
if (args.Contains("--field-test")) { await FieldTest.Run(args.Last(), args.Contains("--elevate")); return; }
if (args.Contains("--benchmark")) { await HelperBenchmark.Run(args.Contains("--elevate")); return; }
if (args.Contains("--live-qos")) { await LiveQos.Run(); return; }
if (args.Contains("--live-policy")) { await LiveQos.ValidatePolicy(); return; }
void Check(bool pass, string name)
{
    if (!pass) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
var auto = new Options(Monitoring.Auto, "127.0.0.1", "game.exe");
Check(!new Options().Active("game.exe") && !auto.Active("") && auto.Active("GAME.exe") && !auto.Active("other.exe"), "mode matching");
Check(!new Options(Target:"bad").Valid && !new Options(Target:"255.255.255.255").Valid, "invalid targets");
Check(new NetworkProbe.Sample(default, "", 5, 3, 0, null).ProbeLossPercent == 40, "loss");
using var engine = new MonitorEngine(auto, () => "game.exe");
using var broken = new MonitorEngine(auto, () => throw new Exception("test"));
for (int i = 0; i < 90 && engine.Latest.Sample == null; i++) await Task.Delay(100);
Check(broken.Latest.Status.Contains("test"), "worker fault isolation");
Check(engine.Latest.Sample is { Received:5, MeanRttMs: >=0, MeanRttVariationMs: >=0 }, "live loopback RTT and jitter " + engine.Latest.Status);
var advisor = new LocalAdvisor(null);
var good = new NetworkProbe.Sample(default, "localhost", 5, 5, 10, 1);
for (int i = 0; i < 5; i++) advisor.Evaluate("a", good, true);
Check(advisor.Evaluate("a", good with { MeanRttMs = 50 }, true).Contains("above"), "adaptive baseline");
Check(advisor.Evaluate("b", good, true).Contains("1/5"), "per app isolation");
Check(!new FreeTier().Allows(Capability.CloudAdvice), "cloud default denied");
var recent = good with { Timestamp = DateTimeOffset.UtcNow };
Check(PolicyTrial.Eligible("game.exe", "UDP", recent) && PolicyTrial.Eligible("game.exe", "TCP", recent), "trial protocols");
Check(!PolicyTrial.Eligible("*.exe", "TCP", recent) && !PolicyTrial.Eligible("game.exe", "All", recent)
    && !PolicyTrial.Eligible("game.exe", "UDP", good) && !PolicyTrial.Eligible("game.exe", "UDP", recent with { Received = 4 }), "trial guardrails");
Check(WanComparison.Summarize(new WanComparison.Result[] { new("A",2,5), new("B",3,30) }).Contains("Prefer B"), "WAN reliability before latency");
Check(WanComparison.Summarize(new WanComparison.Result[] { new("A",3,25), new("B",3,27) }).Contains("Similar"), "WAN near tie");
Check(WanComparison.Summarize(Array.Empty<WanComparison.Result>()).Contains("required"), "missing adapters");
using var cancelled = new CancellationTokenSource();
cancelled.Cancel();
try { await NetworkProbe.MeasureAsync("127.0.0.1", 2, cancelled.Token); throw new Exception("probe ignored cancellation"); }
catch (OperationCanceledException) { Console.WriteLine("PASS cancelled probe"); }
string history = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
try
{
    var local = new LocalAdvisor(history);
    for (int i = 0; i < 5; i++) local.Evaluate("example.exe", good, true);
    Check(new LocalAdvisor(history).Evaluate("example.exe", good with { MeanRttMs = 70 }, true).Contains("above"), "saved learning");
    File.WriteAllText(history, "{");
    Check(new LocalAdvisor(history).StorageWarning != null, "corrupt history fallback");
}
finally { File.Delete(history); }
Check(System.Text.Json.JsonSerializer.Deserialize<Options>(System.Text.Json.JsonSerializer.Serialize(auto)) == auto, "settings round trip");
var detector = new WindowsActivity();
var names = new Dictionary<int,string> { [10]="play.exe", [11]="sync.exe" };
var flows = new[] {new Flow(10,"local","peer",10,400),new Flow(10,"port",null),new Flow(11,"second","other",3,33,100)};
var first = detector.Select(flows,names,"play.exe","sync.exe",1000);
Check(first.Pid==10 && first.Tcp==1 && first.Udp==1 && first.Rtt==null, "background PID and protocol profile");
flows[0] = flows[0] with { Count=12, Sum=500 };
flows[2] = flows[2] with { Bytes=500100 };
var second = detector.Select(flows,names,"","",3000);
Check(second.Rtt==50 && second.Competition.Contains("sync.exe"), "fresh TCP RTT and competing bytes");
Check(detector.Select(flows,names,"","",5000).Rtt==null, "stale RTT excluded");
using (var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0))
using (var client = new System.Net.Sockets.TcpClient())
using (var udp = new System.Net.Sockets.UdpClient(0))
{
    listener.Start();
    await client.ConnectAsync((System.Net.IPEndPoint)listener.LocalEndpoint);
    using var peer = await listener.AcceptTcpClientAsync();
    Check(WindowsActivity.Read(true,false).Any(f => f.Pid==Environment.ProcessId && f.Remote==listener.LocalEndpoint.ToString()),"live TCP owner and peer");
    Check(WindowsActivity.Read(false,false).Any(f => f.Pid==Environment.ProcessId && f.Local==udp.Client.LocalEndPoint.ToString()),"live UDP owner and binding");
}
Check(WindowsActivity.Audit().Contains("RTO"), "Windows TCP audit");
var app = new Activity("play.exe", 7, "TCP", "", "", "same", 100, 1);
var notifications = new List<string>();
var fake = new FakeTrial();
var sessions = new SessionHistory(null);
var settings = new Options(Monitoring.Auto, OptimizationMode:Optimization.Autonomous, AuthorizedApp:"play.exe");
var coach = new Coach(settings, fake, sessions, notifications.Add);
for(int i=0;i<3;i++) coach.Update(app, good,"");
Check(fake.Busy && fake.Calls==1, "authorized automatic TCP trial");
coach.Update(app,good,"");
coach.Update(app with { Rtt=135 }, good,"");
Check(!fake.Busy && fake.Stops==1 && notifications.Any(x=>x.Contains("Rollback")), "regression rollback and notification");
coach.Finish();
Check(sessions.Rows.Single().Actions.Contains("Rollback") && sessions.Rows[0].Baseline==100, "post-session report");
fake = new FakeTrial();
coach = new Coach(settings with {OptimizationMode=Optimization.Interactive}, fake,sessions,null);
Dashboard view=null;
for(int i=0;i<4;i++) view=coach.Update(app,good,"");
Check(!fake.Busy && view.ApprovalKey!=null,"interactive requires consent");
coach.Approval="stale";
view=coach.Update(app,good,"");
Check(!fake.Busy,"stale consent rejected");
coach.Approval=view.ApprovalKey;
coach.Update(app,good,"");
Check(fake.Busy,"interactive approval accepted");
coach.Update(app,good,"");
coach.Update(app with {FlowKey="different"}, good,"");
Check(!fake.Busy,"changed flow stops trial");
coach.Finish();
foreach(bool returns in new[]{true,false})
{
    fake=new FakeTrial();
    var controls=new SessionHistory(null);
    coach=new Coach(settings,fake,controls,null);
    for(int i=0;i<4;i++) coach.Update(app,good,"");
    for(int i=0;i<3;i++) view=coach.Update(app with {Rtt=75},good,"");
    Check(!fake.Busy && fake.Stops==1 && view.State==SniState.Rollback,"TCP priority withdrawn before claiming improvement");
    for(int i=0;i<4;i++) view=coach.Update(app with {Rtt=returns?100:75},good,"");
    Check((view.State==SniState.Success)==returns && view.Decision.Contains(returns?"Lower RTT":"No consistent"),
        "TCP benefit requires latency to return after removal "+returns);
    coach.Finish();
    Check(fake.Calls==1 && controls.Rows.Last() is {During:75,UdpAfter:null} row && row.TcpAfter==(returns?100:75),"matched TCP control saved");
    if(returns) sessions.Add(controls.Rows.Last());
}
foreach(var mode in Enum.GetValues<Optimization>())
{
    fake=new FakeTrial();
    notifications.Clear();
    coach=new Coach(settings with {OptimizationMode=mode,AuthorizedApp="other.exe"},fake,sessions,notifications.Add);
    for(int i=0;i<4;i++) coach.Update(app,good,"");
    Check(!fake.Busy && (mode!=Optimization.Silent || notifications.Count==0),mode+" respects scope");
}
fake=new FakeTrial();
coach=new Coach(settings,fake,sessions,null);
for(int i=0;i<4;i++) coach.Update(app with {Rtt=null},good with {MeanRttMs=500},"");
Check(!fake.Busy,"ICMP cannot authorize TCP change");
Check(Coach.Score(good)==97 && Coach.Score(good with {Received=0})==0 && Coach.Score(null)==null,"transparent score");
var file=Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")+".json");
try
{
    var store=new SessionHistory(file);
    for(int i=0;i<3;i++) store.Add(sessions.Rows.Last() with {During=105});
    var loaded=new SessionHistory(file);
    Check(loaded.Predict("play.exe",100,false)<0 && loaded.Predict("other.exe",100,false)==null,"persistent per-app regression");
    coach=new Coach(settings,fake,loaded,null);
    for(int i=0;i<4;i++) view=coach.Update(app,good,"");
    Check(!fake.Busy && view.Decision.Contains("Skipping"),"learned avoidance");
}
finally { File.Delete(file); }

Check(sessions.Rows[0].During==135 && sessions.Rows[0].TrialSamples==1,"early regression preserved");
fake = new FakeTrial();
coach = new Coach(settings, fake, new SessionHistory(null), null);
for (int i=0;i<7;i++) coach.Update(app,good,"");
Check(fake.Stops==1,"no measurable improvement rolls back");
fake = new FakeTrial();
coach = new Coach(settings, fake, new SessionHistory(null), null);
for (int i=0;i<4;i++) coach.Update(app,good,"");
for (int i=0;i<2;i++) coach.Update(app with { Rtt=null },good,"");
Check(fake.Stops==1,"missing measurements roll back");
var audit = await WindowsActivity.TcpSettings(CancellationToken.None);
Check(audit.Contains("Auto-tuning") && audit.Contains("RSS"),"Windows TCP profile and offload audit");
var liveAdapter=AdapterReview.Evaluate(audit,app,80,3);
Console.WriteLine(liveAdapter.Link+"   "+liveAdapter.Summary);
Check(audit.Contains("---SNI---") && !liveAdapter.Summary.Contains("could not be read"),"driver inventory parsed");
var tcpProfile=PriorityProfile.For(app,sessions);
var udpProfile=PriorityProfile.For(app with {Tcp=0,Udp=1},sessions);
Check(tcpProfile.Automatic && !udpProfile.Automatic && tcpProfile.Restart==RestartRequirement.None && udpProfile.Restart==RestartRequirement.None,"profile restart and UDP safety");
var learned=new SessionHistory(null);
for (int i=0;i<3;i++) learned.Add(sessions.Rows[0] with {Baseline=50});
Check(PriorityProfile.For(app,learned).ReviewAtMs==65 && PriorityProfile.For(app with {App="different.exe"},learned).ReviewAtMs==80,"application-specific review threshold");
using (var stats = new UdpActivity(false))
{
    stats.Select(42);
    byte[] v4 = {42,0,0,0,64,0,0,0,192,0,2,1,127,0,0,1,1,187,2,0};
    stats.Record(42,v4);
    Check(stats.Drain().Contains("1 sent   0 received   64 B   Latest peer 192.0.2.1:443"),"UDP IPv4 send metadata");
    var v6 = new byte[44];
    v6[0]=42; v6[4]=80; v6[39]=1; v6[43]=53;
    stats.Record(59,v6);
    Check(stats.Drain().Contains("0 sent   1 received   80 B   Latest peer [::1]:53"),"UDP IPv6 receive metadata");
    byte[] incoming = {42,0,0,0,64,0,0,0,127,0,0,1,192,0,2,1,2,0,1,187};
    for (int i=0;i<50;i++)
    {
        stats.Record(42,v4);
        stats.Record(43,incoming,30*i+8*(i%2));
    }
    Check(stats.ReadWindow() is { Variation:16, Rate: > 30, Flow:not null, SendsPerReceive:1 } &&
        stats.ReadWindow().Flow==null,"UDP arrival variation and single-use drain");
    for (int i=0;i<50;i++)
    {
        stats.Record(42,v4);
        stats.Record(43,incoming,30*i,3000);
    }
    Check(stats.ReadWindow().Flow==null,"stale UDP batch excluded");
    stats.Record(42,v4);
    stats.Select(43);
    stats.Record(42,v4);
    stats.Record(42,v4.AsSpan(0,4));
    Check(!stats.Drain().Contains("peer"),"PID isolation and truncated event rejection");
}
using (var stats = new UdpActivity(true))
using (var sink = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,0)))
using (var source = new System.Net.Sockets.UdpClient(0))
{
    stats.Select(Environment.ProcessId);
    stats.Summary();
    for (int i=0;i<16;i++)
    {
        await source.SendAsync(new byte[]{1},1,(System.Net.IPEndPoint)sink.Client.LocalEndPoint);
        await sink.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2));
    }
    await Task.Delay(1500);
    var summary=stats.Summary();
    Console.WriteLine(summary);
    Check(summary.Contains("All Windows UDP"),"live UDP system counters");
}
fake=new FakeTrial();
coach=new Coach(settings,fake,new SessionHistory(null),null);
for (int i=0;i<4;i++) coach.Update(app,good,"");
fake.Lost=true;
coach.Update(app,good,"");
Check(fake.Stops==1,"lost verification rollback");
Check(NetworkHelper.Serve(new[]{"--network-helper","invalid","1","2","trace"})==2,
    "helper rejects malformed channel");
Check(NetworkHelper.Serve(new[]{"--network-helper",Guid.NewGuid().ToString("N"),"1","2","unknown"})==2,
    "helper rejects unknown operation");
try
{
    using var wrong = await NetworkHelper.Launch(Environment.ProcessId,"WrongTarget.exe",false,false);
    throw new Exception("Unexpected helper launch");
}
catch (InvalidOperationException) { Console.WriteLine("PASS stale PID selection rejected before launch"); }
Check(new Options().Prioritize("play.exe").Active("play.exe"),"priority selection starts Auto");
var switched=settings.Prioritize("other.exe");
Check(switched.AuthorizedApp=="" && switched.OptimizationMode==Optimization.Interactive &&
    !switched.Active("play.exe") && switched.Active("other.exe"),"priority change resets previous authorization");
Check(settings.Prioritize("play.exe").OptimizationMode==Optimization.Autonomous &&
    settings.Prioritize("").Active("other.exe"),"same-app authorization and automatic selection");
var runningApps=WindowsActivity.Applications();
Check(runningApps.Length>0 && runningApps.All(p=>p.Processes>0 && p.Tcp>=0 && p.Udp>=0) &&
    runningApps.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==runningApps.Length,"live running app groups");
string Inventory(string[] choices) => "---SNI---"+System.Text.Json.JsonSerializer.Serialize(new[]{
    new PhysicalLink("Test","Model","Vendor","1","Ethernet",true,new[]{
        new AdapterSetting("*InterruptModeration","Moderation","Enabled",choices),
        new AdapterSetting("*RSS","Receive scaling","Disabled",new[]{"Enabled","Disabled"})})});
string inventory=Inventory(new[]{"Enabled","Disabled"});
Check(AdapterReview.Evaluate(inventory,app,80,3).Items.Single().Restart==RestartRequirement.Adapter,"disruptive adapter advice classified");
Check(AdapterReview.Evaluate(inventory,app with {Competition="Other"},80,3).Items.Single().Proposed=="Enabled","contention and RSS");
Check(AdapterReview.Evaluate(Inventory(new[]{"Enabled"}),app,80,3).Items.Length==0,"unsupported adapter option withheld");
Check(AdapterReview.Evaluate(inventory,app,120,3).Items.Length==0 && AdapterReview.Evaluate(inventory,app,80,2).Items.Length==0,"historical threshold and insufficient evidence");
var trialId=Guid.NewGuid();
Check(PolicyTrial.ReadId(trialId.ToString("N"))==trialId && PolicyTrial.ReadId(System.Text.Json.JsonSerializer.Serialize(
    new PolicyTrial.Recovery(trialId,"test.exe","TCP",DateTimeOffset.Now)))==trialId,"legacy and structured crash journal");
try { PolicyTrial.ReadId("{}"); throw new Exception("bad journal accepted"); }
catch(InvalidDataException) { Console.WriteLine("PASS invalid journal rejected"); }
fake=new FakeTrial();
coach=new Coach(settings with {Continuous=true},fake,new SessionHistory(null),null);
for(int i=0;i<4;i++) coach.Update(app,good,inventory);
for(int i=0;i<3;i++) coach.Update(app with {Rtt=70},good,inventory);
for(int i=0;i<4;i++) coach.Update(app,good,inventory);
Check(fake.Calls==2 && fake.Busy && fake.Renewals==0,"continuous priority resumes only after a confirmed benefit");
for(int i=0;i<9;i++) coach.Update(app with {Rtt=70},good,inventory);
Check(fake.Renewals==6,"continuous renewal after three good intervals");
for(int i=0;i<5;i++) coach.Update(app with {Rtt=110},good,inventory);
Check(fake.Stops==2 && !fake.Busy,"rolling regression ends renewal");
fake=new FakeTrial();
coach=new Coach(settings with {Tune=false},fake,new SessionHistory(null),null);
for(int i=0;i<5;i++) coach.Update(app,good,inventory);
Check(fake.Calls==0,"monitor-only bypasses Auto-Tune");
using(var counters=new WindowsActivity.TcpCounters(-1))
{
    int changes=0;
    counters.Visit("external",0,true,b=>{changes++;return 0;});
    counters.Visit("denied",5,false,b=>{changes++;return 0;});
    Check(changes==0,"existing and inaccessible counters untouched");
}
var udpOptions = settings with { AutoUdp=true, TraceUdp=true, Continuous=true };
var stream = app with { Tcp=0, Udp=1, Rtt=null, Datagram=new UdpWindow("", "private-peer", 16, 40) };
foreach (var blocked in new[]{ settings, udpOptions with {TraceUdp=false}, udpOptions with {AutoUdp=false},
    udpOptions with {AuthorizedApp="other.exe"}, udpOptions with {OptimizationMode=Optimization.Interactive},
    udpOptions with {Tune=false}, udpOptions with {OptimizationMode=Optimization.Silent} })
{
    fake=new FakeTrial();
    coach=new Coach(blocked,fake,new SessionHistory(null),null);
    for(int i=0;i<5;i++) coach.Update(stream,good,inventory);
    Check(fake.Calls==0,"UDP authorization gate");
}
foreach (var changed in new UdpWindow[]{null, stream.Datagram with {Flow="different"},
    stream.Datagram with {Rate=65}, stream.Datagram with {Variation=24}})
{
    fake=new FakeTrial();
    var records=new SessionHistory(null);
    coach=new Coach(udpOptions,fake,records,null);
    for(int i=0;i<3;i++) view=coach.Update(stream,null,inventory);
    Check(fake.Protocol=="UDP" && fake.Busy && view.Adapter.Items.Single().Proposed=="Disabled","sustained UDP evidence and adapter review");
    coach.Update(stream,null,inventory);
    for(int i=0;i<3;i++) coach.Update(stream with {Datagram=stream.Datagram with {Variation=10}},null,inventory);
    Check(fake.Renewals==0 && !fake.Busy,"UDP priority withdrawn before claiming improvement");
    for(int i=0;i<4;i++) coach.Update(stream,null,inventory);
    for(int i=0;i<4;i++) coach.Update(stream with {Datagram=stream.Datagram with {Variation=10}},null,inventory);
    Check(fake.Calls==2 && fake.Renewals==1,"UDP renewal after verified improvement only");
    coach.Update(stream with {Datagram=changed},null,inventory);
    Check(fake.Stops==2 && !fake.Busy,"UDP lost evidence or regression rollback");
    coach.Finish();
    Check(records.Rows.Single() is {Baseline:null, During:null, UdpBaseline:16, UdpIntervals:>=3} && coach.LastReport.Contains("UDP arrival variation") && !coach.LastReport.Contains("private-peer"),"UDP isolated from TCP history and peer redacted");
}
fake=new FakeTrial();
coach=new Coach(udpOptions,fake,new SessionHistory(null),null);
for(int i=0;i<7;i++) coach.Update(stream,null,inventory);
Check(fake.Stops==1 && fake.Renewals==0,"unchanged UDP timing rolls back");
// An untreated Predecessor sample changed pacing mid-session. Replay against a fake policy.
fake=new FakeTrial();
coach=new Coach(udpOptions,fake,new SessionHistory(null),null);
foreach(var (rate,variation) in new[]{(13.1,18.2),(14.1,18.8),(14.4,18.3),(34.7,16.0),
    (30.0,4.2),(30.2,6.3),(30.4,5.2),(30.0,3.5)})
    coach.Update(stream with {Datagram=stream.Datagram with {Rate=rate,Variation=variation}},null,inventory);
Check(fake.Calls==1 && fake.Stops==1 && fake.Renewals==0,"Predecessor pacing transition cannot validate priority");
var now = DateTimeOffset.UtcNow;
var observation = sessions.Rows.First() with { App=stream.App, Started=now.AddHours(-1), UdpBaseline=16,
    UdpRate=40, UdpLoad=TrafficLoad.Light, UdpDuring=16, UdpIntervals=3, UdpOutcome=UdpOutcome.Insufficient };
var stable = new double[]{16,16,16};
var rule = UdpDecision.Assess(stable,Array.Empty<SessionResult>(),stream.App,40,now);
Check(!rule.Improved(new(){4,16,16}) && rule.Improved(new(){14,14,15}),"one fast window cannot justify renewal");
var noisy = UdpDecision.Assess(new double[]{14,16,18},Array.Empty<SessionResult>(),stream.App,40,now);
Check(noisy.RequiredDrop==4 && !noisy.Improved(new(){13,13,13}) && noisy.Improved(new(){12,12,12}),"UDP improvement must clear baseline spread");
foreach(var different in new[]{observation with {App="other.exe"},observation with {UdpRate=60},
    observation with {UdpBaseline=25},observation with {Started=now.AddHours(-25)},
    observation with {UdpOutcome=UdpOutcome.Inconclusive},observation with {UdpOutcome=UdpOutcome.LowerVariation},
    observation with {UdpIntervals=2}})
    Check(UdpDecision.Assess(stable,new[]{observation,observation,different},stream.App,40,now).Hold==null,
        "UDP pause excludes unrelated, incomplete or successful evidence");
fake=new FakeTrial();
coach=new Coach(udpOptions,fake,new SessionHistory(null),null);
foreach(double variation in new[]{12,24,14})
    view=coach.Update(stream with {Datagram=stream.Datagram with {Variation=variation}},null,inventory);
Check(fake.Calls==0 && view.Decision.Contains("unstable"),"unstable baseline withholds trial");
for(int i=0;i<3;i++) coach.Update(stream,null,inventory);
Check(fake.Calls==1,"stable baseline releases hold");
coach.Finish();
var udpFile=Path.GetTempFileName();
try
{
    File.WriteAllText(udpFile,"[]");
    for(int pass=0;pass<5;pass++)
    {
        fake=new FakeTrial();
        coach=new Coach(udpOptions with {Learn=pass!=4},fake,new SessionHistory(udpFile),null);
        for(int i=0;i<7;i++) view=coach.Update(stream,null,inventory);
        coach.Finish();
        Check(pass==3 ? fake.Calls==0 && view.Decision.Contains("paused") : fake.Calls==1,
            "persistent UDP retry control and learning opt-out "+pass);
    }
}
finally {File.Delete(udpFile);}
var upload=new BackgroundRate(500,15);
Check(upload.Kind==TrafficLoad.Upload && upload.Matches(new(700,20)) && !upload.Matches(new(1500,20)) &&
    !upload.Matches(new(10,500)) && !upload.Matches(new(500,500)), "direction and magnitude guard");
using(var counters=new UdpActivity(false))
{
    counters.Select(42);
    counters.Background(10,42,1000000);
    counters.Background(59,43,1000000);
    counters.Record(42,new byte[]{42,0,0,0,64,0,0,0,192,0,2,1,127,0,0,1,1,187,2,0});
    Check(counters.ReadWindow().Background is {Up:0,Down:>0} && counters.ReadWindow().Background==default,
        "other PID traffic only and background reset");
}
var loadedRule=UdpDecision.Assess(stable,new[]{observation,observation,observation},stream.App,40,now,TrafficLoad.Upload);
Check(loadedRule.Hold==null && !loadedRule.Improved(new(){14,14,14}) && loadedRule.Improved(new(){13,13,13}),
    "light history isolated and stronger improvement required under load");
var simulatedTime=DateTimeOffset.UtcNow.AddSeconds(-3);
NetworkProbe.Sample Probe(double rtt) => new(simulatedTime=simulatedTime.AddMilliseconds(1),"test",5,5,rtt,1);
foreach(var shift in new[]{new BackgroundRate(0,0),new BackgroundRate(1200,0),new BackgroundRate(350,0),new BackgroundRate(10,500)})
{
    fake=new FakeTrial();
    var records=new SessionHistory(null);
    coach=new Coach(udpOptions,fake,records,null);
    for(int i=0;i<3;i++) coach.Update(stream with {Datagram=stream.Datagram with {Variation=6}},Probe(25),inventory);
    var busyStream=stream with {Datagram=stream.Datagram with {Background=upload}};
    var eased=busyStream with {Datagram=busyStream.Datagram with {Variation=12}};
    for(int i=0;i<15;i++) coach.Update(i<4 || i is >=7 and <11 ? busyStream : eased,Probe(50),inventory);
    Check(fake.Calls==2 && fake.Renewals==1,"consistent improvement with competing uploads renews");
    coach.Update(stream with {Datagram=stream.Datagram with {Background=shift,Variation=5}},null,inventory);
    coach.Finish();
    Check(fake.Stops==2 && records.Rows.Single() is {UdpLoad:TrafficLoad.Upload,UdpOutcome:UdpOutcome.Inconclusive},
        "changed traffic invalidates UDP outcome and triggers rollback");
}
fake=new FakeTrial();
coach=new Coach(udpOptions,fake,new SessionHistory(null),null);
foreach(double variation in new[]{7.76,4.47,5.52,5.53,5.96,6.5,9.74})
    coach.Update(stream with {Datagram=stream.Datagram with {Variation=variation}},null,inventory);
Check(fake.Calls==0,"observed practice timing alone would not trigger automatic QoS");
var reference=new UdpDecision.QuietReference();
var quietWindow=stream.Datagram with {Variation=9};
reference.Observe(quietWindow,0);
reference.Observe(quietWindow with {Variation=40},100);
Check(reference.Observe(quietWindow,200)==9,"same-flow median resists one spike");
Check(reference.Observe(quietWindow with {Background=upload},120201)==null,"expired light samples excluded");
foreach(var changed in new[]{quietWindow with {Flow="replacement"},quietWindow with {Rate=55},null})
{
    for(int i=0;i<3;i++) reference.Observe(quietWindow,130000+i);
    Check(reference.Observe(changed,130004)==null,"quiet reference invalidated on missing or changed flow");
}
foreach(var light in new[]{8,11})
{
    fake=new FakeTrial();
    var records=new SessionHistory(null);
    coach=new Coach(udpOptions,fake,records,null);
    for(int i=0;i<3;i++) coach.Update(stream with {Datagram=quietWindow with {Variation=light}},Probe(25),inventory);
    for(int i=0;i<3;i++) view=coach.Update(stream with {Datagram=stream.Datagram with {Background=upload,Variation=13}},Probe(50),inventory);
    Check(light==8 ? fake.Calls==1 : fake.Calls==0 && view.Decision.Contains("withheld"),
        "same-flow reference distinguishes load-associated change from normal pacing");
    coach.Finish();
    Check(records.Rows.Single().QuietVariation==(light==8 ? 8 : (double?)null),"only relevant reference persisted");
}
Check(upload.ComparableForTrial(new(600,30)) && !upload.ComparableForTrial(new(350,30)),
    "moderate transfer drop cannot masquerade as improvement");
fake=new FakeTrial();
coach=new Coach(udpOptions,fake,new SessionHistory(null),null);
foreach(double variation in new[]{5.30,7.82,3.51,9.58,5.18,7.82})
    coach.Update(stream with {Datagram=stream.Datagram with {Variation=variation}},null,inventory);
Check(fake.Calls==0,"Alpha 10 practice replay requires no autonomous change");
var headers=GameHeaders.Parse("45000/192.0.2.2:7777");
var owner=new Flow(42,"0.0.0.0:45000",null);
Check(headers!=null && headers.Owned(42,new[]{owner}) && !headers.Owned(42,new[]{owner,owner with {Pid=11}}) &&
    !headers.Owned(42,Array.Empty<Flow>()),"exclusive UDP port ownership");
Check(GameHeaders.Parse("bad/endpoint")==null && GameHeaders.Parse("45/127.0.0.1:53")==null &&
    GameHeaders.Parse("45/[::1]:53")==null,"capture target validation");
var marked=Enumerable.Repeat("34",10).ToArray();
Check(GameHeaders.Verified(marked,34) && !GameHeaders.Verified(marked,0) &&
    !GameHeaders.Verified(marked.Take(9).ToArray(),34) && !GameHeaders.Verified(marked.Append("0").ToArray(),34),
    "reject partial or mixed DSCP evidence");
var pressureStream=stream with {Datagram=stream.Datagram with {Background=upload}};
foreach(var interruption in new[]{"drop","spike","missing","partial","target","stale","repeat"})
{
    fake=new FakeTrial();
    coach=new Coach(udpOptions,fake,new SessionHistory(null),null);
    for(int i=0;i<3;i++) coach.Update(stream with {Datagram=quietWindow},Probe(25),inventory);
    for(int i=0;i<3;i++) coach.Update(pressureStream,Probe(27),inventory);
    Check(fake.Calls==0,"transfer without matching ICMP delay withheld");
    for(int i=0;i<2;i++) coach.Update(pressureStream,Probe(45),inventory);
    Check(fake.Calls==0,"short delay burst insufficient");
    var elevated=Probe(45);
    coach.Update(pressureStream,elevated,inventory);
    Check(fake.Calls==1,"sustained paired delay qualifies");
    var next=interruption switch {
        "drop"=>Probe(25), "spike"=>Probe(80), "missing"=>null, "partial"=>Probe(45) with {Received=4},
        "target"=>Probe(45) with {Target="other"}, "stale"=>Probe(45) with {Timestamp=DateTimeOffset.UtcNow.AddMinutes(-1)},
        _=>elevated
    };
    view=coach.Update(pressureStream,next,inventory);
    Check(fake.Stops==1 && view.Decision.Contains("inconclusive"),"path evidence rollback "+interruption);
}
var comparison=new PathComparison();
for(int i=0;i<3;i++) comparison.Observe(quietWindow,Probe(20),i,true);
for(int i=0;i<3;i++) comparison.Observe(pressureStream.Datagram,Probe(50),3+i,true);
comparison.Observe(pressureStream.Datagram,Probe(55),7,false);
Check(comparison.Summary is {Light:3,Loaded:3,Delayed:1,LightProbe:20,LoadedProbe:50,LightUdp:9,LoadedUdp:16},
    "session summary excludes active priority");
comparison.Observe(pressureStream.Datagram,Probe(50),120005,true);
Check(!comparison.Sustained && comparison.Reference==null,"expired ICMP baseline withheld");
fake=new FakeTrial();
coach=new Coach(udpOptions,fake,new SessionHistory(null),null){RequireTransfer=true};
for(int i=0;i<5;i++) coach.Update(stream,Probe(20),inventory);
Check(fake.Calls==0,"WAN practice forbids light-traffic trials");
Check(WanPractice.StopForDelay(33,null) && !WanPractice.StopForDelay(33,82) &&
    WanPractice.StopForDelay(33,83) && WanPractice.StopForDelay(110,150),"bounded download latency guard");
var replayRtt=new[]{31.6,34.8,33,32.8,35.8,29.2,29.8,45,44,41.6,46.2,45.8,47.4,42.2,36.2,24.8,29,24};
var replayUdp=new[]{3.40,4.99,3.95,6.60,3.74,3.48,5.28,3.98,4.65,4.58,4.88,3.50,7.25,6.08,5.19,4.89,5.13,6.72};
var replayDown=new[]{25,16,19,1738,1850,2004,1915,1643,1495,2161,1436,20,57,18,44,50,19,22};
fake=new FakeTrial();
coach=new Coach(udpOptions,fake,new SessionHistory(null),null);
int longest=0;
for(int i=0;i<replayRtt.Length;i++)
{
    var timing=quietWindow with {Variation=replayUdp[i],Background=new BackgroundRate(20,replayDown[i])};
    coach.Update(stream with {Datagram=timing},Probe(replayRtt[i]),inventory);
    longest=Math.Max(longest,coach.ProbePath.Elevated);
}
Check(fake.Calls==0 && longest==2 && coach.ProbePath.Summary is {Light:10,Loaded:8,Delayed:0},
    "Predecessor WAN replay withholds priority across transient delay");
var jittery=new PathComparison();
foreach(var ms in new[]{15,25,35}) jittery.Observe(quietWindow,Probe(ms),1,true);
for(int i=0;i<3;i++) jittery.Observe(pressureStream.Datagram,Probe(40),2+i,true);
Check(!jittery.Sustained && jittery.DelayThreshold==30,"noisy reference raises sustained delay threshold");
var fluctuating=new PathComparison();
for(int i=0;i<3;i++) fluctuating.Observe(quietWindow,Probe(25),i,true);
foreach(int ms in new[]{45,92,46}) fluctuating.Observe(pressureStream.Datagram,Probe(ms),10,true);
Check(fluctuating.Sustained && !fluctuating.StablePressure && fluctuating.LoadedMedian==46,
    "isolated loaded spike cannot anchor priority");
foreach(int ms in new[]{47,45}) fluctuating.Observe(pressureStream.Datagram,Probe(ms),15,true);
Check(fluctuating.StablePressure && fluctuating.LoadedMedian==46,"steady delay establishes median anchor");
fake=new FakeTrial();
coach=new Coach(udpOptions,fake,new SessionHistory(null),null);
var emptyApp=new Activity("",0,"","","");
Check(coach.Update(emptyApp,null,"").State==SniState.Idle && coach.Update(emptyApp,good,"").State==SniState.Monitoring,
    "idle and monitoring states");
Check(coach.Update(stream,good,"").State==SniState.Detected &&
    coach.Update(stream,good,"").State==SniState.Discovery,"detection and observed endpoint states");
Check(coach.Update(stream,good,"").State==SniState.Optimizing,"optimization state");
coach.Update(stream,good,"");
for(int i=0;i<3;i++) view=coach.Update(stream with {Datagram=stream.Datagram with {Variation=10}},good,"");
Check(view.State==SniState.Rollback,"removal check state");
for(int i=0;i<4;i++) view=coach.Update(stream,good,"");
Check(view.State==SniState.Success && coach.Update(stream with {Datagram=null},good,"").State==SniState.Rollback,
    "confirmed improvement and rollback states");
coach=new Coach(settings with {OptimizationMode=Optimization.Interactive},new FakeTrial(),new SessionHistory(null),null);
coach.Update(app,good,"");
coach.Update(app,good,"");
view=coach.Update(app,good,"");
Check(view.State==SniState.Recommendation && view.Recommendations==1,"recommendation badge from pending approval");
Check(coach.Update(app,good with {Received=0}, "").State==SniState.Degraded,"probe health state");
coach=new Coach(udpOptions,new FakeTrial(),new SessionHistory(null),null);
coach.Update(stream with {Datagram=quietWindow},good,"");
coach.Update(stream with {Datagram=quietWindow},good,"");
Check(coach.Update(stream,good,"").State==SniState.Analysis,"collecting UDP baseline state");
foreach (var outcome in new[]{"returns","persists","shift","interrupt"})
{
    fake=new FakeTrial();
    var rows=new SessionHistory(null);
    coach=new Coach(udpOptions with {Continuous=false},fake,rows,null);
    for(int i=0;i<3;i++) coach.Update(stream with {Datagram=quietWindow},Probe(25),inventory);
    for(int i=0;i<4;i++) coach.Update(pressureStream,Probe(45),inventory);
    var improved=pressureStream with {Datagram=pressureStream.Datagram with {Variation=10}};
    for(int i=0;i<3;i++) view=coach.Update(improved,Probe(45),inventory);
    Check(fake.Stops==1 && !fake.Busy && view.State==SniState.Rollback,"withdraw before claiming loaded benefit");
    coach.Update(improved,Probe(45),inventory);
    if(outcome!="interrupt")
        for(int i=0;i<3;i++) view=coach.Update(outcome=="persists"?improved:pressureStream,Probe(outcome=="shift"?26:45),inventory);
    coach.Finish();
    var row=rows.Rows.Single();
    Check(fake.Calls==1 && row.UdpOutcome==(outcome=="returns"?UdpOutcome.LowerVariation:UdpOutcome.Inconclusive) &&
        row.AfterIntervals==((outcome=="returns"||outcome=="persists")?3:0),"matched post-removal outcome "+outcome);
}
var matchedGame=pressureStream with {Datagram=pressureStream.Datagram with {SendsPerReceive=2}};
foreach(bool afterRemoval in new[]{false,true})
{
    fake=new FakeTrial();
    var rows=new SessionHistory(null);
    coach=new Coach(udpOptions with {Continuous=false},fake,rows,null);
    for(int i=0;i<3;i++) coach.Update(stream with {Datagram=quietWindow},Probe(25),inventory);
    for(int i=0;i<4;i++) coach.Update(matchedGame,Probe(45),inventory);
    if(afterRemoval)
        for(int i=0;i<4;i++) coach.Update(matchedGame with {Datagram=matchedGame.Datagram with {Variation=10}},Probe(45),inventory);
    coach.Update(matchedGame with {Datagram=matchedGame.Datagram with {SendsPerReceive=1}},Probe(45),inventory);
    coach.Finish();
    Check(fake.Stops==1 && rows.Rows.Single() is {UdpOutcome:UdpOutcome.Inconclusive, AfterIntervals:0},
        "game input cadence invalidates loaded trial or withdrawal");
}
Check(matchedGame.Datagram.SimilarMix(2.2) && !matchedGame.Datagram.SimilarMix(null),"matched game send/receive mix");
var endpointBook=new EndpointDiscovery();
for(int n=0;n<3;n++)
{
    string ip=n==2?"192.0.2.8":"192.0.2.7";
    for(int i=0;i<100;i++)
    {
        endpointBook.Record(false,System.Net.IPAddress.Parse(ip),7777,i%2==0,80,i*30);
        endpointBook.Record(true,System.Net.IPAddress.Parse(ip),443,false,1500,i*30);
        endpointBook.Record(false,System.Net.IPAddress.Parse(ip),53,i%2==0,60,i*30);
    }
    var observed=endpointBook.Drain(3000);
    var chosen=EndpointDiscovery.Select(observed);
    Check(observed.Length==3 && (n==1 ? chosen?.Port==7777 && chosen.Bytes==8000 : chosen==null),
        "PID window ranking, DNS exclusion and transition "+n);
    if(n==1)
    {
        var failed=Probe(10) with {Target=ip,Received=0,MeanRttMs=null};
        string line=EndpointProbes.Describe(chosen,failed,"general",null,null);
        Check(line.Contains("192.0.2.7:7777") && line.Contains("unavailable") && line.Contains("general"),
            "blocked ICMP retains gameplay and independent general probe");
    }
}
Check(WindowsActivity.TimeoutText(uint.MaxValue)=="unavailable","RTO sentinel");
Check(detector.Select(Enumerable.Range(0,5).Select(i=>new Flow(11,"new"+i,"web")).Append(flows[0]).ToArray(),
    names,"play.exe","",6000).Competition=="","connection count is not measured traffic");
Check(AdapterReview.Evaluate(inventory,app,80,1).Summary.Contains("Insufficient"),"adapter rationale");
var denied=new PolicyTrial(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")));
Check(!denied.TryStart("test.exe","UDP") && !denied.Busy && !denied.RecoveryPending,"no unauthorized local QoS fallback");
foreach(bool localDelay in new[]{false,true})
{
    var paths=new PathComparison();
    for(int i=0;i<6;i++)
    {
        var sample=Probe(i<3?20:50);
        var gateway=sample with {Target="gateway",MeanRttMs=i>=3 && localDelay?28:2};
        paths.Observe((i<3?quietWindow:pressureStream.Datagram) with {Gateway=gateway},sample,i*4000,true);
    }
    Check(paths.StablePressure!=localDelay && paths.LocalDelay==localDelay,"separate gateway elevation from possible WAN delay "+localDelay);
}
// Server bursts are one update. Perfect pacing must never look degraded, and real jitter must still show.
UdpWindow Paced(double hz,int burst,double jitter)
{
    using var timing=new UdpActivity(false);
    timing.Select(42);
    byte[] outbound={42,0,0,0,64,0,0,0,192,0,2,1,127,0,0,1,30,97,2,0};
    byte[] inbound={42,0,0,0,64,0,0,0,127,0,0,1,192,0,2,1,2,0,30,97};
    int tick=0;
    for(double at=0;at<4000;at+=1000/hz,tick++)
    {
        double shift=tick%3==0?jitter:0;
        for(int n=0;n<burst;n++) timing.Record(43,inbound,at+shift+n*.2);
        timing.Record(42,outbound,at+shift+1);
    }
    return timing.ReadWindow();
}
foreach(double hz in new[]{20d,30,60,128})
    foreach(int burst in new[]{1,2,3,8})
        Check(Paced(hz,burst,0) is {Flow:not null, Variation: <1},$"steady {hz} Hz server with {burst} datagrams per update");
Check(Paced(30,2,20).Variation>12,"delayed updates still raise arrival variation");
coach=new Coach(new Options(Monitoring.Auto,Learn:true),null,new SessionHistory(null),null);
for(int i=0;i<6;i++) view=coach.Update(stream with {Datagram=Paced(30,2,0)},good,inventory);
Check(view.State!=SniState.Degraded && view.Adapter.Items.Length==0,"steady burst server is not degraded and needs no adapter change");

// A policy without any effect must rarely be reported as a benefit.
var random=new Random(7);
double Normal() => Math.Sqrt(-2*Math.Log(1-random.NextDouble()))*Math.Cos(2*Math.PI*random.NextDouble());
int noEffectTrials=0, noEffectClaims=0, realTrials=0, realClaims=0;
foreach(bool effective in new[]{false,true})
    for(int run=0;run<2000;run++)
    {
        fake=new FakeTrial();
        coach=new Coach(settings,fake,new SessionHistory(null),null);
        bool claimed=false;
        for(int i=0;i<40;i++)
        {
            double rtt=Math.Max(10,100*(1+.15*Normal()))*(effective && fake.Busy?.5:1);
            claimed|=coach.Update(app with {Rtt=rtt},good,"").State==SniState.Success;
        }
        if(effective) { realTrials+=fake.Calls; if(claimed) realClaims++; }
        else { noEffectTrials+=fake.Calls; if(claimed) noEffectClaims++; }
    }
Check(noEffectTrials>1500 && noEffectClaims<noEffectTrials*.05,$"ineffective policy claims {noEffectClaims}/{noEffectTrials}");
Check(realTrials>1500 && realClaims>realTrials*.8,$"effective policy confirmed {realClaims}/{realTrials}");

// Endpoint persistence, brief contacts and target stability.
void Play(EndpointDiscovery book,string ip,int port=7777)
{
    for(int i=0;i<240;i++) book.Record(false,System.Net.IPAddress.Parse(ip),port,i%2==0,100,100+i*16);
}
foreach(int silent in new[]{30000,60000})
{
    var book=new EndpointDiscovery();
    var tracker=new TargetTracker();
    Peer held=null;
    long clock=0;
    for(int i=0;i<3;i++) { Play(book,"192.0.2.7"); held=tracker.Update(42,book.Drain(4000),clock+=4000); }
    Check(held?.Address=="192.0.2.7" && !tracker.Quiet,"gameplay target established");
    for(int t=0;t<silent;t+=5000) held=tracker.Update(42,book.Drain(5000),clock+=5000);
    Check((held!=null)==(silent==30000) && tracker.Quiet==(silent==30000),$"target after {silent/1000} quiet seconds");
    Play(book,"192.0.2.7");
    Check((tracker.Update(42,book.Drain(4000),clock+=4000)!=null && !tracker.Quiet)==(silent==30000),"return after silence "+silent);
    Check(tracker.Update(43,null,clock)==null,"process change clears target");
}
{
    var book=new EndpointDiscovery();
    Peer[] seen=null;
    for(int n=0;n<3;n++)
    {
        for(int i=0;i<200;i++) book.Record(false,System.Net.IPAddress.Parse("198.51.100."+(i+1)),3478,true,60,i*.1);
        Play(book,"192.0.2.7");
        seen=book.Drain(4000);
    }
    Check(seen.Length<=64 && EndpointDiscovery.Select(seen)?.Address=="192.0.2.7","brief contacts cannot crowd out gameplay");
    var tracker=new TargetTracker();
    tracker.Update(42,seen,0);
    var rival=EndpointDiscovery.Select(seen) with {Address="192.0.2.9",Frequency=500};
    Check(tracker.Update(42,seen.Prepend(rival).ToArray(),4000).Address=="192.0.2.7","qualifying target is not replaced by a busier peer");
    Check(tracker.Update(42,new[]{rival},8000).Address=="192.0.2.9","replacement accepted once the target stops");
}

// Recovery records clear without a helper only when Windows has restarted since.
var records2=Directory.CreateTempSubdirectory().FullName;
try
{
    string record=Path.Combine(records2,"network-trial.id");
    foreach(string text in new[]{"","{","null",Guid.NewGuid().ToString("N")})
    {
        File.WriteAllText(record,text);
        var guard=new PolicyTrial(records2);
        Check(!guard.RetireOldRecord(DateTime.UtcNow.AddHours(-1)) && guard.RecoveryPending,"record from this Windows session kept");
        Check(guard.RetireOldRecord(DateTime.UtcNow.AddHours(1)) && !guard.RecoveryPending,"record from before a restart is cleared");
    }
}
finally { Directory.Delete(records2,true); }

// Automatic tracing accepts only processes in the caller's own session.
int here=System.Diagnostics.Process.GetCurrentProcess().SessionId;
Check(TraceHost.Target(Environment.ProcessId.ToString(),Math.Max(1,here)+7)==0 && TraceHost.Target("4",here)==0 &&
    TraceHost.Target("x",here)==0 && TraceHost.Target(Environment.ProcessId.ToString(),0)==0,"tracing limited to the caller's session");
if(here>0) Check(TraceHost.Target(Environment.ProcessId.ToString(),here)==Environment.ProcessId,"own-session process accepted");

// The match summary carries counts and timing, never addresses.
string minute=null;
var summary=new MeasurementLog(text=>minute=text);
var played=new Activity("game.exe",42,"UDP","","",Udp:1,Datagram:new UdpWindow("","5000/192.0.2.7:7777",4,60));
summary.Add(played,true,"active",new Peer("UDP","192.0.2.7",7777,10,10,1,60,3,"Likely gameplay",90),Probe(30),Probe(20),"");
Check(minute==null,"summary waits a minute");

// Priority for a UDP game must never be tried on its TCP background connections.
fake=new FakeTrial();
coach=new Coach(settings,fake,new SessionHistory(null),null);
for(int i=0;i<6;i++) view=coach.Update(app with {Udp=1,Rtt=200,Datagram=quietWindow},good,"");
Check(fake.Calls==0 && view.Decision.Contains("plays over UDP"),"TCP priority withheld while gameplay uses UDP");

// Route summary separates home, provider and server, and never prints an address.
var route=new PathTrace.Hop[]{new(1,.6,true,false),new(2,null,false,false),new(3,38,false,false),new(4,39,true,false),new(5,78,false,true)};
Check(PathTrace.Describe(route)=="Home network 0.6 ms   Internet provider 38 ms   Game server 78 ms" &&
    PathTrace.Line(route)=="1:0.6p 2:- 3:38 4:39p 5:78*","route summary");
route=new PathTrace.Hop[]{new(1,3.9,true,false),new(2,4,true,false),new(3,null,false,false),new(8,38.5,true,false),new(12,45.1,true,false),new(14,47.3,false,false),new(22,69.5,false,true)};
Check(PathTrace.Describe(route)=="Home network 4 ms   Internet provider 38.5 ms   Game server 69.5 ms","provider routers with private addresses are not home");
Check(PathTrace.Private(System.Net.IPAddress.Parse("192.168.1.1")) && PathTrace.Private(System.Net.IPAddress.Parse("172.20.0.1")) &&
    !PathTrace.Private(System.Net.IPAddress.Parse("172.32.0.1")) && !PathTrace.Private(System.Net.IPAddress.Parse("100.64.0.1")),"home address ranges");

// Lag report: a provider with private routers, a typical fiber line, Wi-Fi, and nothing known.
var lagged=LagReport.Build(route,5.4,80.7,true,720,720);
Check(Math.Abs(lagged.Home-5.4)<.01 && Math.Abs(lagged.Provider-41.9)<.01 && Math.Abs(lagged.Onward-33.4)<.01 &&
    lagged.Headline.Contains("provider's network") && lagged.Advice.Contains("mesh") && !lagged.Advice.Contains("lost"),"lag inside the provider, partly wireless link");
var fiber=new PathTrace.Hop[]{new(1,.5,true,false),new(2,4,false,false),new(3,30,false,false),new(4,62,false,true)};
Check(LagReport.Build(fiber,null,null,true) is {Home:.5,Provider:3.5,Onward:58,Total:62} far && far.Headline.Contains("to the game server") && far.Advice.Contains("region") && !far.Advice.Contains("mesh"),"lag from distance");
Check(LagReport.Build(fiber,45,70,false,100,90) is LagReport wifi && wifi.Headline.Contains("home") && wifi.Advice.Contains("10%") &&
    Math.Abs(wifi.Home+wifi.Provider+wifi.Onward-wifi.Total)<.01,"lag at home and lost replies");
Check(LagReport.Build(fiber,1,20,true).Headline.Contains("fast") && LagReport.Build(null,5,null,true)==null &&
    LagReport.Build(Array.Empty<PathTrace.Hop>(),2,80,true).Headline.Contains("outside your home"),"fast, unknown and unsplit routes");

// SignalRGB frames: header, then three bytes per LED.
byte[] Frame(int edge,int under,int rings,int cols,int rows,int missing=0)
{
    var frame=new byte[9+(edge+under+rings+cols*rows)*3-missing];
    new byte[]{78,88,68,2,(byte)edge,(byte)under,(byte)rings,(byte)cols,(byte)rows}.CopyTo(frame,0);
    return frame;
}
bool Fits(byte[] frame) => SpectraDock.Services.RgbFrame.Fits(frame,15,255);
Check(Fits(Frame(48,12,3,24,3)) && Fits(Frame(240,12,3,0,0)),"current and largest RGB frames accepted");
Check(!Fits(Frame(250,12,3,0,0)) && !Fits(Frame(48,12,3,24,3,1)) && !Fits(Frame(48,0,0,24,3)) &&
    !Fits(Frame(48,12,3,200,200)),"oversized, truncated or mismatched RGB frames rejected");
Check(Fits(new byte[5+41*3].Select((_,i)=>i<5?new byte[]{78,88,68,1,41}[i]:(byte)0).ToArray()) && !Fits(new byte[]{78,88,68,1,41}),"legacy RGB frames");
class FakeTrial : ITrial
{
    public int Renewals;
    public void Renew() { if (Verified) Renewals++; }
    public bool Busy { get; private set; }
    public bool Lost;
    public bool Verified => Busy && !Lost;
    public string Message => Busy ? "Testing" : "No active trial";
    public int Calls, Stops;
    public string Protocol;
    public bool TryStart(string app, string protocol = "TCP") { Protocol = protocol; Calls++; return Busy=true; }
    public void Stop() { Stops++; Busy=false; }
}
