#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Kit = Crossing.RidgeLandmarkKit;
using Object = UnityEngine.Object;

namespace Crossing
{
    // A visible assembly belongs to its producer until release. Navigation,
    // the desk and rendering all read the same plan dimensions in RidgeDesigns.
    internal sealed partial class RidgeSpecialistView : IDisposable
    {
        private const float PackedHeight = RidgeKilnModel.PackedHeight, EmptyMoverHeight = 2, OpenCanopy = 7.6f;
        private static bool Packed(Hull kind) => kind is Hull.Workshop or Hull.Radiator;
        private static bool Canopy(Contact u) => u.Kind == Hull.Parasol && u.Detail.Deployed;
        private static float Apron(Hull kind) => RidgeDesigns.Building(kind) ? RidgeIndustry.PadHeight : 0;

        // Vertical envelopes in metres above the kit's attachment plane.
        private static float LegacyTop(Contact u) => u.Kind switch
        {
            Hull.Hall => 11.4f, Hull.Clinic => 7.4f, Hull.Substation => 12.5f,
            Hull.Workshop => 6, Hull.Radiator => 4.9f, Hull.Crane => 16,
            Hull.Sluice or Hull.Sifter => 2.5f,
            Hull.Cradle => 6.6f, Hull.Ward => u.Detail.Deployed ? 3.35f : 3.15f, Hull.Bailiff => 2.15f,
            Hull.Thimble => 1.65f, Hull.Parasol => Canopy(u) ? 4.25f : 3.8f,
            Hull.Shuttle => 2.6f, Hull.Eccentric => 1.4f,
            Hull.Procession => 7.4f,
            Hull.Mover => Packed(u.Detail.Payload) ? RidgeLandmarkKit.DeckHeight + PackedHeight : EmptyMoverHeight,
            _ => throw new ArgumentOutOfRangeException(nameof(u.Kind))
        };

        // The catalogue includes the apron. Motion above the travel silhouette
        // is measured in the part's own frame, including the packed shop.
        private static float Top(Contact u)
        {
            if (!u.WorldScale) return LegacyTop(u);
            var fit = new RidgeSpecialistFit(u.Kind,true,u.Scale);
            return u.Kind switch
            {
                Hull.Mover when Packed(u.Detail.Payload) =>
                    Kit.DeckHeight * fit.Scale.y + fit.PackedSize(u.Detail.Payload).y,
                Hull.Parasol when Canopy(u) => 4.25f * fit.Scale.y,
                Hull.Ward when u.Detail.Deployed => 3.35f * fit.Scale.y,
                Hull.Sifter when Tipping(u) => 2.5f * fit.Scale.y,
                _ => fit.Height
            };
        }

        private static bool Tipping(Contact u) => u.Detail.Mode == FieldOp.Transfer &&
            u.Detail.Left > 0 && u.Detail.Total > 0 && u.Cargo > 0;

        internal static float Height(Contact u) => Apron(u.Kind) + .5f * Top(u);
        internal static float Radius(Contact u)
        {
            var fit = new RidgeSpecialistFit(u.Kind,u.WorldScale,u.Scale);
            if (Canopy(u)) return .5f * OpenCanopy * Mathf.Max(fit.Scale.x,fit.Scale.z);
            float span = Mathf.Max(fit.Width,fit.Depth);
            if (u.WorldScale && u.Kind == Hull.Mover && Packed(u.Detail.Payload))
            {
                var pack = fit.PackedSize(u.Detail.Payload);
                span = Mathf.Max(span,Mathf.Max(pack.x,pack.z));
            }
            return span * .5f;
        }

        // Public, fixed roof seams. Neither a held job nor hidden stock
        // changes the location of fire or damage smoke.
        private static Vector3 Seam(Hull kind) => kind switch
        {
            Hull.Hall => new Vector3(6.4f,10.98f,1.55f),
            Hull.Clinic => new Vector3(-7.12f,7.12f,-1.12f),
            Hull.Substation => new Vector3(4.82f,3.14f,-2.26f),
            Hull.Workshop => new Vector3(2.85f,5.70f,1.2f),
            Hull.Radiator => new Vector3(4.1f,4.5f,1.3f),
            Hull.Crane => new Vector3(-5.45f,2.8f,0),
            _ => Vector3.zero
        };

        internal static Vector3 Vent(Hull kind) => Vector3.up * RidgeIndustry.PadHeight + Seam(kind);
        internal static Vector3 Vent(Contact u) => Vector3.up * RidgeIndustry.PadHeight +
            Bearing(u) * new RidgeSpecialistFit(u.Kind,u.WorldScale,u.Scale).Point(Seam(u.Kind));

        private readonly Transform root;
        private readonly RidgeIndustry industry;
        private readonly ValleyScene valley;
        private readonly Material works;
        private readonly Material? blueprint, projection;
        private readonly MaterialPropertyBlock tint = new();
        private static readonly int Hue = Shader.PropertyToID("_Hue"), Level = Shader.PropertyToID("_Level");
        private readonly Stack<Display>[] idle = new Stack<Display>[RidgeDesigns.All.Length];
        private Dictionary<int,Display> live = new(), next = new();
        private readonly List<Contact> transfers = new();
        private readonly List<Contact> lifts = new();
        private int station, presentation;
        private Display? preview;
        private readonly Contact plan = new() { BuildTicks = 1 };
        private DuelView? planReport;
        private int planFrame = -1;
        private Color ink;

        internal RidgeSpecialistView(Transform parent, RidgeIndustry industry, ValleyScene valley, int exposureQueue)
        {
            root = Child(parent,"Ridge | specialists");
            this.industry = industry;
            this.valley = valley;
            works = Resources.Load<Material>("Valley/RidgeWorks")
                ?? throw new InvalidOperationException("Missing RidgeWorks material");
            var shader = Resources.Load<Shader>("RidgeBlueprint");
            if (shader && shader.isSupported)
            {
                blueprint = new Material(shader) { name = "Ridge | site plan" };
                // Translucent plans have no opaque depth. Like survey marks,
                // reported job previews go over the distant mist behind them.
                projection = new Material(shader) { name = "Ridge | shop plan", renderQueue = exposureQueue };
                projection.SetFloat("_Etch",1);
            }
            for (int i = 0; i < idle.Length; i++) idle[i] = new Stack<Display>(WarmSpareLimit);
        }

