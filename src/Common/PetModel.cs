using System;

namespace Island
{
    /// <summary>
    /// 吉祥物"两只眼睛"的状态（参考 Daozai PetState，去掉本程序还没做的功能）：
    /// Awake 默认 / Curious 光标在岛上 / Waking 睡醒 / Happy 任务完成反馈 /
    /// Worried 桥接离线或等你处理 / Dozing 发呆 / Sleeping 睡着。
    /// </summary>
    internal enum PetState
    {
        Awake,
        Curious,
        Waking,
        Happy,
        Worried,
        Dozing,
        Sleeping
    }

    /// <summary>12 组表情（参考 Daozai Expression，顺序与 Daozai 一致）。</summary>
    internal enum PetExpression
    {
        Wink,
        Smug,
        Blush,
        Delighted,
        SideGlance,
        Praised,
        Heart,
        Giggle,
        ShyPeek,
        Scan,
        Peek,
        Search
    }

    internal static class PetExpressions
    {
        public static readonly PetExpression[] All =
        {
            PetExpression.Wink, PetExpression.Smug, PetExpression.Blush, PetExpression.Delighted,
            PetExpression.SideGlance, PetExpression.Praised, PetExpression.Heart, PetExpression.Giggle,
            PetExpression.ShyPeek, PetExpression.Scan, PetExpression.Peek, PetExpression.Search
        };

        /// <summary>闲置时随机播的（参考 Daozai idle 池）。</summary>
        public static readonly PetExpression[] IdlePool =
        {
            PetExpression.Scan, PetExpression.Delighted, PetExpression.Peek, PetExpression.Smug,
            PetExpression.Search, PetExpression.Giggle, PetExpression.Praised, PetExpression.ShyPeek
        };

        /// <summary>光标碰到岛时回应的（参考 Daozai hover 池）。</summary>
        public static readonly PetExpression[] HoverPool =
        {
            PetExpression.Wink, PetExpression.Blush, PetExpression.SideGlance, PetExpression.ShyPeek
        };

        /// <summary>任务完成时的反馈池；Daozai 的比心属于"喝水"反馈，这里挪到完成任务用，保证 12 组都能看到。</summary>
        public static readonly PetExpression[] HappyPool =
        {
            PetExpression.Praised, PetExpression.Smug, PetExpression.Delighted, PetExpression.Giggle, PetExpression.Heart
        };

        /// <summary>Daozai 的序列图时长：前 9 组 2.92s，Scan/Peek/Search 三组 3.46s。</summary>
        public static double Duration(PetExpression e)
        {
            return (int)e >= (int)PetExpression.Scan ? 3.46 : 2.92;
        }

        public static string Key(PetExpression e)
        {
            switch (e)
            {
                case PetExpression.Wink: return "wink";
                case PetExpression.Smug: return "smug";
                case PetExpression.Blush: return "blush";
                case PetExpression.Delighted: return "delighted";
                case PetExpression.SideGlance: return "side-glance";
                case PetExpression.Praised: return "praised";
                case PetExpression.Heart: return "heart";
                case PetExpression.Giggle: return "giggle";
                case PetExpression.ShyPeek: return "shy-peek";
                case PetExpression.Scan: return "scan";
                case PetExpression.Peek: return "peek";
                default: return "search";
            }
        }
    }

    /// <summary>一只眼睛：胶囊（height）或弯弧（spread/curve），tilt/y 是姿态微调，单位都是 48×30 设计坐标。</summary>
    internal struct PetEye
    {
        public double Height;
        public double Spread;
        public double Curve;
        public double Tilt;
        public double X;
        public double Y;

        public static PetEye Open(double height) { return new PetEye { Height = height }; }
        public static PetEye Arc(double spread, double curve) { return new PetEye { Spread = spread, Curve = curve }; }
    }

    internal enum PetMouth { None, Smile, Laugh, Flat, SmallO }

    internal enum PetEffect
    {
        None,
        GoldStarLeft,
        GoldStarRight,
        GoldStars,
        PurpleStar,
        Heart,
        BlushLines,
        Exclaim,
        SleepZ,
        SleepZZ
    }

    /// <summary>一帧吉祥物画面（控制器算好，PetView 只负责画）。</summary>
    internal struct PetFrame
    {
        public PetEye Left;
        public PetEye Right;
        public PetMouth Mouth;
        public double Blush;          // 0..1 腮红
        public bool BlushLines;       // 斜线腮红（偷笑/斜眼）
        public double BodyY;          // 整体上下浮动（设计坐标）
        public PetEffect Effect;
        public double EffectPhase;    // 0..1：爱心上升/星星呼吸/感叹号脉冲
        public double Alpha;          // 0..1（淡入淡出）
    }
}
