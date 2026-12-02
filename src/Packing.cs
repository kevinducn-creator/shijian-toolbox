using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Windows.Forms;
using System.Xml.Linq;

namespace Shijian
{
    internal static class Packing
    {
        public static XElement Item(string bag, string name, int quantity, bool oneWay)
        {
            if (String.IsNullOrWhiteSpace(name) || quantity < 1 || quantity > 999)
                throw new ArgumentException("请填写物品和有效数量。");
            return new XElement(
                "item",
                new XAttribute("id", Guid.NewGuid().ToString("N")),
                new XAttribute("bag", String.IsNullOrWhiteSpace(bag) ? "随身" : bag.Trim()),
                new XAttribute("name", name.Trim()),
                new XAttribute("quantity", quantity),
                new XAttribute("oneway", oneWay),
                new XAttribute("packed", false),
                new XAttribute("back", false)
            );
        }

        public static XElement Trip(string name, int preset, XElement source)
        {
            if (String.IsNullOrWhiteSpace(name))
                throw new ArgumentException("请为本次清单取名。");
            var trip = new XElement(
                "trip",
                new XAttribute("id", Guid.NewGuid().ToString("N")),
                new XAttribute("name", name.Trim())
            );
            if (preset == 3 && source != null)
            {
                foreach (var x in source.Elements("item"))
                    trip.Add(
                        Item(
                            (string)x.Attribute("bag"),
                            (string)x.Attribute("name"),
                            (int)x.Attribute("quantity"),
                            (bool)x.Attribute("oneway")
                        )
                    );
                return trip;
            }
            if (preset == 1 || preset == 2)
            {
                trip.Add(
                    Item("随身", "身份证件", 1, false),
                    Item("随身", "手机充电线", 1, false),
                    Item("衣物袋", "换洗衣物", 2, false),
                    Item("洗漱包", "洗漱用品", 1, false)
                );
                if (preset == 1)
                    trip.Add(
                        Item("电脑包", "笔记本电脑", 1, false),
                        Item("电脑包", "电源适配器", 1, false),
                        Item("电脑包", "转接头", 1, false)
                    );
                else
                    trip.Add(Item("随身", "水杯", 1, false), Item("随身", "路上零食", 1, true));
            }
            return trip;
        }

        public static List<XElement> Stage(XElement trip, bool returning)
        {
            return trip.Elements("item")
                .Where(x => !returning || ((bool)x.Attribute("packed") && !(bool)x.Attribute("oneway")))
                .OrderBy(x => (string)x.Attribute("bag"), StringComparer.CurrentCulture)
                .ToList();
        }

        public static void Check(XElement item, bool returning, bool value)
        {
            if (returning && (!(bool)item.Attribute("packed") || (bool)item.Attribute("oneway")))
                throw new ArgumentException("该物品不在返程清单中。");
            item.SetAttributeValue(returning ? "back" : "packed", value);
            if (!returning && !value)
                item.SetAttributeValue("back", false);
        }

        public static string Html(XElement trip, bool returning)
        {
            string heading = (string)trip.Attribute("name") + " · " + (returning ? "返程清点" : "出发装包");
            var items = Stage(trip, returning);
            var output = new StringBuilder(
                "<!doctype html><html lang='zh-CN'><meta charset='utf-8'><meta name='viewport' content='width=device-width, initial-scale=1'><title>"
            );
            output
                .Append(WebUtility.HtmlEncode(heading))
                .Append(
                    @"</title><style>*{box-sizing:border-box}body{max-width:780px;margin:2rem auto;padding:0 1.4rem;font:17px/1.65 system-ui,sans-serif;color:#263e35}h1{line-height:1.2;overflow-wrap:anywhere}h2{font-size:1.1rem;color:#115f4f;border-bottom:2px solid #65937d;margin-bottom:.3rem}label{display:flex;align-items:center;gap:.7rem;padding:.45rem .1rem;border-bottom:1px solid #ddd;break-inside:avoid;overflow-wrap:anywhere}input{width:1.2rem;height:1.2rem;accent-color:#11644f}input:checked+span{text-decoration:line-through;color:#667e70}b{margin-left:auto;white-space:nowrap}button{padding:.5rem 1rem;background:#145e4f;color:white;border:0;border-radius:.2rem}output{margin-right:1rem}@media print{button{display:none}body{margin:0}h2{break-after:avoid}@page{size:A4;margin:16mm}}</style><h1>"
                )
                .Append(WebUtility.HtmlEncode(heading))
                .Append(
                    "</h1><output id='progress' aria-live='polite'></output><button type='button' onclick='print()'>打印清单</button>"
                );
            foreach (var group in items.GroupBy(x => (string)x.Attribute("bag")))
            {
                output.Append("<h2>").Append(WebUtility.HtmlEncode(group.Key)).Append("</h2>");
                foreach (var x in group)
                    output
                        .Append("<label><input type='checkbox' data-id='")
                        .Append(WebUtility.HtmlEncode((string)x.Attribute("id")))
                        .Append("' ")
                        .Append((bool)x.Attribute(returning ? "back" : "packed") ? "checked" : "")
                        .Append("><span>")
                        .Append(WebUtility.HtmlEncode((string)x.Attribute("name")))
                        .Append("</span><b>× ")
                        .Append((int)x.Attribute("quantity"))
                        .Append("</b></label>");
            }
            output
                .Append("<script>const key='sj-list-")
                .Append(Guid.NewGuid().ToString("N"))
                .Append(
                    @"';const boxes=Array.from(document.querySelectorAll('input'));try{const saved=JSON.parse(localStorage.getItem(key));if(saved)boxes.forEach(b=>b.checked=!!saved[b.dataset.id])}catch(e){}function update(){document.getElementById('progress').textContent='已勾选 '+boxes.filter(b=>b.checked).length+' / '+boxes.length+' 项'}document.addEventListener('change',()=>{update();try{const state={};boxes.forEach(b=>state[b.dataset.id]=b.checked);localStorage.setItem(key,JSON.stringify(state))}catch(e){}});update();</script></html>"
                );
            return output.ToString();
        }
    }