        private static Transform Child(Transform parent,string name)
        {
            var child = new GameObject(name) { layer = 8 }.transform;
            child.SetParent(parent,false);
            return child;
        }

        private static void Show(Transform child,bool active)
        {
            if (child.gameObject.activeSelf != active) child.gameObject.SetActive(active);
        }

        private Stack<Display> Pool(Hull kind) => idle[(int)kind - (int)Hull.Hall];
        private Display Acquire(Hull kind)
        {
            var pool = Pool(kind);
            return pool.Count == 0 ? new Display(this,kind) : pool.Pop();
        }

        private const int WarmSpareLimit=4;
        private int retain=WarmSpareLimit;
        internal void Budget(RidgeWorkload workload)
        {
            // Keep a warm replacement through observer changes. Never
            // touch a live fitting, a preview or a transfer in progress.
            retain=workload.Reclaim>=RidgeWorkload.Stage.Spares ? 1 : WarmSpareLimit;
            if (!workload.Trim || retain==WarmSpareLimit) return;
            foreach (var pool in idle)
                if (pool.Count>retain)
                {
                    Object.Destroy(pool.Pop().Root.gameObject);
                    break;
                }
        }

        private void Retire(Display actor)
        {
            actor.Hide(this);
            var pool = Pool(actor.Kind);
            if (pool.Count < retain) pool.Push(actor);
            else Object.Destroy(actor.Root.gameObject);
        }

        private void RetireMissing()
        {
            foreach (var old in live.Values) Retire(old);
            live.Clear();
        }

        public void Clear()
        {
            RetireMissing();
            if (preview != null) Retire(preview);
            preview = null;
            planReport = null;
            planFrame = -1;
        }

        // Update submits only a legal local preview. LateUpdate discards it
        // immediately on cancellation or an obscured pointer. No ghost ID,
        // physical collider, selection entry or effect history is created.
        internal void Preview(DuelView view,RidgeSite site,Color color)
        {
            if (blueprint == null || site.Seat != view.Seat || !RidgeDesigns.Added(site.Kind) ||
                !RidgeDesigns.Building(site.Kind) || !RidgeDesigns.Supports(view.Own,site.Kind)) return;
            plan.Seat = site.Seat;
            plan.Kind = site.Kind;
            plan.X = site.X;
            plan.Y = site.Y;
            plan.Heading = site.Heading;
            plan.WorldScale = site.WorldScale;
            ink = color;
            planReport = view;
            planFrame = Time.frameCount;
        }

        private Vector3 Ground(DuelView view,Contact u)
        {
            var p = RidgeField.World(u.X,u.Y,view.Layout.Station);
            p.y = valley.SurfaceY(p.x,p.z);
            return RidgeIndustry.Bearing(view.Layout,u,p,out _);
        }

        internal void Present(DuelView? view,RidgeMotion motion)
        {
            if (view == null || view.Map != Arena.Ridge) { Clear(); return; }
            bool placing = planFrame == Time.frameCount && planReport == view && plan.Seat == view.Seat;
            planReport = null;
            if (motion.NewSession) Clear();
            presentation++;
            station = view.Layout.Station;
            if (preview != null && (!placing || preview.Kind != plan.Kind))
            {
                Retire(preview);
                preview = null;
            }
            if (placing)
            {
                preview ??= Acquire(plan.Kind);
                preview.Site(this,view,plan,Ground(view,plan),0,true);
            }
            transfers.Clear();
            lifts.Clear();
            foreach (var unit in view.Units)
            {
                if (unit.Health <= 0 || !RidgeDesigns.Added(unit.Kind)) continue;
                if (live.TryGetValue(unit.Id,out var actor))
                {
                    live.Remove(unit.Id);
                    if (actor.Kind != unit.Kind) { Retire(actor); actor = Acquire(unit.Kind); }
                    else if (!unit.SameSighting(actor.Observed)) actor.Hide(this);
                }
                else actor = Acquire(unit.Kind);
                actor.Observed = unit;
                ref readonly var pose = ref motion[unit.Id];
                if (RidgeDesigns.Building(unit.Kind))
                    actor.Site(this,view,unit,pose.Position,motion.Seconds,false);
                else actor.Drive(this,view,unit,pose,motion.Seconds);
                next.Add(unit.Id,actor);
                if (unit.WorldScale && unit.Kind == Hull.Sifter && Tipping(unit)) transfers.Add(unit);
                if (unit.WorldScale && unit.Kind == Hull.Mover && view.Reports(unit) && !unit.RouteHeld &&
                    !unit.Detail.Offline && unit.Detail.Total > 0 &&
                    unit.Detail.Mode is FieldOp.Pack or FieldOp.Unload) lifts.Add(unit);
            }
            foreach (var unit in transfers)
            {
                var partner = unit.Detail.Partner;
                bool receiving = next.TryGetValue(partner,out var cup) && cup.Kind == Hull.Thimble &&
                    cup.Seat == unit.Seat && cup.ReceivingFrom == unit.Id;
                next[unit.Id].Harvest!.Pour(receiving ? cup!.IntakePoint : null);
            }
            foreach (var unit in lifts) next[unit.Id].Lift(this,view,unit);
            RetireMissing();
            (live,next) = (next,live);
        }

        internal UnityEngine.Pose? CuttingPoint(Contact unit,bool right) =>
            live.TryGetValue(unit.Id,out var actor) && unit.SameSighting(actor.Observed)
                ? actor.Harvest?.CuttingPoint(right) : null;

