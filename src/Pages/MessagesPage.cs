using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Island
{
    /// <summary>
    /// 消息页：最近收到的微信消息（时间 + 会话/发送人 + 正文摘要），点击一行就把微信调到前台。
    ///
    /// 消息只有"事件"粒度：本机微信是自绘 UI，读不到聊天内容，所以默认只有"有新消息"；
    /// 如果手机端通过「手机连接」把微信通知转发到本机（进 Windows 通知中心），
    /// <see cref="WeChatToastSource"/> 会补上会话名/发送人/正文。
    /// 历史只在内存里（最多 <see cref="WeChatStore.MaxItems"/> 条），不落盘。
    /// </summary>
    internal sealed class MessagesPage : IPage, IDisposable
    {
        private const int VisibleRows = 5;
        private const double RowH = 34;
        private const double HeadH = 22;
        private const double Gap = 6;
        private const double FootH = 18;

        /// <summary>页面内容总高（DIP）：22 + 6 + 5×34 + 18 = 216，比置物架（198）略高、比性能页（364）矮，窗口高度不用改。</summary>
        public const double ContentHeight = HeadH + Gap + VisibleRows * RowH + FootH;

        private WeChatStore _store;
        private bool _visible;
        private bool _disposed;
        private DateTime _statusAt = DateTime.MinValue;

        private StackPanel _list;
        private Grid _empty;
        private TextBlock _emptyTitle;
        private TextBlock _emptySub;
        private TextBlock _headLeft;
        private TextBlock _footLeft;
        private TextBlock _footRight;

        public string Id { get { return "messages"; } }
        public string Title { get { return "消息"; } }
        public bool IsVisible { get { return _visible; } set { SetVisible(value); } }
        public double DesiredHeight { get { return ContentHeight; } }

        // ===================== 构建 =====================

        public FrameworkElement Build(IslandContext context)
        {
            _store = context.WeChat;
            if (_store != null) _store.Changed += Refresh;

            double width = Theme.ExpandedWidth - Theme.PanelPaddingX * 2;
            var root = new Grid { Width = width, VerticalAlignment = VerticalAlignment.Top };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeadH) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Gap) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(VisibleRows * RowH) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FootH) });

            root.Children.Add(BuildHeader());

            _list = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            Grid.SetRow(_list, 2);
            root.Children.Add(_list);

            _empty = BuildEmptyState();
            Grid.SetRow(_empty, 2);
            root.Children.Add(_empty);

            root.Children.Add(BuildFooter());

            Refresh();
            return root;
        }

        private FrameworkElement BuildHeader()
        {
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _headLeft = UiKit.Text("微信消息", 11.0, Theme.TextMetaBrush, FontWeights.SemiBold);
            _headLeft.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(_headLeft);

            var readAll = ChipButton("全部已读", () =>
            {
                if (_store != null) _store.MarkAllRead();
            });
            readAll.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(readAll, 1);
            head.Children.Add(readAll);

            var clear = ChipButton("清空", () =>
            {
                if (_store != null) _store.Clear();
            });
            Grid.SetColumn(clear, 2);
            head.Children.Add(clear);

            var open = ChipButton("打开微信", () => WeChatNative.Activate());
            open.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(open, 3);
            head.Children.Add(open);

            Grid.SetRow(head, 0);
            return head;
        }

        private static Border ChipButton(string text, Action onClick)
        {
            var label = UiKit.Text(text, 10.0, Theme.TextMetaBrush, FontWeights.SemiBold);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;

            var chip = new Border
            {
                Background = Theme.ChipBrush,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                Child = label,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            chip.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                try { onClick(); } catch (Exception ex) { Log.Error("MessagesPage.Chip", ex); }
            };
            chip.MouseEnter += (s, e) => chip.Background = Theme.Brush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            chip.MouseLeave += (s, e) => chip.Background = Theme.ChipBrush;
            return chip;
        }

        private Grid BuildEmptyState()
        {
            var grid = new Grid { Visibility = Visibility.Collapsed };
            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var icon = new Path
            {
                Data = WeChatVisual.Bubble,
                Fill = Theme.TextFaintBrush,
                Stretch = Stretch.Uniform,
                Width = 22,
                Height = 22,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8),
                Opacity = 0.5
            };
            stack.Children.Add(icon);

            _emptyTitle = UiKit.Text("暂无微信消息", 12.0, Theme.TextMetaBrush);
            _emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(_emptyTitle);

            _emptySub = UiKit.Text("收到新消息时会在这里留一条记录", 10.0, Theme.TextFaintBrush);
            _emptySub.HorizontalAlignment = HorizontalAlignment.Center;
            _emptySub.Margin = new Thickness(0, 5, 0, 0);
            stack.Children.Add(_emptySub);

            grid.Children.Add(stack);
            return grid;
        }

        private FrameworkElement BuildFooter()
        {
            var foot = new Grid();
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _footLeft = UiKit.Text("", 9.5, Theme.TextFaintBrush);
            _footLeft.VerticalAlignment = VerticalAlignment.Center;
            _footLeft.TextTrimming = TextTrimming.CharacterEllipsis;
            foot.Children.Add(_footLeft);

            _footRight = UiKit.Text("", 9.5, Theme.TextFaintBrush);
            _footRight.HorizontalAlignment = HorizontalAlignment.Right;
            _footRight.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_footRight, 1);
            foot.Children.Add(_footRight);

            Grid.SetRow(foot, 3);
            return foot;
        }

        // ===================== 可见性 / 生命周期 =====================

        private void SetVisible(bool visible)
        {
            if (_visible == visible) return;
            _visible = visible;
            if (visible) Refresh();
        }

        public void Update(StatusSnapshot snapshot)
        {
            // 微信消息由 WeChatWatcher 推送，和桥接快照无关；
            // 但「监听中 / 微信未运行」要看进程在不在，可见时 5 秒刷一次就够（GetProcesses 约 1–5ms）。
            if (!_visible || _disposed) return;
            if ((DateTime.Now - _statusAt).TotalSeconds < 5) return;
            _statusAt = DateTime.Now;
            try { Refresh(); } catch (Exception ex) { Log.Error("MessagesPage.Update", ex); }
        }

        /// <summary>页脚右侧状态：关了 / 微信没开 / 正在听。</summary>
        private static string StatusText(bool enabled)
        {
            if (!enabled) return "已关闭";
            return WeChatNative.IsRunning() ? "监听中" : "微信未运行";
        }

        public void Dispose()
        {
            _disposed = true;
            if (_store != null) { _store.Changed -= Refresh; _store = null; }
            _visible = false;
        }

        // ===================== 渲染 =====================

        private void Refresh()
        {
            if (_disposed || _list == null) return;
            try
            {
                bool enabled = Theme.Config.WeChatNotify;
                IList<WeChatMessage> items = _store == null ? null : _store.Items;
                int total = items == null ? 0 : items.Count;
                if (Environment.GetEnvironmentVariable("ISLAND_DEBUG_WECHAT") == "1")
                    Log.Write("消息页刷新 count=" + total + " enabled=" + enabled + " store=" + (_store != null));

                if (!enabled)
                {
                    ShowEmpty("微信消息提醒已关闭", "右键 → 设置 → 行为 → 开启「微信消息提醒」");
                    SetHead("微信消息");
                    SetFooter("", "已关闭");
                    return;
                }

                if (total == 0)
                {
                    ShowEmpty("暂无微信消息", "有新消息时会在这里留一条记录；本机微信不提供聊天内容，只提示到达");
                    SetHead("微信消息");
                    SetFooter("等待新消息", StatusText(true));
                    return;
                }

                HideEmpty();
                UiKit.SetVisible(_empty, false);
                if (_list.Visibility != Visibility.Visible) _list.Visibility = Visibility.Visible;

                int shown = Math.Min(total, VisibleRows);
                while (_list.Children.Count > shown) _list.Children.RemoveAt(_list.Children.Count - 1);
                while (_list.Children.Count < shown) _list.Children.Add(BuildRowShell());
                for (int i = 0; i < shown; i++) BindRow(_list.Children[i] as Grid, items[i]);

                int unread = _store == null ? 0 : _store.UnreadCount;
                SetHead(unread > 0 ? "微信消息 · " + unread + " 条未读" : "微信消息");
                string left = "最近 " + shown + " 条";
                if (total > shown) left += "（共 " + total + " 条）";
                SetFooter(left, StatusText(true));
            }
            catch (Exception ex) { Log.Error("MessagesPage.Refresh", ex); }
        }

        private void ShowEmpty(string title, string sub)
        {
            if (_list != null)
            {
                _list.Children.Clear();
                _list.Visibility = Visibility.Collapsed;
            }
            if (_empty != null) _empty.Visibility = Visibility.Visible;
            UiKit.SetText(_emptyTitle, title);
            UiKit.SetText(_emptySub, sub);
        }

        private void HideEmpty()
        {
            if (_empty != null && _empty.Visibility != Visibility.Collapsed) _empty.Visibility = Visibility.Collapsed;
        }

        private void SetHead(string text) { UiKit.SetText(_headLeft, text); }

        private void SetFooter(string left, string right)
        {
            UiKit.SetText(_footLeft, left);
            UiKit.SetText(_footRight, right);
        }

        /// <summary>一行：未读点 + 两行文本（会话·发送人 / 正文）+ 时间。</summary>
        private Grid BuildRowShell()
        {
            var row = new Grid { Height = RowH, Background = Brushes.Transparent };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Ellipse
            {
                Width = 5,
                Height = 5,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = WeChatVisual.GreenBrush
            };
            row.Children.Add(dot);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var line1 = UiKit.Text("", 11.5, Theme.TextPrimaryBrush, FontWeights.SemiBold);
            line1.TextTrimming = TextTrimming.CharacterEllipsis;
            var line2 = UiKit.Text("", 10.0, Theme.TextMetaBrush);
            line2.TextTrimming = TextTrimming.CharacterEllipsis;
            line2.Margin = new Thickness(0, 2, 0, 0);
            texts.Children.Add(line1);
            texts.Children.Add(line2);
            Grid.SetColumn(texts, 1);
            row.Children.Add(texts);

            var time = UiKit.Text("", 9.5, Theme.TextFaintBrush);
            time.VerticalAlignment = VerticalAlignment.Center;
            time.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(time, 2);
            row.Children.Add(time);

            row.Tag = new RowTag { Dot = dot, Line1 = line1, Line2 = line2, Time = time };
            row.Cursor = Cursors.Hand;

            row.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                var tag = (s as FrameworkElement)?.Tag as RowTag;
                if (tag != null && tag.Message != null && tag.Message.Unread)
                {
                    tag.Message.Unread = false;
                    if (_store != null) _store.Touch();      // 未读点消失
                }
                WeChatNative.Activate();
            };
            row.MouseEnter += (s, e) => row.Background = Theme.Brush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            row.MouseLeave += (s, e) => row.Background = Brushes.Transparent;
            return row;
        }

        private static void BindRow(Grid row, WeChatMessage message)
        {
            if (row == null || message == null) return;
            var tag = row.Tag as RowTag;
            if (tag == null) return;

            tag.Message = message;
            tag.Dot.Visibility = message.Unread ? Visibility.Visible : Visibility.Hidden;
            UiKit.SetText(tag.Line1, message.ConversationLabel);
            // 没有正文时也要占住第二行：否则"1 行高/2 行高"混排，行距一眼看出参差
            string body = message.Body;
            UiKit.SetText(tag.Line2, body.Length > 0 ? body : "有新消息");
            UiKit.SetText(tag.Time, message.At.ToString("HH:mm"));
        }

        /// <summary>行元素的引用集合（点击时要能拿到这一行对应的消息）。</summary>
        private sealed class RowTag
        {
            public WeChatMessage Message;
            public Ellipse Dot;
            public TextBlock Line1;
            public TextBlock Line2;
            public TextBlock Time;
        }
    }
}
