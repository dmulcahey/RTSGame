#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
#nullable enable
using System;
using Unity.Collections;
using UnityEngine;

namespace Crossing
{
    // Diagnostic batch player only. Keep counters and optional cue keys, never audio data.
    // Offline mixing executes on the main thread, so it cannot measure live DSP timing.
    internal sealed class WatchCombatAudio : MonoBehaviour
    {
        // Indexed by the actual AudioSource, never by hierarchy enumeration order.
        // Site changes share the armour pool but are not BattleEvent witnesses.
        internal enum Binding : byte { Unbound, Desk, Combat, Site, Retired }

        internal struct Voice
        {
            internal Binding Owner;
            internal int Generation, Seat, Tick, Serial, Kind, Slot;
            internal bool Playing, Gated, Counted;
            internal readonly bool Concurrent => Serial > 0 && Playing && Gated;
        }

        // Only the private functional trace audits slot ownership. A stop is
        // recorded independently of isPlaying. A gate can still report a tail
        // after the playback flag fell, even under a new listener's mix.
        internal struct Pool
        {
            internal int Generation, Generations, Confirmed;
            internal long CombatGates, SiteGates, RetiredGates, UnboundGates, MutedGates, MutedPulls, Violations;
            private int? viewer;
            private (int Generation, int Seat)? pending;

            internal void Bind(ref Voice voice, int seat, int slot, int kind, BattleEvent? shot)
            {
                if (voice.Owner is not (Binding.Retired or Binding.Unbound) ||
                    viewer.HasValue && viewer.Value != seat) Violations++;
                // Immediate reuse is legal, but no later pull can certify the
                // interval which ended without a render.
                pending = null;
                if (!viewer.HasValue) { viewer = seat; Generations++; }
                voice = new Voice { Owner = shot.HasValue ? Binding.Combat : Binding.Site,
                    Generation = Generation, Seat = seat, Slot = slot, Kind = kind,
                    Tick = shot?.Tick ?? 0, Serial = shot?.Serial ?? 0 };
            }

            internal void Release(ref Voice voice)
            {
                if (voice.Owner is not (Binding.Combat or Binding.Site)) Violations++;
                voice = new Voice { Owner = Binding.Retired };
            }

            internal void Cut()
            {
                if (viewer.HasValue) pending = (Generation, viewer.Value);
                viewer = null;
                Generation++;
            }

            internal (int Generation, int Seat)? Observe(ReadOnlySpan<Voice> voices, bool muted, int samples)
            {
                bool quiet = samples > 0;
                if (muted && quiet) MutedPulls++;
                foreach (ref readonly var v in voices)
                {
                    if (v.Owner == Binding.Desk) continue;
                    bool bound = v.Owner is Binding.Combat or Binding.Site;
                    if (bound && (v.Generation != Generation || v.Seat != viewer)) Violations++;
                    if (v.Playing && (!bound || muted)) Violations++;
                    if (v.Playing || v.Gated || bound) quiet = false;
                    if (!v.Gated) continue;
                    if (muted) MutedGates++;
                    switch (v.Owner)
                    {
                        case Binding.Combat: CombatGates++; break;
                        case Binding.Site: SiteGates++; break;
                        case Binding.Retired: RetiredGates++; break;
                        default: UnboundGates++; break;
                    }
                }
                if (!quiet || pending == null) return null;
                var cut = pending;
                pending = null;
                Confirmed++;
                return cut;
            }

            internal readonly bool Invalid => Violations != 0 || MutedGates != 0 || RetiredGates != 0 || UnboundGates != 0;
        }

        internal struct Evidence
        {
            internal bool Started;
            internal int Rate, Channels, Voices, MaxPlaying, MaxMixed;
            internal long Pulls, Samples, Plays, SitePlays, Nearby, Full, SignalPulls, OverlapPulls, Cues;
            internal bool Trace, Isolated;
            internal Pool Owners;
            internal long SourcePulls, ListenerPulls;
            internal float Peak;
            internal string? Failure;

