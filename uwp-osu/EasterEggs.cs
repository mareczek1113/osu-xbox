using System;
using System.Collections.Generic;
using System.Diagnostics;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace UwpOsu;

// The hidden secret room: opened on the launcher with the old cheat code, holds two small games. Playing well unlocks a secret launcher theme.
public sealed partial class MainPage
{
    // Up, Up, Down, Down, Left, Right (d-pad or arrow keys). The other way in: hold LB + RB + X for one second (see checkSecretCombo).
    private static readonly char[] secret_code = { 'U', 'U', 'D', 'D', 'L', 'R' };
    private int secretIndex;

    private static char codeKey(VirtualKey k) => k switch
    {
        VirtualKey.Up or VirtualKey.GamepadDPadUp => 'U',
        VirtualKey.Down or VirtualKey.GamepadDPadDown => 'D',
        VirtualKey.Left or VirtualKey.GamepadDPadLeft => 'L',
        VirtualKey.Right or VirtualKey.GamepadDPadRight => 'R',
        VirtualKey.B or VirtualKey.GamepadB => 'B',
        VirtualKey.A or VirtualKey.GamepadA => 'A',
        _ => '\0'
    };

    // Called for every new key press on the launcher's start screen (not while a sub screen or the game is open).
    private void feedSecretCode(VirtualKey key)
    {
        if (!launcherActive || gameRunning || screenStack.Count > 0 || LauncherLayer.Visibility != Visibility.Visible)
        {
            secretIndex = 0;
            return;
        }

        char c = codeKey(key);
        if (c == '\0') return;

        if (c == secret_code[secretIndex])
        {
            if (++secretIndex == secret_code.Length)
            {
                secretIndex = 0;

                // Open a moment later, so the release of the final A doesn't also press the focused button.
                suppressPlayUntil = Environment.TickCount64 + 900;
                var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
                delay.Tick += (_, _) =>
                {
                    delay.Stop();
                    if (launcherActive && screenStack.Count == 0) showSecretRoom();
                };
                delay.Start();
            }
        }
        else
            secretIndex = c == 'U' ? 1 : 0;
    }

    // ---------- the room ----------

    private Grid? secretScreen;
    private Button? snakeButton, tapButton;
    private Canvas? stage;
    private TextBlock? stageText, secretStats;
    private string? activeGame;

    private void showSecretRoom()
    {
        log("secret room opened");

        if (secretScreen == null)
            buildSecretScreen();

        refreshSecretStats();
        showStageIdle("Pick a game.");
        launcherFocusAfter = SettingsButton;
        pushScreen(secretScreen!, snakeButton);
    }

