using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace UwpOsu;

// Beatmap import from the launcher: paste (or type) a beatmap link or set number and press Download.
// Downloads are saved into LocalState\import. The game imports everything in that folder when it starts (see XboxOsuGame.startImportWatcher).
//
// The osu! website only serves .osz files to logged-in accounts (and rate limits them), so the files come from public beatmap mirrors.
// The mirrors are tried in order; edit LocalState\beatmap-mirrors.txt (one address per line, with {id} for the set number) to change them.
public sealed partial class MainPage
{
    private static readonly string[] default_mirrors =
    {
        "https://catboy.best/d/{id}",
        "https://api.nerinyan.moe/d/{id}",
        "https://osu.direct/api/d/{id}",
    };

    private static readonly HttpClient importHttp = createImportClient();

    private static HttpClient createImportClient()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("osu-xbox-launcher/1.0");
        return c;
    }

    private bool importDownloading;
    private int importedThisSession;
    private CancellationTokenSource? importCts;

    private static string importFolderPath => System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "import");
    private static string mirrorsFilePath => System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "beatmap-mirrors.txt");

    // ---------- UI wiring ----------

    private void initImport()
    {
        ImportButton.Click += (_, _) => showImport();
        addFocusBorder(ImportButton);
        addFocusBorder(LinkDownloadButton);
        addFocusBorder(ImportBackButton);

        LinkDownloadButton.Click += async (_, _) => await importFromText(LinkBox.Text);
        LinkBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                await importFromText(LinkBox.Text);
            }
        };
        ImportBackButton.Click += (_, _) => closeImport();

    }

    private static void addFocusBorder(Button b)
    {
        b.GotFocus += (_, _) => b.BorderBrush = new SolidColorBrush(Colors.White);
        b.LostFocus += (_, _) => b.BorderBrush = new SolidColorBrush(Colors.Transparent);
    }

    // The B button / back request: steps out of the import screen. Returns false when it is not open.
    private bool handleImportBack()
    {
        if (handleConsoleBack()) return true;
        if (popScreen()) return true;
        if (handleCentreBack()) return true;
        if (handleSearchBack()) return true;
if (ImportLayer.Visibility == Visibility.Visible)
        {
            closeImport();
            return true;
        }

        return false;
    }

    private async void showImport()
    {
        LauncherLayer.Visibility = Visibility.Collapsed;
        ImportLayer.Visibility = Visibility.Visible;
        ImportBar.Value = 0;
        setImportStatus(importedThisSession > 0 ? $"{importedThisSession} beatmap(s) downloaded so far. They are imported when the game starts." : "");
        HintText.Text = "";

        // Offer a copied beatmap link if there is one.
        bool prefilled = false;

        try
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();

            if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                string text = (await content.GetTextAsync()).Trim();

                if (parseLink(text) != null)
                {
                    LinkBox.Text = text;
                    prefilled = true;
                }
            }
        }
        catch
        {
            // No clipboard access (common on a console): the box stays as it was.
        }

        // Not the text box: focusing it would pop up the on-screen keyboard straight away. A on the box opens the keyboard.
        LinkDownloadButton.Focus(FocusState.Programmatic);
    }

    private void closeImport()
    {
        if (importDownloading)
            importCts?.Cancel();

        ImportLayer.Visibility = Visibility.Collapsed;
        LauncherLayer.Visibility = Visibility.Visible;

        if (importedThisSession > 0)
            DetailText.Text = $"{importedThisSession} downloaded beatmap(s) will be imported when you start the game.";

        HintText.Text = "A  Select";
        ImportButton.Focus(FocusState.Programmatic);
    }

    private void setImportStatus(string text)
    {
        ui(() =>
        {
            ImportStatusText.Text = text;
            
        });
    }

    private void setImportProgress(double p) => ui(() => ImportBar.Value = Math.Clamp(p, 0, 1));

    // ---------- Link parsing ----------

    private readonly record struct LinkTarget(long Id, bool IsDifficulty);

    // Accepts a set link (/beatmapsets/123, /s/123, a mirror's /d/123), a difficulty link (/beatmaps/456, /b/456) or a bare set number.
    private static LinkTarget? parseLink(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();

        if (text.All(char.IsDigit))
            return long.TryParse(text, out long bare) && bare > 0 ? new LinkTarget(bare, false) : null;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;

        var set = Regex.Match(uri.AbsolutePath, @"^/(?:beatmapsets|s|d)/(\d+)", RegexOptions.IgnoreCase);
        if (set.Success && long.TryParse(set.Groups[1].Value, out long setId) && setId > 0)
            return new LinkTarget(setId, false);

        var diff = Regex.Match(uri.AbsolutePath, @"^/(?:beatmaps|b)/(\d+)", RegexOptions.IgnoreCase);
        if (diff.Success && long.TryParse(diff.Groups[1].Value, out long diffId) && diffId > 0)
            return new LinkTarget(diffId, true);

        return null;
    }

    // ---------- Download ----------

    private async Task importFromText(string text)
    {
        if (importDownloading)
        {
            setImportStatus("A download is already running.");
            return;
        }

        var target = parseLink(text);

        // Anything that isn't a link or a number is a song to search for.
        if (target == null && !string.IsNullOrWhiteSpace(text) && !text.Contains("://"))
        {
            await searchBeatmaps(text.Trim());
            return;
        }

        if (target == null)
        {
            setImportStatus("That doesn't look like a beatmap link. Type a song name, or use an address like https://osu.ppy.sh/beatmapsets/123456, or just the number.");
            return;
        }

        importDownloading = true;
        importCts = new CancellationTokenSource();
        var ct = importCts.Token;
        ui(() => LinkDownloadButton.IsEnabled = false);

        try
        {
            long setId = target.Value.Id;

            if (target.Value.IsDifficulty)
            {
                setImportStatus("Looking up the beatmap set...");
                setId = await resolveSetIdAsync(target.Value.Id, ct).ConfigureAwait(false);
            }

            setImportProgress(0);
            setImportStatus($"Downloading beatmap set {setId}...");
            log($"beatmap import: downloading set {setId}");

            int lastPercent = -1;
            string file = await downloadSetAsync(setId, p =>
            {
                setImportProgress(p);
                int percent = (int)(p * 100) / 5 * 5; // update the text in 5% steps
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    setImportStatus($"Downloading beatmap set {setId}... {percent}%");
                }
            }, ct).ConfigureAwait(false);

            importedThisSession++;
            setImportProgress(1);
            setImportStatus($"Saved {System.IO.Path.GetFileName(file)}. It is imported when the game starts. Paste another link, or go back and press Play.");
            ui(() => LinkBox.Text = "");
            log("beatmap import: saved " + file);
        }
        catch (OperationCanceledException)
        {
            setImportStatus("Download cancelled.");
        }
        catch (Exception e)
        {
            log("beatmap import failed: " + e);
            setImportStatus("Download failed: " + (e.Message.Length > 220 ? e.Message.Substring(0, 217) + "..." : e.Message));
            setImportProgress(0);
        }
        finally
        {
            importDownloading = false;
            ui(() => LinkDownloadButton.IsEnabled = true);
        }
    }

    private static List<string> loadMirrors()
    {
        var list = new List<string>();

        try
        {
            if (!File.Exists(mirrorsFilePath))
            {
                File.WriteAllText(mirrorsFilePath,
                    "# Beatmap download mirrors, tried from the top. One address per line, {id} is the beatmap set number.\n" +
                    "# The osu! website itself needs a login for downloads, so public mirrors are used. Lines starting with # are ignored.\n" +
                    string.Join("\n", default_mirrors) + "\n");
            }

            foreach (string raw in File.ReadAllLines(mirrorsFilePath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.Contains("{id}") && Uri.TryCreate(line.Replace("{id}", "1"), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
                    list.Add(line);
            }
        }
        catch
        {
            // Fall back to the built-in list.
        }

        return list.Count > 0 ? list : default_mirrors.ToList();
    }

    private async Task<string> downloadSetAsync(long setId, Action<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(importFolderPath);
        string part = System.IO.Path.Combine(importFolderPath, setId + ".osz.part"); // ".part" is ignored by the game's import scan
        var errors = new List<string>();

        foreach (string template in loadMirrors())
        {
            string url = template.Replace("{id}", setId.ToString());
            string host = new Uri(url).Host;

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromMinutes(6));

                using var resp = await importHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);

                if (!resp.IsSuccessStatusCode)
                {
                    errors.Add($"{host}: {(int)resp.StatusCode}");
                    log($"beatmap import: {host} answered {(int)resp.StatusCode}");
                    continue;
                }

                long total = resp.Content.Headers.ContentLength ?? -1;
                string name = fileNameFor(resp, setId);

                long written = 0;

                using (var src = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
                using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                {
                    byte[] buffer = new byte[1 << 16];
                    int read;

                    while ((read = await src.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buffer, 0, read, cts.Token).ConfigureAwait(false);
                        written += read;
                        if (total > 0) progress((double)written / total);
                    }
                }

                // A beatmap archive is a zip file. Anything else (an error page, a captcha) is not worth importing.
                if (!looksLikeZip(part))
                {
                    errors.Add($"{host}: not a beatmap file");
                    log($"beatmap import: {host} returned something that is not a zip ({written} bytes)");
                    continue;
                }

                string final = System.IO.Path.Combine(importFolderPath, name);
                if (File.Exists(final)) File.Delete(final);
                File.Move(part, final);
                return final;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                errors.Add($"{host}: {e.Message}");
                log($"beatmap import: {host} failed: {e.Message}");
            }
            finally
            {
                try { if (File.Exists(part)) File.Delete(part); } catch { }
            }
        }

        throw new IOException("No mirror could provide set " + setId + " (" + string.Join("; ", errors) + "). Check the number, or edit beatmap-mirrors.txt in LocalState.");
    }

    private static bool looksLikeZip(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return f.Length > 4 && f.ReadByte() == 'P' && f.ReadByte() == 'K';
        }
        catch
        {
            return false;
        }
    }

    // "123456 Artist - Title.osz" from the response when it names the file, otherwise "123456.osz".
    private static string fileNameFor(HttpResponseMessage resp, long setId)
    {
        string? name = resp.Content.Headers.ContentDisposition?.FileNameStar ?? resp.Content.Headers.ContentDisposition?.FileName;

        if (!string.IsNullOrWhiteSpace(name))
        {
            name = name.Trim('"', ' ');

            try { name = Uri.UnescapeDataString(name); } catch { }

            foreach (char c in System.IO.Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');

            if (name.Length > 150) name = name.Substring(0, 150);
            if (!name.EndsWith(".osz", StringComparison.OrdinalIgnoreCase)) name += ".osz";
            if (name.Length > 4) return name;
        }

        return setId + ".osz";
    }

    // A difficulty link (osu.ppy.sh/beatmaps/456 or /b/456) names a difficulty, but downloads work per set.
    private static async Task<long> resolveSetIdAsync(long beatmapId, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var resp = await importHttp.GetAsync($"https://catboy.best/api/v2/b/{beatmapId}", cts.Token).ConfigureAwait(false);

            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));

                if (doc.RootElement.TryGetProperty("beatmapset_id", out var p) && p.TryGetInt64(out long id) && id > 0)
                    return id;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        try
        {
            // The website redirects /b/{id} to /beatmapsets/{set}#mode/{id}.
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var resp = await importHttp.GetAsync($"https://osu.ppy.sh/b/{beatmapId}", HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            var m = Regex.Match(resp.RequestMessage?.RequestUri?.AbsolutePath ?? "", @"^/beatmapsets/(\d+)");

            if (m.Success && long.TryParse(m.Groups[1].Value, out long id))
                return id;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        throw new InvalidOperationException("Couldn't work out which beatmap set that difficulty belongs to. Use the set link (osu.ppy.sh/beatmapsets/...) instead.");
    }
}
