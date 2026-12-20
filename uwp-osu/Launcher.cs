using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Shapes;

namespace UwpOsu;

// The launcher shown before the game starts: checks for an update, installs it if wanted, then hands over to the game (start()).
public sealed partial class MainPage
{
    // True while the launcher is up (also read by the pointer code so the system pointer stays visible for the mouse).
    private bool launcherActive = true;
    private bool gameLaunched;
    private UpdateInfo? pendingUpdate;
    private readonly CancellationTokenSource launcherCts = new();
    private Storyboard? beatStoryboard;
    private readonly System.Collections.Generic.List<Bubble> bubbleList = new();
    private EventHandler<object>? bubbleRender;
    private long lastBubbleTick;
    private Action? hideSystemPointerNow;


    // Crash guard: a fatal XAML error kills the process without any managed exception, so each risky step writes a marker first.
    // If the next start finds a marker, that step crashed the app: it is added to launcher-skip.txt and left out from then on
    // (delete launcher-skip.txt in LocalState to try it again).
    private readonly System.Collections.Generic.HashSet<string> skipStages = new();
    private string stageFile => System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "launcher-stage.txt");
    private string skipFile => System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "launcher-skip.txt");

    private void loadStageGuard()
    {
        try
        {
            if (File.Exists(skipFile))
                foreach (string s in File.ReadAllLines(skipFile))
                    if (s.Trim().Length > 0) skipStages.Add(s.Trim());

            if (File.Exists(stageFile))
            {
                string crashed = File.ReadAllText(stageFile).Trim();
                File.Delete(stageFile);

                if (crashed.Length > 0 && skipStages.Add(crashed))
                {
                    File.AppendAllText(skipFile, crashed + "\n");
                    log($"launcher: the previous run crashed in step '{crashed}', skipping it from now on");
                }
            }
        }
        catch (Exception e)
        {
            log("launcher stage guard failed: " + e.Message);
        }
    }

    private bool enterStage(string name)
    {
        if (skipStages.Contains(name))
        {
            log($"launcher: step '{name}' skipped (it crashed before)");
            return false;
        }

        try { File.WriteAllText(stageFile, name); } catch { }
        log("launcher: step " + name);
        return true;
    }

    private void leaveStage()
    {
        try { File.Delete(stageFile); } catch { }
    }

    private Color pink = Color.FromArgb(255, 255, 102, 170);

    private void initLauncher()
    {
        VersionText.Text = "v" + AppVersion.Display;
        PlayButton.Click += (_, _) => launchGame();
        UpdateButton.Click += async (_, _) => await runUpdate();
        PlayButton.GotFocus += (_, _) => PlayButton.BorderBrush = new SolidColorBrush(Colors.White);
        PlayButton.LostFocus += (_, _) => PlayButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
        UpdateButton.GotFocus += (_, _) => UpdateButton.BorderBrush = new SolidColorBrush(Colors.White);
        UpdateButton.LostFocus += (_, _) => UpdateButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
        UpdateService.RestoreAfterUpdateIfNeeded(log);
        initImport();
        initCentre();
        initOverlays();
        overlayCount = 3; // performance, developer and console boxes: screens are inserted below them
        initScreens();
    }

    private string okFile => System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "launcher-ok.txt");

    private async void runLauncher()
    {
        try
        {
            log("launcher: loaded");
            loadStageGuard();
            initLauncher();
            log("launcher: initialised");
            setStatus("Checking for updates", "", true);
            HintText.Text = "";

            // Until one run has made it all the way to the game, give each risky step a moment to show whether it crashes the app.
            int settle = File.Exists(okFile) ? 0 : 1200;

            if (enterStage("anim-beat"))
            {
                startBeat();
                if (settle > 0) await Task.Delay(settle);
                leaveStage();
            }

            if (enterStage("anim-bubbles"))
            {
                startBubbles();
                if (settle > 0) await Task.Delay(settle);
                leaveStage();
            }

            await Task.Delay(300);

            UpdateCheckResult result;
            if (enterStage("update-check"))
            {
                result = await UpdateService.CheckAsync(launcherCts.Token);
                leaveStage();
            }
            else
                result = new UpdateCheckResult { State = UpdateState.Failed, Error = "Update check is switched off because it crashed the app before." };

            lastCheckResult = result; log($"update check: {result.State}" + (result.Info != null ? $", feed version {result.Info.Version}, installed {UpdateService.CurrentVersion}" : "") + (result.Error != null ? $", error: {result.Error}" : ""));

            switch (result.State)
            {
                case UpdateState.Available:
                    pendingUpdate = result.Info;
                    showUpdateAvailable(result.Info!);
                    break;

                case UpdateState.UpToDate:
                    await autoPlay("You're up to date", "osu! v" + AppVersion.Display, 3500);
                    break;

                case UpdateState.NotConfigured:
                    await autoPlay("Ready to play", "Update checks are off. Remove the word off from updateurl.txt to turn them on.", 3500);
                    break;

                default:
                    await autoPlay("Couldn't check for updates", result.Error ?? "You can still play the installed version.", 2600);
                    break;
            }
        }
        catch (Exception e)
        {
            log("launcher failed: " + e);
            launchGame();
        }
    }

    // After the update check the launcher waits for the player: Play, Import (and Update when there is one). It never starts the game by itself.
    private Task autoPlay(string status, string detail, int delayMs)
    {
        setStatus(status, detail, false);
        Bar.IsIndeterminate = false;
        Bar.Value = 1;
        showButtons(false);
        HintText.Text = "A  Select";
        PlayButton.Focus(FocusState.Programmatic);
        return Task.CompletedTask;
    }

    private void showUpdateAvailable(UpdateInfo info)
    {
        string size = info.Size > 0 ? $" ({info.Size / (1024 * 1024)} MB)" : "";
        string notes = "";

        if (!string.IsNullOrWhiteSpace(info.Notes))
        {
            string firstLine = info.Notes!.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries)[0].Trim();
            notes = "\n" + (firstLine.Length > 120 ? firstLine.Substring(0, 117) + "..." : firstLine);
        }

        if (Prefs.GetBool("update_force", false))
            notes += "\nThe last update wasn't applied by the console, so osu! will now close itself to install it.";

        setStatus("Update available", $"v{AppVersion.Display}  →  v{info.DisplayVersion}{size}{notes}", false);
        Bar.IsIndeterminate = false;
        Bar.Value = 0;
        showButtons(true);
        HintText.Text = "A  Select";
        UpdateButton.Focus(FocusState.Programmatic);
    }

    private async Task runUpdate()
    {
        var info = pendingUpdate;
        if (info == null) return;

        try
        {
            ButtonRow.Visibility = Visibility.Collapsed;
            HintText.Text = "";
            Bar.IsIndeterminate = false;
            Bar.Value = 0;
            setStatus("Downloading update", $"v{info.DisplayVersion}", false);

            string path = await UpdateService.DownloadAsync(info, p => ui(() => { Bar.Value = p; DetailText.Text = $"v{info.DisplayVersion}  ·  {(int)(p * 100)}%"; }), launcherCts.Token);
            log("update downloaded: " + path);

            setStatus("Installing update", "Do not turn off your console. osu! closes when this finishes, then open it again from My games & apps.", false);
            Bar.Value = 0;

            await UpdateService.BackupUserDataAsync(log);
            bool force = Prefs.GetBool("update_force", true); // the deferred way did not apply on the console (v1.1.6), so closing the app and installing now is the default
            log($"update install starting ({(force ? "close the app and install now" : "stage, register when the app closes")}), installed {UpdateService.CurrentVersion}");
            bool registered = await UpdateService.InstallAsync(path, p => ui(() => Bar.Value = p), force);
            log($"update staged (registered now: {registered})");

            // The update is staged; it registers when the app closes (exit below), so the app is never force-killed mid-install.
            setStatus("Update ready", "osu! is closing to finish the update. Open it again from My games & apps in a minute.", false);
            Bar.Value = 1;
            await System.Threading.Tasks.Task.Delay(5000);
            Windows.UI.Xaml.Application.Current.Exit();
        }
        catch (Exception e)
        {
            log("update failed: " + e);
            setStatus("Update failed", friendlyError(e, info), false);
            Bar.Value = 0;
            UpdateButton.Content = "Try again";
            showButtons(true);
            HintText.Text = "A  Select";
            UpdateButton.Focus(FocusState.Programmatic);
        }
    }

    private static string friendlyError(Exception e, UpdateInfo info)
    {
        string path = System.IO.Path.Combine(UpdateService.UpdatesFolder, $"osu-xbox-{info.Version}.appx");

        if (e is UnauthorizedAccessException || e.Message.Contains("0x80070005") || e.Message.Contains("Access is denied", StringComparison.OrdinalIgnoreCase))
            return "This console doesn't let the app install itself. The package was saved to " + path + " — install it from the Device Portal instead.";

        return e.Message.Length > 200 ? e.Message.Substring(0, 197) + "..." : e.Message;
    }

    private void showButtons(bool withUpdate)
    {
        ButtonRow.Visibility = Visibility.Visible;
        UpdateButton.Visibility = withUpdate ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.Content = withUpdate ? "Play anyway" : "Play";
    }

    private void setStatus(string status, string detail, bool indeterminate)
    {
        StatusText.Text = status;
        DetailText.Text = detail;
        Bar.IsIndeterminate = indeterminate;
    }

    // Marshals to the UI thread; download/install progress arrives from other threads.
    private void ui(Action action)
    {
        if (Dispatcher.HasThreadAccess)
            action();
        else
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => action());
    }

    // The A that finishes the secret code would otherwise also "press" the focused Play button.
    private long suppressPlayUntil;

    private void launchGame()
    {
        if (gameLaunched) return;
        if (Environment.TickCount64 < suppressPlayUntil) return;
        gameLaunched = true;
        launcherActive = false;
        launcherCts.Cancel();

        stopLauncherAnimations();
        LauncherLayer.Visibility = Visibility.Collapsed;
        hideSystemPointerNow?.Invoke();

        try { Focus(FocusState.Programmatic); } catch { }

        log("launcher done, starting game");
        try { File.WriteAllText(okFile, "ok"); } catch { }

        while (screenStack.Count > 0) popScreen();
        LauncherLayer.Visibility = Visibility.Collapsed;

        SessionLog.Begin();
        gameRunning = true;
        sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        sessionTimer.Tick += (_, _) => SessionLog.Tick();
        sessionTimer.Start();

        start();
    }

    // The osu! logo "beats" like in the game, bubbles drift upwards. All of it stops when the game starts so it costs nothing while playing.
    private void startBeat()
    {
        try
        {
            var beat = new Storyboard { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
            foreach (string axis in new[] { "ScaleX", "ScaleY" })
            {
                var a = new DoubleAnimation { From = 1.0, To = 1.05, Duration = new Duration(TimeSpan.FromMilliseconds(430)), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
                Storyboard.SetTarget(a, LogoScale);
                Storyboard.SetTargetProperty(a, axis);
                beat.Children.Add(a);
            }
            beat.Begin();
            beatStoryboard = beat;
        }
        catch (Exception e)
        {
            log("launcher beat animation failed: " + e.Message);
        }
    }

    // The bubbles are moved by hand once per rendered frame instead of with XAML storyboards: the storyboard version crashed the app
    // inside Windows.UI.Xaml.dll (stowed exception 0xc000027b) before the launcher could show.
    private sealed class Bubble
    {
        public readonly TranslateTransform Move = new();
        public double Y, SpeedPerSecond, Range;
    }

    private void startBubbles()
    {
        try
        {
            var rng = new Random(7);
            double w = 960, h = 540;

            for (int i = 0; i < 14; i++)
            {
                double size = 24 + rng.NextDouble() * 90;
                byte alpha = (byte)(14 + rng.Next(0, 26));
                double range = h + size + 60;

                var bubble = new Bubble { Range = range, SpeedPerSecond = range / (14 + rng.NextDouble() * 16), Y = -rng.NextDouble() * range };
                bubble.Move.Y = bubble.Y;

                var dot = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = new SolidColorBrush(Color.FromArgb(alpha, 255, 102, 170)),
                    RenderTransform = bubble.Move
                };

                Canvas.SetLeft(dot, rng.NextDouble() * w);
                Canvas.SetTop(dot, h + 20);
                Bubbles.Children.Add(dot);
                bubbleList.Add(bubble);
            }

            lastBubbleTick = Environment.TickCount64;
            bubbleRender = (_, _) => moveBubbles();
            CompositionTarget.Rendering += bubbleRender;
        }
        catch (Exception e)
        {
            log("launcher animations failed: " + e.Message);
        }
    }

    private void moveBubbles()
    {
        long now = Environment.TickCount64;
        double dt = Math.Min((now - lastBubbleTick) / 1000.0, 0.1);
        lastBubbleTick = now;

        foreach (var b in bubbleList)
        {
            b.Y -= b.SpeedPerSecond * dt;
            if (b.Y < -b.Range) b.Y += b.Range;
            b.Move.Y = b.Y;
        }
    }

    private void stopLauncherAnimations()
    {
        try { beatStoryboard?.Stop(); } catch { }

        if (bubbleRender != null)
        {
            try { CompositionTarget.Rendering -= bubbleRender; } catch { }
            bubbleRender = null;
        }

        bubbleList.Clear();
        Bubbles.Children.Clear();
    }
}