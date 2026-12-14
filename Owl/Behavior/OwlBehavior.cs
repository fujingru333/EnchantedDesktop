using System.Windows;
using System.Windows.Media;
using EnchantedDesktop.Desktop;

namespace EnchantedDesktop.Owl.Behavior
{
    /// <summary>
    /// 猫头鹰行为状态机（阶段三）：等待悬停 → 飞往停留点 → 降落 → 栖息 → 起飞离开，循环。
    /// 验证设计基线的三条规则：
    /// · 宿主窗口慢速移动 → 猫头鹰跟着挪；
    /// · 快速拖动 / 最小化（从快照消失）/ 被前排窗口遮挡 → 起飞重找落点；
    /// · 找不到落点（窗口都太窄/贴屏幕顶）→ 左下角悬停等待，定期重试。
    /// 送信剧情（带信飞入、定时来访）是阶段四的事；待机小动作（眨眼/歪头）沿用阶段二。
    /// </summary>
    public sealed class OwlBehavior : IOwlTickable
    {
        private enum State { Waiting, Flying, FindingPerch, Perched, Leaving }

        private readonly Views.OwlWindow _window;
        private readonly Animation.OwlAnimator _animator;
        private readonly DesktopMonitor _monitor = new();
        private readonly PositionCalculator _calc = new();
        private readonly Random _rnd = new();

        private readonly double _dpiX, _dpiY;
        private readonly Size _owlSize;      // 窗口尺寸（DIP）
        private readonly Point _home;        // 等待悬停点（左下角）
        private readonly double _minY;       // 飞行/悬停时窗口上沿不许越过的工作区顶

        private State _state = State.Waiting;
        private Point _pos;                  // 猫头鹰窗口左上角（DIP，自己维护，写回窗口）
        private double _hoverPhase;
        private int _stateTicks;             // 当前状态已走 tick
        private int _idleTicks;              // 小动作当前步剩余 tick

        private PerchSpot _target;           // 飞往/正在停留的点
        private IntPtr _perchHwnd;           // Perched 时的宿主（IntPtr.Zero = 任务栏）
        private Rect _perchBounds;           // 上一 tick 的宿主边界（算速度/跟随基准）
        private IntPtr _avoidHwnd = IntPtr.Zero;   // 刚起飞后暂时避开的宿主

        // 待机小动作编排（同阶段二）
        private List<(string anim, int dur)> _idlePlan = new();
        private int _idleStep;
        private int _nextActionTicks;

        // 参数（1 tick ≈ 33~48ms）
        private const double FlySpeedPerTick = 5;    // ≈ 150 DIP/秒
        private const double FastMovePerTick = 4;    // 宿主每 tick 位移超过它 → 判定快速拖动
        private const double HoverHeightDip = 30;    // 等待悬停高度
        private const int LandTicks = 10;            // 降落姿势时长
        private const int LeaveTicks = 14;           // 起飞上扬时长
        private const int FirstSearchTicks = 20;     // 启动后约 1 秒就开始找落点
        private const int RetargetEveryTicks = 60;   // 等待状态每 ~2 秒重试
        private const int BlinkTicks = 6;
        private const int TurnTicks = 30;
        private const int TurnPauseTicks = 12;

        public OwlBehavior(Views.OwlWindow window)
        {
            _window = window;
            _animator = new Animation.OwlAnimator(window);
            var dpi = VisualTreeHelper.GetDpi(window);
            _dpiX = dpi.DpiScaleX;
            _dpiY = dpi.DpiScaleY;
            _owlSize = new Size(window.Width, window.Height);
            _pos = new Point(window.Left, window.Top);
            _home = _pos;
            var work = SystemParameters.WorkArea;
            _minY = work.Top + 4;
            _animator.Play("flap");
        }

