using System;

namespace Island
{
    /// <summary>一次微信消息事件是从哪条通道发现的（用于日志与去重优先级）。</summary>
    internal enum WeChatSignalSource
    {
        /// <summary>任务栏闪烁（HSHELL_FLASH）：最通用，只有"有新消息"。</summary>
        Flash = 0,
        /// <summary>微信自己的通知弹窗（mmui/Qt 窗口）出现。</summary>
        Window = 1,
        /// <summary>Windows 通知中心里的 toast（"手机连接"转发手机微信时才有内容）。</summary>
        Toast = 2
    }

    /// <summary>
    /// 一条微信消息（可能只有"有新消息"，也可能带会话名/发送人/正文）。
    /// 消息历史只放内存，不落盘（聊天内容不写 settings.json）。
    /// </summary>
    internal sealed class WeChatMessage
    {
        public string Id = "";
        /// <summary>会话名（群名/好友名）；没有内容来源时为空。</summary>
        public string Chat = "";
        /// <summary>发送人；单聊时通常等于会话名。</summary>
        public string Sender = "";
        /// <summary>正文摘要（单行）。</summary>
        public string Text = "";
        public DateTime At = DateTime.Now;
        public WeChatSignalSource Source = WeChatSignalSource.Flash;
        /// <summary>是否还没被用户看过（点过/打开过消息页就清掉）。</summary>
        public bool Unread = true;

        public bool HasContent
        {
            get { return !string.IsNullOrWhiteSpace(Chat) || !string.IsNullOrWhiteSpace(Text); }
        }

        /// <summary>提示条主行：有内容 → "微信 · 会话名"，否则 "微信 · 有新消息"。</summary>
        public string Title
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Chat)) return "微信 · " + Chat.Trim();
                return "微信 · 有新消息";
            }
        }

        /// <summary>提示条副行：优先"发送人：正文"，否则退到"点击打开微信"。</summary>
        public string Detail
        {
            get
            {
                string text = (Text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                string sender = (Sender ?? "").Trim();
                if (sender.Length > 0 && text.Length > 0) return sender + "：" + text;
                if (text.Length > 0) return text;
                if (sender.Length > 0) return sender;
                return "点击打开微信";
            }
        }

        /// <summary>正文（只取正文，不带发送人前缀）：消息页第二行用。</summary>
        public string Body
        {
            get
            {
                string text = (Text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                if (text.Length > 0) return text;
                return HasContent ? "" : "有新消息（未读取内容）";
            }
        }

        /// <summary>消息页里显示的"会话 · 发送人"。</summary>
        public string ConversationLabel
        {
            get
            {
                string chat = (Chat ?? "").Trim();
                string sender = (Sender ?? "").Trim();
                if (chat.Length > 0 && sender.Length > 0 && !string.Equals(chat, sender, StringComparison.Ordinal))
                    return chat + " · " + sender;
                if (chat.Length > 0) return chat;
                if (sender.Length > 0) return sender;
                return "微信";
            }
        }
    }
}
