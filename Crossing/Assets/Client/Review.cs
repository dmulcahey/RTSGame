#nullable enable
using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace Crossing
{
    // Reproducible stills from the actual player, kept outside any timing pass.
    public sealed partial class CommandPost
    {
        private bool recordRiver, scriptedReview;

        partial void StartExercise()
        {
            string[] args = Environment.GetCommandLineArgs();
            hideInterface = Array.IndexOf(args, "-clean") >= 0;
            scriptedReview = Array.IndexOf(args, "-crossing-river-profile") >= 0 ||
                             Array.IndexOf(args, "-crossing-water") >= 0 ||
                             Array.IndexOf(args, "-crossing-audio") >= 0 ||
                             Array.IndexOf(args, "-crossing-review") >= 0;
            if (Array.IndexOf(args, "-order-proof") >= 0)
                StartMeasurements(args);
            else if (Array.IndexOf(args, "-crossing-river-profile") >= 0)
                StartCoroutine(ProfileRiver(Array.IndexOf(args, "-low") >= 0));
            else if (Array.IndexOf(args, "-crossing-water") >= 0)
                StartCoroutine(RiverReview(Array.IndexOf(args, "-low") >= 0, Array.IndexOf(args, "-veteran") >= 0));
            else if (Array.IndexOf(args, "-crossing-audio") >= 0)
                StartCoroutine(RecordMix());
            else if (Array.IndexOf(args, "-crossing-review") >= 0)
                StartCoroutine(Review(Array.IndexOf(args, "-dedicated") >= 0));
            else StartMeasurements(args);
        }

        private bool ReadyToCapture()
        {
            if (Application.isBatchMode)
            {
                Debug.LogError("Display capture needs a window. Use Watch for offscreen captures.");
                Application.Quit(4);
                return false;
            }
            // Check again at end of frame. A monitor move can invalidate
            // the swap chain even during a multi-frame capture.
            display.Update();
            if (display.CanCapture && display.Lock()) return true;
            Debug.LogError($"SDR capture requires a settled window. {RidgeDisplay.Detail}");
            Application.Quit(4);
            return false;
        }

        private IEnumerator AwaitDisplay()
        {
            double deadline = Time.realtimeSinceStartupAsDouble + RidgeDisplay.SwitchTimeoutSeconds;
            while (display.Switching && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        }

        // Offline visual capture. One real simulation step per output frame.
        // PNG/JPEG encoding stalls the app, so never use this mode for pacing.
        private IEnumerator RiverReview(bool low, bool veteran)
        {
            string directory = Path.GetFullPath(Path.Combine(
                Environment.GetEnvironmentVariable("CROSSING_CAPTURE") ?? "Logs",
                veteran ? "Veteran" : low ? "Waterline" : "Overhead"));
            Directory.CreateDirectory(directory);
            recordRiver = true;
            Time.captureFramerate = Drill.Hz;
            var frame = new WaitForEndOfFrame();
            if (low) rig.Waterline();
            if (veteran)
            {
                Follow(0);
                rig.Track(true, true);
            }
            for (int i = 0; i < 15; i++) yield return frame;
            if (display.Switching) { yield return AwaitDisplay(); yield return frame; }
            if (!ReadyToCapture()) yield break;
            Shelter();
            Dispatch();
            int start = drill.Tick, output = 0, contact = -1;
            using (var log = new StreamWriter(Path.Combine(directory, "frames.csv")))
            {
                log.WriteLine("frame,tick,observedAge,command,diverted");
                while (drill.Tick - start < 600 && age < 9.4f)
                {
                    yield return frame;
                    if (drill.Tick - start < 147) continue;
                    if (contact < 0 && drill.KnownDown) contact = output;
                    if (low) rig.Navigate(0, Vector2.zero, .035f);
                    if (!ReadyToCapture()) yield break;
                    Texture2D image = ScreenCapture.CaptureScreenshotAsTexture();
                    File.WriteAllBytes(Path.Combine(directory, $"{output:D4}.jpg"), image.EncodeToJPG(96));
                    Destroy(image);
                    log.WriteLine(Invariant($"{output},{drill.Tick},{age:F5},{!low && !veteran},{drill.Rerouted}"));
                    output++;
                }
            }
            Debug.Log($"RIVER CAPTURE low={low} frames={output} collapse={contact} tick={drill.SeenAt} observedAge={age:F3}");
            Application.Quit(contact >= 0 ? 0 : 3);
        }

        private IEnumerator Review(bool dedicated)
        {
            if (dedicated) Session(true);
            double deadline = Time.realtimeSinceStartupAsDouble + 70;
            var frame = new WaitForEndOfFrame();
            string directory = Path.GetFullPath(dedicated ? "Logs/Dedicated" : "Logs/Review");
            Directory.CreateDirectory(directory);
            bool Expired()
            {
                if (Time.realtimeSinceStartupAsDouble < deadline && server?.Error == null) return false;
                Debug.LogError(server?.Error ?? "Exercise timed out");
                Application.Quit(2);
                return true;
            }
            bool Capture(string name)
            {
                if (!ReadyToCapture()) return false;
                Texture2D image = ScreenCapture.CaptureScreenshotAsTexture();
                File.WriteAllBytes(Path.Combine(directory, name + ".png"), image.EncodeToPNG());
                Destroy(image);
                return true;
            }
            for (int i = 0; i < 10; i++) yield return frame;
            if (display.Switching) { yield return AwaitDisplay(); yield return frame; }
            if (!ReadyToCapture()) yield break;
            while (server != null && !server.Ready) { if (Expired()) yield break; yield return frame; }
            if (!Capture("field")) yield break;
            Follow(0);
            for (int i = 0; i < 12; i++) yield return frame;
            if (!Capture("inset")) yield break;
            rig.Track(true, true);
            for (int i = 0; i < 5; i++) yield return frame;
            if (!Capture("veteran")) yield break;
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-identity-check") >= 0)
            {
                foreach (int id in new[] { 2, 12, 16, 17, 23 })
                {
                    Pick(id / Drill.SquadSize, false, id);
                    roster = true;
                    Follow(id);
                    rig.Track(true, true);
                    for (int i = 0; i < 6; i++) yield return frame;
                    if (!Capture($"member-{id + 1:D4}")) yield break;
                }
                roster = false;
                Pick(0, false, 0);
                Follow(0);
                rig.Track(true, true);
                for (int i = 0; i < 6; i++) yield return frame;
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-light-check") >= 0)
            {
                var light = RenderSettings.sun;
                Quaternion original = light.transform.rotation;
                Shader.SetGlobalFloat("_InspectionMatte", 1);
                try
                {
                    foreach (int turn in new[] { -65, 0, 65 })
                    {
                        light.transform.rotation = Quaternion.Euler(0, turn, 0) * original;
                        for (int i = 0; i < 3; i++) yield return frame;
                        if (!Capture("inspection" + turn)) yield break;
                    }
                }
                finally
                {
                    Shader.SetGlobalFloat("_InspectionMatte", 0);
                    light.transform.rotation = original;
                }
                Debug.Log("LIGHT CHECK completed");
            }
            rig.Track(true);
            Shelter();
            Dispatch();
            while (!drill.KnownDown)
            {
                if (Expired()) yield break;
                if (drill.Tick % 30 == 0 && drill.Tick > 60 && !roster)
                {
                    roster = true;
                    yield return frame;
                    if (!Capture("history")) yield break;
                }
                yield return frame;
            }
            roster = false;
            while (age < .95f) { if (Expired()) yield break; yield return frame; }
            if (!Capture("failure")) yield break;
            while (age < 3) { if (Expired()) yield break; yield return frame; }
            ToggleAdmin();
            for (int i = 0; i < 5; i++) yield return frame;
            if (!Capture("admin")) yield break;
            ToggleAdmin();
            while (!drill.Complete) { if (Expired()) yield break; yield return frame; }
            yield return frame;
            if (!Capture("safe")) yield break;
            Debug.Log($"RESCUE VERIFIED tick={drill.Tick} beacon={drill.BeaconInside} reserves={drill.Rescued} " +
                $"caught={drill.Caught} diverted={drill.Rerouted} server={server?.Verified ?? 0}");
            if (!dedicated && Array.IndexOf(Environment.GetCommandLineArgs(), "-identity-check") >= 0)
            {
                rig.Track(false);
                rig.Focus(new Vector3(52, 0, 6), 42);
                Select(new[] { 1, 2 });
                for (int i = 0; i < 36; i++) yield return frame;
                if (!Capture("east-before")) yield break;
                MoveTo(new Vector3(57.62f, 0, .94f));
                while (drill.Moving > 0) { if (Expired()) yield break; yield return frame; }
                for (int i = 0; i < 12; i++) yield return frame;
                if (!Capture("east-move")) yield break;
                Pick(1, false);
                MoveTo(new Vector3(57.62f, 0, 11.44f));
                while (drill.Moving > 0) { if (Expired()) yield break; yield return frame; }
                for (int i = 0; i < 12; i++) yield return frame;
                if (!Capture("east-return")) yield break;
                Restart(4000, false);
                yield return frame;
                const int highId = 1016;
                Pick(highId / Drill.SquadSize, false, highId);
                roster = true;
                Follow(highId);
                rig.Track(true, true);
                for (int i = 0; i < 8; i++) yield return frame;
                if (!Capture("member-1017")) yield break;
            }
            Application.Quit();
        }

        partial void StartMeasurements(string[] args);
    }
}
