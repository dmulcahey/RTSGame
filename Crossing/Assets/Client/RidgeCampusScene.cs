#nullable enable
using System;
using UnityEngine;
using Object=UnityEngine.Object;

namespace Crossing
{
    // No new capture layer. A disappearing report retires every descendant,
    // including the glass, shutters, roof shadow and river-facing geometry.
    internal sealed partial class RidgeCampusScene : IDisposable
    {
        private readonly Transform root;
        private readonly Material works;
        private readonly Renderer[,][] parts=new Renderer[RidgeCapacity.PairedSeats,5][];
        private readonly Transform?[,] shapes=new Transform?[RidgeCapacity.PairedSeats,5];
        private readonly RidgeIndustry.PickKit?[,] roofs=new RidgeIndustry.PickKit?[RidgeCapacity.PairedSeats,5];
        private readonly System.Collections.Generic.Dictionary<Mesh,RidgeIndustry.PickMesh> surfaces=new();
        private readonly RidgeCampusArt.RunningGear[] gear=new RidgeCampusArt.RunningGear[RidgeCapacity.PairedSeats];
        private readonly Transform?[] ore=new Transform?[RidgeCapacity.PairedSeats],load=new Transform?[RidgeCapacity.PairedSeats],scar=new Transform?[RidgeCapacity.PairedSeats];
        private readonly (int survey,string revision,int part,int x,int y,int heading,bool mine)?[] poses=
            new (int,string,int,int,int,int,bool)?[RidgeCapacity.PairedSeats];
        private bool fog;
        private RidgeScaleSnapshot scale=RidgeScale.Default;
        internal RidgeCampusScene(Transform parent,Material works)
        {
            this.works=works;
            for(int i=0;i<gear.Length;i++) gear[i]=new RidgeCampusArt.RunningGear();
            root=new GameObject("Reach | industrial supports"){layer=8}.transform;
            root.SetParent(parent,false);
        }
        private Transform Shape(int seat,int part)
        {
            if(shapes[seat,part] is Transform cached) return cached;
            var t=part switch {
                0=>RidgeCampusArt.Foundry(root,works,false,gear[seat]),
                1=>RidgeCampusArt.Foundry(root,works,true),
                2=>RidgeCampusArt.Terrace(root,works),
                3=>RidgeCampusArt.Service(root,works),
                _=>RidgeCampusArt.Plant(root,works)
            };
            var all=t.GetComponentsInChildren<Renderer>(true);
            foreach(var r in all) r.gameObject.layer=8;
            parts[seat,part]=all;
            return shapes[seat,part]=t;
        }
        private static void Show(Transform? t,bool show)
        {
            if(t!=null && t.gameObject.activeSelf!=show)t.gameObject.SetActive(show);
        }
        private static Vector3 Ground(RidgeMap map,(int X,int Y) p) =>
            RidgeField.World(p.X,p.Y,map.Station)+Vector3.up*(.001f*map.Grade(p.X,p.Y));
        internal static bool Reported(DuelView view) =>
            view.SeatCount==RidgeCapacity.PairedSeats && view.HomeWorks.Phase!=SitePhase.None;

        // The detached main slab sits at its lowest corner on free ground.
        // The service wing has its own datum. Both the kits and their toes
        // consume the same installed pose, never a pending destination.
        internal static Vector3 Foot(RidgeMap map, RidgeSite site, int part)
        {
            if(part==3 || !map.FreePlacement) return Ground(map,(site.X,site.Y));
            return RidgeField.World(site.X,site.Y,map.Station)+Vector3.up*(site.Grade(map).Low*.001f);
        }

        internal static int Part(CampusReport k,bool shop)=>shop?(k.Committed?1:0):k.Independent?4:2;
        internal static Vector3 Fit(int part,RidgeScaleSnapshot? scale=null) =>
            RidgeKit.Factor(part switch
            {
                0 => "FS-Travelling", 1 => "FS-Anchored", 2 => "CU-District",
                3 => "CU-Service", _ => "CU-Plant"
            },scale);

