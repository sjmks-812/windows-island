using System;
using System.Windows;
using System.Windows.Threading;

namespace Island
{
    /// <summary>
    /// 吉祥物"两只眼睛"的大脑：状态机 + 表情调度 + 眨眼/视线/打瞌睡。
    /// 参考 Daozai pet.rs / pet_expressions.rs 的行为，去掉本程序还没做的功能
    /// （喝水反馈 Satisfied、听歌 Music、番茄钟 Focused）。
    ///
    /// 省 CPU：没有连续动画帧时把节拍降到 500ms 只做状态轮询；表情/睡醒/眨眼时短时间升到 80ms；
    /// 打瞌睡/睡着用 300ms（只需 z 慢慢飘）。
    /// </summary>
    internal sealed class PetController : IDisposable
    {
        private readonly PetView _view;
        private readonly DispatcherTimer _timer = new DispatcherTimer();
        private readonly Random _rand = new Random();

        private PetState _state = PetState.Awake;
        private bool _enabled = true;
        private bool _shown;
        private bool _hovered;
        private bool _wasHovered;
        private bool _worried;
        private bool _animations = true;

        private double _now;
        private double _lastTick;
        private double _stateAge;
        private double _idleSeconds;
        private double _lastIdle;

        private PetExpression? _clip;
        private double _clipTime;
        private double _clipDuration;
        private double _wait = 4.0;
        private double _cooldownUntil;
        private readonly int[] _next = new int[4];
        private static readonly bool DebugLog = Environment.GetEnvironmentVariable("ISLAND_DEBUG_PET") == "1";

        private double _blinkStart = -100;
        private double _nextBlink;

        private double _gazeX;
        private double _gazeY;

        private double _reactionUntil;
        private double _wakingUntil;

        // 启动招呼（见 ReactStartup）：睁眼结束后那一刻播一组欢迎表情
        private double _greetAt;
        private const double StartupWakeSeconds = 1.05;

        private PetFrame _lastFrame;
        private bool _hasLastFrame;

        private bool _demo;
        private PetState _demoState;
        private PetExpression? _demoExpression;
        private double _demoPhase = -1;

        public PetController(PetView view)
        {
            _view = view;
            _timer.Tick += (s, e) => Tick();
            _nextBlink = Now + 2.0 + _rand.NextDouble() * 2.7;
            try { _animations = SystemParameters.ClientAreaAnimation; } catch { _animations = true; }
        }

        private static double Now { get { return Environment.TickCount64 / 1000.0; } }

        // ================= 对外 =================

        /// <summary>每秒一次的快照：桥接离线 / 有待审批或待回答 → Worried（"需要你看一眼"）。</summary>
        public void Apply(StatusSnapshot snapshot, AgentInfo focus)
        {
            bool worried = snapshot == null || snapshot.IsOffline || (focus != null && focus.HasPending);
            if (worried == _worried) return;
            _worried = worried;
            Kick();
        }

        public void SetHovered(bool hovered)
        {
            if (hovered == _hovered) return;
            _hovered = hovered;
            Kick();
        }

        /// <summary>视线：设计坐标偏移（Daozai 约 ±3 / -1..1.5）。光标在动时立即重画，不额外跑定时器。</summary>
        public void SetGaze(double x, double y)
        {
            if (Math.Abs(x - _gazeX) + Math.Abs(y - _gazeY) < 0.12) return;
            _gazeX = x;
            _gazeY = y;
            if (_shown && !_demo && _clip == null
                && (_state == PetState.Awake || _state == PetState.Curious || _state == PetState.Worried))
                PushFrame();
        }

        /// <summary>任务完成：随机播一个"被夸/得意/惊喜/偷笑/比心"。</summary>
        public void ReactHappy()
        {
            if (!_enabled) return;
            var expr = Choose(2, PetExpressions.HappyPool);
            Play(expr);
            _reactionUntil = Now + PetExpressions.Duration(expr);
            _state = PetState.Happy;
            _stateAge = 0;
            Kick();
        }

