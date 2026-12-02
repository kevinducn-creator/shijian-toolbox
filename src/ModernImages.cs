using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace Shijian
{
    internal static class ModernImages
    {
        public static async Task<Bitmap> Load(string path)
        {
            var file = await StorageFile
                .GetFileFromPathAsync(Path.GetFullPath(path))
                .ResultAsync(CancellationToken.None);
            using (var stream = await file.OpenReadAsync().ResultAsync(CancellationToken.None))
            {
                var decoder = await BitmapDecoder.CreateAsync(stream).ResultAsync(CancellationToken.None);
                int w = checked((int)decoder.OrientedPixelWidth),
                    h = checked((int)decoder.OrientedPixelHeight);
                Pictures.CheckSize(w, h);
                var pixels = await decoder
                    .GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Premultiplied,
                        new BitmapTransform(),
                        ExifOrientationMode.RespectExifOrientation,
                        ColorManagementMode.ColorManageToSRgb
                    )
                    .ResultAsync(CancellationToken.None);
                byte[] raw = pixels.DetachPixelData();
                if (raw.Length != checked(w * h * 4))
                    throw new InvalidDataException("图像像素长度不符。");
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                try
                {
                    var data = bmp.LockBits(
                        new Rectangle(0, 0, w, h),
                        ImageLockMode.WriteOnly,
                        PixelFormat.Format32bppPArgb
                    );
                    try
                    {
                        Marshal.Copy(raw, 0, data.Scan0, raw.Length);
                    }
                    finally
                    {
                        bmp.UnlockBits(data);
                    }
                    return bmp;
                }
                catch
                {
                    bmp.Dispose();
                    throw;
                }
            }
        }
    }
}
