using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

namespace Shijian
{
    internal class Receipt
    {
        public string File = "",
            Date = "",
            Category = "",
            Item = "",
            Amount = "",
            Raw = "";
    }

    internal static class Receipts
    {
        static readonly Regex DateRx = new Regex(
            @"(?<![0-9])(?<y>20[0-9]{2})[-年/.](?<m>[0-9]{1,2})[-月/.](?<d>[0-9]{1,2})日?(?![0-9])"
        );
        const string Value = @"(?:人民币)?[¥￥]?(?<money>(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d{1,2})?)(?![\d.,])";
        static readonly Regex Paid = new Regex(
            @"(?:实际支付(?:金额)?|实付(?:款|金额)?|支付金额|实际付款|合计金额|价税合计(?:[（(]大写[）)][^\n]{0,40}?)?[（(]?小写[）)]?|小写[）)]?|总计)[：:=]?(?:\r?\n)?"
                + Value
        );

        static string ValidDate(Match m)
        {
            DateTime date;
            string text = m.Groups["y"].Value + "-" + m.Groups["m"].Value + "-" + m.Groups["d"].Value;
            return DateTime.TryParseExact(
                text,
                "yyyy-M-d",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out date
            )
                ? date.ToString("yyyy-MM-dd")
                : "";
        }

        public static Receipt Guess(string raw)
        {
            string text = raw.Normalize(NormalizationForm.FormKC).Replace(" ", "").Replace("\t", "");
            var guess = new Receipt { Raw = raw };
            var dates = DateRx
                .Matches(text)
                .Cast<Match>()
                .Select(ValidDate)
                .Where(v => v.Length > 0)
                .Distinct()
                .ToList();
            var labeled = Regex.Match(
                text,
                @"(?:开票日期|交易时间|支付时间|消费日期|付款时间|订单时间)[：:]?(?:\r?\n)?" + DateRx.ToString()
            );
            guess.Date =
                labeled.Success ? ValidDate(labeled)
                : dates.Count == 1 ? dates[0]
                : "";
            var amounts = Paid.Matches(text)
                .Cast<Match>()
                .Select(m => m.Groups["money"].Value.Replace(",", ""))
                .Select(s =>
                {
                    decimal n;
                    return
                        Decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n)
                        && n > 0
                        && n < 1000000000
                        ? n.ToString("0.00", CultureInfo.InvariantCulture)
                        : "";
                })
                .Where(s => s.Length > 0)
                .Distinct()
                .ToList();
            if (amounts.Count == 1)
                guess.Amount = amounts[0];
            return guess;
        }

