using System;
using System.Windows;

namespace Island
{
    /// <summary>页面拿得到的上下文：状态快照、设置、DPI、共享性能采样。页面不要直接碰窗口内部。</summary>
    internal sealed class IslandContext
    {
        public StatusSnapshot Snapshot { get; set; }
        public SettingsStore Settings { get; set; }
        public Func<double> DpiScale { get; set; }
        /// <summary>全程序共享的性能采样调度（性能页与收起性能胶囊共用）。</summary>
        public PerfHub Perf { get; set; }
        /// <summary>无线设备轮询调度（蓝牙设备 + 电量）；页面不可见时不跑。</summary>
        public WirelessHub Wireless { get; set; }
        /// <summary>置物架（文件中转）数据：只存路径，页面/壳共用同一个实例。</summary>
        public ShelfStore Shelf { get; set; }
        /// <summary>剪贴板历史数据：监听器写入，置物架页的「剪贴板」分栏读取。</summary>
        public ClipboardStore Clipboard { get; set; }
        /// <summary>微信消息历史（只在内存）：监听器写入，「消息」页读取。</summary>
        public WeChatStore WeChat { get; set; }
        /// <summary>进度页"点一行 → 跳 DSH 会话"的唯一实现（URL 只在那里拼装）。</summary>
        public DshLauncher Dsh { get; set; }
    }
}
