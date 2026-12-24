using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace Island
{
    /// <summary>系统性能页的配色（参考 Daozai 的配色）：设备点亮绿 #21EB54、CPU 青 #63DACF、GPU 紫 #AB9CF5、内存金 #E9BD75、磁盘粉、网络蓝。</summary>
    internal static class PerfPalette
    {
        public static readonly Color Cpu = Color.FromRgb(0x63, 0xDA, 0xCF);
        public static readonly Color Gpu = Color.FromRgb(0xAB, 0x9C, 0xF5);
        public static readonly Color Mem = Color.FromRgb(0xE9, 0xBD, 0x75);
        public static readonly Color Disk = Color.FromRgb(0xFF, 0x7B, 0xA8);
        public static readonly Color Net = Color.FromRgb(0x6F, 0xB6, 0xFF);
        public static readonly Color TopCpu = Color.FromRgb(0x21, 0xEB, 0x54);
        public static readonly Color TopMem = Color.FromRgb(0xFF, 0xB4, 0x54);
        // 电池环（参考 Daozai paint::battery / theme）：充电绿 = CHARGE；不充电时按电量四档递减
        public static readonly Color Charge = Color.FromRgb(0x21, 0xEB, 0x54);
        public static readonly Color BatteryFull = Color.FromRgb(0x21, 0xEB, 0x54);   // ≥60%：绿
        public static readonly Color BatteryGood = Color.FromRgb(0xB8, 0xE3, 0x32);   // 40–59%：绿黄
        public static readonly Color BatteryMid = Color.FromRgb(0xFF, 0x8A, 0x3D);    // 20–39%：橙
        public static readonly Color BatteryLow = Color.FromRgb(0xF2, 0x30, 0x46);    // <20%：红
        public static readonly Color Battery = Color.FromRgb(0xDC, 0xDC, 0xE0);       // 电量未知：灰

        public static Color Alpha(Color c, byte a)
        {
            return Color.FromArgb(a, c.R, c.G, c.B);
        }

        /// <summary>向白色提亮（胶囊上的小图表用：深色胶囊里原色偏闷，提高明度更清楚）。</summary>
        public static Color Lighten(Color c, double amount)
        {
            amount = Math.Max(0, Math.Min(1, amount));
            return Color.FromRgb(
                (byte)Math.Round(c.R + (255 - c.R) * amount),
                (byte)Math.Round(c.G + (255 - c.G) * amount),
                (byte)Math.Round(c.B + (255 - c.B) * amount));
        }
    }

    /// <summary>
    /// 迷你折线（支持两条线：磁盘读写、网络上下行）。自己 OnRender 画，避免每次更新重建 UI。
    /// 自动缩放，并带一个下限（空闲值很小的时候不会把噪声画成大山）。
    /// </summary>
    internal sealed class Sparkline : FrameworkElement
    {
        private const int Cap = 48;

        private readonly double[] _a = new double[Cap];
        private readonly double[] _b = new double[Cap];
        private int _count;
        private int _next;
        private readonly Color _ca;
        private readonly Color _cb;
        private readonly Brush _fillBrush;
        private readonly Brush _baseBrush;
        private readonly Pen _lineA;
        private readonly Pen _glowA;
        private readonly Pen _lineB;
        private readonly Pen _glowB;

        /// <summary>自动缩放的数值下限（单位同数据，比如百分比就填 30）。</summary>
        public double Floor = 20;

        public Sparkline(Color ca, Color cb)
        {
            _ca = ca;
            _cb = cb;
            IsHitTestVisible = false;
            var area = new LinearGradientBrush(PerfPalette.Alpha(ca, 0x38), PerfPalette.Alpha(ca, 0x00), 90)
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1)
            };
            area.Freeze();
            _fillBrush = area;
            _baseBrush = Theme.Brush(Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF));
            _lineA = Pen(PerfPalette.Alpha(ca, 0xFF), 1.35);
            _glowA = Pen(PerfPalette.Alpha(ca, 0x33), 4.0);
            _lineB = Pen(PerfPalette.Alpha(cb, 0xFF), 1.1);
            _glowB = Pen(PerfPalette.Alpha(cb, 0x28), 3.0);
        }

        private static Pen Pen(Color c, double width)
        {
            var p = new Pen(Theme.Brush(c), width)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            p.Freeze();
            return p;
        }

        public void Push(double a, double b = double.NaN)
        {
            _a[_next] = a;
            _b[_next] = b;
            _next = (_next + 1) % Cap;
            if (_count < Cap) _count++;
            InvalidateVisual();
        }

        public void Clear()
        {
            _count = 0;
            _next = 0;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 4 || h < 4) return;

            // 底部基线
            dc.DrawRectangle(_baseBrush, null, new Rect(0, h - 1, w, 1));

            if (_count < 2) return;

            double max = 0;
            for (int i = 0; i < _count; i++)
            {
                int idx = (_next - _count + i + Cap) % Cap;
                if (_a[idx] > max) max = _a[idx];
                double b = _b[idx];
                if (!double.IsNaN(b) && b > max) max = b;
            }
            double scale = Math.Max(max * 1.12, Floor * 1.12);
            if (scale < 1e-9) scale = 1;

            // 数据还没攒满时把已有历史铺满整宽（否则开头只有最右边一小段线，看着像没画）
            double step = _count > 1 ? w / (_count - 1) : w;
            double x0 = 0;
            double usable = Math.Max(1, h - 4.0);

            var lineA = new StreamGeometry();
            using (var g = lineA.Open())
            {
                bool first = true;
                for (int i = 0; i < _count; i++)
                {
                    int idx = (_next - _count + i + Cap) % Cap;
                    double x = x0 + i * step;
                    double y = h - 1.5 - Math.Min(1.0, _a[idx] / scale) * usable;
                    if (first) { g.BeginFigure(new Point(x, y), false, false); first = false; }
                    else g.LineTo(new Point(x, y), true, true);
                }
            }
            lineA.Freeze();

            var area = new StreamGeometry();
            using (var g = area.Open())
            {
                g.BeginFigure(new Point(x0, h - 1), true, true);
                for (int i = 0; i < _count; i++)
                {
                    int idx = (_next - _count + i + Cap) % Cap;
                    double x = x0 + i * step;
                    double y = h - 1.5 - Math.Min(1.0, _a[idx] / scale) * usable;
                    g.LineTo(new Point(x, y), true, true);
                }
                g.LineTo(new Point(x0 + (_count - 1) * step, h - 1), true, true);
            }
            area.Freeze();

            dc.DrawGeometry(_fillBrush, null, area);
            dc.DrawGeometry(null, _glowA, lineA);
            dc.DrawGeometry(null, _lineA, lineA);

            bool hasB = false;
            for (int i = 0; i < _count; i++)
            {
                int idx = (_next - _count + i + Cap) % Cap;
                if (!double.IsNaN(_b[idx])) { hasB = true; break; }
            }
            if (!hasB) return;

            var lineB = new StreamGeometry();
            using (var g = lineB.Open())
            {
                bool first = true;
                for (int i = 0; i < _count; i++)
                {
                    int idx = (_next - _count + i + Cap) % Cap;
                    double b = _b[idx];
                    if (double.IsNaN(b)) continue;
                    double x = x0 + i * step;
                    double y = h - 1.5 - Math.Min(1.0, b / scale) * usable;
                    if (first) { g.BeginFigure(new Point(x, y), false, false); first = false; }
                    else g.LineTo(new Point(x, y), true, true);
                }
            }
            lineB.Freeze();
            dc.DrawGeometry(null, _glowB, lineB);
            dc.DrawGeometry(null, _lineB, lineB);
        }
    }

    /// <summary>竖向点阵仪表：一条圆角轨道 + 2 列点阵，从底部填充到当前值，填充边界有亮线（Daozai 同款电池感）。</summary>
    internal sealed class DotMatrixGauge : FrameworkElement
    {
        private readonly Brush _trackFill;
        private readonly Pen _trackPen;
        private readonly Brush _cellDim;
        private readonly Brush _cellLit;
        private readonly Brush _fill;
        private readonly Brush _cap;
        private readonly Brush _capGlow;
        private double _value;

        public DotMatrixGauge(Color accent)
        {
            _trackFill = Theme.Brush(Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF));
            _trackPen = new Pen(Theme.Brush(PerfPalette.Alpha(accent, 0x3C)), 1.0);
            _trackPen.Freeze();
            _cellDim = Theme.Brush(PerfPalette.Alpha(accent, 0x34));
            _cellLit = Theme.Brush(PerfPalette.Alpha(accent, 0xC4));
            _fill = Theme.Brush(PerfPalette.Alpha(accent, 0x26));
            _cap = Theme.Brush(PerfPalette.Alpha(accent, 0xF4));
            _capGlow = Theme.Brush(PerfPalette.Alpha(accent, 0x3A));
            IsHitTestVisible = false;
        }

        public void SetValue(double v)
        {
            v = v < 0 ? 0 : (v > 1 ? 1 : v);
            if (Math.Abs(v - _value) < 0.004) return;
            _value = v;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 6 || h < 10) return;

            double r = Math.Min(5, w / 2);
            var track = new Rect(0.5, 0.5, w - 1, h - 1);
            dc.DrawRoundedRectangle(_trackFill, _trackPen, track, r, r);

            double fillTop = h - 1 - _value * (h - 2);
            if (_value > 0.01)
            {
                double fillH = Math.Max(2, h - fillTop - 1);
                double fr = Math.Min(r, fillH / 2);
                dc.DrawRoundedRectangle(_fill, null, new Rect(1, fillTop, w - 2, fillH), fr, fr);
            }

            // 点阵：2 列，行数按高度算
            int cols = 2;
            int rows = Math.Max(5, (int)((h - 6) / 4.6));
            double cellW = (w - 5.0) / cols;
            double cellH = (h - 4.0) / rows;
            double dot = Math.Min(2.6, Math.Min(cellW, cellH) * 0.42);
            double x0 = (w - cols * cellW) / 2.0;
            double y0 = (h - rows * cellH) / 2.0;
            for (int c = 0; c < cols; c++)
            {
                for (int rr = 0; rr < rows; rr++)
                {
                    double cx = x0 + c * cellW + cellW / 2;
                    double cy = y0 + rr * cellH + cellH / 2;
                    bool lit = cy >= fillTop;
                    dc.DrawRoundedRectangle(lit ? _cellLit : _cellDim, null,
                        new Rect(cx - dot / 2, cy - dot / 2, dot, dot), dot / 2, dot / 2);
                }
            }

            if (_value > 0.02)
            {
                dc.DrawRoundedRectangle(_capGlow, null, new Rect(1.5, fillTop - 2.5, w - 3, 5), 2.5, 2.5);
                dc.DrawRoundedRectangle(_cap, null, new Rect(1.5, fillTop - 0.7, w - 3, 1.6), 0.8, 0.8);
            }
        }
    }

    /// <summary>每核占用：一排小竖条，底部按占用填充。16 个逻辑处理器刚好一行。</summary>
    internal sealed class CoreBars : FrameworkElement
    {
        private readonly double[] _values = new double[64];
        private int _count;
        private readonly Brush _trackFill;
        private readonly Pen _trackPen;
        private readonly Brush _fill;
        private readonly Brush _cap;

        public CoreBars(Color accent)
        {
            _trackFill = Theme.Brush(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));
            _trackPen = new Pen(Theme.Brush(PerfPalette.Alpha(accent, 0x46)), 0.8);
            _trackPen.Freeze();
            _fill = Theme.Brush(PerfPalette.Alpha(accent, 0xB8));
            _cap = Theme.Brush(PerfPalette.Alpha(accent, 0xFF));
            IsHitTestVisible = false;
        }

        public void SetValues(double[] cores)
        {
            int n = cores == null ? 0 : Math.Min(cores.Length, _values.Length);
            bool changed = n != _count;
            for (int i = 0; i < n; i++)
            {
                double v = cores[i] / 100.0;
                if (Math.Abs(v - _values[i]) > 0.01) changed = true;
                _values[i] = v;
            }
            _count = n;
            if (changed) InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (_count <= 0 || w < 6 || h < 4) return;
            double gap = 2.0;
            double barW = Math.Min(5.0, (w - (_count - 1) * gap) / _count);
            if (barW < 1.2) { gap = 1.0; barW = (w - (_count - 1) * gap) / _count; }
            double total = _count * barW + (_count - 1) * gap;
            double x = (w - total) / 2.0;
            double radius = Math.Min(barW / 2, 2.2);
            for (int i = 0; i < _count; i++)
            {
                var track = new Rect(x, 0.5, barW, h - 1);
                dc.DrawRoundedRectangle(_trackFill, _trackPen, track, radius, radius);
                double v = _values[i];
                if (v > 0.02)
                {
                    double fh = Math.Max(1.8, (h - 2.0) * Math.Min(1.0, v));
                    double fr = Math.Min(radius, fh / 2);
                    dc.DrawRoundedRectangle(_fill, null, new Rect(x, h - 1 - fh, barW, fh), fr, fr);
                    dc.DrawRoundedRectangle(_cap, null, new Rect(x, h - 2 - fh, barW, 1.4), 0.7, 0.7);
                }
                x += barW + gap;
            }
        }
    }

    /// <summary>横向点阵条（显存/内存的占用条，视觉语言和竖向仪表一致）。</summary>
    internal sealed class DotStrip : FrameworkElement
    {
        private readonly Brush _trackFill;
        private readonly Pen _trackPen;
        private readonly Brush _cellDim;
        private readonly Brush _cellLit;
        private readonly Brush _fill;
        private readonly Brush _cap;
        private double _value;

        public DotStrip(Color accent)
        {
            _trackFill = Theme.Brush(Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF));
            _trackPen = new Pen(Theme.Brush(PerfPalette.Alpha(accent, 0x32)), 0.8);
            _trackPen.Freeze();
            _cellDim = Theme.Brush(PerfPalette.Alpha(accent, 0x30));
            _cellLit = Theme.Brush(PerfPalette.Alpha(accent, 0xBE));
            _fill = Theme.Brush(PerfPalette.Alpha(accent, 0x26));
            _cap = Theme.Brush(PerfPalette.Alpha(accent, 0xF4));
            IsHitTestVisible = false;
        }

        public void SetValue(double v)
        {
            v = v < 0 ? 0 : (v > 1 ? 1 : v);
            if (Math.Abs(v - _value) < 0.004) return;
            _value = v;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 8 || h < 5) return;
            double r = h / 2.0;
            dc.DrawRoundedRectangle(_trackFill, _trackPen, new Rect(0.4, 0.4, w - 0.8, h - 0.8), r, r);
            double fillW = Math.Max(0, _value * (w - 2));
            if (fillW > 1)
            {
                dc.DrawRoundedRectangle(_fill, null, new Rect(1, 1, fillW, h - 2), r - 1, r - 1);
            }
            int cols = Math.Max(6, (int)((w - 4) / 4.0));
            int rows = 2;
            double cellW = (w - 3.0) / cols;
            double cellH = h / rows;
            double dot = Math.Min(1.8, Math.Min(cellW, cellH) * 0.34);
            double x0 = 1.5;
            for (int c = 0; c < cols; c++)
            {
                for (int rr = 0; rr < rows; rr++)
                {
                    double cx = x0 + c * cellW + cellW / 2;
                    double cy = (rr + 0.5) * cellH;
                    bool lit = cx <= 1 + fillW;
                    dc.DrawRoundedRectangle(lit ? _cellLit : _cellDim, null,
                        new Rect(cx - dot / 2, cy - dot / 2, dot, dot), dot / 2, dot / 2);
                }
            }
            if (_value > 0.02)
            {
                double x = Math.Min(w - 2, 1 + fillW);
                dc.DrawRoundedRectangle(_cap, null, new Rect(x - 0.8, 1.5, 1.6, h - 3), 0.8, 0.8);
            }
        }
    }

    /// <summary>进程图标：从 exe 里抽关联图标（失败就返回 null，行内画彩色首字母兜底）。按进程名缓存。</summary>
    internal static class ProcIcons
    {
        private static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private static readonly object Gate = new object();   // 采样线程会预取图标，UI 线程也会取

        public static ImageSource Get(string name, string path)
        {
            string key = name ?? "";
            lock (Gate)
            {
                ImageSource cached;
                if (Cache.TryGetValue(key, out cached)) return cached;

                ImageSource result = null;
                if (!string.IsNullOrEmpty(path))
                {
                    try
                    {
                        using (var icon = Drawing.Icon.ExtractAssociatedIcon(path))
                        {
                            if (icon != null)
                            {
                                result = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                                    BitmapSizeOptions.FromEmptyOptions());
                                result.Freeze();
                            }
                        }
                    }
                    catch
                    {
                        // 系统进程/无权限：走首字母兜底
                    }
                }
                Cache[key] = result;
                return result;
            }
        }
    }
}
