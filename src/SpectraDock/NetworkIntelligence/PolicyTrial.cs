using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace SpectraDock.NetworkIntelligence;

internal interface ITrial
{
    bool Busy { get; }
    bool Verified { get; }
    string Message { get; }
    bool TryStart(string app, string protocol = "TCP");
    void Renew();
    void Stop();
}

internal sealed class PolicyTrial : ITrial
{
    readonly string journal;
    int busy;
    volatile bool cancel;
    volatile bool verified;
    int renewal;
    public void Renew() { if (Verified) Interlocked.Exchange(ref renewal, 1); }
    public bool RollingBack => Busy && cancel;
    public bool RecoveryPending => !Busy && File.Exists(journal);
    internal record Recovery(Guid Id, string App, string Protocol, DateTimeOffset Started);
    internal static Guid ReadId(string text)
    {
        if (Guid.TryParseExact(text.Trim(), "N", out var legacy)) return legacy;
        var record = JsonSerializer.Deserialize<Recovery>(text);
        if (record == null || record.Id == Guid.Empty || !SafeName(record.App) || record.Protocol is not ("TCP" or "UDP"))
            throw new InvalidDataException("Invalid recovery record. No policies changed.");
        return record.Id;
    }
    static bool Unreadable(string text)
    {
        try { ReadId(text); return false; }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { return true; }
    }
    // Trial policies live in ActiveStore and end when Windows restarts. A damaged record from before
    // the last start therefore guards nothing. Uptime includes Fast Startup, where policies may remain.
    // A readable record is always verified through the administrator helper instead.
    internal bool RetireDamagedRecord(DateTime startedUtc)
    {
        try
        {
            if (!File.Exists(journal) || !Unreadable(File.ReadAllText(journal))) return false;
            if (File.GetLastWriteTimeUtc(journal) >= startedUtc.AddMinutes(-5))
            {
                Status = DamagedRecord;
                return false;
            }
            File.Move(journal, journal + ".damaged", true);
            Status = "Damaged recovery record retired. Windows has restarted since, which ends temporary policies.";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "Recovery record could not be checked. " + ex.Message;
            return false;
        }
    }
    const string DamagedRecord = "Recovery record damaged. Restart Windows to end any temporary policy, then reopen SpectraDock.";
    static DateTime WindowsStartedUtc => DateTime.UtcNow.AddMilliseconds(-Environment.TickCount64);
    public bool Busy => Volatile.Read(ref busy) != 0;
    public bool Verified => verified && !cancel;
    public string Message => Status;
    long retryAfter;
    public volatile NetworkHelper Helper;
    public string Permission => RecoveryPending ? "QoS recovery pending. Verify the journaled policy before new trials." :
        Helper is {Elevated:true,Connected:true} h ? $"QoS authorized helper · {h.App} PID {h.Pid}" :
        "QoS paused. Enable the administrator helper for this session.";
    public bool ReadyFor(string app,int pid=0) => !RecoveryPending && Helper is {Elevated:true,Connected:true} h &&
        (pid==0 || pid==h.Pid) && h.App.Equals(app,StringComparison.OrdinalIgnoreCase);
    public void Attach(NetworkHelper helper)
    {
        if (Busy) throw new InvalidOperationException("Wait for the current trial to finish.");
        Helper = helper;
        Interlocked.Exchange(ref retryAfter, 0);
        Status = "No active trial";
        Recover();
    }
    public bool TryStart(string app, string protocol = "TCP") => protocol is "TCP" or "UDP" && SafeName(app) && Environment.TickCount64 >= Interlocked.Read(ref retryAfter) && Start(app, protocol);
    public volatile string Status = "No active trial";
    public PolicyTrial(string folder) => journal = Path.Combine(folder, "network-trial.id");

    public static bool SafeName(string app) => app != null &&
        Regex.IsMatch(app, @"\A[A-Za-z0-9_][A-Za-z0-9_. -]{0,100}\.[eE][xX][eE]\z");
    public static bool Eligible(string app, string protocol, NetworkProbe.Sample sample) =>
        protocol is "TCP" or "UDP" && SafeName(app) &&
        sample is { Sent: 5, Received: 5 } &&
        sample.Timestamp <= DateTimeOffset.UtcNow && DateTimeOffset.UtcNow - sample.Timestamp < TimeSpan.FromSeconds(30);

    public void Stop() => cancel = true;
    public void Recover()
    {
        if (!RecoveryPending || RetireDamagedRecord(WindowsStartedUtc)) return;
        if (Status != DamagedRecord) Start("", "Recover");
    }
    public async Task RetryCleanupAsync()
    {
        if (!RecoveryPending || Interlocked.Exchange(ref busy,1)!=0) return;
        try
        {
            Status = "Checking journaled policy";
            if (RetireDamagedRecord(WindowsStartedUtc) || Status == DamagedRecord) return;
            var id = ReadId(File.ReadAllText(journal));
            using var me = Process.GetCurrentProcess();
            using var cleanup = await NetworkHelper.Launch(me.Id,me.ProcessName+".exe",false,cleanupOnly:true);
            var reason = await Execute(id,"","Recover",cleanup);
            if (reason != null) throw new IOException(reason);
            if (ReadId(File.ReadAllText(journal))!=id) throw new IOException("Journal changed. Retry verification.");
            File.Delete(journal);
            Status = "Recovery verified. No matching policy remains.";
            Interlocked.Exchange(ref retryAfter,0);
        }
        catch (Exception ex) { Status="Recovery pending. "+ex.Message; }
        finally { Interlocked.Exchange(ref busy,0); }
    }
    public void Begin(string app, string protocol, NetworkProbe.Sample sample)
    {
        if (!Eligible(app, protocol, sample))
            throw new ArgumentException("Select a simple .exe name and wait for five successful replies.");
        if(!TryStart(app,protocol)) throw new InvalidOperationException(Permission+" "+Status);
    }

