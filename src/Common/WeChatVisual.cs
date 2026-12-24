using System.Windows.Media;

namespace Island
{
    /// <summary>微信相关配色与图标（固定色，不跟用户主题走：微信绿是品牌色）。</summary>
    internal static class WeChatVisual
    {
        /// <summary>微信品牌绿。</summary>
        public static readonly Color Green = Color.FromRgb(0x07, 0xC1, 0x60);

        public static readonly Brush GreenBrush = Freeze(new SolidColorBrush(Green));

        /// <summary>tab 图标（16×16 描边坐标系里的对话气泡，和 PanelHost 其它图标一致）。</summary>
        public const string TabIcon = "M2,3.6 H14 V10.6 H7.4 L4.6,13.2 V10.6 H2 Z";

        /// <summary>收起提示条左侧的小气泡（实心，14×14 DIP 内绘制）。</summary>
        public static readonly Geometry Bubble = Freeze(Geometry.Parse(
            "M3,1.6 H11 A2,2 0 0 1 13,3.6 V8.4 A2,2 0 0 1 11,10.4 H6.6 L3.8,12.8 V10.4 H3 A2,2 0 0 1 1,8.4 V3.6 A2,2 0 0 1 3,1.6 Z"));

        private static Brush Freeze(Brush brush)
        {
            try { brush.Freeze(); } catch { }
            return brush;
        }

        private static Geometry Freeze(Geometry geometry)
        {
            try { geometry.Freeze(); } catch { }
            return geometry;
        }
    }
}
