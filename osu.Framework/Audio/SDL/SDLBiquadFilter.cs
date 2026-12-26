// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

#if XBOX
using System;
using ManagedBass.Fx;

namespace osu.Framework.Audio.SDL
{
    /// <summary>
    /// Software replacement for the BASS FX biquad filter (RBJ cookbook formulas), for interleaved stereo.
    /// <see cref="Update"/> may be called from any thread while <see cref="Process"/> runs on the audio device thread.
    /// </summary>
    internal sealed class SDLBiquadFilter
    {
        private sealed record Coefficients(double B0, double B1, double B2, double A1, double A2);

        public readonly BQFParameters Parameters;
        public readonly int Priority;

        private volatile Coefficients coefficients;

        // Filter memory (transposed direct form II), only touched by the audio thread.
        private double z1Left, z2Left, z1Right, z2Right;

        public SDLBiquadFilter(BQFParameters parameters, int priority)
        {
            Parameters = parameters;
            Priority = priority;
            coefficients = calculate(parameters);
        }

        public void Update() => coefficients = calculate(Parameters);

        public void Process(Span<float> buffer)
        {
            var c = coefficients;

            for (int i = 0; i + 1 < buffer.Length; i += 2)
            {
                buffer[i] = step(c, buffer[i], ref z1Left, ref z2Left);
                buffer[i + 1] = step(c, buffer[i + 1], ref z1Right, ref z2Right);
            }
        }

        private static float step(Coefficients c, double x, ref double z1, ref double z2)
        {
            double y = c.B0 * x + z1;
            z1 = c.B1 * x - c.A1 * y + z2;
            z2 = c.B2 * x - c.A2 * y;

            // A bad input sample must not leave the filter stuck, and tiny tails are flushed to avoid slow denormals.
            if (!double.IsFinite(y)) { z1 = z2 = 0; return 0; }

            if (Math.Abs(z1) < 1e-20) z1 = 0;
            if (Math.Abs(z2) < 1e-20) z2 = 0;

            return (float)y;
        }

        private static Coefficients calculate(BQFParameters p)
        {
            const double rate = SDLAudioOutput.OUTPUT_RATE;

            double frequency = Math.Clamp(p.fCenter, 1.0, rate * 0.49);
            double w = 2 * Math.PI * frequency / rate;
            double cos = Math.Cos(w);
            double sin = Math.Sin(w);
            double a = Math.Pow(10, p.fGain / 40.0);
            double slope = p.fS > 0 ? p.fS : 1;

            double alpha;

            if (p.lFilter == BQFType.LowShelf || p.lFilter == BQFType.HighShelf)
                alpha = sin / 2 * Math.Sqrt(Math.Max(0, (a + 1 / a) * (1 / slope - 1) + 2));
            else if (p.fQ > 0)
                alpha = sin / (2 * p.fQ);
            else if (p.fBandwidth > 0)
                alpha = sin * Math.Sinh(Math.Log(2) / 2 * p.fBandwidth * w / sin);
            else
                alpha = sin / (2 * 0.7071);

            double k = 2 * Math.Sqrt(a) * alpha;
            double b0, b1, b2, a0 = 1 + alpha, a1 = -2 * cos, a2 = 1 - alpha;

            switch (p.lFilter)
            {
                case BQFType.LowPass:
                    b1 = 1 - cos;
                    b0 = b2 = b1 / 2;
                    break;

                case BQFType.HighPass:
                    b1 = -(1 + cos);
                    b0 = b2 = (1 + cos) / 2;
                    break;

                case BQFType.BandPass:
                    b0 = alpha; b1 = 0; b2 = -alpha;
                    break;

                case BQFType.BandPassQ:
                    b0 = sin / 2; b1 = 0; b2 = -sin / 2;
                    break;

                case BQFType.Notch:
                    b0 = 1; b1 = -2 * cos; b2 = 1;
                    break;

                case BQFType.AllPass:
                    b0 = 1 - alpha; b1 = -2 * cos; b2 = 1 + alpha;
                    break;

                case BQFType.PeakingEQ:
                    b0 = 1 + alpha * a; b1 = -2 * cos; b2 = 1 - alpha * a;
                    a0 = 1 + alpha / a; a2 = 1 - alpha / a;
                    break;

                case BQFType.LowShelf:
                    b0 = a * (a + 1 - (a - 1) * cos + k);
                    b1 = 2 * a * (a - 1 - (a + 1) * cos);
                    b2 = a * (a + 1 - (a - 1) * cos - k);
                    a0 = a + 1 + (a - 1) * cos + k;
                    a1 = -2 * (a - 1 + (a + 1) * cos);
                    a2 = a + 1 + (a - 1) * cos - k;
                    break;

                case BQFType.HighShelf:
                    b0 = a * (a + 1 + (a - 1) * cos + k);
                    b1 = -2 * a * (a - 1 + (a + 1) * cos);
                    b2 = a * (a + 1 + (a - 1) * cos - k);
                    a0 = a + 1 - (a - 1) * cos + k;
                    a1 = 2 * (a - 1 - (a + 1) * cos);
                    a2 = a + 1 - (a - 1) * cos - k;
                    break;

                default:
                    return new Coefficients(1, 0, 0, 0, 0);
            }

            return new Coefficients(b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);
        }
    }
}

#endif
