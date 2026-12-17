using System;
using System.Threading;

namespace SpectraDock.Services
{
    /// <summary>
    /// "SpectraDock.exe --quit" asks a running dock to close the normal way, so the taskbar is
    /// put back and nothing is left holding the exe. The installer and uninstaller use it.
    /// </summary>
    public static class QuitSignal
    {
        private const string EventName = "Local\\NexusDock_Quit";
        private const string HelperMutex = "Local\\NexusDock_SensorHelper";   // versions before the service

        public static EventWaitHandle Open() => new EventWaitHandle(false, EventResetMode.ManualReset, EventName);

        /// <summary>The dock calls this: runs onQuit when --quit is used. The dock clears an old signal first.</summary>
        public static EventWaitHandle Listen(Action onQuit, bool reset)
        {
            var ev = Open();
            if (reset) ev.Reset();
            var t = new Thread(() =>
            {
                try { ev.WaitOne(); onQuit(); } catch { }
            }) { IsBackground = true, Name = "Quit signal" };
            t.Start();
            return ev;
        }

        /// <summary>--quit: signal, then wait (up to 15 s) until the dock and the helper are gone.</summary>
        public static int Run()
        {
            try
            {
                using var ev = Open();
                ev.Set();
                var until = DateTime.Now.AddSeconds(15);
                while (DateTime.Now < until && (Exists(SensorHost.DockMutexName) || Exists(HelperMutex) || Exists(TaskbarGuard.MutexName))) Thread.Sleep(200);
                Thread.Sleep(300);
                ev.Reset();
                return 0;
            }
            catch (Exception ex) { Log.Error("Quit signal", ex); return 1; }
        }

        private static bool Exists(string name)
        {
            try { using var m = Mutex.OpenExisting(name); return true; }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }   // the helper runs as admin
            catch { return false; }
        }
    }
}
