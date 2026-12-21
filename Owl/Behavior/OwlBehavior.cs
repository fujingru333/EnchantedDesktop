using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using EnchantedDesktop.Desktop;

namespace EnchantedDesktop.Owl.Behavior
{
    /// <summary>
    /// 猫头鹰行为状态机。阶段三基线五态之上做了行为自然化（A/B/C 三步）：
    /// · A 边界状态：Recovering（起飞后的稳定期：上扬+远离旧宿主漂移）、
    ///   Returning（找不到落点时显式飞回左下等待区，绝不瞬移）；
    /// · B 分级反应：慢速跟随；快速先展翅警示几拍、持续快速才起飞；
    ///   遮挡按身体覆盖区采样判定（擦过边缘容忍，中心持续被盖/整行被盖才走）；
    /// · C 飞行三段式：起飞加速在 Recovering 完成 → 巡航（远距扇翅/滑翔交替）→
    ///   进近线性减速 → 贴近播 land，落定有下沉缓冲；
    ///   位移全部按实际 Δt × DIP/秒 计算，不受 DispatcherTimer 漂移影响。
    /// · D 待机深化：平时眨眼/歪头不变；距上次理毛够久（≥PreenMinGapSec）才可能插入
    ///   5 帧×2 轮的理毛大动作；持续静止 DrowseAfterSec 秒后打盹——闭眼 + ±1 DIP 缓慢呼吸，
    ///   宿主移动/遮挡/受惊/起飞即醒；打盹中第一击只叫醒，第二击才起飞。
    /// · 飞行升级：轨迹 = OwlMotion 二次贝塞尔弧线（随机朝上鼓出的弧顶），
    ///   进近段 smoothstep 缓出减速——OwlMotion 管"怎么走"，OwlBehavior 管"做什么"。
    /// </summary>
    public sealed class OwlBehavior : IOwlTickable
    {
        private enum State { Waiting, Recovering, Flying, FindingPerch, Perched, Returning }

        private readonly Views.OwlWindow _window;
        private readonly Animation.OwlAnimator _animator;
        private readonly DesktopMonitor _monitor = new();
        private readonly PositionCalculator _calc = new();
        private readonly Random _rnd = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private readonly double _dpiX, _dpiY;
        private readonly Size _owlSize;      // 窗口尺寸（DIP）
        private readonly Point _home;        // 等待悬停点（左下角）
        private readonly double _minY;       // 飞行/悬停时窗口上沿不许越过的工作区顶

        private State _state = State.Waiting;
        private Point _pos;                  // 猫头鹰窗口左上角（DIP，自己维护，写回窗口）
        private double _hoverPhase;
        private int _stateTicks;             // 当前状态已走 tick
        private int _idleTicks;              // 小动作当前步剩余 tick
        private double _dt = 0.033;          // 本次 tick 距上次的实际秒数（Tick 里刷新，钳制上限）
        private long _lastMs;

        private PerchSpot _target;           // 飞往/正在停留的点
        private IntPtr _perchHwnd;           // Perched 时的宿主（IntPtr.Zero = 任务栏）
        private Rect _perchBounds;           // 上一 tick 的宿主边界（算速度/跟随基准）
        private IntPtr _avoidHwnd = IntPtr.Zero;   // 刚起飞后暂时避开的宿主
        private Point _awayFrom;             // Recovering 横漂的远离基准（旧宿主中心）
        private int _taskbarUpgradeTicks;    // 停在任务栏时，距下次"看看有没有更好的窗口落点"的倒计时

        // B：分级反应
        private int _fastTicks;              // 时间窗内快速移动的累计 tick 数
        private int _calmTicks;              // 连续静止 tick 数（攒够才清零快速累计）
        private int _occludeTicks;           // 身体中心被持续遮挡的 tick 数

        // C：飞行动态
        private bool _gliding;               // 巡航滑翔段
        private int _glideSwitchTicks;       // 距下次扇翅/滑翔切换的 tick 数
        private double _glidePhase;
        private int _settleTicks;            // 降落缓冲进度
        private double _cushion;             // 视觉垂直偏移（降落下沉/滑翔浮动），写窗口时叠加
        private OwlMotion _motion = null!;   // 当前这段飞行的弧线轨迹（进入 Flying 时生成）
        private double _flightS;             // 沿弧线的进度 0..1（按弧长×速度推进）

