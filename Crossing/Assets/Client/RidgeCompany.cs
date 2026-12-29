#nullable enable
using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // The server supplies every walker. RidgeMotion samples terrain and
    // interpolates the poses used for both selection and rendering.
    internal sealed partial class RidgeCompany : IDisposable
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
        // Each nonzero tag owns one mesh set and one material. FS patrols
        // and FS heavies use the same armoured chassis. Fittings stay separate.
        internal enum MeshFamily { None,WorkerCU,WorkerFS,WalkerCU,WalkerFS,PatrolCU,HeavyCU,HeavyFS,Count }
        internal static bool FreeWalker(in RidgeActorKey key) => key.Host==0 && key.Slot==0 &&
            key.Kind is Hull.Worker or Hull.Scout or Hull.Patrol or Hull.Heavy;

        internal sealed class Chassis
        {
            internal readonly Mesh[] Levels;
            internal readonly bool Heavy;
            internal readonly RidgeLod.Profile Policy;
            internal readonly Bounds Sweep;
            internal readonly int Articulated;
            internal readonly MeshFamily Family;
            internal readonly Side Faction;

            internal Chassis(bool heavy, bool shore, string? dedicated = null)
            {
                string side = shore ? "FS" : "CU";
                Heavy = heavy;
                string key = dedicated ?? (heavy ? "Heavy" + side : WalkerFactory.RidgeKey(shore));
                Faction = shore ? Side.FarShore : Side.Custodians;
                Family = key switch
                {
                    "WorkerCU" => MeshFamily.WorkerCU, "WorkerFS" => MeshFamily.WorkerFS,
                    "WalkerCU" => MeshFamily.WalkerCU, "WalkerFS" => MeshFamily.WalkerFS,
                    "PatrolCU" => MeshFamily.PatrolCU,
                    "HeavyCU" => MeshFamily.HeavyCU, "HeavyFS" => MeshFamily.HeavyFS,
                    _ => throw new ArgumentException("Unknown walker mesh family "+key)
                };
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

            // A mesh can serve several roles. Resolve the short side before
            // yaw inflates the world AABB and reuse only this exact design.
            private RidgeScaleSnapshot? design;
            private Hull role;
            private bool fitted;
            private (Vector3 Body,float Stride,float Tread,float Breadth) fit;
            internal (Vector3 Body,float Stride,float Tread,float Breadth) Fit(
                Hull kind,RidgeScaleSnapshot? snapshot)
            {
                if (!fitted || role!=kind || !ReferenceEquals(snapshot,design))
                {
                    var shape=RidgeWalkerFit.For(Faction,kind,snapshot);
                    var size=Sweep.size;
                    fit=(shape.Body,shape.Stride,-shape.Body.x/shape.Body.z,
                         Mathf.Min(size.x*shape.Body.x,size.z*shape.Body.z));
                    role=kind;
                    design=snapshot;
                    fitted=true;
                }
                return fit;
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
        private Material Paint(Chassis body,Side side) => body.Heavy
            ? (side==Side.FarShore ? basalt : ivory) : (side==Side.FarShore ? gold : cobalt);
        private readonly Material cobalt = WalkerFactory.Paint(false);
        private readonly Material gold = WalkerFactory.Paint(true);
        private readonly Material ivory = WalkerFactory.HeavyPaint(false), basalt = WalkerFactory.HeavyPaint(true);
        // Only the links and LOD decisions differ between lenses. The current
        // authorized transform, damage and socket pose have one owner.
        private NativeArray<Walker> poses;
        private ReadOnlySpan<Walker> instances => poses.AsReadOnlySpan();
        private readonly Continuity rows = new();
        private readonly View main, river;
        private readonly Dictionary<Mesh,RidgeRampSupport.Pads> pads=new();
        private readonly List<(RidgeRampSupport? direct,RidgeRampSupport? reflection,Matrix4x4 inverse,bool deployed)> decks=new();
        private bool reflecting, collecting, disposed;

        private readonly RidgeProjectionJobs projection;
        private RidgeRoles.TrayJobs? trays;
        internal int NextTraySlot => projection.Count;
        internal RidgeRoles.TrayJobs StageTrays(in RidgePresentationFrame sample,int length)
        {
            if (!collecting || retained || projection.Count!=0 || length>poses.Length ||
                sample.Sequence!=frame.Sequence || sample.Session!=frame.Session ||
                !ReferenceEquals(sample.Report,frame.Report))
                throw new InvalidOperationException("Worker trays require this company's fresh report.");
            bool verify=false;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            verify=audit!=null;
#endif
            return trays ??= new RidgeRoles.TrayJobs(this,poses.Length,verify);
        }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal static readonly bool DrawAuditEnabled =
            Environment.GetEnvironmentVariable("CROSSING_DRAW_AUDIT") == "1";
        private readonly DrawAudit? audit = DrawAuditEnabled ? new DrawAudit() : null;
        internal DrawDiagnostics Diagnostics => audit?.Data ?? default;
        internal (int Start,int Count) DirtyRange(int ordinal) => audit == null
            ? throw new ArgumentOutOfRangeException(nameof(ordinal)) : audit.Ranges[ordinal];

        // Managed arguments at the submission boundary. Unity receives n
        // transforms but the whole padded width of each property. Neither
        // number measures the bytes ultimately transferred by the driver.
        internal struct PassDiagnostics
        {
            internal int Calls, Instances, ShadowOnlyCalls, ShadowOnlyInstances, MotionInstances, PropertyRows;
            // CPU grouping only. A hit avoids one dictionary lookup.
            internal int CellLookups, CellHits;
            internal long TransformBytes, PropertyBytes;
            internal long SubmittedBytes => TransformBytes + PropertyBytes;

            internal void Submit(int n, int width, bool shadow, bool shared, bool vectors)
            {
                Calls++;
                Instances += n;
                PropertyRows += width;
                if (shadow) { ShadowOnlyCalls++; ShadowOnlyInstances += n; }
                if (vectors) MotionInstances += n;
                // One matrix (two for Object vectors), four scalar properties,
                // plant/swing/support, optional deck and five history vectors.
                const int vector = 4 * sizeof(float), matrix = 4 * vector;
                TransformBytes += (long)n * matrix * (vectors ? 2 : 1);
                PropertyBytes += (long)width * (4 * sizeof(float) +
                    (3 + (shared ? 1 : 0) + (vectors ? 5 : 0)) * vector);
            }
        }

        internal struct DrawDiagnostics
        {
            internal ulong Sequence, Session;
            internal int Rows, DirtyRows, DirtyRanges, RetiredRows;
            internal PassDiagnostics Direct, Mirror;
        }

        // Source slots precede per-lens compaction. A reorder dirties the
        // destination slots even when the actors keep motion history. Support,
        // LOD and previous matrices belong to the individual draws, so this
        // list must never be used to skip those draws or their property binds.
        private sealed class DrawAudit
        {
            internal DrawDiagnostics Data;
            internal readonly List<(int Start,int Count)> Ranges = new();

            internal void Begin(in RidgePresentationFrame sample)
            {
                Data = new DrawDiagnostics { Sequence = sample.Sequence, Session = sample.Session };
                Ranges.Clear();
            }

            internal void Add(int index, bool sameActor, in Walker old, in Walker current)
            {
                Data.Rows++;
                // Equals is component-exact. Unity's == uses an epsilon.
                if (sameActor && old.Pose.Equals(current.Pose) &&
                    old.Deck.Equals(current.Deck) && old.Plane.Equals(current.Plane) &&
                    old.Flight.Equals(current.Flight) && old.Stride == current.Stride &&
                    old.Motion == current.Motion && old.Loss == current.Loss) return;
                int last = Ranges.Count - 1;
                if (last >= 0 && Ranges[last].Start + Ranges[last].Count == index)
                    Ranges[last] = (Ranges[last].Start,Ranges[last].Count + 1);
                else Ranges.Add((index,1));
                Data.DirtyRows++;
                Data.DirtyRanges = Ranges.Count;
            }
        }
#endif

#if UNITY_EDITOR
        // EditMode observes the real command after binding and before handing
        // it to Unity. The observer reads borrowed arrays synchronously.
        private readonly Action<RenderParams,Mesh,int>? inspect;
        internal int InspectionFrame { get; set; }
        internal Action? BeforeMirrorSchedule { set => projection.BeforeMirrorSchedule = value; }
        internal int ReusedPoses => projection.ReusedPoses;
        internal (int Before,int Now) MotionStorage => main.MotionStorage;
        internal Bounds WorldSweep(int index) => projection.WorldBounds(index);
        internal Vector4 PresentedDeck(int index) => instances[index].Deck;
        internal RidgeCompany(Action<RenderParams,Mesh,int> inspect,bool auditRows=true) : this()
        {
            this.inspect = inspect ?? throw new ArgumentNullException(nameof(inspect));
            audit = auditRows ? new DrawAudit() : null;
        }
#endif
        private int DisplayFrame =>
#if UNITY_EDITOR
            inspect != null ? InspectionFrame :
#endif
            Time.frameCount;

        // Main lens only. MirrorOnly and ShadowOnly are disjoint subsets of Culled.
        public int Close { get; private set; }
        public int Medium { get; private set; }
        public int Far { get; private set; }
        public int Culled { get; private set; }
        public int MirrorOnly { get; private set; }
        public int ShadowOnly { get; private set; }

        public RidgeCompany(ValleyScene valley) : this()
        {
            if (valley == null) throw new ArgumentNullException(nameof(valley));
        }

        private RidgeCompany()
        {
            main = new View(this);
            river = new View(this);
            cobalt.SetVector("_StripeTint", new Vector4(.045f, .19f, .62f, 0));
            RidgeCondition.Bind(cobalt,false,Side.Custodians);
            RidgeCondition.Bind(gold,false,Side.FarShore);
            RidgeCondition.Bind(ivory,true,Side.Custodians);
            RidgeCondition.Bind(basalt,true,Side.FarShore);
            poses=new NativeArray<Walker>(Capacity,Allocator.Persistent);
            try { projection = new RidgeProjectionJobs(poses.Length); }
            catch { poses.Dispose(); throw; }
        }

        private bool repeatedReport;
        private bool mayRetain,retained;
        private RidgePresentationFrame frame;

        // A retained command stream still needs a fresh lens classification.
        // The projection may also include authorized riders appended by the fleet.
        internal bool Completed(in RidgePresentationFrame sample,int expected)
            => !collecting && !disposed && sample.Sequence!=0 && sample.Sequence==frame.Sequence &&
               sample.Session==frame.Session && ReferenceEquals(sample.Report,frame.Report) &&
               expected>=0 && projection.Count>=expected && Close+Medium+Far+Culled==projection.Count;

        // The primary lens's completed projection drives both submission
        // paths. A shadow, reflection or retained LOD is not a color hit.
        internal bool PrimaryColor(in RidgePresentationFrame sample,int index,in RidgeActorKey actor)
        {
            if(collecting || !ReferenceEquals(sample.Report,frame.Report) || sample.Sequence!=frame.Sequence ||
                sample.Session!=frame.Session || (uint)index>=projection.Count || !rows.Current[index].Actor.Equals(actor))
                return false;
            var pass=projection.Read(sample,index,actor,false).Pass;
            return pass is RidgeProjectionJobs.Pass.Color or RidgeProjectionJobs.Pass.Inspection;
        }

        public void Begin(Camera lens, Camera mirror, in RidgePresentationFrame sample)
        {
            if (disposed) throw new ObjectDisposedException(nameof(RidgeCompany));
            if(sample.Report==null) throw new InvalidOperationException("Missing authorized sample.");
            if(frame.Report!=null && (sample.Session<frame.Session ||
                sample.Session==frame.Session && sample.Sequence<=frame.Sequence))
                throw new InvalidOperationException("Stale company presentation.");
            if(collecting || !sample.Follows(frame)) Clear();
            // An adjacent presentation of the very same authorized report.
            // The continuity gate above clears frame on a cut or viewer change.
            repeatedReport=ReferenceEquals(frame.Report,sample.Report);
            mayRetain = repeatedReport && sample.Report.IsPublished && sample.Delta==0 &&
                sample.Seconds==frame.Seconds && decks.Count==0;
            retained = false;
            frame=sample;
            collecting = true;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            audit?.Begin(sample);
#endif
            decks.Clear();
            Close = Medium = Far = Culled = MirrorOnly = ShadowOnly = 0;
            rows.Begin();
            main.Begin(lens, true);
            reflecting = mirror.enabled;
            if (reflecting) river.Begin(mirror);
            else river.Clear();
            projection.Begin(sample,lens,reflecting ? mirror : null);
        }

        // Keep the exact sweep, transform, authorized identity and socket pose.
        // Reset all feedback that belongs to this particular camera submission.
        internal bool TryRetain(int count)
        {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if (MetalMode=="reference") return false;
#endif
            if (!mayRetain || !collecting || retained || count<=0 || projection.Count!=0 ||
                decks.Count!=0 || !rows.Retain(count)) return false;

            var held=poses.AsSpan();
            for(int i=0;i<count;i++)
            {
                ref var row=ref rows.Current[i];
                projection.Retain(i,row);
                held[i].Prior=row.Motion;
                row.Direct=row.Mirror=row.Motion=-1;
            }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if (audit!=null) audit.Data.Rows=count;
#endif
            retained=true;
            return true;
        }

        public void Clear()
        {
            trays?.Clear();
            frame=default;
            mayRetain=retained=false;
            // A failed preparation may have written beyond the last committed
            // prefix. Drop scratch blocks on abandonment, never on a normal cut.
            if (collecting) { main.Abandon(); river.Abandon(); }
            collecting = false;
            projection.Clear();
            metal?.Clear();
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            audit?.Begin(default);
#endif
            decks.Clear();
            Close = Medium = Far = Culled = MirrorOnly = ShadowOnly = 0;
            reflecting = false;
            rows.Clear();
            main.Clear();
            river.Clear();
        }

        public void Add(in RidgeActorKey actor, Vector3 position, Quaternion heading, float distance, float weight,
                        Vector4 deck, Vector4 plane=default, Vector4 flight=default, float loss=0,
                        RidgeScaleSnapshot? snapshot=null,RidgeMotion.Interval interpolation=default) =>
            AddBody(actor,Body(Armoured(actor.Kind,actor.Faction),actor.Faction,actor.Kind),position,heading,
                distance,weight,deck,plane,flight,loss,snapshot,interpolation);

#if UNITY_EDITOR
        // A mismatched chassis must invalidate retained Metal inputs for the
        // same actor and pose. Leave this fault injection out of the player.
        internal void AddIncompatibleBody(in RidgeActorKey actor,Vector3 position,Quaternion heading) =>
            AddBody(actor,Body(!Armoured(actor.Kind,actor.Faction),actor.Faction,actor.Kind),position,heading,
                0,0,default,default,default,0,null,default);
#endif

        private void AddBody(in RidgeActorKey actor,Chassis body,Vector3 position,Quaternion heading,
            float distance,float weight,Vector4 deck,Vector4 plane,Vector4 flight,float loss,
            RidgeScaleSnapshot? snapshot,RidgeMotion.Interval interpolation)
        {
            if (!collecting) throw new InvalidOperationException("No active company sample.");
            int id=actor.Id;
            var fit=body.Fit(actor.Kind,snapshot);
            int index = rows.Add(actor,body,out var last);
            ref var slot=ref poses.AsSpan()[index];
            // Only the rigid transform and its envelope can survive a new
            // report. Preserve exact Unity TRS semantics, even for tiny moves.
            bool same=rows.KeptSlot && slot.Pose.m03==position.x && slot.Pose.m23==position.z &&
                slot.Pose.m13==position.y && slot.Heading.Equals(heading) && slot.Scale.Equals(fit.Body);
            var pose = same ? slot.Pose : Matrix4x4.TRS(position,heading,fit.Body);
            // The fourth swing value tracks elapsed time on the CPU only.
            // Negative identifies a supplied tread ratio. Callers that
            // send the elapsed value retain a square tread.
            flight.w = fit.Tread;
            var current = new Walker { Heading=heading, Scale=fit.Body, Deck = deck, Plane = plane, Flight = flight, Pose = pose,
                Serial = id - 1, Prior = last.Motion, Interpolation = interpolation,
                Stride = distance / fit.Stride, Motion = weight, Loss = loss };
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            audit?.Add(index,rows.KeptSlot,slot,current);
#endif
            slot = current;
            projection.AddPose(index,same,fit.Breadth,rows.Current[index],last);
        }

        private void Submit(int index)
        {
            ref readonly var actor = ref rows.Current[index].Actor;
            int direct = main.Submit(actor.Faction,index,projection.Read(frame,index,actor,false));
            int reflected = reflecting ? river.Submit(actor.Faction,index,projection.Read(frame,index,actor,true)) : Hidden;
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
            if (!collecting) throw new InvalidOperationException("No active company sample.");
            try
            {
                // Body sweeps and Metal eligibility use transforms and
                // grants only. Join both before publishing the deck prefix.
                trays?.Schedule();
                projection.Schedule(poses);
                // Eligibility reads authorized poses while both jobs read
                // sweeps. The inspection budget remains one ordered reduction
                // across all bodies, including the indirect draws.
                PrepareMetal();
                projection.Complete();
                main.ReserveMotion(projection.Count);
                trays?.Publish(poses,rows.Current,projection.Count);
                GroupViews();
                if (metal != null && metal.Active && !metal.Submit(this))
                {
                    // No indirect command was issued. Rebuild both lists from
                    // the same sealed decisions without advancing history.
                    metal.End();
                    main.ResetGroups();
                    river.ResetGroups();
                    Close = Medium = Far = Culled = MirrorOnly = ShadowOnly = 0;
                    GroupViews();
                }
                main.Draw();
                if (reflecting) river.Draw();
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (audit != null) audit.Data.RetiredRows = rows.RetiredRows;
#endif
                collecting = false;
            }
            catch
            {
                // Scheduling, enrollment and submission belong to the same
                // sample. A failure must retire every reader before retry.
                Clear();
                throw;
            }
            finally { if (metal != null && metal.Active) metal.End(); }
        }

        private void GroupViews()
        {
            // The common fully visible view needs no CPU cell chains. Use
            // this frame’s completed camera decisions, including any LOD
            // change. Inspection, shadow-only or mixed batches take the full path.
            if (metal!=null && metal.Active && metal.AllSelected &&
                projection.ColorLevels(rows.Current,out int close,out int medium))
            {
                Close=close;
                Medium=medium;
                Far=projection.Count-close-medium;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                metal.ColorBatch();
#endif
                return;
            }
            for (int i = 0; i < projection.Count; ++i) Submit(i);
            int promoted = main.ResolveDetail();
            Close += promoted;
            Medium -= promoted;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Clear();
            metal?.Dispose();
            trays?.Dispose();
            projection.Dispose();
            poses.Dispose();
            // The shared meshes belong to Resources. Only the paints are local.
            static void Release(Material paint)
            {
#if UNITY_EDITOR
                if (!Application.isPlaying) { Object.DestroyImmediate(paint); return; }
#endif
                Object.Destroy(paint);
            }
            Release(cobalt);
            Release(gold);
            Release(ivory);
            Release(basalt);
        }

        // A heel may be on the plate while the actor is still on the land
        // roster. Resolve support after submitting both sets to each lens.
        internal void Ground(RidgeRampSupport.Deck deck,Matrix4x4 inverse,bool deployed)
        {
            if (!collecting) throw new InvalidOperationException("No active company sample.");
            decks.Add((main.Receiver(deck),reflecting ? river.Receiver(deck) : null,inverse,deployed));
        }

        internal bool EligibleForMetal(int index)
        {
            if (!collecting || (uint)index >= (uint)projection.Count)
                throw new ArgumentOutOfRangeException(nameof(index));
            ref readonly var actor = ref rows.Current[index].Actor;
            if (!FreeWalker(actor)) return false;
            // Report membership, including visible opponents, is the grant.
            // Private owner-only fields never enter the shared draw payload.
            if (frame.Report.ReportedContact(actor.Id) is not { Health: >0 } contact ||
                !actor.Equals(new RidgeActorKey(frame.Report,contact)))
                throw new InvalidOperationException("Walker outside this authorized presentation sample.");
            var body=rows.Current[index].Body;
            if (!body.Policy.Pixels || body !=
                Body(Armoured(actor.Kind,actor.Faction),actor.Faction,actor.Kind)) return false;
            // A worker just outside the ship roster can still have a heel
            // on its ramp. Keep the per-lens, per-mesh support solver for it.
            foreach (var item in decks)
            {
                var local = item.inverse * instances[index].Pose;
                if (item.direct?.Near(local,item.deployed) == true ||
                    item.reflection?.Near(local,item.deployed) == true) return false;
            }
            return true;
        }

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

        // Casualties compact a roster in order. Walk the prior rows once,
        // indexing only IDs skipped on the way to a surviving actor. A
        // reorder can still find any skipped row for both camera histories.
        internal sealed class Continuity
        {
            internal struct Row
            {
                internal int Direct, Mirror, Motion;
                internal RidgeActorKey Actor;
                internal Chassis Body;
            }

            private Row[] previous = new Row[Capacity];
            internal Row[] Current = new Row[Capacity];
            private readonly Dictionary<int,int> moved = new(Capacity);
            private int count, priorCount, cursor;

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            internal int RetiredRows => Math.Max(0,priorCount - count);
            internal int IndexedRows => moved.Count;
#endif
            internal bool SameSlot(int index) => index < priorCount &&
                previous[index].Actor.Equals(Current[index].Actor);
            internal bool KeptSlot { get; private set; }

            internal void Clear()
            {
                count = priorCount = cursor = 0;
                moved.Clear();
            }

            internal void Begin()
            {
                (previous,Current) = (Current,previous);
                priorCount = count;
                count = cursor = 0;
                moved.Clear();
            }

            internal bool Retain(int length)
            {
                if(count!=0 || priorCount!=length) return false;
                Array.Copy(previous,Current,length);
                count=cursor=length;
                return true;
            }

            private int FindPrior(int id)
            {
                if(cursor<priorCount && previous[cursor].Actor.Id==id) return cursor++;
                if(moved.Count!=0 && moved.TryGetValue(id,out int earlier)) return earlier;
                while(cursor<priorCount)
                {
                    int index=cursor++;
                    int skipped=previous[index].Actor.Id;
                    if(skipped==id) return index;
                    moved.Add(skipped,index);
                }
                return priorCount;
            }

            internal int Add(in RidgeActorKey actor, Chassis body, out Row last)
            {
                int index = count;
                if (index == Capacity) throw new InvalidOperationException("Company exceeds the authorized roster.");
                int slot = FindPrior(actor.Id);
                ref var row = ref Current[index];
                row = new Row { Actor = actor, Body = body,
                    Direct = -1, Mirror = -1, Motion = -1 };
                count++;
                bool same=slot<priorCount && previous[slot].Body==body && previous[slot].Actor.Equals(actor);
                KeptSlot=same && slot==index;
                last = same ? previous[slot] : row;
                return index;
            }
        }

        internal struct Walker
        {
            internal Matrix4x4 Pose;
            internal RidgeMotion.Interval Interpolation;
            internal Quaternion Heading;
            internal Vector3 Scale;
            internal int Serial, Prior;
            internal Vector4 Deck, Plane, Flight;
            internal float Stride, Motion, Loss;
        }

        private const int Limit = RidgeCapacity.Render.DrawBatch;

        // Unity retains the first length assigned to each property array.
        // Reuse a separate block per width. Round the last width down to the
        // supported draw limit if a scale profile isn't a power of two.
        internal static int PropertyRows(int count)
        {
            if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
            return count >= Limit ? Limit : Math.Min(Limit,Mathf.NextPowerOfTwo(count));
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
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            internal static readonly bool ProceduralControl =
                Environment.GetEnvironmentVariable("CROSSING_PROCEDURAL_WALKERS") == "1";
            private static bool reportedShared, reportedProcedural;
#endif
            private static readonly int Motion = Shader.PropertyToID("_Motion");
            private readonly RidgeCompany company;
            private ReadOnlySpan<Walker> instances => company.instances;
            private readonly Continuity rows;
            private readonly int[] next = new int[Capacity];
            private MotionHistory? history;

            internal View(RidgeCompany company)
            {
                this.company = company;
                rows = company.rows;
            }

            private readonly Dictionary<(int x, int z, Side side, int lod, bool shadow, Chassis body), int> cells =
                new Dictionary<(int, int, Side, int, bool, Chassis), int>(Capacity);
            // Dense ranks alternate bodies. Only reuse a slot from this lens
            // and grouping pass, after the full current cell key matches.
            private readonly ((int x,int z,Side side,int lod,bool shadow,Chassis body) key,int slot)[] recent =
                new ((int,int,Side,int,bool,Chassis),int)[(int)MeshFamily.Count];
            private readonly (int head, int count)[] chains = new (int,int)[Capacity];
            private readonly Payload?[] payloads = new Payload[Limit+1];

            // RenderMeshInstanced consumes the live transform prefix, but
            // MaterialPropertyBlock receives every padded property entry.
            // Never submit a previous command's tail to another camera or seat.
            private sealed class Payload
            {
                internal readonly MaterialPropertyBlock Procedural = new(), Posed = new();
                internal readonly Matrix4x4[] Poses;
                internal readonly float[] Serial, Stride, Motion, Losses;
                internal readonly Vector4[] Deck, Plant, Swing, Support;
                internal MotionHistory.Vectors? Previous;
                private int live, posed;

                internal Payload(int rows)
                {
                    Poses = new Matrix4x4[rows];
                    Serial = new float[rows];
                    Stride = new float[rows];
                    Motion = new float[rows];
                    Losses = new float[rows];
                    Deck = new Vector4[rows];
                    Plant = new Vector4[rows];
                    Swing = new Vector4[rows];
                    Support = new Vector4[rows];
                }

                internal void Trim(int n, bool shared)
                {
                    // A diagnostic suppression can happen immediately after
                    // writing a serial, even when no other property was bound.
                    if (n < Serial.Length) Array.Clear(Serial,n,Serial.Length - n);
                    if (n < live)
                    {
                        int length = live - n;
                        Array.Clear(Stride,n,length);
                        Array.Clear(Motion,n,length);
                        Array.Clear(Losses,n,length);
                        Array.Clear(Plant,n,length);
                        Array.Clear(Swing,n,length);
                        Array.Clear(Support,n,length);
                    }
                    live = n;
                    if (!shared) return;
                    if (n < posed) Array.Clear(Deck,n,posed - n);
                    posed = n;
                }
            }

            private Camera lens = null!;
            private bool mirror;

            internal void Abandon() => Array.Clear(payloads,0,payloads.Length);

            internal void ResetGroups()
            {
                Array.Clear(recent,0,recent.Length);
                cells.Clear();
                detail.Clear();
            }

            internal void Clear()
            {
                ResetGroups();
                lens = null!;
                history = null;
            }

            internal void Begin(Camera camera, bool primary = false)
            {
                ResetGroups();
                // The motion pass is opt-in. Reflected cells have an independent
                // camera and never contribute motion to the main temporal image.
                if (primary && (camera.depthTextureMode & DepthTextureMode.MotionVectors) != 0)
                    (history ??= new MotionHistory()).Begin(camera, company.frame, company.DisplayFrame);
                else history = null;
                lens = camera;
                mirror = !primary;
            }

            internal RidgeRampSupport? Receiver(RidgeRampSupport.Deck deck)
            {
                var view = mirror ? company.projection.Reflection : company.projection.Primary;
                return deck.For(view.Eye,view.FocalRelative,view.Orthographic);
            }

            internal int Submit(Side faction,int index,in RidgeProjectionJobs.Decision result)
            {
                if (result.Pass == RidgeProjectionJobs.Pass.Hidden)
                {
                    if (result.Level >= 0) Remember(index,result.Level);
                    return Hidden;
                }
                bool shadow = result.Pass == RidgeProjectionJobs.Pass.Shadow;
                if (result.Pass == RidgeProjectionJobs.Pass.Inspection)
                    detail.Add((result.Priority,instances[index].Serial,index,result.X,result.Z,faction));
                else Group(index,result.X,result.Z,faction,result.Level,shadow);
                return shadow ? Shadow : result.Level;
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

            private void Remember(int index, int lod)
            {
                ref var row = ref rows.Current[index];
                if (mirror) row.Mirror = lod;
                else row.Direct = lod;
            }

            private void Group(int index, int x, int z, Side faction, int lod, bool shadow)
            {
                Remember(index,lod);
                if (company.metal != null && company.metal.Active && company.metal.Selected.IsSet(index)) return;
                var body=rows.Current[index].Body;
                var cell = (x, z, faction, lod, shadow, body);
                ref var last = ref recent[(int)body.Family];
                // An empty entry has a null chassis and cannot match a walker.
                bool hit = last.key == cell;
                int slot;
                if (hit) slot = last.slot;
                else
                {
                    if (!cells.TryGetValue(cell,out slot))
                    {
                        slot = cells.Count;
                        cells.Add(cell,slot);
                        chains[slot] = (-1,0);
                    }
                    last = (cell,slot);
                }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (company.audit != null)
                {
                    ref var totals = ref company.audit.Data;
                    ref var pass = ref (mirror ? ref totals.Mirror : ref totals.Direct);
                    if (hit) pass.CellHits++;
                    else pass.CellLookups++;
                }
#endif
                ref var chain = ref chains[slot];
                next[index] = chain.head;
                chain = (index,chain.count + 1);
            }

            internal Camera Lens => lens;
            internal bool Vectors => history != null;
            internal float PreviousTime => history?.PreviousTime ?? 0;
            internal void ReserveMotion(int count) => history?.Reserve(count);
#if UNITY_EDITOR
            internal (int Before,int Now) MotionStorage => history?.Storage ?? default;
#endif

            internal RenderParams Parameters(Material paint,ShadowCastingMode shadows) =>
                new RenderParams(paint)
                {
                    camera = lens, layer = 8, shadowCastingMode = shadows,
                    receiveShadows = true, lightProbeUsage = LightProbeUsage.Off
                };

            internal RidgeMetalPose Pack(int index,bool primary,in RidgeMetalPose cached,bool sameSlot,out bool reused)
            {
                ref readonly var walker = ref instances[index];
                var old = MotionHistory.Frame.Cut(walker.Pose);
                if (primary && history != null)
                {
                    int level = rows.Current[index].Direct;
                    var body = rows.Current[index].Body;
                    int motionClass = body.Policy.motion[level];
                    old = history.Record(index,walker,body.Levels[level],
                        motionClass == 2 ? 0 : walker.Motion,default,motionClass == 1);
                    rows.Current[index].Motion = index;
                }
                return new RidgeMetalPose(walker.Pose,walker.Serial,walker.Stride,walker.Motion,walker.Loss,
                    walker.Deck,walker.Plane,walker.Flight,
                    old.Pose,old.Gait,old.Deck,old.Plant,old.Swing,old.Support,walker.Interpolation,cached,sameSlot,out reused);
            }

            internal void Draw()
            {
                foreach (var pair in cells)
                {
                    var cell = pair.Key;
                    var body = cell.body;
                    Mesh[] levels = body.Levels;
                    // Current assets cast in the same draw. Only split the
                    // shadow pass when the policy requests a cheaper mesh.
                    int caster = Math.Max(cell.lod,body.Policy.shadow);
                    // Unity derives a tight combined bound per occupied cell.
                    // Layer 8 also keeps the walkers out of the static deck probe.
                    Material paint = company.Paint(body,cell.side);
                    var draw = Parameters(paint,cell.shadow ? ShadowCastingMode.ShadowsOnly
                        : caster == cell.lod ? ShadowCastingMode.On : ShadowCastingMode.Off);
                    Batch(draw,levels[cell.lod],body.Policy.motion[cell.lod],chains[pair.Value]);
                    if (!cell.shadow && caster != cell.lod)
                    {
                        draw.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                        Batch(draw,levels[caster],body.Policy.motion[caster],chains[pair.Value]);
                    }
                }
            }

            private void Batch(RenderParams draw,Mesh hull,int motionClass,(int head, int count) chain)
            {
                var current=instances;
                // Class 2 has no articulated pads, regardless of tier index.
                bool articulated = motionClass != 2;
                bool support = articulated && company.decks.Count>0;
                bool shared = motionClass == 1;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                shared &= !ProceduralControl;
                int submitted = 0;
                bool usedPose = false;
#endif
                var vectors = draw.shadowCastingMode == ShadowCastingMode.ShadowsOnly ? null : history;
                if (vectors != null) draw.motionVectorMode = MotionVectorGenerationMode.Object;
                int cursor = chain.head, remaining = chain.count;
                while (cursor >= 0)
                {
                    // A limit+1 chain needs a full command and one row. Keep
                    // the original linked-list order and each mesh's bounds.
                    int width = PropertyRows(remaining);
                    var data = payloads[width] ??= new Payload(width);
                    var serial = data.Serial;
                    MotionHistory.Vectors? previous = vectors == null ? null :
                        data.Previous ??= new MotionHistory.Vectors(width);
                    draw.matProps = shared ? previous?.Posed ?? data.Posed : previous?.Procedural ?? data.Procedural;
                    int n = 0;
                    while (cursor >= 0 && n < width)
                    {
                        int i = cursor;
                        cursor = next[i];
                        remaining--;
                        ref readonly Walker walker = ref current[i];
                        serial[n] = walker.Serial;
                        if (shared) data.Deck[n] = walker.Deck;
                        data.Stride[n] = walker.Stride;
                        data.Losses[n] = walker.Loss;
                        data.Plant[n] = walker.Plane;
                        data.Swing[n] = walker.Flight;
                        data.Support[n] = support ? company.Contact(walker,hull,mirror) : default;
                        data.Motion[n] = articulated ? walker.Motion : 0;
                        if (vectors != null)
                        {
                            vectors.Record(previous!,i,n,walker,hull,data.Motion[n],data.Support[n],shared);
                            // A shadow, reflection or suppressed row has no
                            // primary draw and cannot publish a history slot.
                            rows.Current[i].Motion = i;
                        }
                        else data.Poses[n] = walker.Pose;
                        n++;
                    }
                    if (n == 0) continue;
                    Submit(draw,hull,n,data,previous,shared);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    submitted += n;
                    usedPose = draw.matProps == data.Posed || draw.matProps == previous?.Posed;
#endif
                }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                // A diagnostic inspection may suppress every member of a cell.
                // Only class 1 can exercise both paths. Report the block actually submitted.
                if (motionClass == 1 && submitted > 0)
                {
                    ref bool reported = ref (usedPose ? ref reportedShared : ref reportedProcedural);
                    if (!reported)
                    {
                        reported = true;
                        Debug.Log($"Ridge walker pose {(usedPose ? "shared" : "procedural")} class={motionClass} instances={submitted}");
                    }
                }
#endif
            }

            // A draw limit is independent of the authoritative roster.
            // The same path submits main, shadow and reflected cells.
            private void Submit(RenderParams draw, Mesh hull, int n, Payload data, MotionHistory.Vectors? vectors, bool shared)
            {
                // Keep the transform array and property block together until
                // the Unity call returns. No deferred work borrows this storage.
                var properties = draw.matProps!;
                var serial = data.Serial;
                var poses = data.Poses;
                data.Trim(n,shared);
                if (shared) properties.SetVectorArray(DeckPose,data.Deck);
                properties.SetFloatArray(Identity, serial);
                properties.SetFloatArray(Stride, data.Stride);
                properties.SetFloatArray(Motion, data.Motion);
                properties.SetFloatArray(RidgeCondition.Amount,data.Losses);
                properties.SetVectorArray(Plant,data.Plant);
                properties.SetVectorArray(Swing,data.Swing);
                properties.SetVectorArray(Footing,data.Support);
                vectors?.Bind(properties,n);
#if UNITY_EDITOR
                if (company.inspect != null) company.inspect(draw,hull,n);
                else
#endif
                if (vectors != null) Graphics.RenderMeshInstanced(draw,hull,0,vectors.Transforms,n);
                else Graphics.RenderMeshInstanced(draw, hull, 0, poses, n);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (company.audit != null)
                {
                    ref var totals = ref company.audit.Data;
                    ref var pass = ref (mirror ? ref totals.Mirror : ref totals.Direct);
                    pass.Submit(n,serial.Length,draw.shadowCastingMode == ShadowCastingMode.ShadowsOnly,shared,vectors != null);
                }
#endif
            }

            // Keep only the preceding main-lens draw, indexed by the same
            // sighting and chassis key as hysteresis. No lookup by draw order.
            private sealed class MotionHistory
            {
                internal struct Frame
                {
                    internal Mesh? Hull;
                    internal Matrix4x4 Pose;
                    internal Vector4 Gait, Deck, Plant, Swing, Support;
                    internal static Frame Cut(Matrix4x4 pose) => new Frame { Pose=pose, Gait=new Vector4(0,0,0,-1) };
                }
                // Field names are Unity's RenderMeshInstanced contract.
                internal struct TransformPair
                {
                    public Matrix4x4 objectToWorld, prevObjectToWorld;
                }

                private static readonly int OldGait = Shader.PropertyToID("_RidgeOldGait");
                private static readonly int OldDeck = Shader.PropertyToID("_RidgeOldDeck");
                private static readonly int OldPlant = Shader.PropertyToID("_RidgeOldPlant");
                private static readonly int OldSwing = Shader.PropertyToID("_RidgeOldSwing");
                private static readonly int OldSupport = Shader.PropertyToID("_RidgeOldSupport");
                internal sealed class Vectors
                {
                    internal readonly MaterialPropertyBlock Posed = new(), Procedural = new();
                    internal readonly TransformPair[] Transforms;
                    internal readonly Vector4[] Gait, Deck, Plant, Swing, Support;
                    private int live;

                    internal Vectors(int rows)
                    {
                        Transforms = new TransformPair[rows];
                        Gait = new Vector4[rows];
                        Deck = new Vector4[rows];
                        Plant = new Vector4[rows];
                        Swing = new Vector4[rows];
                        Support = new Vector4[rows];
                    }

                    internal void Bind(MaterialPropertyBlock props, int n)
                    {
                        if (n < live)
                        {
                            int length = live - n;
                            Array.Clear(Gait,n,length);
                            Array.Clear(Deck,n,length);
                            Array.Clear(Plant,n,length);
                            Array.Clear(Swing,n,length);
                            Array.Clear(Support,n,length);
                        }
                        live = n;
                        props.SetVectorArray(OldGait,Gait);
                        props.SetVectorArray(OldDeck,Deck);
                        props.SetVectorArray(OldPlant,Plant);
                        props.SetVectorArray(OldSwing,Swing);
                        props.SetVectorArray(OldSupport,Support);
                    }
                }

                private Frame[] before = Array.Empty<Frame>(), now = Array.Empty<Frame>();
#if UNITY_EDITOR
                internal (int Before,int Now) Storage => (before.Length,now.Length);
#endif
                private RidgeMetalHistory.MotionFrames frames;
                internal float PreviousTime { get; private set; }
                private bool continuous;

                internal void Begin(Camera camera, in RidgePresentationFrame sample, int displayFrame)
                {
                    float time = frames.Seconds;
                    continuous = frames.Advance(camera,displayFrame,sample);
                    (before,now) = (now,before);
                    // All primary records share one previous clock, including CPU ramp and fallback draws.
                    PreviousTime = continuous ? time : 0;
                }

                // Both CPU and Metal write the current slot by source index.
                // Grow only the destination before either path writes. A survivor
                // can still refer to the prior tail after the roster contracts.
                internal void Reserve(int count)
                {
                    if ((uint)count > Capacity) throw new ArgumentOutOfRangeException(nameof(count));
                    if (count > now.Length)
                        now = new Frame[Math.Min(Capacity,Math.Max(count,checked(now.Length * 2)))];
                }

                internal Frame Record(int index,in Walker walker,Mesh hull,float weight,Vector4 pads,bool shared)
                {
                    now[index] = new Frame {
                        Hull = hull, Pose = walker.Pose, Gait = new Vector4(walker.Stride,weight,walker.Loss,frames.Seconds),
                        Deck = shared ? walker.Deck : default, Plant = walker.Plane, Swing = walker.Flight, Support = pads
                    };
                    bool valid = continuous && walker.Prior >= 0 && before[walker.Prior].Hull == hull;
                    // A negative display time forces zero screen velocity, even
                    // when the camera moved. Never upload a departed sighting.
                    return valid ? before[walker.Prior] : Frame.Cut(walker.Pose);
                }

                internal void Record(Vectors data, int index, int n, in Walker walker, Mesh hull, float weight, Vector4 pads, bool shared)
                {
                    var old = Record(index,walker,hull,weight,pads,shared);
                    data.Transforms[n].objectToWorld = walker.Pose;
                    data.Transforms[n].prevObjectToWorld = old.Pose;
                    data.Gait[n] = old.Gait;
                    data.Deck[n] = old.Deck;
                    data.Plant[n] = old.Plant;
                    data.Swing[n] = old.Swing;
                    data.Support[n] = old.Support;
                }

            }
        }
    }
}
