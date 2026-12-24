using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Island;

// 剪贴板历史（置物架的「剪贴板」分栏）回归测试。
// 直接引用真实应用程序集，测：
//   1) ClipboardStore 的满额淘汰、固定区、重载顺序、重复条目、PushVersion（数据层）；
//   2) ShelfPage.RefreshClipboard 在滚动到底部后收到新记录时，是否把最新一条滚进可见范围（界面层，STA 线程真实 WPF 控件，不显示窗口）。
// 用法：dotnet run --project tests/ClipboardStoreTests/ClipboardStoreTests.csproj -c Release
// 只使用临时 ISLAND_SETTINGS_DIR，不读写真实 settings.json。
internal static class Program
{
    private static string _dir;
    private static int _total;
    private static int _failures;

    private static void Check(string name, bool cond, string detail = "")
    {
        _total++;
        if (cond) Console.WriteLine("  ok   " + name);
        else
        {
            _failures++;
            Console.Error.WriteLine("  FAIL " + name + (detail.Length > 0 ? " — " + detail : ""));
        }
    }

    private static string[] Texts(ClipboardStore store)
    {
        var r = new string[store.Items.Count];
        for (int i = 0; i < r.Length; i++) r[i] = store.Items[i].Text;
        return r;
    }

    private static SettingsStore FreshSettings()
    {
        string path = Path.Combine(_dir, "settings.json");
        if (File.Exists(path)) File.Delete(path);
        return SettingsStore.Load();
    }

