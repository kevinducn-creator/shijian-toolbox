using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ZXing;
using ZXing.QrCode;

namespace Shijian
{
    internal static class Bundled
    {
        static readonly System.Collections.Generic.Dictionary<string, Assembly> loaded =
            new System.Collections.Generic.Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        public static void Install()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var simple = new AssemblyName(e.Name).Name;
                lock (loaded)
                {
                    Assembly cached;
                    if (loaded.TryGetValue(simple, out cached))
                        return cached;
                    using (var src = Assembly.GetExecutingAssembly().GetManifestResourceStream(simple + ".dll"))
                    using (var mem = new MemoryStream())
                    {
                        if (src == null)
                            return null;
                        src.CopyTo(mem);
                        return loaded[simple] = Assembly.Load(mem.ToArray());
                    }
                }
            };
        }
    }

    internal static class Codes
    {
        public static Bitmap Make(string s)
        {
            if (String.IsNullOrWhiteSpace(s))
                throw new ArgumentException("请输入需要编码的文字或链接。");
            if (Encoding.UTF8.GetByteCount(s) > 2200)
                throw new ArgumentException("内容超过 2200 个 UTF-8 字节，请缩短后重试。");
            var writer = new BarcodeWriter
            {
                Format = BarcodeFormat.QR_CODE,
                Options = new QrCodeEncodingOptions
                {
                    Width = 600,
                    Height = 600,
                    Margin = 4,
                    CharacterSet = "UTF-8",
                    ErrorCorrection = ZXing.QrCode.Internal.ErrorCorrectionLevel.M,
                },
            };
            return writer.Write(s);
        }

        static string EscapeWifi(string s)
        {
            return s.Replace("\\", "\\\\")
                .Replace(";", "\\;")
                .Replace(",", "\\,")
                .Replace(":", "\\:")
                .Replace("\"", "\\\"");
        }

        public static string Wifi(string name, string pass, bool noPassword, bool hidden)
        {
            if (String.IsNullOrWhiteSpace(name))
                throw new ArgumentException("请填写无线网络名称。");
            if (!noPassword && String.IsNullOrEmpty(pass))
                throw new ArgumentException("请填写网络密码，或选择开放网络。");
            return "WIFI:T:"
                + (noPassword ? "nopass" : "WPA")
                + ";S:"
                + EscapeWifi(name)
                + ";"
                + (noPassword ? "" : "P:" + EscapeWifi(pass) + ";")
                + (hidden ? "H:true;" : "")
                + ";";
        }

        public static string Read(Bitmap bmp)
        {
            var reader = new BarcodeReader
            {
                AutoRotate = true,
                Options = new ZXing.Common.DecodingOptions { TryHarder = true, TryInverted = true },
            };
            var res = reader.Decode(bmp);
            if (res == null)
                throw new ArgumentException("未读到二维码或条码。请保留整圈白边，或拖入更清晰的原图。");
            return res.Text;
        }
    }

    internal class CodePage : Page
    {
        readonly TextBox text,
            name,
            password;
        readonly PictureBox preview;
        readonly ComboBox mode,
            security;
        readonly CheckBox hidden;
        readonly FlowLayoutPanel wifi;
        readonly Button save,
            copyImage,
            copyText;
        Bitmap code;

        public CodePage()
            : base(
                "二维码互传",
                "用手机扫码带走一段文字、网址或 Wi-Fi 配置。也可以打开或粘贴图片，读出里面的码。"
            )
        {
            mode = UI.Combo("文字 / 链接", "Wi-Fi 网络");
            Add(
                UI.Bar(
                    mode,
                    UI.Button(
                        "从图片读码",
                        async () =>
                        {
                            var f = UI.PickFiles(Pictures.Filter, false);
                            if (f.Length > 0)
                                await Decode(f[0], false);
                        }
                    ),
                    UI.Button("从剪贴板读码", async () => await Decode(null, true))
                )
            );
            text = UI.Editor();
            Add(text, 30);
            name = new TextBox { Width = 150 };
            password = new TextBox { Width = 140, UseSystemPasswordChar = true };
            security = UI.Combo("WPA / WPA2", "开放网络");
            security.Width = 110;
            hidden = new CheckBox
            {
                Text = "隐藏网络",
                AutoSize = true,
                Margin = new Padding(0, 6, 4, 3),
            };
            wifi = UI.Bar(UI.Label("网络名"), name, UI.Label("密码"), password, security, hidden);
            wifi.Visible = false;
            Add(wifi);
            save = UI.Button(
                "保存 PNG",
                () =>
                {
                    if (code == null)
                        return;
                    var p = UI.SaveAs("二维码.png", "PNG 图片|*.png");
                    if (p != null)
                    {
                        Files.Atomic(p, s => code.Save(s, ImageFormat.Png), true);
                        State.Text = "已保存   ·   " + p;
                    }
                }
            );
            copyImage = UI.Button(
                "复制码图",
                () =>
                {
                    if (code != null)
                    {
                        Clipboard.SetImage(code);
                        State.Text = "已复制二维码图片";
                    }
                }
            );
            Add(
                UI.Bar(
                    UI.Button("生成二维码", Generate, true),
                    save,
                    copyImage,
                    copyText = UI.Button("复制文字", () => Copy(text.Text))
                )
            );
            preview = new PictureBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                SizeMode = PictureBoxSizeMode.Zoom,
                AllowDrop = true,
            };
            Add(preview, 70);
            preview.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = DragDropEffects.Copy;
            };
            preview.DragDrop += async (s, e) =>
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files.Length > 0)
                    await Decode(files[0], false);
            };
            mode.SelectedIndexChanged += (s, e) =>
            {
                bool editingWifi = mode.SelectedIndex == 1;
                wifi.Visible = editingWifi;
                text.Visible = copyText.Visible = !editingWifi;
                SetRowShare(text, editingWifi ? 0 : 30);

                Reset();
            };
            security.SelectedIndexChanged += (s, e) =>
            {
                password.Enabled = security.SelectedIndex == 0;
                Reset();
            };
            text.TextChanged += (s, e) => Reset();
            name.TextChanged += (s, e) => Reset();
            password.TextChanged += (s, e) => Reset();
            hidden.CheckedChanged += (s, e) => Reset();
            Reset();
            Disposed += (s, e) =>
            {
                if (code != null)
                    code.Dispose();
            };
        }

        void Reset()
        {
            preview.Image = null;
            if (code != null)
            {
                code.Dispose();
                code = null;
            }
            save.Enabled = copyImage.Enabled = false;
            State.Text = "就绪";
        }

        void Generate()
        {
            var payload =
                mode.SelectedIndex == 0
                    ? text.Text
                    : Codes.Wifi(name.Text, password.Text, security.SelectedIndex == 1, hidden.Checked);
            var bitmap = Codes.Make(payload);
            Reset();
            code = bitmap;
            preview.Image = code;
            save.Enabled = copyImage.Enabled = true;
            State.Text =
                mode.SelectedIndex == 1 ? "已生成入网码，持有码图的人可以读取网络配置" : "已生成，可用手机扫码";
        }

        async Task Decode(string file, bool paste)
        {
            if (paste && !Clipboard.ContainsImage())
            {
                State.Text = "剪贴板中没有图片";
                return;
            }
            using (var clip = paste ? Clipboard.GetImage() : null)
            {
                await Run(
                    async (t, p) =>
                    {
                        var decoded = await Task.Run(
                            () =>
                            {
                                using (var source = paste ? new Bitmap(clip) : Pictures.Load(file))
                                using (var bmp = new Bitmap(source))
                                {
                                    Pictures.CheckSize(bmp.Width, bmp.Height);
                                    return Codes.Read(bmp);
                                }
                            },
                            t
                        );
                        t.ThrowIfCancellationRequested();
                        mode.SelectedIndex = 0;
                        Reset();
                        text.Text = decoded;
                        return "已读出内容，可以复制文字或重新生成二维码";
                    }
                );
            }
        }
    }
}
