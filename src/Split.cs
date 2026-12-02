using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

namespace Shijian
{
    internal class Expense
    {
        public string Item = "",
            Payer = "",
            Amount = "",
            Who = "";
    }

    internal static class Ledger
    {
        public static string[] Names(string raw)
        {
            return raw.Split(new[] { ',', '，', '、' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToArray();
        }

        static string Money(long cents)
        {
            return (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);
        }

        public static string Settle(string roster, List<Expense> entries)
        {
            var people = Names(roster);
            if (people.Length < 2 || people.Length > 200)
                throw new ArgumentException("请输入 2 至 200 位成员，用逗号分开。");
            if (people.Distinct().Count() != people.Length)
                throw new ArgumentException("成员名有重复，请用不同的称呼区分。");
            if (entries.Count == 0)
                throw new ArgumentException("请至少填一笔开支。");
            var paid = people.ToDictionary(p => p, p => 0L);
            var shares = people.ToDictionary(p => p, p => 0L);
            long total = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                string row = "第 " + (i + 1) + " 笔";
                var payer = e.Payer.Trim();
                if (!paid.ContainsKey(payer))
                    throw new ArgumentException(row + "的垫付人不在成员中。");
                decimal money;
                if (
                    !Decimal.TryParse(
                        e.Amount.Trim(),
                        NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,
                        out money
                    )
                    || money <= 0
                    || money > 1000000000m
                    || Decimal.Round(money, 2) != money
                )
                    throw new ArgumentException(row + "的金额需为大于零、最多两位小数的数值（上限 10 亿元）。");
                var group = String.IsNullOrWhiteSpace(e.Who) ? people : Names(e.Who);
                if (
                    group.Length == 0
                    || group.Distinct().Count() != group.Length
                    || group.Any(p => !paid.ContainsKey(p))
                )
                    throw new ArgumentException(row + "的参与人有重复或不在成员中。");
                long cents = (long)(money * 100m);
                total = checked(total + cents);
                paid[payer] += cents;
                for (int j = 0; j < group.Length; j++)
                {
                    long share =
                        cents / group.Length
                        + ((j + group.Length - i % group.Length) % group.Length < cents % group.Length ? 1 : 0);
                    shares[group[j]] += share;
                }
            }
            var net = people.ToDictionary(p => p, p => paid[p] - shares[p]);
            var debt = people.Where(p => net[p] < 0).OrderBy(p => net[p]).ToArray();
            var credit = people.Where(p => net[p] > 0).OrderByDescending(p => net[p]).ToArray();
            var sb = new StringBuilder();
            sb.AppendLine("共 " + entries.Count + " 笔   ·   合计 ¥" + Money(total));
            sb.AppendLine();
            sb.AppendLine("转账清单");
            int d = 0,
                c = 0;
            if (debt.Length == 0)
                sb.AppendLine("大家已结清。");
            while (d < debt.Length && c < credit.Length)
            {
                long amount = Math.Min(-net[debt[d]], net[credit[c]]);
                sb.AppendLine(debt[d] + " → " + credit[c] + "    ¥" + Money(amount));
                net[debt[d]] += amount;
                net[credit[c]] -= amount;
                if (net[debt[d]] == 0)
                    d++;
                if (net[credit[c]] == 0)
                    c++;
            }
            sb.AppendLine();
            sb.AppendLine("个人明细");
            foreach (var p in people)
                sb.AppendLine(p + "    垫付 ¥" + Money(paid[p]) + "    应摊 ¥" + Money(shares[p]));
            return sb.ToString();
        }

        public static void Save(string path, string names, List<Expense> entries)
        {
            var doc = new XDocument(
                new XElement(
                    "shijian-trip",
                    new XAttribute("version", 1),
                    new XElement("people", names),
                    entries.Select(e => new XElement(
                        "expense",
                        new XElement("item", e.Item),
                        new XElement("payer", e.Payer),
                        new XElement("amount", e.Amount),
                        new XElement("who", e.Who)
                    ))
                )
            );
            Files.Atomic(path, s => doc.Save(s), true);
        }

        public static List<Expense> Load(string path, out string names)
        {
            using (
                var reader = XmlReader.Create(
                    path,
                    new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        MaxCharactersInDocument = 3000000,
                        XmlResolver = null,
                    }
                )
            )
            {
                var root = XDocument.Load(reader).Root;
                if (
                    root == null
                    || root.Name != "shijian-trip"
                    || (string)root.Attribute("version") != "1"
                    || root.Element("people") == null
                )
                    throw new IOException("无法识别此账本格式。");
                names = (string)root.Element("people");
                return root.Elements("expense")
                    .Select(e => new Expense
                    {
                        Item = (string)e.Element("item") ?? "",
                        Payer = (string)e.Element("payer") ?? "",
                        Amount = (string)e.Element("amount") ?? "",
                        Who = (string)e.Element("who") ?? "",
                    })
                    .ToList();
            }
        }
    }

