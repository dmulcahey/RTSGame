#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    // Unity can stop offline recording during audio device reinitialization.
    // Only the synchronous main-thread AudioRenderer.Render call can pass
    // samples. A live audio thread always sees a closed gate, even mid-pull.
    internal sealed class WatchAudioGate : MonoBehaviour
    {
        [ThreadStatic] internal static bool Pulling;
        internal bool Signal;

        private void OnAudioFilterRead(float[] data, int channels)
        {
            if (Pass(data)) Signal = true;
        }

        internal static bool Pass(float[] data)
        {
            if (!Pulling)
            {
                Array.Clear(data, 0, data.Length);
                return false;
            }
            foreach (float sample in data)
                if (sample != 0 && float.IsFinite(sample)) return true;
            return false;
        }
    }
}
#endif
