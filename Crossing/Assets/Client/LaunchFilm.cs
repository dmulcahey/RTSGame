#nullable enable
using System;
using System.IO;
using UnityEngine;
using UnityEngine.Video;
using UnityEngine.Rendering;
using static Crossing.FieldHud;

namespace Crossing
{
    public sealed partial class CommandPost
    {
        // Start constructs the drill, cameras, field audio and test machinery.
        // Holding it here also avoids an advancing server behind the menu.
        private void Awake()
        {
#if !UNITY_SERVER && !UNITY_EDITOR
            if (!enabled) return;
            var args = Environment.GetCommandLineArgs();
            bool stage = DuelDesk.StageRequested(args);
            if (!stage && (Application.isBatchMode || FilmTrack.Bypass(args))) return;
            if (stage || (Array.IndexOf(args, "-intro") < 0 && Array.IndexOf(args, "-film-signal") < 0 &&
                Array.IndexOf(args, "-film-audit") < 0))
            {
                enabled = false;
                var lobby = new GameObject("Match desk");
                lobby.transform.SetParent(transform, false);
                lobby.AddComponent<DuelDesk>().Open(this, HostPath, ToggleWindow);
                return;
            }
            // A source checkout can run the scenario without the optional intro.
            if (!File.Exists(Path.Combine(Application.streamingAssetsPath, "Film", "House-SDR.mp4")) &&
                Array.IndexOf(Environment.GetCommandLineArgs(), "-film-signal") < 0) return;
            var screen = new GameObject("Opening film");
            screen.transform.SetParent(transform, false);
            enabled = false;
            try { screen.AddComponent<LaunchFilm>().Open(this, ToggleWindow); }
            catch (Exception ex)
            {
                Debug.LogWarning($"Opening unavailable. Continuing to the field. {ex.Message}");
                screen.SetActive(false);
                Destroy(screen);
                enabled = true;
            }
#endif
        }
    }

    internal sealed partial class LaunchFilm : MonoBehaviour
    {
        private const string AutoKey = "Crossing.Film.Autoplay";
        private const string CaptionKey = "Crossing.Film.English";
        private const string HdrKey = "Crossing.Film.PreferHDR";
        private const TextAnchor Centre = TextAnchor.MiddleCenter;
        private enum Step { Menu, Queued, Preparing, Playing, Entering }
        private Step step;
        private CommandPost field = null!;
        private Action toggleWindow = null!;
        private readonly FieldHud ui = new FieldHud();
        private FilmTrack.Cue[] cues = Array.Empty<FilmTrack.Cue>();
        private VideoPlayer? player;
        private Texture2D? arrival;
        private bool lookedForArrival;
        private string sdr = "", hdr = "", notice = "", error = "";
        private bool autoplay, captions, preferHdr, usingHdr, ended, hasSdr, hasHdr;
        private bool hasPicture, canClick, outputActive;
        private bool signal, audit, returnToHdr;
        private FilmTrack.Cue? lastCue;
        private int presented, skippedFrames;
        private long largestStep;
        private FullScreenMode? displayMode;
        private double deadline, controlsUntil;
        private long lastFrame;
        private Vector2 mouse;
        private int drawnWidth, drawnHeight;
        private static double Now => Time.realtimeSinceStartupAsDouble;
        private bool Watching => step == Step.Queued || step == Step.Preparing || step == Step.Playing;

        // Only enable this define after proving the *entire* display path.
        // An active HDR swap chain alone says nothing about decoded PQ.
        private bool HdrReady
        {
            get
            {
                if (!hasSdr || !hasHdr) return false;
#if CROSSING_FILM_HDR_VERIFIED && UNITY_STANDALONE_OSX && !UNITY_EDITOR
                var output = HDROutputSettings.main;
                return output.available && output.active && output.displayColorGamut == ColorGamut.HDR10 &&
                    SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Metal;
#else
                return false;
#endif
            }
        }

