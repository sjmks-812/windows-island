using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Island
{
    /// <summary>
    /// 收起态"性能胶囊"（参考 Daozai 那张收起截图）：左侧**电池环**（不是装饰图标）+ CPU/GPU/内存三组
    /// "环形仪表图标 + 百分比"。只在无任务、窗口收起时显示；数据由 <see cref="PerfHub"/> 的轻量模式供给。
    /// 尺寸跟随"收起宽度/高度"设置，窄胶囊自动换紧凑字号/图标。
    ///
    /// 图标是**环形仪表**：底环常暗，亮色圆弧从 12 点方向顺时针按百分比填充（Daozai 同款），
    /// 所以 CPU 51% 只亮半圈、GPU 7% 只在顶上亮一小段，而不是三个满环。
    ///
    /// 最左边的电池环同理：圆弧 = 电量（充电时也是按电量填充，只有 100% 才是整圈），
    /// 充电中绿色 + 闪电、低于 20% 红色、其余灰色 + 环内百分比数字；没有电池的台机整颗徽标不参与布局。
    /// </summary>
    internal sealed class PerfCapsuleView
    {
        public Grid Root { get; }

        private TextBlock _cpuText;
        private TextBlock _gpuText;
        private TextBlock _memText;
        private RingGauge _cpuRing;
        private RingGauge _gpuRing;
        private RingGauge _memRing;
        private BatteryBadge _battery;
        private double _inset;

        public PerfCapsuleView()
        {
            Root = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Rebuild();
        }

        /// <summary>
        /// 外观参数（收起宽高）变了之后重建内容。
        /// **所有尺寸按胶囊高度等比缩放**（基准 32 DIP），横向剩余空间再分给三处间距，
        /// 这样用户把胶囊调长/调宽后组件会跟着铺开，不会缩在中间留一大片空白。
        /// inset：右侧吉祥物占的宽度；内容整体左移并缩窄，避免和眼睛重叠。
        /// </summary>
        public void Rebuild()
        {
            Rebuild(0);
        }

        public void Rebuild(double inset)
        {
            _inset = Math.Max(0.0, inset);
            Root.Margin = new Thickness(0, 0, _inset, 0);
            double scale = Math.Clamp(Theme.CollapsedHeight / 32.0, 0.6, 2.0);
            // 有电池才给最左边留位置（台机/读失败：整颗徽标不出现，第一个间距权重归零让内容居中）
            int scratchPercent;
            bool scratchCharging;
            bool withBattery = PowerStatus.TryRead(out scratchPercent, out scratchCharging);
            double[] weights = withBattery ? new[] { 1.25, 1.0, 1.0 } : new[] { 0.0, 1.0, 1.0 };
            int liveGaps = 0;
            for (int i = 0; i < weights.Length; i++) if (weights[i] > 0) liveGaps++;
            FrameworkElement row = null;
            FrameworkElement[] gaps = null;
            double natural = 0, available = 0;
            double gapMin = 5.5 * scale;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                available = Math.Max(64.0, Theme.CollapsedWidth - 2 * 10.0 * scale - _inset);
                Root.Children.Clear();
                _battery = null;
                row = BuildRow(scale, withBattery, weights, out natural, out gaps);
                gapMin = 5.5 * scale;
                double needed = natural + liveGaps * gapMin;
                if (needed <= available + 0.5 || scale <= 0.56) break;

                // 太窄放不下：整体缩一档再重排（不是简单裁剪）
                scale = Math.Max(0.55, scale * Math.Max(0.70, (available - liveGaps * gapMin) / Math.Max(1.0, natural)));
            }

            if (row != null)
            {
                LayoutGaps(gaps, weights, natural, available, scale);
                Root.Children.Add(row);
            }
        }

        /// <summary>按缩放系数建一行：电池环 + 三组"环形仪表 + 百分比"，间距先留 0 以便测量自然宽度。</summary>
        private FrameworkElement BuildRow(double scale, bool withBattery, double[] weights,
            out double naturalWidth, out FrameworkElement[] gaps)
        {
            double badge = 21 * scale;
            double glyph = 15 * scale;
            double font = 13 * scale;
            double thickness = 1.85 * scale;
            double iconGap = Math.Max(1.5, glyph * 0.20);
            // 数字槽位按最宽的 "100%" 定死：GPU 从 0→10、CPU 从 9→10 时组件的绝对位置不会跳。
            double valueSlot = MeasurePercentSlot(font);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (withBattery)
            {
                // 环粗按徽标直径等比（Daozai w/d ≈ 0.135），不再写死 2.0
                _battery = new BatteryBadge(badge * 0.135)
                {
                    Width = badge,
                    Height = badge,
                    VerticalAlignment = VerticalAlignment.Center
                };
                row.Children.Add(_battery);
            }

            gaps = new FrameworkElement[weights.Length];
            var values = new TextBlock[3];
            var rings = new RingGauge[3];
            // 胶囊背景很暗，原色在小尺寸下显得发闷：统一向白色提亮，图表更醒目（性能页仍用原色）
            Color cpuAccent = PerfPalette.Cpu;   // 固定使用原始色值，别再提亮
            Color gpuAccent = PerfPalette.Gpu;
            Color memAccent = PerfPalette.Mem;
            Color[] accents = { cpuAccent, gpuAccent, memAccent };
            string[] letters = { "C", "G", "M" };
            // 三组统计**始终都建**（间距权重为 0 时只是把第一个间距压成 0，统计数量不能跟着变）
            for (int i = 0; i < 3; i++)
            {
                var spacer = Spacer(0);
                gaps[i] = spacer;
                row.Children.Add(spacer);
                row.Children.Add(Stat(accents[i], letters[i], glyph, font, thickness, iconGap, valueSlot, out values[i], out rings[i]));
            }
            _cpuText = values[0];
            _gpuText = values[1];
            _memText = values[2];
            _cpuRing = rings[0];
            _gpuRing = rings[1];
            _memRing = rings[2];

            row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            naturalWidth = row.DesiredSize.Width;
            return row;
        }

        /// <summary>
        /// 把横向剩余空间（宽 - 自然内容宽）分给各处间距：电池后略大，两组之间均分；
        /// 有下限（不挤在一起）和上限（超宽屏时内容居中，不无限拉散）。
        /// </summary>
        private static void LayoutGaps(FrameworkElement[] gaps, double[] weights, double natural, double available, double scale)
        {
            if (gaps == null || weights == null) return;
            double minGap = 5.5 * scale;
            double maxGap = 26.0 * scale;
            double total = Math.Max(0, available - natural);
            double left = total;

            for (int i = 0; i < gaps.Length; i++)
            {
                if (weights[i] <= 0) { gaps[i].Width = 0; continue; }   // 无电池：第一个间距压成 0
                double weightSum = 0;
                for (int j = i; j < weights.Length; j++) weightSum += weights[j];
                int remaining = 0;                          // 后面还要留几个下限
                for (int j = i + 1; j < weights.Length; j++) if (weights[j] > 0) remaining++;
                double target = left * weights[i] / Math.Max(0.001, weightSum);
                double g = Math.Clamp(target, minGap, maxGap);
                g = Math.Min(g, Math.Max(minGap, left - remaining * minGap));
                g = Math.Max(0, g);
                gaps[i].Width = g;
                left -= g;
            }
        }

        /// <summary>量出 "100%" 在指定字号下的宽度（DIP），作为三个百分比的固定槽宽。</summary>
        private static double MeasurePercentSlot(double fontSize)
        {
            var probe = new TextBlock
            {
                Text = "100%",
                FontFamily = Theme.UiFont,
                FontSize = fontSize,
                FontWeight = FontWeights.Bold
            };
            Theme.Tabular(probe);
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(probe.DesiredSize.Width) + 1;
        }

        private static FrameworkElement Spacer(double width)
        {
            return new Grid { Width = width, Height = 1 };
        }

        private static FrameworkElement Stat(Color accent, string letter, double glyph, double font, double thickness,
            double iconGap, double valueSlot, out TextBlock value, out RingGauge ring)
        {
            var group = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var icon = new Grid { Width = glyph, Height = glyph, VerticalAlignment = VerticalAlignment.Center };
            ring = new RingGauge(accent, thickness)
            {
                Width = glyph,
                Height = glyph,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var letterText = new TextBlock
            {
                Text = letter,
                FontFamily = Theme.UiFont,
                FontSize = Math.Round(glyph * 0.62, 1),
                FontWeight = FontWeights.Bold,
                Foreground = Theme.Brush(accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            icon.Children.Add(ring);
            icon.Children.Add(letterText);
            group.Children.Add(icon);

            value = new TextBlock
            {
                Text = "—",
                FontFamily = Theme.UiFont,
                FontSize = font,
                FontWeight = FontWeights.Bold,
                Foreground = Theme.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Width = valueSlot,                       // 固定槽宽：数值变长/变短都不会推动后面的图标
                TextAlignment = TextAlignment.Left,
                Margin = new Thickness(iconGap, 0, 0, 0)
            };
            Theme.Tabular(value);
            group.Children.Add(value);
            return group;
        }

        public void Update(PerfSample s)
        {
            UpdateBattery(s);
            if (_cpuText == null) return;
            if (s == null)
            {
                UiKit.SetText(_cpuText, "—");
                UiKit.SetText(_gpuText, "—");
                UiKit.SetText(_memText, "—");
                SetRings(0, 0, 0);
                return;
            }

            bool cpuReady = s.Ready;
            UiKit.SetText(_cpuText, cpuReady ? Percent(s.CpuPercent) : "—");
            UiKit.SetText(_gpuText, Percent(s.GpuPercent));
            UiKit.SetText(_memText, Percent(s.MemPercent));
            SetRings(cpuReady ? s.CpuPercent / 100.0 : 0, s.GpuPercent / 100.0, s.MemPercent / 100.0);
        }

        /// <summary>电池环：没采样帧时直接读一次系统状态（启动首帧/刚显示时也不会空着）。</summary>
        private void UpdateBattery(PerfSample s)
        {
            if (_battery == null) return;
            int percent;
            bool charging;
            bool hasBattery;
            if (s != null)
            {
                percent = s.BatteryPercent;
                charging = s.BatteryCharging;
                hasBattery = s.HasBattery;
            }
            else
            {
                hasBattery = PowerStatus.TryRead(out percent, out charging);
            }
            if (!hasBattery) return;   // 没电池：Rebuild 时就没加徽标
            _battery.SetState(percent, charging, hasBattery);
        }

        private void SetRings(double cpu, double gpu, double mem)
        {
            if (_cpuRing != null) _cpuRing.SetValue(cpu);
            if (_gpuRing != null) _gpuRing.SetValue(gpu);
            if (_memRing != null) _memRing.SetValue(mem);
        }

        private static string Percent(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) v = 0;
            if (v > 100) v = 100;
            return Math.Round(v).ToString("0") + "%";
        }
    }

    /// <summary>
    /// 环形仪表：暗色底环 + 从 12 点方向顺时针填充的亮色圆弧（百分比）。
    /// 圆弧长度 = 数值；极小值也至少留 9° 让圆头帽显示成一个可见的亮点（Daozai GPU 1% 的样子）。
    /// </summary>
    internal sealed class RingGauge : FrameworkElement
    {
        private readonly Pen _track;
        private readonly Pen _progress;
        private readonly Pen _glow;
        private double _value;

        public RingGauge(Color accent, double thickness)
        {
            // 进度弧必须是原色（曾用 Lighten(0.45) 提亮，颜色会被漂成 F3DBB3/A9EBE5，和 Daozai 对不上、整体发白）
            _track = new Pen(Theme.Brush(PerfPalette.Alpha(accent, 0x5A)), thickness);
            _track.Freeze();
            _progress = new Pen(Theme.Brush(accent), thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            _progress.Freeze();
            _glow = new Pen(Theme.Brush(PerfPalette.Alpha(accent, 0x30)), thickness + 2.4)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            _glow.Freeze();
            IsHitTestVisible = false;
            SnapsToDevicePixels = true;
        }

        public void SetValue(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
            if (v < 0) v = 0;
            if (v > 1) v = 1;
            if (Math.Abs(v - _value) < 0.004) return;
            _value = v;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            double d = Math.Min(w, h);
            if (d < 6) return;

            double thickness = _progress.Thickness;
            double r = d / 2.0 - thickness / 2.0 - 0.5;
            if (r <= 1) return;
            var center = new Point(w / 2.0, h / 2.0);

            // 底环
            dc.DrawEllipse(null, _track, center, r, r);
            if (_value <= 0.001) return;

            double sweep = Math.Max(_value * 360.0, 9.0);
            if (sweep >= 359.5)
            {
                dc.DrawEllipse(null, _glow, center, r, r);
                dc.DrawEllipse(null, _progress, center, r, r);
                return;
            }

            DrawArc(dc, _glow, center, r, sweep);
            DrawArc(dc, _progress, center, r, sweep);
        }

        private static void DrawArc(DrawingContext dc, Pen pen, Point center, double radius, double sweep)
        {
            const double startAngle = -90.0;   // 12 点方向
            double endAngle = startAngle + sweep;
            Point start = PointOnCircle(center, radius, startAngle);
            Point end = PointOnCircle(center, radius, endAngle);

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(radius, radius), 0, sweep > 180.0, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }

        private static Point PointOnCircle(Point center, double radius, double angleDeg)
        {
            double rad = angleDeg * Math.PI / 180.0;
            return new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
        }
    }

    /// <summary>
    /// 电池环（参考 Daozai <c>paint::battery</c>）：暗底环 + 按电量从 12 点顺时针填充的圆弧。
    /// - 充电中：绿色 + 闪电（圆弧仍按电量填充，只有满电才是整圈）；
    /// - 不充电：**按电量四档递减**——≥60% 绿、40–59% 绿黄、20–39% 橙、&lt;20% 红；
    /// - 电量未知（-1）：灰色整圈 + 闪电占位。
    /// 线宽由 <see cref="PerfCapsuleView"/> 按胶囊高度传进来，徽标尺寸变了也不会变细。
    /// </summary>
    internal sealed class BatteryBadge : FrameworkElement
    {
        // 四档分界（电量 >= 该值即进入上一档）
        private const int FullBandPercent = 60;     // ≥60 绿
        private const int GoodBandPercent = 40;     // 40–59 绿黄
        private const int MidBandPercent = 20;      // 20–39 橙，<20 红
        private static readonly Geometry Bolt = BoltGeometry();

        private readonly double _thickness;
        private readonly Typeface _typeface = new Typeface(Theme.UiFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        private int _percent = -1;
        private bool _charging;
        private bool _hasBattery = true;
        private Color _color = PerfPalette.Battery;
        private Pen _track;
        private Pen _progress;
        private Brush _glyph;

        public BatteryBadge(double thickness)
        {
            _thickness = Math.Max(1.0, thickness);
            IsHitTestVisible = false;
            SnapsToDevicePixels = true;
            RebuildPens();
        }

        /// <summary>更新状态。percent = -1 表示有电池但电量未知。</summary>
        public void SetState(int percent, bool charging, bool hasBattery)
        {
            percent = Math.Max(-1, Math.Min(100, percent));
            if (_percent == percent && _charging == charging && _hasBattery == hasBattery) return;
            _percent = percent;
            _charging = charging;
            _hasBattery = hasBattery;
            RebuildPens();
            InvalidateVisual();
        }

        private void RebuildPens()
        {
            _color = _charging ? PerfPalette.Charge : ColorForPercent(_percent);

            // 底环 = 同色 0x22（Daozai alpha(col, 0.22)），进度弧是原色
            _track = new Pen(Theme.Brush(PerfPalette.Alpha(_color, 0x22)), _thickness);
            _track.Freeze();
            _progress = new Pen(Theme.Brush(_color), _thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            _progress.Freeze();
            _glyph = Theme.Brush(_color);
        }

        /// <summary>不充电时的四档配色：绿 → 绿黄 → 橙 → 红；电量未知（-1）用灰色。</summary>
        private static Color ColorForPercent(int percent)
        {
            if (percent < 0) return PerfPalette.Battery;
            if (percent >= FullBandPercent) return PerfPalette.BatteryFull;
            if (percent >= GoodBandPercent) return PerfPalette.BatteryGood;
            if (percent >= MidBandPercent) return PerfPalette.BatteryMid;
            return PerfPalette.BatteryLow;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            double d = Math.Min(w, h);
            if (d < 6 || !_hasBattery) return;

            var center = new Point(w / 2, h / 2);
            double r = d / 2 - _thickness / 2 - 0.5;
            if (r <= 1) return;

            dc.DrawEllipse(null, _track, center, r, r);

            double level = _percent < 0 ? 1.0 : Math.Min(1.0, _percent / 100.0);
            if (level >= 0.999)
            {
                dc.DrawEllipse(null, _progress, center, r, r);
            }
            else
            {
                // 极小电量也留 7.2°（Daozai 0.02 圈），让圆头帽显示成一个亮点
                DrawArc(dc, _progress, center, r, Math.Max(level * 360.0, 7.2));
            }

            if (_charging || _percent < 0)
                DrawBolt(dc, center, d);
            else
                DrawPercent(dc, center, d, r);
        }

        private void DrawBolt(DrawingContext dc, Point center, double d)
        {
            double scale = d * 0.60 / 20.0;   // 闪电占徽标 60%（按 20×20 坐标系等比缩放）
            dc.PushTransform(new TranslateTransform(center.X - 10 * scale, center.Y - 10 * scale));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawGeometry(_glyph, null, Bolt);
            dc.Pop();
            dc.Pop();
        }

        private void DrawPercent(DrawingContext dc, Point center, double d, double r)
        {
            string text = _percent.ToString(CultureInfo.InvariantCulture);
            double inner = Math.Max(2.0, 2.0 * (r - _thickness / 2.0));
            // 两位数字按徽标直径 0.36 倍（再大就会压到圆环上）；三位（100%）按内径压缩
            double size = Math.Min(d * 0.36, inner * 0.82 / (text.Length * 0.62));
            if (size < 4.0) return;

            var ft = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _typeface,
                Math.Round(size, 1),
                _glyph,
                VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                TextAlignment = TextAlignment.Center
            };
            dc.DrawText(ft, new Point(center.X, center.Y - ft.Height / 2.0 + d * 0.01));
        }

        private static void DrawArc(DrawingContext dc, Pen pen, Point center, double radius, double sweep)
        {
            const double startAngle = -90.0;   // 12 点方向
            double endAngle = startAngle + sweep;
            Point start = PointOnCircle(center, radius, startAngle);
            Point end = PointOnCircle(center, radius, endAngle);

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(radius, radius), 0, sweep > 180.0, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }

        private static Point PointOnCircle(Point center, double radius, double angleDeg)
        {
            double rad = angleDeg * Math.PI / 180.0;
            return new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
        }

        private static Geometry BoltGeometry()
        {
            // 20×20 坐标系里的闪电
            var g = Geometry.Parse("M 11.4,0.8 L 4.6,11.2 L 9.2,11.2 L 7.2,19.2 L 15.4,8.0 L 10.4,8.0 Z");
            g.Freeze();
            return g;
        }
    }
}