    private void buildSecretScreen()
    {
        var root = makeScreenShell("Secret room", "A  Select      D-pad  Move / aim      B  Stop game, then leave", out var body);
        secretScreen = root;

        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new StackPanel();
        secretStats = makeText("", 15, Colors.White);
        secretStats.Margin = new Thickness(0, 0, 0, 14);
        left.Children.Add(secretStats);

        snakeButton = makeButton("Snake", 19, true);
        tapButton = makeButton("Beat tap", 19, true);
        var back = makeButton("Leave", 19);

        foreach (var b in new[] { snakeButton, tapButton, back })
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 0, 0, 8);
            left.Children.Add(b);
        }

        body.Children.Add(left);

        var stageHost = new Grid { Width = 504, Height = 312, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        stageHost.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x44, 0, 0, 0)), CornerRadius = new CornerRadius(12) });
        stage = new Canvas { Width = 480, Height = 288, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stageHost.Children.Add(stage);
        stageText = makeText("", 20, Colors.White, true);
        stageText.HorizontalAlignment = HorizontalAlignment.Center;
        stageText.VerticalAlignment = VerticalAlignment.Center;
        stageText.TextAlignment = TextAlignment.Center;
        stageText.MaxWidth = 440;
        stageText.IsHitTestVisible = false;
        stageHost.Children.Add(stageText);
        Grid.SetColumn(stageHost, 2);
        body.Children.Add(stageHost);

        snakeButton.Click += (_, _) => startSnake();
        tapButton.Click += (_, _) => startTap();
        back.Click += (_, _) => popScreen();

        snakeButton.PreviewKeyDown += (_, e) => snakeKey(e);
        tapButton.PreviewKeyDown += (_, e) => tapKey(e);
    }

    private void refreshSecretStats()
    {
        int snake = Prefs.GetInt("best_snake", 0), tap = Prefs.GetInt("best_tap", 0);
        bool neon = Prefs.GetBool("neon_unlocked", false);

        secretStats!.Text = "You found it.\nNobody told you where it was.\n\n" +
                            $"Launches  {SessionLog.LaunchCount}\n" +
                            $"Playtime  {SessionLog.Format(SessionLog.TotalSeconds)}\n\n" +
                            $"Snake best  {snake}\n" +
                            $"Beat tap best  {tap}\n\n" +
                            (neon ? "Secret theme Neon: unlocked" : "Score 10 in Snake or 1000 in Beat tap to unlock a secret theme.");
    }

    private void showStageIdle(string text)
    {
        stage!.Children.Clear();
        stageText!.Text = text;
        stageText.Visibility = Visibility.Visible;
    }

    // The B button while a game is running stops the game instead of leaving the room.
    private bool handleGameBack()
    {
        if (activeGame == null || secretScreen == null || secretScreen.Visibility != Visibility.Visible) return false;

        stopSecretGames();
        refreshSecretStats();
        showStageIdle("Pick a game.");
        return true;
    }

    private void stopSecretGames()
    {
        snakeTimer?.Stop();
        tapTimer?.Stop();
        activeGame = null;
    }

    private void unlockNeon(string how)
    {
        if (Prefs.GetBool("neon_unlocked", false)) return;

        Prefs.SetBool("neon_unlocked", true);
        stageText!.Text += "\n\nSecret theme unlocked: Neon\n(Settings > Launcher theme > Preset)";
        log("secret theme unlocked: " + how);
    }

    // ---------- Snake ----------

    private const int snake_w = 20, snake_h = 12, snake_cell = 24;
    private DispatcherTimer? snakeTimer;
    private Rectangle[,]? snakeRects;
    private readonly List<(int x, int y)> snakeBody = new();
    private int snakeDx, snakeDy, snakeNextDx, snakeNextDy, snakeScore, foodX, foodY;
    private bool snakeOver;
    private readonly Random random = new();
    private SolidColorBrush? snakeEmpty, snakeBodyBrush, snakeHeadBrush, snakeFoodBrush;

    private void startSnake()
    {
        stopSecretGames();
        activeGame = "snake";
        stageText!.Visibility = Visibility.Collapsed;

        snakeEmpty = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255));
        snakeBodyBrush = new SolidColorBrush(theme.Accent);
        snakeHeadBrush = new SolidColorBrush(Colors.White);
        snakeFoodBrush = new SolidColorBrush(Color.FromArgb(255, 255, 209, 102));

        stage!.Children.Clear();
        snakeRects = new Rectangle[snake_w, snake_h];

        for (int x = 0; x < snake_w; x++)
        {
            for (int y = 0; y < snake_h; y++)
            {
                var r = new Rectangle { Width = snake_cell - 2, Height = snake_cell - 2, RadiusX = 4, RadiusY = 4, Fill = snakeEmpty };
                Canvas.SetLeft(r, x * snake_cell + 1);
                Canvas.SetTop(r, y * snake_cell + 1);
                stage.Children.Add(r);
                snakeRects[x, y] = r;
            }
        }

        snakeBody.Clear();
        snakeBody.Add((snake_w / 2, snake_h / 2));
        snakeBody.Add((snake_w / 2 - 1, snake_h / 2));
        snakeBody.Add((snake_w / 2 - 2, snake_h / 2));
        snakeDx = snakeNextDx = 1;
        snakeDy = snakeNextDy = 0;
        snakeScore = 0;
        snakeOver = false;
        spawnFood();
        drawSnake();

        snakeTimer ??= new DispatcherTimer();
        snakeTimer.Interval = TimeSpan.FromMilliseconds(150);
        snakeTimer.Tick -= snakeTick;
        snakeTimer.Tick += snakeTick;
        snakeTimer.Start();
    }

    private void spawnFood()
    {
        for (int tries = 0; tries < 400; tries++)
        {
            int x = random.Next(snake_w), y = random.Next(snake_h);

            if (!snakeBody.Contains((x, y)))
            {
                foodX = x;
                foodY = y;
                return;
            }
        }
    }

    private void snakeKey(Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (activeGame != "snake" || snakeOver) return;

        int dx = 0, dy = 0;

        switch (codeKey(e.Key))
        {
            case 'U': dy = -1; break;
            case 'D': dy = 1; break;
            case 'L': dx = -1; break;
            case 'R': dx = 1; break;
        }

        // The left stick also steers.
        switch (e.Key)
        {
            case VirtualKey.GamepadLeftThumbstickUp: dy = -1; break;
            case VirtualKey.GamepadLeftThumbstickDown: dy = 1; break;
            case VirtualKey.GamepadLeftThumbstickLeft: dx = -1; break;
            case VirtualKey.GamepadLeftThumbstickRight: dx = 1; break;
        }

        if (dx != 0 || dy != 0)
        {
            // No turning straight back into yourself.
            if (dx != -snakeDx || dy != -snakeDy)
            {
                snakeNextDx = dx;
                snakeNextDy = dy;
            }

            e.Handled = true; // keeps the focus where it is
        }
        else if (e.Key is VirtualKey.GamepadA or VirtualKey.Enter or VirtualKey.Space)
            e.Handled = true; // A must not restart a running game
    }

    private void snakeTick(object? sender, object e)
    {
        snakeDx = snakeNextDx;
        snakeDy = snakeNextDy;

        var head = snakeBody[0];
        int nx = head.x + snakeDx, ny = head.y + snakeDy;
        bool eats = nx == foodX && ny == foodY;

        // The tail cell is free again unless the snake grows this step.
        int checkCount = eats ? snakeBody.Count : snakeBody.Count - 1;
        bool hitSelf = false;
        for (int i = 0; i < checkCount; i++)
            if (snakeBody[i].x == nx && snakeBody[i].y == ny) { hitSelf = true; break; }

        if (nx < 0 || ny < 0 || nx >= snake_w || ny >= snake_h || hitSelf)
        {
            endSnake();
            return;
        }

        snakeBody.Insert(0, (nx, ny));

        if (eats)
        {
            snakeScore++;
            spawnFood();
            snakeTimer!.Interval = TimeSpan.FromMilliseconds(Math.Max(70, 150 - snakeScore * 4));
        }
        else
            snakeBody.RemoveAt(snakeBody.Count - 1);

        drawSnake();
    }

    private void drawSnake()
    {
        if (snakeRects == null) return;

        for (int x = 0; x < snake_w; x++)
            for (int y = 0; y < snake_h; y++)
                snakeRects[x, y].Fill = snakeEmpty;

        for (int i = 0; i < snakeBody.Count; i++)
            snakeRects[snakeBody[i].x, snakeBody[i].y].Fill = i == 0 ? snakeHeadBrush : snakeBodyBrush;

        snakeRects[foodX, foodY].Fill = snakeFoodBrush;
    }

    private void endSnake()
    {
        snakeOver = true;
        snakeTimer!.Stop();
        activeGame = null;

        bool best = snakeScore > Prefs.GetInt("best_snake", 0);
        if (best) Prefs.SetInt("best_snake", snakeScore);

        stageText!.Visibility = Visibility.Visible;
        stageText.Text = $"Game over\nScore {snakeScore}" + (best ? "  (new best)" : "") + "\n\nA to play again";
        if (snakeScore >= 10) unlockNeon("snake " + snakeScore);
        refreshSecretStats();
    }

    // ---------- Beat tap ----------

    private DispatcherTimer? tapTimer;
    private readonly Stopwatch tapClock = new();
    private Rectangle? tapMarker;
    private TextBlock? tapHud, tapJudge;
    private double tapPeriod, tapOffset;
    private int tapScore, tapCombo, tapLives;
    private bool tapOver;

    private const double tap_left = 20, tap_width = 440, tap_zone_half = 30;

    private void startTap()
    {
        stopSecretGames();
        activeGame = "tap";
        stageText!.Visibility = Visibility.Collapsed;

        var accent = new SolidColorBrush(theme.Accent);
        stage!.Children.Clear();

        var track = new Rectangle { Width = tap_width, Height = 12, RadiusX = 6, RadiusY = 6, Fill = new SolidColorBrush(Color.FromArgb(0x44, 255, 255, 255)) };
        Canvas.SetLeft(track, tap_left);
        Canvas.SetTop(track, 138);
        stage.Children.Add(track);

        var zone = new Rectangle
        {
            Width = tap_zone_half * 2,
            Height = 64,
            RadiusX = 10,
            RadiusY = 10,
            Fill = new SolidColorBrush(Color.FromArgb(0x55, theme.Accent.R, theme.Accent.G, theme.Accent.B)),
            Stroke = accent,
            StrokeThickness = 3
        };
        Canvas.SetLeft(zone, tap_left + tap_width / 2 - tap_zone_half);
        Canvas.SetTop(zone, 112);
        stage.Children.Add(zone);

        tapMarker = new Rectangle { Width = 8, Height = 76, RadiusX = 4, RadiusY = 4, Fill = new SolidColorBrush(Colors.White) };
        Canvas.SetTop(tapMarker, 106);
        stage.Children.Add(tapMarker);

        tapHud = makeText("", 20, Colors.White, true);
        Canvas.SetLeft(tapHud, 20);
        Canvas.SetTop(tapHud, 14);
        stage.Children.Add(tapHud);

        tapJudge = makeText("Tap A when the bar is in the box", 20, Colors.White, true);
        tapJudge.Width = 440;
        tapJudge.TextAlignment = TextAlignment.Center;
        Canvas.SetLeft(tapJudge, 20);
        Canvas.SetTop(tapJudge, 220);
        stage.Children.Add(tapJudge);

        tapScore = 0;
        tapCombo = 0;
        tapLives = 3;
        tapOver = false;
        tapPeriod = 1.8;
        tapOffset = 0;
        tapClock.Restart();
        updateTapHud();

        tapTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        tapTimer.Tick -= tapTick;
        tapTimer.Tick += tapTick;
        tapTimer.Start();
    }

    private double tapMarkerCentre()
    {
        double t = (tapClock.Elapsed.TotalSeconds + tapOffset) / tapPeriod;
        double phase = t - Math.Floor(t);
        double tri = phase < 0.5 ? phase * 2 : 2 - phase * 2;
        return tap_left + tri * tap_width;
    }

    private void tapTick(object? sender, object e)
    {
        if (tapMarker != null)
            Canvas.SetLeft(tapMarker, tapMarkerCentre() - 4);
    }

    private void updateTapHud()
    {
        tapHud!.Text = $"Score {tapScore}    Combo {tapCombo}    Lives {new string('\u2665', tapLives)}";
    }

    private void tapKey(Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (activeGame != "tap" || tapOver) return;

        if (e.Key is VirtualKey.GamepadA or VirtualKey.Enter or VirtualKey.Space)
        {
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) tapHit();
        }
    }

    private void tapHit()
    {
        double distance = Math.Abs(tapMarkerCentre() - (tap_left + tap_width / 2));

        if (distance <= 10)
        {
            tapScore += 300 + 10 * tapCombo;
            tapCombo++;
            tapJudge!.Text = "Perfect";
            speedUp();
        }
        else if (distance <= tap_zone_half)
        {
            tapScore += 100 + 5 * tapCombo;
            tapCombo++;
            tapJudge!.Text = "Good";
            speedUp();
        }
        else
        {
            tapCombo = 0;
            tapLives--;
            tapJudge!.Text = "Miss";
        }

        updateTapHud();
        if (tapLives <= 0) endTap();
    }

    // Keeps the marker where it is on screen while the speed changes.
    private void speedUp()
    {
        double now = tapClock.Elapsed.TotalSeconds + tapOffset;
        double phase = now / tapPeriod;
        tapPeriod = Math.Max(0.75, tapPeriod * 0.97);
        tapOffset = phase * tapPeriod - tapClock.Elapsed.TotalSeconds;
    }

    private void endTap()
    {
        tapOver = true;
        tapTimer!.Stop();
        activeGame = null;

        bool best = tapScore > Prefs.GetInt("best_tap", 0);
        if (best) Prefs.SetInt("best_tap", tapScore);

        stageText!.Visibility = Visibility.Visible;
        stageText.Text = $"Game over\nScore {tapScore}" + (best ? "  (new best)" : "") + "\n\nA to play again";
        if (tapScore >= 1000) unlockNeon("beat tap " + tapScore);
        refreshSecretStats();
    }
}
