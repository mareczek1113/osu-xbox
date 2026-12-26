// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

#if XBOX

using System;
using System.Collections.Generic;
using osu.Framework.Bindables;
using osu.Framework.Input.StateChanges;
using osu.Framework.Statistics;

namespace osu.Framework.Input.Handlers.Joystick
{
    /// <summary>
    /// Gamepad input for UWP / Xbox. Polls <see cref="Platform.Xbox.UwpHostBridge.PollGamepad"/> once per input frame
    /// and emits the same <see cref="JoystickButton"/> / <see cref="JoystickAxisSource"/> inputs as the SDL gamepad path.
    /// </summary>
    public class UwpGamepadHandler : InputHandler
    {
        private static readonly GlobalStatistic<ulong> statistic_total_events = GlobalStatistics.Get<ulong>(StatisticGroupFor<UwpGamepadHandler>(), "Total events");

        private static readonly (Platform.Xbox.UwpGamepadButtons source, JoystickButton target)[] button_map =
        {
            // Follows the SDL3 gamepad mapping: GamePadX is Button1 and so on, so A/B/X/Y keep their physical positions.
            (Platform.Xbox.UwpGamepadButtons.X, JoystickButton.GamePadX),
            (Platform.Xbox.UwpGamepadButtons.A, JoystickButton.GamePadA),
            (Platform.Xbox.UwpGamepadButtons.B, JoystickButton.GamePadB),
            (Platform.Xbox.UwpGamepadButtons.Y, JoystickButton.GamePadY),
            (Platform.Xbox.UwpGamepadButtons.LeftShoulder, JoystickButton.GamePadLeftShoulder),
            (Platform.Xbox.UwpGamepadButtons.RightShoulder, JoystickButton.GamePadRightShoulder),
            (Platform.Xbox.UwpGamepadButtons.View, JoystickButton.GamePadBack),
            (Platform.Xbox.UwpGamepadButtons.Menu, JoystickButton.GamePadStart),
            (Platform.Xbox.UwpGamepadButtons.LeftThumbstick, JoystickButton.GamePadLeftStick),
            (Platform.Xbox.UwpGamepadButtons.RightThumbstick, JoystickButton.GamePadRightStick),
            (Platform.Xbox.UwpGamepadButtons.DPadUp, JoystickButton.GamePadDPadUp),
            (Platform.Xbox.UwpGamepadButtons.DPadDown, JoystickButton.GamePadDPadDown),
            (Platform.Xbox.UwpGamepadButtons.DPadLeft, JoystickButton.GamePadDPadLeft),
            (Platform.Xbox.UwpGamepadButtons.DPadRight, JoystickButton.GamePadDPadRight),
        };

        public BindableFloat DeadzoneThreshold { get; } = new BindableFloat(0.1f)
        {
            MinValue = 0,
            MaxValue = 0.95f,
            Precision = 0.005f,
        };

        public override string Description => "Gamepad (UWP)";

        public override bool IsActive => true;

        private readonly Platform.Xbox.UwpHostBridge bridge;

        private Platform.Xbox.UwpGamepadButtons lastButtons;
        private readonly float[] lastAxes = new float[6];
        private bool connected;

        public UwpGamepadHandler(Platform.Xbox.UwpHostBridge bridge)
        {
            this.bridge = bridge;


            // A real mouse (or touch) moved the cursor: continue from there when the stick is used next.
            bridge.PointerMoved += (x, y) =>
            {
                float scale = bridge.LogicalDpi / 96f;
                padX = x * scale;
                padY = y * scale;
                havePadPosition = true;
            };
        }

        public override void CollectPendingInputs(List<IInput> inputs)
        {
            if (Enabled.Value)
                poll();

            base.CollectPendingInputs(inputs);
        }

        private void poll()
        {
            var reading = bridge.PollGamepad?.Invoke();

            if (reading == null)
            {
                // Controller went away: release everything so nothing stays held.
                if (connected)
                {
                    connected = false;
                    apply(new Platform.Xbox.UwpGamepadReading());
                }

                return;
            }

            connected = true;
            apply(reading.Value);
        }