        /// <summary>
        /// 启动 / 重启时的招呼：先像刚睡醒那样把眼睛一只只睁开（Waking，约 1 秒），
        /// 睁完播一组固定的欢迎表情（delighted，开眼笑 + 小跳），然后回到常态。
        /// 由 IslandWindow 在"胶囊从中间弹开"之后调用（只在程序启动时一次）。
        /// </summary>
        public void ReactStartup()
        {
            if (!_enabled) return;
            _wakingUntil = Now + StartupWakeSeconds;
            _greetAt = _wakingUntil;
            _state = PetState.Waking;
            _stateAge = 0;
            _clip = null;
            _lastIdle = 0;      // 别让"从睡眠中醒来"那条逻辑再叠一次 Waking
            Log.Write("盯盯：启动睁眼");
            Kick();
        }

        public void SetEnabled(bool enabled)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;
            if (!enabled) { _clip = null; _timer.Stop(); }
            else Kick();
        }

        /// <summary>整体显隐（窗口隐藏 / 收纳成性能胶囊 / 设置关掉吉祥物）。</summary>
        public void SetShown(bool shown)
        {
            if (_shown == shown) return;
            _shown = shown;
            if (!shown)
            {
                _timer.Stop();
                return;
            }
            _lastTick = Now;
            _nextBlink = Now + 2.0 + _rand.NextDouble() * 2.7;
            Kick();
        }

        /// <summary>调试（截图用）：ISLAND_PET_STATE=awake|curious|waking|happy|worried|dozing|sleeping；ISLAND_PET_EXPRESSION=wink|...；phase 固定表情进度。</summary>
        public void SetDemo(string state, string expression, double phase = -1)
        {
            if (!string.IsNullOrEmpty(state))
            {
                _demo = true;
                _demoState = ParseState(state);
            }
            if (!string.IsNullOrEmpty(expression))
            {
                PetExpression e;
                if (TryParseExpression(expression, out e))
                {
                    _demo = true;
                    _demoExpression = e;
                }
            }
            _demoPhase = phase;
            _lastTick = Now;
            Kick();
        }

        // ================= 节拍 =================

        private void Kick()
        {
            if (!_enabled || !_shown) { _timer.Stop(); return; }
            double now = Now;
            double dt = Math.Min(0.6, Math.Max(0.0, now - _lastTick));
            _lastTick = now;
            Step(now, dt);
        }

        private void Tick()
        {
            if (!_enabled || !_shown) { _timer.Stop(); return; }
            double now = Now;
            double dt = Math.Min(0.6, Math.Max(0.0, now - _lastTick));
            _lastTick = now;
            Step(now, dt);
        }

        private void Step(double now, double dt)
        {
            _now = now;
            _stateAge += dt;

            UpdateState(now, dt);
            UpdateClip(now, dt);
            PushFrame();
            UpdateTimerInterval(now);
        }

        private void UpdateState(double now, double dt)
        {
            double idle = Native.IdleSeconds();
            _idleSeconds = idle;

            if (!_demo && _lastIdle >= 45.0 && idle < 1.0 && (_state == PetState.Dozing || _state == PetState.Sleeping))
                _wakingUntil = now + 2.2;
            _lastIdle = idle;

            PetState state;
            if (_demo) state = _demoState;
            else if (now < _reactionUntil) state = PetState.Happy;
            else if (now < _wakingUntil) state = PetState.Waking;
            else if (_worried) state = PetState.Worried;
            else if (_hovered) state = PetState.Curious;
            else if (idle >= 180.0) state = PetState.Sleeping;
            else if (idle >= 45.0) state = PetState.Dozing;
            else state = PetState.Awake;

            if (state != _state)
            {
                _state = state;
                _stateAge = 0;
                if (state != PetState.Awake && state != PetState.Curious && state != PetState.Happy)
                    _clip = null;
            }

            // 启动招呼：睁眼刚结束的这一拍播欢迎表情（固定 delighted，和任务完成的随机池区分开）。
            // 放在状态判定之后：这一拍仍是 Waking，下一拍 _reactionUntil 生效切成 Happy。
            if (_greetAt > 0 && now >= _greetAt)
            {
                _greetAt = 0;
                if (!_demo)
                {
                    Play(PetExpression.Delighted);
                    _reactionUntil = now + PetExpressions.Duration(PetExpression.Delighted);
                    Log.Write("盯盯：开机打招呼 delighted");
                }
            }

            // 悬停反应：进入 Curious 的那一下，冷却结束且没有表情时回一个。
            if (!_demo && _hovered && !_wasHovered && _state == PetState.Curious && _clip == null && now >= _cooldownUntil)
            {
                Play(Choose(1, PetExpressions.HoverPool));
                _cooldownUntil = now + 6.0;
            }
            _wasHovered = _hovered;
        }

