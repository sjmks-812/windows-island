using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Island
{
    /// <summary>
    /// 灵动岛窗口外壳：贴顶胶囊的定位/悬停/菜单，内部面板由 PanelHost 提供（多页）。
    /// 这里只做"外壳 + 状态灯"，具体内容都在 Pages/ 下。
    /// </summary>
    public sealed class IslandWindow : Window
    {
        private const string BridgeScriptName = "bridge.mjs";
        private const int PollIntervalMs = 1000;

        // 结构
        private readonly Image _shadow;
        private readonly Border _pill;
        private readonly Border _sheen;
        private readonly Grid _collapsedLayer;
        private readonly Grid _collapsedStack;   // 收起态：任务状态文字
        private readonly PerfCapsuleView _perfCapsule; // 收起态：无任务时的 CPU/GPU/内存胶囊
        private readonly Grid _panelWrapper;
        private readonly Ellipse _dot;
        private readonly Ellipse _dotHalo;
        private readonly TextBlock _collapsedText;
        private readonly TextBlock _collapsedExtra;
        // 收起态提示条（无线设备连接/低电、微信新消息）：临时顶掉收起层内容，几秒后还原
        private readonly Grid _noticeHost;
        private readonly Ellipse _noticeDot;
        private readonly Path _noticeWeChatIcon;
        private readonly TextBlock _noticeTitle;
        private readonly TextBlock _noticeDetail;
        private DispatcherTimer _noticeTimer;
        private readonly Queue<IslandNotice> _noticeQueue = new Queue<IslandNotice>();
        private IslandNotice _currentNotice;
        private bool _noticeShown;
        private WirelessNotifier _wirelessNotifier;
        // 微信消息：数据归窗口持有（只在内存），监听器把事件推成提示条 + 「消息」页记录
        private readonly WeChatStore _wechat;
        private readonly WeChatWatcher _wechatWatcher;
        private int _wechatShellMsg;
        // 吉祥物：两只眼睛（参考 Daozai pet.rs），收起/展开都常驻在胶囊右上角
        private readonly PetView _petView;
        private readonly PetController _pet;
        private readonly Grid _petHost;
        private double _petW;
        private double _petH;
        private double _petTopMargin;
        private double _petSpace;
        // 启动动画：胶囊从屏幕中间向外弹开 + 盯盯睁眼打招呼（只在程序启动/重启时播一次）
        private const double StartupSeedWidth = 14.0;    // 起点：中间一颗小点（宽）
        private const double StartupSeedHeight = 8.0;    // 起点（高），圆角 = 高/2
        private const int StartupExpandMs = 420;         // 弹开时长（经 Theme.Anim 缩放）
        private const int StartupContentDelayMs = 150;   // 文字层淡入延迟
        private const int StartupPetDelayMs = 300;       // 盯盯入场（睁眼）时间点
        private bool _startupPlaying;                    // 启动动画进行中（胶囊还没长成常规尺寸）
        private bool _startupPetPending;                 // 盯盯等胶囊张开后再显示
        private DispatcherTimer _startupPetTimer;
        // 任务完成动画（收起态短暂覆盖）
        private readonly Grid _completionCheckHost;      // 右侧对勾容器（平时隐藏，完成时替换"第 N 步"）
        private readonly Ellipse _completionCheckHalo;   // 对勾光晕
        private readonly ScaleTransform _completionCheckScale = new ScaleTransform(0.3, 0.3);
        private readonly DispatcherTimer _flashTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        private bool _flashing;
        private DateTime _flashStart = DateTime.UtcNow;
        private DateTime _flashEnd = DateTime.UtcNow;
        private bool _flashInit;
        private readonly System.Collections.Generic.HashSet<string> _activeKeys = new System.Collections.Generic.HashSet<string>();
        private readonly System.Collections.Generic.Dictionary<string, string> _activeTitles = new System.Collections.Generic.Dictionary<string, string>();
        private readonly Border _activityBar;
        private readonly TranslateTransform _activityShift = new TranslateTransform(0, 0);
        private readonly ScaleTransform _panelScale = new ScaleTransform(1, 1);
        private readonly TranslateTransform _panelShift = new TranslateTransform(0, 0);

        // 行为
        private readonly IslandAnimator _animator;
        private readonly PanelHost _panelHost;
        private readonly IslandContext _ctx;
        private readonly SettingsStore _settings;
        private readonly DispatcherTimer _hoverWatch;
        private readonly DispatcherTimer _fx;
        private readonly StopwatchClock _fxClock = new StopwatchClock();
        private readonly BridgeClient _bridge;
        private readonly PerfHub _perfHub;
        // 无线设备（蓝牙设备 + 电量）：只有无线页可见时才轮询
        private readonly WirelessHub _wirelessHub;
        // 置物架（文件中转）+ 剪贴板历史：数据归窗口持有，页面只读
        private readonly ShelfStore _shelf;
        private readonly ClipboardStore _clipboard;
        // 进度页"点一行 → 跳 DSH 会话"（URL 只在这个服务里拼装；连点保护也在它内部）
        private readonly DshLauncher _dsh = new DshLauncher();
        private ClipboardWatcher _clipWatcher;

        private bool _expanded;
        private bool _pinned;
        private bool _minimal;                 // 收起形态：没有任务进度时显示性能胶囊
        private int _outsideTicks;
        private double _dpiScale = 1.0;
        private double _panelTargetHeight;
        private bool _focusRunning;
        private bool _pulseOn;
        private bool _shimmerOn;
        /// <summary>流光的"诉求状态"（是否正在运行）：ActualGlow 关掉时也记着，重新打开后立刻恢复。</summary>
        private bool _activityWant;
        private Brush _shimmerSource;
        private string _lastLogKey;
        private StatusSnapshot _lastSnapshot;
        private bool _autoStartTried;
        private int _offlineCount;

        // 壳行为（全屏隐藏 / 托盘 / 多屏）
        private FullscreenWatcher _fullscreen;
        private HwndSource _hwndSource;
        private TrayIcon _tray;
        private string _trayTooltip = "灵动岛";
        private bool _userHidden;              // 托盘里手动藏起来
        private bool _fullscreenHidden;        // 被全屏应用临时藏起来
        private bool _forceShowInFullscreen;   // 用户在全屏期间明确要求显示
        private bool _thin;                    // 全屏隐藏状态（窗口保持可见，胶囊压成细线）
        private bool _thinShown;               // 当前视觉是否为细线（_thin 且未被事件弹出）
        private bool _peek;                    // 细线被后台事件临时弹出成胶囊
        private bool _peekCompletion;          // 本次弹出只为任务完成动画（不显示性能胶囊，到点即缩回）
        private bool _peekByNotice;            // 本次弹出是为显示提示条（微信/无线）：提示一条接一条地撑住，提示结束立刻缩回细线
        private DispatcherTimer _peekTimer;    // 弹出停留计时：过了 PeekSeconds 仍在全屏界面就缩回
        private System.Collections.Generic.HashSet<string> _pendingKeys = new System.Collections.Generic.HashSet<string>();
        /// <summary>
        /// 细线尺寸（DIP）：宽高一起向顶部中心收缩，悬停或拖入文件仍可展开。
        /// 96×6 太长太细（像一条杂线），改成 64×10 的小胶囊：短一截、厚一档，1.5× DPI 下约 96×15 物理像素。
        /// </summary>
        private const double ThinHeight = 10.0;
        private const double ThinWidth = 64.0;
        private double _debugTopOffsetDip;     // ISLAND_TOP：调试把岛往下挪
        private int _monitorTicks;             // "跟随光标屏"降频计数（约 1 秒检查一次）

        // ---------- 拖动改位置（收起胶囊 / 展开面板 tab 行空白处） ----------
        // 三条禁令（踩过才知道）：
        //   ① 不许 Window.DragMove()：它会激活窗口（破坏 WS_EX_NOACTIVATE 无焦点语义）并进系统模态移动循环；
        //   ② 不许赋值 Window.Left/Top：分层窗口下会露旧表面（方角黑块）；
        //   ③ 拖动期间不许调 RepositionToTargetScreen：跨 DPI 屏会一路 WM_DPICHANGED，落位后统一重算。
        private bool _dragArmed;               // 已在把手上按下、还没超过拖动阈值（用于区分"点一下"）
        private bool _dragging;                // 正在拖动窗口
        private Native.POINT _dragDownCursor;  // 按下那一刻的光标物理坐标（**只**用于判"超过阈值了没"）
        private Native.POINT _dragStartCursor; // 拖动真正开始时的光标（锚点：松手落位按它算位移）
        private Native.RECT _dragStartRect;    // 拖动真正开始时的窗口矩形（物理像素，含阴影留白）
        private Cursor _dragPrevCursor;        // 拖动前胶囊的光标（松手还原）
        private int _dragLastLeft = int.MinValue;   // 上一次 MoveWindowPx 的位置（相同就不重复调）
        private int _dragLastTop = int.MinValue;
        /// <summary>ISLAND_POS 调试定位：只改内存里的位置、不落盘（否则会把调试值写进用户的 settings.json）。</summary>
        private bool _posDebug;
        /// <summary>ISLAND_DEBUG_DRAG=1：把按下/移动的判定过程打进日志（查"为什么拖不动"用）。</summary>
        private bool _debugDrag;
        private int _dragDebugMoves;

        /// <summary>水平磁吸：胶囊中心离屏幕中心 ≤10 DIP 就吸回居中（拖动中生效，视觉跟手）。</summary>
        private const double SnapCenterDip = 10.0;
        /// <summary>贴顶磁吸：offset_y 离 0（默认贴顶位置）≤6 DIP 就吸到 0。</summary>
        private const double SnapTopDip = 6.0;

        /// <summary>窗口顶边相对显示器顶边的默认位置（DIP，未含用户偏移）：负值=窗口上沿在屏幕外，因为上面是阴影留白。</summary>
        private double TopEdgeDip { get { return Theme.TopGap - Theme.ShadowPad + _debugTopOffsetDip; } }

        // 滚轮切 tab（参考 Daozai app.rs 的 wheel_delta / wheel_page_at / page_scroll_area）
        private const int WheelPageStep = 120;         // 一次滚轮格 = WPF 的 Delta 120；高精度滚轮要累积到这么多才翻一页
        private const double WheelIdleResetMs = 180;   // 停顿超过这么久：丢掉没攒满的余量
        private const double WheelTurnGapMs = 80;      // 两次翻页的最小间隔（连滚不会一下翻过好几页）
        private int _wheelAccum;                       // 当前累积的滚轮量（带符号）
        private int _wheelDir;                         // 累积方向（反向就重新开始）
        private DateTime _wheelAt;                     // 上一次滚轮事件时间
        private DateTime _wheelTurnAt;                 // 上一次滚轮翻页时间
        private bool _wheelBandActive;                 // "滚轮翻页后光标还在旧面板范围里"的悬停余温是否有效
        private Native.RECT _wheelBand;                // 余温矩形（物理像素）：翻页前那一刻的面板范围

        private SettingsWindow _settingsWindow;
        private DispatcherTimer _prewarmTimer;   // 空闲预热：建未访问过的页面 + 生成阴影位图

        public IslandWindow()
        {
            // 必须先读设置：下面的窗口/胶囊尺寸全部来自 Theme.Config
            _settings = SettingsStore.Load();
            Theme.Config = _settings.Island;
            Theme.Config.Normalize();
            Theme.RebuildPalette();   // 按 settings.json 里的颜色重建画笔，再建控件
            Log.Write("配置: 收起 " + Theme.CollapsedWidth.ToString("F0") + "x" + Theme.CollapsedHeight.ToString("F0")
                + " 展开 " + Theme.ExpandedWidth.ToString("F0") + " 行数 " + Theme.MaxRows
                + " 字号 " + Theme.Config.FontScale.ToString("F2") + " 吉祥物 " + Theme.Config.Mascot);
            // 调试：ISLAND_NO_PET=1 启动即关掉吉祥物（量 CPU 基线用）
            if (Environment.GetEnvironmentVariable("ISLAND_NO_PET") == "1") Theme.Config.Mascot = false;
            _debugDrag = Environment.GetEnvironmentVariable("ISLAND_DEBUG_DRAG") == "1";
            _dpiScale = Native.SystemDpiScale();

            Title = "灵动岛";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
            Width = Theme.WindowWidth;
            Height = Theme.WindowHeight;
            Left = CenteredLeft(Width);
            Top = Theme.TopGap - Theme.ShadowPad;

            var root = new Grid { Background = Brushes.Transparent };

            _shadow = new Image
            {
                Stretch = Stretch.Fill,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top
            };
            root.Children.Add(_shadow);

            _pill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, Theme.ShadowPad, 0, 0),
                Background = Theme.FillBrush,
                BorderBrush = Theme.StrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.CornerCollapsed),
                ClipToBounds = true,
                Width = Theme.CollapsedWidth,
                Height = Theme.CollapsedHeight,
                // 面板不透明度只作用在胶囊内容上：不要设 Window.Opacity（会把预渲染阴影一起淡掉、边缘发灰）
                Opacity = Theme.PanelOpacity
            };
            root.Children.Add(_pill);

            _animator = new IslandAnimator(_pill, _shadow, () => _dpiScale);

            _perfHub = new PerfHub();
            _perfHub.Updated += OnPerfSample;
            _wirelessHub = new WirelessHub();
            _wirelessNotifier = new WirelessNotifier();
            _wirelessHub.Updated += OnWirelessSnapshot;
            StartWirelessNoticeDebug();
            StartWeChatDebug();
            _shelf = new ShelfStore(_settings);
            _clipboard = new ClipboardStore(_settings);

            // 微信消息：历史只在内存（不落盘），监听器负责"闪烁/弹窗/通知中心"三路信号
            _wechat = new WeChatStore();
            _wechatWatcher = new WeChatWatcher(_wechat);
            _wechatWatcher.Enabled = Theme.Config.WeChatNotify;
            _wechatWatcher.ContentEnabled = Theme.Config.WeChatShowContent;
            _wechatWatcher.Debug = Environment.GetEnvironmentVariable("ISLAND_DEBUG_WECHAT") == "1";
            _wechatWatcher.Arrived += OnWeChatMessage;
            // 未读数变化 → 更新「消息」tab 右上角的小绿点（面板重建后要重新贴一次，见 ApplySettings）
            _wechat.Changed += RefreshWeChatBadge;

            _ctx = new IslandContext
            {
                Settings = _settings,
                DpiScale = () => _dpiScale,
                Perf = _perfHub,
                Wireless = _wirelessHub,
                Shelf = _shelf,
                Clipboard = _clipboard,
                WeChat = _wechat,
                Dsh = _dsh
            };
            _panelHost = new PanelHost(_ctx, OnPanelHeightRequested);

            // 面板内容：整体淡入淡出 + 纵向压缩（不做裁剪——裁剪在尺寸动画期间不可靠）
            _panelWrapper = new Grid
            {
                Opacity = 0,
                RenderTransform = new TransformGroup { Children = { _panelShift, _panelScale } }
            };
            _panelWrapper.Children.Add(_panelHost.Root);

            // 收起态内容
            _dot = new Ellipse { Width = 7, Height = 7, Fill = Theme.GreenBrush, VerticalAlignment = VerticalAlignment.Center };
            _dotHalo = new Ellipse { Width = 15, Height = 15, Fill = Theme.DotHaloBrush, VerticalAlignment = VerticalAlignment.Center };
            _collapsedText = UiKit.Text("启动中", Theme.FontPill, Theme.TextPrimaryBrush, FontWeights.Bold);
            _collapsedText.VerticalAlignment = VerticalAlignment.Center;
            _collapsedText.Margin = new Thickness(8, 0, 0, 0);
            _collapsedText.TextTrimming = TextTrimming.CharacterEllipsis;
            // 透明分层窗没有 ClearType，中文小字容易糊：任务名用 14（Daozai TITLE 14.5 一档），右侧步骤用 11.5 并提亮
            _collapsedExtra = UiKit.Text("", Theme.FontPillMeta, Theme.TextMetaBrush, FontWeights.SemiBold);
            _collapsedExtra.HorizontalAlignment = HorizontalAlignment.Right;
            _collapsedExtra.VerticalAlignment = VerticalAlignment.Center;
            _collapsedExtra.TextAlignment = TextAlignment.Right;
            _collapsedExtra.TextTrimming = TextTrimming.CharacterEllipsis;   // 审批工具名/问题开头超出右槽时省略，不压到盯盯

            // 布局：左边状态点 / 中间任务名（占满剩余宽度）/ 右侧固定槽（"· 第 N 步"或完成对勾）
            var dotHost = new Grid { Width = 15, Height = 15, VerticalAlignment = VerticalAlignment.Center };
            dotHost.Children.Add(_dotHalo);
            dotHost.Children.Add(_dot);

            // 右侧"完成对勾"：平时隐藏，任务结束时替换掉"第 N 步"小字（左侧点和中间任务名保持不动）
            _completionCheckHalo = new Ellipse { Width = 24, Height = 24, Fill = Theme.HaloGreen, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };
            var checkCircle = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Background = Theme.GreenBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _completionCheckScale,
                Child = new Path
                {
                    Data = Geometry.Parse("M3.4,8.6 L6.6,11.8 L12.8,4.6"),
                    Stroke = Brushes.White,
                    StrokeThickness = 2.2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                }
            };
            _completionCheckHost = new Grid { Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            _completionCheckHost.Children.Add(_completionCheckHalo);
            _completionCheckHost.Children.Add(checkCircle);

            var rightSlot = new Grid { Width = 78, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            rightSlot.Children.Add(_collapsedExtra);
            rightSlot.Children.Add(_completionCheckHost);

            _collapsedStack = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 12, 0)
            };
            _collapsedStack.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _collapsedStack.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _collapsedStack.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(dotHost, 0);
            Grid.SetColumn(_collapsedText, 1);
            Grid.SetColumn(rightSlot, 2);
            _collapsedStack.Children.Add(dotHost);
            _collapsedStack.Children.Add(_collapsedText);
            _collapsedStack.Children.Add(rightSlot);


            _perfCapsule = new PerfCapsuleView();

            // 无线设备提示条：临时顶掉收起层内容（连接 / 低电），几秒后自动还原
            _noticeDot = new Ellipse
            {
                Width = 7,
                Height = 7,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            _noticeTitle = UiKit.Text("", 13.5, Theme.TextPrimaryBrush, FontWeights.Bold);
            _noticeTitle.VerticalAlignment = VerticalAlignment.Center;
            _noticeTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            _noticeTitle.MaxWidth = 200;
            _noticeDetail = UiKit.Text("", 11.5, Theme.TextMetaBrush, FontWeights.SemiBold);
            _noticeDetail.VerticalAlignment = VerticalAlignment.Center;
            _noticeDetail.Margin = new Thickness(6, 0, 0, 0);
            _noticeDetail.TextTrimming = TextTrimming.CharacterEllipsis;

            // 微信提示：左侧换成绿色对话气泡（和无线提示的状态点互斥）
            _noticeWeChatIcon = new Path
            {
                Data = WeChatVisual.Bubble,
                Fill = WeChatVisual.GreenBrush,
                Stretch = Stretch.Uniform,
                Width = 15,
                Height = 15,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };

            var noticeIconHost = new Grid
            {
                Width = 15,
                Height = 15,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            noticeIconHost.Children.Add(_noticeWeChatIcon);
            noticeIconHost.Children.Add(_noticeDot);

            // 三列：图标 / 主行（Auto，上限 200）/ 副行（*，超出省略）。
            // 不能用横向 StackPanel：它给子元素无限宽度，TextTrimming 永远不生效（正文会压到盯盯上）。
            var noticeRow = new Grid { VerticalAlignment = VerticalAlignment.Center };
            noticeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            noticeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            noticeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            noticeRow.Children.Add(noticeIconHost);
            Grid.SetColumn(noticeRow.Children[0], 0);
            noticeRow.Children.Add(_noticeTitle);
            Grid.SetColumn(_noticeTitle, 1);
            noticeRow.Children.Add(_noticeDetail);
            Grid.SetColumn(_noticeDetail, 2);
            _noticeHost = new Grid
            {
                Margin = new Thickness(12, 0, 12, 0),
                Visibility = Visibility.Collapsed
            };
            _noticeHost.Children.Add(noticeRow);
            // 提示条可点：微信提示点一下就把微信叫到前台（其它提示没有 OnClick，点了不做事）
            _noticeHost.MouseLeftButtonUp += (s, e) =>
            {
                IslandNotice current = _currentNotice;
                if (current == null || current.OnClick == null) return;
                e.Handled = true;
                try { current.OnClick(); } catch (Exception ex) { Log.Error("提示条.点击", ex); }
            };

            // 吉祥物：独立一层盖在胶囊内容上（不被收起/展开的淡入淡出带走）
            _petView = new PetView();
            _pet = new PetController(_petView);
            _petHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            _petHost.Children.Add(_petView);

            _collapsedLayer = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _collapsedLayer.Children.Add(_collapsedStack);
            _collapsedLayer.Children.Add(_perfCapsule.Root);
            _collapsedLayer.Children.Add(_noticeHost);

            // 底部流光（运行中时表达"正在干活"）
            _activityBar = new Border
            {
                Width = Theme.ExpandedWidth,
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = Theme.GreenBrush,
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransform = _activityShift
            };
            var activityHost = new Grid
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                ClipToBounds = true,
                IsHitTestVisible = false
            };
            activityHost.Children.Add(_activityBar);

            var sheen = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = Theme.SheenBrush,
                IsHitTestVisible = false
            };

            _sheen = sheen;
            var inner = new Grid();
            inner.Children.Add(_panelWrapper);
            inner.Children.Add(_collapsedLayer);
            inner.Children.Add(activityHost);
            inner.Children.Add(sheen);
            inner.Children.Add(_petHost);
            _pill.Child = inner;
            Content = root;

            LayoutPet();
            _perfCapsule.Rebuild(_petSpace);

            // 启动动画的起手式：构造期就把胶囊缩成屏幕中间一颗小点（首帧就画成小点，
            // 不会先闪一下完整胶囊），收起层与盯盯都藏起来，等 Loaded 再弹开。
            if (StartupAnimEnabled) SeedStartupPill();

            // 启动先显示"启动中"文字胶囊，等第一帧桥接快照再决定显示任务胶囊还是性能胶囊
            // （避免刚启动时闪一下全是"—"的性能胶囊）。
            _minimal = false;
            UpdateCollapsedContent(false);
            UpdatePerfCapsuleSampling();

            // ---------- 悬停 / 点击 ----------
            // 80ms 同时承担：悬停展开/收起判定 + 盯盯全局视线（越频繁跟踪越跟手；光标不动时不重绘）
            _hoverWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            _hoverWatch.Tick += (s, e) => OnHoverTick();
            _hoverWatch.Start();

            if (Environment.GetEnvironmentVariable("ISLAND_NO_HOVER") != "1")
            {
                _pill.MouseEnter += (s, e) =>
                {
                    if (_dragging) return;   // 拖动期间冻结展开/收起判定（否则拖到别处会被"悬停展开"抢走）
                    _outsideTicks = 0;
                    if (!_expanded) SetExpanded(true);
                };
            }
            _pill.MouseLeftButtonUp += (s, e) =>
            {
                if (_dragging) return;       // 拖动落位那一下由 Preview 处理（已经 Handled，这里只是兜底）
                _pinned = !_pinned;
                _outsideTicks = 0;
                _wheelBandActive = false;   // 点了就以当前面板为准，不再保留翻页前的悬停余温
                if (_pinned) SetExpanded(true);
            };

            // ---------- 拖动改位置 ----------
            // 挂 Preview：要在子控件（tab 切页、页面内按钮/列表）之前判断"这一下是不是拖动把手"，
            // 但**不能吞事件**（没拖动时点击照旧下发给 tab / 按钮 / 滚动区）。
            _pill.PreviewMouseLeftButtonDown += OnPillMouseDown;
            _pill.PreviewMouseMove += OnPillMouseMove;
            _pill.PreviewMouseLeftButtonUp += OnPillMouseUp;
            _pill.LostMouseCapture += (s, e) => { if (_dragging) EndDrag(true); else _dragArmed = false; };

            _pill.MouseRightButtonUp += (s, e) => ShowMenu(e);
            // 滚轮切 tab：挂在胶囊上（页面内可滚动的内容会先吃掉滚轮并 Handled，冒泡不到这里）
            _pill.MouseWheel += OnIslandWheel;

            // ---------- 拖放：文件拖到岛上 = 放进置物架（只记路径，不移动文件） ----------
            // 窗口开着 AllowDrop，OLE 拖放只在"可见像素"上命中（透明分层窗口的空白处照旧点穿）。
            AllowDrop = true;
            DragEnter += OnFileDragEnter;
            DragOver += OnFileDragOver;
            DragLeave += OnFileDragLeave;
            Drop += OnFileDrop;

            // ---------- 特效节拍（呼吸光晕 / 底部流光） ----------
            _fx = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            _fx.Tick += (s, e) => FxTick();
            _flashTick.Tick += (s, e) => FlashTick();

            Loaded += (s, e) =>
            {
                Native.MakeNonActivatingTopmost(this);
                PerfProbe.Hook();

                string topEnv = Environment.GetEnvironmentVariable("ISLAND_TOP");
                double topOffset;
                if (double.TryParse(topEnv, NumberStyles.Float, CultureInfo.InvariantCulture, out topOffset))
                    _debugTopOffsetDip = topOffset;

                // 调试：ISLAND_POS=<x>,<y> 按 DIP 偏移定位（截图/回归用；只改内存不落盘）
                ApplyDebugPosition();

                // 位置统一走物理像素重算（多屏 / 高 DPI 下比 WPF 的 Left/Top 可靠），然后才定面板尺寸
                RepositionToTargetScreen("启动");
                StartResetPositionDebug();
                InstallShellHook();
                InitClipboardListener();
                // 微信监听：注册 shell hook（任务栏闪烁）+ 启动弹窗轮询；开关由设置控制
                _wechatWatcher.Start(new WindowInteropHelper(this).Handle);
                // 构造期已经把胶囊缩成小点：这里弹开（启动动画），否则直接落成常规胶囊
                if (_startupPlaying) PlayStartupAnimation();
                else _animator.SetState(Theme.CollapsedWidth, Theme.CollapsedHeight, Theme.CornerCollapsed, 0, false, 1.0);
                _panelHost.Restore(_settings.LastPage);

                string page = Environment.GetEnvironmentVariable("ISLAND_PAGE");
                if (!string.IsNullOrEmpty(page)) _panelHost.SwitchTo(page, false);
                UpdatePerfCapsuleSampling();

                // 吉祥物：调试用固定状态/表情（截图），以及每秒循环触发"任务完成"反馈
                LayoutPet();
                _perfCapsule.Rebuild(_petSpace);
                string petState = Environment.GetEnvironmentVariable("ISLAND_PET_STATE");
                string petExpr = Environment.GetEnvironmentVariable("ISLAND_PET_EXPRESSION");
                if (!string.IsNullOrEmpty(petState) || !string.IsNullOrEmpty(petExpr))
                {
                    double phase = -1;
                    double.TryParse(Environment.GetEnvironmentVariable("ISLAND_PET_PHASE"),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out phase);
                    _pet.SetDemo(petState, petExpr, phase);
                }
                if (Environment.GetEnvironmentVariable("ISLAND_TEST_PET") == "1")
                {
                    var petTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                    petTimer.Tick += (s2, e2) => _pet.ReactHappy();
                    petTimer.Start();
                }

                Log.Write("窗口就绪 " + ActualWidth.ToString(CultureInfo.InvariantCulture) + "x" + ActualHeight.ToString(CultureInfo.InvariantCulture)
                    + " dpi=" + _dpiScale.ToString(CultureInfo.InvariantCulture)
                    + " " + DescribeWindowRect()
                    + " page=" + _panelHost.CurrentId);

                if (Environment.GetEnvironmentVariable("ISLAND_FORCE_EXPAND") == "1")
                {
                    _pinned = true;
                    Dispatcher.BeginInvoke(new Action(() => SetExpanded(true)), DispatcherPriority.Loaded);
                }
                // 调试：直接进入"拖着文件悬停在岛上"的视觉状态（截图/验收虚线遮罩用）
                if (Environment.GetEnvironmentVariable("ISLAND_SHELF_DRAG") == "1")
                {
                    var dragDemo = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                    dragDemo.Tick += (s2, e2) => { dragDemo.Stop(); _shelf.SetDragActive(true); };
                    dragDemo.Start();
                }
                if (Environment.GetEnvironmentVariable("ISLAND_TEST_COLLAPSE") == "1") RunCollapseTest();
                if (Environment.GetEnvironmentVariable("ISLAND_OPEN_SETTINGS") == "1")
                    Dispatcher.BeginInvoke(new Action(OpenSettings), DispatcherPriority.Background);

                InitShell();

                if (Environment.GetEnvironmentVariable("ISLAND_TEST_COMPLETE") == "1")
                {
                    var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
                    t.Tick += (s2, e2) =>
                    {
                        t.Stop();
                        _activeTitles["__test__"] = "测试任务：完成动画";
                        StartCompletionFlash(new System.Collections.Generic.List<string> { "__test__" });
                    };
                    t.Start();
                }

                // 测试：ISLAND_TEST_PEEK=1 时每 20 秒模拟一次"事件弹出"（细线时才生效）
                string peekTest = Environment.GetEnvironmentVariable("ISLAND_TEST_PEEK");
                if (peekTest == "1" || peekTest == "2")
                {
                    var pk = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                    bool completionOnly = Environment.GetEnvironmentVariable("ISLAND_TEST_PEEK") == "2";   // 2 = 模拟任务完成弹出
                    pk.Tick += (s2, e2) => PeekCapsule("测试", completionOnly);
                    pk.Start();
                }

                // 测试：ISLAND_TEST_TABS=1 每 2.2 秒在「系统性能 ↔ 置物架」之间来回切页
                // （验收"切页高度动画/延迟"用，正式运行不要设；配合 ISLAND_DEBUG_LAYOUT/ISLAND_PERF 看日志）
                if (Environment.GetEnvironmentVariable("ISLAND_TEST_TABS") == "1")
                {
                    var order = new[] { "perf", "shelf" };
                    int idx = 0;
                    var tabTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
                    tabTimer.Tick += (s2, e2) =>
                    {
                        idx = (idx + 1) % order.Length;
                        Log.Write("测试切页 -> " + order[idx]);
                        _panelHost.SwitchTo(order[idx], true);
                    };
                    tabTimer.Start();
                }

                // 测试：ISLAND_TEST_STARTUP=1 每 6 秒重播一次启动动画（拍逐帧截图用，正式运行不要设）
                if (Environment.GetEnvironmentVariable("ISLAND_TEST_STARTUP") == "1")
                {
                    var su = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(6000) };
                    su.Tick += (s2, e2) =>
                    {
                        if (_expanded || _thinShown || _userHidden || !IsVisible) return;
                        PlayStartupAnimation();
                    };
                    su.Start();
                }

                // 空闲预热：等启动动画播完再建其它页面 + 生成阴影位图（别和启动动画抢帧；
                // 真正执行走 ApplicationIdle，动画/悬停期间会自动推迟）
                SchedulePrewarm(StartupAnimEnabled ? 2000 : 800);
            };

            // ---------- 数据 ----------
            _bridge = new BridgeClient(BridgeEndpoint.Resolve(), PollIntervalMs, snapshot =>
            {
                Dispatcher.BeginInvoke(new Action(() => Render(snapshot)));
            });
            _bridge.Start();
        }

        // ================= 数据 =================

        private void Render(StatusSnapshot snapshot)
        {
            try
            {
                _lastSnapshot = snapshot;
                _ctx.Snapshot = snapshot;

                // 先判断"是否有任务刚结束"：此时画面还停在上一次渲染（那个任务还在跑），
                // 所以完成动画可以只换右侧小字，左侧点和中间名字保持不动。
                TrackFinishedTasks(snapshot);

                AgentInfo focus = AgentVisual.PickFocus(snapshot);
                string stateText = snapshot.IsOffline ? "未连接" : Format.StateText(focus);
                _focusRunning = !snapshot.IsOffline && focus != null && focus.IsRunning;
                try { _pet.Apply(snapshot, focus); } catch (Exception ex) { Log.Error("PetApply", ex); }

                // 完成动画期间冻结胶囊文案（让"任务名 + 第 N 步"演进成"任务名 + 对勾"，而不是整条换掉）
                if (!_flashing) ApplyCollapsedVisuals(snapshot);

                bool minimalNow = _minimal;

                // 托盘悬停提示：性能胶囊时给性能摘要，任务胶囊时给任务状态（只有变化才发 Shell 调用）
                string tip;
                if (minimalNow)
                {
                    var p = _perfHub.Last;
                    tip = p == null
                        ? "灵动岛 · 性能"
                        : "灵动岛 · CPU " + Math.Round(p.CpuPercent).ToString("0") + "% · GPU " + Math.Round(p.GpuPercent).ToString("0")
                          + "% · 内存 " + Math.Round(p.MemPercent).ToString("0") + "%";
                }
                else
                {
                    tip = "灵动岛 · " + _collapsedText.Text + (_flashing ? " ✓" : _collapsedExtra.Text);
                }
                if (tip != _trayTooltip)
                {
                    _trayTooltip = tip;
                    try { if (_tray != null) _tray.SetTooltip(tip); } catch { }
                }

                // 用 ISLAND_BRIDGE_URL 指向自定义地址时不自动拉起本地桥接（多半是在连 mock / 别的端口）。
                if (snapshot.IsOffline && !_autoStartTried && ++_offlineCount >= 2 && !BridgeEndpoint.IsOverridden)
                {
                    _autoStartTried = true;
                    Log.Write("自动启动桥接");
                    StartBridge();
                }


                if (_expanded)
                {
                    _panelHost.Update(snapshot);
                    double h = _panelHost.TotalHeight;
                    if (Math.Abs(h - _panelTargetHeight) > 0.5) OnPanelHeightRequested(h, Theme.Anim(160));
                }

                Brush stateBrush = AgentVisual.BrushFor(snapshot, AgentVisual.PickFocus(snapshot));
                if (!ReferenceEquals(_shimmerSource, stateBrush))
                {
                    _shimmerSource = stateBrush;
                    _activityBar.Background = ShimmerBrush(((SolidColorBrush)stateBrush).Color);
                }

                string key = stateText + "|" + _collapsedText.Text;
                if (key != _lastLogKey)
                {
                    _lastLogKey = key;
                    Log.Write("状态 -> " + _collapsedText.Text + " (" + stateText + ")");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Render", ex);
            }
        }

        // ================= 任务完成动画 =================

        /// <summary>
        /// 对比上一秒的活跃任务集合：有任务从"运行中/待确认"消失，就在收起态弹一次"任务完成"。
        /// 只在收起态弹（展开时用户已经在列表里看到了，不要打扰）。
        /// </summary>
        private void TrackFinishedTasks(StatusSnapshot snapshot)
        {
            var now = new System.Collections.Generic.HashSet<string>();
            var titles = new System.Collections.Generic.Dictionary<string, string>();
            if (snapshot.Agents != null)
            {
                foreach (var a in snapshot.Agents)
                {
                    if (!a.IsRunning && !a.HasPending) continue;
                    var key = a.SessionId ?? "";
                    if (key.Length == 0) continue;
                    now.Add(key);
                    titles[key] = string.IsNullOrEmpty(a.Title) ? (a.WorkspaceName ?? "任务") : a.Title;
                }
            }

            // 新出现的待审批 / 待回答（session + 类型）：细线时弹出胶囊提醒
            var pendingNow = new System.Collections.Generic.HashSet<string>();
            if (snapshot.Agents != null)
            {
                foreach (var a in snapshot.Agents)
                    if (a.HasPending) pendingNow.Add((a.SessionId ?? "") + "|" + a.Pending.Kind);
            }
            bool newPending = false;
            if (_flashInit && !snapshot.IsOffline)
            {
                foreach (var k in pendingNow)
                    if (!_pendingKeys.Contains(k)) { newPending = true; break; }
            }
            _pendingKeys = pendingNow;

            if (!_flashInit)
            {
                _flashInit = true;
                SyncActive(now, titles);
                return;
            }
            if (snapshot.IsOffline)
            {
                SyncActive(now, titles);
                return;
            }

            var finished = new System.Collections.Generic.List<string>();
            foreach (var key in _activeKeys)
                if (!now.Contains(key)) finished.Add(key);

            if (newPending) PeekCapsule("需要你处理");
            if (finished.Count > 0)
            {
                PeekCapsule("任务完成", !newPending);
                StartCompletionFlash(finished);
            }
            SyncActive(now, titles);
        }

        private void SyncActive(System.Collections.Generic.HashSet<string> now, System.Collections.Generic.Dictionary<string, string> titles)
        {
            _activeKeys.Clear();
            foreach (var k in now) _activeKeys.Add(k);
            _activeTitles.Clear();
            foreach (var kv in titles) _activeTitles[kv.Key] = kv.Value;
        }

        private void StartCompletionFlash(System.Collections.Generic.List<string> finishedIds)
        {
            if (!Theme.Config.CompletionFlash) return;
            if (_expanded) return;                 // 展开着不打扰
            if (!IsVisible || _userHidden || _thinShown) return;   // 细线时不弹完成对勾（弹出成胶囊后允许）

            // 画面此刻还停在上一次渲染（那个任务还在跑）：不动左侧点和中间名字，
            // 只把右侧"第 N 步"换成绿色对勾，做出"这一步完成了"的动画。
            _flashing = true;
            _flashStart = DateTime.UtcNow;
            _flashEnd = _flashStart.AddMilliseconds(Theme.Anim(1700));

            UiKit.SetVisible(_collapsedExtra, false);
            _completionCheckHost.Visibility = Visibility.Visible;
            _completionCheckHalo.Opacity = 1;
            IslandAnimator.PopScale(_completionCheckScale, 0.3, 1, Theme.Anim(280));   // 对勾弹出

            if (!_flashTick.IsEnabled) _flashTick.Start();
            try { _pet.ReactHappy(); } catch (Exception ex) { Log.Error("PetHappy", ex); }
            Log.Write("任务完成动画: 右侧对勾（保留 " + _collapsedText.Text + "）" + (finishedIds.Count > 1 ? " ×" + finishedIds.Count : ""));
        }

        private void FlashTick()
        {
            if (!_flashing) { _flashTick.Stop(); return; }
            double t = (DateTime.UtcNow - _flashStart).TotalSeconds;
            // 光晕呼吸两下，做出"完成"的仪式感（有限次数，不是无限动画）
            _completionCheckHalo.Opacity = 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(t * 2 * Math.PI / 0.85));
            if (DateTime.UtcNow >= _flashEnd) EndCompletionFlash();
        }

        /// <summary>结束完成提示：右侧对勾收起，恢复显示"第 N 步"，并按最新快照刷新胶囊。</summary>
        private void EndCompletionFlash()
        {
            if (!_flashing) return;
            _flashing = false;
            _flashTick.Stop();
            _completionCheckHalo.Opacity = 1;
            _completionCheckHost.Visibility = Visibility.Collapsed;
            _completionCheckScale.ScaleX = 1;
            _completionCheckScale.ScaleY = 1;
            UiKit.SetVisible(_collapsedExtra, true);
            if (_lastSnapshot != null) ApplyCollapsedVisuals(_lastSnapshot);
        }

        /// <summary>立刻收起完成提示（展开、隐藏窗口等场景）。</summary>
        private void AbortCompletionFlash()
        {
            if (!_flashing) return;
            _flashing = false;
            _flashTick.Stop();
            _completionCheckHost.Visibility = Visibility.Collapsed;
            _completionCheckScale.ScaleX = 1;
            _completionCheckScale.ScaleY = 1;
            UiKit.SetVisible(_collapsedExtra, true);
            if (_lastSnapshot != null) ApplyCollapsedVisuals(_lastSnapshot);
        }


        private static string ShortTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return "";
            return title.Length > 12 ? title.Substring(0, 12) + "…" : title;
        }

        /// <summary>把快照刷到收起态胶囊上（状态点颜色 / 任务名 / 第 N 步 / 性能胶囊切换）。完成动画期间不调用。</summary>
        private void ApplyCollapsedVisuals(StatusSnapshot snapshot)
        {
            try
            {
                AgentInfo focus = AgentVisual.PickFocus(snapshot);
                Brush stateBrush = AgentVisual.BrushFor(snapshot, focus);

                UiKit.SetFill(_dot, stateBrush);
                UiKit.SetFill(_dotHalo, AgentVisual.HaloFor(stateBrush));
                // 全屏细线保持固定描边（审批/提问不改变它的颜色）；
                // 普通收起胶囊与展开面板仍用状态色描边（琥珀/蓝/红），一眼看出焦点会话状态；
                // 微信提示期间换成微信绿亮边（见 CollapsedBorder）。
                UiKit.SetBorder(_pill, CollapsedBorder(snapshot, focus));

                int running = snapshot.Agents == null ? 0 : snapshot.Agents.FindAll(a => a.IsRunning || a.HasPending).Count;
                string collapsedMain, collapsedExtra;
                Format.CollapsedParts(snapshot, focus, running, Theme.CollapsedWidth,
                    Theme.FontPill, Theme.FontPillMeta, _petSpace, out collapsedMain, out collapsedExtra);
                UiKit.SetText(_collapsedText, collapsedMain);
                UiKit.SetText(_collapsedExtra, collapsedExtra);

                // 收起形态：有"运行中/待确认"任务 → 任务胶囊；没有 → 性能胶囊（CPU/GPU/内存）。
                // 桥接离线时保留任务胶囊（"桥接未启动"是异常状态，不该被性能数据盖住）。
                bool hasWork = !snapshot.IsOffline && running > 0;
                // 完成弹出期间不切性能胶囊：用户只看到对勾动画，随后缩回细线
                bool minimalNow = Theme.Config.IdleMinimal && !snapshot.IsOffline && !hasWork && !_peekCompletion;
                ApplyMinimal(minimalNow, true);
                UpdatePerfCapsuleSampling();
            }
            catch (Exception ex) { Log.Error("ApplyCollapsedVisuals", ex); }
        }

        /// <summary>
        /// 收起胶囊外框的唯一决策：**微信提示 → 微信绿亮边**（和审批琥珀/提问蓝同一档）；
        /// 全屏细线 → 固定描边；其余 → 状态色（琥珀/蓝/红）。
        /// 每秒 Render、Peek 弹出、提示条收尾都走这里，避免哪条路径把绿边刷掉或忘了恢复。
        /// </summary>
        private Brush CollapsedBorder(StatusSnapshot snapshot, AgentInfo focus)
        {
            if (_noticeShown && _currentNotice != null && _currentNotice.Icon == IslandNoticeIcon.WeChat)
                return Theme.BorderWeChat;
            if (_thinShown) return Theme.StrokeBrush;
            if (snapshot == null) return Theme.StrokeBrush;
            return AgentVisual.BorderFor(snapshot, focus);
        }

        // ================= 收起形态（性能胶囊 / 任务胶囊） =================

        /// <summary>
        /// 切换收起态内容："性能胶囊"（无任务时显示 CPU/GPU/内存）与"任务胶囊"（有任务时显示状态）。
        /// 两者尺寸相同（`CollapsedWidth × CollapsedHeight`），所以不用动几何，只换内容 + 启停采样。
        /// </summary>
        private void ApplyMinimal(bool minimal, bool animate)
        {
            if (_minimal == minimal) return;
            _minimal = minimal;
            Log.Write("收起形态 -> " + (minimal ? "性能胶囊" : "任务胶囊"));
            UpdateCollapsedContent(animate);
            UpdatePerfCapsuleSampling();
            UpdatePetVisibility();
        }

        /// <summary>收起层内部二选一：性能胶囊 / 任务状态文字。</summary>
        private void UpdateCollapsedContent(bool animate)
        {
            // 完成动画/无线提示期间由它独占收起层，别让任务/性能胶囊的切换把它顶掉
            if (_flashing || _noticeShown) return;
            try
            {
                UiKit.SetVisible(_perfCapsule.Root, _minimal);
                UiKit.SetVisible(_collapsedStack, !_minimal);
                if (_minimal) _perfCapsule.Update(_perfHub.Last);
            }
            catch (Exception ex) { Log.Error("UpdateCollapsedContent", ex); }
        }

        // ================= 收起态：无线设备提示条 =================

        /// <summary>
        /// 收到一帧无线快照：交给 <see cref="WirelessNotifier"/> 判定"新连接 / 电量跌破 20% / 跌破 10%"，
        /// 命中的提示排队显示。**收起胶囊平时不显示设备电量**，只有这些事件才临时占用几秒。
        /// </summary>
        private void OnWirelessSnapshot(WirelessSnapshot snapshot)
        {
            try
            {
                if (_wirelessNotifier == null) return;
                var notices = _wirelessNotifier.Process(snapshot, DateTime.Now);
                for (int i = 0; i < notices.Count; i++) ShowWirelessNotice(notices[i]);
            }
            catch (Exception ex) { Log.Error("OnWirelessSnapshot", ex); }
        }

        /// <summary>
        /// 调试：<c>ISLAND_TEST_WECHAT=card|content|multi|seed|activate</c> —— 启动 2.2 秒后灌一条（或多条）假微信消息，
        /// 走的是真实判定链（去重/前台/合并），用于没人发消息时截图与验收；<c>seed</c> 直接灌 6 条历史
        /// （不弹提示条），用来截「消息」页与 tab 未读角标；<c>activate</c> 只验"把微信叫到前台"这条路。
        /// 正式运行不要设。
        /// </summary>
        private void StartWeChatDebug()
        {
            string mode;
            try { mode = (Environment.GetEnvironmentVariable("ISLAND_TEST_WECHAT") ?? "").Trim().ToLowerInvariant(); }
            catch { return; }
            if (mode.Length == 0) return;

            // 自测事件时间点可调（默认 2.2s）：验"细线状态下弹提示条"这类跨状态时序时，
            // 需要让微信事件落在"已进入全屏"之后。
            int atMs = 2200;
            try
            {
                string raw = Environment.GetEnvironmentVariable("ISLAND_TEST_WECHAT_AT");
                int parsed;
                if (!string.IsNullOrEmpty(raw) && int.TryParse(raw, out parsed) && parsed > 0) atMs = parsed;
            }
            catch { }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(atMs) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                switch (mode)
                {
                    case "card":
                        _wechatWatcher.SimulateMessage(new WeChatMessage
                        {
                            Id = "test-card",
                            At = DateTime.Now,
                            Source = WeChatSignalSource.Flash
                        }, "card");
                        break;
                    case "content":
                        _wechatWatcher.SimulateMessage(new WeChatMessage
                        {
                            Id = "test-content",
                            At = DateTime.Now,
                            Source = WeChatSignalSource.Toast,
                            Chat = "产品研发群",
                            Sender = "张伟",
                            Text = "这个版本的接口文档我下午更新一下"
                        }, "content");
                        break;
                    case "seed":
                        // 一次性灌 6 条历史（不经过提示条/前台/合并），只为截「消息页 + tab 未读角标」
                        string[][] rows =
                        {
                            new[] { "课题组", "刘老师", "周一的组会改到下午三点，记得带上开题材料" },
                            new[] { "产品研发群", "张伟", "这个版本的接口文档我下午更新一下" },
                            new[] { "刘老师", "", "" },
                            new[] { "室友-王", "", "" },
                            new[] { "课题组", "李同学", "数据集我传到共享盘了" },
                            new[] { "文件传输助手", "", "" }
                        };
                        for (int i = rows.Length - 1; i >= 0; i--)
                        {
                            _wechat.Add(new WeChatMessage
                            {
                                Id = "seed-" + i,
                                At = DateTime.Now.AddMinutes(-i * 7 - 2),
                                Chat = rows[i][0],
                                Sender = rows[i][1],
                                Text = rows[i][2],
                                Source = rows[i][2].Length > 0 ? WeChatSignalSource.Toast : WeChatSignalSource.Flash,
                                Unread = i < 4
                            });
                        }
                        break;
                    case "activate":
                        // 验「点提示条 → 微信从托盘被叫出来」：先记前置状态，再调用，800ms 后记结果
                        IntPtr before = WeChatNative.FindMainWindow();
                        Log.Write("微信自测：调用前 主窗口=" + before.ToInt64().ToString("X")
                            + " 可见=" + (before != IntPtr.Zero && Native.IsVisible(before))
                            + " 前台是微信=" + WeChatNative.IsForegroundWeChat());
                        bool ok = WeChatNative.Activate();
                        var after = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
                        after.Tick += (s3, e3) =>
                        {
                            after.Stop();
                            IntPtr now = WeChatNative.FindMainWindow();
                            Log.Write("微信自测：调用后 ok=" + ok + " 主窗口=" + now.ToInt64().ToString("X")
                                + " 可见=" + (now != IntPtr.Zero && Native.IsVisible(now))
                                + " 前台是微信=" + WeChatNative.IsForegroundWeChat());
                        };
                        after.Start();
                        break;
                    case "multi":
                        for (int i = 0; i < 3; i++)
                        {
                            int index = i;
                            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(atMs + i * 6000) };
                            t.Tick += (s2, e2) =>
                            {
                                t.Stop();
                                _wechatWatcher.SimulateMessage(new WeChatMessage
                                {
                                    Id = "test-multi-" + index,
                                    At = DateTime.Now,
                                    Source = WeChatSignalSource.Flash,
                                    Chat = index == 0 ? "产品研发群" : (index == 1 ? "刘老师" : ""),
                                    Sender = index == 2 ? "" : "张伟",
                                    Text = index == 0 ? "这个版本的接口文档我下午更新一下" : (index == 1 ? "周一的组会改到下午三点" : "")
                                }, "multi" + index);
                            };
                            t.Start();
                        }
                        break;
                }
            };
            timer.Start();
        }

        private void ShowWirelessNotice(WirelessNotice notice)
        {
            if (notice == null) return;
            ShowNotice(new IslandNotice
            {
                Title = notice.Title,
                Detail = notice.Detail,
                Accent = notice.Accent,
                Icon = IslandNoticeIcon.Dot,
                DisplayMs = WirelessNotifier.DisplayMs,
                Tag = "无线设备"
            });
        }

        /// <summary>微信新消息：复用同一条提示条，左侧换成绿色气泡，点一下把微信叫到前台。</summary>
        private void OnWeChatMessage(WeChatMessage message)
        {
            if (message == null) return;
            bool showContent = Theme.Config.WeChatShowContent;
            int ms = (int)Math.Round(Theme.Config.WeChatNoticeSeconds * 1000);
            ShowNotice(new IslandNotice
            {
                Title = showContent ? message.Title : "微信 · 有新消息",
                Detail = showContent ? message.Detail : "点击打开微信",
                Accent = WeChatVisual.Green,
                Icon = IslandNoticeIcon.WeChat,
                DisplayMs = ms,
                OnClick = () => { try { WeChatNative.Activate(); } catch (Exception ex) { Log.Error("微信提示.打开", ex); } },
                Tag = "微信"
            });
        }

        /// <summary>把当前未读数贴到「消息」tab 的角标上（面板还没建好时直接跳过）。</summary>
        private void RefreshWeChatBadge()
        {
            try
            {
                if (_panelHost == null || _wechat == null) return;
                _panelHost.SetTabBadge("messages", _wechat.UnreadCount);
            }
            catch (Exception ex) { Log.Error("RefreshWeChatBadge", ex); }
        }

        private void ShowNotice(IslandNotice notice)
        {
            if (notice == null) return;
            _noticeQueue.Enqueue(notice);
            if (!_noticeShown) PumpNotice();
        }

        /// <summary>出队一条并显示，停留该条自带的时长后自动还原收起层内容。</summary>
        private void PumpNotice()
        {
            if (_noticeQueue.Count == 0) { EndNotice(); return; }

            // 展开面板/完成动画期间先等着，别把用户的视线抢走
            if (_expanded || _flashing) { _noticeQueue.Dequeue(); PumpNotice(); return; }

            IslandNotice notice = _noticeQueue.Dequeue();
            bool wechat = notice.Icon == IslandNoticeIcon.WeChat;

            // 全屏细线时用户看不到内容：先弹成常规胶囊（事件提示允许打断细线）。
            // 提示条自己的弹出用 holdForNotice：不按 PeekSeconds 计时，提示多长就撑多久，结束立刻缩回。
            if (_thinShown && !_expanded)
            {
                try { PeekCapsule(notice.Tag + "提示", false, true); } catch { }
            }

            _noticeShown = true;
            _currentNotice = notice;
            // 外框跟着"当前这条提示"走：微信 → 绿边，其它（无线）→ 状态色/固定描边。
            // 必须在这里设一次：队列里"微信 → 无线"连着来的时候，不能等下一秒 Render 才把绿边换掉。
            UiKit.SetBorder(_pill, CollapsedBorder(_lastSnapshot, AgentVisual.PickFocus(_lastSnapshot)));
            UiKit.SetText(_noticeTitle, notice.Title);
            UiKit.SetText(_noticeDetail, notice.Detail);
            UiKit.SetFill(_noticeDot, Theme.Brush(notice.Accent));
            UiKit.SetVisible(_noticeDot, !wechat);
            UiKit.SetVisible(_noticeWeChatIcon, wechat);
            UiKit.SetVisible(_noticeHost, true);
            UiKit.SetVisible(_collapsedStack, false);
            UiKit.SetVisible(_perfCapsule.Root, false);
            _noticeHost.Cursor = notice.OnClick != null ? Cursors.Hand : Cursors.Arrow;

            int ms = Math.Max(1200, notice.DisplayMs);
            if (_noticeTimer == null)
            {
                _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                _noticeTimer.Tick += (s, e) => { _noticeTimer.Stop(); PumpNotice(); };
            }
            _noticeTimer.Stop();
            _noticeTimer.Interval = TimeSpan.FromMilliseconds(ms);
            _noticeTimer.Start();
            Log.Write(notice.Tag + "提示：" + notice.Title + " " + notice.Detail);
        }

        /// <summary>
        /// 收起提示条、把任务/性能胶囊请回来。
        /// 如果这次提示是"把细线弹出来"的那种（<see cref="_peekByNotice"/>），提示一结束就**立刻缩回细线**——
        /// 不要再等 PeekSeconds，否则会先露出一段普通胶囊（曾出现的回归）。
        /// </summary>
        private void EndNotice()
        {
            bool wasPeekByNotice = _peekByNotice;
            _noticeShown = false;
            _currentNotice = null;
            if (_noticeTimer != null) _noticeTimer.Stop();
            UiKit.SetVisible(_noticeHost, false);
            if (_noticeHost != null) _noticeHost.Cursor = Cursors.Arrow;

            if (wasPeekByNotice)
            {
                ClearPeek();
                if (!_expanded && !CursorInsidePill())
                {
                    // 直接收成细线。这里**不能**先 UpdateCollapsedContent：淡出那 90ms 会闪一下普通胶囊；
                    // 收起层内容等它下次要显示时在 ApplyThinVisuals 里恢复。
                    ApplyThinVisuals("提示结束，缩回细线");
                    return;
                }
                // 用户正展开 / 光标停在岛上：先保持胶囊，等收起时 ApplyThinVisuals 会按 _thin 收回细线
            }

            UpdateCollapsedContent(false);
            UiKit.SetBorder(_pill, CollapsedBorder(_lastSnapshot, AgentVisual.PickFocus(_lastSnapshot)));
        }

        /// <summary>展开面板时打断提示（面板上已经有这一页，不需要再顶着了）。</summary>
        private void AbortNotice()
        {
            if (!_noticeShown && _noticeQueue.Count == 0) return;
            _noticeQueue.Clear();
            EndNotice();
        }

        /// <summary>
        /// 调试：<c>ISLAND_TEST_WIRELESS_NOTICE=connected|low|critical</c> 启动 2.2 秒后弹一条假提示，
        /// 用来截图/验收文案与配色。正式运行不要设。
        /// </summary>
        private void StartWirelessNoticeDebug()
        {
            string mode;
            try { mode = (Environment.GetEnvironmentVariable("ISLAND_TEST_WIRELESS_NOTICE") ?? "").Trim().ToLowerInvariant(); }
            catch { return; }
            if (mode.Length == 0) return;

            // flow：走**真实判定链**（WirelessNotifier 处理连续快照），验证阈值/去重逻辑而不是只验 UI
            if (mode == "flow") { StartWirelessFlowDebug(); return; }

            var device = new WirelessDevice
            {
                Id = "bt:TEST00000000",
                Name = mode == "critical" ? "HUAWEI FreeClip 2" : "HUAWEI FreeClip 2",
                Connected = true,
                BatteryPercent = mode == "critical" ? 7 : (mode == "low" ? 18 : 100),
            };
            WirelessNoticeKind kind = mode == "critical" ? WirelessNoticeKind.BatteryCritical
                : (mode == "low" ? WirelessNoticeKind.BatteryLow : WirelessNoticeKind.Connected);
            var notice = new WirelessNotice
            {
                Kind = kind,
                Title = (kind == WirelessNoticeKind.Connected ? "已连接 · " : (kind == WirelessNoticeKind.BatteryLow ? "电量偏低 · " : "电量即将耗尽 · ")) + device.Name,
                Detail = device.BatteryPercent + "%",
                Accent = kind == WirelessNoticeKind.Connected ? WirelessVisual.Green
                    : (kind == WirelessNoticeKind.BatteryLow ? WirelessVisual.Yellow : WirelessVisual.Red)
            };

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                ShowWirelessNotice(notice);
            };
            timer.Start();
        }

        /// <summary>
        /// 调试：<c>ISLAND_TEST_WIRELESS_NOTICE=flow</c> —— 用连续假快照喂真实 <see cref="WirelessNotifier"/>，
        /// 依次产生「新连接(100%) → 跌破20%(18%) → 跌破10%(8%) → 重复18%(应被去重)」。
        /// 验收方式：日志按序出现三条「无线提示」，且最后一步**不**再出现。
        /// </summary>
        private void StartWirelessFlowDebug()
        {
            var steps = new List<WirelessSnapshot>();
            steps.Add(SnapshotFor(100, true));
            steps.Add(SnapshotFor(18, true));
            steps.Add(SnapshotFor(8, true));
            steps.Add(SnapshotFor(18, true));   // 回头再报 18%，同一设备同一档应被 600s 去重挡掉

            int index = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            timer.Tick += (s, e) =>
            {
                if (index >= steps.Count) { timer.Stop(); Log.Write("无线提示自测：结束"); return; }
                var got = _wirelessNotifier.Process(steps[index], DateTime.Now);
                Log.Write("无线提示自测 step" + (index + 1) + " -> 命中 " + got.Count);
                for (int i = 0; i < got.Count; i++) ShowWirelessNotice(got[i]);
                index++;
            };
            timer.Start();
        }

        private static WirelessSnapshot SnapshotFor(int percent, bool connected)
        {
            var device = new WirelessDevice
            {
                Id = "bt:TEST00000001",
                Name = "HUAWEI FreeClip 2",
                Mac = "C0-E5-79-A5-A5-7F",
                Kind = WirelessKind.Headphone,
                Connected = connected,
                Remembered = true,
                BatteryPercent = percent,
                BatteryFrom = WirelessBatteryFrom.Windows,
                BatteryObservedAt = DateTime.Now,
            };
            var snapshot = new WirelessSnapshot { RadioPresent = true };
            snapshot.Devices = new List<WirelessDevice> { device };
            return snapshot;
        }


        /// <summary>
        /// 按胶囊高宽算吉祥物「盯盯」大小和右侧占位：48×30 设计框等比放大，竖向居中，右侧留 20。
        /// 任务文字要给它让位（`_petSpace` 同时传给 Format.CollapsedParts）。
        /// 高度 = min(36, 胶囊高-4)（上下各留 2）；展开态右上圆角半径 29，右侧留 20 才不会被裁。
        /// </summary>
        private void LayoutPet()
        {
            if (_petHost == null) return;
            double h = Math.Min(36.0, Math.Max(20.0, Theme.CollapsedHeight - 4.0));
            double w = h * 48.0 / 30.0;
            _petW = w;
            _petH = h;
            _petTopMargin = Math.Max(1.0, (Theme.CollapsedHeight - h) / 2.0);
            _petView.Width = w;
            _petView.Height = h;
            _petHost.Margin = new Thickness(0, _petTopMargin, 20, 0);
            _petSpace = Theme.Mascot ? w + 8.0 : 0.0;
            _collapsedStack.Margin = new Thickness(12, 0, 12 + _petSpace, 0);
            // 提示条也要给盯盯让位：否则长正文会压到右上角的眼睛上（右侧留 12 + 眼睛占位）
            if (_noticeHost != null) _noticeHost.Margin = new Thickness(12, 0, 12 + _petSpace, 0);
            UpdatePetVisibility();
        }

        /// <summary>吉祥物什么时候在：设置开着、窗口可见（展开也常驻在右上角；性能胶囊时给它让位）。</summary>
        private void UpdatePetVisibility()
        {
            if (_petHost == null || _pet == null) return;
            // 细线形态下只在展开时显示吉祥物（细线本身装不下眼睛）；启动动画期间等胶囊张开再入场
            bool show = Theme.Mascot && IsVisible && (!_thinShown || _expanded) && !_startupPetPending;
            var v = show ? Visibility.Visible : Visibility.Collapsed;
            if (_petHost.Visibility != v) _petHost.Visibility = v;
            _pet.SetEnabled(Theme.Mascot);
            _pet.SetShown(show);
        }

        // ================= 启动动画（胶囊从中间弹开 + 盯盯打招呼） =================

        /// <summary>启动动画是否可用：设置里开着，且没被调试开关关掉。</summary>
        private bool StartupAnimEnabled
        {
            get
            {
                return Theme.Config.StartupAnimation
                    && Environment.GetEnvironmentVariable("ISLAND_NO_STARTUP_ANIM") != "1";
            }
        }

        /// <summary>
        /// 把胶囊缩成屏幕中间一颗小点，并藏起文字层与盯盯。
        /// 构造期就调一次（首帧直接画成小点，不会先闪一帧完整胶囊）。
        /// </summary>
        private void SeedStartupPill()
        {
            _startupPlaying = true;
            _startupPetPending = true;
            _animator.SetState(StartupSeedWidth, StartupSeedHeight, StartupSeedHeight / 2.0, 0, false, 0.0);
            _collapsedLayer.Opacity = 0;
            UpdatePetVisibility();
        }

        /// <summary>
        /// 启动动画：胶囊从屏幕中间向外弹开（宽度带一点回弹）→ 文字淡入 → 盯盯登场睁眼打招呼。
        /// 尺寸只能走 IslandAnimator.SetState；宽度可以换 BackEase，**高度必须保持三次缓动**
        /// （OnTick 按插值高度算圆角，换成回弹曲线会算错、出现方角）。
        /// 全部时长走 Theme.Anim()，跟着设置里的"动画速度"缩放。
        /// </summary>
        private void PlayStartupAnimation()
        {
            try
            {
                SeedStartupPill();
                UpdateLayout();   // 先把小点尺寸落到布局上，否则 SetState 的起点可能是上一态的实际尺寸

                _animator.Prewarm(Theme.CollapsedWidth, Theme.CollapsedHeight, Theme.CornerCollapsed);
                _animator.SetState(Theme.CollapsedWidth, Theme.CollapsedHeight, Theme.CornerCollapsed,
                    Theme.Anim(StartupExpandMs), true, 1.0,
                    new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.32 });
                IslandAnimator.Fade(_collapsedLayer, 1, Theme.Anim(240), Theme.Anim(StartupContentDelayMs));

                if (_startupPetTimer == null)
                {
                    _startupPetTimer = new DispatcherTimer();
                    _startupPetTimer.Tick += (s, e) => EnterStartupPet();
                }
                _startupPetTimer.Stop();
                _startupPetTimer.Interval = TimeSpan.FromMilliseconds(Theme.Anim(StartupPetDelayMs));
                _startupPetTimer.Start();
                Log.Write("启动动画：胶囊从中间弹开 " + Theme.Anim(StartupExpandMs) + "ms，盯盯 "
                    + Theme.Anim(StartupPetDelayMs) + "ms 后入场");
            }
            catch (Exception ex) { Log.Error("PlayStartupAnimation", ex); }
        }

        /// <summary>盯盯入场：先切到"刚睡醒"再显示，避免第一帧是瞪着眼。</summary>
        private void EnterStartupPet()
        {
            if (_startupPetTimer != null) _startupPetTimer.Stop();
            if (!_startupPlaying) return;
            _startupPetPending = false;
            try { _pet.ReactStartup(); } catch (Exception ex) { Log.Error("PetStartup", ex); }
            UpdatePetVisibility();
        }

        /// <summary>立刻收尾启动动画（展开面板 / 改设置 / 进细线等会打断它的场景）。</summary>
        private void FinishStartupAnimation()
        {
            if (!_startupPlaying) return;
            _startupPlaying = false;
            _startupPetPending = false;
            if (_startupPetTimer != null) _startupPetTimer.Stop();
            _collapsedLayer.Opacity = 1;
            UpdatePetVisibility();
            Log.Write("启动动画：被提前收尾");
        }

        /// <summary>
        /// 性能胶囊只在"无任务 + 收起 + 窗口可见"时采样；其余时候交给性能页（或彻底停）。
        /// 由 Render（每秒）/ 展开收起 / 显隐 / 启动时调用，重复调用是幂等的。
        /// </summary>
        private void UpdatePerfCapsuleSampling()
        {
            if (_perfHub != null)
            {
                bool show = _minimal && !_expanded && IsVisible && !_thinShown;
                _perfHub.SetCapsuleVisible(show);
                if (show && _perfCapsule != null) _perfCapsule.Update(_perfHub.Last);
            }

            // 无线设备：只要窗口可见就轮询——连接/低电提示在**全屏细线**时也要能弹出来（PeekCapsule），
            // 所以这里**不能**排除 _thinShown。展开面板时由无线页自己 SetPageVisible 接管。
            if (_wirelessHub != null)
                _wirelessHub.SetCapsuleVisible(IsVisible && !_expanded);
        }

        private void OnPerfSample(PerfSample sample)
        {
            if (_perfCapsule != null && _minimal && !_expanded) _perfCapsule.Update(sample);
        }

        /// <summary>页面/内容高度变化时（切页、行数变化）重新定面板高度：只动画面板，不动窗口。</summary>
        private void OnPanelHeightRequested(double height, int ms)
        {
            bool debug = Environment.GetEnvironmentVariable("ISLAND_DEBUG_LAYOUT") == "1";
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            // 目标高度没变就别重启动画：否则阴影会无谓地"消失→浮现"闪一下（切页时曾每切一次闪两回）
            if (Math.Abs(height - _panelTargetHeight) < 0.5)
            {
                _panelTargetHeight = height;
                if (debug) Log.Write("高度请求 h=" + height.ToString("F1") + " 未变化，跳过");
                return;
            }
            if (debug)
                Log.Write("高度请求 h=" + height.ToString("F1") + " 当前=" + _pill.ActualHeight.ToString("F1") + " 总高=" + _panelHost.TotalHeight.ToString("F1") + " ms=" + ms);
            _panelTargetHeight = height;
            if (!_expanded) return;
            _animator.Prewarm(Theme.ExpandedWidth, height, Theme.CornerExpanded);
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            _animator.SetState(Theme.ExpandedWidth, height, Theme.CornerExpanded, ms);
            if (debug)
            {
                double prewarmMs = (t1 - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                double setStateMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t1) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                Log.Write("高度耗时 prewarm=" + prewarmMs.ToString("F1") + "ms SetState=" + setStateMs.ToString("F1") + "ms");
            }
        }

        /// <summary>
        /// 空闲预热：建好还没访问过的页面 + 按各页面高度生成阴影位图。
        /// 为什么要做：阴影位图（RenderTargetBitmap + 高斯模糊）首次生成约 60ms，页面控件树第一次搭也要几十毫秒，
        /// 留着给"第一次切页/第一次展开"就会明显顿一下。
        /// 分步做、走 ApplicationIdle：启动动画/悬停动画还在跑的时候不抢帧，每个空闲切片只做一小块。
        /// </summary>
        private void PrewarmPanels()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                System.Collections.Generic.List<double> heights;
                try { heights = _panelHost.Prewarm(); }
                catch (Exception ex) { Log.Error("PrewarmPanels", ex); return; }
                if (Environment.GetEnvironmentVariable("ISLAND_DEBUG_LAYOUT") == "1")
                    Log.Write("面板预热完成 高度=" + string.Join("/", heights.ConvertAll(x => x.ToString("F1")).ToArray()));
                foreach (double value in heights)
                {
                    double height = value;
                    Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        try { _animator.Prewarm(Theme.ExpandedWidth, height, Theme.CornerExpanded); }
                        catch (Exception ex) { Log.Error("PrewarmShadow", ex); }
                    }));
                }
            }));
        }

        /// <summary>延后执行预热（连续改设置时只留最后一次，避免反复建页面）。</summary>
        private void SchedulePrewarm(int delayMs)
        {
            if (_prewarmTimer == null)
            {
                _prewarmTimer = new DispatcherTimer();
                _prewarmTimer.Tick += (s, e) => { _prewarmTimer.Stop(); PrewarmPanels(); };
            }
            _prewarmTimer.Stop();
            _prewarmTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(120, delayMs));
            _prewarmTimer.Start();
        }

        // ================= 展开 / 收起 =================

        private void SetExpanded(bool expand)
        {
            // 拖动期间冻结展开/收起（悬停、看门狗、文件拖入都可能触发；拖到一半开始长面板会跟手感打架）
            if (_dragging) return;
            if (_expanded == expand) return;
            _expanded = expand;
            _outsideTicks = 0;
            _wheelAccum = 0;
            _wheelBandActive = false;   // 展开/收起都重新开始：旧面板范围不能跨状态当悬停余温
            FinishStartupAnimation();   // 启动动画还没播完就要展开/收起：直接收尾，别和面板动画抢
            Log.Write(expand ? "展开" : "收起");
            PerfProbe.Begin(expand ? "expand" : "collapse");

            if (expand)
            {
                AbortCompletionFlash();   // 展开就让完成提示收掉，别和解开的面板抢位置
                AbortNotice();            // 无线提示同理（面板里有无线页，不用再顶在胶囊上）
                _bridge.Poke();   // 立刻拉最新快照，避免先显示上一秒的旧任务数
                _perfHub.SetCapsuleVisible(false);
                _sheen.Opacity = 1;
                if (_lastSnapshot != null)
                    UiKit.SetBorder(_pill, AgentVisual.BorderFor(_lastSnapshot, AgentVisual.PickFocus(_lastSnapshot)));
                _panelHost.SetExpanded(true);
                _panelTargetHeight = _panelHost.TotalHeight;
                _animator.Prewarm(Theme.ExpandedWidth, _panelTargetHeight, Theme.CornerExpanded);
                _animator.SetState(Theme.ExpandedWidth, _panelTargetHeight, Theme.CornerExpanded, Theme.Anim(190));
                IslandAnimator.Fade(_collapsedLayer, 0, Theme.Anim(90), 0);
                _collapsedLayer.IsHitTestVisible = false;
                _panelScale.ScaleY = 0.32;
                IslandAnimator.ScaleY(_panelScale, 1, Theme.Anim(190), Theme.Anim(50));
                IslandAnimator.Fade(_panelWrapper, 1, Theme.Anim(150), Theme.Anim(60));
            }
            else
            {
                _panelHost.SetExpanded(false);
                // 收起目标永远是普通胶囊：没任务时里面装性能胶囊，有任务时装任务状态
                // 全屏细线形态下收起回到细线，否则回到常规胶囊
                _panelTargetHeight = _thinShown ? ThinHeight : Theme.CollapsedHeight;
                _animator.SetState(_thinShown ? ThinWidth : Theme.CollapsedWidth, _panelTargetHeight,
                    _thinShown ? ThinHeight / 2.0 : Theme.CornerCollapsed, Theme.Anim(140), true, _thinShown ? 0.0 : 1.0);
                IslandAnimator.ScaleY(_panelScale, 0.32, Theme.Anim(120), 0);
                IslandAnimator.Fade(_panelWrapper, 0, Theme.Anim(120), 0);
                _sheen.Opacity = 1;
                _collapsedLayer.IsHitTestVisible = !_thinShown;
                // 收成细线时描边固定；收回普通胶囊时恢复状态色（审批琥珀/提问蓝）
                UiKit.SetBorder(_pill, _thinShown
                    ? Theme.StrokeBrush
                    : CollapsedBorder(_lastSnapshot, AgentVisual.PickFocus(_lastSnapshot)));
                IslandAnimator.Fade(_collapsedLayer, _thinShown ? 0 : 1, Theme.Anim(100), Theme.Anim(80));
            }

            UpdatePerfCapsuleSampling();
            UpdatePetVisibility();

            bool inside = CursorInsidePill();
            SetActivity(expand && _focusRunning && inside);
            EnsurePulse(expand && _focusRunning && inside);
            Native.ReassertTopmost(this);

            var stop = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            stop.Tick += (s, e) => { stop.Stop(); PerfProbe.End(); };
            stop.Start();
        }

        // ================= 悬停 / 特效 =================

        private void OnHoverTick()
        {
            UpdatePetHover();

            // 拖动期间冻结展开/收起判定：拖到面板外不该被"看门狗收起"，拖到屏边也不该被"悬停展开"打断
            if (_dragging) { _outsideTicks = 0; return; }

            if (!_expanded)
            {
                _outsideTicks = 0;
                // 细线形态：细线很薄，判定区放大一点（上下左右各 8 DIP）再展开
                if (_thinShown && CursorInsidePill(8.0)) { SetExpanded(true); return; }
                // "跟随光标屏"：收起态约 1 秒检查一次光标在哪块屏，换了屏就把胶囊挪过去。
                // 展开态不挪（正在看内容，跳屏很突兀；用户已经把光标移回来才会展开）。
                if (Theme.Config.FollowCursorScreen && IsVisible && ++_monitorTicks >= 12)
                {
                    _monitorTicks = 0;
                    FollowCursorMonitorIfNeeded();
                }
                return;
            }

            bool inside = CursorInsidePill();
            // 滚轮刚翻到"更矮"的页：光标会落到新面板外面。只要还在翻页前的面板范围里就先不收起
            // （Daozai 的 page_scroll_area 同一个意思），移到别处才真正开始算离开。
            bool inWheelBand = !inside && _wheelBandActive && CursorInsideWheelBand();
            if (!inside && !inWheelBand) _wheelBandActive = false;
            bool hovered = inside || inWheelBand;

            SetActivity(_focusRunning && hovered);
            EnsurePulse(_focusRunning && hovered);

            if (_pinned) { _outsideTicks = 0; return; }
            if (hovered) { _outsideTicks = 0; return; }
            if (++_outsideTicks >= 2) { _outsideTicks = 0; SetExpanded(false); }
        }

        // ================= 滚轮切 tab（参考 Daozai navigate_page / page_scroll_area） =================

        /// <summary>
        /// 展开面板时滚轮切 tab：向下滚 = 下一页、向上滚 = 上一页，到头回绕。
        /// 几条和 Daozai 对齐的细节：
        /// 1) **累积**：高精度滚轮/触摸板会拆成一串小 delta，攒够 <see cref="WheelPageStep"/> 才翻一页；
        ///    停顿 &gt;180ms 或反向就丢弃余量，避免"慢慢摸一下就跳页"。
        /// 2) **限速**：两次翻页最少隔 80ms，连滚时不会一帧翻过好几页。
        /// 3) **内容优先**：页面里能滚的列表（置物架轮播、剪贴板列表）自己会 Handled 吃掉滚轮，
        ///    冒泡不到这里，所以只有内容不溢出时才会切页。
        /// 4) **悬停余温**：切到更矮的页后光标可能留在面板外，记下翻页前的面板矩形当余温，别让人一边滚一边看面板收走。
        /// </summary>
        private void OnIslandWheel(object sender, MouseWheelEventArgs e)
        {
            try
            {
                if (!_expanded || e.Delta == 0) return;
                if (!Theme.Config.WheelTabs) return;
                // 拖文件进/出置物架期间不切页：拖入的遮罩、拖出的判定都还要当前页
                if (_shelf != null && (_shelf.DragActive || _shelf.DragOutActive)) { e.Handled = true; return; }

                DateTime now = DateTime.UtcNow;
                int dir = Math.Sign(e.Delta);
                if ((now - _wheelAt).TotalMilliseconds > WheelIdleResetMs || dir != _wheelDir) _wheelAccum = 0;
                _wheelAt = now;
                _wheelDir = dir;
                _wheelAccum += e.Delta;

                // 没攒够一格也先吃掉：小量滚动不该漏给下层窗口/别的控件
                e.Handled = true;
                if (Math.Abs(_wheelAccum) < WheelPageStep) return;
                _wheelAccum = 0;
                if ((now - _wheelTurnAt).TotalMilliseconds < WheelTurnGapMs) return;
                _wheelTurnAt = now;

                Native.RECT before;
                bool hasBefore = TryGetPillRectPx(out before);

                string id = _panelHost.StepPage(e.Delta < 0 ? 1 : -1);   // 向下滚（Delta<0）= 下一页
                if (id == null) return;

                if (hasBefore)
                {
                    if (_wheelBandActive) before = UnionPx(before, _wheelBand);
                    _wheelBand = before;
                    _wheelBandActive = true;
                }
                _outsideTicks = 0;
            }
            catch (Exception ex) { Log.Error("OnIslandWheel", ex); }
        }

        /// <summary>光标是否还在"滚轮翻页前的面板范围"里（面板变矮后仍算悬停，见 <see cref="OnIslandWheel"/>）。</summary>
        private bool CursorInsideWheelBand()
        {
            try
            {
                Native.POINT p;
                if (!Native.TryGetCursorPos(out p)) return false;
                Native.RECT b = _wheelBand;
                return p.X >= b.Left - 2 && p.X <= b.Right + 2 && p.Y >= b.Top - 2 && p.Y <= b.Bottom + 2;
            }
            catch { return false; }
        }

        /// <summary>
        /// 当前可见胶囊（展开即面板）的物理像素矩形。和 <see cref="CursorInsidePill"/> 用同一套换算：
        /// 窗口物理矩形 + 胶囊在窗口里的位置，不碰 WPF 布局。
        /// </summary>
        private bool TryGetPillRectPx(out Native.RECT rect)
        {
            rect = new Native.RECT();
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return false;
                Native.RECT wr;
                if (!Native.TryGetWindowRect(hwnd, out wr)) return false;

                double scale = _dpiScale > 0 ? _dpiScale : 1.0;
                double w = _pill.ActualWidth;
                double h = _pill.ActualHeight;
                if (w <= 0 || h <= 0) return false;

                double windowDipWidth = ActualWidth > 0 ? ActualWidth : Width;
                int left = wr.Left + (int)Math.Round((windowDipWidth - w) / 2.0 * scale);
                int top = wr.Top + (int)Math.Round(Theme.ShadowPad * scale);
                rect = new Native.RECT
                {
                    Left = left,
                    Top = top,
                    Right = left + (int)Math.Round(w * scale),
                    Bottom = top + (int)Math.Round(h * scale)
                };
                return true;
            }
            catch { return false; }
        }

        private static Native.RECT UnionPx(Native.RECT a, Native.RECT b)
        {
            return new Native.RECT
            {
                Left = Math.Min(a.Left, b.Left),
                Top = Math.Min(a.Top, b.Top),
                Right = Math.Max(a.Right, b.Right),
                Bottom = Math.Max(a.Bottom, b.Bottom)
            };
        }

        /// <summary>
        /// 盯盯的视线/悬停：光标无论在岛内还是屏幕任意位置，眼睛都看向它；
        /// 光标进到胶囊/面板内才算 Curious（大小眼）。纯 Win32 + 算术，不碰布局（复用 80ms 看门狗）。
        /// </summary>
        private void UpdatePetHover()
        {
            try
            {
                if (_pet == null || _petHost == null || _petHost.Visibility != Visibility.Visible)
                {
                    if (_pet != null) _pet.SetHovered(false);
                    return;
                }
                bool inside = CursorInsidePill();
                _pet.SetHovered(inside);

                Native.POINT p;
                Native.RECT wr;
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero || !Native.TryGetCursorPos(out p) || !Native.TryGetWindowRect(hwnd, out wr)) return;

                double scale = _dpiScale > 0 ? _dpiScale : 1.0;
                double cursorX = (p.X - wr.Left) / scale;
                double cursorY = (p.Y - wr.Top) / scale;
                double winW = ActualWidth > 0 ? ActualWidth : Width;
                double pillW = _expanded ? Theme.ExpandedWidth : (_pill.ActualWidth > 0 ? _pill.ActualWidth : Theme.CollapsedWidth);
                double petLeft = (winW - pillW) / 2.0 + pillW - 20 - _petW;
                double petTop = Theme.ShadowPad + _petTopMargin;
                // 归一化后夹在 ±3 / -1..1.5：光标再远也只是"望向那个方向"，不会把眼睛拉出脸
                double gx = (cursorX - (petLeft + _petW / 2.0)) / Math.Max(1.0, _petW * 0.58);
                double gy = (cursorY - (petTop + _petH / 2.0)) / Math.Max(1.0, _petH * 1.33);
                gx = Math.Max(-3.0, Math.Min(3.0, gx));
                gy = Math.Max(-1.0, Math.Min(1.5, gy));
                _pet.SetGaze(gx, gy);
            }
            catch (Exception ex) { Log.Error("UpdatePetHover", ex); }
        }

        /// <summary>光标换到了另一块显示器 → 把胶囊重新定位过去（不开新定时器，复用 120ms 看门狗计数）。</summary>
        private void FollowCursorMonitorIfNeeded()
        {
            try
            {
                if (_dragging) return;   // 拖动中不改位置：松手后 EndDrag 会统一重定位
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                IntPtr cursorMonitor = Native.MonitorOfCursor();
                IntPtr windowMonitor = Native.MonitorOf(hwnd);
                if (cursorMonitor == IntPtr.Zero || windowMonitor == IntPtr.Zero) return;
                if (cursorMonitor == windowMonitor) return;
                RepositionToTargetScreen("跟随光标屏");
                Log.Write("岛跟随光标切屏");
            }
            catch (Exception ex) { Log.Error("FollowCursorMonitor", ex); }
        }

        private void SetActivity(bool on)
        {
            // 记下"该不该亮"，实际是否亮由设置里的「底部流光」开关决定：
            // 关掉时直接置 0 并停掉特效定时器（顺便省一点 CPU），重新打开后下一拍立刻恢复。
            _activityWant = on;
            bool effective = on && Theme.Config.ActivityGlow;
            if (!effective) _activityBar.Opacity = 0;
            if (effective == _shimmerOn) return;
            _shimmerOn = effective;
            if (effective)
            {
                _activityBar.Opacity = 0.9;
                _activityShift.X = -Theme.ExpandedWidth;
            }
            UpdateFxTimer();
        }

        private void EnsurePulse(bool on)
        {
            if (on == _pulseOn) return;
            _pulseOn = on;
            if (!on)
            {
                _dotHalo.Opacity = 1;
                foreach (var halo in _panelHost.CurrentHalos) halo.Opacity = 1;
            }
            UpdateFxTimer();
        }

        private void UpdateFxTimer()
        {
            bool need = _pulseOn || _shimmerOn;
            if (need && !_fx.IsEnabled) { _fxClock.Restart(); _fx.Start(); }
            else if (!need && _fx.IsEnabled) { _fx.Stop(); }
        }

        private void FxTick()
        {
            double t = _fxClock.ElapsedSeconds;
            if (_pulseOn)
            {
                double k = 0.34 + 0.66 * (0.5 + 0.5 * Math.Sin(t * 2 * Math.PI / 1.15));
                _dotHalo.Opacity = k;
                foreach (var halo in _panelHost.CurrentHalos) halo.Opacity = k;
            }
            if (_shimmerOn && Theme.Config.ActivityGlow)
            {
                double phase = (t % 1.9) / 1.9;
                _activityShift.X = -Theme.ExpandedWidth + Theme.ExpandedWidth * 2 * phase;
            }
        }

        // ================= 坐标 / DPI =================

        private double DpiScale()
        {
            try
            {
                double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
                return s > 0 ? s : 1.0;
            }
            catch { return 1.0; }
        }

        /// <summary>主屏居中（仅构造期/兜底用；正常定位统一走 RepositionToTargetScreen）。</summary>
        private double CenteredLeft(double widthDip)
        {
            double scale = _dpiScale > 0 ? _dpiScale : 1.0;
            Native.RECT bounds;
            if (Native.TryGetMonitorBounds(Native.PrimaryMonitor(), out bounds) && bounds.Width > 0)
                return Math.Round((bounds.Width / scale - widthDip) / 2.0);
            double screenDip = Native.ScreenWidthPx() / scale;
            if (screenDip <= 0) screenDip = SystemParameters.PrimaryScreenWidth;
            return Math.Round((screenDip - widthDip) / 2.0);
        }

        /// <summary>
        /// 光标是否在胶囊矩形内。纯算术 + Win32，不碰 WPF 布局（PointFromScreen 在定时器里会拉高 CPU）。
        /// 用窗口物理矩形反推胶囊位置：多屏/不同 DPI 下也成立（不依赖 WPF 的 Left/Top 语义）。
        /// </summary>
        private bool CursorInsidePill(double extraDip = 0.0)
        {
            try
            {
                Native.POINT p;
                if (!Native.TryGetCursorPos(out p)) return false;
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                Native.RECT wr;
                if (hwnd == IntPtr.Zero || !Native.TryGetWindowRect(hwnd, out wr)) return false;

                double scale = _dpiScale > 0 ? _dpiScale : 1.0;
                double w = _pill.ActualWidth;
                double h = _pill.ActualHeight;
                if (w <= 0 || h <= 0) return false;

                double windowDipWidth = ActualWidth > 0 ? ActualWidth : Width;
                double leftPx = wr.Left + (windowDipWidth - w) / 2.0 * scale;
                double topPx = wr.Top + Theme.ShadowPad * scale;
                double pad = 2 * scale + extraDip * scale;
                return p.X >= leftPx - pad && p.X <= leftPx + w * scale + pad
                    && p.Y >= topPx - pad && p.Y <= topPx + h * scale + pad;
            }
            catch { return false; }
        }

        // ================= 壳：定位 / 全屏隐藏 / 托盘 =================

        private const int WM_DISPLAYCHANGE = 0x007E;
        private const int WM_DPICHANGED = 0x02E0;

        /// <summary>
        /// 按目标显示器用物理像素重算窗口位置：目标屏顶部居中 + 用户拖出来的偏移（<c>settings.position</c>）。
        /// 窗口尺寸在这里才改（设置/DPI 变化时），日常移动只平移不改尺寸（分层窗口 resize 会露旧表面）。
        ///
        /// 目标屏：<see cref="IslandConfig.FollowCursorScreen"/> ? 光标屏 : 保存的 <c>position.monitor</c>；
        /// 两者都取不到（首次运行 / 那台屏已拔）就回落到窗口当前所在屏（≈主屏）。
        /// **偏移是相对目标屏的 DIP 量**，所以跨不同 DPI 的屏不会跳：中心对准"该屏中心 + 偏移"。
        /// </summary>
        private void RepositionToTargetScreen(string reason)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                // 拖动期间不重定位：跨 DPI 屏拖动会连着来 WM_DPICHANGED，半路重算会打架；
                // 落位后由 EndDrag 统一重算（那时 _dragging 已经置 false）。
                if (_dragging) return;

                IntPtr monitor = IntPtr.Zero;
                if (Theme.Config.FollowCursorScreen) monitor = Native.MonitorOfCursor();
                else
                {
                    var saved = _settings.Position;
                    if (saved != null && !string.IsNullOrEmpty(saved.Monitor)) monitor = Native.MonitorOfDevice(saved.Monitor);
                }
                if (monitor == IntPtr.Zero) monitor = Native.MonitorOf(hwnd);

                Native.RECT bounds;
                if (!Native.TryGetMonitorBounds(monitor, out bounds))
                    bounds = new Native.RECT { Right = Native.ScreenWidthPx(), Bottom = Native.ScreenHeightPx() };

                double scale = Native.MonitorDpiScale(monitor);
                if (scale <= 0) scale = _dpiScale > 0 ? _dpiScale : 1.0;
                _dpiScale = scale;

                int wPx = (int)Math.Round(Theme.WindowWidth * scale);
                int hPx = (int)Math.Round(Theme.WindowHeight * scale);

                var pos = _settings.Position ?? new IslandPosition();
                double ox = pos.OffsetX, oy = pos.OffsetY;
                double beforeX = ox, beforeY = oy;
                bool clamped = ClampPosition(ref ox, ref oy, bounds, scale);

                int leftPx = bounds.Left + (int)Math.Round((bounds.Width - wPx) / 2.0 + ox * scale);
                int topPx = bounds.Top + (int)Math.Round((TopEdgeDip + oy) * scale);

                Native.MoveWindowPx(hwnd, leftPx, topPx, wPx, hPx);

                // 配置里的位置不可达（拔了屏 / 换了分辨率 / 手改成 9999）：夹回来的结果写回配置，下次就自愈了
                if (clamped)
                {
                    pos.OffsetX = Math.Round(ox, 2);
                    pos.OffsetY = Math.Round(oy, 2);
                    _settings.Position = pos;
                    if (!_posDebug) _settings.Save();
                    Log.Write("位置夹回屏内 偏移 " + FormatDip(beforeX, beforeY) + " -> " + FormatDip(ox, oy)
                        + " (屏 " + bounds.Width + "x" + bounds.Height + " scale=" + scale.ToString("F2", CultureInfo.InvariantCulture) + ")");
                }

                if (Environment.GetEnvironmentVariable("ISLAND_DEBUG_LAYOUT") == "1")
                    Log.Write("定位(" + reason + ") monitor=" + bounds.Left + "," + bounds.Top + " " + bounds.Width + "x" + bounds.Height
                        + " scale=" + scale.ToString("F2", CultureInfo.InvariantCulture)
                        + " 屏名=" + (Native.MonitorDeviceName(monitor) ?? "?")
                        + " 偏移=" + FormatDip(ox, oy) + (clamped ? "(夹取 " + FormatDip(beforeX, beforeY) + ")" : "")
                        + " -> " + leftPx + "," + topPx + " " + wPx + "x" + hPx);
            }
            catch (Exception ex) { Log.Error("RepositionToTargetScreen", ex); }
        }

        private static string FormatDip(double x, double y)
        {
            return x.ToString("F1", CultureInfo.InvariantCulture) + "," + y.ToString("F1", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 把偏移夹到"岛（按展开宽度算）完整落在该显示器内"的范围。返回是否真的夹过。
        /// 横向按**展开宽度**而不是胶囊宽度：胶囊比面板窄，只按胶囊夹会让展开面板贴着屏幕边被裁掉。
        /// 竖直按胶囊高度算上下边界（面板更高时也不会把顶边推出屏幕）。
        /// </summary>
        private bool ClampPosition(ref double ox, ref double oy, Native.RECT bounds, double scale)
        {
            if (scale <= 0) scale = 1.0;
            double monW = bounds.Width / scale;
            double monH = bounds.Height / scale;
            bool changed = false;

            // 横向：|offset_x| ≤ (屏宽 - 岛宽) / 2
            double limitX = (monW - Theme.ExpandedWidth) / 2.0;
            if (limitX < 0) limitX = 0;
            if (ox < -limitX) { ox = -limitX; changed = true; }
            else if (ox > limitX) { ox = limitX; changed = true; }

            // 竖直：胶囊顶边 ≥ 屏顶，胶囊底边 ≤ 屏底。
            // offset_y = 0 时胶囊顶边在 (TopGap + ISLAND_TOP) 处，所以下限是它的负值。
            double topGapDip = Theme.TopGap + _debugTopOffsetDip;
            double minOy = -topGapDip;
            double maxOy = monH - Theme.CollapsedHeight - topGapDip;
            if (maxOy < minOy) maxOy = minOy;
            if (oy < minOy) { oy = minOy; changed = true; }
            else if (oy > maxOy) { oy = maxOy; changed = true; }
            return changed;
        }

        /// <summary>拖动中的两个磁吸：靠近屏幕水平中心（≤<see cref="SnapCenterDip"/>）吸到 0；靠近默认贴顶（≤<see cref="SnapTopDip"/>）吸到 0。</summary>
        private static double SnapOffset(double value, double threshold)
        {
            return Math.Abs(value) <= threshold ? 0.0 : value;
        }

        /// <summary>
        /// 窗口矩形（物理像素）里"胶囊中心"所在的显示器。
        /// 松手落位、拖动中的吸附/夹取都用它判定目标屏：按窗口左上角判会在跨屏边界上错一块。
        /// </summary>
        private IntPtr MonitorOfPillCenterPx(int windowLeft, int windowTop, int windowWidth)
        {
            double scale = Theme.WindowWidth > 0 ? windowWidth / Theme.WindowWidth : (_dpiScale > 0 ? _dpiScale : 1.0);
            if (scale <= 0) scale = 1.0;
            double pillH = _expanded ? (_panelTargetHeight > 0 ? _panelTargetHeight : Theme.CollapsedHeight) : Theme.CollapsedHeight;
            int cx = windowLeft + (int)Math.Round(windowWidth / 2.0);
            int cy = windowTop + (int)Math.Round((Theme.ShadowPad + pillH / 2.0) * scale);
            return Native.MonitorOfPoint(cx, cy);
        }

        /// <summary>调试：<c>ISLAND_POS=x,y</c> → 按 DIP 偏移定位（不落盘）。</summary>
        private void ApplyDebugPosition()
        {
            try
            {
                string raw = Environment.GetEnvironmentVariable("ISLAND_POS");
                if (string.IsNullOrWhiteSpace(raw)) return;
                var parts = raw.Split(',');
                if (parts.Length != 2) { Log.Write("ISLAND_POS 格式应为 x,y：" + raw); return; }
                double x, y;
                if (!double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                    || !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out y))
                {
                    Log.Write("ISLAND_POS 解析失败：" + raw);
                    return;
                }
                var pos = new IslandPosition { Monitor = "", OffsetX = x, OffsetY = y };
                pos.Normalize();
                _settings.Position = pos;
                _posDebug = true;   // 不落盘：调试值不该写进用户的 settings.json
                Log.Write("调试定位 ISLAND_POS=" + FormatDip(pos.OffsetX, pos.OffsetY) + "（不落盘）");
            }
            catch (Exception ex) { Log.Error("ApplyDebugPosition", ex); }
        }

        private string DescribeWindowRect()
        {
            try
            {
                Native.RECT r;
                if (!Native.TryGetWindowRect(new WindowInteropHelper(this).Handle, out r)) return "rect=?";
                return "rect=" + r.Left + "," + r.Top + " " + r.Width + "x" + r.Height;
            }
            catch { return "rect=?"; }
        }

        // ================= 拖动改位置（鼠标拖胶囊 / 展开面板 tab 行空白） =================

        /// <summary>
        /// 按下：只记起点，**不立刻拖**（要先区分"点一下"和"拖一下"——点一下仍是原来的切「钉住」）。
        /// 按下点必须合法：收起态 = 整颗胶囊（提示条除外）；展开态 = 只有 tab 行空白。
        /// </summary>
        private void OnPillMouseDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                _dragArmed = false;
                if (_dragging || e.ChangedButton != MouseButton.Left) return;
                // 全屏细线形态不许拖：那是"全屏里贴边的一条"，拖它和 peek/收线抢状态，没实际意义
                if (_thinShown) return;
                bool hit = IsDragSource(e.OriginalSource);
                if (_debugDrag)
                    Log.Write("拖动按下 src=" + (e.OriginalSource == null ? "null" : e.OriginalSource.GetType().Name)
                        + " 可拖=" + hit + " 展开=" + _expanded + " 细线=" + _thinShown);
                if (!hit) return;

                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                Native.POINT p;
                Native.RECT wr;
                if (hwnd == IntPtr.Zero || !Native.TryGetCursorPos(out p) || !Native.TryGetWindowRect(hwnd, out wr)) return;

                _dragDownCursor = p;
                _dragDebugMoves = 0;
                _dragArmed = true;
                // 按下就捕获鼠标：否则用户按下后快速甩出去，第一个 MouseMove 可能已经落在胶囊之外
                // （透明分层窗口的空白区是点穿的，收不到那条消息，拖动就永远起不来）。
                // 只有确认过"按的是拖动把手"才会走到这里，所以不会抢 tab / 页面控件的点击。
                try { _pill.CaptureMouse(); } catch (Exception ex) { Log.Error("拖动按下捕获", ex); }
                // 注意：这里**不设 e.Handled**。没拖动时事件要继续下发（tab 切页、页面内按钮/滚动都靠它）。
            }
            catch (Exception ex) { Log.Error("OnPillMouseDown", ex); }
        }

        /// <summary>
        /// 拖动判定的"按下点"是否合法。收起态整颗胶囊都能拖（微信/无线提示条除外：点它是打开微信）；
        /// 展开态只认 tab 行那一整条空白（<see cref="PanelHost.IsDragHit"/>），
        /// 页面内容区（列表/按钮/卡片/滚动条）一律不启动拖动——不然拖滚动条会变成拖窗口。
        /// </summary>
        private bool IsDragSource(object source)
        {
            var dep = source as DependencyObject;
            if (dep == null) return false;
            if (_expanded) return _panelHost != null && _panelHost.IsDragHit(dep);
            return !IsInside(dep, _noticeHost);
        }

        private static bool IsInside(DependencyObject node, DependencyObject ancestor)
        {
            while (node != null)
            {
                if (ReferenceEquals(node, ancestor)) return true;
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }

        /// <summary>
        /// 移动：超过系统拖动阈值才真正开始拖（阈值以下是"点一下"，交回原来的点击逻辑）。
        /// 拖动锚点在**越过阈值这一刻**取（当时的窗口矩形 + 光标），不按下时取：
        /// 按下那一下如果被 UI 线程挤晚了几百毫秒，按"按下时的光标"算会让岛先跳一下；按锚点算则只是晚一拍开始。
        /// </summary>
        private void OnPillMouseMove(object sender, MouseEventArgs e)
        {
            try
            {
                if (_debugDrag && _dragDebugMoves < 20)
                {
                    _dragDebugMoves++;
                    Native.POINT q;
                    Native.TryGetCursorPos(out q);
                    Log.Write("移动事件 #" + _dragDebugMoves + " 光标=" + q.X + "," + q.Y
                        + " 待拖=" + _dragArmed + " 左键=" + e.LeftButton);
                }
                if (!_dragArmed) return;
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    if (_debugDrag) Log.Write("拖动移动：左键已抬起，取消待拖");
                    _dragArmed = false;
                    return;
                }

                Native.POINT p;
                if (!Native.TryGetCursorPos(out p)) return;

                if (!_dragging)
                {
                    int dx = p.X - _dragDownCursor.X;
                    int dy = p.Y - _dragDownCursor.Y;
                    if (Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance
                        && Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance) return;

                    // 锚点：此刻的窗口矩形与光标（此时岛还没动过）
                    IntPtr hwnd0 = new WindowInteropHelper(this).Handle;
                    Native.RECT wr0;
                    if (hwnd0 == IntPtr.Zero || !Native.TryGetWindowRect(hwnd0, out wr0))
                    {
                        _dragArmed = false;
                        return;
                    }
                    _dragStartCursor = p;
                    _dragStartRect = wr0;
                    _dragLastLeft = int.MinValue;
                    _dragLastTop = int.MinValue;

                    _dragging = true;          // 三条禁令从这里生效（见字段声明处注释）
                    _outsideTicks = 0;
                    _wheelBandActive = false;
                    _dragPrevCursor = _pill.Cursor;
                    _pill.Cursor = Cursors.SizeAll;
                    try { _pill.CaptureMouse(); } catch (Exception ex) { Log.Error("拖动捕获", ex); }
                    Log.Write("拖动开始 " + DescribeWindowRect());
                }
                DragTo(p);
            }
            catch (Exception ex) { Log.Error("OnPillMouseMove", ex); }
        }

        /// <summary>
        /// 拖动中：用"起手窗口矩形 + 光标位移"直接算新位置（不累加自身增量，避免越拖越偏），
        /// 换算成"相对目标屏中心 / 默认贴顶"的 DIP 偏移 → 磁吸 → 夹取 → 再折回物理像素平移。
        /// 全程只用 <see cref="Native.MoveWindowPx"/>（SetWindowPos + SWP_NOACTIVATE），宽高沿用当前窗口矩形，不按 Theme 重算。
        /// </summary>
        private void DragTo(Native.POINT cursor)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int wPx = _dragStartRect.Width;
                int hPx = _dragStartRect.Height;
                int left = _dragStartRect.Left + (cursor.X - _dragStartCursor.X);
                int top = _dragStartRect.Top + (cursor.Y - _dragStartCursor.Y);

                IntPtr monitor = MonitorOfPillCenterPx(left, top, wPx);
                Native.RECT bounds;
                if (!Native.TryGetMonitorBounds(monitor, out bounds)) bounds = _dragStartRect;
                double scale = Native.MonitorDpiScale(monitor);
                if (scale <= 0) scale = _dpiScale > 0 ? _dpiScale : 1.0;

                double ox = (left - (bounds.Left + (bounds.Width - wPx) / 2.0)) / scale;
                double oy = (top - bounds.Top) / scale - TopEdgeDip;
                ox = SnapOffset(ox, SnapCenterDip);
                oy = SnapOffset(oy, SnapTopDip);
                ClampPosition(ref ox, ref oy, bounds, scale);

                int newLeft = bounds.Left + (int)Math.Round((bounds.Width - wPx) / 2.0 + ox * scale);
                int newTop = bounds.Top + (int)Math.Round((TopEdgeDip + oy) * scale);
                if (newLeft == _dragLastLeft && newTop == _dragLastTop) return;
                _dragLastLeft = newLeft;
                _dragLastTop = newTop;
                Native.MoveWindowPx(hwnd, newLeft, newTop, wPx, hPx);
            }
            catch (Exception ex) { Log.Error("DragTo", ex); }
        }

        /// <summary>松手：拖动结束吃掉这一次 MouseUp（不能当成"点一下切钉住"）；没拖动就交回原来的点击逻辑。</summary>
        private void OnPillMouseUp(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (_dragging)
                {
                    e.Handled = true;
                    EndDrag(true);
                    return;
                }
                if (_dragArmed)
                {
                    _dragArmed = false;
                    try { if (_pill.IsMouseCaptured) _pill.ReleaseMouseCapture(); } catch { }
                }
            }
            catch (Exception ex) { Log.Error("OnPillMouseUp", ex); }
        }

        /// <summary>
        /// 结束拖动。**只在这里落盘**（拖动过程中不写盘）：
        /// 按胶囊中心判定落在哪块屏 → 按该屏 DPI 反算 DIP 偏移 → 磁吸 → 夹取 → 写 settings → 统一重定位。
        /// 重定位让 _dpiScale / 像素尺寸 / 目标屏重新对齐（别在这儿自己算终值）。
        /// </summary>
        private void EndDrag(bool land)
        {
            _dragging = false;
            _dragArmed = false;
            try { if (_pill.IsMouseCaptured) _pill.ReleaseMouseCapture(); } catch { }
            try { _pill.Cursor = _dragPrevCursor; } catch { }

            if (land)
            {
                try
                {
                    Native.RECT wr;
                    IntPtr hwnd = new WindowInteropHelper(this).Handle;
                    if (hwnd != IntPtr.Zero && Native.TryGetWindowRect(hwnd, out wr))
                    {
                        var pos = ComputePositionFromWindowRect(wr);
                        _settings.Position = pos;
                        if (!_posDebug) _settings.Save();
                        Log.Write("定位(拖动落位) monitor=" + pos.Monitor + " 偏移=" + FormatDip(pos.OffsetX, pos.OffsetY)
                            + " 落点=" + wr.Left + "," + wr.Top + " " + wr.Width + "x" + wr.Height);
                    }
                }
                catch (Exception ex) { Log.Error("EndDrag.落盘", ex); }
            }
            // 落位后统一重算：目标屏、DPI、像素尺寸、宽高对齐一次完成
            RepositionToTargetScreen("拖动落位");
        }

        /// <summary>
        /// 从"当前窗口矩形"反算"相对偏移"（物理像素 → DIP）。落位与自愈校验共用。
        /// 居中量口径：offset_x = 胶囊中心 - 屏水平中心；offset_y = 窗口顶边 - 默认贴顶位置。
        /// </summary>
        private IslandPosition ComputePositionFromWindowRect(Native.RECT wr)
        {
            IntPtr monitor = MonitorOfPillCenterPx(wr.Left, wr.Top, wr.Width);
            Native.RECT bounds;
            if (!Native.TryGetMonitorBounds(monitor, out bounds))
                bounds = new Native.RECT { Right = Native.ScreenWidthPx(), Bottom = Native.ScreenHeightPx() };
            double scale = Native.MonitorDpiScale(monitor);
            if (scale <= 0) scale = _dpiScale > 0 ? _dpiScale : 1.0;

            var pos = new IslandPosition { Monitor = Native.MonitorDeviceName(monitor) ?? "" };
            // 窗口横向居中 = 胶囊中心横向居中，所以用窗口中心反算是精确的（和"胶囊在窗口内水平居中"这套换算一致）
            pos.OffsetX = SnapOffset((wr.Left - (bounds.Left + (bounds.Width - wr.Width) / 2.0)) / scale, SnapCenterDip);
            pos.OffsetY = SnapOffset((wr.Top - bounds.Top) / scale - TopEdgeDip, SnapTopDip);

            double ox = pos.OffsetX, oy = pos.OffsetY;
            ClampPosition(ref ox, ref oy, bounds, scale);
            pos.OffsetX = Math.Round(ox, 2);
            pos.OffsetY = Math.Round(oy, 2);
            pos.Normalize();
            return pos;
        }

        /// <summary>
        /// 回到顶部居中（托盘「回到顶部居中」与设置「重置到顶部居中」共用）：
        /// 清空位置（monitor 置空 = 不指定屏、偏移归零）→ 落盘 → 重定位。
        /// **不要**在这里动 <see cref="Theme.Config"/>：位置不是外观参数，「恢复默认」也不清它。
        /// </summary>
        private void ResetPosition(string reason)
        {
            try
            {
                _settings.Position = new IslandPosition();
                _posDebug = false;
                _settings.Save();
                RepositionToTargetScreen(reason);
                Log.Write("位置已复位(" + reason + ")：回到顶部居中");
            }
            catch (Exception ex) { Log.Error("ResetPosition", ex); }
        }

        /// <summary>
        /// 调试：<c>ISLAND_TEST_RESET_POS=1</c>（或毫秒数）启动后延迟调用「回到顶部居中」，
        /// 走的是托盘/设置共用那条 <see cref="ResetPosition"/>，用于自动验收（GUI 点不到菜单时用）。
        /// </summary>
        private void StartResetPositionDebug()
        {
            try
            {
                string raw = Environment.GetEnvironmentVariable("ISLAND_TEST_RESET_POS");
                if (string.IsNullOrWhiteSpace(raw) || raw == "0") return;
                int delay = 3000;
                int parsed;
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed > 200) delay = parsed;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delay) };
                timer.Tick += (s, e) => { timer.Stop(); ResetPosition("调试复位"); };
                timer.Start();
                Log.Write("调试复位：将 " + delay + "ms 后回到顶部居中");
            }
            catch (Exception ex) { Log.Error("StartResetPositionDebug", ex); }
        }

        private void InstallShellHook()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                _hwndSource = HwndSource.FromHwnd(hwnd);
                if (_hwndSource != null) _hwndSource.AddHook(ShellHook);
                _wechatShellMsg = WeChatNative.ShellHookMessage();
            }
            catch (Exception ex) { Log.Error("InstallShellHook", ex); }
        }

        /// <summary>显示器/DPI 变化（插拔屏、改分辨率、把岛拖到另一块屏后的缩放变化）。</summary>
        private IntPtr ShellHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_CLIPBOARDUPDATE)
            {
                // 剪贴板可能正被别的程序占着：延后到消息处理完再读，失败就算了（下次复制还会来）
                Dispatcher.BeginInvoke(new Action(CaptureClipboard), DispatcherPriority.Background);
                return IntPtr.Zero;
            }
            if (_wechatShellMsg != 0 && msg == _wechatShellMsg)
            {
                // shell hook：任务栏闪烁（HSHELL_FLASH）等；微信来消息时会闪自己的窗口
                try { _wechatWatcher.OnShellHook(wParam.ToInt32(), lParam); }
                catch (Exception ex) { Log.Error("微信 shell hook", ex); }
                return IntPtr.Zero;
            }
            if (msg == WM_DPICHANGED || msg == WM_DISPLAYCHANGE)
            {
                int captured = msg;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        Log.Write("屏幕几何变化 0x" + captured.ToString("X"));
                        if (_dragging)
                        {
                            // 拖动中跨到不同 DPI 的屏会连着来 WM_DPICHANGED：这里不动尺寸/位置，落位后统一重算。
                            // （半路各自处理会和鼠标位移打架，表现为岛在手指下面跳）
                            Log.Write("屏幕几何变化：拖动中，留到落位再算");
                            return;
                        }
                        _pill.Visibility = Visibility.Hidden;
                        RepositionToTargetScreen("屏幕变化");
                        double w = _expanded ? Theme.ExpandedWidth : Theme.CollapsedWidth;
                        double h = _expanded ? (_panelTargetHeight > 0 ? _panelTargetHeight : _panelHost.TotalHeight) : Theme.CollapsedHeight;
                        _animator.SetState(w, h, _expanded ? Theme.CornerExpanded : Theme.CornerCollapsed, 0, false);
                        _pill.Visibility = Visibility.Visible;
                        Native.ReassertTopmost(this);
                    }
                    catch (Exception ex) { Log.Error("ShellGeometry", ex); }
                }), DispatcherPriority.Background);
            }
            return IntPtr.Zero;
        }

        private void InitShell()
        {
            try
            {
                if (Environment.GetEnvironmentVariable("ISLAND_TEST_FULLSCREEN") == "1")
                {
                    RunFullscreenTest();
                }
                else
                {
                    EnsureFullscreenWatcher();
                }
                if (Environment.GetEnvironmentVariable("ISLAND_TRAY_DIAG") == "1") Log.Write("托盘探针(Loaded) " + TrayIcon.ProbeOnce("Loaded"));
                ApplyTray();
            }
            catch (Exception ex) { Log.Error("InitShell", ex); }
        }

        private void EnsureFullscreenWatcher()
        {
            if (Environment.GetEnvironmentVariable("ISLAND_TEST_FULLSCREEN") == "1") return;
            if (_fullscreen == null)
            {
                _fullscreen = new FullscreenWatcher(() => new WindowInteropHelper(this).Handle);
                _fullscreen.Changed += ApplyFullscreenState;
            }
            if (FullscreenRulesActive()) _fullscreen.Start();
            else _fullscreen.Stop();
        }

        /// <summary>全屏隐藏任一规则生效（通用开关开着，或名单非空）。</summary>
        private static bool FullscreenRulesActive()
        {
            var cfg = Theme.Config;
            return cfg.HideOnFullscreen || (cfg.FullscreenApps != null && cfg.FullscreenApps.Count > 0);
        }

        private void ApplyFullscreenState(bool fullscreen)
        {
            // 调试：ISLAND_NO_FULLSCREEN=1 时忽略全屏（截图/验收时前台恰好是最大化应用也能看到岛）
            if (fullscreen && Environment.GetEnvironmentVariable("ISLAND_NO_FULLSCREEN") == "1") fullscreen = false;
            _fullscreenHidden = fullscreen;
            if (!fullscreen) _forceShowInFullscreen = false;
            ApplyShellVisibility(fullscreen ? "进入全屏" : "退出全屏");
        }

        /// <summary>
        /// 全屏细线形态：窗口保持可见，胶囊压成 ThinHeight 的细线、内容和阴影隐藏。
        /// 悬停细线会展开面板（可看任务、拖文件进置物架）；收起后回到细线。
        /// 幂等：状态不变直接返回。
        /// </summary>
        private void SetThinMode(bool thin, string reason)
        {
            _thin = thin;
            if (!thin) ClearPeek();
            ApplyThinVisuals(reason);
        }

        /// <summary>按 _thin 与 _peek 决定当前视觉：细线 或 常规胶囊。幂等。</summary>
        private void ApplyThinVisuals(string reason)
        {
            bool showThin = _thin && !_peek;
            if (showThin != _thinShown)
            {
                FinishStartupAnimation();   // 启动动画没播完就进/出细线：先收尾，避免小点和细线互相打架
                _thinShown = showThin;
                if (showThin)
                {
                    AbortCompletionFlash();
                    if (_expanded) { _pinned = false; SetExpanded(false); }   // SetExpanded 会按 _thinShown 收成细线
                    _animator.SetState(ThinWidth, ThinHeight, ThinHeight / 2.0, Theme.Anim(160), true, 0.0);
                    IslandAnimator.Fade(_collapsedLayer, 0, Theme.Anim(90), 0);
                    _collapsedLayer.IsHitTestVisible = false;
                    Log.Write("岛收成细线（" + reason + "）");
                }
                else
                {
                    // 提示条期间收起层内容被隐藏过（_collapsedStack/_perfCapsule），淡入前先恢复，
                    // 否则从细线回到胶囊时会是一颗空白胶囊。此刻层还是 Opacity=0，不会闪。
                    UpdateCollapsedContent(false);
                    _animator.SetState(Theme.CollapsedWidth, Theme.CollapsedHeight, Theme.CornerCollapsed, Theme.Anim(160), true, 1.0);
                    IslandAnimator.Fade(_collapsedLayer, 1, Theme.Anim(100), Theme.Anim(40));
                    _collapsedLayer.IsHitTestVisible = true;
                    Log.Write("岛恢复常规胶囊（" + reason + "）");
                }
            }
            // 细线固定描边；普通胶囊（含事件弹出）恢复状态色——但微信提示期间保持绿边
            UiKit.SetBorder(_pill, showThin
                ? Theme.StrokeBrush
                : CollapsedBorder(_lastSnapshot, AgentVisual.PickFocus(_lastSnapshot)));
            UpdatePetVisibility();
            UpdatePerfCapsuleSampling();
            Native.ReassertTopmost(this);
        }

        /// <summary>
        /// 细线隐藏时，后台提问 / 需要审批 / 任务完成 / 提示条会临时弹出胶囊。
        /// 停留 PeekSeconds 秒后仍在全屏界面（没有展开、光标不在岛上）就缩回细线；新事件会重新计时。
        /// <paramref name="holdForNotice"/> = 提示条专用：**不按 PeekSeconds 计时**，由提示队列撑住，
        /// 提示结束（<see cref="EndNotice"/>）立刻缩回细线——否则提示 4.5s 结束、弹出还要停 5s，
        /// 中间会露出半秒"普通胶囊"（曾出现的回归）。
        /// </summary>
        private void PeekCapsule(string reason, bool completionOnly = false, bool holdForNotice = false)
        {
            if (!Theme.Config.PeekOnEvents) return;
            if (!_thin || _userHidden || !IsVisible || _expanded) return;
            _peek = true;
            // 完成弹出：只留给完成对勾动画（约 1.7 秒），不切到性能胶囊，随后立即缩回
            _peekCompletion = completionOnly;
            _peekByNotice = holdForNotice;
            if (_peekTimer == null)
            {
                _peekTimer = new DispatcherTimer();
                _peekTimer.Tick += (s, e) => OnPeekTick();
            }
            _peekTimer.Stop();
            if (!holdForNotice)
            {
                _peekTimer.Interval = TimeSpan.FromSeconds(completionOnly ? 2.0 : Theme.Config.PeekSeconds);
                _peekTimer.Start();
            }
            ApplyThinVisuals("事件弹出：" + reason);
        }

        private void OnPeekTick()
        {
            if (!_peek || !_thin) { ClearPeek(); return; }
            // 用户正在看 / 光标在岛上：先不缩回，1 秒后再查
            if (_expanded || CursorInsidePill())
            {
                _peekTimer.Interval = TimeSpan.FromSeconds(1);
                return;
            }
            ClearPeek();
            ApplyThinVisuals("弹出结束，缩回细线");
        }

        private void ClearPeek()
        {
            _peek = false;
            _peekCompletion = false;
            _peekByNotice = false;
            if (_peekTimer != null) _peekTimer.Stop();
        }

        /// <summary>
        /// 岛窗口显隐的唯一入口：托盘手动隐藏（整窗 Hide）+ 全屏自动隐藏（细线形态，可被"全屏期间仍要看"覆盖）。
        /// 只做 Hide/Show，绝不在显隐时改窗口尺寸。
        /// </summary>
        private void ApplyShellVisibility(string reason)
        {
            try
            {
                if (!IsLoaded) return;
                bool thin = !_userHidden && _fullscreenHidden && !_forceShowInFullscreen;

                // 托盘手动隐藏：整窗 Hide（与以前一致）
                if (_userHidden)
                {
                    if (!IsVisible) return;
                    AbortCompletionFlash();
                    _thin = false;
                    _thinShown = false;
                    ClearPeek();
                    if (_expanded) { _pinned = false; SetExpanded(false); }
                    Hide();
                    UpdatePerfCapsuleSampling();
                    UpdatePetVisibility();
                    Log.Write("岛隐藏（" + reason + "）");
                    return;
                }

                // 全屏隐藏：不再 Hide，窗口保持可见，只把胶囊压成细线（细线形态仍需可展开、可拖文件）
                if (!IsVisible)
                {
                    Show();
                    RepositionToTargetScreen("恢复显示");
                    Native.ReassertTopmost(this);
                    Log.Write("岛显示（" + reason + "）");
                }
                SetThinMode(thin, reason);
            }
            catch (Exception ex) { Log.Error("ApplyShellVisibility", ex); }
        }

        private void ApplyTray()
        {
            try
            {
                bool want = Theme.Config.TrayIcon && Environment.GetEnvironmentVariable("ISLAND_NO_TRAY") != "1";
                if (want && _tray == null && IsLoaded)
                {
                    _tray = new TrayIcon(TrayStateNow, OnTrayCommand, () => new WindowInteropHelper(this).Handle);
                    _tray.SetTooltip(_trayTooltip);
                    Log.Write("托盘图标初始化 added=" + _tray.Added);
                }
                else if (!want && _tray != null)
                {
                    _tray.Dispose();
                    _tray = null;
                    Log.Write("托盘图标已关闭");
                }
            }
            catch (Exception ex) { Log.Error("ApplyTray", ex); }
        }

        private TrayState TrayStateNow()
        {
            return new TrayState
            {
                WindowVisible = IsVisible,
                AutoStart = IsAutoStartEnabled(),
                Tooltip = _trayTooltip
            };
        }

        private void OnTrayCommand(string command)
        {
            try
            {
                switch (command)
                {
                    case "toggle":
                        // 细线形态下点托盘 = 把完整岛显示出来（不是隐藏）
                        if (_thinShown) { _forceShowInFullscreen = true; }
                        else if (IsVisible) _userHidden = true;
                        else { _userHidden = false; _forceShowInFullscreen = _fullscreenHidden; }
                        ApplyShellVisibility("托盘切换");
                        break;
                    case "settings":
                        if (!IsVisible) { _userHidden = false; _forceShowInFullscreen = _fullscreenHidden; ApplyShellVisibility("托盘打开设置"); }
                        OpenSettings();
                        break;
                    case "autostart":
                        SetAutoStart(!IsAutoStartEnabled());
                        break;
                    case "bridge":
                        StartBridge();
                        break;
                    case "recenter":
                        ResetPosition("托盘复位");
                        break;
                    case "exit":
                        Close();
                        break;
                }
            }
            catch (Exception ex) { Log.Error("OnTrayCommand", ex); }
        }

        // ================= 设置 =================

        private void OpenSettings()
        {
            try
            {
                if (_settingsWindow != null)
                {
                    _settingsWindow.Activate();
                    return;
                }
                _settingsWindow = new SettingsWindow(_settings, ApplySettings, ReloadLocalDataAfterImport,
                    () => ResetPosition("设置复位"));
                _settingsWindow.Closed += (s, e) => { Log.Write("设置窗口已关闭"); _settingsWindow = null; };
                _settingsWindow.Show();
                _settingsWindow.Activate();
                Log.Write("设置窗口已打开 " + _settingsWindow.Left + "," + _settingsWindow.Top + " " + _settingsWindow.ActualWidth + "x" + _settingsWindow.ActualHeight);
                // 抓到真实窗口矩形（WPF 的 Left/Top 是 DIP，排查"打开了但看不见"要看物理像素和可见性）
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (_settingsWindow == null) return;
                        var hwnd = new WindowInteropHelper(_settingsWindow).Handle;
                        Native.RECT r = default(Native.RECT);
                        bool ok = hwnd != IntPtr.Zero && Native.TryGetWindowRect(hwnd, out r);
                        Log.Write("设置窗口实况 hwnd=" + hwnd + " 可见=" + _settingsWindow.IsVisible
                            + " 激活=" + _settingsWindow.IsActive + " 状态=" + _settingsWindow.WindowState
                            + " 物理矩形=" + (ok ? r.Left + "," + r.Top + " " + r.Width + "x" + r.Height : "取不到"));
                    }
                    catch (Exception ex) { Log.Error("OpenSettings.Probe", ex); }
                }), DispatcherPriority.Background);
            }
            catch (Exception ex) { Log.Error("OpenSettings", ex); }
        }

        /// <summary>
        /// 导入配置后调用：置物架 / 剪贴板从新的 settings 里重读（它们的 Items 是各自持有的），
        /// 否则设置里已经换了数据、界面却还显示导入前的内容。
        /// </summary>
        private void ReloadLocalDataAfterImport()
        {
            try
            {
                _shelf.Reload();
                _clipboard.Reload();
                Log.Write("导入后重读本地数据: 置物架 " + _shelf.Items.Count + " 项 · 剪贴板 " + _clipboard.Items.Count + " 条");
            }
            catch (Exception ex) { Log.Error("IslandWindow.ReloadLocalDataAfterImport", ex); }
        }

        /// <summary>颜色设置变化后，把新画笔重新贴到壳上的控件（胶囊底/描边/收起态文字）。页面颜色靠 _panelHost.Rebuild() 重建。</summary>
        private void ApplyPaletteToShell()
        {
            try
            {
                _pill.Background = Theme.FillBrush;
                _pill.BorderBrush = Theme.StrokeBrush;
                _collapsedText.Foreground = Theme.TextPrimaryBrush;
                _collapsedExtra.Foreground = Theme.TextMetaBrush;
            }
            catch (Exception ex) { Log.Error("ApplyPaletteToShell", ex); }
        }


        /// <summary>
        /// 设置变更后重建界面：页面按新宽度/字号重建，窗口尺寸重算，胶囊回到对应状态。
        /// 窗口 resize 会露旧表面，所以先把胶囊藏起来再改尺寸，避免闪一帧黑块。
        /// </summary>
        public void ApplySettings()
        {
            try
            {
                Theme.Config.Normalize();
                Theme.Config.Normalize();
                FinishStartupAnimation();
                _wheelAccum = 0;
                _wheelBandActive = false;   // 页面是按新尺寸重建的，旧面板余温不再成立
                Theme.RebuildPalette();
                ApplyPaletteToShell();
                _pill.Opacity = Theme.PanelOpacity;          // 面板不透明度（不要动 Window.Opacity）
                SetActivity(_activityWant);                  // 流光彩蛋开关：关掉时这里会把它归零并停表

                // 微信监听：总开关/内容开关立即生效（关掉后不再监听，消息页显示"已关闭"）
                if (_wechatWatcher != null)
                {
                    _wechatWatcher.Enabled = Theme.Config.WeChatNotify;
                    _wechatWatcher.ContentEnabled = Theme.Config.WeChatShowContent;
                }
                if (_wechat != null) _wechat.Touch();

                _pill.Visibility = Visibility.Hidden;
                _panelHost.Rebuild();
                RefreshWeChatBadge();       // tab 刚重建，角标要重新贴
                _collapsedText.FontSize = Theme.FontPill;
                _collapsedExtra.FontSize = Theme.FontPillMeta;
                LayoutPet();
                _perfCapsule.Rebuild(_petSpace);
                Width = Theme.WindowWidth;
                Height = Theme.WindowHeight;
                // 拖动期间不重定位（跨 DPI 会打架）：位置按当前保存值走，松手后 EndDrag 再统一对齐
                if (!_dragging) RepositionToTargetScreen("设置变更");

                if (!Theme.Config.IdleMinimal) _minimal = false;
                UpdateCollapsedContent(false);
                if (_expanded)
                {
                    _sheen.Opacity = 1;
                    _panelTargetHeight = _panelHost.TotalHeight;
                    _animator.SetState(Theme.ExpandedWidth, _panelTargetHeight, Theme.CornerExpanded, 0, false);
                }
                else
                {
                    _sheen.Opacity = 1;
                    _collapsedLayer.Opacity = 1;
                    _collapsedLayer.IsHitTestVisible = true;
                    _animator.SetState(Theme.CollapsedWidth, Theme.CollapsedHeight, Theme.CornerCollapsed, 0, false, 1.0);
                }
                UpdatePerfCapsuleSampling();
                _pill.Visibility = Visibility.Visible;

                // 壳行为开关（托盘图标 / 全屏隐藏 / 跟随光标屏）
                EnsureFullscreenWatcher();
                if (Environment.GetEnvironmentVariable("ISLAND_TRAY_DIAG") == "1") Log.Write("托盘探针(Loaded) " + TrayIcon.ProbeOnce("Loaded"));
                ApplyTray();
                if (!FullscreenRulesActive()) { _fullscreenHidden = false; _forceShowInFullscreen = false; }
                ApplyShellVisibility("设置变更");

                if (_lastSnapshot != null)
                {
                    if (_expanded) _panelHost.Update(_lastSnapshot);
                    Render(_lastSnapshot);
                }
                Native.ReassertTopmost(this);
                Log.Write("应用设置 " + Theme.ExpandedWidth + "x · 行数 " + Theme.MaxRows + " · 字号 " + Theme.Config.FontScale
                    + " · 跟随屏=" + Theme.Config.FollowCursorScreen
                    + " · 全屏隐藏=" + Theme.Config.HideOnFullscreen
                    + " · 全屏名单=" + (Theme.Config.FullscreenApps == null ? 0 : Theme.Config.FullscreenApps.Count)
                    + " · 托盘=" + Theme.Config.TrayIcon);

                // 页面是按新尺寸/字号重建的，阴影位图尺寸也变了：等拖滑块停下来再预热一次
                SchedulePrewarm(400);
            }
            catch (Exception ex) { Log.Error("ApplySettings", ex); }
        }

        // ================= 右键菜单 =================

        private void ShowMenu(MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            menu.Items.Add(MenuItem("设置…", OpenSettings));
            menu.Items.Add(BooleanItem("开机自启", IsAutoStartEnabled(), SetAutoStart));
            menu.Items.Add(MenuItem("启动桥接", StartBridge));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("退出", Close));
            menu.PlacementTarget = _pill;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private static MenuItem MenuItem(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (s, e) => action();
            return item;
        }

        private static MenuItem BooleanItem(string header, bool isChecked, Action<bool> onChanged)
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = isChecked };
            item.Click += (s, e) => onChanged(item.IsChecked);
            return item;
        }

        // ================= 拖放 → 置物架 =================

        private static bool HasDroppedFiles(DragEventArgs e)
        {
            try { return e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop); }
            catch { return false; }
        }

        private static int FileDropCount(DragEventArgs e)
        {
            try
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                return paths == null ? 0 : paths.Length;
            }
            catch { return -1; }
        }

        /// <summary>
        /// 正在"从置物架把文件拖出去"时，拖拽源就是我们自己；拖过岛窗口时不能被当成"拖入"。
        /// </summary>
        private bool IsShelfDragOut(DragEventArgs e)
        {
            if (_shelf == null || !_shelf.DragOutActive) return false;
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return true;
        }

        /// <summary>
        /// 文件拖到岛上：立刻展开面板并切到置物架页，页面显示"松手放进置物架"的虚线遮罩。
        /// 只接受 CF_HDROP（资源管理器/桌面拖来的文件、文件夹、快捷方式都算）。
        /// </summary>
        private void OnFileDragEnter(object sender, DragEventArgs e)
        {
            if (IsShelfDragOut(e)) return;
            if (!HasDroppedFiles(e)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            try
            {
                Log.Write("拖拽进入窗口 files=" + FileDropCount(e));
                _shelf.SetDragActive(true);
                if (!_expanded) SetExpanded(true);
                if (_panelHost.CurrentId != "shelf") _panelHost.SwitchTo("shelf", true);
            }
            catch (Exception ex) { Log.Error("OnFileDragEnter", ex); }
        }

        private void OnFileDragOver(object sender, DragEventArgs e)
        {
            if (IsShelfDragOut(e)) return;
            if (!HasDroppedFiles(e)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }

        private void OnFileDragLeave(object sender, DragEventArgs e)
        {
            try { _shelf.SetDragActive(false); }
            catch (Exception ex) { Log.Error("OnFileDragLeave", ex); }
        }

        private void OnFileDrop(object sender, DragEventArgs e)
        {
            if (IsShelfDragOut(e)) return;
            try
            {
                _shelf.SetDragActive(false);
                if (HasDroppedFiles(e))
                {
                    var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (paths != null && paths.Length > 0)
                    {
                        int added = _shelf.AddPaths(paths);
                        Log.Write("拖入置物架 " + added + "/" + paths.Length + " 个: " + string.Join(" | ", paths));
                    }
                }
            }
            catch (Exception ex) { Log.Error("OnFileDrop", ex); }
            e.Handled = true;
        }

        // ================= 剪贴板历史 =================

        /// <summary>在岛窗口上挂系统剪贴板监听（AddClipboardFormatListener），变化由 ShellHook 转进来。</summary>
        private void InitClipboardListener()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                if (_clipWatcher == null) _clipWatcher = new ClipboardWatcher(hwnd);
                Log.Write("剪贴板监听已挂上 记录=" + Theme.Config.ClipboardHistory);
            }
            catch (Exception ex) { Log.Error("InitClipboardListener", ex); }
        }

        private void CaptureClipboard()
        {
            try
            {
                if (!Theme.Config.ClipboardHistory) return;
                string text = ClipboardWatcher.ReadText();
                if (text != null) _clipboard.Push(text);
            }
            catch (Exception ex) { Log.Error("CaptureClipboard", ex); }
        }

        // ---------- 开机自启 ----------
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "WindowsIsland";

        private static string ExePath()
        {
            try { return System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName; }
            catch { return null; }
        }

        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                    return key != null && key.GetValue(RunValueName) != null;
            }
            catch { return false; }
        }

        private void SetAutoStart(bool on)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (on && ExePath() != null) key.SetValue(RunValueName, "\"" + ExePath() + "\"");
                    else key.DeleteValue(RunValueName, false);
                }
                Log.Write("开机自启=" + on);
            }
            catch (Exception ex) { Log.Error("SetAutoStart", ex); }
        }

        /// <summary>
        /// 找到要启动的桥接脚本：
        /// 1) 环境变量 ISLAND_BRIDGE_DIR（目录，或直接指向 .mjs 脚本）；
        /// 2) %LOCALAPPDATA%\WindowsIsland\bridge\bridge.mjs；
        /// 3) 程序目录下的 bridge\bridge.mjs（便携部署把桥接放在 exe 旁边）；
        /// 4) 从仓库的 bin\Release\net10.0-windows 运行时，仓库根目录 bridge\bridge.mjs。
        /// 找不到返回 null（调用方只记日志，不弹窗）。
        /// </summary>
        private static string ResolveBridgeScript()
        {
            string env = Environment.GetEnvironmentVariable("ISLAND_BRIDGE_DIR");
            if (!string.IsNullOrWhiteSpace(env))
            {
                string raw = Environment.ExpandEnvironmentVariables(env.Trim().Trim('"'));
                try
                {
                    if (System.IO.File.Exists(raw)) return System.IO.Path.GetFullPath(raw);
                    string fromDir = System.IO.Path.Combine(raw, BridgeScriptName);
                    if (System.IO.File.Exists(fromDir)) return System.IO.Path.GetFullPath(fromDir);
                }
                catch (Exception ex) { Log.Error("ResolveBridgeScript(env)", ex); }
                return null;
            }

            var candidates = new List<string>();
            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(local))
                    candidates.Add(System.IO.Path.Combine(local, "WindowsIsland", "bridge", BridgeScriptName));
            }
            catch { }
            try
            {
                string appDir = AppContext.BaseDirectory;
                candidates.Add(System.IO.Path.Combine(appDir, "bridge", BridgeScriptName));
                candidates.Add(System.IO.Path.GetFullPath(
                    System.IO.Path.Combine(appDir, "..", "..", "..", "bridge", BridgeScriptName)));
            }
            catch { }
            foreach (string candidate in candidates)
            {
                try { if (System.IO.File.Exists(candidate)) return System.IO.Path.GetFullPath(candidate); }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// 启动用户自己的桥接（右键菜单 / 托盘菜单的「启动桥接」；桥接连续离线时也会尝试一次）。
        /// 仓库不内置真实桥接实现：请用 ISLAND_BRIDGE_DIR 指向含 bridge.mjs 的目录，
        /// 或把脚本放到 %LOCALAPPDATA%\WindowsIsland\bridge\（详见 docs/bridge-protocol.md）。
        /// </summary>
        private void StartBridge()
        {
            try
            {
                string script = ResolveBridgeScript();
                if (script == null)
                {
                    Log.Write("未找到 bridge.mjs：请设置环境变量 ISLAND_BRIDGE_DIR 指向桥接目录，"
                        + "或放到 %LOCALAPPDATA%\\WindowsIsland\\bridge\\bridge.mjs；演示可用 node examples/mock-bridge.mjs");
                    return;
                }
                string workDir = System.IO.Path.GetDirectoryName(script);
                Log.Write("启动桥接 " + script);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "node",
                    Arguments = "\"" + script + "\"",
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch (Exception ex) { Log.Error("StartBridge", ex); }
        }

        // ================= 调试自测 =================

        /// <summary>专项自测：2s 后展开，再 1.5s 后收起（便于外部抓图）。</summary>
        private async void RunCollapseTest()
        {
            await System.Threading.Tasks.Task.Delay(2000);
            _pinned = true;
            SetExpanded(true);
            Log.Write("TEST 展开");
            await System.Threading.Tasks.Task.Delay(1500);
            _pinned = false;
            Log.Write("TEST 收起开始");
            SetExpanded(false);
            Log.Write("TEST 收起调用完成");
        }

        /// <summary>壳自测：2.5s 后模拟"进入全屏"（岛隐藏），再过 3s 模拟"退出全屏"（岛恢复）。
        /// <c>ISLAND_TEST_FULLSCREEN_HOLD</c> 可改停留毫秒数（验"细线 + 提示条"这类跨状态时序）。</summary>
        private async void RunFullscreenTest()
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(2500);
                Log.Write("TEST 模拟进入全屏");
                ApplyFullscreenState(true);
                int hold = 3000;
                try
                {
                    string raw = Environment.GetEnvironmentVariable("ISLAND_TEST_FULLSCREEN_HOLD");
                    int parsed;
                    if (!string.IsNullOrEmpty(raw) && int.TryParse(raw, out parsed) && parsed > 0) hold = parsed;
                }
                catch { }
                await System.Threading.Tasks.Task.Delay(hold);
                Log.Write("TEST 模拟退出全屏");
                ApplyFullscreenState(false);
            }
            catch (Exception ex) { Log.Error("RunFullscreenTest", ex); }
        }

        private static LinearGradientBrush ShimmerBrush(Color c)
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 0.0));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 0.28));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x9A, c.R, c.G, c.B), 0.5));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 0.72));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 1.0));
            b.Freeze();
            return b;
        }

        protected override void OnClosed(EventArgs e)
        {
            try { if (_clipWatcher != null) _clipWatcher.Dispose(); } catch { }
            try { if (_wechatWatcher != null) _wechatWatcher.Dispose(); } catch { }
            try { if (_pet != null) _pet.Dispose(); } catch { }
            try { if (_fullscreen != null) _fullscreen.Dispose(); } catch { }
            try { if (_tray != null) _tray.Dispose(); } catch { }
            try
            {
                if (_hwndSource != null)
                {
                    _hwndSource.RemoveHook(ShellHook);
                    _hwndSource = null;
                }
            }
            catch { }
            try { _bridge.Dispose(); } catch { }
            try { _perfHub.Dispose(); } catch { }
            try { _wirelessHub.Dispose(); } catch { }
            base.OnClosed(e);
        }
    }

    /// <summary>轻量秒表（不引入 System.Diagnostics 的命名冲突）。</summary>
    internal sealed class StopwatchClock
    {
        private readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();
        public void Restart() { _watch.Restart(); }
        public double ElapsedSeconds { get { return _watch.Elapsed.TotalSeconds; } }
    }
}
