using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Shijian
{
    internal class ShareFile
    {
        public string Path,
            Name;
        public long Length;
    }

    internal sealed class LocalTransfer : IDisposable
    {
        readonly TcpListener listener;
        readonly List<ShareFile> files;
        readonly string receive;
        readonly string token;
        readonly long perFile;
        readonly object sync = new object();
        readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
        readonly ManualResetEventSlim idle = new ManualResetEventSlim(true);
        readonly System.Threading.Timer expiry;
        volatile bool stopped;
        long reserved;
        int receiving,
            received,
            downloads;
        public string Url { get; private set; }
        public DateTime EndUtc { get; private set; }
        public int Received
        {
            get { return Volatile.Read(ref received); }
        }
        public int Downloads
        {
            get { return Volatile.Read(ref downloads); }
        }

        public LocalTransfer(IPAddress ip, string[] paths, string uploadDir, int minutes, long maxBytes)
        {
            if (minutes < 1 || minutes > 120 || maxBytes < 1 || maxBytes > 2147483648L)
                throw new ArgumentOutOfRangeException("minutes");
            if (paths.Length > 64)
                throw new ArgumentException("每次最多分享 64 个文件。");
            files = paths
                .Select(p =>
                {
                    var f = new FileInfo(p);
                    if (!f.Exists)
                        throw new FileNotFoundException(p);
                    return new ShareFile
                    {
                        Path = f.FullName,
                        Name = f.Name,
                        Length = f.Length,
                    };
                })
                .ToList();
            if (files.Count == 0 && uploadDir == null)
                throw new ArgumentException("请先添加待发送文件，或开启接收。");
            if (uploadDir != null && !Directory.Exists(uploadDir))
                throw new DirectoryNotFoundException(uploadDir);
            receive = uploadDir;
            perFile = maxBytes;
            var bytes = new byte[24];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            token = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            listener = new TcpListener(ip, 0);
            listener.Start(8);
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Url = "http://" + ip + ":" + port + "/" + token + "/";
            EndUtc = DateTime.UtcNow.AddMinutes(minutes);
            expiry = new System.Threading.Timer(
                s => Stop(),
                null,
                TimeSpan.FromMinutes(minutes),
                Timeout.InfiniteTimeSpan
            );
            Task.Run((Action)Accept);
        }

        void Accept()
        {
            while (!stopped)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    return;
                }
                catch (InvalidOperationException)
                {
                    return;
                }
                lock (sync)
                {
                    if (stopped || clients.Count >= 6)
                    {
                        client.Close();
                        continue;
                    }
                    clients.Add(client);
                    idle.Reset();
                }
                ThreadPool.QueueUserWorkItem(s => Serve(client));
            }
        }

        static void Write(Stream s, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            s.Write(bytes, 0, bytes.Length);
        }

        static void Header(Stream s, string status, string type, long length, string extra = "")
        {
            Write(
                s,
                "HTTP/1.1 "
                    + status
                    + "\r\nConnection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nContent-Type: "
                    + type
                    + "\r\nContent-Length: "
                    + length
                    + "\r\n"
                    + extra
                    + "\r\n"
            );
        }

        static void Message(Stream s, string status, string text, bool head = false)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            Header(s, status, "text/plain; charset=utf-8", bytes.Length);
            if (!head)
                s.Write(bytes, 0, bytes.Length);
        }

        static string ReadLine(Stream input, ref int remaining)
        {
            var line = new StringBuilder();
            while (remaining-- > 0)
            {
                int c = input.ReadByte();
                if (c < 0)
                    throw new EndOfStreamException();
                if (c == '\n')
                    return line.ToString().TrimEnd('\r');
                if (c < 32 && c != '\r' && c != '\t')
                    throw new InvalidDataException();
                line.Append((char)c);
            }
            throw new InvalidDataException("请求头过长");
        }

        void Serve(TcpClient client)
        {
            try
            {
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 20000;
                using (var stream = client.GetStream())
                using (var input = new BufferedStream(stream, 8192))
                {
                    int remaining = 16384;
                    string[] first = ReadLine(input, ref remaining).Split(' ');
                    if (first.Length != 3)
                    {
                        Message(stream, "400 Bad Request", "请求格式无效");
                        return;
                    }
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    string line;
                    while ((line = ReadLine(input, ref remaining)).Length > 0)
                    {
                        int sep = line.IndexOf(':');
                        if (sep <= 0)
                            throw new InvalidDataException();
                        string key = line.Substring(0, sep).Trim();
                        if (headers.ContainsKey(key))
                            throw new InvalidDataException();
                        headers[key] = line.Substring(sep + 1).Trim();
                    }
                    string prefix = "/" + token + "/";
                    bool head = first[0] == "HEAD";
                    if (
                        !first[1].StartsWith(prefix, StringComparison.Ordinal)
                        || stopped
                        || DateTime.UtcNow >= EndUtc
                    )
                    {
                        Message(stream, "404 Not Found", "分享已结束或链接无效", head);
                        return;
                    }
                    string route = first[1].Substring(prefix.Length);
                    if (first[0] == "POST" && route == "receive" && receive != null)
                    {
                        Upload(stream, input, headers);
                        return;
                    }
                    if (!head && first[0] != "GET")
                    {
                        Message(stream, "405 Method Not Allowed", "此操作未开启");
                        return;
                    }
                    if (route == "")
                    {
                        var page = Encoding.UTF8.GetBytes(Home());
                        Header(stream, "200 OK", "text/html; charset=utf-8", page.Length);
                        if (!head)
                            stream.Write(page, 0, page.Length);
                        return;
                    }
                    int index;
                    if (
                        !route.StartsWith("f/", StringComparison.Ordinal)
                        || !Int32.TryParse(route.Substring(2), out index)
                        || index < 0
                        || index >= files.Count
                    )
                    {
                        Message(stream, "404 Not Found", "文件不存在", head);
                        return;
                    }
                    var info = files[index];
                    if (!File.Exists(info.Path))
                    {
                        Message(stream, "404 Not Found", "文件已移走", head);
                        return;
                    }
                    using (var src = new FileStream(info.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        Header(
                            stream,
                            "200 OK",
                            "application/octet-stream",
                            src.Length,
                            "Content-Disposition: attachment; filename=\"download\"; filename*=UTF-8''"
                                + Uri.EscapeDataString(info.Name)
                                + "\r\n"
                        );
                        if (!head)
                        {
                            src.CopyTo(stream, 131072);
                            Interlocked.Increment(ref downloads);
                        }
                    }
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidDataException) { }
            catch (FormatException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            finally
            {
                client.Close();
                lock (sync)
                {
                    clients.Remove(client);
                    if (clients.Count == 0)
                        idle.Set();
                }
            }
        }

        void Upload(Stream output, Stream input, Dictionary<string, string> headers)
        {
            string raw,
                size;
            long length;
            if (
                !headers.TryGetValue("Content-Length", out size)
                || !Int64.TryParse(size, out length)
                || length < 0
                || headers.ContainsKey("Transfer-Encoding")
            )
            {
                Message(output, "411 Length Required", "请选择可读取大小的文件");
                return;
            }
            if (length > perFile)
            {
                Message(output, "413 Content Too Large", "文件超过单份上限");
                return;
            }
            if (!headers.TryGetValue("X-File-Name", out raw))
            {
                Message(output, "400 Bad Request", "缺少文件名");
                return;
            }
            string name = Uri.UnescapeDataString(raw);
            if (!Naming.SafeName(name) || name.Length > 160)
            {
                Message(output, "400 Bad Request", "请缩短文件名并移除特殊字符");
                return;
            }
            lock (sync)
            {
                if (reserved + length > 2147483648L || received + receiving >= 100)
                {
                    Message(output, "413 Content Too Large", "本次接收已达上限");
                    return;
                }
                reserved += length;
                receiving++;
            }
            string temp = Path.Combine(receive, ".sj-" + Guid.NewGuid().ToString("N") + ".partial");
            bool saved = false;
            try
            {
                if (
                    headers.ContainsKey("Expect")
                    && headers["Expect"].Equals("100-continue", StringComparison.OrdinalIgnoreCase)
                )
                    Write(output, "HTTP/1.1 100 Continue\r\n\r\n");
                using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buf = new byte[131072];
                    long left = length;
                    while (left > 0)
                    {
                        if (stopped)
                            throw new IOException();
                        int n = input.Read(buf, 0, (int)Math.Min(left, buf.Length));
                        if (n == 0)
                            throw new EndOfStreamException();
                        target.Write(buf, 0, n);
                        left -= n;
                    }
                }
                string actual = name;
                lock (sync)
                {
                    if (stopped)
                        throw new IOException();
                    int n = 1;
                    for (; ; )
                    {
                        string path = Path.Combine(receive, actual);
                        if (!File.Exists(path) && !Directory.Exists(path))
                        {
                            try
                            {
                                File.Move(temp, path);
                                break;
                            }
                            catch (IOException)
                            {
                                if (!File.Exists(path))
                                    throw;
                            }
                        }
                        actual =
                            Path.GetFileNameWithoutExtension(name)
                            + " ("
                            + (++n)
                            + ")"
                            + Path.GetExtension(name);
                    }
                    saved = true;
                    received++;
                }
                Message(output, "201 Created", "已保存 " + actual);
            }
            finally
            {
                lock (sync)
                {
                    receiving--;
                    if (!saved)
                        reserved -= length;
                }
                if (!saved && File.Exists(temp))
                    File.Delete(temp);
            }
        }

        string Home()
        {
            var list = new StringBuilder();
            if (files.Count > 0)
            {
                list.Append("<section><h2>从电脑下载</h2><ul>");
                for (int i = 0; i < files.Count; i++)
                    list.Append("<li><a download href=\"f/")
                        .Append(i)
                        .Append("\"><strong>")
                        .Append(WebUtility.HtmlEncode(files[i].Name))
                        .Append("</strong><small>")
                        .Append(Files.Size(files[i].Length))
                        .Append("</small></a></li>");
                list.Append("</ul></section>");
            }
            string upload =
                receive == null
                    ? ""
                    : @"<section><h2>传给电脑</h2><small>单个文件上限 "
                        + Files.Size(perFile)
                        + @"，本次最多 2 GB。</small><p><input type='file' id='file' multiple></p><button id='send'>发送所选文件</button><p id='status' role='status'></p><progress id='progress' max='100' value='0' hidden></progress></section>
<script>
const button=document.querySelector('#send'),field=document.querySelector('#file'),statusEl=document.querySelector('#status'),progress=document.querySelector('#progress');
button.onclick=async()=>{const chosen=Array.from(field.files);if(!chosen.length){statusEl.textContent='请先选择文件';return;}button.disabled=true;progress.hidden=false;let done=0;
try{for(const f of chosen){statusEl.textContent='正在发送 '+f.name+' ('+(done+1)+'/'+chosen.length+')';await new Promise((resolve,reject)=>{const req=new XMLHttpRequest();req.open('POST','receive');
req.setRequestHeader('X-File-Name',encodeURIComponent(f.name));req.upload.onprogress=e=>{if(e.lengthComputable)progress.value=e.loaded*100/e.total;};
req.onload=()=>req.status===201?resolve():reject(new Error(req.responseText||'分享已结束'));req.onerror=()=>reject(new Error('连接中断'));req.send(f);});done++;}statusEl.textContent='已发送 '+done+' 个文件';field.value='';}
catch(err){statusEl.textContent='已发送 '+done+' 个。'+err.message;}finally{button.disabled=false;progress.hidden=true;}};
</script>";
            using (
                var reader = new StreamReader(
                    Assembly.GetExecutingAssembly().GetManifestResourceStream("phone.html")
                )
            )
            {
                return reader
                    .ReadToEnd()
                    .Replace("{{expiry}}", EndUtc.ToLocalTime().ToString("HH:mm"))
                    .Replace("{{upload}}", upload)
                    .Replace("{{downloads}}", list.ToString());
            }
        }

        public void Stop()
        {
            lock (sync)
            {
                if (stopped)
                    return;
                stopped = true;
                listener.Stop();
                foreach (var client in clients.ToArray())
                    client.Close();
            }
            expiry.Dispose();
        }

        public void Dispose()
        {
            Stop();
            idle.Wait(2000);
        }
    }

    internal class TransferPage : Page
    {
        public override void ReceiveFiles(string[] files)
        {
            if (server == null)
                queue.Append(files);
            else
                State.Text = "请先停止本次分享，再修改文件队列";
        }

        readonly FileQueue queue;
        readonly ComboBox address;
        readonly NumericUpDown minutes;
        readonly CheckBox allowUpload;
        readonly Button start,
            stop,
            copy,
            open;
        readonly PictureBox qr;
        readonly TextBox link;
        readonly System.Windows.Forms.Timer timer;
        LocalTransfer server;
        string receivePath;

        public TransferPage()
            : base(
                "面对面传文件",
                "让手机与电脑连同一可信 Wi-Fi，再扫码传文件。限时 HTTP 链接持有者可访问该次分享，点击停止即可收回。"
            )
        {
            queue = new FileQueue("所有文件|*.*", p => true);
            Add(queue, 34);
            address = UI.Combo();
            address.Width = 160;
            minutes = UI.Number(1, 120, 15, 55);
            allowUpload = new CheckBox
            {
                Text = "也接收手机文件",
                AutoSize = true,
                Margin = new Padding(0, 8, 8, 0),
            };
            Add(UI.Bar(UI.Label("本机地址"), address, UI.Label("有效分钟"), minutes, allowUpload));
            start = UI.Button("开始本次分享", Start, true);
            stop = UI.Button("停止分享", Stop);
            copy = UI.Button("复制链接", () => Copy(link.Text));
            open = UI.Button("打开接收目录", () => UI.OpenFolder(receivePath));
            open.Enabled = false;
            Add(UI.Bar(start, stop, copy, open));
            link = new TextBox
            {
                ReadOnly = true,
                Dock = DockStyle.Fill,
                BackColor = Color.White,
            };
            Add(link);
            qr = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.White,
            };
            Add(qr, 66);
            LoadAddresses();
            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += (s, e) =>
            {
                if (server == null)
                    return;
                if (DateTime.UtcNow >= server.EndUtc)
                {
                    Stop();
                    State.Text = "链接已到期";
                    return;
                }
                State.Text =
                    "进行中   ·   已发送 "
                    + server.Downloads
                    + " 次，已接收 "
                    + server.Received
                    + " 个   ·   "
                    + server.EndUtc.ToLocalTime().ToString("HH:mm")
                    + " 截止";
            };
            Toggle(false);
            Disposed += (s, e) =>
            {
                timer.Dispose();
                if (server != null)
                    server.Dispose();
                if (qr.Image != null)
                    qr.Image.Dispose();
            };
        }

        void LoadAddresses()
        {
            address.Items.Clear();
            foreach (
                var ip in NetworkInterface
                    .GetAllNetworkInterfaces()
                    .Where(n =>
                        n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    )
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Select(a => a.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                    .Distinct()
            )
                address.Items.Add(ip.ToString());
            if (address.Items.Count > 0)
                address.SelectedIndex = 0;
        }

        void Toggle(bool live)
        {
            start.Enabled = address.Enabled = minutes.Enabled = allowUpload.Enabled = queue.Enabled = !live;
            stop.Enabled = copy.Enabled = live;
        }

        void Start()
        {
            if (server != null)
                return;
            if (address.SelectedIndex < 0)
            {
                LoadAddresses();
                if (address.SelectedIndex < 0)
                {
                    State.Text = "未找到局域网 IPv4 地址，请先连接 Wi-Fi 或有线网络";
                    return;
                }
            }
            var paths = queue.Paths;
            if (paths.Length == 0 && !allowUpload.Checked)
            {
                State.Text = "请先添加文件，或勾选接收手机文件";
                return;
            }
            string dest = null;
            if (allowUpload.Checked)
            {
                var parent = UI.PickFolder("选择手机文件的接收位置，将创建新目录");
                if (parent == null)
                    return;
                dest = Files.BatchFolder(parent, "手机接收");
            }
            server = new LocalTransfer(
                IPAddress.Parse(address.Text),
                paths,
                dest,
                (int)minutes.Value,
                512 * 1048576L
            );
            try
            {
                qr.Image = Codes.Make(server.Url);
                link.Text = server.Url;
                receivePath = dest;
                open.Enabled = dest != null;
                Toggle(true);
                timer.Start();
                State.Text = "请使用同一网络的手机扫码";
            }
            catch
            {
                Stop();
                throw;
            }
        }

        void Stop()
        {
            if (server == null)
                return;
            timer.Stop();
            int sent = server.Downloads,
                got = server.Received;
            server.Dispose();
            server = null;
            link.Clear();
            var image = qr.Image;
            qr.Image = null;
            if (image != null)
                image.Dispose();
            Toggle(false);
            State.Text = "分享已停止   ·   发送 " + sent + " 次，接收 " + got + " 个";
        }

        public override string LiveStatus
        {
            get { return server != null ? "局域网分享中" : base.LiveStatus; }
        }

        public override bool CanClose()
        {
            return server == null
                || MessageBox.Show(
                    "退出后当前分享会立即停止，仍要退出吗？",
                    "面对面传文件",
                    MessageBoxButtons.YesNo
                ) == DialogResult.Yes;
        }
    }
}
