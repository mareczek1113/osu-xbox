using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace UwpOsu;

// The Update centre: installed / latest version, release notes, check + install with progress, and information about the console.
public sealed partial class MainPage
{
    private UpdateCheckResult? lastCheckResult;
    private bool centreBusy, centreInstalling;
    private CancellationTokenSource? centreCts;

    private void initCentre()
    {
        CentreButton.Click += (_, _) => showCentre();
        CentreBackButton.Click += (_, _) => closeCentre();
        CentreCheckButton.Click += async (_, _) => await centreCheck();
        CentreInstallButton.Click += async (_, _) => await centreInstall();
        addFocusBorder(CentreButton);
        addFocusBorder(CentreBackButton);
        addFocusBorder(CentreCheckButton);
        addFocusBorder(CentreInstallButton);
    }

    // The B button / back request while the centre is open. Not while a package is being installed.
    private bool handleCentreBack()
    {
        if (CentreLayer.Visibility != Visibility.Visible)
            return false;

        if (!centreInstalling)
            closeCentre();

        return true;
    }

    private void showCentre()
    {
        LauncherLayer.Visibility = Visibility.Collapsed;
        CentreLayer.Visibility = Visibility.Visible;
        CentreInstalledText.Text = $"v{AppVersion.Display}   (package {UpdateService.CurrentVersion})";
        CentreInstallButton.Content = "Install update";

        fillConsoleInfo();

        if (lastCheckResult != null)
            showCentreResult(lastCheckResult);
        else
            _ = centreCheck();

        CentreCheckButton.Focus(FocusState.Programmatic);
    }

    private void closeCentre()
    {
        centreCts?.Cancel();
        CentreLayer.Visibility = Visibility.Collapsed;
        LauncherLayer.Visibility = Visibility.Visible;

        // Keep the launcher's own buttons in step with what the centre found.
        if (lastCheckResult?.State == UpdateState.Available && lastCheckResult.Info != null)
        {
            pendingUpdate = lastCheckResult.Info;
            showUpdateAvailable(lastCheckResult.Info);
        }

        HintText.Text = "A  Select";
        CentreButton.Focus(FocusState.Programmatic);
    }

    // ---------- updates ----------

    private async Task centreCheck()
    {
        if (centreBusy) return;
        centreBusy = true;
        CentreCheckButton.IsEnabled = false;
        CentreInstallButton.Visibility = Visibility.Collapsed;
        CentreStatusText.Text = "Checking for updates...";
        CentreProgressText.Text = "";
        CentreBar.IsIndeterminate = true;

        try
        {
            centreCts = CancellationTokenSource.CreateLinkedTokenSource(launcherCts.Token);
            var result = await UpdateService.CheckAsync(centreCts.Token);
            lastCheckResult = result;
            log($"update centre check: {result.State}" + (result.Info != null ? $", latest {result.Info.DisplayVersion} ({result.Info.Version}), installed {UpdateService.CurrentVersion}" : "") + (result.Error != null ? $", error: {result.Error}" : ""));
            showCentreResult(result);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            CentreStatusText.Text = "Couldn't check for updates";
            CentreProgressText.Text = e.Message;
        }
        finally
        {
            centreBusy = false;
            CentreBar.IsIndeterminate = false;
            CentreCheckButton.IsEnabled = true;
        }
    }

    private void showCentreResult(UpdateCheckResult result)
    {
        CentreBar.IsIndeterminate = false;
        CentreBar.Value = 0;
        CentreProgressText.Text = "";
        CentreInstallButton.Visibility = Visibility.Collapsed;
        CentreNotesText.Text = cleanNotes(result.Info?.Notes, result.Info != null);

        switch (result.State)
        {
            case UpdateState.Available:
                CentreLatestText.Text = $"v{result.Info!.DisplayVersion}   (newer)";
                CentreStatusText.Text = "Update available";
                CentreProgressText.Text = result.Info.Size > 0 ? "Download size " + fmtBytes(result.Info.Size) + ". Your settings and scores are kept." : "Your settings and scores are kept.";
                CentreInstallButton.Visibility = Visibility.Visible;
                CentreInstallButton.IsEnabled = true;
                CentreInstallButton.Focus(FocusState.Programmatic);
                break;

            case UpdateState.UpToDate:
                CentreLatestText.Text = $"v{result.Info!.DisplayVersion}";
                CentreStatusText.Text = "You're up to date";
                break;

            case UpdateState.NotConfigured:
                CentreLatestText.Text = "-";
                CentreStatusText.Text = "Update checks are off";
                CentreProgressText.Text = "Remove the word off from updateurl.txt to turn them on.";
                break;

            default:
                CentreLatestText.Text = "Unknown";
                CentreStatusText.Text = "Couldn't check for updates";
                CentreProgressText.Text = result.Error ?? "";
                break;
        }
    }

