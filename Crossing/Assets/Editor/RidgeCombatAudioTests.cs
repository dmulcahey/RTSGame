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
