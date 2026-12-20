using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using osu.Framework.Platform.Xbox;
using Windows.Networking;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;
using Windows.UI.Core;

namespace UwpOsu;

/// <summary>
/// Mouse support for the Xbox UWP host. UWP apps cannot enable hardware mouse on Xbox, so a companion app on a PC or phone
/// captures the mouse and sends it here over UDP (default port 7331). This class receives those packets and feeds them to the
/// host bridge as pointer input.
///
/// The wire format is compatible with the Bandit Mouse Relay apps from veroxsity's JavaUWP project (credit to that project for the
/// idea and the protocol). This implementation is written independently.
///
/// Packets are text: "dx,dy,left,right,middle,wheel,x1,x2" (relative), or the same with an "ABS:" (1920x1080 space) or "ABSW:"
/// (window space) prefix for an absolute position. Button fields are 1 down, 0 up, -1 unchanged. "hello" / "ping" is the handshake.
/// </summary>
public sealed class MouseRelay : IDisposable
{
    private const string ack_name = "javauwp_glfw_mouse";
    private const int status_port = 7332;
    private const double protocol_width = 1920;
    private const double protocol_height = 1080;

    private struct Packet
    {
        public double X, Y, Wheel;
        public int Left, Right, Middle, X1, X2;
        public bool Absolute, AbsoluteWindow;
    }

    private readonly UwpHostBridge bridge;
    private readonly CoreDispatcher dispatcher;
    private readonly Func<(double w, double h)> getSize;
    private readonly Func<(double x, double y)> getPos;
    private readonly Action<double, double> setPos;
    private readonly Action<string> log;

    private readonly object gate = new object();
    private readonly Queue<(int button, bool down)> edges = new Queue<(int, bool)>();
    private readonly int[] buttonState = new int[5]; // left, middle, right, x1, x2 (the bridge's button order)

    private double pendingDx, pendingDy, pendingWheel;
    private bool hasAbsolute, absoluteWindow;
    private double absX, absY;
    private int flushQueued;

    private DatagramSocket? socket;
    private HostName? peer;

    private bool enabled = true;
    private int port = 7331;
    private double sensitivity = 1.0;
    private double wheelScale = 1.0;
    private long packets;

    public MouseRelay(UwpHostBridge bridge, CoreDispatcher dispatcher, Func<(double w, double h)> getSize,
                      Func<(double x, double y)> getPos, Action<double, double> setPos, Action<string> log)
    {
        this.bridge = bridge;
        this.dispatcher = dispatcher;
        this.getSize = getSize;
        this.getPos = getPos;
        this.setPos = setPos;
        this.log = log;
    }

    public void Start() => _ = startAsync();

    private async Task startAsync()
    {
        try
        {
            loadConfig();

            if (!enabled)
            {
                log("mouse relay disabled (mouserelay.txt)");
                return;
            }

            socket = new DatagramSocket();
            socket.MessageReceived += onMessage;
            await socket.BindServiceNameAsync(port.ToString(CultureInfo.InvariantCulture));
            log($"mouse relay listening on UDP {port} (sensitivity {sensitivity}, wheel scale {wheelScale})");
        }
        catch (Exception e)
        {
            log("mouse relay failed to start: " + e.Message);
        }
    }

    public void Dispose()
    {
        try { socket?.Dispose(); } catch { }
        socket = null;
    }

    // LocalState\mouserelay.txt, key=value lines. Created with defaults on first run.
    private void loadConfig()
    {
        string path = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "mouserelay.txt");

        if (!File.Exists(path))
        {
            File.WriteAllText(path, "enabled=1\nport=7331\nsensitivity=1.0\nwheel_scale=1.0\n");
            return;
        }