        private void UpdateClip(double now, double dt)
        {
            if (_demoExpression != null)
            {
                _clip = _demoExpression;
                _clipDuration = PetExpressions.Duration(_demoExpression.Value);
                _clipTime = _demoPhase >= 0
                    ? Math.Min(0.999, _demoPhase) * _clipDuration
                    : now % _clipDuration;
                return;
            }
            if (_clip != null)
            {
                _clipTime += dt;
                if (_clipTime >= _clipDuration)
                {
                    _clip = null;
                    // 一轮表情约 3 秒；空闲间隔 4–10 秒（平均约 10 秒换一个，比 Daozai 的 22–31 秒勤快）
                    _wait = 4.0 + (_next[0] % 4) * 2.0;
                    if (DebugLog) Log.Write("盯盯表情结束，安静 " + _wait.ToString("0") + "s");
                }
            }

            if (_clip != null || _demo) return;

            if (_state == PetState.Awake && _animations)
            {
                _wait -= dt;
                if (_wait <= 0) Play(Choose(0, PetExpressions.IdlePool));
            }
        }

        private void Play(PetExpression expr)
        {
            _clip = expr;
            _clipTime = 0;
            _clipDuration = PetExpressions.Duration(expr);
            if (DebugLog) Log.Write("盯盯表情 " + PetExpressions.Key(expr) + " (" + _clipDuration.ToString("0.0") + "s)");
        }

        private PetExpression Choose(int bucket, PetExpression[] pool)
        {
            var e = pool[_next[bucket] % pool.Length];
            _next[bucket] = _next[bucket] + 1;
            return e;
        }

        private void UpdateTimerInterval(double now)
        {
            bool blinkDone = now - _blinkStart > 0.25;
            bool fast = _clip != null || _state == PetState.Waking || _state == PetState.Happy || !blinkDone;
            bool slow = _state == PetState.Dozing || _state == PetState.Sleeping;
            int ms = _clip != null || _state == PetState.Happy ? 120 : (fast ? 100 : (slow ? 400 : 1000));
            if ((int)_timer.Interval.TotalMilliseconds != ms) _timer.Interval = TimeSpan.FromMilliseconds(ms);
            if (!_timer.IsEnabled) _timer.Start();
        }

        /// <summary>只在画面真的变了才 InvalidateVisual：静止时分层窗口一次重绘都不做（透明窗软件合成很贵）。</summary>
        private void PushFrame()
        {
            var frame = BuildFrame();
            if (_hasLastFrame && SameFrame(_lastFrame, frame)) return;
            _lastFrame = frame;
            _hasLastFrame = true;
            _view.SetFrame(frame);
        }

