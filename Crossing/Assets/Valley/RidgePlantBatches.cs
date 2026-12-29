#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Normals=Crossing.RidgePlantSubmission.Normals;

namespace Crossing
{
    // Pure CPU accounting. Indices and caster indices are pre-cull work,
    // not GPU memory estimates. Caster indices are a subset, never added twice.
    internal struct SurveyPlantCount
    {
        internal long Rows,Indices,CasterIndices,Batches,Sites,Owners,ProxyRows,Green,Sedge;

        internal void Sum(SurveyPlantCount other)
        {
            checked
            {
                Rows+=other.Rows;
                Indices+=other.Indices;
                CasterIndices+=other.CasterIndices;
                Batches+=other.Batches;
                Sites+=other.Sites;
                Owners+=other.Owners;
                ProxyRows+=other.ProxyRows;
                Green+=other.Green;
                Sedge+=other.Sedge;
            }
        }

        internal void Batch(int start,int count,int used,int capacity,uint indices,bool casts)
        {
            if(start!=Rows || count<=0 || count>capacity || start>used || count>used-start ||
                indices==0 || indices%3!=0)
                throw new InvalidOperationException("Invalid survey batch or triangle range.");
            checked
            {
                long work=(long)count*indices;
                Rows+=count;
                Batches++;
                Indices+=work;
                if(casts) CasterIndices+=work;
            }
        }

        internal void AddOwner(SurveyPlantCount owner,int used,int planted)
        {
            if(used<0 || used>planted || owner.Rows!=used)
                throw new InvalidOperationException("Incomplete survey selection.");
            checked
            {
                Owners++;
                Sites+=planted;
                Rows+=owner.Rows;
                Batches+=owner.Batches;
                Indices+=owner.Indices;
                CasterIndices+=owner.CasterIndices;
            }
        }

        internal long TriangleFaces(int origins)
        {
            if(origins<=0 || Owners==0 || Rows==0)
                throw new InvalidOperationException("Empty survey census.");
            return checked(Indices/3*6*origins);
        }
    }

    // Inventory remains the independent upstream selection. These counts
    // describe the actual camera-qualified plan, never rasterized pixels.
    internal struct PlantRoutes
    {
        internal SurveyPlantCount Work;
        internal long PoseBytes=>checked(Work.Rows*RidgePlantSubmission.MatrixBytes);
        internal long Main,Mirror,Both,ShadowOnly,Rejected,CrossShadow,ShadowIndices;
        internal long MainIndices,MirrorIndices,MainShadow,MirrorShadow;
        internal long ShadowRows,OriginalShadowIndices,ReducedRows,SavedIndices;
        internal void ReferenceShadow(uint indices)
        {
            OriginalShadowIndices+=indices;
            ShadowRows++;
        }
        internal void Filtered(int count,uint original,uint reduced)
        {
            if(count<=0 || reduced==0 || reduced>=original || reduced%3!=0)
                throw new InvalidOperationException("Invalid reduced shadow batch.");
            ReducedRows+=count;
            SavedIndices+=(long)count*(original-reduced);
        }
        internal void VerifyShadows()
        {
            if(OriginalShadowIndices!=ShadowIndices+SavedIndices || ReducedRows>ShadowRows ||
                ShadowRows!=ShadowOnly+CrossShadow || (ReducedRows>0)!=(SavedIndices>0))
                throw new InvalidOperationException("Shadow routing changed coverage or mesh accounting.");
        }

        internal void Add(int colour,int shadow)
        {
            if((uint)colour>3 || (uint)shadow>3 || (colour&shadow)!=0)
                throw new InvalidOperationException("Invalid plant camera partition.");
            if(colour==0)
            {
                if(shadow==0) Rejected++;
                else ShadowOnly++;
            }
            else
            {
                if(colour==1) Main++;
                else if(colour==2) Mirror++;
                else Both++;
                if(shadow!=0) CrossShadow++;
            }
        }

        internal void Charge(int kind,int count,uint indices,bool casts)
        {
            int cameras=kind&3;
            bool only=(kind&4)!=0;
            if(cameras==0 || (uint)kind>=8 || (only && !casts))
                throw new InvalidOperationException("Invalid scoped plant batch.");
            Work.Batch(checked((int)Work.Rows),count,int.MaxValue,RidgePlanting.Capacity,indices,casts);
            checked
            {
                long cost=(long)count*indices;
                if(only) ShadowIndices+=cost;
                if((cameras&1)!=0)
                {
                    if(!only) MainIndices+=cost;
                    if(casts) MainShadow+=cost;
                }
                if((cameras&2)!=0)
                {
                    if(!only) MirrorIndices+=cost;
                    if(casts) MirrorShadow+=cost;
                }
            }
        }

        // The independently packed plan and the issued draw stream must
        // each account for every routed slice, including opposite-eye shade.
        internal void RequireWork(in PlantRoutes actual)
        {
            if(!actual.Work.Equals(Work) || actual.MainIndices!=MainIndices ||
               actual.MirrorIndices!=MirrorIndices || actual.MainShadow!=MainShadow ||
               actual.MirrorShadow!=MirrorShadow || actual.ShadowIndices!=ShadowIndices)
                throw new InvalidOperationException("Plant draw stream differs from its admitted routes.");
        }

        // This witnesses routed colour work, never visible pixels. The cove
        // may have only reflected colour. Shadow-only batches cannot admit it.
        internal enum ColourSource { Direct, ReflectedOnly }
        internal ColourSource RequireColour(bool reflected)
        {
            if(MainIndices<0 || MirrorIndices<0 || (!reflected && MirrorIndices!=0) ||
                (MainIndices==0 && MirrorIndices==0))
                throw new InvalidOperationException("Missing or inactive plant colour in the paired view.");
            return MainIndices>0 ? ColourSource.Direct : ColourSource.ReflectedOnly;
        }

        internal bool Fits(long selected,bool reflected,PlantPass.Limit limit)
        {
            checked
            {
                long rows=Main+Mirror+Both+ShadowOnly;
                return selected==rows+Rejected && Work.Rows==rows+CrossShadow &&
                    Work.Rows<=limit.Rows && Work.Batches<=limit.Batches && Work.Indices<=limit.Indices &&
                    Work.CasterIndices<=limit.CasterIndices && MainIndices+MirrorIndices<=limit.FaceIndices &&
                    Math.Max(MainIndices,MirrorIndices)<=limit.PeakIndices &&
                    Math.Max(MainShadow,MirrorShadow)<=limit.CasterIndices &&
                    PoseBytes<=limit.Rows*RidgePlantSubmission.MatrixBytes &&
                    (reflected || (MirrorIndices==0 && MirrorShadow==0)) && limit.Known;
            }
        }

        internal void Require(long selected,bool reflected,PlantPass.Limit limit)
        {
            VerifyShadows();
            if(!Fits(selected,reflected,limit))
                throw new InvalidOperationException($"Plant routing refused before dispatch: selected={selected} rows={Work.Rows}/{limit.Rows} batches={Work.Batches}/{limit.Batches} indices={Work.Indices}/{limit.Indices} casters={Work.CasterIndices}/{limit.CasterIndices} colour={MainIndices}+{MirrorIndices}/{limit.FaceIndices} peak={limit.PeakIndices} crossShadow={CrossShadow} reflected={reflected}.");
        }

        internal string Report() =>
            $"components={Main+Mirror+Both+ShadowOnly} directOnly={Main} reflectedOnly={Mirror} shared={Both} " +
            $"shadowOnly={ShadowOnly} crossShadows={CrossShadow} rejectedAfterSelection={Rejected} " +
            $"submittedRows={Work.Rows} draws={Work.Batches} indices={Work.Indices} casterIndices={Work.CasterIndices} " +
            $"shadowRows={ShadowRows} fullShadowOnlyIndices={OriginalShadowIndices} reducedRows={ReducedRows} savedIndices={SavedIndices} " +
            $"shadowOnlyIndices={ShadowIndices} directColorIndices={MainIndices} reflectedColorIndices={MirrorIndices} " +
            $"directCasterIndices={MainShadow} reflectedCasterIndices={MirrorShadow}";
    }

    // A pass describes the actual ordered plant batches before any graphics
    // call. Faces count conservative box intersections, never driver cost.
    // Total includes casters outside the colour frusta and every submitted row.
    internal sealed class PlantPass
    {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        // A private diagnostic player has exactly one owner. Both reservation
        // and the camera identity must exist before the first viewer upload.
        internal static Func<Camera,Camera,bool>? Admission;
        internal static Camera? Requested;
        internal static Window? Surfaces;
        internal static bool RequirePresentation(Camera lens,Camera mirror) =>
            Admission?.Invoke(lens,mirror) ??
            throw new InvalidOperationException("Unbound offscreen presentation.");

        internal static void RetireSurface(RenderTexture target)
        {
            // The direct view can sample the river. Retiring only the mirror
            // slot would release it too early. Callbacks retain no desk, field
            // or camera, only these targets on an interrupted presentation.
            void Release()
            {
                if(!target) return;
                try { target.Release(); } catch(Exception error) { Debug.LogException(error); }
                try { UnityEngine.Object.Destroy(target); } catch(Exception error) { Debug.LogException(error); }
            }
            if(Surfaces is { } owner) owner.WhenIdle(Release);
            else Release();
        }
#endif
        internal SurveyPlantCount Total;
        internal PlantRoutes Routes;
        internal PlantTreeCounts Trees;
        internal readonly SurveyPlantCount[] Faces=new SurveyPlantCount[6];
        internal readonly SurveyPlantCount[] Layers=new SurveyPlantCount[32];
        internal readonly SurveyPlantCount[,] ByFaceLayer=new SurveyPlantCount[6,32];
        internal int FaceCount { get; private set; }
        internal bool FirstViewer;
        internal long FaceIndices
        {
            get
            {
                long sum=0;
                for(int f=0;f<FaceCount;f++) sum=checked(sum+Faces[f].Indices);
                return sum;
            }
        }

        internal void Reset(bool cube)
        {
            Total=default;
            Routes=default;
            Trees=default;
            FaceCount=cube ? 6 : 2;
            FirstViewer=false;
            Array.Clear(Faces,0,Faces.Length);
            Array.Clear(Layers,0,Layers.Length);
            Array.Clear(ByFaceLayer,0,ByFaceLayer.Length);
        }

        internal static void Valid(Bounds area)
        {
            for(int i=0;i<3;i++)
                if(!float.IsFinite(area.min[i]) || !float.IsFinite(area.max[i]) || area.extents[i]<0)
                    throw new InvalidOperationException("Invalid plant bounds.");
        }

        // +X,-X,+Y,-Y,+Z,-Z. Include ties on both faces. Ignoring the near
        // and far planes only overcounts. A public pass includes no viewer cuts.
        internal static int CubeMask(Bounds area,Vector3 origin)
        {
            Valid(area);
            var d=area.center-origin;
            var e=area.extents;
            int mask=0;
            for(int i=0;i<3;i++)
            {
                if (!float.IsFinite(d[i])) throw new InvalidOperationException("Invalid cube origin.");
                int j=(i+1)%3,k=(i+2)%3;
                float low=Mathf.Max(0,Mathf.Max(Mathf.Abs(d[j])-e[j],Mathf.Abs(d[k])-e[k]));
                if ( d[i]+e[i]>=low) mask|=1<<(2*i);
                if (-d[i]+e[i]>=low) mask|=2<<(2*i);
            }
            if(mask==0) throw new InvalidOperationException("Invalid cube coverage.");
            return mask;
        }

        internal void Add(int layer,int faces,SurveyPlantCount batch)
        {
            if((uint)layer>=32 || (uint)faces>=(1u<<FaceCount))
                throw new InvalidOperationException("Invalid plant layer or face set.");
            Total.Sum(batch);
            Layers[layer].Sum(batch);
            for(int i=0;i<FaceCount;i++)
                if((faces&(1<<i))!=0)
                {
                    Faces[i].Sum(batch);
                    ByFaceLayer[i,layer].Sum(batch);
                }
        }

        // Validate workload against the independently established per-pass
        // reference before the first dispatch, including direct fallback.
        // The offscreen viewer may issue multiple URP requests without
        // advancing simulation time. Charge each real camera independently.
        // A rejected signal quarantines its slot and the rest of the trial.
        internal sealed class Window
        {
            internal const int Depth=RidgePlantSubmission.Depth;
            internal const int Slots=2*Depth;
            private readonly bool[] busy=new bool[Slots];
            private readonly bool[] quarantined=new bool[Slots];
            private readonly bool[] submitted=new bool[Slots];
            private Action? idle;
            private int inFlight;
            internal bool InFlight=>inFlight!=0;
            private bool presenting,bound,draw;
            internal int Direct { get; private set; }=-1;
            internal int Mirror { get; private set; }=-1;
            internal int Pending { get; private set; }
            internal bool Failed { get; private set; }

            internal static void CheckViews(int count,bool directFound,bool mirrorFound,bool expectedMirror)
            {
                if(!directFound || mirrorFound!=expectedMirror || count!=(expectedMirror ? 2 : 1))
                    throw new InvalidOperationException("Unbound or missing active Watch camera.");
            }

            internal const int CubeSides=6;
            private const int CompleteCube=(1<<CubeSides)-1;

            internal static int RecordFace(int mask,int bit)
            {
                if(bit<=0 || (bit&~CompleteCube)!=0 || (bit&(bit-1))!=0 || (mask&bit)!=0)
                    throw new InvalidOperationException("Invalid or repeated reflection face.");
                return mask|bit;
            }

            internal static void CheckFaces(int mask,bool captured)
            {
                if(mask!=(captured ? CompleteCube : 0))
                    throw new InvalidOperationException("Missing or unexpected public reflection faces.");
            }

            // The mirror decision is made by the real rig during LateUpdate.
            // Reserve it in advance. Only a demonstrably unused view can be
            // returned without its own post-submit completion.
            internal void Begin(bool render)
            {
                if(Failed || presenting || Direct!=-1 || Mirror!=-1)
                    throw new InvalidOperationException("Incomplete previous camera presentation.");
                if(render)
                {
                    int lens=Reserve(false);
                    try { Mirror=Reserve(true); }
                    catch { CancelUnsubmitted(lens); throw; }
                    Direct=lens;
                }
                presenting=true;
                bound=false;
                draw=render;
            }

            internal bool Bind()
            {
                if(Failed || !presenting || bound)
                    throw new InvalidOperationException("Missing or duplicate plant admission.");
                bound=true;
                return draw;
            }

            internal void Presented()
            {
                if(Failed || !presenting || !bound)
                    throw new InvalidOperationException("Viewer did not enter its reserved presentation.");
                presenting=false;
            }

            internal int Take(bool reflected)
            {
                int index=reflected ? Mirror : Direct;
                if(Failed || presenting || index<0 || !busy[index])
                    throw new InvalidOperationException("Missing or duplicate plant camera request.");
                if(reflected) Mirror=-1;
                else Direct=-1;
                return index;
            }

            internal int Reserve(bool reflected)
            {
                int start=reflected ? Depth : 0;
                if(!Failed)
                    for(int i=start;i<start+Depth;i++)
                        if(!busy[i])
                        {
                            busy[i]=true;
                            Pending++;
                            return i;
                        }
                throw new InvalidOperationException("Plant camera window full or completion unproven.");
            }

            internal bool Held(int index)=>busy[index];

            internal void MarkSubmitted(int index)
            {
                if(Failed || !busy[index] || submitted[index])
                    throw new InvalidOperationException("Missing or repeated surface claim.");
                submitted[index]=true;
                inFlight++;
            }

            internal void WhenIdle(Action then)
            {
                if(inFlight==0) then();
                else idle+=then;
            }

            internal void CancelUnsubmitted(int index)
            {
                if(!busy[index] || submitted[index] || quarantined[index])
                    throw new InvalidOperationException("Missing or quarantined plant reservation.");
                busy[index]=false;
                Pending--;
            }

            internal void Resolve(int index,bool success)
            {
                if((uint)index>=Slots || !busy[index])
                {
                    Failed=true;
                    throw new InvalidOperationException("Stale plant completion.");
                }
                if(quarantined[index]) return;
                if(!success) { quarantined[index]=Failed=true; return; }
                busy[index]=false;
                Pending--;
                if(submitted[index])
                {
                    submitted[index]=false;
                    if(--inFlight==0)
                    {
                        var ready=idle;
                        idle=null;
                        ready?.Invoke();
                    }
                }
            }
        }

        internal readonly struct Limit
        {
            internal readonly long Rows,Batches,Indices,CasterIndices,FaceIndices,PeakIndices,Sites;
            internal Limit(long rows,long batches,long indices,long casters,long faces,long peak,long sites)
            {
                Rows=rows; Batches=batches; Indices=indices; CasterIndices=casters;
                FaceIndices=faces; PeakIndices=peak; Sites=sites;
            }

            internal bool Known=>Rows>0 && Batches>0 && Indices>0 && CasterIndices>=0 &&
                FaceIndices>0 && PeakIndices>0 && Sites>0;

            // Source rows occupy selection storage. The row's union box may
            // intersect both eyes even when neither sees the mesh. Only the
            // routed submeshes, below, become indexed work for a live lens.
            internal bool HoldsSelection(in SurveyPlantCount t)=>Known &&
                t.Sites>=t.Rows && t.Sites<=Sites && t.Rows>=0 && t.Rows<=Rows &&
                t.Batches>=0 && t.Batches<=Batches && t.Batches<=t.Rows &&
                (t.Rows==0)==(t.Batches==0) && (t.Rows==0)==(t.Indices==0) &&
                t.Indices>=0 && t.Indices%3==0 && t.CasterIndices>=0 &&
                t.CasterIndices%3==0 && t.CasterIndices<=t.Indices;

            internal bool Fits(PlantPass pass)
            {
                var t=pass.Total;
                // Bound both the planted source and the selected working set.
                if(!Known || (pass.FaceCount!=2 && pass.FaceCount!=6) ||
                    t.Sites<t.Rows || t.Sites>Sites || t.Rows>Rows || t.Batches>Batches || t.Indices>Indices ||
                    t.CasterIndices>CasterIndices || pass.FaceIndices>FaceIndices) return false;
                for(int i=0;i<pass.FaceCount;i++)
                    if(pass.Faces[i].Indices>PeakIndices) return false;
                return true;
            }

            internal void Require(PlantPass pass)
            {
                var t=pass.Total;
                if(!Fits(pass))
                    throw new InvalidOperationException($"Plant pass refused before dispatch: sites={t.Sites} rows={t.Rows} batches={t.Batches} indices={t.Indices} casters={t.CasterIndices} faceIndices={pass.FaceIndices}.");
            }
        }
    }

    internal sealed partial class RidgePlanting
    {
#if UNITY_EDITOR
        private static void Reject(Action test)
        {
            try { test(); }
            catch(InvalidOperationException) { return; }
            throw new InvalidOperationException("An invalid plant control was admitted.");
        }

