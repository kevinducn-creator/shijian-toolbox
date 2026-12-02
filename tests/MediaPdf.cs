using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using Shijian;

internal static partial class Verify
{
    static partial void Extra()
    {
        MediaChecks();
        BookChecks();
        Later();
    }

    static partial void Later();

    static void MediaChecks()
    {
        var path = Path.Combine(root, "测试音.wav");
        int rate = 22050,
            seconds = 5,
            n = rate * seconds;
        using (var f = File.Create(path))
        using (var w = new BinaryWriter(f))
        {
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + n * 2);
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16);
            w.Write((short)1);
            w.Write((short)1);
            w.Write(rate);
            w.Write(rate * 2);
            w.Write((short)2);
            w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(n * 2);
            for (int i = 0; i < n; i++)
                w.Write((short)(2000 * Math.Sin(i * 2 * Math.PI * 440 / rate)));
        }
        var info = MediaWork.Inspect(path, T).GetAwaiter().GetResult();
        Is(info.Audio && info.Width == 0 && info.Duration.TotalSeconds == 5, "Windows native audio probe");
        var dest = Path.Combine(root, "节选.m4a");
        MediaWork
            .ConvertFile(
                path,
                dest,
                1,
                1280,
                1800,
                false,
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(3),
                T,
                Progress
            )
            .GetAwaiter()
            .GetResult();
        var result = MediaWork.Inspect(dest, T).GetAwaiter().GetResult();
        Console.WriteLine("AAC duration " + result.Duration);
        Is(result.Audio && Math.Abs(result.Duration.TotalSeconds - 2) < 0.25, "native AAC encode and trim");
        Is(MediaWork.ParseTime("1:03.25") == TimeSpan.FromSeconds(63.25), "fractional trim time");
        Reject(() => MediaWork.ParseTime("1:67"), "invalid minutes/seconds");
        VideoCheck(path);
    }

    static void VideoCheck(string audio)
    {
        string video = Path.Combine(root, "sample.mp4");
        File.WriteAllBytes(video, new byte[0]);
        var target = Windows
            .Storage.StorageFile.GetFileFromPathAsync(video)
            .ResultAsync(T)
            .GetAwaiter()
            .GetResult();
        var composition = new Windows.Media.Editing.MediaComposition();
        var clip = Windows.Media.Editing.MediaClip.CreateFromColor(
            Windows.UI.Color.FromArgb(255, 15, 95, 80),
            TimeSpan.FromSeconds(3)
        );
        composition.Clips.Add(clip);
        var audioFile = Windows
            .Storage.StorageFile.GetFileFromPathAsync(audio)
            .ResultAsync(T)
            .GetAwaiter()
            .GetResult();
        var track = Windows
            .Media.Editing.BackgroundAudioTrack.CreateFromFileAsync(audioFile)
            .ResultAsync(T)
            .GetAwaiter()
            .GetResult();
        composition.BackgroundAudioTracks.Add(track);
        var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(
            Windows.Media.MediaProperties.VideoEncodingQuality.Vga
        );
        var op = composition.RenderToFileAsync(
            target,
            Windows.Media.Editing.MediaTrimmingPreference.Precise,
            profile
        );
        var done = new System.Threading.Tasks.TaskCompletionSource<bool>();
        op.Completed = (x, s) =>
        {
            try
            {
                if (x.GetResults() != Windows.Media.Transcoding.TranscodeFailureReason.None)
                    throw new IOException("video fixture creation failed");
                done.SetResult(true);
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        };
        if (!done.Task.Wait(TimeSpan.FromSeconds(35)))
            throw new IOException("video fixture render timed out");
        op.Close();
        var compressed = Path.Combine(root, "smaller.mp4");
        MediaWork
            .ConvertFile(
                video,
                compressed,
                0,
                320,
                450,
                true,
                TimeSpan.FromSeconds(.3),
                TimeSpan.FromSeconds(2.3),
                T,
                Progress
            )
            .GetAwaiter()
            .GetResult();
        var info = MediaWork.Inspect(compressed, T).GetAwaiter().GetResult();
        Console.WriteLine(
            "MP4 " + info.Width + "x" + info.Height + " audio=" + info.Audio + " duration=" + info.Duration
        );
        Is(
            Math.Max(info.Width, info.Height) == 320
                && !info.Audio
                && Math.Abs(info.Duration.TotalSeconds - 2) < .2,
            "real MP4 resize, mute and trim"
        );
        var frames = ClipFrames.Open(video, T).GetAwaiter().GetResult();
        using (var bitmap = frames.At(TimeSpan.FromSeconds(1), 320, T).GetAwaiter().GetResult())
            Is(bitmap.Width == 320 && bitmap.GetPixel(100, 100).G > 65, "decoded video still");
        var animation = Path.Combine(root, "clip.gif");
        frames
            .Gif(animation, TimeSpan.FromSeconds(.3), TimeSpan.FromSeconds(1), 5, 160, T, Progress)
            .GetAwaiter()
            .GetResult();
        using (var gif = Image.FromFile(animation))
            Is(
                gif.GetFrameCount(FrameDimension.Time) == 5
                    && gif.Width == 160
                    && BitConverter.ToInt32(gif.GetPropertyItem(0x5100).Value, 0) == 20,
                "animated GIF frames and 200 ms delay"
            );
        var extracted = Path.Combine(root, "sound.mp3");
        MediaWork
            .ConvertFile(video, extracted, 2, 320, 450, false, TimeSpan.Zero, null, T, Progress)
            .GetAwaiter()
            .GetResult();
        var sound = MediaWork.Inspect(extracted, T).GetAwaiter().GetResult();
        Is(sound.Audio && sound.Width == 0 && sound.Duration.TotalSeconds > 2, "extract MP3 from video");
    }

    static void BookChecks()
    {
        var paths = new[] { Path.Combine(root, "one.png"), Path.Combine(root, "two.png") };
        for (int i = 0; i < 2; i++)
            using (var bmp = new Bitmap(i == 0 ? 180 : 90, i == 0 ? 90 : 180))
            {
                using (var g = Graphics.FromImage(bmp))
                    g.Clear(i == 0 ? Color.Red : Color.Blue);
                bmp.Save(paths[i], ImageFormat.Png);
            }
        var book = Path.Combine(root, "成册.pdf");
        Binder.FromImages(paths, book, 0, 1200, 120, T, Progress);
        var doc = NativeDocs.OpenPdf(book, T).GetAwaiter().GetResult();
        Is(doc.PageCount == 2, "photos-to-PDF native reader");
        var outFile = Path.Combine(root, "排页.pdf");
        var count = Binder.Combine(
            new[]
            {
                new PdfPart
                {
                    Path = book,
                    Pages = "2-1,2",
                    Rotation = 0,
                },
                new PdfPart
                {
                    Path = book,
                    Pages = "1",
                    Rotation = 90,
                },
            },
            outFile,
            T,
            Progress
        );
        var reordered = NativeDocs.OpenPdf(outFile, T).GetAwaiter().GetResult();
        Is(count == 4 && reordered.PageCount == 4, "PDF merge/reorder/repeat/rotate page count");
        string page = Path.Combine(root, "first.png");
        NativeDocs.Render(reordered, 1, 240, page, T).GetAwaiter().GetResult();
        using (var bmp = new Bitmap(page))
            Is(
                bmp.Height > bmp.Width && bmp.GetPixel(120, bmp.Height / 2).B > 220,
                "first exported page matches selected source page"
            );
        using (var last = reordered.GetPage(3))
            Is(last.Size.Height > last.Size.Width, "clockwise page rotation");
        Is(Binder.Range("3,1-2,2", 3).SequenceEqual(new[] { 3, 1, 2, 2 }), "explicit duplicate pages");
        Reject(() => Binder.Range("4", 3), "reject unavailable page");
    }
}
