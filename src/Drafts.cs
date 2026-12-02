using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

namespace Shijian
{
    internal class DraftInfo
    {
        public string Key,
            Title;
        public DateTime Time;
        public bool Archived;
    }

    internal class DraftFile
    {
        readonly LocalRecordFile file;
        public readonly string Key;
        public XElement Data { get; private set; }
        public static string Folder
        {
            get { return Path.Combine(LocalRecordFile.DirectoryPath, "drafts"); }
        }

        public static bool ValidKey(string key)
        {
            Guid g;
            return key != null
                && key.Length == 33
                && key[0] == 'd'
                && Guid.TryParseExact(key.Substring(1), "N", out g);
        }

        public DraftFile(string key = null, string folder = null)
        {
            Key = key ?? "d" + Guid.NewGuid().ToString("N");
            if (!ValidKey(Key))
                throw new InvalidDataException("无效的草稿标识。");
            file = new LocalRecordFile(Key, folder ?? Folder);
            Data = file.Read();
        }

        public static List<DraftInfo> Index(string folder, List<string> errors)
        {
            var list = new List<DraftInfo>();
            if (!Directory.Exists(folder))
                return list;
            foreach (string path in Directory.EnumerateFiles(folder, "d*.xml"))
            {
                var key = Path.GetFileNameWithoutExtension(path);
                if (!ValidKey(key))
                    continue;
                try
                {
                    using (
                        var r = XmlReader.Create(
                            path,
                            new XmlReaderSettings
                            {
                                DtdProcessing = DtdProcessing.Prohibit,
                                XmlResolver = null,
                                MaxCharactersInDocument = 16000000,
                            }
                        )
                    )
                    {
                        r.MoveToContent();
                        if (r.LocalName != key)
                            throw new InvalidDataException("草稿标识不符");
                        list.Add(
                            new DraftInfo
                            {
                                Key = key,
                                Title = r.GetAttribute("title") ?? "未命名",
                                Time = Utc(r.GetAttribute("utc")),
                                Archived = r.GetAttribute("archived") == "true",
                            }
                        );
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(key + " · " + ex.Message);
                }
            }
            return list.OrderByDescending(i => i.Time).ToList();
        }

        static DateTime Utc(string value)
        {
            DateTime d;
            return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d)
                ? d.ToUniversalTime()
                : DateTime.MinValue;
        }

        public string Title
        {
            get { return (string)Data.Attribute("title") ?? ""; }
        }
        public string Body
        {
            get { return (string)Data.Element("body") ?? ""; }
        }

        static void Snapshot(XElement doc, string title, string text, DateTime time)
        {
            var latest = doc.Elements("v").FirstOrDefault();
            if (latest != null && (string)latest.Attribute("title") == title && latest.Value == text)
                return;
            doc.AddFirst(
                new XElement(
                    "v",
                    new XAttribute("utc", time.ToUniversalTime().ToString("o")),
                    new XAttribute("title", title),
                    text
                )
            );
            foreach (var excess in doc.Elements("v").Skip(16).ToList())
                excess.Remove();
        }

        public void Save(string title, string body, DateTime now, bool mark)
        {
            if (body.Length > 100000 || title.Length > 120)
                throw new ArgumentException("每篇草稿限 10 万字，标题限 120 字。");
            string name = String.IsNullOrWhiteSpace(title) ? "未命名" : title.Trim();
            var next = new XElement(Data);
            var former = Data.Element("body");
            var latest = Data.Elements("v").FirstOrDefault();
            if (
                former != null
                && (name != Title || body != Body)
                && (
                    latest == null
                    || now.ToUniversalTime() - Utc((string)latest.Attribute("utc")) >= TimeSpan.FromMinutes(5)
                )
            )
                Snapshot(next, Title, Body, Utc((string)Data.Attribute("utc")));
            next.SetAttributeValue("title", name);
            next.SetAttributeValue("utc", now.ToUniversalTime().ToString("o"));
            next.SetElementValue("body", body);
            if (mark)
                Snapshot(next, name, body, now);
            file.Write(next);
            Data = next;
        }

        public void Archive(bool archived)
        {
            var next = new XElement(Data);
            next.SetAttributeValue("archived", archived);
            file.Write(next);
            Data = next;
        }
    }