        internal Vector3? HoistPoint(Contact unit) =>
            live.TryGetValue(unit.Id,out var actor) && unit.SameSighting(actor.Observed)
                ? actor.HoistPoint(unit) : null;

        internal Vector3? AssemblyPoint(Contact unit,int stroke) =>
            !BayBounds(unit).IsEmpty ? live[unit.Id].Joint(stroke) : null;

        private static float InitialHeading(int seat) => seat == 0 ? 90 : -90;
        internal static float Heading(Contact u) => u.WorldScale ? u.Heading * .1f :
            RidgeDesigns.Building(u.Kind) ? 0 :
            u.FaceX == 0 && u.FaceY == 0 ? InitialHeading(u.Seat) : Mathf.Atan2(u.FaceX,-u.FaceY) * Mathf.Rad2Deg;

        private static Hull Product(Contact u) =>
            u.Health > 0 && u.BuildTicks == 0 && u.Bay <= RidgeSite.ExitCount && RidgeFabrication.Started(u) &&
            u.Fabricated <= RidgeFabrication.Complete ? RidgeFabrication.Product(u.Kind) : default;

        // The shroud and pointer share the same fitted envelopes. Never
        // expose the reserved turning circle or parts waiting to be fitted.
        internal ReadOnlySpan<Bounds> BayBounds(Contact c) =>
            c.Bay != 0 && live.TryGetValue(c.Id,out var actor) && c.SameSighting(actor.Observed)
                ? actor.BayBounds(station,c) : default;

        private static Quaternion Bearing(Contact u) => Quaternion.Euler(0,Heading(u),0);

        internal static bool PicksShell(Contact u) =>
            u.WorldScale && u.Kind is Hull.Eccentric or Hull.Parasol or Hull.Thimble;

        // The sweep, splayed legs and opening leaves have large empty spaces
        // inside their travel boxes. Reject distant rays before looking up
        // the mounted parts. This reach never counts as a click.
        internal static bool NearShell(Hull kind,in RidgeSpecialistFit fit,Vector3 origin,Ray ray)
        {
            float span = kind == Hull.Parasol ? OpenCanopy * Mathf.Max(fit.Scale.x,fit.Scale.z)
                : Mathf.Max(fit.Width,fit.Depth);
            return Vector3.Cross(ray.direction,origin-ray.origin).sqrMagnitude <= span*span + fit.Height*fit.Height;
        }

        internal bool Hit(DuelView view,Contact u,Ray ray,out float depth)
        {
            bool seen = live.TryGetValue(u.Id,out var actor) && u.SameSighting(actor.Observed);
            if (PicksShell(u))
            {
                // A newly reported body cannot steal a click before its first
                // presentation. A miss between the parts belongs to the rear unit.
                depth = float.PositiveInfinity;
                return seen && actor!.HitShell(this,view,ray,out depth);
            }
            var point = seen ? actor!.Root.position : Ground(view,u);
            var inverse = Quaternion.Inverse(seen ? actor!.Root.rotation : Bearing(u));
            var local = new Ray(inverse * (ray.origin - point),inverse * ray.direction);
            var fit = new RidgeSpecialistFit(u.Kind,u.WorldScale,u.Scale);
            float height = (u.Kind == Hull.Mover ? (u.WorldScale ? fit.Height : EmptyMoverHeight) : Top(u)) + Apron(u.Kind);
            var body = new Bounds(Vector3.up * (.5f * height), new Vector3(fit.Width,height,fit.Depth));
            // The space below the raised boom is open. Treating the whole
            // site as a sixteen-metre block swallows clicks on nearby loads.
            bool articulated = u.Kind == Hull.Crane || u.WorldScale && u.Kind == Hull.Procession;
            // A completed scaled site can have open sides or an empty bay.
            // Share its current shell with impact queries. The load inside a
            // bay remains independently selectable and can still be nearer.
            bool site=u.WorldScale && u.BuildTicks==0 && RidgeDesigns.Building(u.Kind);
            depth=float.PositiveInfinity;
            bool hit = site ? seen && actor!.HitShell(this,view,ray,out depth)
                : seen && articulated && u.BuildTicks == 0 ? actor!.HitParts(ray,u.WorldScale,out depth)
                : body.IntersectRay(local,out depth);
            if (seen && u.Bay != 0 && actor!.HitBay(view.Layout.Station,u,ray,out var bay) && (!hit || bay < depth))
            {
                depth = bay;
                hit = true;
            }
            // A lifted canopy has open air below it. A skid has a narrower
            // footprint than the corner tracks and rides across the deck.
            Bounds upper;
            if (Canopy(u))
                upper = new Bounds(Vector3.up * (height-.18f*fit.Scale.y),fit.Point(new Vector3(OpenCanopy,.36f,OpenCanopy)));
            else if (u.Kind == Hull.Sifter && Tipping(u))
                upper = new Bounds(fit.Point(new Vector3(0,1.75f,-fit.Size.SourceDepth*.0005f-.32f)),
                    fit.Point(new Vector3(1.4f,1.5f,.64f)));
            else if (u.Kind == Hull.Mover && Packed(u.Detail.Payload))
            {
                var pack = fit.PackedSize(u.Detail.Payload);
                upper = new Bounds(Vector3.up * (Kit.DeckHeight * fit.Scale.y + .5f * pack.y),pack);
            }
            else return hit;
            if (upper.IntersectRay(local,out var top) && (!hit || top < depth))
            {
                depth = top;
                return true;
            }
            return hit;
        }

        internal Vector3 Surface(Contact u,Vector3 ground,Vector3 from)
        {
            var rotation = live.TryGetValue(u.Id,out var a) && u.SameSighting(a.Observed)
                ? a.Root.rotation : Bearing(u);
            var local = Quaternion.Inverse(rotation) * from;
            local.y = 0;
            bool loaded = u.Kind == Hull.Mover && Packed(u.Detail.Payload);
            var fit = new RidgeSpecialistFit(u.Kind,u.WorldScale,u.Scale);
            var size = loaded ? fit.PackedSize(u.Detail.Payload) : new Vector3(fit.Width,0,fit.Depth);
            float x = size.x*.5f, z = size.z*.5f;
            float scale = Mathf.Max(Mathf.Abs(local.x)/x,Mathf.Abs(local.z)/z);
            if (scale > .0001f) local /= scale;
            return ground + rotation * (Vector3.up * Height(u) + local);
        }

