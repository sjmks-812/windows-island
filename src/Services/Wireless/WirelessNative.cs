using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Island
{
    /// <summary>bthprops 枚举出来的一条原始蓝牙设备。</summary>
    internal sealed class NativeBtDevice
    {
        public ulong Address;
        public string Mac = "";
        public string Name = "";
        public uint ClassOfDevice;
        public bool Connected;
        public bool Remembered;
    }

    /// <summary>
    /// 无线设备的 Win32 层：只用 P/Invoke，不引第三方包、不改 TargetFramework、不要管理员权限。
    ///
    /// 两条数据：
    /// 1. 设备清单 + 连接状态：`bthprops.cpl` 的 BluetoothFindFirstDevice / BluetoothFindNextDevice
    ///    （本就是 Windows「蓝牙和其他设备」用的那套 API，fReturnRemembered 能拿到"已配对但没连"的设备）；
    /// 2. 电量：蓝牙设备节点上的**设备属性**（SetupAPI），就是 Windows 设置页显示的那个百分比。
    ///    常用键是 {670245f9-6e25-4179-85c1-981c33b9d3b7}/pid=4（BYTE，0–100；255 = 未知），
    ///    旧文档里的 {104EA319-6EE2-4701-BD47-8DDBF425BBE5}/pid=2 作为兜底一起试。
    ///
    /// 注意：这里全是"读"，不改任何系统状态；也没有主动扫描（fIssueInquiry=false），
    /// 所以不会让蓝牙指示灯狂闪、也不会发现附近别人的设备。
    /// </summary>
    internal static class WirelessNative
    {
        // ---- 设备属性键：系统上报的蓝牙电量 ----
        // {104EA319-6EE2-4701-BD47-8DDBF425BBE5}/2（DEVPROP_TYPE_BYTE）是社区/Daozai 都在用的那个。
        // 关键：它挂在**蓝牙服务节点**上（如 BTHENUM\{0000111E-…} Handsfree 节点），
        // 不在 BTHENUM\DEV_<MAC> 这种"设备自身"节点上——所以要全类枚举再按 MAC 归并。
        private static readonly Guid BatteryKey = new Guid("104ea319-6ee2-4701-bd47-8ddbf425bbe5");
        private const uint BatteryKeyPid = 2;

        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_ALLCLASSES = 0x00000004;
        private const uint DEVPROP_TYPE_BYTE = 0x00000003;

        // ==================== 公开 API ====================

        /// <summary>本机有没有蓝牙适配器（没有就别显示"没有设备"误导用户）。</summary>
        public static bool HasRadio()
        {
            var p = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
            IntPtr find = IntPtr.Zero;
            IntPtr radio = IntPtr.Zero;
            try
            {
                find = BluetoothFindFirstRadio(ref p, out radio);
                return find != IntPtr.Zero;
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            finally
            {
                if (find != IntPtr.Zero) { try { BluetoothFindRadioClose(find); } catch { } }
                if (radio != IntPtr.Zero) { try { CloseHandle(radio); } catch { } }
            }
        }

        /// <summary>
        /// 枚举已配对设备（含未连接的）。不做广播扫描，所以只有"本机记住过的"设备。
        /// 调用失败时返回空列表而不是抛异常——蓝牙服务偶尔会拒绝枚举，不能把整页打死。
        /// </summary>
        public static List<NativeBtDevice> EnumeratePairedDevices()
        {
            var result = new List<NativeBtDevice>();
            try
            {
                EnumerateInto(result);
            }
            catch (Exception ex)
            {
                Log.Error("WirelessNative.Enumerate", ex);
            }
            return result;
        }

        /// <summary>
        /// 读系统上报的蓝牙电量：MAC → 百分比（0–100）。没有电量的设备不会出现在字典里。
        ///
        /// 做法（参考 Daozai <c>bt/windows.rs</c> 的 <c>DIGCF_PRESENT|DIGCF_ALLCLASSES</c> 全量枚举）：
        /// 遍历**所有设备类**的节点，凡是实例 ID 里含某台已配对设备 MAC 的（蓝牙服务节点是这样命名的），
        /// 就读 <c>{104EA319-…}/2</c>；同一台设备有多个节点时取**最小**值（耳机电量左右耳分开报，取更低的更保守）。
        /// 只枚举 DEV_ 节点会一个电量都读不到——电量实际挂在 Handsfree 服务节点上。
        /// </summary>
        /// <param name="knownMacs">已配对设备的 MAC（"B0-FE-E5-3E-CE-57" 或 12 位 hex 都行），用来快速匹配节点。</param>
        public static Dictionary<string, int> ReadBatteryByMac(IEnumerable<string> knownMacs)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            // 12 位 hex（去分隔符）→ 标准 MAC，避免每个节点都做一次格式化
            var lookup = new List<KeyValuePair<string, string>>();
            if (knownMacs != null)
            {
                foreach (var mac in knownMacs)
                {
                    string compact = CompactMac(mac);
                    if (compact.Length == 12) lookup.Add(new KeyValuePair<string, string>(compact, mac));
                }
            }
            if (lookup.Count == 0) return map;

            IntPtr set = IntPtr.Zero;
            try
            {
                set = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
                if (set == IntPtr.Zero || set == new IntPtr(-1))
                {
                    Log.Write("无线设备：PnP 枚举失败，err=" + Marshal.GetLastWin32Error());
                    return map;
                }

                for (uint i = 0; ; i++)
                {
                    var did = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    if (!SetupDiEnumDeviceInfo(set, i, ref did)) break;

                    var sb = new StringBuilder(512);
                    if (!SetupDiGetDeviceInstanceId(set, ref did, sb, sb.Capacity, out _)) continue;
                    string instanceId = sb.ToString();

                    // 节点属于哪台设备？实例 ID 里含 MAC 就是它的（服务节点形如
                    // BTHENUM\{0000111E-…}_VID&…\9&…&B0FEE53ECE57_C00000000）
                    string ownerMac = null;
                    for (int k = 0; k < lookup.Count; k++)
                    {
                        if (instanceId.IndexOf(lookup[k].Key, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        ownerMac = lookup[k].Value;
                        break;
                    }
                    if (ownerMac == null) continue;

                    if (!TryReadByteProperty(set, ref did, BatteryKey, BatteryKeyPid, out byte percent)) continue;
                    if (percent > 100) continue;   // 255 = 未知

                    int exist;
                    if (!map.TryGetValue(ownerMac, out exist) || percent < exist) map[ownerMac] = percent;
                }
            }
            catch (Exception ex)
            {
                Log.Error("WirelessNative.ReadBattery", ex);
            }
            finally
            {
                if (set != IntPtr.Zero && set != new IntPtr(-1)) { try { SetupDiDestroyDeviceInfoList(set); } catch { } }
            }
            return map;
        }

        /// <summary>蓝牙 Class of Device → 卡片图标类型（主设备类 bits 8–12，次设备类 bits 2–7）。</summary>
        public static WirelessKind Classify(uint classOfDevice)
        {
            if (classOfDevice == 0) return WirelessKind.Other;
            uint major = (classOfDevice >> 8) & 0x1F;
            uint minor = (classOfDevice >> 2) & 0x3F;

            switch (major)
            {
                case 0x01: // Computer
                    return WirelessKind.Other;
                case 0x02: // Phone
                    return WirelessKind.Other;
                case 0x03: // LAN / Network Access Point
                    return WirelessKind.Other;
                case 0x04: // Audio / Video
                    // 0x01 headset / 0x02 handsfree / 0x05 headphones / 0x06 portable audio → 耳机
                    if (minor == 0x01 || minor == 0x02 || minor == 0x05 || minor == 0x06) return WirelessKind.Headphone;
                    if (minor == 0x04) return WirelessKind.Speaker;   // loudspeaker
                    return WirelessKind.Headphone;
                case 0x05: // Peripheral
                    if (minor == 0x10 || minor == 0x30 || minor == 0x80) return WirelessKind.Keyboard;  // keyboard / combo / joystick?
                    if (minor == 0x20 || minor == 0x40) return WirelessKind.Mouse;                      // pointing / digitizer
                    return WirelessKind.Keyboard;
                case 0x08: // Imaging
                    return WirelessKind.Other;
                case 0x07: // Wearable
                    return WirelessKind.Other;
                default:
                    return WirelessKind.Other;
            }
        }

        // ==================== bthprops 枚举 ====================

        private static void EnumerateInto(List<NativeBtDevice> result)
        {
            // 两轮：先"已连接"，再"已配对（含未连接）"，按 MAC 合并。
            // 只发一次查询拿不全：fReturnConnected 与 fReturnRemembered 的过滤是分开生效的。
            Collect(result, connectedOnly: true, remembered: false);
            Collect(result, connectedOnly: false, remembered: true);
        }

        private static void Collect(List<NativeBtDevice> result, bool connectedOnly, bool remembered)
        {
            var search = new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = true,
                fReturnRemembered = remembered,
                fReturnUnknown = false,
                fReturnConnected = connectedOnly,
                fIssueInquiry = false,      // 不主动扫描：快、省电、也不会看到别人的设备
                cTimeoutMultiplier = 1,
                hRadio = IntPtr.Zero,
            };

            var info = new BLUETOOTH_DEVICE_INFO { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };
            IntPtr find = BluetoothFindFirstDevice(ref search, ref info);
            if (find == IntPtr.Zero) return;
            try
            {
                do
                {
                    Merge(result, info);
                    info = new BLUETOOTH_DEVICE_INFO { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };
                }
                while (BluetoothFindNextDevice(find, ref info));
            }
            finally
            {
                BluetoothFindDeviceClose(find);
            }
        }

        private static void Merge(List<NativeBtDevice> result, BLUETOOTH_DEVICE_INFO info)
        {
            string mac = FormatMac(info.Address);
            for (int i = 0; i < result.Count; i++)
            {
                if (!string.Equals(result[i].Mac, mac, StringComparison.OrdinalIgnoreCase)) continue;
                var exist = result[i];
                exist.Connected |= info.fConnected;
                exist.Remembered |= info.fRemembered;
                if (string.IsNullOrEmpty(exist.Name) && !string.IsNullOrEmpty(info.szName)) exist.Name = info.szName;
                return;
            }

            result.Add(new NativeBtDevice
            {
                Address = info.Address,
                Mac = mac,
                Name = info.szName ?? "",
                ClassOfDevice = info.ulClassofDevice,
                Connected = info.fConnected,
                Remembered = info.fRemembered,
            });
        }

        private static string FormatMac(ulong address)
        {
            var sb = new StringBuilder(17);
            for (int shift = 40; shift >= 0; shift -= 8)
            {
                if (sb.Length > 0) sb.Append('-');
                sb.Append(((address >> shift) & 0xFF).ToString("X2"));
            }
            return sb.ToString();
        }

        /// <summary>"B0-FE-E5-3E-CE-57" / "B0:FE:..." / "B0FEE53ECE57" → "B0FEE53ECE57"（大写）。</summary>
        private static string CompactMac(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return "";
            var sb = new StringBuilder(12);
            for (int i = 0; i < mac.Length; i++)
            {
                char c = mac[i];
                if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')) sb.Append(char.ToUpperInvariant(c));
            }
            return sb.Length == 12 ? sb.ToString() : "";
        }

        // ==================== 设备属性 ====================

        private static bool TryReadByteProperty(IntPtr set, ref SP_DEVINFO_DATA did, Guid fmtid, uint pid, out byte value)
        {
            value = 0;
            var key = new DEVPROPKEY { fmtid = fmtid, pid = pid };
            var buffer = new byte[16];
            try
            {
                if (!SetupDiGetDevicePropertyW(set, ref did, ref key, out uint type, buffer, (uint)buffer.Length, out _, 0))
                    return false;
                if (type != DEVPROP_TYPE_BYTE) return false;
                value = buffer[0];
                return true;
            }
            catch (EntryPointNotFoundException)
            {
                // 极老的 Windows 没有 SetupDiGetDevicePropertyW：当作没有电量，不影响设备列表
                return false;
            }
        }

        // ==================== P/Invoke 声明 ====================

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEMTIME
        {
            public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public uint dwSize;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_DEVICE_INFO
        {
            public uint dwSize;
            public ulong Address;
            public uint ulClassofDevice;
            [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
            public SYSTEMTIME stLastSeen;
            public SYSTEMTIME stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_FIND_RADIO_PARAMS
        {
            public uint dwSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [DllImport("bthprops.cpl", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS p, out IntPtr phRadio);

        [DllImport("bthprops.cpl", SetLastError = true)]
        private static extern bool BluetoothFindRadioClose(IntPtr hFind);

        [DllImport("bthprops.cpl", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS search, ref BLUETOOTH_DEVICE_INFO info);

        [DllImport("bthprops.cpl", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO info);

        [DllImport("bthprops.cpl", SetLastError = true)]
        private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA did);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA did,
            StringBuilder instanceId, int size, out int required);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA did,
            ref DEVPROPKEY key, out uint propertyType, byte[] buffer, uint bufferSize, out uint required, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
