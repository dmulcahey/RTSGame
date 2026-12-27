#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Each family retains the same four size/density profiles and the
        // accepted survey's spine. Never include private basin occupancy.
        public const int WildVersion=9, FeederVersion=10;
        private const int BaseGroves=4;
        public bool Wilds=>ProfileOffset!=0;
        public bool FeederWoods=>ProfileOffset>=FeederOffset;
        public RidgeMap WithWilds()=>Wilds ? this : WithWilds(FeederVersion);

        // Reproduce either generation from the same accepted v8 survey.
        // Loading a saved board or changing its density never upgrades it.
        public RidgeMap WithWilds(int version)
        {
            int offset=version switch
            {
                WildVersion=>WildOffset,
                FeederVersion=>FeederOffset,
                _=>throw new ArgumentOutOfRangeException(nameof(version))
            };
            if(Wilds && version==BoardVersion) return this;
            if(Wilds) throw new InvalidOperationException("Choose the original Frontier survey to change generations.");
            if(!Frontier) throw new InvalidOperationException("Choose a Frontier profile first.");
            var raw=(int[])plan.Clone();
            raw[Extension]+=offset*ShelfVariants;
            return Revised(raw);
        }

        // Separate integer draws by role, so a richer profile cannot move a
        // feeder or reshuffle a previously accepted loading face. 100 mm grid.
        private int WildRange(int key,int low,int high)
        {
            unchecked
            {
                uint value=(uint)(Dress(0)+30000)*60001u+(uint)(Dress(1)+30000);
                value+=(uint)key*0x9e3779b9u;
                value=(value^(value>>16))*0x7feb352du;
                value=(value^(value>>15))*0x846ca68bu;
                value^=value>>16;
                return low+100*(int)(value%(uint)((high-low)/100+1));
            }
        }

        // Build this before any passage or occupancy state exists. Use
        // public service points, including *every* prospective home. Never
        // reserve a private deployment. Actual access lanes and turning
        // points leave their shoulders available for regrowth.
        private RidgeTileRanges WoodClearance()
        {
            var keep=FixedTerrain();
            keep.AddRange(Footprints(Clearance));
            void Access((int X,int Y) p) =>
                keep.Add((p.X-Clearance,p.Y-Clearance,p.X+Clearance,p.Y+Clearance));
            for(int seat=0;seat<Banks;seat++)
            {
                foreach(var (start,end) in RoadLinks(seat,reserve:true))
                {
                    Access(start);
                    Access(end);
                }
                for(int gate=0;gate<2;gate++)
                {
                    int x=OriginX+BankSign(seat)*GateRadius(gate);
                    keep.Add((x-Clearance,SouthY-Spine+RingDiameter/2,x+Clearance,MinY+Clearance));
                }
                for(int i=0;i<WorkyardCount;i++) Access(WorkyardEntrance(seat,i));
                for(int i=0;i<StartsPerBank;i++)
                {
                    int pad=Candidate(seat,i);
                    var home=Pad(pad);
                    const int court=RidgeHomestead.Radius;
                    keep.Add((home.X-court,home.Y-court,home.X+court,home.Y+court));
                    for(int j=0;j<=SlotCount+GuardStartCount;j++) Access(StartAt(seat,pad,j));
                }
            }
            for(int i=0;i<PadCount;i++)
            {
                Access(BuildAt(i));
                if(Structure(i)==Hull.Tower) continue;
                for(int j=0;j<SlotCount;j++) { Access(ExitAt(i,j)); Access(DeliveryAt(i,j,false)); }
                for(int j=0;j<BerthCount;j++) Access(Muster(i,j));
            }
            for(int i=0;i<DrySites;i++)
            for(int j=0;j<SlotCount;j++) Access(PickupAt(i,j));
            return new RidgeTileRanges(OriginX-Margin,Top,OriginX+Margin,Bottom,keep.ToArray());
        }

        // Relative moisture and shelter from a three-cell catchment. Favour
        // concave ground, damp toes and stream margins over exposed crests
        // or sheer faces. All samples come from the actual survey and all
        // draws are integer public-profile terms, independent of a renderer.
        private int WoodHabitat(int x,int y)
        {
            const int step=3*ReliefPitch;
            int h=Grade(x,y);
            int a=Grade(x-step,y),b=Grade(x+step,y),c=Grade(x,y-step),d=Grade(x,y+step);
            int drainage=Math.Clamp(a+b+c+d-4*h,-step,step);
            int slope=Math.Abs(a-b)+Math.Abs(c-d);
            int damp=Math.Max(0,step-h)/4;
            return drainage+damp-Math.Max(0,slope-step/2);
        }

        // V22 keeps one feature per resource, including its health, owner
        // and visibility. Root a connected seed group, then let younger
        // stands compete for light outside it. The old sector chooses a
        // starting neighbourhood only. It is not a clip mask for the crown.
        private WoodShape[] GrowWoods(RidgeTileRanges reserved)
        {
            var shapes=new WoodShape[RidgeFeature.Limit];
            var sea=Coast!;
            var trees=new List<(int X,int Y,int Width,int Depth)>();
            var touching=new List<int>();

            // A branch touching two disconnected parts of the same stand
            // can close a ring around a road terminal, pickup or open field.
            // For axis-aligned boxes any two touching neighbours of the new
            // box also share a point inside it. Flood that intersection,
            // keeping the overlapping part connected at every growth step.
            bool ConnectedOverlap(int x,int y,int w,int d)
            {
                touching.Clear();
                for(int i=0;i<trees.Count;i++)
                {
                    var p=trees[i];
                    if(Math.Abs(p.X-x)<=p.Width+w && Math.Abs(p.Y-y)<=p.Depth+d) touching.Add(i);
                }
                int reached=0;
                if(touching.Count!=0) reached=1;
                for(int i=0;i<reached && reached<touching.Count;i++)
                {
                    var p=trees[touching[i]];
                    for(int j=reached;j<touching.Count;j++)
                    {
                        var q=trees[touching[j]];
                        if(Math.Abs(p.X-q.X)>p.Width+q.Width || Math.Abs(p.Y-q.Y)>p.Depth+q.Depth) continue;
                        (touching[reached],touching[j])=(touching[j],touching[reached]);
                        reached++;
                    }
                }
                return reached>0 && reached==touching.Count;
            }

            for(int seat=0;seat<Banks;seat++)
            for(int index=0;index<GroveCount;index++)
            {
                int id=RidgeFeature.Grove(seat,index),key=100000+id*1000;
                var seed=woodland[id];
                int x=seed.X,y=seed.Y,w=seed.Width,d=seed.Depth;
                int Radius(int extent,int percent)=>Math.Max(1600,extent*percent/10000*100);
                // The feeder and tightly paired shores still have a useful
                // irregular stand where outward succession is impossible.
                trees.Clear();
                trees.Add((x,y,Radius(w,81),Radius(d,78)));
                int dx=w-Radius(w,49),dy=d-Radius(d,54);
                int axis=WoodHabitat(x-dx,y-dy)+WoodHabitat(x+dx,y+dy)-
                    WoodHabitat(x-dx,y+dy)-WoodHabitat(x+dx,y-dy);
                int bend=axis+WildRange(key,-700,700)<0 ? -1 : 1;
                for(int side=-1;side<=1;side+=2)
                {
                    int u=Radius(w,WildRange(key+2+side,5300,7100)/100);
                    int v=Radius(d,WildRange(key+5+side,4900,7200)/100);
                    trees.Add((x+side*(w-u),y+bend*side*(d-v),u,v));
                }
                // Reject crowding of an unplanted seed or an established
                // neighbour. No subsequent crop can invalidate this path.
                bool Room(int cx,int cy,int u,int v)
                {
                    if(BankSign(seat)*(cx-OriginX)-u<NearEdge ||
                       reserved.Intersects((cx-u,cy-v,cx+u,cy+v)) ||
                       !sea.Dry(cx,cy,u+Clearance,v+Clearance)) return false;
                    bool Meets((int X,int Y,int Width,int Depth) p)=>
                        Math.Abs(cx-p.X)<=u+p.Width+2*Clearance && Math.Abs(cy-p.Y)<=v+p.Depth+2*Clearance;
                    for(int other=0;other<GroveCount;other++)
                    {
                        if(other==index) continue;
                        int row=RidgeFeature.Grove(seat,other);
                        if(!Meets(woodland[row])) continue;
                        if(other>index) return false;
                        foreach(var p in shapes[row].Bodies) if(Meets(p)) return false;
                    }
                    return true;
                }
                // A mature belt grows along the contour. Give it room to
                // develop deep crowns even from a small original seed.
                // Advance the two ends independently so a blocked tip can
                // curve around an outcrop or leave a one-sided clearing.
                bool lateral=Math.Abs(Grade(x,y-ReliefPitch)-Grade(x,y+ReliefPitch))>=
                    Math.Abs(Grade(x-ReliefPitch,y)-Grade(x+ReliefPitch,y));
                int generations=index==1 ? 1 : WildRange(key+8,300,600)/100;
                int left=1,right=2;
                for(int n=0;n<generations;n++)
                {
                    int best=int.MinValue;
                    bool extendLeft=false;
                    (int,int,int,int) next=default;
                    const int trials=32;
                    for(int attempt=0;attempt<trials;attempt++)
                    {
                        int k=200000+id*2000+(n*trials+attempt)*6;
                        bool west=(attempt&1)==0;
                        int side=west ? -1 : 1;
                        var parent=trees[west ? left : right];
                        int along=WildRange(k,6100,9900),across=WildRange(k+1,5000,8300);
                        if(attempt>=trials*3/4) { along=along*7/1000*100; across=across*7/1000*100; }
                        int u=lateral ? along : across,v=lateral ? across : along;
                        int run=parent.Width+u-2*Clearance,rise=parent.Depth+v-2*Clearance;
                        int cx=parent.X+WildRange(k+2,-run,run);
                        int cy=parent.Y+WildRange(k+3,-rise,rise);
                        if(attempt<trials/2)
                        {
                            if(lateral) cx=parent.X+side*WildRange(k+4,run/200*100,run);
                            else cy=parent.Y+side*bend*WildRange(k+4,rise/200*100,rise);
                        }
                        int open=int.MaxValue;
                        foreach(var p in trees)
                            open=Math.Min(open,Math.Max(Math.Abs(p.X-cx)-p.Width+u,Math.Abs(p.Y-cy)-p.Depth+v));
                        if(open<Clearance || !Room(cx,cy,u,v) || !ConnectedOverlap(cx,cy,u,v)) continue;
                        int length=lateral ? side*(cx-parent.X) : side*bend*(cy-parent.Y);
                        int value=WoodHabitat(cx,cy)+open/4+length/6+WildRange(k+5,0,1400);
                        if(value<=best) continue;
                        best=value;
                        extendLeft=west;
                        next=(cx,cy,u,v);
                    }
                    if(best==int.MinValue) break;
                    if(extendLeft) left=trees.Count;
                    else right=trees.Count;
                    trees.Add(next);
                }
                int l=x,t=y,r=x,b=y;
                foreach(var p in trees)
                {
                    l=Math.Min(l,p.X-p.Width); r=Math.Max(r,p.X+p.Width);
                    t=Math.Min(t,p.Y-p.Depth); b=Math.Max(b,p.Y+p.Depth);
                }
                woodland[id]=((l+r)/2,(t+b)/2,(r-l)/2,(b-t)/2);
                shapes[id]=new WoodShape(trees.ToArray());
            }
            return shapes;
        }

        // Civilian service footprints exist before the private deployment
        // roll. Facing and approach derive from the same public station.
        public int WorkyardCount=>Wilds?(Expanded?3:2):0;
        public (int X,int Y,int Width,int Depth) Workyard(int seat,int index)
        {
            if((uint)index>=WorkyardCount) throw new ArgumentOutOfRangeException(nameof(index));
            int w=12000,d=5000,key=480+22*index;
            int radial=index switch
            {
                0=>WildRange(key,53400,58500),
                1=>WildRange(key,35700,58900),
                _=>WildRange(key,61000,161000)
            };
            var position=index switch
            {
                0=>Facing(seat,radial,WildRange(key+1,-16600,-13500)),
                1=>Facing(seat,radial,WildRange(key+1,42700,46100)),
                _=>At(seat,radial,NorthEnd-7800)
            };
            return (position.X,position.Y,w,d);
        }
        public (int X,int Y) WorkyardEntrance(int seat,int index)
        {
            var p=Workyard(seat,index);
            return (p.X,p.Y+(index==0?-1:1)*(p.Depth+2300));
        }

        // Move the whole river depot, post and two shuttles. Leave a clear
        // 21 m landing radius and room on the inside of the east works.
        private int WildForward(int seat)=>WildRange(2,30000,34000)+D(seat,6)*350;

        // The survey reserves the same potential high bench on both inland
        // and tidal variants. Only the tidal variant moves a deposit there.
        private int HighAlloyRegion=>Expanded?2:0;

        // Near: the free ground between the two apron pairs, plus the
        // shoulders beyond the through street. Far: four swales across
        // the return loop. In each half, reserve one actual seam and put
        // removable cover on its alternate. Swap alloy and rare separately.
        private (int R,int N,int W,int D) WildPocket(int seat,int region,bool wood,bool reserveHigh=false)
        {
            bool far=region>=2;
            int half=(region&1)^(WildRange(far?3:4,0,100)/100);
            int first=(far?4:0)+2*half;
            int i=first+((wood?1:0)^(WildRange(5+first,0,100)/100));
            int k=20+i*8;
            // Keep the work region and alternate shared. Stop short of an
            // exact reflected copy by shifting each local approach in bounds.
            int Offset(int channel,int a,int b,int margin)
            {
                int shared=WildRange(channel,a+margin,b-margin);
                return shared+WildRange(channel+1000*(seat+1),-margin,margin);
            }
            int r,n;
            if((Flanks || reserveHigh) && !wood && region==HighAlloyRegion)
            {
                // Shift one bonus alloy pair to the high bench, beyond
                // the wooded swales on long surveys or the civic ring on
                // short ones. Keep the two approaches in the same sector.
                r=Expanded ? Offset(k,FarEdge-4000,LandMargin-6200,Span==0?6000:300) :
                    Offset(k,OuterCrest,FarEdge-11000,2000);
                n=Expanded ? Offset(k+1,ShelfEnd+10000,LongEnd-24000,8000) :
                    Offset(k+1,ShelfEnd-13000,ShelfEnd-7000,1500);
            }
            else if(far)
            {
                int start=39000+(i-4)*40000;
                r=Offset(k,start,start+20000,3000);
                // Preserve the public workyard entrance, even with the
                // deepest removable wood immediately below the apron.
                n=Offset(k+1,ShelfEnd+12000,LongEnd-24000,3000);
            }
            else
            {
                (int lo,int hi)=i switch
                {
                    0=>(79000,99000),1=>(39000,53000),
                    2=>(69000,78000),_=>(96000,122000)
                };
                r=WildRange(k,lo,hi);
                int gate=GateRadius(0);
                // Each of the two variable strips is wider than twice the
                // reserved gate clearance. Fall back to its unobstructed end.
                if(Math.Abs(r-gate)<7000) r=gate-lo>hi-gate?lo:hi;
                n=i==0?Offset(k+1,118000,132000,1500):Offset(k+1,165000,169000,1500);
            }
            return (r,n,WildRange(k+2,3600,far?7200:5100),WildRange(k+3,3400,far?7100:4900));
        }

        // The lower half of a feeder is clear of every home and pickup face
        // on both widths. A woodlot against the wall screens one approach.
        // Preserve the centre road, the mid-gate observation point and the
        // other feeder. Removing the trees opens the full surveyed width.
        private (int R,int N,int W,int D) FeederWood(int seat)
        {
            int gate=WildRange(300+seat*2,0,100)/100;
            int side=WildRange(301+seat*2,0,100)==0 ? -1 : 1;
            int width=WildRange(304,2700,3200), depth=WildRange(305,3300,4700);
            int mouth=GateRadius(gate);
            int centre=mouth+side*(GateHalf-width);
            int first=OldNorth+depth+Clearance*2;
            int last=(ShelfEntry+OldNorth)/2-depth-Clearance*2;
            if(first>last || GateHalf-2*width<Clearance*2 ||
               GateRadius(0)-GateHalf<Neck || GateRadius(1)+GateHalf>FieldHalfWidth-CompactInset ||
               GateRadius(1)-GateRadius(0)<=2*GateHalf)
                return ValleyCut(1);
            return (centre,WildRange(306,first,last),width,depth);
        }

        private (int R,int N,int W,int D)[]? valleyCuts;
        private (int X,int Y,int Width,int Depth) WildGrove(int seat,int id)
        {
            (int R,int N,int W,int D) pocket;
            if(id<2)
            {
                var cuts=Volatile.Read(ref valleyCuts) ?? PublishGeometry(ref valleyCuts,
                    FeederWoods ? new[]{ValleyCut(0),FeederWood(0),FeederWood(1)} : new[]{ValleyCut(0),ValleyCut(1)});
                pocket=cuts[id==1 && FeederWoods ? 1+seat : id];
            }
            else if(id==2)
                pocket=(WildRange(90,33000,39000),WildRange(91,117000,132000),
                    WildRange(92,3300,4700),WildRange(93,3500,6000));
            else if(id==3)
                pocket=(WildRange(94,98000,124000),WildRange(95,229000,231000),
                    WildRange(96,4400,7100),WildRange(97,3200,4300));
            else pocket=WildPocket(seat,Region(id-BaseGroves),true);
            var p=At(seat,pocket.R,pocket.N);
            return (p.X,p.Y,pocket.W,pocket.D);
        }

        // Use both public banks as an exclusion mask, including *all*
        // possible start bays, not only the two in service. Stay outside
        // the neck, central bridge approaches and the two feeder mouths.
        private (int R,int N,int W,int D) ValleyCut(int band)
        {
            int key=100+band*100;
            int w=WildRange(key,3500,5600),d=WildRange(key+1,3300,4700);
            for(int attempt=0;attempt<32;attempt++)
            {
                int r=WildRange(key+2+2*attempt,83000,LandMargin-11000);
                int n=band==0?WildRange(key+3+2*attempt,-32000,-14500):
                    WildRange(key+3+2*attempt,47000,57500);
                bool Space(int seat)
                {
                    var p=At(seat,r,n);
                    bool Near(int x,int y,int width,int depth)=>
                        Math.Abs(p.X-x)<=w+width && Math.Abs(p.Y-y)<=d+depth;
                    for(int i=0;i<CoverCount;i++)
                    {
                        var c=Cover(seat,i);
                        if(Near(c.X,c.Y,c.Width+4000,c.Depth+4000)) return false;
                    }
                    // The 20 m yard includes 50 muster positions, every
                    // exit, both mine faces, all posts and the opening guard.
                    for(int i=-1;i<StartsPerBank;i++)
                    {
                        var a=Pad(i<0?Yard(seat):Candidate(seat,i));
                        if(Near(a.X,a.Y,20200,18500)) return false;
                    }
                    return true;
                }
                if(Space(0) && Space(1)) return (r,n,w,d);
            }
            // Crowded compact starts retain their exact work areas. The
            // alternate copse screens the return loop, outside either bay.
            return (band==0?79000:145000,230000,w,d);
        }
    }
}
