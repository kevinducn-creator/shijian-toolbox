using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Shijian;

internal static partial class Verify
{
    static partial void MiscChecks()
    {
        PriceChecks();
        OtherChecks();
    }

    static partial void OtherChecks();

    static void PriceChecks()
    {
        var a = Shopping.Price(
            new Offer
            {
                Name = "A",
                Price = 30,
                Coupon = 5,
                Shipping = 2,
                Quantity = 2,
                Size = 500,
                Unit = "g",
            }
        );
        var b = Shopping.Price(
            new Offer
            {
                Name = "B",
                Price = 27,
                Quantity = 1,
                Size = 1,
                Unit = "kg",
            }
        );
        Is(
            a.Total == 27 && a.UnitPrice == 2.7m && a.UnitPrice == b.UnitPrice && a.Per == "100 g",
            "coupon, shipping, bundles and mass conversion"
        );
        Reject(
            () =>
                Shopping.Price(
                    new Offer
                    {
                        Name = "bad",
                        Price = 1,
                        Coupon = 3,
                        Quantity = 1,
                        Size = 1,
                        Unit = "g",
                    }
                ),
            "invalid discount rejected"
        );
    }

    static byte[] Fetch(string url, string method, byte[] payload, string name, out int status)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Method = method;
        req.Proxy = null;
        req.Timeout = 7000;
        req.ReadWriteTimeout = 7000;
        if (payload != null)
        {
            req.Headers.Add("X-File-Name", Uri.EscapeDataString(name));
            req.ContentLength = payload.Length;
            using (var stream = req.GetRequestStream())
                stream.Write(payload, 0, payload.Length);
        }
        try
        {
            using (var res = (HttpWebResponse)req.GetResponse())
            using (var stream = res.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                status = (int)res.StatusCode;
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }
        catch (WebException ex)
        {
            var res = ex.Response as HttpWebResponse;
            if (res == null)
                throw;
            using (res)
            {
                status = (int)res.StatusCode;
                return new byte[0];
            }
        }
    }

    static void TransferChecks()
    {
        var src = Path.Combine(root, "中文照片.txt");
        var bytes = Encoding.UTF8.GetBytes("本地文件传输");
        File.WriteAllBytes(src, bytes);
        var incoming = Path.Combine(root, "received");
        Directory.CreateDirectory(incoming);
        string expired;
        using (var share = new LocalTransfer(IPAddress.Loopback, new[] { src }, incoming, 1, 50000))
        {
            expired = share.Url;
            int status;
            var page = Encoding.UTF8.GetString(Fetch(share.Url, "GET", null, null, out status));
            Is(
                status == 200 && page.Contains("中文照片") && page.Contains("传给电脑"),
                "loopback transfer landing page"
            );
            var down = Fetch(share.Url + "f/0", "GET", null, null, out status);
            Is(status == 200 && down.SequenceEqual(bytes), "file download exact bytes");
            Fetch(share.Url + "receive", "POST", bytes, "手机备注.txt", out status);
            Is(
                status == 201 && File.ReadAllBytes(Path.Combine(incoming, "手机备注.txt")).SequenceEqual(bytes),
                "phone upload exact bytes"
            );
            Fetch(share.Url + "receive", "POST", bytes, "手机备注.txt", out status);
            Is(
                status == 201 && File.Exists(Path.Combine(incoming, "手机备注 (2).txt")),
                "duplicate upload keeps both files"
            );
            Fetch(share.Url + "receive", "POST", bytes, "..\\bad.txt", out status);
            Is(status == 400, "upload requires plain filename");
            Fetch(new Uri(share.Url).GetLeftPart(UriPartial.Authority) + "/", "GET", null, null, out status);
            Is(status == 404, "no public directory index");
        }
        Reject(
            () =>
            {
                int s;
                Fetch(expired, "GET", null, null, out s);
            },
            "stopping transfer closes listener"
        );
    }
}
