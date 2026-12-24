using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Island
{
    /// <summary>
    /// Win32 互操作：无激活置顶窗、工具窗口（不占 Alt+Tab / 任务栏）、
    /// 显示器/DPI 查询（多屏定位与全屏检测用）。
    /// 这里只放"纯 Win32 事实"，不做业务判断。
    /// </summary>
    internal static class Native
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_LAYERED = 0x00080000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        /// <summary>MONITORINFOEXW：多一个 szDevice（形如 <c>\\.\DISPLAY1</c>），用来按屏记住位置。</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;   // CCHDEVICENAME
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoEx(IntPtr hMonitor, ref MONITORINFOEX info);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder buffer, int maxCount);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder text, ref uint size);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hWnd);

        /// <summary>剪贴板内容变化时系统发给监听窗口的消息。</summary>
        public const int WM_CLIPBOARDUPDATE = 0x031D;

        /// <summary>挂上剪贴板监听（成功后系统在剪贴板变化时发 WM_CLIPBOARDUPDATE）。</summary>
        public static bool AddClipboardListener(IntPtr hwnd)
        {
            try { return hwnd != IntPtr.Zero && AddClipboardFormatListener(hwnd); }
            catch { return false; }
        }

        public static void RemoveClipboardListener(IntPtr hwnd)
        {
            try { if (hwnd != IntPtr.Zero) RemoveClipboardFormatListener(hwnd); }
            catch { }
        }

        public const uint MonitorDefaultToNull = 0;
        public const uint MonitorDefaultToPrimary = 1;
        public const uint MonitorDefaultToNearest = 2;

        /// <summary>光标物理坐标。用于判定"真的离开了窗口"——WPF 的 MouseLeave 在窗口重排时会误报。</summary>
        public static bool TryGetCursorPos(out POINT point)
        {
            return GetCursorPos(out point);
        }

        /// <summary>主屏物理宽度（本进程为 PerMonitorV2，返回的是物理像素）。</summary>
        public static int ScreenWidthPx()
        {
            return GetSystemMetrics(0);
        }

        public static int ScreenHeightPx()
        {
            return GetSystemMetrics(1);
        }

        // ================= 显示器 / DPI =================

        /// <summary>窗口所在（最近的）显示器。</summary>
        public static IntPtr MonitorOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return IntPtr.Zero;
            return MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        }

        /// <summary>主显示器（构造期还没窗口句柄时用）。</summary>
        public static IntPtr PrimaryMonitor()
        {
            return MonitorFromWindow(IntPtr.Zero, MonitorDefaultToPrimary);
        }

        /// <summary>光标所在显示器（"跟随光标屏"设置用）。</summary>
        public static IntPtr MonitorOfCursor()
        {
            POINT p;
            if (!GetCursorPos(out p)) return IntPtr.Zero;
            return MonitorFromPoint(p, MonitorDefaultToNearest);
        }

        /// <summary>
        /// 任意物理坐标点所在的显示器。"岛拖到哪块屏"必须按**胶囊中心**判定：
        /// 窗口比胶囊大一圈（含阴影留白），按窗口左上角判会在跨屏边界上错一块。
        /// </summary>
        public static IntPtr MonitorOfPoint(int x, int y)
        {
            var p = new POINT { X = x, Y = y };
            return MonitorFromPoint(p, MonitorDefaultToNearest);
        }

        /// <summary>显示器设备名（<c>\\.\DISPLAY1</c>）。取不到返回 null。</summary>
        public static string MonitorDeviceName(IntPtr hMonitor)
        {
            if (hMonitor == IntPtr.Zero) return null;
            try
            {
                var info = new MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(MONITORINFOEX)), szDevice = "" };
                if (!GetMonitorInfoEx(hMonitor, ref info)) return null;
                return string.IsNullOrEmpty(info.szDevice) ? null : info.szDevice;
            }
            catch { return null; }
        }

        /// <summary>
        /// 按设备名找回显示器（用保存下来的 <c>position.monitor</c>）。
        /// 该屏已拔掉/改了名字时返回 <see cref="IntPtr.Zero"/>，由调用方回落主屏。
        /// </summary>
        public static IntPtr MonitorOfDevice(string device)
        {
            if (string.IsNullOrWhiteSpace(device)) return IntPtr.Zero;
            IntPtr found = IntPtr.Zero;
            try
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data)
                {
                    string name = MonitorDeviceName(hMonitor);
                    if (name != null && string.Equals(name, device.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        found = hMonitor;
                        return false;   // 找到就停
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        /// <summary>显示器物理边界（rcMonitor）与工作区（rcWork，已扣任务栏）。</summary>
        public static bool TryGetMonitorBounds(IntPtr hMonitor, out RECT bounds)
        {
            bounds = default(RECT);
            if (hMonitor == IntPtr.Zero) return false;
            var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfo(hMonitor, ref info)) return false;
            bounds = info.rcMonitor;
            return true;
        }

        /// <summary>显示器 DPI 缩放（1.0 = 100%）。失败返回 0，由调用方兜底。</summary>
        public static double MonitorDpiScale(IntPtr hMonitor)
        {
            try
            {
                if (hMonitor == IntPtr.Zero) return 0;
                uint x, y;
                int hr = GetDpiForMonitor(hMonitor, 0 /* MDT_EFFECTIVE_DPI */, out x, out y);
                if (hr == 0 && x > 0) return x / 96.0;
            }
            catch
            {
                // shcore 在极老系统上可能不存在：静默走兜底
            }
            return 0;
        }

        /// <summary>系统 DPI 缩放（窗口还没建时用于粗略定位；失败返回 1.0）。</summary>
        public static double SystemDpiScale()
        {
            try
            {
                uint dpi = GetDpiForSystem();
                return dpi > 0 ? dpi / 96.0 : 1.0;
            }
            catch { return 1.0; }
        }

        public static bool TryGetWindowRect(IntPtr hwnd, out RECT rect)
        {
            rect = default(RECT);
            return hwnd != IntPtr.Zero && GetWindowRect(hwnd, out rect);
        }

        /// <summary>按物理像素移动并调整窗口（多屏/DPI 变更后定位用）。</summary>
        public static void MoveWindowPx(IntPtr hwnd, int x, int y, int width, int height)
        {
            if (hwnd == IntPtr.Zero) return;
            SetWindowPos(hwnd, HwndTopmost, x, y, width, height, SwpNoActivate);
        }

        public static string ClassNameOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(256);
                return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
            }
            catch { return ""; }
        }

        public static IntPtr ForegroundWindow()
        {
            return GetForegroundWindow();
        }

        public static bool IsVisible(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && IsWindowVisible(hwnd);
        }

        /// <summary>是否最大化。用于全屏几何判定：最大化窗口会铺满工作区，但不算全屏。</summary>
        public static bool IsMaximized(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && IsZoomed(hwnd);
        }

        /// <summary>
        /// 系统"用户通知状态"：QUNS_BUSY(2)/QUNS_RUNNING_D3D_FULL_SCREEN(3)/QUNS_PRESENTATION_MODE(4)
        /// 表示有全屏应用/演示在跑。返回 -1 表示查询失败。
        /// </summary>
        public static int QueryUserNotificationState()
        {
            try
            {
                int state;
                return SHQueryUserNotificationState(out state) == 0 ? state : -1;
            }
            catch { return -1; }
        }

        /// <summary>
        /// 窗口所属进程的 exe 完整路径（如 C:\...\msedge.exe）。取不到（进程提权/已退出）返回 null。
        /// 只用 QUERY_LIMITED_INFORMATION，不需要额外权限。
        /// </summary>
        public static string ProcessImagePathOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return null;
            try
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return null;
                IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (process == IntPtr.Zero) return null;
                try
                {
                    var sb = new StringBuilder(1024);
                    uint size = (uint)sb.Capacity;
                    return QueryFullProcessImageNameW(process, 0, sb, ref size) ? sb.ToString() : null;
                }
                finally { CloseHandle(process); }
            }
            catch { return null; }
        }

        private static readonly IntPtr HwndTopmost = new IntPtr(-1);
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;

        /// <summary>让窗口不抢焦点、不进 Alt+Tab、始终置顶。</summary>
        public static void MakeNonActivatingTopmost(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            ex |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            SetWindowLong(hwnd, GWL_EXSTYLE, ex);
            SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoActivate | SwpNoSize | SwpNoMove);
        }

        /// <summary>每次重排位置后重新抢一次 Topmost（别的置顶窗可能压过来）。</summary>
        public static void ReassertTopmost(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoActivate | SwpNoSize | SwpNoMove);
        }

        /// <summary>距最后一次键鼠输入过去的秒数（吉祥物打瞌睡/睡着用）。失败返回 0。</summary>
        public static double IdleSeconds()
        {
            try
            {
                var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
                if (!GetLastInputInfo(ref info)) return 0;
                uint idle = (uint)Environment.TickCount - info.dwTime;   // 无符号差值，跨 TickCount 回绕也成立
                return idle / 1000.0;
            }
            catch { return 0; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    }
}
