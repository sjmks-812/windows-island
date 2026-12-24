using System;
using System.Text.Json.Serialization;

namespace Island
{
    /// <summary>
    /// 岛在屏幕上的位置（settings.json 的顶层 <c>position</c> 节点）。
    ///
    /// **为什么不放进 <see cref="IslandConfig"/>**：它不是"外观参数"，也不参与设置里的「恢复默认」
    /// （用户按了恢复默认，位置应该留在原地）；把它当壳状态用 <see cref="SettingsStore"/> 单独存一档最省事。
    ///
    /// 坐标模型是**相对偏移**，不是绝对坐标：
    /// <list type="bullet">
    /// <item><see cref="OffsetX"/>：胶囊/面板中心相对**该显示器水平中心**的偏移（DIP，正 = 右）。</item>
    /// <item><see cref="OffsetY"/>：窗口顶边相对**默认贴顶位置**的偏移（DIP，正 = 下）。</item>
    /// <item><see cref="Monitor"/>：目标显示器设备名（<c>MONITORINFOEX.szDevice</c>，形如 <c>\\.\DISPLAY1</c>）。
    ///       空字符串 = 不指定（回落主屏。「跟随光标所在屏幕」开着时由光标决定目标屏）。</item>
    /// </list>
    ///
    /// 用「中心偏移」而不是「左边缘偏移」：用户把「展开宽度」从 424 改到 600 之后，
    /// 胶囊中心不会横向漂移（窗口宽度变了，左边缘一定会变）。
    /// 默认 0,0 就是加这个功能之前的行为，老配置不需要迁移。
    /// </summary>
    internal sealed class IslandPosition
    {
        /// <summary>偏移绝对值上限（DIP）。手改 settings.json 写成 1e9 也不该把岛丢到几万像素外。</summary>
        public const double MaxOffsetDip = 20000.0;

        [JsonPropertyName("monitor")] public string Monitor { get; set; } = "";
        [JsonPropertyName("offset_x")] public double OffsetX { get; set; }
        [JsonPropertyName("offset_y")] public double OffsetY { get; set; }

        /// <summary>是否就是"顶部居中、不指定屏幕"（托盘复位后应该回到这个状态）。计算属性，不写进配置文件。</summary>
        [JsonIgnore]
        public bool IsDefault
        {
            get { return string.IsNullOrEmpty(Monitor) && OffsetX == 0 && OffsetY == 0; }
        }

        /// <summary>
        /// 把坏值归零：<c>NaN</c>/<c>Infinity</c>/<c>|offset| &gt; 20000</c> 一律清零。
        /// 导入配置文件时也走这里（坏文件不能把岛挪到屏幕外几万像素的地方）。
        /// 空 monitor 合法（= 主屏），不做白名单校验——显示器名字在不同机器上不一样，校验了反而搬不过去。
        /// </summary>
        public void Normalize()
        {
            OffsetX = FiniteOrZero(OffsetX);
            OffsetY = FiniteOrZero(OffsetY);
            Monitor = (Monitor ?? "").Trim();
        }

        private static double FiniteOrZero(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return 0;
            if (v < -MaxOffsetDip || v > MaxOffsetDip) return 0;
            return v;
        }

        /// <summary>日志/关于页用的简短描述。</summary>
        public override string ToString()
        {
            return (string.IsNullOrEmpty(Monitor) ? "主屏" : Monitor)
                + " " + OffsetX.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)
                + "," + OffsetY.ToString("F0", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
