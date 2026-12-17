using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace SpectraDock.NetworkIntelligence;

// Where the monitor gets per-process network metadata that Windows reserves for administrators.
internal interface ITelemetry
{
    int Pid { get; }
    string App { get; }
    bool Connected { get; }
    bool Tracing { get; }
    bool SessionCounters { get; }
    Task<string> Request(string command);
}

// Runs inside the SpectraDock service. Measurement only: it has no command that changes QoS, adapters or routes.
// A client may ask about one process at a time, and only in its own Windows session.
internal static class TraceHost
{
    public const string PipeName = "SpectraDockTrace";
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

    public static void Run(Func<bool> stop, Action<string> log)
    {
        string lastError = null;
        while (!stop())
        {
            try
            {
                using var pipe = Create();
                var wait = pipe.WaitForConnectionAsync();
                while (!wait.Wait(500)) if (stop()) return;
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int client)) continue;
                using var owner = Process.GetProcessById(client);
                Serve(pipe, owner.SessionId, stop, log);
                lastError = null;
            }
            catch (Exception ex)
            {
                string error = ex.GetBaseException().Message;
                if (ex.GetBaseException() is not IOException && error != lastError) log("Network tracing: " + error);
                lastError = error;
                Thread.Sleep(1000);
            }
        }
    }

    static NamedPipeServerStream Create()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        using var me = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new PipeAccessRule(me.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 0, security);
    }

    // The trace exists only while a dock is connected and following a process.
    static void Serve(Stream pipe, int session, Func<bool> stop, Action<string> log)
    {
        using var input = new StreamReader(pipe);
        using var output = new StreamWriter(pipe) { AutoFlush = true };
        UdpActivity udp = null;
        WindowsActivity.TcpCounters counters = null;
        try
        {
            while (!stop())
            {
                var read = input.ReadLineAsync();
                while (!read.Wait(500)) if (stop()) return;
                string command = read.Result;
                if (command == null || command.Length > 32) return;
                string reply;
                if (command.StartsWith("Select ", StringComparison.Ordinal))
                {
                    int pid = Target(command.AsSpan(7), session);
                    if (counters?.Pid != pid)
                    {
                        counters?.Dispose();
                        counters = null;
                        if (pid == 0) { udp?.Dispose(); udp = null; }
                    }
                    if (pid != 0)
                    {
                        counters ??= new WindowsActivity.TcpCounters(pid);
                        if (udp == null)
                        {
                            udp = new UdpActivity(true, "SpectraDock-Network");
                            log("Network tracing started. " + udp.Status);
                        }
                        udp.Select(pid);
                    }
                    reply = pid == 0 ? "Refused" : "Selected";
                }
                else if (counters == null) reply = "Refused";
                else if (command == "Timing") reply = JsonSerializer.Serialize(udp.ReadWindow());
                else if (command == "Samples") reply = JsonSerializer.Serialize(counters.Snapshot);
                else if (command == "Path")
                {
                    try { reply = counters.Scan(); }
                    catch (InvalidOperationException ex) { reply = ex.Message; }
                }
                else return;
                output.WriteLine(reply.Replace('\r', ' ').Replace('\n', ' '));
            }
        }
        finally
        {
            try { counters?.Dispose(); }
            catch (InvalidOperationException) { } // the connection table was unavailable; nothing left to switch off
            if (udp != null) { udp.Dispose(); log("Network tracing stopped"); }
        }
    }

    internal static int Target(ReadOnlySpan<char> text, int session)
    {
        if (session <= 0 || !int.TryParse(text, out int pid) || pid <= 4) return 0;
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.SessionId == session ? pid : 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return 0; }
    }
}

// The dock's side. Quietly unavailable when the service is missing or older.
internal sealed class TraceClient : ITelemetry, IDisposable
{
    // Asks the pipe itself. Looking the service's process up fails, because users may not open it.
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint session);

    NamedPipeClientStream pipe;
    StreamReader input;
    StreamWriter output;
    long retryAt;
    public int Pid { get; private set; }
    public string App { get; private set; }
    public bool Connected => pipe?.IsConnected == true;
    public bool Tracing => true;
    public bool SessionCounters => false;
    public string Problem { get; private set; } = "";

    public async Task<ITelemetry> Follow(int pid, string app, CancellationToken token)
    {
        if (!Connected && Environment.TickCount64 < retryAt) return null;
        try
        {
            if (!Connected)
            {
                Close();
                pipe = new NamedPipeClientStream(".", TraceHost.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(1000, token).ConfigureAwait(false);
                // Services run in session 0, where ordinary programs cannot. Ignore anything else using the name.
                if (!GetNamedPipeServerSessionId(pipe.SafePipeHandle, out uint session))
                    throw new IOException("The service could not be checked, Windows error " + Marshal.GetLastWin32Error() + ".");
                if (session != 0) throw new IOException("Unexpected program answered.");
                input = new StreamReader(pipe);
                output = new StreamWriter(pipe) { AutoFlush = true };
                Pid = 0;
            }
            if (Pid != pid)
            {
                if (await Request("Select " + pid).ConfigureAwait(false) != "Selected") throw new IOException("This process can't be traced.");
                Pid = pid;
            }
            App = app;
            Problem = "";
            return this;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Close();
            retryAt = Environment.TickCount64 + 15000;
            Problem = ex is TimeoutException ? "The SpectraDock service isn't running or needs its update. See Settings, Gauges & alerts." : ex.Message;
            return null;
        }
    }

    public async Task<string> Request(string command)
    {
        try
        {
            using var timeout = new CancellationTokenSource(5000);
            await output.WriteLineAsync(command.AsMemory(), timeout.Token).ConfigureAwait(false);
            return await input.ReadLineAsync(timeout.Token).ConfigureAwait(false) ?? throw new EndOfStreamException("The service disconnected.");
        }
        catch { Close(); throw; }
    }

    void Close()
    {
        try { pipe?.Dispose(); } catch (IOException) { }
        pipe = null;
        Pid = 0;
    }
    public void Dispose() => Close();
}
