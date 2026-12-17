using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using SpectraDock.Services;

namespace SpectraDock.Views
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
            if (_updateWindow != null) { if (manual) _updateWindow.Activate(); return; }
            if (manual && _pendingUpdate != null) { ShowUpdateWindow(_pendingUpdate); return; }
            if (UpdateService.CurrentBuild == 0)
            {
                if (manual) MessageBox.Show("This is a local test build, so it can't update itself.", "SpectraDock");
                return;
            }
            UpdateInfo info;
            try { info = await UpdateService.CheckAsync(); }
            catch (Exception ex)
            {
                Log.Error("Update check", ex);
                if (manual) MessageBox.Show("Couldn't check for updates.\n\n" + ex.Message, "SpectraDock", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (info == null)
            {
                if (manual) Notify($"You're up to date ({Log.BuildLabel}).");
                return;
            }
            if (!manual && info.Build == S.SkippedBuild) return;
            Log.Info($"Update available: build {info.Build}");

            if (!manual)
            {
                // Found by the automatic check: don't take over the screen. A notification you can click, and the
                // Settings button turns yellow until you look at it.
                _pendingUpdate = info;
                MarkUpdateWaiting(true);
                NotifyClick($"SpectraDock {info.Version} is ready. Click here to install it, or use the yellow Settings button on the dock whenever you like.",
                    () => ShowUpdateWindow(info));
                return;
            }
            ShowUpdateWindow(info);
        }

        private UpdateInfo _pendingUpdate;

        /// <summary>The Settings button (and the tray menu) show that an update is waiting.</summary>
        private void MarkUpdateWaiting(bool waiting)
        {
            try
            {
                SettingsButton.ClearValue(ForegroundProperty);
                SettingsButton.BeginAnimation(OpacityProperty, null);
                if (SettingsButton.Content is System.Windows.Controls.TextBlock) SettingsButton.Content = "\uE712";
                SettingsButton.Effect = null;
                SettingsButton.ToolTip = "Settings";
                if (waiting && _pendingUpdate != null)
                {
                    // The dots pulse in the dock's accent color with a soft glow until you open the update.
                    var accent = (VM.AccentBrush as System.Windows.Media.SolidColorBrush)?.Color ?? System.Windows.Media.Color.FromRgb(255, 214, 10);
                    SettingsButton.Foreground = new System.Windows.Media.SolidColorBrush(accent);
                    var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = accent, ShadowDepth = 0, BlurRadius = 14, Opacity = 0.9 };
                    SettingsButton.Effect = glow;
                    var ease = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut };
                    glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(0.15, 1.0, TimeSpan.FromSeconds(1.65))
                        { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever, EasingFunction = ease });
                    glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(6, 18, TimeSpan.FromSeconds(1.65))
                        { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever, EasingFunction = ease });
                    SettingsButton.BeginAnimation(OpacityProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(0.7, 1.0, TimeSpan.FromSeconds(1.65))
                        { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever, EasingFunction = ease });
                    // ...and turn once every few seconds (a quick spin, then a rest, so it doesn't look like "loading").
                    var spin = new System.Windows.Media.RotateTransform();
                    SettingsButton.Content = new System.Windows.Controls.TextBlock
                    {
                        Text = "\uE712", RenderTransform = spin, RenderTransformOrigin = new Point(0.5, 0.5),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    };
                    var turn = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames
                    { Duration = TimeSpan.FromSeconds(3.3), RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever };
                    turn.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(0, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.Zero)));
                    turn.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(360, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.9)),
                        new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut }));
                    turn.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(360, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3.3))));
                    spin.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, turn);
                    SettingsButton.ToolTip = $"SpectraDock {_pendingUpdate.Version} is ready: click to see it";
                }
                if (_updateMenuItem != null)
                    _updateMenuItem.Text = waiting && _pendingUpdate != null ? $"Install update ({_pendingUpdate.Version})" : "Check for updates";
            }
            catch (Exception ex) { Log.Error("Update marker", ex); }
        }

        private void ShowUpdateWindow(UpdateInfo info)
        {
            if (_updateWindow != null) { _updateWindow.Activate(); return; }
            _updateWindow = new UpdateWindow(info, UpdateService.CurrentBuild);
            _updateWindow.Closed += (s, e) =>
            {
                _updateWindow = null;
                // You've seen it: back to normal. It's still there under Check for updates.
                _pendingUpdate = null;
                MarkUpdateWaiting(false);
            };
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
                    var r = MessageBox.Show("The update downloaded, but SpectraDock couldn't replace its own file (" + ex.Message +
                        ").\n\nThis can happen if it's in a protected folder like Program Files. Open the download page to update by hand?",
                        "SpectraDock", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (r == MessageBoxResult.Yes)
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(info.PageUrl) { UseShellExecute = true });
                }
            };
            _updateWindow.Show();
            _updateWindow.Activate();
        }
    }
}
