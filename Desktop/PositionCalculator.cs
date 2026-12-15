using System.Windows;

namespace EnchantedDesktop.Desktop
{
    /// <summary>一次停留点选择的结果。Hwnd == IntPtr.Zero 表示落在任务栏上。</summary>
    public readonly struct PerchSpot
    {
        public readonly IntPtr Hwnd;
        public readonly Point Pos;         // 猫头鹰窗口左上角（DIP）
        public readonly Rect HostBounds;   // 选定时的宿主边界（用于落点复核与跟随基准）

        public PerchSpot(IntPtr hwnd, Point pos, Rect hostBounds)
        {
            Hwnd = hwnd;
            Pos = pos;
            HostBounds = hostBounds;
        }
    }

    /// <summary>
    /// 停留点优选（阶段三）。优先级（设计基线）：前台窗口 → 其他可见普通窗口（Z 序）→ 任务栏 → 无（等待）。
    /// 硬规则：顶边左右留边距；右侧避开标题栏按钮区（约 130 DIP）；宿主顶边上方要有容纳猫头鹰的空间。
    /// </summary>
    public sealed class PositionCalculator
    {
        public const double LeftMarginDip = 20;
        public const double ButtonZoneDip = 130;   // 最小化/最大化/关闭按钮 + 余量
        public const double EdgeOverlapDip = 1.5;  // 爪子稍微搭在窗沿上

        /// <summary>宿主顶边允许猫头鹰左上角 x 的区间；放不下返回 null。</summary>
        public (double min, double max)? XRange(Rect host, double owlWidth)
        {
            double min = host.Left + LeftMarginDip;
            double max = host.Right - ButtonZoneDip - owlWidth;
            return max >= min ? (min, max) : null;
        }

        /// <summary>按优先级找一个停留点；avoid 用于刚起飞后避开原宿主（防止遮挡振荡）。
        /// 选点时就查遮挡（WINTER_IS_COMING 同款）：落在被前排盖住的窗口上会立刻触发起飞，白闪。</summary>
        public bool TryFindPerch(DesktopSnapshot snap, double owlW, double owlH, IntPtr? avoid, out PerchSpot spot)
        {
            if (TryFindWindowPerch(snap, owlW, owlH, avoid, out spot)) return true;

            // 3) 任务栏（贴底顶边，水平取工作区中间）
            if (snap.TaskbarTopDip is double tb)
            {
                var wa = SystemParameters.WorkArea;
                double x = wa.Left + (wa.Width - owlW) / 2;
                spot = new PerchSpot(IntPtr.Zero,
                                     new Point(x, tb - owlH + EdgeOverlapDip),
                                     new Rect(wa.Left, tb, wa.Width, 2));
                return true;
            }

            spot = default;
            return false;
        }

        /// <summary>只找窗口落点（前台 → Z 序），不含任务栏兜底。任务栏栖息升级检查用。</summary>
        public bool TryFindWindowPerch(DesktopSnapshot snap, double owlW, double owlH, IntPtr? avoid, out PerchSpot spot)
        {
            // 1) 前台窗口优先
            var fg = snap.ByHwnd(snap.Foreground);
            if (fg != null && TryWindowPerch(fg, snap, owlW, owlH, avoid, out spot)) return true;

            // 2) 其他可见普通窗口（Z 序靠前的优先）
            foreach (var w in snap.Windows)
                if (TryWindowPerch(w, snap, owlW, owlH, avoid, out spot)) return true;

            spot = default;
            return false;
        }

        private bool TryWindowPerch(PerchWindow w, DesktopSnapshot snap, double owlW, double owlH, IntPtr? avoid, out PerchSpot spot)
        {
            spot = default;
            if (w.Hwnd == avoid || !Fits(w.Bounds, owlW, owlH)) return false;
            var candidate = OnWindow(w, owlW, owlH);
            if (snap.IsOccludedAt(w.Hwnd, candidate.Pos.X + owlW / 2, w.Bounds.Top - 1)) return false;
            spot = candidate;
            return true;
        }

        private bool Fits(Rect host, double owlW, double owlH)
            => XRange(host, owlW) != null && host.Top >= owlH + 4;   // 顶边上方要有空间站下整只猫头鹰

        private PerchSpot OnWindow(PerchWindow w, double owlW, double owlH)
        {
            var (min, max) = XRange(w.Bounds, owlW)!.Value;
            double x = (min + max) / 2;   // 可用区间正中，离按钮区和左右边缘都远
            return new PerchSpot(w.Hwnd,
                                 new Point(x, w.Bounds.Top - owlH + EdgeOverlapDip),
                                 w.Bounds);
        }
    }
}