    internal sealed class DraftPage : Page
    {
        readonly ComboBox scope;
        readonly TextBox query,
            title,
            body;
        readonly ListView list;
        readonly Button history,
            archive;
        readonly Timer autosave;
        DraftFile current;
        List<DraftInfo> index;
        bool filling,
            dirty;

        public DraftPage()
            : base(
                "随手写草稿",
                "停笔约一秒自动保存到本机。较早的修改会留作历史版本，也可在重要节点手动留一版。"
            )
        {
            query = new TextBox { Width = 175 };
            scope = UI.Combo("正在写", "已归档");
            scope.Width = 105;
            Add(
                UI.Bar(
                    UI.Label("按标题找"),
                    query,
                    scope,
                    UI.Button(
                        "新草稿",
                        () =>
                        {
                            if (Flush())
                                New("", "");
                        }
                    )
                )
            );
            list = UI.Grid("草稿标题", 365, "最近保存", 155);
            Add(list, 24);
            title = new TextBox { Width = 360, MaxLength = 120 };
            Add(UI.Bar(UI.Label("标题"), title));
            body = UI.Editor();
            body.MaxLength = 100000;
            body.WordWrap = true;
            body.ScrollBars = ScrollBars.Vertical;
            Add(body, 76);
            history = UI.Button("查看历史版本", History);
            archive = UI.Button("归档", Archive);
            Add(
                UI.Bar(
                    UI.Button("留一个版本", () => Save(true), true),
                    history,
                    UI.Button("导出文本", Export),
                    archive
                )
            );
            autosave = new Timer { Interval = 1100 };
            autosave.Tick += (s, e) =>
            {
                autosave.Stop();
                Flush();
            };
            title.TextChanged += (s, e) => Changed();
            body.TextChanged += (s, e) => Changed();
            scope.SelectedIndexChanged += (s, e) => ShowList();
            query.TextChanged += (s, e) => ShowList();
            list.ItemSelectionChanged += (s, e) =>
            {
                if (!filling && e.IsSelected && (string)e.Item.Tag != current.Key)
                {
                    string key = (string)e.Item.Tag;
                    if (Flush())
                        LoadDraft(new DraftFile(key));
                    else
                        ShowList();
                }
            };
            Disposed += (s, e) => autosave.Dispose();
            var errors = new List<string>();
            index = DraftFile.Index(DraftFile.Folder, errors);
            var first = index.FirstOrDefault(i => !i.Archived);
            LoadDraft(new DraftFile(first == null ? null : first.Key));
            ShowList();
            if (errors.Count > 0)
                State.Text = "有 " + errors.Count + " 篇草稿未能载入，原文件仍在个人记录目录。";
        }

        void LoadDraft(DraftFile draft)
        {
            filling = true;
            try
            {
                current = draft;
                title.Text = draft.Title;
                body.Text = draft.Body;
                dirty = false;
                Buttons();
                State.Text =
                    draft.Data.Element("body") == null
                        ? "开始输入后将自动保存"
                        : "已载入   ·   " + body.TextLength + " 字";
            }
            finally
            {
                filling = false;
            }
        }

        void New(string name, string text)
        {
            LoadDraft(new DraftFile());
            scope.SelectedIndex = 0;
            query.Clear();
            ShowList();
            title.Text = name;
            body.Text = text;
            body.Focus();
        }

        void Buttons()
        {
            history.Enabled = current.Data.Elements("v").Any();
            archive.Enabled = current.Data.Element("body") != null;
            archive.Text = (bool?)current.Data.Attribute("archived") == true ? "恢复到正在写" : "归档";
        }

        void Changed()
        {
            if (filling)
                return;
            dirty = true;
            autosave.Stop();
            autosave.Start();
            State.Text = body.TextLength + " 字   ·   待保存";
        }

        bool Save(bool mark)
        {
            autosave.Stop();
            if (!dirty && !mark)
                return true;
            if (
                current.Data.Element("body") == null
                && String.IsNullOrWhiteSpace(title.Text)
                && String.IsNullOrEmpty(body.Text)
            )
            {
                dirty = false;
                return true;
            }
            try
            {
                var now = DateTime.UtcNow;
                current.Save(title.Text, body.Text, now, mark);
                dirty = false;
                index.RemoveAll(i => i.Key == current.Key);
                index.Insert(
                    0,
                    new DraftInfo
                    {
                        Key = current.Key,
                        Title = current.Title,
                        Time = now,
                        Archived = (bool?)current.Data.Attribute("archived") == true,
                    }
                );
                Buttons();
                ShowList();
                State.Text =
                    (mark ? "已留存版本" : "已自动保存")
                    + "   ·   "
                    + now.ToLocalTime().ToString("HH:mm:ss")
                    + "   ·   "
                    + body.TextLength
                    + " 字";
                return true;
            }
            catch (Exception ex)
            {
                dirty = true;
                State.Text = "保存失败，请导出当前文字或重试   ·   " + ex.Message;
                return false;
            }
        }

