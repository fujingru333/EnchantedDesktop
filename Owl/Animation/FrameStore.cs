using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EnchantedDesktop.Owl.Animation
{
    /// <summary>帧图缓存：帧名 → 程序资源里的 PNG（owl_{帧名}.png）。</summary>
    public static class FrameStore
    {
        private static readonly Dictionary<string, ImageSource> Cache = new();

        /// <summary>
        /// 按皮肤取帧：Owl01 = 白猫头鹰（owl_{帧名}.png，背单词信使）；
        /// Owl02 = 埃罗尔（errol_{帧名}.png，差事板）。缓存键带皮肤，两套互不串帧。
        /// </summary>
        public static ImageSource Get(string frame, string skin = "Owl01")
        {
            string key = skin + "/" + frame;
            if (Cache.TryGetValue(key, out var src)) return src;
            string file = skin == "Owl02" ? $"errol_{frame}.png" : $"owl_{frame}.png";
            // 2026-12-25 视频重制帧：埃罗尔新帧放 Owl03（Owl02 留底可回滚），皮肤关键字不变
            string dir = skin == "Owl02" ? "Owl03" : skin;
            var uri = new Uri($"pack://application:,,,/Assets/Owls/{dir}/{file}");
            var bf = BitmapFrame.Create(uri);
            Cache[key] = bf;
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
        // 2026-12-23 待机动作库换装（32 帧站立家族）：中性站姿按墨迹高 118 归一、姿势帧继承基准 zoom，
        // 脚底 y=257 / 墨迹中心 x=130；锚点为宽松奶油谓词在 260 画布实测（oneleg 用严格谓词：抬脚也是奶油色）
        public static readonly Dictionary<string, Rect> EnvelopeBoxes = new()
        {
            // --- 栖息与待机 ---
            ["perch"]       = new Rect( 93, 164, 28, 19),
            ["breath"]      = new Rect( 97, 162, 28, 17),
            ["blink_half"]  = new Rect( 94, 168, 28, 17),
            ["blink_light"] = new Rect( 94, 168, 28, 18),
            ["doze"]        = new Rect( 91, 179, 29, 20),
            ["sleep_a"]     = new Rect( 95, 177, 29, 20),
            ["sleep_c_mid"] = new Rect( 79, 184, 33, 19),
            ["sleep_c"]     = new Rect( 73, 200, 35, 21),
            ["wake"]        = new Rect( 94, 159, 30, 19),
            ["alert"]       = new Rect( 96, 158, 28, 18),
            ["wink_big"]    = new Rect(100, 169, 28, 19),
            ["wink_sleepy"] = new Rect( 94, 164, 31, 20),
            ["oneleg"]      = new Rect(101, 165, 27, 17),
            ["lookup"]      = new Rect( 96, 158, 28, 17),
            ["lookenv"]     = new Rect( 92, 181, 25, 20),
            ["env_adjust"]  = new Rect( 91, 179, 26, 18),
            ["fluff"]       = new Rect( 97, 165, 29, 19),
            ["fluff_settle"] = new Rect( 94, 174, 29, 18),
            ["stretch"]     = new Rect( 90, 165, 27, 16),
            ["stretch_mid"] = new Rect( 92, 162, 28, 17),
            ["tilt"]        = new Rect(104, 163, 31, 22),
            ["tilt_right"]  = new Rect(108, 161, 32, 25),
            ["tilt_back"]   = new Rect( 94, 165, 29, 21),
            ["head_left"]   = new Rect( 87, 162, 29, 19),
            ["head_left_mid"] = new Rect( 87, 166, 32, 20),
            ["head_right"]  = new Rect(144, 169, 28, 17),
            ["head_right_mid"] = new Rect(143, 170, 29, 17),
            ["preen1"]      = new Rect( 99, 172, 25, 17),
            ["preen2"]      = new Rect( 95, 170, 26, 16),
            ["preen3"]      = new Rect( 97, 174, 26, 17),
            ["preen4"]      = new Rect( 99, 172, 25, 17),
            ["preen5"]      = new Rect( 94, 164, 28, 18),
            ["eyes_closed"] = new Rect( 92, 164, 29, 18),   // 旧眨眼帧（已不在动画表里，留作回滚）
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

        /// <summary>
        /// 埃罗尔（Owl03）各帧烤入信封的 bbox（画布 260² 坐标，2026-12-25 全 182 帧扫描实测）。
        /// 暖奶油谓词（R≥190∧R-B 8~70∧G-B 0~45）+ 连通域几何校验；glide 是旧美术横飞帧，
        /// 自动扫描落空回退错位，已按放大目测手工定。点信封=开/收任务卡、点身体=惊飞（用户定）。
        /// </summary>
        public static readonly Dictionary<string, Rect> ErrolEnvelopeBoxes = new()
        {
            // --- 埃罗尔信封锚点（2026-12-25 扫描 Owl03 帧：暖奶油谓词+连通域，glide 旧美术手工定）---
            // 定帧
            ["stand"] = new Rect(114, 180, 33, 20),
            ["doze"] = new Rect(115, 194, 32, 19),
            ["sleep_tuck"] = new Rect(114, 194, 32, 19),
            ["sleep_deep"] = new Rect(104, 226, 34, 20),
            ["wake"] = new Rect(110, 214, 32, 18),
            ["glide"] = new Rect(156, 184, 40, 28),
            ["dive"] = new Rect(165, 233, 27, 23),
            ["dizzy"] = new Rect(119, 171, 36, 24),
            // br 呼吸
            ["br_01"] = new Rect(114, 180, 33, 20),
            ["br_02"] = new Rect(114, 179, 33, 20),
            ["br_03"] = new Rect(114, 179, 33, 20),
            ["br_04"] = new Rect(114, 180, 33, 19),
            ["br_05"] = new Rect(114, 180, 33, 19),
            ["br_06"] = new Rect(114, 180, 33, 18),
            ["br_07"] = new Rect(114, 179, 33, 19),
            ["br_08"] = new Rect(115, 179, 32, 19),
            ["br_09"] = new Rect(115, 179, 32, 19),
            ["br_10"] = new Rect(115, 179, 32, 18),
            ["br_11"] = new Rect(115, 179, 32, 18),
            ["br_12"] = new Rect(115, 179, 32, 18),
            ["br_13"] = new Rect(115, 179, 32, 18),
            // bl 眨眼
            ["bl_01"] = new Rect(114, 188, 32, 19),
            ["bl_02"] = new Rect(114, 193, 32, 19),
            ["bl_03"] = new Rect(114, 187, 32, 23),
            ["bl_04"] = new Rect(114, 192, 32, 19),
            ["bl_05"] = new Rect(114, 192, 32, 19),
            ["bl_06"] = new Rect(114, 193, 32, 19),
            ["bl_07"] = new Rect(114, 193, 32, 19),
            ["bl_08"] = new Rect(114, 194, 32, 19),
            // ll/lr 转头
            ["ll_01"] = new Rect(102, 181, 31, 19),
            ["ll_02"] = new Rect(102, 180, 31, 20),
            ["ll_03"] = new Rect(102, 180, 31, 20),
            ["ll_04"] = new Rect(102, 180, 30, 20),
            ["ll_05"] = new Rect(102, 180, 30, 20),
            ["ll_06"] = new Rect(102, 180, 30, 20),
            ["ll_07"] = new Rect(102, 180, 30, 20),
            ["ll_08"] = new Rect(102, 180, 30, 20),
            ["ll_09"] = new Rect(102, 180, 30, 20),
            ["ll_10"] = new Rect(102, 180, 30, 20),
            ["ll_11"] = new Rect(102, 180, 30, 20),
            ["lr_01"] = new Rect(128, 180, 30, 20),
            ["lr_02"] = new Rect(129, 180, 30, 21),
            ["lr_03"] = new Rect(130, 180, 30, 20),
            ["lr_04"] = new Rect(130, 179, 30, 21),
            ["lr_05"] = new Rect(131, 179, 29, 21),
            ["lr_06"] = new Rect(131, 179, 29, 21),
            ["lr_07"] = new Rect(131, 179, 29, 21),
            ["lr_08"] = new Rect(131, 179, 29, 21),
            ["lr_09"] = new Rect(131, 179, 29, 21),
            ["lr_10"] = new Rect(131, 179, 29, 21),
            ["lr_11"] = new Rect(131, 179, 29, 21),
            // sk 甩头
            ["sk_01"] = new Rect(131, 179, 29, 22),
            ["sk_02"] = new Rect(130, 180, 30, 21),
            ["sk_03"] = new Rect(121, 181, 33, 22),
            ["sk_04"] = new Rect(112, 183, 32, 19),
            ["sk_05"] = new Rect(105, 183, 30, 20),
            ["sk_06"] = new Rect(100, 183, 31, 21),
            ["sk_07"] = new Rect(99, 183, 32, 21),
            ["sk_08"] = new Rect(107, 185, 32, 18),
            ["sk_09"] = new Rect(117, 183, 31, 20),
            ["sk_10"] = new Rect(125, 181, 33, 23),
            ["sk_11"] = new Rect(128, 180, 32, 25),
            ["sk_12"] = new Rect(124, 182, 33, 23),
            ["sk_13"] = new Rect(115, 183, 33, 21),
            // sh 抖毛
            ["sh_01"] = new Rect(114, 181, 33, 19),
            ["sh_02"] = new Rect(114, 181, 33, 19),
            ["sh_03"] = new Rect(114, 182, 33, 19),
            ["sh_04"] = new Rect(114, 182, 33, 19),
            ["sh_05"] = new Rect(114, 181, 33, 19),
            // pt 喘气
            ["pt_01"] = new Rect(114, 181, 33, 19),
            ["pt_02"] = new Rect(114, 181, 33, 19),
            ["pt_03"] = new Rect(114, 180, 33, 20),
            ["pt_04"] = new Rect(114, 180, 33, 20),
            ["pt_05"] = new Rect(114, 181, 33, 19),
            ["pt_06"] = new Rect(114, 181, 33, 19),
            ["pt_07"] = new Rect(114, 181, 33, 19),
            ["pt_08"] = new Rect(114, 180, 33, 20),
            ["pt_09"] = new Rect(115, 181, 32, 20),
            ["pt_10"] = new Rect(115, 182, 33, 19),
            // st 伸懒腰
            ["st_01"] = new Rect(106, 181, 34, 30),
            ["st_02"] = new Rect(106, 181, 34, 30),
            ["st_03"] = new Rect(106, 181, 35, 30),
            ["st_04"] = new Rect(107, 182, 34, 29),
            ["st_05"] = new Rect(106, 182, 35, 29),
            ["st_06"] = new Rect(107, 183, 34, 28),
            ["st_07"] = new Rect(108, 184, 34, 27),
            ["st_08"] = new Rect(108, 184, 34, 27),
            ["st_09"] = new Rect(108, 185, 35, 26),
            ["st_10"] = new Rect(108, 186, 35, 24),
            // sc 挠头
            ["sc_01"] = new Rect(110, 187, 32, 18),
            ["sc_02"] = new Rect(109, 188, 32, 18),
            ["sc_03"] = new Rect(109, 188, 31, 19),
            ["sc_04"] = new Rect(108, 190, 31, 18),
            ["sc_05"] = new Rect(103, 192, 34, 21),
            ["sc_06"] = new Rect(105, 192, 33, 19),
            ["sc_07"] = new Rect(105, 192, 33, 20),
            ["sc_08"] = new Rect(104, 192, 33, 21),
            ["sc_09"] = new Rect(104, 192, 33, 21),
            ["sc_10"] = new Rect(104, 192, 33, 21),
            ["sc_11"] = new Rect(104, 192, 33, 22),
            ["sc_12"] = new Rect(103, 192, 34, 22),
            ["sc_13"] = new Rect(103, 192, 34, 21),
            ["sc_14"] = new Rect(103, 192, 34, 21),
            ["sc_15"] = new Rect(103, 192, 34, 21),
            ["sc_16"] = new Rect(103, 192, 34, 21),
            ["sc_17"] = new Rect(103, 192, 34, 21),
            ["sc_18"] = new Rect(103, 192, 34, 22),
            ["sc_19"] = new Rect(103, 192, 34, 22),
            ["sc_20"] = new Rect(103, 192, 34, 22),
            ["sc_21"] = new Rect(103, 192, 34, 21),
            ["sc_22"] = new Rect(103, 192, 34, 21),
            ["sc_23"] = new Rect(103, 192, 34, 21),
            // sr 耸肩
            ["sr_01"] = new Rect(114, 179, 34, 23),
            ["sr_02"] = new Rect(114, 178, 34, 24),
            ["sr_03"] = new Rect(114, 178, 34, 24),
            ["sr_04"] = new Rect(113, 178, 35, 25),
            ["sr_05"] = new Rect(114, 178, 34, 25),
            ["sr_06"] = new Rect(114, 178, 34, 25),
            ["sr_07"] = new Rect(114, 178, 34, 25),
            ["sr_08"] = new Rect(114, 178, 34, 25),
            ["sr_09"] = new Rect(114, 178, 34, 25),
            ["sr_10"] = new Rect(114, 178, 34, 25),
            ["sr_11"] = new Rect(114, 178, 34, 25),
            // pr 挺胸
            ["pr_01"] = new Rect(113, 183, 33, 20),
            ["pr_02"] = new Rect(114, 183, 32, 20),
            ["pr_03"] = new Rect(114, 182, 32, 20),
            ["pr_04"] = new Rect(114, 181, 32, 20),
            ["pr_05"] = new Rect(114, 181, 33, 19),
            ["pr_06"] = new Rect(115, 180, 32, 19),
            ["pr_07"] = new Rect(115, 180, 32, 19),
            ["pr_08"] = new Rect(115, 180, 32, 19),
            ["pr_09"] = new Rect(115, 180, 32, 18),
            ["pr_10"] = new Rect(115, 180, 32, 18),
            ["pr_11"] = new Rect(115, 180, 32, 18),
            // fl 扑翅
            ["fl_01"] = new Rect(149, 190, 23, 15),
            ["fl_02"] = new Rect(155, 189, 22, 16),
            ["fl_03"] = new Rect(149, 189, 23, 15),
            ["fl_04"] = new Rect(155, 190, 23, 15),
            ["fl_05"] = new Rect(150, 188, 23, 15),
            ["fl_06"] = new Rect(150, 188, 23, 15),
            ["fl_07"] = new Rect(150, 188, 23, 15),
            ["fl_08"] = new Rect(151, 188, 22, 16),
            ["fl_09"] = new Rect(151, 189, 23, 15),
            ["fl_10"] = new Rect(151, 189, 23, 16),
            ["fl_11"] = new Rect(151, 189, 23, 16),
            ["fl_12"] = new Rect(154, 189, 22, 16),
            // tk 起飞
            ["tk_01"] = new Rect(115, 194, 32, 19),
            ["tk_02"] = new Rect(116, 195, 31, 20),
            ["tk_03"] = new Rect(116, 198, 31, 19),
            ["tk_04"] = new Rect(116, 198, 32, 19),
            ["tk_05"] = new Rect(116, 199, 32, 19),
            ["tk_06"] = new Rect(116, 200, 32, 19),
            ["tk_07"] = new Rect(116, 202, 32, 19),
            ["tk_08"] = new Rect(133, 182, 27, 17),
            ["tk_09"] = new Rect(135, 178, 27, 16),
            ["tk_10"] = new Rect(137, 175, 27, 17),
            ["tk_11"] = new Rect(137, 175, 27, 17),
            ["tk_12"] = new Rect(138, 175, 27, 16),
            // ld 降落
            ["ld_01"] = new Rect(134, 192, 27, 18),
            ["ld_02"] = new Rect(103, 188, 30, 22),
            ["ld_03"] = new Rect(117, 188, 32, 19),
            ["ld_04"] = new Rect(117, 187, 32, 19),
            ["ld_05"] = new Rect(116, 185, 32, 19),
            ["ld_06"] = new Rect(116, 184, 32, 20),
            ["ld_07"] = new Rect(116, 184, 32, 19),
            ["ld_08"] = new Rect(115, 182, 32, 20),
            ["ld_09"] = new Rect(115, 181, 32, 20),
            ["ld_10"] = new Rect(115, 181, 32, 20),
            ["ld_11"] = new Rect(115, 181, 32, 20),
            ["ld_12"] = new Rect(115, 181, 32, 19),
            ["ld_13"] = new Rect(114, 180, 33, 20),
            ["ld_14"] = new Rect(114, 180, 33, 20),
            ["ld_15"] = new Rect(114, 180, 33, 20),
            ["ld_16"] = new Rect(114, 180, 33, 20),
            ["ld_17"] = new Rect(114, 180, 33, 20),
            ["ld_18"] = new Rect(114, 180, 33, 20),
            ["ld_19"] = new Rect(114, 180, 33, 20),
            ["ld_20"] = new Rect(114, 180, 33, 20),
            ["ld_21"] = new Rect(114, 180, 33, 20),
            ["ld_22"] = new Rect(114, 180, 33, 20),
            ["ld_23"] = new Rect(114, 180, 33, 20),
            ["ld_24"] = new Rect(114, 180, 33, 20),
        };
    }
}
