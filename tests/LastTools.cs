using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Xml.Linq;
using Shijian;

internal static partial class Verify
{
    static partial void FinalChecks()
    {
        WeeklyTest();
        PackingTest();
        ScanTest();
        LaunchChecks();
    }

    static void WeeklyTest()
    {
        var date = new DateTime(2026, 1, 1);
        var doc = new XElement(
            "worklog",
            WeeklyNotes.Entry("a", date, "搬家", "工作进展", "已量尺寸\n记在图上", 40),
            WeeklyNotes.Entry("b", new DateTime(2025, 12, 29), "搬家", "工作进展", "列清单", 25),
            WeeklyNotes.Entry("c", new DateTime(2026, 1, 4), "学习", "待推进", "整理资料", 0),
            WeeklyNotes.Entry("d", new DateTime(2026, 1, 5), "下周", "工作进展", "排除内容", 30)
        );
        var focus = new XElement(
            "focus",
            new XElement(
                "session",
                new XAttribute("end", date.AddHours(19).ToUniversalTime().Ticks),
                new XAttribute("kind", "专注"),
                new XAttribute("minutes", 25)
            )
        );
        string text = WeeklyNotes.Make(doc, focus, date, true);
        Is(
            text.Contains("2025-12-29 至 2026-01-04")
                && text.Contains("1 小时 5 分钟")
                && text.Contains("1 轮，共 25 分钟")
                && !text.Contains("排除内容"),
            "weekly report spans calendar year, excludes next week and separates focus from hours"
        );
        Is(
            text.IndexOf("列清单") < text.IndexOf("已量尺寸")
                && !WeeklyNotes.Make(doc, null, date, false).Contains("12-29 ·"),
            "weekly report sorts within a project and optionally hides entry dates"
        );
    }

    static void PackingTest()
    {
        var trip = Packing.Trip("度假 <明细>", 2, null);
        var normal = trip.Elements("item").First(x => !(bool)x.Attribute("oneway"));
        var snack = trip.Elements("item").First(x => (bool)x.Attribute("oneway"));
        Packing.Check(normal, false, true);
        Packing.Check(snack, false, true);
        Is(Packing.Stage(trip, true).Count == 1, "return list includes only packed nonconsumables");
        Packing.Check(normal, true, true);
        var copy = Packing.Trip("假期二", 3, trip);
        Is(
            copy.Elements("item").Count() == trip.Elements("item").Count()
                && !Packing.Stage(copy, true).Any()
                && (bool)normal.Attribute("back"),
            "copying trip resets checklist without changing original"
        );
        var html = Packing.Html(trip, true);
        Is(
            html.Contains("&lt;明细&gt;") && html.Contains("checked") && !html.Contains("路上零食"),
            "offline checklist exports stage and escaped names"
        );
        Packing.Check(normal, false, false);
        Is(!(bool)normal.Attribute("back"), "unpacking removes stale return check");
    }

    static void ScanTest()
    {
        using (var b = new Bitmap(160, 120, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(b))
            {
                g.Clear(Color.White);
                g.FillRectangle(Brushes.Navy, 61, 41, 30, 26);
            }
            var corners = new[]
            {
                new PointF(17, 8),
                new PointF(145, 18),
                new PointF(128, 109),
                new PointF(25, 100),
            };
            var m = new PaperMap(corners);
            var uv = new[] { new PointF(0, 0), new PointF(1, 0), new PointF(1, 1), new PointF(0, 1) };
            bool ok = true;
            for (int i = 0; i < 4; i++)
            {
                double x,
                    y;
                m.Source(uv[i].X, uv[i].Y, out x, out y);
                ok &= Math.Abs(x - corners[i].X) < .001 && Math.Abs(y - corners[i].Y) < .001;
            }
            Is(ok, "projective inverse mapping lands on all four paper corners");
            var full = new[] { new PointF(0, 0), new PointF(159, 0), new PointF(159, 119), new PointF(0, 119) };
            using (var color = DeskScan.Render(b, full, 0, 160, 0, T))
                Is(
                    color.Size == b.Size && color.GetPixel(72, 52).ToArgb() == Color.Navy.ToArgb(),
                    "scan identity warp preserves source colors"
                );
            using (var mono = DeskScan.Render(b, corners, 1, 297, 2, T))
                Is(
                    mono.Size == new Size(210, 297)
                        && mono.GetPixel(105, 148).ToArgb() == Color.Black.ToArgb()
                        && mono.GetPixel(8, 7).ToArgb() == Color.White.ToArgb(),
                    "A4 scan binarizes document under perspective correction"
                );
            Reject(
                () => new PaperMap(new[] { full[0], full[2], full[1], full[3] }),
                "crossed paper corners are rejected"
            );
        }
    }

