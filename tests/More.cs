using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Shijian;

internal static partial class Verify
{
    static partial void More()
    {
        CodeAndMarkup();
        Records();
        FolderAndSearch();
        FileParts();
        Extra();
    }

    static partial void Extra();

    static void CodeAndMarkup()
    {
        string text = "快递放门口 🪴\n12 月 2 日";
        using (var bmp = Codes.Make(text))
            Is(Codes.Read(bmp) == text, "offline QR Unicode/emoji round trip");
        var wifi = Codes.Wifi(@"咖啡;A", "a:b,c\\d", false, true);
        using (var bmp = Codes.Make(wifi))
            Is(Codes.Read(bmp) == @"WIFI:T:WPA;S:咖啡\;A;P:a\:b\,c\\d;H:true;;", "Wi-Fi escaping and decoding");
        Reject(() => Codes.Make(new String('x', 2201)), "QR payload cap");
        using (var input = new Bitmap(100, 80))
        {
            using (var g = Graphics.FromImage(input))
                g.Clear(Color.Red);
            var mask = Markup.Between(new Point(90, 70), new Point(-8, 30), input.Size);
            using (var result = Markup.Flatten(input, new[] { mask }, ""))
                Is(
                    result.GetPixel(1, 31).ToArgb() == Color.Black.ToArgb()
                        && result.GetPixel(1, 29).ToArgb() == Color.Red.ToArgb()
                        && input.GetPixel(1, 31).ToArgb() == Color.Red.ToArgb(),
                    "redacted pixels flattened, original intact"
                );
        }
    }

    static void Records()
    {
        var a = new LocalRecordFile("demo", root);
        var b = new LocalRecordFile("demo", root);
        var ax = a.Read();
        b.Read();
        ax.Add(new XElement("note", "你好"));
        a.Write(ax);
        Reject(() => b.Write(new XElement("demo")), "reject stale concurrent edits");
        Is((string)b.Read().Element("note") == "你好", "atomic local record round trip");
        var stamp = new DateTime(2026, 12, 2, 2, 18, 0);
        var tokens = PhraseTemplates.Variables("{{称呼}}，{{称呼}} {{日期}}");
        Is(tokens.SequenceEqual(new[] { "称呼" }), "unique phrase template variables");
        Is(
            PhraseTemplates.Fill(
                "{{称呼}} {{日期}} {{时间}}",
                stamp,
                new Dictionary<string, string> { { "称呼", "小李" } }
            ) == "小李 2026-12-02 02:18",
            "phrase variable expansion"
        );
        var c = new FocusClock();
        c.Start(stamp, "test", "专注", 25);
        c.Pause(stamp.AddMinutes(5));
        var saved = FocusClock.Restore(c.Serialize());
        Is(saved.Left(stamp.AddHours(3)) == TimeSpan.FromMinutes(20), "paused timer restored");
        saved.Resume(stamp.AddHours(2));
        Is(saved.Left(stamp.AddHours(2).AddMinutes(20)) == TimeSpan.Zero, "resumed timer completion");
        var jan = new DateTime(2024, 1, 31);
        Is(
            DueDates.Next(jan, "每月", jan) == new DateTime(2024, 2, 29)
                && DueDates.Next(jan, "每月", new DateTime(2024, 2, 29)) == new DateTime(2024, 3, 31),
            "month-end renewal preserves anchor"
        );
        Is(
            DueDates.Next(new DateTime(2024, 2, 29), "每年", new DateTime(2027, 2, 28))
                == new DateTime(2028, 2, 29),
            "leap-day renewal"
        );
        var item = new XElement(
            "item",
            new XAttribute("id", "one"),
            new XAttribute("due", "2026-12-02"),
            new XAttribute("lead", 3),
            new XElement("name", new String('续', 80) + "🪴"),
            new XElement("note", "一,\n二")
        );
        var ics = DueDates.Calendar(new[] { item }, stamp);
        Is(
            ics.Contains("DTEND;VALUE=DATE:20261203")
                && ics.Contains("TRIGGER:-P3D")
                && ics.Contains(@"一\,\n二")
                && ics.Split(new[] { "\r\n" }, StringSplitOptions.None)
                    .All(l => Encoding.UTF8.GetByteCount(l) <= 75),
            "calendar date, alarm, escaping and UTF-8 folding"
        );
    }

    static void FolderAndSearch()
    {
        var a = Path.Combine(root, "left");
        var b = Path.Combine(root, "right");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        File.WriteAllText(Path.Combine(a, "equal"), "hello");
        File.WriteAllText(Path.Combine(b, "equal"), "hello");
        File.WriteAllText(Path.Combine(a, "changed"), "abcd");
        File.WriteAllText(Path.Combine(b, "changed"), "dcba");
        File.WriteAllText(Path.Combine(a, "only-a"), "left");
        File.WriteAllText(Path.Combine(b, "only-b"), "right");
        var compared = Folders.Compare(a, b, T, Progress);
        Is(
            compared.Rows.Count == 4
                && compared.Same == 1
                && compared.Rows.Count(r => r.Status == "内容不同") == 1,
            "folder diff compares same-size content"
        );
        Reject(() => Folders.Compare(a, Path.Combine(a, "child"), T, Progress), "reject nested comparison");
        File.WriteAllBytes(
            Path.Combine(a, "旧文本.txt"),
            Encoding.GetEncoding(54936).GetBytes("第一行\r\n发票在此")
        );
        using (var archive = ZipFile.Open(Path.Combine(a, "会议.docx"), ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("word/document.xml");
            using (var w = new StreamWriter(entry.Open()))
                w.Write(
                    "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>发</w:t></w:r><w:r><w:t>票地址</w:t></w:r></w:p></w:body></w:document>"
                );
        }
        var matches = LocalSearch.Search(a, "发票", true, false, T, Progress);
        Is(
            matches.Hits.Count == 2
                && matches.Hits.Any(h => h.At == "行 2")
                && matches.Hits.Any(h => h.At == "段 1"),
            "GB18030 text and fragmented DOCX runs"
        );
    }

    static void FileParts()
    {
        var dir = Path.Combine(root, "parts");
        Directory.CreateDirectory(dir);
        var source = Path.Combine(root, "source.bin");
        var expected = new byte[85007];
        new Random(9).NextBytes(expected);
        File.WriteAllBytes(source, expected);
        Parts.Split(source, dir, 30000, T, Progress);
        string m = Path.Combine(dir, Parts.Manifest),
            outPath = Path.Combine(root, "restored.bin");
        Parts.Merge(m, outPath, T, Progress);
        Is(
            File.ReadAllBytes(outPath).SequenceEqual(expected) && Parts.Read(m).Elements("part").Count() == 3,
            "split/reassemble byte for byte"
        );
        var bad = Path.Combine(dir, "part-00002.sjpart");
        File.WriteAllBytes(bad, new byte[30000]);
        Reject(() => Parts.Merge(m, outPath, T, Progress), "corrupted piece rejected");
        Is(File.ReadAllBytes(outPath).SequenceEqual(expected), "existing restore target undamaged");
        var x = Parts.Read(m);
        x.SetAttributeValue("name", "..\\other.exe");
        x.Save(m);
        Reject(() => Parts.Read(m), "reject paths in manifest");
    }
}
