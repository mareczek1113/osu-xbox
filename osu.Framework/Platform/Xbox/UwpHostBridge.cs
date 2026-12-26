// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

#if XBOX

using System;
using System.Drawing;
using System.Threading;

namespace osu.Framework.Platform.Xbox
{
    /// <summary>
    /// The contract between a UWP app project and the framework.
    /// The framework itself has no WinRT dependency: the UWP app creates a XAML <c>SwapChainPanel</c>, creates one of these,
    /// and keeps it up to date from the UI thread. <see cref="UwpWindow"/> reads it from the framework's window thread.
    /// </summary>
    /// <remarks>
    /// All setters are safe to call from the UI thread while the game runs on its own threads.
    /// </remarks>
    public sealed class UwpHostBridge
    {
        private int pixelWidth = 1920;
        private int pixelHeight = 1080;
        private int dpiBits = BitConverter.SingleToInt32Bits(96f);
        private int active = 1;
        private int exitRequested;

        /// <summary>
        /// Native COM pointer of the XAML <c>SwapChainPanel</c> (e.g. from <c>WinRT.MarshalInspectable&lt;SwapChainPanel&gt;.FromManaged</c>).
        /// Must be set before the game host is run.
        /// </summary>
        public IntPtr SwapChainPanelPointer { get; set; }

        /// <summary>
        /// Runs an action on the XAML UI thread and returns once it has completed (e.g. <c>CoreDispatcher.RunAsync</c> + wait).
        /// XAML objects have UI thread affinity: attaching the swap chain to the panel from the framework's thread can report success
        /// without anything being shown. Must be set before the game host is run, and must not be called from the UI thread itself
        /// by the app's own code while it blocks waiting for the host.
        /// </summary>
        public Action<Action>? RunOnUiThread { get; set; }

        /// <summary>
        /// Writable folder for settings, beatmaps and scores. Normally <c>ApplicationData.Current.LocalFolder.Path</c>.
        /// </summary>
        public string? StoragePath { get; set; }

        /// <summary>
        /// The panel size in physical pixels.
        /// </summary>
        public Size PixelSize => new Size(Volatile.Read(ref pixelWidth), Volatile.Read(ref pixelHeight));

        /// <summary>
        /// The logical DPI of the panel (96 = 100% scale).
        /// </summary>
        public float LogicalDpi => BitConverter.Int32BitsToSingle(Volatile.Read(ref dpiBits));

        /// <summary>
        /// Whether the app window is currently active (has focus / is visible).
        /// </summary>
        public bool IsActive => Volatile.Read(ref active) != 0;

        /// <summary>
        /// Whether the app asked to close (e.g. the system or user closed it).
        /// </summary>
        public bool ExitRequested => Volatile.Read(ref exitRequested) != 0;

        /// <summary>
        /// Raised when <see cref="PixelSize"/> or <see cref="LogicalDpi"/> change.
        /// </summary>
        public event Action? SizeChanged;

        /// <summary>
        /// Raised when the app is being suspended. Raised on the thread that calls <see cref="NotifySuspending"/>.
        /// </summary>
        public event Action? Suspending;

        /// <summary>
        /// Raised when the app resumes from suspension.
        /// </summary>
        public event Action? Resumed;

        /// <summary>
        /// Raised when the system is low on memory.
        /// </summary>
        public event Action? LowMemory;

        /// <summary>
        /// Updates the panel size. Call from the XAML <c>SizeChanged</c> handler.
        /// </summary>
        /// <param name="pixelWidth">Width in physical pixels (logical width * scale).</param>
        /// <param name="pixelHeight">Height in physical pixels.</param>
        /// <param name="logicalDpi">The logical DPI (<c>DisplayInformation.LogicalDpi</c>).</param>
        public void SetSize(int pixelWidth, int pixelHeight, float logicalDpi)
        {
            Volatile.Write(ref this.pixelWidth, Math.Max(1, pixelWidth));
            Volatile.Write(ref this.pixelHeight, Math.Max(1, pixelHeight));
            Volatile.Write(ref dpiBits, BitConverter.SingleToInt32Bits(logicalDpi > 0 ? logicalDpi : 96f));
            SizeChanged?.Invoke();
        }

        public void SetActive(bool isActive) => Volatile.Write(ref active, isActive ? 1 : 0);

        /// <summary>
        /// Returns the current state of the primary gamepad, or null if none is connected
        /// (e.g. <c>Gamepad.Gamepads.FirstOrDefault()?.GetCurrentReading()</c> mapped to a <see cref="UwpGamepadReading"/>).
        /// The framework calls this from its own input thread once per input frame, so it must be safe to call from any thread
        /// (<c>Windows.Gaming.Input.Gamepad</c> is).
        /// </summary>
        public Func<UwpGamepadReading?>? PollGamepad { get; set; }

