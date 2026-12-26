using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace UwpOsu;

// Developer mode (overlay + developer console with the diagnostic messages) and the performance monitor (FPS, CPU, memory, session time).
// Both are small XAML overlays on top of everything, created in code; they cost nothing while switched off.
public sealed partial class MainPage
{
    private readonly ConcurrentQueue<string> recentLog = new();
    private Border? perfBox, devBox, consoleBox;
    private TextBlock? perfText, devText, consoleText;
    private DispatcherTimer? overlayTimer;
    private long lastPresentCount, lastFpsTick, lastCpuTick;
    private double lastCpuSeconds, fps, cpuPercent;
    private bool cpuAvailable = true;
    private bool consoleVisible;

    // True from the moment the game thread starts until it ends (see onGameEnded).
    private bool gameRunning;

    private DispatcherTimer? sessionTimer;
    private DispatcherTimer? comboTimer;
    private long comboSince;
    private bool comboHeld;

    // The game host has finished (the in-game Exit button, or a crash). Closes the session record and quits the app:
    // without this the app stayed on a dead screen after Exit.
    private void onGameEnded(bool crashed)
    {
        if (!gameRunning) return;

        gameRunning = false;
        sessionTimer?.Stop();
        SessionLog.End();
        log("game ended (" + (crashed ? "crashed" : "exit") + "), closing the app");

        if (!crashed)
            Windows.UI.Xaml.Application.Current.Exit();
    }

    private long secretSince;
    private bool secretHeld;

    // Easter egg, the easy way in: on the launcher's main screen, hold LB + RB + X for one second. Reads the pad directly,
    // so it does not depend on the d-pad / button key events reaching the window.
    private void checkSecretCombo()
    {
        try
        {
            bool all = false;
            bool onStart = launcherActive && !gameRunning && screenStack.Count == 0 && LauncherLayer.Visibility == Visibility.Visible;

            if (onStart)
            {
                foreach (var pad in Windows.Gaming.Input.Gamepad.Gamepads)
                {
                    var b = pad.GetCurrentReading().Buttons;

                    if (b.HasFlag(Windows.Gaming.Input.GamepadButtons.LeftShoulder) &&
                        b.HasFlag(Windows.Gaming.Input.GamepadButtons.RightShoulder) &&
                        b.HasFlag(Windows.Gaming.Input.GamepadButtons.X))
                    {
                        all = true;
                        break;
                    }
                }
            }

            long now = Environment.TickCount64;

            if (!all)
            {
                secretSince = 0;
                secretHeld = false;
                return;
            }

            if (secretSince == 0) secretSince = now;

            if (!secretHeld && now - secretSince >= 1000)
            {
                secretHeld = true;
                showSecretRoom();
            }
        }
        catch
        {
        }
    }

    // Holding LB + RB + View for 0.6 s opens or closes the developer console (developer mode only), in the launcher and in game.
    private void checkConsoleCombo()
    {
        try
        {
            bool all = false;

            if (developerMode)
            {
                foreach (var pad in Windows.Gaming.Input.Gamepad.Gamepads)
                {
                    var b = pad.GetCurrentReading().Buttons;

                    if (b.HasFlag(Windows.Gaming.Input.GamepadButtons.LeftShoulder) &&
                        b.HasFlag(Windows.Gaming.Input.GamepadButtons.RightShoulder) &&
                        b.HasFlag(Windows.Gaming.Input.GamepadButtons.View))
                    {
                        all = true;
                        break;
                    }
                }
            }

            long now = Environment.TickCount64;

            if (!all)
            {
                comboSince = 0;
                comboHeld = false;
                return;
            }

            if (comboSince == 0) comboSince = now;

            if (!comboHeld && now - comboSince >= 600)
            {
                comboHeld = true;
                toggleConsole();
            }
        }
        catch
        {
        }
    }

    private bool developerMode => Prefs.GetBool("developer_mode", false);

    private bool perfMonitor => Prefs.GetBool("perf_monitor", false);

    // Called from log(): the developer console shows the most recent lines of status.txt.
    private void keepRecentLog(string line)
    {
        recentLog.Enqueue(line);
        while (recentLog.Count > 400 && recentLog.TryDequeue(out _)) { }
    }

    private Border makeOverlay(out TextBlock text, HorizontalAlignment h, VerticalAlignment v, double fontSize = 14)
    {
        text = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = fontSize,
            Foreground = new SolidColorBrush(Colors.White),
            IsHitTestVisible = false
        };

