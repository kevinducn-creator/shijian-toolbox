using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Shijian
{
    internal class Offer
    {
        public string Name,
            Unit;
        public decimal Price,
            Coupon,
            Shipping,
            Quantity,
            Size;
    }

    internal class OfferResult
    {
        public string Name,
            Group,
            Per;
        public decimal Total,
            UnitPrice,
            BaseQuantity;
    }

    internal static class Shopping
    {
        public static readonly string[] Units = { "g", "kg", "mL", "L", "件", "张", "抽", "片", "m", "cm" };

        public static OfferResult Price(Offer e)
        {
            if (!Units.Contains(e.Unit))
                throw new ArgumentException("请选择规格单位。");
            if (String.IsNullOrWhiteSpace(e.Name))
                throw new ArgumentException("请填写商品名称。");
            if (
                e.Price < 0
                || e.Coupon < 0
                || e.Shipping < 0
                || e.Coupon > e.Price
                || e.Quantity <= 0
                || e.Size <= 0
                || e.Quantity != Decimal.Truncate(e.Quantity)
            )
                throw new ArgumentException("价格、优惠和运费须合理，份数为正整数，规格须大于零。");
            string group = e.Unit,
                per = e.Unit;
            decimal size = e.Size,
                factor = 1;
            switch (e.Unit)
            {
                case "g":
                case "kg":
                    group = "重量";
                    per = "100 g";
                    factor = 100;
                    if (e.Unit == "kg")
                        size *= 1000;
                    break;
                case "mL":
                case "L":
                    group = "容量";
                    per = "100 mL";
                    factor = 100;
                    if (e.Unit == "L")
                        size *= 1000;
                    break;
                case "m":
                case "cm":
                    group = "长度";
                    per = "米";
                    if (e.Unit == "cm")
                        size /= 100;
                    break;
            }
            decimal total = e.Price - e.Coupon + e.Shipping,
                amount = e.Quantity * size;
            return new OfferResult
            {
                Name = e.Name,
                Group = group,
                Per = per,
                Total = total,
                BaseQuantity = amount,
                UnitPrice = total * factor / amount,
            };
        }
    }

    internal class ShopPage : Page
    {
        readonly DataGridView grid;
        readonly ListView ranking;
        List<OfferResult> results = new List<OfferResult>();

        public ShopPage()
            : base(
                "购物比单价",
                "把不同包装换算成相同单位。售价填整单商品价，优惠和运费各算一次，只有相同单位的方案一起排名。"
            )
        {
            Add(
                UI.Bar(
                    UI.Button("载入示例", Example),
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
            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                BackgroundColor = Color.White,
                RowHeadersWidth = 30,
                AllowUserToAddRows = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            };
            foreach (var c in new[] { "商品", "售价 ¥", "优惠 ¥", "运费 ¥", "份数", "每份规格" })
                grid.Columns.Add(c, c);
            grid.Columns[0].FillWeight = 145;
            var unit = new DataGridViewComboBoxColumn { HeaderText = "单位", Name = "unit" };
            unit.Items.AddRange(Shopping.Units);
            grid.Columns.Add(unit);
            grid.DefaultValuesNeeded += (s, e) =>
            {
                e.Row.Cells[2].Value = "0";
                e.Row.Cells[3].Value = "0";
                e.Row.Cells[4].Value = "1";
                e.Row.Cells[6].Value = "g";
            };
            Add(grid, 52);
            Add(
                UI.Bar(
                    UI.Button("计算并排序", Calculate, true),
                    UI.Button(
                        "复制比较结果",
                        () =>
                        {
                            if (results.Count == 0)
                            {
                                State.Text = "请先计算";
                                return;
                            }
                            var s = new StringBuilder();
                            foreach (var x in results)
                                s.AppendLine(
                                    x.Name
                                        + "   ¥"
                                        + x.UnitPrice.ToString("0.####")
                                        + " / "
                                        + x.Per
                                        + "   到手 ¥"
                                        + x.Total.ToString("0.00")
                                );
                            Copy(s.ToString());
                        }
                    )
                )
            );
            ranking = UI.Grid("比较组", 75, "组内排名", 80, "商品", 195, "到手价", 110, "折合单价", 170);
            Add(ranking, 48);
            grid.CellBeginEdit += (s, e) => ClearResult();
            grid.RowsRemoved += (s, e) => ClearResult();
            grid.CellValueChanged += (s, e) => ClearResult();
        }

        void ClearResult()
        {
            if (ranking != null)
            {
                ranking.Items.Clear();
                results.Clear();
                State.Text = "请点击计算查看最新结果";
            }
        }

        void Example()
        {
            grid.EndEdit();
            if (
                grid.Rows.Cast<DataGridViewRow>().Any(r => !r.IsNewRow)
                && MessageBox.Show("用示例替换当前比价表？", "购物比单价", MessageBoxButtons.YesNo)
                    != DialogResult.Yes
            )
                return;
            grid.Rows.Clear();
            grid.Rows.Add("燕麦 A", "29.9", "5", "0", "2", "500", "g");
            grid.Rows.Add("燕麦 B", "41", "3", "4", "1", "1.5", "kg");
            grid.Rows.Add("牛奶 A", "48", "6", "0", "12", "250", "mL");
            grid.Rows.Add("牛奶 B", "46", "0", "0", "3", "1", "L");
            Calculate();
        }

        static decimal Number(DataGridViewRow row, int col, decimal? fallback)
        {
            string raw = Convert.ToString(row.Cells[col].Value).Trim();
            if (raw.Length == 0 && fallback.HasValue)
                return fallback.Value;
            decimal n;
            if (
                !Decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n)
                || n > 1000000000m
            )
                throw new ArgumentException("「" + row.Cells[col].OwningColumn.HeaderText + "」不是有效数值。");
            return n;
        }

        void Calculate()
        {
            grid.EndEdit();
            ClearResult();
            var calculated = new List<OfferResult>();
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow)
                    continue;
                try
                {
                    var e = new Offer
                    {
                        Name = Convert.ToString(row.Cells[0].Value).Trim(),
                        Price = Number(row, 1, null),
                        Coupon = Number(row, 2, 0),
                        Shipping = Number(row, 3, 0),
                        Quantity = Number(row, 4, 1),
                        Size = Number(row, 5, null),
                        Unit = Convert.ToString(row.Cells[6].Value),
                    };
                    calculated.Add(Shopping.Price(e));
                }
                catch (Exception ex)
                {
                    State.Text = "第 " + (row.Index + 1) + " 行   ·   " + ex.Message;
                    return;
                }
            }
            results = calculated.OrderBy(e => e.Group).ThenBy(e => e.UnitPrice).ThenBy(e => e.Total).ToList();
            foreach (var group in results.GroupBy(e => e.Group))
            {
                int position = 0,
                    rank = 0;
                decimal? previous = null;
                foreach (var offer in group)
                {
                    position++;
                    if (previous != offer.UnitPrice)
                        rank = position;
                    previous = offer.UnitPrice;
                    UI.AddRow(
                        ranking,
                        offer,
                        offer.Group,
                        rank.ToString(),
                        offer.Name,
                        "¥" + offer.Total.ToString("0.00"),
                        "¥" + offer.UnitPrice.ToString("0.####") + " / " + offer.Per
                    );
                    if (rank == 1)
                        ranking.Items[ranking.Items.Count - 1].ForeColor = UI.Green;
                }
            }
            State.Text = results.Count + " 个方案   ·   按未舍入的单价排序";
        }
    }
}
