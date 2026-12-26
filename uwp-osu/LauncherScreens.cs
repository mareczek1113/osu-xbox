using System;
using System.Collections.Generic;
using System.Linq;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace UwpOsu;

// Screens added in v1.2 (Settings, Session history, Launcher theme, Secret room). All of them are built in code the first time they are opened
// and stacked on top of the launcher: B (or the Back button) closes the top one and goes back to the one below it.
public sealed partial class MainPage
{
    private readonly List<Grid> screenStack = new();
    private Control? launcherFocusAfter;

    // How many overlay boxes (performance, developer, console) sit at the end of RootGrid: screens are inserted below them.
    private int overlayCount;

    private Button makeButton(string text, double fontSize = 18, bool accent = false)
    {
        var b = new Button
        {
            Content = text,
            FontFamily = new FontFamily("Segoe UI"),
            FontWeight = Windows.UI.Text.FontWeights.SemiBold,
            FontSize = fontSize,
            Foreground = new SolidColorBrush(Colors.White),
            Background = new SolidColorBrush(Color.FromArgb(0x3F, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(3),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 8, 18, 10),
            UseSystemFocusVisuals = true
        };

        addFocusBorder(b);

        if (accent)
        {
            accentButtons.Add(b);
            b.Background = accentFill(theme);
            b.Foreground = new SolidColorBrush(onAccent(theme));
        }

        return b;
    }

    private TextBlock makeText(string text, double size, Color colour, bool bold = false)
    {
        return new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = size,
            FontWeight = bold ? Windows.UI.Text.FontWeights.SemiBold : Windows.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(colour),
            TextWrapping = TextWrapping.Wrap
        };
    }

    private static readonly Color dim_text = Color.FromArgb(255, 197, 182, 230);

    // A full-screen layer with a title, a body area (returned) and a hint line, hidden until pushScreen.
    private Grid makeScreenShell(string title, string hint, out Grid body)
    {
        var root = new Grid { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(theme.Mid) };
        var inner = new Grid { Margin = new Thickness(40, 26, 40, 22) };
        inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = makeText(title, 32, Colors.White);
        heading.FontWeight = Windows.UI.Text.FontWeights.Bold;
        inner.Children.Add(heading);

        body = new Grid { Margin = new Thickness(0, 14, 0, 10) };
        Grid.SetRow(body, 1);
        inner.Children.Add(body);

        var hintText = makeText(hint, 15, Color.FromArgb(0x80, 255, 255, 255));
        hintText.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(hintText, 2);
        inner.Children.Add(hintText);

        root.Children.Add(inner);
        themedScreens.Add(root);
        RootGrid.Children.Insert(Math.Max(0, RootGrid.Children.Count - overlayCount), root);
        return root;
    }

    private void pushScreen(Grid screen, Control? focus)
    {
        if (screenStack.Count > 0)
            screenStack[^1].Visibility = Visibility.Collapsed;
        else
            LauncherLayer.Visibility = Visibility.Collapsed;

        screenStack.Add(screen);
        screen.Visibility = Visibility.Visible;

        if (focus != null)
        {
            screen.Tag = focus;
            focus.Focus(FocusState.Programmatic);
        }
    }

    private bool popScreen()
    {
        if (screenStack.Count == 0) return false;

        var top = screenStack[^1];
        screenStack.RemoveAt(screenStack.Count - 1);
        top.Visibility = Visibility.Collapsed;
        onScreenClosed(top);

        if (screenStack.Count > 0)
        {
            var below = screenStack[^1];
            below.Visibility = Visibility.Visible;
            (below.Tag as Control)?.Focus(FocusState.Programmatic);
        }
        else
        {
            LauncherLayer.Visibility = Visibility.Visible;
            HintText.Text = "A  Select";
            (launcherFocusAfter ?? PlayButton).Focus(FocusState.Programmatic);
        }

        return true;
    }

    private void onScreenClosed(Grid screen)
    {
        if (screen == themeScreen)
            saveTheme();

        if (screen == secretScreen)
            stopSecretGames();
    }

