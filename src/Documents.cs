using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Shijian
{
    internal static class NativeDocs
    {
        internal static async Task<T> ResultAsync<T>(this IAsyncOperation<T> op, CancellationToken t)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (t.Register(() => op.Cancel()))
            {
                op.Completed = (operation, status) =>
                {
                    try
                    {
                        if (status == AsyncStatus.Canceled)
                            done.TrySetCanceled();
                        else
                            done.TrySetResult(operation.GetResults());
                    }
                    catch (Exception ex)
                    {
                        done.TrySetException(ex);
                    }
                };
                try
                {
                    return await done.Task;
                }
                finally
                {
                    op.Close();
                }
            }
        }

        internal static async Task ResultAsync(this IAsyncAction op, CancellationToken t)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (t.Register(() => op.Cancel()))
            {
                op.Completed = (operation, status) =>
                {
                    try
                    {
                        if (status == AsyncStatus.Canceled)
                            done.TrySetCanceled();
                        else
                        {
                            operation.GetResults();
                            done.TrySetResult(true);
                        }
                    }
                    catch (Exception ex)
                    {
                        done.TrySetException(ex);
                    }
                };
                try
                {
                    await done.Task;
                }
                finally
                {
                    op.Close();
                }
            }
        }

        public static async Task<string> ReadImage(string path, string lang, CancellationToken t)
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).ResultAsync(t);
            using (var input = await file.OpenReadAsync().ResultAsync(t))
                return (await OcrLayout.FromStream(input, lang, t)).Original;
        }

        public static List<int> PageRange(string expr, int count)
        {
            if (String.IsNullOrWhiteSpace(expr))
                return Enumerable.Range(1, count).ToList();
            var list = new List<int>();
            var seen = new HashSet<int>();
            foreach (var raw in expr.Replace('，', ',').Split(','))
            {
                string[] parts = raw.Trim().Split('-');
                int a,
                    b;
                if (
                    parts.Length > 2
                    || !Int32.TryParse(parts[0], out a)
                    || !Int32.TryParse(parts.Last(), out b)
                    || a < 1
                    || b < a
                    || b > count
                )
                    throw new ArgumentException("页码范围无效。此文件共 " + count + " 页，可填写 1,3-5。");
                for (int i = a; i <= b; i++)
                    if (seen.Add(i))
                        list.Add(i);
            }
            return list;
        }

        public static async Task<PdfDocument> OpenPdf(string path, CancellationToken t)
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).ResultAsync(t);
            return await PdfDocument.LoadFromFileAsync(file).ResultAsync(t);
        }

        public static async Task Render(PdfDocument doc, int n, int width, string output, CancellationToken t)
        {
            using (var page = doc.GetPage((uint)(n - 1)))
            using (var ram = new InMemoryRandomAccessStream())
            {
                long height = (long)Math.Ceiling(width * page.Size.Height / page.Size.Width);
                if (height > 60000 || height < 1)
                    throw new ArgumentException("此页过长，请降低导出宽度。");
                Pictures.CheckSize(width, (int)height);
                var options = new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)width,
                    BitmapEncoderId = BitmapEncoder.PngEncoderId,
                };
                await page.RenderToStreamAsync(ram, options).ResultAsync(t);
                ram.Seek(0);
                using (var reader = new DataReader(ram.GetInputStreamAt(0)))
                {
                    uint length = checked((uint)ram.Size);
                    uint read = await reader.LoadAsync(length).ResultAsync(t);
                    if (read != length)
                        throw new IOException("PDF 页面图像读取不完整。");
                    using (var png = new MemoryStream((int)read))
                    {
                        while (reader.UnconsumedBufferLength > 0)
                        {
                            t.ThrowIfCancellationRequested();
                            var block = new byte[Math.Min(131072u, reader.UnconsumedBufferLength)];
                            reader.ReadBytes(block);
                            png.Write(block, 0, block.Length);
                        }
                        png.Position = 0;
                        await Task.Run(
                            () =>
                            {
                                using (var source = Image.FromStream(png))
                                {
                                    t.ThrowIfCancellationRequested();
                                    if (source.Width == width)
                                    {
                                        png.Position = 0;
                                        Files.Atomic(output, dest => png.CopyTo(dest), false);
                                    }
                                    else
                                        using (
                                            var resized = new Bitmap(
                                                width,
                                                Math.Max(
                                                    1,
                                                    (int)Math.Round(width * page.Size.Height / page.Size.Width)
                                                )
                                            )
                                        )
                                        {
                                            using (var g = Graphics.FromImage(resized))
                                            {
                                                g.InterpolationMode = System
                                                    .Drawing
                                                    .Drawing2D
                                                    .InterpolationMode
                                                    .HighQualityBicubic;
                                                g.DrawImage(
                                                    source,
                                                    new Rectangle(0, 0, resized.Width, resized.Height)
                                                );
                                            }
                                            t.ThrowIfCancellationRequested();
                                            Files.Atomic(
                                                output,
                                                dest => resized.Save(dest, ImageFormat.Png),
                                                false
                                            );
                                        }
                                }
                            },
                            t
                        );
                    }
                }
            }
        }
    }

    internal class OcrPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            Pick(files[0]);
        }

        readonly ComboBox langs;
        readonly TextBox result;
        readonly PictureBox preview;
        readonly List<string> tags = new List<string>();
        string path;
        Bitmap pasted;

        public OcrPage()
            : base("截图提字", "从图片或剪贴板截图中提取可编辑文字。识别使用 Windows 已安装的 OCR 语言。")
        {
            langs = UI.Combo("系统默认");
            tags.Add("");
            try
            {
                foreach (var l in OcrEngine.AvailableRecognizerLanguages)
                {
                    langs.Items.Add(l.NativeName);
                    tags.Add(l.LanguageTag);
                }
            }
            catch (Exception ex)
            {
                State.Text = ex.Message;
            }
            Add(
                UI.Bar(
                    UI.Button(
                        "打开图片",
                        () =>
                        {
                            var files = UI.PickFiles(Pictures.Filter, false);
                            if (files.Length > 0)
                                Pick(files[0]);
                        }
                    ),
                    UI.Button("粘贴截图", Paste),
                    UI.Button(
                        "框选屏幕",
                        async () =>
                        {
                            using (var im = await RegionPicker.Pick(FindForm()))
                                if (im != null)
                                    SetImage(im, null);
                        }
                    ),
                    langs,
                    UI.Button("识别文字", async () => await Recognize(), true)
                )
            );
            preview = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(228, 235, 230),
                AllowDrop = true,
            };
            preview.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = DragDropEffects.Copy;
            };
            preview.DragDrop += (s, e) =>
            {
                var first = ((string[])e.Data.GetData(DataFormats.FileDrop)).FirstOrDefault();
                if (first != null)
                    Pick(first);
            };
            Add(preview, 45);
            result = UI.Editor();
            Add(result, 55);
            Add(
                UI.Bar(
                    UI.Button("复制文字", () => Copy(result.Text)),
                    UI.Button("保存 TXT", () => TextFiles.Save(result.Text, "识别文字.txt", path))
                )
            );
            Disposed += (s, e) =>
            {
                if (pasted != null)
                    pasted.Dispose();
                if (preview.Image != null)
                    preview.Image.Dispose();
            };
        }

        void Pick(string file)
        {
            using (var im = Pictures.Load(file))
                SetImage(im, file);
        }

        void SetImage(Image im, string file)
        {
            Pictures.CheckSize(im.Width, im.Height);
            double scale = Math.Min(1, 1024d / Math.Max(im.Height, im.Width));
            var thumb = new Bitmap(
                im,
                Math.Max(1, (int)(im.Width * scale)),
                Math.Max(1, (int)(im.Height * scale))
            );
            var full = file == null ? new Bitmap(im) : null;
            var old = preview.Image;
            preview.Image = thumb;
            if (old != null)
                old.Dispose();
            if (pasted != null)
                pasted.Dispose();
            pasted = full;
            path = file;
            result.Clear();
            State.Text = file ?? "已载入截图";
        }

        void Paste()
        {
            if (!Clipboard.ContainsImage())
            {
                State.Text = "剪贴板里没有图片";
                return;
            }
            using (var im = Clipboard.GetImage())
                SetImage(im, null);
        }

        async Task Recognize()
        {
            if (path == null && pasted == null)
            {
                State.Text = "请先打开图片或截取屏幕区域";
                return;
            }
            string lang = tags[langs.SelectedIndex];
            await Run(
                async (t, p) =>
                {
                    result.Text =
                        pasted != null
                            ? (await OcrLayout.FromBitmap(pasted, lang, t)).Original
                            : await NativeDocs.ReadImage(path, lang, t);
                    return result.Text.Length == 0
                        ? "未识别出文字，可尝试其他语言或更清晰的原图"
                        : "识别完成，可编辑结果   ·   " + result.Text.Length + " 个字符";
                }
            );
        }
    }

    internal class PdfPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            path = files[0];
            source.Text = Path.GetFileName(path);
            log.Clear();
            State.Text = path;
        }

        readonly TextBox ranges,
            log;
        readonly Label source;
        readonly NumericUpDown width;
        readonly Button open;
        string path,
            folder;

        public PdfPage()
            : base("PDF 转图片", "按页导出清晰的 PNG 图片。可以只取需要的页码，便于发给没有 PDF 阅读器的人。")
        {
            source = UI.Label("尚未选择 PDF");
            Add(
                UI.Bar(
                    UI.Button(
                        "选择 PDF",
                        () =>
                        {
                            var f = UI.PickFiles("PDF 文档|*.pdf", false);
                            if (f.Length > 0)
                            {
                                path = f[0];
                                source.Text = Path.GetFileName(path);
                                log.Clear();
                                State.Text = path;
                            }
                        }
                    ),
                    source
                )
            );
            ranges = new TextBox { Width = 160 };
            width = UI.Number(128, 4800, 1600);
            Add(UI.Bar(UI.Label("页码"), ranges, UI.Label("留空选全部，如 1,3-5", 9)));
            Add(UI.Bar(UI.Label("导出宽度 px"), width));
            open = UI.Button("打开输出目录", () => UI.OpenFolder(folder));
            open.Enabled = false;
            Add(UI.Bar(UI.Button("选择目录并导出", async () => await Export(), true), open));
            log = UI.Editor(true);
            Add(log, 100);
        }

        async Task Export()
        {
            if (path == null)
            {
                State.Text = "请先选择 PDF";
                return;
            }
            var parent = UI.PickFolder("选择输出位置");
            if (parent == null)
                return;
            var expr = ranges.Text;
            int w = (int)width.Value;
            log.Clear();
            await Run(
                async (t, p) =>
                {
                    var doc = await NativeDocs.OpenPdf(path, t);
                    var pages = NativeDocs.PageRange(expr, checked((int)doc.PageCount));
                    folder = Files.BatchFolder(parent, "PDF图片");
                    open.Enabled = true;
                    int done = 0;
                    foreach (int n in pages)
                    {
                        t.ThrowIfCancellationRequested();
                        p.Report("正在导出第 " + n + " 页");
                        var name = "第" + n.ToString("D4") + "页.png";
                        await NativeDocs.Render(doc, n, w, Path.Combine(folder, name), t);
                        done++;
                        log.AppendText(name + Environment.NewLine);
                    }
                    return "已导出 " + done + " 页   ·   " + folder;
                }
            );
        }
    }

    internal static class TextFiles
    {
        public static void Save(string text, string name, params string[] sources)
        {
            if (text.Length == 0)
                return;
            var p = UI.SaveAs(name, "文本文件|*.txt");
            if (p == null)
                return;
            Files.RequireSeparate(p, sources.Where(s => !String.IsNullOrEmpty(s)));
            Files.Atomic(
                p,
                s =>
                {
                    using (var w = new StreamWriter(s, new System.Text.UTF8Encoding(true), 4096, true))
                        w.Write(text);
                },
                true
            );
        }
    }
}
