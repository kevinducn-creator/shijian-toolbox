using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Shijian
{
    internal enum InputKind
    {
        None,
        AnyFiles,
        File,
        Media,
        Video,
        Subtitle,
        Image,
        Images,
        ImagePair,
        Pdf,
        Pdfs,
        Tables,
        Receipts,
        Folder,
    }

    internal static class Drops
    {
        static readonly string[] VideoFormats = { ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".wmv" };
        static readonly string[] AudioFormats = { ".m4a", ".mp3", ".wav", ".wma", ".aac", ".flac" };

        public static bool Fits(InputKind type, string[] paths)
        {
            if (paths == null || paths.Length == 0 || type == InputKind.None)
                return false;
            if (type == InputKind.Folder)
                return paths.Length == 1 && Directory.Exists(paths[0]);
            if (type == InputKind.ImagePair && paths.Length > 2)
                return false;
            if ((type == InputKind.Image || type == InputKind.Pdf) && paths.Length != 1)
                return false;
            if (
                (
                    type == InputKind.File
                    || type == InputKind.Media
                    || type == InputKind.Video
                    || type == InputKind.Subtitle
                )
                && paths.Length != 1
            )
                return false;
            if (!paths.All(File.Exists))
                return false;
            Func<string, bool> pdf = p =>
                Path.GetExtension(p).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
            switch (type)
            {
                case InputKind.Media:
                case InputKind.Video:
                    return (
                        type == InputKind.Video ? VideoFormats : VideoFormats.Concat(AudioFormats)
                    ).Contains(Path.GetExtension(paths[0]), StringComparer.OrdinalIgnoreCase);
                case InputKind.Subtitle:
                    return new[] { ".srt", ".vtt" }.Contains(
                        Path.GetExtension(paths[0]),
                        StringComparer.OrdinalIgnoreCase
                    );
                case InputKind.ImagePair:
                case InputKind.Image:
                case InputKind.Images:
                    return paths.All(Pictures.Accepts);
                case InputKind.Pdf:
                case InputKind.Pdfs:
                    return paths.All(pdf);
                case InputKind.Tables:
                    return paths.All(Tabular.Accepts);
                case InputKind.Receipts:
                    return paths.All(p => pdf(p) || Pictures.Accepts(p));
                default:
                    return true;
            }
        }

        public static void Watch(Control surface, Func<string[], bool> fits, Action<string[]> receive)
        {
            surface.AllowDrop = true;
            surface.DragEnter += (s, e) =>
            {
                if (
                    e.Data.GetDataPresent(DataFormats.FileDrop)
                    && fits((string[])e.Data.GetData(DataFormats.FileDrop))
                )
                    e.Effect = DragDropEffects.Copy;
            };
            surface.DragDrop += (s, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (fits(files))
                    receive(files);
            };
        }
    }
}
