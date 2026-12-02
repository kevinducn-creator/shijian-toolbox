using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal class CardDesign
    {
        public string Title,
            Body,
            Byline;
        public int Theme,
            Mode,
            FontSize,
            Height;
        public const int Width = 1080,
            Padding = 76;
        public List<string> TitleLines;
        public List<List<string>> Pages = new List<List<string>>();
        public int BodyTop
        {
            get { return TitleLines.Count == 0 ? 100 : 108 + TitleLines.Count * 78 + 40; }
        }
        public int LineHeight
        {
            get { return (int)Math.Ceiling(FontSize * 1.58); }
        }

        static bool Latin(char c)
        {
            return c <= 127 && (Char.IsLetterOrDigit(c) || "._@/-'".IndexOf(c) >= 0);
        }

        static IEnumerable<string> Tokens(string line)
        {
            var e = StringInfo.GetTextElementEnumerator(line);
            var latin = new StringBuilder();
            while (e.MoveNext())
            {
                var s = e.GetTextElement();
                if (s.Length == 1 && Latin(s[0]))
                {
                    latin.Append(s);
                    continue;
                }
                if (latin.Length > 0)
                {
                    yield return latin.ToString();
                    latin.Clear();
                }
                yield return s == "\t" ? "    " : s;
            }
            if (latin.Length > 0)
                yield return latin.ToString();
        }

        static List<string> Wrap(Graphics g, string text, Font font, int width, StringFormat fmt)
        {
            var result = new List<string>();
            var widths = new Dictionary<string, float>();
            Func<string, float> measure = s =>
            {
                float w;
                if (!widths.TryGetValue(s, out w))
                    widths[s] = w = g.MeasureString(s, font, 100000, fmt).Width;
                return w;
            };
            foreach (var raw in TextWork.Lines(text))
            {
                var line = new StringBuilder();
                float used = 0;
                foreach (var token in Tokens(raw))
                {
                    float amount = measure(token);
                    if (amount <= width)
                    {
                        if (used + amount > width && line.Length > 0)
                        {
                            result.Add(line.ToString().TrimEnd());
                            line.Clear();
                            used = 0;
                        }
                        if (line.Length == 0 && token == " ")
                            continue;
                        line.Append(token);
                        used += amount;
                    }
                    else
                    {
                        foreach (char ch in token)
                        {
                            float w = measure(ch.ToString());
                            if (used + w > width && line.Length > 0)
                            {
                                result.Add(line.ToString());
                                line.Clear();
                                used = 0;
                            }
                            line.Append(ch);
                            used += w;
                        }
                    }
                }
                result.Add(line.ToString().TrimEnd());
            }
            return result;
        }

        public static CardDesign Make(string title, string body, string byline, int mode, int theme, int size)
        {
            if (String.IsNullOrWhiteSpace(body))
                throw new ArgumentException("请填写要分享的正文。");
            if (body.Length > 40000 || title.Length > 180)
                throw new ArgumentException("每次支持 4 万字正文和 180 字标题。");
            var d = new CardDesign
            {
                Title = title.Trim(),
                Body = body,
                Byline = byline.Trim(),
                Theme = theme,
                Mode = mode,
                FontSize = size,
            };
            using (var bmp = new Bitmap(4, 4))
            using (var g = Graphics.FromImage(bmp))
            using (var tf = new Font("Microsoft YaHei UI", 54, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var bf = new Font("Microsoft YaHei UI", size, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                const int width = Width - 2 * Padding - 4;
                d.TitleLines = Wrap(g, d.Title, tf, width, fmt);
                var lines = Wrap(g, body, bf, width, fmt);
                int height = mode == 1 ? 1920 : 1440,
                    footer = 132;
                if (mode == 2)
                {
                    height = Math.Max(680, d.BodyTop + lines.Count * d.LineHeight + footer);
                    if (height > 16000)
                        throw new ArgumentException("单张长图超过 16000 像素，请选择分页样式。");
                }
                int per = (height - d.BodyTop - footer) / d.LineHeight;
                if (per < 1)
                    throw new ArgumentException("标题占用过多空间，请缩短标题。");
                d.Height = height;
                for (int i = 0; i < lines.Count; i += per)
                    d.Pages.Add(lines.Skip(i).Take(per).ToList());
                return d;
            }
        }

        public Bitmap Draw(int page)
        {
            Color paper = new[]
            {
                Color.FromArgb(248, 246, 237),
                Color.FromArgb(28, 41, 46),
                Color.FromArgb(231, 241, 234),
            }[Theme];
            Color ink = Theme == 1 ? Color.FromArgb(239, 240, 222) : Color.FromArgb(38, 48, 48);
            Color accent = new[]
            {
                Color.FromArgb(156, 75, 47),
                Color.FromArgb(147, 203, 171),
                Color.FromArgb(22, 103, 84),
            }[Theme];
            var image = new Bitmap(Width, Height, PixelFormat.Format24bppRgb);
            try
            {
                using (var g = Graphics.FromImage(image))
                using (var titleFont = new Font("Microsoft YaHei UI", 54, FontStyle.Bold, GraphicsUnit.Pixel))
                using (
                    var bodyFont = new Font(
                        "Microsoft YaHei UI",
                        FontSize,
                        FontStyle.Regular,
                        GraphicsUnit.Pixel
                    )
                )
                using (
                    var footerFont = new Font("Microsoft YaHei UI", 24, FontStyle.Regular, GraphicsUnit.Pixel)
                )
                using (var text = new SolidBrush(ink))
                using (var color = new SolidBrush(accent))
                using (var rule = new Pen(Color.FromArgb(95, accent), 2))
                using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
                {
                    g.Clear(paper);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.FillRectangle(color, Padding, 58, 82, 7);
                    int y = 100;
                    foreach (var line in TitleLines)
                    {
                        g.DrawString(line, titleFont, text, Padding, y, fmt);
                        y += 78;
                    }
                    y = BodyTop;
                    foreach (var line in Pages[page])
                    {
                        g.DrawString(line, bodyFont, text, Padding, y, fmt);
                        y += LineHeight;
                    }
                    g.DrawLine(rule, Padding, Height - 96, Width - Padding, Height - 96);
                    if (Byline.Length > 0)
                    {
                        using (var trim = (StringFormat)fmt.Clone())
                        {
                            trim.Trimming = StringTrimming.EllipsisCharacter;
                            trim.FormatFlags |= StringFormatFlags.NoWrap;
                            g.DrawString(
                                Byline,
                                footerFont,
                                color,
                                new RectangleF(Padding, Height - 74, Width - 2 * Padding - 140, 44),
                                trim
                            );
                        }
                    }
                    if (Pages.Count > 1)
                    {
                        string s = (page + 1) + " / " + Pages.Count;
                        float w = g.MeasureString(s, footerFont, 1000, fmt).Width;
                        g.DrawString(s, footerFont, color, Width - Padding - w, Height - 74, fmt);
                    }
                }
                return image;
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }
    }

    internal class CardPage : Page
    {
        readonly TextBox title,
            body,
            byline;
        readonly ComboBox theme,
            mode;
        readonly NumericUpDown size;
        readonly PictureBox preview;
        readonly Button previous,
            next,
            export;
        readonly Label pageNum;
        CardDesign design;
        int shown;

        public CardPage()
            : base("文字分享卡", "把笔记、公告或读书摘录排成可发朋友圈的 PNG。长文可自动分页，署名可留空。")
        {
            title = new TextBox { Width = 280, MaxLength = 180 };
            byline = new TextBox { Width = 155, MaxLength = 100 };
            Add(UI.Bar(UI.Label("标题"), title, UI.Label("署名"), byline));
            var split = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 1,
                ColumnCount = 2,
                Margin = new Padding(0),
            };
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body = UI.Editor();
            body.WordWrap = true;
            body.MaxLength = 40000;
            body.ScrollBars = ScrollBars.Vertical;
            preview = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(221, 228, 222),
            };
            split.Controls.Add(body, 0, 0);
            split.Controls.Add(preview, 1, 0);
            Add(split, 100);
            theme = UI.Combo("暖纸", "墨色", "青瓷");
            theme.Width = 85;
            mode = UI.Combo("3:4 分页", "9:16 分页", "单张长图");
            mode.Width = 112;
            size = UI.Number(26, 58, 40, 55);
            Add(
                UI.Bar(
                    theme,
                    mode,
                    UI.Label("字号 px"),
                    size,
                    UI.Button("排版预览", async () => await Compose(), true)
                )
            );
            previous = UI.Button("上一页", () => ShowPage(shown - 1));
            next = UI.Button("下一页", () => ShowPage(shown + 1));
            pageNum = UI.Label("", 9);
            export = UI.Button("导出 PNG", async () => await Export());
            Add(
                UI.Bar(
                    previous,
                    pageNum,
                    next,
                    export,
                    UI.Button(
                        "复制本页图片",
                        () =>
                        {
                            if (design != null)
                                using (var b = design.Draw(shown))
                                {
                                    Clipboard.SetImage(b);
                                    State.Text = "已复制本页高清图片";
                                }
                        }
                    )
                )
            );
            foreach (var f in new[] { title, body, byline })
                f.TextChanged += (s, e) => Clear();
            theme.SelectedIndexChanged += (s, e) => Clear();
            mode.SelectedIndexChanged += (s, e) => Clear();
            size.ValueChanged += (s, e) => Clear();
            Clear();
            Disposed += (s, e) =>
            {
                if (preview.Image != null)
                    preview.Image.Dispose();
            };
        }

        void Clear()
        {
            design = null;
            var old = preview.Image;
            preview.Image = null;
            if (old != null)
                old.Dispose();
            previous.Enabled = next.Enabled = export.Enabled = false;
            pageNum.Text = "";
            State.Text = "填写正文后点击「排版预览」";
        }

        async Task Compose()
        {
            string h = title.Text,
                b = body.Text,
                by = byline.Text;
            int m = mode.SelectedIndex,
                c = theme.SelectedIndex,
                sz = (int)size.Value;
            await Run(
                async (t, p) =>
                {
                    var d = await Task.Run(() => CardDesign.Make(h, b, by, m, c, sz), t);
                    t.ThrowIfCancellationRequested();
                    design = d;
                    ShowPage(0);
                    return d.Pages.Count + " 张   ·   1080 × " + d.Height + " px";
                }
            );
        }

        void ShowPage(int index)
        {
            if (design == null || index < 0 || index >= design.Pages.Count)
                return;
            using (var bmp = design.Draw(index))
            {
                double r = Math.Min(1d, 780d / Math.Max(bmp.Width, bmp.Height));
                var thumb = new Bitmap(
                    bmp,
                    Math.Max(1, (int)(bmp.Width * r)),
                    Math.Max(1, (int)(bmp.Height * r))
                );
                var old = preview.Image;
                preview.Image = thumb;
                if (old != null)
                    old.Dispose();
            }
            shown = index;
            pageNum.Text = (index + 1) + " / " + design.Pages.Count;
            previous.Enabled = index > 0;
            next.Enabled = index < design.Pages.Count - 1;
            export.Enabled = true;
        }

        async Task Export()
        {
            if (design == null)
                return;
            string path = null,
                folder = null;
            if (design.Pages.Count == 1)
            {
                path = UI.SaveAs("分享卡.png", "PNG 图片|*.png");
                if (path == null)
                    return;
            }
            else
            {
                string parent = UI.PickFolder("选择分页卡片的保存位置");
                if (parent == null)
                    return;
                folder = Files.BatchFolder(parent, "文字分享卡");
            }
            await Run(
                async (t, p) =>
                {
                    await Task.Run(
                        () =>
                        {
                            for (int i = 0; i < design.Pages.Count; i++)
                            {
                                t.ThrowIfCancellationRequested();
                                p.Report("导出 " + (i + 1) + " / " + design.Pages.Count);
                                string dest =
                                    path ?? Path.Combine(folder, "第" + (i + 1).ToString("D3") + "张.png");
                                using (var img = design.Draw(i))
                                    Files.Atomic(dest, s => img.Save(s, ImageFormat.Png), path != null);
                            }
                        },
                        t
                    );
                    return "已导出 " + design.Pages.Count + " 张   ·   " + (path ?? folder);
                }
            );
        }
    }
}
