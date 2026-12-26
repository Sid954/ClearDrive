using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ClearDrive.Core;

/// <summary>A newer GitHub release that can be offered on launch.</summary>
public sealed record UpdateInfo(
    string Version,
    string TagName,
    string ReleaseUrl,
    string Notes,
    string InstallerName,
    string InstallerUrl,
    long InstallerSize,
    string PortableName,
    string PortableUrl,
    long PortableSize,
    string ChecksumsUrl,
    DateTimeOffset? PublishedAt)
{
    public bool HasInstaller => InstallerUrl.Length > 0;
    public bool HasPortable => PortableUrl.Length > 0;
}

/// <summary>
/// The only code in ClearDrive that touches the network: the opt-in update check against
/// the project's GitHub releases. Scanning and cleaning never use it. Every download is
/// verified against the release's published SHA256SUMS.txt before it may be run.
/// </summary>
public static class Updates
{
    public const string Repo = "Sid954/ClearDrive";
    // Deliberately not the REST API: unauthenticated api.github.com allows only 60 requests
    // per hour per IP, which shared connections exhaust. The releases/latest redirect and
    // the public Atom feed are not rate-limited like that.
    public const string LatestPage = "https://github.com/Sid954/ClearDrive/releases/latest";
    public const string FeedUrl = "https://github.com/Sid954/ClearDrive/releases.atom";
    public const string ReleasePage = "https://github.com/Sid954/ClearDrive/releases/latest";

    public static string UpdatesDir => Path.Combine(Env.DataDir, "updates");

    // ───────────────────────────── versions ─────────────────────────────

