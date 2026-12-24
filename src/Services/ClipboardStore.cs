using System;
using System.Collections.Generic;
using System.Windows;

namespace Island
{
    /// <summary>
    /// 剪贴板历史（置物架的「剪贴板」分栏）：最近复制的文字，可再复制、固定、删除。
    /// 对齐 Daozai 语义：只记文字；同一条只留一条（再次复制 = 提到最前）；未固定最多 30 条、固定最多 20 条；
    /// 固定条目在"清空"时保留。历史明文保存在本机 settings.json。
    /// </summary>
    internal sealed class ClipboardStore
    {
        public const int MaxRecent = 30;
        public const int MaxPinned = 20;
        /// <summary>单条上限：大段日志/整份文件内容不记（也避免 settings.json 膨胀）。</summary>
        public const int MaxChars = 4000;

        /// <summary>自己复制历史条目时塞进剪贴板的标记格式：监听器看到它就跳过，不会把同一条又记一遍。</summary>
        public const string InternalCopyFormat = "WindowsIsland.ClipboardHistoryCopy";

        internal sealed class Item
        {
            public string Text;
            public string At;
            public bool Pinned;
        }

        private readonly SettingsStore _settings;
        private readonly List<Item> _items = new List<Item>();
        private int _pushVersion;

        public ClipboardStore(SettingsStore settings)
        {
            _settings = settings;
            Load();
        }

