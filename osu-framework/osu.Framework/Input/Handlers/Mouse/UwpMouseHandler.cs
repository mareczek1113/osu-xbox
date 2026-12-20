// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

#if XBOX

using osu.Framework.Bindables;
using osu.Framework.Input.StateChanges;
using osu.Framework.Platform.Xbox;
using osu.Framework.Statistics;
using osuTK;
using osuTK.Input;

namespace osu.Framework.Input.Handlers.Mouse
{
    /// <summary>
    /// Mouse / pointer input for UWP / Xbox, fed by the <see cref="UwpHostBridge"/> pointer events (absolute positions only).
    /// </summary>
    public class UwpMouseHandler : InputHandler
    {
        private static readonly GlobalStatistic<ulong> statistic_total_events = GlobalStatistics.Get<ulong>(StatisticGroupFor<UwpMouseHandler>(), "Total events");

        public override string Description => "Mouse (UWP)";

        public override bool IsActive => true;

        private readonly UwpHostBridge bridge;

        /// <summary>
        /// Sensitivity of a USB mouse when the host moves the cursor from raw mouse movement (pointer mode "hybrid").
        /// </summary>
        public BindableFloat MouseSpeed { get; } = new BindableFloat(1f)
        {
            MinValue = 0.2f,
            MaxValue = 5f,
            Precision = 0.05f,
        };

        public UwpMouseHandler(UwpHostBridge bridge)
        {
            this.bridge = bridge;

            MouseSpeed.BindValueChanged(v => bridge.RawMouseSensitivity = v.NewValue, true);
        }

        public override bool Initialize(Platform.GameHost host)
        {
            if (!base.Initialize(host))
                return false;

            Enabled.BindValueChanged(e =>
            {
                if (e.NewValue)
                {
                    bridge.PointerMoved += handleMove;
                    bridge.PointerButtonChanged += handleButton;
                    bridge.PointerWheelChanged += handleWheel;
                }
                else
                {
                    bridge.PointerMoved -= handleMove;
                    bridge.PointerButtonChanged -= handleButton;
                    bridge.PointerWheelChanged -= handleWheel;
                }
            }, true);

            return true;
        }

        // The bridge reports DIPs, but the framework's input space is physical pixels (Root.Size = ClientSize), so scale up.
        // Without this the cursor only covers 1/scale of the screen (e.g. the top left quarter at 200%).
        private void handleMove(float x, float y) => enqueue(new MousePositionAbsoluteInput { Position = new Vector2(x, y) * (bridge.LogicalDpi / 96f) });

        private void handleButton(int button, bool down)
        {
            var mapped = button switch
            {
                0 => MouseButton.Left,
                1 => MouseButton.Middle,
                2 => MouseButton.Right,
                3 => MouseButton.Button1,
                4 => MouseButton.Button2,
                _ => (MouseButton?)null
            };

            if (mapped != null)
                enqueue(new MouseButtonInput(mapped.Value, down));
        }

        private void handleWheel(float dx, float dy, bool precise) => enqueue(new MouseScrollRelativeInput { Delta = new Vector2(dx, dy), IsPrecise = precise });

        private void enqueue(IInput input)
        {
            PendingInputs.Enqueue(input);
            FrameStatistics.Increment(StatisticsCounterType.MouseEvents);
            statistic_total_events.Value++;
        }
    }
}

#endif
