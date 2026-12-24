using System.Windows;

namespace Island
{
    /// <summary>
    /// 展开面板里的一页。后续新增功能（系统性能、置物架）都实现这个接口，
    /// 页面自己管"可见/隐藏"时的资源（隐藏时应该停掉采样、定时器）。
    /// </summary>
    internal interface IPage
    {
        string Id { get; }
        string Title { get; }

        /// <summary>构建视觉树（只调一次）。</summary>
        FrameworkElement Build(IslandContext context);

        /// <summary>每秒收到一次新快照；隐藏时也可能被调用，页面自己要判断是否处理。</summary>
        void Update(StatusSnapshot snapshot);

        /// <summary>页面是否正在显示（面板展开且是当前页）。隐藏时应停掉内部定时器/采样。</summary>
        bool IsVisible { get; set; }

        /// <summary>页面内容需要的总高度（DIP），面板高度动画用它。</summary>
        double DesiredHeight { get; }
    }
}
