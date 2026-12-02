using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Storage;

namespace Shijian
{
    internal class AlbumPhoto
    {
        public string Source,
            Relative,
            Target,
            Method;
        public DateTime? Date;
        public long Length,
            Ticks;
    }

    internal class AlbumPlan
    {
        public string Root;
        public int SkippedLinks;
        public readonly List<AlbumPhoto> Items = new List<AlbumPhoto>();
        public readonly List<string> Issues = new List<string>();
    }

    internal class AlbumExport
    {
        public string Folder;
        public int Count;
        public bool Cancelled;
        public readonly List<string> Issues = new List<string>();
    }

    internal static class PhotoArchive
    {
        static readonly Regex InName = new Regex(
            @"(?<![0-9])((?:18|19|20)[0-9]{2})([-_.年]?)(0[1-9]|1[0-2])(?:[-_.月]?)(0[1-9]|[12][0-9]|3[01])(?:日)?(?=$|[^0-9]|[0-9]{6}(?:[^0-9]|$))",
            RegexOptions.CultureInvariant
        );

        public static DateTime? FromName(string filename)
        {
            var match = InName.Match(Path.GetFileNameWithoutExtension(filename));
            DateTime date;
            if (
                match.Success
                && DateTime.TryParseExact(
                    match.Groups[1].Value + match.Groups[3].Value + match.Groups[4].Value,
                    "yyyyMMdd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out date
                )
            )
                return date;
            return null;
        }

