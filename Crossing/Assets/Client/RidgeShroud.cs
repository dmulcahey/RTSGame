#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // R is currently exposed, G is unknown. Remembered cells have neither
    // bit. A temporary aperture never becomes part of the survey history.
    internal static class RidgeSurveyMask
    {
        internal static readonly Color32 Unknown=new Color32(13,24,36,255);
        internal static readonly Color32 Remembered=new Color32(20,39,61,146);
        internal static readonly Color32 ClearCell=new Color32(20,39,61,0);

        // The broadest shroud lookup blends levels 2 and 3. Halve evenly
        // through those levels. Odd reductions displaced a bank by metres on
        // a 395 x 355 survey. Only storage grows, never the survey itself.
        private const int MipBlock=1<<3;
        internal static int Aligned(int cells) => (cells+MipBlock-1)/MipBlock*MipBlock;
        internal static Vector4 Grid(int width,int height) =>
            new Vector4((float)width/Aligned(width),(float)height/Aligned(height),width,height);

        // Extend the clamp border at the positive ends. Fill every texel,
        // including on a seat change, before unlocking the native buffer.
        internal static void Pack(ReadOnlySpan<byte> image,ReadOnlySpan<byte> seen,int width,Span<byte> coverage)
        {
            int pitch=2*Aligned(width),offset=0;
            for(int start=0;start<image.Length;start+=width)
            {
                var row=coverage.Slice(offset,pitch);
                Encode(image.Slice(start,width),seen.Slice(start,width),row);
                for(int k=2*width;k<pitch;k+=2)
                {
                    row[k]=row[k-2];
                    row[k+1]=row[k-1];
                }
                offset+=pitch;
            }
            var last=coverage.Slice(offset-pitch,pitch);
            for(;offset<coverage.Length;offset+=pitch) last.CopyTo(coverage.Slice(offset,pitch));
        }

        internal static void Encode(ReadOnlySpan<byte> image,ReadOnlySpan<byte> seen,Span<byte> coverage)
        {
            for (int i=0;i<image.Length;i++)
            {
                coverage[2*i]=image[i];
                coverage[2*i+1]=UnknownAt(image[i],seen[i]) ? (byte)255 : (byte)0;
            }
        }

        private static bool UnknownAt(byte current,byte seen) => current==0 && seen==0;

        // Match the mandatory green-channel footprint at mip zero before
        // transient contact cutouts. A sampled cell can be known yet the
        // bank at a tree's foot fully opaque. Coordinates are in cells from
        // the survey corner. Padded texels replicate the final row/column.
        internal static float UnknownWeight(ReadOnlySpan<byte> current,ReadOnlySpan<byte> seen,
            int width,int height,float x,float y)
        {
            x-=.5f;
            y-=.5f;
            int i=Mathf.FloorToInt(x), j=Mathf.FloorToInt(y);
            int a=Math.Clamp(i,0,width-1), b=Math.Clamp(i+1,0,width-1);
            int p=Math.Clamp(j,0,height-1)*width, q=Math.Clamp(j+1,0,height-1)*width;
            float ab=Mathf.LerpUnclamped(UnknownAt(current[p+a],seen[p+a]) ? 1 : 0,
                UnknownAt(current[p+b],seen[p+b]) ? 1 : 0,x-i);
            float cd=Mathf.LerpUnclamped(UnknownAt(current[q+a],seen[q+a]) ? 1 : 0,
                UnknownAt(current[q+b],seen[q+b]) ? 1 : 0,x-i);
            return Mathf.LerpUnclamped(ab,cd,y-j);
        }

        internal static void Colors(ReadOnlySpan<byte> coverage,Span<Color32> colors)
        {
            for (int i=0;i<colors.Length;i++)
                colors[i]=coverage[2*i+1]!=0 ? Unknown : coverage[2*i]!=0 ? ClearCell : Remembered;
        }
    }

    // Cosmetic footprint of this seat's observation, never a contact test.
    // Keep line tests on a coarse grid and let the river's existing depth
    // texture and turbulent spray noise supply the detail at screen scale.
    internal sealed class RidgeShroud : IDisposable
    {
        internal const int Cell = RidgeExploration.Cell;
        private readonly Material mist = new Material(Resources.Load<Shader>("Valley/RidgeShroud"));
        internal int ExposureQueue => mist.renderQueue + 1;
        // Every selected lens receives its own immutable exploration cut.
        // Neither remembered markers nor the overlay carry selectable actors.
        internal struct Footprint
        {
            internal int X,Y,LastSeenTick,ObservedOwnerSeat;
            internal Hull Kind;
            internal bool Known,VisibleNow;
        }

        private sealed class Survey
        {
            internal byte[] Seen=Array.Empty<byte>(), Sight=Array.Empty<byte>();
            // Keep at most one additional grid of local observer results.
            // Consecutive samples usually have the same observer order. A
            // different slot or an exhausted grid only costs a fresh test.
            private byte[] cells=Array.Empty<byte>();
            private readonly List<(int X,int Y,int Radius,bool Elevated,int Start)> windows=new();
            private int used,slot;
            internal int HighSight;
            private bool free;
            private readonly List<RidgeSite> walls=new();
            // Live allocation is only an initial size. Private last-seen
            // buildings grow independently with the authorized report.
            private Dictionary<int,Footprint> prior=new(RidgeCapacity.Render.SiteCapacity),
                next=new(RidgeCapacity.Render.SiteCapacity);
            internal readonly List<Footprint> Buildings=new(RidgeCapacity.Render.SiteCapacity);
            internal int Last=-1, Sample=-1, Revision, Phase, Fit;
            internal ulong Cleared;
            internal bool Linked;
            internal DuelView? Perspective;
            // A mutable drafting report can change its layout in place.
            // Retain the immutable geometry that supplied this sight sample.
            internal RidgeMap? SampleGround;

            // A slot can move or be rebuilt between two observations without
            // changing its open bit. Sight follows both actual landings.
            internal bool SameGround(RidgeMap map)
            {
                var before=SampleGround;
                if(ReferenceEquals(before,map)) return true;
                if(before==null || !map.SameDeposits(before) || !map.SameCuts(before) ||
                    map.OpenMask!=before.OpenMask || map.BuiltMask!=before.BuiltMask ||
                    map.CableMask!=before.CableMask || map.SpanCount!=before.SpanCount) return false;
                for(int i=0;i<map.SpanCount;i++)
                    if(map.SpanNearY(i)!=before.SpanNearY(i) || map.SpanFarY(i)!=before.SpanFarY(i)) return false;
                return true;
            }

            internal void Reset(int size,bool keepSources=false)
            {
                Last=Sample=-1;
                Perspective=null;
                SampleGround=null;
                windows.Clear();
                walls.Clear();
                if(!keepSources) Sources.Clear();
                if(Seen.Length!=size) { Seen=new byte[size]; Sight=new byte[size]; cells=new byte[size]; }
                else
                {
                    Array.Clear(Seen,0,size);
                    Array.Clear(Sight,0,size);
                }
                prior.Clear();
                next.Clear();
                Buildings.Clear();
            }

            // Keep the exact, seat-authorized sample inputs. A digest cannot
            // stand in for observer membership, optics or a rotated wall.
            internal readonly List<RidgeVision.Source> Sources=new();

            internal bool RefreshSources(DuelView v,int left,int bottom)
            {
                int count=0;
                bool changed=false;
                var observers=new RidgeVision.Observers(v);
                while(observers.Next(out var source))
                {
                    if(count==Sources.Count)
                    {
                        Sources.Add(source);
                        changed=true;
                    }
                    else
                    {
                        var old=Sources[count];
                        if(!changed && (old.Id!=source.Id || old.Radius!=source.Radius ||
                            old.Elevated!=source.Elevated || old.Deployed!=source.Deployed ||
                            (old.X-left)/Cell!=(source.X-left)/Cell || (bottom-old.Y)/Cell!=(bottom-source.Y)/Cell))
                            changed=true;
                        Sources[count]=source;
                    }
                    count++;
                }
                if(count==Sources.Count) return changed;
                Sources.RemoveRange(count,Sources.Count-count);
                return true;
            }

            private bool Covered(DuelView v,int x,int y)
            {
                foreach(var observer in Sources)
                    if(observer.Covers(v,x,y)) return true;
                return false;
            }

            internal bool SameWalls(RidgeMap map)
            {
                if(free!=map.FreePlacement || walls.Count!=map.Structures.Length) return false;
                for(int i=0;i<walls.Count;i++) if(!walls[i].SameOccupancy(map.Structures[i])) return false;
                return true;
            }

            internal void BeginSample(DuelView v,bool sameWalls)
            {
                var map=v.Layout;
                used=slot=0;
                if(sameWalls && Cleared==map.ClearedMask &&
                    HighSight==v.Config.HighSight) return;
                windows.Clear();
                free=map.FreePlacement;
                HighSight=v.Config.HighSight;
                walls.Clear();
                walls.AddRange(map.Structures);
            }

            internal Span<byte> Window(int x,int y,int radius,bool elevated,int bound)
            {
                // Fixed stride per radius. Clipping or moving a preceding
                // source by one millimetre cannot shift later windows.
                int side=2*bound/Cell+2;
                int count=side*side;
                if(count>cells.Length-used) return default;
                var key=(x,y,radius,elevated,used);
                var result=cells.AsSpan(used,count);
                if(slot==windows.Count || windows[slot]!=key)
                {
                    result.Clear();
                    if(slot==windows.Count) windows.Add(key);
                    else windows[slot]=key;
                }
                slot++;
                used+=count;
                return result;
            }

            internal void EndSample()
            {
                if(slot<windows.Count) windows.RemoveRange(slot,windows.Count-slot);
            }

            internal void Record(DuelView v)
            {
                Buildings.Clear();
                next.Clear();
                if(v.Exploration is RidgeExploration cut)
                {
                    prior.Clear();
                    foreach(var site in cut.Buildings)
                        Buildings.Add(new Footprint { Known=true,VisibleNow=site.VisibleNow,
                            LastSeenTick=site.VisibleNow ? v.Tick : site.LastSeenTick,X=site.X,Y=site.Y,Kind=site.Kind,ObservedOwnerSeat=site.ObservedOwnerSeat });
                    Last=v.Tick;
                    return;
                }
                // A standalone network packet supplies current contacts and
                // its own reported structures without a local match timeline.
                foreach(var c in v.Contacts)
                    if(c.Seat!=v.Seat && c.Health>0 && !RidgeStats.Mobile(c.Kind))
                    {
                        var p=RidgeFleetView.FootprintCentre(v.Layout,c);
                        next[c.Id]=new Footprint
                        {
                            Known=true,VisibleNow=true,LastSeenTick=v.Tick,X=p.X,Y=p.Y,Kind=c.Kind,ObservedOwnerSeat=c.Seat
                        };
                    }
                if(v.Layout.FreePlacement)
                {
                    // Rejoin and seek get the host's authorized dates. Prior
                    // frames can be missing, reordered or from a revoked lens.
                    foreach(var site in v.KnownBuildings)
                    {
                        if(site.VisibleNow || site.ObservedOwnerSeat==v.Seat || next.ContainsKey(site.Id)) continue;
                        next[site.Id]=new Footprint
                        {
                            Known=true,LastSeenTick=site.LastSeenTick,X=site.X,Y=site.Y,Kind=site.Kind,ObservedOwnerSeat=site.ObservedOwnerSeat
                        };
                    }
                }
                else
                    foreach(var entry in prior)
                    {
                        var old=entry.Value;
                        if(next.ContainsKey(entry.Key) || Covered(v,old.X,old.Y)) continue;
                        old.VisibleNow=false;
                        next[entry.Key]=old;
                    }
                (prior,next)=(next,prior);
                foreach(var mark in prior.Values) Buildings.Add(mark);
                Last=v.Tick;
            }
        }

        private Survey[] surveys=Array.Empty<Survey>();
        private readonly RidgeMap.SurveyRays rays=new();
        private Texture2D? mask, ground, ink, bankHeight;
        private readonly Material? overlay;
        private byte[] image=Array.Empty<byte>();
        private int width,height,left,bottom;
        private RidgeMap? survey;
        private bool bound;
        private DuelView? displayed;
        internal static Color32 Unknown => RidgeSurveyMask.Unknown;
        private static readonly int Tint = Shader.PropertyToID("_Tint");
        private static readonly int Seconds = Shader.PropertyToID("_MistSeconds");

        // The nearest bilinear texel always contributes at least one
        // quarter. This shared shader invariant must close before that.
        private readonly float opaqueCoverage;

        internal RidgeShroud()
        {
            opaqueCoverage=mist.GetFloat("_OpaqueCoverage");
            if (!(opaqueCoverage>0 && opaqueCoverage<.25f))
                throw new InvalidOperationException("Invalid shroud coverage threshold.");
            mist.SetTexture("_Eddies", Resources.Load<Texture2D>("CurrentDetail"));
            overlay=CreateOverlay();
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            Debug.Log("Ridge visibility " + (overlay!=null ? "shared RG16" : "separate RGBA32 overlay"));
#endif
        }

        internal static Material? CreateOverlay()
        {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if (Environment.GetEnvironmentVariable("CROSSING_SPLIT_VISIBILITY")=="1") return null;
#endif
            var shader=Resources.Load<Shader>("Valley/RidgeSurveyOverlay");
            if (shader==null || !shader.isSupported) return null;
            var material=new Material(shader);
            // The original overlay was sRGB. Bind the palette in the same
            // working space as a sampled RGBA32 texture (alpha stays linear).
            Color Palette(Color c) => QualitySettings.activeColorSpace==ColorSpace.Linear ? c.linear : c;
            material.SetVector("_Unknown",Palette(Unknown));
            material.SetVector("_Remembered",Palette(RidgeSurveyMask.Remembered));
            material.SetVector("_ClearCell",Palette(RidgeSurveyMask.ClearCell));
            return material;
        }

        // The exploration cells are two metres apart. Interpolating their
        // centres across a folded crest can put the real slope above the
        // silhouette threshold. Refine just the public rock supports once
        // per survey. The two halves have independent west and east grades.
        internal static Texture2D? BankHeights(RidgeMap map,out Vector4 bounds)
        {
            bounds=Vector4.zero;
            var coast=map.Coast;
            int near=map.Margin,far=0,top=map.ShelfTop,bottom=map.Top;
            for(int b=map.ShelfTop;b>map.Top;b-=Cell)
            for(int r=0;r<map.Margin;r+=Cell)
            {
                if(!coast.MayCrossRock(OriginX+r,b,OriginX+r+Cell,b-Cell) &&
                   !coast.MayCrossRock(OriginX-r,b,OriginX-r-Cell,b-Cell)) continue;
                near=Math.Min(near,r);
                far=Math.Max(far,r+Cell);
                bottom=Math.Max(bottom,b);
                top=Math.Min(top,b-Cell);
            }
            if(far<=near || bottom<=top) return null;
            // Subdivide the public relief pitch until even the rounded
            // 400 mm crown resolves inside the 15 mm bare-ground band.
            // A one-cell collar blends back into the ordinary height map.
            const int step=RidgeMap.ReliefPitch/16;
            near=Math.Max(0,near-Cell);
            far+=Cell;
            bottom+=Cell;
            top-=Cell;
            int w=(far-near)/step+1,h=(bottom-top)/step+1;
            bounds=new Vector4(near,map.MainY-bottom,far-near,bottom-top)*.001f;
            var texture=new Texture2D(w*2,h,TextureFormat.RFloat,false,true)
            {
                name="Bank elevations",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp
            };
            try
            {
                var data=texture.GetPixelData<float>(0);
                for(int j=0;j<h;j++)
                {
                    int y=bottom-j*step;
                    for(int i=0;i<w;i++)
                    {
                        int r=near+i*step;
                        int k=j*2*w+i;
                        data[k]=map.Grade(OriginX-r,y)*.001f;
                        data[k+w]=map.Grade(OriginX+r,y)*.001f;
                    }
                }
                texture.Apply(false,true);
                return texture;
            }
            catch
            {
                Release(texture);
                throw;
            }
        }

        private void Size(RidgeMap map)
        {
            width = RidgeExploration.Columns(map);
            height = RidgeExploration.Rows(map);
            left = OriginX-map.Margin;
            bottom = map.Bottom;
            if (mask == null || ground == null || ground.width!=width || ground.height!=height)
            {
                if (mask!=null) Release(mask);
                // Filter current and unknown occupancy independently. A
                // blurred mixture of both must not look like explored ground.
                mask = new Texture2D(RidgeSurveyMask.Aligned(width),RidgeSurveyMask.Aligned(height),
                    TextureFormat.RG16,true,true)
                {
                    name="Current observation", filterMode=FilterMode.Trilinear, wrapMode=TextureWrapMode.Clamp
                };
                mist.SetTexture("_Sight",mask);
                var grid=RidgeSurveyMask.Grid(width,height);
                mist.SetVector("_SightGrid",grid);
                overlay?.SetVector("_SightGrid",grid);
                if(ground!=null) Release(ground);
                ground=new Texture2D(width,height,TextureFormat.RFloat,false,true)
                {
                    name="Survey elevation",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp
                };
                mist.SetTexture("_Ground",ground);
                image = new byte[width*height];
                if(ink!=null) Release(ink);
                if(overlay==null)
                    ink=new Texture2D(width,height,TextureFormat.RGBA32,false)
                    {
                        name="Survey memory",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp
                    };
            }
            var metres=new float[width*height];
            float peak=0;
            for(int j=0;j<height;++j)
                for(int i=0;i<width;++i)
                {
                    float y=map.SupportGrade(left+i*Cell+Cell/2,bottom-j*Cell-Cell/2)*.001f;
                    metres[i+j*width]=y;
                    peak=Mathf.Max(peak,y);
                }
            ground!.SetPixelData(metres,0); ground.Apply(false,false);
            var previous=bankHeight;
            bankHeight=BankHeights(map.Survey,out var bounds);
            mist.SetVector("_BankBounds",bounds);
            mist.SetTexture("_BankHeight",bankHeight);
            if(previous!=null) Release(previous);
            mist.SetFloat("_Top",peak+21);
            Vector3 origin=RidgeField.World(left,bottom,map.Station);
            mist.SetVector("_Survey",new Vector4(origin.x,origin.z,width*Cell*.001f,height*Cell*.001f));
            // Both the transparent river and inlet leave the bed in opaque
            // depth. Supply the public mean surface, never a contact depth.
            mist.SetFloat("_WaterLevel",ValleyFall.Water);
        }

        // The same elevation, sloped ground, obstruction, optical fit and
        // weather rules as RidgeVisible. The civil relay sees a fixed radius.
#if UNITY_EDITOR
        internal int SurveyRays { get; private set; }
#endif
        private void Reveal(Survey sheet,DuelView v,in RidgeVision.Source source)
        {
            var range=source.Range(v.Config);
            int ox=source.X,oy=source.Y,bound=range.Limit;
            var sight=sheet.Sight;
            var patch=sheet.Window(ox,oy,source.Radius,source.Elevated,bound);
            bool started=false;
            int x0=Math.Max(0,(ox-left-bound)/Cell), x1=Math.Min(width-1,(ox-left+bound)/Cell);
            int z0=Math.Max(0,(bottom-oy-bound)/Cell), z1=Math.Min(height-1,(bottom-oy+bound)/Cell);
            int local=-1;
            for(int j=z0;j<=z1;j++)
            {
                int y=bottom-j*Cell-Cell/2;
                long dy=y-oy, dy2=dy*dy;
                for(int i=x0;i<=x1;i++)
                {
                    int index=j*width+i;
                    local++;
                    if(sight[index]==255) continue;
                    // 0 means untested. Another observer may have covered
                    // this sample last time. Never infer a negative from it.
                    if(!patch.IsEmpty && patch[local]!=0)
                    {
                        if(patch[local]==255) sight[index]=255;
                        continue;
                    }
                    int x=left+i*Cell+Cell/2;
                    long dx=x-ox, d2=dx*dx+dy2;
                    if(range.Contains(v.Layout,ox,oy,x,y,d2))
                    {
                        if(!started) { rays.Begin(v.Layout,ox,oy,bound); started=true; }
#if UNITY_EDITOR
                        SurveyRays++;
#endif
                        // A reused positive was already recorded when the ray
                        // was cast. Reset always retires all windows together.
                        if(rays.FireLine(x,y)) sheet.Seen[index]=sight[index]=255;
                    }
                    if(!patch.IsEmpty) patch[local]=sight[index]!=0 ? (byte)255 : (byte)1;
                }
            }
        }

        // Make authorized silhouettes readable at a sampled boundary, including
        // an unfinished structure that cannot itself contribute any sight.
        private void Expose(int x,int y,int rx,int ry,bool round)
        {
            rx+=Cell; ry+=Cell;
            int x0=Math.Max(0,(x-left-rx)/Cell), x1=Math.Min(width-1,(x-left+rx)/Cell);
            int z0=Math.Max(0,(bottom-y-ry)/Cell), z1=Math.Min(height-1,(bottom-y+ry)/Cell);
            for(int j=z0;j<=z1;j++)
            for(int i=x0;i<=x1;i++)
            {
                long dx=left+i*Cell+Cell/2-x, dy=bottom-j*Cell-Cell/2-y;
                if(!round || (double)(dx*dx)/((long)rx*rx)+(double)(dy*dy)/((long)ry*ry)<=1) image[j*width+i]=255;
            }
        }

        // A reported standing grove is one feature. Share this decision
        // with its plant submission, never with free-standing neighbours.
        internal static bool ReportedWoodlot(DuelView v,int feature) =>
            (uint)feature<v.Features.Length && RidgeFeature.IsGrove(feature) &&
            v.Features[feature].Seen && v.Features[feature].Health>0;

        private void ExposeWoodlot(RidgeMap map,int bank,int index)
        {
            foreach(var wood in map.GroveBodies(bank,index))
            {
                // A cell touching a corner may be entirely centred on a path
                // between lobes. Only expose samples within a reported body.
                int x=wood.X-left, z=bottom-wood.Y;
                int x0=Math.Max(0,(x-wood.Width+Cell/2-1)/Cell);
                int x1=Math.Min(width-1,(x+wood.Width-Cell/2)/Cell);
                int z0=Math.Max(0,(z-wood.Depth+Cell/2-1)/Cell);
                int z1=Math.Min(height-1,(z+wood.Depth-Cell/2)/Cell);
                if(x0>x1) continue;
                for(int j=z0;j<=z1;j++)
                    image.AsSpan(j*width+x0,x1-x0+1).Fill(255);
            }
        }

        private void ExposeVessel(DuelView v, Contact c, RidgeMotion? motion)
        {
            // Use the actual oriented hull plus a grid-cell cushion. Its
            // navigation circle includes water on either side of the beam.
            bool fs=(v.FactionOf(c.Seat))==Side.FarShore;
            float heading=motion!=null && motion.Visible(c.Id) ? motion[c.Id].Heading :
                RidgeFleetView.Heading(v.Layout,c,0);
            ExposeOriented(c,RidgeFleetView.Beam(c.Kind,fs,c.Scale)*500,
                RidgeFleetView.HalfLength(c.Kind,fs,c.Scale)*1000,heading);
        }

        private void ExposeOriented(Contact c,float half,float length,float heading) =>
            ExposeOriented(c.X,c.Y,half,length,heading);

        private void ExposeOriented(int cx,int cy,float half,float length,float heading)
        {
            half+=Cell;
            length+=Cell;
            float yaw=heading*Mathf.Deg2Rad;
            float x=Mathf.Sin(yaw), y=-Mathf.Cos(yaw);
            int range=Mathf.CeilToInt(Mathf.Sqrt(half*half+length*length));
            int x0=Math.Max(0,(cx-left-range)/Cell), x1=Math.Min(width-1,(cx-left+range)/Cell);
            int z0=Math.Max(0,(bottom-cy-range)/Cell), z1=Math.Min(height-1,(bottom-cy+range)/Cell);
            for(int j=z0;j<=z1;j++)
            for(int i=x0;i<=x1;i++)
            {
                int dx=left+i*Cell+Cell/2-cx, dy=bottom-j*Cell-Cell/2-cy;
                if(Mathf.Abs(x*dx+y*dy)<=length && Mathf.Abs(x*dy-y*dx)<=half) image[j*width+i]=255;
            }
        }

        private void Campus(DuelView v, CampusReport report, int seat, Side faction)
        {
            if(report.Phase==SitePhase.None) return;
            var p=report.Point(v.Layout,seat);
            ExposeOriented(p.X,p.Y,report.Width(faction)*.5f,report.Depth(faction)*.5f,report.Heading*.1f);
            if(faction==Side.Custodians && !report.Independent)
            {
                var wing=report.Service(seat,v.Layout);
                Expose(wing.X,wing.Y,wing.HalfX,wing.HalfY,false);
            }
        }

        internal void CutDisplay() => displayed=null;

        internal void Forget()
        {
            CutDisplay();
            if(!bound) return;
            foreach(var s in surveys) s.Reset(image.Length);
            bound=false;
        }

        // Only filtered seat reports may update the remembered terrain.
        internal void Observe(DuelView v)
        {
            // Full shares the west seat number. It must never enter a sheet,
            // even if a replay cut arrives out of order.
            if(v.IsAllSeatsObserver || !v.Config.Fog || !v.IsParticipantSeat(v.Seat)) return;
            if(surveys.Length!=v.SeatCount)
            {
                surveys=new Survey[v.SeatCount];
                for(int i=0;i<surveys.Length;i++) surveys[i]=new Survey();
                bound=false;
            }
            var map=v.Layout;
            var sheet=surveys[v.Seat];
            if(!bound || !map.SameSurvey(survey) || v.Tick<sheet.Last)
            {
                if(mask==null || !map.SameSurvey(survey)) Size(map);
                foreach(var s in surveys) s.Reset(image.Length);
                bound=true; survey=map.Survey;
                CutDisplay();
            }
            if(sheet.Perspective!=null && !RidgeSelection.SamePerspective(sheet.Perspective,v))
            {
                sheet.Reset(image.Length);
                if(displayed?.Seat==v.Seat) CutDisplay();
            }
            // A small move within a cell keeps the established game-tick
            // cadence. Changed observers or obstacles take effect immediately,
            // including same-tick edits on the deployment desk.
            bool moved=sheet.RefreshSources(v,left,bottom);
            bool sameWalls=sheet.SameWalls(map);
            if(v.Tick==0 && sheet.Last==0 && (moved || !sameWalls))
            {
                sheet.Reset(image.Length,keepSources:true);
                sameWalls=false;
            }
            bool sameGround=sheet.SameGround(map);
            sheet.SampleGround=map;
            sheet.Perspective=v;
            int light=RidgeTactics.Phase(v.Config,v.Tick);
            bool reset=sheet.Sample<0 || moved || !sameWalls || !sameGround || sheet.Revision!=v.ConfigRevision ||
                sheet.Phase!=light || sheet.Fit!=v.Fit || sheet.Linked!=v.NetworkActive ||
                sheet.Cleared!=map.ClearedMask || sheet.HighSight!=v.Config.HighSight;
            bool update=reset || (v.Tick!=sheet.Sample && (v.Paused || v.Winner>=0 ||
                v.Tick-sheet.Sample>=Math.Max(1,Duel.Rate/10)));
            if(update)
            {
                sheet.BeginSample(v,sameWalls && sameGround);
#if UNITY_EDITOR
                SurveyRays=0;
#endif
                sheet.Revision=v.ConfigRevision; sheet.Cleared=map.ClearedMask;
                sheet.Phase=light; sheet.Fit=v.Fit; sheet.Linked=v.NetworkActive;
                sheet.Sample=v.Tick;
                var sight=sheet.Sight;
                Array.Clear(sight,0,sight.Length);
                foreach(var p in sheet.Sources)
                    Reveal(sheet,v,p);
                rays.Clear();
                sheet.EndSample();
            }
            // Replace rather than union. An earlier seek, a same-tick edit
            // or a lens switch must not inherit a later discovery.
            v.Exploration?.CopyTo(v.Seat,map,sheet.Seen);
            sheet.Record(v);
            // An authorized building centre can lie in a cell whose sample
            // falls behind its own wall. Remember the centre only. Never
            // promote neighbouring cells or a mobile's aperture into history.
            foreach(var site in sheet.Buildings) if(site.VisibleNow) {
                int i=Math.Min(width-1,(site.X-left)/Cell),j=Math.Min(height-1,(bottom-site.Y)/Cell);
                if(i>=0&&j>=0) sheet.Seen[j*width+i]=255;
            }
        }

        internal int State(DuelView v,int x,int y)
        {
            if(!bound || v.IsAllSeatsObserver || !v.Config.Fog || !v.Layout.SameSurvey(survey) ||
                (uint)v.Seat>=surveys.Length ||
                x<left || x>OriginX+v.Layout.Margin || y>bottom || y<v.Layout.Top) return 0;
            int i=Math.Min(width-1,(x-left)/Cell),j=Math.Min(height-1,(bottom-y)/Cell);
            var sheet=surveys[v.Seat];
            if(sheet.Last!=v.Tick || sheet.Perspective==null || !RidgeSelection.SamePerspective(sheet.Perspective,v) ||
                !sheet.SameGround(v.Layout) || sheet.Cleared!=v.Layout.ClearedMask) return 0;
            int k=j*width+i;
            return (displayed==v ? image[k] : sheet.Sight[k])!=0 ? 2 : sheet.Seen[k]!=0 ? 1 : 0;
        }

        internal Texture2D? Coverage(DuelView v) => displayed==v ? mask : null;

        internal bool DrawOverlay(DuelView v,Rect box)
        {
            var texture=Coverage(v);
            if (texture==null) return false;
            if (overlay==null)
            {
                if (ink==null) return false;
                GUI.DrawTexture(box,ink);
            }
            else if (Event.current.type==EventType.Repaint)
            {
                overlay.SetVector(Tint,GUI.color);
                Graphics.DrawTexture(box,texture,overlay);
            }
            return true;
        }

        internal IReadOnlyList<Footprint> Reports(DuelView v) =>
            displayed==v ? surveys[v.Seat].Buildings : Array.Empty<Footprint>();

        internal static bool Required(DuelView state,bool fullMap) =>
            !fullMap && !state.IsAllSeatsObserver && state.Config.Fog && state.IsParticipantSeat(state.Seat);

        // A live seat receives contacts, not the replay's exploration plane.
        // Both use the same local survey, before transient contact apertures.
        internal readonly ref struct Ground
        {
            internal readonly DuelView? View;
            internal readonly bool Changed;
            internal readonly RootMask Roots;

            internal Ground(RidgeShroud owner,DuelView v,bool changed)
            {
                View=v;
                Changed=changed;
                Roots=new RootMask(owner,v);
            }
        }

        // Borrow just the two survey arrays through this frame's plant
        // submissions. Resolve roots after culling. Never retain the view
        // or carry a mask into another observation, frame or perspective.
        internal readonly struct RootMask
        {
            private readonly byte[] seen,sight;
            private readonly int west,south,width,height;
            private readonly float opaque;
            internal bool Active => sight!=null;

            internal RootMask(RidgeShroud owner,DuelView v)
            {
                var sheet=owner.surveys[v.Seat];
                seen=sheet.Seen;
                sight=sheet.Sight;
                west=OriginX-owner.left;
                south=owner.bottom-v.Layout.MainY;
                width=owner.width;
                height=owner.height;
                opaque=owner.opaqueCoverage;
            }

            internal bool HiddenRoot(in Matrix4x4 pose)
            {
                if(!Active) return false;
                float x=(west+pose.m03*1000)/Cell;
                float y=(south+pose.m23*1000)/Cell;
                // The public backdrop extends beyond the survey. An
                // unseen edge texel cannot remove that entire forest. Clamp
                // every interior tap as before, including both boundaries.
                // The shader still masks fragments crossing into the bank.
                if(x<0 || x>width || y<0 || y>height) return false;
                return RidgeSurveyMask.UnknownWeight(sight,seen,width,height,x,y)>=opaque;
            }
        }

        internal Ground BeginFrame(DuelView? state,bool fullMap)
        {
            if(state==null) { Forget(); return default; }
            if(!Required(state,fullMap))
            {
                CutDisplay();
                return default;
            }
            bool changed=!state.IsPublished || displayed!=state;
            if(changed)
            {
                CutDisplay();
                Observe(state);
            }
            return new Ground(this,state,changed);
        }

        internal void Prepare(DuelView? state, bool fullMap,RidgeMotion? motion=null,
            RidgeSpecialistView? specialists=null) =>
            Prepare(BeginFrame(state,fullMap),motion,specialists);

        internal void Prepare(Ground frame,RidgeMotion? motion=null,RidgeSpecialistView? specialists=null)
        {
            var v=frame.View;
            if(v!=null && frame.Changed)
            {
                var sheet=surveys[v.Seat];
                // Contact carveouts exist in this frame alone. They cannot
                // discover adjacent terrain or persist after a seat change.
                Array.Copy(sheet.Sight,image,image.Length);
                foreach(var c in v.Contacts)
                {
                    if(c.Kind==Hull.Dock)
                    {
                        // Cut the visible quay and its two fingers into this
                        // frame only. The open slip grants no sight or memory.
                        if(v.Layout.Coast.TryDock(c.X,c.Y,out var shore,heading:c.Heading))
                        {
                            void Strip(int start,int end,int half,int lateral)
                            {
                                var p=shore.At((start+end)/2,lateral);
                                int length=(end-start)/2;
                                ExposeOriented(p.X,p.Y,half,length,shore.Heading*.1f);
                            }
                            var pier=shore.Pier;
                            Strip(-pier.DryLength,0,pier.DockHalf,0);
                            int finger=(pier.DockHalf-pier.SlipHalf)/2;
                            Strip(0,pier.WetLength,finger,pier.SlipHalf+finger);
                            Strip(0,pier.WetLength,finger,-pier.SlipHalf-finger);
                        }
                        continue;
                    }
                    if(RidgeStats.Marine(c.Kind))
                    {
                        ExposeVessel(v,c,motion);
                        continue;
                    }
                    if(!RidgeStats.Mobile(c.Kind))
                    {
                        var site=new RidgeSite(c);
                        ExposeOriented(site.X,site.Y,site.LocalHalfX,site.LocalHalfY,site.Heading*.1f);
                        // The bay may straddle the edge of sight. Clear only
                        // the fitted sections authorized in this report, never
                        // the surrounding turn space or a remembered project.
                        if(c.Bay!=0 && specialists!=null)
                            foreach(var part in specialists.BayBounds(c))
                                Expose(OriginX+Mathf.RoundToInt(part.center.x*1000),
                                    v.Layout.MainY-Mathf.RoundToInt(part.center.z*1000),
                                    Mathf.CeilToInt(part.extents.x*1000),Mathf.CeilToInt(part.extents.z*1000),false);
                        continue;
                    }
                    // A broadside Procession must not cut a 36 m circle
                    // through the veil. Match the visible body in this frame.
                    if(RidgeConvoy.Large(c.Kind))
                    {
                        var d=c.Scale.Site(c.Kind);
                        float angle=motion!=null && motion.Visible(c.Id) ? motion[c.Id].Heading :
                            RidgeSpecialistView.Heading(c);
                        if(c.Kind==Hull.Parasol && c.Detail.Deployed)
                        {
                            float half=RidgeSpecialistView.Radius(c)*1000;
                            ExposeOriented(c,half,half,angle);
                        }
                        else ExposeOriented(c,d.Width*.5f,d.Depth*.5f,angle);
                        continue;
                    }
                    int r=Mathf.CeilToInt(RidgeField.Radius(v,c)*1000);
                    Expose(c.X,c.Y,r,r,true);
                }
                // A mine blocks rays toward the ground behind it. Preserve
                // its footprint while the report authorizes the actual ore
                // tray. Public estimates never expose an unseen working.
                for(int i=0;i<v.Remaining.Length;i++)
                    if(RidgeSelection.ObservedStock(v,i)>=0 && v.Layout.TrySite(i,out var tray))
                    {
                        if(v.Layout.WetNode(i))
                        {
                            if(v.Remaining[i]==0) continue;
                            int r=Mathf.CeilToInt(RidgeIndustry.WetRadius*1000);
                            Expose(tray.X,tray.Y,Mathf.CeilToInt(r*v.Layout.Scale.WetOre.ScaleX),
                                Mathf.CeilToInt(r*v.Layout.Scale.WetOre.ScaleZ),true);
                        }
                        else
                        {
                            var size=v.Layout.Scale.DryOre(tray.Type);
                            Expose(tray.X,tray.Y,size.HalfX,size.HalfY,false);
                        }
                    }
                // A tree patch hides its centre from the sight grid even
                // when its edge is visible and can be attacked. Unmask only
                // the reported patch. Do not write to sight or explored land.
                for(int bank=0;bank<RidgeMap.Banks;bank++)
                for(int j=0;j<v.Layout.GroveCount;j++)
                {
                    int feature=RidgeFeature.Grove(bank,j);
                    if(!ReportedWoodlot(v,feature)) continue;
                    ExposeWoodlot(v.Layout,bank,j);
                }
                for(int seat=0;seat<v.SeatCount;seat++)
                    Campus(v,v.WorksFor(seat),seat,v.FactionOf(seat));
                // Write straight into level zero. Do not keep a native alias
                // past Apply, which rebuilds the complete mist mip chain.
                var coverage=mask!.GetPixelData<byte>(0).AsSpan();
                RidgeSurveyMask.Pack(image,sheet.Seen,width,coverage);
                if (ink!=null)
                {
                    var pixels=ink.GetPixelData<Color32>(0).AsSpan();
                    int pitch=2*mask.width;
                    for(int j=0;j<height;j++)
                        RidgeSurveyMask.Colors(coverage.Slice(j*pitch,2*width),pixels.Slice(j*width,width));
                    ink.Apply(false,false);
                }
                mask.Apply(true,false);
                displayed=v;
            }
        }

        internal void Present(Ground frame, Camera lens,int detail,RidgeMotion? motion=null,
            RidgeSpecialistView? specialists=null)
        {
            Prepare(frame,motion,specialists);
            if(displayed==null) return;
            mist.SetFloat(Seconds,displayed.Tick/(float)Duel.Rate);
            // Quality changes at a paused tick too. Only the cosmetic volume
            // changes. The same mandatory surface and map masks stay bound.
            mist.SetFloat("_MistDetail",detail);
            var draw=new RenderParams(mist)
            {
                camera=lens, layer=8, shadowCastingMode=ShadowCastingMode.Off,
                receiveShadows=false, lightProbeUsage=LightProbeUsage.Off,
                worldBounds=new Bounds(lens.transform.position,Vector3.one*lens.farClipPlane)
            };
            Graphics.RenderPrimitives(draw,MeshTopology.Triangles,3);
        }

        private static void Release(Object item)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying) { Object.DestroyImmediate(item); return; }
#endif
            Object.Destroy(item);
        }

        public void Dispose()
        {
            CutDisplay();
            if(mask!=null) Release(mask);
            if(ground!=null) Release(ground);
            if(ink!=null) Release(ink);
            if(bankHeight!=null) Release(bankHeight);
            if(overlay!=null) Release(overlay);
            Release(mist);
        }
    }
}
