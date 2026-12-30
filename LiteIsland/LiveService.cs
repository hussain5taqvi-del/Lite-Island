using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LiteIsland;

/// <summary>
/// Live wallpapers (videos) from MoeWalls: reads the public listing pages (name, picture, page). The wallpaper's page holds a
/// download token (the "Download Wallpaper" button's data-url); the file itself comes from go.moewalls.com/download.php?video=token.
/// Page data is cached and read ahead, so a click starts the download at once.
/// </summary>
internal static class LiveService
{
    public static readonly string LiveDir = Path.Combine(WallpaperService.Root, "Live");
    private static readonly string[] VideoExt = { ".mp4", ".webm", ".mkv", ".mov", ".avi", ".m4v" };

    public static bool IsVideo(string path) => VideoExt.Contains(Path.GetExtension(path).ToLowerInvariant());

    // ---------- web (HTML) wallpapers: a folder with index.html, shown live behind the icons ----------

    public static bool IsWeb(string path)
    {
        string e = Path.GetExtension(path).ToLowerInvariant();
        return e == ".html" || e == ".htm";
    }

    public static bool IsLive(string path) => IsVideo(path) || IsWeb(path);

    private static string? Shallow(string dir)
    {
        try
        {
            string idx = Path.Combine(dir, "index.html");
            if (File.Exists(idx)) return idx;
            var l = Directory.GetFiles(dir, "*.html").Concat(Directory.GetFiles(dir, "*.htm")).ToArray();
            return l.Length == 1 ? l[0] : null;
        }
        catch { return null; }
    }

    /// <summary>The page to open for a wallpaper folder: project.json "file" (Wallpaper Engine), index.html, or the only .html file.</summary>
    public static string? FindEntry(string dir)
    {
        try
        {
            string pj = Path.Combine(dir, "project.json");
            if (File.Exists(pj))
            {
                try
                {
                    using var d = JsonDocument.Parse(File.ReadAllText(pj));
                    if (d.RootElement.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String)
                    {
                        string root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
                        string p = Path.GetFullPath(Path.Combine(dir, f.GetString()!));
                        if (p.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(p) && IsWeb(p)) return p;
                    }
                }
                catch { }
            }
            string? e = Shallow(dir);
            if (e != null) return e;
            foreach (string sub in Directory.GetDirectories(dir))
            {
                e = Shallow(sub);
                if (e != null) return e;
            }
        }
        catch { }
        return null;
    }

    public static bool ZipHasWebWallpaper(string zip)
    {
        try
        {
            using var z = ZipFile.OpenRead(zip);
            return z.Entries.Any(e => IsWeb(e.Name) && e.Name.Length > 0);
        }
        catch { return false; }
    }

    private static string FolderName(string raw)
    {
        string n = raw;
        foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        n = n.Trim().TrimEnd('.');
        if (n.Length == 0) n = "Web wallpaper";
        return n.Length > 80 ? n.Substring(0, 80).Trim() : n;
    }

