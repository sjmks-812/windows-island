using System;
using System.Collections.Generic;
using System.IO;

namespace Island
{
    /// <summary>
    /// 置物架（文件中转）的数据：一串路径 + 变更通知 + "正在拖文件进来"的临时状态。
    /// 页面只读 <see cref="Items"/>、订阅 <see cref="Changed"/> 重画；增删都走这里并即时落盘。
    /// </summary>
    internal sealed class ShelfStore
    {
        /// <summary>最多记住多少个路径（纯粹为了防止手滑拖进一整屏文件把界面撑爆）。</summary>
        private const int MaxItems = 40;

        private readonly SettingsStore _settings;
        private readonly List<string> _items;
        private bool _dragActive;

        public ShelfStore(SettingsStore settings)
        {
            _settings = settings;
            if (_settings.Shelf == null) _settings.Shelf = new ShelfData();
            if (_settings.Shelf.Items == null) _settings.Shelf.Items = new List<string>();
            _items = _settings.Shelf.Items;
            // 去掉手改 json 留下的空串/重复项
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                string p = _items[i];
                if (string.IsNullOrWhiteSpace(p) || !seen.Add(p)) _items.RemoveAt(i);
            }
        }

        public IReadOnlyList<string> Items { get { return _items; } }

        /// <summary>拖拽文件悬停在岛上：页面据此显示"松手放进置物架"的虚线遮罩。</summary>
        public bool DragActive { get { return _dragActive; } }

        /// <summary>
        /// 正在从置物架把文件"拖出"（我们自己是 OLE 拖放源）。
        /// 壳的 DragEnter/DragOver/Drop 看到它为 true 就必须忽略——否则文件拖过自己家窗口会被当成"拖入"。
        /// 纯运行时状态，不落盘。
        /// </summary>
        public bool DragOutActive { get; set; }

        public event Action Changed;

        private void Fire()
        {
            var h = Changed;
            if (h != null)
            {
                try { h(); } catch (Exception ex) { Log.Error("ShelfStore.Changed", ex); }
            }
        }

        public void SetDragActive(bool active)
        {
            if (_dragActive == active) return;
            _dragActive = active;
            Fire();
        }

        /// <summary>返回真正新增的条数（重复的会跳过，和 Daozai 一样"该文件已在置物架中"）。</summary>
        public int AddPaths(IEnumerable<string> paths)
        {
            if (paths == null) return 0;
            int added = 0;
            foreach (var raw in paths)
            {
                string p = Normalize(raw);
                if (p == null) continue;
                if (IndexOf(p) >= 0) continue;
                if (_items.Count >= MaxItems) break;
                _items.Add(p);
                added++;
            }
            if (added > 0)
            {
                Save();
                Fire();
            }
            return added;
        }

        public void Remove(string path)
        {
            int i = IndexOf(path);
            if (i < 0) return;
            _items.RemoveAt(i);
            Save();
            Fire();
        }

        public void Clear()
        {
            if (_items.Count == 0) return;
            _items.Clear();
            Save();
            Fire();
        }

        /// <summary>
        /// 从设置里重新读一遍（导入配置后用）。会触发 Changed，页面/壳跟着刷新。
        /// 注意 _items 本身就是 settings.shelf.items 那个 List 实例，所以要先快照再清空。
        /// </summary>
        public void Reload()
        {
            if (_settings.Shelf == null) _settings.Shelf = new ShelfData();
            if (_settings.Shelf.Items == null) _settings.Shelf.Items = new List<string>();
            var source = new List<string>(_settings.Shelf.Items);
            _items.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in source)
            {
                string p = Normalize(raw);
                if (p == null || !seen.Add(p)) continue;
                _items.Add(p);
                if (_items.Count >= MaxItems) break;
            }
            Fire();
        }

        /// <summary>去掉拖拽时常见的尾随反斜杠，尽量转成绝对路径；空/非法路径返回 null。</summary>
        public static string Normalize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string p = raw.Trim().Trim('"');
            if (p.Length == 0) return null;
            try
            {
                if (!Path.IsPathRooted(p)) p = Path.GetFullPath(p);
            }
            catch { /* 保持原样，打不开时页面会标"已丢失" */ }
            return p;
        }

        public int IndexOf(string path)
        {
            if (path == null) return -1;
            for (int i = 0; i < _items.Count; i++)
                if (string.Equals(_items[i], path, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private void Save()
        {
            try
            {
                _settings.Shelf = new ShelfData { Items = new List<string>(_items) };
                _settings.Save();
            }
            catch (Exception ex) { Log.Error("ShelfStore.Save", ex); }
        }
    }
}