        private const int TrayOffset=2100;
        internal static (int X,int Y) Tray((int X,int Y) source,int heading,RidgeScaleSnapshot? scale=null)
        {
            // Retain the surveyed standing room at the near edge, even
            // when the tray's own length changes. Rotate once in mm.
            var size=(scale ?? RidgeScale.Default).Get("Campus-Ore");
            int offset=TrayOffset+size.HalfY-(size.SourceDepth+1)/2;
            return new RidgeSite(0,0,Hull.Depot,source.X,source.Y,size.HalfX,size.HalfY,heading,scale)
                .ToWorld(0,-offset);
        }

        private void PlaceOre(RidgeMap map,int seat,int bank,CampusReport k)
        {
            if(ore[seat]==null)
            {
                ore[seat]=RidgeKit.Place(root,"AssayTray",Vector3.zero,works);
                var floor=ore[seat]!.Find("Load");
                load[seat]=RidgeKit.Place(floor,"AssayAlloy",Vector3.zero,works);
            }
            var source=k.Ore(map,bank);
            var tray=ore[seat]!;
            tray.localScale=RidgeKit.Factor("Campus-Ore",map.Scale);
            // The stand and tray are collinear in the shop frame. Using
            // the signs of both axes would lengthen a diagonal by sqrt(2).
            var facing=Quaternion.Euler(0,k.Heading*.1f,0);
            tray.SetLocalPositionAndRotation(Ground(map,Tray(source,k.Heading,map.Scale)),facing);
        }

        // The recovery marker was once outside a permanently reserved
        // apron. Keep it inside the actual works when neighbours can build
        // alongside. The kit's feet are 15 mm above its authored origin.
        private static Vector3 RepairStand(int part)=>part switch
        {
            0=>new Vector3(0,-.015f,-10.8f),
            1=>new Vector3(0,.165f,-15.4f),
            2=>new Vector3(4.31f,.165f,-4.68f),
            _=>new Vector3(-4.17f,.165f,-9.85f)
        };

        internal void Present(DuelView? view)
        {
            if(view==null || !Reported(view))
            {
                foreach(var train in gear)train.Reset();
                Array.Clear(poses,0,poses.Length);
                Show(root,false);
                return;
            }
            Show(root,true);
            var map=view.Layout;
            if (scale.PhysicalRevision != map.Scale.PhysicalRevision)
            {
                Array.Clear(roofs,0,roofs.Length);
                surfaces.Clear();
                // Car and shaft share an authored sill. Retire the hierarchy
                // as a unit so an absolute fit cannot compound its old scale.
                for (int seat=0;seat<view.SeatCount;seat++)
                    for (int part=0;part<5;part++)
                    {
                        var old=shapes[seat,part];
                        if (!old) continue;
                        Show(old,false);
                        if (part==0) gear[seat]=new RidgeCampusArt.RunningGear();
                        RidgeSceneClock.Release(old!);
                        Object.Destroy(old!.gameObject);
                        shapes[seat,part]=null;
                        parts[seat,part]=Array.Empty<Renderer>();
                    }
                scale=map.Scale;
                Array.Clear(poses,0,poses.Length);
            }
            for(int s=0;s<view.SeatCount;s++)
            {
                bool own=s==view.Seat;
                int bank=view.BankOf(s);
                var k=view.WorksFor(s);
                bool shop=view.FactionOf(s)==Side.FarShore;
                bool visible=k.Phase!=SitePhase.None;
                // A pending CU crew order leaves the physical terrace and
                // its linked service wing here until the report switches.
                int part=Part(k,shop);
                bool linked=part==2 && visible;
                if(!visible || part!=0 || fog!=view.Config.Fog || poses[s]?.survey!=map.Fingerprint)
                    gear[s].Reset();
                for(int j=0;j<5;j++)
                    Show(shapes[s,j],visible && (part==j || j==3 && linked));
                bool mine=visible && own && shop && k.Committed;
                Show(ore[s],mine);
                bool offline=k.Phase==SitePhase.Disabled || k.Phase==SitePhase.Rebuilding;
                Show(scar[s],offline);
                if(!visible){poses[s]=null;continue;}
                var host=Shape(s,part);
                var point=k.Point(map,bank);
                // Public service-edge queries traverse survey obstacles.
                // Resolve once per actual site, never once per rendered frame.
                var pose=(survey:map.Fingerprint,revision:map.Scale.PhysicalRevision,part,x:point.X,y:point.Y,heading:k.Heading,mine);
                if(poses[s]!=pose)
                {
                    var floor=part==0 ? Ground(map,point) : Foot(map,k.Footprint(s,view.FactionOf(s)),part);
                    RidgeSpecialistFit.Resize(host,Fit(part,map.Scale));
                    host.SetLocalPositionAndRotation(floor,Quaternion.Euler(0,k.Heading*.1f,0));
                    if(linked)
                    {
                        var service=Shape(s,3);
                        RidgeSpecialistFit.Resize(service,Fit(3,map.Scale));
                        service.localPosition=Foot(map,CampusReport.Service(bank,map),3);
                    }
                    if(mine)PlaceOre(map,s,bank,k);
                    poses[s]=pose;
                }
                if(part==0) gear[s].Observe(view.Tick,view.Seat,k.Phase,point,k.Heading,host.localScale);
                if(mine)Show(load[s],k.Rack>0);
                if(offline)
                {
                    if(scar[s]==null)scar[s]=RidgeKit.Place(root,"FreightRack",Vector3.zero,works);
                    var stand=map.FreePlacement?RepairStand(part):
                        Vector3.back*(k.Depth(shop?Side.FarShore:Side.Custodians)*.0005f+1);
                    var facing=host.localRotation;
                    scar[s]!.SetLocalPositionAndRotation(host.localPosition+facing*Vector3.Scale(host.localScale,stand),facing);
                }
            }
            fog=view.Config.Fog;
        }

