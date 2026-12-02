extern alias PdfLib;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using PdfLib::PdfSharp.Drawing;
using PdfLib::PdfSharp.Pdf;

namespace Shijian
{
    internal class BoxLabel
    {
        public string Place;
        public List<string> Items = new List<string>();
        public int Page,
            Pages;
    }

    internal static class StorageLabels
    {
        public static List<BoxLabel> Group(IEnumerable<XElement> records)
        {
            var all = new List<BoxLabel>();
            foreach (
                var group in records
                    .Where(e => (int)e.Attribute("quantity") > 0)
                    .GroupBy(e => (string)e.Element("place"))
                    .OrderBy(g => g.Key, StringComparer.CurrentCulture)
            )
            {
                var pages = new List<BoxLabel>();
                BoxLabel current = null;
                int bytes = 0;
                foreach (
                    var item in group.OrderBy(e => (string)e.Element("name"), StringComparer.CurrentCulture)
                )
                {
                    string line = (string)item.Element("name") + " × " + (int)item.Attribute("quantity");
                    int len = Encoding.UTF8.GetByteCount(line) + 2;
                    if (current == null || current.Items.Count >= 5 || bytes + len > 650)
                    {
                        current = new BoxLabel { Place = group.Key };
                        pages.Add(current);
                        bytes = Encoding.UTF8.GetByteCount(group.Key) + 32;
                    }
                    current.Items.Add(line);
                    bytes += len;
                }
                for (int i = 0; i < pages.Count; i++)
                {
                    pages[i].Page = i + 1;
                    pages[i].Pages = pages.Count;
                }
                all.AddRange(pages);
            }
            return all;
        }

        public static string Payload(BoxLabel label)
        {
            return label.Place
                + "（"
                + label.Page
                + "/"
                + label.Pages
                + "）"
                + Environment.NewLine
                + String.Join(Environment.NewLine, label.Items);
        }