        public void Dispose()
        {
            Show(root,false);
            Object.Destroy(root.gameObject);
            if (blueprint != null) Object.Destroy(blueprint);
            if (projection != null) Object.Destroy(projection);
        }

        // The central coach carries both hinges and the deck carries the
        // restraint sockets. Mask renderers, never their parent transforms,
        // so a wheel or a crawler can be installed before its host shell.
        private sealed class BayParts
        {
            private readonly Renderer[] parts;
            private readonly byte[] fittedAt;
            private readonly Bounds[] occupied;
            private readonly List<(Transform Part,byte Stage,Vector3 Pin)> joins=new();
            private Vector3 point;
            private float heading;
            private int count, stage = -1;

            internal BayParts(Transform root,Renderer[] parts)
            {
                this.parts = parts;
                fittedAt = new byte[parts.Length];
                occupied = new Bounds[parts.Length];
                for (int i = 0; i < parts.Length; ++i)
                {
                    // RidgeKit preserves the authored key above every LOD.
                    var kit = parts[i].transform.parent;
                    var key=kit.name;
                    fittedAt[i] = key switch
                    {
                        Kit.Axle => 0,
                        Kit.Lead or Kit.LeadGlass or Kit.Door or Kit.DoorGlass => 1,
                        Kit.Coach => kit.parent.parent == root ? (byte)2 : (byte)3,
                        Kit.Sleeve => kit.parent.localPosition.z > 0 ? (byte)2 : (byte)3,
                        Kit.CoachGlass or Kit.Chock => RidgeFabrication.Complete,
                        Kit.Truck or Kit.Drive or Kit.Upper or Kit.Return =>
                            root.InverseTransformPoint(kit.position).z > 0 ? (byte)0 : (byte)1,
                        Kit.Brake => 2,
                        Kit.Deck => 3,
                        _ => byte.MaxValue // Staff, service lights and deployed stairs.
                    };
                    if (i>0 && parts[i-1].transform.parent==kit) continue;
                    // Hub pins, crawler pivots and the final load runners are
                    // present at every native level. Never mark the midpoint
                    // of a bounding box across an open wheelset.
                    if (key==Kit.Axle)
                    {
                        joins.Add((kit,fittedAt[i],Vector3.left*5.24f));
                        joins.Add((kit,fittedAt[i],Vector3.right*5.24f));
                    }
                    else if (key==Kit.Truck)
                    {
                        float side=Mathf.Sign(root.InverseTransformPoint(kit.position).x);
                        joins.Add((kit,fittedAt[i],new Vector3(side*.687f,.622f,0)));
                    }
                    else if (key==Kit.Deck)
                        for (int s=-1;s<=1;s+=2)
                            joins.Add((kit,fittedAt[i],new Vector3(s*RidgeKilnModel.PackedRail,Kit.DeckHeight,0)));
                }
            }

            internal Vector3? Joint(int stroke)
            {
                int active=-1,count=0;
                foreach (var pin in joins)
                {
                    if (pin.Stage>stage || pin.Stage<active) continue;
                    if (pin.Stage>active) { active=pin.Stage; count=0; }
                    count++;
                }
                if (count==0) return null;
                int chosen=stroke%count;
                foreach (var pin in joins)
                    if (pin.Stage==active && chosen--==0)
                        return pin.Part.gameObject.activeInHierarchy ? pin.Part.TransformPoint(pin.Pin) : null;
                return null;
            }

            internal bool At(Vector3 location,float angle) => stage >= 0 && point == location && angle == heading;
            internal void Place(Vector3 location,float angle) { point = location; heading = angle; stage = -1; }

            internal void Install(byte progress)
            {
                if (stage == progress) return;
                stage = progress;
                count = 0;
                for (int i = 0; i < parts.Length; ++i)
                {
                    var part = parts[i];
                    bool present = fittedAt[i] <= stage;
                    part.forceRenderingOff = !present;
                    // Cache individual fitted envelopes. Open ground between
                    // axles or inside a set of tracks must remain clickable.
                    if (present) occupied[count++] = part.bounds;
                }
            }

            internal ReadOnlySpan<Bounds> BoundsAt(Vector3 location,float angle,byte progress) =>
                At(location,angle) && stage == progress ? occupied.AsSpan(0,count) : default;

            internal void Restore()
            {
                if (stage < 0) return;
                foreach (var part in parts) part.forceRenderingOff = false;
                stage = -1;
                count = 0;
            }
        }

        internal RidgeIndustry.PickKit? StructureParts(Contact unit,Dictionary<Mesh,RidgeIndustry.PickMesh> meshes) =>
            unit.BuildTicks==0 && RidgeDesigns.Building(unit.Kind) && live.TryGetValue(unit.Id,out var actor) &&
            unit.SameSighting(actor.Observed) ? actor.Parts(meshes) : null;

        internal Vector3? DamagePoint(Contact target) =>
            live.TryGetValue(target.Id,out var actor) && target.SameSighting(actor.Observed)
                ? actor.DamagePoint : null;

        private sealed class Display
        {
            internal readonly Hull Kind;
            internal readonly Transform Root;
            private readonly Transform model;
            private RidgeSpecialistFit fit;
            private RidgeIndustry.PickKit? shell;
            internal Contact? Observed;
            internal int Seat { get; private set; }
            private readonly Action<Contact,float,float> pose;
            private readonly RidgeKilnModel? kiln;
            private readonly RidgeLandmarkModel? landmark;
            internal readonly RidgeHarvestModel? Harvest;
            internal int ReceivingFrom { get; private set; }
            internal Vector3? IntakePoint => kiln?.IntakePoint;
            private readonly Transform? hoist;