        // CPU-only controls beside the producer. Synthetic boxes have known
        // face membership, including an edge shared by +X and +Y.
        public static void CheckSubmissionBudget()
        {
            // A fourfold scale across a quarter-width axis still covers the
            // original height. The old maximum-scale test selected four times
            // that span. Tall and uniform instances keep full detail.
            var fir=DetailAxes(new Vector3(1,4,1));
            float spread=FineDiameter(fir,new Vector3(4,1,4),4,16);
            if(Mathf.Abs(spread-(4+2*WindMargin))>.00001f ||
               FineDiameter(fir,new Vector3(1,4,1),4,16)!=16 ||
               FineDiameter(fir,Vector3.one*4,4,16)!=16 ||
               FineDiameter(Vector3.zero,new Vector3(4,1,4),4,16)!=16)
                throw new InvalidOperationException("Plant detail did not follow the scaled kit.");
            Reject(()=>DetailAxes(Vector3.zero));
            Reject(()=>DetailAxes(new Vector3(float.NaN,4,1)));
            ValleyBlades.CheckSubmissionBudget();
            Submissions.CheckCoverage();
            CheckMirrorDetail();
            // Do not mix a possible offscreen caster into a colour batch.
            // A direct-only crown may still shade the river, and the converse.
            if(Submissions.Partition(0,3,2,true)!=(0,2) ||
                Submissions.Partition(3,3,3,true)!=(3,0) ||
                Submissions.Partition(1,3,3,true)!=(1,2) ||
                Submissions.Partition(2,3,1,true)!=(2,1) ||
                Submissions.Partition(2,1,3,true)!=(0,1) ||
                Submissions.Partition(2,1,3,false)!=(0,0) ||
                Submissions.Partition(0,3,0,true)!=(0,0))
                throw new InvalidOperationException("Camera or receiver partition changed.");
            // The two smaller shadow shapes use distinct existing slots. Both
            // must retain the original receiving lenses and never draw colour.
            for(int lens=1;lens<=3;lens++)
                if(Submissions.RoutedKind(lens)!=lens || Submissions.RoutedKind(4|lens)!=(4|lens) ||
                    Submissions.RoutedKind(8|lens)!=(4|lens) || Submissions.RoutedKind(12|lens)!=(4|lens))
                    throw new InvalidOperationException("Shadow silhouette changed its camera or colour pass.");
            Reject(()=>Submissions.RoutedKind(8));
            Reject(()=>Submissions.RoutedKind(16));
            TreeInventory.Check();
            var work=new PlantRoutes();
            work.Add(1,2);
            work.Charge(1,1,3,true);
            work.ReferenceShadow(3);
            work.Charge(6,1,3,true);
            var budget=new PlantPass.Limit(2,2,6,6,3,3,1);
            work.Require(1,true,budget);
            Reject(()=>work.Require(1,false,budget));
            Reject(()=>work.Require(1,true,new PlantPass.Limit(1,2,6,6,3,3,1)));
            Reject(()=>work.Add(1,1));
            Reject(()=>work.Charge(5,1,3,false));
            var smaller=new PlantRoutes();
            smaller.Add(0,1);
            smaller.ReferenceShadow(12);
            smaller.Charge(5,1,3,true);
            Reject(()=>smaller.VerifyShadows());
            smaller.Filtered(1,12,3);
            smaller.VerifyShadows();
            Reject(()=>smaller.Filtered(1,12,12));
            Reject(()=>smaller.Filtered(1,12,0));
            var direct=new PlantRoutes();
            direct.Add(1,0);
            direct.Charge(1,1,3,true);
            direct.Require(1,false,budget);
            var cove=new PlantRoutes();
            cove.Add(2,1);
            cove.Charge(2,1,3,true);
            cove.ReferenceShadow(3);
            cove.Charge(5,1,3,true);
            cove.Require(1,true,budget);
            if(direct.RequireColour(false)!=PlantRoutes.ColourSource.Direct ||
                work.RequireColour(true)!=PlantRoutes.ColourSource.Direct ||
                cove.RequireColour(true)!=PlantRoutes.ColourSource.ReflectedOnly)
                throw new InvalidOperationException("Plant colour source changed.");
            Reject(()=>cove.RequireColour(false));
            Reject(()=>smaller.RequireColour(false));
            Reject(()=>smaller.RequireColour(true));
            ReceiverTerrain.Check();
            if(!ShadowEnvelope.FitsLight(4,.0625f,17,1) || ShadowEnvelope.FitsLight(4,.0625f,16,1) ||
                ShadowEnvelope.FitsLight(4,.0625f,-17,1) || ShadowEnvelope.FitsLight(4,.0625f,17,0) ||
                ShadowEnvelope.FitsLight(4,.0625f,double.PositiveInfinity,1))
                throw new InvalidOperationException("Shadow detail boundary is not conservative.");
            var pass=new PlantPass();
            pass.Reset(true);
            var corner=new Bounds(new Vector3(100,100,0),Vector3.one);
            var front=new Bounds(new Vector3(100,0,0),Vector3.one);
            int a=PlantPass.CubeMask(corner,Vector3.zero),b=PlantPass.CubeMask(front,Vector3.zero);
            if(a!=5 || b!=1 || PlantPass.CubeMask(new Bounds(Vector3.zero,Vector3.one),Vector3.zero)!=63)
                throw new InvalidOperationException("Incorrect public face mask.");
            var caster=new SurveyPlantCount();
            caster.Batch(0,2,2,2,3,true);
            var plain=new SurveyPlantCount();
            plain.Batch(0,2,2,2,6,false);
            pass.Add(0,a,caster);
            pass.Add(13,b,plain);
            if(pass.FaceCount!=6 || pass.Total.Rows!=4 || pass.Total.Indices!=18 ||
               pass.Total.CasterIndices!=6 || pass.FaceIndices!=24 || pass.Faces[0].Indices!=18 ||
               pass.ByFaceLayer[2,13].Rows!=0 || pass.ByFaceLayer[2,0].Rows!=2)
                throw new InvalidOperationException("Plant work counted a wrong layer, caster or face.");
            pass.Total.Sites=7;
            new PlantPass.Limit(4,2,18,6,24,18,7).Require(pass);
            Reject(()=>default(PlantPass.Limit).Require(pass));
            Reject(()=>new PlantPass.Limit(3,2,18,6,24,18,7).Require(pass));
            Reject(()=>new PlantPass.Limit(4,1,18,6,24,18,7).Require(pass));
            Reject(()=>new PlantPass.Limit(4,2,17,6,24,18,7).Require(pass));
            Reject(()=>new PlantPass.Limit(4,2,18,5,24,18,7).Require(pass));
            Reject(()=>new PlantPass.Limit(4,2,18,6,23,18,7).Require(pass));
            Reject(()=>new PlantPass.Limit(4,2,18,6,24,17,7).Require(pass));
            Reject(()=>new PlantPass.Limit(4,2,18,6,24,18,6).Require(pass));
            Reject(()=>pass.Add(32,0,plain));
            Reject(()=>PlantPass.CubeMask(front,new Vector3(float.NaN,0,0)));
            pass.Reset(false);
            if(pass.FaceCount!=2 || pass.Total.Rows!=0 || pass.FaceIndices!=0 || pass.Layers[13].Rows!=0)
                throw new InvalidOperationException("A new viewer inherited the previous survey.");
            Reject(()=>pass.Add(0,4,caster));
            var span=new Bounds(Vector3.zero,Vector3.one*2);
            var near=new Vector3(0,0,129);
            var far=new Vector3(0,0,130);
            // Same crown at 128 px, 256 px, across a seam and at the
            // authored four and sixteen pixel tiers. No camera pose table.
            var middle=new Vector3(0,0,80);
            if(!FitsSurvey(span,new[]{middle},128) || FitsSurvey(span,new[]{middle},256) ||
               !FitsSurvey(span,new[]{middle},256,SprayPixels) ||
               FitsSurvey(span,new[]{middle,new Vector3(31,0,31)},256,SprayPixels) ||
               SurveyCells.Face(Vector3.right)!=0 || SurveyCells.Face(Vector3.down)!=3 ||
               SurveyCells.Face(Vector3.back)!=5)
                throw new InvalidOperationException("Public crown face projection drift.");
            if(FitsSurvey(span,new[]{near},256) || !FitsSurvey(span,new[]{far},256) ||
               FitsSurvey(span,new[]{far,near},256) || FitsViewer(span,Vector3.zero,100,4) ||
               FitsViewer(span,far,0,4) || !FitsViewer(span,far,100,4))
                throw new InvalidOperationException("Wrong near or multi-origin proxy selection.");
            var below=new Bounds(new Vector3(0,ValleyFall.Water-100,0),Vector3.one);
            if(FitsSurvey(span,new[]{far},0) ||
                FitsViewer(below,new Vector3(0,ValleyFall.Water+100,0),100,4))
                throw new InvalidOperationException("Unbound probe or nearby reflection lost a full plant.");
            var window=new PlantPass.Window();
            PlantPass.Window.CheckViews(1,true,false,false);
            PlantPass.Window.CheckViews(2,true,true,true);
            Reject(()=>PlantPass.Window.CheckViews(2,true,false,true));
            Reject(()=>PlantPass.Window.CheckViews(2,false,true,true));
            Reject(()=>PlantPass.Window.CheckViews(3,true,true,true));
            Reject(()=>PlantPass.Window.CheckViews(2,true,true,false));
            int faces=0;
            for(int i=0;i<PlantPass.Window.CubeSides;i++)
                faces=PlantPass.Window.RecordFace(faces,1<<i);
            PlantPass.Window.CheckFaces(faces,true);
            Reject(()=>PlantPass.Window.CheckFaces(faces&~1,true));
            Reject(()=>PlantPass.Window.RecordFace(faces&~1,2));
            Reject(()=>PlantPass.Window.RecordFace(0,0));
            Reject(()=>PlantPass.Window.RecordFace(0,3));
            Reject(()=>PlantPass.Window.RecordFace(0,64));
            PlantPass.Window.CheckFaces(0,false);
            Reject(()=>PlantPass.Window.CheckFaces(0,true));
            Reject(()=>PlantPass.Window.CheckFaces(5,true));
            Reject(()=>PlantPass.Window.CheckFaces(7,true));
            Reject(()=>PlantPass.Window.CheckFaces(1,false));
            Reject(()=>window.Bind());
            window.Begin(false);
            if(window.Bind() || window.Pending!=0)
                throw new InvalidOperationException("Setup admitted graphics.");
            window.Presented();
            Reject(()=>window.Take(false));
            window.Begin(true);
            Reject(()=>window.Presented());
            if(!window.Bind() || window.Pending!=2)
                throw new InvalidOperationException("Missing early camera reservation.");
            Reject(()=>window.Bind());
            Reject(()=>window.Take(true));
            window.Presented();
            Reject(()=>window.Begin(true));
            window.CancelUnsubmitted(window.Take(true));
            int ticket=window.Take(false);
            Reject(()=>window.Take(false));
            window.Resolve(ticket,true);
            var fullMirror=new PlantPass.Window();
            for(int i=0;i<PlantPass.Window.Depth;i++) fullMirror.Reserve(true);
            Reject(()=>fullMirror.Begin(true));
            if(fullMirror.Pending!=PlantPass.Window.Depth)
                throw new InvalidOperationException("A failed mirror booking leaked the direct slot.");
            var surfaces=new PlantPass.Window();
            int main=surfaces.Reserve(false),water=surfaces.Reserve(true),retired=0;
            surfaces.MarkSubmitted(main);
            surfaces.MarkSubmitted(water);
            Reject(()=>surfaces.CancelUnsubmitted(water));
            Reject(()=>surfaces.MarkSubmitted(main));
            surfaces.WhenIdle(()=>retired++);
            surfaces.WhenIdle(()=>retired++);
            surfaces.Resolve(water,true);
            if(retired!=0) throw new InvalidOperationException("Water released before the reader finished.");
            surfaces.Resolve(main,true);
            if(retired!=2) throw new InvalidOperationException("Verified targets were not retired.");
            int unverified=surfaces.Reserve(false);
            surfaces.MarkSubmitted(unverified);
            surfaces.WhenIdle(()=>retired++);
            surfaces.Resolve(unverified,false);
            surfaces.Resolve(unverified,true);
            if(retired!=2) throw new InvalidOperationException("Released a quarantined camera target.");
            for(int i=0;i<PlantPass.Window.Depth;i++) window.Reserve(false);
            Reject(()=>window.Reserve(false));
            int mirror=window.Reserve(true);
            window.CancelUnsubmitted(mirror);
            if(window.Pending!=PlantPass.Window.Depth) throw new InvalidOperationException("Lost a viewer marker.");
            window.Resolve(0,true);
            if(window.Reserve(false)!=0) throw new InvalidOperationException("A confirmed slot did not return.");
            window.Resolve(0,false);
            window.Resolve(0,true);
            Reject(()=>window.CancelUnsubmitted(0));
            Reject(()=>window.Reserve(true));
            if(!window.Failed || !window.Held(0)) throw new InvalidOperationException("Unproven work released.");
        }
#endif

        internal static bool StorageBlocked=>
#if UNITY_EDITOR
            PlantGroup.Budget.Blocked || SiteTable.Budget.Blocked ||
#endif
            RidgePlantSubmission.Viewer.Blocked || RidgePlantSubmission.Cleanup.Blocked;

#if UNITY_EDITOR
        // Only selected, authorized sites acquire a row. The table belongs to
        // one field and one viewer. Reordering draws changes indices, never
        // the site's original transform or the inverse used for its normals.
        private sealed class SiteTable
        {
            internal static readonly RidgePlantSubmission.StorageBudget Budget=new("resident");
            private const int RowBytes=RidgePlantSubmission.MatrixBytes+RidgePlantSubmission.NormalBytes+sizeof(int);
            private RidgePlantSubmission.StorageBudget.Reservation? reservation;
            private GraphicsBuffer? poses,normals,selection;
            private readonly MaterialPropertyBlock properties=new();
            private readonly Matrix4x4[] pending=new Matrix4x4[Capacity];
            private readonly Normals[] axes=new Normals[Capacity];
            private int[] slots=Array.Empty<int>(),visible=Array.Empty<int>();
            private int stored,buffered,valid,begin,end;
            private int? submitted;
            internal Func<int,int,GraphicsBuffer>? Allocate;
            internal int Uploaded;
            internal Action<Action>? DelayRelease;
            internal void MarkSubmitted(int frame)=>submitted=frame;
            private Material? canopy,bark;
            internal int Size=>slots.Length;
            internal int Count=>stored+buffered;

            private static long MaxRows(long bytes)=>Math.Min(int.MaxValue,bytes/RidgePlantSubmission.MatrixBytes);
            internal static bool Fits(int rows,long bytes)=>rows>0 && rows<=MaxRows(bytes);

            private GraphicsBuffer Create(int rows,int stride)
            {
                if(Allocate!=null) return Allocate(rows,stride);
                return new GraphicsBuffer(GraphicsBuffer.Target.Structured,rows,stride);
            }

            internal bool Start(int rows,bool reset)
            {
                // A replacement catalogue may have exactly the same size.
                // Its first slot cannot alias a queued draw's old generation.
                if(rows>Size || (reset && submitted.HasValue))
                {
                    Clear();
                    // The largest of the three buffers defines the addressable
                    // rows. Charge all three before creating any of them.
                    reservation=Budget.Reserve((long)rows*RowBytes,MaxRows(SystemInfo.maxGraphicsBufferSize)*RowBytes);
                    try
                    {
                        slots=new int[rows];
                        visible=new int[rows];
                        poses=Create(rows,RidgePlantSubmission.MatrixBytes);
                        normals=Create(rows,RidgePlantSubmission.NormalBytes);
                        selection=Create(rows,sizeof(int));
                        if(!poses.IsValid() || !normals.IsValid() || !selection.IsValid())
                        {
                            Clear();
                            return false;
                        }
                        properties.SetBuffer("_PlantPoses",poses);
                        properties.SetBuffer("_PlantNormals",normals);
                        properties.SetBuffer("_PlantRows",selection);
                    }
                    catch(Exception error)
                    {
                        Clear();
                        if(error is OutOfMemoryException or UnityException or ArgumentException or
                            InvalidOperationException or NotSupportedException) return false;
                        throw;
                    }
                }
                else if(reset)
                {
                    Array.Clear(slots,0,rows);
                    stored=buffered=valid=0;
                }
                begin=rows;
                end=0;
                return true;
            }

            // A stand is append-only. Its local index is shared across LODs.
            // The base changes only when this catalogue is rebuilt.
            internal bool Choose(Stand source,int first,int[] selected,int start,int count,int output)
            {
                int origin=first+source.First;
                for(int i=0;i<count;i++)
                {
                    int local=selected[start+i];
                    ref int slot=ref slots[origin+local];
                    if(slot==0)
                    {
                        var pose=source.Matrices[local];
                        if(!Normals.TryAffine(pose,out axes[buffered])) return false;
                        pending[buffered++]=pose;
                        slot=Count;
                        if(buffered==pending.Length) Flush();
                    }
                    int at=output+i;
                    if(at<valid && visible[at]==slot-1) continue;
                    visible[at]=slot-1;
                    if(at<begin) begin=at;
                    if(at>=end) end=at+1;
                }
                return true;
            }

            private void Flush()
            {
                if(buffered==0) return;
                poses!.SetData(pending,0,stored,buffered);
                normals!.SetData(axes,0,stored,buffered);
                stored+=buffered;
                buffered=0;
            }

            internal void Publish(int rows)
            {
                Flush();
                // A lens change can leave all row addresses intact. Publish
                // at most one range, including newly exposed trailing rows.
                if(end>begin)
                {
                    // Standard SetData storage stays driver-synchronized.
                    // A mapped writer would require a completed page instead.
                    selection!.SetData(visible,begin,begin,end-begin);
                }
                valid=rows;
                Uploaded=Math.Max(0,end-begin);
            }

            internal void Refresh(Material wood,Material leaves)
            {
                static void Copy(ref Material? target,Material source)
                {
                    if(!target || target!.shader!=source.shader)
                    {
                        Release(ref target);
                        target=new Material(source){hideFlags=HideFlags.HideAndDontSave};
                    }
                    target!.CopyPropertiesFromMaterial(source);
                    target.EnableKeyword(RidgePlantSubmission.Keyword);
                }
                Copy(ref bark,wood);
                Copy(ref canopy,leaves);
            }

            internal void Draw(RenderParams settings,Mesh mesh,bool leaf,int start,int count)
            {
                properties.SetInteger("_PlantFirst",start);
                settings.matProps=properties;
                settings.material=leaf ? canopy! : bark!;
                Graphics.RenderMeshPrimitives(settings,mesh,0,count);
            }

            private static void Release(ref Material? material)
            {
                if(!material) return;
                if(Application.isPlaying) UnityEngine.Object.Destroy(material);
                else UnityEngine.Object.DestroyImmediate(material);
                material=null;
            }

            internal void Inspect(int length,Action<Matrix4x4[],Normals[],int[]> visit)
            {
                var transforms=new Matrix4x4[Count];
                var basis=new Normals[Count];
                var rows=new int[length];
                poses!.GetData(transforms,0,0,Count);
                normals!.GetData(basis,0,0,Count);
                selection!.GetData(rows,0,0,length);
                visit(transforms,basis,rows);
            }

            internal void Clear()
            {
                properties.Clear();
                slots=visible=Array.Empty<int>();
                stored=buffered=valid=0;
                if(reservation!=null)
                {
                    static Action? Buffer(GraphicsBuffer? buffer)=>buffer==null ? null : buffer.Dispose;
                    static Action? Paint(Material? material)=>material==null ? null : ()=>Release(ref material);
                    var cleanup=new RidgePlantSubmission.Cleanup(reservation.Dispose,
                        Buffer(poses),Buffer(normals),Buffer(selection),Paint(bark),Paint(canopy));
                    if(submitted.HasValue) Retire(selection!,cleanup.Run);
                    else cleanup.Run();
                }
                reservation=null;
                submitted=null;
                poses=normals=selection=null;
                bark=canopy=null;
            }

            // Capture only detached GPU objects. Late callbacks cannot reach
            // the next field's buffers, site indices or viewer selection.
            private void Retire(GraphicsBuffer rows,Action finish)
            {
                if(DelayRelease!=null) { DelayRelease(finish); return; }
                new RidgePlantSubmission.Consumption().Retire(rows,submitted==Time.frameCount,finish);
            }
        }
#endif

        // Keep the public cube independent. A real viewer knows both targets,
        // so a lower-resolution mirror cannot inherit the main target's pixels.
        // Use the two actual targets. The source view applied to a reflected
        // world box has the same x/y span as RiverMirror, including its image
        // reversal and oblique depth clip. No depth cutoff from that clip is
        // used to reject a caster, a main-camera row or a whole terrain sector.
        private readonly struct MirrorDetail
        {
            private readonly Vector4 right,up,forward;
            private readonly float near,focal;
            internal readonly float Ratio;
            internal MirrorDetail(Matrix4x4 view,float near,float directFocal,float mirrorFocal)
            {
                right=view.GetRow(0);
                up=view.GetRow(1);
                forward=-view.GetRow(2);
                this.near=near;
                focal=mirrorFocal;
                Ratio=Mathf.Min(1,mirrorFocal/directFocal);
            }
            internal bool Active=>near>0 && focal>0 && float.IsFinite(focal) && Ratio>0 && Ratio<=1;
            private static double Dot(Vector4 row,Vector3 c)=>
                (double)row.x*c.x+(double)row.y*c.y+(double)row.z*c.z+row.w;
            private static double Support(Vector4 row,Vector4 z,double slope,Vector3 e)=>
                Math.Abs(row.x-slope*z.x)*e.x+Math.Abs(row.y-slope*z.y)*e.y+
                Math.Abs(row.z-slope*z.z)*e.z;

            // A side projection is X/Z. For a centre c and increment h its
            // deviation is (X'-X(c)/Z(c)*Z').h / Z(c+h). Use the wind-expanded
            // box and the nearest possible denominator on both screen axes.
            internal bool Fits(Bounds world,float span)=>Project(world,span,out _);

            internal bool Project(Bounds world,float span,out Vector4 footprint)
            {
                footprint=default;
                if(!Active || !(span>0)) return false;
                double projected=Measure(Reflected(world),out var rect);
                if(!(projected<=span)) return false;
                footprint=rect;
                return true;
            }

            // Full width of the larger screen axis, with the exact same
            // projection guard for a native eye and an oblique river eye.
            internal double Measure(Bounds box,out Vector4 footprint)
            {
                footprint=default;
                if(!Active) return double.PositiveInfinity;
                var c=box.center;
                var e=box.extents;
                double z=Dot(forward,c);
                double closest=z-Support(forward,default,0,e);
                if(!(closest>near && double.IsFinite(z))) return double.PositiveInfinity;
                double x=Dot(right,c)/z,y=Dot(up,c)/z;
                double width=Support(right,forward,x,e)*focal*1.0001/closest;
                double height=Support(up,forward,y,e)*focal*1.0001/closest;
                footprint=new Vector4((float)(x*focal-width),(float)(y*focal-height),
                    (float)(x*focal+width),(float)(y*focal+height));
                return 2*Math.Max(width,height);
            }
        }

        // A filtered reflection sees a footprint of distant blades rather
        // than every separate spray. Cover the entire projected wind envelope
        // in MaxSpanPixels cells. A row is redundant only when the same stand,
        // species, sector and material already represent ALL of those cells.
        // Keep the real pose for each newly covered cell and every edge case.
        // This is a density LOD, never an occluder or a visibility decision.
        private sealed class SprayFootprint
        {
            // Fixed scratch shared across serial stands. Each key stores the
            // actual signed tile coordinates. Collisions can cost extra rows,
            // but can never drop a distinct projected tile or retain a frame.
            internal const int Side=128;
            private readonly ulong[] cells=new ulong[Side*Side];
            private uint generation;
            internal void Begin()
            {
                generation=unchecked(generation+1);
                if(generation!=0) return;
                Array.Clear(cells,0,cells.Length);
                generation=1;
            }

            internal bool Covered(Vector4 bounds)
            {
                if(!(bounds.x<=bounds.z && bounds.y<=bounds.w &&
                    bounds.x>short.MinValue*MaxSpanPixels && bounds.y>short.MinValue*MaxSpanPixels &&
                    bounds.z<short.MaxValue*MaxSpanPixels && bounds.w<short.MaxValue*MaxSpanPixels)) return false;
                int x0=Mathf.FloorToInt(bounds.x/MaxSpanPixels),x1=Mathf.FloorToInt(bounds.z/MaxSpanPixels);
                int y0=Mathf.FloorToInt(bounds.y/MaxSpanPixels),y1=Mathf.FloorToInt(bounds.w/MaxSpanPixels);
                if(x1-x0>1 || y1-y0>1 || generation==0) return false;
                bool covered=true;
                for(int y=y0;y<=y1;y++)
                    for(int x=x0;x<=x1;x++)
                    {
                        int slot=(y&(Side-1))*Side+(x&(Side-1));
                        ulong key=unchecked(((ulong)generation<<32)|((ulong)(ushort)y<<16)|(ushort)x);
                        if(cells[slot]==key) continue;
                        cells[slot]=key;
                        covered=false;
                    }
                return covered;
            }
        }

#if UNITY_EDITOR
        private static void CheckMirrorDetail()
        {
            var spray=new SprayFootprint();
            spray.Begin();
            var tile=new Vector4(-1,-1,1,1);
            if(spray.Covered(tile) || !spray.Covered(tile) ||
                spray.Covered(new Vector4(3,1,5,2)) ||
                spray.Covered(tile+Vector4.one*(MaxSpanPixels*SprayFootprint.Side)) ||
                spray.Covered(tile) || !spray.Covered(tile))
                throw new InvalidOperationException("Plant reflection footprint reused an uncovered tile.");
            spray.Begin();
            if(spray.Covered(tile) || spray.Covered(new Vector4(0,0,12,12)))
                throw new InvalidOperationException("Plant reflection crossed stands or exceeded its footprint.");
            var view=Matrix4x4.identity;
            var optics=new MirrorDetail(view,.1f,1200,600);
            var box=new Bounds(new Vector3(0,2*ValleyFall.Water,-100),Vector3.one);
            if(!optics.Active || optics.Ratio!=.5f || !optics.Fits(box,7) || optics.Fits(box,6) ||
                default(MirrorDetail).Fits(box,7) ||
                new MirrorDetail(view,.1f,1200,1200).Fits(box,7))
                throw new InvalidOperationException("Plant reflection target or span changed.");
            box.center+=Vector3.right*50;
            if(optics.Fits(box,7))
                throw new InvalidOperationException("Off-axis plant footprint ignored perspective.");
            box.center=new Vector3(0,2*ValleyFall.Water,-.5f);
            if(optics.Fits(box,float.MaxValue))
                throw new InvalidOperationException("Near-plane reflection was reduced.");
        }
#endif
        // Use the chart on both outer returns only when the complete
        // displaced tile clears the mainland tide sheet and southern wake.
        // Metres in the camera, millimetres in the survey. Unknown edges stay wet.
        private const int WaterPadX=550,WaterPadZ=50;
        internal static bool OnReturn(RidgeMap map,float x,float z,int span)
        {
            int half=span*500;
            return Math.Abs((double)x)*1000>map.LandMargin+half+WaterPadX &&
                (double)z*1000>RidgeMap.TidalJoin+half+WaterPadZ;
        }

