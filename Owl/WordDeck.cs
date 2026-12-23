using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace EnchantedDesktop.Owl
{
    /// <summary>一条待送单词。音标/例句允许为空——卡片按空缺隐藏对应行。</summary>
    public sealed record WordEntry(string Word, string Phonetic, string Definition, string Example);

    /// <summary>一个词的学习档案（与词条内容分离，存 SQLite）。</summary>
    /// State: seen=展示过未评价 learning=学习中(有到期时间) known=已毕业
    public sealed record WordProgress(string State, DateTime Due, int Reviews, double IntervalMin);

    /// <summary>一本词书 = wordbooks\书名\words.txt，只是"词单"；学习进度全局按词共享，换书不丢。
    /// Touched=已学（此书词单里有进度记录的词：学习中/看过/已会都算），Known=已毕业，Due=此刻到期。</summary>
    public sealed record BookInfo(string Name, int Total, int Touched, int Known, int Due);

    /// <summary>
    /// 词库 + 学习进度（阶段 1.5b：记录全部落 SQLite，词库资源保持文件格式）。
    /// 数据目录 = %LOCALAPPDATA%\EnchantedDesktop；旧版放在 exe 旁的词库/进度文件首启动自动搬入。
    /// 学习记录存 learning.db（winsqlite3.dll，系统自带零依赖）：WordProgress 表 = 逐词档案，
    /// ReviewHistory 表 = 每次评价一条（只追加，后续统计的原料）；旧 progress.txt 空表时一次性导入后改名留底。
    /// 词书：数据目录 wordbooks\书名\words.txt（内置 雅思/四级/六级/考研 随程序发布到 exe 旁
    /// wordbooks\，首启播种进数据目录），活跃书名存 wordbook.txt，托盘菜单切换；
    /// 单文件兜底：数据目录 words.txt（单词|音标|释义|例句，#注释）/ words.csv（雅思两栏，
    /// RFC4180：引号字段可含逗号/换行，释义大量跨行，绝不能按行读）；全都没有则播种 words.txt。
    /// 抽词优先级：到期 learning（最早到期）→ 到期 seen → 从未见过的新词；全无 = 送完了。
    /// 评价→间隔：记住了=梯子进一级（1d→3d→7d→21d→60d，走完毕业 known）；
    /// 模糊=10min（梯子位保留）；不认识=5min 且梯子归零；跳过/看一眼关卡=到期推后 30min，状态不动。
    /// 所有公开方法不抛异常；写失败置 SaveFailed（卡片角标/托盘日志提示），成功后自动清零。
    /// </summary>
    public sealed class WordDeck
    {
        // 间隔梯子（分钟）。「记住了」逐级走，走完毕业
        private static readonly double[] LadderMin = { 1440, 4320, 10080, 30240, 86400 };
        public static readonly TimeSpan FuzzyDelay = TimeSpan.FromMinutes(10);
        public static readonly TimeSpan UnknownDelay = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan SeenReofferDelay = TimeSpan.FromMinutes(30);
        private const string DueFormat = "yyyy-MM-dd HH:mm";   // 仅旧档导入用

        private readonly string _dir;
        private readonly LearningDb _db;
        private static string ExeDir => AppContext.BaseDirectory;

        /// <summary>最近一次进度写入是否失败（卡片角标/日志用；一次成功写入即清零）。</summary>
        public bool SaveFailed { get; private set; }

        public WordDeck()
        {
            _dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EnchantedDesktop");
            MigrateLegacyFiles();
            EnsureBuiltInBooks();
            _db = new LearningDb();
            if (!_db.Open(Path.Combine(_dir, "learning.db")))
            {
                SaveFailed = true;
                try { EnchantedDesktop.TrayIcon.Log("WordDeck: learning.db 打不开（" + _db.LastError + "），进度不会保存"); }
                catch { }
                return;
            }
            ImportLegacyProgress();
        }

        private string WordsTxtPath => Path.Combine(_dir, "words.txt");
        private string DbPath => Path.Combine(_dir, "learning.db");

        // --- 多词书：数据目录 wordbooks\书名\words.txt；内置四书首启从 exe 旁 wordbooks\ 播种进来 ---
        // 内置四书固定排在词书列表前面，其余（用户导入的）按名称排
        private static readonly string[] PreferredBooks = { "雅思", "四级", "六级", "考研" };
        private string BooksDir => Path.Combine(_dir, "wordbooks");
        private string ActiveBookPath => Path.Combine(_dir, "wordbook.txt");
        private string BookFile(string name) => Path.Combine(BooksDir, name, "words.txt");

        /// <summary>进程级唯一实例：词书枚举/切换（托盘）与抽词（行为）共用一个 learning.db 句柄。</summary>
        public static WordDeck Shared { get; } = new WordDeck();

        /// <summary>词书根目录（托盘"打开词库文件夹"用）。</summary>
        public string BooksDirPath => BooksDir;

        /// <summary>数据目录里是否还有单文件词库（words.txt / words.csv）——老用法兜底是否可用。</summary>
        public bool HasStandaloneFiles => File.Exists(WordsTxtPath) || File.Exists(Path.Combine(_dir, "words.csv"));

        /// <summary>当前词书名（""=单文件兜底模式）。wordbook.txt 里没存或存的书已被删时：
        /// 有单文件词库就尊重老用法，否则默认第一本内置词书。</summary>
        public string ActiveBook
        {
            get
            {
                try
                {
                    if (File.Exists(ActiveBookPath))
                    {
                        var name = File.ReadAllText(ActiveBookPath).Trim();
                        if (name.Length > 0 && File.Exists(BookFile(name))) return name;
                    }
                }
                catch { }
                if (HasStandaloneFiles) return "";
                foreach (var b in Books()) return b.Name;   // Books() 已把内置四书排前
                return "";
            }
        }

        // 切词书：写 wordbook.txt（抽词每次点信封现读，立即生效）；""=退回单文件模式（删掉标记）
        public void SetActiveBook(string name)
        {
            try
            {
                if (name.Length == 0)
                {
                    if (File.Exists(ActiveBookPath)) File.Delete(ActiveBookPath);
                    try { EnchantedDesktop.TrayIcon.Log("WordDeck: 词书切换 → (兜底源)"); } catch { }
                    return;
                }
                if (!File.Exists(BookFile(name))) return;   // 书不存在：保持现状
                File.WriteAllText(ActiveBookPath, name, new UTF8Encoding(false));
                try { EnchantedDesktop.TrayIcon.Log("WordDeck: 词书切换 → " + name); } catch { }
            }
            catch (Exception ex)
            {
                SaveFailed = true;
                try { EnchantedDesktop.TrayIcon.Log("WordDeck: 词书切换失败 " + ex.Message); } catch { }
            }
        }

        // 词书列表（托盘菜单/统计用）：已学/已会/到期取全局进度表——书只是词单，进度按词共享
        public List<BookInfo> Books()
        {
            var result = new List<BookInfo>();
            try
            {
                var prog = LoadProgress();
                var now = DateTime.Now;
                foreach (var dir in Directory.EnumerateDirectories(BooksDir))
                {
                    var file = Path.Combine(dir, "words.txt");
                    if (!File.Exists(file)) continue;
                    var words = ParseBookFile(file);
                    int touched = 0, known = 0, due = 0;
                    foreach (var w in words)
                    {
                        if (!prog.TryGetValue(w.Word, out var p)) continue;
                        touched++;   // 有进度记录 = 学过（学习中/看过/已会都算）
                        if (p.State == "known") known++;
                        else if (p.Due <= now) due++;
                    }
                    result.Add(new BookInfo(Path.GetFileName(dir), words.Count, touched, known, due));
                }
            }
            catch { /* 枚举失败按无词书：单文件兜底链还在 */ }
            int Rank(BookInfo b) { var i = Array.IndexOf(PreferredBooks, b.Name); return i >= 0 ? i : PreferredBooks.Length; }
            result.Sort((a, b) =>
            {
                int ra = Rank(a), rb = Rank(b);
                return ra != rb ? ra - rb : string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            });
            return result;
        }

        // 导入词书：把外部词库文件拷成 wordbooks\书名\words.txt（.csv/.txt 各按格式解析，5 栏原样保留）。
        // 同名书已存在时按 overwrite 决定（调用方先向用户确认）；成功后调用方 SetActiveBook 直接着用
        public bool ImportBook(string name, string srcPath, bool overwrite)
        {
            try
            {
                if (!ValidBookName(name) || !File.Exists(srcPath)) return false;
                var dst = BookFile(name);
                if (File.Exists(dst) && !overwrite) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(srcPath, dst, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                try { EnchantedDesktop.TrayIcon.Log("WordDeck: 词书导入失败 " + ex.Message); } catch { }
                return false;
            }
        }

        // 书名要当目录名用：拦 Windows 非法字符与路径逃逸
        public static bool ValidBookName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 40) return false;
            if (name == "." || name == "..") return false;
            foreach (var c in name)
                if (c < 32 || Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0) return false;
            return true;
        }

        // 内置四书受保护：删了也会在下次启动被 EnsureBuiltInBooks 播种回来，不提供删除
        public static bool IsBuiltInBook(string name) => Array.IndexOf(PreferredBooks, name) >= 0;

        // 删除自导入词书（整目录）。正在使用则先记住，删完切回兜底源（自带词库优先，否则第一本内置书）
        public bool DeleteBook(string name)
        {
            if (!ValidBookName(name) || IsBuiltInBook(name)) return false;
            string dir = Path.Combine(BooksDir, name);
            if (!Directory.Exists(dir)) return false;
            string wasActive = ActiveBook;
            try
            {
                Directory.Delete(dir, recursive: true);
                EnchantedDesktop.TrayIcon.Log("WordDeck: 词书删除 → " + name);
                if (wasActive == name) SetActiveBook("");   // 兜底：删的是当前书，切回
                return true;
            }
            catch (Exception ex)
            {
                try { EnchantedDesktop.TrayIcon.Log("WordDeck: 词书删除失败 " + name + " " + ex.Message); } catch { }
                return false;
            }
        }


        // 按扩展名解析词库文件：.csv 走 RFC4180 两栏解析，其余按 words.txt 竖线格式
        // （导入窗口预览 / 导入后的 Books 统计 / 抽词统一走这里）
        public static List<WordEntry> ParseBookFile(string path)
        {
            try
            {
                var text = ReadTextAuto(path);
                return path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? ParseCsv(text) : ParseTxt(text);
            }
            catch { return new List<WordEntry>(); }
        }

        // exe 旁 wordbooks\*\words.txt（随程序发布的内置词书）播种进数据目录：
        // 同名书不存在或源文件更新（版本升级）就拷贝覆盖——用户进度在 learning.db，不受影响
        private void EnsureBuiltInBooks()
        {
            try
            {
                var srcRoot = Path.Combine(ExeDir, "wordbooks");
                if (!Directory.Exists(srcRoot)) return;
                foreach (var src in Directory.EnumerateFiles(srcRoot, "words.txt", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileName(Path.GetDirectoryName(src)!);
                    if (!ValidBookName(name)) continue;
                    var dst = BookFile(name);
                    if (File.Exists(dst) && File.GetLastWriteTimeUtc(src) <= File.GetLastWriteTimeUtc(dst)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.Copy(src, dst, overwrite: true);
                }
            }
            catch (Exception ex)
            {
                try { EnchantedDesktop.TrayIcon.Log("WordDeck: 内置词书播种失败 " + ex.Message); } catch { }
            }
        }

        // 读侧路径：数据目录优先，旧 exe 旁文件兜底（搬迁失败时仍可读）；写/播种一律走数据目录
        private string ReadablePath(string name)
        {
            var inData = Path.Combine(_dir, name);
            if (File.Exists(inData)) return inData;
            var legacy = Path.Combine(ExeDir, name);
            return File.Exists(legacy) ? legacy : inData;
        }

        // 老版本数据在 exe 旁：搬进用户数据目录（同名不覆盖；搬不动留原地，读侧兜底）
        private void MigrateLegacyFiles()
        {
            try
            {
                Directory.CreateDirectory(_dir);
                foreach (var name in new[] { "words.txt", "words.csv", "progress.txt" })
                {
                    var legacy = Path.Combine(ExeDir, name);
                    var target = Path.Combine(_dir, name);
                    if (File.Exists(legacy) && !File.Exists(target))
                        File.Move(legacy, target);
                }
            }
            catch (Exception ex)
            {
                SaveFailed = true;
                try { EnchantedDesktop.TrayIcon.Log("WordDeck: 旧数据搬迁失败 " + ex.Message); } catch { }
            }
        }

        // 旧 progress.txt（v1/v2 文本档）→ SQLite 一次性导入：仅当进度表还是空的才动手，
        // 导完把 txt 改名留底（失败也无碍，表非空后不会再导第二遍）
        private void ImportLegacyProgress()
        {
            long rows = 0;
            _db.Query("SELECT COUNT(*) FROM WordProgress", stmt => rows = LearningDb.ColInt(stmt, 0));   // 取列值：COUNT 结果是"一行一列"
            if (rows > 0) return;
            foreach (var path in new[] { Path.Combine(_dir, "progress.txt"), Path.Combine(ExeDir, "progress.txt") })
            {
                if (!File.Exists(path)) continue;
                var legacy = ParseLegacyProgress(ReadTextAuto(path));
                foreach (var kv in legacy) SaveWord(kv.Key, kv.Value, history: null);
                try { File.Move(path, path + ".imported"); } catch { }
                if (legacy.Count > 0)
                    try { EnchantedDesktop.TrayIcon.Log($"WordDeck: 旧进度 {legacy.Count} 条已导入 learning.db"); } catch { }
                break;
            }
        }

        // 抽下一封"信"：到期 learning（最早到期）→ 到期 seen → 第一个新词；null = 送完了
        public WordEntry? Next() => Next(int.MaxValue);

        /// <summary>newBudget = 今天还能送的新词数（0 = 新词全部拦下，只送到期复习）。</summary>
        public WordEntry? Next(int newBudget)
        {
            var words = LoadWords();
            var prog = LoadProgress();
            var now = DateTime.Now;

            WordEntry? due = null; var dueTime = DateTime.MaxValue;
            WordEntry? dueSeen = null; var seenTime = DateTime.MaxValue;
            WordEntry? firstNew = null;
            foreach (var w in words)
            {
                if (!prog.TryGetValue(w.Word, out var p)) { if (firstNew == null) firstNew = w; continue; }
                if (p.Due > now) continue;
                if (p.State == "learning") { if (p.Due < dueTime) { due = w; dueTime = p.Due; } }
                else if (p.State == "seen") { if (p.Due < seenTime) { dueSeen = w; seenTime = p.Due; } }
            }
            return due ?? dueSeen ?? (newBudget > 0 ? firstNew : null);
        }

        /// <summary>今天已送出的新词数（first_seen_ticks 落在今天 0 点之后的行数；导入的旧档为 0 不计）。</summary>
        public int DailyNewCount()
        {
            if (!_db.Ok) return 0;
            long count = 0;
            _db.Query("SELECT COUNT(*) FROM WordProgress WHERE first_seen_ticks >= ?",
                stmt => count = LearningDb.ColInt(stmt, 0), DateTime.Today.Ticks);
            return (int)count;
        }

        // 「记住了」：间隔梯子进一级；走完毕业 known（不再投递）
        public void Remembered(string word)
        {
            var cur = GetProgress(word);
            double next = 0;
            bool graduated = true;
            foreach (var step in LadderMin)
            {
                if (step > cur.IntervalMin) { next = step; graduated = false; break; }
            }
            SaveWord(word, graduated
                ? new WordProgress("known", DateTime.MaxValue, cur.Reviews + 1, cur.IntervalMin)
                : new WordProgress("learning", DateTime.Now.AddMinutes(next), cur.Reviews + 1, next),
                "remembered");
        }

        // 「有点模糊」：10 分钟后再来（梯子位保留，下次"记住了"继续往上走）
        public void Fuzzy(string word) => SetLearning(word, FuzzyDelay, keepLadder: true, "fuzzy");

        // 「不认识」：5 分钟后再来，梯子归零（下次"记住了"从 1 天起步）
        public void Unknown(string word) => SetLearning(word, UnknownDelay, keepLadder: false, "unknown");

        private void SetLearning(string word, TimeSpan delay, bool keepLadder, string history)
        {
            var cur = GetProgress(word);
            SaveWord(word, new WordProgress("learning", DateTime.Now + delay, cur.Reviews + 1,
                keepLadder ? cur.IntervalMin : 0), history);
        }

        // 「先跳过」/ 点卡片本体没评价就关：不动状态与梯子，只把到期推后 30 分钟（毕业词纯 no-op）
        public void Skipped(string word) => TouchSeen(word, "skip");
        public void MarkSeen(string word) => TouchSeen(word, "seen");

        private void TouchSeen(string word, string history)
        {
            var prog = LoadProgress();   // 这里必须知道"行是否存在"，故整表取（表很小）
            if (prog.TryGetValue(word, out var p))
            {
                if (p.State == "known") return;
                SaveWord(word, p with { Due = DateTime.Now + SeenReofferDelay }, history);
            }
            else
            {
                SaveWord(word, new WordProgress("seen", DateTime.Now + SeenReofferDelay, 0, 0), history);
            }
        }

        // 词库规模（卡面脚注/统计用）：总数 = 去重词条；毕业数；当前到期数
        public (int Total, int Known, int DueNow) Counts()
        {
            var words = LoadWords();
            var prog = LoadProgress();
            var now = DateTime.Now;
            int known = 0, dueNow = 0;
            foreach (var w in words)
            {
                if (!prog.TryGetValue(w.Word, out var p)) continue;
                if (p.State == "known") known++;
                else if (p.Due <= now) dueNow++;
            }
            return (words.Count, known, dueNow);
        }

        // --- 学习记录（SQLite） ---

        private Dictionary<string, WordProgress> LoadProgress()
        {
            var map = new Dictionary<string, WordProgress>(StringComparer.Ordinal);
            if (!_db.Ok) return map;
            _db.Query("SELECT word, state, due_ticks, reviews, interval_min FROM WordProgress", stmt =>
            {
                var word = LearningDb.ColText(stmt, 0);
                if (word.Length == 0) return;
                var state = LearningDb.ColText(stmt, 1);
                var ticks = LearningDb.ColInt(stmt, 2);
                var due = ticks > 0 ? new DateTime(ticks)
                        : state == "known" ? DateTime.MaxValue : DateTime.MinValue;
                map[word] = new WordProgress(state, due, (int)LearningDb.ColInt(stmt, 3), LearningDb.ColInt(stmt, 4));
            });
            return map;
        }

        private WordProgress GetProgress(string word)
        {
            WordProgress? found = null;
            if (_db.Ok)
                _db.Query("SELECT state, due_ticks, reviews, interval_min FROM WordProgress WHERE word = ?", stmt =>
                {
                    var state = LearningDb.ColText(stmt, 0);
                    var ticks = LearningDb.ColInt(stmt, 1);
                    var due = ticks > 0 ? new DateTime(ticks)
                            : state == "known" ? DateTime.MaxValue : DateTime.MinValue;
                    found = new WordProgress(state, due, (int)LearningDb.ColInt(stmt, 2), LearningDb.ColInt(stmt, 3));
                }, word);
            return found ?? new WordProgress("learning", DateTime.MinValue, 0, 0);
        }

        // 进度落库：UPSERT 进度行；history 非 null 时追加一条复习历史（只追加不修改，统计的原料）。
        // 任一步失败置 SaveFailed（托盘日志），一次成功写入即清零。
        private void SaveWord(string word, WordProgress p, string? history)
        {
            if (!_db.Ok) { SaveFailed = true; return; }
            long dueTicks = p.State == "known" || p.Due >= DateTime.MaxValue ? 0 : p.Due.Ticks;
            long nowTicks = DateTime.Now.Ticks;
            // first_seen_ticks 只在首次插入时生效（ON CONFLICT 不更新它）＝"今天开始学这个词"的记账
            bool ok = _db.Run(
                "INSERT INTO WordProgress(word, state, due_ticks, reviews, interval_min, updated_ticks, first_seen_ticks) " +
                "VALUES(?, ?, ?, ?, ?, ?, ?) " +
                "ON CONFLICT(word) DO UPDATE SET state = excluded.state, due_ticks = excluded.due_ticks, " +
                " reviews = excluded.reviews, interval_min = excluded.interval_min, updated_ticks = excluded.updated_ticks",
                word, p.State, dueTicks, p.Reviews, (long)p.IntervalMin, nowTicks, nowTicks);
            if (ok && history != null)
                ok = _db.Run(
                    "INSERT INTO ReviewHistory(word, result, reviewed_ticks, next_due_ticks, interval_min) " +
                    "VALUES(?, ?, ?, ?, ?)",
                    word, history, nowTicks, dueTicks, (long)p.IntervalMin);
            if (ok) { SaveFailed = false; return; }
            SaveFailed = true;
            try { EnchantedDesktop.TrayIcon.Log("WordDeck: 进度写入失败 " + _db.LastError); } catch { }
        }

        // --- 词库载入（双格式 + 播种；词库资源保持文件格式，进 SQLite 的只有学习记录） ---

        private List<WordEntry> LoadWords()
        {
            try
            {
                // 1) 当前词书（托盘菜单可切换，内置四书首启已播种；每次点信封现读，改完即生效）
                var book = ActiveBook;
                if (book.Length > 0)
                {
                    var list = ParseBookFile(BookFile(book));
                    if (list.Count > 0) return list;
                }
                // 2) 单文件兜底：数据目录优先，旧 exe 旁文件仍可读（老用法：手改 words.txt / words.csv）
                var txt = ReadablePath("words.txt");
                if (File.Exists(txt))
                {
                    var list = ParseTxt(ReadTextAuto(txt));
                    if (list.Count > 0) return list;
                }
                var csv = ReadablePath("words.csv");
                if (File.Exists(csv))
                {
                    var list = ParseCsv(ReadTextAuto(csv));
                    if (list.Count > 0) return list;
                }
                // 两个文件都没有（或都读不出词）：在数据目录播种 words.txt，让用户由此发现词库可编辑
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

        // 文本统一按 UTF-8 读；严格解码失败（GBK/GB2312 老导出）退 GB18030
        private static string ReadTextAuto(string path)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var bytes = File.ReadAllBytes(path);
            try { return new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(936).GetString(bytes); }
        }

        // --- 旧 progress.txt 文本档解析（仅导入用；表非空后不再触碰） ---

        private static Dictionary<string, WordProgress> ParseLegacyProgress(string text)
        {
            var map = new Dictionary<string, WordProgress>(StringComparer.Ordinal);
            try
            {
                foreach (var raw in text.Split('\n'))
                {
                    var line = raw.Trim().TrimEnd('\r');
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    var f = line.Split('|');
                    var word = f.Length > 0 ? f[0].Trim() : "";
                    if (word.Length == 0) continue;

                    string state;
                    var due = DateTime.MinValue;
                    int reviews = 0;
                    double interval = 0;
                    if (f.Length >= 5)
                    {
                        // v2：单词|状态|到期|已复习次数|上次间隔分钟
                        state = f[1].Trim() switch { "known" => "known", "seen" => "seen", _ => "learning" };
                        if (!DateTime.TryParseExact(f[2].Trim(), DueFormat, CultureInfo.InvariantCulture,
                                DateTimeStyles.None, out due)) due = DateTime.MinValue;
                        int.TryParse(f[3].Trim(), out reviews);
                        double.TryParse(f[4].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out interval);
                    }
                    else
                    {
                        // v1 兼容：单词|状态[|到期]，review→learning
                        state = f.Length > 1 && f[1].Trim() == "known" ? "known" : "learning";
                        if (f.Length > 2) DateTime.TryParseExact(f[2].Trim(), DueFormat, CultureInfo.InvariantCulture,
                                DateTimeStyles.None, out due);
                    }
                    if (state == "known") due = DateTime.MaxValue;   // 毕业词永不"到期"
                    map[word] = new WordProgress(state, due, reviews, interval);
                }
            }
            catch { /* 旧档坏了按无进度算 */ }
            return map;
        }
    }
}
