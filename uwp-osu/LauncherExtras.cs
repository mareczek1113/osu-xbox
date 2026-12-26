using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace UwpOsu;

// Backup and restore, beatmap search, and the QR code shown when there is a new release.
public sealed partial class MainPage
{
    private void initExtras()
    {
        initSearch();
        initQr();
    }

    // ---------- backup and restore ----------

    private static string localPath => ApplicationData.Current.LocalFolder.Path;
    private static string gameFolder => System.IO.Path.Combine(localPath, "osu-framework", "osu");
    private static string backupsFolder => System.IO.Path.Combine(localPath, "backups");
    private static string restoreFolder => System.IO.Path.Combine(localPath, "restore");

    private static readonly string[] launcher_files = { "launcher-prefs.txt", "sessions.txt", "updateurl.txt", "beatmap-mirrors.txt", "pointer-mode.txt" };

    private Grid? backupScreen;
    private Button? backupNow, restoreButton;
    private TextBlock? backupStatus;
    private bool backupBusy, restoreArmed;

    private void showBackup()
    {
        if (backupScreen == null)
        {
            backupScreen = makeScreenShell("Backup and restore", "A  Select      B  Back", out var body);
            var list = new StackPanel { Width = 700, HorizontalAlignment = HorizontalAlignment.Left };

            var help = makeText(
                "A backup holds your settings, scores and collections. It does not hold beatmaps, skins or replays.\n\n" +
                "To keep it safe, download it with Device Portal's file explorer from LocalState\\backups.\n\n" +
                "To restore, upload that .zip into LocalState\\restore and press Restore. Without one, the newest backup on this console is used.",
                16, dim_text);
            help.Margin = new Thickness(0, 0, 0, 18);
            list.Children.Add(help);

            backupNow = makeButton("Back up now", 19, true);
            restoreButton = makeButton("Restore", 19);
            var back = makeButton("Back", 19);
            var row = new StackPanel { Orientation = Orientation.Horizontal };

            foreach (var b in new[] { backupNow, restoreButton, back })
            {
                b.Margin = new Thickness(0, 0, 14, 0);
                row.Children.Add(b);
            }

            list.Children.Add(row);
            backupStatus = makeText("", 17, Colors.White);
            backupStatus.Margin = new Thickness(0, 18, 0, 0);
            list.Children.Add(backupStatus);
            body.Children.Add(list);

            backupNow.Click += async (_, _) => await backUp();
            restoreButton.Click += async (_, _) => await restore();
            back.Click += (_, _) => popScreen();
        }

        restoreArmed = false;
        restoreButton!.Content = "Restore";
        backupStatus!.Text = "";
        pushScreen(backupScreen, backupNow);
    }

