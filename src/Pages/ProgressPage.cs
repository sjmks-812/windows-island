using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Island
{
    /// <summary>
    /// 进度页：列出"运行中/待确认"的任务，每个任务一行（标题/徽标/模型/轮次/步数/工具/本轮花费/当前动作）。
    /// 空闲任务不展示；没有任务时显示一行提示。
    /// </summary>
    internal sealed class ProgressPage : IPage
    {
        private static int MaxRows { get { return Theme.MaxRows; } }

        private readonly List<AgentRowView> _rows = new List<AgentRowView>();
        private StackPanel _stack;
        private TextBlock _moreText;
        private TextBlock _emptyText;
        private bool _visible;
        /// <summary>页面上下文（只用它的 <see cref="IslandContext.Dsh"/>：点一行 → 跳会话的唯一实现）。</summary>
        private IslandContext _context;
        /// <summary>`ISLAND_TEST_ROW_CLICK` 自测只跑一次（触发过或确认没设就置 true）。</summary>
        private bool _clickTestDone;

        public string Id { get { return "progress"; } }
        public string Title { get { return "任务进度"; } }

        public bool IsVisible
        {
            get { return _visible; }
            set { _visible = value; }
        }

        public double DesiredHeight
        {
            get
            {
                if (_stack == null) return 60;
                _stack.Measure(new Size(_stack.Width, double.PositiveInfinity));
                return Math.Ceiling(_stack.DesiredSize.Height);
            }
        }

        public FrameworkElement Build(IslandContext context)
        {
            _context = context;
            _stack = new StackPanel
            {
                Width = Theme.ExpandedWidth - Theme.PanelPaddingX * 2,
                VerticalAlignment = VerticalAlignment.Top
            };
            _moreText = UiKit.Text("", Theme.FontTiny, Theme.TextFaintBrush);
            _moreText.Margin = new Thickness(Theme.TextIndent, 8, 0, 0);
            _emptyText = UiKit.Text("", Theme.FontSmall, Theme.TextMetaBrush);
            _emptyText.Margin = new Thickness(0, 2, 0, 2);
            return _stack;
        }

        public void Update(StatusSnapshot snapshot)
        {
            if (_stack == null) return;

            // 只展示"在跑"的任务：运行中 + 待确认
            var all = snapshot.Agents == null
                ? new List<AgentInfo>()
                : snapshot.Agents.FindAll(a => a.IsRunning || a.HasPending);
            all.Sort(AgentVisual.Compare);

            int shown = Math.Min(all.Count, MaxRows);
            bool overflow = all.Count > shown;

            if (_rows.Count != shown) RebuildRows(shown);
            for (int i = 0; i < shown; i++) _rows[i].Update(snapshot, all[i], i == shown - 1 && !overflow);

            if (shown == 0)
            {
                if (!_stack.Children.Contains(_emptyText)) _stack.Children.Add(_emptyText);
                UiKit.SetText(_emptyText, snapshot.IsOffline ? "桥接未连接" : "当前没有运行中的任务");
            }
            else if (_stack.Children.Contains(_emptyText))
            {
                _stack.Children.Remove(_emptyText);
            }

            if (overflow)
            {
                if (!_stack.Children.Contains(_moreText)) _stack.Children.Add(_moreText);
                UiKit.SetText(_moreText, "还有 " + (all.Count - shown) + " 个任务未显示");
            }
            else if (_stack.Children.Contains(_moreText))
            {
                _stack.Children.Remove(_moreText);
            }

            StartRowClickTestIfNeeded(shown);
        }

        /// <summary>
        /// 自测：`ISLAND_TEST_ROW_CLICK=<延迟ms>[x<次数>]`（例 `3000x3`）——启动后第 N 毫秒开始，
        /// 按 150ms 间隔模拟点击第一行 <c>次数</c> 次，走的是和真实点击同一个入口
        /// （<see cref="AgentRowView.ClickForTest"/> → <c>OnClick</c>）。
        /// 用途：在没有可用鼠标的环境里验收"打开 DSH / 复制会话 ID / 连点只开一个窗口"。正式运行不要设。
        /// 只在有任务行时触发一次，触发完就自我注销（不常驻、不轮询）。
        /// </summary>
        private void StartRowClickTestIfNeeded(int shown)
        {
            if (_clickTestDone || shown <= 0) return;
            string raw = Environment.GetEnvironmentVariable("ISLAND_TEST_ROW_CLICK");
            if (string.IsNullOrWhiteSpace(raw)) { _clickTestDone = true; return; }

            int delay = 2500, count = 1;
            string[] parts = raw.Trim().Split('x', 'X');
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out delay);
            if (delay < 100) delay = 2500;
            if (parts.Length > 1) int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out count);
            if (count < 1) count = 1;
            if (count > 5) count = 5;

            _clickTestDone = true;
            Log.Write("自测：行点击 " + delay + "ms 后开始，共 " + count + " 次");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delay) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                int left = count;
                var inner = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                inner.Tick += (s2, e2) =>
                {
                    if (left <= 0) { inner.Stop(); Log.Write("自测：行点击结束"); return; }
                    left--;
                    if (_rows.Count > 0) _rows[0].ClickForTest();
                    else Log.Write("自测：没有行可点，跳过");
                };
                inner.Start();
            };
            timer.Start();
        }

        private void RebuildRows(int count)
        {
            _stack.Children.Clear();
            _rows.Clear();
            for (int i = 0; i < count; i++)
            {
                var row = new AgentRowView();
                row.Root.Margin = new Thickness(0, i == 0 ? 0 : 8, 0, 0);
                // 整行可点：真正的打开/复制/兜底都在 DshLauncher 里（页面不做 URL 拼装）
                row.Activate = agent =>
                {
                    var dsh = _context == null ? null : _context.Dsh;
                    return dsh == null ? "没接上 DSH 跳转服务" : dsh.Activate(agent.SessionId);
                };
                // tooltip 的默认文案跟着配置走（设置改完不重建行也立刻对）
                row.TipMode = () =>
                {
                    var dsh = _context == null ? null : _context.Dsh;
                    return dsh == null ? "左键：跳到 DSH 会话" : dsh.DescribeMode();
                };
                _rows.Add(row);
                _stack.Children.Add(row.Root);
            }
        }

        /// <summary>行内光晕呼吸需要拿到所有行（隐藏页不参与）。</summary>
        public IEnumerable<Ellipse> Halos
        {
            get
            {
                foreach (var r in _rows) yield return r.Halo;
            }
        }
    }
}
