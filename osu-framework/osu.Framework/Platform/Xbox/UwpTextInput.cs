// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

#if XBOX

using osu.Framework.Input;

namespace osu.Framework.Platform.Xbox
{
    /// <summary>
    /// Text input for the UWP host. The app owns the actual keyboard (hardware characters and the on-screen keyboard) and
    /// forwards text through <see cref="UwpHostBridge"/>; this just starts and stops that session and relays what comes back.
    /// </summary>
    /// <remarks>
    /// The Xbox on-screen keyboard delivers committed text only, so there is no IME composition to forward.
    /// </remarks>
    internal class UwpTextInput : TextInputSource
    {
        private readonly UwpHostBridge bridge;
        private bool listening;

        public UwpTextInput(UwpHostBridge bridge)
        {
            this.bridge = bridge;
        }

        protected override void ActivateTextInput(TextInputProperties properties)
        {
            if (!listening)
            {
                bridge.TextReceived += TriggerTextInput;
                listening = true;
            }

            bridge.SetTextInputActive?.Invoke(true);
        }

        protected override void EnsureTextInputActivated(TextInputProperties properties) => bridge.SetTextInputActive?.Invoke(true);

        protected override void DeactivateTextInput()
        {
            if (listening)
            {
                bridge.TextReceived -= TriggerTextInput;
                listening = false;
            }

            bridge.SetTextInputActive?.Invoke(false);
        }
    }
}

#endif