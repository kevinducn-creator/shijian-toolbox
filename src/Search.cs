using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

namespace Shijian
{
    internal class SearchHit
    {
        public string Path,
            At,
            Text;
    }

    internal class SearchReport
    {
        public readonly List<SearchHit> Hits = new List<SearchHit>();
        public readonly List<string> Issues = new List<string>();
        public int Files,
            Skipped,
            Links;
        public bool Truncated;
    }

    internal static class LocalSearch
    {
        static readonly HashSet<string> TextTypes = new HashSet<string>(
            ".txt .md .csv .tsv .log .srt .vtt .json .xml .yaml .yml .ini .html .css .js .ts .py .cs .sql .ps1".Split(
                ' '
            ),
            StringComparer.OrdinalIgnoreCase
        );
        const int MaxText = 8 * 1024 * 1024,
            MaxXml = 24 * 1024 * 1024;

        public static string Decode(byte[] bytes)
        {
            Encoding codec;
            int skip = 0;
            if (bytes.Length >= 4 && bytes[0] == 255 && bytes[1] == 254 && bytes[2] == 0 && bytes[3] == 0)
            {
                codec = Encoding.UTF32;
                skip = 4;
            }
            else if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 254 && bytes[3] == 255)
            {
                codec = new UTF32Encoding(true, true, true);
                skip = 4;
            }
            else if (bytes.Length >= 3 && bytes[0] == 239 && bytes[1] == 187 && bytes[2] == 191)
            {
                codec = new UTF8Encoding(false, true);
                skip = 3;
            }
            else if (bytes.Length >= 2 && bytes[0] == 255 && bytes[1] == 254)
            {
                codec = Encoding.Unicode;
                skip = 2;
            }
            else if (bytes.Length >= 2 && bytes[0] == 254 && bytes[1] == 255)
            {
                codec = Encoding.BigEndianUnicode;
                skip = 2;
            }
            else
            {
                if (bytes.Take(4096).Contains((byte)0))
                    throw new InvalidDataException("包含二进制数据或缺少编码标记");
                try
                {
                    return new UTF8Encoding(false, true).GetString(bytes);
                }
                catch (DecoderFallbackException)
                {
                    codec = Encoding.GetEncoding(
                        54936,
                        EncoderFallback.ExceptionFallback,
                        DecoderFallback.ExceptionFallback
                    );
                }
            }
            return codec.GetString(bytes, skip, bytes.Length - skip);
        }

        static void Office(string file, bool slides, Action<string, string> match, CancellationToken token)
        {
            using (var z = ZipFile.OpenRead(file))
            {
                var items = new List<ZipArchiveEntry>();
                var slideFile = new Regex(@"^ppt/slides/slide(\d+)\.xml$");
                if (slides)
                    items = z
                        .Entries.Where(e => slideFile.IsMatch(e.FullName))
                        .OrderBy(e => Int32.Parse(slideFile.Match(e.FullName).Groups[1].Value))
                        .ToList();
                else
                {
                    var e = z.GetEntry("word/document.xml");
                    if (e == null)
                        throw new InvalidDataException("缺少 Word 正文");
                    items.Add(e);
                }
                if (items.Sum(e => e.Length) > MaxXml)
                    throw new IOException("文档正文超过 24 MB");
                foreach (var e in items)
                {
                    token.ThrowIfCancellationRequested();
                    using (var stream = e.Open())
                    using (
                        var xml = XmlReader.Create(
                            stream,
                            new XmlReaderSettings
                            {
                                DtdProcessing = DtdProcessing.Prohibit,
                                XmlResolver = null,
                                MaxCharactersInDocument = MaxXml,
                            }
                        )
                    )
                    {
                        var doc = XDocument.Load(xml);
                        XNamespace ns = slides
                            ? "http://schemas.openxmlformats.org/drawingml/2006/main"
                            : "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                        int para = 0;
                        string slide = slides
                            ? "幻灯片 " + slideFile.Match(e.FullName).Groups[1].Value + " · "
                            : "";
                        foreach (var p in doc.Descendants(ns + "p"))
                        {
                            token.ThrowIfCancellationRequested();
                            para++;
                            var content = String.Concat(
                                p.Descendants()
                                    .Where(n =>
                                        n.Name == ns + "t" || n.Name == ns + "tab" || n.Name == ns + "br"
                                    )
                                    .Select(n => n.Name == ns + "t" ? n.Value : " ")
                            );
                            match(slide + "段 " + para, content);
                        }
                    }
                }
            }
        }

        sealed class Enough : Exception { }

