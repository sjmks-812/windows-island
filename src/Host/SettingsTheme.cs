using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Island
{
    /// <summary>
    /// 设置窗口的深色主题：**所有画刷** + WPF 默认控件的暗色皮肤（隐式 Style / ControlTemplate）都集中在这里。
    ///
    /// 三条约定：
    /// 1. 只在 <see cref="SettingsWindow"/> 的 Resources 里挂（不写 Application.Resources），
    ///    所以不会影响岛本体、AppPickerWindow 或系统其它窗口。
    /// 2. **不要走 `Theme.RebuildPalette()`**：那套是给岛本体上色、会联动胶囊/面板/描边；
    ///    设置窗口自己一套画刷，改「颜色」页时设置窗口保持稳定。
    /// 3. 控件样式只用 `TargetType + Setter`（必要时 `ControlTemplate`），不要在调用点就地设色。
    ///
    /// ⚠️ Slider / ScrollBar 的 `Track` 不能写在模板里：`Track` 没实现 `IAddChild`，
    /// `FrameworkElementFactory.AppendChild` 会直接抛 "must implement IAddChild"，
    /// 而它的 `DecreaseRepeatButton`/`Thumb`/`IncreaseRepeatButton` 是**普通 CLR 属性**（不是依赖属性），
    /// 模板里也设不了。所以模板里只放一个"空 Track"，三件套由
    /// <see cref="TrackPartsProperty"/> 在 Loaded 时用代码装上去（保证布局与拖动正常）。
    /// </summary>
    internal static class SettingsTheme
    {
        // ================= 画刷（颜色值集中在这里，别再散落到 SettingsWindow） =================

        /// <summary>窗口底色 #15151A。</summary>
        public static readonly SolidColorBrush WindowBg = Brush(0x15, 0x15, 0x1A);
        /// <summary>左侧导航底色 #1B1B22。</summary>
        public static readonly SolidColorBrush NavBg = Brush(0x1B, 0x1B, 0x22);
        /// <summary>导航选中项底色 #23283A。</summary>
        public static readonly SolidColorBrush NavSelected = Brush(0x23, 0x28, 0x3A);
        /// <summary>正文文字 #F2F2F6（在 #15151A 上对比度 ≈16:1）。</summary>
        public static readonly SolidColorBrush BodyText = Brush(0xF2, 0xF2, 0xF6);
        /// <summary>分组标题 / 说明文字 #9A9AA5（对比度 ≈6.5:1，仍高于 4.5:1 门槛）。</summary>
        public static readonly SolidColorBrush DimText = Brush(0x9A, 0x9A, 0xA5);
        /// <summary>强调色 / 读数 #5B8CFF（对比度 ≈5.7:1）。</summary>
        public static readonly SolidColorBrush Accent = Brush(0x5B, 0x8C, 0xFF);
        /// <summary>强调色的亮一档（悬停边框用）。</summary>
        public static readonly SolidColorBrush AccentHover = Brush(0x7A, 0xA2, 0xFF);
        /// <summary>强调色按钮上的文字（亮蓝底 + 深字，对比度 ≈6:1）。</summary>
        public static readonly SolidColorBrush OnAccent = Brush(0x0F, 0x11, 0x16);
        /// <summary>次要按钮底色 #26262E。</summary>
        public static readonly SolidColorBrush ButtonBg = Brush(0x26, 0x26, 0x2E);
        /// <summary>输入类控件的底色。</summary>
        public static readonly SolidColorBrush FieldBg = Brush(0x1C, 0x1C, 0x23);
        /// <summary>输入类控件的边框。</summary>
        public static readonly SolidColorBrush FieldBorder = Brush(0x33, 0x33, 0x3D);
        /// <summary>描边 / 分割线 #2C2C35。</summary>
        public static readonly SolidColorBrush Stroke = Brush(0x2C, 0x2C, 0x35);
        /// <summary>滑块未选段（轨道）。</summary>
        public static readonly SolidColorBrush TrackBg = Brush(0x2C, 0x2C, 0x35);
        /// <summary>滑块拇指（亮色，暗底上要一眼看见）。</summary>
        public static readonly SolidColorBrush ThumbBg = Brush(0xF2, 0xF2, 0xF6);
        /// <summary>勾选框未选中时的框内底。</summary>
        public static readonly SolidColorBrush CheckBg = Brush(0x1F, 0x1F, 0x27);
        /// <summary>勾选框未选中时的框边框（暗底上清晰可辨）。</summary>
        public static readonly SolidColorBrush CheckBorder = Brush(0x4A, 0x4A, 0x57);
        /// <summary>滚动条滑块。</summary>
        public static readonly SolidColorBrush ScrollThumb = Brush(0x3C, 0x3C, 0x48);
        /// <summary>悬停时的滚动条滑块。</summary>
        public static readonly SolidColorBrush ScrollThumbHover = Brush(0x62, 0x62, 0x74);
        /// <summary>通用悬停蒙版（叠在任何按钮底色之上，所以导航项/次要按钮/强调按钮共用一套模板）。</summary>
        public static readonly SolidColorBrush HoverVeil = Brush(0x16, 0xFF, 0xFF, 0xFF);
        /// <summary>按下时的蒙版。</summary>
        public static readonly SolidColorBrush PressVeil = Brush(0x30, 0xFF, 0xFF, 0xFF);

        private static SolidColorBrush Brush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static SolidColorBrush Brush(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        // ================= 文字 =================

        /// <summary>正文文字（行标题 / 勾选框文字 / 列表项）。</summary>
        public static TextBlock Title(string text, double size = 12)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = size,
                Foreground = BodyText,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        /// <summary>说明文字（行内提示 / 关于页的信息行）。</summary>
        public static TextBlock Hint(string text, double size = 10.5)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = size,
                Foreground = DimText,
                TextWrapping = TextWrapping.Wrap
            };
        }

        // ================= 隐式样式：挂到 SettingsWindow.Resources =================

        /// <summary>构建设置窗口用的资源字典（隐式样式 + 控件模板）。</summary>
        public static ResourceDictionary CreateResources()
        {
            var dict = new ResourceDictionary();
            dict[typeof(Slider)] = SliderStyle();
            dict[typeof(ScrollBar)] = ScrollBarStyle();
            dict[typeof(CheckBox)] = CheckBoxStyle();
            dict[typeof(ListBox)] = ListBoxStyle();
            dict[typeof(ListBoxItem)] = ListBoxItemStyle();
            dict[typeof(TextBox)] = TextBoxStyle();
            dict[typeof(Button)] = ButtonStyle();
            return dict;
        }

        private static void Bind(FrameworkElementFactory factory, DependencyProperty target, DependencyProperty source)
        {
            factory.SetValue(target, new TemplateBindingExtension(source));
        }

        /// <summary>
        /// 按钮：`Border(Background={TemplateBinding Background})` + 悬停/按下蒙版。
        /// 蒙版是独立一层，所以导航项（透明底）、次要按钮、强调按钮共用同一套，不用各自写配色。
        /// </summary>
        private static Style ButtonStyle()
        {
            var template = new ControlTemplate(typeof(Button));

            var root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);

            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            Bind(bd, Border.BackgroundProperty, Control.BackgroundProperty);
            Bind(bd, Border.BorderBrushProperty, Control.BorderBrushProperty);
            Bind(bd, Border.BorderThicknessProperty, Control.BorderThicknessProperty);
            root.AppendChild(bd);

            var veil = new FrameworkElementFactory(typeof(Border));
            veil.Name = "Veil";
            veil.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            veil.SetValue(Border.BackgroundProperty, HoverVeil);
            veil.SetValue(UIElement.OpacityProperty, 0.0);
            root.AppendChild(veil);

            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            Bind(content, ContentPresenter.ContentProperty, ContentControl.ContentProperty);
            Bind(content, ContentPresenter.ContentTemplateProperty, ContentControl.ContentTemplateProperty);
            Bind(content, FrameworkElement.MarginProperty, Control.PaddingProperty);
            Bind(content, FrameworkElement.HorizontalAlignmentProperty, Control.HorizontalContentAlignmentProperty);
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            root.AppendChild(content);

            template.VisualTree = root;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0, "Veil"));
            template.Triggers.Add(hover);

            var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0, "Veil"));
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, PressVeil, "Veil"));
            template.Triggers.Add(pressed);

            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
            template.Triggers.Add(disabled);

            var style = new Style(typeof(Button));
            style.Setters.Add(new Setter(Control.ForegroundProperty, BodyText));
            style.Setters.Add(new Setter(Control.FontFamilyProperty, Theme.UiFont));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 12.5));
            style.Setters.Add(new Setter(Control.BackgroundProperty, ButtonBg));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
            style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            return style;
        }

        /// <summary>勾选框：自绘 16×16 圆角框 + 白色勾；未选中是暗底浅描边，选中是强调色块。</summary>
        private static Style CheckBoxStyle()
        {
            var template = new ControlTemplate(typeof(CheckBox));

            var dock = new FrameworkElementFactory(typeof(DockPanel));
            dock.SetValue(DockPanel.LastChildFillProperty, true);
            dock.SetValue(Panel.BackgroundProperty, Brushes.Transparent);

            var box = new FrameworkElementFactory(typeof(Border));
            box.Name = "Box";
            box.SetValue(FrameworkElement.WidthProperty, 16.0);
            box.SetValue(FrameworkElement.HeightProperty, 16.0);
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            box.SetValue(Border.BorderThicknessProperty, new Thickness(1.3));
            box.SetValue(Border.BorderBrushProperty, CheckBorder);
            box.SetValue(Border.BackgroundProperty, CheckBg);
            box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            box.SetValue(DockPanel.DockProperty, Dock.Left);

            var check = new FrameworkElementFactory(typeof(Path));
            check.Name = "Check";
            check.SetValue(Path.DataProperty, Geometry.Parse("M3.6,8.6 L6.6,11.6 L12.4,4.9"));
            check.SetValue(Shape.StrokeProperty, Brushes.White);
            check.SetValue(Shape.StrokeThicknessProperty, 1.9);
            check.SetValue(Shape.StrokeStartLineCapProperty, PenLineCap.Round);
            check.SetValue(Shape.StrokeEndLineCapProperty, PenLineCap.Round);
            check.SetValue(Shape.StrokeLineJoinProperty, PenLineJoin.Round);
            check.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            box.AppendChild(check);

            dock.AppendChild(box);

            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            Bind(content, ContentPresenter.ContentProperty, ContentControl.ContentProperty);
            Bind(content, ContentPresenter.ContentTemplateProperty, ContentControl.ContentTemplateProperty);
            content.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 0, 0));
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            dock.AppendChild(content);

            template.VisualTree = dock;

            var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(Border.BackgroundProperty, Accent, "Box"));
            on.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "Box"));
            on.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "Check"));
            template.Triggers.Add(on);

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, AccentHover, "Box"));
            template.Triggers.Add(hover);

            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
            template.Triggers.Add(disabled);

            var style = new Style(typeof(CheckBox));
            style.Setters.Add(new Setter(Control.ForegroundProperty, BodyText));
            style.Setters.Add(new Setter(Control.FontFamilyProperty, Theme.UiFont));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            return style;
        }

        /// <summary>滑块：暗色轨道 + 强调色已选段 + 亮色圆头。Track 为空壳，三件套由 <see cref="TrackPartsProperty"/> 装上。</summary>
        private static Style SliderStyle()
        {
            var template = new ControlTemplate(typeof(Slider));

            var root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            root.SetValue(FrameworkElement.HeightProperty, 18.0);
            root.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var baseBar = new FrameworkElementFactory(typeof(Border));
            baseBar.SetValue(FrameworkElement.HeightProperty, 4.0);
            baseBar.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
            baseBar.SetValue(Border.BackgroundProperty, TrackBg);
            baseBar.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            root.AppendChild(baseBar);

            var track = new FrameworkElementFactory(typeof(Track));
            track.Name = "PART_Track";
            Bind(track, Track.OrientationProperty, Slider.OrientationProperty);
            track.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            track.SetValue(FrameworkElement.HeightProperty, 18.0);
            root.AppendChild(track);

            template.VisualTree = root;

            var style = new Style(typeof(Slider));
            style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 18.0));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            style.Setters.Add(new Setter(TrackPartsProperty, true));
            return style;
        }

        /// <summary>滚动条：6px 暗灰圆角滑块，无上下箭头（内容区滚动用，越安静越好）。</summary>
        private static Style ScrollBarStyle()
        {
            var template = new ControlTemplate(typeof(ScrollBar));

            var root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);

            var track = new FrameworkElementFactory(typeof(Track));
            track.Name = "PART_Track";
            track.SetValue(Track.IsDirectionReversedProperty, true);
            Bind(track, Track.OrientationProperty, ScrollBar.OrientationProperty);
            root.AppendChild(track);

            template.VisualTree = root;

            var style = new Style(typeof(ScrollBar));
            style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 9.0));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            style.Setters.Add(new Setter(TrackPartsProperty, true));
            return style;
        }

        // ---------- Track 三件套：只能在代码里装（见类注释） ----------

        /// <summary>标记"这个 Slider/ScrollBar 用设置窗口的暗色 Track"。写在样式里，触发时挂 Loaded 装三件套。</summary>
        public static readonly DependencyProperty TrackPartsProperty = DependencyProperty.RegisterAttached(
            "TrackParts", typeof(bool), typeof(SettingsTheme), new PropertyMetadata(false, OnTrackPartsChanged));

        public static void SetTrackParts(DependencyObject element, bool value)
        {
            if (element != null) element.SetValue(TrackPartsProperty, value);
        }

        public static bool GetTrackParts(DependencyObject element)
        {
            return element != null && (bool)element.GetValue(TrackPartsProperty);
        }

        private static void OnTrackPartsChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
        {
            var control = element as Control;
            if (control == null || !(e.NewValue is bool) || !(bool)e.NewValue) return;
            if (control.IsLoaded) { EnsureTrackParts(control); return; }
            // Loaded 时模板已经套好（Track 已能 FindName 出来），再装三件套
            control.Loaded += (s, args) => EnsureTrackParts(control);
            // 隐藏页（Visibility.Collapsed）里的控件 Loaded 时机不可靠，真变成可见时再兜一次
            control.IsVisibleChanged += (s, args) => { if (control.IsVisible) EnsureTrackParts(control); };
        }

        /// <summary>给模板里的空 Track 装 Thumb / 左右 RepeatButton（幂等，装好后再调用是空操作）。</summary>
        public static void EnsureTrackParts(Control control)
        {
            try
            {
                if (control == null || control.Template == null) return;
                var track = control.Template.FindName("PART_Track", control) as Track;
                if (track == null) return;

                bool scroll = control is ScrollBar;
                if (track.DecreaseRepeatButton == null)
                    track.DecreaseRepeatButton = MakeTrackButton(scroll ? ScrollBar.PageUpCommand : Slider.DecreaseLarge, scroll ? Brushes.Transparent : Accent);
                if (track.IncreaseRepeatButton == null)
                    track.IncreaseRepeatButton = MakeTrackButton(scroll ? ScrollBar.PageDownCommand : Slider.IncreaseLarge, Brushes.Transparent);
                if (track.Thumb == null)
                    track.Thumb = scroll ? MakeScrollThumb() : MakeSliderThumb();
            }
            catch (Exception ex) { Log.Error("SettingsTheme.EnsureTrackParts", ex); }
        }

        /// <summary>自检用：这个 Slider/ScrollBar 的 Track 三件套是否已装好。</summary>
        public static bool HasTrackParts(Control control)
        {
            try
            {
                if (control == null || control.Template == null) return false;
                var track = control.Template.FindName("PART_Track", control) as Track;
                return track != null && track.Thumb != null
                    && track.DecreaseRepeatButton != null && track.IncreaseRepeatButton != null;
            }
            catch { return false; }
        }

        /// <summary>Track 里的左右"已选/未选"段：一条 4px 圆角细条。</summary>
        private static RepeatButton MakeTrackButton(RoutedCommand command, Brush fill)
        {
            var template = new ControlTemplate(typeof(RepeatButton));
            var bar = new FrameworkElementFactory(typeof(Border));
            bar.SetValue(FrameworkElement.HeightProperty, 4.0);
            bar.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
            bar.SetValue(Border.BackgroundProperty, fill ?? Brushes.Transparent);
            bar.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            template.VisualTree = bar;

            return new RepeatButton
            {
                Command = command,
                Focusable = false,
                Template = template
            };
        }

        /// <summary>滑块圆头：14 DIP 亮色圆，暗底上高对比。</summary>
        private static Thumb MakeSliderThumb()
        {
            var template = new ControlTemplate(typeof(Thumb));
            var dot = new FrameworkElementFactory(typeof(Border));
            dot.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            dot.SetValue(Border.BackgroundProperty, ThumbBg);
            template.VisualTree = dot;

            return new Thumb
            {
                Width = 14,
                Height = 14,
                Cursor = Cursors.Hand,
                Template = template
            };
        }

        /// <summary>滚动条滑块：6px 圆角条，悬停加亮（用 Style 触发器，不在实例上写事件）。</summary>
        private static Thumb MakeScrollThumb()
        {
            var thumb = new Thumb
            {
                Width = 6,
                MinHeight = 24,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(1, 0, 1, 0)
            };

            var style = new Style(typeof(Thumb));
            style.Setters.Add(new Setter(Control.TemplateProperty, ScrollThumbTemplate(ScrollThumb)));
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.TemplateProperty, ScrollThumbTemplate(ScrollThumbHover)));
            style.Triggers.Add(hover);
            thumb.Style = style;
            return thumb;
        }

        private static ControlTemplate ScrollThumbTemplate(Brush fill)
        {
            var template = new ControlTemplate(typeof(Thumb));
            var bar = new FrameworkElementFactory(typeof(Border));
            bar.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            bar.SetValue(Border.BackgroundProperty, fill);
            template.VisualTree = bar;
            return template;
        }

        /// <summary>应用名单列表：暗底 + 细描边（默认 ListBox 是白底，暗色窗口里会是一块白板）。</summary>
        private static Style ListBoxStyle()
        {
            var style = new Style(typeof(ListBox));
            style.Setters.Add(new Setter(Control.BackgroundProperty, FieldBg));
            style.Setters.Add(new Setter(Control.ForegroundProperty, BodyText));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, Stroke));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(2)));
            style.Setters.Add(new Setter(Control.FontFamilyProperty, Theme.UiFont));
            style.Setters.Add(new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
            return style;
        }

        /// <summary>列表项：透明底，悬停/选中都是暗色块（默认 Aero2 选中态是浅蓝，暗底上刺眼）。</summary>
        private static Style ListBoxItemStyle()
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.ForegroundProperty, BodyText));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 4, 8, 4)));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty, FieldBorder));
            style.Triggers.Add(hover);

            var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            selected.Setters.Add(new Setter(Control.BackgroundProperty, NavSelected));
            selected.Setters.Add(new Setter(Control.ForegroundProperty, Accent));
            style.Triggers.Add(selected);
            return style;
        }

        /// <summary>
        /// 输入框（调色盘的 Hex 框）：暗底 + 暗描边 + 强调色焦点框。
        /// 样式只挂在设置窗口的 Resources 里，共用的 <see cref="ColorPicker"/> 在其它窗口不受影响。
        /// </summary>
        private static Style TextBoxStyle()
        {
            var template = new ControlTemplate(typeof(TextBox));

            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "Bd";
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            Bind(bd, Border.BackgroundProperty, Control.BackgroundProperty);
            Bind(bd, Border.BorderBrushProperty, Control.BorderBrushProperty);
            Bind(bd, Border.PaddingProperty, Control.PaddingProperty);

            var host = new FrameworkElementFactory(typeof(ScrollViewer));
            host.Name = "PART_ContentHost";
            host.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(host);

            template.VisualTree = bd;

            var focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "Bd"));
            template.Triggers.Add(focus);

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, AccentHover, "Bd"));
            template.Triggers.Add(hover);

            var style = new Style(typeof(TextBox));
            style.Setters.Add(new Setter(Control.BackgroundProperty, FieldBg));
            style.Setters.Add(new Setter(Control.ForegroundProperty, BodyText));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, FieldBorder));
            style.Setters.Add(new Setter(TextBoxBase.CaretBrushProperty, BodyText));
            style.Setters.Add(new Setter(TextBox.SelectionBrushProperty, Accent));
            style.Setters.Add(new Setter(Control.FontFamilyProperty, Theme.UiFont));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 2, 6, 2)));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            return style;
        }
    }

    /// <summary>
    /// 一行设置 = 标题 + 读数（可选）+ 控件（可选）+ 说明（可选），**按调用顺序**自上而下排，
    /// 所以既有"标题 → 读数 → 滑块"（外观页），也有"标题 → 说明 → 调色盘"（颜色页）、"勾选框 → 说明"（行为页）。
    /// 只由 SettingsWindow 的 AddSlider/AddCheckBox/AddColorRow/AddChoiceRow 创建，并往 _current 里塞。
    /// </summary>
    internal sealed class SettingRow : StackPanel
    {
        /// <summary>右侧读数（滑块的当前值）；没有读数时为 null。</summary>
        public TextBlock Readout { get; private set; }

        public SettingRow(string title, string readout = null, double bottomMargin = 12)
        {
            Margin = new Thickness(0, 0, 0, bottomMargin);
            if (title == null && readout == null) return;

            var head = new DockPanel { LastChildFill = false };
            if (readout != null)
            {
                Readout = new TextBlock
                {
                    Text = readout,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = SettingsTheme.Accent,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(Readout, Dock.Right);
                head.Children.Add(Readout);
            }
            if (title != null) head.Children.Add(SettingsTheme.Title(title));
            Children.Add(head);
        }

        /// <summary>追加说明文字（缩进用于和勾选框文字对齐）。</summary>
        public SettingRow WithHint(string text, double indent = 0, double topMargin = 2)
        {
            if (string.IsNullOrEmpty(text)) return this;
            var hint = SettingsTheme.Hint(text);
            hint.Margin = new Thickness(indent, topMargin, 0, 0);
            Children.Add(hint);
            return this;
        }

        /// <summary>追加控件主体（滑块 / 调色盘 / 勾选框）。</summary>
        public SettingRow WithControl(FrameworkElement element, double topMargin = 0)
        {
            if (element == null) return this;
            if (topMargin != 0) element.Margin = new Thickness(0, topMargin, 0, 0);
            Children.Add(element);
            return this;
        }
    }
}