            internal Vector3? Joint(int stroke) => assembly?.partsInBay?.Joint(stroke);

            internal RidgeIndustry.PickKit Parts(Dictionary<Mesh,RidgeIndustry.PickMesh> meshes) =>
                shell ??= new RidgeIndustry.PickKit(model,meshes);

            internal bool HitShell(RidgeSpecialistView owner,DuelView view,Ray ray,out float depth)
            {
                depth = float.PositiveInfinity;
                return fit.WorldScale && NearShell(Kind,fit,Root.position,ray) &&
                    owner.industry.HitSpecialist(view,model,ref shell,owner.presentation,ray,out depth);
            }

            internal Vector3? HoistPoint(Contact u)
            {
                if (skirt==null || !skirt.gameObject.activeInHierarchy) return null;
                if (u.BuildTicks>0)
                {
                    // Weld the floor marks, skid lip or crane base. A build's
                    // clipped roof line may be entirely over an open bay.
                    int mark=(u.BuildTicks/5)%5-2;
                    var edge=Kind switch
                    {
                        Hull.Crane => new Vector3(1.313f+.65f*mark,.345f,-7.37f),
                        Hull.Workshop or Hull.Radiator => new Vector3(.82f*mark,.30f,-RidgeKilnModel.PackedWidth*.5f),
                        _ => new Vector3(.49f*mark,.24f,-.0005f*fit.Size.SourceDepth+.28f)
                    };
                    var contact=model.TransformPoint(edge);
                    return drafting && contact.y>lastLevel ? null : contact;
                }
                if (hoist==null) return model.TransformPoint(Seam(Kind));
                if (!hoist.gameObject.activeInHierarchy) return null;
                // Traverse amber strip and trolley pick rail in local kit
                // metres. Use the animated assembly, including a held stroke.
                return hoist.TransformPoint(Kind==Hull.Hall ? new Vector3(0,-.49f,-.91f) :
                    new Vector3(0,-1.73f,-.79f));
            }
            private readonly Transform? skirt;
            private Transform? radiator, workshop;
            private Contact? landing;
            private readonly Renderer[] surfaces;
            private readonly RidgeCondition condition;
            internal Vector3 DamagePoint => condition.Point;
            private Material[]? finishes;
            private Display? workpiece;
            private Display? assembly;
            private BayParts? partsInBay;
            private bool drafting;
            private float lastLevel;
            private Color lastTint;
            private Vector3 previous;
            private float heading = float.NaN;
            private int buildTime;

            internal Display(RidgeSpecialistView owner,Hull kind)
            {
                Kind = kind;
                var d = RidgeDesigns.Get(kind);
                Root = Child(owner.root,d.Name);
                Show(Root,false);
                model = Child(Root,"Kit");
                fit = new RidgeSpecialistFit(kind,false);
                if (RidgeDesigns.Building(kind))
                {
                    model.localPosition = Vector3.up * RidgeIndustry.PadHeight;
                    skirt = owner.industry.BearingPlate(model,fit.Size.SourceWidth/2,fit.Size.SourceDepth/2);
                }
                switch (kind)
                {
                    case Hull.Sluice: case Hull.Sifter:
                        Harvest = new RidgeHarvestModel(model,kind,owner.works);
                        pose = Harvest.Pose;
                        break;
                    case Hull.Procession: case Hull.Mover:
                        landmark = new RidgeLandmarkModel(model,kind,owner.works);
                        pose = landmark.Pose;
                        break;
                    case Hull.Hall: case Hull.Clinic: case Hull.Substation:
                    case Hull.Cradle: case Hull.Ward: case Hull.Bailiff:
                        pose = new RidgeCivicModel(model,kind,owner.works).Pose;
                        break;
                    case Hull.Workshop: case Hull.Radiator: case Hull.Crane:
                    case Hull.Thimble: case Hull.Parasol: case Hull.Shuttle: case Hull.Eccentric:
                        kiln = new RidgeKilnModel(model,kind,owner.works);
                        pose = kiln.Pose;
                        break;
                    default: throw new ArgumentOutOfRangeException(nameof(kind));
                }
                condition = new RidgeCondition(model,d.Side);
                var parts = LiveParts(model);
                if (kind is Hull.Hall or Hull.Workshop)
                    foreach (var part in parts)
                        if (part.transform.parent.name==(kind==Hull.Hall ? RidgeCivicModel.Traverse : RidgeKilnModel.Trolley))
                        {
                            hoist=part.transform.parent;
                            break;
                        }
                surfaces = parts;
            }

            // A pooled kit may be reused across historical replays and live
            // matches. Set absolute scale, never multiply the previous pose.
            private void Fit(bool worldScale,RidgeScaleSnapshot scale)
            {
                if (fit.WorldScale == worldScale && fit.Snapshot.PhysicalRevision == scale.PhysicalRevision) return;
                fit = new RidgeSpecialistFit(Kind,worldScale,scale);
                if (Kind is Hull.Hall or Hull.Clinic or Hull.Ward or Hull.Procession)
                    RidgeSpecialistFit.Resize(model,fit.Scale);
                else model.localScale = fit.Scale;
                if (workshop != null) MountSkid(workshop,Hull.Workshop);
                if (radiator != null) MountSkid(radiator,Hull.Radiator);
                if (kiln?.SkidFrame is Transform skid) MountSkid(skid,Kind);
                heading = float.NaN;
                buildTime = 0;
                partsInBay?.Restore();
            }

            private static Renderer[] LiveParts(Transform model)
            {
                // Include inactive equipment, panes and all authored LOD children.
                // Sockets can have an authoring layer of their own.
                var parts = model.GetComponentsInChildren<Renderer>(true);
                foreach (var part in parts) part.gameObject.layer = 8;
                return parts;
            }

