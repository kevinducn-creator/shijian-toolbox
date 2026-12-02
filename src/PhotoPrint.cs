extern alias PdfLib;
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PdfLib::PdfSharp.Drawing;
using PdfLib::PdfSharp.Pdf;

namespace Shijian
{
    internal class SheetLayout
    {
        public double Width,
            Height,
            PhotoW,
            PhotoH,
            Gap,
            Left,
            Top;
        public int Cols,
            Rows;
    }

    internal static class PhotoPaper
    {
        public static RectangleF Crop(Size source, double aspect, double zoom, double cx, double cy)
        {
            if (aspect <= 0 || zoom < 1 || source.Width <= 0 || source.Height <= 0)
                throw new ArgumentException("图像裁切参数无效。");
            double w = Math.Min(source.Width, source.Height * aspect) / zoom,
                h = w / aspect;
            float x = (float)Math.Min(source.Width - w, Math.Max(0, cx * source.Width - w / 2)),
                y = (float)Math.Min(source.Height - h, Math.Max(0, cy * source.Height - h / 2));
            return new RectangleF(x, y, (float)w, (float)h);
        }

        static SheetLayout Fit(double w, double h, double photoW, double photoH, double gap, double margin)
        {
            int cols = Math.Max(0, (int)Math.Floor((w - 2 * margin + gap) / (photoW + gap))),
                rows = Math.Max(0, (int)Math.Floor((h - 2 * margin + gap) / (photoH + gap)));
            return new SheetLayout
            {
                Width = w,
                Height = h,
                PhotoW = photoW,
                PhotoH = photoH,
                Gap = gap,
                Cols = cols,
                Rows = rows,
                Left = (w - cols * photoW - Math.Max(0, cols - 1) * gap) / 2,
                Top = (h - rows * photoH - Math.Max(0, rows - 1) * gap) / 2,
            };
        }

        public static SheetLayout Arrange(bool a4, double photoW, double photoH, double gap, double margin)
        {
            if (photoW <= 0 || photoH <= 0 || gap < 0 || margin < 0)
                throw new ArgumentException("纸张尺寸必须大于零，间距和纸边须为非负数。");
            double w = a4 ? 210 : 101.6,
                h = a4 ? 297 : 152.4;
            var portrait = Fit(w, h, photoW, photoH, gap, margin);
            var landscape = Fit(h, w, photoW, photoH, gap, margin);
            var best = portrait.Cols * portrait.Rows >= landscape.Cols * landscape.Rows ? portrait : landscape;
            if (best.Rows * best.Cols < 1)
                throw new ArgumentException("当前照片尺寸和纸边超出纸张可排范围。");
            return best;
        }

        public static Bitmap Photo(Image image, double wmm, double hmm, double zoom, double cx, double cy)
        {
            int w = Math.Max(1, (int)Math.Round(wmm * 300 / 25.4)),
                h = Math.Max(1, (int)Math.Round(hmm * 300 / 25.4));
            var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            bmp.SetResolution(300, 300);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var rect = Crop(image.Size, wmm / hmm, zoom, cx, cy);
                using (var attrs = new ImageAttributes())
                {
                    attrs.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(
                        image,
                        new Rectangle(0, 0, w, h),
                        rect.X,
                        rect.Y,
                        rect.Width,
                        rect.Height,
                        GraphicsUnit.Pixel,
                        attrs
                    );
                }
            }
            return bmp;
        }