        internal void Open(CommandPost owner, Action window)
        {
            field = owner;
            toggleWindow = window;
            var background = gameObject.AddComponent<Camera>();
            background.clearFlags = CameraClearFlags.SolidColor;
            background.backgroundColor = Color.black;
            background.cullingMask = 0;
            background.allowMSAA = false;
            string root = Path.Combine(Application.streamingAssetsPath, "Film");
            audit = Array.IndexOf(Environment.GetCommandLineArgs(), "-film-audit") >= 0;
            if (SignalProbe.TryPlay(this, root, out sdr))
            {
                signal = true;
                Queue();
                return;
            }
            sdr = Path.Combine(root, "House-SDR.mp4");
            hdr = Path.Combine(root, "House-HDR.mp4");
            hasSdr = File.Exists(sdr);
            hasHdr = File.Exists(hdr);
            autoplay = PlayerPrefs.GetInt(AutoKey, 1) != 0;
            captions = PlayerPrefs.GetInt(CaptionKey, 1) != 0;
            preferHdr = PlayerPrefs.GetInt(HdrKey, 1) != 0;
            try { cues = FilmTrack.Read(File.ReadAllText(Path.Combine(root, "dialogue.vtt"))); }
            catch (Exception ex)
            {
                Debug.LogWarning($"Opening captions unavailable. {ex.Message}");
            }
            Debug.Log($"FILM startup local={hasSdr} captions={captions} cues={cues.Length} autoplay={autoplay}");
            if (!hasSdr)
            {
                notice = "Opening film unavailable. You can still play.";
                Debug.LogWarning($"Missing local film {sdr}");
            }
            else if (autoplay) Replay();
            StartPlaybackChecks();
        }

        private void Replay()
        {
            if (step != Step.Menu || !hasSdr) return;
            notice = "";
            usingHdr = preferHdr && HdrReady;
            Queue();
        }

        private void Queue()
        {
            step = Step.Queued;
            presented = skippedFrames = 0;
            largestStep = 0;
            lastFrame = -1;
            lastCue = null;
            controlsUntil = Now + 3;
            canClick = false;
        }

        private void Prepare()
        {
            var source = gameObject.AddComponent<VideoPlayer>();
            player = source;
            source.playOnAwake = false;
            source.isLooping = false;
            source.source = VideoSource.Url;
            source.renderMode = VideoRenderMode.APIOnly;
            source.audioOutputMode = VideoAudioOutputMode.Direct;
            source.errorReceived += OnError;
            source.loopPointReached += OnEnd;
            source.url = new Uri(usingHdr ? hdr : sdr).AbsoluteUri;
            source.controlledAudioTrackCount = 1;
            step = Step.Preparing;
            deadline = Now + 10;
            lastFrame = -1;
            Debug.Log($"FILM preparing {source.url} captions={cues.Length} autoplay={autoplay}");
            source.Prepare();
        }

        // Never tear down a decoder inside its own callback. Each replay and
        // fallback gets a fresh instance, so a late event cannot end a new run.
        private void OnError(VideoPlayer source, string reason)
        {
            if (ReferenceEquals(source, player)) error = string.IsNullOrEmpty(reason) ? "Decoder error" : reason;
        }

        private void OnEnd(VideoPlayer source)
        {
            if (ReferenceEquals(source, player)) ended = true;
        }

        private void StopPlayer()
        {
            var source = player;
            player = null;
            ended = hasPicture = false;
            lastCue = null;
            error = "";
            if (source == null) return;
            source.errorReceived -= OnError;
            source.loopPointReached -= OnEnd;
            try { source.Stop(); }
            catch (Exception ex) { Debug.LogWarning($"FILM stop {ex.Message}"); }
            Destroy(source);
        }

        private void OnDisable() => StopPlayer();

        private void Finish(string reason)
        {
            Debug.Log($"FILM {reason} step={step} frame={lastFrame} observed={presented} gaps={skippedFrames} longestStep={largestStep}");
            StopPlayer();
            step = Step.Menu;
            canClick = false;
        }

        private void Failed(string reason)
        {
            Debug.LogWarning($"FILM {(usingHdr ? "HDR" : "SDR")} failed at {lastFrame}. {reason}");
            if (usingHdr && hasSdr)
            {
                StopPlayer();
                usingHdr = false;
                hasHdr = false;
                Queue();
                return;
            }
            notice = "Couldn’t play the opening. You can retry or start the game.";
            Finish("unavailable");
        }

        private void TickVideo()
        {
            if (error.Length != 0) { Failed(error); return; }
            if (ended)
            {
                if (hasPicture) Finish("complete");
                else Failed("Ended without a picture");
                return;
            }
            if (usingHdr && !HdrReady) { Failed("Display changed"); return; }
            if (step == Step.Queued) { Prepare(); return; }
            var source = player!;
            if (step == Step.Preparing && source.isPrepared)
            {
                if (source.audioTrackCount == 0) { Failed("Missing audio track"); return; }
                source.EnableAudioTrack(0, true);
                if (source.canSetSkipOnDrop) source.skipOnDrop = true;
                source.Play();
                step = Step.Playing;
                deadline = Now + 5;
            }
            if (step == Step.Playing && source.texture != null && source.frame >= 0 && source.frame != lastFrame)
            {
                // A polled gap is evidence of a missed observation. A display capture
                // is still necessary to distinguish it from a visibly skipped frame.
                if (lastFrame >= 0)
                {
                    long distance = source.frame - lastFrame;
                    largestStep = Math.Max(distance, largestStep);
                    if (distance > 1) skippedFrames += (int)(distance - 1);
                }
                presented++;
                lastFrame = source.frame;
                deadline = Now + 5;
                if (hasPicture) return;
                hasPicture = true;
                controlsUntil = Now + 2.5;
                Debug.Log($"FILM {(signal ? "signal" : usingHdr ? "HDR" : "SDR")} first={lastFrame} {source.width}x{source.height} " +
                    $"fps={source.frameRate} seconds={source.length} texture={source.texture.graphicsFormat}");
            }
            if (Now > deadline) Failed($"Timeout during {step}");
        }

