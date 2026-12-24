using System;
using System.Collections.Generic;

namespace Island
{
    /// <summary>全屏隐藏名单里的一项。Path = exe 完整路径，Name = 显示名。</summary>
    internal sealed class FullscreenApp
    {
        public string Path { get; set; } = "";
        public string Name { get; set; } = "";
    }

    /// <summary>
    /// 可调参数（设置窗口改的就是这些）。同时作为 settings.json 里 "island" 节点的序列化载体。
    /// 所有值都是 DIP / 倍数，不随 DPI 变。
    /// </summary>
    internal sealed class IslandConfig
    {
        public double CollapsedWidth { get; set; } = 224;
        public double CollapsedHeight { get; set; } = 32;
        public double ExpandedWidth { get; set; } = 424;
        public double TopGap { get; set; } = 7;
        public double CornerExpanded { get; set; } = 26;
        public double FontScale { get; set; } = 1.0;
        public double AnimationScale { get; set; } = 1.0;
        public int MaxRows { get; set; } = 5;

        /// <summary>
        /// 面板（胶囊 / 展开面板内容）不透明度 0.5–1.0。
        /// 只写 `_pill.Opacity`，**不要**改成 `Window.Opacity`：那会把预渲染阴影一起淡掉，边缘发灰。
        /// </summary>
        public double PanelOpacity { get; set; } = 1.0;
        /// <summary>展开面板顶部 tab 图标尺寸（12–20 DIP）。槽宽按"图标 + 内边距"自动算，不再写死 32。</summary>
        public double TabIconSize { get; set; } = 14.0;
        /// <summary>运行中时底部那条流光（绿色细光效）。关掉省一点 CPU（透明分层窗口的特效按帧重绘）。</summary>
        public bool ActivityGlow { get; set; } = true;
        /// <summary>
        /// 默认页 id（progress / perf / shelf / wireless / messages）。
        /// 只是 `settings.last_page`"上次停留页"缺失/非法时的**兜底**，不改 last_page 的语义。
        /// </summary>
        public string DefaultPage { get; set; } = "progress";

        // ---------- 颜色（#AARRGGBB；空/非法值自动回退默认） ----------
        /// <summary>背景单色（"使用上下渐变"关闭时用这一支，胶囊/细线/展开面板同一层背景）。</summary>
        public string BgColor { get; set; } = "#FF050507";
        /// <summary>背景是否用 上端→下端 的竖向渐变；关闭则三处背景统一用 BgColor 单色。</summary>
        public bool BgGradient { get; set; } = true;
        /// <summary>胶囊背景渐变的上端颜色（胶囊 / 细线 / 展开面板共用这一层背景）。</summary>
        public string BgTop { get; set; } = "#FF07070A";
        /// <summary>胶囊背景渐变的下端颜色。</summary>
        public string BgBottom { get; set; } = "#FF000000";
        /// <summary>胶囊/面板 1px 描边颜色（含透明度）。</summary>
        public string Stroke { get; set; } = "#14FFFFFF";
        /// <summary>主文字颜色（任务名、面板标题等）。</summary>
        public string TextPrimary { get; set; } = "#FFF6F6F9";
        /// <summary>次要文字颜色（步骤数、说明文字等）。</summary>
        public string TextMeta { get; set; } = "#FFA6A6B0";

        // ---------- 收起形态：无任务时的"性能胶囊" ----------
        /// <summary>没有运行中/待确认任务时，收起态显示性能胶囊（CPU/GPU/内存）；关掉则显示文字胶囊。</summary>
        public bool IdleMinimal { get; set; } = true;

        // ---------- 任务完成动画 ----------
        /// <summary>任务结束（从"运行中/待确认"消失）时，收起态短暂显示"任务完成"提示。</summary>
        public bool CompletionFlash { get; set; } = true;

        // ---------- 启动动画 ----------
        /// <summary>
        /// 程序启动/重启时播一次"胶囊从屏幕中间弹开"，文字随后淡入，盯盯接着睁眼打招呼。
        /// 关掉则启动后直接是展开好的胶囊（旧行为）。
        /// </summary>
        public bool StartupAnimation { get; set; } = true;

