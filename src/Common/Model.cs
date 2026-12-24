using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Island
{
    /// <summary>桥接 GET /status 的模型（字段名与 bridge.mjs 的 schema 1 一致）。</summary>
    public sealed class StatusSnapshot
    {
        [JsonPropertyName("schema")] public int Schema { get; set; }
        [JsonPropertyName("generated_at")] public long GeneratedAt { get; set; }
        [JsonPropertyName("host")] public string Host { get; set; }
        [JsonPropertyName("money")] public Money Money { get; set; }
        [JsonPropertyName("agents")] public List<AgentInfo> Agents { get; set; } = new List<AgentInfo>();

        /// <summary>桥接不可用时由客户端塞进来的本地状态，不属于桥接协议。</summary>
        [JsonIgnore] public bool IsOffline { get; set; }
        [JsonIgnore] public string Error { get; set; }

        public static StatusSnapshot Offline(string error)
        {
            return new StatusSnapshot { IsOffline = true, Error = error, Money = new Money() };
        }
    }

    public sealed class Money
    {
        [JsonPropertyName("currency")] public string Currency { get; set; } = "CNY";
        [JsonPropertyName("symbol")] public string Symbol { get; set; } = "¥";
        [JsonPropertyName("exchange_rate")] public double ExchangeRate { get; set; } = 7.2;
    }

    public sealed class AgentInfo
    {
        [JsonPropertyName("provider")] public string Provider { get; set; }
        [JsonPropertyName("session_id")] public string SessionId { get; set; }
        [JsonPropertyName("workspace")] public string Workspace { get; set; }
        [JsonPropertyName("workspace_name")] public string WorkspaceName { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; }
        [JsonPropertyName("state")] public string State { get; set; }
        [JsonPropertyName("model")] public string Model { get; set; }
        /// <summary>模型来源（桥接的 model_provider）：DeepSeek 官网为 deepseek-official / deepseek-account 等；外部通道如 opencode-go。老桥接没有这个字段时为 null。</summary>
        [JsonPropertyName("model_provider")] public string ModelProvider { get; set; }
        [JsonPropertyName("turn")] public int Turn { get; set; }
        [JsonPropertyName("step")] public int Step { get; set; }
        [JsonPropertyName("turn_started_at")] public long TurnStartedAt { get; set; }
        [JsonPropertyName("step_started_at")] public long StepStartedAt { get; set; }
        [JsonPropertyName("last_event_at")] public long LastEventAt { get; set; }
        [JsonPropertyName("counts")] public Counts Counts { get; set; }
        [JsonPropertyName("turn_cost")] public double? TurnCost { get; set; }
        [JsonPropertyName("turn_cost_usd")] public double? TurnCostUsd { get; set; }
        /// <summary>本轮订阅（Plan）调用的 API 等值，展示币种。来自 dsh-cost-meter 新版的 cost - apiCost，不是现金扣款。</summary>
        [JsonPropertyName("turn_plan_cost")] public double? TurnPlanCost { get; set; }
        [JsonPropertyName("turn_plan_cost_usd")] public double? TurnPlanCostUsd { get; set; }
        /// <summary>本轮全部 Plan 调用都已核价才为 true；老桥接/老插件没有该字段时为 false，不能把 0 当金额展示。</summary>
        [JsonPropertyName("turn_plan_priced")] public bool TurnPlanPriced { get; set; }
        [JsonPropertyName("cost_day_total")] public double? CostDayTotal { get; set; }
        [JsonPropertyName("cost_day_total_usd")] public double? CostDayTotalUsd { get; set; }
        [JsonPropertyName("pending")] public PendingInfo Pending { get; set; }
        [JsonPropertyName("current")] public CurrentAction Current { get; set; }
        [JsonPropertyName("recent")] public List<RecentAction> Recent { get; set; } = new List<RecentAction>();

        public bool IsRunning { get { return State == "running"; } }
        public bool IsIdle { get { return State == "idle"; } }
        public bool IsPaused { get { return State == "paused"; } }
        public bool HasPending { get { return Pending != null; } }

        /// <summary>「待审批」优先于「待回答」。</summary>
        public bool IsApproval { get { return Pending != null && Pending.Kind == "approval"; } }

        /// <summary>
        /// 是否走了非 DeepSeek 官方渠道（OpenCode Go 或以后新增的任意外部中转）。
        /// 这类模型 DSH 不按 token 出账（套餐/未知价），本轮花费没有可信金额，界面不显示金额。
        /// 判据只看 provider 前缀：以后新增外部模型不需要改代码；老桥接没有该字段时返回 false，保持原样。
        /// </summary>
        public bool IsExternalModel
        {
            get
            {
                if (string.IsNullOrEmpty(ModelProvider)) return false;
                return !ModelProvider.StartsWith("deepseek", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>有已核价的 Plan 等值可展示（判据是桥接的计价结果，不是 provider 名或金额非零）。</summary>
        public bool HasTurnPlanCost
        {
            get { return TurnPlanPriced && TurnPlanCost.HasValue && TurnPlanCostUsd.HasValue; }
        }
    }

    public sealed class Counts
    {
        [JsonPropertyName("turns")] public int Turns { get; set; }
        [JsonPropertyName("steps")] public int Steps { get; set; }
        [JsonPropertyName("tools")] public int Tools { get; set; }
    }

    public sealed class PendingInfo
    {
        [JsonPropertyName("kind")] public string Kind { get; set; }
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("since")] public long Since { get; set; }
        [JsonPropertyName("tool")] public string Tool { get; set; }
        [JsonPropertyName("detail")] public string Detail { get; set; }
        [JsonPropertyName("count")] public int Count { get; set; }
    }

    public sealed class CurrentAction
    {
        [JsonPropertyName("label")] public string Label { get; set; }
        [JsonPropertyName("detail")] public string Detail { get; set; }
        [JsonPropertyName("started_at")] public long StartedAt { get; set; }
    }

    public sealed class RecentAction
    {
        [JsonPropertyName("label")] public string Label { get; set; }
        [JsonPropertyName("detail")] public string Detail { get; set; }
        [JsonPropertyName("state")] public string State { get; set; }
        [JsonPropertyName("at")] public long At { get; set; }
    }

    /// <summary>纯展示用的格式化逻辑，和窗口代码分开，便于后面改文案。</summary>
    public static class Format
    {
        public static string Money(double? v, string symbol)
        {
            if (v == null) return "—";
            return symbol + v.Value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        /// <summary>Plan 等值按 DSH 的同款四位小数展示；单轮金额常小于 ¥1，两位小数会抹掉差别。</summary>
        public static string PlanMoney(double? v, string symbol)
        {
            if (v == null) return "—";
            return symbol + v.Value.ToString("0.0000", CultureInfo.InvariantCulture);
        }

        public static string Clock(long epochMs)
        {
            if (epochMs <= 0) return "—";
            return DateTimeOffset.FromUnixTimeMilliseconds(epochMs).ToLocalTime().ToString("HH:mm");
        }

        /// <summary>中文状态名（收起态与展开态共用）。</summary>
        public static string StateText(AgentInfo a)
        {
            if (a == null) return "未连接";
            if (a.IsApproval) return "待审批";
            if (a.HasPending) return "待回答";
            switch (a.State)
            {
                case "running": return "运行中";
                case "idle": return "空闲";
                case "paused": return "已中断";
                default: return "未知";
            }
        }

        /// <summary>
        /// 收起态文案拆成"主文案 + 附带小字"两段：
        /// - 有任务在跑时：主 = 会话/任务名（按可用宽度截断），附 = "· 第 N 步（×N）"，让用户一眼看出是**哪个**任务在跑；
        /// - 审批：主 = "待你审批 · 会话/任务名"，附 = "· 工具名"；提问：主 = "待你回答 · 会话/任务名"，附 = "· 问题开头"。
        /// 宽度按胶囊实际宽度估算（中文按 1em、ASCII 按 0.56em），不依赖布局，避免每秒跳动。
        /// </summary>
        public static void CollapsedParts(StatusSnapshot s, AgentInfo focus, int runningCount,
            double collapsedWidth, double mainFont, double extraFont,
            out string main, out string extra)
        {
            CollapsedParts(s, focus, runningCount, collapsedWidth, mainFont, extraFont, 0, out main, out extra);
        }

        /// <summary>同上；petWidth 是右侧吉祥物占的宽度（显示眼睛时给文字让位）。</summary>
        public static void CollapsedParts(StatusSnapshot s, AgentInfo focus, int runningCount,
            double collapsedWidth, double mainFont, double extraFont, double petWidth,
            out string main, out string extra)
        {
            main = "";
            extra = "";
            // 去掉左侧状态点(15+8 间距)、左右内边距(12×2)，以及右侧吉祥物占位
            double contentWidth = Math.Max(60, collapsedWidth - 23 - 24 - Math.Max(0, petWidth));

            if (s == null || s.IsOffline) { main = Fit("桥接未启动", contentWidth, mainFont); return; }
            if (focus == null) { main = Fit("暂无会话", contentWidth, mainFont); return; }

            if (focus.IsApproval)
            {
                // 主文案带上会话/任务标题（否则只看到工具名，不知道是哪个任务在等审批）；
                // 右侧小字仍放工具名，需要看原因就展开面板。
                string tool = string.IsNullOrEmpty(focus.Pending.Tool) ? "" : focus.Pending.Tool;
                double approvalWidth = tool.Length > 0 ? Math.Max(46, contentWidth - 78 - 6) : contentWidth;
                main = Fit("待你审批 · " + AgentVisual.ShortTitle(focus), approvalWidth, mainFont);
                extra = tool.Length > 0 ? "· " + tool : "";
                return;
            }
            if (focus.HasPending)
            {
                // 提问：主文案是会话/任务标题，右侧小字给问题开头（完整问题在展开面板里）。
                string detail = Squash(focus.Pending.Detail);
                double questionWidth = detail.Length > 0 ? Math.Max(46, contentWidth - 78 - 6) : contentWidth;
                main = Fit("待你回答 · " + AgentVisual.ShortTitle(focus), questionWidth, mainFont);
                extra = detail.Length > 0 ? "· " + detail : "";
                return;
            }
            if (focus.IsIdle) { main = Fit("空闲", contentWidth, mainFont); return; }
            if (focus.IsPaused) { main = Fit("已中断", contentWidth, mainFont); return; }

            // 运行中：任务名 + 第几步（多任务时给个数）
            // 右侧是固定宽度槽（IslandWindow.rightSlot = 78），这里给任务名留出对应宽度，避免名字把步数挤出去
            string step = "· 第 " + focus.Step + " 步" + (runningCount > 1 ? " ×" + runningCount : "");
            double mainWidth = Math.Max(46, contentWidth - 78 - 6);
            main = Fit(AgentVisual.ShortTitle(focus), mainWidth, mainFont);
            extra = step;
        }

        /// <summary>按字号估算一段文本占的宽度（中文≈1em，ASCII≈0.56em），用于决定截断长度。</summary>
        public static double EstimateWidth(string text, double fontSize)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            double w = 0;
            foreach (char c in text)
            {
                if (c >= 0x2E80) w += fontSize;                  // CJK / 全角
                else if (c == ' ') w += fontSize * 0.30;
                else if (c < 0x80) w += fontSize * 0.56;         // 拉丁/数字
                else w += fontSize * 0.9;
            }
            return w;
        }

        /// <summary>按最大宽度截断，超出加省略号（按估算宽度，不触发布局测量）。</summary>
        public static string Fit(string text, double maxWidth, double fontSize)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (EstimateWidth(text, fontSize) <= maxWidth) return text;
            double w = 0;
            int i = 0;
            for (; i < text.Length; i++)
            {
                double cw = EstimateWidth(text[i].ToString(), fontSize);
                if (w + cw > maxWidth - fontSize * 0.9) break;    // 给省略号留位置
                w += cw;
            }
            if (i <= 0) i = 1;
            return text.Substring(0, i).TrimEnd() + "…";
        }

        /// <summary>收起态主文案：一行说清"现在在干什么"。</summary>
        public static string CollapsedText(StatusSnapshot s, AgentInfo focus)
        {
            if (s == null || s.IsOffline) return "桥接未启动";
            if (focus == null) return "暂无会话";
            if (focus.IsApproval) return "待你审批 · " + (string.IsNullOrEmpty(focus.Pending.Tool) ? "工具" : focus.Pending.Tool);
            if (focus.HasPending) return "待你回答";
            if (focus.IsIdle) return "空闲";
            if (focus.IsPaused) return "已中断";
            return "第 " + focus.Step + " 步 · 运行中";
        }

        /// <summary>当前动作的单行摘要（展开态第三行）。</summary>
        public static string CurrentLine(AgentInfo a)
        {
            if (a == null) return "";
            if (a.Pending != null)
            {
                string what = string.IsNullOrEmpty(a.Pending.Detail) ? (string.IsNullOrEmpty(a.Pending.Tool) ? "" : a.Pending.Tool) : a.Pending.Detail;
                return (a.IsApproval ? "待审批：" : "提问：") + Squash(what);
            }
            if (a.Current != null)
            {
                string label = string.IsNullOrEmpty(a.Current.Label) ? "" : a.Current.Label;
                return string.IsNullOrEmpty(a.Current.Detail) ? label : label + " · " + Squash(a.Current.Detail);
            }
            if (!string.IsNullOrEmpty(a.Title)) return a.Title;
            return "";
        }

        private static string Squash(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s.Replace("\r", " ").Replace("\n", " ").Trim();
            while (t.Contains("  ")) t = t.Replace("  ", " ");
            return t;
        }
    }
}
