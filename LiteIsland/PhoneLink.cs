using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LiteIsland;

/// <summary>
/// "Phone link": one QR code, any phone (iPhone or Android), no app. The phone opens a small page from this PC over the
/// local Wi-Fi. From that page it can send files and text to the PC, receive files and text from the PC, read the PC
/// clipboard (only when the user allowed it) and use the phone as a remote (music, volume, slides).
/// Nothing leaves the local network. Only pages that carry the random link of the QR code answer.
/// The server lives inside the short-lived "Phone" window process, so the island itself stays small.
/// </summary>
internal sealed class PhoneLinkServer : IDisposable
{
    public sealed class Offer
    {
        public int Id;
        public string Kind = "file";   // "file" or "text"
        public string Name = "";
        public long Size;
        public string? Path;
        public string? Text;
    }

    private const long MaxUpload = 16L * 1024 * 1024 * 1024;
    private const int MaxText = 1_000_000;

    private readonly List<Offer> _offers = new();
    private readonly object _lock = new();
    private int _nextId = 1;
    private readonly string _token = RandomToken();
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _slots = new(8, 8);
    private long _lastSeen;
    private bool _disposed;

    public string Ip { get; }
    public int Port { get; }
    public string ReceiveDir { get; }
    public string Url => "http://" + Ip + ":" + Port + "/p/" + _token + "/";
    public bool HasNetwork => Ip != "127.0.0.1";

    /// <summary>The phone may read the PC clipboard only while this is on (the window has a switch, default off).</summary>
    public volatile bool AllowClipboard;
    /// <summary>Returns the text on the PC clipboard (the window marshals this to its UI thread).</summary>
    public Func<string?>? GetClipboard;
    public Action<string, long>? OnFileReceived;
    public Action<string>? OnTextReceived;

    public bool PhoneConnected
    {
        get
        {
            long seen = Interlocked.Read(ref _lastSeen);
            return seen != 0 && Environment.TickCount64 - seen < 6000;
        }
    }