        // Reach uses integral metre centres and the even survey pitch.
        // ValleySea triangulates only the wet part of its survey. Keep
        // the whole displaced chart rectangle, any active mouth,
        // and every tributary cell adjacent to a flooded station, even
        // when the neighbouring shore would be entirely above water.
        internal static bool DryCoast(RidgeMap map,float x,float z,int span)
        {
            if(x!=(int)x || z!=(int)z)return false;
            int u=RidgeLayout.OriginX+(int)x*1000,v=map.MainY-(int)z*1000;
            int half=span*500,dx=half+WaterPadX,dz=half+WaterPadZ;
            // Match the expanded water bounds, including roundoff.
            // Across the seam every RiverBanks.TributarySurface cell
            // either meets an active mouth or lies within one pitch
            // of a station indexed by RidgeMap.BankSections.
            if(v+dz>=map.ShelfTop)
            {
                if(map.TidalWalls.Length==0 ||
                    map.NorthOutletHalf>0 && Math.Abs(u-RidgeLayout.OriginX)<=map.NorthOutletHalf+dx ||
                    map.TidalBank(u,v,dx+RidgeMap.ReliefPitch,dz+RidgeMap.ReliefPitch))return false;
            }
            return map.Coast.Dry(u,v,dx,dz);
        }

        // Public Foothills geometry only. Keep one lattice per immutable
        // survey, independent of vegetation, structures, fog and
        // seats. The inner rectangle is the regular 2 m lattice produced by
        // ValleyTerrain.Foothills. Exclude the moving tidal seams and mouth,
        // the southern wake and every cell lacking complete terrain triangles.
        private sealed class ReceiverTerrain
        {
            private const int Pitch=RidgeMap.ReliefPitch/1000, Step=4*Pitch;
            private const int Start=RidgeMap.DrainageStart/1000;
            private readonly int side,rows;
            private readonly float[] knots;
            private readonly int pitchStride;
            internal readonly RidgeMap Map;
            private Vector3 eye,mirror;
            private bool surface,wet;
            internal bool Applicable=>horizon || wet;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            // A study may claim the paired survey only for this exact binding.
            // Unknown optics or survey keep the normal conservative envelope.
            internal bool BoundWet(RidgeMap? map,Vector3 viewer)
            {
                if(!ReferenceEquals(map,Map) || !surface || !horizon ||
                    !viewer.Equals(eye) || !openings.Matches(viewer))
                    throw new InvalidOperationException("Stale landscape terrain receiver binding.");
                return wet;
            }
#endif
            private MirrorDetail lens;
            private float halfWidth,halfHeight;
            private readonly ulong[] water=new ulong[64];
            private readonly List<Vector3> channels=new();
            private float bottom=float.PositiveInfinity,top=float.NegativeInfinity;
            private bool horizon;
            // Four cube sides, with an angular interval on each. The
            // logarithmic depth layers are conservative visibility evidence,
            // never draw cutoffs. Unknown cells retain the source selection.
            private const int Bins=128, Layers=56, Directions=4*Bins;
            private readonly struct HorizonCell
            {
                internal readonly Vector2 Direct,Mirror,Other;
                internal HorizonCell(Vector2 direct,Vector2 mirror,Vector2 other)
                {
                    Direct=direct;
                    Mirror=mirror;
                    Other=other;
                }
            }
            private readonly HorizonCell[] ranges=new HorizonCell[Directions*Layers];
            private static int Distance(int slot)=>slot<16 ? 2*(slot+1) :
                ((9+(slot%8))*2)<<(slot/8-1);
            private static readonly int[] depths=DepthMap();
            private static int[] DepthMap()
            {
                var result=new int[Distance(Layers-1)+1];
                int i=-1;
                for(int j=0;j<result.Length;j++)
                {
                    if(i+1<Layers && Distance(i+1)<=j) i++;
                    result[j]=i*Directions;
                }
                return result;
            }
            internal ReceiverTerrain(RidgeMap map)
            {
                Map=map;
                side=Math.Max(0,(map.LandMargin/1000-2*Pitch)/Step);
                rows=Math.Max(0,((map.MainY-map.ShelfTop)/1000-Start-2*Pitch)/Step);
                int stride=checked(2*side);
                pitchStride=checked(stride*(Step/Pitch)+1);
                knots=new float[checked((rows*(Step/Pitch)+1)*pitchStride)];
                int firstX=RidgeLayout.OriginX-side*Step*1000;
                for(int j=0;j<=rows*(Step/Pitch);j++)
                for(int i=0;i<pitchStride;i++)
                    knots[j*pitchStride+i]=map.Grade(firstX+i*RidgeMap.ReliefPitch,
                        map.MainY-Start*1000-j*RidgeMap.ReliefPitch)*.001f;
                for(int z=0;z<rows;z++)
                for(int x=-side;x<side;x++)
                {
                    float low=float.PositiveInfinity,high=float.NegativeInfinity;
                    for(int j=0;j<=Step/Pitch;j++)
                    for(int i=0;i<=Step/Pitch;i++)
                    {
                        float h=knots[(z*(Step/Pitch)+j)*pitchStride+(x+side)*(Step/Pitch)+i];
                        low=Mathf.Min(low,h);
                        high=Mathf.Max(high,h);
                    }
                    bottom=Mathf.Min(bottom,low-.25f);
                    top=Mathf.Max(top,high+.25f);
                    if(z==0 || low<=ValleyFall.Water+.02f)
                        channels.Add(new Vector3((x+.5f)*Step,ValleyFall.Water,Start+(z+.5f)*Step));
                }
            }

            // Bound the complete angular slice from its supporting lattice
            // vertices, including both sides of an exact tile edge. Even the
            // furthest slice spans only 2*Distance(Layers-1)/Bins metres.
            // Grouping neighbouring 8 m cells here used the high bank as
            // the waterline and the channel bed as the crest, losing both
            // halves of the reflected occlusion proof at grazing angles.
            private bool Heights(float x,float z,float dx,float dz,out float lo,out float hi)
            {
                lo=float.PositiveInfinity;
                hi=float.NegativeInfinity;
                int x0=Mathf.FloorToInt((x-dx-.02f)/Pitch)+side*(Step/Pitch);
                int x1=Mathf.CeilToInt((x+dx+.02f)/Pitch)+side*(Step/Pitch);
                int z0=Mathf.FloorToInt((z-dz-.02f-Start)/Pitch);
                int z1=Mathf.CeilToInt((z+dz+.02f-Start)/Pitch);
                if(x0<0 || z0<0 || x1>=pitchStride || z1>rows*(Step/Pitch))return false;
                for(int j=z0;j<=z1;j++)
                for(int i=x0;i<=x1;i++)
                {
                    float h=knots[j*pitchStride+i];
                    lo=Mathf.Min(lo,h);
                    hi=Mathf.Max(hi,h);
                }
                // A reduced DistantWatershed patch pins its boundary and
                // stays within two 5 cm midpoint errors of the source
                // triangles. Include that bound and a rounding allowance.
                lo-=.125f;
                hi+=.125f;
                return lo<=hi;
            }

            // Each bit covers the entire wedge BETWEEN two successive
            // samples. Missing only a single unsampled piece can invalidate
            // the crossing proof. Project the observed footprint conservatively
            // onto the four existing horizontal faces, never into a cube draw.
            private sealed class Openings
            {
                private readonly ulong[] interrupted=new ulong[Directions];
                private Vector3 origin;
                private bool valid,any;
                internal void Reset(Vector3 position)
                {
                    origin=position;
                    valid=float.IsFinite(origin.x) && float.IsFinite(origin.z);
                    if(any) Array.Clear(interrupted,0,interrupted.Length);
                    any=false;
                }
                internal bool Matches(Vector3 position)=>valid && (!any ||
                    (origin.x==position.x && origin.z==position.z));
                internal bool Break(int direction,int layer)=>
                    (interrupted[direction]&(1UL<<layer))!=0;
                internal void Add(Rect box,float support=0)
                {
                    float pad=support+.02f;
                    float l=box.xMin-origin.x-pad,r=box.xMax-origin.x+pad;
                    float b=box.yMin-origin.z-pad,t=box.yMax-origin.z+pad;
                    if(!(box.width>0 && box.height>0 && l<r && b<t &&
                         float.IsFinite(l) && float.IsFinite(r) && float.IsFinite(b) && float.IsFinite(t)))
                    {
                        valid=false;
                        return;
                    }
                    any=true;
                    Mark(0,l,r,b,t);
                    Mark(Bins,-r,-l,b,t);
                    Mark(2*Bins,b,t,l,r);
                    Mark(3*Bins,-t,-b,l,r);
                }
                private void Mark(int face,float near,float far,float start,float stop)
                {
                    if(far<=0 || near>Distance(Layers-1) || start>far || stop< -far) return;
                    // Each face uses positive axial depth and signed transverse
                    // slope. Include exact depth and angular edges on both sides.
                    int first=near<1 ? 0 : depths[Mathf.CeilToInt(near)-1]/Directions+1;
                    int last=far>=Distance(Layers-1) ? Layers-1 : depths[(int)far]/Directions+1;
                    ulong mask=RowMask(first,last);
                    float lo=start>=0 ? start/far : near>0 ? Mathf.Max(-1,start/near) : -1;
                    float hi=stop<=0 ? stop/far : near>0 ? Mathf.Min(1,stop/near) : 1;
                    int left=Mathf.Max(0,Mathf.FloorToInt((1+lo)*(Bins/2)-.001f));
                    int right=Mathf.Min(Bins-1,Mathf.FloorToInt((1+hi)*(Bins/2)+.001f));
                    for(int i=left;i<=right;i++) interrupted[face+i]|=mask;
                }
            }
            private readonly Openings openings=new();
            internal void Observe(Vector3 position,RidgeFootingCuts.Index? cuts,List<ValleyMesh.Apron>? aprons)
            {
                openings.Reset(position);
                if(cuts!=null)
                    for(int j=0;j<cuts.PadCount;j++)
                        if(cuts.Opening(j,out var box)) openings.Add(box);
                // WithoutAprons visits triangles touching Bounds. Include
                // the maximum footprint of a reduced lattice triangle too.
                if(aprons!=null)
                    foreach(var apron in aprons)
                        if(apron.CutShoe) openings.Add(apron.Bounds,2*Pitch);
            }

            // Convert all possible sight lines to intervals of vertical
            // slope over the dominant horizontal axis. A single high point
            // cannot hide anything from below the terrain. First prove all
            // rays above it, then below, inside the covered rectangle and
            // beyond the direct near plane or the physical mirror water cut.
            private struct Horizon
            {
                private float first;
                private bool seen;
                private Vector2 primary,other;
                internal Vector2 Primary=>primary;
                internal Vector2 Other=>other;
                // Retain completed proofs, never a pending first sample.
                internal void Interrupt()=>seen=false;
                private static bool Merge(ref Vector2 a,Vector2 b)
                {
                    if(!(a.x<a.y && b.x<b.y && b.y>a.x && b.x<a.y))return false;
                    a.x=Mathf.Min(a.x,b.x);
                    a.y=Mathf.Max(a.y,b.y);
                    return true;
                }
                internal void Sample(float floor,float ceiling)
                {
                    if(seen && first<floor)
                    {
                        // The reflected eye starts under water. A near bank
                        // can block a steep interval while a second ridge
                        // blocks a shallow one beyond it. Never bridge the
                        // exposed gap, even when the intervals just touch.
                        var band=new Vector2(first,floor);
                        if(Merge(ref primary,band))
                        {
                            if(Merge(ref primary,other))other=default;
                        }
                        else
                        {
                            if(!Merge(ref other,band) && floor-first>other.y-other.x)other=band;
                            if(other.y-other.x>primary.y-primary.x)(primary,other)=(other,primary);
                        }
                    }
                    if(!seen || ceiling<first) first=ceiling;
                    seen=true;
                }
            }

            private void BuildHorizon(float entry)
            {
                for(int i=0;i<Directions;i++)
                {
                    bool east=i<2*Bins;
                    float sign=(i/Bins&1)==0 ? 1 : -1;
                    float slope=(2*(i%Bins)+1-Bins)/(float)Bins;
                    Horizon main=default,reflected=default;
                    for(int k=0;k<Layers;k++)
                    {
                        int at=Distance(k);
                        float x=eye.x+at*(east ? sign : slope);
                        float z=eye.z+at*(east ? slope : sign);
                        float pad=at/(float)Bins;
                        if(openings.Break(i,k))
                        {
                            main.Interrupt();
                            reflected.Interrupt();
                        }
                        else if(Heights(x,z,east ? 0 : pad,east ? pad : 0,out float lo,out float hi))
                        {
                            float inv=1f/at;
                            if(at>entry) main.Sample((lo-eye.y)*inv,(hi-eye.y)*inv);
                            reflected.Sample((lo-mirror.y)*inv,
                                (Mathf.Max(hi,ValleyFall.Water+.02f)-mirror.y)*inv);
                        }
                        ranges[k*Directions+i]=new HorizonCell(main.Primary,reflected.Primary,reflected.Other);
                    }
                }
            }

            private bool Screened(Bounds box,bool reflected,bool waterTile=false)
            {
                if(!horizon) return false;
                return Occluded(ranges,box.center-(reflected ? mirror : eye),box.extents,reflected,waterTile);
            }

            private static bool Occluded(HorizonCell[] ranges,Vector3 d,Vector3 e,bool reflected,bool waterTile)
            {
                bool east=Mathf.Abs(d.x)>=Mathf.Abs(d.z);
                // A near receiver can cross the diagonal between two
                // horizon faces. Require coverage on BOTH before dropping
                // the tile. The angular ranges already account for cuts.
                if(waterTile && Mathf.Abs(Mathf.Abs(d.x)-Mathf.Abs(d.z))<=e.x+e.z+.04f)
                    return ScreenedFace(ranges,d,e,reflected,true,true) && ScreenedFace(ranges,d,e,reflected,false,true);
                return ScreenedFace(ranges,d,e,reflected,east,waterTile);
            }

            private static bool ScreenedFace(HorizonCell[] ranges,Vector3 d,Vector3 e,bool reflected,bool east,bool waterTile)
            {
                float axis=east ? d.x : d.z, extent=east ? e.x : e.z;
                float cross=east ? d.z : d.x, span=east ? e.z : e.x;
                float nearSide=Mathf.Abs(axis)-extent-.01f;
                float farSide=Mathf.Abs(axis)+extent+.01f;
                if(!(nearSide>2 && (waterTile || Mathf.Abs(cross)+span<nearSide))) return false;
                int depthSlot=depths[Math.Min(depths.Length-1,(int)nearSide)];
                if(depthSlot<0) return false;
                float a=1/nearSide,b=1/farSide;
                float start=cross-span-.005f,stop=cross+span+.005f;
                int l=(int)((1+start*(start<0 ? a : b))*(Bins/2));
                int r=(int)((1+stop*(stop>0 ? a : b))*(Bins/2));
                if(waterTile)
                {
                    // Only rays on this face have transverse slope in
                    // [-1,1]. Reserve the boundary bin on both faces.
                    l=Mathf.Clamp(l,0,Bins-1);
                    r=Mathf.Clamp(r,0,Bins-1);
                }
                else if(l<0 || r>=Bins || r-l>6) return false;
                if(r<l)return false;
                float low=d.y-e.y-.01f,high=d.y+e.y+.01f;
                low*=low<0 ? a : b;
                high*=high>0 ? a : b;
                int first=depthSlot+(east ? 0 : 2*Bins)+(axis<0 ? Bins : 0);
                for(int j=l;j<=r;j++)
                {
                    var cell=ranges[first+j];
                    var band=reflected ? cell.Mirror : cell.Direct;
                    if(low>band.x && high<band.y)continue;
                    if(!(reflected && low>cell.Other.x && high<cell.Other.y))return false;
                }
                return true;
            }

            internal static void Check()
            {
                // An opening strictly between 4 m and 6 m touches both
                // central bins, neither flank nor the opposite observer.
                var mask=new Openings();
                mask.Reset(default);
                mask.Add(new Rect(4.9f,-.1f,.2f,.2f));
                int mid=Bins/2;
                if(!mask.Break(mid,2) || !mask.Break(mid-1,2) || mask.Break(mid,1) ||
                   mask.Break(mid,3) || mask.Break(mid+Bins,2) || mask.Break(mid+8,2) ||
                   mask.Matches(Vector3.right) || !mask.Matches(default))
                    throw new InvalidOperationException("Footing interrupted the wrong terrain wedge.");
                mask.Reset(Vector3.right);
                if(mask.Break(mid,2) || !mask.Matches(Vector3.right))
                    throw new InvalidOperationException("Previous observer footing survived a cut.");
                mask.Add(new Rect(float.NaN,0,1,1));
                if(mask.Matches(Vector3.right))
                    throw new InvalidOperationException("Invalid footing coverage accepted.");
                Horizon gap=default;
                gap.Sample(1,2);
                gap.Interrupt();
                gap.Sample(5,6);
                if(gap.Primary.y>gap.Primary.x)
                    throw new InvalidOperationException("Terrain proved across a footing aperture.");
                gap.Sample(8,9);
                gap.Interrupt();
                gap.Sample(10,11);
                gap.Sample(12,13);
                if(gap.Primary.x!=6 || gap.Primary.y!=8)
                    throw new InvalidOperationException("Disconnected screens became a continuous occluder.");
                Horizon test=default;
                test.Sample(4,8);
                test.Sample(1,3);
                if(test.Primary.y>test.Primary.x)
                    throw new InvalidOperationException("Underside of a single ridge is not a screen.");
                test.Sample(5,6);
                test.Sample(1,2);
                if(test.Primary.x!=3 || test.Primary.y!=5)
                    throw new InvalidOperationException("Terrain horizon lost its full-coverage interval.");
                for(int i=0;i<Layers;i++)
                    if(depths[Distance(i)]!=i*Directions || depths[Distance(i)-1]!=(i-1)*Directions)
                        throw new InvalidOperationException("Invalid horizon depth boundary.");
                if((RowMask(2,7)&RowMask(7,9))==0 || (RowMask(2,7)&RowMask(8,9))!=0 ||
                   RowMask(0,63)!=ulong.MaxValue || RowMask(63,63)!=(1UL<<63))
                    throw new InvalidOperationException("Water aperture lost an edge cell.");
                float level=ValleyFall.Water,dry=level+.5f;
                if(WetCell(dry,dry,dry,dry) || !WetCell(level,dry,dry,dry) ||
                    !WetCell(dry,level,dry,dry) || !WetCell(dry,dry,level,dry) ||
                    !WetCell(dry,dry,dry,level) || !WetCell(dry,dry,dry,float.NaN))
                    throw new InvalidOperationException("Lost a flooded or unresolved channel corner.");
                // The positive X/Z diagonal at 3 m is in depth layer
                // zero. A gap on either side must retain the receiver.
                var faces=new HorizonCell[Directions];
                var cover=new HorizonCell(new Vector2(-1,1),default,default);
                Array.Fill(faces,cover);
                var delta=new Vector3(3,0,3);
                var size=new Vector3(.25f,.1f,.25f);
                if(!Occluded(faces,delta,size,false,true) || Occluded(faces,delta,size,true,true))
                    throw new InvalidOperationException("Water screen confused direct and reflected coverage.");
                for(int j=Bins-1;j<Directions;j+=2*Bins)
                {
                    faces[j]=default;
                    if(Occluded(faces,delta,size,false,true))
                        throw new InvalidOperationException("Incomplete horizon hid a diagonal receiver.");
                    faces[j]=cover;
                }
                // From beneath a river the near and far banks can each
                // screen a distinct part of the reflected view. Keep the
                // bright slit between them and anything protruding into it.
                Array.Fill(faces,new HorizonCell(default,gap.Primary,gap.Other));
                bool Hidden(float slope,float radius=.01f)=>Occluded(faces,new Vector3(3,3*slope,0),
                    new Vector3(.01f,radius,.01f),true,false);
                if(!Hidden(7) || !Hidden(11.5f) || Hidden(9) || Hidden(13) ||
                    Hidden(11.5f,2) || Occluded(faces,new Vector3(3,21,0),size,false,false))
                    throw new InvalidOperationException("Reflected bank coverage crossed an exposed gap.");
                faces[mid]=new HorizonCell(default,gap.Primary,default);
                if(Hidden(11.5f))
                    throw new InvalidOperationException("One incomplete angular bin hid reflected foliage.");
            }

            internal void Frame(Camera source,Views planes,MirrorDetail detail,int width,int height)
            {
                horizon=wet=false;
                surface=side>0 && rows>0 && (source.cullingMask&1)!=0 &&
                    (source.cullingMask&(1<<RiverMirror.Landscape))!=0 &&
                    !source.orthographic && !source.stereoEnabled && !source.usePhysicalProperties &&
                    source.nearClipPlane>0 && source.farClipPlane>source.nearClipPlane;
                if(!surface) return;
                eye=source.transform.position;
                if(!openings.Matches(eye)) return;
                mirror=new Vector3(eye.x,2*ValleyFall.Water-eye.y,eye.z);
                var p=source.projectionMatrix;
                float diagonal=Mathf.Sqrt(1+1/(p.m00*p.m00)+1/(p.m11*p.m11));
                // Keep the full broad selection if the altitude is many
                // times the relief. There is little opportunity for a usable
                // horizon and the source's hierarchy is cheaper in that case.
                horizon=eye.y<top+4*(top-bottom);
                if(!horizon) return;
                BuildHorizon((source.nearClipPlane+.02f)*diagonal);
                lens=detail;
                // Both paths use the same actual reflection target. Unknown
                // optics or a custom camera retain all reflection work.
                if(!lens.Active || width<=0 || height<=0 || eye.y<=ValleyFall.Water) return;
                halfWidth=width*.5f;
                halfHeight=height*.5f;
                Array.Clear(water,0,water.Length);
                wet=true;
                // TributarySurface emits only cells touching a flooded
                // station, plus the two end sections. Include every cell
                // touching the datum, independent of the channel index.
                foreach(var cell in channels)
                {
                    Channel(cell,planes);
                    if(!wet) return;
                }
                // Tile the exterior bands to the far plane. Clip each
                // horizontal strip analytically before visiting its tiles.
                float span=source.farClipPlane*diagonal+Step;
                if(!(span>0 && span<=8192)) { wet=false; return; }
                int tile=Step*2;
                while(tile<Mathf.Abs(eye.y-ValleyFall.Water)/8) tile*=2;
                int rear=Mathf.FloorToInt((eye.z-span)/tile),front=Mathf.CeilToInt((eye.z+span)/tile);
                for(int j=rear;j<front && wet;j++)
                {
                    float z=(j+.5f)*tile;
                    float left=eye.x-span,right=eye.x+span;
                    for(int k=0;k<6;k++)
                    {
                        var plane=planes.Direct[k];
                        var n=plane.normal;
                        float support=plane.distance+n.z*z+n.y*ValleyFall.Water+
                            Mathf.Abs(n.z)*(tile*.5f+.1f)+Mathf.Abs(n.y)*2.1f+1;
                        if(n.x>.00001f) left=Mathf.Max(left,-support/n.x-tile*.5f);
                        else if(n.x<-.00001f) right=Mathf.Min(right,-support/n.x+tile*.5f);
                        else if(support<-.25f && Mathf.Abs(eye.x)+span<20000) { left=right+tile;break; }
                    }
                    int first=Mathf.FloorToInt(left/tile),last=Mathf.CeilToInt(right/tile);
                    for(int i=first;i<=last && wet;i++)
                        if(i*tile< -side*Step || (i+1)*tile>side*Step ||
                           j*tile<Start || (j+1)*tile>Start+rows*Step)
                            Reach((i+.5f)*tile,z,tile,planes);
                }
            }

            // Only the upper two-metre tributary lattice is eligible. The
            // southern wake, mouth ties and unsurveyed water retain their
            // complete envelopes. A single 8 m patch beside a low eye can
            // otherwise cover almost the entire reflected target.
            private static bool WetCell(float a,float b,float c,float d)
            {
                const float high=ValleyFall.Water+.02f;
                return !(a>high && b>high && c>high && d>high);
            }

