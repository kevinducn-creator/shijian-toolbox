extern alias PdfLib;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PdfLib::PdfSharp.Drawing;
using PdfLib::PdfSharp.Pdf;
using PdfLib::PdfSharp.Pdf.IO;

namespace Shijian
{
    internal class PdfPart
    {
        public string Path,
            Pages;
        public int Rotation;
    }

    internal static class Binder
    {
        public static List<int> Range(string expression, int pages)
        {
            if (pages <= 0)
                throw new ArgumentException("PDF 没有可用页。");
            if (String.IsNullOrWhiteSpace(expression))
            {
                if (pages > 10000)
                    throw new ArgumentException("请将每次输出限制在一万页以内。");
                return Enumerable.Range(1, pages).ToList();
            }
            var result = new List<int>();
            foreach (string raw in expression.Replace('，', ',').Split(','))
            {
                int first,
                    last;
                var z = raw.Trim().Split('-');
                if (
                    z.Length > 2
                    || !Int32.TryParse(z[0], out first)
                    || !Int32.TryParse(z.Last(), out last)
                    || first < 1
                    || last < 1
                    || first > pages
                    || last > pages
                )
                    throw new ArgumentException("页序「" + raw + "」无效，原文件共 " + pages + " 页。");
                int step = first <= last ? 1 : -1;
                for (int n = first; ; n += step)
                {
                    if (result.Count == 10000)
                        throw new ArgumentException("每次最多输出一万页。");
                    result.Add(n);
                    if (n == last)
                        break;
                }
            }
            return result;
        }

        public static int Combine(PdfPart[] parts, string dest, CancellationToken t, IProgress<string> p)
        {
            if (parts.Length == 0)
                throw new ArgumentException("请先添加 PDF。");
            Files.RequireSeparate(dest, parts.Select(x => x.Path));
            using (var output = new PdfDocument())
            {
                foreach (var part in parts)
                {
                    t.ThrowIfCancellationRequested();
                    using (var src = PdfReader.Open(part.Path, PdfDocumentOpenMode.Import))
                    {
                        var pages = Range(part.Pages, src.PageCount);
                        if (output.PageCount + pages.Count > 10000)
                            throw new ArgumentException("每次最多输出一万页。");
                        for (int i = 0; i < pages.Count; i++)
                        {
                            t.ThrowIfCancellationRequested();
                            if (i % 20 == 0)
                                p.Report(
                                    "正在加入 " + Path.GetFileName(part.Path) + "   ·   第 " + pages[i] + " 页"
                                );
                            var imported = output.AddPage(src.Pages[pages[i] - 1]);
                            imported.Rotate = ((imported.Rotate + part.Rotation) % 360 + 360) % 360;
                        }
                    }
                }
                t.ThrowIfCancellationRequested();
                int n = output.PageCount;
                Files.Atomic(
                    dest,
                    s =>
                    {
                        output.Save(s, false);
                        t.ThrowIfCancellationRequested();
                    },
                    true
                );
                return n;
            }
        }

        public static void FromImages(
            string[] files,
            string dest,
            int mode,
            int maxEdge,
            int kb,
            CancellationToken t,
            IProgress<string> progress
        )
        {
            if (files.Length == 0)
                throw new ArgumentException("请先添加图片。");
            Files.RequireSeparate(dest, files);
            using (var doc = new PdfDocument())
            {
                foreach (var file in files)
                {
                    t.ThrowIfCancellationRequested();
                    progress.Report("正在排版 " + (doc.PageCount + 1) + " / " + files.Length);
                    using (var source = Pictures.Load(file))
                    {
                        Size dims;
                        var jpg = Pictures.FitJpeg(source, maxEdge, kb, t, out dims);
                        using (var ms = new MemoryStream(jpg, 0, jpg.Length, false, true))
                        using (var image = XImage.FromStream(ms))
                        {
                            var page = doc.AddPage();
                            double w = 595.2756,
                                h = 841.8898,
                                margin = 24;
                            if (mode == 0 && dims.Width > dims.Height)
                            {
                                double temp = w;
                                w = h;
                                h = temp;
                            }
                            if (mode == 2)
                            {
                                double r = 842.0 / Math.Max(dims.Width, dims.Height);
                                w = Math.Max(1, dims.Width * r);
                                h = Math.Max(1, dims.Height * r);
                                margin = 0;
                            }
                            page.Width = XUnit.FromPoint(w);
                            page.Height = XUnit.FromPoint(h);
                            double scale = Math.Min(
                                (w - 2 * margin) / dims.Width,
                                (h - 2 * margin) / dims.Height
                            );
                            double dw = dims.Width * scale,
                                dh = dims.Height * scale;
                            using (var g = XGraphics.FromPdfPage(page))
                                g.DrawImage(image, (w - dw) / 2, (h - dh) / 2, dw, dh);
                        }
                    }
                }
                t.ThrowIfCancellationRequested();
                Files.Atomic(
                    dest,
                    s =>
                    {
                        doc.Save(s, false);
                        t.ThrowIfCancellationRequested();
                    },
                    true
                );
            }
        }
    }