        private void Toggle(string key, ref bool value)
        {
            value = !value;
            try
            {
                PlayerPrefs.SetInt(key, value ? 1 : 0);
                PlayerPrefs.Save();
                Debug.Log($"FILM saved {key}={value}");
            }
            catch (Exception ex)
            {
                notice = "Couldn’t save preferences. Changes apply to this session.";
                Debug.LogWarning($"FILM settings {ex.Message}");
            }
        }

        private void ToggleAutoplay() => Toggle(AutoKey, ref autoplay);
        private void ToggleCaptions() { if (cues.Length > 0) Toggle(CaptionKey, ref captions); }
        private void Skip() => Finish("skipped");
        private void Enter() => step = Step.Entering;

        private void Update()
        {
            if (step == Step.Entering)
            {
                // Drain held keys and mouse buttons before enabling gameplay.
                if (Input.anyKey || Input.anyKeyDown || Input.mouseScrollDelta != Vector2.zero) return;
                if (returnToHdr)
                {
                    HDROutputSettings.main.RequestHDRModeChange(true);
                    Debug.Log("FILM returning the field to its original HDR surface");
                }
                gameObject.SetActive(false);
                Destroy(gameObject);
                Debug.Log("FILM entering field");
                field.enabled = true;
                return;
            }

            // Only the 720p SDR movie is installed in this preview. Present the
            // menu, captions and film on the matching Unity surface, preserving
            // the original HDR game mode and the separate HDR staircase test.
            if (!signal && !returnToHdr && hasSdr && !hasHdr && HDROutputSettings.main.active &&
                (SystemInfo.hdrDisplaySupportFlags & HDRDisplaySupportFlags.RuntimeSwitchable) != 0)
            {
                HDROutputSettings.main.RequestHDRModeChange(false);
                returnToHdr = true;
                Debug.Log("FILM requested SDR surface for SDR-only program");
            }
            var cursor = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            if (mouse != cursor || Input.anyKeyDown) controlsUntil = Now + 2.5;
            mouse = cursor;
            if (Watching && (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Space)))
            {
                Skip();
                return;
            }
            if (Input.GetKeyDown(KeyCode.F11)) toggleWindow();
            else if (Input.GetKeyDown(KeyCode.A)) ToggleAutoplay();
            else if (Input.GetKeyDown(KeyCode.C)) ToggleCaptions();
            else if (step == Step.Menu && Input.GetKeyDown(KeyCode.R)) Replay();
            else if (step == Step.Menu && Input.GetKeyDown(KeyCode.Return)) Enter();
            else if (canClick && Input.GetMouseButtonDown(0) && drawnWidth == Screen.width && drawnHeight == Screen.height)
                ui.Hit(mouse, true);

