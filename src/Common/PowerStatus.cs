using System;
using System.Runtime.InteropServices;

namespace Island
{
    /// <summary>
    /// 笔记本电池状态（kernel32!GetSystemPowerStatus，微秒级调用，每秒读一次没有负担）。
    /// 语义对齐 Daozai <c>read_power</c>/<c>paint::battery</c>：
    /// - BatteryLifePercent == 255 视为"电量未知"；BatteryFlag 第 7 位表示"本机没有系统电池"；
    /// - 两者任一命中就当作没有电池 → 收起胶囊里那颗电池环整个不参与布局（Daozai 同款，台机不会留空洞）；
    /// - ACLineStatus == 1 表示插着电（充电中）。
    /// 调试：环境变量 <c>ISLAND_DEBUG_BATTERY</c> 可强制状态，截图验证用（"37" 电池 37% / "37c" 充电 37% / "none" 无电池）。
    /// </summary>
    internal static class PowerStatus
    {
        private const byte NoSystemBattery = 0x80;      // BatteryFlag 第 7 位：没有系统电池（台机）
        private const byte PercentUnknown = 255;
        private const byte AcOnline = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        /// <summary>
        /// 读一次电池状态。返回 false = 没有电池（或读失败），调用方应把电池 UI 隐藏。
        /// percent 为 -1 表示有电池但电量暂时未知（岛上画闪电占位）。
        /// </summary>
        public static bool TryRead(out int percent, out bool charging)
        {
            percent = -1;
            charging = false;

            string forced = Environment.GetEnvironmentVariable("ISLAND_DEBUG_BATTERY");
            if (!string.IsNullOrWhiteSpace(forced)) return ApplyOverride(forced.Trim(), ref percent, ref charging);

            SYSTEM_POWER_STATUS st;
            try
            {
                if (!GetSystemPowerStatus(out st)) return false;
            }
            catch
            {
                return false;
            }

            if ((st.BatteryFlag & NoSystemBattery) != 0) return false;
            if (st.BatteryLifePercent == PercentUnknown) return false;

            percent = st.BatteryLifePercent;
            charging = st.ACLineStatus == AcOnline;
            return true;
        }

        private static bool ApplyOverride(string text, ref int percent, ref bool charging)
        {
            if (text.Equals("none", StringComparison.OrdinalIgnoreCase)) return false;
            bool charge = text.EndsWith("c", StringComparison.OrdinalIgnoreCase);
            string digits = charge ? text.Substring(0, text.Length - 1) : text;
            int value;
            if (!int.TryParse(digits, out value)) return false;   // 非法值按"没有电池"处理，别让截图环境崩
            percent = Math.Max(0, Math.Min(100, value));
            charging = charge;
            return true;
        }
    }
}