    [STAThread]
    private static int Main()
    {
        _dir = Path.Combine(Path.GetTempPath(), "island-clipboard-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("ISLAND_SETTINGS_DIR", _dir);
        try
        {
            StoreTests();
            UiTests();
        }
        catch (Exception ex)
        {
            _failures++;
            Console.Error.WriteLine("[ERR] " + ex);
        }
        finally
        {
            try { Directory.Delete(_dir, true); } catch { }
        }
        Console.WriteLine("clipboard tests: " + (_total - _failures) + " passed, " + _failures + " failed (" + _total + " checks)");
        return _failures == 0 ? 0 : 1;
    }

    // ===================== 数据层 =====================

    private static void StoreTests()
    {
        Console.WriteLine("[A] 无固定，连续复制 35 条：满 30 条后必须淘汰最旧的，保留最新");

        var store = new ClipboardStore(FreshSettings());
        for (int i = 1; i <= 35; i++) store.Push("copy-" + i.ToString("00"));
        var a = Texts(store);
        Check("未固定条数上限 30", a.Length == 30, "实际 " + a.Length);
        Check("最新一条 copy-35 在列表最前", a.Length > 0 && a[0] == "copy-35", a.Length > 0 ? a[0] : "<空>");
        Check("满 30 条后新增的 copy-31..copy-35 均保留", a.Contains("copy-31") && a.Contains("copy-32") && a.Contains("copy-33") && a.Contains("copy-34") && a.Contains("copy-35"));
        Check("最旧的 copy-01..copy-05 被淘汰", !a.Contains("copy-01") && !a.Contains("copy-02") && !a.Contains("copy-03") && !a.Contains("copy-04") && !a.Contains("copy-05"));
        var expected = Enumerable.Range(0, 30).Select(k => "copy-" + (35 - k).ToString("00")).ToArray();
        Check("顺序为新→旧 copy-35..copy-06", a.SequenceEqual(expected), string.Join(",", a));

        Console.WriteLine("[B] 从 settings.json 重载（模拟重启）后内容与顺序不变");
        var reloaded = new ClipboardStore(SettingsStore.Load());
        var b = Texts(reloaded);
        Check("重载后仍是 copy-35..copy-06 且顺序不变", b.SequenceEqual(a), string.Join(",", b));
        Check("磁盘 JSON 含新复制的内容", File.ReadAllText(Path.Combine(_dir, "settings.json")).Contains("copy-35"));

        Console.WriteLine("[C] 固定 2 条后继续复制：固定区在前，未固定仍只留最新 30");
        var cstore = new ClipboardStore(FreshSettings());
        for (int i = 1; i <= 35; i++) cstore.Push("copy-" + i.ToString("00"));
        cstore.TogglePin(0);   // copy-35
        cstore.TogglePin(1);   // copy-34
        for (int i = 1; i <= 5; i++) cstore.Push("new-" + i.ToString("00"));
        var c = Texts(cstore);
        Check("固定 2 条保留", cstore.PinnedCount == 2);
        Check("固定项排在最前", cstore.Items[0].Pinned && cstore.Items[1].Pinned && cstore.Items[0].Text == "copy-35" && cstore.Items[1].Text == "copy-34");
        Check("总数为 2 固定 + 30 未固定", cstore.Items.Count == 32, "实际 " + cstore.Items.Count);
        Check("新复制 new-01..new-05 都在最前区", cstore.Items[2].Text == "new-05" && c.Contains("new-01") && c.Contains("new-02") && c.Contains("new-03") && c.Contains("new-04"));
        Check("未固定区只淘汰最旧的 copy-06..copy-08，保留 copy-09", !c.Contains("copy-06") && !c.Contains("copy-07") && !c.Contains("copy-08") && c.Contains("copy-09"));

        Console.WriteLine("[D] 固定满 20 条 + 未固定满 30 条后再复制");
        var dstore = new ClipboardStore(FreshSettings());
        for (int i = 1; i <= 20; i++) dstore.Push("pin-" + i.ToString("00"));
        for (int i = 0; i < 20; i++) dstore.TogglePin(i);   // 前 i 条已固定，索引 i 是下一条未固定项
        Check("固定满 20 条", dstore.PinnedCount == 20, "实际 " + dstore.PinnedCount);
        for (int i = 1; i <= 30; i++) dstore.Push("r-" + i.ToString("00"));
        Check("总数 = 20 固定 + 30 未固定 = 50", dstore.Items.Count == 50, "实际 " + dstore.Items.Count);
        Check("固定满后不能再固定第 21 条", !dstore.TogglePin(20));
        for (int i = 31; i <= 35; i++) dstore.Push("r-" + i.ToString("00"));
        var d = Texts(dstore);
        int dp = dstore.Items.Count(x => x.Pinned);
        Check("固定仍为 20 条", dp == 20, "实际 " + dp);
        Check("总数仍为 50", dstore.Items.Count == 50, "实际 " + dstore.Items.Count);
        Check("最新未固定 r-35 在固定区之后的第一位", dstore.Items[20].Text == "r-35" && dstore.Items[21].Text == "r-34", dstore.Items[20].Text);
        Check("新增 r-31..r-35 保留，最旧 r-01..r-05 淘汰", d.Contains("r-31") && d.Contains("r-32") && d.Contains("r-33") && d.Contains("r-34") && d.Contains("r-35") && !d.Contains("r-01") && !d.Contains("r-05"));
        Check("固定区原样保留 pin-20..pin-01", dstore.Items[0].Text == "pin-20" && dstore.Items[19].Text == "pin-01" && dstore.Items[0].Pinned && dstore.Items[19].Pinned);

        Console.WriteLine("[E] 满额时再次复制已有条目：提到最前，不重复、不丢失");
        var estore = new ClipboardStore(FreshSettings());
        for (int i = 1; i <= 35; i++) estore.Push("copy-" + i.ToString("00"));
        int vBefore = estore.PushVersion;
        bool again = estore.Push("copy-10");
        var e = Texts(estore);
        Check("Push(copy-10) 返回 true", again);
        Check("PushVersion 递增", estore.PushVersion == vBefore + 1, vBefore + " -> " + estore.PushVersion);
        Check("copy-10 被提到最前，条数仍 30", e[0] == "copy-10" && e.Length == 30, e[0]);
        Check("没有重复条目", e.Count(x => x == "copy-10") == 1);
        Check("只是移动已有条目：其余 29 条原样保留，不淘汰最旧的 copy-06", e[1] == "copy-35" && e[29] == "copy-06" && e.Contains("copy-09"), string.Join(",", e));

        Console.WriteLine("[F] 复制与最前一条相同的文字：不重复记、PushVersion 不变");
        int v2 = estore.PushVersion;
        bool same = estore.Push(e[0]);
        Check("同一条不重复记录", !same && estore.PushVersion == v2 && estore.Items.Count == 30);
    }

    // ===================== 界面层（ShelfPage 真实 WPF 控件） =====================

    private sealed class UiFixture : IDisposable
    {
        private static readonly FieldInfo FirstField = typeof(ShelfPage).GetField("_clipFirst", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo RefreshMethod = typeof(ShelfPage).GetMethod("RefreshClipboard", BindingFlags.Instance | BindingFlags.NonPublic);

        public SettingsStore Settings;
        public ClipboardStore Clip;
        public ShelfPage Page;
        public UIElementCollection Rows;

        public UiFixture()
        {
            Settings = FreshSettings();
            Settings.ShelfTab = 1;   // 直接停在「剪贴板」分栏
            Clip = new ClipboardStore(Settings);
            var shelf = new ShelfStore(Settings);
            var ctx = new IslandContext { Settings = Settings, Clipboard = Clip, Shelf = shelf };
            Page = new ShelfPage();
            Page.Build(ctx);
            var stack = (StackPanel)typeof(ShelfPage).GetField("_clipList", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(Page);
            Rows = stack.Children;
        }

        public int First
        {
            get { return (int)FirstField.GetValue(Page); }
            set { FirstField.SetValue(Page, value); }
        }

        public void Refresh() { RefreshMethod.Invoke(Page, null); }

        public string RowText(int i)
        {
            if (i >= Rows.Count) return null;
            var grid = (Grid)((Border)Rows[i]).Child;
            foreach (UIElement el in grid.Children)
            {
                if (el is TextBlock tb && Grid.GetColumn(tb) == 1) return tb.Text;
            }
            return null;
        }

        public string Shown()
        {
            var parts = new List<string>();
            for (int i = 0; i < Rows.Count; i++) parts.Add(RowText(i));
            return string.Join(",", parts);
        }

        public void Push(string text) { Clip.Push(text); }
        public void Dispose() { Page.Dispose(); }
    }

    private static void UiTests()
    {
        Console.WriteLine("[UI-1] 满 30 条后滚到底部，再复制第 31 条：页面应滚回最新一条并显示它");
        {
            var f = new UiFixture();
            Check("初始空态：0 行", f.Rows.Count == 0, "实际 " + f.Rows.Count);
            for (int i = 1; i <= 30; i++) f.Push("c-" + i.ToString("00"));
            Check("30 条时首屏为 c-30..c-25", f.Rows.Count == 6 && f.First == 0 && f.Shown() == "c-30,c-29,c-28,c-27,c-26,c-25", f.Shown());
            f.First = 24; f.Refresh();
            Check("滚到底部显示 c-06..c-01", f.First == 24 && f.Shown() == "c-06,c-05,c-04,c-03,c-02,c-01", f.Shown());
            f.Push("c-31");
            Check("满额后仍为 30 条", f.Clip.Items.Count == 30, "实际 " + f.Clip.Items.Count);
            Check("新记录到达后滚动位置回到顶部", f.First == 0, "实际 _clipFirst=" + f.First);
            Check("首行显示新复制 c-31", f.RowText(0) == "c-31", f.RowText(0));
            Check("首屏为 c-31..c-26", f.Shown() == "c-31,c-30,c-29,c-28,c-27,c-26", f.Shown());
            f.Dispose();
        }

        Console.WriteLine("[UI-2] 满额且滚到底部时再次复制已有条目：提到最前并回到可见");
        {
            var f = new UiFixture();
            for (int i = 1; i <= 30; i++) f.Push("c-" + i.ToString("00"));
            f.First = 24; f.Refresh();
            f.Push("c-10");
            Check("c-10 提到首行并可见", f.Clip.Items.Count == 30 && f.First == 0 && f.RowText(0) == "c-10", "first=" + f.First + " row0=" + f.RowText(0));
            Check("其余条目保持新→旧顺序", f.RowText(1) == "c-30" && f.RowText(2) == "c-29");
            f.Dispose();
        }

        Console.WriteLine("[UI-3] 固定 20 条 + 未固定 30 条，滚到底部后复制新内容：应滚过固定区露出新记录");
        {
            var f = new UiFixture();
            for (int i = 1; i <= 20; i++) f.Push("p-" + i.ToString("00"));
            for (int i = 0; i < 20; i++) f.Clip.TogglePin(i);
            for (int i = 1; i <= 30; i++) f.Push("r-" + i.ToString("00"));
            Check("固定 20 + 未固定 30 = 50", f.Clip.Items.Count == 50, "实际 " + f.Clip.Items.Count);
            Check("复制后滚过固定区，最新未固定 r-30 可见", f.RowText(0) == "r-30", "first=" + f.First + " row0=" + f.RowText(0));
            f.First = 0; f.Refresh();
            Check("滚回顶部可看到固定项 p-20", f.RowText(0) == "p-20", f.RowText(0));
            f.First = 44; f.Refresh();
            Check("滚到底部显示 r-06..r-01", f.RowText(0) == "r-06", f.RowText(0));
            f.Push("r-31");
            Check("仍为 50 条", f.Clip.Items.Count == 50, "实际 " + f.Clip.Items.Count);
            Check("最新未固定 r-31 出现在可见首行", f.RowText(0) == "r-31", f.RowText(0));
            Check("可见 r-31..r-26", f.Shown() == "r-31,r-30,r-29,r-28,r-27,r-26", f.Shown());
            f.Dispose();
        }
    }
}
