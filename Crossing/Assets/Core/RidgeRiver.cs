#nullable enable
using System;
using System.Threading;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Wire millimetres. The southern inlet hands off to the relief grid at
        // this world Z. Each MainReach station is one occupied interval in
        // an X column. A meander can revisit one column several times.
        public const int DrainageStart=38000, MainReach=-1;
        public const int PondGroup=32;

        // Each tidal arm ends at its own rock sill. A half-width of zero
        // leaves dry ground at that end, even if the far basin is drowned.
        // Units are signed survey mm, offset from OriginX at the shelf
        // (north) and DrainageStart (south). Resolve once on the raw bed,
        // before either terrain carving or construction touches the grid.
        public int NorthOutletHalf=>ReliefSurface.NorthOutletHalf;
        public int SouthOutletHalf=>ReliefSurface.SouthOutletHalf;
        internal sealed partial class ReliefGrid
        {
            private const int SouthSillRadius=24000;
            internal int NorthOutletHalf { get; private set; }
            internal int SouthOutletHalf { get; private set; }

            private void OutletSections(RidgeMap map,Func<int,int,int> uncut)
            {
                // Cross the local fault in several sections. A cap that
                // spans the approach cannot be opened by one low sample.
                int Section(int toe,int sign,int width,int inlet,int low,int high)
                {
                    int crest=int.MinValue,westSill=int.MinValue,eastSill=int.MinValue;
                    for(int i=0;i<=4;i++)
                    {
                        int north=toe+sign*i*6*Pitch;
                        int floor=uncut(0,north);
                        int west=uncut(-width,north),east=uncut(width,north);
                        int shoulder=(Math.Min(west,east)*2+Math.Max(west,east))/3;
                        crest=Math.Max(crest,(floor*3+shoulder)/4);
                        westSill=Math.Max(westSill,(west*3+floor)/4);
                        eastSill=Math.Max(eastSill,(east*3+floor)/4);
                    }
                    // A projecting shoulder weathers from the lower flank.
                    // Include the local relief in the load the current must
                    // erode, without forcing an opening on a gentle slope.
                    int load=crest+Math.Max(0,crest-Math.Min(westSill,eastSill));
                    if(load>=inlet)return 0;
                    int strength=Landform.Ramp(load,0,inlet);
                    return Landform.Blend(high,low,strength)*Pitch;
                }
                NorthOutletHalf=Section(map.NorthEnd,-1,52000,14800,12,30);
                SouthOutletHalf=Section(map.Station+DrainageStart,1,SouthSillRadius,ShelfRise,3,8);
            }
        }
        public readonly struct InletReach
        {
            public readonly int X,Low,High,Group;
            internal InletReach(int x,int low,int high,int group) =>
                (X,Low,High,Group)=(x,low,high,group);
        }

        // Centre sampled northward in ReliefPitch steps. Interpolate the
        // actual course for water current and bank direction.
        private int[]? course;
        public int MainCourse(int y)
        {
            var line=Survey.course;
            if(line==null) return OriginX;
            int offset=(int)Math.Clamp((long)MainY-DrainageStart-y,0L,(long)(line.Length-1)*ReliefPitch);
            int i=offset/ReliefPitch;
            return i+1==line.Length ? line[i] :
                line[i]+(line[i+1]-line[i])*(offset%ReliefPitch)/ReliefPitch;
        }

        private InletReach[]? tributaries;
        private RidgeTileRanges? tidal;
        public ReadOnlySpan<InletReach> Tributaries=>Survey.tributaries;
        public ReadOnlySpan<(int L,int T,int R,int B)> TidalWalls=>
            Survey.tidal is { } index ? index.Boxes : default;
        public bool TributaryWet(int x,int y)=>Survey.tidal is { } index &&
            index.Contains(x,y) && InlandGrade(x,y)<=RidgeCoast.Water;
        public bool TidalBank(int x,int y,int halfX=0,int halfY=0)=>
            Survey.tidal is { } index && index.Intersects((x-halfX,y-halfY,x+halfX,y+halfY));

        // Survey in millimetres. A face is steep when either actual terrain
        // triangle exceeds 65 percent rise over horizontal run. Coalesce
        // adjacent cells only within one row, preserving gullies and ramps.
        public const int CliffRise=ReliefPitch*65/100;
        private RidgeTileRanges? cliffs;
        public ReadOnlySpan<(int L,int T,int R,int B)> CliffWalls=>
            Survey.cliffs is { } index ? index.Boxes : default;
        public bool CliffBank(int x,int y,int halfX=0,int halfY=0)=>
            Survey.cliffs is { } index && index.Intersects((x-halfX,y-halfY,x+halfX,y+halfY));

        private void SurveyCliffs()
        {
            var grid=ReliefSurface;
            var walls=new List<(int L,int T,int R,int B)>();
            const int step=ReliefPitch;
            static bool Face(int x,int y)=>(long)x*x+(long)y*y>(long)CliffRise*CliffRise;
            int columns=(grid.Right-grid.Left)/step;
            for(int y=grid.Top,j=0;y<grid.Bottom;y+=step,j++)
            {
                int start=-1;
                for(int i=0;i<=columns;i++)
                {
                    if(i<columns)
                    {
                        int a=grid.Height(i,j),b=grid.Height(i+1,j);
                        int c=grid.Height(i,j+1),d=grid.Height(i+1,j+1);
                        if(Face(b-a,d-b) || Face(c-a,d-c))
                        {
                            if(start<0)start=i;
                            continue;
                        }
                    }
                    if(start<0)continue;
                    int l=grid.Left+start*step,r=grid.Left+i*step;
                    walls.Add((l,y,r,y+step));
                    start=-1;
                }
            }
            cliffs=new RidgeTileRanges(OriginX-Margin,Top,OriginX+Margin,Bottom,walls.ToArray());
        }

        // Fit channels to the uncut relief, then index only the finished
        // banks and cliffs. No access corridors enter the drainage survey.
        private void SurveyTides()
        {
            const int pitch=ReliefPitch, shoulder=2*pitch;
            var water=new List<InletReach>();
            var banks=new List<(int L,int T,int R,int B)>();
            int Ease(int a,int b,int n,int length)
            {
                if(n<=0) return a;
                if(n>=length) return b;
                long p=1024L*n/length;
                return a+(int)((b-a)*p*p*(3072-2*p)/(1024L*1024*1024));
            }

            // Intervals are projected onto the same two-metre columns as
            // the relief mesh.
            bool Free(int x,int y,int half)
            {
                const int dx=shoulder+pitch/2;
                int dy=half+dx;
                // Reject the whole section before any terrain or motion data
                // are committed. A clear tile beyond the playable relief
                // grid cannot carry a shore (especially a tilted pool).
                // The southern sound builds its own bed beyond the
                // drainage handoff. A pool crossing it would be recorded
                // as water even where a later headland replaces it.
                return y-dy>=ShelfTop+ReliefCollar && y+dy<=MainY-DrainageStart-ReliefCollar &&
                    Math.Abs(x-OriginX)+dx<=WatershedMargin-ReliefCollar;
            }
            static int Mid(InletReach p)=>(p.Low+p.High)/2;
            static int Width(InletReach p)=>(p.High-p.Low)/2;
            int Drift(int s,int period,int range,int key)
            {
                int n=s/period;
                return Ease(n==0 ? 0 : WildRange(key+n,-range,range),
                    WildRange(key+n+1,-range,range),s%period,period);
            }
            // Grade out the last section at each headwater.
            static void Head(List<InletReach> path)
            {
                for(int i=path.Count-1,k=0;i>0 && k<16;i--,k++)
                {
                    var p=path[i];
                    int w=Math.Min(Width(p),pitch+k*770),y=Mid(p);
                    // At a steeply turning spring the next section can
                    // travel farther laterally than the taper is wide.
                    // Retain the shared strip inside both original banks.
                    int low=y-w,high=y+w;
                    void Meet(InletReach other)
                    {
                        int a=Math.Max(p.Low,other.Low),b=Math.Min(p.High,other.High);
                        if(a>b)return;
                        int middle=(a+b)/2;
                        low=Math.Min(low,Math.Max(a,middle-pitch/2));
                        high=Math.Max(high,Math.Min(b,middle+pitch/2));
                    }
                    Meet(path[i-1]);
                    if(i+1<path.Count) Meet(path[i+1]);
                    path[i]=new InletReach(p.X,low,high,p.Group);
                }
            }
            // Fit the swept pond contour inside the available survey.
            bool Append(List<InletReach> path,int x,int y,int half,int root)
            {
                if(!Free(x,y,half)) return false;
                if(path.Count!=0)
                {
                    var p=path[path.Count-1];
                    int low=Math.Min(p.Low,y-half), high=Math.Max(p.High,y+half);
                    if(!Free(x,(low+high)/2,(high-low+1)/2)) return false;
                }
                path.Add(new InletReach(x,y-half,y+half,root));
                return true;
            }

            var run=new List<InletReach>();
            var best=new List<InletReach>();
            // Compass directions and bends vary independently between
            // watersheds. Keep only the two physical mouth joins fixed.
            int bottom=Station+DrainageStart+9*pitch;
            int top=NorthEnd-6*pitch;
            int delta=WildIndex(649951,2);
            int width=top-bottom;
            int room=WatershedMargin-7*pitch;

            // A minimum-cut route is a drainage corridor. The active bed
            // swings around alternating point bars *inside* that corridor.
            // Lay out bends by distance along the thalweg, not by column.
            // Diagonal reaches therefore migrate as much as axial ones. At
            // each bend preferentially scour soft ground, shortening the
            // excursion against a hard spur. Never move a receiving tie.
            void MigrateMain(int[] bed,int key,int first)
            {
                int end=bed.Length-1;
                if(end<12)return;
                int[] chain=new int[end+1];
                for(int i=1;i<=end;i++)
                {
                    long change=bed[i]-bed[i-1];
                    chain[i]=chain[i-1]+(int)Math.Sqrt(change*change+(long)pitch*pitch);
                }
                int totalRun=chain[end];
                const int reachMin=131000;
                const int reachMax=241000;
                int firstBend=WildRange(key,reachMin*2/3,reachMin*6/5);
                int start=0,prev=0,crest=firstBend;
                int direction=BankSign(WildIndex(key+1,2));
                int index=1;
                int low=OriginX-room/2;
                int high=OriginX+room/2;
                int Surface(int where,int cross)=>ReliefSurface.Sample(cross,where);
                for(int turn=0;index<=end;turn++)
                {
                    int band=key+10+turn*6;
                    if(totalRun-crest<reachMin/2)crest=totalRun;
                    int next=crest+WildRange(band,reachMin,reachMax);
                    int apex=index;
                    while(apex<end && chain[apex]<crest)apex++;
                    int here=first-apex*pitch;
                    int baseLevel=bed[apex];
                    int span=Math.Min(crest-start,next-crest);
                    int lift=(int)((long)span*WildRange(band+1,2100,4400)/10000);
                    int outside=Math.Clamp(baseLevel+direction*lift,low,high);
                    int inside=Math.Clamp(baseLevel-direction*lift,low,high);
                    int wall=Surface(here,outside);
                    int difference=wall-Surface(here,inside);
                    // A resistant bluff can hold successive bends on the
                    // same bank. Broad flats permit a deeper sweep.
                    if(difference>18500 || turn==0 && difference>3500)
                    {
                        direction=-direction;
                        outside=inside;
                        wall-=difference;
                    }
                    int hard=Math.Clamp(wall-Surface(here,baseLevel),0,51000);
                    int move=crest==totalRun ? 0 : (int)((long)(outside-baseLevel)*(82000-hard)/82000);
                    int cut=WildRange(band+2,3400,6600);
                    // Shift the turning point without breaking the derivative at mid-reach.
                    while(index<=end && chain[index]<=crest)
                    {
                        int at=chain[index];
                        int ratio=(int)(10000L*(at-start)/(crest-start));
                        int drift=(int)(4L*(cut-5000)*ratio*(10000-ratio)/100000000);
                        int shift=Ease(prev,move,ratio+drift,10000);
                        // Feather at a catchment boundary. A hard clamp
                        // here inscribes horizontal water on the divide.
                        int free=shift<0 ? bed[index]-low : high-bed[index];
                        if(free>0)bed[index]+=(int)((long)shift*free/(free+Math.Abs(shift)));
                        index++;
                    }
                    start=crest;crest=next;prev=move;direction=-direction;
                }
            }

            // Incised floodplain bends grow against one exposed point on
            // the divide. A sharp turn can gain an oxbow shoulder, while
            // an over-steepened straight run opens out under a softer rim.
            // Use unequal shoulders along the valley and choose the flank
            // separately at every spur. Keep both receiving ties exact.
            void Scour(int[] bed,int x0,int sign,int key,bool small)
            {
                int end=bed.Length-1;
                if(end<20)return;
                int[] arc=new int[end+1];
                for(int i=1;i<=end;i++)
                {
                    int rise=bed[i]-bed[i-1];
                    arc[i]=arc[i-1]+(int)Math.Sqrt((long)rise*rise+(long)pitch*pitch);
                }
                int toe=0;
                for(int at=0;at<end-8;at++)
                {
                    int id=key+at*8;
                    int remaining=arc[end]-arc[toe];
                    int length=WildRange(id,small ? 84000 : 169000,small ? 175000 : 343000);
                    if(remaining<length+(small ? 61000 : 119000))length=remaining;
                    int stop=toe+1;
                    while(stop<end && arc[stop]-arc[toe]<length)stop++;
                    int gap=(stop-toe)*pitch;
                    if(gap<24000) break;
                    int peak=toe+(stop-toe)*WildRange(id+1,3400,6200)/10000;
                    int offset=peak-toe;
                    int x=x0+sign*peak*pitch, y=bed[peak];
                    int rise=bed[stop]-bed[toe];
                    int excursion=y-bed[toe]-(int)((long)rise*offset/(stop-toe));
                    int skew=Math.Min(36000,Math.Abs(rise)/6);
                    int span=Math.Min(gap*2/5,(int)((long)length*WildRange(id+2,1300,3400)/10000)+skew);
                    int Price(int side)
                    {
                        int sample=y+side*span;
                        int valley=ReliefSurface.Sample(x,sample);
                        int edge=Math.Min(sample-(SouthY-top),SouthY-bottom-sample);
                        int curvature=side*excursion;
                        return valley-2*curvature+Math.Max(0,36000-edge)*3;
                    }
                    int flank=Price(1)+WildRange(id+3,-19000,19000)<Price(-1) ? 1 : -1;
                    int lift=span-Math.Min(span*3/4,Math.Abs(excursion));
                    int terrace=flank>0 ? SouthY-bottom-y : y-(SouthY-top);
                    lift=Math.Max(0,Math.Min(lift,terrace*2/3));
                    for(int i=toe+1;i<stop;i++)
                    {
                        int width=i<peak ? offset : stop-peak;
                        int move=Landform.Lobe(i-peak,width,lift);
                        int free=flank>0 ? SouthY-bottom-bed[i] : bed[i]-(SouthY-top);
                        if(free>0)bed[i]+=flank*(int)((long)move*free/(free+move));
                    }
                    toe=stop;
                    if(stop==end)break;
                }
                // On a steep valley the discrete headings of the cut can
                // hold for hundreds of metres. Where the entire centreline
                // still sits within a narrow chord, erode the softer flank.
                // Measure sagitta perpendicular to the chord in survey units
                // so the wash also works on nearly transverse streams.
                int a=0;
                for(int lens=0;a<end-8;lens++)
                {
                    int id=key+220+4*lens;
                    int span=WildRange(id,116000,163000);
                    int b=a+1;
                    while(b<end && arc[b]-arc[a]<span)b++;
                    if(arc[b]-arc[a]<98000)break;
                    int gap=(b-a)*pitch,rise=bed[b]-bed[a];
                    long chord=(long)Math.Sqrt((long)gap*gap+(long)rise*rise);
                    long turn=0;
                    for(int j=a+1;j<b;j++)
                    {
                        long cross=(long)(bed[j]-bed[a])*gap-(long)(j-a)*pitch*rise;
                        if(Math.Abs(cross)>Math.Abs(turn))turn=cross;
                    }
                    if(Math.Abs(turn)>chord*8200)
                    {
                        a+=Math.Max(1,(b-a)/4);
                        continue;
                    }
                    int c=(a+b)/2;
                    int x=x0+sign*c*pitch,y=bed[c];
                    int move=Math.Min(gap*2/3,(int)(chord*WildRange(id+1,16700,32600)/gap));
                    int exposed=ReliefSurface.Sample(x,y-move)-ReliefSurface.Sample(x,y+move);
                    int side=exposed+turn/chord*3+WildRange(id+2,-8100,8100)>0 ? 1 : -1;
                    for(int j=a+1;j<b;j++)
                    {
                        int near=side>0 ? SouthY-bottom-bed[j] : bed[j]-(SouthY-top);
                        int stride=Landform.Lobe(j-c,j<c ? c-a : b-c,move);
                        if(near>0)bed[j]+=side*(int)((long)stride*near/(near+stride));
                    }
                    a=b;
                }
            }

            // Pick an erodible valley through the already formed mountains.
            // Cost to cross a section depends on the overburden under the
            // entire river bed, its difference from the proposed watershed
            // and the change in bearing. Solve on a strip with a finite
            // number of headings, then fit the two banks independently.
            void Drain(List<InletReach> channel,int edge,int spread,bool axial=false,
                List<InletReach>?[]? rivers=null)
            {
                if(channel.Count<5)return;
                const int step=pitch/2, slopes=3, modes=2*slopes+1;
                const long inf=long.MaxValue/4;
                // Transpose the grid to trace the trunk from south to north.
                int origin=Mid(channel[0]);
                int low=axial ? OriginX-WatershedMargin/3 : SouthY-top;
                int high=axial ? OriginX+WatershedMargin/3 : SouthY-bottom;
                var land=ReliefSurface;
                int Altitude(int station,int axis) => axial ?
                    land.Sample(axis,station) : land.Sample(station,axis);
                int count=1+(high-low)/step;
                int states=count*modes;
                var price=new long[states];
                var next=new long[states];
                var link=new sbyte[channel.Count*states];
                Array.Fill(price,inf);
                int start=Math.Clamp((origin-low+step/2)/step,0,count-1);
                for(int h=0;h<modes;h++)price[start*modes+h]=0;
                int at=0;
                for(int i=1;i<channel.Count;i++)
                {
                    Array.Fill(next,inf);
                    var station=channel[i];
                    int c=Mid(station), w=Width(station);
                    var adjacent=rivers?[Column(station.X)];
                    // A new reach can share its receiving swale. Beyond
                    // that junction, prefer a separate catchment instead
                    // of tracing the first channel at a constant offset.
                    int divide=Landform.Blend(0,158000,
                        Landform.Ramp(i*pitch,24000,132000));
                    int gap=Math.Min(spread,Math.Max(6000,i*3500));
                    int a=Math.Max(w/step,(c-gap-low)/step);
                    int b=Math.Min(count-1-w/step,(c+gap-low+step-1)/step);
                    long bestPrice=inf;
                    for(int index=a;index<=b;index++)
                    {
                        int y=low+index*step;
                        int g=Altitude(station.X,y);
                        int abut=Altitude(station.X,y+w)+Altitude(station.X,y-w);
                        int cut=Math.Max(0,2*g+abut-4*RidgeCoast.Water);
                        int bend=(Mid(station)-Mid(channel[i-1]));
                        long bias=5L*(y-c)*(y-c)/Math.Max(1,gap);
                        long excavation=cut/3+Math.Max(0,cut-115000);
                        // Prefer a hollow when the two shoulders are higher.
                        long cost=bias+excavation+2*Math.Max(0,2*g-abut);
                        if(adjacent!=null && divide>0)
                        {
                            int space=divide;
                            foreach(var prior in adjacent)
                                space=Math.Min(space,Math.Max(prior.Low-y,y-prior.High)-w);
                            int loss=divide-Math.Max(0,space);
                            cost+=(long)loss*loss/divide;
                        }
                        for(int h=-slopes;h<=slopes;h++)
                        {
                            int prior=index-h;
                            if(prior<0 || prior>=count)continue;
                            int key=index*modes+h+slopes;
                            long bendCost=(long)(step*h-bend)*(step*h-bend)/480;
                            for(int j=-slopes;j<=slopes;j++)
                            {
                                long q=price[prior*modes+j+slopes]+cost+bendCost+5300L*(h-j)*(h-j);
                                if(q>=next[key]) continue;
                                next[key]=q;
                                link[i*states+key]=(sbyte)j;
                                if(q<bestPrice) { bestPrice=q;at=key; }
                            }
                        }
                    }
                    if(bestPrice==inf) return;
                    (price,next)=(next,price);
                }
                var centre=new int[channel.Count];
                for(int i=channel.Count-1;i>0;i--)
                {
                    int section=at/modes, h=at%modes-slopes;
                    centre[i]=low+section*step;
                    at=(section-h)*modes+slopes+link[i*states+at];
                }
                centre[0]=origin;
                // Drain finds the low corridor on a discrete slope lattice. Fit
                // the bed over its hydraulic width, so long constant-slope
                // reaches round their bends before the banks are cut. Reflect
                // around the ends to keep each confluence where it was found.
                int last=centre.Length-1;
                int radius=Math.Min(last/2,axial ? 14 : 10);
                var work=new int[centre.Length];
                int Extended(int i)=>i<0 ? 2*centre[0]-centre[-i] :
                    i>last ? 2*centre[last]-centre[2*last-i] : centre[i];
                for(int pass=0;pass<3;pass++)
                {
                    int r=pass==2 ? Math.Max(1,radius/3) : radius;
                    long sum=0;
                    for(int j=-r;j<=r;j++)sum+=Extended(j);
                    for(int i=0;i<=last;i++)
                    {
                        work[i]=(int)(sum/(2*r+1));
                        if(i<last)sum+=Extended(i+r+1)-Extended(i-r);
                    }
                    (centre,work)=(work,centre);
                }
                // Narrow chutes, riffles and outer pools share the same
                // valley. A local counter-bend and weathered toe break up
                // parallel shoulders without moving either physical tie.
                // Key by catchment. Losing a minor upstream branch must
                // never reroll any of the other valleys.
                int phase=axial ? 28000000 : 28000000+edge;
                int wave=axial ? 47700 : WildRange(phase+2700,41600,99000);
                int peak=axial ? 8300 : 5900;
                for(int i=1;i<last;i++)
                {
                    int here=i*pitch;
                    int end=Math.Min(i,last-i)*pitch;
                    int u=here+Drift(here,121000,18600,phase);
                    int offset=Drift(u,wave,peak,phase+256)+Drift(here,17100,1450,phase+512);
                    centre[i]+=Ease(0,offset,end,wave);
                }
                if(!axial)Scour(centre,channel[0].X,Math.Sign(channel[last].X-channel[0].X),phase+2048,false);
                int shift=0;
                for(int i=0;i<centre.Length;i++)
                {
                    var station=channel[i];
                    int n=centre[i], half=Width(station);
                    int s=pitch*i;
                    int stone=Altitude(station.X,n);
                    int shoulder=Altitude(station.X,n-half)-Altitude(station.X,n+half);
                    int chord=axial ? 15 : 10;
                    int bend=2*n-centre[Math.Max(0,i-chord)]-centre[Math.Min(last,i+chord)];
                    int swell=Drift(s,axial ? 72400 : 47300,axial ? 6500 : 2900,phase+768);
                    int toe=Drift(s,13700,1400,phase+1024);
                    int width=Math.Max(axial ? 2*pitch : pitch+pitch/2,half+Math.Clamp((6200-stone)/6,-half/4,2600)
                        +Drift(s,17700,1400,edge)+Math.Clamp(swell,-half/3,half/2));
                    int slide=Math.Clamp(shoulder/11+bend/4,-width/3,width/3);
                    shift=i==0 ? 0 : Math.Clamp(slide,shift-450,shift+450);
                    int bar=Math.Clamp(bend/5+toe,-width/3,width/3);
                    int wide=width+Math.Abs(bar)/2;
                    if(!axial)
                    {
                        int grade=Math.Abs(centre[Math.Min(last,i+4)]-centre[Math.Max(0,i-4)]);
                        int normal=(int)Math.Sqrt(64L*pitch*pitch+(long)grade*grade);
                        wide+=Math.Min(width,(int)((long)width*(normal-8*pitch)/(8*pitch)));
                    }
                    int centreAt=Math.Clamp(n+shift+bar,low+wide,high-wide);
                    channel[i]=new InletReach(station.X,centreAt-wide,centreAt+wide,station.Group);
                }
            }


            // The trunk migrates between alternating rock shoulders. Fit
            // the thalweg to the actual relief, then widen the outside
            // turns, leave gravel bars and open broad backwaters.
            int entry=MainY-DrainageStart;
            int distance=(entry-ShelfTop+pitch-1)/pitch*pitch;
            // Sample the uncut valley on the scale of a stand of trees.
            // An open low basin permits a wandering floodplain. Across an
            // exposed rib the bed follows the joint and narrows sharply.
            int Softness(int x,int y)
            {
                const int reach=56000;
                int level=ReliefSurface.Sample(x,y);
                int west=ReliefSurface.Sample(x-reach,y),east=ReliefSurface.Sample(x+reach,y);
                int north=ReliefSurface.Sample(x,y-reach),south=ReliefSurface.Sample(x,y+reach);
                int rise=Math.Max(Math.Abs(west-east),Math.Abs(north-south));
                int relief=Math.Max(Math.Max(west,east),Math.Max(north,south))-level;
                int resistance=level-RidgeCoast.Water+(Math.Max(0,relief)+rise)/2;
                return 4096-Landform.Ramp(resistance,7200,42900);
            }

            // Seek a sequence of real saddles. Unequal spacings and a
            // lateral drift carry the thalweg along one side of the basin.
            // Crossing a spur costs more than following the next joint.
            // Runoff and the amount of mobile rock govern the whole
            // reach. A steep, confined watershed need not carry the
            // extra channels or tidal lakes of a low sedimentary basin.
            int yielding=0;
            for(int section=1;section<=9;section++)
            {
                int north=Station+DrainageStart+distance*section/10;
                yielding+=Softness(OriginX+ReliefSurface.ValleyEast(north),SouthY-north);
            }
            int supply=(yielding/9+2*WildRange(742902,0,4000))/3;
            int sediment=(yielding/9+2*WildRange(742903,0,4000))/3;
            int bends=3+WildIndex(742900,5);
            var knot=new int[bends+2];
            var bow=new int[knot.Length];
            var give=new int[knot.Length];
            knot[bends+1]=distance;
            const int approach=112000,between=84000;
            int extra=distance-2*approach-(bends-1)*between;
            int total=0,share=0;
            for(int i=1;i<=bends+1;i++) total+=WildRange(743000+i,400,3300);
            int broad=1+WildIndex(742901,bends);
            // Let drainage inherit the catchment. A low saddle can bend
            // the stream twice in one direction. Neither bank has a
            // predetermined alternating sequence of defended turns.
            int divide=WildRange(743063,distance/4,distance*3/4);
            int bank=BankSign(delta);
            int basinDrift=WildRange(743065,52000,117000);
            give[0]=Softness(OriginX,entry);
            give[bends+1]=Softness(OriginX,ShelfTop);
            for(int i=1;i<=bends;i++)
            {
                share+=WildRange(743000+i,400,3300);
                int t=knot[i]=approach+(i-1)*between+(int)((long)extra*share/total);
                int shift=bank*(Landform.Lobe(t-divide+distance/5,distance/3,basinDrift)-
                    Landform.Lobe(t-divide-distance/5,distance/4,basinDrift*2/3));
                int excursion=i==broad ? WildRange(743020+i,162000,222000) :
                    WildRange(743020+i,65000,159000);
                int floor=ReliefSurface.ValleyEast(Station+DrainageStart+t);
                int handed=BankSign(WildIndex(743100+i,2));
                int preferred=floor+shift/2+handed*excursion*3/4;
                long bestCut=long.MaxValue;
                for(int trial=-3;trial<=3;trial++)
                {
                    int offset=Math.Clamp(preferred+trial*29000,-room/4,room/4);
                    long price=4700L*trial*trial;
                    for(int j=1;j<=4;j++)
                    {
                        int x=OriginX+bow[i-1]+(offset-bow[i-1])*j/4;
                        int y=entry-knot[i-1]-(t-knot[i-1])*j/4;
                        price+=Math.Max(0,ReliefSurface.Sample(x,y)-RidgeCoast.Water);
                    }
                    if(price>=bestCut)continue;
                    bestCut=price;bow[i]=offset;
                }
                give[i]=Softness(OriginX+bow[i],entry-t);
            }

            var axis=new List<InletReach>();
            var guide=new int[1+distance/pitch];
            var alluvium=new int[guide.Length];
            int reach=0,priorX=0;
            for(int t=0;t<=distance;t+=pitch)
            {
                while(t>knot[reach+1])reach++;
                int along=t-knot[reach];
                int interval=knot[reach+1]-knot[reach];
                int soft=Ease(give[reach],give[reach+1],along,interval);
                int straight=bow[reach]+(int)((long)(bow[reach+1]-bow[reach])*along/interval);
                int curve=Ease(bow[reach],bow[reach+1],along,interval);
                int x=straight+(curve-straight)*Landform.Blend(8,82,soft)/100;
                int drift=Drift(t,71100,12500,34000300)+Drift(t,35100,4700,34000400);
                x+=Ease(0,drift,Math.Min(t,distance-t),70000);
                guide[t/pitch]=OriginX+x;
                alluvium[t/pitch]=(soft+Softness(OriginX+x,entry-t))/2;
                // A constant step limit leaves a ruler line wherever the
                // preferred valley moves faster than the drainage solver.
                // Follow variable beds and slow the swing above the exit.
                int pace=2320+Drift(t,113000,550,748010)+Drift(t,43000,210,748090);
                int travel=Math.Min(Math.Min(2990,pace),3*(distance-t)/2);
                x=Math.Clamp(x,priorX-travel,priorX+travel);
                int spread=16200+Drift(t,123000,5800,743300)+Drift(t,21700,1800,743400);
                int near=t-knot[reach]<knot[reach+1]-t ? reach : reach+1;
                int turn=Math.Abs(t-knot[near]-WildRange(743030+near,-16000,16000));
                spread+=Ease(WildRange(743040+near,3500,18200),0,turn,WildRange(743050+near,23000,63000));
                axis.Add(new InletReach(entry-t,OriginX+x-spread,OriginX+x+spread,MainReach));
                priorX=x;
            }
            Drain(axis,743600,68000,true);
            // Round the physical axis over an alluvial bend rather than
            // allowing the limits of the grade solver to print straight
            // diagonal cuts. End stations keep their chart positions.
            var bendsAt=new int[axis.Count];
            for(int i=0;i<axis.Count;i++)
            {
                int radius=Math.Min(Math.Min(i,axis.Count-1-i),31+Drift(pitch*i,133000,900,743754)/100);
                long weight=0,mean=0;
                for(int j=-radius;j<=radius;j++)
                {
                    int factor=1+radius*radius-j*j;
                    mean+=(long)Mid(axis[i+j])*factor;
                    weight+=factor;
                }
                int along=i*pitch;
                int turn=along+Drift(along,119000,18900,744200);
                bendsAt[i]=(int)(mean/weight)+Drift(turn,78200,22400,743800)
                    +Drift(along,38900,6100,744300);
            }
            MigrateMain(bendsAt,30100000,entry);
            for(int i=0;i<bendsAt.Length;i++)
            {
                int erosion=Landform.Blend(19,45,alluvium[i]);
                bendsAt[i]=guide[i]+(bendsAt[i]-guide[i])*erosion/100;
            }
            var line=new int[axis.Count];
            var halfSpan=new int[axis.Count];
            // Opposing bends do not carry equally wide, parallel banks.
            // Migration lags curvature. Deposit on the low point-bar side,
            // favour the downhill wall for backwaters, then weather each lip.
            var migration=new int[bendsAt.Length];
            for(int j=0;j<migration.Length;j++)
            {
                int chord=Math.Min(34,Math.Min(j,migration.Length-1-j));
                int arc=2*bendsAt[j]-bendsAt[j-chord]-bendsAt[j+chord];
                int bias=Drift(j*pitch,163000,19900,748200);
                migration[j]=Math.Clamp(arc/3,-27000,27000)+bias;
            }
            for(int i=0;i<line.Length;i++)
            {
                int t=pitch*i;
                int join=Math.Min(t,distance-t);
                line[i]=Ease(OriginX,bendsAt[i],join,t<distance/2 ? 34000 : 76000);
                int before=bendsAt[Math.Max(0,i-2)],after=bendsAt[Math.Min(line.Length-1,i+2)];
                int chord=4*pitch;
                int normal=(int)Math.Sqrt((long)chord*chord+(long)(after-before)*(after-before));
                // Keep the cross section normal to the main current. A
                // widening bar and a point scour follow different banks.
                int scour=Drift(t,62000,6800,744400)+Drift(t,23100,1900,744500);
                int attack=migration[Math.Max(0,i-8)];
                int point=migration[Math.Min(line.Length-1,i+10)];
                int wave=t+Drift(t,102000,23200,748400);
                int left=Drift(wave,41600,6900,748500)+Drift(t,14300,1750,748600);
                int right=Drift(wave,62400,7800,748800)+Drift(t,18600,2100,748900);
                // A reach through a low saddle makes a long oxbow. The next
                // choked section follows the bed with a much tighter throat.
                int lobe=Drift(wave,109000,21500,749100);
                int pool=Math.Max(0,lobe+Math.Abs(attack)/2-6200);
                // Transfer the shoal across a reversing current over
                // its actual breadth instead of jumping banks in one row.
                int skew=Landform.Blend(-pool/2,pool/2,Landform.Ramp(attack,-11800,11800));
                int drift=(attack+point)/3+(right-left)/2+skew;
                int migrationRate=Landform.Blend(26,69,alluvium[i]);
                line[i]+=Ease(0,(scour+drift)*migrationRate/100,join,92000);
                int radius=(int)((long)Width(axis[i])*normal/chord)+scour/2;
                int widthHere=radius+(left+right)/2+pool/2;
                // Alluvial flats spread slowly across the shoal rather
                // than running along the same clipped bank for every turn.
                int over=Math.Max(0,widthHere-31800);
                int shelf=Math.Min(widthHere,31800)+(int)(36500L*over/(36500+over));
                // Flare toward each receiving estuary. Behind a closed
                // sill the potential bed stops short of the boundary.
                int upper=distance-t;
                int breadth=Ease(NorthOutletHalf==0 ? 0 : NorthOutletHalf+pitch/4,Math.Max(shelf,10900),upper,WildRange(743819,58000,153000));
                halfSpan[i]=Ease(SouthOutletHalf==0 ? 0 : SouthOutletHalf+pitch/4,breadth,t,44000);
            }
            // Tidal water backed up behind the bedrock sill. Fit a drowned
            // valley to the lower flank of the last bend. The opposite wall
            // can carry a rocky spur through the floodplain. The short joint
            // at the sea and the wake at the first crossing stay continuous.
            int tidalEase=Softness(line[line.Length-1-136000/pitch],ShelfTop+136000);
            int floodWidth=Landform.Blend(24600,122000,(tidalEase+supply)/2)+WildRange(745310,-9500,16000);
            int mouthLength=Landform.Blend(126000,326000,(tidalEase+supply)/2)+WildRange(745311,-17100,43000);
            int sillRun=Math.Min(WildRange(745312,88000,146000),mouthLength*4/9);
            int basinSide=0;
            long lowestRim=long.MaxValue;
            for(int side=-1;side<=1;side+=2)
            {
                long burden=0;
                for(int s=25000;s<mouthLength-23000;s+=14000)
                {
                    int row=(distance-s)/pitch;
                    int reachX=line[row]+side*halfSpan[row], y=entry-row*pitch;
                    for(int d=14000;d<=floodWidth;d+=19000)
                        burden+=Math.Max(0,ReliefSurface.Sample(reachX+side*d,y)-RidgeCoast.Water);
                }
                if(burden<lowestRim){lowestRim=burden;basinSide=side;}
            }
            int barStation=WildRange(745313,mouthLength/3,mouthLength*2/3);
            int slab=WildRange(745314,26000,49000);
            int spur=WildRange(745315,30000,49000);
            for(int row=line.Length-2;row>=0;row--)
            {
                int r=distance-row*pitch;
                if(r>=mouthLength) break;
                int bend=Drift(r,72000,16800,745320)+Drift(r,25500,6100,745340);
                // Taper over the submerged shelf, then bite into one wall
                // and leave a sheltered alcove in its lee. Both banks retain
                // the surveyed main channel even where the shoulder emerges.
                int flood=Landform.Blend(0,Landform.Ramp(r,pitch,sillRun),
                    4096-Landform.Ramp(r,mouthLength/3,mouthLength));
                int platform=Landform.Lobe(r-barStation,slab,spur);
                int inlet=Landform.Lobe(r-barStation-slab,slab+12500,25700);
                int eroded=Landform.Blend(0,floodWidth+bend-platform+inlet,flood);
                int lee=Landform.Blend(0,Math.Max(1700,floodWidth/6-bend/2+platform/2),flood);
                eroded=Math.Max(0,eroded);
                lee=Math.Min(lee,floodWidth/3);
                line[row]+=basinSide*((eroded-lee)/2);
                halfSpan[row]+=(eroded+lee)/2;
            }

            // Cross the folded alluvium obliquely. Move each
            // station in two axes, carry its width with it, then sample
            // back onto the survey rows. Keep a forward derivative so
            // the same wet centreline can drive currents at every row.
            void Warp()
            {
                var original=(int[])line.Clone();
                var opening=(int[])halfSpan.Clone();
                int last=line.Length-1,prior=line[0],widthBefore=halfSpan[0],station=0;
                for(int i=1;i<=last;i++)
                {
                    int s=i*pitch,edge=Math.Min(i,last-i)*pitch;
                    int east=original[i]-OriginX+WatershedMargin;
                    int u=east+s*3/5,v=2*WatershedMargin-east+s*4/5;
                    int lateral=Drift(u,127000,23800,32300000)+Drift(v,68700,11700,32301000);
                    int axial=Drift(v,109000,21000,32302000)+Drift(u,47200,7600,32303000);
                    int slip=Landform.Blend(31,69,alluvium[i]);
                    lateral=lateral*slip/100;
                    axial=axial*slip/100;
                    int x=original[i]+Ease(0,lateral,edge,63000);
                    int z=s+Ease(0,axial,edge,63000);
                    int advance=pitch/2;
                    z=Math.Clamp(z,Math.Max(station+advance,last*pitch-(last-i)*(2*pitch-advance)),
                        Math.Min(station+2*pitch-advance,last*pitch-(last-i)*advance));
                    for(int row=station/pitch+1;row<=z/pitch;row++)
                    {
                        int fine=row*pitch-station;
                        line[row]=prior+(int)((long)(x-prior)*fine/(z-station));
                        halfSpan[row]=widthBefore+(int)((long)(opening[i]-widthBefore)*fine/(z-station));
                    }
                    prior=x;station=z;widthBefore=opening[i];
                }
            }
            Warp();
            course=line;
            // Sweep a round bed in survey space. An east-west section alone
            // can almost vanish on a lateral run. Accumulate clearance at
            // the actual terrain pitch before eroding the combined outline.
            const int wearMargin=18000;
            // The width saturates at the knee plus the overflow allowance.
            // Include both surface trains when sizing the scratch lattice.
            const int normalLimit=31000,overflow=42000,wash=4800,scree=2400;
            const int spreadLimit=normalLimit+overflow+wash+scree;
            // Physical bifurcations leave the collector on one bank,
            // cut an independent chord, and meet it again downstream.
            // A linked kettle is an expansion of the wet bed, while an
            // isolated tarn below receives its own standing-water tag.
            var races=new List<(int[] Path,int[] Half,int First,int Last)>();
            // Test each broad bend as a flood bypass. Follow the lower
            // shoulder across its neck. Start and finish on occupied
            // stations of the actual main bed, leaving no detached slits.
            // Rank candidate loops by local incision cost and the
            // work saved by cutting the neck. A fan is more likely at
            // the outer bend of a broad low reach than along bedrock.
            var splits=new List<(int Score,int First,int Last,int Crest,int Key,int Soft,int Side)>();
            for(int i=1;i<=bends;i++)
            {
                int key=34100000+i*200;
                int first=Math.Max(82000,knot[i-1]+WildRange(key,12000,43000))/pitch;
                int last=Math.Min(distance-61000,knot[i+1]-WildRange(key+1,13000,49000))/pitch;
                int crest=knot[i]/pitch;
                if(crest-first<12 || last-crest<12)continue;
                int chord=line[first]+(line[last]-line[first])*(crest-first)/(last-first);
                int side=chord<line[crest] ? -1 : 1;
                int low=Softness(line[crest]+side*92000,entry-crest*pitch);
                int soft=(low+alluvium[crest])/2;
                int score=soft+Math.Abs(chord-line[crest])/67+WildRange(key+2,0,1200);
                splits.Add((-score,first,last,crest,key,soft,side));
            }
            splits.Sort();
            foreach(var candidate in splits)
            {
                var (price,first,last,crest,key,soft,side)=candidate;
                // A bypass needs a cuttable neck and a gravel load.
                // Re-cutting a completed bar costs more than the first
                // channel in an empty floodplain.
                int load=sediment+Math.Min(soft,supply)/2;
                int opening=WildRange(key+5,6400,9800)+races.Count*1050;
                if((long)load-price<opening) continue;
                if(races.Exists(r=>Math.Abs((r.First+r.Last)/2-crest)*pitch<184000))continue;
                int reachRows=last-first;
                int chord=line[first]+(line[last]-line[first])*(crest-first)/reachRows;
                int spread=Landform.Blend(56000,177000,(soft+sediment)/2);
                int shift=side*spread+(line[crest]-chord)*7/8;
                int strength=Landform.Blend(8200,13600,soft);
                int[] braid=new int[line.Length], span=new int[line.Length];
                for(int j=first;j<=last;j++)
                {
                    int t=j-first,next=j<crest ? t : last-j;
                    int edge=j<crest ? crest-first : last-crest;
                    int arc=4096*next*(2*edge-next)/(edge*edge);
                    int outer=line[first]+(line[last]-line[first])*t/reachRows;
                    int bend=Drift(t*pitch,83000,25400,key+20)+Drift(t*pitch,36800,7900,key+60);
                    braid[j]=outer+(int)((long)(shift+bend)*arc/4096);
                    int shoal=Landform.Lobe(j-crest,reachRows/3,strength*3/5);
                    span[j]=Math.Max(7400,strength+shoal+Drift(t*pitch,53000,3800,key+90));
                }
                races.Add((braid,span,first,last));
            }
            int OuterBank(int row,int side)
            {
                int x=line[row];
                foreach(var race in races)
                    if(row>=race.First && row<=race.Last && side*(race.Path[row]-x)>0)
                        x=race.Path[row];
                return x;
            }

            // The wet sweep is bounded by the largest physical half
            // width used below. This is a short-lived survey allocation.
            const int lakeLimit=112000;
            int soundReach=Landform.Blend(312000,491000,tidalEase);
            int tidalRun=Landform.Blend(274000,455000,tidalEase);
            int leftEdge=OriginX,rightEdge=OriginX;
            foreach(var channel in races)
                for(int row=channel.First;row<=channel.Last;row++)
                {
                    int x=channel.Path[row];
                    leftEdge=Math.Min(leftEdge,x-spreadLimit);
                    rightEdge=Math.Max(rightEdge,x+spreadLimit);
                }
            for(int i=0;i<line.Length;i++)
            {
                int edge=distance-i*pitch<=tidalRun ? soundReach : lakeLimit;
                leftEdge=Math.Min(leftEdge,line[i]-edge);
                rightEdge=Math.Max(rightEdge,line[i]+edge);
            }
            int westEdge=OriginX-((OriginX-leftEdge+wearMargin+pitch)/pitch)*pitch;
            int columns=(rightEdge+wearMargin-westEdge)/pitch+2;
            var scourField=new int[checked(columns*line.Length)];
            Array.Fill(scourField,-wearMargin);
            // Survey widths are horizontal on the map, while a swept
            // radius is measured normal to each bend. Lay out kettle
            // basins, lake shelves, constrictions and tidal water here,
            // before drawing tributaries or carving a single wet sample.
            // Wet depressions open where a deep bend reaches a low
            // shelf. Individual lake heads swell into a narrower spill,
            // then a second basin. The final sill feels the tide.
            var hollows=new List<(int At,int Run,int Rise)>();
            for(int i=1;i<=bends;i++)
            {
                int key=34102000+i*10;
                int offset=WildRange(key,-36800,38500);
                int soft=alluvium[knot[i]/pitch];
                int rise=Landform.Blend(7100,25100,soft)+WildRange(key+1,-3500,5700);
                if(i==broad)rise+=Landform.Blend(6400,31900,supply);
                else if(soft+supply<WildRange(key+3,2400,6600))continue;
                int length=WildRange(key+2,48100,79100)+rise/4;
                hollows.Add((knot[i]+offset,length,rise));
            }
            int FloodRadius(int row,int normal,int fretted,int tangent)
            {
                int s=row*pitch,mouth=distance-s,soft=alluvium[row];
                int swell=Landform.Blend(8300,21900,(soft+supply*2)/3);
                foreach(var basin in hollows)
                    swell+=Landform.Lobe(s-basin.At,basin.Run,basin.Rise)*tangent/1000;
                int tidal=Landform.Lobe(mouth-barStation,mouthLength/2,floodWidth*2/5);
                int mixed=swell+tidal+fretted*Landform.Blend(51,95,soft)/100+
                    (Math.Clamp(normal,12000,70000)-16000)/5;
                return Ease(Math.Min(normal,48000),Math.Clamp(mixed,9100,lakeLimit),Math.Min(s,mouth),53000);
            }
            void Sweep(int[] bed,int[] span,int first,int last,bool main)
            {
                int arc=0;
                int prior=bed[first];
                int key=main ? 32100000 : 32200000;
                var widths=new int[last-first+1];
                for(int i=first;i<=last;i++)
                {
                    int lo=Math.Max(first,i-5),hi=Math.Min(last,i+5);
                    long dx=bed[hi]-bed[lo],ds=(hi-lo)*pitch;
                    int length=(int)Math.Sqrt(dx*dx+ds*ds);
                    int normal=(int)(span[i]*ds/length);
                    int bedWidth=main ? 15900 : 11600;
                    int d=bed[i]-prior;
                    arc+=(int)Math.Sqrt((long)d*d+(long)pitch*pitch);
                    prior=bed[i];
                    int radius=Math.Max(normal,bedWidth);
                    int excess=Math.Max(0,radius-normalLimit);
                    radius=radius-excess+(int)((long)overflow*excess/(overflow+excess));
                    int fretted=Drift(arc,55300,wash,key)+Drift(arc,23100,scree,key+128);
                    widths[i-first]=Math.Max(main ? bedWidth : bedWidth*3/4,radius+fretted);
                    if(main)widths[i-first]=FloodRadius(i,normal,fretted,500+(int)(500*ds/length));
                }
                void Bowl(int x,int s,int radius)
                {
                    int extent=radius+wearMargin;
                    int min=Math.Max(0,(x-extent-westEdge)/pitch);
                    int max=Math.Min(columns-1,(x+extent-westEdge)/pitch);
                    int low=Math.Max(0,(s-extent)/pitch);
                    int high=Math.Min(line.Length-1,(s+extent)/pitch);
                    for(int col=min;col<=max;col++)
                    {
                        long dx=westEdge+col*pitch-x;
                        int offset=col*line.Length;
                        for(int row=low;row<=high;row++)
                        {
                            long dz=row*pitch-s;
                            int value=radius-(int)Math.Sqrt(dx*dx+dz*dz);
                            scourField[offset+row]=Math.Max(value,scourField[offset+row]);
                        }
                    }
                }
                int previous=0;
                for(int i=first;i<=last;i++)
                {
                    int lo=Math.Max(first,i-5),hi=Math.Min(last,i+5);
                    int count=hi-lo+1;
                    int radius=0;
                    for(int j=lo;j<=hi;j++)radius+=widths[j-first];
                    radius/=count;
                    if(i==first)Bowl(bed[i],i*pitch,radius);
                    else
                    {
                        int dx=bed[i]-bed[i-1];
                        int steps=Math.Max(1,(Math.Abs(dx)+pitch-1)/pitch);
                        for(int j=1;j<=steps;j++)
                            Bowl(bed[i-1]+dx*j/steps,(i-1)*pitch+pitch*j/steps,previous+(radius-previous)*j/steps);
                    }
                    previous=radius;
                }
            }
            Sweep(line,halfSpan,0,line.Length-1,true);
            foreach(var channel in races)Sweep(channel.Path,channel.Half,channel.First,channel.Last,false);

            // Scalloped banks follow oblique bands of soft gravel and
            // exposed rock. Weather the two banks in world space, never
            // one oscillation that moves both walls in lockstep.
            int wedge=WildRange(745380,44000,103000);
            int shelfRun=WildRange(745381,31600,58400);
            int shelfRake=WildRange(745382,4100,11200);
            // Isolate resistant stacks inside a drowned amphitheatre.
            // Cut dry polygons out of the wet union before junction
            // rounding so their real shores reach terrain, roots and sight.
            var stacks=new List<(int X,int At,int Half,int Arm,int Rake)>();
            for(int i=0;i<3;i++)
            {
                int key=34103000+i*10;
                int at=barStation+(i-1)*mouthLength/5;
                int row=(distance-at)/pitch;
                if(row<0 || row>=line.Length || at<56000)continue;
                int side=i==1 ? -basinSide : basinSide;
                int offset=WildRange(key,48100,81000);
                int x=line[row]+side*offset,y=entry-row*pitch;
                if(ReliefSurface.Sample(x,y)<=ReliefSurface.Sample(line[row],y)+3100)continue;
                stacks.Add((x,row*pitch,WildRange(key+1,17400,26300),
                    WildRange(key+2,29700,48200),side*WildRange(key+3,250,770)));
            }
            int Rough(int x,int row,int gap)
            {
                int s=row*pitch,join=Math.Min(s,distance-s);
                int u=x-OriginX+WatershedMargin;
                if(gap<=-wearMargin && join>42000)return gap;
                if(gap>=wearMargin && join>=mouthLength)return gap;
                int a=Drift(u+s/2,58200,7600,32500000);
                int b=Drift(s+(2*WatershedMargin-u)*2/3,31700,4700,32501000);
                int c=Drift(u/3+s,13200,1800,32502000);
                int rim=ReliefSurface.Sample(x,entry-s)-RidgeCoast.Water;
                int bite=a+b+c+Math.Clamp((8800-rim)/6,-3100,1700);
                bite=bite*Landform.Blend(49,73,alluvium[row])/100;
                if(join<mouthLength)bite+=Drift(u+s/3,31500,3800,34102500);
                const int scourLimit=3800;
                int combined=gap+Ease(bite,0,Math.Max(0,gap-2100),9300);
                // A rock spur cuts obliquely across the deeper flooded
                // flank. Gravel settles almost parallel to it on the lee.
                int north=distance-s;
                if(north<mouthLength)
                {
                    int offset=basinSide*(x-line[row]);
                    int along=north+(int)((long)offset*shelfRake/10000)+b;
                    int point=Landform.Lobe(along-wedge,shelfRun,44000);
                    int heel=Landform.Lobe(along-wedge-shelfRun*2,shelfRun,19600);
                    int deposit=Landform.Blend(0,point+heel,Landform.Ramp(offset,12400,56800));
                    combined-=Landform.Blend(0,deposit,Landform.Ramp(north,12000,38000));
                }
                if(s<152000)
                {
                    int offset=-basinSide*(x-line[row]);
                    int rock=Landform.Lobe(s-67300-offset/2,29200,10800);
                    combined-=Landform.Blend(0,rock,Landform.Ramp(offset,8600,23700));
                }
                // The southern spur and fretting cannot cut through the
                // flowing core. Only the broader drowned mouth can support
                // a full rock wedge, away from the narrower bypass channel.
                int extraBank=north<mouthLength ? Math.Clamp((halfSpan[row]-normalLimit)/2,0,3900) : 0;
                combined=Math.Max(combined,gap-scourLimit-extraBank);
                if(combined>0 && north>54000)
                    foreach(var stack in stacks)
                    {
                        int dz=s-stack.At;
                        if(Math.Abs(dz)>stack.Arm+12000)continue;
                        int dx=x-stack.X+dz*stack.Rake/1000;
                        int slot=Math.Max(Math.Abs(dx),Math.Abs(dz)*stack.Half/stack.Arm);
                        int spurPoint=Math.Abs(dx+dz/3)+Math.Abs(dz)/4;
                        int dry=Math.Max(slot,spurPoint-4200)-stack.Half+(b+c)/2;
                        int thread=19100-Math.Abs(x-line[row]);
                        combined=Math.Min(combined,Math.Max(thread,dry));
                    }
                // Keep both physical handoffs coincident, including the
                // last half-pitch guard at the surveyed mouth.
                if(join>=42000)return combined;
                if(north<s ? NorthOutletHalf==0 : SouthOutletHalf==0)
                    return Math.Min(combined,join-ReliefCollar-2*pitch);
                int throat=halfSpan[row]-Math.Abs(x-line[row]);
                return Ease(Math.Clamp(throat,-wearMargin,wearMargin),combined,join,42000);
            }
            // The potential bed is not a guarantee of water. Two tides can
            // occupy the same drowned valley without cutting through its
            // high divide. Compare the available incision with the original
            // rock surface, then flood only from real openings. All lengths
            // and elevations are survey millimetres.
            void FloodCatchments()
            {
                int rows=line.Length;
                var bed=ReliefSurface;
                int deltaHead=Landform.Blend(16200,24800,tidalEase);
                // Fan through the lower of the two coastal slopes. An
                // oblique fault can run far along the coast before its
                // hanging valley turns back into the interior.
                var lowSide=new int[rows];
                for(int j=0;j<rows;j++)
                {
                    int y=entry-j*pitch;
                    long best=long.MaxValue;
                    for(int d=-soundReach/2;d<=soundReach/2;d+=pitch*8)
                    {
                        int px=line[j]+d;
                        long cut=bed.Sample(px,y)*2L+bed.Sample(px-24000,y)+bed.Sample(px+24000,y)+Math.Abs(d)/10;
                        if(cut<best) {best=cut;lowSide[j]=d;}
                    }
                }
                var trough=new int[rows];
                for(int j=0;j<rows;j++)
                {
                    int n=0,s=0;
                    for(int i=Math.Max(0,j-26);i<=Math.Min(rows-1,j+26);i++){s+=lowSide[i];n++;}
                    trough[j]=s/n;
                }
                int discharge=Landform.Blend(4900,10800,supply);
                int stop=ReliefCollar+2*pitch;
                for(int col=0;col<columns;col++)
                {
                    int x=westEdge+col*pitch;
                    for(int row=0;row<rows;row++)
                    {
                        int k=col*rows+row;
                        int s=row*pitch,north=distance-s,join=Math.Min(s,north);
                        int raw=Rough(x,row,scourField[k]);
                        if(join<=42000){scourField[k]=raw;continue;}
                        int lateral=Math.Abs(x-line[row]);
                        if(raw<=0 && (north>=tidalRun || lateral>=soundReach))
                        {
                            scourField[k]=raw;
                            continue;
                        }
                        int y=entry-s;
                        // A broad sill blunts the whole current. Isolated
                        // teeth in a drowned basin leave dry skerries.
                        int sill=bed.Sample(x,y)-RidgeCoast.Water;
                        int shoulder=(bed.Sample(x-6*pitch,y)+bed.Sample(x+6*pitch,y)+
                            bed.Sample(x,y-6*pitch)+bed.Sample(x,y+6*pitch))/4-RidgeCoast.Water;
                        int crest=(2*sill+shoulder)/3;
                        int head=discharge+Math.Max(0,raw)/16;
                        int incised=Math.Min(raw,(head-crest)*5);
                        if(north<tidalRun && lateral<soundReach)
                        {
                            // Wind-driven water enters the low cuts of the
                            // shelf. Leave hard headlands in place, even on
                            // the former centre line. The fall in pressure
                            // limits reach along both the trough and joints.
                            int channel=Math.Abs(x-line[row]-trough[row]);
                            int rake=Math.Max(channel,lateral-soundReach/4);
                            int zone=Landform.Blend(NorthOutletHalf+14*pitch,soundReach*3/4,
                                Landform.Ramp(north,0,tidalRun/2));
                            int cost=Landform.Blend(0,deltaHead,Landform.Ramp(north,0,tidalRun))+
                                Landform.Blend(0,deltaHead,Landform.Ramp(rake,0,zone));
                            int drowned=(deltaHead-cost-crest)*5;
                            incised=Math.Max(incised,drowned);
                        }
                        int inner=Math.Max(0,WatershedMargin-Math.Abs(x-OriginX)-stop);
                        int gap=Math.Min(incised,inner);
                        scourField[k]=Ease(raw,gap,join-42000,91000);
                    }
                }
                var shore=new Queue<int>();
                // A negative sample is dry, a positive one provisional.
                // Flood the open inlets first. A separate, drowned cirque
                // can hold a lake if it has a broad enough floor below its
                // spill rim. Reject narrow isolated erosion scratches.
                var reached=new bool[scourField.Length];
                void Visit(int k)
                {
                    if(scourField[k]<=0 || reached[k])return;
                    reached[k]=true;
                    shore.Enqueue(k);
                }
                for(int col=0;col<columns;col++)
                {
                    if(SouthOutletHalf>0) Visit(col*rows);
                    if(NorthOutletHalf>0) Visit((col+1)*rows-1);
                }
                void Flood(List<int>? basin)
                {
                    int depth=0,lowX=columns,highX=0,lowY=rows,highY=0;
                    while(shore.Count>0)
                    {
                        int k=shore.Dequeue(),row=k%rows;
                        if(basin!=null)
                        {
                            int x=k/rows;
                            lowX=Math.Min(x,lowX);highX=Math.Max(x,highX);
                            lowY=Math.Min(row,lowY);highY=Math.Max(row,highY);
                            depth=Math.Max(depth,scourField[k]);
                            basin.Add(k);
                        }
                        if(row!=0)Visit(k-1);
                        if(row!=rows-1)Visit(k+1);
                        if(k>=rows)Visit(k-rows);
                        if(k<scourField.Length-rows)Visit(k+rows);
                    }
                    if(basin==null)return;
                    if(depth<4*pitch || (highX-lowX)*pitch<28000 || (highY-lowY)*pitch<28000 ||
                        (long)basin.Count*pitch*pitch<1600L*1000000)
                        foreach(int k in basin)scourField[k]=-scourField[k];
                    basin.Clear();
                }
                Flood(null);
                var cirque=new List<int>();
                for(int k=0;k<scourField.Length;k++)
                {
                    if(reached[k] || scourField[k]<=0)continue;
                    Visit(k);
                    Flood(cirque);
                }
            }
            FloodCatchments();
            // Decompose the sweep into disjoint column runs. Interpolate
            // bank crossings along the run instead of rounding to cell sides.
            for(int col=0;col<columns;col++)
            {
                int x=westEdge+col*pitch;
                int first=0,lastGap=0;
                for(int row=0;row<=line.Length;row++)
                {
                    int gap=row==line.Length ? -pitch : scourField[col*line.Length+row];
                    int Cross() => pitch*(row-1)+(int)((long)pitch*lastGap/(lastGap-gap));
                    if(gap>0 && lastGap<=0)first=row==0 ? -pitch/4 : Cross();
                    if(gap<=0 && lastGap>0)
                    {
                        int final=row==line.Length ? distance+pitch/4 : Cross();
                        water.Add(new InletReach(x,entry-final,entry-first,MainReach));
                    }
                    lastGap=gap;
                }
            }
            // Record the channel cores in two-metre columns. A new arm
            // starts in one parent and its course cannot double back across
            // a neighbour. RoundJunctions later washes out thin gravel bars.
            int Column(int x)=>WatershedMargin/pitch+(x-OriginX)/pitch;
            var occupied=new List<InletReach>?[2*(WatershedMargin/pitch)+1];
            void Register(InletReach p)=>(occupied[Column(p.X)]??=new List<InletReach>()).Add(p);
            foreach(var p in water) Register(p);
            int trunkEnd=water.Count;
            var mouths=new List<InletReach>();
            // A spring can double back inland from a drowned source.
            // Track the receiving arm so clipping cannot strand a fork.
            var parents=new List<int>();
            int group=0;
            bool Attach(List<InletReach> arm,int parent)
            {
                int split=-1;
                for(int i=0;i<arm.Count;i++)
                {
                    var p=arm[i];
                    var known=occupied[Column(p.X)];
                    int bankGap=int.MaxValue;
                    bool joins=false;
                    if(known!=null)
                    foreach(var q in known)
                    {
                        int gap=Math.Max(p.Low-q.High,q.Low-p.High);
                        if(split<0 && q.Group==parent && gap<=0) joins=true;
                        else bankGap=Math.Min(bankGap,gap);
                    }
                    if(i==0 && !joins) return false;
                    if(!joins && split<0) split=i;
                    if(bankGap>(split<0 ? 0 : Math.Min(6*pitch,(i-split)*400))) continue;
                    // Keep a dry divide ahead of a converging headwater.
                    // Very short isolated spurs contribute no catchment.
                    int stop=Math.Max(0,i-19);
                    arm.RemoveRange(stop,arm.Count-stop);
                    break;
                }
                if(split<0 || arm.Count-split<36) return false;
                // A mouth flares into its parent instead of meeting a second
                // constant-width channel at a hard corner. Let the downstream
                // cheek erode farther and keep unrelated channels separate.
                int span=Width(arm[split]);
                int fan=Math.Clamp(span*5,26000,parent==MainReach ? 124000 : 68000);
                int tangent=Mid(arm[split+9])-Mid(arm[split]);
                int lee=tangent==0 ? BankSign(WildIndex(28700000+group,2)) : Math.Sign(tangent);
                int cut=Math.Min(parent==MainReach ? 25800 : 12100,span);
                for(int j=0;j<arm.Count;j++)
                {
                    int reach=Math.Abs(j-split)*pitch;
                    if(reach>=fan)continue;
                    var p=arm[j];
                    int trail=Math.Max(0,j-split);
                    int opening=Ease(cut,0,reach,fan);
                    int notch=Ease(cut/2,0,trail*pitch,fan/3);
                    int left=p.Low-(lee>0 ? opening : notch);
                    int right=p.High+(lee<0 ? opening : notch);
                    if(occupied[Column(p.X)] is { } known)
                        foreach(var q in known)
                        {
                            if(q.Group==parent) continue;
                            if(q.High<p.Low)left=Math.Min(p.Low,Math.Max(left,q.High+3*pitch));
                            if(q.Low>p.High)right=Math.Max(p.High,Math.Min(right,q.Low-3*pitch));
                        }
                    if(Free(p.X,(left+right)/2,(right-left+1)/2))
                        arm[j]=new InletReach(p.X,left,right,p.Group);
                }
                Head(arm);
                foreach(var p in arm) Register(p);
                water.AddRange(arm);
                mouths.Add(arm[0]);
                parents.Add(parent);
                group++;
                return true;
            }

            // A long, low collecting valley and smaller headwater gullies
            // have different run lengths, bends and rates of widening. Use a
            // warped distance along the valley instead of alternating fixed
            // crests. The relief solver then pulls the bed into real hollows.
            List<InletReach> Trace(int key,int x0,int y0,int side,int extent,int heading,int half)
            {
                var arm=new List<InletReach>();
                int length=Math.Min(extent,room-side*(x0-OriginX));
                if(length<pitch*36)return arm;
                int prior=y0;
                int hook=WildRange(key,69000,151000);
                // Choose a saddle and a source hollow together. A single
                // lateral displacement sent several feeders along the same
                // contour. Look across the relief at a handful of long arcs
                // before resolving the smaller bends in Drain. All distances
                // here are in survey millimetres.
                int head=0,elbow=0,turnAt=0;
                long bestCut=long.MaxValue;
                int spanLimit=Math.Min(length*11/10,641000);
                int TributaryCourse(int s,int first,int last,int turn)
                {
                    int trend=y0+(int)((long)(last-y0)*s/length);
                    int residual=first-y0-(int)((long)(last-y0)*turn/length);
                    return trend+Ease(0,residual,s<turn ? s : length-s,s<turn ? turn : length-turn);
                }
                for(int pick=0;pick<13;pick++)
                {
                    int id=key+780+pick*5;
                    int direction=pick<7 ? heading : -heading;
                    int turn=(int)((long)length*WildRange(id,3500,6700)/10000);
                    int drop=WildRange(id+1,spanLimit/3,spanLimit);
                    int reach=WildRange(id+2,turn/4,turn*4/5);
                    int goal=Math.Clamp(y0+(pick%3==2 ? -direction : direction)*drop,
                        SouthY-top+44000,SouthY-bottom-44000);
                    int knee=Math.Clamp(y0+direction*reach,SouthY-top+32000,SouthY-bottom-32000);
                    long cost=Math.Max(0,Math.Abs(goal-knee)-(length-turn))*3L;
                    // A broad bend can skirt a buttress. Penalise repeated
                    // close approaches to existing water past the confluence.
                    int lastY=y0;
                    for(int step=1;step<=15;step++)
                    {
                        int dist=length*step/15/pitch*pitch;
                        int x=x0+side*dist;
                        int y=TributaryCourse(dist,knee,goal,turn);
                        int burden=Math.Max(0,ReliefSurface.Sample(x,y)-1400);
                        cost+=burden+Math.Max(0,Math.Abs(y-lastY)-length/14)/2;
                        lastY=y;
                        if(dist<48000 || occupied[Column(x)] is not { } reaches)continue;
                        foreach(var q in reaches)
                        {
                            int gap=Math.Max(q.Low-y,y-q.High)-half;
                            cost+=Math.Max(0,214000-gap)/2;
                        }
                    }
                    cost+=Math.Max(0,spanLimit/2-Math.Abs(goal-y0))/3;
                    cost+=WildRange(id+3,0,34000);
                    if(cost>=bestCut)continue;
                    head=goal; elbow=knee;turnAt=turn;bestCut=cost;
                }
                heading=Math.Sign(elbow-y0);
                int reachLength=WildRange(key+2,139000,295000);
                int ripple=WildRange(key+7,64000,122000);
                int shelf=WildRange(key+8,53000,137000);
                int lee=WildRange(key+9,0,100)==0 ? -1 : 1;
                int deflection=WildRange(key+3,48700,122000);
                int lagoon=WildRange(key+4,length/5,length*4/5);
                int pool=WildRange(key+5,3500,30200);
                int soft=Softness(x0+side*lagoon,TributaryCourse(lagoon,elbow,head,turnAt));
                pool=pool*Landform.Blend(24,118,soft)/100;
                deflection=deflection*Landform.Blend(67,124,soft)/100;
                int radius=WildRange(key+6,53000,151000);
                // A drowned bend beside a dry point bar can occupy most of
                // one floodplain. Its shoulders depend on the direction
                // of the valley and the space between the enclosing spurs.
                int toe=WildRange(key+10,length/5,length*4/5);
                int climb=WildRange(key+11,69000,182000);
                int fall=WildRange(key+12,106000,238000);
                int bankRoom=WildRange(key+13,45100,114000);
                int pivot=TributaryCourse(toe,elbow,head,turnAt);
                int easting=x0+side*toe;
                int flank=ReliefSurface.Sample(easting,pivot+bankRoom) <
                    ReliefSurface.Sample(easting,pivot-bankRoom) ? 1 : -1;
                int cut=flank*Math.Min(bankRoom,Math.Min(toe,length-toe)/2);
                for(int s=0;s<=length;s+=pitch)
                {
                    int u=s+Drift(s,178000,41000,key+100);
                    int bend=Drift(u,reachLength,deflection,key+200)
                        +Drift(u,ripple,15200,key+300)+Drift(u,27100,2100,key+400);
                    bend+=Ease(cut,0,Math.Abs(s-toe),s<toe ? climb : fall)-
                        Ease(cut,0,toe,climb);
                    int drive=Ease(0,hook,s+hook/3,hook*5/3)-Ease(0,hook,hook/3,hook*5/3);
                    int courseY=TributaryCourse(s,elbow,head,turnAt)
                        +heading*Ease(drive/2,0,s,length)+bend;
                    // A flooded side hollow persists through more than
                    // one bend. The deepest scours taper into gravel bars
                    // on one bank instead of narrowing in lockstep.
                    int scour=Ease(pool,0,Math.Abs(s-lagoon),radius);
                    int tide=Drift(u,shelf,half/2,key+500);
                    int radiusHere=Ease(half,Math.Max(2500,half/5),s,length)+tide+scour;
                    courseY+=lee*(tide+scour*2/3);
                    int pace=2380+Drift(s,67200,490,key+900);
                    int n=Math.Clamp(courseY,prior-pace,prior+pace);
                    int span=Math.Max(3000,radiusHere)+Math.Abs(n-prior)/2;
                    if(n-span<SouthY-top || n+span>SouthY-bottom) break;
                    arm.Add(new InletReach(x0+side*s,n-span,n+span,group));
                    prior=n;
                }
                Drain(arm,key+600,77000,rivers:occupied);
                return arm;
            }

            // Select mouths on projecting banks with a low sill. Give the
            // two largest watersheds first choice, then fit lesser valleys
            // in the remaining lowlands before growing their tributaries.
            // Drowned cuts walk the joints across the trunk. Their
            // direction follows the weak wall, kinks at a second fault,
            // and narrows to a source in the newly exposed rock.
            void Sound(int ratio,int side,int runM,int skew,int spanM,int key)
            {
                int row=(line.Length-1)*ratio/1000;
                int x0=OriginX+(OuterBank(row,side)-OriginX)/pitch*pitch;
                int y0=entry-pitch*row;
                int run=runM*WildRange(key,8900,11400)/10;
                int kink=WildRange(key+1,4100,6600);
                int shift=run/1000*skew;
                int tip=WildRange(key+2,3100,6700);
                int offset=WildRange(key+3,-33000,33000);
                var arm=new List<InletReach>();
                for(int s=0;s<=run;s+=pitch)
                {
                    int u=(int)(10000L*s/run);
                    int v=u<=kink ? u : 10000-u;
                    int edge=u<=kink ? kink : 10000-kink;
                    int turn=offset*v/edge;
                    int y=y0+(int)((long)shift*u/10000)+turn+Drift(s,64100,8300,key+10);
                    int bowl=Landform.Lobe(u-tip,1800,spanM*500);
                    int half=Ease(1000*spanM,4200,u,10000)+bowl;
                    if(!Append(arm,x0+side*s,y,half,group))break;
                }
                Attach(arm,MainReach);
            }
            // Cut one side of the flooded valley where its wall can
            // drain, keeping the adjoining shoulder to divide the arms.
            int inletRow=(distance-barStation)/pitch;
            int throat=Landform.Blend(19000,38100,tidalEase)/1000;
            Sound(inletRow*1000/(line.Length-1),basinSide,
                WildRange(34200000,232000,390000)/1000,WildRange(34200001,-4200,2500)/10,throat,34200100);
            // Select trunk fans from the actual low side of the
            // catchment. Discharge changes the number of collectors as
            // well as their reach and the angle of their mouths.
            int rootsCount=3+(supply+WildRange(649952,0,2900))/2000;
            var stems=new List<(List<InletReach> Bed,int Side,int Basin)>();
            for(int i=0;i<rootsCount;i++)
            {
                int key=650000+i*12000;
                int side=i<2 ? BankSign((delta+i)%2) : BankSign(WildIndex(key+5,2));
                int fraction=WildRange(key,1100,9100);
                int goal=bottom+(int)((long)width*fraction/10000);
                int row=0,least=int.MaxValue;
                for(int j=1;j<line.Length-1;j++)
                {
                    int y=entry-j*pitch;
                    int shift=Math.Abs(SouthY-y-goal);
                    if(shift>211000 || y<SouthY-top+60000 || y>SouthY-bottom-60000) continue;
                    int outer=OuterBank(j,side);
                    int col=(outer-westEdge)/pitch;
                    if((uint)col>=columns || scourField[col*line.Length+j]<=0)continue;
                    int sill=ReliefSurface.Sample(outer+side*(halfSpan[j]+37000),y);
                    int cost=shift/2+3*sill-side*(outer-OriginX)/3;
                    // A collector owns its fan. Stagger opposite mouths
                    // along the real valley and keep them off the tips
                    // and inner wall of the braid.
                    foreach(var (bed,flank,_) in stems)
                    {
                        int dx=Math.Abs(outer-bed[0].X);
                        int dy=Math.Abs(y-Mid(bed[0]));
                        int clearance=Math.Max(dx,dy)+Math.Min(dx,dy)/2;
                        cost+=Math.Max(0,(flank==side ? 248000 : 182000)-clearance)*3;
                    }
                    foreach(var race in races)
                    {
                        int gap=Math.Min(Math.Abs(j-race.First),Math.Abs(j-race.Last))*pitch;
                        cost+=Math.Max(0,61000-gap);
                    }
                    if(cost<least) { row=j;least=cost; }
                }
                if(least==int.MaxValue) continue;
                int x0=OriginX+(OuterBank(row,side)-OriginX)/pitch*pitch;
                int y0=entry-row*pitch;
                int soft=Softness(x0+side*116000,y0);
                int feed=Landform.Blend(6700,10400,(soft+supply)/2);
                int length=(int)((long)room*WildRange(key+1,i<2 ? feed-1810 : 1500,
                    i<2 ? feed+1100 : feed-700)/10000);
                int heading=y0<SouthY-top+263000 ? 1 : y0>SouthY-bottom-263000 ? -1 :
                    BankSign(WildIndex(key+2,2));
                int half=WildRange(key+3,i<2 ? 16700 : 6300,i<2 ? 25800 : 13100);
                half=half*Landform.Blend(41,98,(soft+supply)/2)/100;
                var arm=Trace(key+100,x0,y0,side,length,heading,half);
                if(Attach(arm,MainReach)) stems.Add((arm,side,i));
            }
            // Seek springs across the slope of the receiving stream. An
            // incised side gorge can run almost north-south. Rank complete
            // catchments by bedrock, a free divide and the angle of entry,
            // then survey their actual widths normal to the chosen route.
            // The surveyed columns still run downstream to upstream.
            List<InletReach> Spring(List<InletReach> parent,int station,int key,bool small)
            {
                var source=parent[station];
                int x0=source.X,y0=Mid(source);
                var before=parent[Math.Max(0,station-16)];
                var after=parent[Math.Min(parent.Count-1,station+16)];
                int dx=after.X-before.X,dy=Mid(after)-Mid(before);
                int tangent=(int)Math.Sqrt((long)dx*dx+(long)dy*dy);
                int order=WildIndex(key,5);
                int reach=small ? WildRange(key+1,173000,311000) :
                    order==0 ? WildRange(key+1,433000,657000) : WildRange(key+1,235000,489000);
                int mouth=small ? WildRange(key+2,3000,6100) :
                    Math.Clamp(reach/54+WildRange(key+2,-1200,1700),3700,12400);
                int xSign=0,xRun=0,rise=0,elbow=0,apex=0;
                long lowestCost=long.MaxValue;
                int Axis(int s,int run,int fall,int bow,int crest)
                {
                    int straight=y0+(int)((long)s*fall/run);
                    return straight+Ease(bow,0,Math.Abs(s-crest),s<crest ? crest : run-crest);
                }
                for(int pick=0;pick<20;pick++)
                {
                    int id=key+24+pick*8;
                    int side=pick%4==0 ? -Math.Sign(dx) : Math.Sign(dx);
                    int dir=pick%2==0 ? -1 : 1;
                    if(pick%8>=4)dir=-dir;
                    int extent=WildRange(id,reach*3/4,reach*5/4);
                    int run=WildRange(id+1,Math.Max(82000,extent*3/8),extent)/pitch*pitch;
                    int fall=dir*(int)Math.Sqrt((long)extent*extent-(long)run*run);
                    int crest=WildRange(id+2,run/4,run*3/4);
                    int bow=WildRange(id+3,-extent/3,extent/3);
                    int previous=y0;
                    long cost=WildRange(id+4,0,96000);
                    for(int step=1;step<=16;step++)
                    {
                        int s=run*step/16/pitch*pitch;
                        int x=x0+side*s;
                        int y=Axis(s,run,fall,bow,crest);
                        if(!Free(x,y,13000)){cost=long.MaxValue;break;}
                        int bed=ReliefSurface.Sample(x,y);
                        cost+=Math.Max(0,bed-1500);
                        int length=extent*step/16;
                        if(step==2)
                        {
                            long dot=(long)dx*side*s+(long)dy*(y-y0);
                            long turn=Math.Abs(dot)*1000/(Math.Max(1,tangent)*(long)Math.Max(1,length));
                            cost+=Math.Max(0,turn-630)*600;
                            if(dot<0)cost+=47000;
                        }
                        // Check the divide across the actual bend. A
                        // single column misses the adjoining channel
                        // whenever both streams follow a steep scarp.
                        int closest=0,centre=Column(x);
                        for(int offset=-64;offset<=64;offset+=16)
                        {
                            int col=centre+offset;
                            if(col<0 || col>=occupied.Length || occupied[col] is not { } known)continue;
                            foreach(var q in known)
                            {
                                int cross=Math.Max(0,Math.Max(q.Low-y,y-q.High)-mouth);
                                int along=Math.Abs(offset)*pitch;
                                int gap=Math.Max(cross,along)+Math.Min(cross,along)*3/8;
                                int divide=q.Group==source.Group ? Math.Min(145000,length*7/10) : 168000;
                                closest=Math.Max(closest,divide-gap);
                            }
                        }
                        cost+=closest*2;
                        cost+=Math.Max(0,Math.Abs(y-previous)-extent/11);
                        previous=y;
                    }
                    if(cost>=lowestCost)continue;
                    xSign=side;xRun=run;rise=fall;elbow=bow;apex=crest;lowestCost=cost;
                }
                var arm=new List<InletReach>();
                if(xRun==0)return arm;
                int steps=xRun/pitch;
                int[] path=new int[steps+1];
                int pool=WildRange(key+3,xRun/3,xRun*5/6);
                int lip=WildRange(key+4,xRun/9,xRun/3);
                int depth=small || order==1 ? 0 : WildRange(key+5,2200,13400);
                int lee=BankSign(WildIndex(key+6,2));
                int drift=WildRange(key+7,35000,109000);
                int relief=Math.Min(reach/11,34000);
                for(int i=0;i<=steps;i++)
                {
                    int s=i*pitch;
                    int y=Axis(s,xRun,rise,elbow,apex);
                    int u=reach*i/steps;
                    int x=x0+xSign*s;
                    int a=ReliefSurface.Sample(x,y-relief),b=ReliefSurface.Sample(x,y+relief);
                    int scour=Math.Clamp((a-b)/3,-relief/2,relief/2);
                    int meander=Drift(u,drift,relief/2,key+200)+Drift(u,21300,2100,key+300);
                    int ripple=Ease(depth,0,Math.Abs(s-pool),lip);
                    path[i]=y+Ease(0,scour+meander+lee*ripple/2,u,65000);
                }
                Scour(path,x0,xSign,key+600,true);
                // A narrow spring follows the transverse slope. Keep the
                // steeper sections connected on the two-metre survey and
                // let a sheltered pocket widen into a tapering marsh.
                for(int i=0;i<=steps;i++)
                {
                    int s=i*pitch;
                    int left=Math.Max(0,i-3),right=Math.Min(steps,i+3);
                    int grade=Math.Abs(path[right]-path[left]);
                    int dist=(right-left)*pitch;
                    int half=Ease(mouth,pitch+500,s,xRun)
                        +Ease(depth,0,Math.Abs(s-pool),lip)
                        +Drift(s,39400,Math.Min(1700,mouth/4),key+500);
                    int run=(int)Math.Sqrt((long)dist*dist+(long)grade*grade);
                    int riseHere=Math.Max(i==0 ? 0 : Math.Abs(path[i]-path[i-1]),
                        i==steps ? 0 : Math.Abs(path[i+1]-path[i]));
                    int wide=Math.Max(pitch+riseHere/2,(int)((long)half*run/dist));
                    if(!Append(arm,x0+xSign*s,path[i],wide,group))break;
                }
                return arm;
            }

            foreach(var (bed,_,basin) in stems)
            {
                int key=820000+basin*12000;
                int twigs=Math.Min(4,1+bed.Count/184+WildIndex(key,3));
                var parent=bed;
                for(int j=0;j<twigs && group<PondGroup;j++)
                {
                    int k=key+1300*j;
                    int station=(parent.Count-1)*WildRange(k+1,1500,7600)/10000;
                    // Seek a free receiving bank away from earlier forks.
                    int origin=station,price=int.MaxValue;
                    for(int h=0;h<6;h++)
                    {
                        int candidate=h==0 ? origin :
                            (parent.Count-1)*WildRange(k+10+h,1800,8160)/10000;
                        int value=Math.Abs(origin-candidate)*pitch/3;
                        foreach(var root in mouths)
                        {
                            int gap=Math.Abs(root.X-parent[candidate].X)+Math.Abs(Mid(root)-Mid(parent[candidate]));
                            value+=Math.Max(0,132000-gap)*3;
                        }
                        if(value<price){price=value;station=candidate;}
                    }
                    var arm=Spring(parent,station,k+100,parent!=bed);
                    bool placed=Attach(arm,parent[station].Group);
                    parent=placed && arm.Count>=84 && WildRange(k+4,0,200)!=0 ? arm : bed;
                }
            }

            // Index the channel margins once. The channel is allowed to
            // cross the same easting repeatedly without filling in the
            // intervening meadows as water.
            void BankSections(int from)
            {
                for(int i=from;i<water.Count;i++)
                {
                    var p=water[i];
                    if(p.Group==MainReach)
                    {
                        banks.Add((p.X-shoulder,p.Low-shoulder,p.X+shoulder,p.High+shoulder));
                        continue;
                    }
                    var q=i+1<water.Count && water[i+1].Group==p.Group ? water[i+1] : p;
                    int dir=Math.Sign(q.X-p.X);
                    if(dir==0 && i>0)dir=Math.Sign(p.X-water[i-1].X);
                    int end=q.X==p.X ? dir*shoulder : 0;
                    int start=i==0 || p.Group!=water[i-1].Group ? dir*shoulder : 0;
                    banks.Add((Math.Min(p.X-start,q.X+end),Math.Min(p.Low,q.Low)-shoulder,
                        Math.Max(p.X-start,q.X+end),Math.Max(p.High,q.High)+shoulder));
                }
            }
            // Former channels gather into wet districts around a few real
            // reaches. Rank the submerged bed (including the two ends),
            // favouring sheltered hollows over excavating a summit.
            // An entirely dry divide has no abandoned channels.
            int districts=trunkEnd==0 ? 0 : 3+WildIndex(7100000,3);
            int poolGroup=PondGroup;
            int poolOrigin=Column(OriginX);
            var poolEdges=new (int Stamp,int Low,int High)[occupied.Length];
            for(int region=0;region<districts;region++)
            {
                int baseKey=7100100+region*60000;
                // Stable catchment identity, not an offset into all the
                // preceding sections. Eroding a distant arm cannot reroll
                // every pond district on the map.
                int high=-1;
                List<InletReach> basinBed=water;
                foreach(var (bed,_,basinId) in stems)
                {
                    int score=WildRange(baseKey+8+basinId,0,1000000);
                    if(score<=high)continue;
                    basinBed=bed;
                    high=score;
                }
                int count=high<0 ? trunkEnd : basinBed.Count;
                int pickRow=(int)((long)(count-1)*WildRange(baseKey,0,10000)/10000);
                var anchor=basinBed[pickRow];
                // Orient abandoned bends along this specific bank.
                int alongA=Math.Max(0,pickRow-16);
                int alongB=Math.Min(count-1,pickRow+16);
                int east=basinBed[alongB].X-basinBed[alongA].X;
                int north=Mid(basinBed[alongB])-Mid(basinBed[alongA]);
                int lengthOfBank=(int)Math.Sqrt((long)east*east+(long)north*north);
                int across=WildRange(baseKey+1,-89000,89000);
                int inland=BankSign(WildIndex(baseKey+2,2))*WildRange(baseKey+3,61000,139000);
                int softness=Softness(anchor.X,Mid(anchor)+inland);
                int radius=WildRange(baseKey+4,104000,186000);
                int pools=2+WildIndex(baseKey+5,3)+softness/2300;
                for(int basin=0;basin<pools;basin++)
                {
                    int key=baseKey+1000+basin*5000;
                    int gradeBest=int.MinValue;
                    int favoured=basin==0 ? WildRange(key+4800,96000,162000) :
                        WildRange(key+4800,41000,91000);
                    best.Clear();
                    for(int pick=0;pick<24;pick++)
                    {
                        int seed=key+pick*100;
                        int length=WildRange(seed,favoured*2/3,favoured*4/3)/pitch*pitch;
                        // Survey complete, asymmetric hollows around a curved spine.
                        // A pond can turn through any bearing. Project the true circular
                        // sections into the surveyed columns so a turn towards north
                        // never squashes the lake into a horizontal slot.
                        int cx=anchor.X+across+WildRange(seed+1,-radius,radius);
                        int cy=Mid(anchor)+inland+WildRange(seed+2,-radius,radius);
                        int ux=WildRange(seed+3,-10000,10000);
                        int uy=WildRange(seed+4,-10000,10000);
                        bool cutoff=lengthOfBank>pitch*6 && basin<2 && pick<18;
                        if(cutoff)
                        {
                            int along=WildRange(seed+13,-radius,radius);
                            int lee=Width(anchor)+WildRange(seed+14,38000,101000);
                            int setback=Math.Sign(inland)*lee;
                            cx=anchor.X+(int)(((long)east*along-(long)north*setback)/lengthOfBank);
                            cy=Mid(anchor)+(int)(((long)north*along+(long)east*setback)/lengthOfBank);
                            ux=(int)(7200L*east/lengthOfBank)+ux/5;
                            uy=(int)(7200L*north/lengthOfBank)+uy/5;
                        }
                        int norm=(int)Math.Sqrt((long)ux*ux+(long)uy*uy);
                        if(norm<3400 || norm>10000) continue;
                        int belly=WildRange(seed+5,2700,7200);
                        int depth=WildRange(seed+6,6700,Math.Max(6800,Math.Min(basin==0 ? 42000 : 22600,length*2/5)));
                        int arc=cutoff ? Math.Sign(inland)*WildRange(seed+7,length/5,length/2)
                            : WildRange(seed+7,-length/3,length/3);
                        int counter=WildRange(seed+8,-length/5,length/5);
                        int bowlDepth=Math.Max(9900,length*WildRange(seed+16,2200,4300)/10000);
                        depth=Landform.Blend(Math.Min(depth,14200),bowlDepth,softness);
                        arc=arc*Landform.Blend(31,74,softness)/100;
                        counter=counter*Landform.Blend(32,88,softness)/100;
                        int spit=WildRange(seed+9,3200,8400);
                        int neck=WildRange(seed+10,depth/5,depth*5/8);
                        int begin=occupied.Length,finish=-1;
                        int stamp=seed+1;
                        bool inside=true;
                        for(int s=0;s<=length;s+=pitch)
                        {
                            int u=(int)(10000L*s/length);
                            int shift=Ease(0,arc,Math.Min(u,10000-u),5000)
                                +Ease(0,counter,Math.Min(u,6500-u),3250)
                                +Drift(s,31000,2700,seed+12);
                            int r=Ease(3000,depth,u<=belly ? u : 10000-u,u<=belly ? belly : 10000-belly);
                            r=Math.Max(3100,r-Ease(neck,0,Math.Abs(u-spit),2100)
                                +Drift(s,22500,3100,seed+33));
                            int x=cx+(int)(((long)(s-length/2)*ux-(long)shift*uy)/norm);
                            int y=cy+(int)(((long)(s-length/2)*uy+(long)shift*ux)/norm);
                            if(Math.Abs(x-OriginX)+r>room) {inside=false;break;}
                            int centre=Column(x);
                            int span=r/pitch+1;
                            for(int j=centre-span;j<=centre+span;j++)
                            {
                                int dx=OriginX+(j-poolOrigin)*pitch-x;
                                if(Math.Abs(dx)>=r)continue;
                                int h=(int)Math.Sqrt((long)r*r-(long)dx*dx);
                                ref var edge=ref poolEdges[j];
                                if(edge.Stamp!=stamp) edge=(stamp,y-h,y+h);
                                else {edge.Low=Math.Min(edge.Low,y-h);edge.High=Math.Max(edge.High,y+h);}
                                begin=Math.Min(begin,j);
                                finish=Math.Max(finish,j);
                            }
                        }
                        if(!inside || finish-begin<4) continue;
                        int broadest=0;
                        long bed=0;
                        run.Clear();
                        for(int j=begin;j<=finish;j++)
                        {
                            var edge=poolEdges[j];
                            if(edge.Stamp!=stamp)break;
                            int x=OriginX+(j-poolOrigin)*pitch;
                            int y=(edge.Low+edge.High)/2;
                            int w=Math.Max(pitch,(edge.High-edge.Low)/2);
                            bool clear=true;
                            for(int col=j-4;col<=j+4 && clear;col++)
                            {
                                if(occupied[col] is not { } nearby) continue;
                                foreach(var p in nearby)
                                    if(p.Low<y+w+9500 && p.High>y-w-9500) {clear=false;break;}
                            }
                            if(!clear || !Append(run,x,y,w,poolGroup))break;
                            bed+=(2L*ReliefSurface.Sample(x,y)+ReliefSurface.Sample(x,y-w)+ReliefSurface.Sample(x,y+w))/4;
                            broadest=Math.Max(w,broadest);
                        }
                        if(run.Count!=finish-begin+1 || broadest<5100)continue;
                        var middle=run[run.Count/2];
                        int level=Mid(middle),lip=Width(middle);
                        int baseHeight=ReliefSurface.Sample(middle.X,level);
                        int bowl=ReliefSurface.Sample(middle.X,level+lip)
                            +ReliefSurface.Sample(middle.X,level-lip)-2*baseHeight;
                        int merit=bowl-(int)(6*bed/run.Count)-Math.Abs(length-favoured)
                            +WildRange(seed+60,0,13000)+(cutoff ? 23000 : 0);
                        if(merit<=gradeBest) continue;
                        best.Clear();best.AddRange(run);gradeBest=merit;
                    }
                    if(best.Count==0)continue;
                    foreach(var p in best) Register(p);
                    water.AddRange(best);
                    poolGroup++;
                }
            }
            // Meet a tributary and its parent with a rolling alluvial bank.
            // Work on the joined channels, not on their individual outlines.
            // Dilate the occupied column intervals by a disc, merge overlaps,
            // then fit the disc back against the dry ground. Acute tips round
            // off while a straight or convex wet edge keeps its exact line.
            // Keep the bank on its producing column and away from both ties.
            void RoundJunctions()
            {
                const int radius=9,diameter=2*radius*pitch;
                int[] arc=new int[radius+1];
                for(int i=0;i<=radius;i++)
                    arc[i]=(int)Math.Sqrt((long)(radius*radius-i*i)*pitch*pitch);
                var outer=new List<(int Low,int High)>?[occupied.Length+2*radius];
                foreach(var p in water)
                {
                    if(p.Group>=PondGroup)continue;
                    int col=Column(p.X)+radius;
                    for(int i=-radius;i<=radius;i++)
                    {
                        int rise=arc[Math.Abs(i)];
                        var band=outer[col+i]??=new List<(int,int)>();
                        int lo=p.Low-rise,hi=p.High+rise;
                        for(int n=band.Count-1;n>=0;n--)
                        {
                            var q=band[n];
                            if(q.Low>hi || q.High<lo)continue;
                            lo=Math.Min(lo,q.Low);
                            hi=Math.Max(hi,q.High);
                            band.RemoveAt(n);
                        }
                        band.Add((lo,hi));
                    }
                }
                for(int at=0;at<water.Count;at++)
                {
                    var p=water[at];
                    if(p.Group>=PondGroup)continue;
                    int apron=Math.Min(p.Low-ShelfTop,entry-p.High);
                    if(apron<=pitch*3)continue;
                    int room=Math.Min(apron-pitch*3,diameter);
                    int low=p.Low-room,high=p.High+room;
                    int col=Column(p.X)+radius;
                    for(int i=-radius;i<=radius;i++)
                    {
                        int rise=arc[Math.Abs(i)];
                        foreach(var q in outer[col+i]!)
                        {
                            if(q.Low>p.Low-rise || q.High<p.High+rise)continue;
                            low=Math.Max(low,q.Low+rise);
                            high=Math.Min(high,q.High-rise);
                            break;
                        }
                    }
                    // Let the rolling disc erode a divider between flowing
                    // channels. Reserving a third of every narrow gap leaves
                    // ruler-thin ridges along the current. Keep isolated
                    // ponds and divides wider than both banks can reach.
                    if(occupied[Column(p.X)] is { } same)
                        foreach(var q in same)
                        {
                            int above=p.Low-q.High,below=q.Low-p.High;
                            if(above>0 && (q.Group>=PondGroup || above>2*diameter))low=Math.Max(low,p.Low-above/3);
                            if(below>0 && (q.Group>=PondGroup || below>2*diameter))high=Math.Min(high,p.High+below/3);
                        }
                    water[at]=new InletReach(p.X,low,high,p.Group);
                }
            }
            RoundJunctions();
            // A wash can join two reaches of the same trunk. Coalesce the
            // intervals before cutting the surveyed terrain and its banks.
            int merged=0;
            for(int j=0;j<trunkEnd;j++)
            {
                var aft=water[j];
                if(merged>0 && water[merged-1].X==aft.X && water[merged-1].Low<=aft.High)
                {
                    var fore=water[merged-1];
                    water[merged-1]=new InletReach(aft.X,Math.Min(aft.Low,fore.Low),Math.Max(aft.High,fore.High),MainReach);
                }
                else water[merged++]=aft;
            }
            water.RemoveRange(merged,trunkEnd-merged);
            // Use the full topographic divide when choosing courses.
            // Otherwise a distant return can send the entire inland
            // network down a different valley. End only the exposed
            // headwaters and omit a pool if it meets an outer bank.
            int limit=LandMargin-ReliefCollar-shoulder-pitch/2;
            int output=merged;
            var kept=new (int First,int End)[parents.Count];
            bool Connected(int parent,InletReach mouth)
            {
                if(parent==MainReach)return true;
                var (first,end)=kept[parent];
                for(int i=first;i<end;i++)
                {
                    var q=water[i];
                    if(q.X==mouth.X && q.Low<=mouth.High && mouth.Low<=q.High)return true;
                }
                return false;
            }
            for(int i=merged;i<water.Count;)
            {
                int start=i,tag=water[i].Group;
                while(i<water.Count && water[i].Group==tag)i++;
                int stop=start;
                while(stop<i && Math.Abs(water[stop].X-OriginX)<=limit)stop++;
                bool pond=tag>=PondGroup;
                if(pond ? stop<i : stop-start<2 || !Connected(parents[tag],water[start]))continue;
                int first=output;
                if(stop<i)
                {
                    var arm=water.GetRange(start,stop-start);
                    Head(arm);
                    foreach(var piece in arm)water[output++]=piece;
                }
                else for(int j=start;j<i;j++)water[output++]=water[j];
                if(!pond)kept[tag]=(first,output);
            }
            water.RemoveRange(output,water.Count-output);
            reliefSurface=new ReliefGrid(ReliefSurface,LandMargin);
            BankSections(0);

            tributaries=water.ToArray();
            ReliefSurface.CutTides(this,tributaries);
            ReliefSurface.CarveSound(this,banks);
            tidal=new RidgeTileRanges(OriginX-Margin,Top,OriginX+Margin,Bottom,banks.ToArray());
            ReliefSurface.RefreshMaximum();
            SurveyCliffs();
        }

        public const float RiverTaper=30;
        public readonly struct RiverEdge
        {
            public readonly float Dry, Toe, Wet, Blend;
            internal RiverEdge(float dry,float toe,float wet,float blend)
                => (Dry,Toe,Wet,Blend)=(dry,toe,wet,blend);
        }

        // Join the existing crossing wake grid at its last row. Use the same
        // two-metre line segments as the terrain, including its half-pitch
        // guard on either side of an odd-metre terrace boundary.
        private const int RiverPitch=ReliefPitch/1000;
        // Final fourteen metres of the surveyed bank profile. Leave the
        // shared wake unchanged through the current stencil, then blend
        // both lips to the two surveyed end points before the first cut.
        private const int TransitionLength=14;
        public const int WakeEnd=DrainageStart/1000-TransitionLength;
        private const int LastReach=(BasinEnd+MaxStation)/1000+1+(int)RiverTaper;
        private RiverEdge[]? river;
        private RiverEdge[] RiverSections()
        {
            float half=SouthOutletHalf*.001f;
            const int guard=ReliefPitch/2;
            var result=new RiverEdge[2*((LastReach-WakeEnd)/RiverPitch+1)];
            float phase=WildRange(3300,0,6200)*.001f;
            int sign=WildRange(3301,0,100)==0 ? -1 : 1;
            static float Ease(float t)
            {
                t=Math.Clamp(t,0,1);
                return t*t*(3-2*t);
            }
            for(int i=0;i<result.Length;i+=2)
            {
                int z=WakeEnd+i/2*RiverPitch;
                float n=z+Station*.001f;
                float up=n-(OldNorth+guard)*.001f, down=(ShelfEntry-guard)*.001f-n;
                float turn=Ease(up/20)*Ease(down/19);
                float bend=sign*turn*(6.8f+.35f*MathF.Sin(.19f*n+phase));
                float flare=turn*(1.2f+.6f*MathF.Sin(.22f*n-phase));
                float curve=.072f*n+phase+.55f*MathF.Sin(.053f*n);
                float stream=(1-turn)*(4.8f*MathF.Sin(curve)+.34f*MathF.Cos(.21f*n))+sign*turn*1.52f;
                stream=Math.Clamp(stream,.75f-half,half-.75f);
                float width=Math.Min(half-.48f-Math.Abs(stream),
                    5.85f+1.08f*MathF.Sin(1.68f*curve-.42f)+.49f*MathF.Cos(.267f*n));
                // Match the independent southern arm at its handoff.
                float join=Ease((z-WakeEnd)/(float)TransitionLength);
                bend*=1-join;
                flare*=1-join;
                float mouth=(1-join)*Ease(((NorthEnd-guard)*.001f-n)/RiverTaper);
                // Keep the three-metre current stencil at the wake seam unchanged.
                float blend=Ease((z-WakeEnd-4)/6f)*Ease((LastReach-z)/RiverTaper);
                for(int bank=0;bank<2;bank++)
                {
                    int side=2*bank-1;
                    float dry=bend+side*(half+flare);
                    float run=mouth*Math.Max(.06f,half+flare-width-side*stream);
                    float ledge=Ease(up/14)*(.44f+.12f*MathF.Sin(.321f*n+side)+.06f*MathF.Cos(.77f*n));
                    result[i+bank]=new RiverEdge(dry,dry-side*run*ledge,dry-side*run,blend);
                }
            }
            return result;
        }

        public RiverEdge RiverAt(int side,float z)
        {
            if(z<=WakeEnd || z>=LastReach || SouthOutletHalf==0) return default;
            var rows=Volatile.Read(ref Survey.river) ?? PublishGeometry(ref Survey.river,Survey.RiverSections());
            float row=(z-WakeEnd)/RiverPitch;
            int i=(int)row;
            int index=2*i+(side>0 ? 1 : 0);
            var a=rows[index];
            var b=rows[index+2];
            float Mix(float x,float y)=>x+(y-x)*(row-i);
            return new RiverEdge(Mix(a.Dry,b.Dry),Mix(a.Toe,b.Toe),Mix(a.Wet,b.Wet),Mix(a.Blend,b.Blend));
        }

        // The physical wet edge is shared by the cut and the wake. It
        // describes water at the surface, independently of navigation.
        public bool RiverWet(int x,int y)
        {
            if(TributaryWet(x,y)) return true;
            if(SurveyedDrainage(y)) return false;
            long offset=(long)x-OriginX;
            if(y<ShelfTop || y>Bottom || SouthOutletHalf==0 || Math.Abs(offset)>=ReliefShoe) return false;
            float z=(MainY-y)*.001f;
            var west=RiverAt(-1,z);
            var east=RiverAt(1,z);
            float low=-SouthOutletHalf+west.Blend*(west.Wet*1000+SouthOutletHalf);
            float high=SouthOutletHalf+east.Blend*(east.Wet*1000-SouthOutletHalf);
            if(TributaryWet(OriginX-SouthOutletHalf,y)) low=-SouthOutletHalf;
            if(TributaryWet(OriginX+SouthOutletHalf,y)) high=SouthOutletHalf;
            return offset>=low && offset<=high;
        }
    }
}
