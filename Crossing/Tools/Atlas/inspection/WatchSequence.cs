// Installed by stage.py --watch in a disposable diagnostic project only.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgeIndustry
    {
        // The same live assembly as the game's ray selection. A remembered site has no root.
        internal Transform? StopRoot(Contact unit) =>
            buildings.TryGetValue(unit.Id, out var b) && unit.SameSighting(b.Observed)
                ? b.PickRoot : null;
    }

    internal sealed partial class RidgeSpecialistView
    {
        internal Transform? StopRoot(Contact unit) =>
            live.TryGetValue(unit.Id, out var item) && unit.SameSighting(item.Observed)
                ? item.Root : null;
    }

    internal sealed partial class RidgeFleetView
    {
        internal Transform? StopRoot(Contact unit) =>
            live.TryGetValue(unit.Id, out var item) && unit.SameSighting(item.Observed)
                ? item.Root : null;
    }

    internal sealed partial class RidgeEffects
    {
        internal long[] StopCues() => new long[] { serial, particles.Sum(p => p.particleCount),
            TraceCount, flashes.Count(l => l && l.enabled) };

        // A seek retires transient effects. An authorized damaged building
        // immediately emits one fresh plume. Attribute every such particle
        // to its displayed contact without masking any other live system.
        internal int[] StopPlumes(DuelView report)
        {
            var owners = new List<int>();
            var used = new HashSet<ParticleSystem>();
            foreach (var unit in report.Units)
            {
                if (level == 0 || !Smoking(unit)) continue;
                bool critical = CriticalSmoke(unit);
                var response = VentResponse(Finish(report, unit) == FinishKind.Ceramic, critical);
                int count = Quantity(response.Count);
                if (!smoke.TryGetValue(unit.Id, out var state) || !used.Add(state.Emitter) ||
                    state.Next != report.Tick + VentInterval(critical) ||
                    state.Emitter.particleCount != count || !particles.Contains(state.Emitter))
                    throw new InvalidDataException("Missing or stale damage plume " + unit.Id);
                for (int i = 0; i < count; ++i) owners.Add(unit.Id);
            }
            if (used.Count != smoke.Count) throw new InvalidDataException("Orphaned damage plume.");
            return owners.ToArray();
        }
    }

    internal sealed partial class DuelDesk
    {
        [Serializable] private sealed class StopPlan
        {
            public string sourceSha256 = "";
            public bool staged = false, paired = false, draws = false;
            public int seats = 0;
            public StopShot[] shots = Array.Empty<StopShot>();
            public StopGroup[] privacy = Array.Empty<StopGroup>();
        }
        [Serializable] private sealed class StopGroup
        {
            public string[] names = Array.Empty<string>();
        }
        [Serializable] private sealed class StopProgress
        {
            public int tick;
            public long applied;
            public string lastStep = "", pending = "", acknowledgement = "";
        }
        [Serializable] private sealed class StopShot
        {
            public string name = "", action = "", camera = "", isolate = "";
            public int tick = 0, applied = 0, pov = 0, actor = 0;
            public int lost = 0;
            public float[] navigate = Array.Empty<float>();
            public int owner = -1;
            public float[] pose = Array.Empty<float>();
            public bool inspect = false;
            public int generation = 0, socketY = 0;
            public bool hasSocket = false;
            public string component = "";
            public int[] mm = Array.Empty<int>();
        }
        [Serializable] private sealed class StopPart
        {
            public string path = "", mesh = "", group = "";
            public int tier = -1, draw = -1;
            public float[] world = Array.Empty<float>(), bounds = Array.Empty<float>();
            public string[] materials = Array.Empty<string>();
        }
        [Serializable] private sealed class StopRow
        {
            public string name = "", build = Application.buildGUID, unity = Application.unityVersion,
                gpu = SystemInfo.graphicsDeviceName, quality = QualitySettings.names[QualitySettings.GetQualityLevel()],
                plan = "", sourceSha256 = "", frameSha256 = "", pixelsSha256 = "", board = "", surveyStamp = "", rules = "",
                authority = "", packet = "", camera = "", sky = "", kind = "";
            public int tick, pov, actor, seat, x, y, heading;
            public long applied, first, last;
            public long serial, through;
            public int frame, readback, rendered, settled, focus, rate = Duel.Rate;
            public int picked, eyeHeightMm, canopyHeightMm;
            public string roof = "", eyeRoof = "";
            public Vector4 aperture;
            public bool audience, paused, held, paired;
            public int drawTargets, drawCallbacks;
            public int seats;
            public float distance, fov, near, far, seconds, sun, channel, environment;
            public Vector3 eye, centre, subject;
            public Quaternion rotation, key;
            public int[] contacts = Array.Empty<int>(), owners = Array.Empty<int>(),
                sight = Array.Empty<int>();
            public long[] events = Array.Empty<long>(), cue = Array.Empty<long>();
            public int[] plumes = Array.Empty<int>();
            public float[] projection = Array.Empty<float>(), worldToCamera = Array.Empty<float>();
            public ScaleStop? fit;
            public StopPart[] parts = Array.Empty<StopPart>();
        }

        private static T StopReader<T>(RidgeField field, string name) where T : class =>
            typeof(RidgeField).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(field) as T
            ?? throw new MissingMemberException("Missing diagnostic reader for RidgeField." + name);

        private static float[] StopMatrix(Matrix4x4 m) =>
            Enumerable.Range(0, 16).Select(i => m[i/4, i%4]).ToArray();

        // Observe only renderers submitted for the lens at its natural level. A draw does not
        // establish visibility. The host also compares the suppressed and restored image.
        private sealed class StopAssembly
        {
            private readonly Transform root;
            private readonly Renderer[] renderers;
            private readonly Dictionary<Renderer, AtlasDrawWitness> probes = new();
            private readonly Dictionary<Renderer, (string group, int tier)> tiers = new();
            private readonly Dictionary<Renderer, bool> saved = new();
            internal int Targets => probes.Count;
            internal StopAssembly(Transform root, Camera lens)
            {
                this.root = root;
                renderers = root.GetComponentsInChildren<Renderer>(true);
                foreach (var group in root.GetComponentsInChildren<LODGroup>(true))
                {
                    var levels = group.GetLODs();
                    for (int i = 0; i < levels.Length; i++)
                        foreach (var r in levels[i].renderers)
                            tiers.Add(r, (AtlasDrawWitness.PathOf(group.transform, root), i));
                }
                foreach (var r in renderers) probes.Add(r, AtlasDrawWitness.Arm(r, lens));
            }
            internal void Suppress(string path)
            {
                foreach (var r in renderers)
                {
                    if (path != "*" && !AtlasDrawWitness.PathOf(r.transform, root).Contains(path)) continue;
                    saved.Add(r, r.forceRenderingOff);
                    r.forceRenderingOff = true;
                }
                if (saved.Count == 0) throw new InvalidDataException("No matching component " + path);
            }
            internal void Restore()
            {
                foreach (var pair in saved) if (pair.Key) pair.Key.forceRenderingOff = pair.Value;
                saved.Clear();
            }
            internal StopPart[] Submitted() =>
                renderers.Where(r => r && probes[r].frame == Time.frameCount && !r.forceRenderingOff &&
                    r.enabled && r.gameObject.activeInHierarchy).Select(r =>
                {
                    var b = r.bounds;
                    var filter = r.GetComponent<MeshFilter>();
                    var mesh = r is SkinnedMeshRenderer skinned ? skinned.sharedMesh : filter ? filter.sharedMesh : null;
                    var part = new StopPart { path = AtlasDrawWitness.PathOf(r.transform, root),
                        mesh = mesh ? mesh.name : "", draw = probes[r].frame, world = StopMatrix(r.localToWorldMatrix),
                        bounds = new[] { b.min.x,b.min.y,b.min.z,b.max.x,b.max.y,b.max.z },
                        materials = r.sharedMaterials.Select(m => m ? m.name : "").ToArray() };
                    if (tiers.TryGetValue(r, out var active)) (part.group, part.tier) = active;
                    return part;
                }).ToArray();
        }

        partial void PrepareSequence(string source, RenderTexture target, Action submit,
                                     Func<int> rendered, ref IEnumerable? sequence)
        {
            sequence = ReplaySequence(source, target, submit, rendered);
        }

        // Optional read-only assertions in the same diagnostic build, one per settled shot.
        partial void ObserveStop(RidgeField field, DuelView report, string folder, string label, bool held, long applied);

        // Exercise the real lobby hit list without moving a desktop pointer
        // or entering the host. Keep this separate from timing observations.
        private void VerifyDevicePanel()
        {
            if (!Application.isBatchMode || view != null || session != null || watch != null || Scale<=0)
                throw new InvalidOperationException("Device check requires a fresh offscreen lobby.");
            var initial=localSettings.EffectiveRows();
            var rules=adminNext.Digest;
            void Paint()
            {
                ui.Begin(Vector2.zero);
                if (controlsOpen) DrawControls();
                else DrawAdmin(null);
            }
            void Press(float x,float y)
            {
                if (!ui.Hit(new Vector2(x,y)*Scale,true))
                    throw new InvalidOperationException("No Admin hit at "+x+","+y);
                Paint();
            }
            try
            {
                ui.LayoutOnly=true;
                ShowAdmin();
                Paint();
                float x=(ui.W-1344)*.5f,y=(ui.H-766)*.5f;
                Press(141,y+733);
                if (!localPanel) throw new InvalidOperationException("Device settings unavailable.");
                foreach (var f in RidgeLocalSettings.Fields)
                {
                    var row=LocalRow(x,y,f);
                    Press(row.x+148,row.center.y);
                    if (localField!=f || row.yMax>y+633 || row.xMax>ui.W)
                        throw new InvalidOperationException("Unreachable device setting "+f.Key);
                    int value=localSettings[f];
                    Press(x+458,y+666);
                    if (localSettings.IsLocked(f.Key))
                    {
                        if (localEntry!=null) throw new InvalidOperationException("Unlocked override "+f.Key);
                        continue;
                    }
                    if (localEntry==null) throw new InvalidOperationException("No entry for "+f.Key);
                    localEntry=(f.Max+1).ToString();
                    Paint();
                    Press(x+1200,y+666);
                    if (localSettings[f]!=value || localEntry==null)
                        throw new InvalidOperationException("Accepted invalid "+f.Key);
                    localEntry=(value==f.Max ? f.Min : f.Max).ToString();
                    Paint();
                    Press(x+1200,y+666);
                    if (localSettings[f]==value || localEntry!=null)
                        throw new InvalidOperationException("Edit failed for "+f.Key);
                    Press(x+760,y+666);
                    if (localSettings[f]!=value) throw new InvalidOperationException("Default failed for "+f.Key);
                }
                Press(x+1220,y+32);
                if (localPanel || !adminOpen || adminNext.Digest!=rules || localSettings.EffectiveRows()!=initial)
                    throw new InvalidOperationException("Device settings changed the match or another field.");
                // The Controls route never enters Admin, even in a fresh lobby.
                // Exercise real hit ordering without consulting display availability
                // or claiming that a requested mode reached the display.
                SetAdmin(false);
                ShowControls();
                Paint();
                var access=ControlsDeviceButton((ui.W-1100)*.5f,(ui.H-736)*.5f);
                Press(access.center.x,access.center.y);
                var hdr=RidgeLocalSettings.Hdr;
                if (adminOpen || !controlsOpen || !localPanel || localField!=hdr)
                    throw new InvalidOperationException("Controls could not enter Device settings independently.");
                var pacing=RidgeLocalSettings.Pacing;
                int target=localSettings[pacing];
                foreach (var f in new[]{hdr,RidgeLocalSettings.Quality,RidgeLocalSettings.DynamicResolution})
                {
                    var area=LocalRow(x,y,f);
                    int requested=localSettings[f];
                    for (int choice=f.Min;choice<=f.Max;choice++)
                    {
                        var button=OutputOption(area,f,choice);
                        Press(button.center.x,button.center.y);
                        if (localSettings[f]!=(localSettings.IsLocked(f.Key) ? requested : choice) ||
                            localSettings[pacing]!=target)
                            throw new InvalidOperationException("Preference or pacing changed incorrectly at "+f.Key);
                    }
                }
                var rowPacing=LocalRow(x,y,pacing);
                Press(rowPacing.x+148,rowPacing.center.y);
                int quality=localSettings[RidgeLocalSettings.Quality];
                Press(x+588,y+666);
                if (localField!=pacing || localSettings[pacing]!=(localSettings.IsLocked(pacing.Key) ?
                    target : pacing.Adjust(target,1)) || localSettings[RidgeLocalSettings.Quality]!=quality)
                    throw new InvalidOperationException("Frame pacing changed quality or lost a session lock.");
                Press(x+1220,y+666);
                if (!confirmLocalReset) throw new InvalidOperationException("Missing device reset confirmation.");
                Press(x+1220,y+666);
                Press(x+1220,y+32);
                if (adminOpen || !controlsOpen || localPanel || adminNext.Digest!=rules ||
                    localSettings.EffectiveRows()!=initial)
                    throw new InvalidOperationException("Device reset changed controls, host rules or a launch override.");
                Debug.Log("Controls verified HDR preference "+localSettings.HdrMode+" locked="+localSettings.IsLocked(hdr.Key));
                Debug.Log("Controls verified frame pacing, quality and dynamic resolution");
                Debug.Log("Device panel verified "+RidgeLocalSettings.Fields.Count+" fields");
            }
            finally
            {
                if (controlsOpen) ShowControls();
                ui.LayoutOnly=false;
                SetAdmin(false);
            }
        }

        // Use only InitAdmin's disposable Watch profile. Let the ordinary library
        // reject ineligible games, then replay the entry it actually published.
        private RecordedMatch OpenIssueReplay(string folder, byte[] data, StopPlan plan)
        {
            var home = Path.Combine(folder, "home");
            if (!Application.isBatchMode || plan.staged || plan.shots.Any(s => s.generation != 0) ||
                plan.shots[plan.shots.Length-1].pov < 0 || Scale <= 0 ||
                library == null || library.Folder != Path.Combine(home, "RidgeMatches") ||
                session != null || watch != null || playingEntry != null || issueDraft != null ||
                Directory.Exists(library.Folder) || Directory.Exists(Path.Combine(home, MatchLibrary.IssueFolder)))
                throw new InvalidOperationException("Issue check requires a fresh offscreen profile and a played seat replay.");
            var stored = library.Store("Watch issue check", RecordedMatch.Decode(data));
            var entry = library.List().Single();
            if (!entry.CanWatch || entry.Id != stored.Id)
                throw new InvalidDataException("Unavailable issue replay.");
            var recording = library.Read(entry.Id);
            playingEntry = entry;
            return recording;
        }

        private IEnumerable VerifyIssuePanel(RidgeWatch player, StopShot stop)
        {
            var report = view;
            if (watch != player || !IssueAvailable || report == null || report.IsAllSeatsObserver ||
                report.Units.Length == 0 || watchPov != stop.pov || player.Tick != stop.tick || player.Applied != stop.applied)
                throw new InvalidDataException("Issue check requires a settled, paused seat with a visible subject.");
            var fingerprint = player.StopFingerprint();
            void Paint()
            {
                ui.Begin(Vector2.zero);
                DrawTimeline(WatchLeft, ui.H-176);
            }
            void Press(float x, float y)
            {
                if (x < 0 || y < 0 || x >= ui.W || y >= ui.H || !ui.Hit(new Vector2(x,y)*Scale, true))
                    throw new InvalidOperationException("No replay hit at "+x+","+y);
            }
            void Open(bool test) => Press(WatchLeft+(test ? 987 : 846), ui.H-240);
            var ids = new string[2];
            var entry = playingEntry;
            var context = keys.Context;
            try
            {
                ui.LayoutOnly = true;
                Paint();
                float x = (ui.W-608)*.5f, y = (ui.H-358)*.5f;
                for (int i = 0; i < ids.Length; ++i)
                {
                    bool test = i == 1;
                    Open(test);
                    var draft = issueDraft;
                    if (draft == null || draft.Test != (test ? IssueTest.Position : IssueTest.None) ||
                        !draft.SamePosition(session, player, stop.pov, report))
                        throw new InvalidDataException("Wrong issue panel or replay position.");
                    draft.Edit(keys, test ? "Watch actor test" : "Watch issue capture");
                    Paint();
                    if (test)
                    {
                        int subject = stop.actor == 0 ? report.Units[0].Id : stop.actor;
                        int index = report.Units.FindIndex(u => u.Id == subject);
                        if (index < 0) throw new InvalidDataException("Hidden issue subject.");
                        for (int next = 0; next < index; ++next)
                        {
                            Press(x+96, y+177); // Next visible subject
                            Paint();
                        }
                        Press(x+170, y+222); // HP and place
                        if (draft.Test != IssueTest.Actor || draft.Subject != subject)
                            throw new InvalidDataException("Wrong issue subject.");
                        Paint();
                    }
                    Press(x+391, y+323); // Save private issue / test
                    var writing = draft.Writing ?? throw new InvalidOperationException("Issue export did not start.");
                    while (!writing.IsCompleted) yield return null;
                    var (saved, result) = writing.GetAwaiter().GetResult();
                    string prefix = "Saved privately in "+MatchLibrary.IssueFolder+"/";
                    if (!saved || !result.StartsWith(prefix, StringComparison.Ordinal) ||
                        !Guid.TryParseExact(result.Substring(prefix.Length), "N", out var id))
                        throw new InvalidDataException(result);
                    ids[i] = id.ToString("N");
                    Paint();
                    if (!draft.Shown) throw new InvalidDataException("Issue result did not reach its panel.");
                    Press(x+304, y+323); // Close
                    if (issueDraft != null || !IssueAvailable || watch != player || view != report ||
                        !draft.SamePosition(session, player, watchPov, view) || player.StopFingerprint() != fingerprint)
                        throw new InvalidDataException("Issue export changed playback.");
                    Paint();
                }
                // Invalidate the source after painting. Both cached callbacks
                // must recheck the entry before opening a draft.
                playingEntry = null;
                Open(false);
                Open(true);
                if (IssueAvailable || issueDraft != null)
                    throw new InvalidDataException("Issue check accepted a stale replay hit.");
                // DrawTimeline requires a library entry. A speed slider drag
                // leaves the timeline visible with both issue buttons disabled.
                playingEntry = entry;
                sliding = true;
                Paint();
                Open(false);
                Open(true);
                if (IssueAvailable || issueDraft != null || ids[0] == ids[1])
                    throw new InvalidDataException("Issue check accepted an unavailable or duplicate export.");
                sliding = false;
                if (!IssueAvailable || player.StopFingerprint() != fingerprint)
                    throw new InvalidDataException("Issue check did not recover the original replay.");
                Debug.Log($"Issue panel verified tick={player.Tick} applied={player.Applied} viewer={watchPov} "+
                          $"capture={ids[0]} test={ids[1]} refused=unavailable");
            }
            finally
            {
                playingEntry = entry;
                sliding = false;
                keys.Context = context;
                ui.LayoutOnly = false;
            }
        }

        // Resolve the entire request before the first switch. A late invalid
        // seat must not leave a partial set of private captures on disk.
        private static void CheckStopAudiences(RidgeWatch player, StopPlan plan)
        {
            if (plan.seats != 0 && (plan.seats != player.SeatCount || plan.paired != player.Paired))
                throw new InvalidDataException("Replay roster differs from the sequence.");
            var byName = new Dictionary<string, StopShot>(StringComparer.OrdinalIgnoreCase);
            var positions = new Dictionary<(int, int), HashSet<int>>();
            foreach (var shot in plan.shots)
            {
                if (!plan.draws && (shot.isolate.Length != 0 || shot.generation != 0))
                    throw new InvalidDataException("Isolation and scale sessions require draw witnesses.");
                if (!player.CanObserve(shot.pov) ||
                    shot.actor != 0 && (uint)shot.owner >= (uint)player.SeatCount)
                    throw new InvalidDataException("Unavailable viewpoint or subject owner.");
                byName.Add(shot.name, shot);
                var key = (shot.tick, shot.applied);
                if (!positions.TryGetValue(key, out var viewers)) positions.Add(key, viewers = new HashSet<int>());
                viewers.Add(shot.pov);
            }
            var approved = new HashSet<(int, int)>();
            foreach (var group in plan.privacy ?? Array.Empty<StopGroup>())
            {
                var shots = group.names.Select(name => byName[name]).ToArray();
                if (shots.Length < 2) throw new InvalidDataException("Incomplete privacy group.");
                var key = (shots[0].tick, shots[0].applied);
                if (shots.Any(s => (s.tick, s.applied) != key) || shots.Length != positions[key].Count ||
                    !positions[key].SetEquals(shots.Select(s => s.pov)) ||
                    shots.Count(s => s.pov != RidgeWatch.All) < 2)
                    throw new InvalidDataException("Privacy group does not cover the requested perspectives.");
                approved.Add(key);
            }
            foreach (var pair in positions)
                if (pair.Value.Count(pov => pov != RidgeWatch.All) >= 2 && !approved.Contains(pair.Key))
                    throw new InvalidDataException("Missing privacy group at a shared replay position.");
        }

        private IEnumerable ReplaySequence(string source, RenderTexture target, Action submit, Func<int> rendered)
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(),"-ridge-verify-device")>=0) VerifyDevicePanel();
            var folder = Setting("OUTPUT");
            string PathIn(string file) => Path.Combine(folder, file);
            // Capture what the running desk loaded, including locked launch
            // overrides. The request alone is not evidence of effective values.
            using (var stream = new FileStream(PathIn("local-effective.txt"), FileMode.CreateNew, FileAccess.Write))
            {
                var bytes = System.Text.Encoding.ASCII.GetBytes(localSettings.EffectiveRows());
                stream.Write(bytes, 0, bytes.Length);
            }
            var planBytes = File.ReadAllBytes(Setting("SEQUENCE"));
            var plan = JsonUtility.FromJson<StopPlan>(System.Text.Encoding.UTF8.GetString(planBytes));
            var planHash = WatchDigest(planBytes);
            var data = File.ReadAllBytes(source);
            if (plan.sourceSha256 != WatchDigest(data) || plan.shots.Length == 0)
                throw new InvalidDataException("Wrong recording or empty sequence.");
            RecordedMatch archive;
            bool issues = Array.IndexOf(Environment.GetCommandLineArgs(), "-ridge-verify-issue") >= 0;
            var player = issues ? new RidgeWatch(archive = OpenIssueReplay(folder, data, plan))
                : plan.staged ? RidgeWatch.OpenInspection(data, out archive)
                : new RidgeWatch(archive = RecordedMatch.Decode(data));
            CheckStopAudiences(player, plan);
            var field = ridge!;
            var camera = field.CameraPath;
            var lens = field.Lens;
            using var metal = Environment.GetEnvironmentVariable("CROSSING_METAL_ARM")==null
                ? null : new WatchMetal(lens,target,folder);
            var industry = StopReader<RidgeIndustry>(field, "industry");
            var effects = StopReader<RidgeEffects>(field, "effects");
            var session = plan.shots[0].generation == 0 ? null : new ScaleSession();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string pending = "verify", acknowledgement = "opened", lastStep = "";
            void Progress(StopRow? saved = null, string? action = null)
            {
                var state = new StopProgress { tick = saved?.tick ?? player.Tick, applied = saved?.applied ?? player.Applied,
                    lastStep = lastStep, pending = saved == null ? pending : "", acknowledgement = action ?? acknowledgement };
                using var trace = new StreamWriter(PathIn("progress.jsonl"), true);
                trace.WriteLine(JsonUtility.ToJson(state));
            }
            Progress();
            archive.Verify();
            Time.captureFramerate = Duel.Rate;
            yield return null;
            watch = player;
            SwitchReport(plan.shots[0].pov);
            WatchPresent(false);
            yield return null;
            acknowledgement = "verified";
            using var rows = new StreamWriter(PathIn("frames.jsonl")) { AutoFlush = true };
            using var captures = new WatchReadbacks(folder);
            int generation = 0;
            foreach (var shot in plan.shots)
            {
                pending = shot.action + "-" + shot.name;
                Progress();
                // Steps emit from the settled lens. A hold must keep that lens
                // through the pre-shot update too. An intermediate wall-time
                // dolly can select a different walker LOD for the next view.
                if (shot.action != "step" && shot.action != "hold") camera.DiagnosticPose = null;
                bool follow = shot.camera == "follow", lost = shot.camera == "lost";
                int previousFocus = camera.FocusId;
                if ((follow || lost) && (shot.pov < 0 || session != null || plan.draws || shot.inspect ||
                    camera.DiagnosticPose.HasValue || metal != null))
                    throw new InvalidDataException("Follow requires an ordinary seat image.");
                if (shot.action == "seek" || shot.action == "switch" || shot.generation != 0)
                {
                    foreach (var wait in captures.Drain()) yield return wait;
                    generation++;
                }
                switch (shot.action)
                {
                    case "seek":
                        SwitchReport(shot.pov);
                        ReplaySeek(shot.tick, shot.applied);
                        break;
                    case "step": StepReplay(); break;
                    case "switch": SwitchReport(shot.pov); break;
                    case "hold": break;
                    default: throw new InvalidDataException("Incorrect stop operation.");
                }
                if (watch != player || view == null || !player.PlaybackPaused || player.Tick != shot.tick ||
                    player.Applied != shot.applied || view.Tick != shot.tick || watchPov != shot.pov ||
                    view.IsAllSeatsObserver != (shot.pov == RidgeWatch.All) || shot.pov >= 0 && view.Seat != shot.pov)
                    throw new InvalidDataException("Unexpected replay position or perspective " + pending);
                var report = view;
                var actor = shot.actor == 0 ? null : report.Units.SingleOrDefault(u =>
                    u.Id == shot.actor && u.Seat == shot.owner && u.Health > 0);
                if (shot.actor != 0 && actor == null)
                    throw new InvalidDataException("Subject unavailable in the selected report.");
                acknowledgement = pending;
                pending = "settle-" + shot.name;
                Progress();
                // A continuous absolute pose needs no subject lookup. Present it
                // once before collecting roots. A second presentation before
                // Render would replace the previous walker pose in this frame.
                bool direct = (shot.action is "step" or "hold") && shot.camera == "pose" &&
                    camera.DiagnosticPose.HasValue && session == null;
                if (!direct)
                {
                    WatchPresent(false);
                    yield return null;
                }
                camera.DiagnosticPose = null;
                session?.Begin(shot, player, field, report, industry, actor);
                if (!direct && !follow && !lost) camera.Start(report, shot.camera == "overview");
                if (follow)
                {
                    // Use only the selected seat's contact. The replay never
                    // gains command authority. Reuse the desk's Follow decision
                    // and the pending request consumed by ordinary presentation.
                    if (actor == null || !RidgeStats.Mobile(actor.Kind) || RidgeStats.Marine(actor.Kind))
                        throw new InvalidDataException("Follow needs a reported ground unit.");
                    var group = new RidgeSeatOverview(report).SelectedRows(new HashSet<int>{actor.Id},new List<int>());
                    int id = FollowTarget(report,report,group,actor);
                    if (id != actor.Id) throw new InvalidDataException("Not a controllable Follow target.");
                    if (shot.action is "seek" or "switch")
                    {
                        camera.SurveyFocus(actor.X,actor.Y,direct:true);
                        field.Focus(id);
                    }
                    else
                    {
                        if (previousFocus != id || camera.FocusId != id)
                            throw new InvalidDataException("Lost or rebound Follow.");
                        camera.Tilt(shot.navigate[1]);
                        camera.Orbit(shot.navigate[2]);
                        camera.Zoom(shot.navigate[0],lens.pixelRect.center);
                    }
                }
                else if (lost)
                {
                    // The preceding step really had a visible subject. A seek
                    // or a reset here would conceal a stale camera tether.
                    if (shot.action != "step" || previousFocus <= 0 || previousFocus != shot.lost ||
                        actor != null || report.ReportedContact(previousFocus) != null || camera.FocusId != 0)
                        throw new InvalidDataException("Expected immediate loss of the tracked contact.");
                    field.Focus(previousFocus); // challenge a late, stale request
                }
                else if (shot.camera == "pose" || shot.camera == "subject")
                {
                    var p = shot.pose;
                    var centre = shot.camera == "subject" ? field.Member(actor!) : Vector3.zero;
                    camera.DiagnosticPose = (centre + new Vector3(p[0],p[1],p[2]), p[3],p[4],p[5]);
                }
                else if (shot.camera == "focus") camera.Focus(shot.actor);
                else if (shot.camera != "home" && shot.camera != "overview")
                    throw new InvalidDataException("Unknown camera.");
                if (direct) WatchPresent(true);
                var root = actor == null ? null :
                    RidgeFleetView.Afloat(actor.Kind) ? StopReader<RidgeFleetView>(field, "fleet").StopRoot(actor) :
                    RidgeDesigns.Added(actor.Kind) ? StopReader<RidgeSpecialistView>(field, "specialists").StopRoot(actor) :
                    industry.StopRoot(actor);
                // A named contact is an identity and pose check. Never attach
                // renderer callbacks to a normal sequence, even for one stop.
                var assembly = root == null || !plan.draws ? null : new StopAssembly(root, lens);
                if (shot.isolate.Length > 0 && assembly == null)
                    throw new InvalidDataException("No live assembly for isolation " + shot.name);

                int submitted = 0, draw = -1, stable = 0;
                void Render()
                {
                    int prior = rendered();
                    metal?.Prepare(shot,report,submitted);
                    submit();
                    metal?.Finish(shot);
                    if (rendered() != prior + 1 || lens.targetTexture != target || !lens.enabled)
                        throw new InvalidDataException("Missing or repeated camera completion " + pending);
                    submitted++;
                    draw = Time.frameCount;
                }
                int expectedTime = BitConverter.SingleToInt32Bits(shot.tick / (float)Duel.Rate);
                for (int i = 0; ; i++)
                {
                    var prior = lens.worldToCameraMatrix;
                    var projection = lens.projectionMatrix;
                    if (!direct || i != 0) WatchPresent(true);
                    Render();
                    stable = BitConverter.SingleToInt32Bits(field.UnitTime) == expectedTime &&
                        prior == lens.worldToCameraMatrix && projection == lens.projectionMatrix ? stable + 1 : 0;
                    if (stable >= 2 && submitted >= 3 && !field.SurveyPending) break;
                    if (i >= 180) throw new TimeoutException($"Stop {pending} at {player.Tick}/{player.Applied}, " +
                        $"clock {field.UnitTime:R}, stable {stable}, acknowledged {acknowledgement}.");
                    yield return null;
                }
                void Capture(string label)
                {
                    if(field.SurveyPending) throw new InvalidDataException("Unfinished public survey at "+label);
                    if (label.Length == 0 || label.Length > 160 || !names.Add(label) ||
                        !label.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'))
                        throw new InvalidDataException("Unsafe or duplicate stop name.");
                    if (watch != player || view != report || player.Tick != shot.tick ||
                        player.Applied != shot.applied || watchPov != shot.pov || draw != Time.frameCount)
                        throw new InvalidDataException("Stale presentation " + label);
                    var light = RenderSettings.sun;
                    var row = new StopRow {
                        name = label, plan = planHash, sourceSha256 = plan.sourceSha256,
                        authority = player.StopFingerprint(),
                        packet = report.IsAllSeatsObserver ? "" : PacketHash(report),
                        board = report.Layout.Code,
                        surveyStamp = report.Layout.SurveyStamp.ToString("X16", System.Globalization.CultureInfo.InvariantCulture),
                        rules = report.Config.Digest, tick = player.Tick,
                        first = player.FirstAtTick, applied = player.Applied, last = player.LastAtTick,
                        pov = watchPov, audience = report.IsAllSeatsObserver, held = player.PlaybackPaused, paused = report.Paused,
                        seats = player.SeatCount, paired = player.Paired,
                        through = report.EffectsThrough, serial = report.EventSerial, cue = effects.StopCues(),
                        plumes = shot.action is "seek" or "switch" ? effects.StopPlumes(report) : Array.Empty<int>(),
                        events = report.Events.Select(e => e.Serial).ToArray(),
                        contacts = report.Units.Select(u => u.Id).ToArray(),
                        owners = report.Units.Select(u => u.Seat).ToArray(),
                        sight = report.Units.Select(u => report.IsAllSeatsObserver ? -1 : field.SurveyState(report, u.X, u.Y)).ToArray(),
                        frame = draw, readback = Time.frameCount, rendered = submitted, settled = stable,
                        seconds = field.UnitTime, camera = shot.camera, focus = camera.FocusId,
                        distance = camera.Distance, eye = lens.transform.position, rotation = lens.transform.rotation,
                        centre = lens.transform.position + lens.transform.forward * camera.Distance,
                        near = lens.nearClipPlane, far = lens.farClipPlane, fov = lens.fieldOfView,
                        projection = StopMatrix(lens.projectionMatrix), worldToCamera = StopMatrix(lens.worldToCameraMatrix),
                        sky = RidgeTactics.Sky(RidgeTactics.Phase(report.Config, report.Tick)),
                        key = light.transform.rotation, sun = light.enabled ? light.intensity : 0,
                        channel = Shader.GetGlobalFloat("_AtlasChannel"),
                        environment = Shader.GetGlobalFloat("_AtlasEnvironment"),
                        fit = session?.Capture(field, report, actor!),
                        drawTargets = plan.draws ? assembly?.Targets ?? 0 : -1,
                        drawCallbacks = AtlasDrawWitness.Installations,
                        parts = assembly?.Submitted() ?? Array.Empty<StopPart>()
                    };
                    if (actor != null)
                    {
                        row.actor = actor.Id;
                        row.kind = actor.Kind.ToString();
                        row.seat = actor.Seat;
                        row.x = actor.X;
                        row.y = actor.Y;
                        row.heading = actor.Heading;
                        row.subject = field.Member(actor);
                    }
                    if (follow || lost)
                    {
                        if (field.InputReport(report) != report || camera.DiagnosticPose.HasValue)
                            throw new InvalidDataException("Missing submitted Follow report.");
                        row.picked = RidgeSelection.Pick(field,report,lens.pixelRect.center);
                        row.aperture = StopReader<ViewRig>(field,"rig").PlantAperture;
                        if (lost)
                        {
                            if (row.focus != 0 || row.picked == shot.lost || row.aperture.w > 0)
                                throw new InvalidDataException("Lost subject retained tracking, pick or foliage window.");
                        }
                        else
                        {
                            var map = report.Layout;
                            int x = RidgeLayout.OriginX + Mathf.RoundToInt(row.eye.x*1000);
                            int y = map.MainY - Mathf.RoundToInt(row.eye.z*1000);
                            row.eyeHeightMm = Mathf.RoundToInt(1000*row.eye.y) - map.SupportGrade(x,y);
                            row.canopyHeightMm = map.CanopyHeight;
                            row.roof = map.Overhead(row.x,row.y).ToString();
                            row.eyeRoof = map.Overhead(x,y).ToString();
                        }
                    }
                    string action = acknowledgement;
                    captures.Capture(target, generation, label, draw, row, (image, raw) =>
                    {
                        row.frameSha256 = WatchDigest(image);
                        row.pixelsSha256 = raw;
                        using (var output = File.Open(PathIn(label+".png"), FileMode.CreateNew))
                            output.Write(image, 0, image.Length);
                        rows.WriteLine(JsonUtility.ToJson(row));
                        lastStep = label;
                        Progress(row, action);
                    });
                    pending = "";
                }
                Capture(shot.name);
                ObserveStop(field, report, folder, shot.name, player.PlaybackPaused, player.Applied);
                if (Environment.GetEnvironmentVariable("CROSSING_METAL_WALKERS")=="passes")
                {
                    if (plan.shots.Length!=1 || plan.draws || shot.inspect || shot.isolate.Length!=0 ||
                        session!=null || metal!=null || issues)
                        throw new InvalidDataException("Walker passes require one ordinary replay shot.");
                    foreach (var wait in captures.Drain()) yield return wait;
                    using var probe = new WalkerPasses(folder,shot.name,planHash);
                    var company=field.Company;
                    double deadline=Time.realtimeSinceStartupAsDouble+int.Parse(Setting("TIMEOUT"));
                    foreach (int omit in new[]{-1,0,-1,1,-1,2,-1,3,-1})
                    {
                        // Force the same gap in MotionHistory on every arm,
                        // even when the first stop drains synchronously.
                        // Keep the report held while waiting for every reader.
                        while (Time.frameCount<=draw+1 || company.Metal.Pending!=0)
                        {
                            if (Time.realtimeSinceStartupAsDouble>=deadline)
                                throw new TimeoutException("Outstanding walker pass readers.");
                            yield return null;
                        }
                        probe.Begin(omit,company.Metal);
                        company.WalkerPasses=probe;
                        try
                        {
                            WatchPresent(true);
                            if (watch!=player || view!=report || !player.PlaybackPaused ||
                                player.Tick!=shot.tick || player.Applied!=shot.applied || watchPov!=shot.pov ||
                                BitConverter.SingleToInt32Bits(field.UnitTime)!=expectedTime)
                                throw new InvalidDataException("Walker pass replay moved.");
                            Render();
                            probe.Capture();
                        }
                        finally { company.WalkerPasses=null; }
                        while (company.Metal.Pending!=0)
                        {
                            if (Time.realtimeSinceStartupAsDouble>=deadline)
                                throw new TimeoutException("Walker pass retirement missing.");
                            yield return null;
                        }
                        probe.Finish(company.Metal);
                    }
                }
                if (shot.isolate.Length != 0)
                {
                    try
                    {
                        pending = "suppress-" + shot.name;
                        Progress();
                        assembly!.Suppress(shot.isolate);
                        yield return null;
                        WatchPresent(true);
                        Render();
                        Capture(shot.name + "-absent");
                    }
                    finally { assembly!.Restore(); }
                    pending = "recover-" + shot.name;
                    Progress();
                    yield return null;
                    WatchPresent(true);
                    Render();
                    Capture(shot.name + "-restored");
                }
                if (session != null)
                {
                    foreach (var wait in captures.Drain()) yield return wait;
                    session.Probe(folder, planHash);
                }
                if (shot.inspect)
                {
                    pending = "inspect-" + shot.name;
                    Progress();
                    int before = names.Count;
                    var projection = lens.projectionMatrix;
                    float near = lens.nearClipPlane, far = lens.farClipPlane;
                    void Hold()
                    {
                        WatchPresent(true);
                        lens.nearClipPlane = near;
                        lens.farClipPlane = far;
                    }
                    try
                    {
                        foreach (var frame in AtlasInspection.Run(shot.name, lens, Hold, Render, () => {}, Capture, true))
                            yield return frame;
                        if (names.Count == before) throw new InvalidDataException("Missing inspection preset.");
                    }
                    finally
                    {
                        lens.nearClipPlane = near;
                        lens.farClipPlane = far;
                        lens.ResetProjectionMatrix();
                        if (lens.projectionMatrix != projection) throw new InvalidDataException("Projection did not restore.");
                    }
                }
                yield return null;
            }
            camera.DiagnosticPose = null;
            foreach (var wait in captures.Drain()) yield return wait;
            if (issues)
            {
                pending = "verify-issue";
                Progress();
                foreach (var wait in VerifyIssuePanel(player, plan.shots[plan.shots.Length-1])) yield return wait;
                pending = "";
            }
            acknowledgement = "completed";
            Progress();
        }
    }
}
