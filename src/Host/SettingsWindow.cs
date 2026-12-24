using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Island
{
    /// <summary>
    /// 设置窗口：左侧分页（外观 / 颜色 / 行为 / 全屏 / 关于），右侧对应内容。
    /// 只负责改参数 + 通知岛窗口重建，不碰窗口内部实现。
    /// 拖动滑块即时预览（150ms 防抖），开关/选色立即生效。
    ///
    /// 配色/控件皮肤全在 <see cref="SettingsTheme"/>（深色主题，自成一套画刷，不走 Theme.RebuildPalette）。
    /// </summary>
    internal sealed class SettingsWindow : Window
    {
        private readonly SettingsStore _settings;
        private readonly Action _apply;
        /// <summary>导入配置后让岛重读置物架/剪贴板（由 IslandWindow 传入，可为 null）。</summary>
        private readonly Action _afterImport;
        /// <summary>「重置到顶部居中」：和托盘菜单用的是同一个方法（由 IslandWindow 传入，可为 null）。</summary>
        private readonly Action _resetPosition;
        private readonly DispatcherTimer _debounce;

        /// <summary>滑块登记表：<c>current()</c> 负责把 Normalize 之后的值读回来（不再按 Minimum 做 switch）。</summary>
        private sealed class SliderBinding
        {
            public Slider Slider;
            public Func<double> Current;
            public Action<double> Apply;
        }

        private readonly List<SliderBinding> _sliders = new List<SliderBinding>();
        private readonly List<Action> _resets = new List<Action>();

        /// <summary>当前正在构建内容的页面面板（AddSlider/AddCheckBox 等辅助方法都往这里塞）。</summary>
        private StackPanel _current;
        private readonly List<StackPanel> _pages = new List<StackPanel>();
        private readonly List<Button> _navButtons = new List<Button>();
        private ScrollViewer _scroll;

        private ListBox _fsList;
        private bool _suppress;

        public SettingsWindow(SettingsStore settings, Action apply, Action afterImport = null, Action resetPosition = null)
        {
            _settings = settings;
            _apply = apply;
            _afterImport = afterImport;
            _resetPosition = resetPosition;

            Title = "灵动岛设置";
            Width = 560;
            SizeToContent = SizeToContent.Manual;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            ShowInTaskbar = true;
            Background = SettingsTheme.WindowBg;
            FontFamily = Theme.UiFont;
            SnapsToDevicePixels = true;
            Resources = SettingsTheme.CreateResources();

            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); Commit(); };

            BuildUi();

            // 调试：ISLAND_SETTINGS_PAGE=0..4 直接打开对应页（截图/排查用）
            int startPage = 0;
            int.TryParse(Environment.GetEnvironmentVariable("ISLAND_SETTINGS_PAGE") ?? "", out startPage);
            if (startPage < 0 || startPage >= _pages.Count) startPage = 0;
            ShowPage(startPage);

            // 调试：不走文件对话框直接跑导入/导出核心（截图与回归脚本用；正式运行不要设）
            string exportPath = Environment.GetEnvironmentVariable("ISLAND_SETTINGS_EXPORT");
            if (!string.IsNullOrEmpty(exportPath))
            {
                Loaded += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    Log.Write("调试导出: " + (ExportCore(exportPath) ? "成功 " + exportPath : "失败 " + exportPath));
                }), DispatcherPriority.ApplicationIdle);
            }
            string importPath = Environment.GetEnvironmentVariable("ISLAND_SETTINGS_IMPORT");
            if (!string.IsNullOrEmpty(importPath))
            {
                Loaded += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    Log.Write("调试导入: " + importPath + " -> " + (ImportCore(importPath) ? "成功" : "失败"));
                }), DispatcherPriority.ApplicationIdle);
            }
            if (Environment.GetEnvironmentVariable("ISLAND_SETTINGS_RESET") == "1")
            {
                Loaded += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    Reset();
                    Log.Write("调试恢复默认: 完成");
                }), DispatcherPriority.ApplicationIdle);
            }

            // 窗口高度按屏幕 DIP 高度封顶（SystemParameters.WorkArea 在混合 DPI 下不可靠，改用 Win32 物理像素 / DPI）
            SourceInitialized += (s, e) =>
            {
                try
                {
                    double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
                    if (scale <= 0) scale = 1;
                    double screenDip = Native.ScreenHeightPx() / scale;
                    Height = Math.Min(620, Math.Max(420, screenDip * 0.82));
                    Top = Math.Max(8, (screenDip - Height) / 2);
                    Log.Write("设置窗口: 窗口 " + Height.ToString("F0") + " 屏 " + screenDip.ToString("F0")
                        + " 缩放 " + scale.ToString("F2") + " 位置 " + Left.ToString("F0") + "," + Top.ToString("F0")
                        + " 尺寸 " + Width.ToString("F0") + "x" + Height.ToString("F0"));
                }
                catch (Exception ex) { Log.Error("SettingsWindow.Layout", ex); }
            };
        }

        // ================= 骨架：标题 + 左侧导航 + 右侧页面 + 底部按钮 =================

        private void BuildUi()
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new StackPanel { Margin = new Thickness(18, 14, 18, 8) };
            head.Children.Add(new TextBlock
            {
                Text = "灵动岛设置",
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = SettingsTheme.BodyText
            });
            head.Children.Add(new TextBlock
            {
                Text = "拖动滑块 / 调色盘即时预览；改动会保存，下次启动沿用。",
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0),
                Foreground = SettingsTheme.DimText
            });
            Grid.SetRow(head, 0);
            root.Children.Add(head);

            var body = new Grid { Margin = new Thickness(12, 0, 12, 0) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var navHost = new Border
            {
                Background = SettingsTheme.NavBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6),
                Margin = new Thickness(0, 2, 8, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetColumn(navHost, 0);
            body.Children.Add(navHost);
            var nav = new StackPanel();
            navHost.Child = nav;

            _navButtons.Add(AddNavButton(nav, "外观", 0));
            _navButtons.Add(AddNavButton(nav, "颜色", 1));
            _navButtons.Add(AddNavButton(nav, "行为", 2));
            _navButtons.Add(AddNavButton(nav, "全屏", 3));
            _navButtons.Add(AddNavButton(nav, "关于", 4));

            var contentHost = new Grid { Margin = new Thickness(10, 0, 0, 0) };
            Grid.SetColumn(contentHost, 1);
            body.Children.Add(contentHost);

            _scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 6, 0)
            };
            contentHost.Children.Add(_scroll);

            var holder = new StackPanel();
            _scroll.Content = holder;

            _current = NewPage(holder); BuildAppearancePage();   // 0 外观
            _current = NewPage(holder); BuildColorPage();        // 1 颜色
            _current = NewPage(holder); BuildBehaviorPage();     // 2 行为
            _current = NewPage(holder); BuildFullscreenPage();   // 3 全屏
            _current = NewPage(holder); BuildAboutPage();        // 4 关于

            Grid.SetRow(body, 1);
            root.Children.Add(body);

            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(18, 8, 18, 14)
            };
            footer.Children.Add(MakeButton("恢复默认", Reset));
            footer.Children.Add(MakeButton("关闭", Close, true));
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            Content = root;

            // 自检：滑块/滚动条的暗色 Track 三件套必须在构建期就装好（隐藏页里的也要有）
            int withTemplate = 0, applied = 0, ok = 0;
            foreach (var binding in _sliders)
            {
                if (binding == null || binding.Slider == null) continue;
                if (binding.Slider.Template != null) withTemplate++;
                if (binding.Slider.ApplyTemplate()) applied++;
                SettingsTheme.EnsureTrackParts(binding.Slider);
                if (SettingsTheme.HasTrackParts(binding.Slider)) ok++;
            }
            Log.Write("设置界面: " + _pages.Count + " 页 / 滑块 " + _sliders.Count
                + "（模板 " + withTemplate + " · 套用 " + applied + " · 轨道就绪 " + ok + "）/ 可重置项 " + _resets.Count);
        }

        /// <summary>
        /// 重建整个设置界面（导入配置后必须走这里，不能只刷新数值）：
        /// 控件是按当时的配置建的（页数、行数、颜色、勾选状态都在构建期决定），
        /// 只改值会留下旧控件、让 <c>_resets</c> 指向已废弃控件，还会把新旧控件叠在一起。
        /// </summary>
        private void RebuildUi()
        {
            _suppress = true;
            try
            {
                _pages.Clear();
                _navButtons.Clear();
                _sliders.Clear();
                _resets.Clear();
                _current = null;
                _fsList = null;
                Content = null;
                BuildUi();
                ShowPage(0);
                Log.Write("设置界面已重建: " + _pages.Count + " 页 / " + _sliders.Count + " 滑块 / " + _resets.Count + " 项可重置");
            }
            catch (Exception ex) { Log.Error("SettingsWindow.RebuildUi", ex); }
            finally { _suppress = false; }
        }

        private Button AddNavButton(StackPanel nav, string text, int page)
        {
            var b = new Button
            {
                Content = text,
                Height = 32,
                FontSize = 12.5,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 0, 0, 0),
                Margin = new Thickness(0, 1, 0, 1),
                Background = Brushes.Transparent,
                Foreground = SettingsTheme.BodyText,
                BorderThickness = new Thickness(0)
            };
            b.Click += (s, e) => ShowPage(page);
            nav.Children.Add(b);
            return b;
        }

        private StackPanel NewPage(StackPanel holder)
        {
            var page = new StackPanel { Margin = new Thickness(0, 2, 0, 8), Visibility = Visibility.Collapsed };
            _pages.Add(page);
            holder.Children.Add(page);
            return page;
        }

        private void ShowPage(int index)
        {
            if (index < 0 || index >= _pages.Count) return;
            for (int i = 0; i < _pages.Count; i++)
            {
                _pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
                var btn = _navButtons[i];
                btn.Background = i == index ? SettingsTheme.NavSelected : Brushes.Transparent;
                btn.Foreground = i == index ? SettingsTheme.Accent : SettingsTheme.BodyText;
                btn.FontWeight = i == index ? FontWeights.SemiBold : FontWeights.Normal;
            }
            // 布局完成后再回顶（直接调用时新页面还没量出来，滚动位置会停在末尾）
            Dispatcher.BeginInvoke(new Action(() => _scroll.ScrollToTop()), System.Windows.Threading.DispatcherPriority.Loaded);
            try
            {
                string counts = "";
                for (int i = 0; i < _pages.Count; i++)
                {
                    counts += (i == index ? "[" : "") + _pages[i].Children.Count + (i == index ? "] " : " ");
                }
                Log.Write("设置页 -> " + index + "/" + _pages.Count + " 子项 " + counts);
            }
            catch { }
        }

        // ================= 各页内容 =================

        private void BuildAppearancePage()
        {
            var c = Theme.Config;
            var d = IslandConfig.Default();

            AddGroupTitle("尺寸");
            AddSlider("收起宽度", 150, 560, 2, c.CollapsedWidth, d.CollapsedWidth, "F0", " px",
                v => Theme.Config.CollapsedWidth = v, () => Theme.Config.CollapsedWidth);
            AddSlider("收起高度", 26, 80, 1, c.CollapsedHeight, d.CollapsedHeight, "F0", " px",
                v => Theme.Config.CollapsedHeight = v, () => Theme.Config.CollapsedHeight);
            AddSlider("展开宽度", 340, 800, 4, c.ExpandedWidth, d.ExpandedWidth, "F0", " px",
                v => Theme.Config.ExpandedWidth = v, () => Theme.Config.ExpandedWidth);
            AddSlider("顶部间距", 0, 24, 1, c.TopGap, d.TopGap, "F0", " px",
                v => Theme.Config.TopGap = v, () => Theme.Config.TopGap);
            AddSlider("展开圆角", 10, 40, 1, c.CornerExpanded, d.CornerExpanded, "F0", " px",
                v => Theme.Config.CornerExpanded = v, () => Theme.Config.CornerExpanded);

            AddGroupTitle("字体与动效");
            AddSlider("字号缩放", 0.85, 1.35, 0.05, c.FontScale, d.FontScale, "F2", "×",
                v => Theme.Config.FontScale = v, () => Theme.Config.FontScale);
            AddSlider("动画速度", 0.5, 2.0, 0.1, c.AnimationScale, d.AnimationScale, "F1", "×",
                v => Theme.Config.AnimationScale = v, () => Theme.Config.AnimationScale);
            AddSlider("任务行数上限", 1, 8, 1, c.MaxRows, d.MaxRows, "F0", " 行",
                v => Theme.Config.MaxRows = (int)Math.Round(v), () => Theme.Config.MaxRows);

            AddGroupTitle("面板");
            AddSlider("面板不透明度", 0.5, 1.0, 0.05, c.PanelOpacity, d.PanelOpacity, "F2", "",
                v => Theme.Config.PanelOpacity = v, () => Theme.Config.PanelOpacity)
                .WithHint("只淡胶囊和面板内容，不淡外面那层预渲染阴影（调 Window.Opacity 会让边缘发灰）。0.5 最透，1.0 不透明。");
            AddSlider("tab 图标大小", 12, 20, 1, c.TabIconSize, d.TabIconSize, "F0", " px",
                v => Theme.Config.TabIconSize = v, () => Theme.Config.TabIconSize)
                .WithHint("展开面板顶部图标 tab 的图标尺寸；图标变大时 tab 槽宽跟着加宽，五个 tab 仍然不重叠、不溢出。");

            AddGroupTitle("位置");
            AddHint("直接拖动胶囊，或拖动展开面板顶部 tab 行的空白处即可移动；位置会自动记住。");
            var posBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
            posBar.Children.Add(MakeButton("重置到顶部居中", ResetPosition, false, false));
            _current.Children.Add(posBar);

            AddGroupTitle("启动");
            AddCheckBox("启动展开动画", "程序启动 / 重启时：胶囊从屏幕中间向外弹开，文字随后淡入，盯盯再睁眼跟你打个招呼（约 1.4 秒）。关掉则启动后直接是展开好的胶囊。",
                c.StartupAnimation, d.StartupAnimation, v => Theme.Config.StartupAnimation = v);
        }

        private void BuildColorPage()
        {
            var c = Theme.Config;
            var d = IslandConfig.Default();

            AddGroupTitle("背景");
            AddCheckBox("背景用上下渐变", "关掉 = 三处背景（胶囊 / 细线 / 展开面板）统一用下面「背景颜色」这一个单色，最好手动调；打开 = 用上端→下端渐变。",
                c.BgGradient, d.BgGradient, v => Theme.Config.BgGradient = v);
            AddColorRow("背景颜色（单色）", "关闭渐变时生效。想调深/调亮就拖这里——这是「整体背景」最直接的入口。",
                c.BgColor, d.BgColor, v => Theme.Config.BgColor = v);
            AddColorRow("背景上端", "开启渐变时生效（竖向渐变的上端）。",
                c.BgTop, d.BgTop, v => Theme.Config.BgTop = v);
            AddColorRow("背景下端", "开启渐变时生效（竖向渐变的下端）。",
                c.BgBottom, d.BgBottom, v => Theme.Config.BgBottom = v);

            AddGroupTitle("描边与文字");
            AddColorRow("描边", "1px 边框。",
                c.Stroke, d.Stroke, v => Theme.Config.Stroke = v);
            AddColorRow("主文字", "任务名、面板标题等。",
                c.TextPrimary, d.TextPrimary, v => Theme.Config.TextPrimary = v);
            AddColorRow("次要文字", "步骤数、说明等；更淡的提示色由主文字自动派生。",
                c.TextMeta, d.TextMeta, v => Theme.Config.TextMeta = v);

            AddHint("每个调色盘：上方方块 = 饱和度/明度（左右饱和度、上下明度），中间细条 = 色相，下面细条 = 透明度（棋盘格透出来的就是透明）；也可直接在 Hex 框输入 #AARRGGBB。「恢复默认」会一起还原。");
        }

        private void BuildBehaviorPage()
        {
            var c = Theme.Config;
            var d = IslandConfig.Default();

            AddGroupTitle("收起态");
            AddCheckBox("无任务时显示性能胶囊", "没有运行中/待确认任务时，收起态显示 CPU/GPU/内存三个百分比；有进度自动变回任务胶囊。桥接离线仍显示任务胶囊。",
                c.IdleMinimal, d.IdleMinimal, v => Theme.Config.IdleMinimal = v);
            AddCheckBox("任务完成动画", "任务结束（从运行中/待确认消失）时，收起态把右侧步骤换成绿色对勾，约 1.7 秒后恢复。",
                c.CompletionFlash, d.CompletionFlash, v => Theme.Config.CompletionFlash = v);
            AddCheckBox("显示吉祥物「盯盯」", "一对眼睛，会看你、眨眼、打瞌睡；待审批/桥接离线时冒感叹号，任务完成时随机播表情。",
                c.Mascot, d.Mascot, v => Theme.Config.Mascot = v);

            AddGroupTitle("微信消息");
            AddCheckBox("接收微信消息提醒", "微信来消息时，收起胶囊临时显示一条通知（微信图标 + 会话/发送人），并记录到「消息」页；点通知条或消息行会把微信叫到前台。关掉后完全不监听微信。",
                c.WeChatNotify, d.WeChatNotify, v => Theme.Config.WeChatNotify = v);
            AddCheckBox("显示消息内容", "开启时尽量显示会话名/发送人/正文（需要通知中心里有这条微信通知，例如手机端用「手机连接」转发）；关掉只显示「微信有新消息」。",
                c.WeChatShowContent, d.WeChatShowContent, v => Theme.Config.WeChatShowContent = v);
            AddSlider("通知停留", 3, 10, 0.5, c.WeChatNoticeSeconds, d.WeChatNoticeSeconds, "F1", " 秒",
                v => Theme.Config.WeChatNoticeSeconds = v, () => Theme.Config.WeChatNoticeSeconds);

            AddGroupTitle("其它");
            AddCheckBox("滚轮切换 tab", "展开面板时，鼠标滚轮向下 = 下一页、向上 = 上一页（到头回绕）。页面内能滚的列表（置物架轮播、剪贴板）优先吃滚轮，滚到头也不翻页；内容不溢出时滚轮才用来切页。",
                c.WheelTabs, d.WheelTabs, v => Theme.Config.WheelTabs = v);
            AddCheckBox("记录剪贴板历史", "置物架页的「剪贴板」分栏保存最近复制的文字（点一下再复制、可固定/删除）。密码管理器标记为“不要进历史”的内容自动跳过。",
                c.ClipboardHistory, d.ClipboardHistory, v => Theme.Config.ClipboardHistory = v);
            AddCheckBox("显示托盘图标", "左键单击显示/隐藏岛，右键出菜单。关掉后只能靠重启程序找回。",
                c.TrayIcon, d.TrayIcon, v => Theme.Config.TrayIcon = v);
            AddCheckBox("跟随光标所在屏幕", "关闭时固定在主屏；开启后哪块屏有光标就去哪块屏。",
                c.FollowCursorScreen, d.FollowCursorScreen, v => Theme.Config.FollowCursorScreen = v);
            AddCheckBox("底部流光", "运行中时面板底部有一条跟着状态色走的流光。关掉能省一点 CPU：展开态是透明分层窗口，特效按帧重绘。",
                c.ActivityGlow, d.ActivityGlow, v => Theme.Config.ActivityGlow = v);

            AddChoiceRow("默认页", "启动后第一次展开落在哪一页。「记住上次停留页」仍然有效（关掉程序时停在哪页，下次就还是那页）；这一项只是没有记录 / 记录非法时的兜底。",
                new[] { "progress", "perf", "shelf", "wireless", "messages" },
                new[] { "进度", "性能", "置物架", "无线", "消息" },
                c.DefaultPage, d.DefaultPage, v => Theme.Config.DefaultPage = v);

            AddGroupTitle("进度页 · 点一行跳 DSH 会话");
            AddHint("说明：当前 DSH Web GUI 不支持按会话 ID 直达（不读 URL 参数，也没有跳转接口）。所以这两项默认留空，"
                + "留空时点一行只会把会话 ID 复制到剪贴板，不开窗口。");
            AddTextRow("DSH 地址", "浏览器里 dsh web 打开的那个地址，例如 http://127.0.0.1:3080。填了之后点一行会「复制会话 ID + 打开这个首页」。非法地址会被清空。",
                c.DshBaseUrl, d.DshBaseUrl, v => Theme.Config.DshBaseUrl = v);
            AddTextRow("会话链接模板", "占位符：{base} = 上面的地址、{session} = 会话 ID（自动 URL 转义）。"
                + "留空 = 不按会话直达、只打开首页；程序不会自己猜路由，要填就填 DSH 真正支持的那一种，且必须包含 {session}。",
                c.DshSessionUrlTemplate, d.DshSessionUrlTemplate, v => Theme.Config.DshSessionUrlTemplate = v);
        }

        private void BuildFullscreenPage()
        {
            var c = Theme.Config;
            var d = IslandConfig.Default();

            AddGroupTitle("全屏隐藏");
            AddCheckBox("全屏时自动隐藏（所有应用）", "游戏 / 全屏视频 / 演示模式下把岛收成一条细线，退出后自动回来。只想针对某几个应用，用下面的名单。",
                c.HideOnFullscreen, d.HideOnFullscreen, v => Theme.Config.HideOnFullscreen = v);
            AddCheckBox("隐藏时弹出胶囊提醒", "细线状态下后台任务提问、需要审批或任务完成会临时弹出胶囊，停留几秒后缩回细线。",
                c.PeekOnEvents, d.PeekOnEvents, v => Theme.Config.PeekOnEvents = v);
            AddSlider("弹出停留", 2, 15, 1, c.PeekSeconds, d.PeekSeconds, "F0", " 秒",
                v => Theme.Config.PeekSeconds = v, () => Theme.Config.PeekSeconds);

            BuildFullscreenAppList();
        }

        /// <summary>
        /// 全屏隐藏应用名单：只对名单内的应用生效（全屏或最大化时藏岛），与通用开关互不影响。
        /// 数据直接写 Theme.Config.FullscreenApps（[exe 完整路径, 显示名]，与 Daozai avoid_apps 同格式）。
        /// </summary>
        private void BuildFullscreenAppList()
        {
            AddGroupTitle("指定应用名单");
            var intro = SettingsTheme.Hint("名单内的应用全屏或最大化时隐藏岛。与上面的通用开关互不影响，最多 "
                + IslandConfig.MaxFullscreenApps + " 个。", 10.5);
            intro.Margin = new Thickness(0, 0, 0, 6);
            _current.Children.Add(intro);

            _fsList = new ListBox
            {
                Height = 150,
                FontSize = 11.5,
                SelectionMode = SelectionMode.Extended,
                Margin = new Thickness(0, 0, 0, 8)
            };
            _current.Children.Add(_fsList);

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            bar.Children.Add(MakeButton("添加应用…", AddFullscreenApps, false, false));
            bar.Children.Add(MakeButton("移除所选", RemoveSelectedFullscreenApps, false, false));
            bar.Children.Add(MakeButton("清空", ClearFullscreenApps, false, false));
            _current.Children.Add(bar);

            _resets.Add(RefreshFullscreenAppList);
            RefreshFullscreenAppList();
        }

        // ================= 关于页 =================

        private void BuildAboutPage()
        {
            AddGroupTitle("版本");
            AddInfoRow("程序版本", AppVersion());
            AddInfoRow("构建时间", BuildTimeText());

            AddGroupTitle("路径与接口");
            AddInfoRow("设置文件", SettingsStore.SettingsPath, true);
            AddInfoRow("日志文件", Log.LogPath, true);
            AddInfoRow("桥接地址", BridgeEndpoint.Resolve(), true);

            AddGroupTitle("配置导入 / 导出");
            var hint = SettingsTheme.Hint("导出会把整个 settings.json 存成一份 JSON（含外观参数、置物架、剪贴板、上次停留页），"
                + "换机或备份用；导入会覆盖当前全部设置。", 10.5);
            hint.Margin = new Thickness(0, 0, 0, 8);
            _current.Children.Add(hint);

            var ioBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            ioBar.Children.Add(MakeButton("导出配置", ExportSettings, false, false));
            ioBar.Children.Add(MakeButton("导入配置", ImportSettings, false, false));
            _current.Children.Add(ioBar);

            AddGroupTitle("快捷操作");
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            bar.Children.Add(MakeButton("打开日志", OpenLog, false, false));
            bar.Children.Add(MakeButton("打开设置目录", OpenSettingsFolder, false, false));
            _current.Children.Add(bar);
        }

        /// <summary>关于页的信息行：小标题 + 值（copyable 时用只读 TextBox，方便复制路径）。</summary>
        private void AddInfoRow(string label, string value, bool copyable = false)
        {
            var row = new SettingRow(null, null, 10);
            row.WithControl(SettingsTheme.Hint(label, 11));
            if (copyable)
            {
                row.WithControl(new TextBox
                {
                    Text = value ?? "",
                    IsReadOnly = true,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    FontSize = 11.5,
                    Padding = new Thickness(0, 1, 0, 1),
                    Margin = new Thickness(0, 1, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
                });
            }
            else
            {
                row.WithControl(new TextBlock
                {
                    Text = value ?? "",
                    FontSize = 11.5,
                    Foreground = SettingsTheme.BodyText,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 1, 0, 0)
                });
            }
            _current.Children.Add(row);
        }

        /// <summary>程序版本：程序集版本（+ 文件版本不同时补一个）。不写死版本号。</summary>
        private static string AppVersion()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                var ver = asm.GetName().Version;
                string text = ver != null ? ver.ToString() : "未知";
                try
                {
                    var fvi = FileVersionInfo.GetVersionInfo(asm.Location);
                    if (!string.IsNullOrWhiteSpace(fvi.FileVersion) && fvi.FileVersion != text) text += "（文件版本 " + fvi.FileVersion + "）";
                }
                catch { }
                return text;
            }
            catch (Exception ex) { Log.Error("SettingsWindow.AppVersion", ex); return "未知"; }
        }

        /// <summary>构建时间：程序集文件的写入时间（运行时真实值，不写死）。</summary>
        private static string BuildTimeText()
        {
            try
            {
                string path = Assembly.GetExecutingAssembly().Location;
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "未知";
                return File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm");
            }
            catch (Exception ex) { Log.Error("SettingsWindow.BuildTime", ex); return "未知"; }
        }

        private void OpenLog()
        {
            try
            {
                string path = Log.LogPath;
                if (File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else OpenFolder(Path.GetDirectoryName(path), "SettingsWindow.OpenLog");
            }
            catch (Exception ex) { Log.Error("SettingsWindow.OpenLog", ex); }
        }

        private void OpenSettingsFolder()
        {
            OpenFolder(Path.GetDirectoryName(SettingsStore.SettingsPath), "SettingsWindow.OpenSettingsFolder");
        }

        private void OpenFolder(string folder, string where)
        {
            try
            {
                if (string.IsNullOrEmpty(folder)) { Log.Write("[ERR] " + where + ": 目录为空"); return; }
                Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            catch (Exception ex) { Log.Error(where, ex); }
        }

        // ================= 配置导入 / 导出 =================

        private const string JsonFilter = "灵动岛配置 (*.json)|*.json|所有文件 (*.*)|*.*";

        private string SettingsFolder
        {
            get
            {
                try
                {
                    string dir = Path.GetDirectoryName(SettingsStore.SettingsPath);
                    return Directory.Exists(dir) ? dir : null;
                }
                catch { return null; }
            }
        }

        /// <summary>整个 SettingsStore 存成 JSON（island / shelf / clipboard / last_page / shelf_tab / schema 都在里面）。</summary>
        private void ExportSettings()
        {
            try
            {
                var dlg = new SaveFileDialog
                {
                    Title = "导出灵动岛配置",
                    Filter = JsonFilter,
                    DefaultExt = ".json",
                    AddExtension = true,
                    OverwritePrompt = true,
                    FileName = "island-settings-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".json",
                    InitialDirectory = SettingsFolder
                };
                if (dlg.ShowDialog(this) != true) return;
                if (ExportCore(dlg.FileName))
                    MessageBox.Show(this, "已导出到：\n" + dlg.FileName, "灵动岛设置",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    MessageBox.Show(this, "导出失败，详见日志。", "灵动岛设置", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex) { Log.Error("SettingsWindow.Export", ex); }
        }

        /// <summary>导出核心（不弹对话框）：先落盘最新值，再整份序列化。</summary>
        private bool ExportCore(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return false;
                // 避免拖完滑块 150ms 防抖还没跑就导出
                Theme.Config.Normalize();
                _settings.Island = Theme.Config;
                _settings.Save();

                string json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(path, json, new UTF8Encoding(false));
                Log.Write("设置导出 -> " + path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("SettingsWindow.Export", ex);
                return false;
            }
        }

        /// <summary>
        /// 导入：反序列化 → 校验 → 替换配置 → 保存 → **重建整个界面** → 让岛重建。
        /// 只导入合法的整份文件；非法 JSON / 缺 island 节点时记 `SettingsWindow.*` 错误并保持界面原状。
        /// </summary>
        private void ImportSettings()
        {
            try
            {
                var dlg = new OpenFileDialog
                {
                    Title = "导入灵动岛配置",
                    Filter = JsonFilter,
                    DefaultExt = ".json",
                    CheckFileExists = true,
                    InitialDirectory = SettingsFolder
                };
                if (dlg.ShowDialog(this) != true) return;

                var confirm = MessageBox.Show(this,
                    "导入会覆盖当前全部设置，包括置物架与剪贴板历史。\n\n确定从下面这个文件导入吗？\n" + dlg.FileName,
                    "导入配置", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
                if (confirm != MessageBoxResult.OK) return;

                if (ImportCore(dlg.FileName))
                    MessageBox.Show(this, "已导入并重建界面。", "灵动岛设置", MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    MessageBox.Show(this, "导入失败，界面保持原样，详见日志。", "导入配置", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Log.Error("SettingsWindow.Import", ex);
                ImportFailed("导入失败：" + ex.Message + "\n界面保持原样。");
            }
        }

        /// <summary>导入核心（不弹对话框，二次确认由调用方负责）。返回是否真的导入了。</summary>
        private bool ImportCore(string path)
        {
            SettingsStore imported;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                // ⚠️ 必须先看原始 JSON 里有没有 island 对象：SettingsStore.Island 带默认实例，
                // 直接反序列化时"缺节点"会静默变成"默认配置"（等于把用户的设置清空），
                // 所以 imported.Island 非空这个校验根本挡不住缺字段的文件。
                using (var doc = JsonDocument.Parse(json))
                {
                    JsonElement islandElement;
                    if (doc.RootElement.ValueKind != JsonValueKind.Object
                        || !doc.RootElement.TryGetProperty("island", out islandElement)
                        || islandElement.ValueKind != JsonValueKind.Object)
                    {
                        Log.Error("SettingsWindow.Import.Invalid", new InvalidDataException("配置里缺少 island 节点或不是对象（" + path + "）"));
                        ImportFailed("配置里没有 island 节点，看起来不是灵动岛的设置文件。界面保持原样。");
                        return false;
                    }
                }
                imported = JsonSerializer.Deserialize<SettingsStore>(json);
            }
            catch (JsonException ex)
            {
                Log.Error("SettingsWindow.Import.Json", ex);
                ImportFailed("这个文件不是合法的配置 JSON，界面保持原样。\n\n" + ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Log.Error("SettingsWindow.Import.Read", ex);
                ImportFailed("读不出这个文件，界面保持原样。\n\n" + ex.Message);
                return false;
            }

            if (imported == null || imported.Island == null)
            {
                Log.Error("SettingsWindow.Import.Invalid", new InvalidDataException("配置里缺少 island 节点（" + path + "）"));
                ImportFailed("配置里没有 island 节点，看起来不是灵动岛的设置文件。界面保持原样。");
                return false;
            }

            try
            {
                // 校验并夹回安全范围：颜色走 NormalizeHex 兜底（Normalize 里已统一处理 6 个颜色）
                var island = imported.Island;
                island.Normalize();

                Theme.Config = island;
                Theme.Config.Normalize();
                _settings.Island = Theme.Config;
                if (imported.Shelf != null) _settings.Shelf = imported.Shelf;
                if (imported.Clipboard != null) _settings.Clipboard = imported.Clipboard;
                if (!string.IsNullOrEmpty(imported.LastPage)) _settings.LastPage = imported.LastPage;
                if (imported.ShelfTab >= 0 && imported.ShelfTab <= 1) _settings.ShelfTab = imported.ShelfTab;
                // 位置：ImportCore 是**逐字段拷贝**（不是整对象替换），漏了这句就会出现"导出有、导入丢"。
                // 坏值（NaN/超大）在这里归零，免得一个坏文件把岛挪到屏幕外几万像素。
                if (imported.Position != null)
                {
                    imported.Position.Normalize();
                    _settings.Position = imported.Position;
                }
                // schema 只升不降：降下去会触发"旧 schema"的整段颜色自愈，把刚导入的颜色又冲掉
                if (imported.Schema > _settings.Schema) _settings.Schema = imported.Schema;
                _settings.Save();

                _afterImport?.Invoke();     // 置物架 / 剪贴板从新设置里重读（否则界面还显示导入前的内容）
                RebuildUi();                // 界面按新配置整体重建（不能只刷新数值）
                _apply?.Invoke();           // 岛本体重建：尺寸/颜色/行为全部生效

                Log.Write("设置导入完成 <- " + path
                    + " · 展开宽 " + Theme.ExpandedWidth + " · 不透明度 " + Theme.Config.PanelOpacity.ToString("F2")
                    + " · tab 图标 " + Theme.Config.TabIconSize.ToString("F0")
                    + " · 底部流光=" + Theme.Config.ActivityGlow
                    + " · 默认页 " + Theme.Config.DefaultPage
                    + " · 位置 " + (_settings.Position ?? new IslandPosition()).ToString());
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("SettingsWindow.Import", ex);
                ImportFailed("导入失败：" + ex.Message + "\n界面保持原样。");
                return false;
            }
        }

        private void ImportFailed(string message)
        {
            try { MessageBox.Show(this, message, "导入配置", MessageBoxButton.OK, MessageBoxImage.Warning); }
            catch (Exception ex) { Log.Error("SettingsWindow.ImportFailed", ex); }
        }

        // ================= 名单维护 =================

        private void RefreshFullscreenAppList()
        {
            if (_fsList == null) return;
            _fsList.Items.Clear();
            var list = Theme.Config.FullscreenApps;
            if (list == null) return;
            foreach (var a in list) _fsList.Items.Add(a.Name + "    " + a.Path);
        }

        /// <summary>打开可视化选择窗口（正在运行的应用 + 图标），不用手动找 exe。</summary>
        private void AddFullscreenApps()
        {
            try
            {
                var picker = new AppPickerWindow(Theme.Config.FullscreenApps, this);
                if (picker.ShowDialog() != true) return;

                var list = Theme.Config.FullscreenApps ?? new List<FullscreenApp>();
                foreach (var a in picker.Selected)
                {
                    bool exists = false;
                    foreach (var x in list)
                    {
                        if (x != null && string.Equals(x.Path, a.Path, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                    }
                    if (!exists) list.Add(a);
                }
                Theme.Config.FullscreenApps = list;
                Commit();
                RefreshFullscreenAppList();
            }
            catch (Exception ex) { Log.Error("SettingsWindow.AddFullscreenApps", ex); }
        }

        private void RemoveSelectedFullscreenApps()
        {
            var list = Theme.Config.FullscreenApps;
            if (_fsList == null || list == null) return;
            var picked = new List<int>();
            foreach (var item in _fsList.SelectedItems) picked.Add(_fsList.Items.IndexOf(item));
            picked.Sort();
            for (int k = picked.Count - 1; k >= 0; k--)
            {
                if (picked[k] >= 0 && picked[k] < list.Count) list.RemoveAt(picked[k]);
            }
            Commit();
            RefreshFullscreenAppList();
        }

        private void ClearFullscreenApps()
        {
            Theme.Config.FullscreenApps = new List<FullscreenApp>();
            Commit();
            RefreshFullscreenAppList();
        }

        // ================= 控件辅助 =================

        private void AddGroupTitle(string text)
        {
            _current.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 6, 0, 8),
                Foreground = SettingsTheme.DimText
            });
        }

        private void AddHint(string text)
        {
            var hint = SettingsTheme.Hint(text);
            hint.Margin = new Thickness(0, 4, 0, 0);
            _current.Children.Add(hint);
        }

        private static Button MakeButton(string text, Action onClick, bool accent = false, bool margin = true)
        {
            var b = new Button
            {
                Content = text,
                MinWidth = 84,
                Height = 30,
                Margin = margin ? new Thickness(8, 0, 0, 0) : new Thickness(0, 0, 8, 0),
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 12.5,
                Background = accent ? SettingsTheme.Accent : SettingsTheme.ButtonBg,
                Foreground = accent ? SettingsTheme.OnAccent : SettingsTheme.BodyText,
                BorderThickness = new Thickness(0)
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        /// <summary>
        /// 滑块行。最后一个参数 <paramref name="current"/> 是"取值器"：
        /// <see cref="SyncSliders"/> 靠它把 Normalize 之后的值读回滑块，
        /// 不再按 slider.Minimum 做 switch（两个滑块 min 都是 0 时会串值，这是加参数的前置条件）。
        /// </summary>
        private SettingRow AddSlider(string title, double min, double max, double step,
            double value, double defaultValue, string format, string suffix,
            Action<double> setter, Func<double> current)
        {
            var start = Math.Max(min, Math.Min(max, value));
            var row = new SettingRow(title, start.ToString(format, CultureInfo.InvariantCulture) + suffix);
            var readout = row.Readout;

            var slider = new Slider
            {
                Minimum = min,
                Maximum = max,
                SmallChange = step,
                LargeChange = step * 4,
                TickFrequency = step,
                IsSnapToTickEnabled = true,
                Value = start,
                Margin = new Thickness(0, 6, 0, 0)
            };
            slider.ValueChanged += (s, e) =>
            {
                readout.Text = slider.Value.ToString(format, CultureInfo.InvariantCulture) + suffix;
                if (_suppress) return;
                setter(slider.Value);
                Theme.Config.Normalize();
                _debounce.Stop();
                _debounce.Start();
            };

            var apply = new Action<double>(v =>
            {
                _suppress = true;
                slider.Value = v;
                _suppress = false;
            });
            slider.Tag = apply;
            _sliders.Add(new SliderBinding { Slider = slider, Current = current, Apply = apply });
            _resets.Add(() => apply(defaultValue));

            row.WithControl(slider);
            _current.Children.Add(row);

            // 滑块已经接进视觉树 → 隐式样式（含模板）此刻可解析。主动套一次模板并装 Track 三件套：
            // 只靠 Loaded 不行（隐藏页里的控件 Loaded 时机不可靠，会留下一条没有圆头的轨道）。
            slider.ApplyTemplate();
            SettingsTheme.EnsureTrackParts(slider);
            return row;
        }

        private void AddCheckBox(string title, string hint, bool value, bool defaultValue, Action<bool> setter)
        {
            var row = new SettingRow(null);
            var box = new CheckBox
            {
                Content = title,
                IsChecked = value,
                FontSize = 12
            };
            box.Checked += (s, e) =>
            {
                if (_suppress) return;
                setter(true);
                Commit();
            };
            box.Unchecked += (s, e) =>
            {
                if (_suppress) return;
                setter(false);
                Commit();
            };
            _resets.Add(() =>
            {
                _suppress = true;
                box.IsChecked = defaultValue;
                _suppress = false;
            });

            row.WithControl(box).WithHint(hint, 24);
            _current.Children.Add(row);
        }

        /// <summary>
        /// 颜色行：标题 + 说明 + 调色盘（HSV 取色区 + 色相条 + 透明度条 + Hex 输入）。
        /// 输入非法/不完整时不动配置（避免打到一半就闪），合法才写入并预览。
        /// </summary>
        private void AddColorRow(string title, string hint, string value, string defaultValue, Action<string> setter)
        {
            var row = new SettingRow(title, null, 14);
            row.WithHint(hint, 0, 2);

            var picker = new ColorPicker { Margin = new Thickness(0, 2, 0, 0) };
            picker.SetColor(IslandConfig.ParseHex(value, Theme.TextPrimary));
            picker.Changed += (s, e) =>
            {
                setter(IslandConfig.ToHex(picker.Color));
                _debounce.Stop();
                _debounce.Start();
            };
            row.WithControl(picker);

            _resets.Add(() => picker.SetColor(IslandConfig.ParseHex(defaultValue, Theme.TextPrimary)));
            _current.Children.Add(row);
        }

        /// <summary>
        /// 多选一（横向 chip）。用按钮自己管选中态，而不是 ComboBox：
        /// ComboBox 的默认模板是浅色 + 弹出层，在暗底上要么是一块白板、要么得整套重写模板，收益不值。
        /// </summary>
        private void AddChoiceRow(string title, string hint, string[] ids, string[] labels,
            string value, string defaultValue, Action<string> setter)
        {
            var row = new SettingRow(title);
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var buttons = new List<Button>();

            Action<string> paint = picked =>
            {
                for (int i = 0; i < buttons.Count; i++)
                {
                    bool on = ids[i] == picked;
                    buttons[i].Background = on ? SettingsTheme.Accent : SettingsTheme.ButtonBg;
                    buttons[i].Foreground = on ? SettingsTheme.OnAccent : SettingsTheme.BodyText;
                    buttons[i].FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                }
            };

            for (int i = 0; i < ids.Length; i++)
            {
                string id = ids[i];
                var b = new Button
                {
                    Content = labels[i],
                    MinWidth = 56,
                    Height = 26,
                    Margin = new Thickness(0, 0, 6, 0),
                    Padding = new Thickness(10, 0, 10, 0),
                    FontSize = 11.5,
                    BorderThickness = new Thickness(0)
                };
                b.Click += (s, e) =>
                {
                    if (_suppress) return;
                    setter(id);
                    paint(id);
                    Commit();
                };
                buttons.Add(b);
                bar.Children.Add(b);
            }

            paint(value);
            _resets.Add(() => paint(defaultValue));

            row.WithControl(bar).WithHint(hint, 0, 6);
            _current.Children.Add(row);
        }

        /// <summary>
        /// 文本输入行（DSH 地址 / 会话链接模板）。逐字写回配置，**不做**反向同步：
        /// 输入到一半必然不合法（例如只敲了 `http:/`），<see cref="IslandConfig.Normalize"/> 会先把它清空，
        /// 这时如果把 Normalize 的结果写回输入框，用户就没法继续打字。所以只在"不合法→空"这件事上静默，
        /// 输入框保留用户原样输入；真正生效的值在 150ms 防抖后 Commit 一次（和滑块同一节奏）。
        /// </summary>
        private void AddTextRow(string title, string hint, string value, string defaultValue, Action<string> setter)
        {
            var row = new SettingRow(null);
            var box = new TextBox
            {
                Text = value ?? "",
                FontSize = 11.5,
                MinHeight = 26,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            box.TextChanged += (s, e) =>
            {
                if (_suppress) return;
                setter(box.Text);
                _debounce.Stop();
                _debounce.Start();
            };
            _resets.Add(() =>
            {
                // 「恢复默认」= 清空（两项默认都是空字符串）
                _suppress = true;
                box.Text = defaultValue ?? "";
                _suppress = false;
                setter(defaultValue ?? "");
            });

            row.WithControl(SettingsTheme.Hint(title, 11));
            row.WithControl(box, 4).WithHint(hint, 0, 4);
            _current.Children.Add(row);
        }

        /// <summary>
        /// 把 Normalize 之后的值同步回滑块：例如"收起宽度"调大后，Normalize 会把"展开宽度"顶到至少 收起+60，
        /// 不同步的话滑块还显示旧值，用户会以为没生效。
        /// 逐条 <c>set(current())</c>——**不要**再按 slider.Minimum 判断是哪个参数（min 相同的滑块会串值）。
        /// </summary>
        private void SyncSliders()
        {
            _suppress = true;
            try
            {
                foreach (var binding in _sliders)
                {
                    if (binding == null || binding.Slider == null || binding.Current == null) continue;
                    double v = binding.Current();
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    binding.Apply(v);
                }
            }
            finally { _suppress = false; }
        }

        private void Commit()
        {
            try
            {
                Theme.Config.Normalize();
                SyncSliders();
                _settings.Island = Theme.Config;
                _settings.Save();
                _apply?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error("SettingsWindow.Commit", ex);
            }
        }

        /// <summary>
        /// 「重置到顶部居中」：清掉保存的位置并让岛立刻回顶部居中。
        /// 有岛窗口传进来的回调就复用那一个（和托盘菜单同一份逻辑），没有就自己改配置再 apply。
        /// 位置**不属于** <see cref="IslandConfig"/>：这里的「恢复默认」不会动它。
        /// </summary>
        private void ResetPosition()
        {
            try
            {
                if (_resetPosition != null) { _resetPosition(); return; }
                _settings.Position = new IslandPosition();
                _settings.Save();
                _apply?.Invoke();
                Log.Write("位置已复位(设置窗口)：回到顶部居中");
            }
            catch (Exception ex) { Log.Error("SettingsWindow.ResetPosition", ex); }
        }

        private void Reset()
        {
            Theme.Config = IslandConfig.Default();
            _settings.Island = Theme.Config;
            // 控件跟着回到默认值（_suppress 避免逐个触发重建）
            _suppress = true;
            try
            {
                foreach (var reset in _resets.ToArray()) reset();
            }
            finally { _suppress = false; }
            Commit();
        }
    }
}
