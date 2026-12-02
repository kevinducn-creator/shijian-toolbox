using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Foundation;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Shijian
{
    internal class MediaInfo
    {
        public TimeSpan Duration;
        public uint Width,
            Height;
        public bool Audio;
        public MediaEncodingProfile Profile;
    }

    internal static class MediaWork
    {
        public static TimeSpan ParseTime(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw))
                return TimeSpan.Zero;
            var bits = raw.Trim().Replace('：', ':').Split(':');
            if (bits.Length > 3)
                throw new ArgumentException("时间可写成 90、01:30 或 01:30.5。");
            decimal total = 0;
            for (int i = 0; i < bits.Length; i++)
            {
                decimal n;
                var style = i == bits.Length - 1 ? NumberStyles.AllowDecimalPoint : NumberStyles.None;
                if (
                    !Decimal.TryParse(bits[i], style, CultureInfo.InvariantCulture, out n)
                    || n < 0
                    || (i > 0 && n >= 60)
                )
                    throw new ArgumentException("时间格式无效，分秒字段应在 0 至 59 之间。");
                total = total * 60 + n;
            }
            if (total > 30m * 24 * 60 * 60)
                throw new ArgumentException("时间范围太大。");
            return TimeSpan.FromTicks((long)(total * TimeSpan.TicksPerSecond));
        }

        public static string TimeText(TimeSpan t)
        {
            return ((int)t.TotalHours).ToString("00")
                + ":"
                + t.Minutes.ToString("00")
                + ":"
                + t.Seconds.ToString("00")
                + "."
                + t.Milliseconds.ToString("000");
        }

        public static async Task<MediaInfo> Inspect(string path, CancellationToken t)
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).ResultAsync(t);
            var profile = await MediaEncodingProfile.CreateFromFileAsync(file).ResultAsync(t);
            bool video = profile.Video != null && profile.Video.Width > 0;
            TimeSpan length = video
                ? (await file.Properties.GetVideoPropertiesAsync().ResultAsync(t)).Duration
                : (await file.Properties.GetMusicPropertiesAsync().ResultAsync(t)).Duration;
            return new MediaInfo
            {
                Profile = profile,
                Duration = length,
                Width = video ? profile.Video.Width : 0,
                Height = video ? profile.Video.Height : 0,
                Audio = profile.Audio != null,
            };
        }

        static async Task Wait(
            IAsyncActionWithProgress<double> op,
            CancellationToken t,
            IProgress<string> progress
        )
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int last = -1;
            op.Progress = (a, value) =>
            {
                int pct = (int)Math.Min(100, Math.Max(0, value));
                if (Interlocked.Exchange(ref last, pct) != pct)
                    progress.Report("正在转换 " + pct + "%");
            };
            using (t.Register(() => op.Cancel()))
            {
                op.Completed = (a, status) =>
                {
                    try
                    {
                        if (status == AsyncStatus.Canceled)
                            done.TrySetCanceled();
                        else
                        {
                            a.GetResults();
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

        public static async Task ConvertFile(
            string source,
            string dest,
            int format,
            int longest,
            int kbps,
            bool mute,
            TimeSpan start,
            TimeSpan? stop,
            CancellationToken t,
            IProgress<string> progress
        )
        {
            Files.RequireSeparate(dest, new[] { source });
            var input = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(source)).ResultAsync(t);
            var info = await Inspect(source, t);
            if (stop.HasValue && stop.Value <= start)
                throw new ArgumentException("结束时间必须晚于开始时间。");
            if (
                info.Duration > TimeSpan.Zero
                && (
                    start >= info.Duration
                    || stop.GetValueOrDefault() > info.Duration + TimeSpan.FromMilliseconds(150)
                )
            )
                throw new ArgumentException("裁剪范围超过素材时长 " + TimeText(info.Duration) + "。");
            MediaEncodingProfile profile;
            if (format == 0)
            {
                if (info.Width == 0)
                    throw new ArgumentException("此文件没有可转换的视频轨。");
                profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
                double ratio = Math.Min(1d, (double)longest / Math.Max(info.Width, info.Height));
                profile.Video.Width = (uint)Math.Max(2, 2 * (int)Math.Round(info.Width * ratio / 2));
                profile.Video.Height = (uint)Math.Max(2, 2 * (int)Math.Round(info.Height * ratio / 2));
                profile.Video.Bitrate = (uint)(kbps * 1000);
                var rate = info.Profile.Video.FrameRate;
                if (
                    rate.Denominator > 0
                    && rate.Numerator > 0
                    && (double)rate.Numerator / rate.Denominator <= 30
                )
                {
                    profile.Video.FrameRate.Numerator = rate.Numerator;
                    profile.Video.FrameRate.Denominator = rate.Denominator;
                }
                if (mute || !info.Audio)
                    profile.Audio = null;
            }
            else
            {
                if (!info.Audio)
                    throw new ArgumentException("此文件没有音轨。");
                profile =
                    format == 1 ? MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High)
                    : format == 2 ? MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High)
                    : MediaEncodingProfile.CreateWav(AudioEncodingQuality.High);
                if (format != 3)
                    profile.Audio.Bitrate = 128000;
            }
            var transcoder = new MediaTranscoder { AlwaysReencode = true };
            if (start > TimeSpan.Zero)
                transcoder.TrimStartTime = start;
            if (stop.HasValue)
                transcoder.TrimStopTime = stop.Value;
            string temp = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(dest)),
                ".sj-" + Guid.NewGuid().ToString("N") + Path.GetExtension(dest)
            );
            try
            {
                using (var create = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { }
                var output = await StorageFile.GetFileFromPathAsync(temp).ResultAsync(t);
                var job = await transcoder.PrepareFileTranscodeAsync(input, output, profile).ResultAsync(t);
                if (!job.CanTranscode)
                    throw new IOException(
                        "Windows 无法转换此素材，原因 " + job.FailureReason + "。请尝试其他输出格式。"
                    );
                await Wait(job.TranscodeAsync(), t, progress);
                t.ThrowIfCancellationRequested();
                if (new FileInfo(temp).Length == 0)
                    throw new IOException("系统编码器生成了空文件。");
                if (File.Exists(dest))
                    File.Replace(temp, dest, null);
                else
                    File.Move(temp, dest);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }
    }

    internal class MediaPage : Page
    {
        readonly ComboBox format;
        readonly NumericUpDown edge,
            bitrate;
        readonly TextBox start,
            end;
        readonly Label inputInfo;
        readonly CheckBox mute;
        readonly Button export,
            open;
        string source,
            folder;

        public MediaPage()
            : base(
                "音视频剪转",
                "截取录屏中的一段、给视频静音，或把声音单独存为音频。使用 Windows 本机解码器。"
            )
        {
            inputInfo = UI.Label("尚未选择素材");
            inputInfo.Dock = DockStyle.Fill;
            Add(UI.Bar(UI.Button("选择音频或视频", async () => await Pick())));
            Add(inputInfo);
            format = UI.Combo("MP4 视频", "M4A 音频", "MP3 音频", "WAV 音频");
            edge = UI.Number(128, 3840, 1280);
            bitrate = UI.Number(128, 30000, 1800);
            mute = new CheckBox
            {
                Text = "移除音轨",
                AutoSize = true,
                Margin = new Padding(0, 9, 5, 0),
            };
            Add(UI.Bar(UI.Label("输出格式"), format));
            Add(UI.Bar(UI.Label("最长边 px"), edge, UI.Label("视频码率 kbps"), bitrate, mute));
            start = new TextBox { Text = "0", Width = 92 };
            end = new TextBox { Width = 92 };
            Add(
                UI.Bar(UI.Label("从"), start, UI.Label("到"), end, UI.Label("结束留空取到末尾，如 01:30.5", 9))
            );
            export = UI.Button("转换并保存", async () => await Export(), true);
            export.Enabled = false;
            open = UI.Button("打开输出目录", () => UI.OpenFolder(folder));
            open.Enabled = false;
            Add(UI.Bar(export, open));
            format.SelectedIndexChanged += (s, e) =>
                edge.Enabled = bitrate.Enabled = mute.Enabled = format.SelectedIndex == 0;
        }

        public override async void ReceiveFiles(string[] files)
        {
            await OpenInput(files);
        }

        async Task Pick()
        {
            var f = UI.PickFiles(
                "常见音视频|*.mp4;*.m4v;*.mov;*.mkv;*.avi;*.wmv;*.m4a;*.mp3;*.wav;*.wma;*.aac;*.flac|所有文件|*.*",
                false
            );
            await OpenInput(f);
        }

        async Task OpenInput(string[] f)
        {
            if (f.Length == 0)
                return;
            source = null;
            export.Enabled = false;
            inputInfo.Text = Path.GetFileName(f[0]);
            await Run(
                async (t, p) =>
                {
                    var m = await MediaWork.Inspect(f[0], t);
                    source = f[0];
                    export.Enabled = true;
                    start.Text = "0";
                    end.Text = "";
                    format.SelectedIndex = m.Width == 0 ? 1 : 0;
                    inputInfo.Text =
                        Path.GetFileName(source)
                        + "   ·   "
                        + MediaWork.TimeText(m.Duration)
                        + (m.Width > 0 ? "   ·   " + m.Width + " × " + m.Height : "")
                        + "   ·   "
                        + Files.Size(new FileInfo(source).Length);
                    return "素材已载入";
                }
            );
        }

        async Task Export()
        {
            if (source == null)
                return;
            int type = format.SelectedIndex;
            string ext = new[] { ".mp4", ".m4a", ".mp3", ".wav" }[type];
            var from = MediaWork.ParseTime(start.Text);
            TimeSpan? to = String.IsNullOrWhiteSpace(end.Text)
                ? (TimeSpan?)null
                : MediaWork.ParseTime(end.Text);
            var file = UI.SaveAs(
                Path.GetFileNameWithoutExtension(source) + "_剪转" + ext,
                ext.Substring(1).ToUpperInvariant() + " 文件|*" + ext
            );
            if (file == null)
                return;
            int max = (int)edge.Value,
                rate = (int)bitrate.Value;
            bool silent = mute.Checked;
            await Run(
                async (t, p) =>
                {
                    await MediaWork.ConvertFile(source, file, type, max, rate, silent, from, to, t, p);
                    folder = Path.GetDirectoryName(file);
                    open.Enabled = true;
                    return "已导出 " + Files.Size(new FileInfo(file).Length) + "   ·   " + file;
                }
            );
        }
    }
}
