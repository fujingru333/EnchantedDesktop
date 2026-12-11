using System.Windows;

namespace EnchantedDesktop.Owl
{
    /// <summary>
    /// 阶段二验证用的脚本化行为：栖息 → 眨眼/转头小动作，每隔一阵起飞兜一圈再落回原位。
    /// 行为状态机与动画分离：这里决定"什么时候播什么动画、窗口去哪"，
    /// 帧的推进在 OwlAnimator。阶段三接入环境感知、阶段四做真正送信行为后，此类会被替换。
    /// </summary>
    public sealed class OwlDemo : IOwlTickable
    {
        private enum State { Perch, Blink, HeadTurn, FlyOut, Glide, FlyBack, Land }

        private readonly Owl.Views.OwlWindow _window;
        private readonly Animation.OwlAnimator _animator;
        private readonly Random _rnd = new();

        // 栖息点（窗口左上角，阶段三由停留位置计算给出）
        private readonly Point _perchPos;
        private State _state = State.Perch;
        private int _ticksLeft;                       // 当前状态剩余 tick
        private int _perchSessions;                   // 完成的栖息轮数（每逢第 1、5、9…轮起飞）
        private List<(string anim, int dur)> _turnPlan = new();   // 转头小动作的编排
        private int _turnStep;

        // 行为参数（30Hz：1 tick ≈ 33ms）
        private const int BlinkTicks = 6;             // 眨眼 ~0.2s
        private const int TurnTicks = 30;             // 单侧歪头 ~1s
        private const int TurnPauseTicks = 12;        // 换边间回正 ~0.4s
        private const int GlideTicks = 18;            // 滑翔 ~0.6s
        private const int LandTicks = 10;             // 降落姿势 ~0.33s
        private const double SpeedPerTick = 6;        // 飞行速度 ≈ 180 逻辑像素/秒
        private static readonly Vector FlightOffset = new(340, -150);   // 兜圈目标（相对栖息点）

        public OwlDemo(Owl.Views.OwlWindow window)
        {
            _window = window;
            _animator = new Animation.OwlAnimator(window);
            _perchPos = new Point(window.Left, window.Top);
            EnterPerch(150);   // 首次栖息 5 秒后起飞，方便第一时间看到动画效果
        }

        public void Tick()
        {
            if (!_window.IsLoaded) return;   // 窗口被 Ctrl+双击关闭后停止驱动

            switch (_state)
            {
                case State.Perch:
                    _animator.Play("perch");
                    if (--_ticksLeft > 0) break;
                    DecideNext();
                    break;

                case State.Blink:
                    if (--_ticksLeft <= 0) EnterPerch(NewPerchTicks());
                    break;

                case State.HeadTurn:
                    if (--_ticksLeft <= 0)
                    {
                        _turnStep++;
                        if (_turnStep >= _turnPlan.Count) { EnterPerch(NewPerchTicks()); break; }
                        _animator.Play(_turnPlan[_turnStep].anim);
                        _ticksLeft = _turnPlan[_turnStep].dur;
                    }
                    break;

                case State.FlyOut:
                    if (StepTowards(_perchPos + FlightOffset))
                    {
                        _state = State.Glide;
                        _ticksLeft = GlideTicks;
                        _animator.Play("glide");
                    }
                    break;

                case State.Glide:
                    if (--_ticksLeft <= 0)
                    {
                        _state = State.FlyBack;
                        _window.SetFacing(false);   // 向左飞：素材朝右，水平镜像
                    }
                    break;

                case State.FlyBack:
                    if (StepTowards(_perchPos))
                    {
                        _state = State.Land;
                        _ticksLeft = LandTicks;
                        _animator.Play("land");
                    }
                    break;

                case State.Land:
                    if (--_ticksLeft <= 0) EnterPerch(NewPerchTicks());
                    break;
            }

            _animator.Tick();
        }

        // 栖息计时结束后决定下一步：飞行 / 眨眼 / 转头
        private void DecideNext()
        {
            _perchSessions++;
            if (_perchSessions % 4 == 1) { BeginFlight(); return; }   // 第 1、5、9…轮起飞

            if (_rnd.NextDouble() < 0.55)
            {
                _state = State.Blink;
                _ticksLeft = BlinkTicks;
                _animator.Play("blink");
            }
            else
            {
                bool leftFirst = _rnd.NextDouble() < 0.5;
                _turnPlan = new List<(string, int)>
                {
                    (leftFirst ? "head_left" : "head_right", TurnTicks),
                    ("perch", TurnPauseTicks),
                    (leftFirst ? "head_right" : "head_left", TurnTicks),
                };
                _turnStep = 0;
                _state = State.HeadTurn;
                _animator.Play(_turnPlan[0].anim);
                _ticksLeft = _turnPlan[0].dur;
            }
        }

        private void BeginFlight()
        {
            _state = State.FlyOut;
            _window.SetFacing(true);
            _animator.Play("flap");
        }

        private void EnterPerch(int ticks)
        {
            _state = State.Perch;
            _window.SetFacing(true);
            _animator.Play("perch");
            _ticksLeft = ticks;
        }

        private int NewPerchTicks() => 120 + _rnd.Next(91);   // 4~7 秒

        // 朝目标移动一步；到达（或一步内可达）时吸到目标点并返回 true
        private bool StepTowards(Point target)
        {
            var pos = new Point(_window.Left, _window.Top);
            var v = target - pos;
            double dist = v.Length;
            if (dist <= SpeedPerTick)
            {
                _window.Left = target.X;
                _window.Top = target.Y;
                return true;
            }
            _window.Left = pos.X + v.X / dist * SpeedPerTick;
            _window.Top = pos.Y + v.Y / dist * SpeedPerTick;
            return false;
        }
    }
}
