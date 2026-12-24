using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Island
{
    /// <summary>托盘菜单要显示的当前状态（由岛窗口提供，托盘自己不猜）。</summary>
    internal sealed class TrayState
    {
        public bool WindowVisible;
        public bool AutoStart;
        public string Tooltip;
    }

    /// <summary>
    /// 托盘图标：直接 P/Invoke Shell_NotifyIcon，不把 WinForms 拖进 WPF 进程。
    ///
    /// 结构：自己注册一个隐藏的 popup 窗口（不是主窗口，主窗口全屏/被隐藏时托盘仍要活着），
    /// 由它接收托盘回调消息；右键菜单用原生 TrackPopupMenu（托盘场景比 WPF ContextMenu 可靠，
    /// 不会因为进程不是前台而关不掉）。图标用 WPF 渲染成 HICON，不依赖外部 .ico 资源。
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        private const int WM_APP = 0x8000;
        private const int WM_TRAY = WM_APP + 1;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_NULL = 0x0000;

        private const uint NIF_MESSAGE = 0x01;
        private const uint NIF_ICON = 0x02;
        private const uint NIF_TIP = 0x04;

        private const uint NIM_ADD = 0x00;
        private const uint NIM_MODIFY = 0x01;
        private const uint NIM_DELETE = 0x02;

        private const uint MF_STRING = 0x00000000;
        private const uint MF_CHECKED = 0x00000008;
        private const uint MF_UNCHECKED = 0x00000000;
        private const uint MF_SEPARATOR = 0x00000800;

        private const uint TPM_RETURNCMD = 0x0100;
        private const uint TPM_RIGHTBUTTON = 0x0002;
        private const uint TPM_NONOTIFY = 0x0080;

        private const int SW_HIDE = 0;

        private readonly Func<TrayState> _stateProvider;
        private readonly Action<string> _command;
        private readonly Func<IntPtr> _mainHwnd;     // 仅诊断用：主窗口句柄
        private readonly WndProcDelegate _wndProc;   // 必须保存引用，否则委托被 GC 后回调崩溃
        private ushort _classAtom;
        private IntPtr _hwnd;
        private IntPtr _hIcon;
        private uint _taskbarCreatedMessage;
        private bool _added;
        private string _tooltip = "";

        /// <summary>图标是否真的加进了任务栏通知区（失败时为 false，便于日志判断）。</summary>
        public bool Added { get { return _added; } }

        public TrayIcon(Func<TrayState> stateProvider, Action<string> command, Func<IntPtr> mainHwnd = null)
        {
            _stateProvider = stateProvider;
            _command = command;
            _mainHwnd = mainHwnd;
            _wndProc = WndProc;

            IntPtr hInstance = GetModuleHandle(null);
            string className = "IslandTrayHost_" + Guid.NewGuid().ToString("N");
            _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

            _hIcon = CreateTrayHIcon(32);

            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf(typeof(WNDCLASSEX)),
                style = 0,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = hInstance,
                hIcon = _hIcon,
                hIconSm = _hIcon,
                lpszClassName = className
            };
            _classAtom = RegisterClassEx(ref wc);
            if (_classAtom == 0)
            {
                Log.Write("[ERR] 托盘：RegisterClassEx 失败 " + Marshal.GetLastWin32Error());
                return;
            }

            // 隐藏的 popup 窗口：不能用 message-only 窗口，TrackPopupMenu 需要 owner 能成为前台窗口。
            const uint WS_POPUP = 0x80000000;
            const uint WS_EX_TOOLWINDOW = 0x00000080;
            _hwnd = CreateWindowEx((uint)WS_EX_TOOLWINDOW, className, "IslandTray",
                WS_POPUP, -32000, -32000, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                Log.Write("[ERR] 托盘：CreateWindowEx 失败 " + Marshal.GetLastWin32Error());
                return;
            }
            ShowWindow(_hwnd, SW_HIDE);

            AddIcon();
        }

        // ================= 托盘图标本体 =================

        private void AddIcon()
        {
            try
            {
                _added = TryAdd(_hIcon);
                Log.Write("托盘图标已添加 ret=" + _added + ( _added ? "" : " err=" + Marshal.GetLastWin32Error() )
                    + " hwnd=0x" + _hwnd.ToInt64().ToString("X") + " icon=0x" + _hIcon.ToInt64().ToString("X"));

                if (!_added)
                {
                    // 自绘 HICON 万一不被 Shell 接受，退到程序自带图标（再退系统默认图标）
                    IntPtr fallback = FallbackIcon();
                    if (fallback != IntPtr.Zero)
                    {
                        Log.Write("托盘：自绘图标未被接受，尝试兜底图标");
                        _added = TryAdd(fallback);
                        Log.Write("托盘：兜底图标 ret=" + _added + " err=" + Marshal.GetLastWin32Error());
                        if (_added) { DestroyIcon(_hIcon); _hIcon = fallback; }
                        else DestroyIcon(fallback);
                    }
                }

                if (!_added)
                {
                    // 常见原因：进程完整性级别低于资源管理器（UIPI 拦截 Shell_NotifyIcon，错误 5）。
                    // 典型场景：从带 Low 完整性标签的目录启动，或资源管理器以更高完整性级别运行。
                    Log.Write("托盘：添加失败（若 err=5，多为完整性级别不一致：把 exe 放到普通目录，"
                        + "或在与资源管理器相同的完整性级别下运行）");

                    if (Environment.GetEnvironmentVariable("ISLAND_TRAY_DIAG") == "1" && _mainHwnd != null)
                    {
                        IntPtr main = _mainHwnd();
                        if (main != IntPtr.Zero)
                        {
                            Log.Write("托盘诊断 自窗口 isWindow=" + IsWindow(_hwnd) + " class=" + Native.ClassNameOf(_hwnd)
                                + " 主窗口 class=" + Native.ClassNameOf(main)
                                + " 主窗口尝试 ret=" + TryAdd(main) + " err=" + Marshal.GetLastWin32Error());
                        }
                    }

                    // 资源管理器还没就绪时补一次（登录早期/explorer 重启）
                    var retry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    retry.Tick += (s, e) =>
                    {
                        retry.Stop();
                        if (_added || _hwnd == IntPtr.Zero) return;
                        _added = TryAdd(_hIcon);
                        Log.Write("托盘图标重试添加 ret=" + _added + " err=" + Marshal.GetLastWin32Error());
                    };
                    retry.Start();
                }
                else
                {
                    LogIconRect();
                }
            }
            catch (Exception ex) { Log.Error("TrayIcon.AddIcon", ex); }
        }

        /// <summary>用指定 hwnd 加一次图标（NIM_ADD 的完整参数都在一处，避免各处复制）。</summary>
        private bool TryAdd(IntPtr hIcon)
        {
            var data = NewData();
            data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            data.uCallbackMessage = WM_TRAY;
            data.hIcon = hIcon;
            data.szTip = TrimTip(string.IsNullOrEmpty(_tooltip) ? "灵动岛" : _tooltip);
            return Shell_NotifyIcon(NIM_ADD, ref data);
        }

        /// <summary>查一下图标在通知区的矩形（调试用：确认 Shell 真的接受了，而不是仅返回 true）。</summary>
        private void LogIconRect()
        {
            try
            {
                var id = new NOTIFYICONIDENTIFIER
                {
                    cbSize = Marshal.SizeOf(typeof(NOTIFYICONIDENTIFIER)),
                    hWnd = _hwnd,
                    uID = 1
                };
                Native.RECT rect;
                int hr = Shell_NotifyIconGetRect(ref id, out rect);
                Log.Write("托盘图标位置 hr=0x" + hr.ToString("X") + " rect=" + rect.Left + "," + rect.Top + " " + rect.Width + "x" + rect.Height);
            }
            catch { }
        }

        /// <summary>兜底图标：优先取 exe 自带图标（16px），再退系统默认程序图标。</summary>
        private static IntPtr FallbackIcon()
        {
            try
            {
                string exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    IntPtr large, small;
                    if (ExtractIconEx(exe, 0, out large, out small, 1) > 0 && small != IntPtr.Zero)
                    {
                        if (large != IntPtr.Zero) DestroyIcon(large);
                        return small;
                    }
                }
            }
            catch { }
            try { return LoadIcon(IntPtr.Zero, new IntPtr(32512)); } catch { return IntPtr.Zero; }
        }

        private NOTIFYICONDATA NewData()
        {
            return new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATA)),
                hWnd = _hwnd,
                uID = 1
            };
        }

        /// <summary>更新悬停提示（只有变化才发 NIM_MODIFY，避免每秒一次无谓的 Shell 调用）。</summary>
        public void SetTooltip(string text)
        {
            string tip = TrimTip(string.IsNullOrEmpty(text) ? "灵动岛" : text);
            if (tip == _tooltip) return;
            _tooltip = tip;
            if (!_added) return;
            try
            {
                var data = NewData();
                data.uFlags = NIF_TIP;
                data.szTip = tip;
                Shell_NotifyIcon(NIM_MODIFY, ref data);
            }
            catch (Exception ex) { Log.Error("TrayIcon.SetTooltip", ex); }
        }

        private static string TrimTip(string text)
        {
            if (string.IsNullOrEmpty(text)) return "灵动岛";
            return text.Length > 120 ? text.Substring(0, 120) : text;
        }

        // ================= 消息 =================

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (_taskbarCreatedMessage != 0 && msg == (int)_taskbarCreatedMessage)
                {
                    // 资源管理器重启：图标没了，重新加
                    Log.Write("托盘：资源管理器重启，重新添加图标");
                    _added = false;
                    AddIcon();
                    return IntPtr.Zero;
                }

                if (msg == WM_TRAY)
                {
                    int ev = (int)lParam;
                    if (ev == WM_LBUTTONUP)
                    {
                        _command?.Invoke("toggle");
                        return IntPtr.Zero;
                    }
                    if (ev == WM_RBUTTONUP)
                    {
                        ShowMenu();
                        return IntPtr.Zero;
                    }
                }
            }
            catch (Exception ex) { Log.Error("TrayIcon.WndProc", ex); }

            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private void ShowMenu()
        {
            TrayState state = null;
            try { state = _stateProvider != null ? _stateProvider() : null; } catch { }
            if (state == null) state = new TrayState { WindowVisible = true };

            IntPtr menu = CreatePopupMenu();
            if (menu == IntPtr.Zero) return;
            try
            {
                AppendMenu(menu, MF_STRING, 1, state.WindowVisible ? "隐藏灵动岛" : "显示灵动岛");
                AppendMenu(menu, MF_STRING, 2, "设置…");
                AppendMenu(menu, MF_STRING | (state.AutoStart ? MF_CHECKED : MF_UNCHECKED), 3, "开机自启");
                AppendMenu(menu, MF_STRING, 4, "启动桥接");
                AppendMenu(menu, MF_STRING, 6, "回到顶部居中");
                AppendMenu(menu, MF_SEPARATOR, 0, null);
                AppendMenu(menu, MF_STRING, 5, "退出");

                Native.POINT p;
                Native.TryGetCursorPos(out p);
                SetForegroundWindow(_hwnd);   // 否则点菜单外面菜单不消失
                int cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY, p.X, p.Y, 0, _hwnd, IntPtr.Zero);
                PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);

                switch (cmd)
                {
                    case 1: _command?.Invoke("toggle"); break;
                    case 2: _command?.Invoke("settings"); break;
                    case 3: _command?.Invoke("autostart"); break;
                    case 4: _command?.Invoke("bridge"); break;
                    case 6: _command?.Invoke("recenter"); break;
                    case 5: _command?.Invoke("exit"); break;
                }
            }
            catch (Exception ex) { Log.Error("TrayIcon.ShowMenu", ex); }
            finally
            {
                DestroyMenu(menu);
            }
        }

        public void Dispose()
        {
            try
            {
                if (_added)
                {
                    var data = NewData();
                    Shell_NotifyIcon(NIM_DELETE, ref data);
                    _added = false;
                }
            }
            catch { }
            try { if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd); } catch { }
            try { if (_classAtom != 0) UnregisterClassAtom(new IntPtr(_classAtom), IntPtr.Zero); } catch { }
            try { if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon); } catch { }
        }

        // ================= 图标生成（WPF 渲染 → HICON，不依赖 .ico 资源） =================

        /// <summary>
        /// 画一枚与岛同色的胶囊作为托盘图标。透明底 + 亮绿到深绿的渐变，
        /// 16px 缩小时仍能看出"一颗胶囊"，和本体的视觉语言一致。
        /// </summary>
        private static IntPtr CreateTrayHIcon(int size)
        {
            try
            {
                var visual = new DrawingVisual();
                using (DrawingContext dc = visual.RenderOpen())
                {
                    var brush = new LinearGradientBrush(
                        Color.FromRgb(0x3D, 0xDC, 0x84),
                        Color.FromRgb(0x17, 0x9E, 0x5C),
                        new Point(0, 0), new Point(1, 1));
                    brush.Freeze();

                    double insetX = size * 0.06;
                    var rect = new Rect(insetX, size * 0.27, size - insetX * 2, size * 0.46);
                    double r = rect.Height / 2.0;
                    dc.DrawRoundedRectangle(brush, null, rect, r, r);

                    // 顶部一条淡高光，小尺寸下也能看出"有厚度"
                    var shine = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF));
                    shine.Freeze();
                    dc.DrawRoundedRectangle(shine, null,
                        new Rect(rect.Left + size * 0.05, rect.Top + size * 0.06,
                                 rect.Width - size * 0.10, Math.Max(1.0, size * 0.07)),
                        1, 1);
                }

                var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(visual);
                return ToHIcon(rtb, size);
            }
            catch (Exception ex)
            {
                Log.Error("TrayIcon.CreateIcon", ex);
                return IntPtr.Zero;
            }
        }

        private static IntPtr ToHIcon(RenderTargetBitmap rtb, int size)
        {
            int stride = size * 4;
            int bytes = stride * size;
            var pixels = new byte[bytes];
            rtb.CopyPixels(new Int32Rect(0, 0, size, size), pixels, stride, 0);

            var bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bmi.bmiHeader.biWidth = size;
            bmi.bmiHeader.biHeight = -size;    // 负数 = 自上而下，和 RenderTargetBitmap 的行序一致
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0;   // BI_RGB

            IntPtr bits;
            IntPtr hbmColor = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out bits, IntPtr.Zero, 0);
            if (hbmColor == IntPtr.Zero || bits == IntPtr.Zero) return IntPtr.Zero;
            Marshal.Copy(pixels, 0, bits, bytes);

            // 掩码位图给全 0（透明由 alpha 通道决定），避免未初始化内容变成黑块
            int maskStride = ((size + 31) / 32) * 4;
            IntPtr hbmMask = CreateBitmap(size, size, 1, 1, IntPtr.Zero);
            if (hbmMask != IntPtr.Zero)
                SetBitmapBits(hbmMask, (uint)(maskStride * size), new byte[maskStride * size]);

            var info = new ICONINFO
            {
                fIcon = true,
                hbmMask = hbmMask,
                hbmColor = hbmColor
            };
            IntPtr icon = CreateIconIndirect(ref info);
            try
            {
                DeleteObject(hbmColor);
                if (hbmMask != IntPtr.Zero) DeleteObject(hbmMask);
            }
            catch { }
            return icon;
        }

        // ================= 诊断 =================

        /// <summary>
        /// 独立探针：注册一个临时窗口类/窗口，用系统默认图标试加一次托盘图标再删掉。
        /// 任何阶段都能调用（不依赖 TrayIcon 实例），用来定位"Shell 不接受"的环境问题。
        /// </summary>
        public static string ProbeOnce(string tag)
        {
            try
            {
                IntPtr hInstance = GetModuleHandle(null);
                string className = "IslandTrayProbe_" + Guid.NewGuid().ToString("N");
                var proc = new WndProcDelegate((h, m, w, l) => DefWindowProc(h, m, w, l));
                var wc = new WNDCLASSEX
                {
                    cbSize = Marshal.SizeOf(typeof(WNDCLASSEX)),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc),
                    hInstance = hInstance,
                    lpszClassName = className
                };
                ushort atom = RegisterClassEx(ref wc);
                if (atom == 0) return tag + ": RegisterClassEx err=" + Marshal.GetLastWin32Error();

                const uint WS_POPUP = 0x80000000;
                IntPtr hwnd = CreateWindowEx(0, className, "IslandTrayProbe", WS_POPUP,
                    -32000, -32000, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
                if (hwnd == IntPtr.Zero) return tag + ": CreateWindowEx err=" + Marshal.GetLastWin32Error();

                IntPtr icon = LoadIcon(IntPtr.Zero, new IntPtr(32512));
                var data = new NOTIFYICONDATA
                {
                    cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATA)),
                    hWnd = hwnd,
                    uID = 99,
                    uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                    uCallbackMessage = WM_TRAY,
                    hIcon = icon,
                    szTip = "probe"
                };
                bool ok = Shell_NotifyIcon(NIM_ADD, ref data);
                int err = ok ? 0 : Marshal.GetLastWin32Error();
                if (ok)
                {
                    var del = new NOTIFYICONDATA { cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATA)), hWnd = hwnd, uID = 99 };
                    Shell_NotifyIcon(NIM_DELETE, ref del);
                }
                DestroyWindow(hwnd);
                UnregisterClassAtom(new IntPtr(atom), IntPtr.Zero);
                GC.KeepAlive(proc);
                return tag + ": add=" + ok + " err=" + err;
            }
            catch (Exception ex)
            {
                return tag + ": 异常 " + ex.GetType().Name + ": " + ex.Message;
            }
        }

        // ================= P/Invoke =================

        private delegate IntPtr WndProcDelegate(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public int cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszMenuName;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NOTIFYICONIDENTIFIER
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uID;
            public Guid guidItem;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ICONINFO
        {
            public bool fIcon;
            public int xHotspot;
            public int yHotspot;
            public IntPtr hbmMask;
            public IntPtr hbmColor;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string moduleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);

        /// <summary>按 atom 反注册窗口类（MAKEINTATOM：把 atom 当字符串指针传）。</summary>
        [DllImport("user32.dll", EntryPoint = "UnregisterClassW", SetLastError = true)]
        private static extern bool UnregisterClassAtom(IntPtr atom, IntPtr hInstance);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint exStyle, [MarshalAs(UnmanagedType.LPWStr)] string className,
            [MarshalAs(UnmanagedType.LPWStr)] string windowName, uint style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr hInstance, IntPtr param);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int cmd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterWindowMessage([MarshalAs(UnmanagedType.LPWStr)] string name);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

        [DllImport("shell32.dll")]
        private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out Native.RECT rect);

        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, IntPtr uIDNewItem, string lpNewItem);

        private static bool AppendMenu(IntPtr menu, uint flags, uint id, string text)
        {
            return AppendMenu(menu, flags, new IntPtr(id), text);
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, IntPtr bits);

        [DllImport("gdi32.dll")]
        private static extern int SetBitmapBits(IntPtr hBitmap, uint cbBytes, byte[] bits);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx([MarshalAs(UnmanagedType.LPWStr)] string file, int index,
            out IntPtr large, out IntPtr small, uint count);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr iconName);

        [DllImport("user32.dll")]
        private static extern IntPtr CreateIconIndirect(ref ICONINFO info);
    }
}
