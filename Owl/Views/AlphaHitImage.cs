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
            }
            else
            {
                Array.Fill(_mask, (byte)1);      // 无 alpha 通道 → 整图可命中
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
