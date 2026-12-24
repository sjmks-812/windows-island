using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Island
{
    /// <summary>
    /// 视觉参数：尺寸/字号等可调项从 <see cref="Config"/> 读（设置窗口会改它），
    /// 颜色这类不需要调的才写死。改样式先看这里。
    /// </summary>
    internal static class Theme
    {
        public static IslandConfig Config { get; set; } = IslandConfig.Default();

        // ---------- 窗口 ----------
        public const double ShadowPad = 24;
        /// <summary>窗口宽度 = 展开宽度 + 两侧阴影留白。窗口尺寸固定，不随动画/页面变。</summary>
        public static double WindowWidth { get { return Config.ExpandedWidth + ShadowPad * 2; } }
        /// <summary>窗口高度要能装下最多的行（用户可能把行数上限调大）。</summary>
        public static double WindowHeight
        {
            get
            {
                // 行数上限调小时窗口会变矮，但"系统性能"页是固定高度的多卡布局，
                // 所以窗口高度至少要装得下它（默认 5 行时两者相等，不会多占）。
                double content = Math.Max(Config.MaxRows * RowHeight, PerfPage.ContentHeight);
                double inner = TabTopPad + TabRowHeight + TabGap + content + BottomPad;
                return Math.Ceiling(inner + ShadowPad * 2 + 8);
            }
        }

        // ---------- 胶囊 / 面板 ----------
        public static double CollapsedWidth { get { return Config.CollapsedWidth; } }
        public static double CollapsedHeight { get { return Config.CollapsedHeight; } }
        public static double ExpandedWidth { get { return Config.ExpandedWidth; } }
        public static double CornerCollapsed { get { return CollapsedHeight / 2.0; } }
        public static double CornerExpanded { get { return Config.CornerExpanded; } }
        public static double TopGap { get { return Config.TopGap; } }

        // ---------- 收起形态：无任务时的"性能胶囊" ----------
        public static bool IdleMinimal { get { return Config.IdleMinimal; } }

        /// <summary>吉祥物（两只眼睛）是否显示。</summary>
        public static bool Mascot { get { return Config.Mascot; } }

        public const double PanelPaddingX = 16;
        public const double TextIndent = 26;
        public const double TabTopPad = 10;
        public const double TabRowHeight = 26;
        public const double TabGap = 11;
        public const double BottomPad = 14;
        /// <summary>单行任务的大致高度（用于算窗口高度上限，宁可多一点）。</summary>
        public const double RowHeight = 74;

        public static int MaxRows { get { return Config.MaxRows; } }

        /// <summary>面板不透明度（0.5–1.0）：只贴在 `_pill.Opacity` 上，不动 Window.Opacity。</summary>
        public static double PanelOpacity { get { return Config.PanelOpacity; } }
        /// <summary>底部流光开关：关掉后 `_activityBar` 直接置 0 并跳过相位计算。</summary>
        public static bool ActivityGlow { get { return Config.ActivityGlow; } }
        /// <summary>tab 图标尺寸（12–20）。tab 槽宽 = 图标 + 两侧内边距，不再写死 32。</summary>
        public static double TabIconSize { get { return Config.TabIconSize; } }
        /// <summary>默认页 id（last_page 缺失/非法时的兜底）。</summary>
        public static string DefaultPage { get { return Config.DefaultPage; } }

        /// <summary>
        /// 调试倍率：`ISLAND_ANIM_SCALE=8` 把所有动画放慢 8 倍（拍逐帧截图用；正式运行不要设）。
        /// 和设置里的"动画速度"等效，但不改用户的 settings.json。
        /// </summary>
        private static readonly double DebugAnimScale = ReadDebugAnimScale();

        private static double ReadDebugAnimScale()
        {
            try
            {
                double v;
                if (double.TryParse(Environment.GetEnvironmentVariable("ISLAND_ANIM_SCALE"),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)
                    && v > 0.1 && v < 60.0)
                    return v;
            }
            catch { }
            return 1.0;
        }

        /// <summary>动画时长按用户设置（以及调试倍率）缩放。</summary>
        public static int Anim(int ms)
        {
            int v = (int)Math.Round(ms * Config.AnimationScale * DebugAnimScale);
            return v < 40 ? 40 : v;
        }

        /// <summary>静态构造：按当前 Config 初始化一次调色板（IslandWindow 加载设置后还会再调 RebuildPalette）。</summary>
        static Theme() { try { RebuildPalette(); } catch { } }

        // ---------- 颜色（可配置项来自 IslandConfig，改完调 RebuildPalette()） ----------
        public static Color BgTop { get; private set; } = Color.FromArgb(0xFF, 0x07, 0x07, 0x0A);
        public static Color BgBottom { get; private set; } = Color.FromArgb(0xFF, 0x00, 0x00, 0x00);
        public static Color StrokeSoft { get; private set; } = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
        public static Color TextPrimary { get; private set; } = Color.FromArgb(0xFF, 0xF6, 0xF6, 0xF9);
        public static Color TextMeta { get; private set; } = Color.FromArgb(0xFF, 0xA6, 0xA6, 0xB0);
        /// <summary>三级文字（由主文字派生，跟随主题明暗）。</summary>
        public static Color TextFaint { get; private set; } = Color.FromArgb(0xFF, 0x8C, 0x8C, 0x97);
        /// <summary>正文文字（由主文字派生）。</summary>
        public static Color TextBody { get; private set; } = Color.FromArgb(0xFF, 0xE4, 0xE4, 0xEA);
        public static readonly Color AccentGreen = Color.FromArgb(0xFF, 0x3D, 0xDC, 0x84);
        public static readonly Color AccentAmber = Color.FromArgb(0xFF, 0xFF, 0xAE, 0x2E);
        /// <summary>提问/待确认：蓝色。</summary>
        public static readonly Color AccentBlue = Color.FromArgb(0xFF, 0x3E, 0x9B, 0xFF);
        public static readonly Color AccentGrey = Color.FromArgb(0xFF, 0x82, 0x82, 0x8C);
        public static readonly Color AccentRed = Color.FromArgb(0xFF, 0xFF, 0x5C, 0x5C);

        // ---------- 字体 ----------
        public static readonly FontFamily UiFont = new FontFamily("MiSans, Segoe UI Variable Text, Microsoft YaHei UI");
        public static double FontTitle { get { return Math.Round(13 * Config.FontScale, 1); } }
        public static double FontMain { get { return Math.Round(12.5 * Config.FontScale, 1); } }
        public static double FontSmall { get { return Math.Round(11.5 * Config.FontScale, 1); } }
        public static double FontTiny { get { return Math.Round(10.5 * Config.FontScale, 1); } }
        /// <summary>收起胶囊的任务名：比正文大一档（参考 Daozai TITLE 14.5 / BODY 11.5，中文小字容易糊，宁可大一点）。</summary>
        public static double FontPill { get { return Math.Round(14.0 * Config.FontScale, 1); } }
        /// <summary>收起胶囊右侧"· 第 N 步 ×N"。</summary>
        public static double FontPillMeta { get { return Math.Round(11.5 * Config.FontScale, 1); } }

        public static SolidColorBrush Brush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        // 文字/描边/填充这几支画笔会随"颜色"设置重建，所以不是 readonly；
        // 其余（强调色、光晕、边框色）不跟用户改，保持 readonly。
        public static SolidColorBrush TextPrimaryBrush { get; private set; } = Brush(Color.FromArgb(0xFF, 0xF6, 0xF6, 0xF9));
        public static SolidColorBrush TextMetaBrush { get; private set; } = Brush(Color.FromArgb(0xFF, 0xA6, 0xA6, 0xB0));
        public static SolidColorBrush TextFaintBrush { get; private set; } = Brush(Color.FromArgb(0xFF, 0x8C, 0x8C, 0x97));
        public static SolidColorBrush TextBodyBrush { get; private set; } = Brush(Color.FromArgb(0xFF, 0xE4, 0xE4, 0xEA));
        public static SolidColorBrush StrokeBrush { get; private set; } = Brush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        public static SolidColorBrush DividerBrush { get; private set; } = Brush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        public static SolidColorBrush ChipBrush { get; private set; } = Brush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
        public static SolidColorBrush DotHaloBrush { get; private set; } = Brush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));

        public static readonly SolidColorBrush GreenBrush = Brush(AccentGreen);
        public static readonly SolidColorBrush AmberBrush = Brush(AccentAmber);
        public static readonly SolidColorBrush BlueBrush = Brush(AccentBlue);
        public static readonly SolidColorBrush GreyBrush = Brush(AccentGrey);
        public static readonly SolidColorBrush RedBrush = Brush(AccentRed);

        public static readonly SolidColorBrush HaloGreen = Brush(Color.FromArgb(0x30, 0x3D, 0xDC, 0x84));
        public static readonly SolidColorBrush HaloAmber = Brush(Color.FromArgb(0x30, 0xFF, 0xAE, 0x2E));
        public static readonly SolidColorBrush HaloBlue = Brush(Color.FromArgb(0x30, 0x3E, 0x9B, 0xFF));
        public static readonly SolidColorBrush HaloGrey = Brush(Color.FromArgb(0x28, 0x82, 0x82, 0x8C));
        public static readonly SolidColorBrush HaloRed = Brush(Color.FromArgb(0x30, 0xFF, 0x5C, 0x5C));
        public static readonly SolidColorBrush BorderAmber = Brush(Color.FromArgb(0x55, 0xFF, 0xAE, 0x2E));
        public static readonly SolidColorBrush BorderBlue = Brush(Color.FromArgb(0x55, 0x3E, 0x9B, 0xFF));
        public static readonly SolidColorBrush BorderRed = Brush(Color.FromArgb(0x44, 0xFF, 0x5C, 0x5C));
        /// <summary>
        /// 微信消息提示期间的胶囊外框（和审批琥珀/提问蓝同一档的 1px 亮边，用微信绿）。
        /// alpha 取 0x66（比琥珀 0x55 略高）：#07C160 的亮度比 #FFAE2E 低约 16%，
        /// 同 alpha 下绿边看起来更暗，提一档才和审批边的视觉重量对齐。
        /// </summary>
        public static readonly SolidColorBrush BorderWeChat = Brush(Color.FromArgb(0x66, 0x07, 0xC1, 0x60));

        /// <summary>胶囊底色：极轻的竖向渐变，避免大面积纯色显得"塑料"。</summary>
        public static LinearGradientBrush FillBrush { get; private set; } = CreateFill(Color.FromArgb(0xFF, 0x07, 0x07, 0x0A), Color.FromArgb(0xFF, 0x00, 0x00, 0x00));

        /// <summary>底部 1px 微光，做出一点实体感（贴顶时只有底边看得见）。</summary>
        public static readonly LinearGradientBrush SheenBrush = CreateSheen();

        /// <summary>
        /// 从 IslandConfig 重新解析颜色并重建画笔。设置窗口改色、启动加载设置后都必须调一次，
        /// 然后由 IslandWindow.ApplySettings() 把新画笔重新贴到胶囊/文字上（已有控件不会自动跟着变）。
        /// </summary>
        public static void RebuildPalette()
        {
            var c = Config ?? IslandConfig.Default();
            BgTop = IslandConfig.ParseHex(c.BgTop, Color.FromArgb(0xFF, 0x07, 0x07, 0x0A));
            BgBottom = IslandConfig.ParseHex(c.BgBottom, Color.FromArgb(0xFF, 0x00, 0x00, 0x00));
            StrokeSoft = IslandConfig.ParseHex(c.Stroke, Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            TextPrimary = IslandConfig.ParseHex(c.TextPrimary, Color.FromArgb(0xFF, 0xF6, 0xF6, 0xF9));
            TextMeta = IslandConfig.ParseHex(c.TextMeta, Color.FromArgb(0xFF, 0xA6, 0xA6, 0xB0));

            // 三级文字由主文字派生（跟着明暗走，浅色主题不会瞎）
            TextBody = Blend(TextPrimary, Color.FromArgb(0xFF, 0x00, 0x00, 0x00), 0.07);
            TextFaint = Blend(TextPrimary, Color.FromArgb(0xFF, 0x00, 0x00, 0x00), 0.30);

            TextPrimaryBrush = Brush(TextPrimary);
            TextMetaBrush = Brush(TextMeta);
            TextFaintBrush = Brush(TextFaint);
            TextBodyBrush = Brush(TextBody);
            StrokeBrush = Brush(StrokeSoft);
            DividerBrush = Brush(WithAlpha(TextPrimary, 0x1C));
            ChipBrush = Brush(WithAlpha(TextPrimary, 0x16));
            DotHaloBrush = Brush(WithAlpha(TextPrimary, 0x2E));
            // "手动调背景颜色"：关掉渐变时三处背景（胶囊/细线/展开面板）统一用 BgColor
            if (!c.BgGradient)
            {
                var flat = IslandConfig.ParseHex(c.BgColor, BgTop);
                BgTop = flat;
                BgBottom = flat;
            }
            FillBrush = CreateFill(BgTop, BgBottom);
        }

        private static Color WithAlpha(Color c, byte a) { return Color.FromArgb(a, c.R, c.G, c.B); }

        private static Color Blend(Color a, Color b, double t)
        {
            if (t < 0) t = 0; else if (t > 1) t = 1;
            return Color.FromArgb(a.A,
                (byte)Math.Round(a.R + (b.R - a.R) * t),
                (byte)Math.Round(a.G + (b.G - a.G) * t),
                (byte)Math.Round(a.B + (b.B - a.B) * t));
        }

        private static LinearGradientBrush CreateFill(Color top, Color bottom)
        {
            var b = new LinearGradientBrush(top, bottom, new Point(0.5, 0), new Point(0.5, 1));
            b.Freeze();
            return b;
        }

        private static LinearGradientBrush CreateSheen()
        {
            var b = new LinearGradientBrush(
                Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF),
                new Point(0, 0), new Point(0, 1));
            b.Freeze();
            return b;
        }

        /// <summary>数字等宽，避免步数从 9→10 时整行抖动。</summary>
        public static void Tabular(TextBlock tb)
        {
            try { Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular); }
            catch { }
        }
    }
}
