using System;
using System.ServiceProcess;
using System.Threading;

namespace CrownUps.Service
{
    internal static class Program
    {
        public const string ServiceName = "CrownUPS";

        private static int Main(string[] args)
        {
            var options = Options.Parse(args);

            if (options.Install) return ServiceSetup.Install();
            if (options.Uninstall) return ServiceSetup.Uninstall();

            if (options.Console || Environment.UserInteractive)
            {
                ServiceLog.EchoToConsole = true;
                Console.WriteLine("Crown UPS Monitor service - console mode. Press Ctrl+C to stop.");
                using (var host = new Host(options))
                {
                    host.Start();
                    var exit = new ManualResetEvent(false);
                    Console.CancelKeyPress += (s, e) => { e.Cancel = true; exit.Set(); };
                    exit.WaitOne();
                }
                return 0;
            }

            ServiceBase.Run(new UpsService(options));
            return 0;
        }
    }

    internal sealed class UpsService : ServiceBase
    {
        private readonly Options _options;
        private Host _host;

        public UpsService(Options options)
        {
            _options = options;
            ServiceName = Program.ServiceName;
            CanShutdown = true;
            CanStop = true;
        }

        protected override void OnStart(string[] args)
        {
            _host = new Host(_options);
            _host.Start();
        }

        protected override void OnStop() => _host?.Dispose();

        protected override void OnShutdown() => _host?.Dispose();
    }
}
