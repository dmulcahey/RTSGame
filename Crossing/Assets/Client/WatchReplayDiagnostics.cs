#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
#nullable enable
using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // Preserve the bytes before verification so a divergence remains reproducible.
        private void PreserveWatch(string file, bool recover=false, Action<RecordedMatch,byte[]>? verify=null)
        {
            var recording = audienceCapture;
            if (recording == null)
            {
                if (verify != null) throw new InvalidDataException("Missing live Watch journal.");
                return;
            }
            var player = watch ?? throw new InvalidOperationException("Recorder without a live Watch.");
            audienceCapture = null;
            using (recording)
            {
                var path = Path.Combine(Setting("OUTPUT"), file);
                var history = player.CaptureAfterBatch(recording, recover);
                File.WriteAllBytes(path, history.Encode());
                if (recover)
                    Debug.Log($"Watch failure displayed {player.Tick}/{player.Applied}, saved {history.EndTick}/{history.InputCount}.");
                var bytes = File.ReadAllBytes(path);
                if (recover && history.Staged)
                {
                    // Recovery can end at the opening, before movement and combat.
                    // Validate the saved prefix without exposing a playable import.
                    RidgeWatchWorkload.VerifySaved(history, bytes);
                    return;
                }
                var match = RecordedMatch.Decode(bytes);
                if (verify == null) match.Verify();
                else verify(match, bytes);
                if (!recover && (match.EndTick != player.Tick || match.InputCount != player.Applied ||
                    match.InputCount != recording.InputCount))
                    throw new InvalidDataException("Watch recording missed the final position.");
            }
        }

        // Unity stops a throwing coroutine without necessarily exiting the batch player.
        private IEnumerator CheckedWatch()
        {
            string? fault = null;
            void OnLog(string message, string trace, LogType type)
            {
                if (type is LogType.Error or LogType.Exception or LogType.Assert) fault ??= message;
            }
            Application.logMessageReceived += OnLog;
            var run = RecordWatch();
            try
            {
                while (true)
                {
                    try
                    {
                        bool more = run.MoveNext();
                        if (fault != null) throw new InvalidOperationException(fault);
                        if (!more) break;
                    }
                    catch (Exception failure)
                    {
                        Debug.LogException(failure);
                        try { PreserveWatch("failed.rcm", recover:true); }
                        catch (Exception save) { Debug.LogException(save); }
                        Application.Quit(2);
                        break;
                    }
                    yield return run.Current;
                }
            }
            finally
            {
                Application.logMessageReceived -= OnLog;
                (run as IDisposable)?.Dispose();
            }
        }

        private static string WatchDigest(byte[] bytes)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        private static RenderTexture WatchDisplay(RenderTexture texture)
        {
            var previous = RenderTexture.active;
            bool srgb = GL.sRGBWrite;
            var display = RenderTexture.GetTemporary(texture.width, texture.height, 0,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            try
            {
                // Convert only the finished image to display sRGB, never the lighting input.
                GL.sRGBWrite = display.sRGB;
                Graphics.Blit(texture, display);
                return display;
            }
            catch { RenderTexture.ReleaseTemporary(display); throw; }
            finally { RenderTexture.active = previous; GL.sRGBWrite = srgb; }
        }

        private static byte[] WatchImage(RenderTexture texture, out string pixelsSha256)
        {
            var display = WatchDisplay(texture);
            try { return ReadWatchDisplay(display, out pixelsSha256); }
            finally { RenderTexture.ReleaseTemporary(display); }
        }

        private static byte[] ReadWatchDisplay(RenderTexture display, out string pixelsSha256)
        {
            var previous = RenderTexture.active;
            var frame = new Texture2D(display.width, display.height, TextureFormat.RGB24, false);
            try
            {
                RenderTexture.active = display;
                frame.ReadPixels(new Rect(0, 0, display.width, display.height), 0, 0, false);
                frame.Apply(false);
                return EncodeWatchFrame(frame, out pixelsSha256);
            }
            finally { RenderTexture.active = previous; Destroy(frame); }
        }

        private static byte[] EncodeWatchFrame(Texture2D frame, out string pixelsSha256)
        {
            var pixels = frame.GetPixels32();
            if (pixels.All(p => p.Equals(pixels[0]))) throw new InvalidDataException("Blank Watch frame.");
            pixelsSha256 = WatchDigest(frame.GetRawTextureData());
            return frame.EncodeToPNG();
        }

        [Serializable]
        private sealed class WatchStop
        {
            public string build = Application.buildGUID, name = "", sourceSha256 = "", finalFingerprint = "";
            public string board = "", rules = "", camera = "", frameSha256 = "", pixelsSha256 = "";
            public int frame, pov, tick, first, applied, last, rendered, seats, rate = Duel.Rate;
            public bool paired;
            public float seconds, distance, pitch, yaw, fov;
            public Vector3 centre, eye;
        }

        private IEnumerable ReplayFrames(string source, int pov, RenderTexture texture, Action render, Func<int> rendered)
        {
            string name = Setting("STOP");
            if (Path.GetFileName(name) != name) throw new InvalidDataException("Invalid stop name.");
            var data = File.ReadAllBytes(source);
            var archive = RecordedMatch.Decode(data);
            var player = new RidgeWatch(archive);
            if (!player.CanObserve(pov) || !player.Paired && (Setting("VIEW") is "west" or "east"))
                throw new InvalidDataException("No report available for that viewer.");
            int tick = int.Parse(Setting("TICK")), count = int.Parse(Setting("INPUTS"));
            int first = archive.Position(tick, true), last = archive.Position(tick);
            if (count < -1 || count > last - first)
                throw new InvalidDataException($"Tick {tick} has {last-first} inputs.");
            int applied = count < 0 ? last : first + count;
            archive.Verify();

            // One fresh process per stop. Seek through the normal desk and let its
            // interpolation cushion drain while the archival clock stays paused.
            Time.captureFramerate = Duel.Rate;
            yield return null;
            watch = player;
            SwitchReport(pov);
            LateUpdate();
            yield return null;
            ReplaySeek(tick, applied);
            if (watch != player || view == null) throw new InvalidDataException("Watch could not seek. " + libraryNote);
            LateUpdate();
            yield return null;
            var camera = ridge!.CameraPath;
            string preset = Setting("CAMERA");
            camera.Start(view, preset == "overview");
            if (preset == "pose")
            {
                var p = Setting("POSE").Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                camera.DiagnosticPose = (new Vector3(p[0], p[1], p[2]), p[3], p[4], p[5]);
            }
            // UnitTime has been stored as a Single. Mono can keep the division
            // in a comparison at greater precision. Compare the stored bits of
            // both clocks so fractional ticks settle without a time tolerance.
            int expectedTime = BitConverter.SingleToInt32Bits(tick / (float)Duel.Rate);
            int initial = rendered();
            for (int frame = 0; ; frame++)
            {
                int prior = rendered();
                render();
                if (rendered() <= prior) throw new InvalidOperationException("No Watch camera completion.");
                int actualTime = BitConverter.SingleToInt32Bits(ridge.UnitTime);
                if (frame >= 2 && actualTime == expectedTime) break;
                if (frame >= 120) throw new TimeoutException($"Motion at {ridge.UnitTime:R}s ({actualTime:X8}, expected {expectedTime:X8}), Watch tick {player.Tick}, input {player.Applied}.");
                yield return null;
            }
            if (!player.PlaybackPaused || player.Tick != tick || player.Applied != applied ||
                player.FirstAtTick != first || player.LastAtTick != last || view.Tick != tick ||
                watchPov != pov || view.PublicAudience != (pov == RidgeWatch.All) || (pov >= 0 && view.Seat != pov))
                throw new InvalidDataException("Requested Watch position or viewpoint was not displayed.");

            var lens = ridge.Lens;
            var stop = new WatchStop {
                name = name, sourceSha256 = WatchDigest(data), finalFingerprint = archive.FinalFingerprint,
                board = view.Layout.Code, rules = view.Config.Digest, camera = preset, frame = Time.frameCount,
                pov = watchPov, tick = player.Tick, first = player.FirstAtTick, applied = player.Applied,
                seats = player.SeatCount, paired = player.Paired,
                last = player.LastAtTick, rendered = rendered() - initial, seconds = ridge.UnitTime,
                centre = camera.SurveyCentre, distance = camera.Distance, eye = lens.transform.position,
                pitch = lens.transform.eulerAngles.x, yaw = lens.transform.eulerAngles.y, fov = lens.fieldOfView
            };
            string folder = Setting("OUTPUT");
            using var captures = new WatchReadbacks(folder);
            captures.Capture(texture, 1, name, stop.frame, stop, (image, raw) =>
            {
                stop.frameSha256 = WatchDigest(image);
                stop.pixelsSha256 = raw;
                File.WriteAllBytes(Path.Combine(folder, stop.name + ".png"), image);
                File.WriteAllText(Path.Combine(folder, "stop.json"), JsonUtility.ToJson(stop, true));
            });
            foreach (var wait in captures.Drain()) yield return wait;
        }
    }
}
#endif
