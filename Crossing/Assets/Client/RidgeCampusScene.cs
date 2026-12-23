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
        private readonly RidgeCampusArt.RunningGear[] gear=new RidgeCampusArt.RunningGear[RidgeCapacity.PairedSeats];
        private readonly Transform?[] ore=new Transform?[RidgeCapacity.PairedSeats],load=new Transform?[RidgeCapacity.PairedSeats],scar=new Transform?[RidgeCapacity.PairedSeats];
        private readonly (int survey,string revision,int part,int x,int y,int heading,bool scaled,bool mine)?[] poses=
            new (int,string,int,int,int,int,bool,bool)?[RidgeCapacity.PairedSeats];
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
        private static int Part(CampusReport k,bool shop)=>shop?(k.Committed?1:0):k.Independent?4:2;
        internal static Vector3 Fit(int part,bool scaled,RidgeScaleSnapshot? scale=null) => !scaled ? Vector3.one :
            RidgeKit.Factor(part switch
            {
                0 => "FS-Travelling", 1 => "FS-Anchored", 2 => "CU-District",
                3 => "CU-Service", _ => "CU-Plant"
            },scale);

        // Both receiving courts open toward -Z. A CU plant may turn
        // end-for-end. Its 32 x 24 m walls stay aligned with the footprint
        // when the crew works from a side instead of the loading court.
        private static Quaternion Entrance(RidgeMap map,CampusReport k,int seat,int part,(int X,int Y) point)
        {
            if(k.WorldScale)return Quaternion.Euler(0,k.Heading*.1f,0);
            if(!map.FreePlacement || part!=1 && part!=4)return Quaternion.identity;
            var door=k.Door(map,seat);
            if(part==4 && point.X!=door.X)return Quaternion.identity;
            var back=new Vector3(point.X-door.X,0,door.Y-point.Y);
            return back==Vector3.zero?Quaternion.identity:Quaternion.LookRotation(back);
        }

        private const int TrayOffset=2100;
        internal static (int X,int Y) Tray((int X,int Y) source,int heading,RidgeScaleSnapshot? scale=null)
        {
            // Retain the surveyed standing room at the near edge, even
            // when the tray's own length changes. Rotate once in mm.
            var size=(scale ?? RidgeScale.Default).Get("Campus-Ore");
            int offset=TrayOffset+size.HalfY-(size.SourceDepth+1)/2;
            return new RidgeSite(0,0,Hull.Depot,source.X,source.Y,size.HalfX,size.HalfY,heading,true,scale)
                .ToWorld(0,-offset);
        }

        private void PlaceOre(RidgeMap map,int seat,int bank,CampusReport k,(int X,int Y) point)
        {
            if(ore[seat]==null)
            {
                ore[seat]=RidgeKit.Place(root,"AssayTray",Vector3.zero,works);
                var floor=ore[seat]!.Find("Load");
                load[seat]=RidgeKit.Place(floor,"AssayAlloy",Vector3.zero,works);
            }
            var source=k.Ore(map,bank);
            var tray=ore[seat]!;
            tray.localScale=k.WorldScale?RidgeKit.Factor("Campus-Ore",map.Scale):Vector3.one;
            if(k.WorldScale)
            {
                // The stand and tray are collinear in the shop frame. Using
                // the signs of both axes would lengthen a diagonal by sqrt(2).
                var facing=Quaternion.Euler(0,k.Heading*.1f,0);
                tray.SetLocalPositionAndRotation(Ground(map,Tray(source,k.Heading,map.Scale)),facing);
                return;
            }
            // Keep the worker's pickup point open on whichever cardinal
            // side the accepted site supplies. Ground the skid at its feet.
            int dx=map.FreePlacement?Math.Sign(source.X-point.X):0;
            int dy=map.FreePlacement?Math.Sign(source.Y-point.Y):-1;
            var feet=map.FreePlacement ? Ground(map,(source.X+TrayOffset*dx,source.Y+TrayOffset*dy))
                : Ground(map,source)+Vector3.forward*(TrayOffset*.001f);
            var outward=new Vector3(dx,0,-dy);
            tray.SetLocalPositionAndRotation(feet,
                outward==Vector3.zero?Quaternion.identity:Quaternion.LookRotation(outward));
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
            if(view==null || view.SeatCount!=RidgeCapacity.PairedSeats || view.HomeWorks.Phase==SitePhase.None)
            {
                foreach(var train in gear)train.Report(0,-1,SitePhase.None,Vector3.zero);
                Array.Clear(poses,0,poses.Length);
                Show(root,false);
                return;
            }
            Show(root,true);
            var map=view.Layout;
            if (scale.PhysicalRevision != map.Scale.PhysicalRevision)
            {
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
                    gear[s].Report(view.Tick,view.Seat,SitePhase.None,Vector3.zero);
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
                var pose=(survey:map.Fingerprint,revision:map.Scale.PhysicalRevision,part,x:point.X,y:point.Y,heading:k.Heading,scaled:k.WorldScale,mine);
                if(poses[s]!=pose)
                {
                    var floor=Ground(map,point);
                    // The unscaled 180 mm kerb embeds at the uphill edge.
                    // Ground the free-standing slab at the lowest corner.
                    if(map.FreePlacement && part!=0)
                        floor.y=k.Footprint(s,shop?Side.FarShore:Side.Custodians).Grade(map).Low*.001f;
                    RidgeSpecialistFit.Resize(host,Fit(part,k.WorldScale,map.Scale));
                    host.SetLocalPositionAndRotation(floor,Entrance(map,k,bank,part,point));
                    if(linked)
                    {
                        var service=Shape(s,3);
                        RidgeSpecialistFit.Resize(service,Fit(3,k.WorldScale,map.Scale));
                        service.localPosition=Ground(map,map.Campus(bank,3));
                    }
                    if(mine)PlaceOre(map,s,bank,k,point);
                    poses[s]=pose;
                }
                if(part==0)
                {
                    if(map.FreePlacement)gear[s].Observe(view.Tick,view.Seat,k.Phase,point,k.Heading,host.localScale,k.WorldScale);
                    else
                    {
                        var a=map.Campus(bank,0);var b=map.Campus(bank,1);
                        gear[s].Report(view.Tick,view.Seat,k.Phase,new Vector3(b.X-a.X,0,a.Y-b.Y));
                    }
                }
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
        // A mouse-up checks published, active renderer bounds only. This uses
        // the same transformed meshes at both LODs, with no simulation collider.
        internal bool Pick(DuelView view,Ray ray,RidgeSelection.History? save=null)
        {
            if(view.SeatCount!=RidgeCapacity.PairedSeats || view.HomeWorks.Phase==SitePhase.None || !root.gameObject.activeInHierarchy) return false;
            for(int seat=0;seat<view.SeatCount;seat++)
            {
                var report=view.WorksFor(seat);
                if(report.Phase==SitePhase.None)continue;
                int current=Part(report,view.FactionOf(seat)==Side.FarShore);
                if(poses[seat] is not { } shown || shown.survey!=view.Layout.Fingerprint || shown.revision!=view.Layout.Scale.PhysicalRevision ||
                    shown.part!=current || shown.scaled!=report.WorldScale)continue;
                // A moving report can arrive before the next rendered frame.
                // Pick the published kit at the position the player can see.
                if(report.Phase!=SitePhase.Moving && (shown.heading!=report.Heading ||
                    (current!=0 || report.WorldScale) && (shown.x,shown.y)!=report.Point(view.Layout,view.BankOf(seat))))continue;
                for(int i=0;i<5;i++)
                {
                    if(i!=current && !(i==3 && current==2))continue;
                    if(!(shapes[seat,i] is Transform site) || !site.gameObject.activeInHierarchy)continue;
                    foreach(var r in parts[seat,i]!)
                        if(save!=null) save.Part(r,report.WorldScale,seat);
                        else if(RidgeSpecialistFit.Hit(r,ray,report.WorldScale,out float d) && d>0)return true;
                }
            }
            return false;
        }
        public void Dispose()=>Object.Destroy(root.gameObject);
    }
}
