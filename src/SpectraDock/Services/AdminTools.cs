using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace SpectraDock.Services
{
    /// <summary>File Explorer, an elevated file browser, and an elevated terminal.</summary>
    public static class AdminTools
    {
        public static void OpenExplorer()
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Open Explorer", ex); }
        }

        /// <summary>Starts SpectraDock.exe --admin-browser elevated (one UAC prompt).</summary>
        public static bool OpenAdminFileBrowser()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--admin-browser") { UseShellExecute = true, Verb = "runas" });
                return true;
            }
            catch (Win32Exception) { return false; }
            catch (Exception ex) { Log.Error("Admin file browser", ex); return false; }
        }

        /// <summary>Opens a console program (Command Prompt, PowerShell) in your user folder, normally or as
        /// administrator. False if the admin prompt was declined or it couldn't start.</summary>
        public static bool OpenConsole(string exe, bool admin)
        {
            try
            {
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                };
                if (admin) psi.Verb = "runas";
                Process.Start(psi);
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; } // admin prompt declined
            catch (Exception ex) { Log.Error("Open " + exe, ex); return false; }
        }

        /// <summary>PowerShell 7 if it's installed, otherwise the Windows PowerShell that comes with Windows.</summary>
        public static string PowerShellExe()
        {
            foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            {
                try
                {
                    var root = System.IO.Path.Combine(dir, "PowerShell");
                    if (!System.IO.Directory.Exists(root)) continue;
                    foreach (var sub in System.IO.Directory.GetDirectories(root))
                    {
                        var exe = System.IO.Path.Combine(sub, "pwsh.exe");
                        if (System.IO.File.Exists(exe)) return exe;
                    }
                }
                catch { }
            }
            return System.IO.Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        }

        public static bool OpenAdminTerminal()
        {
            foreach (var exe in new[] { "wt.exe", "powershell.exe" })
            {
                try
                {
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
                    return true;
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; } // user declined UAC
                catch { /* Windows Terminal missing: fall back to PowerShell */ }
            }
            return false;
        }

        /// <summary>
        /// Elevated side: the Windows file dialog running as administrator. It browses protected folders, and its
        /// right-click menu copies, renames, deletes and opens files with admin rights. Choosing files opens them
        /// elevated. Loops until the user cancels.
        /// </summary>
        public static void RunAdminFileBrowser()
        {
            Application.EnableVisualStyles();
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyComputer);
            while (true)
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Administrator: File browser (right-click for copy, rename, delete, open)",
                    Filter = "All files|*.*",
                    Multiselect = true,
                    CheckFileExists = true,
                    DereferenceLinks = false,
                    RestoreDirectory = false,
                    InitialDirectory = folder
                };
                if (dlg.ShowDialog() != DialogResult.OK) return;
                foreach (var f in dlg.FileNames)
                {
                    try
                    {
                        folder = Path.GetDirectoryName(f) ?? folder;
                        Process.Start(new ProcessStartInfo(f) { UseShellExecute = true, WorkingDirectory = folder });
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show("Couldn't open " + Path.GetFileName(f) + ":\n" + ex.Message, "SpectraDock",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
        }
    }
}
