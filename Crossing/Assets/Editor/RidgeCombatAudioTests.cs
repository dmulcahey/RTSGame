#nullable enable
using System;
using System.Threading;
using UnityEngine;

namespace Crossing.Editor
{
    public sealed class RidgeCombatAudioTests
    {
        private static void Check(bool pass, string message)
        {
            if (!pass) throw new InvalidOperationException(message);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CombatVoicePairsReserveLossesAndRejectNearDuplicates()
        {
            Vector3 point = Vector3.zero;
            Vector3 near = Vector3.right * 4.99f;
            Vector3 edge = Vector3.right * 5;
            for (int kind = 0; kind < 3; kind++)
            {
                int first = kind * RidgeEffects.VoicesPerClass;
                int Slot(Vector3? a, Vector3? b) => RidgeEffects.VoiceSlot(kind, point, a, b);
                Check(Slot(null, null) == first + 1, "Initial voice differs.");
                Check(Slot(edge, null) == first + 1 && Slot(null, edge) == first, "Exact separation or reuse failed.");
                Check(Slot(near, null) == RidgeEffects.NearbyVoice && Slot(null, near) == RidgeEffects.NearbyVoice &&
                      Slot(-edge, near) == RidgeEffects.NearbyVoice, "Nearby voice duplicated.");
                Check(Slot(edge, -edge) == RidgeEffects.FullVoices, "Stole a voice from another report class.");
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void DenseAdmissionKeepsTheLossPairAndReleasesOnlyFinishedVoices()
        {
            // Staged 50k volley. No DSP or frame timing. Exercise the production
            // reservation loop without waiting for a source to start playing.
            const int volley = 50_000;
            const int classes = 3;
            int pair = RidgeEffects.VoicesPerClass;
            var active = new RidgeEffects.VoiceSet(classes * pair, _ => { });
            var source = new Contact { Id = 1, Health = 1 };
            var target = new Contact { Id = 2, Health = 1, Seat = 1 };
            var view = new DuelView { Units = new[] { source, target } }.PairedView();
            for (int n = 0; n < volley; n++)
            {
                var point = Vector3.right * (10 * (n % 3));
                for (int kind = 0; kind < 2; kind++)
                {
                    int slot = active.Reserve(kind, point, view, kind == 0 ? source : target);
                    int expected = n < pair ? (kind + 1) * pair - n - 1 :
                        n % 3 == 2 ? RidgeEffects.FullVoices : RidgeEffects.NearbyVoice;
                    Check(slot == expected, "A repeated impact stole an active voice.");
                }
            }
            Check(active.Count == 2 * pair, "Dense impacts consumed the loss reserve.");
            int loss = active.Reserve(2, Vector3.zero, view, null);
            Check(loss == classes * pair - 1 && active.Reserve(2, Vector3.right * 10, view, null) == loss - 1 &&
                  active.Count == classes * pair, "Loss pair unavailable.");
            active.Release(loss);
            Check(active.Count == classes * pair - 1 && active.Reserve(2, Vector3.zero, view, null) == loss,
                "The completed source stayed reserved.");
            active.Clear();
            Check(active.Count == 0 && active[loss] == null && active.Reserve(0, Vector3.zero, view, source) == pair - 1,
                "A listener cut left an occupied slot.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void OnlyDisclosedEmittersSurviveANewReportAtAHeldTick()
        {
            // Synthetic reports isolate disclosure revocation. A redacted source
            // cannot erase a lawful impact or turn a later sighting into a launch.
            const int tick = 12;
            var gun = new Contact { Id = 1, Kind = Hull.Cutter, Health = 1, Seat = 1, Sighting = 1 };
            var body = new Contact { Id = 2, Kind = Hull.Cutter, Health = 1 };
            var reacquired = new Contact { Id = 1, Kind = Hull.Cutter, Health = 1, Seat = 1, Sighting = 2 };
            var transferred = new Contact { Id = 1, Kind = Hull.Cutter, Health = 1, Seat = 0, Sighting = 1 };
            DuelView Report(bool seen, params Contact[] units) =>
                new DuelView { Tick = tick, Map = Arena.Ridge, Layout = RidgeMap.Reference, Units = units,
                    Features = new[] { new RidgeFeature { Seen = seen } } }.PairedView();
            // Afloat contacts need no land surface. Observe real presentation tracks.
            var motion = new RidgeMotion();
            void Observe(DuelView view) => motion.Advance(view, null!, 0, 0, true);
            var stopped = new System.Collections.Generic.List<int>();
            var active = new RidgeEffects.VoiceSet(3 * RidgeEffects.VoicesPerClass, stopped.Add);
            var visible = Report(true, gun, body);
            var hidden = Report(false, body);
            Observe(visible);
            Check(!active.ChangeSession(motion.Frame.Session), "New listener was already active.");
            int launch = active.Reserve(0, Vector3.zero, visible, gun);
            int impact = active.Reserve(1, Vector3.zero, visible, body);
            int site = active.Reserve(1, Vector3.right * 10, visible, null, 0);
            int loss = active.Reserve(2, Vector3.zero, visible, null);
            bool Heard(int slot, DuelView view) => active.Disclosed(slot, view, motion);
            Check(Heard(launch, visible) && Heard(impact, visible) && Heard(site, visible),
                "A disclosed emitter disappeared.");
            Observe(visible);
            Check(!active.ChangeSession(motion.Frame.Session) && Heard(launch, visible) && !Heard(launch, hidden),
                "A held report restarted or accepted an unsampled view.");
            var moving = new Contact { Id = 1, Kind = Hull.Cutter, Health = 1, Seat = 1, Sighting = 1,
                X = RidgeLayout.OriginX + RidgeLayout.Bank };
            var moved = Report(true, moving, body);
            Observe(moved);
            Check(active.Refresh(launch, true, moved, motion) && active[launch] == Vector3.zero &&
                active.Reserve(0, Vector3.zero, moved, moving) == RidgeEffects.NearbyVoice && stopped.Count == 0,
                "An event followed a moving actor or lost its original position.");
            foreach (var actor in new[] { reacquired, transferred })
            {
                var newer = Report(false, actor);
                Observe(newer);
                Check(!Heard(launch, newer) && !Heard(impact, newer) && Heard(loss, newer),
                    "Revoked or reassigned actor kept an old bearing.");
            }
            Observe(hidden);
            Check(!active.Refresh(launch, false, hidden, motion) && !active.Refresh(site, true, hidden, motion) &&
                  active.Refresh(impact, true, hidden, motion) && active.Refresh(loss, true, hidden, motion) &&
                  stopped.Count == 2 && stopped[0] == launch && stopped[1] == site && active.Count == 2,
                "Delayed launch or revoked active site survived, or lawful impact and loss were stopped.");
            Observe(visible);
            Check(active.Reserve(0, Vector3.zero, visible, gun) == launch &&
                  active.Reserve(1, Vector3.right * 10, visible, null, 0) == site,
                "A retired emitter blocked source reuse.");

            // The same IDs, report and tick cannot revive cues across a match swap.
            motion.Clear();
            Observe(visible);
            Check(!Heard(loss, visible) && active.ChangeSession(motion.Frame.Session), "Match swap retained a voice.");
            active.Clear();
            Check(stopped.Count == 6 && active.Count == 0, "Match cut did not stop every active slot.");
            active.Reserve(0, Vector3.zero, visible, gun);
            var other = Report(true, gun, body);
            other.SwitchPairedViewer(1);
            Observe(other);
            Check(active.ChangeSession(motion.Frame.Session), "Viewer cut retained old cues.");
            active.Clear();
            Check(stopped.Count == 7 && stopped[6] == launch, "Viewer cut did not stop the last source.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void PublicTerrainAttenuatesWithoutSilencingAndPanFollowsTheLens()
        {
            // The near approach rises above this low sight line, while a higher
            // lens clears the same ridge without moving the source.
            var map = RidgeMap.Reference;
            var point = new Vector3(RidgeLayout.InnerToe * .001f, .1f, 0);
            var eye = new Vector3(RidgeLayout.OuterToe * .001f, 2, 0);
            var projected = new Vector3(.25f, .5f, 35);
            var low = RidgeEffects.VoiceMix(map, point, eye, projected);
            var high = RidgeEffects.VoiceMix(map, point, eye + Vector3.up * 20, projected);
            var right = RidgeEffects.VoiceMix(map, point, eye + Vector3.up * 20, projected + Vector3.right * .5f);
            var behind = RidgeEffects.VoiceMix(map, point, eye, new Vector3(.25f, .5f, -35));
            Check(low.Gain > 0 && low.Gain < high.Gain && low.Gain == behind.Gain, "Terrain ignored or cue silenced.");
            Check(high.Pan < 0 && right.Pan == -high.Pan && behind.Pan == right.Pan && high.Gain == right.Gain,
                "Held cue did not follow the lens.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void OfflinePullCannotOpenARealTimeThread()
        {
            float[] samples = { .3f, -.2f };
            float[] other = (float[])samples.Clone();
            WatchAudioGate.Pulling = true;
            try
            {
                bool passed = true;
                var audioThread = new Thread(() => passed = WatchAudioGate.Pass(other));
                audioThread.Start();
                audioThread.Join();
                Check(!passed && other[0] == 0 && other[1] == 0, "A live thread inherited a capture permit.");
                Check(WatchAudioGate.Pass(samples) && samples[0] == .3f && samples[1] == -.2f,
                    "Offline samples lost.");
                Check(!WatchAudioGate.Pass(other), "Silence counted as a combat source.");
            }
            finally { WatchAudioGate.Pulling = false; }
            Check(!WatchAudioGate.Pass(samples) && samples[0] == 0 && samples[1] == 0, "Gate remained open.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CombatEvidenceRequiresSourceActivityAndMixedSignalInTheSamePull()
        {
            var stats = new WatchCombatAudio.Evidence();
            Check(stats.Result() == ("unavailable", "no-output-format"), "Unknown output format.");
            stats.Channels = 2;
            stats.Rate = 48000;
            Check(stats.Result() == ("unavailable", "renderer-declined"), "Missing renderer.");
            stats.Started = true;
            stats.Voices = RidgeEffects.VoicesPerClass;
            Check(WatchCombatAudio.SingleEndpoint(1, 0, 0) && WatchCombatAudio.SingleEndpoint(0, 1, 0) &&
                !WatchCombatAudio.SingleEndpoint(1, 1, 0) && !WatchCombatAudio.SingleEndpoint(2, 0, 0) &&
                !WatchCombatAudio.SingleEndpoint(0, 1, 1) && !WatchCombatAudio.SingleEndpoint(0, 0, 0),
                "Watch accepted an ambiguous filter binding.");
            Check(stats.Result() == ("failed", "invalid-gate-layout"), "Unbound listener credited.");
            stats.Isolated = true;
            // Watch owns this pure control. Independent maxima, unrelated site
            // sounds and a missing listener must never substantiate combat.
            // Revisit if the source gate or offline render boundary changes.
            var slots = new WatchCombatAudio.Voice[RidgeEffects.VoicesPerClass];
            var signal = new[] { -.3f, .15f };
            stats.Observe(Array.Empty<float>(), slots, true);
            Check(stats.Result() == ("failed", "no-samples"), "Empty mixer credited.");
            slots[0].Playing = slots[0].Gated = true;
            stats.SitePlays++;
            stats.Observe(signal, slots, true);
            Check(stats.Result() == ("untested", "no-combat") && stats.SignalPulls == 0, "Site sound credited.");
            stats.Plays = 2;
            slots[0].Serial = 1;
            slots[1].Serial = 2;
            slots[1].Playing = slots[1].Gated = true;
            stats.Observe(new float[2], slots, true);
            var missing = stats;
            missing.ListenerPulls = 0;
            missing.Observe(signal, slots, false);
            Check(missing.SourcePulls > 0 && missing.SignalPulls == 0 &&
                missing.Result() == ("failed", "missing-listener-signal"), "Desk source substituted for listener.");
            stats.Observe(signal, slots, false);
            slots[0].Gated = slots[1].Playing = false;
            stats.Observe(signal, slots, true);
            Check(stats.Result() == ("failed", "silent-combat") && stats.Cues == 0,
                "Silent, disjoint or missing listener activity credited.");
            slots[0].Gated = true;
            stats.Observe(signal, slots, true);
            Check(stats.Result() == ("signal", "none") && stats.MaxPlaying == 2 && stats.MaxMixed == 2 &&
                stats.OverlapPulls == 0 && stats.SignalPulls == 1 && stats.Cues == 1, "Independent peaks credited.");
            slots[1].Playing = true;
            stats.Observe(signal, slots, true);
            Check(stats.SourcePulls == 4 && stats.ListenerPulls == 4 &&
                stats.OverlapPulls == 1 && stats.SignalPulls == 2 && stats.Cues == 2 &&
                stats.Peak == .3f && stats.Samples == 12 && stats.Pulls == 7, "Correlated gates missing.");
            foreach (var bad in new[] { 1f, -1f, float.NaN, float.PositiveInfinity })
            {
                var invalid = stats;
                invalid.Observe(new[] { bad, .1f }, slots, true);
                Check(invalid.Result().Status == "failed", "Clipped or invalid mixer output credited.");
            }
        }
    }
}