        // ---------- 吉祥物（两只眼睛） ----------
        /// <summary>显示吉祥物：常驻胶囊右上角的一对眼睛，会看光标/眨眼/打瞌睡/播 12 组表情。</summary>
        public bool Mascot { get; set; } = true;

        // ---------- 置物架 / 剪贴板 ----------
        /// <summary>记录剪贴板历史（置物架页的「剪贴板」分栏）；关掉后不再监听系统剪贴板。</summary>
        public bool ClipboardHistory { get; set; } = true;

        // ---------- 微信消息提醒 ----------
        /// <summary>接收微信新消息提醒（收起胶囊弹提示条 + 「消息」页记录）。关闭后完全不再监听。</summary>
        public bool WeChatNotify { get; set; } = true;
        /// <summary>显示消息内容（会话名/发送人/正文）。关掉只显示"有新消息"，适合隐私场景。</summary>
        public bool WeChatShowContent { get; set; } = true;
        /// <summary>微信提示条停留秒数（也和「消息」页的点击打开无关，只影响收起态显示时长）。</summary>
        public double WeChatNoticeSeconds { get; set; } = 4.5;

        // ---------- 进度页 → DSH 会话 ----------
        /// <summary>
        /// DSH Web GUI 地址（例如浏览器里 `dsh web` 打开的那个地址），**默认空**。
        /// 只用于"点进度页一行时打开 DSH"：留空 = 只把会话 ID 复制到剪贴板，不打开任何窗口。
        /// 由 <see cref="IslandConfig.NormalizeHttpUrl"/> 校验（非法值一律回退空字符串）。
        /// </summary>
        public string DshBaseUrl { get; set; } = "";
        /// <summary>
        /// "按会话直达"的链接模板，**默认空**，含 `{base}` 与 `{session}` 两个占位符。
        /// 空 = 不认为 DSH 支持按会话直达 → 走兜底（复制会话 ID + 打开首页 + 提示）。
        /// 程序**不会猜**路由：模板只能由用户填，且必须含 `{session}`（见 <see cref="IslandConfig.NormalizeSessionTemplate"/>）。
        /// </summary>
        public string DshSessionUrlTemplate { get; set; } = "";

        // ---------- 面板交互 ----------
        /// <summary>
        /// 展开面板时鼠标滚轮也能切 tab（参考 Daozai navigate_page）：向下滚 = 下一页、向上滚 = 上一页，到头回绕。
        /// 页面内可滚动的内容（置物架轮播、剪贴板列表）优先吃掉滚轮，滚到头也不翻页；
        /// 只有内容不溢出时滚轮才用来切页。关掉则滚轮只作用于页面内列表。
        /// </summary>
        public bool WheelTabs { get; set; } = true;

        // ---------- 壳行为（不是外观，但同样要能记住） ----------
        /// <summary>检测到全屏应用（游戏/全屏视频/演示模式）时自动隐藏岛。</summary>
        public bool HideOnFullscreen { get; set; } = true;
        /// <summary>全屏隐藏成细线时，后台提问 / 需要审批 / 任务完成会临时弹出胶囊。</summary>
        public bool PeekOnEvents { get; set; } = true;
        /// <summary>弹出后停留秒数；过了这么久仍在全屏界面就缩回细线。</summary>
        public double PeekSeconds { get; set; } = 5;
        /// <summary>显示托盘图标（关掉后只能靠重启程序找回）。</summary>
        public bool TrayIcon { get; set; } = true;
        /// <summary>岛跟随光标所在显示器；false = 固定主屏。</summary>
        public bool FollowCursorScreen { get; set; } = false;

        /// <summary>
        /// 指定应用全屏时隐藏岛的名单（与 HideOnFullscreen 互不影响）。
        /// 存储格式沿用 Daozai 的 avoid_apps：[exe 完整路径, 显示名]，按路径忽略大小写匹配。
        /// </summary>
        public List<FullscreenApp> FullscreenApps { get; set; } = new List<FullscreenApp>();

