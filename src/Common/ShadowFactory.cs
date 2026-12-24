using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Island
{
    /// <summary>
    /// 阴影工厂：用 WPF 自己把"圆角矩形 + 高斯模糊"渲染成一张位图，运行时只贴图。
    /// 这样就不用给活动元素挂 DropShadowEffect —— 那个是软件位图模糊，尺寸一变就要重算，是掉帧主因。
    /// </summary>
    internal static class ShadowFactory
    {
        private static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>();
        private static readonly object Gate = new object();

        public static ImageSource Create(double width, double height, double corner, double pad, double scale)
        {
            // 量化到 2 DIP，避免动画过程中每帧生成新位图
            double qw = Math.Round(width / 2) * 2;
            double qh = Math.Round(height / 2) * 2;
            // 模糊半径跟着高度收：细线（7–8 DIP 高）用 13 的模糊半径会变成一团灰雾
            double blur = Math.Round(Math.Max(4.0, Math.Min(13.0, height * 0.45)) * 2) / 2;
            string key = qw + "x" + qh + "@" + blur + "@" + scale.ToString("0.##");
            lock (Gate)
            {
                ImageSource cached;
                if (Cache.TryGetValue(key, out cached)) return cached;

                var visual = new DrawingVisual();
                using (DrawingContext dc = visual.RenderOpen())
                {
                    var brush = new SolidColorBrush(Color.FromArgb(0xC8, 0x00, 0x00, 0x00));
                    brush.Freeze();
                    dc.DrawRoundedRectangle(brush, null,
                        new Rect(pad, pad, qw, qh), corner, corner);
                }
                visual.Effect = new BlurEffect
                {
                    Radius = blur,
                    KernelType = KernelType.Gaussian,
                    RenderingBias = RenderingBias.Quality
                };

                int pw = Math.Max(1, (int)Math.Ceiling((qw + pad * 2) * scale));
                int ph = Math.Max(1, (int)Math.Ceiling((qh + pad * 2) * scale));
                var bmp = new RenderTargetBitmap(pw, ph, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                bmp.Render(visual);
                bmp.Freeze();

                if (Cache.Count > 64) Cache.Clear();
                Cache[key] = bmp;
                return bmp;
            }
        }
    }
}
