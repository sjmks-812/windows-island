using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Island
{
    /// <summary>
    /// 展开面板 = 顶部图标 tab 行 + 当前页内容。
    /// 新增功能只要实现 IPage 并注册进来，切页只动画面板高度，不动窗口尺寸（窗口 resize 会漏旧表面）。
    /// </summary>
    internal sealed class PanelHost
    {
        private readonly IslandContext _ctx;
        private readonly Action<double, int> _animateHeight;   // (目标高度, 时长 ms)
        private readonly List<Func<IPage>> _factories = new List<Func<IPage>>();
        private readonly List<IPage> _pages = new List<IPage>();        private readonly Dictionary<string, FrameworkElement> _views = new Dictionary<string, FrameworkElement>();
        private readonly Dictionary<string, Border> _tabs = new Dictionary<string, Border>();
        private readonly Dictionary<string, Path> _tabIcons = new Dictionary<string, Path>();
        private readonly Dictionary<string, Ellipse> _tabBadges = new Dictionary<string, Ellipse>();
        private readonly StackPanel _tabRow;
        private readonly Border _dragHandle;
        private readonly Grid _pageHost;
        private readonly Grid _root;

        private string _currentId;
        private bool _expanded;

        /// <summary>tab 槽两侧内边距（槽宽 = 图标尺寸 + 2×这个值；14 → 32，与历史尺寸一致）。</summary>
        private const double TabIconPadX = 9.0;

        public PanelHost(IslandContext context, Action<double, int> animateHeight)
        {
            _ctx = context;
            _animateHeight = animateHeight;
            _currentId = _ctx.Settings != null ? _ctx.Settings.LastPage : "progress";

            _tabRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Height = Theme.TabRowHeight
            };

            // 拖动把手：tab 行外面套一层"整条宽、透明"的 Border。
            // 透明也必须给 Background，否则空白区不参与命中测试（点不中 = 拖不动）。
            // 高度/间距和原来的 tab 行完全一致（原来是 _tabRow 自己带 Margin.Bottom=TabGap），
            // 所以包一层之后面板总高不变。
            _dragHandle = new Border
            {
                Background = Brushes.Transparent,
                Height = Theme.TabRowHeight,
                Margin = new Thickness(0, 0, 0, Theme.TabGap),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = _tabRow
            };

            _pageHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top
            };

            _root = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, Theme.TabTopPad, 0, Theme.BottomPad)
            };
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_dragHandle, 0);
            Grid.SetRow(_pageHost, 1);
            _root.Children.Add(_dragHandle);
            _root.Children.Add(_pageHost);

            Register(() => new ProgressPage());
            Register(() => new PerfPage());
            Register(() => new ShelfPage());
            Register(() => new WirelessPage());
            Register(() => new MessagesPage());
        }

        public FrameworkElement Root { get { return _root; } }

        /// <summary>展开面板顶部的"拖动把手"（tab 行那一整条，含两侧空白）：外壳把拖动手势挂在这儿。</summary>
        public UIElement DragHandle { get { return _dragHandle; } }

        /// <summary>
        /// 这个命中对象算不算"拖动把手"：只有整条 tab 行本身（含两侧空白区）算。
        /// tab 的 <see cref="Border"/>、图标 <see cref="Path"/>、未读角标一律 false —— 点它们要切页/选中。
        /// 比"遍历祖先类型"可靠：页面里的 Border/Grid 不会被误判成把手。
        /// </summary>
        public bool IsDragHit(object source)
        {
            var dep = source as DependencyObject;
            if (dep == null) return false;
            return ReferenceEquals(dep, _dragHandle) || ReferenceEquals(dep, _tabRow);
        }

        public string CurrentId { get { return _currentId; } }

        public IPage CurrentPage
        {
            get
            {
                foreach (var p in _pages) if (p.Id == _currentId) return p;
                return _pages.Count > 0 ? _pages[0] : null;
            }
        }

        /// <summary>面板总高（含 tab 行与内边距）：直接测量视觉树，避免手算漏项导致"内容贴边"。</summary>
        public double TotalHeight
        {
            get
            {
                _root.Measure(new Size(Theme.ExpandedWidth, double.PositiveInfinity));
                double h = Math.Ceiling(_root.DesiredSize.Height);
                if (Environment.GetEnvironmentVariable("ISLAND_DEBUG_LAYOUT") == "1")
                {
                    var p = CurrentPage;
                    Log.Write("面板 h=" + h.ToString("F1") + " tab=" + _tabRow.DesiredSize.Height.ToString("F1")
                        + " 页=" + (p == null ? -1 : p.DesiredHeight).ToString("F1")
                        + " 页host=" + _pageHost.DesiredSize.Height.ToString("F1") + " id=" + _currentId);
                }
                return Math.Max(h, Theme.CollapsedHeight + 2);
            }
        }

        public void Register(Func<IPage> factory)
        {
            var page = factory();
            _factories.Add(factory);
            _pages.Add(page);
            var tab = BuildTab(page);
            _tabs[page.Id] = tab;
            _tabRow.Children.Add(tab);
            if (string.IsNullOrEmpty(_currentId)) _currentId = page.Id;
        }

        /// <summary>
        /// 外观参数变了之后调用：拆掉所有页面与 tab，按新尺寸/字号重建（页面内部定宽、字体都是构建期决定的）。
        /// </summary>
        public void Rebuild()
        {
            string current = _currentId;

            // 先让旧页面停下自己的采样/定时器，再拆视觉树（PerfPage 这类页面持有采样器）
            foreach (var p in _pages)
            {
                try
                {
                    p.IsVisible = false;
                    var disposable = p as IDisposable;
                    if (disposable != null) disposable.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Error("PanelHost.Rebuild.Dispose", ex);
                }
            }

            _pageHost.Children.Clear();
            _views.Clear();
            _tabRow.Children.Clear();
            _tabs.Clear();
            _tabIcons.Clear();
            _tabBadges.Clear();
            _pages.Clear();

            foreach (var f in _factories)
            {
                var page = f();
                _pages.Add(page);
                var tab = BuildTab(page);
                _tabs[page.Id] = tab;
                _tabRow.Children.Add(tab);
            }

            _root.Margin = new Thickness(0, Theme.TabTopPad, 0, Theme.BottomPad);
            _dragHandle.Margin = new Thickness(0, 0, 0, Theme.TabGap);
            _tabRow.Margin = new Thickness(0);

            _currentId = current;
            if (CurrentPage == null && _pages.Count > 0) _currentId = _pages[0].Id;
            var pageNow = CurrentPage;
            if (pageNow != null)
            {
                var view = EnsureBuilt(pageNow);
                view.Visibility = Visibility.Visible;
                view.Opacity = 1;
                pageNow.IsVisible = _expanded;
            }
            UpdateTabVisuals();
        }

        private Border BuildTab(IPage page)
        {
            // 图标尺寸可调（IslandConfig.TabIconSize 12–20）：图形按 14×14 设计坐标画，
            // 用 ScaleTransform 等比缩放（连笔宽一起放大），布局盒仍按图标尺寸给，
            // 这样 tab 槽宽 = 图标 + 两侧内边距（不再写死 32）。
            double iconSize = Theme.TabIconSize;
            if (iconSize < 12) iconSize = 12;
            if (iconSize > 20) iconSize = 20;
            const double iconDesign = 14.0;
            double iconScale = iconSize / iconDesign;

            var icon = new Path
            {
                Data = Geometry.Parse(IconData(page.Id)),
                Width = iconSize,
                Height = iconSize,
                Stretch = Stretch.None,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(iconScale, iconScale),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            // 图标 + 右上角未读点（消息页用）：角标是独立一层，位置跟着图标右上角算，不占布局
            double tabWidth = Math.Round(iconSize + TabIconPadX * 2);
            double badgeInsetX = Math.Max(1.0, Math.Round((tabWidth - iconSize) / 2) - 2);
            double badgeInsetY = Math.Max(1.0, Math.Round((Theme.TabRowHeight - iconSize) / 2) - 2);
            var badge = new Ellipse
            {
                Width = 6,
                Height = 6,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, badgeInsetY, badgeInsetX, 0),
                Fill = WeChatVisual.GreenBrush,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            var host = new Grid();
            host.Children.Add(icon);
            host.Children.Add(badge);
            _tabIcons[page.Id] = icon;
            _tabBadges[page.Id] = badge;

            var tab = new Border
            {
                Width = tabWidth,
                Height = Theme.TabRowHeight,
                Margin = new Thickness(3, 0, 3, 0),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                Child = host,
                ToolTip = page.Title
            };
            tab.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;             // 别再冒泡给胶囊的"钉住"逻辑
                SwitchTo(page.Id, true);
            };
            tab.MouseEnter += (s, e) => { if (page.Id != _currentId) tab.Background = Theme.Brush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)); };
            tab.MouseLeave += (s, e) => { if (page.Id != _currentId) tab.Background = Brushes.Transparent; };
            return tab;
        }

        private static string IconData(string id)
        {
            switch (id)
            {
                case "progress": return "M1,4 H13 M1,8 H10 M1,12 H12";
                case "perf": return "M1,12 V8 M6,12 V3 M11,12 V6";
                case "shelf": return "M1,5 H13 M2.5,5 V12 H11.5 V5";
                case "wireless": return "M7,3 V13 M7,3 L10.5,5.9 L3.5,10.1 M7,13 L10.5,10.1 L3.5,5.9";
                case "messages": return WeChatVisual.TabIcon;
                default: return "M1,4 H13 M1,8 H13 M1,12 H13";
            }
        }

        /// <summary>
        /// 空闲预热：先把还没访问过的页面建出来（第一次切页不用现场搭控件树），
        /// 再把各页面会用到的高度收集出来给外壳预热阴影位图（位图首次生成约 60ms，切页时现做会顿一下）。
        /// 返回的是"面板总高"候选值，调用方拿去 <see cref="IslandAnimator.Prewarm"/>。
        /// </summary>
        public List<double> Prewarm()
        {
            var heights = new List<double>();
            foreach (var page in _pages)
            {
                try
                {
                    // 和切页时一样"只量这一页"：临时让它可见、量完还原（空闲时做，不会闪）
                    var view = EnsureBuilt(page);
                    bool wasVisible = view.Visibility == Visibility.Visible;
                    if (!wasVisible) view.Visibility = Visibility.Visible;
                    heights.Add(HeightFor(view));
                    if (!wasVisible) view.Visibility = Visibility.Collapsed;
                }
                catch (Exception ex) { Log.Error("PanelHost.Prewarm", ex); }
            }
            return heights;
        }

        /// <summary>
        /// 切页时只按「目标页」量高度。旧页这几百毫秒还在淡出，若一起参与测量，Grid 会取两页里较高的那个，
        /// 于是「性能页 → 置物架」这种变矮的切换当场量不到变化，只能等下一秒 Render 轮询才发现（用户观感=缩放慢半拍）。
        /// 量的时候临时把非目标页收起来，量完立刻还原——同一帧内完成，不会闪。
        /// </summary>
        private double HeightFor(FrameworkElement targetView)
        {
            if (targetView == null) return TotalHeight;
            List<FrameworkElement> restore = null;
            foreach (var kv in _views)
            {
                if (ReferenceEquals(kv.Value, targetView)) continue;
                if (kv.Value.Visibility != Visibility.Visible) continue;
                kv.Value.Visibility = Visibility.Collapsed;
                if (restore == null) restore = new List<FrameworkElement>();
                restore.Add(kv.Value);
            }
            // Visibility 切换后必须显式作废测量：只在同一帧内连续切可见性时，WPF 的测量缓存
            // 可能还停留在"非目标页收起时"的结果（实测预热量出来全是 chrome 高度）。
            _root.InvalidateMeasure();
            _pageHost.InvalidateMeasure();
            double height = TotalHeight;
            if (restore != null) foreach (var v in restore) v.Visibility = Visibility.Visible;
            return height;
        }

        public void SwitchTo(string id, bool animate)
        {
            if (id == _currentId && _views.ContainsKey(id)) return;
            IPage target = null;
            foreach (var p in _pages) if (p.Id == id) target = p;
            if (target == null) return;

            FrameworkElement oldView = null;
            if (!string.IsNullOrEmpty(_currentId)) _views.TryGetValue(_currentId, out oldView);
            var oldPage = CurrentPage;
            if (oldPage != null && oldPage.Id != id) oldPage.IsVisible = false;

            _currentId = id;
            var newView = EnsureBuilt(target);
            UpdateTabVisuals();

            if (oldView != null && !ReferenceEquals(oldView, newView))
            {
                IslandAnimator.Fade(oldView, 0, Theme.Anim(60), 0);
                var old = oldView;
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Theme.Anim(70)) };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    FrameworkElement now;
                    if (!_views.TryGetValue(_currentId, out now) || !ReferenceEquals(now, old)) old.Visibility = Visibility.Collapsed;
                };
                timer.Start();
            }

            newView.Visibility = Visibility.Visible;
            newView.Opacity = 0;
            IslandAnimator.Fade(newView, 1, Theme.Anim(130), Theme.Anim(50));
            target.IsVisible = _expanded;

            if (animate)
            {
                // 切页高度动画也过帧率探针（ISLAND_PERF=1 时输出 PERF[tab:xxx]）
                PerfProbe.Begin("tab:" + id);
                // 只按目标页量高度：否则"切到矮页"要等下一次 1 秒轮询才缩（见 HeightFor 注释）
                _animateHeight(HeightFor(newView), Theme.Anim(170));
                var probeStop = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Theme.Anim(170) + 320) };
                probeStop.Tick += (s, e) => { probeStop.Stop(); PerfProbe.End(); };
                probeStop.Start();
            }
            if (_ctx.Settings != null)
            {
                _ctx.Settings.LastPage = id;
                _ctx.Settings.Save();
            }
        }

        /// <summary>
        /// 按注册顺序切到相邻页（滚轮切页用）：direction &gt; 0 = 下一页，&lt; 0 = 上一页，到头回绕。
        /// 和点击 tab 走同一条路径（SwitchTo 负责交叉淡入 + 高度动画 + 记住页面），
        /// 顺序取自 <see cref="Register"/> 的注册顺序，和 Daozai navigate_page 的"按可见页顺序循环"一致。
        /// </summary>
        /// <returns>切过去的页面 id；只有一页 / 方向为 0 / 目标就是当前页时返回 null。</returns>
        public string StepPage(int direction)
        {
            if (_pages.Count < 2 || direction == 0) return null;
            int index = 0;
            for (int i = 0; i < _pages.Count; i++) if (_pages[i].Id == _currentId) { index = i; break; }
            int next = ((index + direction) % _pages.Count + _pages.Count) % _pages.Count;
            string id = _pages[next].Id;
            if (id == _currentId) return null;
            SwitchTo(id, true);
            Log.Write("滚轮切页 -> " + id);
            return id;
        }

        private FrameworkElement EnsureBuilt(IPage page)
        {
            if (page == null) return new Grid();
            FrameworkElement view;
            if (_views.TryGetValue(page.Id, out view)) return view;

            view = page.Build(_ctx);
            view.Margin = new Thickness(Theme.PanelPaddingX, 0, Theme.PanelPaddingX, 0);
            view.Tag = page.Id;
            view.Visibility = Visibility.Collapsed;
            _views[page.Id] = view;
            _pageHost.Children.Add(view);
            return view;
        }

        private void UpdateTabVisuals()
        {
            foreach (var kv in _tabs)
            {
                bool active = kv.Key == _currentId;
                kv.Value.Background = active ? Theme.ChipBrush : Brushes.Transparent;
                Path path;
                if (_tabIcons.TryGetValue(kv.Key, out path) && path != null)
                {
                    path.Stroke = active ? Theme.TextPrimaryBrush : Theme.Brush(Color.FromArgb(0xFF, 0x7E, 0x7E, 0x88));
                }
            }
        }

        /// <summary>
        /// tab 右上角的未读点（目前只有「消息」页用）：<paramref name="count"/> &gt; 0 时显示。
        /// 只放一个小绿点不放数字——32×30 的 tab 下标不出可读的字，未读数在页面头部有文字。
        /// </summary>
        public void SetTabBadge(string id, int count)
        {
            Ellipse badge;
            if (!_tabBadges.TryGetValue(id, out badge) || badge == null) return;
            UiKit.SetVisible(badge, count > 0);
        }

        /// <summary>面板展开/收起时通知页面（页面据此启停自己的采样）。</summary>
        public void SetExpanded(bool expanded)
        {
            _expanded = expanded;
            var page = CurrentPage;
            if (page != null) page.IsVisible = expanded;
        }

        /// <summary>每秒一次的新快照，只喂给当前页。</summary>
        public void Update(StatusSnapshot snapshot)
        {
            var page = CurrentPage;
            if (page != null && page.IsVisible) page.Update(snapshot);
        }

        /// <summary>进度页的光晕点（呼吸特效用）；其它页返回空。</summary>
        public IEnumerable<Ellipse> CurrentHalos
        {
            get
            {
                var p = CurrentPage as ProgressPage;
                if (p != null) return p.Halos;
                return new Ellipse[0];
            }
        }

        /// <summary>启动时恢复上次的页面（不动画）。</summary>
        public void Restore(string id)
        {
            // last_page 记的是"上次停留页"，语义不变；这里只负责在它缺失/非法时回落到「默认页」设置
            string target = ValidId(id) ?? ValidId(Theme.DefaultPage);
            if (target == null) target = _pages.Count > 0 ? _pages[0].Id : null;
            if (target == null) return;
            if (target != id) Log.Write("恢复页面: " + (id ?? "null") + " -> " + target);
            SwitchTo(target, false);
        }

        /// <summary>页面是否已注册（未注册的 id 一律当非法，不要猜）。</summary>
        private string ValidId(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var p in _pages) if (p.Id == id) return id;
            return null;
        }
    }
}
