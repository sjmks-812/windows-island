using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Island
{
    /// <summary>
    /// 无线设备轮询调度：后台线程枚举「蓝牙设备 + 电量」，UI 线程只负责拿快照渲染。
    ///
    /// 设计原则（和 <see cref="PerfHub"/> 一致，别在这里开第二套）：
    /// - **按需启停**：只有无线设备页可见才轮询，页面一关就停表，空闲零开销；
    /// - **后台线程**：bthprops / SetupAPI 都是阻塞调用，绝不能在 UI 线程跑；
    /// - **失败不炸**：枚举失败保留上一帧并记日志，页面不会闪成空列表；
    /// - **单飞**：上一轮没回来不排队下一轮（蓝牙服务偶尔会阻塞几百毫秒）。
    ///
    /// 采样间隔 4 秒：电量是慢变量，Windows 自己也是几十秒才刷新一次；
    /// 4 秒足够"插上耳机就看得到"，又不会让蓝牙服务反复枚举。
    /// </summary>
    internal sealed class WirelessHub : IDisposable
    {
        /// <summary>页面可见时的轮询间隔（毫秒）。</summary>
        public const int PollIntervalMs = 4000;

        /// <summary>调试：ISLAND_WIRELESS_INTERVAL_MS 覆盖轮询间隔（量 CPU / 压测用，正式运行不设）。</summary>
        private static int ResolveIntervalMs()
        {
            try
            {
                string raw = Environment.GetEnvironmentVariable("ISLAND_WIRELESS_INTERVAL_MS");
                int ms;
                if (!string.IsNullOrEmpty(raw) && int.TryParse(raw, out ms) && ms >= 1000 && ms <= 300000) return ms;
            }
            catch { }
            return PollIntervalMs;
        }

        private readonly Dispatcher _ui;
        private readonly DispatcherTimer _timer;
        private readonly List<IWirelessBatterySource> _sources;
        private bool _visible;
        private bool _capsuleVisible;
        private bool _polling;
        private bool _disposed;
        private int _generation;

        public WirelessHub()
        {
            _ui = Dispatcher.CurrentDispatcher;
            // 来源按顺序试，先成功的说了算（目前只有系统属性这一条；
            // 二期加 GATT / HID 时插到前面即可，页面和调度都不用改）。
            _sources = new List<IWirelessBatterySource>
            {
                new WindowsDeviceBatterySource(),
            };

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ResolveIntervalMs()) };
            _timer.Tick += (s, e) => Poll();
        }

        /// <summary>新快照（UI 线程回调）。</summary>
        public event Action<WirelessSnapshot> Updated;

        /// <summary>最近一帧；页面刚显示时先用它垫一下，避免白屏。</summary>
        public WirelessSnapshot Last { get; private set; } = WirelessSnapshot.Empty;

        public bool Active { get { return _visible || _capsuleVisible; } }

        /// <summary>页面可见性变化：true 立刻补一帧，false 停表。</summary>
        public void SetPageVisible(bool visible)
        {
            if (_disposed || _visible == visible) return;
            _visible = visible;
            OnConsumersChanged();
        }

        /// <summary>
        /// 收起胶囊要不要显示设备电量。收起态也显示时同样需要轮询（否则岛上的数字永远是旧的）。
        /// </summary>
        public void SetCapsuleVisible(bool visible)
        {
            if (_disposed || _capsuleVisible == visible) return;
            _capsuleVisible = visible;
            OnConsumersChanged();
        }

        private void OnConsumersChanged()
        {
            if (_disposed) return;
            _generation++;
            if (!Active)
            {
                _timer.Stop();
                Log.Write("无线设备：停止轮询");
                return;
            }
            _timer.Start();
            Log.Write("无线设备：开始轮询");
            Poll();
        }

        /// <summary>手动立刻刷新一次（页面切进来 / 用户点刷新）。</summary>
        public void RefreshNow()
        {
            if (_disposed || !Active) return;
            Poll();
        }

        private void Poll()
        {
            if (_disposed || !Active || _polling) return;
            _polling = true;
            int gen = _generation;

            Task.Run(() =>
            {
                WirelessSnapshot snapshot = null;
                try
                {
                    snapshot = BuildSnapshot();
                }
                catch (Exception ex)
                {
                    Log.Error("WirelessHub.Poll", ex);
                }

                try
                {
                    _ui.BeginInvoke(new Action(() =>
                    {
                        _polling = false;
                        if (_disposed) return;
                        if (gen != _generation)
                        {
                            // 页面在这轮期间被关掉/重开：丢掉这帧，重新可见的那次会自己补
                            if (Active) Poll();
                            return;
                        }
                        if (snapshot == null) return;
                        Last = snapshot;
                        Updated?.Invoke(snapshot);
                    }), DispatcherPriority.Background);
                }
                catch
                {
                    _polling = false;
                }
            });
        }

        private WirelessSnapshot BuildSnapshot()
        {
            // 调试：ISLAND_DEBUG_WIRELESS=fake|empty|noradio 直接给假数据，
            // 用来在没有对应硬件时验视觉（正式运行不要设）。
            if (DebugMode.Length > 0)
            {
                var fake = BuildDebugSnapshot(DebugMode);
                if (fake != null) return fake;
            }

            var snapshot = new WirelessSnapshot { TakenAt = DateTime.Now };

            bool hasRadio;
            try { hasRadio = WirelessNative.HasRadio(); }
            catch (Exception ex) { Log.Error("WirelessHub.HasRadio", ex); hasRadio = true; }
            snapshot.RadioPresent = hasRadio;
            if (!hasRadio) return snapshot;

            var raws = WirelessNative.EnumeratePairedDevices();
            if (raws.Count == 0) return snapshot;

            DateTime now = DateTime.Now;

            // 先把设备对象建出来（电量稍后填）：来源要按 MAC 匹配，得先知道有哪些 MAC
            var devices = new List<WirelessDevice>(raws.Count);
            for (int i = 0; i < raws.Count; i++)
            {
                NativeBtDevice raw = raws[i];
                devices.Add(new WirelessDevice
                {
                    Id = "bt:" + raw.Mac.Replace("-", ""),
                    Name = string.IsNullOrWhiteSpace(raw.Name) ? "未知设备" : raw.Name.Trim(),
                    Mac = raw.Mac,
                    ClassOfDevice = raw.ClassOfDevice,
                    Kind = WirelessNative.Classify(raw.ClassOfDevice),
                    Connected = raw.Connected,
                    Remembered = raw.Remembered,
                    BatteryPercent = -1,
                    BatteryFrom = WirelessBatteryFrom.None,
                    BatteryObservedAt = DateTime.MinValue,
                });
            }

            // 各来源先做批量准备（系统属性一次读完；将来的 GATT 来源在这里建立连接）
            for (int i = 0; i < _sources.Count; i++)
            {
                try { _sources[i].BeginPoll(devices); }
                catch (Exception ex) { Log.Error("WirelessHub.BeginPoll:" + _sources[i].From, ex); }
            }

            for (int i = 0; i < devices.Count; i++)
            {
                var device = devices[i];
                for (int s = 0; s < _sources.Count; s++)
                {
                    int percent;
                    bool ok;
                    try { ok = _sources[s].TryRead(device, out percent); }
                    catch (Exception ex) { Log.Error("WirelessHub.TryRead:" + _sources[s].From, ex); ok = false; percent = -1; }
                    if (!ok) continue;
                    device.BatteryPercent = percent;
                    device.BatteryFrom = _sources[s].From;
                    device.BatteryObservedAt = now;
                    break;
                }
            }

            devices.Sort(WirelessDevice.Compare);
            snapshot.Devices = devices;
            return snapshot;
        }

        public void Dispose()
        {
            _disposed = true;
            _timer.Stop();
            _visible = false;
        }

        // ===================== 调试假数据 =====================

        /// <summary>ISLAND_DEBUG_WIRELESS 的值（空 = 关）。只用于截图/验收，正式运行不设。</summary>
        private static readonly string DebugMode = ReadDebugMode();

        private static string ReadDebugMode()
        {
            try
            {
                return (Environment.GetEnvironmentVariable("ISLAND_DEBUG_WIRELESS") ?? "").Trim().ToLowerInvariant();
            }
            catch { return ""; }
        }

        private static WirelessSnapshot BuildDebugSnapshot(string mode)
        {
            DateTime now = DateTime.Now;
            if (mode == "noradio")
            {
                return new WirelessSnapshot { Devices = new List<WirelessDevice>(), RadioPresent = false, TakenAt = now };
            }
            if (mode == "empty")
            {
                return new WirelessSnapshot { Devices = new List<WirelessDevice>(), RadioPresent = true, TakenAt = now };
            }

            var list = new List<WirelessDevice>
            {
                Fake("bt:111111111111", "HUAWEI FreeClip 2", "11-11-11-11-11-11", WirelessKind.Headphone, 0x240418, true, 82),
                Fake("bt:222222222222", "Xiaomi 无线鼠标", "22-22-22-22-22-22", WirelessKind.Mouse, 0x000580, true, 12),
                Fake("bt:333333333333", "Keychron K3", "33-33-33-33-33-33", WirelessKind.Keyboard, 0x000540, true, -1),
                Fake("bt:444444444444", "OpenMove by Shokz", "44-44-44-44-44-44", WirelessKind.Headphone, 0x240418, false, -1),
            };
            list.Sort(WirelessDevice.Compare);
            return new WirelessSnapshot { Devices = list, RadioPresent = true, TakenAt = now };
        }

        private static WirelessDevice Fake(string id, string name, string mac, WirelessKind kind,
            uint cod, bool connected, int percent)
        {
            return new WirelessDevice
            {
                Id = id,
                Name = name,
                Mac = mac,
                Kind = kind,
                ClassOfDevice = cod,
                Connected = connected,
                Remembered = true,
                BatteryPercent = percent,
                BatteryFrom = percent >= 0 ? WirelessBatteryFrom.Windows : WirelessBatteryFrom.None,
                BatteryObservedAt = percent >= 0 ? DateTime.Now : DateTime.MinValue,
            };
        }
    }
}
