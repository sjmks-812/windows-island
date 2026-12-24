using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace Island
{
    /// <summary>无线设备的提示类型。收起胶囊只在有事件时临时显示，平时不显示电量。</summary>
    internal enum WirelessNoticeKind
    {
        Connected = 0,
        BatteryLow = 1,
        BatteryCritical = 2
    }

    /// <summary>一条待显示提示（纯数据，UI 只负责呈现）。</summary>
    internal sealed class WirelessNotice
    {
        public WirelessNoticeKind Kind;
        public string Title = "";
        public string Detail = "";
        public Color Accent;
    }

    /// <summary>
    /// 把相邻两帧 <see cref="WirelessSnapshot"/> 的差异翻译成提示事件（参考 Daozai `bt::alerts` 的语义）：
    /// - **新连接**：上一帧未连接 / 不在场 → 这一帧已连接 → 提示设备名 + 电量；
    /// - **电量跌破 20%**：上一次 ≥20 → 现在 &lt;20（且 ≥10）→ 提示；
    /// - **电量跌破 10%**：上一次 ≥10 → 现在 &lt;10 → 提示（从 ≥20 直接掉到 &lt;10 也算这一档）。
    ///
    /// 三条硬约定：
    /// 1. **首帧只建基线，不提示**——否则每次启动都会把"已连接的耳机"当成刚刚连上，刷屏。
    /// 2. **同设备同事件 600 秒内只提一次**（Daozai 同款去重），防止 4 秒轮询反复弹。
    /// 3. 电量未知（-1）不参与阈值判定；断开不提示（用户自己在拔耳机，不需要通知）。
    ///
    /// 纯逻辑、无 UI 依赖，可以直接用假快照做单元测试。
    /// </summary>
    internal sealed class WirelessNotifier
    {
        /// <summary>一条提示停留时长（毫秒）。</summary>
        public const int DisplayMs = 3200;

        private const int LowThreshold = 20;
        private const int CriticalThreshold = 10;
        private static readonly TimeSpan AlertCooldown = TimeSpan.FromSeconds(600);

        private struct DeviceState
        {
            public bool Connected;
            public int Percent;
        }

        private readonly Dictionary<string, DeviceState> _last = new Dictionary<string, DeviceState>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _alerted = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private bool _baselineDone;

        public List<WirelessNotice> Process(WirelessSnapshot snapshot, DateTime now)
        {
            var result = new List<WirelessNotice>(2);
            List<WirelessDevice> devices = snapshot == null ? null : snapshot.Devices;
            if (devices == null) return result;

            bool baseline = !_baselineDone;
            for (int i = 0; i < devices.Count; i++)
            {
                WirelessDevice d = devices[i];
                if (d == null || string.IsNullOrEmpty(d.Id)) continue;

                DeviceState prev;
                bool hasPrev = _last.TryGetValue(d.Id, out prev);

                if (!baseline)
                {
                    if (hasPrev && !prev.Connected && d.Connected)
                        Add(result, d, WirelessNoticeKind.Connected, now);

                    if (hasPrev && d.Connected && d.HasBattery && prev.Percent >= 0)
                        CheckBattery(result, d, prev.Percent, now);
                }

                _last[d.Id] = new DeviceState { Connected = d.Connected, Percent = d.HasBattery ? d.BatteryPercent : -1 };
            }

            // 清理已经不在（被忘记/移除）的设备，避免字典越攒越大
            if (_last.Count > devices.Count * 2 + 8) Prune(devices);

            _baselineDone = true;
            return result;
        }

        private void CheckBattery(List<WirelessNotice> result, WirelessDevice d, int previousPercent, DateTime now)
        {
            int percent = d.BatteryPercent;
            if (percent < 0) return;
            if (previousPercent == percent) return;

            if (previousPercent >= LowThreshold && percent < LowThreshold)
            {
                Add(result, d, percent < CriticalThreshold ? WirelessNoticeKind.BatteryCritical : WirelessNoticeKind.BatteryLow, now);
                return;
            }
            if (previousPercent >= CriticalThreshold && previousPercent < LowThreshold && percent < CriticalThreshold)
                Add(result, d, WirelessNoticeKind.BatteryCritical, now);
        }

        private void Add(List<WirelessNotice> result, WirelessDevice d, WirelessNoticeKind kind, DateTime now)
        {
            string key = d.Id + "|" + (int)kind;
            DateTime lastAt;
            if (_alerted.TryGetValue(key, out lastAt) && now - lastAt < AlertCooldown) return;
            _alerted[key] = now;
            result.Add(Build(d, kind));
        }

        /// <summary>文案与配色：连接=绿、偏低=黄、即将耗尽=红（和无线页的四档色语义一致）。</summary>
        private static WirelessNotice Build(WirelessDevice d, WirelessNoticeKind kind)
        {
            string name = string.IsNullOrWhiteSpace(d.Name) ? "蓝牙设备" : d.Name.Trim();
            string percentText = d.HasBattery ? d.BatteryPercent + "%" : "电量未知";
            var notice = new WirelessNotice { Kind = kind };
            switch (kind)
            {
                case WirelessNoticeKind.Connected:
                    notice.Title = "已连接 · " + name;
                    notice.Detail = percentText;
                    notice.Accent = WirelessVisual.Green;
                    break;
                case WirelessNoticeKind.BatteryLow:
                    notice.Title = "电量偏低 · " + name;
                    notice.Detail = percentText;
                    notice.Accent = WirelessVisual.Yellow;
                    break;
                default:
                    notice.Title = "电量即将耗尽 · " + name;
                    notice.Detail = percentText;
                    notice.Accent = WirelessVisual.Red;
                    break;
            }
            return notice;
        }

        private void Prune(List<WirelessDevice> devices)
        {
            var alive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < devices.Count; i++)
            {
                if (devices[i] != null && !string.IsNullOrEmpty(devices[i].Id)) alive.Add(devices[i].Id);
            }

            var drop = new List<string>();
            foreach (var kv in _last) if (!alive.Contains(kv.Key)) drop.Add(kv.Key);
            for (int i = 0; i < drop.Count; i++) _last.Remove(drop[i]);

            drop.Clear();
            foreach (var kv in _alerted) if (!alive.Contains(kv.Key.Substring(0, Math.Max(0, kv.Key.IndexOf('|'))))) drop.Add(kv.Key);
            for (int i = 0; i < drop.Count; i++) _alerted.Remove(drop[i]);
        }
    }
}
