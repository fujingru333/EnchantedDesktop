using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using EnchantedDesktop.Desktop;

namespace EnchantedDesktop.Owl
{
    /// <summary>信纸卡/任务卡的公共门面：管理器只管"全局唯一 + 一键收起"，不关心卡的具体内容。</summary>
    public interface ICardWindow
    {
        bool IsLoaded { get; }
        void FadeClose();
    }

    /// <summary>所有跟随心跳更新的桌面实体（猫头鹰、以后的肖像动画等）。</summary>
    public interface IOwlTickable
    {
        /// <summary>心跳驱动。snap = 本 tick 的桌面快照，由 OwlManager 采集一次、全体共用
        /// （多只猫头鹰不重复探窗）。</summary>
        void Tick(DesktopSnapshot snap);
    }

    /// <summary>
    /// 全局唯一 30Hz 心跳：一只 DispatcherTimer 驱动所有猫头鹰的行为与动画。
    /// 设计基线：绝不为单个实体单独开计时器。
    /// 生命周期：Register 防重复；Unregister 后列表空则心跳停摆（下次 Register 再拉起）；
    /// 实体窗口 Closed 时自清理（LaunchOwl 挂钩），谁创建谁注销。
    /// 阶段二/三：每 tick 采集一份桌面快照传给所有实体；猫头鹰列表化（0 号常驻 + 信使增援）；
    /// 卡片全局唯一（CurrentCard，信纸/任务便签共用一把椅子）；增援调度按"信封多久没人理会"派信使鸟。
    /// 差事板（任务清单模式）：TaskStore 每条待办派一只埃罗尔（Owl02 皮肤），数量 =
    /// min(待办数, TaskOwlCap)，办完才离场；与背单词的常驻/信使共用落点容量与站位避让。
    /// </summary>
    public sealed class OwlManager
    {
        private static readonly OwlManager InstanceField = new();
        public static OwlManager I => InstanceField;

        /// <summary>桌上一只猫头鹰的登记项：窗口 + 岗位 + 行为，三者同生共死。</summary>
        private sealed class OwlEntry
        {
            public Views.OwlWindow Win = null!;
            public OwlKind Kind;
            public Behavior.OwlBehavior Behavior = null!;
        }

        private DispatcherTimer? _heartbeat;
        private readonly List<IOwlTickable> _tickables = new();
        private readonly List<OwlEntry> _entries = new();       // 全部在桌上的猫头鹰（白 owl + 埃罗尔）
        private readonly DesktopMonitor _monitor = new();       // 快照采集移到管理器：全体共用一份
        private readonly Random _spawnRnd = new();              // 出生点抖动（避免多只同刻出生重叠）
        private double _dpiX = 1.5, _dpiY = 1.5;                // 主屏缩放；LaunchOwl 时按窗口实测刷新

        /// <summary>全局唯一卡片（信纸/任务便签）：多只猫头鹰同一时刻最多开一张（谁开的谁持有，关卡时置空）。</summary>
        public ICardWindow? CurrentCard { get; set; }

        /// <summary>差事暂停（托盘勾选，运行期状态不落盘）：桌上的埃罗尔全体卸差，待办留在清单里。</summary>
        public bool TaskPaused { get; set; }

        /// <summary>托盘「猫头鹰」总开关的勾选态。不再由"桌上有没有鸟"反推——强制提醒开启时
        /// 勾掉总开关灰 owl 留在原地，勾选态必须独立于 entries（2026-12-25 用户定）。</summary>
        public bool MasterOn { get; private set; } = true;

