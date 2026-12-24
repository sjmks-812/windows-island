using System;
using System.Windows.Media;

namespace Island
{
    /// <summary>收起态提示条左边的图标种类：状态点 / 微信 / 蓝牙。</summary>
    internal enum IslandNoticeIcon
    {
        Dot = 0,
        WeChat = 1,
        Bluetooth = 2
    }

    /// <summary>
    /// 收起态"提示条"的一条事件（无线设备连接/低电、微信新消息…）。
    /// 提示条会临时顶掉任务/性能胶囊，几秒后还原；队列由 <see cref="IslandWindow"/> 统一管理。
    /// 纯数据，不含视觉元素。
    /// </summary>
    internal sealed class IslandNotice
    {
        public string Title = "";
        public string Detail = "";
        public Color Accent = Colors.White;
        public IslandNoticeIcon Icon = IslandNoticeIcon.Dot;

        /// <summary>停留时长（毫秒）。</summary>
        public int DisplayMs = 3200;

        /// <summary>点击提示条时的动作（例如"打开微信"）；null 表示只显示。</summary>
        public Action OnClick;

        /// <summary>日志前缀（排障时能看出这条是谁产生的）。</summary>
        public string Tag = "";
    }
}
