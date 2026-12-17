using System.Diagnostics;
using SpectraDock.NetworkIntelligence;

// Passive, bounded field check. Never starts a game, policy, TCP counter or probe.
internal static class GameObservation
{
    public static async Task<int> Loopback(bool elevate)
    {
        const string name = "SpectraDockBench.exe";
        if (!Path.GetFileName(Environment.ProcessPath).Equals(name,StringComparison.OrdinalIgnoreCase)) return 2;
        using var helper = await NetworkHelper.Launch(Environment.ProcessId, name, true, elevate);
        using var socket = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,0));
        socket.Connect((System.Net.IPEndPoint)socket.Client.LocalEndPoint);
        var data = new byte[64];
        int valid = 0;
        for (int i=0;i<8;i++)
        {
            var clock=Stopwatch.StartNew();
            int count=0;
            while (clock.ElapsedMilliseconds < 4000)
            {
                await socket.SendAsync(data,data.Length);
                await socket.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(1));
                await Task.Delay(i<4 && count%2==0 ? 45 : i<4 ? 5 : 25);
                count++;
            }
            var w=System.Text.Json.JsonSerializer.Deserialize<UdpWindow>(await helper.Request("Timing"));
            Console.WriteLine($"Window {i+1}, {count} echoes. " + w.Detail);
            if (w.Flow!=null) valid++;
        }
        return valid>=6 ? 0 : 4;
    }

    public static async Task<int> Run(string app, bool elevate)
    {
        if (!PolicyTrial.SafeName(app)) return 2;
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(app));
        try
        {
            if (candidates.Length != 1)
            {
                Console.WriteLine($"Expected one running {app}, found {candidates.Length}. No validation.");
                return 2;
            }
            var game = candidates.Single();
            using var helper = elevate ? await NetworkHelper.Launch(game.Id, app, true) : null;
            using var trace = new UdpActivity(!elevate);
            trace.Select(game.Id);
            Console.WriteLine(elevate ? "Using session helper" : trace.Status);
            int usable = 0, consecutive = 0;
            string flow = null;
            for (int i=1; i<=10; i++)
            {
                await Task.Delay(4000);
                if (game.HasExited) return 3;
                var sockets = WindowsActivity.Read(false,false,false).Concat(WindowsActivity.Read(false,true,false))
                    .Count(f => f.Pid == game.Id);
                var w = helper == null ? trace.ReadWindow() : System.Text.Json.JsonSerializer.Deserialize<UdpWindow>(await helper.Request("Timing"));
                bool valid = sockets > 0 && w.Flow != null;
                consecutive = !valid ? 0 : flow == w.Flow ? consecutive+1 : 1;
                flow = w.Flow;
                usable = Math.Max(usable,consecutive);
                Console.WriteLine($"{i*4}s   bound UDP {sockets}   sent {w.Sent} received {w.Received}   " + (valid ?
                    $"dominant flow {w.Rate:0.#}/s   arrival variation {w.Variation:0.#} ms" : "no qualifying sample"));
            }
            Console.WriteLine($"Longest stable flow {usable} windows. No RTT, loss or QoS improvement inferred.");
            return usable >= 3 ? 0 : 4;
        }
        finally { foreach (var process in candidates) process.Dispose(); }
    }
}