        // 增援调度：投递节奏=用户设置的自动投递间隔——信封一直没人理会，每满一个间隔派一只信使，
        // 直到数量上限；一有卡片互动（开卡/关卡/评价）全部重新计时。
        // 2026-12-25 用户定：桌上已有鸟时改"抽签补位"——到点按概率派、鸟越多概率越低，
        // 抽不中就等一个随机窗口再抽；不再走一只立刻补一只地把数量钉回上限
        private long _lastCardMs = Environment.TickCount64;
        private long _lastDispatchMs = long.MinValue / 2;   // 上次派信使时刻
        private long _nextRollMs = long.MinValue / 2;       // 补位抽签落空后的下一个随机抽签时刻

        private OwlManager()
        {
            // 差事清单任何增删改 → 立刻对齐桌上的差事鸟（UI 线程内触发，直接同步安全）
            TaskStore.Shared.Changed += SyncTaskOwls;
        }

        /// <summary>
        /// 放一只白猫头鹰上桌面。transient=false 常驻鸟（自动投递引擎，永不自行离场）；
        /// true 信使鸟（增援）：边缘飞入 → 栖息等收信 → 信被处理 → 边缘离场。
        /// 出生点一律在工作区内部贴边：行为构造后由 Returning 平滑飞入等待区，Opacity 淡入进场。
        /// </summary>
        public void LaunchOwl(bool transient = false)
        {
            int cap = Math.Max(1, AppSettings.Data.OwlCount);
            int vocabCount = 0;
            foreach (var e in _entries) if (e.Kind == OwlKind.Vocab) vocabCount++;
            if (vocabCount >= (transient ? cap : 1)) return;   // 常驻只此一只；信使受数量上限约束
            var win = new Views.OwlWindow();
            SpawnAtEdge(win);
            _entries.Add(new OwlEntry { Win = win, Kind = OwlKind.Vocab, Behavior = AttachBehavior(win, transient) });
        }

        /// <summary>放一只差事鸟（埃罗尔，Owl02 皮肤）：认领一条待办，办完/不办/清单撤掉才离场。</summary>
        private void LaunchTaskOwl(TaskItem task)
        {
            var win = new Views.OwlWindow("Owl02", OwlKind.Task);
            SpawnAtEdge(win);
            var behavior = AttachBehavior(win, transient: false, OwlKind.Task, task);
            _entries.Add(new OwlEntry { Win = win, Kind = OwlKind.Task, Behavior = behavior });
            TrayIcon.Log($"task owl launched for #{task.Id}");
        }

        // 出生点：主工作区内部贴边（多显示器时 wa 左缘外可能是外接屏的可见区，不能真出屏）
        private void SpawnAtEdge(Views.OwlWindow win)
        {
            var wa = SystemParameters.WorkArea;
            win.Left = wa.Left + 6;
            win.Top = wa.Bottom - win.Height - 40 - _spawnRnd.Next(80);
            win.Opacity = 0;
            win.Show();
            var dpi = VisualTreeHelper.GetDpi(win);
            _dpiX = dpi.DpiScaleX;
            _dpiY = dpi.DpiScaleY;
        }

        // 建行为、注册心跳、挂窗口关闭自清理（两种岗位共用）
        private Behavior.OwlBehavior AttachBehavior(Views.OwlWindow win, bool transient,
            OwlKind kind = OwlKind.Vocab, TaskItem? task = null)
        {
            var behavior = new Behavior.OwlBehavior(win, transient, kind, task);
            Register(behavior);
            var entryKind = kind;
            win.Closed += (_, _) =>   // 收回（Ctrl双击/托盘/离场关窗）或退出：实体自清理
            {
                TrayIcon.Log($"OwlManager: owl Closed -> Unregister (left={_entries.Count - 1})");
                for (int i = _entries.Count - 1; i >= 0; i--)
                    if (ReferenceEquals(_entries[i].Win, win)) _entries.RemoveAt(i);
                if (_entries.Count == 0) MasterOn = false;   // 桌面彻底没鸟（Ctrl双击收干净/退出）→ 勾选态回位
                Unregister(behavior);
                // 差事鸟非办结离场（被收走）→ 补一只接手；总开关收回进行中不补（不挂旗会打架：
                // 每关一只就补一只，桌面永远清不空，"放出常驻白 owl"分支永远走不到 → 召不回来）
                if (entryKind == OwlKind.Task && !_teardown) SyncTaskOwls();
            };
            return behavior;
        }

