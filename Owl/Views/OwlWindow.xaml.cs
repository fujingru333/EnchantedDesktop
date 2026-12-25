using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using EnchantedDesktop.Owl.Animation;

namespace EnchantedDesktop.Owl.Views
{
    /// <summary>
    /// 猫头鹰窗口（阶段一：静态显示）。透明、置顶、永不抢焦点。
    /// 飞行、行为、多只管理在后续阶段加入。
    /// </summary>
    public partial class OwlWindow : Window
    {
        // 与 MainWindow 相同的无干扰三件套（将来抽成公共工具类）
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_NOACTIVATE = 0x08000000;
        private const long WS_EX_TOOLWINDOW = 0x00000080;
        private const uint WM_MOUSEACTIVATE = 0x0021;
        private const int WM_NCHITTEST = 0x0084;
        private static readonly IntPtr MA_NOACTIVATE = new(3);
        private static readonly IntPtr HTCLIENT = new(1);
        private static readonly IntPtr HTTRANSPARENT = new(-1);

        private double _dpi = 1;   // 猫头鹰只在主屏，取主屏缩放即可

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        /// <summary>皮肤目录名：Owl01 白猫头鹰 / Owl02 埃罗尔，FrameStore 据此取帧。</summary>
        public string Skin { get; }

        /// <summary>岗位：Vocab=背单词信使，Task=差事板。决定点击语义（惊飞 vs 开任务卡）。</summary>
        public OwlKind Kind { get; }

        public OwlWindow(string skin = "Owl01", OwlKind kind = OwlKind.Vocab)
        {
            Skin = skin;
            Kind = kind;
            InitializeComponent();

            if (skin == "Owl02")
            {
                // 埃罗尔：信封烤在每一帧里——隐藏 Env，用基础站姿替换 XAML 里的 Owl01 默认帧
                Env.Visibility = Visibility.Hidden;
                Bird.Source = Animation.FrameStore.Get("stand", skin);
            }
            else
            {
                // 白 owl 也改原生帧（2026-12-24 用户定）：信封烘进 owl_*.png，叠层取消；
                // Env 元素保留占位（EnvelopeBoxes 锚点表仍做点击判定用），恒隐藏
                Env.Visibility = Visibility.Hidden;
            }

            // 阶段一先停在屏幕左下角（和右下角的肖像错开）；阶段三接入环境感知后由停留位置计算决定
            var work = SystemParameters.WorkArea;
            Left = work.Left + 24;
            Top = work.Bottom - Height - 24;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            // WS_EX_NOACTIVATE：点击猫头鹰不抢焦点
            // WS_EX_TOOLWINDOW：不进任务栏和 Alt+Tab
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));

