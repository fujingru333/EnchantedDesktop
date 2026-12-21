using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace EnchantedDesktop.Owl.Views
{
    /// <summary>
    /// 导入词书窗口：书名 + 词库文件（words.txt 竖线格式 / words.csv 两栏，支持拖放）→
    /// 解析预览 → 拷成 wordbooks\书名\words.txt 并启用。可见中文一律在构造函数里用 C# 赋值
    /// ——本机 XAML 编译管线会把 XAML 里的中文字符串编成乱码（Title 实测 U+9167 U+7AF3），
    /// C# 字符串则正常。
    /// </summary>
    public partial class ImportWindow : Window
    {
        private string? _srcPath;

        public ImportWindow()
        {
            InitializeComponent();
            Title = "导入词书";
            HeadText.Text = "导入词书";
            HintText.Text = "支持 words.txt（单词|音标|释义|例句，竖线分隔）或 words.csv（两栏：单词,释义）。" +
                "把文件拖进本窗口，或点下面的按钮选择。导入完成后立即启用为当前词书，" +
                "学习进度按词全局共享，不受换书影响。";
            NameLabel.Text = "书名：";
            PickBtn.Content = "选择文件…";
            ImportBtn.Content = "导入并启用";
            CancelBtn.Content = "取消";
            Loaded += (_, _) => BookNameBox.Focus();
        }

        private void PickBtn_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "词库文件 (*.txt;*.csv)|*.txt;*.csv|所有文件 (*.*)|*.*",
                CheckFileExists = true,
            };
            if (dlg.ShowDialog(this) == true) SetSource(dlg.FileName);
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                SetSource(files[0]);
        }

        private void SetSource(string path)
        {
            _srcPath = path;
            FileText.Text = path;
            if (BookNameBox.Text.Trim().Length == 0)
                BookNameBox.Text = Path.GetFileNameWithoutExtension(path);
            ShowPreview(path);
        }

        private void ShowPreview(string path)
        {
            var words = WordDeck.ParseBookFile(path);
            if (words.Count == 0)
            {
                PreviewHead.Text = "这个文件解析不出词条——检查一下格式：单词|音标|释义|例句";
                PreviewList.ItemsSource = null;
                return;
            }
            PreviewHead.Text = $"解析到 {words.Count} 个词（重复词只留第一条），预览前几条：";
            PreviewList.ItemsSource = words.Take(8)
                .Select(w => $"{w.Word}　{w.Phonetic}　{Trunc(w.Definition)}").ToList();
        }

        private static string Trunc(string s)
        {
            s = s.Trim();
            return s.Length > 26 ? s.Substring(0, 26) + "…" : s;
        }

        private void ImportBtn_Click(object sender, RoutedEventArgs e)
        {
            var name = BookNameBox.Text.Trim();
            if (name.Length == 0) { StatusText.Text = "先给词书起个名字。"; return; }
            if (!WordDeck.ValidBookName(name))
            {
                StatusText.Text = "书名里不能有 \\ / : * ? \" < > | 这类字符，也不能超过 40 个字。";
                return;
            }
            if (_srcPath == null) { StatusText.Text = "先选一个词库文件。"; return; }

            var deck = WordDeck.Shared;
            if (Directory.Exists(Path.Combine(deck.BooksDirPath, name)))
            {
                var r = MessageBox.Show(this, $"词书「{name}」已经存在，覆盖它的词表？\n学习进度不会丢。",
                    "导入词书", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r != MessageBoxResult.Yes) return;
            }
            if (!deck.ImportBook(name, _srcPath, overwrite: true))
            {
                StatusText.Text = "导入失败：文件读不出来，或写不进词库目录。";
                return;
            }
            deck.SetActiveBook(name);
            TrayIcon.Log("ImportWindow: 词书「" + name + "」导入完成并启用");
            Close();
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e) => Close();
    }
}
