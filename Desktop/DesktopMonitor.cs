using System.Diagnostics;
using System.Text;
using System.Windows;
using EnchantedDesktop.Windows;

namespace EnchantedDesktop.Desktop
{
    /// <summary>一个可停留的普通应用窗口（DIP 坐标；Windows 列表按 Z 序前→后排列）。</summary>
    public sealed record PerchWindow(IntPtr Hwnd, string Title, Rect Bounds, int Z);

    /// <summary>桌面瞬时快照：候选窗口（前→后）+ 任务栏顶边 + 前台窗口。</summary>
    public sealed class DesktopSnapshot
    {
        public List<PerchWindow> Windows = new();
        public double? TaskbarTopDip;
        public IntPtr Foreground;

        public PerchWindow? ByHwnd(IntPtr hwnd)
        {
            foreach (var w in Windows)
                if (w.Hwnd == hwnd) return w;
            return null;
        }

        /// <summary>
        /// 头顶检测点 (x, y) 是否被比 hostHwnd 更靠前的窗口盖住（遮挡 → 猫头鹰必须起飞，
        /// 否则会"浮"在盖住它的窗口上）。宿主不在列表里视为已消失（同样算遮挡）。
        /// 与 WINTER_IS_COMING 的 ComputeOcclusion 同思路：Z 序在前 + 矩形包含检测点。
        /// </summary>
        public bool IsOccludedAt(IntPtr hostHwnd, double x, double y)
        {
            if (hostHwnd == IntPtr.Zero) return false;   // 任务栏不在窗口列表里，遮挡检测不适用（否则永远"被遮挡"、落点弹跳）
            int i = Windows.FindIndex(w => w.Hwnd == hostHwnd);
            if (i < 0) return true;
            for (int j = 0; j < i; j++)
                if (Windows[j].Bounds.Contains(x, y)) return true;
            return false;
        }
    }

    /// <summary>
    /// 桌面环境感知（阶段三）：每次心跳轮询一次——WINTER_IS_COMING 同款思路，轮询而非 WinEvent 钩子。
    /// EnumWindows 天然前→后返回，顺序即 Z 序。
    /// 过滤规则移植自其 EnumProc；物理像素坐标按猫头鹰所在显示器 DPI 缩放换算成 DIP。
    /// </summary>
    public sealed class DesktopMonitor
    {
        private readonly uint _ownPid;
        private readonly StringBuilder _cls = new(256);
        private readonly StringBuilder _title = new(256);
        private List<PerchWindow> _found = new();
        private double _sx = 1, _sy = 1;

        public DesktopMonitor()
        {
            using var p = Process.GetCurrentProcess();
            _ownPid = (uint)p.Id;
        }

        public DesktopSnapshot Capture(double dpiScaleX, double dpiScaleY)
        {
            var snap = new DesktopSnapshot();
            _found = snap.Windows;
            _sx = dpiScaleX;
            _sy = dpiScaleY;
            Win32Api.EnumWindows(EnumProc, IntPtr.Zero);
            snap.TaskbarTopDip = ReadTaskbarTop();
            snap.Foreground = Win32Api.GetForegroundWindow();
            return snap;
        }

        private bool EnumProc(IntPtr h, IntPtr _)
        {
            // 自己进程的窗口（肖像/猫头鹰）永远不是候选，也不会挡别人
            if (Win32Api.GetWindowThreadProcessId(h, out uint pid) == 0 || pid == _ownPid) return true;
            if (!Win32Api.IsWindowVisible(h) || Win32Api.IsIconic(h)) return true;
            // 多显示器修复：猫头鹰只在主屏活动（跨屏窗口的 DPI 换算和 WPF 坐标映射都不可靠）
            if (Win32Api.MonitorFromWindow(h, Win32Api.MONITOR_DEFAULTTONEAREST) != Win32Api.PrimaryMonitor) return true;

            long ex = Win32Api.GetWindowLongPtr(h, Win32Api.GWL_EXSTYLE).ToInt64();
            if ((ex & Win32Api.WS_EX_TOOLWINDOW) != 0) return true;                              // 工具窗、气泡
            if ((ex & Win32Api.WS_EX_TRANSPARENT) != 0 && (ex & Win32Api.WS_EX_LAYERED) != 0) return true;   // 别的覆盖层

            // 菜单、右键菜单等弹窗：无标题栏，且被应用窗口拥有 / 常驻顶层 / 从不激活
            long style = Win32Api.GetWindowLongPtr(h, Win32Api.GWL_STYLE).ToInt64();
            bool hasCaption = (style & Win32Api.WS_CAPTION) == Win32Api.WS_CAPTION;
            bool owned = Win32Api.GetWindow(h, Win32Api.GW_OWNER) != IntPtr.Zero;
            if (!hasCaption && (owned || (ex & Win32Api.WS_EX_TOPMOST) != 0 || (ex & Win32Api.WS_EX_NOACTIVATE) != 0)) return true;

            if (Win32Api.DwmGetWindowAttribute(h, Win32Api.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
            if (Win32Api.GetWindowTextLengthW(h) == 0) return true;

            _cls.Clear();
            Win32Api.GetClassNameW(h, _cls, _cls.Capacity);
            switch (_cls.ToString())
            {
                case "Progman": case "WorkerW":                    // 桌面
                case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd": // 任务栏（单独处理）
                    return true;
            }

            if (!Win32Api.TryBounds(h, out var rc)) return true;
            double l = rc.Left / _sx, t = rc.Top / _sy, r = rc.Right / _sx, b = rc.Bottom / _sy;
            if (r - l < 80 || b - t < 40) return true;   // 物理像素太小的不算（提示条之类）

            _title.Clear();
            Win32Api.GetWindowTextW(h, _title, 256);
            _found.Add(new PerchWindow(h, _title.ToString(), new Rect(l, t, r - l, b - t), _found.Count));
            return true;
        }

        /// <summary>任务栏贴底可见时的顶边（DIP）；竖放或自动隐藏返回 null。移植自 ReadTaskbarTop。</summary>
        private double? ReadTaskbarTop()
        {
            var tb = Win32Api.FindWindowW("Shell_TrayWnd", null);
            if (tb == IntPtr.Zero || !Win32Api.IsWindowVisible(tb) || !Win32Api.GetWindowRect(tb, out var rc)) return null;
            int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
            double screenH = SystemParameters.PrimaryScreenHeight * _sy;   // 物理像素
            if (w <= h || rc.Top < screenH / 2 || rc.Top >= screenH - 4) return null;
            return rc.Top / _sy;
        }
    }
}
