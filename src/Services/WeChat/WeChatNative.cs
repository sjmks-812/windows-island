using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Island
{
    /// <summary>
    /// 微信相关的纯 Win32 事实：找进程、枚举窗口、判断前台、激活主窗口、注册任务栏闪烁的 shell hook。
    /// **不注入微信、不读它的内存/数据库**，只用公开的窗口与进程 API。
    ///
    /// 在 Windows 微信 4.x（实测 4.2.0.53）上的行为：
    /// - 主窗口类是 <c>Qt51514QWindowIcon</c>，标题"微信"；最小化到托盘时被移到 (-21333,-21333)；
    /// - 托盘回调窗口类是 <c>Qt51514WxTrayIconMessageWindowClass</c>；
    /// - 来消息时微信会 <c>FlashWindowEx</c> 自己的窗口 → shell 发 <c>HSHELL_FLASH</c>（可用假窗口验证）。
    /// </summary>
    internal static class WeChatNative
    {
        public const int HSHELL_FLASH = 0x8006;

        private const int SW_SHOWNORMAL = 1;
        private const int SW_RESTORE = 9;
        private const int SW_SHOW = 5;

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);

        private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        /// <summary>SetForegroundWindow 被前台锁拒绝时的兜底（和"Alt+Tab 切过去"同一条路径）。</summary>
        [DllImport("user32.dll")]
        private static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int cmd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool RegisterShellHookWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool DeregisterShellHookWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string name);

        /// <summary>进程名（不带 .exe）：4.x 是 Weixin，3.x 是 WeChat。</summary>
        public static bool IsWeChatProcessName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return string.Equals(name, "Weixin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "WeChat", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>按 pid 取进程名（失败返回空串，不抛）。</summary>
        public static string ProcessNameOf(uint pid)
        {
            try { return Process.GetProcessById((int)pid).ProcessName ?? ""; }
            catch { return ""; }
        }

        public static bool IsWeChatWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return IsWeChatProcessName(ProcessNameOf(pid));
        }

        public static uint PidOf(IntPtr hwnd)
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return pid;
        }

        public static string TitleOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            var sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string ClassOf(IntPtr hwnd)
        {
            try { return Native.ClassNameOf(hwnd) ?? ""; }
            catch { return ""; }
        }

        /// <summary>枚举某个进程的全部顶层窗口。</summary>
        public static List<IntPtr> WindowsOf(uint pid)
        {
            var list = new List<IntPtr>(8);
            if (pid == 0) return list;
            try
            {
                EnumWindows((h, l) =>
                {
                    uint p;
                    GetWindowThreadProcessId(h, out p);
                    if (p == pid) list.Add(h);
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Error("WeChatNative.WindowsOf", ex); }
            return list;
        }

        /// <summary>枚举进程名匹配 Weixin/WeChat 的进程（只取 pid，不碰 MainWindowHandle）。</summary>
        public static List<uint> WeChatPids()
        {
            var list = new List<uint>(4);
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (IsWeChatProcessName(p.ProcessName)) list.Add((uint)p.Id);
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch (Exception ex) { Log.Error("WeChatNative.WeChatPids", ex); }
            return list;
        }

        /// <summary>微信是否在运行（消息页页脚据此显示"监听中 / 微信未运行"，退出微信时能一眼看出来）。</summary>
        public static bool IsRunning()
        {
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    bool hit = false;
                    try { hit = IsWeChatProcessName(p.ProcessName); } catch { }
                    try { p.Dispose(); } catch { }
                    if (hit) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>微信是否在前台（用户正看着，不该再弹提示）。</summary>
        public static bool IsForegroundWeChat()
        {
            try
            {
                IntPtr fg = Native.ForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                return IsWeChatWindow(fg);
            }
            catch { return false; }
        }

        /// <summary>
        /// 找微信主窗口：优先"可见 + 类名含 QWindowIcon + 标题含微信"，否则取面积最大的窗口。
        /// 找不到返回 <see cref="IntPtr.Zero"/>。
        /// </summary>
        public static IntPtr FindMainWindow()
        {
            List<uint> pids = WeChatPids();
            if (pids.Count == 0) return IntPtr.Zero;

            IntPtr best = IntPtr.Zero;
            long bestArea = -1;
            for (int i = 0; i < pids.Count; i++)
            {
                List<IntPtr> wins = WindowsOf(pids[i]);
                for (int w = 0; w < wins.Count; w++)
                {
                    IntPtr h = wins[w];
                    string cls = ClassOf(h);
                    string title = TitleOf(h);
                    Native.RECT rc;
                    bool hasRect = Native.TryGetWindowRect(h, out rc);
                    long area = hasRect ? (long)Math.Max(0, rc.Width) * Math.Max(0, rc.Height) : 0;

                    bool looksMain = cls.IndexOf("QWindowIcon", StringComparison.OrdinalIgnoreCase) >= 0
                        || title.IndexOf("微信", StringComparison.Ordinal) >= 0
                        || title.IndexOf("WeChat", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!looksMain) continue;
                    if (area > bestArea) { bestArea = area; best = h; }
                }
            }
            return best;
        }

        /// <summary>主窗口所在进程的 pid（找不到返回 0）。弹窗判定只认这个进程，避免把视频/公众号子进程的窗口当通知。</summary>
        public static uint MainWindowPid()
        {
            IntPtr main = FindMainWindow();
            return main == IntPtr.Zero ? 0u : PidOf(main);
        }

        /// <summary>
        /// 打开/前置微信。窗口缩在托盘（IsWindowVisible=false）时先 <c>SW_SHOWNORMAL</c> 把它叫出来，
        /// 再 <c>SetForegroundWindow</c>；前台锁拒绝时退到 <c>SwitchToThisWindow</c>（等价 Alt+Tab）。
        /// 实在找不到窗口才"再启动一次 Weixin.exe"（微信单实例，会把已有实例叫出来）。
        /// </summary>
        public static bool Activate()
        {
            try
            {
                IntPtr main = FindMainWindow();
                if (main != IntPtr.Zero)
                {
                    Native.RECT rc;
                    bool onScreen = Native.TryGetWindowRect(main, out rc) && rc.Left > -10000 && rc.Top > -10000;
                    bool visible = Native.IsVisible(main);

                    // 缩到托盘时窗口只是被隐藏（还不一定是 IsIconic），必须用 SW_SHOWNORMAL 才会显示出来
                    if (!visible) ShowWindow(main, SW_SHOWNORMAL);
                    if (IsIconic(main)) ShowWindow(main, SW_RESTORE);
                    else if (visible && !onScreen) ShowWindow(main, SW_SHOWNORMAL);

                    if (SetForegroundWindow(main)) { Log.Write("微信：已前置主窗口"); return true; }
                    try
                    {
                        SwitchToThisWindow(main, true);
                        if (Native.ForegroundWindow() == main) { Log.Write("微信：已用 SwitchToThisWindow 前置"); return true; }
                    }
                    catch { }
                    Log.Write("微信：窗口已显示但没能抢到前台（可再点一次）");
                    return true;
                }

                string exe = FindExecutable();
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                {
                    Log.Write("微信：没找到可执行文件，无法打开");
                    return false;
                }
                var psi = new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
                Process.Start(psi);
                Log.Write("微信：已尝试重新启动以唤起窗口 " + exe);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("WeChatNative.Activate", ex);
                return false;
            }
        }

        /// <summary>从运行中的进程路径 / 注册表 InstallPath / 常见安装目录里找 Weixin.exe。</summary>
        public static string FindExecutable()
        {
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (!IsWeChatProcessName(p.ProcessName)) continue;
                        string path = null;
                        try { path = p.MainModule != null ? p.MainModule.FileName : null; } catch { }
                        if (string.IsNullOrEmpty(path)) continue;
                        // 主进程在 <安装目录>\<版本>\Weixin.exe，启动器在 <安装目录>\Weixin.exe
                        string dir = Path.GetDirectoryName(path);
                        if (dir != null)
                        {
                            string root = Path.GetDirectoryName(dir);
                            string launcher = root == null ? null : Path.Combine(root, "Weixin.exe");
                            if (launcher != null && File.Exists(launcher)) return launcher;
                        }
                        if (File.Exists(path)) return path;
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }

                string installed = ReadInstallPathFromRegistry();
                if (!string.IsNullOrEmpty(installed))
                {
                    string launcher = Path.Combine(installed, "Weixin.exe");
                    if (File.Exists(launcher)) return launcher;
                }
            }
            catch (Exception ex) { Log.Error("WeChatNative.FindExecutable", ex); }
            return null;
        }

        private static string ReadInstallPathFromRegistry()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Tencent\Weixin"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("InstallPath");
                        if (v is string s && s.Length > 0) return s;
                    }
                }
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Tencent\WeChat"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("InstallPath");
                        if (v is string s && s.Length > 0) return s;
                    }
                }
            }
            catch { }
            return null;
        }

        // ---------------- shell hook（任务栏闪烁） ----------------

        /// <summary>"SHELLHOOK" 注册消息；0 表示注册失败。</summary>
        public static int ShellHookMessage()
        {
            try { return (int)RegisterWindowMessage("SHELLHOOK"); }
            catch { return 0; }
        }

        public static bool RegisterShellHook(IntPtr hwnd)
        {
            try { return hwnd != IntPtr.Zero && RegisterShellHookWindow(hwnd); }
            catch (Exception ex) { Log.Error("WeChatNative.RegisterShellHook", ex); return false; }
        }

        public static void DeregisterShellHook(IntPtr hwnd)
        {
            try { if (hwnd != IntPtr.Zero) DeregisterShellHookWindow(hwnd); }
            catch { }
        }
    }
}
