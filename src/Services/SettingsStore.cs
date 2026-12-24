using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Island
{
    /// <summary>轻量设置：只存"下次启动要恢复"的东西，写到 %LOCALAPPDATA%\WindowsIsland\settings.json。</summary>
    internal sealed class SettingsStore
    {
        [JsonPropertyName("last_page")] public string LastPage { get; set; } = "progress";
        [JsonPropertyName("schema")] public int Schema { get; set; } = 5;
        /// <summary>可调外观参数（设置窗口改的就是这里）。</summary>
        [JsonPropertyName("island")] public IslandConfig Island { get; set; } = IslandConfig.Default();

        /// <summary>
        /// 岛在屏幕上的位置（相对偏移，多屏按屏记住）。**不属于** <see cref="IslandConfig"/>：
        /// 它不是外观参数，也不参与「恢复默认」（恢复默认不该把岛拽回顶部）。
        /// 默认 0,0 = 目标屏顶部居中，也就是加这个功能之前的行为。
        /// </summary>
        [JsonPropertyName("position")] public IslandPosition Position { get; set; } = new IslandPosition();

        /// <summary>置物架最后停留的分栏（0 = 文件，1 = 剪贴板）。</summary>
        [JsonPropertyName("shelf_tab")] public int ShelfTab { get; set; }
        /// <summary>置物架里的文件路径（只存路径，不复制文件）。</summary>
        [JsonPropertyName("shelf")] public ShelfData Shelf { get; set; } = new ShelfData();
        /// <summary>剪贴板历史（只存文字，明文保存在本机）。</summary>
        [JsonPropertyName("clipboard")] public ClipboardData Clipboard { get; set; } = new ClipboardData();

        private static string _resolvedPath;

        /// <summary>
        /// 优先 %LOCALAPPDATA%\WindowsIsland；不可写时退回 exe 同目录。
        /// 解析一次后缓存，避免反复抛异常。
        /// </summary>
        private static string FilePath
        {
            get
            {
                if (_resolvedPath != null) return _resolvedPath;

                // 仅调试/自动化：把设置目录指到临时路径，避免污染用户配置（正式运行不要设）
                string overrideDir = Environment.GetEnvironmentVariable("ISLAND_SETTINGS_DIR");
                if (!string.IsNullOrWhiteSpace(overrideDir))
                {
                    try
                    {
                        Directory.CreateDirectory(overrideDir);
                        _resolvedPath = Path.Combine(overrideDir, "settings.json");
                        return _resolvedPath;
                    }
                    catch
                    {
                        // 目录不可用就完全走原逻辑，行为与未设置时一致
                    }
                }

                try
                {
                    string dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "WindowsIsland");
                    Directory.CreateDirectory(dir);
                    string probe = Path.Combine(dir, "settings.json");
                    if (!File.Exists(probe)) File.WriteAllText(probe, "{}", new UTF8Encoding(false));
                    _resolvedPath = probe;
                    return _resolvedPath;
                }
                catch
                {
                    _resolvedPath = Path.Combine(AppContext.BaseDirectory, "settings.json");
                    return _resolvedPath;
                }
            }
        }

        /// <summary>设置文件绝对路径（关于页显示 / "打开设置目录"用；解析规则同 <see cref="FilePath"/>）。</summary>
        public static string SettingsPath { get { return FilePath; } }

        public static SettingsStore Load()        {
            try
            {
                if (!File.Exists(FilePath)) return new SettingsStore();
                var json = File.ReadAllText(FilePath, Encoding.UTF8);
                var s = JsonSerializer.Deserialize<SettingsStore>(json);
                if (s == null) s = new SettingsStore();
                if (string.IsNullOrEmpty(s.LastPage)) s.LastPage = "progress";
                if (s.Island == null) s.Island = IslandConfig.Default();
                if (s.Shelf == null) s.Shelf = new ShelfData();
                if (s.Shelf.Items == null) s.Shelf.Items = new System.Collections.Generic.List<string>();
                if (s.Clipboard == null) s.Clipboard = new ClipboardData();
                if (s.Clipboard.Items == null) s.Clipboard.Items = new System.Collections.Generic.List<ClipItemData>();
                if (s.ShelfTab < 0 || s.ShelfTab > 1) s.ShelfTab = 0;
                // 位置：老配置没有这个节点 → 顶部居中（偏移 0）；坏值（NaN/超大）归零，别让手改的文件把岛丢出屏幕
                if (s.Position == null) s.Position = new IslandPosition();
                s.Position.Normalize();
                // 迁移：旧默认色是半透明（F8/FA，壁纸透上来显得发灰），历史上也出现过把描边/文字色写坏的旧配置。
                // 升级时把这 5 个颜色重置成新默认（不透明近黑）；自愈：schema 落后，或颜色仍是那批旧默认值，都重置成新默认。
                if (s.Schema < 5 || LooksLikeBrokenColors(s.Island))
                {
                    var colorDefaults = IslandConfig.Default();
                    s.Island.BgTop = colorDefaults.BgTop;
                    s.Island.BgBottom = colorDefaults.BgBottom;
                    s.Island.Stroke = colorDefaults.Stroke;
                    s.Island.TextPrimary = colorDefaults.TextPrimary;
                    s.Island.TextMeta = colorDefaults.TextMeta;
                    s.Schema = 5;
                }
                s.Island.Normalize();
                return s;
            }
            catch (Exception ex)
            {
                Log.Error("Settings.Load", ex);
                return new SettingsStore();
            }
        }

        public void Save()
        {
            try
            {
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log.Error("Settings.Save", ex);
            }
        }

        /// <summary>
        /// 判断颜色是不是需要迁移的旧默认值：旧默认用半透明 F8/FA（亮壁纸上显灰），
        /// 历史版本也写出过描边被填成背景色的配置。命中就整体重置成新默认。
        /// </summary>
        private static bool LooksLikeBrokenColors(IslandConfig c)
        {
            if (c == null) return true;
            string bgT = (c.BgTop ?? "").ToUpperInvariant();
            string bgB = (c.BgBottom ?? "").ToUpperInvariant();
            string st = (c.Stroke ?? "").ToUpperInvariant();
            if (bgT == "#F8111114" || bgB == "#F8111114") return true;
            if (bgT == "#FA08080A" || bgB == "#FA08080A") return true;
            if (st == "#F8111114" || st == "#FA08080A") return true;
            return false;
        }
    }
}