    // ---------- launcher buttons ----------

    private void initScreens()
    {
        SettingsButton.Click += (_, _) => showSettings();
        HistoryButton.Click += (_, _) => showHistory(SettingsButton);
        QuitButton.Click += (_, _) => Windows.UI.Xaml.Application.Current.Exit();
        addFocusBorder(SettingsButton);
        addFocusBorder(HistoryButton);
        addFocusBorder(QuitButton);

        accentButtons.Add(LinkDownloadButton);
        accentBars.Add(Bar);
        accentBars.Add(CentreBar);
        accentBars.Add(ImportBar);

        applyTheme();
        refreshPlaytime();
    }

    private void refreshPlaytime()
    {
        PlaytimeText.Text = SessionLog.LaunchCount == 0 ? "" : "Total playtime  " + SessionLog.Format(SessionLog.TotalSeconds);
    }

    // ---------- settings ----------

    private Grid? settingsScreen;
    private Button? settingsFirst, devConsoleButton;
    private TextBlock? devConsoleHint;

    private Button addToggle(StackPanel parent, string title, string description, string key, Action<bool>? changed)
    {
        var b = makeButton("", 19);
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Left;

        void refresh() => b.Content = $"{title}:  {(Prefs.GetBool(key, false) ? "On" : "Off")}";

        b.Click += (_, _) =>
        {
            bool now = !Prefs.GetBool(key, false);
            Prefs.SetBool(key, now);
            refresh();
            changed?.Invoke(now);
        };

        refresh();
        parent.Children.Add(b);

        var d = makeText(description, 14, dim_text);
        d.Margin = new Thickness(8, 4, 0, 14);
        parent.Children.Add(d);
        return b;
    }

    private void showSettings()
    {
        if (settingsScreen == null)
            buildSettingsScreen();

        refreshSettings();
        launcherFocusAfter = SettingsButton;
        pushScreen(settingsScreen!, settingsFirst);
    }

    private void buildSettingsScreen()
    {
        var root = makeScreenShell("Settings", "A  Select      B  Back      D-pad  Scroll", out var body);
        settingsScreen = root;

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false
        };

        var list = new StackPanel { Width = 640, HorizontalAlignment = HorizontalAlignment.Left };
        scroll.Content = list;
        body.Children.Add(scroll);

        settingsFirst = addToggle(list, "Performance monitor",
            "Shows FPS, CPU use, memory use and how long the session has lasted in the corner of the screen while the game is running.",
            "perf_monitor", _ => updateOverlays());

        addToggle(list, "Developer mode",
            "Shows developer information on screen and unlocks the developer console with diagnostic messages. In game, hold LB + RB + View to open the console.",
            "developer_mode", on =>
            {
                if (!on) consoleVisible = false;
                log("developer mode " + (on ? "on" : "off"));
                refreshSettings();
                updateOverlays();
            });

        devConsoleButton = makeButton("Open developer console", 19);
        devConsoleButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        devConsoleButton.HorizontalContentAlignment = HorizontalAlignment.Left;
        devConsoleButton.Click += (_, _) =>
        {
            consoleVisible = !consoleVisible;
            devConsoleButton.Content = consoleVisible ? "Hide developer console" : "Open developer console";
            updateOverlays();
        };
        list.Children.Add(devConsoleButton);
        devConsoleHint = makeText("Live diagnostic messages from the app (the same lines that go to status.txt).", 14, dim_text);
        devConsoleHint.Margin = new Thickness(8, 4, 0, 14);
        list.Children.Add(devConsoleHint);

        var theme = makeButton("Launcher theme  ›", 19);
        var history = makeButton("Session history  ›", 19);
        var back = makeButton("Back", 19);
        var backup = makeButton("Backup and restore  >", 19);
        backup.Click += (_, _) => showBackup();