            internal void Hide(RidgeSpecialistView owner)
            {
                Observed = null;
                ClearJob(owner);
                EndPlan();
                condition.Clear();
                Show(Root,false);
                if (assembly != null) owner.Retire(assembly);
                assembly = null;
                partsInBay?.Restore();
                landmark?.ResetPose();
                heading = float.NaN;
                lastLevel = float.NaN;
                buildTime = 0;
            }

            private void Freight(RidgeSpecialistView owner,Hull payload)
            {
                if (payload == Hull.Workshop) workshop ??= Load(owner,payload);
                if (payload == Hull.Radiator) radiator ??= Load(owner,payload);
                if (radiator != null) Show(radiator,payload == Hull.Radiator);
                if (workshop != null) Show(workshop,payload == Hull.Workshop);
                bool loaded = Packed(payload);
                landmark!.FitLocks(loaded ? fit.SkidOnMover(payload) : Vector3.one);
                if (loaded)
                {
                    var pack = payload == Hull.Workshop ? workshop! : radiator!;
                    pack.SetLocalPositionAndRotation(Vector3.zero,Quaternion.identity);
                }
            }

            private Transform Load(RidgeSpecialistView owner,Hull kind)
            {
                var skid = Child(landmark!.LoadSeat,"Packed " + kind);
                MountSkid(skid,kind);
                _ = new RidgeKilnModel(skid,kind,owner.works,packed:true);
                LiveParts(skid);
                return skid;
            }

            private void MountSkid(Transform skid,Hull payload)
            {
                // The case slews away from its seat during the lift. Cancel
                // the parent's scale before that free rotation so the straps
                // and corners cannot shear on a resized deck or factory.
                var anchor = skid.parent;
                const string bearing = "Skid bearing";
                if (anchor.name != bearing && fit.Scale != Vector3.one)
                {
                    anchor = Child(anchor,bearing);
                    skid.SetParent(anchor,false);
                }
                if (anchor.name == bearing)
                {
                    var scale = Kind == Hull.Mover ? fit.SeatScale : fit.Scale;
                    anchor.localScale = RidgeKit.BeforeFit(Vector3.one,scale);
                }
                skid.localScale = new RidgeSpecialistFit(payload,fit.WorldScale,fit.Snapshot).Scale;
            }

            // Both actors have been presented before this pass. Only the
            // observing bank's linked reports can move a case or reveal a
            // drop point. Use the one real skid throughout the hand-off.
            internal void Lift(RidgeSpecialistView owner,DuelView view,Contact mover)
            {
                var d = mover.Detail;
                bool delivery = d.Load != 0;
                int craneId = delivery ? d.Destination : d.Partner;
                if (!owner.next.TryGetValue(craneId,out var crane) || crane.Kind != Hull.Crane ||
                    crane.Seat != Seat || crane.buildTime == 0 || crane.drafting) return;
                var seat = landmark!.LoadSeat;
                Transform skid;
                Vector3 start,end;
                Quaternion from,to;
                Hull payload;
                var drive = new RidgeLiftPose(d);
                if (delivery)
                {
                    if (!Packed(d.Payload)) return;
                    payload = d.Payload;
                    skid = payload == Hull.Workshop ? workshop! : radiator!;
                    landing ??= new Contact { WorldScale = true };
                    landing.Id = d.Load;
                    landing.Seat = Seat;
                    landing.Kind = payload;
                    landing.X = d.SurveyX;
                    landing.Y = d.SurveyY;
                    landing.Heading = mover.PlannedHeading;
                    start = seat.position;
                    from = seat.rotation;
                    end = owner.Ground(view,landing) + Vector3.up * RidgeIndustry.PadHeight;
                    to = Bearing(landing);
                }
                else
                {
                    if (!owner.next.TryGetValue(d.Target,out var site) || !Packed(site.Kind) ||
                        site.Seat != Seat || site.kiln?.SkidFrame == null ||
                        RidgeSelection.Find(view,d.Target)?.Detail.Partner != mover.Id) return;
                    payload = site.Kind;
                    skid = site.kiln.SkidFrame;
                    landmark.FitLocks(fit.SkidOnMover(payload));
                    start = site.model.position;
                    from = site.model.rotation;
                    end = seat.position;
                    to = seat.rotation;
                    if (drive.Fold < 1)
                    {
                        crane.kiln!.AimHook(start + Vector3.up * (site.fit.Height + .3f));
                        return;
                    }
                }
                // Lift clear of the taller endpoint before slewing. The
                // receiver retains its exact orientation, even at the origin.
                var point = Vector3.Lerp(start,end,drive.Transfer);
                point.y = Mathf.Lerp(point.y,Mathf.Max(start.y,end.y)+fit.PackedSize(payload).y,drive.Lift);
                var attitude = Quaternion.Slerp(from,to,drive.Transfer);
                skid.SetPositionAndRotation(point,attitude);
                crane.kiln!.Carry(skid);
            }

            // Sample both axles across a wheelbase, keeping the authorized
            // centre and avoiding per-frame terrain probes on parked machines.
            private Quaternion Grade(ValleyScene valley,in RidgeMotion.Pose current)
            {
                var yaw = current.Rotation;
                Vector3 across = yaw * Vector3.right, forward = yaw * Vector3.forward;
                Vector3 p = current.Position;
                float Gradient(Vector3 extent,float span) =>
                    (valley.SurfaceY(p.x+extent.x,p.z+extent.z) - valley.SurfaceY(p.x-extent.x,p.z-extent.z)) / (2*span);
                float x = fit.Width * .36f, z = fit.Depth * .36f;
                Vector3 normal = Vector3.up - across * Gradient(across*x,x) - forward * Gradient(forward*z,z);
                return Quaternion.FromToRotation(Vector3.up,normal) * yaw;
            }

