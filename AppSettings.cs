using System;
using System.IO;
using System.Text.Json;

namespace EnchantedDesktop
{
    /// <summary>settings.json 的字段集。camelCase 键与最早的手写单字段格式（letterOpacity）兼容。</summary>
    public sealed class SettingsData
    {
        /// <summary>信纸卡整体不透明度（0.3~1.0；调低防挡桌面/防偷看）。</summary>
        public double LetterOpacity { get; set; } = 1.0;
        /// <summary>自动投递：猫头鹰停稳时每隔 N 分钟主动送一张卡（有真内容才送，不打扰）。</summary>
        public bool AutoDeliver { get; set; } = false;
        /// <summary>自动投递间隔（分钟；支持小数，0.5=30秒。测试期下限 0.5，正式下限 1）。</summary>
        public double AutoDeliverIntervalMin { get; set; } = 45;
        /// <summary>每日新词目标：今天最多送几个没见过的词（到期复习不受限）；0 = 不限。</summary>
        public int DailyNewGoal { get; set; } = 10;
        /// <summary>背单词开关；false = 休学：信封改送普通问候信，不送单词卡。</summary>
        public bool StudyEnabled { get; set; } = true;
        /// <summary>桌面同时最多几只猫头鹰（1~50）。1 = 只有常驻一只；≥2 时信封长时间没人理会
        /// 会派信使猫头鹰从边缘飞入增援。落鸟规则：一个窗沿最多 5 只，站不下的落任务栏。</summary>
        public int OwlCount { get; set; } = 1;
        /// <summary>差事板猫头鹰上限（1~6）：每条待办派一只埃罗尔，待办再多桌面同时最多几只，
        /// 超出的待办排队等前面的鸟办完腾出空位（2026-12-24 用户定：默认 1，任务数对应鸟数）。</summary>
        public int TaskOwlCap { get; set; } = 1;
        /// <summary>强制提醒（2026-12-25 用户定）：勾上=差事鸟常驻——托盘勾掉「猫头鹰」只收回白 owl，
        /// 灰 owl 留在原地，办完差事摆完派头也不飞走，直到退出程序；不勾=勾掉「猫头鹰」时白灰一起收回。</summary>
        public bool ForceReminder { get; set; } = true;
    }

    /// <summary>
    /// 用户设置：settings.json 存数据目录（%LOCALAPPDATA%\EnchantedDesktop\，与词书/学习库同址）。
    /// System.Text.Json 序列化（.NET 内置，不引 NuGet）；坏文件/缺字段静默落默认值，下次保存即覆盖修复。
    /// 保存走 tmp + Move 原子替换，断电不留半截 json。显式静态构造函数确保首次用到设置时必然已读盘
    /// （beforefieldinit 懒初始化陷阱见 WordDeck 教训）。
    /// </summary>
    public static class AppSettings
    {
        public static SettingsData Data { get; private set; } = new();

        private static readonly JsonSerializerOptions JsonOpt = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,   // 反序列化不区分键大小写（与 TaskStore 同款保险）
        };

        static AppSettings() => Load();

        private static string FilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EnchantedDesktop", "settings.json");

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var d = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(FilePath), JsonOpt);
                if (d == null) return;
                d.LetterOpacity = Math.Clamp(d.LetterOpacity, 0.3, 1.0);
                d.AutoDeliverIntervalMin = Math.Clamp(d.AutoDeliverIntervalMin, 0.5, 720);
                d.DailyNewGoal = Math.Clamp(d.DailyNewGoal, 0, 999);
                d.OwlCount = Math.Clamp(d.OwlCount, 1, 50);
                d.TaskOwlCap = Math.Clamp(d.TaskOwlCap, 1, 6);
                Data = d;
            }
            catch { /* 坏文件 → 默认值 */ }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Data, JsonOpt));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch { /* 写失败不打扰用户；下次改设置再试 */ }
        }
    }
}