        public static async Task<Receipt> Read(string file, CancellationToken t)
        {
            if (!String.Equals(Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase))
                return Guess(await NativeDocs.ReadImage(file, "", t));
            string temp = Path.Combine(
                Path.GetTempPath(),
                "sj-ticket-" + Guid.NewGuid().ToString("N") + ".png"
            );
            try
            {
                var doc = await NativeDocs.OpenPdf(file, t);
                await NativeDocs.Render(doc, 1, 1800, temp, t);
                return Guess(await NativeDocs.ReadImage(temp, "", t));
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }

        public static decimal Money(Receipt e)
        {
            decimal n;
            if (
                !Decimal.TryParse(
                    e.Amount.Trim(),
                    NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,
                    out n
                )
                || n <= 0
                || n > 1000000000
                || Decimal.Round(n, 2) != n
            )
                throw new ArgumentException(
                    "请核对「" + Path.GetFileName(e.File) + "」的金额（元，最多两位小数）。"
                );
            if (e.Date.Trim().Length > 0)
            {
                DateTime day;
                if (
                    !DateTime.TryParseExact(
                        e.Date.Trim(),
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out day
                    )
                )
                    throw new ArgumentException("日期请填写 yyyy-MM-dd，或留空。");
            }
            return n;
        }

        public static decimal Pack(List<Receipt> rows, string path, CancellationToken t, IProgress<string> p)
        {
            if (rows.Count == 0)
                throw new ArgumentException("请添加凭证。");
            Files.RequireSeparate(path, rows.Select(x => x.File));
            decimal total = rows.Sum(e => Money(e));
            Files.Atomic(
                path,
                s =>
                {
                    using (var zip = new ZipArchive(s, ZipArchiveMode.Create, true, Encoding.UTF8))
                    {
                        var csv = new StringBuilder();
                        csv.AppendLine("编号,日期,类别,事项,金额（元）,凭证文件");
                        var buffer = new byte[131072];
                        for (int i = 0; i < rows.Count; i++)
                        {
                            t.ThrowIfCancellationRequested();
                            var e = rows[i];
                            string seq = (i + 1).ToString("D3");
                            string entry = "凭证/" + seq + "_" + Path.GetFileName(e.File);
                            p.Report("打包 " + (i + 1) + " / " + rows.Count);
                            using (var dest = zip.CreateEntry(entry, CompressionLevel.NoCompression).Open())
                            using (
                                var src = new FileStream(e.File, FileMode.Open, FileAccess.Read, FileShare.Read)
                            )
                            {
                                int n;
                                while ((n = src.Read(buffer, 0, buffer.Length)) != 0)
                                {
                                    t.ThrowIfCancellationRequested();
                                    dest.Write(buffer, 0, n);
                                }
                            }
                            csv.AppendLine(
                                String.Join(
                                    ",",
                                    new[]
                                    {
                                        seq,
                                        e.Date,
                                        e.Category,
                                        e.Item,
                                        Money(e).ToString("0.00", CultureInfo.InvariantCulture),
                                        entry,
                                    }.Select(Duplicates.Csv)
                                )
                            );
                        }
                        csv.AppendLine(",,,合计," + total.ToString("0.00", CultureInfo.InvariantCulture) + ",");
                        using (
                            var w = new StreamWriter(
                                zip.CreateEntry("报销明细.csv").Open(),
                                new UTF8Encoding(true)
                            )
                        )
                            w.Write(csv.ToString());
                    }
                    t.ThrowIfCancellationRequested();
                },
                true
            );
            return total;
        }

        public static void Save(string path, IEnumerable<Receipt> rows)
        {
            var values = rows.ToList();
            Files.RequireSeparate(path, values.Select(x => x.File));
            var doc = new XElement(
                "shijian-claims",
                new XAttribute("version", 1),
                values.Select(e => new XElement(
                    "row",
                    new XElement("file", e.File),
                    new XElement("date", e.Date),
                    new XElement("category", e.Category),
                    new XElement("item", e.Item),
                    new XElement("amount", e.Amount),
                    new XElement("raw", e.Raw)
                ))
            );
            Files.Atomic(path, s => doc.Save(s), true);
        }

        public static List<Receipt> Load(string path)
        {
            using (
                var r = XmlReader.Create(
                    path,
                    new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null,
                        MaxCharactersInDocument = 12000000,
                    }
                )
            )
            {
                var doc = XElement.Load(r);
                if (doc.Name != "shijian-claims" || (string)doc.Attribute("version") != "1")
                    throw new InvalidDataException("无效的报销草稿。");
                return doc.Elements("row")
                    .Select(e => new Receipt
                    {
                        File = (string)e.Element("file") ?? "",
                        Date = (string)e.Element("date") ?? "",
                        Category = (string)e.Element("category") ?? "",
                        Item = (string)e.Element("item") ?? "",
                        Amount = (string)e.Element("amount") ?? "",
                        Raw = (string)e.Element("raw") ?? "",
                    })
                    .ToList();
            }
        }
    }

    internal class ReceiptPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            AddFiles(files);
        }

        readonly DataGridView grid;
        readonly TextBox raw;
        bool dirty;

        public ReceiptPage()
            : base(
                "报销收据夹",
                "把照片和 PDF 凭证打成一个 ZIP，附上金额明细。识别首面的日期和实付金额后，请在表格中核对，可直接改字。"
            )
        {
            Add(
                UI.Bar(
                    UI.Button(
                        "添加凭证",
                        () =>
                            AddFiles(
                                UI.PickFiles(
                                    "图片及 PDF|*.pdf;*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.webp;*.heic"
                                )
                            )
                    ),
                    UI.Button("识别空白字段", async () => await Recognize()),
                    UI.Button(
                        "移出此行",
                        () =>
                        {
                            if (grid.CurrentRow != null)
                            {
                                grid.Rows.Remove(grid.CurrentRow);
                                dirty = true;
                            }
                        }
                    )
                )
            );
            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowDrop = true,
                AllowUserToAddRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = System.Drawing.Color.White,
                RowHeadersWidth = 30,
            };
            foreach (var name in new[] { "原始凭证", "日期", "类别", "事项", "金额（元）" })
                grid.Columns.Add(name, name);
            grid.Columns[0].ReadOnly = true;
            grid.Columns[0].FillWeight = 155;
            grid.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = DragDropEffects.Copy;
            };
            grid.DragDrop += (s, e) => AddFiles((string[])e.Data.GetData(DataFormats.FileDrop));
            Add(grid, 62);
            Add(UI.Label("选中凭证的识别原文", 9));
            raw = UI.Editor(true);
            Add(raw, 38);
            Add(
                UI.Bar(
                    UI.Button("导出报销 ZIP", async () => await Pack(), true),
                    UI.Button("保存草稿", Save),
                    UI.Button("打开草稿", LoadDraft)
                )
            );
            grid.SelectionChanged += (s, e) =>
            {
                var e1 = grid.CurrentRow == null ? null : grid.CurrentRow.Tag as Receipt;
                raw.Text = e1 == null ? "" : e1.Raw;
            };
            grid.CellValueChanged += (s, e) => dirty = true;
        }

        void Append(Receipt e)
        {
            int n = grid.Rows.Add(Path.GetFileName(e.File), e.Date, e.Category, e.Item, e.Amount);
            grid.Rows[n].Tag = e;
            grid.Rows[n].Cells[0].ToolTipText = e.File;
        }

        void AddFiles(string[] paths)
        {
            var known = new HashSet<string>(
                grid.Rows.Cast<DataGridViewRow>().Select(r => ((Receipt)r.Tag).File),
                StringComparer.OrdinalIgnoreCase
            );
            foreach (var p in paths.Where(File.Exists))
            {
                if (
                    (
                        Pictures.Accepts(p)
                        || Path.GetExtension(p).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
                    ) && known.Add(p)
                )
                {
                    Append(new Receipt { File = p, Item = Path.GetFileNameWithoutExtension(p) });
                    dirty = true;
                }
            }
            State.Text = grid.Rows.Count + " 份凭证，金额需核对后导出";
        }

        List<Receipt> ReadRows()
        {
            grid.EndEdit();
            return grid
                .Rows.Cast<DataGridViewRow>()
                .Select(r =>
                {
                    var old = (Receipt)r.Tag;
                    return new Receipt
                    {
                        File = old.File,
                        Raw = old.Raw,
                        Date = Convert.ToString(r.Cells[1].Value),
                        Category = Convert.ToString(r.Cells[2].Value),
                        Item = Convert.ToString(r.Cells[3].Value),
                        Amount = Convert.ToString(r.Cells[4].Value),
                    };
                })
                .ToList();
        }

        async Task Recognize()
        {
            grid.EndEdit();
            if (grid.Rows.Count == 0)
                return;
            await Run(
                async (t, p) =>
                {
                    int count = 0;
                    var errors = new List<string>();
                    foreach (DataGridViewRow r in grid.Rows)
                    {
                        t.ThrowIfCancellationRequested();
                        var e = (Receipt)r.Tag;
                        if (
                            !String.IsNullOrWhiteSpace(Convert.ToString(r.Cells[1].Value))
                            && !String.IsNullOrWhiteSpace(Convert.ToString(r.Cells[4].Value))
                        )
                            continue;
                        try
                        {
                            p.Report("识别凭证 " + (r.Index + 1) + " / " + grid.Rows.Count);
                            var guess = await Receipts.Read(e.File, t);
                            e.Raw = guess.Raw;
                            if (String.IsNullOrWhiteSpace(Convert.ToString(r.Cells[1].Value)))
                                r.Cells[1].Value = guess.Date;
                            if (String.IsNullOrWhiteSpace(Convert.ToString(r.Cells[4].Value)))
                                r.Cells[4].Value = guess.Amount;
                            count++;
                            dirty = true;
                            if (r == grid.CurrentRow)
                                raw.Text = e.Raw;
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            errors.Add(Path.GetFileName(e.File) + " · " + ex.Message);
                        }
                    }
                    if (errors.Count > 0)
                        ReportView.Show(this, "未识别的凭证", errors);
                    return "已读 " + count + " 份   ·   请核对日期和金额，未识别的字段可手填";
                }
            );
        }

        async Task Pack()
        {
            var rows = ReadRows();
            if (rows.Count == 0)
                return;
            foreach (var e in rows)
                Receipts.Money(e);
            var file = UI.SaveAs("报销材料.zip", "ZIP 压缩包|*.zip");
            if (file == null)
                return;
            await Run(
                async (t, p) =>
                {
                    var total = await Task.Run(() => Receipts.Pack(rows, file, t, p), t);
                    return "已打包 "
                        + rows.Count
                        + " 份凭证   ·   合计 ¥"
                        + total.ToString("0.00")
                        + "   ·   "
                        + file;
                }
            );
        }

        void Save()
        {
            var path = UI.SaveAs("报销草稿.sjclaim", "报销草稿|*.sjclaim");
            if (path == null)
                return;
            Receipts.Save(path, ReadRows());
            dirty = false;
            State.Text = "草稿已保存";
        }

        bool MayLeave()
        {
            return !dirty
                || grid.Rows.Count == 0
                || MessageBox.Show("放弃报销草稿尚未保存的修改？", "报销收据夹", MessageBoxButtons.YesNo)
                    == DialogResult.Yes;
        }

        public override bool CanClose()
        {
            return MayLeave();
        }

        void LoadDraft()
        {
            var f = UI.PickFiles("报销草稿|*.sjclaim", false);
            if (f.Length == 0 || !MayLeave())
                return;
            var rows = Receipts.Load(f[0]);
            grid.Rows.Clear();
            foreach (var e in rows)
                Append(e);
            dirty = false;
            State.Text = "已打开 " + rows.Count + " 份凭证的草稿";
        }
    }
}