        public static Bitmap Draw(BoxLabel label)
        {
            var image = new Bitmap(1400, 490, PixelFormat.Format24bppRgb);
            try
            {
                using (var g = Graphics.FromImage(image))
                using (var qr = Codes.Make(Payload(label)))
                using (var title = new Font("Microsoft YaHei UI", 36, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var body = new Font("Microsoft YaHei UI", 29, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var small = new Font("Microsoft YaHei UI", 22, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var ink = new SolidBrush(UI.Ink))
                using (var green = new SolidBrush(UI.Green))
                using (var edge = new Pen(Color.FromArgb(155, 175, 163), 3))
                using (
                    var fmt = new StringFormat
                    {
                        Trimming = StringTrimming.EllipsisCharacter,
                        FormatFlags = StringFormatFlags.NoWrap,
                    }
                )
                {
                    g.Clear(Color.White);
                    g.DrawRectangle(edge, 2, 2, image.Width - 5, image.Height - 5);
                    g.FillRectangle(green, 2, 2, 12, image.Height - 5);
                    g.DrawString(label.Place, title, ink, new RectangleF(42, 31, 900, 60), fmt);
                    for (int i = 0; i < label.Items.Count; i++)
                        g.DrawString(label.Items[i], body, ink, new RectangleF(43, 107 + i * 55, 900, 50), fmt);
                    g.DrawString(
                        "收纳清单   ·   "
                            + DateTime.Today.ToString("yyyy-MM-dd")
                            + "   ·   "
                            + label.Page
                            + " / "
                            + label.Pages,
                        small,
                        green,
                        43,
                        422
                    );
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(qr, new Rectangle(955, 38, 414, 414));
                }
                return image;
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }

        public static void Print(
            List<BoxLabel> labels,
            string dest,
            CancellationToken t,
            IProgress<string> progress
        )
        {
            if (labels.Count == 0)
                throw new ArgumentException("请先记录至少一件有库存的物品。");
            using (var doc = new PdfDocument())
            {
                for (int i = 0; i < labels.Count; )
                {
                    var page = doc.AddPage();
                    page.Width = XUnit.FromPoint(595.28);
                    page.Height = XUnit.FromPoint(841.89);
                    using (var g = XGraphics.FromPdfPage(page))
                    {
                        for (int slot = 0; slot < 4 && i < labels.Count; slot++, i++)
                        {
                            t.ThrowIfCancellationRequested();
                            progress.Report("生成标签 " + (i + 1) + " / " + labels.Count);
                            using (var bmp = Draw(labels[i]))
                            using (var stream = new MemoryStream())
                            {
                                bmp.Save(stream, ImageFormat.Png);
                                stream.Position = 0;
                                using (var img = XImage.FromStream(stream))
                                    g.DrawImage(img, 20, 22 + slot * 200, 555, 194.25);
                            }
                        }
                    }
                }
                Files.Atomic(
                    dest,
                    s =>
                    {
                        doc.Save(s, false);
                        t.ThrowIfCancellationRequested();
                    },
                    true
                );
            }
        }
    }

    internal class InventoryPage : Page
    {
        readonly LocalRecordFile store = new LocalRecordFile("inventory");
        XElement data;
        readonly ListView grid;
        readonly TextBox search,
            name,
            place,
            note;
        readonly NumericUpDown qty;
        readonly CheckBox zero;
        string id;
        bool editing,
            dirty;

        public InventoryPage()
            : base(
                "物品位置簿",
                "记下东西放在哪个抽屉或箱子里。可按位置打印带二维码的标签，手机扫码即可阅读当时的物品清单。"
            )
        {
            search = new TextBox { Width = 210 };
            zero = new CheckBox
            {
                Text = "包括零库存",
                AutoSize = true,
                Margin = new Padding(0, 8, 6, 0),
            };
            Add(
                UI.Bar(
                    UI.Label("搜索"),
                    search,
                    zero,
                    UI.Button(
                        "新增记录",
                        () =>
                        {
                            if (MayLeave())
                                Edit(null);
                        }
                    ),
                    UI.Button("重载", Reload)
                )
            );
            grid = UI.Grid("物品", 185, "位置", 190, "数量", 70, "备注", 260);
            Add(grid, 100);
            name = new TextBox { Width = 180, MaxLength = 90 };
            place = new TextBox { Width = 185, MaxLength = 90 };
            note = new TextBox { Width = 275, MaxLength = 500 };
            qty = UI.Number(0, 999999, 1);
            Add(UI.Bar(UI.Label("物品"), name, UI.Label("位置"), place));
            Add(UI.Bar(UI.Label("数量"), qty, UI.Label("备注"), note));
            Add(
                UI.Bar(
                    UI.Button("保存", Save, true),
                    UI.Button("用掉一个", UseOne),
                    UI.Button("删除", Remove),
                    UI.Button("打印标签 PDF", async () => await Labels()),
                    UI.Button("导出 CSV", Csv)
                )
            );
            grid.ItemSelectionChanged += (s, e) =>
            {
                if (editing || !e.IsSelected || (string)e.Item.Tag == id)
                    return;
                if (MayLeave())
                    Edit((string)e.Item.Tag);
                else
                    RefreshList();
            };
            foreach (var f in new[] { name, place, note })
                f.TextChanged += (s, e) =>
                {
                    if (!editing)
                        dirty = true;
                };
            qty.ValueChanged += (s, e) =>
            {
                if (!editing)
                    dirty = true;
            };
            search.TextChanged += (s, e) => RefreshList();
            zero.CheckedChanged += (s, e) => RefreshList();
            Reload();
        }

        bool MayLeave()
        {
            return !dirty
                || MessageBox.Show("放弃尚未保存的物品编辑？", "物品位置簿", MessageBoxButtons.YesNo)
                    == DialogResult.Yes;
        }

        public override bool CanClose()
        {
            return MayLeave();
        }

        XElement Find(XElement root, string key)
        {
            return root.Elements("item").FirstOrDefault(x => (string)x.Attribute("id") == key);
        }

        void Reload()
        {
            if (!MayLeave())
                return;
            data = store.Read();
            Edit(null);
            RefreshList();
        }

        void Edit(string key)
        {
            editing = true;
            try
            {
                id = key;
                var x = Find(data, key);
                name.Text = x == null ? "" : (string)x.Element("name");
                place.Text = x == null ? "" : (string)x.Element("place");
                note.Text = x == null ? "" : (string)x.Element("note");
                qty.Value = x == null ? 1 : (int)x.Attribute("quantity");
                foreach (ListViewItem row in grid.Items)
                    row.Selected = (string)row.Tag == id;
                dirty = false;
            }
            finally
            {
                editing = false;
            }
        }

        IEnumerable<XElement> Filtered()
        {
            string q = search.Text.Trim();
            return data.Elements("item")
                .Where(x =>
                    (zero.Checked || (int)x.Attribute("quantity") > 0)
                    && String
                        .Join("\n", x.Elements().Select(n => n.Value))
                        .IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                )
                .OrderBy(e => (string)e.Element("place"), StringComparer.CurrentCulture)
                .ThenBy(e => (string)e.Element("name"), StringComparer.CurrentCulture);
        }

        void RefreshList()
        {
            grid.BeginUpdate();
            editing = true;
            try
            {
                grid.Items.Clear();
                foreach (var e in Filtered())
                {
                    string key = (string)e.Attribute("id");
                    UI.AddRow(
                        grid,
                        key,
                        (string)e.Element("name"),
                        (string)e.Element("place"),
                        (string)e.Attribute("quantity"),
                        (string)e.Element("note")
                    );
                    if (key == id)
                        grid.Items[grid.Items.Count - 1].Selected = true;
                }
            }
            finally
            {
                grid.EndUpdate();
                editing = false;
            }
            State.Text = "当前显示 " + grid.Items.Count + " 条物品记录";
        }

        void Save()
        {
            if (name.Text.Trim().Length == 0 || place.Text.Trim().Length == 0)
            {
                State.Text = "请填写物品名称和位置";
                return;
            }
            var next = new XElement(data);
            string key = id ?? Guid.NewGuid().ToString("N");
            var original = Find(next, key);
            var item = new XElement(
                "item",
                new XAttribute("id", key),
                new XAttribute("quantity", (int)qty.Value),
                new XElement("name", name.Text.Trim()),
                new XElement("place", place.Text.Trim()),
                new XElement("note", note.Text.Trim())
            );
            if (original == null)
                next.Add(item);
            else
                original.ReplaceWith(item);
            store.Write(next);
            data = next;
            Edit(key);
            RefreshList();
        }

        void UseOne()
        {
            if (id == null || dirty)
            {
                State.Text = "请先选中一条已保存的物品记录";
                return;
            }
            if (qty.Value <= 0)
            {
                State.Text = "此物品已用完";
                return;
            }
            qty.Value--;
            Save();
        }

        void Remove()
        {
            if (
                id == null
                || MessageBox.Show("删除此物品记录？", "物品位置簿", MessageBoxButtons.YesNo)
                    != DialogResult.Yes
            )
                return;
            var next = new XElement(data);
            Find(next, id).Remove();
            store.Write(next);
            data = next;
            Edit(null);
            RefreshList();
        }

        async Task Labels()
        {
            var labels = StorageLabels.Group(Filtered());
            if (labels.Count == 0)
            {
                State.Text = "当前结果中没有可打印的在库物品";
                return;
            }
            var path = UI.SaveAs("收纳标签.pdf", "PDF 文档|*.pdf");
            if (path == null)
                return;
            await Run(
                async (t, p) =>
                {
                    await Task.Run(() => StorageLabels.Print(labels, path, t, p), t);
                    return "已生成 " + labels.Count + " 张标签，可按 A4 实际大小打印";
                }
            );
        }

        void Csv()
        {
            var items = Filtered().ToList();
            if (items.Count == 0)
            {
                State.Text = "当前没有可导出的记录";
                return;
            }
            var path = UI.SaveAs("物品位置.csv", "CSV 表格|*.csv");
            if (path == null)
                return;
            Files.Atomic(
                path,
                s =>
                {
                    using (var w = new StreamWriter(s, new UTF8Encoding(true), 4096, true))
                    {
                        w.WriteLine("物品,位置,数量,备注");
                        foreach (var x in items)
                            w.WriteLine(
                                String.Join(
                                    ",",
                                    new[]
                                    {
                                        (string)x.Element("name"),
                                        (string)x.Element("place"),
                                        (string)x.Attribute("quantity"),
                                        (string)x.Element("note"),
                                    }.Select(Duplicates.Csv)
                                )
                            );
                    }
                },
                true
            );
            State.Text = "已导出当前结果   ·   " + path;
        }
    }
}
