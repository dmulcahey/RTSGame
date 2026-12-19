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
        internal const float Water = RidgeCoast.Water * .001f;
        private const float Deck = (RidgeCoast.BankHeight-RidgeCoast.Water) * .001f;
        private const int Mid = (RidgeCoast.WetLength-RidgeCoast.DryLength)/2;
        private const float Offset = Mid * .001f;
        private const int LiveLayer = 8;
        private readonly Transform root;
        private readonly Material works, spray;
        private readonly List<Display> idle = new();
        private readonly Dictionary<(Side,string),Vector3> dockSockets = new();
        private Dictionary<int,Display> live = new(), next = new();
        private readonly Transform?[] shoals = new Transform?[RidgeCoast.ShoalCount];
        private DuelView? previous;

        internal Vector3? DamagePoint(Contact target) =>
            live.TryGetValue(target.Id,out var hull) && hull.Owner==target.Seat && hull.Kind==target.Kind
                ? hull.DamagePoint : null;

        internal static bool Afloat(Hull kind) => kind==Hull.Dock || RidgeStats.Marine(kind);
        internal static float Height(Hull kind) => kind==Hull.Dock ? 1.65f : .60f;
        private static Vector3 Rack(int sign) => new Vector3(sign*6,Deck,-4);
        internal static bool Assembled(DuelView v,Contact c) =>
            c.BuildTicks==0 || (v.Reports(c) && c.BuildTotal>0 && c.BuildTicks<=c.BuildTotal/2);

        // Extents of the authored waterlines, in local metres. Keep the
        // clearance circle for a turning vessel out of the picking calculation.
        internal static float HalfLength(Hull kind, bool fs) => kind switch
        {
            Hull.Dock => (RidgeCoast.WetLength+RidgeCoast.DryLength)*.0005f,
            Hull.Skimmer => 5,
            Hull.Cutter => 5.75f,
            _ => fs ? 8 : RidgeCoast.HullLength*.0005f
        };

        internal static float Beam(Hull kind,bool fs) => kind switch
        {
            Hull.Dock => RidgeCoast.DockHalf*.002f,
            Hull.Skimmer => 4.6f,
            Hull.Cutter => 4,
            _ => fs ? 7 : RidgeCoast.HullBeam*.001f
        };

        internal static (int X,int Y) FootprintCentre(RidgeMap map,Contact c) =>
            c.Kind==Hull.Dock && map.Coast is RidgeCoast coast && coast.TryDock(c.X,c.Y,out var site)
                ? site.At(Mid) : (c.X,c.Y);

        internal static Vector3 Centre(RidgeMap map,Contact c)
        {
            var p=FootprintCentre(map,c);
            return RidgeField.World(p.X,p.Y,map.Station)+Vector3.up*Water;
        }

        internal static float Heading(RidgeMap map,Contact c,float fallback)
        {
            if(c.Kind==Hull.Dock && map.Coast is RidgeCoast coast && coast.TryDock(c.X,c.Y,out var shore))
                return Mathf.Atan2(shore.DX,-shore.DY)*Mathf.Rad2Deg;
            return c.FaceX==0 && c.FaceY==0 ? fallback : Mathf.Atan2(c.FaceX,-c.FaceY)*Mathf.Rad2Deg;
        }

        internal static bool Landed(DuelView v,Contact c,Vector3 centre,Quaternion rotation) =>
            RidgeOrders.AtRamp(v,c,out var site) && (Centre(v.Layout,c)-centre).sqrMagnitude<.000004f &&
            Vector3.Dot(rotation*Vector3.forward,new Vector3(-site.DX,0,site.DY))>.999f;

        internal RidgeFleetView(Transform parent)
        {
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
            if(idle.Count<RidgeSiting.MaxContacts) idle.Add(display);
            else Object.Destroy(display.Root.gameObject);
        }

        internal void Clear()
        {
            foreach(var d in live.Values) Retire(d);
            live.Clear();
            foreach(var shoal in shoals) if(shoal!=null) Show(shoal,false);
            previous=null;
        }

        internal void Present(DuelView? v,RidgeMotion motion)
        {
            if(v==null || !v.Layout.Coastal)
            {
                if(previous!=null) Clear();
                return;
            }
            if(previous!=null && (motion.NewSession || previous.Layout.Survey!=v.Layout.Survey ||
                                  previous.PublicAudience!=v.PublicAudience || previous.Seat!=v.Seat ||
                                  previous.EffectsThrough!=v.EffectsThrough)) Clear();
            foreach(var c in v.Units)
            {
                if(!Afloat(c.Kind) || c.Health<=0) continue;
                var faction=c.Seat==v.Seat ? v.Own : v.Rival;
                if(live.TryGetValue(c.Id,out var item))
                {
                    live.Remove(c.Id);
                    if(item.Kind!=c.Kind || item.Side!=faction || item.Owner!=c.Seat)
                    {
                        Retire(item);
                        item=Take(c.Kind,faction);
                    }
                }
                else item=Take(c.Kind,faction);
                item.Present(v,c,motion,previous);
                next.Add(c.Id,item);
            }
            foreach(var d in live.Values) Retire(d);
            live.Clear();
            (live,next)=(next,live);
            PresentShoals(v);
            previous=v;
        }

        // These are exposed crowns above a wet seam. No stock indicator,
        // empty tray, ore or reflection persists once observation ends.
        private void PresentShoals(DuelView v)
        {
            var map=v.Layout;
            for(int n=0;n<shoals.Length;n++)
            {
                int i=map.DrySites+n;
                var group=shoals[n];
                if(i>=map.SiteTotal || !map.WetNode(i) || !v.Observed(i) ||
                   !RidgeSelection.KnownNode(v,i) || v.Remaining[i]<=0)
                {
                    if(group!=null) Show(group,false);
                    continue;
                }
                if(group==null)
                {
                    group=shoals[n]=Child(root,"Wet seam "+n);
                    // A boat stops on the seam centre. Keep the crowns fixed
                    // around the working reach of its rake rather than moving
                    // a pile out from under the bow when the boat arrives.
                    const int clusters=9;
                    for(int j=0;j<clusters;j++)
                    {
                        var direction=Quaternion.Euler(0,(j*135+37*n)%360,0)*Vector3.forward;
                        float distance=j==0 ? 0 : RidgeIndustry.WetRadius-.70f-(j%3)*.09f;
                        var node=RidgeKit.Place(group,"MarineOre",direction*distance+Vector3.down*.36f,works);
                        node.localRotation=Quaternion.Euler(0,121*j+37*n,0);
                    }
                }
                var p=map.Site(i);
                group.position=RidgeField.World(p.X,p.Y,map.Station)+Vector3.up*Water;
                int full=map.Deposit(v.Config,i);
                for(int j=0;j<group.childCount;j++)
                    Show(group.GetChild(j),(long)v.Remaining[i]*group.childCount>(long)full*j);
                Show(group,true);
            }
        }

        // Match the rendered pose, including the two interpolation samples,
        // but allow a newly authorized ship to be picked before its first render.
        internal bool Hit(DuelView v,Contact c,Ray ray,out float depth)
        {
            depth=float.PositiveInfinity;
            if(!Afloat(c.Kind) || c.Health<=0) return false;
            var faction=c.Seat==v.Seat ? v.Own : v.Rival;
            var centre=Centre(v.Layout,c);
            var rotation=Quaternion.Euler(0,Heading(v.Layout,c,0),0);
            Display? ferry=null;
            if(previous!=null && previous.Seat==v.Seat && previous.Own==v.Own && previous.PublicAudience==v.PublicAudience &&
               live.TryGetValue(c.Id,out var ship) && ship.Kind==c.Kind && ship.Side==faction)
            {
                centre=ship.Root.position;
                rotation=ship.Root.rotation;
                if(c.Kind==Hull.Ferry) ferry=ship;
            }
            var inverse=Quaternion.Inverse(rotation);
            var local=new Ray(inverse*(ray.origin-centre),inverse*ray.direction);
            float nearest=float.PositiveInfinity;
            void Test(float x,float z,float w,float l,float height)
            {
                var b=new Bounds(new Vector3(x,height*.5f,z),new Vector3(w,height,l));
                if(b.IntersectRay(local,out float t)) nearest=Mathf.Min(nearest,t);
            }
            if(c.Kind==Hull.Dock)
            {
                // Ray down the middle of a slip must select the ship or water,
                // never its enclosing dock. Pier stations are in the lip frame.
                const float x=RidgeCoast.DockHalf*.001f, gap=RidgeCoast.SlipHalf*.001f;
                const float dry=RidgeCoast.DryLength*.001f, wet=RidgeCoast.WetLength*.001f;
                // Do not give the ramp's open 5 m aisle a full-height hitbox.
                const float lane=2.5f;
                Test(0,-Offset-dry*.5f,2*lane,dry,.762f);
                Test((x+lane)*.5f,-Offset-dry*.5f,x-lane,dry,4.5f);
                Test(-(x+lane)*.5f,-Offset-dry*.5f,x-lane,dry,4.5f);
                Test((gap+x)*.5f,wet*.5f-Offset,x-gap,wet,1.45f);
                Test(-(gap+x)*.5f,wet*.5f-Offset,x-gap,wet,1.45f);
            }
            else
            {
                bool fs=faction==Side.FarShore;
                float length=HalfLength(c.Kind,fs);
                Test(0,0,Beam(c.Kind,fs),length*2,1.35f);
                Test(0,-length*.39f,Beam(c.Kind,fs)*.72f,length*.71f,2.7f);
                if(ferry!=null)
                {
                    if(ferry.RampHit(ray,out float t))nearest=Mathf.Min(nearest,t);
                }
                else if(c.Kind==Hull.Ferry)
                {
                    float hinge=length-1;
                    if(Landed(v,c,centre,rotation)) Test(0,hinge+2,4,4,Deck+.12f);
                    else Test(0,hinge+.2f,4,.6f,Deck+4);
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
            if(c.Kind==Hull.Dock)
            {
                var lip=RidgeField.World(c.X,c.Y,v.Layout.Station)+Vector3.up*Water;
                if(!Assembled(v,c))
                    return lip+rotation*(Rack(a.x<0 ? -1 : 1)+Vector3.up*.5f);
                // A dead-centre shot from offshore meets the apron behind
                // the slip rather than a point suspended in the wet opening.
                var side=c.Seat==v.Seat ? v.Own : v.Rival;
                string socket="Gangway";
                if(a.z>0 && Mathf.Abs(a.x)>.24f)
                    socket=a.x>0 ? "StarboardFender" : "PortFender";
                else if(Mathf.Abs(a.x)>.35f)
                    socket=a.x>0 ? "StarboardLamp" : "PortLamp";
                if(!dockSockets.TryGetValue((side,socket),out var local))
                {
                    var model=RidgeKit.RequirePrefab(Kit(c.Kind,side==Side.FarShore)).transform;
                    dockSockets.Add((side,socket),local=model.Find(socket).localPosition);
                }
                return lip+rotation*local;
            }
            bool fs=(c.Seat==v.Seat ? v.Own : v.Rival)==Side.FarShore;
            if(c.Kind==Hull.Skimmer && a.z>Mathf.Abs(a.x))
            {
                // Rill has a deep open intake between the forward pontoons.
                // Beachcomb's wide rake can move; use its fixed bronze pin.
                float side=a.x<0 ? -1 : 1;
                var fitting=fs ? new Vector3(side*1.147f,.92f,1.27f) : new Vector3(side*1.72f,.79f,3.82f);
                return ground+rotation*fitting;
            }
            if(c.Kind==Hull.Cutter && !fs && a.z>Mathf.Abs(a.x))
                return ground+rotation*new Vector3(a.x<0 ? -.87f : .87f,.63f,3.69f);
            float t=Mathf.Max(Mathf.Abs(a.x)*2/Beam(c.Kind,fs),Mathf.Abs(a.z)/HalfLength(c.Kind,fs));
            return ground+rotation*(Vector3.up*Height(c.Kind)+(t>.0001f ? a*(.92f/t) : Vector3.zero));
        }

        public void Dispose()
        {
            Object.Destroy(spray);
            Object.Destroy(root.gameObject);
        }
    }
}