            private void Channel(Vector3 cell,Views planes)
            {
                if(cell.z<Start+Step || RiverMirror.Lit)
                {
                    Reach(cell.x,cell.z,Step,planes);
                    return;
                }
                // All four corners share the same plane. SeaSwell raises
                // a creek by at most .029 m, even a tidal crest by .057 m.
                // ValleyRiver.Vertex changes y only. Include raster and
                // world-coordinate rounding before testing the direct lens.
                var patch=new Bounds(cell,new Vector3(Step+.1f,.2f,Step+.1f));
                if(!GeometryUtility.TestPlanesAABB(planes.Direct,patch) || Screened(patch,false,true)) return;
                // The parent remains conservative at distance. Limit the
                // near work by area, with no list or allocation per camera.
                const int reach=Step*24;
                if((cell-eye).sqrMagnitude>reach*reach)
                {
                    Mark(patch);
                    return;
                }

                float x=cell.x-Step*.5f,z=cell.z-Step*.5f;
                int start=((int)z-Start)/Pitch*pitchStride+(int)x/Pitch+side*(Step/Pitch);
                for(int j=0;j<Step/Pitch && wet;j++)
                for(int i=0;i<Step/Pitch && wet;i++)
                {
                    int k=start+j*pitchStride+i;
                    // RiverBanks.TributarySurface emits every cell adjacent
                    // to a flooded corner. A dry centre is insufficient.
                    if(!WetCell(knots[k],knots[k+1],knots[k+pitchStride],knots[k+pitchStride+1]))continue;
                    var centre=new Vector3(x+(i+.5f)*Pitch,ValleyFall.Water,z+(j+.5f)*Pitch);
                    var tile=new Bounds(centre,new Vector3(Pitch+.1f,.2f,Pitch+.1f));
                    if(GeometryUtility.TestPlanesAABB(planes.Direct,tile) && !Screened(tile,false,true)) Mark(tile);
                }
            }

            private void Reach(float x,float z,int span,Views planes)
            {
                // RiverBanks, ValleySea and the fixed strips include at most
                // ±2 m vertical and ±0.5 m lateral vertex displacement.
                var patch=new Bounds(new Vector3(x,ValleyFall.Water,z),new Vector3(span+1.1f,4.1f,span+.1f));
                if(!GeometryUtility.TestPlanesAABB(planes.Direct,patch) || Screened(patch,false)) return;
                // Refine the north coast and both outer returns. Bound the
                // work to 8 x 8 children per surviving 16 m tile
                // in the same neighbourhood as Channel. Reuse the indexed
                // public chart, independent of buildings or their apertures.
                const int reach=Step*24;
                if(span==Step*2 && !RiverMirror.Lit && (patch.center-eye).sqrMagnitude<=reach*reach &&
                   (z+span*.5f>=Start+rows*Step || OnReturn(Map,x,z,span)))
                {
                    if(DryCoast(Map,x,z,span))return;
                    for(int j=0;j<span && wet;j+=Pitch)
                    for(int i=0;i<span && wet;i+=Pitch)
                    {
                        float u=x-span*.5f+i+Pitch*.5f,v=z-span*.5f+j+Pitch*.5f;
                        var tile=new Bounds(new Vector3(u,ValleyFall.Water,v),new Vector3(Pitch+1.1f,4.1f,Pitch+.1f));
                        if(GeometryUtility.TestPlanesAABB(planes.Direct,tile) && !DryCoast(Map,u,v,Pitch))Mark(tile);
                    }
                    return;
                }
                Mark(patch);
            }

            private void Mark(Bounds patch)
            {
                // ValleyRiver.Reflected offsets its lookup by up to 2.16 m
                // per axis, then a trilinear fetch through mip 4. Include
                // both sides of every filter and a raster guard.
                patch.Expand(2*2.17f);
                if(!RectMask(patch,32,out ulong mask,out int a,out int b))
                {
                    // An eye-straddling look-up can touch the full mirror.
                    wet=false;
                    return;
                }
                for(int j=a;j<=b;j++) water[j]|=mask;
            }

            private static ulong RowMask(int l,int r)=>(ulong.MaxValue<<l)&(ulong.MaxValue>>(63-r));
            private bool RectMask(Bounds box,float guard,out ulong mask,out int a,out int b)
            {
                mask=0;
                a=0; b=-1;
                if(!lens.Project(box,float.MaxValue,out var rect)) return false;
                int l=Mathf.Clamp(Mathf.FloorToInt((rect.x-guard)*32/halfWidth+32),0,63);
                int r=Mathf.Clamp(Mathf.FloorToInt((rect.z+guard)*32/halfWidth+32),0,63);
                a=Mathf.Clamp(Mathf.FloorToInt((rect.y-guard)*32/halfHeight+32),0,63);
                b=Mathf.Clamp(Mathf.FloorToInt((rect.w+guard)*32/halfHeight+32),0,63);
                mask=RowMask(l,r);
                return true;
            }

            internal int Receivers(Views planes,Bounds box,bool count)
            {
                var proof=planes.Shadows;
                if(proof==null || !proof.Active) return 3;
                int mask=proof.Receivers(planes.Direct,planes.Mirror,box);
                if(mask!=0 && surface && proof.Sweep(box,out var travel,out float filter))
                {
                    if((mask&1)!=0 && !Reaches(planes.Direct,box,false,travel,filter)) mask&=~1;
                    if((mask&2)!=0 && !Reaches(planes.Mirror,box,true,travel,filter)) mask&=~2;
                }
                if(count) proof.CountTerrain(mask);
                return mask;
            }

            // Intersect the full, swept directional receiver volume, never
            // the caster alone. Include the furthest sky chord, both lateral
            // forks, normal displacement and the complete PCF/bias envelope.
            // Local lamps keep their original influence. All receiver types
            // remain possible, including moving objects and air.
            private bool Reaches(Plane[] planes,Bounds box,bool reflected,Vector3 travel,float filter)
            {
                const float sky=.125f*3*3*3*3;
                var d=travel;
                var e=box.extents+Vector3.one*(sky*1.02f+filter);
                var c=box.center;
                float first=-sky,last=float.PositiveInfinity;
                if(reflected && d.y<0)
                    last=(c.y+e.y-ValleyFall.Water+.1f)/-d.y;
                int count=reflected ? 4 : 6;
                for(int i=0;i<count;i++)
                {
                    var n=planes[i].normal;
                    float dist=planes[i].distance;
                    if(reflected)
                    {
                        dist+=2*ValleyFall.Water*n.y;
                        n.y=-n.y;
                    }
                    float bound=Vector3.Dot(n,c)+dist+.02f+
                        Mathf.Abs(n.x)*e.x+Mathf.Abs(n.y)*e.y+Mathf.Abs(n.z)*e.z;
                    float velocity=Vector3.Dot(n,d);
                    if(velocity>.00001f) first=Mathf.Max(first,-bound/velocity);
                    else if(velocity<-.00001f) last=Mathf.Min(last,-bound/velocity);
                }
                if(first>last+.02f) return false;
                if(!(last>=first && last<10000 && float.IsFinite(first))) return true;
                // Split long rays before testing the swept extent. Each
                // interval includes its endpoints and a rounding guard.
                int parts=Mathf.Clamp(Mathf.CeilToInt((last-first)/(2*Step)),1,8);
                float radius=(last-first)*.5f/parts;
                var extent=e+new Vector3(Mathf.Abs(d.x),Mathf.Abs(d.y),Mathf.Abs(d.z))*radius;
                for(int i=0;i<parts;i++)
                {
                    var area=new Bounds(c+d*(first+(2*i+1)*radius),2*extent);
                    if(reflected && area.max.y<ValleyFall.Water-.1f) continue;
                    if(Visible(area,reflected)) return true;
                }
                return false;
            }

            internal bool Visible(Bounds box,bool reflected)
            {
                if(reflected && wet && RectMask(box,2,out ulong mask,out int a,out int b))
                {
                    bool hit=false;
                    for(int j=a;j<=b;j++) if((water[j]&mask)!=0) { hit=true; break; }
                    if(!hit) return false;
                }
                return !Screened(box,reflected);
            }
        }

        internal sealed partial class ShadowEnvelope
        {
            internal void CountTerrain(int mask)
            {
                Examined++;
                if(mask==0) Rejected++;
            }

            internal bool Sweep(Bounds box,out Vector3 direction,out float padding)
            {
                direction=travel;
                padding=filter*1.02f+.05f;
                if(!Active || !Unit(travel) || !(filter>0)) return false;
                foreach(var lamp in local)
                    if(box.SqrDistance(lamp.centre)<=lamp.radiusSquared) return false;
                return true;
            }
        }

        private float directPixels,reflectionPixels;
        private int viewerCameras=3;
        private MirrorDetail waterDetail;
        private SprayFootprint? mirrorSprays;
        private void SetViewerOptics(int cameras,float main,float reflected,MirrorDetail detail,SprayFootprint sprays)
        {
            if(viewerCameras!=cameras || directPixels!=main || reflectionPixels!=reflected ||
               waterDetail.Ratio!=detail.Ratio) reusable=false;
            viewerCameras=cameras;
            directPixels=main;
            reflectionPixels=reflected;
            waterDetail=detail;
            mirrorSprays=sprays;
        }

        private bool ReflectionOnly(Views planes,Bounds area)=>
            waterDetail.Active && (viewerCameras&2)!=0 &&
            ((viewerCameras&1)==0 || !GeometryUtility.TestPlanesAABB(planes.Direct,area)) &&
            GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(area));

