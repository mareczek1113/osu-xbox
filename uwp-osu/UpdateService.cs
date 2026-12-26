using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;

namespace UwpOsu;

internal sealed class UpdateInfo
{
    public Version Version = new Version(0, 0, 0, 0);
    public string Url = "";
    public string? Sha256;
    public long Size;
    public string? Notes;
    public string DisplayVersion = "";
}

internal enum UpdateState { NotConfigured, UpToDate, Available, Failed }

internal sealed class UpdateCheckResult
{
    public UpdateState State;
    public UpdateInfo? Info;
    public string? Error;
}

/// <summary>
/// Looks for a newer release of this app. It never downloads or installs: the player does that in Xbox Device Portal.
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

    public const string ManualInstallHelp =
        "Download the new .appx from github.com/mareczek1113/osu-xbox/releases and install it in Xbox Device Portal. " +
        "Do not uninstall osu! first, or your settings and scores are deleted.";

    private static string feedFilePath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "updateurl.txt");

    /// <summary>Used when updateurl.txt has no address of its own.</summary>
    public const string DefaultFeed = "https://github.com/mareczek1113/osu-xbox";

    /// <summary>
    /// The first non-empty, non-comment line of updateurl.txt. The file is created with the default repository on first run, and a file that only holds
    /// comments (what older versions wrote) also means the default. A line saying "off" turns update checks off.
    /// </summary>
    public static string? ReadFeedUrl()
    {
        try
        {
            if (!File.Exists(feedFilePath))
            {
                File.WriteAllText(feedFilePath,
                    "# Where osu! Xbox looks for updates: a GitHub repository, or a direct link to an update.json file (see tools\\make-update-feed.ps1).\r\n" +
                    "# Write the word off on its own line instead to turn update checks off.\r\n" +
                    DefaultFeed + "\r\n");
                return DefaultFeed;
            }

            foreach (string raw in File.ReadAllLines(feedFilePath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;

                return line.Equals("off", StringComparison.OrdinalIgnoreCase) || line.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : line;
            }
        }
        catch
        {
        }

        return DefaultFeed;
    }

    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken ct)
    {
        string? feed = ReadFeedUrl();
        if (feed == null)
            return new UpdateCheckResult { State = UpdateState.NotConfigured };

        try
        {
            var m = Regex.Match(feed, @"^https?://github\.com/([^/]+)/([^/#?]+?)(\.git)?/?$", RegexOptions.IgnoreCase);

            // For a repository the whole list of releases is read, not just the one GitHub calls "latest": the highest version wins,
            // whatever order the releases were published in, so a device that is several releases behind jumps straight to the newest.
            string url = m.Success ? $"https://api.github.com/repos/{m.Groups[1].Value}/{m.Groups[2].Value}/releases?per_page=50" : feed;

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

    /// <summary>Reads either a list of GitHub releases (the highest version is returned) or a single release / update.json.</summary>
    private static UpdateInfo? parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Array)
            return parseRelease(root);

        UpdateInfo? best = null;

        foreach (var release in root.EnumerateArray())
        {
            var info = parseRelease(release);
            if (info != null && (best == null || info.Version > best.Version))
                best = info;
        }

        return best;
    }

    private static bool isTrue(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    private static UpdateInfo? parseRelease(JsonElement root)
    {
        var info = new UpdateInfo();

        if (root.TryGetProperty("tag_name", out var tag) && root.TryGetProperty("assets", out var assets))
        {
            // GitHub release. Drafts and pre-releases are never offered.
            if (isTrue(root, "draft") || isTrue(root, "prerelease"))
                return null;

            string? best = null, bestAny = null, bestName = null, anyName = null;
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
                if (bestAny == null) { bestAny = dl; anySize = size; anyDigest = digest; anyName = name; }
                if (name.Contains("MsId", StringComparison.OrdinalIgnoreCase)) { best = dl; bestSize = size; bestDigest = digest; bestName = name; break; }
            }

            // A version in the package's file name (UwpOsu-1.51.744.0-MsId.appx) is exact. Without one the tag has to carry the version.
            // 
            if (tryVersionFromFileName(best != null ? bestName : anyName, out var fileVersion))
                info.Version = fileVersion;
            else if (tryParseVersion(tag.GetString(), out var tagVersion))
                info.Version = tagVersion;
            else
                return null;

            info.DisplayVersion = (tag.GetString() ?? "").Trim().TrimStart('v', 'V');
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

        if (info.DisplayVersion.Length == 0)
            info.DisplayVersion = info.Version.ToString();

        return info.Url.Length == 0 ? null : info;
    }

    private static bool tryVersionFromFileName(string? fileName, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrEmpty(fileName)) return false;

        var m = Regex.Match(fileName, @"\d+\.\d+\.\d+\.\d+");
        if (!m.Success || !Version.TryParse(m.Value, out var parsed)) return false;

        version = parsed;
        return true;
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

    // ---------- keeping the player's data across an update ----------
    // Installing a package of the same identity over the installed one keeps the whole LocalState folder (settings, scores, beatmaps).
    // As a second line of defence a copy of the small, important files is made when an update is found, and the first start after the
    // update puts back any of them that went missing. (The copy lives in LocalState too, so it does not survive an uninstall.)

    private static string gameDataDir => Path.Combine(ApplicationData.Current.LocalFolder.Path, "osu-framework", "osu");
    public static string BackupFolder => Path.Combine(ApplicationData.Current.LocalFolder.Path, "update-backup");

    public static async Task BackupUserDataAsync(Action<string> log)
    {
        try
        {
            string src = gameDataDir;
            if (!Directory.Exists(src))
            {
                log("update backup: no game data yet");
                return;
            }

            var files = new System.Collections.Generic.List<FileInfo>();
            long need = 0;

            foreach (var f in new DirectoryInfo(src).GetFiles())
            {
                if (f.Extension.Equals(".ini", StringComparison.OrdinalIgnoreCase) || f.Name.Equals("client.realm", StringComparison.OrdinalIgnoreCase))
                {
                    files.Add(f);
                    need += f.Length;
                }
            }

            ulong free = ulong.MaxValue;
            try
            {
                var props = await ApplicationData.Current.LocalFolder.Properties.RetrievePropertiesAsync(new[] { "System.FreeSpace" });
                if (props.TryGetValue("System.FreeSpace", out var o) && o is ulong u) free = u;
            }
            catch
            {
            }

            if (free != ulong.MaxValue && free < (ulong)need + 300UL * 1024 * 1024)
            {
                log("update backup skipped: not enough free space");
                return;
            }

            string from = CurrentVersion.ToString();

            await Task.Run(() =>
            {
                string dest = BackupFolder;
                if (Directory.Exists(dest)) Directory.Delete(dest, true);
                Directory.CreateDirectory(dest);

                foreach (var f in files)
                    File.Copy(f.FullName, Path.Combine(dest, f.Name), true);

                File.WriteAllText(Path.Combine(dest, "backup-info.txt"), $"{DateTime.Now:u}\r\nmade before updating from package {from}\r\n");
                File.WriteAllText(Path.Combine(dest, "pending.txt"), from);
            });

            log($"update backup: {files.Count} file(s), {need / 1024} KB");
        }
        catch (Exception e)
        {
            log("update backup failed (the update goes on, the data is kept in place anyway): " + e.Message);
        }
    }

    /// <summary>Called when the launcher starts. After a real update, restores any backed-up file that is now missing. Never overwrites an existing file.</summary>
    public static void RestoreAfterUpdateIfNeeded(Action<string> log)
    {
        try
        {
            string pending = Path.Combine(BackupFolder, "pending.txt");
            if (!File.Exists(pending)) return;

            string from = File.ReadAllText(pending).Trim();
            if (from == CurrentVersion.ToString())
            {
                File.Delete(pending);   // the install never happened
                return;
            }

            foreach (string f in Directory.GetFiles(BackupFolder))
            {
                string name = Path.GetFileName(f);
                if (name == "pending.txt" || name == "backup-info.txt") continue;

                string target = Path.Combine(gameDataDir, name);
                if (File.Exists(target)) continue;

                Directory.CreateDirectory(gameDataDir);
                File.Copy(f, target);
                log($"update: put back {name} from the safety copy");
            }

            File.Delete(pending);
            log($"updated from package {from} to {CurrentVersion}; game data checked");
        }
        catch (Exception e)
        {
            log("update data check failed: " + e.Message);
        }
    }

    public static string DescribeBackup()
    {
        string info = Path.Combine(BackupFolder, "backup-info.txt");
        if (!File.Exists(info)) return "None yet (made before each update)";

        long size = 0;
        foreach (string f in Directory.GetFiles(BackupFolder))
            size += new FileInfo(f).Length;

        return $"{File.GetLastWriteTime(info):d MMM yyyy HH:mm}, {size / (1024 * 1024)} MB";
    }


}