    bool Start(string app, string protocol)
    {
        if (protocol=="Recover" ? Helper is not {Elevated:true,Connected:true} : !ReadyFor(app))
        {
            if(!Busy) Status=Permission;
            return false;
        }
        if (Interlocked.Exchange(ref busy, 1) != 0) return false;
        cancel = false;
        Interlocked.Exchange(ref renewal, 0);
        Status = "Checking temporary policy";
        _ = Task.Run(async () =>
        {
            try
            {
                bool recovered = File.Exists(journal);
                if (recovered)
                {
                    var id=ReadId(File.ReadAllText(journal));
                    var reason = await Execute(id, "", "Recover");
                    if (reason != null) throw new IOException(reason);
                    if(ReadId(File.ReadAllText(journal))!=id) throw new IOException("Journal changed.");
                    File.Delete(journal);
                }
                if (protocol != "Recover" && !cancel)
                {
                    var id = Guid.NewGuid();
                    using (var record = new FileStream(journal + ".tmp", FileMode.Create, FileAccess.Write))
                    {
                        JsonSerializer.Serialize(record, new Recovery(id, app, protocol, DateTimeOffset.UtcNow));
                        record.Flush(true);
                    }
                    File.Move(journal + ".tmp", journal);
                    var reason = await Execute(id, app, protocol);
                    if(ReadId(File.ReadAllText(journal))!=id) throw new IOException("Journal changed.");
                    File.Delete(journal);
                    if (reason != null)
                    {
                        Interlocked.Exchange(ref retryAfter, Environment.TickCount64 + 300000);
                        Status = reason;
                        return;
                    }
                }
                Status = protocol == "Recover" && recovered ? "Recovery verified. No matching policy remains." : "No active trial";
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref retryAfter, Environment.TickCount64 + 300000);
                Status = "Trial failed. Check QoS permissions. Recovery pending if needed. " + ex.Message;
            }
            finally { verified = false; Interlocked.Exchange(ref busy, 0); }
        });
        return true;
    }

    async Task<string> Execute(Guid id, string app, string protocol, NetworkHelper cleanup = null)
    {
        var helper = cleanup ?? Helper;
        if (helper is not {Elevated:true,Connected:true}) throw new IOException("Administrator helper disconnected.");
        if (protocol != "Recover" && !helper.App.Equals(app, StringComparison.OrdinalIgnoreCase))
            return "Skipped application outside helper scope";
        string command=protocol+" "+id.ToString("N");
        if(protocol=="Recover")
        {
            string record=File.ReadAllText(journal);
            if(ReadId(record)!=id) throw new IOException("Recovery record changed.");
            if(!Guid.TryParseExact(record.Trim(),"N",out _))
            {
                var expected=JsonSerializer.Deserialize<Recovery>(record);
                command+=" "+expected.Protocol+" "+expected.App;
            }
        }
        string state = await helper.Request(command);
        while (state is "Waiting" or "Verified")
        {
            verified = state == "Verified";
            if (verified) Status = $"Temporary DSCP 34 active for {app} ({protocol})";
            await Task.Delay(250);
            state = await helper.Request(cancel && protocol != "Recover" ? "Stop" :
                Interlocked.Exchange(ref renewal, 0) != 0 ? "Renew" : "State");
        }
        verified = false;
        if (state == "Removed") return null;
        if (state.StartsWith("Skipped ", StringComparison.Ordinal)) return state;
        throw new IOException(state);
    }

    internal async Task<string> ExecuteLocal(Guid id, string app, string protocol, string expectedProtocol=null)
    {
        using var script = new StreamReader(typeof(PolicyTrial).Assembly.GetManifestResourceStream("NetworkTrial"));
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add(script.ReadToEnd());
        info.WorkingDirectory = Environment.SystemDirectory;
        info.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");
        info.Environment["SD_ID"] = id.ToString("N");
        info.Environment["SD_OWNER"] = Environment.ProcessId.ToString();
        info.Environment["SD_APP"] = app;
        info.Environment["SD_PROTOCOL"] = protocol;
        info.Environment["SD_EXPECTED"] = expectedProtocol??"";
        using var signal = new EventWaitHandle(false, EventResetMode.ManualReset, "SpectraDockTrial-" + id.ToString("N"));
        using var extend = new EventWaitHandle(false, EventResetMode.AutoReset, "SpectraDockTrial-" + id.ToString("N") + "-renew");
        using var process = Process.Start(info);
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadLineAsync();
        while (!process.HasExited)
        {
            if (cancel) signal.Set();
            else if (Interlocked.Exchange(ref renewal, 0) != 0) extend.Set();
            if (output.IsCompletedSuccessfully && output.Result == "Verified")
            {
                verified = true;
                Status = cancel ? "Rolling back" : $"Temporary DSCP 34 active for {app} ({protocol})";
            }
            await Task.Delay(250);
        }
        var error = await errors;
        if (process.ExitCode != 0) throw new InvalidOperationException(error.Split('\n')[0]);
        var response = await output;
        return response?.StartsWith("Skipped ", StringComparison.Ordinal) == true ? response : null;
    }
}
