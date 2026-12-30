#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
#nullable enable
using System;
using System.Collections;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private const int LandscapeLensBytes = 1024;

        private static float landscapeReceiverProof;

        // Each structural treatment has one lifetime. The regional cut sequence
        // reuses that treatment only, with the same detail grant on each view.
        [Serializable] private sealed class LandscapeStudy
        {
            public int schema = 2, receiver = 0;
            public int[] turns = Array.Empty<int>();
            public string[] cuts = Array.Empty<string>();
            public string sky = "Day";
            public float[] heath = new float[4], grove = new float[4];
            public float succession = 0;
            public GroveChange[] groveAlternatives = Array.Empty<GroveChange>();
        }

        [Serializable] private sealed class GroveChange
        {
            public float[] grove = Array.Empty<float>();

            public Vector4 Checked()
            {
                if (grove == null || grove.Length != 4 || Array.Exists(grove, v => !(v >= -1 && v <= 1)))
                    throw new InvalidDataException("Invalid grove treatment.");
                return new Vector4(grove[0], grove[1], grove[2], grove[3]);
            }
        }

        private static LandscapeStudy ReadStudy(out string digest)
        {
            var source = Environment.GetEnvironmentVariable("CROSSING_WATCH_LANDSCAPE_STUDY");
            var expected = Environment.GetEnvironmentVariable("CROSSING_WATCH_STUDY_SHA256");
            digest = "";
            if (source == null && expected == null) return new LandscapeStudy();
            if (string.IsNullOrEmpty(source) || new FileInfo(source).Length > 1024)
                throw new InvalidDataException("Missing or oversized landscape study.");
            byte[] data = File.ReadAllBytes(source);
            digest = WatchDigest(data);
            var look = JsonUtility.FromJson<LandscapeStudy>(System.Text.Encoding.UTF8.GetString(data));
            if (digest != expected || look == null || look.schema != 2 || look.heath == null || look.grove == null ||
                look.heath.Length != 4 || look.grove.Length != 4 || !(look.succession >= -1 && look.succession <= 1) ||
                (look.sky != "Day" && look.sky != "Low" && look.sky != "Angled" && look.sky != "High" && look.sky != "Rain" && look.sky != "Overcast") ||
                (uint)look.receiver > 2 || Environment.GetEnvironmentVariable("CROSSING_WATCH_RIVER_QUEUE") != null)
                throw new InvalidDataException("Unsupported landscape study.");
            foreach (float sample in look.heath)
                if (!(sample >= -1 && sample <= 1)) throw new InvalidDataException("Invalid meadow value.");
            foreach (float sample in look.grove)
                if (!(sample >= -1 && sample <= 1)) throw new InvalidDataException("Invalid woodland value.");
            if (look.receiver != 0 && (look.sky != "Day" || look.succession != 0 ||
                Array.Exists(look.grove, value => value != 0) ||
                Array.Exists(look.heath, value => value != 0)))
                throw new InvalidDataException("Receiver proof must match daylight.");
            return look;
        }

        private static void ReportSceneAllocations()
        {
            void Count<T>(string label) where T: UnityEngine.Object
            {
                T[] values=Resources.FindObjectsOfTypeAll<T>();
                long bytes=0;
                foreach (var item in values)
                    if (item) bytes+=UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(item);
                Debug.Log($"PILOT RESOURCE category={label} live={values.Length} profilerBytes={bytes}");
            }
            Count<Mesh>("mesh");
            Count<Texture2D>("textures2d");
            Count<RenderTexture>("targets");
            Count<Material>("materials");
        }

        partial void PrepareLandscape(string landscape, RidgeMap board, RenderTexture texture,
            Action render, Func<int> rendered, ref IEnumerable? frames)
        {
            frames = LandscapeFrames(landscape, board, texture, render, rendered);
        }

        [Serializable] private sealed class LandscapeCamera
        {
            public int seed = -1;
            public string name = "", arc = "";
            public float[] pose = Array.Empty<float>();
            public float lift = 0;

            public (Vector3 focus, float range, float pitch, float yaw) Pose(RidgeMap board)
            {
                var centre = new Vector3(pose[0], pose[1], pose[2]);
                if (name == "command")
                {
                    // Carry X/Z and optics over. Re-anchor each shot on the SAME generated survey.
                    int x = RidgeLayout.OriginX + Mathf.RoundToInt(centre.x * 1000f);
                    int y = board.MainY - Mathf.RoundToInt(centre.z * 1000f);
                    if (Math.Abs(x - RidgeLayout.OriginX) > board.Margin || y < board.Top || y > board.Bottom ||
                        !(lift > 0 && lift < pose[3]))
                        throw new InvalidDataException("Command subject outside survey.");
                    centre.y = board.Grade(x, y) * .001f + lift;
                }
                return (centre, pose[3], pose[4], pose[5]);
            }
        }

        // Only this ordered pair of complete, previously surveyed UTF-8 camera
        // files is permitted between the command control and its exact return.
        internal sealed class LandscapeCuts
        {
            internal const int Count = 4;
            internal const string Origin = "a6166993b03224c7ed19ea82bcac71d00dd34f428845fe9cf0063d7c359b5aaf";
            private const string Heath = "9d92337e5092aacc4f36983b9ca86c1118c8bfa0208daf5e2208927fbb680348";
            private const string MapView = "809ec25739ae426ee02998ba374635dd3aa6d1555102d3c6962cd98c4756bc16";
            private readonly (Vector3 focus, float range, float pitch, float yaw)[] poses;
            internal static string Digest(int index) => index switch
            {
                0 or 3 => Origin, 1 => Heath, 2 => MapView, _ => throw new ArgumentOutOfRangeException(nameof(index))
            };
            internal static string Label(int index) => index switch
            {
                0 => "command", 1 => "tideland-heath", 2 => "full-overview",
                3 => "command-return", _ => throw new ArgumentOutOfRangeException(nameof(index))
            };
            internal (Vector3 focus, float range, float pitch, float yaw) Pose(int index) => poses[index];

            internal LandscapeCuts(RidgeMap board, string input, string[] files,
                (Vector3 focus, float range, float pitch, float yaw) first)
            {
                if (input != Origin || files.Length != 2 || !DuelView.AdmittedLandscape(board.Survey,905595137))
                    throw new InvalidDataException("Unmeasured regional camera sequence.");
                poses = new[] { first, Read(1), Read(2), first };

                (Vector3, float, float, float) Read(int index)
                {
                    string file = files[index-1];
                    if (file == null || WatchDigest(System.Text.Encoding.UTF8.GetBytes(file)) != Digest(index))
                        throw new InvalidDataException("Changed or unmeasured regional camera.");
                    var lens = JsonUtility.FromJson<LandscapeCamera>(file);
                    if (lens == null || lens.seed != 905595137 || lens.name != (index==2 ? "overview" : "command") || lens.pose.Length != 6)
                        throw new InvalidDataException("Unexpected regional lens.");
                    return lens.Pose(board);
                }
            }
        }

        [Serializable] private sealed class LandscapeArc
        {
            public LandscapeStill[] frames;
            public LandscapeArc(int count) { frames = new LandscapeStill[count]; }
        }

        [Serializable] private sealed class LandscapeStill
        {
            public string name = "", build = "", input = "", board = "", surveyStamp = "", sky = "", frameSha256 = "", pixelsSha256 = "";
            public int seed, version, width, height, mapWidth, mapHeight, tick, frame, submissions;
            public bool skyOnly, planar;
            public float pitch, yaw, distance, fov, sun;
            public Vector3 eye, centre;
            public Quaternion key;
            public string study = "", treatment = "";
            public int receiver, rainVertices;
            public Vector4 turns, region;
            public float cloud, bank, weatherEV;
            public float succession;
            public Vector4 heath, grove, climate;
        }

        private IEnumerable LandscapeFrames(string landscape, RidgeMap board, RenderTexture texture,
            Action render, Func<int> rendered)
        {
            var field = ridge ?? throw new InvalidOperationException("Missing terrain camera.");
            int seed = int.Parse(Setting("SEED"), CultureInfo.InvariantCulture);
            byte[] data;
            using (var reader = new BinaryReader(File.OpenRead(landscape)))
                data = reader.ReadBytes(LandscapeLensBytes + 1);
            if (data.Length == 0 || data.Length > LandscapeLensBytes)
                throw new InvalidDataException("Missing or oversized landscape lens.");
            var input = WatchDigest(data);
            var shot = JsonUtility.FromJson<LandscapeCamera>(System.Text.Encoding.UTF8.GetString(data));
            if (input != Setting("LANDSCAPE_SHA256") || watch != null || view != null || session != null ||
                shot == null || seed != shot.seed || shot.pose == null || shot.pose.Length != 6 ||
                Setting("RECORD") != "0" || Setting("DEFAULTS") != "1")
                throw new InvalidDataException("Need a new ordinary daylight landscape diagnostic.");
            var profile = Setting("COMPACT");
            if (profile != "0" && profile != "1")
                throw new InvalidDataException("Unknown landscape profile.");
            bool compact = profile == "1";
            bool cliff = input == RidgeField.CliffDigest;
            bool moving = RidgeField.VariableMirror(input) || input == RidgeField.ConfluenceDigest;
            if (shot.name != "command" && shot.name != "overview")
                throw new InvalidDataException("Need a checked landscape lens.");
            if (moving ? (seed != (cliff ? 615 : 905595137) || compact != cliff ||
                shot.name != (cliff ? "command" : "overview") ||
                shot.lift != (cliff ? RidgeField.CliffLift : 0) ||
                shot.arc != (cliff ? "cliff-return-37" : input == RidgeField.RevealDigest ? "reveal-east-37" : "confluence-37") ||
                !SystemInfo.supportsAsyncGPUReadback ||
                (Environment.GetEnvironmentVariable("CROSSING_READBACK") ?? "async") != "async")
                : !string.IsNullOrEmpty(shot.arc))
                throw new InvalidDataException("Motion requires the measured board and async receipts.");
            var p = shot.pose;
            var diagonal = Math.Sqrt((double)board.Width * board.Width + (double)board.Height * board.Height);
            for (int i = 0; i < 4; i++)
                if (!(Math.Abs(p[i]) <= diagonal))
                    throw new InvalidDataException("Landscape lens exceeds the survey extent.");
            if (!(p[3] > 0 && p[4] > 0 && p[4] < 90 && Mathf.Abs(p[5]) <= 360) ||
                (shot.name == "command" ? !(shot.lift > 0 && shot.lift < p[3]) : shot.lift != 0))
                throw new InvalidDataException("Invalid landscape pose.");
            var look = ReadStudy(out var studyDigest);
            var heath = new Vector4(look.heath[0],look.heath[1],look.heath[2],look.heath[3]);
            int heathID = Shader.PropertyToID("_RidgeHeathLook");
            int groveID = Shader.PropertyToID("_RidgeGroveStudy");
            var grove = new Vector4(look.grove[0],look.grove[1],look.grove[2],look.grove[3]);
            // One shared field. The four rotations assign forest, floor, bedrock
            // and water respectively. The empty input is the unstaged control.
            Vector4 turns = Vector4.zero;
            if (look.turns is { Length: > 0 } dial)
            {
                if (dial.Length != 4 || Array.Exists(dial, n => n < 1 || n > 3) ||
                    look.receiver != 0 || look.succession != 0 || look.groveAlternatives is { Length: > 0 } ||
                    !heath.Equals(Vector4.zero) || !grove.Equals(Vector4.zero))
                    throw new InvalidDataException("Regional studies need four unmixed rotations.");
                turns = new Vector4(dial[0], dial[1], dial[2], dial[3]);
            }
            int regionID = Shader.PropertyToID("_RidgeStudyField");
            int foldID = Shader.PropertyToID("_RidgeStudyFold");
            int turnsID = Shader.PropertyToID("_RidgeStudyTurns");
            Vector4[]? materials = null;
            if (look.groveAlternatives is { Length: > 0 } variants)
            {
                if (moving || variants.Length != 2 || variants[0] == null || variants[1] == null ||
                    look.sky != "Day" || look.succession != 0 || look.receiver != 0 ||
                    !grove.Equals(Vector4.zero) || !heath.Equals(Vector4.zero) ||
                    !SystemInfo.supportsAsyncGPUReadback ||
                    (Environment.GetEnvironmentVariable("CROSSING_READBACK") ?? "async") != "async")
                    throw new InvalidDataException("Need two static material alternatives on ordinary daylight.");
                Vector4 a = variants[0].Checked(), b = variants[1].Checked();
                if (a == grove || b == grove || a == b) throw new InvalidDataException("Repeated grove treatment.");
                materials = new[] { grove, a, b, grove };
            }
            if (!RidgeGrove.StudyRotation.Equals(Vector4.zero) ||
                !Shader.GetGlobalVector(regionID).Equals(Vector4.zero) ||
                !Shader.GetGlobalVector(turnsID).Equals(Vector4.zero) ||
                !Shader.GetGlobalVector(foldID).Equals(Vector4.zero) ||
                landscapeReceiverProof != 0 || Shader.GetGlobalFloat("_RidgeReceiverProof") != 0 ||
                !Shader.GetGlobalVector(heathID).Equals(Vector4.zero) ||
                !Shader.GetGlobalVector(groveID).Equals(Vector4.zero) || RidgeGrove.CrownSuccession != 0)
                throw new InvalidOperationException("Tracked study inputs already active.");
            var survey = DuelView.LandscapeOnly(board, seed, compact, look.sky);
            var first = shot.Pose(board);
            LandscapeCuts? cuts = null;
            if (look.cuts is { Length: > 0 } files)
            {
                if (moving || materials != null || look.sky != "Day" || turns.Equals(Vector4.zero) ||
                    !SystemInfo.supportsAsyncGPUReadback ||
                    (Environment.GetEnvironmentVariable("CROSSING_READBACK") ?? "async") != "async")
                    throw new InvalidDataException("Cuts require a single daylight rotation and async readback.");
                cuts = new LandscapeCuts(board, input, files, first);
            }
            string? subject = Environment.GetEnvironmentVariable("CROSSING_WATCH_LANDSCAPE_PLANT_SUBJECT");
            if (subject != null && subject != "1")
                throw new InvalidDataException("Invalid landscape subject flag.");
            field.ArmSkyCommand(input, board.Survey, materials != null, cuts, moving || cuts != null || subject == "1");
            var sky = RidgeTactics.Sky(RidgeTactics.Phase(survey.Config, survey.Tick));
            if (sky != (look.sky == "Rain" ? "Rain" : "Day") || !survey.IsPublished || !survey.IsAllSeatsObserver || survey.Units.Length != 0)
                throw new InvalidDataException("Unexpected terrain audience.");
            var centre = first.focus;
            var rotation = Quaternion.Euler(p[4], p[5], 0);
            var position = centre - rotation * Vector3.forward * p[3];
            var camera = field.CameraPath;
            var lens = field.Lens;
            string folder = Setting("OUTPUT");
            double deadline = Time.realtimeSinceStartupAsDouble + int.Parse(Setting("TIMEOUT"), CultureInfo.InvariantCulture);
#if CROSSING_COMMAND_LOCAL
            field.Valley.PlanCommand(lens,position,rotation);
#endif
            using var light = RidgeWeather.LandscapeLight(look.sky);
            view = survey;
            camera.DiagnosticPose = (centre, p[3], p[4], p[5]);
            int initial = rendered();
            File.WriteAllLines(Path.Combine(folder, "player.txt"), new[] {
                Application.unityVersion, Application.buildGUID, SystemInfo.deviceModel,
                SystemInfo.graphicsDeviceName, SystemInfo.graphicsDeviceVersion,
                QualitySettings.names[QualitySettings.GetQualityLevel()],
                $"graphics={SystemInfo.renderingThreadingMode} workers={Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount}",
                moving ? "Private Phase A camera motion on a fixed landscape. No match or timing result." :
                    "Private Phase A static landscape. No match or timing result."
            });
            DescribeDevice("start", texture);
            try
            {
                // Configure before building the landscape. Never replace a live
                // forest or reuse shadow and reflection data from another look.
                RidgeGrove.SetStudy(turns);
                Shader.SetGlobalVector(regionID, RidgeGrove.StudyField);
                Shader.SetGlobalVector(foldID, RidgeGrove.StudyFold);
                Shader.SetGlobalVector(turnsID, RidgeGrove.StudyRotation);
                RidgeGrove.CrownSuccession = look.succession;
                Shader.SetGlobalVector(heathID, heath);
                Shader.SetGlobalVector(groveID, grove);
                landscapeReceiverProof = look.receiver;
                // Bake the unchanged public ground alone. This is not a
                // camera presentation and must never count as a settled frame.
                yield return null;
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                    throw new TimeoutException("Landscape start exceeded the Watch timeout.");
                WatchPresent(false);
                field.Valley.RetireLandscapeBuilder(survey);
                GC.Collect();
                ValleyComposite.ProveGround();
                Debug.Log($"PILOT GROUND submitted frame={Time.frameCount} managed={GC.GetTotalMemory(false)}");
                while (!ValleyComposite.GroundReady)
                {
                    if (Time.realtimeSinceStartupAsDouble >= deadline)
                        throw new TimeoutException("Ground did not retire before the Watch timeout.");
                    yield return null;
                }
                if (rendered()!=initial || field.ProbeInFlight || field.ProbeRendered ||
                    watchViewer==null || watchViewer.Pending || !ReferenceEquals(view,survey) || lens.targetTexture!=texture)
                    throw new InvalidOperationException("Camera submitted during landscape preparation.");
                var window = watchViewer ?? throw new InvalidOperationException("Missing Watch owner.");
                int count = moving ? RidgeField.ConfluenceCount : cuts != null ? LandscapeCuts.Count : (materials?.Length ?? 1);
                var arc = count > 1 ? new LandscapeArc(count) : null;
                using var captures = new WatchReadbacks(folder);
                for (int i = 0; i < count; i++)
                {
                    // The preceding camera, mirror and readback have drained. Keep this lens and ground.
                    if (materials != null)
                    {
                        grove = materials[i];
                        Shader.SetGlobalVector(groveID, grove);
                    }
                    var pose = moving ? RidgeField.MotionPose(input, board.Survey, i) : cuts?.Pose(i) ?? first;
                    if (cuts != null && i > 0)
                    {
                        // The same audience and forest persist. Reset the two
                        // discontinuous lenses only after their last readback.
                        RidgeMetalHistory.Cut(lens);
                        RidgeMetalHistory.Cut(field.EffectMirror);
                    }
                    if (moving || cuts != null)
                    {
                        camera.DiagnosticPose = pose;
                        rotation = Quaternion.Euler(pose.pitch, pose.yaw, 0);
                        position = pose.focus - rotation * Vector3.forward * pose.range;
                    }
                    // Settle once at the initial pose. Retire the actual camera set and
                    // its readback before advancing the lens, even when the mirror drops out.
                    while (rendered() - initial < i + 2)
                    {
                        yield return null;
                        if (Time.realtimeSinceStartupAsDouble >= deadline)
                            throw new TimeoutException("Terrain did not settle before the Watch timeout.");
                        if (window.Pending || field.ProbeInFlight || field.ProbeRendered)
                            throw new InvalidOperationException("Unretired landscape work.");
                        int prior = rendered();
                        render();
                        bool reflected = field.EffectMirror.isActiveAndEnabled;
                        if (rendered() != prior + 1 || !ReferenceEquals(view, survey) || lens.targetTexture != texture ||
                            !field.SkyCommandActive || (moving && !reflected && RidgeField.MirrorRequired(input, i)) ||
                            !((camera.SurveyCentre - pose.focus).sqrMagnitude < .000001f &&
                              Mathf.Abs(camera.Distance - pose.range) < .001f &&
                              (lens.transform.position - position).sqrMagnitude < .000004f &&
                              Quaternion.Angle(lens.transform.rotation, rotation) < .1f))
                            throw new InvalidOperationException("Unexpected camera or terrain submission.");
                        while (window.Pending || field.ProbeInFlight)
                        {
                            if (Time.realtimeSinceStartupAsDouble >= deadline)
                                throw new TimeoutException("Unretired landscape submission.");
                            yield return null;
                        }
                        if (field.EffectMirror.isActiveAndEnabled != reflected)
                            throw new InvalidDataException("Landscape mirror changed during camera drain.");
                    }
                    var key = RenderSettings.sun;
                    if (rendered() - initial != i + 2 || !field.SkyCommandActive ||
                        !key || !key.isActiveAndEnabled || !(key.intensity > 0) || !RidgeOutput.Observed)
                        throw new InvalidDataException("Missing settled landscape, daylight or scene dimensions.");
                    if (i == 0) ReportSceneAllocations();
                    var result = new LandscapeStill {
                        name = moving ? "arc-" + i.ToString("D3", CultureInfo.InvariantCulture) :
                            materials != null ? "material-" + i.ToString(CultureInfo.InvariantCulture) :
                            cuts != null ? LandscapeCuts.Label(i) : shot.name,
                        build = Application.buildGUID, input = cuts != null ? LandscapeCuts.Digest(i) : input, board = board.Code,
                        surveyStamp = board.SurveyStamp.ToString("X16",CultureInfo.InvariantCulture),
                        seed = seed, version = RidgeMap.Version, tick = survey.Tick, frame = Time.frameCount,
                        mapWidth = board.Width, mapHeight = board.Height, width = texture.width, height = texture.height,
                        centre = camera.SurveyCentre, eye = lens.transform.position, distance = camera.Distance,
                        pitch = lens.transform.eulerAngles.x, yaw = lens.transform.eulerAngles.y, fov = lens.fieldOfView,
                        sky = sky, key = key.transform.rotation, sun = key.intensity, submissions = rendered() - initial,
                        study = studyDigest, treatment = look.sky, receiver = (int)landscapeReceiverProof,
                        climate = light.Validate(), rainVertices = light.RainVertices,
                        cloud = light.Cloud, bank = light.Bank, weatherEV = light.Exposure,
                        turns = Shader.GetGlobalVector(turnsID),
                        region = new Vector4(RidgeGrove.StudyAt(camera.SurveyCentre, 0),
                            RidgeGrove.StudyAt(camera.SurveyCentre, 1), RidgeGrove.StudyAt(camera.SurveyCentre, 2),
                            RidgeGrove.StudyAt(camera.SurveyCentre, 3)),
                        succession = RidgeGrove.CrownSuccession, heath = Shader.GetGlobalVector(heathID),
                        grove = Shader.GetGlobalVector(groveID),
                        skyOnly = field.SkyCommandActive, planar = field.EffectMirror.isActiveAndEnabled
                    };
                    if (!result.turns.Equals(turns) || !RidgeGrove.StudyRotation.Equals(turns) ||
                        !Shader.GetGlobalVector(regionID).Equals(RidgeGrove.StudyField) ||
                        !Shader.GetGlobalVector(foldID).Equals(RidgeGrove.StudyFold) ||
                        !result.heath.Equals(heath) || !result.grove.Equals(grove) || result.succession != look.succession ||
                        result.receiver != look.receiver || Shader.GetGlobalFloat("_RidgeReceiverProof") != 0)
                        throw new InvalidOperationException("Study did not apply or receiver proof escaped.");
                    captures.Capture(texture, cuts != null ? i + 1 : 1, result.name, result.frame, result, (bytes, rgb) =>
                    {
                        result.frameSha256 = WatchDigest(bytes);
                        result.pixelsSha256 = rgb;
                        File.WriteAllBytes(Path.Combine(folder, result.name + ".png"), bytes);
                    });
                    foreach (var wait in captures.Drain())
                    {
                        if (Time.realtimeSinceStartupAsDouble >= deadline)
                            throw new TimeoutException("Landscape readback exceeded the Watch timeout.");
                        yield return wait;
                    }
                    if (window.Pending || field.ProbeInFlight || !field.SkyCommandActive ||
                        field.EffectMirror.isActiveAndEnabled != result.planar ||
                        result.frameSha256.Length != 64 || result.pixelsSha256.Length != 64 ||
                        rendered() - initial != i + 2 || Time.realtimeSinceStartupAsDouble >= deadline)
                        throw new InvalidDataException("Incomplete landscape sample.");
                    if (arc != null) arc.frames[i] = result;
                    else File.WriteAllText(Path.Combine(folder, "landscape.json"), JsonUtility.ToJson(result, true));
                }
                if (arc != null) File.WriteAllText(Path.Combine(folder, "landscape.json"), JsonUtility.ToJson(arc, true));
                field.Valley.ConfirmLandscapeDrain();
                DescribeDevice("end", texture);
            }
            finally
            {
                landscapeReceiverProof = 0;
                Shader.SetGlobalVector(heathID, Vector4.zero);
                Shader.SetGlobalVector(groveID, Vector4.zero);
                RidgeGrove.SetStudy(default);
                Shader.SetGlobalVector(regionID, Vector4.zero);
                Shader.SetGlobalVector(foldID, Vector4.zero);
                Shader.SetGlobalVector(turnsID, Vector4.zero);
                RidgeGrove.CrownSuccession = 0;
                camera.DiagnosticPose = null;
                view = null;
            }
        }
    }
}
#endif
