#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // The seat must know a deposit before its bearing plate can appear.
    // A building and its fittings require an authorized live contact.
    internal sealed partial class RidgeIndustry : IDisposable
    {
        internal const float PadHeight = RidgeBatteryDatum.PadHeight;
        internal const float SiteRadius = RidgeLayout.PadHalfX * .001f;
        internal const float WetRadius = 4.25f; // MarineOre crowns around a surveyed shoal
        private const float Roof = RidgeBuildingFit.Roof;
        private const int Batches = 3;
        private const float SkidPitch = 1.75f;
        private readonly Transform root;
        private readonly Material works, foliage;
        private readonly Mesh slab;
        private readonly AssaySupports assayBases = new();
        private readonly RidgeFootingCuts cuts;
        private readonly RidgeBuildingCabin lifts = new();
        private readonly RidgeField ground;
        private RidgeMap? survey;
        private const int DryLimit = RidgeLayout.MaxSites - RidgeMap.MaxWaterShoals;
        private readonly Transform[] trays = new Transform[DryLimit];
        private readonly Transform[,] loads = new Transform[DryLimit, Batches];
        private const int Capacity = RidgeCapacity.Render.SiteCapacity;
        private Dictionary<int, Building> buildings = new(Capacity), next = new(Capacity);
        private readonly List<Building> idle = new(Capacity);
        private bool fog;
        private int tick = -1;
        private DuelView? perspective;

        internal static float Height(DuelView view, Contact u) =>
            .5f * view.Layout.Scale.For(view.FactionOf(u.Seat),u.Kind).HeightM;
        internal static float Radius(DuelView view, Contact u)
        {
            var size = view.Layout.Scale.For(view.FactionOf(u.Seat),u.Kind);
            return .5f * Mathf.Max(size.WidthM,size.DepthM);
        }

        // Reference ground for the kit, picking, effects and labels. Keep
        // the sill over the actual centre grade and extend the skirt downhill.
        internal static Vector3 Bearing(DuelView view, Contact u, Vector3 surface, out float depth)
        {
            var map=view.Layout;
            depth = PlateDepth;
            if (!RidgeStats.Mobile(u.Kind))
            {
                // Blueprint and landing contacts can be local constructions.
                // Their footing still belongs to the presented survey.
                var footing = new RidgeSite(u.Id,u.Seat,u.Kind,u.X,u.Y,u.Heading,map.Scale).Foundation(map);
                surface.y = footing.Floor * .001f;
                depth = Mathf.Max(depth, PadHeight + footing.Fill * .001f + .025f);
            }
            return surface;
        }

        internal const float PlateDepth = .30f;

        // Only a disclosed, commissioned weapon may supply a firing socket.
        internal Vector3? Muzzle(Contact unit, long serial, Vector3 aim)
        {
            if (!buildings.TryGetValue(unit.Id,out var site) || !unit.SameSighting(site.Observed))
                return null;
            var point = site.Muzzle(serial,aim);
            if (point.HasValue && pickKits.TryGetValue(site,out var kit)) kit.Invalidate();
            return point;
        }

        // Read the mounted kit's upper face, including the current tilt and
        // grade. Native levels share the same attachment and outer envelope.
        private static Vector3 Crown(Transform kit,bool reel=false)
        {
            // The shared reel has a valley between its tall end plates.
            // The foreground flange carries this vertex at both levels.
            if (reel) return kit.TransformPoint(new Vector3(0,.51f,-.424f));
            var mesh=kit.GetComponentInChildren<MeshFilter>(true);
            var bounds=mesh.sharedMesh.bounds;
            return mesh.transform.TransformPoint(bounds.center+Vector3.up*bounds.extents.y);
        }

        // A dated discovery authorizes the dry plate, independently of
        // live stock. Never resolve a hidden slot through the public chart.
        internal static bool TryAssay(DuelView view,int id,out (int Seat,int Type,int X,int Y) site)
        {
            site=default;
            return (uint)id<view.Layout.DrySites && RidgeSelection.KnownPosition(view,id,out site);
        }

        internal Vector3? OrePoint(int node,Vector3 from)
        {
            if (perspective==null || !TryAssay(perspective,node,out var deposit) ||
                RidgeSelection.ObservedStock(perspective,node)<=0 || trays[node]==null) return null;
            Transform? nearest=null;
            float range=float.PositiveInfinity;
            for (int i=0;i<Batches;i++)
            {
                var load=loads[node,i];
                if (!load.gameObject.activeInHierarchy) continue;
                float d=(load.position-from).sqrMagnitude;
                if (d>=range) continue;
                nearest=load;
                range=d;
            }
            // Pickup marks the lifting height over the centre of the batch.
            // The highest shared alloy chip and the rim of the rare sample
            // are off-axis, at these local offsets on all three native levels.
            if (nearest==null) return null;
            var pickup=nearest.Find("Pickup");
            if (pickup==null) return null;
            return pickup.TransformPoint(RidgeLayout.IsRare(deposit.Type)
                ? new Vector3(-.309f,-.035f,-.08f) : new Vector3(-.09157f,0,.02639f));
        }

        internal Vector3? CablePoint(DuelView view,int id)
        {
            if (wreckReport!=view) return null;
            int slot=0;
            foreach (var w in view.Wrecks)
            {
                if (w.Amount<=0 && !w.Reusable) continue;
                if (w.Id==id) return slot<visibleWrecks ? remains[slot]?.Cable : null;
                slot++;
            }
            return null;
        }

        internal Vector3? WorkPoint(Contact unit,bool network) =>
            buildings.TryGetValue(unit.Id,out var site) && unit.SameSighting(site.Observed)
                ? site.WorkPoint(network) : null;

        private static Transform Child(Transform parent, string label)
        {
            // The main and water cameras see layer 8. Static probe bakes do not.
            var item = new GameObject(label) { layer = 8 };
            item.transform.SetParent(parent, false);
            return item.transform;
        }

        private static void Show(Transform item, bool active)
        {
            if (item.gameObject.activeSelf != active) item.gameObject.SetActive(active);
        }

        internal RidgeIndustry(Transform parent, RidgeField field, Material foliage)
        {
            ground = field;
            this.foliage = foliage;
            root = Child(parent, "Ridge | service yards");
            Show(root, false);
            works = Resources.Load<Material>("Valley/RidgeWorks")
                ?? throw new InvalidOperationException("Missing RidgeWorks material");
            cuts = new RidgeFootingCuts(root,field.Valley,works);

            // Building and specialist plates fit their navigation footprints.
            var plate = new ValleyMesh();
            plate.Housing(Vector3.down * (PlateDepth * .5f),
                new Vector3(SiteRadius * 2, PlateDepth, RidgeLayout.PadHalfZ * .002f),
                RidgeFootingCuts.Corner, RidgeFootingCuts.Bevel, 0x027a7f80);
            slab = plate.Bake("Ridge | shared loading slab");
        }

        // A row may change from a linked rare yard to a home seam on
        // the next survey. Bind the disclosed material and actual loading
        // direction there. The observer still controls every visible load.
        private void BindTray(RidgeMap map,int i,(int Seat,int Type,int X,int Y) deposit,DuelView? previous)
        {
            bool rare=RidgeLayout.IsRare(deposit.Type);
            if(trays[i]==null || previous==null || !TryAssay(previous,i,out var old) ||
                RidgeLayout.IsRare(old.Type)!=rare)
            {
                if(trays[i]!=null)
                {
                    Show(trays[i].parent,false);
                    var retired=trays[i].parent.gameObject;
                    if(Application.isPlaying) Object.Destroy(retired);
                    else Object.DestroyImmediate(retired);
                }
                var face=Child(root,"Assay face "+i);
                face.gameObject.AddComponent<MeshFilter>();
                face.gameObject.AddComponent<MeshRenderer>().sharedMaterial=works;
                trays[i]=Child(face,"Assay skids");
                for(int j=0;j<Batches;j++)
                    Assay(trays[i], Vector3.right * ((j - 1) * SkidPitch), rare, out loads[i, j]);
            }
            var site=trays[i].parent;
            int courses=SeatAssay(site,map.Scale.DryOre(deposit.Type),AssayBed(map,i));
            assayBases.Bind(site.GetComponent<MeshFilter>(),courses);
            trays[i].localRotation=map.PickupAt(i,RidgeLayout.SlotCount/2).Y<deposit.Y
                ? Quaternion.Euler(0,180,0) : Quaternion.identity;
            // A different order of discovery cannot move an existing load.
            ArrangeLoads(map,i,new System.Random(map.LoadSeed^i));
        }

        // One mesh per fill depth on this survey. Round the buried toe down
        // to the next course. Never stretch the paving, its bevel or local UVs
        // to reach the lowest point of a sloping site.
        internal static int SeatAssay(Transform site,RidgeSize size,(Vector3 Floor,float Depth) bed)
        {
            var fit=RidgeKit.Factor(size);
            float depth=bed.Depth/fit.y;
            if(!(depth>0) || !float.IsFinite(depth)) throw new ArgumentOutOfRangeException(nameof(bed));
            int courses=checked((int)Math.Ceiling((double)depth/PlateDepth));
            site.localScale=fit;
            site.localPosition=bed.Floor;
            return courses;
        }

        internal static ValleyMesh AssayBase(int courses)
        {
            if(courses<1) throw new ArgumentOutOfRangeException(nameof(courses));
            const float end=SiteRadius, side=RidgeLayout.NodeHalfZ*.001f;
            const uint steel=0x424d50, web=0x596467;
            float depth=courses*PlateDepth;
            var bed=new ValleyMesh();
            // A level wearing surface, rolled edge rail and recessed cast wall.
            // The overlaps hide the upper chamfers under the projecting drip edges.
            bed.Housing(Vector3.down*.065f,new Vector3(2*end,.13f,2*side),
                RidgeFootingCuts.Corner,RidgeFootingCuts.Bevel,0x027a7f80);
            bed.Housing(Vector3.down*.174f,new Vector3(2*end-.064f,.116f,2*side-.064f),
                .134f,.012f,steel);
            bed.Housing(Vector3.down*((depth+.21f)*.5f),new Vector3(2*end-.24f,depth-.21f,2*side-.24f),
                .11f,.016f,0x01918e81);
            if(courses==1) return bed;

            // Carry the rail at the actual skid divisions. Tie plates stay on
            // the long faces. The outside bays brace the bank in both axes.
            void Frame(float yaw,float span,float reach,int bays)
            {
                var turn=Quaternion.Euler(0,yaw,0);
                Vector3 At(float u,float drop,float inset)=>turn*new Vector3(u,-drop,reach-inset);
                float edge=span-.30f;
                for(int j=0;j<=bays;j++)
                {
                    float x=j==0 ? -edge : j==bays ? edge : (j-.5f*bays)*SkidPitch;
                    bed.Prism(At(x,(depth+.22f)*.5f,.105f),new Vector3(.124f,depth-.22f,.124f),web,turn);
                    if(bays==1) continue;
                    bed.Prism(At(x,.302f,.057f),new Vector3(.19f,.158f,.066f),steel,turn);
                    bed.Pipe(At(x,.306f,.038f),At(x,.306f,.004f),.034f,0xba9966,6);
                }
                if(courses<3) return;
                float foot=Mathf.Min(depth-.09f,1.80f);
                if(bays==1)
                    bed.Beam(At(-edge,.32f,.105f),At(edge,foot,.105f),.076f,.095f,steel);
                else for(int sign=-1;sign<=1;sign+=2)
                    bed.Beam(At(sign*SkidPitch*.5f,.32f,.105f),At(sign*edge,foot,.105f),.076f,.095f,steel);
            }
            Frame(0,end,side,Batches);
            Frame(180,end,side,Batches);
            Frame(90,side,end,1);
            Frame(-90,side,end,1);
            return bed;
        }

        // MeshFilter does not own its shared mesh. Nothing from a superseded
        // survey remains in the cache, even when two sites reuse their skids.
        internal sealed class AssaySupports
        {
            private readonly Dictionary<int,Mesh> meshes=new();

            internal void Bind(MeshFilter face,int courses)
            {
                if(!meshes.TryGetValue(courses,out var support))
                {
                    support=AssayBase(courses).Bake("Ridge | assay abutment");
                    meshes.Add(courses,support);
                }
                face.sharedMesh=support;
            }

            internal void Clear()
            {
                foreach(var mesh in meshes.Values)
                {
                    if(Application.isPlaying) Object.Destroy(mesh);
                    else Object.DestroyImmediate(mesh);
                }
                meshes.Clear();
            }
        }

        // An assay describes a physical footprint. A deposit index and its
        // geographic bank do not identify an actor or its owner.
        internal static (RidgeSite Footprint,RidgeSize Size) AssayFootprint(RidgeMap map,int node)
        {
            var p=map.Site(node);
            var size=map.Scale.DryOre(p.Type);
            return (new RidgeSite(0,-1,Hull.Worker,p.X,p.Y,size.HalfX,size.HalfY,scale:map.Scale),size);
        }

        // Fit the entire disclosed footprint once, including enclosed ridges
        // between corners. The three loads, pickup sockets, pointer target and
        // stock symbol share the top of this slab. No private state enters it.
        internal static (Vector3 Floor,float Depth) AssayBed(RidgeMap map,int node)
        {
            var (area,size)=AssayFootprint(map,node);
            var range=area.Grade(map);
            var point=RidgeField.World(area.X,area.Y,map.Station);
            point.y=Mathf.Max(map.Grade(area.X,area.Y)*.001f+PadHeight*size.ScaleY,range.High*.001f);
            return (point,Mathf.Max(PlateDepth*size.ScaleY,point.y-range.Low*.001f));
        }

        internal static Bounds AssayBounds(Vector3 floor,RidgeSize size) =>
            new(floor+Vector3.up*(.5f*size.HeightM-PadHeight*size.ScaleY),
                new Vector3(size.WidthM,size.HeightM,size.DepthM));

        internal Bounds OreBounds(RidgeMap map,int node)
        {
            var p=map.Site(node);
            if(map.WetNode(node))
            {
                var size=map.Scale.WetOre;
                var centre=RidgeField.World(p.X,p.Y,map.Station)+Vector3.up*(RidgeFleetView.Water+.5f*size.HeightM);
                return new Bounds(centre,new Vector3(2*WetRadius*size.ScaleX,size.HeightM,2*WetRadius*size.ScaleZ));
            }
            // A retained input sample may outlive the currently posed report.
            var floor=ReferenceEquals(survey,map.Survey) && perspective!=null && perspective.IsPublished &&
                TryAssay(perspective,node,out var bound) && bound==p && trays[node]!=null
                ? trays[node].parent.localPosition : AssayBed(map,node).Floor;
            return AssayBounds(floor,map.Scale.DryOre(p.Type));
        }

        internal enum Exposure { Yard, Wash, Ledge, Split }

        internal static Exposure Outcrop(RidgeMap map,int node)
        {
            var p=map.Site(node);
            if(p.Type<3) return Exposure.Yard;
            if(map.MineralWaterEdge(p.X,p.Y,2*RidgeCoast.DockHalf)) return Exposure.Wash;
            var centre=RidgeField.World(p.X,p.Y,map.Station);
            return map.Geology.Mineral(centre.x,centre.z)>.5 ? Exposure.Split : Exposure.Ledge;
        }

        // Keep each skid inside its surveyed footprint and each load over
        // its own socket. The washed fan, dipping bed and double crest use
        // the same three real loads and empty in the same order. Rare stock
        // stays in its sealed upright drums, on the matching staggered skids.
        private void ArrangeLoads(RidgeMap map,int site,System.Random draw)
        {
            var p=map.Site(site);
            var face=Outcrop(map,site);
            bool rare=RidgeLayout.IsRare(p.Type);
            int first=draw.Next(Batches),step=draw.Next(1,Batches),facing=draw.Next(4);
            int w=map.Scale.DryOre(p.Type).HalfX;
            bool eastHigh=map.Grade(p.X+w,p.Y)>map.Grade(p.X-w,p.Y);
            for(int j=0;j<Batches;j++)
            {
                int shape=(first+j*step)%Batches;
                int turn=(facing+j)%4;
                float twist=(float)draw.NextDouble()*2-1;
                var load=loads[site,j];
                int side=j-1;
                float setback=face switch
                {
                    Exposure.Wash => side==0 ? .23f : -.20f,
                    Exposure.Ledge => (eastHigh ? 1 : -1)*side*.24f,
                    Exposure.Split => side==0 ? -.23f : .18f,
                    _ => 0
                };
                load.parent.parent.localPosition=new Vector3(side*SkidPitch,0,setback);
                float yaw=3*twist;
                var offset=Vector3.zero;
                if(rare)
                {
                    offset.z=(shape-1)*.05f;
                }
                else
                {
                    float width=1,depth=1,height=1;
                    float shift=draw.Next(2)==0 ? -1 : 1;
                    if(shape==0)
                    {
                        width=.84f;
                        depth=.95f;
                        offset.x=shift*.085f;
                    }
                    else if(shape==1)
                    {
                        height=.80f+.045f*twist;
                        yaw=twist;
                    }
                    else
                    {
                        width=.96f;
                        depth=.76f;
                        height=.58f+.05f*twist;
                        offset.z=shift*.13f;
                    }
                    height=face switch
                    {
                        Exposure.Wash => side==0 ? 1 : .36f+.06f*twist,
                        Exposure.Ledge => side==0 ? .69f : side==(eastHigh ? 1 : -1) ? 1 : .34f,
                        Exposure.Split => side==0 ? .31f : 1,
                        _ => height
                    };
                    load.localScale=(turn&1)==0 ? new Vector3(width,height,depth)
                        : new Vector3(1.075f*depth,height,.91f*width);
                }
                load.SetLocalPositionAndRotation(offset,Quaternion.Euler(0,90*turn+yaw,0));
            }
        }

        private static Transform AssayFloor(Transform tray) =>
            tray.Find("Load") ?? throw new InvalidOperationException("Missing assay floor");

        private Transform Assay(Transform parent, Vector3 offset, bool rare, out Transform load)
        {
            var tray = RidgeKit.Place(parent, "AssayTray", offset, works);
            load = RidgeKit.Place(AssayFloor(tray), rare ? "AssayRare" : "AssayAlloy", Vector3.zero, works);
            return tray;
        }

        private Transform Pad(Vector3 ground, string label, int halfX, int halfZ, out Transform basePlate)
        {
            var site = Child(root, label);
            site.localPosition = ground + Vector3.up * PadHeight;
            basePlate = BearingPlate(site,halfX,halfZ);
            return site;
        }

        // Building and specialist slabs share their wet paving.
        internal Transform BearingPlate(Transform site, int halfX, int halfZ)
        {
            var basePlate = Child(site, "Bearing plate");
            basePlate.localScale = new Vector3((float)halfX / RidgeLayout.PadHalfX, 1,
                                               (float)halfZ / RidgeLayout.PadHalfZ);
            basePlate.gameObject.AddComponent<MeshFilter>().sharedMesh = slab;
            basePlate.gameObject.AddComponent<MeshRenderer>().sharedMaterial = works;
            return basePlate;
        }

        private Building Acquire(Contact contact, Side faction)
        {
            // Keep each occupant’s native kit and LOD groups together.
            for (int i = idle.Count - 1; i >= 0; i--)
            {
                var candidate = idle[i];
                if (candidate.Seat != contact.Seat || candidate.Faction != faction || candidate.Kind != contact.Kind)
                    continue;
                idle.RemoveAt(i);
                return candidate;
            }
            return Create(contact,faction,lifts.Scale);
        }

        private Building Create(Contact contact,Side faction,RidgeScaleSnapshot scale)
        {
            var shape = new RidgeSite(contact);
            var plate = Pad(Vector3.zero, "Foundation", shape.LocalHalfX, shape.LocalHalfY, out var skirt);
            try { return new Building(plate, skirt, faction, contact, works, foliage, lifts, scale); }
            catch
            {
                Show(plate,false);
                lifts.Release(plate);
                Object.Destroy(plate.gameObject);
                throw;
            }
        }

        // A physical replacement comes with a fresh report. Retire every
        // pooled footprint before the next acquisition. Cosmetic replacements
        // stage only changed weapons against the current authorized contacts.
        internal void Replace(RidgeScaleSnapshot scale,DuelView? view)
        {
            var old = lifts.Scale;
            bool physical = old.PhysicalRevision != scale.PhysicalRevision;
            var staged = new Dictionary<int,Building>();
            try
            {
                if (!physical && view != null)
                    foreach (var unit in view.Contacts)
                    {
                        if (!buildings.TryGetValue(unit.Id,out var prior) || prior.Matches(scale)) continue;
                        var current = Create(unit,view.FactionOf(unit.Seat),scale);
                        staged.Add(unit.Id,current);
                        current.Resume(prior,unit,view,ground);
                    }
                lifts.Replace(scale);
            }
            catch
            {
                foreach (var item in staged.Values) item.Remove();
                throw;
            }
            // A lift refresh replaces sharedMesh in place. PickKit captures
            // that pointer once, so discard both the binding and retired BVHs.
            if (physical || !old.Component("Lift-public/entrance").Equals(scale.Component("Lift-public/entrance")))
            {
                foreach (var item in buildings.Values) pickKits.Remove(item);
                foreach (var item in idle) pickKits.Remove(item);
                pickMeshes.Clear();
            }
            if (physical || view == null)
            {
                Show(root,false);
                foreach (var item in buildings.Values) item.Remove();
                buildings.Clear();
                ClearWrecks();
                assayBases.Clear();
                survey = null;
            }
            foreach (var (id,item) in staged)
            {
                buildings[id].Remove();
                buildings[id] = item;
            }
            for (int i=idle.Count-1;i>=0;i--)
                if (physical || !idle[i].Matches(scale))
                {
                    idle[i].Remove();
                    idle.RemoveAt(i);
                }
        }

        private void RetireMissing()
        {
            foreach (var old in buildings.Values)
            {
                old.Hide();
                if (idle.Count < Capacity) idle.Add(old);
                else old.Remove();
            }
            buildings.Clear();
        }

        internal void CollectLights(RidgeField.ObserverLights lights)
        {
            foreach(var site in buildings.Values) lights.Add(site.loadingLight);
        }

        internal void Present(DuelView? view,RidgeMotion.ReportGroups groups)
        {
            cuts.Present(view);
            // A new match may reuse every numerical id from the previous one.
            if (perspective!=null && (view == null || view.Map != Arena.Ridge ||
                !RidgeSelection.SamePerspective(perspective,view) || view.Tick < tick ||
                view.Config.Fog != fog || survey != view.Layout.Survey))
            {
                Show(root, false);
                ClearWrecks();
                RetireMissing();
                perspective=null;
                tick = -1;
            }
            if (view == null || view.Map != Arena.Ridge)
                return;
            if (!ReferenceEquals(survey,view.Layout.Survey))
            {
                ClearWrecks();
                assayBases.Clear();
                survey = view.Layout.Survey;
            }
            var previous=perspective?.IsPublished==true ? perspective : null;
            perspective = view;
            tick = view.Tick;
            fog = view.Config.Fog;
            PresentWrecks(view);

            // Layout.Structures can contain remembered enemy locations.
            // Only today's contacts can create a renderer, lamp or shadow.
            foreach (var u in groups.Industry)
            {
                if (buildings.TryGetValue(u.Id, out var building) && building.Seat==u.Seat && building.Kind==u.Kind &&
                    building.Faction==view.FactionOf(u.Seat))
                    buildings.Remove(u.Id);
                else
                    building = Acquire(u,view.FactionOf(u.Seat));
                building.Present(u, view, ground);
                next.Add(u.Id, building);
            }
            RetireMissing();
            (buildings, next) = (next, buildings);

            for (int i=0;i<trays.Length;i++)
            {
                if (!TryAssay(view,i,out var deposit))
                {
                    if (trays[i]!=null) Show(trays[i].parent,false);
                    continue;
                }
                if (previous==null || !TryAssay(previous,i,out var prior) || prior!=deposit || trays[i]==null)
                    BindTray(view.Layout,i,deposit,previous);
                int left = RidgeSelection.ObservedStock(view,i);
                // A dated report can keep the neutral slab. Live stock and
                // depleted trays require a current observation.
                Show(trays[i].parent,true);
                Show(trays[i], left >= 0);
                if (left < 0) continue;
                int full = view.Layout.Deposit(view.Config,i,view.SeatCount);
                for (int j = 0; j < Batches; j++)
                    Show(loads[i, j], left > 0 && (long)left * Batches > (long)full * j);
            }
            Show(root, true);
        }

        internal Vector3? DamagePoint(Contact target) =>
            buildings.TryGetValue(target.Id,out var site) && target.SameSighting(site.Observed)
                ? site.DamagePoint : null;

        private sealed partial class Building
        {
            // FreightRack's authored origin is below the feet. These same
            // mounts serve the ground rack and the commissioned roof rig.
            private const float RackFeet = RidgeBuildingFit.RackFeet, RackTop = RidgeBuildingFit.RackTop;
            internal readonly Side Faction;
            internal readonly Hull Kind;
            internal readonly int Seat;
            private readonly Transform plate, skirt, site, delivery, frame, fittings;
            internal Transform PickRoot => plate;
            private readonly RidgeCondition condition;
            internal Vector3 DamagePoint => condition.Point;
            private readonly Transform? fieldRack, payOut, receiver, cases, lid;
            private readonly Transform? sampleTray, alloySample, rareSample;
            internal readonly Light? loadingLight;
            internal Contact? Observed { get; private set; }
            private int x, y, heading, buildTime;

            private readonly RidgeBuildingCabin cabins;

            internal bool Matches(RidgeScaleSnapshot scale) => battery == null ||
                fit.Scale.Component(fit.Size.Key + "/gun").Equals(scale.Component(fit.Size.Key + "/gun"));

            internal void Resume(Building old, Contact u, DuelView view, RidgeField field)
            {
                Present(u,view,field);
                if (!u.SameSighting(old.Observed)) return;
                carKnown = old.carKnown;
                liftSeconds = old.liftSeconds;
                lastClock = old.lastClock;
                lastRepair = old.lastRepair;
                repairStart = old.repairStart;
                if (u.BuildTicks == 0)
                {
                    Operate(u,view,field.UnitTime);
                    if (old.battery != null) battery?.Resume(old.battery);
                }
            }

            internal Building(Transform pad, Transform skirt, Side side, Contact u, Material works,
                Material foliage, RidgeBuildingCabin lifts, RidgeScaleSnapshot scale)
            {
                cabins = lifts;
                Faction = side;
                Kind = u.Kind;
                Seat = u.Seat;
                plate = pad;
                this.skirt = skirt;
                bool custodian = side == Side.Custodians;
                bool watch = Kind == Hull.Tower;
                bool office = Kind == Hull.Base;
                site = Child(pad, side + " | " + Kind);
                Show(site, false);
                delivery = Child(site, "Construction delivery");
                frame = Child(site, "Support");
                fittings = Child(site, "Commissioned fittings");
                // The plate already carries the surveyed bearing. Rest in local frame.
                var rest = Quaternion.identity;
                if (watch)
                    RidgeKit.Place(delivery, "QuayReel", Vector3.up * .51f, works);
                else
                    RidgeKit.Place(delivery, "FreightRack", Vector3.down * RackFeet, works);
                string kit = watch ? (custodian ? "WatchPierCU" : "CommandDrumFS") :
                    office ? (custodian ? "CommandArchCU" : "CommandKilnFS") :
                    (custodian ? "DepotCanopyCU" : "DepotCanopyFS");
                var shell = RidgeKit.Place(frame, kit, Vector3.zero, works);
                condition = new RidgeCondition(shell,side);
                fit = new RidgeBuildingFit(side,Kind,scale);
                Assemble(shell, works, foliage, lifts);
                if (office || watch)
                    battery = new Battery(fittings, works, fit, rest);
                if (watch) return;
                if (office)
                {
                    // One inspection tray on the CU sill or the FS rear rack.
                    // These are samples of available stock at the command desk.
                    sampleTray = RidgeKit.Place(fittings, "AssayTray", fit.Sample, works);
                    sampleTray.localScale = Vector3.one * .58f;
                    var shelf = AssayFloor(sampleTray);
                    alloySample = RidgeKit.Place(shelf, "AssayAlloy", Vector3.left * .304f, works);
                    rareSample = RidgeKit.Place(shelf, "AssayRare", Vector3.right * .304f, works);
                    alloySample.localScale = rareSample.localScale = Vector3.one * .46f;
                }
                // The authored amber strip lies at (0,3.12,-1.81). Use the
                // waterfront task-light settings below it, after probe capture.
                var lamp = Child(fittings, "Loading light");
                lamp.localPosition = fit.Lamp;
                // Cast the light past the attendant onto the receiving sill.
                lamp.localRotation = Quaternion.Euler(office && custodian ? 107 : 90, 0, 0);
                var light = loadingLight = lamp.gameObject.AddComponent<Light>();
                light.type = LightType.Spot;
                light.spotAngle = 109;
                light.innerSpotAngle = 60;
                light.range = 4.85f;
                light.intensity = 9.8f;
                light.shadows = LightShadows.None;
                if (!office)
                {
                    // All fittings share the hidden/destroyed site's lifetime.
                    fieldRack = RidgeKit.Place(fittings, "FreightRack", fit.Receiver, works);
                    var mount = Child(fieldRack, "Service bearing");
                    mount.localPosition = Vector3.up * RackTop;
                    // Keep a low skid under a full-size paid fitting.
                    // Child parts use the rigid deck datum, never the flattened rack scale.
                    fieldRack.localScale = fit.SkidScale;
                    mount.localScale = new Vector3(1, 1 / fit.SkidScale.y, 1);
                    payOut = RidgeKit.Place(mount, "QuayReel", Vector3.zero, works);
                    if (custodian)
                    {
                        // CU-U04 field case motif. Cross the closed covers
                        // when the service is active, stow them in line on loss.
                        cases = RidgeKit.Place(mount, "QuayTrough", Vector3.up * .4345f, works);
                        cases.localRotation = Quaternion.Euler(180, 0, 0);
                        lid = RidgeKit.Place(mount, "QuayTrough", Vector3.up * .869f, works);
                    }
                    else
                    {
                        // FS-U02 survey bearing, using the same thin bronze
                        // rim as the scout. No turret or firing socket.
                        receiver = RidgeKit.Place(mount, "QuayReel", Vector3.zero, works);
                        receiver.localScale = fit.ReelScale;
                    }
                    Show(fieldRack, false);
                }
            }

            internal Vector3? Muzzle(long serial, Vector3 aim) => battery?.Fire(serial,aim);

            private void FieldService(DepotState stage, int tick)
            {
                if (fieldRack == null || payOut == null) return;
                var (rack,installing,turning,active)=DepotFittings(stage);
                Show(fieldRack, rack);
                if (!fieldRack.gameObject.activeSelf) return;
                Show(payOut, installing);
                float seconds = (float)tick / Duel.Rate;
                // A stopped install parks the supply reel on its hub. A
                // commissioned but disabled link retains the actual fitting.
                if (installing)
                    payOut.SetLocalPositionAndRotation(turning ? Vector3.up * .51f : new Vector3(-.72f, .58f, 0),
                        turning ? Quaternion.Euler(0, 0, seconds * 80) : Quaternion.Euler(-90, 0, 0));
                if (receiver != null)
                {
                    Show(receiver, !installing);
                    receiver.SetLocalPositionAndRotation(Vector3.up * (active ? .51f * receiver.localScale.y : .58f * receiver.localScale.z),
                        active ? Quaternion.Euler(0, 56 * Mathf.Sin(seconds), 0) : Quaternion.Euler(-90, 0, 0));
                }
                if (cases != null && lid != null)
                {
                    Show(cases, !installing);
                    Show(lid, !installing);
                    lid.localRotation = Quaternion.Euler(180, active ? 90 : 0, 0);
                }
            }

            internal Vector3? WorkPoint(bool network)
            {
                if (!site.gameObject.activeInHierarchy) return null;
                if (delivery.gameObject.activeSelf) return Crown(delivery.GetChild(0),Kind==Hull.Tower);
                if (!fittings.gameObject.activeSelf) return Crown(frame.GetChild(0));
                if (network && fieldRack!=null && fieldRack.gameObject.activeSelf)
                {
                    var fitting=payOut!=null && payOut.gameObject.activeSelf ? payOut : receiver ?? lid;
                    if (fitting!=null && fitting.gameObject.activeInHierarchy)
                        return Crown(fitting,fitting==payOut || fitting==receiver);
                }
                if (loadingLight!=null) return loadingLight.transform.position;
                return battery?.BearingPoint;
            }

            // CU-B01. Keep the planted edges attached to the arch shoulders
            // or canopy, leaving the central turret and field rack unobstructed.
            private static void Garden(Transform parent, Material works, Material foliage, Vector3 seat, float yaw)
            {
                var bed = RidgeKit.Place(parent, "QuayTrough", seat, works);
                bed.localRotation = Quaternion.Euler(0, yaw, 0);
                var plants = RidgeKit.Place(bed, "NurseryTrough", Vector3.up * .432f, foliage);
                // Keep all authored levels through command zoom. Drop
                // only the tiny leaves at survey distance, retaining the rim.
                var group = plants.GetComponent<LODGroup>();
                var levels = group.GetLODs();
                int last = levels.Length - 1;
                float cutoff = last==0 ? .009f : Mathf.Min(.009f,levels[last-1].screenRelativeTransitionHeight*.5f);
                levels[last].screenRelativeTransitionHeight = Mathf.Max(cutoff,levels[last].screenRelativeTransitionHeight);
                group.SetLODs(levels);
            }

            private static void Screen(Transform parent, Vector3 centre, float width, float height, bool rear = false)
            {
                var pane = RidgeKit.Place(parent, rear ? "EastShopGlass" : RidgeGlass.Counter,
                    Vector3.zero, RidgeGlass.Clear);
                var frame = pane.GetComponentInChildren<MeshFilter>(true).sharedMesh.bounds;
                pane.localScale = new Vector3(width / frame.size.x, height / frame.size.y, 1);
                pane.localPosition = centre - Vector3.Scale(frame.center, pane.localScale);
                RidgeGlass.Finish(pane);
            }

            // FS-B01. Stow each dark service cassette flush on the command
            // hip. The depot has room to stand both on their transverse axles.
            internal void Present(Contact u, DuelView view, RidgeField field)
            {
                // The founding HQ may move while choosing a start. A rival
                // can reappear on the same pad with no intervening frame.
                if (!u.SameSighting(Observed) || x != u.X || y != u.Y || heading != u.Heading)
                {
                    x = u.X;
                    y = u.Y;
                    heading = u.Heading;
                    plate.localRotation = Quaternion.Euler(0, heading * .1f, 0);
                    var point = Bearing(view, u, field.Ground(x,y), out float depth);
                    plate.localPosition = point + Vector3.up * PadHeight;
                    var scale = skirt.localScale;
                    scale.y = depth / PlateDepth;
                    skirt.localScale = scale;
                    buildTime = u.BuildTotal > 0 ? u.BuildTotal : Math.Max(u.BuildTicks, view.Config.Duration(u.Kind));
                    carKnown = false;
                    battery?.Reset(view.EffectsThrough);
                }
                Observed = u;
                bool complete = u.BuildTicks == 0;
                condition.Show(u);
                bool assembled = u.BuildTicks <= buildTime / 2;
                Show(delivery, !assembled);
                Show(frame, assembled);
                if (sampleTray != null && alloySample != null && rareSample != null)
                {
                    // Never present a rival's unknown inventory as an empty desk.
                    bool owner = u.Seat == view.Seat;
                    Show(sampleTray, owner);
                    Show(alloySample, owner && view.Stock > 0);
                    Show(rareSample, owner && view.Rare > 0);
                }
                Show(fittings, complete);
                if (Kind == Hull.Depot) FieldService(complete ? u.FieldStage : DepotState.None, view.Tick);
                Show(site, true);
                Show(plate, true);
                if (complete) Operate(u, view, field.UnitTime);
                if (complete && loadingLight != null)
                {
                    // Reuse the existing threshold practical. Only the owner
                    // gets service and garrison state in the seat snapshot.
                    bool on = (u.GridHeld & RidgeGrid.Power) == 0;
                    var color = u.BlockedExit ? new Color(1,.09f,.035f) :
                        u.Evacuating ? new Color(1,.32f,.04f) :
                        u.HoldPost ? new Color(.38f,.74f,1) : new Color(1,.69f,.38f);
                    if (loadingLight.enabled != on) loadingLight.enabled = on;
                    if (loadingLight.color != color) loadingLight.color = color;
                }
            }

            internal void Hide()
            {
                condition.Clear();
                Show(plate, false);
                Observed = null;
            }

            internal void Remove()
            {
                Hide();
                if (upper != null) cabins.Release(plate);
                Object.Destroy(plate.gameObject);
            }
        }

        public void Dispose()
        {
            Show(root, false);
            cuts.Dispose();
            lifts.Dispose();
            Object.Destroy(root.gameObject);
            Object.Destroy(slab);
            assayBases.Clear();
        }
    }
}
