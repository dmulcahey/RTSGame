#nullable enable
using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Video;

namespace Crossing
{
    public sealed partial class CommandPost
    {
        // The movie object goes away on Play. Observe the regular Start path
        // on its owning object after the last input has drained.
        internal IEnumerator CheckOpeningHandoff()
        {
            double stop = Time.realtimeSinceStartupAsDouble + 18;
            while (Time.realtimeSinceStartupAsDouble < stop && (!enabled || drill == null || rig == null))
                yield return null;
            yield return null;
            bool fresh = enabled && drill != null && !drill.Paused && server == null && rig != null &&
                         selection.Length == 1 && selection[0] == 0 && !dragging && !admin &&
                         GetComponentInChildren<VideoPlayer>(true) == null &&
                         GetComponentInChildren<LaunchFilm>(true) == null;
            Debug.Log($"FILM CHECK fieldStarted={enabled} freshField={fresh} tick={drill?.Tick} " +
                $"selected={selection.Length} paused={drill?.Paused} hdrActive={HDROutputSettings.main.active}");
            Application.Quit(fresh ? 0 : 2);
        }
    }

    // Private signed-player checks. Exercise the active HUD and the real
    // decoder without synthesizing OS events or changing saved preferences.
    internal sealed partial class LaunchFilm
    {
        private void StartPlaybackChecks()
        {
            var arguments = Environment.GetCommandLineArgs();
            bool complete = Array.IndexOf(arguments, "-film-complete") >= 0;
            if (!complete && Array.IndexOf(arguments, "-film-check") < 0) return;
            audit = captions = ui.Diagnose = true;
            if (Array.IndexOf(arguments, "-film-stills") >= 0 && Path.IsPathRooted(Application.consoleLogPath))
                checkLog = Application.consoleLogPath;
            StartCoroutine(PlaybackChecks(complete));
        }

        private string checkLog = "";
        private void Picture(string label)
        {
            if (checkLog.Length == 0) return;
            string path = Path.ChangeExtension(checkLog, label + ".png");
            if (File.Exists(path)) return;
            Debug.Log($"FILM CHECK requested player image {label} frame={lastFrame} hdrSurface={HDROutputSettings.main.active}");
            ScreenCapture.CaptureScreenshot(path);
        }

        private IEnumerator PlaybackChecks(bool complete)
        {
            void Problem(string reason)
            {
                Debug.LogError($"FILM CHECK failed {reason} step={step} frame={lastFrame} observed={presented}");
                Application.Quit(2);
            }
            bool Press(float x, float y) => canClick && ui.Hit(ui.Actual(new Rect(x, y, 1, 1)).center, true);
            if (cues.Length != 40 || !hasSdr || field.enabled || Watching != autoplay)
            {
                Problem("startup");
                yield break;
            }
            if (!autoplay) Replay();
            double limit = Now + 10;
            while (step == Step.Queued && Now < limit) yield return null;
            if (step != Step.Preparing || player == null)
            {
                Problem("expected a preparing movie");
                yield break;
            }
            var previous = player;
            Skip();
            for (int run = 1; run <= 2; run++)
            {
                limit = Now + 8;
                while ((!canClick || GetComponent<VideoPlayer>() != null) && Now < limit) yield return null;
                if (step != Step.Menu || field.enabled || lastCue != null || player != null ||
                    GetComponent<VideoPlayer>() != null ||
                    !Press(Mathf.Max(70, ui.W * .073f) + 462, ui.H * .5f - 18) || !Watching)
                {
                    Problem("menu cleanup or replay target");
                    yield break;
                }
                limit = Now + 16;
                while (Watching && !hasPicture && Now < limit) yield return null;
                var movie = player;
                if (movie == null || !hasPicture || lastFrame < 0 || lastFrame > 2 ||
                    ReferenceEquals(movie, previous) || GetComponents<VideoPlayer>().Length != 1 ||
                    movie.width != 1280 || movie.height != 720 || movie.audioTrackCount != 1 ||
                    !movie.IsAudioTrackEnabled(0) || movie.GetAudioChannelCount(0) != 2 ||
                    movie.GetAudioSampleRate(0) != 48000 || Math.Abs(movie.length - 160) > .05)
                {
                    Problem("new decoder, start frame or tracks");
                    yield break;
                }
                previous = movie;
                long first = lastFrame;
                limit = Now + 9;
                while (Watching && lastFrame < 54 && Now < limit) yield return null;
                if (!Watching || field.enabled || lastFrame < 54 || !ReferenceEquals(lastCue, cues[0]))
                {
                    Problem("first rendered named caption");
                    yield break;
                }
                Debug.Log($"FILM CHECK replay={run} first={first} frame={lastFrame} caption={lastCue!.Speaker} " +
                    $"decoder={movie.GetEntityId()} channels=2 rate=48000 field={field.enabled}");
                if (run == 1) Picture("caption");
                if (run == 2 && complete)
                {
                    limit = Now + 180;
                    int[] marks = { 508, 1708, 2099, 2377, 2485, 3463, 3579, 3804 };
                    int mark = 0;
                    while (Watching && Now < limit)
                    {
                        if (mark < marks.Length && lastFrame >= marks[mark])
                            Picture("frame-" + marks[mark++]);
                        yield return null;
                    }
                    if (lastFrame < 3837 || notice.Length != 0)
                    {
                        Problem("did not reach final picture");
                        yield break;
                    }
                }
                else
                {
                    controlsUntil = Now + 2;
                    yield return null;
                    if (!Press(ui.W - 116, 45) || Watching)
                    {
                        Problem("skip target");
                        yield break;
                    }
                }
            }
            yield return null;
            yield return null;
            if (step != Step.Menu || !canClick || player != null || GetComponent<VideoPlayer>() != null ||
                field.enabled || lastCue != null || hasPicture || arrival == null)
            {
                Problem("final menu and decoder cleanup");
                yield break;
            }
            Picture("menu");
            yield return null;
            yield return null;
            Debug.Log($"FILM CHECK controlsPassed=True longRun={complete} replays=2 preparingSkip=true hudDispatch=true " +
                $"poster={arrival.width}x{arrival.height} physicalInput=false displayVerified=false");
            if (!complete) { Application.Quit(0); yield break; }
            if (!Press(Mathf.Max(70, ui.W * .073f) + 148, ui.H * .5f - 18) || step != Step.Entering)
            {
                Problem("play target");
                yield break;
            }
            field.StartCoroutine(field.CheckOpeningHandoff());
        }
    }
}
