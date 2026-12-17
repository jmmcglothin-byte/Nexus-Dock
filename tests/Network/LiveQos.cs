using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

internal static class LiveQos
{
    public static async Task ValidatePolicy()
    {
        // A fresh random executable name does not match any game or existing app.
        string id = Guid.NewGuid().ToString("N");
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "SpectraDockTest-" + id)).FullName;
        var trial = new SpectraDock.NetworkIntelligence.PolicyTrial(folder);
        if (!trial.TryStart("SpectraDockValidation" + id + ".exe"))
        {
            if(trial.Busy || trial.RecoveryPending || !trial.Permission.Contains("helper")) throw new Exception("Unexpected refusal");
            Console.WriteLine("PASS no policy or journal without authorized helper");
            Directory.Delete(folder);
            return;
        }
        bool verified = false;
        using var timeout = new CancellationTokenSource(90000);
        try
        {
            while (trial.Busy)
            {
                if (trial.Verified) { verified = true; trial.Stop(); }
                await Task.Delay(100, timeout.Token);
            }
        }
        finally { trial.Stop(); }
        Console.WriteLine(trial.Message);
        if (Directory.GetFiles(folder).Length > 0)
            throw new Exception("Recovery journal remains in " + folder);
        Directory.Delete(folder);
        if (!verified)
        {
            if (!trial.Message.StartsWith("Skipped ") || trial.TryStart("SpectraDockValidation" + id + ".exe"))
                throw new Exception("Expected safe refusal and cooldown");
            Console.WriteLine("SKIP live application policy. PASS permission/conflict guard and cooldown");
        }
        else Console.WriteLine("PASS live application policy readback and rollback");
    }
    [DllImport("qwave.dll", SetLastError=true)]
    static extern bool QOSCreateHandle(ref uint version, out IntPtr handle);
    [DllImport("qwave.dll", SetLastError=true)]
    static extern bool QOSAddSocketToFlow(IntPtr handle, IntPtr socket, IntPtr address, int traffic, uint flags, ref uint flow);
    [DllImport("qwave.dll", SetLastError=true)]
    static extern bool QOSRemoveSocketFromFlow(IntPtr handle, IntPtr socket, uint flow, uint flags);
    [DllImport("qwave.dll", SetLastError=true)]
    static extern bool QOSCloseHandle(IntPtr handle);

    // Touch only a socket created by this test. No policy store access or external traffic.
    public static async Task Run()
    {
        var local = IPAddress.Loopback;        using var receiver = new UdpClient(new IPEndPoint(local, 0));
        using var sender = new UdpClient(new IPEndPoint(local, 0));
        sender.Connect((IPEndPoint)receiver.Client.LocalEndPoint);
        async Task Transfer(byte phase)
        {
            using var timeout = new CancellationTokenSource(3000);
            for (int i = 0; i < 16; i++)
            {
                await sender.SendAsync(new byte[]{phase,(byte)i}, 2);
                var reply = await receiver.ReceiveAsync(timeout.Token);
                if (reply.Buffer.Length != 2 || reply.Buffer[0]!=phase || reply.Buffer[1]!=i ||
                    !reply.RemoteEndPoint.Equals(sender.Client.LocalEndPoint)) throw new Exception("Unexpected UDP datagram");
            }
        }
        await Transfer(0);
        // Windows does not support qWAVE on loopback. Register a route only,
        // using a documentation address on a separate socket. Never send to it.
        using var route = new UdpClient(AddressFamily.InterNetwork);
        route.Connect(IPAddress.Parse("192.0.2.1"), 49152);
        uint version = 1, flow = 0;
        if (!QOSCreateHandle(ref version, out var handle)) throw new Win32Exception();
        try
        {
            // QOSTrafficTypeExcellentEffort and QOS_NON_ADAPTIVE_FLOW.
            if (!QOSAddSocketToFlow(handle,route.Client.Handle,IntPtr.Zero,2,2,ref flow))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"QOSAddSocketToFlow failed, error " + Marshal.GetLastWin32Error());
            try { await Transfer(1); }
            finally
            {
                if (!QOSRemoveSocketFromFlow(handle,route.Client.Handle,flow,0)) throw new Win32Exception();
            }
            await Transfer(2);
            Console.WriteLine($"PASS live qWAVE UDP flow {flow} added and removed, separate loopback pair delivered 48/48 datagrams");
        }
        finally { QOSCloseHandle(handle); }
    }
}
