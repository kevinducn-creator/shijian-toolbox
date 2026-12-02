using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

namespace Shijian
{
    internal class SnapshotInfo
    {
        public string Manifest,
            Source,
            Title;
        public DateTime Time;
        public long Logical,
            Added;
        public int Count,
            Skipped;
    }

    internal static class Snapshots
    {
        public const string VaultName = "拾简快照库",
            IndexName = "快照",
            Objects = "内容";
        static readonly Regex Hash = new Regex("^[0-9A-F]{64}$", RegexOptions.CultureInvariant);

        static string ObjectPath(string vault, string hash)
        {
            if (!Hash.IsMatch(hash))
                throw new InvalidDataException("快照中的内容指纹无效。");
            return Path.Combine(vault, Objects, hash.Substring(0, 2), hash + ".blob");
        }

        static void NoLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("该路径是文件链接：" + path);
        }

        static void CheckObject(string path, string hash, long length, CancellationToken t)
        {
            NoLink(Path.GetDirectoryName(Path.GetDirectoryName(path)));
            NoLink(Path.GetDirectoryName(path));
            NoLink(path);
            if (new FileInfo(path).Length != length || Duplicates.Digest(path, length, t) != hash)
                throw new InvalidDataException("快照内容损坏：" + Path.GetFileName(path));
        }

