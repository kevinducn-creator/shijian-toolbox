using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Shijian;

internal static partial class Verify
{
    static int count;
    static string root;
    static readonly CancellationToken T = CancellationToken.None;

    internal class Quiet : IProgress<string>
    {
        public void Report(string s) { }
    }

    static readonly Quiet Progress = new Quiet();

    static void Is(bool condition, string what)
    {
        if (!condition)
            throw new Exception("FAILED " + what);
        count++;
        Console.WriteLine("PASS " + what);
    }

    static void Reject(Action action, string what)
    {
        try
        {
            action();
        }
        catch
        {
            Is(true, what);
            return;
        }
        throw new Exception("Expected failure: " + what);
    }

    static byte[] SamplePdf()
    {
        var data = new StringBuilder("%PDF-1.4\n");
        string draw = "0 0.5 0 rg 0 0 100 200 re f\n";
        string[] objects =
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 200] /Resources << >> /Contents 5 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << >> /Contents 5 0 R >>",
            "<< /Length " + draw.Length + " >>\nstream\n" + draw + "endstream",
        };
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(data.Length);
            data.Append((i + 1) + " 0 obj\n" + objects[i] + "\nendobj\n");
        }
        int xref = data.Length;
        data.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (var o in offsets)
            data.Append(o.ToString("D10") + " 00000 n \n");
        data.Append("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
        return Encoding.ASCII.GetBytes(data.ToString());
    }

    static void Docs()
    {
        var path = Path.Combine(root, "两页.pdf");
        File.WriteAllBytes(path, SamplePdf());
        var doc = NativeDocs.OpenPdf(path, T).GetAwaiter().GetResult();
        Is(doc.PageCount == 2, "WinRT loads two pages");
        var page = Path.Combine(root, "页面.png");
        NativeDocs.Render(doc, 2, 600, page, T).GetAwaiter().GetResult();
        using (var check = new Bitmap(page))
            Console.WriteLine("PDF " + check.Size + " " + check.GetPixel(15, 40));
        using (var im = new Bitmap(page))
            Is(im.Size == new Size(600, 300) && im.GetPixel(15, 40).G > 80, "PDF page 2 real PNG pixels");
        Is(NativeDocs.PageRange("2，1-2", 2).SequenceEqual(new[] { 2, 1 }), "page order and deduplication");
        Reject(() => NativeDocs.PageRange("2-1", 2), "reject backward range");
        string shot = Path.Combine(root, "OCR.png");
        using (var bmp = new Bitmap(1000, 200))
        using (var g = Graphics.FromImage(bmp))
        using (var font = new Font("Microsoft YaHei UI", 48))
        {
            g.Clear(Color.White);
            g.DrawString("生活工具 12345", font, Brushes.Black, 10, 20);
            bmp.Save(shot, ImageFormat.Png);
        }
        var langs = Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages;
        Console.WriteLine("OCR: " + String.Join(",", langs.Select(l => l.LanguageTag)));
        if (langs.Count > 0)
        {
            var recognized = NativeDocs.ReadImage(shot, langs[0].LanguageTag, T).GetAwaiter().GetResult();
            Console.WriteLine(recognized);
            Is(recognized.Replace(" ", "").Contains("12345"), "recognize real screenshot");
        }
    }

    static void Images()
    {
        string a = Path.Combine(root, "A.png"),
            b = Path.Combine(root, "B.png");
        using (var bmp = new Bitmap(800, 400))
        {
            var rng = new Random(42);
            for (int y = 0; y < 400; y++)
            for (int x = 0; x < 800; x++)
                bmp.SetPixel(x, y, Color.FromArgb(rng.Next(0x1000000) | unchecked((int)0xff000000)));
            bmp.Save(a, ImageFormat.Png);
            Size dims;
            byte[] jpeg = Pictures.FitJpeg(bmp, 1000, 8, T, out dims);
            using (var im = Image.FromStream(new MemoryStream(jpeg)))
                Is(
                    jpeg.Length <= 8192 && im.Size == dims && dims.Width < 800,
                    "JPEG <= 8 KiB, reduced resolution"
                );
        }
        using (var bmp = new Bitmap(160, 240))
        {
            using (var g = Graphics.FromImage(bmp))
                g.Clear(Color.Navy);
            bmp.Save(b, ImageFormat.Png);
        }
        using (var merged = Pictures.Join(new[] { a, b }, 200, 1, 8, false, T, Progress))
            Is(
                merged.Size == new Size(200, 408)
                    && merged.GetPixel(100, 104).R == 255
                    && merged.GetPixel(100, 200).B > 100,
                "long image order, aspect ratio and gap"
            );
        using (var merged = Pictures.Join(new[] { a, b }, 200, 3, 8, true, T, Progress))
            Is(merged.Size == new Size(408, 150), "two-tile contact sheet");
        Reject(() => Pictures.CheckSize(30000, 30000), "oversize guard");
    }

    static void FileWork()
    {
        var dir = Path.Combine(root, "files");
        Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, "原件.txt"),
            b = Path.Combine(dir, "副本.txt"),
            c = Path.Combine(dir, "别的.txt");
        File.WriteAllText(a, "abcd");
        File.Copy(a, b);
        File.WriteAllText(c, "dcba");
        var plan = Naming.Plan(new[] { a, b }, "{序号}_{原名}", "件", "稿", 7, 3);
        Is(plan[0].Name == "007_原稿.txt" && plan[1].Error == null, "rename tokens and literal replacement");
        Is(
            Naming.Plan(new[] { a, b }, "同名", "", "", 1, 3).All(e => e.Error != null),
            "name collision preview"
        );
        Is(Naming.Plan(new[] { a }, "NUL", "", "", 1, 2)[0].Error != null, "Windows reserved names");
        var dupe = Duplicates.Scan(dir, 1, T, Progress);
        Is(
            dupe.Seen == 3
                && dupe.Groups.Count == 1
                && dupe.Groups[0].Count == 2
                && !dupe.Groups[0].Contains(c),
            "SHA-256 filters equal-size different content"
        );
        Reject(
            () =>
                Files.Atomic(
                    a,
                    s =>
                    {
                        s.WriteByte(0);
                        throw new IOException("test");
                    },
                    true
                ),
            "atomic failed write"
        );
        Is(
            File.ReadAllText(a) == "abcd" && Directory.GetFiles(dir).Length == 3,
            "failed output preserves source and removes temp"
        );
        var x = new CancellationToken(true);
        string outPath = Path.Combine(dir, "cancelled.txt");
        Reject(() => Naming.Copy(a, outPath, x), "cancel copy");
        Is(!File.Exists(outPath), "no partial copy");
    }

    static void TextAndMoney()
    {
        Is(
            TextWork.Clean(
                " Ａ\t B \r\n\r\nA B",
                Cleaning.Trim | Cleaning.Width | Cleaning.Spaces | Cleaning.Empty | Cleaning.Distinct
            ) == "A B",
            "clean order, stable dedup"
        );
        bool coarse;
        var diff = LineDiff.Compare("a\nb\nc", "a\nX\nc\nz", false, T, out coarse);
        Is(
            diff.Count == 3 && diff[0].Old == 2 && diff[1].New == 2 && diff[2].New == 4,
            "line numbers after replace and append"
        );
        var rng = new Random(59);
        for (int run = 0; run < 500; run++)
        {
            var a = Enumerable.Range(0, rng.Next(1, 25)).Select(i => rng.Next(8).ToString()).ToArray();
            var b = Enumerable.Range(0, rng.Next(1, 25)).Select(i => rng.Next(8).ToString()).ToArray();
            var changes = LineDiff.Compare(String.Join("\n", a), String.Join("\n", b), false, T, out coarse);
            var list = a.ToList();
            foreach (var c in changes.Where(k => k.Kind == '-').Reverse())
                list.RemoveAt(c.Old - 1);
            foreach (var c in changes.Where(k => k.Kind == '+'))
                list.Insert(c.New - 1, c.Text);
            if (!list.SequenceEqual(b))
                throw new Exception("diff reconstruction failed");
        }
        Is(true, "500 random diff reconstructions");
        var entries = new List<Expense>
        {
            new Expense
            {
                Item = "tea",
                Payer = "小周",
                Amount = "10.00",
            },
            new Expense
            {
                Payer = "林林",
                Amount = "0.01",
                Who = "小周，林林",
            },
        };
        var result = Ledger.Settle("阿宁，小周，林林", entries);
        Is(
            result.Contains("合计 ¥10.01")
                && result.Contains("阿宁 → 小周    ¥3.34")
                && result.Contains("林林 → 小周    ¥3.33"),
            "settlement to the cent, subgroup"
        );
        var saved = Path.Combine(root, "账本.sjtrip");
        Ledger.Save(saved, "阿宁，小周，林林", entries);
        string roster;
        var loaded = Ledger.Load(saved, out roster);
        Is(Ledger.Settle(roster, loaded) == result, "trip save / load round trip");
        Reject(() => Ledger.Settle("A,A", entries), "invalid member set");
    }

    static void UIConstruction()
    {
        Application.EnableVisualStyles();
        using (var win = new MainWindow())
        {
            var preview = Environment.GetEnvironmentVariable("SHIJIAN_TEST_PREVIEW");
            win.ShowInTaskbar = false;
            win.Opacity = 0;
            Exception failure = null;
            win.Shown += (sender, args) =>
                win.BeginInvoke(
                    (Action)(
                        () =>
                        {
                            try
                            {
                                if (!String.IsNullOrEmpty(preview))
                                {
                                    Directory.CreateDirectory(preview);
                                    Snapshot(win, Path.Combine(preview, "home.png"));
                                }
                                foreach (var tool in win.Catalog)
                                {
                                    win.OpenTool(tool);
                                    if (!String.IsNullOrEmpty(preview))
                                    {
                                        Application.DoEvents();
                                        Snapshot(win, Path.Combine(preview, tool.Name + ".png"));
                                    }
                                }
                                Is(true, win.Catalog.Count + " native pages constructed");
                                UIFlows(win);
                            }
                            catch (Exception err)
                            {
                                failure = err;
                            }
                            finally
                            {
                                Application.ExitThread();
                            }
                        }
                    )
                );
            Application.Run(win);
            if (failure != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    static void Snapshot(Form win, string path)
    {
        using (var bmp = new Bitmap(win.Width, win.Height))
        {
            win.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(path, ImageFormat.Png);
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        Bundled.Install();
        Console.OutputEncoding = new UTF8Encoding(false);
        root = Path.Combine(Path.GetTempPath(), "sj-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        AppDomain.CurrentDomain.SetData("Shijian.TestData", Path.Combine(root, "userdata"));
        try
        {
            if (args.Contains("--transfer-only"))
            {
                TransferChecks();
                return 0;
            }
            Docs();
            Images();
            FileWork();
            TextAndMoney();
            More();
            UIConstruction();
            Console.WriteLine(count + " checks passed");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static partial void More();
}