    internal class PackingPage : Page
    {
        readonly LocalRecordFile file = new LocalRecordFile("packing");
        XElement data;
        readonly ComboBox trips,
            preset,
            stage;
        readonly TextBox title,
            bag,
            name;
        readonly NumericUpDown qty;
        readonly CheckBox consumed;
        readonly ListView list;
        readonly Label count;
        bool filling;

        public PackingPage()
            : base(
                "出发与返程清单",
                "出发前按包勾选物品，返程时只核对真正带出且需要带回的东西。清单可以复用，也可以拿到手机上勾选。"
            )
        {
            data = file.Read();
            trips = UI.Combo();
            trips.Width = 220;
            stage = UI.Combo("出发装包", "返程清点");
            Add(UI.Bar(UI.Label("当前清单"), trips, stage));
            title = new TextBox { Width = 150, MaxLength = 100 };
            preset = UI.Combo("空白清单", "轻装出差", "周末旅行", "复用当前清单");
            preset.SelectedIndex = 1;
            Add(UI.Bar(UI.Label("新清单名"), title, preset, UI.Button("创建清单", Create)));
            count = UI.Label("", 9);
            count.Dock = DockStyle.Fill;
            Add(count);
            list = UI.Grid("物品", 255, "放在哪", 150, "数量", 75, "去向", 95);
            list.CheckBoxes = true;
            Add(list, 100);
            bag = new TextBox { Width = 95, MaxLength = 80 };
            name = new TextBox { Width = 155, MaxLength = 120 };
            qty = UI.Number(1, 999, 1, 52);
            consumed = new CheckBox { Text = "单程消耗", AutoSize = true };
            Add(
                UI.Bar(
                    UI.Label("放在哪"),
                    bag,
                    UI.Label("物品"),
                    name,
                    qty,
                    consumed,
                    UI.Button("添加物品", Append, true)
                )
            );
            Add(
                UI.Bar(
                    UI.Button("移出选中物品", Remove),
                    UI.Button("导出当前清点页 HTML", Export),
                    UI.Button("删除整份清单", Delete)
                )
            );
            trips.SelectedIndexChanged += (s, e) =>
            {
                if (!filling)
                    RefreshList();
            };
            stage.SelectedIndexChanged += (s, e) => RefreshList();
            list.ItemCheck += (s, e) =>
            {
                if (filling)
                    return;
                var item = (XElement)list.Items[e.Index].Tag;
                var next = new XElement(data);
                var x = next.Descendants("item")
                    .First(v => (string)v.Attribute("id") == (string)item.Attribute("id"));
                try
                {
                    Packing.Check(x, stage.SelectedIndex == 1, e.NewValue == CheckState.Checked);
                    file.Write(next);
                    data = next;
                    list.Items[e.Index].Tag = x;
                    UpdateCount();
                }
                catch (Exception err)
                {
                    e.NewValue = e.CurrentValue;
                    UI.Error(err);
                }
            };
            LoadTrips(null);
        }

        XElement Current
        {
            get
            {
                return trips.SelectedIndex < 0 ? null : data.Elements("trip").ElementAt(trips.SelectedIndex);
            }
        }

