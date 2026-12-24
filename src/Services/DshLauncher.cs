using System;
using System.Diagnostics;
using System.Windows;

namespace Island
{
    /// <summary>
    /// 「点进度页一行 → 跳到 DSH 里对应会话」的唯一实现点。
    ///
    /// **全程序只有这里拼 URL**：页面/行只调 <see cref="Activate"/>，不许出现地址字面量，
    /// 也不许自己在别处拼串（见 `docs/features/progress-row-actions.md`）。
    ///
    /// 三段能力由配置决定（都在 settings.json 的 island 节点，**默认都是空**）：
    /// 1. <see cref="IslandConfig.DshSessionUrlTemplate"/> 有值 + <see cref="IslandConfig.DshBaseUrl"/> 有值
    ///    → 按模板打开该会话（真·直达）；
    /// 2. 只有地址 → 兜底：复制会话 ID + 打开 DSH 首页（**不猜路由**）；
    /// 3. 地址和模板都空 → 兜底：只复制会话 ID，不开任何窗口。
    ///
    /// 设计上刻意不"探测 DSH 在不在跑"：那要么阻塞 UI 线程做 TCP，要么加轮询定时器，
    /// 代价远大于收益；打开失败（ShellExecute 抛异常）同样降级成"复制会话 ID"，不会弹系统错误页。
    /// </summary>
    internal sealed class DshLauncher
    {
        /// <summary>
        /// 连点保护窗口：**同一个地址**在这段时间内只打开一次（连点不刷屏）。
        /// 按 URL 而不是全局时间去重：双击同一行 → 只开一个窗口；先后点两行（两个不同会话）→ 各开一个，
        /// 不会因为"前一下才过了 300ms"把用户真正想看的第二个会话吃掉。
        /// 兜底模式（没配直达模板）时所有行都指向同一个首页 → 等价于全局去重。
        /// </summary>
        private const int OpenGuardMs = 1500;

        private long _lastOpenAt;
        private string _lastUrl;
        private bool _guardLogged;

        /// <summary>
        /// 处理"点了某一行的会话"：打开 / 复制 / 兜底，返回一句给用户看的结果文案（会显示在行的 tooltip 上）。
        /// 内部吞掉所有异常——它跑在点击事件里，抛出去会冒到 WPF 未处理异常。
        /// </summary>
        public string Activate(string sessionId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sessionId))
                {
                    Log.Write("会话跳转：会话 ID 为空，无法定位");
                    return "这一行没有会话 ID，无法定位";
                }
                string id = sessionId.Trim();

                // 每次点击都重新读配置（设置窗口改完立刻生效，不需要重建面板）
                var cfg = Theme.Config;
                string baseUrl = IslandConfig.NormalizeHttpUrl(cfg.DshBaseUrl);
                string template = IslandConfig.NormalizeSessionTemplate(cfg.DshSessionUrlTemplate);
                string url = BuildUrl(baseUrl, template, id);      // ← 唯一拼装点

                if (url == null && string.IsNullOrEmpty(baseUrl))
                {
                    // 什么都没配：只复制，不开窗口
                    bool copied = CopySessionId(id);
                    Log.Write("会话跳转：未配置 DSH 地址，只复制会话 ID " + id + (copied ? "（成功）" : "（失败）"));
                    return copied ? "已复制会话 ID（还没在设置里填 DSH 地址）" : "复制会话 ID 失败";
                }

                bool needCopy = url == null;   // 没有直达模板 → 需要把 ID 交给用户手动贴
                bool copied2 = needCopy && CopySessionId(id);
                if (needCopy)
                    Log.Write("会话跳转：没有直达模板，复制会话 ID " + id + (copied2 ? "（成功）" : "（失败）") + "，准备打开 DSH 首页");

