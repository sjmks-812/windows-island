using System;
using System.Windows;
using System.Windows.Media;

namespace Island
{
    /// <summary>会话状态的展示层映射（颜色/短名/时长），窗口和页面共用。</summary>
    internal static class AgentVisual
    {
        public static Brush BrushFor(StatusSnapshot snapshot, AgentInfo agent)
        {
            if (snapshot != null && snapshot.IsOffline) return Theme.RedBrush;
            if (agent == null) return Theme.GreyBrush;
            // 审批请求保持琥珀色；AI 向用户提问用蓝色
            if (agent.HasPending) return agent.IsApproval ? Theme.AmberBrush : Theme.BlueBrush;
            switch (agent.State)
            {
                case "running": return Theme.GreenBrush;
                case "idle": return Theme.GreyBrush;
                case "paused": return Theme.RedBrush;
                default: return Theme.GreyBrush;
            }
        }

        public static Brush HaloFor(Brush state)
        {
            if (ReferenceEquals(state, Theme.BlueBrush)) return Theme.HaloBlue;
            if (ReferenceEquals(state, Theme.AmberBrush)) return Theme.HaloAmber;
            if (ReferenceEquals(state, Theme.RedBrush)) return Theme.HaloRed;
            if (ReferenceEquals(state, Theme.GreyBrush)) return Theme.HaloGrey;
            return Theme.HaloGreen;
        }

        public static Brush BorderFor(StatusSnapshot snapshot, AgentInfo focus)
        {
            if (snapshot != null && snapshot.IsOffline) return Theme.BorderRed;
            if (focus != null && focus.HasPending) return focus.IsApproval ? Theme.BorderAmber : Theme.BorderBlue;
            return Theme.StrokeBrush;
        }

        /// <summary>会话名：标题优先，其次工作区名，最后取路径末段。</summary>
        public static string ShortTitle(AgentInfo a)
        {
            if (a == null) return "未命名会话";
            if (!string.IsNullOrEmpty(a.Title)) return a.Title;
            if (!string.IsNullOrEmpty(a.WorkspaceName)) return a.WorkspaceName;
            if (!string.IsNullOrEmpty(a.Workspace))
            {
                var s = a.Workspace.TrimEnd('\\', '/');
                int i = s.LastIndexOfAny(new[] { '\\', '/' });
                return i >= 0 && i < s.Length - 1 ? s.Substring(i + 1) : s;
            }
            return "未命名会话";
        }

        public static string ShortModel(string model)
        {
            if (string.IsNullOrEmpty(model)) return "未知模型";
            string m = model.ToLowerInvariant();
            if (m.Contains("flash")) return "Flash";
            if (m.Contains("claude")) return "Claude";
            if (m.Contains("gpt")) return "GPT";
            if (m.Contains("gemini")) return "Gemini";
            if (m.Contains("pro")) return "Pro";
            return model.Length > 16 ? model.Substring(0, 16) : model;
        }

        /// <summary>把"已等待"转成人话：42s / 3分 / 1小时。</summary>
        public static string HumanAge(long sinceMs)
        {
            double sec = (DateTimeOffset.Now.ToUnixTimeMilliseconds() - sinceMs) / 1000.0;
            if (sec < 0) sec = 0;
            if (sec < 60) return Math.Round(sec) + "s";
            if (sec < 3600) return Math.Floor(sec / 60) + "分";
            return Math.Floor(sec / 3600) + "小时";
        }

        /// <summary>焦点会话：待确认 > 运行中 > 最近活动。快照为空时返回 null（细线/启动早期会走到）。</summary>
        public static AgentInfo PickFocus(StatusSnapshot s)
        {
            if (s == null || s.Agents == null || s.Agents.Count == 0) return null;
            foreach (var a in s.Agents) if (a.HasPending) return a;
            foreach (var a in s.Agents) if (a.IsRunning) return a;
            AgentInfo best = null;
            foreach (var a in s.Agents) if (best == null || a.LastEventAt > best.LastEventAt) best = a;
            return best;
        }

        /// <summary>排序：待确认 > 运行中 > 其它；同档按最近活动。</summary>
        public static int Compare(AgentInfo a, AgentInfo b)
        {
            int Rank(AgentInfo x)
            {
                if (x == null) return 9;
                if (x.HasPending) return 0;
                if (x.IsRunning) return 1;
                if (x.IsPaused) return 3;
                return 2;
            }
            int ra = Rank(a), rb = Rank(b);
            if (ra != rb) return ra - rb;
            long la = a != null ? a.LastEventAt : 0;
            long lb = b != null ? b.LastEventAt : 0;
            return lb.CompareTo(la);
        }
    }
}
