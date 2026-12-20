using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Management.Deployment;
using Windows.Storage;

namespace UwpOsu;

internal sealed class UpdateInfo
{
    public Version Version = new Version(0, 0, 0, 0);
    public string Url = "";
    public string? Sha256;
    public long Size;
    public string? Notes;
}

internal enum UpdateState { NotConfigured, UpToDate, Available, Failed }

internal sealed class UpdateCheckResult
{
    public UpdateState State;
    public UpdateInfo? Info;
    public string? Error;
}

/// <summary>
/// Looks for a newer package of this app, downloads it and installs it over the running one.
///
/// The feed address lives in updateurl.txt in the app's LocalState folder (editable through the Device Portal file explorer). Two kinds of feed work:
///  - a GitHub repository (https://github.com/owner/repo): its latest release, tag = version, the .appx asset is the package;
///  - any URL that returns JSON like {"version":"1.51.700.0","url":"https://.../UwpOsu-MsId.appx","sha256":"...","size":123,"notes":"..."} (tools\make-update-feed.ps1 writes this).
/// Everything here is plain HTTP + System.Text.Json document parsing, so it is safe under Native AOT.
/// </summary>
internal static class UpdateService
{
    private static readonly HttpClient http = createClient();

    private static HttpClient createClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("osu-xbox-launcher/1.0");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return c;
    }

    public static Version CurrentVersion
    {
        get
        {
            var v = Package.Current.Id.Version;
            return new Version(v.Major, v.Minor, v.Build, v.Revision);
        }
    }

    private static string feedFilePath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "updateurl.txt");

    /// <summary>The first non-empty, non-comment line of updateurl.txt; the file is created with instructions on first run.</summary>
    public static string? ReadFeedUrl()
    {
        try
        {
            if (!File.Exists(feedFilePath))
            {
                File.WriteAllText(feedFilePath,
                    "# Put the update feed address on the first line that does not start with #.\r\n" +
                    "# Either a GitHub repository, e.g. https://github.com/yourname/osu-xbox\r\n" +
                    "# or a direct link to an update.json file (see tools\\make-update-feed.ps1).\r\n" +
                    "# Leave it empty to turn update checks off.\r\n");
                return null;
            }

            foreach (string raw in File.ReadAllLines(feedFilePath))
            {
                string line = raw.Trim();
                if (line.Length > 0 && !line.StartsWith('#'))
                    return line;
            }
        }
        catch
        {
        }

        return null;
    }

    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken ct)
    {
        string? feed = ReadFeedUrl();
        if (feed == null)
            return new UpdateCheckResult { State = UpdateState.NotConfigured };

        try
        {
            var m = Regex.Match(feed, @"^https?://github\.com/([^/]+)/([^/#?]+?)(\.git)?/?$", RegexOptions.IgnoreCase);
            string url = m.Success ? $"https://api.github.com/repos/{m.Groups[1].Value}/{m.Groups[2].Value}/releases/latest" : feed;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            using var resp = await http.GetAsync(url, cts.Token).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

            var info = parse(json);
            if (info == null)
                return new UpdateCheckResult { State = UpdateState.Failed, Error = "The update feed has no usable version/package." };

            return new UpdateCheckResult { State = info.Version > CurrentVersion ? UpdateState.Available : UpdateState.UpToDate, Info = info };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new UpdateCheckResult { State = UpdateState.Failed, Error = "Timed out reaching the update server." };
        }
        catch (Exception e)
        {
            return new UpdateCheckResult { State = UpdateState.Failed, Error = e.Message };
        }
    }

    private static UpdateInfo? parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var info = new UpdateInfo();

        if (root.TryGetProperty("tag_name", out var tag) && root.TryGetProperty("assets", out var assets))
        {
            // GitHub release.
            if (!tryParseVersion(tag.GetString(), out info.Version))
                return null;

            string? best = null, bestAny = null;
            long bestSize = 0, anySize = 0;
            string? bestDigest = null, anyDigest = null;

            foreach (var a in assets.EnumerateArray())
            {
                string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (!(name.EndsWith(".appx", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase)))
                    continue;

                string? dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                long size = a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                string? digest = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;

                if (dl == null) continue;
                if (bestAny == null) { bestAny = dl; anySize = size; anyDigest = digest; }
                if (name.Contains("MsId", StringComparison.OrdinalIgnoreCase)) { best = dl; bestSize = size; bestDigest = digest; break; }
            }

            info.Url = best ?? bestAny ?? "";
            info.Size = best != null ? bestSize : anySize;
            string? dg = best != null ? bestDigest : anyDigest;
            if (dg != null && dg.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                info.Sha256 = dg.Substring(7);
            info.Notes = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() : null;
        }
        else
        {
            // Plain update.json.
            if (!root.TryGetProperty("version", out var v) || !tryParseVersion(v.GetString(), out info.Version))
                return null;

            info.Url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
            info.Sha256 = root.TryGetProperty("sha256", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
            info.Size = root.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
            info.Notes = root.TryGetProperty("notes", out var nn) && nn.ValueKind == JsonValueKind.String ? nn.GetString() : null;
        }

        return info.Url.Length == 0 ? null : info;
    }

    private static bool tryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;

        string t = text.Trim().TrimStart('v', 'V');
        int cut = t.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0) t = t.Substring(0, cut);

        if (!Version.TryParse(t, out var parsed)) return false;

        // "1.2" and "1.2.3" must compare equal to "1.2.0.0" / "1.2.3.0".
        version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
        return true;
    }

    public static string UpdatesFolder => Path.Combine(ApplicationData.Current.LocalFolder.Path, "updates");

    /// <summary>Downloads the package into LocalState\updates and checks its SHA-256 when the feed gave one. Reports 0..1.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, Action<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(UpdatesFolder);
        foreach (string old in Directory.GetFiles(UpdatesFolder))
        {
            try { File.Delete(old); } catch { }
        }

        string path = Path.Combine(UpdatesFolder, $"osu-xbox-{info.Version}.appx");
        string part = path + ".part";

        using var resp = await http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        long total = resp.Content.Headers.ContentLength ?? info.Size;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
        {
            var buffer = new byte[1 << 17];
            long done = 0, lastReport = 0;
            int n;

            while ((n = await src.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                hash.AppendData(buffer, 0, n);
                done += n;

                if (total > 0 && done - lastReport > total / 200)
                {
                    lastReport = done;
                    progress(Math.Min(1.0, (double)done / total));
                }
            }

            progress(1.0);
        }

        if (!string.IsNullOrEmpty(info.Sha256))
        {
            string actual = Convert.ToHexString(hash.GetHashAndReset());
            if (!actual.Equals(info.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(part); } catch { }
                throw new InvalidDataException("The downloaded update is corrupt (checksum mismatch).");
            }
        }

        File.Move(part, path, true);
        return path;
    }

    /// <summary>
    /// Installs the package over the running app (needs the packageManagement capability in the manifest and the same signing certificate).
    /// The system closes the app to apply it; the new version is started from My games &amp; apps.
    /// </summary>
    public static async Task InstallAsync(string appxPath, Action<double> progress)
    {
        var manager = new PackageManager();
        var op = manager.AddPackageAsync(new Uri(appxPath), null, DeploymentOptions.ForceApplicationShutdown);
        op.Progress = (_, p) => progress(Math.Clamp(p.percentage / 100.0, 0, 1));

        var result = await op;

        if (result.ExtendedErrorCode != null)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.ErrorText) ? result.ExtendedErrorCode.Message : result.ErrorText.Trim());
    }
}
