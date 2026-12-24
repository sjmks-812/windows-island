using System;
using System.Collections.Generic;

namespace Island
{
    /// <summary>
    /// 微信消息历史（只在内存里，最多 <see cref="MaxItems"/> 条，不落盘——聊天内容不写 settings.json）。
    /// 页面通过 <see cref="Changed"/> 事件重画，不做轮询（和置物架/剪贴板同一套模式）。
    /// </summary>
    internal sealed class WeChatStore
    {
        public const int MaxItems = 50;

        private readonly List<WeChatMessage> _items = new List<WeChatMessage>(MaxItems + 4);

        /// <summary>内容变化（新增/升级/清空/已读）。</summary>
        public event Action Changed;

        public IList<WeChatMessage> Items { get { return _items; } }

        public int UnreadCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _items.Count; i++) if (_items[i].Unread) n++;
                return n;
            }
        }

        /// <summary>最近一条（没有则 null）。</summary>
        public WeChatMessage Newest { get { return _items.Count > 0 ? _items[0] : null; } }

        /// <summary>
        /// 插入一条新消息（新的在最前）。同一会话 + 同样文案在 3 秒内重复到达时不再追加，
        /// 只把时间往现在挪一下（闪烁与弹窗两条信号经常同一时刻各来一次）。
        /// </summary>
        public WeChatMessage Add(WeChatMessage message)
        {
            if (message == null) return null;
            if (string.IsNullOrEmpty(message.Id)) message.Id = Guid.NewGuid().ToString("N");

            for (int i = 0; i < Math.Min(_items.Count, 3); i++)
            {
                WeChatMessage old = _items[i];
                if (old.Source == message.Source && string.Equals(old.Id, message.Id, StringComparison.Ordinal)) return old;
                bool sameText = string.Equals(old.Chat, message.Chat, StringComparison.Ordinal)
                    && string.Equals(old.Sender, message.Sender, StringComparison.Ordinal)
                    && string.Equals(old.Text, message.Text, StringComparison.Ordinal);
                if (sameText && (message.At - old.At).TotalSeconds < 3 && old.HasContent == message.HasContent)
                {
                    old.At = message.At;
                    Notify();
                    return old;
                }
            }

            _items.Insert(0, message);
            while (_items.Count > MaxItems) _items.RemoveAt(_items.Count - 1);
            Notify();
            return message;
        }

        /// <summary>
        /// 把"只有提示、没有内容"的最近一条补上内容（例如先收到任务栏闪烁，几秒后通知中心里读到同一条 toast）。
        /// 成功返回 true；没有可升级的条目返回 false。
        /// </summary>
        public bool TryUpgradeRecent(WeChatMessage content, double withinSeconds)
        {
            if (content == null || !content.HasContent) return false;
            WeChatMessage newest = Newest;
            if (newest == null || newest.HasContent) return false;
            if ((content.At - newest.At).TotalSeconds > withinSeconds) return false;

            newest.Chat = content.Chat;
            newest.Sender = content.Sender;
            newest.Text = content.Text;
            newest.Source = content.Source;
            if (content.At > newest.At) newest.At = content.At;
            Notify();
            return true;
        }

        /// <summary>状态被外部改过（例如点了某一行把它标为已读）后，通知界面重画。</summary>
        public void Touch() { Notify(); }

        public void MarkAllRead()
        {
            bool any = false;
            for (int i = 0; i < _items.Count; i++)
            {
                if (!_items[i].Unread) continue;
                _items[i].Unread = false;
                any = true;
            }
            if (any) Notify();
        }

        public void Clear()
        {
            if (_items.Count == 0) return;
            _items.Clear();
            Notify();
        }

        private void Notify()
        {
            Action handler = Changed;
            if (handler != null) { try { handler(); } catch (Exception ex) { Log.Error("WeChatStore.Changed", ex); } }
        }
    }
}
