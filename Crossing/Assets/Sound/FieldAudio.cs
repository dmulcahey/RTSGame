#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    /// <summary>Client mix. The caller chooses which observed events and movement to report.</summary>
    [DisallowMultipleComponent]
    public sealed class FieldAudio : MonoBehaviour
    {
        // MIDI pitches, zero means rest. Each pair of bass voices carries into the next bar.
        private static readonly int[,] Theme =
        {
            // Bass, fifth or third, four glass strikes.
            { 38, 45, 69, 74, 76, 72 },
            { 34, 41, 65,  0, 62,  0 },
            { 36, 43,  0, 67, 69, 64 },
            { 33, 40,  0,  0,  0,  0 },
            { 38, 45, 69, 74, 76, 77 },
            { 41, 48, 72,  0, 69,  0 },
            { 31, 38, 67,  0,  0, 62 },
            { 34, 41,  0,  0,  0,  0 },
            { 36, 43, 64, 67,  0, 72 },
            { 33, 40, 69,  0,  0,  0 },
            { 38, 45,  0, 65, 64, 62 },
            { 38, 41,  0,  0,  0,  0 }
        };

        private static readonly float[] Onsets = { .72f, 1.97f, 2.83f, 4.59f };
        // The walker shader alternates diagonal pairs every half of its 0.96 m cycle.
        private const float ContactDistance = .48f;
        private static readonly float[] Accents = { .98f, .18f, .64f, .24f, .13f, .78f, .26f, .43f };
        private readonly Dictionary<string, AudioClip> signals = new Dictionary<string, AudioClip>();
        private readonly Dictionary<string, double> available = new Dictionary<string, double>();
        private readonly List<AudioClip> clips = new List<AudioClip>();
        private readonly List<AudioSource> field = new List<AudioSource>();
        private readonly AudioSource[] bows = new AudioSource[4];
        private readonly AudioSource[] glass = new AudioSource[4];
        private GameObject mixer = null!;
        private AudioSource controls = null!, collapse = null!, left = null!, right = null!;
        private AudioClip leftPair = null!, rightPair = null!;
        private Vector4[]? slabContacts;
        private int bar, note, step;
        private float elapsed, strideDistance, speed, duckTime, fieldGain, proximity, duck;
        private float target = .6f, master;
        private float bedVolume, movementVolume, collapseVolume;
        private float resetFade;
        private bool pause, frozen, travel, near, variation;

        private void OnEnable()
        {
            if (AudioSettings.outputSampleRate <= 0)
                return;

            mixer = new GameObject("Field mix");
            mixer.transform.SetParent(transform, false);
            controls = Source(0, world: false);
            collapse = Source(0);
            if (slabContacts != null)
                collapse.clip = Clip(FieldSounds.Failure(slabContacts));
            left = Source(-.27f);
            right = Source(.27f);
            leftPair = Clip(FieldSounds.Trot(false));
            rightPair = Clip(FieldSounds.Trot(true));
            var bow = Clip(FieldSounds.Bow());
            var bell = Clip(FieldSounds.Glass());
            for (int i = 0; i < 4; i++)
            {
                bows[i] = Source(i % 2 == 0 ? -.16f : .16f, bow);
                glass[i] = Source((i - 1.5f) * .14f, bell);
            }

            Signal("select", .105f, .045f, .052f, 587, 880);
            Signal("move", .108f, .061f, .064f, 440, 659);
            Signal("garrison", .135f, .082f, .105f, 294, 440, 587);
            Signal("warning", .16f, .246f, .084f, 466, 415);
            Signal("secured", .152f, .19f, .44f, 440, 587, 659, 698, 880);
            Signal("reset", .095f, .08f, .12f, 587, 392);
            Signal("follow", .116f, .09f, .13f, 659, 880);
            Signal("click", .075f, 0, .022f, 990);
            Signal("convoy", .13f, .12f, .16f, 294, 330, 440);
            Signal("lost", .15f, .37f, .67f, 440, 349, 294);
            Source(.44f, Clip(FieldSounds.River()), true);
            Source(-.41f, Clip(FieldSounds.Wind()), true);
            ResetScore();
        }

        private AudioSource Source(float pan, AudioClip? clip = null, bool loop = false,
            bool world = true)
        {
            var source = mixer.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.volume = 0;
            source.panStereo = pan;
            source.spatialBlend = 0;
            if (clip != null)
                source.clip = clip;
            source.loop = loop;
            if (world)
                field.Add(source);
            if (loop)
                source.Play();
            return source;
        }

        private AudioClip Clip(AudioClip clip)
        {
            clips.Add(clip);
            return clip;
        }

        private void Signal(string name, float peak, float spacing, float decay, params float[] notes)
        {
            signals.Add(name, Clip(FieldSounds.Signal(name, peak, spacing, decay, notes)));
        }

        /// <summary>Bake the west-to-east entries once after the valley physics pass.
        /// Components are world X, world Z, entry speed in m/s and seconds since failure.</summary>
        public void PrepareImpacts(Vector4[] contacts)
        {
            slabContacts = (Vector4[])contacts.Clone();
            if (!mixer)
                return;
            var previous = collapse.clip;
            collapse.clip = Clip(FieldSounds.Failure(slabContacts));
            if (previous != null)
            {
                clips.Remove(previous);
                Destroy(previous);
            }
        }

        public void Mix(bool paused, bool moving, bool closeCamera, float volume, float metresPerSecond = 4.6f)
        {
            pause = paused;
            travel = moving;
            near = closeCamera;
            target = Mathf.Clamp01(volume);
            speed = Math.Max(0, metresPerSecond);
        }

        public void Cue(string name)
        {
            if (!isActiveAndEnabled || !mixer)
                return;

            // Route and casualty notifications may arrive for many individuals at once.
            double now = Time.realtimeSinceStartupAsDouble;
            if (name == "reset")
                ResetScore();
            else if (available.TryGetValue(name, out double next) && now < next)
                return;

            if (name == "collapse")
            {
                collapse.Play();
                if (frozen)
                    collapse.Pause();
                duckTime = 3;
                available[name] = now + 2;
                return;
            }

            if (!signals.TryGetValue(name, out var clip))
                return;
            bool milestone = name == "lost" || name == "secured";
            if (milestone)
                duckTime = Math.Max(duckTime, 2.5f);
            available[name] = now + (milestone ? 3 : name == "warning" ? 1.4 : .09);
            controls.PlayOneShot(clip);
        }

        private void ResetScore()
        {
            available.Clear();
            // Let short UI cues finish naturally. Ramp the old field mix to
            // silence before stopping a voice mid-cycle on a scenario restart.
            if (fieldGain > 0) resetFade = .105f;
            else collapse.Stop(); // A silent, paused impact must not resume in the new run.
            bar = step = 0;
            note = -1;
            variation = false;
            elapsed = duckTime = duck = 0;
            strideDistance = ContactDistance;
        }

        private void LateUpdate()
        {
            if (!mixer)
                return;
            float delta = Math.Min(.1f, Time.unscaledDeltaTime);
            if (master != target)
            {
                master = Mathf.MoveTowards(master, target, delta * 12);
                controls.volume = master;
            }
            bool clearing = resetFade > 0;
            fieldGain = Mathf.MoveTowards(fieldGain, pause || clearing ? 0 : 1, delta * (pause || clearing ? 14 : 3));
            proximity = Mathf.MoveTowards(proximity, near ? 1 : .12f, delta * 4);
            duck = Mathf.MoveTowards(duck, duckTime > 0 ? .75f : 0, delta * (duckTime > 0 ? 12 : .45f));
            ApplyVolumes();
            if (clearing)
            {
                resetFade = Math.Max(0, resetFade - delta);
                if (resetFade == 0)
                    foreach (var source in field)
                        if (!source.loop)
                            source.Stop();
                return;
            }
            if (pause && fieldGain == 0)
            {
                if (!frozen)
                    foreach (var source in field)
                        source.Pause();
                frozen = true;
                return;
            }
            if (frozen)
            {
                foreach (var source in field)
                    source.UnPause();
                frozen = false;
            }
            if (pause)
                return;
            if (duckTime > 0)
                duckTime -= delta;
            AdvanceMusic(delta);
            if (!travel || speed == 0)
                strideDistance = ContactDistance;
            else if ((strideDistance += speed * delta) >= ContactDistance)
            {
                // Coalesce missed contacts on a slow frame instead of stacking transients.
                int contacts = (int)(strideDistance / ContactDistance);
                strideDistance -= contacts * ContactDistance;
                step = (step + contacts) % Accents.Length;
                // The quieter returns give the gait a weight shift instead
                // of a steady stutter. Avoid a buzz on sped-up test runs.
                if (speed > 6 && Accents[step] < .5f) return;
                var source = step % 2 == 0 ? left : right;
                source.PlayOneShot(step % 2 == 0 ? leftPair : rightPair, Accents[step]);
            }
        }

        private void ApplyVolumes()
        {
            // Avoid crossing the native audio boundary on steady-state frames.
            float volume = master * fieldGain;
            float bed = volume * (1 - duck);
            if (bed != bedVolume)
            {
                bedVolume = bed;
                foreach (var source in field)
                    if (source != collapse && source != left && source != right)
                        source.volume = bed;
            }
            if (volume != collapseVolume)
                collapse.volume = collapseVolume = volume;
            if (bed * proximity != movementVolume)
                left.volume = right.volume = movementVolume = bed * proximity;
        }

        private void AdvanceMusic(float delta)
        {
            elapsed += delta;
            if (note == -1)
            {
                int pair = (bar % 2) * 2;
                Strike(bows[pair], Theme[bar, 0] - 38);
                Strike(bows[pair + 1], Theme[bar, 1] - 38);
                note = 0;
            }
            if (note < Onsets.Length && elapsed >= Onsets[note])
            {
                int pitch = Theme[bar, note + 2];
                if (pitch != 0 && duckTime <= 0 && !(variation && note == 1))
                    Strike(glass[note], pitch - 62);
                note++;
            }
            float duration = variation ? 7.25f : 6.81f;
            if (elapsed < duration)
                return;
            elapsed -= duration;
            note = -1;
            bar = (bar + 1) % Theme.GetLength(0);
            if (bar == 0)
                variation = !variation;
        }

        private static void Strike(AudioSource voice, int semitones)
        {
            voice.pitch = Mathf.Pow(2, semitones / 12f);
            voice.Play();
        }

        private void OnDisable()
        {
            if (mixer)
                Destroy(mixer);
            foreach (var clip in clips)
                Destroy(clip);
            clips.Clear();
            signals.Clear();
            field.Clear();
            frozen = false;
            fieldGain = master = bedVolume = movementVolume = collapseVolume = 0;
        }
    }
}
