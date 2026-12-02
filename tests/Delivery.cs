using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Shijian;

internal static partial class Verify
{
    static partial void DeliveryChecks()
    {
        ParcelCheck();
        PixelsCheck();
        FinalChecks();
    }

    static partial void FinalChecks();

    static void ParcelCheck()
    {
        string folder = Path.Combine(root, "交接");
        Directory.CreateDirectory(Path.Combine(folder, "一 组"));
        Directory.CreateDirectory(Path.Combine(folder, ".draft"));
        File.WriteAllText(Path.Combine(folder, "一 组", "数据#1 & 2.txt"), "一行内容");
        File.WriteAllText(Path.Combine(folder, ".draft", "hidden.txt"), "hidden");
        File.WriteAllText(Path.Combine(folder, "README.txt"), "介绍");
        var list = Parcels.Scan(folder, T, Progress);
        Is(list.Items.Count == 2 && list.Skipped == 1, "handover scanner excludes hidden work folders");
        var outpath = Path.Combine(root, "交接.zip");
        Parcels.Pack(outpath, list.Items, "<标题>", "备注 {{ROWS}}", T, Progress);
        using (var z = ZipFile.OpenRead(outpath))
        {
            string html;
            using (var r = new StreamReader(z.GetEntry("打开目录.html").Open()))
                html = r.ReadToEnd();
            Is(
                z.Entries.Count == 3
                    && html.Contains("&lt;标题&gt;")
                    && html.Contains("备注 {{ROWS}}")
                    && html.Contains(
                        "files/" + Uri.EscapeDataString("一 组") + "/" + Uri.EscapeDataString("数据#1 & 2.txt")
                    )
                    && !html.Contains(root),
                "portable index escapes filename, headings and exposes only relative links"
            );
            using (var r = new StreamReader(z.GetEntry("files/一 组/数据#1 & 2.txt").Open()))
                Is(r.ReadToEnd() == "一行内容", "packed originals match sources");
        }
        byte[] before = File.ReadAllBytes(outpath);
        File.AppendAllText(list.Items[0].Path, "更改");
        Reject(() => Parcels.Pack(outpath, list.Items, "x", "", T, Progress), "handover detects source change");
        Is(before.SequenceEqual(File.ReadAllBytes(outpath)), "cancelled or failed ZIP preserves prior output");
    }

    static void PixelsCheck()
    {
        string a = Path.Combine(root, "pixel-a.png"),
            b = Path.Combine(root, "pixel-b.png");
        using (var im = new Bitmap(18, 24))
        {
            using (var g = Graphics.FromImage(im))
                g.Clear(Color.White);
            im.Save(a, ImageFormat.Png);
            im.SetPixel(5, 8, Color.FromArgb(120, 255, 255, 255));
            im.SetPixel(15, 12, Color.FromArgb(255, 255, 250, 255));
            im.Save(b, ImageFormat.Png);
        }
        using (var cmp = PixelComparison.Compare(a, b, false, 0, T))
            Is(
                cmp.Total == 432 && cmp.Changed == 2 && cmp.Bounds == new Rectangle(5, 8, 11, 5),
                "exact image and alpha channel differences with bounding box"
            );
        using (var cmp = PixelComparison.Compare(a, b, false, 10, T))
            Is(
                cmp.Changed == 1 && cmp.Bounds.Location == new Point(5, 8),
                "tolerance suppresses small color difference"
            );
        using (var im = new Bitmap(20, 20))
        {
            using (var g = Graphics.FromImage(im))
                g.Clear(Color.White);
            im.Save(b, ImageFormat.Png);
        }
        using (var cmp = PixelComparison.Compare(a, b, false, 0, T))
            Is(cmp.Changed == 112 && cmp.Total == 472, "image union excludes coordinates outside both images");
        using (var cmp = PixelComparison.Compare(a, a, false, 0, T))
            Is(cmp.Changed == 0 && cmp.Bounds.IsEmpty, "identical image has no changed pixel");
    }
}
