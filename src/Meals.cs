using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Xml.Linq;

namespace Shijian
{
    internal class Ingredient
    {
        public string Name,
            Unit;
        public decimal? Amount;
    }

    internal class Grocery
    {
        public string Name,
            Unit;
        public decimal Amount;
        public bool ToTaste;
        public string Display
        {
            get
            {
                return (Amount > 0 ? Amount.ToString("0.###", CultureInfo.InvariantCulture) + Unit : "")
                    + (ToTaste ? (Amount > 0 ? " + 适量" : "适量") : "");
            }
        }
    }

    internal static class Meals
    {
        public static DateTime Monday(DateTime date)
        {
            return date.Date.AddDays(-((7 + (int)date.DayOfWeek - 1) % 7));
        }

        static string Day(DateTime d)
        {
            return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static XElement Recipe(string id, string name, int serves, List<Ingredient> ingredients)
        {
            if (String.IsNullOrWhiteSpace(name) || serves < 1 || ingredients.Count == 0)
                throw new ArgumentException("请填写菜名、基准份数及至少一项食材。");
            var e = new XElement(
                "recipe",
                new XAttribute("id", id),
                new XAttribute("name", name.Trim()),
                new XAttribute("serves", serves)
            );
            foreach (var item in ingredients)
            {
                if (
                    String.IsNullOrWhiteSpace(item.Name)
                    || item.Amount.HasValue && (item.Amount <= 0 || String.IsNullOrWhiteSpace(item.Unit))
                )
                    throw new ArgumentException("食材名不能为空，定量食材需填写正数和单位。");
                var x = new XElement(
                    "ingredient",
                    new XAttribute("name", item.Name.Trim()),
                    new XAttribute("unit", item.Unit.Trim())
                );
                if (item.Amount.HasValue)
                    x.SetAttributeValue("amount", item.Amount.Value);
                e.Add(x);
            }
            return e;
        }

        public static XElement Plan(XElement recipe, DateTime day, string meal, int servings)
        {
            if (servings < 1)
                throw new ArgumentException("用餐份数须大于零。");
            return new XElement(
                "meal",
                new XAttribute("id", Guid.NewGuid().ToString("N")),
                new XAttribute("date", Day(day)),
                new XAttribute("meal", meal),
                new XAttribute("servings", servings),
                new XElement(recipe)
            );
        }

        public static IEnumerable<XElement> Week(XElement data, DateTime date)
        {
            string first = Day(Monday(date)),
                end = Day(Monday(date).AddDays(7));
            return data.Elements("meal")
                .Where(e =>
                    String.CompareOrdinal((string)e.Attribute("date"), first) >= 0
                    && String.CompareOrdinal((string)e.Attribute("date"), end) < 0
                )
                .OrderBy(e => (string)e.Attribute("date"))
                .ThenBy(e =>
                    Array.IndexOf(new[] { "早餐", "午餐", "晚餐", "加餐" }, (string)e.Attribute("meal"))
                );
        }

        public static List<Grocery> List(IEnumerable<XElement> meals)
        {
            var sums = new Dictionary<string, Grocery>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in meals)
            {
                var recipe = e.Element("recipe");
                decimal scale = (decimal)e.Attribute("servings") / (int)recipe.Attribute("serves");
                foreach (var i in recipe.Elements("ingredient"))
                {
                    string name = (string)i.Attribute("name"),
                        unit = (string)i.Attribute("unit");
                    decimal? qty = (decimal?)i.Attribute("amount");
                    decimal multiplier = 1;
                    switch (unit.ToLowerInvariant())
                    {
                        case "kg":
                        case "千克":
                        case "公斤":
                            unit = "克";
                            multiplier = 1000;
                            break;
                        case "g":
                            unit = "克";
                            break;
                        case "斤":
                            unit = "克";
                            multiplier = 500;
                            break;
                        case "l":
                        case "升":
                            unit = "毫升";
                            multiplier = 1000;
                            break;
                        case "ml":
                            unit = "毫升";
                            break;
                    }
                    string key = name + "\u001f" + unit;
                    Grocery row;
                    if (!sums.TryGetValue(key, out row))
                        sums[key] = row = new Grocery { Name = name, Unit = unit };
                    if (qty.HasValue)
                        row.Amount += qty.Value * scale * multiplier;
                    else
                        row.ToTaste = true;
                }
            }
            return sums.Values.OrderBy(g => g.Name, StringComparer.CurrentCulture).ThenBy(g => g.Unit).ToList();
        }

