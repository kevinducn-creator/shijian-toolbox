using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace Shijian
{
    internal static class Markup
    {
        public static Rectangle Between(Point a, Point b, Size image)
        {
            return Rectangle.Intersect(
                Rectangle.FromLTRB(
                    Math.Min(a.X, b.X),
                    Math.Min(a.Y, b.Y),
                    Math.Max(a.X, b.X),
                    Math.Max(a.Y, b.Y)
                ),
                new Rectangle(Point.Empty, image)
            );
        }

        public static void Draw(Graphics g, Image source, IEnumerable<Rectangle> masks, string stamp)
        {
            g.FillRectangle(Brushes.White, 0, 0, source.Width, source.Height);
            g.DrawImage(
                source,
                new Rectangle(0, 0, source.Width, source.Height),
                0,
                0,
                source.Width,
                source.Height,
                GraphicsUnit.Pixel
            );
            foreach (var r in masks)
                g.FillRectangle(Brushes.Black, r);
            if (String.IsNullOrWhiteSpace(stamp))
                return;
            float em = Math.Max(9, Math.Min(110, Math.Min(source.Width, source.Height) / 23f));
            using (var font = new Font("Microsoft YaHei UI", em, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(Color.FromArgb(110, 65, 81, 88)))
            {
                var size = g.MeasureString(stamp, font);
                float stepX = Math.Max(em * 10, size.Width + 3 * em),
                    stepY = em * 5;
                for (float y = em; y < source.Height + stepY; y += stepY)
                for (float x = -stepX / 2 + ((int)(y / stepY) % 2) * stepX / 2; x < source.Width; x += stepX)
                {
                    var state = g.Save();
                    g.TranslateTransform(x, y);
                    g.RotateTransform(-19);
                    g.DrawString(stamp, font, brush, 0, 0);
                    g.Restore(state);
                }
            }
        }

        public static Bitmap Flatten(Image source, IEnumerable<Rectangle> masks, string stamp)
        {
            var bmp = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
            try
            {
                using (var g = Graphics.FromImage(bmp))
                    Draw(g, source, masks, stamp);
                return bmp;
            }
            catch
            {
                bmp.Dispose();
                throw;
            }
        }
    }

    internal class MaskCanvas : Control
    {
        public Image Source;
        public string Stamp = "";
        public readonly List<Rectangle> Masks = new List<Rectangle>();
        public event Action Edited;
        Point begin,
            end;
        bool drawing;

        public MaskCanvas()
        {
            DoubleBuffered = true;
            BackColor = Color.White;
            Cursor = Cursors.Cross;
        }

        Point ImagePoint(Point p)
        {
            return new Point(
                (int)Math.Round((double)p.X * Source.Width / Math.Max(1, Width)),
                (int)Math.Round((double)p.Y * Source.Height / Math.Max(1, Height))
            );
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Source == null)
                return;
            var g = e.Graphics;
            g.ScaleTransform((float)Width / Source.Width, (float)Height / Source.Height);
            Markup.Draw(g, Source, Masks, Stamp);
            if (drawing)
                using (var brush = new SolidBrush(Color.FromArgb(180, 20, 48, 44)))
                    g.FillRectangle(brush, Markup.Between(begin, end, Source.Size));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Source == null || e.Button != MouseButtons.Left)
                return;
            begin = end = ImagePoint(e.Location);
            drawing = true;
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!drawing)
                return;
            end = ImagePoint(e.Location);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!drawing)
                return;
            end = ImagePoint(e.Location);
            var rect = Markup.Between(begin, end, Source.Size);
            drawing = false;
            Capture = false;
            if (rect.Width > 0 && rect.Height > 0)
            {
                Masks.Add(rect);
                if (Edited != null)
                    Edited();
            }
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (drawing && !Capture)
            {
                drawing = false;
                Invalidate();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Source != null)
                Source.Dispose();
            base.Dispose(disposing);
        }
    }

    internal class RedactPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            LoadFrom(files[0]);
        }

        readonly MaskCanvas canvas;
        readonly Panel viewport;
        readonly ComboBox zoom;
        readonly TextBox stamp;
        readonly Button undo;
        string original;

        public RedactPage()
            : base(
                "截图遮挡与水印",
                "拖出黑框遮住姓名、地址或订单号。可加平铺水印，导出时将所有内容合成一张新图片。"
            )
        {
            zoom = UI.Combo("适应窗口", "50%", "100%", "200%");
            zoom.Width = 106;
            Add(
                UI.Bar(
                    UI.Button(
                        "打开图片",
                        () =>
                        {
                            var f = UI.PickFiles(Pictures.Filter, false);
                            if (f.Length > 0)
                                LoadFrom(f[0]);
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
                            using (var img = Clipboard.GetImage())
                                SetImage(img, null);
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
                    zoom
                )
            );
            stamp = new TextBox { Width = 225, MaxLength = 55 };
            undo = UI.Button("撤销上一框", Undo);
            undo.Enabled = false;
            Add(UI.Bar(UI.Label("水印文字"), stamp, undo));
            canvas = new MaskCanvas { Location = Point.Empty, Size = new Size(1, 1) };
            viewport = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(226, 233, 229),
                AutoScroll = true,
                AllowDrop = true,
            };
            viewport.Controls.Add(canvas);
            Add(viewport, 100);
            Add(
                UI.Bar(
                    UI.Button("保存遮挡图", () => Export(false), true),
                    UI.Button("复制成品图", () => Export(true))
                )
            );
            canvas.Edited += Changed;
            stamp.TextChanged += (s, e) =>
            {
                canvas.Stamp = stamp.Text;
                canvas.Invalidate();
            };
            zoom.SelectedIndexChanged += (s, e) => Fit();
            viewport.Resize += (s, e) => Fit();
            viewport.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = DragDropEffects.Copy;
            };
            viewport.DragDrop += (s, e) =>
            {
                var f = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (f.Length > 0)
                    LoadFrom(f[0]);
            };
        }

        void LoadFrom(string file)
        {
            using (var im = Pictures.Load(file))
                SetImage(im, file);
        }

        void SetImage(Image img, string path)
        {
            Pictures.CheckSize(img.Width, img.Height);
            var copy = new Bitmap(img);
            var prev = canvas.Source;
            canvas.Source = copy;
            if (prev != null)
                prev.Dispose();
            canvas.Masks.Clear();
            original = path;
            zoom.SelectedIndex = 0;
            Fit();
            Changed();
        }

        void Fit()
        {
            if (canvas.Source == null || viewport.ClientSize.Width < 2 || viewport.ClientSize.Height < 2)
                return;
            var image = canvas.Source;
            var area = viewport.ClientSize;
            double factor =
                zoom.SelectedIndex < 1
                    ? Math.Min(1, Math.Min((area.Width - 2d) / image.Width, (area.Height - 2d) / image.Height))
                    : new[] { 1d, .5d, 1d, 2d }[zoom.SelectedIndex];
            canvas.Size = new Size(
                Math.Max(1, (int)Math.Round(image.Width * factor)),
                Math.Max(1, (int)Math.Round(image.Height * factor))
            );
            canvas.Invalidate();
        }

        void Changed()
        {
            undo.Enabled = canvas.Masks.Count > 0;
            if (canvas.Source != null)
                State.Text =
                    canvas.Source.Width
                    + " × "
                    + canvas.Source.Height
                    + " 像素   ·   "
                    + canvas.Masks.Count
                    + " 个遮挡框";
        }

        void Undo()
        {
            if (canvas.Masks.Count == 0)
                return;
            canvas.Masks.RemoveAt(canvas.Masks.Count - 1);
            canvas.Invalidate();
            Changed();
        }

        void Export(bool clipboard)
        {
            if (canvas.Source == null)
            {
                State.Text = "请先打开图片或粘贴截图";
                return;
            }
            string file = null;
            if (!clipboard)
            {
                file = UI.SaveAs(
                    (original == null ? "截图" : Path.GetFileNameWithoutExtension(original)) + "_处理.png",
                    "PNG 图片|*.png"
                );
                if (file == null)
                    return;
                if (original != null)
                    Files.RequireSeparate(file, new[] { original });
            }
            using (var image = Markup.Flatten(canvas.Source, canvas.Masks, canvas.Stamp))
            {
                if (clipboard)
                {
                    Clipboard.SetImage(image);
                    State.Text = "已复制处理后的图片";
                }
                else
                {
                    Files.Atomic(file, s => image.Save(s, ImageFormat.Png), true);
                    State.Text = "已导出   ·   " + file;
                }
            }
        }
    }
}
