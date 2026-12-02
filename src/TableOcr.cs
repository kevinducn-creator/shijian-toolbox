using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Shijian
{
    internal class WordBox
    {
        public string Text;
        public float X,
            Y,
            W,
            H;
        public float MiddleY
        {
            get { return Y + H / 2; }
        }
    }

    internal class OcrLayout
    {
        public string Original;
        public List<WordBox> Words = new List<WordBox>();

        public static string Compact(string s)
        {
            return Regex.Replace(
                s,
                @"(?<=[\u3400-\u9fff，。！？、；：「」“”《》（）])[ \u3000]+(?=[\u3400-\u9fff，。！？、；：「」“”《》（）])",
                ""
            );
        }

        public static async Task<OcrLayout> FromBitmap(Image source, string lang, CancellationToken t)
        {
            using (var mem = new MemoryStream())
            {
                double r = Math.Min(
                    1d,
                    OcrEngine.MaxImageDimension / (double)Math.Max(source.Width, source.Height)
                );
                int w = Math.Max(1, (int)Math.Round(source.Width * r)),
                    h = Math.Max(1, (int)Math.Round(source.Height * r));
                using (var tmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(tmp))
                    {
                        g.Clear(Color.White);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(source, new Rectangle(0, 0, w, h));
                    }
                    tmp.Save(mem, ImageFormat.Png);
                }
                using (var ram = new InMemoryRandomAccessStream())
                {
                    using (var writer = new DataWriter(ram))
                    {
                        writer.WriteBytes(mem.ToArray());
                        await writer.StoreAsync().ResultAsync(t);
                        writer.DetachStream();
                    }
                    ram.Seek(0);
                    return await FromStream(ram, lang, t);
                }
            }
        }

        public static async Task<OcrLayout> FromStream(
            IRandomAccessStream input,
            string lang,
            CancellationToken t
        )
        {
            var engine = String.IsNullOrEmpty(lang)
                ? OcrEngine.TryCreateFromUserProfileLanguages()
                : OcrEngine.TryCreateFromLanguage(new Language(lang));
            if (engine == null)
                throw new InvalidOperationException(
                    "当前系统没有可用的 OCR 语言。请在 Windows「语言和区域」安装对应语言的光学字符识别组件。"
                );
            var decoder = await BitmapDecoder.CreateAsync(input).ResultAsync(t);
            double ratio = Math.Min(
                1d,
                OcrEngine.MaxImageDimension / (double)Math.Max(decoder.PixelWidth, decoder.PixelHeight)
            );
            var change = new BitmapTransform
            {
                ScaledWidth = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * ratio)),
                ScaledHeight = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * ratio)),
            };
            using (
                var b = await decoder
                    .GetSoftwareBitmapAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Ignore,
                        change,
                        ExifOrientationMode.RespectExifOrientation,
                        ColorManagementMode.DoNotColorManage
                    )
                    .ResultAsync(t)
            )
            {
                var result = await engine.RecognizeAsync(b).ResultAsync(t);
                var layout = new OcrLayout
                {
                    Original = String.Join(Environment.NewLine, result.Lines.Select(l => Compact(l.Text))),
                };
                foreach (var w in result.Lines.SelectMany(l => l.Words))
                {
                    var rect = w.BoundingRect;
                    layout.Words.Add(
                        new WordBox
                        {
                            Text = w.Text,
                            X = (float)(rect.X / b.PixelWidth),
                            Y = (float)(rect.Y / b.PixelHeight),
                            W = (float)(rect.Width / b.PixelWidth),
                            H = (float)(rect.Height / b.PixelHeight),
                        }
                    );
                }
                return layout;
            }
        }

        public List<List<WordBox>> Rows()
        {
            var rows = new List<List<WordBox>>();
            float center = 0,
                height = 0;
            List<WordBox> row = null;
            foreach (var word in Words.OrderBy(w => w.MiddleY))
            {
                if (row == null || Math.Abs(word.MiddleY - center) > Math.Max(height, word.H) * .56f)
                {
                    row = new List<WordBox>();
                    rows.Add(row);
                    center = word.MiddleY;
                    height = word.H;
                }
                row.Add(word);
                center += (word.MiddleY - center) / row.Count;
                height += (word.H - height) / row.Count;
            }
            foreach (var r in rows)
                r.Sort((a, b) => a.X.CompareTo(b.X));
            return rows;
        }

        public List<float> GuessCuts()
        {
            var rows = Rows();
            var result = new List<float>();
            if (rows.Count == 0)
                return result;
            const int bins = 256;
            var busy = new int[bins];
            foreach (var row in rows)
            {
                var used = new bool[bins];
                foreach (var word in row)
                {
                    int first = Math.Max(0, (int)(word.X * bins)),
                        last = Math.Min(bins - 1, (int)((word.X + word.W) * bins));
                    for (int i = first; i <= last; i++)
                        used[i] = true;
                }
                for (int i = 0; i < bins; i++)
                    if (used[i])
                        busy[i]++;
            }
            int lo = Array.FindIndex(busy, b => b > 0),
                hi = Array.FindLastIndex(busy, b => b > 0);
            if (lo < 0)
                return result;
            for (int i = lo + 1; i < hi; )
            {
                if (busy[i] > 0)
                {
                    i++;
                    continue;
                }
                int from = i;
                while (i < hi && busy[i] == 0)
                    i++;
                if (i - from >= 8)
                    result.Add((float)(from + i) / (2 * bins));
            }
            return result;
        }

        public string[,] Cells(IList<float> cuts)
        {
            var rows = Rows();
            var sorted = cuts.OrderBy(x => x).ToArray();
            var result = new string[rows.Count, sorted.Length + 1];
            for (int r = 0; r < rows.Count; r++)
            {
                var bins = new List<WordBox>[sorted.Length + 1];
                foreach (var w in rows[r])
                {
                    int c = 0;
                    while (c < sorted.Length && w.X + w.W / 2 >= sorted[c])
                        c++;
                    if (bins[c] == null)
                        bins[c] = new List<WordBox>();
                    bins[c].Add(w);
                }
                for (int c = 0; c < bins.Length; c++)
                {
                    if (bins[c] == null)
                    {
                        result[r, c] = "";
                        continue;
                    }
                    var text = new StringBuilder();
                    WordBox prior = null;
                    foreach (var w in bins[c])
                    {
                        if (prior != null)
                        {
                            bool joinDigits =
                                Char.IsDigit(prior.Text.Last())
                                && Char.IsDigit(w.Text.First())
                                && w.X - prior.X - prior.W < .6f * prior.W / Math.Max(1, prior.Text.Length);
                            if (!joinDigits)
                                text.Append(' ');
                        }
                        text.Append(w.Text);
                        prior = w;
                    }
                    result[r, c] = Compact(text.ToString());
                }
            }
            return result;
        }
    }

    internal class GuideView : Control
    {
        public Image Source;
        public readonly List<float> Cuts = new List<float>();
        public event Action Changed;

        public GuideView()
        {
            DoubleBuffered = true;
            Dock = DockStyle.Fill;
            BackColor = Color.FromArgb(228, 235, 230);
            Cursor = Cursors.Cross;
        }

        RectangleF Frame()
        {
            double r = Math.Min((double)Width / Source.Width, (double)Height / Source.Height);
            float w = (float)(Source.Width * r),
                h = (float)(Source.Height * r);
            return new RectangleF((Width - w) / 2, (Height - h) / 2, w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Source == null)
                return;
            var rect = Frame();
            e.Graphics.DrawImage(Source, rect);
            using (var pen = new Pen(Color.FromArgb(215, 54, 70), 2))
            {
                pen.DashStyle = DashStyle.Dash;
                foreach (var cut in Cuts)
                    e.Graphics.DrawLine(
                        pen,
                        rect.X + cut * rect.Width,
                        rect.Y,
                        rect.X + cut * rect.Width,
                        rect.Bottom
                    );
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Source == null)
                return;
            var rect = Frame();
            if (!rect.Contains(e.Location))
                return;
            float x = (e.X - rect.X) / rect.Width;
            if (e.Button == MouseButtons.Right)
            {
                if (Cuts.Count == 0)
                    return;
                float nearest = Cuts.OrderBy(c => Math.Abs(c - x)).First();
                if (Math.Abs(nearest - x) * rect.Width > 18)
                    return;
                Cuts.Remove(nearest);
            }
            else if (
                e.Button == MouseButtons.Left
                && Cuts.Count < 36
                && Cuts.All(c => Math.Abs(c - x) * rect.Width > 4)
            )
            {
                Cuts.Add(x);
                Cuts.Sort();
            }
            else
                return;
            Invalidate();
            if (Changed != null)
                Changed();
        }
    }

    internal class TableOcrPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            using (var im = Pictures.Load(files[0]))
                SetImage(im, files[0]);
        }

        readonly GuideView guide;
        readonly DataGridView grid;
        readonly ComboBox language;
        readonly List<string> langs = new List<string>();
        OcrLayout layout;
        string original;

        public TableOcrPage()
            : base(
                "截图转表格",
                "识别横向排版的表格截图。点击预览中两列之间添加分界线，右键移除。校对后可直接复制到 Excel。"
            )
        {
            language = UI.Combo("系统默认");
            langs.Add("");
            foreach (var l in OcrEngine.AvailableRecognizerLanguages)
            {
                language.Items.Add(l.NativeName);
                langs.Add(l.LanguageTag);
            }
            Add(
                UI.Bar(
                    UI.Button(
                        "打开图片",
                        () =>
                        {
                            var f = UI.PickFiles(Pictures.Filter, false);
                            if (f.Length > 0)
                            {
                                using (var img = Pictures.Load(f[0]))
                                    SetImage(img, f[0]);
                            }
                        }
                    ),
                    UI.Button(
                        "粘贴截图",
                        () =>
                        {
                            if (!Clipboard.ContainsImage())
                            {
                                State.Text = "剪贴板中没有图片";
                                return;
                            }
                            using (var im = Clipboard.GetImage())
                                SetImage(im, null);
                        }
                    ),
                    UI.Button(
                        "框选屏幕",
                        async () =>
                        {
                            using (var im = await RegionPicker.Pick(FindForm()))
                                if (im != null)
                                    SetImage(im, null);
                        }
                    ),
                    language,
                    UI.Button("识别表格", async () => await Recognize(), true)
                )
            );
            guide = new GuideView();
            guide.Changed += Populate;
            Add(guide, 48);
            Add(
                UI.Bar(
                    UI.Button(
                        "自动分列",
                        () =>
                        {
                            if (layout == null)
                                return;
                            guide.Cuts.Clear();
                            guide.Cuts.AddRange(layout.GuessCuts().Take(36));
                            guide.Invalidate();
                            Populate();
                        }
                    ),
                    UI.Button(
                        "清除分界线",
                        () =>
                        {
                            guide.Cuts.Clear();
                            guide.Invalidate();
                            Populate();
                        }
                    ),
                    UI.Button("复制表格", () => Copy(ExportText(false))),
                    UI.Button("保存 CSV", Save)
                )
            );
            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                BackgroundColor = Color.White,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                RowHeadersWidth = 40,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            };
            Add(grid, 52);
            Disposed += (s, e) =>
            {
                if (guide.Source != null)
                    guide.Source.Dispose();
            };
        }

        void SetImage(Image img, string path)
        {
            Pictures.CheckSize(img.Width, img.Height);
            var bmp = new Bitmap(img);
            var old = guide.Source;
            guide.Source = bmp;
            if (old != null)
                old.Dispose();
            original = path;
            layout = null;
            guide.Cuts.Clear();
            guide.Invalidate();
            grid.Columns.Clear();
            State.Text = "已载入截图，可识别或先添加分界线";
        }

        async Task Recognize()
        {
            if (guide.Source == null)
            {
                State.Text = "请先载入截图";
                return;
            }
            string lang = langs[language.SelectedIndex];
            await Run(
                async (t, p) =>
                {
                    layout = await OcrLayout.FromBitmap(guide.Source, lang, t);
                    if (guide.Cuts.Count == 0)
                        guide.Cuts.AddRange(layout.GuessCuts().Take(36));
                    guide.Invalidate();
                    Populate();
                    return State.Text;
                }
            );
        }

        void Populate()
        {
            if (layout == null)
                return;
            var cells = layout.Cells(guide.Cuts);
            grid.Columns.Clear();
            for (int c = 0; c < cells.GetLength(1); c++)
            {
                int i = grid.Columns.Add("c" + c, (c + 1).ToString());
                grid.Columns[i].SortMode = DataGridViewColumnSortMode.NotSortable;
            }
            for (int r = 0; r < cells.GetLength(0); r++)
            {
                var values = new object[cells.GetLength(1)];
                for (int c = 0; c < values.Length; c++)
                    values[c] = cells[r, c];
                grid.Rows.Add(values);
            }
            State.Text =
                cells.GetLength(0)
                + " 行 × "
                + cells.GetLength(1)
                + " 列   ·   可直接改字，调整分界线会重新排列表格";
        }

        string ExportText(bool csv)
        {
            grid.EndEdit();
            var sb = new StringBuilder();
            foreach (DataGridViewRow row in grid.Rows)
            {
                var values = row.Cells.Cast<DataGridViewCell>().Select(c => Convert.ToString(c.Value));
                if (csv)
                    values = values.Select(Duplicates.Csv);
                else
                    values = values.Select(v =>
                    {
                        string cleaned = v.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
                        return cleaned.StartsWith("=") || cleaned.StartsWith("@") ? "'" + cleaned : cleaned;
                    });
                sb.AppendLine(String.Join(csv ? "," : "\t", values));
            }
            return sb.ToString();
        }

        void Save()
        {
            if (grid.Rows.Count == 0)
                return;
            var path = UI.SaveAs("识别表格.csv", "CSV 表格|*.csv");
            if (path == null)
                return;
            if (original != null)
                Files.RequireSeparate(path, new[] { original });
            var bytes = new UTF8Encoding(true)
                .GetPreamble()
                .Concat(Encoding.UTF8.GetBytes(ExportText(true)))
                .ToArray();
            Files.Atomic(path, s => s.Write(bytes, 0, bytes.Length), true);
            State.Text = "已导出   ·   " + path;
        }
    }
}