        public static IEnumerable<XElement> Examples()
        {
            yield return Recipe(
                "demo-tomato",
                "番茄炒蛋",
                2,
                new List<Ingredient>
                {
                    new Ingredient
                    {
                        Name = "番茄",
                        Amount = 2,
                        Unit = "个",
                    },
                    new Ingredient
                    {
                        Name = "鸡蛋",
                        Amount = 3,
                        Unit = "个",
                    },
                    new Ingredient { Name = "盐", Unit = "" },
                }
            );
            yield return Recipe(
                "demo-rice",
                "香菇鸡肉饭",
                2,
                new List<Ingredient>
                {
                    new Ingredient
                    {
                        Name = "大米",
                        Amount = 160,
                        Unit = "克",
                    },
                    new Ingredient
                    {
                        Name = "香菇",
                        Amount = 100,
                        Unit = "克",
                    },
                    new Ingredient
                    {
                        Name = "鸡肉",
                        Amount = 250,
                        Unit = "克",
                    },
                    new Ingredient { Name = "生抽", Unit = "" },
                }
            );
            yield return Recipe(
                "demo-toast",
                "鸡蛋吐司",
                1,
                new List<Ingredient>
                {
                    new Ingredient
                    {
                        Name = "吐司",
                        Amount = 2,
                        Unit = "片",
                    },
                    new Ingredient
                    {
                        Name = "鸡蛋",
                        Amount = 1,
                        Unit = "个",
                    },
                }
            );
        }
    }

    internal class MealPage : Page
    {
        readonly LocalRecordFile store = new LocalRecordFile("meals");
        XElement data;
        readonly TabControl tabs;
        readonly ComboBox recipe,
            meal;
        readonly NumericUpDown servings,
            baseCount;
        readonly DateTimePicker date;
        readonly ListView plan,
            book,
            basket;
        readonly Label week;
        readonly TextBox name;
        readonly DataGridView ingredients;
        bool loading,
            dirty;
        string id;

        public MealPage()
            : base(
                "一周买菜",
                "按日期安排菜品和人数，把同一周的食材合并成采购清单。菜谱可以自己改，已经排好的餐次保留当时的配方。"
            )
        {
            data = store.Read();
            if (data.Attribute("initialized") == null)
            {
                data.SetAttributeValue("initialized", true);
                data.Add(Meals.Examples());
            }
            tabs = new TabControl { Dock = DockStyle.Fill };
            Add(tabs, 100);
            var schedule = Tab("本周安排");
            var recipes = Tab("我的菜谱");
            var list = Tab("采购清单");
            date = new DateTimePicker
            {
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "yyyy-MM-dd",
                Width = 140,
            };
            week = UI.Label("");
            Row(
                schedule,
                UI.Bar(
                    UI.Button("上一周", () => date.Value = date.Value.AddDays(-7)),
                    date,
                    UI.Button("下一周", () => date.Value = date.Value.AddDays(7)),
                    week
                )
            );
            recipe = UI.Combo();
            recipe.Width = 170;
            meal = UI.Combo("早餐", "午餐", "晚餐", "加餐");
            meal.Width = 85;
            meal.SelectedIndex = 2;
            servings = UI.Number(1, 100, 2, 55);
            Row(
                schedule,
                UI.Bar(recipe, meal, UI.Label("份数"), servings, UI.Button("加入这一天", AddMeal, true))
            );
            plan = UI.Grid("日期", 150, "餐次", 75, "菜品", 220, "份数", 65);
            Row(schedule, plan, true);
            Row(
                schedule,
                UI.Bar(
                    UI.Button("移出所选餐次", RemoveMeal),
                    UI.Button("查看本周采购", () => tabs.SelectedIndex = 2)
                )
            );
            book = UI.Grid("菜名", 240, "基准份数", 100, "食材数", 100);
            Row(recipes, book, true);
            name = new TextBox { Width = 195, MaxLength = 90 };
            baseCount = UI.Number(1, 100, 2, 55);
            Row(
                recipes,
                UI.Bar(
                    UI.Label("菜名"),
                    name,
                    UI.Label("基准份数"),
                    baseCount,
                    UI.Button(
                        "新菜谱",
                        () =>
                        {
                            if (MayLeave())
                                Edit(null);
                        }
                    )
                )
            );
            ingredients = new DataGridView
            {
                Dock = DockStyle.Fill,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                AllowUserToAddRows = true,
                RowHeadersWidth = 30,
                BackgroundColor = System.Drawing.Color.White,
            };
            ingredients.Columns.Add("name", "食材");
            ingredients.Columns.Add("amount", "数量（留空为适量）");
            ingredients.Columns.Add("unit", "单位");
            Row(recipes, ingredients, true);
            Row(
                recipes,
                UI.Bar(
                    UI.Button("保存菜谱", SaveRecipe, true),
                    UI.Button("删除菜谱", DeleteRecipe),
                    UI.Button(
                        "移出食材",
                        () =>
                        {
                            var r = ingredients.CurrentRow;
                            if (r != null && !r.IsNewRow)
                                ingredients.Rows.Remove(r);
                        }
                    )
                )
            );
            basket = UI.Grid("食材", 190, "本周用量", 170);
            basket.CheckBoxes = true;
            Row(list, basket, true);
            Row(
                list,
                UI.Bar(
                    UI.Button("复制未勾选食材", () => CopyBasket(false), true),
                    UI.Button("复制全部", () => CopyBasket(true))
                )
            );
            book.ItemSelectionChanged += (s, e) =>
            {
                if (loading || !e.IsSelected || (string)e.Item.Tag == id)
                    return;
                if (MayLeave())
                    Edit((string)e.Item.Tag);
                else
                    RefreshBook();
            };
            name.TextChanged += (s, e) => Dirty();
            baseCount.ValueChanged += (s, e) => Dirty();
            ingredients.CellBeginEdit += (s, e) => Dirty();
            ingredients.RowsRemoved += (s, e) => Dirty();
            ingredients.CellValueChanged += (s, e) => Dirty();
            basket.ItemChecked += (s, e) =>
            {
                if (!loading)
                    Mark(e.Item);
            };
            date.ValueChanged += (s, e) => RefreshPlan();
            RefreshBook();
            Edit(null);
            RefreshPlan();
        }