        static string HashStream(Stream stream, Stream output, CancellationToken t)
        {
            using (var sha = SHA256.Create())
            {
                var buffer = new byte[262144];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) != 0)
                {
                    t.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, buffer, 0);
                    if (output != null)
                        output.Write(buffer, 0, n);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }

        public static SnapshotInfo Create(
            string source,
            string vault,
            string title,
            CancellationToken t,
            IProgress<string> progress
        )
        {
            if (!Directory.Exists(source))
                throw new DirectoryNotFoundException(source);
            if (Folders.Inside(source, vault) || Folders.Inside(vault, source))
                throw new ArgumentException("源目录和快照库应位于互不包含的位置。");
            string prefix = Folders.Root(source);
            NoLink(source);
            Directory.CreateDirectory(vault);
            NoLink(vault);
            string objects = Path.Combine(vault, Objects),
                index = Path.Combine(vault, IndexName);
            Directory.CreateDirectory(objects);
            Directory.CreateDirectory(index);
            NoLink(objects);
            NoLink(index);
            var report = new SnapshotInfo
            {
                Time = DateTime.UtcNow,
                Source = Path.GetFullPath(source),
                Title = title,
            };
            var tree = new XElement(
                "shijian-snapshot",
                new XAttribute("version", 1),
                new XAttribute("time", report.Time.ToString("o")),
                new XAttribute("source", report.Source),
                new XAttribute("title", title)
            );
            var folders = new Stack<string>();
            folders.Push(prefix);
            var verified = new HashSet<string>(StringComparer.Ordinal);
            while (folders.Count > 0)
            {
                var folder = folders.Pop();
                t.ThrowIfCancellationRequested();
                foreach (var file in Directory.EnumerateFileSystemEntries(folder))
                {
                    t.ThrowIfCancellationRequested();
                    string rel = file.Substring(prefix.Length);
                    var attr = File.GetAttributes(file);
                    if ((attr & FileAttributes.ReparsePoint) != 0)
                    {
                        report.Skipped++;
                        continue;
                    }
                    if ((attr & FileAttributes.Directory) != 0)
                    {
                        tree.Add(new XElement("directory", new XAttribute("path", rel)));
                        folders.Push(file);
                        continue;
                    }
                    progress.Report("备份 " + (report.Count + 1) + "   ·   " + rel);
                    using (
                        var input = new FileStream(
                            file,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.Read,
                            262144,
                            FileOptions.SequentialScan
                        )
                    )
                    {
                        long length = input.Length;
                        DateTime modified = File.GetLastWriteTimeUtc(file);
                        string hash = HashStream(input, null, t);
                        string dest = ObjectPath(vault, hash);
                        string bucket = Path.GetDirectoryName(dest);
                        Directory.CreateDirectory(bucket);
                        NoLink(bucket);
                        if (!verified.Contains(hash))
                        {
                            if (File.Exists(dest))
                                CheckObject(dest, hash, length, t);
                            else
                            {
                                input.Position = 0;
                                bool saved = false;
                                try
                                {
                                    Files.Atomic(
                                        dest,
                                        output =>
                                        {
                                            if (HashStream(input, output, t) != hash)
                                                throw new IOException("原文件在备份时发生变化：" + rel);
                                        },
                                        false
                                    );
                                    saved = true;
                                }
                                catch (IOException)
                                {
                                    if (!File.Exists(dest))
                                        throw;
                                    CheckObject(dest, hash, length, t);
                                }
                                if (saved)
                                    report.Added += length;
                            }
                            verified.Add(hash);
                        }
                        tree.Add(
                            new XElement(
                                "file",
                                new XAttribute("path", rel),
                                new XAttribute("length", length),
                                new XAttribute("sha256", hash),
                                new XAttribute("utcTicks", modified.Ticks)
                            )
                        );
                        report.Count++;
                        report.Logical = checked(report.Logical + length);
                    }
                }
            }
            t.ThrowIfCancellationRequested();
            tree.SetAttributeValue("skippedLinks", report.Skipped);
            string fn =
                report.Time.ToLocalTime().ToString("yyyyMMdd_HHmmss")
                + "_"
                + Guid.NewGuid().ToString("N").Substring(0, 8)
                + ".sjshot";
            report.Manifest = Path.Combine(index, fn);
            Files.Atomic(
                report.Manifest,
                s =>
                {
                    tree.Save(s);
                    t.ThrowIfCancellationRequested();
                },
                false
            );
            return report;
        }

        public static XElement Read(string path)
        {
            using (
                var r = XmlReader.Create(
                    path,
                    new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null,
                        MaxCharactersInDocument = 80000000,
                    }
                )
            )
            {
                var doc = XElement.Load(r);
                if (doc.Name != "shijian-snapshot" || (string)doc.Attribute("version") != "1")
                    throw new InvalidDataException("无法识别快照清单。");
                var kinds = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in doc.Elements())
                {
                    bool isFile = e.Name == "file";
                    if (!isFile && e.Name != "directory")
                        throw new InvalidDataException("未知的快照条目。");
                    var rel = (string)e.Attribute("path");
                    if (String.IsNullOrEmpty(rel) || rel.Split('\\', '/').Any(s => !Naming.SafeName(s)))
                        throw new InvalidDataException("快照中含无效的相对路径。");
                    rel = rel.Replace('/', '\\');
                    if (kinds.ContainsKey(rel))
                        throw new InvalidDataException("清单中含重复路径。");
                    kinds.Add(rel, isFile);
                    if (
                        isFile
                        && (
                            !Hash.IsMatch((string)e.Attribute("sha256") ?? "")
                            || (long)e.Attribute("length") < 0
                            || (long)e.Attribute("utcTicks") < 0
                            || (long)e.Attribute("utcTicks") > DateTime.MaxValue.Ticks
                        )
                    )
                        throw new InvalidDataException("无效的文件记录。");
                }
                foreach (var rel in kinds.Keys)
                {
                    string parent = Path.GetDirectoryName(rel);
                    while (!String.IsNullOrEmpty(parent))
                    {
                        bool file;
                        if (!kinds.TryGetValue(parent, out file) || file)
                            throw new InvalidDataException("清单目录结构不完整。");
                        parent = Path.GetDirectoryName(parent);
                    }
                }
                return doc;
            }
        }

        public static int RestoreOrVerify(
            string manifest,
            string dest,
            CancellationToken t,
            IProgress<string> progress
        )
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(manifest));
            if (Path.GetFileName(parent) != IndexName)
                throw new IOException("请从完整快照库的「快照」目录中选择清单。");
            string vault = Path.GetDirectoryName(parent);
            var xml = Read(manifest);
            if (dest != null)
            {
                if (Folders.Inside(vault, dest))
                    throw new IOException("请选择快照库以外的还原位置。");
                NoLink(dest);
                if (Directory.EnumerateFileSystemEntries(dest).Any())
                    throw new IOException("还原目标必须是新建的空目录。");
                foreach (var e in xml.Elements("directory").OrderBy(e => ((string)e.Attribute("path")).Length))
                {
                    t.ThrowIfCancellationRequested();
                    string dir = Path.Combine(dest, (string)e.Attribute("path"));
                    Directory.CreateDirectory(dir);
                    NoLink(dir);
                }
            }
            int n = 0,
                total = xml.Elements("file").Count();
            var checkedHashes = new HashSet<string>();
            foreach (var e in xml.Elements("file"))
            {
                t.ThrowIfCancellationRequested();
                string hash = (string)e.Attribute("sha256"),
                    rel = (string)e.Attribute("path");
                long size = (long)e.Attribute("length");
                string obj = ObjectPath(vault, hash);
                progress.Report((dest == null ? "校验 " : "还原 ") + (n + 1) + " / " + total + "   ·   " + rel);
                if (dest == null)
                {
                    if (checkedHashes.Add(hash))
                        CheckObject(obj, hash, size, t);
                }
                else
                {
                    NoLink(Path.GetDirectoryName(Path.GetDirectoryName(obj)));
                    NoLink(Path.GetDirectoryName(obj));
                    NoLink(obj);
                    string target = Path.Combine(dest, rel);
                    using (var input = new FileStream(obj, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (input.Length != size)
                            throw new IOException("快照内容长度不符：" + rel);
                        Files.Atomic(
                            target,
                            s =>
                            {
                                if (HashStream(input, s, t) != hash)
                                    throw new InvalidDataException("内容校验失败：" + rel);
                            },
                            false
                        );
                    }
                    File.SetLastWriteTimeUtc(
                        target,
                        new DateTime((long)e.Attribute("utcTicks"), DateTimeKind.Utc)
                    );
                }
                n++;
            }
            return n;
        }
    }

    internal class SnapshotPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            source.Text = files[0];
        }

        readonly TextBox source,
            backup,
            title,
            log;
        readonly Button open;
        string output,
            selected;

        public SnapshotPage()
            : base(
                "版本快照",
                "给重要文件夹留一个可还原的版本。相同内容在库中只存一份；还原时逐文件校验并保留原有目录结构。".Replace(
                    "；",
                    "，"
                )
            )
        {
            source = new TextBox { Width = 330 };
            backup = new TextBox { Width = 330 };
            title = new TextBox { Width = 170, MaxLength = 120 };
            Add(PickRow("源目录", source));
            Add(PickRow("存放地", backup));
            Add(UI.Bar(UI.Label("版本备注"), title, UI.Button("生成快照", async () => await Create(), true)));
            Add(
                UI.Bar(
                    UI.Button("选择已有快照", Choose),
                    UI.Button("校验快照", async () => await Restore(false)),
                    UI.Button("还原到新目录", async () => await Restore(true))
                )
            );
            log = UI.Editor(true);
            Add(log, 100);
            open = UI.Button("打开输出目录", () => UI.OpenFolder(output));
            open.Enabled = false;
            Add(UI.Bar(open));
        }

        FlowLayoutPanel PickRow(string label, TextBox box)
        {
            return UI.Bar(
                UI.Label(label),
                box,
                UI.Button(
                    "选择…",
                    () =>
                    {
                        string p = UI.PickFolder("选择" + label);
                        if (p != null)
                            box.Text = p;
                    }
                )
            );
        }

        async Task Create()
        {
            string src = source.Text.Trim().Trim('"'),
                parent = backup.Text.Trim().Trim('"');
            if (!Directory.Exists(src) || !Directory.Exists(parent))
            {
                State.Text = "请选择源目录和备份存放地";
                return;
            }
            string vault = Path.Combine(parent, Snapshots.VaultName),
                note = title.Text.Trim();
            await Run(
                async (t, p) =>
                {
                    var r = await Task.Run(() => Snapshots.Create(src, vault, note, t, p), t);
                    SetManifest(r.Manifest);
                    log.AppendText(Environment.NewLine + "本次新增内容占用 " + Files.Size(r.Added));
                    return "快照已生成   ·   " + r.Count + " 个文件";
                }
            );
        }

        void Choose()
        {
            var f = UI.PickFiles("拾简快照|*.sjshot", false);
            if (f.Length > 0)
                SetManifest(f[0]);
        }

        void SetManifest(string file)
        {
            var xml = Snapshots.Read(file);
            var records = xml.Elements("file").ToList();
            selected = file;
            output = Path.GetDirectoryName(file);
            open.Enabled = true;
            log.Text =
                "版本备注    "
                + (string)xml.Attribute("title")
                + Environment.NewLine
                + "创建时间    "
                + DateTime
                    .Parse((string)xml.Attribute("time"), null, DateTimeStyles.RoundtripKind)
                    .ToLocalTime()
                    .ToString("yyyy-MM-dd HH:mm:ss")
                + Environment.NewLine
                + "来源目录    "
                + (string)xml.Attribute("source")
                + Environment.NewLine
                + "文件数量    "
                + records.Count
                + Environment.NewLine
                + "逻辑大小    "
                + Files.Size(records.Sum(x => (long)x.Attribute("length")))
                + Environment.NewLine
                + "略过链接    "
                + (string)xml.Attribute("skippedLinks")
                + Environment.NewLine
                + "清单位置    "
                + file;
        }

        async Task Restore(bool write)
        {
            if (selected == null)
            {
                State.Text = "请先选择或生成一份快照";
                return;
            }
            string dest = null;
            if (write)
            {
                string parent = UI.PickFolder("选择还原位置，将创建新目录");
                if (parent == null)
                    return;
                var vault = Path.GetDirectoryName(Path.GetDirectoryName(selected));
                if (Folders.Inside(vault, parent))
                {
                    State.Text = "请在快照库以外选择还原位置";
                    return;
                }
                dest = Files.BatchFolder(parent, "快照还原");
                output = dest;
                open.Enabled = true;
            }
            await Run(
                async (t, p) =>
                {
                    int n = await Task.Run(() => Snapshots.RestoreOrVerify(selected, dest, t, p), t);
                    return write
                        ? "已校验并还原 " + n + " 个文件   ·   " + dest
                        : "校验通过   ·   " + n + " 个文件";
                }
            );
        }
    }
}