        private static bool SameFrame(PetFrame a, PetFrame b)
        {
            const double eps = 0.004;
            return Math.Abs(a.Left.Height - b.Left.Height) < eps
                && Math.Abs(a.Left.Spread - b.Left.Spread) < eps
                && Math.Abs(a.Left.Curve - b.Left.Curve) < eps
                && Math.Abs(a.Left.Tilt - b.Left.Tilt) < eps
                && Math.Abs(a.Left.X - b.Left.X) < eps
                && Math.Abs(a.Left.Y - b.Left.Y) < eps
                && Math.Abs(a.Right.Height - b.Right.Height) < eps
                && Math.Abs(a.Right.Spread - b.Right.Spread) < eps
                && Math.Abs(a.Right.Curve - b.Right.Curve) < eps
                && Math.Abs(a.Right.Tilt - b.Right.Tilt) < eps
                && Math.Abs(a.Right.X - b.Right.X) < eps
                && Math.Abs(a.Right.Y - b.Right.Y) < eps
                && a.Mouth == b.Mouth
                && Math.Abs(a.Blush - b.Blush) < 0.01
                && a.BlushLines == b.BlushLines
                && Math.Abs(a.BodyY - b.BodyY) < eps
                && a.Effect == b.Effect
                && Math.Abs(a.EffectPhase - b.EffectPhase) < 0.002
                && Math.Abs(a.Alpha - b.Alpha) < 0.01;
        }

        // ================= 画面 =================

        private PetFrame BuildFrame()
        {
            PetFrame f;
            if (_clip != null)
            {
                double p = _clipDuration > 0 ? Math.Min(1.0, _clipTime / _clipDuration) : 1.0;
                f = ExpressionFrame(_clip.Value, p);
                f.Alpha = 1;
                return f;
            }

            f = StateFrame(_state, _stateAge, _now);

            // 视线（Awake/Curious/Worried 时眼睛跟着光标；表情播放/闭眼状态归零）
            if (_state == PetState.Awake || _state == PetState.Curious || _state == PetState.Worried)
            {
                f.Left.X += _gazeX;
                f.Right.X += _gazeX;
                f.Left.Y += _gazeY;
                f.Right.Y += _gazeY;
            }

            // 眨眼（Awake/Curious/Worried，且没在播表情）
            if (_state == PetState.Awake || _state == PetState.Curious || _state == PetState.Worried)
            {
                double blink = BlinkAmount();
                if (blink > 0.01)
                {
                    f.Left.Height *= 1.0 - blink;
                    f.Right.Height *= 1.0 - blink;
                }
            }

            f.Alpha = 1;
            return f;
        }

        private double BlinkAmount()
        {
            double now = _now;
            if (now >= _nextBlink)
            {
                _blinkStart = now;
                _nextBlink = now + 5.6;
            }
            double e = now - _blinkStart;
            if (e < 0 || e > 0.18) return 0;
            return Math.Sin(Math.PI * e / 0.18);
        }

        private static PetFrame BaseFrame()
        {
            return new PetFrame
            {
                Left = PetEye.Open(4.4),
                Right = PetEye.Open(4.4),
                Mouth = PetMouth.None,
                Alpha = 1
            };
        }

