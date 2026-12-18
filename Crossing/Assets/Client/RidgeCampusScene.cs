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
        private readonly Renderer[,][] parts=new Renderer[2,5][];
        private readonly Transform?[,] shapes=new Transform?[2,5];
        private readonly RidgeCampusArt.RunningGear[] gear={new(),new()};
        private readonly Transform?[] ore=new Transform?[2],load=new Transform?[2],scar=new Transform?[2];
        internal RidgeCampusScene(Transform parent,Material works)
        {
            this.works=works;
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
        internal void Present(DuelView? view)
        {
            if(view==null || view.HomeWorks.Phase==SitePhase.None)
            {
                foreach(var train in gear)train.Report(0,-1,SitePhase.None,Vector3.zero);
                Show(root,false);
                return;
            }
            Show(root,true);
            var map=view.Layout;
            for(int s=0;s<2;s++)
            {
                bool own=s==view.Seat;
                var k=own?view.HomeWorks:view.AwayWorks;
                bool shop=(own?view.Own:view.Rival)==Side.FarShore;
                bool visible=k.Phase!=SitePhase.None;
                int part=shop?(k.Committed?1:0):k.Independent?4:2;
                bool linked=part==2 && visible;
                if(!visible || part!=0)gear[s].Report(view.Tick,view.Seat,SitePhase.None,Vector3.zero);
                for(int j=0;j<5;j++)
                    Show(shapes[s,j],visible && (part==j || j==3 && linked));
                bool mine=own && shop && k.Committed;
                Show(ore[s],mine);
                bool offline=k.Phase==SitePhase.Disabled || k.Phase==SitePhase.Rebuilding;
                Show(scar[s],offline);
                if(!visible)continue;
                var host=Shape(s,part);
                var basePoint=Ground(map,k.Point(map,s));
                host.localPosition=basePoint;
                if(part==0)
                {
                    // Both public berths give the lane axis. Target is an
                    // owner-only order and is deliberately never consulted.
                    var a=map.Campus(s,0);var b=map.Campus(s,1);
                    gear[s].Report(view.Tick,view.Seat,k.Phase,new Vector3(b.X-a.X,0,a.Y-b.Y));
                }
                if(linked)Shape(s,3).localPosition=Ground(map,map.Campus(s,3));
                if(mine)
                {
                    if(ore[s]==null)
                    {
                        ore[s]=RidgeKit.Place(root,"AssayTray",Vector3.zero,works);
                        var floor=ore[s]!.Find("Load");
                        load[s]=RidgeKit.Place(floor,"AssayAlloy",Vector3.zero,works);
                    }
                    ore[s]!.localPosition=Ground(map,k.Ore(map,s))+Vector3.forward*2.1f;
                    Show(load[s],k.Rack>0);
                }
                if(offline)
                {
                    if(scar[s]==null)scar[s]=RidgeKit.Place(root,"FreightRack",Vector3.zero,works);
                    scar[s]!.localPosition=basePoint-Vector3.forward*(k.Depth(shop?Side.FarShore:Side.Custodians)*.0005f+1);
                }
            }
        }
        // A mouse-up checks published, active renderer bounds only. This uses
        // the same transformed meshes at both LODs, with no simulation collider.
        internal bool Pick(DuelView view,Ray ray)
        {
            if(view.HomeWorks.Phase==SitePhase.None || !root.gameObject.activeInHierarchy) return false;
            for(int seat=0;seat<2;seat++)
            {
                var report=seat==view.Seat?view.HomeWorks:view.AwayWorks;
                if(report.Phase==SitePhase.None)continue;
                for(int i=0;i<5;i++)
                {
                    if(!(shapes[seat,i] is Transform site) || !site.gameObject.activeInHierarchy)continue;
                    foreach(var r in parts[seat,i]!)
                        if(r.enabled && r.gameObject.activeInHierarchy && r.bounds.IntersectRay(ray,out float d) && d>0)return true;
                }
            }
            return false;
        }
        public void Dispose()=>Object.Destroy(root.gameObject);
    }
}
