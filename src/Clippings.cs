using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Shijian
{
    internal static class Clips
    {
        public static string Join(IEnumerable<string> entries, int mode)
        {
            var items = entries.ToList();
            if (mode == 2)
                return String.Join(
                    Environment.NewLine + Environment.NewLine,
                    items.Select((s, i) => (i + 1) + ". " + s)
                );
            if (mode == 3)
                return String.Join(
                    Environment.NewLine + Environment.NewLine,
                    items.Select(s => String.Join(Environment.NewLine, TextWork.Lines(s).Select(l => "> " + l)))
                );
            return String.Join(
                mode == 1 ? Environment.NewLine : Environment.NewLine + Environment.NewLine,
                items
            );
        }
    }

    internal class ClippingPage : Page
    {
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool AddClipboardFormatListener(IntPtr handle);

        [DllImport("user32.dll")]
        static extern bool RemoveClipboardFormatListener(IntPtr handle);

        [DllImport("user32.dll")]
        static extern uint GetClipboardSequenceNumber();

        readonly List<string> items = new List<string>();
        readonly ListView list;
        readonly TextBox view;
        readonly ComboBox format;
        readonly Button toggle;
        readonly CheckBox dedupe;
        readonly Timer retry;
        bool listening;
        uint ignore;
        int retries;

        public ClippingPage()
            : base(
                "多段摘录",
                "连续收集多段文字，排好顺序后一次复制。开启连续收录后，切换到其他应用复制的文字也会加入，退出工具箱即清空。"
            )
        {
            toggle = UI.Button("开始连续收录", Toggle, true);
            dedupe = new CheckBox
            {
                Text = "跳过相同文字",
                Checked = true,
                AutoSize = true,
                Margin = new Padding(0, 8, 5, 0),
            };
            Add(UI.Bar(toggle, UI.Button("收一条剪贴板", () => ReadClip(true)), dedupe));
            list = UI.Grid("顺序", 58, "字数", 70, "摘录", 560);
            list.SelectedIndexChanged += (s, e) =>
            {
                if (list.SelectedIndices.Count > 0)
                    view.Text = items[list.SelectedIndices[0]];
                else
                    view.Clear();
            };
            Add(list, 52);
            Add(
                UI.Bar(
                    UI.Button("上移", () => Shift(-1)),
                    UI.Button("下移", () => Shift(1)),
                    UI.Button("移出所选", Remove),
                    UI.Button(
                        "清空",
                        () =>
                        {
                            if (
                                items.Count > 0
                                && MessageBox.Show("清空本次摘录？", "多段摘录", MessageBoxButtons.YesNo)
                                    == DialogResult.Yes
                            )
                            {
                                items.Clear();
                                RefreshList(-1);
                            }
                        }
                    )
                )
            );
            view = UI.Editor(true);
            Add(view, 48);
            format = UI.Combo("空行分隔", "单行分隔", "编号列表", "Markdown 引用");
            Add(
                UI.Bar(
                    format,
                    UI.Button("合并并复制", CopyAll, true),
                    UI.Button(
                        "保存 TXT",
                        () => TextFiles.Save(Clips.Join(items, format.SelectedIndex), "摘录.txt")
                    )
                )
            );
            retry = new Timer { Interval = 110 };
            retry.Tick += (s, e) =>
            {
                retry.Stop();
                if (listening)
                    ReadClip(false);
            };
            Disposed += (s, e) => retry.Dispose();
        }

        public override string LiveStatus
        {
            get { return listening ? "正在收录剪贴板文字" : base.LiveStatus; }
        }

        void Toggle()
        {
            if (listening)
            {
                Stop();
                State.Text = "连续收录已停止";
                return;
            }
            if (!AddClipboardFormatListener(Handle))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            ignore = GetClipboardSequenceNumber();
            listening = true;
            toggle.Text = "停止连续收录";
            State.Text = "正在收录之后复制的文字";
        }

        void Stop()
        {
            if (!listening)
                return;
            listening = false;
            RemoveClipboardFormatListener(Handle);
            retry.Stop();
            toggle.Text = "开始连续收录";
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (listening)
                Stop();
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x031D && listening)
            {
                retries = 0;
                retry.Stop();
                retry.Start();
            }
        }

        void ReadClip(bool manual)
        {
            uint seq = GetClipboardSequenceNumber();
            if (!manual && seq == ignore)
                return;
            try
            {
                if (!Clipboard.ContainsText())
                {
                    if (manual)
                        State.Text = "剪贴板中没有文字";
                    return;
                }
                string s = Clipboard.GetText();
                ignore = seq;
                if (String.IsNullOrEmpty(s))
                    return;
                if (s.Length > 100000)
                {
                    State.Text = "这段超过 10 万字符，已略过";
                    return;
                }
                if (dedupe.Checked && items.Contains(s))
                {
                    State.Text = "已略过重复文字";
                    return;
                }
                if (items.Count >= 200 || items.Sum(v => v.Length) + s.Length > 2500000)
                {
                    Stop();
                    State.Text = "摘录篮已满，请导出后清空";
                    return;
                }
                items.Add(s);
                RefreshList(items.Count - 1);
                State.Text = "已收录 " + items.Count + " 段文字" + (listening ? "   ·   连续收录中" : "");
            }
            catch (ExternalException)
            {
                if (!manual && ++retries < 5)
                {
                    retry.Start();
                    return;
                }
                State.Text = "剪贴板暂时忙，请再试一次";
            }
        }

        void RefreshList(int index)
        {
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                for (int i = 0; i < items.Count; i++)
                {
                    var s = items[i];
                    UI.AddRow(
                        list,
                        null,
                        (i + 1).ToString(),
                        s.Length.ToString(),
                        s.Substring(0, Math.Min(s.Length, 160)).Replace('\r', ' ').Replace('\n', ' ')
                    );
                }
                if (index >= 0 && index < items.Count)
                {
                    list.Items[index].Selected = true;
                    list.Items[index].EnsureVisible();
                    view.Text = items[index];
                }
                else
                    view.Clear();
            }
            finally
            {
                list.EndUpdate();
            }
        }

        void Shift(int delta)
        {
            if (list.SelectedIndices.Count == 0)
                return;
            int i = list.SelectedIndices[0],
                j = i + delta;
            if (j < 0 || j >= items.Count)
                return;
            string s = items[i];
            items.RemoveAt(i);
            items.Insert(j, s);
            RefreshList(j);
        }

        void Remove()
        {
            if (list.SelectedIndices.Count == 0)
                return;
            int i = list.SelectedIndices[0];
            items.RemoveAt(i);
            RefreshList(Math.Min(i, items.Count - 1));
        }

        void CopyAll()
        {
            string text = Clips.Join(items, format.SelectedIndex);
            if (text.Length == 0)
                return;
            Copy(text);
            ignore = GetClipboardSequenceNumber();
        }
    }
}