    /// <summary>"v1.0.2-beta" → "1.0.2". Keeps only the numeric dotted version.</summary>
    public static string NormalizeVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return "";
        var s = tag.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        int cut = s.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0) s = s[..cut];
        return s;
    }

    private static int[]? Parts(string? version)
    {
        var s = NormalizeVersion(version);
        if (s.Length == 0) return null;
        var raw = s.Split('.');
        var nums = new int[raw.Length];
        for (int i = 0; i < raw.Length; i++)
            if (!int.TryParse(raw[i], out nums[i]) || nums[i] < 0) return null;
        return nums;
    }

    /// <summary>Numeric dotted compare, padded with zeros ("1.0" == "1.0.0"). Unparsable sorts as 0.</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var pa = Parts(a) ?? new[] { 0 };
        var pb = Parts(b) ?? new[] { 0 };
        int n = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < n; i++)
        {
            int x = i < pa.Length ? pa[i] : 0;
            int y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    public static bool IsNewer(string? candidate, string? current)
    {
        if (Parts(candidate) == null) return false;
        return CompareVersions(candidate, current) > 0;
    }

    // ───────────────────────────── release feed ─────────────────────────────

    /// <summary>
    /// Pulls the release tag out of a github.com/.../releases/latest redirect
    /// ("https://github.com/owner/repo/releases/tag/v1.2.3" → "v1.2.3").
    /// Returns null when the URL is not a release-tag page (e.g. the repo has no releases).
    /// </summary>
    public static string? TagFromLatestLocation(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return null;
        string s = location.Trim();
        const string marker = "/releases/tag/";
        int idx = s.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        string tag = s[(idx + marker.Length)..];
        int q = tag.IndexOfAny(new[] { '?', '#' });
        if (q >= 0) tag = tag[..q];
        tag = Uri.UnescapeDataString(tag).Trim('/');
        return tag.Length > 0 ? tag : null;
    }

    /// <summary>Deterministic download URL for an asset attached to <paramref name="tag"/>.</summary>
    public static string DownloadUrl(string tag, string assetName) =>
        $"https://github.com/{Repo}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(assetName)}";

    /// <summary>
    /// Builds the update description for a release tag. Asset names follow the release
    /// convention, so the URLs are known without the GitHub API. Returns null when the tag
    /// is not newer than <paramref name="currentVersion"/>.
    /// </summary>
    public static UpdateInfo? FromTag(string tag, string? releaseUrl, string notes, string currentVersion)
    {
        string version = NormalizeVersion(tag);
        if (!IsNewer(version, currentVersion)) return null;
        string url = string.IsNullOrWhiteSpace(releaseUrl)
            ? $"https://github.com/{Repo}/releases/tag/{Uri.EscapeDataString(tag)}"
            : releaseUrl;
        string installerName = $"ClearDrive-Setup-{version}.exe";
        string portableName = $"ClearDrive-Portable-{version}.zip";
        string cleanNotes = (notes ?? "").Trim();
        if (cleanNotes.Length > 2000) cleanNotes = cleanNotes[..2000].TrimEnd() + "…";
        return new UpdateInfo(version, tag, url, cleanNotes,
            installerName, DownloadUrl(tag, installerName), 0,
            portableName, DownloadUrl(tag, portableName), 0,
            DownloadUrl(tag, "SHA256SUMS.txt"), null);
    }

    /// <summary>
    /// Reads the release notes for <paramref name="tag"/> out of the repo's Atom feed and
    /// returns them as plain lines. Returns "" when the feed or entry is missing.
    /// </summary>
    public static string ParseFeedNotes(string xml, string tag)
    {
        try
        {
            XNamespace ns = "http://www.w3.org/2005/Atom";
            var doc = XDocument.Parse(xml);
            foreach (var entry in doc.Root?.Elements(ns + "entry") ?? Enumerable.Empty<XElement>())
            {
                string? href = entry.Elements(ns + "link")
                    .Where(l => (string?)l.Attribute("rel") == "alternate")
                    .Select(l => (string?)l.Attribute("href"))
                    .FirstOrDefault();
                string? entryTag = TagFromLatestLocation(href);
                if (entryTag == null || !entryTag.Equals(tag, StringComparison.OrdinalIgnoreCase)) continue;
                string html = entry.Element(ns + "content")?.Value ?? "";
                return HtmlToText(html);
            }
        }
        catch (Exception)
        {
            // The notes are a nicety; a malformed feed must never break the update check.
        }
        return "";
    }

    private static string HtmlToText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        string s = Regex.Replace(html, @"(?i)<\s*(br|/p|/li|/h[1-6]|/div|/tr)\s*/?>", "\n");
        s = Regex.Replace(s, @"(?i)<\s*li[^>]*>", "\n- ");
        s = Regex.Replace(s, @"<[^>]+>", "");
        s = WebUtility.HtmlDecode(s);
        var kept = new List<string>();
        foreach (var raw in s.Replace("\r\n", "\n").Split('\n'))
        {
            string line = Regex.Replace(raw, @"[ \t]+", " ").Trim();
            if (line.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0)) continue;
            kept.Add(line);
        }
        return string.Join("\n", kept).Trim();
    }

    private static HttpClient CreateClient(TimeSpan timeout, bool allowAutoRedirect = true)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(12),
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AllowAutoRedirect = allowAutoRedirect,
        };
        var http = new HttpClient(handler) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ClearDrive/" + Env.Version);
        return http;
    }

    /// <summary>
    /// Asks GitHub for the latest release and returns it when it is newer than
    /// <paramref name="currentVersion"/>, otherwise null. Throws on network/HTTP errors
    /// (callers decide whether that is silent or shown). The release notes are best-effort:
    /// if the Atom feed cannot be read, the update is still offered without notes.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(string currentVersion, CancellationToken ct = default)
    {
        string? location;
        using (var http = CreateClient(TimeSpan.FromSeconds(12), allowAutoRedirect: false))
        using (var resp = await http.GetAsync(LatestPage, ct).ConfigureAwait(false))
        {
            int code = (int)resp.StatusCode;
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            if (code < 300 || code >= 400)
            {
                resp.EnsureSuccessStatusCode(); // surfaces 5xx; a plain 200 here has no tag to read
                return null;
            }
            location = resp.Headers.Location?.ToString();
        }

        string? tag = TagFromLatestLocation(location);
        if (tag == null || !IsNewer(NormalizeVersion(tag), currentVersion)) return null;

        string releaseUrl = location!.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? location
            : new Uri(new Uri(LatestPage), location).ToString();

        string notes = "";
        try
        {
            using var feedHttp = CreateClient(TimeSpan.FromSeconds(12));
            using var feedResp = await feedHttp.GetAsync(FeedUrl, ct).ConfigureAwait(false);
            if (feedResp.IsSuccessStatusCode)
                notes = ParseFeedNotes(await feedResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), tag);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // notes are optional
        }

        return FromTag(tag, releaseUrl, notes, currentVersion);
    }

    // ───────────────────────────── checksums ─────────────────────────────

    private static bool IsHex64(string s)
    {
        if (s.Length != 64) return false;
        foreach (char c in s)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    /// <summary>Finds the hash for <paramref name="fileName"/> in a sha256sum-style file ("hash *name" or "hash  name").</summary>
    public static string? ParseChecksum(string checksumsText, string fileName)
    {
        if (string.IsNullOrEmpty(checksumsText) || string.IsNullOrEmpty(fileName)) return null;
        foreach (var raw in checksumsText.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int sp = line.IndexOfAny(new[] { ' ', '\t' });
            if (sp <= 0) continue;
            string hash = line[..sp].Trim().ToLowerInvariant();
            string name = line[sp..].Trim().TrimStart('*').Trim();
            if (name.StartsWith("./", StringComparison.Ordinal) || name.StartsWith(".\\", StringComparison.Ordinal)) name = name[2..];
            if (IsHex64(hash) && name.Equals(fileName, StringComparison.OrdinalIgnoreCase)) return hash;
        }
        return null;
    }

    public static string Sha256OfFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    public static bool VerifyChecksum(string path, string? expectedSha256)
    {
        if (string.IsNullOrEmpty(expectedSha256) || !IsHex64(expectedSha256.ToLowerInvariant())) return false;
        try { return Sha256OfFile(path).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    // ───────────────────────────── download ─────────────────────────────

    private static async Task<string> DownloadFileAsync(string url, string fileName, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(UpdatesDir);
        string dest = Path.Combine(UpdatesDir, fileName);
        string part = dest + ".part";
        try
        {
            using var http = CreateClient(TimeSpan.FromMinutes(10));
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buf = new byte[81920];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    done += n;
                    if (total > 0) progress?.Report(Math.Clamp((double)done / total, 0, 1));
                }
            }
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(part, dest);
            return dest;
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            throw;
        }
    }

    private static async Task<string> DownloadTextAsync(string url, CancellationToken ct)
    {
        using var http = CreateClient(TimeSpan.FromSeconds(30));
        using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads the installer (or portable zip) for <paramref name="info"/>, checks it against
    /// the release's SHA256SUMS.txt and returns the local path. A missing or mismatching
    /// checksum deletes the download and throws — untrusted bytes are never returned.
    /// </summary>
    public static async Task<string> DownloadVerifiedAsync(UpdateInfo info, bool portable, IProgress<double>? progress, CancellationToken ct = default)
    {
        string name = portable ? info.PortableName : info.InstallerName;
        string url = portable ? info.PortableUrl : info.InstallerUrl;
        if (url.Length == 0)
            throw new InvalidOperationException($"Release {info.TagName} does not include {name}.");

        string? sums = null;
        if (info.ChecksumsUrl.Length > 0)
            sums = await DownloadTextAsync(info.ChecksumsUrl, ct).ConfigureAwait(false);
        string? expected = sums == null ? null : ParseChecksum(sums, name);
        if (expected == null)
            throw new InvalidDataException($"The release does not publish a SHA-256 checksum for {name}, so the download cannot be trusted.");

        string file = await DownloadFileAsync(url, name, progress, ct).ConfigureAwait(false);
        if (!VerifyChecksum(file, expected))
        {
            try { File.Delete(file); } catch { }
            throw new InvalidDataException("The downloaded update did not match its published SHA-256 checksum, so it was deleted and not installed.");
        }
        return file;
    }

    /// <summary>Deletes leftover setup files from earlier updates (called once on launch).</summary>
    public static void CleanupDownloads()
    {
        try
        {
            if (!Directory.Exists(UpdatesDir)) return;
            foreach (var d in Directory.EnumerateDirectories(UpdatesDir))
            {
                try { Directory.Delete(d, true); } catch { /* still in use by a finishing helper */ }
            }
            foreach (var f in Directory.EnumerateFiles(UpdatesDir))
            {
                try { File.Delete(f); } catch { /* still in use by a finishing helper */ }
            }
        }
        catch { /* housekeeping only */ }
    }
}