        /// <summary>
        /// Raised when a key changes state. Arguments: <c>Windows.System.VirtualKey</c> value, whether it is now down.
        /// </summary>
        public event Action<int, bool>? KeyChanged;

        /// <summary>
        /// Raised when the pointer moves. Arguments: position in logical (DIP) pixels relative to the panel.
        /// </summary>
        public event Action<float, float>? PointerMoved;

        /// <summary>
        /// Raised when a pointer button changes state. Arguments: button (0 left, 1 middle, 2 right, 3 back, 4 forward), whether it is now down.
        /// </summary>
        public event Action<int, bool>? PointerButtonChanged;

        /// <summary>
        /// Raised when the pointer wheel moves. Arguments: horizontal and vertical delta in notches (positive Y scrolls up), whether the delta is precise.
        /// </summary>
        public event Action<float, float, bool>? PointerWheelChanged;

        /// <summary>
        /// Call from the CoreWindow <c>KeyDown</c> / <c>KeyUp</c> handlers.
        /// </summary>
        public void PostKey(int virtualKey, bool down) => KeyChanged?.Invoke(virtualKey, down);

        /// <summary>
        /// Call from the panel's <c>PointerMoved</c> handler, with the position in DIPs.
        /// </summary>
        public void PostPointerMove(float x, float y) => PointerMoved?.Invoke(x, y);

        /// <summary>
        /// When true the system pointer is switched off and <see cref="Input.Handlers.Joystick.UwpGamepadHandler"/> drives the cursor from the pad
        /// (left stick moves, A clicks). Set once at startup by the host app.
        /// </summary>
        public bool PadPointerEnabled { get; set; }

        /// <summary>
        /// Multiplier applied by the host to raw mouse movement when it drives the cursor itself. Kept in sync with the gamepad handler's setting.
        /// </summary>
        public float RawMouseSensitivity { get; set; } = 1f;

        /// <summary>
        /// Raised (with the position in DIPs) when the pad moves its cursor, so other pointer sources can continue from where it is.
        /// </summary>
        public event Action<float, float>? PadPointerMoved;

        public void ReportPadPointer(float x, float y) => PadPointerMoved?.Invoke(x, y);

        public void PostPointerButton(int button, bool down) => PointerButtonChanged?.Invoke(button, down);

        public void PostPointerWheel(float deltaX, float deltaY, bool precise) => PointerWheelChanged?.Invoke(deltaX, deltaY, precise);

        /// <summary>
        /// Raised when the user has entered text, from a hardware keyboard or the on-screen keyboard. Arguments: the text to insert.
        /// </summary>
        public event Action<string>? TextReceived;

        /// <summary>
        /// Called by the framework when it starts (<c>true</c>) or stops (<c>false</c>) wanting text from the user, from a framework thread.
        /// The app should show or hide the on-screen keyboard and forward what is typed with <see cref="PostText"/> / <see cref="PostChar"/>.
        /// It can be called with <c>true</c> repeatedly while a session is already active, so it must be idempotent.
        /// </summary>
        public Action<bool>? SetTextInputActive { get; set; }

        /// <summary>
        /// Asks the system to open a URI (e.g. <c>Launcher.LaunchUriAsync</c>). Returns whether the request was accepted.
        /// Called from a framework thread; the app is responsible for marshalling to the UI thread.
        /// </summary>
        public Func<string, bool>? LaunchUri { get; set; }

        private char pendingHighSurrogate;

        /// <summary>
        /// Call from the CoreWindow <c>CharacterReceived</c> handler with the UTF-16 code unit.
        /// Control characters are dropped (backspace, enter and the like arrive as key events), and surrogate pairs are joined.
        /// </summary>
        public void PostChar(char c)
        {
            if (char.IsControl(c))
                return;

            if (char.IsHighSurrogate(c))
            {
                pendingHighSurrogate = c;
                return;
            }

            if (char.IsLowSurrogate(c))
            {
                if (pendingHighSurrogate == 0)
                    return;

                string pair = new string(new[] { pendingHighSurrogate, c });
                pendingHighSurrogate = (char)0;
                PostText(pair);
                return;
            }

            pendingHighSurrogate = (char)0;
            PostText(c.ToString());
        }

        /// <summary>
        /// Call with committed text from the on-screen keyboard or an input method.
        /// </summary>
        public void PostText(string text)
        {
            if (!string.IsNullOrEmpty(text))
                TextReceived?.Invoke(text);
        }


        public void NotifySuspending() => Suspending?.Invoke();

        public void NotifyResumed() => Resumed?.Invoke();

        public void NotifyLowMemory() => LowMemory?.Invoke();

        /// <summary>
        /// Asks the game to exit.
        /// </summary>
        public void RequestExit() => Volatile.Write(ref exitRequested, 1);
    }
}

#endif
