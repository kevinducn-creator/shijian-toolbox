using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

namespace Shijian
{
    internal static class Parts
    {
        public const string Manifest = "文件清单.sjparts";

        static string Piece(int n)
        {
            return "part-" + n.ToString("D5") + ".sjpart";
        }

        static string Hex(byte[] b)
        {
            return BitConverter.ToString(b).Replace("-", "");
        }

        static string Finish(HashAlgorithm hash)
        {
            hash.TransformFinalBlock(new byte[0], 0, 0);
            return Hex(hash.Hash);
        }

        public static void Split(string path, string dest, long size, CancellationToken t, IProgress<string> p)
        {
            if (size < 1)
                throw new ArgumentOutOfRangeException("size");
            var list = new List<XElement>();
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var whole = SHA256.Create())
            {
                long length = input.Length;
                if (length > 0 && (length - 1) / size >= 10000)
                    throw new IOException("分卷将超过一万份，请增加每份大小。");
                long done = 0;
                byte[] buf = new byte[131072];
                while (done < length)
                {
                    t.ThrowIfCancellationRequested();
                    int n = list.Count + 1;
                    long amount = Math.Min(size, length - done);
                    p.Report("正在写入分卷 " + n + "   ·   " + Files.Size(done) + " / " + Files.Size(length));
                    string sha;
                    using (var part = SHA256.Create())
                    {
                        Files.Atomic(
                            Path.Combine(dest, Piece(n)),
                            output =>
                            {
                                long left = amount;
                                while (left > 0)
                                {
                                    t.ThrowIfCancellationRequested();
                                    int read = input.Read(buf, 0, (int)Math.Min(buf.Length, left));
                                    if (read == 0)
                                        throw new EndOfStreamException();
                                    output.Write(buf, 0, read);
                                    part.TransformBlock(buf, 0, read, buf, 0);
                                    whole.TransformBlock(buf, 0, read, buf, 0);
                                    left -= read;
                                }
                            },
                            false
                        );
                        sha = Finish(part);
                    }
                    list.Add(
                        new XElement("part", new XAttribute("length", amount), new XAttribute("sha256", sha))
                    );
                    done += amount;
                }
                t.ThrowIfCancellationRequested();
                var xml = new XElement(
                    "shijian-parts",
                    new XAttribute("version", 1),
                    new XAttribute("name", Path.GetFileName(path)),
                    new XAttribute("length", length),
                    new XAttribute("sha256", Finish(whole)),
                    list
                );
                Files.Atomic(Path.Combine(dest, Manifest), s => xml.Save(s), false);
            }
        }