        static async Task<DateTime?> FromCamera(string path, CancellationToken token)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".jpg" || ext == ".jpeg" || ext == ".tif" || ext == ".tiff")
            {
                try
                {
                    using (var stream = File.OpenRead(path))
                    using (var image = Image.FromStream(stream, false, false))
                    {
                        foreach (int tag in new[] { 0x9003, 0x9004 })
                            if (image.PropertyIdList.Contains(tag))
                            {
                                DateTime stamp;
                                string raw = Encoding
                                    .ASCII.GetString(image.GetPropertyItem(tag).Value)
                                    .Trim('\0', ' ');
                                if (
                                    DateTime.TryParseExact(
                                        raw,
                                        "yyyy:MM:dd HH:mm:ss",
                                        CultureInfo.InvariantCulture,
                                        DateTimeStyles.None,
                                        out stamp
                                    )
                                )
                                    return stamp.Date;
                            }
                    }
                }
                catch (ArgumentException) { }
                catch (OutOfMemoryException) { }
            }
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(path).ResultAsync(token);
                var fields = await file
                    .Properties.RetrievePropertiesAsync(new[] { "System.Photo.DateTaken" })
                    .ResultAsync(token);
                object obj;
                if (fields.TryGetValue("System.Photo.DateTaken", out obj) && obj is DateTimeOffset)
                {
                    var date = ((DateTimeOffset)obj).LocalDateTime;
                    if (date.Year > 1601)
                        return date.Date;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (ex is UnauthorizedAccessException || ex is FileNotFoundException)
                    throw;
            }
            return null;
        }

        public static async Task<AlbumPlan> Scan(
            string source,
            bool names,
            bool useModified,
            bool days,
            CancellationToken t,
            IProgress<string> progress
        )
        {
            var plan = new AlbumPlan { Root = Folders.Root(source) };
            var paths = Duplicates
                .Walk(plan.Root, plan.Issues.Add, () => plan.SkippedLinks++, t)
                .Where(Pictures.Accepts)
                .Take(100001)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (paths.Count > 100000)
                throw new ArgumentException("单次最多预览 10 万张照片，请选择一个更小的目录。");
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int index = 0;
            foreach (string path in paths)
            {
                t.ThrowIfCancellationRequested();
                if (index++ % 20 == 0)
                    progress.Report("读取日期 " + index + " / " + paths.Count);
                try
                {
                    var info = new FileInfo(path);
                    var item = new AlbumPhoto
                    {
                        Source = path,
                        Relative = path.Substring(plan.Root.Length),
                        Length = info.Length,
                        Ticks = info.LastWriteTimeUtc.Ticks,
                    };
                    item.Date = await FromCamera(path, t);
                    item.Method = "拍摄日期";
                    if (!item.Date.HasValue && names)
                    {
                        item.Date = FromName(path);
                        item.Method = "文件名";
                    }
                    if (!item.Date.HasValue && useModified)
                    {
                        item.Date = info.LastWriteTime.Date;
                        item.Method = "修改日期";
                    }
                    if (!item.Date.HasValue)
                        item.Method = "日期未知";
                    string dir = item.Date.HasValue
                        ? item.Date.Value.ToString(
                            days ? @"yyyy\\MM\\dd" : @"yyyy\\MM",
                            CultureInfo.InvariantCulture
                        )
                        : "日期未知";
                    string target = Path.Combine(dir, info.Name),
                        first = target;
                    int n = 1;
                    numbers.TryGetValue(first, out n);
                    n = Math.Max(1, n);
                    while (!targets.Add(target))
                        target = Path.Combine(
                            dir,
                            Path.GetFileNameWithoutExtension(path) + " (" + (++n) + ")" + info.Extension
                        );
                    numbers[first] = n;
                    item.Target = target;
                    plan.Items.Add(item);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    plan.Issues.Add(path + " · " + ex.Message);
                }
            }
            return plan;
        }

        public static AlbumExport Export(
            AlbumPlan plan,
            string parent,
            CancellationToken t,
            IProgress<string> p
        )
        {
            if (Folders.Inside(plan.Root, parent))
                throw new ArgumentException("请选择原相册目录以外的保存位置。");
            var report = new AlbumExport { Folder = Files.BatchFolder(parent, "照片归档") };
            string csv = Path.Combine(report.Folder, "归档清单.csv");
            using (
                var log = new StreamWriter(
                    new FileStream(csv, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                    new UTF8Encoding(true)
                )
            )
            {
                log.WriteLine("原相对路径,归档路径,日期依据,状态");
                foreach (var item in plan.Items)
                {
                    try
                    {
                        t.ThrowIfCancellationRequested();
                        var info = new FileInfo(item.Source);
                        if (info.Length != item.Length || info.LastWriteTimeUtc.Ticks != item.Ticks)
                            throw new IOException("预览后文件已改变，请重新预览。");
                        string output = Path.Combine(report.Folder, item.Target);
                        Directory.CreateDirectory(Path.GetDirectoryName(output));
                        if (report.Count % 20 == 0)
                            p.Report("正在复制 " + item.Relative);
                        Naming.Copy(item.Source, output, t);
                        report.Count++;
                        try
                        {
                            File.SetLastWriteTimeUtc(output, new DateTime(item.Ticks, DateTimeKind.Utc));
                        }
                        catch (Exception err)
                        {
                            report.Issues.Add(item.Relative + " · 修改时间未能保留：" + err.Message);
                        }
                        Log(log, item, "已复制");
                    }
                    catch (OperationCanceledException)
                    {
                        report.Cancelled = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        report.Issues.Add(item.Relative + " · " + ex.Message);
                        Log(log, item, ex.Message);
                    }
                }
            }
            return report;
        }

        static void Log(TextWriter writer, AlbumPhoto item, string status)
        {
            writer.WriteLine(
                String.Join(
                    ",",
                    new[] { item.Relative, item.Target, item.Method, status }.Select(Duplicates.Csv)
                )
            );
        }
    }

    internal class AlbumPage : Page
    {
        readonly TextBox location;
        readonly CheckBox names,
            modified;
        readonly ComboBox depth;
        readonly Button export,
            open,
            issues;
        readonly ListView grid;
        AlbumPlan plan;
        string last;
        List<string> notes = new List<string>();

        public AlbumPage()
            : base(
                "照片日期归档",
                "按拍摄日期整理手机和相机的照片。先看每张照片采用的日期，再将原始文件逐字节复制到新的年月目录。"
            )
        {
            location = new TextBox { Width = 300 };
            Add(
                UI.Bar(
                    location,
                    UI.Button(
                        "选择相册目录",
                        () =>
                        {
                            var path = UI.PickFolder("选择原始照片目录");
                            if (path != null)
                                location.Text = path;
                        }
                    )
                )
            );
            names = new CheckBox
            {
                Text = "缺少拍摄日期时读文件名",
                Checked = true,
                AutoSize = true,
            };
            modified = new CheckBox { Text = "最后使用修改日期", AutoSize = true };
            depth = UI.Combo("按年、月", "按年、月、日");
            Add(UI.Bar(depth, names, modified));
            issues = UI.Button("查看异常", () => ReportView.Show(this, "归档异常", notes));
            Add(UI.Bar(UI.Button("预览归档位置", async () => await Preview(), true), issues));
            grid = UI.Grid("原位置", 240, "日期", 105, "依据", 95, "归档位置", 300);
            Add(grid, 100);
            export = UI.Button("复制到新相册", async () => await Export(), true);
            open = UI.Button("打开归档目录", () => UI.OpenFolder(last));
            Add(UI.Bar(export, open));
            Action reset = () =>
            {
                plan = null;
                grid.Items.Clear();
                export.Enabled = issues.Enabled = false;
                State.Text = "请重新预览归档位置";
            };
            location.TextChanged += (s, e) => reset();
            names.CheckedChanged += (s, e) => reset();
            modified.CheckedChanged += (s, e) => reset();
            depth.SelectedIndexChanged += (s, e) => reset();
            export.Enabled = open.Enabled = issues.Enabled = false;
        }

        public override void ReceiveFiles(string[] files)
        {
            location.Text = files[0];
        }

        async Task Preview()
        {
            var root = location.Text.Trim().Trim('"');
            if (!Directory.Exists(root))
            {
                State.Text = "请选择可访问的相册目录";
                return;
            }
            bool byName = names.Checked,
                useModified = modified.Checked,
                byDay = depth.SelectedIndex == 1;
            await Run(
                async (t, p) =>
                {
                    plan = await Task.Run(() => PhotoArchive.Scan(root, byName, useModified, byDay, t, p), t);
                    grid.BeginUpdate();
                    try
                    {
                        grid.Items.Clear();
                        foreach (var x in plan.Items.Take(5000))
                            UI.AddRow(
                                grid,
                                x,
                                x.Relative,
                                x.Date.HasValue ? x.Date.Value.ToString("yyyy-MM-dd") : "—",
                                x.Method,
                                x.Target
                            );
                    }
                    finally
                    {
                        grid.EndUpdate();
                    }
                    notes = plan.Issues.ToList();
                    issues.Enabled = notes.Count > 0;
                    export.Enabled = plan.Items.Count > 0;
                    return plan.Items.Count
                        + " 张照片   ·   未知日期 "
                        + plan.Items.Count(x => !x.Date.HasValue)
                        + " 张   ·   略过链接 "
                        + plan.SkippedLinks
                        + " 个   ·   异常 "
                        + notes.Count
                        + " 项"
                        + (plan.Items.Count > 5000 ? "   ·   预览前 5000 行" : "");
                }
            );
        }

        async Task Export()
        {
            if (plan == null)
                return;
            var parent = UI.PickFolder("选择新相册的保存位置");
            if (parent == null)
                return;
            await Run(
                async (t, p) =>
                {
                    var r = await Task.Run(() => PhotoArchive.Export(plan, parent, t, p), t);
                    last = r.Folder;
                    open.Enabled = true;
                    notes = plan.Issues.Concat(r.Issues).ToList();
                    issues.Enabled = notes.Count > 0;
                    return (r.Cancelled ? "已中止，保留已完成的照片" : "归档完成")
                        + "   ·   已复制 "
                        + r.Count
                        + " 张   ·   异常 "
                        + notes.Count
                        + " 项   ·   "
                        + last;
                }
            );
        }
    }
}