        foreach (string raw in File.ReadAllLines(path))
        {
            int eq = raw.IndexOf('=');
            if (eq <= 0) continue;

            string key = raw.Substring(0, eq).Trim().ToLowerInvariant();
            string value = raw.Substring(eq + 1).Trim();

            switch (key)
            {
                case "enabled": enabled = value != "0" && !value.Equals("off", StringComparison.OrdinalIgnoreCase); break;
                case "port": if (int.TryParse(value, out int p) && p > 1023 && p < 65536) port = p; break;
                case "sensitivity": if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s > 0 && s < 50) sensitivity = s; break;
                case "wheel_scale": if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) && Math.Abs(w) < 50) wheelScale = w; break;
            }
        }
    }

    private void onMessage(DatagramSocket sender, DatagramSocketMessageReceivedEventArgs e)
    {
        string text;

        try
        {
            using var reader = e.GetDataReader();
            reader.UnicodeEncoding = UnicodeEncoding.Utf8;
            text = reader.ReadString(reader.UnconsumedBufferLength).Trim('\0', ' ', '\r', '\n');
        }
        catch
        {
            return;
        }

        if (text == "hello" || text == "ping")
        {
            peer = e.RemoteAddress;
            var (w, h) = getSize();
            var (cx, cy) = getPos();

            _ = sendAsync(e.RemoteAddress, e.RemotePort,
                $"{ack_name}:ready mode=1 cursor={fmt(cx * protocol_width / Math.Max(w, 1))},{fmt(cy * protocol_height / Math.Max(h, 1))} " +
                $"cursorw={fmt(cx)},{fmt(cy)} size={fmt(w)}x{fmt(h)} menu={fmt(w)}x{fmt(h)}");

            // The relay apps listen for status on a second port. This is always "menu" mode: osu! only ever wants a visible cursor.
            _ = sendAsync(e.RemoteAddress, status_port.ToString(CultureInfo.InvariantCulture),
                $"MODE:MENU cursorw={fmt(cx)},{fmt(cy)} size={fmt(w)}x{fmt(h)} menu={fmt(w)}x{fmt(h)}");

            log("mouse relay handshake from " + e.RemoteAddress.DisplayName);
            return;
        }

        if (!tryParse(text, out var p))
        {
            _ = sendAsync(e.RemoteAddress, e.RemotePort, ack_name + ":bad_packet");
            return;
        }

        if (Interlocked.Increment(ref packets) == 1)
            log("mouse relay: first packet from " + e.RemoteAddress.DisplayName);

        peer = e.RemoteAddress;

        lock (gate)
        {
            if (p.Absolute)
            {
                // An absolute position replaces any relative motion that has not been applied yet.
                hasAbsolute = true;
                absoluteWindow = p.AbsoluteWindow;
                absX = p.X;
                absY = p.Y;
                pendingDx = pendingDy = 0;
            }
            else
            {
                pendingDx += p.X;
                pendingDy += p.Y;
            }

            pendingWheel += p.Wheel;

            setButton(0, p.Left);
            setButton(1, p.Middle);
            setButton(2, p.Right);
            setButton(3, p.X1);
            setButton(4, p.X2);
        }

        queueFlush();
    }

    // Called with the lock held. -1 means "unchanged".
    private void setButton(int index, int value)
    {
        if (value < 0 || value == buttonState[index]) return;

        buttonState[index] = value;
        edges.Enqueue((index, value != 0));
    }

    private static string fmt(double v) => v.ToString("0", CultureInfo.InvariantCulture);

    private static bool tryParse(string s, out Packet p)
    {
        p = default;
        string body = s;

        if (s.StartsWith("ABSW:", StringComparison.Ordinal)) { p.Absolute = p.AbsoluteWindow = true; body = s.Substring(5); }
        else if (s.StartsWith("ABS:", StringComparison.Ordinal)) { p.Absolute = true; body = s.Substring(4); }

        string[] f = body.Split(',');
        if (f.Length != 8) return false;

        const NumberStyles ns = NumberStyles.Float;
        var inv = CultureInfo.InvariantCulture;

        if (!double.TryParse(f[0], ns, inv, out p.X) || !double.TryParse(f[1], ns, inv, out p.Y) || !double.TryParse(f[5], ns, inv, out p.Wheel)) return false;
        if (!int.TryParse(f[2], ns, inv, out p.Left) || !int.TryParse(f[3], ns, inv, out p.Right) || !int.TryParse(f[4], ns, inv, out p.Middle)) return false;
        if (!int.TryParse(f[6], ns, inv, out p.X1) || !int.TryParse(f[7], ns, inv, out p.X2)) return false;

        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Wheel)) return false;
        if (Math.Abs(p.X) > 1_000_000 || Math.Abs(p.Y) > 1_000_000 || Math.Abs(p.Wheel) > 1000) return false;

        return inRange(p.Left) && inRange(p.Right) && inRange(p.Middle) && inRange(p.X1) && inRange(p.X2);

        static bool inRange(int v) => v >= -1 && v <= 1;
    }

    private async Task sendAsync(HostName host, string remotePort, string text)
    {
        try
        {
            var s = socket;
            if (s == null) return;

            // Replying through the bound socket keeps the source port at 7331, which is what the relay apps expect.
            using var stream = await s.GetOutputStreamAsync(host, remotePort);
            using var writer = new DataWriter(stream) { UnicodeEncoding = UnicodeEncoding.Utf8 };
            writer.WriteString(text);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        catch
        {
            // Replies are best effort.
        }
    }

    // Packets can arrive at 1000 Hz. They are coalesced into one UI-thread flush at a time, so latency stays minimal under light load
    // and the UI queue never backs up under heavy load.
    private void queueFlush()
    {
        if (Interlocked.Exchange(ref flushQueued, 1) == 1)
            return;

        _ = dispatcher.RunAsync(CoreDispatcherPriority.High, flush);
    }

    private void flush()
    {
        double dx, dy, wheel, ax, ay;
        bool abs, absWindow;
        (int button, bool down)[] buttons;

        lock (gate)
        {
            dx = pendingDx; dy = pendingDy; wheel = pendingWheel;
            abs = hasAbsolute; absWindow = absoluteWindow; ax = absX; ay = absY;
            buttons = edges.ToArray();

            pendingDx = pendingDy = pendingWheel = 0;
            hasAbsolute = false;
            edges.Clear();
            flushQueued = 0;
        }

        try
        {
            var (w, h) = getSize();
            var (x, y) = getPos();
            double nx = x, ny = y;

            if (abs)
            {
                nx = absWindow ? ax : ax * w / protocol_width;
                ny = absWindow ? ay : ay * h / protocol_height;
            }
            else
            {
                nx += dx * sensitivity;
                ny += dy * sensitivity;
            }

            nx = Math.Clamp(nx, 0, Math.Max(w - 1, 0));
            ny = Math.Clamp(ny, 0, Math.Max(h - 1, 0));

            // Move first so a click lands where the cursor ended up.
            if (nx != x || ny != y || abs)
            {
                setPos(nx, ny);
                bridge.PostPointerMove((float)nx, (float)ny);
            }

            foreach (var (button, down) in buttons)
                bridge.PostPointerButton(button, down);

            if (wheel != 0)
                bridge.PostPointerWheel(0, (float)(wheel * wheelScale), true);
        }
        catch (Exception e)
        {
            log("mouse relay flush failed: " + e.Message);
        }
    }
}