        private void apply(Platform.Xbox.UwpGamepadReading reading)
        {
            var changed = reading.Buttons ^ lastButtons;

            if (changed != Platform.Xbox.UwpGamepadButtons.None)
            {
                foreach (var (source, target) in button_map)
                {
                    if ((changed & source) == 0)
                        continue;

                    bool down = (reading.Buttons & source) != 0;
                    enqueue(new JoystickButtonInput(target, down));

                    // osu! has no default gamepad bindings, so the pad also acts as the keyboard/mouse keys it expects.
                    switch (source)
                    {
                        case Platform.Xbox.UwpGamepadButtons.Menu when MenuButtonPauses.Value:
                            enqueue(new KeyboardKeyInput(osuTK.Input.Key.Escape, down));
                            break;

                        case Platform.Xbox.UwpGamepadButtons.B when BackOnB.Value:
                            enqueue(new KeyboardKeyInput(osuTK.Input.Key.Escape, down));
                            break;

                        case Platform.Xbox.UwpGamepadButtons.Y when bridge.PadPointerEnabled:
                            // Right click (context menus, e.g. on a beatmap in song select).
                            enqueue(new MouseButtonInput(osuTK.Input.MouseButton.Right, down));
                            break;

                        case Platform.Xbox.UwpGamepadButtons.LeftShoulder when TapKeysOnShoulders.Value:
                            enqueue(new KeyboardKeyInput(osuTK.Input.Key.Z, down));
                            break;

                        case Platform.Xbox.UwpGamepadButtons.RightShoulder when TapKeysOnShoulders.Value:
                            enqueue(new KeyboardKeyInput(osuTK.Input.Key.X, down));
                            break;
                    }
                }

                lastButtons = reading.Buttons;
            }

            // WinRT thumbstick Y is up-positive; SDL (and therefore the rest of the framework) is down-positive.
            applyAxis(0, JoystickAxisSource.GamePadLeftStickX, reading.LeftThumbstickX);
            applyAxis(1, JoystickAxisSource.GamePadLeftStickY, -reading.LeftThumbstickY);
            applyAxis(2, JoystickAxisSource.GamePadLeftTrigger, reading.LeftTrigger);
            applyAxis(3, JoystickAxisSource.GamePadRightStickX, reading.RightThumbstickX);
            applyAxis(4, JoystickAxisSource.GamePadRightStickY, -reading.RightThumbstickY);
            applyAxis(5, JoystickAxisSource.GamePadRightTrigger, reading.RightTrigger);

            double nowT = scrollClock.Elapsed.TotalSeconds;
            double dt = Math.Min(nowT - lastScrollTime, 0.1);
            lastScrollTime = nowT;

            // The stick that is not moving the cursor scrolls menus.
            applyRightStickScroll(PointerOnRightStick.Value ? reading.LeftThumbstickY : reading.RightThumbstickY, dt);
            applyPadPointer(reading, dt);
        }

        /// <summary>
        /// Pad pointer speed multiplier. 1 crosses a 1080p screen in roughly 1.7 seconds at full tilt.
        /// </summary>
        public BindableFloat PointerSpeed { get; } = new BindableFloat(1f)
        {
            MinValue = 0.2f,
            MaxValue = 4f,
            Precision = 0.05f,
        };

        /// <summary>
        /// Response curve exponent. 1 is linear; higher values give finer control near the centre and keep full speed at full tilt.
        /// </summary>
        public BindableFloat PointerCurve { get; } = new BindableFloat(1.6f)
        {
            MinValue = 1f,
            MaxValue = 3f,
            Precision = 0.1f,
        };

        /// <summary>
        /// Speed multiplier while the left trigger is held (precision mode).
        /// </summary>
        public BindableFloat PrecisionSpeed { get; } = new BindableFloat(0.3f)
        {
            MinValue = 0.1f,
            MaxValue = 1f,
            Precision = 0.05f,
        };

        /// <summary>
        /// Whether the Menu button also sends Escape, which pauses the game while playing a beatmap (and goes back in menus).
        /// It is always reported as the normal gamepad Start button too, so it can still be bound separately.
        /// </summary>
        public BindableBool MenuButtonPauses { get; } = new BindableBool(true);

        /// <summary>
        /// Whether B also sends Escape (back in menus; pauses while playing, like the Menu button).
        /// </summary>
        public BindableBool BackOnB { get; } = new BindableBool(true);

