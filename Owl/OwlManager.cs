using System.Windows.Threading;

namespace EnchantedDesktop.Owl
{
    /// <summary>所有跟随心跳更新的桌面实体（猫头鹰、以后的肖像动画等）。</summary>
    public interface IOwlTickable
    {
        void Tick();
    }

    /// <summary>
    /// 全局唯一 30Hz 心跳：一只 DispatcherTimer 驱动所有猫头鹰的行为与动画。
    /// 设计基线：绝不为单个实体单独开计时器。
    /// 生命周期：Register 防重复；Unregister 后列表空则心跳停摆（下次 Register 再拉起）；
    /// 实体窗口 Closed 时自清理（LaunchOwl 挂钩），谁创建谁注销——多实体将来只是加注册，无需重构。
    /// </summary>
    public sealed class OwlManager
    {
        private static readonly OwlManager InstanceField = new();
        public static OwlManager I => InstanceField;

        private DispatcherTimer? _heartbeat;
        private readonly List<IOwlTickable> _tickables = new();
        private Views.OwlWindow? _owl;   // 当前猫头鹰窗口（单只；多只化时改列表）

        /// <summary>猫头鹰当前是否在桌面上（托盘菜单勾选态 / 左键开关用）。</summary>
        public bool OwlRunning => _owl != null;

        /// <summary>创建一只会找真实窗口停留的猫头鹰（行为决策在 OwlBehavior）。已在运行则忽略（防重复注册）。</summary>
        public void LaunchOwl()
        {
            if (_owl != null) return;
            var win = new Views.OwlWindow();
            _owl = win;
            win.Show();
            var behavior = new Behavior.OwlBehavior(win);
            Register(behavior);
            win.Closed += (_, _) =>   // 收回（Ctrl双击/托盘）或退出：实体自清理
            {
                TrayIcon.Log("OwlManager: owl Closed → Unregister");
                _owl = null;
                Unregister(behavior);
            };
        }

        /// <summary>收回/放出猫头鹰（托盘左键单击、右键菜单勾选、猫头鹰 Ctrl+双击共用同一入口）。</summary>
        public void ToggleOwl()
        {
            if (_owl != null) _owl.Close();   // Closed → 自动 Unregister，全部注销后心跳自停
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

        private void StartIfNeeded()
        {
            if (_heartbeat != null) return;
            _heartbeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };  // ~30Hz
            _heartbeat.Tick += (s, e) =>
            {
                // 倒序遍历：Tick 里实体可能把自己注销
                for (int i = _tickables.Count - 1; i >= 0; i--) _tickables[i].Tick();
            };
            _heartbeat.Start();
        }
    }
}
