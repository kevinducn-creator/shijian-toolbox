using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Xml.Linq;

namespace Shijian
{
    internal static class WeeklyNotes
    {
        public static readonly string[] Kinds = { "工作进展", "待推进", "需要协助" };

        public static DateTime Monday(DateTime d)
        {
            return d.Date.AddDays(-((int)d.DayOfWeek + 6) % 7);
        }

        static string Key(DateTime d)
        {
            return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static XElement Entry(
            string id,
            DateTime day,
            string project,
            string kind,
            string text,
            int minutes
        )
        {
            if (String.IsNullOrWhiteSpace(project) || String.IsNullOrWhiteSpace(text))
                throw new ArgumentException("请填写项目和事项。");
            if (!Kinds.Contains(kind) || minutes < 0 || minutes > 1440)
                throw new ArgumentException("无效的事项类型或时长。");
            return new XElement(
                "entry",
                new XAttribute("id", id),
                new XAttribute("date", Key(day)),
                new XAttribute("project", project.Trim()),
                new XAttribute("kind", kind),
                new XAttribute("minutes", minutes),
                text.Trim()
            );
        }

        public static List<XElement> Within(XElement data, DateTime week)
        {
            string start = Key(Monday(week)),
                end = Key(Monday(week).AddDays(6));
            return data.Elements("entry")
                .Where(e =>
                    String.CompareOrdinal((string)e.Attribute("date"), start) >= 0
                    && String.CompareOrdinal((string)e.Attribute("date"), end) <= 0
                )
                .OrderBy(e => (string)e.Attribute("date"))
                .ToList();
        }

        public static string Duration(int minutes)
        {
            return minutes < 60
                ? minutes + " 分钟"
                : minutes / 60 + " 小时" + (minutes % 60 > 0 ? " " + minutes % 60 + " 分钟" : "");
        }

        public static string Make(XElement data, XElement focus, DateTime week, bool dates)
        {
            var start = Monday(week);
            var entries = Within(data, week);
            var lines = new List<string> { "# 工作周报 · " + Key(start) + " 至 " + Key(start.AddDays(6)), "" };
            foreach (string kind in Kinds)
            {
                var group = entries
                    .Where(e => (string)e.Attribute("kind") == kind)
                    .GroupBy(e => (string)e.Attribute("project"))
                    .ToList();
                if (group.Count == 0)
                    continue;
                lines.Add("## " + kind);
                foreach (var project in group)
                {
                    lines.Add("");
                    lines.Add("### " + project.Key);
                    foreach (var e in project)
                    {
                        string day = dates ? ((string)e.Attribute("date")).Substring(5) + " · " : "";
                        lines.Add(
                            "- "
                                + day
                                + e.Value.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n  ")
                        );
                    }
                }
                lines.Add("");
            }
            var work = entries
                .Where(e => (int)e.Attribute("minutes") > 0)
                .GroupBy(e => (string)e.Attribute("project"))
                .OrderByDescending(g => g.Sum(e => (int)e.Attribute("minutes")))
                .ToList();
            if (work.Count > 0)
            {
                lines.Add("## 已记工时");
                lines.Add("");
                foreach (var g in work)
                    lines.Add("- " + g.Key + " · " + Duration(g.Sum(e => (int)e.Attribute("minutes"))));
                lines.Add("");
                lines.Add("合计 " + Duration(work.Sum(g => g.Sum(e => (int)e.Attribute("minutes")))));
                lines.Add("");
            }
            if (focus != null)
            {
                var sessions = focus
                    .Elements("session")
                    .Where(s => (string)s.Attribute("kind") == "专注")
                    .Where(s =>
                    {
                        var local = new DateTime((long)s.Attribute("end"), DateTimeKind.Utc).ToLocalTime().Date;
                        return local >= start && local < start.AddDays(7);
                    })
                    .ToList();
                if (sessions.Count > 0)
                {
                    lines.Add("## 专注计时记录");
                    lines.Add("");
                    lines.Add(
                        sessions.Count
                            + " 轮，共 "
                            + Duration(sessions.Sum(s => (int)s.Attribute("minutes")))
                            + "。"
                    );
                    lines.Add("");
                }
            }
            if (lines.Count == 2)
                lines.Add("本周还没有记录。");
            return String.Join(Environment.NewLine, lines).TrimEnd();
        }
    }

