using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace NexusDock.NetworkIntelligence;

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
    public bool Busy => Volatile.Read(ref busy) != 0;
    public bool Verified => verified && !cancel;
    public string Message => Status;
    long retryAfter;
    public volatile NetworkHelper Helper;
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
    public void Recover() { if (File.Exists(journal)) Start("", "Recover"); }
    public async Task RetryCleanupAsync()
    {
        if (!RecoveryPending || Interlocked.Exchange(ref busy,1)!=0) return;
        try
        {
            Status = "Checking journaled policy";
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
        Start(app, protocol);
    }

    bool Start(string app, string protocol)
    {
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
                    var reason = await Execute(ReadId(File.ReadAllText(journal)), "", "Recover");
                    if (reason != null) throw new IOException(reason);
                    File.Delete(journal);
                }
                if (protocol != "Recover" && !cancel)
                {
                    var id = Guid.NewGuid();
                    File.WriteAllText(journal + ".tmp", JsonSerializer.Serialize(
                        new Recovery(id, app, protocol, DateTimeOffset.UtcNow)));
                    File.Move(journal + ".tmp", journal);
                    var reason = await Execute(id, app, protocol);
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
        if (helper == null) return await ExecuteLocal(id, app, protocol);
        if (protocol != "Recover" && !helper.App.Equals(app, StringComparison.OrdinalIgnoreCase))
            return "Skipped application outside helper scope";
        string state = await helper.Request(protocol + " " + id.ToString("N"));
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

    internal async Task<string> ExecuteLocal(Guid id, string app, string protocol)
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