    internal class BindPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            Append(files);
        }

        readonly DataGridView grid;
        readonly Button open;
        string folder;

        public BindPage()
            : base(
                "PDF 排页与合并",
                "每行放一份 PDF，页序可写 3,1-2、5-3 或 1,1。导出页面保留原有文字和矢量图，书签与文档签名不随页合并。"
            )
        {
            Add(
                UI.Bar(
                    UI.Button("添加 PDF", () => Append(UI.PickFiles("PDF 文档|*.pdf"))),
                    UI.Button("上移", () => MoveEntry(-1)),
                    UI.Button("下移", () => MoveEntry(1)),
                    UI.Button(
                        "移出此行",
                        () =>
                        {
                            if (grid.CurrentRow != null)
                                grid.Rows.Remove(grid.CurrentRow);
                        }
                    )
                )
            );
            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowDrop = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = Color.White,
                RowHeadersWidth = 35,
                MultiSelect = false,
            };
            grid.Columns.Add("source", "文件名");
            grid.Columns[0].ReadOnly = true;
            grid.Columns[0].FillWeight = 160;
            grid.Columns.Add("pages", "页序（空为全部）");
            var rotate = new DataGridViewComboBoxColumn
            {
                Name = "rotate",
                HeaderText = "顺时针旋转",
                FillWeight = 80,
            };
            rotate.Items.AddRange("0", "90", "180", "270");
            grid.Columns.Add(rotate);
            foreach (DataGridViewColumn col in grid.Columns)
                col.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = DragDropEffects.Copy;
            };
            grid.DragDrop += (s, e) => Append((string[])e.Data.GetData(DataFormats.FileDrop));
            Add(grid, 100);
            open = UI.Button("打开输出目录", () => UI.OpenFolder(folder));
            open.Enabled = false;
            Add(UI.Bar(UI.Button("导出 PDF", async () => await Export(), true), open));
        }

        void Append(string[] paths)
        {
            foreach (
                var file in paths.Where(s =>
                    File.Exists(s)
                    && String.Equals(Path.GetExtension(s), ".pdf", StringComparison.OrdinalIgnoreCase)
                )
            )
            {
                int n = grid.Rows.Add(Path.GetFileName(file), "", "0");
                grid.Rows[n].Tag = file;
                grid.Rows[n].Cells[0].ToolTipText = file;
            }
            State.Text = grid.Rows.Count + " 份文档，可双击页序编辑";
        }

        void MoveEntry(int delta)
        {
            grid.EndEdit();
            var row = grid.CurrentRow;
            if (row == null || row.Index + delta < 0 || row.Index + delta >= grid.Rows.Count)
                return;
            int target = row.Index + delta;
            grid.Rows.Remove(row);
            grid.Rows.Insert(target, row);
            grid.CurrentCell = row.Cells[0];
        }

        async Task Export()
        {
            grid.EndEdit();
            var parts = grid
                .Rows.Cast<DataGridViewRow>()
                .Select(r => new PdfPart
                {
                    Path = (string)r.Tag,
                    Pages = Convert.ToString(r.Cells[1].Value),
                    Rotation = Int32.Parse((string)r.Cells[2].Value),
                })
                .ToArray();
            if (parts.Length == 0)
            {
                State.Text = "请先添加 PDF";
                return;
            }
            string file = UI.SaveAs("合并材料.pdf", "PDF 文档|*.pdf");
            if (file == null)
                return;
            await Run(
                async (t, p) =>
                {
                    int n = await Task.Run(() => Binder.Combine(parts, file, t, p), t);
                    folder = Path.GetDirectoryName(file);
                    open.Enabled = true;
                    return "已导出 " + n + " 页   ·   " + file;
                }
            );
        }
    }

    internal class ScanBookPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            queue.Append(files);
        }

        readonly FileQueue queue;
        readonly ComboBox mode;
        readonly NumericUpDown edge,
            kb;
        readonly Button open;
        string folder;

        public ScanBookPage()
            : base(
                "照片成册 PDF",
                "把发票、手写笔记或证件照片按顺序放进一个 PDF，每张一页。可控制每页图片的体积。"
            )
        {
            queue = new FileQueue(Pictures.Filter, Pictures.Accepts);
            Add(queue, 100);
            mode = UI.Combo("A4 自动横竖", "A4 固定纵向", "按图比例满页");
            edge = UI.Number(300, 8000, 2400);
            kb = UI.Number(10, 20000, 600);
            Add(UI.Bar(mode, UI.Label("最长边 px"), edge, UI.Label("每页图上限 KB"), kb));
            open = UI.Button("打开输出目录", () => UI.OpenFolder(folder));
            open.Enabled = false;
            Add(UI.Bar(UI.Button("导出 PDF", async () => await Export(), true), open));
        }

        async Task Export()
        {
            var paths = queue.Paths;
            if (paths.Length == 0)
            {
                State.Text = "请先添加图片";
                return;
            }
            var file = UI.SaveAs("照片材料.pdf", "PDF 文档|*.pdf");
            if (file == null)
                return;
            int format = mode.SelectedIndex,
                w = (int)edge.Value,
                size = (int)kb.Value;
            await Run(
                async (t, p) =>
                {
                    await Task.Run(() => Binder.FromImages(paths, file, format, w, size, t, p), t);
                    folder = Path.GetDirectoryName(file);
                    open.Enabled = true;
                    return "已导出 "
                        + paths.Length
                        + " 页   ·   "
                        + Files.Size(new FileInfo(file).Length)
                        + "   ·   "
                        + file;
                }
            );
        }
    }
}
