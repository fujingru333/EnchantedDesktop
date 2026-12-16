using System.Windows;

namespace EnchantedDesktop.Owl
{
    /// <summary>
    /// 一段飞行的运动学：三次贝塞尔弧线轨迹 + smoothstep 缓动曲线。
    /// 职责划分：OwlBehavior 决定"何时飞、飞去哪"；OwlMotion 只回答
    /// "沿轨迹走到进度 s(0..1) 时在哪个点、总弧长多少"。
    /// 轨迹在起飞时一次性生成：两个控制点都压在弦上方（弧线朝上不朝下），
    /// c1 偏起飞端（爬升段陡）、c2 偏落点端（从落点上方俯冲进近），
    /// 沿弦位置/抬升幅度/横向游走各自独立随机 → 每次飞行都是一条不对称的随机弧。
    /// 曲线始终在四点凸包内，控制点合法则整条轨迹不出屏。
    /// </summary>
    public sealed class OwlMotion
    {
        private readonly Point _p0, _p3, _pc1, _pc2;

        /// <summary>弧长近似值（12 段折线求和），供"速度 ÷ 弧长 = 进度增速"换算。</summary>
        public double Length { get; }

        /// <summary>两个控制点（调试探针 / 未来 banking 倾斜用）。</summary>
        public Point Ctrl1 => _pc1;
        public Point Ctrl2 => _pc2;

        public OwlMotion(Point from, Point to, double minY, Rect work, Random rnd)
        {
            _p0 = from;
            _p3 = to;
            var d = to - from;
            double dist = d.Length;

            // 距离太近不强拱（<40 DIP 基本就是直移）；各随机量以弦长为单位
            double k = dist < 40 ? 0 : 1;
            double h1 = 0.20 + 0.15 * rnd.NextDouble();     // c1 沿弦 20%~35% 处
            double v1 = 0.12 + 0.13 * rnd.NextDouble();     // 爬升抬升 12%~25% 弦长
            double h2 = 0.20 + 0.15 * rnd.NextDouble();     // c2 距落点 20%~35% 处
            double v2 = 0.08 + 0.12 * rnd.NextDouble();     // 进近抬升 8%~20% 弦长
            double s1 = (rnd.NextDouble() * 2 - 1) * 0.06;  // 横向游走 ±6%（轻微 S 形）
            double s2 = (rnd.NextDouble() * 2 - 1) * 0.06;

            var n = new Vector(-d.Y, d.X);
            if (n.Length > 0.001) n.Normalize();

            var c1 = new Point(_p0.X + (d.X * h1 - n.X * s1 * dist) * k,
                               _p0.Y + (d.Y * h1 - n.Y * s1 * dist - v1 * dist) * k);
            var c2 = new Point(_p3.X + (-d.X * h2 - n.X * s2 * dist) * k,
                               _p3.Y + (-d.Y * h2 - n.Y * s2 * dist - v2 * dist) * k);

            // 控制点夹回工作区（含顶沿余差），曲线随之不出屏
            _pc1 = ClampTo(c1, work, minY);
            _pc2 = ClampTo(c2, work, minY);

            double len = 0;
            var prev = _p0;
            for (int i = 1; i <= 12; i++)
            {
                var p = Pos(i / 12.0);
                len += (p - prev).Length;
                prev = p;
            }
            Length = Math.Max(len, 1);
        }

        private static Point ClampTo(Point p, Rect work, double minY) =>
            new(Math.Clamp(p.X, work.Left + 4, work.Right - 4),
                Math.Clamp(p.Y, minY, work.Bottom));

        /// <summary>轨迹上进度 s(0..1) 处的点（三次贝塞尔：P = u³P0 + 3u²sC1 + 3us²C2 + s³P3，u = 1−s）。</summary>
        public Point Pos(double s)
        {
            double u = 1 - s;
            return new Point(
                u * u * u * _p0.X + 3 * u * u * s * _pc1.X + 3 * u * s * s * _pc2.X + s * s * s * _p3.X,
                u * u * u * _p0.Y + 3 * u * u * s * _pc1.Y + 3 * u * s * s * _pc2.Y + s * s * s * _p3.Y);
        }

        /// <summary>smoothstep 缓动：E(s) = 3s² − 2s³，两端导数为 0，过渡丝滑。</summary>
        public static double Ease(double s) => s * s * (3 - 2 * s);
    }
}
