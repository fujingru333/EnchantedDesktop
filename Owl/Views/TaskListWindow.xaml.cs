using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace EnchantedDesktop.Owl.Views
{
    /// <summary>
    /// 差事板清单窗：一行一事的待办编辑器。每条待办行带「办完」「不办」两键（即用户需求的
    /// 勾选完成/打叉放弃）；底部输入框 + 「记上」添加新差事；已结区（办完/不办）灰色划线展示，
    /// 可单条「重开」后悔，也可整区「清掉已办」。所有行代码动态构建（TextBlock/Button），
    /// 中文一律 .cs 赋值（XAML 中文乱码铁律）。清单变更实时重建（TaskStore.Changed）。
    /// </summary>
    public partial class TaskListWindow : Window
    {
        private bool _rebuilding;   // Reopen 等操作会触发 Changed → Rebuild 重入保护

        public TaskListWindow()
        {
            InitializeComponent();
            // 用户可见中文全部代码赋值：本机 XAML 编译管线把含中文的字符串编成乱码
            Title = "差事板";
            HintText.Text = "一行写一件事，点「记上」交差。每条待办都会派一只叼便签的灰毛老信使（埃罗尔）站到桌面上；" +
                            "差事办完了它才飞走。待办比桌上上限多时，剩下的排队等前面的鸟腾位。";
            AddBtn.Content = "记上";
            ClearBtn.Content = "清掉已办";
            TaskStore.Shared.Changed += OnStoreChanged;
            Closed += (_, _) => TaskStore.Shared.Changed -= OnStoreChanged;   // 防泄漏：窗关了就退订
            Rebuild();
        }

        private void OnStoreChanged() { if (!_rebuilding) Rebuild(); }

        // 新输入框回车 = 记上（免手离键盘）
        private void NewTaskBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) AddFromBox();
        }

        private void AddBtn_Click(object sender, RoutedEventArgs e) => AddFromBox();

        private void AddFromBox()
        {
            var added = TaskStore.Shared.Add(NewTaskBox.Text);
            if (added != null) NewTaskBox.Text = "";
            NewTaskBox.Focus();
        }

        private void ClearBtn_Click(object sender, RoutedEventArgs e) => TaskStore.Shared.ClearFinished();

        // 整表重建：待办区（编号+两键）→ 已结区（划线+重开）。行数一般个位数~几十，全量重建足够快
        private void Rebuild()
        {
            _rebuilding = true;
            try
            {
                TaskListHost.Children.Clear();
                var store = TaskStore.Shared;
                var pend = store.Pending();

                if (pend.Count == 0)
                {
                    TaskListHost.Children.Add(new TextBlock
                    {
                        Text = "（还没有差事）",
                        FontSize = 12,
                        Foreground = new SolidColorBrush(Color.FromRgb(0xA0, 0x84, 0x54)),
                        Margin = new Thickness(2, 4, 0, 4),
                    });
                }
                int n = 1;
                foreach (var t in pend)
                    TaskListHost.Children.Add(MakePendingRow(t, $"{n++}. {t.Text}"));

                var fin = new System.Collections.Generic.List<TaskItem>();
                foreach (var t in store.Items) if (t.State != 0) fin.Add(t);
                if (fin.Count > 0)
                {
                    TaskListHost.Children.Add(new TextBlock
                    {
                        Text = "—— 已结的差事 ——",
                        FontSize = 11,
                        Foreground = new SolidColorBrush(Color.FromRgb(0xB0, 0x8D, 0x57)),
                        Margin = new Thickness(2, 12, 0, 4),
                    });
                    foreach (var t in fin)
                        TaskListHost.Children.Add(MakeFinishedRow(t, t.Text, t.State == 1 ? "已办" : "不办"));
                }

                FootText.Text = $"待办 {pend.Count} · 已结 {fin.Count} · 桌上上限 {AppSettings.Data.TaskOwlCap} 只";
                ClearBtn.IsEnabled = fin.Count > 0;
            }
            finally { _rebuilding = false; }
        }

        // 待办行：羊皮纸底条 + 文本 + 「办完」「不办」
        private Border MakePendingRow(TaskItem t, string label)
        {
            var text = new TextBlock
            {
                Text = label,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0x36, 0x20)),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var done = MiniBtn("办完", (_, _) => TaskStore.Shared.Complete(t.Id));
            var drop = MiniBtn("不办", (_, _) => TaskStore.Shared.Abandon(t.Id));
            var grid = new Grid { Margin = new Thickness(8, 3, 4, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(text, 0);
            Grid.SetColumn(done, 1);
            Grid.SetColumn(drop, 2);
            grid.Children.Add(text);
            grid.Children.Add(done);
            grid.Children.Add(drop);
            return PaperRow(grid);
        }

        // 已结行：划线灰字 + 状态标签 + 「重开」后悔键
        private Border MakeFinishedRow(TaskItem t, string label, string tag)
        {
            var text = new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA0, 0x84, 0x54)),
                TextWrapping = TextWrapping.Wrap,
                TextDecorations = TextDecorations.Strikethrough,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var state = new TextBlock
            {
                Text = tag,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0xB0, 0x8D, 0x57)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            var reopen = MiniBtn("重开", (_, _) => TaskStore.Shared.Reopen(t.Id));
            var grid = new Grid { Margin = new Thickness(8, 3, 4, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(text, 0);
            Grid.SetColumn(state, 1);
            Grid.SetColumn(reopen, 2);
            grid.Children.Add(text);
            grid.Children.Add(state);
            grid.Children.Add(reopen);
            return PaperRow(grid);
        }

        private Button MiniBtn(string label, RoutedEventHandler onClick)
        {
            var b = new Button { Content = label, Margin = new Thickness(8, 0, 0, 0) };
            if (Resources["SealBtn"] is Style s) b.Style = s;
            b.Click += onClick;
            return b;
        }

        private static Border PaperRow(UIElement child) => new()
        {
            Child = child,
            CornerRadius = new CornerRadius(6),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xE7, 0xD2, 0xA6)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF6, 0xE4)),
            Margin = new Thickness(0, 0, 0, 4),
        };
    }
}
