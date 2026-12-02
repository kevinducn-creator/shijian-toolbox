using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Media;
using System.Windows.Forms;
using System.Xml.Linq;

namespace Shijian
{
    internal enum ClockState
    {
        Idle,
        Running,
        Paused,
    }

    internal class FocusClock
    {
        public ClockState State;
        public string Topic = "",
            Kind = "专注";
        public int Minutes = 25;
        public DateTime EndUtc;
        public TimeSpan Paused;

        public void Start(DateTime now, string topic, string kind, int minutes)
        {
            if (minutes < 1 || minutes > 360)
                throw new ArgumentOutOfRangeException("minutes");
            Topic = topic.Trim();
            Kind = kind;
            Minutes = minutes;
            EndUtc = now.AddMinutes(minutes);
            State = ClockState.Running;
        }

        public TimeSpan Left(DateTime now)
        {
            var span =
                State == ClockState.Running ? EndUtc - now
                : State == ClockState.Paused ? Paused
                : TimeSpan.FromMinutes(Minutes);
            return span < TimeSpan.Zero ? TimeSpan.Zero : span;
        }

        public void Pause(DateTime now)
        {
            if (State != ClockState.Running)
                return;
            Paused = Left(now);
            State = ClockState.Paused;
        }

        public void Resume(DateTime now)
        {
            if (State != ClockState.Paused)
                return;
            EndUtc = now + Paused;
            State = ClockState.Running;
        }

        public XElement Serialize()
        {
            return new XElement(
                "clock",
                new XAttribute("state", State),
                new XAttribute("kind", Kind),
                new XAttribute("minutes", Minutes),
                new XAttribute("end", EndUtc.Ticks),
                new XAttribute("remaining", Paused.Ticks),
                new XElement("topic", Topic)
            );
        }

        public static FocusClock Restore(XElement x)
        {
            if (x == null)
                return new FocusClock();
            return new FocusClock
            {
                State = (ClockState)Enum.Parse(typeof(ClockState), (string)x.Attribute("state")),
                Topic = (string)x.Element("topic") ?? "",
                Kind = (string)x.Attribute("kind") ?? "专注",
                Minutes = (int)x.Attribute("minutes"),
                EndUtc = new DateTime((long)x.Attribute("end"), DateTimeKind.Utc),
                Paused = TimeSpan.FromTicks((long)x.Attribute("remaining")),
            };
        }
    }

    internal class FocusPage : Page
    {
        readonly LocalRecordFile file = new LocalRecordFile("focus");
        XElement data;
        FocusClock clock;
        readonly Timer tick;
        readonly TextBox topic;
        readonly NumericUpDown minutes;
        readonly ComboBox kind;
        readonly Label display;
        readonly Button action,
            stop;
        readonly ListView history;
        readonly CheckBox sound;
        NotifyIcon tray;

        public FocusPage()
            : base(
                "专注计时",
                "给手头这件事留一段完整时间。切换工具或最小化仍会计时，关闭后下次打开本页可恢复记录。"
            )
        {
            data = file.Read();
            clock = FocusClock.Restore(data.Element("clock"));
            topic = new TextBox
            {
                Width = 270,
                Text = clock.Topic,
                MaxLength = 200,
            };
            kind = UI.Combo("专注", "休息");
            kind.Width = 90;
            kind.SelectedIndex = clock.Kind == "休息" ? 1 : 0;
            minutes = UI.Number(1, 360, Math.Max(1, Math.Min(360, clock.Minutes)), 68);
            kind.SelectedIndexChanged += (s, e) =>
            {
                if (clock.State == ClockState.Idle)
                    minutes.Value = kind.SelectedIndex == 1 ? 5 : 25;
            };
            Add(UI.Bar(UI.Label("事项"), topic, kind, minutes, UI.Label("分钟")));
            display = new Label
            {
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 44f, FontStyle.Bold),
                ForeColor = UI.Green,
            };
            Add(display, 48);
            action = UI.Button("开始", Press, true);
            stop = UI.Button("结束本轮", Stop);
            sound = new CheckBox
            {
                Text = "结束时响铃",
                Checked = true,
                AutoSize = true,
                Margin = new Padding(0, 9, 6, 0),
            };
            Add(UI.Bar(action, stop, sound));
            Add(UI.Label("最近完成", 10, true));
            history = UI.Grid("完成时间", 165, "类型", 65, "时长", 85, "事项", 300);
            Add(history, 52);
            tick = new Timer { Interval = 500 };
            tick.Tick += (s, e) => Tick();
            minutes.ValueChanged += (s, e) => PaintClock();
            RefreshHistory();
            PaintClock();
            tick.Start();
            Disposed += (s, e) =>
            {
                tick.Dispose();
                if (tray != null)
                    tray.Dispose();
            };
        }