        public const int MaxFullscreenApps = 30;

        /// <summary>面板页 id 白名单（和 PanelHost 注册的页面一致）：<see cref="DefaultPage"/> 只允许这几个值。</summary>
        public static readonly string[] PageIds = { "progress", "perf", "shelf", "wireless", "messages" };

        /// <summary>默认页的兜底值（DefaultPage 非法时回落到这里）。</summary>
        public const string FallbackPageId = "progress";

        public static IslandConfig Default() { return new IslandConfig(); }

        /// <summary>把越界的值夹回安全范围（手改 settings.json 时也不至于把界面搞崩）。</summary>
        public void Normalize()
        {
            CollapsedWidth = Clamp(CollapsedWidth, 150, 560);
            CollapsedHeight = Clamp(CollapsedHeight, 26, 80);
            ExpandedWidth = Clamp(ExpandedWidth, 340, 800);
            TopGap = Clamp(TopGap, 0, 24);
            CornerExpanded = Clamp(CornerExpanded, 10, 40);
            FontScale = Clamp(FontScale, 0.85, 1.35);
            AnimationScale = Clamp(AnimationScale, 0.5, 2.0);
            PeekSeconds = Clamp(PeekSeconds, 2, 15);
            WeChatNoticeSeconds = Clamp(WeChatNoticeSeconds, 3, 10);
            // 面板不透明度：0.5–1.0（下限 0.5 保证收起态文字仍然读得清）
            PanelOpacity = Clamp(PanelOpacity, 0.5, 1.0);
            // tab 图标尺寸：12–20（和 SettingsWindow 的滑块 min/max 是同一份范围，改就两处一起改）
            TabIconSize = Math.Round(Clamp(TabIconSize, 12, 20));
            if (MaxRows < 1) MaxRows = 1;
            if (MaxRows > 8) MaxRows = 8;
            // 默认页只接受白名单里的 id，缺失/非法都回落到 progress（last_page 的语义不受影响）
            if (string.IsNullOrWhiteSpace(DefaultPage) || Array.IndexOf(PageIds, DefaultPage.Trim()) < 0)
                DefaultPage = FallbackPageId;
            else DefaultPage = DefaultPage.Trim();
            // 展开宽度必须比收起宽度大，否则展开会变成"缩进去"
            if (ExpandedWidth < CollapsedWidth + 60) ExpandedWidth = CollapsedWidth + 60;
            BgColor = NormalizeHex(BgColor, "#FF050507");
            BgTop = NormalizeHex(BgTop, "#FF07070A");
            BgBottom = NormalizeHex(BgBottom, "#FF000000");
            Stroke = NormalizeHex(Stroke, "#14FFFFFF");
            TextPrimary = NormalizeHex(TextPrimary, "#FFF6F6F9");
            TextMeta = NormalizeHex(TextMeta, "#FFA6A6B0");

            // DSH 跳转：地址必须是 http(s) 绝对地址；模板必须含 {session} 且能拼成绝对地址。
            // 非法值统一清空（空 = 该能力关闭，界面走兜底），免得手改 settings.json 打开奇怪的东西。
            DshBaseUrl = NormalizeHttpUrl(DshBaseUrl);
            DshSessionUrlTemplate = NormalizeSessionTemplate(DshSessionUrlTemplate);

            // 全屏隐藏名单：去空、去重、限条数，显示名缺失时用文件名
            var clean = new List<FullscreenApp>();
            if (FullscreenApps != null)
            {
                foreach (var a in FullscreenApps)
                {
                    if (a == null || string.IsNullOrWhiteSpace(a.Path)) continue;
                    string p = a.Path.Trim();
                    if (clean.Exists(x => string.Equals(x.Path, p, StringComparison.OrdinalIgnoreCase))) continue;
                    clean.Add(new FullscreenApp
                    {
                        Path = p,
                        Name = string.IsNullOrWhiteSpace(a.Name) ? System.IO.Path.GetFileName(p) : a.Name.Trim()
                    });
                    if (clean.Count >= MaxFullscreenApps) break;
                }
            }
            FullscreenApps = clean;
        }

