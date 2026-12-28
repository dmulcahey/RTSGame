#nullable enable
using System;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Public surveys store no private deployment information. Derive one
        // immutable heightfield for all placements, coverings and viewers.
        // Dimensions are wire mm. The 2 m terrain pitch divides StationStep.
        public const int ReliefPitch=StationStep, ReliefShoe=22000, ReliefCollar=3000;
        // The tide mesh covers the southern survey up to two full
        // cells before the separate drainage sheet, at every station.
        public const int TidalReach=MaxY-SouthY+MaxStation+DrainageStart-2*ReliefPitch;
        public const int TidalSkirt=160000;
        private ReliefGrid? reliefSurface;
        internal ReliefGrid ReliefSurface=>Volatile.Read(ref Survey.reliefSurface) ??
            PublishGeometry(ref Survey.reliefSurface,new ReliefGrid(Survey));
        public int HighGround=>ReliefSurface.Maximum;

        // Strike, phase and contact pattern belong to the public survey.
        // Express distances in metres along and across the local bedding.
        // Terrain, rock fragments and the surface pigment share this basis.
        public readonly struct Bedrock
        {
            public readonly float East,North,Along,Across;
            internal Bedrock(RidgeMap map)
            {
                double angle=map.WildRange(1721500,-165000,165000)*Math.PI/180000;
                East=(float)Math.Cos(angle);
                North=(float)Math.Sin(angle);
                Along=map.WildRange(1721501,-975000,975000)*.001f;
                Across=map.WildRange(1721502,-975000,975000)*.001f;
            }

            // Curved sedimentary contacts, cross-cut lenses and broad
            // intrusions. Keep the phase equations paired with RockFormation.
            public double Mineral(double east,double north)
            {
                double s=east*East+north*North+Along;
                double t=east*North-north*East+Across;
                double fold=Math.Sin(.007*s+.0036*t);
                double hinge=Math.Sin(.033*s-.015*t);
                double bed=Math.Sin(.018*t+1.56*fold+.64*hinge);
                double lens=Math.Sin(.015*s+.011*t+1.11*Math.Sin(.014*t-.0025*s));
                double district=Math.Sin(.0048*s-.0063*t);
                return Math.Min(1,Math.Max(0,.5+.33*bed+.21*lens+.15*district));
            }
        }
        public Bedrock Geology=>ReliefSurface.Rock;

        internal sealed partial class ReliefGrid
        {
            internal const int Pitch=ReliefPitch;
            private const int Guard=Pitch/2;
            internal readonly int Left,Top,Right,Bottom;
            internal readonly Bedrock Rock;
            internal int Maximum { get; private set; }
            private readonly int columns, drainageY;
            // Wire millimetres. Keep summits, signed tidal beds and all
            // intermediate survey transforms in the same integer range.
            private readonly int[] samples;
            // The coast samples the same immutable divides, knots and bedding.
            // Retain the small source, never another world-size heightfield.
            internal readonly Func<int,int,int> Headland;

            internal ReliefGrid(RidgeMap map)
            {
                // The full divide steers the springs before the tide
                // claims their outer ends. Odd metre extents land halfway
                // through the outside cells on this two-metre lattice.
                Rock=new Bedrock(map);
                Left=OriginX-map.WatershedMargin-Guard;
                Right=OriginX+map.WatershedMargin+Guard;
                Top=map.ShelfTop-Guard;
                drainageY=map.MainY-DrainageStart;
                Bottom=map.Bottom+Guard;
                columns=(Right-Left)/Pitch+1;
                int rows=(Bottom-Top)/Pitch+1;
                samples=new int[checked(rows*columns)];
                // Shoreline, roots and resource sites consume these heights.
                // Their placement cannot feed back into the relief.
                Headland=CarveHeights(map);
            }

            // Plan drainage on the complete watershed. Only after the
            // courses are known do the side sounds take ownership of the
            // outer triangles. Keep both ghost columns for interpolation.
            internal ReliefGrid(ReliefGrid catchment,int margin)
            {
                Left=OriginX-margin-Guard;
                Right=OriginX+margin+Guard;
                Rock=catchment.Rock;
                Headland=catchment.Headland;
                drainageY=catchment.drainageY;
                Top=catchment.Top;
                Bottom=catchment.Bottom;
                columns=(Right-Left)/Pitch+1;
                int rows=(Bottom-Top)/Pitch+1;
                samples=new int[checked(rows*columns)];
                int start=(Left-catchment.Left)/Pitch;
                for(int j=0;j<rows;j++)
                    Array.Copy(catchment.samples,start+j*catchment.columns,samples,j*columns,columns);
            }

            // Linked sections of one watershed share crest height and width.
            // Distances are in survey mm. The divide can broaden, lose height
            // at a saddle and fork without dropping to the valley floor.
            private readonly struct Crest
            {
                internal readonly int X,Z,Height,Width;
                internal readonly bool Mantled;
                internal Crest(int x,int z,int height,int width,bool mantled=false)
                {
                    X=x;
                    Z=z;
                    Height=height;
                    Width=width;
                    Mantled=mantled;
                }
            }

            private readonly struct Massif
            {
                private readonly Crest a,b;
                private readonly int dx,dz,length,face,bow,left,right,south,north;
                private readonly bool escarpment;
                internal bool Mantled=>a.Mantled || b.Mantled;
                internal Massif(Crest start,Crest end,int dip,int curve,bool scarp)
                {
                    a=start;
                    b=end;
                    dx=end.X-start.X;
                    dz=end.Z-start.Z;
                    length=(int)Math.Sqrt((long)dx*dx+(long)dz*dz);
                    if(length==0)throw new ArgumentException("A divide needs distinct crest stations.");
                    face=dip;
                    bow=curve;
                    escarpment=scarp;
                    // The long back slope extends to 3/2 of the nominal
                    // width. Include the bowed centreline and rounding.
                    int radius=3*Math.Max(start.Width,end.Width)/2+Math.Abs(curve)+Pitch;
                    left=Math.Min(start.X,end.X)-radius;
                    right=Math.Max(start.X,end.X)+radius;
                    south=Math.Min(start.Z,end.Z)-radius;
                    north=Math.Max(start.Z,end.Z)+radius;
                }

                internal bool Near(int east,int excursion)=>east>=left-excursion && east<=right+excursion;

                internal int Lift(int x,int z)
                {
                    if(z<south || z>north || x<left || x>right)return 0;
                    int u=x-a.X,v=z-a.Z;
                    int along=(int)(((long)u*dx+(long)v*dz)/length);
                    int cross=face*(int)(((long)v*dx-(long)u*dz)/length);
                    int station=Math.Clamp(along,0,length);
                    int t=Landform.Ramp(station,0,length);
                    cross-=bow*(t*(4096-t)/1024)/4096;
                    int span=Landform.Blend(a.Width,b.Width,t);
                    // A rounded end is shared with the adjoining spur.
                    // Offset by signed cross-slope even around the end so
                    // the fast retreat of the front leaves no axial cut.
                    int tail=along-station;
                    int d=tail==0 ? Math.Abs(cross) :
                        (int)Math.Sqrt((long)tail*tail+(long)cross*cross);
                    d+=cross/3;
                    if(d>=span)return 0;
                    int fall=Landform.Ramp(d,0,span);
                    if(escarpment)
                    {
                        // A weathered cap on a dipping bed with a narrow
                        // exposed face, a lower tread and a broad apron.
                        int step=Landform.Ramp(d,span/9,span*7/20);
                        int toe=Landform.Ramp(d,span/2,span*7/10);
                        int ledge=(fall*3+step*5+toe*2)/10;
                        fall=Landform.Blend(fall,ledge,Landform.Ramp(cross,0,span/11));
                    }
                    else
                    {
                        // Retain a sharp arête over an apron of scree.
                        fall=(fall*2+3*(d*4096/span))/5;
                    }
                    int height=Landform.Blend(a.Height,b.Height,t);
                    return height*(4096-fall)/4096;
                }
            }

            // Generate only the lattice knots, once per map. The origin
            // stays at the estuary when width changes. Include the enclosing
            // knot on each side, including for negative eastings.
            private readonly struct Strata
            {
                private readonly int span,offset,stride;
                private readonly int[] values;

                internal Strata(RidgeMap map,ref int key,int pitch,int amplitude)
                    :this(map,ref key,pitch,amplitude,ref key,0,0) {}

                // Allocate new coastal knots from a separate stream. Extending
                // a lattice cannot shift inland samples or subsequent layers.
                internal Strata(RidgeMap map,ref int key,int pitch,int amplitude,
                    ref int coastal,int side,int north)
                {
                    span=pitch;
                    int inner=(map.WatershedMargin+Guard)/span+1;
                    int depth=(map.NorthEnd+Guard+96000)/span+2;
                    int half=Math.Max(inner,(map.LandMargin+Guard+side)/span+1);
                    offset=half*span;
                    stride=half*2+1;
                    int lines=(map.NorthEnd+Guard+96000+north)/span+2;
                    values=new int[checked(lines*stride)];
                    for(int j=0;j<lines;j++)
                    for(int i=-half;i<=half;i++)
                    {
                        int draw=j<depth && Math.Abs(i)<=inner ? key++ : coastal++;
                        values[j*stride+half+i]=map.WildRange(draw,-amplitude,amplitude);
                    }
                }

                internal int Sample(int east,int north)
                {
                    int x=east+offset,z=north+96000;
                    int k=x/span+stride*(z/span);
                    int t=Landform.Ramp(x%span,0,span);
                    int a=Landform.Blend(values[k],values[k+1],t);
                    int b=Landform.Blend(values[k+stride],values[k+stride+1],t);
                    return Landform.Blend(a,b,Landform.Ramp(z%span,0,span));
                }
            }

            // Differential erosion leaves coarse beds projecting from a
            // scarp and cuts softer ones back. Cross joints open vertically
            // through the granite rather than following height contours.
            private int Outcrop(int east,int north,int stone,int sweep,int tilt,
                int rib,int joint,int chip,int bedding)
            {
                if(stone<1800)return stone;
                int mineral=(int)(4096*Rock.Mineral(east*.001,north*.001)+.5);
                int shelf=4096-Landform.Ramp(mineral,730,1710);
                int slate=Landform.Ramp(mineral,2410,3310);
                int tor=4096-shelf-slate;

                // Erosion of inclined beds forms alternating shallow aprons
                // and steep sandstone steps. Vary their spacing with dip.
                int bench=stone+(east-2*north)/42+bedding/4+tilt/3+chip/2;
                static int Scarp(int at,int height,int toe,int lip,int tail)
                {
                    if(at<=toe || at>=tail)return 0;
                    int profile=at<=lip ? Landform.Ramp(at,toe,lip) : 4096-Landform.Ramp(at,lip,tail);
                    return height*profile/4096;
                }
                int ledge=Scarp(bench,5300,9000,11700,24300)
                         +Scarp(bench,7800,21800,24900,44100)
                         +Scarp(bench,10400,42100,45500,68000)
                         +Scarp(bench,7900,68300,72700,97800);
                int sandstone=ledge+rib/4+chip/3;

                // Granite fractures across two distinct joint sets. Their
                // hollows taper out under the colluvium at the foot.
                int fracture=Math.Min(Math.Abs(joint+tilt/7+chip/3),
                    Math.Abs(rib-sweep/3+chip/2)*2);
                int split=4096-Landform.Ramp(fracture,140,1480);
                int spine=Landform.Ramp(rib+tilt/4,-2800,2600);
                int granite=Landform.Blend(1000,7600,spine)-Landform.Blend(0,9000,split)+chip*2/3;

                // Darker beds break into long inclined fins. Flutes and
                // short saddles interrupt the crest before channel incision.
                int keel=Math.Abs(rib+joint/3+sweep/5);
                int ridge=4096-Landform.Ramp(keel,0,4100);
                int gully=4096-Landform.Ramp(Math.Abs(tilt+joint*2),0,5800);
                int cleft=Landform.Blend(-2600,10800,ridge)-Landform.Blend(0,7900,gully)+chip;
                int lift=(shelf*sandstone+tor*granite+slate*cleft)/4096;
                int mantle=Landform.Ramp(stone,1800,23200);
                return stone+Landform.Blend(0,lift,mantle);
            }

            private Func<int,int,int> CarveHeights(RidgeMap map)
            {
                int rows=samples.Length/columns,margin=map.WatershedMargin;
                int Draw(int id,int lo,int hi)=>map.WildRange(980000+id,lo,hi);
                int side=Draw(0,0,100)==0 ? -1 : 1;
                int polar=Draw(1,0,100)==0 ? -1 : 1;
                int facing=Draw(2,0,100)==0 ? -1 : 1;
                // Lateral bands are percentages of a bank. Latitudes, summit
                // relief and slope lengths are in metres. Rotate the two
                // systems independently and vary their strikes and divides.
                // A single long hinge can pitch the inland range toward
                // the coast or turn it back over a foothill. All spurs share
                // the displaced watershed before the collectors are cut.
                int angle=Draw(740,-294000,253000);
                int hinge=Draw(741,335000,723000);
                int bow=Draw(742,-161000,137000);
                Crest Knot(int id,int west,int east,int low,int high,int minRise,int maxRise,int span)
                {
                    int key=10+id*4;
                    int x=(int)((long)margin*Draw(key,west*100,east*100)/10000);
                    int z=Draw(key+1,low*1000,high*1000);
                    if(x>0)
                    {
                        int run=(int)((long)(x-margin/2)*angle/margin);
                        int back=Landform.Lobe(z-hinge,389000,Math.Abs(bow));
                        x+=Landform.Blend(0,Math.Sign(bow)*back,
                            Landform.Ramp(Math.Min(x,margin-x),0,margin/3));
                        z+=Landform.Blend(0,run,Landform.Ramp(Math.Min(z,map.NorthEnd-z),0,235000));
                    }
                    if((x<0 ? facing : polar)<0)z=map.NorthEnd-z;
                    return new Crest(side*x,z,Draw(key+2,minRise*1000,maxRise*1000),
                        Draw(key+3,span*800,span*1200));
                }
                var folds=new System.Collections.Generic.List<Massif>();
                int bendKey=300;
                void Divide(int front,bool scarp,params Crest[] line)
                {
                    for(int i=1;i<line.Length;i++)
                    {
                        var a=line[i-1];
                        var b=line[i];
                        int bend=Math.Min(a.Width,b.Width)/3;
                        folds.Add(new Massif(a,b,front,Draw(bendKey++,-bend,bend),scarp));
                    }
                }

                // A high folded range with a deep col and a pair of hanging
                // valleys. Spurs follow the same watershed down into the
                // lowlands instead of growing separate cones on a flat base.
                var tooth=Knot(0,21,31,295,481,46,64,105);
                var col=Knot(1,36,45,405,558,16,29,122);
                var crest=Knot(2,52,63,556,717,75,86,183);
                var horn=Knot(3,70,80,733,922,47,72,113);
                int wind=side*polar;
                Divide(wind,false,Knot(4,4,12,115,343,6,15,89),tooth,col,crest,horn,
                    Knot(5,92,102,635,882,12,39,124));
                // A hanging valley can share the lower saddle instead of
                // every secondary ridge radiating from one star-shaped peak.
                var upper=Draw(743,0,100)==0 ? crest : col;
                var lower=Draw(744,0,100)==0 ? crest : horn;
                Divide(-wind,false,upper,Knot(6,37,48,741,877,42,63,96),
                    Knot(7,13,32,938,1086,8,28,107));
                Divide(wind,false,lower,Knot(8,61,72,367,463,41,62,101),
                    Knot(9,56,68,127,242,6,22,93));
                Divide(wind,true,horn,Knot(10,79,92,391,581,25,44,81),
                    Knot(11,93,101,272,386,5,14,65));
                Divide(-wind,false,tooth,Knot(12,9,21,522,644,10,26,69));
                // Split coastal exposures, with low wooded saddles between.
                Divide(-wind,true,Knot(13,25,39,73,140,10,18,91),
                    Knot(14,41,55,5,99,27,43,104),Knot(15,63,81,-2,92,4,15,78));
                Divide(wind,false,Knot(16,37,53,930,1000,15,32,86),
                    Knot(17,56,64,969,1081,38,61,111));

                // On the far bank, run a second divide along the local
                // bedding. A low col separates two crests. Subsidiary
                // spurs open the ravines between them instead of cutting
                // the same circular bowl into every watershed.
                var brow=Knot(19,-81,-49,182,414,61,79,263);
                var downs=Knot(20,-46,-31,418,574,28,43,226);
                int dip=side*facing;
                int ux=(int)(Rock.East*4096),uz=(int)(Rock.North*4096);
                if((long)(downs.X-brow.X)*ux+(long)(downs.Z-brow.Z)*uz<0)
                {
                    ux=-ux;
                    uz=-uz;
                }
                // Along-strike distances describe the broken backbone.
                // Across strike the shorter, steeper fronts change hands
                // at the saddle or a fault. Express the spans in metres.
                Crest Limb(Crest root,int id,int lo,int hi,int near,int far,int low,int high,int width)
                {
                    int key=600+4*id;
                    int run=Draw(key,lo*1000,hi*1000);
                    int offset=Draw(key+1,near*1000,far*1000);
                    int x=root.X+(int)(((long)run*ux-(long)offset*uz)/4096);
                    int z=root.Z+(int)(((long)run*uz+(long)offset*ux)/4096);
                    return new Crest(x,z,Draw(key+2,low*1000,high*1000),
                        Draw(key+3,width*730,width*1270),mantled:true);
                }
                bendKey=700;
                var flank=Limb(brow,0,-249,-131,-120,93,32,59,172);
                var pass=Limb(brow,1,127,249,-112,87,13,27,135);
                var crag=Limb(brow,2,306,464,-124,152,35,63,151);
                Divide(-dip,false,Limb(brow,3,-473,-334,-145,143,5,19,143),flank,brow,pass);
                Divide(dip,true,pass,crag,Limb(brow,4,552,714,-216,166,6,21,121));
                int arms=Draw(690,200,400)/100;
                int lee=Draw(691,0,100)==0 ? 1 : -1;
                for(int a=0;a<arms;a++)
                {
                    var root=a==0 || a==3 ? brow : a==1 ? crag : flank;
                    int key=5+2*a;
                    int sign=a==0 || a==2 ? lee : -lee;
                    int bend=sign*Draw(692+a,71000,177000)/1000;
                    var rib=Limb(root,key,-130,117,bend-24,bend+24,21,44,102);
                    var end=Limb(rib,key+1,-86,163,sign*164-73,sign*164+73,4,14,72);
                    Divide(sign*dip,a==1,root,rib,end);
                }
                // Longer backslope and open grass saddles beneath the
                // harder transverse ribs. Meet the valley on either bank.
                Divide(dip,false,Limb(downs,13,-361,-207,-158,151,8,19,118),downs,
                    Limb(downs,14,199,361,-148,147,5,16,91));
                // Keep the bedrock and coastal draws independent of the
                // number of inland spurs.
                bendKey=323;
                var tor=Knot(27,-88,-72,738,911,59,78,141);
                Divide(-dip,false,Knot(28,-103,-94,597,746,12,31,101),tor,
                    Knot(29,-68,-55,911,1062,22,42,124));
                Divide(dip,false,tor,Knot(30,-74,-56,648,731,15,24,94));
                Divide(-dip,true,Knot(31,-17,-9,795,886,9,24,123),
                    Knot(32,-22,-8,962,1079,35,57,91));
                Divide(-dip,false,Knot(33,-97,-85,26,116,20,36,98),
                    Knot(34,-76,-59,-20,52,4,15,79));

                // One broken spine crosses the north of the basin obliquely.
                // On the far flank a much lower shoulder falls towards the
                // sound. Neither follows the rectangular extent of the grid.
                Crest Cape(int id,int fraction,int z,int h,int halfWidth)
                {
                    int x=(int)((long)margin*side*fraction/100);
                    return new Crest(x+Draw(id,-41000,41000),map.NorthEnd+z+Draw(id+1,-33000,33000),
                        h+Draw(id+2,-3900,3900),halfWidth);
                }
                bendKey=328;
                Divide(-side,false,Cape(510,26,-186000,7200,78000),
                    Cape(513,43,-44000,31300,107000),Cape(516,59,61000,44500,101000),
                    Cape(519,76,198000,14100,83000));
                Divide(side,true,Cape(522,-37,198000,24900,97000),
                    Cape(525,-51,114000,29500,143000),Cape(528,-82,-113000,9700,152000));
                // An oblique return into the western or eastern promontory.
                // Break the long exposed slope with a saddle before the sea.
                int spurZ=Draw(531,294000,751000);
                Divide(wind,false,new Crest(side*(margin-191000),spurZ-103000,10300,113000),
                    new Crest(side*(margin-53000),spurZ,Draw(532,26400,39700),88000),
                    new Crest(side*(margin+87000),spurZ+151000,15500,72000));

                // A lower cuesta turns into the back of the rolling basin.
                // The asymmetric ridge, col and eroded ends define two distinct
                // valley heads rather than one long, featureless grass slope.
                // These are connected to the existing watershed before incision.
                bendKey=352;
                var sill=Knot(36,-43,-31,642,793,31,48,146);
                var nose=Knot(37,-51,-40,511,599,18,31,86);
                Divide(-dip,true,Knot(38,-69,-56,861,959,8,16,72),sill,nose,
                    Knot(39,-27,-15,308,417,11,24,82));
                Divide(dip,false,sill,Knot(40,-25,-17,700,780,10,17,106),
                    Knot(41,-12,-4,654,722,5,13,71));
                // A lone spur in the lee ends in a wooded shoulder, leaving
                // open soil below. Its long axis follows a different fault.
                Divide(dip,false,Knot(42,-96,-82,390,505,3,13,94),
                    Knot(43,-85,-72,531,663,29,49,114),
                    Knot(44,-72,-65,598,687,18,26,69));

                // Cache one sample per knot and bound the set of segments
                // per column by all four east-west displacement terms.
                int firstKey=10000000,coastKey=41100000;
                Strata Belt(int pitch,int amplitude)=>new Strata(map,ref firstKey,pitch,amplitude,
                    ref coastKey,RidgeCoast.FlankReach,RidgeCoast.ShelfReach);
                const int drift=16200, flute=5400, fracture=1100, sweepWidth=154000;
                var foldsEast=Belt(71900,drift);
                var foldsNorth=Belt(52700,12500);
                var ribs=Belt(29300,flute);
                var cracks=Belt(17100,3200);
                var flakes=Belt(9200,fracture);
                var floodplain=Belt(153000,6600);
                var basinAxis=Belt(308000,127000);
                var foot=Belt(175000,38000);
                var warp=Belt(274000,sweepWidth);
                var bedding=Belt(119000,33400);
                var localFolds=new Massif[folds.Count];
                int hollow=Draw(400,526000,661000);
                if(facing<0)hollow=map.NorthEnd-hollow;
                int rake=Draw(401,-200,200);

                // Rounded talus joins without a straight intersection line.
                static int Join(int a,int b)
                {
                    int width=Math.Min(8800,Math.Min(a,b));
                    int overlap=width-Math.Abs(a-b);
                    return Math.Max(a,b)+(overlap<=0 ? 0 : overlap*overlap/(4*width));
                }

                int Height(int east,int n,int centre,int width,Massif[] active,int ridges,out int throat)
                {
                    int sweep=foldsEast.Sample(east,n);
                    int tilt=foldsNorth.Sample(east,n);
                    int rib=ribs.Sample(east,n);
                    int breakage=cracks.Sample(east,n);
                    int crack=flakes.Sample(east,n);
                    throat=36800-sweep/2+breakage;
                    int strike=warp.Sample(east,n)/3,driftNorth=basinAxis.Sample(east,n)/3;
                    int x=east+strike+sweep+rib+crack;
                    int z=n+driftNorth+tilt+breakage-crack/2;
                    // Deep colluvium carries the longer folds but rounds
                    // over the shortest cracks. The older downs expose
                    // fresh ledges only where a resistant bed breaks through.
                    int soilX=east+strike+sweep*3/5+rib/3;
                    int soilZ=n+driftNorth+tilt*3/5+breakage/3;
                    int rock=0,downslope=0;
                    for(int q=0;q<ridges;q++)
                    {
                        ref readonly var ridge=ref active[q];
                        if(ridge.Mantled)downslope=Join(downslope,ridge.Lift(soilX,soilZ));
                        else rock=Join(rock,ridge.Lift(x,z));
                    }
                    int deep=Landform.Ramp(downslope-rock,0,9100);
                    rock=Join(rock,downslope);

                    // Deep soil drapes the low relief. Let round grassy
                    // folds roll into the basin, with only the harder
                    // remnants of the dipping bed emerging through them.
                    int basin=floodplain.Sample(east,n);
                    int shoulder=foot.Sample(east,n);
                    int swell=shoulder/4+basin/2+tilt/4-sweep/9;
                    int roll=Landform.Blend(0,14100,Landform.Ramp(swell,-8200,9800));
                    int apron=Landform.Blend(0,4300,Landform.Ramp(rock,0,12700));
                    int seam=bedding.Sample(east,n);
                    int ledge=seam+sweep/2+rib;
                    int remnant=Landform.Blend(0,13400,Landform.Ramp(ledge,16200,37400));
                    int meadow=2020+basin/6+sweep/52-tilt/49+rib/43+breakage/54;
                    int floor=roll+apron;
                    rock=Join(rock,remnant);
                    int offset=Math.Abs(n-centre+tilt+rib);
                    int plain=4096-Landform.Ramp(offset,width/3,width+84000+seam/2);
                    // Widen bends on the outside of the open trough. Incision
                    // and the channel solver consume the same relief field.
                    int flood=4096-Landform.Ramp(Math.Abs(n-centre+strike+seam+basin),width/5,width+36000);
                    plain=Math.Max(plain,Landform.Blend(0,flood,Landform.Ramp(basin,-3800,5100)));
                    int wash=plain*(4096-Landform.Ramp(rock,4100,30700))/4096;
                    int stone=Landform.Blend(0,rock,Landform.Ramp(rock,0,13900));
                    int upland=Outcrop(east,n-map.Station,stone,sweep,tilt,rib,breakage,
                        crack,seam);
                    int ribbed=Landform.Ramp(seam+tilt/2+sweep/3,4300,27700);
                    int mantle=Landform.Blend(3200,1340,ribbed)*deep/4096;
                    upland=Landform.Blend(upland,stone+sweep/11+rib/7+breakage/8,mantle);
                    return meadow+Landform.Blend(Join(floor,upland),roll/7,wash);
                }

                int Valley(int east)=>hollow+basinAxis.Sample(east,0)+(side*east+margin/2)*rake/1000;
                // Let the low country pinch at the ribs and open out into
                // flood meadows. Keep the meadow transitions off a single
                // straight contour even where a weak spur enters the plain.
                int Shoulder(int east)=>94000+foot.Sample(east,0)+bedding.Sample(east,0)/2;

                var drainage=new int[samples.Length];
                // Continue the relief through the ghost vertices. The
                // littoral reads the same triangles at the shared boundary.
                for(int i=0;i<columns;i++)
                {
                    int east=(i-columns/2)*Pitch;
                    int r=Math.Abs(east);
                    int ridges=0;
                    foreach(var m in folds)
                        if(m.Near(east,drift+flute+fracture+sweepWidth/3))localFolds[ridges++]=m;
                    int centre=Valley(east);
                    int width=Shoulder(east);
                    for(int j=0;j<rows;j++)
                    {
                        int n=SouthY-(Top+j*Pitch),k=j*columns+i;
                        int lip=Landform.Blend(0,ShelfRise,Landform.Ramp(n,OldNorth,ShelfEntry));
                        if(r<=ThirdHalf && Top+j*Pitch>=drainageY)
                        {
                            samples[k]=lip;
                            continue;
                        }
                        int h=Height(east,n,centre,width,localFolds,ridges,out int throat);
                        int interior=Landform.Ramp(r,ThirdHalf,throat);
                        // Only the southern wake still needs a fixed throat. Unfold
                        // the same beds, ridges and runoff through the old divide.
                        // The actual water course is incised after this dry survey.
                        if(interior<4096)
                            interior=Math.Max(interior,Landform.Ramp(drainageY-(Top+j*Pitch),0,16*Pitch));
                        samples[k]=Landform.Blend(lip,h,interior);
                        if(i>0 && i<columns-1 && j>0 && j<rows-1)drainage[k]=1;
                    }
                }
                Incise(drainage);
                RefreshMaximum();
                var all=folds.ToArray();
                return (east,n)=>Height(east,n,Valley(east),Shoulder(east),all,all.Length,out _);
            }

            // Distribute runoff among every lower neighbouring cell in
            // proportion to grade. Sending it all to one of eight headings
            // etched parallel channels into otherwise smooth hillsides.
            // Strict descent gives one deterministic topological pass.
            private void Incise(int[] flow)
            {
                const int axis=256,diagonal=181;
                int count=samples.Length;
                // Ten fractional bits suffice on a two-metre cell. Bound
                // their scale by the entire catchment at a single outlet.
                int rain=Math.Min(1024,int.MaxValue/count);
                var cuts=new int[count];
                var incoming=new byte[count];
                var order=new int[count];
                int end=0;
                for(int k=0;k<count;k++)
                {
                    if(flow[k]==0)continue;
                    flow[k]=rain;
                    int total=0;
                    for(int j=-1;j<=1;j++)
                    for(int i=-1;i<=1;i++)
                    {
                        int to=k+j*columns+i;
                        if(flow[to]==0)continue;
                        int drop=samples[k]-samples[to];
                        if(drop<0)incoming[k]++;
                        else total+=drop*(i*j==0 ? axis : diagonal);
                    }
                    cuts[k]=total;
                    if(incoming[k]==0)order[end++]=k;
                }
                for(int at=0;at<end;at++)
                {
                    int k=order[at],total=cuts[k];
                    if(total==0)continue;
                    // Carry fractional remainders to the next receiver.
                    // No rainfall disappears through per-neighbour rounding.
                    long remainder=0,fall=0;
                    for(int j=-1;j<=1;j++)
                    for(int i=-1;i<=1;i++)
                    {
                        int to=k+j*columns+i;
                        int drop=samples[k]-samples[to];
                        if(drop<=0 || flow[to]==0)continue;
                        int grade=drop*(i*j==0 ? axis : diagonal);
                        fall+=(long)grade*grade;
                        long amount=(long)grade*flow[k]+remainder;
                        int share=(int)(amount/total);
                        remainder=amount-(long)share*total;
                        flow[to]+=share;
                        if(--incoming[to]==0)order[end++]=to;
                    }
                    int slope=(int)Math.Min(Pitch,fall/total/axis);
                    int erosion=Math.Clamp((int)Math.Sqrt(flow[k]*372100L/rain)-960,0,6400);
                    cuts[k]=Math.Min(samples[k]/2,erosion*slope/Pitch);
                }
                // The coast intersects the outer half cell. Continue the
                // adjacent gully depth into the ghost ring, preserving its
                // own bed height. A dry ring with zero incision raised a
                // straight levee through the shoreline on all four edges.
                void Cut(int target,int k)
                {
                    int a=k-columns,b=k+columns;
                    int sides=cuts[k-1]+cuts[k+1]+cuts[a]+cuts[b];
                    int corners=cuts[a-1]+cuts[a+1]+cuts[b-1]+cuts[b+1];
                    int depth=(20*cuts[k]+2*sides+corners+16)/32;
                    int h=samples[target];
                    samples[target]=Math.Max(0,h-Math.Min(h/2,depth));
                }
                for(int at=0;at<end;at++)
                    Cut(order[at],order[at]);
                int last=count-columns;
                for(int i=0;i<columns;i++)
                {
                    int x=Math.Clamp(i,1,columns-2);
                    if(flow[columns+x]>0)Cut(i,columns+x);
                    if(flow[last-columns+x]>0)Cut(last+i,last-columns+x);
                }
                for(int row=columns;row<last;row+=columns)
                {
                    if(flow[row+1]>0)Cut(row,row+1);
                    int endCol=row+columns-1;
                    if(flow[endCol-1]>0)Cut(endCol,endCol-1);
                }
            }

            internal void RefreshMaximum()
            {
                Maximum=0;
                foreach(int h in samples) Maximum=Math.Max(Maximum,h);
            }

            // A raster distance transform locates the water, but differentiating
            // its cell corners to set the run of a whole cliff produces flutes
            // at exactly the survey pitch. Reconstruct a dry distance field by
            // separable binomial filtering. Seven rows of scratch suffice even
            // on the largest survey. Never move the river, the first bank ring
            // or a sounding. The deposit fades into this field over four cells.
            internal static void ReconstructBanks(int[] field,int stride,int limit)
            {
                if(stride<1 || field.Length==0 || field.Length%stride!=0 || limit<=Pitch)
                    throw new ArgumentException("Invalid bank distance lattice.");
                int height=field.Length/stride;
                const int radius=3,span=2*radius+1;
                var rows=new int[checked(span*stride)];
                static int Filter(int a,int b,int c,int d,int e,int f,int g) =>
                    ((a+g)+6*(b+f)+15*(c+e)+20*d+32)/64;
                for(int r=0;r<height+2*radius;r++)
                {
                    int at=Math.Clamp(r-radius,0,height-1)*stride;
                    int start=r%span*stride;
                    int Dry(int x)=>Math.Max(0,field[at+Math.Clamp(x,0,stride-1)]);
                    for(int x=0;x<stride;x++)
                        rows[start+x]=Filter(Dry(x-3),Dry(x-2),Dry(x-1),Dry(x),Dry(x+1),Dry(x+2),Dry(x+3));
                    if(r<2*radius)continue;
                    int first=(r-2*radius)*stride;
                    int Row(int offset)=>(r-offset)%span*stride;
                    int a=Row(6),b=Row(5),c=Row(4),d=Row(3),e=Row(2),f=Row(1);
                    for(int x=0;x<stride;x++)
                    {
                        int raw=field[first+x];
                        if(raw<=Pitch || raw>=limit)continue;
                        int smooth=Filter(rows[a+x],rows[b+x],rows[c+x],rows[d+x],rows[e+x],rows[f+x],rows[start+x]);
                        field[first+x]=Landform.Blend(raw,smooth,Landform.Ramp(raw,Pitch,5*Pitch));
                    }
                }
            }

            // Rain cuts the dry divide first. Once the tributaries have found
            // their courses, water can cut back the soft ground on either
            // side. Carry the floor through the two-metre survey itself so
            // bends, foothills, forest roots and mineral cover see one grade.
            private void RegradeLowlands(int[] inlet,int seam,int station,Strata basin,Strata ribs,Strata joints)
            {
                // Reconstruct the colluvial mantle from the actual catchment,
                // including its drowned channels. A cubic B-spline over 26 m
                // block means carries the gradient across knots. Clamping the
                // summits keeps distant peaks from raising a wet meadow.
                const int span=13, block=span*Pitch;
                int rows=samples.Length/columns;
                // The last clamped knot supports the inland shoulder.
                int stride=(columns-1)/span+2, count=(rows-1)/span+2;
                var floor=new int[stride*count];
                for(int row=0;row<count;row++)
                for(int col=0;col<stride;col++)
                {
                    int sum=0;
                    for(int j=-span/2;j<=span/2;j++)
                    {
                        int at=Math.Clamp(row*span+j,0,rows-1)*columns;
                        for(int i=-span/2;i<=span/2;i++)
                        {
                            int k=at+Math.Clamp(col*span+i,0,columns-1);
                            if(inlet[k]>0)sum+=Math.Clamp(samples[k],0,26000);
                        }
                    }
                    floor[row*stride+col]=sum/(span*span);
                }
                // Nonnegative weights sum to 6 * 13^3. The largest
                // accumulator is bounded by that sum times 26,000 mm.
                static int Cubic(int a,int b,int c,int d,int t)
                {
                    const int unit=6*span*span*span;
                    int u=span-t;
                    int left=u*u*u,right=t*t*t;
                    int mid=4*span*span*span-6*span*t*t+3*right;
                    return (a*left+b*mid+c*(unit-left-mid-right)+d*right+unit/2)/unit;
                }
                int Level(int i,int j)
                {
                    int origin=i/span-1+(j/span-1)*stride;
                    int x=i%span;
                    int Row(int at)=>Cubic(floor[at],floor[at+1],floor[at+2],floor[at+3],x);
                    return Cubic(Row(origin),Row(origin+stride),Row(origin+2*stride),Row(origin+3*stride),j%span);
                }

                // Let the same inclined beds that break through the uplands
                // emerge through deep alluvium in long, connected shoulders.
                // A resistant spine forks above a scoured channel. Soft
                // sweeps of deposited soil widen at the foot of each limb.
                for(int j=span;j<(count-2)*span;j++)
                for(int i=span;i<(stride-2)*span;i++)
                {
                    int k=j*columns+i,h=samples[k],d=inlet[k];
                    if(d<=2*Pitch || h>=33000)continue;
                    int x=Left+i*Pitch-OriginX;
                    int north=SouthY-(Top+j*Pitch);
                    int side=Math.Min(i,columns-1-i)*Pitch;
                    int bank=Math.Min(j,rows-1-j)*Pitch;
                    if(Math.Min(side,bank)<=block)continue;
                    int bed=Level(i,j);
                    // Follow sedimentary contacts in the public bedrock
                    // frame. Displace the joints along one fold and across
                    // its neighbour so the two axes cannot lock together.
                    // Reserve 37.2 m for the largest lateral offset by
                    // easing the frame inwards near the outermost knots.
                    int stone=(int)(Rock.Mineral(x*.001,(north-station)*.001)*4096);
                    int drag=(stone-2048)*8;
                    int frame=x-x/55;
                    int swell=bed-13000;
                    int sweep=basin.Sample(frame+drag+swell,north-drag+swell);
                    int rib=ribs.Sample(frame+drag+2*sweep,north+drag-sweep);
                    int joint=joints.Sample(frame+sweep+rib,north+sweep-rib);
                    // The coast reads the uncut divide at the seam.
                    // Independently feather the flanks and slip around
                    // the outlet instead of cutting a diagonal crease.
                    int cover=Landform.Blend(0,Landform.Ramp(side,block,3*block+sweep),
                        Landform.Ramp(bank,block,3*block-sweep));
                    if((seam-j)*Pitch<2*block)
                    {
                        int flank=Landform.Ramp(Math.Abs(x),ReliefShoe,ReliefShoe+2*block+rib);
                        int wake=Landform.Blend(flank,4096,Landform.Ramp((seam-j)*Pitch,0,2*block));
                        cover=Landform.Blend(0,cover,wake);
                    }
                    if(cover==0)continue;
                    int fold=stone+sweep/27+rib/39;
                    int shoulder=Landform.Ramp(fold,1580,3560);
                    int cap=Landform.Ramp(fold+joint/16,2740,3770);
                    int head=Landform.Blend(0,10400+bed/5,shoulder)+Landform.Blend(0,5250+sweep/7,cap);
                    int cleft=Landform.Lobe((rib+sweep)/2+joint/6,4600,head/3);
                    int high=head-cleft;
                    int mantle=875+bed/2+h/12+sweep/35+rib/71;
                    int talus=Landform.Blend(0,rib/11+joint/8,cap);
                    int grade=mantle+high+talus;
                    // Do not move the wetted bed, the first dry toe or the
                    // flanking mountain. Incise the new shoulder upstream of
                    // the bank profile, with a broader foot under deep soil.
                    int toe=Landform.Ramp(d,2*Pitch,48000+sweep/2-rib/2);
                    int apron=Landform.Blend(470+bed/4,grade,toe);
                    cover=Landform.Blend(0,cover,Landform.Ramp(d,2*Pitch,8*Pitch));
                    // Resistant knobs that stand above the local mantle
                    // keep their exposed face, even below the main summits.
                    int stoneFace=Landform.Ramp(h-bed,5100,14700);
                    int weight=Landform.Blend(0,cover,4096-Math.Max(stoneFace,Landform.Ramp(h,12500,33000)));
                    samples[k]=Landform.Blend(h,apron,weight);
                }
            }

            // The dry survey and the original tributaries agree on one bed.
            // All subsequent terrain, cliffs, roots and viewers read it.
            internal void CutTides(RidgeMap map,ReadOnlySpan<InletReach> channels)
            {
                // Work in the survey lattice, and compute the envelope once.
                // Crossing two reaches must not deepen their shared bank twice.
                const int coast=RidgeCoast.Water, reach=68000;
                int rows=samples.Length/columns;
                var inlet=new int[samples.Length];
                Array.Fill(inlet,reach);
                foreach(var p in channels)
                {
                    int col=(p.X-Left)/Pitch;
                    bool trunk=p.Group==MainReach;
                    int a=Math.Max(0,(p.Low-Top)/Pitch);
                    int b=Math.Min(rows-1,(p.High-Top+Pitch-1)/Pitch);
                    if(trunk) b=Math.Min(b,(drainageY-Top)/Pitch);
                    for(int j=a;j<=b;j++)
                    {
                        int y=Top+j*Pitch,k=j*columns+col;
                        inlet[k]=Math.Min(inlet[k],Math.Max(y-p.High,p.Low-y));
                    }
                }
                void Wind(int k,int step)
                {
                    if(inlet[k]<=0)return;
                    int j=k-step*columns;
                    int axial=Math.Min(inlet[k-step],inlet[j]);
                    int corner=Math.Min(inlet[j-step],inlet[j+step]);
                    inlet[k]=Math.Min(inlet[k],Math.Min(Math.Max(0,axial)+Pitch,Math.Max(0,corner)+Pitch*7/5));
                }
                for(int y=1;y<rows-1;y++)
                    for(int x=1;x<columns-1;x++)Wind(y*columns+x,1);
                for(int y=rows-2;y>0;y--)
                    for(int x=columns-2;x>0;x--)Wind(y*columns+x,-1);
                // Long north-running columns can be hundreds of metres
                // long and only a few metres wide. Measure the short axis
                // as well. At a joined bend use the wet union, so crossing
                // columns never leave internal ridges. The outlet continues
                // through the north ghost row and the southern wake seam.
                int seam=(drainageY-Top)/Pitch;
                for(int j=0;j<=seam;j++)
                {
                    int first=j*columns;
                    int edge=-1;
                    for(int i=1;i<columns-1;i++)
                    {
                        int k=first+i;
                        if(inlet[k]>0) {edge=i;continue;}
                        inlet[k]=Math.Max(inlet[k],Guard-(i-edge)*Pitch);
                    }
                    edge=columns;
                    for(int i=columns-2;i>0;i--)
                    {
                        int k=first+i;
                        if(inlet[k]>0) {edge=i;continue;}
                        inlet[k]=Math.Max(inlet[k],Guard-(edge-i)*Pitch);
                    }
                }
                // The coast shares the first two rows at half pitch. Carry
                // lateral distance through the ghost row too: retaining dry
                // upland samples here makes a vertical sill across the tide.
                const int mouth=RidgeCoast.MouthHalf;
                for(int i=1;i<columns-1;i++)
                {
                    int outside=Math.Abs(Left+i*Pitch-OriginX)-mouth;
                    if(outside>0)inlet[i]=Math.Min(inlet[i],outside);
                }
                ReconstructBanks(inlet,columns,reach);
                // Resistant stone holds a headwall above the talus. Softer
                // material cuts back into extended fans. The sediment basin,
                // rock ribs and small fissures vary independently along the
                // shore. Sample in world space, never by column or camera.
                int bankKey=20000000;
                var basinFill=new Strata(map,ref bankKey,73600,10400);
                var buttress=new Strata(map,ref bankKey,31900,6300);
                var joint=new Strata(map,ref bankKey,12700,1900);
                RegradeLowlands(inlet,seam,map.Station,basinFill,buttress,joint);
                for(int j=0;j<rows-1;j++)
                for(int i=1;i<columns-1;i++)
                {
                    int k=j*columns+i,d=inlet[k];
                    if(d>=reach)continue;
                    int x=Left+i*Pitch-OriginX;
                    if(j>seam && Math.Abs(x)<ThirdHalf) continue;
                    if(d<=0)
                    {
                        samples[k]=coast-Math.Min(2500,-d*3/5);
                        continue;
                    }
                    int h=samples[k];
                    int y=Top+j*Pitch;
                    int edge=Math.Min(Math.Min(i,columns-1-i),Math.Min(j,rows-1-j))*Pitch;
                    int north=SouthY-y;
                    int sediment=basinFill.Sample(x,north),rib=buttress.Sample(x,north);
                    int crack=joint.Sample(x,north);
                    int relief=Math.Max(0,h-coast);
                    int tall=Landform.Ramp(relief,9800,35500);
                    int run=30500+Math.Min(21000,relief*9/20)+sediment*2/3-rib;
                    // Ease into the uncut divide before the distance field
                    // saturates, even where two alluvial fans overlap.
                    int fall=Math.Min(reach-2*Pitch,run);
                    // Only the open river mouth cuts through the outside shoulder.
                    // Pull the adjacent bank down into it without a rectangular
                    // ramp up to the former shelf elevation.
                    if(j<=seam && Math.Abs(x)<=mouth+reach)
                        edge=Math.Max(edge,reach-Math.Max(0,Math.Abs(x)-mouth));
                    int extent=Math.Max(Pitch*3,Math.Min(edge-Pitch,fall));
                    if(d>=extent)continue;
                    int shelf=Math.Min(extent/2,Math.Max(Pitch*2,7300+sediment/4-rib/3));
                    int wash=coast+Math.Min(d*3/10,1700)+Math.Min(2200,Math.Max(0,d-shelf)/4);
                    int open=Landform.Ramp(d,shelf/2,extent);
                    // Stagger the toe and crown of high rock. A shallow fan,
                    // a broken steep shoulder and a receding crest share one
                    // surface. The broad ribs follow the native relief. Local
                    // fracture offsets die out at both ends of the profile.
                    int toe=extent*41/100+rib/4;
                    int crest=extent*77/100+sediment/5;
                    int fan=Landform.Ramp(d,shelf/2,Math.Max(shelf,toe));
                    int retreat=Landform.Ramp(d,extent/2,extent);
                    int shift=Landform.Blend(0,crack+rib/3,Math.Min(open,4096-open)*2);
                    int face=Landform.Ramp(d+shift,Math.Max(shelf,toe),Math.Clamp(crest,shelf+Pitch,extent));
                    int grade=Landform.Blend(open,(fan*2+face*6+retreat*3)/11,tall);
                    int stream=Landform.Blend(wash,h,grade);
                    int land=Landform.Blend(coast,stream,Landform.Ramp(d,0,Pitch*2));
                    int gradeAtBank=Math.Min(h,land);
                    if(j>seam && Math.Abs(x)<ThirdHalf+reach && d>0)
                        gradeAtBank=Landform.Blend(gradeAtBank,h,Landform.Ramp((j-seam)*Pitch,0,6*Pitch));
                    samples[k]=gradeAtBank;
                }
            }


            // A broad drowned valley intersects the foot of the watershed.
            // Continue the same two-metre triangles out to the first offshore
            // break, keeping public bounds separate from the scenery skirt.
            private int[] south=Array.Empty<int>();

            // One resistant bed rises along one shore and sinks beneath
            // the opposite strand. Work outwards from the river in survey mm.
            // Positive distances are land. A second field describes exposed
            // bedrock, so a low gravel beach need not carry the cliff profile.
            private readonly struct SoundBank
            {
                private readonly bool high;
                private readonly int heel,point,end,retreat,span,run,rake,sill,cleft;
                private readonly int flooded,divide,apex,breach,block,head;
                private readonly int cut,throat,reach;
                internal SoundBank(RidgeMap map,int key,bool exposed)
                {
                    high=exposed;
                    int Station(int draw,int lo,int hi)=>
                        (int)((long)map.WatershedMargin*map.WildRange(key+draw,lo,hi)/10000);
                    // Fit two erodible arms to the local bedding. The back of
                    // one floods landward, the other carries a promontory past
                    // the chart corner. The gap at the tide is independent of
                    // the shoulder that supports the neighbouring island.
                    flooded=Station(10,high ? 1100 : 5800,high ? 2600 : 8400);
                    divide=Station(11,high ? 4900 : 1600,high ? 7700 : 3900);
                    apex=Station(12,high ? 8400 : 6400,high ? 9700 : 9100);
                    breach=map.WildRange(key+13,47000,162000);
                    block=map.WildRange(key+14,64000,238000);
                    head=map.WildRange(key+15,49000,133000);
                    // A flooded cross fault can separate an outer shoulder
                    // from the mainland without cutting into its side join.
                    cut=Station(16,high ? 8120 : 7510,high ? 9560 : 8970);
                    throat=map.WildRange(key+17,high ? 31000 : 63000,high ? 102000 : 173000);
                    reach=map.WildRange(key+18,high ? 49500 : 26600,high ? 111000 : 89400);
                    heel=Station(0,600,1900);
                    point=Station(1,high ? 2400 : 3200,high ? 3600 : 4400);
                    end=Station(2,high ? 5200 : 7000,high ? 6800 : 8500);
                    retreat=Station(3,high ? 7100 : 4100,high ? 8500 : 5700);
                    span=map.WildRange(key+4,high ? 139000 : 328000,high ? 283000 : 474000);
                    run=map.WildRange(key+5,high ? 92000 : 74300,high ? 125000 : 89600);
                    rake=map.WildRange(key+6,400,1600)*(map.WildRange(key+7,0,100)==0 ? -1 : 1);
                    sill=map.WildRange(key+8,38000,74000);
                    cleft=Station(9,high ? 3400 : 4700,high ? 5300 : 6300);
                }

                // Round a narrow joint without softening the whole cape.
                private static int Merge(int a,int b)
                {
                    const int radius=11700;
                    int overlap=Math.Max(0,radius-Math.Abs(a-b));
                    return Math.Max(a,b)+overlap*overlap/(4*radius);
                }
                internal int Distance(int radial,int depth,int fold,int cross,int ledge,int step,
                    int shard,int inland,out int exposure,out int rock)
                {
                    int u=radial+cross/2+ledge+step;
                    int v=depth-fold/4-cross/3-ledge/2-step*2/3-shard;
                    int joint=u+depth*rake/1000;
                    int back=u-depth*rake/1400+fold/3;
                    int bay=Landform.Lobe(back-flooded,breach,51000+step);
                    int ridge=Landform.Lobe(joint-divide,block,head);
                    int toe=Landform.Lobe(back-apex,block*2/3,head*3/4);
                    // Follow opposite flanks at either end of a scarp.
                    // Split the emergent end along a second, narrower fault.
                    int slit=Landform.Lobe(joint-divide-block/4,block/5,head*2/3);
                    // A narrow, drowned valley through the outer beds.
                    // Flaring, eroded sides enter an inclined headwall. The
                    // two ramps face different directions on either flank.
                    int opening=Landform.Blend(throat/2,throat,Landform.Ramp(depth,-reach,58000));
                    int channel=radial-cut+depth*rake/2300+cross/3+ledge/2+step;
                    int endwall=-depth-reach+fold/7-cross/5-ledge/2;
                    int fault=Merge(Math.Abs(channel)-opening,endwall);
                    // Retreat follows the rock inland. Keep the true wet
                    // toe inside the mesh by at least six survey cells and
                    // avoid flattening the back of every bay on one row.
                    // An inlet can run up to the head of the tide, but
                    // rises early over tilted ribs. Vary both the reach
                    // of the wall and its obliquity across the inner bay.
                    int wear=Landform.Ramp(fold/2+cross-ledge+step,-76000,79000);
                    int bed=Landform.Lobe(joint-divide,block,29000)
                        +Landform.Lobe(back-point,breach,17400);
                    int jointing=Landform.Blend(9*Pitch,28*Pitch,wear)+bed+
                        cross/5+ledge/3+step+shard;
                    int backwall=-depth-inland+Math.Clamp(jointing,6*Pitch,inland-12*Pitch);
                    int Bay(int bank)=>Merge(backwall,-Merge(-bank,-fault));
                    v+=bay+slit-ridge-toe;
                    int inner=Landform.Ramp(u,heel,point);
                    int outer=Landform.Ramp(u,point,end);
                    rock=Landform.Ramp(cross+step+fold/4,-14900,32700);
                    if(high)
                    {
                        // An oblique cliff runs down from the mainland into
                        // the offshore ridge. A cross fault cuts a narrow
                        // ravine through its face. A broader cut opens the
                        // bay beyond the descending end of the range.
                        int shelf=inner*(4096-outer)/4096;
                        int notch=Landform.Lobe(joint-cleft,57000+ledge,53000);
                        int hollow=Landform.Lobe(joint-retreat,span,79000);
                        int brow=Landform.Blend(-26000,run,inner)-Landform.Blend(0,run+2000,outer);
                        exposure=Landform.Blend(shelf,0,Landform.Ramp(notch,0,47000));
                        rock=Math.Max(exposure,rock);
                        return Bay(brow-v-hollow-notch+cross/4);
                    }

                    // The lee trough floods behind the bed. Follow the
                    // remnant along strike as it surfaces and breaks into
                    // skerries under the same folds as the mainland.
                    int mouth=Landform.Lobe(joint-retreat,span,run);
                    int strand=Landform.Blend(-9100,22000,outer)-v-mouth;
                    int axis=Landform.Blend(sill-39000,sill+42000,outer);
                    int core=Landform.Blend(-32000,24900,inner);
                    core=Landform.Blend(core,-53000,Landform.Ramp(u,end-97000,end+125000));
                    int gap=Landform.Lobe(joint-cleft,71000+ledge,46700);
                    int shoal=core+fold/5+cross/3-gap-Math.Abs(v+ridge/2-toe/3-axis);
                    int reef=Landform.Ramp(shoal-strand,-7000,26000);
                    rock=Landform.Blend(rock,740+rock/3,reef);
                    exposure=0;
                    return Bay(Merge(strand,shoal));
                }
            }
            internal void CarveSound(RidgeMap map,System.Collections.Generic.List<(int L,int T,int R,int B)> banks)
            {
                const int sea=RidgeCoast.Water;
                int inland=Math.Min(TidalReach,map.Bottom-drainageY-2*Pitch);
                int margin=map.LandMargin;
                int lithic=32100000;
                var faults=new Strata(map,ref lithic,274000,119000);
                var shelves=new Strata(map,ref lithic,113000,41600);
                var ledges=new Strata(map,ref lithic,47000,17600);
                var flutes=new Strata(map,ref lithic,17300,5500);
                var cracks=new Strata(map,ref lithic,7100,1550);
                // The far ridge at the mouth of ValleyTerrain.SouthernSound
                // changes hand with this public survey phase. Continue its
                // strike inland on the same bank, leaving the lee side low.
                bool highWest=((map.Dress(0)*31+map.Dress(1))&1)==0;
                var west=new SoundBank(map,32000400,highWest);
                var east=new SoundBank(map,32000500,!highWest);
                // Shear the erosion field on the same local bedding as the
                // inland rock. The offset keeps both flanks on the lattice.
                int strike=(int)(Rock.North*1000);
                int rows=samples.Length/columns;
                int apron=TidalSkirt/Pitch;
                south=new int[(apron+1)*columns];
                int start=rows-1-inland/Pitch;
                // Work landward. Every skirt sample then blends from the
                // uncut last row, including along the two tapering edges.
                for(int j=rows+apron-1;j>=start;j--)
                {
                    int depth=Top+j*Pitch-map.Bottom;
                    // Keep both vertices of the interpolated inland edge.
                    int belt=Landform.Ramp(depth,-inland+Guard,-inland+13*Pitch);
                    for(int i=0;i<columns;i++)
                    {
                        int x=Left+i*Pitch-OriginX;
                        int r=Math.Abs(x);
                        int index=Math.Min(rows-1,j)*columns+i;
                        int original=samples[index];
                        int value=original;
                        // The return beach and the southern sea share one
                        // boundary column. Keep its chord and the normal
                        // halo dry, including both ends of the half-pitch
                        // interpolation. Round the turn onto the open shelf.
                        int side=Math.Max(0,margin-r);
                        int turn=depth<=0 || side>=47000 ? side :
                            (int)Math.Sqrt((long)side*side+(long)depth*depth);
                        int lateral=Landform.Ramp(turn,3*Pitch+Guard,47000);
                        const int spine=2*ReliefShoe+Guard;
                        if(r>spine && lateral>0 && belt>0)
                        {
                            int profile=depth+TidalReach+map.WatershedMargin/6+(int)((long)x*strike/6000);
                            int folds=faults.Sample(x,profile+181000);
                            int cross=shelves.Sample(x,profile);
                            int shelf=ledges.Sample(x,profile);
                            int step=flutes.Sample(x,profile),shard=cracks.Sample(x,profile);
                            // Only the actual wake strip stays intact. Turn
                            // both banks into its natural alluvial fan.
                            int toe=Math.Max(spine+12*Pitch,124000+folds/4+cross/3+shelf/2-depth/6);
                            lateral=Math.Min(lateral,Landform.Ramp(r,spine,toe));
                            int sd=(x<0 ? west : east).Distance(r,depth,folds,cross,shelf,step,shard,inland,
                                out int exposure,out int inlandRock);
                            // Drowned sills soften into gravel bars. A joint
                            // on the harder headlands exposes a second step.
                            int shoulder=Landform.Ramp(sd,1600,39000+shelf/2);
                            int crest=Landform.Ramp(sd+step,15400,30100+cross/6);
                            int wave=Landform.Blend(0,shard+step/4,shoulder);
                            int rock=Landform.Blend(0,9900+cross/6,shoulder)+
                                Landform.Blend(0,11300+shelf/3+step/2,crest)+wave;
                            // Expose the stepped front of the thicker beds.
                            // Let it die back into the old divide on the
                            // landward slope and break at drowned saddles.
                            int wall=Landform.Ramp(sd+shard,4500,22500);
                            int thickness=Landform.Blend(0,17600+folds/12+shelf/3,exposure);
                            rock+=Landform.Blend(0,thickness,wall);
                            int sand=Landform.Blend(0,6600+cross/14+shelf/8,Landform.Ramp(sd,0,82000));
                            int beach=sea+Math.Clamp(sd,-47000,18600)/5+
                                Landform.Blend(sand,rock,inlandRock);
                            // Retain the relief of a dry spur as it descends
                            // to sea, rather than replacing the whole rim
                            // with a bench at the height of the beach.
                            int rise=Math.Min(Landform.Ramp(sd,25000,91000),
                                Landform.Ramp(-depth,0,75000));
                            value=Landform.Blend(original,beach,Math.Min(Math.Min(belt,lateral),4096-rise));
                        }
                        if(j<rows)samples[index]=value;
                        if(j>=rows-1)south[(j-rows+1)*columns+i]=value;
                    }
                }

                // Broad phase only. A cell enters the index when at least one
                // corner meets the tide. The queried triangle decides wetness.
                for(int j=start-1;j<rows-1;j++)
                {
                    int first=-1;
                    for(int i=0;i<columns;i++)
                    {
                        int k=j*columns+i;
                        if(i<columns-1 && (samples[k]<=sea || samples[k+1]<=sea ||
                            samples[k+columns]<=sea || samples[k+columns+1]<=sea))
                        {
                            if(first<0)first=i;
                            continue;
                        }
                        if(first<0)continue;
                        int y=Top+j*Pitch;
                        banks.Add((Left+first*Pitch,y,Left+i*Pitch,Math.Min(map.Bottom,y+Pitch)));
                        first=-1;
                    }
                }
            }
            internal int TerraceSample(int x,int y)
            {
                if(y<=Bottom-Guard || south.Length==0)return Sample(x,y);
                int u=Math.Clamp(x,Left+Guard,Right-Guard)-Left;
                if(y<Bottom)return Interpolate(samples,u,y-Top);
                return Interpolate(south,u,Math.Min(y-Bottom,TidalSkirt-Guard));
            }

            internal int Height(int col,int row)=>samples[row*columns+col];

            // Both banks split NW to SE. Integral barycentric numerators
            // keep ground samples deterministic through replay and transfer.
            internal int Sample(int x,int y)
            {
                int u=Math.Clamp(x,Left+Guard,Right-Guard)-Left;
                int v=Math.Clamp(y,Top+Guard,Bottom-Guard)-Top;
                return Interpolate(samples,u,v);
            }
            private int Interpolate(int[] samples,int u,int v)
            {
                int row=v/Pitch,col=u/Pitch;
                int i=row*columns+col;
                int a=u-col*Pitch,b=v-row*Pitch;
                int h=a>b ? (Pitch-a)*samples[i]+(a-b)*samples[i+1]+b*samples[i+columns+1] :
                    (Pitch-b)*samples[i]+(b-a)*samples[i+columns]+a*samples[i+columns+1];
                return (h+(h<0 ? -Pitch/2 : Pitch/2))/Pitch;
            }

            // Rotated plate corners and their intersections need sub-mm
            // coordinates. Round the final elevation just as on the wire.
            internal int Sample(double x,double y)
            {
                double u=Math.Clamp(x,Left+Guard,Right-Guard)-Left;
                double v=Math.Clamp(y,Top+Guard,Bottom-Guard)-Top;
                int row=(int)v/Pitch,col=(int)u/Pitch;
                int i=row*columns+col;
                double a=u-col*Pitch,b=v-row*Pitch;
                double h=a>b ? (Pitch-a)*samples[i]+(a-b)*samples[i+1]+b*samples[i+columns+1] :
                    (Pitch-b)*samples[i]+(b-a)*samples[i+columns]+a*samples[i+columns+1];
                return (int)((h+(h<0 ? -Pitch/2 : Pitch/2))/Pitch);
            }
        }

        private static class Landform
        {
            private const int One=4096;

            // Cubic easing and compact, oblique elliptical shoulders.
            // All products are bounded by 4,096 squared after normalising.
            internal static int Ramp(int value,int low,int high)
            {
                if(value<=low) return 0;
                if(value>=high) return One;
                int t=(int)((long)(value-low)*One/(high-low));
                return (int)((long)t*t*(3*One-2*t)/(One*One));
            }
            internal static int Blend(int a,int b,int t)=>(a*(One-t)+b*t+One/2)/One;

            internal static int Lobe(int displacement,int width,int depth)
            {
                if(Math.Abs(displacement)>=width) return 0;
                int u=displacement*One/width,w=One-u*u/One;
                return (int)((long)depth*w*w/(One*One));
            }
        }
    }
}
