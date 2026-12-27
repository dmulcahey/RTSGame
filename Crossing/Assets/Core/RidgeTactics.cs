#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Public terrain and public light. A hidden occupant is never an input here.
    public static partial class RidgeTactics
    {
        public const int SensorHeight=600;
        internal const int Phases=4;
        public static int Phase(RidgeConfig c,int tick) =>
            c.WeatherTicks==0 ? 0 : (tick/c.WeatherTicks)%Phases;
        public static int Light(RidgeConfig c,int tick) => PhaseLight(c,Phase(c,tick));
        internal static int PhaseLight(RidgeConfig c,int phase) => phase switch
        {
            1=>c.RainSight, 2=>c.NightSight, 3=>(100+c.NightSight)/2, _=>100
        };
        public static string Sky(int phase)=>phase switch {1=>"Rain",2=>"Night",3=>"Dawn",_=>"Day"};
        public static int Ambient(RidgeConfig c,int tick,int sight) => Lit(sight,Light(c,tick));
        internal static int Lit(int sight,int light) => (sight*light+50)/100;
        public static int Ground(int x) => (int)Math.Round(Level((x-OriginX)*.001f)*1000f);
        private static int Raised(int bonus,int sight,int rise) =>
            sight+(int)(((long)sight*bonus*rise+50L*FirstRise)/(100L*FirstRise));
        internal static int MaximumSight(RidgeConfig c,int sight) => Raised(c.HighSight,sight,FirstRise);
        // Weather and optics have already set the base radius. Height can
        // only extend it, up to one full rise. All readers share the same
        // integer bound and only ambiguous samples need terrain lookups.
        static partial void RangeBuilt();
        public readonly struct SightRange
        {
            private readonly int bonus;
            internal readonly int Radius;
            private readonly long inner, outer;
            public readonly int Limit;
            public SightRange(RidgeConfig config,int radius,bool elevated=true)
            {
                bonus=config.HighSight;
                Radius=radius;
                Limit=elevated ? MaximumSight(config,radius) : radius;
                inner=(long)radius*radius;
                outer=(long)Limit*Limit;
                RangeBuilt();
            }

            public bool Contains(RidgeMap map,int x,int y,int tx,int ty,long distanceSquared) =>
                Contains(map,x,y,tx,ty,distanceSquared,out _);

            internal bool Contains(RidgeMap map,int x,int y,int tx,int ty,long distanceSquared,
                out bool sampled)
            {
                sampled=NeedsGrade(distanceSquared,out bool inside);
                if(!sampled) return inside;
                int reach=Elevated(bonus,map,x,y,tx,ty,Radius);
                return distanceSquared<=(long)reach*reach;
            }

            private bool NeedsGrade(long distanceSquared,out bool inside)
            {
                inside=distanceSquared<=inner;
                return !inside && distanceSquared<=outer;
            }

            // A prepared plane uses the same radial ties and height rule.
            // The caller starts a fresh grade for each exact eye position.
            internal bool Contains(RidgeMap map,int x,int y,long distanceSquared,ref int grade,
                ReadOnlySpan<int> samples,int spot)
            {
                if(!NeedsGrade(distanceSquared,out bool inside)) return inside;
                if(grade==int.MinValue) grade=SightGrade(map,x,y);
                int reach=GradedSight(bonus,grade-samples[spot],Radius);
                return distanceSquared<=(long)reach*reach;
            }
        }

        // A non-extended board uses the original east-west terrain even
        // at a shore. Extended surveys share both endpoint grades with the
        // prepared exploration plane and the observer bounds.
        internal static int SightGrade(RidgeMap map,int x,int y) =>
            map.Extended ? map.Grade(x,y) : Ground(x);

        internal static int GradedSight(RidgeConfig c,int high,int low,int sight) =>
            GradedSight(c.HighSight,high-low,sight);

        private static int GradedSight(int bonus,int rise,int sight) =>
            Raised(bonus,sight,Math.Clamp(rise,0,FirstRise));

        public static int Downhill(RidgeConfig c,int x,int tx,int sight)
        {
            return GradedSight(c,Ground(x),Ground(tx),sight);
        }
        public static int Sight(DuelView v,Contact observer,int tx,int ty) =>
            Elevated(v.Config,v.Layout,observer.X,observer.Y,tx,ty,RidgeAdvance.Sight(v,observer));
        public static int Elevated(RidgeConfig cfg,RidgeMap layout,int x,int y,int tx,int ty,int sight) =>
            Elevated(cfg.HighSight,layout,x,y,tx,ty,sight);
        private static int Elevated(int bonus,RidgeMap layout,int x,int y,int tx,int ty,int sight)
        {
            int rise=SightGrade(layout,x,y)-SightGrade(layout,tx,ty);
            return GradedSight(bonus,rise,sight);
        }
        public static int Sector(int fx,int fy,int x,int y)
        {
            // Dot vs cross avoids classification drift at exactly 45 degrees.
            long dot=(long)fx*x+(long)fy*y, cross=(long)fx*y-(long)fy*x;
            return Math.Abs(dot)<Math.Abs(cross)?0:Math.Sign(dot);
        }
        public static bool CanFace(RidgeMap map,int ox,int oy,int x,int y)
        {
            long dx=x-ox,dy=y-oy;
            return dx*dx+dy*dy>=1000000 && !map.Blocked(x,y);
        }

        // Share one edge test between actual fire and the selected unit's
        // report. Only the authority can consult the live health of a screen.
        internal static int Fringe(RidgeMap map,int edge,Hull kind,int x,int y,Func<int,bool> intact)
        {
            return RidgeStats.Mobile(kind) ? map.WoodedEdge(edge,x,y,intact) : -1;
        }
        // A shot from the exposed side, or from the same edge, has no
        // woodland reduction. Solid obstacles have already stopped the ray.
        internal static bool CrossesEdge(RidgeMap map,int edge,int x,int y,int dx,int dy)
        {
            if(edge<0) return false;
            var p=RidgeFeature.Point(map,edge,x,y);
            return (long)dx*(p.X-x)+(long)dy*(p.Y-y)>0;
        }
        // This describes the current bearing of one visible weapon, never
        // the inferred origin of a previous or redacted impact.
        public static (int Source,int Sector,bool Covered,int Percent) Incoming(DuelView v,Contact target)
        {
            if(target.Seat!=v.Seat || !RidgeStats.Mobile(target.Kind)) return default;
            foreach(var source in v.Units)
            {
                if(!v.Hostile(source.Seat) || source.FiringAt!=target.Id) continue;
                bool Visible(int id)=>id<v.Features.Length && v.Features[id].Seen && v.Features[id].Health>0;
                int Edge(Contact u)=>Fringe(v.Layout,v.Config.EdgeDepth,u.Kind,u.X,u.Y,Visible);
                int x=target.X,y=target.Y,dx=source.X-x,dy=source.Y-y;
                if(v.Layout.WorldScale)
                {
                    var shot=RidgeTargeting.FireLine(v,source,target);
                    dx=shot.X-shot.TX;
                    dy=shot.Y-shot.TY;
                }
                int sector=target.Kind==Hull.Heavy?Sector(target.FaceX,target.FaceY,dx,dy):0;
                int edge=Edge(target);
                bool covered=CrossesEdge(v.Layout,edge,x,y,dx,dy) && Edge(source)!=edge ||
                    RidgeActions.DeployedCover(v,target);
                return (source.Id,sector,covered,v.Config.ProtectionPercent(sector,covered));
            }
            return default;
        }
    }

    public sealed partial class RidgeMap
    {
        // One observer casts many rays into the same small part of a survey.
        // Cull once against its whole reach, then against each segment. All
        // endpoints and wall bounds are integer mm, so strict separation is
        // at least 1 mm, beyond Clear's half-mm margin. Keep touching boxes.
        public sealed class SurveyRays
        {
            private readonly List<int> candidates=new();
            private readonly (int L,int T,int R,int B)[] wall=new (int,int,int,int)[1];
            private readonly RidgeSite[] site=new RidgeSite[1];
            private RidgeMap? map;
            private int x,y,bound;

            public void Begin(RidgeMap layout,int ox,int oy,int radius)
            {
                map=layout;
                x=ox; y=oy; bound=radius;
                candidates.Clear();
                Include(layout.terrain,layout.terrainIndex,0);
                Include(layout.footprints,layout.footprintIndex,layout.terrain.Length);
            }

            private void Include((int L,int T,int R,int B)[] boxes,Battlefield.WallIndex? index,int offset)
            {
                var rows=index==null ? default : new Battlefield.WallIndex.Rows(index,x-bound,y-bound,x+bound,y+bound);
                for(int i=0;i<boxes.Length;i++)
                {
                    if(index!=null && (i=rows.Next())==boxes.Length) break;
                    var w=boxes[i];
                    if(w.L<=x+bound && w.R>=x-bound && w.T<=y+bound && w.B>=y-bound)
                        candidates.Add(offset+i);
                }
            }

            public bool FireLine(int tx,int ty)
            {
                var layout=map ?? throw new InvalidOperationException("Missing survey observer.");
                if(tx<x-bound || tx>x+bound || ty<y-bound || ty>y+bound) return layout.FireLine(x,y,tx,ty);
                int l=Math.Min(x,tx),r=Math.Max(x,tx),t=Math.Min(y,ty),b=Math.Max(y,ty);
                foreach(int i in candidates)
                {
                    int index=i-layout.terrain.Length;
                    var w=index<0 ? layout.terrain[i] : layout.footprints[index];
                    if(w.L>r || w.R<l || w.T>b || w.B<t) continue;
                    // Keep the original endpoint, dock and rotated-site tests
                    // together. Deposits and workyards have no structure row.
                    bool structure=(uint)index<layout.Structures.Length;
                    wall[0]=w;
                    if(structure) site[0]=layout.Structures[index];
                    if(!Battlefield.Clear(wall,x,y,tx,ty,index>=0,structure ? site : null)) return false;
                }
                return layout.GradeClear(x,y,tx,ty);
            }

            public void Clear()
            {
                map=null;
                site[0]=default;
                candidates.Clear();
            }
        }

        // Bench height is monotone in distance from the centre. If the
        // entire line stays on a bench and the end heights differ by less
        // than the sensor height, the higher end bounds every sample.
        private bool ClearsBench(int x,int y,int tx,int ty)
        {
            if(Math.Max(y,ty)>SouthY-ShelfEntry ||
                Coastal && (OnReturn(x) || OnReturn(tx) || Math.Min(y,ty)<=ShelfTop)) return false;
            return !Flanks || Math.Abs(Bench(Math.Abs(x-OriginX))-Bench(Math.Abs(tx-OriginX)))<
                RidgeTactics.SensorHeight;
        }

        // Both endpoints in the water are insufficient. The entire box
        // must use the coastal grade and exclude every island or headland.
        private bool CrossesOpenWater(int x,int y,int tx,int ty)
        {
            if(!Coastal) return false;
            if(Math.Max(y,ty)>ShelfTop && !(OnReturn(x) && OnReturn(tx) && (x<OriginX)==(tx<OriginX)))
                return false;
            return Coast!.OpenWater(Math.Min(x,tx),Math.Min(y,ty),Math.Max(x,tx),Math.Max(y,ty));
        }

        // A straight ray over a piecewise planar shelf can intersect the ground
        // only if an intervening crest reaches it. Keep real solids under fog-off.
        public bool FireLine(int x,int y,int tx,int ty) =>
            Visible(x,y,tx,ty) && GradeClear(x,y,tx,ty);

        private bool GradeClear(int x,int y,int tx,int ty)
        {
            if(Relief) return ReliefClear(x,y,tx,ty);
            if(Extended && (Math.Min(y,ty)<MinY || OnReturn(x) || OnReturn(tx)))
            {
                if(ClearsBench(x,y,tx,ty) || CrossesOpenWater(x,y,tx,ty)) return true;
                // New transition spans are bilinear. Evaluate the two lips
                // exactly and sample the grade between them in both axes.
                int a0=Grade(x,y)+RidgeTactics.SensorHeight, b0=Grade(tx,ty)+RidgeTactics.SensorHeight;
                bool AtPoint(double t)
                {
                    if(t<=0 || t>=1) return true;
                    int px=(int)Math.Round(x+(tx-x)*t), py=(int)Math.Round(y+(ty-y)*t);
                    return Grade(px,py)<a0+(b0-a0)*t;
                }
                if(ty!=y && (!AtPoint((MinY-y)/(double)(ty-y)) ||
                    !AtPoint((SouthY-ShelfEntry-y)/(double)(ty-y)))) return false;
                int steps=Math.Max(Math.Abs(tx-x),Math.Abs(ty-y))/1000+1;
                for(int i=1;i<steps;i++) if(!AtPoint((double)i/steps)) return false;
                return true;
            }
            if(tx<x) (x,tx)=(tx,x);
            // The south slope can only obstruct at an interior crest.
            if(!Between(OriginX-OuterCrest) && !Between(OriginX-InnerCrest) &&
               !Between(OriginX+InnerCrest) && !Between(OriginX+OuterCrest)) return true;
            bool Between(int edge) => edge>x && edge<tx;
            int a=RidgeTactics.Ground(x)+RidgeTactics.SensorHeight;
            int b=RidgeTactics.Ground(tx)+RidgeTactics.SensorHeight;
            bool Pass(int edge) => !Between(edge) ||
                (long)(a-RidgeTactics.Ground(edge))*(tx-x)+(long)(b-a)*(edge-x)>0;
            return Pass(OriginX-OuterCrest) && Pass(OriginX-InnerCrest) &&
                   Pass(OriginX+InnerCrest) && Pass(OriginX+OuterCrest);
        }

        // The public relief is a triangulation. On either side of an
        // edge the difference between ground and ray is linear. Endpoints
        // already clear their own ground, so only interior edges can block.
        private bool ReliefClear(int x,int y,int tx,int ty,int targetDebit=0)
        {
            int west=OriginX-LandMargin,east=OriginX+LandMargin,north=ShelfTop;
            bool outer=Math.Min(x,tx)<west || Math.Max(x,tx)>east ||
                Math.Min(y,ty)<north || Math.Max(y,ty)>Bottom;
            if(outer && CrossesOpenWater(x,y,tx,ty)) return true;
            var grid=ReliefSurface;
            int a=Grade(x,y)+RidgeTactics.SensorHeight,b=Grade(tx,ty)+RidgeTactics.SensorHeight-targetDebit;
            if(Math.Min(a,b)>grid.Maximum) return true;
            // A grazing line can clear both sides of a folded ledge.
            // Use the same clipped dry intervals and wire ties as flight.
            // This also handles any inland span, so do not trace it twice.
            if(outer && Headlands && Coast!.MayCrossRock(x,y,tx,ty))
            {
                var ray=new RidgeFlightSweep.Segment(x,y,a,tx,ty,b);
                return RidgeFlightSweep.Terrain(ray,this,out _)==RidgeFlightSweep.TerrainResult.Clear;
            }
            if(outer && !ClearsCoast(x,y,tx,ty,a,b)) return false;
            if(Math.Max(x,tx)<west || Math.Min(x,tx)>east ||
                Math.Max(y,ty)<north || Math.Min(y,ty)>Bottom) return true;
            int sx=x-grid.Left,sy=y-grid.Top,ex=tx-grid.Left,ey=ty-grid.Top;
            return Edges(sx,ex,sy,ey,0,1) && Edges(sy,ey,sx,ex,1,0) &&
                Edges(sx-sy,ex-ey,sx,ex,1,1);

            // Three families of parallel edges: X, Y and X-Y constant.
            // Parameter n/d is exact. Interpolate along the crossed edge
            // and compare with the ray using the common denominator pitch*d.
            // With signed survey mm (< 1 km per axis), all products fit Int64.
            bool Edges(int u,int end,int v,int finish,int stepX,int stepY)
            {
                const int pitch=ReliefGrid.Pitch;
                int low=Math.Min(u,end),high=Math.Max(u,end);
                // Strict interior multiples, including negative diagonals.
                int first=low>=0 ? low/pitch+1 : (low+1)/pitch;
                int last=high>0 ? (high-1)/pitch : high/pitch-1;
                int d=high-low;
                long span=(long)pitch*d;
                for(int k=first;k<=last;k++)
                {
                    int n=Math.Abs(k*pitch-u);
                    if(outer)
                    {
                        long dx=(long)(tx-x)*n,dy=(long)(ty-y)*n;
                        if(dx<(long)(west-x)*d || dx>(long)(east-x)*d ||
                            dy<(long)(north-y)*d || dy>(long)(Bottom-y)*d) continue;
                    }
                    long along=(long)v*d+(long)(finish-v)*n;
                    int index=(int)(along/span);
                    long fraction=along-index*span;
                    int col=stepX==0 ? k : index;
                    int row=stepY==0 ? k : stepX==0 ? index : index-k;
                    int h=grid.Height(col,row),next=grid.Height(col+stepX,row+stepY);
                    if((long)(a-h)*span+(long)(b-a)*pitch*n<=(long)(next-h)*fraction) return false;
                }
                return true;
            }
        }

        private bool ClearsCoast(int x,int y,int tx,int ty,int a,int b)
        {
            // Canonical direction keeps rounding reversible. A ray starting
            // over water must miss even a grazing dry point until it rises
            // strictly above the top of the bank. Test this prefix against
            // actual shore geometry before sampling the gradual outer slopes.
            if(a>b || a==b && (x>tx || x==tx && y>ty))
                (x,y,tx,ty,a,b)=(tx,ty,x,y,b,a);
            const int waterEye=RidgeCoast.Water+RidgeTactics.SensorHeight;
            if(Coastal && a==waterEye)
            {
                if(b<=RidgeCoast.BankHeight) return !Coast!.IntersectsDry(x,y,tx,ty);
                if(Coast!.IntersectsDry(x,y,tx,ty,RidgeCoast.BankHeight-a,b-a)) return false;
            }
            int dx=tx-x,dy=ty-y;
            bool ClearAt(int n,int d,bool inlet=false)
            {
                if(d<0) { n=-n; d=-d; }
                if(n<=0 || n>=d) return true;
                if(inlet)
                {
                    long offset=(long)(y-ShelfTop)*d+(long)dy*n;
                    if(offset>=0 || offset<=-(long)RidgeCoast.Slope*d) return true;
                }
                int Travel(int delta)=>(int)(((long)delta*n+Math.Sign(delta)*(d/2))/d);
                return (long)(Grade(x+Travel(dx),y+Travel(dy))-a)*d<(long)(b-a)*n;
            }
            int top=ShelfTop;
            if(!ClearAt(top-y,dy) || !ClearAt(OriginX-LandMargin-x,dx) ||
                !ClearAt(OriginX+LandMargin-x,dx)) return false;
            // The inlet walls meet the rising taper above the flat marine
            // apron. A ray can hit a wall between adjacent grade samples.
            if(Coastal && (!ClearAt(OriginX-ThirdHalf-x,dx,true) ||
                !ClearAt(OriginX+ThirdHalf-x,dx,true))) return false;
            // Keep the established sub-metre grade sampling on the outer
            // taper only. Inland crests use exact edges even on a mixed ray.
            int steps=Math.Max(Math.Abs(dx),Math.Abs(dy))/1000+1;
            for(int i=1;i<steps;i++)
            {
                long px=(long)(x-OriginX)*steps+(long)dx*i;
                long py=(long)y*steps+(long)dy*i;
                if(Math.Abs(px)<=(long)LandMargin*steps && py>=(long)top*steps && py<=(long)Bottom*steps)
                    continue;
                if(!ClearAt(i,steps)) return false;
            }
            return true;
        }

        public (int X,int Y) ServicePoint(int bank)
        {
            var p=Cover(bank,1);
            return (p.X+(bank==0?1:-1)*(p.Width+50),p.Y);
        }
    }

    public struct RidgeFeature
    {
        // Preserve both banks' original feature IDs. The estuary appends
        // west/east pairs to the same bounded report and clearing mask.
        public const int PerBank=RidgeMap.Breaks+1, Fixed=RidgeMap.Banks*PerBank,
            Limit=sizeof(ulong)*8, GroveSlots=(Limit-Fixed)/RidgeMap.Banks;
        private const int InlandSlots=8, FirstExtra=Fixed+RidgeMap.Banks*InlandSlots;
        public static int Grove(int bank,int index)=>index<InlandSlots
            ? Fixed+InlandSlots*bank+index : FirstExtra+(index-InlandSlots)*RidgeMap.Banks+bank;
        public static bool IsGrove(int id)=>(uint)(id-Fixed)<Limit-Fixed;
        public static int Bank(int id)=>id<Fixed ? id/PerBank :
            id<FirstExtra ? (id-Fixed)/InlandSlots : (id-FirstExtra)%RidgeMap.Banks;
        public static int GroveIndex(int id)=>id<FirstExtra ? (id-Fixed)%InlandSlots :
            InlandSlots+(id-FirstExtra)/RidgeMap.Banks;
        public static (int X,int Y,int Width,int Depth) Woodlot(RidgeMap map,int id)=>
            map.Grove(Bank(id),GroveIndex(id));
        public static ReadOnlySpan<(int X,int Y,int Width,int Depth)> WoodlotBodies(RidgeMap map,int id)=>
            map.GroveBodies(Bank(id),GroveIndex(id));
        public static bool WoodlotContains(RidgeMap map,int id,int x,int y)
        {
            foreach(var p in WoodlotBodies(map,id))
                if(Math.Abs((long)x-p.X)<=p.Width && Math.Abs((long)y-p.Y)<=p.Depth) return true;
            return false;
        }
        public int Health;
        public bool Seen;
        public static int Service(int bank)=>bank*PerBank+RidgeMap.Breaks;
        public static bool Relay(int id)=>id<Fixed && id%PerBank==RidgeMap.Breaks;
        public static int Strength(RidgeConfig config,int id)=>Relay(id)?config.RelayHealth:config.TreeHealth;
        public static bool Exists(RidgeMap map,int id)=>(uint)id<Limit &&
            (IsGrove(id)? map.Wilds && GroveIndex(id)<map.GroveCount : Relay(id)||id%PerBank<map.CoverCount);
        private static (int X,int Y,int Width,int Depth) CoverBox(RidgeMap map,int id) =>
            IsGrove(id)?Woodlot(map,id):map.Cover(id/PerBank,id%PerBank);

        internal static (int X,int Y,int Rim) Bounds(RidgeMap map,int id)
        {
            if(Relay(id))
            {
                var relay=map.ServicePoint(id/PerBank);
                return (relay.X,relay.Y,0);
            }
            var p=CoverBox(map,id);
            // Point projects the visible face one millimetre beyond cover.
            return (p.X,p.Y,Math.Max(p.Width,p.Depth)+1);
        }

        public static (int X,int Y) Point(RidgeMap map,int id,int x,int y)
        {
            if(Relay(id)) return map.ServicePoint(id/PerBank);
            if(map.Estuary && IsGrove(id)) return map.GrovePoint(id,x,y);
            var p=CoverBox(map,id);
            int dx=x-p.X, dy=y-p.Y;
            int px=Math.Clamp(dx,-p.Width,p.Width),py=Math.Clamp(dy,-p.Depth,p.Depth);
            if(Math.Abs(dx)-p.Width>Math.Abs(dy)-p.Depth) px=(dx>0?1:-1)*(p.Width+1);
            else py=(dy>0?1:-1)*(p.Depth+1);
            return (p.X+px,p.Y+py);
        }
    }

    public sealed partial class Duel
    {
        private readonly int[] siteHits=new int[RidgeFeature.Limit], siteVolley=new int[RidgeFeature.Limit];
        private readonly int[,] witnessed;
        private int FeatureHealth(int id)=>Math.Max(0,RidgeFeature.Strength(Config,id)-siteHits[id]);
        internal bool HasFeature(int id)=>RidgeFeature.Exists(layout,id) &&
            (Participants.Paired || !RidgeFeature.Relay(id));
        private bool MayFireOnFeature(int seat,int id)
        {
            if(!InPlay(seat) || !HasFeature(id)) return false;
            if(!RidgeFeature.Relay(id)) return true;
            for(int owner=0;owner<SeatCount;owner++)
                if(Hostile(seat,owner) && id==RidgeFeature.Service(BankOf(owner))) return true;
            return false;
        }
        private void RetireEvents()
        {
            Array.Copy(shotSerial,retiredEffects,shotSerial.Length);
            if(flights!=null)
                for(int i=0;i<SeatCount;i++) flights.Revoke(i);
        }
        private void SetHull(Unit u,double dx,double dy)
        {
            double divisor=Math.Max(Math.Abs(dx),Math.Abs(dy));
            if(divisor<=0) return;
            u.SetFacing(Round(dx*1000000/divisor),Round(dy*1000000/divisor));
            u.SetJamming(units,false);
        }
        internal static bool Stationary(Work state,bool onRoute) => state==Work.Idle && !onRoute;
        private static bool Stationary(Unit u) => Stationary(u.State,u.Path?.Count>0);
        private bool TacticalOrder(Unit u,Directive order)
        {
            if(order.Action==Maneuver.Face)
            {
                if(u.Kind!=Hull.Heavy || !Stationary(u) ||
                    !RidgeTactics.CanFace(TravelFor(u.Seat),u.MapX,u.MapY,order.X,order.Y)) return false;
                SetHull(u,order.X-u.MapX,order.Y-u.MapY);
                return true;
            }
            if(order.Action==Maneuver.Signal)
            {
                if(u.Kind!=Hull.Scout || !Stationary(u) || u.Emitting==(order.X!=0)) return false;
                u.SetJamming(units,order.X!=0);
                RidgeReviewFire();
                return true;
            }
            int id=order.X;
            if(u.Kind==Hull.Worker) return FellOrder(u,id);
            if(!MayFireOnFeature(u.Seat,id)||!RidgeStats.Mobile(u.Kind)||u.Damage<=0||!Stationary(u)||!HasRound(u)||
                FeatureHealth(id)==0||!SiteReach(u,id,LiveReach(u))) return false;
            ReleaseTask(u);
            RidgeStop(u);
            u.AimSite=id;
            return true;
        }

        private Func<int,bool>? intactEdge;
        private int Fringe(Unit u) => RidgeTactics.Fringe(layout,Config.EdgeDepth,
            u.Kind,u.MapX,u.MapY,intactEdge??=id=>FeatureHealth(id)>0);
        private bool Concealed(Unit u)=>u.Kind==Hull.Scout && !u.Emitting && Stationary(u) && Fringe(u)>=0;
        // Only acknowledge interference from an emitter already detected by
        // this side. A warning must never become a sensor through night fog.
        private int KnownJammer(Unit scout,SurveyCost? cost) => Config.Fog && scout.Kind==Hull.Scout &&
            Stationary(scout) && !scout.Emitting ? Jammer(scout,knownOnly:true,cost:cost) : 0;
        private int Jammer(Unit observer,bool knownOnly=false,SurveyCost? cost=null)
        {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            if(!knownOnly) cost??=RefreshCost;
#endif
            int hostile=HostileMask(observer.Seat);
            for(int owner=0;owner<SeatCount;owner++)
            {
                if((hostile & (1<<owner))==0) continue;
                int jammer=JammerFrom(observer,owner,knownOnly,cost);
                if(jammer!=0) return jammer;
            }
            return 0;
        }
        private int JammerFrom(Unit observer,int owner,bool knownOnly,SurveyCost? cost)
        {
            var sources=units.ForSeat(owner,cost);
            int x=observer.MapX,y=observer.MapY,reach=Config.JamRadius;
            bool Heard(Unit e)
            {
                if(cost!=null) CountQuery(ref cost.Queries.Emitters);
                if(e.Health<=0) return false;
                if(cost!=null) CountQuery(ref cost.Queries.RangeTests);
                if(!RidgeSees(e,x,y,reach)) return false;
                if(!knownOnly) return true;
                // Only the publication writer has just committed the roster
                // selection. The independent direct reader still computes
                // sight. Opening proposals use a different personal map.
                if(cost==null) return RidgeVisible(observer.Seat,e);
                if(layout.FreePlacement && !BothReady)
                {
                    CountQuery(ref cost.Queries.OpeningChecks);
                    return RidgeVisible(observer.Seat,e,new MapSight(null,default,cost:cost));
                }
                CountQuery(ref cost.Queries.KnownReads);
                return sightings![observer.Seat]!.Visible(units.Hot.Rank(e.Row));
            }

            // A direct report can arrive before the writer's next pass.
            // Keep that independent read from priming a dirty signal list
            // or point index. The order is the same as Team.Emitters.
            if(knownOnly && cost==null && sources.SignalWorkPending)
            {
                foreach(var source in sources.Actors)
                    if(source.Emitting && Heard(source)) return source.Id;
                return 0;
            }
            var emitters=sources.Emitters(cost);
            if(emitters.Count==0) return 0;
            // A nearby group often hears its first source immediately.
            if(Heard(emitters[0])) return emitters[0].Id;
            if(emitters.Count==1) return 0;
            var grid=sources.Signals(this,cost);
            if(grid!=null && grid.Distant(x,y,reach)) return 0;
            Span<uint> rows=grid==null ? default : grid.Selection();
            grid?.Targets(rows,x,y,reach);
            var scan=new CandidateRows(rows,emitters.Count);
            for(int i=scan.Next();i>=0;i=scan.Next())
                if(i>0 && Heard(emitters[i])) return emitters[i].Id;
            return 0;
        }
        private bool Detect(int seat,Unit u,MapSight observers=default,bool remember=true)
        {
            if(!InPlay(seat)) return false;
            int x=u.MapX,y=u.MapY;
            if(!Config.Fog) return true;
            if(layout.WorldScale && !RidgeBody.IsPoint(u.Kind))
                return BodyVisible(seat,CombatBody(u),observers:observers);
            if(RidgeDesigns.Added(u.Kind)) return BodyVisible(seat,u.Kind,x,y,u.FaceX,u.FaceY);
            if(!Concealed(u)) return RidgeVisible(seat,x,y,observers,remember ? u.Id : 0);
            var eyes=new ObserverScan(this,seat,observers);
            while(eyes.Next(out var eye,out int i))
            {
                var o=eyes.Observer(i);
                int scan=o.Kind==Hull.Scout && Stationary(o) && !o.Emitting && Jammer(o)==0
                    ? Config.ScanRadius:Config.CloseDetect;
                if(GroundSight(eye,x,y,scan)) return true;
            }
            return false;
        }

        // A target can use one wooded lip. A shot crossing the actual stone
        // is already rejected. A shot from the exposed side has no reduction.
        private RidgeImpactResult ResolveImpact(in RidgeLaunchContext launch,Unit target,in RidgeShotLine shot,int launchFringe)
        {
            if(launch.Damage<=0 || launch.Rules!=CombatRules)
                throw new InvalidOperationException("Missing or incompatible launch.");
            return ResolveImpact(launch.Counter(target.Kind),target,shot,launchFringe);
        }

        private RidgeImpactResult ResolveImpact(int raw,Unit target,in RidgeShotLine shot,int launchFringe,Unit? instant=null)
        {
            int x=target.MapX,y=target.MapY;
            int dx=shot.X-shot.TX,dy=shot.Y-shot.TY;
            if(!layout.WorldScale && instant!=null)
            {
                dx=instant.MapX-x;
                dy=instant.MapY-y;
            }
            int sector=target.Kind==Hull.Heavy?RidgeTactics.Sector(target.FaceX,target.FaceY,dx,dy):0;
            int id=Fringe(target);
            bool covered=RidgeTactics.CrossesEdge(layout,id,x,y,dx,dy) &&
                (instant==null ? launchFringe : Fringe(instant))!=id || DeployedCover(target);
            int pct=Config.ProtectionPercent(sector,covered);
            return RidgeImpactResult.Resolve(raw,pct,ShelterReduction(target),CombatRules);
        }
        private bool SiteReach(Unit u,int id,int range)
        {
            var p=RidgeFeature.Point(layout,id,u.MapX,u.MapY);
            if(layout.WorldScale) return CombatBody(u).To(RidgeBody.Point(p.X,p.Y)).Within(CurrentPassages,range);
            return RidgeSees(u,p.X,p.Y,range);
        }
        private bool FireOnFeature(Unit u)
        {
            if(u.State==Work.Fell) return false;
            int id=u.AimSite;
            if(id<0) return false;
            if(!MayFireOnFeature(u.Seat,id)||FeatureHealth(id)==0||!SiteReach(u,id,LiveReach(u)))
            { u.AimSite=-1; return true; }
            if(u.Cooldown==0)
            {
                siteVolley[id]+=SiteRound(u);
            }
            return true;
        }
        private (int X,int Y,int Radius)? ServiceSensor(int seat,bool fullDay)
        {
            if(!Participants.Paired || !InPlay(seat)) return null;
            int bank=BankOf(seat);
            if(FeatureHealth(RidgeFeature.Service(bank))<=0) return null;
            var p=layout.ServicePoint(bank);
            return (p.X,p.Y,RidgeTactics.Ambient(Config,fullDay?0:Tick,Config.RelaySight));
        }
        private bool ServiceSight(int seat,int x,int y,bool fullDay=false) =>
            ServiceSensor(seat,fullDay) is {} p && RidgeSpan(p.X,p.Y,x,y)<=(long)p.Radius*p.Radius &&
                (ProposalTerrain(seat) ?? CurrentPassages).FireLine(p.X,p.Y,x,y);
        private bool SeesFeature(int seat,int id,MapSight sight=default)
        {
            if(!InPlay(seat) || !HasFeature(id)) return false;
            if(!Config.Fog) return true;
            if(RidgeFeature.Relay(id))
                for(int owner=0;owner<SeatCount;owner++)
                    if(CanSeeThrough(seat,owner) && id==RidgeFeature.Service(BankOf(owner))) return true;
            var proposal=ProposalTerrain(seat);
            var scan=new ObserverScan(this,seat,sight.Near(RidgeFeature.Bounds(layout,id)),personal:proposal!=null);
            while(scan.Next(out var u,out _))
            {
                var p=RidgeFeature.Point(layout,id,u.X,u.Y);
                if(GroundSight(u,p.X,p.Y,proposal:proposal)) return true;
            }
            return false;
        }
        private void RetuneFeatures(RidgeConfig next)
        {
            if(Config.TreeHealth==next.TreeHealth && Config.RelayHealth==next.RelayHealth) return;
            for(int i=0;i<RidgeFeature.Limit;i++)
            {
                int was=RidgeFeature.Strength(Config,i),to=RidgeFeature.Strength(next,i);
                if(was==to) continue;
                int Ratio(int hits) => hits>=was?to:Math.Min(to-1,(hits*to+was/2)/was);
                siteHits[i]=Ratio(siteHits[i]);
                for(int s=0;s<SeatCount;s++) witnessed[s,i]=Ratio(witnessed[s,i]);
            }
        }
        private void ResolveFeatures()
        {
            // Clearing can retire a claim. Keep the same ranks for fire
            // cleanup, then consult the live target and authorized sight.
            var targets=dueWork.Field(this,spans:false);
            ResolveFelling(targets);
            for(int row=targets.Next();row>=0;row=targets.Next())
            {
                DueVisit(RidgePhase.Features);
                var u=units[row];
                if(u.State!=Work.Fell && u.AimSite>=0 &&
                    (!MayFireOnFeature(u.Seat,u.AimSite) || !HasRound(u) ||
                    siteVolley[u.AimSite]>=FeatureHealth(u.AimSite))) u.AimSite=-1;
            }
            ulong open=CurrentPassages.ClearedMask;
            for(int i=0;i<RidgeFeature.Limit;i++)
            {
                if(siteVolley[i]==0) continue;
                siteHits[i]=Math.Min(RidgeFeature.Strength(Config,i),siteHits[i]+siteVolley[i]);
                siteVolley[i]=0;
                if(RidgeFeature.IsGrove(i) && FeatureHealth(i)==0) open|=1UL<<i;
            }
            // Simultaneously felled stands open one physical terrain snapshot.
            // Knowledge is still earned independently by each observer.
            if(open!=CurrentPassages.ClearedMask) physicalSpans=CurrentPassages.WithClearings(open);
            for(int i=0;i<RidgeFeature.Limit;i++)
            {
                if(siteHits[i]==0) continue;
                for(int s=0;s<SeatCount;s++)
                    if(witnessed[s,i]!=siteHits[i] && SeesFeature(s,i)) witnessed[s,i]=siteHits[i];
            }
        }
        private RidgeFeature ReportedFeature(int seat,bool all,int id,MapSight sight)
        {
            bool seen=all || SeesFeature(seat,id,sight);
            return new RidgeFeature
            {
                Seen=seen,
                Health=seen ? FeatureHealth(id) : Math.Max(0,RidgeFeature.Strength(Config,id)-witnessed[seat,id])
            };
        }

        private RidgeFeature[] SurveyFeatures(int seat,bool all,MapSight sight)
        {
            var state=new RidgeFeature[RidgeFeature.Limit];
            for(int id=0;id<state.Length;id++)
                if(HasFeature(id)) state[id]=ReportedFeature(seat,all,id,sight);
            return state;
        }
    }
}
