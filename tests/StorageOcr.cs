using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Shijian;

internal static partial class Verify
{
    static partial void Later()
    {
        SnapshotChecks();
        InventoryChecks();
        TableChecks();
        MiscChecks();
    }

    static partial void MiscChecks();

    static void SnapshotChecks()
    {
        var src = Path.Combine(root, "snapshot-source");
        var vault = Path.Combine(root, "vault");
        Directory.CreateDirectory(Path.Combine(src, "empty"));
        Directory.CreateDirectory(Path.Combine(src, "nested"));
        var original = Path.Combine(src, "nested", "原件.txt");
        File.WriteAllText(original, "one");
        File.Copy(original, Path.Combine(src, "副本.txt"));
        var first = Snapshots.Create(src, vault, "before", T, Progress);
        Is(
            first.Count == 2 && first.Added == 3 && first.Logical == 6,
            "snapshot deduplicates identical content"
        );
        var second = Snapshots.Create(src, vault, "again", T, Progress);
        Is(
            second.Added == 0 && second.Manifest != first.Manifest,
            "unchanged version costs zero content bytes"
        );
        File.WriteAllText(original, "two");
        var third = Snapshots.Create(src, vault, "after", T, Progress);
        Is(third.Added == 3, "changed equal-length content has new object");
        var restored = Path.Combine(root, "old");
        Directory.CreateDirectory(restored);
        Snapshots.RestoreOrVerify(first.Manifest, restored, T, Progress);
        Is(
            File.ReadAllText(Path.Combine(restored, "nested", "原件.txt")) == "one"
                && Directory.Exists(Path.Combine(restored, "empty")),
            "older snapshot recovers content and empty folder"
        );
        Is(Snapshots.RestoreOrVerify(third.Manifest, null, T, Progress) == 2, "verify current snapshot");
        var doc = Snapshots.Read(first.Manifest);
        doc.Elements("file").First().SetAttributeValue("path", "..\\outside");
        string rogue = Path.Combine(vault, Snapshots.IndexName, "invalid.sjshot");
        doc.Save(rogue);
        Reject(() => Snapshots.Read(rogue), "snapshot traversal rejected");
        var objectFile = Directory
            .EnumerateFiles(Path.Combine(vault, Snapshots.Objects), "*.blob", SearchOption.AllDirectories)
            .First(p => File.ReadAllText(p) == "one");
        File.WriteAllText(objectFile, "bad");
        Reject(
            () => Snapshots.RestoreOrVerify(first.Manifest, null, T, Progress),
            "corrupted snapshot detected"
        );
        Reject(
            () => Snapshots.Create(src, vault, "bad", T, Progress),
            "corrupt existing object cannot be silently reused"
        );
    }

    static void InventoryChecks()
    {
        var entries = Enumerable
            .Range(1, 6)
            .Select(i => new XElement(
                "item",
                new XAttribute("quantity", i),
                new XElement("name", "电线 " + i),
                new XElement("place", "书房抽屉")
            ))
            .ToList();
        entries.Add(
            new XElement(
                "item",
                new XAttribute("quantity", 0),
                new XElement("name", "empty"),
                new XElement("place", "bed")
            )
        );
        var labels = StorageLabels.Group(entries);
        Is(
            labels.Count == 2 && labels[0].Items.Count == 5 && labels[1].Page == 2,
            "inventory labels paginate, omit zero stock"
        );
        using (var bmp = StorageLabels.Draw(labels[0]))
            Is(Codes.Read(bmp) == StorageLabels.Payload(labels[0]), "QR decodes from finished box label");
        string pdf = Path.Combine(root, "labels.pdf");
        StorageLabels.Print(labels, pdf, T, Progress);
        Is(NativeDocs.OpenPdf(pdf, T).GetAwaiter().GetResult().PageCount == 1, "A4 printable label sheet");
    }

    static void TableChecks()
    {
        var doc = new OcrLayout();
        foreach (
            var e in new[]
            {
                new WordBox
                {
                    Text = "咖",
                    X = .1f,
                    Y = .1f,
                    W = .025f,
                    H = .07f,
                },
                new WordBox
                {
                    Text = "啡",
                    X = .127f,
                    Y = .102f,
                    W = .025f,
                    H = .07f,
                },
                new WordBox
                {
                    Text = "30",
                    X = .6f,
                    Y = .1f,
                    W = .05f,
                    H = .07f,
                },
                new WordBox
                {
                    Text = "tea",
                    X = .1f,
                    Y = .3f,
                    W = .1f,
                    H = .06f,
                },
            }
        )
            doc.Words.Add(e);
        var cuts = doc.GuessCuts();
        var cells = doc.Cells(cuts);
        Is(
            cuts.Count == 1 && cells[0, 0] == "咖啡" && cells[0, 1] == "30" && cells[1, 1] == "",
            "OCR layout infers rows and empty cells"
        );
        using (var b = new Bitmap(1250, 420))
        using (var g = Graphics.FromImage(b))
        using (var font = new Font("Microsoft YaHei UI", 45))
        {
            g.Clear(Color.White);
            g.DrawString("名称", font, Brushes.Black, 35, 30);
            g.DrawString("数量", font, Brushes.Black, 700, 30);
            g.DrawString("咖啡", font, Brushes.Black, 35, 220);
            g.DrawString("320", font, Brushes.Black, 700, 220);
            var langs = Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages;
            if (langs.Count > 0)
            {
                var result = OcrLayout.FromBitmap(b, langs[0].LanguageTag, T).GetAwaiter().GetResult();
                var table = result.Cells(new[] { .5f });
                Is(
                    table.GetLength(0) == 2 && table[1, 1].Replace(" ", "").Contains("320"),
                    "end-to-end screenshot to table"
                );
            }
        }
    }
}
