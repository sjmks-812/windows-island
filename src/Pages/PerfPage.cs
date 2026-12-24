using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Island
{
    /// <summary>
    /// 系统性能页：外观参考 Daozai 的"系统性能"面板——圆角深色卡片、青/紫/琥珀三色主卡、
    /// 点阵仪表、迷你折线、进程排行条。数据来自共享的 <see cref="PerfHub"/>（页/收起胶囊共用一套采样）。
    ///
    /// 布局是固定高度（三行 3/2/2 张卡），面板高度由 <see cref="ContentHeight"/> 给出；
    /// 页面可见才向 PerfHub 登记"全量采样"，隐藏立刻注销（切页/收起不空转）。
    /// </summary>
    internal sealed class PerfPage : IPage, IDisposable
    {
        // ---- 布局常量（Theme.WindowHeight 会保证装得下；改这里记得同步 Theme.PerfContentHeight）----
        private const double TopCardH = 156;
        private const double RateCardH = 70;
        private const double ProcCardH = 124;
        private const double RowGap = 7;
        /// <summary>系统性能页内容总高（DIP）。窗口高度至少要能装下它，否则调小行数上限会把这一页裁掉。</summary>
        public const double ContentHeight = TopCardH + RowGap + RateCardH + RowGap + ProcCardH; // 364

        private readonly Sparkline _cpuSpark;
        private readonly Sparkline _gpuSpark;
        private readonly Sparkline _memSpark;
        private readonly Sparkline _diskSpark;
        private readonly Sparkline _netSpark;

        private MetricUi _cpu, _gpu, _mem;
        private RateUi _disk, _net;
        private ProcUi _cpuTop, _memTop;

        private PerfHub _hub;
        private bool _visible;
        private bool _hasCpu;

        // 缓存上一次的文案，减少每秒的依赖属性写入
        private string _lastGpuName;

        public PerfPage()
        {
            _cpuSpark = new Sparkline(PerfPalette.Cpu, PerfPalette.Cpu) { Floor = 30 };
            _gpuSpark = new Sparkline(PerfPalette.Gpu, PerfPalette.Gpu) { Floor = 20 };
            _memSpark = new Sparkline(PerfPalette.Mem, PerfPalette.Mem) { Floor = 8 };
            _diskSpark = new Sparkline(PerfPalette.Disk, Color.FromRgb(0xFF, 0xB4, 0x54)) { Floor = 96 * 1024 };
            _netSpark = new Sparkline(PerfPalette.Net, Color.FromRgb(0x7F, 0xE0, 0xA0)) { Floor = 96 * 1024 };
        }

        public string Id { get { return "perf"; } }
        public string Title { get { return "系统性能"; } }
        public bool IsVisible { get { return _visible; } set { SetVisible(value); } }
        public double DesiredHeight { get { return ContentHeight; } }

        // ===================== 生命周期 =====================

        public FrameworkElement Build(IslandContext context)
        {
            _hub = context.Perf;
            if (_hub != null) _hub.Updated += OnHubSample;
            double width = Theme.ExpandedWidth - Theme.PanelPaddingX * 2;
            double triW = (width - RowGap * 2) / 3.0;
            double halfW = (width - RowGap) / 2.0;

            var root = new Grid { Width = width, VerticalAlignment = VerticalAlignment.Top };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TopCardH) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowGap) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RateCardH) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowGap) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ProcCardH) });

            // 第一行：CPU / 显卡 / 内存
            _cpu = BuildMetricCard(PerfPalette.Cpu, "CPU", triW, TopCardH, true, _cpuSpark);
            _gpu = BuildMetricCard(PerfPalette.Gpu, "显卡", triW, TopCardH, false, _gpuSpark);
            _mem = BuildMetricCard(PerfPalette.Mem, "内存", triW, TopCardH, false, _memSpark);

            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddToRow(topRow, _cpu.Root, 0, RowGap);
            AddToRow(topRow, _gpu.Root, 1, RowGap);
            AddToRow(topRow, _mem.Root, 2, 0);
            Grid.SetRow(topRow, 0);
            root.Children.Add(topRow);

            // 第二行：磁盘 / 网络
            _disk = new RateUi(PerfPalette.Disk, "磁盘", "读", PerfPalette.Disk, "写", Color.FromRgb(0xFF, 0xB4, 0x54), halfW, RateCardH, _diskSpark);
            _net = new RateUi(PerfPalette.Net, "网络", "↓", PerfPalette.Net, "↑", Color.FromRgb(0x7F, 0xE0, 0xA0), halfW, RateCardH, _netSpark);

            var rateRow = new Grid();
            rateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddToRow(rateRow, _disk.Root, 0, RowGap);
            AddToRow(rateRow, _net.Root, 1, 0);
            Grid.SetRow(rateRow, 2);
            root.Children.Add(rateRow);

            // 第三行：进程排行
            _cpuTop = new ProcUi(PerfPalette.TopCpu, "CPU 最高", halfW, ProcCardH);
            _memTop = new ProcUi(PerfPalette.TopMem, "内存最多", halfW, ProcCardH);
            var procRow = new Grid();
            procRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            procRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddToRow(procRow, _cpuTop.Root, 0, RowGap);
            AddToRow(procRow, _memTop.Root, 1, 0);
            Grid.SetRow(procRow, 4);
            root.Children.Add(procRow);

            return root;
        }

        private static void AddToRow(Grid row, FrameworkElement el, int col, double rightGap)
        {
            el.Margin = new Thickness(0, 0, rightGap, 0);
            Grid.SetColumn(el, col);
            row.Children.Add(el);
        }

        private void SetVisible(bool visible)
        {
            if (_visible == visible) return;
            _visible = visible;
            _hasCpu = false;
            if (_hub != null) _hub.SetPageVisible(visible);
        }

        private void OnHubSample(PerfSample sample)
        {
            if (!_visible || sample == null) return;
            RenderSample(sample);
        }

        public void Update(StatusSnapshot snapshot)
        {
            // 性能页自己采样（桥接快照与本页无关），不处理
        }

        public void Dispose()
        {
            if (_hub != null)
            {
                _hub.Updated -= OnHubSample;
                _hub.SetPageVisible(false);
                _hub = null;
            }
            _visible = false;
        }

        // ===================== 数据 → UI =====================

        private void RenderSample(PerfSample s)
        {
            if (s == null) return;

            // CPU
            string cpuPeak = "峰值 " + Percent(s.CpuPeak);
            UiKit.SetText(_cpu.Peak, cpuPeak);
            if (s.Ready)
            {
                _hasCpu = true;
                UiKit.SetText(_cpu.Big, Number(s.CpuPercent));
                _cpu.Unit.Visibility = Visibility.Visible;
                _cpu.Gauge.SetValue(s.CpuPercent / 100.0);
                _cpuSpark.Push(s.CpuPercent);
            }
            else if (!_hasCpu)
            {
                UiKit.SetText(_cpu.Big, "—");
                _cpu.Unit.Visibility = Visibility.Collapsed;
            }
            UiKit.SetText(_cpu.Sub, s.CpuGhz > 0 ? s.CpuGhz.ToString("0.00", CultureInfo.InvariantCulture) + " GHz" : "—");
            UiKit.SetText(_cpu.FootLeft, "逻辑处理器");
            UiKit.SetText(_cpu.FootRight, s.CoreCount.ToString(CultureInfo.InvariantCulture));
            if (_cpu.Cores != null) _cpu.Cores.SetValues(s.Cores);

            // 显卡
            UiKit.SetText(_gpu.Peak, "峰值 " + Percent(s.GpuPeak));
            UiKit.SetText(_gpu.Big, Number(s.GpuPercent));
            _gpu.Unit.Visibility = Visibility.Visible;
            _gpu.Gauge.SetValue(s.GpuPercent / 100.0);
            _gpuSpark.Push(s.GpuPercent);
            string gpuName = ShortGpu(s.GpuName);
            if (!string.Equals(gpuName, _lastGpuName))
            {
                _lastGpuName = gpuName;
                UiKit.SetText(_gpu.Sub, gpuName);
            }
            if (s.GpuTotalGb > 0.05)
            {
                UiKit.SetText(_gpu.FootLeft, "专用显存");
                UiKit.SetText(_gpu.FootRight, s.GpuUsedGb.ToString("0.0", CultureInfo.InvariantCulture) + " / "
                    + s.GpuTotalGb.ToString("0.0", CultureInfo.InvariantCulture) + " GB");
                if (_gpu.Strip != null) _gpu.Strip.SetValue(s.GpuUsedGb / s.GpuTotalGb);
            }
            else
            {
                UiKit.SetText(_gpu.FootLeft, "专用显存");
                UiKit.SetText(_gpu.FootRight, "—");
                if (_gpu.Strip != null) _gpu.Strip.SetValue(0);
            }

            // 内存
            UiKit.SetText(_mem.Peak, "峰值 " + Percent(s.MemPeak));
            UiKit.SetText(_mem.Big, Number(s.MemPercent));
            _mem.Unit.Visibility = Visibility.Visible;
            _mem.Gauge.SetValue(s.MemPercent / 100.0);
            _memSpark.Push(s.MemPercent);
            UiKit.SetText(_mem.Sub, s.MemUsedGb.ToString("0.0", CultureInfo.InvariantCulture) + " / "
                + s.MemTotalGb.ToString("0.0", CultureInfo.InvariantCulture) + " GB");
            UiKit.SetText(_mem.FootLeft, "可用");
            UiKit.SetText(_mem.FootRight, s.MemAvailGb.ToString("0.0", CultureInfo.InvariantCulture) + " GB");
            if (_mem.Strip != null) _mem.Strip.SetValue(s.MemPercent / 100.0);

            // 磁盘
            UiKit.SetText(_disk.Meta, "活动 " + Percent(s.DiskActivePercent));
            UiKit.SetText(_disk.ValueA, Rate(s.DiskReadBps));
            UiKit.SetText(_disk.ValueB, Rate(s.DiskWriteBps));
            _diskSpark.Push(s.DiskReadBps, s.DiskWriteBps);

            // 网络
            UiKit.SetText(_net.Meta, LinkSpeed(s.NetLinkMbps));
            UiKit.SetText(_net.ValueA, Rate(s.NetDownBps));
            UiKit.SetText(_net.ValueB, Rate(s.NetUpBps));
            _netSpark.Push(s.NetDownBps, s.NetUpBps);

            // 进程排行
            _cpuTop.Update(s.CpuTop, false);
            _memTop.Update(s.MemTop, true);
        }

        // ===================== 构建：主卡 =====================

        private sealed class MetricUi
        {
            public Border Root;
            public TextBlock Peak;
            public TextBlock Big;
            public TextBlock Unit;
            public TextBlock Sub;
            public TextBlock FootLeft;
            public TextBlock FootRight;
            public DotMatrixGauge Gauge;
            public Sparkline Spark;
            public CoreBars Cores;
            public DotStrip Strip;
        }

        private MetricUi BuildMetricCard(Color accent, string title, double width, double height, bool coresFooter, Sparkline spark)
        {
            var ui = new MetricUi();

            var body = new Grid();
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(13) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(11) });

            // 标题行：色点 + 名称 + 峰值
            ui.Peak = Txt("峰值 —", width < 118 ? 8.0 : 8.8, Theme.TextFaintBrush);
            var header = HeaderRow(accent, title, ui.Peak, width < 118 ? 9.8 : 10.5);
            Grid.SetRow(header, 0);
            body.Children.Add(header);

            // 大数字 + 右侧竖向点阵仪表
            double bigSize = Math.Round(Math.Max(20, Math.Min(30, width * 0.20)), 1);
            ui.Big = Txt("—", bigSize, Theme.TextPrimaryBrush, FontWeights.Bold);
            ui.Big.VerticalAlignment = VerticalAlignment.Bottom;
            ui.Big.Margin = new Thickness(0, 0, 0, -1);
            ui.Unit = Txt("%", 10.5, Theme.TextMetaBrush, FontWeights.Medium);
            ui.Unit.VerticalAlignment = VerticalAlignment.Bottom;
            ui.Unit.Margin = new Thickness(1, 0, 0, 4);
            ui.Gauge = new DotMatrixGauge(accent)
            {
                Width = 13,
                Height = 62,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            var bigStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            bigStack.Children.Add(ui.Big);
            bigStack.Children.Add(ui.Unit);

            Grid.SetRow(bigStack, 2);
            body.Children.Add(bigStack);
            Grid.SetRow(ui.Gauge, 2);
            Grid.SetRowSpan(ui.Gauge, 3);
            body.Children.Add(ui.Gauge);

            ui.Sub = Txt("—", width < 112 ? 8.4 : 9.5, Theme.TextFaintBrush);
            ui.Sub.Margin = new Thickness(0, 0, 19, 0);
            Grid.SetRow(ui.Sub, 4);
            body.Children.Add(ui.Sub);

            ui.Spark = spark;
            ui.Spark.Height = 24;
            ui.Spark.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetRow(ui.Spark, 6);
            body.Children.Add(ui.Spark);

            ui.FootLeft = Txt("", 8.8, Theme.TextFaintBrush);
            ui.FootRight = Txt("", 8.8, Theme.TextBodyBrush);
            ui.FootRight.HorizontalAlignment = HorizontalAlignment.Right;
            var foot = new Grid();
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(ui.FootLeft, 0);
            Grid.SetColumn(ui.FootRight, 1);
            foot.Children.Add(ui.FootLeft);
            foot.Children.Add(ui.FootRight);
            Grid.SetRow(foot, 8);
            body.Children.Add(foot);

            if (coresFooter)
            {
                ui.Cores = new CoreBars(accent) { Height = 11 };
                Grid.SetRow(ui.Cores, 10);
                body.Children.Add(ui.Cores);
            }
            else
            {
                ui.Strip = new DotStrip(accent) { Height = 11 };
                Grid.SetRow(ui.Strip, 10);
                body.Children.Add(ui.Strip);
            }

            ui.Root = Card(accent, width, height, 10);
            ui.Root.Child = body;
            return ui;
        }

        /// <summary>卡片头：彩色小圆点 + 标题 + 右侧（峰值/元信息）。</summary>
        private static Grid HeaderRow(Color accent, string title, TextBlock right, double titleSize)
        {
            var dot = new Ellipse { Width = 5.5, Height = 5.5, Fill = Theme.Brush(accent) };
            var halo = new Ellipse { Width = 12, Height = 12, Fill = Theme.Brush(PerfPalette.Alpha(accent, 0x26)) };
            var dotHost = new Grid { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
            dotHost.Children.Add(halo);
            dotHost.Children.Add(dot);

            var titleTb = Txt(title, titleSize, Theme.TextMetaBrush, FontWeights.Medium);
            titleTb.Margin = new Thickness(4, 0, 0, 0);
            right.HorizontalAlignment = HorizontalAlignment.Right;
            right.VerticalAlignment = VerticalAlignment.Center;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(dotHost, 0);
            Grid.SetColumn(titleTb, 1);
            Grid.SetColumn(right, 2);
            grid.Children.Add(dotHost);
            grid.Children.Add(titleTb);
            grid.Children.Add(right);
            return grid;
        }

        // ===================== 构建：卡片外壳 =====================

        /// <summary>Daozai 那种卡片：比面板略亮的竖向渐变 + 主题色描边（左上浓、右下淡），大圆角。</summary>
        private static Border Card(Color accent, double width, double height, double padding)
        {
            // 左上角带一点主题色，向右下淡出：卡片不会是一块死灰的塑料板
            var bg = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            bg.GradientStops.Add(new GradientStop(PerfPalette.Alpha(accent, 0x18), 0.0));
            bg.GradientStops.Add(new GradientStop(Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), 0.55));
            bg.GradientStops.Add(new GradientStop(Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF), 1.0));
            bg.Freeze();
            var stroke = new LinearGradientBrush(
                PerfPalette.Alpha(accent, 0x66),
                Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF),
                55);
            stroke.Freeze();
            return new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(13),
                Background = bg,
                BorderBrush = stroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(padding),
                SnapsToDevicePixels = true
            };
        }

        private static TextBlock Txt(string text, double size, Brush brush, FontWeight? weight = null)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = Theme.UiFont,
                FontSize = size,
                Foreground = brush,
                FontWeight = weight ?? FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Theme.Tabular(tb);
            return tb;
        }

        // ===================== 构建：磁盘 / 网络卡 =====================

        private sealed class RateUi
        {
            public Border Root;
            public TextBlock Meta, ValueA, ValueB;
            public Sparkline Spark;

            public RateUi(Color accent, string title, string labelA, Color colorA, string labelB, Color colorB,
                double width, double height, Sparkline spark)
            {
                var body = new Grid();
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(13) });
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2) });
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });

                Meta = Txt("—", 8.5, Theme.TextFaintBrush);
                var header = HeaderRow(accent, title, Meta, width < 170 ? 9.8 : 10.5);
                Grid.SetRow(header, 0);
                body.Children.Add(header);

                var values = new Grid();
                values.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                values.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var groupA = ValueGroup(labelA, colorA, width < 165 ? 8.2 : 8.8, out ValueA);
                var groupB = ValueGroup(labelB, colorB, width < 165 ? 8.2 : 8.8, out ValueB);
                Grid.SetColumn(groupA, 0);
                Grid.SetColumn(groupB, 1);
                values.Children.Add(groupA);
                values.Children.Add(groupB);
                Grid.SetRow(values, 2);
                body.Children.Add(values);

                Spark = spark;
                Spark.Height = 20;
                Spark.VerticalAlignment = VerticalAlignment.Bottom;
                Grid.SetRow(Spark, 4);
                body.Children.Add(Spark);

                Root = Card(accent, width, height, 9);
                Root.Child = body;
            }

            private static StackPanel ValueGroup(string label, Color color, double labelSize, out TextBlock value)
            {
                var lab = Txt(label, labelSize, Theme.Brush(PerfPalette.Alpha(color, 0xFF)), FontWeights.Medium);
                var val = Txt("—", 11.2, Theme.TextPrimaryBrush, FontWeights.SemiBold);
                val.Margin = new Thickness(2, 0, 0, 0);
                value = val;
                var stack = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                stack.Children.Add(lab);
                stack.Children.Add(val);
                return stack;
            }
        }

        // ===================== 构建：进程排行卡 =====================

        private sealed class ProcUi
        {
            private const int Rows = 4;
            public Border Root;
            private readonly ProcRow[] _rows = new ProcRow[Rows];
            private readonly double _innerWidth;

            public ProcUi(Color accent, string title, double width, double height)
            {
                _innerWidth = width - 18;
                var body = new Grid();
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(13) });
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
                for (int i = 0; i < Rows; i++) body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });

                var head = HeaderRow(accent, title, Txt("", 8, Theme.TextFaintBrush), width < 170 ? 9.8 : 10.5);
                Grid.SetRow(head, 0);
                body.Children.Add(head);

                for (int i = 0; i < Rows; i++)
                {
                    var row = new ProcRow(_innerWidth, accent);
                    _rows[i] = row;
                    Grid.SetRow(row.Root, 2 + i);
                    body.Children.Add(row.Root);
                    row.Root.Visibility = Visibility.Collapsed;
                }

                Root = Card(accent, width, height, 9);
                Root.Child = body;
            }

            public void Update(ProcessUsage[] list, bool memory)
            {
                double top = list != null && list.Length > 0 ? list[0].Value : 0;
                for (int i = 0; i < Rows; i++)
                {
                    ProcessUsage u = list != null && i < list.Length ? list[i] : null;
                    _rows[i].Update(u, memory, top, _innerWidth);
                }
            }
        }

        private sealed class ProcRow
        {
            public Grid Root;
            private readonly Border _bar;
            private readonly Image _icon;
            private readonly Border _fallback;
            private readonly TextBlock _fallbackText;
            private readonly TextBlock _name;
            private readonly TextBlock _value;
            private readonly Brush _iconBg;
            private readonly Brush _fallbackTextBrush;

            private string _lastName;
            private string _lastPath;

            public ProcRow(double width, Color accent)
            {
                Root = new Grid { Height = 22, Width = width };

                _iconBg = Theme.Brush(PerfPalette.Alpha(accent, 0x30));
                _fallbackTextBrush = Theme.Brush(PerfPalette.Alpha(accent, 0xFF));

                var cap = new Border
                {
                    Width = 1.8,
                    Height = 12,
                    CornerRadius = new CornerRadius(1),
                    Background = Theme.Brush(PerfPalette.Alpha(accent, 0xE0)),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 2, 0)
                };

                _icon = new Image
                {
                    Width = 13,
                    Height = 13,
                    Stretch = Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed
                };
                RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
                _fallbackText = Txt("?", 7.5, _fallbackTextBrush, FontWeights.Bold);
                _fallbackText.HorizontalAlignment = HorizontalAlignment.Center;
                _fallbackText.VerticalAlignment = VerticalAlignment.Center;
                _fallback = new Border
                {
                    Width = 13,
                    Height = 13,
                    CornerRadius = new CornerRadius(3.5),
                    Background = _iconBg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = _fallbackText
                };
                var iconHost = new Grid { Width = 13, Height = 13, VerticalAlignment = VerticalAlignment.Center };
                iconHost.Children.Add(_fallback);
                iconHost.Children.Add(_icon);

                _name = Txt("—", 9.2, Theme.TextBodyBrush, FontWeights.Medium);
                _name.Margin = new Thickness(5, 0, 6, 0);
                _name.VerticalAlignment = VerticalAlignment.Center;

                var barContent = new Grid();
                barContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                barContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                barContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(iconHost, 0);
                Grid.SetColumn(_name, 1);
                Grid.SetColumn(cap, 2);
                barContent.Children.Add(iconHost);
                barContent.Children.Add(_name);
                barContent.Children.Add(cap);

                var barBg = new LinearGradientBrush(
                    PerfPalette.Alpha(accent, 0x2C),
                    PerfPalette.Alpha(accent, 0x07),
                    0);
                barBg.Freeze();
                _bar = new Border
                {
                    Height = 18,
                    Width = 60,
                    CornerRadius = new CornerRadius(6),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = barBg,
                    Padding = new Thickness(4, 0, 2, 0),
                    Child = barContent
                };

                _value = Txt("—", 10.2, Theme.TextPrimaryBrush, FontWeights.SemiBold);
                _value.HorizontalAlignment = HorizontalAlignment.Right;
                _value.VerticalAlignment = VerticalAlignment.Center;

                Root.Children.Add(_bar);
                Root.Children.Add(_value);
            }

            public void Update(ProcessUsage u, bool memory, double top, double width)
            {
                if (u == null || string.IsNullOrEmpty(u.Name))
                {
                    UiKit.SetVisible(Root, false);
                    return;
                }
                UiKit.SetVisible(Root, true);
                UiKit.SetText(_name, u.Name);
                UiKit.SetText(_value, memory ? MemSize(u.Value) : u.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%");

                double frac = top > 0 ? Math.Min(1.0, u.Value / top) : 0;
                double maxW = Math.Max(84, width - 30);
                double w = 84 + (maxW - 84) * frac;
                if (Math.Abs(_bar.Width - w) > 0.6) _bar.Width = w;

                if (!string.Equals(_lastName, u.Name) || !string.Equals(_lastPath, u.Path))
                {
                    _lastName = u.Name;
                    _lastPath = u.Path;
                    var icon = ProcIcons.Get(u.Name, u.Path);
                    if (icon != null)
                    {
                        _icon.Source = icon;
                        _icon.Visibility = Visibility.Visible;
                        _fallback.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        _icon.Visibility = Visibility.Collapsed;
                        _fallback.Visibility = Visibility.Visible;
                        _fallbackText.Text = u.Name.Length > 0 ? u.Name.Substring(0, 1).ToUpperInvariant() : "?";
                    }
                }
            }
        }

        // ===================== 文案格式 =====================

        private static string Number(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) v = 0;
            return Math.Round(v).ToString("0", CultureInfo.InvariantCulture);
        }

        private static string Percent(double v)
        {
            return Number(v) + "%";
        }

        private static string Rate(double bps)
        {
            if (double.IsNaN(bps) || double.IsInfinity(bps) || bps < 0) bps = 0;
            if (bps < 1024) return Math.Round(bps).ToString("0", CultureInfo.InvariantCulture) + " B/s";
            if (bps < 1048576)
            {
                double kb = bps / 1024.0;
                return kb.ToString(kb < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " KB/s";
            }
            return (bps / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
        }

        private static string MemSize(double bytes)
        {
            if (bytes >= 1073741824) return (bytes / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
            return Math.Round(bytes / 1048576.0).ToString("0", CultureInfo.InvariantCulture) + " MB";
        }

        private static string LinkSpeed(double mbps)
        {
            if (double.IsNaN(mbps) || mbps <= 0) return "—";
            if (mbps >= 1000) return (mbps / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " Gbps";
            return Math.Round(mbps).ToString("0", CultureInfo.InvariantCulture) + " Mbps";
        }

        private static string ShortGpu(string name)
        {
            if (string.IsNullOrEmpty(name)) return "—";
            string s = name
                .Replace("NVIDIA ", "")
                .Replace("GeForce ", "")
                .Replace("AMD ", "")
                .Replace("Radeon ", "")
                .Replace("(TM)", "")
                .Replace(" Laptop GPU", " Laptop")
                .Replace(" GPU", "")
                .Trim();
            if (s.Length > 20) s = s.Substring(0, 19) + "…";
            return s;
        }
    }
}
