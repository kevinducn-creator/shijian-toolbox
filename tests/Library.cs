using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Shijian;

internal static partial class Verify
{
    static partial void PersonalChecks()
    {
        DraftChecks();
        BackupChecks();
        DeliveryChecks();
    }

    static partial void DeliveryChecks();

    static void DraftChecks()
    {
        var folder = Path.Combine(root, "testdrafts");
        var d = new DraftFile(null, folder);
        var time = new DateTime(2025, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        d.Save("随笔", "初稿", time, true);
        d.Save("随笔", "改稿", time.AddMinutes(2), false);
        d.Save("随笔", "定稿", time.AddMinutes(10), false);
        Is(
            d.Body == "定稿"
                && d.Data.Elements("v").Select(x => x.Value).SequenceEqual(new[] { "改稿", "初稿" }),
            "draft autosave retains prior revisions and checkpoint"
        );
        d.Archive(true);
        var info = DraftFile.Index(folder, new List<string>()).Single();
        Is(
            info.Archived && info.Title == "随笔" && new DraftFile(info.Key, folder).Body == "定稿",
            "archived draft reopens without loss"
        );
        for (int i = 0; i < 22; i++)
            d.Save("随笔", "第" + i, time.AddMinutes(12 + i), true);
        Is(d.Data.Elements("v").Count() == 16 && d.Body == "第21", "draft bounded revision retention");
        Reject(() => new DraftFile("../escape", folder), "draft id validation");
    }

    static void BackupChecks()
    {
        string source = Path.Combine(root, "source-library"),
            dest = Path.Combine(root, "target-library"),
            zip = Path.Combine(root, "library.sjbackup");
        var phrases = new LocalRecordFile("phrases", source);
        phrases.Read();
        phrases.Write(new XElement("phrases", new XElement("phrase", "hello")));
        var note = new DraftFile(null, Path.Combine(source, "drafts"));
        note.Save("测试", "中文\n草稿", DateTime.UtcNow, true);
        File.WriteAllText(Path.Combine(source, "unrelated.txt"), "private");
        var records = RecordBackup.Capture(source);
        RecordBackup.Save(records, zip);
        var incoming = RecordBackup.Read(zip);
        Is(
            incoming.Items.Count == 2 && incoming.Items.All(x => records.Items[x.Key].SequenceEqual(x.Value)),
            "portable record backup verifies all hashes and known record types"
        );
        var old = new LocalRecordFile("phrases", dest);
        old.Read();
        old.Write(new XElement("phrases", "previous"));
        var keep = new LocalRecordFile("focus", dest);
        keep.Read();
        keep.Write(new XElement("focus"));
        var previous = RecordBackup.Restore(dest, incoming);
        Is(
            File.Exists(previous)
                && RecordBackup.Read(previous).Items.Count == 2
                && File.Exists(Path.Combine(dest, "focus.xml"))
                && new DraftFile(note.Key, Path.Combine(dest, "drafts")).Body == note.Body,
            "restore preserves unrelated records and produces undo backup"
        );
        var rollback = new RecordSet();
        rollback.Items["phrases.xml"] = RecordBackup.Read(previous).Items["phrases.xml"];
        rollback.Items["drafts/" + note.Key + ".xml"] = null;
        RecordBackup.Save(rollback, Path.Combine(dest, "恢复事务.pending"), true);
        RecordBackup.Recover(dest);
        Is(
            !File.Exists(Path.Combine(dest, "drafts", note.Key + ".xml"))
                && new LocalRecordFile("phrases", dest).Read().Value == "previous",
            "crash recovery restores overwritten record and removes incomplete new file"
        );
        var tampered = Path.Combine(root, "tampered.sjbackup");
        File.Copy(zip, tampered);
        using (var z = ZipFile.Open(tampered, ZipArchiveMode.Update))
        {
            var e = z.GetEntry("phrases.xml");
            e.Delete();
            using (var w = new StreamWriter(z.CreateEntry("phrases.xml").Open()))
                w.Write("<phrases/>");
        }
        Reject(() => RecordBackup.Read(tampered), "reject changed backup content");
        using (var z = ZipFile.Open(tampered, ZipArchiveMode.Update))
        {
            z.CreateEntry("../outside.xml");
        }
        Reject(() => RecordBackup.Read(tampered), "reject unsafe extra archive entry");
    }
}
