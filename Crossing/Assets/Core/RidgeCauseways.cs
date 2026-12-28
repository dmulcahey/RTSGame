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
            internal CrossingApproach(int span,int x,int y,int tx,int ty,int width=LaneHalfWidth,bool natural=false)
            { Span=span;X=x;Y=y;TX=tx;TY=ty;HalfWidth=width;Natural=natural; }
            internal int Bank=>RidgeBridgePermit.BankOf(TX);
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

        private void InheritCrossingApproaches(RidgeMap prior)
        {
            if(prior.causeways.Length==0) return;
            causeways=prior.causeways;
            Array.Copy(prior.woodShapes,woodShapes,woodShapes.Length);
            Array.Copy(prior.woodland,woodland,woodland.Length);
            reliefSurface=prior.ReliefSurface;
            // A regional study keeps the same public grade and approaches.
            // Its roots and their spatial index must come from its own recipe.
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if(landscapeCanopy==null)
#endif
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
            // A public service track joins the permanent abutments. Give
            // the rolling chassis one turning apron immediately past the
            // end of the steel, with the same outer width as the assembly.
            for(int bank=0;bank<Banks;bank++)
            {
                int side=BankSign(bank),link=OriginX+side*ServiceLine;
                roads.Add(new CrossingApproach(0,link,MainY,link,BypassY,BridgeHalfWidth));
                for(int i=0;i<2;i++)
                    roads.Add(new CrossingApproach(i,OriginX+side*Bank,SpanY(i),
                        link,SpanY(i),BridgeHalfWidth));
            }
            return roads.ToArray();
        }

        internal enum Landing : byte { Fixed, Road, Footing, Free }

        // The engineered centre line may end on an isolated pad. Rewalk
        // the local survey lattice after grading until the whole swept
        // body is past the landing cut and back on its original district.
        private bool Outlet(CrossingApproach join,int bank)
        {
            int radius=Scale.Wall(Hull.Worker);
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
                    if(MainlandAccess(bank,p.X,p.Y)) return true;
                    continue;
                }
                for(int y=p.Y-AccessPitch;y<=p.Y+AccessPitch;y+=AccessPitch)
                for(int x=p.X-AccessPitch;x<=p.X+AccessPitch;x+=AccessPitch)
                {
                    if(seen.Contains((x,y)) || !access.Supports(p.X,p.Y,x,y)) continue;
                    seen.Add((x,y));
                    next.Enqueue((x,y));
                }
            }
            return false;
        }

        private bool TrySeatCrossingApproaches()
        {
            var roads=new List<CrossingApproach>(causeways);
            var joins=new List<CrossingApproach>();
            var cut=new List<CrossingApproach>();
            var bends=new List<CrossingApproach>();
            for(int bank=0;bank<Banks;bank++)
            {
                bool connected=false;
                for(int span=0;span<2;span++)
                {
                  int sign=BankSign(bank),x=OriginX+sign*ServiceLine,y=SpanY(span);
                  int lip=OriginX+sign*Bank;
                  if(MainlandAccess(bank,lip,y) && access.Supports(OriginX+sign*ApproachOffset,y,lip,y))
                  { connected=true;continue; }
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
                      var trial=new CrossingApproach(span,x,y,end.X,end.Y);
                      if(!DryApproach(trial)) continue;
                      if(span==1 && cut.Count>0 && cut[cut.Count-1].X==x)
                      {
                          var other=cut[cut.Count-1];
                          int last=sign>0 ? Math.Min(end.X,other.TX) : Math.Max(end.X,other.TX);
                          if(other.Centre(last)-trial.Centre(last)<2*(LaneHalfWidth+3*ReliefPitch)) continue;
                      }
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
                int first=bends.Count;
                if(!connected && !SurveySwitchback(bank,bends,2*ReliefPitch) &&
                    !SurveySwitchback(bank,bends,ReliefPitch,FixedTerrain().Count)) return false;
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
            var cuts=roads.FindAll(road=>(works&(1<<road.Bank))!=0);
            // A dry bank alone can conceal a cliff at a landing. Check
            // real worker support on the finished road before cutting
            // grove edges or committing the surveyed district.
            var before=(causeways,trimmed,reliefSurface,inlandTravel);
            int radius=Scale.Wall(Hull.Worker);
            var candidate=roads.ToArray();
            var ties=new Landing[Banks];
            while(true)
            {
                reliefSurface=new ReliefGrid(this,cuts,joins,ties,service);
                inlandTravel=null;
                causeways=candidate;
                trimmed=null;
                int failed=-1;
                foreach(var route in roads)
                {
                    if(GroundPassage(route.X,route.Y,route.TX,route.TY,radius,radius,TurnGrade(Hull.Worker))) continue;
                    failed=route.Bank;
                    break;
                }
                if(failed<0)
                {
                    foreach(var join in joins)
                    {
                        int bank=join.Bank;
                        if(Outlet(join,bank)) continue;
                        failed=bank;
                        break;
                    }
                }
                if(failed<0) break;
                (causeways,trimmed,reliefSurface,inlandTravel)=before;
                // Keep the natural exit while releasing only as much of
                // the road side as its final triangle and body sweep need.
                if(ties[failed]==Landing.Free || !joins.Exists(p=>p.Bank==failed)) return false;
                ties[failed]++;
            }
            if(bends.Count!=0) SeatShoulders(bends.FindAll(static r=>!r.Natural));
            SurveyCliffs();
            return true;
        }

        // When an outcrop or a grove closes both straight approaches,
        // search the surveyed, dry side of the river. Grade may change,
        // water and the land occupied by genuine obstacles may not.
        private bool SurveySwitchback(int bank,List<CrossingApproach> bends,int step,int timberFrom=int.MaxValue)
        {
            int side=BankSign(bank),cols=(LandMargin-ApproachOffset)/step+1;
            int rows=(Bottom-ShelfTop)/step+1,slots=checked(cols*rows);
            int X(int i)=>OriginX+side*(ApproachOffset+i%cols*step);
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
                if(!DrySegment(x,y,tx,ty,timberFrom)) return double.PositiveInfinity;
                double run=Length(x,y,tx,ty);
                if(Existing(x,y,tx,ty)) return run;
                // Prefer a pass over a ridge. Price earthwork by how much
                // rise exceeds the construction grade, in metres of run.
                double rise=Math.Abs(Grade(x,y)-Grade(tx,ty));
                double cut=Math.Max(0,rise*ReliefPitch/RoadRise-run);
                return run+2*LaneHalfWidth+cut+cut*cut/ReliefPitch;
            }
            var parent=ArrayPool<int>.Shared.Rent(slots);
            try
            {
                int current=Battlefield.SurveyPass(cols,rows,parent,Weight,
                    i=>Y(i)>=BypassY && Y(i)<=MainY,
                    i=>Y(i)>ShelfTop+LaneHalfWidth && Y(i)<Bottom-LaneHalfWidth,
                    i=>MainlandAccess(bank,X(i),Y(i)) && Existing(X(i),Y(i),X(i),Y(i)));
                if(current<0) return false;
                while(parent[current]>=0)
                {
                    int last=current,prev=parent[current],offset=current-prev;
                    bool natural=Existing(X(prev),Y(prev),X(current),Y(current));
                    while(parent[prev]>=0 && prev-parent[prev]==offset &&
                        natural==Existing(X(parent[prev]),Y(parent[prev]),X(prev),Y(prev)))
                        prev=parent[prev];
                    bends.Add(new CrossingApproach(0,X(prev),Y(prev),X(last),Y(last),width,natural));
                    current=prev;
                }
                return true;
            }
            finally { ArrayPool<int>.Shared.Return(parent); }
        }

        private bool DrySegment(int x,int y,int tx,int ty,int timberFrom=int.MaxValue)
        {
            int radius=Scale.Wall(Hull.Worker),cx=(x+tx)>>1,cy=(y+ty)>>1;
            int hx=((Math.Abs(tx-x)+1)>>1)+radius,hy=((Math.Abs(ty-y)+1)>>1)+radius;
            return access.DrySegment(x,y,tx,ty,radius,timberFrom) && !MeetsWorkyard(cx,cy,hx,hy);
        }

        private bool DryApproach(CrossingApproach road)
        {
            int direction=Math.Sign(road.TX-road.X),x=road.X,y=road.Y;
            while(x!=road.TX)
            {
                int tx=x+direction*Math.Min(ReliefPitch,Math.Abs(road.TX-x)),ty=road.Centre(tx);
                if(!DrySegment(x,y,tx,ty)) return false;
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
                Rock=source.Rock;Headland=source.Headland;south=source.south;
                drainageY=source.drainageY;columns=source.columns;
                samples=(int[])source.samples.Clone();
                GradeRoads(map,roads,joins,ties,service);
                RefreshMaximum();
            }

            // Bound both orthogonal components of a triangle. Even on
            // a diagonal sqrt(2) * RoadRise is below the cliff threshold.
            // Use only cells swept by this road, including its end joins.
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
                        for(int i=Math.Max(1,(x-Left-extent+Pitch-1)/Pitch);
                            i<=(x-Left+extent)/Pitch && i+1<columns;i++)
                        {
                            int cell=j*columns+i;
                            if(!road.Natural) engineered.Add(cell);
                            if(cells.TryAdd(cell,order.Count)) order.Add(cell);
                        }
                    }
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
                    bool locked=Math.Abs(Left+(p%columns)*Pitch-OriginX)<=Bank;
                    for(int row=-1;row<=1 && !locked;row++)
                    for(int col=-1;col<=1;col++)
                        if(samples[p+row*columns+col]<=RidgeCoast.Water) locked=true;
                    fixedGrade[i]|=locked;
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
                            // Off the actual cuts preserve the original
                            // terrain. A neighbour can influence this
                            // edge only to join an engineered landing.
                            int rise=RoadRise;
                            if(!engineered.Contains(p) && !engineered.Contains(v))
                                rise=Math.Max(rise,Math.Abs(source[p]-source[v]));
                            else if((service&(1<<RidgeBridgePermit.BankOf(Left+(p%columns)*Pitch)))!=0)
                                rise=trackRise;
                            int high=upper[id]+rise,low=lower[id]-rise;
                            if(upper[k]<=high && lower[k]>=low) return;
                            upper[k]=Math.Min(upper[k],high);
                            lower[k]=Math.Max(lower[k],low);
                            queue.Enqueue(k);
                        }
                        Link(p+1);Link(p-1);Link(p+columns);Link(p-columns);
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
                for(int i=0;i<count;i++)
                    if(!fixedGrade[i] && lower[i]<=upper[i])
                        samples[order[i]]=Math.Clamp(samples[order[i]],lower[i],upper[i]);
            }
        }
    }

    public static partial class Battlefield
    {
        // One bounded survey-lattice frontier. Resolve equal costs by
        // cell id, with a single mutable heap entry per discovered cell.
        internal static int SurveyPass(int columns,int rows,int[] parent,Func<int,int,double> weight,
            Func<int,bool> source,Func<int,bool> inside,Func<int,bool> exit)
        {
            int count=checked(columns*rows);
            var nodes=ArrayPool<ApproachNode>.Shared.Rent(count);
            var costs=ArrayPool<double>.Shared.Rent(count);
            try
            {
                Array.Clear(nodes,0,count);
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
