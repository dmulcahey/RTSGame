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
        private readonly WoodShape[] woodShapes;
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
            RidgeFeature.IsGrove(id) ? woodShapes[id].Bodies : woodland.AsSpan(id,1);

        // A worker, observer or weapon needs a real face. Compile the
        // exposed intervals once so no query aims at an internal seam, even
        // from within the remembered footprint after the stand is gone.
        private sealed class WoodShape
        {
            internal readonly (int X,int Y,int Width,int Depth)[] Bodies;
            internal readonly (int L,int T,int R,int B)[] Boxes,Lips;
            internal WoodShape((int X,int Y,int Width,int Depth)[] bodies)
            {
                Bodies=bodies;
                Boxes=Array.ConvertAll(bodies,p=>(p.X-p.Width,p.Y-p.Depth,p.X+p.Width,p.Y+p.Depth));
                Lips=Exposed(Boxes);
            }

            internal static (int L,int T,int R,int B)[] Exposed((int L,int T,int R,int B)[] boxes)
            {
                var edges=new List<(int,int,int,int)>();
                void Face(bool across,int at,int low,int high)
                {
                    while(low<=high)
                    {
                        int start=low,end=high;
                        foreach(var p in boxes)
                        {
                            if(across ? at<p.L || at>p.R : at<p.T || at>p.B) continue;
                            int a=across ? p.T : p.L;
                            int b=across ? p.B : p.R;
                            if(b<low) continue;
                            if(a<=low) start=Math.Max(start,b+1);
                            else end=Math.Min(end,a-1);
                        }
                        if(start>low) { low=start; continue; }
                        edges.Add(across ? (at,low,at,end) : (low,at,end,at));
                        low=end+1;
                    }
                }
                foreach(var p in boxes)
                {
                    var (l,t,r,b)=p;
                    Face(true,l-1,t,b); Face(true,r+1,t,b);
                    Face(false,t-1,l,r); Face(false,b+1,l,r);
                }
                return edges.ToArray();
            }

            internal static (int X,int Y) Point(int x,int y,ReadOnlySpan<(int L,int T,int R,int B)> lips)
            {
                long best=long.MaxValue;
                (int,int) result=default;
                foreach(var e in lips)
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

        public ReadOnlySpan<(int L,int T,int R,int B)> GroveLips(int id)
        {
            if(!RidgeFeature.IsGrove(id) || !RidgeFeature.Exists(this,id))
                throw new ArgumentOutOfRangeException(nameof(id));
            return CutPatches.IsEmpty ? woodShapes[id].Lips : CutWood.Faces(id);
        }

        internal (int X,int Y) GrovePoint(int id,int x,int y)
        {
            var lips=CutPatches.IsEmpty ? woodShapes[id].Lips : CutWood.Faces(id);
            // A completed felling can still have a queued receipt. Keep its
            // public reference on the surveyed edge, never at world zero.
            return WoodShape.Point(x,y,lips.Length==0 ? woodShapes[id].Lips : lips);
        }

        // Drain the complete relief before selecting any roots. Cover and
        // harvestable stands share the same succession field as the forest
        // between them. IDs provide ownership, never a planting rectangle.
        private int SurveyWoods(out WoodShape[] shapes)
        {
            var sea=Coast;
            var stands=new WoodShape[RidgeFeature.Limit];
            var planted=new List<int>();
            var trees=new List<(int X,int Y,int Width,int Depth)>();

            // A root can extend across the former axial divide. Keep the
            // surveyed water and actual wake clear, including detached pools.
            int Habitat(int x,int y,int w,int d)
            {
                if(!sea.Dry(x,y,w,d) || TidalBank(x,y,w,d) ||
                    CliffBank(x,y,RootPlate,RootPlate)) return 0;
                if(y+d>=MainY-DrainageStart && Math.Abs(x-OriginX)<=ThirdHalf+w) return 0;
                var growth=ForestSample(sea,x,y);
                if(growth.Canopy<=MinimumCanopy) return 0;
                foreach(int id in planted)
                {
                    var box=woodland[id];
                    if(Math.Abs(box.X-x)>box.Width+w || Math.Abs(box.Y-y)>box.Depth+d) continue;
                    if(!RidgeFeature.IsGrove(id)) return 0;
                    foreach(var other in stands[id].Bodies)
                        if(Math.Abs(x-other.X)<=w+other.Width && Math.Abs(y-other.Y)<=d+other.Depth) return 0;
                }
                return growth.Canopy;
            }

            // Each public feature starts in a sheltered pocket of actual
            // woodland. Draw each bank independently across its full extent.
            void Plant(int bank,int id)
            {
                int key=13000000+id*10000;
                int best=0;
                (int X,int Y,int Width,int Depth) root=default;
                for(int sample=0;sample<160;sample++)
                {
                    int k=key+sample*5;
                    int w=WildRange(k,4200,8300),d=WildRange(k+1,3500,7200);
                    int x=OriginX+BankSign(bank)*WildRange(k+2,0,HabitatMargin-w);
                    int y=WildRange(k+3,HabitatTop+d,Bottom-d);
                    int canopy=Habitat(x,y,w,d);
                    if(canopy==0) continue;
                    int score=canopy+WildRange(k+4,0,400);
                    if(score<=best) continue;
                    root=(x,y,w,d);
                    best=score;
                }
                if(best==0) throw new UnsupportedOpening($"No dry woodland for feature {id}.");
                woodland[id]=root;
                if(RidgeFeature.IsGrove(id))
                {
                    trees.Clear();
                    trees.Add(root);
                    int seasons=8+WildIndex(key+800,8);
                    for(int season=0;season<seasons;season++)
                    {
                        long bestGrowth=0;
                        (int X,int Y,int Width,int Depth) next=default;
                        for(int trial=0;trial<48;trial++)
                        {
                            int k=key+1000+season*500+trial*8;
                            var p=trees[trial<12 ? trees.Count-1 : WildIndex(k,trees.Count)];
                            bool fringe=season+3>=seasons || trial>=32;
                            int w=fringe ? WildRange(k+1,4100,7900) : WildRange(k+1,8100,14600);
                            int d=fringe ? WildRange(k+2,3100,5600) : WildRange(k+2,4900,9700);
                            if((trial&4)!=0) (w,d)=(d,w);
                            int joint=Math.Min(WildRange(k+3,2300,5400),Math.Min(p.Width,p.Depth));
                            int u=p.Width+w-joint,v=p.Depth+d-joint;
                            int dx=(trial&1)==0 ? u : WildRange(k+4,-u,u);
                            int dy=(trial&1)!=0 ? v : WildRange(k+5,-v,v);
                            int sign=(trial&2)==0 ? 1 : -1;
                            int x=p.X+sign*dx,y=p.Y+sign*dy;
                            int canopy=Habitat(x,y,w,d);
                            if(canopy==0) continue;
                            long gain=4L*w*d;
                            foreach(var q in trees)
                            {
                                int sharedX=Math.Min(x+w,q.X+q.Width)-Math.Max(x-w,q.X-q.Width);
                                int sharedY=Math.Min(y+d,q.Y+q.Depth)-Math.Max(y-d,q.Y-q.Depth);
                                if(sharedX>0 && sharedY>0) gain-=(long)sharedX*sharedY;
                            }
                            if(gain<=0) continue;
                            int leaf=ForestSample(sea,x+sign*dx/2,y+sign*dy/2).Canopy;
                            long growth=gain*(canopy+leaf);
                            if(growth<=bestGrowth) continue;
                            bestGrowth=growth;
                            next=(x,y,w,d);
                        }
                        if(bestGrowth==0) break;
                        trees.Add(next);
                    }
                    int l=root.X,t=root.Y,r=l,b=t;
                    foreach(var p in trees)
                    {
                        l=Math.Min(l,p.X-p.Width); r=Math.Max(r,p.X+p.Width);
                        t=Math.Min(t,p.Y-p.Depth); b=Math.Max(b,p.Y+p.Depth);
                    }
                    woodland[id]=((l+r)/2,(t+b)/2,(r-l+1)/2,(b-t+1)/2);
                    stands[id]=new WoodShape(trees.ToArray());
                }
                else stands[id]=new WoodShape(new[]{root});
                planted.Add(id);
            }

            for(int index=0;index<CoverCount;index++)
            for(int bank=0;bank<Banks;bank++) Plant(bank,bank*RidgeFeature.PerBank+index);
            for(int index=0;index<RidgeFeature.GroveSlots;index++)
            for(int bank=0;bank<Banks;bank++) Plant(bank,RidgeFeature.Grove(bank,index));
            shapes=stands;
            return RidgeFeature.GroveSlots;
        }

        // A narrow public cut can run tangent to a harvestable stand.
        // Move only the intersected face of the actual body, before
        // publication. The stand's broad-phase bounds stay conservative.
        // Recompile felling edges, sight, travel and rendering from the
        // same surviving bodies. An occupied centre is never an option.
        private void SeatShoulders(List<CrossingApproach> cuts)
        {
            for(int bank=0;bank<Banks;bank++)
            for(int index=0;index<GroveCount;index++)
            {
                int id=RidgeFeature.Grove(bank,index);
                var original=woodShapes[id].Bodies;
                (int X,int Y,int Width,int Depth)[]? trimmedBodies=null;
                foreach(var road in cuts)
                {
                    for(int i=0;i<original.Length;i++)
                    {
                        var p=(trimmedBodies??original)[i];
                        int reach=road.HalfWidth;
                        if(Math.Max(road.X,road.TX)<p.X-p.Width-reach || Math.Min(road.X,road.TX)>p.X+p.Width+reach ||
                           Math.Max(road.Y,road.TY)<p.Y-p.Depth-reach || Math.Min(road.Y,road.TY)>p.Y+p.Depth+reach) continue;
                        int best=int.MaxValue;
                        var body=p;
                        void Edge(bool vertical,int x,int y,int dx,int dy,int cx,int cy,int w,int d)
                        {
                            double enter=0,leave=1;
                            if(!Battlefield.Clip(y,dy,cy-d-reach,cy+d+reach,ref enter,ref leave)) return;
                            double left=x+dx*enter,right=x+dx*leave;
                            if(left>right) (left,right)=(right,left);
                            int insetLeft=(int)Math.Floor(right)+reach+1-(cx-w);
                            int insetRight=(cx+w)-(int)Math.Ceiling(left)+reach+1;
                            int inset=Math.Min(insetLeft,insetRight);
                            if(inset<=0 || inset>=best) return;
                            int loss=(inset+1)/2;
                            if(w-loss<RootPlate) return;
                            best=inset;
                            cx+=insetLeft<insetRight ? loss : -loss;
                            body=vertical ? (cy,cx,d,w-loss) : (cx,cy,w-loss,d);
                        }
                        Edge(false,road.X,road.Y,road.TX-road.X,road.TY-road.Y,p.X,p.Y,p.Width,p.Depth);
                        Edge(true,road.Y,road.X,road.TY-road.Y,road.TX-road.X,p.Y,p.X,p.Depth,p.Width);
                        if(best==int.MaxValue) continue;
                        trimmedBodies??=((int,int,int,int)[])original.Clone();
                        trimmedBodies[i]=body;
                    }
                }
                if(trimmedBodies!=null) woodShapes[id]=new WoodShape(trimmedBodies);
            }
        }

        private const int MinimumCanopy=150,RootPlate=ReliefPitch/3,MaximumCrown=5000;
        // Sample only the candidates during survey. The dense lattice stays
        // lazy and uses this same physical rule when the renderer requests it.
        private (int Grass,int Canopy) ForestSample(RidgeCoast coast,int x,int y)
        {
            const int span=4*ReliefPitch;
            if(!Contains(x,y)) return default;
            int r=Math.Abs(x-OriginX);
            bool drainage=SurveyedDrainage(y);
            bool shore=!drainage || r+span>=LandMargin || y<=ShelfTop+span;
            if((shore && !coast.Dry(x,y,0,0)) || RiverWet(x,y)) return default;
            int h=Grade(x,y);
            if(h<=RidgeCoast.Water) return default;
            int west=Grade(Math.Max(OriginX-HabitatMargin,x-span),y);
            int east=Grade(Math.Min(OriginX+HabitatMargin,x+span),y);
            int north=Grade(x,Math.Max(HabitatTop,y-span));
            int south=Grade(x,Math.Min(Bottom,y+span));
            int channel=Math.Max(Math.Min(east,west),Math.Min(north,south))-h;
            int step=Math.Max(Math.Abs(east-west),Math.Abs(south-north));
            bool bank=TidalBank(x,y,span,span) || (!drainage && r<ThirdHalf+span) ||
                shore && (coast.Wet(x-span,y) || coast.Wet(x+span,y) ||
                    coast.Wet(x,y-span) || coast.Wet(x,y+span));
            // Relief at two scales separates an open sun-facing ridge
            // from a sheltered footslope even at the same elevation. A
            // gallery can run along the next swale, away from wet ground.
            const int reach=8*span;
            int up=Grade(x,Math.Max(HabitatTop,y-reach));
            int down=Grade(x,Math.Min(Bottom,y+reach));
            int left=Grade(Math.Max(OriginX-HabitatMargin,x-reach),y);
            int right=Grade(Math.Min(OriginX+HabitatMargin,x+reach),y);
            int aspect=(east-west)*BankSign(WildIndex(2626050,2))+south-north;
            int bowl=(up+down+left+right)/4-h;
            int lee=Math.Clamp(bowl/18+aspect/9,-1000,1000);
            return SuccessionAt(x,y,h,step,channel,bank,lee);
        }

        // The same continuous opening grades the grass, forest and
        // materials. Survey coordinates and heights in mm. At 500 a
        // clearing dominates, at 750 little canopy remains overhead.
        public int MeadowLight(int x,int y)=>Succession.At(x,y).Grass;
        public int WoodlandDensity(int x,int y)=>Succession.At(x,y).Canopy;

        // Signed thousandths. The sheltered interior carries successive
        // cohorts. Along an exposed shoulder, wind opens long grass rides.
        // Sample the same field for the seed, crown, root plate and fallen
        // timber. Neither the camera nor the frame participates in growth.
        public int WoodlandExposure(int x,int y)
        {
            var climate=Succession.At(x,y);
            return Survey.ExposureAt(x,y,climate.Grass,climate.Canopy);
        }

        private int ExposureAt(int x,int y,int light,int cover)
        {
            int wind=ForestField(5960000,x+(y-HabitatTop)/3,y,57000,870);
            int opening=ForestField(6060000,x,y+wind*6,23000,320);
            // A run follows a slope through several adjacent crowns. The
            // mature edge can spread over light ground without fencing in
            // the open meadow between stands.
            return Math.Clamp(wind+opening+light*3/4-cover*3/5-175,-1000,1000);
        }

        // Compile climate once per public survey. A material texel and
        // every shoot at the same point read the same four lattice nodes,
        // without repeating relief, coast or seeded landform queries.
        private ForestLattice? succession;
        private ForestLattice Succession=>System.Threading.Volatile.Read(ref Survey.succession) ??
            PublishGeometry(ref Survey.succession,new ForestLattice(Survey));

        private sealed class ForestLattice
        {
            private const int Pitch=2*ReliefPitch;
            private readonly int left,top,right,bottom,columns;
            private readonly (ushort Grass,ushort Canopy)[] cells;
            public ForestLattice(RidgeMap map)
            {
                left=OriginX-map.HabitatMargin; right=OriginX+map.HabitatMargin;
                top=map.HabitatTop; bottom=map.Bottom;
                columns=(right-left)/Pitch+2;
                int rows=(bottom-top)/Pitch+2;
                cells=new (ushort,ushort)[rows*columns];
                var coast=map.Coast;
                for(int row=0;row<rows;row++)
                for(int col=0;col<columns;col++)
                {
                    int x=Math.Min(right,left+col*Pitch),y=Math.Min(bottom,top+row*Pitch);
                    var p=map.ForestSample(coast,x,y);
                    cells[row*columns+col]=((ushort)p.Grass,(ushort)p.Canopy);
                }
            }

            public (int Grass,int Canopy) At(int x,int y)
            {
                if(x<left || x>right || y<top || y>bottom) return default;
                int u=x-left,v=y-top,index=u/Pitch+v/Pitch*columns;
                int du=u%Pitch,dv=v%Pitch;
                // The outer half-cell is shorter on odd numbers of stations.
                int dx=Math.Clamp(right-x+du,1,Pitch),dy=Math.Clamp(bottom-y+dv,1,Pitch);
                var a=cells[index]; var b=cells[index+1];
                var c=cells[index+columns]; var d=cells[index+columns+1];
                int Mix(int l,int r,int t,int s)=>
                    ((l*(dx-du)+r*du)/dx*(dy-dv)+(t*(dx-du)+s*du)/dx*dv)/dy;
                return (Mix(a.Grass,b.Grass,c.Grass,d.Grass),Mix(a.Canopy,b.Canopy,c.Canopy,d.Canopy));
            }
        }

        // Continue the same folds onto the contiguous exterior, where the
        // rendered triangles supply the local height and slope directly.
        public (int Grass,int Canopy) ExteriorWood(int x,int y,int h,int step)
            => SuccessionAt(x,y,h,step,0,h<RidgeCoast.Water+4400,0);

        private (int Grass,int Canopy) SuccessionAt(int x,int y,int h,int step,int channel,bool bank,int lee)
        {
            int u=x+h/2+ForestField(2000000,x,y,35000,8700);
            int v=y-h/3+ForestField(2050000,x,y,24000,6200);
            static int Rise(int a,int b,int value) =>
                Landform.Blend(0,1000,Landform.Ramp(value,a,b));
            // The forest climbs in lobes above open lowland. Ribbons of
            // levee woodland rejoin the flanks where the channel turns.
            // Metres are evaluated on the survey in mm. Weights in 1000ths.
            int group=ForestField(2100000,u,v,51000,900)+ForestField(2150000,u,v,18500,400);
            int fringe=ForestField(2200000,x,y,8300,200);
            int plain=ForestField(2420000,u+(v-HabitatTop)/3,v+(OriginX+HabitatMargin-u)/5,127000,600)+
                ForestField(2470000,u,v,46500,400);
            int drift=ForestField(2505000,u+(v-HabitatTop)/3+group*6,
                (v-HabitatTop)/4+HabitatTop+h/4,20500,1060);
            int dry=h-RidgeCoast.Water;
            int wet=1000-Rise(4100,13000,dry);
            int toe=Rise(120,2200,channel);
            int rib=Rise(1600,6250,step);
            int ledge=1000-Rise(1700,8800,Math.Abs(dry-11800+plain*6+group*3));
            int shelter=group*3/5-plain/2+drift/4+toe/4+ledge/6;
            int apron=bank ? 1000 : 1000-Rise(2100,5300,dry);
            // The low bank holds galleries on one reach and open wet
            // heath on the next. Do not trace every shore with a hedge.
            int gallery=apron*(220+group/3-drift/5)/1000;
            // Moisture travels along strike. The same light and seed
            // field drives the ground, parent trees and successional gaps.
            int fault=ForestField(2700100,u,v,78000,17700);
            int drain=ForestField(2800100,u+fault+v/3,v/2-plain*4,38000,900);
            int rain=ForestField(2900100,u+fault,v+fault,213000,880);
            int basin=Rise(-490,560,rain+lee/2);
            int nurse=Rise(-360,570,drain+toe/3+lee);
            int wood=356+shelter+rib/7+fringe-wet/4+gallery;
            wood+=basin*43/100+nurse*33/100-205+lee*27/100;
            // Break up exposed crowns on a ridge, while allowing the
            // lower wood to regroup in long sheltered cohorts.
            wood-=Rise(280,940,plain-drift/2-lee)*230/1000;
            wood-=Rise(7900,16200,step)*3/4+Rise(24000,46500,dry)/4;
            // A break in the canopy is a place, not a transparency
            // adjustment. A short run of bedrock or windthrow releases
            // the young fringe, even in the heart of an older stand.
            int run=ForestField(2515000,u+plain*9,v+group*5,21600,830);
            int well=Rise(244,822,run+fringe/2+rib/5-toe/4-lee/3);
            int glade=Rise(510,1060,plain-rain/3+drift/2-nurse/3);
            well=Math.Max(well,glade);
            int light=1000-Rise(-180,740,wood-fringe/2);
            int cover=Rise(28,923,wood);
            cover=cover*(1000-well*9/10)/1000;
            light=Math.Max(light,well);
            if(dry<1900) cover=cover*Rise(360,1900,dry)/1000;
            return (light,cover);
        }

        private int ForestField(int key,int x,int y,int span,int range)
        {
            int u=x-OriginX+HabitatMargin+128000,v=y-HabitatTop+128000;
            // Address each pair of lattice coordinates independently. A
            // fixed row stride repeated the same trees two kilometres on.
            int column=u/span,row=v/span;
            int t=Landform.Ramp(u%span,0,span);
            int Edge(int line)
            {
                int k=unchecked(key+column+line*73856093);
                return Landform.Blend(WildRange(k,-range,range),WildRange(k+1,-range,range),t);
            }
            return Landform.Blend(Edge(row),Edge(row+1),Landform.Ramp(v%span,0,span));
        }

        // Competition between individual trees continues beyond the
        // harvestable stands. Sample physical contact at the stem.
        private IEnumerable<(int X,int Y,int Radius,int Seed)> GrowForest()
        {
            var coast=Coast;
            const int pitch=2*ReliefPitch,foot=RootPlate;
            int columns=(2*HabitatMargin+pitch-1)/pitch;
            var ecology=Succession;
            // One candidate per cell after competition. Even the two widest
            // crowns need less than two pitches between stems, so only this
            // row and its two immediate predecessors can cast shade here.
            var canopy=new (int X,int Y,int Radius,int Cover)[3*columns];

            for(int row=0;row*pitch<Bottom-HabitatTop;row++)
            for(int col=0;col<columns;col++)
            {
                int at=row%3*columns+col;
                canopy[at]=default;
                for(int seedling=0;seedling<2;seedling++)
                {
                    int key=3000000+(row*columns+col)*8+seedling*4;
                    int seed=WildIndex(key,20000001);
                    int x=OriginX-HabitatMargin+col*pitch+seed%pitch;
                    int y=HabitatTop+row*pitch+WildIndex(key+1,20000001)%pitch;
                    var climate=ecology.At(x,y);
                    int cover=climate.Canopy;
                    // At or below this threshold even full shelter cannot
                    // recruit a stem into the existing glade.
                    if(cover*4<=MinimumCanopy+120) continue;
                    int strength=ExposureAt(x,y,climate.Grass,cover);
                    if(strength!=0)
                    {
                        // Swales join in damp soil. Wind cuts through the same
                        // catchment in long irregular lanes between higher ribs.
                        int twist=ForestField(5205000,x,y,18600,5300);
                        int pocket=ForestField(5305000,x+twist,y,23500,620)
                            +ForestField(5405000,x,y-twist,8300,240);
                        int ridge=ForestField(5555000,x+(y-HabitatTop)/3+twist,y/3,16800,740);
                        int target=strength<0
                            ? Math.Clamp(cover+Math.Min(450,cover*2)+pocket/2-80,0,1000)
                            : Math.Clamp(cover/2+ridge+Math.Min(0,pocket)/3-30,0,1000);
                        // Keep existing glades clear of new detached specimens.
                        target=Math.Min(target,Math.Max(0,cover*4-120));
                        cover+=(target-cover)*Math.Abs(strength)/1000;
                        // Relax each candidate inside its own cell. Re-test the
                        // shifted socket against the wet edge, slope and neighbours.
                        int localX=seed%pitch;
                        int offsetInRow=y-HabitatTop-row*pitch;
                        int slideX=Math.Clamp(localX+twist/2,0,pitch-1);
                        int slideY=Math.Clamp(offsetInRow+(strength>0 ? -twist/3 : pocket*3),0,pitch-1);
                        x+=(slideX-localX)*Math.Abs(strength)/1000;
                        y+=(slideY-offsetInRow)*Math.Abs(strength)/1000;
                    }
                    if(cover<=MinimumCanopy || cover<MinimumCanopy+WildIndex(key+2,821-MinimumCanopy)) continue;
                    int r=Math.Abs(x-OriginX);
                    bool drainage=SurveyedDrainage(y);
                    if((!drainage || r+foot>=LandMargin || y<=ShelfTop+foot) &&
                        !coast.Dry(x,y,foot,foot)) continue;
                    if(drainage)
                    {
                        if(RiverWet(x,y)) continue;
                    }
                    else if(r<=ThirdHalf+foot) continue;
                    else if(r<ReliefShoe)
                    {
                        var edge=RiverAt(x<OriginX ? -1 : 1,(MainY-y)*.001f);
                        if(r<=Math.Abs(edge.Dry)*1000+foot) continue;
                    }
                    if(WoodedEdge(0,x,y,static _=>true)>=0) continue;
                    int h=Grade(x,y);
                    if(h<=RidgeCoast.Water+foot/2) continue;

                    // A ledge can sustain a tree beside a sheer wall. Only
                    // its own root plate has to be dry and gently inclined.
                    int west=Grade(x-foot,y),east=Grade(x+foot,y);
                    int north=Grade(x,y-foot),south=Grade(x,y+foot);
                    if(Math.Min(Math.Min(west,east),Math.Min(north,south))<=RidgeCoast.Water) continue;
                    int dx=east-west,dy=south-north;
                    if((long)dx*dx+(long)dy*dy>(long)foot*foot*2) continue;
                    // Successive cohorts at the sheltered edge are mostly
                    // young. Leave older emergent crowns in irregular groups
                    // among them and tighten their spacing under dense shade.
                    int age=ForestField(2300000,x,y,16000,800)
                        +ForestField(2983000,x+y/4,y,53000,650)-strength/3;
                    int tilt=Math.Abs(dx)+Math.Abs(dy);
                    int radius=Math.Clamp(1550+2*cover+age+WildRange(key+3,-800,1100)-tilt/3,1300,MaximumCrown);

                    // Mature parent stands with small companion trees, versus
                    // slender windbreaks with a wide lee. Keep the 5 m maximum
                    // so the same competition stencil covers every neighbour.
                    if(strength!=0)
                        radius=Math.Clamp(radius+(strength<0 ? (seed%5<2 ? 1160 : -440) : -230)
                            *Math.Abs(strength)/1000,1300,MaximumCrown);
                    // One old seed tree rises above shorter neighbours.
                    // At a lit break recruit low saplings and leave the
                    // opposite lip open. The 5 m stencil stays unchanged.
                    int elder=Landform.Blend(0,900,Landform.Ramp(age,180,940));
                    int crown=seed%5<2 ? elder+cover/4 : -elder/3;
                    radius=Math.Clamp(radius+crown-climate.Grass*3/5,1300,MaximumCrown);
                    bool room=true;
                    for(int j=Math.Max(0,row-2);j<=row && room;j++)
                    for(int i=Math.Max(0,col-2);i<=Math.Min(columns-1,j==row ? col-1 : col+2);i++)
                    {
                        var p=canopy[j%3*columns+i];
                        if(p.Radius==0) continue;
                        int a=x-p.X,b=y-p.Y;
                        int gap=(p.Radius+radius)*(790-(p.Cover+cover)/10)/1000;
                        if(strength<0) gap+=gap*strength/5000;
                        if(a*a+b*b<gap*gap) { room=false; break; }
                    }
                    if(!room) continue;
                    canopy[at]=(x,y,radius,cover);
                    yield return (x,y,radius,seed);
                    break;
                }
            }
        }

        // Clearable stands own exact closed wire rectangles. The lane cuts
        // remove only the covered millimetres. Do not round each remnant
        // back to a centre and half extents, which loses one side of a gap.
        private sealed class WoodCut
        {
            internal readonly (int L,int T,int R,int B)[][] Rows;
            private readonly (int L,int T,int R,int B)[]?[] lips;
            // Most lane advances only need collision rows. Compile exposed
            // faces on the first worker, target or view query for this ID.
            internal (int L,int T,int R,int B)[] Faces(int id) =>
                System.Threading.Volatile.Read(ref lips[id]) ??
                PublishGeometry(ref lips[id],WoodShape.Exposed(Rows[id]));

            internal readonly CutLayer Layer;

            // A lane forecast starts with the seat's known remnants. Only
            // the nearby earlier stations of this order are superimposed.
            internal WoodCut(RidgeMap map,CutLayer? planned=null)
            {
                Layer=planned??map.Cuts;
                var prior=planned!=null && !map.CutPatches.IsEmpty ? map.CutWood.Rows : null;
                Rows=new (int,int,int,int)[map.woodShapes.Length][];
                lips=new (int,int,int,int)[map.woodShapes.Length][];
                // Work in the physical cut layer's canonical order. Seats
                // may learn the same openings from different directions.
                // Dispatch each strip only to overlapping stand candidates.
                var changed=new List<(int L,int T,int R,int B)>?[Rows.Length];
                foreach(var cut in Layer.Patches)
                {
                    var rows=map.woodIndex==null ? default :
                        new Battlefield.WallIndex.Rows(map.woodIndex,cut.L,cut.T,cut.R,cut.B);
                    for(int j=0;j<map.woodOrder.Length;j++)
                    {
                        if(map.woodIndex!=null && (j=rows.Next())==map.woodOrder.Length) break;
                        int id=map.woodOrder[j];
                        var bound=map.woodland[id];
                        if(cut.R<bound.X-bound.Width || cut.L>bound.X+bound.Width ||
                            cut.B<bound.Y-bound.Depth || cut.T>bound.Y+bound.Depth) continue;
                        var pieces=changed[id];
                        if(pieces==null)
                        {
                            var original=prior?[id]??map.woodShapes[id].Boxes;
                            bool touches=false;
                            foreach(var p in original)
                                if(RidgeTileRanges.Meets(p,cut)) { touches=true; break; }
                            if(!touches) continue;
                            pieces=changed[id]=new List<(int,int,int,int)>(original);
                        }
                        for(int i=pieces.Count-1;i>=0;i--)
                        {
                            var p=pieces[i];
                            int l=Math.Max(p.L,cut.L),r=Math.Min(p.R,cut.R);
                            int t=Math.Max(p.T,cut.T),b=Math.Min(p.B,cut.B);
                            if(l>r || t>b) continue;
                            pieces.RemoveAt(i);
                            if(t>p.T) pieces.Add((p.L,p.T,p.R,t-1));
                            if(b<p.B) pieces.Add((p.L,b+1,p.R,p.B));
                            if(l>p.L) pieces.Add((p.L,t,l-1,b));
                            if(r<p.R) pieces.Add((r+1,t,p.R,b));
                        }
                    }
                }
                foreach(int id in map.woodOrder)
                {
                    Rows[id]=changed[id]?.ToArray()??prior?[id]??map.woodShapes[id].Boxes;
                    if(ReferenceEquals(Rows[id],map.woodShapes[id].Boxes)) lips[id]=map.woodShapes[id].Lips;
                }
            }
        }

        private WoodCut? woodCut;
        private WoodCut CutWood=>System.Threading.Volatile.Read(ref woodCut) ??
            PublishGeometry(ref woodCut,new WoodCut(this));
        internal bool HasWoodCut(int id)=>!CutPatches.IsEmpty &&
            !ReferenceEquals(CutWood.Rows[id],woodShapes[id].Boxes);
        internal ReadOnlySpan<(int L,int T,int R,int B)> WoodAfterCuts(int id)
        {
            if((uint)id>=woodShapes.Length || woodShapes[id]==null)
                throw new ArgumentOutOfRangeException(nameof(id));
            if(CutPatches.IsEmpty) return woodShapes[id].Boxes;
            return CutWood.Rows[id];
        }

        public ReadOnlySpan<(int L,int T,int R,int B)> StandingWood(int id) => StandingWood(id,null);
        private ReadOnlySpan<(int L,int T,int R,int B)> StandingWood(int id,WoodCut? planned) =>
            Cleared(id) ? default : planned==null ? WoodAfterCuts(id) : planned.Rows[id];

        // Static supports and the mutable layer belong to the caller's map.
        // Low grass and decorative plants have no collision or sight volume.
        public bool WoodlandClear(double x,double y,double tx,double ty,int halfX,int halfY) =>
            WoodlandClear(x,y,tx,ty,halfX,halfY,null);

        private bool WoodlandClear(double x,double y,double tx,double ty,int halfX,int halfY,WoodCut? planned)
        {
            if(halfX<0 || halfY<0 || halfX>Margin || halfY>(Bottom-Top)/2 ||
                !(x>=OriginX-Margin && x<=OriginX+Margin && y>=Top && y<=Bottom &&
                tx>=OriginX-Margin && tx<=OriginX+Margin && ty>=Top && ty<=Bottom)) return false;
            var rows=woodIndex==null ? default : new Battlefield.WallIndex.Rows(woodIndex,
                Math.Min(x,tx)-halfX,Math.Min(y,ty)-halfY,Math.Max(x,tx)+halfX,Math.Max(y,ty)+halfY);
            for(int i=0;i<woodOrder.Length;i++)
            {
                if(woodIndex!=null && (i=rows.Next())==woodOrder.Length) break;
                foreach(var p in StandingWood(woodOrder[i],planned))
                {
                    double enter=0,leave=1;
                    if(Battlefield.Clip(x,tx-x,(double)p.L-halfX,(double)p.R+halfX,ref enter,ref leave) &&
                       Battlefield.Clip(y,ty-y,(double)p.T-halfY,(double)p.B+halfY,ref enter,ref leave)) return false;
                }
            }
            return TimberClear(x,y,tx,ty,halfX,halfY,planned?.Layer);
        }

        // Ground rays pass beneath the crowns but intersect stems and
        // standing brush. Terrain, structures and viewer range remain separate.
        public bool WoodlandSight(int x,int y,int tx,int ty)=>
            WoodlandClear(x,y,tx,ty,0,0) && WreckSight(x,y,tx,ty);

        public enum Canopy : byte { Open, Patchy, Continuous }
        // Standard authored canopy stratum above local support, in mm.
        private RidgeSize CanopyFrame=>Scale.Get("Fir");
        public int CanopyHeight=>CanopyFrame.Height;

        // Resolve the sky over one relief cell from actual retained
        // crowns and dense stands, never from habitat suitability. Five
        // samples distinguish a closed roof from a broken edge.
        public Canopy Overhead(int x,int y)=>Overhead(x,y,null);

        private Canopy Overhead(int x,int y,WoodCut? planned)
        {
            bool Opened(int a,int b)=>CanopyCutAt(a,b) || planned?.Layer.Contains(a,b,true)==true;
            if(!Contains(x,y) || Opened(x,y)) return Canopy.Open;
            const int reach=ReliefPitch/2,search=MaximumCrown+reach,samples=5,full=(1<<samples)-1;
            // A narrow cut clears brush at grade. Retained thicket crowns
            // project the inscribed drip radius of the common field tree.
            // A broad opening cuts the overhang as well as the stem.
            var frame=CanopyFrame;
            int branch=Math.Min(MaximumCrown,Math.Min(frame.HalfX,frame.HalfY));
            int extent=reach+branch;
            int mask=0;
            var rows=woodIndex==null ? default : new Battlefield.WallIndex.Rows(woodIndex,
                x-extent,y-extent,x+extent,y+extent);
            for(int i=0;i<woodOrder.Length && mask!=full;i++)
            {
                if(woodIndex!=null && (i=rows.Next())==woodOrder.Length) break;
                if(CrownLost(woodOrder[i])) continue;
                foreach(var p in StandingWood(woodOrder[i],planned))
                {
                    if(x<p.L-extent || x>p.R+extent || y<p.T-extent || y>p.B+extent) continue;
                    for(int k=0;k<samples;k++)
                    {
                        var (a,b)=Sample(k);
                        int dx=Math.Max(0,Math.Max(p.L-a,a-p.R));
                        int dy=Math.Max(0,Math.Max(p.T-b,b-p.B));
                        if(dx*dx+dy*dy<=branch*branch) mask|=1<<k;
                    }
                }
            }
            if(mask!=full)
            {
                var forest=Forest;
                foreach(int i in new RidgeTileRanges.Candidates(forest.Index,x-search,y-search,x+search,y+search))
                {
                    var tree=forest.Plants[i];
                    int r=tree.Radius;
                    if(Math.Abs(tree.X-x)>r+reach || Math.Abs(tree.Y-y)>r+reach ||
                        !Standing(tree.X,tree.Y) || planned?.Layer.Contains(tree.X,tree.Y,false)==true) continue;
                    for(int k=0;k<samples;k++)
                    {
                        var (a,b)=Sample(k);
                        int dx=a-tree.X,dy=b-tree.Y;
                        if(dx*dx+dy*dy<=r*r) mask|=1<<k;
                    }
                    if(mask==full) break;
                }
            }
            if(!CutPatches.IsEmpty || planned!=null)
                for(int k=1;k<samples;k++)
                {
                    var (a,b)=Sample(k);
                    if(Opened(a,b)) mask&=~(1<<k);
                }
            return mask==full ? Canopy.Continuous : mask==0 ? Canopy.Open : Canopy.Patchy;

            (int X,int Y) Sample(int k)=>k==0 ? (x,y) :
                (x+((k&1)==0 ? -reach : reach),y+(k<=2 ? -reach : reach));
        }

        private int[] WoodOrder()
        {
            // Resolve overlapping edge queries in public bank and slot order.
            int count=CoverCount+GroveCount;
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
                if(CrownLost(id)) continue;
                foreach(var p in StandingWood(id))
                {
                    int dx=Math.Max(0,Math.Max(p.L-x,x-p.R));
                    int dy=Math.Max(0,Math.Max(p.T-y,y-p.B));
                    if(dx>edge || dy>edge || (long)dx*dx+(long)dy*dy>(long)edge*edge) continue;
                    if(intact(id)) return id;
                    break;
                }
            }
            return -1;
        }
    }
}