        private bool Contributes(Views planes,Bounds box,bool casts)
        {
            if(((viewerCameras&1)!=0 && GeometryUtility.TestPlanesAABB(planes.Direct,box) &&
                    planes.Terrain?.Visible(box,false)!=false) ||
               ((viewerCameras&2)!=0 && GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(box)) &&
                    planes.Terrain?.Visible(box,true)!=false)) return true;
            if(!casts || viewerCameras==0) return false;
            if(planes.Terrain!=null)
                return (planes.Terrain.Receivers(planes,box,true)&viewerCameras)!=0;
            if(viewerCameras==3)
                return planes.Shadows?.CouldCast(planes.Direct,planes.Mirror,box)!=false;
            return ((planes.Shadows?.Receivers(planes.Direct,planes.Mirror,box) ?? 3)&viewerCameras)!=0;
        }
        private bool FitsCameras(Bounds area,Vector3 eye,float pixels,float span)
        {
            if(!(pixels>0) || !(directPixels>0) || !(span>0))
                return FitsViewer(area,eye,pixels,span);
            float radius=area.extents.magnitude;
            bool Fits(Vector3 centre,float scale)
            {
                float limit=radius*(1+2*scale/span);
                return limit>0 && float.IsFinite(limit) && (eye-centre).sqrMagnitude>limit*limit;
            }
            return Fits(area.center,directPixels) &&
                (reflectionPixels==0 || Fits(Reflected(area).center,reflectionPixels));
        }

        private sealed partial class Stand
        {
            // Only the existing single-root transitions are available here.
            // Both meshes share the original wind envelope and vertex
            // channels. Never reinterpret a separate trunk, paired crown,
            // harvested stand, mutable shadow shape or a receiver-only draw.
            internal Level? ProjectedTier(RidgePlanting field,Level level,out float span)
            {
                span=0;
                if(level.RetainOffscreen || level.ShadowGeometry || level.patches!=null ||
                   Trunk || Shed!=0 || field.Loss!=0 || proxySpecies==null ||
                   !opaqueShader || plantMaterial.shader!=opaqueShader ||
                   plantMaterial.renderQueue!=(int)RenderQueue.Geometry ||
                   (low && proxySpecies is not ("NurseryGreen" or "StrandSedge"))) return null;
                var native=levels[levels.Length-1];
                if(native.RetainOffscreen) return null;
                if(level==native)
                {
                    span=low ? FrondPixels : SprayPixels;
                    var next=sprays??=native.MassLevel(field,proxySpecies,false);
                    return next.Reduced ? next : null;
                }
                if(level==sprays && level.Reduced)
                {
                    span=MaxSpanPixels;
                    var next=proxy??=native.DistantPlant(field,proxySpecies);
                    return next.Reduced && next.Mesh.GetIndexCount(0)<level.Mesh.GetIndexCount(0) ? next : null;
                }
                return null;
            }

            internal bool Carries(Level source,Level actual) =>
                source==actual || (actual.Reduced && ((source==levels[levels.Length-1] && actual==sprays) ||
                    (source==sprays && actual==proxy)));
        }

        // One admitted instancing plan for the viewer, separate from the
        // public probe faces. Editor storage controls never choose a player path.
        internal sealed class Submissions
        {
            // The census is an explicit, graphics-free Editor operation. A
            // missing diagnostic define never turns it into a player mode.
#if UNITY_EDITOR
            internal static bool CensusOnly=>Application.isBatchMode && !Application.isPlaying &&
                SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null;
            // The same Null device runs a private census or an Editor check of
            // the real draw stream. A witness is bound before selection and
            // can neither publish a texture nor earn a player frame receipt.
            private bool observing;
            internal bool CensusActive=>CensusOnly && !observing;
#else
            internal static bool CensusOnly=>false;
            internal bool CensusActive=>false;
#endif
            internal static void RequireCensusDevice()
            {
                if(!CensusOnly) throw new InvalidOperationException("Private plant census requires a batch Null device.");
            }

            internal static void RequireDevice()
            {
                if(CensusOnly) return;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                if(!Application.isBatchMode)
                    throw new InvalidOperationException("Diagnostic plant rendering requires a batch player.");
#endif
                if(!BudgetsKnown || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Metal)
                    throw new InvalidOperationException("Unknown plant submission limits or unqualified device.");
            }

            private readonly bool supported;
            private readonly Material wood,leaves;
            private readonly Views planes=new();
            private readonly List<RidgePlanting> owners=new();
            private readonly List<Draw> draws=new();
            private readonly Dictionary<(Mesh,Material,int,uint),int> open=new();
            private Matrix4x4[] direct=Array.Empty<Matrix4x4>();
            private int seen,directCount;
            private bool combineViewer,capture;
#if UNITY_EDITOR
            private readonly bool canRetire;
            private readonly List<(int group,RidgePlanting field,Level level,int first,int start,int count)> parts=new();
            private readonly SiteTable table=new();
            private PlantGroup? group;
            private bool grouping,groupRejected,changed,rebuild=true,available,rejected;
            private int sites,indexed;
#endif
            // One viewer admission, consumed before any upload or draw. Probe
            // restoration shares this admission. Only a fresh Begin can retry.
            private bool viewerOpen;
            private RidgePresentationFrame grant;
            private RidgeMotion? motion;
            private RidgePlantSubmission.Viewer? device;
            internal bool Deferred { get; private set; }
            // Consumed by the field's frame receipt. A plan, a public cube
            // or a draw prefix cannot mark a private view complete.
            internal bool ViewerComplete { get; private set; }
            private bool reported;
            internal bool Combining=>combineViewer && !capture;
            private Vector3 eye;
            private float scale;
            internal Vector3 Eye=>eye;

            private struct Draw
            {
                internal Mesh Mesh;
                internal RenderParams Settings;
                internal int Start,Count,ViewKind,Written,Device;
#if UNITY_EDITOR
                internal bool Resident,Batched;
#endif
            }

            internal Submissions(Material wood,Material leaves,bool supported)
            {
                this.wood=wood;
                this.leaves=leaves;
                this.supported=supported;
#if UNITY_EDITOR
                canRetire=supported && RidgePlantSubmission.DeviceCompletion!=RidgePlantSubmission.Completion.Unsupported;
#endif
            }

            // Keep the complete owner order across a capture. Viewer draws
            // wait for every public face, even for an unmasked stand.
            private readonly List<(RidgePlanting field,float foliage)> pendingSurvey=new();
            private float viewerPixels;
            private int facePixels;

            private void ReleaseSurvey()
            {
                foreach(var (field,_) in pendingSurvey) field.ForgetRoots();
                pendingSurvey.Clear();
            }

            internal void SetFootprint(float pixels,int edge)
            {
                if(!float.IsFinite(pixels) || pixels<0 || edge<0)
                    throw new InvalidOperationException("Invalid plant view extent.");
                viewerPixels=pixels;
                facePixels=edge;
            }

            private Camera? directCamera,reflectionCamera;
            private readonly Plane[] mirrorClip=new Plane[6];
            private float mainScale,mirrorScale;
            private bool clippedMirror;
            private MirrorDetail detail,primary;
            private int mainHeight;
            private readonly SprayFootprint sprays=new();
            private ReceiverTerrain? terrain;
            private int targetWidth,targetHeight;

            // The scene supplies only the bound public world in its native
            // coordinates. Unknown survey, transformed basis or disjoint
            // camera paths retain the original full-volume selection.
            internal void SetTerrain(RidgeMap? map,Vector3 position=default,
                RidgeFootingCuts.Index? cuts=null,List<ValleyMesh.Apron>? aprons=null)
            {
                if(!ReferenceEquals(terrain?.Map,map))
                    terrain=map==null ? null : new ReceiverTerrain(map);
                terrain?.Observe(position,cuts,aprons);
                planes.Terrain=null;
            }

            private void FrameTerrain(Camera source)
            {
                planes.Terrain=mainScale>0 ? terrain : null;
                planes.Terrain?.Frame(source,planes,detail,targetWidth,targetHeight);
                if(planes.Terrain?.Applicable!=true) planes.Terrain=null;
            }


            private void ReadOptics(Camera lens,int width,int height,int reflectedWidth,int reflectedHeight)
            {
                primary=detail=default;
                mainHeight=height;
                targetWidth=reflectedWidth;
                targetHeight=reflectedHeight;
                mainScale=ProjectionPixels(lens,width,height);
                mirrorScale=0;
                if(!(mainScale>0)) return;
                var p=lens.projectionMatrix;
                float directFocal=.5f*Mathf.Max(width*p.m00,height*p.m11);
                if(!lens.stereoEnabled && !lens.usePhysicalProperties && lens.nearClipPlane>0)
                    primary=new MirrorDetail(lens.worldToCameraMatrix,lens.nearClipPlane,directFocal,directFocal);
                if(mirrorLayers==0) return;
                if(lens.stereoEnabled || lens.usePhysicalProperties || lens.transform.position.y<ValleyFall.Water ||
                   !(lens.nearClipPlane>0 && lens.aspect>0) || reflectedWidth<=0 || reflectedHeight<=0)
                {
                    mainScale=0;
                    return;
                }
                float y=Mathf.Tan(.5f*Mathf.Deg2Rad*RiverMirror.WideFieldOfView(lens.fieldOfView));
                float x=y*lens.aspect;
                float reflectedFocal=.5f*Mathf.Max(reflectedWidth/x,reflectedHeight/y);
                mirrorScale=reflectedFocal*(1+x*x+y*y);
                if(!(mirrorScale>0 && float.IsFinite(mirrorScale)))
                {
                    mainScale=mirrorScale=0;
                    return;
                }
                detail=new MirrorDetail(lens.worldToCameraMatrix,lens.nearClipPlane,directFocal,reflectedFocal);
            }

            private void SetViewerOptics(RidgePlanting field)
            {
                int cameras=(Included(field,directLayers) ? 1 : 0) | (Included(field,mirrorLayers) ? 2 : 0);
                field.SetViewerOptics(cameras,mainScale,mirrorScale,detail,sprays);
                field.crownClip=clippedMirror ? mirrorClip : null;
            }

            private static float ProjectionPixels(Camera lens,int width,int height)
            {
                var p=lens.projectionMatrix;
                if(width<=0 || height<=0 || lens.orthographic || p.m00<=0 || p.m11<=0 ||
                    p.m01!=0 || p.m10!=0 || p.m02!=0 || p.m12!=0 ||
                    p.m30!=0 || p.m31!=0 || p.m32!=-1 || p.m33!=0) return 0;
                float x=1/p.m00,y=1/p.m11;
                float scale=Mathf.Max(width*p.m00,height*p.m11)*.5f*(1+x*x+y*y);
                return float.IsFinite(scale) && scale>0 ? scale : 0;
            }

            private void BindViewer(Camera lens,Camera? mirror)
            {
                directCamera=lens;
                reflectionCamera=mirror;
                clippedMirror=mirror && mirror!.isActiveAndEnabled;
                directLayers=lens.cullingMask;
                mirrorLayers=clippedMirror ? mirror!.cullingMask : 0;
                if(!clippedMirror)
                {
                    ReadOptics(lens,lens.pixelWidth,lens.pixelHeight,0,0);
                    return;
                }
                var target=mirror!.targetTexture;
                if(!target || mirrorLayers!=MirrorLayers(directLayers))
                    throw new InvalidOperationException("Unbound plant mirror or mismatched layer mask.");
                GeometryUtility.CalculateFrustumPlanes(mirror,mirrorClip);
                ReadOptics(lens,lens.pixelWidth,lens.pixelHeight,target.width,target.height);
                // An alternate or invalid mirror lens has no certified detail
                // bound. Retain the full selection rather than underproject it.
                float actual=ProjectionPixels(mirror,target.width,target.height);
                if(!(actual>0 && Mathf.Approximately(actual,mirrorScale)))
                {
                    detail=default;
                    mainScale=mirrorScale=0;
                }
            }

            internal void Begin(Camera lens,bool reclaim,bool staticProbes,Camera? mirror=null,
                RidgeMotion? reportMotion=null)
            {
                ViewerComplete=false;
                viewerOpen=false;
                RequireDevice();
                SurveyStarted=false;
#if UNITY_EDITOR
                bool witness=CensusOnly && reportMotion==null && InspectSubmission!=null &&
                    (!staticProbes || InspectPublic!=null);
                if(CensusOnly && !witness)
                {
                    BeginCensus(staticProbes);
                    (eye,scale)=ReadLens(lens,QualitySettings.lodBias,planes);
                    return;
                }
#endif
                RidgePlantSubmission.Cleanup.Retry();
                ReleaseSurvey();
                capture=staticProbes;
                combineViewer=supported && !reclaim;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                RidgePlantSubmission.RequireRouted();
#endif
#if UNITY_EDITOR
                table.Uploaded=0;
                changed=false;
#endif
                if(!Combining) Clear();
#if UNITY_EDITOR
                observing=witness;
#endif
                motion=reportMotion;
                grant=motion?.Frame ?? default;
                BindViewer(lens,mirror);
                seen=0;
                (eye,scale)=ReadLens(lens,QualitySettings.lodBias,planes);
                FrameTerrain(lens);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                planes.Shadows!.EnsureReady();
                if(LandscapeEnvelope.Active)
                {
                    // Report the projection used by selection, including the
                    // uncaptured settle. Neither this receipt nor an Editor
                    // census replaces the per-frame limits in Submit.
                    var proof=planes.Terrain;
                    bool wet=proof?.BoundWet(terrain?.Map,lens.transform.position)==true;
                    float distance=planes.Shadows!.BoundDistance(lens);
                    Debug.Log($"PILOT RECEIVER terrain={proof!=null} wet={wet} fade={distance:R} direct={lens.pixelWidth}x{lens.pixelHeight} mirror={targetWidth}x{targetHeight}");
                }
#endif
                Deferred=false;
                try { CheckStorage(!Combining); viewerOpen=true; }
                catch(RidgePlantSubmission.StorageUnavailable error) { Defer(error); }
            }

            internal void AddGround(RidgePlanting? field)=>Schedule(field,1,true);
            internal void Add(RidgePlanting? field,float foliage=1)=>Schedule(field,foliage,false);

            // A CPU owner harness needs no camera. Survey preparation below
            // uses the real probe origins and the fixed cube projection.
            internal void BeginCensus(bool staticProbes)
            {
#if UNITY_EDITOR
                observing=false;
#endif
                ViewerComplete=false;
                viewerOpen=false;
                SurveyStarted=false;
                Deferred=true;
                ReleaseSurvey();
                RequireCensusDevice();
                if(!staticProbes)
                    throw new InvalidOperationException("Private plant census requires a fresh static survey.");
                capture=true;
                combineViewer=false;
                Deferred=false;
            }

            private static void CheckStorage(bool direct)
            {
                if(RidgePlantSubmission.Cleanup.Blocked)
                    throw new RidgePlantSubmission.StorageUnavailable("Plant storage retained after disposal failed.");
                RidgePlantSubmission.Viewer.CheckStorage(direct);
#if UNITY_EDITOR
                PlantGroup.Budget.Check(direct);
                SiteTable.Budget.Check(direct);
#endif
            }

            // A blocked plant generation must never freeze shroud, unit or
            // command presentation. Clear the whole plan, including batched
            // flags, so an unchanged camera rebuilds when completion arrives.
            private void Defer(RidgePlantSubmission.StorageUnavailable error)
                =>Defer("Plant viewer refused: "+error.Message,false);

            private void Defer(string reason,bool refused)
            {
                Deferred=true;
                Clear();
                if(reported) return;
                reported=true;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                // CheckedWatch rejects the incomplete recording.
                Debug.LogError(reason);
#else
                if(refused) Debug.LogError(reason);
                else Debug.LogWarning(reason);
#endif
            }

            private void Schedule(RidgePlanting? field,float foliage,bool ground)
            {
                if(field==null) return;
                if(Deferred) { field.ForgetRoots(); return; }
                field.SetFootprint(viewerPixels,facePixels);
                if(!capture)
                {
                    if(CensusActive) throw new InvalidOperationException("Viewer closed during plant census.");
                    // No field can submit before whole-pass preflight.
                    PrepareViewer(field,foliage);
                    return;
                }
                if(!ground && field.PrivateGround)
                    throw new InvalidOperationException("Private ground cannot be submitted to static probes.");
                pendingSurvey.Add((field,foliage));
            }

            private static bool Included(RidgePlanting field,int mask)=>(mask & (1<<field.layer))!=0;

            internal sealed class CensusRefused : InvalidOperationException
            {
                internal readonly SurveyPlantCount Count;
                internal CensusRefused(SurveyPlantCount count) :
                    base("Private plant census complete. Probe and viewer rendering refused.")=>Count=count;
            }

            private readonly PlantPass inventory=new();
            private int directLayers,mirrorLayers;
            internal bool SurveyStarted { get; private set; }

            internal static int MirrorLayers(int direct)
            {
                if((direct & (1<<4))==0) return 0;
                int mask=direct&~((1<<4)|(1<<5));
                return (mask&(1<<RiverMirror.Landscape))==0 ? mask :
                    (mask&~(1<<RiverMirror.Landscape))|(1<<RiverMirror.Return);
            }

            // A region is a counterfactual count of real roots on the current
            // map, never a policy for what may be drawn. Keep the full census
            // and full-world projection regardless of this diagnostic filter.
            private void Inventory(PlantPass result,RidgePlanting field,Vector3 origin,Bounds? region)
            {
                if(field.used<0 || field.used>field.selected.Length || field.used>field.planted)
                    throw new InvalidOperationException("Invalid plant selection length.");
                int layer=field.layer;
                int sources=field.planted;
                if(region.HasValue)
                {
                    sources=0;
                    foreach(var stand in field.stands.Values)
                        foreach(var matrix in stand.Matrices)
                            if(region.Value.Contains(matrix.GetColumn(3))) sources++;
                }
                var owner=new SurveyPlantCount();
                int seenFaces=0;
                long selected=0;
                foreach(var (level,bounds,start,count) in field.batches)
                {
                    var mesh=level.Mesh;
                    if(!mesh || mesh.subMeshCount!=1 || mesh.GetTopology(0)!=MeshTopology.Triangles)
                        throw new InvalidOperationException("Missing plant triangle submesh.");
                    uint indices=mesh.GetIndexCount(0);
                    bool casts=level.Settings(bounds).shadowCastingMode!=ShadowCastingMode.Off;
                    owner.Batch(start,count,field.used,Capacity,indices,casts);
                    PlantPass.Valid(bounds);
                    int rows=0;
                    var area=bounds;
                    for(int i=start;i<start+count;i++)
                    {
                        int local=field.selected[i];
                        if((uint)local>=(uint)level.Source.Matrices.Count)
                            throw new InvalidOperationException("Plant row outside its source stand.");
                        if(region.HasValue)
                        {
                            if(!region.Value.Contains(level.Source.Matrices[local].GetColumn(3))) continue;
                            if(rows==0) area=level.Box(local);
                            else IncludePlant(ref area,level.Box(local));
                        }
                        rows++;
                    }
                    if(rows==0) continue;
                    var batch=new SurveyPlantCount();
                    batch.Batch(0,rows,rows,Capacity,indices,casts);
                    if(level.Reduced) batch.ProxyRows=rows;
                    int faces=0;
                    if(result.FaceCount==6) faces=PlantPass.CubeMask(area,origin);
                    else
                    {
                        if((directLayers&(1<<layer))!=0 && GeometryUtility.TestPlanesAABB(planes.Direct,area)) faces|=1;
                        if((mirrorLayers&(1<<layer))!=0 && GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(area))) faces|=2;
                    }
                    seenFaces|=faces;
                    selected+=rows;
                    result.Add(layer,faces,batch);
                }
                if(owner.Rows!=field.used || selected>sources || (!region.HasValue && selected!=field.used))
                    throw new InvalidOperationException("Incomplete plant inventory.");
                if(result.FaceCount==2) Route(ref result.Routes,field,region,result);
                var source=new SurveyPlantCount { Owners=1,Sites=sources,
                    Green=field.cover?.Green ?? 0,Sedge=field.cover?.Sedge ?? 0 };
                result.Total.Sum(source);
                result.Layers[layer].Sum(source);
                for(int face=0;face<result.FaceCount;face++)
                    if((seenFaces&(1<<face))!=0)
                    {
                        result.Faces[face].Sum(source);
                        result.ByFaceLayer[face,layer].Sum(source);
                    }
            }

            private void Inspectable(Bounds? region)
            {
                RequireCensusDevice();
                if(!CensusActive || !capture || Deferred)
                    throw new InvalidOperationException("Inspection requires an open Null census.");
                if(region.HasValue) PlantPass.Valid(region.Value);
            }

            internal PlantPass InspectViewer(Camera lens,int mirrorMask,Bounds? region,
                RenderTexture display,RenderTexture reflection)
            {
                Inspectable(region);
                var result=new PlantPass();
                result.Reset(false);
                (eye,scale)=ReadLens(lens,QualitySettings.lodBias,planes);
                directLayers=lens.cullingMask;
                mirrorLayers=mirrorMask;
                clippedMirror=false;
                BeginRoutes(region.HasValue ? default : DetailLimit);
                ReadOptics(lens,display ? display.width : 0,display ? display.height : 0,
                    reflection ? reflection.width : 0,reflection ? reflection.height : 0);
                FrameTerrain(lens);
                foreach(var (field,foliage) in pendingSurvey)
                {
                    SetViewerOptics(field);
                    result.FirstViewer|=!field.captured;
                    field.CountRegion(region);
                    try
                    {
                        field.Prepare(eye,scale,planes,field.captured ? foliage : 1);
                        Inventory(result,field,default,region);
                    }
                    finally { field.CountRegion(null); }
                }
                EndRoutes(ref result.Routes);
                result.Routes.VerifyShadows();
#if UNITY_EDITOR
                // Exercise the same contiguous pose packing as the player with
                // inert descriptors and no graphics. Only admitted detail-size
                // jobs get matrix storage. Larger CPU studies remain counts.
                if(!region.HasValue && result.Total.Batches<=DetailLimit.Batches &&
                    result.Routes.Work.Rows<=DetailLimit.Rows &&
                    result.Routes.Work.Batches<=DetailLimit.Batches &&
                    result.Routes.Work.Indices<=DetailLimit.Indices &&
                    result.Routes.Work.CasterIndices<=DetailLimit.CasterIndices)
                {
                    PackViewer(result.Routes);
                    Debug.Log($"CPU PLANT PACKED rows={directCount} draws={draws.Count} verified=true");
                }
                // Fixed input, no camera activation, no graphics and no second
                // full-world selection. Verify that withdrawing this mirror
                // cannot withdraw colour from any main-camera root.
                bool checkColour=!region.HasValue && result.Total.Rows<=ViewerLimit.Rows &&
                    result.Total.Batches<=ViewerLimit.Batches;
                if(checkColour && mirrorMask==0) result.Routes.RequireColour(false);
                if(checkColour && mirrorMask!=0)
                {
                    var colour=result.Routes.RequireColour(true);
                    var dry=new PlantPass();
                    mirrorLayers=0;
                    try
                    {
                        BeginRoutes(default);
                        foreach(var (field,_) in pendingSurvey) Route(ref dry.Routes,field,null,dry);
                        EndRoutes(ref dry.Routes);
                        dry.Routes.VerifyShadows();
                        if(dry.Routes.MainIndices!=result.Routes.MainIndices ||
                            dry.Routes.Main!=result.Routes.Main+result.Routes.Both ||
                            dry.Routes.MirrorIndices!=0 || dry.Routes.MirrorShadow!=0 ||
                            dry.Routes.CrossShadow!=0 || dry.Trees.Direct!=result.Trees.Direct ||
                            dry.Trees.Reflected!=0 || dry.Trees.Selected!=result.Trees.Selected)
                            throw new InvalidOperationException("Dry mirror changed the direct vegetation selection.");
                        if(colour==PlantRoutes.ColourSource.ReflectedOnly)
                        {
                            Reject(()=>dry.Routes.RequireColour(false));
                            Debug.Log("CPU SUBJECT plants=reflected-only direct=absent dry=refused");
                        }
                        else if(dry.Routes.RequireColour(false)!=PlantRoutes.ColourSource.Direct)
                            throw new InvalidOperationException("Dry control lost direct plant colour.");
                        Debug.Log("CPU DRY CONTROL fixedSelection=true "+dry.Routes.Report());
                    }
                    finally { mirrorLayers=mirrorMask; }
                }
#endif
                Debug.Log("CPU PLANT ROUTING "+result.Routes.Report()+" "+result.Trees.Report());
                // The Null harness inspects the accepted material binding.
                foreach(var (field,_) in pendingSurvey) field.cover?.Publish(false,eye);
                return result;
            }

            internal ShadowEnvelope? ViewerShadows=>planes.Shadows;

            internal PlantPass InspectProbe(int mask,Vector3 origin,Bounds? region=null)
            {
                Inspectable(region);
                var result=new PlantPass();
                result.Reset(true);
                Span<Vector3> origins=stackalloc Vector3[1] { origin };
                if((mask&(1<<SurveyLayer))==0 || !float.IsFinite(origin.x) ||
                    !float.IsFinite(origin.y) || !float.IsFinite(origin.z))
                    throw new InvalidOperationException("Invalid public probe.");
                foreach(var (field,_) in pendingSurvey)
                {
                    if(!Included(field,mask)) continue;
                    field.CountRegion(region);
                    try
                    {
                        field.Prepare(origin,.5f,planes,1,origins);
                        Inventory(result,field,origin,region);
                    }
                    finally { field.CountRegion(null); }
                }
                if(!region.HasValue) FitSurvey(result,mask,origins);
                result.Total.TriangleFaces(1);
#if UNITY_EDITOR
                if(!region.HasValue && facePixels>0)
                    Debug.Log($"CPU CUBE projection={facePixels} origin={origin} bounded={BoundedProbe(result)} proof={ProbeBudgetKnown} matching={MeasuredProjection(mask,origins,facePixels)} casterFaces={result.Total.CasterIndices*6/3} submitted=0");
#endif
                foreach(var (field,_) in pendingSurvey)
                    if(Included(field,mask)) field.cover?.Publish(true,origin);
                return result;
            }

            // Color, caster and mirror partitions require more draws than the
            // old shared set. Whole-map coverage uses distant non-casting
            // crowns, more matrices and a substantially smaller caster allowance.
            // Caster indices count draws including split shadow passes. They
            // share the geometry and pose storage bounds below. Limit repeated
            // work separately for a detail lens, map lens and six cube faces.
            private const long CommandCasterTriangles=32L<<20;
            private const long MapCasterTriangles=9L<<20;
            private const long CubeCasterIndices=3L*(2L<<20);
            private const long CommandTriangles=40L<<20;
            // The confluence pan routes 69,494 poses including split shadows.
            // Round the peaks up to blocks of 8K rows and 128 draws.
            // These also bound the eligible subset of a larger map draw.
            private static readonly PlantPass.Limit DetailLimit=new(
                72*1024,896,3*CommandTriangles,3*CommandCasterTriangles,6*CommandTriangles,
                3*CommandTriangles,24*65536);
            private const long MapTriangles=48L<<20;
            private const long CubeTriangles=44L<<20;
            private static PlantPass.Limit BroadLimit(long triangles,long casterIndices)=>
                new(22*65536,4096,3*triangles,casterIndices,6*triangles,
                    3*triangles,24*65536);
            private static readonly PlantPass.Limit MapLimit=BroadLimit(MapTriangles,3*MapCasterTriangles);
            // A six-face public probe has a separate sum and per-face budget.
            private static readonly PlantPass.Limit CubeLimit=BroadLimit(CubeTriangles,CubeCasterIndices);
            // Only the authored single public mount, target and mask were
            // measured. A known budget alone never authorizes capture.
            private static bool MeasuredProjection(int mask,ReadOnlySpan<Vector3> origins,int edge)
                => mask==RidgeField.SurveyMask && edge>0 && edge==SurveyEdge(origins);

            // One actual cube
            // must fit one complete profile, including all face overlaps.
            // A caster outside the colour frustum can still affect its
            // receiver: charge all six eyes against the same two-camera
            // worst case, independent of the colour membership mask.
            internal static bool BoundedProbe(PlantPass pass)
            {
                var t=pass.Total;
                if(pass.FaceCount!=6 || !CubeLimit.Fits(pass) ||
                   t.Owners<=0 || t.Rows<=0 || t.Batches<=0 || t.Batches>t.Rows ||
                   t.Indices<=0 || t.Indices%3!=0 || t.CasterIndices%3!=0 ||
                   t.CasterIndices<0 || t.CasterIndices>t.Indices ||
                   t.CasterIndices>CubeCasterIndices || pass.FaceIndices<t.Indices) return false;
                long rows=0,batches=0,casters=0;
                for(int i=0;i<6;i++)
                {
                    var f=pass.Faces[i];
                    if(f.Indices<0 || f.Indices>t.Indices || f.Rows<0 || f.Rows>t.Rows ||
                       f.Indices%3!=0 || f.CasterIndices%3!=0 || f.CasterIndices<0 ||
                       f.CasterIndices>f.Indices || f.CasterIndices>t.CasterIndices ||
                       f.Batches<0 || f.Batches>t.Batches || f.Batches>f.Rows ||
                       (f.Rows==0)!=(f.Indices==0) || (f.Rows==0)!=(f.Batches==0)) return false;
                    rows+=f.Rows;
                    batches+=f.Batches;
                    casters+=f.CasterIndices;
                }
                return rows>=t.Rows && rows<=2*CubeLimit.Rows &&
                    batches>=t.Batches && batches<=2*CubeLimit.Batches &&
                    casters>=t.CasterIndices;
            }

            private PlantPass.Limit ViewerLimit=DetailLimit;
            internal static bool ProbeBudgetKnown=>CubeLimit.Known && CubeLimit.CasterIndices>0;
            internal static bool BudgetsKnown=>DetailLimit.Known && MapLimit.Known;

            // A pan can see distant crowns while near trees cast shadows.
            // Scale pose storage and draw counts by the caster load. Colour
            // and shadow draws reuse the same mesh. Charge both against the
            // full map index limit without shrinking it a second time just
            // because a caster also needs a separate reflected draw. The
            // device allocation, caster ceilings and cube budget stay fixed.
            private static PlantPass.Limit LiveCoverage(PlantPass pass,bool reflected)
            {
                if(DetailLimit.Fits(pass) && pass.Routes.Fits(pass.Total.Rows,reflected,DetailLimit))
                    return DetailLimit;
                long casters=Math.Max(pass.Total.CasterIndices,pass.Routes.Work.CasterIndices);
                if(casters<=MapLimit.CasterIndices || casters>=DetailLimit.CasterIndices)
                    return MapLimit;
                long span=DetailLimit.CasterIndices-MapLimit.CasterIndices;
                long room=DetailLimit.CasterIndices-casters;
                long Blend(long detail,long map)=>checked(detail+(map-detail)*room/span);
                return new PlantPass.Limit(
                    Blend(DetailLimit.Rows,MapLimit.Rows),Blend(DetailLimit.Batches,MapLimit.Batches),
                    MapLimit.Indices,casters,MapLimit.FaceIndices,MapLimit.PeakIndices,
                    Math.Min(DetailLimit.Sites,MapLimit.Sites));
            }

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            internal void AdmitCoverage(string digest)
            {
                ViewerLimit=Coverage(digest);
            }
            private static PlantPass.Limit Coverage(string digest)=>
                digest=="c4f93363ad0cff28d69aa30139666feab5c304969547702eb5b274fee8cf65ea" ||
                digest=="e9dbd0dab5bdcbc77acede3f41f62c73512537e550737aa7b65ef90fe86d3403" ||
                digest=="809ec25739ae426ee02998ba374635dd3aa6d1555102d3c6962cd98c4756bc16" ||
                digest=="004e7d7061c014c029f13fe980f1c92b42098d3129f714a57fbaf1541241f3ee" ? MapLimit : DetailLimit;
