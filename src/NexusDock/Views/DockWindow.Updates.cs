using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using NexusDock.Services;

namespace NexusDock.Views
{
    public partial class DockWindow
    {
        private DispatcherTimer _updateTimer;
        private UpdateWindow _updateWindow;

        /// <summary>First check 90 seconds after start (so it doesn't slow down sign-in), then every 6 hours.</summary>
        private void StartUpdateChecks()
        {
            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
            _updateTimer.Tick += async (s, e) =>
            {
                _updateTimer.Interval = TimeSpan.FromHours(6);
                if (S.AutoUpdateCheck) await CheckForUpdatesAsync(false);
            };
            _updateTimer.Start();

            // Memory use in the log: once after start-up settles, then every 10 minutes.
            var mem = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            bool first = true;
            mem.Tick += (s, e) =>
            {
                mem.Interval = TimeSpan.FromMinutes(10);
                Log.Info("Memory: " + Log.MemoryLine());
                if (first) { first = false; Log.LogMemoryBreakdown(); }
            };
            mem.Start();
        }

        /// <summary>Looks for a newer build. Manual checks always answer; automatic ones stay quiet unless there's an update.</summary>
        public async Task CheckForUpdatesAsync(bool manual)
        {
            if (_updateWindow != null) { _updateWindow.Activate(); return; }
            if (UpdateService.CurrentBuild == 0)
            {
                if (manual) MessageBox.Show("This is a local test build, so it can't update itself.", "Nexus Dock");
                return;
            }
            UpdateInfo info;
            try { info = await UpdateService.CheckAsync(); }
            catch (Exception ex)
            {
                Log.Error("Update check", ex);
                if (manual) MessageBox.Show("Couldn't check for updates.\n\n" + ex.Message, "Nexus Dock", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (info == null)
            {
                if (manual) Notify($"You're up to date ({Log.BuildLabel}).");
                return;
            }
            if (!manual && info.Build == S.SkippedBuild) return;
            Log.Info($"Update available: build {info.Build}");

            _updateWindow = new UpdateWindow(info, UpdateService.CurrentBuild);
            _updateWindow.Closed += (s, e) => _updateWindow = null;
            _updateWindow.Skipped += () => { S.SkippedBuild = info.Build; SaveSettings(); };
            _updateWindow.Downloaded += exe =>
            {
                try
                {
                    UpdateService.InstallAndRestart(exe);
                    Quit();
                }
                catch (Exception ex)
                {
                    Log.Error("Installing update", ex);
                    var r = MessageBox.Show("The update downloaded, but Nexus Dock couldn't replace its own file (" + ex.Message +
                        ").\n\nThis can happen if it's in a protected folder like Program Files. Open the download page to update by hand?",
                        "Nexus Dock", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (r == MessageBoxResult.Yes)
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(info.PageUrl) { UseShellExecute = true });
                }
            };
            _updateWindow.Show();
            _updateWindow.Activate();
        }
    }
}
