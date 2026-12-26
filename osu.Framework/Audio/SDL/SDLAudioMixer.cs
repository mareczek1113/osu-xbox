// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

#if XBOX
using System;
using System.Linq;
using ManagedBass;
using ManagedBass.Fx;
using osu.Framework.Audio.Mixing;
using osu.Framework.Logging;
using osu.Framework.Statistics;

namespace osu.Framework.Audio.SDL
{
    internal interface ISDLAudioChannel : IAudioChannel
    {
        /// <summary>Adds up to <paramref name="frames"/> frames of this channel (interleaved stereo, 48 kHz) into <paramref name="dst"/>. Called on the audio device thread.</summary>
        void Mix(Span<float> dst, int frames);
    }

    /// <summary>
    /// Software mixer for the SDL3 audio backend. Sums its channels into the shared output stream (see <see cref="SDLAudioOutput"/>).
    /// </summary>
    public class SDLAudioMixer : AudioMixer
    {
        private readonly object channelLock = new object();
        private volatile ISDLAudioChannel[] channels = Array.Empty<ISDLAudioChannel>();
        private bool warnedAboutEffects;
        private volatile SDLBiquadFilter[] filters = Array.Empty<SDLBiquadFilter>();
        private float[] effectBuffer = Array.Empty<float>();
        private bool reportedMixFailure;

        public SDLAudioMixer(AudioMixer? fallbackMixer, string identifier)
            : base(fallbackMixer, identifier)
        {
            SDLAudioOutput.Register(this);
        }

        internal void Render(Span<float> dst, int frames)
        {
            var activeFilters = filters;

            if (activeFilters.Length == 0)
            {
                mixChannels(dst, frames);
                return;
            }

            // Effects apply to this mixer only, so its channels are summed on their own before joining the output.
            if (effectBuffer.Length < dst.Length)
                effectBuffer = new float[dst.Length];

            Span<float> own = effectBuffer.AsSpan(0, dst.Length);
            own.Clear();
            mixChannels(own, frames);

            foreach (var filter in activeFilters)
                filter.Process(own);

            for (int i = 0; i < dst.Length; i++)
                dst[i] += own[i];
        }

        private void mixChannels(Span<float> dst, int frames)
        {
            var snapshot = channels;

            for (int i = 0; i < snapshot.Length; i++)
            {
                try
                {
                    snapshot[i].Mix(dst, frames);
                }
                catch (Exception e)
                {
                    // One broken channel must not silence everything else in the output block.
                    if (!reportedMixFailure)
                    {
                        reportedMixFailure = true;
                        Logger.Log($"Audio channel {snapshot[i].GetType().Name} failed to mix (mixer '{Identifier}'): {e}", LoggingTarget.Runtime, LogLevel.Important);
                    }
                }
            }
        }

        protected override void AddInternal(IAudioChannel channel)
        {
            if (channel is not ISDLAudioChannel c)
                throw new InvalidOperationException($"{channel.GetType().Name} cannot be mixed by the SDL audio backend.");

            lock (channelLock)
            {
                if (!channels.Contains(c))
                    channels = channels.Append(c).ToArray();
            }
        }

        protected override void RemoveInternal(IAudioChannel channel)
        {
            lock (channelLock)
                channels = channels.Where(c => !ReferenceEquals(c, channel)).ToArray();
        }

        internal void ChannelFree(ISDLAudioChannel channel) => RemoveInternal(channel);

        public override void AddEffect(IEffectParameter effect, int priority = 0)
        {
            if (effect is not BQFParameters parameters)
            {
                warnUnsupportedEffect(effect);
                return;
            }

            lock (channelLock)
            {
                if (!filters.Any(f => ReferenceEquals(f.Parameters, parameters)))
                    filters = filters.Append(new SDLBiquadFilter(parameters, priority)).OrderBy(f => f.Priority).ToArray();
            }
        }

        public override void RemoveEffect(IEffectParameter effect)
        {
            lock (channelLock)
                filters = filters.Where(f => !ReferenceEquals(f.Parameters, effect)).ToArray();
        }

        public override void UpdateEffect(IEffectParameter effect)
        {
            lock (channelLock)
                filters.FirstOrDefault(f => ReferenceEquals(f.Parameters, effect))?.Update();
        }

        private void warnUnsupportedEffect(IEffectParameter effect)
        {
            if (warnedAboutEffects)
                return;

            warnedAboutEffects = true;
            Logger.Log($"Audio effect {effect.GetType().Name} is not supported by this audio backend (mixer '{Identifier}').", LoggingTarget.Runtime, LogLevel.Important);
        }

        protected override void UpdateState()
        {
            FrameStatistics.Add(StatisticsCounterType.MixChannels, channels.Length);
            base.UpdateState();
        }

        protected override void Dispose(bool disposing)
        {
            SDLAudioOutput.Unregister(this);
            base.Dispose(disposing);
        }
    }
}

#endif