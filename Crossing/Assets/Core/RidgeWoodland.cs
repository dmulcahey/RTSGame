#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // The index uses one tight enclosure per public feature. The same
        // immutable bodies are shared with occupied and cleared maps. Damage
        // and knowledge of a clearing still belong to each recipient.
        private readonly (int X,int Y,int Width,int Depth)[] woodland;
        private readonly WoodShape[]? woodShapes;
        private readonly int[] woodOrder;
        private readonly Battlefield.WallIndex? woodIndex;

        // Closed half-extents in survey mm, including actor clearance.
        // Overlapping bodies are one obstruction and one felling target.
        public ReadOnlySpan<(int X,int Y,int Width,int Depth)> GroveBodies(int seat,int index)
        {
            _=Grove(seat,index); // Validate before mapping into interleaved IDs.
            return WoodBodies(RidgeFeature.Grove(seat,index));
        }

        private ReadOnlySpan<(int X,int Y,int Width,int Depth)> WoodBodies(int id) =>
            woodShapes!=null && RidgeFeature.IsGrove(id) ? woodShapes[id].Bodies : woodland.AsSpan(id,1);

        // A worker, observer or weapon needs a real face. Compile the
        // exposed intervals once so no query aims at an internal seam, even
        // from within the remembered footprint after the stand is gone.
        private sealed class WoodShape
        {
            internal readonly (int X,int Y,int Width,int Depth)[] Bodies;
            internal readonly (int L,int T,int R,int B)[] Lips;
            internal WoodShape((int X,int Y,int Width,int Depth)[] bodies)
            {
                Bodies=bodies;
                var edges=new List<(int,int,int,int)>();
                void Face(bool across,int at,int low,int high)
                {
                    while(low<=high)
                    {
                        int start=low,end=high;
                        foreach(var p in bodies)
                        {
                            if(across ? Math.Abs(at-p.X)>p.Width : Math.Abs(at-p.Y)>p.Depth) continue;
                            int a=across ? p.Y-p.Depth : p.X-p.Width;
                            int b=across ? p.Y+p.Depth : p.X+p.Width;
                            if(b<low) continue;
                            if(a<=low) start=Math.Max(start,b+1);
                            else end=Math.Min(end,a-1);
                        }
                        if(start>low) { low=start; continue; }
                        edges.Add(across ? (at,low,at,end) : (low,at,end,at));
                        low=end+1;
                    }
                }
                foreach(var p in bodies)
                {
                    int l=p.X-p.Width,r=p.X+p.Width,t=p.Y-p.Depth,b=p.Y+p.Depth;
                    Face(true,l-1,t,b); Face(true,r+1,t,b);
                    Face(false,t-1,l,r); Face(false,b+1,l,r);
                }
                Lips=edges.ToArray();
            }

            internal (int X,int Y) Point(int x,int y)
            {
                long best=long.MaxValue;
                (int,int) result=default;
                foreach(var e in Lips)
                {
                    int px=Math.Clamp(x,e.L,e.R),py=Math.Clamp(y,e.T,e.B);
                    long dx=(long)x-px,dy=(long)y-py,d=dx*dx+dy*dy;
                    if(d>=best) continue;
                    best=d;
                    result=(px,py);
                }
                return result;
            }
        }

        // The compound silhouette is only present on Estuary. Old surveys
        // retain their single rectangle and its original corner tie-break.
        public ReadOnlySpan<(int L,int T,int R,int B)> GroveLips(int id)
        {
            if(!RidgeFeature.IsGrove(id) || !RidgeFeature.Exists(this,id))
                throw new ArgumentOutOfRangeException(nameof(id));
            return woodShapes==null ? default : woodShapes[id].Lips;
        }

        internal (int X,int Y) GrovePoint(int id,int x,int y) => woodShapes![id].Point(x,y);

        private int SurveyWoods(out RidgeTileRanges? reserved)
        {
            reserved=null;
            // Grove placement tests both banks' screens and inland lots.
            for(int seat=0;seat<Banks;++seat)
            for(int i=0;i<Breaks;++i)
                woodland[seat*RidgeFeature.PerBank+i]=SurveyCover(seat,i);
            int inland=InlandGroves;
            for(int seat=0;seat<Banks;++seat)
            for(int i=0;i<inland;++i)
                woodland[RidgeFeature.Grove(seat,i)]=SurveyGrove(seat,i);
            if(!Coastal) return inland;
            if(Estuary) reserved=WoodClearance();
            var belts=PlantWoods(reserved);
            for(int seat=0;seat<Banks;++seat)
            for(int i=0;i<belts.Length;++i)
                woodland[RidgeFeature.Grove(seat,inland+i)]=belts[i].At(seat);
            return inland+belts.Length;
        }

        private int[] WoodOrder()
        {
            // Earlier frontiers have solid groves without woodland cover.
            // The first intact edge wins in bank order, including the
            // interleaved estuary IDs appended after the inland lots.
            int count=CoverCount+(Wilds?GroveCount:0);
            var ids=new int[Banks*count];
            for(int seat=0;seat<Banks;++seat)
            for(int i=0;i<count;++i)
                ids[seat*count+i]=i<CoverCount ? seat*RidgeFeature.PerBank+i : RidgeFeature.Grove(seat,i-CoverCount);
            return ids;
        }

        internal int WoodedEdge(int edge,int x,int y,Func<int,bool> intact)
        {
            var rows=woodIndex==null ? default : new Battlefield.WallIndex.Rows(woodIndex,x-edge,y-edge,x+edge,y+edge);
            for(int i=0;i<woodOrder.Length;++i)
            {
                if(woodIndex!=null && (i=rows.Next())==woodOrder.Length) break;
                int id=woodOrder[i];
                foreach(var p in WoodBodies(id))
                {
                    int dx=Math.Max(0,Math.Abs(x-p.X)-p.Width);
                    int dy=Math.Max(0,Math.Abs(y-p.Y)-p.Depth);
                    if(dx>edge || dy>edge || dx*dx+dy*dy>edge*edge) continue;
                    if(intact(id)) return id;
                    break;
                }
            }
            return -1;
        }

        private readonly struct WoodPair
        {
            private readonly (int X,int Y) west,east;
            private readonly int width,depth;
            public WoodPair((int X,int Y) west,(int X,int Y) east,int width,int depth)
            {
                this.west=west; this.east=east; this.width=width; this.depth=depth;
            }
            public (int X,int Y,int Width,int Depth) At(int bank)
            {
                var p=bank==0?west:east;
                return (p.X,p.Y,width,depth);
            }
        }

        // Dimensions include actor clearance, as in WildGrove. Keep an
        // accessible edge around each belt. Only consecutive compartments
        // within a belt touch. Either one can be cut independently.
        private WoodPair[] PlantWoods(RidgeTileRanges? reserved)
        {
            var sea=Coast!;
            var woods=new List<WoodPair>(RidgeFeature.GroveSlots-InlandGroves);
            const int key=20000;
            // The longest projection extends beyond the other headlands.
            // Occupy its dry apron, keeping the inland work face free.
            (int X,int Y) Headland(int bank)
            {
                ShoreEdge cape=default;
                foreach(var shore in sea.Shores)
                    if(shore.Region==bank && shore.DY<0 && (cape.Length==0 || shore.Y<cape.Y))
                        cape=shore;
                return cape.At(cape.Length/2+WildRange(key+bank,-2400,2400)).At(-6000);
            }
            woods.Add(new WoodPair(Headland(0),Headland(1),WildRange(key+2,7200,9100),3800));

            // The saddle between the two rock shoulders is a second useful
            // cut. Keep a working approach on either side even before felling.
            (int X,int Y) Saddle(int bank)
            {
                int inner=LandMargin,outer=0;
                foreach(var rock in sea.Rocks)
                {
                    if(rock.T<=sea.BaseY || (rock.L<OriginX?0:1)!=bank) continue;
                    int a=Math.Abs(rock.L-OriginX),b=Math.Abs(rock.R-OriginX);
                    inner=Math.Min(inner,Math.Max(a,b));
                    outer=Math.Max(outer,Math.Min(a,b));
                }
                int x=OriginX+BankSign(bank)*((inner+outer)/2);
                return (x,ShelfTop-WildRange(key+3+bank,37000,53000));
            }
            woods.Add(new WoodPair(Saddle(0),Saddle(1),7100,WildRange(key+5,7100,8800)));

            // Reserve every possible opening, mining face and public shop.
            // Sampling only the chosen home would disclose private starts.
            var obstacles=new List<(int X,int Y,int W,int D)>();
            for(int seat=0;seat<Banks;seat++)
            {
                for(int i=0;i<InlandGroves;i++) obstacles.Add(woodland[RidgeFeature.Grove(seat,i)]);
                for(int i=0;i<CoverCount;i++) obstacles.Add(Cover(seat,i));
                for(int i=0;i<WorkyardCount;i++)
                {
                    var p=Workyard(seat,i);
                    obstacles.Add((p.X,p.Y,p.Width,p.Depth+3500));
                }
                var yard=Pad(Yard(seat));
                obstacles.Add((yard.X,yard.Y,16000,14500));
            }
            for(int i=0;i<DrySites;i++)
            {
                var p=Site(i);
                if(p.Type==0) obstacles.Add((p.X,p.Y,RidgeHomestead.Radius,RidgeHomestead.Radius));
                else obstacles.Add((p.X,p.Y,6000,6000));
            }
            foreach(var rock in sea.Rocks)
                obstacles.Add(((rock.L+rock.R)/2,(rock.T+rock.B)/2,
                    (rock.R-rock.L)/2+Clearance,(rock.B-rock.T)/2+Clearance));

            const int gap=2*Clearance;
            bool Free(int bank,int x,int y,int w,int d,int companion)
            {
                if(reserved!=null && (reserved.Intersects((x-w,y-d,x+w,y+d)) || !sea.Dry(x,y,w,d))) return false;
                foreach(var o in obstacles)
                    if(Math.Abs(x-o.X)<=w+o.W+gap && Math.Abs(y-o.Y)<=d+o.D+gap) return false;
                for(int i=0;i<woods.Count;i++)
                {
                    if(i==companion) continue;
                    var o=woods[i].At(bank);
                    if(Math.Abs(x-o.X)<=w+o.Width+gap && Math.Abs(y-o.Y)<=d+o.Depth+gap) return false;
                }
                return true;
            }

            // Draw paired areas but allow each bank its own spacing and bends.
            // Retry within one strip only. A crowded strip cannot move a seam,
            // a gate, a starting area or another region's random stream.
            void Belt(int stream,int count,int lo,int hi,int top,int bottom)
            {
                int previous=-1;
                for(int i=0;i<count;i++)
                {
                    int seed=key+stream*10000+i*400;
                    int w=WildRange(seed,6500,9300),d=WildRange(seed+1,6100,8700);
                    bool Place(int bank,out (int X,int Y) p)
                    {
                        p=default;
                        int best=int.MinValue;
                        for(int attempt=0;attempt<48;attempt++)
                        {
                            int k=seed+10+bank*180+attempt*3;
                            int companion=i%2==1 && attempt<8?previous:-1;
                            int r,y;
                            if(companion>=0)
                            {
                                var prior=woods[companion].At(bank);
                                r=Math.Abs(prior.X-OriginX)+(attempt%2==0?1:-1)*(w+prior.Width);
                                y=prior.Y+WildRange(k,-4800,4800);
                            }
                            else
                            {
                                r=WildRange(k,lo+w,hi-w);
                                y=WildRange(k+1,top+d,bottom-d);
                            }
                            if(r-w<lo || r+w>hi || y-d<top || y+d>bottom) continue;
                            int x=OriginX+BankSign(bank)*r;
                            if(!Free(bank,x,y,w,d,companion)) continue;
                            if(!Estuary) { p=(x,y); return true; }
                            int habitat=WoodHabitat(x,y)+WildRange(k+2,0,900);
                            if(habitat<=best) continue;
                            best=habitat;
                            p=(x,y);
                        }
                        return best!=int.MinValue;
                    }
                    if(!Place(0,out var a) || !Place(1,out var b)) { previous=-1;continue; }
                    previous=woods.Count;
                    woods.Add(new WoodPair(a,b,w,d));
                }
            }
            // Leave the clear inner and outer beaches, both gate throats,
            // uphill mining approaches and the upper return road navigable.
            // Return some of the former coastal strip to the playable
            // interior, including the previously bare gate-to-works slopes.
            int inland=Estuary ? 4 : 0;
            Belt(1,(Rich?11:9)-inland,NearEdge,LandMargin-gap,sea.BaseY+18000,ShelfTop-gap);
            if(Estuary) Belt(4,inland,NearEdge,LandMargin-gap,SouthY-ShelfEnd,SouthY-ShelfEntry-gap);
            Belt(2,Flanks?2:4,Neck+gap,LandMargin-gap,MinY+GateHalf,MaxY-gap);
            if(Flanks)
            {
                // Spend the last two home pairs on a contiguous screen down
                // each return slope. Cutting either compartment opens a direct
                // track. Keep both ends open and the tidal apron unobstructed.
                const int belt=key+40000;
                int width=WildRange(belt,8500,10800),depth=WildRange(belt+1,7100,8200);
                (int X,int Y) Section(int bank,int part)
                {
                    int k=belt+2+3*bank;
                    int radius=sea.SideStart+WildRange(k,19200,24800);
                    int y=RearStation(bank,0)+WildRange(k+1,-2000,2000);
                    int sign=WildRange(k+2,0,100)==0 ? -1 : 1;
                    return (OriginX+BankSign(bank)*radius,y+sign*part*2*depth);
                }
                for(int i=0;i<2;i++) woods.Add(new WoodPair(Section(0,i),Section(1,i),width,depth));
            }
            if(Expanded) Belt(3,2,NearEdge+10000,FarEdge-10000,ShelfTop+18000,SouthY-ShelfEnd-gap);
            return woods.ToArray();
        }
    }
}
