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
        public const int Phases=4;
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
                if(grade==int.MinValue) grade=map.SupportGrade(x,y);
                int reach=GradedSight(bonus,grade,samples[spot],Radius);
                return distanceSquared<=(long)reach*reach;
            }
        }

        internal static int GradedSight(RidgeConfig c,int high,int low,int sight) =>
            GradedSight(c.HighSight,high,low,sight);

        // The survey stores the tidal bed for landform and depth. Every
        // eye, including a prepared group or exploration sample, sees the
        // exposed surface. Water depth cannot confer downhill vision.
        internal static int Surface(int grade) => Math.Max(grade,RidgeCoast.Water);

        private static int GradedSight(int bonus,int high,int low,int sight) =>
            Raised(bonus,sight,Math.Clamp(Surface(high)-Surface(low),0,FirstRise));

        public static int Sight(DuelView v,Contact observer,int tx,int ty) =>
            Elevated(v.Config,v.Layout,observer.X,observer.Y,tx,ty,RidgeAdvance.Sight(v,observer));
        public static int Elevated(RidgeConfig cfg,RidgeMap layout,int x,int y,int tx,int ty,int sight) =>
            Elevated(cfg.HighSight,layout,x,y,tx,ty,sight);
        private static int Elevated(int bonus,RidgeMap layout,int x,int y,int tx,int ty,int sight)
            => GradedSight(bonus,layout.SupportGrade(x,y),layout.SupportGrade(tx,ty),sight);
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
                var shot=RidgeTargeting.FireLine(v,source,target);
                int x=target.X,y=target.Y,dx=shot.X-shot.TX,dy=shot.Y-shot.TY;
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
                return layout.ReliefClear(x,y,tx,ty) && layout.WoodlandSight(x,y,tx,ty);
            }

            public void Clear()
            {
                map=null;
                site[0]=default;
                candidates.Clear();
            }
        }

        // Both structures and the surveyed terrain block rays even without fog.
        public bool FireLine(int x,int y,int tx,int ty) =>
            Visible(x,y,tx,ty) && ReliefClear(x,y,tx,ty) && WoodlandSight(x,y,tx,ty);

        // The public relief is a triangulation. On either side of an
        // edge the difference between ground and ray is linear. Endpoints
        // already clear their own ground, so only interior edges can block.
        private bool ReliefClear(int x,int y,int tx,int ty,int targetDebit=0)
        {
            int l=Math.Min(x,tx),t=Math.Min(y,ty),r=Math.Max(x,tx),bottom=Math.Max(y,ty);
            bool inland=InlandBounds(l,t,r,bottom);
            // Exclude the tidal bed on the shared row. Two wet endpoints
            // alone cannot rule out an intervening headland.
            if(!inland && (bottom<ShelfTop || r<OriginX-LandMargin || l>OriginX+LandMargin) &&
                Coast.OpenWater(l,t,r,bottom)) return true;
            int a=RidgeTactics.Surface(SupportGrade(x,y))+RidgeTactics.SensorHeight;
            int b=RidgeTactics.Surface(SupportGrade(tx,ty))+RidgeTactics.SensorHeight-targetDebit;
            if(!inland)
            {
                // Trace the actual rock, water and inland intervals once.
                var ray=new RidgeFlightSweep.Segment(x,y,a,tx,ty,b);
                return RidgeFlightSweep.Terrain(ray,this,out _)==RidgeFlightSweep.TerrainResult.Clear;
            }
            var grid=ReliefSurface;
            if(Math.Min(a,b)>grid.Maximum) return true;
            if(!TidalSpans.IsEmpty)
            {
                var hit=default(RidgeFlightSweep.Hit);
                if(RidgeFlightSweep.TidalDeck(new RidgeFlightSweep.Segment(x,y,a,tx,ty,b),this,ref hit))
                    return false;
            }
            int sx=x-grid.Left,sy=y-grid.Top,ex=tx-grid.Left,ey=ty-grid.Top;
            return Edges(sx,ex,sy,ey,0,1) && Edges(sy,ey,sx,ex,1,0) &&
                Edges(sx-sy,ex-ey,sx,ex,1,1);

            // Three families of parallel edges: X, Y and X-Y constant.
            // Parameter n/d is exact. Interpolate along the crossed edge
            // and compare with the ray using the common denominator pitch*d.
            // Multiply signed millimetre differences in Int64.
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

        // A public post defines a possible signal station, never its owner.
        // Only the authority can join surveyed stations to occupied homes.
        public int ServiceId(int homePad)
        {
            int index=homePad<0 ? -1 : Homelands.IndexOf(homePad);
            return index<0 ? -1 : RidgeFeature.WoodLimit+index;
        }

        public (int X,int Y) ServicePoint(int featureId)
        {
            int index=featureId-RidgeFeature.WoodLimit;
            if((uint)index>=Homelands.Length) throw new ArgumentOutOfRangeException(nameof(featureId));
            int home=Homelands[index];
            var origin=Pad(home);
            var post=Pad(RidgeLayout.HomePost(home));
            // Put the sensor beyond the tower footprint on its outward face.
            // The same millimetre anchor drives detection, shots and the model.
            var tower=Scale.Site(Hull.Tower);
            int dx=post.X-origin.X,dy=post.Y-origin.Y;
            return Math.Abs(dx)>=Math.Abs(dy)
                ? (post.X+Math.Sign(dx)*(tower.HalfX+RidgeLayout.Clearance),post.Y)
                : (post.X,post.Y+Math.Sign(dy)*(tower.HalfY+RidgeLayout.Clearance));
        }

        internal int ServiceOwners(int id,ReadOnlySpan<int> occupied)
        {
            int index=id-RidgeFeature.WoodLimit;
            if((uint)index>=Homelands.Length) return 0;
            int pad=Homelands[index], owners=0;
            for(int seat=0;seat<occupied.Length;seat++)
                if(occupied[seat]==pad) owners|=1<<seat;
            return owners;
        }
    }

    public struct RidgeFeature
    {
        // The survey's wood rows keep their stable spacing. Only those
        // rows address the clearing mask. Stations have independent IDs.
        public const int PerBank=RidgeMap.Breaks+1, Fixed=RidgeMap.Banks*PerBank,
            WoodLimit=sizeof(ulong)*8, GroveSlots=(WoodLimit-Fixed)/RidgeMap.Banks,
            Limit=WoodLimit+RidgeMap.MaxHomelands;
        private const int InlandSlots=8, FirstExtra=Fixed+RidgeMap.Banks*InlandSlots;
        public static int Grove(int bank,int index)
        {
            if((uint)bank>=RidgeMap.Banks) throw new ArgumentOutOfRangeException(nameof(bank));
            if((uint)index>=GroveSlots) throw new ArgumentOutOfRangeException(nameof(index));
            return index<InlandSlots ? Fixed+InlandSlots*bank+index :
                FirstExtra+(index-InlandSlots)*RidgeMap.Banks+bank;
        }
        public static bool IsGrove(int id)=>(uint)(id-Fixed)<WoodLimit-Fixed;
        public static int Bank(int id)
        {
            if((uint)id>=WoodLimit) throw new ArgumentOutOfRangeException(nameof(id));
            return id<Fixed ? id/PerBank :
                id<FirstExtra ? (id-Fixed)/InlandSlots : (id-FirstExtra)%RidgeMap.Banks;
        }
        public static int GroveIndex(int id)
        {
            if(!IsGrove(id)) throw new ArgumentOutOfRangeException(nameof(id));
            return id<FirstExtra ? (id-Fixed)%InlandSlots :
                InlandSlots+(id-FirstExtra)/RidgeMap.Banks;
        }
        public static (int X,int Y,int Width,int Depth) Woodlot(RidgeMap map,int id)=>
            map.Grove(Bank(id),GroveIndex(id));
        public static ReadOnlySpan<(int X,int Y,int Width,int Depth)> WoodlotBodies(RidgeMap map,int id)=>
            map.GroveBodies(Bank(id),GroveIndex(id));
        public static bool WoodlotContains(RidgeMap map,int id,int x,int y)
        {
            if(map.HasWoodCut(id))
            {
                foreach(var p in map.StandingWood(id))
                    if(p.L<=x && x<=p.R && p.T<=y && y<=p.B) return true;
                return false;
            }
            foreach(var p in WoodlotBodies(map,id))
                if(Math.Abs((long)x-p.X)<=p.Width && Math.Abs((long)y-p.Y)<=p.Depth) return true;
            return false;
        }
        public int Health,WorkTicks;
        public bool Seen,HostileRelay,RelaySight;
        public static bool Relay(int id)=>(uint)(id-WoodLimit)<RidgeMap.MaxHomelands;
        public static int Strength(RidgeConfig config,int id)=>Relay(id)?config.RelayHealth:config.TreeHealth;
        public static bool Exists(RidgeMap map,int id)=>(uint)id<Limit &&
            (Relay(id) ? id-WoodLimit<map.Homelands.Length :
                IsGrove(id) ? GroveIndex(id)<map.GroveCount : id%PerBank<map.CoverCount);
        internal static ulong CrownBit(RidgeMap map,int id)=>
            (uint)id<WoodLimit && Exists(map,id) ? 1UL<<id : 0;

        internal static ulong FellingBit(RidgeMap map,int id) => IsGrove(id) ? CrownBit(map,id) : 0;

        internal static bool ValidFellingTarget(RidgeMap map,OrderFlags flags,int id) =>
            id==-1 ? flags==OrderFlags.Exact : FellingBit(map,id)!=0;

        internal static bool Attackable(int owners,int active,int hostile) =>
            (owners&active)!=0 && (owners&active&~hostile)==0;

        // A missing, unused or unobserved station has exactly the same row.
        // Only live observation carries permissions. A shared eye never
        // reveals its owner's private homeland or another player's grants.
        internal static RidgeFeature Report(int id,RidgeConfig rules,bool seen,int hits,
            int remembered,int work,int owners,int active,int hostile,int sight)
        {
            bool station=Relay(id);
            if(station && (!seen || owners==0)) return default;
            int hp=Math.Max(0,Strength(rules,id)-(seen ? hits : remembered));
            return new RidgeFeature
            {
                Seen=seen,Health=hp,WorkTicks=seen && !station ? work : 0,
                HostileRelay=station && hp>0 && Attackable(owners,active,hostile),
                RelaySight=station && hp>0 && (owners&sight)!=0
            };
        }

        private static (int X,int Y,int Width,int Depth) CoverBox(RidgeMap map,int id) =>
            IsGrove(id)?Woodlot(map,id):map.Cover(id/PerBank,id%PerBank);

        internal static (int X,int Y,int Rim) Bounds(RidgeMap map,int id)
        {
            if(Relay(id))
            {
                var relay=map.ServicePoint(id);
                return (relay.X,relay.Y,0);
            }
            var p=CoverBox(map,id);
            // Point projects the visible face one millimetre beyond cover.
            return (p.X,p.Y,Math.Max(p.Width,p.Depth)+1);
        }

        public static (int X,int Y) Point(RidgeMap map,int id,int x,int y)
        {
            if(Relay(id)) return map.ServicePoint(id);
            if(IsGrove(id) || map.HasWoodCut(id)) return map.GrovePoint(id,x,y);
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
            (!RidgeFeature.Relay(id) || layout.ServiceOwners(id,homePads)!=0);
        private bool MayFireOnFeature(int seat,int id)
        {
            if(!InPlay(seat) || !HasFeature(id)) return false;
            if(!RidgeFeature.Relay(id)) return true;
            return SeesFeature(seat,id) &&
                RidgeFeature.Attackable(layout.ServiceOwners(id,homePads),ActiveMask,HostileMask(seat));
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
                FeatureHealth(id)==0||!CanFireAtSite(u,id)) return false;
            ReleaseTask(u);
            RidgeStop(u);
            u.AimSite=id;
            return true;
        }

        private Func<int,bool>? intactEdge;
        private int Fringe(Unit u) => RidgeTactics.Fringe(layout,Config.EdgeDepth,
            u.Kind,u.MapX,u.MapY,intactEdge??=id=>FeatureHealth(id)>0);
        private sealed partial class Unit
        {
            // Authority only. The shot can change what a live observer sees,
            // never the viewer permissions or the last remembered position.
            internal int ShotRevealUntil;

            internal void RevealUntil(int expiry)
            {
                bool changed=(expiry==0)!=(ShotRevealUntil==0);
                ShotRevealUntil=expiry;
                if(!changed) return;
                ReportChanged();
                if(Row>=0) columns?.DirtyKnowledge(Row);
            }
        }

        private RidgeMap.Canopy CoverAt(Unit u) => RidgeStats.Mobile(u.Kind) && !RidgeStats.Marine(u.Kind)
            ? CurrentPassages.Overhead(u.MapX,u.MapY) : RidgeMap.Canopy.Open;

        private bool Concealed(Unit u) => u.Kind==Hull.Scout && !u.Emitting && Stationary(u) &&
            u.ShotRevealUntil<=Tick && (Fringe(u)>=0 || CoverAt(u)!=RidgeMap.Canopy.Open);

        // A high observer looks through the target's crown. An observer
        // below the canopy still needs the actual clear stem and terrain ray.
        private bool CrownAllows(RidgeMap.Canopy cover,Unit u,int ox,int oy,int x,int y,int reach,bool elevated)
        {
            if(cover==RidgeMap.Canopy.Open) return true;
            var map=CurrentPassages;
            int rise=RidgeTactics.Surface(map.SupportGrade(ox,oy))-RidgeTactics.Surface(map.SupportGrade(x,y));
            if(rise+RidgeTactics.SensorHeight<map.CanopyHeight) return true;
            if(cover==RidgeMap.Canopy.Continuous) return false;
            if(u.ShotRevealUntil>Tick) return true;
            int range=elevated ? RidgeTactics.Elevated(Config,map,ox,oy,x,y,reach) : reach;
            return RidgeSpan(ox,oy,x,y)<=SquaredReach(RidgeTactics.Lit(range,Config.PatchySight));
        }

        private bool ForestSubject(Unit u) => Config.Fog && (Concealed(u) || CoverAt(u)!=RidgeMap.Canopy.Open);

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
                if(layout.FreePlacement && !AllActiveSeatsReady)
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
            var cover=CoverAt(u);
            if(!RidgeBody.IsPoint(u.Kind))
                return BodyVisible(seat,CombatBody(u),observers:observers,subject:u,cover:cover);
            bool hidden=Concealed(u);
            if(!hidden && cover==RidgeMap.Canopy.Open)
                return RidgeVisible(seat,x,y,observers,remember ? u.Id : 0);
            var proposal=ProposalTerrain(seat);
            var eyes=new ObserverScan(this,seat,observers,personal:proposal!=null);
            while(eyes.Next(out var eye,out int i))
            {
                int scan=int.MaxValue;
                if(hidden)
                {
                    var o=eyes.Observer(i);
                    scan=o.Kind==Hull.Scout && Stationary(o) && !o.Emitting && Jammer(o)==0
                        ? Config.ScanRadius:Config.CloseDetect;
                }
                if(!GroundSight(eye,x,y,scan,proposal) ||
                    !CrownAllows(cover,u,eye.X,eye.Y,x,y,eye.Sight,true)) continue;
                if(remember) observers.Grid?.Suggest(u.Id,i);
                return true;
            }
            if(hidden) return false;
            for(uint bits=(uint)ObservationMask(seat);bits!=0;)
            {
                int owner=RidgeBits.TakeBit(ref bits);
                if(ServiceSensor(owner,false) is {} relay && ServiceSight(owner,x,y) &&
                    CrownAllows(cover,u,relay.X,relay.Y,x,y,relay.Radius,false)) return true;
                if(ShopSensor(owner,false) is {} shop && ShopSight(owner,x,y) &&
                    CrownAllows(cover,u,shop.X,shop.Y,x,y,shop.Radius,false)) return true;
            }
            return false;
        }

        // A target can use one wooded lip. A shot crossing the actual stone
        // is already rejected. A shot from the exposed side has no reduction.
        private RidgeImpactResult ResolveImpact(in RidgeLaunchContext launch,Unit target,in RidgeShotLine shot,int launchFringe)
        {
            if(launch.Damage<=0) throw new InvalidOperationException("Missing launch damage.");
            return ResolveImpact(launch.Counter(target.Kind),target,shot,launchFringe);
        }

        private RidgeImpactResult ResolveImpact(int raw,Unit target,in RidgeShotLine shot,int launchFringe,Unit? instant=null)
        {
            int x=target.MapX,y=target.MapY;
            int dx=shot.X-shot.TX,dy=shot.Y-shot.TY;
            int sector=target.Kind==Hull.Heavy?RidgeTactics.Sector(target.FaceX,target.FaceY,dx,dy):0;
            int id=Fringe(target);
            bool covered=RidgeTactics.CrossesEdge(layout,id,x,y,dx,dy) &&
                (instant==null ? launchFringe : Fringe(instant))!=id || DeployedCover(target);
            int pct=Config.ProtectionPercent(sector,covered);
            return RidgeImpactResult.Resolve(raw,pct,ShelterReduction(target));
        }
        private RidgeShotLine SiteLine(Unit u,int id)
        {
            var p=RidgeFeature.Point(layout,id,u.MapX,u.MapY);
            return CombatBody(u).To(RidgeBody.Point(p.X,p.Y));
        }
        private bool SiteReach(Unit u,int id,int range) => SiteLine(u,id).Within(CurrentPassages,range);
        private bool CanFireAtSite(Unit u,int id) =>
            LiveFireRange(u).Within(Config,CurrentPassages,u.MapX,u.MapY,SiteLine(u,id));
        private bool FireOnFeature(Unit u)
        {
            if(u.State==Work.Fell) return false;
            int id=u.AimSite;
            if(id<0) return false;
            if(!MayFireOnFeature(u.Seat,id)||FeatureHealth(id)==0||!CanFireAtSite(u,id))
            { u.AimSite=-1; return true; }
            if(u.Cooldown==0)
            {
                siteVolley[id]+=SiteRound(u);
            }
            return true;
        }
        // The grants survive a private rehearsal, but a player may use
        // only their own proposed eyes until the deployment is committed.
        private static int ProjectEyes(int seat,int grants,bool personal) =>
            personal ? grants&(1<<seat) : grants;
        internal int ObservationMask(int seat) =>
            ProjectEyes(seat,SightMask(seat),layout.FreePlacement && !AllActiveSeatsReady);

        private (int X,int Y,int Radius)? ServiceSensor(int seat,bool fullDay)
        {
            if(!InPlay(seat)) return null;
            int id=layout.ServiceId(homePads[seat]);
            if(id<0 || FeatureHealth(id)<=0) return null;
            var p=layout.ServicePoint(id);
            return (p.X,p.Y,RidgeTactics.Ambient(Config,fullDay?0:Tick,Config.RelaySight));
        }
        private bool ServiceSight(int seat,int x,int y,bool fullDay=false) =>
            ServiceSensor(seat,fullDay) is {} p && RidgeSpan(p.X,p.Y,x,y)<=(long)p.Radius*p.Radius &&
                (ProposalTerrain(seat) ?? CurrentPassages).FireLine(p.X,p.Y,x,y);
        private bool SeesFeature(int seat,int id,MapSight sight=default)
        {
            if(!InPlay(seat) || !HasFeature(id)) return false;
            if(RidgeFeature.Relay(id))
            {
                int owners=layout.ServiceOwners(id,homePads);
                if(layout.FreePlacement && !AllActiveSeatsReady) return (owners&(1<<seat))!=0;
                if((owners&ObservationMask(seat))!=0) return true;
            }
            if(!Config.Fog) return true;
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
                if(FeatureHealth(i)==0)
                {
                    open|=RidgeFeature.CrownBit(layout,i);
                    if(RidgeFeature.IsGrove(i)) groveLeft[i]=0;
                }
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
            int owners=RidgeFeature.Relay(id) ? layout.ServiceOwners(id,homePads) : 0;
            return RidgeFeature.Report(id,Config,seen,siteHits[id],seen ? 0 : witnessed[seat,id],
                groveLeft[id],owners,ActiveMask,all ? 0 : HostileMask(seat),all ? 0 : ObservationMask(seat));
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
