using System;
using System.Globalization;
using System.IO;

namespace EnchantedDesktop
{
    /// <summary>
    /// 用户设置：settings.json 存数据目录（%LOCALAPPDATA%\EnchantedDesktop\，与词书/学习库同址）。
    /// 字段只有一两个，读写都手写 JSON——不引 NuGet；坏文件静默用默认值，下次保存即覆盖修复。
    /// 显式静态构造函数确保首次用到设置时必然已读盘（beforefieldinit 懒初始化陷阱见 WordDeck 教训）。
    /// </summary>
    public static class AppSettings
    {
        /// <summary>信纸卡整体不透明度（0.2~1.0；调低防挡桌面/防偷看）。</summary>
        public static double LetterOpacity { get; set; } = 1.0;

        static AppSettings() => Load();

        private static string FilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EnchantedDesktop", "settings.json");

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var text = File.ReadAllText(FilePath);
                int k = text.IndexOf("\"letterOpacity\"");
                if (k < 0) return;
                int colon = text.IndexOf(':', k);
                int end = text.IndexOfAny(new[] { ',', '}' }, colon);
                if (colon < 0 || end < 0) return;
                if (double.TryParse(text.Substring(colon + 1, end - colon - 1), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var v) && v >= 0.2 && v <= 1.0)
                    LetterOpacity = v;
            }
            catch { /* 坏文件 → 默认值 */ }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath,
                    "{\"letterOpacity\":" + LetterOpacity.ToString("0.##", CultureInfo.InvariantCulture) + "}");
            }
            catch { /* 写失败不打扰用户；下次改设置再试 */ }
        }
    }
}
