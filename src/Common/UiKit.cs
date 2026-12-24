using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Island
{
    /// <summary>搭 UI 用的最小工具集：文本工厂 + 差值赋值（值没变就不碰依赖属性，避免每秒轮询触发渲染）。</summary>
    internal static class UiKit
    {
        public static TextBlock Text(string text, double size, Brush brush, FontWeight? weight = null)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = Theme.UiFont,
                FontSize = size,
                Foreground = brush,
                FontWeight = weight ?? FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };
            Theme.Tabular(tb);
            return tb;
        }

        public static void SetText(TextBlock tb, string s)
        {
            if (!string.Equals(tb.Text, s, StringComparison.Ordinal)) tb.Text = s;
        }

        public static void SetRun(Run run, string s)
        {
            if (!string.Equals(run.Text, s, StringComparison.Ordinal)) run.Text = s;
        }

        public static void SetFill(System.Windows.Shapes.Shape shape, Brush b)
        {
            if (!ReferenceEquals(shape.Fill, b)) shape.Fill = b;
        }

        public static void SetForeground(TextBlock tb, Brush b)
        {
            if (!ReferenceEquals(tb.Foreground, b)) tb.Foreground = b;
        }

        public static void SetBorder(Border border, Brush b)
        {
            if (!ReferenceEquals(border.BorderBrush, b)) border.BorderBrush = b;
        }

        public static void SetVisible(UIElement element, bool visible)
        {
            var v = visible ? Visibility.Visible : Visibility.Collapsed;
            if (element.Visibility != v) element.Visibility = v;
        }
    }
}
