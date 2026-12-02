using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

namespace Shijian
{
    internal class LocalRecordFile
    {
        public static string DirectoryPath
        {
            get
            {
#if TEST
                return (string)AppDomain.CurrentDomain.GetData("Shijian.TestData");
#else
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "拾简工具箱"
                );
#endif
            }
        }
        readonly string path,
            rootName;
        string version;

        public LocalRecordFile(string name, string folder = null)
        {
            rootName = name;
            path = Path.Combine(folder ?? DirectoryPath, name + ".xml");
        }

        static string Stamp(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        static byte[] ReadBounded(string file)
        {
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (input.Length > 16000000)
                    throw new IOException("本地记录超过 16 MB。");
                using (var buffer = new MemoryStream((int)input.Length))
                {
                    input.CopyTo(buffer);
                    return buffer.ToArray();
                }
            }
        }

        public XElement Read()
        {
            if (!File.Exists(path))
            {
                version = null;
                return new XElement(rootName);
            }
            var bytes = ReadBounded(path);
            using (var ms = new MemoryStream(bytes))
            using (
                var reader = XmlReader.Create(
                    ms,
                    new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null,
                        MaxCharactersInDocument = 16000000,
                    }
                )
            )
            {
                var root = XElement.Load(reader);
                if (root.Name != rootName)
                    throw new IOException("记录文件类型不符。");
                version = Stamp(bytes);
                return root;
            }
        }

        public void Write(XElement root)
        {
            if (root.Name != rootName)
                throw new ArgumentException("记录类型不符。");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (
                var guard = new FileStream(
                    path + ".lock",
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None
                )
            )
            {
                string disk = File.Exists(path) ? Stamp(ReadBounded(path)) : null;
                if (disk != version)
                    throw new IOException("另一个窗口已修改此记录。请先重新载入，再保存本次修改。");
                using (var ms = new MemoryStream())
                {
                    root.Save(ms, SaveOptions.DisableFormatting);
                    var bytes = ms.ToArray();
                    if (bytes.Length > 16000000)
                        throw new IOException("记录文件超过 16 MB。");
                    Files.Atomic(path, s => s.Write(bytes, 0, bytes.Length), disk != null);
                    version = Stamp(bytes);
                }
            }
        }
    }

    internal static class PhraseTemplates
    {
        static readonly Regex Fields = new Regex(@"\{\{([^{}\r\n]{1,30})\}\}");

        public static List<string> Variables(string body)
        {
            return Fields
                .Matches(body)
                .Cast<Match>()
                .Select(m => m.Groups[1].Value)
                .Where(s => s != "日期" && s != "时间")
                .Distinct()
                .ToList();
        }

        public static string Fill(string body, DateTime now, Dictionary<string, string> values)
        {
            return Fields.Replace(
                body,
                m =>
                {
                    string k = m.Groups[1].Value;
                    if (k == "日期")
                        return now.ToString("yyyy-MM-dd");
                    if (k == "时间")
                        return now.ToString("HH:mm");
                    return values[k];
                }
            );
        }

        public static Dictionary<string, string> Ask(IWin32Window owner, List<string> fields)
        {
            var result = new Dictionary<string, string>();
            if (fields.Count == 0)
                return result;
            using (
                var form = new Form
                {
                    Text = "填写短语变量",
                    Font = new Font("Microsoft YaHei UI", 10),
                    StartPosition = FormStartPosition.CenterParent,
                    Size = new Size(470, Math.Min(640, 185 + fields.Count * 47)),
                    MinimizeBox = false,
                    MaximizeBox = false,
                }
            )
            {
                var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
                var table = new TableLayoutPanel
                {
                    Dock = DockStyle.Top,
                    ColumnCount = 2,
                    AutoSize = true,
                    Padding = new Padding(12),
                };
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 67));
                var inputs = new List<TextBox>();
                foreach (var field in fields)
                {
                    int row = table.RowCount++;
                    var box = new TextBox { Dock = DockStyle.Fill };
                    table.Controls.Add(UI.Label(field), 0, row);
                    table.Controls.Add(box, 1, row);
                    inputs.Add(box);
                }
                scroll.Controls.Add(table);
                var ok = UI.Button("填写并复制", () => form.DialogResult = DialogResult.OK, true);
                var cancel = UI.Button("取消", () => form.DialogResult = DialogResult.Cancel);
                var bar = UI.Bar(ok, cancel);
                bar.Dock = DockStyle.Bottom;
                bar.Padding = new Padding(12, 4, 0, 7);
                form.Controls.Add(scroll);
                form.Controls.Add(bar);
                form.AcceptButton = ok;
                form.CancelButton = cancel;
                if (form.ShowDialog(owner) != DialogResult.OK)
                    return null;
                for (int i = 0; i < fields.Count; i++)
                    result[fields[i]] = inputs[i].Text;
                return result;
            }
        }
    }

    internal class PhrasePage : Page
    {
        readonly LocalRecordFile store = new LocalRecordFile("phrases");
        XElement data;
        readonly ListView grid;
        readonly TextBox filter,
            title,
            body;
        string current;
        bool updating,
            dirty;

        public PhrasePage()
            : base(
                "常用短语",
                "收好反复发送的回复、地址和邮件模板。{{日期}}、{{时间}} 自动填写，{{称呼}} 等自定义字段在复制时填写。"
            )
        {
            filter = new TextBox { Width = 210 };
            Add(
                UI.Bar(
                    UI.Label("搜索"),
                    filter,
                    UI.Button(
                        "新建短语",
                        () =>
                        {
                            if (MayLeave())
                                Edit(null);
                        }
                    ),
                    UI.Button("重新载入", Reload)
                )
            );
            grid = UI.Grid("标题", 210, "内容预览", 460);
            Add(grid, 40);
            title = new TextBox { Width = 310, MaxLength = 120 };
            Add(UI.Bar(UI.Label("标题"), title));
            body = UI.Editor();
            Add(body, 60);
            Add(
                UI.Bar(
                    UI.Button("保存短语", Save, true),
                    UI.Button("填写并复制", Fill),
                    UI.Button("删除短语", Remove)
                )
            );
            filter.TextChanged += (s, e) => RefreshList();
            grid.ItemSelectionChanged += (s, e) =>
            {
                if (updating || !e.IsSelected)
                    return;
                var id = (string)e.Item.Tag;
                if (id == current)
                    return;
                if (MayLeave())
                    Edit(id);
                else
                    RefreshList();
            };
            grid.DoubleClick += (s, e) => Fill();
            title.TextChanged += (s, e) =>
            {
                if (!updating)
                    dirty = true;
            };
            body.TextChanged += (s, e) =>
            {
                if (!updating)
                    dirty = true;
            };
            Reload();
        }

        bool MayLeave()
        {
            return !dirty
                || MessageBox.Show("放弃当前短语尚未保存的编辑？", "常用短语", MessageBoxButtons.YesNo)
                    == DialogResult.Yes;
        }

        void Reload()
        {
            if (!MayLeave())
                return;
            data = store.Read();
            Edit(null);
            RefreshList();
            State.Text = "已载入 " + data.Elements().Count() + " 条短语   ·   保存在本机用户目录";
        }

        void Edit(string id)
        {
            updating = true;
            try
            {
                current = id;
                var item = data.Elements().FirstOrDefault(x => (string)x.Attribute("id") == id);
                title.Text = item == null ? "" : (string)item.Element("title");
                body.Text = item == null ? "" : (string)item.Element("body");
                foreach (ListViewItem row in grid.Items)
                    row.Selected = (string)row.Tag == id;
                dirty = false;
            }
            finally
            {
                updating = false;
            }
        }

        void RefreshList()
        {
            updating = true;
            grid.BeginUpdate();
            try
            {
                grid.Items.Clear();
                string q = filter.Text.Trim();
                foreach (var x in data.Elements("phrase"))
                {
                    string name = (string)x.Element("title") ?? "",
                        content = (string)x.Element("body") ?? "";
                    if ((name + "\n" + content).IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    string id = (string)x.Attribute("id");
                    UI.AddRow(grid, id, name, content.Replace("\r", " ").Replace("\n", " "));
                    if (id == current)
                        grid.Items[grid.Items.Count - 1].Selected = true;
                }
            }
            finally
            {
                grid.EndUpdate();
                updating = false;
            }
        }

        void Save()
        {
            if (String.IsNullOrWhiteSpace(title.Text) || String.IsNullOrWhiteSpace(body.Text))
            {
                State.Text = "请同时填写标题和正文";
                return;
            }
            var next = new XElement(data);
            string id = current ?? Guid.NewGuid().ToString("N");
            var old = next.Elements().FirstOrDefault(x => (string)x.Attribute("id") == id);
            var item = new XElement(
                "phrase",
                new XAttribute("id", id),
                new XElement("title", title.Text.Trim()),
                new XElement("body", body.Text)
            );
            if (old == null)
                next.AddFirst(item);
            else
                old.ReplaceWith(item);
            store.Write(next);
            data = next;
            current = id;
            dirty = false;
            RefreshList();
            State.Text = "已保存   ·   " + title.Text;
        }

        void Remove()
        {
            if (current == null)
                return;
            if (
                MessageBox.Show("删除「" + title.Text + "」？", "常用短语", MessageBoxButtons.YesNo)
                != DialogResult.Yes
            )
                return;
            var next = new XElement(data);
            next.Elements().Where(x => (string)x.Attribute("id") == current).Remove();
            store.Write(next);
            data = next;
            Edit(null);
            RefreshList();
            State.Text = "短语已删除";
        }

        void Fill()
        {
            var values = PhraseTemplates.Ask(this, PhraseTemplates.Variables(body.Text));
            if (values != null)
                Copy(PhraseTemplates.Fill(body.Text, DateTime.Now, values));
        }

        public override bool CanClose()
        {
            return MayLeave();
        }
    }
}
