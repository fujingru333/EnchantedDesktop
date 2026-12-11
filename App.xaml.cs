using System.Configuration;
using System.Data;
using System.Windows;
using EnchantedDesktop.Owl;

namespace EnchantedDesktop
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // 猫头鹰送信（肖像已按用户要求暂时搁置，代码保留，需要时恢复 new MainWindow().Show()）
            OwlManager.I.LaunchDemoOwl();   // 阶段二：演示猫头鹰（栖息/眨眼/转头/定时起飞兜圈）
        }
    }
}
