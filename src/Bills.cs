using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal class Bill
    {
        public DateTime When;
        public decimal Amount;
        public string Direction,
            Category,
            Payee,
            Item,
            Status,
            Id,
            From,
            Sheet;
        public int Row;
    }

    internal class BillReport
    {
        public List<Bill> Items = new List<Bill>();
        public List<string> Issues = new List<string>();
        public int Duplicates,
            Other;
    }

    internal static class Bills
    {
        static string Canon(string v)
        {
            return v.Trim()
                .Trim('\uFEFF')
                .Normalize(NormalizationForm.FormKC)
                .Replace(" ", "")
                .ToLowerInvariant();
        }

        static int Column(string[] headers, params string[] aliases)
        {
            foreach (var s in aliases)
            {
                int n = Array.IndexOf(headers, s);
                if (n >= 0)
                    return n;
            }
            return -1;
        }

        static string At(object[] row, int i)
        {
            return i >= 0 && i < row.Length ? Tabular.Text(row[i]).Trim() : "";
        }

        class Map
        {
            public int Date,
                Direction,
                Amount,
                Category,
                Payee,
                Item,
                Status,
                Id;
            public string Layout;
        }

        static Map Header(object[] cells)
        {
            var h = cells.Select(v => Canon(Tabular.Text(v))).ToArray();
            var m = new Map
            {
                Date = Column(h, "交易时间", "交易日期", "记账日期", "日期", "时间"),
                Direction = Column(h, "收/支", "收支", "收支类型", "收支方向", "方向"),
                Amount = Column(h, "金额(元)", "交易金额(元)", "交易金额", "金额", "金额(人民币)"),
                Category = Column(h, "交易分类", "交易类型", "分类", "类别"),
                Payee = Column(h, "交易对方", "对方名称", "商户名称", "商户", "对方"),
                Item = Column(h, "商品说明", "商品", "商品名称", "事项", "摘要", "备注"),
                Status = Column(h, "交易状态", "当前状态", "状态"),
                Id = Column(h, "交易订单号", "交易单号", "交易号", "订单号"),
            };
            m.Layout =
                h.Contains("交易单号") ? "微信"
                : h.Contains("交易订单号") ? "支付宝"
                : "通用";
            return m.Date >= 0 && m.Direction >= 0 && m.Amount >= 0 ? m : null;
        }

        static string Key(params string[] parts)
        {
            var b = new StringBuilder();
            foreach (var p in parts)
                b.Append(p.Length).Append(':').Append(p);
            return b.ToString();
        }

        public static BillReport Read(string[] paths, CancellationToken t, IProgress<string> p)
        {
            var report = new BillReport();
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in paths)
            {
                p.Report("读取账单 " + Path.GetFileName(file));
                bool found = false;
                int sheet = 0;
                Map map = null;
                foreach (var row in Tabular.Read(file, t))
                {
                    if (row.SheetNumber != sheet)
                    {
                        sheet = row.SheetNumber;
                        map = null;
                    }
                    if (row.Cells.Length == 0)
                        continue;
                    if (map == null)
                    {
                        map = Header(row.Cells);
                        if (map != null)
                            found = true;
                        continue;
                    }
                    var values = row.Cells;
                    string when = At(values, map.Date),
                        dir = At(values, map.Direction),
                        amt = At(values, map.Amount);
                    if (when == "" && dir == "" && amt == "")
                        continue;
                    DateTime date;
                    decimal amount;
                    string money = amt.Normalize(NormalizationForm.FormKC)
                        .Replace("¥", "")
                        .Replace("元", "")
                        .Replace(",", "")
                        .Trim();
                    if (
                        !DateTime.TryParse(
                            when,
                            CultureInfo.GetCultureInfo("zh-CN"),
                            DateTimeStyles.AllowWhiteSpaces,
                            out date
                        )
                        || !Decimal.TryParse(
                            money,
                            NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                            CultureInfo.InvariantCulture,
                            out amount
                        )
                    )
                    {
                        if (Header(values) != null)
                            continue;
                        report.Issues.Add(
                            Path.GetFileName(file)
                                + " / "
                                + row.Sheet
                                + " 第 "
                                + row.Number
                                + " 行：日期或金额无法识别"
                        );
                        continue;
                    }
                    string status = At(values, map.Status),
                        type = At(values, map.Category);
                    string direction =
                        (dir == "收入" || dir == "收") ? "收入"
                        : (dir == "支出" || dir == "支") ? "支出"
                        : "其他";
                    if (status.Contains("关闭") || status.Contains("失败") || status.Contains("已取消"))
                        direction = "其他";
                    var b = new Bill
                    {
                        When = date,
                        Amount = amount,
                        Direction = direction,
                        Category = type == "" ? "未分类" : type,
                        Payee = At(values, map.Payee),
                        Item = At(values, map.Item),
                        Status = status,
                        Id = At(values, map.Id),
                        From = Path.GetFileName(file),
                        Sheet = row.Sheet,
                        Row = row.Number,
                    };
                    if (
                        b.Id.Length > 0
                        && b.Id != "/"
                        && b.Id != "--"
                        && !known.Add(
                            Key(
                                map.Layout,
                                b.Id,
                                b.When.ToString("O"),
                                b.Direction,
                                b.Amount.ToString("G29"),
                                b.Status,
                                b.Item,
                                b.Payee,
                                b.Category
                            )
                        )
                    )
                    {
                        report.Duplicates++;
                        continue;
                    }
                    if (direction == "其他")
                        report.Other++;
                    report.Items.Add(b);
                    if (report.Items.Count > 400000)
                        throw new ArgumentException("本次账单超过 40 万行，请按年度分批。");
                }
                if (!found)
                    report.Issues.Add(
                        Path.GetFileName(file) + "：没有找到包含交易时间、收支方向和金额的表头。"
                    );
            }
            return report;
        }
    }

    internal class BillBars : Control
    {
        public List<KeyValuePair<string, decimal>> Values = new List<KeyValuePair<string, decimal>>();

        public BillBars()
        {
            Dock = DockStyle.Fill;
            DoubleBuffered = true;
            BackColor = UI.Paper;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Values.Count == 0)
                return;
            float scale = e.Graphics.DpiX / 96;
            int row = Math.Max(1, Math.Min((int)(35 * scale), (Height - 4) / Values.Count));
            int label = Math.Min((int)(120 * scale), Width / 3),
                right = (int)(112 * scale);
            decimal peak = Values.Max(x => x.Value);
            if (peak <= 0)
                return;
            using (var fill = new SolidBrush(UI.Green))
            using (var track = new SolidBrush(Color.FromArgb(226, 237, 228)))
            {
                for (int i = 0; i < Values.Count; i++)
                {
                    var item = Values[i];
                    int y = i * row,
                        w = Math.Max(0, Width - label - right - 8);
                    TextRenderer.DrawText(
                        e.Graphics,
                        item.Key,
                        Font,
                        new Rectangle(0, y, label - 3, row),
                        UI.Ink,
                        TextFormatFlags.EndEllipsis
                            | TextFormatFlags.VerticalCenter
                            | TextFormatFlags.SingleLine
                    );
                    int height = Math.Max(2, (int)(8 * scale)),
                        top = y + (row - height) / 2;
                    e.Graphics.FillRectangle(track, label, top, w, height);
                    e.Graphics.FillRectangle(fill, label, top, (float)(item.Value / peak) * w, height);
                    TextRenderer.DrawText(
                        e.Graphics,
                        "¥" + item.Value.ToString("N2"),
                        Font,
                        new Rectangle(label + w, y, right, row),
                        UI.Ink,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                    );
                }
            }
        }
    }

    internal class BillsPage : Page
    {
        readonly ComboBox month,
            dir;
        readonly TextBox query;
        readonly Label totals;
        readonly ListView list;
        readonly BillBars bars;
        readonly Button errors,
            save;
        BillReport report;
        List<Bill> filtered = new List<Bill>();
        string[] inputs = new string[0];
        bool filling;
        readonly System.Windows.Forms.Timer delay;

        public BillsPage()
            : base(
                "账单流水汇总",
                "导入含交易时间、收支方向和金额的账单明细。按原表汇总收入与支出，关闭、失败和非收支行单列为「其他」。"
            )
        {
            month = UI.Combo("全部月份");
            month.Width = 125;
            dir = UI.Combo("全部方向", "支出", "收入", "其他");
            dir.Width = 108;
            query = new TextBox { Width = 138 };
            Add(
                UI.Bar(
                    UI.Button("选择一组账单", async () => await LoadFiles(), true),
                    month,
                    dir,
                    UI.Label("搜索"),
                    query
                )
            );
            totals = UI.Label("尚未载入账单", 13, true);
            Add(totals);
            Add(UI.Label("当前筛选的支出分类（前六项）", 9));
            bars = new BillBars();
            Add(bars, 38);
            list = UI.Grid(
                "日期",
                145,
                "方向",
                65,
                "金额",
                90,
                "类别",
                115,
                "对方",
                155,
                "商品 / 说明",
                230,
                "状态",
                105
            );
            Add(list, 62);
            errors = UI.Button(
                "查看导入异常",
                () =>
                {
                    if (report != null)
                        ReportView.Show(this, "导入异常", report.Issues);
                }
            );
            save = UI.Button("导出筛选明细", async () => await Save());
            errors.Enabled = save.Enabled = false;
            Add(UI.Bar(save, errors));
            list.DoubleClick += (s, e) =>
            {
                if (list.SelectedItems.Count > 0)
                {
                    var b = (Bill)list.SelectedItems[0].Tag;
                    ReportView.Show(
                        this,
                        "交易明细",
                        new[]
                        {
                            b.When.ToString("yyyy-MM-dd HH:mm:ss") + "   " + b.Direction + "   ¥" + b.Amount,
                            b.Payee,
                            b.Item,
                            b.Category + "   " + b.Status,
                            "交易号  " + b.Id,
                            "来源  " + b.From + " / " + b.Sheet + " 第 " + b.Row + " 行",
                        }
                    );
                }
            };
            delay = new System.Windows.Forms.Timer { Interval = 220 };
            delay.Tick += (s, e) =>
            {
                delay.Stop();
                Filter();
            };
            query.TextChanged += (s, e) =>
            {
                delay.Stop();
                delay.Start();
            };
            month.SelectedIndexChanged += (s, e) =>
            {
                if (!filling)
                    Filter();
            };
            dir.SelectedIndexChanged += (s, e) =>
            {
                if (!filling)
                    Filter();
            };
            Disposed += (s, e) => delay.Dispose();
        }

        public override async void ReceiveFiles(string[] files)
        {
            await OpenInput(files);
        }

        async Task LoadFiles()
        {
            var files = UI.PickFiles(Tabular.Filter);
            await OpenInput(files);
        }

        async Task OpenInput(string[] files)
        {
            if (files.Length == 0)
                return;
            await Run(
                async (t, p) =>
                {
                    var read = await Task.Run(() => Bills.Read(files, t, p), t);
                    report = read;
                    inputs = files;
                    filling = true;
                    try
                    {
                        month.Items.Clear();
                        month.Items.Add("全部月份");
                        month.Items.AddRange(
                            report
                                .Items.Select(b => b.When.ToString("yyyy-MM"))
                                .Distinct()
                                .OrderByDescending(s => s)
                                .Cast<object>()
                                .ToArray()
                        );
                        month.SelectedIndex = dir.SelectedIndex = 0;
                        query.Clear();
                    }
                    finally
                    {
                        filling = false;
                    }
                    errors.Enabled = report.Issues.Count > 0;
                    Filter();
                    return State.Text;
                }
            );
        }

        void Filter()
        {
            if (report == null)
                return;
            string m = month.SelectedIndex <= 0 ? null : month.Text,
                d = dir.SelectedIndex <= 0 ? null : dir.Text,
                q = query.Text.Trim();
            filtered = report
                .Items.Where(b =>
                    (m == null || b.When.ToString("yyyy-MM") == m)
                    && (d == null || b.Direction == d)
                    && (
                        q.Length == 0
                        || (b.Item + " " + b.Payee + " " + b.Category + " " + b.Status + " " + b.Id).IndexOf(
                            q,
                            StringComparison.OrdinalIgnoreCase
                        ) >= 0
                    )
                )
                .OrderByDescending(b => b.When)
                .ToList();
            totals.Text =
                "支出 ¥"
                + filtered.Where(b => b.Direction == "支出").Sum(b => b.Amount).ToString("N2")
                + "     收入 ¥"
                + filtered.Where(b => b.Direction == "收入").Sum(b => b.Amount).ToString("N2");
            bars.Values = filtered
                .Where(b => b.Direction == "支出")
                .GroupBy(b => b.Category)
                .Select(g => new KeyValuePair<string, decimal>(g.Key, g.Sum(b => b.Amount)))
                .Where(x => x.Value > 0)
                .OrderByDescending(x => x.Value)
                .Take(6)
                .ToList();
            bars.Invalidate();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var b in filtered.Take(1500))
                    UI.AddRow(
                        list,
                        b,
                        b.When.ToString("yyyy-MM-dd HH:mm"),
                        b.Direction,
                        b.Amount.ToString("0.00"),
                        b.Category,
                        b.Payee,
                        b.Item,
                        b.Status
                    );
            }
            finally
            {
                list.EndUpdate();
            }
            save.Enabled = filtered.Count > 0;
            State.Text =
                "当前 "
                + filtered.Count
                + " 笔   ·   导入时略过 "
                + report.Duplicates
                + " 条有交易号的相同明细   ·   异常 "
                + report.Issues.Count
                + (filtered.Count > 1500 ? "   ·   预览前 1500 笔" : "");
        }

        async Task Save()
        {
            var file = UI.SaveAs("账单明细.xlsx", "Excel 工作簿|*.xlsx");
            if (file == null)
                return;
            Files.RequireSeparate(file, inputs);
            var items = filtered;
            await Run(
                async (t, p) =>
                {
                    await Task.Run(
                        () =>
                        {
                            var table = new JoinedTable();
                            table.Headers.AddRange(
                                new[]
                                {
                                    "交易时间",
                                    "收支方向",
                                    "金额",
                                    "类别",
                                    "交易对方",
                                    "商品说明",
                                    "状态",
                                    "交易号",
                                    "来源文件",
                                    "工作表",
                                    "原行号",
                                }
                            );
                            var map = Enumerable.Range(0, table.Headers.Count).ToArray();
                            foreach (var b in items)
                                table.Rows.Add(
                                    new MergedRow
                                    {
                                        Map = map,
                                        Cells = new object[]
                                        {
                                            b.When,
                                            b.Direction,
                                            b.Amount,
                                            b.Category,
                                            b.Payee,
                                            b.Item,
                                            b.Status,
                                            b.Id,
                                            b.From,
                                            b.Sheet,
                                            b.Row,
                                        },
                                    }
                                );
                            Tabular.Xlsx(table, file, t);
                        },
                        t
                    );
                    return "已导出筛选后的 " + items.Count + " 笔明细   ·   " + file;
                }
            );
        }
    }
}
