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
    /// 只管"当前播到哪一帧"，不管行为——什么时候起飞、飞去哪里是行为层（OwlDemo/以后的 OwlBehavior）的事。
    /// 所有动画都是循环帧序；单次动作的时长由行为层控制（播够时间后行为层会切回 perch）。
    /// </summary>
    public sealed class OwlAnimator
    {
        private readonly Views.OwlWindow _window;
        private readonly Dictionary<string, OwlAnimation> _anims;
        private string _current = "";
        private int _tickInAnim;
        private string _lastApplied = "";
        private double _swayAmp;   // 信封摆幅（度）：飞行 3 → 落地 0，逐 tick 平滑过渡
        private int _swayPhase;    // 摆动相位独立计数，切动画不跳拍

        public OwlAnimator(Views.OwlWindow window)
        {
            _window = window;
            _anims = new Dictionary<string, OwlAnimation>
            {
                // --- 栖息与待机小动作 ---
                ["perch"]      = new(new[] { "perch" }, 1),
                ["blink"]      = new(new[] { "eyes_closed" }, 1),   // 眨眼时长由行为层给（约 6 tick）
                ["head_left"]  = new(new[] { "head_left" }, 1),
                ["head_right"] = new(new[] { "head_right" }, 1),
                // --- 理毛（阶段 D 待机大动作，5 帧连续播放） ---
                ["preen"]      = new(new[] { "preen1", "preen2", "preen3", "preen4", "preen5" }, 4),  // ~7.5 fps，一轮约 0.67s
                // --- 飞行 ---
                ["flap"]       = new(new[] { "fly_01", "fly_0102", "fly_02", "fly_0203", "fly_03", "fly_0304", "fly_04", "fly_05", "fly_0506", "fly_06", "fly_0607", "fly_07", "fly_0708", "fly_08", "fly_09", "fly_0910", "fly_10", "fly_1011", "fly_11", "fly_1112", "fly_12", "fly_1213", "fly_13", "fly_1301" }, 1),   // 新13帧扑翅循环+RIFE补帧=24帧（04→05、08→09两废缝跳过；1tick/帧≈0.8s一拍）
                ["glide"]      = new(new[] { "glide" }, 1),
                ["land"]       = new(new[] { "land", "land2" }, 5),        // 着陆两帧摆动 ~6 fps
            };
        }

        /// <summary>切换动画。同名调用无副作用，行为层可以每 tick 都调。</summary>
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
            SwayTick();
        }

        // 信封轻摆：只有飞行系动画摆（挂喙上随风晃），落地平滑收敛回 0；
        // ±3° 很轻——在 20 来个物理像素大的信封上刚好是"活着"而不是"晃眼"
        private void SwayTick()
        {
            bool flying = _current == "flap" || _current == "glide" || _current == "land";
            _swayAmp += ((flying ? 3.0 : 0.0) - _swayAmp) * 0.12;
            _swayPhase++;
            _window.SwayEnvelope(_swayAmp * Math.Sin(_swayPhase * 0.5));
        }

        private void ShowFrame(string frame)
        {
            if (frame == _lastApplied) return;
            _lastApplied = frame;
            _window.ShowFrame(FrameStore.Get(frame));
            _window.ShowEnvelope(frame);   // 信封叠层跟帧重摆锚点
        }
    }
}
