using System;
using System.Windows;
using System.Windows.Media;

namespace Island
{
    /// <summary>
    /// 吉祥物视图：只有两只眼睛 + 少量表情小符号（参考 Daozai pet.rs / pet_expressions.rs 的极简风格）。
    /// 设计坐标固定 48×30（Daozai 表情图实际绘制框），按元素尺寸整体缩放；所有画刷/几何静态冻结。
    /// </summary>
    internal sealed class PetView : FrameworkElement
    {
        private const double DesignW = 48.0;
        private const double DesignH = 30.0;
        private const double EyeStroke = 3.6;
        private const double EyeOffsetX = 5.6;
        private const double EyeBaseY = 14.5;

        private static readonly Brush EyeBrush = Solid(0xF2, 0xF2, 0xF7);
        private static readonly Brush BlushBrush = Solid(0xFF, 0x8F, 0xA8, 0xE0);
        private static readonly Brush GoldBrush = Solid(0xFF, 0xD1, 0x66);
        private static readonly Brush PurpleBrush = Solid(0xA7, 0x8B, 0xFA);
        private static readonly Brush HeartBrush = Solid(0xFF, 0x6B, 0x9A);
        private static readonly Brush ExclaimBrush = Solid(0xFF, 0xC9, 0x4A);
        private static readonly Brush SleepBrush = Solid(0xAA, 0x9F, 0xFF);

        private static readonly Pen EyePen = Pen(0xF2, 0xF2, 0xF7, EyeStroke);
        private static readonly Pen MouthPen = Pen(0xF2, 0xF2, 0xF7, 1.6);
        private static readonly Pen MouthBoldPen = Pen(0xF2, 0xF2, 0xF7, 2.2);
        private static readonly Pen BlushLinePen = Pen(0xFF, 0x8F, 0xA8, 1.4);
        private static readonly Pen SleepPen = Pen(0xAA, 0x9F, 0xFF, 1.5);

        private static readonly Geometry Star4 = Frozen("M 5,0 L 6.2,3.8 L 10,5 L 6.2,6.2 L 5,10 L 3.8,6.2 L 0,5 L 3.8,3.8 Z");
        private static readonly Geometry HeartGeo = Frozen("M 5,9 C 1.6,6.4 0,4.6 0,2.9 C 0,1.3 1.2,0.2 2.7,0.2 C 3.8,0.2 4.6,0.8 5,1.6 C 5.4,0.8 6.2,0.2 7.3,0.2 C 8.8,0.2 10,1.3 10,2.9 C 10,4.6 8.4,6.4 5,9 Z");
        private static readonly Geometry ZGeo = Frozen("M 0,0 L 5,0 L 0,6 L 5,6");

        private PetFrame _frame = new PetFrame { Alpha = 1, Left = PetEye.Open(4.4), Right = PetEye.Open(4.4) };

        public PetView()
        {
            IsHitTestVisible = false;
            SnapsToDevicePixels = true;
        }

        public void SetFrame(PetFrame frame)
        {
            _frame = frame;
            InvalidateVisual();
        }

        private static Brush Solid(byte r, byte g, byte b, byte a = 0xFF)
        {
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        private static Pen Pen(byte r, byte g, byte b, double w)
        {
            var p = new Pen(Solid(r, g, b), w)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            p.Freeze();
            return p;
        }

        private static Geometry Frozen(string path)
        {
            var g = Geometry.Parse(path);
            g.Freeze();
            return g;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 8 || h < 6) return;
            PetFrame f = _frame;
            if (f.Alpha <= 0.01) return;

            double scale = Math.Min(w / DesignW, h / DesignH);
            if (scale <= 0) return;
            double ox = (w - DesignW * scale) / 2.0;
            double oy = (h - DesignH * scale) / 2.0;

            dc.PushTransform(new TranslateTransform(ox, oy));
            dc.PushTransform(new ScaleTransform(scale, scale));
            if (Math.Abs(f.BodyY) > 0.01) dc.PushTransform(new TranslateTransform(0, f.BodyY));
            dc.PushOpacity(Math.Min(1.0, Math.Max(0.0, f.Alpha)));

            DrawEye(dc, 0, f.Left);
            DrawEye(dc, 1, f.Right);
            DrawMouth(dc, f.Mouth);
            if (f.Blush > 0.02) DrawBlush(dc, f.Blush);
            if (f.BlushLines) DrawBlushLines(dc);
            DrawEffect(dc, f);

            dc.Pop();
            if (Math.Abs(f.BodyY) > 0.01) dc.Pop();
            dc.Pop();
            dc.Pop();
        }

        private static void DrawEye(DrawingContext dc, int index, PetEye eye)
        {
            double baseX = DesignW / 2.0 + (index == 0 ? -EyeOffsetX : EyeOffsetX);
            double cx = baseX + eye.X;
            double cy = EyeBaseY + eye.Y;
            if (eye.Height < 0.35 && Math.Abs(eye.Spread) < 0.2) return;   // 完全闭眼：不画

            var pts = new Point[13];
            for (int n = 0; n <= 12; n++)
            {
                double q = n / 6.0 - 1.0;
                pts[n] = new Point(cx + q * eye.Spread, cy + q * (eye.Height / 2.0 + eye.Tilt) + (1.0 - q * q) * eye.Curve);
            }
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(pts[0], false, false);
                for (int i = 1; i < pts.Length; i++) ctx.LineTo(pts[i], true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, EyePen, geo);
        }

