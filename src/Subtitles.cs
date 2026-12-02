using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Shijian
{
    internal class Cue
    {
        public decimal From,
            To;
        public string Text;
    }

    internal class TitleBlock
    {
        public string[] Lines;
        public int TimeLine = -1;
        public Cue Cue;
        public string Tail;
    }

    internal class AdjustedTitles
    {
        public int Dropped;
        public string Output;
        public List<Cue> Cues = new List<Cue>();
        public List<Cue> Original = new List<Cue>();
    }

    internal class Subtitles
    {
        static readonly Regex Timing = new Regex(
            @"^\s*(?<a>(?:\d{1,4}:)?\d{2}:\d{2}[\.,]\d{3})\s*-->\s*(?<b>(?:\d{1,4}:)?\d{2}:\d{2}[\.,]\d{3})(?<extra>[ \t].*)?$"
        );
        public bool Vtt;
        public List<TitleBlock> Blocks = new List<TitleBlock>();

        public static decimal Seconds(string text)
        {
            return (decimal)MediaWork.ParseTime(text.Trim().Replace(',', '.')).Ticks / TimeSpan.TicksPerSecond;
        }

        public static string Stamp(decimal seconds, bool vtt)
        {
            long ms = checked((long)Decimal.Round(seconds * 1000, 0, MidpointRounding.AwayFromZero));
            if (ms < 0 || ms > 2592000000L)
                throw new ArgumentException("校正后的时间必须位于 0 至 30 天内。");
            return (ms / 3600000).ToString("00")
                + ":"
                + ((ms / 60000) % 60).ToString("00")
                + ":"
                + ((ms / 1000) % 60).ToString("00")
                + (vtt ? "." : ",")
                + (ms % 1000).ToString("000");
        }

        public static Subtitles Parse(string text)
        {
            var doc = new Subtitles();
            string clean = text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
            doc.Vtt = clean.StartsWith("WEBVTT", StringComparison.Ordinal);
            foreach (var raw in Regex.Split(clean, @"\n[ \t]*\n+"))
            {
                var lines = raw.Split('\n');
                var block = new TitleBlock { Lines = lines };
                doc.Blocks.Add(block);
                if (
                    doc.Vtt
                    && (
                        lines[0].StartsWith("WEBVTT")
                        || lines[0] == "STYLE"
                        || lines[0] == "REGION"
                        || lines[0] == "NOTE"
                        || lines[0].StartsWith("NOTE ")
                    )
                )
                    continue;
                int n =
                    lines[0].Contains("-->") ? 0
                    : lines.Length > 1 && lines[1].Contains("-->") ? 1
                    : -1;
                if (n < 0)
                    continue;
                var m = Timing.Match(lines[n]);
                if (!m.Success)
                    throw new InvalidDataException("无法解析字幕时间行：" + lines[n]);
                var cue = new Cue
                {
                    From = Seconds(m.Groups["a"].Value),
                    To = Seconds(m.Groups["b"].Value),
                    Text = String.Join(Environment.NewLine, lines.Skip(n + 1)),
                };
                if (cue.To <= cue.From)
                    throw new InvalidDataException("字幕结束时间早于或等于起点：" + lines[n]);
                block.TimeLine = n;
                block.Cue = cue;
                block.Tail = m.Groups["extra"].Value;
            }
            if (!doc.Blocks.Any(b => b.Cue != null))
                throw new InvalidDataException("没有找到 SRT / WebVTT 字幕时间行。");
            return doc;
        }

        public AdjustedTitles Adjust(decimal slope, decimal offset)
        {
            if (slope <= 0)
                throw new ArgumentException("锚点需要构成正向的时间顺序。");
            var result = new AdjustedTitles();
            var blocks = new List<string>();
            foreach (var b in Blocks)
            {
                if (b.Cue == null)
                {
                    blocks.Add(String.Join(Environment.NewLine, b.Lines));
                    continue;
                }
                decimal from = Math.Max(
                    0,
                    Decimal.Round(b.Cue.From * slope + offset, 3, MidpointRounding.AwayFromZero)
                );
                decimal end = Decimal.Round(b.Cue.To * slope + offset, 3, MidpointRounding.AwayFromZero);
                if (end <= from)
                {
                    result.Dropped++;
                    continue;
                }
                var next = new Cue
                {
                    From = from,
                    To = end,
                    Text = b.Cue.Text,
                };
                result.Cues.Add(next);
                result.Original.Add(b.Cue);
                var lines = (string[])b.Lines.Clone();
                lines[b.TimeLine] = Stamp(from, Vtt) + " --> " + Stamp(end, Vtt) + b.Tail;
                int seq;
                if (!Vtt && b.TimeLine == 1 && Int32.TryParse(lines[0], out seq))
                    lines[0] = result.Cues.Count.ToString();
                blocks.Add(String.Join(Environment.NewLine, lines));
            }
            result.Output =
                String.Join(Environment.NewLine + Environment.NewLine, blocks) + Environment.NewLine;
            return result;
        }

        public static void Anchors(
            decimal a,
            decimal targetA,
            decimal b,
            decimal targetB,
            out decimal slope,
            out decimal offset
        )
        {
            if (b <= a || targetB <= targetA)
                throw new ArgumentException("第二处锚点应晚于第一处，原字幕和视频两侧都须按时间先后填写。");
            slope = (targetB - targetA) / (b - a);
            offset = targetA - a * slope;
        }
    }

    internal class SubtitlePage : Page
    {
        readonly ComboBox mode;
        readonly NumericUpDown shift;
        readonly TextBox[] points;
        readonly FlowLayoutPanel anchors;
        readonly Label loaded;
        readonly ListView view;
        readonly Button save;
        string source;
        Subtitles doc;
        AdjustedTitles result;

        public SubtitlePage()
            : base(
                "字幕校时",
                "整体提前或推迟字幕，也可用两处同步点修正越播越偏的字幕。跨过零点的起点归零，整条早于零点的字幕会略过。"
            )
        {
            loaded = UI.Label("尚未打开字幕");
            Add(UI.Bar(UI.Button("打开 SRT / VTT", Open), loaded));
            mode = UI.Combo("固定偏移", "两处同步点");
            shift = UI.Number(-86400, 86400, 0, 105);
            shift.DecimalPlaces = 3;
            shift.Increment = .1m;
            Add(UI.Bar(mode, UI.Label("偏移 秒"), shift, UI.Label("正数推迟，负数提前", 9)));
            points = new[]
            {
                new TextBox { Width = 90, Text = "0" },
                new TextBox { Width = 90, Text = "0" },
                new TextBox { Width = 90, Text = "60" },
                new TextBox { Width = 90, Text = "60" },
            };
            anchors = UI.Bar(
                UI.Label("原 A"),
                points[0],
                UI.Label("视频 A"),
                points[1],
                UI.Label("原 B"),
                points[2],
                UI.Label("视频 B"),
                points[3]
            );
            anchors.Visible = false;
            Add(anchors);
            save = UI.Button("保存校正字幕", Save);
            save.Enabled = false;
            Add(UI.Bar(UI.Button("预览校正", Calculate, true), save, UI.Button("复制台词", CopyDialogue)));
            view = UI.Grid("原起点", 115, "新起点", 115, "新终点", 115, "字幕", 380);
            Add(view, 100);
            mode.SelectedIndexChanged += (s, e) =>
            {
                anchors.Visible = mode.SelectedIndex == 1;
                shift.Enabled = !anchors.Visible;
                Clear();
            };
            shift.ValueChanged += (s, e) => Clear();
            foreach (var f in points)
                f.TextChanged += (s, e) => Clear();
        }

        void CopyDialogue()
        {
            if (doc == null)
                return;
            var lines = doc
                .Blocks.Where(block => block.Cue != null)
                .Select(block =>
                    Regex.Replace(
                        block.Cue.Text,
                        @"</?(?:b|i|u|c|v|lang|ruby|rt)(?:[ .][^>]*)?>",
                        "",
                        RegexOptions.IgnoreCase
                    )
                );
            Copy(String.Join(Environment.NewLine, lines.Select(WebUtility.HtmlDecode)));
        }

        void Clear()
        {
            save.Enabled = false;
            view.Items.Clear();
            result = null;
            State.Text = "请预览当前校正设置";
        }

        void Open()
        {
            var f = UI.PickFiles("字幕文件|*.srt;*.vtt", false);
            if (f.Length == 0)
                return;
            ReceiveFiles(f);
        }

        public override void ReceiveFiles(string[] f)
        {
            var info = new FileInfo(f[0]);
            if (info.Length > 16 * 1048576)
                throw new IOException("字幕超过 16 MB，请分段处理。");
            var next = Subtitles.Parse(LocalSearch.Decode(File.ReadAllBytes(f[0])));
            source = f[0];
            doc = next;
            loaded.Text = Path.GetFileName(source);
            Clear();
            Calculate();
        }

        void Calculate()
        {
            if (doc == null)
            {
                State.Text = "请先打开字幕";
                return;
            }
            decimal slope = 1,
                offset = shift.Value;
            if (mode.SelectedIndex == 1)
            {
                var n = points.Select(x => Subtitles.Seconds(x.Text)).ToArray();
                Subtitles.Anchors(n[0], n[1], n[2], n[3], out slope, out offset);
            }
            result = doc.Adjust(slope, offset);
            view.BeginUpdate();
            try
            {
                view.Items.Clear();
                for (int i = 0; i < Math.Min(1500, result.Cues.Count); i++)
                {
                    var c = result.Cues[i];
                    UI.AddRow(
                        view,
                        null,
                        Subtitles.Stamp(result.Original[i].From, true),
                        Subtitles.Stamp(c.From, true),
                        Subtitles.Stamp(c.To, true),
                        c.Text.Replace('\r', ' ').Replace('\n', ' ')
                    );
                }
            }
            finally
            {
                view.EndUpdate();
            }
            save.Enabled = result.Cues.Count > 0;
            State.Text =
                "保留 "
                + result.Cues.Count
                + " 条，略过 "
                + result.Dropped
                + " 条   ·   时间倍率 "
                + slope.ToString("0.######")
                + (result.Cues.Count > 1500 ? "   ·   预览前 1500 条" : "");
        }

        void Save()
        {
            if (result == null)
                return;
            string ext = doc.Vtt ? ".vtt" : ".srt";
            var file = UI.SaveAs(Path.GetFileNameWithoutExtension(source) + "_校时" + ext, "字幕文件|*" + ext);
            if (file == null)
                return;
            Files.RequireSeparate(file, new[] { source });
            var bytes = Encoding.UTF8.GetBytes(result.Output);
            Files.Atomic(file, s => s.Write(bytes, 0, bytes.Length), true);
            State.Text = "已保存 UTF-8 字幕   ·   " + file;
        }
    }
}
