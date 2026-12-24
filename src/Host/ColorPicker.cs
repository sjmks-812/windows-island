using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Island
{
    /// <summary>
    /// 内嵌调色盘：HSV 取色区 + 色相条 + 透明度条 + Hex 输入。
    /// 纯 WPF 手写（不引第三方取色库）：取色区用两层渐变叠出来（横向 白→纯色，纵向 透明→黑），
    /// 鼠标按下/拖拽时按相对位置换算 S/V；色相条同理按 X 换算 H；透明度条按 X 换算 A。
    /// 用法：AddColorRow 里 new 一个、SetColor(当前值)，订阅 Changed 写配置即可。
    /// </summary>
    internal sealed class ColorPicker : Grid
    {
        private const double SvWidth = 208;
        private const double SvHeight = 84;
        private const double BarWidth = 208;
        private const double BarHeight = 14;

        private double _h;      // 0..360
        private double _s = 1;  // 0..1
        private double _v = 1;  // 0..1
        private byte _a = 255;

        private readonly Rectangle _svBase;    // 白色→纯色（横向）
        private readonly Rectangle _svShade;   // 透明→黑（纵向）
        private readonly Ellipse _svThumb;
        private readonly Rectangle _hueFill;
        private readonly Ellipse _hueThumb;
        private readonly Rectangle _alphaFill;
        private readonly Ellipse _alphaThumb;
        private readonly TextBox _hex;
        private readonly TextBlock _hint;

        private bool _syncing;
        private bool _draggingSv, _draggingHue, _draggingAlpha;

        /// <summary>用户改色（拖取色区/色相/透明度/输入 Hex）时触发；程序 SetColor 不触发。</summary>
        public event EventHandler Changed;

        public Color Color { get { return ColorFromHsv(_h, _s, _v, _a); } }

        public ColorPicker()
        {
            var stack = new StackPanel();
            Children.Add(stack);

            // ---------- SV 取色区 ----------
            var svHost = new Canvas
            {
                Width = SvWidth,
                Height = SvHeight,
                ClipToBounds = true,
                Cursor = Cursors.Cross,
                Margin = new Thickness(0, 0, 0, 6)
            };
            _svBase = new Rectangle { Width = SvWidth, Height = SvHeight };
            _svShade = new Rectangle { Width = SvWidth, Height = SvHeight };
            _svThumb = new Ellipse
            {
                Width = 12,
                Height = 12,
                Stroke = Brushes.White,
                StrokeThickness = 1.6,
                IsHitTestVisible = false,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 3,
                    ShadowDepth = 0,
                    Opacity = 0.7,
                    Color = Colors.Black
                }
            };
            svHost.Children.Add(_svBase);
            svHost.Children.Add(_svShade);
            svHost.Children.Add(_svThumb);
            svHost.MouseLeftButtonDown += (s, e) => { _draggingSv = true; svHost.CaptureMouse(); PickSv(e.GetPosition(svHost)); };
            svHost.MouseMove += (s, e) => { if (_draggingSv) PickSv(e.GetPosition(svHost)); };
            svHost.MouseLeftButtonUp += (s, e) => { _draggingSv = false; svHost.ReleaseMouseCapture(); };
            stack.Children.Add(svHost);

            // ---------- 色相条 ----------
            var hueHost = new Canvas
            {
                Width = BarWidth,
                Height = BarHeight,
                ClipToBounds = true,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 0, 4)
            };
            _hueFill = new Rectangle { Width = BarWidth, Height = BarHeight, RadiusX = 3, RadiusY = 3 };
            _hueThumb = new Ellipse
            {
                Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 1.6, IsHitTestVisible = false
            };
            hueHost.Children.Add(_hueFill);
            hueHost.Children.Add(_hueThumb);
            hueHost.MouseLeftButtonDown += (s, e) => { _draggingHue = true; hueHost.CaptureMouse(); PickHue(e.GetPosition(hueHost).X); };
            hueHost.MouseMove += (s, e) => { if (_draggingHue) PickHue(e.GetPosition(hueHost).X); };
            hueHost.MouseLeftButtonUp += (s, e) => { _draggingHue = false; hueHost.ReleaseMouseCapture(); };
            stack.Children.Add(hueHost);

            // ---------- 透明度条（底下垫棋盘格，才能看出半透明）----------
            var alphaHost = new Canvas
            {
                Width = BarWidth,
                Height = BarHeight,
                ClipToBounds = true,
                Cursor = Cursors.SizeWE,
                Margin = new Thickness(0, 0, 0, 6)
            };
            alphaHost.Children.Add(new Rectangle
            {
                Width = BarWidth,
                Height = BarHeight,
                RadiusX = 3,
                RadiusY = 3,
                Fill = CheckerBrush()
            });
            _alphaFill = new Rectangle { Width = BarWidth, Height = BarHeight, RadiusX = 3, RadiusY = 3 };
            _alphaThumb = new Ellipse
            {
                Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 1.6, IsHitTestVisible = false
            };
            alphaHost.Children.Add(_alphaFill);
            alphaHost.Children.Add(_alphaThumb);
            alphaHost.MouseLeftButtonDown += (s, e) => { _draggingAlpha = true; alphaHost.CaptureMouse(); PickAlpha(e.GetPosition(alphaHost).X); };
            alphaHost.MouseMove += (s, e) => { if (_draggingAlpha) PickAlpha(e.GetPosition(alphaHost).X); };
            alphaHost.MouseLeftButtonUp += (s, e) => { _draggingAlpha = false; alphaHost.ReleaseMouseCapture(); };
            stack.Children.Add(alphaHost);

            // ---------- Hex + 提示 ----------
            var bottom = new StackPanel { Orientation = Orientation.Horizontal };
            _hex = new TextBox
            {
                Width = 106,
                Height = 26,
                FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _hex.TextChanged += (s, e) =>
            {
                if (_syncing) return;
                string norm = IslandConfig.NormalizeHex(_hex.Text, "");
                if (norm.Length != 9) return;   // 打到一半不生效
                var c = IslandConfig.ParseHex(norm, Color);
                SetColor(c);
                Raise();
            };
            bottom.Children.Add(_hex);
            _hint = new TextBlock
            {
                FontSize = 10.5,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x96))
            };
            bottom.Children.Add(_hint);
            stack.Children.Add(bottom);

            SetColor(Color.FromArgb(0xFF, 0x12, 0x12, 0x17));
        }

        /// <summary>外部写入颜色（不触发 Changed）。</summary>
        public void SetColor(Color c)
        {
            _a = c.A;
            double h, s, v;
            ToHsv(c, out h, out s, out v);
            _h = h; _s = s; _v = v;
            SyncVisuals();
        }

        private void Raise()
        {
            var handler = Changed;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private void PickSv(Point p)
        {
            _s = Clamp01(p.X / SvWidth);
            _v = 1 - Clamp01(p.Y / SvHeight);
            SyncVisuals();
            Raise();
        }

        private void PickHue(double x)
        {
            _h = Clamp01(x / BarWidth) * 360.0;
            SyncVisuals();
            Raise();
        }

        private void PickAlpha(double x)
        {
            _a = (byte)Math.Round(Clamp01(x / BarWidth) * 255);
            SyncVisuals();
            Raise();
        }

        /// <summary>把当前 H/S/V/A 映射到各个控件（渐变、游标位置、Hex 文本）。</summary>
        private void SyncVisuals()
        {
            var pure = ColorFromHsv(_h, 1, 1, 255);

            _svBase.Fill = Freeze(new LinearGradientBrush(Colors.White, pure, new Point(0, 0.5), new Point(1, 0.5)));
            _svShade.Fill = Freeze(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, new Point(0.5, 0), new Point(0.5, 1)));

            Canvas.SetLeft(_svThumb, _s * SvWidth - 6);
            Canvas.SetTop(_svThumb, (1 - _v) * SvHeight - 6);
            _svThumb.Stroke = _v > 0.6 && _s < 0.4 ? Brushes.Black : Brushes.White;

            var hueStops = new GradientStopCollection
            {
                new GradientStop(Colors.Red, 0),
                new GradientStop(Colors.Yellow, 1.0 / 6),
                new GradientStop(Colors.Lime, 2.0 / 6),
                new GradientStop(Colors.Cyan, 3.0 / 6),
                new GradientStop(Colors.Blue, 4.0 / 6),
                new GradientStop(Colors.Magenta, 5.0 / 6),
                new GradientStop(Colors.Red, 1)
            };
            _hueFill.Fill = Freeze(new LinearGradientBrush(hueStops, new Point(0, 0.5), new Point(1, 0.5)));
            Canvas.SetLeft(_hueThumb, _h / 360.0 * BarWidth - 6);
            Canvas.SetTop(_hueThumb, (BarHeight - 12) / 2.0);

            var solid = ColorFromHsv(_h, _s, _v, 255);
            _alphaFill.Fill = Freeze(new LinearGradientBrush(
                Color.FromArgb(0, solid.R, solid.G, solid.B),
                Color.FromArgb(255, solid.R, solid.G, solid.B),
                new Point(0, 0.5), new Point(1, 0.5)));
            Canvas.SetLeft(_alphaThumb, _a / 255.0 * BarWidth - 6);
            Canvas.SetTop(_alphaThumb, (BarHeight - 12) / 2.0);

            var current = ColorFromHsv(_h, _s, _v, _a);
            string hex = IslandConfig.ToHex(current);
            _syncing = true;
            _hex.Text = hex;
            _syncing = false;
            _hint.Text = "A=" + _a + "（0 全透明 / 255 不透明）";
        }

        private static Brush CheckerBrush()
        {
            var dg = new DrawingGroup();
            var light = new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 8, 8)));
            var dark = new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xC0, 0xC0, 0xC6)), null,
                Geometry.Parse("M0,0 L4,0 L4,4 L8,4 L8,8 L4,8 L4,4 L0,4 Z"));
            dg.Children.Add(light);
            dg.Children.Add(dark);
            var brush = new DrawingBrush(dg)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 8, 8),
                ViewportUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None
            };
            brush.Freeze();
            return brush;
        }

        private static Brush Freeze(Brush b)
        {
            b.Freeze();
            return b;
        }

        private static double Clamp01(double v)
        {
            if (double.IsNaN(v)) return 0;
            return v < 0 ? 0 : (v > 1 ? 1 : v);
        }

        // ---------- HSV <-> RGB（WPF 没有内置转换） ----------

        public static Color ColorFromHsv(double h, double s, double v, byte a)
        {
            h = h % 360; if (h < 0) h += 360;
            double c = v * s;
            double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
            double m = v - c;
            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromArgb(a,
                (byte)Math.Round((r + m) * 255),
                (byte)Math.Round((g + m) * 255),
                (byte)Math.Round((b + m) * 255));
        }

        public static void ToHsv(Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double d = max - min;
            v = max;
            s = max <= 0 ? 0 : d / max;
            if (d <= 0) { h = 0; return; }
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * (((b - r) / d) + 2);
            else h = 60 * (((r - g) / d) + 4);
            if (h < 0) h += 360;
        }
    }
}
