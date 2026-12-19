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
    internal sealed class RidgeSpecialistView : IDisposable
    {
        private const float PackedHeight = RidgeKilnModel.PackedHeight, EmptyMoverHeight = 2, OpenCanopy = 7.6f;
        private static bool Packed(Hull kind) => kind is Hull.Workshop or Hull.Radiator;
        private static bool Canopy(Contact u) => u.Kind == Hull.Parasol && u.Detail.Deployed;
        private static float Apron(Hull kind) => RidgeDesigns.Building(kind) ? RidgeIndustry.PadHeight : 0;

        // Vertical envelopes in metres above the kit's attachment plane.
        private static float Top(Contact u) => u.Kind switch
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

        internal static float Height(Contact u) => Apron(u.Kind) + .5f * Top(u);
        internal static float Radius(Contact u)
        {
            var d = RidgeDesigns.Get(u.Kind);
            return Canopy(u) ? OpenCanopy * .5f : .0005f * Mathf.Max(d.Width,d.Depth);
        }

        // Public, fixed roof seams. Neither a held job nor hidden stock
        // changes the location of fire or damage smoke.
        internal static Vector3 Vent(Hull kind) => Vector3.up * RidgeIndustry.PadHeight + (kind switch
        {
            Hull.Hall => new Vector3(6.4f,10.98f,1.55f),
            Hull.Clinic => new Vector3(-7.12f,7.12f,-1.12f),
            Hull.Substation => new Vector3(4.82f,3.14f,-2.26f),
            Hull.Workshop => new Vector3(2.85f,5.70f,1.2f),
            Hull.Radiator => new Vector3(4.1f,4.5f,1.3f),
            Hull.Crane => new Vector3(-5.45f,2.8f,0),
            _ => Vector3.zero
        });

        private readonly Transform root;
        private readonly RidgeIndustry industry;
        private readonly ValleyScene valley;
        private readonly Material works;
        private readonly Material? blueprint;
        private readonly MaterialPropertyBlock tint = new();
        private static readonly int Hue = Shader.PropertyToID("_Hue"), Level = Shader.PropertyToID("_Level");
        private readonly Stack<Display>[] idle = new Stack<Display>[RidgeDesigns.All.Length];
        private Dictionary<int,Display> live = new(), next = new();
        private int station;
        private Display? preview;
        private readonly Contact plan = new() { BuildTicks = 1 };
        private DuelView? planReport;
        private int planFrame = -1;
        private Color ink;

        internal RidgeSpecialistView(Transform parent, RidgeIndustry industry, ValleyScene valley)
        {
            root = Child(parent,"Ridge | specialists");
            this.industry = industry;
            this.valley = valley;
            works = Resources.Load<Material>("Valley/RidgeWorks")
                ?? throw new InvalidOperationException("Missing RidgeWorks material");
            var shader = Resources.Load<Shader>("RidgeBlueprint");
            if (shader && shader.isSupported)
                blueprint = new Material(shader) { name = "Ridge | site plan" };
            for (int i = 0; i < idle.Length; i++) idle[i] = new Stack<Display>(4);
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

        private void Retire(Display actor)
        {
            actor.Hide(this);
            var pool = Pool(actor.Kind);
            if (pool.Count < 4) pool.Push(actor);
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
            foreach (var unit in view.Units)
            {
                if (unit.Health <= 0 || !RidgeDesigns.Added(unit.Kind)) continue;
                if (live.TryGetValue(unit.Id,out var actor))
                {
                    live.Remove(unit.Id);
                    if (actor.Kind != unit.Kind) { Retire(actor); actor = Acquire(unit.Kind); }
                }
                else actor = Acquire(unit.Kind);
                ref readonly var pose = ref motion[unit.Id];
                if (RidgeDesigns.Building(unit.Kind))
                    actor.Site(this,view,unit,pose.Position,motion.Seconds,false);
                else actor.Drive(this,unit,pose,motion.Seconds);
                next.Add(unit.Id,actor);
            }
            RetireMissing();
            (live,next) = (next,live);
        }

        internal UnityEngine.Pose? CuttingPoint(Contact unit,bool right) =>
            live.TryGetValue(unit.Id,out var actor) && actor.Kind==unit.Kind && actor.Seat==unit.Seat
                ? actor.Harvest?.CuttingPoint(right) : null;

        internal Vector3? HoistPoint(Contact unit) =>
            live.TryGetValue(unit.Id,out var actor) && actor.Kind==unit.Kind && actor.Seat==unit.Seat
                ? actor.HoistPoint(unit) : null;

        internal Vector3? AssemblyPoint(Contact unit,int stroke) =>
            !BayBounds(unit).IsEmpty ? live[unit.Id].Joint(stroke) : null;

        private static float InitialHeading(int seat) => seat == 0 ? 90 : -90;
        internal static float Heading(Contact u) => RidgeDesigns.Building(u.Kind) ? 0 :
            u.FaceX == 0 && u.FaceY == 0 ? InitialHeading(u.Seat) : Mathf.Atan2(u.FaceX,-u.FaceY) * Mathf.Rad2Deg;

        private static Hull Product(Contact u) =>
            u.Health > 0 && u.BuildTicks == 0 && u.Bay is > 0 and <= RidgeSite.ExitCount &&
            u.Fabricated <= RidgeFabrication.Complete ? RidgeFabrication.Product(u.Kind) : default;

        // The shroud and pointer share the same fitted envelopes. Never
        // expose the reserved turning circle or parts waiting to be fitted.
        internal ReadOnlySpan<Bounds> BayBounds(Contact c) =>
            c.Bay != 0 && live.TryGetValue(c.Id,out var actor) && actor.Kind == c.Kind && actor.Seat == c.Seat
                ? actor.BayBounds(station,c) : default;

        private static Quaternion Bearing(Contact u) => Quaternion.Euler(0,Heading(u),0);

        // Use the presented orientation. A new arrival can be clicked during
        // Update, before LateUpdate has mounted the first copy of its kit.
        internal bool Hit(DuelView view,Contact u,Ray ray,out float depth)
        {
            bool seen = live.TryGetValue(u.Id,out var actor) && actor.Kind == u.Kind && actor.Seat == u.Seat;
            var point = seen ? actor!.Root.position : Ground(view,u);
            var inverse = Quaternion.Inverse(seen ? actor!.Root.rotation : Bearing(u));
            var local = new Ray(inverse * (ray.origin - point),inverse * ray.direction);
            var d = RidgeDesigns.Get(u.Kind);
            float height = (u.Kind == Hull.Mover ? EmptyMoverHeight : Top(u)) + Apron(u.Kind);
            var body = new Bounds(Vector3.up * (.5f * height), new Vector3(d.Width*.001f,height,d.Depth*.001f));
            // The space below the raised boom is open. Treating the whole
            // site as a sixteen-metre block swallows clicks on nearby loads.
            bool hit = seen && u.Kind == Hull.Crane && u.BuildTicks == 0
                ? actor!.HitCrane(ray,out depth) : body.IntersectRay(local,out depth);
            if (seen && u.Bay != 0)
                foreach (var part in actor!.BayBounds(view.Layout.Station,u))
                    if (part.IntersectRay(ray,out var bay) && (!hit || bay < depth))
                    {
                        depth = bay;
                        hit = true;
                    }
            // A lifted canopy has open air below it. A skid has a narrower
            // footprint than the corner tracks and rides across the deck.
            Bounds upper;
            if (Canopy(u))
                upper = new Bounds(Vector3.up * (height-.18f),new Vector3(OpenCanopy,.36f,OpenCanopy));
            else if (u.Kind == Hull.Sifter && u.Detail.Mode == FieldOp.Transfer &&
                u.Detail.Left > 0 && u.Detail.Total > 0 && u.Cargo > 0)
                upper = new Bounds(new Vector3(0,1.75f,-d.Depth*.0005f-.32f),new Vector3(1.4f,1.5f,.64f));
            else if (u.Kind == Hull.Mover && Packed(u.Detail.Payload))
            {
                upper = new Bounds(Vector3.up * (RidgeLandmarkKit.DeckHeight+.5f*PackedHeight),
                    new Vector3(RidgeKilnModel.PackedWidth,PackedHeight,RidgeKilnModel.PackedLength));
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
            var rotation = live.TryGetValue(u.Id,out var a) && a.Kind == u.Kind && a.Seat == u.Seat
                ? a.Root.rotation : Bearing(u);
            var local = Quaternion.Inverse(rotation) * from;
            local.y = 0;
            bool loaded = u.Kind == Hull.Mover && Packed(u.Detail.Payload);
            var d = RidgeDesigns.Get(u.Kind);
            float x = loaded ? RidgeKilnModel.PackedWidth*.5f : d.Width*.0005f;
            float z = loaded ? RidgeKilnModel.PackedLength*.5f : d.Depth*.0005f;
            float scale = Mathf.Max(Mathf.Abs(local.x)/x,Mathf.Abs(local.z)/z);
            if (scale > .0001f) local /= scale;
            return ground + rotation * (Vector3.up * Height(u) + local);
        }

        public void Dispose()
        {
            Show(root,false);
            Object.Destroy(root.gameObject);
            if (blueprint != null) Object.Destroy(blueprint);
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

            internal bool At(Vector3 location) => stage >= 0 && point == location;
            internal void Place(Vector3 location) { point = location; stage = -1; }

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

            internal ReadOnlySpan<Bounds> BoundsAt(Vector3 location,byte progress) =>
                At(location) && stage == progress ? occupied.AsSpan(0,count) : default;

            internal void Restore()
            {
                if (stage < 0) return;
                foreach (var part in parts) part.forceRenderingOff = false;
                stage = -1;
                count = 0;
            }
        }

        internal Vector3? DamagePoint(Contact target) =>
            live.TryGetValue(target.Id,out var actor) && actor.Kind == target.Kind && actor.Seat == target.Seat
                ? actor.DamagePoint : null;

        private sealed class Display
        {
            internal readonly Hull Kind;
            internal readonly Transform Root;
            internal int Seat { get; private set; }
            private readonly Action<Contact,float,float> pose;
            private readonly RidgeKilnModel? kiln;
            private readonly RidgeLandmarkModel? landmark;
            internal readonly RidgeHarvestModel? Harvest;
            private readonly Transform? hoist;

            internal Vector3? Joint(int stroke) => assembly?.partsInBay?.Joint(stroke);

            internal Vector3? HoistPoint(Contact u)
            {
                if (skirt==null || !skirt.gameObject.activeInHierarchy) return null;
                if (u.BuildTicks>0)
                {
                    // Weld the floor marks, skid lip or crane base. A build's
                    // clipped roof line may be entirely over an open bay.
                    var d=RidgeDesigns.Get(Kind);
                    int mark=(u.BuildTicks/5)%5-2;
                    var edge=Kind switch
                    {
                        Hull.Crane => new Vector3(1.313f+.65f*mark,.345f,-7.37f),
                        Hull.Workshop or Hull.Radiator => new Vector3(.82f*mark,.30f,-RidgeKilnModel.PackedWidth*.5f),
                        _ => new Vector3(.49f*mark,.24f,-.0005f*d.Depth+.28f)
                    };
                    var contact=skirt.position+edge;
                    return drafting && contact.y>lastLevel ? null : contact;
                }
                if (hoist==null) return Root.TransformPoint(Vent(Kind));
                if (!hoist.gameObject.activeInHierarchy) return null;
                // Traverse amber strip and trolley pick rail in local kit
                // metres. Use the animated assembly, including a held stroke.
                return hoist.TransformPoint(Kind==Hull.Hall ? new Vector3(0,-.49f,-.91f) :
                    new Vector3(0,-1.73f,-.79f));
            }
            private readonly Transform? skirt;
            private Transform? radiator, workshop;
            private readonly Renderer[] surfaces;
            private readonly RidgeCondition condition;
            internal Vector3 DamagePoint => condition.Point;
            private readonly Material[] finishes;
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
                var model = Child(Root,"Kit");
                if (RidgeDesigns.Building(kind))
                {
                    model.localPosition = Vector3.up * RidgeIndustry.PadHeight;
                    skirt = owner.industry.BearingPlate(model,d.Width/2,d.Depth/2);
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
                surfaces = skirt != null || landmark != null ? parts : Array.Empty<Renderer>();
                finishes = skirt != null ? new Material[surfaces.Length] : Array.Empty<Material>();
                for (int i = 0; i < finishes.Length; i++) finishes[i] = surfaces[i].sharedMaterial;
            }

            private static Renderer[] LiveParts(Transform model)
            {
                // Include inactive staff, panes and all authored LOD children.
                // Sockets can have an authoring layer of their own.
                var parts = model.GetComponentsInChildren<Renderer>(true);
                foreach (var part in parts) part.gameObject.layer = 8;
                return parts;
            }

            internal void Hide(RidgeSpecialistView owner)
            {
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
            }

            private Transform Load(RidgeSpecialistView owner,Hull kind)
            {
                var skid = Child(landmark!.LoadSeat,"Packed " + kind);
                _ = new RidgeKilnModel(skid,kind,owner.works,packed:true);
                LiveParts(skid);
                return skid;
            }

            // Sample both axles across a wheelbase, keeping the authorized
            // centre and avoiding per-frame terrain probes on parked machines.
            private static Quaternion Grade(ValleyScene valley,in RidgeMotion.Pose current)
            {
                var d = RidgeDesigns.Get(current.Kind);
                var yaw = current.Rotation;
                Vector3 across = yaw * Vector3.right, forward = yaw * Vector3.forward;
                Vector3 p = current.Position;
                float Gradient(Vector3 extent,float span) =>
                    (valley.SurfaceY(p.x+extent.x,p.z+extent.z) - valley.SurfaceY(p.x-extent.x,p.z-extent.z)) / (2*span);
                float x = d.Width * .00036f, z = d.Depth * .00036f;
                Vector3 normal = Vector3.up - across * Gradient(across*x,x) - forward * Gradient(forward*z,z);
                return Quaternion.FromToRotation(Vector3.up,normal) * yaw;
            }

            internal void Drive(RidgeSpecialistView owner,Contact u,in RidgeMotion.Pose current,float clock)
            {
                condition.Show(u);
                Seat = u.Seat;
                if (previous != current.Position || heading != current.Heading)
                {
                    previous = current.Position;
                    heading = current.Heading;
                    Root.SetPositionAndRotation(previous,Grade(owner.valley,current));
                }
                if (Kind == Hull.Mover) Freight(owner,u.Detail.Payload);
                if (kiln != null) kiln.PoseTravel(u,clock,current.Travel,current.Weight);
                else pose(u,clock,current.Travel);
                Show(Root,true);
            }

            private static Vector3 BayPoint(int station,Contact u)
            {
                var p = RidgeFabrication.Location(u);
                return RidgeField.World(p.X,p.Y,station);
            }

            // Do not infer work from the producer's queue. A scout may see
            // the producer without seeing the job, or lose it before LateUpdate.
            internal ReadOnlySpan<Bounds> BayBounds(int station,Contact u) =>
                assembly != null && Product(u) == assembly.Kind && assembly.Seat == u.Seat
                    ? assembly.partsInBay!.BoundsAt(BayPoint(station,u),u.Fabricated) : default;

            internal bool HitCrane(Ray ray,out float depth)
            {
                depth = float.PositiveInfinity;
                foreach (var part in surfaces)
                    if (part.enabled && !part.forceRenderingOff && part.gameObject.activeInHierarchy &&
                        part.bounds.IntersectRay(ray,out var at) && at < depth)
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
                assembly.Install(owner,BayPoint(view.Layout.Station,u),u.Seat,u.Fabricated);
            }

            private void Install(RidgeSpecialistView owner,Vector3 point,int seat,byte stage)
            {
                if (partsInBay == null || !partsInBay.At(point) || seat != Seat)
                {
                    Seat = seat;
                    var pose = new RidgeMotion.Pose { Kind = Kind, Position = point, Heading = InitialHeading(seat) };
                    pose.Position.y = RidgeMotion.Surface(owner.valley,point,Kind);
                    Root.SetPositionAndRotation(pose.Position,Grade(owner.valley,pose));
                    if (Kind == Hull.Mover) Freight(owner,default);
                    landmark!.BayPose();
                    partsInBay ??= new BayParts(Root,surfaces);
                    partsInBay.Place(point);
                    Show(Root,true);
                }
                partsInBay.Install(stage);
            }

            // Only a bank's own crane can see its linked working interval.
            private bool LinkedLift(DuelView view,Contact u,float clock)
            {
                if (kiln == null || !view.Reports(u) || u.BuildTicks > 0 ||
                    Kind != Hull.Crane && u.Detail.Mode != FieldOp.Pack) return false;
                foreach (var mover in view.Units)
                {
                    if (mover.Kind != Hull.Mover || mover.Seat != u.Seat || mover.Health <= 0 || mover.RouteHeld) continue;
                    var d = mover.Detail;
                    if (d.Offline || d.Total <= 0 || d.Mode is not (FieldOp.Pack or FieldOp.Unload)) continue;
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

            internal void Site(RidgeSpecialistView owner,DuelView view,Contact u,Vector3 ground,float clock,bool preview)
            {
                Seat = u.Seat;
                if (!preview && (u.Bay != 0 || assembly != null)) Fabricate(owner,view,u);
                if (buildTime == 0 || previous != ground)
                {
                    previous = ground;
                    Root.position = ground;
                    RidgeIndustry.Bearing(view.Layout,u,ground,out float depth);
                    var scale = skirt!.localScale;
                    scale.y = depth / RidgeIndustry.PlateDepth;
                    skirt.localScale = scale;
                    buildTime = u.BuildTotal > 0 ? u.BuildTotal : Mathf.Max(u.BuildTicks,view.Config.Duration(Kind));
                }
                if (!LinkedLift(view,u,clock)) pose(u,clock,0);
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
                        if (!drafting || lastLevel != level || lastTint != color)
                        {
                            lastLevel = level;
                            lastTint = color;
                            owner.tint.SetFloat(Level,level);
                            owner.tint.SetColor(Hue,color);
                            foreach (var part in surfaces)
                            {
                                if (!drafting) part.sharedMaterial = owner.blueprint;
                                part.SetPropertyBlock(owner.tint);
                            }
                        }
                    }
                    else if (drafting)
                        for (int i = 0; i < surfaces.Length; i++)
                        {
                            surfaces[i].sharedMaterial = finishes[i];
                            surfaces[i].SetPropertyBlock(null);
                        }
                    drafting = draw;
                }
                if (!preview && u.BuildTicks == 0) condition.Show(u);
                Show(Root,true);
            }
        }
    }
}
