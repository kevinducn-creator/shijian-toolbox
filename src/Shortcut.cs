using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Shijian
{
    internal static class ToolShortcut
    {
        // WSH creates standard Explorer shortcuts without involving a command shell.
        static object Member(object target, string name, BindingFlags action, params object[] args)
        {
            return target.GetType().InvokeMember(name, action, null, target, args);
        }

        public static void Create(string path, string executable, string tool)
        {
            if (!String.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase))
                throw new IOException("快捷方式请使用 .lnk 扩展名。");
            if (String.IsNullOrWhiteSpace(tool) || tool.Contains("\""))
                throw new ArgumentException("工具名称无效。");
            string temp = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(path)),
                ".sj-" + Guid.NewGuid().ToString("N") + ".lnk"
            );
            object shell = null,
                link = null;
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell", true);
                shell = Activator.CreateInstance(type);
                link = Member(shell, "CreateShortcut", BindingFlags.InvokeMethod, temp);
                Member(link, "TargetPath", BindingFlags.SetProperty, Path.GetFullPath(executable));
                Member(link, "Arguments", BindingFlags.SetProperty, "--tool \"" + tool + "\"");
                Member(
                    link,
                    "WorkingDirectory",
                    BindingFlags.SetProperty,
                    Path.GetDirectoryName(Path.GetFullPath(executable))
                );
                Member(link, "Description", BindingFlags.SetProperty, "拾简工具箱 · " + tool);
                Member(link, "Save", BindingFlags.InvokeMethod);
                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
            }
            finally
            {
                if (link != null)
                    Marshal.FinalReleaseComObject(link);
                if (shell != null)
                    Marshal.FinalReleaseComObject(shell);
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }

        public static void Choose(IWin32Window owner, string name)
        {
            using (
                var dialog = new SaveFileDialog
                {
                    Title = "保存工具快捷方式",
                    FileName = name + ".lnk",
                    DefaultExt = "lnk",
                    Filter = "Windows 快捷方式|*.lnk",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    AddExtension = true,
                    DereferenceLinks = false,
                    OverwritePrompt = true,
                }
            )
            {
                if (dialog.ShowDialog(owner) == DialogResult.OK)
                    Create(dialog.FileName, Application.ExecutablePath, name);
            }
        }
    }
}
