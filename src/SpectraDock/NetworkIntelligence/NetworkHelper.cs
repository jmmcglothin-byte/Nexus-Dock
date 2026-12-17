using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace SpectraDock.NetworkIntelligence;

// One interactive launch, one target process. The dock owns the journal and never sends
// scripts, paths, packet data, or arbitrary policy parameters across the pipe.
internal sealed class NetworkHelper : ITelemetry, IDisposable
{
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    readonly NamedPipeServerStream pipe;
    readonly StreamReader input;
    readonly StreamWriter output;
    readonly SemaphoreSlim serial = new(1);
    public int Pid { get; }
    public string App { get; }
    public bool Connected => pipe.IsConnected;
    public bool Elevated { get; private set; }
    public bool Tracing { get; private set; }
    public bool SessionCounters { get; private set; }

    NetworkHelper(NamedPipeServerStream server, int pid, string app)
    {
        pipe = server;
        Pid = pid;
        App = app;
        input = new StreamReader(pipe);
        output = new StreamWriter(pipe) { AutoFlush = true };
    }

    public static async Task<NetworkHelper> Launch(int pid, string app, bool trace, bool elevate = true, bool cleanupOnly = false, bool sessionCounters = false)
    {
        if (!PolicyTrial.SafeName(app)) throw new ArgumentException("Select a running executable.");
        using var target = Process.GetProcessById(pid);
        if (!app.Equals(target.ProcessName + ".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Application changed. Select it again.");
        string nonce = Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream("SpectraDock-" + nonce, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            var info = new ProcessStartInfo(Environment.ProcessPath)
            {
                UseShellExecute = true, Verb = elevate ? "runas" : "open",
                WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Environment.SystemDirectory
            };
            foreach (string arg in new[] { "--network-helper", nonce, Environment.ProcessId.ToString(),
                pid.ToString(), cleanupOnly ? "cleanup" : trace ? "trace" : "policy" }) info.ArgumentList.Add(arg);
            using var child = Process.Start(info);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await server.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out int client) || client != child.Id || target.HasExited)
                throw new IOException("Helper identity or target changed.");
            var result = new NetworkHelper(server, pid, app);
            string hello = await result.Request("Hello").ConfigureAwait(false);
            if (hello != (elevate ? "Elevated " : "Standard ") + app)
                throw new IOException("Helper permissions or process name did not match.");
            result.Elevated=elevate;
            result.SessionCounters=sessionCounters;
            result.Tracing=trace && !cleanupOnly;
            return result;
        }
        catch { server.Dispose(); throw; }
    }

    public async Task<string> Request(string command)
    {
        await serial.WaitAsync().ConfigureAwait(false);
        try
        {
            using var timeout = new CancellationTokenSource(5000);
            await output.WriteLineAsync(command.AsMemory(), timeout.Token).ConfigureAwait(false);
            return await input.ReadLineAsync(timeout.Token).ConfigureAwait(false) ?? throw new EndOfStreamException("Helper disconnected.");
        }
        catch { Dispose(); throw; }
        finally { serial.Release(); }
    }

    public void Dispose() => pipe.Dispose();

    public static int Serve(string[] args)
    {
        // This thread blocks on the pipe. With a window dispatcher's context, the policy worker's continuations
        // would queue to this same thread and never run, so no trial could be verified, stopped or finished.
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            if (!OperatingSystem.IsWindows() || args.Length != 5 || !Guid.TryParseExact(args[1], "N", out _) ||
                !int.TryParse(args[2], out int ownerId) || !int.TryParse(args[3], out int pid) ||
                args[4] is not ("trace" or "policy" or "cleanup")) return 2;
            if (args[4]=="cleanup" && ownerId!=pid) return 2;
            using var owner = Process.GetProcessById(ownerId);
            using var target = Process.GetProcessById(pid);
            if (owner.SessionId != target.SessionId || !string.Equals(owner.MainModule.FileName,
                Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return 3;
            string app = target.ProcessName + ".exe";
            if (!PolicyTrial.SafeName(app)) return 3;
            using var pipe = new NamedPipeClientStream(".", "SpectraDock-" + args[1], PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            pipe.Connect(5000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int server) || server != ownerId) return 4;
            using var identity = WindowsIdentity.GetCurrent();
            bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            using var input = new StreamReader(pipe);
            using var output = new StreamWriter(pipe) { AutoFlush = true };
            using var udp = new UdpActivity(args[4] == "trace");
            using var counters = new WindowsActivity.TcpCounters(pid);
            udp.Select(pid);
            PolicyTrial trial = null;
            Task<string> job = null;
            string State()
            {
                if (job == null) return "Idle";
                if (job.IsCompleted) return job.GetAwaiter().GetResult() ?? "Removed";
                return trial.Verified ? "Verified" : "Waiting";
            }
            try
            {
                while (!target.HasExited && !owner.HasExited)
                {
                    var read = input.ReadLineAsync();
                    while (!read.Wait(250))
                        if (target.HasExited || owner.HasExited) return 0;
                    string cmd = read.Result;
                    if (cmd == null || cmd.Length > 160 || target.HasExited) break;
                    if (args[4]=="cleanup" && cmd is not ("Hello" or "State") &&
                        !cmd.StartsWith("Recover ",StringComparison.Ordinal)) return 5;
                    string reply;
                    if (cmd == "Hello") reply = (elevated ? "Elevated " : "Standard ") + app;
                    else if (cmd == "Timing") reply = System.Text.Json.JsonSerializer.Serialize(udp.ReadWindow());
                    else if (cmd == "UDP") reply = udp.Drain();
                    else if (cmd == "Samples") reply = System.Text.Json.JsonSerializer.Serialize(counters.Snapshot);
                    else if (cmd == "Path")
                    {
                        try { reply = counters.Scan(); }
                        catch (InvalidOperationException ex) { reply = ex.Message; }
                    }
                    else if (cmd == "State") reply = State();
                    else if (cmd == "Renew") { trial?.Renew(); reply = State(); }
                    else if (cmd == "Stop") { trial?.Stop(); reply = State(); }
                    else
                    {
                        var fields = cmd.Split(' ',4);
                        if (!elevated || fields.Length is not (2 or 4) || fields[0] is not ("TCP" or "UDP" or "Recover") ||
                            !Guid.TryParseExact(fields[1], "N", out var id) || id==Guid.Empty || job is { IsCompleted:false }) return 5;
                        if(fields.Length==4 && (fields[0]!="Recover" || fields[2] is not ("UDP" or "TCP") ||
                            !PolicyTrial.SafeName(fields[3]))) return 5;
                        trial = new PolicyTrial(Environment.SystemDirectory);
                        job = trial.ExecuteLocal(id, fields.Length==4 ? fields[3] : app, fields[0], fields.Length==4 ? fields[2] : null);
                        reply = State();
                    }
                    output.WriteLine(reply.Replace('\r',' ').Replace('\n',' '));
                }
            }
            finally
            {
                trial?.Stop();
                if (job != null) job.Wait(8000);
            }
            return 0;
        }
        catch { return 1; }
    }
}
