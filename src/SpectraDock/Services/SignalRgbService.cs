using System;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace SpectraDock.Services
{
    public enum PluginInstallResult { UpToDate, Installed, Updated, Failed }

    /// <summary>
    /// Two-way SignalRGB integration:
    ///  1) The bundled plugin (Plugin/SpectraDock.js) makes SignalRGB treat the dock as a lighting device and
    ///     streams LED colors to us over UDP on localhost.
    ///  2) Application URLs (signalrgb://effect/apply/...) switch effects for game mode and alerts.
    /// </summary>
    public sealed class SignalRgbService : IDisposable
    {
        public const int Port = 47555;
        public const int UnderglowLeds = 12, RingLeds = 3;
        public const int MaxLeds = 255;
        /// <summary>Edge LEDs in the latest frame: 48 with the current plugin, 26 with the first version.</summary>
        public int EdgeLeds { get; private set; } = 48;
        /// <summary>The glass grid from add-on 1.2.0 (columns along the dock, rows across it); 0 with older add-ons.</summary>
        public int GlassCols { get; private set; }
        public int GlassRows { get; private set; }
        public int GlassStart => EdgeLeds + UnderglowLeds + RingLeds;
        /// <summary>1 = add-on up to 1.1.0 (no Glass zone), 2 = add-on 1.2.0 or later. 0 until the first frame.</summary>
        public int Protocol { get; private set; }

        private UdpClient _udp;
        private CancellationTokenSource _cts;
        private Color[] _frame = new Color[MaxLeds];
        private DateTime _lastFrame = DateTime.MinValue;
        private readonly object _gate = new object();
        private bool _badFrameLogged;

        public event Action FrameReceived;

        public bool IsStreaming => (DateTime.Now - _lastFrame).TotalSeconds < 2;

        public static string PluginFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WhirlwindFX", "Plugins");
        public static string PluginPath => Path.Combine(PluginFolder, "NexusDock.js");
        public static bool PluginInstalled => File.Exists(PluginPath);

        public void Start()
        {
            if (_udp != null) return;
            try
            {
                _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, Port));
                _cts = new CancellationTokenSource();
                _ = ReceiveLoop(_cts.Token);
                Log.Info("SignalRGB listener on 127.0.0.1:" + Port);
            }
            catch (Exception ex) { Log.Error("SignalRGB listener could not start", ex); _udp = null; }
        }

        public void Stop()
        {
            try { _cts?.Cancel(); _udp?.Dispose(); } catch { }
            _udp = null;
            _lastFrame = DateTime.MinValue;
        }

        private async Task ReceiveLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _udp != null)
            {
                try
                {
                    var res = await _udp.ReceiveAsync(ct);
                    var b = res.Buffer;
                    AcceptFrame(b);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex) { Log.Error("SignalRGB receive", ex); await Task.Delay(500); }
            }
        }

        internal void AcceptFrame(byte[] b)
        {
            // v1: 'N' 'X' 'D' 1 count rgb...   (count 0 = SignalRGB shutting down)
            // v2: 'N' 'X' 'D' 2 edge underglow rings glassCols glassRows rgb...
            if (b.Length < 5 || b[0] != (byte)'N' || b[1] != (byte)'X' || b[2] != (byte)'D') return;
            int count, header;
            if (b[3] >= 2 && b.Length >= 9)
            {
                header = 9;
                count = b[4] + b[5] + b[6] + b[7] * b[8];
            }
            else { header = 5; count = b[4]; }
            if (count == 0 || b[4] == 0) { _lastFrame = DateTime.MinValue; FrameReceived?.Invoke(); return; }
            if (!RgbFrame.Fits(b, UnderglowLeds + RingLeds, MaxLeds))
            {
                if (!_badFrameLogged) Log.Info("SignalRGB frame ignored: LED counts don't match its size");
                _badFrameLogged = true;
                return;
            }
            int proto = header == 9 ? 2 : 1;
            if (proto != Protocol || (proto == 2 && (b[7] != GlassCols || b[8] != GlassRows)))
                Log.Info(proto == 2 ? $"SignalRGB add-on: 1.2.0 or later, Glass zone {b[7]}x{b[8]}" : "SignalRGB add-on: older version (no Glass zone)");
            Protocol = proto;
            lock (_gate)
            {
                if (header == 9)
                {
                    EdgeLeds = b[4];
                    GlassCols = b[7]; GlassRows = b[8];
                }
                else
                {
                    if (count > UnderglowLeds + RingLeds) EdgeLeds = count - UnderglowLeds - RingLeds;
                    GlassCols = GlassRows = 0;
                }
                for (int i = 0; i < Math.Min(count, MaxLeds); i++)
                {
                    int o = header + i * 3;
                    if (o + 2 >= b.Length) break;
                    _frame[i] = Color.FromRgb(b[o], b[o + 1], b[o + 2]);
                }
            }
            _lastFrame = DateTime.Now;
            FrameReceived?.Invoke();
        }

        public void CopyFrameTo(Color[] destination)
        {
            lock (_gate) Array.Copy(_frame, destination, MaxLeds);
        }

        // ---------- plugin install ----------

        public const string AddonRepo = "https://github.com/jmmcglothin-byte/SpectraDock-Lights";

        /// <summary>
        /// SignalRGB only loads network devices from add-ons, so this opens SignalRGB's own add-on installer
        /// for the public NexusDock-SignalRGB repo.
        /// </summary>
        public static bool OpenAddonInstall()
        {
            try
            {
                Process.Start(new ProcessStartInfo("signalrgb://addon/install?url=" + AddonRepo) { UseShellExecute = true });
                Log.Info("Opened SignalRGB add-on install for " + AddonRepo);
                return true;
            }
            catch (Exception ex) { Log.Error("SignalRGB add-on install link", ex); return false; }
        }

        /// <summary>Removes the copy older builds put in Documents\WhirlwindFX\Plugins (SignalRGB ignores it there).</summary>
        public static void RemoveLegacyPluginCopy()
        {
            foreach (var docs in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents")
            })
            {
                try
                {
                    string f = Path.Combine(docs, "WhirlwindFX", "Plugins", "NexusDock.js");
                    if (File.Exists(f)) { File.Delete(f); Log.Info("Removed old plugin copy at " + f); }
                }
                catch (Exception ex) { Log.Error("Remove old plugin copy", ex); }
            }
        }

        /// <summary>Installs the plugin if it's missing, or replaces it if this build carries a different version.</summary>
        public static PluginInstallResult EnsurePluginCurrent(out string error)
        {
            error = null;
            try
            {
                byte[] bundled;
                using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("SpectraDock.Plugin.js"))
                {
                    if (res == null) { error = "Plugin file is missing from this build."; return PluginInstallResult.Failed; }
                    using var ms = new MemoryStream();
                    res.CopyTo(ms);
                    bundled = ms.ToArray();
                }
                bool existed = File.Exists(PluginPath);
                if (existed && File.ReadAllBytes(PluginPath).AsSpan().SequenceEqual(bundled)) return PluginInstallResult.UpToDate;
                Directory.CreateDirectory(PluginFolder);
                File.WriteAllBytes(PluginPath, bundled);
                Log.Info((existed ? "Updated" : "Installed") + " SignalRGB plugin at " + PluginPath);
                return existed ? PluginInstallResult.Updated : PluginInstallResult.Installed;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Error("Plugin install", ex);
                return PluginInstallResult.Failed;
            }
        }

        public static bool InstallPlugin(out string error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(PluginFolder);
                using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("SpectraDock.Plugin.js");
                if (res == null) { error = "Plugin file is missing from this build."; return false; }
                using var file = File.Create(PluginPath);
                res.CopyTo(file);
                return true;
            }
            catch (Exception ex) { error = ex.Message; Log.Error("Plugin install", ex); return false; }
        }

        // ---------- effects ----------

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(800) };

        public static void ApplyEffect(string effectName)
        {
            if (string.IsNullOrWhiteSpace(effectName)) return;
            try
            {
                string url = "signalrgb://effect/apply/" + Uri.EscapeDataString(effectName.Trim()) + "?-silentlaunch-";
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                Log.Info("SignalRGB effect applied: " + effectName);
            }
            catch (Exception ex) { Log.Error("SignalRGB effect apply", ex); }
        }

        /// <summary>Current effect name via the local API (SignalRGB Pro). Null if unavailable.</summary>
        public static async Task<string> GetCurrentEffectAsync()
        {
            try
            {
                string json = await Http.GetStringAsync("http://127.0.0.1:16038/api/v1/lighting");
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("data", out var data) &&
                    data.TryGetProperty("attributes", out var attrs) &&
                    attrs.TryGetProperty("name", out var name))
                    return name.GetString();
            }
            catch { }
            return null;
        }

        /// <summary>Names of every installed effect via the local API (SignalRGB Pro, SignalRGB running). Null if unavailable.</summary>
        public static async Task<System.Collections.Generic.List<string>> ListEffectsAsync()
        {
            try
            {
                string json = await Http.GetStringAsync("http://127.0.0.1:16038/api/v1/lighting/effects");
                using var doc = JsonDocument.Parse(json);
                var names = new System.Collections.Generic.List<string>();
                foreach (var item in doc.RootElement.GetProperty("data").GetProperty("items").EnumerateArray())
                    if (item.TryGetProperty("attributes", out var a) && a.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString()))
                        names.Add(n.GetString().Trim());
                return names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch { return null; }
        }

        public void Dispose() => Stop();
    }
}