        TableLayoutPanel Tab(string caption)
        {
            var p = new TabPage(caption) { BackColor = UI.Paper, Padding = new Padding(8) };
            tabs.TabPages.Add(p);
            var t = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 0,
            };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            p.Controls.Add(t);
            return t;
        }

        static void Row(TableLayoutPanel t, Control c, bool fills = false)
        {
            int n = t.RowCount++;
            t.RowStyles.Add(new RowStyle(fills ? SizeType.Percent : SizeType.AutoSize, fills ? 100 : 0));
            t.Controls.Add(c, 0, n);
        }

        void Dirty()
        {
            if (!loading)
                dirty = true;
        }

        bool MayLeave()
        {
            return !dirty
                || MessageBox.Show("放弃菜谱尚未保存的编辑？", "一周买菜", MessageBoxButtons.YesNo)
                    == DialogResult.Yes;
        }

        public override bool CanClose()
        {
            return MayLeave();
        }

        void RefreshBook()
        {
            loading = true;
            book.BeginUpdate();
            try
            {
                book.Items.Clear();
                recipe.Items.Clear();
                foreach (var x in data.Elements("recipe"))
                {
                    UI.AddRow(
                        book,
                        (string)x.Attribute("id"),
                        (string)x.Attribute("name"),
                        (string)x.Attribute("serves"),
                        x.Elements().Count().ToString()
                    );
                    recipe.Items.Add((string)x.Attribute("name"));
                    if ((string)x.Attribute("id") == id)
                        book.Items[book.Items.Count - 1].Selected = true;
                }
                if (recipe.Items.Count > 0)
                    recipe.SelectedIndex = 0;
            }
            finally
            {
                book.EndUpdate();
                loading = false;
            }
        }

        void Edit(string key)
        {
            loading = true;
            try
            {
                id = key;
                var r = data.Elements("recipe").FirstOrDefault(x => (string)x.Attribute("id") == key);
                name.Text = r == null ? "" : (string)r.Attribute("name");
                baseCount.Value = r == null ? 2 : (int)r.Attribute("serves");
                ingredients.Rows.Clear();
                if (r != null)
                    foreach (var i in r.Elements("ingredient"))
                        ingredients.Rows.Add(
                            (string)i.Attribute("name"),
                            (string)i.Attribute("amount"),
                            (string)i.Attribute("unit")
                        );
                foreach (ListViewItem x in book.Items)
                    x.Selected = (string)x.Tag == id;
                dirty = false;
            }
            finally
            {
                loading = false;
            }
        }

        void Commit(XElement next)
        {
            store.Write(next);
            data = next;
        }

