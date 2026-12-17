using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SpectraDock.NetworkIntelligence;

// Controlled application queue. No system QoS or external traffic. Competing work is simulated.
internal static class QueueComparison
{
    public static async Task Run(bool withdrawal=false)
    {
        using var server=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var client=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        client.Connect((IPEndPoint)server.Client.LocalEndPoint);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token=timeout.Token;
        var policy=new FakeTrial();
        var history=new SessionHistory(null);
        var coach=new Coach(new Options(Monitoring.Auto,OptimizationMode:Optimization.Autonomous,
            AuthorizedApp:"queue.exe",TraceUdp:true,AutoUdp:true,Continuous:!withdrawal),policy,history,null);
        var samples=new List<double>();
        for(int phase=-3;phase<(withdrawal?11:16);phase++)
        {
            bool backlog=phase>=0 && (withdrawal || phase<15);
            bool priority=policy.Verified;
            var times=new List<double>();
            var clock=Stopwatch.StartNew();
            var payload=new byte[32];
            for(int i=0;i<36;i++)
            {
                int delay=i*50-(int)clock.ElapsedMilliseconds;
                if(delay>0) await Task.Delay(delay,token);
                payload[0]=(byte)i;
                await client.SendAsync(payload,payload.Length);
                var request=await server.ReceiveAsync(token);
                // Every second packet queues behind a burst unless the scheduler serves it first.
                if(backlog && !priority && i%2==1) await Task.Delay(22,token);
                await server.SendAsync(request.Buffer,request.Buffer.Length,request.RemoteEndPoint);
                var reply=await client.ReceiveAsync(token);
                times.Add(clock.Elapsed.TotalMilliseconds);
                if(reply.Buffer[0]!=i) throw new IOException("Unexpected echo");
            }
            double variation=Enumerable.Range(2,times.Count-2).Average(i=>Math.Abs(times[i]-2*times[i-1]+times[i-2]));
            if(phase>=0) samples.Add(variation);
            var w=new UdpWindow("","loopback",variation,35000/(times.Last()-times.First()),
                36,36,new BackgroundRate(backlog ? 500 : 0,0),SendsPerReceive:1);
            var view=coach.Update(new SpectraDock.NetworkIntelligence.Activity("queue.exe",Environment.ProcessId,
                "UDP","","",Udp:1,Datagram:w),new NetworkProbe.Sample(DateTimeOffset.UtcNow,"simulated",5,5,backlog?55:20,0),"");
            Console.WriteLine($"Loopback {phase+4} arrival variation {variation:F2} ms. {view.Decision}");
        }
        coach.Finish();
        if(withdrawal)
        {
            var row=history.Rows.Single();
            if(policy.Calls!=1 || policy.Renewals!=0 || policy.Stops!=1 || policy.Busy ||
                row.AfterIntervals!=3 || row.UdpOutcome!=UdpOutcome.LowerVariation)
                throw new Exception("No consistent matched comparison");
            Console.WriteLine($"504 UDP echoes. Simulated backlog before {row.UdpBaseline:F2}, priority {row.UdpDuring:F2}, after {row.UdpAfter:F2} ms.");
            return;
        }
        if(policy.Calls!=2 || policy.Renewals!=1 || policy.Stops!=2 || policy.Busy)
            throw new Exception("Queue comparison inconclusive");
        Console.WriteLine($"684 UDP echoes, simulated probe delay. Baseline {samples.Take(3).Average():F2} ms, simulated priority {samples.Skip(4).Take(3).Average():F2} ms. Removal check, resumed renewal and rollback verified.");
    }
}
