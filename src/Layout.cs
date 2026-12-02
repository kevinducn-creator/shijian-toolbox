using System;
using System.Drawing;
using System.Windows.Forms;

namespace Shijian
{
    internal static class DpiLayout
    {
        public static float ScaleFor(Control c)
        {
            using (var g = c.CreateGraphics())
                return g.DpiX / 96f;
        }

        static int Px(int value, float scale)
        {
            return (int)Math.Round(value * scale);
        }

        static Padding Spacing(Padding value, float scale)
        {
            return new Padding(
                Px(value.Left, scale),
                Px(value.Top, scale),
                Px(value.Right, scale),
                Px(value.Bottom, scale)
            );
        }

        // The native fonts and text editors already follow system DPI. Scale only the
        // logical dimensions assigned to controls in code, including lazily built pages.
        public static void Prepare(Control root, float scale)
        {
            if (Math.Abs(scale - 1) < 0.01)
                return;
            root.SuspendLayout();
            try
            {
                root.Margin = Spacing(root.Margin, scale);
                root.Padding = Spacing(root.Padding, scale);
                if (root.MinimumSize != Size.Empty)
                    root.MinimumSize = new Size(
                        Px(root.MinimumSize.Width, scale),
                        Px(root.MinimumSize.Height, scale)
                    );
                if (!(root is Form))
                {
                    if (
                        (
                            root.Dock == DockStyle.Left
                            || root.Dock == DockStyle.Right
                            || root.Dock == DockStyle.None
                        ) && !root.AutoSize
                    )
                        root.Width = Px(root.Width, scale);
                    if (
                        (
                            root.Dock == DockStyle.Top
                            || root.Dock == DockStyle.Bottom
                            || root.Dock == DockStyle.None
                        )
                        && !root.AutoSize
                        && !(root is TextBoxBase)
                        && !(root is ComboBox)
                        && !(root is NumericUpDown)
                    )
                        root.Height = Px(root.Height, scale);
                    if (root is TextBoxBase && root.Dock == DockStyle.None && root.AutoSize)
                        root.Width = Px(root.Width, scale);
                    var lv = root as ListView;
                    if (lv != null)
                        foreach (ColumnHeader col in lv.Columns)
                            col.Width = Px(col.Width, scale);
                    var grid = root as DataGridView;
                    if (grid != null)
                    {
                        grid.RowTemplate.Height = Math.Max(Px(24, scale), grid.Font.Height + Px(5, scale));
                        grid.RowHeadersWidth = Px(grid.RowHeadersWidth, scale);
                        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
                    }
                }
                if (root is NumericUpDown || root is ComboBox || root is DataGridView || root is Tile)
                    return;
                foreach (Control child in root.Controls)
                    Prepare(child, scale);
            }
            finally
            {
                root.ResumeLayout(false);
            }
        }
    }
}
