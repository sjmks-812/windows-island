using System;
using System.Collections.Generic;
using System.Windows.Threading;

namespace Island
{
    /// <summary>
    /// 微信新消息监听。两路信号，任何一路命中都会产出一条 <see cref="WeChatMessage"/>：
    /// 1. **任务栏闪烁**（shell hook 的 <c>HSHELL_FLASH</c>）——微信来消息时 FlashWindowEx 自己的窗口；
    /// 2. **通知弹窗出现**（微信进程下新出现的、屏幕上可见的小窗口）——闪烁被用户关掉时的兜底。
    /// 第三路"内容增强"由 <see cref="WeChatToastSource"/> 提供（Windows 通知中心里能读到内容时）。
    ///
    /// 三条硬规则（和无线提示一致）：
    /// - **首帧只建基线**：启动时已经存在的窗口/弹窗不算新消息；
    /// - **微信在前台不提示**：用户正在看，弹出来是打扰（只写日志）；
    /// - **2.5 秒合并**：闪烁与弹窗往往同一时刻各来一次，合并成一条；这段时间内到达的 toast 用来给上一条补内容。
    /// </summary>
    internal sealed class WeChatWatcher : IDisposable
    {
        private const double EmitGapSeconds = 2.5;
        private const double UpgradeWindowSeconds = 6;

        private static readonly HashSet<string> IgnoredClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Base_PowerMessageWindow",
            "Qt51514WxTrayIconMessageWindowClass",
            "DisplayICC_SystemMessageWindow",
            "Chrome_SystemMessageWindow",
            "Chrome_WidgetWin_0",
            "Chrome_WidgetWin_1",
            "IME",
            "MSCTFIME UI",
            "SoPY_Status",
            "SoPY_Hint",
            "SoPY_UI",
            "Sogou_TSF_UI",
            "tooltips_class32",
            "WeChatMainWndForPC"
        };

        private readonly WeChatStore _store;
        private readonly WeChatToastSource _toast = new WeChatToastSource();

        private DispatcherTimer _poll;
        private IntPtr _hwnd = IntPtr.Zero;
        private int _shellMsg;
        private bool _started;

        private DateTime _lastEmit = DateTime.MinValue;
        private DateTime _lastSignal = DateTime.MinValue;
        private Dictionary<IntPtr, string> _known = new Dictionary<IntPtr, string>();
        private List<uint> _pids = new List<uint>();
        private DateTime _pidsAt = DateTime.MinValue;
        private uint _mainPid;
        private DateTime _mainPidAt = DateTime.MinValue;

        public WeChatWatcher(WeChatStore store)
        {
            _store = store;
        }

        /// <summary>总开关（设置里的"微信消息提醒"）。关闭后不再产生事件（shell hook 也注销）。</summary>
        public bool Enabled { get; set; }

        /// <summary>是否读取 Windows 通知中心的内容（设置里的"显示消息内容"）。</summary>
        public bool ContentEnabled { get; set; }

        public bool Debug { get; set; }

        /// <summary>产出一条新消息（订阅方负责弹提示条/刷新页面）。</summary>
        public event Action<WeChatMessage> Arrived;

        public bool Running { get { return _started; } }

        public void Start(IntPtr hwnd)
        {
            if (_started) return;
            _hwnd = hwnd;
            _shellMsg = WeChatNative.ShellHookMessage();
            bool hooked = WeChatNative.RegisterShellHook(hwnd);
            Log.Write("微信监听：启动 shellHook=" + hooked + " msg=" + _shellMsg);

            // 基线：现在就已经存在的窗口不算"新消息"
            _known = SnapshotWindows();

            _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _poll.Tick += (s, e) => PollTick();
            _poll.Start();
            _started = true;
        }

        public void Stop()
        {
            if (!_started) return;
            _started = false;
            if (_poll != null) { _poll.Stop(); _poll = null; }
            WeChatNative.DeregisterShellHook(_hwnd);
            _hwnd = IntPtr.Zero;
            _known.Clear();
            Log.Write("微信监听：停止");
        }

        public void Dispose() { Stop(); }