    private async Task centreInstall()
    {
        var info = lastCheckResult?.Info;
        if (info == null || centreBusy) return;

        centreBusy = true;
        CentreInstallButton.IsEnabled = false;
        CentreCheckButton.IsEnabled = false;

        try
        {
            centreCts = CancellationTokenSource.CreateLinkedTokenSource(launcherCts.Token);
            CentreBar.IsIndeterminate = false;
            CentreBar.Value = 0;
            CentreStatusText.Text = $"Downloading v{info.DisplayVersion}";

            string path = await UpdateService.DownloadAsync(info, p => ui(() =>
            {
                CentreBar.Value = p;
                CentreProgressText.Text = info.Size > 0 ? $"{(int)(p * 100)}%   {fmtBytes(info.Size * p)} of {fmtBytes(info.Size)}" : $"{(int)(p * 100)}%";
            }), centreCts.Token);
            log("update downloaded: " + path);

            centreInstalling = true;
            CentreStatusText.Text = "Installing update";
            CentreProgressText.Text = "Your settings and scores are kept. Do not turn off your console. osu! closes when this finishes, then open it again from My games & apps.";
            CentreBar.Value = 0;

            await UpdateService.BackupUserDataAsync(log);
            bool registered = await UpdateService.InstallAsync(path, p => ui(() => CentreBar.Value = p));
            log($"update staged (registered now: {registered})");

            CentreStatusText.Text = "Update ready";
            CentreProgressText.Text = "osu! is closing to finish the update. Open it again from My games & apps in a minute.";
            CentreBar.Value = 1;
            await System.Threading.Tasks.Task.Delay(5000);
            Windows.UI.Xaml.Application.Current.Exit();
        }
        catch (OperationCanceledException)
        {
            CentreStatusText.Text = "Update cancelled";
            CentreBar.Value = 0;
            CentreInstallButton.IsEnabled = true;
        }
        catch (Exception e)
        {
            log("update failed: " + e);
            CentreStatusText.Text = "Update failed";
            CentreProgressText.Text = friendlyError(e, info);
            CentreBar.Value = 0;
            CentreInstallButton.Content = "Try again";
            CentreInstallButton.IsEnabled = true;
            CentreInstallButton.Focus(FocusState.Programmatic);
        }
        finally
        {
            centreBusy = false;
            centreInstalling = false;
            CentreCheckButton.IsEnabled = true;
        }
    }

    // GitHub release text is markdown; show it as plain text.
    private static string cleanNotes(string? markdown, bool haveRelease)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return haveRelease ? "No release notes were published for this version." : "";

        var sb = new StringBuilder();

        foreach (string raw in markdown.Replace("\r", "").Split('\n'))
        {
            string line = raw.TrimEnd();
            string t = line.TrimStart();

            if (t.StartsWith("#"))
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(t.TrimStart('#').Trim().ToUpperInvariant()).Append('\n');
                continue;
            }

            if (t.StartsWith("- ") || t.StartsWith("* "))
                line = "\u2022 " + t.Substring(2);

