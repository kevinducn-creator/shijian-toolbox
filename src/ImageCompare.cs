using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal sealed class PixelComparison : IDisposable
    {
        public Bitmap A,
            B,
            Map;
        public long Changed,
            Total;
        public Rectangle Bounds;

        public void Dispose()
        {
            if (A != null)
                A.Dispose();
            if (B != null)
                B.Dispose();
            if (Map != null)
                Map.Dispose();
        }

        static Bitmap ConvertImage(Image src, Size size)
        {
            var b = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            try
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode =
                        src.Size == size
                            ? InterpolationMode.NearestNeighbor
                            : InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(
                        src,
                        new Rectangle(Point.Empty, size),
                        0,
                        0,
                        src.Width,
                        src.Height,
                        GraphicsUnit.Pixel
                    );
                }
                return b;
            }
            catch
            {
                b.Dispose();
                throw;
            }
        }

        public static PixelComparison Compare(
            string first,
            string second,
            bool scale,
            int tolerance,
            CancellationToken t
        )
        {
            if (tolerance < 0 || tolerance > 255)
                throw new ArgumentOutOfRangeException("tolerance");
            var result = new PixelComparison();
            try
            {
                using (var a = Pictures.Load(first))
                using (var b = Pictures.Load(second))
                {
                    Size right = scale ? a.Size : b.Size;
                    int width = Math.Max(a.Width, right.Width),
                        height = Math.Max(a.Height, right.Height);
                    if ((long)width * height > 16000000)
                        throw new IOException("对照画布上限为 1600 万像素，请先裁剪或缩小图片。");
                    result.A = ConvertImage(a, a.Size);
                    result.B = ConvertImage(b, right);
                    result.Map = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                }
                result.Analyze(tolerance, t);
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        static BitmapData Lock(Bitmap b, ImageLockMode mode)
        {
            return b.LockBits(new Rectangle(Point.Empty, b.Size), mode, PixelFormat.Format32bppArgb);
        }

        void Analyze(int tolerance, CancellationToken t)
        {
            int w = Map.Width,
                h = Map.Height;
            var a = new byte[A.Width * 4];
            var b = new byte[B.Width * 4];
            var row = new byte[w * 4];
            var asize = A.Size;
            var bsize = B.Size;
            int minX = w,
                minY = h,
                maxX = -1,
                maxY = -1;
            BitmapData da = null,
                db = null,
                dm = null;
            try
            {
                da = Lock(A, ImageLockMode.ReadOnly);
                db = Lock(B, ImageLockMode.ReadOnly);
                dm = Lock(Map, ImageLockMode.WriteOnly);
                for (int y = 0; y < h; y++)
                {
                    t.ThrowIfCancellationRequested();
                    if (y < asize.Height)
                        Marshal.Copy(IntPtr.Add(da.Scan0, y * da.Stride), a, 0, a.Length);
                    if (y < bsize.Height)
                        Marshal.Copy(IntPtr.Add(db.Scan0, y * db.Stride), b, 0, b.Length);
                    for (int x = 0; x < w; x++)
                    {
                        int i = x * 4;
                        bool inA = y < asize.Height && x < asize.Width,
                            inB = y < bsize.Height && x < bsize.Width;
                        if (!inA && !inB)
                        {
                            row[i] = row[i + 1] = row[i + 2] = row[i + 3] = 0;
                            continue;
                        }
                        Total++;
                        bool different = inA != inB;
                        if (!different)
                        {
                            int aa = a[i + 3],
                                ab = b[i + 3];
                            different = Math.Abs(aa - ab) > tolerance;
                            for (int c = 0; c < 3 && !different; c++)
                                different = Math.Abs(a[i + c] * aa - b[i + c] * ab) > tolerance * 255;
                        }
                        if (different)
                        {
                            row[i] = 115;
                            row[i + 1] = 46;
                            row[i + 2] = 211;
                            row[i + 3] = 255;
                            Changed++;
                            minX = Math.Min(minX, x);
                            minY = Math.Min(minY, y);
                            maxX = Math.Max(maxX, x);
                            maxY = Math.Max(maxY, y);
                        }
                        else
                        {
                            int lum = (30 * a[i + 2] + 59 * a[i + 1] + 11 * a[i]) / 100;
                            int opaqueLum = (lum * a[i + 3] + 255 * (255 - a[i + 3])) / 255;
                            row[i] = row[i + 1] = row[i + 2] = (byte)(165 + opaqueLum * 90 / 255);
                            row[i + 3] = 255;
                        }
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(dm.Scan0, y * dm.Stride), row.Length);
                }
            }
            finally
            {
                if (dm != null)
                    Map.UnlockBits(dm);
                if (db != null)
                    B.UnlockBits(db);
                if (da != null)
                    A.UnlockBits(da);
            }
            Bounds = maxX < 0 ? Rectangle.Empty : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
        }
    }

    internal class CompareSurface : Control
    {
        public PixelComparison Data;
        public bool Heat;
        public float Fraction = .5f;
        public Action<float> SplitChanged;
        float zoom = 1,
            panX,
            panY;
        Point drag;
        bool panning;

        public CompareSurface()
        {
            Dock = DockStyle.Fill;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.FromArgb(229, 235, 230);
            TabStop = true;
        }

        public void ResetView()
        {
            zoom = 1;
            panX = panY = 0;
            Invalidate();
        }

        float ScaleFactor()
        {
            return Data == null
                ? 1
                : Math.Max(
                    .0001f,
                    Math.Min(Width / (float)Data.Map.Width, Height / (float)Data.Map.Height) * zoom
                );
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Data == null)
            {
                TextRenderer.DrawText(
                    e.Graphics,
                    "选择两张图片后生成对照",
                    Font,
                    ClientRectangle,
                    UI.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                );
                return;
            }
            var g = e.Graphics;
            float s = ScaleFactor(),
                cx = (Width - Data.Map.Width * s) / 2 + panX,
                cy = (Height - Data.Map.Height * s) / 2 + panY;
            g.InterpolationMode =
                s >= 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            Action<Image> draw = image =>
                g.DrawImage(
                    image,
                    new RectangleF(cx, cy, image.Width * s, image.Height * s),
                    new RectangleF(0, 0, image.Width, image.Height),
                    GraphicsUnit.Pixel
                );
            if (Heat)
                draw(Data.Map);
            else
            {
                int split = (int)Math.Round(Width * Fraction);
                var state = g.Save();
                g.SetClip(new Rectangle(0, 0, split, Height));
                draw(Data.A);
                g.Restore(state);
                state = g.Save();
                g.SetClip(new Rectangle(split, 0, Math.Max(0, Width - split), Height));
                draw(Data.B);
                g.Restore(state);
                using (var pen = new Pen(UI.Green, 3))
                    g.DrawLine(pen, split, 0, split, Height);
            }
        }

        void At(Point p)
        {
            if (Data == null || Heat)
                return;
            Fraction = Math.Max(0, Math.Min(1, p.X / (float)Math.Max(1, Width)));
            if (SplitChanged != null)
                SplitChanged(Fraction);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (Data == null)
                return;
            Capture = true;
            if (e.Button == MouseButtons.Right)
            {
                panning = true;
                drag = e.Location;
            }
            else if (e.Button == MouseButtons.Left)
                At(e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Data == null)
                return;
            if (panning)
            {
                panX += e.X - drag.X;
                panY += e.Y - drag.Y;
                drag = e.Location;
                Invalidate();
            }
            else if (Capture && e.Button == MouseButtons.Left)
                At(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            panning = false;
            Capture = false;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Data == null)
                return;
            float before = zoom;
            zoom = Math.Max(.25f, Math.Min(32f, zoom * (e.Delta > 0 ? 1.25f : .8f)));
            float ratio = zoom / before;
            panX = (e.X - Width / 2f) * (1 - ratio) + panX * ratio;
            panY = (e.Y - Height / 2f) * (1 - ratio) + panY * ratio;
            Invalidate();
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            ResetView();
        }
    }

    internal class ImageComparePage : Page
    {
        readonly TextBox pathA,
            pathB;
        readonly ComboBox align,
            mode;
        readonly NumericUpDown tolerance;
        readonly TrackBar split;
        readonly CompareSurface canvas;
        readonly Button export;
        PixelComparison result;

        public ImageComparePage()
            : base(
                "图片改动对照",
                "左右拖动分界查看两版截图，或用玫红色标出发生变化的像素。滚轮放大，按住右键平移，双击复位。"
            )
        {
            pathA = new TextBox { Width = 310 };
            pathB = new TextBox { Width = 310 };
            Add(Picker(pathA, "原图 A"));
            Add(Picker(pathB, "新版 B"));
            align = UI.Combo("左上角逐像素对齐", "把 B 缩放到 A 尺寸");
            tolerance = UI.Number(0, 255, 0, 60);
            Add(
                UI.Bar(
                    align,
                    UI.Label("通道容差"),
                    tolerance,
                    UI.Button("生成对照", async () => await Compare(), true)
                )
            );
            mode = UI.Combo("左右滑杆", "像素差异图");
            split = new TrackBar
            {
                Minimum = 0,
                Maximum = 1000,
                Value = 500,
                TickStyle = TickStyle.None,
                Height = 27,
                Width = 180,
                AutoSize = false,
            };
            export = UI.Button("导出差异 PNG", Export);
            Add(UI.Bar(mode, split, export));
            canvas = new CompareSurface();
            Add(canvas, 100);
            export.Enabled = false;
            mode.SelectedIndexChanged += (s, e) =>
            {
                canvas.Heat = mode.SelectedIndex == 1;
                split.Enabled = !canvas.Heat;
                canvas.Invalidate();
            };
            split.ValueChanged += (s, e) =>
            {
                canvas.Fraction = split.Value / 1000f;
                canvas.Invalidate();
            };
            canvas.SplitChanged = f => split.Value = (int)Math.Round(1000 * f);
            pathA.TextChanged += (s, e) => Clear();
            pathB.TextChanged += (s, e) => Clear();
            align.SelectedIndexChanged += (s, e) => Clear();
            tolerance.ValueChanged += (s, e) => Clear();
            Disposed += (s, e) =>
            {
                if (result != null)
                    result.Dispose();
            };
        }

        FlowLayoutPanel Picker(TextBox field, string title)
        {
            return UI.Bar(
                UI.Label(title),
                field,
                UI.Button(
                    "选择图片",
                    () =>
                    {
                        var f = UI.PickFiles(Pictures.Filter, false);
                        if (f.Length > 0)
                            field.Text = f[0];
                    }
                )
            );
        }

        public override void ReceiveFiles(string[] files)
        {
            if (files.Length >= 2)
            {
                pathA.Text = files[0];
                pathB.Text = files[1];
            }
            else if (String.IsNullOrEmpty(pathA.Text))
                pathA.Text = files[0];
            else
                pathB.Text = files[0];
        }

        void Clear()
        {
            canvas.Data = null;
            if (result != null)
            {
                result.Dispose();
                result = null;
            }
            canvas.Invalidate();
            export.Enabled = false;
            State.Text = "请重新生成对照";
        }

        async Task Compare()
        {
            var a = pathA.Text.Trim().Trim('"');
            var b = pathB.Text.Trim().Trim('"');
            if (!File.Exists(a) || !File.Exists(b))
            {
                State.Text = "请先选择两张可读取的图片";
                return;
            }
            bool fit = align.SelectedIndex == 1;
            int delta = (int)tolerance.Value;
            await Run(
                async (t, p) =>
                {
                    var next = await Task.Run(() => PixelComparison.Compare(a, b, fit, delta, t), t);
                    Clear();
                    result = next;
                    canvas.Data = next;
                    canvas.ResetView();
                    export.Enabled = true;
                    return "差异 "
                        + next.Changed.ToString("N0")
                        + " / "
                        + next.Total.ToString("N0")
                        + " 像素   ·   "
                        + (next.Changed / (double)next.Total).ToString("P2")
                        + (
                            next.Changed > 0
                                ? "   ·   外接框 "
                                    + next.Bounds.Width
                                    + " × "
                                    + next.Bounds.Height
                                    + "，从 ("
                                    + next.Bounds.X
                                    + ", "
                                    + next.Bounds.Y
                                    + ") 开始"
                                : ""
                        );
                }
            );
        }

        void Export()
        {
            if (result == null)
                return;
            string path = UI.SaveAs("像素差异.png", "PNG 图片|*.png");
            if (path == null)
                return;
            Files.RequireSeparate(path, new[] { pathA.Text.Trim().Trim('"'), pathB.Text.Trim().Trim('"') });
            Files.Atomic(path, s => result.Map.Save(s, ImageFormat.Png), true);
            State.Text = "已导出   ·   " + path;
        }
    }
}