        /// <summary>由 IslandWindow 的 WndProc 转进来（<paramref name="code"/> 只会是 SHELLHOOK 里的子码）。</summary>
        public void OnShellHook(int code, IntPtr lParam)
        {
            if (!Enabled || !_started) return;
            if (code != WeChatNative.HSHELL_FLASH) return;
            if (lParam == IntPtr.Zero) return;
            if (!WeChatNative.IsWeChatWindow(lParam)) return;

            if (Debug) Log.Write("微信：命中任务栏闪烁 class=" + WeChatNative.ClassOf(lParam) + " title=" + WeChatNative.TitleOf(lParam));
            Emit(new WeChatMessage
            {
                Id = "flash:" + lParam.ToInt64().ToString("X") + ":" + DateTime.Now.Ticks,
                At = DateTime.Now,
                Source = WeChatSignalSource.Flash
            }, "闪烁");
        }

        private void PollTick()
        {
            if (!_started) return;
            try
            {
                if (!Enabled)
                {
                    // 关掉时仍然维护基线，重新打开后不会把旧窗口当成新消息
                    _known = new Dictionary<IntPtr, string>();
                    return;
                }

                RefreshPidsIfStale();
                uint mainPid = RefreshMainPidIfStale();
                Dictionary<IntPtr, string> current = SnapshotWindows();

                // 新出现的窗口：只认"主进程的、屏幕上可见的小卡片"（微信通知弹窗）。
                // 必须限定主进程——wxpublic（公众号）/xplayer（视频）这些子进程也会开窗，
                // 用户点开一篇文章就可能被误判成"新消息"。
                foreach (var kv in current)
                {
                    if (_known.ContainsKey(kv.Key)) continue;
                    bool fromMain = mainPid != 0 && WeChatNative.PidOf(kv.Key) == mainPid;
                    bool popup = fromMain && LooksLikePopup(kv.Key, kv.Value);
                    if (Debug)
                    {
                        Native.RECT rc;
                        Native.TryGetWindowRect(kv.Key, out rc);
                        Log.Write("微信：新窗口 class=" + kv.Value + " title=" + WeChatNative.TitleOf(kv.Key)
                            + " rect=" + rc.Left + "," + rc.Top + " " + rc.Width + "x" + rc.Height
                            + " vis=" + Native.IsVisible(kv.Key) + " 判定=" + (popup ? "弹窗" : "忽略"));
                    }
                    if (!popup) continue;
                    Emit(new WeChatMessage
                    {
                        Id = "wnd:" + kv.Key.ToInt64().ToString("X") + ":" + DateTime.Now.Ticks,
                        At = DateTime.Now,
                        Source = WeChatSignalSource.Window
                    }, "弹窗");
                }

                _known = current;

                // 内容源只在"刚有新消息信号"时读：通知库有 1MB+，每 3 秒快照一次纯属白烧 IO；
                // 而且内容只可能给刚刚那条事件补，30 秒以外读了也用不上。
                if ((ContentEnabled || Debug) && _pids.Count > 0 && NearSignal()) PollToast();
            }
            catch (Exception ex) { Log.Error("WeChatWatcher.PollTick", ex); }
        }

        private void PollToast()
        {
            List<WeChatMessage> found = _toast.Poll();
            if (found == null || found.Count == 0) return;
            for (int i = found.Count - 1; i >= 0; i--)   // 老 → 新，保证最新的在前
            {
                WeChatMessage msg = found[i];
                if (Debug) Log.Write("微信：通知中心 toast 会话=" + msg.Chat + " 发送人=" + msg.Sender + " 正文=" + msg.Text);
                if (_store.TryUpgradeRecent(msg, UpgradeWindowSeconds)) continue;
                Emit(msg, "通知中心");
            }
        }

        /// <summary>
        /// 调试用：把一条假消息灌进真实判定链（去重/前台判断/合并都照常走），
        /// 由 <c>ISLAND_TEST_WECHAT</c> 驱动，用来在没人发消息时截图与验收。
        /// </summary>
        public void SimulateMessage(WeChatMessage message, string reason)
        {
            if (message == null) return;
            if (message.At == default(DateTime)) message.At = DateTime.Now;
            Emit(message, "自测/" + reason);
        }