        public bool Flush()
        {
            return Save(false);
        }

        public override bool CanClose()
        {
            if (Flush())
                return true;
            return MessageBox.Show(
                    "草稿尚未写入磁盘。要放弃未保存的文字并关闭吗？",
                    "随手写草稿",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning
                ) == DialogResult.Yes;
        }

        void ShowList()
        {
            if (index == null)
                return;
            filling = true;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (
                    var i in index.Where(i =>
                        i.Archived == (scope.SelectedIndex == 1)
                        && i.Title.IndexOf(query.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0
                    )
                )
                {
                    UI.AddRow(list, i.Key, i.Title, i.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                    if (i.Key == current.Key)
                        list.Items[list.Items.Count - 1].Selected = true;
                }
            }
            finally
            {
                list.EndUpdate();
                filling = false;
            }
        }

        void Archive()
        {
            if (!Flush() || current.Data.Element("body") == null)
                return;
            bool archived = (bool?)current.Data.Attribute("archived") == true;
            current.Archive(!archived);
            index.First(i => i.Key == current.Key).Archived = !archived;
            var next = index.FirstOrDefault(i => i.Archived == (scope.SelectedIndex == 1));
            LoadDraft(new DraftFile(next == null ? null : next.Key));
            ShowList();
        }

        void Export()
        {
            if (String.IsNullOrEmpty(body.Text))
            {
                State.Text = "当前草稿为空";
                return;
            }
            string suggest = Naming.SafeName(title.Text.Trim()) ? title.Text.Trim() : "草稿";
            var path = UI.SaveAs(suggest + ".txt", "文本|*.txt|Markdown|*.md");
            if (path == null)
                return;
            var bytes = new UTF8Encoding(false).GetBytes(body.Text);
            Files.Atomic(path, s => s.Write(bytes, 0, bytes.Length), true);
            State.Text = "已导出   ·   " + path;
        }

        void History()
        {
            if (!Flush())
                return;
            var revisions = current.Data.Elements("v").ToList();
            if (revisions.Count == 0)
                return;
            XElement picked = null;
            using (
                var window = new Form
                {
                    Text = "草稿历史版本",
                    Font = Font,
                    StartPosition = FormStartPosition.CenterParent,
                    Width = 690,
                    Height = 530,
                }
            )
            {
                var pick = UI.Combo();
                pick.Dock = DockStyle.Top;
                var preview = UI.Editor(true);
                preview.WordWrap = true;
                preview.ScrollBars = ScrollBars.Vertical;
                foreach (var v in revisions)
                {
                    var utc = DateTime.Parse(
                        (string)v.Attribute("utc"),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind
                    );
                    pick.Items.Add(
                        utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                            + "   ·   "
                            + (string)v.Attribute("title")
                    );
                }
                pick.SelectedIndexChanged += (s, e) =>
                {
                    if (pick.SelectedIndex >= 0)
                        preview.Text = revisions[pick.SelectedIndex].Value;
                };
                pick.SelectedIndex = 0;
                var bottom = UI.Bar(
                    UI.Button(
                        "从此版本新建草稿",
                        () =>
                        {
                            picked = revisions[pick.SelectedIndex];
                            window.DialogResult = DialogResult.OK;
                        },
                        true
                    ),
                    UI.Button("关闭", () => window.Close())
                );
                bottom.Dock = DockStyle.Bottom;
                window.Controls.Add(preview);
                window.Controls.Add(pick);
                window.Controls.Add(bottom);
                window.ShowDialog(this);
            }
            if (picked != null)
            {
                var n = (string)picked.Attribute("title") + "（历史副本）";
                New(n.Substring(0, Math.Min(120, n.Length)), picked.Value);
                Flush();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.S))
            {
                Save(true);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
