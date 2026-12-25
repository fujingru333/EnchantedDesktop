using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace EnchantedDesktop.Owl.Views
{
    /// <summary>
    /// 设置窗口（二期节奏版）：卡片不透明度 / 自动投递（开关+间隔）/ 每日新词目标 / 背单词开关。
    /// 交互=即时生效：每项改动立刻写 settings.json 并影响行为，无需保存按钮。
    /// 数字框容错：非法输入不写盘（保留上次有效值），范围钳制与 AppSettings.Load 一致。
    /// </summary>
    public partial class SettingsWindow : Window
    {
        // 构造期赋值先于事件挂接：初始化 UI 不会触发写盘
        private bool _wired;

        public SettingsWindow()
        {
            InitializeComponent();

            // 用户可见中文一律代码赋值（XAML 中文乱码）
            Title = "设置";
            OpacityLabel.Text = "卡片不透明度";
            HintText.Text = "调低后信纸变透明，不挡桌面上的其他窗口；也不容易被人偷看到屏幕上的单词。改动即时生效。";
            AutoDeliverBox.Content = "自动投递";
            IntervalLabel.Text = "每隔";
            IntervalUnit.Text = "分钟送一张";
            AutoDeliverHint.Text = "只在猫头鹰停稳时主动送卡；飞行中不打扰，到期复习优先于新词。这个间隔也是信使猫头鹰的增援节奏：信封一直没人理会，每隔这么久来抽签决定派不派（桌上已有鸟时鸟越多越不急着补）。间隔可填小数，0.5 = 30 秒（测试期下限 0.5 分钟）。";
            GoalLabel.Text = "每日新词目标";
            GoalUnit.Text = "个";
            GoalHint.Text = "0 = 不限";
            StudyBox.Content = "背单词";
            StudyHint.Text = "取消勾选即休学：信封只送普通问候信，不送单词卡，自动投递一并停用。";
            OwlCountLabel.Text = "桌面猫头鹰";
            OwlCountUnit.Text = "只";
            OwlCountHint.Text = "1 = 只有常驻一只；2~50 时若信封一直没人理会，每隔「自动投递间隔」会有信使猫头鹰从屏幕边缘飞来落脚。补位看抽签：桌上已有鸟时按概率来、鸟越多越不急着补，不再死板凑满这个数。信使背完词（四键之一，跳过也算）才飞走；一个小窗沿最多站 5 只，站不下的落任务栏。改动即时生效。";
            TaskCapLabel.Text = "差事板上限";
            TaskCapUnit.Text = "只";
            TaskCapHint.Text = "差事板（灰毛老信使埃罗尔）：清单里每条待办派一只，桌面同时最多几只；待办再多，超出的排队等前面的鸟办完腾位。1~6，改动即时生效。";
            ForceReminderBox.Content = "强制提醒（待办必有差事鸟）";
            ForceReminderHint.Text = "勾上：每条待办都有一只灰毛差事鸟盯梢——鸟被点飞、收掉都会自动回来（哪怕关掉还是在）；任务办完点掉，对应的差事鸟就告别飞走。托盘勾掉「猫头鹰」只收回白猫头鹰，差事鸟不动。不勾：勾掉「猫头鹰」时白猫头鹰和差事鸟一起收回。改动即时生效。";

            var s = AppSettings.Data;
            OpacitySlider.Value = s.LetterOpacity;
            UpdateValueText(s.LetterOpacity);
            AutoDeliverBox.IsChecked = s.AutoDeliver;
            IntervalBox.Text = s.AutoDeliverIntervalMin.ToString("0.##");
            GoalBox.Text = s.DailyNewGoal.ToString();
            StudyBox.IsChecked = s.StudyEnabled;
            OwlCountBox.Text = s.OwlCount.ToString();
            TaskCapBox.Text = s.TaskOwlCap.ToString();
            ForceReminderBox.IsChecked = s.ForceReminder;
            _wired = true;

            OpacitySlider.ValueChanged += (_, _) =>
            {
                if (!_wired) return;
                AppSettings.Data.LetterOpacity = OpacitySlider.Value;
                AppSettings.Save();
                UpdateValueText(OpacitySlider.Value);
                foreach (var w in Application.Current.Windows.OfType<LetterWindow>())
                {
                    var fade = new DoubleAnimation(OpacitySlider.Value, TimeSpan.FromMilliseconds(120));
                    w.BeginAnimation(Window.OpacityProperty, fade);
                }
            };

            AutoDeliverBox.Checked += (_, _) => WriteBool(v => v.AutoDeliver = true);
            AutoDeliverBox.Unchecked += (_, _) => WriteBool(v => v.AutoDeliver = false);

            IntervalBox.TextChanged += (_, _) =>
            {
                if (!_wired) return;
                if (double.TryParse(IntervalBox.Text.Trim(), out var v) && v >= 0.5 && v <= 720)
                {
                    AppSettings.Data.AutoDeliverIntervalMin = v;
                    AppSettings.Save();
                }
            };

            GoalBox.TextChanged += (_, _) =>
            {
                if (!_wired) return;
                if (int.TryParse(GoalBox.Text.Trim(), out var v) && v >= 0 && v <= 999)
                {
                    AppSettings.Data.DailyNewGoal = v;
                    AppSettings.Save();
                }
            };

            StudyBox.Checked += (_, _) => WriteBool(v => v.StudyEnabled = true);
            StudyBox.Unchecked += (_, _) => WriteBool(v => v.StudyEnabled = false);

            // 猫头鹰数量：1~50，超范围静默钳制（与 AppSettings.Load 口径一致）
            OwlCountBox.TextChanged += (_, _) =>
            {
                if (!_wired) return;
                if (int.TryParse(OwlCountBox.Text.Trim(), out var v))
                {
                    AppSettings.Data.OwlCount = Math.Clamp(v, 1, 50);
                    AppSettings.Save();
                }
            };

            // 差事板上限：1~6，即时生效并立刻对齐桌上的差事鸟
            TaskCapBox.TextChanged += (_, _) =>
            {
                if (!_wired) return;
                if (int.TryParse(TaskCapBox.Text.Trim(), out var v))
                {
                    AppSettings.Data.TaskOwlCap = Math.Clamp(v, 1, 6);
                    AppSettings.Save();
                    OwlManager.I.SyncTaskOwls();
                }
            };

            // 强制提醒：关掉的一刻立刻对齐现状（活不在岗的差事鸟马上走鸟）；开启无即时动作
            ForceReminderBox.Checked += (_, _) => WriteBool(v => v.ForceReminder = true);
            ForceReminderBox.Unchecked += (_, _) =>
            {
                if (!_wired) return;
                AppSettings.Data.ForceReminder = false;
                AppSettings.Save();
                OwlManager.I.SyncTaskOwls();
            };
        }

        // 布尔开关统一走这里：改字段 + 落盘（映射到对应属性由调用方的 lambda 决定）
        private void WriteBool(Action<SettingsData> apply)
        {
            if (!_wired) return;
            apply(AppSettings.Data);
            AppSettings.Save();
        }

        // 连续值显示：带小数才显小数（30%、32.5%），避免显示取整误导
        private void UpdateValueText(double v) => OpacityValue.Text = $"{v * 100:0.#}%";
    }
}