    internal class SplitPage : Page
    {
        readonly TextBox names,
            output;
        readonly DataGridView grid;
        bool dirty;

        public SplitPage()
            : base(
                "多人分账",
                "记下谁垫了钱、哪些人参与，再生成转账清单。金额精确到分，余下的分按账目次序轮流分配。"
            )
        {
            names = new TextBox { Width = 330 };
            Add(UI.Bar(UI.Label("成员（逗号分隔）"), names, UI.Button("载入示例", Example)));
            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = System.Drawing.Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                RowHeadersWidth = 36,
                AllowUserToAddRows = true,
                AllowUserToDeleteRows = true,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
            };
            grid.Columns.Add("item", "项目");
            grid.Columns.Add("payer", "垫付人");
            grid.Columns.Add("amount", "金额（元）");
            grid.Columns.Add("who", "参与人（留空为全员）");
            grid.Columns[3].FillWeight = 170;
            foreach (DataGridViewColumn col in grid.Columns)
                col.SortMode = DataGridViewColumnSortMode.NotSortable;
            Add(grid, 48);
            Add(
                UI.Bar(
                    UI.Button("计算转账", Calculate, true),
                    UI.Button("复制清单", () => Copy(output.Text)),
                    UI.Button("存账本", Save),
                    UI.Button("打开账本", LoadTrip),
                    UI.Button(
                        "移除当前行",
                        () =>
                        {
                            var r = grid.CurrentRow;
                            if (r != null && !r.IsNewRow)
                                grid.Rows.Remove(r);
                        }
                    )
                )
            );
            output = UI.Editor(true);
            Add(output, 52);
            names.TextChanged += (s, e) => Changed();
            grid.CellValueChanged += (s, e) => Changed();
            grid.RowsRemoved += (s, e) => Changed();
            grid.CellBeginEdit += (s, e) => Changed();
            State.Text = "填写成员和开支，或点「载入示例」试算";
        }

        void Changed()
        {
            if (output != null)
                output.Clear();
            dirty = true;
            State.Text = "账本有修改，请重新计算";
        }

        List<Expense> Read()
        {
            grid.EndEdit();
            var list = new List<Expense>();
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow)
                    continue;
                var v = row.Cells.Cast<DataGridViewCell>().Select(c => Convert.ToString(c.Value)).ToArray();
                if (v.All(String.IsNullOrWhiteSpace))
                    continue;
                list.Add(
                    new Expense
                    {
                        Item = v[0],
                        Payer = v[1],
                        Amount = v[2],
                        Who = v[3],
                    }
                );
            }
            return list;
        }

        void Calculate()
        {
            try
            {
                output.Text = Ledger.Settle(names.Text, Read());
                State.Text = "已算好，可以复制转账清单";
            }
            catch (ArgumentException ex)
            {
                State.Text = ex.Message;
            }
        }

        bool MayReplace()
        {
            return !dirty
                || (String.IsNullOrWhiteSpace(names.Text) && Read().Count == 0)
                || MessageBox.Show("替换当前账本？未保存的修改将丢失。", "多人分账", MessageBoxButtons.YesNo)
                    == DialogResult.Yes;
        }

        public override bool CanClose()
        {
            return !dirty
                || (String.IsNullOrWhiteSpace(names.Text) && Read().Count == 0)
                || MessageBox.Show("账本有未保存的内容，仍要退出吗？", "多人分账", MessageBoxButtons.YesNo)
                    == DialogResult.Yes;
        }

        void Example()
        {
            if (!MayReplace())
                return;
            names.Text = "阿宁，小周，林林";
            grid.Rows.Clear();
            grid.Rows.Add("晚餐", "阿宁", "198.50", "");
            grid.Rows.Add("打车", "小周", "42", "小周，林林");
            grid.Rows.Add("咖啡", "林林", "54", "");
            Calculate();
        }

        void Save()
        {
            var p = UI.SaveAs("出行账本.sjtrip", "拾简账本|*.sjtrip");
            if (p == null)
                return;
            Ledger.Save(p, names.Text, Read());
            dirty = false;
            State.Text = "账本已保存   ·   " + p;
        }

        void LoadTrip()
        {
            var files = UI.PickFiles("拾简账本|*.sjtrip", false);
            if (files.Length == 0 || !MayReplace())
                return;
            string roster;
            var list = Ledger.Load(files[0], out roster);
            names.Text = roster;
            grid.Rows.Clear();
            foreach (var e in list)
                grid.Rows.Add(e.Item, e.Payer, e.Amount, e.Who);
            dirty = false;
            State.Text = "账本已打开   ·   " + files[0];
        }
    }
}
