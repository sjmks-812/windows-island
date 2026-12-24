using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Island
{
    /// <summary>
    /// 展开面板里的一条任务。每条都保留完整字段：标题/状态徽标/模型/轮次/步数/工具次数/本轮花费/当前动作。
    /// 空闲任务没有"当前动作"，这一行会收起，所以行高是自适应的。
    ///
    /// **整行可点**：左键点任意位置 = 跳到 DSH 里这个会话（由 <see cref="Activate"/> 注入，页面只负责接到
    /// <see cref="DshLauncher"/>）。点击必须 `e.Handled = true`——行在胶囊内部，不拦会冒泡到 `_pill`
    /// 的点击处理（那一下是切换"钉住"）。
    /// 悬停反馈：整行铺一层很淡的白底 + 手型光标；几何完全不变（Border 无内边距、无额外外边距）。
    /// </summary>
    internal sealed class AgentRowView
    {
        /// <summary>「本轮花费」右侧留白：面板右边缘有圆角，贴边会显得和窗口边缘重合。</summary>
        private const double CostRightPad = 8;

        /// <summary>悬停底色（很淡的一层白，深色面板上给"这行能点"的反馈；不跟主题色走）。</summary>
        private static readonly Brush HoverBrush = Theme.Brush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));

        /// <summary>行的可视根。原来是 StackPanel，现在外面套一层透明 Border——只为让整行矩形都可命中。</summary>
        public FrameworkElement Root { get; }

        /// <summary>点击行时要执行的"打开这个会话"（由 <see cref="ProgressPage"/> 注入，返回给用户看的文案）。</summary>
        public Func<AgentInfo, string> Activate;

        private readonly Border _root;
        private readonly ToolTip _tip;
        private readonly TextBlock _tipText;
        private AgentInfo _agent;
        /// <summary>点击后的结果文案：留着显示到光标移开这一行（不用定时器清）。</summary>
        private string _stickyTip;

        private readonly Ellipse _dot;
        private readonly Ellipse _halo;
        private readonly TextBlock _title;
        private readonly TextBlock _badge;
        private readonly Border _badgeChip;
        private readonly Run _modelRun;
        private readonly Run _metaRun;
        private readonly TextBlock _cost;
        private readonly TextBlock _action;
        private readonly Border _divider;

        public Ellipse Halo { get { return _halo; } }

        public AgentRowView()
        {
            _dot = new Ellipse { Width = 7, Height = 7, Fill = Theme.GreenBrush, VerticalAlignment = VerticalAlignment.Center };
            _halo = new Ellipse { Width = 15, Height = 15, Fill = Theme.DotHaloBrush, VerticalAlignment = VerticalAlignment.Center };
            var dotHost = new Grid { Width = 15, Height = 15, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
            dotHost.Children.Add(_halo);
            dotHost.Children.Add(_dot);

            _title = UiKit.Text("—", Theme.FontMain, Theme.TextPrimaryBrush, FontWeights.SemiBold);
            _title.TextTrimming = TextTrimming.CharacterEllipsis;
            _badge = UiKit.Text("", Theme.FontTiny, Theme.AmberBrush);
            _badgeChip = new Border
            {
                Background = Theme.ChipBrush,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6.5, 1.5, 6.5, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _badge
            };

            var titleRow = new Grid();
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(dotHost, 0);
            Grid.SetColumn(_title, 1);
            Grid.SetColumn(_badgeChip, 2);
            titleRow.Children.Add(dotHost);
            titleRow.Children.Add(_title);
            titleRow.Children.Add(_badgeChip);

            _modelRun = new Run("") { Foreground = Theme.Brush(Color.FromArgb(0xFF, 0xC9, 0xC9, 0xD3)), FontWeight = FontWeights.Medium };
            _metaRun = new Run("") { Foreground = Theme.TextMetaBrush };
            var meta = new TextBlock
            {
                FontFamily = Theme.UiFont,
                FontSize = Theme.FontSmall,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            meta.Inlines.Add(_modelRun);
            meta.Inlines.Add(_metaRun);
            Theme.Tabular(meta);

            _cost = UiKit.Text("", Theme.FontSmall, Theme.TextFaintBrush);
            _cost.VerticalAlignment = VerticalAlignment.Center;
            _cost.Margin = new Thickness(0, 0, CostRightPad, 0);

            var metaRow = new Grid { Margin = new Thickness(Theme.TextIndent, 5, 0, 0) };
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(meta, 0);
            Grid.SetColumn(_cost, 1);
            metaRow.Children.Add(meta);
            metaRow.Children.Add(_cost);

            _action = UiKit.Text("", Theme.FontSmall, Theme.TextBodyBrush);
            _action.TextTrimming = TextTrimming.CharacterEllipsis;
            _action.Margin = new Thickness(Theme.TextIndent, 5, 0, 0);

            _divider = new Border
            {
                Height = 1,
                Background = Theme.DividerBrush,
                Margin = new Thickness(0, 10, 0, 0),
                SnapsToDevicePixels = true
            };

            var stack = new StackPanel();
            stack.Children.Add(titleRow);
            stack.Children.Add(metaRow);
            stack.Children.Add(_action);
            stack.Children.Add(_divider);

            // 外层 Border：透明底（透明也算可命中）→ 整行矩形都能点，不只是文字上那几块；
            // 悬停时换成很淡的白底。**不加 Padding / 不改 Margin**：行高、行宽、边距保持原样。
            _root = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Cursor = Cursors.Hand,
                Child = stack
            };

            // 提示条：走标准的"元素 ToolTip + ToolTipService"（悬停自动弹）。
            // 定位用 PlacementMode.Mouse（实测**只有这种定位在这个非激活分层窗口里会真的显示**；
            // 改成 PlacementMode.Right + PlacementTarget 时 popup 不出现），再用偏移让它落在行下方，
            // 尽量不压住行文字。
            // 两个坑：
            // 1) **不能设 StaysOpen=false**——WPF 的 PopupControlService 会抛
            //    NotSupportedException「默认情况下 ToolTip 属性不支持 StaysOpen=false 的 ToolTip 元素」；
            // 2) 结论文字用 `IsOpen=true` 手动打开（StaysOpen=true 下允许），光标移开这一行时收掉。
            _tipText = UiKit.Text("", Theme.FontTiny, Theme.TextMetaBrush);
            _tip = new ToolTip
            {
                Placement = PlacementMode.Mouse,
                HorizontalOffset = 10,
                VerticalOffset = 16,
                HasDropShadow = false,
                Background = Theme.Brush(Color.FromArgb(0xF2, 0x1B, 0x1B, 0x22)),
                BorderBrush = Theme.Brush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 3, 6, 3),
                Content = _tipText
            };
            _root.ToolTip = _tip;
            _root.MouseEnter += (s, e) =>
            {
                _root.Background = HoverBrush;
            };
            _root.MouseLeave += (s, e) =>
            {
                _root.Background = Brushes.Transparent;
                // 移开这一行就把"点击结果"还原成默认提示，并收掉提示条（不靠定时器）
                _stickyTip = null;
                _tip.IsOpen = false;
                RefreshTipText();
            };
            _root.MouseLeftButtonUp += (s, e) =>
            {
                // 必须拦：行在胶囊内部，不标记会继续冒泡到 _pill 的点击处理（切换钉住），
                // 验收要求"点行不改变钉住状态 / 面板开合 / 面板高度 / 当前 tab"。
                e.Handled = true;
                OnClick();
            };
            // 行被丢弃（改设置重建面板 / 任务列表变短）时把可能还开着的提示条收掉
            _root.Unloaded += (s, e) => { try { _tip.IsOpen = false; } catch { } };
            Root = _root;
        }

        /// <summary>
        /// 自测钩子：走**和真实点击完全相同**的一条路（<see cref="OnClick"/> → <see cref="Activate"/>），
        /// 供 `ISLAND_TEST_ROW_CLICK` 在无鼠标环境下验收"打开/复制/连点保护"（正式运行不触发）。
        /// </summary>
        public void ClickForTest() { OnClick(); }

        /// <summary>点一下这一行：交给注入的 <see cref="Activate"/>（真正的打开/复制/兜底在 DshLauncher 里）。</summary>
        private void OnClick()
        {
            string message = null;
            try
            {
                if (Activate != null && _agent != null) message = Activate(_agent);
            }
            catch (Exception ex)
            {
                Log.Error("AgentRowView.OnClick", ex);
                message = "打开 DSH 失败";
            }
            if (string.IsNullOrEmpty(message)) return;

            _stickyTip = message;
            RefreshTipText();
            _tip.IsOpen = true;      // 手动打开：光标停在这一行时立刻能看到结果，无需再悬停等待
            Log.Write("会话跳转提示：" + message);
        }

        /// <summary>tooltip 文案：点击过就显示结果，否则显示"点一下会发生什么"。</summary>
        private void RefreshTipText()
        {
            if (_tipText == null) return;
            if (!string.IsNullOrEmpty(_stickyTip)) { UiKit.SetText(_tipText, _stickyTip); return; }
            UiKit.SetText(_tipText, TipMode != null ? TipMode() : "左键：跳到 DSH 会话");
        }

        /// <summary>"点一下会发生什么"的默认提示，由页面按当前配置注入（改设置后按钮行为会变，但不用重建行）。</summary>
        public Func<string> TipMode;

        public void Update(StatusSnapshot snapshot, AgentInfo agent, bool isLast)
        {
            _agent = agent;
            if (_stickyTip == null) RefreshTipText();

            Brush stateBrush = AgentVisual.BrushFor(snapshot, agent);
            string stateText = snapshot.IsOffline ? "未连接" : Format.StateText(agent);
            string badgeText = stateText;
            if (agent != null && agent.HasPending)
            {
                badgeText = stateText + " · " + AgentVisual.HumanAge(agent.Pending.Since);
                if (agent.Pending.Count > 1) badgeText += " ×" + agent.Pending.Count;
            }

            UiKit.SetFill(_dot, stateBrush);
            UiKit.SetFill(_halo, AgentVisual.HaloFor(stateBrush));
            UiKit.SetForeground(_badge, stateBrush);
            UiKit.SetText(_badge, badgeText);

            UiKit.SetText(_title, TitleOf(agent));
            bool active = agent != null && (agent.IsRunning || agent.HasPending);
            UiKit.SetForeground(_title, active ? Theme.TextPrimaryBrush : Theme.TextMetaBrush);
            UiKit.SetBorder(_badgeChip, stateBrush == Theme.BlueBrush ? Theme.BorderBlue
                : (stateBrush == Theme.AmberBrush ? Theme.BorderAmber : Theme.ChipBrush));

            if (agent == null)
            {
                UiKit.SetRun(_modelRun, "");
                UiKit.SetRun(_metaRun, "");
                UiKit.SetText(_cost, "");
                UiKit.SetText(_action, "");
                UiKit.SetVisible(_action, false);
            }
            else
            {
                UiKit.SetRun(_modelRun, AgentVisual.ShortModel(agent.Model));
                UiKit.SetRun(_metaRun, "   第 " + (agent.Counts != null ? agent.Counts.Turns : agent.Turn) + " 轮"
                    + " · 第 " + (agent.Counts != null ? agent.Counts.Steps : agent.Step) + " 步"
                    + " · 工具 " + (agent.Counts != null ? agent.Counts.Tools : 0) + " 次");

                string symbol = snapshot.Money != null && !string.IsNullOrEmpty(snapshot.Money.Symbol) ? snapshot.Money.Symbol : "¥";
                if (agent.HasTurnPlanCost)
                {
                    // 订阅调用不是现金消费，但与 DSH 底部「Plan 等值」同口径：本轮 usage × 模型价。
                    // 只在桥接确认本轮 Plan 调用全部已核价时展示；未核价仍由下面的外部占位兜底。
                    UiKit.SetText(_cost, "本轮 Plan 等值 " + Format.PlanMoney(agent.TurnPlanCost, symbol));
                }
                else if (agent.IsExternalModel)
                {
                    // 外部模型但还拿不到可信等值（老桥接 / 老计价插件 / 型号未核价）：
                    // 显示「本轮 外部」，绝不把缺失或 0 当成真实花费。
                    UiKit.SetText(_cost, "本轮 外部");
                }
                else
                {
                    UiKit.SetText(_cost, "本轮 " + Format.Money(agent.TurnCost, symbol));
                }

                string action = ActionOf(agent);
                UiKit.SetText(_action, action);
                UiKit.SetVisible(_action, action.Length > 0);
                UiKit.SetForeground(_action, agent.HasPending
                    ? (agent.IsApproval ? Theme.AmberBrush : Theme.BlueBrush)
                    : Theme.TextBodyBrush);
            }

            UiKit.SetVisible(_divider, !isLast);
        }

        private static string TitleOf(AgentInfo a)
        {
            if (a == null) return "（未命名会话）";
            if (!string.IsNullOrEmpty(a.Title)) return a.Title;
            if (!string.IsNullOrEmpty(a.WorkspaceName)) return a.WorkspaceName;
            return "（未命名会话）";
        }

        private static string ActionOf(AgentInfo a)
        {
            if (a == null) return "";
            if (a.Pending != null)
            {
                string what = string.IsNullOrEmpty(a.Pending.Detail) ? a.Pending.Tool : a.Pending.Detail;
                return (a.IsApproval ? "待审批：" : "提问：") + OneLine(what);
            }
            if (a.State == "idle" || a.State == "paused") return "";
            if (a.Current != null)
            {
                string label = string.IsNullOrEmpty(a.Current.Label) ? "" : a.Current.Label;
                return string.IsNullOrEmpty(a.Current.Detail) ? label : label + " · " + OneLine(a.Current.Detail);
            }
            return "";
        }

        private static string OneLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s.Replace("\r", " ").Replace("\n", " ").Trim();
            while (t.Contains("  ")) t = t.Replace("  ", " ");
            return t;
        }
    }
}
