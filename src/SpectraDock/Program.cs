using System;
using SpectraDock.Services;

namespace SpectraDock
{
    /// <summary>Entry point. Background modes are handled here, before any window code loads.</summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            switch (args.Length > 0 ? args[0].ToLowerInvariant() : "")
            {
                case "--sensor-service": return SensorService.RunAsService();
                case "--install-helper": return HelperInstall.Install();
                case "--remove-helper": return HelperInstall.Remove();
                // Older versions registered a sign-in task that still starts this copy as administrator.
                // Use it one last time to install the service, which also deletes the task.
                case "--sensors": return HelperInstall.Current ? HelperInstall.RemoveOldTask() : HelperInstall.Install();
                case "--network-helper": return NetworkIntelligence.NetworkHelper.Serve(args);
                case "--taskbar-guard": return TaskbarGuard.Run(args);
            }
            App.Main();
            return Environment.ExitCode;
        }
    }
}
