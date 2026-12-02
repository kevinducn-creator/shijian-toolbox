using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    [Flags]
    internal enum Cleaning
    {
        Trim = 1,
        Empty = 2,
        Distinct = 4,
        Spaces = 8,
        Width = 16,
        Join = 32,
    }

    internal static class TextWork
    {
        public static string[] Lines(string s)
        {
            return s.Length == 0 ? new string[0] : s.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        }

        public static string Clean(string s, Cleaning flags)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var output = new List<string>();
            foreach (var raw in Lines(s))
            {
                string line = raw;
                if ((flags & Cleaning.Width) != 0)
                    line = new string(
                        line.Select(c =>
                                c >= '\uFF01' && c <= '\uFF5E' ? (char)(c - 0xFEE0)
                                : c == '\u3000' ? ' '
                                : c
                            )
                            .ToArray()
                    );
                if ((flags & Cleaning.Trim) != 0)
                    line = line.Trim();
                if ((flags & Cleaning.Spaces) != 0)
                    line = Regex.Replace(line, @"[ \t]+", " ");
                if ((flags & Cleaning.Empty) != 0 && String.IsNullOrWhiteSpace(line))
                    continue;
                if ((flags & Cleaning.Distinct) != 0 && !seen.Add(line))
                    continue;
                output.Add(line);
            }
            return String.Join((flags & Cleaning.Join) != 0 ? " " : Environment.NewLine, output);
        }
    }

    internal class CleanPage : Page
    {
        readonly TextBox input,
            output;
        readonly List<CheckBox> options = new List<CheckBox>();

        public CleanPage()
            : base("文本清理", "清理从网页、表格或 PDF 复制的文字。先选规则，再预览处理结果。")
        {
            input = UI.Editor();
            output = UI.Editor(true);
            Add(UI.Bar(UI.Label("原文", 10, true), UI.Button("粘贴", () => input.Text = Clipboard.GetText())));
            Add(input, 50);
            var bar = UI.Bar();
            string[] labels = { "去首尾空白", "去空行", "整行去重", "合并空格", "全角转半角", "连成一段" };
            for (int i = 0; i < labels.Length; i++)
            {
                var cb = new CheckBox
                {
                    Text = labels[i],
                    AutoSize = true,
                    Checked = i < 2,
                    Margin = new Padding(0, 6, 12, 4),
                };
                options.Add(cb);
                bar.Controls.Add(cb);
            }
            Add(bar);
            Add(
                UI.Bar(
                    UI.Button("处理文字", async () => await Clean(), true),
                    UI.Button("复制结果", () => Copy(output.Text)),
                    UI.Button("保存 TXT", () => TextFiles.Save(output.Text, "清理结果.txt"))
                )
            );
            Add(output, 50);
            input.TextChanged += (s, e) => InvalidateResult();
            foreach (var cb in options)
                cb.CheckedChanged += (s, e) => InvalidateResult();
        }

        void InvalidateResult()
        {
            output.Clear();
            State.Text = "已修改，点击「处理文字」刷新结果";
        }

        async Task Clean()
        {
            string raw = input.Text;
            Cleaning flags = 0;
            for (int i = 0; i < options.Count; i++)
                if (options[i].Checked)
                    flags |= (Cleaning)(1 << i);
            await Run(
                async (t, p) =>
                {
                    var clean = await Task.Run(() => TextWork.Clean(raw, flags), t);
                    t.ThrowIfCancellationRequested();
                    output.Text = clean;
                    return "行数 "
                        + TextWork.Lines(raw).Length
                        + " → "
                        + TextWork.Lines(clean).Length
                        + "   ·   字符 "
                        + raw.Length
                        + " → "
                        + clean.Length;
                }
            );
        }
    }

    internal class Change
    {
        public char Kind;
        public int Old,
            New;
        public string Text;
    }

    internal static class LineDiff
    {
        public static List<Change> Compare(
            string oldText,
            string newText,
            bool relaxed,
            CancellationToken t,
            out bool coarse
        )
        {
            string[] a = TextWork.Lines(oldText),
                b = TextWork.Lines(newText);
            if (a.Length + b.Length > 120000)
                throw new ArgumentException("请分段对照，每次两侧行数合计不超过 12 万行。");
            var x = relaxed ? a.Select(l => l.Trim()).ToArray() : a;
            var y = relaxed ? b.Select(l => l.Trim()).ToArray() : b;
            int head = 0,
                endA = a.Length,
                endB = b.Length;
            while (head < endA && head < endB && x[head] == y[head])
                head++;
            while (head < endA && head < endB && x[endA - 1] == y[endB - 1])
            {
                endA--;
                endB--;
            }
            var result = new List<Change>();
            coarse = false;
            var anchors = new List<Tuple<int, int>>();
            if ((long)(endA - head + 1) * (endB - head + 1) > 3500000)
                anchors = Anchors(x, y, head, endA, endB);
            anchors.Add(Tuple.Create(endA, endB));
            int startA = head,
                startB = head;
            foreach (var anchor in anchors)
            {
                t.ThrowIfCancellationRequested();
                int n = anchor.Item1 - startA,
                    m = anchor.Item2 - startB;
                bool exact = (long)(n + 1) * (m + 1) <= 3500000;
                int[,] lcs = null;
                if (n > 0 && m > 0 && exact)
                {
                    lcs = new int[n + 1, m + 1];
                    for (int i = n - 1; i >= 0; i--)
                    {
                        t.ThrowIfCancellationRequested();
                        for (int j = m - 1; j >= 0; j--)
                            lcs[i, j] =
                                x[startA + i] == y[startB + j]
                                    ? 1 + lcs[i + 1, j + 1]
                                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
                    }
                }
                if (!exact && n > 0 && m > 0)
                    coarse = true;
                int k = 0,
                    h = 0;
                while (k < n || h < m)
                {
                    if (k < n && h < m && x[startA + k] == y[startB + h])
                    {
                        k++;
                        h++;
                        continue;
                    }
                    if (k < n && (h == m || lcs == null || lcs[k + 1, h] >= lcs[k, h + 1]))
                    {
                        result.Add(
                            new Change
                            {
                                Kind = '-',
                                Old = startA + k + 1,
                                Text = a[startA + k],
                            }
                        );
                        k++;
                    }
                    else
                    {
                        result.Add(
                            new Change
                            {
                                Kind = '+',
                                New = startB + h + 1,
                                Text = b[startB + h],
                            }
                        );
                        h++;
                    }
                }
                startA = anchor.Item1 + 1;
                startB = anchor.Item2 + 1;
            }
            return result;
        }

        static List<Tuple<int, int>> Anchors(string[] a, string[] b, int start, int endA, int endB)
        {
            var counts = new Dictionary<string, int>();
            for (int i = start; i < endA; i++)
                counts[a[i]] = counts.ContainsKey(a[i]) ? -1 : i;
            var other = new Dictionary<string, int>();
            for (int i = start; i < endB; i++)
                other[b[i]] = other.ContainsKey(b[i]) ? -1 : i;
            var seq = new List<Tuple<int, int>>();
            for (int i = start; i < endA; i++)
            {
                int pos;
                if (counts[a[i]] == i && other.TryGetValue(a[i], out pos) && pos >= 0)
                    seq.Add(Tuple.Create(i, pos));
            }
            var tails = new List<int>();
            var prev = new int[seq.Count];
            for (int i = 0; i < seq.Count; i++)
            {
                int lo = 0,
                    hi = tails.Count;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (seq[tails[mid]].Item2 < seq[i].Item2)
                        lo = mid + 1;
                    else
                        hi = mid;
                }
                prev[i] = lo > 0 ? tails[lo - 1] : -1;
                if (lo == tails.Count)
                    tails.Add(i);
                else
                    tails[lo] = i;
            }
            var chain = new List<Tuple<int, int>>();
            for (int i = tails.Count == 0 ? -1 : tails.Last(); i >= 0; i = prev[i])
                chain.Add(seq[i]);
            chain.Reverse();
            return chain;
        }
    }

    internal class DiffPage : Page
    {
        readonly TextBox a,
            b;
        readonly RichTextBox result;
        readonly CheckBox relaxed;
        string report = "";

        public DiffPage()
            : base(
                "版本对照",
                "贴入新旧两版文字，按行找出删改。结果中的行号对应各自版本，改写会显示为一删一增。"
            )
        {
            var pane = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                Margin = new Padding(0),
            };
            pane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            pane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            pane.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            a = UI.Editor();
            b = UI.Editor();
            a.Margin = new Padding(0, 3, 5, 3);
            pane.Controls.Add(UI.Label("旧版", 10, true), 0, 0);
            pane.Controls.Add(UI.Label("新版", 10, true), 1, 0);
            pane.Controls.Add(a, 0, 1);
            pane.Controls.Add(b, 1, 1);
            Add(pane, 46);
            relaxed = new CheckBox
            {
                Text = "忽略行首尾空白",
                AutoSize = true,
                Margin = new Padding(0, 9, 12, 0),
            };
            Add(
                UI.Bar(
                    relaxed,
                    UI.Button("对照两版", async () => await Compare(), true),
                    UI.Button("复制差异", () => Copy(report)),
                    UI.Button("保存差异", () => TextFiles.Save(report, "版本差异.txt"))
                )
            );
            result = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                DetectUrls = false,
                WordWrap = false,
            };
            Add(result, 54);
            a.TextChanged += (s, e) => InvalidateResult();
            b.TextChanged += (s, e) => InvalidateResult();
            relaxed.CheckedChanged += (s, e) => InvalidateResult();
        }

        void InvalidateResult()
        {
            result.Clear();
            report = "";
            State.Text = "点击「对照两版」查看差异";
        }

        static string Rtf(string s)
        {
            var buf = new StringBuilder();
            foreach (var c in s)
            {
                if (c == '\\' || c == '{' || c == '}')
                    buf.Append('\\').Append(c);
                else if (c == '\t')
                    buf.Append(@"\tab ");
                else if (c > 127)
                    buf.Append(@"\u").Append((short)c).Append('?');
                else if (c >= ' ')
                    buf.Append(c);
            }
            return buf.ToString();
        }

        async Task Compare()
        {
            var old = a.Text;
            var current = b.Text;
            bool trim = relaxed.Checked;
            await Run(
                async (t, p) =>
                {
                    bool coarse = false;
                    var diff = await Task.Run(() => LineDiff.Compare(old, current, trim, t, out coarse), t);
                    int added = diff.Count(c => c.Kind == '+');
                    var lines = new StringBuilder();
                    var rtf = new StringBuilder(
                        @"{\rtf1\ansi\uc1{\fonttbl{\f0 Microsoft YaHei UI;}}{\colortbl;\red150\green47\blue47;\red15\green106\blue78;}\f0\fs20 "
                    );
                    for (int i = 0; i < diff.Count; i++)
                    {
                        var d = diff[i];
                        string line =
                            d.Kind
                            + " "
                            + (d.Kind == '+' ? d.New : d.Old).ToString().PadLeft(5)
                            + "   "
                            + d.Text;
                        lines.AppendLine(line);
                        if (i < 1500)
                            rtf.Append(d.Kind == '+' ? @"\cf2 " : @"\cf1 ").Append(Rtf(line)).Append(@"\par ");
                    }
                    rtf.Append('}');
                    report = lines.ToString();
                    if (diff.Count == 0)
                    {
                        report = "两版逐行一致" + (trim ? "（已忽略首尾空白）" : "");
                        result.Text = report;
                    }
                    else
                        result.Rtf = rtf.ToString();
                    return "新增 "
                        + added
                        + " 行，删除 "
                        + (diff.Count - added)
                        + " 行"
                        + (coarse ? "   ·   超大差异段按整块列出" : "")
                        + (diff.Count > 1500 ? "   ·   预览前 1500 行，复制或保存可取全部" : "");
                }
            );
        }
    }
}
