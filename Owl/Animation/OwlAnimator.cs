namespace EnchantedDesktop.Owl.Animation
{
    /// <summary>一段动画：有序帧 + 每帧持续的心跳 tick 数。</summary>
    public sealed class OwlAnimation
    {
        public string[] Frames { get; }
        public int TicksPerFrame { get; }

        public OwlAnimation(string[] frames, int ticksPerFrame)
        {
            Frames = frames;
            TicksPerFrame = ticksPerFrame;
        }
    }

    /// <summary>
    /// 帧切换动画播放器：由全局 30Hz 心跳驱动 Tick()。
    /// 只管"当前播到哪一帧"，不管行为——什么时候起飞、飞去哪里是行为层（OwlBehavior）的事。
    /// 所有动画都是循环帧序；单次动作的时长由行为层控制（播够时间后行为层会切回 perch）。
    /// 双皮肤：Owl01 白猫头鹰（背单词信使，帧名 owl_*）与 Owl02 埃罗尔（差事板，帧名 errol_*）
    /// 各有独立动画表——同名动画（flap/land/drowsy…）帧序完全不同，行为层代码共用、查表按皮肤。
    /// </summary>
    public sealed class OwlAnimator
    {
        private readonly Views.OwlWindow _window;
        private readonly string _skin;
        private readonly Dictionary<string, OwlAnimation> _anims;
        private string _current = "";
        private int _tickInAnim;
        private string _lastApplied = "";

        // --- Owl01 白猫头鹰动画表 ---
        private static readonly Dictionary<string, OwlAnimation> VocabAnims = new()
        {
            // --- 栖息与待机小动作（2026-12-23 待机动作库换装：32 帧站立家族）---
            // 多帧动画都是循环帧序：行为层按"帧数×TicksPerFrame 的整数倍"安排时长，保证收在 perch 帧上
            ["perch"]      = new(new[] { "perch" }, 1),
            ["breath"]     = new(new[] { "perch", "breath" }, 26),                              // 缓慢呼吸点头：0.87s/帧
            ["blink"]      = new(new[] { "blink_light", "blink_half", "blink_light" }, 2),         // 眨眼 0.2s（浅闭→深闭→浅闭，随后回 perch）
            ["wink"]       = new(new[] { "wink_big" }, 1),                                        // 单眼眨（俏皮）
            ["winksleepy"] = new(new[] { "wink_sleepy" }, 1),                                     // 困困地眯一只眼
            ["lookup"]     = new(new[] { "lookup" }, 1),                                          // 抬头看天
            ["oneleg"]     = new(new[] { "oneleg" }, 1),                                          // 金鸡独立
            ["lookenv"]    = new(new[] { "lookenv", "env_adjust" }, 18),                          // 张望环境：转头 ↔ 低头
            ["fluff"]      = new(new[] { "fluff", "fluff_settle" }, 7),                           // 抖羽蓬身：蓬起 ↔ 蹲伏
            ["stretch"]    = new(new[] { "stretch_mid", "stretch", "stretch_mid", "perch" }, 9),  // 伸翅膀一整轮 = 36 tick
            ["alert"]      = new(new[] { "alert" }, 1),                                           // 落地警觉张望
            ["tilt"]       = new(new[] { "tilt" }, 1),                                            // 歪头（左）
            ["tilt_right"] = new(new[] { "tilt_right" }, 1),                                      // 歪头（右）
            ["tilt_back"]  = new(new[] { "tilt_back" }, 1),                                       // 歪头回正
            ["head_left"]  = new(new[] { "head_left" }, 1),
            ["head_right"] = new(new[] { "head_right" }, 1),
            ["head_left_mid"]  = new(new[] { "head_left_mid" }, 1),
            ["head_right_mid"] = new(new[] { "head_right_mid" }, 1),
            // --- 打盹/睡觉 ---
            ["drowsy"]     = new(new[] { "doze", "sleep_a" }, 50),                                // 打盹：半眯 ↔ 闭眼，1.7s/帧
            ["sleep_tuck"] = new(new[] { "sleep_c_mid" }, 1),                                     // 蜷身过渡
            ["sleep"]      = new(new[] { "sleep_c" }, 1),                                         // 缩成一团
            ["wake"]       = new(new[] { "wake" }, 1),                                            // 醒来睁眼
            // --- 理毛（待机大动作，5 帧连续播放） ---
            ["preen"]      = new(new[] { "preen1", "preen2", "preen3", "preen4", "preen5" }, 4),  // ~7.5 fps，一轮约 0.67s
            // --- 飞行 ---
            ["flap"]       = new(new[] { "fly_01", "fly_0102", "fly_02", "fly_0203", "fly_03", "fly_0304", "fly_04", "fly_05", "fly_0506", "fly_06", "fly_0607", "fly_07", "fly_0708", "fly_08", "fly_09", "fly_0910", "fly_10", "fly_1011", "fly_11", "fly_1112", "fly_12", "fly_1213", "fly_13", "fly_1301" }, 1),   // 新13帧扑翅循环+RIFE补帧=24帧（04→05、08→09两废缝跳过；1tick/帧≈0.8s一拍）
            ["glide"]      = new(new[] { "glide" }, 1),
            ["land"]       = new(new[] { "land", "land2" }, 5),        // 着陆两帧摆动 ~6 fps
        };

        // --- Owl02 埃罗尔动画表（差事板老信使：动作语言与白 owl 反着来，慢半拍、不齐整）---
        private static readonly Dictionary<string, OwlAnimation> ErrolAnims = new()
        {
            // --- 栖息与待机（帧名对应 errol_*.png）---
            ["perch"]     = new(new[] { "stand" }, 1),
            ["breath"]    = new(new[] { "br_01", "br_02", "br_03", "br_04", "br_05", "br_06", "br_07", "br_08", "br_09", "br_10", "br_11", "br_12", "br_13" }, 5),                     // 视频真帧呼吸起伏 13 帧（2026-12-25 密集重切）
            ["blink"]     = new(new[] { "bl_01", "bl_02", "bl_03", "bl_04", "bl_05", "bl_06", "bl_07", "bl_08" }, 1),                        // 真眨眼 8 帧 0.27s
            ["wink"]      = new(new[] { "bl_01", "bl_02", "bl_03", "bl_04", "bl_05", "bl_06", "bl_07", "bl_08" }, 2),                        // 眨眼慢放
            ["look_left"]  = new(new[] { "ll_01", "ll_02", "ll_03", "ll_04", "ll_05", "ll_06", "ll_07", "ll_08", "ll_09", "ll_10", "ll_11" }, 2),   // 转头过去再回来 11 帧
            ["look_right"] = new(new[] { "lr_01", "lr_02", "lr_03", "lr_04", "lr_05", "lr_06", "lr_07", "lr_08", "lr_09", "lr_10", "lr_11" }, 2),   // 同上反向
            ["shake"]     = new(new[] { "sk_01", "sk_02", "sk_03", "sk_04", "sk_05", "sk_06", "sk_07", "sk_08", "sk_09", "sk_10", "sk_11", "sk_12", "sk_13" }, 2),   // 甩头完整晃动 13 帧
            ["shiver"]    = new(new[] { "sh_01", "sh_02", "sh_03", "sh_04", "sh_05" }, 1),                  // 抖毛真帧 5 帧高频震颤（出框峰值帧弃用）
            ["pant"]      = new(new[] { "pt_01", "pt_02", "pt_03", "pt_04", "pt_05", "pt_06", "pt_07", "pt_08", "pt_09", "pt_10" }, 2),   // 喘气起伏 10 帧 0.67s 一循环
            ["stretch"]   = new(new[] { "st_01", "st_02", "st_03", "st_04", "st_05", "st_06", "st_07", "st_08", "st_09", "st_10" }, 3),   // 伸懒腰 10 帧（上扬出框的 7 帧弃）
            ["scratch"]   = new(new[] { "sc_01", "sc_02", "sc_03", "sc_04", "sc_05", "sc_06", "sc_07", "sc_08", "sc_09", "sc_10", "sc_11", "sc_12", "sc_13", "sc_14", "sc_15", "sc_16", "sc_17", "sc_18", "sc_19", "sc_20", "sc_21", "sc_22", "sc_23" }, 2),  // 完整挠头 23 帧 1.5s
            ["shrug"]     = new(new[] { "sr_01", "sr_02", "sr_03", "sr_04", "sr_05", "sr_06", "sr_07", "sr_08", "sr_09", "sr_10", "sr_11" }, 2),   // 摊翅耸肩 11 帧
            ["proud"]     = new(new[] { "pr_01", "pr_02", "pr_03", "pr_04", "pr_05", "pr_06", "pr_07", "pr_08", "pr_09", "pr_10", "pr_11" }, 3),   // 挺胸起身 11 帧
            // --- 打盹/睡觉（比白 owl 更容易睡：阈值在行为层按 kind 收紧）---
            ["drowsy"]     = new(new[] { "doze" }, 30),                          // 打盹：闭眼垂头定帧慢循环
            ["sleep_tuck"] = new(new[] { "sleep_tuck" }, 1),                     // 蜷身过渡
            ["sleep"]      = new(new[] { "sleep_deep" }, 1),                     // 缩成一团
            ["wake"]       = new(new[] { "wake" }, 2),                           // 醒来睁眼
            // --- 飞行（6 帧手绘扑翅 @3tick：老鸟扑翅慢半拍，一拍 18 tick≈0.6s）---
            ["flap"]       = new(new[] { "fl_01", "fl_02", "fl_03", "fl_04", "fl_05", "fl_06", "fl_07", "fl_08", "fl_09", "fl_10", "fl_11", "fl_12" }, 1),  // 视频真帧扑翅 12 帧全周期相位序 ≈0.4s/拍（下扑最宽相位出框，用邻拍同相位替补）
            ["glide"]      = new(new[] { "glide" }, 1),
            ["dive"]       = new(new[] { "dive" }, 1),
            ["take"]       = new(new[] { "tk_01", "tk_02", "tk_03", "tk_04", "tk_05", "tk_06", "tk_07", "tk_08", "tk_09", "tk_10", "tk_11", "tk_12" }, 2),  // 深蹲 7 帧 + 蹬地腾空 5 帧（展翅最宽段出框无法取）
            ["land"]       = new(new[] { "ld_01", "ld_02", "ld_03", "ld_04", "ld_05", "ld_06", "ld_07", "ld_08", "ld_09", "ld_10", "ld_11", "ld_12", "ld_13", "ld_14", "ld_15", "ld_16", "ld_17", "ld_18", "ld_19", "ld_20", "ld_21", "ld_22", "ld_23", "ld_24" }, 2), // 急刹→踉跄→22 帧连续收拢站定（踉跄中段出框只有硬切）
            ["dizzy"]      = new(new[] { "dizzy" }, 2),                          // 撞晕头星（落地后小概率播）
        };

        public OwlAnimator(Views.OwlWindow window, string skin = "Owl01")
        {
            _window = window;
            _skin = skin;
            _anims = skin == "Owl02" ? ErrolAnims : VocabAnims;
        }

        /// <summary>切换动画。同名调用无副作用，行为层可以每 tick 都调。皮肤没有的动画保持原样（行为层按 kind 选池）。</summary>
        public void Play(string name)
        {
            if (_current == name || !_anims.ContainsKey(name)) return;
            _current = name;
            _tickInAnim = 0;
            ShowFrame(_anims[name].Frames[0]);
        }

        /// <summary>每个心跳 tick 调一次：推进帧序号 + 信封轻摆。</summary>
        public void Tick()
        {
            if (_current == "") return;
            var anim = _anims[_current];
            int index = _tickInAnim / anim.TicksPerFrame % anim.Frames.Length;
            _tickInAnim++;
            ShowFrame(anim.Frames[index]);
        }

        private void ShowFrame(string frame)
        {
            if (frame == _lastApplied) return;
            _lastApplied = frame;
            _window.ShowFrame(FrameStore.Get(frame, _skin));
            _window.ShowEnvelope(frame);   // 信封已烤进帧图：这一步只同步点击判定矩形，不贴叠层不轻摆
        }
    }
}
