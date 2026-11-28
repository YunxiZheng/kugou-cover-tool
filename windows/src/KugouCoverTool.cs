using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// 酷狗封面提取工具 —— 原生 WinForms 单文件程序
// 编译：csc /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll KugouCoverTool.cs
//
// 命令行开关（仅用于自动化测试，正常双击使用不涉及）：
//   --server-only <port>                   只启动手机访问服务
//   --selftest <链接> <目录> <日志> [基址]  无界面跑一次提取
//   --shot <png> / --shotdemo <png>        把界面渲染成图片

namespace KugouCoverTool
{
    // ================================================================
    //  核心逻辑
    // ================================================================
    public class CoverResult
    {
        public string Song, Artist, Name, Chain, SavedDir;
        public int Duration;
        public byte[] BigBuf, SmallBuf;
        public int BigW, BigH, SmallW, SmallH;
        public int BigRequested;
        public bool BigDegraded;
        public string Error;
        public bool Ok { get { return Error == null; } }
    }

    public static class Core
    {
        public const string MobileUA =
            "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 " +
            "(KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1";

        public static readonly int[] BigSizes = { 4096, 3000, 2000 };
        public const int SmallSize = 1000;

        // 正常使用固定为酷狗；自动化测试时可指向本地 mock 服务器
        public static string BaseUrl = "https://m.kugou.com";

        static Core()
        {
            try
            {
                ServicePointManager.SecurityProtocol =
                    SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
                ServicePointManager.DefaultConnectionLimit = 8;
            }
            catch { }
        }

        // ---------- 链接解析 ----------
        public static string ExtractChain(string input)
        {
            if (string.IsNullOrEmpty(input)) return null;
            Match m = Regex.Match(input, @"chain=([A-Za-z0-9]+)");
            if (m.Success) return m.Groups[1].Value;
            string t = input.Trim();
            if (Regex.IsMatch(t, @"^[A-Za-z0-9]{8,24}$")) return t;
            return null;
        }

        public static string SafeName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("*", "＊");
            char[] bad = { '\\', '/', ':', '?', '"', '<', '>', '|' };
            foreach (char c in bad) s = s.Replace(c, '_');
            s = Regex.Replace(s, @"\s+", " ").Trim();
            if (s.Length > 90) s = s.Substring(0, 90);
            return s;
        }

        static string Unescape(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            try
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < s.Length; i++)
                {
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        char n = s[i + 1];
                        if (n == 'u' && i + 5 < s.Length)
                        {
                            int code;
                            if (int.TryParse(s.Substring(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            {
                                sb.Append((char)code);
                                i += 5;
                                continue;
                            }
                        }
                        if (n == '/') { sb.Append('/'); i++; continue; }
                    }
                    sb.Append(s[i]);
                }
                return sb.ToString();
            }
            catch { return s; }
        }

        static string Pick(string text, string[] patterns)
        {
            foreach (string p in patterns)
            {
                Match m = Regex.Match(text, p);
                if (m.Success && m.Groups[1].Value.Length > 0) return m.Groups[1].Value.Trim();
            }
            return null;
        }

        // ---------- 网络 ----------
        public static string FetchText(string url, int attempts = 3)
        {
            Exception last = null;
            for (int i = 1; i <= attempts; i++)
            {
                foreach (bool direct in new bool[] { true, false })
                {
                    try
                    {
                        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                        req.UserAgent = MobileUA;
                        req.Accept = "text/html,application/xhtml+xml";
                        req.Timeout = 20000;
                        req.ReadWriteTimeout = 20000;
                        req.KeepAlive = false;
                        req.AllowAutoRedirect = true;
                        req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                        if (direct) req.Proxy = null;
                        using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                        using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                            return sr.ReadToEnd();
                    }
                    catch (Exception e) { last = e; }
                }
                if (i < attempts) Thread.Sleep(700 * i);
            }
            throw new Exception("打开酷狗分享页失败：" + (last == null ? "未知错误" : last.Message));
        }

