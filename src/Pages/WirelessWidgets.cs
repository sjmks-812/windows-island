using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Island
{
    /// <summary>无线设备页的配色 / 文案 / 图标（集中放一处，页面和卡片都从这里取）。</summary>
    internal static class WirelessVisual
    {
        // 四档电量色，参考 Daozai theme：>=50 绿 / >=20 黄 / >=10 橙 / <10 红
        public static readonly Color Green = Color.FromRgb(0x30, 0xD1, 0x58);
        public static readonly Color Yellow = Color.FromRgb(0xFF, 0xC4, 0x3D);
        public static readonly Color Orange = Color.FromRgb(0xFF, 0x8A, 0x3D);
        public static readonly Color Red = Color.FromRgb(0xF2, 0x30, 0x46);
        /// <summary>已连接但设备不报电量（如 2.4G 接收器/耳机盒）——蓝，和"有电量"区分开。</summary>
        public static readonly Color Linked = Color.FromRgb(0x0A, 0x84, 0xFF);
        /// <summary>未连接。</summary>
        public static readonly Color Offline = Color.FromRgb(0x6E, 0x6E, 0x78);

        public static Color AccentFor(WirelessDevice d)
        {
            if (d == null) return Offline;
            if (!d.Connected) return Offline;
            if (!d.HasBattery) return Linked;
            int b = d.BatteryPercent;
            if (b >= 50) return Green;
            if (b >= 20) return Yellow;
            if (b >= 10) return Orange;
            return Red;
        }

        /// <summary>卡片中央的大字：有电量且已连接才显示百分比，否则显示连接状态。</summary>
        public static string ValueText(WirelessDevice d)
        {
            if (d == null) return "";
            // 未连接时不显示百分比：系统会缓存"上次读数"，当成现值会误导
            if (!d.Connected) return "未连接";
            return d.HasBattery ? d.BatteryPercent + "%" : "已连接";
        }

        /// <summary>电量来源文案（只有真读到电量时才显示）。</summary>
        public static string SourceText(WirelessBatteryFrom from)
        {
            switch (from)
            {
                case WirelessBatteryFrom.Windows: return "系统电量";
                case WirelessBatteryFrom.Gatt: return "蓝牙电池服务";
                case WirelessBatteryFrom.Hid: return "HID 电量";
                default: return "";
            }
        }

        public static string TooltipText(WirelessDevice d)
        {
            if (d == null) return "";
            var sb = new System.Text.StringBuilder();
            sb.Append(d.Name);
            sb.Append('\n');
            if (d.Connected)
            {
                if (d.HasBattery)
                {
                    sb.Append("已连接 · ").Append(d.BatteryPercent).Append('%');
                    string src = SourceText(d.BatteryFrom);
                    if (src.Length > 0) sb.Append("（").Append(src).Append("）");
                }
                else
                {
                    sb.Append("已连接 · 设备不报电量");
                }
            }
            else
            {
                sb.Append(d.Remembered ? "已配对 · 当前未连接" : "未连接");
                // 系统会保留"上次读数"，这里只当作参考写在悬停提示里
                if (d.HasBattery) sb.Append("（上次读数 ").Append(d.BatteryPercent).Append("%）");
            }
            sb.Append('\n').Append("MAC ").Append(d.Mac);
            return sb.ToString();
        }

        private static readonly Dictionary<WirelessKind, string> Glyphs = new Dictionary<WirelessKind, string>
        {
            // 16x16 设计坐标，全部用描边（Stroke）画，和 tab 图标同一个风格
            { WirelessKind.Headphone, "M2.6,9.2 V7.6 A5.4,5.4 0 0 1 13.4,7.6 V9.2 M2.2,9.2 H4.6 V13.2 H2.2 Z M11.4,9.2 H13.8 V13.2 H11.4 Z" },
            { WirelessKind.Speaker, "M2,6.2 H4.8 L8.6,3.4 V12.6 L4.8,9.8 H2 Z M11,5.6 A3.4,3.4 0 0 1 11,10.4" },
            { WirelessKind.Keyboard, "M1.4,5 H14.6 V11.6 H1.4 Z M3.4,7.3 H4.4 M6,7.3 H7 M8.6,7.3 H9.6 M11.2,7.3 H12.2 M4.4,9.5 H11.6" },
            { WirelessKind.Mouse, "M8,2.2 A3.4,3.4 0 0 1 11.4,5.6 V10.4 A3.4,3.4 0 0 1 4.6,10.4 V5.6 A3.4,3.4 0 0 1 8,2.2 Z M8,3 V6.6 M6.4,6.6 H9.6" },
            { WirelessKind.Gamepad, "M4.2,6.2 H11.8 A2.4,2.4 0 0 1 14,9.4 L13.4,11.2 A1.5,1.5 0 0 1 10.7,11.6 L9.6,10.2 H6.4 L5.3,11.6 A1.5,1.5 0 0 1 2.6,11.2 L2,9.4 A2.4,2.4 0 0 1 4.2,6.2 Z M5.4,8.6 H6.8 M6.1,8 V9.4 M10.2,8.6 H10.3" },
            { WirelessKind.Other, "M8,2.4 A5.6,5.6 0 1 1 7.9,2.4 Z M8,8 V12.6" },
        };

        public static Geometry GlyphFor(WirelessKind kind)
        {
            string data;
            if (!Glyphs.TryGetValue(kind, out data)) data = Glyphs[WirelessKind.Other];
            return Geometry.Parse(data);
        }
    }

    /// <summary>
    /// 设备卡上的电量环：暗底环 + 从 12 点顺时针按电量填充的亮弧，两端圆头。
    /// 没有电量（level &lt; 0）时只画底环，表示"设备不报电量"。
    /// 和 <see cref="RingGauge"/> 同一套几何，只是半径/线宽按卡片尺寸算。
    /// </summary>
    internal sealed class DeviceBatteryRing : FrameworkElement
    {
        private Pen _track;
        private Pen _arc;
        private Pen _glow;

        private Color _accent;
        private double _level = -1;
        private double _builtThickness;
        private Color _builtAccent;

        public DeviceBatteryRing()
        {
            IsHitTestVisible = false;
            SnapsToDevicePixels = true;
            Width = 62;
            Height = 62;
        }

        /// <summary>level &lt; 0 表示未知/不报电量（只画底环）。</summary>
        public void SetState(Color accent, double level)
        {
            if (level > 1) level = 1;
            if (level < 0) level = -1;
            if (_accent == accent && Math.Abs(level - _level) < 0.002) return;
            _accent = accent;
            _level = level;
            InvalidateVisual();
        }

        /// <summary>
        /// 线宽按实际直径算（不能放在 SetState 里：那时候控件还没量过，ActualWidth 是 0，
        /// 会被夹成 3px，环看起来就是一根细灰线）。
        /// </summary>
        private void EnsurePens(double diameter)
        {
            double thickness = Math.Round(diameter * 0.075, 1);
            if (thickness < 3.0) thickness = 3.0;

            if (_track != null
                && Math.Abs(thickness - _builtThickness) < 0.05
                && _builtAccent == _accent)
                return;

            _builtThickness = thickness;
            _builtAccent = _accent;
            _track = MakePen(PerfPalette.Alpha(_accent, 0x55), thickness);
            _arc = MakePen(_accent, thickness);
            _glow = MakePen(PerfPalette.Alpha(_accent, 0x30), thickness + 3.0);
        }

        private static Pen MakePen(Color color, double thickness)
        {
            var pen = new Pen(Theme.Brush(color), thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            pen.Freeze();
            return pen;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            double d = Math.Min(w, h);
            if (d < 10) return;

            EnsurePens(d);
            if (_track == null) return;

            double thickness = _track.Thickness;
            double r = d / 2.0 - thickness / 2.0 - 0.5;
            if (r <= 1) return;
            var center = new Point(w / 2.0, h / 2.0);

            dc.DrawEllipse(null, _track, center, r, r);
            if (_level <= 0.0001) return;

            double sweep = _level * 360.0;
            if (sweep < 9.0) sweep = 9.0;   // 极小值也留一个圆头亮点
            if (sweep >= 359.5)
            {
                dc.DrawEllipse(null, _glow, center, r, r);
                dc.DrawEllipse(null, _arc, center, r, r);
                return;
            }
            DrawArc(dc, _glow, center, r, sweep);
            DrawArc(dc, _arc, center, r, sweep);
        }

        private static void DrawArc(DrawingContext dc, Pen pen, Point center, double radius, double sweep)
        {
            const double startAngle = -90.0;   // 12 点方向
            Point start = PointOnCircle(center, radius, startAngle);
            Point end = PointOnCircle(center, radius, startAngle + sweep);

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
    /// 一张设备卡：电量环（环内画设备类型图标）+ 百分比/连接状态 + 设备名。
    /// 卡片是复用的：设备集合不变时只更新内容，不重建视觉树（避免每次轮询都重排）。
    /// </summary>
    internal sealed class DeviceCard
    {
        public const double CardWidth = 132;
        public const double CardHeight = 124;

        private readonly Border _root;
        private readonly DeviceBatteryRing _ring;
        private readonly Path _glyph;
        private readonly TextBlock _value;
        private readonly TextBlock _name;
        private readonly RectangleGeometry _clip;

        public DeviceCard()
        {
            _ring = new DeviceBatteryRing();
            _glyph = new Path
            {
                Data = WirelessVisual.GlyphFor(WirelessKind.Other),
                Stroke = Theme.TextFaintBrush,
                StrokeThickness = 1.25,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };

            var ringHost = new Grid { Width = 62, Height = 62, HorizontalAlignment = HorizontalAlignment.Center };
            ringHost.Children.Add(_ring);
            ringHost.Children.Add(_glyph);

            _value = UiKit.Text("—", 16.5, Theme.TextPrimaryBrush, FontWeights.Bold);
            _value.HorizontalAlignment = HorizontalAlignment.Center;
            _value.Margin = new Thickness(0, 7, 0, 0);

            _name = UiKit.Text("", 10.5, Theme.TextFaintBrush);
            _name.HorizontalAlignment = HorizontalAlignment.Center;
            _name.TextTrimming = TextTrimming.CharacterEllipsis;
            _name.TextAlignment = TextAlignment.Center;
            _name.Margin = new Thickness(0, 3, 0, 0);

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(ringHost);
            stack.Children.Add(_value);
            stack.Children.Add(_name);

            _clip = new RectangleGeometry();
            _root = new Border
            {
                Width = CardWidth,
                Height = CardHeight,
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(8, 6, 8, 6),
                Child = stack,
                Clip = _clip,
                SnapsToDevicePixels = true,
            };
            _root.SizeChanged += (s, e) => UpdateClip();
        }

        public FrameworkElement Root { get { return _root; } }

        public string DeviceId { get; private set; } = "";

        /// <summary>按可用宽度调整卡片宽（用户可以把"展开宽度"调到 424，4 张 132 的卡会溢出）。</summary>
        public void SetWidth(double width)
        {
            if (width < 70) width = 70;
            if (Math.Abs(_root.Width - width) < 0.5) return;
            _root.Width = width;
            UpdateClip();
        }

        private void UpdateClip()
        {
            _clip.Rect = new Rect(0, 0, Math.Max(0, _root.ActualWidth), Math.Max(0, _root.ActualHeight));
            _clip.RadiusX = 13;
            _clip.RadiusY = 13;
        }

        public void Bind(WirelessDevice d)
        {
            if (d == null) return;
            DeviceId = d.Id;

            Color accent = WirelessVisual.AccentFor(d);
            bool hasBattery = d.HasBattery;
            bool connected = d.Connected;

            _ring.SetState(accent, hasBattery && connected ? d.BatteryPercent / 100.0 : -1.0);
            _glyph.Data = WirelessVisual.GlyphFor(d.Kind);
            _glyph.Stroke = Theme.Brush(PerfPalette.Alpha(accent, connected ? (byte)0xFF : (byte)0x99));

            UiKit.SetText(_value, WirelessVisual.ValueText(d));
            _value.Foreground = connected ? Theme.Brush(accent) : Theme.TextFaintBrush;

            UiKit.SetText(_name, d.Name);
            _name.Foreground = connected ? Theme.TextBodyBrush : Theme.TextFaintBrush;

            _root.Background = MakeCardBackground(accent, connected);
            _root.BorderBrush = MakeCardStroke(accent, connected);
            _root.ToolTip = WirelessVisual.TooltipText(d);
        }

        private static Brush MakeCardBackground(Color accent, bool connected)
        {
            var bg = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
            };
            byte tint = connected ? (byte)0x0D : (byte)0x06;
            bg.GradientStops.Add(new GradientStop(PerfPalette.Alpha(accent, tint), 0.0));
            bg.GradientStops.Add(new GradientStop(Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF), 0.55));
            bg.GradientStops.Add(new GradientStop(Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF), 1.0));
            bg.Freeze();
            return bg;
        }

        private static Brush MakeCardStroke(Color accent, bool connected)
        {
            var stroke = new LinearGradientBrush(
                PerfPalette.Alpha(accent, connected ? (byte)0x70 : (byte)0x30),
                Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF),
                55);
            stroke.Freeze();
            return stroke;
        }
    }
}
