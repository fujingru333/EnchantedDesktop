using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace EnchantedDesktop.Owl.Views
{
    /// <summary>
    /// 信纸/单词卡：点猫头鹰嘴里的信封弹出。奶油信纸 + 蜡封，淡入 + 升起动画。
    /// 单词卡（ShowWord）= 单词大字 + 音标/释义/例句（空栏隐藏）+「认识了」「继续复习」两枚蜡封按钮；
    /// 纯信纸（ShowLetter）用于"词库送完"之类的说明卡。
    /// 与 OwlWindow 同款无干扰三件套（NOACTIVATE 不抢焦点 / TOOLWINDOW 不进 Alt+Tab / Topmost）。
    /// 生命周期：不自动关——点卡片本体收起（淡出；按钮自己吃掉 MouseDown 不触发），或行为层在猫头鹰起飞时调 FadeClose 收走。
    /// </summary>
    public partial class LetterWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_NOACTIVATE = 0x08000000;
        private const long WS_EX_TOOLWINDOW = 0x00000080;
        private const uint WM_MOUSEACTIVATE = 0x0021;
        private static readonly IntPtr MA_NOACTIVATE = new(3);

        private bool _closing;

        /// <summary>本卡携带的单词（纯信纸为 null）；按钮回调把卡片带回，行为层据此写进度。</summary>
        internal WordEntry? CurrentWord { get; private set; }
        internal event Action<LetterWindow>? KnownPressed;
        internal event Action<LetterWindow>? ReviewPressed;

        public LetterWindow()
        {
            InitializeComponent();
            // 用户可见中文全部代码赋值：本机 XAML 编译管线把含中文的字符串编成乱码（实测 Title 变 U+9167...）
            Title = "信纸";
            CaptionText.Text = "✉ 猫头鹰专送";
            KnownBtn.Content = "✓ 认识了";
            ReviewBtn.Content = "↻ 继续复习";
            Opacity = 0;   // 先隐形 Show，定位准确后再淡入（避免出生闪现在左上角）
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE) { handled = true; return MA_NOACTIVATE; }
            return IntPtr.Zero;
        }

        /// <summary>单词卡：填单词/音标/释义/例句（空栏隐藏对应行）→ 定位 → 淡入升起。</summary>
        internal void ShowWord(WordEntry entry, Point anchor)
        {
            CurrentWord = entry;
            WordText.Text = entry.Word;
            WordText.Visibility = Visibility.Visible;
            PhoneticText.Text = entry.Phonetic;
            PhoneticText.Visibility = entry.Phonetic.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            BodyText.Text = entry.Definition;
            ExampleText.Text = entry.Example;
            ExampleText.Visibility = entry.Example.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowCard(anchor);
        }

        /// <summary>纯信纸：一段文字（"词库送完"说明卡等）。</summary>
        internal void ShowLetter(string text, Point anchor)
        {
            CurrentWord = null;
            WordText.Visibility = Visibility.Collapsed;
            PhoneticText.Visibility = Visibility.Collapsed;
            BodyText.Text = text;
            ExampleText.Visibility = Visibility.Collapsed;
            ShowCard(anchor);
        }

        /// <summary>填内容 → 定位 → 淡入升起。anchor 是卡片左上角的期望位置（屏幕 DIP），
        /// 这里按实际量出的尺寸夹回工作区。</summary>
        private void ShowCard(Point anchor)
        {
            Left = anchor.X;
            Top = anchor.Y;
            Show();
            UpdateLayout();   // SizeToContent=Height：显示后才量得到实际高度

            var work = SystemParameters.WorkArea;
            double w = ActualWidth, h = ActualHeight;
            double x = Math.Clamp(anchor.X, work.Left + 4, Math.Max(work.Left + 4, work.Right - w - 18));
            double y = Math.Clamp(anchor.Y, work.Top + 4, Math.Max(work.Top + 4, work.Bottom - h - 4));
            Left = x;
            Top = y;

            var fade = new DoubleAnimation(1, TimeSpan.FromMilliseconds(180));
            var rise = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fade);
            Rise.BeginAnimation(TranslateTransform.YProperty, rise);
        }

        /// <summary>淡出收起；重复调用安全。</summary>
        internal void FadeClose()
        {
            if (_closing) return;
            _closing = true;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150));
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
        }

        // 点信纸本体 = 收起（用户约定：卡片不自动关，点了才关）
        private void Letter_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => FadeClose();

        // 两枚按钮：只上报给行为层（写进度 + 收卡）；ButtonBase 吃掉 MouseDown，不会走到上面的收卡
        private void KnownBtn_Click(object sender, RoutedEventArgs e) => KnownPressed?.Invoke(this);
        private void ReviewBtn_Click(object sender, RoutedEventArgs e) => ReviewPressed?.Invoke(this);
    }
}
