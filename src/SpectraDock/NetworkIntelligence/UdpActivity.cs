using System;
using System.Collections.Generic;
using System.Linq;
using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace SpectraDock.NetworkIntelligence;

// Background byte rates are host-wide contention signals, not link capacity or queue depth.
internal enum TrafficLoad { Unknown, Light, Upload, Download, Both }
internal readonly record struct BackgroundRate(double Up, double Down)
{
    public TrafficLoad Kind => (Up >= 125, Down >= 125) switch
    {
        (true,true) => TrafficLoad.Both, (true,false) => TrafficLoad.Upload,
        (false,true) => TrafficLoad.Download, _ => TrafficLoad.Light
    };
    public bool Matches(BackgroundRate other) => Kind == other.Kind &&
        Similar(Up,other.Up) && Similar(Down,other.Down);
    // A broad match is enough for observation. Trial attribution requires steadier transfers.
    public bool ComparableForTrial(BackgroundRate other) => Matches(other) &&
        Steady(Up,other.Up) && Steady(Down,other.Down);
    static bool Steady(double a, double b) => Math.Max(a,b) < 125 || Math.Max(a,b) <= 1.25*Math.Min(a,b);
    static bool Similar(double a, double b) => Math.Max(a,b) < 125 || Math.Max(a,b) <= 2*Math.Min(a,b);
}

// Count metadata for one selected PID. No payload collection, packet injection or endpoint persistence.
internal record UdpWindow(string Detail, string Flow = null, double Variation = 0, double Rate = 0, int Sent = 0, int Received = 0, BackgroundRate Background = default,
    double? SendsPerReceive = null, Peer[] Peers = null, string TraceStatus = null, NetworkProbe.Sample Gateway = null)
{
    // A game can change input cadence while its server keeps a constant tick rate.
    public bool SimilarMix(double? baseline) => baseline is double ratio
        ? ratio>0 && SendsPerReceive is double current && Math.Abs(current-ratio)<=ratio*.35
        : !SendsPerReceive.HasValue;
}

internal sealed class UdpActivity : IDisposable
{
    static readonly Guid Provider = new("7dd42a49-5329-4832-8dfd-43d979153a88");
    readonly object gate = new();
    TraceEventSession session;
    volatile string status = "Per-app UDP tracing off";
    int pid, sent, received;
    long bytes, lastTime, lastOut, lastIn;
    long backgroundOut, backgroundIn, since = Environment.TickCount64;
    string peer;
    readonly EndpointDiscovery endpoints = new();
    readonly Dictionary<string, Timing> flows = new();
    sealed class Timing
    {
        // Servers often split one update into several datagrams. Datagrams within this span of the
        // first are one update, so variation compares the spacing of updates rather than fragments.
        const double BurstMs = 3;
        public int Sends, Receives, Updates;
        public double First, Last, Gap, Variation;
        double update;
        public long LastDelivery;
        public bool Invalid;
        public void Add(double time)
        {
            if (Receives++ == 0)
            {
                First = Last = update = time;
                Updates = 1;
                return;
            }
            if (time < Last || time - Last > 500) Invalid = true;
            Last = time;
            double delta = time - update;
            if (delta < BurstMs) return;
            if (++Updates > 2) Variation += Math.Abs(delta - Gap);
            Gap = delta;
            update = time;
        }
    }
    public string Status => status;

    // A fixed name lets a restarted service reclaim a trace that an earlier crash left running.
    public UdpActivity(bool enable, string name = null)
    {
        if (!enable) return;
        try
        {
            var trace = new TraceEventSession(name ?? "SpectraDock-UDP-" + Guid.NewGuid().ToString("N"),
                TraceEventSessionOptions.Create | (name == null ? TraceEventSessionOptions.NoRestartOnCreate : 0));
            session = trace;
            trace.BufferSizeMB = 4;
            trace.StopOnDispose = true;
            trace.EnableProvider(Provider, TraceEventLevel.Verbose, 0x30);
            var source = trace.Source;
            var buffer = new byte[128];
            source.Dynamic.All += e =>
            {
                if (e.ProviderGuid != Provider || e.Version != 0 || (int)e.ID is not (10 or 11 or 26 or 27 or 42 or 43 or 58 or 59)) return;
                if (e.EventDataLength is < 20 or > 128 || System.Threading.Volatile.Read(ref pid) <= 0) return;
                e.EventData(buffer,0,0,8);
                int owner = BinaryPrimitives.ReadInt32LittleEndian(buffer);
                if (owner != pid)
                {
                    Background((int)e.ID, owner, BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4)));
                    return;
                }
                e.EventData(buffer,0,0,e.EventDataLength);
                Record((int)e.ID, buffer.AsSpan(0,e.EventDataLength), e.TimeStampRelativeMSec,
                    (DateTime.UtcNow - e.TimeStamp.ToUniversalTime()).TotalMilliseconds);
            };
            status = "UDP trace active";
            _ = Task.Factory.StartNew(() =>
            {
                try { source.Process(); status = "UDP trace stopped"; }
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
            endpoints.Clear();
            Reset();
        }
    }

