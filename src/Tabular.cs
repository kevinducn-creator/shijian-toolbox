using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using ExcelDataReader;

namespace Shijian
{
    internal class SheetRow
    {
        public string Sheet;
        public int Number,
            SheetNumber;
        public object[] Cells;
    }

    internal class MergedRow
    {
        public string From;
        public int[] Map;
        public object[] Cells;
    }

    internal class JoinedTable
    {
        public List<string> Headers = new List<string>();
        public List<MergedRow> Rows = new List<MergedRow>();
        public int Repeats;
        public bool Source;

        public object[] Expand(MergedRow r)
        {
            var values = new object[Headers.Count];
            for (int i = 0; i < Math.Min(r.Map.Length, r.Cells.Length); i++)
                values[r.Map[i]] = r.Cells[i];
            if (Source)
                values[values.Length - 1] = r.From;
            return values;
        }
    }

    internal static class Tabular
    {
        public const string Filter = "表格与明细|*.xlsx;*.xls;*.xlsb;*.csv;*.tsv";

        public static bool Accepts(string path)
        {
            return new[] { ".xlsx", ".xls", ".xlsb", ".csv", ".tsv" }.Contains(
                Path.GetExtension(path),
                StringComparer.OrdinalIgnoreCase
            );
        }

        public static string Text(object val)
        {
            if (val == null || val == DBNull.Value)
                return "";
            if (val is DateTime)
            {
                var d = (DateTime)val;
                return d.ToString(
                    d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture
                );
            }
            return Convert.ToString(val, CultureInfo.InvariantCulture);
        }

        public static IEnumerable<SheetRow> Read(string path, CancellationToken t)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            var opts = new ExcelReaderConfiguration
            {
                FallbackEncoding = Encoding.GetEncoding(54936),
                TrimWhiteSpace = false,
                AutodetectSeparators = ext == ".tsv" ? new[] { '\t' } : new[] { ',', ';', '\t' },
            };
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (
                var reader =
                    (ext == ".csv" || ext == ".tsv")
                        ? ExcelReaderFactory.CreateCsvReader(file, opts)
                        : ExcelReaderFactory.CreateReader(file, opts)
            )
            {
                int sheet = 0;
                do
                {
                    sheet++;
                    int n = 0;
                    while (reader.Read())
                    {
                        t.ThrowIfCancellationRequested();
                        n++;
                        if (reader.FieldCount > 4096)
                            throw new InvalidDataException("工作表超过 4096 列：" + reader.Name);
                        var values = new object[reader.FieldCount];
                        reader.GetValues(values);
                        int last = values.Length;
                        while (last > 0 && String.IsNullOrEmpty(Text(values[last - 1])))
                            last--;
                        if (last != values.Length)
                            Array.Resize(ref values, last);
                        yield return new SheetRow
                        {
                            Sheet = String.IsNullOrWhiteSpace(reader.Name) ? "明细" : reader.Name,
                            SheetNumber = sheet,
                            Number = n,
                            Cells = values,
                        };
                    }
                } while (reader.NextResult());
            }
        }

