using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace EnchantedDesktop.Owl.Views
{
    /// <summary>四档评价（阶段3 的四枚按钮）。</summary>
    internal enum CardGrade { Remembered, Fuzzy, Unknown, Skip }

    /// <summary>
    /// 信纸/单词卡：点猫头鹰嘴里的信封弹出。奶油信纸 + 蜡封，淡入 + 升起动画。
    /// 单词卡三段式（ShowWord）：阶段1 回忆 = 单词 + 音标 +「你知道它的意思吗？」+「看答案」；
    /// 点看答案揭底 = 释义/例句 + 四按钮（记住了/有点模糊/不认识/先跳过）+ 完成度脚注；
    /// 纯信纸（ShowLetter）用于"词库送完"之类的说明卡。
    /// 与 OwlWindow 同款无干扰三件套（NOACTIVATE 不抢焦点 / TOOLWINDOW 不进 Alt+Tab / Topmost）。
    /// 生命周期：不自动关——点卡片本体收起（淡出；按钮自己吃掉 MouseDown 不触发），或行为层在猫头鹰起飞时调 FadeClose 收走；
    /// 关卡统一由行为层监听 Closed 收尾：没评价过的单词按"看过一眼"记 seen。
    /// </summary>
    public partial class LetterWindow : Window, ICardWindow
    {
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_NOACTIVATE = 0x08000000;
        private const long WS_EX_TOOLWINDOW = 0x00000080;
        private const uint WM_MOUSEACTIVATE = 0x0021;
        private static readonly IntPtr MA_NOACTIVATE = new(3);

        private bool _closing;
        private string? _footnote;
        private bool _exampleOpen;   // 例句折叠状态（方案甲）：每次揭底默认收起

        /// <summary>本卡携带的单词（纯信纸为 null）；行为层据此写进度。</summary>
        internal WordEntry? CurrentWord { get; private set; }
        /// <summary>最近按下的评价按钮（Graded 事件携带）。</summary>
        internal CardGrade LastGrade { get; private set; }
        internal event Action<LetterWindow>? Graded;

        public LetterWindow()
        {
            InitializeComponent();
            // 用户可见中文全部代码赋值：本机 XAML 编译管线把含中文的字符串编成乱码（实测 Title 变 U+9167...）
            Title = "信纸";
            CaptionText.Text = "✉ 猫头鹰专送";
            QuestionText.Text = "你知道它的意思吗？\n先在心里回忆一下，再点「看答案」。";
            RevealBtn.Content = "看答案";
            RememberedBtn.Content = "记住了";
            FuzzyBtn.Content = "有点模糊";
            UnknownBtn.Content = "不认识";
            SkipBtn.Content = "先跳过";
            ExampleToggle.Text = "例句 ▸";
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

        /// <summary>
        /// 单词卡（回忆阶段）：只亮单词/音标/提问/看答案；释义例句与评价按钮先藏着。
        /// footnote = 完成度脚注文本（揭底后显示；null/空 = 不显示）。
        /// </summary>
        internal void ShowWord(WordEntry entry, string? footnote, Point anchor)
        {
            CurrentWord = entry;
            _footnote = footnote;
            WordText.Text = entry.Word;
            WordText.Visibility = Visibility.Visible;
            PhoneticText.Text = entry.Phonetic;
            PhoneticText.Visibility = entry.Phonetic.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            BodyText.Text = entry.Definition;
            ExampleText.Text = entry.Example;
            BodyText.Visibility = Visibility.Collapsed;
            ExampleText.Visibility = Visibility.Collapsed;
            ExampleToggle.Visibility = Visibility.Collapsed;
            Divider2.Visibility = Visibility.Collapsed;
            GradeGrid.Visibility = Visibility.Collapsed;
            FootnoteText.Visibility = Visibility.Collapsed;
            QuestionText.Visibility = Visibility.Visible;
            RevealBtn.Visibility = Visibility.Visible;
            ShowCard(anchor);
        }

        /// <summary>纯信纸：一段文字（"词库送完"说明卡等）。</summary>
        internal void ShowLetter(string text, Point anchor)
        {
            CurrentWord = null;
            WordText.Visibility = Visibility.Collapsed;
            PhoneticText.Visibility = Visibility.Collapsed;
            QuestionText.Visibility = Visibility.Collapsed;
            ExampleText.Visibility = Visibility.Collapsed;
            ExampleToggle.Visibility = Visibility.Collapsed;
            Divider2.Visibility = Visibility.Collapsed;
            GradeGrid.Visibility = Visibility.Collapsed;
            RevealBtn.Visibility = Visibility.Collapsed;
            FootnoteText.Visibility = Visibility.Collapsed;
            BodyText.Text = text;
            ShowCard(anchor);
        }

        // 「看答案」：揭底 —— 亮出释义/例句开关/分隔线/四按钮/脚注，并按新高度重新夹位置
        private void RevealBtn_Click(object sender, RoutedEventArgs e)
        {
            QuestionText.Visibility = Visibility.Collapsed;
            RevealBtn.Visibility = Visibility.Collapsed;
            if (BodyText.Text.Length > 0) BodyText.Visibility = Visibility.Visible;
            if (ExampleText.Text.Length > 0)
            {
                // 例句默认收起成一行开关（方案甲）：补充材料点开才占地方
                _exampleOpen = false;
                ExampleText.Visibility = Visibility.Collapsed;
                ExampleToggle.Visibility = Visibility.Visible;
            }
            else
            {
                ExampleToggle.Visibility = Visibility.Collapsed;
            }
            Divider2.Visibility = Visibility.Visible;
            GradeGrid.Visibility = Visibility.Visible;
            if (!string.IsNullOrEmpty(_footnote))
            {
                FootnoteText.Text = _footnote;
                FootnoteText.Visibility = Visibility.Visible;
            }
            UpdateLayout();   // SizeToContent=Height：揭底后卡片长高，可能顶出屏幕下缘
            ClampToWork();
        }

        // 例句折叠开关：展开/收起全文；吃掉 MouseDown，不触发点卡收起
        private void ExampleToggle_MouseDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (ExampleText.Text.Length == 0) return;
            _exampleOpen = !_exampleOpen;
            ExampleText.Visibility = _exampleOpen ? Visibility.Visible : Visibility.Collapsed;
            ExampleToggle.Text = _exampleOpen ? "例句 ▾" : "例句 ▸";
            UpdateLayout();
            ClampToWork();   // 展开长高后重新夹位置
        }

        // 四枚评价按钮：只上报给行为层（写库 + 收卡）；ButtonBase 吃掉 MouseDown，不会走到收卡
        private void RememberedBtn_Click(object sender, RoutedEventArgs e) => Press(CardGrade.Remembered);
        private void FuzzyBtn_Click(object sender, RoutedEventArgs e) => Press(CardGrade.Fuzzy);
        private void UnknownBtn_Click(object sender, RoutedEventArgs e) => Press(CardGrade.Unknown);
        private void SkipBtn_Click(object sender, RoutedEventArgs e) => Press(CardGrade.Skip);

        private void Press(CardGrade grade)
        {
            LastGrade = grade;
            Graded?.Invoke(this);
        }

        /// <summary>填内容 → 定位 → 淡入升起。anchor 是卡片左上角的期望位置（屏幕 DIP），
        /// 这里按实际量出的尺寸夹回工作区。</summary>
        private void ShowCard(Point anchor)
        {
            Left = anchor.X;
            Top = anchor.Y;
            Show();
            UpdateLayout();   // SizeToContent=Height：显示后才量得到实际高度
            ClampToWork();

            // 淡入目标 = 用户设置的不透明度（设置窗口可调；默认 1.0 全不透明）
            var fade = new DoubleAnimation(AppSettings.Data.LetterOpacity, TimeSpan.FromMilliseconds(180));
            var rise = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fade);
            Rise.BeginAnimation(TranslateTransform.YProperty, rise);
        }

        // 按当前实际尺寸夹回工作区（出生与揭底长高后都调）
        private void ClampToWork()
        {
            var work = SystemParameters.WorkArea;
            double w = ActualWidth, h = ActualHeight;
            Left = Math.Clamp(Left, work.Left + 4, Math.Max(work.Left + 4, work.Right - w - 18));
            Top = Math.Clamp(Top, work.Top + 4, Math.Max(work.Top + 4, work.Bottom - h - 4));
        }

        /// <summary>淡出收起；重复调用安全。（ICardWindow 契约：管理器对信纸/任务卡一视同仁地收。）</summary>
        public void FadeClose()
        {
            if (_closing) return;
            _closing = true;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150));
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
        }

        // 点信纸本体 = 收起（用户约定：卡片不自动关，点了才关）
        private void Letter_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => FadeClose();
    }
}
