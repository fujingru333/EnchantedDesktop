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
    /// </summary>
    public sealed class OwlManager
    {
        private static readonly OwlManager InstanceField = new();
        public static OwlManager I => InstanceField;

        private DispatcherTimer? _heartbeat;
        private readonly List<IOwlTickable> _tickables = new();

        /// <summary>阶段三起：创建一只会找真实窗口停留的猫头鹰（行为决策在 OwlBehavior）。</summary>
        public void LaunchOwl()
        {
            var win = new Views.OwlWindow();
            win.Show();
            Register(new Behavior.OwlBehavior(win));
        }

        public void Register(IOwlTickable tickable)
        {
            _tickables.Add(tickable);
            StartIfNeeded();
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
