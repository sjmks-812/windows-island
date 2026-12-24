using System;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Island
{
    /// <summary>
    /// 性能采样调度中心：全程序共享**一个** PerfSampler + 1 秒定时器，避免页面和收起胶囊各开一套
    /// PDH/DXGI（第一次枚举 GPU 引擎实例要 1–3 秒，开两套纯浪费）。
    ///
    /// 消费者：
    /// - 展开后的"系统性能"页（全量：CPU/内存/GPU/磁盘/网络/进程排行）；
    /// - 收起后的"性能胶囊"（轻量：CPU/内存/GPU）。
    ///
    /// 两者任一可见才采样；都不可见立刻停。消费者切换/全部隐藏时重置差值基线并作废在飞结果。
    /// 采样始终在后台线程，结果通过 <see cref="Updated"/> 回到 UI 线程。
    /// </summary>
    internal sealed class PerfHub : IDisposable
    {
        private readonly Dispatcher _ui;
        private readonly PerfSampler _sampler = new PerfSampler();
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _warmup;

        private bool _pageVisible;
        private bool _capsuleVisible;
        private bool _sampling;
        private bool _warmupUsed;
        private int _generation;
        private bool _disposed;

        public PerfHub()
        {
            _ui = Dispatcher.CurrentDispatcher;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => QueueSample();
            _warmup = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _warmup.Tick += (s, e) =>
            {
                _warmup.Stop();
                QueueSample();
            };

            // 启动就把 PDH/DXGI 预热掉（首次 GPU 计数器 1–3 秒），别等用户展开或断任务时才付钱。
            Task.Run(() =>
            {
                try { _sampler.Prewarm(); }
                catch (Exception ex) { Log.Error("PerfHub.Prewarm", ex); }
            });
        }

        /// <summary>新采样（UI 线程回调）。页面/胶囊各自渲染。</summary>
        public event Action<PerfSample> Updated;

        /// <summary>最近一帧（可能已经过期；页面/胶囊刚显示时可以先拿它垫一下）。</summary>
        public PerfSample Last { get; private set; }

        /// <summary>当前是否有消费者（页面或胶囊）。</summary>
        public bool Active { get { return _pageVisible || _capsuleVisible; } }

        public void SetPageVisible(bool visible)
        {
            if (_pageVisible == visible) return;
            _pageVisible = visible;
            OnConsumersChanged();
        }

        public void SetCapsuleVisible(bool visible)
        {
            if (_capsuleVisible == visible) return;
            _capsuleVisible = visible;
            OnConsumersChanged();
        }

        private void OnConsumersChanged()
        {
            if (_disposed) return;
            _generation++;
            _warmup.Stop();
            _warmupUsed = false;
            if (!Active)
            {
                _timer.Stop();
                return;
            }
            _sampler.RequestReset();
            // 性能页要"看着实时"→1 秒；收起胶囊没必要那么勤，2 秒一帧省软件合成重绘。
            _timer.Interval = _pageVisible ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(2);
            _timer.Start();
            QueueSample();
        }

        private void QueueSample()
        {
            if (_disposed || !Active || _sampling) return;
            _sampling = true;
            int gen = _generation;
            bool full = _pageVisible;
            Task.Run(() =>
            {
                PerfSample sample = null;
                try
                {
                    sample = _sampler.Sample(full);
                    if (full) PrefetchIcons(sample);
                }
                catch (Exception ex)
                {
                    Log.Error("PerfHub.Sample", ex);
                }

                try
                {
                    _ui.BeginInvoke(new Action(() =>
                    {
                        _sampling = false;
                        if (_disposed) return;
                        if (gen != _generation)
                        {
                            // 消费者/模式已经变了：丢掉这帧，立刻补一帧新模式的（否则要空等 1 秒）
                            if (Active) QueueSample();
                            return;
                        }
                        if (sample != null)
                        {
                            Last = sample;
                            Updated?.Invoke(sample);
                        }
                        // 第一帧 CPU 还没有差值：400ms 后补一帧，别让页面/胶囊空 1 秒。
                        if (sample != null && !sample.Ready && !_warmupUsed && Active)
                        {
                            _warmupUsed = true;
                            _warmup.Stop();
                            _warmup.Start();
                        }
                    }), DispatcherPriority.Background);
                }
                catch
                {
                    _sampling = false;
                }
            });
        }

        /// <summary>在采样线程里把进程图标抽好（GDI + 冻结位图），避免 UI 线程第一次画榜单时卡一下。</summary>
        private static void PrefetchIcons(PerfSample s)
        {
            if (s == null) return;
            if (s.CpuTop != null)
            {
                for (int i = 0; i < s.CpuTop.Length; i++)
                {
                    var u = s.CpuTop[i];
                    if (u != null) ProcIcons.Get(u.Name, u.Path);
                }
            }
            if (s.MemTop != null)
            {
                for (int i = 0; i < s.MemTop.Length; i++)
                {
                    var u = s.MemTop[i];
                    if (u != null) ProcIcons.Get(u.Name, u.Path);
                }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _timer.Stop();
            _warmup.Stop();
            _sampler.Dispose();
        }
    }
}
