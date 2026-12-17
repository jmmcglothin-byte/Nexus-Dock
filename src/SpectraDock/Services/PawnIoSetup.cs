using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace SpectraDock.Services
{
    /// <summary>
    /// Installs PawnIO, the free signed driver LibreHardwareMonitor reads CPU temperatures through, so the CPU gauge
    /// works on any PC. The installer comes from PawnIO's official GitHub releases, its digital signature is checked
    /// before it runs, and it installs silently.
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
            // Install the temperature helper too while we're elevated, so Windows only asks once.
            if (!HelperInstall.Current && HelperInstall.Packaged) HelperInstall.Install();

            int code = -1;
            try
            {
                string setup = DownloadSetup();
                if (setup != null)
                {
                    if (!Signature.Valid(setup, out string signer))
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
            // Not TEMP: other programs could swap the file there between the signature check and running it.
            string dir = Path.Combine(HelperInstall.Root, "Setup");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "PawnIO_setup.exe");
            var bytes = http.GetByteArrayAsync(url).GetAwaiter().GetResult();
            File.WriteAllBytes(file, bytes);
            Log.Info($"Downloaded {name} ({bytes.Length / 1024} KB)");
            return file;
        }

    }
}
