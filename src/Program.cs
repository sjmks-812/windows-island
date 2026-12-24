using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace Island
{
    public static class Program
    {
        private const string MutexName = "Local\\WindowsIsland.SingleInstance";

        /// <summary>Per-Monitor V2：不做这一步，125% 缩放下整窗会被系统位图缩放，字发虚。</summary>
        private static readonly IntPtr DpiAwarenessPerMonitorV2 = new IntPtr(-4);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [STAThread]
        public static void Main()
        {
            try { SetProcessDpiAwarenessContext(DpiAwarenessPerMonitorV2); }
            catch (Exception ex) { Log.Error("SetDpiAwareness", ex); }

            bool createdNew;
            // 调试用：ISLAND_INSTANCE_SUFFIX=xxx 让测试实例与正在运行的正式实例共存（正式运行不要设）
            string suffix = Environment.GetEnvironmentVariable("ISLAND_INSTANCE_SUFFIX");
            using (var mutex = new Mutex(true, MutexName + (suffix ?? ""), out createdNew))
            {
                if (!createdNew)
                {
                    Log.Write("已有实例在运行，退出");
                    return;
                }

                Log.Write("启动");
                if (Environment.GetEnvironmentVariable("ISLAND_TRAY_DIAG") == "1") Log.Write("托盘探针(启动前) " + TrayIcon.ProbeOnce("Main"));
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                app.DispatcherUnhandledException += (s, e) =>
                {
                    Log.Error("Dispatcher", e.Exception);
                    e.Handled = true;
                };
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    Log.Error("AppDomain", e.ExceptionObject as Exception);
                };

                var window = new IslandWindow();
                app.Run(window);
                Log.Write("退出");
            }
        }
    }
}
