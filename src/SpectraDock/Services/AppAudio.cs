using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SpectraDock.Interop;

namespace SpectraDock.Services
{
    public class MixerDevice
    {
        public string Id;
        public string Name;       // "Speakers", "Headphones", "LG TV"…
        public string Adapter;    // "Realtek(R) Audio", "NVIDIA High Definition Audio"…
        public int FormFactor;    // 1 speakers, 3 headphones, 5 headset, 9 display (HDMI/DP), 8 S/PDIF…
        public bool IsDefault;
        internal IAudioEndpointVolume Volume;
        internal IAudioMeterInformation Meter;
    }

    public class MixerApp
    {
        public string Key;        // exe path (lower case), or "system" for Windows sounds
        public string Name;
        public string ExePath;
        public bool IsSystem;
        public string DeviceId;   // the device it plays on now
        public bool Pinned;       // routed on purpose (not just following the default device)
        public readonly List<uint> Pids = new();
        internal readonly List<ISimpleAudioVolume> Volumes = new();
        internal readonly List<IAudioMeterInformation> Meters = new();
    }

    /// <summary>
    /// The per-app mixer: every playback device, every app playing sound, their volumes and live levels, and which
    /// device each app plays through. Routing an app uses Windows' own per-app output setting (the one in
    /// Settings › System › Sound › Volume mixer), so Windows remembers it for that app.
    /// Lives on the UI thread (the audio objects are used from the thread that created them).
    /// </summary>
    public sealed class AppAudioMixer : IDisposable
    {
        public List<MixerDevice> Devices { get; private set; } = new();
        public List<MixerApp> Apps { get; private set; } = new();
        private readonly List<object> _com = new();
        private static Guid Ctx = Guid.NewGuid();

        private static Guid IID_IAudioEndpointVolume = typeof(IAudioEndpointVolume).GUID;
        private static Guid IID_IAudioMeterInformation = typeof(IAudioMeterInformation).GUID;
        private static Guid IID_IAudioSessionManager2 = typeof(IAudioSessionManager2).GUID;
        private const int CLSCTX_ALL = 23;

        /// <summary>A short fingerprint of what's on screen (devices, apps, where each app plays), so the window
        /// only rebuilds when something actually changed.</summary>
        public string Signature { get; private set; } = "";

        public void Refresh()
        {
            Release();
            var devices = new List<MixerDevice>();
            var apps = new Dictionary<string, MixerApp>(StringComparer.OrdinalIgnoreCase);
            IMMDeviceEnumerator en = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                _com.Add(en);
                string defaultId = null;
                if (en.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out IMMDevice def) == 0 && def != null)
                {
                    def.GetId(out defaultId);
                    Marshal.ReleaseComObject(def);
                }
                if (en.EnumAudioEndpoints(EDataFlow.eRender, 1, out IMMDeviceCollection col) != 0) return;
                _com.Add(col);
                col.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    if (col.Item(i, out IMMDevice dev) != 0 || dev == null) continue;
                    _com.Add(dev);
                    dev.GetId(out string id);
                    var md = new MixerDevice
                    {
                        Id = id,
                        IsDefault = id == defaultId,
                        Name = Prop(dev, CoreAudioNative.PKEY_Device_DeviceDesc) ?? Prop(dev, CoreAudioNative.PKEY_Device_FriendlyName) ?? "Speakers",
                        Adapter = Prop(dev, CoreAudioNative.PKEY_DeviceInterface_FriendlyName) ?? "",
                        FormFactor = PropUInt(dev, CoreAudioNative.PKEY_AudioEndpoint_FormFactor),
                    };
                    md.Volume = Activate<IAudioEndpointVolume>(dev, IID_IAudioEndpointVolume);
                    md.Meter = Activate<IAudioMeterInformation>(dev, IID_IAudioMeterInformation);
                    devices.Add(md);

