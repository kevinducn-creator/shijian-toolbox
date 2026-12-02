using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Shijian
{
    internal class ClipFrames
    {
        readonly MediaComposition movie;
        readonly Size source;
        public TimeSpan Duration
        {
            get { return movie.Duration; }
        }

        ClipFrames(MediaComposition m, Size size)
        {
            movie = m;
            source = size;
        }

        public static async Task<ClipFrames> Open(string path, CancellationToken t)
        {
            var info = await MediaWork.Inspect(path, t);
            if (info.Width == 0)
                throw new ArgumentException("素材中没有视频画面。");
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).ResultAsync(t);
            var clip = await MediaClip.CreateFromFileAsync(file).ResultAsync(t);
            var movie = new MediaComposition();
            movie.Clips.Add(clip);
            return new ClipFrames(movie, new Size((int)info.Width, (int)info.Height));
        }

        public async Task<Bitmap> At(TimeSpan time, int longest, CancellationToken t)
        {
            var at = TimeSpan.FromTicks(Math.Min(Math.Max(0, time.Ticks), Math.Max(0, Duration.Ticks - 1)));
            double ratio = Math.Min(1d, (double)longest / Math.Max(source.Width, source.Height));
            int w = Math.Max(1, (int)Math.Round(source.Width * ratio)),
                h = Math.Max(1, (int)Math.Round(source.Height * ratio));
            Pictures.CheckSize(w, h);
            using (
                var frame = await movie
                    .GetThumbnailAsync(at, w, h, VideoFramePrecision.NearestFrame)
                    .ResultAsync(t)
            )
            using (var reader = new DataReader(frame.GetInputStreamAt(0)))
            {
                uint size = checked((uint)frame.Size),
                    loaded = await reader.LoadAsync(size).ResultAsync(t);
                if (loaded != size)
                    throw new IOException("未完整取得视频帧。");
                byte[] bytes = new byte[loaded];
                reader.ReadBytes(bytes);
                using (var ms = new MemoryStream(bytes))
                using (var image = Image.FromStream(ms))
                    return new Bitmap(image);
            }
        }

        public async Task Gif(
            string path,
            TimeSpan start,
            TimeSpan length,
            int fps,
            int edge,
            CancellationToken t,
            IProgress<string> progress
        )
        {
            TimeSpan span = Duration - start;
            if (span > length)
                span = length;
            if (start < TimeSpan.Zero || span <= TimeSpan.Zero || span.TotalSeconds > 15 || fps < 1 || fps > 15)
                throw new ArgumentException("请选择视频范围内最长 15 秒的片段。");
            int frames = Math.Max(1, (int)Math.Ceiling(span.TotalSeconds * fps));
            await Files.AtomicAsync(
                path,
                async output =>
                {
                    int used = 0;
                    for (int i = 0; i < frames; i++)
                    {
                        t.ThrowIfCancellationRequested();
                        progress.Report("正在生成动图 " + (i + 1) + " / " + frames);
                        using (var image = await At(start + TimeSpan.FromSeconds((double)i / fps), edge, t))
                        {
                            if (i == 0)
                                GifFrames.Begin(output, image.Size);
                            int until = (int)Math.Round(Math.Min(span.TotalSeconds, (i + 1d) / fps) * 100);
                            int delay = Math.Max(1, until - used);
                            used += delay;
                            await Task.Run(() => GifFrames.Append(output, image, delay), t);
                        }
                    }
                    t.ThrowIfCancellationRequested();
                    output.WriteByte(0x3B);
                },
                true
            );
        }
    }

    internal static class GifFrames
    {
        public static void Begin(Stream output, Size size)
        {
            using (var w = new BinaryWriter(output, Encoding.ASCII, true))
            {
                w.Write(Encoding.ASCII.GetBytes("GIF89a"));
                w.Write((ushort)size.Width);
                w.Write((ushort)size.Height);
                w.Write(new byte[] { 0x70, 0, 0, 0x21, 0xff, 11 });
                w.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
                w.Write(new byte[] { 3, 1, 0, 0, 0 });
            }
        }

        static int EndBlocks(byte[] data, int start)
        {
            int i = start;
            while (data[i] != 0)
                i += data[i] + 1;
            return i + 1;
        }

        public static void Append(Stream output, Bitmap frame, int delay)
        {
            byte[] data;
            using (var buffer = new MemoryStream())
            {
                frame.Save(buffer, ImageFormat.Gif);
                data = buffer.ToArray();
            }
            int p = 13,
                flags = data[10],
                colors = flags & 7,
                palette = p;
            if ((flags & 0x80) != 0)
                p += 3 * (2 << colors);
            while (data[p] == 0x21)
                p = EndBlocks(data, p + 2);
            if (data[p] != 0x2c)
                throw new InvalidDataException("系统 GIF 编码器输出无效。");
            int descriptor = p,
                local = data[p + 9];
            p += 10;
            if ((local & 0x80) != 0)
            {
                colors = local & 7;
                palette = p;
                p += 3 * (2 << colors);
            }
            else if ((flags & 0x80) == 0)
                throw new InvalidDataException("GIF 帧缺少色表。");
            output.Write(new byte[] { 0x21, 0xf9, 4, 4, (byte)delay, (byte)(delay >> 8), 0, 0 }, 0, 8);
            output.Write(data, descriptor, 9);
            output.WriteByte((byte)(0x80 | (local & 0x40) | colors));
            output.Write(data, palette, 3 * (2 << colors));
            int end = EndBlocks(data, p + 1);
            output.Write(data, p, end - p);
        }
    }

    internal class FramePage : Page
    {
        readonly TrackBar slider;
        readonly Label time;
        readonly NumericUpDown length,
            edge,
            fps;
        readonly PictureBox image;
        ClipFrames clip;
        string source;
        TimeSpan position;

        public FramePage()
            : base("录屏取帧与动图", "拖动进度条后预览画面，可保存高清单帧，或从当前位置截一段循环 GIF。")
        {
            Add(
                UI.Bar(
                    UI.Button("打开视频", async () => await Open()),
                    UI.Button("预览此刻", async () => await Preview()),
                    UI.Button("保存单帧 PNG", async () => await SaveFrame())
                )
            );
            slider = new TrackBar
            {
                Dock = DockStyle.Fill,
                Minimum = 0,
                Maximum = 2000,
                TickStyle = TickStyle.None,
                Height = 32,
                AutoSize = false,
            };
            Add(slider);
            time = UI.Label("尚未选择视频", 9);
            Add(time);
            image = new PictureBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(226, 233, 229),
                SizeMode = PictureBoxSizeMode.Zoom,
            };
            Add(image, 100);
            length = UI.Number(1, 15, 4, 50);
            fps = UI.Number(1, 15, 8, 50);
            edge = UI.Number(64, 800, 440);
            Add(
                UI.Bar(
                    UI.Label("动图时长 秒"),
                    length,
                    UI.Label("帧/秒"),
                    fps,
                    UI.Label("最长边 px"),
                    edge,
                    UI.Button("导出 GIF", async () => await SaveGif(), true)
                )
            );
            slider.ValueChanged += (s, e) =>
            {
                if (clip == null)
                    return;
                position = TimeSpan.FromTicks(
                    (long)(clip.Duration.Ticks * (double)slider.Value / (slider.Maximum + 1))
                );
                time.Text = MediaWork.TimeText(position) + " / " + MediaWork.TimeText(clip.Duration);
            };
            slider.MouseUp += async (s, e) =>
            {
                if (!Busy && clip != null)
                    await Preview();
            };
            Disposed += (s, e) =>
            {
                if (image.Image != null)
                    image.Image.Dispose();
            };
        }

        void ShowFrame(Bitmap b)
        {
            var old = image.Image;
            image.Image = b;
            if (old != null)
                old.Dispose();
        }

        public override async void ReceiveFiles(string[] files)
        {
            await OpenInput(files);
        }

        async Task Open()
        {
            var f = UI.PickFiles("视频文件|*.mp4;*.mov;*.m4v;*.avi;*.wmv;*.mkv|所有文件|*.*", false);
            await OpenInput(f);
        }

        async Task OpenInput(string[] f)
        {
            if (f.Length == 0)
                return;
            await Run(
                async (t, p) =>
                {
                    var next = await ClipFrames.Open(f[0], t);
                    var preview = await next.At(TimeSpan.Zero, 960, t);
                    clip = next;
                    source = f[0];
                    position = TimeSpan.Zero;
                    slider.Value = 0;
                    time.Text = MediaWork.TimeText(position) + " / " + MediaWork.TimeText(clip.Duration);
                    ShowFrame(preview);
                    return Path.GetFileName(source);
                }
            );
        }

        async Task Preview()
        {
            if (clip == null)
            {
                State.Text = "请先打开视频";
                return;
            }
            await Run(
                async (t, p) =>
                {
                    ShowFrame(await clip.At(position, 960, t));
                    return "当前帧   ·   " + MediaWork.TimeText(position);
                }
            );
        }

        async Task SaveFrame()
        {
            if (clip == null)
            {
                State.Text = "请先打开视频";
                return;
            }
            var path = UI.SaveAs("视频帧.png", "PNG 图片|*.png");
            if (path == null)
                return;
            Files.RequireSeparate(path, new[] { source });
            await Run(
                async (t, p) =>
                {
                    using (var b = await clip.At(position, 8000, t))
                        Files.Atomic(path, s => b.Save(s, ImageFormat.Png), true);
                    return "已保存   ·   " + path;
                }
            );
        }

        async Task SaveGif()
        {
            if (clip == null)
            {
                State.Text = "请先打开视频";
                return;
            }
            var path = UI.SaveAs("录屏片段.gif", "GIF 动图|*.gif");
            if (path == null)
                return;
            Files.RequireSeparate(path, new[] { source });
            int sec = (int)length.Value,
                rate = (int)fps.Value,
                w = (int)edge.Value;
            await Run(
                async (t, p) =>
                {
                    await clip.Gif(path, position, TimeSpan.FromSeconds(sec), rate, w, t, p);
                    return "已保存循环动图   ·   " + Files.Size(new FileInfo(path).Length) + "   ·   " + path;
                }
            );
        }
    }
}