#endif
#if UNITY_EDITOR
            // A seat change may select different roots at the same count.
            // Keep the source and ordering of each slice, including disjoint
            // mirror appends. Reset on cancellation and refuse overflow before
            // any pose upload. Revisit if the per-batch partition changes.
            private static void CheckSlices()
            {
                var plan=new Slices<object>();
                var a=new object();
                var b=new object();
                var input=new[] { 9,2,8 };
                var bound=new PlantPass.Limit(input.Length,2,9,0,9,9,3);
                plan.Begin(bound);
                plan.Add(a,0,input,1,1);
                plan.Add(b,1,input,0,1);
                plan.Add(a,0,input,2,1);
                plan.Require(input.Length);
                input[1]=7;
                if(plan.Rows.Length>bound.Rows || plan.Rows[0]!=2 || plan.Rows[1]!=9 || plan.Rows[2]!=8 ||
                   plan.Parts.Count!=3 || plan.Parts[0]!=(a,0,1) || plan.Parts[1]!=(b,1,1) ||
                   plan.Parts[2]!=(a,0,1))
                    throw new InvalidOperationException("Plant slices lost their source order.");
                Reject(()=>plan.Require(input.Length-1));
                plan.Add(a,0,input,0,1);
                Reject(()=>plan.Require(input.Length));
                Reject(()=>plan.Require(0));
                plan.Begin(bound);
                plan.Require(0);
                Reject(()=>plan.Add(a,0,input,input.Length,1));
                Reject(()=>plan.Add(a,-1,input,0,1));
                plan.Add(b,0,input,0,input.Length);
                plan.Require(input.Length);
                if(plan.Rows[1]!=7 || plan.Parts.Count!=1 || plan.Parts[0]!=(b,0,input.Length))
                    throw new InvalidOperationException("New viewer reused stale plant slices.");
                plan.Begin(default);
                Reject(()=>plan.Require(0));
                if(plan.Parts.Count!=0) throw new InvalidOperationException("Canceled plant sources retained.");
            }

            internal static void CheckCoverage()
            {
                CheckSlices();
                CheckRouteBoundary();
                // Protect the public cube when either viewer budget changes.
                // A private camera can submit at most one complete envelope.
                if(CubeLimit.Indices!=3L*(44L<<20) || CubeLimit.CasterIndices!=3L*(2L<<20) ||
                   CubeLimit.CasterIndices>=MapLimit.CasterIndices ||
                   MapLimit.CasterIndices>MapLimit.Indices || DetailLimit.CasterIndices>DetailLimit.Indices)
                    throw new InvalidOperationException("Invalid independent shadow limits.");
                var pass=new PlantPass();
                pass.Reset(false);
                pass.Total.Sites=1470831;
                pass.Total.Rows=1410591;
                pass.Total.Indices=42186004*3;
                pass.Total.CasterIndices=4297644*3;
                pass.Total.Batches=3637;
                PlantPass.Limit whole=Coverage("809ec25739ae426ee02998ba374635dd3aa6d1555102d3c6962cd98c4756bc16");
                whole.Require(pass);
                Coverage("c4f93363ad0cff28d69aa30139666feab5c304969547702eb5b274fee8cf65ea").Require(pass);
                Coverage("e9dbd0dab5bdcbc77acede3f41f62c73512537e550737aa7b65ef90fe86d3403").Require(pass);
                Coverage("004e7d7061c014c029f13fe980f1c92b42098d3129f714a57fbaf1541241f3ee").Require(pass);
                void Reject(PlantPass.Limit bound)
                {
                    try { bound.Require(pass); }
                    catch(InvalidOperationException) { return; }
                    throw new InvalidOperationException("Oversized landscape was admitted.");
                }
                // Dense range and overview submissions taken from surveyed
                // geometry. No work is divided by the number of cameras.
                pass.Total.Indices=3L*47212373;
                pass.Total.CasterIndices=3L*7620415;
                whole.Require(pass);
                Reject(Coverage("wrong"));
                Reject(Coverage("004e7d7061c014c029f13fe980f1c92b42098d3129f714a57fbaf1541241f3e0"));
                pass.Total.Rows=whole.Rows+1;
                Reject(whole);
                pass.Total.Rows=whole.Rows;
                pass.Total.Batches=whole.Batches+1;
                Reject(whole);
                pass.Total.Batches=whole.Batches;
                pass.Total.Indices=whole.Indices+3;
                Reject(whole);
                pass.Total.Indices=whole.Indices;
                pass.Total.CasterIndices=whole.CasterIndices;
                whole.Require(pass);
                pass.Total.CasterIndices=whole.CasterIndices+3;
                Reject(whole);

                // Real cameras must fit a complete envelope. Exercise both
                // selection and actual routing before allocating any poses.
                pass.Reset(false);
                pass.Total.Sites=1226978;
                pass.Total.Rows=7746; pass.Total.Batches=312;
                pass.Total.Indices=3L*30787352; pass.Total.CasterIndices=3L*29199070;
                DetailLimit.Require(pass);
                pass.Total.Indices=DetailLimit.Indices;
                pass.Total.CasterIndices=DetailLimit.CasterIndices;
                DetailLimit.Require(pass);
                pass.Total.CasterIndices+=3;
                Reject(DetailLimit);
                pass.Reset(false);
                pass.Total.Sites=pass.Total.Rows=pass.Routes.Main=DetailLimit.Rows;
                pass.Routes.Work.Rows=pass.Total.Rows;
                pass.Total.Batches=pass.Routes.Work.Batches=DetailLimit.Batches;
                pass.Total.CasterIndices=pass.Routes.Work.CasterIndices=DetailLimit.CasterIndices;
                pass.Total.Indices=pass.Routes.Work.Indices=DetailLimit.CasterIndices;
                LiveCoverage(pass,false).Require(pass);
                pass.Routes.Require(pass.Total.Rows,false,DetailLimit);
                // A split caster adds a real second draw even when selection fits.
                // A map profile cannot rescue a detail-only caster load.
                pass.Routes.Work.Rows++;
                pass.Routes.ShadowRows=pass.Routes.CrossShadow=1;
                Reject(LiveCoverage(pass,true));
                pass.Routes.Work.Rows--;
                pass.Routes.ShadowRows=pass.Routes.CrossShadow=0;
                pass.Routes.Work.Batches++;
                Reject(LiveCoverage(pass,false));
                pass.Routes.Work.Batches--;
                pass.Total.Batches++;
                Reject(DetailLimit);
                pass.Total.Batches--;
                pass.Total.Sites=pass.Total.Rows=pass.Routes.Main=DetailLimit.Rows+1;
                pass.Routes.Work.Rows=pass.Total.Rows;
                Reject(LiveCoverage(pass,false));
                pass.Total.CasterIndices=pass.Routes.Work.CasterIndices=MapLimit.CasterIndices;
                pass.Total.Sites=pass.Total.Rows=pass.Routes.Main=pass.Routes.Work.Rows=MapLimit.Rows;
                var map=LiveCoverage(pass,false);
                map.Require(pass);
                pass.Routes.Require(pass.Total.Rows,false,map);
                pass.Routes.Work.CasterIndices+=3;
                bool refused=false;
                try { pass.Routes.Require(pass.Total.Rows,false,LiveCoverage(pass,false)); }
                catch(InvalidOperationException) { refused=true; }
                if(!refused || !ProbeBudgetKnown)
                    throw new InvalidOperationException("Mixed plant limits or unknown public budget.");
                // A real pan on 9489DE7A fell between the two endpoint
                // budgets. Neither endpoint alone can accept this set.
                pass.Reset(false);
                pass.Total.Sites=1198576;
                pass.Total.Rows=pass.Routes.Main=pass.Routes.Work.Rows=76580;
                pass.Total.Batches=pass.Routes.Work.Batches=375;
                pass.Total.Indices=pass.Routes.Work.Indices=86608779;
                pass.Total.CasterIndices=pass.Routes.Work.CasterIndices=33547110;
                pass.Faces[0].Indices=pass.Routes.MainIndices=86608779;
                pass.Faces[1].Indices=pass.Routes.MirrorIndices=85614924;
                Reject(DetailLimit);
                Reject(MapLimit);
                var pan=LiveCoverage(pass,true);
                pan.Require(pass);
                pass.Routes.Require(pass.Total.Rows,true,pan);
                if(pan.Rows<=DetailLimit.Rows || pan.Rows>=MapLimit.Rows ||
                   pan.Indices>MapLimit.Indices || pan.CasterIndices>=DetailLimit.CasterIndices)
                    throw new InvalidOperationException("Flyover escaped the combined work envelope.");
                pass.Total.Sites=pass.Total.Rows=pass.Routes.Main=pass.Routes.Work.Rows=pan.Rows+1;
                Reject(LiveCoverage(pass,true));
                // ED7F44D5, command to overview. The pan routed 810 extra
                // shadow rows. Reproduce the charged totals with a paired
                // control partition and test the first excess triangle.
                pass.Reset(false);
                pass.Total.Sites=pass.Total.Rows=pass.Routes.Main=169704;
                pass.Routes.Work.Rows=170514;
                pass.Routes.CrossShadow=pass.Routes.ShadowRows=810;
                pass.Routes.Work.Batches=1074;
                pass.Total.Batches=1073;
                pass.Routes.Work.Indices=145617081;
                pass.Routes.Work.CasterIndices=50652570;
                const long split=810L*3*1024;
                pass.Routes.ShadowIndices=pass.Routes.OriginalShadowIndices=split;
                pass.Total.Indices=pass.Routes.MainIndices=pass.Faces[0].Indices=pass.Routes.Work.Indices-split;
                pass.Total.CasterIndices=pass.Routes.Work.CasterIndices-split;
                var crossing=LiveCoverage(pass,true);
                crossing.Require(pass);
                pass.Routes.Require(pass.Total.Rows,true,crossing);
                pass.Routes.Work.Indices=MapLimit.Indices;
                pass.Routes.Require(pass.Total.Rows,true,crossing);
                pass.Routes.Work.Indices+=3;
                if(pass.Routes.Fits(pass.Total.Rows,true,LiveCoverage(pass,true)))
                    throw new InvalidOperationException("Over-budget pan reached plant dispatch.");
                var camera=RidgeField.PublicProbe(0);
                var pose=new[]{camera.Origin};
                int mask=RidgeField.SurveyMask;
                if(!MeasuredProjection(mask,pose,camera.Edge) ||
                   MeasuredProjection(mask,pose,camera.Edge+1) ||
                   MeasuredProjection(mask|(1<<8),pose,camera.Edge) ||
                   MeasuredProjection(mask,new[]{camera.Origin,camera.Origin},camera.Edge) ||
                   MeasuredProjection(mask,new[]{camera.Origin+Vector3.up*.001f},camera.Edge) ||
                   MeasuredProjection(mask,new[]{Vector3.positiveInfinity},camera.Edge))
                    throw new InvalidOperationException("Public reflection mount mismatch admitted.");
                // At equal angular size a half-resolution reflection can use
                // the authored middle casting tier. The same object beside the
                // lens or on a closer corner keeps both fine components.
                var small=RidgeField.PublicProbe(1);
                int edgePixels=SurveyEdge(new[]{small.Origin});
                var axis=new Vector3(0,0,19);
                const float quarter=.25f*.25f;
                if(edgePixels!=small.Edge || !SurveyMiddle(axis,10,5,quarter,edgePixels) ||
                   SurveyMiddle(axis,10,5,quarter,camera.Edge) ||
                   SurveyMiddle(axis,10,5,quarter,0) ||
                   SurveyMiddle(new Vector3(11,11,11),10,5,quarter,edgePixels) ||
                   SurveyMiddle(Vector3.forward*5,10,5,quarter,edgePixels) ||
                   SurveyMiddle(Vector3.positiveInfinity,10,5,quarter,edgePixels))
                    throw new InvalidOperationException("Public tree detail lost its projection or near guard.");
                // A dry direct view cannot be recycled as cube evidence.
                // A covered cube may legitimately have empty faces.
                if(BoundedProbe(pass)) throw new InvalidOperationException("Viewer counted as public faces.");
                pass.Reset(true);
                SurveyCrowns.Check();
                long edge=CubeCasterIndices;
                var tiers=new long[]{0,0,3,0,12};
                if(MiddleThrough(tiers,0)!=0 || MiddleThrough(tiers,3)!=2 ||
                   MiddleThrough(tiers,4)!=4 || MiddleThrough(tiers,15)!=4 || MiddleThrough(tiers,16)!=0 ||
                   SurveySpan(axis,10,10,edgePixels)>=SurveySpan(Vector3.forward*8,10,10,edgePixels) ||
                   SurveySpan(Vector3.forward*8,10,10,edgePixels)>edgePixels ||
                   SurveySpan(Vector3.forward*5,10,10,edgePixels)!=int.MaxValue)
                    throw new InvalidOperationException("Invalid projected public tree cutoff.");
                pass.Total.Owners=pass.Total.Sites=pass.Total.Rows=pass.Total.Batches=1;
                pass.Total.Indices=pass.Total.CasterIndices=edge;
                pass.Faces[0]=pass.Total;
                if(!BoundedProbe(pass)) throw new InvalidOperationException("Empty cube flank rejected.");
                for(int i=1;i<6;i++) pass.Faces[i]=pass.Total;
                if(!BoundedProbe(pass)) throw new InvalidOperationException("Full cube boundary rejected.");
                pass.Total.Indices=pass.Total.CasterIndices=edge+3;
                if(BoundedProbe(pass)) throw new InvalidOperationException("Six caster passes exceeded.");
                pass.Total.CasterIndices=0;
                // Divide triangles, not indices. The six-face limit is not
                // necessarily divisible by six complete triangles.
                long triangles=CubeLimit.FaceIndices/3;
                pass.Total.Indices=3*((triangles+5)/6);
                for(int i=0;i<6;i++)
                {
                    pass.Faces[i]=pass.Total;
                    pass.Faces[i].Indices=3*(triangles/6+(i<triangles%6 ? 1 : 0));
                }
                if(pass.FaceIndices!=CubeLimit.FaceIndices || !BoundedProbe(pass))
                    throw new InvalidOperationException("Six face boundary rejected.");
                pass.Total.Indices+=3;
                pass.Faces[5].Indices+=3;
                if(BoundedProbe(pass)) throw new InvalidOperationException("Aggregate face cost exceeded.");
                // A batch spanning a triple corner can be cheap in triangles
                // yet saturate a face. Charge row and draw repeats too.
                pass.Total.Rows=pass.Total.Sites=pass.Total.Batches=CubeLimit.Batches;
                pass.Total.Indices=pass.Total.Rows*3;
                for(int i=0;i<6;i++) pass.Faces[i]=i<2 ? pass.Total : default;
                if(!BoundedProbe(pass)) throw new InvalidOperationException("Exact face draws refused.");
                pass.Faces[2]=pass.Total;
                if(BoundedProbe(pass)) throw new InvalidOperationException("Overlapping face draws exceeded.");
                pass.Total.Batches=1;
                pass.Total.Rows=pass.Total.Sites=CubeLimit.Rows;
                pass.Total.Indices=pass.Total.Rows*3;
                for(int i=0;i<3;i++) pass.Faces[i]=pass.Total;
                if(BoundedProbe(pass)) throw new InvalidOperationException("Overlapping face rows exceeded.");
            }

            private static void CheckRouteBoundary()
            {
                // The live log had 47 split overflows following a successful
                // source census. Keep both legs and the final triangle live.
                var limit=new PlantPass.Limit(2,2,12,12,18,9,2);
                var source=new SurveyPlantCount { Sites=2 };
                source.Batch(0,1,1,Capacity,9,true);
                var route=new PlantRoutes();
                route.Add(1,2);
                route.ReferenceShadow(9);
                route.Charge(1,1,9,true);
                var prefix=route;
                route.Charge(6,1,9,true);
                if(!limit.HoldsSelection(source) || route.Fits(1,true,limit))
                    throw new InvalidOperationException("A split caster escaped the routed work check.");
                Reject(()=>route.RequireWork(prefix));
                var full=prefix;
                full.Charge(6,1,3,true);
                full.Filtered(1,9,3);
                full.Require(1,true,limit);
                full.RequireWork(full);
                if(full.PoseBytes!=2L*RidgePlantSubmission.MatrixBytes)
                    throw new InvalidOperationException("Uncharged cross-eye pose.");
                var wrongEye=prefix;
                wrongEye.Charge(5,1,3,true);
                Reject(()=>full.RequireWork(wrongEye));
                Reject(()=>full.Require(1,true,new PlantPass.Limit(2,2,12,9,18,9,2)));
                Reject(()=>full.Require(1,true,new PlantPass.Limit(2,2,12,12,18,6,2)));
                Reject(()=>full.Require(1,true,new PlantPass.Limit(2,1,12,12,18,9,2)));
                var shared=new PlantRoutes();
                shared.Add(3,0);
                shared.Charge(3,1,9,false);
                shared.Require(1,true,limit);
                Reject(()=>shared.Require(1,true,new PlantPass.Limit(2,2,12,12,15,9,2)));
                Reject(()=>shared.Require(1,false,limit));
                var empty=new PlantRoutes();
                Reject(()=>empty.Require(1,false,limit));
                empty.Add(0,0);
                empty.Require(1,false,limit);
                // Unavailable optics, excessive density, a near crown and
                // the greater of two real projections protect native detail.
                int far=Rank(2*SprayPixels,2*ReferenceLines,0,0,SprayPixels,3072);
                if(far!=SpanSteps || Rank(2*SprayPixels+.01,2*ReferenceLines,0,0,SprayPixels,3072)!=0 ||
                   Rank(2*SprayPixels,2*ReferenceLines,0,0,SprayPixels,3069)!=0 ||
                   Rank(SprayPixels,ReferenceLines,SprayPixels+.01,ReferenceLines,SprayPixels,3072)!=0 ||
                   Rank(1,0,0,0,SprayPixels,3072)!=0 || Rank(double.NaN,ReferenceLines,0,0,1,3)!=0)
                    throw new InvalidOperationException("Projected single-root tier escaped its closer lens.");
            }

            // Real native meshes and the real partition / pose packer. Two
            // ranks straddle a single draw. No graphics submission, render
            // target, alternate player or permanently enlarged allowance.
            internal static void CheckProjectedViewer(Camera lens,Material material,Transform root)
            {
                var prefab=RidgeKit.RequirePrefab("Fir");
                var group=prefab.GetComponent<LODGroup>();
                var levels=group.GetLODs();
                var mesh=levels[levels.Length-1].renderers[0].GetComponent<MeshFilter>().sharedMesh;
                var lower=Resources.Load<Mesh>("Valley/CanopyFir");
                uint indices=mesh.GetIndexCount(0),saving=indices-lower.GetIndexCount(0);
                int count=checked((int)(MapLimit.Indices/indices+1));
                long excess=(long)count*indices-MapLimit.Indices;
                int distant=checked((int)((excess+saving-1)/saving));
                var factor=PlantFactor("Fir",prefab.transform.localScale);
                float size=8/group.size;
                var scale=new Vector3(size/factor.x,size/factor.y,size/factor.z);
                var tile=new ValleyMesh();
                for(int i=0;i<count;i++)
                    tile.AddStand("Fir",Matrix4x4.TRS(new Vector3(1+i*.001f,0,i<distant ? 950 : 250),
                        Quaternion.identity,scale));
                var field=new RidgePlanting(material,8,false);
                field.Add(tile,root);
                var live=new Submissions(material,material,false);
                live.directCamera=lens;
                live.directLayers=lens.cullingMask;
                live.scale=.5f/Mathf.Tan(lens.fieldOfView*.5f*Mathf.Deg2Rad);
                var planes=GeometryUtility.CalculateFrustumPlanes(lens);
                live.planes.Set(planes,planes);
                live.ReadOptics(lens,4128,2586,0,0);
                live.PrepareViewer(field,1);
                var pass=live.inventory;
                pass.Reset(false);
                live.BeginRoutes(MapLimit);
                live.Inventory(pass,field,default,null);
                live.EndRoutes(ref pass.Routes);
                if(pass.Total.Rows!=count || pass.Routes.Work.Indices!=MapLimit.Indices+excess ||
                   pass.Routes.Fits(count,false,MapLimit) || !MapLimit.HoldsSelection(pass.Total))
                    throw new InvalidOperationException("Real plant over-budget control did not exercise the native tier.");
                // A near-only or unbound lens cannot fit this work. Keep
                // the refusal and the unsent plan intact for the valid lens.
                var measured=live.primary;
                live.primary=default;
                live.FitRoutes(excess);
                Reject(()=>pass.Routes.Require(count,false,MapLimit));
                Reject(()=>{ _=live.SubmittedRoutes; });
                live.primary=measured;
                if(!live.AdmitLiveViewer() || live.FittedRows!=distant ||
                   live.FittedIndices!=distant*(long)saving || pass.Routes.Work.Rows!=count ||
                   pass.Routes.Work.Indices!=count*(long)indices-distant*(long)saving ||
                   pass.Routes.MainIndices!=pass.Routes.Work.Indices || pass.Routes.MirrorIndices!=0)
                    throw new InvalidOperationException("A budgeted viewer lost an eye or a physical tree.");
                live.PackViewer(pass.Routes);
                int found=0;
                foreach(var d in live.draws)
                for(int i=0;i<d.Count;i++)
                {
                    bool far=live.direct[d.Start+i].m23>500;
                    if(d.Mesh!=(far ? lower : mesh))
                        throw new InvalidOperationException("A near fir lost its native silhouette.");
                    if(far) found++;
                }
                if(found!=distant || live.ViewerComplete)
                    throw new InvalidOperationException("Unissued viewer marked complete or a distant fir was dropped.");
                live.Clear();
                Reject(()=>{ _=live.SubmittedRoutes; });
            }

#endif
            // Keep every physical caster. Only a cube that would otherwise
            // be refused may spend its smallest projected crowns on their
            // next authored casting tier. Decide before any pose upload.
            private static int MiddleThrough(ReadOnlySpan<long> savings,long excess)
            {
                if(excess<=0) return 0;
                for(int pixels=1;pixels<savings.Length;pixels++)
                    if((excess-=savings[pixels])<=0) return pixels;
                return 0;
            }

            private void FitSurvey(PlantPass pass,int mask,ReadOnlySpan<Vector3> origins)
            {
                long excess=pass.Total.CasterIndices-CubeCasterIndices;
                if(excess<=0 || mask!=RidgeField.SurveyMask) return;
                // Derive pixel size from the registered mount in both passes.
                // Null control disables ground substitution, never the tree tier.
                int edge=SurveyEdge(origins);
                if(edge<=0) return;
                Span<long> savings=stackalloc long[edge+1];
                savings.Clear();
                foreach(var (field,_) in pendingSurvey)
                {
                    if(!Included(field,mask)) continue;
                    foreach(var (level,_,first,count) in field.batches)
                        level.Source.SurveySavings(level,field.selected,first,count,origins[0],edge,savings);
                }
                int through=MiddleThrough(savings,excess);
                SurveyCrowns? joins=null;
                if(through==0)
                {
                    // Only a refused, lower-resolution public probe needs a
                    // second choice. Never trade away a close branch or fit a
                    // missing, private or differently posed half of a tree.
                    if(edge>=RidgeField.PublicProbe(0).Edge) return;
                    joins=new SurveyCrowns();
                    long remaining=CubeCasterIndices;
                    foreach(var (field,_) in pendingSurvey)
                    {
                        if(!Included(field,mask) || field.combinedCrowns || field.Loss!=0) continue;
                        for(int part=0;part<2;part++)
                        foreach(var (level,_,first,count) in field.batches)
                            if(level.Source.Trunk==(part==1) &&
                                !level.Source.OfferCrowns(joins,field,level,first,count,origins[0],edge,ref remaining))
                                return;
                    }
                    joins.Savings(savings);
                    through=MiddleThrough(savings,excess);
                    if(through==0) return;
                }
                long before=pass.Total.CasterIndices;
                pass.Reset(true);
                foreach(var (field,_) in pendingSurvey)
                {
                    if(!Included(field,mask)) continue;
                    field.Prepare(origins[0],.5f,planes,1,origins,through,joins);
                    Inventory(pass,field,origins[0],null);
                }
                joins?.Verify(through);
                for(int i=1;i<=through;i++) before-=savings[i];
                if(before!=pass.Total.CasterIndices)
                    throw new InvalidOperationException("Public tree tier changed the caster set.");
            }

            private SurveyPlantCount PreflightSurvey(int mask,ReadOnlySpan<Vector3> origins)
            {
                RequireDevice();
                if(!capture || origins.IsEmpty || (mask & (1<<SurveyLayer))==0)
                    throw new InvalidOperationException("Missing public probe layer.");
                if(!CensusActive && (origins.Length!=1 || mask!=RidgeField.SurveyMask))
                    throw new InvalidOperationException("One public probe per acquisition.");
                foreach(var p in origins)
                    if(!float.IsFinite(p.x) || !float.IsFinite(p.y) || !float.IsFinite(p.z))
                        throw new InvalidOperationException("Invalid survey origin.");
                inventory.Reset(true);
                foreach(var (field,_) in pendingSurvey)
                {
                    if(!Included(field,mask)) continue;
                    field.Prepare(origins[0],.5f,planes,1,origins);
                    Inventory(inventory,field,origins[0],null);
                }
                FitSurvey(inventory,mask,origins);
                return inventory.Total;
            }

            internal void SubmitSurvey(int mask,ReadOnlySpan<Vector3> origins)
            {
                if(CensusActive) Deferred=true;
                try
                {
#if UNITY_EDITOR
                    // Explicit observer-only fixtures verify cut restoration.
                    // Neither publish a texture nor mark a probe as started.
                    var inspect=InspectPublic;
                    if(observing || inspect!=null)
                    {
                        if(Application.isPlaying || CensusActive || inspect==null || InspectSubmission==null)
                            throw new InvalidOperationException("Unbound public plant inspector.");
                        PreflightSurvey(mask,origins);
                        DetailLimit.Require(inventory);
                        foreach(var (field,_) in pendingSurvey)
                            if(Included(field,mask) && field.used>0)
                            {
                                var poses=field.DirectPoses();
                                foreach(var (level,box,start,count) in field.batches)
                                {
                                    var settings=level.Settings(box);
                                    settings.layer=SurveyLayer;
                                    inspect(settings,level.Mesh,poses,start,count);
                                }
                            }
                        return;
                    }
#endif
                    if(!CensusOnly && (!ProbeBudgetKnown || !RidgeField.ProbeAllowed ||
                       !MeasuredProjection(mask,origins,facePixels)))
                        throw new InvalidOperationException("Unqualified or mismatched public plant survey.");
                    var total=PreflightSurvey(mask,origins);
                    long faces=total.TriangleFaces(origins.Length);
                    if(CensusOnly)
                    {
                        Debug.Log($"CPU survey owners={total.Owners} sites={total.Sites} rows={total.Rows} batches={total.Batches} triangles={total.Indices/3} casterTriangles={total.CasterIndices/3} probes={origins.Length} unculledTriangleFaces={faces} submitted=0");
                        throw new CensusRefused(total);
                    }
                    // A spatial split may reduce potential face references,
                    // but can never waive the independent total or caster cap.
                    if(!BoundedProbe(inventory))
                        throw new InvalidOperationException($"Combined public reflection envelope exceeded. edge={facePixels} "+
                            $"sites={total.Sites} rows={total.Rows} batches={total.Batches} indices={total.Indices} "+
                            $"casters={total.CasterIndices} faceIndices={inventory.FaceIndices}.");
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    // Include all six preflighted eyes. The eventual pass callbacks
                    // and the completed final mip are independent witnesses.
                    var projected=inventory.Faces;
                    Debug.Log($"PUBLIC BOUNDS frame={Time.frameCount} rows={total.Rows} batches={total.Batches} "+
                        $"indices={total.Indices} casters={total.CasterIndices} faces="+
                        $"{projected[0].Indices},{projected[1].Indices},{projected[2].Indices},"+
                        $"{projected[3].Indices},{projected[4].Indices},{projected[5].Indices}");
#endif
                    foreach(var (field,_) in pendingSurvey)
                    {
                        if(!Included(field,mask) || field.cover==null) continue;
                        if(field.cover.UploadDue) SurveyStarted=true;
                        field.cover.Publish(true,origins[0]);
                    }
                    foreach(var (field,_) in pendingSurvey)
                        if(Included(field,mask) && field.used>0)
                        {
                            SurveyStarted=true;
                            field.DrawPrepared(survey:true);
                        }
                }
                catch
                {
                    CancelSurvey();
                    throw;
                }
            }

            internal void CancelSurvey()
            {
                // A failed public pass can still have outstanding reads. End
                // ownership without dispatching any viewer or resetting the ticket.
                ViewerComplete=false;
                Deferred=true;
                viewerOpen=capture=combineViewer=false;
                try { foreach(var (field,_) in pendingSurvey) field.cover?.EndSurvey(); }
                finally { ReleaseSurvey(); }
            }

            internal void RestoreAndSubmitViewer()
            {
                try
                {
                    if(CensusActive) { Deferred=true; capture=false; return; }
                    foreach(var (field,_) in pendingSurvey) field.cover?.EndSurvey();
                    if(Deferred) return;
                    foreach(var (field,foliage) in pendingSurvey)
                    {
#if UNITY_EDITOR
                        BeforeRestore?.Invoke(field);
#endif
                        PrepareViewer(field,foliage);
                    }
                    capture=false;
                    Submit();
                }
                catch { CancelSurvey(); throw; }
                finally { ReleaseSurvey(); }
            }

            private void PrepareViewer(RidgePlanting field,float foliage)
            {
                try
                {
                    SetViewerOptics(field);
#if UNITY_EDITOR
                    changed|=!field.Prepare(eye,scale,planes,field.captured ? foliage : 1);
                    rebuild|=seen==owners.Count || !ReferenceEquals(owners[seen],field);
#else
                    field.Prepare(eye,scale,planes,field.captured ? foliage : 1);
#endif
                    if(seen==owners.Count) owners.Add(field);
                    else owners[seen]=field;
                    seen++;
                }
                finally { field.ForgetRoots(); }
            }