    internal sealed class WeeklyPage : Page
    {
        readonly LocalRecordFile store = new LocalRecordFile("worklog");
        XElement data;
        readonly TabControl tabs;
        readonly DateTimePicker week,
            day;
        readonly ListView list;
        readonly TextBox project,
            body,
            report;
        readonly ComboBox kind;
        readonly NumericUpDown minutes;
        readonly CheckBox dates,
            focus;
        string current;
        bool filling,
            dirty;

        public WeeklyPage()
            : base(
                "工作流水与周报",
                "每天留一条进展、待办或求助事项，周末按项目生成周报。工时和专注计时分别统计，方便核对。"
            )
        {
            data = store.Read();
            tabs = new TabControl { Dock = DockStyle.Fill };
            var edit = new TabPage("记工作流水");
            var summary = new TabPage("周报预览");
            tabs.TabPages.AddRange(new[] { edit, summary });
            week = Picker();
            Add(
                UI.Bar(
                    UI.Button("上一周", () => ShiftWeek(-7)),
                    week,
                    UI.Button("下一周", () => ShiftWeek(7)),
                    UI.Button("回本周", () => week.Value = DateTime.Today)
                )
            );
            var write = Column();
            list = UI.Grid("日期", 100, "项目", 150, "类别", 90, "事项", 395);
            Row(write, list, 43);
            day = Picker();
            project = new TextBox { Width = 180, MaxLength = 80 };
            kind = UI.Combo(WeeklyNotes.Kinds);
            kind.Width = 100;
            minutes = UI.Number(0, 1440, 0, 65);
            Row(write, UI.Bar(UI.Label("日期"), day, UI.Label("项目"), project, kind));
            Row(write, UI.Bar(UI.Label("投入分钟（可留 0）"), minutes));
            body = UI.Editor();
            body.MaxLength = 5000;
            body.WordWrap = true;
            body.ScrollBars = ScrollBars.Vertical;
            Row(write, body, 57);
            Row(
                write,
                UI.Bar(
                    UI.Button("保存记录", Save, true),
                    UI.Button(
                        "新建一条",
                        () =>
                        {
                            if (MayLeave())
                                Edit(null);
                        }
                    ),
                    UI.Button("删除所选", Remove)
                )
            );
            edit.Controls.Add(write);
            var read = Column();
            dates = new CheckBox
            {
                Text = "写入具体日期",
                Checked = true,
                AutoSize = true,
            };
            focus = new CheckBox { Text = "附上本周专注计时", AutoSize = true };
            Row(
                read,
                UI.Bar(
                    dates,
                    focus,
                    UI.Button("复制周报", () => Copy(report.Text), true),
                    UI.Button("导出 Markdown", Export)
                )
            );
            report = UI.Editor(true);
            report.WordWrap = true;
            report.ScrollBars = ScrollBars.Vertical;
            Row(read, report, 100);
            summary.Controls.Add(read);
            Add(tabs, 100);
            week.ValueChanged += (s, e) =>
            {
                Populate();
                if (tabs.SelectedIndex == 1)
                    Render();
            };
            tabs.SelectedIndexChanged += (s, e) =>
            {
                if (tabs.SelectedIndex == 1)
                    Render();
            };
            list.ItemSelectionChanged += (s, e) =>
            {
                if (filling || !e.IsSelected)
                    return;
                var entry = (XElement)e.Item.Tag;
                if ((string)entry.Attribute("id") != current && MayLeave())
                    Edit(entry);
            };
            day.ValueChanged += (s, e) => Changed();
            kind.SelectedIndexChanged += (s, e) => Changed();
            minutes.ValueChanged += (s, e) => Changed();
            project.TextChanged += (s, e) => Changed();
            body.TextChanged += (s, e) => Changed();
            dates.CheckedChanged += (s, e) => Render();
            focus.CheckedChanged += (s, e) => Render();
            Edit(null);
            Populate();
        }

        static DateTimePicker Picker()
        {
            return new DateTimePicker
            {
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "yyyy-MM-dd",
                Width = 126,
                MinDate = new DateTime(1900, 1, 8),
                MaxDate = new DateTime(9998, 12, 20),
            };
        }

        static TableLayoutPanel Column()
        {
            var p = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                Padding = new Padding(7),
            };
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return p;
        }