        foreach (var b in new[] { backup, theme, history, back })
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 0, 0, 10);
            list.Children.Add(b);
        }

        theme.Click += (_, _) => showThemeScreen();
        history.Click += (_, _) => showHistory(null);
        back.Click += (_, _) => popScreen();
    }

    private void refreshSettings()
    {
        if (settingsScreen == null) return;

        bool dev = developerMode;
        devConsoleButton!.Visibility = dev ? Visibility.Visible : Visibility.Collapsed;
        devConsoleHint!.Visibility = dev ? Visibility.Visible : Visibility.Collapsed;
        devConsoleButton.Content = consoleVisible ? "Hide developer console" : "Open developer console";
    }

    // ---------- session history ----------

    private Grid? historyScreen;
    private TextBlock? historySummary;
    private StackPanel? historyRows;
    private Button? historyBack, historyClear;
    private bool historyClearArmed;

    private void showHistory(Control? launcherButton)
    {
        if (historyScreen == null)
            buildHistoryScreen();

        refreshHistory();

        if (launcherButton != null)
            launcherFocusAfter = launcherButton;

        pushScreen(historyScreen!, historyBack);
    }

    private void buildHistoryScreen()
    {
        var root = makeScreenShell("Session history", "A  Select      B  Back      D-pad  Scroll", out var body);
        historyScreen = root;

        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        historySummary = makeText("", 17, Colors.White, true);
        body.Children.Add(historySummary);

        historyRows = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = historyRows,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(12, 8, 12, 8)
        };

        var frame = new Border { Background = new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 10, 0, 12), Child = scroll };
        Grid.SetRow(frame, 1);
        body.Children.Add(frame);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        historyBack = makeButton("Back", 18);
        historyClear = makeButton("Clear history", 18);
        historyBack.Margin = new Thickness(0, 0, 12, 0);
        buttons.Children.Add(historyBack);
        buttons.Children.Add(historyClear);
        Grid.SetRow(buttons, 2);
        body.Children.Add(buttons);

        historyBack.Click += (_, _) => popScreen();
        historyClear.Click += (_, _) =>
        {
            if (!historyClearArmed)
            {
                historyClearArmed = true;
                historyClear.Content = "Press again to clear";
                return;
            }

            SessionLog.Clear();
            refreshHistory();
            refreshPlaytime();
        };
    }

    private Grid historyRow(string a, string b, string c, Color colour, bool bold)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var t1 = makeText(a, 15, colour, bold);
        var t2 = makeText(b, 15, colour, bold);
        var t3 = makeText(c, 15, colour, bold);
        Grid.SetColumn(t2, 1);
        Grid.SetColumn(t3, 2);
        row.Children.Add(t1);
        row.Children.Add(t2);
        row.Children.Add(t3);
        return row;
    }

    private void refreshHistory()
    {
        if (historyScreen == null) return;

        historyClearArmed = false;
        historyClear!.Content = "Clear history";
        historyRows!.Children.Clear();

        var entries = SessionLog.Entries;
        long longest = entries.Count > 0 ? entries.Max(e => (long)e.Seconds) : 0;
        long average = entries.Count > 0 ? (long)entries.Average(e => (double)e.Seconds) : 0;

        historySummary!.Text = $"Total playtime  {SessionLog.Format(SessionLog.TotalSeconds)}      Launches  {SessionLog.LaunchCount}      Longest  {SessionLog.Format(longest)}      Average  {SessionLog.Format(average)}";

        if (entries.Count == 0)
        {
            historyRows.Children.Add(makeText("No sessions yet. Start the game and it shows up here.", 16, dim_text));
            return;
        }

        historyRows.Children.Add(historyRow("Started", "Length", "", theme.Accent, true));

        foreach (var e in entries.Reverse().Take(100))
        {
            string note = ReferenceEquals(e, SessionLog.Current) ? "playing now" : e.Clean ? "" : "ended unexpectedly";
            historyRows.Children.Add(historyRow(e.StartUtc.ToLocalTime().ToString("ddd d MMM yyyy   HH:mm"), SessionLog.Format(e.Seconds), note, Colors.White, false));
        }
    }
}