            internal void Drive(RidgeSpecialistView owner,DuelView view,Contact u,in RidgeMotion.Pose current,float clock)
            {
                Fit(u.WorldScale,u.Scale);
                condition.Show(u);
                Seat = u.Seat;
                if (previous != current.Position || heading != current.Heading)
                {
                    previous = current.Position;
                    heading = current.Heading;
                    Root.SetPositionAndRotation(previous,Grade(owner.valley,current));
                }
                // Ease only the displayed kit. The reported root remains the
                // authority for position, bearing and interaction.
                if (Kind == Hull.Sluice)
                    model.localRotation = RidgeHarvestModel.Departure(view,u,current.Heading,clock);
                if (Kind == Hull.Mover) Freight(owner,u.Detail.Payload);
                if (Kind == Hull.Thimble)
                    ReceivingFrom = u.Detail.Mode == FieldOp.Transfer && u.Detail.Left > 0 ? u.Detail.Partner : 0;
                // Strides, wheel turns, track pitches and negative backing
                // distances are authored along local +Z.
                float travel = current.Travel / fit.Scale.z;
                if (kiln != null) kiln.PoseTravel(u,clock,travel,current.Weight);
                else pose(u,clock,travel);
                if (Kind == Hull.Shuttle) kiln!.Feed(view,u,owner.valley,owner.works);
                Show(Root,true);
            }

            private static Vector3 BayPoint(int station,Contact u)
            {
                var p = RidgeFabrication.Location(u);
                return RidgeField.World(p.X,p.Y,station);
            }

            private static float BayHeading(Contact u) =>
                u.WorldScale ? u.PlannedHeading * .1f : InitialHeading(u.Seat);

            // Do not infer work from the producer's queue. A scout may see
            // the producer without seeing the job, or lose it before LateUpdate.
            internal ReadOnlySpan<Bounds> BayBounds(int station,Contact u) =>
                assembly != null && Product(u) == assembly.Kind && assembly.Seat == u.Seat
                    ? assembly.partsInBay!.BoundsAt(BayPoint(station,u),BayHeading(u),u.Fabricated) : default;

            internal bool HitBay(int station,Contact u,Ray ray,out float depth)
            {
                depth = float.PositiveInfinity;
                var fitted = BayBounds(station,u);
                if (fitted.IsEmpty) return false;
                if (u.WorldScale) return assembly!.HitParts(ray,true,out depth);
                foreach (var part in fitted)
                    if (part.IntersectRay(ray,out var at) && at < depth) depth = at;
                return depth < float.PositiveInfinity;
            }

            internal bool HitParts(Ray ray,bool oriented,out float depth)
            {
                depth = float.PositiveInfinity;
                foreach (var part in surfaces)
                    if (RidgeSpecialistFit.Hit(part,ray,oriented,out var at) && at < depth)
                        depth = at;
                return depth < float.PositiveInfinity;
            }

            private void Fabricate(RidgeSpecialistView owner,DuelView view,Contact u)
            {
                var product = Product(u);
                if (assembly != null && assembly.Kind != product)
                {
                    owner.Retire(assembly);
                    assembly = null;
                }
                if (product == default) return;
                assembly ??= owner.Acquire(product);
                assembly.Install(owner,BayPoint(view.Layout.Station,u),u);
            }

            private void Install(RidgeSpecialistView owner,Vector3 point,Contact producer)
            {
                Fit(producer.WorldScale,producer.Scale);
                float angle = BayHeading(producer);
                if (partsInBay == null || !partsInBay.At(point,angle) || producer.Seat != Seat)
                {
                    Seat = producer.Seat;
                    var pose = new RidgeMotion.Pose { Kind = Kind, Position = point, Heading = angle };
                    pose.Position.y = RidgeMotion.Surface(owner.valley,point,Kind);
                    Root.SetPositionAndRotation(pose.Position,Grade(owner.valley,pose));
                    if (Kind == Hull.Mover) Freight(owner,default);
                    landmark!.BayPose();
                    partsInBay ??= new BayParts(Root,surfaces);
                    partsInBay.Place(point,angle);
                    Show(Root,true);
                }
                partsInBay.Install(producer.Fabricated);
            }

            // Only a bank's own crane can see its linked working interval.
            private bool LinkedLift(DuelView view,Contact u,float clock)
            {
                if (kiln == null || !view.Reports(u) || u.BuildTicks > 0 ||
                    Kind != Hull.Crane && u.Detail.Mode != FieldOp.Pack) return false;
                foreach (var mover in view.Units)
                {
                    if (mover.Kind != Hull.Mover || mover.Seat != u.Seat || mover.Health <= 0) continue;
                    var d = mover.Detail;
                    if (d.Total <= 0 || d.Mode is not (FieldOp.Pack or FieldOp.Unload)) continue;
                    // A held pickup keeps its actual fold on the original
                    // pad. It cannot animate stale gear at a missing receiver.
                    if ((d.Offline || mover.RouteHeld) && (!u.WorldScale || Kind == Hull.Crane)) continue;
                    if (Kind == Hull.Crane && u.Id == (d.Mode == FieldOp.Pack ? d.Partner : d.Destination))
                    {
                        kiln.PoseLift(d,clock);
                        return true;
                    }
                    if (u.Detail.Partner == mover.Id && d.Load == 0 && d.Target == u.Id)
                    {
                        pose(mover,clock,0);
                        return true;
                    }
                }
                return false;
            }

