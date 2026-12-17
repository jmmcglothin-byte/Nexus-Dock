using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace SpectraDock.Services
{
    public class ConnectivityState
    {
        public bool WifiAdapter { get; set; }
        public bool WifiConnected { get; set; }
        public string WifiSsid { get; set; }
        public int WifiBars { get; set; }        // 0..5
        public string WifiIp { get; set; }

        public bool LanAdapter { get; set; }
        public bool LanConnected { get; set; }
        public string LanName { get; set; }
        public long LanSpeedBps { get; set; }
        public string LanIp { get; set; }

        public bool Internet { get; set; }

        public bool BluetoothAdapter { get; set; }
        public bool BluetoothOn { get; set; }
        public List<string> BluetoothDevices { get; set; } = new List<string>();
    }

    /// <summary>Current Wi-Fi, Ethernet and Bluetooth status, plus a Bluetooth on/off switch.</summary>
    public static class ConnectivityService
    {
        public static async Task<ConnectivityState> ReadAsync()
        {
            var s = new ConnectivityState();
            try { ReadAdapters(s); } catch (Exception ex) { Log.Error("Network adapters", ex); }
            try { ReadWifiDetails(s); } catch (Exception ex) { Log.Error("Wi-Fi details", ex); }
            try { await ReadBluetoothAsync(s); } catch (Exception ex) { Log.Error("Bluetooth", ex); }
            return s;
        }

        private static void ReadAdapters(ConnectivityState s)
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                string desc = (nic.Description + " " + nic.Name).ToLowerInvariant();
                bool virtualNic = desc.Contains("virtual") || desc.Contains("hyper-v") || desc.Contains("vmware") ||
                                  desc.Contains("vpn") || desc.Contains("tap-") || desc.Contains("wan miniport") ||
                                  desc.Contains("bluetooth") || desc.Contains("loopback") || desc.Contains("wsl");
                if (virtualNic) continue;
                bool up = nic.OperationalStatus == OperationalStatus.Up;

                if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                {
                    s.WifiAdapter = true;
                    if (up) { s.WifiConnected = true; s.WifiIp ??= Ipv4(nic); }
                }
                else if (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                         nic.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ||
                         nic.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT)
                {
                    s.LanAdapter = true;
                    if (up && !s.LanConnected)
                    {
                        s.LanConnected = true;
                        s.LanName = nic.Description;
                        s.LanSpeedBps = nic.Speed;
                        s.LanIp = Ipv4(nic);
                    }
                }
            }
        }

        private static string Ipv4(NetworkInterface nic)
        {
            try
            {
                return nic.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
            }
            catch { return null; }
        }

        private static void ReadWifiDetails(ConnectivityState s)
        {
            var internet = NetworkInformation.GetInternetConnectionProfile();
            s.Internet = internet?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;

            foreach (var profile in NetworkInformation.GetConnectionProfiles())
            {
                if (!profile.IsWlanConnectionProfile) continue;
                if (profile.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.None) continue;
                string ssid = null;
                // Reading the network name needs Location to be allowed for desktop apps on newer Windows 11 builds.
                try { ssid = profile.WlanConnectionProfileDetails?.GetConnectedSsid(); } catch { }
                s.WifiSsid = string.IsNullOrEmpty(ssid) ? profile.ProfileName : ssid;
                s.WifiBars = profile.GetSignalBars() ?? 0;
                s.WifiConnected = true;
                break;
            }
        }

        private static async Task ReadBluetoothAsync(ConnectivityState s)
        {
            var radios = await Radio.GetRadiosAsync();
            var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (bt == null) return;
            s.BluetoothAdapter = true;
            s.BluetoothOn = bt.State == RadioState.On;
            if (!s.BluetoothOn) return;

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var selector in new[]
            {
                BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
                BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected)
            })
            {
                try
                {
                    foreach (var d in await DeviceInformation.FindAllAsync(selector))
                        if (!string.IsNullOrWhiteSpace(d.Name)) names.Add(d.Name);
                }
                catch { }
            }
            s.BluetoothDevices = names.OrderBy(n => n).ToList();
        }

        /// <summary>Turns the Bluetooth radio on or off. Returns false if Windows refuses.</summary>
        public static async Task<bool> SetBluetoothAsync(bool on)
        {
            try
            {
                var access = await Radio.RequestAccessAsync();
                if (access != RadioAccessStatus.Allowed) return false;
                var radios = await Radio.GetRadiosAsync();
                var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
                if (bt == null) return false;
                var result = await bt.SetStateAsync(on ? RadioState.On : RadioState.Off);
                return result == RadioAccessStatus.Allowed;
            }
            catch (Exception ex) { Log.Error("Bluetooth toggle", ex); return false; }
        }

        public static void OpenSettings(string page)
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:" + page) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Open settings " + page, ex); }
        }

        public static string FormatSpeed(long bps)
        {
            if (bps <= 0) return "";
            if (bps >= 1_000_000_000) return $"{bps / 1_000_000_000.0:0.#} Gbps";
            return $"{bps / 1_000_000.0:0} Mbps";
        }
    }
}