        var box = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(175, 0, 0, 0)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 7),
            Margin = new Thickness(14),
            HorizontalAlignment = h,
            VerticalAlignment = v,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = text
        };

        RootGrid.Children.Add(box);
        return box;
    }

    private void initOverlays()
    {
        try
        {
            perfBox = makeOverlay(out var pt, HorizontalAlignment.Right, VerticalAlignment.Top);
            perfText = pt;
            devBox = makeOverlay(out var dt, HorizontalAlignment.Left, VerticalAlignment.Bottom, 13);
            devText = dt;

            consoleBox = makeOverlay(out var ct, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, 12);
            consoleText = ct;
            consoleBox.Margin = new Thickness(0);
            consoleBox.CornerRadius = new CornerRadius(0);
            consoleBox.Height = 330;
            consoleBox.Background = new SolidColorBrush(Color.FromArgb(235, 6, 8, 18));
            ct.TextWrapping = TextWrapping.NoWrap;

            overlayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            overlayTimer.Tick += (_, _) => updateOverlays();
            overlayTimer.Start();

            comboTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            comboTimer.Tick += (_, _) => { checkConsoleCombo(); checkSecretCombo(); };
            comboTimer.Start();
        }
        catch (Exception e)
        {
            log("overlays failed: " + e.Message);
        }
    }

    private void toggleConsole()
    {
        if (!developerMode) return;

        consoleVisible = !consoleVisible;
        updateOverlays();
    }

    // The B button hides the developer console first (it covers the bottom of the screen in the launcher).
    private bool handleConsoleBack()
    {
        if (!consoleVisible) return false;

        consoleVisible = false;
        updateOverlays();
        return true;
    }

    private void updateOverlays()
    {
        if (perfBox == null || devBox == null || consoleBox == null) return;

        try
        {
            long now = Environment.TickCount64;

            long presents = Veldrid.D3D11.UwpDiagnostics.PresentCount;
            if (lastFpsTick != 0 && now > lastFpsTick)
                fps = (presents - lastPresentCount) * 1000.0 / (now - lastFpsTick);
            lastPresentCount = presents;
            lastFpsTick = now;

            bool perf = perfMonitor && gameRunning;
            bool dev = developerMode;

            if (perf && cpuAvailable)
            {
                try
                {
                    using var p = Process.GetCurrentProcess();
                    double cpuSeconds = p.TotalProcessorTime.TotalSeconds;

                    if (lastCpuTick != 0 && now > lastCpuTick)
                        cpuPercent = Math.Clamp((cpuSeconds - lastCpuSeconds) * 1000.0 / (now - lastCpuTick) / Environment.ProcessorCount * 100.0, 0, 100);

                    lastCpuSeconds = cpuSeconds;
                    lastCpuTick = now;
                }
                catch
                {
                    cpuAvailable = false;
                }
            }
            else
                lastCpuTick = 0; // the next sample starts fresh

            perfBox.Visibility = perf ? Visibility.Visible : Visibility.Collapsed;
            devBox.Visibility = dev ? Visibility.Visible : Visibility.Collapsed;
            consoleBox.Visibility = dev && consoleVisible ? Visibility.Visible : Visibility.Collapsed;

            if (perf)
            {
                var t = SessionLog.CurrentElapsed;
                string memory;
                try { memory = $"{mb(Windows.System.MemoryManager.AppMemoryUsage)} / {mb(Windows.System.MemoryManager.AppMemoryUsageLimit)} MB"; }
                catch { memory = "n/a"; }

                perfText!.Text = $"FPS      {fps,6:0.0}\n" +
                                 $"CPU      {(cpuAvailable ? cpuPercent.ToString("0") + " %" : "n/a"),6}\n" +
                                 $"Memory   {memory}\n" +
                                 $"Session  {(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
            }

            if (dev)
            {
                long gap = Veldrid.D3D11.UwpDiagnostics.LastPresentTick == 0 ? -1 : now - Veldrid.D3D11.UwpDiagnostics.LastPresentTick;

                devText!.Text = $"DEVELOPER  v{AppVersion.Display}  package {UpdateService.CurrentVersion}\n" +
                                $"pointer {App.PointerMode}  cursor {rawX:0},{rawY:0}\n" +
                                $"frames {presents}  last present {(gap < 0 ? "-" : gap + " ms ago")}\n" +
                                $"heap {mb((ulong)GC.GetTotalMemory(false))} MB  gc {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}\n" +
                                $"input moves {panelMoves}/{coreMoves}  presses {panelPresses}  keys {keyCount}\n" +
                                $"game running {gameRunning}  launches {SessionLog.LaunchCount}\n" +
                                "LB + RB + View (hold): developer console";
            }

            if (dev && consoleVisible)
            {
                var sb = new StringBuilder("DEVELOPER CONSOLE  (B closes, or hold LB + RB + View)\n");
                foreach (string line in recentLog.ToArray().TakeLast(21))
                    sb.Append(line.Length > 150 ? line.Substring(0, 147) + "..." : line).Append('\n');

                consoleText!.Text = sb.ToString();
            }
        }
        catch (Exception e)
        {
            log("overlay update failed: " + e.Message);
        }
    }
}
