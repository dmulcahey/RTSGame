#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    // Original modal score and effects, synthesized once at startup. The audio
    // thread only plays sample buffers. No looping broadband noise beds.
    internal static class FieldSounds
    {
        private const int Rate = 48000;
        private const double Tau = 2 * Math.PI;

        private sealed class Sample
        {
            private readonly float[] data;
            private readonly int channels, frames;
            public float Pan { get; set; }

            public Sample(float seconds, bool stereo = false)
            {
                channels = stereo ? 2 : 1;
                frames = (int)(seconds * Rate);
                data = new float[frames * channels];
            }

            // Damped mode with a smooth onset. Sweep is in Hz per second.
            public void Ring(float start, float hz, float gain, float decay,
                float attack = .003f, float sweep = 0)
            {
                int first = (int)(start * Rate);
                int last = Math.Min(frames, first + (int)(8 * decay * Rate));
                float left = (float)Math.Sqrt(1 - Pan);
                float right = (float)Math.Sqrt(1 + Pan);
                double amplitude = gain;
                double release = Math.Exp(-1 / (Rate * decay));
                double rise = Math.Exp(-1 / (Rate * attack));
                double fade = 1;
                double phase = 0;
                double frequency = Tau * hz / Rate;
                double change = Tau * sweep / Rate / Rate;
                for (int i = first; i < last; i++)
                {
                    double envelope = amplitude * (1 - fade) * (1 - fade);
                    float value = (float)(envelope * Math.Sin(phase));
                    data[i * channels] += value * left;
                    if (channels == 2) data[i * channels + 1] += value * right;
                    frequency += change;
                    phase += frequency;
                    amplitude *= release;
                    fade *= rise;
                }
            }

            // One pressure impulse from a collapsing air pocket. This is the derivative
            // of x(1-x²)^4 over [-1, 1]. It has zero area and smooth, silent endpoints.
            public void Pulse(float start, float seconds, float gain)
            {
                int first = (int)(start * Rate);
                int width = Math.Max(2, (int)(seconds * Rate));
                int last = Math.Min(frames, first + width);
                float left = gain * Mathf.Sqrt(1 - Pan);
                float right = gain * Mathf.Sqrt(1 + Pan);
                for (int i = first; i < last; i++)
                {
                    float x = 2f * (i - first) / (width - 1) - 1;
                    float edge = 1 - x * x;
                    float pressure = (1 - 9 * x * x) * edge * edge * edge;
                    data[i * channels] += pressure * left;
                    if (channels == 2) data[i * channels + 1] += pressure * right;
                }
            }

            public void Echo(float delay, float gain)
            {
                int offset = (int)(delay * Rate) * channels;
                for (int channel = 0; channel < channels; channel++)
                {
                    float reflection = 0;
                    for (int i = offset + channel; i < data.Length; i += channels)
                    {
                        reflection += .26f * (data[i - offset] - reflection);
                        data[i] += reflection * gain;
                    }
                }
            }

            public AudioClip Finish(string title, float peak, bool loop = false)
            {
                int fade = loop ? Rate / 2 : Math.Min(frames, Rate / 25);
                int length = loop ? frames - fade : frames;
                for (int i = 0; i < fade; i++)
                {
                    float mix = i / (float)(fade - 1);
                    mix *= mix * (3 - 2 * mix);
                    for (int channel = 0; channel < channels; channel++)
                    {
                        int index = i * channels + channel;
                        if (loop) data[index] = data[index] * mix + data[length * channels + index] * (1 - mix);
                        else data[(length - fade) * channels + index] *= 1 - mix;
                    }
                }
                int samples = length * channels;
                float maximum = .0001f;
                for (int i = 0; i < samples; i++) maximum = Math.Max(maximum, Math.Abs(data[i]));
                float scale = peak / maximum;
                for (int i = 0; i < samples; i++) data[i] *= scale;
                var clip = AudioClip.Create(title, length, channels, Rate, false);
                if (!clip.SetData(data.AsSpan(0, samples), 0))
                    throw new InvalidOperationException("Failed to load sample " + title);
                return clip;
            }
        }

        public static AudioClip River()
        {
            // Sparse, pitched droplets along the spillway. The long gaps are silent.
            var water = new Sample(17.63f);
            var random = new System.Random(354);
            for (int i = 0; i < 33; i++)
            {
                float t = .6f + (i / 6) * 2.7f + (float)random.NextDouble() * 1.38f;
                float pitch = 235 + (float)random.NextDouble() * 530;
                water.Ring(t, pitch, .3f + .7f * (float)random.NextDouble(), .051f, .012f, pitch * 1.7f);
                water.Ring(t + .055f, pitch * .64f, .27f, .083f, .026f, pitch * .24f);
            }
            return water.Finish("Spillway droplets", .0055f, true);
        }

        public static AudioClip Wind()
        {
            // Aeolian cable modes, a distant answering fifth with a slow beat.
            var wire = new Sample(23.1f);
            wire.Ring(1.7f, 110.1f, .8f, 3.2f, 1.72f, -.12f);
            wire.Ring(1.9f, 110.64f, .59f, 3.6f, 1.83f, -.14f);
            wire.Ring(3.85f, 219.7f, .24f, 2.7f, 1.25f, .1f);
            wire.Ring(13.7f, 146.67f, .66f, 3.81f, 2.05f, .06f);
            wire.Ring(14.3f, 220.1f, .29f, 2.85f, 1.21f, -.14f);
            return wire.Finish("Suspension cables", .0068f, true);
        }

        public static AudioClip Bow()
        {
            var bow = new Sample(8.5f);
            bow.Ring(0, 73.42f, .61f, 3.5f, .45f);
            bow.Ring(0, 146.83f, 1, 3.2f, .42f);
            bow.Ring(.08f, 147.17f, .53f, 2.8f, .58f, -.03f);
            bow.Ring(.13f, 220.25f, .37f, 2.1f, .4f);
            bow.Ring(.22f, 293.48f, .31f, 2.8f, .86f);
            bow.Ring(.05f, 440.46f, .17f, 1.8f, .42f);
            return bow.Finish("Bowed relay", .062f);
        }

        public static AudioClip Glass()
        {
            var glass = new Sample(3.91f);
            glass.Ring(0, 293.67f, .8f, .94f, .015f);
            glass.Ring(.004f, 294.27f, .25f, .75f, .018f);
            glass.Ring(0, 587.4f, .44f, .27f, .007f);
            glass.Ring(0, 884.3f, .18f, .08f);
            glass.Ring(0, 1479, .09f, .039f);
            glass.Ring(.31f, 293.4f, .24f, 1.21f, .16f);
            glass.Ring(.49f, 588.4f, .08f, .82f, .26f);
            return glass.Finish("Signal glass", .071f);
        }

        public static AudioClip Trot(bool right)
        {
            // Isolated sole contact, return spring and tiny two-stage joint lock.
            var step = new Sample(.26f);
            float pitch = right ? 1.08f : 1;
            step.Ring(.004f, 86 * pitch, 1.15f, .041f, .004f, -165);
            step.Ring(.006f, 174 * pitch, .57f, .026f, .004f, -95);
            step.Ring(.019f, 310 * pitch, .16f, .025f, .003f, 110);
            step.Ring(.024f, 571 * pitch, .21f, .018f, .002f, 82);
            step.Ring(.037f, 842 * pitch, .14f, .013f, .002f);
            step.Ring(.051f, 116 * pitch, .3f, .036f, .007f);
            return step.Finish(right ? "Right diagonal" : "Left diagonal", .067f);
        }

        private static void WaterEntry(Sample fall, float entry, float speed, float strength, int section)
        {
            var random = new System.Random(9901 + section);
            float Range(float low, float high) => low + (high - low) * (float)random.NextDouble();
            const float gravity = 9.81f;
            // More spray at higher entry speeds. Share the available energy across
            // the extra impulses so overlapping sections leave room for warnings.
            float density = Mathf.Clamp(speed / 7.6f, .25f, 1.45f);
            float gain = strength / Mathf.Sqrt(density);

            // Keel strike, recoil and venting. Larger, slower pockets make a
            // low rush that breaks into separate lobes as the cavity closes.
            fall.Pulse(entry, Range(.019f, .026f), 1.21f * strength);
            fall.Pulse(entry + .004f, Range(.006f, .01f), -.49f * strength);
            fall.Pulse(entry + Range(.022f, .038f), Range(.025f, .04f), -.81f * strength);
            int pockets = Mathf.RoundToInt(126 * density);
            for (int i = 0; i < pockets; i++)
            {
                float age = Range(0, 1);
                float t = entry + .008f + age * age * .93f;
                float power = gain * Range(.18f, .54f) * (1 - .67f * age);
                fall.Pulse(t, Range(.009f, .034f), i % 2 == 0 ? power : -power);
            }

            // Match ValleySpray's sheet and droplet velocity ranges. The returning
            // curtain arrives in clumps after a round trip under gravity.
            int sheets = Mathf.RoundToInt(32 * density);
            for (int i = 0; i < sheets; i++)
            {
                float rise = Mathf.Clamp(speed * .76f + Range(-1.5f, 1.5f), 3.84f, 7.87f);
                float t = entry + 2 * rise / gravity + Range(0, .13f);
                fall.Pulse(t, Range(.008f, .023f), gain * Range(.08f, .26f));
            }

            float jet = Mathf.Clamp(speed, 5.7f, 9.8f);
            // Two edges, 17 sampled columns and seven drops each for keel and road.
            int drops = Mathf.RoundToInt(2 * 17 * 7 * 2 * density);
            for (int i = 0; i < drops; i++)
            {
                // Small droplets break at entry. The rest fall back from the
                // lip and road surface, leaving only sparse, soft taps at the end.
                float delay = Range(0, .14f);
                if (i % 3 != 0)
                {
                    float launch = jet * (i % 2 == 0 ? .92f : 1.14f) * Range(.53f, 1.21f);
                    delay += 2 * Mathf.Min(11.81f, launch) / gravity;
                }
                float width = Range(.00145f, .0048f);
                float power = gain * Range(.046f, .16f) * (1 - .34f * delay);
                fall.Pulse(entry + delay, width, power);
                fall.Pulse(entry + delay + width * Range(.6f, 1.6f), width * 1.37f, -.38f * power);
            }
        }

        public static AudioClip Failure(Vector4[] contacts)
        {
            // Keep every entry on the same sample clock as the steel giving way.
            // One Unity voice also keeps the five tails together through pause and reset.
            const float duration = 5.3f;
            var fall = new Sample(duration, stereo: true);
            // Keep the tearing attack. Let the longer steel modes decay in place
            // so their pitch does not slide down through the water returns.
            var spread = new System.Random(9231);
            float Random(float min, float max) => min + (max - min) * (float)spread.NextDouble();
            void Impact(float t, float pitch, float power)
            {
                fall.Ring(t, 64 * pitch, 1.3f * power, .21f, .009f);
                fall.Ring(t, 95 * pitch, .91f * power, .15f, .006f);
                fall.Ring(t + .008f, 184 * pitch, .51f * power, .16f, .004f);
                fall.Ring(t + .005f, 297 * pitch, .42f * power, .17f, .004f);
                fall.Ring(t + .03f, 437 * pitch, .22f * power, .14f, .008f);
                fall.Ring(t + .002f, 911 * pitch, .26f * power, .07f, .002f, -50);
                fall.Ring(t, 1331 * pitch, .21f * power, .054f, .003f);
                fall.Ring(t + .118f, 116 * pitch, .32f * power, .19f, .036f);
                fall.Ring(t + .251f, 290 * pitch, .09f * power, .15f, .032f);
            }
            Impact(0, 1, .8f);
            Impact(.27f, .72f, .63f);
            Impact(.49f, 1.15f, .52f);
            // Inharmonic resonances from individual brackets, shearing
            // bolts and the heavy slab. Scatter arrival and decay times so
            // the steel sounds fractured instead of a single sustained pitch.
            void Fracture(float when, float strength, int count)
            {
                for (int i = 0; i < count; i++)
                {
                    float f = Random(0, 1);
                    float hz = 118 + 4350 * f * f;
                    float delay = Random(0, 1);
                    float onset = when + .097f * delay * delay;
                    float volume = strength * (.25f + .75f * (1 - f)) * Random(.55f, 1);
                    fall.Ring(onset, hz, volume, Random(.014f, .102f) * (1 - .66f * f),
                        .0015f, Random(-90, 90));
                }
            }
            Fracture(0, .29f, 64);
            Fracture(.052f, .21f, 39);
            Fracture(.247f, .26f, 56);
            Fracture(.324f, .19f, 42);
            Fracture(.485f, .28f, 43);
            Fracture(.622f, .16f, 49);
            for (int section = 0; section < contacts.Length; section++)
            {
                Vector4 hit = contacts[section];
                float entry = hit.w;
                if (!(entry >= 0 && entry < duration && hit.z > 0))
                    continue; // Dry sections have time 1000. Never manufacture a splash.

                // The equal-mass sections have energy proportional to speed squared.
                // Scale amplitude with speed and aim from the south-bank command view.
                // Preserve a common centre in the mix even at the outer abutments.
                float depth = Mathf.Clamp(21 + hit.y, 15, 27);
                float strength = Mathf.Min(1.45f, hit.z / 7.6f) * Mathf.Sqrt(21 / depth);
                fall.Pan = Mathf.Clamp(1.42f * hit.x / depth, -.56f, .56f);
                WaterEntry(fall, entry, hit.z, strength, section);
            }
            // Near echo under the abutment, late low-frequency returns
            // across the ravine. The original dry samples remain in front.
            fall.Echo(.067f, .22f);
            fall.Echo(.207f, .15f);
            fall.Echo(.334f, .12f);
            // Joint stereo normalization preserves the pan and the old centre-panned headroom.
            return fall.Finish("Span failure", .59f * .70710678f);
        }

        public static AudioClip Signal(string name, float peak, float spacing, float decay,
            params float[] notes)
        {
            var sound = new Sample((notes.Length - 1) * spacing + 5 * decay + .04f);
            for (int i = 0; i < notes.Length; i++)
            {
                float start = i * spacing;
                float hz = notes[i];
                sound.Ring(start, hz, 1, decay, .005f);
                sound.Ring(start, hz * 2.003f, .18f, decay * .38f);
                sound.Ring(start + .016f, hz * .5f, .51f, decay * 1.17f, .008f);
            }
            return sound.Finish(name, peak * .83f);
        }
    }
}
