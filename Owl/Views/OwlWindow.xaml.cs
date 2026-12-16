using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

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
            return Bird.IsOpaque(px, py);
        }

        // 动画层换帧
        internal void ShowFrame(System.Windows.Media.ImageSource src) => Bird.Source = src;

        // 朝向：帧素材一律朝右，向左移动时水平镜像
        internal void SetFacing(bool facingRight) => Flip.ScaleX = facingRight ? 1 : -1;

        /// <summary>当前朝向（信纸卡片弹在喙的那一侧要用）。</summary>
        internal bool FacingRight => Flip.ScaleX > 0;

        /// <summary>用户点了/按住拖了猫头鹰 → 受惊飞走（行为层订阅）。Ctrl+双击仍是关闭。</summary>
        internal event Action? Startled;

        /// <summary>点了信封 → 不惊飞，由行为层展示/收起信纸卡片。</summary>
        internal event Action? EnvelopePoked;

        private void RaiseStartled() => Startled?.Invoke();

        // 窗口坐标 DIP → 当前帧画布像素（与 HitTestPhysical 同款换算，含朝向镜像）→ 是否信封
        private bool HitEnvelope(Point winPos)
        {
            var (cw, ch) = Bird.MaskSize;
            if (cw == 0 || ActualWidth < 1 || ActualHeight < 1) return false;
            int px = (int)(winPos.X / ActualWidth * cw);
            int py = (int)(winPos.Y / ActualHeight * ch);
            if (Flip.ScaleX < 0) px = cw - 1 - px;
            return Bird.IsEnvelope(px, py);
        }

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
