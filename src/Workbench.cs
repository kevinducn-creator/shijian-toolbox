using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Bundled.Install();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => UI.Error(e.Exception);
            OneWindow.Run(args);
        }
    }

    internal static class UI
    {
        public static readonly Color Ink = Color.FromArgb(33, 46, 48),
            Green = Color.FromArgb(14, 105, 90),
            Paper = Color.FromArgb(248, 249, 246),
            Rail = Color.FromArgb(26, 47, 48),
            Muted = Color.FromArgb(78, 98, 96);

        public static Label Label(string text, float size = 10f, bool bold = false)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = Ink,
                Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                Margin = new Padding(0, 5, 8, 5),
            };
        }

        public static Button Button(string caption, Action action, bool primary = false)
        {
            var b = new Button
            {
                Text = caption,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.Flat,
                Padding = new Padding(9, 4, 9, 4),
                Margin = new Padding(0, 3, 7, 3),
                BackColor = primary ? Green : Color.White,
                ForeColor = primary ? Color.White : Ink,
                Cursor = Cursors.Hand,
            };
            b.FlatAppearance.BorderColor = primary ? Green : Color.FromArgb(196, 208, 202);
            b.Click += (s, e) => action();
            return b;
        }

        public static FlowLayoutPanel Bar(params Control[] controls)
        {
            var bar = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Padding = new Padding(0),
                WrapContents = true,
            };
            bar.Controls.AddRange(controls);
            return bar;
        }

        public static ComboBox Combo(params string[] choices)
        {
            var c = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 140,
                Margin = new Padding(0, 5, 9, 3),
            };
            c.Items.AddRange(choices);
            if (choices.Length > 0)
                c.SelectedIndex = 0;
            return c;
        }

        public static NumericUpDown Number(int min, int max, int initial, int width = 80)
        {
            return new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Value = initial,
                Width = width,
                ThousandsSeparator = true,
                Margin = new Padding(0, 5, 9, 3),
            };
        }

        public static TextBox Editor(bool readOnly = false)
        {
            return new TextBox
            {
                Multiline = true,
                Dock = DockStyle.Fill,
                ScrollBars = ScrollBars.Both,
                AcceptsReturn = true,
                AcceptsTab = false,
                BorderStyle = BorderStyle.FixedSingle,
                ReadOnly = readOnly,
                BackColor = readOnly ? Color.FromArgb(242, 247, 243) : Color.White,
                ForeColor = Ink,
                MaxLength = 8000000,
                Margin = new Padding(0, 3, 0, 4),
            };
        }

        public static string PickFolder(string title)
        {
            using (var d = new FolderBrowserDialog { Description = title, ShowNewFolderButton = true })
                return d.ShowDialog() == DialogResult.OK ? d.SelectedPath : null;
        }

        public static string[] PickFiles(string filter, bool multi = true)
        {
            using (
                var d = new OpenFileDialog
                {
                    Filter = filter,
                    Multiselect = multi,
                    CheckFileExists = true,
                }
            )
                return d.ShowDialog() == DialogResult.OK ? d.FileNames : new string[0];
        }

        public static string SaveAs(string filename, string filter)
        {
            using (
                var d = new SaveFileDialog
                {
                    FileName = filename,
                    Filter = filter,
                    OverwritePrompt = true,
                    AddExtension = true,
                }
            )
                return d.ShowDialog() == DialogResult.OK ? d.FileName : null;
        }

        public static void Copy(string value)
        {
            if (String.IsNullOrEmpty(value))
                return;
            Clipboard.SetText(value);
        }

        public static void Reveal(string path)
        {
            if (File.Exists(path))
                Process.Start(
                    new ProcessStartInfo
                    {
                        FileName = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                            "explorer.exe"
                        ),
                        Arguments = "/select,\"" + Path.GetFullPath(path) + "\"",
                        UseShellExecute = false,
                    }
                );
        }

        public static void OpenFolder(string path)
        {
            if (Directory.Exists(path))
                Process.Start(
                    new ProcessStartInfo { FileName = Path.GetFullPath(path), UseShellExecute = true }
                );
        }

        public static void Error(Exception ex)
        {
            MessageBox.Show(ex.Message, "拾简工具箱", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static ListView Grid(params object[] columns)
        {
            var v = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 4, 0, 4),
            };
            for (int i = 0; i < columns.Length; i += 2)
                v.Columns.Add((string)columns[i], (int)columns[i + 1]);
            return v;
        }

        public static void AddRow(ListView v, object tag, params string[] cells)
        {
            var item = new ListViewItem(cells) { Tag = tag };
            v.Items.Add(item);
        }
    }

    internal class Page : UserControl
    {
        private readonly TableLayoutPanel rows;
        protected readonly Label State;
        private readonly Button cancel;
        protected CancellationTokenSource Active;
        public bool Busy
        {
            get { return Active != null; }
        }

        public virtual void ReceiveFiles(string[] files) { }

        public virtual string LiveStatus
        {
            get { return Busy ? State.Text : null; }
        }

        public virtual bool CanClose()
        {
            return true;
        }

        public void StopJob()
        {
            if (Active != null)
                Active.Cancel();
        }

        public Page(string title, string description)
        {
            AutoScaleMode = AutoScaleMode.None;
            Dock = DockStyle.Fill;
            BackColor = UI.Paper;
            Padding = new Padding(24, 18, 24, 12);
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Margin = new Padding(0),
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(UI.Label(title, 22, true), 0, 0);
            var desc = UI.Label(description);
            desc.ForeColor = UI.Muted;
            desc.Dock = DockStyle.Fill;
            desc.Margin = new Padding(0, 0, 0, 15);
            root.Controls.Add(desc, 0, 1);
            rows = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 0,
                Margin = new Padding(0),
            };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.Controls.Add(rows, 0, 2);
            State = UI.Label("就绪", 9);
            State.ForeColor = UI.Muted;
            State.AutoEllipsis = true;
            State.Dock = DockStyle.Fill;
            State.AutoSize = false;
            State.TextAlign = ContentAlignment.MiddleLeft;
            cancel = UI.Button("取消处理", () => StopJob());
            cancel.Visible = false;
            var footer = new TableLayoutPanel
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                RowCount = 1,
                ColumnCount = 2,
                MinimumSize = new Size(0, 30),
                Margin = new Padding(0, 6, 0, 0),
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.Controls.Add(State, 0, 0);
            footer.Controls.Add(cancel, 1, 0);
            root.Controls.Add(footer, 0, 3);
            Controls.Add(root);
        }

        protected void SetRowShare(Control control, float share)
        {
            var row = rows.RowStyles[rows.GetRow(control)];
            row.Height = share;
        }

        protected void Add(Control c, float share = 0)
        {
            int i = rows.RowCount++;
            rows.RowStyles.Add(new RowStyle(share == 0 ? SizeType.AutoSize : SizeType.Percent, share));
            rows.Controls.Add(c, 0, i);
        }

        protected void Copy(string s)
        {
            if (s.Length == 0)
            {
                State.Text = "没有可复制的内容";
                return;
            }
            UI.Copy(s);
            State.Text = "已复制到剪贴板";
        }

        protected async Task Run(Func<CancellationToken, IProgress<string>, Task<string>> job)
        {
            if (Busy)
                return;
            Active = new CancellationTokenSource();
            var current = Active;
            rows.Enabled = false;
            cancel.Visible = true;
            State.Text = "处理中…";
            var progress = new Progress<string>(s =>
            {
                if (Active == current)
                    State.Text = s;
            });
            try
            {
                State.Text = await job(current.Token, progress);
            }
            catch (OperationCanceledException)
            {
                State.Text = "已取消";
            }
            catch (Exception ex)
            {
                State.Text = "处理遇到问题";
                UI.Error(ex);
            }
            finally
            {
                try
                {
                    cancel.Visible = false;
                    rows.Enabled = true;
                }
                finally
                {
                    Active = null;
                    current.Dispose();
                }
            }
        }
    }

    internal class FileQueue : UserControl
    {
        readonly ListBox list;
        readonly string filter;
        readonly Func<string, bool> accepts;
        public event Action Changed;
        public string[] Paths
        {
            get { return list.Items.Cast<string>().ToArray(); }
        }

        public FileQueue(string dialogFilter, Func<string, bool> valid)
        {
            filter = dialogFilter;
            accepts = valid;
            Dock = DockStyle.Fill;
            Margin = new Padding(0);
            list = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false,
                HorizontalScrollbar = true,
                AllowDrop = true,
                SelectionMode = SelectionMode.MultiExtended,
            };
            list.FormattingEnabled = true;
            list.Format += (s, e) =>
            {
                var p = e.ListItem as string;
                if (p != null)
                    e.Value = Path.GetFileName(p) + "     ·     " + Path.GetDirectoryName(p);
            };
            var bar = UI.Bar(
                UI.Button("添加文件", () => Append(UI.PickFiles(filter))),
                UI.Button("上移", () => MoveItem(-1)),
                UI.Button("下移", () => MoveItem(1)),
                UI.Button(
                    "移出所选",
                    () =>
                    {
                        foreach (int i in list.SelectedIndices.Cast<int>().Reverse().ToArray())
                            list.Items.RemoveAt(i);
                        Notify();
                    }
                ),
                UI.Button(
                    "清空",
                    () =>
                    {
                        list.Items.Clear();
                        Notify();
                    }
                )
            );
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0),
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(list, 0, 1);
            Controls.Add(layout);
            list.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = DragDropEffects.Copy;
            };
            list.DragDrop += (s, e) => Append((string[])e.Data.GetData(DataFormats.FileDrop));
        }

        void Notify()
        {
            if (Changed != null)
                Changed();
        }

        public void Append(string[] paths)
        {
            var known = new HashSet<string>(Paths, StringComparer.OrdinalIgnoreCase);
            int skipped = 0;
            foreach (var p in paths)
            {
                if (!File.Exists(p) || !accepts(p))
                {
                    skipped++;
                    continue;
                }
                if (known.Add(p))
                    list.Items.Add(p);
            }
            Notify();
            if (skipped > 0)
                MessageBox.Show("已略过 " + skipped + " 个文件夹或不支持的文件。", "拾简工具箱");
        }

        void MoveItem(int delta)
        {
            var indices = list.SelectedIndices.Cast<int>().ToArray();
            if (indices.Length == 0 || indices[0] + delta < 0 || indices.Last() + delta >= list.Items.Count)
                return;
            if (delta > 0)
                Array.Reverse(indices);
            list.BeginUpdate();
            try
            {
                list.ClearSelected();
                foreach (var i in indices)
                {
                    var value = list.Items[i];
                    list.Items.RemoveAt(i);
                    list.Items.Insert(i + delta, value);
                }
                foreach (var i in indices)
                    list.SetSelected(i + delta, true);
            }
            finally
            {
                list.EndUpdate();
            }
            Notify();
        }
    }
}
