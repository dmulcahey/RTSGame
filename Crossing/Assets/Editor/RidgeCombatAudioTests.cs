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
            stats.Observe(Array.Empty<float>(), 0, 0);
            Check(stats.Result() == ("failed", "no-samples"), "Empty mixer credited.");
            stats.Observe(new[] { .1f, -.2f }, 0, 0);
            Check(stats.Result() == ("untested", "no-combat"), "Unrelated sound credited.");
            stats.Plays = 2;
            stats.Observe(new float[2], 2, 2);
            Check(stats.Result() == ("failed", "silent-combat"), "Silent combat credited.");
            stats.Observe(new[] { -.3f, .15f }, 2, 2);
            Check(stats.Result() == ("signal", "none") && stats.SignalPulls == 1 && stats.MaxMixed == 2 &&
                  stats.MaxPlaying == 2 && stats.Peak == .3f && stats.Samples == 6 && stats.Pulls == 4,
                  "Mixed combat missing.");
            foreach (var bad in new[] { 1f, -1f, float.NaN, float.PositiveInfinity })
            {
                var invalid = stats;
                invalid.Observe(new[] { bad, .1f }, 1, 1);
                Check(invalid.Result().Status == "failed", "Clipped or invalid mixer output credited.");
            }
        }
    }
}