            // A shop may project only its reported head ticket. This is a child
            // of the site, outside the live actor table and the physical shell.
            private void ProjectJob(RidgeSpecialistView owner,DuelView view,Contact site)
            {
                bool active = owner.projection != null && view.Reports(site) && site.Health > 0 &&
                    site.BuildTicks == 0 && site.Queued > 0 && site.QueueTotal > 0 &&
                    site.Jobs.Length > 0 && !site.Jobs[0].Returning && site.Jobs[0].Kind == site.Next &&
                    RidgeDesigns.CanProduce(Kind,site.Next) &&
                    site.Detail.Mode is not (FieldOp.Pack or FieldOp.Unload);
                if (workpiece != null && (!active || workpiece.Kind != site.Next || workpiece.Seat != site.Seat ||
                    workpiece.fit.Snapshot.PhysicalRevision != site.Scale.PhysicalRevision ||
                    workpiece.fit.WorldScale != site.WorldScale))
                    ClearJob(owner);
                if (!active) return;

                bool hall = Kind == Hull.Hall;
                if (workpiece == null)
                {
                    workpiece = owner.Acquire(site.Next);
                    workpiece.Fit(site.WorldScale,site.Scale);
                    workpiece.Seat = site.Seat;
                    var parked = new Contact(site.Scale) { Kind = site.Next, Seat = site.Seat,
                        WorldScale = site.WorldScale, Health = 1, Maximum = 1 };
                    workpiece.pose(parked,0,0);
                    if (site.Next == Hull.Shuttle) workpiece.kiln!.Feed(view,parked,owner.valley,owner.works);

                    // Keep the blueprint at true size where possible. Shrink
                    // uniformly if a later survey changes the shop or product.
                    var item = workpiece.fit;
                    float across = hall ? fit.Width : fit.Depth;
                    float along = hall ? fit.Depth : fit.Width;
                    float scale = Mathf.Min(1, .65f * across / item.Width, .85f * along / item.Depth,
                        (hall ? .62f : .44f) * fit.Height / item.Height);
                    var part = workpiece.Root;
                    part.SetParent(Root,false);
                    part.localPosition = hall ? model.localPosition + Vector3.up * (RidgeCivicModel.DoorFloor * fit.Scale.y) :
                        Root.InverseTransformPoint(kiln!.SkidFrame!.Find("Deck").position);
                    part.localRotation = Quaternion.Euler(0,hall ? 180 : 90,0);
                    part.localScale = Vector3.one * scale;
                }
                float done = 1 - Mathf.Clamp01((float)site.QueueTicks/site.QueueTotal);
                var sample = workpiece.Root;
                float top = sample.position.y + done * sample.localScale.y * workpiece.fit.Height;
                workpiece.DrawPlan(owner,owner.projection!,top,hall ? new Color(.18f,.69f,1) : new Color(1,.63f,.13f));
                Show(sample,true);
            }

            private void ClearJob(RidgeSpecialistView owner)
            {
                if (workpiece == null) return;
                var sample = workpiece.Root;
                Show(sample,false);
                sample.SetParent(owner.root,false);
                sample.localScale = Vector3.one;
                owner.Retire(workpiece);
                workpiece = null;
            }

            private void DrawPlan(RidgeSpecialistView owner,Material plan,float level,Color color)
            {
                if (drafting && lastLevel == level && lastTint == color) return;
                lastLevel = level;
                lastTint = color;
                owner.tint.SetFloat(Level,level);
                owner.tint.SetColor(Hue,color);
                finishes ??= new Material[surfaces.Length];
                for (int i=0; i<surfaces.Length; i++)
                {
                    var part = surfaces[i];
                    if (!drafting)
                    {
                        finishes[i] = part.sharedMaterial;
                        part.sharedMaterial = plan;
                    }
                    part.SetPropertyBlock(owner.tint);
                }
                drafting = true;
            }

            private void EndPlan()
            {
                if (!drafting) return;
                for (int i=0; i<surfaces.Length; i++)
                {
                    surfaces[i].sharedMaterial = finishes![i];
                    surfaces[i].SetPropertyBlock(null);
                }
                drafting = false;
            }

            internal void Site(RidgeSpecialistView owner,DuelView view,Contact u,Vector3 ground,float clock,bool preview)
            {
                Fit(u.WorldScale,u.Scale);
                Seat = u.Seat;
                if (!preview && (u.Bay != 0 || assembly != null)) Fabricate(owner,view,u);
                float angle = Heading(u);
                if (buildTime == 0 || previous != ground || heading != angle)
                {
                    previous = ground;
                    heading = angle;
                    Root.SetPositionAndRotation(ground,Quaternion.Euler(0,heading,0));
                    RidgeIndustry.Bearing(view.Layout,u,ground,out float depth);
                    var scale = skirt!.localScale;
                    scale.y = depth / (RidgeIndustry.PlateDepth * fit.Scale.y);
                    skirt.localScale = scale;
                    buildTime = u.BuildTotal > 0 ? u.BuildTotal : Mathf.Max(u.BuildTicks,view.Config.Duration(Kind));
                }
                if (!LinkedLift(view,u,clock))
                {
                    pose(u,clock,0);
                    if (u.WorldScale && Kind == Hull.Crane && Joint(u.Fabricated) is Vector3 joint)
                        kiln!.AimHook(joint);
                }
                // Construction tint owns every property block until delivery.
                if (preview || u.BuildTicks > 0) condition.Clear();
                if (owner.blueprint != null)
                {
                    bool draw = preview || u.BuildTicks > 0;
                    if (draw)
                    {
                        bool own = u.Seat == view.Seat;
                        float fraction = 1 - Mathf.Clamp01(u.BuildTicks / (float)buildTime);
                        float level = preview ? -10000 : ground.y + RidgeIndustry.PadHeight + fraction * Top(u);
                        var color = preview ? owner.ink : own ? new Color(.25f,.84f,.73f) : new Color(1,.43f,.33f);
                        DrawPlan(owner,owner.blueprint,level,color);
                    }
                    else EndPlan();
                }
                if (!preview && (Kind is Hull.Hall or Hull.Workshop)) ProjectJob(owner,view,u);
                if (!preview && u.BuildTicks == 0) condition.Show(u);
                Show(Root,true);
            }
        }
    }

    internal sealed partial class RidgeIndustry
    {
        // Share the field camera and mesh acceleration structures across
        // every instance. Only the posed list of visible parts is per display.
        internal bool HitSpecialist(DuelView view,Transform model,ref PickKit? shell,int frame,Ray ray,out float depth)
        {
            depth = float.PositiveInfinity;
            if (view.Seat != seat || view.Tick < tick || view.Config.Fog != fog || view.Layout.Survey != survey)
                return false;
            shell ??= new PickKit(model,pickMeshes);
            return shell.Hit(ground.Lens,frame,ray,out depth);
        }
    }
}
