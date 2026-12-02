using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    [Flags]
    internal enum MaskKinds
    {
        Phone = 1,
        Mail = 2,
        Identity = 4,
        IPv4 = 8,
    }

    internal sealed class MaskResult
    {
        public string Text;
        public readonly Dictionary<string, int> Hits = new Dictionary<string, int>();
        public int Count
        {
            get { return Hits.Values.Sum(); }
        }
    }

    internal static class TextMask
    {
        public static MaskResult Apply(string text, string custom, MaskKinds kinds, CancellationToken token)
        {
            if (text.Length > 1000000)
                throw new ArgumentException("单次最多处理 100 万个字符，请分段操作。");
            var rules = new List<string>();
            var words = custom
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(s => s.Length)
                .ToArray();
            if (words.Length > 120 || words.Any(s => s.Length > 200))
                throw new ArgumentException("最多添加 120 个自定义词，每个词限 200 字。");
            if ((kinds & MaskKinds.Mail) != 0)
                rules.Add(
                    @"(?<mail>(?<![a-zA-Z0-9._%+\-])[A-Za-z0-9._%+\-]{1,64}@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,63}(?![A-Za-z0-9\-]))"
                );
            if ((kinds & MaskKinds.Identity) != 0)
                rules.Add(
                    @"(?<id>(?<![0-9A-Za-z])[1-9][0-9]{5}(?:18|19|20)[0-9]{2}(?:0[1-9]|1[012])(?:0[1-9]|[12][0-9]|3[01])[0-9]{3}[0-9Xx](?![0-9A-Za-z]))"
                );
            if ((kinds & MaskKinds.Phone) != 0)
                rules.Add(
                    @"(?<phone>(?<![0-9])(?:\+?86[ \-]?)?1[3-9][0-9][ \-]?[0-9]{4}[ \-]?[0-9]{4}(?![0-9]))"
                );
            if ((kinds & MaskKinds.IPv4) != 0)
            {
                const string octet = @"(?:25[0-5]|2[0-4][0-9]|1[0-9]{2}|[1-9]?[0-9])";
                rules.Add(@"(?<ip>(?<![0-9.])" + octet + @"(?:\." + octet + @"){3}(?![0-9.]))");
            }
            if (words.Length > 0)
                rules.Add("(?<custom>" + String.Join("|", words.Select(Regex.Escape)) + ")");
            var result = new MaskResult { Text = text };
            if (rules.Count == 0 || text.Length == 0)
                return result;
            var tags = new Dictionary<string, string>
            {
                { "mail", "邮箱" },
                { "id", "身份证" },
                { "phone", "手机" },
                { "ip", "IP" },
                { "custom", "自定义" },
            };
            var mappings = new Dictionary<string, string>(StringComparer.Ordinal);
            var serial = new Dictionary<string, int>();
            var occupied = new HashSet<string>(
                Regex
                    .Matches(text, @"【(?:邮箱|身份证|手机|IP|自定义)[0-9]+】")
                    .Cast<Match>()
                    .Select(m => m.Value)
            );
            var regex = new Regex(
                String.Join("|", rules),
                RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(3)
            );
            var output = new StringBuilder(text.Length);
            int pos = 0;
            foreach (Match m in regex.Matches(text))
            {
                token.ThrowIfCancellationRequested();
                string name = tags.Keys.First(k => m.Groups[k].Success),
                    label = tags[name],
                    value = m.Value;
                if (name == "phone")
                {
                    string digits = Regex.Replace(value, @"[^0-9]", "");
                    value = digits.Substring(digits.Length - 11);
                }
                if (name == "id")
                    value = value.ToUpperInvariant();
                string key = label + "\0" + value,
                    replacement;
                int n;
                if (!mappings.TryGetValue(key, out replacement))
                {
                    if (mappings.Count >= 60000)
                        throw new ArgumentException("不同的匹配项超过 6 万个，请分段操作。");
                    serial.TryGetValue(label, out n);
                    do
                    {
                        replacement = "【" + label + (++n) + "】";
                    } while (occupied.Contains(replacement));
                    serial[label] = n;
                    mappings[key] = replacement;
                }
                result.Hits.TryGetValue(label, out n);
                result.Hits[label] = n + 1;
                output.Append(text, pos, m.Index - pos).Append(replacement);
                pos = m.Index + m.Length;
            }
            result.Text = output.Append(text, pos, text.Length - pos).ToString();
            return result;
        }
    }

    internal class MaskPage : Page
    {
        readonly TextBox input,
            output,
            words;
        readonly CheckBox phone,
            mail,
            id,
            ip;
        readonly Button copy,
            save;

        public MaskPage()
            : base(
                "聊天文字脱敏",
                "贴入准备分享的聊天、工单或提问。相同内容使用相同代号，你可以对照原文复核后再复制。"
            )
        {
            phone = Choice("大陆手机号", true);
            mail = Choice("邮箱", true);
            id = Choice("18 位身份证", true);
            ip = Choice("IPv4", false);
            Add(UI.Bar(phone, mail, id, ip));
            Add(UI.Label("自定义词，每行一个（如姓名、公司、项目名）", 9));
            words = UI.Editor();
            words.ScrollBars = ScrollBars.Vertical;
            Add(words, 19);
            Add(UI.Label("原文", 9));
            input = UI.Editor();
            Add(input, 40);
            copy = UI.Button("复制结果", () => Copy(output.Text));
            save = UI.Button("导出 TXT", Save);
            Add(
                UI.Bar(
                    UI.Button("生成脱敏预览", async () => await Preview(), true),
                    copy,
                    save,
                    UI.Button(
                        "清空",
                        () =>
                        {
                            input.Clear();
                            output.Clear();
                            words.Clear();
                            State.Text = "本页内容已清空";
                        }
                    )
                )
            );
            output = UI.Editor(true);
            Add(output, 41);
            foreach (var box in new[] { input, words })
                box.TextChanged += (s, e) => InvalidatePreview();
            foreach (var c in new[] { phone, mail, id, ip })
                c.CheckedChanged += (s, e) => InvalidatePreview();
            copy.Enabled = save.Enabled = false;
        }

        static CheckBox Choice(string name, bool enabled)
        {
            return new CheckBox
            {
                Text = name,
                Checked = enabled,
                AutoSize = true,
            };
        }

        void InvalidatePreview()
        {
            output.Clear();
            copy.Enabled = save.Enabled = false;
            State.Text = "编辑完成后可生成预览";
        }

        async Task Preview()
        {
            string text = input.Text,
                custom = words.Text;
            if (String.IsNullOrEmpty(text))
            {
                State.Text = "请先粘贴原文";
                return;
            }
            var selected =
                (phone.Checked ? MaskKinds.Phone : 0)
                | (mail.Checked ? MaskKinds.Mail : 0)
                | (id.Checked ? MaskKinds.Identity : 0)
                | (ip.Checked ? MaskKinds.IPv4 : 0);
            await Run(
                async (t, p) =>
                {
                    var r = await Task.Run(() => TextMask.Apply(text, custom, selected, t), t);
                    output.Text = r.Text;
                    copy.Enabled = save.Enabled = true;
                    return r.Count == 0
                        ? "未匹配到所选格式，请复核预览"
                        : "共替换 "
                            + r.Count
                            + " 处   ·   "
                            + String.Join("，", r.Hits.Select(x => x.Key + " " + x.Value + " 处"));
                }
            );
        }

        void Save()
        {
            var path = UI.SaveAs("脱敏文本.txt", "文本|*.txt");
            if (path == null)
                return;
            var data = new UTF8Encoding(false).GetBytes(output.Text);
            Files.Atomic(path, s => s.Write(data, 0, data.Length), true);
            State.Text = "已导出   ·   " + path;
        }
    }
}
