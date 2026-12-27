#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // These are the same authored prefab meshes as the courtyard trees.
    // There are too many individual hillside plants for a Renderer per
    // sprig. Use RidgeCompany's instanced path with immutable site poses.
    internal sealed partial class RidgePlanting
    {
        // RenderMeshInstanced includes inverse matrices for nonuniform scale.
        internal const int Capacity = 511;
        // Unity consumes a camera-bound draw on the first cubemap face.
        // One frame-scoped layer serves every face while ViewerMask keeps
        // the public poses out of both gameplay lenses and their mirrors.
        internal const int SurveyLayer = 15;
        internal const float WindMargin = .16f;
        private readonly Dictionary<(string key,Material material,int sector), Stand> stands = new();
        // Levels flush in stand order. Keep the chosen site indices so a
        // change of lens never needs to copy or invert an unchanged pose.
        private readonly List<int[]> buffers = new();
        private readonly List<(Level level,Bounds bounds,int start,int count)> batches = new();
        private int[] selected = System.Array.Empty<int>();
        private Matrix4x4[] direct = System.Array.Empty<Matrix4x4>();
        private bool directReady;
        private int planted, used;
        private readonly Material canopy;
        private readonly bool shadows,combinedCrowns;
        private readonly int layer;
        private readonly Views previous = new();
#if UNITY_EDITOR
        private readonly Views planes = new();
#endif
        private Vector3 lastEye;
        private float lastScale,lastFoliage;
        private bool captured, reusable;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
        // Individual classifications, whole-span copies and the subset
        // whose ordered bounds were also retained on this preparation.
        internal int IndividualSites, SpanSites, ReusedSites;
#if UNITY_EDITOR
        internal int GroupedSites;
#endif

        [System.Flags]
        internal enum Cause
        {
            None=0, Cube=1, FirstView=2, Planted=4, Ground=8, Damage=16, Retired=32,
            Eye=64, Frustum=128, Scale=256, Foliage=512
        }
        private Cause pending=Cause.Cube;
        internal Cause LastCause { get; private set; }
        internal int SameSites, ChangedSites, UnseenSites;
        private Decisions? decisions;

        // Opt in only for attribution. Disable at observer or capture cuts
        // to release history. Hits before the first rebuild have no baseline.
        internal void TrackDecisions(bool enabled)
        {
            if (enabled) decisions ??= new Decisions();
            else decisions=null;
        }

        // Stands and their site indices are append-only. Record the actual
        // accepted level in site order, before batching can reorder it.
        // Fill gaps (including rejected whole blocks) with the hidden choice.
        private sealed class Decisions
        {
            private readonly Dictionary<Stand,List<Level?>> history=new();
            private List<Level?> levels=null!;
            private int next;
            internal bool Seeded => history.Count>0;

            internal void Begin(Stand stand,int count)
            {
                if (!history.TryGetValue(stand,out var prior))
                    history.Add(stand,prior=new List<Level?>(count));
                levels=prior;
                next=0;
            }

            internal void Through(RidgePlanting owner,int end,Level? level=null)
            {
                for (;next<end;next++)
                {
                    if (next==levels.Count)
                    {
                        levels.Add(level);
                        owner.UnseenSites++;
                    }
                    else if (levels[next]==level) owner.SameSites++;
                    else
                    {
                        levels[next]=level;
                        owner.ChangedSites++;
                    }
                }
            }
        }
#endif
        private List<Rect>? clear, proposed, clearTrees;
        private int surveyedRoots=-1;
        private List<ServiceLane>? services;
        private (Vector4 west,Vector4 east,Vector4 ends,Vector4 bends) drives;
        internal float Loss { get; private set; }

        internal static RidgePlanting StandingGrove(Material foliage,RidgeMap chart) =>
            new RidgePlanting(foliage,8,combinedCrowns:chart.Estuary);

        public RidgePlanting(Material foliage, int layer, bool shadows=true,bool combinedCrowns=false)
        {
            if((uint)layer>=32 || layer==SurveyLayer)
                throw new System.ArgumentOutOfRangeException(nameof(layer));
            canopy = foliage;
            this.shadows=shadows;
            this.combinedCrowns=combinedCrowns;
            this.layer = layer;
        }

        public void Add(ValleyMesh tile, Transform site, Material? surface = null)
        {
            if (tile.Plants == null) return;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            pending|=Cause.Planted;
#endif
            reusable=false;
            var material = surface ?? canopy;
            material.enableInstancing = true;
            Matrix4x4 origin = site.localToWorldMatrix;
            foreach (var (name, matrix) in tile.Plants)
            {
                // Unity culls each instanced submission as a unit. Separate
                // the north/south groves on the two banks, and remote stands
                // beyond the quays from every local light's shadow volume.
                var anchor = origin.MultiplyPoint3x4(matrix.GetColumn(3));
                int reach = anchor.z < -100 ? 0 : anchor.z < 13 ? 1 : anchor.z < 100 ? 2 : 3;
                int sector = (anchor.x < 0 ? 4 : 0) + reach;
                var key = (name,material,sector);
                if (!stands.TryGetValue(key,out var stand))
                {
                    stands.Add(key,stand = new Stand(name,material,layer,buffers,
                        RidgeSceneClock.ScaleOf(site),shadows,combinedCrowns));
                    stand.Shed=Shedding(name,stand.Trunk);
                }
                stand.Add(origin * matrix,this);
                planted++;
            }
        }

        // The standing batch survives a cut for both undo and last-known
        // reports. Bind the cut to actual wood, even on the completion tick.
        internal bool TryTrunk(Vector3 near,bool grove,out Vector3 root,out float height)
        {
            root=default;
            height=0;
            float best=float.PositiveInfinity;
            foreach (var entry in stands)
            {
                // Mature wood is a separate mesh on clearable ground. On
                // permanent rock the two linked pines include their trunks.
                bool eligible=grove ? entry.Value.Trunk : entry.Key.key is "Fir" or "LarchSlim";
                if(eligible) entry.Value.NearestTrunk(near,ref best,ref root,ref height);
            }
            return height>0;
        }

        // Partial loss can expose a bare fork but never clear the lot.
        // Only the report's existing standing flag retires the whole group.
        internal void Damage(float loss)
        {
            if (Loss==loss) return;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            pending|=Cause.Damage;
#endif
            reusable=false;
            Loss=loss;
            foreach (var entry in stands)
                entry.Value.Shed=Shedding(entry.Key.key,entry.Value.Trunk);
        }

        private float Shedding(string key,bool trunk)
        {
            if (Understory(key)) return 0;
            bool paired=trunk || key.EndsWith("Leaf",System.StringComparison.Ordinal);
            return paired ? Mathf.InverseLerp(.2f,.94f,Loss) : Loss*.48f;
        }

        // Scan the seat report once for both held work and occupied ground.
        // Never carve a plant from a plan, a stale mark or a hidden site.
        internal void Occupied(DuelView state,System.Span<float> cutting,
            Vector4 west=default,Vector4 east=default,Vector4 ends=default,Vector4 bends=default)
        {
            var map=state.Layout;
            if (clear==null && !map.FreePlacement && !map.Wilds && west.w==0 && east.w==0) return;
            clear ??= new List<Rect>();
            proposed ??= new List<Rect>();
            var areas = proposed;
            areas.Clear();
            if (map.FreePlacement || map.Wilds)
            {
                void Reserve(int x,int y,int halfX,int halfY)
                {
                    Vector3 p = RidgeField.World(x,y,map.Station);
                    // Allow the same wind margin as the nursery draw bounds.
                    float dx = halfX * .001f + 2*WindMargin, dz = halfY * .001f + 2*WindMargin;
                    areas.Add(Rect.MinMaxRect(p.x-dx,p.z-dz,p.x+dx,p.z+dz));
                }
                foreach (var u in state.Units)
                {
                    if (u.Health<=0) continue;
                    // Use the last two seconds of confirmed contact. The
                    // remaining timer is pinned even when an administrator
                    // changes the configured duration after work begins.
                    if (u.State==Work.Fell && u.WorkTicks>0 && RidgeFelling.Visible(state,u.AimSite))
                        cutting[u.AimSite]=Mathf.Max(cutting[u.AimSite],1-u.WorkTicks/(2f*Duel.Rate));
                    if (!map.FreePlacement || RidgeStats.Mobile(u.Kind)) continue;
                    var site = new RidgeSite(u);
                    Reserve(site.X,site.Y,site.HalfX,site.HalfY);
                }
                for (int seat=0; map.FreePlacement && seat<state.SeatCount; seat++)
                {
                    var report = state.WorksFor(seat);
                    if (report.Phase == SitePhase.None) continue;
                    var side = state.FactionOf(seat);
                    int bank = state.BankOf(seat);
                    var p = report.Point(map,bank);
                    Reserve(p.X,p.Y,report.Width(side)/2,report.Depth(side)/2);
                    if (side != Side.Custodians || report.Independent) continue;
                    var wing = CampusReport.Service(bank,map);
                    Reserve(wing.X,wing.Y,wing.HalfX,wing.HalfY);
                }
            }
            var next=(west,east,ends,bends);
            if (clear.Count == areas.Count && drives.Equals(next))
            {
                int i = 0;
                while (i < clear.Count && clear[i] == areas[i]) i++;
                if (i == clear.Count) return;
            }
            drives=next;
            (clear,proposed) = (areas,clear);
            ApplyGround(false);
        }

        // A legacy lobby can reuse its hillside across observer sessions.
        internal void ClearOccupied()
        {
            proposed?.Clear();
            if(clear==null) return;
            bool restore=PrivateGround || clearTrees!=null;
            services?.Clear();
            drives=default;
            clear.Clear();
            if(restore) ApplyGround(clearTrees!=null);
            clearTrees=null;
        }

        // Hold the observed service arc with the strand's occupancy, never
        // with the public map. Cache closed runs too: testing the shoulders
        // belongs to a change of dock geometry, not every ferry report.
        internal readonly struct ServiceLane
        {
            private readonly int x,y,heading;
            private readonly Vector2 sill,right;
            private readonly float reach,bend;

            internal ServiceLane(RidgeMap map,ShoreSite site)
            {
                x=site.X; y=site.Y; heading=site.Heading;
                var p=site.At(-site.Pier.DryLength);
                var origin=RidgeField.World(p.X,p.Y,map.Station);
                sill=new Vector2(origin.x,origin.z);
                right=new Vector2((float)site.Across(x+1,y),(float)site.Across(x,y-1));
                RidgeFootingCuts.TryService(map,site,out reach,out bend);
            }

            internal bool Matches(ShoreSite site) => x==site.X && y==site.Y && heading==site.Heading;

            internal bool Contains(Vector2 foot,float margin)
            {
                if (reach<=0) return false;
                var delta=foot-sill;
                float d=delta.x*right.y-delta.y*right.x;
                if (d<RidgeSettlements.DriveHalfWidth-margin || d>reach+margin) return false;
                float across=Vector2.Dot(delta,right)-RidgeSettlements.DriveOffset(d,reach,bend);
                return Mathf.Abs(across)<=RidgeSettlements.DriveHalfWidth+margin;
            }
        }

        // Evaluate the private lanes at the plant's actual depth.
        // A bent lane must leave the grass beside it and in the gap intact.
        private bool InDrive(Vector2 foot)
        {
            const float margin=2*WindMargin;
            bool Ramp(Vector4 ramp,int first)
            {
                if(ramp.w==0) return false;
                float inward=(foot.x-ramp.x)*ramp.w;
                if(inward < -margin) return false;
                bool Lane(float z,int index)
                {
                    float reach=Mathf.Max(drives.ends[index],RidgeSettlements.DriveReach);
                    if(inward>reach+margin) return false;
                    float centre=z+RidgeSettlements.DriveOffset(inward,reach,drives.bends[index]);
                    return Mathf.Abs(foot.y-centre)<=RidgeSettlements.DriveHalfWidth+margin;
                }
                return Lane(ramp.y,first) || Lane(ramp.z,first+1);
            }
            if (services!=null)
                foreach (var lane in services)
                    if (lane.Contains(foot,margin)) return true;
            return Ramp(drives.west,0) || Ramp(drives.east,2);
        }

        private static bool Understory(string key) =>
            key is "NurseryGreen" or "NurseryBloom" or "StrandSedge" or "FieldBarley" or "BeachcombOre";

        // Separate field and shore batches supply their own observed areas.
        // Share the ground-cover test without exchanging either observer's list.
        internal void ClearGround(List<Rect> areas,bool all=false,List<ServiceLane>? lanes=null)
        {
            // Waterfront reuses the caller's list. Keep the same exclusions
            // if another tile is appended after the ground was occupied.
            clear ??= new List<Rect>();
            clear.Clear();
            clear.AddRange(areas);
            services?.Clear();
            if (lanes is { Count:>0 })
            {
                services ??= new List<ServiceLane>();
                services.AddRange(lanes);
            }
            if (all)
            {
                clearTrees ??= new List<Rect>();
                clearTrees.Clear();
                clearTrees.AddRange(areas);
            }
            ApplyGround(all);
        }

        // A crown can extend into a surveyed cell while its trunk is still
        // behind the opaque bank. Suppress the whole decorative tree until
        // its foot is known. The per-pixel shroud still covers every unknown
        // fragment. Never feed private apertures back into the survey.
        internal void RootSurvey(RidgeShroud.Ground ground)
        {
            int count=ground.View==null ? -1 : planted;
            if (!ground.Changed && count==surveyedRoots) return;
            surveyedRoots=count;
            bool changed=false;
            foreach (var stand in stands.Values) changed|=stand.ObserveRoots(ground);
            if (!changed) return;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            pending|=Cause.Ground;
#endif
            reusable=false;
        }

        private void ApplyGround(bool all)
        {
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            pending|=Cause.Ground;
#endif
            reusable=false;
            foreach (var entry in stands)
                if (all || Understory(entry.Key.key))
                    entry.Value.Occupied(clear!,this);
        }

        private sealed class Views
        {
            internal readonly Plane[] Direct = new Plane[6], Mirror = new Plane[6];

            internal void Set(Plane[] direct,Plane[] mirror)
            {
                System.Array.Copy(direct,Direct,Direct.Length);
                System.Array.Copy(mirror,Mirror,Mirror.Length);
            }

            internal bool Matches(Views other)
            {
                static bool Same(Plane[] a,Plane[] b)
                {
                    for (int i=0;i<a.Length;i++)
                        if (!a[i].normal.Equals(b[i].normal) || a[i].distance!=b[i].distance) return false;
                    return true;
                }
                return Same(Direct,other.Direct) && Same(Mirror,other.Mirror);
            }
        }

        private static (Vector3 eye,float scale) ReadLens(Camera lens,float bias,Views planes)
        {
            GeometryUtility.CalculateFrustumPlanes(lens,planes.Direct);
            RiverMirror.PlantFrustum(lens,planes.Mirror);
            // Both views use the direct lens's existing LOD classification.
            return (lens.transform.position,bias/(2*Mathf.Tan(lens.fieldOfView*Mathf.Deg2Rad*.5f)));
        }

        // CPU submissions, including static probes and unsupported renderers,
        // expand the very same selection. No second LOD or coverage decision.
        private Matrix4x4[] DirectPoses()
        {
            if (directReady) return direct;
            if (direct.Length<used) direct=new Matrix4x4[used];
            foreach (var (level,_,start,count) in batches)
                level.Copy(selected,start,direct,start,count);
            directReady=true;
            return direct;
        }

        private bool PrivateGround => surveyedRoots>=0 || clear is { Count:>0 } || clearTrees is { Count:>0 } ||
            services is { Count:>0 } || drives.west.w!=0 || drives.east.w!=0;

#if UNITY_EDITOR
        internal System.Action<RenderParams,Mesh,Matrix4x4[],int,int>? InspectSubmission;
#endif
        private void DrawPrepared(bool pressure=false,bool survey=false)
        {
            var poses=DirectPoses();
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            var stream=pressure || survey ? null : RidgePlantSubmission.Active;
            if (stream!=null && stream.Begin(Time.frameCount,used,batches.Count))
            {
                foreach (var (level,bounds,start,count) in batches)
                    stream.Add(level.Settings(bounds),level.Mesh,start,count);
                if (stream.Submit(poses)) return;
            }
#endif
            foreach (var (level,bounds,start,count) in batches)
            {
                var settings=level.Settings(bounds);
                if(survey) settings.layer=SurveyLayer;
#if UNITY_EDITOR
                if(InspectSubmission!=null)
                {
                    InspectSubmission(settings,level.Mesh,poses,start,count);
                    continue;
                }
#endif
                Graphics.RenderMeshInstanced(settings,level.Mesh,0,poses,count,start);
            }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            RidgePlantSubmission.Submitted(survey ? 0 : used,0,survey ? used : 0);
#endif
        }

        // Reuse the exact ordered selection. Submit every batch every
        // frame so lights, wind, material updates and all cameras stay live.
        private bool Prepare(Vector3 eye,float scale,Views frustum,float foliage,
                             System.ReadOnlySpan<Vector3> origins=default)
        {
            bool survey=!origins.IsEmpty;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            IndividualSites=SpanSites=ReusedSites=0;
#if UNITY_EDITOR
            GroupedSites=0;
#endif
            LastCause=pending;
            pending=captured ? Cause.None : Cause.FirstView;
            SameSites=ChangedSites=UnseenSites=0;
            if (decisions!=null && (LastCause&(Cause.Cube|Cause.FirstView))==0)
            {
                if (!lastEye.Equals(eye)) LastCause|=Cause.Eye;
                if (lastScale!=scale) LastCause|=Cause.Scale;
                if (lastFoliage!=foliage) LastCause|=Cause.Foliage;
                if (!previous.Matches(frustum)) LastCause|=Cause.Frustum;
                if (reusable && LastCause==Cause.None)
                {
                    if (decisions.Seeded) SameSites=planted;
                    else UnseenSites=planted;
                }
            }
#endif
            if (!survey && reusable && lastEye.Equals(eye) && lastScale==scale && lastFoliage==foliage &&
                previous.Matches(frustum)) return true;
            reusable=false;
            batches.Clear();
            used=0;
            if (selected.Length<planted) selected=new int[planted];
            directReady=false;
            int first=0;
            foreach (Stand group in stands.Values)
            {
                group.First=first;
                group.Prepare(this,eye,scale,captured && !survey ? frustum : null,foliage,origins);
                first+=group.Matrices.Count;
            }
            // A public cube cannot seed a viewer selection or consume its
            // first-frame policy. The original occupancy bits remain intact.
            if (survey) return false;
            if (captured)
            {
                lastEye=eye;
                lastScale=scale;
                lastFoliage=foliage;
                previous.Set(frustum.Direct,frustum.Mirror);
                reusable=true;
            }
            captured = true;
            return false;
        }

        private void Flush(Level level,Bounds bounds,int[] buffer,int count)
        {
            // A full level can flush between two other levels' submissions.
            System.Array.Copy(buffer,0,selected,used,count);
            batches.Add((level,bounds,used,count));
            used+=count;
        }

        internal bool RetireDrawCache()
        {
            if (selected.Length==0) return false;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            pending|=Cause.Retired;
#endif
            reusable=false;
            batches.Clear();
            selected=System.Array.Empty<int>();
            direct=System.Array.Empty<Matrix4x4>();
            directReady=false;
            return true;
        }

#if UNITY_EDITOR
        internal bool Inspect(Camera lens,float bias,
            System.Action<RenderParams,Mesh,Matrix4x4[],int,int> visit,float foliage=1)
        {
            var (eye,scale)=ReadLens(lens,bias,planes);
            return InspectPrepared(eye,scale,visit,captured ? foliage : 1);
        }

        internal bool Inspect(Vector3 eye,float scale,Plane[] frustum,
            System.Action<RenderParams,Mesh,Matrix4x4[],int,int> visit,float foliage=1)
        {
            planes.Set(frustum,frustum);
            return InspectPrepared(eye,scale,visit,foliage);
        }

        private bool InspectPrepared(Vector3 eye,float scale,
            System.Action<RenderParams,Mesh,Matrix4x4[],int,int> visit,float foliage)
        {
            bool reused=Prepare(eye,scale,planes,foliage);
            var poses=DirectPoses();
            foreach (var (level,bounds,start,count) in batches)
                visit(level.Settings(bounds),level.Mesh,poses,start,count);
            return reused;
        }
#endif

        private static bool InView(Views planes,Bounds area)
        {
            return GeometryUtility.TestPlanesAABB(planes.Direct,area) ||
                GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(area));
        }

        private static Bounds Reflected(Bounds area)
        {
            // Reflect the bounds instead of the river mirror's camera.
            var centre=area.center;
            centre.y=2*ValleyFall.Water-centre.y;
            area.center=centre;
            return area;
        }

        // A grove pairs its wood and leaf draws after planting. Resolve one
        // authored design for both, including the same ratio at every LOD.
        // Smaller shrubs and beds have no separate survey entry. Their prefab
        // root is their editable frame, just as for the loose court instances.
        internal static Vector3 PlantFactor(string name,Vector3 authored,RidgeScaleSnapshot? scale=null) => name switch
        {
            "QuayTierWood" or "QuayTierLeaf" => RidgeKit.Factor("QuayTier",scale),
            "QuayParasolWood" or "QuayParasolLeaf" => RidgeKit.Factor("QuayParasol",scale),
            "QuayUprightWood" or "QuayUprightLeaf" => RidgeKit.Factor("QuayUpright",scale),
            "Fir" or "FirSlim" or "FirWide" or "Larch" or "LarchSlim" or "LarchWide"
                => RidgeKit.Factor(name,scale),
            _ => authored
        };

        // Postmultiply so grade, site offsets, slope and yaw survive.
        internal static Matrix4x4 PlantPose(Matrix4x4 matrix,Vector3 factor) =>
            factor.Equals(Vector3.one) ? matrix : matrix*Matrix4x4.Scale(factor);

        // Skip runs in planting order, without sorting or changing the
        // indices used to pair a stripped trunk with its leaves.
        private struct Block
        {
            internal const int Length=32;
            private Vector3 min,max;
            private float smallest,largest;
            private uint covered, unseen;

            internal bool Unseen(int i)=>(unseen&(1u<<(i%Length)))!=0;

            internal bool Mask(int i,bool hide)
            {
                if (Unseen(i)==hide) return false;
                unseen^=1u<<(i%Length);
                Retained=null;
                return true;
            }
            internal Level? Retained;
            internal Bounds Prefix,Result;
            internal bool HasPrefix;

            internal Block(Vector3 centre)
            {
                this=default;
                min=max=centre;
                smallest=float.PositiveInfinity;
            }

            internal void Include(Vector3 centre,float extent)
            {
                min=Vector3.Min(min,centre);
                max=Vector3.Max(max,centre);
                smallest=Mathf.Min(smallest,Mathf.Abs(extent));
                largest=Mathf.Max(largest,Mathf.Abs(extent));
            }

            internal void Cover(int index,bool occupied)
            {
                uint bit=1u<<(index%Length);
                covered=occupied ? covered|bit : covered&~bit;
                Retained=null;
            }

            internal void Include(Bounds box)
            {
                min=Vector3.Min(min,box.min);
                max=Vector3.Max(max,box.max);
            }

            internal void Merge(in Block b)
            {
                min=Vector3.Min(min,b.min);
                max=Vector3.Max(max,b.max);
                smallest=Mathf.Min(smallest,b.smallest);
                largest=Mathf.Max(largest,b.largest);
                covered|=b.covered;
                unseen|=b.unseen;
                Retained=null;
            }

            internal bool Hidden(Vector3 eye,float scale,float casterThreshold,Views planes)
            {
                // A shadow caster can contribute from outside both views.
                // Bound the projected size from above, distance from below.
                Vector3 nearest=Vector3.Max(min,Vector3.Min(max,eye));
                float projected=largest*scale;
                if (projected*projected>=casterThreshold*(eye-nearest).sqrMagnitude) return false;
                // Pad the coarse box against rounding at the frustum edge.
                var area=new Bounds((min+max)*.5f,max-min+Vector3.one*(2*WindMargin));
                return !InView(planes,area);
            }

            // A changing eye may keep an entire run at the same level. Prove
            // the previous choices still hold using the current projection,
            // including zoom. Any overlap with a transition uses the site path.
            internal bool TrySpan(Vector3 eye,float scale,Views planes,Level[] levels,out Level? level)
            {
                level=null;
                if ((covered|unseen)!=0) return false;
                float x=eye.x<min.x ? eye.x-min.x : eye.x>max.x ? eye.x-max.x : 0;
                float y=eye.y<min.y ? eye.y-min.y : eye.y>max.y ? eye.y-max.y : 0;
                float z=eye.z<min.z ? eye.z-min.z : eye.z>max.z ? eye.z-max.z : 0;
                float near=x*x+y*y+z*z;
                x=Mathf.Max(eye.x-min.x,max.x-eye.x);
                y=Mathf.Max(eye.y-min.y,max.y-eye.y);
                z=Mathf.Max(eye.z-min.z,max.z-eye.z);
                float far=x*x+y*y+z*z;
                float low=smallest*scale, high=largest*scale;
                low*=low;
                high*=high;
                if (Retained!=null && low>=Retained.threshold*far &&
                    (Retained==levels[0] || high<Retained.Earlier*near))
                    level=Retained;
                else
                {
                    foreach (var candidate in levels)
                    {
                        if (high<candidate.threshold*near) continue;
                        if (!(low>=candidate.threshold*far)) return false;
                        level=candidate;
                        break;
                    }
                }
                return level==null || level.RetainOffscreen || Contained(planes);
            }

            internal bool Contained(Views planes)
            {
                if (Inside(planes.Direct,min,max)) return true;
                var lower=min;
                var upper=max;
                lower.y=2*ValleyFall.Water-max.y;
                upper.y=2*ValleyFall.Water-min.y;
                return Inside(planes.Mirror,lower,upper);
            }

            private static bool Inside(Plane[] planes,Vector3 lower,Vector3 upper)
            {
                // The least favourable corner must lie inside every plane.
                // Keep a guard beyond the individual boxes' wind expansion.
                foreach (var plane in planes)
                {
                    var n=plane.normal;
                    var corner=new Vector3(n.x>=0 ? lower.x : upper.x,n.y>=0 ? lower.y : upper.y,
                        n.z>=0 ? lower.z : upper.z);
                    if (!(plane.GetDistanceToPoint(corner)>WindMargin)) return false;
                }
                return true;
            }
        }

        private sealed class Stand
        {
            private readonly List<(Vector3 center,float extent,bool covered)> sites = new();
            internal readonly List<Matrix4x4> Matrices = new();
            internal int First;
            private readonly List<Block> blocks = new();
            // Four adjacent runs can share one LOD test. Each run retains
            // its own coverage mask and exact fallback at a batch boundary.
            private const int Runs=4;
            private Block[] sections=System.Array.Empty<Block>();
            private bool dirty;

            private void RebuildSections()
            {
                int n=(blocks.Count+Runs-1)/Runs;
                if (sections.Length<n) sections=new Block[n];
                for (int i=0;i<n;i++)
                {
                    int first=i*Runs, end=Mathf.Min(first+Runs,blocks.Count);
                    ref var region=ref sections[i];
                    region=blocks[first];
                    region.Retained=null;
                    for (int j=first+1;j<end;j++) region.Merge(blocks[j]);
                }
                dirty=false;
            }
            private readonly Level[] levels;
            private readonly float size;
            private readonly Vector3 focus;
            private readonly Vector3 factor;
            private readonly float casterThreshold=float.PositiveInfinity;
            private readonly bool low;
            internal readonly bool Trunk;
            internal float Shed;

            internal Stand(string name, Material material, int layer, List<int[]> buffers,
                RidgeScaleSnapshot scale,bool shadows,bool combinedCrowns)
            {
                var settings = new RenderParams(material) {
                    layer = layer, shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    receiveShadows = true, lightProbeUsage = LightProbeUsage.Off
                };
                var prefab = RidgeKit.RequirePrefab(name);
                factor=PlantFactor(name,prefab.transform.localScale,scale);
                Trunk=name.EndsWith("Wood",System.StringComparison.Ordinal);
                low=Understory(name);
                var group = prefab.GetComponent<LODGroup>();
                size = group.size;
                focus = group.localReferencePoint;
                // Plant LODs have one identity child. Wind is evaluated after
                // transformation and may extend past the rest bounds.
                var lods = group.GetLODs();
                levels = new Level[lods.Length];
                float earlier=float.PositiveInfinity;
                for (int i=0;i<levels.Length;i++)
                {
                    Mesh mesh = lods[i].renderers[0].GetComponent<MeshFilter>().sharedMesh;
                    // A broadleaf's last separate wood tier is still the
                    // middle crown tier. Only the leaf kit has the distant,
                    // combined proxy. Keep the branch shadow attached to its
                    // trunk until both switch to that proxy.
                    bool retain = i==0 || !low && (i<lods.Length-1 ||
                        Trunk && lods[i].screenRelativeTransitionHeight>0);
                    if (i == buffers.Count) buffers.Add(new int[Capacity]);
                    // A standing Estuary broadleaf already carries the bole and
                    // crown in one distant mesh. Let that visible proxy shade
                    // its own ground. Do not retain remote offscreen sectors
                    // or submit a second tree just to obtain its shadow.
                    var tier=settings;
                    bool combined=combinedCrowns && i==lods.Length-1 &&
                        name.EndsWith("Leaf",System.StringComparison.Ordinal);
                    if (!retain && !combined) tier.shadowCastingMode=ShadowCastingMode.Off;
                    levels[i] = new Level(this,mesh,lods[i].screenRelativeTransitionHeight,
                        retain,buffers[i],tier,earlier);
                    earlier=Mathf.Min(earlier,levels[i].threshold);
                    if (retain) casterThreshold=Mathf.Min(casterThreshold,levels[i].threshold);
                }
            }

            internal void Add(Matrix4x4 matrix,RidgePlanting owner)
            {
                // Settle the final frame before computing LOD and culling.
                matrix=PlantPose(matrix,factor);
                Vector3 s = matrix.lossyScale;
                float extent = size*Mathf.Max(s.x,Mathf.Max(s.y,s.z));
                Vector3 center=matrix.MultiplyPoint3x4(focus);
                var areas=low ? owner.clear : owner.clearTrees;
                dirty=true;
                if (sites.Count%Block.Length==0) blocks.Add(new Block(center));
                var block=blocks[blocks.Count-1];
                block.Include(center,extent);
                foreach(var level in levels) block.Include(level.CacheBounds(matrix));
                bool covered=areas!=null && Covered(matrix,areas,owner);
                block.Cover(sites.Count,covered);
                if (!low && owner.surveyedRoots>=0) block.Mask(sites.Count,true);
                blocks[blocks.Count-1]=block;
                Matrices.Add(matrix);
                sites.Add((center,extent,covered));
            }

            internal void NearestTrunk(Vector3 near,ref float best,ref Vector3 root,ref float height)
            {
                foreach (var m in Matrices)
                {
                    float x=near.x-m.m03,z=near.z-m.m23;
                    float distance=x*x+z*z;
                    if (distance>=best) continue;
                    best=distance;
                    root=m.GetColumn(3);
                    height=m.m11*levels[0].Top;
                }
            }

            // Keep discovery independent of occupation. Either can change
            // at a paused tick. Only invalidate altered runs and their parent.
            internal bool ObserveRoots(RidgeShroud.Ground ground)
            {
                if (low) return false;
                bool changed=false;
                for (int first=0;first<sites.Count;first+=Block.Length)
                {
                    var block=blocks[first/Block.Length];
                    int end=Mathf.Min(first+Block.Length,sites.Count);
                    bool update=false;
                    for (int i=first;i<end;i++) update|=block.Mask(i,ground.HiddenRoot(Matrices[i]));
                    if (!update) continue;
                    blocks[first/Block.Length]=block;
                    changed=dirty=true;
                }
                return changed;
            }

            internal void Occupied(List<Rect> areas,RidgePlanting owner)
            {
                dirty=true;
                for (int i=0; i<sites.Count; i++)
                {
                    var site=sites[i];
                    site.covered=Covered(Matrices[i],areas,owner);
                    sites[i]=site;
                    var block=blocks[i/Block.Length];
                    block.Cover(i,site.covered);
                    blocks[i/Block.Length]=block;
                }
            }

            private static bool Covered(Matrix4x4 m,List<Rect> areas,RidgePlanting owner)
            {
                var foot=new Vector2(m.m03,m.m23);
                if (owner.InDrive(foot)) return true;
                foreach (var area in areas)
                    if (area.Contains(foot)) return true;
                return false;
            }

            internal void Prepare(RidgePlanting owner,Vector3 eye,float scale,Views? planes,float foliage,
                                  System.ReadOnlySpan<Vector3> origins)
            {
                bool survey=!origins.IsEmpty;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                owner.decisions?.Begin(this,sites.Count);
#endif
                // Stripping can retain the last wood tier beyond the normal
                // transition. The coarse bounds must include its shadow.
                bool forceCaster=Trunk && Shed>0 && levels[levels.Length-1].RetainOffscreen;
                bool spans=foliage>=1 && planes!=null && Shed==0;
                bool grouped=spans && blocks.Count>1;
                if (grouped && dirty) RebuildSections();
                for(int first=0;first<sites.Count;first+=Block.Length)
                {
                    if (grouped && first%(Block.Length*Runs)==0)
                    {
                        int stop=Mathf.Min(sites.Count,first+Block.Length*Runs);
                        ref var region=ref sections[first/Block.Length/Runs];
                        if (region.TrySpan(eye,scale,planes!,levels,out var common) &&
                            (common==null || common.Append(owner,first,stop,ref region)))
                        {
#if UNITY_EDITOR
                            if (stop-first>Block.Length) owner.GroupedSites+=stop-first;
#endif
                            first+=Block.Length*(Runs-1);
                            continue;
                        }
                    }
                    var block=blocks[first/Block.Length];
                    int end=Mathf.Min(first+Block.Length,sites.Count);
                    if (spans && block.TrySpan(eye,scale,planes!,levels,out var span))
                    {
                        if (span==null) continue;
                        if (span.Append(owner,first,end,ref block))
                        {
                            blocks[first/Block.Length]=block;
                            continue;
                        }
                    }
                    if (planes!=null && !forceCaster && block.Hidden(eye,scale,casterThreshold,planes)) continue;
                    // A mixed level run can still fit wholly in one view.
                    var clipping=planes!=null && block.Contained(planes) ? null : planes;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                    owner.IndividualSites+=end-first;
#endif
                    for(int i=first;i<end;i++)
                    {
                        var (center,extent,covered)=sites[i];
                        if (!survey && (covered || block.Unseen(i))) continue;
                        // A stripped fork needs its own last LOD because the
                        // distant leaf proxy normally includes the trunk.
                        bool stripped=Shed>0 && Mathf.Repeat((i+1)*.618034f,1)<Shed;
                        if (stripped && !Trunk) continue;
                        float projected = extent * scale;
                        float distance = (eye-center).sqrMagnitude;
                        // A shared submission needs the finest level required
                        // by any public probe. The first origin is already eye.
                        if(survey)
                            for(int j=1;j<origins.Length;j++)
                                distance=Mathf.Min(distance,(origins[j]-center).sqrMagnitude);
                        // Only distant scenic trees. Never introduce a new
                        // cull at the last authored level or affect a grove.
                        float detail=foliage<1 && distance>60*60 ? projected*foliage : projected;
                        foreach (Level level in levels)
                            if (detail*detail >= level.threshold*distance ||
                                (level==levels[levels.Length-1] &&
                                 (stripped || projected*projected>=level.threshold*distance)))
                            {
                                level.Add(owner,i,clipping);
                                break;
                            }
                    }
                }
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                owner.decisions?.Through(owner,sites.Count);
#endif
                foreach (var level in levels) level.Flush(owner);
            }
        }

        private sealed class Level
        {
            internal readonly Mesh Mesh;
            internal float Top => Mesh.bounds.max.y;
            private readonly RenderParams settings;
            internal readonly Stand Source;
            private readonly int[] indices;
            internal readonly float threshold;
            private int count;
            private Bounds bounds;
            internal readonly bool RetainOffscreen;
            internal readonly float Earlier;
            private readonly List<Bounds> boxes = new();

            internal Level(Stand source,Mesh mesh,float ratio,bool retain,int[] indices,RenderParams settings,float earlier)
            {
                Mesh = mesh;
                RetainOffscreen = retain;
                Earlier=earlier;
                Source=source;
                this.indices = indices;
                this.settings=settings;
                threshold = ratio * ratio;
            }

            internal Bounds Box(int local)=>boxes[local];

            internal Bounds CacheBounds(Matrix4x4 matrix)
            {
                // Bounds follow the actual rotated, scaled mesh. Account for
                // wind even if the foliage pivot is on a narrow trunk.
                var b=Mesh.bounds;
                Vector3 span=b.extents;
                Vector3 Axis(Vector3 axis)
                {
                    var v=matrix.MultiplyVector(axis);
                    return new Vector3(Mathf.Abs(v.x),Mathf.Abs(v.y),Mathf.Abs(v.z));
                }
                Vector3 e=Axis(Vector3.right*span.x) + Axis(Vector3.up*span.y)
                    + Axis(Vector3.forward*span.z);
                var area=new Bounds(matrix.MultiplyPoint3x4(b.center),2*e+Vector3.one*(2*WindMargin));
                boxes.Add(area);
                return area;
            }

            internal void Copy(int[] selected,int first,Matrix4x4[] target,int start,int length)
            {
                for (int i=0;i<length;i++) target[start+i]=Source.Matrices[selected[first+i]];
            }

            internal void Add(RidgePlanting owner,int index,Views? planes)
            {
                var area = boxes[index];
                if (!RetainOffscreen && planes!=null && !InView(planes,area)) return;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                owner.decisions?.Through(owner,index);
                owner.decisions?.Through(owner,index+1,this);
#endif
                if (count==0) bounds=area;
                else bounds.Encapsulate(area);
                indices[count++] = index;
                if (count==Capacity) Flush(owner);
            }

            internal bool Append(RidgePlanting owner,int first,int end,ref Block block)
            {
                int length=end-first;
                // A split may interleave full submissions from different LODs.
                if (count+length>Capacity) return false;
                // Bounds.Encapsulate rounds after each site. Only reuse the
                // exact ordered result when the incoming bound also matches.
                bool same=block.Retained==this && block.HasPrefix==(count!=0)
                    && (count==0 || block.Prefix.Equals(bounds));
                if (same) bounds=block.Result;
                else
                {
                    block.Retained=this;
                    block.HasPrefix=count!=0;
                    block.Prefix=bounds;
                    int i=first;
                    if (count==0) bounds=boxes[i++];
                    for (;i<end;i++) bounds.Encapsulate(boxes[i]);
                    block.Result=bounds;
                }
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                owner.SpanSites+=length;
                if (same) owner.ReusedSites+=length;
                owner.decisions?.Through(owner,first);
                owner.decisions?.Through(owner,end,this);
#endif
                for (int i=0;i<length;i++) indices[count+i]=first+i;
                count+=length;
                if (count==Capacity) Flush(owner);
                return true;
            }

            internal void Flush(RidgePlanting owner)
            {
                if (count==0) return;
                owner.Flush(this,bounds,indices,count);
                count=0;
            }

            internal RenderParams Settings(Bounds bounds)
            {
                var result=settings;
                result.worldBounds=bounds;
                return result;
            }
        }
    }

    internal static partial class ValleyTerrain
    {
        // An off-centre crown can be wider at a distant LOD. Use the actual
        // masters and include the paired trunk, independent of planting yaw.
        private static readonly Dictionary<string,(float Radius,float Rise,Bounds Shape)> crowns = new();
        internal static float PlantRadius(string key,RidgeScaleSnapshot? scale=null) =>
            PlantEnvelope(key,scale).Radius;

        internal static (float Radius,float Rise,Bounds Shape) PlantEnvelope(string key,RidgeScaleSnapshot? scale=null)
        {
            bool standard=scale==null || ReferenceEquals(scale,RidgeScale.Default);
            float radius=0,rise=0;
            var shape=new Bounds();
            if (standard && crowns.TryGetValue(key,out var cached)) return cached;
            var prefab = RidgeKit.RequirePrefab(key);
            var factor = RidgePlanting.PlantFactor(key,prefab.transform.localScale,scale);
            var group = prefab.GetComponent<LODGroup>();
            foreach (var lod in group.GetLODs())
            {
                var b = lod.renderers[0].GetComponent<MeshFilter>().sharedMesh.bounds;
                var corner = new Vector2((Mathf.Abs(b.center.x)+b.extents.x)*factor.x,
                                         (Mathf.Abs(b.center.z)+b.extents.z)*factor.z);
                shape.Encapsulate(Vector3.Scale(b.min,factor));
                shape.Encapsulate(Vector3.Scale(b.max,factor));
                radius = Mathf.Max(radius,corner.magnitude);
                rise = Mathf.Max(rise,(Mathf.Abs(b.center.y)+b.extents.y)*factor.y);
            }
            if (standard) crowns[key] = (radius,rise,shape);
            return (radius,rise,shape);
        }

        // Both banks share the same master library. A lot has its own draw,
        // independent of the road, work sites, starting seat or adjacent lots.
        public static ValleyMesh Woodlot(RidgeMap map,int seat,int index,ValleyMesh wood,int variant=0)
        {
            if (map.Estuary) return RidgeGrove.EstuaryStand(map.Survey,seat,index,wood,variant);
            var stand=WoodlotSites(map,seat,index,wood,variant);
            // The public woodlot owns its roots and its clearing lifetime.
            // Competing crowns do not require a raised terrain survey.
            if (LayeredGrowth(map))
            {
                RidgeGrove.LayerWoodlot(stand.Leaves,stand.Pine,stand.Radius);
                RidgeGrove.DressWoodlot(stand.Leaves,wood,map,map.Grove(seat,index),stand.Pine,stand.Belt,stand.Mature);
            }
            return stand.Leaves;
        }

        internal static float GrowingRoom((int X,int Y,int Width,int Depth) lot,int dx,int dz) =>
            Mathf.Min(lot.Width-Mathf.Abs(dx),lot.Depth-Mathf.Abs(dz))*.001f - RidgePlanting.WindMargin;

        // The seeded planting owns roots, species, spacing and the
        // playable footprint independently of competition above ground.
        internal static (ValleyMesh Leaves,string Pine,float Radius,Vector2 Belt,float Mature) WoodlotSites(
            RidgeMap map,int seat,int index,ValleyMesh wood,int variant)
        {
            var leaves = new ValleyMesh();
            var g = map.Grove(seat,index);
            int climate = map.Dress(seat);
            int seed = unchecked(climate*379 + g.X*73 + g.Y*43 + variant*104729);
            var roll = new System.Random(seed);
            var brush = new System.Random(seed ^ 0x41ba2d7);
            float Range(float a,float b) => Mathf.Lerp(a,b,(float)roll.NextDouble());
            float Scatter(float a,float b) => Mathf.Lerp(a,b,(float)brush.NextDouble());
            float w = (g.Width-RidgeLayout.Clearance)*.001f;
            float d = (g.Depth-RidgeLayout.Clearance)*.001f;
            Vector3 Root(Vector2 offset,out float room)
            {
                int x = g.X + Mathf.RoundToInt(offset.x*1000);
                int y = g.Y - Mathf.RoundToInt(offset.y*1000);
                room = GrowingRoom(g,x-g.X,g.Y-y);
                return new Vector3(x-RidgeLayout.OriginX,map.Grade(x,y)-65,map.MainY-y)*.001f;
            }

            // CU-N01 sheltered orchards and FS-N01 cool slopes. Read the
            // maturity of the adjacent meadow, even on an unoccupied survey.
            Vector3 centre = Root(Vector2.zero,out _);
            var plan = new FieldPlan(map,seat);
            plan.Sample(centre.x,centre.z,out byte crop,out _);
            float ripe = Maturity(crop);
            float coast = map.Coastal ? Mathf.Clamp01((map.ShelfTop-g.Y)/(float)RidgeCoast.Slope) : 0;
            float Moisture(Vector3 p) => SlopeMoisture(climate,p.x,p.z,coast);
            float wet = Moisture(centre);
            bool lowland = wet > .52f;
            int form = lowland ? 1 : roll.Next(2)*2;
            var (name,original,_) = RidgeEast.TreeDesign(form);
            float radius = Mathf.Max(PlantRadius(name+"Wood",map.Scale),PlantRadius(name+"Leaf",map.Scale));
            bool bronze = wet < .53f && ripe > Range(.38f,.80f);
            string pine = bronze ? "LarchWide" : wet > .56f ? "FirWide" : "Fir";
            float pineRadius = PlantRadius(pine,map.Scale);

            // Windrows bend around broad trunks. Vary spread and height
            // together on the paired meshes. Leave room for the outer shoots.
            // A fellable thicket has a continuous high crown, unlike the
            // scattered meadow clumps. Every trunk, sapling and tuft still
            // belongs to this single damageable woodland compartment.
            bool rear=map.Flanks && Mathf.Abs(g.X-RidgeLayout.OriginX)>map.LandMargin;
            int count = Mathf.Clamp(Mathf.CeilToInt(4*w*d/(rear ? 27 : lowland ? 35 : 48)),1,rear ? 6 : 4);
            var trunks = new (Vector2 point,float shade)[count];
            float bend = roll.Next(2)==0 ? 1 : -1;
            for (int i=0;i<trunks.Length;i++)
            {
                float along = 1.55f*((i+Range(.29f,.71f))/trunks.Length-.5f);
                float across = Range(.04f,.34f)*bend;
                bend = -bend;
                var point = w>d ? new Vector2(along*w,across*d) : new Vector2(across*w,along*d);
                var foot = Root(point,out float room);
                float spread = Range(.68f,.97f);
                float height = Mathf.Min(original*Range(.79f,1.17f),original*room/(spread*radius));
                trunks[i] = (point,Mathf.Max(.94f,.47f*height*spread*radius/original));
                Crown(wood,leaves,foot,form,height,roll.Next(360),spread);
            }

            // A jittered golden angle breaks up the old parallel corridors.
            // Round out the corners but leave a visible shoulder on all sides.
            // One flank carries a higher belt and the other opens to light.
            float turn = Range(0,2*Mathf.PI);
            var flank = new Vector2(Mathf.Cos(turn),Mathf.Sin(turn));
            int stems = Mathf.Clamp(Mathf.CeilToInt(w*d*(rear ? 1.55f : 1.18f)),12,rear ? 68 : 55);
            for (int i=0;i<stems;i++)
            {
                float angle = turn + 2.399963f*i + Range(-.18f,.18f);
                var ray = new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                float distance = Mathf.Sqrt((i+Range(.18f,.92f))/stems);
                float rim = Mathf.Max(Mathf.Abs(ray.x),Mathf.Abs(ray.y));
                var unit = ray*(distance/Mathf.Lerp(1,rim,.75f));
                var point = new Vector2(w*unit.x,d*unit.y);
                var foot = Root(point,out float room);
                float hollow = Moisture(foot);
                float facing = Vector2.Dot(unit,flank);
                bool shaded = false;
                foreach (var trunk in trunks)
                    if ((point-trunk.point).sqrMagnitude < trunk.shade*trunk.shade) { shaded = true; break; }
                if (!shaded)
                {
                    float high = Mathf.Lerp(9.7f,6.7f,Smooth(.30f,.70f,hollow));
                    float belt = Smooth(.26f,1.11f,distance-.31f*facing);
                    float height = Mathf.Lerp(high,2.1f,belt)*Range(.66f,1.21f);
                    float width = Mathf.Min(height*Range(.78f,1.31f),room/pineRadius);
                    var scale = new Vector3(width,Mathf.Min(height,width*1.45f),width*Range(.74f,1));
                    leaves.AddStand(pine,Matrix4x4.TRS(foot,Quaternion.Euler(0,roll.Next(360),0),scale));
                }

                // Low masses cross the trunk shadows. Cluster blossom along
                // the brighter edge, with staggered smaller shoots at its feet.
                bool flowers = !shaded && facing < .13f && hollow > .41f+.15f*ripe;
                int tuft = shaded || flowers || hollow > .53f ? 2 : 1;
                float span = Scatter(1.16f,1.91f);
                for (int j=0;j<tuft;j++)
                {
                    var q = point + new Vector2(Scatter(-.66f,.66f),Scatter(-.66f,.66f));
                    var offset = new Vector2(Mathf.Clamp(q.x,-w,w),Mathf.Clamp(q.y,-d,d));
                    var basePoint = Root(offset,out float space);
                    string key = j==0 && flowers ? "NurseryBloom" : "NurseryGreen";
                    float wide = Mathf.Min(j==0 ? span : span*.72f,space/PlantRadius(key,map.Scale));
                    var scale = new Vector3(wide,wide*Scatter(.54f,.97f),wide*Scatter(.72f,1));
                    leaves.AddStand(key,Matrix4x4.TRS(basePoint,Quaternion.Euler(0,brush.Next(360),0),scale));
                }
            }
            return (leaves,pine,pineRadius,flank,original);
        }

        private static float Maturity(byte crop) => Mathf.Abs(crop*(2f/255)-1);
    }
}
