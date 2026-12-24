using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Island
{
    /// <summary>
    /// 桥接 /status 地址解析：默认 http://127.0.0.1:8787/status；
    /// 可用环境变量 ISLAND_BRIDGE_URL 覆盖（演示时把 mock 桥接放到别的端口，或接远程本机桥接）。
    /// 只接受 http/https 绝对地址，非法值回退默认。
    /// </summary>
    internal static class BridgeEndpoint
    {
        public const string DefaultStatusUrl = "http://127.0.0.1:8787/status";

        public static bool IsOverridden
        {
            get { return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ISLAND_BRIDGE_URL")); }
        }

        public static string Resolve()
        {
            string raw = Environment.GetEnvironmentVariable("ISLAND_BRIDGE_URL");
            if (string.IsNullOrWhiteSpace(raw)) return DefaultStatusUrl;
            raw = raw.Trim();
            Uri uri;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out uri)) return DefaultStatusUrl;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return DefaultStatusUrl;
            return uri.AbsoluteUri;
        }
    }

    /// <summary>1 秒轮询本地桥接 GET /status；展开面板时立即 Poke 一次，避免看到上一秒的旧状态。</summary>
    public sealed class BridgeClient : IDisposable
    {
        private readonly HttpClient _http;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly string _url;
        private readonly Action<StatusSnapshot> _onSnapshot;
        private readonly string _mock;
        private int _poking;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString
        };

        public BridgeClient(string url, int intervalMs, Action<StatusSnapshot> onSnapshot)
        {
            _url = url;
            IntervalMs = intervalMs;
            _onSnapshot = onSnapshot;
            // 测试用：ISLAND_MOCK=<json 路径> 时不走 HTTP，直接读本地文件（造各种状态截图用）
            _mock = Environment.GetEnvironmentVariable("ISLAND_MOCK");
            _http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(Math.Max(800, intervalMs * 2)) };
            _http.DefaultRequestHeaders.ConnectionClose = false;
        }

        public int IntervalMs { get; set; }

        public void Start()
        {
            Task.Run(() => LoopAsync(_cts.Token));
        }

        /// <summary>
        /// 立刻拉一次（不等下一个轮询周期）。用于"悬停展开"这种要马上看到最新任务列表的时刻，
        /// 否则会先拿上一秒的快照渲染，出现"刚展开有 2 个任务、随即变 1 个"的闪动。
        /// 同一时刻只允许一个 poke 在飞。
        /// </summary>
        public void Poke()
        {
            if (Interlocked.Exchange(ref _poking, 1) == 1) return;
            Task.Run(async () =>
            {
                try { _onSnapshot(await ReadSnapshotAsync().ConfigureAwait(false)); }
                finally { Interlocked.Exchange(ref _poking, 0); }
            });
        }

        private async Task<StatusSnapshot> ReadSnapshotAsync()
        {
            try
            {
                string body;
                if (!string.IsNullOrEmpty(_mock))
                {
                    using (var stream = new System.IO.FileStream(_mock, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
                    using (var reader = new System.IO.StreamReader(stream, System.Text.Encoding.UTF8))
                        body = await reader.ReadToEndAsync().ConfigureAwait(false);
                }
                else
                {
                    body = await _http.GetStringAsync(_url).ConfigureAwait(false);
                }
                var snapshot = JsonSerializer.Deserialize<StatusSnapshot>(body, JsonOptions);
                return snapshot ?? StatusSnapshot.Offline("空响应");
            }
            catch (Exception ex)
            {
                return StatusSnapshot.Offline(ex is TaskCanceledException ? "请求超时" : ex.Message);
            }
        }

        private async Task LoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var snapshot = await ReadSnapshotAsync().ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;

                _onSnapshot(snapshot);
                // 离线时放慢重试，避免刷日志/白耗 CPU
                int wait = snapshot.IsOffline ? Math.Max(2000, IntervalMs * 2) : IntervalMs;
                try { await Task.Delay(wait, ct).ConfigureAwait(false); }
                catch (TaskCanceledException) { return; }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _http.Dispose();
            _cts.Dispose();
        }
    }
}