    // Writes a new zip and returns its path. Runs before the game starts, so the database is not open.
    private static string writeBackup(string prefix)
    {
        Directory.CreateDirectory(backupsFolder);
        string path = System.IO.Path.Combine(backupsFolder, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        string part = path + ".part";
        int count = 0;

        using (var zip = new ZipArchive(File.Create(part), ZipArchiveMode.Create))
        {
            void add(string file, string name)
            {
                using var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var to = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                from.CopyTo(to);
                count++;
            }

            if (Directory.Exists(gameFolder))
            {
                foreach (string f in Directory.GetFiles(gameFolder))
                {
                    string name = System.IO.Path.GetFileName(f);
                    if (isGameFile(name)) add(f, "game/" + name);
                }
            }

            foreach (string name in launcher_files)
            {
                string f = System.IO.Path.Combine(localPath, name);
                if (File.Exists(f)) add(f, "launcher/" + name);
            }
        }

        if (count == 0)
        {
            File.Delete(part);
            throw new InvalidOperationException("There is nothing to back up yet.");
        }

        File.Move(part, path, true);
        return path;
    }

    private static bool isGameFile(string name) =>
        name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
        || name.Equals("client.realm", StringComparison.OrdinalIgnoreCase)
        || name.Equals("collection.db", StringComparison.OrdinalIgnoreCase);

    private async Task backUp()
    {
        if (backupBusy) return;
        backupBusy = true;
        backupStatus!.Text = "Backing up...";

        try
        {
            string path = await Task.Run(() => writeBackup("osu-backup"));
            backupStatus.Text = $"Saved {System.IO.Path.GetFileName(path)} in LocalState\\backups.";
            log("backup written: " + path);
        }
        catch (Exception e)
        {
            log("backup failed: " + e);
            backupStatus.Text = "Backup failed: " + e.Message;
        }
        finally
        {
            backupBusy = false;
        }
    }

    private static string? newestBackup()
    {
        foreach (string folder in new[] { restoreFolder, backupsFolder })
        {
            if (!Directory.Exists(folder)) continue;

            var newest = new DirectoryInfo(folder).GetFiles("*.zip")
                                                  .Where(f => !f.Name.StartsWith("before-restore", StringComparison.OrdinalIgnoreCase))
                                                  .OrderByDescending(f => f.LastWriteTimeUtc)
                                                  .FirstOrDefault();
            if (newest != null) return newest.FullName;
        }

        return null;
    }

    private async Task restore()
    {
        if (backupBusy) return;

        Directory.CreateDirectory(restoreFolder);
        string? source = newestBackup();

        if (source == null)
        {
            backupStatus!.Text = "No backup found. Upload one into LocalState\\restore.";
            return;
        }

        // Restoring replaces data, so it takes a second press.
        if (!restoreArmed)
        {
            restoreArmed = true;
            restoreButton!.Content = "Press again to restore";
            backupStatus!.Text = $"This replaces your settings and scores with {System.IO.Path.GetFileName(source)}.";
            return;
        }

        restoreArmed = false;
        backupBusy = true;
        backupStatus!.Text = "Restoring...";

        try
        {
            await Task.Run(() => unpackBackup(source));
            Prefs.Reload();
            SessionLog.Reload();
            log("backup restored: " + source);
            backupStatus.Text = "Restored. osu! will close now. Open it again from My games & apps.";
            await Task.Delay(4000);
            Windows.UI.Xaml.Application.Current.Exit();
        }
        catch (Exception e)
        {
            log("restore failed: " + e);
            backupStatus.Text = "Restore failed: " + e.Message;
            restoreButton!.Content = "Restore";
        }
        finally
        {
            backupBusy = false;
        }
    }

    private static void unpackBackup(string source)
    {
        using var zip = ZipFile.OpenRead(source);

        // Only the expected file names are written, whatever else the zip holds.
        var wanted = new List<(ZipArchiveEntry entry, string target)>();

        foreach (var entry in zip.Entries)
        {
            string name = entry.Name;

            if (entry.FullName == "game/" + name && isGameFile(name))
                wanted.Add((entry, System.IO.Path.Combine(gameFolder, name)));
            else if (entry.FullName == "launcher/" + name && launcher_files.Contains(name))
                wanted.Add((entry, System.IO.Path.Combine(localPath, name)));
        }

        if (wanted.Count == 0)
            throw new InvalidDataException("That zip is not an osu! backup.");

        try { writeBackup("before-restore"); }
        catch (InvalidOperationException) { } // nothing to keep on a fresh install

        Directory.CreateDirectory(gameFolder);

        // Unpack everything first, so a damaged zip changes nothing.
        foreach (var (entry, target) in wanted)
            entry.ExtractToFile(target + ".restoring", true);

        foreach (var (_, target) in wanted)
            File.Move(target + ".restoring", target, true);

        // The safety copy made for updates must not put old files back over the restored ones.
        string pending = System.IO.Path.Combine(UpdateService.BackupFolder, "pending.txt");
        if (File.Exists(pending)) File.Delete(pending);
    }

    // ---------- beatmap search ----------

    private Grid? searchScreen;
    private StackPanel? searchRows;
    private TextBlock? searchStatus;
    private Button? searchBack;
    private bool searching;

    private void initSearch()
    {
        LinkBox.PlaceholderText = "Song name, beatmap link or set number";
        LinkDownloadButton.Content = "Search / Download";
    }

    private bool handleSearchBack()
    {
        if (searchScreen == null || searchScreen.Visibility != Visibility.Visible) return false;

        searchScreen.Visibility = Visibility.Collapsed;
        ImportLayer.Visibility = Visibility.Visible;
        LinkDownloadButton.Focus(FocusState.Programmatic);
        return true;
    }

    private async Task searchBeatmaps(string query)
    {
        if (searching) return;
        searching = true;
        setImportStatus("Searching...");

        try
        {
            var results = await findSetsAsync(query);

            // The player left the import screen while waiting.
            if (ImportLayer.Visibility != Visibility.Visible) return;

            if (results.Count == 0)
            {
                setImportStatus("Nothing found for that. Try a shorter name.");
                return;
            }

            setImportStatus("");
            showSearchResults(query, results);
        }
        catch (Exception e)
        {
            log("beatmap search failed: " + e.Message);
            setImportStatus("Search failed. Check the connection, or paste a beatmap link instead.");
        }
        finally
        {
            searching = false;
        }
    }

    private static async Task<List<(long id, string title)>> findSetsAsync(string query)
    {
        string q = Uri.EscapeDataString(query);
        Exception? last = null;

        foreach (string url in new[] { $"https://catboy.best/api/v2/search?q={q}&limit=25", $"https://osu.direct/api/v2/search?q={q}&amount=25" })
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var resp = await importHttp.GetAsync(url, cts.Token);
                resp.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));

