using System;
using System.Collections.Generic;
using System.Windows.Threading;

namespace Island
{
    /// <summary>
    /// 全屏应用检测（1 秒低频轮询，不挂任何全局钩子）。两条独立规则，互不影响：
    ///
    /// A. 通用规则（设置"全屏时自动隐藏"，HideOnFullscreen）：任何应用全屏都隐藏。
    /// B. 名单规则（设置"全屏隐藏应用"，FullscreenApps）：仅当前台是名单内的应用、且它全屏时隐藏。
    ///
    /// 全屏判定（A、B 共用）：
    /// 1. 系统通知状态：QUNS_RUNNING_D3D_FULL_SCREEN / QUNS_PRESENTATION_MODE 直接可信；
    /// 2. 几何兜底：前台窗口矩形覆盖整个显示器，且"不是最大化"（最大化铺满工作区，任务栏自动隐藏时
    ///    会覆盖整屏，所以必须排除 IsZoomed），并排除桌面/任务栏等 shell 窗口。
    ///    QUNS_BUSY 单独不可信（正常桌面也可能返回 2）。
    ///
    /// 状态变化才回调，避免每秒触发一次显隐。
    /// </summary>
    internal sealed class FullscreenWatcher : IDisposable
    {
        private const int QUNS_NOT_PRESENT = 1;
        private const int QUNS_BUSY = 2;
        private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
        private const int QUNS_PRESENTATION_MODE = 4;

        private readonly DispatcherTimer _timer;
        private readonly Func<IntPtr> _ownHwnd;
        private bool _hasState;
        private bool _fullscreen;
        private int _lastState = -1;
        private string _lastReason = "";

        /// <summary>状态翻转时回调（true = 进入全屏）。</summary>
        public event Action<bool> Changed;

        public FullscreenWatcher(Func<IntPtr> ownHwnd, int intervalMs = 1000)
        {
            _ownHwnd = ownHwnd;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(intervalMs) };
            _timer.Tick += (s, e) => Tick();
        }

        public bool IsFullscreen { get { return _fullscreen; } }

        public void Start()
        {
            if (!_timer.IsEnabled)
            {
                Tick();   // 先立刻判一次，避免启动后 1 秒内误显示
                _timer.Start();
            }
        }

        public void Stop()
        {
            if (_timer.IsEnabled) _timer.Stop();
        }

        private void Tick()
        {
            try
            {
                bool now = Detect();
                if (!_hasState || now != _fullscreen)
                {
                    _hasState = true;
                    _fullscreen = now;
                    Log.Write("全屏状态 -> " + (now ? "全屏" : "非全屏") + " · " + _lastReason);
                    var handler = Changed;
                    if (handler != null) handler(now);
                }
            }
            catch (Exception ex)
            {
                Log.Error("FullscreenWatcher", ex);
            }
        }

        /// <summary>前台进程 exe 路径是否在名单里（忽略大小写）。</summary>
        public static bool IsListed(List<FullscreenApp> list, string exePath)
        {
            if (list == null || string.IsNullOrEmpty(exePath)) return false;
            foreach (var a in list)
            {
                if (a != null && string.Equals(a.Path, exePath, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private bool Detect()
        {
            int state = Native.QueryUserNotificationState();
            _lastState = state;
            if (state == QUNS_NOT_PRESENT) { _lastReason = "通知状态=1（锁屏/无会话）"; return false; }

            var cfg = Theme.Config;
            bool generic = cfg.HideOnFullscreen;
            bool hasList = cfg.FullscreenApps != null && cfg.FullscreenApps.Count > 0;
            if (!generic && !hasList) { _lastReason = "未启用全屏隐藏"; return false; }

            bool presentation = state == QUNS_RUNNING_D3D_FULL_SCREEN || state == QUNS_PRESENTATION_MODE;
            if (generic && presentation) { _lastReason = "通知状态=" + state; return true; }

            IntPtr fg = Native.ForegroundWindow();
            if (fg == IntPtr.Zero) { _lastReason = "无前台窗口"; return false; }
            if (_ownHwnd != null && fg == _ownHwnd()) { _lastReason = "前台是自己"; return false; }
            if (!Native.IsVisible(fg)) { _lastReason = "前台不可见"; return false; }

            // 名单规则：前台是名单应用时，全屏独占（D3D/演示）也算全屏
            string exe = hasList ? Native.ProcessImagePathOf(fg) : null;
            bool listed = IsListed(cfg.FullscreenApps, exe);
            string appName = listed ? System.IO.Path.GetFileName(exe) : "";
            if (listed && presentation) { _lastReason = "名单应用 " + appName + " · 通知状态=" + state; return true; }

            if (!generic && !listed) { _lastReason = "前台非名单应用（" + Native.ClassNameOf(fg) + "）"; return false; }

            // 名单应用最大化也隐藏（产品约定）；通用规则仍排除最大化
            if (listed && Native.IsMaximized(fg)) { _lastReason = "名单应用 " + appName + " 最大化"; return true; }
            if (Native.IsMaximized(fg)) { _lastReason = "前台是最大化"; return false; }

            string cls = Native.ClassNameOf(fg);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd"
                || cls == "Shell_SecondaryTrayWnd" || cls == "Windows.UI.Core.CoreWindow")
            {
                _lastReason = "前台是 shell(" + cls + ")";
                return false;
            }

            Native.RECT win;
            if (!Native.TryGetWindowRect(fg, out win)) { _lastReason = "取窗口矩形失败"; return false; }
            if (win.Width < 64 || win.Height < 64) { _lastReason = "前台窗口太小"; return false; }

            IntPtr monitor = Native.MonitorOf(fg);
            Native.RECT bounds;
            if (!Native.TryGetMonitorBounds(monitor, out bounds)) { _lastReason = "取显示器失败"; return false; }

            bool covers = win.Left <= bounds.Left && win.Top <= bounds.Top
                && win.Right >= bounds.Right && win.Bottom >= bounds.Bottom;
            string exeName = System.IO.Path.GetFileName(exe ?? Native.ProcessImagePathOf(fg) ?? "?");
            _lastReason = (listed ? "名单应用 " + appName : "通用") + " 几何 exe=" + exeName + " fore=" + cls + " "
                + win.Left + "," + win.Top + " " + win.Width + "x" + win.Height
                + " monitor=" + bounds.Left + "," + bounds.Top + " " + bounds.Width + "x" + bounds.Height
                + " covers=" + covers;
            return covers;
        }

        public void Dispose()
        {
            try { Stop(); } catch { }
        }
    }
}
