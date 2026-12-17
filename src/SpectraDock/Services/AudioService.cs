using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SpectraDock.Interop;

namespace SpectraDock.Services
{
    public class AudioDevice
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsDefault { get; set; }
    }

    /// <summary>Lists playback devices and switches the default one (headset ↔ speakers).</summary>
    public static class AudioService
    {
        private const int DEVICE_STATE_ACTIVE = 1;

        public static List<AudioDevice> GetOutputs()
        {
            var list = new List<AudioDevice>();
            IMMDeviceEnumerator en = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                string defaultId = null;
                if (en.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out IMMDevice def) == 0 && def != null)
                {
                    def.GetId(out defaultId);
                    Marshal.ReleaseComObject(def);
                }

                if (en.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE, out IMMDeviceCollection col) != 0) return list;
                col.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    if (col.Item(i, out IMMDevice dev) != 0 || dev == null) continue;
                    try
                    {
                        dev.GetId(out string id);
                        list.Add(new AudioDevice { Id = id, Name = FriendlyName(dev) ?? id, IsDefault = id == defaultId });
                    }
                    finally { Marshal.ReleaseComObject(dev); }
                }
                Marshal.ReleaseComObject(col);
            }
            catch (Exception ex) { Log.Error("Audio device list", ex); }
            finally { if (en != null) Marshal.ReleaseComObject(en); }
            return list;
        }

        public static bool SetDefault(string deviceId)
        {
            try
            {
                var policy = (IPolicyConfig)new PolicyConfigClient();
                int a = policy.SetDefaultEndpoint(deviceId, ERole.eConsole);
                int b = policy.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
                int c = policy.SetDefaultEndpoint(deviceId, ERole.eCommunications);
                Marshal.ReleaseComObject(policy);
                return a == 0 && b == 0;
            }
            catch (Exception ex)
            {
                Log.Error("Set default audio device", ex);
                return false;
            }
        }

        private static string FriendlyName(IMMDevice dev)
        {
            if (dev.OpenPropertyStore(0 /* STGM_READ */, out IPropertyStore store) != 0 || store == null) return null;
            try
            {
                var key = CoreAudioNative.PKEY_Device_FriendlyName;
                if (store.GetValue(ref key, out PROPVARIANT pv) != 0) return null;
                try { return pv.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(pv.p1) : null; }
                finally { CoreAudioNative.PropVariantClear(ref pv); }
            }
            finally { Marshal.ReleaseComObject(store); }
        }
    }
}