    internal void Background(int id, int owner, uint size)
    {
        lock (gate)
        {
            if (pid <= 0 || owner == pid) return;
            if (id is 10 or 26 or 42 or 58) backgroundOut += size;
            else if (id is 11 or 27 or 43 or 59) backgroundIn += size;
        }
    }

    void Reset()
    {
        sent = received = 0;
        bytes = backgroundOut = backgroundIn = 0;
        since = Environment.TickCount64;
        peer = null;
        flows.Clear();
    }

    internal void Record(int id, ReadOnlySpan<byte> data, double time = 0, double age = 0)
    {
        int size = id is 26 or 27 or 58 or 59 ? 16 : 4;
        if (id is not (10 or 11 or 26 or 27 or 42 or 43 or 58 or 59) || data.Length < 12 + size * 2) return;
        int owner = BinaryPrimitives.ReadInt32LittleEndian(data);
        bool outbound = id is 10 or 26 or 42 or 58;
        lock (gate)
        {
            if (pid <= 0 || owner != pid) return;
            uint volume = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4));
            var address = new IPAddress(data.Slice(8 + (outbound ? 0 : size), size));
            int port = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(8 + size * 2 + (outbound ? 0 : 2)));
            if (age is >= -100 and <= 2500) endpoints.Record(id<42,address,port,outbound,volume,time);
            if (id<42) return;
            if (outbound) sent++; else received++;
            bytes += volume;
            peer = new IPEndPoint(address, port).ToString();
            int local = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(8 + size * 2 + (outbound ? 2 : 0)));
            string key = local + "/" + peer;
            if (!flows.TryGetValue(key, out var flow))
            {
                if (flows.Count >= 32)
                {
                    // Make room for a new flow by dropping a contact that never became a stream.
                    var idle = flows.Where(x => x.Value.Receives + x.Value.Sends <= 2).OrderBy(x => x.Value.Receives + x.Value.Sends).FirstOrDefault();
                    if (idle.Key == null) return;
                    flows.Remove(idle.Key);
                }
                flows[key] = flow = new Timing();
            }
            if (age is < -100 or > 2500) flow.Invalid = true;
            if (outbound) flow.Sends++;
            else
            {
                flow.LastDelivery = Environment.TickCount64 - (long)age;
                flow.Add(time);
            }
        }
    }

    internal string Drain() => ReadWindow().Detail;

    internal UdpWindow ReadWindow()
    {
        lock (gate)
        {
            double elapsed = Math.Max(1, Environment.TickCount64 - since);
            var load = new BackgroundRate(backgroundOut / elapsed, backgroundIn / elapsed);
            var peers = endpoints.Drain(elapsed);
            var value = peer==null ? status : $"App UDP   {sent} sent   {received} received   {bytes} B   Latest peer {peer}";
            var top = flows.OrderByDescending(x => x.Value.Receives).FirstOrDefault();
            var t = top.Value;
            UdpWindow result = new(value);
            if (t is { Invalid:false, Sends: >= 5, Receives: >= 30, Updates: >= 15 } && t.Receives >= received * .8 &&
                Environment.TickCount64 - t.LastDelivery <= 2500 && t.Last - t.First is >= 1000 and <= 15000)
            {
                double variation = t.Variation / (t.Updates - 2);
                double rate = 1000 * (t.Receives - 1) / (t.Last - t.First);
                result = new(value + $"\nDominant UDP peer {top.Key.Substring(top.Key.IndexOf('/')+1)}   {rate:0.#}/s in   Arrival variation {variation:0.#} ms (not RTT)",
                    top.Key, variation, rate, SendsPerReceive:(double)t.Sends/t.Receives);
            }
            int sentCount = sent, receivedCount = received;
            Reset();
            return result with { Peers=peers, TraceStatus=status, Sent = sentCount, Received = receivedCount, Background = load,
                Detail = result.Detail + $"\nOther processes TCP/UDP   {load.Up:0} kB/s up   {load.Down:0} kB/s down" };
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
