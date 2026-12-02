using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal class PrintHash
    {
        public string Path;
        public ulong Shape;
        public byte[] Colors;
        public double Aspect;
        public Size Size;
    }

    internal class PhotoPair
    {
        public PrintHash A,
            B;
        public int Steps;
        public double ColorDistance;
    }

    internal class SimilarReport
    {
        public List<PhotoPair> Pairs = new List<PhotoPair>();
        public List<string> Errors = new List<string>();
        public int Seen;
        public bool Limited;
    }

    internal static class Similar
    {
        public static PrintHash Describe(string file)
        {
            using (var img = Pictures.Load(file))
            using (var sample = new Bitmap(9, 8))
            {
                using (var g = Graphics.FromImage(sample))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(img, new Rectangle(0, 0, 9, 8));
                }
                ulong shape = 0;
                var colors = new byte[4 * 4 * 3];
                for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    Color l = sample.GetPixel(x, y),
                        r = sample.GetPixel(x + 1, y);
                    if (l.R * 299 + l.G * 587 + l.B * 114 > r.R * 299 + r.G * 587 + r.B * 114)
                        shape |= 1UL << (y * 8 + x);
                }
                for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                {
                    var c = sample.GetPixel(x * 2 + 1, y * 2);
                    int i = (y * 4 + x) * 3;
                    colors[i] = c.R;
                    colors[i + 1] = c.G;
                    colors[i + 2] = c.B;
                }
                return new PrintHash
                {
                    Path = file,
                    Shape = shape,
                    Colors = colors,
                    Aspect = (double)img.Width / img.Height,
                    Size = img.Size,
                };
            }
        }

        static int Distance(ulong a, ulong b)
        {
            ulong x = a ^ b;
            int n = 0;
            while (x != 0)
            {
                n++;
                x &= x - 1;
            }
            return n;
        }

        class Branch
        {
            public ulong Key;
            public List<PrintHash> Same = new List<PrintHash>();
            public Dictionary<int, Branch> Children = new Dictionary<int, Branch>();

            public Branch(PrintHash p)
            {
                Key = p.Shape;
                Same.Add(p);
            }
        }

        static void Insert(Branch node, PrintHash p)
        {
            for (; ; )
            {
                int d = Distance(node.Key, p.Shape);
                if (d == 0)
                {
                    node.Same.Add(p);
                    return;
                }
                Branch child;
                if (!node.Children.TryGetValue(d, out child))
                {
                    node.Children[d] = new Branch(p);
                    return;
                }
                node = child;
            }
        }

        public static SimilarReport Scan(
            string folder,
            int maxDistance,
            double maxColor,
            CancellationToken t,
            IProgress<string> p
        )
        {
            Branch tree = null;
            var report = new SimilarReport();
            foreach (
                var file in Duplicates.Walk(folder, report.Errors.Add, () => { }, t).Where(Pictures.Accepts)
            )
            {
                t.ThrowIfCancellationRequested();
                PrintHash photo;
                try
                {
                    photo = Describe(file);
                }
                catch (Exception ex)
                {
                    report.Errors.Add(file + " · " + ex.Message);
                    continue;
                }
                report.Seen++;
                if (report.Seen % 10 == 1)
                    p.Report("已分析 " + report.Seen + " 张   ·   找到 " + report.Pairs.Count + " 对候选");
                if (tree == null)
                {
                    tree = new Branch(photo);
                    continue;
                }
                var stack = new Stack<Branch>();
                stack.Push(tree);
                while (stack.Count > 0)
                {
                    t.ThrowIfCancellationRequested();
                    var node = stack.Pop();
                    int diff = Distance(photo.Shape, node.Key);
                    if (diff <= maxDistance)
                        foreach (var other in node.Same)
                        {
                            if (Math.Abs(Math.Log(photo.Aspect / other.Aspect)) > .16)
                                continue;
                            double color = 0;
                            for (int i = 0; i < photo.Colors.Length; i++)
                                color += Math.Abs(photo.Colors[i] - other.Colors[i]);
                            color /= photo.Colors.Length;
                            if (color <= maxColor)
                            {
                                report.Pairs.Add(
                                    new PhotoPair
                                    {
                                        A = other,
                                        B = photo,
                                        Steps = diff,
                                        ColorDistance = color,
                                    }
                                );
                                if (report.Pairs.Count >= 3000)
                                {
                                    report.Limited = true;
                                    return report;
                                }
                            }
                        }
                    foreach (var edge in node.Children)
                        if (edge.Key >= diff - maxDistance && edge.Key <= diff + maxDistance)
                            stack.Push(edge.Value);
                }
                Insert(tree, photo);
            }
            report.Pairs = report.Pairs.OrderBy(x => x.Steps).ThenBy(x => x.ColorDistance).ToList();
            return report;
        }

        public static Bitmap Preview(string path)
        {
            using (var image = Pictures.Load(path))
            {
                double r = Math.Min(1d, 680d / Math.Max(image.Width, image.Height));
                return new Bitmap(
                    image,
                    Math.Max(1, (int)(image.Width * r)),
                    Math.Max(1, (int)(image.Height * r))
                );
            }
        }
    }

    internal class SimilarPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            folder.Text = files[0];
        }

        readonly TextBox folder;
        readonly ComboBox sensitivity;
        readonly ListView pairs;
        readonly PictureBox a,
            b;
        readonly Label details;
        readonly Button issues;
        SimilarReport report;
        readonly List<string> keep = new List<string>();
        int ticket;

        public SimilarPage()
            : base(
                "相似照片挑选",
                "用画面结构和颜色寻找相似的照片。并排核对后，把想保留的原图加入挑选篮，可统一导出副本。"
            )
        {
            folder = new TextBox { Width = 280 };
            sensitivity = UI.Combo("严格", "标准", "宽松");
            sensitivity.SelectedIndex = 1;
            sensitivity.Width = 85;
            Add(
                UI.Bar(
                    folder,
                    UI.Button(
                        "选相册",
                        () =>
                        {
                            var p = UI.PickFolder("选择照片目录");
                            if (p != null)
                                folder.Text = p;
                        }
                    ),
                    sensitivity,
                    UI.Button("查找相似", async () => await Scan(), true)
                )
            );
            pairs = UI.Grid("照片 A", 200, "照片 B", 200, "结构差异 / 64", 115, "尺寸", 220);
            Add(pairs, 36);
            var panes = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0),
            };
            panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            panes.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            a = Picture();
            b = Picture();
            panes.Controls.Add(a, 0, 0);
            panes.Controls.Add(b, 1, 0);
            Add(panes, 64);
            Add(
                UI.Bar(
                    UI.Button("选 A", () => Pick(true)),
                    UI.Button("选 B", () => Pick(false)),
                    UI.Button("查看挑选篮", Basket),
                    UI.Button("导出挑选副本", async () => await Export()),
                    issues = UI.Button(
                        "读取异常",
                        () =>
                        {
                            if (report != null)
                                ReportView.Show(this, "读取异常", report.Errors);
                        }
                    )
                )
            );
            details = UI.Label("", 9);
            details.Dock = DockStyle.Fill;
            Add(details);
            issues.Enabled = false;
            pairs.SelectedIndexChanged += async (s, e) => await ShowPair();
            a.DoubleClick += (s, e) =>
            {
                var pair = Selected();
                if (pair != null)
                    UI.Reveal(pair.A.Path);
            };
            b.DoubleClick += (s, e) =>
            {
                var pair = Selected();
                if (pair != null)
                    UI.Reveal(pair.B.Path);
            };
            Disposed += (s, e) =>
            {
                ticket++;
                Replace(a, null);
                Replace(b, null);
            };
        }

        static PictureBox Picture()
        {
            return new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(228, 235, 230),
            };
        }

        static void Replace(PictureBox pic, Image next)
        {
            var old = pic.Image;
            pic.Image = next;
            if (old != null)
                old.Dispose();
        }

        PhotoPair Selected()
        {
            return pairs.SelectedItems.Count > 0 ? (PhotoPair)pairs.SelectedItems[0].Tag : null;
        }

        async Task Scan()
        {
            string dir = folder.Text.Trim().Trim('"');
            if (!Directory.Exists(dir))
            {
                State.Text = "请选择照片目录";
                return;
            }
            var i = sensitivity.SelectedIndex;
            pairs.Items.Clear();
            ticket++;
            Replace(a, null);
            Replace(b, null);
            details.Text = "";
            await Run(
                async (t, p) =>
                {
                    report = await Task.Run(
                        () => Similar.Scan(dir, new[] { 4, 8, 12 }[i], new[] { 14d, 24d, 34d }[i], t, p),
                        t
                    );
                    pairs.BeginUpdate();
                    try
                    {
                        foreach (var pair in report.Pairs)
                            UI.AddRow(
                                pairs,
                                pair,
                                Path.GetFileName(pair.A.Path),
                                Path.GetFileName(pair.B.Path),
                                pair.Steps.ToString(),
                                pair.A.Size.Width
                                    + "×"
                                    + pair.A.Size.Height
                                    + " / "
                                    + pair.B.Size.Width
                                    + "×"
                                    + pair.B.Size.Height
                            );
                    }
                    finally
                    {
                        pairs.EndUpdate();
                    }
                    issues.Enabled = report.Errors.Count > 0;
                    if (pairs.Items.Count > 0)
                        pairs.Items[0].Selected = true;
                    return "检查 "
                        + report.Seen
                        + " 张，找到 "
                        + report.Pairs.Count
                        + " 对候选   ·   异常 "
                        + report.Errors.Count
                        + (report.Limited ? "   ·   达到预览上限，请缩小目录" : "");
                }
            );
        }

        async Task ShowPair()
        {
            int mine = ++ticket;
            var pair = Selected();
            if (pair == null)
            {
                details.Text = "";
                Replace(a, null);
                Replace(b, null);
                return;
            }
            Bitmap left = null,
                right = null;
            try
            {
                await Task.Run(() =>
                {
                    left = Similar.Preview(pair.A.Path);
                    right = Similar.Preview(pair.B.Path);
                });
                if (mine != ticket || IsDisposed)
                    return;
                Replace(a, left);
                Replace(b, right);
                left = right = null;
                details.Text = "A   " + pair.A.Path + Environment.NewLine + "B   " + pair.B.Path;
            }
            catch (Exception ex)
            {
                if (mine == ticket && !IsDisposed)
                    State.Text = ex.Message;
            }
            finally
            {
                if (left != null)
                    left.Dispose();
                if (right != null)
                    right.Dispose();
            }
        }

        void Pick(bool first)
        {
            var pair = Selected();
            if (pair == null)
                return;
            var file = first ? pair.A.Path : pair.B.Path;
            if (!keep.Contains(file, StringComparer.OrdinalIgnoreCase))
                keep.Add(file);
            State.Text = "挑选篮中有 " + keep.Count + " 张   ·   " + Path.GetFileName(file);
        }

        void Basket()
        {
            using (
                var f = new Form
                {
                    Text = "挑选篮",
                    Width = 760,
                    Height = 440,
                    StartPosition = FormStartPosition.CenterParent,
                }
            )
            {
                var list = new ListBox
                {
                    Dock = DockStyle.Fill,
                    HorizontalScrollbar = true,
                    SelectionMode = SelectionMode.MultiExtended,
                };
                list.Items.AddRange(keep.ToArray());
                var remove = UI.Button(
                    "移出选中照片",
                    () =>
                    {
                        foreach (string s in list.SelectedItems.Cast<string>().ToArray())
                        {
                            keep.Remove(s);
                            list.Items.Remove(s);
                        }
                    }
                );
                remove.Dock = DockStyle.Bottom;
                f.Controls.Add(list);
                f.Controls.Add(remove);
                f.ShowDialog(this);
            }
            State.Text = "挑选篮中有 " + keep.Count + " 张";
        }

        async Task Export()
        {
            if (keep.Count == 0)
            {
                State.Text = "请先挑选照片";
                return;
            }
            var parent = UI.PickFolder("选择导出位置，将建立新目录");
            if (parent == null)
                return;
            var dest = Files.BatchFolder(parent, "挑选照片");
            var files = keep.ToArray();
            await Run(
                async (t, p) =>
                {
                    await Task.Run(
                        () =>
                        {
                            for (int i = 0; i < files.Length; i++)
                            {
                                t.ThrowIfCancellationRequested();
                                p.Report("复制 " + (i + 1) + " / " + files.Length);
                                Naming.Copy(
                                    files[i],
                                    Path.Combine(
                                        dest,
                                        (i + 1).ToString("D3") + "_" + Path.GetFileName(files[i])
                                    ),
                                    t
                                );
                            }
                        },
                        t
                    );
                    return "已导出 " + files.Length + " 张   ·   " + dest;
                }
            );
        }
    }
}