        public static SearchReport Search(
            string folder,
            string query,
            bool contents,
            bool sensitive,
            CancellationToken token,
            IProgress<string> progress
        )
        {
            if (String.IsNullOrWhiteSpace(query))
                throw new ArgumentException("请输入要查找的文字。");
            var report = new SearchReport();
            var mode = sensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            try
            {
                foreach (var path in Duplicates.Walk(folder, report.Issues.Add, () => report.Links++, token))
                {
                    report.Files++;
                    if (report.Files % 50 == 1)
                        progress.Report(
                            "已检查 " + report.Files + " 个文件   ·   " + report.Hits.Count + " 处命中"
                        );
                    Action<string, string> match = (at, line) =>
                    {
                        int i = line.IndexOf(query, mode);
                        if (i < 0)
                            return;
                        int start = Math.Max(0, i - 35),
                            end = Math.Min(line.Length, i + Math.Min(query.Length, 160) + 70);
                        if (report.Hits.Count >= 5000)
                            throw new Enough();
                        report.Hits.Add(
                            new SearchHit
                            {
                                Path = path,
                                At = at,
                                Text =
                                    (start > 0 ? "…" : "")
                                    + line.Substring(start, end - start)
                                    + (end < line.Length ? "…" : ""),
                            }
                        );
                    };
                    match("文件名", Path.GetFileName(path));
                    if (!contents)
                        continue;
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    try
                    {
                        if (ext == ".docx" || ext == ".pptx")
                        {
                            Office(path, ext == ".pptx", match, token);
                            continue;
                        }
                        if (!TextTypes.Contains(ext))
                        {
                            report.Skipped++;
                            continue;
                        }
                        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            if (f.Length > MaxText)
                            {
                                report.Skipped++;
                                continue;
                            }
                            using (var ms = new MemoryStream())
                            {
                                f.CopyTo(ms);
                                using (var r = new StringReader(Decode(ms.ToArray())))
                                {
                                    int n = 0;
                                    string line;
                                    while ((line = r.ReadLine()) != null)
                                    {
                                        token.ThrowIfCancellationRequested();
                                        match("行 " + (++n), line);
                                    }
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Enough)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        report.Issues.Add(path + " · " + ex.Message);
                    }
                }
            }
            catch (Enough)
            {
                report.Truncated = true;
            }
            return report;
        }
    }

    internal class SearchPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            root.Text = files[0];
            query.Focus();
        }

        readonly TextBox root,
            query;
        readonly CheckBox contents,
            sensitive;
        readonly ListView grid;
        readonly Button issues;
        SearchReport report;

        public SearchPage()
            : base(
                "资料找句",
                "只记得一句原话时，在选定文件夹内找出处。支持 TXT、Markdown、日志、代码、DOCX 正文与 PPTX 幻灯片。"
            )
        {
            root = new TextBox { Width = 340 };
            Add(
                UI.Bar(
                    UI.Label("资料目录"),
                    root,
                    UI.Button(
                        "选择…",
                        () =>
                        {
                            var p = UI.PickFolder("选择资料目录");
                            if (p != null)
                                root.Text = p;
                        }
                    )
                )
            );
            query = new TextBox { Width = 245 };
            contents = new CheckBox
            {
                Text = "搜索正文",
                Checked = true,
                AutoSize = true,
                Margin = new Padding(0, 8, 9, 0),
            };
            sensitive = new CheckBox
            {
                Text = "区分大小写",
                AutoSize = true,
                Margin = new Padding(0, 8, 9, 0),
            };
            Add(
                UI.Bar(
                    UI.Label("关键词"),
                    query,
                    contents,
                    sensitive,
                    UI.Button("查找", async () => await Search(), true)
                )
            );
            query.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    await Search();
                }
            };
            grid = UI.Grid("文件", 190, "位置", 100, "命中片段", 440);
            Add(grid, 100);
            issues = UI.Button(
                "查看异常",
                () =>
                {
                    if (report != null)
                        ReportView.Show(this, "读取异常", report.Issues);
                }
            );
            issues.Enabled = false;
            Add(
                UI.Bar(
                    UI.Button(
                        "复制片段",
                        () =>
                        {
                            var h = Selected();
                            if (h != null)
                                Copy(h.Text);
                        }
                    ),
                    UI.Button(
                        "复制完整路径",
                        () =>
                        {
                            var h = Selected();
                            if (h != null)
                                Copy(h.Path);
                        }
                    ),
                    UI.Button("打开所在目录", Open),
                    issues
                )
            );
            grid.DoubleClick += (s, e) => Open();
        }

        SearchHit Selected()
        {
            if (grid.SelectedItems.Count > 0)
                return (SearchHit)grid.SelectedItems[0].Tag;
            State.Text = "请先选择一条结果";
            return null;
        }

        void Open()
        {
            var h = Selected();
            if (h != null)
                UI.OpenFolder(Path.GetDirectoryName(h.Path));
        }

        async Task Search()
        {
            if (Busy)
                return;
            var folder = root.Text.Trim().Trim('"');
            var needle = query.Text;
            if (!Directory.Exists(folder) || String.IsNullOrWhiteSpace(needle))
            {
                State.Text = "请选择存在的目录，并填写关键词";
                return;
            }
            bool deep = contents.Checked,
                matchCase = sensitive.Checked;
            grid.Items.Clear();
            issues.Enabled = false;
            await Run(
                async (t, p) =>
                {
                    report = await Task.Run(() => LocalSearch.Search(folder, needle, deep, matchCase, t, p), t);
                    grid.BeginUpdate();
                    try
                    {
                        foreach (var h in report.Hits)
                            UI.AddRow(grid, h, Path.GetFileName(h.Path), h.At, h.Text);
                    }
                    finally
                    {
                        grid.EndUpdate();
                    }
                    issues.Enabled = report.Issues.Count > 0;
                    return "已检查 "
                        + report.Files
                        + " 个文件   ·   "
                        + report.Hits.Count
                        + " 处命中   ·   略过正文 "
                        + report.Skipped
                        + "   ·   异常 "
                        + report.Issues.Count
                        + (report.Truncated ? "   ·   达到上限，请缩小范围" : "");
                }
            );
        }
    }
}