        // 待机小动作编排（同阶段二）
        private List<(string anim, int dur)> _idlePlan = new();
        private int _idleStep;
        private int _nextActionTicks;

        // D：打盹与理毛
        private bool _drowsing;              // 长时间静止后的打盹（闭眼帧 + 呼吸起伏）
        private double _breathPhase;         // 呼吸正弦相位
        private double _stillSec;            // 栖息中连续静止的秒数
        private double _secSincePreen;       // 栖息中距上次理毛的秒数

        // ---- 参数：速度一律 DIP/秒（乘 _dt 用），时长一律 tick ----
        private const double FlySpeed = 150;      // 巡航 ≈ 150 DIP/秒
        private const double RecoverSpeedY = 110; // 起飞上扬（峰值）
        private const double RecoverDriftX = 70;  // 起飞横漂（峰值）
        private const double FastMovePerTick = 4; // 宿主每 tick 位移超过它 → 判定快速移动
        private const double HoverHeightDip = 30; // 等待悬停高度
        private const double ApproachDist = 100;  // 距目标多近进入减速段
        private const double LandDist = 25;       // 末段爬行 + 播 land
        private const double ArriveDist = 12;     // Returning 判定"到家"
        private const double GlideMinDist = 100;  // 距离够远才插入滑翔段
        private const int LandTicks = 10;         // 降落姿势时长
        private const int RecoverTicks = 14;      // 起飞稳定期时长
        private const int GlideTicks = 12;        // 滑翔段时长
        private const int FlapTicks = 12;         // 巡航扇翅段时长（= 6帧×2tick 一整拍，避免切在半拍进滑翔）
        private const int FastTakeoffTicks = 6;   // 快速移动累计 tick 数超过它 → 起飞（跨越零散静止拍累计）
        private const int CalmResetTicks = 5;     // 连续这么多拍静止才把快速累计清零（拖动中的换手/停顿不清账）
        private const int OccludeGraceTicks = 6;  // 中心被持续遮挡的宽限（边缘擦过不触发）
        private const int SettleTicks = 8;        // 降落下沉缓冲时长
        private const int FirstSearchTicks = 20;  // 启动/到家后约 1 秒就开始找落点
        private const int RetargetEveryTicks = 60;// 等待/返航途中每 ~2 秒重试
        private const int TaskbarUpgradeEveryTicks = 75; // 任务栏栖息每 ~2.5 秒检查一次更好的窗口落点
        private const int BlinkTicks = 6;
        private const int TurnTicks = 30;
        private const int TurnPauseTicks = 12;
        // D：打盹与理毛
        private const int DrowseAfterSec = 240;     // 静止 4 分钟开始打盹
        private const double BreathPeriodSec = 3.2; // 呼吸周期（秒）
        private const double BreathAmpDip = 1.0;    // 呼吸起伏幅度（DIP，纯视觉偏移）
        private const int PreenMinGapSec = 90;      // 两次理毛最小间隔秒数
        private const int PreenLoops = 2;           // 理毛播放轮数
        private const int PreenLoopTicks = 20;      // 一轮的 tick 数（5 帧 × 4 tick/帧）

        // 单词卡：信封点击的反馈。不自动关——点卡片本体收起，猫头鹰起飞时收走
        private Views.LetterWindow? _letter;
        private long _lastEnvelopePokeMs = long.MinValue / 2;   // 双击连发 down/down/DoubleClick，400ms 内按一次算
        private bool _cardGraded;   // 本卡是否已按过评价按钮（关卡时未评价 = 记 seen）
        // 词库 + 学习进度（%LOCALAPPDATA%\EnchantedDesktop：词书 wordbooks\书名\words.txt，
        // 学习记录 learning.db SQLite，每次点信封现读，改完即生效）；进程级单例，
        // 与托盘菜单（词书切换/导入）共用，避免开两个 learning.db 句柄
        private static readonly WordDeck _deck = WordDeck.Shared;

