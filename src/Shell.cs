using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Xml.Linq;

namespace Shijian
{
    internal class ToolEntry
    {
        public InputKind Kind;
        public string Name,
            Group,
            Hint,
            Keywords,
            Icon;
        public Func<Page> Create;

        public ToolEntry(string group, string name, string hint, string words, int icon, Func<Page> create)
        {
            Group = group;
            Name = name;
            Hint = hint;
            Keywords = words;
            Icon = Char.ConvertFromUtf32(icon);
            Create = create;
        }

        public bool Matches(string s)
        {
            return (Name + " " + Group + " " + Hint + " " + Keywords).IndexOf(
                    s,
                    StringComparison.OrdinalIgnoreCase
                ) >= 0;
        }
    }

    internal class Tile : Button
    {
        readonly ToolEntry entry;
        bool over;
        readonly Font titleFont,
            descFont,
            iconFont;

        public Tile(ToolEntry tool, Action open)
        {
            entry = tool;
            AccessibleName = entry.Name;
            AccessibleDescription = entry.Hint;
            Cursor = Cursors.Hand;
            BackColor = Color.White;
            TextAlign = ContentAlignment.MiddleLeft;
            titleFont = new Font("Microsoft YaHei UI", 11, FontStyle.Bold);
            descFont = new Font("Microsoft YaHei UI", 9);
            iconFont = new Font("Segoe MDL2 Assets", 15);
            DoubleBuffered = true;
            Click += (s, e) => open();
            SetStyle(ControlStyles.UserPaint, true);
            Margin = new Padding(0, 0, 10, 10);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            over = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            over = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float scale = g.DpiX / 96f;
            int pad = (int)(14 * scale),
                box = (int)(31 * scale);
            g.Clear(over ? Color.FromArgb(240, 247, 241) : Color.White);
            using (var edge = new Pen(Focused || over ? UI.Green : Color.FromArgb(205, 217, 208)))
                g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
            using (var accent = new SolidBrush(Color.FromArgb(224, 239, 228)))
                g.FillRectangle(accent, pad, pad, box, box);
            TextRenderer.DrawText(
                g,
                entry.Icon,
                iconFont,
                new Rectangle(pad, pad, box, box),
                UI.Green,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding
            );
            TextRenderer.DrawText(
                g,
                entry.Name,
                titleFont,
                new Rectangle(pad + box + pad / 2, pad, Width - box - 3 * pad, box),
                UI.Ink,
                TextFormatFlags.Left
                    | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPadding
            );
            TextRenderer.DrawText(
                g,
                entry.Hint,
                descFont,
                new Rectangle(pad, pad + box + pad / 2, Width - 2 * pad, Height - box - 2 * pad),
                UI.Muted,
                TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding
            );
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                titleFont.Dispose();
                descFont.Dispose();
                iconFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal class MainWindow : Form
    {
        readonly List<ToolEntry> tools = new List<ToolEntry>();
        internal IList<ToolEntry> Catalog
        {
            get { return tools.AsReadOnly(); }
        }
        readonly Dictionary<string, Page> pages = new Dictionary<string, Page>();
        readonly Dictionary<string, Button> nav = new Dictionary<string, Button>();
        readonly LocalRecordFile pref = new LocalRecordFile("favorites");
        List<string> favorites;
        readonly Panel host;
        readonly FlowLayoutPanel menu,
            tiles;
        readonly TableLayoutPanel home;
        readonly TextBox search;
        readonly Label heading,
            matchCount,
            breadcrumb;
        readonly FlowLayoutPanel toolbar;
        readonly Button pin;
        ToolEntry selected;
        string category = "全部工具";
        static readonly string[] Defaults =
        {
            "截图提字",
            "图片瘦身",
            "资料找句",
            "PDF 排页与合并",
            "常用短语",
            "到期清单",
        };

        public MainWindow()
        {
            Text = "拾简 · 本地工具箱";
            Font = new Font("Microsoft YaHei UI", 10f);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = UI.Paper;
            MinimumSize = new Size(780, 560);
            ClientSize = new Size(1090, 730);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Register();
            try
            {
                var list = pref.Read();
                favorites =
                    list.Attribute("saved") == null
                        ? Defaults.ToList()
                        : list.Elements("tool").Select(x => x.Value).ToList();
            }
            catch
            {
                favorites = Defaults.ToList();
            }
            var rail = new Panel
            {
                Dock = DockStyle.Left,
                Width = 180,
                BackColor = UI.Rail,
            };
            var brand = new Label
            {
                Text = "拾简",
                ForeColor = Color.White,
                Dock = DockStyle.Top,
                Height = 88,
                Font = new Font("Microsoft YaHei UI", 25, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(18, 0, 0, 0),
            };
            menu = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(10, 0, 0, 0),
            };
            Nav("全部工具");
            Nav("我的常用");
            var section = UI.Label("按用途", 9);
            section.ForeColor = Color.FromArgb(164, 195, 184);
            section.Margin = new Padding(10, 20, 0, 5);
            menu.Controls.Add(section);
            foreach (var group in tools.Select(t => t.Group).Distinct())
                Nav(group);
            var about = UI.Button("使用说明与许可", About);
            about.Dock = DockStyle.Bottom;
            about.BackColor = UI.Rail;
            about.ForeColor = Color.FromArgb(184, 206, 195);
            about.FlatAppearance.BorderSize = 0;
            var active = UI.Button(
                "进行中的工具",
                () =>
                {
                    var running = pages.Where(x => x.Value.LiveStatus != null).ToArray();
                    if (running.Length == 1)
                    {
                        OpenTool(tools.First(x => x.Name == running[0].Key));
                        return;
                    }
                    var popup = new ContextMenuStrip();
                    foreach (var pair in running)
                    {
                        var tool = tools.First(x => x.Name == pair.Key);
                        popup.Items.Add(
                            tool.Name + "   " + pair.Value.LiveStatus,
                            null,
                            (s, e) => OpenTool(tool)
                        );
                    }
                    popup.Closed += (s, e) => popup.Dispose();
                    popup.Show(Cursor.Position);
                },
                true
            );
            active.Dock = DockStyle.Bottom;
            active.Visible = false;
            var activity = new Timer { Interval = 1000 };
            activity.Tick += (s, e) =>
            {
                int n = pages.Values.Count(p => p.LiveStatus != null);
                active.Visible = n > 0;
                active.Text = "进行中  ·  " + n;
            };
            activity.Start();
            Disposed += (s, e) => activity.Dispose();
            rail.Controls.Add(menu);
            rail.Controls.Add(brand);
            rail.Controls.Add(active);
            rail.Controls.Add(about);
            var client = new Panel { Dock = DockStyle.Fill };
            host = new Panel { Dock = DockStyle.Fill, BackColor = UI.Paper };
            toolbar = UI.Bar();
            toolbar.Dock = DockStyle.Top;
            toolbar.Padding = new Padding(22, 7, 8, 0);
            toolbar.Visible = false;
            breadcrumb = UI.Label("", 9);
            breadcrumb.Margin = new Padding(0, 9, 12, 0);
            pin = UI.Button("加入常用", TogglePin);
            toolbar.Controls.AddRange(
                new Control[]
                {
                    UI.Button("返回目录", () => ShowHome(category)),
                    breadcrumb,
                    pin,
                    UI.Button(
                        "创建快捷方式",
                        () =>
                        {
                            if (selected != null)
                                ToolShortcut.Choose(this, selected.Name);
                        }
                    ),
                }
            );
            client.Controls.Add(host);
            client.Controls.Add(toolbar);
            Controls.Add(client);
            Controls.Add(rail);
            home = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(24, 22, 14, 10),
            };
            home.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            home.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            home.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            home.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            home.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            heading = UI.Label("全部工具", 23, true);
            home.Controls.Add(heading, 0, 0);
            search = new TextBox
            {
                Width = 270,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 6, 9, 4),
                AccessibleName = "搜索所有工具",
            };
            home.Controls.Add(UI.Bar(UI.Label("搜索"), search, UI.Label("Ctrl + K", 9)), 0, 1);
            matchCount = UI.Label("", 9);
            matchCount.ForeColor = UI.Muted;
            matchCount.Margin = new Padding(0, 7, 0, 12);
            home.Controls.Add(matchCount, 0, 2);
            tiles = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                WrapContents = true,
                Margin = new Padding(0),
            };
            home.Controls.Add(tiles, 0, 3);
            host.Controls.Add(home);
            search.TextChanged += (s, e) => RefreshTiles();
            search.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    var first = Filtered().FirstOrDefault();
                    if (first != null)
                        OpenTool(first);
                    e.SuppressKeyPress = true;
                }
            };
            Drops.Watch(tiles, f => tools.Any(x => Drops.Fits(x.Kind, f)), SelectDrop);
            tiles.ClientSizeChanged += (s, e) => ResizeTiles();
            ShowHome("全部工具");
            float dpi = DpiLayout.ScaleFor(this);
            DpiLayout.Prepare(this, dpi);
            var available = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(
                Math.Min((int)(780 * dpi), available.Width),
                Math.Min((int)(560 * dpi), available.Height)
            );
            ClientSize = new Size(
                Math.Min((int)(1090 * dpi), Math.Max(650, available.Width - 48)),
                Math.Min((int)(730 * dpi), Math.Max(450, available.Height - 90))
            );
            Shown += (s, e) =>
            {
                var screen = Screen.FromControl(this).WorkingArea;
                if (Width > screen.Width || Height > screen.Height)
                    Bounds = screen;
            };
            FormClosing += (s, e) =>
            {
                var busy = pages.Where(x => x.Value.Busy).Select(x => x.Key).ToList();
                if (busy.Count > 0)
                {
                    e.Cancel = true;
                    MessageBox.Show("请先完成或取消当前任务：" + String.Join("、", busy), "拾简工具箱");
                }
                else if (pages.Values.Any(p => !p.CanClose()))
                    e.Cancel = true;
            };
        }

        void Add(
            string group,
            string name,
            string hint,
            string words,
            int icon,
            Func<Page> make,
            InputKind kind = InputKind.None
        )
        {
            tools.Add(new ToolEntry(group, name, hint, words, icon, make) { Kind = kind });
        }

        void Register()
        {
            Add(
                "图片与影音",
                "图片瘦身",
                "按指定 KB 压缩照片，可直接提交报名附件。",
                "jpg jpeg png 压缩 体积 照片",
                0xEB9F,
                () => new ShrinkPage(),
                InputKind.Images
            );
            Add(
                "图片与影音",
                "长图与拼版",
                "把聊天截图纵向拼接，或将照片排成网格。",
                "合成 拼图 联系表 长截图",
                0xECA5,
                () => new JoinPage(),
                InputKind.Images
            );
            Add(
                "图片与影音",
                "截图遮挡与水印",
                "框住私人信息，给截图和材料加用途水印。",
                "涂黑 马赛克 打码 隐私",
                0xE72E,
                () => new RedactPage(),
                InputKind.Image
            );
            Add(
                "图片与影音",
                "截图提字",
                "粘贴截图，从图片中识别可复制的文字。",
                "ocr 识别 提取文字",
                0xE8A5,
                () => new OcrPage(),
                InputKind.Image
            );
            Add(
                "图片与影音",
                "音视频剪转",
                "裁剪录屏、压缩画面、静音或单独导出声音。",
                "mp4 mp3 wav aac 剪辑 音轨",
                0xE714,
                () => new MediaPage(),
                InputKind.Media
            );
            Add(
                "PDF 与材料",
                "PDF 排页与合并",
                "合并文档、提取指定页、倒序、旋转页面。",
                "拆分 分割 文件 合并pdf",
                0xE8A9,
                () => new BindPage(),
                InputKind.Pdfs
            );
            Add(
                "PDF 与材料",
                "照片成册 PDF",
                "把发票、照片和笔记按顺序排成一份 PDF。",
                "图片转pdf 扫描件 报销",
                0xE8F1,
                () => new ScanBookPage(),
                InputKind.Images
            );
            Add(
                "PDF 与材料",
                "PDF 转图片",
                "按页码导出 PNG，宽度可以自行指定。",
                "pdf转png 图片 截图",
                0xE91B,
                () => new PdfPage(),
                InputKind.Pdf
            );
            Add(
                "文件整理",
                "资料找句",
                "按原话寻找文档、幻灯片、笔记里的出处。",
                "搜索 检索 查找 word ppt txt md",
                0xE721,
                () => new SearchPage(),
                InputKind.Folder
            );
            Add(
                "文件整理",
                "批量命名",
                "预览编号、日期与名称替换，导出命名副本。",
                "重命名 改名 整理",
                0xE8AC,
                () => new NamePage(),
                InputKind.AnyFiles
            );
            Add(
                "文件整理",
                "重复文件",
                "按内容找出重复文件，导出分组清单。",
                "查重 磁盘 sha256",
                0xE8C8,
                () => new DupePage(),
                InputKind.Folder
            );
            Add(
                "文件整理",
                "文件夹核对",
                "查出备份缺少的文件，以及内容有变化的副本。",
                "比对 同步 对账 增量 备份",
                0xE8B7,
                () => new FolderPage()
            );
            Add(
                "文件整理",
                "大文件分卷",
                "把大文件切成小附件，再完整校验还原。",
                "拆分 合并 附件 分块",
                0xE8B0,
                () => new PartPage(),
                InputKind.File
            );
            Add(
                "文字与效率",
                "常用短语",
                "保存常用回复，按变量填写称呼和日期。",
                "话术 模板 剪贴板 快捷回复",
                0xE8BD,
                () => new PhrasePage()
            );
            Add(
                "文字与效率",
                "文本清理",
                "去空行、去重、统一空白和全半角。",
                "清洗 去重 排版 文本",
                0xE8AB,
                () => new CleanPage()
            );
            Add(
                "文字与效率",
                "版本对照",
                "查看两版文字中新增、删除和改写的行。",
                "diff 比较 对比 差异",
                0xE8EF,
                () => new DiffPage()
            );
            Add(
                "文字与效率",
                "专注计时",
                "按事项计时，暂停、接着做，回看完成记录。",
                "番茄钟 倒计时 工作 休息",
                0xE916,
                () => new FocusPage()
            );
            Add(
                "日常生活",
                "二维码互传",
                "向手机传文字、网址和入网码，也能识别码图。",
                "qr wifi 扫码 条码 二维码",
                0xED14,
                () => new CodePage()
            );
            Add(
                "日常生活",
                "多人分账",
                "按每笔参与人分摊，算出谁该转给谁。",
                "aa 聚餐 旅行 账单 垫付",
                0xE8C7,
                () => new SplitPage()
            );
            Add(
                "日常生活",
                "到期清单",
                "管理续费、保修和归还日期，可导出日历。",
                "ics 提醒 订阅 到期 续费",
                0xE787,
                () => new DuePage()
            );
            RegisterMore();
        }

        void RegisterMore()
        {
            Add(
                "PDF 与材料",
                "纸张拍照扶正",
                "拖动四角，把斜拍的票据、笔记变成平直的扫描图。",
                "扫描件 裁剪 透视 扶正 文档 黑白",
                0xE8B9,
                () => new DeskScanPage(),
                InputKind.Image
            );
            Add(
                "日常生活",
                "出发与返程清单",
                "出发时装包，返程时只核对需要带回的物品。",
                "行李 旅行 出差 打包 打印 清点 行李单",
                0xE821,
                () => new PackingPage()
            );
            Add(
                "文字与效率",
                "工作流水与周报",
                "记录项目进展与用时，把本周工作整理成周报。",
                "工作日志 工时 总结 复盘 周报 待办",
                0xE9D2,
                () => new WeeklyPage()
            );
            Add(
                "图片与影音",
                "图片改动对照",
                "滑动对照两版截图，逐像素标出变化范围。",
                "设计 比较 界面 像素 找不同 diff 前后",
                0xE8B7,
                () => new ImageComparePage(),
                InputKind.ImagePair
            );
            Add(
                "文件整理",
                "资料交接包",
                "把选定文件和一份可搜索的目录一起交给同事。",
                "索引 html zip 交付 项目 资料 打包",
                0xE8B7,
                () => new ParcelPage(),
                InputKind.Folder
            );
            Add(
                "文字与效率",
                "随手写草稿",
                "自动保存写作、提示词和临时想法，随时找回旧版本。",
                "笔记 草稿箱 备忘 文本 markdown 保存",
                0xE8A5,
                () => new DraftPage()
            );
            Add(
                "文字与效率",
                "聊天文字脱敏",
                "给聊天记录、工单和提示词中的私人信息换上代号。",
                "打码 匿名 邮箱 手机号 身份证 隐私 脱敏",
                0xE72E,
                () => new MaskPage()
            );
            Add(
                "文件整理",
                "照片日期归档",
                "读取拍摄日期和文件名，把照片复制到年月目录。",
                "相机 相册 手机 exif 整理 分类",
                0xE8B7,
                () => new AlbumPage(),
                InputKind.Folder
            );
            Add(
                "图片与影音",
                "字幕校时",
                "整体平移字幕或用两处锚点校正时间漂移。",
                "srt vtt 视频 字幕延迟 双锚点",
                0xE7F0,
                () => new SubtitlePage(),
                InputKind.Subtitle
            );
            Add(
                "文字与效率",
                "文字分享卡",
                "将笔记和公告排成可分享的长图或分页卡片。",
                "朋友圈 海报 长图 摘录 配图 分享文字",
                0xE8A4,
                () => new CardPage()
            );


















        }

        void Nav(string group)
        {
            var b = new Button
            {
                Text = group,
                Width = 150,
                Height = 38,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 0, 0, 0),
                Cursor = Cursors.Hand,
                FlatStyle = FlatStyle.Flat,
                BackColor = UI.Rail,
                ForeColor = Color.White,
                Margin = new Padding(0, 0, 0, 4),
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(45, 82, 77);
            b.Click += (s, e) => ShowHome(group);
            nav[group] = b;
            menu.Controls.Add(b);
        }

        IEnumerable<ToolEntry> Filtered()
        {
            var q = search.Text.Trim();
            if (q.Length > 0)
                return tools.Where(t => t.Matches(q));
            if (category == "我的常用")
                return favorites.Select(n => tools.FirstOrDefault(t => t.Name == n)).Where(t => t != null);
            if (category == "全部工具")
                return tools;
            return tools.Where(t => t.Group == category);
        }

        void RefreshTiles()
        {
            tiles.SuspendLayout();
            try
            {
                foreach (Control ctl in tiles.Controls.Cast<Control>().ToList())
                    ctl.Dispose();
                var entries = Filtered().ToList();
                foreach (var entry in entries)
                {
                    var item = entry;
                    var tile = new Tile(item, () => OpenTool(item));
                    tiles.Controls.Add(tile);
                    Drops.Watch(
                        tile,
                        f => tools.Any(x => Drops.Fits(x.Kind, f)),
                        f =>
                        {
                            if (Drops.Fits(item.Kind, f))
                                Route(item, f);
                            else
                                SelectDrop(f);
                        }
                    );
                }
                heading.Text = search.Text.Trim().Length > 0 ? "搜索结果" : category;
                matchCount.Text =
                    entries.Count == 0
                        ? (
                            category == "我的常用" && search.Text.Length == 0
                                ? "打开工具后可将它加入常用。"
                                : "没有找到匹配工具，试试「压缩」「发票」或「截图」。"
                        )
                        : entries.Count + " 款工具   ·   也可以把文件拖到工具卡片上";
                tiles.AutoScrollPosition = Point.Empty;
                ResizeTiles();
            }
            finally
            {
                tiles.ResumeLayout();
            }
        }

        void ResizeTiles()
        {
            if (tiles.Controls.Count == 0 || tiles.ClientSize.Width < 50)
                return;
            float scale;
            using (var g = CreateGraphics())
                scale = g.DpiX / 96f;
            int avail = tiles.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 3;
            int columns = Math.Min(3, Math.Max(1, avail / (int)(218 * scale)));
            int gap = (int)(10 * scale);
            var size = new Size(Math.Max(80, avail / columns - gap), (int)(102 * scale));
            foreach (Control tile in tiles.Controls)
            {
                if (tile.Size != size)
                    tile.Size = size;
                tile.Margin = new Padding(0, 0, gap, gap);
            }
        }

        void ColorNav(string key)
        {
            foreach (var pair in nav)
                pair.Value.BackColor = pair.Key == key ? UI.Green : UI.Rail;
        }

        void ShowHome(string group)
        {
            Text = "拾简 · 本地工具箱";
            selected = null;
            category = group;
            foreach (var page in pages.Values)
                page.Visible = false;
            toolbar.Visible = false;
            home.Visible = true;
            home.BringToFront();
            ColorNav(group);
            if (search.Text.Length > 0)
                search.Clear();
            else
                RefreshTiles();
        }

        internal void OpenTool(ToolEntry entry)
        {
            Page page;
            if (!pages.TryGetValue(entry.Name, out page))
            {
                page = entry.Create();
                DpiLayout.Prepare(page, DpiLayout.ScaleFor(this));
                page.Visible = false;
                pages.Add(entry.Name, page);
                host.Controls.Add(page);
            }
            foreach (var other in pages.Values)
                if (other != page)
                    other.Visible = false;
            selected = entry;
            home.Visible = false;
            toolbar.Visible = true;
            page.Visible = true;
            page.BringToFront();
            breadcrumb.Text = entry.Group;
            pin.Text = favorites.Contains(entry.Name) ? "移出常用" : "加入常用";
            ColorNav(entry.Group);
            Text = entry.Name + " · 拾简工具箱";
        }

        void Route(ToolEntry entry, string[] files)
        {
            OpenTool(entry);
            if (pages[entry.Name].Busy)
            {
                MessageBox.Show("此工具正在处理任务，请稍后添加文件。", "拾简工具箱");
                return;
            }
            pages[entry.Name].ReceiveFiles(files);
        }

        internal void OpenLaunch(string[] paths)
        {
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            BringToFront();
            Activate();
            if (paths.Length == 0)
                return;
            if (!Enabled)
            {
                var delayed = new Timer { Interval = 400 };
                delayed.Tick += (s, e) =>
                {
                    if (IsDisposed)
                    {
                        delayed.Dispose();
                        return;
                    }
                    if (Enabled)
                    {
                        delayed.Stop();
                        delayed.Dispose();
                        OpenLaunch(paths);
                    }
                };
                delayed.Start();
                return;
            }
            ShowHome("全部工具");
            if (paths.Length == 2 && paths[0] == "--tool")
            {
                var tool = tools.FirstOrDefault(x => x.Name == paths[1]);
                if (tool != null)
                    OpenTool(tool);
                else
                {
                    search.Text = paths[1];
                    search.Focus();
                }
                return;
            }
            ShowDrop(paths, tiles.PointToScreen(new Point(12, 12)));
        }

        internal void SelectDrop(string[] files)
        {
            ShowDrop(files, Cursor.Position);
        }

        void ShowDrop(string[] files, Point screenPoint)
        {
            if (files == null || files.Length == 0)
                return;
            var available = tools.Where(x => Drops.Fits(x.Kind, files)).ToList();
            if (available.Count == 0)
                return;
            var popup = new ContextMenuStrip();
            popup.Items.Add("用哪款工具处理 " + files.Length + " 个项目？").Enabled = false;
            popup.Items.Add(new ToolStripSeparator());
            foreach (var tool in available)
            {
                var entry = tool;
                popup.Items.Add(entry.Name, null, (s, e) => Route(entry, files));
            }
            popup.Closed += (s, e) => popup.Dispose();
            popup.Show(screenPoint);
        }

        void TogglePin()
        {
            if (selected == null)
                return;
            var stored = pref.Read();
            var next =
                stored.Attribute("saved") == null
                    ? Defaults.ToList()
                    : stored.Elements("tool").Select(x => x.Value).ToList();
            if (!next.Remove(selected.Name))
                next.Add(selected.Name);
            pref.Write(
                new XElement(
                    "favorites",
                    new XAttribute("saved", true),
                    next.Select(s => new XElement("tool", s))
                )
            );
            favorites = next;
            pin.Text = next.Contains(selected.Name) ? "移出常用" : "加入常用";
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == (Keys.Control | Keys.K))
            {
                ShowHome("全部工具");
                search.Focus();
                search.SelectAll();
                return true;
            }
            if (key == (Keys.Alt | Keys.Left) && selected != null)
            {
                ShowHome(category);
                return true;
            }
            return base.ProcessCmdKey(ref msg, key);
        }

        internal bool FlushDrafts()
        {
            return pages.Values.OfType<DraftPage>().All(p => p.Flush());
        }

        internal bool ReadyForRestore()
        {
            return !pages.Values.Any(p => p.LiveStatus != null) && pages.Values.All(p => p.CanClose());
        }

        internal void ReloadRecords()
        {
            foreach (var p in pages.Values.ToList())
                p.Dispose();
            pages.Clear();
            var data = pref.Read();
            favorites =
                data.Attribute("saved") == null
                    ? Defaults.ToList()
                    : data.Elements("tool").Select(x => x.Value).ToList();
            ShowHome("全部工具");
        }

        void About()
        {
            using (var form = new GuideDialog(this))
                form.ShowDialog(this);
        }
    }
}
