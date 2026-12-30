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
        // Matching is by complete row. Watch reads these data rows before
        // admission too. A recognized pose still requires measured work limits.
        private const string StillSurvey = @"
68231 c4f93363ad0cff28d69aa30139666feab5c304969547702eb5b274fee8cf65ea
68231 7f861694005b653c39b2a5b91905ef7e3b7c9bc193e10fd1853cd2a689fb0dd2
68231 a3d4b17e20796fedd78789e541cbf81b4a9a8929ae30ff9bd8ebcf7e0a800432
68231 b1e9fff8eec174441683ffbb8e241770e7db0bd39e8ecebf74be661cf97ed195
68231 6ef56a44c30f2fdf35b88dc0ec9aadb48cb6607c701a1f64db8a8bdb8c6c0869
68231 a1b8c3e9a00a7a03735a8b998a7f8d4b6af0a2bab883400c65fc879048953ddb
68231 587e1a33330d4cfcc079b6f2566defa69a347942a36b16c1b50d194802ae69df
68231 eab51c4911886b438d754f3fc20ad0e0ff52285643e7312840b871f8325f3d99
68231 cfc56cd9e22cb6b9f5358f55228b303367124af3481f19e0d7f7aedae92b2af3
249806689 e9dbd0dab5bdcbc77acede3f41f62c73512537e550737aa7b65ef90fe86d3403
249806689 d78f184f3bc2159ece316880a978add7404ffe316f4f8940532216a566ae12a5
249806689 089091c00b324dab3b6ba10cc0f4dd391a5d11ba05b78e98b85005e5c0bb33ea
249806689 8b80f590e37c531978d9a472eb404ae78226281bbc2a81c14b0cce64b7d115ff
249806689 66563d4578af4941475f9a9e2d804e6d230a1ed10c69ee03225ecdd637051ed5
249806689 7caed4ffa3e1a45a00eda71c4bb1c703d319b1b13d5bb632f47ac9130b5e7c85
249806689 7bec5ece46c11f19d00c065fde3da2e28cfc72b83491aa1fc02856429e12a9a1
249806689 84910c9a3b837dbe99ea4253139556fac0be104fd4cbb68be78c6bb92bbe356d
249806689 c75212f4da730ed35d868425539d436ece04b38aa2e28b99a797469a785a2341
615 004e7d7061c014c029f13fe980f1c92b42098d3129f714a57fbaf1541241f3ee
615 854e9e785c987b2a56a1b25a4423645ff0a9500ebc8d2168e6fe0e1f1e771389
615 c67638fd9d4836f193e0a8923eeb4844d5983aeb70bc6fea6c81479eebaad9ce
615 b1e9000aed05029d37d915cb4472e6647352a22722796c70c188738b4114d22e
615 ab709e8bce3c2b20fd2c0deaa6cce215cf25ed24785e83496032750baf5dc9ce
615 22ca9d1bd68e9c97baa707dbdc7db8785af70e0d65983239162c94185c28c938
615 fdad1203a8cf409a59c385631ad1f7350775fb7e110f05325dac8ce1745472bd
615 65d3411af958303e5052c4b7bf08860061a9a7a24832fa32ed4187a083e813dc
615 52d189e0ca78bf0b2f5f870507f87ffc605c2f83f214cc10c365e26a19d3b671
615 02df03923b1e74d6024ed3cb7d5798c121a4043e6e6bf56d733b1fce1a8d0e21
905595137 a6166993b03224c7ed19ea82bcac71d00dd34f428845fe9cf0063d7c359b5aaf
905595137 5b1f2c9dca3703b93ee9c772cb721c0b1a6e12a09698631ece6c3cc006bd9ddf
905595137 2c1858174410540d128f206eeaac4845f3c6ac1503c265207c9452ea5d819124
905595137 bea77880689f7fa49a0cea2a4dc78fac51d62390e355340614ca9e6b723a5c44
905595137 55f1603f3794f9a8eb97bb5208d279e53fe406f5cba8961a62c340eb13a87da4
905595137 9d92337e5092aacc4f36983b9ca86c1118c8bfa0208daf5e2208927fbb680348
905595137 2151269391f4b3ab2adb321ecb20b4073444478780d6b3d1808c830ef65265a9
905595137 9a959b24192df1c4c5c39714c0f137b458314ff8a35a4fe447daaad8aade67ff
905595137 c8c6df46948545ffbf705ffa41d9960e5a6d6a13977efd90ec744d4e8abe31dc
905595137 408e716f84a9e300cd14cfeeb0b89d7c9e7b1b4ae51ce063ec1ab9e52b012c15
905595137 1ee14c4df66f810fb5c1b1f5fc48385a178549935830b97a17dc975382193a6e
905595137 3504025744b8a029c977d008727aa13b781cee5a3d76f48b8b5fe4401c9a0388
905595137 8e4e5fa527c5bb6c8e25ba054e9a68f113d224010746034c33bea019b458c42b
905595137 0830523eb826b8dfe2cfb8d123668d2e01d8216248670231649487f7aa8b825e
905595137 39d6c9b774bff963b94568464dd910e0cd884a4329c3ed50c55ed59561c91cf6
905595137 2ca54fb1028aa0c860446108b4d977a1747c7d632d2b6491b8cbfaecb7cfa450
905595137 3425fe5fe522f8671213cf2a50fd77dfa7121497a65f05bd4b6870b1f23226d1
905595137 8079b4081379da95b88bcf06f840ece4167699e53a8ac37c334bd30d8c05d1b2
905595137 b33b4f1a79cd94e31fb778132d5db2860e263970bde0617aa73a9c5a03e6fd91
905595137 df8c84aeb357bdf7d14e1f941347df86ca46f1de2f09d70784d3014e199d1c7b
905595137 51166c891117db20894289f6d48b880f8f6691f17cf02a8126f37dfc100fea9e
905595137 db5681bef878fc08158449f38f2d12ae81fb2d374747671b4cd76c48a87dbe56
905595137 7750f7b211ba8fecf5024b5e18c7eeaed4d3dc844ff33391276429af8d23adba
905595137 9d141293442a47e99b2698678346ed4a665e0a4872a7c1e74ea236f98c3c7f58
905595137 c701f5ddbb79f0211a8efa99235641efc624e033fc869fbf91da093b4b5d9a7a
905595137 fdb4d47e8311676606eb2faec4e3f0807c432ae12865313e1ae0828a5d6cfc92
905595137 29aa70cb9888576435df0b4972142fe50572e92d13da36de2cb76dec097d3a36
905595137 bd574263a6d6a772d10b710eaaa173c387a119c380affbbb403cd11f2728a596
905595137 f5f40e34e07b81bc6e246824ad6ac49148f064464f0b677f78a3db32045974ee
905595137 edc5021db637971b6039c22fc9ae26967d6e414dee1263bf511e9b59cb1afb4d
905595137 461724ff2d0a01ab931394193a62518ade67a9fada1c6f8bd53780c79c74355d
905595137 4abe8c9fa45d16478a0015bad53f5b45f34800d84f1510f53d7f0ed13269f2f0
905595137 861190c1b44beda2c6be76fe34807fe3017754e58d2605dfa81c44128279672a
905595137 a55417c25ee72eccb2d6900dddf7cc12f18887b9f44167245b1db2bdb2c55940
905595137 2bdc45d4a6a2f59c45be049c152dd793e7f9850f27995033096b197e19008e87
905595137 f15962f514a5f45100b9001ac8fad21f1e8a9899d5f63cfaa7701ea4775731cd
905595137 8883f02e4438418e0ced81c74c57a4e914d9cb559657d99e185dad80b685b2bc
905595137 0e91a2b90d70f313ea9d5e0be0ce53698c39b93c6d8ba70049d334f7c1fa640a
905595137 6f79c3046995471eb95cf427ce28bf81bf37bd7dc6f5005f4a275cc0e36f1c67
905595137 efed6eaca8a69041c6420524910e577e028b94f0468d81d07af569badf1010a8
905595137 efdd8abd2fa1efee09120b7171d96c3540a63f650795706d1cc414a15e2d4b58
905595137 129a93059ff41a7acc79accfc83ebe2c6caa567ab2b2e09ab07996a915c5d413
905595137 fad1fb6a96adead856cc7db57eb5f91c0286b873d1ce01998a2f125b302a88f7
905595137 809ec25739ae426ee02998ba374635dd3aa6d1555102d3c6962cd98c4756bc16
905595137 f586eb179a58507b605dc6b5f3ae2c688db2576a0e7aaf5bbac2d688aa027ee9
905595137 111e3bf7ecf27c2a8cff053ff8183ad6e7fb5904224b788fa9c4d85f0d960529
905595137 d5a56cca1c1480e803252f7e87fe993d15116bea79952d4a71a0dcd0c8228cf9
";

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
                    if (file == null || WatchDigest(System.Text.Encoding.UTF8.GetBytes(file)) != Digest(index) ||
                        !StillSurvey.Contains("\n905595137 " + Digest(index) + "\n", StringComparison.Ordinal))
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
            var data = File.ReadAllBytes(landscape);
            var input = WatchDigest(data);
            var shot = JsonUtility.FromJson<LandscapeCamera>(System.Text.Encoding.UTF8.GetString(data));
            if (input != Setting("LANDSCAPE_SHA256") || watch != null || view != null || session != null ||
                shot == null || seed != shot.seed || shot.pose == null || shot.pose.Length != 6 ||
                Setting("RECORD") != "0" || Setting("DEFAULTS") != "1")
                throw new InvalidDataException("Need a new ordinary daylight landscape diagnostic.");
            // Bind each public draw to its own surveyed board and exact camera files.
            bool compact = seed == 615 || seed == 249806689;
            // LandscapeOnly validates the code, draw and measured dimensions together.
            if (Setting("COMPACT") != (compact ? "1" : "0"))
                throw new InvalidDataException("Unqualified landscape draw or dimensions.");
            bool cliff = input == RidgeField.CliffDigest;
            bool moving = RidgeField.VariableMirror(input) || input == RidgeField.ConfluenceDigest;
            bool sweep = moving && seed == (cliff ? 615 : 905595137);
            if ((!sweep && !StillSurvey.Contains("\n" + seed.ToString(CultureInfo.InvariantCulture) + " " + input + "\n",
                StringComparison.Ordinal)) || (shot.name!="command" && shot.name!="overview"))
                throw new InvalidDataException("Need a checked static landscape view.");
            if (moving && (!sweep || compact != cliff || shot.name != (cliff ? "command" : "overview") ||
                shot.lift != (cliff ? RidgeField.CliffLift : 0) ||
                shot.arc != (cliff ? "cliff-return-37" : input == RidgeField.RevealDigest ? "reveal-east-37" : "confluence-37") ||
                !SystemInfo.supportsAsyncGPUReadback ||
                (Environment.GetEnvironmentVariable("CROSSING_READBACK") ?? "async") != "async"))
                throw new InvalidDataException("Motion requires the measured board and async receipts.");
            var p = shot.pose;
            foreach (float n in p)
                if (float.IsNaN(n) || float.IsInfinity(n)) throw new InvalidDataException("Non-finite lens.");
            if (!(p[3] > 0 && p[4] > 0 && p[4] < 90 && Mathf.Abs(p[5]) <= 360))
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
            var survey = DuelView.LandscapeOnly(board, seed, look.sky);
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
            field.ArmSkyCommand(input, board.Survey, materials != null, cuts);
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