        private PetFrame StateFrame(PetState state, double age, double t)
        {
            var f = BaseFrame();
            switch (state)
            {
                case PetState.Awake:
                    // 不做持续上下浮动：透明分层窗口每帧软件合成很贵，静止时只在眨眼/表情时重绘
                    f.BodyY = 0;
                    break;
                case PetState.Curious:
                    f.Left = PetEye.Open(5.6);
                    f.Right = PetEye.Open(6.3);
                    f.Left.Y = 0.6;
                    f.Right.Y = -0.6;
                    break;
                case PetState.Waking:
                    f.Left.Height = Lerp(0.0, 4.4, Smooth(0.1, 0.65, age));
                    f.Right.Height = Lerp(0.0, 4.4, Smooth(0.4, 1.1, age));
                    f.BodyY = 1.0 - Smooth(0.0, 1.2, age);
                    break;
                case PetState.Happy:
                    f.Left = PetEye.Arc(2.6, -1.8);
                    f.Right = PetEye.Arc(2.6, -1.8);
                    f.BodyY = -Math.Abs(Math.Sin(age * 7.5)) * 2.0 * Math.Exp(-age * 0.65);
                    f.Effect = PetEffect.GoldStars;
                    f.EffectPhase = (t * 0.6) % 1.0;
                    break;
                case PetState.Worried:
                    f.Left = new PetEye { Spread = -0.6, Tilt = -0.7, Y = 0.4, Height = 2.8 };
                    f.Right = new PetEye { Spread = 0.6, Tilt = 0.7, Y = 1.0, Height = 1.8 };
                    f.Effect = PetEffect.Exclaim;
                    f.EffectPhase = (t * 1.2) % 1.0;
                    break;
                case PetState.Dozing:
                    f.Left = PetEye.Open(0.6);
                    f.Right = PetEye.Open(0.6);
                    f.Left.Y = 1.0;
                    f.Right.Y = 1.0;
                    f.Effect = PetEffect.SleepZ;
                    f.EffectPhase = (t * 0.5) % 1.0;
                    break;
                case PetState.Sleeping:
                    f.Left = PetEye.Arc(2.4, 1.0);
                    f.Right = PetEye.Arc(2.4, 1.0);
                    double bob = 0.8 + Math.Sin(t * 1.2) * 0.4;
                    f.Left.Y = bob;
                    f.Right.Y = bob;
                    f.Effect = PetEffect.SleepZZ;
                    f.EffectPhase = (t * 0.5) % 1.0;
                    break;
            }
            return f;
        }

        // ================= 12 组表情 =================