        public static JoinedTable Merge(
            string[] paths,
            int headerLine,
            bool allSheets,
            bool withSource,
            bool unique,
            CancellationToken t,
            IProgress<string> p
        )
        {
            var table = new JoinedTable { Source = withSource };
            var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            long cellCount = 0;
            foreach (var path in paths)
            {
                p.Report("读取 " + Path.GetFileName(path));
                int[] map = null;
                int lastSheet = 0;
                foreach (var row in Read(path, t))
                {
                    if (!allSheets && row.SheetNumber > 1)
                        break;
                    if (lastSheet != row.SheetNumber)
                    {
                        map = null;
                        lastSheet = row.SheetNumber;
                    }
                    if (row.Number < headerLine || row.Cells.Length == 0)
                        continue;
                    string from = Path.GetFileName(path) + " / " + row.Sheet;
                    if (map == null)
                    {
                        var headers = row.Cells.Select(v => Text(v).Trim()).ToArray();
                        if (
                            headers.Any(String.IsNullOrEmpty)
                            || headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length
                        )
                            throw new InvalidDataException(from + " 的表头含空列或重名，请调整表头行或源表。");
                        map = new int[headers.Length];
                        for (int i = 0; i < headers.Length; i++)
                        {
                            int idx;
                            if (!names.TryGetValue(headers[i], out idx))
                            {
                                idx = names.Count;
                                names.Add(headers[i], idx);
                                table.Headers.Add(headers[i]);
                            }
                            map[i] = idx;
                        }
                        if (names.Count > 512)
                            throw new InvalidDataException("合并后超过 512 列，请分批处理。");
                        continue;
                    }
                    if (row.Cells.Length > map.Length)
                        throw new InvalidDataException(from + " 第 " + row.Number + " 行包含没有表头的列。");
                    table.Rows.Add(
                        new MergedRow
                        {
                            Map = map,
                            Cells = row.Cells,
                            From = from,
                        }
                    );
                    cellCount += row.Cells.Length;
                    if (table.Rows.Count > 250000 || cellCount > 3000000)
                        throw new InvalidDataException("已超过 25 万行或 300 万个单元格，请分批处理。");
                }
            }
            if (table.Headers.Count == 0)
                throw new InvalidDataException("没有找到表头，请检查表头行。");
            if (withSource)
            {
                string name = "来源文件及工作表";
                while (names.ContainsKey(name))
                    name += "（来源）";
                table.Headers.Add(name);
            }
            if (unique)
            {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                var kept = new List<MergedRow>();
                foreach (var r in table.Rows)
                {
                    t.ThrowIfCancellationRequested();
                    var fields = table.Expand(r);
                    var key = new StringBuilder();
                    for (int i = 0; i < fields.Length - (withSource ? 1 : 0); i++)
                    {
                        var cell = Text(fields[i]);
                        key.Append(cell.Length).Append(':').Append(cell);
                    }
                    if (keys.Add(key.ToString()))
                        kept.Add(r);
                    else
                        table.Repeats++;
                }
                table.Rows = kept;
            }
            return table;
        }

        public static void Csv(JoinedTable table, string path, CancellationToken t)
        {
            Files.Atomic(
                path,
                s =>
                {
                    using (var w = new StreamWriter(s, new UTF8Encoding(true), 8192, true))
                    {
                        w.WriteLine(String.Join(",", table.Headers.Select(Duplicates.Csv)));
                        foreach (var row in table.Rows)
                        {
                            t.ThrowIfCancellationRequested();
                            w.WriteLine(
                                String.Join(",", table.Expand(row).Select(v => Duplicates.Csv(Text(v))))
                            );
                        }
                    }
                },
                true
            );
        }

        const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main",
            RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        static string Column(int index)
        {
            string a = "";
            for (int n = index + 1; n > 0; n = (n - 1) / 26)
                a = (char)('A' + (n - 1) % 26) + a;
            return a;
        }

        static void Part(ZipArchive archive, string name, string xml)
        {
            using (
                var writer = new StreamWriter(
                    archive.CreateEntry(name, CompressionLevel.Fastest).Open(),
                    new UTF8Encoding(false)
                )
            )
                writer.Write(xml);
        }