        public override string LiveStatus
        {
            get
            {
                return clock.State == ClockState.Running ? clock.Kind + " " + display.Text : base.LiveStatus;
            }
        }

        void RefreshHistory()
        {
            history.Items.Clear();
            foreach (var item in data.Elements("session").Reverse().Take(100))
            {
                DateTime done = new DateTime((long)item.Attribute("end"), DateTimeKind.Utc).ToLocalTime();
                UI.AddRow(
                    history,
                    null,
                    done.ToString("MM-dd HH:mm"),
                    (string)item.Attribute("kind"),
                    (string)item.Attribute("minutes") + " 分钟",
                    item.Value
                );
            }
        }

        void Persist(XElement session = null)
        {
            var next = new XElement(data);
            var previous = next.Element("clock");
            if (previous != null)
                previous.Remove();
            next.AddFirst(clock.Serialize());
            if (session != null)
                next.Add(session);
            try
            {
                file.Write(next);
                data = next;
            }
            catch
            {
                clock = FocusClock.Restore(data.Element("clock"));
                PaintClock();
                throw;
            }
        }

        void Press()
        {
            DateTime now = DateTime.UtcNow;
            if (clock.State == ClockState.Running && clock.Left(now) == TimeSpan.Zero)
            {
                Tick();
                return;
            }
            if (clock.State == ClockState.Idle)
                clock.Start(now, topic.Text, kind.Text, (int)minutes.Value);
            else if (clock.State == ClockState.Paused)
                clock.Resume(now);
            else
                clock.Pause(now);
            Persist();
            PaintClock();
        }

        void Stop()
        {
            if (clock.State == ClockState.Idle)
                return;
            if (
                MessageBox.Show("结束当前计时？本轮将不计入完成记录。", "专注计时", MessageBoxButtons.YesNo)
                != DialogResult.Yes
            )
                return;
            clock.State = ClockState.Idle;
            Persist();
            PaintClock();
        }

        void Tick()
        {
            if (clock.State == ClockState.Running && clock.Left(DateTime.UtcNow) == TimeSpan.Zero)
            {
                var session = new XElement(
                    "session",
                    new XAttribute("end", clock.EndUtc.Ticks),
                    new XAttribute("kind", clock.Kind),
                    new XAttribute("minutes", clock.Minutes),
                    clock.Topic
                );
                clock.State = ClockState.Idle;
                try
                {
                    Persist(session);
                }
                catch (Exception ex)
                {
                    tick.Stop();
                    State.Text = ex.Message;
                    return;
                }
                RefreshHistory();
                if (sound.Checked)
                    SystemSounds.Asterisk.Play();
                if (tray == null)
                {
                    tray = new NotifyIcon
                    {
                        Icon = SystemIcons.Information,
                        Text = "拾简 · 专注计时",
                        Visible = true,
                    };
                    tray.DoubleClick += (s, e) =>
                    {
                        var f = FindForm();
                        if (f != null)
                        {
                            f.WindowState = FormWindowState.Normal;
                            f.Activate();
                        }
                    };
                }
                tray.ShowBalloonTip(
                    5000,
                    clock.Kind + "时间到",
                    clock.Topic.Length == 0 ? "本轮已记录。" : clock.Topic,
                    ToolTipIcon.Info
                );
                State.Text = "已完成本轮 " + clock.Minutes + " 分钟" + clock.Kind;
            }
            PaintClock();
        }

        void PaintClock()
        {
            if (display == null)
                return;
            bool idle = clock.State == ClockState.Idle;
            TimeSpan ts = idle ? TimeSpan.FromMinutes((double)minutes.Value) : clock.Left(DateTime.UtcNow);
            int seconds = (int)Math.Ceiling(ts.TotalSeconds);
            display.Text = (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
            action.Text =
                idle ? "开始计时"
                : clock.State == ClockState.Running ? "暂停"
                : "继续";
            stop.Enabled = !idle;
            minutes.Enabled = topic.Enabled = kind.Enabled = idle;
            if (!idle)
                State.Text =
                    clock.State == ClockState.Paused
                        ? "已暂停"
                        : "本轮预计 " + clock.EndUtc.ToLocalTime().ToString("HH:mm") + " 结束";
        }
    }
}
