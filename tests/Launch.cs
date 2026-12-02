using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Shijian;

internal static partial class Verify
{
    static void LaunchChecks()
    {
        string id = @"Local\Shijian.Verify." + Guid.NewGuid().ToString("N"),
            first = Path.Combine(root, "paper 一.txt"),
            second = Path.Combine(root, "图 #1.png");
        File.WriteAllText(first, "x");
        File.WriteAllText(second, "x");
        var paths = LaunchFiles.Resolve(
            new[] { first, second, first, Path.Combine(root, "does-not-exist.txt") }
        );
        Is(paths.SequenceEqual(new[] { first, second }), "file launch keeps order and resolves actual inputs");
        using (var app = new LaunchFiles(id))
        using (var launcher = new LaunchFiles(id))
        {
            var receiving = Task.Run(() =>
            {
                if (!app.Ready.WaitOne(6000))
                    throw new TimeoutException();
                return app.Read();
            });
            launcher.Send(paths);
            Is(
                receiving.Result.SequenceEqual(paths),
                "running instance receives unicode paths and acknowledges sender"
            );
        }
        var lnk = Path.Combine(root, "快捷进入.lnk");
        ToolShortcut.Create(lnk, System.Windows.Forms.Application.ExecutablePath, "工作流水与周报");
        byte[] bytes = File.ReadAllBytes(lnk);
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        object link = null;
        try
        {
            link = shell
                .GetType()
                .InvokeMember(
                    "CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod,
                    null,
                    shell,
                    new object[] { lnk }
                );
            var arguments = (string)
                link.GetType()
                    .InvokeMember("Arguments", System.Reflection.BindingFlags.GetProperty, null, link, null);
            var target = (string)
                link.GetType()
                    .InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null);
            Is(
                bytes.Length > 76
                    && BitConverter.ToUInt32(bytes, 0) == 76
                    && arguments == "--tool \"工作流水与周报\""
                    && File.Exists(target),
                "valid Windows shell link with direct tool argument"
            );
        }
        finally
        {
            if (link != null)
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
        var media = Path.Combine(root, "testclip.MP4");
        File.WriteAllText(media, "x");
        Is(
            Drops.Fits(InputKind.Media, new[] { media })
                && Drops.Fits(InputKind.Video, new[] { media })
                && !Drops.Fits(InputKind.Subtitle, new[] { media }),
            "file chooser offers correct media tools"
        );
    }
}
