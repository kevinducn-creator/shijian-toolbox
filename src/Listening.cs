using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace Shijian
{
    internal class Mark
    {
        public long Ticks;
        public string Text;
    }

    internal static class ListeningBook
    {
        public static void Save(string file, string source, List<Mark> notes)
        {
            var xml = new XElement(
                "shijian-listen",
                new XAttribute("version", 1),
                new XElement("source", source),
                notes
                    .OrderBy(n => n.Ticks)
                    .Select(n => new XElement("mark", new XAttribute("ticks", n.Ticks), n.Text))
            );
            Files.RequireSeparate(file, new[] { source });
            Files.Atomic(file, s => xml.Save(s), true);
        }

        public static List<Mark> Load(string file, out string source)
        {
            using (
                var r = XmlReader.Create(
                    file,
                    new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null,
                        MaxCharactersInDocument = 6000000,
                    }
                )
            )
            {
                var doc = XElement.Load(r);
                if (doc.Name != "shijian-listen" || (string)doc.Attribute("version") != "1")
                    throw new InvalidDataException("不是拾简的听记文件。");
                source = (string)doc.Element("source");
                if (String.IsNullOrWhiteSpace(source) || !Path.IsPathRooted(source))
                    throw new InvalidDataException("笔记缺少有效的素材路径。");
                return doc.Elements("mark")
                    .Select(x => new Mark { Ticks = Math.Max(0, (long)x.Attribute("ticks")), Text = x.Value })
                    .OrderBy(n => n.Ticks)
                    .ToList();
            }
        }

        public static string Summary(string source, List<Mark> notes)
        {
            var s = new StringBuilder();
            s.AppendLine(Path.GetFileName(source));
            s.AppendLine();
            foreach (var n in notes.OrderBy(n => n.Ticks))
                s.AppendLine("[" + MediaWork.TimeText(TimeSpan.FromTicks(n.Ticks)) + "]  " + n.Text);
            return s.ToString();
        }
    }

    internal class ListenPage : Page
    {
        readonly Button play;
        readonly ComboBox speed;
        readonly TrackBar bar;
        readonly Label clock,
            range;
        readonly CheckBox loop;
        readonly ListView marks;
        readonly TextBox note;
        readonly System.Windows.Forms.Timer timer;
        readonly List<Mark> entries = new List<Mark>();
        MediaPlayer player;
        string source;
        TimeSpan duration;
        TimeSpan? a,
            b;
        bool dirty,
            moving;

        public ListenPage()
            : base(
                "录音听记",
                "听录音或视频的声音时打时间点，双击笔记跳回原处。设置 A、B 两点后可循环复听或导出这段音频。"
            )
        {
            Add(
                UI.Bar(
                    UI.Button("打开音视频", async () => await OpenMedia()),
                    UI.Button("打开听记", async () => await LoadBook()),
                    UI.Button("保存听记", SaveBook),
                    UI.Button(
                        "复制笔记",
                        () =>
                        {
                            if (source != null)
                                Copy(ListeningBook.Summary(source, entries));
                        }
                    )
                )
            );
            play = UI.Button("播放", Play, true);
            speed = UI.Combo("0.75×", "1×", "1.25×", "1.5×", "2×");
            speed.Width = 83;
            speed.SelectedIndex = 1;
            clock = UI.Label("00:00:00");
            Add(UI.Bar(play, speed, clock));
            bar = new TrackBar
            {
                Dock = DockStyle.Fill,
                Minimum = 0,
                Maximum = 10000,
                AutoSize = false,
                Height = 30,
                TickStyle = TickStyle.None,
            };
            Add(bar);
            loop = new CheckBox
            {
                Text = "区间循环",
                AutoSize = true,
                Margin = new Padding(0, 8, 5, 0),
            };
            range = UI.Label("A、B 尚未设置", 9);
            Add(
                UI.Bar(
                    UI.Button("设 A", () => SetPoint(true)),
                    UI.Button("设 B", () => SetPoint(false)),
                    loop,
                    UI.Button("另存这段 M4A", async () => await Clip()),
                    range
                )
            );
            marks = UI.Grid("时间点", 140, "笔记", 550);
            Add(marks, 67);
            note = UI.Editor();
            Add(note, 33);
            Add(
                UI.Bar(
                    UI.Button("在此刻添加笔记", AddMark, true),
                    UI.Button("更新所选笔记", EditMark),
                    UI.Button("移除所选", RemoveMark)
                )
            );
            marks.SelectedIndexChanged += (s, e) =>
            {
                var n = Selected();
                if (n != null)
                    note.Text = n.Text;
            };
            marks.DoubleClick += (s, e) =>
            {
                var n = Selected();
                if (n != null && player != null)
                    Seek(TimeSpan.FromTicks(n.Ticks));
            };
            speed.SelectedIndexChanged += (s, e) =>
            {
                if (player != null)
                    player.PlaybackSession.PlaybackRate = Rate();
            };
            bar.MouseDown += (s, e) => moving = true;
            bar.MouseUp += (s, e) =>
            {
                if (player != null)
                    Seek(TimeSpan.FromTicks((long)(duration.Ticks * (double)bar.Value / bar.Maximum)));
                moving = false;
            };
            bar.KeyUp += (s, e) =>
            {
                if (player != null)
                    Seek(TimeSpan.FromTicks((long)(duration.Ticks * (double)bar.Value / bar.Maximum)));
            };
            loop.CheckedChanged += (s, e) =>
            {
                if (loop.Checked && (!a.HasValue || !b.HasValue || a >= b))
                {
                    loop.Checked = false;
                    State.Text = "请先设定先后有序的 A、B 两点";
                }
            };
            timer = new System.Windows.Forms.Timer { Interval = 180 };
            timer.Tick += (s, e) => Tick();
            timer.Start();
            Disposed += (s, e) =>
            {
                timer.Dispose();
                Release();
            };
        }

        double Rate()
        {
            return new[] { .75, 1d, 1.25, 1.5, 2d }[speed.SelectedIndex];
        }

        void Release()
        {
            if (player != null)
            {
                player.Pause();
                player.Dispose();
                player = null;
            }
        }

        static string ChooseMedia()
        {
            return UI.PickFiles(
                    "音视频|*.wav;*.mp3;*.m4a;*.flac;*.aac;*.mp4;*.mov;*.avi;*.mkv;*.wmv|所有文件|*.*",
                    false
                )
                .FirstOrDefault();
        }

        bool MayLeave()
        {
            return !dirty
                || MessageBox.Show(
                    "离开当前录音？尚未保存的时间点笔记会丢失。",
                    "录音听记",
                    MessageBoxButtons.YesNo
                ) == DialogResult.Yes;
        }

        public override bool CanClose()
        {
            return MayLeave();
        }

        public override string LiveStatus
        {
            get
            {
                return player != null && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing
                    ? "正在播放 " + Path.GetFileName(source)
                    : base.LiveStatus;
            }
        }

        public override async void ReceiveFiles(string[] files)
        {
            if (MayLeave())
                await Open(files[0], new List<Mark>());
        }

        async Task OpenMedia()
        {
            var file = ChooseMedia();
            if (file == null || !MayLeave())
                return;
            await Open(file, new List<Mark>());
        }

        async Task LoadBook()
        {
            var f = UI.PickFiles("拾简听记|*.sjlisten", false);
            if (f.Length == 0 || !MayLeave())
                return;
            string media;
            var notes = ListeningBook.Load(f[0], out media);
            if (!File.Exists(media))
            {
                string beside = Path.Combine(Path.GetDirectoryName(f[0]), Path.GetFileName(media));
                if (File.Exists(beside))
                    media = beside;
                else
                {
                    MessageBox.Show("原素材不在原位置，请重新选择对应的录音或视频。", "录音听记");
                    media = ChooseMedia();
                    if (media == null)
                        return;
                }
            }
            await Open(media, notes);
        }

        async Task Open(string path, List<Mark> content)
        {
            await Run(
                async (t, p) =>
                {
                    var info = await MediaWork.Inspect(path, t);
                    if (!info.Audio)
                        throw new IOException("素材没有音轨。");
                    var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).ResultAsync(t);
                    var next = new MediaPlayer { AutoPlay = false };
                    try
                    {
                        next.Source = MediaSource.CreateFromStorageFile(file);
                        next.PlaybackSession.PlaybackRate = Rate();
                    }
                    catch
                    {
                        next.Dispose();
                        throw;
                    }
                    Release();
                    player = next;
                    player.MediaFailed += (sender, args) =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                            BeginInvoke(
                                (Action)(
                                    () =>
                                    {
                                        if (player == sender)
                                            State.Text = "播放失败   ·   " + args.ErrorMessage;
                                    }
                                )
                            );
                    };
                    source = path;
                    duration = info.Duration;
                    entries.Clear();
                    entries.AddRange(content);
                    a = b = null;
                    loop.Checked = false;
                    range.Text = "A、B 尚未设置";
                    RefreshMarks(null);
                    note.Clear();
                    dirty = false;
                    Tick();
                    return Path.GetFileName(path);
                }
            );
        }

        void Play()
        {
            if (player == null)
            {
                State.Text = "请先打开录音或视频";
                return;
            }
            if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
                player.Pause();
            else
            {
                player.PlaybackSession.PlaybackRate = Rate();
                player.Play();
            }
        }

        void Seek(TimeSpan pos)
        {
            if (pos < TimeSpan.Zero)
                pos = TimeSpan.Zero;
            if (pos > duration)
                pos = duration;
            player.PlaybackSession.Position = pos;
        }

        void Tick()
        {
            if (player == null)
                return;
            var session = player.PlaybackSession;
            if (session.NaturalDuration > TimeSpan.Zero)
                duration = session.NaturalDuration;
            var pos = session.Position;
            if (
                loop.Checked
                && session.PlaybackState == MediaPlaybackState.Playing
                && a.HasValue
                && b.HasValue
                && pos >= b.Value
            )
            {
                Seek(a.Value);
                pos = a.Value;
            }
            if (!moving && duration.Ticks > 0)
                bar.Value = (int)
                    Math.Min(
                        bar.Maximum,
                        Math.Max(0, Math.Round(pos.TotalSeconds / duration.TotalSeconds * bar.Maximum))
                    );
            clock.Text = MediaWork.TimeText(pos) + " / " + MediaWork.TimeText(duration);
            play.Text = session.PlaybackState == MediaPlaybackState.Playing ? "暂停" : "播放";
        }

        void SetPoint(bool first)
        {
            if (player == null)
                return;
            var pos = player.PlaybackSession.Position;
            if (first)
                a = pos;
            else
                b = pos;
            if (a >= b)
                loop.Checked = false;
            range.Text =
                "A  "
                + (a.HasValue ? MediaWork.TimeText(a.Value) : "—")
                + "    B  "
                + (b.HasValue ? MediaWork.TimeText(b.Value) : "—");
        }

        async Task Clip()
        {
            if (source == null || !a.HasValue || !b.HasValue || b <= a)
            {
                State.Text = "请先设置有效的 A、B 区间";
                return;
            }
            string path = UI.SaveAs("录音节选.m4a", "M4A 音频|*.m4a");
            if (path == null)
                return;
            await Run(
                async (t, p) =>
                {
                    await MediaWork.ConvertFile(source, path, 1, 1280, 1800, false, a.Value, b, t, p);
                    return "已保存选中区间   ·   " + path;
                }
            );
        }

        Mark Selected()
        {
            return marks.SelectedItems.Count == 0 ? null : (Mark)marks.SelectedItems[0].Tag;
        }

        void RefreshMarks(Mark selected)
        {
            marks.Items.Clear();
            foreach (var n in entries.OrderBy(x => x.Ticks))
            {
                UI.AddRow(
                    marks,
                    n,
                    MediaWork.TimeText(TimeSpan.FromTicks(n.Ticks)),
                    n.Text.Replace('\r', ' ').Replace('\n', ' ')
                );
                if (n == selected)
                    marks.Items[marks.Items.Count - 1].Selected = true;
            }
        }

        void AddMark()
        {
            if (player == null || String.IsNullOrWhiteSpace(note.Text))
            {
                State.Text = "请先载入素材并填写笔记";
                return;
            }
            var n = new Mark { Ticks = player.PlaybackSession.Position.Ticks, Text = note.Text.Trim() };
            entries.Add(n);
            dirty = true;
            RefreshMarks(null);
            note.Clear();
            State.Text = "已记下 " + MediaWork.TimeText(TimeSpan.FromTicks(n.Ticks));
        }

        void EditMark()
        {
            var n = Selected();
            if (n == null || String.IsNullOrWhiteSpace(note.Text))
                return;
            n.Text = note.Text.Trim();
            dirty = true;
            RefreshMarks(n);
        }

        void RemoveMark()
        {
            var n = Selected();
            if (n == null)
                return;
            entries.Remove(n);
            dirty = true;
            RefreshMarks(null);
            note.Clear();
        }

        void SaveBook()
        {
            if (source == null)
                return;
            var file = UI.SaveAs(Path.GetFileNameWithoutExtension(source) + ".sjlisten", "拾简听记|*.sjlisten");
            if (file == null)
                return;
            ListeningBook.Save(file, source, entries);
            dirty = false;
            State.Text = "笔记已保存   ·   " + file;
        }
    }
}
