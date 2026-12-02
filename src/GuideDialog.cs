using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace Shijian
{
    internal sealed class GuideDialog : Form
    {
        readonly MainWindow owner;
        readonly Label activity;

        static TextBox Reader()
        {
            var box = UI.Editor(true);
            box.WordWrap = true;
            box.ScrollBars = ScrollBars.Vertical;
            box.BackColor = Color.White;
            box.BorderStyle = BorderStyle.None;
            return box;
        }

        public GuideDialog(MainWindow main)
        {
            owner = main;
            Text = "拾简 · 使用说明与个人记录";
            Font = main.Font;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            float scale = DpiLayout.ScaleFor(main);
            var bounds = Screen.FromControl(main).WorkingArea;
            Width = Math.Min(bounds.Width, (int)(700 * scale));
            Height = Math.Min(bounds.Height, (int)(490 * scale));
            MinimumSize = new Size(Math.Min(550, bounds.Width), Math.Min(360, bounds.Height));
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var start = new TabPage("使用说明") { Padding = new Padding(16) };
            var records = new TabPage("个人记录") { Padding = new Padding(16) };
            var legal = new TabPage("第三方许可") { Padding = new Padding(12) };
            tabs.TabPages.AddRange(new[] { start, records, legal });
            Controls.Add(tabs);
            var help = Reader();
            help.Text =
                "拾简工具箱   ·   "
                + main.Catalog.Count
                + " 款本地工具\r\n\r\n"
                + "按 Ctrl + K 搜索动作或文件类型，例如「发票」「压缩」「Excel」。按回车打开首项，Alt + ← 回到目录。在工具顶部点「加入常用」，以后从左侧直接进入。\r\n\r\n"
                + "把文件或文件夹拖到首页的工具卡片上可以直接载入。拖到空白处可以选择处理方式。切换页面会保留本次输入，计时、传输等任务可从左侧「进行中」返回。\r\n\r\n"
                + "截图识别使用 Windows 本机 OCR。若缺少所需语言，可在系统语言选项中安装相应文字识别组件。影音读取与导出取决于 Windows 已安装的编解码器。\r\n\r\n"
                + "面对面传文件需要两端连接同一可信局域网。分享使用限时 HTTP 链接，持有链接的人可访问本次选择的内容。手机上传需在电脑上单独开启，并选择接收位置。";
            start.Controls.Add(help);
            var intro = Reader();
            intro.Text =
                "常用短语、开工场景、专注记录、到期事项、物品位置、菜谱、收藏、工作流水、出行清单和写作草稿保存在当前 Windows 用户目录。\r\n\r\n"
                + "用「导出记录备份」将这些内容打成一份 .sjbackup 文件，换电脑后可在同一位置恢复。导入会替换同名记录，保留备份里未包含的记录。恢复前会自动保存一份现有记录。\r\n\r\n"
                + "你另存的分账项目、录音听记、报销项目、截图索引、文件夹快照和导出文件，请从你为它们选择的目录另行备份。\r\n\r\n记录目录\r\n"
                + LocalRecordFile.DirectoryPath;
            activity = UI.Label("", 9);
            activity.Dock = DockStyle.Bottom;
            activity.AutoSize = false;
            activity.Height = 44;
            var buttons = UI.Bar(
                UI.Button("导出记录备份", Export, true),
                UI.Button("从备份恢复", Import),
                UI.Button(
                    "打开记录目录",
                    () =>
                    {
                        Directory.CreateDirectory(LocalRecordFile.DirectoryPath);
                        UI.OpenFolder(LocalRecordFile.DirectoryPath);
                    }
                )
            );
            buttons.Dock = DockStyle.Bottom;
            records.Controls.Add(intro);
            records.Controls.Add(activity);
            records.Controls.Add(buttons);
            var licenseText = Reader();
            var selector = UI.Combo();
            selector.Dock = DockStyle.Top;
            var assembly = Assembly.GetExecutingAssembly();
            foreach (
                string name in assembly
                    .GetManifestResourceNames()
                    .Where(n => n.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(n => n)
            )
                selector.Items.Add(name);
            selector.SelectedIndexChanged += (s, e) =>
            {
                using (
                    var reader = new StreamReader(
                        assembly.GetManifestResourceStream((string)selector.SelectedItem)
                    )
                )
                    licenseText.Text = reader.ReadToEnd().Replace("\r\n", "\n").Replace("\n", "\r\n");
            };
            legal.Controls.Add(licenseText);
            legal.Controls.Add(selector);
            if (selector.Items.Count > 0)
                selector.SelectedIndex = 0;
            DpiLayout.Prepare(tabs, scale);
        }

        void Export()
        {
            if (!owner.FlushDrafts())
            {
                activity.Text = "草稿未能保存。请先回到草稿页检查。";
                return;
            }
            var set = RecordBackup.Capture(LocalRecordFile.DirectoryPath);
            if (set.Items.Count == 0)
            {
                activity.Text = "目前还没有已保存的个人记录。";
                return;
            }
            var path = UI.SaveAs(
                "拾简个人记录_" + DateTime.Now.ToString("yyyyMMdd") + ".sjbackup",
                "拾简个人记录|*.sjbackup"
            );
            if (path == null)
                return;
            RecordBackup.Save(set, path);
            activity.Text = "已备份 " + set.Items.Count + " 份记录   ·   " + path;
        }

        void Import()
        {
            var paths = UI.PickFiles("拾简个人记录|*.sjbackup", false);
            if (paths.Length == 0)
                return;
            var set = RecordBackup.Read(paths[0]);
            if (set.Items.Count == 0)
            {
                activity.Text = "备份中未找到记录。";
                return;
            }
            if (!owner.ReadyForRestore())
            {
                activity.Text = "请先完成进行中的任务并保存编辑。";
                return;
            }
            if (
                MessageBox.Show(
                    this,
                    "将恢复 "
                        + RecordBackup.Describe(set)
                        + "。\r\n\r\n同名记录将被替换，打开的工具页面会关闭。请先导出页面中还需要保留的临时内容。\r\n\r\n要恢复这份备份吗？",
                    "恢复个人记录",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2
                ) != DialogResult.Yes
            )
                return;
            string before = RecordBackup.Restore(LocalRecordFile.DirectoryPath, set);
            owner.ReloadRecords();
            activity.Text =
                "已恢复 "
                + set.Items.Count
                + " 份记录"
                + (before == null ? "" : "   ·   恢复前的副本位于记录目录中的「恢复前备份」");
        }
    }
}
