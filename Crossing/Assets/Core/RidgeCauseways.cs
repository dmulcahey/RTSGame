#nullable enable
using System;
using System.Collections.Generic;
using System.Buffers;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // The abutment can end on a bench cut off from the district by a
        // scarp. Engineer a road only where that happens, from the fixed
        // footing to surveyed, connected dry land. It survives a deck loss.
        public readonly struct CrossingApproach
        {
            public readonly int Span,X,Y,TX,TY,HalfWidth;
            internal readonly bool Natural;
            internal CrossingApproach(int span,int bank,int x,int y,int tx,int ty,int width=LaneHalfWidth,bool natural=false)
            { Span=span;Bank=bank;X=x;Y=y;TX=tx;TY=ty;HalfWidth=width;Natural=natural; }
            internal readonly int Bank;
            internal int GradingExtent=>HalfWidth+ReliefPitch+ReliefPitch/2;
            internal int Centre(int x)=>Y+(int)((long)(TY-Y)*(x-X)/(TX-X));

            internal void Trim(RidgeTileRanges index,HashSet<(int X,int Y)> roots)
            {
                int extent=HalfWidth+MaxFlare;
                double dx=TX-X,dy=TY-Y,denominator=dx*dx+dy*dy;
                foreach(int i in new RidgeTileRanges.Candidates(index,
                    Math.Min(X,TX)-extent,Math.Min(Y,TY)-extent,Math.Max(X,TX)+extent,Math.Max(Y,TY)+extent))
                {
                    var tree=Stem(index.Boxes[i]);
                    double u=tree.X-X,v=tree.Y-Y,r=HalfWidth+tree.Radius;
                    double t=Math.Clamp((u*dx+v*dy)/denominator,0,1);
                    u-=t*dx;v-=t*dy;
                    if(u*u+v*v<=r*r) roots.Add((tree.X,tree.Y));
                }
            }
        }

        // The survey may have walked across an open meadow to reach a
        // distant basin. Preserve those turns as route hints, without
        // turning the walk into a road, a building exclusion or a felling.
        private CrossingApproach[] hints=Array.Empty<CrossingApproach>();
        private CrossingApproach[] surfaces=Array.Empty<CrossingApproach>();
        private CrossingApproach[] causeways
        {
            get=>hints;
            set
            {
                hints=value;
                surfaces=Array.Exists(value,static r=>r.Natural)
                    ? Array.FindAll(value,static r=>!r.Natural) : value;
            }
        }
        public ReadOnlySpan<CrossingApproach> CrossingApproaches=>Survey.surfaces;
        internal ReadOnlySpan<CrossingApproach> TravelApproaches=>Survey.hints;
        private TidalSpan[] tidalSpans=Array.Empty<TidalSpan>();
        private TidalSpan[] breached=Array.Empty<TidalSpan>();
        // Only intact sections provide support or occlude a ray. Permanent
        // switchback decks have no public passage id.
        public ReadOnlySpan<TidalSpan> TidalSpans=>Open(Upstream) ? Survey.tidalSpans : Survey.breached;
        public bool UpstreamSection(in TidalSpan span)=>span.Y==UpstreamDeck.Y &&
            span.TY==span.Y && span.X>=UpstreamDeck.X && span.TX<=UpstreamDeck.TX && span.X<span.TX;

        private void InheritCrossingApproaches(RidgeMap prior)
        {
            if(prior.causeways.Length==0) return;
            causeways=prior.causeways;
            tidalSpans=prior.tidalSpans;
            upstream=prior.upstream;
            breached=prior.breached;
            Array.Copy(prior.woodShapes,woodShapes,woodShapes.Length);
            Array.Copy(prior.woodland,woodland,woodland.Length);
            reliefSurface=prior.ReliefSurface;
            forestStems=prior.Forest;
            cliffs=prior.cliffs;
            inlandTravel=null;
            trimmed=null;
        }

        // Use the same rise budget for selecting a landing and shaping
        // the road. Keep reserve for the cross slope at both joins.
        private const int RoadRise=CliffRise*2/3;
        private const int ServiceLine=ThirdHalf+BridgeHalfWidth+Battlefield.CornerPad;

        internal bool ApproachOccupied(int x,int y,int hx,int hy)
        {
            foreach(ref readonly var span in TidalSpans)
                if(span.Contains(x,y,hx,hy)) return true;
            foreach(var road in CrossingApproaches)
            {
                double enter=0,leave=1;
                if(Battlefield.Clip(road.X,road.TX-road.X,x-hx-road.HalfWidth,x+hx+road.HalfWidth,ref enter,ref leave) &&
                    Battlefield.Clip(road.Y,road.TY-road.Y,y-hy-road.HalfWidth,y+hy+road.HalfWidth,ref enter,ref leave)) return true;
            }
            return false;
        }

        private CrossingApproach[] PermanentLinks()
        {
            var roads=new List<CrossingApproach>();
            // Seat the steel ends, leaving the space between actual
            // crossings to the river, tributaries and woodland.
            for(int bank=0;bank<Banks;bank++)
            {
                int side=BankSign(bank);
                roads.Add(new CrossingApproach(0,bank,OriginX+side*Bank,MainY,
                    OriginX+side*ServiceLine,MainY,BridgeHalfWidth));
            }
            return roads.ToArray();
        }

        internal enum Landing : byte { Fixed, Road, Footing, Free }

        // The engineered centre line may end on an isolated pad. Rewalk
        // the local survey lattice after grading until the whole swept
        // body is past the landing cut and back on its original district.
        private bool ThroughLanding(int bank,int source,int x,int y)
        {
            // An existing road may already cross the tributary separating
            // this bend from the settlements. Join the same-bank branch on
            // dry land, before the public deck. Never assume that the
            // opposite bank or the river can be used as a junction.
            int radius=Scale.Wall(Hull.Thimble);
            foreach(var road in causeways)
            {
                if(road.Span==source || road.Bank!=bank) continue;
                if(road.Span==0 && road.Y==MainY && road.TY==MainY &&
                    Math.Abs(road.TX-OriginX)==ServiceLine) continue;
                int ox=road.TX,oy=road.TY;
                if(Math.Abs(ox-x)>AccessPitch || Math.Abs(oy-y)>AccessPitch ||
                   !access.DrySegment(x,y,ox,oy,radius)) continue;
                if(GroundPassage(x,y,ox,oy,radius,radius,TurnGrade(Hull.Thimble)))return true;
            }
            return false;
        }

        private bool Outlet(CrossingApproach join,int bank,Hull kind=Hull.Worker)
        {
            int radius=Scale.Wall(kind),turn=TurnGrade(kind);
            int sign=BankSign(bank);
            int edge=join.GradingExtent+ReliefPitch+radius;
            var seen=new HashSet<(int,int)>();
            var next=new Queue<(int X,int Y)>();
            next.Enqueue((join.TX,join.TY));
            seen.Add((join.TX,join.TY));
            while(next.Count!=0)
            {
                var p=next.Dequeue();
                if(Math.Max(Math.Abs(p.X-join.TX),Math.Abs(p.Y-join.TY))>edge)
                {
                    if((kind==Hull.Worker || (p.X-join.TX)*sign>=0) && MainlandAccess(bank,p.X,p.Y)) return true;
                    continue;
                }
                for(int y=p.Y-AccessPitch;y<=p.Y+AccessPitch;y+=AccessPitch)
                for(int x=p.X-AccessPitch;x<=p.X+AccessPitch;x+=AccessPitch)
                {
                    if(seen.Contains((x,y)) || !access.DrySegment(p.X,p.Y,x,y,radius) ||
                        !GroundPassage(p.X,p.Y,x,y,radius,radius,turn)) continue;
                    seen.Add((x,y));
                    next.Enqueue((x,y));
                }
            }
            return false;
        }

        private bool SeatUpstream(in CrossingSite site)
        {
            if(!site.West.Exit || !site.East.Exit || site.West.Area==0 || site.East.Area==0)
                return false;
            var deck=site.Span;
            foreach(var other in tidalSpans)
                if(deck.ConflictsWith(other)) return false;
            var previous=(tidalSpans,reliefSurface,inlandTravel);
            var seated=new TidalSpan[tidalSpans.Length+1];
            tidalSpans.CopyTo(seated,0);
            seated[seated.Length-1]=deck;
            tidalSpans=seated;
            var none=new List<CrossingApproach>();
            reliefSurface=new ReliefGrid(this,none,none,new Landing[Banks],0);
            inlandTravel=null;
            deck=deck.Surveyed(this);
            seated[seated.Length-1]=deck;
            if(!deck.ClearDeck(this) ||
                !SupportsTravel(Hull.Thimble,deck.X,deck.Y,deck.TX,deck.TY))
            {
                (tidalSpans,reliefSurface,inlandTravel)=previous;
                return false;
            }
            PublishUpstream(seated.Length-1,deck);
            trimmed=null;
            SurveyCliffs();
            return true;
        }

        private void PublishUpstream(int index,TidalSpan deck)
        {
            var seated=tidalSpans;
            upstream=deck;
            int mid=SpanX(Upstream),gap=UpstreamLip;
            breached=new TidalSpan[seated.Length+1];
            Array.Copy(seated,breached,seated.Length);
            breached[index]=new TidalSpan(deck,deck.X,mid-gap);
            breached[seated.Length]=new TidalSpan(deck,mid+gap,deck.TX);
        }

        private bool TrySeatCrossingApproaches(int source,int bendsOnly=0,int banks=(1<<Banks)-1,
            CrossingApproach? missed=null)
        {
            var roads=new List<CrossingApproach>(causeways);
            var joins=new List<CrossingApproach>();
            var cut=new List<CrossingApproach>();
            var bends=new List<CrossingApproach>();
            var decks=new List<TidalSpan>(tidalSpans);
            // An earlier switchback may already have its own viaducts.
            // The public span is the installed crossing, never a slot guess.
            int publicDeck=source==Upstream ? decks.Count-1 : -1;
            for(int bank=0;bank<Banks;bank++)
            {
                if((banks&(1<<bank))==0) continue;
                bool connected=false;
                int span=source;
                if(source==Upstream)
                {
                    var lip=BridgeAnchor(source,bank);
                    if(MainlandAccess(bank,lip.X,lip.Y))continue;
                }
                if(source==0 && (bendsOnly&(1<<bank))==0)
                {
                  int sign=BankSign(bank),x=OriginX+sign*ServiceLine,y=SpanY(span);
                  int lip=OriginX+sign*Bank;
                  if(MainlandAccess(bank,lip,y) && access.Supports(OriginX+sign*ApproachOffset,y,lip,y))
                  connected=true;
                  if(!connected)
                  {
                  long best=long.MaxValue;
                  CrossingApproach road=default;
                  foreach(var end in MainlandSites(bank))
                  {
                      int run=(end.X-x)*sign,dy=Math.Abs(end.Y-y);
                      if((long)run*run>=best) break;
                      if(run<ReliefPitch || dy>run) continue;
                      long score=(long)run*run+(long)dy*dy;
                      if(score>=best ||
                          (long)Math.Abs(Grade(end.X,end.Y)-Grade(lip,y))*ReliefPitch>(long)RoadRise*(run+ServiceLine-Bank)) continue;
                      var trial=new CrossingApproach(span,bank,x,y,end.X,end.Y);
                      if(!DryApproach(trial)) continue;
                      best=score;
                      road=trial;
                  }
                  if(best<long.MaxValue)
                  {
                      cut.Add(road);
                      roads.Add(road);
                      joins.Add(road);
                      connected=true;
                  }
                }
                }
                int first=bends.Count;
                if(!connected && !SurveySwitchback(source,bank,bends,2*ReliefPitch,missed))
                {
                    int timberFrom=FixedTerrain().Count;
                    if(!SurveySwitchback(source,bank,bends,ReliefPitch,missed,timberFrom) &&
                        !SurveySwitchback(source,bank,bends,ReliefPitch,missed,timberFrom,fringe:true,decks:decks)) return false;
                }
                if(bends.Count>first) joins.Add(bends[first]);
            }
            roads.AddRange(bends);
            // Grade only the bank requiring a cut or a stronger footing.
            // Shaping an already supported service link for works on the
            // opposite bank can sever its natural exit through a saddle.
            // Heavy vehicles need a stable abutment. Do not flatten
            // an already usable bank to turn a Ward on a narrower deck.
            int service=0;
            foreach(var road in bends) service|=1<<road.Bank;
            int works=0;
            foreach(var join in joins) works|=1<<join.Bank;
            foreach(var link in causeways)
                if(!SupportsTravel(Hull.Heavy,link.X,link.Y,link.TX,link.TY)) works|=1<<link.Bank;
            if(works==0) return true;
            // Keep the crossing in the costed chain but leave its bed
            // completely out of the earthworks.
            bool OnDeck(CrossingApproach leg)
            {
                foreach(var span in decks)
                    if(leg.X==span.X && leg.Y==span.Y && leg.TX==span.TX && leg.TY==span.TY) return true;
                return false;
            }
            var cuts=roads.FindAll(road=>(works&(1<<road.Bank))!=0 && !OnDeck(road));
            // A dry bank alone can conceal a cliff at a landing. Check
            // real worker support on the finished road before cutting
            // grove edges or committing the surveyed district.
            var before=(causeways,trimmed,reliefSurface,inlandTravel,tidalSpans);
            int radius=Scale.Wall(Hull.Worker);
            var candidate=roads.ToArray();
            var ties=new Landing[Banks];
            bool tied=false;
            while(true)
            {
                tidalSpans=decks.Count==0 ? Array.Empty<TidalSpan>() : decks.ToArray();
                reliefSurface=new ReliefGrid(this,cuts,joins,ties,service);
                for(int i=0;i<tidalSpans.Length;i++)
                {
                    tidalSpans[i]=tidalSpans[i].Surveyed(this);
                    if(tidalSpans[i].ClearDeck(this)) continue;
                    (causeways,trimmed,reliefSurface,inlandTravel,tidalSpans)=before;
                    return false;
                }
                inlandTravel=null;
                causeways=candidate;
                trimmed=null;
                // A diagonal spanning the transition from earthwork to
                // natural ground can combine one new grade with a much
                // steeper original cross-slope. Fit just those disturbed
                // shoulders once, before releasing any pinned landing.
                if(!tied)
                {
                    tied=true;
                    int start=cuts.Count;
                    for(int i=0;i<start;i++)
                    {
                        var leg=cuts[i];
                        if(!leg.Natural || SupportsTravel(Hull.Thimble,leg.X,leg.Y,leg.TX,leg.TY)) continue;
                        int dx=leg.TX-leg.X,dy=leg.TY-leg.Y;
                        int n=(Math.Max(Math.Abs(dx),Math.Abs(dy))+ReliefPitch-1)/ReliefPitch;
                        int x=leg.X,y=leg.Y;
                        for(int k=1;k<=n;k++)
                        {
                            int tx=leg.X+(int)((long)dx*k/n),ty=leg.Y+(int)((long)dy*k/n);
                            if(!SupportsTravel(Hull.Thimble,x,y,tx,ty))
                                cuts.Add(new CrossingApproach(leg.Span,leg.Bank,x,y,tx,ty,leg.HalfWidth));
                            x=tx;y=ty;
                        }
                    }
                    if(cuts.Count>start)
                    {
                        (causeways,trimmed,reliefSurface,inlandTravel,tidalSpans)=before;
                        continue;
                    }
                }
                int failed=-1;
                foreach(var route in roads)
                {
                    if(GroundPassage(route.X,route.Y,route.TX,route.TY,radius,radius,TurnGrade(Hull.Worker)) &&
                        ((service&(1<<route.Bank))==0 || SupportsTravel(Hull.Thimble,route.X,route.Y,route.TX,route.TY))) continue;
                    failed=route.Bank;
                    break;
                }
                if(failed<0)
                {
                    foreach(var join in joins)
                    {
                        int bank=join.Bank;
                        if(Outlet(join,bank) || source==Upstream &&
                            ThroughLanding(bank,source,join.TX,join.TY)) continue;
                        failed=bank;
                        break;
                    }
                }
                if(failed<0) break;
                (causeways,trimmed,reliefSurface,inlandTravel,tidalSpans)=before;
                // Keep the natural exit while releasing only as much of
                // the road side as its final triangle and body sweep need.
                if(!joins.Exists(p=>p.Bank==failed)) return false;
                if(ties[failed]==Landing.Free)
                {
                    // Every grade at this outlet failed the occupied sweep.
                    // Try the next inland landing outside the same earthwork
                    // before rejecting the whole crossing and its district.
                    if(missed.HasValue || source!=Upstream) return false;
                    return TrySeatCrossingApproaches(source,bendsOnly,banks,joins.Find(p=>p.Bank==failed));
                }
                // A straight cut sometimes reaches a dry but isolated
                // toe. Try a switchback before releasing the last natural
                // footing. Each bank can request one such detour.
                if(ties[failed]==Landing.Footing && cut.Exists(p=>p.Bank==failed) &&
                    TrySeatCrossingApproaches(source,bendsOnly|(1<<failed),banks)) return true;
                ties[failed]++;
            }
            if(source==Upstream)
            {
                // Rebind the surviving sections to the actual plane after
                // an engineered route alters a landing or adds a viaduct.
                PublishUpstream(publicDeck,tidalSpans[publicDeck]);
            }
            if(bends.Count!=0) SeatShoulders(bends.FindAll(r=>!r.Natural || OnDeck(r)));
            SurveyCliffs();
            return true;
        }

        // When an outcrop or a grove closes both straight approaches,
        // search the surveyed, dry side of the river. Grade may change,
        // water and the land occupied by genuine obstacles may not.
        private bool SurveySwitchback(int source,int bank,List<CrossingApproach> bends,int step,
            CrossingApproach? missed,int timberFrom=int.MaxValue,bool fringe=false,List<TidalSpan>? decks=null)
        {
            int limit=fringe ? LandMargin+RidgeCoast.FlankReach : LandMargin;
            var abutment=BridgeAnchor(source,bank);
            int side=BankSign(bank);
            int first=source==0 ? ApproachOffset : (abutment.X-OriginX)*side-step;
            int cols=(limit-first)/step+1;
            int rows=(Bottom-ShelfTop)/step+1,slots=checked(cols*rows);
            int X(int i)=>OriginX+side*(first+i%cols*step);
            int Y(int i)=>ShelfTop+i/cols*step;
            // An industrial collector is narrower but taller than the
            // Heavy. Include its turn grade and a supported landing.
            int width=Math.Max(Scale.Wall(Hull.Heavy),Scale.Wall(Hull.Thimble));
            width=Math.Max(width,Scale.Wall(Hull.Worker))+Battlefield.CornerPad;
            int turn=TurnGrade(Hull.Thimble);
            bool Existing(int x,int y,int tx,int ty)=>
                access.DrySegment(x,y,tx,ty,width) && GroundPassage(x,y,tx,ty,width,width,turn);
            double Weight(int from,int to)
            {
                int x=X(from),y=Y(from),tx=X(to),ty=Y(to);
                // The outer half cell belongs to the coastal mesh. Leave
                // the full triangle stencil inside the editable grid.
                if(Math.Max(Math.Abs(x-OriginX),Math.Abs(tx-OriginX))>LandMargin)
                    return Existing(x,y,tx,ty) ? Length(x,y,tx,ty) : double.PositiveInfinity;
                // Trapped between a flood arm and a grove, a road can
                // pare one face of a stand. Keep the full root plate and
                // shoulder inside the dry bank. A diagonal would sweep
                // two faces when SeatShoulders merges straight segments.
                bool trim=!DrySegment(x,y,tx,ty,timberFrom);
                if(trim && (!fringe || (x!=tx && y!=ty) || !DrySegment(x,y,tx,ty,timberFrom,width+RootPlate)))
                    return double.PositiveInfinity;
                double run=Length(x,y,tx,ty);
                if(Existing(x,y,tx,ty)) return run;
                // The first triangle beside the permanent crossing uses
                // a bank edge that cannot take another cut. Carry a loaded turn
                // on its original footing or cut farther inland.
                int near=Math.Min(Math.Abs(x-OriginX),Math.Abs(tx-OriginX));
                if(near<Bank+width+ReliefPitch && !SupportsTravel(Hull.Thimble,x,y,tx,ty))
                    return double.PositiveInfinity;
                if(!CanCut(x,y,tx,ty)) return double.PositiveInfinity;
                // Prefer a pass over a ridge. Price earthwork by how much
                // rise exceeds the construction grade, in metres of run.
                double rise=Math.Abs(Grade(x,y)-Grade(tx,ty));
                double cut=Math.Max(0,rise*ReliefPitch/RoadRise-run);
                return run+2*LaneHalfWidth+cut+cut*cut/ReliefPitch+(trim ? 2*width : 0);
            }
            var parent=ArrayPool<int>.Shared.Rent(slots);
            try
            {
                int approach=-1,exit=-1;
                TidalSpan span=default;
                bool Exit(int i)
                {
                    int x=X(i),y=Y(i);
                    if(missed is CrossingApproach prior && bank==prior.Bank &&
                        Math.Max(Math.Abs(x-prior.TX),Math.Abs(y-prior.TY))<=prior.GradingExtent) return false;
                    if(!Existing(x,y,x,y)) return false;
                    if(!MainlandAccess(bank,x,y))
                        return source==Upstream && ThroughLanding(bank,source,x,y);
                    // The worker's access component can cross a shelf too
                    // steep for a loaded chassis. Keep extending the cut
                    // until the hauler can leave the landing on this bank.
                    var landing=new CrossingApproach(source,bank,x,y,x,y,width,true);
                    if(!Outlet(landing,bank,Hull.Thimble))return false;
                    // A walkable terrace may be a cliff above the dry
                    // abutment. Carry the road inland until it can meet
                    // the district at the actual grade of the exit.
                    return exit<0 || Math.Abs(Grade(x,y)-span.EndHeight)*(double)ReliefPitch<=
                        Length(x,y,span.TX,span.TY)*Math.Min(RoadRise,2*turn/3);
                }
                int Walk()=>Battlefield.SurveyPass(cols,rows,parent,Weight,
                    i=>Math.Abs(Y(i)-abutment.Y)<=LaneHalfWidth &&
                        (source==0 || Existing(abutment.X,abutment.Y,X(i),Y(i))),
                    i=>Y(i)>ShelfTop+LaneHalfWidth && Y(i)<Bottom-LaneHalfWidth,
                    Exit,
                    approach,exit,Length(span.X,span.Y,span.TX,span.TY));
                int current=Walk();
                if(current<0 && decks!=null && TryTidalSpan(bank,first,width,cols,rows,parent,Weight,Exit,decks,out span))
                {
                    int Node(int x,int y)
                    {
                        int col=((x-OriginX)*side-first)/step,row=(y-ShelfTop)/step;
                        int id=row*cols+col;
                        if(col<1 || col>=cols || (uint)row>=rows || X(id)!=x || Y(id)!=y)
                            throw new InvalidOperationException("Tidal landing outside the approach survey.");
                        return id;
                    }
                    approach=Node(span.X,span.Y);
                    exit=Node(span.TX,span.TY);
                    current=Walk();
                }
                if(current<0) return false;
                while(parent[current]>=0)
                {
                    int last=current,prev=parent[current],offset=current-prev;
                    if(prev==approach && current==exit)
                    {
                        // The physical deck has its own surface. The route
                        // hint preserves continuous travel in either direction.
                        decks!.Add(span);
                        bends.Add(new CrossingApproach(source,bank,span.X,span.Y,span.TX,span.TY,span.HalfWidth,true));
                        current=prev;
                        continue;
                    }
                    bool natural=Existing(X(prev),Y(prev),X(current),Y(current));
                    while(parent[prev]>=0 && !(parent[prev]==approach && prev==exit) && prev-parent[prev]==offset &&
                        natural==Existing(X(parent[prev]),Y(parent[prev]),X(prev),Y(prev)))
                        prev=parent[prev];
                    bends.Add(new CrossingApproach(source,bank,X(prev),Y(prev),X(last),Y(last),width,natural));
                    current=prev;
                }
                return true;
            }
            finally { ArrayPool<int>.Shared.Return(parent); }
        }

        private bool DrySegment(int x,int y,int tx,int ty,int timberFrom=int.MaxValue,int core=0)
        {
            int radius=Scale.Wall(Hull.Worker),cx=(x+tx)>>1,cy=(y+ty)>>1;
            int hx=((Math.Abs(tx-x)+1)>>1)+radius,hy=((Math.Abs(ty-y)+1)>>1)+radius;
            return access.DrySegment(x,y,tx,ty,radius,timberFrom,core) && !MeetsWorkyard(cx,cy,hx,hy);
        }

        // The submerged grid and its interpolated neighbours are fixed.
        // An unsupported path across them cannot be repaired by grading.
        private bool CanCut(int x,int y,int tx,int ty)
        {
            int r=Scale.Wall(Hull.Worker)+2*ReliefPitch;
            return !TidalBank((x+tx)>>1,(y+ty)>>1,(Math.Abs(tx-x)+1)/2+r,(Math.Abs(ty-y)+1)/2+r) ||
                DryTidalSweep(x,y,tx,ty,r,r) || SupportsTravel(Hull.Worker,x,y,tx,ty);
        }

        private bool DryApproach(CrossingApproach road)
        {
            int direction=Math.Sign(road.TX-road.X),x=road.X,y=road.Y;
            while(x!=road.TX)
            {
                int tx=x+direction*Math.Min(ReliefPitch,Math.Abs(road.TX-x)),ty=road.Centre(tx);
                if(!DrySegment(x,y,tx,ty) || !CanCut(x,y,tx,ty)) return false;
                x=tx;y=ty;
            }
            return true;
        }

        // Founding sites are selected after these works and keep the
        // resulting road clear. Only the public yards exist at this stage.
        private bool MeetsWorkyard(int x,int y,int hx,int hy)
        {
            for(int bank=0;bank<Banks;bank++)
            for(int i=0;i<WorkyardCount;i++)
            {
                var p=Workyard(bank,i);
                if(Math.Abs(p.X-x)<=hx+p.Width && Math.Abs(p.Y-y)<=hy+p.Depth) return true;
            }
            return false;
        }

        internal sealed partial class ReliefGrid
        {
            internal ReliefGrid(RidgeMap map,List<CrossingApproach> roads,List<CrossingApproach> joins,Landing[] ties,int service)
            {
                var source=map.ReliefSurface;
                Left=source.Left;Right=source.Right;Top=source.Top;Bottom=source.Bottom;
                Rock=source.Rock;range=source.range;Headland=source.Headland;south=source.south;
                drainageY=source.drainageY;columns=source.columns;
                samples=(int[])source.samples.Clone();
                GradeRoads(map,roads,joins,ties,service);
                RefreshMaximum();
            }

            // Bound both orthogonal components of a triangle. Even on
            // a diagonal sqrt(2) * RoadRise is below the cliff threshold.
            // Constrain only the swept road and joins. Blend any actual cut or
            // fill back into the relief after fixing the travelled surface.
            private void GradeRoads(RidgeMap map,List<CrossingApproach> roads,List<CrossingApproach> joins,Landing[] ties,int service)
            {
                int trackRise=Math.Min(RoadRise,2*map.TurnGrade(Hull.Thimble)/3);
                var source=map.ReliefSurface.samples;
                var engineered=new HashSet<int>();
                var cells=new Dictionary<int,int>();
                var order=new List<int>();
                foreach(var road in roads)
                {
                    int dx=road.TX-road.X,dy=road.TY-road.Y;
                    int n=(Math.Max(Math.Abs(dx),Math.Abs(dy))+Pitch-1)/Pitch;
                    int extent=road.GradingExtent;
                    for(int k=0;k<=n;k++)
                    {
                        int x=road.X+(int)((long)k*dx/n),y=road.Y+(int)((long)k*dy/n);
                        for(int j=Math.Max(1,(y-Top-extent+Pitch-1)/Pitch);
                            j<=(y-Top+extent)/Pitch && Top+(j+1)*Pitch<=Bottom;j++)
                        // The seam's guard samples remain immutable. Carry
                        // their grade into the constraint solve because the
                        // outermost half triangle supports real travel.
                        for(int i=Math.Max(0,(x-Left-extent+Pitch-1)/Pitch);
                            i<=(x-Left+extent)/Pitch && i<columns;i++)
                        {
                            int cell=j*columns+i;
                            if(!road.Natural) engineered.Add(cell);
                            if(cells.TryAdd(cell,order.Count)) order.Add(cell);
                        }
                    }
                }
                // Extend the surveyed running plane through each dry
                // abutment. Cover the triangles under both rails and slope
                // the surrounding shoulder back into the natural ground.
                foreach(var span in map.tidalSpans)
                {
                    void Seat(int x,int y)
                    {
                        int extent=span.HalfWidth+Pitch;
                        int apron=2*extent;
                        for(int j=Math.Max(1,(y-Top-apron+Pitch-1)/Pitch);
                            j<=(y-Top+apron)/Pitch && Top+(j+1)*Pitch<=Bottom;j++)
                        for(int i=Math.Max(1,(x-Left-apron+Pitch-1)/Pitch);
                            i<=(x-Left+apron)/Pitch && i+1<columns;i++)
                        {
                            int p=j*columns+i;
                            int ax=Left+i*Pitch,ay=Top+j*Pitch;
                            engineered.Add(p);
                            if(cells.TryAdd(p,order.Count)) order.Add(p);
                            if(FixedBank(source,p)) continue;
                            int h=span.Plane(ax,ay);
                            if(!span.Contains(ax,ay,Pitch,Pitch))
                            {
                                if(Math.Abs(ax-x)<=extent && Math.Abs(ay-y)<=extent)
                                    samples[p]=span.Height(ax,ay);
                                continue;
                            }
                            // The first row carries the full steel width.
                            // Toward the water, cut any protruding rock
                            // without filling the hollow under the girder.
                            int dist=span.X==span.TX ? Math.Abs(ay-y) : Math.Abs(ax-x);
                            if(h>RidgeCoast.Water) samples[p]=dist<=extent ? h : Math.Min(h,source[p]);
                        }
                    }
                    Seat(span.X,span.Y);
                    Seat(span.TX,span.TY);
                }
                int count=order.Count;
                var lower=new int[count];
                var upper=new int[count];
                var fixedGrade=new bool[count];
                var queue=new Queue<int>(count);
                // Keep the existing two-way exit onto the mainland. An
                // isolated level pad at the road tip is not a connection.
                // Pin only triangles carrying actual, supported neighbours.
                int half=map.Scale.Wall(Hull.Worker);
                int reach=LaneHalfWidth+Pitch+half;
                foreach(var join in joins)
                {
                    int bank=join.Bank;
                    Landing tie=ties[bank];
                    if(tie==Landing.Free) continue;
                    long setback=tie==Landing.Footing ?
                        (long)(Pitch+half)*Math.Max(Math.Abs(join.TX-join.X),Math.Abs(join.TY-join.Y)) : 0;
                    for(int dy=-reach/Pitch;dy<=reach/Pitch;dy++)
                    for(int dx=-reach/Pitch;dx<=reach/Pitch;dx++)
                    {
                        int x=join.TX+dx*Pitch,y=join.TY+dy*Pitch;
                        if(!map.MainlandAccess(bank,x,y)) continue;
                        for(int j=(y-Top-half)/Pitch;j<=(y-Top+half)/Pitch+1;j++)
                        for(int i=(x-Left-half)/Pitch;i<=(x-Left+half)/Pitch+1;i++)
                        {
                            if(tie!=Landing.Fixed &&
                                (long)(Left+i*Pitch-join.TX)*(join.TX-join.X)+
                                (long)(Top+j*Pitch-join.TY)*(join.TY-join.Y)<setback) continue;
                            if(cells.TryGetValue(j*columns+i,out int k)) fixedGrade[k]=true;
                        }
                    }
                }
                for(int i=0;i<count;i++)
                {
                    int p=order[i];
                    lower[i]=upper[i]=samples[p];
                    // Do not alter a bridge shoe, a water vertex or even
                    // the dry end of an interpolated shoreline triangle.
                    fixedGrade[i]|=RoadLock(source,p,map.tidalSpans);
                    queue.Enqueue(i);
                }

                // Propagate the two limiting slopes in opposite directions.
                // Their midpoint balances the cut into a ridge with the fill
                // beneath it, leaving already supported terrain unchanged.
                void Relax()
                {
                    while(queue.Count!=0)
                    {
                        int id=queue.Dequeue(),p=order[id];
                        void Link(int v)
                        {
                            if(!cells.TryGetValue(v,out int k)) return;
                            // A cut can change a dry, previously passable
                            // triangle several cells beyond its shoulder.
                            // Keep natural relief, but bound any *new* slope
                            // there by the same hauler grade as the cut.
                            int bank=RidgeBridgePermit.BankOf(Left+(p%columns)*Pitch);
                            int rise=(service&(1<<bank))!=0 ? trackRise : RoadRise;
                            if(!engineered.Contains(p) && !engineered.Contains(v))
                                rise=Math.Max(rise,Math.Abs(source[p]-source[v]));
                            int high=upper[id]+rise,low=lower[id]-rise;
                            if(upper[k]<=high && lower[k]>=low) return;
                            upper[k]=Math.Min(upper[k],high);
                            lower[k]=Math.Max(lower[k],low);
                            queue.Enqueue(k);
                        }
                        if(p%columns+1<columns) Link(p+1);
                        if(p%columns>0) Link(p-1);
                        Link(p+columns);Link(p-columns);
                    }
                }
                Relax();
                for(int i=0;i<count;i++)
                {
                    if(fixedGrade[i])
                    {
                        lower[i]=upper[i]=samples[order[i]];
                        queue.Enqueue(i);
                    }
                    else
                    {
                        samples[order[i]]=(upper[i]+lower[i])>>1;
                        upper[i]=int.MaxValue/2;
                        lower[i]=int.MinValue/2;
                    }
                }
                // Blend back to the exact unchanged channel and shoreline.
                Relax();
                // Pins on steep shorelines can disagree. Keep every
                // wet contact and both bridge shoes fixed, but continue
                // the upper bank's falling slope across the dry road.
                // The lower envelope is continuous along its neighbours.
                for(int i=0;i<count;i++)
                    if(!fixedGrade[i])
                        samples[order[i]]=Math.Clamp(samples[order[i]],lower[i],Math.Max(lower[i],upper[i]));
                GradeShoulders(source,cells,order,map.tidalSpans);
            }

            // Carry a cut or fill out to the hillside rather than stopping
            // at the lane's rectangular sampling limit. Leave the grade
            // itself, bridge seats and interpolated water edges untouched.
            private void GradeShoulders(int[] source,Dictionary<int,int> cells,List<int> order,TidalSpan[] spans)
            {
                var apron=new Dictionary<int,(int cut,int fill)>();
                int rows=source.Length/columns;
                foreach(int p in order)
                {
                    int shift=samples[p]-source[p];
                    if(shift==0 || (cells.ContainsKey(p-1) && cells.ContainsKey(p+1) &&
                        cells.ContainsKey(p-columns) && cells.ContainsKey(p+columns))) continue;
                    int depth=Math.Abs(shift),x=p%columns,y=p/columns;
                    // Rock can rise by a surveyed cliff step over each
                    // pitch. Give loose fill the gentler road slope.
                    int slope=shift<0 ? CliffRise : RoadRise;
                    int radius=Pitch+(int)((long)depth*Pitch/slope);
                    int reach=radius/Pitch;
                    for(int j=Math.Max(1,y-reach);j<=Math.Min(rows-2,y+reach);j++)
                    for(int i=Math.Max(1,x-reach);i<=Math.Min(columns-2,x+reach);i++)
                    {
                        int q=j*columns+i;
                        if(cells.ContainsKey(q)) continue;
                        int dx=(i-x)*Pitch,dy=(j-y)*Pitch;
                        long square=(long)dx*dx+(long)dy*dy;
                        if(square>=(long)radius*radius) continue;
                        int run=(int)Math.Sqrt(square);
                        int bank=shift<0 ? source[q]-samples[p] : samples[p]-source[q];
                        int excess=bank-(int)((long)run*RoadRise/Pitch);
                        if(excess<=0) continue;
                        // Round the crest and toe. An intervening hollow
                        // or spur that already meets the batter needs no work.
                        int weight=Landform.Ramp(radius-run,0,radius);
                        int work=Math.Min(excess,Landform.Blend(0,Math.Min(bank,depth+run),weight));
                        if(work<=0) continue;
                        apron.TryGetValue(q,out var edge);
                        if(work<=(shift<0?edge.cut:edge.fill)) continue;
                        // A second road or a tidal gap separates two shoulders.
                        int steps=Math.Max(Math.Abs(i-x),Math.Abs(j-y));
                        int step=1;
                        for(;step<steps;step++)
                        {
                            int r=((y*(steps-step)+j*step+steps/2)/steps)*columns+
                                (x*(steps-step)+i*step+steps/2)/steps;
                            if(cells.ContainsKey(r) || RoadLock(source,r,spans)) break;
                            if(shift<0 ? source[r]<=samples[p] : source[r]>=samples[p]) break;
                        }
                        if(step!=steps) continue;
                        if(shift<0) edge.cut=work;
                        else edge.fill=work;
                        apron[q]=edge;
                    }
                }
                // Round the scallops where neighbouring batter fans meet.
                // Keep the road and the natural toe fixed while diffusing
                // the intervening crease over a lane half-width.
                var skirt=new List<(int cell,bool cut)>(apron.Count);
                foreach(var item in apron)
                {
                    int q=item.Key;
                    int shift=item.Value.fill-item.Value.cut;
                    if(shift==0 || RoadLock(source,q,spans)) continue;
                    samples[q]=source[q]+shift;
                    skirt.Add((q,shift<0));
                }
                var next=new int[skirt.Count];
                for(int span=0;span<LaneHalfWidth;span+=Pitch/2)
                {
                    for(int k=0;k<skirt.Count;k++)
                    {
                        var (q,cut)=skirt[k];
                        int Axis(int row)=>samples[row-1]+2*samples[row]+samples[row+1];
                        int h=(Axis(q-columns)+2*Axis(q)+Axis(q+columns)+8)>>4;
                        next[k]=cut ? Math.Min(source[q],h) : Math.Max(source[q],h);
                    }
                    for(int k=0;k<skirt.Count;k++)samples[skirt[k].cell]=next[k];
                }
            }

            private bool RoadLock(int[] source,int p,TidalSpan[] spans)
            {
                // A shoulder below the steel must not push a triangle
                // through a rail. Freeze its complete support stencil.
                foreach(ref readonly var span in spans.AsSpan())
                {
                    int x=Left+p%columns*Pitch,y=Top+p/columns*Pitch,r=span.HalfWidth+Pitch;
                    if(span.Contains(x,y,Pitch,Pitch) ||
                        Math.Abs(span.X-x)<=r && Math.Abs(span.Y-y)<=r ||
                        Math.Abs(span.TX-x)<=r && Math.Abs(span.TY-y)<=r) return true;
                }
                return FixedBank(source,p);
            }

            private bool FixedBank(int[] source,int p)
            {
                if(p%columns==0 || p%columns==columns-1 ||
                    Math.Abs(Left+(p%columns)*Pitch-OriginX)<=Bank) return true;
                for(int row=-1;row<=1;row++)
                for(int col=-1;col<=1;col++)
                    if(source[p+row*columns+col]<=RidgeCoast.Water) return true;
                return false;
            }
        }
    }

    public static partial class Battlefield
    {
        private struct ApproachNode : IFrontierEntry
        {
            public int Heap { get; set; }
            public int Position { get; set; }
        }

        // One bounded survey-lattice frontier. Resolve equal costs by
        // cell id, with a single mutable heap entry per discovered cell.
        internal static int SurveyPass(int columns,int rows,int[] parent,Func<int,int,double> weight,
            Func<int,bool> source,Func<int,bool> inside,Func<int,bool> exit,int from,int to,double length)
        {
            int count=checked(columns*rows);
            var nodes=ArrayPool<ApproachNode>.Shared.Rent(count);
            var costs=ArrayPool<double>.Shared.Rent(count);
            try
            {
                Array.Clear(nodes,0,count);
                parent.AsSpan(0,count).Fill(-2);
                costs.AsSpan(0,count).Fill(double.PositiveInfinity);
                var frontier=new Frontier<ApproachNode>(nodes.AsSpan(0,count),costs.AsSpan(0,count));
                for(int i=1;i<count;i+=columns)
                {
                    if(!source(i)) continue;
                    costs[i]=0;
                    parent[i]=-1;
                    frontier.Decrease(i);
                }
                for(int id=frontier.Take();id>=0;id=frontier.Take())
                {
                    if(exit(id)) return id;
                    // Both dry approaches still use the ordinary surveyed
                    // edges. Only this measured span can cross the water.
                    if(id==from && inside(to) && costs[to]>costs[id]+length)
                    {
                        costs[to]=costs[id]+length;
                        parent[to]=id;
                        frontier.Decrease(to);
                    }
                    int row=id/columns,col=id%columns;
                    for(int j=Math.Max(0,row-1);j<=row+1 && j<rows;j++)
                    for(int i=Math.Max(1,col-1);i<=col+1 && i<columns;i++)
                    {
                        int next=j*columns+i;
                        if(costs[next]<=costs[id] || !inside(next)) continue;
                        double cost=costs[id]+weight(id,next);
                        // A right-angle turn consumes a lane shoulder.
                        // Prefer a through bend to a hairpin when the
                        // alternative saves less than that turning room.
                        if(parent[id]>=0)
                        {
                            int dx=col-parent[id]%columns,dy=row-parent[id]/columns;
                            int dot=(i-col)*dx+(j-row)*dy;
                            if(dot<0) cost+=2*LaneHalfWidth;
                            else if(dot==0) cost+=LaneHalfWidth;
                        }
                        if(costs[next]<=cost) continue;
                        costs[next]=cost;
                        parent[next]=id;
                        frontier.Decrease(next);
                    }
                }
                return -1;
            }
            finally
            {
                ArrayPool<ApproachNode>.Shared.Return(nodes);
                ArrayPool<double>.Shared.Return(costs);
            }
        }
    }
}
