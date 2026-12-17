using System;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace SpectraDock.Services
{
    /// <summary>Now-playing info and transport controls via Windows' system media controls (Spotify, browsers, etc.).</summary>
    public sealed class MediaService
    {
        private GlobalSystemMediaTransportControlsSessionManager _manager;
        private GlobalSystemMediaTransportControlsSession _session;

        public event Action Changed;
        public string Title { get; private set; } = "";
        public string Artist { get; private set; } = "";
        public bool IsPlaying { get; private set; }
        public bool HasSession => _session != null;

        public async Task StartAsync()
        {
            try
            {
                _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _manager.CurrentSessionChanged += (s, e) => Attach();
                Attach();
            }
            catch (Exception ex) { Log.Error("Media controls unavailable", ex); }
        }

        private void Attach()
        {
            try
            {
                if (_session != null)
                {
                    _session.MediaPropertiesChanged -= OnProps;
                    _session.PlaybackInfoChanged -= OnPlayback;
                }
                _session = _manager?.GetCurrentSession();
                if (_session != null)
                {
                    _session.MediaPropertiesChanged += OnProps;
                    _session.PlaybackInfoChanged += OnPlayback;
                }
                _ = RefreshAsync();
            }
            catch (Exception ex) { Log.Error("Media attach", ex); }
        }

        private void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => _ = RefreshAsync();
        private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => _ = RefreshAsync();

        private async Task RefreshAsync()
        {
            try
            {
                var session = _session;
                if (session == null)
                {
                    Title = Artist = "";
                    IsPlaying = false;
                }
                else
                {
                    var props = await session.TryGetMediaPropertiesAsync();
                    Title = props?.Title ?? "";
                    Artist = props?.Artist ?? "";
                    IsPlaying = session.GetPlaybackInfo()?.PlaybackStatus ==
                                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                }
                Changed?.Invoke();
            }
            catch (Exception ex) { Log.Error("Media refresh", ex); }
        }

        public async void PlayPause() { try { if (_session != null) await _session.TryTogglePlayPauseAsync(); } catch { } }
        public async void Next() { try { if (_session != null) await _session.TrySkipNextAsync(); } catch { } }
        public async void Previous() { try { if (_session != null) await _session.TrySkipPreviousAsync(); } catch { } }
    }
}
