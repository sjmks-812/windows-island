using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Island
{
    /// <summary>进程排行的一行（按进程名聚合，和任务管理器一样把同名进程加起来）。</summary>
    internal sealed class ProcessUsage
    {
        public string Name;      // 进程名（不含 .exe）
        public string Path;      // exe 路径，系统进程可能为空（拿图标用）
        public double Value;     // CPU：占总核百分比；内存：工作集字节数
        public int Pid;          // 同名进程里的代表 pid（只用于找图标，不展示）
    }

    /// <summary>一次采样的结果。速率类数值（CPU/磁盘/网络/进程）第一帧没有差值，用 <see cref="Ready"/> 判定。</summary>
    internal sealed class PerfSample
    {
        public bool Ready;
        public double CpuPercent;
        public double[] Cores = new double[0];
        public double CpuGhz;

        public double MemPercent;
        public double MemUsedGb;
        public double MemTotalGb;
        public double MemAvailGb;

        public double GpuPercent;
        public double GpuUsedGb;
        public double GpuTotalGb;
        public string GpuName;
        public int CoreCount;

        public double DiskReadBps;
        public double DiskWriteBps;
        public double DiskActivePercent;

        public double NetDownBps;
        public double NetUpBps;
        public double NetLinkMbps;

        // 电池（收起性能胶囊最左边那颗环）：HasBattery=false 表示台机/无电池，徽标不显示
        public bool HasBattery;
        public int BatteryPercent = -1;   // -1 = 有电池但电量未知
        public bool BatteryCharging;

        public ProcessUsage[] CpuTop = new ProcessUsage[0];
        public ProcessUsage[] MemTop = new ProcessUsage[0];

        // 峰值跟随采样器（进程生命周期内不清零），页面/胶囊直接用
        public double CpuPeak;
        public double GpuPeak;
        public double MemPeak;

        public double SampleMs;
    }

    /// <summary>
    /// 系统性能采样器（由 <see cref="PerfHub"/> 在后台线程调用，页面/胶囊只是消费结果）。
    /// - CPU / 每核：NtQuerySystemInformation(SystemProcessorPerformanceInformation) 两次差值；
    /// - 频率：CallNtPowerInformation(ProcessorInformation) 的 CurrentMhz 均值；
    /// - 内存：GlobalMemoryStatusEx；
    /// - 磁盘 / GPU：PDH 英文计数器（PdhAddEnglishCounter，中文系统也能用）；
    /// - 显存总量 / 显卡选择：DXGI 适配器枚举（只读描述，不创建 D3D 设备）；
    /// - 网络：NetworkInterface 累计字节差值；
    /// - 进程排行：Process.TotalProcessorTime / WorkingSet64 差值（每 2 秒一次，太重）。
    /// 收起胶囊只要 CPU/GPU/内存（轻量模式：不采网络/磁盘/进程）；展开性能页才采全量。
    /// </summary>
    internal sealed class PerfSampler : IDisposable
    {
        private const int SystemProcessorPerformanceInformation = 8;
        private const int ProcessorInformation = 11;

        private readonly int _coreCount = Math.Max(1, Environment.ProcessorCount);
        private readonly bool _debug = Environment.GetEnvironmentVariable("ISLAND_DEBUG_PERF") == "1";

        // ---------- CPU ----------
        private IntPtr _cpuBuffer = IntPtr.Zero;
        private int _cpuBufferBytes;
        private long[] _prevIdle;
        private long[] _prevTotal;
        private double _fallbackGhz;

        // ---------- 网络 ----------
        private long _prevRx = -1;
        private long _prevTx = -1;
        private long _prevNetStamp;
        // GetAllNetworkInterfaces() 在网卡较多时可能耗时数十毫秒，不能每秒调；缓存网卡列表，5 秒刷新一次。
        private NetworkInterface[] _nics;
        private long _nicsStamp;
        private long _nicsSpeed;

        // ---------- PDH ----------
        private IntPtr _query = IntPtr.Zero;
        private IntPtr _cDiskRead;
        private IntPtr _cDiskWrite;
        private IntPtr _cDiskTime;
        private IntPtr _cGpuEngine;
        private IntPtr _cGpuMem;

        // ---------- GPU 适配器 ----------
        private bool _gpuInitTried;
        private string _gpuLuidKey;          // "luid_0x00000000_0x00012923"
        private ulong _gpuTotalBytes;
        public string GpuName { get; private set; }

        // ---------- 进程 ----------
        private readonly Dictionary<int, TimeSpan> _procPrev = new Dictionary<int, TimeSpan>();
        private bool _procPrimed;
        private long _prevProcStamp;
        private ProcessUsage[] _lastCpuTop = new ProcessUsage[0];
        private ProcessUsage[] _lastMemTop = new ProcessUsage[0];

        private int _tick;

        // 采样跑在后台线程（枚举进程/读 PDH 一帧要几十毫秒，不能卡 UI），
        // Sample/Reset 用同一把锁串行化；页面隐藏后再打开用 RequestReset 打个标记，不阻塞 UI。
        private readonly object _gate = new object();
        private volatile bool _resetRequested;
        private volatile bool _disposed;

        // 峰值（进程生命周期内保留；页面藏起来再打开不清零）
        public double CpuPeak { get; private set; }
        public double GpuPeak { get; private set; }
        public double MemPeak { get; private set; }

        public int CoreCount { get { return _coreCount; } }

        // ===================== 生命周期 =====================

        /// <summary>页面开始显示时调用：只打个"下次采样前先重置"的标记。
        /// 这里**不能加锁**：启动后台预热（首次 GPU 计数器要 1–3 秒）时如果在 UI 线程抢锁，
        /// 悬停展开的那一帧会被卡住。</summary>
        public void RequestReset()
        {
            _resetRequested = true;
        }

        private void ResetInternal()
        {
            _prevIdle = null;
            _prevTotal = null;
            _prevRx = -1;
            _prevTx = -1;
            _prevNetStamp = 0;
            _nics = null;
            _procPrev.Clear();
            _procPrimed = false;
            _prevProcStamp = 0;
            _tick = 0;
            _lastCpuTop = new ProcessUsage[0];
            _lastMemTop = new ProcessUsage[0];
            // PDH 查询保持打开（第一次打开要枚举几百个 GPU 引擎实例，约 2 秒，不能每次切页都重来），
            // 只补采一帧，让速率计数器有新的基线。
            CollectPdh();
        }

        /// <summary>启动后在后台预热 PDH/DXGI（第一次打开 GPU 计数器很慢，先吃掉这笔开销）。</summary>
        public void Prewarm()
        {
            lock (_gate)
            {
                if (_disposed) return;
                if (_query == IntPtr.Zero) TryOpenPdh();
                EnsureGpuInfo();
            }
        }

        /// <param name="includeExtended">
        /// true = 性能页全量（网络/磁盘/进程排行）；false = 收起胶囊的轻量模式（CPU/频率/内存/GPU）。
        /// </param>
        public PerfSample Sample(bool includeExtended)
        {
            lock (_gate)
            {
                if (_disposed) return null;
                if (_resetRequested)
                {
                    _resetRequested = false;
                    ResetInternal();
                }
                return SampleInternal(includeExtended);
            }
        }

        private PerfSample SampleInternal(bool includeExtended)
        {
            var begin = Stopwatch.GetTimestamp();
            var s = new PerfSample();
            double cpuMs = 0, procMs = 0, memMs = 0, netMs = 0, pdhMs = 0;
            try
            {
                if (_query == IntPtr.Zero) TryOpenPdh();
                if (!_gpuInitTried) EnsureGpuInfo();

                long t = Stopwatch.GetTimestamp();
                ReadCpu(s);
                cpuMs = (Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency;

                t = Stopwatch.GetTimestamp();
                ReadMemory(s);
                memMs = (Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency;

                // 电池：内核调用，微秒级；和性能采样一起走，UI 侧不再单独读
                int batteryPercent;
                bool batteryCharging;
                s.HasBattery = PowerStatus.TryRead(out batteryPercent, out batteryCharging);
                s.BatteryPercent = batteryPercent;
                s.BatteryCharging = batteryCharging;

                if (includeExtended)
                {
                    t = Stopwatch.GetTimestamp();
                    ReadNetwork(s);
                    netMs = (Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency;
                }

                t = Stopwatch.GetTimestamp();
                CollectPdh();
                if (includeExtended) ReadDisk(s);
                ReadGpu(s);
                pdhMs = (Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency;

                if (includeExtended)
                {
                    t = Stopwatch.GetTimestamp();
                    ReadProcesses(s);
                    procMs = (Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency;
                }
                else
                {
                    s.CpuTop = _lastCpuTop;
                    s.MemTop = _lastMemTop;
                }

                UpdatePeaks(s);
                s.CpuPeak = CpuPeak;
                s.GpuPeak = GpuPeak;
                s.MemPeak = MemPeak;
                s.GpuName = GpuName;
                s.CoreCount = _coreCount;
            }
            catch (Exception ex)
            {
                Log.Error("PerfSampler.Sample", ex);
            }
            _tick++;
            s.SampleMs = (Stopwatch.GetTimestamp() - begin) * 1000.0 / Stopwatch.Frequency;
            if (_debug && _tick % 5 == 0)
            {
                Log.Write("[perf] " + (includeExtended ? "full" : "lite") + " cpu=" + s.CpuPercent.ToString("F1")
                    + "% gpu=" + s.GpuPercent.ToString("F1")
                    + "% mem=" + s.MemPercent.ToString("F1") + "% clock=" + s.CpuGhz.ToString("F2")
                    + "GHz disk=" + s.DiskReadBps.ToString("F0") + "/" + s.DiskWriteBps.ToString("F0")
                    + " net=" + s.NetDownBps.ToString("F0") + "/" + s.NetUpBps.ToString("F0")
                    + " vram=" + s.GpuUsedGb.ToString("F2") + "/" + s.GpuTotalGb.ToString("F2")
                    + " ready=" + s.Ready + " top=" + TopName(s.CpuTop)
                    + " ms=" + s.SampleMs.ToString("F1") + "(cpu=" + cpuMs.ToString("F1") + " mem=" + memMs.ToString("F1")
                    + " net=" + netMs.ToString("F1") + " pdh=" + pdhMs.ToString("F1") + " proc=" + procMs.ToString("F1") + ")");
            }
            return s;
        }

        public void Dispose()
        {
            _disposed = true;
            // 后台预热可能正握着锁枚举 GPU 计数器（1–3 秒）；设置变更触发 Rebuild 时不能卡 UI 线程。
            // 抢不到锁就丢给线程池：等预热/采样结束后再释放句柄。
            if (Monitor.TryEnter(_gate, 0))
            {
                try { CloseResources(); }
                finally { Monitor.Exit(_gate); }
            }
            else
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    lock (_gate) { CloseResources(); }
                });
            }
        }

        private void CloseResources()
        {
            ClosePdh();
            if (_cpuBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_cpuBuffer);
                _cpuBuffer = IntPtr.Zero;
            }
        }

        private static string TopName(ProcessUsage[] list)
        {
            if (list == null || list.Length == 0) return "-";
            return (list[0].Name ?? "") + ":" + list[0].Value.ToString("F1");
        }

        private void UpdatePeaks(PerfSample s)
        {
            if (s.CpuPercent > CpuPeak) CpuPeak = s.CpuPercent;
            if (s.GpuPercent > GpuPeak) GpuPeak = s.GpuPercent;
            if (s.MemPercent > MemPeak) MemPeak = s.MemPercent;
        }

        // ===================== CPU =====================

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION
        {
            public long IdleTime;
            public long KernelTime;
            public long UserTime;
            public long DpcTime;
            public long InterruptTime;
            public int InterruptCount;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESSOR_POWER_INFORMATION
        {
            public uint Number;
            public uint MaxMhz;
            public uint CurrentMhz;
            public uint MhzLimit;
            public uint MaxIdleState;
            public uint CurrentIdleState;
        }

        [DllImport("powrprof.dll")]
        private static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputSize, IntPtr output, uint outputSize);

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        private void ReadCpu(PerfSample s)
        {
            s.Cores = new double[_coreCount];
            var idle = new long[_coreCount];
            var total = new long[_coreCount];
            bool ok = false;

            try
            {
                int size = Marshal.SizeOf(typeof(SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION));
                int need = size * _coreCount;
                if (_cpuBuffer == IntPtr.Zero || _cpuBufferBytes < need)
                {
                    if (_cpuBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_cpuBuffer);
                    _cpuBuffer = Marshal.AllocHGlobal(need);
                    _cpuBufferBytes = need;
                }
                int ret;
                int hr = NtQuerySystemInformation(SystemProcessorPerformanceInformation, _cpuBuffer, need, out ret);
                if (hr == 0)
                {
                    for (int i = 0; i < _coreCount; i++)
                    {
                        var info = (SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION)Marshal.PtrToStructure(
                            new IntPtr(_cpuBuffer.ToInt64() + i * size), typeof(SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION));
                        idle[i] = info.IdleTime;
                        total[i] = info.KernelTime + info.UserTime;
                    }
                    ok = true;
                }
            }
            catch (Exception ex)
            {
                Log.Error("PerfSampler.ReadCpu", ex);
            }

            if (!ok)
            {
                // 兜底：只有总 CPU（没有每核）
                long idleT, kernelT, userT;
                if (!GetSystemTimes(out idleT, out kernelT, out userT)) return;
                idle[0] = idleT;
                total[0] = kernelT + userT;
            }

            if (_prevIdle != null && _prevTotal != null && _prevIdle.Length == idle.Length)
            {
                double sumIdle = 0, sumTotal = 0;
                for (int i = 0; i < idle.Length; i++)
                {
                    double dIdle = idle[i] - _prevIdle[i];
                    double dTotal = total[i] - _prevTotal[i];
                    if (dTotal < 0) dTotal = 0;
                    if (dIdle < 0) dIdle = 0;
                    sumIdle += dIdle;
                    sumTotal += dTotal;
                    s.Cores[i] = dTotal > 0 ? Clamp01(1.0 - dIdle / dTotal) * 100.0 : 0.0;
                }
                if (sumTotal > 0) s.CpuPercent = Clamp01(1.0 - sumIdle / sumTotal) * 100.0;
                s.Ready = true;
            }

            _prevIdle = idle;
            _prevTotal = total;

            s.CpuGhz = ReadClockGhz();
        }

        private double ReadClockGhz()
        {
            try
            {
                int size = Marshal.SizeOf(typeof(PROCESSOR_POWER_INFORMATION));
                int bytes = size * _coreCount;
                IntPtr buf = Marshal.AllocHGlobal(bytes);
                try
                {
                    if (CallNtPowerInformation(ProcessorInformation, IntPtr.Zero, 0, buf, (uint)bytes) == 0)
                    {
                        double sum = 0;
                        int n = 0;
                        for (int i = 0; i < _coreCount; i++)
                        {
                            var info = (PROCESSOR_POWER_INFORMATION)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + i * size), typeof(PROCESSOR_POWER_INFORMATION));
                            double mhz = info.CurrentMhz > 0 ? info.CurrentMhz : info.MaxMhz;
                            if (mhz > 0) { sum += mhz; n++; }
                        }
                        if (n > 0) return Math.Round((sum / n) / 1000.0, 2);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            catch
            {
                // 取不到就退到注册表里的标称频率
            }
            if (_fallbackGhz <= 0) _fallbackGhz = ReadRegistryBaseGhz();
            return _fallbackGhz;
        }

        private static double ReadRegistryBaseGhz()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("~MHz");
                        if (v != null) return Math.Round(Convert.ToDouble(v, CultureInfo.InvariantCulture) / 1000.0, 2);
                    }
                }
            }
            catch { }
            return 0;
        }

        // ===================== 内存 =====================

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

        private void ReadMemory(PerfSample s)
        {
            var st = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (!GlobalMemoryStatusEx(ref st) || st.ullTotalPhys == 0) return;
            double total = st.ullTotalPhys;
            double avail = st.ullAvailPhys;
            s.MemTotalGb = total / 1073741824.0;
            s.MemAvailGb = avail / 1073741824.0;
            s.MemUsedGb = (total - avail) / 1073741824.0;
            s.MemPercent = Clamp01((total - avail) / total) * 100.0;
        }

        // ===================== 网络 =====================

        private void ReadNetwork(PerfSample s)
        {
            long now = Stopwatch.GetTimestamp();
            double refreshSec = 5.0;
            if (_nics == null || (now - _nicsStamp) / (double)Stopwatch.Frequency >= refreshSec)
            {
                try
                {
                    var list = new List<NetworkInterface>();
                    long speed = 0;
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up) continue;
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        list.Add(ni);
                        try
                        {
                            if (ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel && ni.Speed > speed) speed = ni.Speed;
                        }
                        catch { }
                    }
                    _nics = list.ToArray();
                    _nicsSpeed = speed;
                    _nicsStamp = now;
                }
                catch (Exception ex)
                {
                    if (_debug) Log.Error("PerfSampler.ReadNetwork/枚举", ex);
                    _nics = null;
                }
            }

            long rx = 0, tx = 0;
            if (_nics != null)
            {
                foreach (var ni in _nics)
                {
                    try
                    {
                        var stats = ni.GetIPStatistics();
                        rx += stats.BytesReceived;
                        tx += stats.BytesSent;
                    }
                    catch
                    {
                        // 网卡刚掉线：下一次重枚举
                        _nics = null;
                    }
                }
            }

            if (_prevRx >= 0 && _prevNetStamp > 0)
            {
                double dt = (now - _prevNetStamp) / (double)Stopwatch.Frequency;
                if (dt > 0.2 && dt < 30)
                {
                    s.NetDownBps = Math.Max(0, rx - _prevRx) / dt;
                    s.NetUpBps = Math.Max(0, tx - _prevTx) / dt;
                    s.Ready = true;
                }
            }
            _prevRx = rx;
            _prevTx = tx;
            _prevNetStamp = now;
            s.NetLinkMbps = _nicsSpeed > 0 ? _nicsSpeed / 1000000.0 : 0;
        }

        // ===================== PDH：磁盘 / GPU =====================

        [StructLayout(LayoutKind.Explicit)]
        private struct PDH_FMT_COUNTERVALUE
        {
            [FieldOffset(0)] public uint CStatus;
            [FieldOffset(8)] public double DoubleValue;
            [FieldOffset(8)] public long LargeValue;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PDH_FMT_COUNTERVALUE_ITEM
        {
            public IntPtr Name;
            public PDH_FMT_COUNTERVALUE Value;
        }

        private const uint PdhFmtDouble = 0x00000200;
        private const uint PdhMoreData = 0x800007D2;

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounter(IntPtr query, string fullPath, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

        // 必须用 W 版本：数组里 szName 是宽字符，用 ANSI 版本读出来是乱码（GPU 实例名就筛不到了）。
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, out uint bufferSize, out uint itemCount, IntPtr buffer);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);

        private void TryOpenPdh()
        {
            try
            {
                IntPtr q;
                uint hr = PdhOpenQuery(null, IntPtr.Zero, out q);
                if (hr != 0)
                {
                    if (_debug) Log.Write("[perf] PdhOpenQuery 失败 hr=0x" + hr.ToString("X8"));
                    return;
                }
                _query = q;
                _cDiskRead = AddCounter(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
                _cDiskWrite = AddCounter(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
                _cDiskTime = AddCounter(@"\PhysicalDisk(_Total)\% Disk Time");
                _cGpuEngine = AddCounter(@"\GPU Engine(*)\Utilization Percentage");
                _cGpuMem = AddCounter(@"\GPU Adapter Memory(*)\Dedicated Usage");
                PdhCollectQueryData(_query);   // 先采一帧，速率计数器才有基线
            }
            catch (Exception ex)
            {
                Log.Error("PerfSampler.TryOpenPdh", ex);
            }
        }

        private IntPtr AddCounter(string path)
        {
            IntPtr c;
            uint hr = PdhAddEnglishCounter(_query, path, IntPtr.Zero, out c);
            if (hr != 0)
            {
                if (_debug) Log.Write("[perf] 计数器不可用: " + path + " hr=0x" + hr.ToString("X8"));
                return IntPtr.Zero;
            }
            return c;
        }

        private void ClosePdh()
        {
            _cDiskRead = _cDiskWrite = _cDiskTime = _cGpuEngine = _cGpuMem = IntPtr.Zero;
            if (_query != IntPtr.Zero)
            {
                try { PdhCloseQuery(_query); } catch { }
                _query = IntPtr.Zero;
            }
        }

        private void CollectPdh()
        {
            if (_query == IntPtr.Zero) return;
            try { PdhCollectQueryData(_query); } catch { }
        }

        private void ReadDisk(PerfSample s)
        {
            if (_query == IntPtr.Zero) return;
            s.DiskReadBps = ReadSingle(_cDiskRead);
            s.DiskWriteBps = ReadSingle(_cDiskWrite);
            s.DiskActivePercent = Math.Min(100.0, Math.Max(0.0, ReadSingle(_cDiskTime)));
        }

        private static double ReadSingle(IntPtr counter)
        {
            if (counter == IntPtr.Zero) return 0;
            uint type;
            PDH_FMT_COUNTERVALUE v;
            if (PdhGetFormattedCounterValue(counter, PdhFmtDouble, out type, out v) != 0) return 0;
            if (v.CStatus != 0) return 0;
            double d = v.DoubleValue;
            if (double.IsNaN(d) || double.IsInfinity(d) || d < 0) return 0;
            return d;
        }

        private void ReadGpu(PerfSample s)
        {
            if (_query == IntPtr.Zero) return;
            s.GpuTotalGb = _gpuTotalBytes / 1073741824.0;

            // 引擎利用率：只统计所选显卡的实例，按引擎类型分组求和后取最忙的一组（和任务管理器一致）。
            double busy = 0;
            var items = ReadArray(_cGpuEngine);
            if (items != null)
            {
                var groups = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var it in items)
                {
                    string name = it.Name;
                    if (string.IsNullOrEmpty(name)) continue;
                    if (_gpuLuidKey != null && name.IndexOf(_gpuLuidKey, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (it.Status != 0) continue;
                    double v = it.Value;
                    if (double.IsNaN(v) || v < 0) continue;
                    string engine = EngineType(name);
                    double sum;
                    groups.TryGetValue(engine, out sum);
                    groups[engine] = sum + v;
                }
                foreach (var kv in groups) if (kv.Value > busy) busy = kv.Value;
                s.GpuPercent = Math.Min(100.0, busy);
            }

            // 显存占用：所选显卡的 Dedicated Usage（字节）
            var memItems = ReadArray(_cGpuMem);
            if (memItems != null && _gpuLuidKey != null)
            {
                foreach (var it in memItems)
                {
                    if (string.IsNullOrEmpty(it.Name)) continue;
                    if (!it.Name.StartsWith(_gpuLuidKey, StringComparison.OrdinalIgnoreCase)) continue;
                    if (it.Status != 0) continue;
                    double v = it.Value;
                    if (v > 0) s.GpuUsedGb = v / 1073741824.0;
                }
            }
        }

        private sealed class PdhItem
        {
            public string Name;
            public uint Status;
            public double Value;
        }

        /// <summary>
        /// 读 PDH 多实例计数器。**实例名必须在缓冲区还有效时复制成 string**：
        /// 之前把 PDH_FMT_COUNTERVALUE_ITEM.Name(IntPtr) 存进 List、等 FreeHGlobal 之后再
        /// PtrToStringUni，偶发 AccessViolationException 直接崩进程。
        /// </summary>
        private List<PdhItem> ReadArray(IntPtr counter)
        {
            if (counter == IntPtr.Zero) return null;
            try
            {
                uint size, count;
                uint hr = PdhGetFormattedCounterArray(counter, PdhFmtDouble, out size, out count, IntPtr.Zero);
                if (hr != PdhMoreData || size == 0 || count == 0) return null;
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    hr = PdhGetFormattedCounterArray(counter, PdhFmtDouble, out size, out count, buf);
                    if (hr != 0) return null;
                    int stride = Marshal.SizeOf(typeof(PDH_FMT_COUNTERVALUE_ITEM));
                    long bufStart = buf.ToInt64();
                    long bufEnd = bufStart + size;
                    var list = new List<PdhItem>((int)count);
                    for (int i = 0; i < count; i++)
                    {
                        var raw = (PDH_FMT_COUNTERVALUE_ITEM)Marshal.PtrToStructure(
                            new IntPtr(bufStart + i * stride), typeof(PDH_FMT_COUNTERVALUE_ITEM));
                        string name = "";
                        try
                        {
                            // 自己按缓冲区边界读 UTF-16 Z 串：不信任指针范围，也不依赖 PtrToStringUni 的"扫到 0 为止"
                            long p = raw.Name.ToInt64();
                            if (p >= bufStart && p + 1 < bufEnd) name = ReadUniZ(p, bufEnd);
                        }
                        catch { }
                        list.Add(new PdhItem { Name = name, Status = raw.Value.CStatus, Value = raw.Value.DoubleValue });
                    }
                    return list;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            catch (Exception ex)
            {
                if (_debug) Log.Error("PerfSampler.ReadArray", ex);
                return null;
            }
        }

        private static string ReadUniZ(long address, long bufEnd)
        {
            var sb = new System.Text.StringBuilder(64);
            for (long p = address; p + 1 < bufEnd && sb.Length < 512; p += 2)
            {
                char c = (char)Marshal.ReadInt16(new IntPtr(p));
                if (c == '\0') break;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string EngineType(string instance)
        {
            int i = instance.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
            // 不同 provider 给的大小写不一致（3d / 3D），统一小写再分组，否则同名引擎会被拆开取 max。
            return i >= 0 ? instance.Substring(i + 8).ToLowerInvariant() : "other";
        }

        // ===================== DXGI：选显卡 + 显存总量 =====================

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public LUID AdapterLuid;
            public uint Flags;
        }

        [DllImport("dxgi.dll", ExactSpelling = true)]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1Delegate(IntPtr self, uint index, out IntPtr adapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1Delegate(IntPtr self, out DXGI_ADAPTER_DESC1 desc);

        private void EnsureGpuInfo()
        {
            if (_gpuInitTried) return;
            _gpuInitTried = true;
            try
            {
                var best = PickAdapter();
                if (best != null)
                {
                    _gpuLuidKey = "luid_0x" + ((uint)best.Value.High).ToString("x8") + "_0x" + best.Value.Low.ToString("x8");
                    _gpuTotalBytes = best.Value.Vram;
                    GpuName = best.Value.Name;
                    if (_debug) Log.Write("[perf] GPU=" + best.Value.Name + " luid=" + _gpuLuidKey + " vram=" + _gpuTotalBytes);
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Error("PerfSampler.EnsureGpuInfo", ex);
            }
            // DXGI 失败：退到注册表里的显存总量（没有 LUID 就不筛实例，利用率取所有适配器）
            _gpuTotalBytes = ReadRegistryVram();
            if (_debug) Log.Write("[perf] DXGI 不可用，退注册表 vram=" + _gpuTotalBytes);
        }

        private struct AdapterPick
        {
            public string Name;
            public uint Low;
            public int High;
            public ulong Vram;
        }

        private static AdapterPick? PickAdapter()
        {
            Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            IntPtr factory;
            if (CreateDXGIFactory1(ref iid, out factory) != 0 || factory == IntPtr.Zero) return null;
            try
            {
                IntPtr vtable = Marshal.ReadIntPtr(factory);
                IntPtr enumPtr = Marshal.ReadIntPtr(vtable, 12 * IntPtr.Size);
                var enumDel = (EnumAdapters1Delegate)Marshal.GetDelegateForFunctionPointer(enumPtr, typeof(EnumAdapters1Delegate));

                AdapterPick? best = null;
                for (uint i = 0; i < 8; i++)
                {
                    IntPtr adapter;
                    if (enumDel(factory, i, out adapter) != 0) break;
                    try
                    {
                        IntPtr avt = Marshal.ReadIntPtr(adapter);
                        IntPtr descPtr = Marshal.ReadIntPtr(avt, 10 * IntPtr.Size);
                        var descDel = (GetDesc1Delegate)Marshal.GetDelegateForFunctionPointer(descPtr, typeof(GetDesc1Delegate));
                        DXGI_ADAPTER_DESC1 desc;
                        if (descDel(adapter, out desc) != 0) continue;
                        if ((desc.Flags & 2) != 0) continue; // DXGI_ADAPTER_FLAG_SOFTWARE
                        ulong vram = desc.DedicatedVideoMemory.ToUInt64();
                        if (vram == 0) continue;
                        var pick = new AdapterPick
                        {
                            Name = desc.Description,
                            Low = desc.AdapterLuid.LowPart,
                            High = desc.AdapterLuid.HighPart,
                            Vram = vram
                        };
                        if (best == null || vram > best.Value.Vram) best = pick;
                    }
                    finally
                    {
                        Marshal.Release(adapter);
                    }
                }
                return best;
            }
            finally
            {
                Marshal.Release(factory);
            }
        }

        private static ulong ReadRegistryVram()
        {
            ulong best = 0;
            try
            {
                using (var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (root == null) return 0;
                    foreach (string sub in root.GetSubKeyNames())
                    {
                        using (var k = root.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            object v = k.GetValue("HardwareInformation.qwMemorySize");
                            if (v == null) continue;
                            ulong bytes = 0;
                            if (v is long) bytes = (ulong)(long)v;
                            else if (v is int) bytes = (ulong)(int)v;
                            else
                            {
                                var arr = v as byte[];
                                if (arr != null && arr.Length >= 8) bytes = BitConverter.ToUInt64(arr, 0);
                            }
                            if (bytes > best) best = bytes;
                        }
                    }
                }
            }
            catch { }
            return best;
        }

        // ===================== 进程排行 =====================

        private void ReadProcesses(PerfSample s)
        {
            long now = Stopwatch.GetTimestamp();
            double elapsed = _prevProcStamp > 0 ? (now - _prevProcStamp) / (double)Stopwatch.Frequency : 0;

            // 每 2 秒重算一次（枚举全部进程 + 读 CPU 时间是这个采样器里最贵的一步）
            if (!_procPrimed)
            {
                PrimeProcesses();
                s.CpuTop = _lastCpuTop;
                s.MemTop = _lastMemTop;
                return;
            }
            if (_tick % 2 != 1)   // 第一帧 prime 后，第 2 帧（tick=1）算一次，之后隔一帧
            {
                s.CpuTop = _lastCpuTop;
                s.MemTop = _lastMemTop;
                return;
            }

            try
            {
                var current = new Dictionary<int, TimeSpan>();
                var agg = new Dictionary<string, ProcAgg>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        string name = p.ProcessName;
                        if (string.IsNullOrEmpty(name)) continue;
                        TimeSpan cpu;
                        try { cpu = p.TotalProcessorTime; } catch { cpu = TimeSpan.Zero; }
                        current[p.Id] = cpu;

                        TimeSpan prev;
                        double deltaSec = 0;
                        if (_procPrev.TryGetValue(p.Id, out prev))
                        {
                            var d = cpu - prev;
                            if (d > TimeSpan.Zero) deltaSec = d.TotalSeconds;
                        }
                        long ws = 0;
                        try { ws = p.WorkingSet64; } catch { }

                        ProcAgg entry;
                        if (!agg.TryGetValue(name, out entry)) entry = new ProcAgg { Name = name, Pid = p.Id };
                        entry.CpuSec += deltaSec;
                        entry.WorkingSet += Math.Max(0, ws);
                        agg[name] = entry;
                    }
                    catch
                    {
                        // 进程可能刚好退出/无权限，跳过
                    }
                    finally
                    {
                        try { p.Dispose(); } catch { }
                    }
                }

                _procPrev.Clear();
                foreach (var kv in current) _procPrev[kv.Key] = kv.Value;
                _prevProcStamp = now;

                int cores = _coreCount;
                double norm = elapsed > 0.2 ? 100.0 / (elapsed * cores) : 0;
                var cpuList = agg.Values
                    .Select(a => new ProcessUsage
                    {
                        Name = a.Name,
                        Value = a.CpuSec * norm,
                        Path = null,
                        Pid = a.Pid
                    })
                    .Where(u => u.Value > 0.05)
                    .OrderByDescending(u => u.Value)
                    .Take(4)
                    .ToArray();
                var memList = agg.Values
                    .Select(a => new ProcessUsage { Name = a.Name, Value = a.WorkingSet, Pid = a.Pid })
                    .Where(u => u.Value > 0)
                    .OrderByDescending(u => u.Value)
                    .Take(4)
                    .ToArray();

                ResolvePaths(cpuList);
                ResolvePaths(memList);
                _lastCpuTop = cpuList;
                _lastMemTop = memList;
                s.CpuTop = cpuList;
                s.MemTop = memList;
            }
            catch (Exception ex)
            {
                if (_debug) Log.Error("PerfSampler.ReadProcesses", ex);
                s.CpuTop = _lastCpuTop;
                s.MemTop = _lastMemTop;
            }
        }

        private void PrimeProcesses()
        {
            try
            {
                _procPrev.Clear();
                foreach (var p in Process.GetProcesses())
                {
                    try { _procPrev[p.Id] = p.TotalProcessorTime; }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }
            _prevProcStamp = Stopwatch.GetTimestamp();
            _procPrimed = true;
        }

        private readonly Dictionary<string, string> _pathByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private void ResolvePaths(ProcessUsage[] list)
        {
            foreach (var u in list)
            {
                if (u == null || string.IsNullOrEmpty(u.Name)) continue;
                string cached;
                if (_pathByName.TryGetValue(u.Name, out cached))
                {
                    u.Path = string.IsNullOrEmpty(cached) ? null : cached;
                    continue;
                }
                string path = null;
                try
                {
                    using (var p = Process.GetProcessById(u.Pid))
                    {
                        try { path = p.MainModule.FileName; } catch { }
                    }
                }
                catch { }
                _pathByName[u.Name] = path ?? "";
                u.Path = path;
            }
        }

        private sealed class ProcAgg
        {
            public string Name;
            public int Pid;
            public double CpuSec;
            public long WorkingSet;
        }

        private static double Clamp01(double v)
        {
            if (v < 0) return 0;
            if (v > 1) return 1;
            return v;
        }
    }
}
