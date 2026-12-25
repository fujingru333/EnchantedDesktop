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
    /// 左键单击 = 显示/隐藏猫头鹰；右键 = 原生弹出菜单（☑猫头鹰 / 背单词▸选择词书▸词书+导入 / 退出，三级折叠）。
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
        private const uint MF_STRING = 0x0, MF_CHECKED = 0x8, MF_POPUP = 0x10, MF_GRAYED = 0x2, MF_SEPARATOR = 0x800;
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

        // 异常日志：App 全局异常钩子落盘用（桌面宠物无人看守，出错至少留个案底）。
        // 2026-12-25 加封顶：曾经无截断涨到 5.3GB 把探针/磁盘都拖垮；超 20MB 只留最后 1MB
        internal static void Log(string line)
        {
            try
            {
                var path = @"D:\test\magic\tray_debug.log";
                var f = new FileInfo(path);
                if (f.Exists && f.Length > 20 * 1024 * 1024)
                {
                    byte[] keep;
                    using (var src = f.OpenRead())   // 先读完关流，再写同一路径（写时流还开着会被 FileShare.Read 拒绝）
                    {
                        src.Seek(-1024 * 1024, SeekOrigin.End);
                        keep = new byte[1024 * 1024];
                        int n = src.Read(keep, 0, keep.Length);
                    }
                    File.WriteAllBytes(path, keep);
                }
                File.AppendAllText(path,
                    string.Format("{0:HH:mm:ss.fff} pid={1} {2}\r\n", DateTime.Now, Environment.ProcessId, line));
            }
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
                // 左键单击=弹菜单（2026-12-25 用户定：单击托盘图标是下意识动作，绑"收回/放出"
                // 总开关等于埋雷——一点图标鸟全没了）；收/放只走右键菜单里带勾的「猫头鹰」项
                if (mouse == WM_LBUTTONUP || mouse == WM_RBUTTONUP) self.OnRightClick();
                return IntPtr.Zero;
            }
            return DefWindowProcW(hwnd, msg, wp, lp);
        }

        // 菜单项 ID：1=猫头鹰 2=退出 10+=词书（按 Books() 顺序）30=导入词库 31=打开词库文件夹 40=单文件词库
        //            50+=删除词书（自导入书，按过滤后顺序）60=任务清单 61=暂停差事 62=清掉已办
        private const int CmdToggleOwl = 1, CmdExit = 2, CmdImport = 30, CmdBooksFolder = 31, CmdStandalone = 40, CmdDeleteBase = 50, CmdSettings = 32;
        private const int CmdTaskList = 60, CmdTaskPause = 61, CmdTaskClear = 62;
        private const int CmdBookBase = 10;

        // 词书切换/导入共用的导入窗口（单例：重复点菜单只激活已有窗口）
        private static Owl.Views.ImportWindow? _importWin;

        // 右键菜单（2026-12-21 用户拍板的三级折叠）：
        //   ☑猫头鹰 / 背单词 ▸ 选择词书 ▸ {词书列表（勾选当前，带进度统计） | 导入词库… | 删除词书▸(自导入书) | 打开词库文件夹} / 退出。
        // 「背单词」以后在「选择词书」下方继续挂学习统计、每日目标、暂停投递等子功能。
        // 每次右键现枚举词书（解析四本 ~2MB 词表约百来毫秒，可接受）；设置窗口（第三阶段）加在退出上方。
        private void OnRightClick()
        {
            var deck = WordDeck.Shared;
            string active = "";
            List<BookInfo> books = new();
            try { active = deck.ActiveBook; books = deck.Books(); }
            catch (Exception ex) { Log("托盘菜单枚举词书失败 " + ex.Message); }
            List<BookInfo> delBooks = books.FindAll(b => !WordDeck.IsBuiltInBook(b.Name));   // 只有自导入书可删

            IntPtr menu = CreatePopupMenu();
            AppendMenuW(menu, MF_STRING | (OwlManager.I.MasterOn ? MF_CHECKED : 0), new UIntPtr(CmdToggleOwl), "猫头鹰");
            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, "");

            // 第三层：词书列表 + 词库管理
            IntPtr bookMenu = CreatePopupMenu();
            for (int i = 0; i < books.Count; i++)
            {
                var b = books[i];
                string item = $"{b.Name}　{b.Total} 词 · 已学 {b.Touched} · 已会 {b.Known} · 待复习 {b.Due}";
                AppendMenuW(bookMenu, MF_STRING | (active == b.Name ? MF_CHECKED : 0),
                    new UIntPtr((uint)(CmdBookBase + i)), item);
            }
            if (deck.HasStandaloneFiles)   // 老用户的单文件词库（words.txt/csv）也保留为可选源
                AppendMenuW(bookMenu, MF_STRING | (active.Length == 0 ? MF_CHECKED : 0),
                    new UIntPtr(CmdStandalone), "自带词库（words.txt / words.csv）");
            AppendMenuW(bookMenu, MF_SEPARATOR, UIntPtr.Zero, "");
            AppendMenuW(bookMenu, MF_STRING, new UIntPtr(CmdImport), "导入词库…");
            if (delBooks.Count > 0)
            {
                IntPtr delMenu = CreatePopupMenu();
                for (int i = 0; i < delBooks.Count; i++)
                    AppendMenuW(delMenu, MF_STRING, new UIntPtr((uint)(CmdDeleteBase + i)),
                        $"{delBooks[i].Name}　{delBooks[i].Total} 词");
                AppendMenuW(bookMenu, MF_POPUP, new UIntPtr((ulong)delMenu.ToInt64()), "删除词书");
            }
            AppendMenuW(bookMenu, MF_STRING, new UIntPtr(CmdBooksFolder), "打开词库文件夹");

            // 第二层：背单词（目前只有词书选择，功能到位后在此续挂统计/目标/暂停）
            IntPtr studyMenu = CreatePopupMenu();
            AppendMenuW(studyMenu, MF_POPUP, new UIntPtr((ulong)bookMenu.ToInt64()), "选择词书");

            AppendMenuW(menu, MF_POPUP, new UIntPtr((ulong)studyMenu.ToInt64()), "背单词");
            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, "");

            // 差事板（任务清单模式）：统计灰行 + 编辑/暂停/清已办
            IntPtr taskMenu = CreatePopupMenu();
            var ts = TaskStore.Shared;
            AppendMenuW(taskMenu, MF_STRING | MF_GRAYED, UIntPtr.Zero,
                $"待办 {ts.Pending().Count} · 已结 {ts.FinishedCount}");
            AppendMenuW(taskMenu, MF_SEPARATOR, UIntPtr.Zero, "");
            AppendMenuW(taskMenu, MF_STRING, new UIntPtr(CmdTaskList), "任务清单…");
            AppendMenuW(taskMenu, MF_STRING | (OwlManager.I.TaskPaused ? MF_CHECKED : 0),
                new UIntPtr(CmdTaskPause), "暂停差事");
            AppendMenuW(taskMenu, MF_STRING | (ts.FinishedCount > 0 ? MF_STRING : MF_GRAYED),
                new UIntPtr(CmdTaskClear), "清掉已办");
            AppendMenuW(menu, MF_POPUP, new UIntPtr((ulong)taskMenu.ToInt64()), "差事板");
            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, "");
            AppendMenuW(menu, MF_STRING, new UIntPtr(CmdSettings), "设置");
            AppendMenuW(menu, MF_STRING, new UIntPtr(CmdExit), "退出");
            GetCursorPos(out var p);
            SetForegroundWindow(_hwnd);   // 菜单能感知点击外部并正常收起
            int cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY, p.x, p.y, 0, _hwnd, IntPtr.Zero);
            DestroyMenu(menu);

            if (cmd == CmdToggleOwl) OwlManager.I.ToggleOwl();
            else if (cmd == CmdExit) ExitApp();
            else if (cmd == CmdImport) OpenImport();
            else if (cmd == CmdSettings) OpenSettings();
            else if (cmd == CmdBooksFolder) OpenBooksFolder(deck);
            else if (cmd == CmdStandalone) deck.SetActiveBook("");
            else if (cmd == CmdTaskList) OpenTaskList();
            else if (cmd == CmdTaskPause)
            {
                OwlManager.I.TaskPaused = !OwlManager.I.TaskPaused;
                OwlManager.I.SyncTaskOwls();   // 暂停=全员卸差；恢复=按待办重新派
            }
            else if (cmd == CmdTaskClear) TaskStore.Shared.ClearFinished();
            else if (cmd >= CmdDeleteBase && cmd < CmdDeleteBase + delBooks.Count)
                ConfirmDeleteBook(deck, delBooks[cmd - CmdDeleteBase]);
            else if (cmd >= CmdBookBase && cmd < CmdBookBase + books.Count)
                deck.SetActiveBook(books[cmd - CmdBookBase].Name);
        }

        // 删除自导入词书：确认框兜底防手滑（默认按钮=否）；进度按词存全局库，删书不删进度
        private static void ConfirmDeleteBook(WordDeck deck, BookInfo b)
        {
            string activeNote = deck.ActiveBook == b.Name ? "\r\n\r\n这本书正在使用中，删除后会自动切换到其他词书。" : "";
            var res = System.Windows.MessageBox.Show(
                $"确定删除词书「{b.Name}」吗？（共 {b.Total} 词）\r\n\r\n" +
                $"书里的单词文件会被删除；你背过哪些词的进度仍保留，重新导入可继续。{activeNote}",
                "删除词书", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (res != MessageBoxResult.Yes) return;
            if (!deck.DeleteBook(b.Name))
                MessageBox.Show($"词书「{b.Name}」删除失败，详见 D:\\test\\magic\\tray_debug.log", "删除词书",
                    MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private static void OpenImport()        {
            if (_importWin != null) { _importWin.Activate(); return; }
            _importWin = new Owl.Views.ImportWindow();
            _importWin.Closed += (_, _) => _importWin = null;
            _importWin.Show();
        }

        private static Owl.Views.SettingsWindow? _settingsWin;

        // 设置窗口（最小版：信纸透明度）。单例：已开就激活
        private static void OpenSettings()
        {
            if (_settingsWin != null) { _settingsWin.Activate(); return; }
            _settingsWin = new Owl.Views.SettingsWindow();
            _settingsWin.Closed += (_, _) => _settingsWin = null;
            _settingsWin.Show();
        }

        // 差事板清单窗（编辑待办/办结/清已办）。单例：已开就激活
        private static Owl.Views.TaskListWindow? _taskListWin;

        private static void OpenTaskList()
        {
            if (_taskListWin != null) { _taskListWin.Activate(); return; }
            _taskListWin = new Owl.Views.TaskListWindow();
            _taskListWin.Closed += (_, _) => _taskListWin = null;
            _taskListWin.Show();
        }

        private static void OpenBooksFolder(WordDeck deck)
        {
            try
            {
                Directory.CreateDirectory(deck.BooksDirPath);
                System.Diagnostics.Process.Start("explorer.exe", deck.BooksDirPath);
            }
            catch (Exception ex) { Log("打开词库文件夹失败 " + ex.Message); }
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