        internal void Drawing(bool active)=>Show(root,active);

        // Only test the working yard of the requested home. Neither a pending
        // destination nor a stale shape from the other perspective can steer it.
        internal bool Obstructs(DuelView view,int seat,Ray ray,float range,float focal)
        {
            if(!Reported(view) || !root.gameObject.activeInHierarchy ||
               !(view.PublicAudience || seat==view.Seat)) return false;
            var k=view.WorksFor(seat);
            if(k.Phase==SitePhase.None || poses[seat] is not { } pose ||
               pose.survey!=view.Layout.Fingerprint || pose.revision!=view.Layout.Scale.PhysicalRevision ||
               pose.part!=Part(k,view.FactionOf(seat)==Side.FarShore) ||
               (pose.x,pose.y,pose.heading)!=(k.X,k.Y,k.Heading)) return false;
            return Hit(pose.part) || pose.part==2 && Hit(3);

            bool Hit(int part)
            {
                if(shapes[seat,part] is not Transform site || !site.gameObject.activeInHierarchy) return false;
                var kit=roofs[seat,part]??=new RidgeIndustry.PickKit(site,surfaces);
                return kit.Obstructs(ray,range,focal);
            }
        }

        // A mouse-up checks published, active renderer bounds only. This uses
        // the same transformed meshes at both LODs, with no simulation collider.
        internal bool Pick(DuelView view,Ray ray,RidgeSelection.History? save=null)
        {
            if(!Reported(view) || !root.gameObject.activeInHierarchy) return false;
            for(int seat=0;seat<view.SeatCount;seat++)
            {
                var report=view.WorksFor(seat);
                if(report.Phase==SitePhase.None)continue;
                int current=Part(report,view.FactionOf(seat)==Side.FarShore);
                if(poses[seat] is not { } shown || shown.survey!=view.Layout.Fingerprint || shown.revision!=view.Layout.Scale.PhysicalRevision ||
                    shown.part!=current)continue;
                // A moving report can arrive before the next rendered frame.
                // Pick the published kit at the position the player can see.
                if(report.Phase!=SitePhase.Moving && (shown.heading!=report.Heading ||
                    (shown.x,shown.y)!=report.Point(view.Layout,view.BankOf(seat))))continue;
                for(int i=0;i<5;i++)
                {
                    if(i!=current && !(i==3 && current==2))continue;
                    if(!(shapes[seat,i] is Transform site) || !site.gameObject.activeInHierarchy)continue;
                    foreach(var r in parts[seat,i]!)
                        if(save!=null) save.Part(r,seat);
                        else if(RidgeSpecialistFit.Hit(r,ray,out float d) && d>0)return true;
                }
            }
            return false;
        }
        public void Dispose()=>Object.Destroy(root.gameObject);
    }
}
