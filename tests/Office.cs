using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Shijian;

internal static partial class Verify
{
    static partial void Extended()
    {
        TableRoundTrip();
        Claims();
        PrintChecks();
        ListeningChecks();
        Remainder();
    }

    static partial void Remainder();

    static void TableRoundTrip()
    {
        string a = Path.Combine(root, "one.csv"),
            b = Path.Combine(root, "two.tsv");
        File.WriteAllText(
            a,
            "编号,名称,备注\r\n00123,咖啡,\"第一行\r\n第二行,有引号\"\"yes\"\"\"\r\n",
            new UTF8Encoding(true)
        );
        File.WriteAllText(b, "名称\t编号\t备注\r\n茶\t0042\t=1+1\r\n", Encoding.GetEncoding(54936));
        var table = Tabular.Merge(new[] { a, b }, 1, true, true, false, T, Progress);
        Is(
            table.Rows.Count == 2 && Tabular.Text(table.Expand(table.Rows[1])[0]) == "0042",
            "merge reordered columns, GB18030 TSV"
        );
        string xlsx = Path.Combine(root, "合并.xlsx");
        Tabular.Xlsx(table, xlsx, T);
        var rows = Tabular.Read(xlsx, T).ToList();
        Is(
            rows.Count == 3
                && Tabular.Text(rows[1].Cells[0]) == "00123"
                && Tabular.Text(rows[2].Cells[2]) == "=1+1",
            "XLSX inline literal cells and leading zeros"
        );
        Is(Tabular.Text(rows[1].Cells[2]).Contains("第二行,有引号\"yes\""), "multiline quoted CSV round trip");
        var data = new JoinedTable();
        data.Headers.AddRange(
            new[] { "交易时间", "收/支", "金额(元)", "交易类型", "交易对方", "交易单号", "当前状态" }
        );
        var map = Enumerable.Range(0, 7).ToArray();
        var when = new DateTime(2026, 12, 2, 12, 15, 0);
        data.Rows.Add(
            new MergedRow
            {
                Map = map,
                Cells = new object[] { when, "支出", 12.30, "餐饮", "面馆", "0001", "支付成功" },
            }
        );
        data.Rows.Add(
            new MergedRow
            {
                Map = map,
                Cells = new object[] { when, "支出", 5, "测试", "商户", "0002", "交易关闭" },
            }
        );
        string ledger = Path.Combine(root, "账单.xlsx");
        Tabular.Xlsx(data, ledger, T);
        var bill = Bills.Read(new[] { ledger, ledger }, T, Progress);
        Is(
            bill.Items.Count == 2
                && bill.Duplicates == 2
                && bill.Items.Single(x => x.Direction == "支出").Amount == 12.30m
                && bill.Other == 1
                && bill.Items[0].When == when,
            "read native Excel date/number, bill dedup and closed status"
        );
        var csv = Path.Combine(root, "支付宝.csv");
        File.WriteAllText(
            csv,
            "交易流水明细\r\n以下为交易记录\r\n交易时间,交易分类,交易对方,商品说明,收/支,金额,交易状态,交易订单号\r\n2026-12-02 07:00:00,餐饮,商店,早饭,支出,35.60,交易成功,0003\r\n",
            Encoding.GetEncoding(54936)
        );
        var parsed = Bills.Read(new[] { csv }, T, Progress);
        Is(
            parsed.Items.Count == 1 && parsed.Items[0].Amount == 35.6m && parsed.Items[0].Id == "0003",
            "preamble and localized CSV bill"
        );
    }

    static void Claims()
    {
        var one = Receipts.Guess("开票日期：2026年12月02日\n税额 ￥3.12\n价税合计（小写）￥ 123.45");
        Is(one.Date == "2026-12-02" && one.Amount == "123.45", "invoice picks labeled total instead of tax");
        Is(
            Receipts.Guess("实付：18.80\n支付金额：88.00").Amount == "",
            "ambiguous receipt amount left for review"
        );
        string file = Path.Combine(root, "票据.png");
        File.WriteAllText(file, "sample");
        var list = new List<Receipt>
        {
            new Receipt
            {
                File = file,
                Date = "2026-12-02",
                Item = "咖啡",
                Category = "餐饮",
                Amount = "12.34",
            },
        };
        var draft = Path.Combine(root, "报销.sjclaim");
        Receipts.Save(draft, list);
        var restored = Receipts.Load(draft);
        string zip = Path.Combine(root, "报销.zip");
        Is(Receipts.Pack(restored, zip, T, Progress) == 12.34m, "claim draft and verified total");
        using (var z = ZipFile.OpenRead(zip))
        using (var r = new StreamReader(z.GetEntry("报销明细.csv").Open()))
            Is(
                z.GetEntry("凭证/001_票据.png") != null && r.ReadToEnd().Contains("合计,12.34"),
                "receipt archive bundles original and UTF-8 manifest"
            );
    }

    static void PrintChecks()
    {
        var paper = PhotoPaper.Arrange(false, 25, 35, 3, 4);
        Is(
            paper.Cols * paper.Rows >= 8 && paper.Left >= 4 && paper.Top >= 4,
            "photo sheet respects paper margins"
        );
        using (var bmp = new Bitmap(400, 300))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.FillRectangle(Brushes.Red, 0, 0, 200, 300);
            }
            using (var photo = PhotoPaper.Photo(bmp, 25, 35, 1, .05, .5))
            {
                Is(
                    photo.Size == new Size(295, 413)
                        && photo.GetPixel(10, 50).R > 220
                        && photo.GetPixel(10, 50).G < 30,
                    "300 dpi crop anchored and clamped"
                );
                string file = Path.Combine(root, "6寸.pdf");
                PhotoPaper.Pdf(photo, paper, file, true);
                var doc = NativeDocs.OpenPdf(file, T).GetAwaiter().GetResult();
                using (var page = doc.GetPage(0))
                    Is(
                        Math.Abs(page.Size.Width * 25.4 / 96 - paper.Width) < .15,
                        "print PDF physical millimeters"
                    );
            }
        }
    }

    static void ListeningChecks()
    {
        string media = Path.Combine(root, "test.wav"),
            file = Path.Combine(root, "notes.sjlisten");
        var notes = new List<Mark>
        {
            new Mark { Ticks = TimeSpan.FromSeconds(15).Ticks, Text = "第二段" },
            new Mark { Ticks = TimeSpan.FromSeconds(3.25).Ticks, Text = "第一段" },
        };
        ListeningBook.Save(file, media, notes);
        string source;
        var saved = ListeningBook.Load(file, out source);
        Is(
            source == media
                && saved[0].Text == "第一段"
                && ListeningBook.Summary(media, saved).Contains("[00:00:03.250]"),
            "timestamped listening notes round trip"
        );
    }
}
