using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Xml.Linq;

namespace Shijian
{
    internal static class LaunchTargets
    {
        public static string Normalize(string raw)
        {
            string s = raw.Trim().Trim('"');
            Uri uri;
            if (
                Uri.TryCreate(s, UriKind.Absolute, out uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                && uri.Host.Length > 0
            )
                return uri.AbsoluteUri;
            if (
                !Path.IsPathRooted(s)
                || (s.Length > 1 && s[1] == ':' && (s.Length < 3 || (s[2] != '\\' && s[2] != '/')))
            )
                throw new ArgumentException("请填写完整的文件路径或 http(s) 网页地址：" + s);
            if (
                s.StartsWith("\\\\?\\", StringComparison.Ordinal)
                || s.StartsWith("\\\\.\\", StringComparison.Ordinal)
                || s.StartsWith("\\") && !s.StartsWith("\\\\")
            )
                throw new ArgumentException("请选择普通文件夹、文件或网页。");
            return Path.GetFullPath(s);
        }

        public static List<string> Parse(string text)
        {
            var lines = TextWork
                .Lines(text)
                .Where(s => !String.IsNullOrWhiteSpace(s))
                .Select(Normalize)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (lines.Count == 0 || lines.Count > 24)
                throw new ArgumentException("每组可放 1 至 24 个入口，每行一个。");
            return lines;
        }

        public static void Open(string raw)
        {
            var target = Normalize(raw);
            bool web =
                target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            if (!web && !File.Exists(target) && !Directory.Exists(target))
                throw new FileNotFoundException("路径不存在：" + target);
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
        }
    }

    internal class ScenePage : Page
    {
        readonly LocalRecordFile file = new LocalRecordFile("scenes");
        XElement data;
        readonly ListView groups;
        readonly TextBox name,
            entries;
        bool changing,
            dirty;
        string id;

        public ScenePage()
            : base(
                "开工启动台",
                "把一个项目的网页、文件夹、文档和应用放成一组。开始工作时点一次，就能用系统默认应用依次打开。"
            )
        {
            Add(
                UI.Bar(
                    UI.Button(
                        "新建一组",
                        () =>
                        {
                            if (MayLeave())
                                SelectGroup(null);
                        }
                    ),
                    UI.Button("重新载入", Reload)
                )
            );
            groups = UI.Grid("场景", 230, "入口数", 85, "首个入口", 420);
            Add(groups, 35);
            name = new TextBox { Width = 240, MaxLength = 100 };
            Add(
                UI.Bar(
                    UI.Label("场景名称"),
                    name,
                    UI.Button("添加文件", () => Append(UI.PickFiles("所有文件|*.*"))),
                    UI.Button(
                        "添加目录",
                        () =>
                        {
                            string p = UI.PickFolder("选择目录");
                            if (p != null)
                                Append(new[] { p });
                        }
                    )
                )
            );
            Add(UI.Label("入口，每行一个完整路径或网址", 9));
            entries = UI.Editor();
            entries.AllowDrop = true;
            entries.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = DragDropEffects.Copy;
            };
            entries.DragDrop += (s, e) => Append((string[])e.Data.GetData(DataFormats.FileDrop));
            Add(entries, 65);
            Add(
                UI.Bar(
                    UI.Button("打开整组", Launch, true),
                    UI.Button("保存场景", Save),
                    UI.Button("删除场景", Remove)
                )
            );
            groups.ItemSelectionChanged += (s, e) =>
            {
                if (changing || !e.IsSelected || (string)e.Item.Tag == id)
                    return;
                if (MayLeave())
                    SelectGroup((string)e.Item.Tag);
                else
                    RefreshList();
            };
            name.TextChanged += (s, e) =>
            {
                if (!changing)
                    dirty = true;
            };
            entries.TextChanged += (s, e) =>
            {
                if (!changing)
                    dirty = true;
            };
            Reload();
        }

        void Append(string[] paths)
        {
            if (paths.Length == 0)
                return;
            if (entries.TextLength > 0 && !entries.Text.EndsWith("\n"))
                entries.AppendText(Environment.NewLine);
            entries.AppendText(String.Join(Environment.NewLine, paths));
        }

        bool MayLeave()
        {
            return !dirty
                || MessageBox.Show("放弃尚未保存的场景编辑？", "开工启动台", MessageBoxButtons.YesNo)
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
            data = file.Read();
            SelectGroup(null);
            RefreshList();
        }

        void SelectGroup(string key)
        {
            changing = true;
            try
            {
                id = key;
                var g = data.Elements("scene").FirstOrDefault(x => (string)x.Attribute("id") == key);
                name.Text = g == null ? "" : (string)g.Element("name");
                entries.Text =
                    g == null
                        ? ""
                        : String.Join(Environment.NewLine, g.Elements("target").Select(x => x.Value));
                foreach (ListViewItem r in groups.Items)
                    r.Selected = (string)r.Tag == key;
                dirty = false;
            }
            finally
            {
                changing = false;
            }
        }

        void RefreshList()
        {
            changing = true;
            groups.BeginUpdate();
            try
            {
                groups.Items.Clear();
                foreach (var g in data.Elements("scene"))
                {
                    string key = (string)g.Attribute("id");
                    UI.AddRow(
                        groups,
                        key,
                        (string)g.Element("name"),
                        g.Elements("target").Count().ToString(),
                        (string)g.Element("target") ?? ""
                    );
                    if (id == key)
                        groups.Items[groups.Items.Count - 1].Selected = true;
                }
            }
            finally
            {
                groups.EndUpdate();
                changing = false;
            }
        }

        void Save()
        {
            if (name.Text.Trim().Length == 0)
            {
                State.Text = "请填写场景名称";
                return;
            }
            var targets = LaunchTargets.Parse(entries.Text);
            string key = id ?? Guid.NewGuid().ToString("N");
            var next = new XElement(data);
            next.Elements("scene").Where(e => (string)e.Attribute("id") == key).Remove();
            next.AddFirst(
                new XElement(
                    "scene",
                    new XAttribute("id", key),
                    new XElement("name", name.Text.Trim()),
                    targets.Select(p => new XElement("target", p))
                )
            );
            file.Write(next);
            data = next;
            SelectGroup(key);
            RefreshList();
            State.Text = "场景已保存";
        }

        void Remove()
        {
            if (
                id == null
                || MessageBox.Show("移除这个场景？", "开工启动台", MessageBoxButtons.YesNo) != DialogResult.Yes
            )
                return;
            var next = new XElement(data);
            next.Elements("scene").Where(e => (string)e.Attribute("id") == id).Remove();
            file.Write(next);
            data = next;
            SelectGroup(null);
            RefreshList();
            State.Text = "场景已移除";
        }

        void Launch()
        {
            var targets = LaunchTargets.Parse(entries.Text);
            var errors = new List<string>();
            int n = 0;
            foreach (var p in targets)
            {
                try
                {
                    LaunchTargets.Open(p);
                    n++;
                }
                catch (Exception ex)
                {
                    errors.Add(p + Environment.NewLine + ex.Message);
                }
            }
            State.Text = "已发起打开 " + n + " 个入口，失败 " + errors.Count + " 个";
            if (errors.Count > 0)
                ReportView.Show(this, "未能打开的入口", errors);
        }
    }
}
