using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace NexusDock.NetworkIntelligence;

// Count metadata for one selected PID. No payload collection, packet injection or endpoint persistence.
internal sealed class UdpActivity : IDisposable
{
    static readonly Guid Provider = new("7dd42a49-5329-4832-8dfd-43d979153a88");
    readonly object gate = new();
    TraceEventSession session;
    volatile string status = "Per-app UDP tracing off";
    int pid, sent, received;
    long bytes, lastTime, lastOut, lastIn;
    string peer;
    public string Status => status;

    public UdpActivity(bool enable)
    {
        if (!enable) return;
        try
        {
            var trace = new TraceEventSession("SpectraDock-UDP-" + Guid.NewGuid().ToString("N"),
                TraceEventSessionOptions.Create | TraceEventSessionOptions.NoRestartOnCreate);
            session = trace;
            trace.BufferSizeMB = 4;
            trace.StopOnDispose = true;
            trace.EnableProvider(Provider, TraceEventLevel.Verbose, 0x30);
            var source = trace.Source;
            source.Dynamic.All += e =>
            {
                if (e.ProviderGuid != Provider || e.Version != 0 || (int)e.ID is not (42 or 43 or 58 or 59)) return;
                if (e.EventDataLength is >= 20 and <= 128) Record((int)e.ID, e.EventData());
            };
            status = "UDP trace active";
            _ = Task.Factory.StartNew(() =>
            {
                try { source.Process(); }
                catch (Exception ex) { status = "UDP trace stopped. " + ex.Message; }
                finally { Dispose(); }
            }, TaskCreationOptions.LongRunning);
        }
        catch (Exception ex)
        {
            status = "UDP trace unavailable. " + ex.GetBaseException().Message;
            Dispose();
        }
    }

    public void Select(int next)
    {
        lock (gate)
        {
            if (next == pid) return;
            pid = next;
            Reset();
        }
    }

    void Reset() { sent = received = 0; bytes = 0; peer = null; }

    internal void Record(int id, ReadOnlySpan<byte> data)
    {
        int size = id is 58 or 59 ? 16 : 4;
        if (id is not (42 or 43 or 58 or 59) || data.Length < 12 + size * 2) return;
        int owner = BinaryPrimitives.ReadInt32LittleEndian(data);
        bool outbound = id is 42 or 58;
        lock (gate)
        {
            if (pid <= 0 || owner != pid) return;
            if (outbound) sent++; else received++;
            bytes += BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4));
            var address = new IPAddress(data.Slice(8 + (outbound ? 0 : size), size));
            int port = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(8 + size * 2 + (outbound ? 0 : 2)));
            peer = new IPEndPoint(address, port).ToString();
        }
    }

    internal string Drain()
    {
        lock (gate)
        {
            if (peer == null) return status;
            var value = $"App UDP   {sent} sent   {received} received   {bytes} B   Latest peer {peer}";
            Reset();
            return value;
        }
    }

    public string Summary(string elevated = null)
    {
        string detail = elevated ?? Drain();
        try
        {
            var ip = IPGlobalProperties.GetIPGlobalProperties();
            var v4 = ip.GetUdpIPv4Statistics();
            var v6 = System.Net.Sockets.Socket.OSSupportsIPv6 ? ip.GetUdpIPv6Statistics() : null;
            long now = Environment.TickCount64;
            long outgoing = v4.DatagramsSent + (v6?.DatagramsSent ?? 0);
            long incoming = v4.DatagramsReceived + (v6?.DatagramsReceived ?? 0);
            if (lastTime != 0 && now > lastTime && outgoing >= lastOut && incoming >= lastIn)
            {
                double sec = (now - lastTime) / 1000d;
                detail += $"\nAll Windows UDP   {(outgoing-lastOut)/sec:0.#} sent/s   {(incoming-lastIn)/sec:0.#} received/s";
            }
            lastTime = now;
            lastOut = outgoing;
            lastIn = incoming;
        }
        catch (NetworkInformationException) { detail += "   Windows UDP counters unavailable"; }
        return detail;
    }

    public void Dispose()
    {
        try { System.Threading.Interlocked.Exchange(ref session, null)?.Dispose(); }
        catch (Exception ex) { status = "UDP trace cleanup failed. " + ex.Message; }
    }
}
