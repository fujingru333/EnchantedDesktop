using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace EnchantedDesktop.Owl.Views
{
    /// <summary>
    /// 设置窗口（最小版）：目前只有信纸卡不透明度一项。
    /// 拖动滑杆即时生效（已打开的信纸实时跟随）并立刻写盘，无需保存按钮。
    /// </summary>
    public partial class SettingsWindow : Window
    {
        public SettingsWindow()
        {
            InitializeComponent();

            // 用户可见中文一律代码赋值（XAML 中文乱码）
            Title = "设置";
            OpacityLabel.Text = "卡片不透明度";
            HintText.Text = "调低后信纸变透明，不挡桌面上的其他窗口；也不容易被人偷看到屏幕上的单词。改动即时生效。";

            OpacitySlider.Value = AppSettings.LetterOpacity;   // 先赋值再挂事件：构造期不触发写盘
            UpdateValueText(OpacitySlider.Value);
            OpacitySlider.ValueChanged += (_, _) =>
            {
                AppSettings.LetterOpacity = OpacitySlider.Value;
                AppSettings.Save();
                UpdateValueText(OpacitySlider.Value);
                foreach (var w in Application.Current.Windows.OfType<LetterWindow>())
                {
                    var fade = new DoubleAnimation(OpacitySlider.Value, TimeSpan.FromMilliseconds(120));
                    w.BeginAnimation(Window.OpacityProperty, fade);
                }
            };
        }

        private void UpdateValueText(double v) => OpacityValue.Text = $"{v * 100:0}%";
    }
}