            _dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return MA_NOACTIVATE;
            }
            if (msg == WM_NCHITTEST)
            {
                // 自己按 alpha 回答命中：实心像素 HTCLIENT（可点猫头鹰），透明像素 HTTRANSPARENT
                // （系统把点击转发给身后窗口——默认整窗矩形都会拦截，正是"挡住按钮"的原因）。
                // lParam 是物理屏幕坐标（PMv2 收到时不再虚拟化）；窗口 Left/Top 是 DIP。
                int x = unchecked((short)(long)lParam);
                int y = unchecked((short)(((long)lParam >> 16) & 0xFFFF));
                handled = true;
                return HitTestPhysical(x, y) ? HTCLIENT : HTTRANSPARENT;
            }
            return IntPtr.Zero;
        }

        // 物理屏幕坐标 → 当前帧画布像素，查 alpha 掩码；朝左时水平镜像
        private bool HitTestPhysical(int physX, int physY)
        {
            var (cw, ch) = Bird.MaskSize;
            if (cw == 0 || ActualWidth < 1 || ActualHeight < 1) return true;   // 掩码没就绪 → 按矩形处理
            double fx = (physX - Left * _dpi) / (ActualWidth * _dpi) * cw;
            double fy = (physY - Top * _dpi) / (ActualHeight * _dpi) * ch;
            int px = (int)fx, py = (int)fy;
            if (Flip.ScaleX < 0) px = cw - 1 - px;
            return Bird.IsOpaque(px, py) || EnvelopeContains(px, py);   // 信封叠层可能探出鸟轮廓外
        }

        // 动画层换帧
        internal void ShowFrame(System.Windows.Media.ImageSource src) => Bird.Source = src;

        // --- 信封点击判定 ---
        // 锚点矩形（画布 260² 坐标）随帧由动画层送来；信封像素已烤进帧图，矩形只剩点击判定一个用途
        private Rect _envBox = Rect.Empty;

        /// <summary>换帧：只同步信封点击判定矩形（外扩 5、最小 34×22 保持易点）。
        /// 信封已烤进帧图（2026-12-24 用户定：原生嘴含信封，不再二次叠加）——
        /// 不贴叠层、不轻摆；烤入像素就在矩形上，点到的和看到的一致。
        /// 埃罗尔（Task）查 ErrolEnvelopeBoxes：信封叼在喙下，各帧位置随姿势变（2026-12-25 扫描实测）；
        /// 白 owl 查 EnvelopeBoxes。</summary>
        internal void ShowEnvelope(string frame)
        {
            var table = Kind == OwlKind.Task ? FrameStore.ErrolEnvelopeBoxes : FrameStore.EnvelopeBoxes;
            if (!table.TryGetValue(frame, out var b))
            {
                _envBox = Rect.Empty;
                return;
            }
            double x = b.X - 5, y = b.Y - 5;
            double w = Math.Max(b.Width + 10, 34), h = Math.Max(b.Height + 10, 22);
            _envBox = new Rect(x, y, w, h);
        }

        /// <summary>醉飞横滚（度，绕窗口中心）：埃罗尔飞行时的左右摇晃；白 owl 恒 0。</summary>
        internal void SetRoll(double angleDeg) => Roll.Angle = angleDeg;

        // 画布像素坐标是否落在当前信封锚点矩形内（外扩 3 容差，点得稍偏也算）
        private bool EnvelopeContains(int px, int py)
        {
            if (_envBox.IsEmpty) return false;
            const double tol = 3;
            return px >= _envBox.X - tol && px <= _envBox.Right + tol &&
                   py >= _envBox.Y - tol && py <= _envBox.Bottom + tol;
        }

        // 窗口坐标 DIP → 当前帧画布像素（与 HitTestPhysical 同款换算，含朝向镜像）→ 是否信封
        private bool HitEnvelope(Point winPos)
        {
            var (cw, ch) = Bird.MaskSize;
            if (cw == 0 || ActualWidth < 1 || ActualHeight < 1) return false;
            int px = (int)(winPos.X / ActualWidth * cw);
            int py = (int)(winPos.Y / ActualHeight * ch);
            if (Flip.ScaleX < 0) px = cw - 1 - px;
            bool hit = EnvelopeContains(px, py);
            return hit;
        }

        // 朝向：帧素材一律朝右，向左移动时水平镜像
        internal void SetFacing(bool facingRight) => Flip.ScaleX = facingRight ? 1 : -1;

        /// <summary>当前朝向（信纸卡片弹在喙的那一侧要用）。</summary>
        internal bool FacingRight => Flip.ScaleX > 0;

        /// <summary>用户点了/按住拖了猫头鹰 → 受惊飞走（行为层订阅）。Ctrl+双击仍是关闭。</summary>
        internal event Action? Startled;

        /// <summary>点了信封 → 不惊飞，由行为层展示/收起信纸卡片。</summary>
        internal event Action? EnvelopePoked;

        /// <summary>点了埃罗尔嘴里的信封 → 开/收任务卡（2026-12-25 用户定：信封=任务卡，身体=惊飞，
        /// 与白 owl「信封=信纸卡、身体=惊飞」对称）。</summary>
        internal event Action? TaskPoked;

        private void RaiseStartled() => Startled?.Invoke();

        private void OwlWindow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Ctrl 按住时不惊飞：等双击判定收归 MouseDoubleClick 的 Close()，
            // 否则双击第一击先惊飞、猫头鹰飞走、第二击落空，收回永远不生效
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            // 2026-12-25 用户定：两种鸟同构——信封=卡片（白 owl 信纸卡/埃罗尔任务卡），身体=惊吓互动。
            // 埃罗尔睡着点信封：任务得醒着办 → 叫醒+开卡（OnTaskPoked）；点身体：首击只叫醒，次击飞走
            if (HitEnvelope(e.GetPosition(this)))
            {
                if (Kind == OwlKind.Task) TaskPoked?.Invoke(); else EnvelopePoked?.Invoke();
                return;
            }
            RaiseStartled();
        }

        // Ctrl+双击 = 收回猫头鹰（托盘可再放出；退出程序只走托盘菜单，防误触杀程序）。
        private void OwlWindow_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Close(); return; }
            if (HitEnvelope(e.GetPosition(this)))   // 信封上双击也按开/关卡处理
            {
                if (Kind == OwlKind.Task) TaskPoked?.Invoke(); else EnvelopePoked?.Invoke();
                return;
            }
            RaiseStartled();
        }
    }
}
