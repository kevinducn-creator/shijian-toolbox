using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal static class Files
    {
        public static string Size(long n)
        {
            if (n < 1024)
                return n + " B";
            if (n < 1048576)
                return (n / 1024d).ToString("0.#") + " KB";
            if (n < 1073741824)
                return (n / 1048576d).ToString("0.##") + " MB";
            return (n / 1073741824d).ToString("0.##") + " GB";
        }

        public static string BatchFolder(string parent, string name)
        {
            string path = Path.Combine(
                parent,
                name
                    + "_"
                    + DateTime.Now.ToString("yyyyMMdd_HHmmss")
                    + "_"
                    + Guid.NewGuid().ToString("N").Substring(0, 6)
            );
            Directory.CreateDirectory(path);
            return path;
        }

        public static void Atomic(string path, Action<Stream> write, bool replace)
        {
            string tmp = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(path)),
                ".sj-" + Guid.NewGuid().ToString("N") + ".tmp"
            );
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(fs);
                    fs.Flush();
                }
                if (replace && File.Exists(path))
                    File.Replace(tmp, path, null);
                else
                    File.Move(tmp, path);
            }
            finally
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
        }

        public static async Task AtomicAsync(string path, Func<Stream, Task> write, bool replace)
        {
            string temp = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(path)),
                ".sj-" + Guid.NewGuid().ToString("N") + ".tmp"
            );
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await write(file);
                    file.Flush();
                }
                if (replace && File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }

        public static void RequireSeparate(string output, IEnumerable<string> inputs)
        {
            if (
                inputs.Any(p =>
                    String.Equals(
                        Path.GetFullPath(p),
                        Path.GetFullPath(output),
                        StringComparison.OrdinalIgnoreCase
                    )
                )
            )
                throw new IOException("请给导出文件另取一个名称，以保留原件。");
        }
    }

    internal static class Pictures
    {
        public const string Filter =
            "图片 (*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic;*.heif;*.avif)|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic;*.heif;*.avif";
        static readonly string[] formats =
        {
            ".jpg",
            ".jpeg",
            ".png",
            ".bmp",
            ".gif",
            ".tif",
            ".tiff",
            ".webp",
            ".heic",
            ".heif",
            ".avif",
        };

        public static bool Accepts(string p)
        {
            return formats.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase);
        }

        static readonly ImageCodecInfo Jpeg = ImageCodecInfo
            .GetImageEncoders()
            .First(c => c.MimeType == "image/jpeg");

        public static Image Load(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".webp" || ext == ".heic" || ext == ".heif" || ext == ".avif")
            {
                try
                {
                    return Task.Run(() => ModernImages.Load(path)).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    throw new IOException("此图片需要 Windows 能够解码 " + ext + " 格式。" + ex.Message, ex);
                }
            }
            var img = Image.FromFile(path);
            try
            {
                CheckSize(img.Width, img.Height);
                if (img.PropertyIdList.Contains(0x112))
                {
                    var b = img.GetPropertyItem(0x112).Value;
                    if (b.Length >= 2)
                    {
                        int orientation = b[0] == 0 ? b[1] : b[0];
                        var modes = new[]
                        {
                            RotateFlipType.RotateNoneFlipNone,
                            RotateFlipType.RotateNoneFlipX,
                            RotateFlipType.Rotate180FlipNone,
                            RotateFlipType.Rotate180FlipX,
                            RotateFlipType.Rotate90FlipX,
                            RotateFlipType.Rotate90FlipNone,
                            RotateFlipType.Rotate270FlipX,
                            RotateFlipType.Rotate270FlipNone,
                        };
                        if (orientation >= 2 && orientation <= 8)
                            img.RotateFlip(modes[orientation - 1]);
                    }
                }
                return img;
            }
            catch
            {
                img.Dispose();
                throw;
            }
        }

        public static void CheckSize(int width, int height)
        {
            if (width < 1 || height < 1 || width > 60000 || height > 60000 || (long)width * height > 50000000)
                throw new ArgumentException(
                    "图像尺寸超出处理范围（单边 6 万像素，总计 5000 万像素）。请减小尺寸或分批拼接。"
                );
        }

        static void Draw(Graphics g, Image src, Rectangle rect)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var a = new ImageAttributes())
            {
                a.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, rect, 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, a);
            }
        }

        static byte[] Encode(Image image, int q)
        {
            using (var ms = new MemoryStream())
            using (var param = new EncoderParameters(1))
            {
                param.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)q);
                image.Save(ms, Jpeg, param);
                return ms.ToArray();
            }
        }

        public static byte[] FitJpeg(
            Image image,
            int longest,
            int limitKB,
            CancellationToken token,
            out Size dimensions
        )
        {
            double scale = Math.Min(1.0, (double)longest / Math.Max(image.Width, image.Height));
            long limit = limitKB * 1024L;
            for (; ; )
            {
                token.ThrowIfCancellationRequested();
                int w = Math.Max(1, (int)Math.Round(image.Width * scale)),
                    h = Math.Max(1, (int)Math.Round(image.Height * scale));
                dimensions = new Size(w, h);
                using (var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.White);
                        Draw(g, image, new Rectangle(0, 0, w, h));
                    }
                    var high = Encode(bmp, 92);
                    if (high.Length <= limit)
                        return high;
                    var floor = Encode(bmp, 45);
                    if (floor.Length <= limit)
                    {
                        byte[] best = floor;
                        int low = 46,
                            upper = 91;
                        while (low <= upper)
                        {
                            token.ThrowIfCancellationRequested();
                            int mid = (low + upper) / 2;
                            var data = Encode(bmp, mid);
                            if (data.Length <= limit)
                            {
                                best = data;
                                low = mid + 1;
                            }
                            else
                                upper = mid - 1;
                        }
                        return best;
                    }
                    if (w == 1 && h == 1)
                        throw new IOException("目标大小过小。");
                    scale *= Math.Min(0.85, Math.Max(0.25, Math.Sqrt((double)limit / floor.Length) * 0.9));
                }
            }
        }

        public static Bitmap Join(
            string[] paths,
            int width,
            int columns,
            int gap,
            bool tiles,
            CancellationToken token,
            IProgress<string> progress
        )
        {
            if (paths.Length == 0)
                throw new ArgumentException("请先添加图片。");
            var sizes = new List<Size>();
            foreach (var p in paths)
            {
                token.ThrowIfCancellationRequested();
                using (var im = Load(p))
                    sizes.Add(im.Size);
            }
            int cellHeight = Math.Max(1, width * 3 / 4);
            int[] heights = sizes
                .Select(z => Math.Max(1, (int)Math.Round((double)width * z.Height / z.Width)))
                .ToArray();
            columns = tiles ? Math.Min(columns, paths.Length) : 1;
            int rows = (paths.Length + columns - 1) / columns;
            long canvasW = tiles ? (long)columns * width + (columns - 1L) * gap : width;
            long canvasH = tiles
                ? (long)rows * cellHeight + (rows - 1L) * gap
                : heights.Sum(n => (long)n) + (paths.Length - 1L) * gap;
            if (canvasW > 60000 || canvasH > 60000)
                throw new ArgumentException("拼接结果太长，请降低宽度或分批拼接。");
            CheckSize((int)canvasW, (int)canvasH);
            var canvas = new Bitmap((int)canvasW, (int)canvasH, PixelFormat.Format24bppRgb);
            try
            {
                using (var g = Graphics.FromImage(canvas))
                {
                    g.Clear(Color.White);
                    int y = 0;
                    for (int i = 0; i < paths.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        progress.Report("正在合成 " + (i + 1) + " / " + paths.Length);
                        using (var im = Load(paths[i]))
                        {
                            Rectangle rect;
                            if (tiles)
                            {
                                double r = Math.Min((double)width / im.Width, (double)cellHeight / im.Height);
                                int w = Math.Max(1, (int)Math.Round(im.Width * r)),
                                    h = Math.Max(1, (int)Math.Round(im.Height * r));
                                rect = new Rectangle(
                                    i % columns * (width + gap) + (width - w) / 2,
                                    i / columns * (cellHeight + gap) + (cellHeight - h) / 2,
                                    w,
                                    h
                                );
                            }
                            else
                            {
                                rect = new Rectangle(0, y, width, heights[i]);
                                y += heights[i] + gap;
                            }
                            Draw(g, im, rect);
                        }
                    }
                }
                return canvas;
            }
            catch
            {
                canvas.Dispose();
                throw;
            }
        }
    }

    internal class ShrinkPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            queue.Append(files);
        }

        readonly FileQueue queue;
        readonly NumericUpDown limit,
            edge;
        readonly ListView results;
        readonly Button open;
        string lastFolder;

        public ShrinkPage()
            : base(
                "图片瘦身",
                "把照片压到指定大小，适合报名表、邮件和聊天附件。每张导出为白底 JPG，动图取第一帧。"
            )
        {
            queue = new FileQueue(Pictures.Filter, Pictures.Accepts);
            Add(queue, 43);
            limit = UI.Number(5, 50000, 500);
            edge = UI.Number(64, 12000, 2400);
            open = UI.Button("打开输出目录", () => UI.OpenFolder(lastFolder));
            open.Enabled = false;
            Add(
                UI.Bar(
                    UI.Label("每张上限 KB"),
                    limit,
                    UI.Label("最长边 px"),
                    edge,
                    UI.Button("压缩并导出", async () => await Export(), true),
                    open
                )
            );
            results = UI.Grid("原文件", 230, "原大小", 90, "导出大小", 90, "结果", 280);
            Add(results, 57);
        }

        async Task Export()
        {
            var paths = queue.Paths;
            if (paths.Length == 0)
            {
                State.Text = "请先添加或拖入图片";
                return;
            }
            var parent = UI.PickFolder("选择保存位置，将自动建立本次输出目录");
            if (parent == null)
                return;
            var folder = Files.BatchFolder(parent, "压缩图片");
            lastFolder = folder;
            open.Enabled = true;
            int kb = (int)limit.Value,
                max = (int)edge.Value;
            results.Items.Clear();
            await Run(
                async (token, progress) =>
                {
                    int ok = 0,
                        bad = 0;
                    for (int i = 0; i < paths.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var p = paths[i];
                        progress.Report("正在压缩 " + (i + 1) + " / " + paths.Length);
                        var output = Path.Combine(
                            folder,
                            (i + 1).ToString("D3") + "_" + Path.GetFileNameWithoutExtension(p) + ".jpg"
                        );
                        try
                        {
                            var cells = await Task.Run(
                                () =>
                                {
                                    using (var im = Pictures.Load(p))
                                    {
                                        Size dims;
                                        byte[] bytes = Pictures.FitJpeg(im, max, kb, token, out dims);
                                        token.ThrowIfCancellationRequested();
                                        Files.Atomic(output, s => s.Write(bytes, 0, bytes.Length), false);
                                        return new[]
                                        {
                                            Path.GetFileName(p),
                                            Files.Size(new FileInfo(p).Length),
                                            Files.Size(bytes.Length),
                                            dims.Width + " × " + dims.Height,
                                        };
                                    }
                                },
                                token
                            );
                            UI.AddRow(results, output, cells);
                            ok++;
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            UI.AddRow(results, null, Path.GetFileName(p), "", "", "失败 · " + ex.Message);
                            bad++;
                        }
                    }
                    return "已导出 " + ok + " 张，失败 " + bad + " 张   ·   " + folder;
                }
            );
        }
    }

    internal class JoinPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            queue.Append(files);
        }

        readonly FileQueue queue;
        readonly ComboBox mode;
        readonly NumericUpDown width,
            cols,
            gap;
        readonly PictureBox preview;
        Button open;
        string output;

        public JoinPage()
            : base("长图与拼版", "按列表顺序拼聊天截图，或把多张照片排成一张联系表。宽度按每张图计算。")
        {
            queue = new FileQueue(Pictures.Filter, Pictures.Accepts);
            Add(queue, 48);
            mode = UI.Combo("纵向长图", "网格拼版");
            mode.Width = 110;
            width = UI.Number(64, 4096, 900);
            cols = UI.Number(1, 10, 3, 48);
            gap = UI.Number(0, 100, 8, 50);
            cols.Enabled = false;
            mode.SelectedIndexChanged += (s, e) => cols.Enabled = mode.SelectedIndex == 1;
            Add(UI.Bar(mode, UI.Label("宽 px"), width, UI.Label("间距 px"), gap, UI.Label("列数"), cols));
            open = UI.Button("打开输出目录", () => UI.OpenFolder(Path.GetDirectoryName(output)));
            open.Enabled = false;
            Add(UI.Bar(UI.Button("合成并保存 PNG", async () => await Export(), true), open));
            preview = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(228, 235, 230),
            };
            Add(preview, 52);
        }

        async Task Export()
        {
            var paths = queue.Paths;
            if (paths.Length == 0)
            {
                State.Text = "请先添加或拖入图片";
                return;
            }
            var file = UI.SaveAs("拼图.png", "PNG 图片|*.png");
            if (file == null)
                return;
            Files.RequireSeparate(file, paths);
            int w = (int)width.Value,
                c = (int)cols.Value,
                g = (int)gap.Value;
            bool grid = mode.SelectedIndex == 1;
            await Run(
                async (t, p) =>
                {
                    Size size = Size.Empty;
                    var thumb = await Task.Run(
                        () =>
                        {
                            using (var bmp = Pictures.Join(paths, w, c, g, grid, t, p))
                            {
                                size = bmp.Size;
                                t.ThrowIfCancellationRequested();
                                Files.Atomic(file, s => bmp.Save(s, ImageFormat.Png), true);
                                double r = Math.Min(1, 900d / Math.Max(bmp.Width, bmp.Height));
                                return new Bitmap(
                                    bmp,
                                    Math.Max(1, (int)(r * bmp.Width)),
                                    Math.Max(1, (int)(r * bmp.Height))
                                );
                            }
                        },
                        t
                    );
                    var prev = preview.Image;
                    preview.Image = thumb;
                    if (prev != null)
                        prev.Dispose();
                    output = file;
                    open.Enabled = true;
                    return "已保存 " + size.Width + " × " + size.Height + " 像素   ·   " + file;
                }
            );
        }
    }
}
