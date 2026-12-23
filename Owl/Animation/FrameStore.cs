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
            ["fly_f2"]      = new Rect(188, 139, 28, 21),
            ["fly_n30"]     = new Rect(191,  90, 31, 21),
            ["fly_f3c"]     = new Rect(187, 111, 28, 18),
            ["fly_r30"]     = new Rect(188,  86, 30, 19),
            ["fly_t45b"]    = new Rect(186,  97, 29, 18),
            ["fly_nf4"]     = new Rect(183, 112, 24, 17),
            ["fly_f5"]      = new Rect(189,  83, 30, 20),
            ["fly_rab"]     = new Rect(186, 100, 20, 18),
            ["fly_rbb"]     = new Rect(181, 130, 30, 20),
            // --- 新 13 帧扑翅循环 + RIFE 补帧（2026-12-22）：谓词实测，hand=目测修正 ---
            ["fly_01"]   = new Rect(186, 153, 25, 20),   // 2026-12-22 fit 158->172 缩水修正后重测
            ["fly_02"]   = new Rect(186, 147, 28, 21),
            ["fly_03"]   = new Rect(183, 139, 28, 23),   // hand
            ["fly_04"]   = new Rect(189, 144, 26, 19),
            ["fly_05"]   = new Rect(197,  96, 30, 23),   // hand
            ["fly_06"]   = new Rect(189,  79, 29, 20),
            ["fly_07"]   = new Rect(186,  82, 26, 19),   // 2026-12-22 fit 143->168 缩水修正后重测
            ["fly_08"]   = new Rect(186,  84, 28, 18),   // 2026-12-22 fit 158->172 缩水修正后重测
            ["fly_09"]   = new Rect(194, 111, 20, 16),
            ["fly_10"]   = new Rect(195,  99, 29, 25),   // hand
            ["fly_11"]   = new Rect(184, 105, 30, 24),   // hand
            ["fly_12"]   = new Rect(185, 121, 29, 25),   // hand
            ["fly_13"]   = new Rect(192, 137, 21, 16),
            ["fly_0102"] = new Rect(185, 150, 27, 20),   // 2026-12-22 母帧01变重插后重测
            ["fly_0203"] = new Rect(188, 146, 26, 20),
            ["fly_0304"] = new Rect(188, 145, 26, 19),
            ["fly_0506"] = new Rect(195,  87, 29, 17),
            ["fly_0607"] = new Rect(188,  81, 26, 19),   // 2026-12-22 母帧07变重插后重测
            ["fly_0708"] = new Rect(186,  83, 27, 19),   // 2026-12-22 母帧07/08变重插后重测
            ["fly_0910"] = new Rect(190, 104, 28, 23),   // hand
            ["fly_1011"] = new Rect(195, 101, 27, 23),   // hand
            ["fly_1112"] = new Rect(187, 105, 27, 24),   // hand
            ["fly_1213"] = new Rect(189, 124, 26, 23),   // hand
            ["fly_1301"] = new Rect(189, 145, 25, 20),   // 2026-12-22 母帧01变重插后重测
            ["glide"]       = new Rect(192, 127, 38, 26),
            ["land"]        = new Rect(160, 128, 28, 21),
            ["land2"]       = new Rect(186, 124, 30, 20),
        };
    }
}
