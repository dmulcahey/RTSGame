#nullable enable
using System.Collections;
using System.IO;
using UnityEngine;

namespace Crossing
{
    public sealed partial class CommandPost
    {
        private bool profileRiver;

        // A controlled amount of render work per frame, without image capture,
        // vsync or Unity's manual frame cap. The scale trial measures actual
        // wall-clock play under the user-facing caps separately.
        private IEnumerator ProfileRiver(bool low)
        {
            profileRiver = true;
            Application.targetFrameRate = -1;
            // Fresh process, then the same incident with the materials and
            // resources already used in this player. Never clear system caches.
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass > 0)
                {
                    drill.Accept(new Order(Command.Restart));
                    ResetView();
                }
                yield return RiverPass(low, pass);
                if (!drill.KnownDown || drill.Caught == 0 || drill.Rerouted == 0)
                {
                    Application.Quit(3);
                    yield break;
                }
            }
            Application.Quit();
        }

        private IEnumerator RiverPass(bool low, int pass)
        {
            const int count = 696;
            var intervals = new double[count];
            var simulation = new int[count];
            var timings = new FrameTiming[count];
            var latest = new FrameTiming[1];
            var frame = new WaitForEndOfFrame();
            if (low) rig.Waterline();
            for (int i = 0; i < 60; i++) yield return frame;
            if (display.Switching) { yield return AwaitDisplay(); yield return frame; }
            Shelter();
            Dispatch();
            int start = drill.Tick;
            while (drill.Tick - start < 146)
            {
                FrameTimingManager.CaptureFrameTimings();
                yield return frame;
            }
            if (!display.Lock())
            {
                Debug.LogError("Cannot establish a stable display mode for both river passes.");
                Application.Quit(3);
                yield break;
            }
            int width = Screen.width, height = Screen.height;
            double prior = Clock;
            for (int i = 0; i < count; i++)
            {
                FrameTimingManager.CaptureFrameTimings();
                yield return frame;
                double now = Clock;
                intervals[i] = (now - prior) * 1000;
                prior = now;
                simulation[i] = drill.Tick - start;
                if (FrameTimingManager.GetLatestTimings(1, latest) == 1) timings[i] = latest[0];
                if (low) rig.Navigate(0, Vector2.zero, .0175f);
                if (!display.Locked || Screen.width != width || Screen.height != height)
                {
                    Debug.LogError("Surface changed during river profile");
                    Application.Quit(3);
                    yield break;
                }
            }
            Directory.CreateDirectory("Logs");
            using (var output = new StreamWriter(pass == 0 ? "Logs/river.csv" : "Logs/river-replay.csv"))
            {
                output.WriteLine("sample,tick,deltaMs,frameStamp,cpuMs,gpuMs,renderMs");
                for (int i = 0; i < count; i++)
                {
                    FrameTiming t = timings[i];
                    output.WriteLine(Invariant($"{i},{simulation[i]},{intervals[i]:F6},{t.frameStartTimestamp},{t.cpuFrameTime:F6},{t.gpuFrameTime:F6},{t.cpuRenderThreadFrameTime:F6}"));
                }
            }
            Debug.Log($"RIVER PROFILE low={low} size={width}x{height} frames={count} incident={drill.SeenAt-start} caught={drill.Caught} diverted={drill.Rerouted} pass={pass} prime={ValleyScene.PrimeEffects}");
        }
    }
}