#if UNITY_EDITOR
            // Preserve the original sector boundaries for casters and groups
            // absent from either frustum. Never let a union admit a hidden draw.
            private void Append(RidgePlanting field,Level level,Bounds bounds,int first,int start,int count)
            {
                var mesh=level.Mesh;
                var settings=level.Settings(bounds);
                bool plain=settings.shadowCastingMode is ShadowCastingMode.Off or ShadowCastingMode.On &&
                    settings.matProps==null && settings.camera==null &&
                    settings.lightProbeUsage==LightProbeUsage.Off && settings.receiveShadows &&
                    (settings.material==wood || settings.material==leaves) &&
                    !level.Source.WallBatch(field.selected,start,count);
                bool join=plain && settings.shadowCastingMode==ShadowCastingMode.Off &&
                    GeometryUtility.TestPlanesAABB(planes.Direct,bounds) &&
                    GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(bounds));
                var key=(mesh,settings.material,settings.layer,settings.renderingLayerMask);
                if(join && open.TryGetValue(key,out int index))
                {
                    var prior=draws[index];
                    if(prior.Count+count<=Capacity)
                    {
                        parts.Add((index,field,level,first,start,count));
                        prior.Count+=count;
                        var area=prior.Settings.worldBounds;
                        IncludePlant(ref area,bounds);
                        prior.Settings.worldBounds=area;
                        draws[index]=prior;
                        return;
                    }
                }
                if(join) open[key]=draws.Count;
                parts.Add((draws.Count,field,level,first,start,count));
                draws.Add(new Draw { Mesh=mesh, Settings=settings, Count=count, Resident=plain });
            }

            // Assign disjoint slices in draw order. Keep the same order and
            // bounds if a material or transform needs ordinary instancing.
            private bool Pack(bool resident)
            {
                if(resident && draws.Exists(draw=>draw.Resident && !draw.Batched) && !table.Start(sites,rebuild)) return false;
                indexed=directCount=0;
                for(int i=0;i<draws.Count;i++)
                {
                    var draw=draws[i];
                    if(draw.Batched) continue;
                    draw.Resident&=resident;
                    draw.Start=draw.Resident ? indexed : directCount;
                    if(draw.Resident) indexed+=draw.Count;
                    else directCount+=draw.Count;
                    draw.Count=0;
                    draws[i]=draw;
                }
                if(directCount>0)
                {
                    PlantGroup.Budget.Check(group==null);
                    SiteTable.Budget.Check(indexed==0);
                }
                if(direct.Length<directCount) direct=new Matrix4x4[directCount];
                bool valid=true;
                foreach(var (group,field,level,first,start,count) in parts)
                {
                    var draw=draws[group];
                    if(draw.Batched) continue;
                    int output=draw.Start+draw.Count;
                    if(!draw.Resident)
                    {
                        level.Copy(field.selected,start,direct,output,count);
                        // The command pilot changes storage only. Check the
                        // actual selected matrices and original draw settings
                        // before issuing any commands. Append may union bounds.
                        if(draw.Mesh!=level.Mesh || !draw.Settings.Equals(level.Settings(draw.Settings.worldBounds)))
                            throw new InvalidOperationException("Changed direct plant draw parameters.");
                        for(int i=0;i<count;i++)
                            if(!direct[output+i].Equals(level.ExpectedPose(field.selected[start+i])))
                                throw new InvalidOperationException("Changed direct plant pose.");
                    }
                    else if(valid) valid=table.Choose(level.Source,first,field.selected,start,count,output);
                    draw.Count+=count;
                    draws[group]=draw;
                }
                if(valid && indexed>0) table.Publish(indexed);
                return valid;
            }

            private static bool Eligible(Material source) =>
                source.enableInstancing && source.shader.name=="Crossing/ValleySurface" &&
                source.shader.keywordSpace.FindKeyword(RidgePlantSubmission.Keyword).isValid &&
                RidgePlantSubmission.Compatible(source.GetFloat("_Surface"),source.GetFloat("_BronzeFinish"));

            private void ReleaseGroup()
            {
                group?.Retire();
                group=null;
            }

            // BRG uses the original selected indices, before the 511-instance
            // direct draw limit. Keep original bounds and sectors for casters.
            private static bool Batchable(in Draw draw) => draw.Resident &&
                draw.Settings.shadowCastingMode==ShadowCastingMode.Off &&
                (uint)draw.Settings.layer<32 && draw.Mesh.subMeshCount==1 &&
                draw.Mesh.GetTopology(0)==MeshTopology.Triangles &&
                !draw.Settings.material.IsKeywordEnabled(RidgePlantSubmission.Keyword);

            private void BindGroup()
            {
                int count=0;
                for(int i=0;i<draws.Count;i++)
                {
                    var draw=draws[i];
                    draw.Batched=Batchable(draw);
                    if(draw.Batched) count=checked(count+draw.Count);
                    draws[i]=draw;
                }
                if(count==0) { ReleaseGroup(); return; }
                try
                {
                    group??=PlantGroup.Create(sites);
                    group.Begin(count);
                    foreach(var (index,field,level,first,start,length) in parts)
                    {
                        var draw=draws[index];
                        if(draw.Batched) group.Add(level,draw.Settings,first,field.selected,start,length);
                    }
                    group.Publish(count);
                    return;
                }
                catch(Exception error) when(error is UnityException or InvalidOperationException or
                    ArgumentException or OutOfMemoryException or NotSupportedException)
                {
                    ReleaseGroup();
                    groupRejected=true;
                    Debug.LogWarning("Plant group preparation failed. Using ordinary submissions. "+error.Message);
                }
                for(int i=0;i<draws.Count;i++)
                {
                    var draw=draws[i];
                    draw.Batched=false;
                    draws[i]=draw;
                }
            }

            private void Build(bool resident,bool batch=false)
            {
                if(seen<owners.Count)
                {
                    owners.RemoveRange(seen,owners.Count-seen);
                    rebuild=true;
                }
                resident=resident && canRetire && Eligible(wood) && Eligible(leaves);
                batch=batch && resident && BatchRendererGroup.BufferTarget==BatchBufferTarget.RawBuffer &&
                    GraphicsSettings.useScriptableRenderPipelineBatching;
                if(available!=resident || grouping!=batch)
                {
                    available=resident;
                    grouping=batch;
                    rebuild=true;
                }
                if(group?.Failed==true)
                {
                    groupRejected=true;
                    changed=true;
                    ReleaseGroup();
                }
                if(!changed && !rebuild) return;
                draws.Clear();
                int total=0;
                foreach(var field in owners)
                {
                    foreach(var (level,bounds,start,count) in field.batches)
                        Append(field,level,bounds,total,start,count);
                    total=checked(total+field.planted);
                }
                // Every stand is append-only. Any change in the owner set or
                // its total size invalidates the mapping from sites to rows.
                rebuild|=total!=sites;
                sites=total;
                // A rejected allocation or singular matrix must not trigger
                // another allocation on every pan. Retry on a fresh catalogue.
                if(rebuild)
                {
                    ReleaseGroup();
                    rejected=groupRejected=false;
                }
                try
                {
                    if(batch && !groupRejected && FitsGroup(sites,SystemInfo.maxGraphicsBufferSize)) BindGroup();
                    resident=resident && !rejected && SiteTable.Fits(sites,SystemInfo.maxGraphicsBufferSize);
                    if(!Pack(resident))
                    {
                        rejected=true;
                        table.Clear();
                        Pack(false);
                    }
                    if(indexed==0 && rebuild) table.Clear();
                    if(RidgePlantSubmission.Cleanup.Blocked) CheckStorage(false);
                }
                catch(RidgePlantSubmission.StorageUnavailable)
                {
                    // No dispatch has occurred. Discard this incomplete plan,
                    // preserving every earlier generation's completion proof.
                    Clear();
                    throw;
                }
                open.Clear();
                parts.Clear();
                rebuild=changed=false;
            }

