using System;
using System.Collections.Generic;

namespace Island
{
    /// <summary>
    /// 无线设备类型。只影响卡片上的图标，不参与任何逻辑判断
    /// （分类来自蓝牙 Class of Device 的主/次设备类，见 <see cref="WirelessNative.Classify"/>）。
    /// </summary>
    internal enum WirelessKind
    {
        Other = 0,
        Headphone,
        Speaker,
        Keyboard,
        Mouse,
        Gamepad,
    }

    /// <summary>
    /// 电量来源。目前只有 Windows 系统属性一条；GATT / HID 是给二期留的扩展位，
    /// 加新来源只要实现 <see cref="IWirelessBatterySource"/> 并在 <see cref="WirelessHub"/> 里登记。
    /// </summary>
    internal enum WirelessBatteryFrom
    {
        None = 0,
        /// <summary>系统设备属性（Windows「蓝牙和其他设备」里显示的电量同源）。</summary>
        Windows = 1,
        /// <summary>标准 GATT Battery Service（0x180F/0x2A19），二期。</summary>
        Gatt = 2,
        /// <summary>HID Feature 报告里的电量（2.4G 鼠标键盘），二期。</summary>
        Hid = 3,
    }

    /// <summary>
    /// 一台无线设备。由 <see cref="WirelessHub"/> 每轮轮询整体重建，页面只读不缓存内部状态。
    /// </summary>
    internal sealed class WirelessDevice
    {
        /// <summary>稳定 id（"bt:B0FEE53ECE57"），卡片复用/排序用。</summary>
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>格式化 MAC（B0-FE-E5-3E-CE-57），同时是合并不同枚举源的键。</summary>
        public string Mac { get; set; } = "";
        public WirelessKind Kind { get; set; }
        public uint ClassOfDevice { get; set; }

        /// <summary>当前是否已连接（bthprops 的 fConnected）。</summary>
        public bool Connected { get; set; }
        /// <summary>是否已配对（含未连接）。</summary>
        public bool Remembered { get; set; }

        /// <summary>电量百分比；-1 = 未知（设备不上报 / 未连接时系统给 255）。</summary>
        public int BatteryPercent { get; set; } = -1;
        public WirelessBatteryFrom BatteryFrom { get; set; }
        /// <summary>这条电量是什么时候读到的（本地时间）；MinValue = 从来没读到过。</summary>
        public DateTime BatteryObservedAt { get; set; }

        public bool HasBattery { get { return BatteryPercent >= 0; } }

        /// <summary>
        /// 卡片顺序：已连接优先 → 有电量的优先 → 电量低的优先 → 名字。
        /// 收起态也只取前两台，所以这个顺序就是"谁更重要"。
        /// </summary>
        public static int Compare(WirelessDevice a, WirelessDevice b)
        {
            if (a.Connected != b.Connected) return a.Connected ? -1 : 1;
            if (a.HasBattery != b.HasBattery) return a.HasBattery ? -1 : 1;
            if (a.HasBattery && b.HasBattery && a.BatteryPercent != b.BatteryPercent)
                return a.BatteryPercent.CompareTo(b.BatteryPercent);
            return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        }
    }

    /// <summary>一轮轮询的结果（整体替换，页面拿到的永远是一致快照）。</summary>
    internal sealed class WirelessSnapshot
    {
        public static readonly WirelessSnapshot Empty = new WirelessSnapshot
        {
            Devices = new List<WirelessDevice>(),
            RadioPresent = true,
            TakenAt = DateTime.MinValue,
        };

        public List<WirelessDevice> Devices { get; set; } = new List<WirelessDevice>();

        /// <summary>本机有没有蓝牙适配器（没有时页面显示"没有蓝牙适配器"，而不是"没有设备"）。</summary>
        public bool RadioPresent { get; set; } = true;

        public DateTime TakenAt { get; set; }

        public int ConnectedCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < Devices.Count; i++) if (Devices[i].Connected) n++;
                return n;
            }
        }
    }
}
