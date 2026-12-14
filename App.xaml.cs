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
            OwlManager.I.LaunchOwl();   // 阶段三：会找真实窗口停留/跟随/避遮挡的猫头鹰
        }
    }
}