        public static XElement Read(string manifest)
        {
            using (
                var r = XmlReader.Create(
                    manifest,
                    new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null,
                        MaxCharactersInDocument = 3000000,
                    }
                )
            )
            {
                var x = XElement.Load(r);
                if (
                    x.Name != "shijian-parts"
                    || (string)x.Attribute("version") != "1"
                    || !Naming.SafeName((string)x.Attribute("name"))
                )
                    throw new InvalidDataException("无效的拾简分卷清单。");
                var parts = x.Elements("part").ToArray();
                long len = (long)x.Attribute("length");
                if (
                    len < 0
                    || parts.Length > 10000
                    || parts.Any(e => (long)e.Attribute("length") <= 0)
                    || parts.Sum(e => (long)e.Attribute("length")) != len
                )
                    throw new InvalidDataException("清单中的文件长度不匹配。");
                return x;
            }
        }

        public static void Merge(string manifest, string output, CancellationToken t, IProgress<string> p)
        {
            var xml = Read(manifest);
            var parts = xml.Elements("part").ToArray();
            string folder = Path.GetDirectoryName(Path.GetFullPath(manifest));
            Files.RequireSeparate(
                output,
                new[] { manifest }.Concat(
                    Enumerable.Range(1, parts.Length).Select(i => Path.Combine(folder, Piece(i)))
                )
            );
            Files.Atomic(
                output,
                dest =>
                {
                    using (var all = SHA256.Create())
                    {
                        var bytes = new byte[131072];
                        for (int i = 0; i < parts.Length; i++)
                        {
                            t.ThrowIfCancellationRequested();
                            string name = Piece(i + 1),
                                path = Path.Combine(folder, name);
                            p.Report("校验并合并 " + (i + 1) + " / " + parts.Length);
                            if (!File.Exists(path))
                                throw new FileNotFoundException("缺少分卷 " + name);
                            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                                throw new IOException(name + " 是文件链接，请使用实际分卷。");
                            using (
                                var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
                            )
                            using (var one = SHA256.Create())
                            {
                                if (fs.Length != (long)parts[i].Attribute("length"))
                                    throw new IOException(name + " 大小不匹配。");
                                int n;
                                while ((n = fs.Read(bytes, 0, bytes.Length)) > 0)
                                {
                                    t.ThrowIfCancellationRequested();
                                    dest.Write(bytes, 0, n);
                                    one.TransformBlock(bytes, 0, n, bytes, 0);
                                    all.TransformBlock(bytes, 0, n, bytes, 0);
                                }
                                if (Finish(one) != (string)parts[i].Attribute("sha256"))
                                    throw new IOException(name + " 校验失败，请重新取得这一份。");
                            }
                        }
                        if (Finish(all) != (string)xml.Attribute("sha256"))
                            throw new IOException("整文件 SHA-256 校验失败。");
                        t.ThrowIfCancellationRequested();
                    }
                },
                true
            );
        }
    }

    internal class PartPage : Page
    {
        readonly TextBox source;
        readonly NumericUpDown size;
        readonly Button open;
        readonly Label explanation;
        string folder;

        public override void ReceiveFiles(string[] files)
        {
            source.Text = files[0];
        }

        public PartPage()
            : base(
                "大文件分卷",
                "把超出附件限制的文件切成几份。将所有分卷和清单放在同一目录，合并时会逐份校验内容。"
            )
        {
            Add(UI.Label("拆成小文件", 12, true));
            source = new TextBox { Width = 340 };
            Add(
                UI.Bar(
                    source,
                    UI.Button(
                        "选择文件",
                        () =>
                        {
                            var f = UI.PickFiles("所有文件|*.*", false);
                            if (f.Length > 0)
                                source.Text = f[0];
                        }
                    )
                )
            );
            size = UI.Number(1, 4096, 20);
            Add(
                UI.Bar(UI.Label("每份上限 MiB"), size, UI.Button("拆分到目录", async () => await Split(), true))
            );
            Add(UI.Label("还原文件", 12, true));
            Add(UI.Bar(UI.Button("打开 .sjparts 清单并合并", async () => await Merge())));
            open = UI.Button("打开输出目录", () => UI.OpenFolder(folder));
            open.Enabled = false;
            Add(UI.Bar(open));
            explanation = UI.Label("", 10);
            explanation.Dock = DockStyle.Fill;
            Add(explanation, 100);
        }

        async Task Split()
        {
            string path = source.Text.Trim().Trim('"');
            if (!File.Exists(path))
            {
                State.Text = "请先选择要拆分的文件";
                return;
            }
            string parent = UI.PickFolder("选择输出位置");
            if (parent == null)
                return;
            long bytes = (long)size.Value * 1048576;
            folder = Files.BatchFolder(parent, "文件分卷");
            open.Enabled = true;
            explanation.Text = "只有生成 .sjparts 清单后，这一组分卷才完整。";
            await Run(
                async (t, p) =>
                {
                    await Task.Run(() => Parts.Split(path, folder, bytes, t, p), t);
                    var xml = Parts.Read(Path.Combine(folder, Parts.Manifest));
                    explanation.Text =
                        "原文件    "
                        + (string)xml.Attribute("name")
                        + Environment.NewLine
                        + "分卷数    "
                        + xml.Elements("part").Count()
                        + Environment.NewLine
                        + "SHA-256    "
                        + (string)xml.Attribute("sha256");
                    return "拆分完成，传输时请带上清单和全部分卷";
                }
            );
        }

        async Task Merge()
        {
            var f = UI.PickFiles("拾简分卷清单|*.sjparts", false);
            if (f.Length == 0)
                return;
            var xml = Parts.Read(f[0]);
            string dest = UI.SaveAs((string)xml.Attribute("name"), "所有文件|*.*");
            if (dest == null)
                return;
            await Run(
                async (t, p) =>
                {
                    await Task.Run(() => Parts.Merge(f[0], dest, t, p), t);
                    folder = Path.GetDirectoryName(dest);
                    open.Enabled = true;
                    explanation.Text =
                        "已通过整文件 SHA-256 校验" + Environment.NewLine + (string)xml.Attribute("sha256");
                    return "已还原   ·   " + dest;
                }
            );
        }
    }
}
