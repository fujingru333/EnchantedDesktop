using System;
using System.IO;
using System.Text.Json;

namespace EnchantedDesktop.Owl
{
    /// <summary>猫头鹰的岗位。Vocab = 背单词信使（白猫头鹰 Owl01 皮肤）；Task = 差事板（埃罗尔 Owl02 皮肤）。
    /// 两类同屏共存：共用落点容量与站位避让，数量上限、生命周期、点鸟行为各自独立。</summary>
    public enum OwlKind { Vocab, Task }

    /// <summary>差事板上的一条任务。State：0=待办 1=办完 2=不办。</summary>
    public sealed class TaskItem
    {
        public long Id { get; set; }
        public string Text { get; set; } = "";
        public int State { get; set; }
        public long CreatedMs { get; set; }
        public long FinishedMs { get; set; }
    }

    /// <summary>
    /// 差事板数据：tasks.json 存数据目录（与 settings.json 同址）。一行一事的清单，
    /// 每条待办派一只埃罗尔叼着便签站到桌面；办完/不办打标记不删行，"清掉已办"才移出文件。
    /// System.Text.Json（.NET 内置，零 NuGet）；坏文件静默回空表，下次保存即覆盖修复。
    /// 显式静态构造函数（beforefieldinit 陷阱，教训同 OwlBehavior/WordDeck）：
    /// 首次用到就必然已读盘，不把加载拖到第一次点菜单。
    /// </summary>
    public sealed class TaskStore
    {
        // 序列化选项必须声明在 SharedField **之前**：SharedField 的初始化器 new() 里就跑 Load()，
        // 若 JsonOpt 排在后面，Load 执行时它还是 null → STJ 落回默认选项（大小写敏感、无命名
        // 策略）→ camelCase 文件的字段全部静默映射失败，只剩一堆默认值任务（2026-12-24 实测踩坑）
        private static readonly JsonSerializerOptions JsonOpt = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            // 反序列化不区分键大小写：app 写的小写键与手工编辑的大写键都能读
            PropertyNameCaseInsensitive = true,
        };

        private static readonly TaskStore SharedField = new();
        public static TaskStore Shared => SharedField;
        static TaskStore() { }   // 显式静态构造：去掉 beforefieldinit 的"懒到底"语义

        private TaskStore() => Load();

        private List<TaskItem> _items = new();
        private long _nextId = 1;

        /// <summary>任何增删改后触发；OwlManager 据此同步桌上的差事鸟。</summary>
        public event Action? Changed;

        public IReadOnlyList<TaskItem> Items => _items;
        public List<TaskItem> Pending() => _items.Where(t => t.State == 0).OrderBy(t => t.Id).ToList();
        public int FinishedCount => _items.Count(t => t.State != 0);

        private static string FilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EnchantedDesktop", "tasks.json");

        /// <summary>记一条待办（自动编号靠 Id）；空串/纯空白不记。返回 null = 没记上。</summary>
        public TaskItem? Add(string text)
        {
            text = text.Trim();
            if (text.Length == 0) return null;
            var t = new TaskItem { Id = _nextId++, Text = text, State = 0, CreatedMs = Environment.TickCount64 };
            _items.Add(t);
            Save();
            Changed?.Invoke();
            return t;
        }

        public void Complete(long id) => SetState(id, 1);
        public void Abandon(long id) => SetState(id, 2);

        /// <summary>已结的差事重新打开成待办（手滑点了"办完"的后悔药）。</summary>
        public void Reopen(long id) => SetState(id, 0);

        private void SetState(long id, int state)
        {
            var t = _items.Find(x => x.Id == id);
            if (t == null || t.State == state) return;
            t.State = state;
            t.FinishedMs = state == 0 ? 0 : Environment.TickCount64;
            Save();
            Changed?.Invoke();
        }

        /// <summary>移除全部已结记录（办完/不办的行）；待办不动。</summary>
        public void ClearFinished()
        {
            if (_items.RemoveAll(t => t.State != 0) == 0) return;
            Save();
            Changed?.Invoke();
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) { EnchantedDesktop.TrayIcon.Log($"tasks load: no file at {FilePath}"); return; }
                var items = JsonSerializer.Deserialize<List<TaskItem>>(File.ReadAllText(FilePath), JsonOpt);
                if (items == null) { EnchantedDesktop.TrayIcon.Log("tasks load: json null"); return; }
                _items = items;
                _nextId = _items.Count > 0 ? _items.Max(t => t.Id) + 1 : 1;
                EnchantedDesktop.TrayIcon.Log("tasks load: " + string.Join(",",
                    _items.Select(t => $"#{t.Id} s{t.State} '{t.Text}'")));
            }
            catch (Exception ex) { EnchantedDesktop.TrayIcon.Log("tasks load FAILED: " + ex.Message); }
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_items, JsonOpt));
                File.Move(tmp, FilePath, overwrite: true);   // tmp + Move 原子替换，断电不留半截 json
            }
            catch { /* 写失败不打扰用户；下次改动再试 */ }
        }
    }
}
