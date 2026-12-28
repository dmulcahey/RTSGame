#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // One local window per scene. The public relief survives camera movement.
    // View-dependent cuts and wear are sampled from this viewer's ground only.
    internal sealed class ValleyBlades
    {
        // A page contains 128 * 48 bytes. A patch follows four survey
        // cells. Outer fans, command shoots and inspection filaments use
        // nested prefixes of the same rooted population.
        private const int Page=128, Width=64, Middle=24, Inner=8;
        // Three rooted fans/m² in the outer ring. Spend the unused portion
        // of the fixed per-view allowance on actual meadow under the lens.
        // Each 16-shoot prefix covers all four surveyed quadrants equally.
        private const int Blades=48, CommandBlades=960, CloseBlades=3456, Triangles=3;
        private const int Group=16, MaxTriangles=933888;
        // One extra density tier fills the gap between three clumps per
        // square metre and the individual stems near the eye. Screen reach
        // doubles when linear spacing doubles at comparable coverage.
        private const int FieldBlades=CommandBlades/4;
        private const float FieldReach=2*CommandReach;
        private static readonly int FieldBand=Shader.PropertyToID("_BladeFieldBand");
        private const int Pitch=RidgeMap.ReliefPitch, Stride=Pitch*2;
        private const float Step=Stride*.001f;
        private const float Reach=206, Border=(Width/2-1)*Step, Shift=Border-(Middle/2+1)*Step;
        private const float CommandReach=(Middle/2-1)*Step, CloseReach=(Inner/2-1)*Step;
        private const int Cells=Width*Width, CloseCells=Inner*Inner;
        private const int CommandCells=Middle*Middle-CloseCells, FarCells=Cells-Middle*Middle;
        private static readonly int Window=Shader.PropertyToID("_BladeWindow");
        private static readonly int Bands=Shader.PropertyToID("_BladeBands");
        private static readonly int Roots=Shader.PropertyToID("_BladeRoots");
        private static readonly int Beds=Shader.PropertyToID("_BladeBeds");
        private static readonly int Tides=Shader.PropertyToID("_BladeTides");
        private static readonly int Scale=Shader.PropertyToID("_BladeScale");
        private static readonly int Projection=Shader.PropertyToID("_BladeProjection");

        private struct Bed
        {
            internal bool Known,Present;
            internal int Column,Row;
            internal Bounds Box;
            internal Vector4 Anchor,Corners,Tide;
        }

        private readonly Bed[] cache=new Bed[Cells];
        private readonly int[] visible=new int[FarCells], command=new int[CommandCells], close=new int[CloseCells];
        private readonly Vector4[] roots=new Vector4[Page], heights=new Vector4[Page], tides=new Vector4[Page];
        private readonly Plane[] planes=new Plane[6];
        private readonly Material paint;
        private readonly MaterialPropertyBlock block=new();
        private RidgeMap? source;
        private int submitted=-1;

        internal ValleyBlades(Material material) => paint=material;

        private static int Pages(int cells)=>(cells+Page-1)/Page;

        // Enforce the complete view before submitting the first page. One
        // forward pass, no caster, probe, reflection or persistent vertex buffer.
        private static int Require(int far,int middle,int near,int last,int frame)
        {
            if((uint)near>CloseCells || (uint)middle>CommandCells || (uint)far>FarCells || frame==last ||
               Pages(far)+Pages(middle)+Pages(near)>Pages(Cells)+1)
                throw new InvalidOperationException($"Blade window refused {far}/{middle}/{near} on {frame} after {last}.");
            return Math.Min(MaxTriangles,checked((far*Blades+middle*CommandBlades+near*CloseBlades)*Triangles));
        }

        // Keep the survey-wide, command and inspection ranges fixed. A
        // change in the number of visible cells may trim the outermost
        // prefix, but never moves another plant or changes its seed.
        private static (int Medium,int Near,float Limit) Population(int far,int middle,int near,
            bool commandDetail,bool closeDetail)
        {
            if(!commandDetail || middle+near==0) return (Blades,Blades,Blades);
            int room=MaxTriangles/Triangles-far*Blades;
            int shared=middle+near;
            float end=Math.Min(CommandBlades,room/(float)shared);
            int medium=Group*((int)end/Group);
            if(medium<Blades) throw new InvalidOperationException("Incomplete meadow prefix.");
            int finest=medium;
            if(near>0 && closeDetail && medium==CommandBlades)
            {
                end=Math.Min(CloseBlades,(room-middle*medium)/(float)near);
                finest=Group*((int)end/Group);
            }
            return (medium,finest,end);
        }

        // A stable partition puts far beds which can still resolve a grass
        // drift in the first pages. Round up to a page boundary so the extra
        // detail never adds a submission. Leave close inspection and the
        // whole distant field intact even if no triangles remain for infill.
        private static (int Beds,int Prefix,float End) Field(int far,int fringe,int committed)
        {
            if((uint)fringe>(uint)far || committed>MaxTriangles || committed<0)
                throw new InvalidOperationException("Invalid meadow infill.");
            if(fringe==0) return (0,Blades,FieldBlades);
            int beds=Math.Min(far,Pages(fringe)*Page);
            float end=Math.Min(FieldBlades,Blades+(MaxTriangles-committed)/(float)(Triangles*beds));
            return (beds,Group*((int)end/Group),end);
        }

        // Two signed relief deltas per float, offset binary, four mm steps.
        // Decode in full precision before barycentric interpolation. Never
        // extrapolate across a cliff whose grade cannot be represented.
        private const int Quantum=4, Bias=2048;
        private static int Delta(int height,int origin) =>
            Bias+(height-origin+(height>=origin ? Quantum/2 : -Quantum/2))/Quantum;
        private static float Pair(int a,int b) => a+b*(2*Bias);

        // Four five-bit public canopy grades leave one independent wet-cut
        // bit per survey cell. No occupancy or cleared route enters the cache.
        private static uint Opening(int grass,int canopy) =>
            (uint)((Math.Clamp(grass-canopy,-1000,1000)+1000)*31+1000)/2000u;

        // Public coast triangles end on an oblique cut. Interpolating
        // a dry vertex against sea level extends a false meadow over water.
        // Only mixed cells need the parcel-scale footprint test. Keep all
        // four quadrants independent, with row zero at the north edge.
        private const int Divisions=Pitch/ValleyTerrain.ParcelStep;
        private const uint Flooded=(1u<<(Divisions*Divisions))-1;
        private static uint TidalBit(int i,int j)=>1u<<(j*Divisions+i);
        private static uint TidalMask(RidgeMap map,int cx,int cy)
        {
            const int half=Pitch/2,step=ValleyTerrain.ParcelStep;
            if(cy-half>map.ShelfTop && Math.Abs(cx-RidgeLayout.OriginX)+half<map.LandMargin)
                return 0;
            var coast=map.Coast;
            if(coast.Dry(cx,cy,half,half))return 0;
            uint mask=0;
            for(int j=0;j<Divisions;j++)
            for(int i=0;i<Divisions;i++)
                if(!coast.Dry(cx-half+step*i+step/2,cy-half+step*j+step/2,step/2,step/2))
                    mask|=TidalBit(i,j);
            return mask;
        }

        // Only the static shelf owns rock contacts. Do not retain its matrices
        // here across a survey rebuild, even when the map identity is reused.
        private object? stoneAge;
        internal sealed class StoneBeds
        {
            internal readonly object Age=new();
            private const float Parcel=ValleyTerrain.ParcelStep*.001f, Bucket=2*Step;
            private readonly Dictionary<(int,int),int> heads=new();
            private readonly List<(List<Matrix4x4> matrices,ValleyStrata.Profile shape)> groups=new();
            // One link per substantial public stone, independent of its area.
            private readonly List<(int group,int index,int next,float reach)> links=new();
            private float reach;
            private static int Bin(float p)=>Mathf.FloorToInt(p/Bucket);

            // The rounded shell has a broad waist. The other cleaved forms
            // have narrower cores. Use the model frame, including the actual
            // tumble, stretch and burial, never the world-aligned draw bounds.
            private static float Core(ValleyStrata.Profile shape)=>shape switch
            {
                ValleyStrata.Profile.Ledge=>.43f,
                ValleyStrata.Profile.Split=>.37f,
                ValleyStrata.Profile.Schist=>.26f,
                ValleyStrata.Profile.Erratic=>.64f,
                _=>throw new InvalidOperationException("Unknown public stone.")
            };
            internal void Add(List<Matrix4x4> matrices,ValleyStrata.Profile shape)
            {
                int group=groups.Count;
                groups.Add((matrices,shape));
                float core=Core(shape);
                for(int i=0;i<matrices.Count;i++)
                {
                    var m=matrices[i];
                    float r=core*Mathf.Sqrt(Mathf.Max(m.m00*m.m00+m.m10*m.m10+m.m20*m.m20,
                        Mathf.Max(m.m01*m.m01+m.m11*m.m11+m.m21*m.m21,m.m02*m.m02+m.m12*m.m12+m.m22*m.m22)));
                    if(!float.IsFinite(m.m03+m.m13+m.m23) || !float.IsFinite(r) || r>Reach)
                        throw new InvalidOperationException("Unbounded public stone in the blade window.");
                    // A whole parcel cannot fit inside a smaller diameter.
                    if(r*r<.5f*Parcel*Parcel)continue;
                    var bin=(Bin(m.m03),Bin(m.m23));
                    heads.TryGetValue(bin,out int previous);
                    links.Add((group,i,previous,r));
                    heads[bin]=links.Count;
                    reach=Mathf.Max(reach,r);
                }
            }

            // Match the actual GPU diagonal and four-millimetre height decode.
            // All four corners in one convex core imply the entire root parcel
            // is inside. Keep partial edge cells for ferns and adjacent grass.
            private static bool Inside(Matrix4x4 inverse,bool rounded,float radius,float x,float z,
                ReadOnlySpan<int> h,int i,int j)
            {
                int col=Math.Min(i/Divisions,1),row=Math.Min(j/Divisions,1);
                int a=col+3*row;
                float u=i/(float)Divisions-col,v=j/(float)Divisions-row;
                float y=h[0]+Quantum*((1-Mathf.Max(u,v))*(a==0 ? 0 : h[a]-Bias)+
                    Mathf.Max(0,u-v)*(h[a+1]-Bias)+Mathf.Max(0,v-u)*(h[a+3]-Bias)+Mathf.Min(u,v)*(h[a+4]-Bias));
                var p=inverse.MultiplyPoint3x4(new Vector3(x+Parcel*i,y*.001f,z-Parcel*j));
                // The detailed and command erratics share this inscribed
                // cylinder. The last distant proxy cuts its corners closer.
                return rounded ? Mathf.Abs(p.y)<.27f && p.x*p.x+p.z*p.z<.58f*.58f :
                    p.sqrMagnitude<radius*radius;
            }

            internal ulong Mask(float x,float z,ReadOnlySpan<int> h)
            {
                ulong bits=0;
                int x0=Bin(x-reach),x1=Bin(x+Step+reach),z0=Bin(z-Step-reach),z1=Bin(z+reach);
                for(int v=z0;v<=z1;v++)
                for(int u=x0;u<=x1;u++)
                {
                    if(!heads.TryGetValue((u,v),out int link))continue;
                    while(link!=0)
                    {
                        var entry=links[link-1];
                        link=entry.next;
                        var group=groups[entry.group];
                        var pose=group.matrices[entry.index];
                        float r=entry.reach,dx=pose.m03-x,dz=z-pose.m23;
                        if(dx+r<Parcel || dx-r>Step-Parcel || dz+r<Parcel || dz-r>Step-Parcel)continue;
                        if(!(pose.determinant>0))continue;
                        var inverse=pose.inverse;
                        bool rounded=group.shape==ValleyStrata.Profile.Erratic;
                        float core=Core(group.shape);
                        int xMin=Math.Max(0,Mathf.CeilToInt((dx-r)/Parcel));
                        int zMin=Math.Max(0,Mathf.CeilToInt((dz-r)/Parcel));
                        int xMax=Math.Min(Divisions*2,Mathf.FloorToInt((dx+r)/Parcel));
                        int zMax=Math.Min(Divisions*2,Mathf.FloorToInt((dz+r)/Parcel));
                        for(int j=zMin;j<zMax;j++)
                        for(int i=xMin;i<xMax;i++)
                        {
                            int q=i/Divisions+2*(j/Divisions);
                            ulong bit=(ulong)TidalBit(i%Divisions,j%Divisions)<<(16*q);
                            if((bits&bit)!=0)continue;
                            if(Inside(inverse,rounded,core,x,z,h,i,j) && Inside(inverse,rounded,core,x,z,h,i+1,j) &&
                               Inside(inverse,rounded,core,x,z,h,i,j+1) && Inside(inverse,rounded,core,x,z,h,i+1,j+1))
                                bits|=bit;
                        }
                    }
                }
                return bits;
            }
        }

#if UNITY_EDITOR
        internal static void CheckSubmissionBudget()
        {
            // The outer and inner rings must retain all their slots,
            // even with the optical focus at an extreme cache offset.
            void CheckWindow(float offset,float far)
            {
                if(offset+Middle*Step/2>Width*Step/2 || Border>=(Width/2)*Step ||
                   CommandReach>=(Middle/2)*Step || CloseReach>=(Inner/2)*Step ||
                   far<=150 || Width!=(Width & -Width))
                    throw new InvalidOperationException("Invalid meadow transition.");
            }
            CheckWindow(Shift,Reach);
            // Four shoots per surveyed cell, four cells per group. A
            // partial group would put more grass on one side.
            void CheckPrefix(int count,int previous)
            {
                if(count<=previous || count%16!=0)
                    throw new InvalidOperationException("Uneven grass population.");
            }
            CheckPrefix(Blades,0);
            CheckPrefix(FieldBlades,Blades);
            CheckPrefix(CommandBlades,FieldBlades);
            CheckPrefix(CloseBlades,CommandBlades);
            int peak=Require(FarCells,CommandCells,CloseCells,1,2);
            if(peak!=MaxTriangles || Require(0,0,0,1,2)!=0)
                throw new InvalidOperationException("Incorrect blade census.");
            // Population is monotone within each close/command prefix.
            // Exercise full outer occupancy and the exact point where
            // detail starts competing for the shared triangle allowance.
            for(int near=0;near<=CloseCells;near++)
            for(int middle=0;middle<=CommandCells;middle++)
            {
                var (shared,finest,_)=Population(FarCells,middle,near,true,true);
                if(shared%Group!=0 || finest%Group!=0 || shared<Blades || shared>CommandBlades ||
                   finest<shared || finest>CloseBlades ||
                   (FarCells*Blades+middle*shared+near*finest)*Triangles>MaxTriangles)
                    throw new InvalidOperationException("Uneven or unbounded meadow prefix.");
            }
            if(Population(0,1,1,true,true).Near!=CloseBlades ||
               Population(0,1,1,true,false).Near!=CommandBlades ||
               Population(1,1,1,false,false).Near!=Blades)
                throw new InvalidOperationException("Missing meadow detail.");
            // One partial page, a boundary crossing, a final short page
            // and a fully spent view each have to respect both limits.
            foreach(int far in new[]{1,Page,Page+1,FarCells})
            foreach(int fringe in new[]{0,1,Math.Min(Page,far),Math.Min(Page+1,far),far})
            foreach(int committed in new[]{far*Blades*Triangles,MaxTriangles-1,MaxTriangles})
            {
                var extra=Field(far,fringe,committed);
                if(extra.Beds<fringe || extra.Beds>far || extra.Prefix<Blades ||
                   extra.Prefix>FieldBlades || extra.Prefix%Group!=0 ||
                   Pages(extra.Beds)+Pages(far-extra.Beds)!=Pages(far) ||
                   committed+extra.Beds*(extra.Prefix-Blades)*Triangles>MaxTriangles)
                    throw new InvalidOperationException("Out of bounds meadow infill.");
            }
            if(Field(1,1,Blades*Triangles).Prefix!=FieldBlades || Field(1,1,MaxTriangles).Prefix!=Blades)
                throw new InvalidOperationException("Missing or unbounded meadow infill.");
            bool refused=false;
            try { Field(Page,Page+1,0); } catch(InvalidOperationException) { refused=true; }
            if(!refused) throw new InvalidOperationException("Invalid meadow partition accepted.");
            void Reject(int far,int middle,int near,int frame)
            {
                try { Require(far,middle,near,1,frame); }
                catch(InvalidOperationException) { return; }
                throw new InvalidOperationException("Unbounded blade submission.");
            }
            Reject(FarCells+1,0,0,2);
            Reject(0,CommandCells+1,0,2);
            Reject(0,0,CloseCells+1,2);
            Reject(1,0,0,1);
            Reject(-1,0,0,2);
            // One grounded public boulder removes exactly four full parcels
            // across the quadrant seams. A floating, narrow, singular or
            // partial contact must never cut a hole in the neighbouring turf.
            ulong RockMask(Vector3 p,Vector3 s)
            {
                var stones=new StoneBeds();
                stones.Add(new List<Matrix4x4> {Matrix4x4.TRS(p,Quaternion.identity,s)},ValleyStrata.Profile.Erratic);
                var h=new int[9];
                Array.Fill(h,Bias,1,8);
                return stones.Mask(-2,2,h);
            }
            var full=new Vector3(1.3f,1,1.3f);
            if(RockMask(Vector3.zero,full)!=0x0001000810008000ul ||
               RockMask(Vector3.up,full)!=0 || RockMask(Vector3.zero,Vector3.one)!=0 ||
               RockMask(Vector3.zero,new Vector3(2,0,2))!=0 ||
               RockMask(Vector3.zero,Vector3.one*.1f)!=0)
                throw new InvalidOperationException("Invalid blade contact with public stone.");
            int max=2*Bias-1;
            if(Divisions!=4 || Divisions*ValleyTerrain.ParcelStep!=Pitch ||
               ValleyTerrain.ParcelStep%2!=0 || (uint)(float)TidalBit(3,3)!=0x8000u || Flooded!=0xffffu)
                throw new InvalidOperationException("Grass shore footprint does not match the shader.");
            if(Opening(0,1000)!=0 || Opening(1000,0)!=31 || (uint)Pair(max,max)!=0x00ffffffu ||
               Delta(-Bias*Quantum,0)!=0 || Delta((Bias-1)*Quantum,0)!=max ||
               Delta(Bias*Quantum,0)<=max || Delta(-(Bias+1)*Quantum,0)>=0)
                throw new InvalidOperationException("Grass relief exceeds the packed survey range.");
        }
#endif

        private static Bed Sample(RidgeMap map,int col,int row,int left,int top,StoneBeds? stones)
        {
            var bed=new Bed { Known=true,Column=col,Row=row };
            int x=left+col*Stride,y=top+row*Stride;
            if(!map.Contains(x+Pitch,y+Pitch,Pitch)) return bed;
            Span<int> h=stackalloc int[9];
            int low=int.MaxValue,high=int.MinValue;
            for(int j=0;j<3;j++)
            for(int i=0;i<3;i++)
            {
                int value=map.Grade(x+i*Pitch,y+j*Pitch);
                h[j*3+i]=value;
                low=Math.Min(low,value); high=Math.Max(high,value);
            }
            if(high<=RidgeCoast.Water) return bed;
            // Dry fragments end at BankHeight. Extend that bearing only
            // for interpolation, then clip the actual roots to dry ground.
            if(low<=RidgeCoast.Water && (y<=map.ShelfTop ||
                Math.Abs(x+Pitch-RidgeLayout.OriginX)+Pitch>=map.LandMargin))
            {
                for(int j=0;j<3;j++)
                for(int i=0;i<3;i++)
                {
                    int u=x+i*Pitch,v=y+j*Pitch;
                    if(h[j*3+i]!=RidgeCoast.Water ||
                       (v>map.ShelfTop && Math.Abs(u-RidgeLayout.OriginX)<map.LandMargin) ||
                       !map.Coast.Wet(u,v))continue;
                    h[j*3+i]=RidgeCoast.BankHeight;
                    high=Math.Max(high,RidgeCoast.BankHeight);
                }
            }
            if(high-low>(Bias-1)*Quantum) return bed;
            int origin=h[0];
            for(int i=1;i<h.Length;i++) h[i]=Delta(h[i],origin);
            float wx=(x-RidgeLayout.OriginX)*.001f,wz=(map.MainY-y)*.001f;
            ulong rock=stones?.Mask(wx,wz,h)??0;
            uint climate=0;
            for(int i=0;i<4;i++)
            {
                int u=x+(i&1)*Stride,v=y+(i>>1)*Stride;
                climate|=Opening(map.MeadowLight(u,v),map.WoodlandDensity(u,v))<<(5*i);
                int cx=(u+x+Pitch)/2,cy=(v+y+Pitch)/2;
                // A river sheet can still override an inland hillside.
                uint tide=TidalMask(map,cx,cy)|(uint)((rock>>(16*i))&Flooded);
                bed.Tide[i]=tide;
                if(tide==Flooded || map.RiverWet(cx,cy) && map.Grade(cx,cy)>RidgeCoast.Water)
                    climate|=1u<<(20+i);
            }
            bed.Present=true;
            bed.Corners=new Vector4(Pair(h[1],h[2]),Pair(h[3],h[4]),Pair(h[5],h[6]),Pair(h[7],h[8]));
            bed.Anchor=new Vector4(wx,wz,climate,origin*.001f);
            // The 96 mm frond and curved midrib follow the local tangent.
            // Allow for lean, petals, the planted root and grade quantization.
            bed.Box.SetMinMax(new Vector3(wx-1.25f,low*.001f-.34f,wz-Step-1.25f),
                              new Vector3(wx+Step+1.25f,high*.001f+2.4f,wz+1.25f));
            return bed;
        }

        internal void Draw(RidgeMap layout,Material ground,Camera lens,int layer,StoneBeds? stones)
        {
            if((uint)layer>=32 || lens.cameraType==CameraType.Reflection || lens.cameraType==CameraType.Preview)
                throw new InvalidOperationException("Grass requires a viewer camera.");
            if((lens.cullingMask & (1<<layer))==0) return;
            var map=layout.Survey;
            if(source!=map || stoneAge!=stones?.Age)
            {
                Array.Clear(cache,0,cache.Length);
                source=map;
                stoneAge=stones?.Age;
            }
            Vector3 eye=lens.transform.position;
            // Null census cameras may intentionally have no render target.
            // Their counts include every selected blade before GPU taper.
            bool dry=SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null;
            float focal=dry ? 0 : .5f*lens.scaledPixelHeight*Mathf.Abs(lens.nonJitteredProjectionMatrix.m11);
            if(!float.IsFinite(eye.sqrMagnitude) || !float.IsFinite(focal) || (!dry && focal<=0))
                throw new InvalidOperationException("Invalid grass projection.");
            GeometryUtility.CalculateFrustumPlanes(lens.nonJitteredProjectionMatrix*lens.worldToCameraMatrix,planes);
            int left=RidgeLayout.OriginX-map.LandMargin-Pitch/2,top=map.ShelfTop-Pitch/2;
            // Aim the bounded cache down the optical axis. A 125 m bank
            // view has no terrain within the inspection sphere of the eye.
            // Move the window continuously but never move its survey grid.
            int east=Mathf.FloorToInt((eye.x-(left-RidgeLayout.OriginX)*.001f)/Step);
            int south=Mathf.FloorToInt(((map.MainY-top)*.001f-eye.z)/Step);
            Vector3 direction=lens.transform.forward;
            float depth=Mathf.Clamp((eye.y-ValleyFall.Water)/Mathf.Max(.08f,-direction.y),0,Reach);
            float centreX=eye.x+Mathf.Clamp(depth*direction.x,-Shift,Shift);
            float centreZ=eye.z+Mathf.Clamp(depth*direction.z,-Shift,Shift);
            int focusX=Mathf.FloorToInt((centreX-(left-RidgeLayout.OriginX)*.001f)/Step);
            int focusY=Mathf.FloorToInt(((map.MainY-top)*.001f-centreZ)/Step);
            int count=0,middle=0,near=0,fringe=0;
            bool resolvedCommand=false,resolvedClose=false,resolvedField=false;
            for(int j=-Width/2;j<Width/2;j++)
            for(int i=-Width/2;i<Width/2;i++)
            {
                int col=focusX+i,row=focusY+j;
                int index=(row & (Width-1))*Width+(col & (Width-1));
                ref Bed patch=ref cache[index];
                if(!patch.Known || patch.Column!=col || patch.Row!=row)
                    patch=Sample(map,col,row,left,top,stones);
                if(!patch.Present || !GeometryUtility.TestPlanesAABB(planes,patch.Box)) continue;
                float distance=patch.Box.SqrDistance(eye);
                if(distance>=Reach*Reach) continue;
                int dx=col-east,dz=row-south;
                if(dx>=-Inner/2 && dx<Inner/2 && dz>=-Inner/2 && dz<Inner/2)
                {
                    close[near++]=index;
                    resolvedClose|=distance<CloseReach*CloseReach;
                }
                else if(dx>=-Middle/2 && dx<Middle/2 && dz>=-Middle/2 && dz<Middle/2)
                    command[middle++]=index;
                else
                {
                    if(distance<FieldReach*FieldReach)
                    {
                        if(fringe<count) visible[count]=visible[fringe];
                        visible[fringe++]=index;
                    }
                    else visible[count]=index;
                    count++;
                }
                resolvedCommand|=distance<CommandReach*CommandReach;
                resolvedField|=distance<FieldReach*FieldReach;
            }

            int frame=Time.frameCount;
            Require(count,middle,near,dry ? frame-1 : submitted,frame);
            var (medium,finest,density)=Population(count,middle,near,resolvedField,resolvedClose);
            if(!resolvedCommand)
            {
                medium=finest=Math.Min(medium,FieldBlades);
                density=Math.Min(density,FieldBlades);
            }
            int triangles=checked((count*Blades+middle*medium+near*finest)*Triangles);
            var field=Field(count,fringe,triangles);
            triangles=checked(triangles+field.Beds*(field.Prefix-Blades)*Triangles);
            if(triangles>MaxTriangles || Pages(field.Beds)+Pages(count-field.Beds)!=Pages(count))
                throw new InvalidOperationException("Excessive meadow geometry.");
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            Debug.Log($"BLADE VIEW cells={count+middle+near} near={near} pages={Pages(count)+Pages(middle)+Pages(near)} triangles={triangles} dry={dry} outer={count} command={middle} tiers={Blades}/{medium}/{finest} stride={Step} extra={field.Beds}/{field.Prefix}");
#endif
            if(triangles==0 || dry) return;
            if(!paint.shader.isSupported || paint.passCount!=1 || paint.shader.name!="Crossing/ValleyBlades")
                throw new InvalidOperationException("The single grass pass was not loaded.");
            block.Clear();
            uint seed=ValleyTerrain.PlantMix(unchecked((uint)map.Dress(0)),map.Dress(1));
            block.SetVector(Scale,new Vector4(Step,ValleyFall.Water,Reach,CloseReach));
            block.SetVector(Projection,new Vector4(focal,lens.orthographic ? 1 : 0,Blades,CommandBlades));
            block.SetVector(FieldBand,new Vector4(FieldBlades,FieldReach,field.End,0));
            block.SetVector(Window,new Vector4(centreX,centreZ,Border,CommandReach));
            block.SetVector(Bands,new Vector4(Quantum*.001f,Bias,seed&0x00ffffffu,density));
            void Map(string id)
            {
                if(!(ground.GetTexture(id) is Texture texture) || !texture)
                    throw new InvalidOperationException("Missing viewer ground input "+id);
                block.SetTexture(id,texture);
            }
            Map("_Habitat"); Map("_BankFloor");
            if(ground.GetVector("_FootingGrid").w>0) Map("_FootingCuts");
            if(ground.GetVector("_WearGrid").z>0) { Map("_WearCells"); Map("_WearPatches"); }
            block.SetVector("_RouteExtent",ground.GetVector("_RouteExtent"));
            block.SetFloat("_ParcelDepth",ground.GetFloat("_ParcelDepth"));
            block.SetVector("_BankArea",ground.GetVector("_BankArea"));
            // The field and its rooted stems must follow the same public
            // bedding on both shores, including after a fresh generation.
            block.SetVector("_BedrockFrame",ground.GetVector("_BedrockFrame"));
            block.SetVector("_FootingGrid",ground.GetVector("_FootingGrid"));
            block.SetVector("_FootingShape",ground.GetVector("_FootingShape"));
            block.SetVector("_WearGrid",ground.GetVector("_WearGrid"));
            var settings=new RenderParams(paint)
            {
                camera=lens,layer=layer,matProps=block,shadowCastingMode=ShadowCastingMode.Off,
                receiveShadows=true,lightProbeUsage=LightProbeUsage.Off,reflectionProbeUsage=ReflectionProbeUsage.Off,
                motionVectorMode=MotionVectorGenerationMode.Camera
            };
            submitted=frame;
            Emit(settings,visible,count,Blades,field.Beds,field.Prefix);
            Emit(settings,command,middle,medium);
            Emit(settings,close,near,finest);
        }

        private void Emit(RenderParams settings,int[] selected,int count,int blades,int richBeds=0,int richBlades=0)
        {
            for(int first=0;first<count;first+=Page)
            {
                int n=Math.Min(count-first,Page);
                var bounds=cache[selected[first]].Box;
                for(int i=0;i<n;i++)
                {
                    ref Bed bed=ref cache[selected[first+i]];
                    bounds.Encapsulate(bed.Box);
                    roots[i]=bed.Anchor;
                    heights[i]=bed.Corners;
                    tides[i]=bed.Tide;
                }
                block.SetVectorArray(Roots,roots);
                block.SetVectorArray(Beds,heights);
                block.SetVectorArray(Tides,tides);
                settings.worldBounds=bounds;
                int tier=first<richBeds ? richBlades : blades;
                Graphics.RenderPrimitives(settings,MeshTopology.Triangles,tier*Triangles*3,n);
            }
        }
    }

    internal sealed partial class RidgePlanting
    {
        // Only AddStrata carries this exact public terrain level set. A
        // similarly named kit, resource or transient instance never qualifies.
        // The completed shelf is published after these immutable poses.
        private ValleyBlades.StoneBeds? stoneBeds;
        internal ValleyBlades.StoneBeds? BladeStones(ValleyStrata? strata)
        {
            if(strata==null)return null;
            if(stoneBeds!=null)return stoneBeds;
            var result=new ValleyBlades.StoneBeds();
            foreach(var entry in stands)
            {
                var levels=entry.Key.strata;
                if(levels==null || entry.Key.key!=RidgeCollectors.Spill)continue;
                int index=Array.IndexOf(strata.Levels,levels);
                if(index>=0)result.Add(entry.Value.Matrices,(ValleyStrata.Profile)index);
            }
            return stoneBeds=result;
        }
    }
}
