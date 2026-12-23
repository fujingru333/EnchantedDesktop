using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using EnchantedDesktop.Desktop;

namespace EnchantedDesktop.Owl
{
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
    /// 信纸卡全局唯一（CurrentCard）；增援调度按"信封多久没人理会"派信使鸟。
    /// </summary>
    public sealed class OwlManager
    {
        private static readonly OwlManager InstanceField = new();
        public static OwlManager I => InstanceField;

        private DispatcherTimer? _heartbeat;
        private readonly List<IOwlTickable> _tickables = new();
        private readonly List<Views.OwlWindow> _owls = new();   // 全部在桌上的猫头鹰（含信使）
        private readonly DesktopMonitor _monitor = new();       // 快照采集移到管理器：全体共用一份
        private readonly Random _spawnRnd = new();              // 出生点抖动（避免多只同刻出生重叠）
        private double _dpiX = 1.5, _dpiY = 1.5;                // 主屏缩放；LaunchOwl 时按窗口实测刷新

        /// <summary>全局唯一信纸卡：多只猫头鹰同一时刻最多开一张（谁开的谁持有，关卡时置空）。</summary>
        public Views.LetterWindow? CurrentCard { get; set; }

        /// <summary>猫头鹰当前是否在桌面上（托盘菜单勾选态 / 左键开关用）。</summary>
        public bool OwlRunning => _owls.Count > 0;

        // 增援调度：投递节奏=用户设置的自动投递间隔——信封一直没人理会，每满一个间隔派一只信使，
        // 直到数量上限；一有卡片互动（开卡/关卡/评价）全部重新计时
        private long _lastCardMs = Environment.TickCount64;
        private long _lastDispatchMs = long.MinValue / 2;   // 上次派信使时刻

        /// <summary>
        /// 放一只猫头鹰上桌面。transient=false 常驻鸟（自动投递引擎，永不自行离场）；
        /// true 信使鸟（增援）：边缘飞入 → 栖息等收信 → 信被处理/久等超时 → 边缘离场。
        /// 出生点一律在屏幕左缘外：行为构造后由 Returning 平滑飞入等待区（阶段二边缘进场）。
        /// </summary>
        public void LaunchOwl(bool transient = false)
        {
            int cap = Math.Max(1, AppSettings.Data.OwlCount);
            if (_owls.Count >= (transient ? cap : 1)) return;   // 常驻只此一只；信使受数量上限约束
            var win = new Views.OwlWindow();
            var wa = SystemParameters.WorkArea;
            // 出生点必须在主工作区**内部**贴边：多显示器时 wa 左缘外往往是外接屏的可见区，
            // "屏外飞入"会变成在外接屏上排队起飞（用户实测可见）。改为屏内贴边 + Opacity 淡入
            // （淡入由 OwlBehavior 构造启动）：视觉 = 贴着屏幕边缘浮现再飞向岗位，外接屏零动作
            win.Left = wa.Left + 6;
            win.Top = wa.Bottom - win.Height - 40 - _spawnRnd.Next(80);
            win.Opacity = 0;
            win.Show();
            var dpi = VisualTreeHelper.GetDpi(win);
            _dpiX = dpi.DpiScaleX;
            _dpiY = dpi.DpiScaleY;
            _owls.Add(win);
            var behavior = new Behavior.OwlBehavior(win, transient);
            Register(behavior);
            win.Closed += (_, _) =>   // 收回（Ctrl双击/托盘/离场关窗）或退出：实体自清理
            {
                TrayIcon.Log($"OwlManager: owl Closed -> Unregister (left={_owls.Count - 1})");
                _owls.Remove(win);
                Unregister(behavior);
            };
        }

        /// <summary>收回/放出猫头鹰（托盘左键单击、右键菜单勾选、猫头鹰 Ctrl+双击共用同一入口）。
        /// 放出=常驻一只；收回=全部（含信使）。</summary>
        public void ToggleOwl()
        {
            if (_owls.Count > 0)
            {
                foreach (var w in _owls.ToList()) w.Close();   // Closed → 各自 Unregister，全空后心跳自停
            }
            else LaunchOwl();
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

        /// <summary>卡片互动上报（点信封/开卡/关卡都算）：增援倒计时重置。</summary>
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
            if (cap < 2 || !AppSettings.Data.StudyEnabled) return;   // 单只模式/休学：安安静静
            if (CurrentCard != null || _owls.Count == 0 || _owls.Count >= cap) return;   // 卡开着=有人正在学
            long now = Environment.TickCount64;
            long waitMs = (long)(Math.Max(0.5, AppSettings.Data.AutoDeliverIntervalMin) * 60000.0);
            if (now - Math.Max(_lastCardMs, _lastDispatchMs) < waitMs) return;
            foreach (var t in _tickables)
                if (t is Behavior.OwlBehavior b && !b.IsSettled) return;   // 有鸟在飞说明桌面正乱，不添乱
            LaunchOwl(transient: true);
            _lastDispatchMs = now;
            TrayIcon.Log($"reinforce owl dispatched ({_owls.Count}/{cap}, interval {waitMs / 60000.0:0.##} min)");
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
