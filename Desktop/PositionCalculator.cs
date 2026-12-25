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
    /// 停留点优选（阶段三）。宿主选择=抽签制（2026-12-25 用户规则，取代旧"前台→Z序→任务栏"优先级链）：
    /// 可见普通窗口与任务栏都是平等候选，洗牌后按随机顺序逐个试，第一个能站下的赢——
    /// 一窗一任务栏时五五开，只有任务栏就只能落任务栏；抽签只在选点那一刻发生，落定后绝不主动挪窝
    /// （真理由才动：点惊抽签重选/宿主关拖/遮挡/离场）。
    /// 硬规则：顶边左右留边距；右侧避开标题栏按钮区（约 130 DIP）；宿主顶边上方要有容纳猫头鹰的空间。
    /// 落点随意性：选中的停留面上，水平位置在可用区间内均匀随机（同一次飞行定死，不同次各不相同）。
    /// 多只调度（容量制，2026-12-23 用户规则；重叠梯度 2026-12-25 放宽）：一个窗口沿口最多
    /// MaxPerWindow 只（现在是 5），选点梯度=不重叠 → 容忍 1/3 身位重叠 → 容忍 2/3 身位重叠
    /// （2026-12-25 用户规则：允许一定重叠只要不完全叠在一起），仍放不下 = 该宿主满员，
    /// 换下一个宿主/任务栏，鸟继续飞等下轮抽签。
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

        /// <summary>抽签选宿主（2026-12-25 用户规则）：可见普通窗口与任务栏都是平等候选，
        /// 洗牌后按随机顺序逐个试，第一个能站下的赢（单宿主满员/被遮挡自动跳到序列里下一个候选）。
        /// avoid = 刚起飞后避开的旧宿主（点惊后不会原地落回，防"点了跟没点一样"）；
        /// taken 用于多只时避开同伴已占的站位。选点时就查遮挡（WINTER_IS_COMING 同款）：
        /// 落在被前排盖住的窗口上会立刻触发起飞，白闪。</summary>
        public bool TryFindPerch(DesktopSnapshot snap, double owlW, double owlH, IntPtr? avoid,
                                 IReadOnlyList<(IntPtr hwnd, double x)>? taken,
                                 out PerchSpot spot)
        {
            // 候选 = 全部可见普通窗口（Z 序收集，洗牌抹掉优先级）+ 任务栏（null 占位，随机插队参与抽签）
            var hosts = new List<PerchWindow?>();
            foreach (var w in snap.Windows) hosts.Add(w);
            for (int i = hosts.Count - 1; i > 0; i--)
            {
                int j = _rnd.Next(i + 1);
                (hosts[i], hosts[j]) = (hosts[j], hosts[i]);
            }
            hosts.Insert(_rnd.Next(hosts.Count + 1), null);   // null = 任务栏

            foreach (var h in hosts)
            {
                if (h == null)
                {
                    if (TryFindTaskbarPerch(snap, owlW, owlH, taken, out spot)) return true;
                }
                else if (TryWindowPerch(h, snap, owlW, owlH, avoid, taken, out spot)) return true;
            }
            spot = default;
            return false;
        }

        /// <summary>只找任务栏落点（抽签候选之一；宿主被关后"强制落任务栏"的定向搜索也用它）。</summary>
        public bool TryFindTaskbarPerch(DesktopSnapshot snap, double owlW, double owlH,
                                        IReadOnlyList<(IntPtr hwnd, double x)>? taken, out PerchSpot spot)
        {
            // 任务栏（贴底顶边，水平在工作区内随机——落点随意性；同样避开同伴站位）
            if (snap.TaskbarTopDip is double tb)
            {
                var wa = SystemParameters.WorkArea;
                var range = XRange(new Rect(wa.Left, tb, wa.Width, 2), owlW, isTaskbar: true)!.Value;
                double? x = PickX(range, owlW, TakenOn(IntPtr.Zero, taken), "taskbar");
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

        /// <summary>在指定窗口上找一个落点（抽签序列内逐宿主试；"挪窗惊飞后优先落回原宿主"的
        /// 定向搜索也走这里）。满员/站不下/被遮挡返回 false。</summary>
        public bool TryWindowPerch(PerchWindow w, DesktopSnapshot snap, double owlW, double owlH, IntPtr? avoid,
                                   IReadOnlyList<(IntPtr hwnd, double x)>? taken, out PerchSpot spot)
        {
            spot = default;
            if (w.Hwnd == avoid || !Fits(w.Bounds, owlW, owlH)) return false;
            // 容量制：该宿主沿口已站满 MaxPerWindow 只 → 满员，换下一个宿主/任务栏
            //（没满员就交给 PickX 错位；任务栏不在此路——它是公共椅，走 PickX 的 x 错开）
            if (taken != null && CountOn(w.Hwnd, taken) >= MaxPerWindow) return false;
            var range = XRange(w.Bounds, owlW)!.Value;
            double? x = PickX(range, owlW, TakenOn(w.Hwnd, taken), $"hwnd {w.Hwnd}");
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

        /// <summary>沿口选点（容量制，2026-12-23 用户规则；重叠梯度 2026-12-25 用户放宽）：
        /// 四段递进，能不挤就不挤——① 优先贴着某只同伴附近站（扎堆+独处交替才是鸟群的自然站姿，
        /// 2026-12-24"间距过于平均"反馈）或不重叠散站；② 站不下容忍 1/3 身位重叠；
        /// ③ 还站不下容忍 2/3 身位重叠（2026-12-25 用户规则：允许一定重叠，
        /// 只要不是完全叠在一起——最小错位 1/3 身位，两只都看得清）；四段全落空 = 满员
        /// （返回 null，调用方换宿主/换任务栏，鸟继续飞等下轮）。taken 为 null 时不避让（单只现状）。</summary>
        private double? PickX((double min, double max) range, double owlW, List<double>? taken, string? tag = null)
        {
            if (taken == null) return range.min + (range.max - range.min) * _rnd.NextDouble();
            if (_rnd.NextDouble() < 0.4)
            {
                for (int i = 0; i < 3; i++)
                {
                    double anchor = taken[_rnd.Next(taken.Count)];
                    double side = _rnd.Next(2) == 0 ? 1.0 : -1.0;
                    double x = anchor + side * owlW * (1.0 + 0.8 * _rnd.NextDouble());   // 贴身~隔大半身
                    if (x < range.min || x > range.max) continue;
                    if (ClearOf(x, owlW, taken)) return x;
                }
            }
            for (int i = 0; i < 8; i++)
            {
                double x = range.min + (range.max - range.min) * _rnd.NextDouble();
                if (ClearOf(x, owlW, taken)) return x;
            }
            for (int i = 0; i < 8; i++)
            {
                double x = range.min + (range.max - range.min) * _rnd.NextDouble();
                if (ClearOf(x, owlW * 2.0 / 3.0, taken))
                {
                    TrayIcon.Log($"owl perch squeeze lvl=1 tag={tag} x={x:0}");   // 挤一挤：容忍 1/3 重叠
                    return x;
                }
            }
            for (int i = 0; i < 12; i++)
            {
                double x = range.min + (range.max - range.min) * _rnd.NextDouble();
                if (ClearOf(x, owlW / 3.0, taken))
                {
                    TrayIcon.Log($"owl perch squeeze lvl=2 tag={tag} x={x:0}");   // 再挤：2/3 重叠，只保证不完全重合
                    return x;
                }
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
