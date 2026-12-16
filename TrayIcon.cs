using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EnchantedDesktop.Owl;

namespace EnchantedDesktop
{
    /// <summary>
    /// 托盘图标（Shell_NotifyIcon，无 NuGet 依赖）。程序常驻的可见入口。
    /// 左键单击 = 显示/隐藏猫头鹰；右键 = 原生弹出菜单（☑猫头鹰 / 退出）。
    /// 结构：HWND_MESSAGE 消息专用窗口收回调消息；菜单用 TrackPopupMenu(RETURNCMD)，
    /// 弹出前 SetForegroundWindow，否则点击菜单外区域菜单不会收起。
    /// 图标运行时从 owl_perch.png 资源缩到 32×32，经 CreateIconIndirect 生成，无需 .ico 文件。
    /// 退出链路：菜单"退出" → Dispose（摘图标）→ Application.Shutdown（WPF 收口关全部窗口）；
    /// App.OnExit 再兜底 Dispose 一次（幂等），防止进程已死图标仍挂着的"幽灵图标"。
    /// </summary>
    public sealed class TrayIcon : IDisposable
    {
        // --- Win32 常量 ---
        private const uint WM_APP_CALLBACK = 0x8001;   // WM_APP+1：托盘回调（旧版协议 lParam=鼠标消息）
        private const int NIM_ADD = 0, NIM_DELETE = 2;
        private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4;
        private const uint WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
        private const uint MF_STRING = 0x0, MF_CHECKED = 0x8, MF_SEPARATOR = 0x800;
        private const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2, TPM_NONOTIFY = 0x80;
        private const int IDC_ARROW = 32512;

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private static readonly WndProcDelegate SProc = WndProc;   // 静态引用：防止委托被 GC 后回调跳空
        private static TrayIcon? _active;

        private IntPtr _hwnd, _hicon;
        private bool _added;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public int dwState;
            public int dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public int dwInfoFlags;
            public Guid guidItem;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ICONINFO
        {
            public int fIcon, xHotspot, yHotspot;
            public IntPtr hbmMask, hbmColor;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;   // 注意：WORD(2字节)——声明成 int 会把结构体撑到 44 字节，biSize 非法，GDI 静默拒绝
            public int biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public int bmiColors; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSW
        {
            public uint style;
            [MarshalAs(UnmanagedType.FunctionPtr)] public WndProcDelegate lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszMenuName;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        }

        private struct POINT { public int x, y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassW(ref WNDCLASSW wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProcW(IntPtr h, int msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
        [DllImport("shell32.dll")] private static extern bool Shell_NotifyIconW(uint msg, ref NOTIFYICONDATA data);
        [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref ICONINFO info);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr h, int id);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr hdc);

        // 异常日志：App 全局异常钩子落盘用（桌面宠物无人看守，出错至少留个案底）
        internal static void Log(string line)
        {
            try { File.AppendAllText(@"D:\test\magic\tray_debug.log",
                string.Format("{0:HH:mm:ss.fff} pid={1} {2}\r\n", DateTime.Now, Environment.ProcessId, line)); }
            catch { /* 日志失败不碍事 */ }
        }
        [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int w, int h, int planes, int bits, byte[] data);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);

        public TrayIcon()
        {
            _active = this;
            IntPtr inst = GetModuleHandleW(null);
            var wc = new WNDCLASSW
            {
                lpfnWndProc = SProc,
                hInstance = inst,
                lpszClassName = "EnchantedDesktopTrayWnd",
                hCursor = LoadCursorW(IntPtr.Zero, IDC_ARROW),
            };
            if (RegisterClassW(ref wc) == 0) throw new InvalidOperationException("托盘窗口类注册失败");
            _hwnd = CreateWindowExW(0, "EnchantedDesktopTrayWnd", "EnchantedDesktop", 0,
                                    0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, inst, IntPtr.Zero);   // parent=HWND_MESSAGE
            if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("托盘消息窗口创建失败");

            _hicon = BuildIcon();
            var nid = new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_APP_CALLBACK,
                hIcon = _hicon,
                szTip = "EnchantedDesktop · 猫头鹰送信",
                szInfo = "",
                szInfoTitle = "",
            };
            _added = Shell_NotifyIconW(NIM_ADD, ref nid);
        }

