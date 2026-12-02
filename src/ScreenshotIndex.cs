using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using Windows.Media.Ocr;

namespace Shijian
{
    internal class ScreenshotBuild
    {
        public int New,
            Reused,
            Failures,
            SkippedLinks;
        public bool Partial;
        public XElement Index;
        public List<string> Issues = new List<string>();
    }

    internal static class ScreenshotIndex
    {
        public static XElement Load(string file)
        {
            using (
                var r = XmlReader.Create(
                    file,
                    new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null,
                        MaxCharactersInDocument = 64000000,
                    }
                )
            )
            {
                var doc = XElement.Load(r);
                if (
                    doc.Name != "shijian-ocr"
                    || (string)doc.Attribute("version") != "1"
                    || !Path.IsPathRooted((string)doc.Attribute("root") ?? "")
                )
                    throw new InvalidDataException("无效的截图索引。");
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in doc.Elements("image"))
                {
                    string rel = (string)e.Attribute("path");
                    if (
                        String.IsNullOrEmpty(rel)
                        || rel.Split('\\', '/').Any(s => !Naming.SafeName(s))
                        || !keys.Add(rel)
                    )
                        throw new InvalidDataException("索引中包含无效或重复的图片路径。");
                }
                return doc;
            }
        }

        public static async Task<ScreenshotBuild> Build(
            string folder,
            string language,
            string output,
            XElement previous,
            bool force,
            CancellationToken t,
            IProgress<string> p
        )
        {
            var report = new ScreenshotBuild();
            string root = Folders.Root(folder);
            var index = new XElement(
                "shijian-ocr",
                new XAttribute("version", 1),
                new XAttribute("root", root),
                new XAttribute("language", language)
            );
            report.Index = index;
            var cached = (
                previous != null
                && String.Equals((string)previous.Attribute("root"), root, StringComparison.OrdinalIgnoreCase)
                && (string)previous.Attribute("language") == language
                    ? previous.Elements("image")
                    : Enumerable.Empty<XElement>()
            ).ToDictionary(e => (string)e.Attribute("path"), StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (
                    var file in Duplicates
                        .Walk(root, report.Issues.Add, () => report.SkippedLinks++, t)
                        .Where(Pictures.Accepts)
                )
                {
                    t.ThrowIfCancellationRequested();
                    var rel = file.Substring(root.Length);
                    XElement old;
                    cached.TryGetValue(rel, out old);
                    try
                    {
                        var info = new FileInfo(file);
                        long size = info.Length,
                            time = info.LastWriteTimeUtc.Ticks;
                        if (
                            !force
                            && old != null
                            && (long)old.Attribute("length") == size
                            && (long)old.Attribute("time") == time
                            && old.Attribute("error") == null
                        )
                        {
                            var verified = new XElement(old);
                            verified.SetAttributeValue("unchecked", null);
                            index.Add(verified);
                            seen.Add(rel);
                            report.Reused++;
                            continue;
                        }
                        p.Report("正在识别 " + rel + "   ·   已识别 " + report.New + " 张");
                        string text = await NativeDocs.ReadImage(file, language, t);
                        index.Add(
                            new XElement(
                                "image",
                                new XAttribute("path", rel),
                                new XAttribute("length", size),
                                new XAttribute("time", time),
                                new XElement("text", text)
                            )
                        );
                        report.New++;
                        seen.Add(rel);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        report.Failures++;
                        report.Issues.Add(rel + " · " + ex.Message);
                        index.Add(
                            new XElement(
                                "image",
                                new XAttribute("path", rel),
                                new XAttribute("length", -1),
                                new XAttribute("time", 0),
                                new XAttribute("error", ex.Message)
                            )
                        );
                        seen.Add(rel);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                report.Partial = true;
            }
            if (report.Partial || report.Issues.Count > 0)
                foreach (var pair in cached.Where(e => !seen.Contains(e.Key)))
                {
                    var copy = new XElement(pair.Value);
                    copy.SetAttributeValue("unchecked", true);
                    index.Add(copy);
                }
            index.SetAttributeValue("partial", report.Partial);
            index.SetAttributeValue("updated", DateTime.UtcNow.ToString("o"));
            Files.Atomic(output, stream => index.Save(stream), true);
            return report;
        }

        public static IEnumerable<XElement> Find(XElement index, string needle)
        {
            return index
                .Elements("image")
                .Where(e =>
                    ((string)e.Attribute("path") + "\n" + (string)e.Element("text")).IndexOf(
                        needle,
                        StringComparison.OrdinalIgnoreCase
                    ) >= 0
                );
        }
    }

    internal class ScreenshotSearchPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            location.Text = files[0];
        }

        readonly TextBox location,
            query,
            body;
        readonly ComboBox language;
        readonly List<string> tags = new List<string>();
        readonly ListView grid;
        readonly CheckBox force;
        readonly Button update;
        XElement index;
        string currentFile;

        public ScreenshotSearchPage()
            : base(
                "截图资料库",
                "为选定目录的截图建立可搜索的文字索引。索引含识别原文，保存到你选择的位置，再次更新时可跳过未改动的图片。"
            )
        {
            location = new TextBox { Width = 310 };
            language = UI.Combo("系统默认");
            tags.Add("");
            foreach (var l in OcrEngine.AvailableRecognizerLanguages)
            {
                language.Items.Add(l.NativeName);
                tags.Add(l.LanguageTag);
            }
            Add(
                UI.Bar(
                    UI.Label("图片目录"),
                    location,
                    UI.Button(
                        "选择…",
                        () =>
                        {
                            var f = UI.PickFolder("选择截图目录");
                            if (f != null)
                                location.Text = f;
                        }
                    ),
                    language
                )
            );
            force = new CheckBox
            {
                Text = "全部重新识别",
                AutoSize = true,
                Margin = new Padding(0, 8, 4, 0),
            };
            update = UI.Button("更新当前索引", async () => await Build(true));
            update.Enabled = false;
            Add(
                UI.Bar(
                    UI.Button("生成新索引", async () => await Build(false), true),
                    UI.Button("打开索引", Open),
                    update,
                    force
                )
            );
            query = new TextBox { Width = 250 };
            Add(UI.Bar(UI.Label("查找文字或文件名"), query));
            grid = UI.Grid("图片", 220, "匹配片段", 450);
            Add(grid, 52);
            body = UI.Editor(true);
            Add(body, 48);
            Add(UI.Bar(UI.Button("复制整段原文", () => Copy(body.Text)), UI.Button("查看原图", Preview)));
            query.TextChanged += (s, e) => Filter();
            grid.SelectedIndexChanged += (s, e) =>
            {
                var x = Selected();
                body.Text = x == null ? "" : (string)x.Element("text") ?? (string)x.Attribute("error");
            };
            grid.DoubleClick += (s, e) => Preview();
        }

        XElement Selected()
        {
            return grid.SelectedItems.Count == 0 ? null : (XElement)grid.SelectedItems[0].Tag;
        }

        void Open()
        {
            var f = UI.PickFiles("截图文字索引|*.sjocr", false);
            if (f.Length == 0)
                return;
            var doc = ScreenshotIndex.Load(f[0]);
            Attach(f[0], doc);
        }

        void Attach(string file, XElement doc)
        {
            currentFile = file;
            index = doc;
            location.Text = (string)doc.Attribute("root");
            int lang = tags.IndexOf((string)doc.Attribute("language"));
            language.SelectedIndex = Math.Max(0, lang);
            update.Enabled = true;
            Filter();
        }

        void Filter()
        {
            grid.BeginUpdate();
            try
            {
                grid.Items.Clear();
                body.Clear();
                if (index == null)
                    return;
                string q = query.Text.Trim();
                int n = 0;
                foreach (var e in ScreenshotIndex.Find(index, q))
                {
                    if (++n > 2000)
                        continue;
                    string text = ((string)e.Element("text") ?? (string)e.Attribute("error") ?? "")
                        .Replace('\r', ' ')
                        .Replace('\n', ' ');
                    int hit =
                        q.Length == 0 ? 0 : Math.Max(0, text.IndexOf(q, StringComparison.OrdinalIgnoreCase));
                    int start = Math.Max(0, hit - 20);
                    UI.AddRow(
                        grid,
                        e,
                        (string)e.Attribute("path"),
                        (e.Attribute("unchecked") != null ? "[待核对] " : "")
                            + text.Substring(start, Math.Min(100, text.Length - start))
                    );
                }
                State.Text =
                    n
                    + " 张匹配"
                    + (n > 2000 ? "   ·   显示前 2000 张" : "")
                    + (
                        String.Equals((string)index.Attribute("partial"), "true")
                            ? "   ·   此索引仍可继续更新"
                            : ""
                    );
            }
            finally
            {
                grid.EndUpdate();
            }
        }

        void Preview()
        {
            var e = Selected();
            if (e == null)
                return;
            string p = Path.Combine((string)index.Attribute("root"), (string)e.Attribute("path"));
            using (var img = Pictures.Load(p))
            using (
                var form = new Form
                {
                    Text = Path.GetFileName(p),
                    Width = 850,
                    Height = 640,
                    StartPosition = FormStartPosition.CenterParent,
                }
            )
            {
                form.Controls.Add(
                    new PictureBox
                    {
                        Dock = DockStyle.Fill,
                        Image = img,
                        SizeMode = PictureBoxSizeMode.Zoom,
                    }
                );
                form.ShowDialog(this);
            }
        }

        async Task Build(bool existing)
        {
            var folder = location.Text.Trim().Trim('"');
            if (!Directory.Exists(folder))
            {
                State.Text = "请先选择可访问的截图目录";
                return;
            }
            if (
                existing
                && !String.Equals(
                    Folders.Root(folder),
                    (string)index.Attribute("root"),
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                State.Text = "新的图片目录请使用「生成新索引」";
                return;
            }
            string output = existing ? currentFile : UI.SaveAs("截图索引.sjocr", "截图文字索引|*.sjocr");
            if (output == null)
                return;
            string lang = tags[language.SelectedIndex];
            bool all = force.Checked;
            XElement previous = existing ? index : null;
            await Run(
                async (t, p) =>
                {
                    var r = await Task.Run(
                        () => ScreenshotIndex.Build(folder, lang, output, previous, all, t, p)
                    );
                    Attach(output, r.Index);
                    if (r.Issues.Count > 0)
                        ReportView.Show(this, "未能读取的项目", r.Issues);
                    return (r.Partial ? "已取消并保存进度" : "索引已保存")
                        + "   ·   识别 "
                        + r.New
                        + "，复用 "
                        + r.Reused
                        + "，失败 "
                        + r.Failures;
                }
            );
        }
    }
}
