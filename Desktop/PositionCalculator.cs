using System;
using System.Collections.Generic;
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
    /// 落点随意性：选中的停留面上，水平位置在可用区间内均匀随机（同一次飞行定死，不同次各不相同）。
    /// 多只调度（容量制，2026-12-23 用户规则）：一个窗口沿口最多 MaxPerWindow 只（现在是 5），
    /// 选点先找不重叠的位子、站不下才容忍最多 1/3 身位重叠，仍放不下 = 该宿主满员，换下一个宿主/任务栏。
    /// </summary>
    public sealed class PositionCalculator
    {
        private readonly Random _rnd = new();

        public const double LeftMarginDip = 20;
        public const double ButtonZoneDip = 130;   // 最小化/最大化/关闭按钮 + 余量
        public const double EdgeOverlapDip = 1.5;  // 爪子稍微搭在窗沿上
        public const int MaxPerWindow = 5;         // 一个窗口沿口的猫头鹰容量；超编去任务栏

        /// <summary>宿主顶边允许猫头鹰左上角 x 的区间；放不下返回 null。
        /// 窗口宿主：左右边距 + 右侧避开标题栏按钮区；任务栏宿主（无标题栏按钮）：只留 8 DIP 屏边距。
        /// 选点（TryFindPerch）与落点吸附/跟随（OwlBehavior）都用它，保证两侧口径一致。</summary>
        public (double min, double max)? XRange(Rect host, double owlW, bool isTaskbar = false)
        {
            if (isTaskbar)
            {
                double lo = host.Left + 8, hi = host.Right - owlW - 8;
                return hi >= lo ? (lo, hi) : null;
            }
            double min = host.Left + LeftMarginDip;
            double max = host.Right - ButtonZoneDip - owlW;
            return max >= min ? (min, max) : null;
        }

        /// <summary>按优先级找一个停留点；avoid 用于刚起飞后避开原宿主（防止遮挡振荡）；
        /// taken 用于多只时避开同伴已占的站位。选点时就查遮挡（WINTER_IS_COMING 同款）：
        /// 落在被前排盖住的窗口上会立刻触发起飞，白闪。</summary>
        public bool TryFindPerch(DesktopSnapshot snap, double owlW, double owlH, IntPtr? avoid,
                                 IReadOnlyList<(IntPtr hwnd, double x)>? taken,
                                 out PerchSpot spot)
        {
            if (TryFindWindowPerch(snap, owlW, owlH, avoid, taken, out spot)) return true;
            return TryFindTaskbarPerch(snap, owlW, owlH, taken, out spot);
        }

        /// <summary>只找任务栏落点（TryFindPerch 的兜底段；点惊/宿主被关后"强制落任务栏"也用它）。</summary>
        public bool TryFindTaskbarPerch(DesktopSnapshot snap, double owlW, double owlH,
                                        IReadOnlyList<(IntPtr hwnd, double x)>? taken, out PerchSpot spot)
        {
            // 任务栏（贴底顶边，水平在工作区内随机——落点随意性；同样避开同伴站位）
            if (snap.TaskbarTopDip is double tb)
            {
                var wa = SystemParameters.WorkArea;
                var range = XRange(new Rect(wa.Left, tb, wa.Width, 2), owlW, isTaskbar: true)!.Value;
                double? x = PickX(range, owlW, TakenOn(IntPtr.Zero, taken));
                if (x != null)
                {
                    spot = new PerchSpot(IntPtr.Zero,
                                         new Point(x.Value, tb - owlH + EdgeOverlapDip),
                                         new Rect(wa.Left, tb, wa.Width, 2));
                    return true;
                }
            }
            spot = default;
            return false;
        }

        /// <summary>只找窗口落点（前台 → Z 序），不含任务栏兜底。任务栏栖息升级检查用。</summary>
        public bool TryFindWindowPerch(DesktopSnapshot snap, double owlW, double owlH, IntPtr? avoid,
                                       IReadOnlyList<(IntPtr hwnd, double x)>? taken,
                                       out PerchSpot spot)
        {
            // 1) 前台窗口优先
            var fg = snap.ByHwnd(snap.Foreground);
            if (fg != null && TryWindowPerch(fg, snap, owlW, owlH, avoid, taken, out spot)) return true;

            // 2) 其他可见普通窗口（Z 序靠前的优先）
            foreach (var w in snap.Windows)
                if (TryWindowPerch(w, snap, owlW, owlH, avoid, taken, out spot)) return true;

            spot = default;
            return false;
        }

        /// <summary>在指定窗口上找一个落点（公开给"挪窗惊飞后优先落回原宿主"的定向搜索用；
        /// 常规搜索走 TryFindPerch/TryFindWindowPerch）。满员/站不下/被遮挡返回 false。</summary>
        public bool TryWindowPerch(PerchWindow w, DesktopSnapshot snap, double owlW, double owlH, IntPtr? avoid,
                                   IReadOnlyList<(IntPtr hwnd, double x)>? taken, out PerchSpot spot)
        {
            spot = default;
            if (w.Hwnd == avoid || !Fits(w.Bounds, owlW, owlH)) return false;
            // 容量制：该宿主沿口已站满 MaxPerWindow 只 → 满员，换下一个宿主/任务栏
            //（没满员就交给 PickX 错位；任务栏不在此路——它是公共椅，走 PickX 的 x 错开）
            if (taken != null && CountOn(w.Hwnd, taken) >= MaxPerWindow) return false;
            var range = XRange(w.Bounds, owlW)!.Value;
            double? x = PickX(range, owlW, TakenOn(w.Hwnd, taken));
            if (x == null) return false;   // 这个宿主的沿口已被同伴占满 → 换下一个宿主
            var pos = new Point(x.Value, w.Bounds.Top - owlH + EdgeOverlapDip);
            if (snap.IsOccludedAt(w.Hwnd, pos.X + owlW / 2, w.Bounds.Top - 1)) return false;
            spot = new PerchSpot(w.Hwnd, pos, w.Bounds);
            return true;
        }

        private bool Fits(Rect host, double owlW, double owlH)
            => XRange(host, owlW) != null && host.Top >= owlH + 4;   // 顶边上方要有空间站下整只猫头鹰

        /// <summary>取 taken 里同一宿主上的已占 x 列表；没有则 null。</summary>
        private static List<double>? TakenOn(IntPtr hwnd, IReadOnlyList<(IntPtr hwnd, double x)>? taken)
        {
            if (taken == null) return null;
            List<double>? xs = null;
            for (int i = 0; i < taken.Count; i++)
                if (taken[i].hwnd == hwnd) (xs ??= new List<double>()).Add(taken[i].x);
            return xs;
        }

        /// <summary>taken 里同一宿主上的已占席位数（容量制判满员用）。</summary>
        private static int CountOn(IntPtr hwnd, IReadOnlyList<(IntPtr hwnd, double x)> taken)
        {
            int n = 0;
            for (int i = 0; i < taken.Count; i++)
                if (taken[i].hwnd == hwnd) n++;
            return n;
        }

        /// <summary>沿口选点（容量制，2026-12-23 用户规则）：先找不重叠的位子（随机抽 8 次，
        /// "尽量不要重叠"），实在站不下才容忍最多 1/3 身位重叠（再抽 8 次）；仍不行 = 满员
        /// （返回 null，调用方换宿主/换任务栏）。taken 为 null 时不避让（单只现状）。</summary>
        private double? PickX((double min, double max) range, double owlW, List<double>? taken)
        {
            if (taken == null) return range.min + (range.max - range.min) * _rnd.NextDouble();
            for (int i = 0; i < 8; i++)
            {
                double x = range.min + (range.max - range.min) * _rnd.NextDouble();
                if (ClearOf(x, owlW, taken)) return x;
            }
            for (int i = 0; i < 8; i++)
            {
                double x = range.min + (range.max - range.min) * _rnd.NextDouble();
                if (ClearOf(x, owlW * 2.0 / 3.0, taken)) return x;   // 挤一挤：容忍 1/3 重叠
            }
            return null;
        }

        /// <summary>x 与所有已占位置至少隔开 gap（不重叠判据）。</summary>
        private static bool ClearOf(double x, double gap, List<double> taken)
        {
            for (int j = 0; j < taken.Count; j++)
                if (Math.Abs(x - taken[j]) < gap) return false;
            return true;
        }
    }
}