                var list = new List<(long, string)>();

                foreach (var set in doc.RootElement.EnumerateArray())
                {
                    if (!set.TryGetProperty("id", out var i) || !i.TryGetInt64(out long id)) continue;
                    if (set.TryGetProperty("nsfw", out var n) && n.ValueKind == JsonValueKind.True) continue;

                    string text(string name) => set.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

                    list.Add((id, $"{text("artist")} - {text("title")}   (mapped by {text("creator")})"));
                }

                return list;
            }
            catch (Exception e)
            {
                last = e;
            }
        }

        throw last!;
    }

    private void showSearchResults(string query, List<(long id, string title)> results)
    {
        if (searchScreen == null)
        {
            searchScreen = makeScreenShell("Search results", "A  Download      B  Back      D-pad  Scroll", out var body);
            searchRows = new StackPanel();
            searchStatus = makeText("", 15, dim_text);

            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            body.Children.Add(searchStatus);

            var scroll = new ScrollViewer { Content = searchRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false };
            Grid.SetRow(scroll, 1);
            body.Children.Add(scroll);
        }

        searchStatus!.Text = $"{results.Count} result(s) for \"{query}\"";
        searchRows!.Children.Clear();
        searchBack = null;

        foreach (var (id, title) in results)
        {
            var b = makeButton(title, 17);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 0, 0, 6);
            b.Click += async (_, _) =>
            {
                handleSearchBack();
                await importFromText(id.ToString());
            };
            searchRows.Children.Add(b);
            searchBack ??= b;
        }

        ImportLayer.Visibility = Visibility.Collapsed;
        searchScreen.Visibility = Visibility.Visible;
        searchScreen.UpdateLayout();
        searchBack?.Focus(FocusState.Programmatic);
    }

    // ---------- QR code ----------

    // https://github.com/mareczek1113/osu-xbox/releases
    private static readonly string[] releases_qr =
    {
        "111111100011101000011101001111111",
        "100000100101100110101110001000001",
        "101110101000101100000110001011101",
        "101110101011100100100010101011101",
        "101110101010101110001101001011101",
        "100000101110100001110000101000001",
        "111111101010101010101010101111111",
        "000000001100101010111100000000000",
        "101111100101110011010001001111100",
        "111010011001011001111101001101111",
        "100101110111011111001100111010110",
        "111111010101010101101110111011111",
        "001010100001001110011011110111011",
        "110101011110010100100011011000111",
        "101000111000100110001010011111010",
        "011011000101101100000100011101100",
        "100010110010100111000010110111001",
        "101110010110110000111101001101101",
        "010010101010100110101000101110110",
        "001010001110110000011110000111111",
        "010010100100101000110010100111011",
        "100011000100010110001101001001101",
        "101101111110010001110000110101110",
        "100111001101110010011111111110110",
        "101010111110110001010010111110000",
        "000000001101111011010101100010101",
        "111111100110010111001111101010100",
        "100000101101101111101111100011111",
        "101110101111011110010010111111000",
        "101110101000000101100011110011011",
        "101110101110110111101010001101100",
        "100000100010101100110111011011100",
        "111111101011000101000011111101010",
    };

    private FrameworkElement? launcherQr, centreQr;

    private static FrameworkElement makeQr()
    {
        const int module = 3;
        const int quiet = 4 * module;
        int size = releases_qr.Length * module + quiet * 2;

        var canvas = new Canvas { Width = size, Height = size, Background = new SolidColorBrush(Colors.White) };
        var black = new SolidColorBrush(Colors.Black);

        for (int y = 0; y < releases_qr.Length; y++)
        {
            for (int x = 0; x < releases_qr[y].Length; x++)
            {
                if (releases_qr[y][x] != '1') continue;

                var r = new Rectangle { Width = module, Height = module, Fill = black };
                Canvas.SetLeft(r, quiet + x * module);
                Canvas.SetTop(r, quiet + y * module);
                canvas.Children.Add(r);
            }
        }

        return canvas;
    }

    private void initQr()
    {
        launcherQr = makeQr();
        launcherQr.HorizontalAlignment = HorizontalAlignment.Right;
        launcherQr.VerticalAlignment = VerticalAlignment.Center;
        launcherQr.Margin = new Thickness(0, 0, 24, 0);
        launcherQr.Visibility = Visibility.Collapsed;
        LauncherLayer.Children.Add(launcherQr);

        centreQr = makeQr();
        centreQr.Margin = new Thickness(12, 0, 0, 0);
        centreQr.Visibility = Visibility.Collapsed;
        (CentreBackButton.Parent as Panel)?.Children.Add(centreQr);
    }
}
