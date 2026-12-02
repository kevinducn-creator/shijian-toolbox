using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Shijian;

internal static partial class Verify
{
    static partial void Remainder()
    {
        DiskAndSimilar();
        CardAndSubtitle();
        EndChecks();
    }

    static partial void EndChecks();

    static void DiskAndSimilar()
    {
        var dir = Path.Combine(root, "size");
        Directory.CreateDirectory(Path.Combine(dir, "child"));
        File.WriteAllBytes(Path.Combine(dir, "one.bin"), new byte[10]);
        File.WriteAllBytes(Path.Combine(dir, "child", "two.bin"), new byte[90]);
        var r = SpaceScan.Run(dir, T, Progress);
        Is(
            r.Root.Bytes == 100
                && r.Root.Direct == 10
                && r.Root.Children.Single().Bytes == 90
                && r.Biggest.First().Bytes == 90
                && r.Types[".bin"].Count == 2,
            "disk totals, direct files, types and ranking"
        );
        var boxes = new List<MapBox>();
        DiskMap.Split(SpaceScan.Children(r.Root), 0, 2, new RectangleF(0, 0, 1000, 500), boxes);
        Is(
            Math.Abs(boxes[0].Bounds.Width * boxes[0].Bounds.Height - 450000) < 1,
            "treemap area matches file size"
        );
        var album = Path.Combine(root, "photos");
        Directory.CreateDirectory(album);
        using (var orig = new Bitmap(320, 220))
        using (var g = Graphics.FromImage(orig))
        {
            g.Clear(Color.LightBlue);
            g.FillRectangle(Brushes.DarkBlue, 80, 50, 100, 100);
            g.FillEllipse(Brushes.Orange, 195, 20, 100, 110);
            orig.Save(Path.Combine(album, "one.png"));
            using (var half = new Bitmap(orig, 160, 110))
                half.Save(Path.Combine(album, "two.jpg"), ImageFormat.Jpeg);
            g.Clear(Color.Pink);
            orig.Save(Path.Combine(album, "other.png"));
        }
        var pairs = Similar.Scan(album, 10, 25, T, Progress);
        Is(
            pairs.Pairs.Count == 1 && pairs.Seen == 3,
            "rescaled/recompressed photo matched, unrelated excluded"
        );
    }

    static void CardAndSubtitle()
    {
        var lines = String.Join(
            Environment.NewLine,
            Enumerable.Range(0, 90).Select(i => "第 " + i + " 行，保留中文段落 🪴")
        );
        var card = CardDesign.Make("文字排版", lines, "署名", 0, 2, 40);
        Is(
            card.Pages.Count > 1
                && card.Pages.Sum(p => p.Count) == 90
                && card.Pages.Last().Last().Contains("89"),
            "card pagination retains every line"
        );
        using (var b = card.Draw(0))
            Is(
                b.Size == new Size(1080, 1440) && b.GetPixel(80, 61).G != b.GetPixel(2, 2).G,
                "rendered sharing card geometry"
            );
        var srt = Subtitles.Parse(
            "1\r\n00:00:00,100 --> 00:00:00,900\r\nfirst\r\n\r\n2\r\n00:00:01,500 --> 00:00:03,000\r\nhello\r\nworld\r\n"
        );
        var adjusted = srt.Adjust(1, -1);
        Is(
            adjusted.Cues.Count == 1
                && adjusted.Dropped == 1
                && adjusted.Output.StartsWith("1" + Environment.NewLine + "00:00:00,500 --> 00:00:02,000")
                && adjusted.Output.Contains("world"),
            "subtitle shift, drop, renumber and multiline body"
        );
        var vtt = Subtitles.Parse(
            "WEBVTT\n\nNOTE comment\n\nid\n00:01.000 --> 00:02.000 align:start\n<b>hello</b>\n"
        );
        decimal slope,
            offset;
        Subtitles.Anchors(1, 2, 3, 5, out slope, out offset);
        var res = vtt.Adjust(slope, offset);
        Is(
            res.Output.Contains("00:00:02.000 --> 00:00:03.500 align:start")
                && res.Output.Contains("NOTE comment")
                && res.Output.Contains("<b>hello</b>"),
            "two-point drift correction retains WebVTT metadata"
        );
    }

    static IEnumerable<Control> ControlsOf(Control c)
    {
        foreach (Control child in c.Controls)
        {
            yield return child;
            foreach (var nested in ControlsOf(child))
                yield return nested;
        }
    }

    static V Field<V>(object owner, string name)
    {
        return (V)
            owner.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(owner);
    }

    static Page OpenTool(MainWindow w, string name)
    {
        w.OpenTool(w.Catalog.First(x => x.Name == name));
        Application.DoEvents();
        return ControlsOf(w).OfType<Page>().First(p => p.Visible);
    }

    static void Press(Page p, string label)
    {
        var btn = ControlsOf(p).OfType<Button>().First(b => b.Text == label);
        if (!btn.CanSelect)
            throw new Exception("Button unreachable " + label);
        btn.PerformClick();
        DateTime limit = DateTime.UtcNow.AddSeconds(10);
        while (p.Busy && DateTime.UtcNow < limit)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        if (p.Busy)
            throw new TimeoutException(label);
        Application.DoEvents();
    }

    static void UIFlows(MainWindow w)
    {
        var p = OpenTool(w, "文本清理");
        Field<TextBox>(p, "input").Text = "  A  \r\n\r\n B";
        Press(p, "处理文字");
        Is(Field<TextBox>(p, "output").Text == "A\r\nB", "native UI text cleanup");
        p = OpenTool(w, "多人分账");
        Press(p, "载入示例");
        Is(Field<TextBox>(p, "output").Text.Contains("294.50"), "native UI sample split");
        p = OpenTool(w, "购物比单价");
        Press(p, "载入示例");
        Is(Field<ListView>(p, "ranking").Items.Count == 4, "native UI compares sample offers");
        p = OpenTool(w, "常用短语");
        Field<TextBox>(p, "title").Text = "验收模板";
        Field<TextBox>(p, "body").Text = "你好，{{称呼}}";
        Press(p, "保存短语");
        Is(
            File.Exists(Path.Combine(LocalRecordFile.DirectoryPath, "phrases.xml"))
                && Field<ListView>(p, "grid").Items.Count == 1,
            "native UI saves phrase to isolated data directory"
        );
        p = OpenTool(w, "一周买菜");
        Press(p, "加入这一天");
        Is(Field<ListView>(p, "basket").Items.Count == 3, "native UI meal schedule builds basket");
        p = OpenTool(w, "多表合并");
        p.ReceiveFiles(new[] { Path.Combine(root, "one.csv"), Path.Combine(root, "two.tsv") });
        Press(p, "合并并预览");
        Is(Field<ListView>(p, "preview").Items.Count == 2, "file drop route to merged preview");
        p = OpenTool(w, "版本对照");
        Field<TextBox>(p, "a").Text = "旧的";
        Field<TextBox>(p, "b").Text = "新的";
        Press(p, "对照两版");
        Is(Field<RichTextBox>(p, "result").Text.Contains("新的"), "native diff renders colored Unicode");
        LastUIFlows(w);
    }
}
