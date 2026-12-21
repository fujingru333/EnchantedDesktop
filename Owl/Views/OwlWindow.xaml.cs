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

        public OwlWindow()
        {
            InitializeComponent();

            Env.Source = FrameStore.Envelope();   // 信封叠层贴图（换帧只动位置，图源不变）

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

        // --- 信封叠层 ---
        // 锚点矩形（画布 260² 坐标）换帧时由动画层送来；画布 → 窗口 DIP 缩放固定 0.5。
        // 点击判定也走这份矩形（原奶油色谓词随旧信封被盖住而作废）。
        private Rect _envBox = Rect.Empty;
        private const double CanvasToDip = 0.5;

        /// <summary>换帧：按锚点表重摆信封叠层（外扩盖住烤入旧信封，最小 34×22 保持设计尺寸）。</summary>
        internal void ShowEnvelope(string frame)
        {
            if (!FrameStore.EnvelopeBoxes.TryGetValue(frame, out var b))
            {
                _envBox = Rect.Empty;
                Env.Visibility = Visibility.Hidden;
                return;
            }
            double x = b.X - 5, y = b.Y - 5;
            double w = Math.Max(b.Width + 10, 34), h = Math.Max(b.Height + 10, 22);
            _envBox = new Rect(x, y, w, h);
            Env.Width = w * CanvasToDip;
            Env.Height = h * CanvasToDip;
            Env.Margin = new Thickness(x * CanvasToDip, y * CanvasToDip, 0, 0);
            Env.Visibility = Visibility.Visible;
        }

        /// <summary>每个心跳：更新信封摆角（度，绕顶边中点=喙的挂点）。</summary>
        internal void SwayEnvelope(double angleDeg) => EnvSway.Angle = angleDeg;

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

        private void RaiseStartled() => Startled?.Invoke();

        private void OwlWindow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Ctrl 按住时不惊飞：等双击判定收归 MouseDoubleClick 的 Close()，
            // 否则双击第一击先惊飞、猫头鹰飞走、第二击落空，收回永远不生效
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            if (HitEnvelope(e.GetPosition(this))) { EnvelopePoked?.Invoke(); return; }
            RaiseStartled();
        }

        // Ctrl+双击 = 收回猫头鹰（托盘可再放出；退出程序只走托盘菜单，防误触杀程序）。
        private void OwlWindow_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Close(); return; }
            if (HitEnvelope(e.GetPosition(this))) { EnvelopePoked?.Invoke(); return; }   // 信封上双击也按开/关信处理
            RaiseStartled();
        }
    }
}
