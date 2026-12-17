using System;
using System.ServiceProcess;
using System.Threading;

namespace SpectraDock.Services
{
    /// <summary>Hosts the temperature reader as a Windows service. See HelperInstall for why it is one.</summary>
    internal sealed class SensorService : ServiceBase
    {
        private volatile bool _stop;
        private Thread _worker;

        private SensorService()
        {
            ServiceName = HelperInstall.ServiceName;
            AutoLog = false;
        }

        public static int RunAsService()
        {
            // Its log sits beside it: readable by the user, writable only by administrators.
            Log.UseFolder(HelperInstall.Folder);
            try { ServiceBase.Run(new SensorService()); return 0; }
            catch (Exception ex) { Log.Error("Sensor service", ex); return 1; }
        }

        protected override void OnStart(string[] args)
        {
            _worker = new Thread(() =>
            {
                try { SensorHost.Run(() => _stop); }
                catch (Exception ex) { Log.Error("Sensor helper crashed", ex); }
                if (!_stop) Stop(); // no dock for a while
            }) { IsBackground = true, Name = "Sensors" };
            _worker.Start();
        }

        protected override void OnStop()
        {
            _stop = true;
            if (Thread.CurrentThread != _worker) _worker?.Join(5000);
        }
    }
}
