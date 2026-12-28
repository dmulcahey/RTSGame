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

        public ReadOnlySpan<(int L,int T,int R,int B)> GroveLips(int id)
        {
            if(!RidgeFeature.IsGrove(id) || !RidgeFeature.Exists(this,id))
                throw new ArgumentOutOfRangeException(nameof(id));
            return woodShapes[id].Lips;
        }

        internal (int X,int Y) GrovePoint(int id,int x,int y) => woodShapes[id].Point(x,y);

        // Drain the complete relief before selecting any roots. Cover and
        // harvestable stands share the same succession field as the forest
        // between them. IDs provide ownership, never a planting rectangle.
        private int SurveyWoods(out WoodShape[] shapes)
        {
            SurveyTides();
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
                if(ApproachOccupied(x,y,w,d)) return 0;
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
                if(best==0) throw new InvalidOperationException($"No dry woodland for feature {id}.");
                woodland[id]=root;
                if(RidgeFeature.IsGrove(id))
                {
                    trees.Clear();
                    trees.Add(root);
                    int seasons=WildRange(key+800,800,1500)/100;
                    for(int season=0;season<seasons;season++)
                    {
                        long bestGrowth=0;
                        (int X,int Y,int Width,int Depth) next=default;
                        for(int trial=0;trial<48;trial++)
                        {
                            int k=key+1000+season*500+trial*8;
                            var p=trees[trial<12 ? trees.Count-1 : WildRange(k,0,100*(trees.Count-1))/100];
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

        private const int MinimumCanopy=150,RootPlate=ReliefPitch/3;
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
            return SuccessionAt(x,y,h,step,channel,bank);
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
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if(landscapeCanopy!=null)
            {
                int value=landscapeCanopy(x,y);
                if(value < -1000 || value>1000)
                    throw new InvalidOperationException("Invalid forest weight.");
                return value;
            }
#endif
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
            => SuccessionAt(x,y,h,step,0,h<RidgeCoast.Water+4400);

        private (int Grass,int Canopy) SuccessionAt(int x,int y,int h,int step,int channel,bool bank)
        {
            int u=x+h/2+ForestField(2000000,x,y,35000,8700);
            int v=y-h/3+ForestField(2050000,x,y,24000,6200);
            int bed=Landform.Blend(0,850,Landform.Ramp(channel,450,2600));
            int group=ForestField(2100000,u,v,51000,900)+ForestField(2150000,u,v,18500,400);
            int fringe=ForestField(2200000,x,y,8300,200);
            int hill=Landform.Blend(0,250,Landform.Ramp(h,5500,14700));
            int slope=Landform.Blend(0,175,Landform.Ramp(step,1400,5600));

            // A linked chain of sunny meadows threads the rolling benches.
            // The fields bend with the folds and stop at the steeper toes.
            // Keep dense interlocking forest between them and on the hills.
            int plain=ForestField(2420000,u+(v-HabitatTop)/3,v+(OriginX+HabitatMargin-u)/5,127000,600)+
                ForestField(2470000,u,v,46500,400);
            int upland=Landform.Blend(0,650,Landform.Ramp(h,12000,22500));
            // The 16 m baseline spans both sides of a gentle fold.
            // Preserve glades along rolling 1-in-5 terrain, then grade
            // smoothly into closed, wind-shaped woodland on the flanks.
            int grade=Landform.Blend(0,680,Landform.Ramp(step,3200,7100));
            int growth=580+plain-group/5+fringe/2-upland-grade;
            int grass=Landform.Blend(0,1000,Landform.Ramp(growth,160,860));
            int canopy=620+group+fringe+hill+slope-bed;
            if(bank)
            {
                int flood=h-RidgeCoast.Water+ForestField(2250000,u,v,26000,1600);
                canopy+=Landform.Blend(-850,190,Landform.Ramp(flood,550,4400));
                grass=Landform.Blend(grass/4,grass,Landform.Ramp(flood,1200,5200));
            }
            canopy=Landform.Blend(Math.Clamp(canopy,0,1000),0,Landform.Ramp(grass,190,570));
            return (grass,canopy);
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

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        // One fresh, privately owned public survey. Never edit a published or
        // occupied match. This population drives the real timber index, seating,
        // shade, rendering and surface maps through the usual lazy construction.
        private readonly Func<int,int,int>? landscapeCanopy;
        public RidgeMap LandscapeCanopy(Func<int,int,int> milliweight)
        {
            if(milliweight==null || Survey.landscapeCanopy!=null)
                throw new InvalidOperationException("Expected a fresh forest survey.");
            var fresh=new RidgeMap(Survey.plan,Survey.Scale,Survey,shareGround:true,canopy:milliweight)
                { sourceSeed=SourceSeed };
            if(fresh.forestStems!=null || fresh.trimmed!=null || !fresh.SameSurvey(Survey) ||
                !ReferenceEquals(fresh.ground,Survey.ground))
                throw new InvalidOperationException("Study must precede highland occupancy.");
            return fresh;
        }
#endif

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
                    int seed=WildRange(key,0,2000000000)/100;
                    int x=OriginX-HabitatMargin+col*pitch+seed%pitch;
                    int y=HabitatTop+row*pitch+WildRange(key+1,0,2000000000)/100%pitch;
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
                        int localY=y-HabitatTop-row*pitch;
                        int slideX=Math.Clamp(localX+twist/2,0,pitch-1);
                        int slideY=Math.Clamp(localY+(strength>0 ? -twist/3 : pocket*3),0,pitch-1);
                        x+=(slideX-localX)*Math.Abs(strength)/1000;
                        y+=(slideY-localY)*Math.Abs(strength)/1000;
                    }
                    if(cover<=MinimumCanopy || cover<WildRange(key+2,MinimumCanopy*100,82000)/100) continue;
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
                    int age=ForestField(2300000,x,y,16000,1100);
                    int tilt=Math.Abs(dx)+Math.Abs(dy);
                    int radius=Math.Clamp(1550+2*cover+age+WildRange(key+3,-800,1100)-tilt/3,1300,5000);

                    // Mature parent stands with small companion trees, versus
                    // slender windbreaks with a wide lee. Keep the 5 m maximum
                    // so the same competition stencil covers every neighbour.
                    if(strength!=0)
                        radius=Math.Clamp(radius+(strength<0 ? (seed%5<2 ? 1160 : -440) : -230)
                            *Math.Abs(strength)/1000,1300,5000);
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
    }
}
