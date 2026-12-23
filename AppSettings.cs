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
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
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
