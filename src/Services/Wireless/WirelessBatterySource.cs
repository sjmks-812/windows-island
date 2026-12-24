using System;
using System.Collections.Generic;

namespace Island
{
    /// <summary>
    /// 电量来源插件点。一轮轮询里：先 <see cref="BeginPoll"/> 一次（做批量枚举/建索引），
    /// 再对每台设备 <see cref="TryRead"/>。
    ///
    /// 这样拆是为了将来加"按设备逐台异步读"的来源（GATT BAS、2.4G HID）时不用改
    /// <see cref="WirelessHub"/>：新来源自己决定批量准备什么，拿不到就返回 false，
    /// 页面自动显示"电量未知"。
    /// </summary>
    internal interface IWirelessBatterySource
    {
        WirelessBatteryFrom From { get; }

        /// <summary>
        /// 一轮轮询开始前调用一次；实现里做批量读取/建索引。
        /// 传入本轮设备清单：需要按设备匹配的来源（比如系统属性要按 MAC 找服务节点）才拿得到目标。
        /// </summary>
        void BeginPoll(List<WirelessDevice> devices);

        /// <summary>为某台设备给出电量百分比（0–100）；返回 false 表示这个来源不知道。</summary>
        bool TryRead(WirelessDevice device, out int percent);
    }

    /// <summary>
    /// 系统设备属性里的蓝牙电量 —— 和 Windows「设置 → 蓝牙和其他设备」显示的是同一个值。
    ///
    /// 注意取值位置：属性挂在**蓝牙服务节点**上（常见为 Handsfree 服务），不在设备自身的
    /// `BTHENUM\DEV_&lt;MAC&gt;` 节点上，所以要全类枚举再按 MAC 归并（见 <see cref="WirelessNative.ReadBatteryByMac"/>）。
    /// </summary>
    internal sealed class WindowsDeviceBatterySource : IWirelessBatterySource
    {
        /// <summary>
        /// 电量扫描的最小间隔。全类枚举 ~250 个 PnP 节点约 30ms，而电量本身变化很慢，
        /// 所以连接/断开仍按 4 秒轮询，**电量最多 10 秒刷一次**——CPU 直接省掉六成。
        /// </summary>
        private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(10);

        private Dictionary<string, int> _byMac = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private DateTime _lastScan = DateTime.MinValue;

        public WirelessBatteryFrom From { get { return WirelessBatteryFrom.Windows; } }

        public void BeginPoll(List<WirelessDevice> devices)
        {
            try
            {
                // 没有已配对设备：不用扫（常见于没开蓝牙/没配对过的机器）
                if (devices == null || devices.Count == 0)
                {
                    _byMac = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    _lastScan = DateTime.MinValue;
                    return;
                }

                if (_byMac.Count > 0 && DateTime.Now - _lastScan < ScanInterval) return;   // 沿用上次结果

                var macs = new List<string>(devices.Count);
                for (int i = 0; i < devices.Count; i++)
                {
                    if (!string.IsNullOrEmpty(devices[i].Mac)) macs.Add(devices[i].Mac);
                }
                _byMac = WirelessNative.ReadBatteryByMac(macs);
                _lastScan = DateTime.Now;
            }
            catch (Exception ex)
            {
                Log.Error("WindowsDeviceBatterySource.BeginPoll", ex);
                _byMac = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }
        }

        public bool TryRead(WirelessDevice device, out int percent)
        {
            percent = -1;
            if (device == null || string.IsNullOrEmpty(device.Mac)) return false;
            int value;
            if (!_byMac.TryGetValue(device.Mac, out value)) return false;
            if (value < 0 || value > 100) return false;
            percent = value;
            return true;
        }
    }
}