        void LoadTrips(string selected)
        {
            filling = true;
            try
            {
                trips.Items.Clear();
                int pos = 0,
                    index = 0;
                foreach (var t in data.Elements("trip"))
                {
                    trips.Items.Add((string)t.Attribute("name"));
                    if ((string)t.Attribute("id") == selected)
                        index = pos;
                    pos++;
                }
                if (pos > 0)
                    trips.SelectedIndex = index;
            }
            finally
            {
                filling = false;
            }
            RefreshList();
        }

        void UpdateCount()
        {
            var trip = Current;
            if (trip == null)
            {
                count.Text = "先为本次出行创建一份清单";
                return;
            }
            bool ret = stage.SelectedIndex == 1;
            var items = Packing.Stage(trip, ret);
            count.Text =
                "已勾选 "
                + items.Count(x => (bool)x.Attribute(ret ? "back" : "packed"))
                + " / "
                + items.Count
                + " 项"
                + (ret ? "   ·   返程范围随出发勾选情况更新" : "");
        }

        void RefreshList()
        {
            filling = true;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                var t = Current;
                bool ret = stage.SelectedIndex == 1;
                if (t != null)
                    foreach (var x in Packing.Stage(t, ret))
                    {
                        UI.AddRow(
                            list,
                            x,
                            (string)x.Attribute("name"),
                            (string)x.Attribute("bag"),
                            (string)x.Attribute("quantity"),
                            (bool)x.Attribute("oneway") ? "单程消耗" : "需带回"
                        );
                        list.Items[list.Items.Count - 1].Checked = (bool)x.Attribute(ret ? "back" : "packed");
                    }
            }
            finally
            {
                list.EndUpdate();
                filling = false;
            }
            UpdateCount();
        }

        void Create()
        {
            if (String.IsNullOrWhiteSpace(title.Text))
            {
                State.Text = "请为新清单取名，例如「杭州出差」";
                return;
            }
            if (preset.SelectedIndex == 3 && Current == null)
            {
                State.Text = "请先选择要复用的清单";
                return;
            }
            var created = Packing.Trip(title.Text, preset.SelectedIndex, Current);
            var next = new XElement(data);
            next.AddFirst(created);
            file.Write(next);
            data = next;
            title.Clear();
            stage.SelectedIndex = 0;
            LoadTrips((string)created.Attribute("id"));
            State.Text = "已创建清单";
        }

        void Append()
        {
            if (Current == null || String.IsNullOrWhiteSpace(name.Text))
            {
                State.Text = "请先创建清单，再填写物品名称";
                return;
            }
            var next = new XElement(data);
            var t = next.Elements("trip").ElementAt(trips.SelectedIndex);
            t.Add(Packing.Item(bag.Text, name.Text, (int)qty.Value, consumed.Checked));
            file.Write(next);
            data = next;
            name.Clear();
            qty.Value = 1;
            consumed.Checked = false;
            stage.SelectedIndex = 0;
            RefreshList();
            State.Text = "已添加物品";
        }

        void Remove()
        {
            if (Current == null || list.SelectedItems.Count == 0)
                return;
            var x = (XElement)list.SelectedItems[0].Tag;
            if (
                MessageBox.Show(
                    "移出「" + (string)x.Attribute("name") + "」？",
                    "出行清单",
                    MessageBoxButtons.YesNo
                ) != DialogResult.Yes
            )
                return;
            var next = new XElement(data);
            next.Descendants("item")
                .First(e => (string)e.Attribute("id") == (string)x.Attribute("id"))
                .Remove();
            file.Write(next);
            data = next;
            RefreshList();
        }

        void Delete()
        {
            if (
                Current == null
                || MessageBox.Show(
                    "删除整份「" + (string)Current.Attribute("name") + "」？",
                    "出行清单",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2
                ) != DialogResult.Yes
            )
                return;
            var next = new XElement(data);
            next.Elements("trip").ElementAt(trips.SelectedIndex).Remove();
            file.Write(next);
            data = next;
            LoadTrips(null);
        }

        void Export()
        {
            if (Current == null)
            {
                State.Text = "请先选择清单";
                return;
            }
            var filename = (string)Current.Attribute("name");
            var path = UI.SaveAs(
                (Naming.SafeName(filename) ? filename : "出行清单") + "_" + stage.Text + ".html",
                "离线网页|*.html"
            );
            if (path == null)
                return;
            var bytes = new UTF8Encoding(false).GetBytes(Packing.Html(Current, stage.SelectedIndex == 1));
            Files.Atomic(path, s => s.Write(bytes, 0, bytes.Length), true);
            State.Text = "已导出独立清点页，手机端的勾选仅保存在其浏览器中";
        }
    }
}