    static void LastUIFlows(MainWindow w)
    {
        var p = OpenTool(w, "随手写草稿");
        Field<TextBox>(p, "title").Text = "测试写作";
        Field<TextBox>(p, "body").Text = "存下一段";
        Press(p, "留一个版本");
        Is(
            DraftFile
                .Index(DraftFile.Folder, new System.Collections.Generic.List<string>())
                .Any(x => x.Title == "测试写作"),
            "native draft editor saves a checkpoint"
        );
        p = OpenTool(w, "工作流水与周报");
        Field<TextBox>(p, "project").Text = "工具箱";
        Field<TextBox>(p, "body").Text = "完成验收";
        Press(p, "保存记录");
        Field<TabControl>(p, "tabs").SelectedIndex = 1;
        Is(
            Field<TextBox>(p, "report").Text.Contains("完成验收"),
            "weekly report generated through native page"
        );
        p = OpenTool(w, "出发与返程清单");
        Field<TextBox>(p, "title").Text = "上海出差";
        Press(p, "创建清单");
        var list = Field<ListView>(p, "list");
        list.Items[0].Checked = true;
        Field<ComboBox>(p, "stage").SelectedIndex = 1;
        Is(list.Items.Count == 1 && !list.Items[0].Checked, "native packing check carried into return stage");
        p = OpenTool(w, "聊天文字脱敏");
        Field<TextBox>(p, "input").Text = "邮箱 demo@example.test";
        Press(p, "生成脱敏预览");
        Is(Field<TextBox>(p, "output").Text == "邮箱 【邮箱1】", "native redaction preview");
        p = OpenTool(w, "图片改动对照");
        p.ReceiveFiles(new[] { Path.Combine(root, "pixel-a.png"), Path.Combine(root, "pixel-b.png") });
        Press(p, "生成对照");
        Is(Field<Button>(p, "export").Enabled, "native image compare creates exportable difference map");
        p = OpenTool(w, "二维码互传");
        Field<TextBox>(p, "text").Text = "待发网址";
        Field<ComboBox>(p, "mode").SelectedIndex = 1;
        Is(
            !Field<TextBox>(p, "text").Visible && Field<FlowLayoutPanel>(p, "wifi").Visible,
            "Wi-Fi mode exposes network fields"
        );
        Field<ComboBox>(p, "mode").SelectedIndex = 0;
        Is(Field<TextBox>(p, "text").Text == "待发网址", "switching QR modes preserves input");
        w.OpenLaunch(LaunchFiles.Resolve(new[] { "--tool", "随手写草稿" }));
        Is(w.Text.StartsWith("随手写草稿"), "shortcut opens requested tool directly");
        SmallWindow(w);
        using (var dialog = new GuideDialog(w))
            Is(
                ControlsOf(dialog).OfType<TabPage>().Count() == 3,
                "native help, personal backup and license tabs"
            );
    }

    static void SmallWindow(MainWindow w)
    {
        float scale = DpiLayout.ScaleFor(w);
        var old = w.Size;
        w.Size = new Size((int)(840 * scale), (int)(580 * scale));
        Application.DoEvents();
        foreach (var entry in w.Catalog)
        {
            w.OpenTool(entry);
            Application.DoEvents();
            var p = ControlsOf(w).OfType<Page>().First(x => x.Visible);
            var bounds = p.RectangleToScreen(p.ClientRectangle);
            foreach (var b in ControlsOf(p).OfType<Button>().Where(x => x.Visible))
            {
                var r = b.RectangleToScreen(b.ClientRectangle);
                if (r.Top >= bounds.Bottom || r.Left >= bounds.Right)
                    throw new Exception("Unreachable compact window button " + entry.Name + " " + b.Text);
            }
        }
        w.Size = old;
        Is(true, "compact window keeps actions reachable on every page");
    }
}