        /// <summary>颜色值统一成 #AARRGGBB；空、非法、长度不对都回退到默认色，避免手改 settings.json 把界面搞崩。</summary>
        public static string NormalizeHex(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            string s = value.Trim();
            if (s.Length > 0 && s[0] != '#') s = "#" + s;
            if (s.Length != 9) return fallback;
            for (int i = 1; i < 9; i++)
            {
                char c = s[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return fallback;
            }
            return "#" + s.Substring(1).ToUpperInvariant();
        }

        /// <summary>
        /// DSH Web GUI 地址：只接受 http / https 绝对地址；缺 scheme 时补 http://（方便手填 `127.0.0.1:3080`）。
        /// 非法、超长、非 http(s) 一律回退空字符串（= 不打开任何窗口，界面走"只复制会话 ID"的兜底）。
        /// 去掉结尾斜杠，拼模板时由模板自己决定路径分隔。
        /// </summary>
        public static string NormalizeHttpUrl(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string s = value.Trim();
            if (s.Length > 512) return "";
            if (s.IndexOf("://", StringComparison.Ordinal) < 0) s = "http://" + s;
            Uri uri;
            if (!Uri.TryCreate(s, UriKind.Absolute, out uri)) return "";
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "";
            if (string.IsNullOrEmpty(uri.Host)) return "";
            return uri.AbsoluteUri.TrimEnd('/');
        }

        /// <summary>
        /// 「按会话直达」的链接模板：必须是能拼成绝对 http(s) 地址、且含 `{session}` 的串。
        /// 不含 `{session}` 的模板没有任何意义（等于每次打开同一个地址），直接清空。
        /// 这里只做形状校验，真正拼装（含 URL 转义）在 <see cref="DshLauncher.BuildUrl"/>——那是全程序唯一拼装点。
        /// </summary>
        public static string NormalizeSessionTemplate(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string s = value.Trim();
            if (s.Length > 1024) return "";
            if (s.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0) return "";
            if (s.IndexOf("{session}", StringComparison.OrdinalIgnoreCase) < 0) return "";

            // 用固定探针试拼一次，只验证"能变成合法绝对地址"
            string probe = ReplaceToken(s, "{base}", "http://127.0.0.1:1");
            probe = ReplaceToken(probe, "{session}", "probe");
            if (probe.IndexOf("://", StringComparison.Ordinal) < 0) probe = "http://" + probe;
            Uri uri;
            if (!Uri.TryCreate(probe, UriKind.Absolute, out uri)) return "";
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "";
            if (string.IsNullOrEmpty(uri.Host)) return "";
            return s;
        }

        /// <summary>模板占位符替换（大小写不敏感，`{Base}` 也认）。</summary>
        public static string ReplaceToken(string text, string token, string value)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) return text;
            return text.Replace(token, value ?? "", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>把 #AARRGGBB 解析成 Color；非法时给 fallback（调用方一般传默认色）。</summary>
        public static System.Windows.Media.Color ParseHex(string value, System.Windows.Media.Color fallback)
        {
            string s = NormalizeHex(value, "");
            if (s.Length != 9) return fallback;
            try
            {
                uint v = Convert.ToUInt32(s.Substring(1), 16);
                return System.Windows.Media.Color.FromArgb((byte)((v >> 24) & 0xFF), (byte)((v >> 16) & 0xFF), (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF));
            }
            catch { return fallback; }
        }

        /// <summary>把 Color 转成 #AARRGGBB（设置窗口显示用）。</summary>
        public static string ToHex(System.Windows.Media.Color c)
        {
            return "#" + c.A.ToString("X2") + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        }

        private static double Clamp(double v, double min, double max)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return min;
            return v < min ? min : (v > max ? max : v);
        }
    }
}
