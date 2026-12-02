using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Shijian
{
    internal class City
    {
        public string Name;
        public TimeZoneInfo Zone;

        public City(string name, string windowsId)
        {
            Name = name;
            Zone = TimeZoneInfo.FindSystemTimeZoneById(windowsId);
        }

        public override string ToString()
        {
            return Name;
        }
    }

    internal static class Meetings
    {
        public static List<City> Cities()
        {
            var list = new List<City>();
            string[,] map =
            {
                { "北京", "China Standard Time" },
                { "上海", "China Standard Time" },
                { "香港", "China Standard Time" },
                { "新加坡", "Singapore Standard Time" },
                { "东京", "Tokyo Standard Time" },
                { "首尔", "Korea Standard Time" },
                { "新德里", "India Standard Time" },
                { "迪拜", "Arabian Standard Time" },
                { "伦敦", "GMT Standard Time" },
                { "柏林", "W. Europe Standard Time" },
                { "巴黎", "Romance Standard Time" },
                { "悉尼", "AUS Eastern Standard Time" },
                { "奥克兰", "New Zealand Standard Time" },
                { "纽约", "Eastern Standard Time" },
                { "多伦多", "Eastern Standard Time" },
                { "芝加哥", "Central Standard Time" },
                { "洛杉矶", "Pacific Standard Time" },
                { "温哥华", "Pacific Standard Time" },
                { "UTC", "UTC" },
            };
            for (int i = 0; i < map.GetLength(0); i++)
            {
                try
                {
                    list.Add(new City(map[i, 0], map[i, 1]));
                }
                catch (TimeZoneNotFoundException) { }
            }
            return list;
        }

        public static DateTime Utc(DateTime wall, TimeZoneInfo tz, bool later)
        {
            wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
            if (tz.IsInvalidTime(wall))
                throw new ArgumentException("当地因夏令时跳时没有这个时刻，请调整时间。");
            if (tz.IsAmbiguousTime(wall))
            {
                var offsets = tz.GetAmbiguousTimeOffsets(wall);
                return new DateTimeOffset(wall, later ? offsets.Min() : offsets.Max()).UtcDateTime;
            }
            return TimeZoneInfo.ConvertTimeToUtc(wall, tz);
        }

        public static List<DateTime> Slots(
            DateTime after,
            TimeZoneInfo basis,
            IEnumerable<City> cities,
            int minutes,
            int from,
            int to,
            bool weekdays
        )
        {
            if (from >= to)
                throw new ArgumentException("可开会的结束小时须晚于开始小时。");
            var locations = cities.Select(c => c.Zone).Concat(new[] { basis }).Distinct().ToList();
            var result = new List<DateTime>();
            DateTime previous = DateTime.MinValue;
            long step = TimeSpan.TicksPerMinute * 15;
            DateTime first = new DateTime(((after.Ticks + step - 1) / step) * step, DateTimeKind.Utc);
            DateTime limit = first.AddDays(7);
            for (var utc = first; utc < limit; utc = utc.AddMinutes(15))
            {
                DateTime local = TimeZoneInfo.ConvertTimeFromUtc(utc, basis);
                if (local.Date == previous)
                    continue;
                bool ok = locations.All(z =>
                {
                    DateTime a = TimeZoneInfo.ConvertTimeFromUtc(utc, z),
                        end = TimeZoneInfo.ConvertTimeFromUtc(utc.AddMinutes(minutes).AddTicks(-1), z);
                    return a.Date == end.Date
                        && a.Hour >= from
                        && end.Hour < to
                        && (
                            !weekdays || (a.DayOfWeek != DayOfWeek.Saturday && a.DayOfWeek != DayOfWeek.Sunday)
                        );
                });
                if (ok)
                {
                    result.Add(utc);
                    previous = local.Date;
                }
            }
            return result;
        }

        public static string Calendar(DateTime utc, int minutes, string title)
        {
            var s = new StringBuilder();
            foreach (
                var line in new[]
                {
                    "BEGIN:VCALENDAR",
                    "VERSION:2.0",
                    "PRODID:-//Shijian//Meeting//ZH-CN",
                    "BEGIN:VEVENT",
                    "UID:" + Guid.NewGuid().ToString("N") + "@shijian.local",
                    "DTSTAMP:" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'"),
                    "DTSTART:" + utc.ToString("yyyyMMdd'T'HHmmss'Z'"),
                    "DTEND:" + utc.AddMinutes(minutes).ToString("yyyyMMdd'T'HHmmss'Z'"),
                    "SUMMARY:" + DueDates.Escape(title),
                    "END:VEVENT",
                    "END:VCALENDAR",
                }
            )
                DueDates.Line(s, line);
            return s.ToString();
        }
    }

    internal class ZonePage : Page
    {
        readonly List<City> cities = Meetings.Cities();
        readonly ComboBox basis;
        readonly CheckedListBox participants;
        readonly DateTimePicker when;
        readonly CheckBox later,
            days;
        readonly NumericUpDown length,
            from,
            to;
        readonly ListView times,
            slots;
        readonly TextBox title;
        string copyText = "";

        public ZonePage()
            : base(
                "跨时区约时间",
                "按系统时区规则换算城市时间，也可找未来七天各方都方便的时段。双击一个候选时段即可采用。"
            )
        {
            basis = UI.Combo();
            basis.Width = 110;
            basis.Items.AddRange(cities.Cast<object>().ToArray());
            basis.SelectedIndex = 0;
            when = new DateTimePicker
            {
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "yyyy-MM-dd HH:mm",
                Width = 192,
                ShowUpDown = true,
                Value = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, cities[0].Zone),
            };
            length = UI.Number(1, 480, 30, 60);
            Add(UI.Bar(UI.Label("基准城市"), basis, when, UI.Label("时长 分"), length));
            later = new CheckBox { Text = "重叠时刻取较晚一次", AutoSize = true };
            later.Visible = false;
            title = new TextBox
            {
                Text = "跨时区会议",
                Width = 180,
                MaxLength = 150,
            };
            Add(UI.Bar(UI.Label("标题"), title, later));
            participants = new CheckedListBox
            {
                Dock = DockStyle.Fill,
                CheckOnClick = true,
                IntegralHeight = false,
            };
            foreach (var city in cities)
                participants.Items.Add(city, city.Name == "北京" || city.Name == "伦敦");
            times = UI.Grid("城市", 90, "当地开始", 180, "当地结束", 180, "UTC 偏移", 105);
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 1,
                ColumnCount = 2,
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 75));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            table.Controls.Add(participants, 0, 0);
            table.Controls.Add(times, 1, 0);
            Add(table, 53);
            Add(
                UI.Bar(
                    UI.Button("换算", ConvertNow, true),
                    UI.Button(
                        "复制各地时间",
                        () =>
                        {
                            ConvertNow();
                            Copy(copyText);
                        }
                    ),
                    UI.Button("保存日历邀请", Save)
                )
            );
            from = UI.Number(0, 23, 9, 50);
            to = UI.Number(1, 24, 18, 50);
            days = new CheckBox
            {
                Text = "仅周一至周五",
                AutoSize = true,
                Checked = true,
                Margin = new Padding(0, 9, 5, 0),
            };
            Add(
                UI.Bar(
                    UI.Label("各方当地"),
                    from,
                    UI.Label("时至"),
                    to,
                    UI.Label("时"),
                    days,
                    UI.Button("找共同空档", Suggest)
                )
            );
            slots = UI.Grid("基准城市的候选时间", 270, "时长", 120);
            Add(slots, 47);
            slots.DoubleClick += (s, e) =>
            {
                if (slots.SelectedItems.Count == 0)
                    return;
                var utc = (DateTime)slots.SelectedItems[0].Tag;
                var tz = ((City)basis.SelectedItem).Zone;
                var local = TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
                when.Value = local;
                later.Checked = tz.IsAmbiguousTime(local) && Meetings.Utc(local, tz, true) == utc;
                ConvertNow();
            };
            when.ValueChanged += (s, e) => InvalidateTimes();
            basis.SelectedIndexChanged += (s, e) => InvalidateTimes();
            length.ValueChanged += (s, e) => InvalidateTimes();
            participants.ItemCheck += (s, e) => InvalidateTimes();
            later.CheckedChanged += (s, e) => InvalidateTimes();
            from.ValueChanged += (s, e) => slots.Items.Clear();
            to.ValueChanged += (s, e) => slots.Items.Clear();
            days.CheckedChanged += (s, e) => slots.Items.Clear();
            ConvertNow();
        }

        void InvalidateTimes()
        {
            if (slots != null)
                slots.Items.Clear();
            times.Items.Clear();
            copyText = "";
            var zone = ((City)basis.SelectedItem).Zone;
            later.Visible = zone.IsAmbiguousTime(DateTime.SpecifyKind(when.Value, DateTimeKind.Unspecified));
            State.Text = "点击「换算」查看最新结果";
        }

        DateTime Instant()
        {
            var time = when.Value;
            return Meetings.Utc(
                new DateTime(time.Year, time.Month, time.Day, time.Hour, time.Minute, 0),
                ((City)basis.SelectedItem).Zone,
                later.Checked
            );
        }

        List<City> People()
        {
            return new[] { (City)basis.SelectedItem }
                .Concat(participants.CheckedItems.Cast<City>())
                .Distinct()
                .ToList();
        }

        void ConvertNow()
        {
            var utc = Instant();
            times.Items.Clear();
            var sb = new StringBuilder();
            sb.AppendLine(title.Text);
            foreach (var city in People())
            {
                var a = TimeZoneInfo.ConvertTimeFromUtc(utc, city.Zone);
                var b = TimeZoneInfo.ConvertTimeFromUtc(utc.AddMinutes((int)length.Value), city.Zone);
                var offset = city.Zone.GetUtcOffset(utc);
                string tz =
                    "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm");
                UI.AddRow(
                    times,
                    city,
                    city.Name,
                    a.ToString("MM-dd ddd HH:mm"),
                    b.ToString("MM-dd ddd HH:mm"),
                    tz
                );
                sb.AppendLine(
                    city.Name
                        + "   "
                        + a.ToString("yyyy-MM-dd HH:mm")
                        + " – "
                        + b.ToString(a.Date == b.Date ? "HH:mm" : "yyyy-MM-dd HH:mm")
                        + "   "
                        + tz
                );
            }
            copyText = sb.ToString();
            State.Text = "已换算 " + times.Items.Count + " 个城市";
        }

        void Suggest()
        {
            var utc = Instant();
            var city = (City)basis.SelectedItem;
            var list = Meetings.Slots(
                utc,
                city.Zone,
                People(),
                (int)length.Value,
                (int)from.Value,
                (int)to.Value,
                days.Checked
            );
            slots.Items.Clear();
            foreach (var t in list)
                UI.AddRow(
                    slots,
                    t,
                    TimeZoneInfo.ConvertTimeFromUtc(t, city.Zone).ToString("yyyy-MM-dd ddd HH:mm"),
                    length.Value + " 分钟"
                );
            State.Text =
                list.Count == 0
                    ? "七天内没有共同空档，可放宽各方可开会的小时范围"
                    : "找到 " + list.Count + " 个候选时段，每天列出最早的一次";
        }

        void Save()
        {
            var utc = Instant();
            var file = UI.SaveAs("会议邀请.ics", "日历文件|*.ics");
            if (file == null)
                return;
            var b = Encoding.UTF8.GetBytes(Meetings.Calendar(utc, (int)length.Value, title.Text));
            Files.Atomic(file, s => s.Write(b, 0, b.Length), true);
            State.Text = "日历文件已导出   ·   " + file;
        }
    }
}