        // 总开关收回进行中：差事鸟关窗钩子暂停补位（见 Closed 处理器里的说明）
        private bool _teardown;

        /// <summary>托盘「猫头鹰」总开关。放出=常驻白 owl + 按待办补差事鸟；收回=白 owl 一律收，
        /// 灰 owl 收不收看「强制提醒」——开着就留在原地不动（2026-12-25 用户定），关着才一起收回。</summary>
        public void ToggleOwl()
        {
            if (MasterOn)
            {
                MasterOn = false;
                _teardown = true;   // 必须先挂旗再开始关：收差事鸟时挡住 Closed 的补位同步
                                    // （不挡：每关一只就补一只，桌面永远清不空）
                try
                {
                    foreach (var e in _entries.ToList())
                    {
                        if (e.Kind == OwlKind.Vocab || !AppSettings.Data.ForceReminder) e.Win.Close();
                    }
                }
                finally { _teardown = false; }
            }
            else
            {
                MasterOn = true;
                LaunchOwl();
                SyncTaskOwls();   // 强制提醒留下的灰 owl：手上的活还在岗就原样留任（不挪窝不重置）
            }
        }

        // --- 差事板同步：桌上的差事鸟 ↔ 待办清单双向对齐（任务数 × 上限）---
        // 触发点：清单增删改 / 上限调整 / 暂停切换 / 差事鸟非正常关窗 / 启动（托盘、设置窗、App 都会调）。
        // 留任规则：手上的活还在前 want 条待办里 → 继续站岗；否则（活被清单里办掉/上限收紧/暂停）卸差离场。
        public void SyncTaskOwls()
        {
            var taskOwls = new List<OwlEntry>();
            foreach (var e in _entries) if (e.Kind == OwlKind.Task) taskOwls.Add(e);

            if (TaskPaused)
            {
                foreach (var e in taskOwls) e.Behavior.DismissTask();
                return;
            }

            // 2026-12-25 用户定稿的强制提醒语义：「待办必须有鸟」——
            // 手上的活还在待办里 → 鸟在岗；被 Ctrl 双击收掉也由 Closed 钩子同步补一只（"哪怕关掉还是在"）；
            // 活办掉/删掉/上限收紧 → 对应鸟飞离屏幕（告别路径走 OwlBehavior 自己的倒计时，这里只管清单侧变更）
            int cap = Math.Max(1, AppSettings.Data.TaskOwlCap);
            var pending = TaskStore.Shared.Pending();
            int want = Math.Min(pending.Count, cap);
            var desired = new HashSet<long>();
            for (int i = 0; i < want; i++) desired.Add(pending[i].Id);

            var kept = new HashSet<long>();
            foreach (var e in taskOwls)
            {
                var t = e.Behavior.Task;
                if (t != null && desired.Contains(t.Id)) kept.Add(t.Id);
                else e.Behavior.DismissTask();   // 手上的活不在岗了（办掉/清单里没了/上限收紧）：走鸟
            }
            foreach (var t in pending)   // 空缺补新鸟（认领还没人接的待办，排队顺序=清单顺序）
            {
                if (kept.Count >= want) break;
                if (kept.Contains(t.Id)) continue;
                kept.Add(t.Id);
                LaunchTaskOwl(t);
            }
        }

        public void Register(IOwlTickable tickable)
        {
            if (_tickables.Contains(tickable)) return;   // 防重复注册
            _tickables.Add(tickable);
            StartIfNeeded();
        }

        /// <summary>实体注销；全部注销后心跳停摆，不留空转的 DispatcherTimer。</summary>
        public void Unregister(IOwlTickable tickable)
        {
            _tickables.Remove(tickable);
            if (_tickables.Count == 0 && _heartbeat != null)
            {
                _heartbeat.Stop();
                _heartbeat = null;
            }
        }