        static byte[] FetchImage(string url, int attempts = 5)
        {
            Exception last = null;
            for (int i = 1; i <= attempts; i++)
            {
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.UserAgent = "Mozilla/5.0";
                    req.Timeout = 30000;
                    req.ReadWriteTimeout = 30000;
                    req.KeepAlive = false;
                    req.Proxy = null;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (MemoryStream ms = new MemoryStream())
                    {
                        resp.GetResponseStream().CopyTo(ms);
                        byte[] buf = ms.ToArray();
                        if (buf.Length < 2048 || buf[0] != 0xFF || buf[1] != 0xD8)
                            throw new Exception("返回的不是有效图片（" + buf.Length + " 字节）");
                        return buf;
                    }
                }
                catch (Exception e)
                {
                    last = e;
                    if (i < attempts) Thread.Sleep(1000 * i);
                }
            }
            throw last ?? new Exception("下载失败");
        }

        // ---------- JPEG 尺寸 ----------
        public static bool JpegSize(byte[] b, out int w, out int h)
        {
            w = h = 0;
            if (b == null || b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return false;
            int i = 2;
            while (i < b.Length - 9)
            {
                if (b[i] != 0xFF) { i++; continue; }
                byte mk = b[i + 1];
                if (mk == 0xD8 || mk == 0x01 || (mk >= 0xD0 && mk <= 0xD7)) { i += 2; continue; }
                int len = (b[i + 2] << 8) | b[i + 3];
                if (mk >= 0xC0 && mk <= 0xCF && mk != 0xC4 && mk != 0xC8 && mk != 0xCC)
                {
                    h = (b[i + 5] << 8) | b[i + 6];
                    w = (b[i + 7] << 8) | b[i + 8];
                    return w > 0 && h > 0;
                }
                if (len <= 0) break;
                i += 2 + len;
            }
            return false;
        }

        // ---------- 主流程 ----------
        public static CoverResult Extract(string input, bool wantBig, bool wantSmall, string saveDir)
        {
            CoverResult r = new CoverResult();
            try
            {
                string chain = ExtractChain(input);
                if (chain == null)
                {
                    r.Error = "没有识别到链接里的 chain 参数。\n请粘贴形如 https://m.kugou.com/share/song.html?chain=xxxx 的酷狗分享链接。";
                    return r;
                }
                if (!wantBig && !wantSmall)
                {
                    r.Error = "请至少勾选一种尺寸。";
                    return r;
                }
                r.Chain = chain;

                string page = FetchText(BaseUrl + "/share/song.html?chain=" + chain);

                if (Regex.IsMatch(page, "<title>\\s*Error\\s*</title>", RegexOptions.IgnoreCase))
                {
                    r.Error = "这条分享链接已失效（酷狗返回的是 Error 提示页）。\n请在酷狗音乐 App 里重新点「分享 → 复制链接」，再粘一次。";
                    return r;
                }

                string flat = page.Replace("\\/", "/");
                r.Song = Unescape(Pick(flat, new string[] {
                    "\"songname\"\\s*:\\s*\"([^\"]+)\"",
                    "\"songName\"\\s*:\\s*\"([^\"]+)\"" }));
                r.Artist = Unescape(Pick(flat, new string[] { "\"author_name\"\\s*:\\s*\"([^\"]+)\"" }));
                string cover = Pick(flat, new string[] { "\"album_img\"\\s*:\\s*\"([^\"]+)\"" });
                string dur = Pick(flat, new string[] { "\"timeLength\"\\s*:\\s*(\\d+)" });
                if (dur != null) int.TryParse(dur, out r.Duration);

                if (string.IsNullOrEmpty(r.Song) || string.IsNullOrEmpty(r.Artist) || string.IsNullOrEmpty(cover))
                {
                    r.Error = "页面里没找到歌曲信息。\n可能是链接已失效、歌曲已下架，或该链接不是单曲分享页。";
                    return r;
                }
                if (cover.IndexOf("{size}") < 0)
                {
                    r.Error = "这首歌的封面地址格式异常，暂时无法提取。";
                    return r;
                }

                r.Name = SafeName(r.Artist + " - " + r.Song);

                if (wantBig)
                {
                    Exception lastErr = null;
                    foreach (int size in BigSizes)
                    {
                        try
                        {
                            r.BigBuf = FetchImage(cover.Replace("{size}", size.ToString()));
                            r.BigRequested = size;
                            r.BigDegraded = size != 4096;
                            break;
                        }
                        catch (Exception e) { lastErr = e; }
                    }
                    if (r.BigBuf == null)
                    {
                        r.Error = "大图下载失败：" + (lastErr == null ? "未知错误" : lastErr.Message);
                        return r;
                    }
                    JpegSize(r.BigBuf, out r.BigW, out r.BigH);
                }

                if (wantSmall)
                {
                    try
                    {
                        r.SmallBuf = FetchImage(cover.Replace("{size}", SmallSize.ToString()));
                        JpegSize(r.SmallBuf, out r.SmallW, out r.SmallH);
                    }
                    catch (Exception e)
                    {
                        if (r.BigBuf == null)
                        {
                            r.Error = "小图下载失败：" + e.Message;
                            return r;
                        }
                    }
                }

                // 落盘
                if (!string.IsNullOrEmpty(saveDir))
                {
                    try
                    {
                        string dir = Path.Combine(saveDir, r.Name);
                        Directory.CreateDirectory(dir);
                        if (r.BigBuf != null)
                            File.WriteAllBytes(Path.Combine(dir, r.Name + " " + (r.BigW > 0 ? r.BigW + "x" + r.BigH : r.BigRequested.ToString()) + ".jpg"), r.BigBuf);
                        if (r.SmallBuf != null)
                            File.WriteAllBytes(Path.Combine(dir, r.Name + " " + (r.SmallW > 0 ? r.SmallW + "x" + r.SmallH : SmallSize.ToString()) + ".jpg"), r.SmallBuf);
                        r.SavedDir = dir;
                    }
                    catch (Exception e)
                    {
                        r.SavedDir = null;
                        if (e is UnauthorizedAccessException || e is System.Security.SecurityException)
                        {
                            r.Error = "这个位置没有写入权限，图片没能保存：" + saveDir + "\n" +
                                "常见原因：\n" +
                                "· 程序被放在了受限制的目录（例如 deepseek-harness 工作区），请把「酷狗封面.exe」\n" +
                                "  复制到桌面、文档等普通目录后再运行；\n" +
                                "· 或者换一个保存位置（点「浏览…」选别的文件夹）。";
                        }
                        else
                        {
                            r.Error = "图片已取到，但保存失败：" + e.Message;
                        }
                        return r;
                    }
                }
            }
            catch (Exception e)
            {
                r.Error = e.Message;
            }
            return r;
        }

        // ---------- 局域网 IP ----------
        public static string GetLanIp()
        {
            try
            {
                using (Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect("8.8.8.8", 65530);
                    return ((IPEndPoint)s.LocalEndPoint).Address.ToString();
                }
            }
            catch { }
            try
            {
                foreach (IPAddress ip in Dns.GetHostAddresses(Dns.GetHostName()))
                    if (ip.AddressFamily == AddressFamily.InterNetwork && !ip.ToString().StartsWith("127."))
                        return ip.ToString();
            }
            catch { }
            return "127.0.0.1";
        }
    }

    // ================================================================
    //  手机访问用的 HTTP 服务（TcpListener 实现，不需要管理员权限）
    // ================================================================
    public class LanServer
    {
        class Item
        {
            public string Name;
            public byte[] Big, Small;
            public int BigW, BigH, SmallW, SmallH;
        }

        readonly Dictionary<string, Item> store = new Dictionary<string, Item>();
        TcpListener listener;
        Thread thread;
        volatile bool running;

        public int Port { get; private set; }
        public string Url { get { return "http://" + Core.GetLanIp() + ":" + Port + "/"; } }
        public bool Running { get { return running; } }

        public bool Start(int preferredPort = 8787)
        {
            for (int p = preferredPort; p < preferredPort + 30; p++)
            {
                try
                {
                    listener = new TcpListener(IPAddress.Any, p);
                    listener.Start();
                    Port = p;
                    break;
                }
                catch { listener = null; }
            }
            if (listener == null) return false;

            running = true;
            thread = new Thread(AcceptLoop) { IsBackground = true };
            thread.Start();
            return true;
        }

        public void Stop()
        {
            running = false;
            try { if (listener != null) listener.Stop(); } catch { }
            listener = null;
        }

        void AcceptLoop()
        {
            while (running)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(new WaitCallback(HandleClient), client);
                }
                catch { if (!running) return; Thread.Sleep(50); }
            }
        }

        static string StatusText(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 404: return "Not Found";
                case 500: return "Internal Server Error";
                default: return "OK";
            }
        }

        static void Send(TcpClient c, int code, string contentType, byte[] body, string extraHeader = null)
        {
            try
            {
                NetworkStream ns = c.GetStream();
                StringBuilder head = new StringBuilder();
                head.Append("HTTP/1.1 ").Append(code).Append(' ').Append(StatusText(code)).Append("\r\n");
                head.Append("Content-Type: ").Append(contentType).Append("\r\n");
                head.Append("Content-Length: ").Append(body == null ? 0 : body.Length).Append("\r\n");
                head.Append("Connection: close\r\n");
                head.Append("Cache-Control: no-store\r\n");
                if (!string.IsNullOrEmpty(extraHeader)) head.Append(extraHeader).Append("\r\n");
                head.Append("\r\n");
                byte[] hb = Encoding.UTF8.GetBytes(head.ToString());
                ns.Write(hb, 0, hb.Length);
                if (body != null && body.Length > 0) ns.Write(body, 0, body.Length);
                ns.Flush();
            }
            catch { }
            finally { try { c.Close(); } catch { } }
        }

        static string JsonEscape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 32) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            try
            {
                client.ReceiveTimeout = 20000;
                NetworkStream ns = client.GetStream();
                MemoryStream buffer = new MemoryStream();
                byte[] chunk = new byte[4096];
                int headerEnd = -1;

                while (headerEnd < 0)
                {
                    int n = ns.Read(chunk, 0, chunk.Length);
                    if (n <= 0) { client.Close(); return; }
                    buffer.Write(chunk, 0, n);
                    byte[] cur = buffer.ToArray();
                    for (int i = 0; i < cur.Length - 3; i++)
                    {
                        if (cur[i] == 13 && cur[i + 1] == 10 && cur[i + 2] == 13 && cur[i + 3] == 10) { headerEnd = i + 4; break; }
                    }
                    if (buffer.Length > 1024 * 1024) { client.Close(); return; }
                }

                byte[] all = buffer.ToArray();
                string headerText = Encoding.UTF8.GetString(all, 0, headerEnd);
                string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                string[] first = lines[0].Split(' ');
                string method = first.Length > 0 ? first[0].ToUpperInvariant() : "GET";
                string target = first.Length > 1 ? first[1] : "/";

                int contentLength = 0;
                foreach (string line in lines)
                {
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(line.Substring(15).Trim(), out contentLength);
                        break;
                    }
                }

                byte[] bodyBuf = new byte[contentLength];
                int have = all.Length - headerEnd;
                if (have > 0) Array.Copy(all, headerEnd, bodyBuf, 0, Math.Min(have, contentLength));
                int got = Math.Max(have, 0);
                while (got < contentLength)
                {
                    int n = ns.Read(bodyBuf, got, contentLength - got);
                    if (n <= 0) break;
                    got += n;
                }
                string body = contentLength > 0 ? Encoding.UTF8.GetString(bodyBuf, 0, got) : "";

                string pathOnly = target;
                string query = "";
                int q = target.IndexOf('?');
                if (q >= 0) { pathOnly = target.Substring(0, q); query = target.Substring(q + 1); }

                if (pathOnly == "/" || pathOnly == "/index.html")
                {
                    Send(client, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(MobilePage()));
                    return;
                }

                if (pathOnly == "/api/resolve" && method == "POST")
                {
                    string input = "";
                    Match m = Regex.Match(body, "\"input\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                    if (m.Success) input = Regex.Unescape(m.Groups[1].Value).Replace("\\/", "/");
                    bool wantBig = !Regex.IsMatch(body, "\"big\"\\s*:\\s*false");
                    bool wantSmall = !Regex.IsMatch(body, "\"small\"\\s*:\\s*false");

                    CoverResult r = Core.Extract(input, wantBig, wantSmall, null);
                    if (!r.Ok)
                    {
                        Send(client, 200, "application/json; charset=utf-8",
                            Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"" + JsonEscape(r.Error) + "\"}"));
                        return;
                    }

                    string id = Guid.NewGuid().ToString("N");
                    Item it = new Item
                    {
                        Name = r.Name,
                        Big = r.BigBuf,
                        Small = r.SmallBuf,
                        BigW = r.BigW,
                        BigH = r.BigH,
                        SmallW = r.SmallW,
                        SmallH = r.SmallH
                    };
                    lock (store) store[id] = it;

                    StringBuilder sb = new StringBuilder();
                    sb.Append("{\"ok\":true,\"id\":\"").Append(id).Append("\",");
                    sb.Append("\"name\":\"").Append(JsonEscape(r.Name)).Append("\",");
                    sb.Append("\"song\":\"").Append(JsonEscape(r.Song)).Append("\",");
                    sb.Append("\"artist\":\"").Append(JsonEscape(r.Artist)).Append("\",");
                    sb.Append("\"duration\":").Append(r.Duration).Append(',');
                    sb.Append("\"big\":").Append(r.BigBuf == null ? "null" :
                        "{\"w\":" + r.BigW + ",\"h\":" + r.BigH + ",\"bytes\":" + r.BigBuf.Length + "}");
                    sb.Append(",\"small\":").Append(r.SmallBuf == null ? "null" :
                        "{\"w\":" + r.SmallW + ",\"h\":" + r.SmallH + ",\"bytes\":" + r.SmallBuf.Length + "}}");
                    Send(client, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(sb.ToString()));
                    return;
                }

                if (pathOnly.StartsWith("/img/") || pathOnly.StartsWith("/dl/"))
                {
                    string[] parts = pathOnly.Trim('/').Split('/');
                    Item it = null;
                    if (parts.Length >= 3) lock (store) store.TryGetValue(parts[1], out it);
                    if (it == null) { Send(client, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("图片已过期，请重新提取")); return; }

                    bool isBig = parts[2] == "big";
                    byte[] buf = isBig ? it.Big : it.Small;
                    if (buf == null) { Send(client, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("该尺寸没有取到")); return; }

                    string extra = null;
                    if (pathOnly.StartsWith("/dl/"))
                    {
                        int w = isBig ? it.BigW : it.SmallW;
                        int h = isBig ? it.BigH : it.SmallH;
                        string fname = it.Name + " " + w + "x" + h + ".jpg";
                        extra = "Content-Disposition: attachment; filename=\"cover.jpg\"; filename*=UTF-8''" +
                                Uri.EscapeDataString(fname);
                    }
                    Send(client, 200, "image/jpeg", buf, extra);
                    return;
                }

                Send(client, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
            }
            catch
            {
                try { client.Close(); } catch { }
            }
        }

        // ---------- 手机端页面 ----------
        string MobilePage()
        {
            return @"<!DOCTYPE html>
<html lang=""zh-CN""><head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1,maximum-scale=1"">
<title>酷狗封面提取</title>
<style>
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
body{margin:0;padding:20px 16px 40px;font:16px/1.6 -apple-system,""PingFang SC"",""Microsoft YaHei"",sans-serif;
color:#1d2330;background:linear-gradient(160deg,#eef3ff 0%,#fdf1f7 60%,#f7f8fc 100%);min-height:100vh}
h1{font-size:21px;margin:0 0 4px}
.sub{color:#6b7488;font-size:13px;margin:0 0 18px}
.card{background:#fff;border-radius:16px;padding:16px;box-shadow:0 8px 24px -14px rgba(20,30,60,.25);margin-bottom:14px}
label{font-size:13px;color:#4a5568;font-weight:600;display:block;margin-bottom:6px}
input[type=text],textarea{width:100%;padding:13px 14px;font-size:16px;border:1px solid #d8dee9;border-radius:11px;
background:#fbfcfe;font-family:inherit;resize:none}
input[type=text]:focus,textarea:focus{outline:none;border-color:#3b6cf6;box-shadow:0 0 0 3px rgba(59,108,246,.15)}
.opts{display:flex;gap:18px;margin:14px 0 16px}
.opts label{display:flex;align-items:center;gap:8px;font-size:15px;font-weight:400;color:#1d2330;margin:0}
.opts input{width:20px;height:20px;accent-color:#3b6cf6}
button{width:100%;padding:15px;font-size:17px;font-weight:600;color:#fff;background:#3b6cf6;border:none;
border-radius:12px;font-family:inherit}
button:active{background:#2f5ce0}
button:disabled{background:#b8c4dd}
#status{font-size:14px;margin-top:12px;min-height:22px}
#status.err{color:#c0392b}#status.ok{color:#14804a}#status.info{color:#5a6478}
.res{display:none}
.res.show{display:block}
.title{font-size:17px;font-weight:700}
.artist{color:#6b7488;font-size:14px;margin-bottom:10px}
.thumb{width:100%;border-radius:12px;display:block;margin-bottom:12px}
.dl{display:flex;justify-content:space-between;align-items:center;padding:14px 16px;border-radius:12px;
border:1px solid #dfe5f2;background:#fafbff;text-decoration:none;color:#1d2330;margin-bottom:10px}
.dl .k{font-weight:700}.dl .v{font-size:12px;color:#6b7488}
.dl .a{color:#3b6cf6;font-weight:700}
footer{text-align:center;color:#98a0b3;font-size:12px;margin-top:22px;line-height:1.8}
</style></head><body>
<h1>酷狗封面提取</h1>
<p class=""sub"">粘贴酷狗歌曲分享链接，选好尺寸，点提取即可保存到手机</p>

<div class=""card"">
  <label>酷狗歌曲链接</label>
  <textarea id=""u"" rows=""2"" placeholder=""https://m.kugou.com/share/song.html?chain=...""></textarea>
  <div class=""opts"">
    <label><input type=""checkbox"" id=""big"" checked>4096 高清</label>
    <label><input type=""checkbox"" id=""small"" checked>1000 标准</label>
  </div>
  <button id=""go"">提取封面</button>
  <div id=""status""></div>
</div>

<div class=""card res"" id=""res"">
  <div class=""title"" id=""rTitle""></div>
  <div class=""artist"" id=""rArtist""></div>
  <img class=""thumb"" id=""rImg"" alt=""封面"">
  <div id=""dls""></div>
</div>

<footer>图片取自酷狗 CDN 原始文件 · 无需登录<br>本页面由电脑上的工具提供，仅限同一 WiFi 内使用</footer>

<script>
var go=document.getElementById('go'),u=document.getElementById('u'),
    st=document.getElementById('status'),res=document.getElementById('res'),
    bigC=document.getElementById('big'),smallC=document.getElementById('small');

function fmt(n){if(n<1024)return n+' B';if(n<1048576)return Math.round(n/1024)+' KB';return (n/1048576).toFixed(2)+' MB';}
function setStatus(k,t){st.className=k;st.textContent=t;}

go.onclick=function(){
  var url=u.value.trim();
  if(!url){setStatus('err','请先粘贴链接');return;}
  if(!bigC.checked && !smallC.checked){setStatus('err','至少选一种尺寸');return;}
  go.disabled=true;setStatus('info','正在解析并抓取封面…');
  fetch('/api/resolve',{method:'POST',headers:{'Content-Type':'application/json'},
    body:JSON.stringify({input:url,big:bigC.checked,small:smallC.checked})})
  .then(function(r){return r.json();})
  .then(function(j){
    if(!j.ok){throw new Error(j.error||'解析失败');}
    setStatus('ok','完成：'+j.name);
    document.getElementById('rTitle').textContent=j.song;
    document.getElementById('rArtist').textContent=j.artist;
    var img=document.getElementById('rImg');
    img.src='/img/'+j.id+'/'+(j.big?'big':'small');
    var box=document.getElementById('dls');box.innerHTML='';
    function add(size,label,info){
      if(!info)return;
      var a=document.createElement('a');a.className='dl';a.href='/dl/'+j.id+'/'+size;
      a.setAttribute('download','');
      a.innerHTML='<div><div class=""k"">'+label+'</div><div class=""v"">'+
        info.w+'×'+info.h+' · '+fmt(info.bytes)+'</div></div><div class=""a"">下载 ↓</div>';
      box.appendChild(a);
    }
    add('big','高清原图',j.big);
    add('small','标准尺寸',j.small);
    res.className='card res show';
    go.disabled=false;
    window.scrollTo({top:document.body.scrollHeight,behavior:'smooth'});
  })
  .catch(function(e){setStatus('err',e.message);go.disabled=false;});
};
</script>
</body></html>";
        }
    }

    // ================================================================
    //  主界面
    // ================================================================
    public class MainForm : Form
    {
        TextBox txtUrl, txtDir, txtInfo;
        CheckBox chkBig, chkSmall, chkOpen;
        Button btnExtract, btnBrowse, btnOpenDir, btnLan, btnCopy;
        Label lblStatus, lblLanUrl, lblLanHint;
        ProgressBar bar;
        PictureBox preview;
        LanServer server;
        CoverResult last;
        bool busy;

        const string Accent = "#3B6CF6";

        public MainForm()
        {
            Text = "酷狗封面提取工具";
            ClientSize = new Size(720, 800);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = Color.FromArgb(247, 248, 252);
            DoubleBuffered = true;

            Label t1 = new Label();
            t1.Text = "酷狗封面提取";
            t1.Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
            t1.ForeColor = Color.FromArgb(29, 35, 48);
            t1.SetBounds(20, 14, 300, 34);
            Controls.Add(t1);

            Label t2 = new Label();
            t2.Text = "支持一次粘贴多条链接，批量提取";
            t2.ForeColor = Color.FromArgb(107, 116, 136);
            t2.SetBounds(22, 48, 400, 20);
            Controls.Add(t2);

            Panel box = new Panel();
            box.BackColor = Color.White;
            box.SetBounds(16, 76, 688, 252);
            Controls.Add(box);

            Label l1 = new Label();
            l1.Text = "酷狗歌曲链接（每行一个，可一次粘多条）";
            l1.ForeColor = Color.FromArgb(74, 85, 104);
            l1.SetBounds(16, 12, 420, 18);
            box.Controls.Add(l1);

            txtUrl = new TextBox();
            txtUrl.SetBounds(16, 32, 656, 78);
            txtUrl.BorderStyle = BorderStyle.FixedSingle;
            txtUrl.Multiline = true;
            txtUrl.ScrollBars = ScrollBars.Vertical;
            txtUrl.AcceptsReturn = true;
            txtUrl.Font = new Font("Microsoft YaHei UI", 9.5f);
            box.Controls.Add(txtUrl);

            Label hint = new Label();
            hint.Text = "整段分享文案也可以直接粘贴，会自动识别其中所有链接 · Ctrl+Enter 开始提取";
            hint.ForeColor = Color.FromArgb(152, 160, 179);
            hint.SetBounds(16, 112, 650, 16);
            box.Controls.Add(hint);

            chkBig = new CheckBox();
            chkBig.Text = "4096×4096 高清原图";
            chkBig.Checked = true;
            chkBig.SetBounds(16, 134, 200, 22);
            box.Controls.Add(chkBig);

            chkSmall = new CheckBox();
            chkSmall.Text = "1000×1000 标准图";
            chkSmall.Checked = true;
            chkSmall.SetBounds(230, 134, 200, 22);
            box.Controls.Add(chkSmall);

            Label l2 = new Label();
            l2.Text = "保存到";
            l2.ForeColor = Color.FromArgb(74, 85, 104);
            l2.SetBounds(16, 170, 60, 18);
            box.Controls.Add(l2);

            txtDir = new TextBox();
            txtDir.SetBounds(70, 168, 500, 26);
            txtDir.BorderStyle = BorderStyle.FixedSingle;
            txtDir.Text = Path.Combine(Application.StartupPath, "输出");
            box.Controls.Add(txtDir);

            btnBrowse = new Button();
            btnBrowse.Text = "浏览…";
            btnBrowse.SetBounds(580, 167, 92, 28);
            btnBrowse.FlatStyle = FlatStyle.System;
            btnBrowse.Click += delegate { BrowseDir(); };
            box.Controls.Add(btnBrowse);

            chkOpen = new CheckBox();
            chkOpen.Text = "完成后打开文件夹";
            chkOpen.Checked = true;
            chkOpen.SetBounds(16, 206, 220, 22);
            box.Controls.Add(chkOpen);

            btnExtract = new Button();
            btnExtract.Text = "开始提取";
            btnExtract.SetBounds(492, 198, 180, 42);
            btnExtract.FlatStyle = FlatStyle.Flat;
            btnExtract.FlatAppearance.BorderSize = 0;
            btnExtract.BackColor = ColorTranslator.FromHtml(Accent);
            btnExtract.ForeColor = Color.White;
            btnExtract.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
            btnExtract.Cursor = Cursors.Hand;
            btnExtract.Click += delegate { DoExtract(); };
            box.Controls.Add(btnExtract);

            lblStatus = new Label();
            lblStatus.Text = "等待输入链接";
            lblStatus.ForeColor = Color.FromArgb(107, 116, 136);
            lblStatus.SetBounds(20, 342, 460, 22);
            Controls.Add(lblStatus);

            btnOpenDir = new Button();
            btnOpenDir.Text = "打开保存位置";
            btnOpenDir.SetBounds(576, 338, 132, 28);
            btnOpenDir.FlatStyle = FlatStyle.System;
            btnOpenDir.Click += delegate { OpenDir(); };
            Controls.Add(btnOpenDir);

            bar = new ProgressBar();
            bar.SetBounds(20, 370, 688, 5);
            bar.Style = ProgressBarStyle.Blocks;
            Controls.Add(bar);

            Panel pv = new Panel();
            pv.BackColor = Color.White;
            pv.SetBounds(20, 388, 232, 232);
            Controls.Add(pv);

            preview = new PictureBox();
            preview.SetBounds(0, 0, 232, 232);
            preview.SizeMode = PictureBoxSizeMode.Zoom;
            preview.BackColor = Color.White;
            pv.Controls.Add(preview);

            Label ph = new Label();
            ph.Text = "封面预览";
            ph.ForeColor = Color.FromArgb(180, 186, 200);
            ph.TextAlign = ContentAlignment.MiddleCenter;
            ph.SetBounds(0, 0, 232, 232);
            pv.Controls.Add(ph);
            preview.Tag = ph;

            txtInfo = new TextBox();
            txtInfo.SetBounds(268, 388, 440, 232);
            txtInfo.Multiline = true;
            txtInfo.ReadOnly = true;
            txtInfo.ScrollBars = ScrollBars.Vertical;
            txtInfo.BorderStyle = BorderStyle.None;
            txtInfo.BackColor = Color.FromArgb(247, 248, 252);
            txtInfo.Font = new Font("Microsoft YaHei UI", 9.5f);
            txtInfo.ForeColor = Color.FromArgb(60, 68, 88);
            txtInfo.Text = "";
            Controls.Add(txtInfo);

            GroupBox gb = new GroupBox();
            gb.Text = "手机端也能用（网页方式）";
            gb.SetBounds(20, 632, 688, 150);
            gb.ForeColor = Color.FromArgb(74, 85, 104);
            Controls.Add(gb);

            lblLanHint = new Label();
            lblLanHint.Text = "手机和电脑连同一个 WiFi，用手机浏览器打开下面的地址（下载直接存到手机）";
            lblLanHint.SetBounds(16, 24, 650, 20);
            lblLanHint.ForeColor = Color.FromArgb(107, 116, 136);
            gb.Controls.Add(lblLanHint);

            btnLan = new Button();
            btnLan.Text = "启动手机访问";
            btnLan.SetBounds(16, 56, 130, 30);
            btnLan.FlatStyle = FlatStyle.System;
            btnLan.Click += delegate { ToggleLan(); };
            gb.Controls.Add(btnLan);

            lblLanUrl = new Label();
            lblLanUrl.Text = "（未启动）";
            lblLanUrl.SetBounds(160, 60, 380, 22);
            lblLanUrl.Font = new Font("Consolas", 10.5f, FontStyle.Bold);
            lblLanUrl.ForeColor = Color.FromArgb(152, 160, 179);
            gb.Controls.Add(lblLanUrl);

            btnCopy = new Button();
            btnCopy.Text = "复制地址";
            btnCopy.SetBounds(548, 56, 124, 30);
            btnCopy.FlatStyle = FlatStyle.System;
            btnCopy.Enabled = false;
            btnCopy.Click += delegate { CopyLanUrl(); };
            gb.Controls.Add(btnCopy);

            Label tip = new Label();
            tip.Text = "提示：首次开启手机访问时，如果 Windows 弹出防火墙提示，请点「允许访问」。";
            tip.SetBounds(16, 100, 650, 40);
            tip.ForeColor = Color.FromArgb(152, 160, 179);
            gb.Controls.Add(tip);

            txtUrl.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter && e.Control) { e.SuppressKeyPress = true; DoExtract(); }
            };
        }

        // 开发自检用：填一份假数据，看有结果时的布局
        public void DebugFill()
        {
            txtUrl.Text = "https://m.kugou.com/share/song.html?chain=2a7eVe0G7V3";
            SetStatus("完成：ヨルシカ - 晴る", false);
            txtInfo.Text = "晴る" + Environment.NewLine + "ヨルシカ   (4:30)" + Environment.NewLine + Environment.NewLine +
                "高清   4096×4096   1.99 MB" + Environment.NewLine +
                "标准   1000×1000   230 KB" + Environment.NewLine + Environment.NewLine +
                "已保存到：" + Environment.NewLine + Path.Combine(Application.StartupPath, "输出\\ヨルシカ - 晴る");
            Bitmap b = new Bitmap(600, 600);
            using (Graphics g = Graphics.FromImage(b))
            {
                using (System.Drawing.Drawing2D.LinearGradientBrush br =
                    new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 600, 600),
                        Color.FromArgb(90, 140, 255), Color.FromArgb(250, 180, 220), 45f))
                    g.FillRectangle(br, 0, 0, 600, 600);
                using (Font fo = new Font("Microsoft YaHei UI", 64f, FontStyle.Bold))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("封面", fo, Brushes.White, new RectangleF(0, 0, 600, 600), sf);
                }
            }
            ShowPreview(ImageToBytes(b));
            b.Dispose();
            btnLan.Text = "启动手机访问";
            lblLanUrl.Text = "http://192.168.1.23:8787/";
            lblLanUrl.ForeColor = ColorTranslator.FromHtml(Accent);
            btnCopy.Enabled = true;
        }

        static byte[] ImageToBytes(Image img)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                img.Save(ms, ImageFormat.Jpeg);
                return ms.ToArray();
            }
        }

        // ---------- 界面动作 ----------
        void BrowseDir()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "选择封面保存位置";
                d.SelectedPath = txtDir.Text;
                if (d.ShowDialog() == DialogResult.OK) txtDir.Text = d.SelectedPath;
            }
        }

        void OpenDir()
        {
            string dir = txtDir.Text;
            if (last != null && !string.IsNullOrEmpty(last.SavedDir)) dir = last.SavedDir;
            try
            {
                if (!Directory.Exists(dir)) { SetStatus("保存位置还不存在，提取成功后会创建", false); return; }
                System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception e) { SetStatus("打开文件夹失败：" + e.Message, false); }
        }

        void SetStatus(string text, bool error, bool loading = false)
        {
            lblStatus.Text = text;
            lblStatus.ForeColor = error ? Color.FromArgb(192, 57, 43)
                : loading ? Color.FromArgb(90, 100, 120)
                : Color.FromArgb(20, 128, 74);
        }

        void SetBusy(bool b)
        {
            busy = b;
            btnExtract.Enabled = !b;
            btnExtract.Text = b ? "提取中…" : "提取封面";
            btnBrowse.Enabled = !b;
            txtUrl.Enabled = !b;
            chkBig.Enabled = !b;
            chkSmall.Enabled = !b;
            bar.Style = b ? ProgressBarStyle.Marquee : ProgressBarStyle.Blocks;
            bar.MarqueeAnimationSpeed = b ? 30 : 0;
            Cursor = b ? Cursors.WaitCursor : Cursors.Default;
        }

        // 提取前先确认目标目录可写，避免辛辛苦苦下完才在保存这一步失败
        static bool CanWriteDir(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".kg_write_probe_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "x");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        // 从文本里解析出所有 chain（去重，保持顺序）
        internal static string[] ParseLinks(string text)
        {
            List<string> chains = new List<string>();
            if (!string.IsNullOrEmpty(text))
            {
                foreach (Match m in Regex.Matches(text, @"chain=([A-Za-z0-9]+)"))
                {
                    string c = m.Groups[1].Value;
                    if (!chains.Contains(c)) chains.Add(c);
                }
                if (chains.Count == 0)
                {
                    foreach (string raw in text.Split(new char[] { '\r', '\n', ' ', '\t', ',', ';', '，', '；' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string line = raw.Trim();
                        if (Regex.IsMatch(line, "^[A-Za-z0-9]{8,24}$") && !chains.Contains(line)) chains.Add(line);
                    }
                }
            }
            return chains.ToArray();
        }

        void AppendResult(CoverResult r)
        {
            StringBuilder sb = new StringBuilder(txtInfo.Text);
            if (r.Ok)
            {
                sb.AppendLine("✓ " + r.Name);
                if (r.BigBuf != null)
                    sb.AppendLine("     高清  " + r.BigW + "×" + r.BigH + "   " + Fmt(r.BigBuf.Length) +
                                  (r.BigDegraded ? "   [该资源无 4096，已降级]" : ""));
                if (r.SmallBuf != null)
                    sb.AppendLine("     标准  " + r.SmallW + "×" + r.SmallH + "   " + Fmt(r.SmallBuf.Length));
            }
            else
            {
                string first = r.Error == null ? "未知错误" : r.Error.Split('\n')[0];
                sb.AppendLine("✗ " + first);
            }
            sb.AppendLine();
            txtInfo.Text = sb.ToString();
            txtInfo.SelectionStart = txtInfo.TextLength;
            txtInfo.ScrollToCaret();
        }

        void DoExtract()
        {
            if (busy) return;

            string[] chains = ParseLinks(txtUrl.Text);
            if (chains.Length == 0)
            {
                SetStatus("没有识别到链接，请粘贴酷狗分享链接（每行一个）", true);
                return;
            }
            if (!chkBig.Checked && !chkSmall.Checked) { SetStatus("请至少勾选一种尺寸", true); return; }

            bool wb = chkBig.Checked, ws = chkSmall.Checked;
            string dir = txtDir.Text.Trim();
            if (dir.Length == 0) dir = Path.Combine(Application.StartupPath, "输出");

            if (!CanWriteDir(dir))
            {
                SetStatus("这个保存位置没有写入权限，请换一个目录", true);
                txtInfo.Text =
                    "无法写入：" + dir + Environment.NewLine + Environment.NewLine +
                    "如果程序是从 deepseek-harness 的工作区里打开的，会被系统限制为只能写工作区。" + Environment.NewLine +
                    "解决办法：把「酷狗封面.exe」复制到桌面或文档等普通目录后再运行；" + Environment.NewLine +
                    "或者点「浏览…」换一个可写的文件夹。";
                return;
            }

            txtInfo.Text = "";
            ShowPreview(null);
            SetBusy(true);
            SetStatus("共 " + chains.Length + " 首，开始提取…", false, true);

            Task.Factory.StartNew(delegate
            {
                List<CoverResult> list = new List<CoverResult>();
                for (int i = 0; i < chains.Length; i++)
                {
                    int index = i;
                    string chain = chains[i];
                    BeginInvoke(new Action(delegate
                    {
                        SetStatus("正在提取 " + (index + 1) + "/" + chains.Length + "：" + chain, false, true);
                    }));

                    CoverResult r = Core.Extract("https://m.kugou.com/share/song.html?chain=" + chain, wb, ws, dir);
                    list.Add(r);

                    BeginInvoke(new Action(delegate
                    {
                        AppendResult(r);
                        if (r.Ok) ShowPreview(r.SmallBuf != null ? r.SmallBuf : r.BigBuf);
                    }));
                }
                return list;
            }).ContinueWith(delegate (Task<List<CoverResult>> t)
            {
                BeginInvoke(new Action(delegate
                {
                    SetBusy(false);
                    if (t.IsFaulted)
                    {
                        SetStatus("出错了：" + t.Exception.GetBaseException().Message, true);
                        return;
                    }
                    List<CoverResult> list = t.Result;
                    int ok = 0, fail = 0;
                    last = null;
                    foreach (CoverResult r in list)
                    {
                        if (r.Ok) { ok++; if (r.SavedDir != null) last = r; }
                        else fail++;
                    }
                    if (fail == 0)
                        SetStatus("完成：成功提取 " + ok + " 首封面", false);
                    else
                        SetStatus("完成：成功 " + ok + " 首，失败 " + fail + " 首（失败原因见右侧列表）", ok == 0);

                    if (chkOpen.Checked && last != null)
                    {
                        try { System.Diagnostics.Process.Start("explorer.exe", "\"" + last.SavedDir + "\""); } catch { }
                    }
                }));
            });
        }

        static string Fmt(int n)
        {
            if (n < 1024) return n + " B";
            if (n < 1048576) return (n / 1024) + " KB";
            return ((double)n / 1048576).ToString("0.00") + " MB";
        }

        void ShowPreview(byte[] buf)
        {
            try
            {
                Label ph = preview.Tag as Label;
                if (buf == null)
                {
                    if (preview.Image != null) { preview.Image.Dispose(); preview.Image = null; }
                    if (ph != null) { ph.Visible = true; ph.BringToFront(); }
                    return;
                }
                using (MemoryStream ms = new MemoryStream(buf))
                using (Image img = Image.FromStream(ms))
                {
                    if (preview.Image != null) preview.Image.Dispose();
                    preview.Image = new Bitmap(img, new Size(232, 232));
                }
                if (ph != null) ph.Visible = false;
            }
            catch { }
        }

        // ---------- 手机访问 ----------
        void ToggleLan()
        {
            if (server != null && server.Running)
            {
                server.Stop();
                server = null;
                btnLan.Text = "启动手机访问";
                lblLanUrl.Text = "（未启动）";
                lblLanUrl.ForeColor = Color.FromArgb(152, 160, 179);
                btnCopy.Enabled = false;
                SetStatus("手机访问已停止", false);
                return;
            }
            LanServer s = new LanServer();
            if (!s.Start())
            {
                SetStatus("启动手机访问失败：端口都被占用了", true);
                return;
            }
            server = s;
            btnLan.Text = "停止手机访问";
            lblLanUrl.Text = s.Url;
            lblLanUrl.ForeColor = ColorTranslator.FromHtml(Accent);
            btnCopy.Enabled = true;
            SetStatus("手机访问已开启：" + s.Url, false);
        }

        void CopyLanUrl()
        {
            if (server == null) return;
            try
            {
                Clipboard.SetText(server.Url);
                SetStatus("地址已复制，发到手机上打开即可", false);
            }
            catch { SetStatus("复制失败，请手动抄下地址", true); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (server != null) server.Stop();
            base.OnFormClosing(e);
        }
    }

    // ================================================================
    //  入口
    // ================================================================
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 仅用于自动化测试：把酷狗基地址指向本地 mock
            string envBase = Environment.GetEnvironmentVariable("KUGOU_BASE");
            if (!string.IsNullOrEmpty(envBase)) Core.BaseUrl = envBase;

            // 自测：只跑手机访问服务
            if (args.Length >= 1 && args[0] == "--server-only")
            {
                int port = args.Length >= 2 ? int.Parse(args[1]) : 8787;
                LanServer s = new LanServer();
                if (!s.Start(port))
                {
                    Console.Error.WriteLine("server start failed");
                    Environment.Exit(2);
                }
                Console.WriteLine("listening " + s.Port);
                Thread.Sleep(Timeout.Infinite);
                return;
            }

            // 自测：批量跑多条链接（验证 ParseLinks + 逐条提取）
            if (args.Length >= 4 && args[0] == "--selftestmulti")
            {
                string linksFile = args[1], saveTo = args[2], logPath = args[3];
                try
                {
                    string text = File.ReadAllText(linksFile, Encoding.UTF8);
                    string[] chains = MainForm.ParseLinks(text);
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("parsed=" + chains.Length);
                    int ok = 0;
                    foreach (string c in chains)
                    {
                        CoverResult r = Core.Extract("https://m.kugou.com/share/song.html?chain=" + c, true, true, saveTo);
                        if (r.Ok) ok++;
                        sb.AppendLine((r.Ok ? "OK   " : "FAIL ") + c + "  " +
                            (r.Ok ? r.Name + "  big=" + r.BigW + "x" + r.BigH + "/" + (r.BigBuf == null ? 0 : r.BigBuf.Length) +
                                    "  small=" + r.SmallW + "x" + r.SmallH + "/" + (r.SmallBuf == null ? 0 : r.SmallBuf.Length)
                                  : r.Error.Replace("\n", " | ")));
                    }
                    sb.AppendLine("success=" + ok + "/" + chains.Length);
                    File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8);
                    Environment.Exit(ok == chains.Length ? 0 : 1);
                }
                catch (Exception e)
                {
                    File.WriteAllText(logPath, "exception=" + e.ToString(), Encoding.UTF8);
                    Environment.Exit(3);
                }
                return;
            }

            // 自测：无界面跑一次提取
            if (args.Length >= 4 && args[0] == "--selftest")
            {
                string log = args[3];
                if (args.Length >= 5) Core.BaseUrl = args[4];
                try
                {
                    CoverResult r = Core.Extract(args[1], true, true, args[2]);
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("ok=" + r.Ok);
                    if (!r.Ok) sb.AppendLine("error=" + r.Error.Replace("\n", " | "));
                    else
                    {
                        sb.AppendLine("name=" + r.Name);
                        sb.AppendLine("song=" + r.Song);
                        sb.AppendLine("artist=" + r.Artist);
                        sb.AppendLine("big=" + r.BigW + "x" + r.BigH + " " + (r.BigBuf == null ? 0 : r.BigBuf.Length) + " bytes");
                        sb.AppendLine("small=" + r.SmallW + "x" + r.SmallH + " " + (r.SmallBuf == null ? 0 : r.SmallBuf.Length) + " bytes");
                        sb.AppendLine("dir=" + r.SavedDir);
                    }
                    File.WriteAllText(log, sb.ToString(), Encoding.UTF8);
                    Environment.Exit(r.Ok ? 0 : 1);
                }
                catch (Exception e)
                {
                    File.WriteAllText(log, "exception=" + e.ToString(), Encoding.UTF8);
                    Environment.Exit(3);
                }
                return;
            }

            // 自检：把界面渲染成 PNG（窗口不需要真的显示）
            if (args.Length >= 2 && (args[0] == "--shot" || args[0] == "--shotdemo"))
            {
                bool demo = args[0] == "--shotdemo";
                MainForm f = new MainForm();
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-3000, -3000);
                f.Show();
                Application.DoEvents();
                if (demo) f.DebugFill();
                Application.DoEvents();
                using (Bitmap bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(args[1], ImageFormat.Png);
                }
                f.Close();
                Environment.Exit(0);
                return;
            }

            Application.Run(new MainForm());
        }
    }
}
