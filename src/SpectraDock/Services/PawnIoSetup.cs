using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace SpectraDock.Services
{
    /// <summary>
    /// Installs PawnIO, the free signed driver LibreHardwareMonitor reads CPU temperatures through, so the CPU gauge
    /// works on any PC. The installer comes from PawnIO's official GitHub releases, its digital signature is checked
    /// before it runs, and it installs silently. If GitHub can't be reached, winget is tried instead.
    /// </summary>
    public static class PawnIoSetup
    {
        public const int Ok = 0, RestartNeeded = 3010, Declined = 1223;

        /// <summary>In the dock: one admin prompt, then the elevated part (SpectraDock.exe --install-pawnio) does the rest.
        /// Returns Ok, RestartNeeded, Declined, or another failure code.</summary>
        public static Task<int> RequestInstallAsync() => Task.Run(() =>
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--install-pawnio")
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                if (!p.WaitForExit(5 * 60 * 1000)) return -2;
                return p.ExitCode;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return Declined; }
            catch (Exception ex) { Log.Error("Request PawnIO install", ex); return -1; }
        });

        /// <summary>Runs elevated (SpectraDock.exe --install-pawnio).</summary>
        public static int InstallElevated()
        {
            Log.Info("PawnIO install starting");
            if (SensorHost.PawnIoInstalled()) { Log.Info("PawnIO already installed"); return Ok; }
            // The helper that would otherwise ask for admin at every sign-in: set that up too while we're elevated.
            try { if (!StartupService.SensorTaskIsOurs()) StartupService.InstallSensorTask(); } catch { }

            int code = -1;
            try
            {
                string setup = DownloadSetup();
                if (setup != null)
                {
                    if (!SignatureValid(setup, out string signer))
                        Log.Error("PawnIO installer signature check failed; not running it", null);
                    else
                    {
                        Log.Info("PawnIO installer signed by " + signer);
                        using var p = Process.Start(new ProcessStartInfo(setup, "-install -silent") { UseShellExecute = false, CreateNoWindow = true });
                        p.WaitForExit(3 * 60 * 1000);
                        code = p.HasExited ? p.ExitCode : -2;
                        Log.Info("PawnIO installer finished with code " + code);
                    }
                    try { File.Delete(setup); } catch { }
                }
            }
            catch (Exception ex) { Log.Error("PawnIO download/install", ex); }

            if (code != Ok && code != RestartNeeded && !SensorHost.PawnIoInstalled())
            {
                // Plan B: winget (built into Windows 11).
                try
                {
                    using var p = Process.Start(new ProcessStartInfo("winget",
                        "install --id namazso.PawnIO --exact --silent --accept-source-agreements --accept-package-agreements")
                    { UseShellExecute = false, CreateNoWindow = true });
                    p.WaitForExit(4 * 60 * 1000);
                    code = p.HasExited ? p.ExitCode : -2;
                    Log.Info("winget PawnIO install finished with code " + code);
                }
                catch (Exception ex) { Log.Error("winget PawnIO install", ex); }
            }

            if (SensorHost.PawnIoInstalled() && code != RestartNeeded) return Ok;
            return code == RestartNeeded ? RestartNeeded : (code == Ok ? -3 : code);
        }

        private static string DownloadSetup()
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SpectraDock");
            var json = http.GetStringAsync("https://api.github.com/repos/namazso/PawnIO.Setup/releases/latest").GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            string url = null, name = null;
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                string n = a.GetProperty("name").GetString() ?? "";
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && n.Contains("setup", StringComparison.OrdinalIgnoreCase)
                    && !n.Contains("arm64", StringComparison.OrdinalIgnoreCase))
                {
                    url = a.GetProperty("browser_download_url").GetString(); name = n; break;
                }
            }
            if (url == null) { Log.Error("No PawnIO installer in the latest release", null); return null; }
            string dir = Path.Combine(Path.GetTempPath(), "SpectraDock");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "PawnIO_setup.exe");
            var bytes = http.GetByteArrayAsync(url).GetAwaiter().GetResult();
            File.WriteAllBytes(file, bytes);
            Log.Info($"Downloaded {name} ({bytes.Length / 1024} KB)");
            return file;
        }

        // ---------- Authenticode check (WinVerifyTrust) ----------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData, pSIPClientData;
            public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData, pwszURLReference;
            public uint dwProvFlags, dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WINTRUST_DATA data);

        private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        /// <summary>True when the file carries a valid signature from a certificate Windows trusts.</summary>
        private static bool SignatureValid(string file, out string signer)
        {
            signer = "unknown";
            var fi = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = file };
            IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            try
            {
                Marshal.StructureToPtr(fi, pFile, false);
                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = 2,          // no UI
                    fdwRevocationChecks = 0,
                    dwUnionChoice = 1,       // a file
                    pFile = pFile,
                    dwStateAction = 0,
                };
                int r = WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref data);
                try
                {
                    var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(file);
                    signer = cert.Subject;
                }
                catch { }
                Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
                if (r != 0) Log.Info($"WinVerifyTrust returned 0x{r:X8} for the PawnIO installer");
                return r == 0;
            }
            finally { Marshal.FreeHGlobal(pFile); }
        }
    }
}