            if (!Watching) return;
            try { TickVideo(); }
            catch (Exception ex) { Failed(ex.Message); }
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || Screen.width <= 0 || Screen.height <= 0) return;
            var output = HDROutputSettings.main;
            if (drawnWidth != Screen.width || drawnHeight != Screen.height ||
                displayMode != Screen.fullScreenMode || outputActive != output.active)
            {
                drawnWidth = Screen.width;
                drawnHeight = Screen.height;
                displayMode = Screen.fullScreenMode;
                outputActive = output.active;
                Debug.Log($"FILM viewport={drawnWidth}x{drawnHeight} mode={Screen.fullScreenMode} " +
                    $"display={Display.main.systemWidth}x{Display.main.systemHeight} " +
                    $"outputActive={output.active} available={output.available} gamut={output.displayColorGamut} " +
                    $"surface={output.graphicsFormat} paperWhite={output.paperWhiteNits}");
            }
            ui.Begin(mouse);
            canClick = true;
            if (step == Step.Menu) DrawMenu();
            else if (Watching) DrawFilm();
            else ui.Text(new Rect(0, ui.H / 2 - 22, ui.W, 44), "Entering the field…", 22, White, true, Centre);
        }

        private void OnDestroy()
        {
            if (arrival != null) Destroy(arrival);
        }

        private void DrawMenu()
        {
            // Decode the original Bellwater establishing frame on demand, so
            // the poster never delays the first frame or a requested skip.
            if (!lookedForArrival)
            {
                lookedForArrival = true;
                string path = Path.Combine(Application.streamingAssetsPath, "Film", "Bellwater.png");
                if (File.Exists(path))
                {
                    var picture = new Texture2D(2, 2, TextureFormat.RGB24, false);
                    try
                    {
                        if (ImageConversion.LoadImage(picture, File.ReadAllBytes(path), true)) arrival = picture;
                    }
                    catch (IOException ex) { Debug.LogWarning($"Film artwork unavailable. {ex.Message}"); }
                    finally { if (arrival == null) Destroy(picture); }
                }
            }
            float x = Mathf.Max(70, ui.W * .073f), y = ui.H * .5f - 206;
            ui.Fill(new Rect(0, 0, ui.W, ui.H), Ink);
            if (arrival != null)
                GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), arrival, ScaleMode.ScaleAndCrop, false);
            ui.Fill(new Rect(0, 0, ui.W, ui.H), new Color(.025f, .057f, .07f, .22f));
            ui.Fill(new Rect(x - 44, y - 46, 698, 508), new Color(.022f, .078f, .096f, .935f));
            ui.Fill(new Rect(x, y, 51, 4), Mint);
            ui.Fill(new Rect(x + 57, y, 16, 4), Amber);
            ui.Text(new Rect(x, y + 16, 610, 75), "THE CROSSING", 52, White, true);
            ui.Text(new Rect(x, y + 93, 610, 36), "The House on the Eighth Map    /    2:40", 23, Quiet);
            ui.Button(new Rect(x, y + 159, 296, 58), "Play    Enter", Enter, true, size: 21);
            ui.Button(new Rect(x + 314, y + 159, 296, 58), "Replay film    R", Replay, enabled: hasSdr, size: 21);
            Settings(x, y + 240, 296, 18);
            if (HdrReady)
                ui.Button(new Rect(x, y + 300, 296, 42), preferHdr ? "Prefer HDR" : "Use SDR",
                    () => Toggle(HdrKey, ref preferHdr), active: preferHdr);
            ui.Text(new Rect(x, y + 350, 610, 36), notice, 18, Amber);
            ui.Label(x, y + 396, "F11    Switch display mode", Quiet, 480);
        }

        private void Settings(float x, float y, float width, float gap)
        {
            ui.Button(new Rect(x, y, width, 42), autoplay ? "Autoplay on    A" : "Autoplay off    A",
                ToggleAutoplay, active: autoplay);
            ui.Button(new Rect(x + width + gap, y, width, 42), cues.Length == 0 ? "Subtitles unavailable" :
                captions ? "English subtitles on    C" : "English subtitles off    C",
                ToggleCaptions, enabled: cues.Length > 0, active: captions && cues.Length > 0);
        }

        private void DrawFilm()
        {
            if (hasPicture && player != null && player.texture != null)
            {
                GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), player.texture, ScaleMode.ScaleToFit, false);
                var cue = captions ? FilmTrack.At(cues, player.time) : null;
                if (audit && !ReferenceEquals(cue, lastCue))
                {
                    lastCue = cue;
                    Debug.Log($"FILM cue={Array.IndexOf(cues, cue) + 1} frame={player.frame} time={player.time:F4}");
                }
                if (cue != null)
                {
                    float height = cue.Dialogue.Contains('\n') ? 114 : 81;
                    // The nurse's badge and live vote occupy the lower third. Use a
                    // steady upper-left region below the clerk's red eye and the controls.
                    float width = cue.AboveBallot ? 816 : 990;
                    float x = cue.AboveBallot ? (ui.W - 1440) * .5f + 72 : (ui.W - width) * .5f;
                    float y = cue.AboveBallot ? (ui.H - 810) * .5f + 286 : (ui.H + 810) * .5f - 42 - height;
                    ui.Fill(new Rect(x, y, width, height), Panel);
                    ui.Text(new Rect(x, y + 5, width, 30), cue.Speaker, 21, Mint, true, Centre);
                    ui.Text(new Rect(x, y + 34, width, height - 39), cue.Dialogue, 28, White, false, Centre);
                }
                if (Now >= controlsUntil) return;
            }
            else ui.Text(new Rect(0, ui.H / 2 - 22, ui.W, 44), "The House on the Eighth Map", 25, White, true, Centre);
            Settings(26, 24, 220, 12);
            ui.Button(new Rect(ui.W - 205, 24, 179, 42), "Skip    Esc / Space", Skip, true);
        }
    }
}