        public static void Pdf(Image photo, SheetLayout sheet, string output, bool marks)
        {
            const double pt = 72 / 25.4;
            using (var doc = new PdfDocument())
            using (var ms = new MemoryStream())
            {
                photo.Save(ms, ImageFormat.Png);
                ms.Position = 0;
                using (var image = XImage.FromStream(ms))
                {
                    var page = doc.AddPage();
                    page.Width = XUnit.FromPoint(sheet.Width * pt);
                    page.Height = XUnit.FromPoint(sheet.Height * pt);
                    using (var g = XGraphics.FromPdfPage(page))
                    {
                        var pen = new XPen(XColor.FromArgb(160, 160, 160), .3);
                        for (int r = 0; r < sheet.Rows; r++)
                        for (int c = 0; c < sheet.Cols; c++)
                        {
                            double x = (sheet.Left + c * (sheet.PhotoW + sheet.Gap)) * pt,
                                y = (sheet.Top + r * (sheet.PhotoH + sheet.Gap)) * pt,
                                w = sheet.PhotoW * pt,
                                h = sheet.PhotoH * pt;
                            g.DrawImage(image, x, y, w, h);
                            if (marks)
                            {
                                double len = Math.Min(1.6, sheet.Gap / 2) * pt;
                                foreach (var sx in new[] { 0, 1 })
                                foreach (var sy in new[] { 0, 1 })
                                {
                                    double cornerX = x + w * sx,
                                        cornerY = y + h * sy;
                                    g.DrawLine(
                                        pen,
                                        cornerX,
                                        cornerY,
                                        cornerX + (sx == 0 ? -len : len),
                                        cornerY
                                    );
                                    g.DrawLine(
                                        pen,
                                        cornerX,
                                        cornerY,
                                        cornerX,
                                        cornerY + (sy == 0 ? -len : len)
                                    );
                                }
                            }
                        }
                    }
                    Files.Atomic(output, s => doc.Save(s, false), true);
                }
            }
        }
    }

    internal class CropView : Control
    {
        public Image Source;
        public double Aspect = 25d / 35,
            Zoom = 1,
            Cx = .5,
            Cy = .5;
        Point? last;
        public event Action Edited;

        public CropView()
        {
            DoubleBuffered = true;
            Dock = DockStyle.Fill;
            BackColor = Color.FromArgb(225, 233, 227);
            Cursor = Cursors.SizeAll;
        }

        RectangleF Target()
        {
            float h = Math.Max(1, Height - 16),
                w = (float)(h * Aspect);
            if (w > Width - 16)
            {
                w = Math.Max(1, Width - 16);
                h = (float)(w / Aspect);
            }
            return new RectangleF((Width - w) / 2, (Height - h) / 2, w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Source == null)
                return;
            var f = Target();
            var c = PhotoPaper.Crop(Source.Size, Aspect, Zoom, Cx, Cy);
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.FillRectangle(Brushes.White, f);
            e.Graphics.DrawImage(Source, f, c, GraphicsUnit.Pixel);
            using (var p = new Pen(Color.FromArgb(170, 255, 255, 255), 1))
            {
                p.DashStyle = DashStyle.Dash;
                for (int i = 1; i <= 2; i++)
                {
                    e.Graphics.DrawLine(p, f.X + f.Width * i / 3, f.Y, f.X + f.Width * i / 3, f.Bottom);
                    e.Graphics.DrawLine(p, f.X, f.Y + f.Height * i / 3, f.Right, f.Y + f.Height * i / 3);
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Source != null && Target().Contains(e.Location))
            {
                last = e.Location;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!last.HasValue || Source == null)
                return;
            var frame = Target();
            var crop = PhotoPaper.Crop(Source.Size, Aspect, Zoom, Cx, Cy);
            double x = crop.X + crop.Width / 2 - (e.X - last.Value.X) * crop.Width / frame.Width,
                y = crop.Y + crop.Height / 2 - (e.Y - last.Value.Y) * crop.Height / frame.Height;
            Cx = Math.Max(crop.Width / 2, Math.Min(Source.Width - crop.Width / 2, x)) / Source.Width;
            Cy = Math.Max(crop.Height / 2, Math.Min(Source.Height - crop.Height / 2, y)) / Source.Height;
            last = e.Location;
            Invalidate();
            if (Edited != null)
                Edited();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            last = null;
            Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
                last = null;
            base.OnMouseCaptureChanged(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Source != null)
                Source.Dispose();
            base.Dispose(disposing);
        }
    }

    internal class PhotoPrintPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            Set(files[0]);
        }

        readonly CropView crop;
        readonly NumericUpDown width,
            height,
            gap,
            margin,
            zoom;
        readonly ComboBox preset,
            paper;
        readonly CheckBox marks;
        string source;

        public PhotoPrintPage()
            : base(
                "照片冲印排版",
                "按毫米裁出照片，拖动画面调整取景。导出带真实纸张尺寸的 PDF，打印时选择「实际大小 / 100%」。"
            )
        {
            preset = UI.Combo("25 × 35 mm", "35 × 45 mm", "35 × 49 mm", "自定义尺寸");
            width = UI.Number(5, 180, 25, 58);
            height = UI.Number(5, 250, 35, 58);
            Add(
                UI.Bar(
                    UI.Button(
                        "打开照片",
                        () =>
                        {
                            var f = UI.PickFiles(Pictures.Filter, false);
                            if (f.Length > 0)
                                Set(f[0]);
                        }
                    ),
                    preset,
                    UI.Label("宽 mm"),
                    width,
                    UI.Label("高 mm"),
                    height
                )
            );
            zoom = UI.Number(100, 500, 100, 70);
            Add(
                UI.Bar(
                    UI.Label("取景放大 %"),
                    zoom,
                    UI.Button(
                        "居中",
                        () =>
                        {
                            crop.Cx = crop.Cy = .5;
                            zoom.Value = 100;
                            crop.Invalidate();
                        }
                    )
                )
            );
            crop = new CropView();
            Add(crop, 100);
            paper = UI.Combo("6 × 4 英寸相纸", "A4 纸");
            gap = UI.Number(0, 15, 3, 50);
            margin = UI.Number(0, 30, 4, 50);
            marks = new CheckBox
            {
                Text = "裁切标记",
                AutoSize = true,
                Checked = true,
                Margin = new Padding(0, 8, 4, 0),
            };
            Add(UI.Bar(paper, UI.Label("间距 mm"), gap, UI.Label("纸边 mm"), margin, marks));
            Add(
                UI.Bar(
                    UI.Button("导出冲印 PDF", () => Export(true), true),
                    UI.Button("保存单张 PNG", () => Export(false))
                )
            );
            preset.SelectedIndexChanged += (s, e) =>
            {
                int i = preset.SelectedIndex;
                if (i < 3)
                {
                    width.Value = i == 0 ? 25 : 35;
                    height.Value = new[] { 35, 45, 49 }[i];
                }
                width.Enabled = height.Enabled = i == 3;
                RefreshView();
            };
            width.Enabled = height.Enabled = false;
            foreach (var n in new[] { width, height, gap, margin, zoom })
                n.ValueChanged += (s, e) => RefreshView();
            paper.SelectedIndexChanged += (s, e) => RefreshView();
            RefreshView();
        }

        void Set(string path)
        {
            using (var img = Pictures.Load(path))
            {
                var next = new Bitmap(img);
                var old = crop.Source;
                crop.Source = next;
                if (old != null)
                    old.Dispose();
            }
            source = path;
            crop.Cx = crop.Cy = .5;
            zoom.Value = 100;
            RefreshView();
        }

        SheetLayout Sheet()
        {
            return PhotoPaper.Arrange(
                paper.SelectedIndex == 1,
                (double)width.Value,
                (double)height.Value,
                (double)gap.Value,
                (double)margin.Value
            );
        }

        void RefreshView()
        {
            crop.Aspect = (double)width.Value / (double)height.Value;
            crop.Zoom = (double)zoom.Value / 100;
            crop.Invalidate();
            try
            {
                var s = Sheet();
                State.Text =
                    s.Width
                    + " × "
                    + s.Height
                    + " mm   ·   "
                    + s.Cols
                    + " 列 × "
                    + s.Rows
                    + " 行   ·   每页 "
                    + (s.Cols * s.Rows)
                    + " 张";
            }
            catch (ArgumentException ex)
            {
                State.Text = ex.Message;
            }
        }

        void Export(bool pdf)
        {
            if (crop.Source == null)
            {
                State.Text = "请先打开照片";
                return;
            }
            var sheet = pdf ? Sheet() : null;
            var path = UI.SaveAs(
                pdf ? "照片冲印.pdf" : "单张照片.png",
                pdf ? "PDF 文档|*.pdf" : "PNG 图片|*.png"
            );
            if (path == null)
                return;
            Files.RequireSeparate(path, new[] { source });
            using (
                var image = PhotoPaper.Photo(
                    crop.Source,
                    (double)width.Value,
                    (double)height.Value,
                    crop.Zoom,
                    crop.Cx,
                    crop.Cy
                )
            )
            {
                if (pdf)
                    PhotoPaper.Pdf(image, sheet, path, marks.Checked);
                else
                    Files.Atomic(path, s => image.Save(s, ImageFormat.Png), true);
            }
            State.Text = "已保存   ·   " + path;
        }
    }
}
