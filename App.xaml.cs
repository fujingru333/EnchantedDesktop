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
        private TrayIcon? _tray;
        private Mutex? _singleInstance;   // 程序生命周期持有、不显式释放（进程退出由 OS 回收；提前 Dispose 会让锁失效）

        public App()
        {
            // 未处理异常落盘到 D:\test\magic\tray_debug.log（桌面宠物无人看守，出错至少留个案底）
            DispatcherUnhandledException += (_, e) =>
                TrayIcon.Log(string.Format("UI 异常: {0}", e.Exception));
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                TrayIcon.Log(string.Format("非UI异常: {0}", e.ExceptionObject));
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // 单实例保险：重复启动静默退出（桌面宠物惯例——第二次双击不该弹出第二只猫头鹰）
            _singleInstance = new Mutex(true, "Local\\EnchantedDesktop.SingleInstance", out bool createdNew);
            if (!createdNew)
            {
                Shutdown();
                return;
            }

            // 猫头鹰送信（肖像已按用户要求暂时搁置，代码保留，需要时恢复 new MainWindow().Show()）
            OwlManager.I.LaunchOwl();       // 阶段三：会找真实窗口停留/跟随/避遮挡的猫头鹰
            OwlManager.I.SyncTaskOwls();   // 差事板：按待办清单补齐埃罗尔（每条待办一只，受上限约束）
            _tray = new TrayIcon();         // 托盘常驻：左键开关猫头鹰，右键菜单收回/退出
        }

        protected override void OnExit(ExitEventArgs e)
        {
            TrayIcon.Log(string.Format("OnExit code={0}", e.ApplicationExitCode));
            _tray?.Dispose();   // 摘托盘图标（兜底，防进程已死图标仍挂的"幽灵图标"）
            base.OnExit(e);
        }
    }
}