#endif
            // A draw has one colour mask (1 direct, 2 mirror, 3 shared)
            // or a shadow-only mask (4 | cameras). One source row can need a
            // second, opposite-camera shadow. Charge that upload independently.
            // This scratch spans one instanced draw, never the planted world.
            private const int ShadowProxy=8,Partitions=2*ShadowProxy;
            private readonly int[] routed=new int[Partitions*Capacity];
            private readonly TreeInventory treeInventory=new();

            // The low two bits select lenses. In the upper half of the same
            // scratch, 9–11 hold detached single crowns and 13–15 the next
            // authored tier. Neither set may enter a colour draw.
            internal static int RoutedKind(int slot)
            {
                if((uint)slot>=Partitions || (slot&3)==0)
                    throw new InvalidOperationException("Invalid plant route slot.");
                return (slot&ShadowProxy)==0 ? slot : (slot&3)|4;
            }

            internal static (int colour,int extra) Partition(int visible,int available,int receivers,bool casts)
            {
                int colour=visible&available;
                int extra=casts ? (receivers&available&~colour) : 0;
                return (colour,extra);
            }

            private int CameraMask(int available,Bounds box)
            {
                int visible=0;
                if((available&1)!=0 && GeometryUtility.TestPlanesAABB(planes.Direct,box) &&
                    planes.Terrain?.Visible(box,false)!=false) visible|=1;
                if((available&2)!=0 && (clippedMirror ?
                    GeometryUtility.TestPlanesAABB(mirrorClip,box) :
                    GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(box))) &&
                    planes.Terrain?.Visible(box,true)!=false) visible|=2;
                return visible;
            }

            // Resolve visibility and receiver masks once. Until the complete
            // viewer passes admission, retain only local row numbers and the
            // source of each contiguous slice. No matrices or GPU requests.
            // An oversized CPU census still reports its full counts, but has
            // no packable plan. A new viewer can never reuse the last plan.
            private sealed class Slices<T> where T:class
            {
                internal readonly List<(T Source,int Draw,int Count)> Parts=new();
                internal int[] Rows=Array.Empty<int>();
                private int used,limit,maxParts;

                internal void Begin(PlantPass.Limit bound)
                {
                    Parts.Clear();
                    used=0;
                    limit=checked((int)bound.Rows);
                    // At most one segment per partition per source batch.
                    maxParts=checked((int)bound.Batches*Partitions);
                }

                internal void Add(T source,int draw,int[] rows,int offset,int count)
                {
                    if(limit==0) return;
                    if(source==null || draw<0 || count<=0 || count>Capacity ||
                        offset<0 || offset>rows.Length-count)
                        throw new InvalidOperationException("Invalid plant source slice.");
                    if(count>limit-used || Parts.Count>=maxParts)
                    {
                        Begin(default);
                        return;
                    }
                    if(used+count>Rows.Length)
                        Array.Resize(ref Rows,Math.Min(limit,Math.Max(used+count,Rows.Length*2)));
                    Array.Copy(rows,offset,Rows,used,count);
                    Parts.Add((source,draw,count));
                    used+=count;
                }

                internal void Require(long rows)
                {
                    if(limit==0 || used!=rows)
                        throw new InvalidOperationException("Plant selection lacks a complete admitted row plan.");
                }
            }

            private readonly Slices<Level> slices=new();

            // Reference angular sizes of the existing single-root tiers at
            // the measured 1080-line command lens. A native display can see
            // more detail. Spend it until an actual route would be refused,
            // then change only the smallest qualifying single-root images.
            // No render target, FOV, site, motion or casting rule is changed.
            private const int ReferenceLines=1080;
            private const int SpanSteps=(int)(SprayPixels/CrownBand);
            private readonly Dictionary<Level,(Level? Next,float Span,uint Original,uint Replacement)> tiers=new();
            private readonly List<(Level Source,int Draw,int Count)> sourceParts=new();
            private readonly List<Draw> sourceDraws=new();
            private byte[] ranks=Array.Empty<byte>();
            private int lastSpan,lastSeat;
            private ulong lastSession,lastSequence;
            internal long FittedRows { get; private set; }
            internal long FittedIndices { get; private set; }
            internal PlantRoutes SubmittedRoutes=>ViewerComplete ? inventory.Routes :
                throw new InvalidOperationException("Incomplete plant viewer has no submission receipt.");

            // Charge the larger projected extent in each contributing lens.
            // The bounding square must also be smaller than one physical
            // pixel per source triangle, even on a denser future display.
            private static int Rank(double direct,int height,double mirror,int waterHeight,
                float span,uint indices)
            {
                if(!(direct>=0 && mirror>=0 && span>0) || indices==0 || indices%3!=0 ||
                   (direct>0 && height<=0) || (mirror>0 && waterHeight<=0)) return 0;
                double native=Math.Max(direct,mirror);
                if(!(native>0 && native*native<=indices/3)) return 0;
                double projected=Math.Max(direct*ReferenceLines/Math.Max(height,ReferenceLines),
                    mirror*ReferenceLines/Math.Max(waterHeight,ReferenceLines));
                return projected<=span ? (int)Math.Ceiling(SpanSteps*projected/span) : 0;
            }

            private int Rank(Bounds box,int cameras,float span,uint indices) =>
                Rank((cameras&1)!=0 ? primary.Measure(box,out _) : 0,mainHeight,
                    (cameras&2)!=0 ? detail.Measure(Reflected(box),out _) : 0,targetHeight,span,indices);

            private int ProjectedCut(long excess)
            {
                // Reserve one byte per staged row, never per planted site.
                int rows=checked((int)inventory.Routes.Work.Rows);
                slices.Require(rows);
                if(ranks.Length<rows) ranks=new byte[ViewerPoseCapacity(ranks.Length,rows)];
                for(int i=0;i<seen;i++)
                {
                    var field=owners[i];
                    foreach(var (level,_,_,_) in field.batches)
                    {
                        if(tiers.ContainsKey(level)) continue;
                        var next=level.Source.ProjectedTier(field,level,out float span);
                        uint original=level.Mesh.GetIndexCount(0);
                        uint replacement=next==null ? 0 : next.Mesh.GetIndexCount(0);
                        if(next!=null && (replacement==0 || replacement%3!=0 || replacement>=original ||
                            !level.Mesh.bounds.Equals(next.Mesh.bounds) || next.RetainOffscreen ||
                            !ReferenceEquals(level.Source,next.Source)))
                            throw new InvalidOperationException("Invalid single-root plant tier.");
                        tiers.Add(level,(next,span,original,replacement));
                    }
                }
                Span<long> savings=stackalloc long[SpanSteps+1];
                savings.Clear();
                int offset=0;
                foreach(var (source,index,count) in slices.Parts)
                {
                    var d=draws[index];
                    var tier=tiers[source];
                    if(tier.Next!=null && d.ViewKind<=3 && d.Mesh==source.Mesh &&
                        d.Settings.shadowCastingMode==ShadowCastingMode.Off && d.Settings.matProps==null)
                    {
                        for(int i=offset;i<offset+count;i++)
                        {
                            int site=slices.Rows[i];
                            int rank=Rank(source.Box(site),d.ViewKind,tier.Span,tier.Original);
                            ranks[i]=(byte)rank;
                            if(rank>0) savings[rank]=checked(savings[rank]+tier.Original-tier.Replacement);
                        }
                    }
                    else Array.Clear(ranks,offset,count);
                    offset+=count;
                }
                if(offset!=rows) throw new InvalidOperationException("Incomplete projected source plan.");
                int through=MiddleThrough(savings,excess);
                if(through==0) return 0;
                // Inward hysteresis on a contiguous view only. Never apply
                // another viewer's decision or cross the geometric bound.
                if(grant.Report!=null && grant.Session==lastSession && grant.Report.Seat==lastSeat &&
                   grant.Sequence==lastSequence+1 && lastSpan==through+1) through=lastSpan;
                return through;
            }

            private void FitRoutes(long excess)
            {
                FittedRows=FittedIndices=0;
                if(excess<=0) { lastSpan=0; return; }
                try
                {
                    int through=ProjectedCut(excess);
                    if(through==0) return;
                    var before=inventory.Routes;
                    sourceDraws.AddRange(draws);
                    sourceParts.AddRange(slices.Parts);
                    // Read and replace one slice in place. Each partition
                    // consumes exactly its old span of row numbers. Neither
                    // the visibility pass nor its private roots are replayed.
                    BeginRoutes(MapLimit);
                    int offset=0;
                    long savedMain=0,savedMirror=0;
                    Span<int> counts=stackalloc int[2];
                    Span<Bounds> areas=stackalloc Bounds[2];
                    foreach(var (source,index,count) in sourceParts)
                    {
                        var d=sourceDraws[index];
                        var tier=tiers[source];
                        if(tier.Next==null || d.ViewKind>3 ||
                            d.Settings.shadowCastingMode!=ShadowCastingMode.Off)
                        {
                            // A split shadow can have a larger union box
                            // than its source. Preserve that draw verbatim.
                            int prior=ReserveRoute(d.ViewKind,d.Mesh,d.Settings,count);
                            slices.Add(source,prior,slices.Rows,offset,count);
                            offset+=count;
                            continue;
                        }
                        counts.Clear();
                        for(int i=offset;i<offset+count;i++)
                        {
                            int site=slices.Rows[i];
                            int part=ranks[i]>0 && ranks[i]<=through ? 1 : 0;
                            Record(part,site,source.Box(site),counts,areas);
                        }
                        for(int part=0;part<2;part++)
                        {
                            int n=counts[part];
                            if(n==0) continue;
                            Mesh mesh=d.Mesh;
                            var level=source;
                            if(part==1)
                            {
                                level=tier.Next??throw new InvalidOperationException("Missing plant tier.");
                                mesh=level.Mesh;
                                long saved=checked((long)n*(tier.Original-tier.Replacement));
                                FittedRows+=n;
                                FittedIndices+=saved;
                                if((d.ViewKind&1)!=0) savedMain+=saved;
                                if((d.ViewKind&2)!=0) savedMirror+=saved;
                            }
                            var settings=d.Settings;
                            settings.worldBounds=areas[part];
                            int draw=ReserveRoute(d.ViewKind,mesh,settings,n);
                            slices.Add(level,draw,routed,part*Capacity,n);
                        }
                        offset+=count;
                    }
                    ref var next=ref inventory.Routes;
                    next.Work=default;
                    next.ShadowIndices=next.MainShadow=next.MirrorShadow=next.MainIndices=next.MirrorIndices=0;
                    EndRoutes(ref next);
                    if(FittedIndices<excess || next.Work.Rows!=before.Work.Rows ||
                       next.Work.Indices!=before.Work.Indices-FittedIndices ||
                       next.MainIndices!=before.MainIndices-savedMain ||
                       next.MirrorIndices!=before.MirrorIndices-savedMirror ||
                       next.Work.CasterIndices!=before.Work.CasterIndices ||
                       next.MainShadow!=before.MainShadow || next.MirrorShadow!=before.MirrorShadow ||
                       next.ShadowIndices!=before.ShadowIndices)
                        throw new InvalidOperationException("Projected plant plan changed its routed coverage.");
                    slices.Require(next.Work.Rows);
                    lastSpan=through;
                    lastSession=grant.Session;
                    lastSequence=grant.Sequence;
                    lastSeat=grant.Report?.Seat ?? -1;
                }
                finally
                {
                    sourceParts.Clear();
                    sourceDraws.Clear();
                    tiers.Clear();
                }
            }

            private void BeginRoutes(PlantPass.Limit staging)
            {
                open.Clear();
                draws.Clear();
                directCount=0;
                slices.Begin(staging);
            }

            private void EndRoutes(ref PlantRoutes tally)
            {
                for(int i=0;i<draws.Count;i++)
                {
                    var d=draws[i];
                    d.Start=checked((int)tally.Work.Rows);
                    tally.Charge(d.ViewKind,d.Count,d.Mesh.GetIndexCount(0),
                        d.Settings.shadowCastingMode!=ShadowCastingMode.Off);
                    draws[i]=d;
                }
                open.Clear();
            }

            // Merge only already-qualified mirror rows. Never widen a caster,
            // a direct draw or a private property block.
            private int ReserveRoute(int kind,Mesh mesh,RenderParams settings,int length)
            {
                bool join=kind==2 && settings.shadowCastingMode==ShadowCastingMode.Off &&
                    settings.matProps==null && settings.lightProbeUsage==LightProbeUsage.Off &&
                    settings.receiveShadows && (settings.material==wood || settings.material==leaves) &&
                    settings.material.renderQueue==(int)RenderQueue.Geometry;
                var key=(mesh,settings.material,settings.layer,settings.renderingLayerMask);
                if(join && open.TryGetValue(key,out int index))
                {
                    var prior=draws[index];
                    var check=prior.Settings;
                    var union=check.worldBounds;
                    check.worldBounds=settings.worldBounds;
                    if(prior.Count+length<=Capacity && check.Equals(settings))
                    {
                        prior.Count+=length;
                        IncludePlant(ref union,settings.worldBounds);
                        prior.Settings.worldBounds=union;
                        draws[index]=prior;
                        return index;
                    }
                }
                int next=draws.Count;
                if(join) open[key]=next;
                draws.Add(new Draw { Mesh=mesh,Settings=settings,ViewKind=kind,Count=length });
                return next;
            }

            private void Route(ref PlantRoutes tally,RidgePlanting field,Bounds? region,PlantPass survey)
            {
                treeInventory.Begin();
                var proof=planes.Shadows;
                int bit=1<<field.layer;
                int available=((directLayers&bit)!=0 ? 1 : 0) | ((mirrorLayers&bit)!=0 ? 2 : 0);
                Span<int> counts=stackalloc int[Partitions];
                Span<Bounds> areas=stackalloc Bounds[Partitions];
                foreach(var (level,bounds,start,count) in field.batches)
                {
                    counts.Clear();
                    var (species,part)=TreeInventory.Source(field,level.Source);
                    var filtered=level.Source.ShadowTier(level);
                    bool crown=level.Source.CrownCaster(level,field);
                    Level? detached=null;
                    // Count all reductions against the authored colour tier,
                    // including silhouettes admitted before route partition.
                    uint original=(level.ShadowSource??level).Mesh.GetIndexCount(0);
                    var settings=level.Settings(bounds);
                    bool casts=settings.shadowCastingMode==ShadowCastingMode.On;
                    if((!casts && settings.shadowCastingMode!=ShadowCastingMode.Off) ||
                        settings.camera!=null || settings.layer!=field.layer)
                        throw new InvalidOperationException("Unexpected plant draw ownership.");
                    for(int i=start;i<start+count;i++)
                    {
                        int local=field.selected[i];
                        if(region.HasValue && !region.Value.Contains(level.Source.Matrices[local].GetColumn(3)))
                            continue;
                        var box=level.Box(local);
                        PlantPass.Valid(box);
                        int visible=CameraMask(available,box);
                        if(level.ShadowGeometry && (!casts || visible!=0))
                            throw new InvalidOperationException("Offscreen plant silhouette entered a colour pass.");
                        int potential=0;
                        if(casts && (available&~visible)!=0)
                            potential=planes.Terrain?.Receivers(planes,box,false) ??
                                proof?.Receivers(planes.Direct,planes.Mirror,box) ?? 3;
                        var (colour,extra)=Partition(visible,available,potential,casts);
                        tally.Add(colour,extra);
                        if (part!=0)
                        {
                            survey.Trees.Rows++;
                            int other=level.Partner(local);
                            int mask=other<0 ? colour : CameraMask(colour,level.RootEnvelope(local));
                            treeInventory.Include(species,level.Source,local,part,mask,extra);
                            if (other>=0 && (!region.HasValue ||
                                region.Value.Contains(level.Source.Matrices[other].GetColumn(3))))
                            {
                                survey.Trees.Pairs++;
                                treeInventory.Include(species,level.Source,other,part,
                                    CameraMask(colour,level.RootEnvelope(other)),extra);
                            }
                        }
                        if(colour!=0) Record(colour,local,box,counts,areas);
                        if(extra==0) continue;
                        tally.ReferenceShadow(original);
                        int slot=extra|4;
                        // An original can still supply full direct colour and
                        // shade the mirror (or vice versa). Test only the extra
                        // shadow's lenses. Never lower a preselected silhouette
                        // twice or alias its pose with an aggregate crown.
                        if(crown && proof!=null)
                        {
                            var union=level.Source.CrownBox(level,local);
                            PlantPass.Valid(union);
                            var shape=level.Source.DetachedCrown(level,field,local,planes,union,extra);
                            if(shape!=null)
                            {
                                detached=shape;
                                box=union;
                                slot=ShadowProxy|extra;
                            }
                        }
                        if((slot&ShadowProxy)==0 && filtered!=null && proof!=null)
                        {
                            var union=box;
                            IncludePlant(ref union,filtered.Box(local));
                            PlantPass.Valid(union);
                            if(proof.CanFilter(planes.Direct,planes.Mirror,union,extra,
                                level.Source.Diameter(local),level.threshold))
                            {
                                box=union;
                                slot|=ShadowProxy;
                            }
                        }
                        Record(slot,local,box,counts,areas);
                    }
                    for(int slot=1;slot<Partitions;slot++)
                    {
                        int length=counts[slot];
                        if(length==0) continue;
                        int kind=RoutedKind(slot);
                        var mesh=level.Mesh;
                        if((slot&ShadowProxy)!=0)
                        {
                            var shape=(slot&4)==0 ? detached : filtered;
                            if(shape==null || (kind&4)==0 || !casts || level.ShadowGeometry)
                                throw new InvalidOperationException("Reduced crown escaped the shadow pass.");
                            mesh=shape.Mesh;
                        }
                        if(level.ShadowGeometry || (slot&ShadowProxy)!=0)
                            tally.Filtered(length,original,mesh.GetIndexCount(0));
                        var scoped=level.Settings(areas[slot]);
                        int cameras=kind&3;
                        scoped.camera=cameras==1 ? directCamera : cameras==2 ? reflectionCamera : null;
                        if((kind&4)!=0) scoped.shadowCastingMode=ShadowCastingMode.ShadowsOnly;
                        int draw=ReserveRoute(kind,mesh,scoped,length);
                        slices.Add(level,draw,routed,slot*Capacity,length);
                    }
                }
                treeInventory.Finish(ref survey.Trees,available);
            }

            private void Record(int kind,int local,Bounds box,Span<int> counts,Span<Bounds> areas)
            {
                int i=counts[kind]++;
                if(i>=Capacity) throw new InvalidOperationException("Overfilled plant partition.");
                routed[kind*Capacity+i]=local;
                if(i==0) areas[kind]=box;
                else IncludePlant(ref areas[kind],box);
            }

            private void BuildViewer()
            {
                CheckStorage(true);
                var expected=inventory.Routes;
                expected.Require(inventory.Total.Rows,clippedMirror,ViewerLimit);
                if(
#if UNITY_EDITOR
                    group!=null || table.Size!=0 || indexed!=0 ||
#endif
                    !directCamera ||
                    directCamera!.cullingMask!=directLayers ||
                    (reflectionCamera && reflectionCamera!.isActiveAndEnabled)!=clippedMirror ||
                    (clippedMirror && reflectionCamera!.cullingMask!=mirrorLayers))
                    throw new InvalidOperationException("Plant viewer changed before dispatch.");
                PackViewer(expected);
            }

            // The first camera gets exactly its demand. During a rising pan,
            // avoid allocating another full matrix array for every extra row.
            // Keep at most one command view of slack within the broad ceiling.
            // Spare rows are never copied, submitted or leased to the GPU.
            internal static int ViewerPoseCapacity(int retained,int required)
            {
                int maximum=checked((int)MapLimit.Rows);
                if(retained<0 || retained>maximum) throw new ArgumentOutOfRangeException(nameof(retained));
                if(required<0 || required>maximum) throw new ArgumentOutOfRangeException(nameof(required));
                if(required<=retained) return retained;
                if(retained==0) return required;
                return Math.Min(Mathf.NextPowerOfTwo(required),
                    Math.Min(maximum,checked(required+(int)DetailLimit.Rows)));
            }

            private void PackViewer(in PlantRoutes expected)
            {
                slices.Require(expected.Work.Rows);
                directCount=checked((int)expected.Work.Rows);
                if(direct.Length<directCount)
                    direct=new Matrix4x4[ViewerPoseCapacity(direct.Length,directCount)];
                int offset=0;
                foreach(var (source,index,count) in slices.Parts)
                {
                    var draw=draws[index];
                    if(count>draw.Count-draw.Written || draw.Start>directCount-draw.Count)
                        throw new InvalidOperationException("Plant append exceeds its admitted slice.");
                    int target=draw.Start+draw.Written;
                    source.Copy(slices.Rows,offset,direct,target,count);
                    for(int j=0;j<count;j++)
                        if(!direct[target+j].Equals(source.ExpectedPose(slices.Rows[offset+j])))
                            throw new InvalidOperationException("Changed routed plant pose.");
                    draw.Written+=count;
                    draws[index]=draw;
                    offset+=count;
                }
                var actual=new PlantRoutes();
                foreach(var d in draws)
                {
                    int cameras=d.ViewKind&3;
                    var camera=cameras==1 ? directCamera : cameras==2 ? reflectionCamera : null;
                    if(d.Written!=d.Count || d.Start!=actual.Work.Rows ||
                        d.Settings.camera!=camera || (!CensusActive && cameras!=3 && !camera) ||
                        ((d.ViewKind&4)!=0)!=(d.Settings.shadowCastingMode==ShadowCastingMode.ShadowsOnly))
                        throw new InvalidOperationException("Invalid plant draw slice or camera owner.");
                    actual.Charge(d.ViewKind,d.Written,d.Mesh.GetIndexCount(0),
                        d.Settings.shadowCastingMode!=ShadowCastingMode.Off);
                }
                if(offset!=directCount) throw new InvalidOperationException("Incomplete plant pose buffer.");
                expected.RequireWork(actual);
            }

            private bool AdmitLiveViewer()
            {
                ViewerLimit=LiveCoverage(inventory,clippedMirror);
                var selection=inventory.Total;
                ref var routes=ref inventory.Routes;
                routes.VerifyShadows();
                if(selection.Owners!=seen || (grant.Report!=null && seen==0))
                    throw new InvalidOperationException("Missing plant viewer inventory.");
                bool storage=ViewerLimit.HoldsSelection(selection) && routes.Work.Rows<=ViewerLimit.Rows &&
                    routes.Work.Batches<=ViewerLimit.Batches && routes.Work.CasterIndices<=ViewerLimit.CasterIndices;
                if(storage)
                {
                    // For all three viewer profiles the aggregate cap is
                    // one full eye. A shared draw spends indices once but
                    // is charged to each actual eye, checked again below.
                    FitRoutes(routes.Work.Indices-ViewerLimit.Indices);
                    if(routes.Fits(selection.Rows,clippedMirror,ViewerLimit)) return true;
                }
                Defer($"Plant routing refused before dispatch: sourceSites={selection.Sites} "+
                    $"sourceRows={selection.Rows} sourceIndices={selection.Indices} "+
                    $"rows={routes.Work.Rows}/{ViewerLimit.Rows} poseBytes={routes.PoseBytes} "+
                    $"batches={routes.Work.Batches}/{ViewerLimit.Batches} "+
                    $"indices={routes.Work.Indices}/{ViewerLimit.Indices} "+
                    $"casters={routes.Work.CasterIndices}/{ViewerLimit.CasterIndices} "+
                    $"colour={routes.MainIndices}+{routes.MirrorIndices}/{ViewerLimit.FaceIndices} "+
                    $"peak={ViewerLimit.PeakIndices} reflected={clippedMirror}.",true);
                return false;
            }

            internal void Submit()
            {
                ViewerComplete=false;
                FittedRows=FittedIndices=0;
                if(Deferred) return;
                if(CensusActive) throw new InvalidOperationException("Viewer closed during plant census.");
                if(capture) throw new InvalidOperationException("Viewer submission before the static survey finished.");
                if(!viewerOpen) throw new InvalidOperationException("Viewer submission requires a fresh admission.");
                viewerOpen=false;
                try
                {
                    inventory.Reset(false);
                    BeginRoutes(MapLimit);
                    for(int i=0;i<seen;i++) Inventory(inventory,owners[i],default,null);
                    EndRoutes(ref inventory.Routes);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    if(LandscapeEnvelope.Active) ViewerLimit.Require(inventory);
                    else
#endif
                    if(!AdmitLiveViewer()) return;
                    var selection=inventory.Total;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    // The measured study promises a particular subject.
                    // Ordinary play can legitimately face empty water.
                    if(LandscapeEnvelope.Active)
                    {
                        var colour=inventory.Routes.RequireColour(clippedMirror);
                        if(selection.Sites==0 || selection.Rows==0 || selection.Batches==0 ||
                           selection.CasterIndices==0 || (clippedMirror && inventory.Faces[1].Indices==0))
                            throw new InvalidOperationException("Missing plant colour or shadow work in the paired view.");
                        if(colour==PlantRoutes.ColourSource.ReflectedOnly)
                            Debug.Log("PILOT SUBJECT plants=reflected-only direct=absent");
                    }
                    Debug.Log($"PILOT PLANTS sites={selection.Sites} rows={selection.Rows} batches={selection.Batches} indices={selection.Indices} casters={selection.CasterIndices} faces={inventory.FaceIndices}");
#endif
                    inventory.Routes.Require(selection.Rows,clippedMirror,ViewerLimit);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    Debug.Log($"PILOT PLANT ROUTING mirror={clippedMirror} casterRejects={planes.Shadows?.Rejected} {inventory.Routes.Report()} {inventory.Trees.Report()}");
#endif
#if UNITY_EDITOR
                    // A CPU inspection can use a Metal Editor too. Capture
                    // the sink before it runs, even if it removes itself.
                    bool live=!CensusOnly && InspectSubmission==null;
#endif
                    SubmitViewer();
#if UNITY_EDITOR
                    ViewerComplete=live;
#else
                    ViewerComplete=true;
#endif
                    reported=false;
                }
                catch(RidgePlantSubmission.StorageUnavailable error) { Defer(error); }
                finally { slices.Begin(default); }
            }

            // The CPU grant remains the hard bound for each camera and case.
            // The GPU owns only single-lens, noncasting, opaque viewer rows.
            internal static (int Rows,int Batches) ViewCapacity =>
                (checked((int)DetailLimit.Rows),checked((int)DetailLimit.Batches));

            private enum Plan { lobby,pressure,size,unavailable,direct,busy,indexed }
            private Plan PrepareIndexed(out int main,out int reflected)
            {
                main=reflected=0;
                // A cut disposes the old audience's device before its final
                // reader can retire. Use only this freshly packed direct stream
                // for that bounded interval, including the return to the lobby.
                int cost=RidgePlantSubmission.Viewer.DirectCost(inventory.Routes,ViewerLimit);
                if(RidgePlantSubmission.Viewer.DirectWhileRetiring(grant,motion?.Frame ?? default,cost))
                    return Plan.busy;
                if(grant.Report==null) return Plan.lobby;
                if(motion==null || !RidgePlantSubmission.Viewer.Current(grant,motion.Frame))
                    throw new InvalidOperationException("Viewer grant changed before plant dispatch.");
                if(!supported) return Plan.unavailable;
                if(!Combining) return Plan.pressure;
#if UNITY_EDITOR
                if(InspectSubmission!=null || !Application.isPlaying) return Plan.direct;
#endif
                if(device==null && RidgePlantSubmission.Viewer.Budget.Count>0)
                    throw new RidgePlantSubmission.StorageUnavailable("Plant viewer still owns its GPU grant.");
                var capacity=device?.Capacity ??
                    RidgePlantSubmission.Viewer.PageCapacity(RidgePlantSubmission.Viewer.DevicePages);
                if(device==null && !RidgePlantSubmission.Viewer.CanOpen(capacity.Rows,capacity.Batches))
                    return Plan.unavailable;
                // PackViewer has already charged and validated the full direct
                // path. Only admitted single-lens runs need device storage.
                // Decide the complete packet before opening any GPU page.
                int commands=0;
                for(int i=0;i<draws.Count;i++)
                {
                    var d=draws[i];
                    if(!RidgePlantSubmission.Viewer.Eligible(d.Settings,d.Mesh,d.ViewKind,wood,leaves)) continue;
                    d.Device=++commands;
                    draws[i]=d;
                    if(d.ViewKind==1) main+=d.Count;
                    else reflected+=d.Count;
                }
                if(commands==0) return Plan.direct;
                if(!RidgePlantSubmission.Viewer.Fits(capacity,main+reflected,commands)) return Plan.size;
                device??=new RidgePlantSubmission.Viewer(capacity.Rows,capacity.Batches);
                device.Begin(grant,directCamera!,clippedMirror ? reflectionCamera : null,wood,leaves);
                foreach(var d in draws)
                    if(d.Device!=0 && d.Device!=1+device.Add(d.Settings,d.Mesh,d.ViewKind,d.Count))
                        throw new InvalidOperationException("Changed plant command order.");
                int offset=0;
                foreach(var (level,index,count) in slices.Parts)
                {
                    int command=draws[index].Device;
                    if(command!=0)
                        for(int i=0;i<count;i++)
                        {
                            int local=slices.Rows[offset+i];
                            device.AddSite(command-1,level.ExpectedPose(local),level.Box(local));
                        }
                    offset+=count;
                }
                return device.Prepare(grant,planes.Direct,mirrorClip,cost) ? Plan.indexed : Plan.busy;
            }

            // Functional menu samples only. Use the post-occupation,
            // post-shroud selection, then verify one actual surveyed crown
            // against the colour draw issued for this exact camera. Neither
            // conservative bounds nor indirect submission proves pixels.
            internal sealed class HighlandView
            {
                internal readonly int Frame=Time.frameCount;
                internal readonly Camera Lens;
                internal readonly DuelView Report;
                internal RidgePlanting? Field;
                private bool? submitted;
                internal void Commit(int expected,bool issued)
                {
                    if((expected>=0)!=issued) throw new InvalidOperationException("Highland colour draw was not submitted.");
                    submitted=issued;
                }
                internal HighlandView(Camera lens,DuelView report) { Lens=lens;Report=report; }
                internal bool Read() => Frame==Time.frameCount && submitted.HasValue ? submitted.Value :
                    throw new InvalidOperationException("Missing highland viewer submission.");
            }

            internal HighlandView? Highland;

            private int HighlandDraw(HighlandView sample)
            {
                var field=sample.Field;
                if(field==null || owners.IndexOf(field,0,seen)<0 || sample.Frame!=Time.frameCount ||
                   sample.Lens!=directCamera || !ReferenceEquals(grant.Report,sample.Report) ||
                   !Included(field,directLayers))
                    throw new InvalidOperationException("Wrong highland viewer.");
                var map=sample.Report.Layout;
                foreach(var (level,_,start,count) in field.batches)
                {
                    // Never substitute wood-only LODs, fallen timber, the
                    // exterior forest or a decorative nurse at another root.
                    if(level.ShadowGeometry || level.Source.Trunk || !level.Source.Timber ||
                       TreeInventory.Source(field,level.Source).species<0) continue;
                    bool Surveyed(int index)
                    {
                        var root=Socket(level.Source.Matrices[index],map.MainY);
                        return map.HighlandRoot(root.X,root.Y) && CameraMask(1,level.RootEnvelope(index))!=0;
                    }
                    for(int i=start;i<start+count;i++)
                    {
                        int local=field.selected[i];
                        if(CameraMask(1,level.Box(local))==0) continue;
                        int other=level.Partner(local);
                        if(!Surveyed(local) && (other<0 || !Surveyed(other))) continue;
                        int offset=0;
                        foreach(var (source,index,rows) in slices.Parts)
                        {
                            var draw=draws[index];
                            // Only reflection-only rows may merge across
                            // slices. Main and shared draws keep exact order.
                            if(level.Source.Carries(level,source) && draw.ViewKind is 1 or 3 &&
                               draw.Mesh==source.Mesh && draw.Settings.material==leaves &&
                               draw.Settings.shadowCastingMode!=ShadowCastingMode.ShadowsOnly &&
                               draw.Settings.camera==(draw.ViewKind==1 ? directCamera : null) &&
                               draw.Written==rows && leaves.enableInstancing && leaves.shader.isSupported)
                                for(int j=0;j<rows;j++)
                                    if(slices.Rows[offset+j]==local &&
                                       direct[draw.Start+j].Equals(level.ExpectedPose(local))) return draw.Start;
                            offset+=rows;
                        }
                        throw new InvalidOperationException("Selected highland crown lost its main colour draw.");
                    }
                }
                return -1;
            }

            private void SubmitViewer()
            {
#if UNITY_EDITOR
                var inspect=InspectSubmission;
                if(CensusOnly && (!observing || inspect==null || grant.Report!=null))
                    throw new InvalidOperationException("Unbound viewer plant inspector.");
#endif
                BuildViewer();
                try
                {
                    var plan=PrepareIndexed(out int main,out int reflected);
                    bool indexed=plan==Plan.indexed;
                    var sample=Highland;
                    Highland=null;
                    int expected=sample==null ? -1 : HighlandDraw(sample);
                    bool issued=false;
                    var consumed=new PlantRoutes();
                    if(!CensusOnly)
                        for(int i=0;i<seen;i++) owners[i].cover?.Publish(false,eye);
                    foreach(var draw in draws)
                    {
                        if(indexed && draw.Device>0)
                        {
                            device!.Draw(grant,draw.Device-1,draw.Settings,draw.Mesh);
                            if(expected==draw.Start) issued=true;
                        }
                        else
#if UNITY_EDITOR
                        if(inspect!=null)
                            inspect(draw.Settings,draw.Mesh,direct,draw.Start,draw.Count);
                        else
#endif
                        {
                            Graphics.RenderMeshInstanced(draw.Settings,draw.Mesh,0,direct,draw.Count,draw.Start);
                            if(expected==draw.Start) issued=true;
                        }
                        if(draw.Start!=consumed.Work.Rows)
                            throw new InvalidOperationException("Reordered or omitted plant draw.");
                        consumed.Charge(draw.ViewKind,draw.Count,draw.Mesh.GetIndexCount(0),
                            draw.Settings.shadowCastingMode!=ShadowCastingMode.Off);
                    }
                    if(indexed) device!.Verify();
                    inventory.Routes.RequireWork(consumed);
                    if(grant.Report!=null && (motion==null || !RidgePlantSubmission.Viewer.Current(grant,motion.Frame)))
                        throw new InvalidOperationException("Plant viewer changed during dispatch.");
                    sample?.Commit(expected,issued);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    var packed=inventory.Routes.Work;
                    int gpu=indexed ? main+reflected : 0;
                    Debug.Log($"PILOT PLANTS PACKED rows={packed.Rows} batches={packed.Batches} indices={packed.Indices} casters={packed.CasterIndices} allocatedPoseBytes={(long)direct.Length*RidgePlantSubmission.MatrixBytes} catalogueRows=0 indexedMain={(indexed?main:0)} indexedMirror={(indexed?reflected:0)} plan={plan}");
                    RidgePlantSubmission.Submitted(directCount-gpu,0,gpu);
#endif
                }
                finally { device?.End(); }
            }

            internal void Clear()
            {
                ViewerComplete=false;
                lastSpan=0;
                ranks=Array.Empty<byte>();
                viewerOpen=false;
                grant=default;
                motion=null;
                device?.Dispose();
                device=null;
#if UNITY_EDITOR
                observing=false;
                ReleaseGroup();
                parts.Clear();
                table.Clear();
                sites=indexed=0;
                changed=false;
                rebuild=true;
#endif
                ReleaseSurvey();
                owners.Clear();
                directCamera=reflectionCamera=null;
                slices.Begin(default);
                slices.Rows=Array.Empty<int>();
                mainScale=mirrorScale=0;
                clippedMirror=false;
                draws.Clear();
                open.Clear();
                direct=Array.Empty<Matrix4x4>();
                directCount=seen=0;
            }

#if UNITY_EDITOR
            internal Action<RidgePlanting>? BeforeRestore;
            internal Action<RenderParams,Mesh,Matrix4x4[],int,int>? InspectPublic;
            internal Action<RenderParams,Mesh,Matrix4x4[],int,int>? InspectSubmission;
            internal void Inspect(Action<RenderParams,Mesh,Matrix4x4[],int,int> visit)
            {
                Build(false);
                foreach(var draw in draws) visit(draw.Settings,draw.Mesh,direct,draw.Start,draw.Count);
            }
            internal static bool FitsTable(int rows,long bytes)=>SiteTable.Fits(rows,bytes);
            internal int SelectionWrites=>table.Uploaded;
            internal void DeferResidentRelease(Action<Action> defer)
            {
                table.DelayRelease=defer;
                table.MarkSubmitted(Time.frameCount);
            }
            internal Func<int,int,GraphicsBuffer>? Allocation { set=>table.Allocate=value; }
            internal ArraySegment<Matrix4x4> DirectRows=>new(direct,0,directCount);
            internal int InspectTable(Action<Matrix4x4[],Normals[],int[]> visit)
            {
                Build(true);
                if(indexed>0) table.Inspect(indexed,visit);
                return indexed;
            }
            internal void InspectGroup(Plane[] planes,uint mask,Action<float[],int[],int,int,Bounds> visit)
            {
                Build(true,true);
                if(group==null) throw new InvalidOperationException("Expected an active BRG plant selection.");
                group.Inspect(planes,mask,visit);
            }
            internal GraphicsBuffer DeferGroupRelease(Action<Action> defer)
            {
                group!.DelayRelease=defer;
                group.Submit(Time.frameCount);
                return group.Backing;
            }
            internal int GroupRows=>group?.Count??0;
            internal int Retained=>direct.Length+table.Size;
#endif
        }
    }
}