        private static PetFrame ExpressionFrame(PetExpression e, double p)
        {
            var f = BaseFrame();
            f.EffectPhase = p;
            switch (e)
            {
                case PetExpression.Wink:
                {
                    f.Left = p > 0.10 && p < 0.72 ? PetEye.Arc(1.9, -0.4) : PetEye.Open(4.4);
                    f.Right = PetEye.Open(4.4);
                    if (p < 0.06 || p > 0.90)
                    {
                        f.Left.Height *= 0.25;
                        f.Right.Height *= 0.25;
                    }
                    f.Mouth = p > 0.15 && p < 0.8 ? PetMouth.Smile : PetMouth.None;
                    f.Effect = PetEffect.PurpleStar;
                    break;
                }
                case PetExpression.Smug:
                {
                    f.Left = PetEye.Arc(2.2, -1.1);
                    f.Right = PetEye.Open(2.4);
                    f.Right.Y = -0.4;
                    f.Right.Tilt = -0.35;
                    f.Mouth = PetMouth.Smile;
                    f.Effect = PetEffect.GoldStarRight;
                    break;
                }
                case PetExpression.Blush:
                {
                    f.Left = PetEye.Arc(2.4, -1.5);
                    f.Right = PetEye.Arc(2.4, -1.5);
                    f.Blush = Smooth(0.08, 0.32, p) * (1.0 - Smooth(0.82, 1.0, p));
                    f.Mouth = PetMouth.Smile;
                    f.BodyY = -Math.Sin(p * Math.PI) * 0.5;
                    break;
                }
                case PetExpression.Delighted:
                {
                    f.Left = PetEye.Arc(2.6, -1.9);
                    f.Right = PetEye.Arc(2.6, -1.9);
                    f.Blush = 0.85 * Smooth(0.08, 0.3, p);
                    f.Mouth = PetMouth.Laugh;
                    f.BodyY = -Math.Abs(Math.Sin(p * Math.PI * 2)) * 0.8;
                    break;
                }
                case PetExpression.SideGlance:
                {
                    f.Left = PetEye.Open(2.6);
                    f.Right = PetEye.Open(4.0);
                    f.Left.X = 1.8;
                    f.Right.X = 1.8;
                    f.Mouth = PetMouth.Flat;
                    f.BlushLines = p > 0.15 && p < 0.85;
                    break;
                }
                case PetExpression.Praised:
                {
                    f.Left = PetEye.Arc(2.6, -1.8);
                    f.Right = PetEye.Arc(2.6, -1.8);
                    f.Effect = PetEffect.GoldStars;
                    f.Mouth = PetMouth.Smile;
                    f.BodyY = -Math.Abs(Math.Sin(p * Math.PI * 2)) * 0.6;
                    break;
                }
                case PetExpression.Heart:
                {
                    f.Left = PetEye.Arc(2.4, -1.6);
                    f.Right = PetEye.Arc(2.4, -1.6);
                    f.Effect = PetEffect.Heart;
                    f.Mouth = PetMouth.Smile;
                    f.Blush = 0.5;
                    break;
                }
                case PetExpression.Giggle:
                {
                    f.Left = PetEye.Arc(2.6, -2.0);
                    f.Right = PetEye.Arc(2.6, -2.0);
                    f.Mouth = PetMouth.Laugh;
                    f.BlushLines = true;
                    f.BodyY = -Math.Abs(Math.Sin(p * Math.PI * 3)) * 0.8;
                    break;
                }
                case PetExpression.ShyPeek:
                {
                    double slide = Smooth(0.0, 0.22, p) * (1.0 - Smooth(0.78, 1.0, p));
                    f.Left = PetEye.Open(4.2 * slide);
                    f.Right = PetEye.Open(4.2 * slide);
                    f.Left.X = 6.0 * (1.0 - slide);
                    f.Right.X = 6.0 * (1.0 - slide);
                    f.Blush = 0.45 * slide;
                    f.Mouth = slide > 0.3 ? PetMouth.Smile : PetMouth.None;
                    break;
                }
                case PetExpression.Scan:
                {
                    double x = Math.Sin(p * Math.PI * 2 * 1.6) * 2.2;
                    f.Left = PetEye.Open(3.8);
                    f.Right = PetEye.Open(4.4);
                    f.Left.X = x;
                    f.Right.X = x;
                    break;
                }
                case PetExpression.Peek:
                {
                    double y = 0;
                    if (p < 0.20) y = -6.0 * (1.0 - Smooth(0.0, 0.20, p));
                    else if (p < 0.50) y = 0;
                    else if (p < 0.62) y = -6.0 * Smooth(0.50, 0.62, p);
                    else if (p < 0.84) y = -6.0 * (1.0 - Smooth(0.62, 0.84, p));
                    f.Left.Y = y;
                    f.Right.Y = y;
                    break;
                }
                default: // Search
                {
                    double x = 0, y = 0;
                    if (p < 0.2) { x = -2.4; }
                    else if (p < 0.4) { x = 2.4; }
                    else if (p < 0.55) { x = 0; }
                    else if (p < 0.72) { x = 1.8; y = -1.4; }
                    else if (p < 0.86) { x = -1.6; y = 0.6; }
                    f.Left = PetEye.Open(3.9);
                    f.Right = PetEye.Open(4.4);
                    f.Left.X = x;
                    f.Right.X = x;
                    f.Left.Y = y;
                    f.Right.Y = y;
                    break;
                }
            }
            return f;
        }

        // ================= 小工具 =================

        private static double Lerp(double a, double b, double t) { return a + (b - a) * t; }

        private static double Smooth(double a, double b, double v)
        {
            if (v <= a) return 0;
            if (v >= b) return 1;
            double t = (v - a) / (b - a);
            return t * t * (3.0 - 2.0 * t);
        }

        private static PetState ParseState(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "curious": return PetState.Curious;
                case "waking": return PetState.Waking;
                case "happy": return PetState.Happy;
                case "worried": return PetState.Worried;
                case "dozing": return PetState.Dozing;
                case "sleeping": return PetState.Sleeping;
                default: return PetState.Awake;
            }
        }

        private static bool TryParseExpression(string s, out PetExpression expr)
        {
            string k = (s ?? "").Trim().ToLowerInvariant();
            foreach (var e in PetExpressions.All)
            {
                if (PetExpressions.Key(e) == k) { expr = e; return true; }
            }
            expr = PetExpression.Wink;
            return false;
        }

        public void Dispose()
        {
            try { _timer.Stop(); } catch { }
        }
    }
}