    public PhoneLinkServer(string receiveDir)
    {
        ReceiveDir = receiveDir;
        Directory.CreateDirectory(receiveDir);
        Ip = ShareServer.LanAddress();
        _listener = new TcpListener(IPAddress.Any, 0);
        _listener.Start(32);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoop);
    }

    private static string RandomToken()
    {
        const string c = "abcdefghijkmnpqrstuvwxyz23456789";
        var sb = new StringBuilder();
        for (int i = 0; i < 16; i++) sb.Append(c[RandomNumberGenerator.GetInt32(c.Length)]);
        return sb.ToString();
    }

    // ---------- what the PC offers to the phone ----------

    /// <summary>Adds files (folders are skipped). Returns how many were added.</summary>
    public int AddFiles(IEnumerable<string> paths)
    {
        int n = 0;
        foreach (string raw in paths)
        {
            try
            {
                if (!File.Exists(raw)) continue;
                var fi = new FileInfo(raw);
                lock (_lock) _offers.Add(new Offer { Id = _nextId++, Kind = "file", Name = fi.Name, Size = fi.Length, Path = fi.FullName });
                n++;
            }
            catch { }
        }
        return n;
    }

    public void AddText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (text.Length > MaxText) text = text.Substring(0, MaxText);
        lock (_lock) _offers.Add(new Offer { Id = _nextId++, Kind = "text", Name = "Text", Size = text.Length, Text = text });
    }

    public void ClearOffers() { lock (_lock) _offers.Clear(); }
    public int OfferCount { get { lock (_lock) return _offers.Count; } }

    // ---------- server ----------

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            Socket s;
            try { s = await _listener.AcceptSocketAsync(_cts.Token).ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => Handle(s));
        }
    }

    private static readonly byte[] Crlf2 = { 13, 10, 13, 10 };

    private async Task Handle(Socket sock)
    {
        bool slot = false;
        try
        {
            sock.NoDelay = true;
            sock.SendBufferSize = 1 << 20;
            using var ns = new NetworkStream(sock, true);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            cts.CancelAfter(TimeSpan.FromSeconds(20));

            var head = new byte[16384];
            int len = 0, end = -1;
            while (end < 0 && len < head.Length)
            {
                int n = await ns.ReadAsync(head.AsMemory(len), cts.Token).ConfigureAwait(false);
                if (n <= 0) return;
                len += n;
                end = head.AsSpan(0, len).IndexOf(Crlf2);
            }
            if (end < 0) return;
            string[] lines = Encoding.ASCII.GetString(head, 0, end).Split("\r\n");
            string[] first = lines[0].Split(' ');
            if (first.Length < 2) return;
            string method = first[0].ToUpperInvariant();
            string path = first[1];
            int q = path.IndexOf('?');
            string query = q >= 0 ? path.Substring(q) : "";
            if (q >= 0) path = path.Substring(0, q);

            string? range = null, xname = null;
            long contentLength = -1;
            bool chunked = false;
            foreach (string l in lines.Skip(1))
            {
                if (l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) range = l.Substring(6).Trim();
                else if (l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) long.TryParse(l.Substring(15).Trim(), out contentLength);
                else if (l.StartsWith("X-Name:", StringComparison.OrdinalIgnoreCase)) xname = l.Substring(7).Trim();
                else if (l.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) && l.Contains("chunked", StringComparison.OrdinalIgnoreCase)) chunked = true;
            }

            string prefix = "/p/" + _token + "/";
            if (path == "/p/" + _token) path = prefix; // missing slash
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
            {
                await Reply(ns, 404, "Not Found", "text/plain", "Not found", cts.Token).ConfigureAwait(false);
                return;
            }
            string rest = path.Substring(prefix.Length);
            if (chunked && method == "POST") { await Reply(ns, 411, "Length Required", "text/plain", "Length required", cts.Token).ConfigureAwait(false); return; }

            if (method == "POST")
            {
                if (rest == "up") { await ReceiveFile(ns, head, end + 4, len, contentLength, xname).ConfigureAwait(false); return; }
                if (rest == "text" || rest == "cmd")
                {
                    if (contentLength < 0 || contentLength > MaxText) { await Reply(ns, 413, "Payload Too Large", "text/plain", "Too large", cts.Token).ConfigureAwait(false); return; }
                    string body = await ReadBody(ns, head, end + 4, len, (int)contentLength, cts.Token).ConfigureAwait(false);
                    Touch();
                    if (rest == "text")
                    {
                        try { OnTextReceived?.Invoke(body); } catch { }
                        await Reply(ns, 200, "OK", "application/json", "{\"ok\":true}", cts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        bool ok = Command(body.Trim());
                        await Reply(ns, 200, "OK", "application/json", ok ? "{\"ok\":true}" : "{\"ok\":false}", cts.Token).ConfigureAwait(false);
                    }
                    return;
                }
                await Reply(ns, 404, "Not Found", "text/plain", "Not found", cts.Token).ConfigureAwait(false);
                return;
            }

            if (method != "GET" && method != "HEAD") { await Reply(ns, 405, "Method Not Allowed", "text/plain", "", cts.Token).ConfigureAwait(false); return; }

            if (rest.Length == 0)
            {
                Touch();
                await Reply(ns, 200, "OK", "text/html; charset=utf-8", PhoneLinkPage.Html(Environment.MachineName), cts.Token, method == "HEAD").ConfigureAwait(false);
                return;
            }
            if (rest == "state")
            {
                Touch();
                await Reply(ns, 200, "OK", "application/json", StateJson(), cts.Token, method == "HEAD").ConfigureAwait(false);
                return;
            }
            if (rest == "clip")
            {
                Touch();
                string json;
                if (!AllowClipboard || GetClipboard == null) json = "{\"ok\":false,\"why\":\"off\"}";
                else
                {
                    string? t = null;
                    try { t = GetClipboard(); } catch { }
                    json = JsonSerializer.Serialize(new { ok = true, text = t ?? "" });
                }
                await Reply(ns, 200, "OK", "application/json", json, cts.Token).ConfigureAwait(false);
                return;
            }
            if (rest.StartsWith("f/", StringComparison.Ordinal) && int.TryParse(rest.Substring(2), out int id))
            {
                Offer? o;
                lock (_lock) o = _offers.FirstOrDefault(x => x.Id == id && x.Kind == "file");
                if (o?.Path != null)
                {
                    await _slots.WaitAsync(_cts.Token).ConfigureAwait(false);
                    slot = true;
                    Touch();
                    await SendFile(ns, o, range, method == "HEAD", query.Contains("dl=1", StringComparison.Ordinal)).ConfigureAwait(false);
                    return;
                }
            }
            await Reply(ns, 404, "Not Found", "text/plain", "Not found", cts.Token).ConfigureAwait(false);
        }
        catch { }
        finally { if (slot) _slots.Release(); }
    }

    private void Touch() => Interlocked.Exchange(ref _lastSeen, Environment.TickCount64);

    private static async Task<string> ReadBody(NetworkStream ns, byte[] head, int bodyStart, int len, int contentLength, CancellationToken ct)
    {
        var buf = new byte[contentLength];
        int have = Math.Min(Math.Max(0, len - bodyStart), contentLength);
        if (have > 0) Buffer.BlockCopy(head, bodyStart, buf, 0, have);
        int got = have;
        while (got < contentLength)
        {
            int n = await ns.ReadAsync(buf.AsMemory(got, contentLength - got), ct).ConfigureAwait(false);
            if (n <= 0) break;
            got += n;
        }
        return Encoding.UTF8.GetString(buf, 0, got);
    }

    private string StateJson()
    {
        List<object> items;
        lock (_lock)
            items = _offers.Select(o => (object)new { id = o.Id, kind = o.Kind, name = o.Name, size = o.Size, text = o.Text }).ToList();
        return JsonSerializer.Serialize(new { pc = Environment.MachineName, clip = AllowClipboard, items });
    }

    // ---------- remote control (media keys and slide arrows) ----------

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    private static bool Command(string cmd)
    {
        byte vk;
        int times = 1;
        switch (cmd)
        {
            case "playpause": vk = 0xB3; break;
            case "next": vk = 0xB0; break;
            case "prev": vk = 0xB1; break;
            case "volup": vk = 0xAF; times = 2; break;
            case "voldown": vk = 0xAE; times = 2; break;
            case "mute": vk = 0xAD; break;
            case "right": vk = 0x27; break;
            case "left": vk = 0x25; break;
            default: return false;
        }
        for (int i = 0; i < times; i++)
        {
            keybd_event(vk, 0, 1, UIntPtr.Zero);   // KEYEVENTF_EXTENDEDKEY
            keybd_event(vk, 0, 1 | 2, UIntPtr.Zero);
        }
        return true;
    }

    // ---------- files ----------

    private static string SafeName(string? raw)
    {
        string n = "";
        try { n = Uri.UnescapeDataString(raw ?? ""); } catch { }
        n = System.IO.Path.GetFileName(n.Replace('/', '\\'));
        foreach (char c in System.IO.Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        n = n.Trim().TrimEnd('.');
        if (n.Length == 0) n = "file";
        if (n.Length > 120) n = n.Substring(0, 120);
        return n;
    }

    private string UniquePath(string name)
    {
        string full = System.IO.Path.Combine(ReceiveDir, name);
        if (!File.Exists(full) && !File.Exists(full + ".part")) return full;
        string stem = System.IO.Path.GetFileNameWithoutExtension(name), ext = System.IO.Path.GetExtension(name);
        for (int i = 2; i < 10000; i++)
        {
            full = System.IO.Path.Combine(ReceiveDir, stem + " (" + i + ")" + ext);
            if (!File.Exists(full) && !File.Exists(full + ".part")) return full;
        }
        return System.IO.Path.Combine(ReceiveDir, Guid.NewGuid().ToString("N") + ext);
    }

    private async Task ReceiveFile(NetworkStream ns, byte[] head, int bodyStart, int len, long contentLength, string? xname)
    {
        if (contentLength < 0) { await Reply(ns, 411, "Length Required", "text/plain", "Length required", _cts.Token).ConfigureAwait(false); return; }
        if (contentLength > MaxUpload) { await Reply(ns, 413, "Payload Too Large", "text/plain", "Too large", _cts.Token).ConfigureAwait(false); return; }
        Touch();
        string name = SafeName(xname);
        string dest = UniquePath(name);
        string tmp = dest + ".part";
        long got = 0;
        bool ok = false;
        byte[] buf = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous))
            {
                int have = (int)Math.Min(Math.Max(0, len - bodyStart), contentLength);
                if (have > 0) { await fs.WriteAsync(head.AsMemory(bodyStart, have), _cts.Token).ConfigureAwait(false); got += have; }
                while (got < contentLength)
                {
                    int want = (int)Math.Min(buf.Length, contentLength - got);
                    int n = await ns.ReadAsync(buf.AsMemory(0, want), _cts.Token).ConfigureAwait(false);
                    if (n <= 0) throw new IOException("incomplete");
                    await fs.WriteAsync(buf.AsMemory(0, n), _cts.Token).ConfigureAwait(false);
                    got += n;
                    Touch();
                }
            }
            File.Move(tmp, dest);
            ok = true;
            try { OnFileReceived?.Invoke(System.IO.Path.GetFileName(dest), contentLength); } catch { }
            await Reply(ns, 200, "OK", "application/json", "{\"ok\":true}", _cts.Token).ConfigureAwait(false);
        }
        catch
        {
            if (!ok) { try { File.Delete(tmp); } catch { } }
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    private static string Mime(string name)
    {
        switch (System.IO.Path.GetExtension(name).ToLowerInvariant())
        {
            case ".jpg": case ".jpeg": return "image/jpeg";
            case ".png": return "image/png";
            case ".gif": return "image/gif";
            case ".webp": return "image/webp";
            case ".heic": return "image/heic";
            case ".mp4": case ".m4v": return "video/mp4";
            case ".mov": return "video/quicktime";
            case ".webm": return "video/webm";
            case ".mp3": return "audio/mpeg";
            case ".m4a": return "audio/mp4";
            case ".wav": return "audio/wav";
            case ".pdf": return "application/pdf";
            case ".txt": return "text/plain; charset=utf-8";
            default: return "application/octet-stream";
        }
    }

    private async Task SendFile(NetworkStream ns, Offer o, string? range, bool headOnly, bool download)
    {
        FileInfo fi;
        try { fi = new FileInfo(o.Path!); if (!fi.Exists) throw new FileNotFoundException(); }
        catch { await Reply(ns, 404, "Not Found", "text/plain", "File not found", _cts.Token).ConfigureAwait(false); return; }

        long size = fi.Length, start = 0, end = size - 1;
        bool partial = false;
        if (range != null && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) && size > 0)
        {
            string[] r = range.Substring(6).Split(',')[0].Trim().Split('-');
            if (r.Length == 2)
            {
                if (r[0].Length > 0)
                {
                    if (long.TryParse(r[0], out long s0)) start = s0;
                    if (r[1].Length > 0 && long.TryParse(r[1], out long e0)) end = Math.Min(e0, size - 1);
                    partial = true;
                }
                else if (long.TryParse(r[1], out long suffix))
                {
                    start = Math.Max(0, size - suffix);
                    partial = true;
                }
            }
            if (partial && (start < 0 || start >= size || end < start))
            {
                string h416 = "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */" + size + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                await ns.WriteAsync(Encoding.ASCII.GetBytes(h416), _cts.Token).ConfigureAwait(false);
                return;
            }
        }

        long count = size == 0 ? 0 : end - start + 1;
        var sb = new StringBuilder();
        sb.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
        sb.Append("Content-Type: ").Append(Mime(o.Name)).Append("\r\n");
        sb.Append("Accept-Ranges: bytes\r\n");
        if (partial) sb.Append("Content-Range: bytes ").Append(start).Append('-').Append(end).Append('/').Append(size).Append("\r\n");
        sb.Append("Content-Length: ").Append(count).Append("\r\n");
        if (download) sb.Append("Content-Disposition: attachment; filename*=UTF-8''").Append(Uri.EscapeDataString(o.Name)).Append("\r\n");
        sb.Append("Cache-Control: no-store\r\nConnection: close\r\n\r\n");
        await ns.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), _cts.Token).ConfigureAwait(false);
        if (headOnly || count == 0) return;

        byte[] buf = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            using var fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            fs.Seek(start, SeekOrigin.Begin);
            long left = count;
            while (left > 0)
            {
                int n = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), _cts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                await ns.WriteAsync(buf.AsMemory(0, n), _cts.Token).ConfigureAwait(false);
                left -= n;
                Touch();
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    private static async Task Reply(NetworkStream ns, int code, string status, string type, string body, CancellationToken ct, bool headOnly = false)
    {
        byte[] b = Encoding.UTF8.GetBytes(body);
        string h = "HTTP/1.1 " + code + " " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + b.Length +
                   "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        await ns.WriteAsync(Encoding.ASCII.GetBytes(h), ct).ConfigureAwait(false);
        if (!headOnly) await ns.WriteAsync(b, ct).ConfigureAwait(false);
        await ns.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
    }
}
