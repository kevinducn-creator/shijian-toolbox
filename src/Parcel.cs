using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal class ParcelItem
    {
        public string Path,
            Relative;
        public long Bytes;
        public DateTime Modified;
        public bool Included = true;
    }

    internal class ParcelList
    {
        public string Root;
        public List<ParcelItem> Items = new List<ParcelItem>();
        public List<string> Errors = new List<string>();
        public int Skipped;
    }

    internal static class Parcels
    {
        public static ParcelList Scan(string root, CancellationToken token, IProgress<string> p)
        {
            var result = new ParcelList { Root = Folders.Root(root) };
            var folders = new Stack<string>();
            folders.Push(result.Root);
            while (folders.Count > 0)
            {
                string dir = folders.Pop();
                token.ThrowIfCancellationRequested();
                string[] names;
                try
                {
                    names = Directory.GetFileSystemEntries(dir);
                }
                catch (Exception e)
                {
                    result.Errors.Add(dir + " · " + e.Message);
                    continue;
                }
                foreach (var path in names)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var info = new FileInfo(path);
                        var attrs = info.Attributes;
                        if (
                            (
                                attrs
                                & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)
                            ) != 0
                            || info.Name.StartsWith(".", StringComparison.Ordinal)
                        )
                        {
                            result.Skipped++;
                            continue;
                        }
                        if ((attrs & FileAttributes.Directory) != 0)
                        {
                            folders.Push(path);
                            continue;
                        }
                        if (
                            info.Name.StartsWith("拾简文件目录_", StringComparison.Ordinal)
                            && info.Extension.Equals(".html", StringComparison.OrdinalIgnoreCase)
                            && String.Equals(
                                Path.GetDirectoryName(path),
                                result.Root.TrimEnd('\\'),
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                        {
                            using (
                                var sample = new FileStream(
                                    path,
                                    FileMode.Open,
                                    FileAccess.Read,
                                    FileShare.ReadWrite
                                )
                            )
                            {
                                var head = new byte[80];
                                int n = sample.Read(head, 0, head.Length);
                                if (Encoding.UTF8.GetString(head, 0, n).Contains("shijian-file-index"))
                                {
                                    result.Skipped++;
                                    continue;
                                }
                            }
                        }
                        result.Items.Add(
                            new ParcelItem
                            {
                                Path = path,
                                Relative = path.Substring(result.Root.Length),
                                Bytes = info.Length,
                                Modified = info.LastWriteTimeUtc,
                            }
                        );
                        if (result.Items.Count % 200 == 0)
                            p.Report("已找到 " + result.Items.Count + " 个文件");
                    }
                    catch (Exception e)
                    {
                        result.Errors.Add(path + " · " + e.Message);
                    }
                    if (result.Items.Count > 8000)
                        throw new IOException("单次支持 8000 个文件，请选择更具体的资料目录。");
                }
            }
            result.Items = result.Items.OrderBy(x => x.Relative, StringComparer.OrdinalIgnoreCase).ToList();
            return result;
        }

        static string Rows(IEnumerable<ParcelItem> files, string prefix)
        {
            var html = new StringBuilder();
            foreach (var item in files)
            {
                string rel = item.Relative.Replace('\\', '/');
                string url = prefix + String.Join("/", rel.Split('/').Select(Uri.EscapeDataString));
                string dir = Path.GetDirectoryName(item.Relative);
                html.Append("<tr><td><a href=\"")
                    .Append(WebUtility.HtmlEncode(url))
                    .Append("\">")
                    .Append(WebUtility.HtmlEncode(Path.GetFileName(item.Relative)))
                    .Append("</a><small>")
                    .Append(WebUtility.HtmlEncode(String.IsNullOrEmpty(dir) ? "根目录" : dir))
                    .Append("</small></td><td>")
                    .Append(WebUtility.HtmlEncode(Files.Size(item.Bytes)))
                    .Append("</td><td>")
                    .Append(
                        item.Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                    )
                    .Append("</td></tr>");
            }
            return html.ToString();
        }

        public static string Html(List<ParcelItem> files, string title, string note, bool zipped)
        {
            string tpl;
            using (
                var reader = new StreamReader(
                    Assembly.GetExecutingAssembly().GetManifestResourceStream("parcel.html")
                )
            )
                tpl = reader.ReadToEnd();
            var tokens = new Dictionary<string, string>
            {
                { "TITLE", WebUtility.HtmlEncode(String.IsNullOrWhiteSpace(title) ? "文件目录" : title) },
                { "NOTE", WebUtility.HtmlEncode(note) },
                { "COUNT", files.Count.ToString() },
                { "SIZE", WebUtility.HtmlEncode(Files.Size(files.Sum(x => x.Bytes))) },
                { "ROWS", Rows(files, zipped ? "files/" : "./") },
            };
            return System.Text.RegularExpressions.Regex.Replace(
                tpl,
                @"\{\{(TITLE|NOTE|COUNT|SIZE|ROWS)\}\}",
                m => tokens[m.Groups[1].Value]
            );
        }

        public static void Pack(
            string path,
            List<ParcelItem> items,
            string title,
            string note,
            CancellationToken t,
            IProgress<string> p
        )
        {
            Files.RequireSeparate(path, items.Select(i => i.Path));
            Files.Atomic(
                path,
                output =>
                {
                    using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true, Encoding.UTF8))
                    {
                        var html = new UTF8Encoding(false).GetBytes(Html(items, title, note, true));
                        using (var w = zip.CreateEntry("打开目录.html").Open())
                            w.Write(html, 0, html.Length);
                        var buf = new byte[131072];
                        int pos = 0;
                        foreach (var item in items)
                        {
                            t.ThrowIfCancellationRequested();
                            p.Report("打包 " + (++pos) + " / " + items.Count + "   ·   " + item.Relative);
                            using (
                                var file = new FileStream(
                                    item.Path,
                                    FileMode.Open,
                                    FileAccess.Read,
                                    FileShare.Read
                                )
                            )
                            {
                                if (
                                    file.Length != item.Bytes
                                    || File.GetLastWriteTimeUtc(item.Path) != item.Modified
                                )
                                    throw new IOException("预览后文件已改变，请重新读取目录：" + item.Relative);
                                var entry = zip.CreateEntry(
                                    "files/" + item.Relative.Replace('\\', '/'),
                                    CompressionLevel.Fastest
                                );
                                var time = new DateTimeOffset(item.Modified).ToLocalTime();
                                if (time.Year >= 1980 && time.Year <= 2107)
                                    entry.LastWriteTime = time;
                                using (var dest = entry.Open())
                                {
                                    int n;
                                    while ((n = file.Read(buf, 0, buf.Length)) != 0)
                                    {
                                        t.ThrowIfCancellationRequested();
                                        dest.Write(buf, 0, n);
                                    }
                                }
                            }
                        }
                        t.ThrowIfCancellationRequested();
                    }
                },
                true
            );
        }
    }

    internal class ParcelPage : Page
    {
        readonly TextBox root,
            title,
            note,
            filter;
        readonly ListView grid;
        readonly Label summary;
        readonly Button zip,
            index,
            errors,
            reveal;
        ParcelList data;
        bool filling;
        string last;

        public ParcelPage()
            : base(
                "资料交接包",
                "勾选要交付的文件，写一段交接说明。对方解压后打开 HTML，就能按名称和目录搜索、点击查看原件。"
            )
        {
            root = new TextBox { Width = 250 };
            Add(
                UI.Bar(
                    root,
                    UI.Button(
                        "选择资料目录",
                        () =>
                        {
                            var f = UI.PickFolder("选择资料根目录");
                            if (f != null)
                                root.Text = f;
                        }
                    ),
                    UI.Button("读取目录", async () => await Scan(), true)
                )
            );
            title = new TextBox { Width = 210, MaxLength = 140 };
            note = new TextBox { Width = 275, MaxLength = 2000 };
            Add(UI.Bar(UI.Label("标题"), title, UI.Label("交接说明"), note));
            filter = new TextBox { Width = 170 };
            Add(
                UI.Bar(
                    UI.Label("筛选"),
                    filter,
                    UI.Button("勾选可见项", () => Mark(true)),
                    UI.Button("取消可见项", () => Mark(false))
                )
            );
            grid = UI.Grid("相对路径", 390, "大小", 100, "修改时间", 150);
            grid.CheckBoxes = true;
            Add(grid, 100);
            summary = UI.Label("", 9);
            summary.Dock = DockStyle.Fill;
            Add(summary);
            zip = UI.Button("导出交接 ZIP", async () => await Publish(true), true);
            index = UI.Button("在资料目录生成 HTML", async () => await Publish(false));
            errors = UI.Button("读取异常", () => ReportView.Show(this, "读取异常", data.Errors));
            reveal = UI.Button("定位输出", () => UI.Reveal(last));
            Add(UI.Bar(zip, index, errors, reveal));
            root.TextChanged += (s, e) =>
            {
                data = null;
                grid.Items.Clear();
                RefreshTotals();
            };
            filter.TextChanged += (s, e) => Populate();
            grid.ItemChecked += (s, e) =>
            {
                if (!filling && e.Item.Tag != null)
                {
                    ((ParcelItem)e.Item.Tag).Included = e.Item.Checked;
                    RefreshTotals();
                }
            };
            RefreshTotals();
            reveal.Enabled = false;
        }

        public override void ReceiveFiles(string[] files)
        {
            root.Text = files[0];
        }

        void RefreshTotals()
        {
            var chosen = data == null ? new List<ParcelItem>() : data.Items.Where(i => i.Included).ToList();
            summary.Text =
                data == null
                    ? ""
                    : String.Format(
                        "已选 {0} / {1} 份   ·   {2}   ·   略过隐藏项或链接 {3} 个",
                        chosen.Count,
                        data.Items.Count,
                        Files.Size(chosen.Sum(i => i.Bytes)),
                        data.Skipped
                    );
            zip.Enabled = index.Enabled = chosen.Count > 0;
            errors.Enabled = data != null && data.Errors.Count > 0;
        }

        void Populate()
        {
            filling = true;
            grid.BeginUpdate();
            try
            {
                grid.Items.Clear();
                if (data != null)
                    foreach (
                        var item in data.Items.Where(i =>
                            i.Relative.IndexOf(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0
                        )
                    )
                    {
                        UI.AddRow(
                            grid,
                            item,
                            item.Relative,
                            Files.Size(item.Bytes),
                            item.Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                        );
                        grid.Items[grid.Items.Count - 1].Checked = item.Included;
                    }
            }
            finally
            {
                grid.EndUpdate();
                filling = false;
            }
            RefreshTotals();
        }

        void Mark(bool value)
        {
            filling = true;
            try
            {
                foreach (ListViewItem row in grid.Items)
                {
                    ((ParcelItem)row.Tag).Included = value;
                    row.Checked = value;
                }
            }
            finally
            {
                filling = false;
            }
            RefreshTotals();
        }

        async Task Scan()
        {
            string dir = root.Text.Trim().Trim('"');
            if (!Directory.Exists(dir))
            {
                State.Text = "请选择可访问的资料目录";
                return;
            }
            await Run(
                async (t, p) =>
                {
                    data = await Task.Run(() => Parcels.Scan(dir, t, p), t);
                    if (String.IsNullOrWhiteSpace(title.Text))
                        title.Text = new DirectoryInfo(dir).Name;
                    Populate();
                    return "请核对勾选范围   ·   读取异常 " + data.Errors.Count + " 项";
                }
            );
        }

        async Task Publish(bool pack)
        {
            if (data == null)
                return;
            var selected = data.Items.Where(i => i.Included).ToList();
            if (selected.Count == 0)
                return;
            string heading = title.Text,
                desc = note.Text;
            string dest = pack
                ? UI.SaveAs((Naming.SafeName(heading) ? heading : "资料交接") + ".zip", "ZIP 压缩包|*.zip")
                : Path.Combine(
                    data.Root,
                    "拾简文件目录_"
                        + DateTime.Now.ToString("yyyyMMdd_HHmmss")
                        + "_"
                        + Guid.NewGuid().ToString("N").Substring(0, 4)
                        + ".html"
                );
            if (dest == null)
                return;
            await Run(
                async (t, p) =>
                {
                    await Task.Run(
                        () =>
                        {
                            if (pack)
                                Parcels.Pack(dest, selected, heading, desc, t, p);
                            else
                            {
                                var bytes = new UTF8Encoding(false).GetBytes(
                                    Parcels.Html(selected, heading, desc, false)
                                );
                                Files.Atomic(dest, s => s.Write(bytes, 0, bytes.Length), false);
                            }
                        },
                        t
                    );
                    last = dest;
                    reveal.Enabled = true;
                    return "已生成   ·   " + dest;
                }
            );
        }
    }
}
