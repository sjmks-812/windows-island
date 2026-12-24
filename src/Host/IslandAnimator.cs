using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Island
{
    /// <summary>
    /// 面板唯一的动画入口：宽度/高度/圆角/阴影统一由它驱动，**新动画一定先停掉旧动画**。
    /// 之前几次 bug（收起中又展开、动画叠加导致残影/方框）根因就是多处各自改同一个属性；
    /// 以后凡是动画面板尺寸，只走这里。
    /// </summary>
    internal sealed class IslandAnimator
    {
        private readonly Border _pill;
        private readonly Image _shadow;
        private readonly Func<double> _dpiScale;
        private readonly DispatcherTimer _tick;

        private int _generation;
        private DateTime _tickUntil;
        private double _cornerLimit = Theme.CornerExpanded;
        private double _fromH, _toH;
        private DateTime _animStart = DateTime.UtcNow;
        private int _animMs;
        private int _tickGeneration;
        private double _shadowTarget = 1.0;

        public IslandAnimator(Border pill, Image shadow, Func<double> dpiScale)
        {
            _pill = pill;
            _shadow = shadow;
            _dpiScale = dpiScale;
            _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            _tick.Tick += (s, e) => OnTick();
        }

        public double CurrentHeight { get { return _pill.ActualHeight; } }

        /// <summary>
        /// 移动到目标尺寸。每次调用都会作废旧动画（generation 校验），所以可以随时打断。
        /// 圆角与阴影由 15ms 的 tick 跟着实际高度算（WPF 没有 CornerRadius 动画）。
        /// shadowOpacity：动画结束后阴影的最终不透明度（细线态要淡一点，满阴影会像一团灰雾）。
        /// widthEase：只换宽度用的缓动（启动动画用 BackEase 做"从中间弹开"的回弹）。
        /// **高度不能换**：OnTick 里按"时间 + 三次缓动"反推高度来算圆角，高度用回弹曲线会算错圆角。
        /// </summary>
        public void SetState(double width, double height, double corner, int durationMs, bool animate = true,
            double shadowOpacity = 1.0, IEasingFunction widthEase = null)
        {
            _generation++;
            int gen = _generation;
            _shadowTarget = shadowOpacity < 0 ? 0 : (shadowOpacity > 1 ? 1 : shadowOpacity);

            double fromW = _pill.ActualWidth > 0 ? _pill.ActualWidth : width;
            double fromH = _pill.ActualHeight > 0 ? _pill.ActualHeight : height;

            _pill.BeginAnimation(FrameworkElement.WidthProperty, null);
            _pill.BeginAnimation(FrameworkElement.HeightProperty, null);
            _pill.Width = fromW;
            _pill.Height = fromH;
            _cornerLimit = corner;

            if (!animate || durationMs <= 0)
            {
                _pill.Width = width;
                _pill.Height = height;
                _shadow.BeginAnimation(UIElement.OpacityProperty, null);
                _shadow.Opacity = _shadowTarget;
                SnapCornerAndShadow();
                return;
            }

            // 动画期间阴影不可见：旧的阴影位图被拉伸会让模糊半径同比缩小，看起来就是"胶囊外一圈黑框"。
            // 先把阴影淡出，动画结束再淡回来（位图换成精确尺寸）。
            // 动画一开始就把阴影完全藏掉（不留过渡：拉伸中的阴影位图会变成一圈浓黑边）
            _shadow.BeginAnimation(UIElement.OpacityProperty, null);
            _shadow.Opacity = 0;
            Debug("阴影隐藏", width, height);

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            Animate(FrameworkElement.WidthProperty, width, durationMs, widthEase ?? ease, gen);
            Animate(FrameworkElement.HeightProperty, height, durationMs + 12, ease, gen);
            _fromH = fromH;
            _toH = height;
            _animMs = durationMs + 12;
            _animStart = DateTime.UtcNow;
            _tickUntil = DateTime.UtcNow.AddMilliseconds(durationMs + 80);
            _tickGeneration = gen;
            _tick.Start();
        }

        private void Animate(DependencyProperty property, double to, int ms, IEasingFunction ease, int gen)
        {
            var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
            {
                EasingFunction = ease,
                FillBehavior = FillBehavior.Stop
            };
            animation.Completed += (s, e) =>
            {
                if (gen != _generation) return;   // 被打断，旧动画的后半段不再生效
                _pill.BeginAnimation(property, null);
                _pill.SetValue(property, to);
            };
            _pill.BeginAnimation(property, animation);
        }

        private void OnTick()
        {
            double w = _pill.ActualWidth;
            double h = _pill.ActualHeight;
            if (w > 0 && h > 0)
            {
                // 圆角按"时间插值出来的高度"算：用它的一半，保证圆角永远 ≤ 高/2。
                // 若直接拿 ActualHeight，动画帧与定时器差一帧就会出现 圆角 > 高/2 → WPF 画成方角（看起来像胶囊外多了一圈方框）。
                double t = _animMs <= 0 ? 1.0 : Math.Min(1.0, (DateTime.UtcNow - _animStart).TotalMilliseconds / _animMs);
                double eased = 1 - Math.Pow(1 - t, 3);            // 与 CubicEase.EaseOut 一致的近似
                double expectedH = _fromH + (_toH - _fromH) * eased;
                double radius = Math.Min(expectedH / 2.0, _cornerLimit);
                if (radius < 0) radius = 0;
                _pill.CornerRadius = new CornerRadius(radius);
                double pad = Theme.ShadowPad;
                _shadow.Width = w + pad * 2;
                _shadow.Height = h + pad * 2;
            }

            if (DateTime.UtcNow >= _tickUntil)
            {
                _tick.Stop();
                SnapCornerAndShadow();
                // 动画结束后把阴影淡回来（用户能看到的是"影子跟着胶囊落位后浮现"，而不是一圈黑框）
                if (_generation == _tickGeneration)
                {
                    _shadow.Opacity = 0;
                    Fade(_shadow, _shadowTarget, 160, 0);
                    Debug("阴影复位", _pill.ActualWidth, _pill.ActualHeight);
                }
            }
        }

        /// <summary>
        /// 把圆角/阴影对齐到当前目标尺寸（动画结束时调用一次，换成精确尺寸的阴影位图）。
        /// 用 Width/Height（动画属性，即时值）而不是 ActualWidth/ActualHeight：布局要晚一帧，
        /// 非动画切换（设置变更/启动）时 ActualWidth 还是旧尺寸，阴影会生成成上一态的大小。
        /// </summary>
        private void SnapCornerAndShadow()
        {
            double w = _pill.Width > 0 ? _pill.Width : _pill.ActualWidth;
            double h = _pill.Height > 0 ? _pill.Height : _pill.ActualHeight;
            if (w <= 0 || h <= 0) return;

            var radius = new CornerRadius(Math.Min(h / 2.0, _cornerLimit));
            _pill.CornerRadius = radius;

            double pad = Theme.ShadowPad;
            try { _shadow.Source = ShadowFactory.Create(w, h, radius.TopLeft, pad, _dpiScale()); }
            catch (Exception ex) { Log.Error("Shadow", ex); }
            _shadow.Width = w + pad * 2;
            _shadow.Height = h + pad * 2;

            // 分层窗口在尺寸变化后偶尔会留旧像素（看起来像残影/边框），这里强制整窗重绘一次
            try
            {
                var window = Window.GetWindow(_pill);
                if (window != null && window.Content is UIElement root) root.InvalidateVisual();
            }
            catch { }
        }

        /// <summary>预热某个尺寸的阴影位图（切换前调用，避免动画开始那一帧生成位图掉帧）。</summary>
        private static void Debug(string what, double w, double h)
        {
            if (Environment.GetEnvironmentVariable("ISLAND_DEBUG_LAYOUT") != "1") return;
            Log.Write(what + " " + w.ToString("F1") + "x" + h.ToString("F1"));
        }

        public void Prewarm(double width, double height, double corner)
        {
            try { ShadowFactory.Create(width, height, corner, Theme.ShadowPad, _dpiScale()); }
            catch (Exception ex) { Log.Error("Prewarm", ex); }
        }

        // 同一个元素/变换上连续起动画时，旧动画的 Completed 可能晚于新动画触发，
        // 把新动画的结果覆盖掉（展开瞬间叠着收起动画的坑）。用代际号让旧回调失效。
        private static readonly DependencyProperty FadeGenerationProperty = DependencyProperty.RegisterAttached(
            "IslandFadeGeneration", typeof(int), typeof(UIElement), new PropertyMetadata(0));

        private static readonly DependencyProperty ScaleGenerationProperty = DependencyProperty.RegisterAttached(
            "IslandScaleGeneration", typeof(int), typeof(ScaleTransform), new PropertyMetadata(0));

        private static int BumpGeneration(DependencyObject target, DependencyProperty property)
        {
            int gen = (int)target.GetValue(property) + 1;
            target.SetValue(property, gen);
            return gen;
        }

        private static bool IsCurrentGeneration(DependencyObject target, DependencyProperty property, int gen)
        {
            return (int)target.GetValue(property) == gen;
        }

        public static void Fade(UIElement element, double to, int ms, int delayMs)
        {
            int gen = BumpGeneration(element, FadeGenerationProperty);
            var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            animation.Completed += (s, e) =>
            {
                if (IsCurrentGeneration(element, FadeGenerationProperty, gen)) element.Opacity = to;
            };
            element.BeginAnimation(UIElement.OpacityProperty, animation);
        }

        public static void ScaleY(ScaleTransform transform, double to, int ms, int delayMs)
        {
            int gen = BumpGeneration(transform, ScaleGenerationProperty);
            var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            animation.Completed += (s, e) =>
            {
                if (IsCurrentGeneration(transform, ScaleGenerationProperty, gen)) transform.ScaleY = to;
            };
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }

        /// <summary>带一点回弹的缩放（对勾弹出用）。会先把基准值设成 from，结束再落到 to。</summary>
        public static void PopScale(ScaleTransform transform, double from, double to, int ms, int delayMs = 0)
        {
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            transform.ScaleX = from;
            transform.ScaleY = from;
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 };
            AnimateScale(ScaleTransform.ScaleXProperty, transform, to, ms, delayMs, ease);
            AnimateScale(ScaleTransform.ScaleYProperty, transform, to, ms, delayMs, ease);
        }

        private static void AnimateScale(DependencyProperty property, ScaleTransform transform, double to, int ms, int delayMs, IEasingFunction ease)
        {
            var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = ease,
                FillBehavior = FillBehavior.Stop
            };
            var prop = property;
            animation.Completed += (s, e) => transform.SetValue(prop, to);
            transform.BeginAnimation(property, animation);
        }

        public static void SlideY(TranslateTransform transform, double to, int ms, int delayMs)
        {
            var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            animation.Completed += (s, e) => transform.Y = to;
            transform.BeginAnimation(TranslateTransform.YProperty, animation);
        }
    }
}
