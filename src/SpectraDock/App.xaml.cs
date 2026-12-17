using System;
using System.Linq;
using System.Threading;
using System.Windows;
using SpectraDock.Services;
using SpectraDock.Views;

namespace SpectraDock
{
    public partial class App : Application
    {
        private Mutex _instance;
        private EventWaitHandle _quit;
        private DockWindow _dock;

        protected override void OnStartup(StartupEventArgs e)
        {
            // Helper modes (run elevated, no UI).
            if (e.Args.Length > 0 && e.Args[0] == "--network-helper")
            {
                Environment.Exit(NetworkIntelligence.NetworkHelper.Serve(e.Args));
                return;
            }
            if (e.Args.Contains("--sensors", StringComparer.OrdinalIgnoreCase))
            {
                Environment.Exit(RunSensorHelper());
                return;
            }
            if (e.Args.Contains("--quit", StringComparer.OrdinalIgnoreCase))
            {
                Environment.Exit(QuitSignal.Run());
                return;
            }
            if (e.Args.Contains("--install-pawnio", StringComparer.OrdinalIgnoreCase))
            {
                Environment.Exit(PawnIoSetup.InstallElevated());
                return;
            }
            if (e.Args.Contains("--install-task", StringComparer.OrdinalIgnoreCase))
            {
                Environment.Exit(StartupService.InstallSensorTask());
                return;
            }

            if (e.Args.Contains("--admin-browser", StringComparer.OrdinalIgnoreCase))
            {
                AdminTools.RunAdminFileBrowser();
                Environment.Exit(0);
                return;
            }

            int i = Array.FindIndex(e.Args, a => a.Equals("--delete-paths", StringComparison.OrdinalIgnoreCase));
            if (i >= 0 && i + 1 < e.Args.Length)
            {
                Environment.Exit(LeftoverFinder.RunElevatedDelete(e.Args[i + 1]));
                return;
            }
            i = Array.FindIndex(e.Args, a => a.Equals("--startup-set", StringComparison.OrdinalIgnoreCase));
            if (i >= 0 && i + 1 < e.Args.Length)
            {
                Environment.Exit(StartupManager.RunElevatedSet(e.Args[i + 1]));
                return;
            }

            // After a self-update: wait for the old copy to close, then remove it.
            UpdateService.FinishUpdate(e.Args);

            _instance = new Mutex(true, SensorHost.DockMutexName, out bool first);
            if (!first)
            {
                Log.Info("Another dock is already running; exiting");
                Shutdown();
                return;
            }

            DispatcherUnhandledException += (s, ex) =>
            {
                Log.Error("Unhandled UI exception", ex.Exception);
                ex.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s, ex) =>
            {
                Log.Error("Fatal exception", ex.ExceptionObject as Exception);
                TaskbarService.RestoreFromLockFile();
            };
            AppDomain.CurrentDomain.ProcessExit += (s, ex) => TaskbarService.RestoreFromLockFile();
            SessionEnding += (s, ex) => _dock?.Cleanup();

            base.OnStartup(e);
            Log.Info("SpectraDock starting (" + SpectraDock.Services.Log.BuildLabel + ")");

            // If the dock crashed last time, put the taskbar back before applying settings again.
            TaskbarService.RestoreFromLockFile();

            bool firstUse = !System.IO.File.Exists(SettingsStore.FilePath);
            var settings = SettingsStore.Load();
            _dock = new DockWindow(settings);
            _dock.Show();
            Views.NetworkSession.Start(_dock);
            if (firstUse)
            {
                _dock.SaveSettings();
                Dispatcher.BeginInvoke(new Action(() => _dock.OpenSettings("Welcome")),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            // The installer / uninstaller asks the dock to close properly (taskbar back, helper stopped).
            _quit = QuitSignal.Listen(() => Dispatcher.BeginInvoke(new Action(() => { Log.Info("Closing: asked by the installer"); _dock?.Quit(); })), reset: true);
        }

        private static int RunSensorHelper()
        {
            // Only one helper at a time.
            using var helperMutex = new Mutex(true, "Local\\NexusDock_SensorHelper", out bool first);
            if (!first) return 0;
            try { return SensorHost.Run(); }
            catch (Exception ex) { Log.Error("Sensor helper crashed", ex); return 1; }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Views.NetworkSession.Stop(true);
            _dock?.Cleanup();
            try { _instance?.ReleaseMutex(); } catch { }
            base.OnExit(e);
        }
    }
}
