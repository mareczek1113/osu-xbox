using System;
using System.Collections.Generic;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace UwpOsu;

// Custom launcher themes: colours, background style, button style, bubbles. Saved in launcher-prefs.txt, applied to every launcher screen.
public sealed partial class MainPage
{
    private sealed class LauncherTheme
    {
        public string Name = "osu! Pink";
        public Color Accent, Top, Mid, Bottom;

        /// <summary>0 diagonal gradient, 1 vertical gradient, 2 solid colour.</summary>
        public int BgStyle;

        /// <summary>0 solid, 1 soft (see-through), 2 gradient.</summary>
        public int ButtonStyle;

        public bool Bubbles = true;

        public LauncherTheme Clone() => (LauncherTheme)MemberwiseClone();
    }

    private static readonly string[] bg_style_names = { "Diagonal gradient", "Vertical gradient", "Solid colour" };
    private static readonly string[] button_style_names = { "Solid", "Soft", "Gradient" };
    private static readonly string[] colour_target_names = { "Accent", "Background top", "Background middle", "Background bottom" };

    private static Color rgbColor(int v) => Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);

    private static LauncherTheme preset(string name, int accent, int top, int mid, int bottom) =>
        new() { Name = name, Accent = rgbColor(accent), Top = rgbColor(top), Mid = rgbColor(mid), Bottom = rgbColor(bottom) };

    private static List<LauncherTheme> themePresets()
    {
        var list = new List<LauncherTheme>
        {
            preset("osu! Pink", 0xFF66AA, 0x2B1745, 0x170E2B, 0x0A0714),
            preset("Ocean", 0x3DB8FF, 0x0F2A4A, 0x0A1B33, 0x050D1A),
            preset("Forest", 0x5DDB8A, 0x14352A, 0x0C2119, 0x050F0B),
            preset("Sunset", 0xFF8A4C, 0x4A1E3C, 0x2B1230, 0x120816),
            preset("Lavender", 0xB49BFF, 0x2A2250, 0x181233, 0x0B0817),
            preset("Mono", 0xE6E6E6, 0x2E2E2E, 0x1A1A1A, 0x0A0A0A),
        };

        // Unlocked in the secret room.
        if (Prefs.GetBool("neon_unlocked", false))
            list.Add(preset("Neon", 0x00FFD5, 0x1A0033, 0x0D001A, 0x000008));

        return list;
    }

    private static LauncherTheme loadTheme()
    {
        var t = themePresets()[0];

        t.Name = Prefs.Get("theme_name", t.Name);
        t.Accent = Prefs.GetColor("theme_accent", t.Accent);
        t.Top = Prefs.GetColor("theme_top", t.Top);
        t.Mid = Prefs.GetColor("theme_mid", t.Mid);
        t.Bottom = Prefs.GetColor("theme_bottom", t.Bottom);
        t.BgStyle = Math.Clamp(Prefs.GetInt("theme_bg", 0), 0, bg_style_names.Length - 1);
        t.ButtonStyle = Math.Clamp(Prefs.GetInt("theme_btn", 0), 0, button_style_names.Length - 1);
        t.Bubbles = Prefs.GetBool("theme_bubbles", true);
        return t;
    }

    private void saveTheme()
    {
        Prefs.Set("theme_name", theme.Name);
        Prefs.SetColor("theme_accent", theme.Accent);
        Prefs.SetColor("theme_top", theme.Top);
        Prefs.SetColor("theme_mid", theme.Mid);
        Prefs.SetColor("theme_bottom", theme.Bottom);
        Prefs.SetInt("theme_bg", theme.BgStyle);
        Prefs.SetInt("theme_btn", theme.ButtonStyle);
        Prefs.SetBool("theme_bubbles", theme.Bubbles);
    }

    private LauncherTheme theme = loadTheme();
    private readonly List<Button> accentButtons = new();
    private readonly List<ProgressBar> accentBars = new();
    private readonly List<Grid> themedScreens = new();
    private DispatcherTimer? themeSaveTimer;

    private static LinearGradientBrush gradient(Point start, Point end, params (Color color, double offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };

        foreach (var (color, offset) in stops)
            brush.GradientStops.Add(new GradientStop { Color = color, Offset = offset });

        return brush;
    }

    private static Brush backgroundBrush(LauncherTheme t) => t.BgStyle switch
    {
        2 => new SolidColorBrush(t.Mid),
        1 => gradient(new Point(0, 0), new Point(0, 1), (t.Top, 0), (t.Mid, 0.5), (t.Bottom, 1)),
        _ => gradient(new Point(0, 0), new Point(0.8, 1), (t.Top, 0), (t.Mid, 0.5), (t.Bottom, 1)),
    };

    private static Color scale(Color c, double f) => Color.FromArgb(255, (byte)Math.Clamp(c.R * f, 0, 255), (byte)Math.Clamp(c.G * f, 0, 255), (byte)Math.Clamp(c.B * f, 0, 255));

    private static Brush accentFill(LauncherTheme t) => t.ButtonStyle switch
    {
        1 => new SolidColorBrush(Color.FromArgb(150, t.Accent.R, t.Accent.G, t.Accent.B)),
        2 => gradient(new Point(0, 0), new Point(1, 1), (t.Accent, 0), (scale(t.Accent, 0.6), 1)),
        _ => new SolidColorBrush(t.Accent),
    };

    // White text on dark accents, black on light ones.
    private static Color onAccent(LauncherTheme t)
    {
        if (t.ButtonStyle == 1) return Colors.White;

        double lum = (0.299 * t.Accent.R + 0.587 * t.Accent.G + 0.114 * t.Accent.B) / 255.0;
        return lum > 0.65 ? Colors.Black : Colors.White;
    }

    private void applyTheme()
    {
        try
        {
            var t = theme;
            pink = t.Accent;

            var accent = new SolidColorBrush(t.Accent);
            LauncherLayer.Background = backgroundBrush(t);

            var solid = new SolidColorBrush(t.Mid);
            ImportLayer.Background = solid;
            CentreLayer.Background = solid;
            foreach (var s in themedScreens) s.Background = solid;

            byte[] alphas = { 0x0C, 0x10, 0x16, 0x1C };
            int i = 0;
            foreach (var child in GlowGrid.Children)
                if (child is Ellipse e)
                    e.Fill = new SolidColorBrush(Color.FromArgb(alphas[Math.Min(i++, 3)], t.Accent.R, t.Accent.G, t.Accent.B));

            BadgeBorder.Background = accent;
            if (BadgeBorder.Child is TextBlock badge) badge.Foreground = new SolidColorBrush(onAccent(new LauncherTheme { Accent = t.Accent }));

            var text = new SolidColorBrush(onAccent(t));
            foreach (var b in accentButtons)
            {
                b.Background = accentFill(t);
                b.Foreground = text;
            }

            foreach (var bar in accentBars) bar.Foreground = accent;
            NotesHeading.Foreground = accent;

            // Bubbles follow the accent colour, and can be switched off.
            if (!t.Bubbles)
                stopBubbles();
            else if (bubbleRender == null && launcherActive && !gameRunning && !skipStages.Contains("anim-bubbles"))
                startBubbles();
            else
                foreach (var child in Bubbles.Children)
                    if (child is Ellipse dot && dot.Fill is SolidColorBrush old)
                        dot.Fill = new SolidColorBrush(Color.FromArgb(old.Color.A, t.Accent.R, t.Accent.G, t.Accent.B));
        }
        catch (Exception e)
        {
            log("apply theme failed: " + e.Message);
        }
    }

    private void stopBubbles()
    {
        if (bubbleRender != null)
        {
            try { CompositionTarget.Rendering -= bubbleRender; } catch { }
            bubbleRender = null;
        }

        bubbleList.Clear();
        Bubbles.Children.Clear();
    }

    // Saving on every slider step would write the file dozens of times a second.
    private void scheduleThemeSave()
    {
        if (themeSaveTimer == null)
        {
            themeSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            themeSaveTimer.Tick += (_, _) =>
            {
                themeSaveTimer.Stop();
                saveTheme();
            };
        }

        themeSaveTimer.Stop();
        themeSaveTimer.Start();
    }

    // ---------- theme editor screen ----------

    private Grid? themeScreen;
    private Button? themePresetButton, themeBgButton, themeBtnButton, themeBubblesButton, themeTargetButton;
    private Slider? sliderR, sliderG, sliderB;
    private TextBlock? themeHexText;
    private Border? themePreview, themeSwatch;
    private Border? themePreviewButton;
    private int editTarget;
    private bool updatingSliders;

    private Color targetColour
    {
        get => editTarget switch { 1 => theme.Top, 2 => theme.Mid, 3 => theme.Bottom, _ => theme.Accent };
        set
        {
            switch (editTarget)
            {
                case 1: theme.Top = value; break;
                case 2: theme.Mid = value; break;
                case 3: theme.Bottom = value; break;
                default: theme.Accent = value; break;
            }
        }
    }

    private Slider makeChannelSlider(string label, StackPanel parent, Color labelColour)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

        row.Children.Add(new TextBlock { Text = label, FontFamily = new Windows.UI.Xaml.Media.FontFamily("Segoe UI"), FontWeight = Windows.UI.Text.FontWeights.Bold, FontSize = 18, Foreground = new SolidColorBrush(labelColour), VerticalAlignment = VerticalAlignment.Center });

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 255,
            StepFrequency = 5,
            SmallChange = 5,
            LargeChange = 25,
            IsThumbToolTipEnabled = false,
            UseSystemFocusVisuals = true,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);

        var value = new TextBlock { Text = "0", FontFamily = new Windows.UI.Xaml.Media.FontFamily("Segoe UI"), FontSize = 16, Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(value, 2);
        row.Children.Add(value);
        slider.Tag = value;

        slider.ValueChanged += (_, e) =>
        {
            value.Text = ((int)e.NewValue).ToString();
            if (updatingSliders) return;

            targetColour = Color.FromArgb(255, (byte)sliderR!.Value, (byte)sliderG!.Value, (byte)sliderB!.Value);
            theme.Name = "Custom";
            applyTheme();
            refreshThemeScreen(false);
            scheduleThemeSave();
        };

        parent.Children.Add(row);
        return slider;
    }

    private void showThemeScreen()
    {
        if (themeScreen == null)
            buildThemeScreen();

        refreshThemeScreen(true);
        pushScreen(themeScreen!, themePresetButton);
    }

    private void buildThemeScreen()
    {
        var root = makeScreenShell("Launcher theme", "A  Select      B  Back      D-pad  Adjust sliders", out var body);
        themeScreen = root;
        root.Tag = null;

        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: choices
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        themePresetButton = makeButton("", 18);
        themeBgButton = makeButton("", 18);
        themeBtnButton = makeButton("", 18);
        themeBubblesButton = makeButton("", 18);
        var reset = makeButton("Reset to default", 18);
        var back = makeButton("Back", 18);

        foreach (var b in new[] { themePresetButton, themeBgButton, themeBtnButton, themeBubblesButton, reset, back })
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 0, 0, 8);
            left.Children.Add(b);
        }

        themePresetButton.Click += (_, _) =>
        {
            var presets = themePresets();
            int index = presets.FindIndex(p => p.Name == theme.Name);
            var next = presets[(index + 1) % presets.Count].Clone();
            next.BgStyle = theme.BgStyle;
            next.ButtonStyle = theme.ButtonStyle;
            next.Bubbles = theme.Bubbles;
            theme = next;
            changedTheme();
        };

        themeBgButton.Click += (_, _) =>
        {
            theme.BgStyle = (theme.BgStyle + 1) % bg_style_names.Length;
            changedTheme();
        };

        themeBtnButton.Click += (_, _) =>
        {
            theme.ButtonStyle = (theme.ButtonStyle + 1) % button_style_names.Length;
            changedTheme();
        };

        themeBubblesButton.Click += (_, _) =>
        {
            theme.Bubbles = !theme.Bubbles;
            changedTheme();
        };

        reset.Click += (_, _) =>
        {
            theme = themePresets()[0];
            changedTheme();
        };

        back.Click += (_, _) => popScreen();
        Grid.SetColumn(left, 0);
        body.Children.Add(left);

        // Right: preview and RGB picker
        var right = new StackPanel();
        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        themePreview = new Border { Height = 96, CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 12, 18, 12) };
        var previewRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        previewRow.Children.Add(new TextBlock { Text = "osu!", FontFamily = new Windows.UI.Xaml.Media.FontFamily("Segoe UI"), FontWeight = Windows.UI.Text.FontWeights.Bold, FontSize = 30, Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Center });
        themePreviewButton = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(18, 6, 18, 8), Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = "Play", FontFamily = new Windows.UI.Xaml.Media.FontFamily("Segoe UI"), FontWeight = Windows.UI.Text.FontWeights.SemiBold, FontSize = 19 } };
        previewRow.Children.Add(themePreviewButton);
        themePreview.Child = previewRow;
        right.Children.Add(themePreview);

        themeTargetButton = makeButton("", 18);
        themeTargetButton.Margin = new Thickness(0, 12, 0, 4);
        themeTargetButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        themeTargetButton.HorizontalContentAlignment = HorizontalAlignment.Left;
        themeTargetButton.Click += (_, _) =>
        {
            editTarget = (editTarget + 1) % colour_target_names.Length;
            refreshThemeScreen(true);
        };
        right.Children.Add(themeTargetButton);

        sliderR = makeChannelSlider("R", right, Color.FromArgb(255, 255, 110, 110));
        sliderG = makeChannelSlider("G", right, Color.FromArgb(255, 110, 230, 130));
        sliderB = makeChannelSlider("B", right, Color.FromArgb(255, 120, 160, 255));

        var hexRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        themeSwatch = new Border { Width = 34, Height = 22, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(Colors.White) };
        themeHexText = new TextBlock { Text = "#FFFFFF", FontFamily = new Windows.UI.Xaml.Media.FontFamily("Consolas"), FontSize = 17, Foreground = new SolidColorBrush(Colors.White), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        hexRow.Children.Add(themeSwatch);
        hexRow.Children.Add(themeHexText);
        right.Children.Add(hexRow);

        themeScreenFocus = themePresetButton;
        root.Tag = themePresetButton;
    }

    private Control? themeScreenFocus;

    private void changedTheme()
    {
        applyTheme();
        refreshThemeScreen(true);
        scheduleThemeSave();
    }

    // Updates labels, preview and (when asked) the slider positions from the current theme.
    private void refreshThemeScreen(bool syncSliders)
    {
        if (themeScreen == null) return;

        themePresetButton!.Content = "Preset:  " + theme.Name;
        themeBgButton!.Content = "Background:  " + bg_style_names[theme.BgStyle];
        themeBtnButton!.Content = "Buttons:  " + button_style_names[theme.ButtonStyle];
        themeBubblesButton!.Content = "Bubbles:  " + (theme.Bubbles ? "On" : "Off");
        themeTargetButton!.Content = "Editing colour:  " + colour_target_names[editTarget];

        themePreview!.Background = backgroundBrush(theme);
        themePreviewButton!.Background = accentFill(theme);
        if (themePreviewButton.Child is TextBlock label) label.Foreground = new SolidColorBrush(onAccent(theme));

        var c = targetColour;
        themeSwatch!.Background = new SolidColorBrush(c);
        themeHexText!.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        if (syncSliders)
        {
            updatingSliders = true;
            sliderR!.Value = c.R;
            sliderG!.Value = c.G;
            sliderB!.Value = c.B;
            updatingSliders = false;
        }
    }
}
