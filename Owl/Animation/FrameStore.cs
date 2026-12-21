using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EnchantedDesktop.Owl.Animation
{
    /// <summary>帧图缓存：帧名 → 程序资源里的 PNG（owl_{帧名}.png）。</summary>
    public static class FrameStore
    {
        private static readonly Dictionary<string, ImageSource> Cache = new();

        public static ImageSource Get(string frame)
        {
            if (Cache.TryGetValue(frame, out var src)) return src;
            var uri = new Uri($"pack://application:,,,/Assets/Owls/Owl01/owl_{frame}.png");
            var bf = BitmapFrame.Create(uri);
            Cache[frame] = bf;
            return bf;
        }

        /// <summary>新信封叠层贴图（羊皮纸+红蜡封，独立 PNG；画得比各帧烤入的旧信封大一圈正好盖住）。</summary>
        public static ImageSource Envelope()
        {
            if (!Cache.TryGetValue("__envelope", out var src))
                src = Cache["__envelope"] = BitmapFrame.Create(
                    new Uri("pack://application:,,,/Assets/Owls/Owl01/owl_envelope.png"));
            return src;
        }

        /// <summary>
        /// 各帧烤入信封的奶油色 bbox（画布 260² 坐标，2026-12-21 全帧普查实测）。
        /// glide 的信封画得接近纯白，色谓词只抓到 4 个像素，该帧 bbox 为放大目测手工定。
        /// 信封叠层按它定位并外扩盖住旧信封；点击判定也走这份矩形（色谓词已废）。
        /// </summary>
        public static readonly Dictionary<string, Rect> EnvelopeBoxes = new()
        {
            // --- 栖息与待机 ---
            ["perch"]       = new Rect( 94, 165, 27, 17),
            ["eyes_closed"] = new Rect( 92, 164, 29, 18),
            ["head_left"]   = new Rect( 86, 162, 30, 18),
            ["head_right"]  = new Rect(145, 167, 28, 18),
            ["preen1"]      = new Rect( 98, 172, 25, 18),
            ["preen2"]      = new Rect( 94, 170, 27, 16),
            ["preen3"]      = new Rect( 96, 174, 27, 17),
            ["preen4"]      = new Rect(103, 172, 25, 17),
            ["preen5"]      = new Rect( 93, 164, 29, 18),
            // --- 飞行 ---
            ["fly_up1"]     = new Rect(182, 151, 22, 18),
            ["fly_up2"]     = new Rect(186, 147, 28, 21),
            ["fly_up3"]     = new Rect(189, 144, 26, 19),
            ["fly_down1"]   = new Rect(189,  79, 29, 20),
            ["fly_down2"]   = new Rect(194, 111, 20, 16),
            ["fly_down3"]   = new Rect(182,  88, 26, 16),
            ["glide"]       = new Rect(192, 127, 38, 26),
            ["land"]        = new Rect(160, 128, 28, 21),
            ["land2"]       = new Rect(186, 124, 30, 20),
        };
    }
}
