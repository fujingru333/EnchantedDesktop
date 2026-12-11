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
        private static readonly IntPtr MA_NOACTIVATE = new(3);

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
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return MA_NOACTIVATE;
            }
            return IntPtr.Zero;
        }

        // 动画层换帧
        internal void ShowFrame(System.Windows.Media.ImageSource src) => Bird.Source = src;

        // 朝向：帧素材一律朝右，向左移动时水平镜像
        internal void SetFacing(bool facingRight) => Flip.ScaleX = facingRight ? 1 : -1;

        // 临时开发用：Ctrl+双击关闭（防止误触；阶段五/六换成托盘控制）。
        private void OwlWindow_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Close();
        }
    }
}
