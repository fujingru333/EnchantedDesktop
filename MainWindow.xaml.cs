using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace EnchantedDesktop
{
    /// <summary>
    /// 桌面魔法肖像窗口：透明、置顶、永不抢焦点，可拖动、点击有反馈。
    /// </summary>
    public partial class MainWindow : Window
    {
        // --- Win32：窗口样式 / 光标 ---
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_NOACTIVATE = 0x08000000;
        private const long WS_EX_TOOLWINDOW = 0x00000080;
        private const uint WM_MOUSEACTIVATE = 0x0021;
        private static readonly IntPtr MA_NOACTIVATE = new(3);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Win32Point pt);

        [StructLayout(LayoutKind.Sequential)]
        private struct Win32Point { public int X; public int Y; }

        // --- 拖动状态 ---
        private bool _dragging;
        private Point _dragOffset;      // 按下时鼠标相对窗口左上角的偏移
        private DpiScale _dpi;

        public MainWindow()
        {
            InitializeComponent();

            // 出现在屏幕右下角、任务栏上方（用户拖动过的位置暂不保存，阶段六再加）
            var work = SystemParameters.WorkArea;
            Left = work.Right - Width - 24;
            Top = work.Bottom - Height - 24;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            // WS_EX_NOACTIVATE：点击肖像时焦点仍留在用户正在用的软件上
            // WS_EX_TOOLWINDOW：不显示任务栏图标，也不出现在 Alt+Tab 里
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        }

        // 双保险：即使有软件尝试把焦点递给这个窗口，也直接拒绝激活
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return MA_NOACTIVATE;
            }
            return IntPtr.Zero;
        }

        // MARK: - 拖动与点击反馈

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            PlayBounce();
            StartDrag();
        }

        private void Window_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || !GetCursorPos(out var pt)) return;
            // GetCursorPos 是物理像素，Left/Top 是逻辑单位，除以 DPI 缩放换算
            Left = pt.X / _dpi.DpiScaleX - _dragOffset.X;
            Top = pt.Y / _dpi.DpiScaleY - _dragOffset.Y;
        }

        private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }

        private void StartDrag()
        {
            if (!GetCursorPos(out var pt)) return;
            _dpi = VisualTreeHelper.GetDpi(this);
            _dragOffset = new Point(pt.X / _dpi.DpiScaleX - Left, pt.Y / _dpi.DpiScaleY - Top);
            _dragging = true;
            CaptureMouse();   // 按住期间鼠标事件都归窗口，拖出边界也不会"脱手"
        }

        // 点击反馈：轻轻弹一下（阶段四会扩展成真正的表情回应）
        private void PlayBounce()
        {
            var pop = new DoubleAnimation
            {
                From = 1.07,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(240),
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 },
            };
            Bounce.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            Bounce.BeginAnimation(ScaleTransform.ScaleYProperty, pop.Clone());
        }

        // 临时开发用：Ctrl+双击退出（防止单击弹跳/拖动时误触关闭；阶段六换成托盘菜单"退出"）。
        private void Window_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Close();
        }
    }
}
