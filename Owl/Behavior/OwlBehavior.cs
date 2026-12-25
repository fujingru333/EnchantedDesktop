using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Animation;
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
    /// · D 待机深化（2026-12-23 换装 32 帧站立家族）：待机动作池全随机——眨眼/呼吸点头/左右张望/
    ///   歪头/看天/俏皮眨眼/警觉张望/理毛/伸懒腰/蓬羽/单脚独立…每只鸟独立抽签、节奏各异；
    ///   大动作（理毛/伸懒腰/蓬羽/单脚）距上次够久才开放；静止 4~6 分钟打盹（doze↔sleep_a 慢呼吸）
    ///   → 再困一会儿蜷身 → 缩成一团睡；宿主移动/遮挡/受惊/起飞即醒（播 wake 睁眼帧）；
    ///   打盹中第一击只叫醒，第二击才起飞。
    /// · E 落鸟规则：窗口容量制（2026-12-23 用户方案）——一个窗沿最多站 5 只（先找不重叠位，
    ///   站不下容忍 1/3 身位重叠，超编落任务栏）；落点宿主=抽签制（2026-12-25 用户方案）：
    ///   新鸟进场的宿主在「所有可见窗口 + 任务栏」里纯随机抽，只有任务栏就只能落任务栏，
    ///   落定后绝不主动挪窝；点击惊飞的那只随机抽签重选（任务栏挪个位置或飞去别的窗口，
    ///   不定向），同伴不动；快速挪窗惊飞后优先落回同一个窗的新位置；宿主被关/最小化 →
    ///   窗上的鸟 2 拍确认 + 错峰惊翅，随后全体强制落任务栏。
    /// · 飞行升级：轨迹 = OwlMotion 二次贝塞尔弧线（随机朝上鼓出的弧顶），
    ///   进近段 smoothstep 缓出减速——OwlMotion 管"怎么走"，OwlBehavior 管"做什么"。
    /// </summary>
    public sealed class OwlBehavior : IOwlTickable
    {
        private enum State { Waiting, Recovering, Flying, FindingPerch, Perched, Returning, Leaving }

        /// <summary>起飞的缘由，决定这次"惊飞"想落去哪（FindTarget 按它挑目标）：
        /// Env=常规（遮挡/挤压等，避旧宿主任意找）；Click=被点击（2026-12-25 起随机抽签重选落点——
        /// 任务栏挪位或飞去别的窗口，避旧宿主，其余同伴不动）；
        /// HostMove=宿主被挪动（惊飞后优先落回同一个小窗的新位置）；
        /// HostGone=宿主窗口没了（被关/最小化，全体错峰惊翅后强制任务栏）。</summary>
        private enum StartleKind { Env, Click, HostMove, HostGone }

        private readonly Views.OwlWindow _window;
        private readonly Animation.OwlAnimator _animator;
        private readonly PositionCalculator _calc = new();
        private readonly Random _rnd = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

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
        private IntPtr _preferHwnd = IntPtr.Zero;  // 挪窗惊飞后想落回去的原宿主（用户规则：惊飞→飞走→继续落小窗）
        private bool _forceTaskbar;          // 宿主被关 → 这次落定必须去任务栏（点惊 2026-12-25 起改抽签，不再强制）
        private int _forceFailCount;         // 强制任务栏连续落空次数（3 次=任务栏竖放/自动隐藏？放弃强制防死等）
        private int _hostGoneTicks;          // 宿主连续消失的 tick 数（2 拍确认，防 DWM 抖动误判）
        private int _panicDelayTicks = -1;   // 宿主消失后的错峰惊翅倒计时；-1 = 未安排
        private Point _awayFrom;             // Recovering 横漂的远离基准（旧宿主中心）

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

        // 待机小动作编排（2026-12-23 换装 32 帧站立家族：全池随机）
        private List<(string anim, int dur)> _idlePlan = new();
        private int _idleStep;
        private int _nextActionTicks;

        // D：打盹与理毛
        private bool _drowsing;              // 长时间静止后的打盹（半眯/闭眼 + 呼吸起伏）
        private double _breathPhase;         // 呼吸正弦相位
        private double _stillSec;            // 栖息中连续静止的秒数
        private double _secSincePreen;       // 栖息中距上次大动作（理毛/伸懒腰/蓬羽/单脚）的秒数
        private double _drowseSec;           // 本次打盹已持续的秒数（决定何时蜷身）
        private int _drowseStage;            // 0=醒 1=打盹(doze↔sleep_a) 2=蜷身过渡 3=缩团睡
        private int _wakeTicks;              // 醒来睁眼帧剩余 tick（播完回 perch）
        private readonly double _drowseAfterSec;     // 这只鸟的犯困阈值（4~6 分钟：多只不同拍）
        private readonly double _drowseTuckAfterSec; // 打盹多久后蜷身（60~120 秒）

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
        private const int FlapTicks = 24;         // 巡航扇翅段时长（= 新24帧×1tick 一整拍，避免切在半拍进滑翔）
        private const int FastTakeoffTicks = 6;   // 快速移动累计 tick 数超过它 → 起飞（跨越零散静止拍累计）
        private const int CalmResetTicks = 5;     // 连续这么多拍静止才把快速累计清零（拖动中的换手/停顿不清账）
        private const int OccludeGraceTicks = 6;  // 中心被持续遮挡的宽限（边缘擦过不触发）
        private const int SettleTicks = 8;        // 降落下沉缓冲时长
        private const int FirstSearchTicks = 20;  // 启动/到家后约 1 秒就开始找落点
        private const int RetargetEveryTicks = 60;// 等待/返航途中每 ~2 秒重试
        private const int BlinkTicks = 6;
        // D：打盹与理毛
        private const int DrowseAfterSec = 240;     // 静止 4 分钟开始打盹（+每鸟随机 0~2 分钟）
        private const int DrowseTuckAfterSec = 60;  // 打盹满 60 秒（+每鸟随机 0~60 秒）蜷身
        private const double BreathPeriodSec = 3.2; // 呼吸周期（秒）
        private const double BreathAmpDip = 1.0;    // 呼吸起伏幅度（DIP，纯视觉偏移）
        private const int PreenMinGapSec = 90;      // 两次大动作（理毛/伸懒腰/蓬羽/单脚）最小间隔秒数
        private const int PreenLoops = 2;           // 理毛播放轮数
        private const int PreenLoopTicks = 20;      // 一轮的 tick 数（5 帧 × 4 tick/帧）
        private const int TuckTicks = 15;           // 蜷身过渡帧持续 tick
        private const int WakeTicks = 15;           // 醒来睁眼帧持续 tick
        private const int LeaveDelayMinTicks = 25;  // 背完词后信使错峰离场的最短倒计时（tick）
        private const int LeaveDelaySpread = 40;    // 离场倒计时随机幅度（25~64 tick ≈ 0.8~2.1s）

        // 单词卡：信封点击的反馈。不自动关——点卡片本体收起，猫头鹰起飞时收走
        private Views.LetterWindow? _letter;
        private long _lastEnvelopePokeMs = long.MinValue / 2;   // 双击连发 down/down/DoubleClick，400ms 内按一次算
        private long _lastDeliverMs;   // 上次投递时刻（手动/自动都算）；构造时取启动时刻 = 开了自动投递也要先等满一个间隔
        private int _breakLetterIdx;   // 休学问候信轮换
        // 休学模式的普通信纸（关掉背单词后，信封仍有信可拆）
        private static readonly string[] BreakLetters =
        {
            "休学进行中：不背词、不提问，只送问候。\n\n歇着吧，咕咕。想继续了，托盘 → 设置里把「背单词」勾回来。",
            "今天天气不错，咕咕。\n\n学习的事，回来再说。信我照送。",
            "猫头鹰待命姿势：翅膀收好、单词收好。\n\n你忙你的，有复习到点我会来。",
        };
        private bool _cardGraded;   // 本卡是否已按过评价按钮（关卡时未评价 = 记 seen）

        // 阶段二/三：信使鸟（增援）生命周期。常驻鸟 _transient=false 时这些机制全部不生效。
        // 2026-12-23 用户定稿：信使落脚后一直等（没有耐心超时），直到用户背了词（评价四键之一，
        // 含跳过）才错峰飞离屏幕；增援节奏归 OwlManager 的投递间隔闸门
        private readonly bool _transient;      // 信使鸟：边缘进场 → 栖息等收信 → 背完词 → 边缘离场
        private int _leaveDelayTicks = -1;     // 待离场倒计时（tick）；-1 = 未安排
        private bool _farewell;                // 办结告别展示中（proud/shrug+倒计时离场）：同步别把它当"无活鸟"再推一把
        // 词库 + 学习进度（%LOCALAPPDATA%\EnchantedDesktop：词书 wordbooks\书名\words.txt，
        // 学习记录 learning.db SQLite，每次点信封现读，改完即生效）；进程级单例，
        // 与托盘菜单（词书切换/导入）共用，避免开两个 learning.db 句柄
        private static readonly WordDeck _deck = WordDeck.Shared;

        // ---- 差事板（任务清单模式）：Kind=Task 的埃罗尔才带这些 ----
        /// <summary>岗位：Vocab=背单词信使 / Task=差事板。决定点鸟语义、待机池、醉飞与生命周期。</summary>
        public OwlKind Kind { get; }
        /// <summary>这只鸟认领的待办（办完/不办时行为层先置 null 再离场，管理器同步据此判断留任）。</summary>
        public TaskItem? Task { get; private set; }
        private Views.TaskCardWindow? _taskCard;   // 任务便签卡（信纸卡的差事版）
        private readonly double _flySpeed;         // 巡航速度（DIP/秒）：埃罗尔慢半拍
        private int _takeoffTicks;                 // 离场蓄力倒计时：埃罗尔滚出屏幕前先蹲一下

        // 显式静态构造函数（哪怕空的）：去掉 beforefieldinit 的"懒到底"语义。
        // 之前没有它，类型初始化被推迟到第一次读 _deck（首次点信封/开托盘菜单），
        // 导致启动时既不播种内置词书、也不打开 learning.db，全堆在用户的第一次操作上
        static OwlBehavior() { }

        public OwlBehavior(Views.OwlWindow window, bool transient = false,
                           OwlKind kind = OwlKind.Vocab, TaskItem? task = null)
        {
            _window = window;
            _transient = transient;
            Kind = kind;
            Task = task;
            _lastDeliverMs = _clock.ElapsedMilliseconds;   // 自动投递首卡也要等满一个间隔，别一开机就弹
            _animator = new Animation.OwlAnimator(window, window.Skin);
            _flySpeed = kind == OwlKind.Task ? 115 : FlySpeed;   // 埃罗尔飞得慢半拍
            _owlSize = new Size(window.Width, window.Height);
            _pos = new Point(window.Left, window.Top);   // 出生点：管理器放在屏幕左缘外（边缘进场）
            var work = SystemParameters.WorkArea;
            _home = new Point(work.Left + 40, work.Bottom - _owlSize.Height - 30);   // 屏内左下等待区
            _minY = work.Top + 4;
            _animator.Play("flap");
            _window.Startled += OnStartled;   // 用户点击/拖拽猫头鹰 → 受惊飞走
            if (kind == OwlKind.Task)
            {
                _window.TaskPoked += OnTaskPoked;   // 点嘴里信封 → 开/收任务卡（点身体走惊吓路径，2026-12-25 用户定）
                // 老家伙更容易犯困：静止 1.5~2.5 分钟点头打盹，40~100 秒后蜷身睡
                _drowseAfterSec = 90 + _rnd.Next(60);
                _drowseTuckAfterSec = 40 + _rnd.Next(60);
            }
            else
            {
                _window.EnvelopePoked += OnEnvelopePoked;   // 点击信封 → 开/关单词卡（不惊飞）
                // 每只鸟的犯困节奏各不相同：多只同屏不会同一刻一起睡着
                _drowseAfterSec = DrowseAfterSec + _rnd.Next(120);
                _drowseTuckAfterSec = DrowseTuckAfterSec + _rnd.Next(60);
            }
            _window.Closed += OnWindowClosed;   // 收回/退出：信纸卡不该比猫头鹰活得久
            _state = State.Returning;   // 边缘进场：从贴边出生点平滑飞回等待区，途中顺带找落点
            // （犯困阈值已在上面按 kind 分支抽签：埃罗尔困得早）
            // 淡入进场（管理器已把 Opacity 设 0）：基值先设 1，动画从 0→1，播完自然落在基值上。
            // 多屏下"屏外飞入"会在外接屏可见（wa 左缘外可能是外接屏），故改为屏内贴边浮现
            _window.Opacity = 1;
            _window.BeginAnimation(Window.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450)));
        }

        // 猫头鹰窗口被收回（Ctrl双击/托盘）或程序退出：立即关掉自己名下的信纸卡/任务卡
        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _letter?.Close();
            _letter = null;
            _taskCard?.Close();
            _taskCard = null;
        }

        // 受惊：只在"停稳"或"悬停/正在落"时逃离；飞行途中点了不重置轨迹。
        // D 补充：打盹中第一击只叫醒（睁眼继续待着），再点一下才飞走。
        // 同伴一概不动；惊飞的这只 2026-12-25 起随机抽签重选落点（避旧宿主：任务栏挪位或飞去别的窗口）
        private void OnStartled()
        {
            if (_drowsing)
            {
                Wake();
                return;
            }
            if (_state is State.Perched or State.Waiting or State.FindingPerch) TakeOff(StartleKind.Click);
        }

        // --- 信封点击：开/关单词卡。不惊飞；打盹中点信封也不叫醒（梦里的单词） ---
        private void OnEnvelopePoked()
        {
            long now = _clock.ElapsedMilliseconds;
            if (now - _lastEnvelopePokeMs < 400) return;
            _lastEnvelopePokeMs = now;

            OwlManager.I.NoteCardActivity();   // 用户来了：增援节奏重置
            if (_letter != null && _letter.IsLoaded)   // 自己的卡开着 → 再点信封 = 收起（未评价 → Closed 里记 seen）
            {
                _letter.FadeClose();   // 置空交给 Closed，别在评价与否的判断之前抢先 null
                return;
            }
            var open = OwlManager.I.CurrentCard;   // 别的鸟的卡开着 → 任意信封都能收卡
            if (open != null && open.IsLoaded) { open.FadeClose(); return; }
            _leaveDelayTicks = -1;   // 新卡要开了：撤掉待离场倒计时
            _lastDeliverMs = now;   // 手动送过一张，自动投递从现在重新计时
            DeliverCard(allowFallback: true);
        }

        // 开一张卡（信封点击与自动投递共用）。休学/无内容各有兜底：
        // allowFallback=false（自动投递）时静默放弃——自动节奏不该弹说明卡打扰。
        // 返回是否真的开了卡。打盹中照开（不叫醒）。
        private bool DeliverCard(bool allowFallback)
        {
            if (_letter != null && _letter.IsLoaded) return false;
            var open = OwlManager.I.CurrentCard;   // 全局只开一张卡（多只猫头鹰共用一个"当前卡"）
            if (open != null && open.IsLoaded) return false;
            var s = AppSettings.Data;

            string? plainText = null;
            WordEntry? entry = null;
            string foot = "";
            if (!s.StudyEnabled)   // 休学：信封只送普通问候信，不送单词卡
            {
                if (!allowFallback) return false;
                _breakLetterIdx = (_breakLetterIdx + 1) % BreakLetters.Length;
                plainText = BreakLetters[_breakLetterIdx];
            }
            else
            {
                int goal = s.DailyNewGoal;
                int todayNew = goal > 0 ? _deck.DailyNewCount() : 0;
                int newLeft = goal <= 0 ? int.MaxValue : Math.Max(0, goal - todayNew);
                entry = _deck.Next(newLeft);   // 到期复习词优先（不受目标限制）；预算耗尽只送复习
                if (entry == null)
                {
                    if (!allowFallback) return false;
                    // 送完了：区分"今日新词达标"与"词书真送完"，文案各说各话
                    plainText = goal > 0 && todayNew >= goal
                        ? $"今日新词已送够 {todayNew}/{goal} 个，咕咕！\n\n" +
                          "到期复习到点照常送。\n" +
                          "想多学几个：托盘 → 设置，把每日目标调大。"
                        : NoMoreText;
                }
                else
                {
                    // 完成度脚注（当前词书名打头）＋今日新词进度；写库失败时换警告文案
                    var (total, known, dueNow) = _deck.Counts();
                    string book = _deck.ActiveBook;
                    string bookPart = book.Length > 0 ? book : "词库";
                    foot = _deck.SaveFailed
                        ? "⚠ 学习进度保存失败，这张卡的记录可能没写上"
                        : goal > 0
                            ? $"{bookPart} {known}/{total} · 待复习 {dueNow} · 今日新词 {Math.Min(todayNew, goal)}/{goal}"
                            : $"{bookPart} {known}/{total} · 待复习 {dueNow}";
                }
            }

            _cardGraded = false;
            _letter = new Views.LetterWindow();
            OwlManager.I.CurrentCard = _letter;
            _letter.Closed += OnLetterClosed;   // 关卡统一收尾：没评价过的单词按"看过一眼"记账
            if (plainText != null)
                _letter.ShowLetter(plainText, BeakAnchor());
            else
            {
                _letter.Graded += OnCardGraded;
                _letter.ShowWord(entry!, foot, BeakAnchor());
            }
            return true;
        }

        // 自动投递：到点 + 停稳（在家/栖枝，含打盹）+ 真有内容才主动送；卡开着/飞行中/休学中都不打扰
        private void MaybeAutoDeliver(long now)
        {
            if (_transient || Kind == OwlKind.Task) return;   // 自动投递归常驻白 owl；差事鸟不背单词
            var s = AppSettings.Data;
            if (!s.AutoDeliver || !s.StudyEnabled) return;
            if (_letter != null && _letter.IsLoaded) return;
            var open = OwlManager.I.CurrentCard;   // 别的鸟的卡开着 = 有人正在学，不打扰
            if (open != null && open.IsLoaded) return;
            if (_state is not (State.Perched or State.Waiting)) return;
            if (now - _lastDeliverMs < (long)(Math.Max(0.5, s.AutoDeliverIntervalMin) * 60000.0)) return;
            bool ok = DeliverCard(allowFallback: false);
            if (ok) _lastDeliverMs = now;
            else TrayIcon.Log("auto delivered nothing (deck empty?)");   // 静默成功不留痕，空手而归才记案底
        }

        // 四档评价：记住了=梯子进一级/毕业；模糊=10min（梯子位保留）；不认识=5min 且梯子归零；跳过=推后 30min。
        // 信使鸟只要背了词（四键之一，跳过也不例外）就完成使命，稍后错峰飞离屏幕；
        // 下一次投递由 OwlManager 的投递间隔闸门安排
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
            if (_transient && _leaveDelayTicks < 0) _leaveDelayTicks = LeaveDelayMinTicks + _rnd.Next(LeaveDelaySpread);
            card.FadeClose();   // 置空交给 Closed
        }

        // 卡片关了（评价关/点本体收/飞走收/程序退）：没评价过的单词按 seen 记账（推后 30min 再见）。
        // 没评价 = 没背 → 信使鸟继续原地等着（2026-12-23 用户定稿：只有背了词才走）
        private void OnLetterClosed(object? sender, EventArgs e)
        {
            if (sender is not Views.LetterWindow card) return;
            if (!_cardGraded && card.CurrentWord != null)
                _deck.MarkSeen(card.CurrentWord.Word);
            if (_letter == card) _letter = null;
            if (OwlManager.I.CurrentCard == card) OwlManager.I.CurrentCard = null;
            OwlManager.I.NoteCardActivity();
        }

        // --- 差事板：点嘴里信封开/收任务卡。打盹中点信封 = 叫醒 + 开卡（任务得醒着办）---
        private void OnTaskPoked()
        {
            long now = _clock.ElapsedMilliseconds;
            if (now - _lastEnvelopePokeMs < 400) return;   // 双击连发按一次算（与信封同款防抖）
            _lastEnvelopePokeMs = now;
            OwlManager.I.NoteCardActivity();
            if (_drowsing) Wake();   // 打盹点鸟：先叫醒（信封是梦里的单词，任务得醒着办）
            if (_taskCard != null && _taskCard.IsLoaded)   // 自己的卡开着 → 再点 = 收起
            {
                _taskCard.FadeClose();
                return;
            }
            var open = OwlManager.I.CurrentCard;   // 别的鸟的卡开着 → 任意一只能收卡
            if (open != null && open.IsLoaded) { open.FadeClose(); return; }
            ShowTaskCard();
        }

        // 弹任务便签卡：办完了/不办了 由 Finished 事件回上来，先放着只收卡
        private void ShowTaskCard()
        {
            if (Task == null) return;
            _taskCard = new Views.TaskCardWindow(Task);
            OwlManager.I.CurrentCard = _taskCard;
            _taskCard.Finished += OnTaskFinished;
            _taskCard.Closed += OnTaskCardClosed;
            _taskCard.ShowCard(BeakAnchor());
        }

        // 差事办结（办完了/不办了）：先摘任务再写库——写库触发管理器同步时这只鸟已"无活在身"，
        // 不会被误判成"拿着已办差的活"而立即逐客；然后播 proud/shrug 摆够派头，再错峰飞走
        private void OnTaskFinished(Views.TaskCardWindow card)
        {
            if (_taskCard != card || Task == null) return;
            bool done = card.LastAction == Views.TaskCardAction.Done;
            var t = Task;
            _farewell = true;   // 必须赶在写库前挂旗：Complete→Changed→SyncTaskOwls 会因 Task==null 调
                                // DismissTask 当场 EnterLeaving，不挂旗 proud/shrug 永远没机会播
            Task = null;
            if (done) TaskStore.Shared.Complete(t.Id);
            else TaskStore.Shared.Abandon(t.Id);
            _idlePlan = new List<(string anim, int dur)> { (done ? "proud" : "shrug", 40), ("perch", 0) };
            _idleStep = -1;
            AdvanceIdle();
            _leaveDelayTicks = 45 + _rnd.Next(30);   // 姿势 40 tick 播满再动身（2026-12-25 起办结必走，强制提醒也不例外）
            card.FadeClose();
        }

        // 任务卡关了（办结关/点本体收/飞走收/程序退）
        private void OnTaskCardClosed(object? sender, EventArgs e)
        {
            if (sender is not Views.TaskCardWindow card) return;
            if (_taskCard == card) _taskCard = null;
            if (OwlManager.I.CurrentCard == card) OwlManager.I.CurrentCard = null;
            OwlManager.I.NoteCardActivity();
        }

        /// <summary>卸差离场：任务被清单里改掉 / 上限调低 / 暂停差事时调用。正在飞也直接改道出屏。</summary>
        public void DismissTask()
        {
            if (_farewell) return;   // 办结告别中：有自己的离场节奏（倒计时到点自己走），别催
            Task = null;
            _leaveDelayTicks = -1;
            if (_state != State.Leaving) EnterLeaving();
        }

        /// <summary>只摘活不赶鸟。2026-12-25 强制提醒语义改为「待办必须有鸟」（卸差一律走鸟）后
        /// 已无调用方，保留备回滚。</summary>
        public void RelinquishTask() => Task = null;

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

        public void Tick(DesktopSnapshot snap)
        {
            if (!_window.IsLoaded) return;
            long now = _clock.ElapsedMilliseconds;
            _dt = Math.Min(0.1, (now - _lastMs) / 1000.0);   // 钳到 100ms：卡顿后不许瞬移
            _lastMs = now;

            // 离场倒计时：到期且停稳 → 动身（飞行中不催，落定再走）。
            // 2026-12-25 用户定：办结/删差 → 告别姿势播满就飞离屏幕，强制提醒不再挽留——
            // 它只管"待办必须有鸟"（鸟被关掉会自动补），不管"没活的鸟留在桌上"
            if (_leaveDelayTicks >= 0)
            {
                if (_leaveDelayTicks > 0) _leaveDelayTicks--;
                if (_leaveDelayTicks == 0 && _state is State.Perched or State.Waiting)
                {
                    _farewell = false;   // 派头摆完了：摘旗，此后卸差/同步对这只鸟照常生效
                    _leaveDelayTicks = -1;
                    EnterLeaving();
                }
            }

            switch (_state)
            {
                case State.Waiting: TickWaiting(snap); break;
                case State.Recovering: TickRecovering(snap); break;
                case State.Flying: TickFlying(snap); break;
                case State.FindingPerch: TickFindingPerch(snap); break;
                case State.Perched: TickPerched(snap); break;
                case State.Returning: TickReturning(snap); break;
                case State.Leaving: TickLeaving(); break;
            }

            // 离地飞行/离场中信纸/任务卡还开着 → 收走（卡片不追着飞）；置空与记账都在 Closed 里做
            if (_state is State.Flying or State.Returning or State.Recovering or State.Leaving)
            {
                if (_letter != null) _letter.FadeClose();
                if (_taskCard != null) _taskCard.FadeClose();
            }
            MaybeAutoDeliver(now);   // 节奏设置：到点且停稳且真有内容 → 主动送一张
            _animator.Tick();
        }

        // --- 等待：在家附近扇翅悬停，定期找落点（通常从 Returning 到家后进入）---
        private void TickWaiting(DesktopSnapshot snap)
        {
            _animator.Play("flap");
            _hoverPhase += 0.08;
            DrunkHoverWobble();   // 埃罗尔：悬停也晃悠悠
            var hover = HoverPoint();
            FaceTowards(hover.X);
            StepTowards(hover, _flySpeed);

            _stateTicks++;
            if (_stateTicks == FirstSearchTicks || _stateTicks % RetargetEveryTicks == 0)
                if (FindTarget(snap, out _target))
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
            DrunkHoverWobble();
            var hover = HoverPoint();
            FaceTowards(hover.X);

            double dist = (hover - _pos).Length;
            double speed = _flySpeed * (dist < 40 ? 0.45 + 0.55 * (dist / 40) : 1);   // 到家前减速
            StepTowards(hover, speed);
            if ((hover - _pos).Length <= ArriveDist)
            {
                _state = State.Waiting;
                _stateTicks = 0;
            }

            _stateTicks++;
            if (_stateTicks == FirstSearchTicks || _stateTicks % RetargetEveryTicks == 0)
                if (FindTarget(snap, out _target))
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

            if (FindTarget(snap, out _target))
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
            _flightS = Math.Min(1, _flightS + _flySpeed * factor * _dt / _motion.Length);

            var p = _motion.Pos(_flightS);
            remain = (1 - _flightS) * _motion.Length;

            if (Kind == OwlKind.Task) _window.SetRoll(_motion.Roll(_flightS));   // 醉飞横滚

            if (remain > GlideMinDist)
            {
                // 巡航：距离远时扇翅与滑翔交替，滑翔带轻微上下浮动；
                // 埃罗尔的切换时长每段随机（节奏不均 + 波浪），白 owl 按整拍切换
                if (--_glideSwitchTicks <= 0)
                {
                    _gliding = !_gliding;
                    _glideSwitchTicks = _gliding ? GlideLen() : FlapLen();
                    _animator.Play(_gliding ? "glide" : "flap");
                }
                _cushion = _motion.Wobble(_flightS) + (_gliding ? Math.Sin(_glidePhase += 0.22) * 1.5 : 0);
                FaceTowards(_target.Pos.X);
                MoveTo(p.X, p.Y);
            }
            else
            {
                // 进近：停滑翔，smoothstep 一路缓降到 35%，贴近时放降落姿势
                _gliding = false;
                FaceTowards(_target.Pos.X);
                _animator.Play(remain <= LandDist ? "land" : "flap");
                _cushion = _motion.Wobble(_flightS);
                if (_flightS >= 1)
                {
                    _cushion = 0;
                    _state = State.FindingPerch;
                    _stateTicks = 0;
                }
                MoveTo(p.X, p.Y);
            }
        }

        // 扇翅/滑翔段时长：白 owl 整拍切换（24/12 tick）；埃罗尔每段随机 = 醉汉不会数拍子
        private int FlapLen() => Kind == OwlKind.Task ? 18 + _rnd.Next(18) : FlapTicks;
        private int GlideLen() => Kind == OwlKind.Task ? 8 + _rnd.Next(16) : GlideTicks;

        // 埃罗尔的悬停也是晃的：显示层垂直起伏 + 轻微横摇（白 owl 悬停平稳）
        private void DrunkHoverWobble()
        {
            if (Kind != OwlKind.Task) return;
            _cushion = Math.Sin(_hoverPhase * 1.7) * 5;
            _window.SetRoll(Math.Sin(_hoverPhase * 1.3) * 4);
        }

        // --- 进入飞行：为这一段生成弧线轨迹（随机朝上鼓出的贝塞尔），进度清零 ---
        private void EnterFlying()
        {
            _motion = new OwlMotion(_pos, _target.Pos, _minY, SystemParameters.WorkArea, _rnd,
                                    Kind == OwlKind.Task ? FlightStyle.Drunk : FlightStyle.Normal);
            _flightS = 0;
            _gliding = false;
            _glideSwitchTicks = 0;
            _state = State.Flying;
            _stateTicks = 0;
        }

        // --- 阶段二：进入离场——沿直线朝面朝一侧的屏幕边缘匀速飞出。不用弧线：OwlMotion
        //     的控制点会夹回工作区内，出屏路径会被掰回来；离场直线更干脆 ---
        private void EnterLeaving()
        {
            _farewell = false;           // 真起飞了，告别结束
            _drowsing = false;
            _drowseStage = 0;
            _wakeTicks = 0;
            _gliding = false;
            _cushion = 0;
            _forceTaskbar = false;       // 离场优先级最高：清掉一切惊飞意图
            _preferHwnd = IntPtr.Zero;
            _hostGoneTicks = 0;
            _panicDelayTicks = -1;
            _idlePlan = new List<(string anim, int dur)>();
            var wa = SystemParameters.WorkArea;
            bool right = _window.FacingRight;
            double exitX = right ? wa.Right + _owlSize.Width + 40 : wa.Left - _owlSize.Width - 40;
            double y = Math.Clamp(_pos.Y, _minY, wa.Bottom - _owlSize.Height - 4);
            _target = new PerchSpot(IntPtr.Zero, new Point(exitX, y),
                                    new Rect(wa.Left, wa.Top, wa.Width, wa.Height));
            _state = State.Leaving;
            _stateTicks = 0;
            _animator.Play("flap");
            _takeoffTicks = Kind == OwlKind.Task ? 9 : 0;   // 埃罗尔离场先蹲一下蓄力（TickLeaving 开头）
            _window.SetRoll(0);
        }

        // --- 阶段二：离场飞行——全程巡航不减速，出屏即关窗（Closed → 收卡 + 注销）---
        private void TickLeaving()
        {
            if (_takeoffTicks > 0)
            {
                // 蓄力起跳：原地播 take 三连（蹲下→蹬腿→展开），家什都不要了直接开溜
                _takeoffTicks--;
                _animator.Play("take");
                FaceTowards(_target.Pos.X);
                return;
            }
            _animator.Play("flap");
            FaceTowards(_target.Pos.X);
            if (StepTowards(_target.Pos, _flySpeed * 1.3))
            {
                TrayIcon.Log("owl leaving -> Close");
                _window.Close();
            }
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

            // 竞态收口：选点时避开的站位，同伴可能在我飞行途中才真正落定（或改了目标）——
            // 贴地前对同宿主站位再做一次距离校验，比 1/3 身位还近（=超过 2/3 重叠，快叠罗汉了）
            // 就让位重选；阈值须与 PickX 最深挤档（owlW/3，2026-12-25 重叠梯度）同口径
            foreach (var m in OwlManager.I.PerchMarks(this))
                if (m.hwnd == _target.Hwnd && Math.Abs(x - m.x) < _owlSize.Width / 3.0)
                {
                    Retarget(snap);
                    return;
                }

            MoveTo(x, now.Top - _owlSize.Height + PositionCalculator.EdgeOverlapDip);

            _perchHwnd = _target.Hwnd;
            _perchBounds = now;
            _state = State.Perched;
            _stateTicks = 0;
            _settleTicks = 0;            // 触发降落下沉缓冲
            _forceTaskbar = false;       // 惊飞意图已兑现：落定即清
            _preferHwnd = IntPtr.Zero;
            _forceFailCount = 0;
            _hostGoneTicks = 0;
            _panicDelayTicks = -1;
            TrayIcon.Log($"owl perched x={x:0} host={_perchHwnd}");
            _drowsing = false;
            _drowseStage = 0;
            _drowseSec = 0;
            _wakeTicks = 0;
            _stillSec = 0;
            _idlePlan = new List<(string anim, int dur)>();
            _nextActionTicks = NewActionDelay();
            _window.SetRoll(0);          // 落定摆正：醉飞横滚只属于空中
            _animator.Play("perch");
            // 埃罗尔的招牌：四成概率撞晕头星——落地缓过来之前头顶冒圈圈
            if (Kind == OwlKind.Task && _rnd.NextDouble() < 0.4)
            {
                _idlePlan = new List<(string anim, int dur)> { ("dizzy", 24 + _rnd.Next(18)), ("perch", 0) };
                _idleStep = -1;
                AdvanceIdle();
            }
            _window.SetFacing(true);
        }

        // --- 栖息：分级反应 + 跟随 + 闲时小动作/打盹 ---
        private void TickPerched(DesktopSnapshot snap)
        {
            if (!TryHostBounds(snap, _perchHwnd, out var now))
            {
                // 宿主窗口消失（被关/最小化）：先 2 拍确认防 DWM 抖动误判，再各自错峰惊翅几拍，
                // 随后起飞强制落任务栏——用户规则：关掉小窗，窗上的猫头鹰随机飞，最终都落任务栏
                if (_perchHwnd != IntPtr.Zero)
                {
                    if (++_hostGoneTicks < 2) return;
                    if (_panicDelayTicks < 0)
                    {
                        _panicDelayTicks = _rnd.Next(24);   // 0~0.8s 错峰：一群鸟不是同一拍炸窝
                        _drowsing = false;
                        _drowseStage = 0;
                        _wakeTicks = 0;
                        _idlePlan = new List<(string anim, int dur)>();
                        _animator.Play("flap");
                        return;
                    }
                    if (_panicDelayTicks > 0) { _panicDelayTicks--; return; }
                    TakeOff(StartleKind.HostGone);
                    return;
                }
                TakeOff();   // 任务栏没探到（竖放/自动隐藏）：老规矩任意找落点
                return;
            }
            _hostGoneTicks = 0;

            double dx = now.Left - _perchBounds.Left, dy = now.Top - _perchBounds.Top;

            // B：快速移动升级制——先展翅警示（仍跟随），累计够多才起飞；
            // 累计跨越零散静止拍（拖动换手），真正安静下来几拍才清零。
            // 快速挪窗触发的起飞 = 挪窗惊飞：之后优先落回这同一个窗（用户规则）
            bool fast = Math.Abs(dx) > FastMovePerTick || Math.Abs(dy) > FastMovePerTick;
            if (fast)
            {
                Wake();
                _wakeTicks = 0;   // 快速拖动不播"醒来睁眼"：直接展翅警示
                _calmTicks = 0;
                if (++_fastTicks > FastTakeoffTicks) { TakeOff(StartleKind.HostMove); return; }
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

            // 用户把窗口拖高到屏幕顶：顶上已站不下 → 起飞（否则会跟着宿主爬出屏幕）；仍想落回原窗
            if (now.Top < _owlSize.Height + 4) { TakeOff(StartleKind.HostMove); return; }

            if (dx != 0 || dy != 0)
            {
                Wake();   // 慢速移动同样打断打盹并清零静止计时
                var range = _calc.XRange(now, _owlSize.Width, _perchHwnd == IntPtr.Zero);
                if (range == null) { TakeOff(StartleKind.HostMove); return; }   // 窗口被压得太窄，站不下了
                _pos.X = Math.Clamp(_pos.X + dx, range.Value.min, range.Value.max);
                _pos.Y = Math.Max(_minY, _pos.Y + dy);      // 跟随也不许越过工作区顶
                ApplyPos();
            }
            _perchBounds = now;

            // 任务栏栖息（2026-12-24 用户定）：任务栏是正经席位，不是等着"升级"的临时落脚——
            // 新窗口出现不再吸引树上的鸟（旧的升级抽签会一见新窗就扑上去，又吵又假）。
            // 鸟只在真有理由时挪窝：被点惊、宿主关/拖、遮挡、离场。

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

            // D：静止计时 → 打盹；打盹期间不做待机小动作，只呼吸起伏。
            // 小动作还在播（理毛/歪头）时等它播完再睡，不做"理毛理到一半睡着"
            _stillSec += _dt;
            _secSincePreen += _dt;
            if (!_drowsing && _idlePlan.Count == 0 && _stillSec >= _drowseAfterSec)
            {
                _drowsing = true;
                _drowseSec = 0;
                _drowseStage = 1;
                _wakeTicks = 0;
                _breathPhase = 0;
                _idlePlan = new List<(string anim, int dur)>();   // 打断进行中的小动作
                _animator.Play("drowsy");                          // 半眯 ↔ 闭眼：慢慢点困
                TrayIcon.Log($"owl drowsy x={_pos.X:0}");
            }

            if (_drowsing)
            {
                // 打盹深化：先半眯/闭眼打盹，困够了蜷身（过渡帧），再缩成一团睡
                _drowseSec += _dt;
                if (_drowseStage == 1 && _drowseSec >= _drowseTuckAfterSec)
                {
                    _drowseStage = 2;
                    _idleTicks = TuckTicks;
                    _animator.Play("sleep_tuck");
                    TrayIcon.Log($"owl sleep_tuck x={_pos.X:0}");
                }
                else if (_drowseStage == 2 && --_idleTicks <= 0)
                {
                    _drowseStage = 3;
                    _animator.Play("sleep");
                    TrayIcon.Log($"owl sleep x={_pos.X:0}");
                }
            }
            else if (_wakeTicks > 0)
            {
                // 醒来睁眼帧：播完回 perch（不打断正在进行的 idle 计划，醒来后重新安排）
                if (--_wakeTicks <= 0) _animator.Play("perch");
            }
            else if (_idlePlan.Count > 0)
            {
                if (--_idleTicks <= 0) AdvanceIdle();
            }
            else if (--_nextActionTicks <= 0)
            {
                StartIdleAction();
            }
        }

        // --- 起飞：进入稳定期（上扬+横漂），随后按惊飞缘由挑目标（FindTarget）---
        private void TakeOff(StartleKind kind = StartleKind.Env)
        {
            TrayIcon.Log($"owl takeoff from host={_perchHwnd} state={_state} kind={kind}");
            // 挪窗惊飞不避旧宿主（就是要落回去）；点惊避旧宿主走随机抽签（2026-12-25）；宿主被关强制任务栏
            _avoidHwnd = kind == StartleKind.HostMove ? IntPtr.Zero : _perchHwnd;
            _preferHwnd = kind == StartleKind.HostMove ? _perchHwnd : IntPtr.Zero;
            _forceTaskbar = kind == StartleKind.HostGone;
            _forceFailCount = 0;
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
            _drowseStage = 0;
            _drowseSec = 0;
            _wakeTicks = 0;
            _stillSec = 0;
            _hostGoneTicks = 0;
            _panicDelayTicks = -1;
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
            _drowseStage = 0;
            _drowseSec = 0;
            _breathPhase = 0;
            _wakeTicks = WakeTicks;
            _nextActionTicks = NewActionDelay();
            _animator.Play("wake");   // 醒来睁眼帧，播完（TickPerched 倒计时）回 perch
            TrayIcon.Log($"owl wake x={_pos.X:0}");
        }

        // --- 选目标：带"惊飞意图"的落点搜索 ---
        // 强制任务栏（宿主被关）→ 只找任务栏，连续 3 次落空才放弃强制（任务栏竖放/自动隐藏时防死等）；
        // 定向回窗（挪窗惊飞）→ 先试原宿主当前边界，站不下这一轮就先常规找（意图保留到落定/宿主消失）；
        // 其余（点惊/常规）→ 抽签：所有可见窗口 + 任务栏平等候选，洗牌随机定宿主（2026-12-25 用户规则）
        private bool FindTarget(DesktopSnapshot snap, out PerchSpot spot)
        {
            var taken = OwlManager.I.PerchMarks(this);
            if (_forceTaskbar)
            {
                if (_calc.TryFindTaskbarPerch(snap, _owlSize.Width, _owlSize.Height, taken, out spot))
                {
                    _forceFailCount = 0;
                    return true;
                }
                spot = default;
                if (++_forceFailCount >= 3) _forceTaskbar = false;
                return false;
            }
            if (_preferHwnd != IntPtr.Zero)
            {
                var w = snap.ByHwnd(_preferHwnd);
                if (w == null) _preferHwnd = IntPtr.Zero;   // 原宿主没了：定向作废
                else if (_calc.TryWindowPerch(w, snap, _owlSize.Width, _owlSize.Height, IntPtr.Zero, taken, out spot))
                {
                    _preferHwnd = IntPtr.Zero;
                    return true;
                }
                // 原宿主在但这会儿站不下（可能还在拖动中）：保留意图，本轮走常规、下轮再试
            }
            return _calc.TryFindPerch(snap, _owlSize.Width, _owlSize.Height, _avoidHwnd, taken, out spot);
        }

        private void Retarget(DesktopSnapshot snap)
        {
            _animator.Play("flap");
            if (FindTarget(snap, out _target))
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

        // --- 阶段二/三：给 OwlManager 的调度与落点选点用的只读状态 ---
        /// <summary>是否已停稳（栖息/在家悬停）——增援调度要求全员停稳才派新鸟。</summary>
        public bool IsSettled => _state is State.Perched or State.Waiting;

        /// <summary>当前站位（宿主 hwnd + 左上角 x）；未栖息返回 false。供落点选点避开同伴站位。
        /// 飞行中/降落中的鸟也上报自己的既定目标——否则两只同时在飞的鸟互相看不见，
        /// 会各自锁到同一个位置叠罗汉（实测 809/813 DIP 撞位）。</summary>
        public bool TryGetPerchMark(out (IntPtr hwnd, double x) mark)
        {
            if (_state == State.Perched) { mark = (_perchHwnd, _pos.X); return true; }
            if (_state is State.Flying or State.FindingPerch) { mark = (_target.Hwnd, _target.Pos.X); return true; }
            mark = default;
            return false;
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

        // --- 待机小动作（2026-12-23 换装 32 帧站立家族：全池随机，每只鸟独立抽签） ---
        // 小动作随时可做；大动作（理毛/伸懒腰/蓬羽/单脚独立）距上次够久才开放（~30% 概率）
        private void StartIdleAction()
        {
            if (Kind == OwlKind.Task) { StartErrolIdleAction(); return; }   // 埃罗尔有自己的动作库

            if (_secSincePreen >= PreenMinGapSec && _rnd.NextDouble() < 0.30)
            {
                _secSincePreen = 0;
                switch (_rnd.Next(4))
                {
                    case 0:   // 理毛：5 帧 × 4 tick × 2 轮（1~2 组）
                        _idlePlan = new() { ("preen", (1 + _rnd.Next(2)) * PreenLoops * PreenLoopTicks), ("perch", 0) };
                        break;
                    case 1:   // 伸懒腰：mid→stretch→mid→perch，一轮 36 tick（1~2 轮）
                        _idlePlan = new() { ("stretch", (1 + _rnd.Next(2)) * 36), ("perch", 0) };
                        break;
                    case 2:   // 抖羽蓬身：fluff↔fluff_settle，一轮 14 tick（2~3 轮）
                        _idlePlan = new() { ("fluff", (2 + _rnd.Next(2)) * 14), ("perch", 0) };
                        break;
                    default:  // 金鸡独立：站一会儿（2~4.3 秒）
                        _idlePlan = new() { ("oneleg", 60 + _rnd.Next(70)), ("perch", 0) };
                        break;
                }
                TrayIcon.Log($"owl idle {_idlePlan[0].anim} x={_pos.X:0}");
                _idleStep = -1;
                AdvanceIdle();
                return;
            }

            int pick = _rnd.Next(100);
            if (pick < 20)
                _idlePlan = new() { ("blink", BlinkTicks), ("perch", 0) };              // 眨眼 0.2s
            else if (pick < 34)
                _idlePlan = new() { ("breath", 52 * (1 + _rnd.Next(2))), ("perch", 0) }; // 呼吸点头 1.7~3.4s
            else if (pick < 50)
            {
                // 左右张望：mid 帧做过渡，先看一边再看另一边
                bool leftFirst = _rnd.Next(2) == 0;
                string a = leftFirst ? "head_left" : "head_right", am = leftFirst ? "head_left_mid" : "head_right_mid";
                string b = leftFirst ? "head_right" : "head_left", bm = leftFirst ? "head_right_mid" : "head_left_mid";
                _idlePlan = new()
                {
                    (am, 12), (a, 26), (am, 10), ("perch", 8),
                    (bm, 10), (b, 26), (bm, 10), ("perch", 0),
                };
            }
            else if (pick < 64)
            {
                // 歪头：左歪 → 回正 → 右歪 → 回正
                bool leftFirst = _rnd.Next(2) == 0;
                string a = leftFirst ? "tilt" : "tilt_right", b = leftFirst ? "tilt_right" : "tilt";
                _idlePlan = new()
                {
                    (a, 34), ("tilt_back", 16), (b, 34), ("tilt_back", 16), ("perch", 0),
                };
            }
            else if (pick < 74)
                _idlePlan = new() { ("lookenv", 36 * (1 + _rnd.Next(2))), ("perch", 0) };  // 张望/低头看信封 1.2~2.4s
            else if (pick < 82)
                _idlePlan = new() { ("lookup", 28 + _rnd.Next(30)), ("perch", 0) };       // 抬头看天 1~2s
            else if (pick < 88)
                _idlePlan = new() { ("wink", 10 + _rnd.Next(8)), ("perch", 0) };          // 俏皮单眼眨
            else if (pick < 94)
                _idlePlan = new() { ("alert", 22 + _rnd.Next(24)), ("perch", 0) };        // 警觉张望
            else
                _idlePlan = new() { ("winksleepy", 14 + _rnd.Next(10)), ("perch", 0) };   // 困困地眯一只眼

            TrayIcon.Log($"owl idle {_idlePlan[0].anim} x={_pos.X:0}");
            _idleStep = -1;
            AdvanceIdle();
        }

        // --- 埃罗尔的待机池（owl02 皮肤动画表：老信使的小毛病）---
        // 大动作（挠头/伸翅膀/发抖/摇头晃脑）距上次够久才开放；小动作全随机
        private void StartErrolIdleAction()
        {
            if (_secSincePreen >= PreenMinGapSec && _rnd.NextDouble() < 0.35)
            {
                _secSincePreen = 0;
                switch (_rnd.Next(4))
                {
                    case 0:   // 抬脚挠头：5 帧 × 5 tick 一轮（1~2 组）
                        _idlePlan = new() { ("scratch", (1 + _rnd.Next(2)) * 25), ("perch", 0) };
                        break;
                    case 1:   // 半展翅膀伸懒腰：3 帧 × 10 tick = 30 一轮（1~2 轮）
                        _idlePlan = new() { ("stretch", (1 + _rnd.Next(2)) * 30), ("perch", 0) };
                        break;
                    case 2:   // 抖毛发怵：两帧快速交替 6 tick 一轮
                        _idlePlan = new() { ("shiver", (2 + _rnd.Next(2)) * 6), ("perch", 0) };
                        break;
                    default:  // 摇头晃脑
                        _idlePlan = new() { ("shake", 14 + _rnd.Next(14)), ("perch", 0) };
                        break;
                }
                TrayIcon.Log($"owl idle {_idlePlan[0].anim} x={_pos.X:0}");
                _idleStep = -1;
                AdvanceIdle();
                return;
            }

            int pick = _rnd.Next(100);
            if (pick < 22)
                _idlePlan = new() { ("blink", BlinkTicks), ("perch", 0) };                // 浑浊眼慢眨 0.2s
            else if (pick < 44)
                _idlePlan = new() { ("breath", 66 * (1 + _rnd.Next(2))), ("perch", 0) };  // 垂头喘息 2.2~4.4s
            else if (pick < 62)
            {
                // 左右张望：浑浊眼慢慢扫一圈
                bool leftFirst = _rnd.Next(2) == 0;
                string a = leftFirst ? "look_left" : "look_right";
                string b = leftFirst ? "look_right" : "look_left";
                _idlePlan = new()
                {
                    (a, 24 + _rnd.Next(12)), ("perch", 8),
                    (b, 24 + _rnd.Next(12)), ("perch", 0),
                };
            }
            else if (pick < 74)
                _idlePlan = new() { ("shake", 12 + _rnd.Next(12)), ("perch", 0) };        // 摇头晃脑
            else if (pick < 84)
                _idlePlan = new() { ("pant", 24 + _rnd.Next(24)), ("perch", 0) };         // 喘 0.8~1.6s
            else if (pick < 92)
                _idlePlan = new() { ("blink", 12 + _rnd.Next(8)), ("perch", 0) };         // 眯一会儿
            else
                _idlePlan = new() { ("shrug", 16 + _rnd.Next(16)), ("perch", 0) };        // 耸肩：爱咋咋地

            TrayIcon.Log($"owl idle {_idlePlan[0].anim} x={_pos.X:0}");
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
