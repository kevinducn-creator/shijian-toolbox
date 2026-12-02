using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal sealed class PaperMap
    {
        readonly double a,
            b,
            c,
            d,
            e,
            f,
            g,
            h;

        public PaperMap(PointF[] p)
        {
            if (p == null || p.Length != 4)
                throw new ArgumentException("请选择纸张四角。");
            for (int i = 0; i < 4; i++)
            {
                var one = p[i];
                var two = p[(i + 1) % 4];
                var three = p[(i + 2) % 4];
                if ((two.X - one.X) * (three.Y - two.Y) - (two.Y - one.Y) * (three.X - two.X) <= 1)
                    throw new ArgumentException("请按左上、右上、右下、左下的顺序调整四角，避免交叉或重合。");
            }
            double dx1 = p[1].X - p[2].X,
                dx2 = p[3].X - p[2].X,
                dy1 = p[1].Y - p[2].Y,
                dy2 = p[3].Y - p[2].Y;
            double sx = p[0].X - p[1].X + p[2].X - p[3].X,
                sy = p[0].Y - p[1].Y + p[2].Y - p[3].Y,
                det = dx1 * dy2 - dx2 * dy1;
            g = (sx * dy2 - dx2 * sy) / det;
            h = (dx1 * sy - sx * dy1) / det;
            c = p[0].X;
            f = p[0].Y;
            a = p[1].X - c + g * p[1].X;
            b = p[3].X - c + h * p[3].X;
            d = p[1].Y - f + g * p[1].Y;
            e = p[3].Y - f + h * p[3].Y;
        }

        public void Source(double u, double v, out double x, out double y)
        {
            double z = g * u + h * v + 1;
            x = (a * u + b * v + c) / z;
            y = (d * u + e * v + f) / z;
        }
    }

    internal static class DeskScan
    {
        public static Bitmap Prepare(string path)
        {
            using (var input = Pictures.Load(path))
            {
                double factor = Math.Min(1, 3600d / Math.Max(input.Width, input.Height));
                var result = new Bitmap(
                    Math.Max(1, (int)Math.Round(input.Width * factor)),
                    Math.Max(1, (int)Math.Round(input.Height * factor)),
                    PixelFormat.Format32bppArgb
                );
                try
                {
                    using (var g = Graphics.FromImage(result))
                    {
                        g.Clear(Color.White);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(
                            input,
                            new Rectangle(Point.Empty, result.Size),
                            0,
                            0,
                            input.Width,
                            input.Height,
                            GraphicsUnit.Pixel
                        );
                    }
                    return result;
                }
                catch
                {
                    result.Dispose();
                    throw;
                }
            }
        }

        static double Distance(PointF a, PointF b)
        {
            double x = a.X - b.X,
                y = a.Y - b.Y;
            return Math.Sqrt(x * x + y * y);
        }

        public static Size Dimensions(PointF[] p, int shape, int longest)
        {
            double horizontal = Math.Max(Distance(p[0], p[1]), Distance(p[3], p[2])),
                vertical = Math.Max(Distance(p[0], p[3]), Distance(p[1], p[2]));
            double ratio =
                shape == 1 ? 210d / 297
                : shape == 2 ? 297d / 210
                : shape == 3 ? 1
                : horizontal / Math.Max(1, vertical);
            if (ratio < .05 || ratio > 20)
                throw new ArgumentException("选区过窄，请重新调整四角。");
            int edge = Math.Max(2, Math.Min(3600, longest));
            return ratio >= 1
                ? new Size(edge, Math.Max(2, (int)Math.Round(edge / ratio)))
                : new Size(Math.Max(2, (int)Math.Round(edge * ratio)), edge);
        }

        static int[] Read(Bitmap im)
        {
            var pixels = new int[im.Width * im.Height];
            var r = new Rectangle(Point.Empty, im.Size);
            var data = im.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < im.Height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * im.Width, im.Width);
            }
            finally
            {
                im.UnlockBits(data);
            }
            return pixels;
        }

        public static Bitmap Render(
            Bitmap input,
            PointF[] corners,
            int shape,
            int longest,
            int mode,
            CancellationToken t
        )
        {
            var mapping = new PaperMap(corners);
            var size = Dimensions(corners, shape, longest);
            int w = size.Width,
                h = size.Height,
                sw = input.Width,
                sh = input.Height;
            var source = Read(input);
            var dest = new int[w * h];
            byte[] gray = mode == 2 ? new byte[w * h] : null;
            for (int y = 0; y < h; y++)
            {
                t.ThrowIfCancellationRequested();
                double v = y / (double)(h - 1);
                for (int x = 0; x < w; x++)
                {
                    double sx,
                        sy;
                    mapping.Source(x / (double)(w - 1), v, out sx, out sy);
                    sx = Math.Max(0, Math.Min(sw - 1, sx));
                    sy = Math.Max(0, Math.Min(sh - 1, sy));
                    int x0 = (int)sx,
                        y0 = (int)sy,
                        x1 = Math.Min(sw - 1, x0 + 1),
                        y1 = Math.Min(sh - 1, y0 + 1);
                    int fx = (int)((sx - x0) * 256),
                        fy = (int)((sy - y0) * 256);
                    int p00 = source[y0 * sw + x0],
                        p10 = source[y0 * sw + x1],
                        p01 = source[y1 * sw + x0],
                        p11 = source[y1 * sw + x1];
                    int rgb = unchecked((int)0xff000000);
                    for (int shift = 0; shift <= 16; shift += 8)
                    {
                        int top = ((p00 >> shift) & 255) * (256 - fx) + ((p10 >> shift) & 255) * fx,
                            bottom = ((p01 >> shift) & 255) * (256 - fx) + ((p11 >> shift) & 255) * fx;
                        rgb |= ((top * (256 - fy) + bottom * fy + 32768) >> 16) << shift;
                    }
                    int i = y * w + x;
                    if (mode == 0)
                        dest[i] = rgb;
                    else
                    {
                        int light =
                            (77 * ((rgb >> 16) & 255) + 150 * ((rgb >> 8) & 255) + 29 * (rgb & 255)) >> 8;
                        if (gray != null)
                            gray[i] = (byte)light;
                        else
                            dest[i] = unchecked((int)0xff000000) | (light * 0x10101);
                    }
                }
            }
            if (gray != null)
                Binarize(gray, dest, w, h, t);
            var output = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            try
            {
                var data = output.LockBits(
                    new Rectangle(Point.Empty, size),
                    ImageLockMode.WriteOnly,
                    PixelFormat.Format32bppArgb
                );
                try
                {
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(dest, y * w, IntPtr.Add(data.Scan0, y * data.Stride), w);
                }
                finally
                {
                    output.UnlockBits(data);
                }
                return output;
            }
            catch
            {
                output.Dispose();
                throw;
            }
        }

        // A moving local mean follows uneven lighting on photographed paper.
        static void Binarize(byte[] gray, int[] output, int w, int h, CancellationToken t)
        {
            int radius = Math.Max(8, Math.Min(w, h) / 55);
            var cols = new int[w];
            for (int y = 0; y < Math.Min(h, radius + 1); y++)
            for (int x = 0; x < w; x++)
                cols[x] += gray[y * w + x];
            for (int y = 0; y < h; y++)
            {
                t.ThrowIfCancellationRequested();
                int height = Math.Min(h - 1, y + radius) - Math.Max(0, y - radius) + 1;
                long sum = 0;
                for (int x = 0; x < Math.Min(w, radius + 1); x++)
                    sum += cols[x];
                for (int x = 0; x < w; x++)
                {
                    int width = Math.Min(w - 1, x + radius) - Math.Max(0, x - radius) + 1;
                    int i = y * w + x;
                    int v = gray[i];
                    bool ink = v < 58 || v * (long)width * height * 100 < sum * 87;
                    output[i] = ink ? unchecked((int)0xff000000) : -1;
                    if (x - radius >= 0)
                        sum -= cols[x - radius];
                    if (x + radius + 1 < w)
                        sum += cols[x + radius + 1];
                }
                for (int x = 0; x < w; x++)
                {
                    if (y - radius >= 0)
                        cols[x] -= gray[(y - radius) * w + x];
                    if (y + radius + 1 < h)
                        cols[x] += gray[(y + radius + 1) * w + x];
                }
            }
        }
    }

    internal sealed class PaperCanvas : Control
    {
        public Bitmap Photo;
        public PointF[] Corners;
        public Action Edited;
        int active = -1;

        public PaperCanvas()
        {
            Dock = DockStyle.Fill;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.FromArgb(228, 234, 229);
            Cursor = Cursors.Cross;
        }

        public void ResetCorners()
        {
            if (Photo == null)
                return;
            float x = Photo.Width - 1,
                y = Photo.Height - 1;
            Corners = new[]
            {
                new PointF(.04f * x, .04f * y),
                new PointF(.96f * x, .04f * y),
                new PointF(.96f * x, .96f * y),
                new PointF(.04f * x, .96f * y),
            };
            if (Edited != null)
                Edited();
            Invalidate();
        }

        RectangleF Area()
        {
            if (Photo == null)
                return RectangleF.Empty;
            float s = Math.Max(.0001f, Math.Min((Width - 24f) / Photo.Width, (Height - 24f) / Photo.Height));
            return new RectangleF(
                (Width - Photo.Width * s) / 2,
                (Height - Photo.Height * s) / 2,
                Photo.Width * s,
                Photo.Height * s
            );
        }

        PointF ShowPoint(PointF p, RectangleF area)
        {
            return new PointF(
                area.X + p.X / Math.Max(1, Photo.Width - 1) * area.Width,
                area.Y + p.Y / Math.Max(1, Photo.Height - 1) * area.Height
            );
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Photo == null)
            {
                TextRenderer.DrawText(
                    e.Graphics,
                    "打开照片，然后把四个圆点拖到纸角",
                    Font,
                    ClientRectangle,
                    UI.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                );
                return;
            }
            var g = e.Graphics;
            var area = Area();
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(Photo, area);
            var pts = Corners.Select(p => ShowPoint(p, area)).ToArray();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = new GraphicsPath())
            {
                path.AddRectangle(area);
                path.AddPolygon(pts);
                using (var brush = new SolidBrush(Color.FromArgb(105, 16, 28, 28)))
                    g.FillPath(brush, path);
            }
            float radius = Math.Max(7, 8 * g.DpiX / 96);
            using (var edge = new Pen(Color.FromArgb(34, 226, 174), Math.Max(2, g.DpiX / 48)))
            {
                g.DrawPolygon(edge, pts);
                foreach (var point in pts)
                {
                    var r = new RectangleF(point.X - radius, point.Y - radius, 2 * radius, 2 * radius);
                    g.FillEllipse(Brushes.White, r);
                    g.DrawEllipse(edge, r);
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Photo == null || e.Button != MouseButtons.Left)
                return;
            var area = Area();
            var nearest = Enumerable
                .Range(0, 4)
                .Select(i => new { Index = i, P = ShowPoint(Corners[i], area) })
                .OrderBy(q => Math.Pow(q.P.X - e.X, 2) + Math.Pow(q.P.Y - e.Y, 2))
                .First();
            float threshold = 34 * DpiLayout.ScaleFor(this);
            if (Math.Abs(nearest.P.X - e.X) > threshold || Math.Abs(nearest.P.Y - e.Y) > threshold)
                return;
            active = nearest.Index;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (active < 0 || Photo == null)
                return;
            var area = Area();
            Corners[active] = new PointF(
                Math.Max(0, Math.Min(1, (e.X - area.X) / area.Width)) * (Photo.Width - 1),
                Math.Max(0, Math.Min(1, (e.Y - area.Y) / area.Height)) * (Photo.Height - 1)
            );
            if (Edited != null)
                Edited();
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            active = -1;
            Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
                active = -1;
        }
    }

    internal class DeskScanPage : Page
    {
        readonly PaperCanvas canvas;
        readonly TabControl tabs;
        readonly PictureBox preview;
        readonly ComboBox shape,
            color;
        readonly NumericUpDown edge;
        readonly Button save;
        Bitmap photo,
            output;
        string original;

        public DeskScanPage()
            : base(
                "纸张拍照扶正",
                "把四个圆点拖到照片里的纸张四角，校正梯形变形。白纸黑字可选黑白增强，彩色票据和插画可保留原色。"
            )
        {
            shape = UI.Combo("按四边估算比例", "A4 纵向", "A4 横向", "正方形");
            color = UI.Combo("原色", "灰度", "黑白文字");
            Add(
                UI.Bar(
                    UI.Button(
                        "打开照片",
                        () =>
                        {
                            var f = UI.PickFiles(Pictures.Filter, false);
                            if (f.Length > 0)
                                Open(f[0]);
                        }
                    ),
                    shape,
                    color,
                    UI.Label("输出长边"),
                    edge = UI.Number(240, 3600, 2000, 72)
                )
            );
            save = UI.Button("保存扫描 PNG", Save);
            Add(
                UI.Bar(
                    UI.Button(
                        "还原四角",
                        () =>
                        {
                            canvas.ResetCorners();
                            tabs.SelectedIndex = 0;
                        }
                    ),
                    UI.Button("生成扫描预览", async () => await Render(), true),
                    save
                )
            );
            tabs = new TabControl { Dock = DockStyle.Fill };
            var points = new TabPage("选取四角");
            var painted = new TabPage("扫描预览");
            canvas = new PaperCanvas();
            points.Controls.Add(canvas);
            preview = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = canvas.BackColor,
            };
            painted.Controls.Add(preview);
            tabs.TabPages.AddRange(new[] { points, painted });
            Add(tabs, 100);
            canvas.Edited = Stale;
            shape.SelectedIndexChanged += (s, e) => Stale();
            color.SelectedIndexChanged += (s, e) => Stale();
            edge.ValueChanged += (s, e) => Stale();
            save.Enabled = false;
            Disposed += (s, e) =>
            {
                if (photo != null)
                    photo.Dispose();
                if (output != null)
                    output.Dispose();
            };
        }

        void Stale()
        {
            preview.Image = null;
            if (output != null)
            {
                output.Dispose();
                output = null;
            }
            save.Enabled = false;
            State.Text = "调整完毕后生成扫描预览";
        }

        public override void ReceiveFiles(string[] files)
        {
            Open(files[0]);
        }

        async void Open(string file)
        {
            await Run(
                async (t, p) =>
                {
                    var next = await Task.Run(() => DeskScan.Prepare(file), t);
                    if (photo != null)
                        photo.Dispose();
                    photo = next;
                    original = file;
                    canvas.Photo = photo;
                    canvas.ResetCorners();
                    tabs.SelectedIndex = 0;
                    return "已载入   ·   " + Path.GetFileName(file);
                }
            );
        }

        async Task Render()
        {
            if (photo == null)
            {
                State.Text = "请先打开纸张照片";
                return;
            }
            var points = canvas.Corners.ToArray();
            int shapeIndex = shape.SelectedIndex,
                mode = color.SelectedIndex,
                longest = (int)edge.Value;
            await Run(
                async (t, p) =>
                {
                    var next = await Task.Run(
                        () => DeskScan.Render(photo, points, shapeIndex, longest, mode, t),
                        t
                    );
                    Stale();
                    output = next;
                    preview.Image = next;
                    tabs.SelectedIndex = 1;
                    save.Enabled = true;
                    return "扫描结果 " + next.Width + " × " + next.Height + " 像素";
                }
            );
        }

        void Save()
        {
            if (output == null)
                return;
            var path = UI.SaveAs(Path.GetFileNameWithoutExtension(original) + "_扫描.png", "PNG 图片|*.png");
            if (path == null)
                return;
            Files.RequireSeparate(path, new[] { original });
            Files.Atomic(path, s => output.Save(s, ImageFormat.Png), true);
            State.Text = "已保存   ·   " + path;
        }
    }
}