        private static void DrawMouth(DrawingContext dc, PetMouth mouth)
        {
            switch (mouth)
            {
                case PetMouth.Smile:
                {
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                    {
                        ctx.BeginFigure(new Point(21.4, 21.3), false, false);
                        ctx.QuadraticBezierTo(new Point(24, 23.6), new Point(26.6, 21.3), true, false);
                    }
                    g.Freeze();
                    dc.DrawGeometry(null, MouthPen, g);
                    break;
                }
                case PetMouth.Laugh:
                {
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                    {
                        ctx.BeginFigure(new Point(20.6, 20.9), false, false);
                        ctx.QuadraticBezierTo(new Point(24, 25.4), new Point(27.4, 20.9), true, false);
                    }
                    g.Freeze();
                    dc.DrawGeometry(null, MouthBoldPen, g);
                    break;
                }
                case PetMouth.Flat:
                    dc.DrawLine(MouthPen, new Point(21.6, 21.7), new Point(26.4, 21.7));
                    break;
                case PetMouth.SmallO:
                    dc.DrawEllipse(EyeBrush, null, new Point(24, 21.8), 1.15, 1.35);
                    break;
            }
        }

        private static void DrawBlush(DrawingContext dc, double k)
        {
            dc.PushOpacity(Math.Min(1.0, Math.Max(0.0, k)));
            dc.DrawEllipse(BlushBrush, null, new Point(13.4, 20.1), 3.1, 1.9);
            dc.DrawEllipse(BlushBrush, null, new Point(34.6, 20.1), 3.1, 1.9);
            dc.Pop();
        }

        private static void DrawBlushLines(DrawingContext dc)
        {
            for (int side = 0; side < 2; side++)
            {
                double sx = side == 0 ? 1 : -1;
                double bx = 24 + sx * 9.4;
                double bx2 = 24 + sx * 11.9;
                dc.DrawLine(BlushLinePen, new Point(bx2, 18.4), new Point(bx, 21.6));
                dc.DrawLine(BlushLinePen, new Point(bx2 + sx * 1.6, 18.4), new Point(bx + sx * 1.6, 21.6));
            }
        }

        private static void DrawEffect(DrawingContext dc, PetFrame f)
        {
            double phase = Math.Min(1.0, Math.Max(0.0, f.EffectPhase));
            switch (f.Effect)
            {
                case PetEffect.GoldStarLeft:
                    Star(dc, 11.0, 8.4, 0.55 + 0.18 * Math.Sin(phase * Math.PI * 2), GoldBrush);
                    break;
                case PetEffect.GoldStarRight:
                    Star(dc, 37.0, 8.4, 0.55 + 0.18 * Math.Sin(phase * Math.PI * 2), GoldBrush);
                    break;
                case PetEffect.GoldStars:
                    Star(dc, 10.6, 8.2, 0.62 + 0.22 * Math.Sin(phase * Math.PI * 2), GoldBrush);
                    Star(dc, 37.4, 7.6, 0.55 + 0.22 * Math.Sin(phase * Math.PI * 2 + Math.PI), GoldBrush);
                    break;
                case PetEffect.PurpleStar:
                    Star(dc, 36.6, 9.0, 0.55 + 0.22 * Math.Sin(phase * Math.PI * 2), PurpleBrush);
                    break;
                case PetEffect.Heart:
                {
                    double rise = phase * 11.0;
                    dc.PushOpacity(Math.Max(0.0, 1.0 - phase * 0.55));
                    Heart(dc, 36.0, 19.6 - rise, 0.55);
                    dc.Pop();
                    break;
                }
                case PetEffect.Exclaim:
                {
                    double pulse = 0.75 + 0.25 * Math.Sin(phase * Math.PI * 2);
                    dc.PushOpacity(pulse);
                    dc.DrawRoundedRectangle(ExclaimBrush, null, new Rect(36.2, 6.4, 2.2, 5.4), 1.1, 1.1);
                    dc.DrawEllipse(ExclaimBrush, null, new Point(37.3, 14.1), 1.15, 1.15);
                    dc.Pop();
                    break;
                }
                case PetEffect.SleepZ:
                    Letter(dc, 33.4, 8.3 + Math.Sin(phase * Math.PI * 2) * 0.8, 0.85);
                    break;
                case PetEffect.SleepZZ:
                    Letter(dc, 32.6, 9.2 + Math.Sin(phase * Math.PI * 2) * 0.7, 0.8);
                    Letter(dc, 37.2, 5.6 + Math.Sin(phase * Math.PI * 2 + 1.2) * 0.6, 0.55);
                    break;
            }
        }

        private static void Star(DrawingContext dc, double x, double y, double s, Brush brush)
        {
            dc.PushTransform(new TranslateTransform(x, y));
            dc.PushTransform(new ScaleTransform(s, s));
            dc.DrawGeometry(brush, null, Star4);
            dc.Pop();
            dc.Pop();
        }

        private static void Heart(DrawingContext dc, double x, double y, double s)
        {
            dc.PushTransform(new TranslateTransform(x, y));
            dc.PushTransform(new ScaleTransform(s, s));
            dc.DrawGeometry(HeartBrush, null, HeartGeo);
            dc.Pop();
            dc.Pop();
        }

        private static void Letter(DrawingContext dc, double x, double y, double s)
        {
            dc.PushTransform(new TranslateTransform(x, y));
            dc.PushTransform(new ScaleTransform(s, s));
            dc.DrawGeometry(null, SleepPen, ZGeo);
            dc.Pop();
            dc.Pop();
        }
    }
}