        /// <summary>卡片互动上报（点信封/点鸟/开卡/关卡都算）：增援倒计时重置。</summary>
        public void NoteCardActivity()
        {
            _lastCardMs = Environment.TickCount64;
        }

        /// <summary>其他猫头鹰当前栖息的 (宿主hwnd, x) 列表：落点选点避开同宿主的已占站位。</summary>
        public List<(IntPtr hwnd, double x)> PerchMarks(object excludeSelf)
        {
            var marks = new List<(IntPtr, double)>();
            foreach (var t in _tickables)
                if (t is Behavior.OwlBehavior b && !ReferenceEquals(b, excludeSelf) && b.TryGetPerchMark(out var m))
                    marks.Add(m);
            return marks;
        }

        // --- 阶段三增援（2026-12-23 改投递间隔节奏）：信封一直没人理会，每满一个"自动投递
        //     间隔"从边缘派一只信使鸟，直到数量上限。信使背完词（四键之一，含跳过）才离场，
        //     下一只仍按间隔来——双闸=Max(上次卡片互动, 上次派鸟)，刚学完/刚派完都重新计时---
        private void MaybeReinforce()
        {
            int cap = Math.Max(1, AppSettings.Data.OwlCount);
            int vocabCount = 0;
            foreach (var e in _entries) if (e.Kind == OwlKind.Vocab) vocabCount++;
            if (cap < 2 || !AppSettings.Data.StudyEnabled) return;   // 单只模式/休学：安安静静
            if (CurrentCard != null || vocabCount == 0 || vocabCount >= cap) return;   // 卡开着=有人正在学
            long now = Environment.TickCount64;
            long waitMs = (long)(Math.Max(0.5, AppSettings.Data.AutoDeliverIntervalMin) * 60000.0);
            if (now - Math.Max(_lastCardMs, _lastDispatchMs) < waitMs) return;
            if (now < _nextRollMs) return;   // 上次抽签没中：等下一个随机窗口再抽
            foreach (var t in _tickables)
                if (t is Behavior.OwlBehavior b && !b.IsSettled) return;   // 有鸟在飞说明桌面正乱，不动抽签
            // 补位抽签（2026-12-25 用户定）：人数自己有起有落才自然——鸟越多越不急着补，
            // 抽不中不连抽（每 tick 都抽=必中），安排一个随机窗口之后再试
            double chance = vocabCount switch { 1 => 0.55, 2 => 0.40, 3 => 0.30, 4 => 0.22, _ => 0.15 };
            if (_spawnRnd.NextDouble() >= chance)
            {
                _nextRollMs = now + (long)(waitMs * (0.5 + _spawnRnd.NextDouble()));   // 0.5~1.5 个间隔后再抽
                TrayIcon.Log($"reinforce roll missed (on desk={vocabCount}, re-roll in {(_nextRollMs - now) / 60000.0:0.##} min)");
                return;
            }
            LaunchOwl(transient: true);
            _lastDispatchMs = now;
            _nextRollMs = long.MinValue / 2;
            TrayIcon.Log($"reinforce owl dispatched ({vocabCount + 1}/{cap}, interval {waitMs / 60000.0:0.##} min)");
        }

        private void StartIfNeeded()
        {
            if (_heartbeat != null) return;
            _heartbeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };  // ~30Hz
            _heartbeat.Tick += (s, e) =>
            {
                var snap = _monitor.Capture(_dpiX, _dpiY);   // 一次快照供全体共用
                // 倒序遍历：Tick 里实体可能把自己注销
                for (int i = _tickables.Count - 1; i >= 0; i--) _tickables[i].Tick(snap);
                MaybeReinforce();
            };
            _heartbeat.Start();
        }
    }
}
