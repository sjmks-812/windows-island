using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Island
{
    /// <summary>
    /// 置物架页（参考 Daozai 的「置物架 | 剪贴板」）：顶部两个分栏，一个页面装两件事。
    ///
    /// - **置物架**：把文件/文件夹拖到岛上（或点「添加」）→ 只记路径，不复制文件；一行 5 个轮播，
    ///   点一下打开、右键菜单（打开 / 在文件夹中显示 / 复制路径 / 移除）、悬停出 ✕ 移除；滚轮翻看。
    /// - **剪贴板**：最近复制的文字（系统剪贴板监听，见 ClipboardWatcher），点一下再复制、
    ///   图钉固定（清空时保留）、✕ 删除；只记文字，敏感格式（密码管理器标记）自动跳过。
    ///
    /// 数据都在 <see cref="ShelfStore"/> / <see cref="ClipboardStore"/>，本页只负责画和收事件；
    /// 高度固定（<see cref="ContentHeight"/>），不靠窗口长高。
    /// </summary>
    internal sealed class ShelfPage : IPage, IDisposable
    {
        // ---- 布局常量 ----
        private const double HeaderH = 26;
        private const double HeaderGap = 8;
        private const double BodyH = 140;
        private const double FooterGap = 6;
        private const double FooterH = 18;
        /// <summary>置物架页内容总高（DIP）。比性能页矮，切换页面时面板会平滑缩一点。</summary>
        public const double ContentHeight = HeaderH + HeaderGap + BodyH + FooterGap + FooterH; // 198

        private const int FileSlots = 5;   // 一行 5 个位置（Daozai 同款轮播）
        private const int ClipRows = 6;    // 剪贴板一屏 6 行

        private int _tab;                  // 0 = 置物架（文件），1 = 剪贴板
        private int _first;                // 文件轮播起点
        private int _clipFirst;            // 剪贴板滚动起点
        private int _lastFileCount = -1;   // 用来判断"刚放进来新东西"，自动滚到可见
        private int _lastClipPush;         // 上次刷新看到的 ClipboardStore.PushVersion（满额后条数不变，不能靠条数判断新记录）

        private bool _visible;
        private bool _built;

        private IslandContext _ctx;
        private ShelfStore _shelf;
        private ClipboardStore _clip;
        private double _width;

        // ---- 控件 ----
        private Grid _root;
        private Border _tabShelf;
        private Border _tabClip;
        private TextBlock _tabShelfText;
        private TextBlock _tabClipText;
        private Grid _actions;
        private Grid _body;
        private Border _fileCard;
        private Border _clipCard;
        private Grid _fileRow;
        private Grid _emptyFile;
        private Grid _emptyClip;
        private TextBlock _emptyClipTitle;
        private TextBlock _emptyClipHint;
        private Border _clipEnableChip;
        private StackPanel _clipList;
        private TextBlock _hint;
        private Grid _dropOverlay;
        private ShelfGlow _dropGlow;
        private Rectangle _dropDashHalo;
        private Rectangle _dropDash;
        private FrameworkElement _dropBadge;
        private readonly TranslateTransform _dropBob = new TranslateTransform(0, 0);
        private TextBlock _dropText;
        private readonly DispatcherTimer _dropTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        private double _dropPhase;

        private bool _clearArmed;
        // 拖出（置物架 → 资源管理器）：按下记录起点，移动超过系统阈值就开始 OLE 拖放
        private bool _dragArmed;
        private Point _dragOrigin;
        private string _dragPath;
        private FrameworkElement _dragSlot;
        private DateTime _lastDragOut = DateTime.MinValue;
        private readonly DispatcherTimer _clearArmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        private readonly DispatcherTimer _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };

        public ShelfPage()
        {
            _clearArmTimer.Tick += (s, e) => { _clearArmTimer.Stop(); _clearArmed = false; RebuildActions(); };
            _hintTimer.Tick += (s, e) => { _hintTimer.Stop(); RefreshFooter(); };
            _dropTick.Tick += (s, e) => OnDropTick();
        }

        public string Id { get { return "shelf"; } }
        public string Title { get { return "置物架"; } }
        public double DesiredHeight { get { return ContentHeight; } }

        public bool IsVisible
        {
            get { return _visible; }
            set
            {
                if (_visible == value) return;
                _visible = value;
                if (value) Refresh();
            }
        }

        // ===================== 构建 =====================

        public FrameworkElement Build(IslandContext context)
        {
            _ctx = context;
            _shelf = context.Shelf;
            _clip = context.Clipboard;
            _lastClipPush = _clip != null ? _clip.PushVersion : 0;
            _width = Theme.ExpandedWidth - Theme.PanelPaddingX * 2;
            _tab = _ctx.Settings != null ? Math.Max(0, Math.Min(1, _ctx.Settings.ShelfTab)) : 0;
            _clearArmed = false;

            _root = new Grid
            {
                Width = _width,
                VerticalAlignment = VerticalAlignment.Top,
                Background = Brushes.Transparent
            };
            _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderH) });
            _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderGap) });
            _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(BodyH) });
            _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FooterGap) });
            _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FooterH) });

            var header = BuildHeader();
            Grid.SetRow(header, 0);
            _root.Children.Add(header);

            _body = new Grid();
            _body.MouseWheel += OnBodyWheel;
            _body.MouseMove += OnBodyMouseMove;

            _fileCard = BuildFileCard();
            _clipCard = BuildClipCard();
            _body.Children.Add(_fileCard);
            _body.Children.Add(_clipCard);
            Grid.SetRow(_body, 2);
            _root.Children.Add(_body);

            _hint = Txt("", 10.5, Theme.TextFaintBrush);
            _hint.HorizontalAlignment = HorizontalAlignment.Center;
            _hint.TextAlignment = TextAlignment.Center;
            _hint.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetRow(_hint, 4);
            _root.Children.Add(_hint);

            if (_shelf != null) _shelf.Changed += OnShelfChanged;
            if (_clip != null) _clip.Changed += OnClipChanged;

            _built = true;
            Refresh();
            return _root;
        }

        private Grid BuildHeader()
        {
            var header = new Grid();

            // 左侧「置物架 | 剪贴板」分栏（Daozai 同款：选中是浅色胶囊）
            var tabs = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            _tabShelfText = Txt("置物架", 12, Theme.TextPrimaryBrush, FontWeights.SemiBold);
            _tabShelf = TabChip(_tabShelfText, () => SwitchTab(0));
            _tabClipText = Txt("剪贴板", 12, Theme.TextMetaBrush, FontWeights.SemiBold);
            _tabClip = TabChip(_tabClipText, () => SwitchTab(1));
            tabs.Children.Add(_tabShelf);
            tabs.Children.Add(_tabClip);
            header.Children.Add(tabs);

            // 右侧动作（添加/清空），内容随分栏重建
            _actions = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            header.Children.Add(_actions);

            return header;
        }

        private static Border TabChip(TextBlock text, Action onClick)
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 4, 0),
                Background = Brushes.Transparent,
                Child = text
            };
            border.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return border;
        }

        private Border BuildFileCard()
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = CardBackground(),
                BorderBrush = CardStroke(),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(5, 3, 5, 3)
            };

            var inner = new Grid();
            _fileRow = new Grid();
            for (int i = 0; i < FileSlots; i++)
                _fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inner.Children.Add(_fileRow);

            _emptyFile = BuildEmptyFile();
            inner.Children.Add(_emptyFile);

            _dropOverlay = BuildDropOverlay();
            inner.Children.Add(_dropOverlay);

            card.Child = inner;
            return card;
        }

        private Grid BuildEmptyFile()
        {
            var host = new Grid { IsHitTestVisible = false };

            // 柔光垫在图标后面（作为背景层，不参与 StackPanel 布局，避免把提示文字挤出卡片）
            host.Children.Add(new Border
            {
                Width = 150,
                Height = 92,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 20),
                Background = SoftGlowBrush(0x32)
            });
            AddDashedBox(host, new Thickness(9, 5, 9, 5));

            var stack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            stack.Children.Add(Glyph(TrayGlyph, 26, Theme.TextPrimaryBrush, 1.5));
            var title = Txt("把文件拖到这儿", 12, Theme.TextPrimaryBrush, FontWeights.SemiBold);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            title.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(title);
            var hint = Txt("只记位置，不复制文件 · 点一下打开", 10, Theme.TextFaintBrush);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            hint.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(hint);
            host.Children.Add(stack);
            return host;
        }

        /// <summary>空态虚线框：外面一层淡淡的发光虚线 + 里面一条细亮虚线。</summary>
        private static void AddDashedBox(Grid host, Thickness margin)
        {
            host.Children.Add(new Rectangle
            {
                Margin = margin,
                RadiusX = 10,
                RadiusY = 10,
                Stroke = Theme.Brush(Color.FromArgb(0x24, 0x9F, 0xD0, 0xFF)),
                StrokeThickness = 3.4,
                StrokeDashArray = new DoubleCollection(new double[] { 3.0, 2.6 }),
                Fill = null,
                IsHitTestVisible = false
            });
            host.Children.Add(new Rectangle
            {
                Margin = margin,
                RadiusX = 10,
                RadiusY = 10,
                Stroke = Theme.Brush(Color.FromArgb(0x66, 0xE6, 0xEE, 0xFF)),
                StrokeThickness = 1.1,
                StrokeDashArray = new DoubleCollection(new double[] { 3.0, 2.6 }),
                Fill = null,
                IsHitTestVisible = false
            });
        }

        private Border BuildClipCard()
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = CardBackground(),
                BorderBrush = CardStroke(),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 5, 6, 5),
                Visibility = Visibility.Collapsed
            };

            var inner = new Grid();
            _clipList = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            inner.Children.Add(_clipList);
            _emptyClip = BuildEmptyClip();
            inner.Children.Add(_emptyClip);
            card.Child = inner;
            return card;
        }

        private Grid BuildEmptyClip()
        {
            var host = new Grid();
            host.Children.Add(new Border
            {
                Width = 150,
                Height = 92,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 22),
                Background = SoftGlowBrush(0x2E)
            });
            AddDashedBox(host, new Thickness(9, 5, 9, 5));

            var stack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            stack.Children.Add(Glyph(ClipboardGlyph, 24, Theme.TextPrimaryBrush, 1.5));
            _emptyClipTitle = Txt("复制的文字会出现在这里", 12, Theme.TextPrimaryBrush, FontWeights.SemiBold);
            _emptyClipTitle.HorizontalAlignment = HorizontalAlignment.Center;
            _emptyClipTitle.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(_emptyClipTitle);
            _emptyClipHint = Txt("记录保存在本机，重新打开仍可查看", 10, Theme.TextFaintBrush);
            _emptyClipHint.HorizontalAlignment = HorizontalAlignment.Center;
            _emptyClipHint.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(_emptyClipHint);

            _clipEnableChip = Chip("开启", () => { if (_clip != null) _clip.Enabled = true; });
            _clipEnableChip.HorizontalAlignment = HorizontalAlignment.Center;
            _clipEnableChip.Margin = new Thickness(0, 7, 0, 0);
            _clipEnableChip.Visibility = Visibility.Collapsed;
            stack.Children.Add(_clipEnableChip);

            host.Children.Add(stack);
            return host;
        }

        /// <summary>
        /// 拖放遮罩（参考 Daozai 的 drag_overlay）：半透明暗幕 + **跟着光标走的柔光** +
        /// **流动虚线框**（虚线光晕 + 细亮线两层）+ 上下轻跳的托盘徽标 + 带微光的提示文字。
        /// 只在外来文件悬停时显示，动画节拍 50ms，隐藏即停表（不影响常态 CPU）。
        /// </summary>
        private Grid BuildDropOverlay()
        {
            var host = new Grid { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            host.SizeChanged += (s, e) => UpdateDropClip();

            // 1) 暗幕：半透明（能隐约看到下面的文件/空态），不是一块死黑
            var veil = new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = DropVeilBrush()
            };
            host.Children.Add(veil);

            // 2) 光标柔光（径向渐变，位置每帧更新；Host 的圆角裁剪保证不溢出）
            _dropGlow = new ShelfGlow { Radius = 150, Strength = 1.0, IsHitTestVisible = false };
            host.Children.Add(_dropGlow);

            // 3) 流动虚线框：外面一层粗的淡光晕 + 里面一条细亮线（比单层虚线更有"发光"感）
            _dropDashHalo = DashedRing(new Thickness(5), 0x44, 0xD8, 0xE8, 0xFF, 4.6, 1.0);
            host.Children.Add(_dropDashHalo);
            _dropDash = DashedRing(new Thickness(5), 0xF2, 0xEC, 0xF4, 0xFF, 1.4, 1.0);
            host.Children.Add(_dropDash);

            // 4) 托盘徽标（带底光，上下轻跳）+ 文案（带冷色微光）
            var badgeHost = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, RenderTransform = _dropBob };
            badgeHost.Children.Add(new Border
            {
                Width = 132,
                Height = 82,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = SoftGlowBrush(0x5C)
            });
            var badge = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(12),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Theme.Brush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
                BorderBrush = Theme.Brush(Color.FromArgb(0x5A, 0xBF, 0xDC, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = Glyph(TrayGlyph, 24, Theme.TextPrimaryBrush, 1.8)
            };
            badgeHost.Children.Add(badge);
            _dropBadge = badgeHost;

            var stack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            stack.Children.Add(badgeHost);
            _dropText = Txt("松手放进置物架", 13, Theme.TextPrimaryBrush, FontWeights.SemiBold);
            _dropText.HorizontalAlignment = HorizontalAlignment.Center;
            _dropText.Margin = new Thickness(0, 10, 0, 0);
            // 文字微光：只在拖拽时存在，开销可忽略
            _dropText.Effect = new DropShadowEffect
            {
                Color = Color.FromRgb(0x9F, 0xD0, 0xFF),
                BlurRadius = 18,
                ShadowDepth = 0,
                Opacity = 0.95
            };
            stack.Children.Add(_dropText);
            host.Children.Add(stack);
            return host;
        }

        private void UpdateDropClip()
        {
            if (_dropOverlay == null) return;
            double w = _dropOverlay.ActualWidth;
            double h = _dropOverlay.ActualHeight;
            _dropOverlay.Clip = (w > 1 && h > 1) ? new RectangleGeometry(new Rect(0, 0, w, h), 11, 11) : null;
        }

        private void StartDropAnimation()
        {
            if (_dropTick.IsEnabled) return;
            _dropPhase = 0;
            _dropOverlay.Visibility = Visibility.Visible;
            UpdateDropClip();
            UpdateDropCursor();
            _dropTick.Start();
        }

        private void StopDropAnimation()
        {
            if (_dropTick.IsEnabled) _dropTick.Stop();
        }

        private void OnDropTick()
        {
            _dropPhase += 0.05;
            // 虚线流动：DashArray 与 DashOffset 的单位都是"线宽倍数"，周期 = 3.0 + 2.6
            double offset = -((_dropPhase * 6.0) % 5.6);
            if (_dropDash != null) _dropDash.StrokeDashOffset = offset;
            if (_dropDashHalo != null) _dropDashHalo.StrokeDashOffset = offset;
            // 托盘轻跳（±3px）
            _dropBob.Y = Math.Sin(_dropPhase * 4.6) * 3.0;
            UpdateDropCursor();
        }

        /// <summary>把"光标跟光"放到光标处（纯 Win32 取光标 + 控件原点换算，避免 PointFromScreen 触发布局）。</summary>
        private void UpdateDropCursor()
        {
            if (_dropGlow == null || _dropOverlay == null || _dropOverlay.ActualWidth < 1) return;
            try
            {
                Native.POINT p;
                if (!Native.TryGetCursorPos(out p)) { _dropGlow.HasCenter = false; _dropGlow.InvalidateVisual(); return; }

                Point origin = _dropOverlay.PointToScreen(new Point(0, 0));
                double scale = _ctx != null && _ctx.DpiScale != null ? _ctx.DpiScale() : 1.0;
                if (scale <= 0) scale = 1.0;

                double x = (p.X - origin.X) / scale;
                double y = (p.Y - origin.Y) / scale;
                double w = _dropOverlay.ActualWidth;
                double h = _dropOverlay.ActualHeight;
                if (x < -24 || y < -24 || x > w + 24 || y > h + 24)
                {
                    _dropGlow.HasCenter = false;
                }
                else
                {
                    _dropGlow.Center = new Point(
                        Math.Max(12, Math.Min(w - 12, x)),
                        Math.Max(12, Math.Min(h - 12, y)));
                    _dropGlow.Radius = Math.Max(96, Math.Min(180, Math.Min(w, h) * 0.95));
                    _dropGlow.HasCenter = true;
                }
                _dropGlow.InvalidateVisual();
            }
            catch (Exception ex) { Log.Error("ShelfPage.UpdateDropCursor", ex); }
        }

        private static Brush DropVeilBrush()
        {
            var b = new LinearGradientBrush(
                Color.FromArgb(0xC4, 0x0B, 0x0C, 0x12),
                Color.FromArgb(0xD8, 0x06, 0x07, 0x0B),
                new Point(0.5, 0), new Point(0.5, 1));
            b.Freeze();
            return b;
        }

        /// <summary>冷蓝白柔光（Daozai glow 同色调）。中心 alpha 由调用方给。</summary>
        private static Brush SoftGlowBrush(byte centerAlpha)
        {
            var b = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.5),
                Center = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5
            };
            b.GradientStops.Add(new GradientStop(Color.FromArgb(centerAlpha, 0x8F, 0xC6, 0xFF), 0.00));
            b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(centerAlpha * 0x40 / 0xFF), 0x78, 0xB0, 0xFF), 0.45));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x60, 0x90, 0xFF), 1.00));
            b.Freeze();
            return b;
        }

        private static Rectangle DashedRing(Thickness margin, byte alpha, byte r, byte g, byte b2, double thickness, double dash)
        {
            return new Rectangle
            {
                Margin = margin,
                RadiusX = 10,
                RadiusY = 10,
                Stroke = Theme.Brush(Color.FromArgb(alpha, r, g, b2)),
                StrokeThickness = thickness,
                StrokeDashArray = new DoubleCollection(new double[] { 3.0 * dash, 2.6 * dash }),
                Fill = null,
                IsHitTestVisible = false
            };
        }

        // ===================== 刷新 =====================

        private void OnShelfChanged()
        {
            try { if (_built) Refresh(); }
            catch (Exception ex) { Log.Error("ShelfPage.OnShelfChanged", ex); }
        }

        private void OnClipChanged()
        {
            try { if (_built) Refresh(); }
            catch (Exception ex) { Log.Error("ShelfPage.OnClipChanged", ex); }
        }

        private void Refresh()
        {
            if (!_built || _root == null) return;
            bool dragging = _shelf != null && _shelf.DragActive;

            // 拖文件进来时强制回到"置物架"分栏（和 Daozai 一致；不落盘，只影响这次悬停）
            if (dragging && _tab == 1) _tab = 0;
            if (dragging) _dropText.Text = "松手放进置物架";

            UpdateTabVisuals();
            RebuildActions();

            bool fileMode = _tab == 0;
            UiKit.SetVisible(_fileCard, fileMode);
            UiKit.SetVisible(_clipCard, !fileMode);

            if (fileMode) RefreshFiles();
            else RefreshClipboard();

            bool showDrop = dragging && fileMode;
            UiKit.SetVisible(_dropOverlay, showDrop);
            if (showDrop) StartDropAnimation();
            else StopDropAnimation();

            RefreshFooter();
        }

        private void UpdateTabVisuals()
        {
            bool fileMode = _tab == 0;
            if (_tabShelf != null)
            {
                _tabShelf.Background = fileMode ? Theme.ChipBrush : Brushes.Transparent;
                UiKit.SetForeground(_tabShelfText, fileMode ? Theme.TextPrimaryBrush : Theme.TextMetaBrush);
            }
            if (_tabClip != null)
            {
                _tabClip.Background = fileMode ? Brushes.Transparent : Theme.ChipBrush;
                UiKit.SetForeground(_tabClipText, fileMode ? Theme.TextMetaBrush : Theme.TextPrimaryBrush);
            }
        }

        private void RebuildActions()
        {
            if (_actions == null) return;
            _actions.Children.Clear();
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (_tab == 0)
            {
                int n = _shelf == null ? 0 : _shelf.Items.Count;
                if (n > 0) row.Children.Add(ClearChip());
                row.Children.Add(Chip("添加", PickFiles));
            }
            else
            {
                int recent = _clip == null ? 0 : _clip.RecentCount;
                if (recent > 0) row.Children.Add(ClearChip());
            }

            _actions.Children.Add(row);
        }

        private Border ClearChip()
        {
            return Chip(_clearArmed ? "确认吗" : "清空", OnClearClicked, _clearArmed);
        }

        private void OnClearClicked()
        {
            Log.Write("置物架 清空按钮 clicked armed=" + _clearArmed + " tab=" + _tab);
            if (!_clearArmed)
            {
                _clearArmed = true;
                _clearArmTimer.Stop();
                _clearArmTimer.Start();
                RebuildActions();
                return;
            }
            _clearArmed = false;
            _clearArmTimer.Stop();
            if (_tab == 0)
            {
                if (_shelf != null) _shelf.Clear();
                FlashHint("置物架已清空（文件本身没动）");
            }
            else
            {
                if (_clip != null) _clip.ClearRecent();
                FlashHint("剪贴板已清空（固定的保留）");
            }
            _first = 0;
            _clipFirst = 0;
            Refresh();
        }

        private Border Chip(string text, Action onClick, bool armed = false)
        {
            Brush baseBg = armed
                ? Theme.Brush(Color.FromArgb(0xE0, 0x7A, 0x22, 0x2C))
                : Theme.ChipBrush;
            Brush hoverBg = Theme.Brush(armed
                ? Color.FromArgb(0xFF, 0x8A, 0x2A, 0x34)
                : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));

            var tb = Txt(text, 11, Theme.TextBodyBrush);
            var chip = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 3, 9, 4),
                Margin = new Thickness(6, 0, 0, 0),
                Background = baseBg,
                Child = tb
            };
            chip.MouseEnter += (s, e) => chip.Background = hoverBg;
            chip.MouseLeave += (s, e) => chip.Background = baseBg;
            chip.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return chip;
        }

        // ---------- 文件轮播 ----------

        private void RefreshFiles()
        {
            int n = _shelf == null ? 0 : _shelf.Items.Count;
            int maxFirst = Math.Max(0, n - FileSlots);
            _first = Math.Max(0, Math.Min(_first, maxFirst));
            // 刚拖进来/添加了新文件：滚到最后一页让它可见；首次构建不动（启动时显示最前面）
            if (_lastFileCount >= 0 && n > _lastFileCount) _first = maxFirst;
            _lastFileCount = n;

            _fileRow.Children.Clear();
            UiKit.SetVisible(_fileRow, n > 0);
            // 拖拽遮罩盖住卡片时不需要空态文案（遮罩自己有一行提示）
            bool dragging = _shelf != null && _shelf.DragActive;
            UiKit.SetVisible(_emptyFile, n == 0 && !dragging);

            if (n == 0) return;

            double slotW = _width / FileSlots;
            for (int k = 0; k < FileSlots; k++)
            {
                int index = _first + k;
                FrameworkElement cell;
                if (index < n) cell = BuildFileSlot(_shelf.Items[index], slotW, index);
                else cell = new Grid();
                Grid.SetColumn(cell, k);
                _fileRow.Children.Add(cell);
            }
        }

        private FrameworkElement BuildFileSlot(string path, double slotW, int index)
        {
            bool exists = FileIcons.Exists(path);

            var slot = new Grid { Margin = new Thickness(2, 0, 2, 0), Background = Brushes.Transparent };
            var hover = new Border { CornerRadius = new CornerRadius(10), Background = Brushes.Transparent };
            slot.Children.Add(hover);

            var stack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            ImageSource icon = FileIcons.Icon(path);
            if (icon != null)
            {
                var image = new Image
                {
                    Source = icon,
                    Width = 38,
                    Height = 38,
                    Stretch = Stretch.Uniform,
                    Opacity = exists ? 1.0 : 0.45
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                image.HorizontalAlignment = HorizontalAlignment.Center;
                stack.Children.Add(image);
            }
            else
            {
                var fallback = new Border
                {
                    Width = 34,
                    Height = 34,
                    CornerRadius = new CornerRadius(9),
                    Background = Theme.ChipBrush,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                var ch = Txt(ShortLetter(path), 14, Theme.TextMetaBrush, FontWeights.Bold);
                ch.HorizontalAlignment = HorizontalAlignment.Center;
                ch.VerticalAlignment = VerticalAlignment.Center;
                fallback.Child = ch;
                stack.Children.Add(fallback);
            }

            var name = Txt(FileIcons.DisplayName(path), 11.5, exists ? Theme.TextBodyBrush : Theme.TextFaintBrush, FontWeights.SemiBold);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.TextAlignment = TextAlignment.Center;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.MaxWidth = Math.Max(48, slotW - 10);
            name.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(name);

            var meta = Txt(FileIcons.Meta(path), 10, Theme.TextFaintBrush);
            meta.HorizontalAlignment = HorizontalAlignment.Center;
            meta.Margin = new Thickness(0, 2, 0, 0);
            stack.Children.Add(meta);

            slot.Children.Add(stack);

            var close = CloseButton();
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.VerticalAlignment = VerticalAlignment.Top;
            close.Margin = new Thickness(0, 1, 1, 0);
            close.Visibility = Visibility.Collapsed;
            close.MouseLeftButtonDown += (s, e) => { _dragArmed = false; e.Handled = true; };
            close.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_shelf != null) _shelf.Remove(path);
            };
            slot.Children.Add(close);

            // 按住拖动 = 把文件拖出置物架（松手在资源管理器里就是复制/移动）
            slot.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton != MouseButton.Left) return;
                _dragArmed = true;
                _dragPath = path;
                _dragSlot = slot;
                _dragOrigin = e.GetPosition(_body);
            };
            slot.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                bool wasArmed = _dragArmed;
                _dragArmed = false;
                _dragPath = null;
                _dragSlot = null;
                // 刚拖出过（松手落在资源管理器时也可能补一个 MouseUp）就别当成"点一下打开"
                if (wasArmed && (DateTime.UtcNow - _lastDragOut).TotalMilliseconds < 400) return;
                OpenPath(path);
            };

            slot.MouseEnter += (s, e) =>
            {
                hover.Background = SlotHoverBrush;
                close.Visibility = Visibility.Visible;
            };
            slot.MouseLeave += (s, e) =>
            {
                hover.Background = Brushes.Transparent;
                close.Visibility = Visibility.Collapsed;
            };
            slot.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                ShowFileMenu(slot, path);
            };
            return slot;
        }

        /// <summary>
        /// 在置物架里按住文件后移动超过系统拖拽阈值 → 开始把文件拖出去（我们当 OLE 拖放源）。
        /// 松手落在资源管理器/桌面 = 复制或移动过去（Explorer 自己按 Ctrl/同盘决定），落回岛内 = 取消。
        /// </summary>
        private void OnBodyMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragArmed) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _dragArmed = false;
                _dragPath = null;
                _dragSlot = null;
                return;
            }
            if (_dragPath == null) return;

            Point p = e.GetPosition(_body);
            double dx = Math.Abs(p.X - _dragOrigin.X);
            double dy = Math.Abs(p.Y - _dragOrigin.Y);
            if (dx < SystemParameters.MinimumHorizontalDragDistance && dy < SystemParameters.MinimumVerticalDragDistance) return;

            string path = _dragPath;
            FrameworkElement source = _dragSlot != null ? _dragSlot : (FrameworkElement)_body;
            _dragArmed = false;
            _dragPath = null;
            _dragSlot = null;
            StartDragOut(source, path);
        }

        private void StartDragOut(FrameworkElement source, string path)
        {
            _lastDragOut = DateTime.UtcNow;
            DragDropEffects effects = DragDropEffects.None;
            bool started = false;
            try
            {
                if (!FileIcons.Exists(path))
                {
                    FlashHint("文件已丢失，没法拖出");
                    Refresh();
                    return;
                }

                var data = new DataObject();
                data.SetData(DataFormats.FileDrop, new string[] { path });
                // 让壳的 DragEnter/Drop 忽略这次拖拽（它是我们自己的拖出，不是拖入）
                if (_shelf != null) _shelf.DragOutActive = true;
                started = true;
                Log.Write("置物架拖出开始 " + path);
                effects = DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Move);
                Log.Write("置物架拖出结束 effects=" + effects);
            }
            catch (Exception ex) { Log.Error("ShelfPage.StartDragOut", ex); }
            finally
            {
                if (_shelf != null) _shelf.DragOutActive = false;
                _lastDragOut = DateTime.UtcNow;
                try
                {
                    FileIcons.Forget(path);
                    if (started && effects != DragDropEffects.None && !FileIcons.Exists(path))
                    {
                        // Move 到别处：原路径已经失效，直接从置物架移除，别留一条"已丢失"
                        if (_shelf != null) _shelf.Remove(path);
                        FlashHint("已移出置物架（原文件搬走了）");
                    }
                    else
                    {
                        Refresh();
                        if (started && effects != DragDropEffects.None) FlashHint("已拖到目标位置");
                    }
                }
                catch (Exception ex) { Log.Error("ShelfPage.StartDragOut.Cleanup", ex); }
            }
        }

        private void ShowFileMenu(FrameworkElement target, string path)
        {
            var menu = new ContextMenu();
            menu.Items.Add(MenuItemOf("打开", () => OpenPath(path)));
            menu.Items.Add(MenuItemOf("在文件夹中显示", () => RevealPath(path)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItemOf("复制完整路径", () => SetClipboardText(path)));
            menu.Items.Add(MenuItemOf("从置物架移除", () =>
            {
                FileIcons.Forget(path);
                if (_shelf != null) _shelf.Remove(path);
            }));
            menu.PlacementTarget = target;
            menu.IsOpen = true;
        }

        private static MenuItem MenuItemOf(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (s, e) => action();
            return item;
        }

        // ---------- 剪贴板 ----------

        private void RefreshClipboard()
        {
            bool enabled = _clip != null && _clip.Enabled;
            int n = _clip == null ? 0 : _clip.Items.Count;
            int maxFirst = Math.Max(0, n - ClipRows);

            // 有新记录（新复制，或旧条目被重新提到最前）就把最新一条滚进可见范围。
            // 不能靠"条数变多"判断：未固定满 30 条后 n 一直是 30，旧逻辑会停在原来的滚动位置，
            // 新记录插在顶部却看不到。固定项不占名额但排在前面，必要时滚过固定区让新记录露出来。
            int pushVersion = _clip == null ? 0 : _clip.PushVersion;
            if (pushVersion != _lastClipPush && enabled)
            {
                int newest = 0;
                while (newest < n && _clip.Items[newest].Pinned) newest++;
                if (newest < n) _clipFirst = newest < ClipRows ? 0 : Math.Min(newest, maxFirst);
            }
            _lastClipPush = pushVersion;

            _clipFirst = Math.Max(0, Math.Min(_clipFirst, maxFirst));

            _clipList.Children.Clear();

            if (!enabled)
            {
                UiKit.SetVisible(_emptyClip, true);
                UiKit.SetText(_emptyClipTitle, "剪贴板记录已关闭");
                UiKit.SetText(_emptyClipHint, "开启后，最近复制的文字会出现在这里");
                UiKit.SetVisible(_clipEnableChip, true);
                return;
            }

            UiKit.SetVisible(_emptyClip, n == 0);
            if (n == 0)
            {
                UiKit.SetText(_emptyClipTitle, "复制的文字会出现在这里");
                UiKit.SetText(_emptyClipHint, "记录保存在本机，重新打开仍可查看");
                UiKit.SetVisible(_clipEnableChip, false);
                return;
            }

            for (int row = 0; row < ClipRows; row++)
            {
                int index = _clipFirst + row;
                if (index >= n) break;
                _clipList.Children.Add(BuildClipRow(index, _clip.Items[index]));
            }
        }

        private FrameworkElement BuildClipRow(int index, ClipboardStore.Item item)
        {
            var row = new Border
            {
                Height = 22,
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                Padding = new Thickness(5, 0, 3, 0)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(15) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

            // 图钉（固定 = 蓝色书签，未固定 = 灰点）
            var marker = new Grid { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
            if (item.Pinned)
            {
                var pin = FilledGlyph(BookmarkGlyph, 10, Theme.BlueBrush);
                pin.VerticalAlignment = VerticalAlignment.Center;
                pin.HorizontalAlignment = HorizontalAlignment.Center;
                marker.Children.Add(pin);
            }
            else
            {
                var dot = new Ellipse { Width = 4.5, Height = 4.5, Fill = Theme.Brush(Color.FromArgb(0xFF, 0x6E, 0x6E, 0x7A)) };
                dot.VerticalAlignment = VerticalAlignment.Center;
                dot.HorizontalAlignment = HorizontalAlignment.Center;
                marker.Children.Add(dot);
            }
            Grid.SetColumn(marker, 0);
            grid.Children.Add(marker);

            var text = Txt(ClipboardStore.Preview(item.Text), 11.5, Theme.Brush(Color.FromArgb(0xFF, 0xE9, 0xE9, 0xEF)));
            text.Margin = new Thickness(4, 0, 8, 0);
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            text.VerticalAlignment = VerticalAlignment.Center;
            text.TextAlignment = TextAlignment.Left;
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var time = Txt(item.At, 9.5, Theme.TextFaintBrush);
            time.VerticalAlignment = VerticalAlignment.Center;
            time.TextAlignment = TextAlignment.Right;
            time.Margin = new Thickness(0, 0, 4, 0);
            Grid.SetColumn(time, 2);
            grid.Children.Add(time);

            // 右侧两个小按钮：固定 / 删除
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.55
            };
            var pinButton = IconButton(BookmarkGlyph, 10, item.Pinned ? Theme.BlueBrush : Theme.TextFaintBrush,
                item.Pinned ? "取消固定" : "固定（清空时保留）", item.Pinned);
            pinButton.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_clip != null && !_clip.TogglePin(index)) FlashHint("最多固定 " + ClipboardStore.MaxPinned + " 条");
            };
            var delButton = IconButton(CloseGlyph, 9, Theme.TextFaintBrush, "删除这条记录");
            delButton.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_clip != null) _clip.Remove(index);
            };
            buttons.Children.Add(pinButton);
            buttons.Children.Add(delButton);
            Grid.SetColumn(buttons, 3);
            grid.Children.Add(buttons);

            row.Child = grid;
            row.MouseEnter += (s, e) =>
            {
                row.Background = Theme.Brush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
                buttons.Opacity = 1.0;
            };
            row.MouseLeave += (s, e) =>
            {
                row.Background = Brushes.Transparent;
                buttons.Opacity = 0.55;
            };
            row.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_clip != null && _clip.Copy(index)) FlashHint("已复制到剪贴板");
                else FlashHint("复制失败，请重试");
            };
            return row;
        }

        private FrameworkElement IconButton(string glyph, double size, Brush brush, string tip, bool filled = false)
        {
            var host = new Grid { Width = 16, Height = 16, Background = Brushes.Transparent, ToolTip = tip };
            Path path = filled ? FilledGlyph(glyph, size, brush) : Glyph(glyph, size, brush, 1.3);
            path.HorizontalAlignment = HorizontalAlignment.Center;
            path.VerticalAlignment = VerticalAlignment.Center;
            host.Children.Add(path);
            return host;
        }

        /// <summary>
        /// 滚轮：内容溢出时先滚动列表（滚到头就停在边界，不翻页）；内容不溢出时**不标记 Handled**，
        /// 让事件继续冒泡到外壳去做"滚轮切 tab"（和 Daozai 一致：列表优先、空内容翻页）。
        /// 注意别反过来——无条件 Handled 会让置物架/剪贴板页永远滚不出切页。
        /// </summary>
        private void OnBodyWheel(object sender, MouseWheelEventArgs e)
        {
            int n = _tab == 0
                ? (_shelf == null ? 0 : _shelf.Items.Count)
                : (_clip == null ? 0 : _clip.Items.Count);
            int maxFirst = Math.Max(0, n - (_tab == 0 ? FileSlots : ClipRows));
            if (maxFirst == 0) return;   // 没溢出：交给外壳切页

            e.Handled = true;
            int delta = e.Delta < 0 ? 1 : -1;
            if (_tab == 0)
            {
                int next = Math.Max(0, Math.Min(maxFirst, _first + delta));
                if (next == _first) return;
                _first = next;
                RefreshFiles();
                RefreshFooter();
            }
            else
            {
                int next = Math.Max(0, Math.Min(maxFirst, _clipFirst + delta));
                if (next == _clipFirst) return;
                _clipFirst = next;
                RefreshClipboard();
                RefreshFooter();
            }
        }

        // ===================== 分栏 / 页脚 =====================

        private void SwitchTab(int tab)
        {
            SetTab(tab);
        }

        private void SetTab(int tab)
        {
            if (_tab == tab) return;
            _tab = tab;
            _clearArmed = false;
            _clearArmTimer.Stop();
            if (_ctx != null && _ctx.Settings != null)
            {
                _ctx.Settings.ShelfTab = tab;
                _ctx.Settings.Save();
            }
            Refresh();
        }

        private void RefreshFooter()
        {
            if (_hint == null) return;
            if (_tab == 0)
            {
                int n = _shelf == null ? 0 : _shelf.Items.Count;
                if (n == 0) UiKit.SetText(_hint, "拖文件进来，或点右上角「添加」选择文件");
                else if (n <= FileSlots) UiKit.SetText(_hint, "共 " + n + " 个 · 点一下打开，按住可拖出");
                else UiKit.SetText(_hint, "第 " + (_first + 1) + "–" + Math.Min(_first + FileSlots, n) + " / " + n + " 个 · 滚轮翻看，按住可拖出");
            }
            else
            {
                int n = _clip == null ? 0 : _clip.Items.Count;
                if (n == 0) UiKit.SetText(_hint, "只记文字 · 密码管理器标记的内容自动跳过");
                else UiKit.SetText(_hint, "点一下复制 · 图钉固定（清空时保留）");
            }
        }

        private void FlashHint(string text)
        {
            if (_hint == null) return;
            UiKit.SetText(_hint, text);
            _hintTimer.Stop();
            _hintTimer.Start();
        }

        // ===================== 动作 =====================

        private void PickFiles()
        {
            Log.Write("置物架 添加按钮 clicked");
            try
            {
                var dialog = new OpenFileDialog
                {
                    Title = "放进置物架（只记路径，不复制文件）",
                    Multiselect = true,
                    CheckFileExists = false,
                    Filter = "所有文件 (*.*)|*.*"
                };
                if (dialog.ShowDialog() == true && _shelf != null)
                {
                    int added = _shelf.AddPaths(dialog.FileNames);
                    if (added > 0) FlashHint("已放入置物架");
                }
            }
            catch (Exception ex) { Log.Error("ShelfPage.PickFiles", ex); }
        }

        private static void OpenPath(string path)
        {
            try
            {
                if (!FileIcons.Exists(path)) return;
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error("ShelfPage.OpenPath", ex); }
        }

        private static void RevealPath(string path)
        {
            try
            {
                if (!FileIcons.Exists(path)) return;
                if (System.IO.Directory.Exists(path))
                    Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                else
                    Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = "/select,\"" + path + "\"", UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error("ShelfPage.RevealPath", ex); }
        }

        private static void SetClipboardText(string text)
        {
            try { Clipboard.SetText(text); }
            catch (Exception ex) { Log.Error("ShelfPage.SetClipboardText", ex); }
        }

        private static string ShortLetter(string path)
        {
            try
            {
                string ext = System.IO.Path.GetExtension(path);
                if (!string.IsNullOrEmpty(ext) && ext.Length > 1) return ext.Substring(1, 1).ToUpperInvariant();
                string name = FileIcons.DisplayName(path);
                return name.Length > 0 ? name.Substring(0, 1).ToUpperInvariant() : "?";
            }
            catch { return "?"; }
        }

        // ===================== 小工具 =====================

        private static TextBlock Txt(string text, double size, Brush brush, FontWeight? weight = null)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = Theme.UiFont,
                FontSize = size,
                Foreground = brush,
                FontWeight = weight ?? FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };
            Theme.Tabular(tb);
            return tb;
        }

        private static Path Glyph(string data, double size, Brush brush, double thickness)
        {
            var path = new Path
            {
                Data = Geometry.Parse(data),
                Stroke = brush,
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = null,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            return path;
        }

        private static Path FilledGlyph(string data, double size, Brush fill)
        {
            return new Path
            {
                Data = Geometry.Parse(data),
                Fill = fill,
                Stroke = null,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private Border CloseButton()
        {
            var host = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Background = Theme.Brush(Color.FromArgb(0xE0, 0x3A, 0x2C, 0x36)),
                Child = Glyph(CloseGlyph, 8, Brushes.White, 1.4)
            };
            return host;
        }

        private static Brush CardBackground()
        {
            var b = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 0.0));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF), 0.6));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF), 1.0));
            b.Freeze();
            return b;
        }

        private static Brush CardStroke()
        {
            var b = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            b.Freeze();
            return b;
        }

        /// <summary>文件格悬停底光：上亮下淡，比一块平铺的白更像一盏小灯。</summary>
        private static readonly Brush SlotHoverBrush = CreateSlotHover();

        private static Brush CreateSlotHover()
        {
            var b = new LinearGradientBrush(
                Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x06, 0xFF, 0xFF, 0xFF),
                new Point(0.5, 0), new Point(0.5, 1));
            b.Freeze();
            return b;
        }

        // 图标路径（16×16 视口内）
        private const string TrayGlyph = "M2,10.5 H14 M3,10.5 V14 H13 V10.5 M8,2 V8.4 M5,5.6 L8,8.6 L11,5.6";
        private const string ClipboardGlyph = "M4,3 H11.5 V14 H4 Z M6,3 V2 H9.5 V3 M6,6.5 H9.5 M6,9 H9.5";
        private const string CloseGlyph = "M2,2 L9,9 M9,2 L2,9";
        private const string BookmarkGlyph = "M3,1.6 H11 V12.6 L7,9.4 L3,12.6 Z";

        // ===================== 生命周期 =====================

        public void Update(StatusSnapshot snapshot)
        {
            // 置物架/剪贴板都是本地状态，不依赖任务快照；内容变化走 store 的事件
        }

        public void Dispose()
        {
            try { if (_shelf != null) _shelf.Changed -= OnShelfChanged; } catch { }
            try { if (_clip != null) _clip.Changed -= OnClipChanged; } catch { }
            _clearArmTimer.Stop();
            _hintTimer.Stop();
            _dropTick.Stop();
            _built = false;
        }
    }

    /// <summary>
    /// 柔光层：在指定位置画一块径向渐变（Daozai 拖拽遮罩里"跟着光标走的那团光"）。
    /// 画刷冻结复用，每帧只改矩形位置，不重建画刷；只用在拖放遮罩上（平时不可见、不重绘）。
    /// </summary>
    internal sealed class ShelfGlow : FrameworkElement
    {
        private static readonly Brush GlowBrush = CreateGlowBrush();

        public double Radius { get; set; } = 150;
        public Point Center { get; set; }
        public bool HasCenter { get; set; }
        /// <summary>0..1 的整体强度（空态里拿来减弱一点）。</summary>
        public double Strength { get; set; } = 1.0;

        private static Brush CreateGlowBrush()
        {
            var b = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.5),
                Center = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5
            };
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x66, 0x8F, 0xC6, 0xFF), 0.00));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x3A, 0x78, 0xB0, 0xFF), 0.38));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 0x60, 0x90, 0xFF), 0.72));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x50, 0x80, 0xFF), 1.00));
            b.Freeze();
            return b;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (!HasCenter || Radius <= 0) return;
            double op = Strength;
            if (op <= 0.01) return;
            if (op > 1) op = 1;
            double r = Radius;
            if (op < 1) dc.PushOpacity(op);
            dc.DrawRectangle(GlowBrush, null, new Rect(Center.X - r, Center.Y - r, r * 2, r * 2));
            if (op < 1) dc.Pop();
        }
    }
}
