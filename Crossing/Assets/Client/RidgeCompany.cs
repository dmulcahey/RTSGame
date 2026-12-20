#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Crossing
{
    // The server supplies every walker. RidgeMotion samples terrain and
    // interpolates the poses used for both selection and rendering.
    internal sealed class RidgeCompany : IDisposable
    {
        // Either lead may be lost and its population slot filled by a walker.
        private const int Capacity = RidgeCapacity.Render.Walkers;
        // Stock swept XZ extents (.57, .97) give a .844 m turning radius
        // at this scale, leaving .112 m between envelopes at 1.8 m pitch.
        // Scale travel with the legs.
        internal const float Scale = .75f;
        internal const float AssistHysteresis = .85f;
        internal static bool Armoured(Hull kind, Side side) =>
            kind == Hull.Heavy || (kind == Hull.Patrol && side == Side.FarShore);
        private const int Hidden = -2, Shadow = -1;
        private sealed class Chassis
        {
            internal readonly Mesh[] Levels;
            internal readonly bool Heavy;
            internal readonly RidgeLod.Profile Policy;
            internal readonly Bounds Sweep;
            internal readonly int Articulated;

            internal Chassis(bool heavy, bool shore, string? dedicated = null)
            {
                string side = shore ? "FS" : "CU";
                Heavy = heavy;
                string key = dedicated ?? (heavy ? "Heavy" + side : WalkerFactory.RidgeKey(shore));
                Policy = RidgeLod.For(key);
                Levels = new Mesh[Policy.Count];
                // A motion class can span several geometry levels. Use the
                // cheapest articulated option for the small-viewport assist.
                Articulated = Array.FindLastIndex(Policy.motion, mode => mode == 1);
                for (int i = 0; i < Levels.Length; i++)
                {
                    var mesh = dedicated != null ? Resources.Load<Mesh>("Valley/Kits/" + key + "_LOD" + i)
                        : heavy ? Resources.Load<Mesh>("Valley/Kits/Heavy" + side + "_LOD" + i)
                        : WalkerFactory.Ridge(shore,i);
                    if (!mesh) throw new InvalidOperationException("Missing chassis " + key + "_LOD" + i);
                    Levels[i] = mesh;
                }
                // A conservative envelope stays stable through tier changes.
                var sweep = Levels[0].bounds;
                for (int i = 1; i < Levels.Length; i++) sweep.Encapsulate(Levels[i].bounds);
                Sweep = sweep;
            }
        }
        private readonly Chassis custodians = new(false,false), farShore = new(false,true);
        private readonly Chassis heavyCU = new(true,false), heavyFS = new(true,true);
        private readonly Chassis patrolCU = new(false,false,"PatrolCU");
        private readonly Chassis workerCU = new(false,false,"WorkerCU"), workerFS = new(false,true,"WorkerFS");

        private Chassis Body(bool heavy, Side side, Hull kind)
        {
            bool shore = side == Side.FarShore;
            if (heavy) return shore ? heavyFS : heavyCU;
            if (kind == Hull.Worker) return shore ? workerFS : workerCU;
            if (kind == Hull.Patrol && !shore) return patrolCU;
            return shore ? farShore : custodians;
        }
        private readonly Material cobalt = WalkerFactory.Paint(false);
        private readonly Material gold = WalkerFactory.Paint(true);
        private readonly Material ivory = WalkerFactory.HeavyPaint(false), basalt = WalkerFactory.HeavyPaint(true);
        private readonly View main = new View(), river = new View();
        private readonly Dictionary<Mesh,RidgeRampSupport.Pads> pads=new();
        private readonly List<(RidgeRampSupport? direct,RidgeRampSupport? reflection,Matrix4x4 inverse,bool deployed)> decks=new();
        private bool reflecting;

        // Main lens only. MirrorOnly and ShadowOnly are disjoint subsets of Culled.
        public int Close { get; private set; }
        public int Medium { get; private set; }
        public int Far { get; private set; }
        public int Culled { get; private set; }
        public int MirrorOnly { get; private set; }
        public int ShadowOnly { get; private set; }

        public RidgeCompany(ValleyScene valley)
        {
            if (valley == null) throw new ArgumentNullException(nameof(valley));
            cobalt.SetVector("_StripeTint", new Vector4(.045f, .19f, .62f, 0));
            RidgeCondition.Bind(cobalt,false,Side.Custodians);
            RidgeCondition.Bind(gold,false,Side.FarShore);
            RidgeCondition.Bind(ivory,true,Side.Custodians);
            RidgeCondition.Bind(basalt,true,Side.FarShore);
        }

        public void Begin(Camera lens, Camera mirror, float seconds, float poseDelta)
        {
            decks.Clear();
            Close = Medium = Far = Culled = MirrorOnly = ShadowOnly = 0;
            main.Begin(lens, true, seconds, poseDelta);
            reflecting = mirror.enabled;
            if (reflecting) river.Begin(mirror);
            else river.Clear();
        }

        public void Clear()
        {
            decks.Clear();
            Close = Medium = Far = Culled = MirrorOnly = ShadowOnly = 0;
            reflecting = false;
            main.Clear();
            river.Clear();
        }

        public void Add(int id, long sighting, Side faction, Vector3 position, Quaternion heading, float distance, float weight,
                        Vector4 deck, bool heavy, Vector4 plane=default, Vector4 flight=default, float loss=0,
                        Hull kind=Hull.Worker, bool worldScale=false,RidgeScaleSnapshot? snapshot=null)
        {
            var fit = RidgeWalkerFit.For(faction,kind,worldScale,snapshot);
            if (worldScale) heavy = Armoured(kind,faction);
            var pose = Matrix4x4.TRS(position,heading,fit.Body);
            // The fourth swing value tracks elapsed time on the CPU only.
            // Negative identifies a supplied tread ratio. Callers that
            // send the elapsed value retain a square tread.
            flight.w = -fit.Body.x / fit.Body.z;
            // Project the actual animated mesh bounds onto world axes, including
            // toe travel through a turn. One test per actor precedes batching.
            var body = Body(heavy,faction,kind);
            Bounds envelope = body.Sweep;
            Vector3 size = envelope.size;
            var bounds = new Bounds(pose.MultiplyPoint3x4(envelope.center), new Vector3(
                Mathf.Abs(pose.m00) * size.x + Mathf.Abs(pose.m01) * size.y + Mathf.Abs(pose.m02) * size.z,
                Mathf.Abs(pose.m10) * size.x + Mathf.Abs(pose.m11) * size.y + Mathf.Abs(pose.m12) * size.z,
                Mathf.Abs(pose.m20) * size.x + Mathf.Abs(pose.m21) * size.y + Mathf.Abs(pose.m22) * size.z));
            var walker = new Walker { Body = body, Deck = deck, Plane = plane, Flight = flight, Pose = pose,
                Serial = id - 1, Sighting = sighting, Stride = distance / fit.Stride, Motion = weight, Loss = loss };
            // Low armoured decks can fill more of the command view than a
            // taller walker. Use the short side of the swept footprint for
            // the limited detail slots, before yaw inflates the world AABB.
            float breadth = Mathf.Min(size.x * fit.Body.x, size.z * fit.Body.z);
            int direct = main.Submit(faction, bounds, walker, breadth);
            int reflected = reflecting ? river.Submit(faction, bounds, walker) : Hidden;
            switch (direct)
            {
                case 0: Close++; break;
                case 1: Medium++; break;
                case >= 2: Far++; break;
                default:
                    Culled++;
                    if (reflected >= 0) MirrorOnly++;
                    else if (direct == Shadow || reflected == Shadow) ShadowOnly++;
                    break;
            }
        }

        public void Draw()
        {
            int promoted = main.ResolveDetail();
            Close += promoted;
            Medium -= promoted;
            main.Draw(this);
            if (reflecting) river.Draw(this);
        }

        public void Dispose()
        {
            // The shared meshes belong to Resources. Only the paints are local.
            Object.Destroy(cobalt);
            Object.Destroy(gold);
            Object.Destroy(ivory);
            Object.Destroy(basalt);
        }

        // A heel may be on the plate while the actor is still on the land
        // roster. Resolve support after submitting both sets to each lens.
        internal void Ground(RidgeRampSupport.Deck deck,Matrix4x4 inverse,bool deployed) =>
            decks.Add((main.Receiver(deck),reflecting ? river.Receiver(deck) : null,inverse,deployed));

        private Vector4 Contact(in Walker walker,Mesh mesh,bool mirror)
        {
            foreach(var item in decks)
            {
                var surface=mirror ? item.reflection : item.direct;
                if(surface==null) continue;
                var local=item.inverse*walker.Pose;
                if(!surface.Near(local,item.deployed)) continue;
                if(!pads.TryGetValue(mesh,out var feet)) pads[mesh]=feet=new(mesh);
                return surface.Solve(feet,local,walker.Plane,walker.Flight,item.deployed);
            }
            return default;
        }

        private struct Walker
        {
            internal Matrix4x4 Pose;
            internal Chassis Body;
            internal int Serial, Next, Prior;
            internal long Sighting;
            internal Vector4 Deck, Plane, Flight;
            internal float Stride, Motion, Loss;
        }

        // FormationView's RenderMeshInstanced path with a separate visibility
        // list for each lens. The river has its own resolution and oblique clip.
        private sealed class View
        {
            // Keep the existing inspection mesh, material and gait. Bound the
            // additional precision hardware drawn across a dense command view.
            private const int ExtraDetail = 8;
            private readonly List<(float cost, int serial, int index, int x, int z, Side side)> detail = new(Capacity);
            private static readonly int Identity = Shader.PropertyToID("_UnitSerial");
            private static readonly int Stride = Shader.PropertyToID("_Stride");
            private static readonly int Plant = Shader.PropertyToID("_HeavyPlant");
            private static readonly int Swing = Shader.PropertyToID("_HeavySwing");
            private static readonly int Footing = Shader.PropertyToID("_RidgeSupport");
            private static readonly int DeckPose = Shader.PropertyToID("_RidgeDeckPose");
            private readonly Vector4[] deckPoses = new Vector4[RidgeCapacity.Render.DrawBatch];
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            private static readonly bool ProceduralControl =
                Environment.GetEnvironmentVariable("CROSSING_PROCEDURAL_WALKERS") == "1";
            private static bool reportedShared, reportedProcedural;
#endif
            private readonly Vector4[] supports = new Vector4[RidgeCapacity.Render.DrawBatch];
            private readonly Vector4[] contacts = new Vector4[RidgeCapacity.Render.DrawBatch], flights = new Vector4[RidgeCapacity.Render.DrawBatch];
            private static readonly int Motion = Shader.PropertyToID("_Motion");
            private readonly Plane[] planes = new Plane[6];
            private Dictionary<(int serial, Side side, Chassis body, long sighting),(int lod,int slot)>
                previous = new(Capacity), current = new(Capacity);
            private MotionHistory? history;
            private readonly Walker[] instances = new Walker[Capacity];
            private readonly Dictionary<(int x, int z, Side side, int lod, bool shadow, Chassis body), int> cells =
                new Dictionary<(int, int, Side, int, bool, Chassis), int>(Capacity);
            // A block retains its arrays across draws. Keep inspection and static
            // cells on the material's zero default, even after an articulated cell.
            private readonly MaterialPropertyBlock procedural = new(), posed = new();
            private readonly Matrix4x4[] poses = new Matrix4x4[RidgeCapacity.Render.DrawBatch];
            private readonly float[] serial = new float[RidgeCapacity.Render.DrawBatch], stride = new float[RidgeCapacity.Render.DrawBatch], motion = new float[RidgeCapacity.Render.DrawBatch];
            private readonly float[] losses = new float[RidgeCapacity.Render.DrawBatch];
            private Camera lens = null!;
            private Vector3 eye, forward;
            private float focalPixels, focalRelative, detailedHeight, articulatedHeight;
            private bool orthographic, mirror;
            private int count;

            internal void Clear()
            {
                cells.Clear();
                detail.Clear();
                count = 0;
                current.Clear();
                previous.Clear();
                history = null;
            }

            internal void Begin(Camera camera, bool primary = false, float seconds = 0, float poseDelta = 0)
            {
                cells.Clear();
                detail.Clear();
                count = 0;
                (previous,current) = (current,previous);
                current.Clear();
                if (lens != camera) previous.Clear();
                // The motion pass is opt-in. Reflected cells have an independent
                // camera and never contribute motion to the main temporal image.
                if (primary && (camera.depthTextureMode & DepthTextureMode.MotionVectors) != 0)
                    (history ??= new MotionHistory()).Begin(camera, seconds, poseDelta);
                else history = null;
                lens = camera;
                mirror = !primary;
                eye = camera.transform.position;
                forward = camera.transform.forward;
                orthographic = camera.orthographic;
                float focal = .5f * Mathf.Abs(camera.projectionMatrix.m11);
                focalPixels = focal * camera.pixelHeight;
                focalRelative = focal * QualitySettings.lodBias;
                // Use the same screen-height bias as the prefab LODGroups.
                // The reflected image and offscreen casters keep their former
                // cutoffs. Never demote an existing high-resolution inspection.
                float height = camera.pixelHeight / Mathf.Max(.01f, QualitySettings.lodBias);
                // At native desktop resolution even an inset jump to 65 m
                // can leave enough pixels to resolve the hardware.
                detailedHeight = primary ? Mathf.Clamp(.070f * height, 24, 48) : float.PositiveInfinity;
                articulatedHeight = primary ? Mathf.Max(8, .022f * height) : float.PositiveInfinity;
                GeometryUtility.CalculateFrustumPlanes(camera, planes);
            }

            internal RidgeRampSupport? Receiver(RidgeRampSupport.Deck deck) =>
                deck.For(eye,focalRelative,orthographic);

            internal int Submit(Side faction, Bounds bounds, Walker walker, float breadth = 0)
            {
                bool visible = GeometryUtility.TestPlanesAABB(planes, bounds);
                if (!visible)
                {
                    // Keep nearby offscreen casters only in the shadow pass.
                    // The 1.02 m crown projects ~2 m in the valley sun or up
                    // to 3.14 m along the deck under the 3.58 m work lights.
                    bounds.Expand(new Vector3(6.6f, 0, 6.6f));
                    if (!GeometryUtility.TestPlanesAABB(planes, bounds)) return Hidden;
                }

                Vector3 center = bounds.center;
                float depth = orthographic ? 1 : Mathf.Max(.01f, Vector3.Dot(forward, center - eye));
                float pixelsPerMetre = focalPixels / depth;
                var body = walker.Body;
                var profile = body.Policy;
                float projected = bounds.size.y * (profile.Pixels ? pixelsPerMetre : focalRelative / depth);
                // Hysteresis follows the unit's ID across cells, regardless of
                // submission order. Full rig for inspection, articulated hull
                // at command scale, cut-down silhouette only at tiny sizes.
                // Only the same sighting on the immediately preceding frame
                // can supply hysteresis. The shader keeps its stable gait ID.
                var identity = (walker.Serial,faction,body,walker.Sighting);
                if (!previous.TryGetValue(identity,out var last)) last = (-1,-1);
                int prior = last.lod;
                walker.Prior = last.slot;
                int lod = profile.Select(projected,prior,!visible,mirror);
                if (lod == profile.Count)
                {
                    current[identity] = (lod,-1);
                    return Hidden;
                }
                if (visible && !mirror && profile.Pixels && body.Articulated >= 0 && lod > body.Articulated &&
                    projected >= articulatedHeight * (prior >= 0 && prior <= body.Articulated ? AssistHysteresis : 1))
                    lod = body.Articulated;
                int x = Mathf.FloorToInt(center.x / 12), z = Mathf.FloorToInt(center.z / 12);
                int index = count++;
                instances[index] = walker;
                // The inspection budget upgrades only the immediate neighbour
                // of the finest level. A distant proxy never skips a tier.
                if (visible && !mirror && profile.Pixels && lod == 1 &&
                    Mathf.Max(bounds.size.y, breadth) * pixelsPerMetre >= detailedHeight * (prior == 0 ? AssistHysteresis : 1))
                {
                    // Prioritize the formation under the reticle. Break ties by
                    // stable ID and favour the last frame through small pans.
                    float cost = (center - eye - forward * depth).sqrMagnitude + .04f * depth * depth;
                    detail.Add((prior == 0 ? cost * .9f : cost, walker.Serial, index, x, z, faction));
                }
                else Group(index, x, z, faction, lod, !visible);
                return visible ? lod : Shadow;
            }

            internal int ResolveDetail()
            {
                if (detail.Count > ExtraDetail) detail.Sort();
                int promoted = Mathf.Min(ExtraDetail, detail.Count);
                for (int i = 0; i < detail.Count; i++)
                {
                    var item = detail[i];
                    Group(item.index, item.x, item.z, item.side, i < promoted ? 0 : 1, false);
                }
                detail.Clear();
                return promoted;
            }

            private void Group(int index, int x, int z, Side faction, int lod, bool shadow)
            {
                ref var walker = ref instances[index];
                current[(walker.Serial,faction,walker.Body,walker.Sighting)] = (lod,shadow || history == null ? -1 : index);
                history?.Invalidate(index);
                var cell = (x, z, faction, lod, shadow, walker.Body);
                walker.Next = cells.TryGetValue(cell, out int head) ? head : -1;
                cells[cell] = index;
            }

            internal void Draw(RidgeCompany company)
            {
                foreach (var pair in cells)
                {
                    var cell = pair.Key;
                    bool shore = cell.side == Side.FarShore;
                    var body = cell.body;
                    Mesh[] levels = body.Levels;
                    // Current assets cast in the same draw. Only split the
                    // shadow pass when the policy requests a cheaper mesh.
                    int caster = Math.Max(cell.lod,body.Policy.shadow);
                    // Unity derives a tight combined bound per occupied cell.
                    // Layer 8 also keeps the walkers out of the static deck probe.
                    Material paint = body.Heavy ? (shore ? company.basalt : company.ivory)
                        : (shore ? company.gold : company.cobalt);
                    var draw = new RenderParams(paint)
                    {
                        camera = lens, layer = 8,
                        shadowCastingMode = cell.shadow ? ShadowCastingMode.ShadowsOnly
                            : caster == cell.lod ? ShadowCastingMode.On : ShadowCastingMode.Off,
                        receiveShadows = true, lightProbeUsage = LightProbeUsage.Off
                    };
                    Batch(company,draw,levels[cell.lod],body.Policy.motion[cell.lod],pair.Value);
                    if (!cell.shadow && caster != cell.lod)
                    {
                        draw.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                        Batch(company,draw,levels[caster],body.Policy.motion[caster],pair.Value);
                    }
                }
            }

            private void Batch(RidgeCompany company,RenderParams draw,Mesh hull,int motionClass,int head)
            {
                // Class 2 has no articulated pads, regardless of tier index.
                bool articulated = motionClass != 2;
                bool support = articulated && company.decks.Count>0;
                bool shared = motionClass == 1;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                shared &= !ProceduralControl;
                int submitted = 0;
#endif
                draw.matProps = shared ? posed : procedural;
                var vectors = draw.shadowCastingMode == ShadowCastingMode.ShadowsOnly ? null : history;
                if (vectors != null)
                {
                    draw.motionVectorMode = MotionVectorGenerationMode.Object;
                    draw.matProps = shared ? vectors.Posed : vectors.Procedural;
                }
                int n = 0;
                for (int i = head; i >= 0; i = instances[i].Next)
                {
                    ref Walker walker = ref instances[i];
                    poses[n] = walker.Pose;
                    serial[n] = walker.Serial;
                    if (shared) deckPoses[n] = walker.Deck;
                    stride[n] = walker.Stride;
                    losses[n] = walker.Loss;
                    contacts[n] = walker.Plane;
                    flights[n] = walker.Flight;
                    supports[n] = support ? company.Contact(walker,hull,mirror) : default;
                    motion[n] = articulated ? walker.Motion : 0;
                    vectors?.Record(i,n,walker,hull,motion[n],supports[n],shared);
                    n++;
                    if (n == poses.Length)
                    {
                        Submit(draw,hull,n,vectors);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                        submitted += n;
#endif
                        n = 0;
                    }
                }
                if (n != 0) Submit(draw,hull,n,vectors);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                // A diagnostic inspection may suppress every member of a cell.
                // Only class 1 can exercise both paths. Report the block actually submitted.
                if (motionClass == 1 && submitted + n > 0)
                {
                    bool usedPose = draw.matProps == posed || draw.matProps == vectors?.Posed;
                    ref bool reported = ref (usedPose ? ref reportedShared : ref reportedProcedural);
                    if (!reported)
                    {
                        reported = true;
                        Debug.Log($"Ridge walker pose {(usedPose ? "shared" : "procedural")} class={motionClass} instances={submitted+n}");
                    }
                }
#endif
            }

            // A draw limit is independent of the authoritative roster.
            // The same path submits main, shadow and reflected cells.
            private void Submit(RenderParams draw, Mesh hull, int n, MotionHistory? vectors)
            {
                var properties = draw.matProps!;
                if (properties == posed || properties == vectors?.Posed) properties.SetVectorArray(DeckPose,deckPoses);
                properties.SetFloatArray(Identity, serial);
                properties.SetFloatArray(Stride, stride);
                properties.SetFloatArray(Motion, motion);
                properties.SetFloatArray(RidgeCondition.Amount,losses);
                properties.SetVectorArray(Plant,contacts);
                properties.SetVectorArray(Swing,flights);
                properties.SetVectorArray(Footing,supports);
                if (vectors != null) vectors.Draw(draw,hull,n);
                else Graphics.RenderMeshInstanced(draw, hull, 0, poses, n);
            }

            // Keep only the preceding main-lens draw, indexed by the same
            // sighting and chassis key as hysteresis. No lookup by draw order.
            private sealed class MotionHistory
            {
                private struct Frame
                {
                    internal Mesh? Hull;
                    internal Matrix4x4 Pose;
                    internal Vector4 Gait, Deck, Plant, Swing, Support;
                }
                // Field names are Unity's RenderMeshInstanced contract.
                private struct TransformPair
                {
                    public Matrix4x4 objectToWorld, prevObjectToWorld;
                }

                private const int Limit = RidgeCapacity.Render.DrawBatch;
                private static readonly int OldGait = Shader.PropertyToID("_RidgeOldGait");
                private static readonly int OldDeck = Shader.PropertyToID("_RidgeOldDeck");
                private static readonly int OldPlant = Shader.PropertyToID("_RidgeOldPlant");
                private static readonly int OldSwing = Shader.PropertyToID("_RidgeOldSwing");
                private static readonly int OldSupport = Shader.PropertyToID("_RidgeOldSupport");
                internal readonly MaterialPropertyBlock Posed = new(), Procedural = new();
                private readonly TransformPair[] transforms = new TransformPair[Limit];
                private readonly Vector4[] gait = new Vector4[Limit], deck = new Vector4[Limit],
                    plant = new Vector4[Limit], swing = new Vector4[Limit], support = new Vector4[Limit];
                private Frame[] before = new Frame[Capacity], now = new Frame[Capacity];
                private Matrix4x4 projection;
                private Vector2Int size;
                private int frame = -1;
                private float time;
                private bool continuous;

                internal void Begin(Camera camera, float seconds, float poseDelta)
                {
                    var pixels = new Vector2Int(camera.pixelWidth,camera.pixelHeight);
                    var matrix = camera.nonJitteredProjectionMatrix;
                    bool cut = camera.TryGetComponent<UniversalAdditionalCameraData>(out var data) && data.resetHistory;
                    continuous = !cut && frame >= 0 && frame + 1 == Time.frameCount && size == pixels &&
                        projection == matrix && seconds >= time && seconds - time <= poseDelta + 1f / Duel.Rate;
                    (before,now) = (now,before);
                    frame = Time.frameCount;
                    time = seconds;
                    projection = matrix;
                    size = pixels;
                }

                // A diagnostic omission or a shadow-only draw must not leave a
                // reusable entry from the previous use of this double buffer.
                internal void Invalidate(int index) => now[index].Hull = null;

                internal void Record(int index, int n, in Walker walker, Mesh hull, float weight, Vector4 pads, bool shared)
                {
                    now[index] = new Frame {
                        Hull = hull, Pose = walker.Pose, Gait = new Vector4(walker.Stride,weight,walker.Loss,time),
                        Deck = shared ? walker.Deck : default, Plant = walker.Plane, Swing = walker.Flight, Support = pads
                    };
                    bool valid = continuous && walker.Prior >= 0 && before[walker.Prior].Hull == hull;
                    // A negative display time forces zero screen velocity, even
                    // when the camera moved. Never upload a departed sighting.
                    var old = valid ? before[walker.Prior] : default;
                    transforms[n].objectToWorld = walker.Pose;
                    transforms[n].prevObjectToWorld = valid ? old.Pose : walker.Pose;
                    gait[n] = valid ? old.Gait : new Vector4(0,0,0,-1);
                    deck[n] = old.Deck;
                    plant[n] = old.Plant;
                    swing[n] = old.Swing;
                    support[n] = old.Support;
                }

                internal void Draw(RenderParams draw, Mesh hull, int n)
                {
                    var props = draw.matProps!;
                    props.SetVectorArray(OldGait,gait);
                    props.SetVectorArray(OldDeck,deck);
                    props.SetVectorArray(OldPlant,plant);
                    props.SetVectorArray(OldSwing,swing);
                    props.SetVectorArray(OldSupport,support);
                    Graphics.RenderMeshInstanced(draw,hull,0,transforms,n);
                }
            }
        }
    }
}