        public void Tick()
        {
            if (!_window.IsLoaded) return;
            var snap = _monitor.Capture(_dpiX, _dpiY);

            switch (_state)
            {
                case State.Waiting: TickWaiting(snap); break;
                case State.Flying: TickFlying(snap); break;
                case State.FindingPerch: TickFindingPerch(snap); break;
                case State.Perched: TickPerched(snap); break;
                case State.Leaving: TickLeaving(snap); break;
            }
            _animator.Tick();
        }

        // --- 等待：左下角上方悬停扇翅，定期找落点 ---
        private void TickWaiting(DesktopSnapshot snap)
        {
            _animator.Play("flap");
            _hoverPhase += 0.08;
            double x = _home.X + Math.Sin(_hoverPhase * 0.7) * 10;
            double y = Math.Max(_minY, _home.Y - HoverHeightDip + Math.Sin(_hoverPhase) * 12);
            MoveTo(x, y);

            _stateTicks++;
            if (_stateTicks == FirstSearchTicks || _stateTicks % RetargetEveryTicks == 0)
                if (_calc.TryFindPerch(snap, _owlSize.Width, _owlSize.Height, _avoidHwnd, out _target))
                {
                    _avoidHwnd = IntPtr.Zero;
                    _state = State.Flying;
                    _stateTicks = 0;
                }
        }

        // --- 飞往目标 ---
        private void TickFlying(DesktopSnapshot snap)
        {
            _animator.Play("flap");
            double dx = _target.Pos.X - _pos.X;
            if (dx > 0.5) _window.SetFacing(true);
            else if (dx < -0.5) _window.SetFacing(false);

            if (StepTowards(_target.Pos))
            {
                _state = State.FindingPerch;
                _stateTicks = 0;
                _animator.Play("land");
            }
        }

        // --- 到达落点：复核宿主仍在且可站，然后摆降落姿势 ---
        private void TickFindingPerch(DesktopSnapshot snap)
        {
            if (!TryHostBounds(snap, _target.Hwnd, out var now) ||
                _calc.XRange(now, _owlSize.Width) == null ||
                snap.IsOccludedAt(_target.Hwnd, _target.Pos.X + _owlSize.Width / 2, now.Top - 1))
            {
                Retarget(snap);
                return;
            }

            if (++_stateTicks < LandTicks) return;

            // 宿主在这几 tick 里可能又动了：按当前边界重新吸附
            var range = _calc.XRange(now, _owlSize.Width)!.Value;
            double x = Math.Clamp(_target.Pos.X, range.min, range.max);
            MoveTo(x, now.Top - _owlSize.Height + PositionCalculator.EdgeOverlapDip);

            _perchHwnd = _target.Hwnd;
            _perchBounds = now;
            _state = State.Perched;
            _stateTicks = 0;
            _nextActionTicks = NewActionDelay();
            _animator.Play("perch");
            _window.SetFacing(true);
        }

        // --- 栖息：跟随慢速移动；快速拖动/消失/被遮挡 → 起飞；闲时眨眼歪头 ---
        private void TickPerched(DesktopSnapshot snap)
        {
            if (!TryHostBounds(snap, _perchHwnd, out var now)) { TakeOff(); return; }

            double dx = now.Left - _perchBounds.Left, dy = now.Top - _perchBounds.Top;
            if (Math.Abs(dx) > FastMovePerTick || Math.Abs(dy) > FastMovePerTick) { TakeOff(); return; }

            if (snap.IsOccludedAt(_perchHwnd, _pos.X + _owlSize.Width / 2, now.Top - 1)) { TakeOff(); return; }

            if (dx != 0 || dy != 0)
            {
                var range = _calc.XRange(now, _owlSize.Width);
                if (range == null) { TakeOff(); return; }   // 窗口被压得太窄，站不下了
                _pos.X = Math.Clamp(_pos.X + dx, range.Value.min, range.Value.max);
                _pos.Y += dy;
                ApplyPos();
            }
            _perchBounds = now;

            if (_idlePlan.Count > 0)
            {
                if (--_idleTicks <= 0) AdvanceIdle();
            }
            else if (--_nextActionTicks <= 0)
            {
                StartIdleAction();
            }
        }

