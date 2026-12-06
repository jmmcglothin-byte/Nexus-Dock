using System;
using System.IO;

namespace NexusDock.Services
{
    public static class Log
    {
        private static readonly object Gate = new object();

        public static string Folder
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NexusDock");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static void Info(string message) => Write("INFO", message);
        public static void Error(string message, Exception ex = null) => Write("ERROR", ex == null ? message : message + ": " + ex);

        private static void Write(string level, string message)
        {
            try
            {
                lock (Gate)
                {
                    string file = Path.Combine(Folder, "log.txt");
                    if (File.Exists(file) && new FileInfo(file).Length > 2_000_000)
                        File.Delete(file);
                    File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
                }
            }
            catch { /* logging must never crash the dock */ }
        }
    }
}