        void SaveRecipe()
        {
            ingredients.EndEdit();
            var lines = new List<Ingredient>();
            foreach (DataGridViewRow r in ingredients.Rows)
            {
                if (r.IsNewRow)
                    continue;
                string item = Convert.ToString(r.Cells[0].Value),
                    raw = Convert.ToString(r.Cells[1].Value).Trim(),
                    unit = Convert.ToString(r.Cells[2].Value).Trim();
                if ((item + raw + unit).Trim().Length == 0)
                    continue;
                decimal amount = 0;
                if (
                    raw.Length > 0
                    && (
                        !Decimal.TryParse(
                            raw,
                            NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture,
                            out amount
                        )
                        || amount <= 0
                        || amount > 1000000
                    )
                )
                {
                    State.Text = "第 " + (r.Index + 1) + " 行食材数量无效";
                    return;
                }
                lines.Add(
                    new Ingredient
                    {
                        Name = item,
                        Unit = unit,
                        Amount = raw.Length == 0 ? (decimal?)null : amount,
                    }
                );
            }
            string key = id ?? Guid.NewGuid().ToString("N");
            var x = Meals.Recipe(key, name.Text, (int)baseCount.Value, lines);
            var next = new XElement(data);
            next.Elements("recipe").Where(e => (string)e.Attribute("id") == key).Remove();
            next.Add(x);
            Commit(next);
            id = key;
            RefreshBook();
            Edit(id);
            State.Text = "菜谱已保存";
        }

        void DeleteRecipe()
        {
            if (
                id == null
                || MessageBox.Show("删除此菜谱？已排好的餐次会保留。", "一周买菜", MessageBoxButtons.YesNo)
                    != DialogResult.Yes
            )
                return;
            var next = new XElement(data);
            next.Elements("recipe").Where(x => (string)x.Attribute("id") == id).Remove();
            Commit(next);
            Edit(null);
            RefreshBook();
        }

        void AddMeal()
        {
            if (recipe.SelectedIndex < 0)
            {
                State.Text = "请先在「我的菜谱」中保存菜谱";
                return;
            }
            var r = data.Elements("recipe").ElementAt(recipe.SelectedIndex);
            var next = new XElement(data);
            next.Add(Meals.Plan(r, date.Value, meal.Text, (int)servings.Value));
            Commit(next);
            RefreshPlan();
        }

        void RemoveMeal()
        {
            if (plan.SelectedItems.Count == 0)
                return;
            string key = (string)plan.SelectedItems[0].Tag;
            var next = new XElement(data);
            next.Elements("meal").Where(e => (string)e.Attribute("id") == key).Remove();
            Commit(next);
            RefreshPlan();
        }

        string WeekKey()
        {
            return Meals.Monday(date.Value).ToString("yyyy-MM-dd");
        }

        void RefreshPlan()
        {
            var items = Meals.Week(data, date.Value).ToList();
            week.Text =
                Meals.Monday(date.Value).ToString("MM-dd")
                + " 至 "
                + Meals.Monday(date.Value).AddDays(6).ToString("MM-dd");
            plan.Items.Clear();
            foreach (var m in items)
                UI.AddRow(
                    plan,
                    (string)m.Attribute("id"),
                    (string)m.Attribute("date"),
                    (string)m.Attribute("meal"),
                    (string)m.Element("recipe").Attribute("name"),
                    (string)m.Attribute("servings")
                );
            loading = true;
            try
            {
                basket.Items.Clear();
                foreach (var g in Meals.List(items))
                {
                    string k = Convert.ToBase64String(
                        Encoding.UTF8.GetBytes(g.Name + "\u001f" + g.Unit + "\u001f" + g.Display)
                    );
                    UI.AddRow(basket, k, g.Name, g.Display);
                    basket.Items[basket.Items.Count - 1].Checked = data.Elements("bought")
                        .Any(x => (string)x.Attribute("week") == WeekKey() && (string)x.Attribute("key") == k);
                }
            }
            finally
            {
                loading = false;
            }
            State.Text = "本周 " + items.Count + " 道菜   ·   " + basket.Items.Count + " 种食材";
        }

        void Mark(ListViewItem row)
        {
            var next = new XElement(data);
            string k = (string)row.Tag;
            next.Elements("bought")
                .Where(x => (string)x.Attribute("week") == WeekKey() && (string)x.Attribute("key") == k)
                .Remove();
            if (row.Checked)
                next.Add(new XElement("bought", new XAttribute("week", WeekKey()), new XAttribute("key", k)));
            try
            {
                Commit(next);
            }
            catch
            {
                loading = true;
                row.Checked = !row.Checked;
                loading = false;
                throw;
            }
        }

        void CopyBasket(bool include)
        {
            var s = new StringBuilder();
            s.AppendLine("采购清单   " + week.Text);
            foreach (ListViewItem row in basket.Items)
                if (include || !row.Checked)
                    s.AppendLine((row.Checked ? "☑ " : "□ ") + row.Text + "   " + row.SubItems[1].Text);
            Copy(s.ToString());
        }
    }
}
