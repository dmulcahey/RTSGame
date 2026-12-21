#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Crossing
{
    public sealed partial class CommandPost : MonoBehaviour
    {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("CrossingWindow")]
        private static extern int CrossingOnMainThread();

        // An asynchronous issue or match save can be the first native call.
        // Load the bundle after graphics initialization and before any scene.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void PrepareMacPlayer()
        {
            if (CrossingOnMainThread()!=1)
                throw new InvalidOperationException("Mac plug-in initialization requires the main thread.");
        }
#endif
        private Drill drill = null!;
        private RidgeDisplay display = null!;
        private RidgeLocalSettings preferences = null!;
        private uint displayGeneration;
        private void OnApplicationPause(bool paused) { if (!paused) display?.Invalidate(); }
        private LocalLink? server;
        private ValleyScene valley = null!;
        private ViewRig rig = null!;
        private FieldAudio sounds = null!;
        private FormationView formation = null!;
        private Guide guide = null!;
        private readonly FieldHud hud = new FieldHud();
        private int[] selection = { 0 };
        private int inspecting, followed;
        private bool admin, help, roster, muted, pausedByMenu, dragging;
        private Vector2 dragOrigin;
        private double accumulator, lastTime;
        private int oldTick, knownGeneration, warnings, losses, arrived;
        private bool recorded, success;
        private string message = "";
        private float messageEnd, fraction, age;
        private Color signal;
        private static readonly Vector3 Relay = new Vector3(32, 0, -7);
        private static readonly Bounds Station = new Bounds(Relay + Vector3.up * 2.4f, new Vector3(9.5f, 5, 8.5f));
        private static readonly int FieldClock = Shader.PropertyToID("_FieldTime");
        private const float ToMetres = .001f;

        private static string HostPath => Application.isEditor
            ? Path.GetFullPath(Path.Combine(Application.dataPath, "../Builds/Host/CrossingServer"))
            : Path.Combine(Application.dataPath, "Helpers", "CrossingServer");

        // The collapse preview uses a temporary physics scene. Unload it only
        // once Unity has finished loading this scene and registered it as active.
        private void Start()
        {
            Application.runInBackground = true;
            RiverMirror.Configure();
            string[] args = Environment.GetCommandLineArgs();
            preferences ??= new RidgeLocalSettings(args, Application.isBatchMode ? null : Application.persistentDataPath);
            display = RidgeDisplay.Open(preferences, args);
            checkPointer = Array.IndexOf(args, "-crossing-click-check") >= 0;
            if (checkPointer) WindowPointer.Start();
            var rules = JsonUtility.FromJson<Rules>(File.ReadAllText(
                Path.Combine(Application.streamingAssetsPath, "field-rules.json")));
            drill = new Drill(rules);
            gameObject.AddComponent<AudioListener>();
            sounds = gameObject.AddComponent<FieldAudio>();
            valley = new ValleyScene(transform);
            rig = new ViewRig(transform, valley);
            displayGeneration = RidgeDisplay.Generation;
            RidgeOutput.Pace(preferences, RidgeDisplay.RefreshHz);
            rig.SetQuality(preferences[RidgeLocalSettings.Quality] != 0);
            sounds.PrepareImpacts(ValleySpray.Contacts);
            formation = new FormationView(valley);
            guide = new Guide();
            ResetView();
            lastTime = Time.realtimeSinceStartupAsDouble;
            StartExercise();
        }

        internal void StartRescue(RidgeLocalSettings local)
        {
            preferences = local;
            // Normally Awake deferred the first Start. A previously started
            // drill needs a fresh window owner when it resumes.
            if (rig != null)
            {
                display = RidgeDisplay.Open(preferences, Environment.GetCommandLineArgs());
                displayGeneration = RidgeDisplay.Generation;
                RidgeOutput.Pace(preferences, RidgeDisplay.RefreshHz);
                rig.SetQuality(preferences[RidgeLocalSettings.Quality] != 0);
                rig.CutHistory();
            }
            enabled = true;
        }

        private void OnDestroy()
        {
            display?.Dispose();
            server?.Dispose();
            if (checkPointer || trial != null) WindowPointer.Stop();
            valley?.Dispose();
            rig?.Dispose();
        }

        private void OnApplicationQuit() => server?.Dispose();

        private void ResetView()
        {
            knownGeneration = drill.Generation;
            selection = new[] { 0 };
            inspecting = followed = warnings = arrived = losses = oldTick = 0;
            accumulator = 0;
            recorded = success = pausedByMenu = roster = dragging = false;
            rig.Home();
            if (drill.Units.Length > 144) rig.Survey(drill);
            rig.Track(drill.Dispatched, newSubject: true);
            messageEnd = 0;
            sounds.Cue("reset");
        }

        private void Session(bool dedicated)
        {
            server?.Dispose();
            server = null;
            drill = new Drill(drill.Rules);
            if (dedicated)
            {
                server = new LocalLink(HostPath, drill);
                server.OrderAccepted += Acknowledge;
            }
            ResetView();
            admin = false;
            Notify(dedicated ? "Local server starting" : "Offline exercise ready", FieldHud.Mint);
        }

        private void Notify(string text, Color color, float duration = 3)
        {
            message = text;
            signal = color;
            messageEnd = Time.unscaledTime + duration;
        }

        private void Acknowledge(Order order)
        {
            switch (order.Kind)
            {
                case Command.Move:
                    Notify(drill.Paused ? "Order queued    /    Resume to move" : "Move acknowledged", FieldHud.Mint, 1.2f);
                    break;
                case Command.Garrison:
                    Notify("Garrison ordered    /    East Relay", FieldHud.Mint, 1.7f);
                    break;
                case Command.Dispatch:
                    Notify("Reserves inbound    /    Main span unstable", FieldHud.Amber);
                    break;
            }
        }

        private bool Send(Order order, string cue = "click")
        {
            if (!(server?.Submit(order) ?? drill.Accept(order)))
            {
                Notify("Order unavailable", FieldHud.Amber);
                return false;
            }
            if (server == null) Acknowledge(order);
            else if (order.Kind == Command.Move || order.Kind == Command.Garrison || order.Kind == Command.Dispatch)
                Notify("Order sent", FieldHud.Quiet, 1.2f);
            sounds.Cue(cue);
            return true;
        }

        private void Update()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            display.Update();
            if (displayGeneration != RidgeDisplay.Generation)
            {
                displayGeneration = RidgeDisplay.Generation;
                rig.CutHistory();
                if (trial == null && !scriptedReview) RidgeOutput.Pace(preferences, RidgeDisplay.RefreshHz);
            }
            if (scriptedReview || checkPointer || trial != null) RecordDisplay();
            double elapsed = recordRiver ? 1.0 / Drill.Hz :
                profileRiver ? .5 / Drill.Hz : Math.Min(.25, now - lastTime);
            lastTime = now;
            BeforeInput();
            if (trial == null && !scriptedReview)
            {
                Keyboard();
                Pointer();
            }
            if (server != null)
            {
                int priorRejections = server.Rejected;
                server.Pump(drill);
                if (server.Rejected != priorRejections) Notify("Server declined order", FieldHud.Amber);
                accumulator = drill.Tick != oldTick ? 0 : accumulator + elapsed;
            }
            else if (!drill.Paused)
            {
                accumulator += elapsed;
                while (accumulator >= 1.0 / Drill.Hz)
                {
                    drill.Step();
                    if (trial != null) MeasureTrialStep();
                    accumulator -= 1.0 / Drill.Hz;
                }
            }
            if (knownGeneration != drill.Generation) ResetView();
            oldTick = drill.Tick;
            fraction = drill.Paused ? 1 : Mathf.Clamp01((float)(accumulator * Drill.Hz));
            BeforePresent();
            Observe();
            Present();
            AfterSimulation();
        }

        private void Observe()
        {
            if (drill.KnownDown && !recorded)
            {
                recorded = true;
                sounds.Cue("collapse");
                Notify($"Span lost    /    {drill.Caught} on the bridge at collapse",
                    FieldHud.Amber, 5);
            }
            if (drill.WarningCount > warnings)
            {
                warnings = drill.WarningCount;
                sounds.Cue("warning");
                Notify($"{drill.Holding} holding    /    Check north route and standing orders", FieldHud.Amber, 6);
            }
            if (drill.Lost > losses)
            {
                losses = drill.Lost;
                sounds.Cue("lost");
                Notify($"{losses} lost at the crossing", FieldHud.Amber, 6);
            }
            if (drill.BeaconInside == Drill.SquadSize && arrived < Drill.SquadSize)
            {
                sounds.Cue("secured");
                Notify("Beacon secure    /    12 inside East Relay", FieldHud.Mint);
            }
            arrived = drill.BeaconInside;
            if (!success && drill.Complete) sounds.Cue("secured");
            success = drill.Complete;
        }

        private void Present()
        {
            float seconds = (drill.Tick + fraction) / Drill.Hz;
            age = drill.KnownDown ? seconds - (float)drill.SeenAt / Drill.Hz : -1;
            Shader.SetGlobalFloat(FieldClock, seconds);
            valley.Present(seconds, age, drill.North != Passage.Closed, drill.Inside > 0, rig.Quality);
            ref Walker subject = ref drill.Units[followed];
            bool entering = drill.Squads[followed / Drill.SquadSize].Intent == Intent.Garrison;
            rig.Present(subject, formation.Position(subject, fraction, age), entering);
            rig.Reflect();
            formation.Present(drill, rig, followed, fraction, age);
            if (!rig.Channel && !CleanView) guide.Draw(drill, selection, rig, formation, fraction, age);
            sounds.Mix(drill.Paused, subject.InTransit, rig.Follow || rig.Distance < 20,
                muted ? 0 : .56f, drill.Rules.speed * .001f);
        }

        private void Select(int[] squads, int individual = -1)
        {
            selection = squads;
            if (checkPointer) Debug.Log($"SELECT {squads.Length} squads first={(squads.Length == 0 ? -1 : squads[0])} member={individual}");
            if (squads.Length > 0)
                inspecting = individual >= 0 ? individual : squads[0] * Drill.SquadSize;
            else roster = false;
            sounds.Cue("select");
        }

        private void Pick(int id, bool toggle, int individual = -1)
        {
            if (!toggle) Select(new[] { id }, individual);
            else
            {
                var set = new SortedSet<int>(selection);
                if (!set.Add(id)) set.Remove(id);
                var values = new int[set.Count];
                set.CopyTo(values);
                Select(values);
            }
        }

        private static string GroupName(int group) => group switch
        {
            0 => "Beacon", 1 => "Kestrel", 2 => "Cairn", 3 => "Tundra", _ => $"Rescue {group + 1:000}"
        };

        private void Shelter()
        {
            if (selection.Length == 0) Select(new[] { 0 });
            if (checkPointer) Debug.Log($"STATION hit {selection.Length} squads");
            Send(new Order(Command.Garrison, 0, 0, selection), "garrison");
        }

        private void Dispatch()
        {
            if (drill.Dispatched || drill.Units.Length <= Drill.SquadSize) return;
            Send(new Order(Command.Dispatch), "convoy");
        }

        private void MoveTo(Vector3 point)
        {
            if (checkPointer) Debug.Log($"DESTINATION {point} screen={rig.Tactical.WorldToScreenPoint(point)}");
            if (selection.Length == 0)
            {
                Notify("Select a squad first", FieldHud.Amber);
                return;
            }
            if ((point - Relay).sqrMagnitude < 29) { Shelter(); return; }
            if (Mathf.Abs(point.x) < 10 || Mathf.Abs(point.x) > 850 || Mathf.Abs(point.z) > 850)
            {
                Notify("Choose a destination on either bank", FieldHud.Amber);
                return;
            }
            var order = new Order(Command.Move, Mathf.RoundToInt(point.x * 1000),
                Mathf.RoundToInt(point.z * 1000), selection);
            if (Send(order, "move"))
                guide.Ping(point, Time.unscaledTime, server == null ? drill.Sequence : 0);
        }

        private void Follow(int id)
        {
            bool active = !rig.Follow || followed != id;
            rig.Track(active, rig.Swapped, newSubject: followed != id);
            followed = id;
            sounds.Cue("follow");
        }

        private void TogglePause()
        {
            pausedByMenu = false;
            Send(new Order(Command.Pause));
        }

        private void ToggleWindow()
        {
            help = false;
            Screen.fullScreenMode = Screen.fullScreenMode == FullScreenMode.Windowed
                ? FullScreenMode.MaximizedWindow : FullScreenMode.Windowed;
        }

        private void ToggleAdmin()
        {
            admin = !admin;
            help = roster = false;
            if (admin)
            {
                pausedByMenu = !drill.Paused;
                if (pausedByMenu) Send(new Order(Command.Pause));
            }
            else if (pausedByMenu && drill.Paused) TogglePause();
        }

        private void Restart(int size, bool march)
        {
            Send(new Order(march ? Command.Replay : Command.Restart, size));
            admin = help = false;
        }

        private void PolicyChange()
        {
            if (selection.Length == 0) return;
            int policy = drill.Squads[selection[0]].Policy == Policy.Detour ? 1 : 0;
            Send(new Order(Command.Policy, policy, 0, selection));
        }

        private void Keyboard()
        {
            bool Down(KeyCode key) => Input.GetKeyDown(key);
            if (Down(KeyCode.Escape))
            {
                if (admin) ToggleAdmin();
                else if (help || roster) help = roster = false;
                else if (rig.Swapped) rig.Track(true);
                else Select(Array.Empty<int>());
            }
            if (Down(KeyCode.F1) || Down(KeyCode.Slash)) help = !help;
            if (Down(KeyCode.F11)) ToggleWindow();
            if (Down(KeyCode.F8)) hideInterface = !hideInterface;
            if (Down(KeyCode.BackQuote) || Down(KeyCode.F2)) ToggleAdmin();
            if (Down(KeyCode.Space)) TogglePause();
            if (Down(KeyCode.M)) muted = !muted;
            if (Down(KeyCode.Tab) && rig.Follow) rig.Track(true, !rig.Swapped);
            if (Down(KeyCode.F)) Follow(0);
            if (Down(KeyCode.G)) Shelter();
            if (Down(KeyCode.H) && selection.Length > 0) Send(new Order(Command.Stop, 0, 0, selection));
            if (Down(KeyCode.T)) PolicyChange();
            if (Down(KeyCode.R)) Dispatch();
            if (Down(KeyCode.I) && selection.Length > 0) roster = !roster;
            if (Down(KeyCode.Home) || Down(KeyCode.C)) rig.Home();
            if (Down(KeyCode.X)) rig.Waterline();
            if (Down(KeyCode.V)) rig.Survey(drill);
            if (Down(KeyCode.B)) Send(new Order(Command.Collapse));
            if (Down(KeyCode.Period) && drill.Paused) Send(new Order(Command.Advance));
            for (int i = 0; i < Mathf.Min(9, drill.Squads.Length); i++)
                if (Down(KeyCode.Alpha1 + i)) Pick(i, Shift);
            if (Down(KeyCode.A) && (Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.LeftControl)))
            {
                var ids = new int[drill.Squads.Length];
                for (int i = 0; i < ids.Length; i++) ids[i] = i;
                Select(ids);
            }
        }

        private static bool Shift => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        private Vector2 cursor;
        private bool checkPointer;
        private int loggedWidth, loggedHeight;
        private FullScreenMode? loggedMode;

        private void RecordDisplay()
        {
            if (loggedMode == Screen.fullScreenMode && loggedWidth == Screen.width && loggedHeight == Screen.height) return;
            loggedMode = Screen.fullScreenMode;
            loggedWidth = Screen.width;
            loggedHeight = Screen.height;
            Debug.Log($"DISPLAY {loggedMode} {loggedWidth}x{loggedHeight}");
        }

        private Vector2 Mouse => new Vector2(cursor.x, Screen.height - cursor.y);

        private void Pointer()
        {
            bool held = Input.GetMouseButton(0);
            bool pressed = Input.GetMouseButtonDown(0);
            bool secondary = Input.GetMouseButtonDown(1);
            int role = pressed ? 1 : secondary ? 2 : Input.GetMouseButtonUp(0) ? 3 : 0;
            // Unity already supplies render pixels for the gameplay camera.
            // Only the opt-in test cursor moves independently of the OS mouse.
            cursor = checkPointer ? WindowPointer.Read(role) : (Vector2)Input.mousePosition;
            if (checkPointer && role != 0)
                Debug.Log($"FIELD EVENT {role} local={cursor} poll={Input.mousePosition} frame={Time.frameCount} right={Input.GetMouseButtonDown(1)} surface={Screen.width}x{Screen.height} mode={Screen.fullScreenMode} rect={rig.Tactical.pixelRect}");
            bool ui = !InWindow(cursor) || hud.Hit(Mouse, pressed);
            Vector2 delta = Vector2.zero;
            float turn = 0;
            bool Pan(KeyCode key) => Input.GetKey(key) && !Input.GetKey(KeyCode.LeftCommand) && !Input.GetKey(KeyCode.LeftControl);
            if (Pan(KeyCode.W) || Pan(KeyCode.UpArrow)) delta.y++;
            if (Pan(KeyCode.S) || Pan(KeyCode.DownArrow)) delta.y--;
            if (Pan(KeyCode.A) || Pan(KeyCode.LeftArrow)) delta.x--;
            if (Pan(KeyCode.D) || Pan(KeyCode.RightArrow)) delta.x++;
            if (Pan(KeyCode.Q)) turn--;
            if (Pan(KeyCode.E)) turn++;
            delta *= Time.unscaledDeltaTime * .46f;
            if (!ui && Input.GetMouseButton(2))
                delta -= new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * .013f;
            if (!rig.Swapped)
                rig.Navigate(ui ? 0 : Input.mouseScrollDelta.y, delta, turn * Time.unscaledDeltaTime * 76);
            if (pressed && !ui && !rig.Swapped && !rig.Channel)
            {
                dragOrigin = Mouse;
                dragging = true;
            }
            if (dragging && !held)
            {
                dragging = false;
                if (checkPointer && pressed) cursor = WindowPointer.Read(3);
                if (checkPointer) Debug.Log($"BOX frame={Time.frameCount} start={dragOrigin} end={Mouse} " +
                    $"release={WindowPointer.ReleaseSerial} camera={rig.Tactical.transform.position:F3} " +
                    $"rotation={rig.Tactical.transform.eulerAngles:F3} shift={Shift}");
                if (!rig.Swapped && (!ui || Area.size.sqrMagnitude >= 49)) BoxSelect();
            }
            if (secondary) RightClick(cursor);
        }

        private bool RightClick(Vector2 point)
        {
            if (!InWindow(point) || rig.Swapped || rig.Channel || hud.Hit(new Vector2(point.x, Screen.height - point.y), false)) return false;
            int previous = drill.Sequence;
            if (Station.IntersectRay(rig.Tactical.ScreenPointToRay(point))) Shelter();
            else MoveTo(rig.Ground(point));
            return drill.Sequence != previous;
        }

        private static bool InWindow(Vector2 point) =>
            point.x >= 0 && point.y >= 0 && point.x < Screen.width && point.y < Screen.height;

        private Rect Area => Rect.MinMaxRect(Mathf.Min(dragOrigin.x, Mouse.x), Mathf.Min(dragOrigin.y, Mouse.y),
            Mathf.Max(dragOrigin.x, Mouse.x), Mathf.Max(dragOrigin.y, Mouse.y));

        private void BoxSelect()
        {
            Rect rect = Area;
            bool single = rect.size.sqrMagnitude < 49;
            int closest = -1;
            float best = 26 * 26;
            var groups = Shift ? new SortedSet<int>(selection) : new SortedSet<int>();
            for (int i = 0; i < drill.Units.Length; i++)
            {
                ref Walker w = ref drill.Units[i];
                if (!w.Alive || w.State == Phase.Garrisoned) continue;
                Vector3 p = rig.Tactical.WorldToScreenPoint(formation.Position(w, fraction, age) + Vector3.up * .55f);
                if (p.z < 0) continue;
                var xy = new Vector2(p.x, Screen.height - p.y);
                if (!single)
                {
                    if (rect.Contains(xy)) groups.Add(i / Drill.SquadSize);
                    continue;
                }
                float d = (Mouse - xy).sqrMagnitude;
                if (d >= best) continue;
                best = d;
                closest = i;
            }
            if (closest >= 0) Pick(closest / Drill.SquadSize, Shift, closest);
            else if (single && (Station.IntersectRay(rig.Tactical.ScreenPointToRay(cursor)) ||
                (rig.Ground(cursor) - Relay).sqrMagnitude <= 30)) Shelter();
            else
            {
                var values = new int[groups.Count];
                groups.CopyTo(values);
                if (checkPointer) Debug.Log($"BOX groups={string.Join(",", values)}");
                Select(values);
            }
        }

        partial void StartExercise();
        partial void BeforeInput();
        partial void BeforePresent();
        partial void AfterSimulation();
    }
}