        // 显式静态构造函数（哪怕空的）：去掉 beforefieldinit 的"懒到底"语义。
        // 之前没有它，类型初始化被推迟到第一次读 _deck（首次点信封/开托盘菜单），
        // 导致启动时既不播种内置词书、也不打开 learning.db，全堆在用户的第一次操作上
        static OwlBehavior() { }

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
            _window.Startled += OnStartled;   // 用户点击/拖拽猫头鹰 → 受惊飞走
            _window.EnvelopePoked += OnEnvelopePoked;   // 点击信封 → 开/关单词卡（不惊飞）
            _window.Closed += OnWindowClosed;   // 收回/退出：信纸卡不该比猫头鹰活得久
        }

        // 猫头鹰窗口被收回（Ctrl双击/托盘）或程序退出：立即关掉自己名下的信纸卡
        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _letter?.Close();
            _letter = null;
        }

        // 受惊：只在"停稳"或"悬停/正在落"时逃离；飞行途中点了不重置轨迹。
        // D 补充：打盹中第一击只叫醒（睁眼继续待着），再点一下才飞走
        private void OnStartled()
        {
            if (_drowsing)
            {
                Wake();
                return;
            }
            if (_state is State.Perched or State.Waiting or State.FindingPerch) TakeOff();
        }

        // --- 信封点击：开/关单词卡。不惊飞；打盹中点信封也不叫醒（梦里的单词） ---
        private void OnEnvelopePoked()
        {
            long now = _clock.ElapsedMilliseconds;
            if (now - _lastEnvelopePokeMs < 400) return;
            _lastEnvelopePokeMs = now;

            if (_letter != null && _letter.IsLoaded)   // 已开 → 再点信封 = 收起（未评价 → Closed 里记 seen）
            {
                _letter.FadeClose();   // 置空交给 Closed，别在评价与否的判断之前抢先 null
                return;
            }
            _cardGraded = false;
            _letter = new Views.LetterWindow();
            _letter.Closed += OnLetterClosed;   // 关卡统一收尾：没评价过的单词按"看过一眼"记账
            var entry = _deck.Next();   // 到期复习词优先，其次第一个新词
            if (entry == null)          // 词库送完且无到期复习：一张说明卡
            {
                _letter.ShowLetter(NoMoreText, BeakAnchor());
                return;
            }
            // 完成度脚注（当前词书名打头）；写库失败时换警告文案（数据可能没记上，得让用户知道）
            var (total, known, dueNow) = _deck.Counts();
            string book = _deck.ActiveBook;
            string foot = _deck.SaveFailed
                ? "⚠ 学习进度保存失败，这张卡的记录可能没写上"
                : book.Length > 0
                    ? $"{book} {known}/{total} · 待复习 {dueNow}"
                    : $"词库 {known}/{total} · 待复习 {dueNow}";
            _letter.Graded += OnCardGraded;
            _letter.ShowWord(entry, foot, BeakAnchor());
        }

        // 四档评价：记住了=梯子进一级/毕业；模糊=10min（梯子位保留）；不认识=5min 且梯子归零；跳过=推后 30min
        private void OnCardGraded(Views.LetterWindow card)
        {
            if (_letter != card || card.CurrentWord == null) return;
            _cardGraded = true;
            var word = card.CurrentWord.Word;
            switch (card.LastGrade)
            {
                case Views.CardGrade.Remembered: _deck.Remembered(word); break;
                case Views.CardGrade.Fuzzy: _deck.Fuzzy(word); break;
                case Views.CardGrade.Unknown: _deck.Unknown(word); break;
                case Views.CardGrade.Skip: _deck.Skipped(word); break;
            }
            card.FadeClose();   // 置空交给 Closed
        }

        // 卡片关了（评价关/点本体收/飞走收/程序退）：没评价过的单词按 seen 记账（推后 30min 再见）
        private void OnLetterClosed(object? sender, EventArgs e)
        {
            if (sender is not Views.LetterWindow card) return;
            if (!_cardGraded && card.CurrentWord != null)
                _deck.MarkSeen(card.CurrentWord.Word);
            if (_letter == card) _letter = null;
        }

        // 卡片锚点：喙的那一侧（朝右弹右侧、朝左弹左侧），高度取头部一带；最终位置由卡片按实测尺寸夹回工作区
        private Point BeakAnchor()
        {
            double x = _window.FacingRight ? _pos.X + _owlSize.Width + 2 : _pos.X - 296;
            double y = _pos.Y + _owlSize.Height * 0.30;
            return new Point(x, y);
        }

        // 词库送完的说明卡（没有新词、也没有到期复习时）
        private const string NoMoreText =
            "新词都送完啦，咕咕！\n\n" +
            "评过「记住了/有点模糊/不认识」的单词，到时间后点信封就会再送来。\n" +
            "这本词书送完了：右键托盘图标可以换一本词书，或用「导入词库…」加新词。";

        public void Tick()
        {
            if (!_window.IsLoaded) return;
            long now = _clock.ElapsedMilliseconds;
            _dt = Math.Min(0.1, (now - _lastMs) / 1000.0);   // 钳到 100ms：卡顿后不许瞬移
            _lastMs = now;
            var snap = _monitor.Capture(_dpiX, _dpiY);

            switch (_state)
            {
                case State.Waiting: TickWaiting(snap); break;
                case State.Recovering: TickRecovering(snap); break;
                case State.Flying: TickFlying(snap); break;
                case State.FindingPerch: TickFindingPerch(snap); break;
                case State.Perched: TickPerched(snap); break;
                case State.Returning: TickReturning(snap); break;
            }

            // 离地飞行中信纸还开着 → 收走（卡片不追着飞）；置空与 seen 记账都在 Closed 里做
            if (_letter != null && _state is State.Flying or State.Returning or State.Recovering)
                _letter.FadeClose();
            _animator.Tick();
        }

        // --- 等待：在家附近扇翅悬停，定期找落点（通常从 Returning 到家后进入）---
        private void TickWaiting(DesktopSnapshot snap)
        {
            _animator.Play("flap");
            _hoverPhase += 0.08;
            var hover = HoverPoint();
            FaceTowards(hover.X);
            StepTowards(hover, FlySpeed);

            _stateTicks++;
            if (_stateTicks == FirstSearchTicks || _stateTicks % RetargetEveryTicks == 0)
                if (_calc.TryFindPerch(snap, _owlSize.Width, _owlSize.Height, _avoidHwnd, out _target))
                {
                    _avoidHwnd = IntPtr.Zero;
                    EnterFlying();
                }
        }

        // --- A：返航——从当前位置平滑飞回等待区（路上仍顺带找新落点）---
        private void TickReturning(DesktopSnapshot snap)
        {
            _animator.Play("flap");
            _hoverPhase += 0.08;
            var hover = HoverPoint();
            FaceTowards(hover.X);

            double dist = (hover - _pos).Length;
            double speed = FlySpeed * (dist < 40 ? 0.45 + 0.55 * (dist / 40) : 1);   // 到家前减速
            StepTowards(hover, speed);
            if ((hover - _pos).Length <= ArriveDist)
            {
                _state = State.Waiting;
                _stateTicks = 0;
            }

            _stateTicks++;
            if (_stateTicks == FirstSearchTicks || _stateTicks % RetargetEveryTicks == 0)
                if (_calc.TryFindPerch(snap, _owlSize.Width, _owlSize.Height, _avoidHwnd, out _target))
                {
                    _avoidHwnd = IntPtr.Zero;
                    EnterFlying();
                }
        }

        // --- A/C：起飞稳定期——上扬 + 远离旧宿主横漂，速度渐升；结束再选目标 ---
        private void TickRecovering(DesktopSnapshot snap)
        {
            _animator.Play("flap");
            double ramp = 0.4 + 0.6 * Math.Min(1, _stateTicks / (double)RecoverTicks);   // 40%→100% 加速

            double midX = _pos.X + _owlSize.Width / 2;
            double away = midX - _awayFrom.X;
            double dx = Math.Abs(away) > 4 ? Math.Sign(away) * RecoverDriftX * ramp * _dt : 0;
            var wa = SystemParameters.WorkArea;
            MoveTo(Math.Clamp(_pos.X + dx, wa.Left + 4, wa.Right - _owlSize.Width - 4),
                   Math.Max(_minY, _pos.Y - RecoverSpeedY * ramp * _dt));

            _stateTicks++;
            if (_stateTicks < RecoverTicks) return;

            if (_calc.TryFindPerch(snap, _owlSize.Width, _owlSize.Height, _avoidHwnd, out _target))
            {
                _avoidHwnd = IntPtr.Zero;
                EnterFlying();
            }
            else
            {
                _state = State.Returning;
                _stateTicks = 0;
                _avoidHwnd = IntPtr.Zero;
            }
        }

        // --- C：三段式飞行——巡航（扇翅/滑翔交替）+ 进近缓出减速；轨迹 = OwlMotion 贝塞尔弧线 ---
        private void TickFlying(DesktopSnapshot snap)
        {
            // 沿弧线推进：本 tick 弧长增量 = 巡航速度 × 缓动因子 × Δt；进度 = 增量 ÷ 总弧长
            double remain = (1 - _flightS) * _motion.Length;
            double t = Math.Clamp((remain - LandDist) / (ApproachDist - LandDist), 0, 1);
            double factor = 0.35 + 0.65 * OwlMotion.Ease(t);   // smoothstep 缓出：巡航 1.0 平滑降到 0.35
            _flightS = Math.Min(1, _flightS + FlySpeed * factor * _dt / _motion.Length);

            var p = _motion.Pos(_flightS);
            remain = (1 - _flightS) * _motion.Length;

            if (remain > GlideMinDist)
            {
                // 巡航：距离远时扇翅与滑翔交替，滑翔带轻微上下浮动
                if (--_glideSwitchTicks <= 0)
                {
                    _gliding = !_gliding;
                    _glideSwitchTicks = _gliding ? GlideTicks : FlapTicks;
                    _animator.Play(_gliding ? "glide" : "flap");
                }
                _cushion = _gliding ? Math.Sin(_glidePhase += 0.22) * 1.5 : 0;
                FaceTowards(_target.Pos.X);
                MoveTo(p.X, p.Y);
            }
            else
            {
                // 进近：停滑翔，smoothstep 一路缓降到 35%，贴近时放降落姿势
                _gliding = false;
                FaceTowards(_target.Pos.X);
                _animator.Play(remain <= LandDist ? "land" : "flap");
                if (_flightS >= 1)
                {
                    _cushion = 0;
                    _state = State.FindingPerch;
                    _stateTicks = 0;
                }
                MoveTo(p.X, p.Y);
            }
        }

        // --- 进入飞行：为这一段生成弧线轨迹（随机朝上鼓出的贝塞尔），进度清零 ---
        private void EnterFlying()
        {
            _motion = new OwlMotion(_pos, _target.Pos, _minY, SystemParameters.WorkArea, _rnd);
            _flightS = 0;
            _gliding = false;
            _glideSwitchTicks = 0;
            _state = State.Flying;
            _stateTicks = 0;
        }

        // --- 到达落点：复核宿主仍在且可站，然后摆降落姿势 ---
        private void TickFindingPerch(DesktopSnapshot snap)
        {
            if (!TryHostBounds(snap, _target.Hwnd, out var now) ||
                _calc.XRange(now, _owlSize.Width, _target.Hwnd == IntPtr.Zero) == null ||
                snap.IsOccludedAt(_target.Hwnd, _target.Pos.X + _owlSize.Width / 2, now.Top - 1))
            {
                Retarget(snap);
                return;
            }

            if (++_stateTicks < LandTicks) return;

            // 宿主在这几 tick 里可能又动了：按当前边界重新吸附（顶上没空间了就换地方，别把猫头鹰吸出屏幕外）
            if (now.Top < _owlSize.Height + 4) { Retarget(snap); return; }
            var range = _calc.XRange(now, _owlSize.Width, _target.Hwnd == IntPtr.Zero)!.Value;
            double x = Math.Clamp(_target.Pos.X, range.min, range.max);
            MoveTo(x, now.Top - _owlSize.Height + PositionCalculator.EdgeOverlapDip);

            _perchHwnd = _target.Hwnd;
            _perchBounds = now;
            _state = State.Perched;
            _stateTicks = 0;
            _settleTicks = 0;            // 触发降落下沉缓冲
            _taskbarUpgradeTicks = 0;
            _nextActionTicks = NewActionDelay();
            _animator.Play("perch");
            _window.SetFacing(true);
        }

        // --- 栖息：分级反应 + 跟随 + 闲时小动作/打盹 ---
        private void TickPerched(DesktopSnapshot snap)
        {
            if (!TryHostBounds(snap, _perchHwnd, out var now)) { TakeOff(); return; }

            double dx = now.Left - _perchBounds.Left, dy = now.Top - _perchBounds.Top;

            // B：快速移动升级制——先展翅警示（仍跟随），累计够多才起飞；
            // 累计跨越零散静止拍（拖动换手），真正安静下来几拍才清零
            bool fast = Math.Abs(dx) > FastMovePerTick || Math.Abs(dy) > FastMovePerTick;
            if (fast)
            {
                Wake();
                _calmTicks = 0;
                if (++_fastTicks > FastTakeoffTicks) { TakeOff(); return; }
                if (_fastTicks == 1) _idlePlan = new List<(string anim, int dur)>();   // 打断小动作
                _animator.Play("flap");
            }
            else if (_fastTicks > 0)
            {
                if (++_calmTicks >= CalmResetTicks)
                {
                    _fastTicks = 0;
                    _animator.Play("perch");    // 只是晃了一下：收翅继续待着
                }
            }

            // B：遮挡分级——身体覆盖区采样（任务栏宿主在 IsOccludedAt 里豁免）
            if (IsBodyOccluded(snap, now)) { TakeOff(); return; }

            // 用户把窗口拖高到屏幕顶：顶上已站不下 → 起飞（否则会跟着宿主爬出屏幕）
            if (now.Top < _owlSize.Height + 4) { TakeOff(); return; }

            if (dx != 0 || dy != 0)
            {
                Wake();   // 慢速移动同样打断打盹并清零静止计时
                var range = _calc.XRange(now, _owlSize.Width, _perchHwnd == IntPtr.Zero);
                if (range == null) { TakeOff(); return; }   // 窗口被压得太窄，站不下了
                _pos.X = Math.Clamp(_pos.X + dx, range.Value.min, range.Value.max);
                _pos.Y = Math.Max(_minY, _pos.Y + dy);      // 跟随也不许越过工作区顶
                ApplyPos();
            }
            _perchBounds = now;

            // 任务栏只是临时落脚：定期看看有没有可用的窗口落点，有就搬过去
            if (_perchHwnd == IntPtr.Zero && ++_taskbarUpgradeTicks >= TaskbarUpgradeEveryTicks)
            {
                _taskbarUpgradeTicks = 0;
                if (_calc.TryFindWindowPerch(snap, _owlSize.Width, _owlSize.Height, IntPtr.Zero, out var better))
                {
                    _target = better;
                    _avoidHwnd = IntPtr.Zero;
                    _drowsing = false;
                    _stillSec = 0;
                    EnterFlying();
                    _animator.Play("flap");
                    return;
                }
            }

            // C：降落后的轻微下沉缓冲；D：打盹的缓慢呼吸起伏（都只影响显示，不进逻辑坐标）
            if (_settleTicks < SettleTicks)
            {
                _settleTicks++;
                _cushion = Math.Sin(_settleTicks / (double)SettleTicks * Math.PI) * 2;
            }
            else if (_drowsing)
            {
                _breathPhase += _dt * 2 * Math.PI / BreathPeriodSec;
                _cushion = Math.Sin(_breathPhase) * BreathAmpDip;
            }
            else if (_cushion != 0) { _cushion = 0; }
            ApplyPos();

            // D：静止计时 → 打盹；打盹期间不做待机小动作，只闭眼呼吸。
            // 小动作还在播（理毛/歪头）时等它播完再睡，不做"理毛理到一半睡着"
            _stillSec += _dt;
            _secSincePreen += _dt;
            if (!_drowsing && _idlePlan.Count == 0 && _stillSec >= DrowseAfterSec)
            {
                _drowsing = true;
                _breathPhase = 0;
                _idlePlan = new List<(string anim, int dur)>();   // 打断进行中的小动作
                _animator.Play("blink");
            }

            if (!_drowsing)
            {
                if (_idlePlan.Count > 0)
                {
                    if (--_idleTicks <= 0) AdvanceIdle();
                }
                else if (--_nextActionTicks <= 0)
                {
                    StartIdleAction();
                }
            }
        }

        // --- 起飞：进入稳定期（上扬+横漂），暂时避开刚离开的宿主 ---
        private void TakeOff()
        {
            _avoidHwnd = _perchHwnd;
            _awayFrom = _perchHwnd == IntPtr.Zero
                ? new Point(_pos.X + _owlSize.Width / 2, _pos.Y)
                : new Point(_perchBounds.Left + _perchBounds.Width / 2,
                            _perchBounds.Top + _perchBounds.Height / 2);
            _perchHwnd = IntPtr.Zero;
            _idlePlan = new List<(string anim, int dur)>();
            _fastTicks = 0;
            _calmTicks = 0;
            _occludeTicks = 0;
            _settleTicks = 0;
            _cushion = 0;
            _gliding = false;
            _drowsing = false;
            _stillSec = 0;
            _state = State.Recovering;
            _stateTicks = 0;
            _animator.Play("flap");
        }

        // D：醒来——宿主动了/受惊等；复位打盹视觉，静止计时从头攒
        private void Wake()
        {
            _stillSec = 0;
            if (!_drowsing) return;
            _drowsing = false;
            _breathPhase = 0;
            _animator.Play("perch");
        }

        private void Retarget(DesktopSnapshot snap)
        {
            _animator.Play("flap");
            if (_calc.TryFindPerch(snap, _owlSize.Width, _owlSize.Height, _avoidHwnd, out _target))
            {
                _avoidHwnd = IntPtr.Zero;
                EnterFlying();
            }
            else
            {
                _state = State.Returning;
                _stateTicks = 0;
                _gliding = false;
            }
        }

        // --- B：身体覆盖检测——沿窗沿取翼/中/翼三点；整行被盖立刻走，中心被盖宽限几拍，边缘擦过容忍 ---
        private bool IsBodyOccluded(DesktopSnapshot snap, Rect host)
        {
            double y = host.Top - 1;
            double w = _owlSize.Width;
            bool left = snap.IsOccludedAt(_perchHwnd, _pos.X + w * 0.25, y);
            bool mid = snap.IsOccludedAt(_perchHwnd, _pos.X + w * 0.5, y);
            bool right = snap.IsOccludedAt(_perchHwnd, _pos.X + w * 0.75, y);

            if (left && mid && right) return true;
            if (mid) return ++_occludeTicks >= OccludeGraceTicks;
            _occludeTicks = 0;
            return false;
        }

        // --- 待机小动作 ---
        private void StartIdleAction()
        {
            // D：理毛是难得的大动作——距上次够久才可能触发（约 1/3 概率），否则普通眨眼/歪头
            if (_secSincePreen >= PreenMinGapSec && _rnd.NextDouble() < 0.35)
            {
                _secSincePreen = 0;
                _idlePlan = new List<(string anim, int dur)> { ("preen", PreenLoops * PreenLoopTicks), ("perch", 0) };
            }
            else if (_rnd.NextDouble() < 0.55)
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
        private Point HoverPoint() => new(
            _home.X + Math.Sin(_hoverPhase * 0.7) * 10,
            Math.Max(_minY, _home.Y - HoverHeightDip + Math.Sin(_hoverPhase) * 12));

        // 以身体中心对准目标方向；小偏差不翻面（防抖）
        private void FaceTowards(double x)
        {
            double dx = x - (_pos.X + _owlSize.Width / 2);
            if (dx > 4) _window.SetFacing(true);
            else if (dx < -4) _window.SetFacing(false);
        }

        private void MoveTo(double x, double y)
        {
            _pos = new Point(x, y);
            ApplyPos();
        }

        private void ApplyPos()
        {
            _window.Left = _pos.X;
            _window.Top = _pos.Y + _cushion;   // 视觉垂直偏移只改显示，不影响逻辑坐标
        }

        // 位移 = 速度(DIP/秒) × 实际 Δt；跨负载稳定。返回是否已到达。
        private bool StepTowards(Point target, double speedDipPerSec)
        {
            var v = target - _pos;
            double dist = v.Length;
            double step = Math.Max(speedDipPerSec * _dt, 0.01);
            if (dist <= step)
            {
                MoveTo(target.X, target.Y);
                return true;
            }
            MoveTo(_pos.X + v.X / dist * step, _pos.Y + v.Y / dist * step);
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
