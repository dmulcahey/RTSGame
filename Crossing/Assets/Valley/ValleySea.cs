#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // CU-N01, FS-N01. A continuous sounding of the public basin. The current,
    // light and mirror belong to ValleyRiver. No berths, stocks or craft enter
    // this mesh. Its lifetime is the same as the surveyed bed in northTiles.
    internal static class ValleySea
    {
        private static readonly int Estuary = Shader.PropertyToID("_Estuary");
        private static readonly int BedrockFrame = Shader.PropertyToID("_BedrockFrame");
        private const int Offshore = (int)ValleyTerrain.Extent*1000;
        private const int Step = 3000;
        private const float WindX = .32f;
        internal static readonly Vector2 Bearing = new Vector2(WindX, 1).normalized;

        // Surface geometry stops at the lip even for the Lit comparison.
        // Hand the same station and mixing distance to the shared shader.
        internal static void Cut(Material river, RidgeMap map)
        {
            Shader.SetGlobalVector("_ValleyOutlet",new Vector4(RiverBanks.Outlet,
                1f/ValleyTerrain.OutletReach,map.NorthOutletHalf*.001f,map.SoundSpine*.001f));
            // Bind on every survey change, including equal-mouth replacements.
            var rock=map.Geology;
            river.SetVector(BedrockFrame,new Vector4(rock.East,rock.North,rock.Along,rock.Across));
            river.SetVector(Estuary,new Vector4((map.MainY-map.Coast.ShelfTop)*.001f,
                1000f/RidgeCoast.Slope,Bearing.x,Bearing.y));
        }

        // One common lattice in absolute survey mm for the wet surface,
        // submerged bed and land. Keep even millimetre-wide side returns.
        private static (int[] X, int[] Y) Grid(RidgeMap map,RidgeCoast coast)
        {
            // The upper shelf is only part of the new shore. Continue the
            // relief pitch across headlands and detached island contours.
            int northern=coast.Top;
            var xs = new SortedSet<int> { coast.Left, RidgeLayout.OriginX, coast.Right };
            var ys = new SortedSet<int> { coast.Top, coast.ShelfTop - RidgeCoast.Slope, coast.ShelfTop, coast.Bottom };
            if (coast.Bottom>coast.ShelfTop)
            {
                foreach (int side in new[]{-1,1})
                {
                    xs.Add(RidgeLayout.OriginX + side*coast.SideStart);
                    xs.Add(RidgeLayout.OriginX + side*coast.SideEnd);
                }
                ys.Add(RidgeLayout.MinY);
                ys.Add(RidgeLayout.SouthY-RidgeMap.ShelfEntry);
            }
            static void Mark(SortedSet<int> lines, int value, int first, int last)
            {
                lines.Add(value);
                if (value - RidgeCoast.Draft > first) lines.Add(value - RidgeCoast.Draft);
                if (value + RidgeCoast.Draft < last) lines.Add(value + RidgeCoast.Draft);
            }
            foreach (var b in coast.Land)
            {
                // These boxes also partition adjacent dry parcels.
                // Keep their endpoints but not an extra draft ring on
                // every internal seam across the full ocean mesh.
                xs.Add(b.L); xs.Add(b.R);
                ys.Add(b.T); ys.Add(b.B);
            }
            foreach (var cut in coast.Cuts)
            {
                xs.Add(cut.X); xs.Add(cut.EndX);
                ys.Add(cut.Y); ys.Add(cut.EndY);
            }
            // A wider return can now continue past the fixed river
            // toe. Include the full variable slopes on all three sides.
            xs.Add(RidgeLayout.OriginX-coast.MaximumSideEnd);
            xs.Add(RidgeLayout.OriginX+coast.MaximumSideEnd);
            ys.Add(coast.ShelfTop-coast.MaximumNorthSlope);
            int flank=ValleyTerrain.FlankLimit(map);
            xs.Add(RidgeLayout.OriginX-flank);
            xs.Add(RidgeLayout.OriginX+flank);
            // A working face retains its draft samples on the normal.
            foreach (var edge in coast.Shores)
            {
                if (edge.DX!=0) Mark(xs,edge.X,coast.Left,coast.Right);
                else Mark(ys,edge.Y,coast.Top,coast.Bottom);
            }
            // Match the inland field along the mouth and both side
            // seams. The outer station is odd, so start on the survey
            // origins and keep its clipped endpoints above.
            const int reliefPitch=RidgeMap.ReliefPitch;
            for (int r=0;r<coast.SideStart;r+=reliefPitch)
            {
                xs.Add(RidgeLayout.OriginX-r);
                xs.Add(RidgeLayout.OriginX+r);
            }
            for (int y=RidgeLayout.SouthY;y>coast.ShelfTop;y-=reliefPitch) ys.Add(y);
            for (int y=RidgeLayout.SouthY+reliefPitch;y<coast.Bottom;y+=reliefPitch) ys.Add(y);
            int[] Refine(SortedSet<int> lines,bool east)
            {
                var result = new List<int>();
                int previous = lines.Min;
                foreach (int p in lines)
                {
                    int pitch=Step;
                    // Only the curved slopes need a closer fit to the
                    // authoritative grade under the actors' feet.
                    int a=Math.Abs(previous-RidgeLayout.OriginX),b=Math.Abs(p-RidgeLayout.OriginX);
                    bool slope=east ? Math.Min(a,b)>=coast.SideStart && Math.Max(a,b)<=coast.MaximumSideEnd :
                        previous>=northern && p<=coast.ShelfTop;
                    // The shorter side run and the turn off the north
                    // collar have the greatest curvature between knots.
                    if (slope) pitch=east || p>=coast.ShelfTop-RidgeMap.ReliefCollar
                        ? RidgeMap.ReliefPitch/2 : RidgeMap.ReliefPitch;
                    int parts = (p - previous + pitch - 1) / pitch;
                    for (int j = 1; j < parts; j++) result.Add(previous + (int)((long)(p-previous)*j/parts));
                    result.Add(p);
                    previous = p;
                }
                return result.ToArray();
            }
            return (Refine(xs,true),Refine(ys,false));
        }

        // A distant cut can insert an additional column through the
        // estuary. Share the actual columns with the arriving river and
        // the last terrain triangles, including non-pitch vertices.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RidgeMap,int[]> mouths=new();
        internal static int[] MouthColumns(RidgeMap map) => mouths.GetValue(map.Survey,survey=>
        {
            int half=survey.NorthOutletHalf;
            if(half==0)return new[]{0};
            var xx=Grid(survey,survey.Coast).X;
            int west=Array.BinarySearch(xx,RidgeLayout.OriginX-half);
            int east=Array.BinarySearch(xx,RidgeLayout.OriginX+half);
            if(west<0 || east<=west)throw new InvalidOperationException("Missing surveyed estuary lip.");
            var columns=new int[east-west+1];
            for(int i=0;i<columns.Length;i++)columns[i]=xx[west+i]-RidgeLayout.OriginX;
            return columns;
        });

        // One survey bind builds one chart for the collider, the visible
        // bank and the water. Every box and cut ends on a grid line. Only
        // cells actually crossed by a diagonal need a second polygon.
        internal sealed class Chart
        {
            internal readonly int[] X,Y;
            internal readonly Shoal[,] Band;
            internal readonly bool[,] Dry;
            internal readonly List<(int A,int B,float T,float X,float Z)> Seam = new();
            private readonly Dictionary<int,(int[] Land,int[] Sea)> split = new();

            internal bool Split(int i,int j,out (int[] Land,int[] Sea) cell) =>
                split.TryGetValue(j*X.Length+i,out cell);

            internal Chart(RidgeMap map,RidgeCoast coast)
            {
                (X,Y)=Grid(map,coast);
                Band=Shoals(coast,X,Y,map);
                Dry=new bool[X.Length-1,Y.Length-1];
                foreach (var b in coast.Land)
                {
                    int l=Array.BinarySearch(X,b.L),r=Array.BinarySearch(X,b.R);
                    int t=Array.BinarySearch(Y,b.T),u=Array.BinarySearch(Y,b.B);
                    for (int i=l;i<r;i++)
                    for (int j=t;j<u;j++) Dry[i,j]=true;
                }
                // Nonnegative indices refer to the regular grid. A negative
                // index names one shared intersection on a canonical edge.
                var edges=new Dictionary<(int,int),int>();
                foreach (var cut in coast.Cuts)
                {
                    var b=cut.Bounds;
                    int l=Array.BinarySearch(X,b.L),r=Array.BinarySearch(X,b.R);
                    int t=Array.BinarySearch(Y,b.T),u=Array.BinarySearch(Y,b.B);
                    for (int i=l;i<r;i++)
                    for (int j=t;j<u;j++) Partition(cut,i,j,map.MainY,edges);
                }
            }

            private void Partition(ShoreCut cut,int i,int j,int mainY,Dictionary<(int,int),int> edges)
            {
                int width=X.Length,nw=j*width+i;
                Span<int> corners=stackalloc int[4] {nw,nw+1,nw+1+width,nw+width};
                Span<long> side=stackalloc long[4] {cut.Cross(X[i],Y[j]),cut.Cross(X[i+1],Y[j]),
                    cut.Cross(X[i+1],Y[j+1]),cut.Cross(X[i],Y[j+1])};
                bool land=false,water=false;
                for (int k=0;k<4;k++)
                {
                    land|=side[k]>0;
                    water|=side[k]<0;
                }
                if (!land || !water) { Dry[i,j]=land; return; }

                int Crossing(int a,int b,long ca,long cb)
                {
                    if (a>b) { (a,b)=(b,a); (ca,cb)=(cb,ca); }
                    if (edges.TryGetValue((a,b),out int index)) return index;
                    double t=ca/(double)(ca-cb);
                    int ax=X[a%width]-RidgeLayout.OriginX,az=mainY-Y[a/width];
                    int bx=X[b%width]-RidgeLayout.OriginX,bz=mainY-Y[b/width];
                    float x=(float)(ax+(bx-ax)*t)*.001f,z=(float)(az+(bz-az)*t)*.001f;
                    // Extremely short slivers may collapse to a corner at
                    // Unity precision. Share that corner on both faces.
                    if (x==ax*.001f && z==az*.001f) return a;
                    if (x==bx*.001f && z==bz*.001f) return b;
                    index=~Seam.Count;
                    Seam.Add((a,b,(float)t,x,z));
                    edges.Add((a,b),index);
                    return index;
                }

                // Clockwise in X east, Y south. Emit an on-line corner to
                // both polygons exactly once and split strict crossings.
                Span<int> beach=stackalloc int[5],floor=stackalloc int[5];
                int dry=0,wet=0;
                for (int k=0;k<4;k++)
                {
                    int next=(k+1)%4;
                    if (side[k]>=0) beach[dry++]=corners[k];
                    if (side[k]<=0) floor[wet++]=corners[k];
                    if (side[k]==0 || side[next]==0 || (side[k]>0)==(side[next]>0)) continue;
                    int edge=Crossing(corners[k],corners[next],side[k],side[next]);
                    beach[dry++]=edge;
                    floor[wet++]=edge;
                }
                split.Add(nw,(beach.Slice(0,dry).ToArray(),floor.Slice(0,wet).ToArray()));
            }
        }

        // Bed and water share the public sounding in survey mm. Along the
        // scenic return outside either bank, continue the last surveyed
        // profile. The visible flanks stop before the deep offshore mesh.
        internal static int Sounding(RidgeCoast coast, int x, int y) =>
            coast.Depth(Mathf.Clamp(x, coast.Left, coast.Right), Mathf.Max(y, coast.Top));

        // One strike crosses the dry beach, cut and drowned terrace. Wash
        // fine material into long curved tongues between the harder beds.
        internal static float Sediment(float x, float z)
        {
            float u = .83f*x + .56f*z, v = .83f*z - .56f*x;
            float bend = Mathf.PerlinNoise(41 + u*.022f, 39 + v*.034f);
            float seam = Mathf.PerlinNoise(21 + u*.048f, 73 + v*.089f + bend);
            float fines=.68f*bend + .32f*seam;
            // The terraces continue under the water. Scour the hard
            // ribs along strike and pool fines in their cross joints.
            // Sample in world metres, independent of chart knot count.
            float along=(RidgeCoast.RockStrike*Mathf.Abs(x)+z)*.018f;
            float across=(Mathf.Abs(x)-RidgeCoast.RockStrike*z)*.044f;
            float fold=Mathf.PerlinNoise(77+along,34+across+.91f*bend);
            fines+=.49f*(fold-.5f);
            return Mathf.SmoothStep(0, 1, (fines - .29f)*2.45f);
        }

        // A joint crosses the beach, exposed face and sea floor. Its strike
        // follows the surveyed folds, but the same cross faults do not occur
        // on opposite banks. Sample in metres, never by chart cell or edge.
        internal static float Reef(float x,float z)
        {
            float run=RidgeCoast.RockStrike*Mathf.Abs(x)+z;
            float across=Mathf.Abs(x)-RidgeCoast.RockStrike*z;
            float slip=Mathf.PerlinNoise(49+x*.091f+z*.034f,71+z*.062f-x*.038f)-.5f;
            float bed=Mathf.PerlinNoise(23+.041f*across+.83f*slip,63+.009f*run);
            return Mathf.SmoothStep(0,1,(bed+.38f*slip-.34f)/.32f);
        }

        // Integrate the public land area around each station. A straight
        // beach covers half the window, a point one quarter and a cove
        // three quarters. Contours turn through the corners independently
        // of how many boxes make up an island. The survey stays exact.
        internal struct Shoal
        {
            internal const int Radius = 27000;
            internal int Reach;
            internal float Cover, Sand;
            internal float Shelf; // Submerged shoulder depth in metres, zero outside estuaries.
            internal float Gap => (Radius - Reach)*.001f;
            private float Weight => Mathf.SmoothStep(0, 1, Reach / 8500f);
            internal Color32 Deposit => new Color(Sand, Cover, Weight, 0);

            internal float Depth(int sounding)
            {
                float depth = sounding*.001f;
                if (Reach == 0 || depth <= RidgeCoast.Draft*.001f) return depth;
                if(Shelf>0)
                {
                    // Rocks continue out as submerged spurs. Between them
                    // the flood cuts straight back to dark water. Keep a
                    // full draft and the public toe on both sides of a slot.
                    float toe=RidgeCoast.Draft*.001f;
                    float foot=Mathf.SmoothStep(0,1,(depth-toe)/1.27f);
                    float grade=Mathf.SmoothStep(0,1,(depth-toe)/(7.8f-.73f*Shelf));
                    float shelf=Mathf.Lerp(Shelf,5.33f+.57f*Shelf,grade);
                    return Mathf.Lerp(depth,Mathf.Clamp(shelf,toe+.23f,depth+1),Weight*foot);
                }
                // Preserve the surveyed toe and a full vessel draft under
                // the whole shelf. Cut a channel behind a recurved outer
                // bar, then run its ends out into the original deep bed.
                float d = (.5f-Cover)*(Radius*.004f/3) + 5.4f - 12.8f*Sand;
                float fall = Mathf.SmoothStep(0, 1, (d+1.5f)/18);
                float ridge = Mathf.SmoothStep(0, 1, 1-Mathf.Abs(d-8.1f)/4.4f);
                float deposit = RidgeCoast.Draft*.001f + .32f + .48f*(1-Sand)
                    + 5.4f*fall - ridge*(1.54f+1.13f*Sand);
                float lift = Mathf.SmoothStep(0, 1, (Gap-RidgeCoast.Draft*.001f)/2.6f);
                return Mathf.Lerp(depth, Mathf.Clamp(deposit, RidgeCoast.Draft*.001f+.24f, depth+1), Weight*lift);
            }
        }

        // Visit only strips around actual ShoreEdges. Do not include the
        // river walls, internal parcel seams or ends of the shipping chart.
        private static Shoal[,] Shoals(RidgeCoast coast, int[] xs, int[] ys, RidgeMap map)
        {
            const int radius = Shoal.Radius;
            var band = new Shoal[xs.Length,ys.Length];
            static int First(int[] axis, int p)
            {
                int i = Array.BinarySearch(axis, p);
                return i < 0 ? ~i : i;
            }
            static float Integral(int offset) => Mathf.SmoothStep(0, 1, .5f + offset*(.5f/Shoal.Radius));
            // Each cut contributes only the triangular dry portion of its
            // box. Integrate in narrow strips for the sediment weight alone.
            // Geometry, soundings and travel retain the exact boundary.
            float Cover(int x,int y)
            {
                float weight=0;
                foreach (var box in coast.Land)
                {
                    if (box.R <= x-radius || box.L >= x+radius || box.B <= y-radius || box.T >= y+radius)
                        continue;
                    weight += (Integral(box.R-x) - Integral(box.L-x))
                            * (Integral(box.B-y) - Integral(box.T-y));
                }
                foreach (var cut in coast.Cuts)
                {
                    var box=cut.Bounds;
                    if (box.R <= x-radius || box.L >= x+radius || box.B <= y-radius || box.T >= y+radius)
                        continue;
                    int dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y;
                    int start=Math.Max(box.L,x-radius),end=Math.Min(box.R,x+radius);
                    int count=1+(end-start)/Step;
                    for (int n=0;n<count;n++)
                    {
                        int a=start+(end-start)*n/count,b=start+(end-start)*(n+1)/count;
                        int at=cut.Y+(int)((long)(a+b-2*cut.X)*dy/(2*dx));
                        float part=dx>0 ? Integral(box.B-y)-Integral(at-y) : Integral(at-y)-Integral(box.T-y);
                        weight+=(Integral(b-x)-Integral(a-x))*part;
                    }
                }
                return Mathf.Clamp01(weight);
            }
            void Shore(int l,int t,int r,int b,ShoreCut? diagonal)
            {
                int first=First(ys,t-radius);
                for (int i=First(xs,l-radius); i<xs.Length && xs[i]<r+radius; i++)
                for (int j=first; j<ys.Length && ys[j]<b+radius; j++)
                {
                    int x=xs[i],y=ys[j];
                    int gap=Math.Max(Math.Max(l-x,x-r),Math.Max(t-y,y-b));
                    if (diagonal is { } cut)
                    {
                        // Chebyshev distance to a segment uses its box
                        // and the perpendicular separating axis.
                        int span=r-l+b-t;
                        gap=Math.Max(gap,(int)((Math.Abs(cut.Cross(x,y))+span-1)/span));
                    }
                    ref var s=ref band[i,j];
                    if (radius-gap<=s.Reach) continue;
                    bool fresh=s.Reach==0;
                    s.Reach=radius-gap;
                    if (!fresh) continue;
                    float wx=(x-RidgeLayout.OriginX)*.001f,wz=(map.MainY-y)*.001f;
                    s.Sand=Sediment(wx,wz);
                    s.Cover=Cover(x,y);
                    float reef=Reef(wx,wz)*(1-.51f*s.Sand);
                    s.Shelf=Mathf.Lerp(3.82f-.74f*s.Sand,RidgeCoast.Draft*.001f+.24f,reef);
                }
            }
            foreach (var edge in coast.Shores)
            {
                int ex=edge.X-edge.DY*edge.Length,ey=edge.Y+edge.DX*edge.Length;
                Shore(Math.Min(edge.X,ex),Math.Min(edge.Y,ey),Math.Max(edge.X,ex),Math.Max(edge.Y,ey),null);
            }
            foreach (var cut in coast.Cuts)
            {
                var b=cut.Bounds;
                Shore(b.L,b.T,b.R,b.B,cut);
            }
            return band;
        }

        // Distance to upwind land in the public survey. Three bearings soften
        // the boundary of a headland's lee. No camera-dependent wave switches.
        private static float Fetch(RidgeCoast coast, int x, int y, float windX)
        {
            const float open = 52000;
            float nearest = open;
            foreach (var b in coast.Land)
            {
                float end = Mathf.Min(y - b.T, (b.R - x) / windX);
                if (end <= 0) continue;
                float begin = Mathf.Max(y - b.B, (b.L - x) / windX);
                if (begin < end && begin < nearest) nearest = Mathf.Max(0, begin);
            }
            foreach (var cut in coast.Cuts)
            {
                var b=cut.Bounds;
                if (b.R<=x || b.T>=y || b.L>=x+nearest*windX || b.B<=y-nearest) continue;
                double begin=0,end=nearest;
                if (cut.ClipRay(x,y,windX,-1,ref begin,ref end) && begin<end) nearest=(float)begin;
            }
            return Mathf.SmoothStep(0, 1, nearest / open);
        }

        // The final wing row and the first cells of the drowned valley
        // share position, sounding, drift and the displacement input.
        internal static Vector4 TidalFlow(float bed,float offshoreDepth)
        {
            float depth=Mathf.Clamp(ValleyFall.Water-bed,0,offshoreDepth);
            float exposure=Mathf.SmoothStep(0,1,Mathf.InverseLerp(0,offshoreDepth,depth));
            float speed=.046f+.19f*exposure;
            return new Vector4(depth,-WindX*speed,-speed,-1-exposure);
        }

        // Match ValleySea.hlsl SeaMix for velocity alone. The shared lip
        // follows the river bed. Every offshore row has its own sounding,
        // including shoals inside the current's mixing distance.
        internal static Vector3 EstuaryFlow(int half,int x,int z,Vector3 inlet,float depth,float drift)
        {
            if(half==0)return new Vector3(depth,-WindX*drift,-drift);
            int radial=Math.Abs(x);
            if(z==0 && radial<=half)depth=inlet.x;
            float mix=Mathf.SmoothStep(0,1,Math.Max(z,radial-half)/(float)RidgeCoast.Slope);
            return new Vector3(depth,Mathf.Lerp(inlet.y,-WindX*drift,mix),Mathf.Lerp(inlet.z,-drift,mix));
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct WaterPoint
        {
            internal Vector3 Position;
            internal Vector4 Flow;
            internal WaterPoint(Vector3 p,Vector4 flow) { Position=p; Flow=flow; }
        }

        private static readonly VertexAttributeDescriptor[] WaterLayout=
        {
            new(VertexAttribute.Position,VertexAttributeFormat.Float32,3),
            new(VertexAttribute.TexCoord0,VertexAttributeFormat.Float32,4)
        };

        internal static Transform Build(Transform parent,RidgeMap map,Material river,Chart chart,
                                        RiverMirror.Footprint? footprint=null)
        {
            RidgeCoast coast=map.Coast;
            const int origin = RidgeLayout.OriginX;
            int top = coast.ShelfTop;
            int station = map.MainY - top;
            var xx=chart.X;
            var yy=chart.Y;
            var xs = new List<int>(xx.Length + 18) { -Offshore };
            var zs = new List<int>(yy.Length + 8);
            for (int d = 256000; d >= 4000; d /= 2) xs.Add(coast.Left - origin - d);
            foreach (int x in xx) xs.Add(x - origin);
            // Follow the off-chart sounds to their far, dry shoulders. The
            // same rows on both sides of the chart seam carry identical
            // displacement, including at the last partial interval.
            const int pitch=2*RidgeMap.ReliefPitch;
            int end=map.MainY-coast.Bottom;
            const int rear=(int)ValleyTerrain.DivideReach*1000;
            for(int z=-ValleyTerrain.SoundEnd*1000;z<end;z+=z<-2*rear ? 8*pitch : z<-rear ? 2*pitch : pitch)
                zs.Add(z-station);
            int spine=map.SoundSpine;
            int outlet=spine==0 ? -1 : zs.BinarySearch(RiverBanks.Outlet*1000-station);
            if(spine!=0 && outlet<1)throw new InvalidOperationException("Missing tide row at river outlet.");
            int southernRows=zs.Count+1;
            // Continue on the sparse tributary mesh at the shared row.
            int tidalLength=RidgeMap.TidalJoin-end;
            int bayRows=(tidalLength+pitch-1)/pitch;
            for (int i = yy.Length - 1; i >= 0; i--) zs.Add(top - yy[i]);
            for (int d = 4000; d <= 256000; d *= 2)
            {
                xs.Add(coast.Right - origin + d);
                zs.Add(top - coast.Top + d);
            }
            xs.Add(Offshore);
            zs.Add(Offshore-station);
            // Retain the exact survey grid. Outside it the submerged return
            // ends at the last dry flank, between the spaced ocean columns.
            void AddFlank(int offset)
            {
                if (origin + offset >= coast.Left && origin + offset <= coast.Right) return;
                int index = xs.BinarySearch(offset);
                if (index < 0) xs.Insert(~index, offset);
            }
            int flank=ValleyTerrain.FlankLimit(map);
            AddFlank(-flank);
            AddFlank(flank);
            var band=chart.Band;
            int firstX = xs.BinarySearch(xx[0] - origin);
            int lastZ = zs.BinarySearch(top - yy[0]);
            float offshoreDepth = coast.Depth(origin, coast.Top) * .001f;
            int width = xs.Count;
            // Keep every surveyed edge and every diagonal intersection. A
            // cut on a far island must not also allocate a column of water
            // beneath the entire mainland. Retain the two outer legs below
            // the mouth and full rows from the mouth to the sea horizon.
            int inland=zs.BinarySearch(0);
            int west=xs.BinarySearch(-coast.SideStart);
            int east=xs.BinarySearch(coast.SideStart);
            int omitted=east-west-1;
            int grid=checked(width*zs.Count-inland*omitted);
            int Vertex(int col,int row) => row*width+col-
                (row>=inland ? inland*omitted : (row+(col>=east ? 1 : 0))*omitted);
            // Across the two unsurveyed coves use only the swell lattice.
            // Reuse the existing edge column. Never span the river channel.
            // When the arm is dry the two tidal wings meet at X=0.
            int columns=(coast.SideStart-spine+pitch-1)/pitch;
            int southernStart=checked(grid+chart.Seam.Count);
            int wing=checked((southernRows+bayRows)*columns);
            int throatStart=checked(southernStart+2*wing);
            const int shoulder=8;
            const int through=2*shoulder+RiverBanks.OutletCells;
            int splice=checked(throatStart+(outlet+1)*(through-1));
            int total=checked(splice+2*(columns-1));
            bool lit=RiverMirror.Lit;
            long limit=ValleyMesh.SurveyBufferLimit;
            int stride=System.Runtime.InteropServices.Marshal.SizeOf<WaterPoint>()+(lit ? 3*sizeof(float) : 0);
            if(!ValleyMesh.FitsBuffer(total,stride,limit))
                throw new InvalidOperationException($"Estuary vertex buffer exceeds {limit} bytes at {total} points.");

            // Fill the final position/flow stream once. Shared intersections
            // read those same samples. Only the emitted wet indices need
            // scratch, in fixed blocks, never an index reserve for dry land.
            var expansion = new Vector3(0,1,0);
            void WriteWater(Mesh.MeshData tile)
            {
                tile.SetVertexBufferParams(total,WaterLayout);
                var points=tile.GetVertexData<WaterPoint>();
                var indices=new ValleyMesh.Blocks<int>();
                int Water(int k)=>k<0 ? grid+(~k) : Vertex(firstX+k%xx.Length,lastZ-k/xx.Length);
                for (int col = 0; col < width; col++)
                {
                    int x = xs[col] + origin;
                    float worldX = xs[col] * .001f;
                    Vector3 inlet = RiverBanks.MouthSample(map, xs[col]);
                    for (int row = col>west && col<east ? inland : 0; row < zs.Count; row++)
                    {
                        int y = top - zs[row];
                        int index = Vertex(col,row);
                        var position = new Vector3(worldX, ValleyFall.Water,
                            (station + zs[row]) * .001f);
                        // No wet triangle or interpolated shoreline sample
                        // references a vertex surrounded by four dry cells.
                        // Keep its grid position but skip all three wind rays.
                        int i=col-firstX-1,j=lastZ-row;
                        if (i>=0 && i+2<xx.Length && j>0 && j+1<yy.Length &&
                            chart.Dry[i,j] && chart.Dry[i+1,j] && chart.Dry[i,j-1] && chart.Dry[i+1,j-1])
                        {
                            points[index]=new WaterPoint(position,new Vector4(0,0,0,-1));
                            continue;
                        }
                        bool outside = x < coast.Left || x > coast.Right || y < coast.Top || y>coast.Bottom;
                        float depth = outside ? offshoreDepth
                            : band[Mathf.Clamp(col-firstX,0,xx.Length-1),lastZ-row].Depth(Sounding(coast,x,y));
                        float exposure = outside ? 1 : .25f * Fetch(coast, x, y, WindX - .26f)
                                       + .50f * Fetch(coast, x, y, WindX)
                                       + .25f * Fetch(coast, x, y, WindX + .30f);
                        float drift = .046f + .19f * exposure;
                        Vector3 flow=outside || Math.Abs(xs[col])>=coast.SideStart
                            ? new Vector3(depth,-WindX*drift,-drift)
                            : EstuaryFlow(map.NorthOutletHalf,xs[col],zs[row],inlet,depth,drift);
                        // Negative w identifies the sea. The river uses >=0
                        // standing turbulence. xyz keep its depth/velocity units.
                        // The returning headlands can continue outside
                        // the chart. Carry their actual shoals and wet
                        // contact around the turn, as on the inner wings.
                        bool apron=y>coast.Bottom && y<coast.Bottom+RidgeMap.TidalSkirt &&
                            Math.Abs(xs[col])<=ValleyTerrain.FlankLimit(map);
                        var current=apron ? Tide(ValleyTerrain.SouthernSound(map,worldX,position.z,0)) :
                            new Vector4(flow.x, flow.y, flow.z, -1 - exposure);
                        points[index]=new WaterPoint(position,current);
                        if (row == 0 || col == 0) continue;
                        // The chart is ordered north to south, this mesh in
                        // reverse. Keep only the wet side of each shared cut.
                        if (y>=top && xs[col]<=coast.SideStart && xs[col-1]>=-coast.SideStart) continue;
                        if (i>=0 && i<xx.Length-1 && j>=0 && j<yy.Length-1)
                        {
                            if (chart.Dry[i,j]) continue;
                            if (chart.Split(i,j,out var cell))
                            {
                                int root=Water(cell.Sea[0]);
                                for (int k=2;k<cell.Sea.Length;k++)
                                {
                                    int b=Water(cell.Sea[k-1]),c=Water(cell.Sea[k]);
                                    if (root==b || root==c || b==c) continue;
                                    indices.Add(root); indices.Add(b); indices.Add(c);
                                }
                                continue;
                            }
                        }
                        int a = Vertex(col-1,row-1);
                        indices.Add(a); indices.Add(index - 1); indices.Add(index);
                        indices.Add(a); indices.Add(index); indices.Add(a + 1);
                    }
                }
                for (int k=0;k<chart.Seam.Count;k++)
                {
                    var p=chart.Seam[k];
                    var position=new Vector3(p.X,ValleyFall.Water,p.Z);
                    var flow=Vector4.Lerp(points[Water(p.A)].Flow,points[Water(p.B)].Flow,p.T);
                    flow.x=0;
                    points[grid+k]=new WaterPoint(position,flow);
                }

                Vector4 Tide(float bed)=>TidalFlow(bed,offshoreDepth);
                void Inlet(int side,int border,int start)
                {
                    int At(int row,int col) => col==columns ? Vertex(border,row) : start+row*columns+col;
                    for(int row=0;row<southernRows+bayRows;row++)
                    {
                        bool mainland=row>=southernRows;
                        float z=(mainland ? end+Math.Min(tidalLength,(row-southernRows+1)*pitch)
                            : station+zs[row])*.001f;
                        for(int col=0;col<columns;col++)
                        {
                            float x=side*(spine+col*pitch)*.001f;
                            float bed=mainland || row==southernRows-1 ? map.Terrace(x,z) :
                                ValleyTerrain.SouthernSound(map,x,z,0);
                            points[At(row,col)]=new WaterPoint(new Vector3(x,ValleyFall.Water,z),Tide(bed));
                            // Inside the survey a dry shoulder separates the
                            // inlet from the return. Its independent side
                            // columns do not continue into the chart.
                            if(row==0 || mainland && col==columns-1)continue;
                            int left=side>0 ? col : col+1,right=side>0 ? col+1 : col;
                            int a=At(row-1,left),b=At(row,left),c=At(row,right),d=At(row-1,right);
                            if(row==southernRows+bayRows-1)
                            {
                                // Split only the shared edge. The 4 m swell
                                // lattice meets both 2 m drainage intervals.
                                int mid=splice+(side<0 ? 0 : columns-1)+col;
                                float mx=side*(spine+col*pitch+RidgeMap.ReliefPitch)*.001f;
                                points[mid]=new WaterPoint(new Vector3(mx,ValleyFall.Water,z),Tide(map.Terrace(mx,z)));
                                indices.Add(a); indices.Add(b); indices.Add(mid);
                                indices.Add(a); indices.Add(mid); indices.Add(c);
                            }
                            else { indices.Add(a); indices.Add(b); indices.Add(c); }
                            indices.Add(a); indices.Add(c); indices.Add(d);
                        }
                    }
                }
                Inlet(-1,west,southernStart);
                Inlet(1,east,southernStart+wing);

                // Reuse the two wing columns. Along the last row the central
                // cells match the fixed river vertex for vertex. Keep the
                // shoulders buried until the separate banks have ended.
                var run=spine==0 ? default : new RiverBanks.Run(RiverBanks.Outlet,map);
                float half=spine*.001f;
                if(spine!=0 && (run.Left<=-half || run.Right>=half || run.Right<=run.Left))
                    throw new InvalidOperationException("Invalid tidal outlet width.");
                int Throat(int row,int col) =>
                    col==0 ? southernStart+row*columns :
                    col==through ? southernStart+wing+row*columns :
                    throatStart+row*(through-1)+col-1;
                for(int col=1;spine!=0 && col<=through;col++)
                {
                    int cell=col-shoulder;
                    float x=cell<0 ? Mathf.Lerp(-half,run.Left,col/(float)shoulder) :
                        cell>RiverBanks.OutletCells ? Mathf.Lerp(run.Right,half,(col-through+shoulder)/(float)shoulder) :
                        Mathf.Lerp(run.Left,run.Right,cell/(float)RiverBanks.OutletCells);
                    bool river=cell>=0 && cell<=RiverBanks.OutletCells;
                    var flow=river ? run.Flow(x) : default;
                    for(int row=0;row<=outlet;row++)
                    {
                        int c=Throat(row,col);
                        if(col!=through)
                        {
                            float z=row==outlet ? RiverBanks.Outlet : (station+zs[row])*.001f;
                            var tide=Tide(ValleyTerrain.SouthernSound(map,x,z,0));
                            if(river)tide=Vector4.Lerp(flow,tide,ValleyTerrain.OutletSpread(z));
                            points[c]=new WaterPoint(new Vector3(x,ValleyFall.Water,z),tide);
                        }
                        if(row==0)continue;
                        int a=Throat(row-1,col-1),b=Throat(row,col-1),d=Throat(row-1,col);
                        indices.Add(a); indices.Add(b); indices.Add(c);
                        indices.Add(a); indices.Add(c); indices.Add(d);
                    }
                }
                bool wide=total>ushort.MaxValue;
                if(indices.Count%3!=0 || !ValleyMesh.FitsBuffer(indices.Count,wide ? sizeof(int) : sizeof(ushort),limit))
                    throw new InvalidOperationException($"Invalid estuary index buffer of {indices.Count} elements.");
                tile.SetIndexBufferParams(indices.Count,wide ? IndexFormat.UInt32 : IndexFormat.UInt16);
                int Element(int at)
                {
                    int value=indices[at];
                    if((uint)value>=(uint)total)
                        throw new InvalidOperationException($"Invalid estuary vertex {value} at index {at}.");
                    return value;
                }
                if(wide)
                {
                    var output=tile.GetIndexData<int>();
                    for(int i=0;i<indices.Count;i++)output[i]=Element(i);
                }
                else
                {
                    var output=tile.GetIndexData<ushort>();
                    for(int i=0;i<indices.Count;i++)output[i]=(ushort)Element(i);
                }
                if (footprint != null)
                    for (int i=0;i<indices.Count;i+=3)
                        footprint.Add(points[indices[i]].Position,points[indices[i+1]].Position,
                                      points[indices[i+2]].Position,expansion);
                tile.subMeshCount=1;
                tile.SetSubMesh(0,new SubMeshDescriptor(0,indices.Count));
            }

            GameObject? water = null;
            var mesh = new Mesh();
            try
            {
                mesh.name = "Estuary";
                var data=Mesh.AllocateWritableMeshData(1);
                bool applied=false;
                try
                {
                    WriteWater(data[0]);
                    Mesh.ApplyAndDisposeWritableMeshData(data,mesh);
                    applied=true;
                }
                finally
                {
                    if(!applied)data.Dispose();
                }
                if(lit) mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                Bounds bounds = mesh.bounds;
                bounds.Expand(expansion);
                mesh.bounds = bounds;
                mesh.UploadMeshData(true);
                water = new GameObject(mesh.name);
                water.layer = 4;
                water.transform.SetParent(parent, false);
                water.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = water.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.sharedMaterial = river;
#if UNITY_EDITOR
                ValleyMesh.BeforeTransfer?.Invoke(mesh,water);
#endif
                return water.transform;
            }
            catch
            {
                ValleyMesh.DiscardFailed(mesh,water);
                throw;
            }
        }
    }
}