                    var mgr = Activate<IAudioSessionManager2>(dev, IID_IAudioSessionManager2);
                    if (mgr == null || mgr.GetSessionEnumerator(out IAudioSessionEnumerator sessions) != 0 || sessions == null) continue;
                    _com.Add(sessions);
                    sessions.GetCount(out int n);
                    for (int k = 0; k < n; k++)
                    {
                        if (sessions.GetSession(k, out object o) != 0 || o == null) continue;
                        _com.Add(o);
                        if (o is not IAudioSessionControl2 ctl) continue;
                        ctl.GetState(out int state);
                        if (state == 2) continue;              // expired
                        ctl.GetProcessId(out uint pid);
                        bool system = ctl.IsSystemSoundsSession() == 0;
                        string exe = system ? null : ExeOf(pid);
                        if (!system && exe == null) continue;  // process gone
                        string key = system ? "system" : exe.ToLowerInvariant();
                        if (!apps.TryGetValue(key, out var app))
                        {
                            app = new MixerApp { Key = key, IsSystem = system, ExePath = exe, Name = system ? "System sounds" : AppName(exe, ctl) };
                            apps[key] = app;
                        }
                        if (!app.Pids.Contains(pid)) app.Pids.Add(pid);
                        if (o is ISimpleAudioVolume v) app.Volumes.Add(v);
                        if (o is IAudioMeterInformation m) app.Meters.Add(m);
                        // A session that's playing tells us which device the app is on right now.
                        if (app.DeviceId == null || state == 1) app.DeviceId = id;
                    }
                }
            }
            catch (Exception ex) { Log.Error("Audio mixer refresh", ex); }

            // Where each app is set to play (its own choice, or the default device).
            string defId = devices.FirstOrDefault(d => d.IsDefault)?.Id;
            foreach (var app in apps.Values)
            {
                string pinned = null;
                if (!app.IsSystem)
                    foreach (var pid in app.Pids) { pinned = AppAudioRouting.Get(pid); if (pinned != null) break; }
                if (pinned != null && devices.Any(d => d.Id == pinned)) { app.DeviceId = pinned; app.Pinned = true; }
                // Not routed: it's wherever it's actually playing (an app can pick its own device, like Discord does).
                else if (app.DeviceId == null || !devices.Any(d => d.Id == app.DeviceId)) app.DeviceId = defId;
            }

            Devices = devices
                .OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
            Apps = apps.Values.OrderBy(a => a.IsSystem).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
            Signature = string.Join("|", Devices.Select(d => d.Id + (d.IsDefault ? "*" : ""))) + "#" +
                        string.Join("|", Apps.Select(a => a.Key + "@" + a.DeviceId + (a.Pinned ? "!" : "")));
        }

        // ---------- volumes, mutes, levels ----------

        public static float DeviceVolume(MixerDevice d) { try { if (d.Volume?.GetMasterVolumeLevelScalar(out float v) == 0) return v; } catch { } return 0; }
        public static bool DeviceMuted(MixerDevice d) { try { if (d.Volume?.GetMute(out bool m) == 0) return m; } catch { } return false; }
        public static void SetDeviceVolume(MixerDevice d, float v) { try { d.Volume?.SetMasterVolumeLevelScalar(Math.Clamp(v, 0, 1), ref Ctx); } catch { } }
        public static void SetDeviceMute(MixerDevice d, bool m) { try { d.Volume?.SetMute(m, ref Ctx); } catch { } }
        public static float DeviceLevel(MixerDevice d) { try { if (d.Meter?.GetPeakValue(out float p) == 0) return p; } catch { } return 0; }

        public static float AppVolume(MixerApp a)
        {
            foreach (var v in a.Volumes) try { if (v.GetMasterVolume(out float x) == 0) return x; } catch { }
            return 1;
        }
        public static bool AppMuted(MixerApp a)
        {
            foreach (var v in a.Volumes) try { if (v.GetMute(out bool m) == 0) return m; } catch { }
            return false;
        }
        public static void SetAppVolume(MixerApp a, float x) { foreach (var v in a.Volumes) try { v.SetMasterVolume(Math.Clamp(x, 0, 1), ref Ctx); } catch { } }
        public static void SetAppMute(MixerApp a, bool m) { foreach (var v in a.Volumes) try { v.SetMute(m, ref Ctx); } catch { } }
        public static float AppLevel(MixerApp a)
        {
            float best = 0;
            foreach (var m in a.Meters) try { if (m.GetPeakValue(out float p) == 0 && p > best) best = p; } catch { }
            return best;
        }

        /// <summary>Plays the app through a device from now on (null: back to following the default device).</summary>
        public static bool Route(MixerApp a, string deviceId)
        {
            if (a.IsSystem) return false;
            bool ok = true;
            foreach (var pid in a.Pids) ok &= AppAudioRouting.Set(pid, deviceId);
            Log.Info($"Audio: {a.Name} -> {(deviceId == null ? "default device" : deviceId)} ({(ok ? "ok" : "failed")})");
            return ok;
        }

        // ---------- helpers ----------

        private T Activate<T>(IMMDevice dev, Guid iid) where T : class
        {
            try
            {
                if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o) == 0 && o != null) { _com.Add(o); return o as T; }
            }
            catch { }
            return null;
        }

        private static string Prop(IMMDevice dev, PROPERTYKEY key)
        {
            if (dev.OpenPropertyStore(0, out IPropertyStore store) != 0 || store == null) return null;
            try
            {
                if (store.GetValue(ref key, out PROPVARIANT pv) != 0) return null;
                try { return pv.vt == 31 ? Marshal.PtrToStringUni(pv.p1) : null; }
                finally { CoreAudioNative.PropVariantClear(ref pv); }
            }
            catch { return null; }
            finally { Marshal.ReleaseComObject(store); }
        }

        private static int PropUInt(IMMDevice dev, PROPERTYKEY key)
        {
            if (dev.OpenPropertyStore(0, out IPropertyStore store) != 0 || store == null) return 0;
            try
            {
                if (store.GetValue(ref key, out PROPVARIANT pv) != 0) return 0;
                try { return pv.vt == 19 /* VT_UI4 */ ? (int)(pv.p1.ToInt64() & 0xFFFFFFFF) : 0; }
                finally { CoreAudioNative.PropVariantClear(ref pv); }
            }
            catch { return 0; }
            finally { Marshal.ReleaseComObject(store); }
        }

        private static readonly Dictionary<uint, string> ExeCache = new();
        private static string ExeOf(uint pid)
        {
            if (ExeCache.TryGetValue(pid, out var cached)) return cached;
            string path = null;
            try { path = Native.GetProcessPath(pid); } catch { }
            if (path != null) ExeCache[pid] = path;
            return path;
        }

        private static string AppName(string exe, IAudioSessionControl2 ctl)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) return Tidy(info.FileDescription);
                if (!string.IsNullOrWhiteSpace(info.ProductName)) return Tidy(info.ProductName);
            }
            catch { }
            try { if (ctl.GetDisplayName(out string n) == 0 && !string.IsNullOrWhiteSpace(n) && !n.StartsWith("@")) return n; } catch { }
            return Path.GetFileNameWithoutExtension(exe);
        }

        private static string Tidy(string s) => s.Replace("®", "").Replace("™", "").Trim();

        private void Release()
        {
            foreach (var o in _com) try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
            _com.Clear();
        }

        public void Dispose() => Release();
    }

    /// <summary>
    /// Windows' per-app output device (Settings › System › Sound › Volume mixer). The interface isn't public, but it's
    /// stable and used by EarTrumpet and similar tools: Windows.Media.Internal.AudioPolicyConfig.
    /// </summary>
    public static class AppAudioRouting
    {
        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);
        [DllImport("combase.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int WindowsCreateString(string src, int length, out IntPtr hstring);
        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int WindowsDeleteString(IntPtr hstring);
        [DllImport("combase.dll", PreserveSig = true)]
        private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

        private const string Token = @"\\?\SWD#MMDEVAPI#";
        private const string RenderInterface = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
        // IInspectable (6 methods) + 19 methods that come first in the interface.
        private const int SetIndex = 25, GetIndex = 26;

        private static IntPtr _factory;
        private static bool _tried;

        private static IntPtr Factory()
        {
            if (_tried) return _factory;
            _tried = true;
            IntPtr name = IntPtr.Zero;
            try
            {
                const string cls = "Windows.Media.Internal.AudioPolicyConfig";
                WindowsCreateString(cls, cls.Length, out name);
                // Windows 11 / 10 21H2+, then the older Windows 10 version of the interface.
                foreach (var g in new[] { "ab3d4648-e242-459f-b02f-541c70306324", "2a59116d-6c4f-45e0-a74f-707e3fef9258" })
                {
                    var iid = new Guid(g);
                    if (RoGetActivationFactory(name, ref iid, out IntPtr f) == 0 && f != IntPtr.Zero) { _factory = f; break; }
                }
                if (_factory == IntPtr.Zero) Log.Info("Per-app audio routing isn't available on this Windows version");
            }
            catch (Exception ex) { Log.Error("Audio routing factory", ex); }
            finally { if (name != IntPtr.Zero) WindowsDeleteString(name); }
            return _factory;
        }

        public static bool Available => Factory() != IntPtr.Zero;

        public static unsafe bool Set(uint pid, string deviceId)
        {
            var f = Factory();
            if (f == IntPtr.Zero) return false;
            IntPtr h = IntPtr.Zero;
            try
            {
                if (!string.IsNullOrEmpty(deviceId))
                {
                    string full = Token + deviceId + RenderInterface;
                    WindowsCreateString(full, full.Length, out h);
                }
                var vtbl = *(IntPtr**)f;
                var set = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int, IntPtr, int>)vtbl[SetIndex];
                int a = set(f, pid, (int)EDataFlow.eRender, (int)ERole.eMultimedia, h);
                int b = set(f, pid, (int)EDataFlow.eRender, (int)ERole.eConsole, h);
                return a >= 0 && b >= 0;
            }
            catch (Exception ex) { Log.Error("Set app audio device", ex); return false; }
            finally { if (h != IntPtr.Zero) WindowsDeleteString(h); }
        }

        /// <summary>The device an app was set to (null when it follows the default device).</summary>
        public static unsafe string Get(uint pid)
        {
            var f = Factory();
            if (f == IntPtr.Zero) return null;
            IntPtr h = IntPtr.Zero;
            try
            {
                var vtbl = *(IntPtr**)f;
                var get = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int, IntPtr*, int>)vtbl[GetIndex];
                if (get(f, pid, (int)EDataFlow.eRender, (int)ERole.eMultimedia, &h) < 0 || h == IntPtr.Zero) return null;
                var raw = WindowsGetStringRawBuffer(h, out uint len);
                string s = Marshal.PtrToStringUni(raw, (int)len);
                if (string.IsNullOrEmpty(s)) return null;
                if (s.StartsWith(Token, StringComparison.OrdinalIgnoreCase)) s = s.Substring(Token.Length);
                int i = s.IndexOf('#');
                if (i >= 0) s = s.Substring(0, i);
                return s;
            }
            catch { return null; }
            finally { if (h != IntPtr.Zero) WindowsDeleteString(h); }
        }
    }
}
