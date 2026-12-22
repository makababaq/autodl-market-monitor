using System;
using System.Net;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("AutoDL 算力监控")]
[assembly: AssemblyDescription("AutoDL 公开算力市场 GPU 与 CPU 库存监控")]
[assembly: AssemblyProduct("AutoDL 算力监控")]
[assembly: AssemblyVersion("1.3.0.0")]

namespace AutoDLMonitor
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MonitorForm(new MarketClient()));
        }
    }
}