                string target = url ?? baseUrl;
                LaunchOutcome outcome = Launch(target);
                switch (outcome)
                {
                    case LaunchOutcome.Opened:
                        if (url != null)
                        {
                            Log.Write("会话跳转：打开 DSH 会话 " + url);
                            return "已在 DSH 打开这个会话";
                        }
                        Log.Write("会话跳转：打开 DSH 首页 " + baseUrl + "（未配置会话直达模板，已复制会话 ID）");
                        return (copied2 ? "已复制会话 ID，" : "") + "已打开 DSH 首页（不支持按会话直达）";

                    case LaunchOutcome.Guarded:
                        return "刚打开过这个会话，等 1.5 秒再点（连点只开一个窗口）";

                    default:
                        Log.Write("会话跳转：打开失败，降级为复制会话 ID（目标 " + target + "）");
                        bool copied3 = needCopy ? copied2 : CopySessionId(id);
                        return copied3 ? "打开 DSH 失败，已复制会话 ID" : "打开 DSH 失败";
                }
            }
            catch (Exception ex)
            {
                Log.Error("DshLauncher.Activate", ex);
                return "打开 DSH 失败";
            }
        }

        /// <summary>
        /// **全程序唯一**的 URL 拼装点。
        /// 返回 null = 当前配置不支持"按会话直达"（模板空/非法，或地址空）——调用方必须走兜底，
        /// 不允许在这里"猜一个路由"。
        /// </summary>
        internal static string BuildUrl(string baseUrl, string template, string sessionId)
        {
            if (string.IsNullOrEmpty(template) || string.IsNullOrWhiteSpace(sessionId)) return null;
            // 模板里有 {base} 就必须先有地址；不含 {base} 的模板（自己写了完整地址）可以单独用
            if (string.IsNullOrEmpty(baseUrl)
                && template.IndexOf("{base}", StringComparison.OrdinalIgnoreCase) >= 0) return null;

            string s = IslandConfig.ReplaceToken(template, "{base}", baseUrl ?? "");
            s = IslandConfig.ReplaceToken(s, "{session}", Uri.EscapeDataString(sessionId.Trim()));
            if (s.IndexOf("://", StringComparison.Ordinal) < 0) s = "http://" + s;

            Uri uri;
            if (!Uri.TryCreate(s, UriKind.Absolute, out uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
            return s;
        }

        /// <summary>
        /// 当前配置下"点一行会发生什么"，给 tooltip 用（不改任何状态）。
        /// </summary>
        public string DescribeMode()
        {
            var cfg = Theme.Config;
            string baseUrl = IslandConfig.NormalizeHttpUrl(cfg.DshBaseUrl);
            string template = IslandConfig.NormalizeSessionTemplate(cfg.DshSessionUrlTemplate);
            if (string.IsNullOrEmpty(baseUrl)) return "左键：复制会话 ID（设置里还没填 DSH 地址）";
            if (string.IsNullOrEmpty(template)) return "左键：复制会话 ID 并打开 DSH 首页（未配置直达模板）";
            return "左键：在 DSH 打开这个会话";
        }

        private enum LaunchOutcome
        {
            Opened,
            Guarded,
            Failed
        }

        /// <summary>
        /// 打开一个已经校验过的 http(s) 地址（默认浏览器）。
        /// 连点保护只管"打开窗口"这一件事：900ms 内的第二次点击不再开新窗口。
        /// </summary>
        private LaunchOutcome Launch(string url)
        {
            if (string.IsNullOrEmpty(url)) return LaunchOutcome.Failed;

            long now = Environment.TickCount64;
            bool sameAsLast = _lastUrl != null && string.Equals(_lastUrl, url, StringComparison.Ordinal);
            if (sameAsLast && _lastOpenAt != 0 && now - _lastOpenAt < OpenGuardMs)
            {
                if (!_guardLogged)
                {
                    _guardLogged = true;
                    Log.Write("会话跳转：连点保护，同一地址 " + OpenGuardMs + "ms 内不重复打开（距上次 "
                        + (now - _lastOpenAt) + "ms）");
                }
                return LaunchOutcome.Guarded;
            }
            _guardLogged = false;
            _lastOpenAt = now;
            _lastUrl = url;

            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                return LaunchOutcome.Opened;
            }
            catch (Exception ex)
            {
                // 没有浏览器 / 地址打不开 → 不弹系统错误页，调用方降级成复制
                Log.Error("会话跳转.打开 " + url, ex);
                return LaunchOutcome.Failed;
            }
        }

        /// <summary>
        /// 复制会话 ID。带 <see cref="ClipboardStore.InternalCopyFormat"/> 标记：
        /// 剪贴板历史不会把这条记进去（和"点剪贴板历史再复制"同一套标记）。
        /// **只放剪贴板，不落盘**——session_id 不进 settings.json。
        /// </summary>
        private static bool CopySessionId(string id)
        {
            try
            {
                var data = new DataObject();
                data.SetData(DataFormats.UnicodeText, id);
                data.SetData(ClipboardStore.InternalCopyFormat, "1");
                Clipboard.SetDataObject(data, true);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("会话跳转.复制会话 ID", ex);
                return false;
            }
        }
    }
}
