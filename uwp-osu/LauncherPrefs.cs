using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Windows.UI;

namespace UwpOsu;

/// <summary>
/// Small key=value settings file for the launcher (launcher-prefs.txt in LocalState).
/// Plain text on purpose: nothing here depends on reflection or JSON, so Native AOT trimming cannot break it.
/// </summary>
internal static class Prefs
{
    private static readonly Dictionary<string, string> values = new();
    private static bool loaded;

    private static string path => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "launcher-prefs.txt");

    private static void load()
    {
        if (loaded) return;
        loaded = true;

        try
        {
            if (!File.Exists(path)) return;

            foreach (string line in File.ReadAllLines(path))
            {
                int i = line.IndexOf('=');
                if (i > 0) values[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
        }
        catch
        {
            // Defaults are used.
        }
    }

    /// <summary>Reads the file again on the next access (after a restore).</summary>
    public static void Reload()
    {
        values.Clear();
        loaded = false;
    }

    public static string Get(string key, string fallback)
    {
        load();
        return values.TryGetValue(key, out string? v) ? v : fallback;
    }

    public static bool GetBool(string key, bool fallback) => Get(key, fallback ? "1" : "0") == "1";

    public static int GetInt(string key, int fallback) => int.TryParse(Get(key, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    public static long GetLong(string key, long fallback) => long.TryParse(Get(key, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : fallback;

    public static Color GetColor(string key, Color fallback)
    {
        string s = Get(key, "");

        if (s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            return Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        return fallback;
    }

    public static void Set(string key, string value)
    {
        load();
        values[key] = value;
        save();
    }

    public static void SetBool(string key, bool value) => Set(key, value ? "1" : "0");

    public static void SetInt(string key, int value) => Set(key, value.ToString(CultureInfo.InvariantCulture));

    public static void SetLong(string key, long value) => Set(key, value.ToString(CultureInfo.InvariantCulture));

    public static void SetColor(string key, Color c) => Set(key, $"{c.R:X2}{c.G:X2}{c.B:X2}");

    public static void Remove(string key)
    {
        load();
        if (values.Remove(key)) save();
    }

    private static void save()
    {
        try
        {
            File.WriteAllLines(path, values.Select(kv => kv.Key + "=" + kv.Value));
        }
        catch
        {
            // Not being able to save a launcher setting must never stop the launcher.
        }
    }
}

internal sealed class SessionEntry
{
    public DateTime StartUtc;
    public int Seconds;

    /// <summary>False if the game ended without the launcher noticing (crash, power loss, console killed the app).</summary>
    public bool Clean;
}

/// <summary>
/// Every game launch with its start time and how long it lasted (sessions.txt in LocalState, one "startTicks|seconds|clean" line each).
/// The running session is saved every few seconds, so a crash still leaves a (slightly short) entry behind.
/// </summary>
internal static class SessionLog
{
    private const int max_entries = 300;

    private static readonly List<SessionEntry> entries = new();
    private static readonly Stopwatch clock = new();
    private static SessionEntry? current;
    private static bool loaded;

    private static string path => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "sessions.txt");

    public static IReadOnlyList<SessionEntry> Entries
    {
        get
        {
            load();
            return entries;
        }
    }

    public static SessionEntry? Current => current;

    public static bool IsRunning => current != null;

    public static TimeSpan CurrentElapsed => current == null ? TimeSpan.Zero : clock.Elapsed;

    /// <summary>Total playtime over every session ever recorded (including ones trimmed from the list).</summary>
    public static long TotalSeconds
    {
        get
        {
            load();
            return Prefs.GetLong("archived_seconds", 0) + entries.Sum(e => (long)e.Seconds);
        }
    }

    public static int LaunchCount
    {
        get
        {
            load();
            return (int)Math.Min(int.MaxValue, Prefs.GetLong("archived_launches", 0) + entries.Count);
        }
    }

    private static void load()
    {
        if (loaded) return;
        loaded = true;

        try
        {
            if (!File.Exists(path)) return;

            foreach (string line in File.ReadAllLines(path))
            {
                string[] p = line.Split('|');

                if (p.Length >= 3 && long.TryParse(p[0], out long ticks) && int.TryParse(p[1], out int seconds))
                    entries.Add(new SessionEntry { StartUtc = new DateTime(ticks, DateTimeKind.Utc), Seconds = Math.Max(0, seconds), Clean = p[2] == "1" });
            }
        }
        catch
        {
            // A damaged file just means an empty history.
        }
    }

    private static void save()
    {
        try
        {
            File.WriteAllLines(path, entries.Select(e => $"{e.StartUtc.Ticks}|{e.Seconds}|{(e.Clean ? 1 : 0)}"));
        }
        catch
        {
            // Never stop the game because the history could not be written.
        }
    }

    private static void trim()
    {
        if (entries.Count <= max_entries) return;

        int remove = entries.Count - max_entries;
        long seconds = entries.Take(remove).Sum(e => (long)e.Seconds);
        entries.RemoveRange(0, remove);
        Prefs.SetLong("archived_seconds", Prefs.GetLong("archived_seconds", 0) + seconds);
        Prefs.SetLong("archived_launches", Prefs.GetLong("archived_launches", 0) + remove);
    }

    public static void Reload()
    {
        if (current != null) return;
        entries.Clear();
        loaded = false;
    }

    public static void Begin()
    {
        load();
        if (current != null) return;

        current = new SessionEntry { StartUtc = DateTime.UtcNow, Seconds = 0, Clean = false };
        entries.Add(current);
        clock.Restart();
        trim();
        save();
    }

    /// <summary>Saves the running session (called every few seconds while the game runs).</summary>
    public static void Tick()
    {
        if (current == null) return;

        current.Seconds = (int)clock.Elapsed.TotalSeconds;
        current.Clean = false;
        save();
    }

    /// <summary>The app is being suspended: the time stops counting and the entry is marked as properly closed.</summary>
    public static void Pause()
    {
        if (current == null) return;

        clock.Stop();
        current.Seconds = (int)clock.Elapsed.TotalSeconds;
        current.Clean = true;
        save();
    }

    public static void Resume()
    {
        if (current == null) return;

        clock.Start();
        current.Clean = false;
        save();
    }

    public static void End()
    {
        if (current == null) return;

        clock.Stop();
        current.Seconds = (int)clock.Elapsed.TotalSeconds;
        current.Clean = true;
        current = null;
        save();
    }

    public static void Clear()
    {
        load();
        var running = current;
        entries.Clear();
        if (running != null) entries.Add(running);
        Prefs.Remove("archived_seconds");
        Prefs.Remove("archived_launches");
        save();
    }

    public static string Format(long totalSeconds)
    {
        if (totalSeconds < 0) totalSeconds = 0;

        long h = totalSeconds / 3600, m = totalSeconds % 3600 / 60, s = totalSeconds % 60;

        if (h > 0) return $"{h} h {m:00} min";
        if (m > 0) return $"{m} min {s:00} s";
        return $"{s} s";
    }
}