        // --- 起飞：上扬一小段，落定后立刻重找落点（暂时避开刚离开的宿主）---
        private void TakeOff()
        {
            _avoidHwnd = _perchHwnd;
            _perchHwnd = IntPtr.Zero;
            _idlePlan = new List<(string anim, int dur)>();
            _state = State.Leaving;
            _stateTicks = 0;
            _animator.Play("flap");
        }

        private void TickLeaving(DesktopSnapshot snap)
        {
            _animator.Play("flap");
            _stateTicks++;
            MoveTo(_pos.X, Math.Max(_minY, _pos.Y - 3));   // 一下一下往上蹿

            if (_stateTicks < LeaveTicks) return;

            if (_calc.TryFindPerch(snap, _owlSize.Width, _owlSize.Height, _avoidHwnd, out _target))
                _state = State.Flying;
            else
                _state = State.Waiting;
            _stateTicks = 0;
            _avoidHwnd = IntPtr.Zero;
        }

        private void Retarget(DesktopSnapshot snap)
        {
            _animator.Play("flap");
            if (_calc.TryFindPerch(snap, _owlSize.Width, _owlSize.Height, _avoidHwnd, out _target))
            {
                _avoidHwnd = IntPtr.Zero;
                _state = State.Flying;
            }
            else
            {
                _state = State.Waiting;
            }
            _stateTicks = 0;
        }

        // --- 待机小动作 ---
        private void StartIdleAction()
        {
            if (_rnd.NextDouble() < 0.55)
                _idlePlan = new List<(string anim, int dur)> { ("blink", BlinkTicks), ("perch", 0) };
            else
            {
                bool leftFirst = _rnd.NextDouble() < 0.5;
                _idlePlan = new List<(string anim, int dur)>
                {
                    (leftFirst ? "head_left" : "head_right", TurnTicks),
                    ("perch", TurnPauseTicks),
                    (leftFirst ? "head_right" : "head_left", TurnTicks),
                    ("perch", 0),
                };
            }
            _idleStep = -1;
            AdvanceIdle();
        }

        private void AdvanceIdle()
        {
            _idleStep++;
            if (_idleStep >= _idlePlan.Count)
            {
                _idlePlan = new List<(string anim, int dur)>();
                _animator.Play("perch");
                _nextActionTicks = NewActionDelay();
                return;
            }
            _animator.Play(_idlePlan[_idleStep].anim);
            _idleTicks = _idlePlan[_idleStep].dur;
        }

        private int NewActionDelay() => 120 + _rnd.Next(180);   // 4~10 秒

        // --- 小工具 ---
        private void MoveTo(double x, double y)
        {
            _pos = new Point(x, y);
            ApplyPos();
        }

        private void ApplyPos()
        {
            _window.Left = _pos.X;
            _window.Top = _pos.Y;
        }

        private bool StepTowards(Point target)
        {
            var v = target - _pos;
            double dist = v.Length;
            if (dist <= FlySpeedPerTick)
            {
                MoveTo(target.X, target.Y);
                return true;
            }
            MoveTo(_pos.X + v.X / dist * FlySpeedPerTick, _pos.Y + v.Y / dist * FlySpeedPerTick);
            return false;
        }

        private bool TryHostBounds(DesktopSnapshot snap, IntPtr hwnd, out Rect bounds)
        {
            if (hwnd == IntPtr.Zero)   // 任务栏
            {
                if (snap.TaskbarTopDip is double tb)
                {
                    var wa = SystemParameters.WorkArea;
                    bounds = new Rect(wa.Left, tb, wa.Width, 2);
                    return true;
                }
                bounds = default;
                return false;
            }
            var w = snap.ByHwnd(hwnd);
            if (w != null) { bounds = w.Bounds; return true; }
            bounds = default;
            return false;
        }
    }
}