            sb.Append(line.Replace("**", "").Replace("`", "")).Append('\n');
        }

        return sb.ToString().Trim();
    }

    private static string fmtBytes(double bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;

        while (bytes >= 1024 && i < units.Length - 1)
        {
            bytes /= 1024;
            i++;
        }

        return i <= 1 ? $"{bytes:0} {units[i]}" : $"{bytes:0.#} {units[i]}";
    }

    // ---------- console information ----------

    private TextBlock addInfoRow(string label, string value)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var l = new TextBlock { Text = label, FontFamily = new FontFamily("Segoe UI"), FontSize = 15, Foreground = new SolidColorBrush(Color.FromArgb(255, 197, 182, 230)) };
        var v = new TextBlock { Text = value, FontFamily = new FontFamily("Segoe UI"), FontSize = 15, Foreground = new SolidColorBrush(Colors.White), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1);
        row.Children.Add(l);
        row.Children.Add(v);
        ConsoleRows.Children.Add(row);
        return v;
    }

    private void addInfoHeading(string text)
    {
        ConsoleRows.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Segoe UI"),
            FontWeight = Windows.UI.Text.FontWeights.SemiBold,
            FontSize = 17,
            Foreground = new SolidColorBrush(pink),
            Margin = new Thickness(0, ConsoleRows.Children.Count == 0 ? 0 : 12, 0, 6)
        });
    }

    private static string safe(Func<string> get)
    {
        try
        {
            string s = get();
            return string.IsNullOrWhiteSpace(s) ? "Not available" : s;
        }
        catch
        {
            return "Not available";
        }
    }

    private async void fillConsoleInfo()
    {
        try
        {
            ConsoleRows.Children.Clear();

            addInfoHeading("Console");
            addInfoRow("Model", safe(() =>
            {
                var d = new Windows.Security.ExchangeActiveSyncProvisioning.EasClientDeviceInformation();
                string name = d.SystemProductName, sku = d.SystemSku, maker = d.SystemManufacturer;
                string s = !string.IsNullOrWhiteSpace(name) ? name : !string.IsNullOrWhiteSpace(sku) ? sku : d.FriendlyName;
                if (!string.IsNullOrWhiteSpace(maker) && !s.Contains(maker, StringComparison.OrdinalIgnoreCase)) s = maker + " " + s;
                if (!string.IsNullOrWhiteSpace(sku) && !string.Equals(sku, name, StringComparison.OrdinalIgnoreCase)) s += $" ({sku})";
                return s;
            }));
            addInfoRow("System", safe(() =>
            {
                var info = Windows.System.Profile.AnalyticsInfo.VersionInfo;
                string version = info.DeviceFamilyVersion;
                if (ulong.TryParse(version, out ulong n))
                    version = $"{(n >> 48) & 0xFFFF}.{(n >> 32) & 0xFFFF}.{(n >> 16) & 0xFFFF}.{n & 0xFFFF}";
                return $"{info.DeviceFamily}  {version}";
            }));
            addInfoRow("Processor", safe(() => $"{Environment.ProcessorCount} logical cores, {Windows.ApplicationModel.Package.Current.Id.Architecture}"));
            addInfoRow("Display", safe(() =>
            {
                var di = Windows.Graphics.Display.DisplayInformation.GetForCurrentView();
                string res = $"{di.ScreenWidthInRawPixels} x {di.ScreenHeightInRawPixels}";

                try
                {
                    var mode = Windows.Graphics.Display.Core.HdmiDisplayInformation.GetForCurrentView().GetCurrentDisplayMode();
                    res = $"{mode.ResolutionWidthInRawPixels} x {mode.ResolutionHeightInRawPixels} at {mode.RefreshRate:0.##} Hz";
                }
                catch
                {
                    // Not an Xbox / no HDMI information: the screen size above is shown.
                }

                return res;
            }));

            addInfoHeading("Memory");
            addInfoRow("osu! is using", safe(() => $"{fmtBytes(Windows.System.MemoryManager.AppMemoryUsage)}  ({Windows.System.MemoryManager.AppMemoryUsageLevel})"));
            addInfoRow("Available to apps", safe(() => fmtBytes(Windows.System.MemoryManager.AppMemoryUsageLimit)));

            addInfoHeading("Storage");
            var freeText = addInfoRow("Free space", "Reading...");
            var dataText = addInfoRow("osu! data", "Calculating...");
            addInfoRow("Safety copy", safe(UpdateService.DescribeBackup));

            addInfoHeading("osu! Xbox");
            addInfoRow("Version", $"v{AppVersion.Display}");
            addInfoRow("Package", safe(() => Windows.ApplicationModel.Package.Current.Id.Version is var v ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}" : ""));
            addInfoRow("Installed", safe(() => Windows.ApplicationModel.Package.Current.InstalledDate.LocalDateTime.ToString("d MMM yyyy HH:mm")));
            addInfoRow("Updates keep", "Settings, scores, collections and beatmaps");

            _ = Task.Run(() =>
            {
                string text;
                try
                {
                    long sum = 0;
                    bool partial = false;
                    var sw = Stopwatch.StartNew();
                    string dir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "osu-framework");

                    if (Directory.Exists(dir))
                    {
                        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
                        {
                            sum += f.Length;
                            if (sw.ElapsedMilliseconds > 8000) { partial = true; break; }
                        }
                    }

                    text = (partial ? "more than " : "") + fmtBytes(sum);
                }
                catch
                {
                    text = "Not available";
                }

                ui(() => dataText.Text = text);
            });

            try
            {
                var props = await ApplicationData.Current.LocalFolder.Properties.RetrievePropertiesAsync(new[] { "System.FreeSpace", "System.Capacity" });
                ulong free = props.TryGetValue("System.FreeSpace", out var f) && f is ulong fu ? fu : 0;
                ulong cap = props.TryGetValue("System.Capacity", out var c) && c is ulong cu ? cu : 0;
                freeText.Text = free > 0 ? (cap > 0 ? $"{fmtBytes(free)} free of {fmtBytes(cap)}" : fmtBytes(free) + " free") : "Not available";
            }
            catch
            {
                freeText.Text = "Not available";
            }
        }
        catch (Exception e)
        {
            log("console info failed: " + e.Message);
        }
    }
}
