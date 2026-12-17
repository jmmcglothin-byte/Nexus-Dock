using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SpectraDock.NetworkIntelligence;

internal static class HelperBenchmark
{
    public static async Task Run(bool elevated)
    {
        const string name = "SpectraDockBench.exe";
        if (Path.GetFileName(Environment.ProcessPath) != name ||
            Process.GetProcessesByName("SpectraDockBench").Length != 1)
            throw new InvalidOperationException("Use a dedicated benchmark apphost.");
        using var helper = await NetworkHelper.Launch(Environment.ProcessId, name, true, elevated);
        Console.WriteLine($"Connected to helper. Elevated = {elevated}");
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "validation"));
        var policy = new PolicyTrial(folder.FullName);
        policy.Attach(helper);
        await Wait(() => !policy.Busy);
        using var a = new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var b = new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        a.Connect((IPEndPoint)b.Client.LocalEndPoint);
        b.Connect((IPEndPoint)a.Client.LocalEndPoint);
        async Task RoundTrip(int seq)
        {
            var payload = new byte[128];
            BitConverter.TryWriteBytes(payload, seq);
            using var timeout = new CancellationTokenSource(1000);
            await a.SendAsync(payload,128);
            var message = await b.ReceiveAsync(timeout.Token);
            await b.SendAsync(message.Buffer,128);
            var echo = await a.ReceiveAsync(timeout.Token);
            if (!payload.SequenceEqual(echo.Buffer)) throw new Exception("Unexpected UDP payload");
        }
        async Task Measure(string phase)
        {
            var times = new List<double>();
            for (int i=0; i<300; i++)
            {
                long t = Stopwatch.GetTimestamp();
                await RoundTrip(i);
                times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                await Task.Delay(2);
            }
            times.Sort();
            Console.WriteLine($"{phase}  UDP echo 300/300   median {times[149]:F4} ms   p95 {times[284]:F4} ms");
            await Task.Delay(1200);
            Console.WriteLine(await helper.Request("UDP"));
        }
        for (int i=0; i<20; i++) await RoundTrip(i);
        await Measure("Baseline");
        try
        {
            policy.Begin(name, "UDP", await NetworkProbe.MeasureAsync("127.0.0.1",5,CancellationToken.None));
            await Wait(() => policy.Verified || !policy.Busy);
            Console.WriteLine(policy.Status);
            bool verified = policy.Verified;
            await Measure(verified ? "Verified policy" : "No policy control");
            if (verified && !policy.Verified) throw new Exception("Trial ended during measurement");
            policy.Stop();
            await Wait(() => !policy.Busy);
            Console.WriteLine("After stop: " + policy.Status);
            if (File.Exists(Path.Combine(folder.FullName,"network-trial.id"))) throw new Exception("Unresolved recovery journal");
            if (verified && policy.Status != "No active trial") throw new Exception("Removal not confirmed");
            await Measure(verified ? "After rollback" : "Final control");
            if (elevated && !verified) throw new Exception("No verified elevated trial");
        }
        finally { policy.Stop(); }
    }
    static async Task Wait(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(30000);
        while (!ready()) await Task.Delay(100,timeout.Token);
    }
}