        // owl_perch.png（已编译进 exe 资源）→ 等比缩到 32×32 BGRA → CreateIconIndirect
        private static IntPtr BuildIcon()
        {
            var src = new BitmapImage(new Uri("pack://application:,,,/Assets/Owls/Owl01/owl_perch.png"));
            var scaled = new TransformedBitmap(src, new ScaleTransform(32.0 / src.PixelWidth, 32.0 / src.PixelHeight));

            int stride = 32 * 4;
            var px = new byte[stride * 32];
            scaled.CopyPixels(px, stride, 0);   // BGRA（预乘），实心像素 alpha=255 时与原色一致

            var bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = Marshal.SizeOf<BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = 32;
            bmi.bmiHeader.biHeight = -32;       // 负高 = 自顶向下行序
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0;    // BI_RGB
            IntPtr bits;
            // 注意：hdc 必须给有效 DC——部分显卡驱动下传 NULL 会让 CreateDIBSection 直接失败
            IntPtr hdc = GetDC(IntPtr.Zero);
            IntPtr hbmColor = CreateDIBSection(hdc, ref bmi, 0, out bits, IntPtr.Zero, 0);
            ReleaseDC(IntPtr.Zero, hdc);
            if (hbmColor == IntPtr.Zero || bits == IntPtr.Zero) throw new InvalidOperationException("托盘图标 DIB 创建失败");
            Marshal.Copy(px, 0, bits, px.Length);

            IntPtr hbmMask = CreateBitmap(32, 32, 1, 1, new byte[32 / 8 * 32]);   // 单色全 0 掩码（alpha 位图用不到）
            var info = new ICONINFO { fIcon = 1, xHotspot = 0, yHotspot = 0, hbmMask = hbmMask, hbmColor = hbmColor };
            IntPtr hicon = CreateIconIndirect(ref info);
            DeleteObject(hbmColor);
            DeleteObject(hbmMask);
            if (hicon == IntPtr.Zero) throw new InvalidOperationException("托盘图标生成失败");
            return hicon;
        }

        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp)
        {
            var self = _active;
            if (self != null && msg == WM_APP_CALLBACK)
            {
                uint mouse = (uint)(long)lp;
                if (mouse == WM_LBUTTONUP) OwlManager.I.ToggleOwl();
                else if (mouse == WM_RBUTTONUP) self.OnRightClick();
                return IntPtr.Zero;
            }
            return DefWindowProcW(hwnd, msg, wp, lp);
        }

        // 右键菜单：☑猫头鹰（勾选=在桌面上）/ 退出。设置窗口（第二阶段）在此菜单扩展。
        private void OnRightClick()
        {
            IntPtr menu = CreatePopupMenu();
            AppendMenuW(menu, MF_STRING | (OwlManager.I.OwlRunning ? MF_CHECKED : 0), new UIntPtr(1), "猫头鹰");
            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, "");
            AppendMenuW(menu, MF_STRING, new UIntPtr(2), "退出");
            GetCursorPos(out var p);
            SetForegroundWindow(_hwnd);   // 菜单能感知点击外部并正常收起
            int cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY, p.x, p.y, 0, _hwnd, IntPtr.Zero);
            DestroyMenu(menu);

            if (cmd == 1) OwlManager.I.ToggleOwl();
            else if (cmd == 2) ExitApp();
        }

        private static void ExitApp()
        {
            Log("ExitApp: 托盘菜单退出");
            _active?.Dispose();
            Application.Current.Shutdown();
        }

        public void Dispose()
        {
            if (_active == this) _active = null;
            if (_added)
            {
                var nid = new NOTIFYICONDATA { cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _hwnd, uID = 1 };
                Shell_NotifyIconW(NIM_DELETE, ref nid);
                _added = false;
            }
            if (_hicon != IntPtr.Zero) { DestroyIcon(_hicon); _hicon = IntPtr.Zero; }
            if (_hwnd != IntPtr.Zero) { DestroyWindow(_hwnd); _hwnd = IntPtr.Zero; }
        }
    }
}
