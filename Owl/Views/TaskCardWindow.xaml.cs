using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace EnchantedDesktop.Owl.Views
{
    /// <summary>差事卡上的两个了结动作（先放着不在此列：那只收卡不打标记）。</summary>
    internal enum TaskCardAction { Done, Drop }

    /// <summary>
    /// 任务便签卡：点埃罗尔（整只=叼着的便签）弹出。版式与信纸卡同族（羊皮纸+双线框+邮票），
    /// 内容换成一条差事 + 三键：办完了 / 不办了 / 先放着。
    /// 办完了/不办了 → Finished 事件回行为层（写 TaskStore + 播 proud/shrug + 错峰离场）；
    /// 先放着与点卡本体一样只收起。同款无干扰三件套（NOACTIVATE/TOOLWINDOW/Topmost）。
    /// </summary>
    public partial class TaskCardWindow : Window, ICardWindow
    {
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_NOACTIVATE = 0x08000000;
        private const long WS_EX_TOOLWINDOW = 0x00000080;
        private const uint WM_MOUSEACTIVATE = 0x0021;
        private static readonly IntPtr MA_NOACTIVATE = new(3);

        private bool _closing;

        /// <summary>本卡对应的待办。</summary>
        internal TaskItem Task { get; }
        /// <summary>最近按下的了结动作（Finished 事件携带）。</summary>
        internal TaskCardAction LastAction { get; private set; }
        internal event Action<TaskCardWindow>? Finished;

        public TaskCardWindow(TaskItem task)
        {
            Task = task;
            InitializeComponent();
            // 用户可见中文全部代码赋值：本机 XAML 编译管线把含中文的字符串编成乱码
            Title = "差事";
            CaptionText.Text = "✉ 差事便签";
            TaskText.Text = task.Text;
            MetaText.Text = $"第 {task.Id} 件差事 · 办完了或不办了，这只老信使就飞走";
            DoneBtn.Content = "办完了";
            DropBtn.Content = "不办了";
            KeepBtn.Content = "先放着";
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

        // 办完了/不办了：只上报给行为层（写 TaskStore + 播姿势 + 排离场）；ButtonBase 吃掉 MouseDown，不会走到收卡
        private void DoneBtn_Click(object sender, RoutedEventArgs e) => Press(TaskCardAction.Done);
        private void DropBtn_Click(object sender, RoutedEventArgs e) => Press(TaskCardAction.Drop);

        private void Press(TaskCardAction action)
        {
            LastAction = action;
            Finished?.Invoke(this);
        }

        // 先放着：只收卡不打标记，鸟原地继续等差事
        private void KeepBtn_Click(object sender, RoutedEventArgs e) => FadeClose();

        /// <summary>填内容 → 定位 → 淡入升起。anchor 是卡片左上角的期望位置（屏幕 DIP），
        /// 这里按实际量出的尺寸夹回工作区。</summary>
        internal void ShowCard(Point anchor)
        {
            Left = anchor.X;
            Top = anchor.Y;
            Show();
            UpdateLayout();   // SizeToContent=Height：显示后才量得到实际高度
            ClampToWork();

            // 淡入目标 = 用户设置的信纸不透明度（与单词卡同一口味）
            var fade = new DoubleAnimation(AppSettings.Data.LetterOpacity, TimeSpan.FromMilliseconds(180));
            var rise = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fade);
            Rise.BeginAnimation(TranslateTransform.YProperty, rise);
        }

        // 按当前实际尺寸夹回工作区
        private void ClampToWork()
        {
            var work = SystemParameters.WorkArea;
            double w = ActualWidth, h = ActualHeight;
            Left = Math.Clamp(Left, work.Left + 4, Math.Max(work.Left + 4, work.Right - w - 18));
            Top = Math.Clamp(Top, work.Top + 4, Math.Max(work.Top + 4, work.Bottom - h - 4));
        }

        /// <summary>淡出收起；重复调用安全。</summary>
        public void FadeClose()
        {
            if (_closing) return;
            _closing = true;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150));
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
        }

        // 点便签本体 = 收起（与信纸卡同一约定：卡不自动关，点了才关）
        private void Card_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => FadeClose();
    }
}