        static void Row(TableLayoutPanel p, Control c, float share = 0)
        {
            int row = p.RowCount++;
            p.RowStyles.Add(new RowStyle(share == 0 ? SizeType.AutoSize : SizeType.Percent, share));
            p.Controls.Add(c, 0, row);
        }

        void ShiftWeek(int n)
        {
            var next = week.Value.AddDays(n);
            if (next >= week.MinDate && next <= week.MaxDate)
                week.Value = next;
        }

        void Changed()
        {
            if (!filling)
                dirty = true;
        }

        bool MayLeave()
        {
            return !dirty
                || MessageBox.Show("放弃尚未保存的这条流水？", "工作流水", MessageBoxButtons.YesNo)
                    == DialogResult.Yes;
        }

        public override bool CanClose()
        {
            return MayLeave();
        }

        void Edit(XElement e)
        {
            filling = true;
            try
            {
                current = e == null ? null : (string)e.Attribute("id");
                day.Value =
                    e == null
                        ? week.Value
                        : DateTime.ParseExact(
                            (string)e.Attribute("date"),
                            "yyyy-MM-dd",
                            CultureInfo.InvariantCulture
                        );
                project.Text = e == null ? "" : (string)e.Attribute("project");
                kind.SelectedIndex =
                    e == null ? 0 : Array.IndexOf(WeeklyNotes.Kinds, (string)e.Attribute("kind"));
                minutes.Value = e == null ? 0 : (int)e.Attribute("minutes");
                body.Text = e == null ? "" : e.Value;
                dirty = false;
            }
            finally
            {
                filling = false;
            }
        }

        void Populate()
        {
            filling = true;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var e in WeeklyNotes.Within(data, week.Value).AsEnumerable().Reverse())
                {
                    UI.AddRow(
                        list,
                        e,
                        (string)e.Attribute("date"),
                        (string)e.Attribute("project"),
                        (string)e.Attribute("kind"),
                        e.Value.Replace("\r", " ").Replace("\n", " ")
                    );
                    if ((string)e.Attribute("id") == current)
                        list.Items[list.Items.Count - 1].Selected = true;
                }
            }
            finally
            {
                list.EndUpdate();
                filling = false;
            }
            var m = WeeklyNotes.Monday(week.Value);
            State.Text =
                m.ToString("yyyy-MM-dd")
                + " 至 "
                + m.AddDays(6).ToString("MM-dd")
                + "   ·   "
                + list.Items.Count
                + " 条记录";
        }

        void Save()
        {
            if (String.IsNullOrWhiteSpace(project.Text) || String.IsNullOrWhiteSpace(body.Text))
            {
                State.Text = "请填写项目和事项";
                return;
            }
            string id = current ?? Guid.NewGuid().ToString("N");
            var e = WeeklyNotes.Entry(id, day.Value, project.Text, kind.Text, body.Text, (int)minutes.Value);
            var next = new XElement(data);
            var old = next.Elements("entry").FirstOrDefault(x => (string)x.Attribute("id") == id);
            if (old == null)
                next.Add(e);
            else
                old.ReplaceWith(e);
            store.Write(next);
            data = next;
            dirty = false;
            current = id;
            week.Value = day.Value;
            Populate();
            State.Text = "已保存本条流水";
        }

        void Remove()
        {
            if (
                current == null
                || MessageBox.Show("删除当前选中的工作流水？", "工作流水", MessageBoxButtons.YesNo)
                    != DialogResult.Yes
            )
                return;
            var next = new XElement(data);
            next.Elements("entry").Where(x => (string)x.Attribute("id") == current).Remove();
            store.Write(next);
            data = next;
            Edit(null);
            Populate();
        }

        void Render()
        {
            report.Text = WeeklyNotes.Make(
                data,
                focus.Checked ? new LocalRecordFile("focus").Read() : null,
                week.Value,
                dates.Checked
            );
        }

        void Export()
        {
            var path = UI.SaveAs(
                "工作周报_" + WeeklyNotes.Monday(week.Value).ToString("yyyyMMdd") + ".md",
                "Markdown|*.md"
            );
            if (path == null)
                return;
            var bytes = new UTF8Encoding(false).GetBytes(report.Text);
            Files.Atomic(path, s => s.Write(bytes, 0, bytes.Length), true);
            State.Text = "已导出   ·   " + path;
        }
    }
}
