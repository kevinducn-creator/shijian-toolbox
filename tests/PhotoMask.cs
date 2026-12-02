using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using Shijian;

internal static partial class Verify
{
    static partial void EndChecks()
    {
        MaskChecks();
        AlbumChecks();
        PersonalChecks();
    }

    static partial void PersonalChecks();

    static void MaskChecks()
    {
        var k = MaskKinds.Phone | MaskKinds.Mail | MaskKinds.Identity | MaskKinds.IPv4;
        var sample =
            "【手机1】小甲在小甲公司，+86 138-1234-5678 与 13812345678；a+b@example.test，11010519900101001X；192.168.3.1，999.4.5.6。\r\n王[文]";
        var r = TextMask.Apply(sample, "小甲\n小甲公司\n王[文]", k, T);
        Is(
            r.Count == 8
                && r.Text
                    == "【手机1】【自定义1】在【自定义2】，【手机2】 与 【手机2】；【邮箱1】，【身份证1】；【IP1】，999.4.5.6。\r\n【自定义3】",
            "mask consistent identifiers, escaped literal rules and reserved tokens"
        );
        Is(
            TextMask.Apply("500138123456789 021-12345678 1.2.3.4", "", MaskKinds.Phone, T).Count == 0,
            "mask preserves unrelated numbers and disabled rules"
        );
        Reject(() => TextMask.Apply("x", new string('a', 201), k, T), "mask rejects overlong literal");
    }

    static void ExifJpeg(string path)
    {
        byte[] image;
        using (var bitmap = new Bitmap(80, 80))
        using (var ms = new MemoryStream())
        {
            bitmap.Save(ms, ImageFormat.Jpeg);
            image = ms.ToArray();
        }
        using (var buffer = new MemoryStream())
        using (var w = new BinaryWriter(buffer, Encoding.ASCII, true))
        {
            w.Write(Encoding.ASCII.GetBytes("Exif\0\0II"));
            w.Write((ushort)42);
            w.Write(8);
            w.Write((ushort)1);
            w.Write((ushort)0x8769);
            w.Write((ushort)4);
            w.Write(1);
            w.Write(26);
            w.Write(0);
            w.Write((ushort)1);
            w.Write((ushort)0x9003);
            w.Write((ushort)2);
            w.Write(20);
            w.Write(44);
            w.Write(0);
            w.Write(Encoding.ASCII.GetBytes("2021:09:14 23:45:01\0"));
            w.Flush();
            var segment = buffer.ToArray();
            using (var output = File.Create(path))
            {
                output.Write(image, 0, 2);
                output.WriteByte(255);
                output.WriteByte(225);
                output.WriteByte((byte)((segment.Length + 2) >> 8));
                output.WriteByte((byte)(segment.Length + 2));
                output.Write(segment, 0, segment.Length);
                output.Write(image, 2, image.Length - 2);
            }
        }
    }

    static void AlbumChecks()
    {
        var folder = Path.Combine(root, "archivealbum");
        var alt = Path.Combine(folder, "other");
        Directory.CreateDirectory(alt);
        var cam = Path.Combine(folder, "IMG_20260301.jpg");
        ExifJpeg(cam);
        var name = Path.Combine(folder, "截图_2024-02-29_晚.png");
        using (var b = new Bitmap(10, 10))
            b.Save(name, ImageFormat.Png);
        File.Copy(name, Path.Combine(alt, Path.GetFileName(name)));
        var unknown = Path.Combine(folder, "无日期.png");
        File.Copy(name, unknown);
        var plan = PhotoArchive.Scan(folder, true, false, true, T, Progress).GetAwaiter().GetResult();
        var camera = plan.Items.Single(i => i.Source == cam);
        Is(
            camera.Method == "拍摄日期" && camera.Target == @"2021\09\14\IMG_20260301.jpg",
            "EXIF original timestamp beats date in filename"
        );
        Is(
            plan.Items.Count == 4
                && plan.Items.Count(i => i.Method == "文件名") == 2
                && plan.Items.Select(i => i.Target).Distinct().Count() == 4
                && plan.Items.Any(i => i.Target.StartsWith("日期未知")),
            "photo fallback, filename collisions, undated folder"
        );
        Is(
            PhotoArchive.FromName("IMG_20231231123456.jpg").Value.Day == 31
                && !PhotoArchive.FromName("IMG_20250230.jpg").HasValue,
            "camera filename with time and invalid calendar date"
        );
        var changed = plan.Items.First(i => i.Source == name);
        File.SetLastWriteTimeUtc(changed.Source, DateTime.UtcNow.AddDays(-2));
        var output = PhotoArchive.Export(plan, root, T, Progress);
        Is(
            output.Count == 3
                && output.Issues.Count == 1
                && File.Exists(Path.Combine(output.Folder, "归档清单.csv"))
                && File.ReadAllBytes(cam)
                    .SequenceEqual(File.ReadAllBytes(Path.Combine(output.Folder, camera.Target))),
            "archive copies untouched bytes, manifest and stale-preview detection"
        );
        Reject(() => PhotoArchive.Export(plan, folder, T, Progress), "prevent recursive album output");
    }
}
