using System;
using System.Diagnostics;
using System.Windows.Media;

namespace Island
{
    /// <summary>
    /// 动画帧率探针：用 CompositionTarget.Rendering 的回调间隔统计帧数与掉帧。
    /// 只在 ISLAND_PERF=1 时输出，避免平时刷日志。
    /// </summary>
    internal static class PerfProbe
    {
        private static readonly bool Enabled = Environment.GetEnvironmentVariable("ISLAND_PERF") == "1";
        private static bool _running;
        private static string _tag;
        private static long _lastTicks;
        private static int _frames;
        private static double _sumMs;
        private static double _maxMs;
        private static bool _hooked;

        public static void Hook()
        {
            if (!Enabled || _hooked) return;
            _hooked = true;
            CompositionTarget.Rendering += OnRendering;
        }

        public static void Begin(string tag)
        {
            if (!Enabled) return;
            _tag = tag;
            _running = true;
            _lastTicks = 0;
            _frames = 0;
            _sumMs = 0;
            _maxMs = 0;
        }

        public static void End()
        {
            if (!Enabled || !_running) return;
            _running = false;
            double avg = _frames > 0 ? _sumMs / _frames : 0;
            double fps = avg > 0 ? 1000.0 / avg : 0;
            Log.Write(string.Format("PERF[{0}] frames={1} avg={2:0.0}ms max={3:0.0}ms fps={4:0}", _tag, _frames, avg, _maxMs, fps));
        }

        private static void OnRendering(object sender, EventArgs e)
        {
            if (!_running) return;
            long now = Stopwatch.GetTimestamp();
            if (_lastTicks != 0)
            {
                double ms = (now - _lastTicks) * 1000.0 / Stopwatch.Frequency;
                _frames++;
                _sumMs += ms;
                if (ms > _maxMs) _maxMs = ms;
            }
            _lastTicks = now;
        }
    }
}
