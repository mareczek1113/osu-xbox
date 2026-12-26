// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

#if XBOX

using System;
using System.Collections.Generic;
using osu.Framework.Extensions;
using osu.Framework.Extensions.IEnumerableExtensions;
using osu.Framework.Graphics.Veldrid;
using osu.Framework.Input;
using osu.Framework.Input.Handlers;
using osu.Framework.Input.Handlers.Joystick;
using osu.Framework.Input.Handlers.Keyboard;
using osu.Framework.Input.Handlers.Mouse;
using osu.Framework.Logging;

namespace osu.Framework.Platform.Xbox
{
    /// <summary>
    /// Game host for a packaged UWP app (Xbox in Dev Mode). Built only with <c>-p:XboxPort=true</c>.
    /// Unlike <see cref="XboxGameHost"/> it does not use SDL3 (which no longer supports UWP): the window is a XAML
    /// <c>SwapChainPanel</c> that the app supplies through a <see cref="UwpHostBridge"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="GameHost.Run"/> blocks, so call it from a background thread once the panel exists. The XAML UI thread must stay free.
    /// </remarks>
    public class UwpGameHost : GameHost
    {
        private readonly UwpHostBridge bridge;

        internal UwpGameHost(UwpHostBridge bridge, string gameName, HostOptions? options)
            : base(gameName, options)
        {
            this.bridge = bridge;
            bridge.Suspending += onSuspending;
        }

        private void onSuspending()
        {
            // A suspended app can be terminated without any further notice, so anything still waiting for the delayed background save goes to disk now.
            try
            {
                Config?.Save();
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to save settings while suspending.");
            }

            // Direct3D apps on UWP must trim the device when suspending, or the system may terminate them to reclaim memory.
            try
            {
                (Renderer as VeldridRenderer)?.Device?.Trim();
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to trim the graphics device while suspending.");
            }
        }

        protected override TextInputSource CreateTextInput() => new UwpTextInput(bridge);

        protected override IWindow CreateWindow(GraphicsSurfaceType preferredSurface)
        {
            if (preferredSurface != GraphicsSurfaceType.Direct3D11)
                throw new NotSupportedException($"The UWP host only supports Direct3D 11, not {preferredSurface}.");

            return new UwpWindow(bridge);
        }

        // There is no system clipboard to speak of on console.
        protected override Clipboard CreateClipboard() => new HeadlessClipboard();

        protected override IEnumerable<InputHandler> CreateAvailableInputHandlers() => new InputHandler[]
        {
            new UwpGamepadHandler(bridge),
            new UwpKeyboardHandler(bridge),
            new UwpMouseHandler(bridge),
        };

        public override IEnumerable<string> UserStoragePaths => (bridge.StoragePath ?? XboxPlatform.GetPersistentStoragePath()).Yield();

        public override Storage GetStorage(string path) => new NativeStorage(path, this);

        // There is no shell to hand files or URLs to.
        public override bool OpenFileExternally(string filename) => false;

        public override bool PresentFileExternally(string filename) => false;

        public override void OpenUrlExternally(string url)
        {
            if (!url.CheckIsValidUrl())
                throw new ArgumentException("The provided URL must be one of either http://, https:// or mailto: protocols.", nameof(url));

            if (bridge.LaunchUri?.Invoke(url) == true)
                return;

            Logger.Log($"The system did not open \"{url}\".", LoggingTarget.Runtime, LogLevel.Important);
        }
    }
}

#endif