        /// <summary>
        /// Whether the left and right bumpers also press Z and X, the default osu!standard tap keys (A, the left click, is the first tap button too).
        /// </summary>
        public BindableBool TapKeysOnShoulders { get; } = new BindableBool(true);

        /// <summary>
        /// Which stick moves the cursor. False: left stick moves it and the right stick scrolls. True: right stick moves it and the left stick scrolls.
        /// </summary>
        public BindableBool PointerOnRightStick { get; } = new BindableBool(false);

        private float padX, padY;
        private bool havePadPosition;
        private bool padClickDown;

        private void applyPadPointer(Platform.Xbox.UwpGamepadReading reading, double dt)
        {
            if (!bridge.PadPointerEnabled)
                return;

            var size = bridge.PixelSize;
            float width = size.Width;
            float height = size.Height;

            if (!havePadPosition)
            {
                padX = width / 2;
                padY = height / 2;
                havePadPosition = true;
                enqueue(new MousePositionAbsoluteInput { Position = new osuTK.Vector2(padX, padY) });
            }

            // A is the left mouse button. It is still reported as a normal gamepad button as well.
            bool aDown = (reading.Buttons & Platform.Xbox.UwpGamepadButtons.A) != 0;

            if (aDown != padClickDown)
            {
                padClickDown = aDown;
                enqueue(new MouseButtonInput(osuTK.Input.MouseButton.Left, aDown));
            }

            bool useRight = PointerOnRightStick.Value;
            float stickX = useRight ? reading.RightThumbstickX : reading.LeftThumbstickX;
            float stickY = useRight ? reading.RightThumbstickY : reading.LeftThumbstickY;

            float x = curve(JoystickHandler.RescaleByDeadzone(stickX, DeadzoneThreshold.Value));
            // WinRT thumbstick Y is up-positive, screen Y is down-positive.
            float y = curve(-JoystickHandler.RescaleByDeadzone(stickY, DeadzoneThreshold.Value));

            if (x == 0 && y == 0)
                return;

            float precision = reading.LeftTrigger > 0.5f ? PrecisionSpeed.Value : 1f;
            float speed = 1100f * (height / 1080f) * PointerSpeed.Value * precision;

            padX = Math.Clamp(padX + x * speed * (float)dt, 0, width - 1);
            padY = Math.Clamp(padY + y * speed * (float)dt, 0, height - 1);

            enqueue(new MousePositionAbsoluteInput { Position = new osuTK.Vector2(padX, padY) });

            float scale = bridge.LogicalDpi / 96f;
            bridge.ReportPadPointer(padX / scale, padY / scale);
        }

        private float curve(float value) => value == 0 ? 0 : MathF.Sign(value) * MathF.Pow(MathF.Abs(value), PointerCurve.Value);

        /// <summary>
        /// How fast the right stick scrolls at full tilt, in wheel notches per second (one notch is <c>ScrollDistance</c> = 80 pixels).
        /// </summary>
        public BindableFloat ScrollSpeed { get; } = new BindableFloat(8f)
        {
            MinValue = 1,
            MaxValue = 30,
            Precision = 0.5f,
        };

        private readonly System.Diagnostics.Stopwatch scrollClock = System.Diagnostics.Stopwatch.StartNew();
        private double lastScrollTime;

        private void applyRightStickScroll(float rawY, double dt)
        {
            float value = JoystickHandler.RescaleByDeadzone(rawY, DeadzoneThreshold.Value);
            if (value == 0 || dt <= 0)
                return;

            // WinRT thumbstick Y is up-positive, and so is a wheel delta (stick up = scroll up).
            float notches = (float)(value * ScrollSpeed.Value * dt);
            enqueue(new MouseScrollRelativeInput { Delta = new osuTK.Vector2(0, notches), IsPrecise = true });
        }

        private void applyAxis(int index, JoystickAxisSource source, float raw)
        {
            float value = JoystickHandler.RescaleByDeadzone(raw, DeadzoneThreshold.Value);

            if (value == lastAxes[index])
                return;

            lastAxes[index] = value;
            enqueue(new JoystickAxisInput(new JoystickAxis(source, value)));
        }

        private void enqueue(IInput input)
        {
            PendingInputs.Enqueue(input);
            FrameStatistics.Increment(StatisticsCounterType.JoystickEvents);
            statistic_total_events.Value++;
        }
    }
}

#endif
