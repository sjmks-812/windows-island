using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Island
{
    /// <summary>
    /// 无线设备页：一眼看清"现在哪些蓝牙设备连着、还有多少电"。
    ///
    /// 数据来自 <see cref="WirelessHub"/>（后台轮询 bthprops + 系统设备属性，本机 P/Invoke，无第三方依赖）。
    /// 页面只做三件事：把快照渲染成卡片行、把空态说清楚、把"什么时候采样"交给页面可见性。
    ///
    /// 为什么不做"连接/断开/配对"：Windows 没有稳定可用的公开接口给普通进程做这件事
    /// （要玩 BluetoothSetServiceState 之类会跟系统蓝牙面板抢状态），Daozai 也没做；这里只做只读展示。
    /// </summary>
    internal sealed class WirelessPage : IPage, IDisposable
    {
        private const double CardTopGap = 8;
        private const double FootH = 20;
        /// <summary>一行最多放几张卡；更多的折成页脚"还有 N 台"。</summary>
        private const int MaxCards = 4;

        /// <summary>页面内容总高（DIP）。比性能页矮，窗口高度由 Theme.WindowHeight 取最大值，不用改。</summary>
        public const double ContentHeight = DeviceCard.CardHeight + CardTopGap + FootH;

        private readonly List<DeviceCard> _cards = new List<DeviceCard>();

        private WirelessHub _hub;
        private bool _visible;
        private StackPanel _row;
        private Grid _empty;
        private TextBlock _emptyTitle;
        private TextBlock _emptySub;
        private TextBlock _footLeft;
        private TextBlock _footRight;

        /// <summary>当前渲染的设备 id 串；变了才重建卡片（否则只更新内容，避免每 4 秒重排）。</summary>
        private string _signature = "";
        private bool _disposed;

        public string Id { get { return "wireless"; } }
        public string Title { get { return "无线设备"; } }
        public bool IsVisible { get { return _visible; } set { SetVisible(value); } }
        public double DesiredHeight { get { return ContentHeight; } }

        // ===================== 构建 =====================

        public FrameworkElement Build(IslandContext context)
        {
            _hub = context.Wireless;
            if (_hub != null) _hub.Updated += OnSnapshot;

            double width = Theme.ExpandedWidth - Theme.PanelPaddingX * 2;
            var root = new Grid { Width = width, VerticalAlignment = VerticalAlignment.Top };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(DeviceCard.CardHeight) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CardTopGap) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FootH) });

            _row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetRow(_row, 0);
            root.Children.Add(_row);

            _empty = BuildEmptyState();
            Grid.SetRow(_empty, 0);
            root.Children.Add(_empty);

            root.Children.Add(BuildFooter());

            // 先用缓存的上一帧垫一下：切页进来不该先白一下再等 4 秒
            if (_hub != null && _hub.Last != null && _hub.Last.TakenAt != DateTime.MinValue)
                Render(_hub.Last);

            return root;
        }

        private Grid BuildEmptyState()
        {
            var grid = new Grid { Visibility = Visibility.Collapsed };

            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var icon = new Path
            {
                Data = Geometry.Parse("M8,2.4 V13.6 M8,2.4 L12,5.8 L4,11.2 M8,13.6 L12,10.2 L4,4.8"),
                Stroke = Theme.TextFaintBrush,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.Uniform,
                Width = 26,
                Height = 26,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10),
                Opacity = 0.75,
            };
            stack.Children.Add(icon);

            _emptyTitle = UiKit.Text("还没有配对的设备", 12.5, Theme.TextMetaBrush);
            _emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(_emptyTitle);

            _emptySub = UiKit.Text("在 Windows 设置 → 蓝牙和其他设备 里配对", 10.5, Theme.TextFaintBrush);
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

            _footLeft = UiKit.Text("", 10.0, Theme.TextFaintBrush);
            _footLeft.VerticalAlignment = VerticalAlignment.Center;
            _footLeft.TextTrimming = TextTrimming.CharacterEllipsis;
            foot.Children.Add(_footLeft);

            _footRight = UiKit.Text("", 10.0, Theme.TextFaintBrush);
            _footRight.HorizontalAlignment = HorizontalAlignment.Right;
            _footRight.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_footRight, 1);
            foot.Children.Add(_footRight);

            Grid.SetRow(foot, 2);
            return foot;
        }

        // ===================== 可见性 / 生命周期 =====================

        private void SetVisible(bool visible)
        {
            if (_visible == visible) return;
            _visible = visible;
            if (_hub == null) return;
            _hub.SetPageVisible(visible);
            if (!visible) return;

            // 立刻出一帧旧数据 + 立刻补一帧新数据（切页时不用干等 4 秒）
            if (_hub.Last != null && _hub.Last.TakenAt != DateTime.MinValue) Render(_hub.Last);
            _hub.RefreshNow();
        }

        public void Update(StatusSnapshot snapshot)
        {
            // 无线设备自己轮询，和桥接快照无关
        }

        public void Dispose()
        {
            _disposed = true;
            if (_hub != null)
            {
                _hub.Updated -= OnSnapshot;
                _hub.SetPageVisible(false);
                _hub = null;
            }
            _visible = false;
        }

        // ===================== 快照 → UI =====================

        private void OnSnapshot(WirelessSnapshot snapshot)
        {
            if (_disposed || !_visible || snapshot == null) return;
            Render(snapshot);
        }

        private void Render(WirelessSnapshot snapshot)
        {
            if (snapshot == null) return;

            if (!snapshot.RadioPresent)
            {
                ShowEmpty("本机没有蓝牙适配器", "台式机可以插一个蓝牙适配器再回来");
                SetFooter("", "");
                return;
            }

            int total = snapshot.Devices.Count;
            if (total == 0)
            {
                ShowEmpty("还没有配对的设备", "在 Windows 设置 → 蓝牙和其他设备 里配对");
                SetFooter("", "");
                return;
            }

            HideEmpty();

            int shown = Math.Min(total, MaxCards);
            var ids = new StringBuilder();
            for (int i = 0; i < shown; i++) ids.Append(snapshot.Devices[i].Id).Append('|');

            string signature = ids.ToString();
            if (!string.Equals(signature, _signature, StringComparison.Ordinal))
            {
                RebuildCards(shown);
                _signature = signature;
            }

            for (int i = 0; i < _cards.Count && i < shown; i++)
                _cards[i].Bind(snapshot.Devices[i]);

            string left = "共 " + total + " 台 · 已连接 " + snapshot.ConnectedCount + " 台";
            if (total > shown) left += " · 还有 " + (total - shown) + " 台";
            string right = "每 " + (WirelessHub.PollIntervalMs / 1000) + " 秒刷新";
            SetFooter(left, right);
        }

        private void RebuildCards(int count)
        {
            _row.Children.Clear();
            _cards.Clear();

            // 卡片宽随可用宽度自适应：默认 132，放不下就等分（用户可以把展开宽度调小）
            const double gap = 9;
            double available = Theme.ExpandedWidth - Theme.PanelPaddingX * 2;
            double width = count > 0 ? (available - gap * (count - 1)) / count : DeviceCard.CardWidth;
            if (width > DeviceCard.CardWidth) width = DeviceCard.CardWidth;
            if (width < 70) width = 70;

            for (int i = 0; i < count; i++)
            {
                var card = new DeviceCard();
                card.SetWidth(width);
                if (i < count - 1) card.Root.Margin = new Thickness(0, 0, gap, 0);
                _cards.Add(card);
                _row.Children.Add(card.Root);
            }
        }

        private void ShowEmpty(string title, string sub)
        {
            _row.Visibility = Visibility.Collapsed;
            _empty.Visibility = Visibility.Visible;
            UiKit.SetText(_emptyTitle, title);
            UiKit.SetText(_emptySub, sub);
            _signature = "";
        }

        private void HideEmpty()
        {
            if (_empty.Visibility != Visibility.Collapsed) _empty.Visibility = Visibility.Collapsed;
            if (_row.Visibility != Visibility.Visible) _row.Visibility = Visibility.Visible;
        }

        private void SetFooter(string left, string right)
        {
            UiKit.SetText(_footLeft, left);
            UiKit.SetText(_footRight, right);
        }
    }
}
