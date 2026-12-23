using System;
using System.Runtime.InteropServices;

namespace EnchantedDesktop.Owl
{
    /// <summary>
    /// 极简 SQLite 封装：P/Invoke 系统自带的 winsqlite3.dll（Windows 10 起随系统分发，
    /// 不引入任何 NuGet 包）。只服务学习进度/复习历史：UTF-16 开库、多语句 Exec、
    /// 参数化 Run、逐行 Query。约定不抛异常：失败返回 false 并留 LastError，
    /// 由上层置 SaveFailed + 托盘日志，绝不能拦住送信。
    /// </summary>
    internal sealed class LearningDb : IDisposable
    {
        private IntPtr _db;
        // 非托管约定：-1 = SQLITE_TRANSIENT，让 sqlite 自己复制绑定字符串
        private static readonly IntPtr SqliteTransient = new(-1);

        public bool Ok => _db != IntPtr.Zero;
        public string LastError { get; private set; } = "";

        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open16", CharSet = CharSet.Unicode)]
        private static extern int Open16(string path, out IntPtr db);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close")]
        private static extern int CloseRaw(IntPtr db);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_exec")]
        private static extern int ExecRaw(IntPtr db, string sql, IntPtr callback, IntPtr arg, IntPtr errmsg);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_errmsg16")]
        private static extern IntPtr ErrMsg16(IntPtr db);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_prepare16_v2", CharSet = CharSet.Unicode)]
        private static extern int Prepare16(IntPtr db, string sql, int bytes, out IntPtr stmt, IntPtr tail);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_step")]
        private static extern int StepRaw(IntPtr stmt);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_finalize")]
        private static extern int Finalize(IntPtr stmt);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_text16")]
        private static extern IntPtr ColumnText16(IntPtr stmt, int index);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_int64")]
        private static extern long ColumnInt64(IntPtr stmt, int index);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_text16", CharSet = CharSet.Unicode)]
        private static extern int BindText16(IntPtr stmt, int index, string value, int bytes, IntPtr destructor);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_int64")]
        private static extern int BindInt64(IntPtr stmt, int index, long value);

        // SQLITE_ROW / SQLITE_DONE
        private const int StepRow = 100;
        private const int StepDone = 101;

        /// <summary>开库 + 建表（全部幂等，重复启动无副作用）。</summary>
        public bool Open(string path)
        {
            Dispose();
            LastError = "";
            if (Open16(path, out _db) != 0)
            {
                LastError = "sqlite3_open16 rc 失败（winsqlite3.dll 缺失？）";
                _db = IntPtr.Zero;
                return false;
            }
            bool ok = Exec(
                "CREATE TABLE IF NOT EXISTS WordProgress(" +
                " word TEXT PRIMARY KEY," +
                " state TEXT NOT NULL," +                   // seen / learning / known
                " due_ticks INTEGER NOT NULL DEFAULT 0," +  // DateTime.Ticks；known 或无到期 = 0
                " reviews INTEGER NOT NULL DEFAULT 0," +
                " interval_min INTEGER NOT NULL DEFAULT 0," +
                " updated_ticks INTEGER NOT NULL DEFAULT 0," +
                " first_seen_ticks INTEGER NOT NULL DEFAULT 0);" +  // 首次入库时刻（每日新词计数用）
                "CREATE TABLE IF NOT EXISTS ReviewHistory(" +
                " id INTEGER PRIMARY KEY AUTOINCREMENT," +
                " word TEXT NOT NULL," +
                " result TEXT NOT NULL," +                  // remembered / fuzzy / unknown / skip / seen
                " reviewed_ticks INTEGER NOT NULL," +
                " next_due_ticks INTEGER NOT NULL," +
                " interval_min INTEGER NOT NULL DEFAULT 0);" +
                "CREATE INDEX IF NOT EXISTS idx_history_word ON ReviewHistory(word);");
            if (!ok) return false;
            // 旧库升级：补 first_seen_ticks 列。ALTER 没有 IF NOT EXISTS，列已存在时报错吞掉即可
            Exec("ALTER TABLE WordProgress ADD COLUMN first_seen_ticks INTEGER NOT NULL DEFAULT 0");
            return true;
        }

        public bool Exec(string sql)
        {
            if (!Ok) { LastError = "库未打开"; return false; }
            if (ExecRaw(_db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0) { LastError = Err(); return false; }
            return true;
        }

        /// <summary>参数化写执行（INSERT/UPDATE/DELETE），args 按序绑 ?：string→text，数值→int64。</summary>
        public bool Run(string sql, params object?[] args)
        {
            if (!Ok) { LastError = "库未打开"; return false; }
            if (Prepare16(_db, sql, -1, out IntPtr stmt, IntPtr.Zero) != 0) { LastError = Err(); return false; }
            try
            {
                if (!BindArgs(stmt, args)) return false;
                int rc = StepRaw(stmt);
                if (rc != StepDone) { LastError = "step rc=" + rc + " " + Err(); return false; }
                return true;
            }
            finally { Finalize(stmt); }
        }

        /// <summary>逐行查询：每命中一行回调一次（回调里用 ColText/ColInt 取列）。</summary>
        public bool Query(string sql, Action<IntPtr> onRow, params object?[] args)
        {
            if (!Ok) { LastError = "库未打开"; return false; }
            if (Prepare16(_db, sql, -1, out IntPtr stmt, IntPtr.Zero) != 0) { LastError = Err(); return false; }
            try
            {
                if (!BindArgs(stmt, args)) return false;
                int rc;
                while ((rc = StepRaw(stmt)) == StepRow) onRow(stmt);
                if (rc != StepDone) { LastError = "step rc=" + rc + " " + Err(); return false; }
                return true;
            }
            finally { Finalize(stmt); }
        }

        private bool BindArgs(IntPtr stmt, object?[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                int rc = args[i] switch
                {
                    string s => BindText16(stmt, i + 1, s, -1, SqliteTransient),
                    long l => BindInt64(stmt, i + 1, l),
                    int n => BindInt64(stmt, i + 1, n),
                    double d => BindInt64(stmt, i + 1, (long)d),
                    _ => BindText16(stmt, i + 1, args[i]?.ToString() ?? "", -1, SqliteTransient),
                };
                if (rc != 0) { LastError = "bind rc=" + rc; return false; }
            }
            return true;
        }

        private string Err()
        {
            IntPtr p = ErrMsg16(_db);
            return p == IntPtr.Zero ? "未知错误" : Marshal.PtrToStringUni(p) ?? "未知错误";
        }

        public static string ColText(IntPtr stmt, int index)
        {
            IntPtr p = ColumnText16(stmt, index);
            return p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(p) ?? "";
        }

        public static long ColInt(IntPtr stmt, int index) => ColumnInt64(stmt, index);

        public void Dispose()
        {
            if (_db != IntPtr.Zero) { CloseRaw(_db); _db = IntPtr.Zero; }
        }
    }
}
