#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Only a current contact may own a shell. A surveyed or remembered
    // shoreline is useful for routing, never permission to light a dock.
    internal sealed partial class RidgeFleetView : IDisposable
    {
        internal const float Water = ValleyFall.Water;
        private const float Deck = (RidgeCoast.BankHeight-RidgeCoast.Water) * .001f;
        private const int LiveLayer = 8;
        private readonly Transform root;
        private readonly Material works, spray;
        // Share one native finish per completion state across all CU
        // terminals. Neither a pooled shell nor a repair can light a peer.
        private Material? terminal,litTerminal;
        private Material TerminalFinish(bool lit=false)
        {
            if (terminal == null)
            {
                terminal = new Material(works) { name = "CU-N01 | tidal enamel" };
                terminal.SetFloat("_TerminalFinish",1);
            }
            if (!lit) return terminal;
            if (litTerminal == null)
            {
                litTerminal = new Material(terminal) { name = "CU-N01 | working lights" };
                litTerminal.SetFloat("_TerminalFinish",2);
            }
            return litTerminal;
        }
        private readonly List<Display> idle = new();
        private readonly Dictionary<(Side,string),Vector3> dockSockets = new();
        private Dictionary<int,Display> live = new(), next = new();
        private readonly Transform?[] shoals = new Transform?[RidgeMap.MaxWaterShoals];
        private readonly bool[] shoalPlaced = new bool[RidgeMap.MaxWaterShoals];
        private DuelView? previous;
        private RidgePresentationFrame priorFrame;
        private RidgeScaleSnapshot scale = RidgeScale.Default;

        internal Vector3? DamagePoint(Contact target) =>
            live.TryGetValue(target.Id,out var hull) && target.SameSighting(hull.Observed)
                ? hull.DamagePoint : null;

        internal static bool Afloat(Hull kind) => kind==Hull.Dock || RidgeStats.Marine(kind);
        internal static float Height(Hull kind) => kind==Hull.Dock ? 1.65f : .60f;
        private static Vector3 Rack(int sign) => new Vector3(sign*6,Deck,-4);
        internal static bool Assembled(Contact c) => c.BuildTicks==0;

        // Extents of the authored waterlines, in local metres. Keep the
        // clearance circle for a turning vessel out of the picking calculation.
        private static RidgeSize Design(Hull kind,bool fs,RidgeScaleSnapshot? scale) =>
            (scale ?? RidgeScale.Default).For(fs ? Side.FarShore : Side.Custodians,kind);
        internal static float HalfLength(Hull kind,bool fs,RidgeScaleSnapshot? scale=null) =>
            Design(kind,fs,scale).DepthM*.5f;

        internal static float Beam(Hull kind,bool fs,RidgeScaleSnapshot? scale=null) =>
            Design(kind,fs,scale).WidthM;

        internal static (int X,int Y) FootprintCentre(RidgeMap map,Contact c) =>
            RidgeExploration.BuildingCentre(map,c.Kind,c.X,c.Y,c.Heading);

        internal static Vector3 Centre(RidgeMap map,Contact c)
        {
            var p=FootprintCentre(map,c);
            return RidgeField.World(p.X,p.Y,map.Station)+Vector3.up*Water;
        }

        internal static float Heading(RidgeMap map,Contact c,float fallback)
        {
            if(c.Kind==Hull.Dock) return c.Heading*.1f;
            return c.FaceX==0 && c.FaceY==0 ? fallback : Mathf.Atan2(c.FaceX,-c.FaceY)*Mathf.Rad2Deg;
        }

        internal static bool Landed(DuelView v,Contact c,Vector3 centre,Quaternion rotation)
        {
            // An accepted departure can still be waiting for the rider on
            // the gate. Keep the gate down until the hull actually backs off.
            ShoreSite site;
            bool moored=RidgeFleet.TryRamp(v.Layout,c.X,c.Y,out site);
            if(!moored || (Centre(v.Layout,c)-centre).sqrMagnitude>=.000004f) return false;
            var n=site.Normal;
            return Vector3.Dot(rotation*Vector3.forward,new Vector3(-(float)n.X,0,(float)n.Y))>.999f;
        }

        private readonly RidgeLocalSettings settings;
        internal RidgeFleetView(Transform parent,RidgeLocalSettings settings)
        {
            this.settings=settings;
            root=Child(parent,"Ridge | observed shipping");
            works=Resources.Load<Material>("Valley/RidgeWorks")
                ?? throw new InvalidOperationException("Missing RidgeWorks material");
            var detail=Resources.Load<Texture2D>("CurrentDetail")
                ?? throw new InvalidOperationException("Missing CurrentDetail texture");
            spray=new Material(Resources.Load<Shader>("RidgeWhitewater")
                ?? throw new InvalidOperationException("Missing RidgeWhitewater shader"));
            spray.SetTexture("_Detail",detail);
            spray.SetFloat("_Waterline",Water);
        }

        private static Transform Child(Transform parent,string name)
        {
            var t=new GameObject(name){layer=LiveLayer}.transform;
            t.SetParent(parent,false);
            return t;
        }

        private static void Show(Transform item,bool on)
        {
            if(item.gameObject.activeSelf!=on) item.gameObject.SetActive(on);
        }

        private static Transform Socket(Transform part,string key)
        {
            var t=part.Find(key) ?? throw new InvalidOperationException($"Missing {part.name}/{key}");
            t.gameObject.layer=LiveLayer;
            return t;
        }

        private Display Take(Hull kind,Side side)
        {
            for(int i=idle.Count-1;i>=0;i--)
            {
                var item=idle[i];
                if(item.Kind!=kind || item.Side!=side) continue;
                idle.RemoveAt(i);
                return item;
            }
            return new Display(this,kind,side);
        }

        private void Retire(Display display)
        {
            display.Hide();
            if(idle.Count<RidgeCapacity.Render.Contacts) idle.Add(display);
            else Release(display.Root.gameObject);
        }

        internal void Clear()
        {
            Array.Clear(leads,0,leads.Length);
            foreach(var d in live.Values) Retire(d);
            live.Clear();
            foreach(var shoal in shoals) if(shoal!=null) Show(shoal,false);
            previous=null;
            priorFrame=default;
        }

        internal void Present(DuelView? v,RidgeMotion motion)
        {
            if(v==null)
            {
                if(previous!=null) Clear();
                return;
            }
            if (scale.PhysicalRevision!=v.Layout.Scale.PhysicalRevision)
            {
                Clear();
                foreach (var retired in idle) Release(retired.Root.gameObject);
                idle.Clear();
                dockSockets.Clear();
                scale = v.Layout.Scale;
            }
            if(previous!=null && (!motion.Frame.Follows(priorFrame) ||
                                  previous.EffectsThrough!=v.EffectsThrough)) Clear();
            foreach(var c in motion.Groups.Fleet)
            {
                var faction=v.FactionOf(c.Seat);
                DuelView? prior=null;
                if(live.TryGetValue(c.Id,out var item))
                {
                    live.Remove(c.Id);
                    if(item.Kind!=c.Kind || item.Side!=faction)
                    {
                        Retire(item);
                        item=Take(c.Kind,faction);
                    }
                    // Reuse the kit, but clear its wake, crew and gun before
                    // moving it to the first pose of a different sighting.
                    else if(!c.SameSighting(item.Observed)) item.Hide();
                    else prior=previous;
                }
                else item=Take(c.Kind,faction);
                item.Present(v,c,motion,prior);
                next.Add(c.Id,item);
            }
            foreach(var d in live.Values) Retire(d);
            live.Clear();
            (live,next)=(next,live);
            PresentShoals(v);
            previous=v;
            priorFrame=motion.Frame;
        }

        // These are exposed crowns above a wet seam. No stock indicator,
        // empty tray, ore or reflection persists once observation ends.
        // Fraction of the surveyed radius along and across a broken vein,
        // horizontal extent and exposed height in native metres. Keep the
        // richest outcrop at the survey pin until the last load is gone.
        private static readonly (float along,float across,float size,float height)[] Outcrops =
        {
            (0,0,1.26f,.239f), (-.77f,.09f,1.08f,.212f), (.79f,-.13f,.96f,.162f),
            (.23f,.75f,.89f,.212f), (-.12f,-.79f,.99f,.188f), (-.57f,.19f,.82f,.115f),
            (.18f,-.07f,.81f,.134f), (.11f,.57f,.74f,.086f), (.66f,-.31f,.68f,.105f)
        };

        internal static Transform BuildReef(Transform parent,int number,Material works)
        {
            var group=Child(parent,"Wet seam "+number);
            for(int j=0;j<Outcrops.Length;j++)
                RidgeKit.Place(group,"MarineOre",Vector3.zero,works);
            return group;
        }

        internal enum Reef { Crescent, Split, Strike }

        // World z runs north. The reef follows the sounding contour with its
        // open side in deeper water. On a flat seabed use the same bedding
        // as the neighbouring cliffs. No ship or private sight enters this pose.
        internal static (Reef Shape,Quaternion Bearing) ReefAt(RidgeMap map,int node)
        {
            var p=map.Site(node);
            var sea=map.Coast;
            var centre=RidgeField.World(p.X,p.Y,map.Station);
            var rock=map.Geology;
            float mineral=(float)rock.Mineral(centre.x,centre.z);
            int r=map.Marine.StandOff;
            int east=sea.Depth(p.X+r,p.Y)-sea.Depth(p.X-r,p.Y);
            int north=sea.Depth(p.X,p.Y-r)-sea.Depth(p.X,p.Y+r);
            bool shelf=east!=0 || north!=0;
            float bearing=shelf ? Mathf.Atan2(east,north) : Mathf.Atan2(-rock.North,rock.East);
            var shape=shelf && mineral<1f/3 ? Reef.Crescent : mineral>2f/3 ? Reef.Split : Reef.Strike;
            return (shape,Quaternion.Euler(0,bearing*Mathf.Rad2Deg,0));
        }

        // Keep one tall crystal at the surveyed pin even at the last load.
        // Low, washed side bars and a tapered ridge are distinct from the
        // two high parallel seams on a mineral-rich contact. Every crown fits
        // the same selectable water ellipse at every native level.
        internal static void PlaceReef(Transform group,RidgeMap map,int site)
        {
            const float rockTip=.599f, bed=.096f;
            var (shape,bearing)=ReefAt(map,site);
            for(int j=0;j<Outcrops.Length;j++)
            {
                var (along,across,size,height)=Outcrops[j];
                if(j>0)
                {
                    float t=(j-1f)/(Outcrops.Length-2);
                    switch(shape)
                    {
                        case Reef.Crescent:
                            float a=(-.50f+t)*Mathf.PI;
                            along=Mathf.Sin(a)*.69f;
                            across=.23f-Mathf.Cos(a)*.78f;
                            size*=1.1f-.36f*t;
                            break;
                        case Reef.Split:
                            along=((j-1)/2-1.5f)*.36f;
                            across=(j%2==0 ? -1:1)*(.32f+.06f*(j%4))+.07f*along;
                            height*=j%2==0 ? 1.08f : .67f;
                            break;
                        case Reef.Strike:
                            along=(j%2==0 ? -1:1)*(.2f+((j-1)/2)*.18f);
                            across*=.36f;
                            height*=1.11f-.57f*t;
                            break;
                    }
                }
                var offset=bearing*new Vector3(along,0,across)*RidgeIndustry.WetRadius;
                var node=group.GetChild(j);
                node.SetLocalPositionAndRotation(offset-Vector3.up*bed,bearing*Quaternion.Euler(0,107*j,0));
                node.localScale=new Vector3(size,(height+bed)/rockTip,.87f*size);
            }
        }

        private void PresentShoals(DuelView v)
        {
            var map=v.Layout;
            // A different chart can share both the index and the reef type
            // of an old seam. Refit even those first revealed after a cut.
            if(previous==null || !previous.IsPublished || !map.SameSurvey(previous.Layout) ||
                !map.SameDeposits(previous.Layout))
                Array.Clear(shoalPlaced,0,shoalPlaced.Length);
            for(int n=0;n<shoals.Length;n++)
            {
                int i=map.DrySites+n;
                var group=shoals[n];
                int left=RidgeSelection.ObservedStock(v,i);
                if(left<=0 || !map.TrySite(i,out var p))
                {
                    shoalPlaced[n]=false;
                    if(group!=null) Show(group,false);
                    continue;
                }
                if(group==null) group=shoals[n]=BuildReef(root,n,works);
                if(!shoalPlaced[n])
                {
                    PlaceReef(group,map,i);
                    group.localScale=RidgeKit.Factor(map.Scale.WetOre);
                    group.position=RidgeField.World(p.X,p.Y,map.Station)+Vector3.up*Water;
                    shoalPlaced[n]=true;
                }
                int full=map.Deposit(v.Config,i,v.SeatCount);
                for(int j=0;j<group.childCount;j++)
                    Show(group.GetChild(j),(long)left*group.childCount>(long)full*j);
                Show(group,true);
            }
        }

        // Freeze the same hull and ramp geometry before the next pose.
        internal bool Hit(DuelView v,Contact c,Ray ray,out float depth,RidgeSelection.History? save=null)
        {
            depth=float.PositiveInfinity;
            if(!Afloat(c.Kind) || c.Health<=0) return false;
            var faction=v.FactionOf(c.Seat);
            var centre=Centre(v.Layout,c);
            var rotation=Quaternion.Euler(0,Heading(v.Layout,c,0),0);
            Display? ferry=null;
            if(previous!=null && RidgeSelection.CanReadPose(previous,v,c) &&
               live.TryGetValue(c.Id,out var ship) && c.SameSighting(ship.Observed) && ship.Side==faction)
            {
                centre=ship.Root.position;
                rotation=ship.Root.rotation;
                if(c.Kind==Hull.Ferry) ferry=ship;
            }
            var inverse=Quaternion.Inverse(rotation);
            var local=new Ray(inverse*(ray.origin-centre),inverse*ray.direction);
            var factor=RidgeKit.Factor(v.Layout.Scale.For(faction,c.Kind));
            float nearest=float.PositiveInfinity;
            void Test(float x,float z,float w,float l,float height)
            {
                float h=height*factor.y;
                var b=new Bounds(new Vector3(x,h*.5f,z),new Vector3(w,h,l));
                if(save!=null) save.Box(centre,inverse,b);
                else if(b.IntersectRay(local,out float t)) nearest=Mathf.Min(nearest,t);
            }
            if(c.Kind==Hull.Dock)
            {
                // Ray down the middle of a slip must select the ship or water,
                // never its enclosing dock. Pier stations are in the lip frame.
                var pier=RidgePier.For(v.Layout.Scale);
                float x=pier.DockHalf*.001f, gap=pier.SlipHalf*.001f;
                float dry=pier.DryLength*.001f, wet=pier.WetLength*.001f;
                float offset=pier.Offset*.001f;
                // Do not give the ramp's open 5 m aisle a full-height hitbox.
                float lane=2.5f*factor.x;
                Test(0,-offset-dry*.5f,2*lane,dry,.762f);
                Test((x+lane)*.5f,-offset-dry*.5f,x-lane,dry,4.5f);
                Test(-(x+lane)*.5f,-offset-dry*.5f,x-lane,dry,4.5f);
                Test((gap+x)*.5f,wet*.5f-offset,x-gap,wet,1.45f);
                Test(-(gap+x)*.5f,wet*.5f-offset,x-gap,wet,1.45f);
            }
            else
            {
                bool fs=faction==Side.FarShore;
                float length=HalfLength(c.Kind,fs,v.Layout.Scale);
                float width=Beam(c.Kind,fs,v.Layout.Scale);
                Test(0,0,width,length*2,1.35f);
                Test(0,-length*.39f,width*.72f,length*.71f,2.7f);
                if(ferry!=null)
                {
                    if(ferry.RampHit(ray,out float t,save))nearest=Mathf.Min(nearest,t);
                }
                else if(c.Kind==Hull.Ferry)
                {
                    float hinge=length-RidgeGangway.Inset*.001f*factor.z;
                    float plate=RidgeGangway.PlateLength*.001f*factor.z;
                    if(Landed(v,c,centre,rotation)) Test(0,hinge+plate*.5f,4*factor.x,plate,Deck+.12f);
                    else Test(0,hinge+.2f*factor.z,4*factor.x,.6f*factor.z,Deck+4);
                }
            }
            depth=nearest;
            return !float.IsPositiveInfinity(depth);
        }

        internal Vector3 Surface(DuelView v,Contact c,Vector3 ground,Vector3 from)
        {
            var rotation=Quaternion.Euler(0,Heading(v.Layout,c,0),0);
            var a=Quaternion.Inverse(rotation)*from;
            a.y=0;
            a.Normalize();
            ground.y=Water;
            var faction=v.FactionOf(c.Seat);
            var factor=RidgeKit.Factor(v.Layout.Scale.For(faction,c.Kind));
            if(c.Kind==Hull.Dock)
            {
                var lip=RidgeField.World(c.X,c.Y,v.Layout.Station)+Vector3.up*Water;
                if(!Assembled(c))
                    return lip+rotation*Vector3.Scale(Rack(a.x<0 ? -1 : 1)+Vector3.up*.5f,factor);
                // A dead-centre shot from offshore meets the apron behind
                // the slip rather than a point suspended in the wet opening.
                string socket="Gangway";
                if(a.z>0 && Mathf.Abs(a.x)>.24f)
                    socket=a.x>0 ? "StarboardFender" : "PortFender";
                else if(Mathf.Abs(a.x)>.35f)
                    socket=a.x>0 ? "StarboardLamp" : "PortLamp";
                if(!dockSockets.TryGetValue((faction,socket),out var local))
                {
                    var model=RidgeKit.RequirePrefab(Kit(c.Kind,faction==Side.FarShore)).transform;
                    dockSockets.Add((faction,socket),local=model.Find(socket).localPosition);
                }
                return lip+rotation*Vector3.Scale(local,factor);
            }
            bool fs=faction==Side.FarShore;
            if(c.Kind==Hull.Skimmer && a.z>Mathf.Abs(a.x))
            {
                // Rill has a deep open intake between the forward pontoons.
                // Beachcomb's wide rake can move; use its fixed bronze pin.
                float side=a.x<0 ? -1 : 1;
                var fitting=fs ? new Vector3(side*1.147f,.92f,1.27f) : new Vector3(side*1.72f,.79f,3.82f);
                return ground+rotation*Vector3.Scale(fitting,factor);
            }
            if(c.Kind==Hull.Cutter && !fs && a.z>Mathf.Abs(a.x))
                return ground+rotation*Vector3.Scale(new Vector3(a.x<0 ? -.87f : .87f,.63f,3.69f),factor);
            float t=Mathf.Max(Mathf.Abs(a.x)*2/Beam(c.Kind,fs,v.Layout.Scale),
                Mathf.Abs(a.z)/HalfLength(c.Kind,fs,v.Layout.Scale));
            return ground+rotation*(Vector3.up*(Height(c.Kind)*factor.y)+(t>.0001f ? a*(.92f/t) : Vector3.zero));
        }

        private static void Release(Object item)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying) { Object.DestroyImmediate(item); return; }
#endif
            Object.Destroy(item);
        }

        public void Dispose()
        {
            if (litTerminal != null) Release(litTerminal);
            if (terminal != null) Release(terminal);
            Release(spray);
            Release(root.gameObject);
        }
    }
}
