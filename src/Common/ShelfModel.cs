using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Island
{
    /// <summary>
    /// 置物架的持久化数据：**只存路径，不复制文件**（Daozai 同款语义：文件在哪儿还在哪儿）。
    /// 放在 settings.json 的 "shelf" 节点下，由 <see cref="ShelfStore"/> 读写。
    /// </summary>
    internal sealed class ShelfData
    {
        [JsonPropertyName("items")]
        public List<string> Items { get; set; } = new List<string>();
    }

    /// <summary>
    /// 剪贴板历史的持久化数据：只存文字（图片/文件不记录），明文保存在本机 settings.json。
    /// 放在 "clipboard" 节点下，由 <see cref="ClipboardStore"/> 读写。
    /// </summary>
    internal sealed class ClipboardData
    {
        [JsonPropertyName("items")]
        public List<ClipItemData> Items { get; set; } = new List<ClipItemData>();
    }

    internal sealed class ClipItemData
    {
        [JsonPropertyName("text")] public string Text { get; set; } = "";
        /// <summary>本地时间 HH:MM（和 Daozai 一样只显示时刻，不存完整日期）。</summary>
        [JsonPropertyName("at")] public string At { get; set; } = "";
        /// <summary>固定：清空最近记录时保留，排在最前面。</summary>
        [JsonPropertyName("pinned")] public bool Pinned { get; set; }
    }
}
