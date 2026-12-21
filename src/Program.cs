using System;
using System.Threading;
using System.Windows;

namespace MonitorOnScreen
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--selftest") return SelfTest.Run();
            if (args.Length == 1 && args[0] == "--uitest") return UiTest.Run();
            if (args.Length == 2 && args[0] == "--snapshot") return SelfTest.Snapshot(args[1]);

            bool first;
            using (var mutex = new Mutex(true, "MonitorOnScreen.SingleInstance", out first))
            {
                if (!first) return 0;
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                using (var widget = new Widget(Settings.Load()))
                {
                    widget.Start();
                    app.Run(widget.Window);
                }
                GC.KeepAlive(mutex);
                return 0;
            }
        }
    }
}
