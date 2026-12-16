using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EnchantedDesktop.Owl.Views
{
    /// <summary>
    /// 按当前帧位图的实际 alpha 做命中测试的 Image。
    /// 猫头鹰帧用统一画布，四周大量透明留白；若按整个矩形拦截鼠标，
    /// 会挡住身后的界面按钮。这里只有身体轮廓的实心像素才挡点击，
    /// 透明处的点击直接穿到后面的窗口。
    /// </summary>
    public sealed class AlphaHitImage : Image
    {
        private byte[] _mask = Array.Empty<byte>();   // 0/1 命中掩码，换帧时重建
        private byte[] _env = Array.Empty<byte>();    // 0/1 信封掩码（奶油色像素 + 2px 膨胀），随命中掩码同一次重建
        private int _w, _h;

        public AlphaHitImage() => Loaded += (_, _) => RebuildMask();

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == SourceProperty && IsLoaded) RebuildMask();
        }

        private void RebuildMask()
        {
            if (Source is not BitmapSource bmp || bmp.PixelWidth == 0 || bmp.PixelHeight == 0)
            {
                _mask = Array.Empty<byte>();
                return;
            }
            _w = bmp.PixelWidth;
            _h = bmp.PixelHeight;
            int stride = (_w * bmp.Format.BitsPerPixel + 7) / 8;
            var buf = new byte[stride * _h];
            bmp.CopyPixels(buf, stride, 0);

            _mask = new byte[_w * _h];
            if (bmp.Format.BitsPerPixel == 32)   // 帧素材都是带 alpha 的 32 位 PNG
            {
                for (int i = 0; i < _mask.Length; i++)
                    _mask[i] = buf[i * 4 + 3] > 16 ? (byte)1 : (byte)0;
                BuildEnvelope(buf);
            }
            else
            {
                Array.Fill(_mask, (byte)1);      // 无 alpha 通道 → 整图可命中（信封掩码留空，按身体处理）
            }
        }

        // 本地命中点 → 位图像素；透明像素返回 null（点击穿透）。翻转/缩放由 WPF 命中管线先换算好。
        protected override HitTestResult? HitTestCore(PointHitTestParameters p)
        {
            if (_mask.Length == 0 || ActualWidth < 1 || ActualHeight < 1)
                return base.HitTestCore(p);
            int x = (int)(p.HitPoint.X * _w / ActualWidth);
            int y = (int)(p.HitPoint.Y * _h / ActualHeight);
            if (x < 0 || y < 0 || x >= _w || y >= _h) return null;
            return _mask[y * _w + x] != 0 ? new PointHitTestResult(this, p.HitPoint) : null;
        }

        // 信封掩码：素材里只有信封纸是"高亮奶油色"（R≥245、R−B 30~70 的暖白），
        // 白羽（R−B≈6）、脚/喙/眼金（B<130）、围巾深红都落在谓词外 → 色域天然隔离，
        // 无需按帧手画区域，姿势变化（喙下/胸前）自动跟随。
        // 阈值来自对 21 帧的全帧色普查（cream 族 bbox 每帧都恰在信封处）。
        private void BuildEnvelope(byte[] buf)
        {
            var env = new byte[_w * _h];
            for (int p = 0; p < env.Length; p++)
            {
                int i = p * 4;                       // BGRA 字节序
                if (buf[i + 3] <= 16) continue;
                byte b = buf[i], g = buf[i + 1], r = buf[i + 2];
                int rb = r - b;
                if (r > g && g > b && rb >= 30 && rb <= 70 && r >= 245 && g >= 210 && b >= 160)
                    env[p] = 1;
            }
            _env = Dilate(env, _w, _h, 2);           // 膨胀 2px：点得稍偏也算信封（宽容度）
        }

        // 方形核膨胀（可分离：先横后纵），与去背脚本 frame_zoom.ps1 同款
        private static byte[] Dilate(byte[] m, int ww, int hh, int r)
        {
            var t = new byte[ww * hh];
            for (int y = 0; y < hh; y++)
                for (int x = 0; x < ww; x++)
                {
                    byte v = 0;
                    int lo = Math.Max(0, x - r), hi = Math.Min(ww - 1, x + r);
                    for (int k = lo; k <= hi && v == 0; k++) v = m[y * ww + k];
                    t[y * ww + x] = v;
                }
            var o = new byte[ww * hh];
            for (int y = 0; y < hh; y++)
                for (int x = 0; x < ww; x++)
                {
                    byte v = 0;
                    int lo = Math.Max(0, y - r), hi = Math.Min(hh - 1, y + r);
                    for (int k = lo; k <= hi && v == 0; k++) v = t[k * ww + x];
                    o[y * ww + x] = v;
                }
            return o;
        }

        /// <summary>窗口层命中后分流用：位图像素坐标是否落在信封上（掩码未建好 → 按身体处理）。</summary>
        internal bool IsEnvelope(int px, int py)
        {
            if (_env.Length == 0) return false;
            if (px < 0 || py < 0 || px >= _w || py >= _h) return false;
            return _env[py * _w + px] != 0;
        }

        /// <summary>窗口层 WM_NCHITTEST 用：位图像素坐标是否实心（掩码未建好时按矩形处理）。</summary>
        internal bool IsOpaque(int px, int py)
        {
            if (_mask.Length == 0) return true;
            if (px < 0 || py < 0 || px >= _w || py >= _h) return false;
            return _mask[py * _w + px] != 0;
        }

        /// <summary>当前帧尺寸（掩码坐标系）。</summary>
        internal (int width, int height) MaskSize => (_w, _h);
    }
}
