using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal class FolderItem
    {
        public string Relative,
            Left,
            Right,
            Status,
            Message;
        public long Length;
    }

    internal class FolderReport
    {
        public List<FolderItem> Rows = new List<FolderItem>();
        public List<string> Errors = new List<string>();
        public int Same,
            Links;
    }

    internal static class Folders
    {
        public static string Root(string p)
        {
            return Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        }

        public static bool Inside(string parent, string child)
        {
            return Root(child).StartsWith(Root(parent), StringComparison.OrdinalIgnoreCase);
        }

        static Dictionary<string, string> Index(string root, FolderReport report, CancellationToken token)
        {
            string prefix = Root(root);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Duplicates.Walk(prefix, report.Errors.Add, () => report.Links++, token))
                map.Add(file.Substring(prefix.Length), file);
            return map;
        }

        public static FolderReport Compare(string a, string b, CancellationToken t, IProgress<string> p)
        {
            if (Inside(a, b) || Inside(b, a))
                throw new ArgumentException("请选择两个互不包含的目录，例如工作目录和移动硬盘上的备份。");
            var report = new FolderReport();
            p.Report("正在读取目录结构");
            var left = Index(a, report, t);
            var right = Index(b, report, t);
            var keys = left
                .Keys.Union(right.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            for (int i = 0; i < keys.Length; i++)
            {
                t.ThrowIfCancellationRequested();
                string x,
                    y,
                    rel = keys[i];
                left.TryGetValue(rel, out x);
                right.TryGetValue(rel, out y);
                if (i % 25 == 0)
                    p.Report("核对 " + (i + 1) + " / " + keys.Length + "   ·   " + rel);
                var item = new FolderItem
                {
                    Relative = rel,
                    Left = x,
                    Right = y,
                };
                report.Rows.Add(item);
                try
                {
                    item.Length = new FileInfo(x ?? y).Length;
                    if (x == null)
                        item.Status = "仅右侧";
                    else if (y == null)
                        item.Status = "仅左侧";
                    else if (
                        item.Length != new FileInfo(y).Length
                        || Duplicates.Digest(x, item.Length, t) != Duplicates.Digest(y, item.Length, t)
                    )
                        item.Status = "内容不同";
                    else
                    {
                        item.Status = "一致";
                        report.Same++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    item.Status = "读取失败";
                    item.Message = ex.Message;
                    report.Errors.Add(rel + " · " + ex.Message);
                }
            }
            return report;
        }
    }

    internal class FolderPage : Page
    {
        readonly TextBox left,
            right;
        readonly ListView grid;
        readonly CheckBox showSame;
        readonly Button copy,
            details,
            open;
        FolderReport report;
        string output;

        public FolderPage()
            : base(
                "文件夹核对",
                "对照工作目录与备份目录。按相对路径配对，大小相同时继续核对 SHA-256，可将左侧差异导出到新目录。"
            )
        {
            left = new TextBox { Width = 340 };
            right = new TextBox { Width = 340 };
            Add(PathRow("左侧", left));
            Add(PathRow("右侧", right));
            showSame = new CheckBox
            {
                Text = "显示一致项",
                AutoSize = true,
                Margin = new Padding(0, 9, 7, 2),
            };
            details = UI.Button(
                "读取异常",
                () =>
                {
                    if (report != null)
                        ReportView.Show(this, "读取异常", report.Errors);
                }
            );
            details.Enabled = false;
            Add(UI.Bar(UI.Button("核对文件夹", async () => await Compare(), true), showSame, details));
            grid = UI.Grid("状态", 105, "相对路径", 450, "大小", 95);
            Add(grid, 100);
            copy = UI.Button("导出左侧差异副本", async () => await CopyDelta());
            copy.Enabled = false;
            open = UI.Button("打开输出目录", () => UI.OpenFolder(output));
            open.Enabled = false;
            Add(UI.Bar(copy, open));
            left.TextChanged += (s, e) => InvalidateReport();
            right.TextChanged += (s, e) => InvalidateReport();
            showSame.CheckedChanged += (s, e) => Populate();
            grid.DoubleClick += (s, e) =>
            {
                if (grid.SelectedItems.Count > 0)
                {
                    var f = (FolderItem)grid.SelectedItems[0].Tag;
                    UI.OpenFolder(Path.GetDirectoryName(f.Left ?? f.Right));
                }
            };
        }

        FlowLayoutPanel PathRow(string tag, TextBox field)
        {
            return UI.Bar(
                UI.Label(tag),
                field,
                UI.Button(
                    "选择…",
                    () =>
                    {
                        var p = UI.PickFolder("选择" + tag + "目录");
                        if (p != null)
                            field.Text = p;
                    }
                )
            );
        }

        void InvalidateReport()
        {
            report = null;
            grid.Items.Clear();
            copy.Enabled = details.Enabled = false;
            State.Text = "请选择目录并重新核对";
        }

        void Populate()
        {
            grid.BeginUpdate();
            try
            {
                grid.Items.Clear();
                if (report == null)
                    return;
                foreach (var item in report.Rows.Where(i => showSame.Checked || i.Status != "一致").Take(5000))
                    UI.AddRow(grid, item, item.Status, item.Relative, Files.Size(item.Length));
            }
            finally
            {
                grid.EndUpdate();
            }
        }

        async Task Compare()
        {
            string a = left.Text.Trim().Trim('"'),
                b = right.Text.Trim().Trim('"');
            if (!Directory.Exists(a) || !Directory.Exists(b))
            {
                State.Text = "请选择两个可访问的目录";
                return;
            }
            InvalidateReport();
            await Run(
                async (t, p) =>
                {
                    report = await Task.Run(() => Folders.Compare(a, b, t, p), t);
                    Populate();
                    copy.Enabled = report.Rows.Any(i => i.Status == "仅左侧" || i.Status == "内容不同");
                    details.Enabled = report.Errors.Count > 0;
                    return "一致 "
                        + report.Same
                        + "   ·   差异 "
                        + report.Rows.Count(i => i.Status != "一致" && i.Status != "读取失败")
                        + "   ·   异常 "
                        + report.Errors.Count
                        + "   ·   略过链接 "
                        + report.Links
                        + (report.Rows.Count > 5000 ? "   ·   列表最多显示 5000 行" : "");
                }
            );
        }

        async Task CopyDelta()
        {
            if (report == null)
                return;
            var parent = UI.PickFolder("选择一个独立的输出目录");
            if (parent == null)
                return;
            if (
                Folders.Inside(left.Text.Trim().Trim('"'), parent)
                || Folders.Inside(right.Text.Trim().Trim('"'), parent)
            )
            {
                State.Text = "请选择两侧目录以外的位置保存差异副本";
                return;
            }
            var selected = report.Rows.Where(i => i.Status == "仅左侧" || i.Status == "内容不同").ToList();
            output = Files.BatchFolder(parent, "左侧差异");
            open.Enabled = true;
            await Run(
                async (t, p) =>
                    await Task.Run(
                        () =>
                        {
                            int done = 0;
                            foreach (var f in selected)
                            {
                                try
                                {
                                    t.ThrowIfCancellationRequested();
                                    p.Report(
                                        "复制 " + (done + 1) + " / " + selected.Count + "   ·   " + f.Relative
                                    );
                                    var dest = Path.Combine(output, f.Relative);
                                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                                    Naming.Copy(f.Left, dest, t);
                                    done++;
                                }
                                catch (OperationCanceledException)
                                {
                                    return "已取消，保留 " + done + " 个已完成副本";
                                }
                                catch (Exception ex)
                                {
                                    return "已复制 "
                                        + done
                                        + " 个，停止于 "
                                        + f.Relative
                                        + "   ·   "
                                        + ex.Message;
                                }
                            }
                            return "已导出最新的 " + done + " 个左侧文件副本   ·   " + output;
                        },
                        t
                    )
            );
        }
    }

    internal static class ReportView
    {
        public static void Show(IWin32Window owner, string title, IEnumerable<string> lines)
        {
            using (
                var form = new Form
                {
                    Text = title,
                    Width = 760,
                    Height = 490,
                    StartPosition = FormStartPosition.CenterParent,
                }
            )
            {
                var box = UI.Editor(true);
                box.Text = String.Join(Environment.NewLine, lines);
                form.Controls.Add(box);
                form.ShowDialog(owner);
            }
        }
    }
}