        private void Emit(WeChatMessage message, string reason)
        {
            if (!Enabled) return;
            // 只要有过信号（哪怕是前台/合并被丢掉的那条）就打开"读通知库补内容"的窗口
            _lastSignal = DateTime.Now;
            if (WeChatNative.IsForegroundWeChat())
            {
                if (Debug) Log.Write("微信：当前在前台，跳过提示（" + reason + "）");
                return;
            }

            DateTime now = DateTime.Now;
            if ((now - _lastEmit).TotalSeconds < EmitGapSeconds)
            {
                if (message.HasContent) _store.TryUpgradeRecent(message, UpgradeWindowSeconds);
                if (Debug) Log.Write("微信：合并到上一条（" + reason + "，" + (now - _lastEmit).TotalSeconds.ToString("F1") + "s）");
                return;
            }

            _lastEmit = now;
            _store.Add(message);
            Log.Write("微信新消息（" + reason + "）：" + message.Title + " / " + message.Detail);
            Action<WeChatMessage> handler = Arrived;
            if (handler != null) { try { handler(message); } catch (Exception ex) { Log.Error("WeChatWatcher.Arrived", ex); } }
        }

        /// <summary>最近 30 秒内有过新消息信号（闪烁/弹窗）——只有这时才值得去读通知库。</summary>
        private bool NearSignal()
        {
            return (DateTime.Now - _lastSignal).TotalSeconds <= 30;
        }

        /// <summary>主窗口 pid（15 秒缓存）：弹窗判定只认它所属的进程。</summary>
        private uint RefreshMainPidIfStale()
        {
            if (_mainPid != 0 && (DateTime.Now - _mainPidAt).TotalSeconds < 15) return _mainPid;
            uint pid = 0;
            try { pid = WeChatNative.MainWindowPid(); } catch { }
            if (pid != _mainPid && Debug)
                Log.Write("微信：主窗口 pid " + _mainPid + " -> " + pid);
            _mainPid = pid;
            _mainPidAt = DateTime.Now;
            return _mainPid;
        }

        private void RefreshPidsIfStale()
        {
            if (_pids.Count > 0 && (DateTime.Now - _pidsAt).TotalSeconds < 15) return;

            List<uint> pids = WeChatNative.WeChatPids();
            bool changed = pids.Count != _pids.Count;
            if (!changed)
            {
                for (int i = 0; i < pids.Count; i++)
                {
                    if (!_pids.Contains(pids[i])) { changed = true; break; }
                }
            }
            if (changed)
            {
                // 微信刚启动/多开变化：把当前窗口全部记为基线，避免把"启动时就有的窗口"当成新消息
                _pids = pids;
                _known = SnapshotWindows();
                if (Debug) Log.Write("微信：进程集合变化，窗口基线重建 count=" + _known.Count);
            }
            _pids = pids;
            _pidsAt = DateTime.Now;
        }

        private Dictionary<IntPtr, string> SnapshotWindows()
        {
            var map = new Dictionary<IntPtr, string>();
            List<uint> pids = _pids;
            for (int i = 0; i < pids.Count; i++)
            {
                List<IntPtr> wins = WeChatNative.WindowsOf(pids[i]);
                for (int w = 0; w < wins.Count; w++)
                {
                    IntPtr h = wins[w];
                    string cls = WeChatNative.ClassOf(h);
                    if (IgnoredClasses.Contains(cls)) continue;
                    map[h] = cls;
                }
            }
            return map;
        }

        /// <summary>
        /// 通知弹窗的形状判断：**属于主进程**、可见、在屏幕内、无标题（或就叫"微信"）、尺寸像一张小卡片。
        /// 微信的桌面通知卡约 360×110；这里放宽到 220–620 × 60–300，既能容下不同版本，
        /// 又能挡掉公众号文章窗（通常是 800+ 宽）、图片/视频窗（有标题）。
        /// </summary>
        private static bool LooksLikePopup(IntPtr hwnd, string cls)
        {
            try
            {
                if (!Native.IsVisible(hwnd)) return false;
                Native.RECT rc;
                if (!Native.TryGetWindowRect(hwnd, out rc)) return false;
                if (rc.Left <= -10000 || rc.Top <= -10000) return false;      // 托盘里被移到屏幕外
                if (rc.Width < 220 || rc.Width > 620) return false;
                if (rc.Height < 60 || rc.Height > 300) return false;

                string title = WeChatNative.TitleOf(hwnd);
                if (title.Length > 0 && title != "微信") return false;         // 有别的标题 → 不是通知卡
                if (title == "微信" && cls.IndexOf("QWindowIcon", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // 主窗口也可能叫这个；主窗口远大于通知卡，尺寸已过滤，这里再加一道面积判断
                    if (rc.Width * rc.Height > 300000) return false;
                }
                return true;
            }
            catch { return false; }
        }
    }
}