        public IReadOnlyList<Item> Items { get { return _items; } }
        public int PinnedCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _items.Count; i++) if (_items[i].Pinned) n++;
                return n;
            }
        }
        public int RecentCount { get { return _items.Count - PinnedCount; } }

        /// <summary>
        /// 每次有新文字成功入历史（新复制，或把已有条目重新提到最前）就 +1。
        /// 页面用它判断"有新记录"，不能靠 Items.Count：未固定满 30 条后新记录会顶掉最旧一条，条数不再增长。
        /// </summary>
        public int PushVersion { get { return _pushVersion; } }

        public event Action Changed;

        /// <summary>直接读设置里的开关：设置窗口/页面按钮改的都是同一个字段，不做两份状态。</summary>
        public bool Enabled
        {
            get { return Theme.Config == null || Theme.Config.ClipboardHistory; }
            set
            {
                if (Theme.Config == null || Theme.Config.ClipboardHistory == value) return;
                Theme.Config.ClipboardHistory = value;
                _settings.Island = Theme.Config;
                _settings.Save();
                Fire();
            }
        }

        private void Load()
        {
            if (_settings.Clipboard == null) _settings.Clipboard = new ClipboardData();
            var rows = _settings.Clipboard.Items;
            if (rows == null) return;
            foreach (var r in rows)
            {
                if (r == null || string.IsNullOrEmpty(r.Text)) continue;
                _items.Add(new Item { Text = r.Text, At = r.At ?? "", Pinned = r.Pinned });
            }
            // 固定条目前置（持久化时已经这么排；这里兜底手改 json 的情况）。
            // 用稳定分组而不是 List.Sort：后者不稳定，会把同组内"新 → 旧"的顺序打乱
            // （30 条历史重载后变成 35, 08, 09, …, 34, 07, 06）。
            var ordered = new List<Item>(_items.Count);
            for (int i = 0; i < _items.Count; i++) if (_items[i].Pinned) ordered.Add(_items[i]);
            for (int i = 0; i < _items.Count; i++) if (!_items[i].Pinned) ordered.Add(_items[i]);
            _items.Clear();
            _items.AddRange(ordered);
        }

        /// <summary>从设置里重新读一遍（导入配置后用），并通知页面重画。</summary>
        public void Reload()
        {
            _items.Clear();
            Load();
            Fire();
        }

        /// <summary>监听器收到新文字时调用。返回是否真的记了一条。</summary>
        public bool Push(string text)
        {
            if (!Enabled) return false;
            if (string.IsNullOrEmpty(text)) return false;
            if (text.Trim().Length == 0) return false;
            if (text.Length > MaxChars) return false;

            bool pinned = false;
            int existing = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                if (string.Equals(_items[i].Text, text, StringComparison.Ordinal))
                {
                    if (i == 0) return false;          // 和最新一条一样：不重复记
                    pinned = _items[i].Pinned;
                    existing = i;
                    break;
                }
            }

            var item = new Item { Text = text, At = DateTime.Now.ToString("HH:mm"), Pinned = pinned };
            if (existing >= 0) _items.RemoveAt(existing);

            // 插到"固定区"之后、最近区之前
            int insertAt = 0;
            while (insertAt < _items.Count && _items[insertAt].Pinned) insertAt++;
            _items.Insert(insertAt, item);
            Trim();
            _pushVersion++;
            Save();
            Fire();
            return true;
        }

        /// <summary>把历史条目再放回剪贴板（带标记，监听器不会重复记录）。</summary>
        public bool Copy(int index)
        {
            if (index < 0 || index >= _items.Count) return false;
            try
            {
                var data = new DataObject();
                data.SetData(DataFormats.UnicodeText, _items[index].Text);
                data.SetData(InternalCopyFormat, "1");
                Clipboard.SetDataObject(data, true);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("ClipboardStore.Copy", ex);
                return false;
            }
        }

        public void Remove(int index)
        {
            if (index < 0 || index >= _items.Count) return;
            _items.RemoveAt(index);
            Save();
            Fire();
        }

        public bool TogglePin(int index)
        {
            if (index < 0 || index >= _items.Count) return false;
            var item = _items[index];
            if (!item.Pinned && PinnedCount >= MaxPinned) return false;
            item.Pinned = !item.Pinned;
            // 重新排序：固定在前
            _items.RemoveAt(index);
            int insertAt = 0;
            while (insertAt < _items.Count && _items[insertAt].Pinned) insertAt++;
            if (item.Pinned) _items.Insert(insertAt, item);
            else _items.Add(item);
            Save();
            Fire();
            return true;
        }

        /// <summary>只清未固定的条目（固定的按设计保留）。</summary>
        public void ClearRecent()
        {
            int removed = _items.RemoveAll(i => !i.Pinned);
            if (removed == 0) return;
            Save();
            Fire();
        }

        /// <summary>
        /// 只保留最新的 MaxRecent 条未固定记录（固定项不占名额）。
        /// 列表顺序是固定区在前、未固定区按"新 → 旧"排列，所以必须**从头**数未固定条目：
        /// 超出上限的是尾部那些更旧的。旧实现从尾部往前数并 RemoveAt(i)，会把刚插入的最前面一条
        /// 当成第 31 条删掉——历史满 30 条后，新复制的文字就再也进不了历史了。
        /// </summary>
        private void Trim()
        {
            int recent = 0;
            for (int i = 0; i < _items.Count; )
            {
                if (_items[i].Pinned) { i++; continue; }
                recent++;
                if (recent > MaxRecent) _items.RemoveAt(i);   // 更旧的未固定项；后面的条目左移，i 不前进
                else i++;
            }
        }

        private void Save()
        {
            try
            {
                var rows = new List<ClipItemData>(_items.Count);
                foreach (var i in _items)
                    rows.Add(new ClipItemData { Text = i.Text, At = i.At, Pinned = i.Pinned });
                _settings.Clipboard = new ClipboardData { Items = rows };
                _settings.Save();
            }
            catch (Exception ex) { Log.Error("ClipboardStore.Save", ex); }
        }

        private void Fire()
        {
            var h = Changed;
            if (h != null)
            {
                try { h(); } catch (Exception ex) { Log.Error("ClipboardStore.Changed", ex); }
            }
        }

        /// <summary>列表里的一行预览：换行与连续空白压成一个空格（Daozai 的 preview 同款）。</summary>
        public static string Preview(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new System.Text.StringBuilder(text.Length);
            bool space = false;
            foreach (char ch in text)
            {
                if (char.IsWhiteSpace(ch)) { space = true; continue; }
                if (space && sb.Length > 0) sb.Append(' ');
                space = false;
                sb.Append(ch);
            }
            return sb.ToString();
        }
    }
}
