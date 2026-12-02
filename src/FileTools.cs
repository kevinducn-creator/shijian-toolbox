using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal class RenameEntry
    {
        public string Source,
            Name,
            Error;
    }

    internal static class Naming
    {
        static readonly Regex Tokens = new Regex(@"\{(原名|序号|日期|目录)\}");
        public static readonly Regex Reserved = new Regex(
            @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$)(\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );

        public static bool SafeName(string s)
        {
            return !String.IsNullOrWhiteSpace(s)
                && s.Length <= 255
                && s.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                && !s.EndsWith(".")
                && !s.EndsWith(" ")
                && !Reserved.IsMatch(s);
        }

        public static List<RenameEntry> Plan(
            string[] paths,
            string pattern,
            string find,
            string replacement,
            int start,
            int digits
        )
        {
            var entries = new List<RenameEntry>();
            for (int i = 0; i < paths.Length; i++)
            {
                var p = paths[i];
                var e = new RenameEntry { Source = p };
                entries.Add(e);
                try
                {
                    var f = new FileInfo(p);
                    if (!f.Exists)
                        throw new IOException("文件已移走或无权读取");
                    string stem = Path.GetFileNameWithoutExtension(p);
                    if (find.Length > 0)
                        stem = stem.Replace(find, replacement);
                    if (Tokens.Replace(pattern, "").IndexOfAny(new[] { '{', '}' }) >= 0)
                        throw new ArgumentException("模板含未知占位符");
                    string rendered = Tokens.Replace(
                        pattern,
                        m =>
                        {
                            switch (m.Groups[1].Value)
                            {
                                case "原名":
                                    return stem;
                                case "序号":
                                    return ((long)start + i).ToString("D" + digits);
                                case "日期":
                                    return f.LastWriteTime.ToString("yyyyMMdd");
                                default:
                                    return f.Directory.Name;
                            }
                        }
                    );
                    e.Name = rendered + f.Extension;
                    if (!SafeName(e.Name) || String.IsNullOrWhiteSpace(rendered))
                        e.Error = "名称为空、过长或含保留字符";
                }
                catch (Exception ex)
                {
                    e.Error = ex.Message;
                }
            }
            foreach (
                var g in entries
                    .Where(e => e.Error == null)
                    .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.Count() > 1)
            )
            foreach (var e in g)
                e.Error = "输出名称重复";
            return entries;
        }

        public static void Copy(string p, string output, CancellationToken t)
        {
            using (var source = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Files.Atomic(
                    output,
                    dest =>
                    {
                        var buffer = new byte[131072];
                        int n;
                        while ((n = source.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            t.ThrowIfCancellationRequested();
                            dest.Write(buffer, 0, n);
                        }
                        t.ThrowIfCancellationRequested();
                    },
                    false
                );
            }
        }
    }

    internal class NamePage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            queue.Append(files);
        }

        readonly FileQueue queue;
        readonly TextBox pattern,
            find,
            replace;
        readonly NumericUpDown start,
            digits;
        readonly ListView preview;
        readonly Button export,
            open;
        readonly System.Windows.Forms.Timer debounce;
        string output;
        List<RenameEntry> plan = new List<RenameEntry>();

        public NamePage()
            : base(
                "批量命名",
                "先预览，再将命名后的副本导出到新目录。扩展名自动保留，「日期」取文件的最后修改日。"
            )
        {
            queue = new FileQueue("所有文件|*.*", p => true);
            Add(queue, 40);
            pattern = new TextBox { Width = 225, Text = "{序号}_{原名}" };
            start = UI.Number(0, 999999, 1, 67);
            digits = UI.Number(1, 8, 3, 46);
            find = new TextBox { Width = 99 };
            replace = new TextBox { Width = 99 };
            Add(UI.Bar(UI.Label("模板"), pattern, UI.Label("起始"), start, UI.Label("序号位数"), digits));
            Add(UI.Bar(UI.Label("可用占位符   {原名}   {序号}   {日期}   {目录}", 9)));
            Add(UI.Bar(UI.Label("在原名中查找"), find, UI.Label("替换为"), replace));
            preview = UI.Grid("原文件名", 200, "输出文件名", 240, "检查", 220);
            Add(preview, 60);
            export = UI.Button("导出命名副本", async () => await Export(), true);
            export.Enabled = false;
            open = UI.Button("打开输出目录", () => UI.OpenFolder(output));
            open.Enabled = false;
            Add(UI.Bar(export, open));
            debounce = new System.Windows.Forms.Timer { Interval = 180 };
            debounce.Tick += (s, e) =>
            {
                debounce.Stop();
                RefreshPlan();
            };
            Action changed = () =>
            {
                export.Enabled = false;
                debounce.Stop();
                debounce.Start();
            };
            queue.Changed += changed;
            foreach (var box in new[] { pattern, find, replace })
                box.TextChanged += (s, e) => changed();
            start.ValueChanged += (s, e) => changed();
            digits.ValueChanged += (s, e) => changed();
        }

        void RefreshPlan()
        {
            plan = Naming.Plan(
                queue.Paths,
                pattern.Text,
                find.Text,
                replace.Text,
                (int)start.Value,
                (int)digits.Value
            );
            preview.BeginUpdate();
            try
            {
                preview.Items.Clear();
                foreach (var e in plan)
                    UI.AddRow(preview, e, Path.GetFileName(e.Source), e.Name ?? "", e.Error ?? "就绪");
            }
            finally
            {
                preview.EndUpdate();
            }
            int problems = plan.Count(e => e.Error != null);
            State.Text = plan.Count + " 个文件   ·   " + problems + " 个命名问题";
            export.Enabled = plan.Count > 0 && problems == 0;
        }

        async Task Export()
        {
            RefreshPlan();
            if (!export.Enabled)
                return;
            var dest = UI.PickFolder("选择导出位置，将新建目录存放副本");
            if (dest == null)
                return;
            output = Files.BatchFolder(dest, "命名副本");
            open.Enabled = true;
            var entries = plan.ToArray();
            await Run(
                async (t, p) =>
                    await Task.Run(
                        () =>
                        {
                            int copied = 0;
                            foreach (var e in entries)
                            {
                                p.Report(
                                    "正在复制 " + (copied + 1) + " / " + entries.Length + "   ·   " + e.Name
                                );
                                try
                                {
                                    t.ThrowIfCancellationRequested();
                                    Naming.Copy(e.Source, Path.Combine(output, e.Name), t);
                                    copied++;
                                }
                                catch (OperationCanceledException)
                                {
                                    return "已取消，保留 " + copied + " 个已完成副本";
                                }
                                catch (Exception ex)
                                {
                                    return "在 "
                                        + e.Name
                                        + " 处停止，已导出 "
                                        + copied
                                        + " 个   ·   "
                                        + ex.Message;
                                }
                            }
                            return "已导出 " + copied + " 个文件   ·   " + output;
                        },
                        t
                    )
            );
        }
    }

    internal class DuplicateReport
    {
        public List<List<string>> Groups = new List<List<string>>();
        public List<string> Errors = new List<string>();
        public int Seen,
            Links;
    }

    internal static class Duplicates
    {
        public static IEnumerable<string> Walk(
            string root,
            Action<string> fail,
            Action skip,
            CancellationToken t
        )
        {
            var dirs = new Stack<string>();
            dirs.Push(root);
            while (dirs.Count > 0)
            {
                t.ThrowIfCancellationRequested();
                var folder = dirs.Pop();
                IEnumerable<string> paths;
                try
                {
                    paths = Directory.GetFileSystemEntries(folder);
                }
                catch (Exception ex)
                {
                    fail(folder + " · " + ex.Message);
                    continue;
                }
                foreach (var path in paths)
                {
                    t.ThrowIfCancellationRequested();
                    FileAttributes attr;
                    try
                    {
                        attr = File.GetAttributes(path);
                    }
                    catch (Exception ex)
                    {
                        fail(path + " · " + ex.Message);
                        continue;
                    }
                    if ((attr & FileAttributes.ReparsePoint) != 0)
                    {
                        skip();
                        continue;
                    }
                    if ((attr & FileAttributes.Directory) != 0)
                        dirs.Push(path);
                    else
                        yield return path;
                }
            }
        }

        public static string Digest(string path, long size, CancellationToken t)
        {
            using (
                var fs = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    131072,
                    FileOptions.SequentialScan
                )
            )
            using (var sha = SHA256.Create())
            {
                if (fs.Length != size)
                    throw new IOException("文件在扫描期间发生变化");
                byte[] b = new byte[131072];
                int n;
                while ((n = fs.Read(b, 0, b.Length)) > 0)
                {
                    t.ThrowIfCancellationRequested();
                    sha.TransformBlock(b, 0, n, b, 0);
                }
                sha.TransformFinalBlock(b, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }

        public static DuplicateReport Scan(
            string root,
            long min,
            CancellationToken t,
            IProgress<string> progress
        )
        {
            var report = new DuplicateReport();
            var bySize = new Dictionary<long, List<string>>();
            foreach (var p in Walk(root, report.Errors.Add, () => report.Links++, t))
            {
                try
                {
                    long n = new FileInfo(p).Length;
                    report.Seen++;
                    if (report.Seen % 250 == 0)
                        progress.Report("已检查 " + report.Seen + " 个文件");
                    if (n < min)
                        continue;
                    List<string> list;
                    if (!bySize.TryGetValue(n, out list))
                        bySize[n] = list = new List<string>();
                    list.Add(p);
                }
                catch (Exception ex)
                {
                    report.Errors.Add(p + " · " + ex.Message);
                }
            }
            int checkedCount = 0;
            var candidates = bySize
                .Where(pair => pair.Value.Count > 1)
                .OrderByDescending(pair => pair.Key)
                .ToList();
            int total = candidates.Sum(pair => pair.Value.Count);
            foreach (var pair in candidates)
            {
                var hashes = new Dictionary<string, List<string>>();
                foreach (var p in pair.Value)
                {
                    t.ThrowIfCancellationRequested();
                    checkedCount++;
                    if (checkedCount == 1 || checkedCount % 25 == 0)
                        progress.Report("正在核对内容 " + checkedCount + " / " + total);
                    try
                    {
                        var hash = Digest(p, pair.Key, t);
                        List<string> matches;
                        if (!hashes.TryGetValue(hash, out matches))
                            hashes[hash] = matches = new List<string>();
                        matches.Add(p);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        report.Errors.Add(p + " · " + ex.Message);
                    }
                }
                report.Groups.AddRange(
                    hashes
                        .Values.Where(list => list.Count > 1)
                        .Select(list => list.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList())
                );
            }
            return report;
        }

        public static string Csv(string s)
        {
            if (s.Length > 0 && "=+-@\t\r\n".IndexOf(s[0]) >= 0)
                s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }

    internal class DupePage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            root.Text = files[0];
        }

        readonly TextBox root;
        readonly NumericUpDown min;
        readonly ListView results;
        readonly Button save;
        readonly LinkLabel issues;
        DuplicateReport report;

        public DupePage()
            : base("重复文件", "先按字节数筛选，再用 SHA-256 核对文件内容。双击一行可打开所在目录。")
        {
            root = new TextBox { Width = 340 };
            min = UI.Number(0, 1048576, 1);
            Add(
                UI.Bar(
                    UI.Label("扫描目录"),
                    root,
                    UI.Button(
                        "选择…",
                        () =>
                        {
                            var p = UI.PickFolder("选择要扫描的目录");
                            if (p != null)
                                root.Text = p;
                        }
                    )
                )
            );
            save = UI.Button("导出 CSV", () => Save());
            save.Enabled = false;
            Add(UI.Bar(UI.Label("最小 KB"), min, UI.Button("开始扫描", async () => await Scan(), true), save));
            results = UI.Grid("组", 55, "文件名", 215, "完整路径", 520);
            results.DoubleClick += (s, e) =>
            {
                if (results.SelectedItems.Count > 0)
                    UI.OpenFolder(Path.GetDirectoryName((string)results.SelectedItems[0].Tag));
            };
            Add(results, 100);
            issues = new LinkLabel
            {
                AutoSize = true,
                LinkColor = UI.Green,
                Margin = new Padding(0, 5, 0, 0),
            };
            issues.LinkClicked += (s, e) =>
            {
                if (report != null && report.Errors.Count > 0)
                    ShowIssues();
            };
            Add(issues);
        }

        async Task Scan()
        {
            var path = root.Text.Trim().Trim('"');
            if (!Directory.Exists(path))
            {
                State.Text = "请选择可访问的目录";
                return;
            }
            long threshold = (long)min.Value * 1024;
            results.Items.Clear();
            save.Enabled = false;
            issues.Text = "";
            report = null;
            await Run(
                async (t, p) =>
                {
                    report = await Task.Run(() => Duplicates.Scan(path, threshold, t, p), t);
                    results.BeginUpdate();
                    int n = 0;
                    try
                    {
                        for (int i = 0; i < report.Groups.Count; i++)
                            foreach (var f in report.Groups[i])
                            {
                                if (++n <= 3000)
                                    UI.AddRow(results, f, (i + 1).ToString(), Path.GetFileName(f), f);
                            }
                    }
                    finally
                    {
                        results.EndUpdate();
                    }
                    save.Enabled = report.Groups.Count > 0;
                    issues.Text =
                        (report.Errors.Count > 0 ? "查看 " + report.Errors.Count + " 条读取异常   ·   " : "")
                        + "略过 "
                        + report.Links
                        + " 个链接或重解析点";
                    return "检查 "
                        + report.Seen
                        + " 个文件，找到 "
                        + report.Groups.Count
                        + " 组，共 "
                        + n
                        + " 个重复项"
                        + (n > 3000 ? "   ·   窗口显示前 3000 项，CSV 含全部结果" : "");
                }
            );
        }

        void ShowIssues()
        {
            using (
                var f = new Form
                {
                    Text = "读取异常",
                    Width = 750,
                    Height = 460,
                    StartPosition = FormStartPosition.CenterParent,
                }
            )
            {
                var box = UI.Editor(true);
                box.Text = String.Join(Environment.NewLine, report.Errors);
                f.Controls.Add(box);
                f.ShowDialog(this);
            }
        }

        void Save()
        {
            var file = UI.SaveAs("重复文件.csv", "CSV 表格|*.csv");
            if (file == null)
                return;
            Files.RequireSeparate(file, report.Groups.SelectMany(g => g));
            Files.Atomic(
                file,
                s =>
                {
                    using (var w = new StreamWriter(s, new UTF8Encoding(true), 4096, true))
                    {
                        w.WriteLine("组,文件名,完整路径");
                        for (int i = 0; i < report.Groups.Count; i++)
                            foreach (var f in report.Groups[i])
                                w.WriteLine(
                                    (i + 1)
                                        + ","
                                        + Duplicates.Csv(Path.GetFileName(f))
                                        + ","
                                        + Duplicates.Csv(f)
                                );
                    }
                },
                true
            );
            State.Text = "已导出   ·   " + file;
        }
    }
}
