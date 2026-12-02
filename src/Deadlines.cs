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
    internal static class DueDates
    {
        public static DateTime Next(DateTime original, string repeat, DateTime after)
        {
            int step =
                repeat == "每月" ? 1
                : repeat == "每年" ? 12
                : 0;
            if (step == 0)
                throw new ArgumentException("此项目不重复。");
            DateTime d = original;
            int months = (after.Year - original.Year) * 12 + after.Month - original.Month;
            int cycles = Math.Max(1, months / step);
            d = original.AddMonths(cycles * step);
            if (d.Date <= after.Date)
                d = original.AddMonths((cycles + 1) * step);
            return d;
        }

        internal static string Escape(string s)
        {
            return s.Replace("\\", "\\\\")
                .Replace("\r\n", "\n")
                .Replace("\r", "\n")
                .Replace("\n", "\\n")
                .Replace(";", "\\;")
                .Replace(",", "\\,");
        }

        internal static void Line(StringBuilder sb, string s)
        {
            int used = 0;
            for (int i = 0; i < s.Length; i++)
            {
                int len = Char.IsSurrogatePair(s, i) ? 2 : 1;
                int bytes = Encoding.UTF8.GetByteCount(s.Substring(i, len));
                if (used + bytes > 75)
                {
                    sb.Append("\r\n ");
                    used = 1;
                }
                sb.Append(s, i, len);
                used += bytes;
                i += len - 1;
            }
            sb.Append("\r\n");
        }

        public static DateTime Parse(string s)
        {
            return DateTime.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static string Calendar(IEnumerable<XElement> items, DateTime utc)
        {
            var sb = new StringBuilder();
            Line(sb, "BEGIN:VCALENDAR");
            Line(sb, "VERSION:2.0");
            Line(sb, "PRODID:-//Shijian//Due Dates//ZH-CN");
            Line(sb, "CALSCALE:GREGORIAN");
            foreach (var e in items)
            {
                DateTime due = Parse((string)e.Attribute("due"));
                int days = (int)e.Attribute("lead");
                string title = (string)e.Element("name");
                Line(sb, "BEGIN:VEVENT");
                Line(
                    sb,
                    "UID:" + (string)e.Attribute("id") + "-" + due.ToString("yyyyMMdd") + "@shijian.local"
                );
                Line(sb, "DTSTAMP:" + utc.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'"));
                Line(sb, "DTSTART;VALUE=DATE:" + due.ToString("yyyyMMdd"));
                Line(sb, "DTEND;VALUE=DATE:" + due.AddDays(1).ToString("yyyyMMdd"));
                Line(sb, "SUMMARY:" + Escape(title));
                Line(sb, "DESCRIPTION:" + Escape((string)e.Element("note") ?? ""));
                Line(sb, "BEGIN:VALARM");
                Line(sb, "TRIGGER:" + (days > 0 ? "-P" + days + "D" : "PT0M"));
                Line(sb, "ACTION:DISPLAY");
                Line(sb, "DESCRIPTION:" + Escape(title));
                Line(sb, "END:VALARM");
                Line(sb, "END:VEVENT");
            }
            Line(sb, "END:VCALENDAR");
            return sb.ToString();
        }
    }

    internal class DuePage : Page
    {
        readonly LocalRecordFile store = new LocalRecordFile("deadlines");
        XElement data;
        readonly ListView grid;
        readonly TextBox name,
            note;
        readonly DateTimePicker date;
        readonly NumericUpDown lead;
        readonly ComboBox repeat;
        readonly CheckBox finished;
        string id;
        bool filling,
            dirty;

        public DuePage()
            : base(
                "到期清单",
                "把续费、保修、证件和归还日期放在一起。可将待办日期导入自己的日历，使用日历提醒。"
            )
        {
            finished = new CheckBox
            {
                Text = "显示已完成",
                AutoSize = true,
                Margin = new Padding(6, 9, 0, 0),
            };
            Add(
                UI.Bar(
                    UI.Button(
                        "新建",
                        () =>
                        {
                            if (MayLeave())
                                ShowItem(null);
                        }
                    ),
                    UI.Button("重新载入", Reload),
                    UI.Button("导出待办日历 .ics", Export),
                    finished
                )
            );
            grid = UI.Grid("时间", 105, "状态", 110, "事项", 200, "重复", 70, "备注", 220);
            Add(grid, 100);
            name = new TextBox { Width = 230, MaxLength = 100 };
            note = new TextBox { Width = 290, MaxLength = 1000 };
            date = new DateTimePicker
            {
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "yyyy-MM-dd",
                Width = 135,
            };
            repeat = UI.Combo("一次", "每月", "每年");
            repeat.Width = 83;
            lead = UI.Number(0, 365, 3, 56);
            Add(UI.Bar(UI.Label("事项"), name, UI.Label("日期"), date));
            Add(UI.Bar(UI.Label("备注"), note));
            Add(UI.Bar(repeat, UI.Label("提前"), lead, UI.Label("天提醒")));
            Add(
                UI.Bar(
                    UI.Button("保存事项", Save, true),
                    UI.Button("标记已办理", Complete),
                    UI.Button("删除", Delete)
                )
            );
            grid.ItemSelectionChanged += (s, e) =>
            {
                if (filling || !e.IsSelected || (string)e.Item.Tag == id)
                    return;
                if (MayLeave())
                    ShowItem((string)e.Item.Tag);
                else
                    RefreshList();
            };
            finished.CheckedChanged += (s, e) => RefreshList();
            name.TextChanged += (s, e) => Dirty();
            note.TextChanged += (s, e) => Dirty();
            date.ValueChanged += (s, e) => Dirty();
            repeat.SelectedIndexChanged += (s, e) => Dirty();
            lead.ValueChanged += (s, e) => Dirty();
            Reload();
        }

        void Dirty()
        {
            if (!filling)
                dirty = true;
        }

        bool MayLeave()
        {
            return !dirty
                || MessageBox.Show("放弃当前事项尚未保存的修改？", "到期清单", MessageBoxButtons.YesNo)
                    == DialogResult.Yes;
        }

        public override bool CanClose()
        {
            return MayLeave();
        }

        void Reload()
        {
            if (!MayLeave())
                return;
            data = store.Read();
            ShowItem(null);
            RefreshList();
        }

        XElement Find(XElement root, string key)
        {
            return root.Elements("item").FirstOrDefault(e => (string)e.Attribute("id") == key);
        }

        void ShowItem(string key)
        {
            filling = true;
            try
            {
                id = key;
                var e = Find(data, key);
                name.Text = e == null ? "" : (string)e.Element("name");
                note.Text = e == null ? "" : (string)e.Element("note");
                date.Value = e == null ? DateTime.Today : DueDates.Parse((string)e.Attribute("due"));
                lead.Value = e == null ? 3 : (int)e.Attribute("lead");
                repeat.SelectedItem = e == null ? "一次" : (string)e.Attribute("repeat");
                foreach (ListViewItem row in grid.Items)
                    row.Selected = (string)row.Tag == id;
                dirty = false;
            }
            finally
            {
                filling = false;
            }
        }

        void RefreshList()
        {
            filling = true;
            int overdue = 0,
                soon = 0;
            grid.BeginUpdate();
            try
            {
                grid.Items.Clear();
                foreach (
                    var e in data.Elements("item")
                        .OrderBy(x => (bool)x.Attribute("done"))
                        .ThenBy(x => (string)x.Attribute("due"))
                )
                {
                    bool done = (bool)e.Attribute("done");
                    if (done && !finished.Checked)
                        continue;
                    int days = (DueDates.Parse((string)e.Attribute("due")) - DateTime.Today).Days;
                    string state =
                        done ? "已完成"
                        : days < 0 ? "逾期 " + (-days) + " 天"
                        : days == 0 ? "今天到期"
                        : days + " 天后";
                    if (!done && days < 0)
                        overdue++;
                    if (!done && days >= 0 && days <= (int)e.Attribute("lead"))
                        soon++;
                    var key = (string)e.Attribute("id");
                    UI.AddRow(
                        grid,
                        key,
                        (string)e.Attribute("due"),
                        state,
                        (string)e.Element("name"),
                        (string)e.Attribute("repeat"),
                        (string)e.Element("note")
                    );
                    var row = grid.Items[grid.Items.Count - 1];
                    row.Selected = key == id;
                    if (!done && days < 0)
                        row.ForeColor = System.Drawing.Color.Firebrick;
                    else if (!done && days <= (int)e.Attribute("lead"))
                        row.ForeColor = UI.Green;
                }
            }
            finally
            {
                grid.EndUpdate();
                filling = false;
            }
            State.Text = overdue + " 项逾期   ·   " + soon + " 项进入提醒期";
        }

        void Save()
        {
            if (String.IsNullOrWhiteSpace(name.Text))
            {
                State.Text = "请填写事项名称";
                return;
            }
            var next = new XElement(data);
            string key = id ?? Guid.NewGuid().ToString("N");
            var old = Find(next, key);
            string d = date.Value.ToString("yyyy-MM-dd");
            string anchor =
                old != null
                && (string)old.Attribute("due") == d
                && (string)old.Attribute("repeat") == repeat.Text
                    ? (string)old.Attribute("anchor")
                    : d;
            var item = new XElement(
                "item",
                new XAttribute("id", key),
                new XAttribute("due", d),
                new XAttribute("anchor", anchor),
                new XAttribute("repeat", repeat.Text),
                new XAttribute("lead", (int)lead.Value),
                new XAttribute("done", false),
                new XElement("name", name.Text.Trim()),
                new XElement("note", note.Text.Trim())
            );
            if (old == null)
                next.Add(item);
            else
                old.ReplaceWith(item);
            store.Write(next);
            data = next;
            ShowItem(key);
            RefreshList();
        }

        void Complete()
        {
            if (id == null)
            {
                State.Text = "请先选择一项已保存的事项";
                return;
            }
            if (dirty)
            {
                State.Text = "请先保存正在编辑的事项";
                return;
            }
            var next = new XElement(data);
            var e = Find(next, id);
            if ((bool)e.Attribute("done"))
                return;
            if ((string)e.Attribute("repeat") == "一次")
                e.SetAttributeValue("done", true);
            else
            {
                var due = DueDates.Parse((string)e.Attribute("due"));
                var after = due > DateTime.Today ? due : DateTime.Today;
                var upcoming = DueDates.Next(
                    DueDates.Parse((string)e.Attribute("anchor")),
                    (string)e.Attribute("repeat"),
                    after
                );
                e.SetAttributeValue("due", upcoming.ToString("yyyy-MM-dd"));
            }
            store.Write(next);
            data = next;
            ShowItem(null);
            RefreshList();
        }

        void Delete()
        {
            if (
                id == null
                || MessageBox.Show("删除当前到期事项？", "到期清单", MessageBoxButtons.YesNo)
                    != DialogResult.Yes
            )
                return;
            var next = new XElement(data);
            Find(next, id).Remove();
            store.Write(next);
            data = next;
            ShowItem(null);
            RefreshList();
        }

        void Export()
        {
            var items = data.Elements("item").Where(e => !(bool)e.Attribute("done")).ToList();
            if (items.Count == 0)
            {
                State.Text = "当前没有待办日期";
                return;
            }
            var path = UI.SaveAs("到期提醒.ics", "日历文件|*.ics");
            if (path == null)
                return;
            var bytes = new UTF8Encoding(false).GetBytes(DueDates.Calendar(items, DateTime.UtcNow));
            Files.Atomic(path, s => s.Write(bytes, 0, bytes.Length), true);
            State.Text = "已导出 " + items.Count + " 项的下一次日期，可导入日历   ·   " + path;
        }
    }
}
