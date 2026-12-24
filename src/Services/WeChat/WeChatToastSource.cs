using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Island
{
    /// <summary>
    /// Windows 通知中心（<c>wpndatabase.db</c>）里的微信 toast：**只读**本机文件，不联网、不改微信数据。
    ///
    /// 为什么要它：Windows 版微信 4.x 是自绘 UI（Qt/mmui），不写通知中心，所以直接读微信拿不到"谁发的、说了什么"。
    /// 但手机端微信的通知经「手机连接（Phone Link）」转发到电脑时，会以 toast 形式进通知中心——
    /// 那时这里就能读到 会话名 / 发送人 / 正文，用来给"有新消息"补内容。
    ///
    /// 读法：把 db + -wal + -shm 复制到临时目录（共享读打开），再用系统自带的 <c>winsqlite3.dll</c>
    /// 做只读查询（不引 NuGet、不改 TFM）。任何一步失败都**静默降级**，不影响闪烁/弹窗两路信号。
    /// </summary>
    internal sealed class WeChatToastSource
    {
        private const int SqliteOk = 0;
        private const int SqliteRow = 100;
        private const int SQLITE_OPEN_READWRITE = 0x00000002;
        private const int SQLITE_OPEN_READONLY = 0x00000001;

        private static readonly Regex TextNode = new Regex(@"<text[^>]*>(.*?)</text>", RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex SenderSplit = new Regex(@"^\s*([^:：]{1,40})\s*[:：]\s*(.*)$", RegexOptions.Singleline | RegexOptions.Compiled);

        private readonly string _sourceDb;
        private readonly string _tempDir;

        private long _lastArrival;      // FILETIME 计数；0 = 还没建基线
        private bool _baselineDone;
        private bool _unavailable;
        private DateTime _lastErrorAt = DateTime.MinValue;
        private DateTime _nextPollAt = DateTime.MinValue;

        public WeChatToastSource()
        {
            _sourceDb = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Notifications", "wpndatabase.db");
            _tempDir = ResolveTempDir();
            DumpAll = Environment.GetEnvironmentVariable("ISLAND_DEBUG_WECHAT") == "toast";
        }

        /// <summary>
        /// 快照目录：优先 LocalAppData（和设置同处），不可写时退到系统临时目录。
        /// 受限环境里 LocalAppData 可能不可写，不能因此让内容源整个失效。
        /// </summary>
        private static string ResolveTempDir()
        {
            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowsIsland", "wpn"),
                Path.Combine(Path.GetTempPath(), "WindowsIsland-wpn")
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    Directory.CreateDirectory(candidates[i]);
                    return candidates[i];
                }
                catch { }
            }
            return null;
        }

        /// <summary>调试：把通知中心里所有 toast 都打出来（诊断用）。</summary>
        public bool DumpAll { get; private set; }

        public bool Available { get { return !_unavailable; } }

        /// <summary>轮询是否有新的微信 toast。内部 3 秒节流；出错返回空表。</summary>
        public List<WeChatMessage> Poll()
        {
            var result = new List<WeChatMessage>();
            if (_unavailable) return result;
            if (DateTime.Now < _nextPollAt) return result;
            _nextPollAt = DateTime.Now.AddSeconds(3);

            string snapshot = null;
            try
            {
                if (!File.Exists(_sourceDb)) { MarkUnavailable("通知库不存在"); return result; }
                snapshot = Snapshot();
                if (snapshot == null) return result;

                QueryNew(snapshot, result);
                return result;
            }
            catch (Exception ex)
            {
                LogThrottled("微信通知源读取失败：" + ex.Message);
                return result;
            }
            finally
            {
                if (!string.IsNullOrEmpty(snapshot))
                {
                    try { File.Delete(snapshot); } catch { }
                }
            }
        }

        /// <summary>把数据库三件套复制到临时目录（系统会同时写 WAL，必须一起复制）。</summary>
        private string Snapshot()
        {
            if (string.IsNullOrEmpty(_tempDir)) { MarkUnavailable("没有可写临时目录"); return null; }
            Directory.CreateDirectory(_tempDir);
            string target = Path.Combine(_tempDir, "wpndatabase.db");

            CopyShared(_sourceDb, target);
            CopyShared(_sourceDb + "-wal", target + "-wal");
            CopyShared(_sourceDb + "-shm", target + "-shm");
            return target;
        }

        private static void CopyShared(string source, string target)
        {
            if (!File.Exists(source)) return;
            using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
            {
                src.CopyTo(dst);
            }
        }

        private void QueryNew(string dbPath, List<WeChatMessage> result)
        {
            IntPtr db = IntPtr.Zero;
            IntPtr stmt = IntPtr.Zero;
            try
            {
                if (sqlite3_open_v2(dbPath, out db, SQLITE_OPEN_READWRITE, IntPtr.Zero) != SqliteOk)
                {
                    MarkUnavailable("winsqlite3 打不开通知库");
                    return;
                }

                // 首次只建基线：把当前最大 ArrivalTime 记下来，不把历史通知当成新消息
                if (!_baselineDone)
                {
                    _lastArrival = QueryMaxArrival(db);
                    _baselineDone = true;
                    if (DumpAll) { Log.Write("微信通知源：基线 arrival=" + _lastArrival); DumpRecentSample(db); }
                    return;
                }

                const string sql =
                    "select n.ArrivalTime, n.Payload, h.PrimaryId from Notification n " +
                    "left join NotificationHandler h on h.RecordId = n.HandlerId " +
                    "where n.Type = 'toast' and n.ArrivalTime > ?1 order by n.ArrivalTime limit 20";

                if (sqlite3_prepare_v2(db, sql, -1, out stmt, IntPtr.Zero) != SqliteOk) { MarkUnavailable("准备查询失败"); return; }
                sqlite3_bind_int64(stmt, 1, _lastArrival);

                long maxArrival = _lastArrival;
                int rc;
                while ((rc = sqlite3_step(stmt)) == SqliteRow)
                {
                    long arrival = sqlite3_column_int64(stmt, 0);
                    if (arrival > maxArrival) maxArrival = arrival;

                    string payload = ColumnText(stmt, 1);
                    string handler = ColumnText(stmt, 2);
                    if (string.IsNullOrEmpty(payload)) continue;

                    WeChatMessage msg = ParseToast(payload, handler);
                    if (msg != null) result.Add(msg);
                }

                _lastArrival = maxArrival;
            }
            catch (Exception ex)
            {
                LogThrottled("微信通知源查询异常：" + ex.Message);
            }
            finally
            {
                if (stmt != IntPtr.Zero) { try { sqlite3_finalize(stmt); } catch { } }
                if (db != IntPtr.Zero) { try { sqlite3_close(db); } catch { } }
            }
        }

        /// <summary>调试：把最近几条 toast 的解析结果打出来（证明 winsqlite3 + XML 解析通路可用）。</summary>
        private void DumpRecentSample(IntPtr db)
        {
            IntPtr stmt = IntPtr.Zero;
            try
            {
                const string sql =
                    "select n.Payload, h.PrimaryId from Notification n " +
                    "left join NotificationHandler h on h.RecordId = n.HandlerId " +
                    "where n.Type = 'toast' order by n.ArrivalTime desc limit 5";
                if (sqlite3_prepare_v2(db, sql, -1, out stmt, IntPtr.Zero) != SqliteOk) return;
                int rows = 0;
                while (sqlite3_step(stmt) == SqliteRow && rows < 5)
                {
                    rows++;
                    WeChatMessage msg = ParseToast(ColumnText(stmt, 0), ColumnText(stmt, 1));
                    if (msg != null) Log.Write("微信通知源：样例命中 会话=" + msg.Chat + " 正文=" + msg.Text);
                }
                Log.Write("微信通知源：样例解析完成，共 " + rows + " 条 toast");
            }
            catch (Exception ex) { Log.Error("WeChatToastSource.DumpRecentSample", ex); }
            finally { if (stmt != IntPtr.Zero) { try { sqlite3_finalize(stmt); } catch { } } }
        }

        private long QueryMaxArrival(IntPtr db)
        {
            IntPtr stmt = IntPtr.Zero;
            try
            {
                if (sqlite3_prepare_v2(db, "select max(ArrivalTime) from Notification where Type='toast'", -1, out stmt, IntPtr.Zero) != SqliteOk)
                    return 0;
                if (sqlite3_step(stmt) == SqliteRow) return sqlite3_column_int64(stmt, 0);
                return 0;
            }
            finally
            {
                if (stmt != IntPtr.Zero) { try { sqlite3_finalize(stmt); } catch { } }
            }
        }

        /// <summary>从 toast XML 里取文本节点：[0]=应用名，[1]=会话，[2]="发送人 : 正文"。</summary>
        private WeChatMessage ParseToast(string payload, string handlerId)
        {
            var texts = new List<string>();
            foreach (Match m in TextNode.Matches(payload))
            {
                string raw = m.Groups[1].Value;
                texts.Add(Unescape(raw).Trim());
            }

            string app = texts.Count > 0 ? texts[0] : "";
            string handler = handlerId ?? "";
            bool isWeChat = app.IndexOf("微信", StringComparison.Ordinal) >= 0
                || app.IndexOf("WeChat", StringComparison.OrdinalIgnoreCase) >= 0
                || handler.IndexOf("weixin", StringComparison.OrdinalIgnoreCase) >= 0
                || handler.IndexOf("wechat", StringComparison.OrdinalIgnoreCase) >= 0;

            if (DumpAll)
                Log.Write("toast 解析：app=" + app + " handler=" + handler + " texts=" + string.Join(" | ", texts));

            if (!isWeChat) return null;
            if (texts.Count < 2) return null;

            string chat = texts.Count > 1 ? texts[1] : "";
            string body = texts.Count > 2 ? texts[2] : "";

            // 正文常见形态 "张伟 : 这个版本的接口文档..."；拆成发送人 + 正文
            string sender = "";
            string text = body;
            Match m2 = SenderSplit.Match(body ?? "");
            if (m2.Success)
            {
                sender = m2.Groups[1].Value.Trim();
                text = m2.Groups[2].Value.Trim();
            }

            // 手机连接转发的通知：text[1] 可能就是发送人、text[2] 是正文
            if (sender.Length == 0 && chat.Length > 0 && text.Length > 0 && texts.Count == 3)
                sender = chat;

            return new WeChatMessage
            {
                Id = "toast:" + Guid.NewGuid().ToString("N"),
                Chat = chat,
                Sender = sender,
                Text = text,
                At = DateTime.Now,
                Source = WeChatSignalSource.Toast
            };
        }

        private static string Unescape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"")
                    .Replace("&apos;", "'").Replace("&amp;", "&");
        }

        private static string ColumnText(IntPtr stmt, int index)
        {
            IntPtr ptr = sqlite3_column_text(stmt, index);
            if (ptr == IntPtr.Zero) return "";
            int bytes = sqlite3_column_bytes(stmt, index);
            if (bytes <= 0) return "";
            byte[] buffer = new byte[bytes];
            Marshal.Copy(ptr, buffer, 0, bytes);
            return Encoding.UTF8.GetString(buffer);
        }

        private void MarkUnavailable(string reason)
        {
            _unavailable = true;
            Log.Write("微信通知源不可用（" + reason + "），内容增强关闭；闪烁/弹窗两路仍然工作");
        }

        private void LogThrottled(string message)
        {
            if (DateTime.Now - _lastErrorAt < TimeSpan.FromSeconds(60)) return;
            _lastErrorAt = DateTime.Now;
            Log.Write(message);
        }

        // ---------------- winsqlite3（系统自带，Win10 1809+） ----------------

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out IntPtr db, int flags, IntPtr vfs);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out IntPtr stmt, IntPtr tail);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern long sqlite3_column_int64(IntPtr stmt, int index);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr stmt, int index);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_bytes(IntPtr stmt, int index);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr db);
    }
}
