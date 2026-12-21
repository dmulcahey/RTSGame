#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
#nullable enable
using System;
using Unity.Collections;
using UnityEngine;

namespace Crossing
{
    // Diagnostic batch player only. Keep aggregate evidence, never audio data.
    // Offline mixing executes on the main thread, so it cannot measure live DSP timing.
    internal sealed class WatchCombatAudio : MonoBehaviour
    {
        internal struct Evidence
        {
            internal bool Started;
            internal int Rate, Channels, Voices, MaxPlaying, MaxMixed;
            internal long Pulls, Samples, Plays, Nearby, Full, SignalPulls;
            internal float Peak;
            internal string? Failure;

            internal void Observe(ReadOnlySpan<float> data, int playing, int mixed)
            {
                Pulls++;
                Samples += data.Length;
                MaxPlaying = Math.Max(MaxPlaying, playing);
                MaxMixed = Math.Max(MaxMixed, mixed);
                float peak = 0;
                foreach (float sample in data)
                {
                    if (!float.IsFinite(sample)) { Failure = "invalid-sample"; return; }
                    peak = Math.Max(peak, Math.Abs(sample));
                }
                Peak = Math.Max(Peak, peak);
                if (peak >= 1) Failure = "clipping";
                if (peak > 0 && mixed > 0) SignalPulls++;
            }

            internal (string Status, string Reason) Result()
            {
                if (Failure != null) return ("failed", Failure);
                if (Rate <= 0 || Channels <= 0) return ("unavailable", "no-output-format");
                if (!Started) return ("unavailable", "renderer-declined");
                if (Voices <= 0) return ("failed", "no-voices");
                if (Samples <= 0) return ("failed", "no-samples");
                if (Plays == 0) return ("untested", "no-combat");
                if (MaxPlaying == 0 || SignalPulls == 0) return ("failed", "silent-combat");
                return ("signal", "none");
            }

            internal readonly void Log(string requested, string status, string reason) =>
                Debug.Log(FormattableString.Invariant($"Watch combatAudio requested={requested} started={Started} status={status} reason={reason} rate={Rate} channels={Channels} pulls={Pulls} samples={Samples} peak={Peak:G9} voices={Voices} plays={Plays} nearby={Nearby} full={Full} maxPlaying={MaxPlaying} maxMixed={MaxMixed} signalPulls={SignalPulls}"));
        }

        private Evidence stats;
        private AudioSource[] sources = Array.Empty<AudioSource>();
        private WatchAudioGate[] gates = Array.Empty<WatchAudioGate>();
        private bool recording, finished;

        internal static void Begin(GameObject desk, bool ordinaryDefaults)
        {
            if (!Application.isBatchMode || !Application.isPlaying)
                throw new InvalidOperationException("Offline Watch audio requires a batch player.");
            // Called after Open creates all desk sources, before the first simulation step.
            var owner = desk.AddComponent<WatchCombatAudio>();
            owner.Open(ordinaryDefaults);
        }

        private void Open(bool ordinaryDefaults)
        {
            sources = GetComponentsInChildren<AudioSource>(true);
            if (!ordinaryDefaults)
            {
                AudioListener.pause = true;
                finished = true;
                stats.Log("disabled", "disabled", "fixed-control");
                return;
            }
            var config = AudioSettings.GetConfiguration();
            stats.Rate = config.sampleRate;
            stats.Channels = config.speakerMode.ChannelCount();
            gates = new WatchAudioGate[sources.Length];
            for (int i = 0; i < sources.Length; i++)
            {
                var source = sources[i];
                if (source.isPlaying) throw new InvalidOperationException("Audio started before Watch.");
                gates[i] = source.gameObject.AddComponent<WatchAudioGate>();
                if (source.gameObject != gameObject) stats.Voices++;
            }
            if (stats.Rate > 0 && stats.Channels > 0)
                recording = stats.Started = AudioRenderer.Start();
            if (!recording) { Finish(); return; }
            AudioSettings.OnAudioConfigurationChanged += Changed;
        }

        internal void Decision(int slot)
        {
            if (!recording) return;
            if (slot == RidgeEffects.NearbyVoice) stats.Nearby++;
            else if (slot == RidgeEffects.FullVoices) stats.Full++;
            else stats.Plays++;
        }

        private void Changed(bool deviceChanged)
        {
            // A reset interrupts the recording. Never switch to speaker playback.
            recording = false;
            stats.Failure = "configuration-changed";
            Finish();
        }

        private void LateUpdate()
        {
            if (!recording) return;
            int playing = 0;
            for (int i = 0; i < sources.Length; i++)
            {
                gates[i].Signal = false;
                var voice = sources[i];
                if (voice.gameObject != gameObject && voice.isPlaying && !voice.isVirtual) playing++;
            }
            int frames = AudioRenderer.GetSampleCountForCaptureFrame();
            using var data = new NativeArray<float>(checked(frames * stats.Channels), Allocator.Temp);
            bool rendered;
            WatchAudioGate.Pulling = true;
            try { rendered = AudioRenderer.Render(data); } // Required even for zero sample frames.
            finally { WatchAudioGate.Pulling = false; }
            if (!rendered)
            {
                recording = false;
                stats.Failure = "render-failed";
                Finish();
                return;
            }
            int mixed = 0;
            for (int i = 0; i < sources.Length; i++)
                if (gates[i].Signal && sources[i].gameObject != gameObject) mixed++;
            stats.Observe(data.AsReadOnlySpan(), playing, mixed);
            if (stats.Failure != null) Finish();
        }

        private void OnApplicationQuit() => Finish();
        private void OnDestroy() => Finish();

        private void Finish()
        {
            if (finished) return;
            finished = true;
            AudioSettings.OnAudioConfigurationChanged -= Changed;
            AudioListener.pause = true;
            foreach (var voice in sources) if (voice != null) voice.Stop();
            if (recording && !AudioRenderer.Stop()) stats.Failure ??= "stop-failed";
            recording = false;
            var (status, reason) = stats.Result();
            stats.Log("offline", status, reason);
        }
    }
}
#endif