        static string XString(string s)
        {
            var result = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (Char.IsHighSurrogate(c) && i + 1 < s.Length && Char.IsLowSurrogate(s[i + 1]))
                {
                    result.Append(c).Append(s[++i]);
                    continue;
                }
                bool literalEscape =
                    c == '_'
                    && i + 6 < s.Length
                    && s[i + 1] == 'x'
                    && s[i + 6] == '_'
                    && s.Substring(i + 2, 4).All(Uri.IsHexDigit);
                if (literalEscape || !XmlConvert.IsXmlChar(c) || c == '\r')
                    result.Append("_x").Append(((int)c).ToString("X4")).Append('_');
                else
                    result.Append(c);
            }
            return result.ToString();
        }

        static void WriteRow(XmlWriter w, int number, object[] values, bool header)
        {
            w.WriteStartElement("row", MainNs);
            w.WriteAttributeString("r", number.ToString());
            for (int i = 0; i < values.Length; i++)
            {
                var v = values[i];
                if (v == null || v == DBNull.Value)
                    continue;
                w.WriteStartElement("c", MainNs);
                w.WriteAttributeString("r", Column(i) + number);
                if (v is double || v is int || v is decimal || v is long || v is float)
                {
                    w.WriteElementString("v", MainNs, Convert.ToString(v, CultureInfo.InvariantCulture));
                }
                else if (v is bool)
                {
                    w.WriteAttributeString("t", "b");
                    w.WriteElementString("v", MainNs, (bool)v ? "1" : "0");
                }
                else if (v is DateTime && ((DateTime)v).Year >= 1900)
                {
                    w.WriteAttributeString("s", "2");
                    w.WriteElementString(
                        "v",
                        MainNs,
                        ((DateTime)v).ToOADate().ToString("R", CultureInfo.InvariantCulture)
                    );
                }
                else
                {
                    string text = Text(v);
                    if (text.Length > 32767)
                        throw new InvalidDataException(
                            "第 " + number + " 行包含超过 Excel 32767 字符上限的单元格，请导出 CSV。"
                        );
                    w.WriteAttributeString("t", "inlineStr");
                    if (header)
                        w.WriteAttributeString("s", "1");
                    w.WriteStartElement("is", MainNs);
                    w.WriteStartElement("t", MainNs);
                    w.WriteAttributeString("xml", "space", null, "preserve");
                    w.WriteString(XString(text));
                    w.WriteEndElement();
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }

        public static void Xlsx(JoinedTable table, string path, CancellationToken t)
        {
            Files.Atomic(
                path,
                s =>
                {
                    using (var zip = new ZipArchive(s, ZipArchiveMode.Create, true))
                    {
                        Part(
                            zip,
                            "[Content_Types].xml",
                            "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Default Extension='xml' ContentType='application/xml'/><Override PartName='/xl/workbook.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml'/><Override PartName='/xl/worksheets/sheet1.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml'/><Override PartName='/xl/styles.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml'/></Types>"
                        );
                        Part(
                            zip,
                            "_rels/.rels",
                            "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='rId1' Type='"
                                + RelNs
                                + "/officeDocument' Target='xl/workbook.xml'/></Relationships>"
                        );
                        Part(
                            zip,
                            "xl/workbook.xml",
                            "<workbook xmlns='"
                                + MainNs
                                + "' xmlns:r='"
                                + RelNs
                                + "'><sheets><sheet name='合并明细' sheetId='1' r:id='rId1'/></sheets></workbook>"
                        );
                        Part(
                            zip,
                            "xl/_rels/workbook.xml.rels",
                            "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='rId1' Type='"
                                + RelNs
                                + "/worksheet' Target='worksheets/sheet1.xml'/><Relationship Id='rId2' Type='"
                                + RelNs
                                + "/styles' Target='styles.xml'/></Relationships>"
                        );
                        Part(
                            zip,
                            "xl/styles.xml",
                            "<styleSheet xmlns='"
                                + MainNs
                                + "'><numFmts count='1'><numFmt numFmtId='164' formatCode='yyyy-mm-dd hh:mm:ss'/></numFmts><fonts count='2'><font><sz val='11'/><name val='Microsoft YaHei'/></font><font><b/><color rgb='FFFFFFFF'/><sz val='11'/><name val='Microsoft YaHei'/></font></fonts><fills count='3'><fill><patternFill patternType='none'/></fill><fill><patternFill patternType='gray125'/></fill><fill><patternFill patternType='solid'><fgColor rgb='FF176955'/><bgColor indexed='64'/></patternFill></fill></fills><borders count='1'><border/></borders><cellStyleXfs count='1'><xf/></cellStyleXfs><cellXfs count='3'><xf/><xf fontId='1' fillId='2' applyFont='1' applyFill='1'/><xf numFmtId='164' applyNumberFormat='1'/></cellXfs><cellStyles count='1'><cellStyle name='Normal' xfId='0' builtinId='0'/></cellStyles></styleSheet>"
                        );
                        using (
                            var stream = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest)
                                .Open()
                        )
                        using (
                            var w = XmlWriter.Create(
                                stream,
                                new XmlWriterSettings
                                {
                                    Encoding = new UTF8Encoding(false),
                                    CloseOutput = false,
                                }
                            )
                        )
                        {
                            w.WriteStartElement("worksheet", MainNs);
                            w.WriteStartElement("sheetViews", MainNs);
                            w.WriteStartElement("sheetView", MainNs);
                            w.WriteAttributeString("workbookViewId", "0");
                            w.WriteStartElement("pane", MainNs);
                            w.WriteAttributeString("ySplit", "1");
                            w.WriteAttributeString("topLeftCell", "A2");
                            w.WriteAttributeString("activePane", "bottomLeft");
                            w.WriteAttributeString("state", "frozen");
                            w.WriteEndElement();
                            w.WriteEndElement();
                            w.WriteEndElement();
                            w.WriteStartElement("cols", MainNs);
                            for (int c = 0; c < table.Headers.Count; c++)
                            {
                                w.WriteStartElement("col", MainNs);
                                w.WriteAttributeString("min", (c + 1).ToString());
                                w.WriteAttributeString("max", (c + 1).ToString());
                                w.WriteAttributeString(
                                    "width",
                                    Math.Min(42, Math.Max(18, table.Headers[c].Length * 2 + 4)).ToString()
                                );
                                w.WriteAttributeString("customWidth", "1");
                                w.WriteEndElement();
                            }
                            w.WriteEndElement();
                            w.WriteStartElement("sheetData", MainNs);
                            WriteRow(w, 1, table.Headers.Cast<object>().ToArray(), true);
                            int n = 1;
                            foreach (var r in table.Rows)
                            {
                                t.ThrowIfCancellationRequested();
                                WriteRow(w, ++n, table.Expand(r), false);
                            }
                            w.WriteEndElement();
                            w.WriteStartElement("autoFilter", MainNs);
                            w.WriteAttributeString("ref", "A1:" + Column(table.Headers.Count - 1) + n);
                            w.WriteEndElement();
                            w.WriteEndElement();
                        }
                    }
                },
                true
            );
        }
    }

    internal class MergeTablesPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            this.files.Append(files);
        }

        readonly FileQueue files;
        readonly NumericUpDown header;
        readonly CheckBox all,
            source,
            unique;
        readonly ListView preview;
        readonly Button xlsx,
            csv;
        JoinedTable table;

        public MergeTablesPage()
            : base(
                "多表合并",
                "把 Excel、CSV、TSV 的数据按表头名称对齐。不同列自动补空，公式取已保存的值，Excel 输出保留文本编号。"
            )
        {
            files = new FileQueue(Tabular.Filter, Tabular.Accepts);
            Add(files, 45);
            header = UI.Number(1, 1000, 1, 56);
            all = Flag("所有工作表", true);
            source = Flag("添加来源列", true);
            unique = Flag("整行去重", false);
            Add(UI.Bar(UI.Label("表头起始行"), header, all, source, unique));
            xlsx = UI.Button("保存 XLSX", async () => await Export(true));
            csv = UI.Button("保存 CSV", async () => await Export(false));
            Add(UI.Bar(UI.Button("合并并预览", async () => await Merge(), true), xlsx, csv));
            preview = UI.Grid();
            Add(preview, 55);
            files.Changed += Clear;
            header.ValueChanged += (s, e) => Clear();
            foreach (var cb in new[] { all, source, unique })
                cb.CheckedChanged += (s, e) => Clear();
            Clear();
        }

        static CheckBox Flag(string s, bool yes)
        {
            return new CheckBox
            {
                Text = s,
                Checked = yes,
                AutoSize = true,
                Margin = new Padding(0, 8, 8, 0),
            };
        }

        void Clear()
        {
            table = null;
            xlsx.Enabled = csv.Enabled = false;
            preview.Clear();
            State.Text = "添加文件后可预览合并结果";
        }

        async Task Merge()
        {
            var paths = files.Paths;
            if (paths.Length == 0)
                return;
            Clear();
            int start = (int)header.Value;
            bool sheets = all.Checked,
                provenance = source.Checked,
                dedupe = unique.Checked;
            await Run(
                async (t, p) =>
                {
                    table = await Task.Run(
                        () => Tabular.Merge(paths, start, sheets, provenance, dedupe, t, p),
                        t
                    );
                    preview.BeginUpdate();
                    try
                    {
                        foreach (var col in table.Headers.Take(25))
                            preview.Columns.Add(col, 130);
                        foreach (var r in table.Rows.Take(100))
                            UI.AddRow(preview, null, table.Expand(r).Take(25).Select(Tabular.Text).ToArray());
                    }
                    finally
                    {
                        preview.EndUpdate();
                    }
                    xlsx.Enabled = csv.Enabled = true;
                    return table.Rows.Count
                        + " 行 × "
                        + table.Headers.Count
                        + " 列   ·   略过重复 "
                        + table.Repeats
                        + " 行   ·   预览最多 100 行、25 列";
                }
            );
        }

        async Task Export(bool excel)
        {
            if (table == null)
                return;
            string file = UI.SaveAs(
                excel ? "合并明细.xlsx" : "合并明细.csv",
                excel ? "Excel 工作簿|*.xlsx" : "CSV 表格|*.csv"
            );
            if (file == null)
                return;
            Files.RequireSeparate(file, files.Paths);
            await Run(
                async (t, p) =>
                {
                    await Task.Run(
                        () =>
                        {
                            if (excel)
                                Tabular.Xlsx(table, file, t);
                            else
                                Tabular.Csv(table, file, t);
                        },
                        t
                    );
                    return "已导出 " + table.Rows.Count + " 行   ·   " + file;
                }
            );
        }
    }
}