            internal void Observe(ReadOnlySpan<float> data, Span<Voice> voices, bool listener)
            {
                Pulls++;
                Samples += data.Length;
                float peak = 0;
                foreach (float sample in data)
                {
                    if (!float.IsFinite(sample)) { Failure = "invalid-sample"; return; }
                    peak = Math.Max(peak, Math.Abs(sample));
                }
                Peak = Math.Max(Peak, peak);
                if (peak >= 1) { Failure = "clipping"; return; }
                if (listener && peak > 0) ListenerPulls++;
                int playing = 0, mixed = 0, concurrent = 0;
                foreach (ref var voice in voices)
                {
                    if (voice.Serial <= 0) continue;
                    if (voice.Playing) playing++;
                    if (voice.Gated) mixed++;
                    if (!voice.Concurrent) continue;
                    concurrent++;
                    if (!listener || peak <= 0) continue;
                    if (!voice.Counted) { Cues++; voice.Counted = true; }
                }
                MaxPlaying = Math.Max(MaxPlaying, playing);
                MaxMixed = Math.Max(MaxMixed, mixed);
                if (concurrent == 0) return;
                SourcePulls++;
                if (!listener || peak <= 0) return;
                SignalPulls++;
                if (concurrent > 1) OverlapPulls++;
                // A gated source coincided with a non-silent listener pull. Its
                // independent contribution to the final mix is still unknown.
                if (!Trace) return;
                var keys = new System.Text.StringBuilder();
                foreach (ref readonly var voice in voices)
                {
                    if (!voice.Concurrent) continue;
                    if (keys.Length > 0) keys.Append('|');
                    keys.Append(FormattableString.Invariant($"{voice.Generation},{voice.Seat},{voice.Tick},{voice.Serial},{voice.Kind},{voice.Slot}"));
                }
                Debug.Log(FormattableString.Invariant($"Watch combatPull index={Pulls} peak={peak:G9} listener={listener} cues={keys}"));
            }

            internal (string Status, string Reason) Result()
            {
                if (Failure != null) return ("failed", Failure);
                if (Rate <= 0 || Channels <= 0) return ("unavailable", "no-output-format");
                if (!Started) return ("unavailable", "renderer-declined");
                if (!Isolated) return ("failed", "invalid-gate-layout");
                if (Voices <= 0) return ("failed", "no-voices");
                if (Samples <= 0) return ("failed", "no-samples");
                if (Trace && Owners.Invalid) return ("failed", "source-lifetime");
                if (Trace && Owners.Generations != Owners.Confirmed) return ("failed", "missing-retirement");
                if (Plays == 0) return ("untested", "no-combat");
                if (SourcePulls > 0 && ListenerPulls == 0 && Peak > 0) return ("failed", "missing-listener-signal");
                if (MaxPlaying == 0 || SignalPulls == 0) return ("failed", "silent-combat");
                return ("signal", "none");
            }

            internal readonly void Log(string requested, string status, string reason)
            {
                if (Trace && Started)
                    Debug.Log(FormattableString.Invariant($"Watch combatPool generations={Owners.Generations} combatGates={Owners.CombatGates} siteGates={Owners.SiteGates} retiredGates={Owners.RetiredGates} unboundGates={Owners.UnboundGates} mutedGates={Owners.MutedGates} mutedPulls={Owners.MutedPulls} violations={Owners.Violations}"));
                Debug.Log(FormattableString.Invariant($"Watch combatAudio requested={requested} started={Started} status={status} reason={reason} rate={Rate} channels={Channels} pulls={Pulls} samples={Samples} peak={Peak:G9} voices={Voices} plays={Plays} nearby={Nearby} full={Full} maxPlaying={MaxPlaying} maxMixed={MaxMixed} signalPulls={SignalPulls} overlapPulls={OverlapPulls} cues={Cues} sitePlays={SitePlays} trace={Trace} isolated={Isolated} sourcePulls={SourcePulls} listenerPulls={ListenerPulls}"));
            }
        }

        private Evidence stats;
        private AudioSource[] sources = Array.Empty<AudioSource>();
        private WatchAudioGate[] gates = Array.Empty<WatchAudioGate>();
        private Voice[] voices = Array.Empty<Voice>();
        private AudioListener listener = null!;
        private WatchAudioGate listenerGate = null!;
        private AudioSource desk = null!;
        private bool recording, finished;

        internal static void Begin(GameObject desk, bool ordinaryDefaults)
        {
            if (!Application.isBatchMode || !Application.isPlaying)
                throw new InvalidOperationException("Offline Watch audio requires a batch player.");
            // Called after Open creates all desk sources, before the first simulation step.
            var owner = desk.AddComponent<WatchCombatAudio>();
            owner.Open(ordinaryDefaults);
        }

        // OnAudioFilterRead has no sender. A second source, listener or Watch
        // filter on one object would make attribution ambiguous.
        internal static bool SingleEndpoint(int sources, int listeners, int filters) =>
            filters == 0 && ((sources == 1 && listeners == 0) || (sources == 0 && listeners == 1));

        private static bool Isolated(Component endpoint) =>
            SingleEndpoint(endpoint.GetComponents<AudioSource>().Length,
                endpoint.GetComponents<AudioListener>().Length, endpoint.GetComponents<WatchAudioGate>().Length);