    /// <summary>Unpacks a web wallpaper package (.zip) into the Live folder and returns the page to show.</summary>
    public static string ImportWebZip(string zipPath)
    {
        Directory.CreateDirectory(LiveDir);
        string dest = Path.Combine(LiveDir, FolderName(Path.GetFileNameWithoutExtension(zipPath)));
        if (Directory.Exists(dest))
        {
            string? have = FindEntry(dest);
            if (have != null) return have;
            Directory.Delete(dest, true);
        }
        string tmp = dest + ".new";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(tmp);
        try
        {
            string root = Path.GetFullPath(tmp) + Path.DirectorySeparatorChar;
            long total = 0;
            using (var z = ZipFile.OpenRead(zipPath))
            {
                if (z.Entries.Count > 20000) throw new InvalidDataException("The package has too many files.");
                foreach (var e in z.Entries)
                {
                    if (e.Name.Length == 0) continue;
                    total += e.Length;
                    if (total > 2L * 1024 * 1024 * 1024) throw new InvalidDataException("The package is too big.");
                    string target = Path.GetFullPath(Path.Combine(tmp, e.FullName));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // never write outside the folder
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    e.ExtractToFile(target, true);
                }
            }
            if (FindEntry(tmp) == null) throw new InvalidDataException("This package has no web page (index.html) in it.");
            Directory.Move(tmp, dest);
        }
        catch
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
            throw;
        }
        return FindEntry(dest) ?? throw new InvalidDataException("This package has no web page (index.html) in it.");
    }

    /// <summary>A single .html file becomes its own wallpaper folder.</summary>
    public static string ImportHtmlFile(string htmlPath)
    {
        Directory.CreateDirectory(LiveDir);
        string dest = Path.Combine(LiveDir, FolderName(Path.GetFileNameWithoutExtension(htmlPath)));
        Directory.CreateDirectory(dest);
        string file = Path.Combine(dest, "index.html");
        File.Copy(htmlPath, file, true);
        return file;
    }

    public static string DisplayName(string path) =>
        IsWeb(path) ? Path.GetFileName(Path.GetDirectoryName(path) ?? path) : Path.GetFileNameWithoutExtension(path);

    public static long SizeOf(string path)
    {
        try
        {
            if (!IsWeb(path)) return new FileInfo(path).Length;
            string dir = WallRoot(path);
            return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch { return 0; }
    }

    /// <summary>The wallpaper's own folder inside the Live folder (an entry in a sub folder still belongs to its top folder).</summary>
    private static string WallRoot(string entry)
    {
        string live = Path.GetFullPath(LiveDir) + Path.DirectorySeparatorChar;
        string dir = Path.GetFullPath(Path.GetDirectoryName(entry) ?? entry);
        while (true)
        {
            string? up = Path.GetDirectoryName(dir);
            if (up == null || !(Path.GetFullPath(up) + Path.DirectorySeparatorChar).StartsWith(live, StringComparison.OrdinalIgnoreCase)) break;
            if ((Path.GetFullPath(up) + Path.DirectorySeparatorChar).Equals(live, StringComparison.OrdinalIgnoreCase)) break;
            dir = up;
        }
        return dir;
    }

    public static string? PreviewImage(string entry)
    {
        try
        {
            string dir = WallRoot(entry);
            string[] names = { "preview", "thumbnail", "thumb", "cover", "poster", "screenshot" };
            string[] exts = { ".jpg", ".jpeg", ".png", ".gif" };
            foreach (string d in new[] { Path.GetDirectoryName(entry)!, dir }.Distinct())
                foreach (string n in names)
                    foreach (string x in exts)
                    {
                        string f = Path.Combine(d, n + x);
                        if (File.Exists(f)) return f;
                    }
        }
        catch { }
        return null;
    }

    public static void DeleteLive(string path)
    {
        if (IsWeb(path))
        {
            string dir = WallRoot(path);
            string live = Path.GetFullPath(LiveDir) + Path.DirectorySeparatorChar;
            if ((Path.GetFullPath(dir) + Path.DirectorySeparatorChar).StartsWith(live, StringComparison.OrdinalIgnoreCase)
                && !(Path.GetFullPath(dir) + Path.DirectorySeparatorChar).Equals(live, StringComparison.OrdinalIgnoreCase))
                Directory.Delete(dir, true);
            else File.Delete(path);
        }
        else File.Delete(path);
    }

    public static List<string> LiveFiles()
    {
        try
        {
            if (!Directory.Exists(LiveDir)) return new List<string>();
            var list = Directory.EnumerateFiles(LiveDir).Where(IsVideo).Select(f => (P: f, T: File.GetLastWriteTime(f))).ToList();
            foreach (string d in Directory.EnumerateDirectories(LiveDir))
            {
                if (d.EndsWith(".new", StringComparison.OrdinalIgnoreCase)) continue;
                string? e = FindEntry(d);
                if (e != null) list.Add((e, Directory.GetLastWriteTime(d)));
            }
            return list.OrderByDescending(x => x.T).Take(200).Select(x => x.P).ToList();
        }
        catch { return new List<string>(); }
    }

    /// <summary>Newest video or web wallpaper package (.zip) in the Downloads folder (last 3 days). Used after a manual download from a site.</summary>
    public static string? LatestDownload()
    {
        try
        {
            string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(dl)) return null;
            var recent = Directory.EnumerateFiles(dl)
                .Where(f => IsVideo(f) || Path.GetExtension(f).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                .Select(f => new FileInfo(f))
                .Where(f => f.LastWriteTime > DateTime.Now.AddDays(-3))
                .OrderByDescending(f => f.LastWriteTime);
            foreach (var f in recent)
            {
                if (IsVideo(f.Name)) { if (f.Length > 1_000_000) return f.FullName; }
                else if (f.Length > 5_000 && ZipHasWebWallpaper(f.FullName)) return f.FullName;
            }
            return null;
        }
        catch { return null; }
    }

    /// <summary>Turns a chosen file (video, .zip package or .html page) into a live wallpaper file inside the Live folder.</summary>
    public static string Import(string src)
    {
        string ext = Path.GetExtension(src).ToLowerInvariant();
        if (ext == ".zip") return ImportWebZip(src);
        if (IsWeb(src)) return ImportHtmlFile(src);
        Directory.CreateDirectory(LiveDir);
        string dest = Path.Combine(LiveDir, Path.GetFileName(src));
        if (!File.Exists(dest)) File.Copy(src, dest);
        return dest;
    }

    // ---------- browsing ----------

    private const string Host = "https://moewalls.com";
    private const string DownloadBase = "https://go.moewalls.com/download.php?video=";

    public static async Task<List<WallItem>> BrowseAsync(string query, int page, CancellationToken ct)
    {
        string q = Uri.EscapeDataString((query ?? "").Trim());
        int p = Math.Max(1, page);
        string url = q.Length == 0 ? (p <= 1 ? Host + "/" : Host + "/page/" + p + "/")
                                   : (p <= 1 ? Host + "/?s=" + q : Host + "/page/" + p + "/?s=" + q);
        string html = await WallpaperService.GetHtmlAsync(url, ct).ConfigureAwait(false);
        return Parse(html);
    }

    private static readonly Regex AnchorRx = new(@"<a\b[^>]*?href\s*=\s*[""']([^""']+)[""'][^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex ImgRx = new(@"(?:data-src|data-lazy-src|data-original|src)\s*=\s*[""']([^""']+\.(?:jpe?g|png|webp)[^""']*)[""']", RegexOptions.IgnoreCase);

    private static List<WallItem> Parse(string html)
    {
        var map = new Dictionary<string, WallItem>();
        var order = new List<string>();
        foreach (Match m in AnchorRx.Matches(html))
        {
            string href = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
            string abs = href.StartsWith("//") ? "https:" + href : href.StartsWith("/") ? Host + href : href;
            if (!IsDetail(abs)) continue;
            string key = abs.Split('?')[0].TrimEnd('/');
            if (!map.TryGetValue(key, out WallItem? item))
            {
                item = new WallItem { Source = WallSource.MoeWalls, Title = Humanize(key), PageUrl = key + "/" };
                map[key] = item;
                order.Add(key);
            }
            if (item.ThumbUrl == null)
            {
                foreach (Match im in ImgRx.Matches(m.Groups[2].Value))
                {
                    string u = WebUtility.HtmlDecode(im.Groups[1].Value);
                    if (Regex.IsMatch(u, "logo|avatar|gravatar|icon|default_share|sprite", RegexOptions.IgnoreCase)) continue;
                    item.ThumbUrl = u.StartsWith("//") ? "https:" + u : u.StartsWith("/") ? Host + u : u;
                    break;
                }
            }
        }
        return order.Select(k => map[k]).ToList();
    }

    private static bool IsDetail(string abs)
    {
        if (!Uri.TryCreate(abs, UriKind.Absolute, out Uri? u)) return false;
        string[] seg = u.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return u.Host.EndsWith("moewalls.com") && seg.Length == 2 && seg[1].EndsWith("live-wallpaper", StringComparison.OrdinalIgnoreCase);
    }

    private static string Humanize(string pageUrl)
    {
        string slug = pageUrl.TrimEnd('/');
        slug = slug.Substring(slug.LastIndexOf('/') + 1);
        int i = slug.IndexOf("-live-wallpaper", StringComparison.OrdinalIgnoreCase);
        if (i > 0) slug = slug.Substring(0, i);
        var words = slug.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "Live wallpaper" : string.Join(" ", words.Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
    }

    // ---------- the wallpaper's page: download token + preview clip ----------

    internal sealed record LivePage(string? Token, string? PreviewUrl);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<LivePage>> Pages = new();
    private static readonly Regex TagRx = new(@"<a\b[^>]*>", RegexOptions.IgnoreCase);
    private static readonly Regex DataUrlRx = new(@"data-url\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
    private static readonly Regex PreviewRx = new(@"[""']((?:https?:)?(?://moewalls\.com)?/wp-content/uploads/[^""']+\.(?:webm|mp4))[""']", RegexOptions.IgnoreCase);

    /// <summary>Reads (once) the page of a wallpaper. Later calls, hover or click, get the same result at once.</summary>
    public static Task<LivePage> GetPageAsync(string pageUrl)
    {
        return Pages.GetOrAdd(pageUrl, u => Task.Run(async () =>
        {
            try
            {
                string html = await WallpaperService.GetHtmlAsync(u, CancellationToken.None).ConfigureAwait(false);
                // every download button of the page; when there are several sizes (HD / 2K / 4K) take the sharpest one
                string? token = null;
                int bestScore = int.MinValue;
                foreach (Match t in TagRx.Matches(html))
                {
                    string tag = t.Value;
                    bool isBtn = tag.Contains("moe-download", StringComparison.OrdinalIgnoreCase)
                                 || (tag.Contains("data-url", StringComparison.OrdinalIgnoreCase) && tag.Contains("data-id", StringComparison.OrdinalIgnoreCase));
                    if (!isBtn) continue;
                    Match d = DataUrlRx.Match(tag);
                    if (!d.Success) continue;
                    string v = WebUtility.HtmlDecode(d.Groups[1].Value).Trim();
                    if (v.Length < 8 || v.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !v.Contains("download", StringComparison.OrdinalIgnoreCase)) continue;
                    int end = Math.Min(html.Length, t.Index + t.Length + 160);
                    string ctx = (tag + " " + html.Substring(t.Index + t.Length, end - t.Index - t.Length)).ToLowerInvariant();
                    int sc = 0;
                    if (Regex.IsMatch(ctx, @"4k|2160|uhd")) sc = 40;
                    else if (Regex.IsMatch(ctx, @"2k|1440|qhd")) sc = 30;
                    else if (Regex.IsMatch(ctx, @"1080|full ?hd")) sc = 20;
                    else if (Regex.IsMatch(ctx, @"720|480|360|low|mobile")) sc = -10;
                    if (tag.Contains("moe-download", StringComparison.OrdinalIgnoreCase)) sc += 1;
                    if (sc > bestScore) { bestScore = sc; token = v; }
                }
                string? preview = null;
                foreach (Match m in PreviewRx.Matches(html.Replace("\\/", "/")))
                {
                    string v = m.Groups[1].Value;
                    if (v.StartsWith("//")) v = "https:" + v; else if (v.StartsWith("/")) v = Host + v;
                    if (v.Contains("preview", StringComparison.OrdinalIgnoreCase)) { preview = v; break; }
                    preview ??= v;
                }
                var page = new LivePage(string.IsNullOrEmpty(token) ? null : token, preview);
                if (page.Token == null && page.PreviewUrl == null) Pages.TryRemove(u, out _);
                return page;
            }
            catch
            {
                Pages.TryRemove(u, out _);
                return new LivePage(null, null);
            }
        }));
    }

    /// <summary>Reads the pages of the first cards in the background (3 at a time) so that a click finds everything ready.</summary>
    public static async Task PrefetchAsync(IEnumerable<WallItem> items, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(3);
        var tasks = items.Take(12).Select(async it =>
        {
            try
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try { await GetPageAsync(it.PageUrl).ConfigureAwait(false); } finally { gate.Release(); }
            }
            catch { }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    /// <summary>The direct download of a wallpaper, or null when its page has no download token.</summary>
    public static async Task<DownloadInfo?> ResolveAsync(WallItem it, CancellationToken ct)
    {
        LivePage page = await GetPageAsync(it.PageUrl).WaitAsync(ct).ConfigureAwait(false);
        if (page.Token == null) return null;
        string slug = it.PageUrl.TrimEnd('/');
        slug = Regex.Replace(slug.Substring(slug.LastIndexOf('/') + 1).ToLowerInvariant(), @"[^a-z0-9-]+", "-").Trim('-');
        return new DownloadInfo(DownloadBase + page.Token, Host + "/", (slug.Length == 0 ? "wallpaper" : slug) + ".mp4");
    }
}
