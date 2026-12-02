using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal class RegionPicker : Form
    {
        readonly Bitmap shot;
        Point start,
            current;
        bool dragging;
        public Rectangle Selection { get; private set; }

        RegionPicker(Bitmap image, Rectangle virtualScreen)
        {
            shot = image;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = virtualScreen;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            Text = "框选屏幕";
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmFlush();

        public static async Task<Bitmap> Pick(Form owner)
        {
            var bounds = SystemInformation.VirtualScreen;
            Pictures.CheckSize(bounds.Width, bounds.Height);
            var state = owner.WindowState;
            owner.Hide();
            try
            {
                await Task.Delay(180);
                DwmFlush();
                using (var desktop = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(desktop))
                        g.CopyFromScreen(
                            bounds.Location,
                            Point.Empty,
                            bounds.Size,
                            CopyPixelOperation.SourceCopy
                        );
                    using (var picker = new RegionPicker(desktop, bounds))
                    {
                        if (picker.ShowDialog() != DialogResult.OK)
                            return null;
                        return desktop.Clone(picker.Selection, PixelFormat.Format24bppRgb);
                    }
                }
            }
            finally
            {
                owner.Show();
                owner.WindowState = state;
                owner.Activate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.DrawImageUnscaled(shot, Point.Empty);
            var selection = Markup.Between(start, current, shot.Size);
            using (var dim = new SolidBrush(Color.FromArgb(100, 0, 0, 0)))
            using (var area = new Region(ClientRectangle))
            {
                if (dragging)
                    area.Exclude(selection);
                e.Graphics.FillRegion(dim, area);
            }
            if (dragging && selection.Width > 0 && selection.Height > 0)
            {
                using (var pen = new Pen(Color.FromArgb(116, 244, 194), 2))
                    e.Graphics.DrawRectangle(pen, selection);
            }
            string hint = dragging
                ? selection.Width + " × " + selection.Height + " px"
                : "拖动框选屏幕区域，Esc 或右键取消";
            using (var f = new Font("Microsoft YaHei UI", 11))
            {
                Size text = TextRenderer.MeasureText(hint, f);
                var mouse = PointToClient(Cursor.Position);
                int x = Math.Max(0, Math.Min(Width - text.Width - 12, mouse.X + 15)),
                    y = Math.Max(0, Math.Min(Height - text.Height - 10, mouse.Y + 22));
                var box = new Rectangle(x, y, text.Width + 12, text.Height + 8);
                e.Graphics.FillRectangle(Brushes.Black, box);
                TextRenderer.DrawText(
                    e.Graphics,
                    hint,
                    f,
                    box,
                    Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                );
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                DialogResult = DialogResult.Cancel;
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                start = current = e.Location;
                dragging = true;
                Capture = true;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            current = e.Location;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left)
                return;
            dragging = false;
            Capture = false;
            Selection = Markup.Between(start, e.Location, shot.Size);
            if (Selection.Width > 1 && Selection.Height > 1)
                DialogResult = DialogResult.OK;
            else
                Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message m, Keys key)
        {
            if (key == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                return true;
            }
            return base.ProcessCmdKey(ref m, key);
        }
    }
}
