using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace EnchantedDesktop.Owl
{
    /// <summary>一条待送单词。音标/例句允许为空——卡片按空缺隐藏对应行。</summary>
    public sealed record WordEntry(string Word, string Phonetic, string Definition, string Example);

    /// <summary>
    /// 词库 + 学习进度（阶段一：单只猫头鹰闭环）。
    /// 词库双格式，exe 旁任选其一（words.txt 优先，其次 words.csv，都没有则播种 words.txt）：
    ///   words.txt —— 每行一条：单词|音标|释义|例句（# 注释、空行跳过，栏可留空）
    ///   words.csv —— 雅思词表两栏：单词,释义（RFC4180：引号字段可含逗号/换行，"" 转义引号；
    ///                本文件的释义大量跨行，绝不能按行读）
    /// 进度 progress.txt（exe 旁）：单词|状态|到期（known=已认识；review=到期再送，yyyy-MM-dd HH:mm）。
    /// 没记录的词 = 新词。每次点信封都现读两个文件（和信纸时代的 letter.txt 同款：改完即生效），
    /// 抽词规则：到期复习词（最早到期优先）→ 否则文件顺序第一个新词 → 全无 = 送完了。
    /// 所有公开方法不抛异常（磁盘坏了表现为"无词可送"，不该拦住送信）。
    /// </summary>
    public sealed class WordDeck
    {
        public static readonly TimeSpan ReviewDelay = TimeSpan.FromMinutes(15);   // 「继续复习」的下次投递间隔
        private const string DueFormat = "yyyy-MM-dd HH:mm";

        private readonly string _dir;
        public WordDeck(string dir) => _dir = dir;

        private string WordsTxtPath => Path.Combine(_dir, "words.txt");
        private string WordsCsvPath => Path.Combine(_dir, "words.csv");
        private string ProgressPath => Path.Combine(_dir, "progress.txt");

        // 抽下一封"信"：到期复习词优先，其次第一个新词；null = 词库送完且无到期复习
        public WordEntry? Next()
        {
            var words = LoadWords();
            var prog = LoadProgress();
            var now = DateTime.Now;

            WordEntry? due = null;
            var dueTime = DateTime.MaxValue;
            WordEntry? firstNew = null;
            foreach (var w in words)
            {
                if (prog.TryGetValue(w.Word, out var p))
                {
                    if (p.State == "review" && p.Due <= now && p.Due < dueTime) { due = w; dueTime = p.Due; }
                }
                else if (firstNew == null) firstNew = w;   // 文件顺序第一个没学过的
            }
            return due ?? firstNew;
        }

        public void MarkKnown(string word)
        {
            try
            {
                var prog = LoadProgress();
                prog[word] = ("known", DateTime.MinValue);
                SaveProgress(prog);
            }
            catch { /* 写不进去就算了，下次再记 */ }
        }

        public void ScheduleReview(string word, TimeSpan? delay = null)
        {
            try
            {
                var prog = LoadProgress();
                prog[word] = ("review", DateTime.Now + (delay ?? ReviewDelay));
                SaveProgress(prog);
            }
            catch { /* 同上 */ }
        }

        // 词库规模（托盘/统计用）：总数按去重后的词条；已认识按进度文件
        public (int Total, int Known) Counts()
        {
            int known = 0;
            foreach (var p in LoadProgress().Values)
                if (p.State == "known") known++;
            return (LoadWords().Count, known);
        }

        // --- 词库载入（双格式 + 播种） ---

        private List<WordEntry> LoadWords()
        {
            try
            {
                if (File.Exists(WordsTxtPath))
                {
                    var list = ParseTxt(ReadTextAuto(WordsTxtPath));
                    if (list.Count > 0) return list;
                }
                if (File.Exists(WordsCsvPath))
                {
                    var list = ParseCsv(ReadTextAuto(WordsCsvPath));
                    if (list.Count > 0) return list;
                }
                // 两个文件都没有（或都读不出词）：播种 words.txt，让用户由此发现词库可编辑
                File.WriteAllText(WordsTxtPath, SeedWordsTxt, new UTF8Encoding(false));
                return ParseTxt(SeedWordsTxt);
            }
            catch
            {
                return new List<WordEntry>();   // 磁盘不可读等极端情况：表现为"无词可送"
            }
        }

        private const string SeedWordsTxt =
            "# 猫头鹰词库：一行一个词——单词|音标|释义|例句（栏可留空，# 开头的行是注释）\n" +
            "# 改完或加完词，点猫头鹰嘴里的信封即可生效，无需重启。\n" +
            "owl|/aʊl/|n. 猫头鹰|The owl dropped a cream envelope on my desk.\n" +
            "envelope|/ˈenvələʊp/|n. 信封|Nobody answered, yet more envelopes kept arriving.\n" +
            "perch|/pɜːtʃ/|n. 栖枝；v. 栖息|The owl chose the taskbar as its perch.\n" +
            "deliver|/dɪˈlɪvə(r)/|v. 投递；送交|Every letter is delivered by owl post.\n" +
            "scroll|/skrəʊl/|n. 卷轴；v. 滚动|Harry unrolled the scroll under the candlelight.";

        // words.txt：单词|音标|释义|例句；重复词条只留第一条
        private static List<WordEntry> ParseTxt(string text)
        {
            var list = new List<WordEntry>();
            var seen = new HashSet<string>();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim().TrimEnd('\r');
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var f = line.Split('|');
                var word = f[0].Trim();
                if (word.Length == 0 || !seen.Add(word)) continue;
                list.Add(new WordEntry(word,
                    f.Length > 1 ? f[1].Trim() : "",
                    f.Length > 2 ? f[2].Trim() : "",
                    f.Length > 3 ? f[3].Trim() : ""));
            }
            return list;
        }

        // words.csv（雅思词表）：两栏 单词,释义。释义大量带引号且跨行——必须按字符状态机解析（勿按行读）；
        // 无释义的词条不成卡片（光秃秃一个词学不到东西）；重复词条只留第一条
        private static List<WordEntry> ParseCsv(string text)
        {
            var list = new List<WordEntry>();
            var seen = new HashSet<string>();
            foreach (var fields in SplitCsvRecords(text))
            {
                if (fields.Count == 0) continue;
                var word = fields[0].Trim();
                if (word.Length == 0 || !seen.Add(word)) continue;
                var def = fields.Count > 1 ? fields[1].Trim() : "";
                if (def.Length == 0) continue;
                list.Add(new WordEntry(word, "", def, ""));
            }
            return list;
        }

        // RFC4180 状态机：引号内逗号/换行都是字段内容，"" 是转义引号；容忍字段中间才出现的引号
        private static IEnumerable<List<string>> SplitCsvRecords(string text)
        {
            var field = new StringBuilder();
            var row = new List<string>();
            bool inQuotes = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                        else inQuotes = false;   // 闭引号：其后若同行还有字符也并进本字段
                    }
                    else field.Append(c);
                }
                else if (c == '"') inQuotes = true;
                else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    row.Add(field.ToString()); field.Clear();
                    yield return row;
                    row = new List<string>();
                }
                else field.Append(c);
            }
            if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); yield return row; }
        }

        // 词库文件统一按 UTF-8 读；严格解码失败（GBK/GB2312 老导出）退 GB18030
        private static string ReadTextAuto(string path)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var bytes = File.ReadAllBytes(path);
            try { return new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(936).GetString(bytes); }
        }

        // --- 学习进度（exe 旁 progress.txt，一查一改一写，文件很小） ---

        private Dictionary<string, (string State, DateTime Due)> LoadProgress()
        {
            var map = new Dictionary<string, (string State, DateTime Due)>(StringComparer.Ordinal);
            try
            {
                if (!File.Exists(ProgressPath)) return map;
                foreach (var raw in File.ReadAllLines(ProgressPath))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    var f = line.Split('|');
                    var word = f.Length > 0 ? f[0].Trim() : "";
                    if (word.Length == 0) continue;
                    var state = f.Length > 1 && f[1].Trim() == "known" ? "known" : "review";
                    var due = f.Length > 2 && DateTime.TryParseExact(f[2].Trim(), DueFormat,
                                 CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                                ? d : DateTime.MinValue;
                    map[word] = (state, due);
                }
            }
            catch { /* 进度文件坏了按无进度算，别拦住送信 */ }
            return map;
        }

        private void SaveProgress(Dictionary<string, (string State, DateTime Due)> prog)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 猫头鹰学习进度：单词|状态|到期复习时间（known=已认识；review=到期再送）");
            sb.AppendLine("# 猫头鹰自动维护；手动改完点一次信封即生效。");
            foreach (var kv in prog)
            {
                var due = kv.Value.State == "review" && kv.Value.Due > DateTime.MinValue
                            ? kv.Value.Due.ToString(DueFormat, CultureInfo.InvariantCulture) : "";
                sb.Append(kv.Key).Append('|').Append(kv.Value.State).Append('|').AppendLine(due);
            }
            File.WriteAllText(ProgressPath, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