        private bool BindGates()
        {
            desk = GetComponent<AudioSource>();
            if (desk == null) return false;
            var listeners = GetComponentsInChildren<AudioListener>(true);
            if (listeners.Length != 1 || !Isolated(listeners[0]) || !listeners[0].isActiveAndEnabled ||
                listeners[0].transform.parent != transform || listeners[0].transform.localPosition != Vector3.zero ||
                listeners[0].transform.localRotation != Quaternion.identity) return false;
            foreach (var source in sources)
                if (!Isolated(source) || source.isPlaying) return false;
            listener = listeners[0];
            listenerGate = listener.gameObject.AddComponent<WatchAudioGate>();
            gates = new WatchAudioGate[sources.Length];
            voices = new Voice[sources.Length];
            for (int i = 0; i < sources.Length; i++)
            {
                var source = sources[i];
                gates[i] = source.gameObject.AddComponent<WatchAudioGate>();
                if (source.gameObject != gameObject) stats.Voices++;
                else voices[i].Owner = Binding.Desk;
            }
            return true;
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
            stats.Trace = Environment.GetEnvironmentVariable("CROSSING_COMBAT_CUES") == "1";
            if (!(stats.Isolated = BindGates()))
            {
                stats.Failure = "invalid-gate-layout";
                Finish();
                return;
            }
            var config = AudioSettings.GetConfiguration();
            stats.Rate = config.sampleRate;
            stats.Channels = config.speakerMode.ChannelCount();
            if (stats.Rate > 0 && stats.Channels > 0)
                recording = stats.Started = AudioRenderer.Start();
            if (!recording) { Finish(); return; }
            AudioSettings.OnAudioConfigurationChanged += Changed;
        }

        internal void Retire()
        {
            if (!recording) return;
            if (stats.Trace) stats.Owners.Cut();
            else Array.Clear(voices, 0, voices.Length);
        }

        internal void Released(AudioSource source)
        {
            if (!recording || !stats.Trace) return;
            int index = Array.IndexOf(sources, source);
            if (index < 0) stats.Owners.Violations++;
            else stats.Owners.Release(ref voices[index]);
        }

        internal void Decision(int slot, AudioSource? source, int seat, BattleEvent? shot, int kind)
        {
            if (!recording) return;
            if (slot == RidgeEffects.NearbyVoice) { stats.Nearby++; return; }
            if (slot == RidgeEffects.FullVoices) { stats.Full++; return; }
            int index = Array.IndexOf(sources, source);
            if (index < 0 || sources[index].gameObject == gameObject || slot / RidgeEffects.VoicesPerClass != kind)
            {
                stats.Failure = "unbound-source";
                return;
            }
            if (shot.HasValue) stats.Plays++;
            else stats.SitePlays++;
            if (stats.Trace) stats.Owners.Bind(ref voices[index], seat, slot, kind, shot);
            else voices[index] = new Voice { Serial = shot?.Serial ?? 0 };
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
            if (listener == null || !listener.isActiveAndEnabled || listenerGate == null ||
                !listenerGate.isActiveAndEnabled || listener.transform.parent != transform)
            {
                stats.Failure = "missing-listener-gate";
                Finish();
                return;
            }
            listenerGate.Signal = false;
            for (int i = 0; i < sources.Length; i++)
            {
                if (sources[i] == null || gates[i] == null || !gates[i].isActiveAndEnabled)
                {
                    stats.Failure = "missing-source-gate";
                    Finish();
                    return;
                }
                gates[i].Signal = false;
                var voice = sources[i];
                voices[i].Playing = voice.isActiveAndEnabled && voice.isPlaying && !voice.isVirtual && !voice.mute;
            }
            int frames = AudioRenderer.GetSampleCountForCaptureFrame();
            using var data = new NativeArray<float>(checked(frames * stats.Channels), Allocator.Temp);
            bool rendered;
            WatchAudioGate.Pulling = true;
            try { rendered = AudioRenderer.Render(data); } // Required even for zero sample frames.
            finally { WatchAudioGate.Pulling = false; }
            if (!recording) return; // Device reset finished this observation inside Render.
            if (!rendered)
            {
                recording = false;
                stats.Failure = "render-failed";
                Finish();
                return;
            }
            for (int i = 0; i < sources.Length; i++)
                voices[i].Gated = gates[i].isActiveAndEnabled && gates[i].Signal;
            stats.Observe(data.AsReadOnlySpan(), voices, listener.isActiveAndEnabled &&
                !AudioListener.pause && listenerGate.Signal);
            // Do not alter playback, listener state or simulation on audit
            // failure. Return the verdict only when Watch finishes naturally.
            if (stats.Trace && stats.Owners.Observe(voices, desk.mute, data.Length) is { } cut)
                Debug.Log(FormattableString.Invariant($"Watch combatRetired generation={cut.Generation} seat={cut.Seat} index={stats.Pulls}"));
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
