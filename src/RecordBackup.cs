using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Shijian
{
    internal class RecordSet
    {
        public readonly SortedDictionary<string, byte[]> Items = new SortedDictionary<string, byte[]>(
            StringComparer.OrdinalIgnoreCase
        );
        public long Bytes
        {
            get { return Items.Values.Where(b => b != null).Sum(b => (long)b.Length); }
        }
    }

    internal static class RecordBackup
    {
        public static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            { "favorites", "常用工具" },
            { "phrases", "常用短语" },
            { "focus", "专注记录" },
            { "deadlines", "到期事项" },
            { "inventory", "物品位置" },
            { "meals", "菜谱与菜篮" },
            { "scenes", "开工场景" },
            { "worklog", "工作流水" },
            { "packing", "出行清单" },
        };
        const int FileLimit = 16000000,
            CountLimit = 5000;
        const long TotalLimit = 128L * 1024 * 1024;
        const string Manifest = "index.xml",
            Journal = "恢复事务.pending";

        static XmlReaderSettings SafeXml(long limit)
        {
            return new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = limit,
            };
        }

        internal static bool Allowed(string key)
        {
            if (String.IsNullOrEmpty(key) || !key.EndsWith(".xml", StringComparison.Ordinal))
                return false;
            if (key.StartsWith("drafts/", StringComparison.Ordinal))
                return DraftFile.ValidKey(key.Substring(7, key.Length - 7 - 4));
            return Names.ContainsKey(key.Substring(0, key.Length - 4));
        }

        static string Location(string folder, string key)
        {
            if (!Allowed(key))
                throw new InvalidDataException("记录名称无效。");
            return Path.Combine(folder, key.Replace('/', Path.DirectorySeparatorChar));
        }

        static void CheckLink(string path)
        {
            if (
                (File.Exists(path) || Directory.Exists(path))
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
            )
                throw new IOException("记录目录中存在链接，请检查：" + path);
        }

        static void CheckPath(string folder, string file)
        {
            CheckLink(folder);
            CheckLink(Path.GetDirectoryName(file));
            CheckLink(file);
        }

        static string Digest(byte[] b)
        {
            using (var hash = SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(b));
        }

        static byte[] ReadBytes(Stream s, long length, int limit)
        {
            if (length < 0 || length > limit)
                throw new InvalidDataException("记录超过大小限制。");
            var bytes = new byte[(int)length];
            int pos = 0,
                n;
            while (pos < bytes.Length)
            {
                n = s.Read(bytes, pos, bytes.Length - pos);
                if (n == 0)
                    throw new EndOfStreamException();
                pos += n;
            }
            if (s.ReadByte() != -1)
                throw new InvalidDataException("记录大小与清单不一致。");
            return bytes;
        }

        static void Validate(string key, byte[] bytes)
        {
            using (var s = new MemoryStream(bytes))
            using (var r = XmlReader.Create(s, SafeXml(FileLimit)))
            {
                var x = XDocument.Load(r);
                if (x.Root == null || x.Root.Name != Path.GetFileNameWithoutExtension(key))
                    throw new InvalidDataException("记录类型和文件名不符：" + key);
            }
        }

        static byte[] FromDisk(string folder, string key)
        {
            var path = Location(folder, key);
            CheckPath(folder, path);
            using (var f = File.OpenRead(path))
            {
                var data = ReadBytes(f, f.Length, FileLimit);
                Validate(key, data);
                return data;
            }
        }

        public static RecordSet Capture(string folder)
        {
            var set = new RecordSet();
            if (!Directory.Exists(folder))
                return set;
            var keys = Names.Keys.Select(s => s + ".xml").Where(k => File.Exists(Location(folder, k))).ToList();
            string drafts = Path.Combine(folder, "drafts");
            CheckLink(drafts);
            if (Directory.Exists(drafts))
                keys.AddRange(
                    Directory
                        .EnumerateFiles(drafts, "d*.xml")
                        .Select(p => "drafts/" + Path.GetFileName(p))
                        .Where(Allowed)
                        .Take(CountLimit + 1)
                );
            if (keys.Count > CountLimit)
                throw new IOException("记录超过 5000 份，请分卷保存草稿。");
            long total = 0;
            foreach (string key in keys)
            {
                var path = Location(folder, key);
                total += new FileInfo(path).Length;
                if (total > TotalLimit)
                    throw new IOException("记录总量超过 128 MB。");
                set.Items.Add(key, FromDisk(folder, key));
            }
            return set;
        }

        public static string Describe(RecordSet set)
        {
            var names = set
                .Items.Keys.Where(k => !k.Contains("/"))
                .Select(k => Names[Path.GetFileNameWithoutExtension(k)])
                .ToList();
            int drafts = set.Items.Keys.Count(k => k.StartsWith("drafts/"));
            if (drafts > 0)
                names.Add(drafts + " 篇写作草稿");
            return String.Join("、", names);
        }

        public static void Save(RecordSet set, string path, bool journal = false)
        {
            Files.Atomic(
                path,
                s =>
                {
                    using (var zip = new ZipArchive(s, ZipArchiveMode.Create, true))
                    {
                        var root = new XElement(
                            "shijian-records",
                            new XAttribute("version", 1),
                            new XAttribute("transaction", journal)
                        );
                        foreach (var item in set.Items)
                        {
                            if (!Allowed(item.Key))
                                throw new InvalidDataException();
                            var record = new XElement("file", new XAttribute("name", item.Key));
                            root.Add(record);
                            if (item.Value == null)
                            {
                                if (!journal)
                                    throw new InvalidDataException();
                                record.SetAttributeValue("absent", true);
                                continue;
                            }
                            record.SetAttributeValue("bytes", item.Value.Length);
                            record.SetAttributeValue("sha256", Digest(item.Value));
                            using (var output = zip.CreateEntry(item.Key).Open())
                                output.Write(item.Value, 0, item.Value.Length);
                        }
                        using (var m = zip.CreateEntry(Manifest).Open())
                            root.Save(m);
                    }
                },
                !journal
            );
        }

        public static RecordSet Read(string path, bool journal = false)
        {
            var set = new RecordSet();
            using (var zip = ZipFile.OpenRead(path))
            {
                if (zip.Entries.Count > CountLimit + 1)
                    throw new InvalidDataException("备份文件数过多。");
                var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
                foreach (var e in zip.Entries)
                {
                    if (entries.ContainsKey(e.FullName) || !(e.FullName == Manifest || Allowed(e.FullName)))
                        throw new InvalidDataException("备份含有无效或重复的条目。");
                    entries.Add(e.FullName, e);
                }
                ZipArchiveEntry manifest;
                if (!entries.TryGetValue(Manifest, out manifest) || manifest.Length > 2000000)
                    throw new InvalidDataException("缺少有效的备份清单。");
                XElement index;
                using (var input = manifest.Open())
                using (var r = XmlReader.Create(input, SafeXml(2000000)))
                    index = XElement.Load(r);
                if (
                    index.Name != "shijian-records"
                    || (int?)index.Attribute("version") != 1
                    || (bool?)index.Attribute("transaction") != journal
                )
                    throw new InvalidDataException("备份格式或版本不符。");
                long total = 0;
                entries.Remove(Manifest);
                foreach (var x in index.Elements("file"))
                {
                    string key = (string)x.Attribute("name");
                    if (!Allowed(key) || set.Items.ContainsKey(key) || set.Items.Count >= CountLimit)
                        throw new InvalidDataException("清单条目无效。");
                    if ((bool?)x.Attribute("absent") == true && journal)
                    {
                        set.Items.Add(key, null);
                        continue;
                    }
                    ZipArchiveEntry e;
                    if (
                        !entries.TryGetValue(key, out e)
                        || e.Length != (long?)x.Attribute("bytes")
                        || (total += e.Length) > TotalLimit
                    )
                        throw new InvalidDataException("备份长度或清单不符。");
                    using (var input = e.Open())
                    {
                        var bytes = ReadBytes(input, e.Length, FileLimit);
                        if (Digest(bytes) != (string)x.Attribute("sha256"))
                            throw new InvalidDataException("记录校验失败：" + key);
                        Validate(key, bytes);
                        set.Items.Add(key, bytes);
                    }
                    entries.Remove(key);
                }
                if (entries.Count != 0)
                    throw new InvalidDataException("备份含有未登记的文件。");
            }
            return set;
        }

        static void WriteRecord(string folder, string key, byte[] bytes)
        {
            string path = Location(folder, key);
            CheckPath(folder, path);
            if (bytes == null)
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            Files.Atomic(path, s => s.Write(bytes, 0, bytes.Length), true);
        }

        public static void Recover(string folder)
        {
            string pending = Path.Combine(folder, Journal);
            if (!File.Exists(pending))
                return;
            CheckPath(folder, pending);
            var rollback = Read(pending, true);
            foreach (var kv in rollback.Items)
                WriteRecord(folder, kv.Key, kv.Value);
            File.Delete(pending);
        }

        public static string Restore(string folder, RecordSet incoming)
        {
            if (incoming.Items.Count == 0)
                throw new InvalidDataException("备份里没有个人记录。");
            Directory.CreateDirectory(folder);
            Recover(folder);
            var old = Capture(folder);
            string backup = null;
            if (old.Items.Count > 0)
            {
                string dir = Path.Combine(folder, "恢复前备份");
                CheckLink(dir);
                Directory.CreateDirectory(dir);
                backup = Path.Combine(
                    dir,
                    DateTime.Now.ToString("yyyyMMdd_HHmmss")
                        + "_"
                        + Guid.NewGuid().ToString("N").Substring(0, 6)
                        + ".sjbackup"
                );
                Save(old, backup);
            }
            var rollback = new RecordSet();
            foreach (string key in incoming.Items.Keys)
            {
                byte[] before;
                old.Items.TryGetValue(key, out before);
                rollback.Items.Add(key, before);
            }
            string pending = Path.Combine(folder, Journal);
            Save(rollback, pending, true);
            try
            {
                foreach (var kv in incoming.Items)
                    WriteRecord(folder, kv.Key, kv.Value);
                File.Delete(pending);
            }
            catch
            {
                Recover(folder);
                throw;
            }
            return backup;
        }
    }
}
