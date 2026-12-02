using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal class SpaceNode
    {
        public string Name,
            Path;
        public long Bytes,
            Direct;
        public int Count,
            DirectCount;
        public SpaceNode Parent;
        public List<SpaceNode> Children = new List<SpaceNode>();
    }

    internal class SizeEntry
    {
        public string Name,
            Path;
        public long Bytes;
        public int Count;
        public SpaceNode Node;
    }

    internal class SpaceReport
    {
        public SpaceNode Root;
        public List<SizeEntry> Biggest = new List<SizeEntry>();
        public Dictionary<string, SizeEntry> Types = new Dictionary<string, SizeEntry>(
            StringComparer.OrdinalIgnoreCase
        );
        public List<string> Errors = new List<string>();
        public int Links;
    }

    internal static class SpaceScan
    {
        static SpaceNode Ensure(string dir, Dictionary<string, SpaceNode> cached)
        {
            dir = Folders.Root(dir);
            SpaceNode found;
            if (cached.TryGetValue(dir, out found))
                return found;
            var info = new DirectoryInfo(dir);
            if (info.Parent == null)
                throw new IOException("目录层级发生变化。");
            var parent = Ensure(info.Parent.FullName, cached);
            found = new SpaceNode
            {
                Name = info.Name,
                Path = info.FullName,
                Parent = parent,
            };
            parent.Children.Add(found);
            cached.Add(dir, found);
            return found;
        }

        public static SpaceReport Run(string root, CancellationToken t, IProgress<string> p)
        {
            var info = new DirectoryInfo(root);
            var report = new SpaceReport
            {
                Root = new SpaceNode { Name = info.Name, Path = info.FullName },
            };
            var dirs = new Dictionary<string, SpaceNode>(StringComparer.OrdinalIgnoreCase)
            {
                { Folders.Root(root), report.Root },
            };
            var top = new SortedSet<SizeEntry>(
                Comparer<SizeEntry>.Create(
                    (a, b) =>
                    {
                        int c = a.Bytes.CompareTo(b.Bytes);
                        return c != 0 ? c : StringComparer.Ordinal.Compare(a.Path, b.Path);
                    }
                )
            );
            foreach (var path in Duplicates.Walk(root, report.Errors.Add, () => report.Links++, t))
            {
                long size;
                try
                {
                    size = new FileInfo(path).Length;
                }
                catch (Exception ex)
                {
                    report.Errors.Add(path + " · " + ex.Message);
                    continue;
                }
                var dir = Ensure(Path.GetDirectoryName(path), dirs);
                dir.Direct += size;
                dir.DirectCount++;
                for (var node = dir; node != null; node = node.Parent)
                {
                    node.Bytes += size;
                    node.Count++;
                }
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext.Length == 0)
                    ext = "无扩展名";
                SizeEntry type;
                if (!report.Types.TryGetValue(ext, out type))
                    report.Types[ext] = type = new SizeEntry { Name = ext };
                type.Bytes += size;
                type.Count++;
                if (top.Count < 200 || size >= top.Min.Bytes)
                {
                    top.Add(
                        new SizeEntry
                        {
                            Name = Path.GetFileName(path),
                            Path = path,
                            Bytes = size,
                            Count = 1,
                        }
                    );
                    if (top.Count > 200)
                        top.Remove(top.Min);
                }
                if (report.Root.Count % 300 == 0)
                    p.Report("已读取 " + report.Root.Count + " 个文件   ·   " + Files.Size(report.Root.Bytes));
            }
            report.Biggest = top.Reverse().ToList();
            return report;
        }

        public static List<SizeEntry> Children(SpaceNode node)
        {
            var list = node
                .Children.Select(c => new SizeEntry
                {
                    Name = c.Name,
                    Path = c.Path,
                    Bytes = c.Bytes,
                    Count = c.Count,
                    Node = c,
                })
                .ToList();
            if (node.DirectCount > 0)
                list.Add(
                    new SizeEntry
                    {
                        Name = "本层文件",
                        Path = node.Path,
                        Bytes = node.Direct,
                        Count = node.DirectCount,
                    }
                );
            return list.OrderByDescending(e => e.Bytes).ToList();
        }
    }

    internal class MapBox
    {
        public SizeEntry Entry;
        public RectangleF Bounds;
    }

    internal class DiskMap : Control
    {
        public List<SizeEntry> Items = new List<SizeEntry>();
        List<MapBox> boxes = new List<MapBox>();
        public event Action<SizeEntry> Picked;
        static readonly Color[] Palette =
        {
            Color.FromArgb(31, 102, 88),
            Color.FromArgb(45, 99, 122),
            Color.FromArgb(127, 83, 47),
            Color.FromArgb(85, 98, 64),
            Color.FromArgb(75, 84, 118),
            Color.FromArgb(119, 77, 86),
        };

        public DiskMap()
        {
            Dock = DockStyle.Fill;
            DoubleBuffered = true;
            BackColor = UI.Paper;
            Cursor = Cursors.Hand;
        }

        public static void Split(List<SizeEntry> list, int start, int end, RectangleF rect, List<MapBox> output)
        {
            if (start >= end)
                return;
            if (end - start == 1)
            {
                output.Add(new MapBox { Entry = list[start], Bounds = rect });
                return;
            }
            double total = 0;
            for (int i = start; i < end; i++)
                total += list[i].Bytes;
            if (total <= 0)
                return;
            int cut = start + 1;
            double left = list[start].Bytes;
            while (cut < end - 1 && Math.Abs((left + list[cut].Bytes) - total / 2) < Math.Abs(left - total / 2))
            {
                left += list[cut].Bytes;
                cut++;
            }
            RectangleF a = rect,
                b = rect;
            float ratio = (float)(left / total);
            if (rect.Width >= rect.Height)
            {
                a.Width *= ratio;
                b.X += a.Width;
                b.Width -= a.Width;
            }
            else
            {
                a.Height *= ratio;
                b.Y += a.Height;
                b.Height -= a.Height;
            }
            Split(list, start, cut, a, output);
            Split(list, cut, end, b, output);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            boxes.Clear();
            var list = Items.Where(x => x.Bytes > 0).Take(15).ToList();
            if (Items.Count > 15)
            {
                long others = Items.Skip(15).Sum(x => x.Bytes);
                if (others > 0)
                    list.Add(new SizeEntry { Name = "其余项目", Bytes = others });
            }
            Split(list, 0, list.Count, ClientRectangle, boxes);
            float scale = e.Graphics.DpiX / 96;
            for (int i = 0; i < boxes.Count; i++)
            {
                var r = Rectangle.Round(boxes[i].Bounds);
                r.Inflate(-1, -1);
                if (r.Width <= 0 || r.Height <= 0)
                    continue;
                using (var brush = new SolidBrush(Palette[i % Palette.Length]))
                    e.Graphics.FillRectangle(brush, r);
                if (r.Width < 52 * scale || r.Height < 20 * scale)
                    continue;
                r.Inflate(-(int)(6 * scale), -(int)(3 * scale));
                var item = boxes[i].Entry;
                var nameRect = new Rectangle(r.X, r.Y, r.Width, Font.Height + 4);
                TextRenderer.DrawText(
                    e.Graphics,
                    item.Name,
                    Font,
                    nameRect,
                    Color.White,
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding
                );
                if (r.Height >= Font.Height * 2 + 6)
                    TextRenderer.DrawText(
                        e.Graphics,
                        Files.Size(item.Bytes),
                        Font,
                        new Rectangle(r.X, r.Y + Font.Height + 2, r.Width, r.Height - Font.Height - 2),
                        Color.White,
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding
                    );
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            var box = boxes.FirstOrDefault(x => x.Bounds.Contains(e.Location));
            if (box != null && Picked != null)
                Picked(box.Entry);
        }
    }

    internal class SpacePage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            root.Text = files[0];
        }

        readonly TextBox root;
        readonly Button up,
            errors;
        readonly ComboBox mode;
        readonly Label path;
        readonly DiskMap map;
        readonly ListView grid;
        SpaceReport report;
        SpaceNode current;

        public SpacePage()
            : base(
                "磁盘空间图",
                "找出大目录、大文件和占用最多的文件类型。图块面积按文件逻辑字节数绘制，点击目录可以逐层查看。"
            )
        {
            root = new TextBox { Width = 310 };
            Add(
                UI.Bar(
                    root,
                    UI.Button(
                        "选择目录",
                        () =>
                        {
                            var p = UI.PickFolder("选择要分析的目录");
                            if (p != null)
                                root.Text = p;
                        }
                    ),
                    UI.Button("分析占用", async () => await Scan(), true)
                )
            );
            mode = UI.Combo("按子目录", "最大的 200 个文件", "按文件类型");
            up = UI.Button(
                "上一级",
                () =>
                {
                    if (current != null && current.Parent != null)
                    {
                        current = current.Parent;
                        Populate();
                    }
                }
            );
            errors = UI.Button(
                "读取异常",
                () =>
                {
                    if (report != null)
                        ReportView.Show(this, "读取异常", report.Errors);
                }
            );
            Add(UI.Bar(mode, up, errors));
            path = UI.Label("", 9);
            path.Dock = DockStyle.Fill;
            Add(path);
            map = new DiskMap();
            map.Picked += Navigate;
            Add(map, 48);
            grid = UI.Grid("项目", 280, "大小", 95, "占比", 85, "文件数", 100);
            Add(grid, 52);
            grid.DoubleClick += (s, e) =>
            {
                if (grid.SelectedItems.Count > 0)
                    Navigate((SizeEntry)grid.SelectedItems[0].Tag);
            };
            mode.SelectedIndexChanged += (s, e) => Populate();
            up.Enabled = errors.Enabled = false;
        }

        async Task Scan()
        {
            string folder = root.Text.Trim().Trim('"');
            if (!Directory.Exists(folder))
            {
                State.Text = "请选择可访问的目录";
                return;
            }
            await Run(
                async (t, p) =>
                {
                    var result = await Task.Run(() => SpaceScan.Run(folder, t, p), t);
                    report = result;
                    current = result.Root;
                    mode.SelectedIndex = 0;
                    errors.Enabled = report.Errors.Count > 0;
                    Populate();
                    return "共 "
                        + report.Root.Count
                        + " 个文件   ·   "
                        + Files.Size(report.Root.Bytes)
                        + "   ·   略过链接 "
                        + report.Links
                        + " 个   ·   异常 "
                        + report.Errors.Count
                        + " 项";
                }
            );
        }

        void Populate()
        {
            if (report == null)
                return;
            up.Enabled = mode.SelectedIndex == 0 && current.Parent != null;
            path.Text = mode.SelectedIndex == 0 ? current.Path : report.Root.Path;
            var list =
                mode.SelectedIndex == 0 ? SpaceScan.Children(current)
                : mode.SelectedIndex == 1 ? report.Biggest
                : report.Types.Values.OrderByDescending(x => x.Bytes).ToList();
            long all = mode.SelectedIndex == 0 ? current.Bytes : report.Root.Bytes;
            map.Items = list;
            map.Invalidate();
            grid.BeginUpdate();
            try
            {
                grid.Items.Clear();
                foreach (var item in list.Take(5000))
                    UI.AddRow(
                        grid,
                        item,
                        item.Name,
                        Files.Size(item.Bytes),
                        all > 0 ? (100.0 * item.Bytes / all).ToString("0.0") + "%" : "0%",
                        item.Count.ToString()
                    );
            }
            finally
            {
                grid.EndUpdate();
            }
        }

        void Navigate(SizeEntry item)
        {
            if (item.Node != null)
            {
                current = item.Node;
                Populate();
            }
            else if (item.Path != null)
                UI.OpenFolder(File.Exists(item.Path) ? Path.GetDirectoryName(item.Path) : item.Path);
            else
                State.Text = item.Name + "   ·   " + Files.Size(item.Bytes);
        }
    }
}
