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

        // Float centre/extent conversion can round either end inward on
        // kilometre-wide maps. Keep every original bound, including when
        // public cells or split batches recombine. A failed round trip
        // needs just the next representable non-negative half span.
        private static float Outward(float low,float centre,float high)
        {
            float half=Mathf.Max(centre-low,high-centre);
            if(centre-half<=low && centre+half>=high) return half;
            return System.BitConverter.Int32BitsToSingle(System.BitConverter.SingleToInt32Bits(half)+1);
        }

        private static Bounds Enclosing(Vector3 low,Vector3 high)
        {
            Vector3 centre=low+(high-low)*.5f;
            var half=new Vector3(Outward(low.x,centre.x,high.x),Outward(low.y,centre.y,high.y),
                Outward(low.z,centre.z,high.z));
            return new Bounds(centre,2*half);
        }

        private static void IncludePlant(ref Bounds target,Bounds added)
        {
            Vector3 a=target.min,b=target.max;
            var low=Vector3.Min(a,added.min);
            var high=Vector3.Max(b,added.max);
            if(!low.Equals(a) || !high.Equals(b)) target=Enclosing(low,high);
        }

        private readonly Dictionary<(string key,Material material,int sector,Mesh[]? strata), Stand> stands = new();
        // Levels flush in stand order. Keep the chosen site indices so a
        // change of lens never needs to copy or invert an unchanged pose.
        private readonly List<int[]> buffers = new();
        private int[]? middleShadowBuffer,lastShadowBuffer;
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
        // Viewer-only root mask, independent of the public survey and the
        // broad wind apron used for low vegetation. Reuse storage on changes.
        private List<RidgeSite>? occupiedSites, proposedSites;
        private readonly List<TreePlate> observedPlates=new();
        private HashSet<(int X,int Y)>? trimmed, pendingTrim;
        // Only surviving survey stems touching a disclosed structure. One
        // socket owns the same fit across wood, foliage, shadows and tiers.
        private Dictionary<(int X,int Y),Vector2>? wallFit;
        private RidgeMap? plantedSurvey;
        private List<(int Id,int West,int East,bool Open)>? occupiedDecks, proposedDecks;
        private int surveyY;
        private RidgeShroud.RootMask pendingRoots;
        private bool privateRoots;
        private List<ServiceLane>? services;
        internal float Loss { get; private set; }

        internal static RidgePlanting StandingGrove(Material foliage) =>
            new RidgePlanting(foliage,8,combinedCrowns:true);

        public RidgePlanting(Material foliage, int layer, bool shadows=true,bool combinedCrowns=false)
        {
            if((uint)layer>=32 || layer==SurveyLayer)
                throw new System.ArgumentOutOfRangeException(nameof(layer));
            canopy = foliage;
            this.shadows=shadows;
            this.combinedCrowns=combinedCrowns;
            this.layer = layer;
        }

        // Only the public Verges tile populated by BindDistrict owns this sheet.
        // Two metres per texel. RG = small green/sedge, BA = larger green/sedge.
        // A public capture clears and rebuilds the sheet from the original
        // sites. No private occupancy, root visibility or viewer LOD enters it.
        internal sealed class GroundCover
        {
            internal static readonly int Eye=Shader.PropertyToID("_GroundCoverEye");
            private static readonly int Map=Shader.PropertyToID("_GroundCoverMap");
            private const float Pitch=2f;
            private readonly Material stone;
            private readonly List<Object> owned;
            private readonly int width,height;
            private readonly Vector2 offset;
            private readonly float margin;
            private Texture2D? viewer,publicMap;
            private Unity.Collections.NativeArray<Color32> pixels;
            private float viewerPixels,probePixels;
            private bool survey,writing,active,prepared;
            private Vector4 priorViewer;
            internal bool UploadDue => prepared && writing;
            internal bool Dirty=true;
            internal bool Writing=>writing;
            internal bool Active=>active;
            internal int Green,Sedge;
            internal Bounds? Region;
            internal (int Green,int Sedge,int Width,int Height) Snapshot => (Green,Sedge,width,height);

            internal GroundCover(Material stone,List<Object> owned,float landMargin,Vector4 extent,float depth)
            {
                this.stone=stone;
                this.owned=owned;
                offset=new Vector2(extent.z,extent.w);
                margin=landMargin-Pitch;
                width=Mathf.CeilToInt(extent.x/Pitch);
                height=Mathf.CeilToInt(depth/Pitch);
            }

            internal bool SetLens(float focalPixels,int maxProbeFace)
            {
                // A cube corner is sqrt(3) times the axial distance.
                probePixels=.5f*Mathf.Sqrt(3)*maxProbeFace;
                bool changed=viewerPixels!=focalPixels;
                viewerPixels=focalPixels;
                return changed;
            }

            internal bool Palette(int kind,Mesh mesh)
            {
                if (!mesh.isReadable) return false;
                var colors=mesh.colors32;
                if (colors.Length==0) return false;
                Color sum=Color.clear;
                foreach (var color in colors) sum+=(Color)color;
                stone.SetVector(kind==0 ? "_GroundGreen" : "_GroundSedge",sum/colors.Length);
                return true;
            }

            internal void Begin(bool probe,bool observed)
            {
                prepared=false;
                survey=probe;
                active=(probe ? probePixels>0 : observed && viewerPixels>0) &&
                    width>0 && height>0 && width<=SystemInfo.maxTextureSize && height<=SystemInfo.maxTextureSize;
                writing=active && (probe || Dirty);
                Green=Sedge=0;
                stone.SetVector(Eye,Vector4.zero);
                if (!writing) return;
                if(!survey) Dirty=true;
                ref Texture2D? map=ref (survey ? ref publicMap : ref viewer);
                if (map==null)
                {
                    map=new Texture2D(width,height,TextureFormat.RGBA32,true,true);
                    owned.Add(map);
                    map.wrapMode=TextureWrapMode.Clamp;
                    map.filterMode=FilterMode.Trilinear;
                    stone.SetVector("_GroundCoverGrid",new Vector4(offset.x,offset.y,1/(width*Pitch),1/(height*Pitch)));
                }
                pixels=map.GetPixelData<Color32>(0);
                for(int i=0;i<pixels.Length;i++) pixels[i]=default;
            }

            internal static float Band(float extent) => extent>0 && extent<=1 ? 1 :
                extent>1 && extent<=2 ? 2 : 0;

            // The probe submission is shared. Keep the mesh if ANY origin
            // needs it. For direct and reflected views use one conservative
            // lens and reproduce the same two distances in the ground shader.
            internal bool Replace(int kind,Bounds silhouette,Matrix4x4 pose,float extent,
                Vector3 eye,System.ReadOnlySpan<Vector3> origins,bool distant)
            {
                if (!active || (!distant && (survey || !writing))) return false;
                float band=Band(extent);
                if (band==0 || Mathf.Abs(pose.m03)>margin) return false;
                float x=(pose.m03+offset.x)/Pitch-.5f,z=(pose.m23+offset.y)/Pitch-.5f;
                if (!(x>=0 && z>=0 && x<width-1 && z<height-1)) return false;
                Vector3 root=pose.GetColumn(3);
                float limit=band*(survey ? probePixels : viewerPixels);
                float limit2=limit*limit;
                if(survey)
                    foreach(var origin in origins)
                        if ((origin-root).sqrMagnitude<=limit2) return false;
                // Accumulate projected elliptical area. Do not let a tiny
                // or degenerate stamp stand in for a real geometry submission.
                float area=Mathf.PI*silhouette.extents.x*silhouette.extents.z*
                    Mathf.Abs(pose.m00*pose.m22-pose.m02*pose.m20)/(Pitch*Pitch);
                if (!(area>=4f/255)) return false;
                if(writing)
                {
                    int left=(int)x, bottom=(int)z, cell=bottom*width+left;
                    float u=x-left,v=z-bottom;
                    int channel=kind+(band==1 ? 0 : 2);
                    Stamp(cell,channel,area*(1-u)*(1-v));
                    Stamp(cell+1,channel,area*u*(1-v));
                    Stamp(cell+width,channel,area*(1-u)*v);
                    Stamp(cell+width+1,channel,area*u*v);
                }
                return distant && (survey || (eye-root).sqrMagnitude>limit2);
            }

            internal void Count(int kind,Vector3 root)
            {
                if(Region.HasValue && !Region.Value.Contains(root)) return;
                if(kind==0) Green++; else Sedge++;
            }

            private void Stamp(int cell,int channel,float amount)
            {
                Color32 c=pixels[cell];
                c[channel]=(byte)Mathf.RoundToInt(c[channel]+(255-c[channel])*Mathf.Clamp01(amount));
                pixels[cell]=c;
            }

            internal void Finish()
            {
                // Selection writes CPU pixels only. The entire pass (all
                // owners) must fit before this map may be uploaded or bound.
                pixels=default;
                prepared=true;
            }

            internal void Publish(bool probe,Vector3 eye)
            {
                if(probe!=survey || (!prepared && (probe || writing)))
                    throw new System.InvalidOperationException("Unprepared plant ground sheet.");
                prepared=false;
                if(!active) return;
                var map=survey ? publicMap : viewer;
                if(writing)
                {
                    map!.Apply(true,false);
                    writing=false;
                    if(!survey) Dirty=false;
                }
                if(survey)
                {
                    stone.SetTexture(Map,publicMap);
                    stone.SetVector(Eye,new Vector4(0,0,0,-1));
                }
                else if(!Dirty && viewer!=null)
                {
                    priorViewer=new Vector4(eye.x,eye.y,eye.z,viewerPixels);
                    stone.SetTexture(Map,viewer);
                    stone.SetVector(Eye,priorViewer);
                }
            }

            internal void EndSurvey()
            {
                if(!survey) return;
                // No public binding may survive an interrupted cube. Only
                // restore an already-published, still-authorized viewer sheet.
                prepared=writing=false;
                pixels=default;
                bool restore=!Dirty && viewer!=null && viewerPixels>0 && priorViewer.w>0;
                stone.SetTexture(Map,restore ? viewer : null);
                stone.SetVector(Eye,restore ? priorViewer : Vector4.zero);
            }

            internal void RevokeViewer()
            {
                Dirty=true;
                priorViewer=Vector4.zero;
                stone.SetVector(Eye,Vector4.zero);
                stone.SetTexture(Map,null);
            }

            internal void Retire()
            {
                prepared=writing=active=false;
                pixels=default;
                viewerPixels=probePixels=0;
                RevokeViewer();
                if(viewer!=null) { owned.Remove(viewer); Object.Destroy(viewer); viewer=null; }
                if(publicMap!=null) { owned.Remove(publicMap); Object.Destroy(publicMap); publicMap=null; }
            }
        }

        private GroundCover? cover;
        private void CountRegion(Bounds? region)
        {
            if(cover==null) return;
            if(cover.Region.HasValue || region.HasValue) reusable=false;
            cover.Region=region;
        }
        private bool observed;

        internal void AddVerges(ValleyMesh tile,Transform site,GroundCover? sheet)
        {
            cover=sheet;
            AddPlants(tile,site,null,sheet);
        }

        public void Add(ValleyMesh tile, Transform site, Material? surface = null) =>
            AddPlants(tile,site,surface,null);

        // Size the first tile and large additions exactly. For many small
        // appends, rejoin List's ordinary power-of-two growth. Doubling a
        // nearly full irregular tile could exceed the old peak on one root.
        private static int PlantCapacity(int count,int capacity,int incoming)
        {
            if(count<0 || capacity<count || incoming<=0 || incoming>int.MaxValue-count)
                throw new System.InvalidOperationException("Invalid planting reservation.");
            int required=count+incoming;
            if(required<=capacity) return capacity;
            return capacity<=required/2 ? required :
                System.Math.Max(required,Mathf.NextPowerOfTwo(required));
        }

        private void AddPlants(ValleyMesh tile,Transform site,Material? surface,GroundCover? sheet,Mesh[]? strata=null)
        {
            if (tile.Plants == null) return;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            pending|=Cause.Planted;
#endif
            reusable=false;
            var material = surface ?? canopy;
            material.enableInstancing = true;
            Matrix4x4 origin = site.localToWorldMatrix;
            // The tile is complete. Count each stand once before filling
            // its pose, site and per-LOD arrays. This temporary reference
            // per root replaces successive full copies of those arrays.
            // Keep append order across stands for brush and socket pairing.
            var targets=new Stand[tile.Plants.Count];
            var incoming=new Dictionary<Stand,int>();
            int row=0;
            foreach (var (name, matrix) in tile.Plants)
            {
                // Unity culls each instanced submission as a unit. Separate
                // the north/south groves on the two banks, and remote stands
                // beyond the quays from every local light's shadow volume.
                var anchor = origin.MultiplyPoint3x4(matrix.GetColumn(3));
                int reach = anchor.z < -100 ? 0 : anchor.z < 13 ? 1 : anchor.z < 100 ? 2 : 3;
                int sector = (anchor.x < 0 ? 4 : 0) + reach;
                // Separate this one tile from banks, lots and mutable plantings.
                int kind=sheet==null ? -1 : name=="NurseryGreen" ? 0 : name=="StrandSedge" ? 1 : -1;
                var key = (name,material,kind<0 ? sector : sector+8,strata);
                if (!stands.TryGetValue(key,out var stand))
                {
                    stands.Add(key,stand = new Stand(name,material,layer,buffers,
                        RidgeSceneClock.ScaleOf(site),shadows,combinedCrowns,strata));
                    stand.Shed=Shedding(name,stand.Trunk);
                    if(kind>=0) stand.BindSheet(sheet!,kind);
                }
                targets[row++]=stand;
                incoming.TryGetValue(stand,out int count);
                incoming[stand]=count+1;
            }
            foreach(var pair in incoming) pair.Key.Reserve(pair.Value);
            bool recheck=false;
            for(int i=0;i<targets.Length;i++)
            {
                var stand=targets[i];
                stand.Add(origin * tile.Plants[i].Item2,this);
                if(stand.Timber && plantedSurvey!=null)
                    foreach(var plate in observedPlates)
                        recheck|=stand.Brush(stand.Matrices.Count-1,plate,
                            plantedSurvey,trimmed!,this);
                planted++;
            }
            // A late leaf can be the first part to touch the wall. Retire
            // the matching wood too, irrespective of append order.
            if(recheck) ApplyGround(false,true,false);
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

        // Use the original wood poses, including after the last standing
        // draw was retired. Leaves, shrubs, roots and fallen timber never
        // supply a second socket. Only a whole reported grove can bypass
        // the per-socket test against the completed cut.
        internal void FormerStems(RidgeMap report,bool whole,Rect area,System.Action<Vector3,float> take)
        {
            if(!whole && report.CutPatches.IsEmpty) return;
            foreach(var stand in stands.Values) stand.FormerStems(report,whole,area,take,this);
        }

        internal bool OnFooting(Vector3 point)
        {
            if(InDrive(new Vector2(point.x,point.z))) return true;
            foreach(var plate in observedPlates)
                if(plate.WorkFace(point) || plate.Intersects(new Bounds(point,Vector3.one*.36f))) return true;
            return false;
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
            ResetCrownAudience();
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
        internal void Occupied(DuelView state,System.Span<float> cutting)
        {
            var map=state.Layout;
            // The receiver can gain or lose a disclosed working face without
            // moving a wall. Keep an unoccupied layer, never the live report.
            var ground=plantedSurvey is { } held && ValleyScene.SameSurvey(held,map)
                ? held : map.DepositGround();
            ObserveCuts(map);
            clear ??= new List<Rect>();
            proposed ??= new List<Rect>();
            var areas = proposed;
            areas.Clear();
            var next=proposedSites??=new List<RidgeSite>();
            next.Clear();
            void Reserve(RidgeSite site)
            {
                next.Add(site);
                int halfX=site.HalfX,halfY=site.HalfY;
                Vector3 p = RidgeField.World(site.X,site.Y,map.Station);
                // On the estuary the full tilted meadow crown, including
                // wind, fits in this apron. Clip it outside the observed
                // footing so wide fronds do not enter a new building.
                // The HQ rectangle only finds candidates. Resolve each
                // herb against its oriented work faces below.
                float margin=site.Kind==Hull.Base
                    ? Mathf.Max(RidgeFootingCuts.ApronReach(site),new RidgeFootingCuts.Receiver(ground,site).Margin)
                    : ValleyTerrain.GroveApron*.001f;
                float dx = halfX * .001f + margin, dz = halfY * .001f + margin;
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
                Reserve(RidgeSiting.Site(map,u.Id,u.Seat,u.Kind,u.X,u.Y,u.Heading));
            }
            for (int seat=0; map.FreePlacement && seat<state.SeatCount; seat++)
            {
                var report = state.WorksFor(seat);
                if (report.Phase == SitePhase.None) continue;
                var side = state.FactionOf(seat);
                Reserve(report.Footprint(seat,side));
                if (side != Side.Custodians || report.Independent) continue;
                if(report.TryService(seat,map,out var service)) Reserve(service);
            }
            if(!observed && cover!=null) { observed=true; reusable=false; cover.Dirty=true; }
            // Two opposite rotations can share the same enclosing rectangle.
            // Compare the actual plates before reusing the visibility mask.
            occupiedSites??=new List<RidgeSite>();
            // Two empty districts can still have different crossings
            // at the same latitude. A seat change on one survey can reuse
            // its known trims, a different survey must recalculate them.
            bool sameSites=surveyY==map.MainY && occupiedSites.Count==next.Count && clear.Count==areas.Count &&
                ReferenceEquals(plantedSurvey,ground);
            for(int i=0;sameSites && i<next.Count;i++) sameSites=occupiedSites[i].SameOccupancy(next[i]);
            var decks=proposedDecks??=new List<(int Id,int West,int East,bool Open)>();
            decks.Clear();
            for(int i=0;i<map.SpanCount;i++)
                if(RidgeMap.ReportedTimberDeck(state,i) is RidgeMap bridge)
                    decks.Add((i,bridge.SpanNearY(i),bridge.SpanFarY(i),bridge.Open(i)));
            occupiedDecks??=new List<(int,int,int,bool)>();
            bool sameDecks=occupiedDecks.Count==decks.Count;
            for(int i=0;sameDecks && i<decks.Count;i++) sameDecks=occupiedDecks[i]==decks[i];
            if(sameSites && sameDecks) return;
            var roots=pendingTrim??=new HashSet<(int,int)>();
            roots.Clear();
            wallFit?.Clear();
            observedPlates.Clear();
            plantedSurvey=ground;
            foreach(var site in next)
            {
                map.TrimRoots(site,roots);
                var plate=new TreePlate(ground,site);
                observedPlates.Add(plate);
                foreach(var stand in stands.Values)
                    if(stand.Timber) stand.Brush(plate,ground,roots,this);
            }
            map.TrimSpurRoots(roots);
            foreach(var deck in decks) RidgeMap.ReportedTimberDeck(state,deck.Id)!.TrimDeckRoots(deck.Id,roots);
            bool changed=trimmed==null ? roots.Count>0 : !trimmed.SetEquals(roots);
            surveyY=map.MainY;
            (trimmed,pendingTrim)=(roots,trimmed);
            (occupiedSites,proposedSites)=(next,occupiedSites);
            (occupiedDecks,proposedDecks)=(decks,occupiedDecks);
            (clear,proposed) = (areas,clear);
            // A bridge change alone never warrants scanning all meadow plants.
            if(!sameSites || changed) ApplyGround(false,changed,!sameSites);
        }

        // Forget observed footings before a new observer uses these stands.
        internal void ClearOccupied()
        {
            ObserveCuts(null);
            SetCrownAudience(-1,false);
            if(observed) { observed=false; reusable=false; cover?.RevokeViewer(); }
            proposed?.Clear();
            plantedSurvey=null;
            wallFit?.Clear();
            occupiedSites?.Clear();
            observedPlates.Clear();
            proposedSites?.Clear();
            pendingTrim?.Clear();
            occupiedDecks?.Clear();
            proposedDecks?.Clear();
            if(clear==null) return;
            bool restore=PrivateGround || clearTrees!=null;
            bool restoreStems=trimmed is { Count:>0 };
            trimmed?.Clear();
            services?.Clear();
            clear.Clear();
            if(restore || restoreStems) ApplyGround(clearTrees!=null,restoreStems,restore);
            clearTrees=null;
        }

        // Hold the observed service arc with the strand's occupancy, never
        // with the public map. Cache closed runs too: testing the shoulders
        // belongs to a change of dock geometry or disclosed obstacles.
        internal readonly struct ServiceLane
        {
            private readonly RidgeMap ground;
            private readonly int x,y,heading;
            private readonly Vector2 sill,right;
            private readonly float reach,bend;

            internal ServiceLane(RidgeMap map,ShoreSite site)
            {
                ground=map.DepositGround();
                x=site.X; y=site.Y; heading=site.Heading;
                var p=site.At(-site.Pier.DryLength);
                var origin=RidgeField.World(p.X,p.Y,map.Station);
                sill=new Vector2(origin.x,origin.z);
                right=new Vector2((float)site.Across(x+1,y),(float)site.Across(x,y-1));
                RidgeFootingCuts.TryService(ground,site,out reach,out bend);
            }

            internal bool Matches(RidgeMap map,ShoreSite site) =>
                x==site.X && y==site.Y && heading==site.Heading && ValleyScene.SameSurvey(ground,map);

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
            if (services!=null)
                foreach (var lane in services)
                    if (lane.Contains(foot,margin)) return true;
            return false;
        }

        private static bool Understory(string key) =>
            key is "NurseryGreen" or "NurseryBloom" or "StrandSedge" or "FieldBarley" or "BeachcombOre" or "CommonReed";

        // Sample only local, decorative plants on a reported HQ. Keep the
        // physical plate and wind margin clear. Feather small crowns through
        // patchy grass on the flanks and open the actual delivery faces.
        // The coherent threshold depends on the planted root, never time,
        // unobserved work, an order destination or a possible starting site.
        private static bool WorkedBed(in RidgeSite site,in TreePlate plate,
                                      Vector2 foot,int mainY,float reach,bool herb,out bool testCrown)
        {
            var p=site.ToLocal(RidgeLayout.OriginX+foot.x*1000,mainY-foot.y*1000);
            float x=Mathf.Abs((float)p.X),y=Mathf.Abs((float)p.Y);
            float dx=Mathf.Max(0,x-site.LocalHalfX),dy=Mathf.Max(0,y-site.LocalHalfY);
            float mm=Mathf.Sqrt(dx*dx+dy*dy);
            // The maximum meadow envelope is a broad-phase bound only.
            // A small plant or stone can remain by the footing if every
            // wind-padded tier actually clears the rotated wall.
            testCrown=mm<=ValleyTerrain.GroveApron;
            if(mm<1) return true;
            if(!herb || mm>=reach*1000) return false;
            var bay=plate.Bay;
            // Outside the wind margin only clear low stems on an actual
            // work face. Keep patches reaching up to each of the corners.
            float side=(x-site.LocalHalfX)*.001f, end=(y-site.LocalHalfY)*.001f;
            bool loaded=p.Y*bay.Side>0;
            float run=loaded ? bay.Run : 2*bay.Offset;
            float next=Mathf.Max(loaded ? bay.Verge((float)p.X*.001f,end) : x*.001f-bay.Half,end-run);
            float wing=Mathf.Max(y*.001f-bay.Pitch,side-2*bay.Offset);
            float gap=Mathf.Min(Mathf.Max(next,-end),Mathf.Max(wing,-side));
            float patch=Mathf.PerlinNoise(.39f*foot.x+.15f*foot.y,.39f*foot.y-.15f*foot.x);
            // Only the worn centres of the paired corner turns displace
            // rooted herbs. Leave the shoulders and every loose stone.
            float turn=mm*.001f-bay.Offset*1.50f;
            bool returning=loaded && x*.001f>bay.Half && y*.001f>bay.Pitch &&
                Mathf.Abs(turn)<.19f+.38f*patch;
            return returning || gap<bay.Offset*(.24f+.73f*patch) ||
                plate.MusterGap(side,y*.001f)<bay.Offset*(.32f*patch-.11f);
        }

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

        // Borrow the sheet for one viewer preparation. A public cube can
        // intervene before the viewer, but never reads or consumes the mask.
        // Only a currently reported woodlot has an aperture for its own
        // plants. No unit, cut or neighbouring contact reveals another root.
        internal void RootSurvey(RidgeShroud.Ground ground,int feature=-1)
        {
            pendingRoots=feature>=0 && ground.View is DuelView view && RidgeShroud.ReportedWoodlot(view,feature)
                ? default : ground.Roots;
            SetCrownAudience(ground.View?.Seat ?? -1,pendingRoots.Active);
            if (privateRoots==pendingRoots.Active && (!privateRoots || !ground.Changed)) return;
            privateRoots=pendingRoots.Active;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            pending|=Cause.Ground;
#endif
            reusable=false;
        }

        internal void ForgetRoots()
        {
            pendingRoots=default;
            crownClip=null;
        }

        private static (int X,int Y) Socket(in Matrix4x4 pose,int mainY) =>
            (RidgeLayout.OriginX+Mathf.RoundToInt(pose.m03*1000),mainY-Mathf.RoundToInt(pose.m23*1000));

        // The report owns the extent of a cut. A tree's wood, leaves and
        // all their tiers follow its surveyed root. Neighbouring crowns
        // can still reach across a narrow trail. Keep the catalogue intact
        // for a new observer, the public survey and a seek before the cut.
        private RidgeMap? observedCuts;
        internal int StemRevision { get; private set; }

        internal void ObserveCuts(RidgeMap? report)
        {
            if(report!=null && report.CutPatches.IsEmpty) report=null;
            var old=observedCuts;
            observedCuts=report;
            if(old==null ? report==null : report!=null && old.MainY==report.MainY && old.SameCuts(report)) return;
            var area=CutExtent.Changes(old,report);
            if(!area.Valid) return;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            pending|=Cause.Ground;
#endif
            reusable=false;
            foreach(var stand in stands.Values) stand.ObserveCuts(area,this);
        }

        private struct CutExtent
        {
            private int left,right,near,far;
            internal bool Valid { get; private set; }

            // Work in the field's local millimetres so a change of station
            // or viewer can restore all old sockets before clipping new ones.
            private void Add(RidgeMap? map,int first,int skip)
            {
                if(map==null) return;
                var strips=map.CutPatches;
                for(int i=first;i<strips.Length-skip;i++)
                {
                    var p=strips[i];
                    int x0=p.L-RidgeLayout.OriginX,x1=p.R-RidgeLayout.OriginX;
                    int z0=map.MainY-p.B,z1=map.MainY-p.T;
                    left=Valid ? Mathf.Min(left,x0) : x0;
                    right=Valid ? Mathf.Max(right,x1) : x1;
                    near=Valid ? Mathf.Min(near,z0) : z0;
                    far=Valid ? Mathf.Max(far,z1) : z1;
                    Valid=true;
                }
            }

            internal static CutExtent Changes(RidgeMap? before,RidgeMap? after)
            {
                int first=0,skip=0;
                if(before!=null && after!=null && before.MainY==after.MainY)
                {
                    var a=before.CutPatches;
                    var b=after.CutPatches;
                    int n=Mathf.Min(a.Length,b.Length);
                    while(first<n && a[first]==b[first]) first++;
                    while(first+skip<n && a[a.Length-1-skip]==b[b.Length-1-skip]) skip++;
                }
                CutExtent changed=default;
                changed.Add(before,first,skip);
                changed.Add(after,first,skip);
                return changed;
            }

            internal bool Meets(Vector3 min,Vector3 max) =>
                min.x*1000<=right+1 && max.x*1000>=left-1 &&
                min.z*1000<=far+1 && max.z*1000>=near-1;
        }

        private bool Trimmed(Matrix4x4 pose) => trimmed is { Count:>0 } &&
            trimmed.Contains(Socket(pose,surveyY));

        // A real occupied wall can meet a decorative tree above its roots.
        // Use the height of the building and its supporting plinth. The
        // enclosing box rejects remote planting blocks, never the work apron.
        internal readonly struct TreePlate
        {
            private readonly RidgeSite site;
            private readonly Vector3 min,max;
            private readonly int mainY;
            internal readonly RidgeFootingCuts.Receiver Bay;
            private readonly float rank,halfLine,passing;

            internal TreePlate(RidgeMap map,in RidgeSite site)
            {
                this.site=site;
                mainY=map.MainY;
                Bay=new RidgeFootingCuts.Receiver(map,site);
                rank=halfLine=passing=0;
                // The operating stockpile occupies the end of a matched
                // transfer. Only non-solid nurse roots within this short
                // strip may be displaced outside the physical foundation.
                float floor=map.Grade(site.X,site.Y)*.001f;
                min=new Vector3((site.X-site.HalfX-RidgeLayout.OriginX)*.001f,
                    floor-RidgeSite.MaxRetainingDepth*.001f,(mainY-site.Y-site.HalfY)*.001f);
                max=new Vector3((site.X+site.HalfX-RidgeLayout.OriginX)*.001f,
                    floor+RidgeIndustry.PadHeight+site.Scale.Site(site.Kind).HeightM,
                    (mainY-site.Y+site.HalfY)*.001f);
                if(site.Kind==Hull.Base)
                {
                    // A turned headquarters has the same first assembly
                    // line on either flank. Sample the actual local sockets
                    // once per reported structure. No occupant, order or
                    // choice of starting berth enters the planting.
                    var side=site.Muster(0);
                    var next=site.Muster(4);
                    rank=(float)site.Distance(side.X,side.Y)*.001f;
                    halfLine=Mathf.Abs((float)site.ToLocal(next.X,next.Y).Y)*.001f;
                    passing=Mathf.Max(site.Scale.Wall(Hull.Lead),site.Scale.Wall(Hull.Patrol))*.001f+WindMargin;
                    float reach=Mathf.Max(Bay.Margin,Mathf.Max(3*Bay.Offset,RidgeFootingCuts.ApronReach(site)));
                    var apron=new Vector3(reach,0,reach);
                    min-=apron;
                    max+=apron;
                }
            }

            // Rounded side bays preserve the scrub between the outer
            // parties and the wall. Coordinates are local metres measured
            // from the side face and the centre of the assembly line.
            internal float MusterGap(float side,float along)
            {
                float u=side-rank,v=Mathf.Max(0,along-halfLine);
                return Mathf.Sqrt(u*u+v*v)-passing;
            }

            // Fit overhanging arms back toward the root. A solid stem stays
            // on its real socket with the same height, wood/leaf pairing and
            // public silhouette. Only the current observer gets this fit.
            internal Vector2 MusterFit(Vector3 root,Bounds envelope)
            {
                if(site.Kind!=Hull.Base || !Near(root,root)) return Vector2.one;
                var p=site.ToLocal(RidgeLayout.OriginX+root.x*1000d,mainY-root.z*1000d);
                float side=.001f*(Mathf.Abs((float)p.X)-site.LocalHalfX);
                // The inner two thirds belong to the wall adjustment.
                // A long branch reaching only the wall keeps its full
                // transverse span, even when a shorter LOD misses it.
                if(side<rank*(2f/3f)) return Vector2.one;
                float gap=MusterGap(side,.001f*Mathf.Abs((float)p.Y));
                var lo=root-envelope.min;
                var hi=envelope.max-root;
                float spread=Mathf.Max(Mathf.Max(lo.x,hi.x),Mathf.Max(lo.z,hi.z));
                if(gap>=spread || spread<=WindMargin) return Vector2.one;
                return Vector2.one*Mathf.Clamp((gap-WindMargin)/(spread-WindMargin),.63f,1);
            }

            internal bool WorkFace(Vector3 root)
            {
                if (site.Kind!=Hull.Base || !Near(root,root)) return false;
                var p=site.ToLocal(RidgeLayout.OriginX+root.x*1000d,mainY-root.z*1000d);
                float x=.001f*Mathf.Abs((float)p.X),y=.001f*Mathf.Abs((float)p.Y);
                float dx=x-.001f*site.LocalHalfX,dy=y-.001f*site.LocalHalfY;
                bool loaded=p.Y*Bay.Side>0;
                float extent=loaded ? Bay.StockEnd : 2*Bay.Offset;
                float verge=loaded ? Bay.Verge((float)p.X*.001f,dy) : x-Bay.Half;
                // Protect the actual return from the outermost pickup.
                // The stem test in Brush still owns every solid socket.
                float turn=new Vector2(Mathf.Max(0,dx),Mathf.Max(0,dy)).magnitude;
                bool corner=loaded && x>Bay.Half && y>Bay.Pitch &&
                    Mathf.Abs(turn-1.50f*Bay.Offset)<.52f*Bay.Offset;
                return corner || MusterGap(dx,y)<.42f*halfLine ||
                       dy>=0 && dy<=extent && verge<=Bay.Offset ||
                       dx>=0 && dx<=3*Bay.Offset && y<=Bay.Pitch+Bay.Offset;
            }

            internal bool Near(Vector3 low,Vector3 high) =>
                low.x<max.x && high.x>min.x && low.z<max.z && high.z>min.z && low.y<max.y && high.y>min.y;

            internal bool Intersects(Bounds envelope)
            {
                var low=envelope.min;
                var high=envelope.max;
                return Near(low,high) && site.OverlapsBox(
                    RidgeLayout.OriginX+Mathf.FloorToInt(low.x*1000),mainY-Mathf.CeilToInt(high.z*1000),
                    RidgeLayout.OriginX+Mathf.CeilToInt(high.x*1000),mainY-Mathf.FloorToInt(low.z*1000));
            }

            // Project the wind-padded crown towards the closest point of
            // the actual rotated wall. A face only takes the span normal
            // to it. At a corner retain the shorter projected arm first.
            // Never move a root, lower the crown or displace a neighbour.
            internal Vector2 Fit(Vector3 root,Bounds envelope)
            {
                var local=site.ToLocal(RidgeLayout.OriginX+root.x*1000d,mainY-root.z*1000d);
                double a=local.X-System.Math.Clamp(local.X,-site.LocalHalfX,site.LocalHalfX);
                double b=local.Y-System.Math.Clamp(local.Y,-site.LocalHalfY,site.LocalHalfY);
                var direction=site.ToLocal(site.X+1,site.Y);
                var n=new Vector2((float)(direction.X*a+direction.Y*b),
                    (float)(direction.Y*a-direction.X*b));
                float distance=.001f*n.magnitude;
                if(distance<=0) return Vector2.one; // Cleared by TrimRoots.
                n.Normalize();
                var low=envelope.min;
                var high=envelope.max;
                float x=Mathf.Abs(n.x)*Mathf.Max(0,(n.x<0 ? high.x-root.x : root.x-low.x)-WindMargin);
                float z=Mathf.Abs(n.y)*Mathf.Max(0,(n.y<0 ? high.z-root.z : root.z-low.z)-WindMargin);
                // Intersects rounds both survey axes outward. Reserve one
                // millimetre per axis even at a diagonal wall. Keep a
                // woody core if the bole itself is within wind travel.
                float room=Mathf.Max(.0005f*RidgeMap.MinFlare,
                    distance-.002f-WindMargin*(Mathf.Abs(n.x)+Mathf.Abs(n.y)));
                if(x+z<=room) return Vector2.one;
                float across=x<z ? Mathf.Min(x,.5f*room) : room-Mathf.Min(z,.5f*room);
                return new Vector2(x>0 ? Mathf.Min(1,across/x) : 1,
                    z>0 ? Mathf.Min(1,(room-across)/z) : 1);
            }
        }

        private void ApplyGround(bool all,bool roots=false,bool low=true)
        {
            // A newly observed plate can cover a previously felled site.
            StemRevision=unchecked(StemRevision+1);
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            pending|=Cause.Ground;
#endif
            reusable=false;
            foreach (var entry in stands)
                if (all || low && Understory(entry.Key.key))
                    entry.Value.Occupied(clear!,this);
                else if (roots && entry.Value.Timber)
                    entry.Value.Occupied(null,this);
        }

        private sealed class Views
        {
            internal readonly Plane[] Direct = new Plane[6], Mirror = new Plane[6];
            internal ShadowEnvelope? Shadows;
            internal ReceiverTerrain? Terrain;
            internal CrownProjection Crown;

            internal void Set(Plane[] direct,Plane[] mirror)
            {
                Shadows=null;
                Terrain=null;
                Crown=default;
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
                return Same(Direct,other.Direct) && Same(Mirror,other.Mirror) && Crown.Matches(other.Crown);
            }
        }

        private static (Vector3 eye,float scale) ReadLens(Camera lens,float bias,Views planes)
        {
            GeometryUtility.CalculateFrustumPlanes(lens,planes.Direct);
            RiverMirror.PlantFrustum(lens,planes.Mirror);
            (planes.Shadows??=new ShadowEnvelope()).Capture(lens);
            planes.Crown=CrownProjection.Read(lens);
            // Direct quality and cast eligibility use the original lens.
            // Mirror-only noncasters can use the bound reflection target.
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

        private bool PrivateGround => privateRoots || observedCuts!=null || clear is { Count:>0 } || clearTrees is { Count:>0 } ||
            services is { Count:>0 };

#if UNITY_EDITOR
        internal System.Action<RenderParams,Mesh,Matrix4x4[],int,int>? InspectSubmission;
#endif
        private void DrawPrepared(bool survey=false)
        {
            var poses=DirectPoses();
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
            RidgePlantSubmission.Submitted(survey ? 0 : used,survey ? used : 0);
#endif
        }

        private int probeFacePixels;
        private float viewerFootprint;

        // Bound screen span for a box anywhere in either perspective cone.
        // The row derivative grows by sec^2 toward the corners. Use both
        // actual target sizes, including a mirror resized independently.
        internal static float ViewerFootprint(Camera lens,Camera mirror)
        {
            if(!lens || !mirror || !mirror.targetTexture) return 0;
            var target=mirror.targetTexture;
            return ViewerFootprint(lens,lens.pixelWidth,lens.pixelHeight,target.width,target.height);
        }

        // Binding a target to a disabled camera can still allocate it. The
        // Null inspection uses the offscreen descriptors without binding them.
        internal static float ViewerFootprint(Camera lens,int width,int height,int reflectedWidth,int reflectedHeight)
        {
            if(!lens || lens.orthographic || width<=0 || height<=0 || reflectedWidth<=0 || reflectedHeight<=0 ||
                lens.transform.position.y<ValleyFall.Water) return 0;
            var p=lens.projectionMatrix;
            if (p.m30!=0 || p.m31!=0 || p.m32!=-1 || p.m33!=0 || p.m01!=0 || p.m10!=0 ||
                p.m02!=0 || p.m12!=0 || p.m00<=0 || p.m11<=0 || !(lens.aspect>0)) return 0;
            static float Corner(float tx,float ty,int w,int h) =>
                Mathf.Max(w/tx,h/ty)*.5f*(1+tx*tx+ty*ty);
            float direct=Corner(1/p.m00,1/p.m11,width,height);
            float ty=Mathf.Tan(.5f*Mathf.Deg2Rad*RiverMirror.WideFieldOfView(lens.fieldOfView));
            float reflected=Corner(ty*lens.aspect,ty,reflectedWidth,reflectedHeight);
            // ReadLens already applies the owner's requested LOD bias when
            // choosing an authored level. The final-tier handoff is measured
            // in physical target pixels, shared with the ground material.
            float limit=Mathf.Max(direct,reflected);
            return float.IsFinite(limit) && limit>0 ? limit : 0;
        }

        private void SetFootprint(float pixels,int face)
        {
            if(cover!=null && cover.SetLens(pixels,face)) reusable=false;
            if (viewerFootprint!=pixels) reusable=false;
            viewerFootprint=pixels;
            probeFacePixels=face;
        }

        internal static bool FitsViewer(Bounds area,Vector3 eye,float pixels,float span)
        {
            if(!(pixels>0) || !(span>0) || !float.IsFinite(pixels)) return false;
            float radius=area.extents.magnitude;
            float limit=radius*(1+2*pixels/span);
            if(!(limit>0) || !float.IsFinite(limit)) return false;
            return (eye-area.center).sqrMagnitude>limit*limit &&
                (eye-Reflected(area).center).sqrMagnitude>limit*limit;
        }
        private int[]? proxyBuffer;

        // The capture owner supplies the largest actual cube face. No supplied
        // resolution means no substitution. Viewer preparation never reads it.
        private const float MaxSpanPixels=4;
        internal static bool FitsSurvey(Bounds area,System.ReadOnlySpan<Vector3> origins,
            int maxProbeFacePixels,float pixels=MaxSpanPixels)
        {
            if(maxProbeFacePixels<=0 || origins.IsEmpty || !(pixels>0 && float.IsFinite(pixels))) return false;
            // Keep near silhouettes in full detail on the public reflection.
            // For two points on the same 90-degree face, |x/z| <= 1. Their
            // horizontal span is at most facePixels * (extentX + extentZ) /
            // nearestDepth. Use the largest axis pair for all faces and axes.
            var e=area.extents;
            float pair=Mathf.Max(e.x+e.y,Mathf.Max(e.y+e.z,e.z+e.x));
            float limit=pair*(maxProbeFacePixels/pixels);
            if(!(limit>0) || !float.IsFinite(limit)) return false;
            foreach(var origin in origins)
            {
                var delta=area.center-origin;
                // Each visible point's face depth is its largest absolute
                // component. Lower bound that depth across the padded box.
                float depth=Mathf.Max(Mathf.Abs(delta.x)-e.x,
                    Mathf.Max(Mathf.Abs(delta.y)-e.y,Mathf.Abs(delta.z)-e.z));
                if(!(depth>limit) || !float.IsFinite(depth)) return false;
            }
            return true;
        }

        // Reuse the exact ordered selection. Submit every batch every
        // frame so lights, wind, material updates and all cameras stay live.
        private bool Prepare(Vector3 eye,float scale,Views frustum,float foliage,
                             System.ReadOnlySpan<Vector3> origins=default,int middlePixels=0,SurveyCrowns? joins=null)
        {
            bool survey=!origins.IsEmpty;
            var clip=survey ? null : crownClip;
            RidgeShroud.RootMask roots=default;
            if(!survey)
            {
                roots=pendingRoots;
                ForgetRoots();
                if(privateRoots && !roots.Active)
                    throw new System.InvalidOperationException("Missing plant survey for this viewer.");
            }
            if(survey)
            {
                surveyOrigin=eye;
                // Discard partial rows left by an interrupted preflight.
                if(surveyCells!=null) foreach(var bins in surveyCells.Values) bins.Reset();
            }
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
            // The light and shadow receivers can move under a fixed lens.
            // Never reuse a selection across a changing or withdrawn proof.
            bool dynamicShadows=frustum.Shadows?.Active==true || frustum.Terrain!=null || clip!=null;
            if (!survey && !dynamicShadows && reusable && cover?.Writing!=true &&
                lastEye.Equals(eye) && lastScale==scale && lastFoliage==foliage &&
                previous.Matches(frustum))
            {
                return true;
            }
            reusable=false;
            batches.Clear();
            used=0;
            if (selected.Length<planted) selected=new int[planted];
            directReady=false;
            PairedCrowns=SprayCrowns=0;
            cover?.Begin(survey,observed);
            int first=0;
            foreach (Stand group in stands.Values)
            {
                group.First=first;
                // Only the isolated public cube has no player frustum. On the
                // very first viewer frame both live lenses are already known.
                group.Prepare(this,eye,scale,survey ? null : frustum,foliage,origins,roots,clip,middlePixels,joins);
                first+=group.Matrices.Count;
            }
            cover?.Finish();
            // A public cube cannot seed a viewer selection or consume its
            // first-frame policy. The original occupancy bits remain intact.
            if (survey) return false;
            if (captured)
            {
                lastEye=eye;
                lastScale=scale;
                lastFoliage=foliage;
                previous.Set(frustum.Direct,frustum.Mirror);
                previous.Crown=frustum.Crown;
                reusable=!dynamicShadows;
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

        // Group opaque public rows by direction from this probe. A bin
        // orders the rows only. Every draw keeps the full union of its real
        // bounds and is charged to ALL intersecting faces, including seams.
        // One payload per direction per shared LOD buffer. Flush at every
        // stand boundary so unrelated meshes never share a batch.
        // The probes have the same field of view but different pixel densities.
        // Keep the native fine-detail pixel budget of the largest public face.
        // Resolve the registered mount independently of ground-cover/proxy
        // activation. Unknown or shared origins keep the full authored tier.
        private static int SurveyEdge(System.ReadOnlySpan<Vector3> origins)
        {
            if(origins.Length!=1) return 0;
            for(int i=0;i<RidgeField.PublicProbeCount;i++)
            {
                var probe=RidgeField.PublicProbe(i);
                if(probe.Origin.Equals(origins[0])) return probe.Edge;
            }
            return 0;
        }

        // Both parts of a broadleaf use the shared LODGroup pivot and diameter.
        // Choose one tier for the whole cube. A seam must not select one trunk
        // twice or detach its leaf shadow. Retain the nearer half of the group
        // plus wind when projecting onto the dominant axis of a 90 degree face.
        private static bool SurveyMiddle(Vector3 offset,float extent,float fine,float transition,int edge)
        {
            int reference=RidgeField.PublicProbe(0).Edge;
            if(edge<=0 || edge>=reference || !(extent>0 && fine>0 && transition>0)) return false;
            float depth=Mathf.Max(Mathf.Abs(offset.x),Mathf.Max(Mathf.Abs(offset.y),Mathf.Abs(offset.z)));
            double near=depth-.5*extent-WindMargin;
            double projected=(double)fine*edge;
            return near>0 && double.IsFinite(near) && projected*projected<transition*near*near*reference*reference;
        }

        // Rank admitted caster rows in an overfull public cube. The
        // dominant axis gives the closest face depth including seams. Use
        // the kit pivot shared by trunk and leaves. Keep near intersections.
        private static int SurveySpan(Vector3 offset,float extent,float fine,int edge)
        {
            float depth=Mathf.Max(Mathf.Abs(offset.x),Mathf.Max(Mathf.Abs(offset.y),Mathf.Abs(offset.z)));
            double near=depth-.5*extent-WindMargin;
            if(!(near>0 && fine>0 && edge>0) || !double.IsFinite(near) ||
               !float.IsFinite(fine)) return int.MaxValue;
            // A crown may span more than one face. Rank projected widths
            // continuously by w / (w + edge), including seam crossings.
            // Intersections with the probe itself stay at full detail.
            return (int)System.Math.Ceiling(edge*(double)fine/(fine+2*near));
        }

        // Spend a second level of detail only after the first changes
        // on all the silhouettes narrower than a full face. Preserve the
        // projected order within this band and never admit intersections.
        private static int SurveyReserveBin(int span,int edge) =>
            span>0 && span<=edge ? edge-(edge-span)/2 : int.MaxValue;

        // Scoped to one preflight. A split public tree may span material
        // batches. Key by its actual owner, species and exact planting socket,
        // not by a coincident order within those two lists.
        private sealed class SurveyCrowns
        {
            private const byte Wood=1,Leaf=2,Both=Wood|Leaf,Conflict=4;
            private struct Pair
            {
                internal Matrix4x4 Pose;
                internal byte Parts,Used;
                internal int Rank;
                internal long Saved;
                internal void Offer(in Matrix4x4 pose,byte part,int rank,long saved)
                {
                    if(Parts==0) Pose=pose;
                    if((Parts&part)!=0 || !Pose.Equals(pose) || rank<=0 || saved<=0)
                        Parts|=Conflict;
                    Parts|=part;
                    Rank=System.Math.Max(Rank,rank);
                    Saved=checked(Saved+saved);
                }
                internal bool Eligible(int through) => Parts==Both && Rank<=through;
                internal void Consume(in Matrix4x4 pose,byte part)
                {
                    if(!Pose.Equals(pose) || (Used&part)!=0)
                        throw new System.InvalidOperationException("Public tree changed before submission.");
                    Used|=part;
                }
            }
            private readonly Dictionary<(RidgePlanting,int,Vector3),Pair> candidates=new();
            internal void Offer(RidgePlanting field,int species,in Matrix4x4 pose,bool trunk,int rank,long saved)
            {
                var key=(field,species,(Vector3)pose.GetColumn(3));
                // All eligible leaves precede wood. A detached or unpaired
                // trunk must stay intact and cannot grow the scratch table.
                if(!candidates.TryGetValue(key,out var pair) && trunk) return;
                pair.Offer(pose,trunk ? Wood : Leaf,rank,saved);
                candidates[key]=pair;
            }
            internal void Savings(System.Span<long> bins)
            {
                foreach(var pair in candidates.Values)
                    if(pair.Eligible(bins.Length-1)) bins[pair.Rank]=checked(bins[pair.Rank]+pair.Saved);
            }
            internal bool Take(RidgePlanting field,int species,in Matrix4x4 pose,bool trunk,int through)
            {
                var key=(field,species,(Vector3)pose.GetColumn(3));
                if(!candidates.TryGetValue(key,out var pair) || !pair.Eligible(through)) return false;
                pair.Consume(pose,trunk ? Wood : Leaf);
                candidates[key]=pair;
                return true;
            }
            internal void Verify(int through)
            {
                foreach(var pair in candidates.Values)
                    if(pair.Eligible(through) && pair.Used!=Both)
                        throw new System.InvalidOperationException("Incomplete public tree before submission.");
            }
#if UNITY_EDITOR
            internal static void Check()
            {
                var pose=Matrix4x4.identity;
                var pair=new Pair();
                pair.Offer(pose,Wood,8,6);
                var wrong=pair;
                wrong.Offer(Matrix4x4.Scale(Vector3.one*2),Leaf,8,9);
                if(wrong.Eligible(8) || pair.Eligible(8))
                    throw new System.InvalidOperationException("Combined a mismatched or incomplete tree.");
                pair.Offer(pose,Leaf,9,9);
                wrong=pair;
                wrong.Offer(pose,Wood,8,6);
                if(wrong.Eligible(9) || pair.Eligible(8) || !pair.Eligible(9) || pair.Saved!=15)
                    throw new System.InvalidOperationException("Public tree rank or geometry drift.");
                pair.Consume(pose,Leaf);
                pair.Consume(pose,Wood);
                if(pair.Used!=Both) throw new System.InvalidOperationException("Lost a tree component.");
                try { pair.Consume(pose,Wood); }
                catch(System.InvalidOperationException) { return; }
                throw new System.InvalidOperationException("Public tree consumed twice.");
            }
#endif
        }

        private Vector3 surveyOrigin;
        private Dictionary<int[],SurveyCells>? surveyCells;
        private sealed class SurveyCells
        {
            private readonly int[] rows=new int[6*Capacity];
            private readonly int[] counts=new int[6];
            private readonly Bounds[] bounds=new Bounds[6];
            private Level? active;

            internal void Reset()
            {
                if(active==null) return;
                System.Array.Clear(counts,0,counts.Length);
                active=null;
            }
            internal static int Face(Vector3 delta)
            {
                int axis=Mathf.Abs(delta.x)>=Mathf.Abs(delta.z) ? 0 : 2;
                if(Mathf.Abs(delta.y)>Mathf.Abs(delta[axis])) axis=1;
                return 2*axis+(delta[axis]<0 ? 1 : 0);
            }
            internal void Add(RidgePlanting owner,Level level,int local,Bounds area)
            {
                if(active!=null && active!=level)
                    throw new System.InvalidOperationException("Unflushed public canopy.");
                active=level;
                int face=Face(area.center-owner.surveyOrigin);
                int n=counts[face];
                if(n==0) bounds[face]=area;
                else IncludePlant(ref bounds[face],area);
                rows[face*Capacity+n]=local;
                if(++counts[face]==Capacity) Emit(owner,level,face);
            }
            private void Emit(RidgePlanting owner,Level level,int face)
            {
                int n=counts[face];
                if(n==0) return;
                System.Array.Copy(rows,face*Capacity,owner.selected,owner.used,n);
                owner.batches.Add((level,bounds[face],owner.used,n));
                owner.used+=n;
                counts[face]=0;
            }
            internal void Flush(RidgePlanting owner,Level level)
            {
                if(active==null) return;
                if(active!=level) throw new System.InvalidOperationException("Public canopy owner changed.");
                for(int i=0;i<6;i++) Emit(owner,level,i);
                active=null;
            }
        }

        internal bool RetireDrawCache()
        {
            if (selected.Length==0) return false;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            pending|=Cause.Retired;
#endif
            reusable=false;
            batches.Clear();
            surveyCells=null;
            pairedBuffer=sprayBuffer=shadeMiddleBuffer=shadeFarBuffer=middleShadowBuffer=lastShadowBuffer=null;
            foreach(var stand in stands.Values)
            {
                stand.ReleaseCrowns();
                stand.ReleaseShadowGeometry();
            }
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
            cover?.Publish(false,eye);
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

        // An upright fir can spread sideways without becoming taller. Derive
        // its fine-to-middle LOD from the scaled span of the whole native kit.
        // The authored scalar still sets the outer levels, caster reach and
        // bounds. Paired wood and leaf kits must change level together.
        private static float MaxAxis(Vector3 v) => Mathf.Max(v.x,Mathf.Max(v.y,v.z));

        private static Vector3 DetailAxes(Vector3 span)
        {
            float longest=MaxAxis(span);
            if(!(longest>0) || float.IsInfinity(longest) ||
                !(span.x>=0 && span.y>=0 && span.z>=0))
                throw new System.InvalidOperationException("Invalid planting detail bounds.");
            return span/longest;
        }

        private static float FineDiameter(Vector3 axes,Vector3 scale,float size,float outer)
        {
            if(axes==Vector3.zero) return outer;
            var lengths=new Vector3(Mathf.Abs(scale.x),Mathf.Abs(scale.y),Mathf.Abs(scale.z));
            return Mathf.Min(outer,size*MaxAxis(Vector3.Scale(axes,lengths))+2*WindMargin);
        }

        // Skip runs in planting order, without sorting or changing the
        // indices used to pair a stripped trunk with its leaves.
        private struct Block
        {
            internal const int Length=32;
            private Vector3 min,max;
            private float smallest,largest;
            private uint covered;
            internal Level? Retained;
            internal Bounds Prefix,Result;
            internal bool HasPrefix;

            internal Block(Vector3 centre)
            {
                this=default;
                min=max=centre;
                smallest=float.PositiveInfinity;
            }

            internal void Include(Vector3 centre,float extent,float fine)
            {
                min=Vector3.Min(min,centre);
                max=Vector3.Max(max,centre);
                smallest=Mathf.Min(smallest,Mathf.Abs(fine));
                largest=Mathf.Max(largest,Mathf.Abs(extent));
            }

            internal void Cover(int index,bool occupied)
            {
                uint bit=1u<<(index%Length);
                covered=occupied ? covered|bit : covered&~bit;
                Retained=null;
            }

            internal bool Near(in TreePlate plate)=>plate.Near(min,max);

            internal bool Near(in CutExtent cuts)=>cuts.Meets(min,max);

            internal bool Near(Rect area)=>min.x<=area.xMax && max.x>=area.xMin &&
                min.z<=area.yMax && max.z>=area.yMin;

            // A detached leaf tier need not contain the root of its trunk.
            internal void IncludeRoot(in Matrix4x4 m)
            {
                min.x=Mathf.Min(min.x,m.m03); max.x=Mathf.Max(max.x,m.m03);
                min.z=Mathf.Min(min.z,m.m23); max.z=Mathf.Max(max.z,m.m23);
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
                if (covered!=0) return false;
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
                return level==null || level.RetainOffscreen && planes.Shadows?.Active!=true || Contained(planes);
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

        private sealed partial class Stand
        {
            private readonly List<(Vector3 center,float extent,float fine,bool covered)> sites = new();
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
            private readonly Material plantMaterial;
            private readonly Shader? opaqueShader;
            private readonly string? proxySpecies;
            private readonly Vector3 crownHalfSize,detailAxes;
            private Level? proxy;
            private readonly float size;
            private readonly Vector3 focus;
            private readonly Vector3 factor;
            private readonly float casterThreshold=float.PositiveInfinity;
            private readonly bool low,rooted,herb,shadowTiers;
            private readonly int species;
            private int coverKind=-1;
            private Bounds silhouette;
            internal void BindSheet(GroundCover sheet,int kind)
            {
                var mesh=levels[levels.Length-1].Mesh;
                if (!sheet.Palette(kind,mesh)) return;
                coverKind=kind;
                silhouette=mesh.bounds;
            }
            internal readonly bool Trunk;
            internal readonly bool Timber;
            internal float Shed;

            internal Stand(string name, Material material, int layer, List<int[]> buffers,
                RidgeScaleSnapshot scale,bool shadows,bool combinedCrowns,Mesh[]? strata)
            {
                var settings = new RenderParams(material) {
                    layer = layer, shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    receiveShadows = true, lightProbeUsage = LightProbeUsage.Off
                };
                var prefab = RidgeKit.RequirePrefab(name);
                plantMaterial=material;
                if(material.shader.name=="Crossing/ValleySurface") opaqueShader=material.shader;
                if(name is "Fir" or "FirWide" or "LarchWide" or "StrandSedge" or "NurseryGreen" or
                    "NurseryBloom" or "QuayTierLeaf" or "QuayParasolLeaf" or "QuayUprightLeaf")
                    proxySpecies=name;
                factor=PlantFactor(name,prefab.transform.localScale,scale);
                Trunk=name.EndsWith("Wood",System.StringComparison.Ordinal);
                var inventory=TreeInventory.Role(name);
                Timber=inventory.part!=0;
                species=inventory.species;
                low=Understory(name);
                herb=low && name!="BeachcombOre";
                // Mineral strata and the public ground-cover sheet have
                // no mutable roots. A removable lot includes its low plants.
                rooted=strata==null && name!=ValleyStrata.Overhang && (!low || layer==8);
                var group = prefab.GetComponent<LODGroup>();
                size = strata==null ? group.size : 2;
                focus = strata==null ? group.localReferencePoint : Vector3.zero;
                // Plant LODs have one identity child. Wind is evaluated after
                // transformation and may extend past the rest bounds.
                var lods = group.GetLODs();
                Bounds kit=default;
                levels = new Level[lods.Length];
                float earlier=float.PositiveInfinity;
                for (int i=0;i<levels.Length;i++)
                {
                    Mesh mesh = strata==null ? lods[i].renderers[0].GetComponent<MeshFilter>().sharedMesh : strata[i];
                    if(i==0) kit=mesh.bounds;
                    else kit.Encapsulate(mesh.bounds);
                    // One authored box per final mesh. The sphere is loose
                    // for both tall crowns and low, spreading ground plants.
                    if(i==lods.Length-1 && proxySpecies!=null)
                        crownHalfSize=mesh.bounds.extents;
                    // A broadleaf's last separate wood tier is still the
                    // middle crown tier. Only the leaf kit has the distant,
                    // combined proxy. Keep the branch shadow attached to its
                    // trunk until both switch to that proxy.
                    bool retain = i==0 || !low && (i<lods.Length-1 ||
                        Trunk && lods[i].screenRelativeTransitionHeight>0);
                    if (i == buffers.Count) buffers.Add(new int[Capacity]);
                    // A standing broadleaf already carries the bole and
                    // crown in one distant mesh. Let that visible proxy shade
                    // its own ground. Do not retain remote offscreen sectors
                    // or submit a second tree just to obtain its shadow.
                    var tier=settings;
                    bool combined=combinedCrowns && i==lods.Length-1 &&
                        name.EndsWith("Leaf",System.StringComparison.Ordinal);
                    if (!retain && !combined) tier.shadowCastingMode=ShadowCastingMode.Off;
                    // Unlit stands never cast. Combined far crowns can still
                    // shade visible ground even outside both colour frusta.
                    retain=tier.shadowCastingMode!=ShadowCastingMode.Off;
                    levels[i] = new Level(this,mesh,lods[i].screenRelativeTransitionHeight,
                        retain,buffers[i],tier,earlier);
                    earlier=Mathf.Min(earlier,levels[i].threshold);
                    if (retain) casterThreshold=Mathf.Min(casterThreshold,levels[i].threshold);
                }
                // Keep the first noncasting transition at exactly its former
                // distance. In particular, small herbs stop casting at LOD1.
                if(strata==null && Timber && inventory.species==0 && levels.Length>=3 &&
                   levels[0].RetainOffscreen==levels[1].RetainOffscreen)
                    detailAxes=DetailAxes(kit.size);
                // Casting meshes have their own qualification. A stock LOD1
                // does not require a distant colour proxy or a third level.
                shadowTiers=strata==null && levels.Length>=2 && levels[0].RetainOffscreen &&
                    AuthoredShadows(name,levels.Length,low,levels[1].RetainOffscreen);
            }

            // Viewer shadow-only draws and bounded public probes may borrow
            // the next mesh. Keep the original settings even where LOD1
            // stops casting during ordinary play.
            // The separate bole has no LOD2. Never draw the combined leaf
            // proxy in its place or use it for a stripped tree.
            internal static bool AuthoredShadows(string name,int count,bool ground,bool middleCasts) =>
                count switch
                {
                    2 => !ground && (middleCasts ?
                        name is "QuayTierWood" or "QuayParasolWood" or "QuayUprightWood" :
                        name is "FallenTrunk" or "RootCluster"),
                    3 => ShadowPair(name,ground,middleCasts),
                    _ => false
                };

            internal static bool ShadowPair(string? species,bool ground,bool middleCasts) =>
                ground ? !middleCasts && species is ("NurseryGreen" or "StrandSedge" or "CommonReed") :
                    middleCasts && species is ("QuayUprightLeaf" or "QuayParasolLeaf" or "QuayTierLeaf" or
                        "Fir" or "FirWide" or "LarchWide");

            internal Level? ShadowTier(Level source)
            {
                if(!shadowTiers || !source.RetainOffscreen || source.ShadowGeometry) return null;
                var next=source==levels[0] ? levels[1] :
                    levels.Length==3 && !low && source==levels[1] ? levels[2] : null;
                if (next==null || !(source.threshold>next.threshold && levels[1].threshold>0))
                    return null;
                var mesh=next.Mesh;
                if (!mesh || mesh.subMeshCount!=1 || mesh.GetTopology(0)!=MeshTopology.Triangles ||
                    mesh.GetIndexCount(0)==0 || mesh.GetIndexCount(0)>=source.Mesh.GetIndexCount(0))
                    throw new System.InvalidOperationException("Invalid authored plant shadow tier.");
                return next;
            }
            private Level? middleShadow,lastShadow;
            internal void ReleaseShadowGeometry()=>middleShadow=lastShadow=null;

            // The water camera replaces the symmetric depth clip with its
            // oblique plane. Only the four shared side planes can disprove a
            // colour contribution here. Include a guard for view rounding.
            private static bool CouldMirror(Plane[] planes,Bounds box)
            {
                var c=box.center;
                var e=box.extents;
                for(int j=0;j<4;j++)
                {
                    var n=planes[j].normal;
                    float support=Mathf.Abs(n.x)*e.x+Mathf.Abs(n.y)*e.y+Mathf.Abs(n.z)*e.z;
                    if(planes[j].GetDistanceToPoint(c)+support< -WindMargin) return false;
                }
                return true;
            }

            // A soft light may use the next complete authored silhouette,
            // with unchanged caster eligibility and the same root and wind.
            // The union must be outside all visible colour contributions and
            // the receiving lenses must still match, including local lights.
            internal static bool IndependentShade(Views planes,int cameras,Bounds box,Bounds replacement,
                float diameter,float threshold,out int receivers)
            {
                receivers=0;
                var proof=planes.Shadows;
                if(proof==null || !proof.Active || cameras==0) return false;
                var union=box;
                IncludePlant(ref union,replacement);
                var terrain=planes.Terrain;
                // Camera-only selection has no occlusion proof. Require both
                // wind-expanded meshes to leave every active colour frustum.
                if(((cameras&1)!=0 && GeometryUtility.TestPlanesAABB(planes.Direct,union) &&
                    terrain?.Visible(union,false)!=false) ||
                   ((cameras&2)!=0 && CouldMirror(planes.Mirror,Reflected(union)) &&
                    terrain?.Visible(union,true)!=false)) return false;
                int Receivers(Bounds area)=>(terrain?.Receivers(planes,area,false) ??
                    proof.Receivers(planes.Direct,planes.Mirror,area))&cameras;
                receivers=Receivers(box);
                return receivers!=0 && proof.CanFilter(planes.Direct,planes.Mirror,union,receivers,diameter,threshold) &&
                    Receivers(union)==receivers;
            }

            private Level OffscreenTier(Level original,int site,Views planes,int cameras,RidgePlanting owner)
            {
                // Keep separate scratch for simultaneously open L0 and L1
                // batches. A silhouette can never be demoted again by Route.
                bool fine=original==levels[0];
                bool crown=!fine && CrownCaster(original,owner);
                if(!fine && original==levels[levels.Length-1] && !crown) return original;
                var next=levels[fine ? 1 : 2];
                if(!IndependentShade(planes,cameras,original.Box(site),next.Box(site),
                    Diameter(site),crown ? levels[0].threshold : original.threshold,out int receivers))
                    return original;
                if(crown)
                {
                    var union=CrownBox(original,site);
                    var distant=DetachedCrown(original,owner,site,planes,union,receivers);
                    if(distant!=null) return distant;
                    if(original==levels[2] || !planes.Shadows!.CanFilter(planes.Direct,planes.Mirror,
                        union,receivers,Diameter(site),original.threshold)) return original;
                }
                var shadow=fine ? middleShadow : lastShadow;
                if(shadow!=null) return shadow;
                if(ShadowTier(original)!=next) return original;
                if(fine) return middleShadow=new Level(original,next,owner.middleShadowBuffer??=new int[Capacity]);
                return lastShadow=new Level(original,next,owner.lastShadowBuffer??=new int[Capacity]);
            }

            internal float Diameter(int site)=>sites[site].extent;

            internal void Reserve(int incoming)
            {
                int capacity=PlantCapacity(sites.Count,sites.Capacity,incoming);
                if(capacity==sites.Capacity) return;
                sites.Capacity=Matrices.Capacity=capacity;
                foreach(var level in levels) level.Reserve(capacity);
                int runs=1+(capacity-1)/Block.Length;
                if(blocks.Capacity<runs) blocks.Capacity=runs;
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
                float fine=FineDiameter(detailAxes,s,size,extent);
                block.Include(center,extent,fine);
                foreach(var level in levels) block.Include(level.CacheBounds(matrix));
                if(Timber || herb) block.IncludeRoot(matrix);
                bool covered=Hidden(matrix,sites.Count,areas,owner);
                block.Cover(sites.Count,covered);
                blocks[blocks.Count-1]=block;
                Matrices.Add(matrix);
                sites.Add((center,extent,fine,covered));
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

            internal void FormerStems(RidgeMap report,bool whole,Rect area,
                System.Action<Vector3,float> take,RidgePlanting owner)
            {
                if(!Timber || !Trunk && species!=0) return;
                for(int b=0;b<blocks.Count;b++)
                {
                    if(!blocks[b].Near(area)) continue;
                    int end=Mathf.Min(sites.Count,(b+1)*Block.Length);
                    for(int i=b*Block.Length;i<end;i++)
                    {
                        var pose=Matrices[i];
                        if(!area.Contains(new Vector2(pose.m03,pose.m23))) continue;
                        var p=Socket(pose,report.MainY);
                        if(!whole && !report.CutAt(p.X,p.Y)) continue;
                        if(owner.Trimmed(pose) || owner.clearTrees is {} works &&
                            Covered(pose,i,works,owner)) continue;
                        take(pose.GetColumn(3),pose.m11*levels[0].Top);
                    }
                }
            }

            // Nurse trees and riparian clumps share the solid tree kits.
            // Check each authored tier with wind before pairing the parts
            // by their socket. A surviving solid stem must remain visible.
            internal bool Brush(int index,in TreePlate plate,RidgeMap survey,HashSet<(int X,int Y)> roots,
                RidgePlanting owner)
            {
                var pose=Matrices[index];
                if(plate.WorkFace(pose.GetColumn(3)))
                {
                    var foot=Socket(pose,survey.MainY);
                    if(!survey.HighlandRoot(foot.X,foot.Y)) return roots.Add(foot);
                }
                foreach(var level in levels)
                {
                    var area=level.Box(index);
                    if(!plate.Near(area.min,area.max)) continue;
                    bool wall=plate.Intersects(area);
                    var fit=wall ? plate.Fit(pose.GetColumn(3),area) : plate.MusterFit(pose.GetColumn(3),area);
                    if(!wall && fit.x>=1 && fit.y>=1) continue;
                    var point=Socket(pose,survey.MainY);
                    if(roots.Contains(point)) return false;
                    if(wall && !survey.HighlandRoot(point.X,point.Y)) return roots.Add(point);
                    if(fit.x>=1 && fit.y>=1) continue;
                    var limits=owner.wallFit??=new Dictionary<(int,int),Vector2>();
                    limits[point]=limits.TryGetValue(point,out var prior) ? Vector2.Min(fit,prior) : fit;
                }
                return false;
            }

            internal void Brush(in TreePlate plate,RidgeMap survey,HashSet<(int X,int Y)> roots,RidgePlanting owner)
            {
                for(int b=0;b<blocks.Count;b++)
                {
                    if(!blocks[b].Near(plate)) continue;
                    int end=Mathf.Min((b+1)*Block.Length,sites.Count);
                    for(int i=b*Block.Length;i<end;i++) Brush(i,plate,survey,roots,owner);
                }
            }

            // Do not edit the immutable catalogue. The public survey and
            // every new perspective start from the original tree.
            private RidgePlanting? viewerFit;
            internal Matrix4x4 FramePose(int index)
            {
                var m=Matrices[index];
                if(viewerFit?.wallFit is {} limits &&
                    limits.TryGetValue(Socket(m,viewerFit.surveyY),out var fit))
                {
                    m.m00*=fit.x; m.m01*=fit.x; m.m02*=fit.x;
                    m.m20*=fit.y; m.m21*=fit.y; m.m22*=fit.y;
                }
                return m;
            }

#if UNITY_EDITOR
            internal bool WallBatch(int[] selected,int start,int count)
            {
                if(viewerFit?.wallFit is not {} limits) return false;
                for(int i=start;i<start+count;i++)
                    if(limits.ContainsKey(Socket(Matrices[selected[i]],viewerFit.surveyY))) return true;
                return false;
            }
#endif

            internal void Occupied(List<Rect>? areas,RidgePlanting owner)
            {
                dirty=true;
                for (int i=0; i<sites.Count; i++)
                    Occupy(i,areas,owner);
            }

            internal void ObserveCuts(in CutExtent area,RidgePlanting owner)
            {
                if(!Timber && !herb) return;
                var areas=low ? owner.clear : owner.clearTrees;
                for(int b=0;b<blocks.Count;b++)
                {
                    if(!blocks[b].Near(area)) continue;
                    int end=Mathf.Min((b+1)*Block.Length,sites.Count);
                    for(int i=b*Block.Length;i<end;i++)
                    {
                        var root=(Vector3)Matrices[i].GetColumn(3);
                        if(area.Meets(root,root)) Occupy(i,areas,owner);
                    }
                }
            }

            private void Occupy(int i,List<Rect>? areas,RidgePlanting owner)
            {
                var site=sites[i];
                bool covered=Hidden(Matrices[i],i,areas,owner);
                if(covered==site.covered) return;
                if(coverKind>=0) owner.cover!.Dirty=true;
                dirty=true;
                site.covered=covered;
                sites[i]=site;
                var block=blocks[i/Block.Length];
                block.Cover(i,covered);
                blocks[i/Block.Length]=block;
            }

            private bool Hidden(in Matrix4x4 m,int index,List<Rect>? areas,RidgePlanting owner)
            {
                if((Timber || herb) && owner.observedCuts is RidgeMap report)
                {
                    var p=Socket(m,report.MainY);
                    if(report.CutAt(p.X,p.Y)) return true;
                }
                return areas!=null ? Covered(m,index,areas,owner) : Timber && owner.Trimmed(m);
            }

            private bool Covered(Matrix4x4 m,int index,List<Rect> areas,RidgePlanting owner)
            {
                var foot=new Vector2(m.m03,m.m23);
                if (owner.InDrive(foot)) return true;
                for(int i=0;i<areas.Count;i++)
                {
                    var area=areas[i];
                    if(!area.Contains(foot)) continue;
                    if(!ReferenceEquals(areas,owner.clear) || owner.occupiedSites==null || i>=owner.occupiedSites.Count)
                        return true;
                    var site=owner.occupiedSites[i];
                    if(site.Kind!=Hull.Base) return true;
                    var plate=owner.observedPlates[i];
                    if(WorkedBed(site,plate,foot,owner.surveyY,
                        .5f*area.width-site.HalfX*.001f,herb,out bool testCrown)) return true;
                    if(testCrown)
                        foreach(var tier in levels)
                            if(plate.Intersects(tier.Box(index))) return true;
                }
                return false;
            }

            private bool CastingPair=>Timber && levels.Length>1 && levels[0].RetainOffscreen &&
                levels[1].RetainOffscreen;

            // A split tree's last leaf mesh already contains the bole. The
            // middle pair must stay together. Whole trees, deadfall and bank
            // plants can use their own last geometry on the original caster.
            // Use the identical ladder for the cost bins and the actual draw.
            private Level? SurveyTier(Level source)
            {
                if(!source.RetainOffscreen || source.ShadowGeometry) return null;
                if(CastingPair && source==levels[0]) return levels[1];
                if(species>0) return null;
                return ShadowTier(source);
            }

            // Only a tuft with one casting level can lend its final mesh
            // to the original root. No tree shells or combined wood kits.
            private Level? SurveyTuft(Level source,Level next)
            {
                if(!low || !shadowTiers || levels.Length!=3 || source!=levels[0] ||
                    next!=levels[1] || next.RetainOffscreen || levels[2].RetainOffscreen ||
                    !(next.threshold>levels[2].threshold)) return null;
                var last=levels[2].Mesh;
                if(!last || last.subMeshCount!=1 || last.GetTopology(0)!=MeshTopology.Triangles ||
                    last.GetIndexCount(0)==0 || last.GetIndexCount(0)>=next.Mesh.GetIndexCount(0)) return null;
                return levels[2];
            }

            private Level SurveyCaster(RidgePlanting owner,Level source,Level next)
            {
                if(next.RetainOffscreen) return next;
                // The public cube and viewer never prepare concurrently. Reuse
                // the existing same-site tier, bounds union and scratch buffers.
                // No additional pose, duplicate colour row or caster promotion.
                if(next==levels[1])
                    return middleShadow??=new Level(source,next,owner.middleShadowBuffer??=new int[Capacity]);
                return lastShadow??=new Level(source,next,owner.lastShadowBuffer??=new int[Capacity]);
            }

            // The last leaf mesh includes its own bole. Admit a joint
            // replacement only where the smaller face resolves this middle
            // tier below its authored transition, with the near half and wind
            // retained exactly as for the fine-to-middle choice.
            internal bool OfferCrowns(SurveyCrowns joins,RidgePlanting field,Level level,
                                      int start,int count,Vector3 eye,int edge,ref long remaining)
            {
                if(species<=0 || !shadowTiers || Shed!=0 || !CastingPair || level!=levels[1] ||
                    !level.RetainOffscreen || level.ShadowGeometry) return true;
                long saved=level.Mesh.GetIndexCount(0);
                if(!Trunk)
                {
                    var last=ShadowTier(level);
                    if(last==null || last!=levels[2] || last.RetainOffscreen) return true;
                    // Even the cheapest legal result needs one native combined
                    // mesh per leaf. Stop before allocating an impossible table.
                    long retained=last.Mesh.GetIndexCount(0);
                    if((remaining-=retained*count)<0) return false;
                    saved-=retained;
                }
                for(int j=start;j<start+count;j++)
                {
                    int i=field.selected[j];
                    var site=sites[i];
                    var offset=site.center-eye;
                    if(!SurveyMiddle(offset,site.extent,.5f*site.fine,level.threshold,edge)) continue;
                    int rank=SurveySpan(offset,site.extent,site.fine,edge);
                    joins.Offer(field,species,Matrices[i],Trunk,rank,saved);
                }
                return true;
            }

            internal void SurveySavings(Level level,int[] selected,int start,int count,Vector3 eye,
                                        int edge,System.Span<long> savings)
            {
                var next=SurveyTier(level);
                if(next==null) return;
                long saved=(long)level.Mesh.GetIndexCount(0)-next.Mesh.GetIndexCount(0);
                if(saved<=0) return;
                var tuft=SurveyTuft(level,next);
                long extra=tuft==null ? 0 : (long)next.Mesh.GetIndexCount(0)-tuft.Mesh.GetIndexCount(0);
                for(int j=start;j<start+count;j++)
                {
                    var site=sites[selected[j]];
                    int span=SurveySpan(site.center-eye,site.extent,site.fine,edge);
                    if(span>=savings.Length) continue;
                    savings[span]+=saved;
                    if(extra>0) savings[SurveyReserveBin(span,edge)]+=extra;
                }
            }

            internal void Prepare(RidgePlanting owner,Vector3 eye,float scale,Views? planes,float foliage,
                                  System.ReadOnlySpan<Vector3> origins,in RidgeShroud.RootMask roots,Plane[]? clip,int middlePixels,SurveyCrowns? joins)
            {
                bool survey=!origins.IsEmpty;
                viewerFit=Timber && !survey && owner.wallFit is { Count:>0 } ? owner : null;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                owner.decisions?.Begin(this,sites.Count);
#endif
                // Stripping can retain the last wood tier beyond the normal
                // transition. The coarse bounds must include its shadow.
                bool forceCaster=Trunk && Shed>0 && levels[levels.Length-1].RetainOffscreen;
                var sheet=coverKind>=0 && owner.cover?.Active==true ? owner.cover : null;
                bool cells=survey && opaqueShader && plantMaterial.shader==opaqueShader &&
                    plantMaterial.renderQueue==(int)RenderQueue.Geometry &&
                    !plantMaterial.IsKeywordEnabled(RidgePlantSubmission.Keyword) &&
                    RidgePlantSubmission.Compatible(plantMaterial.GetFloat("_Surface"),plantMaterial.GetFloat("_BronzeFinish"));
                // Only move between two actual casting tree levels. Keep the
                // original outer transition, all ground plants and all viewers.
                int edge=survey && (CastingPair || middlePixels>0 && shadowTiers) ? SurveyEdge(origins) : 0;
                bool fitting=edge>0 && middlePixels>0;
                var fineTier=fitting ? SurveyTier(levels[0]) : null;
                var middleTier=fitting && levels.Length>1 ? SurveyTier(levels[1]) : null;
                var tuft=fineTier!=null && middlePixels>edge/2 ? SurveyTuft(levels[0],fineTier) : null;
                bool reducedViewer=!survey && owner.viewerFootprint>0 && proxySpecies!=null;
                bool canopy=reducedViewer && crownHalfSize.y>0 && planes!=null && !low &&
                    opaqueShader && plantMaterial.shader==opaqueShader &&
                    plantMaterial.renderQueue==(int)RenderQueue.Geometry;
                var spraysInWater=reducedViewer && low && owner.waterDetail.Active &&
                    (owner.viewerCameras&2)!=0 && opaqueShader && plantMaterial.shader==opaqueShader &&
                    plantMaterial.renderQueue==(int)RenderQueue.Geometry ? owner.mirrorSprays : null;
                spraysInWater?.Begin();
                bool pair=canopy && !owner.combinedCrowns && Shed==0 && owner.Loss==0;
                bool joint=canopy && CombinedCaster(levels[levels.Length-1],owner);
                var jointView=joint ? new CrownView(planes!,clip,owner.viewerCameras,
                    owner.directPixels,owner.reflectionPixels) : default;
                if(!survey) BeginCrowns(pair,owner.viewerCameras);
                bool checkRoots=rooted && roots.Active;
                bool spans=!checkRoots && planes?.Terrain==null && !reducedViewer && sheet==null && foliage>=1 && planes!=null && Shed==0 &&
                    owner.viewerCameras==3;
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
                    // A new sheet includes the whole ground, even behind this lens.
                    if (sheet?.Writing!=true && planes!=null && !forceCaster &&
                        block.Hidden(eye,scale,casterThreshold,planes)) continue;
                    // A mixed level run can still fit wholly in one view.
                    var clipping=planes!=null && planes.Terrain==null &&
                        owner.viewerCameras==3 && block.Contained(planes) ? null : planes;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                    owner.IndividualSites+=end-first;
#endif
                    for(int i=first;i<end;i++)
                    {
                        var (center,extent,fine,covered)=sites[i];
                        if (!survey && covered) continue;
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
                        float bias=foliage<1 && distance>60*60 ? foliage : 1;
                        float detail=projected*bias;
                        float upper=fine*scale*bias;
                        foreach (Level level in levels)
                            if ((level==levels[0] ? upper*upper : detail*detail) >= level.threshold*distance ||
                                (level==levels[levels.Length-1] &&
                                 (stripped || projected*projected>=level.threshold*distance)))
                            {
                                if(edge!=0 && CastingPair && level==levels[0] &&
                                    SurveyMiddle(center-eye,extent,upper,level.threshold,edge)) continue;
                                // A hidden trunk may overhang a visible cell.
                                // Reject it before any direct, shadow, water
                                // or combined crown can claim a contribution.
                                if(checkRoots && roots.HiddenRoot(Matrices[i])) break;
                                // Choose from already admitted, noncasting far plants.
                                // Keep every site's original pose, species and bounds.
                                // Author the whole viewer sheet, but count and substitute
                                // only rows the current final, noncasting LOD would submit.
                                if(sheet!=null && sheet.Replace(coverKind,silhouette,Matrices[i],extent,eye,origins,
                                    level==levels[levels.Length-1] && !level.RetainOffscreen))
                                {
                                    if(clipping==null || InView(clipping,level.Box(i)))
                                        sheet.Count(coverKind,Matrices[i].GetColumn(3));
                                    break;
                                }
                                var draw=clipping?.Shadows?.Active==true && level.RetainOffscreen && shadowTiers ?
                                    OffscreenTier(level,i,clipping,owner.viewerCameras,owner) : level;
                                if(fitting && level.RetainOffscreen)
                                {
                                    var next=level==levels[0] ? fineTier :
                                        level==levels[1] ? middleTier : null;
                                    if(joins!=null && species>0 && level==levels[1] &&
                                        joins.Take(owner,species,Matrices[i],Trunk,middlePixels))
                                    {
                                        // The combined native tier carries both parts at this
                                        // exact socket. Its source settings still cast shadows.
                                        if(Trunk) break;
                                        draw=SurveyCaster(owner,level,levels[2]);
                                    }
                                    else if(next!=null)
                                    {
                                        int rank=SurveySpan(center-eye,extent,fine,edge);
                                        if(rank<=middlePixels)
                                        {
                                            if(tuft!=null && level==levels[0] &&
                                                SurveyReserveBin(rank,edge)<=middlePixels) next=tuft;
                                            draw=SurveyCaster(owner,level,next);
                                        }
                                    }
                                }
                                bool reflected=reducedViewer && !level.RetainOffscreen && planes!=null &&
                                    owner.ReflectionOnly(planes,level.Box(i));
                                if(reflected && level!=levels[levels.Length-1])
                                {
                                    // Keep the authored last mesh at infinity. Never turn
                                    // a caster into a noncaster, or expose a silhouette to
                                    // the other camera through a change in mesh bounds.
                                    var last=levels[levels.Length-1];
                                    var root=center;
                                    root.y=2*ValleyFall.Water-root.y;
                                    float image=detail*owner.waterDetail.Ratio;
                                    if(!last.RetainOffscreen && image*image<level.threshold*(eye-root).sqrMagnitude &&
                                       owner.ReflectionOnly(planes!,last.Box(i))) draw=last;
                                }
                                // The final leaf includes the trunk. Keep one actual tree
                                // at the same root, with its original casting state.
                                if(joint && draw==levels[levels.Length-1] && jointView.FitsCaster(draw.Box(i)))
                                {
                                    draw=sprays??=draw.MassLevel(owner,proxySpecies!,false);
                                    if(draw.Reduced) owner.SprayCrowns++;
                                }
                                else if((survey || reducedViewer) && proxySpecies!=null &&
                                    draw==levels[levels.Length-1] && !draw.RetainOffscreen)
                                {
                                    if(clipping!=null && !owner.Contributes(clipping,draw.Box(i),false)) break;
                                    Vector4 waterFootprint=default;
                                    float pixelLimit=pair ? EntrySpan(i,MaxSpanPixels) : MaxSpanPixels;
                                    bool tiny=survey ? FitsSurvey(draw.Box(i),origins,owner.probeFacePixels) :
                                        reflected ? owner.waterDetail.Project(draw.Box(i),pixelLimit,out waterFootprint) :
                                        canopy ? FitsSpan(owner,planes!,draw,i,eye,pixelLimit) :
                                        owner.FitsCameras(draw.Box(i),eye,owner.viewerFootprint,pixelLimit);
                                    // Retest small ground sprays with the same four-pixel
                                    // limit, including the transformed mesh and wind. Keep
                                    // each pose. Only the earlier water test proved screen
                                    // cells eligible for reflection-density merging.
                                    bool measuredWaterCell=reflected && tiny;
                                    if(!tiny && !survey && low && planes!=null)
                                        tiny=planes.Crown.Fits(draw.Box(i).center,crownHalfSize,Matrices[i],
                                            owner.directPixels,owner.reflectionPixels,reflected ? 2 : owner.viewerCameras);
                                    if(tiny)
                                    {
                                        var authored=draw;
                                        draw=proxy??=authored.DistantPlant(owner,proxySpecies);
                                        if(measuredWaterCell && draw.Reduced && spraysInWater!=null &&
                                            spraysInWater.Covered(waterFootprint)) break;
                                        if(pair && draw.Reduced && OfferCrown(owner,authored,i,planes!,clip))
                                        {
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                                            // Classify the accepted source immediately. An actual pair
                                            // is counted separately from the two retained decisions.
                                            owner.decisions?.Through(owner,i);
                                            owner.decisions?.Through(owner,i+1,draw);
#endif
                                            break;
                                        }
                                    }
                                    else if(survey ? cells && !low && crownHalfSize.y>0 &&
                                        FitsSurvey(draw.Box(i),origins,owner.probeFacePixels,SprayPixels) :
                                        MiddleVisible(owner,planes,draw,i,eye,reflected,canopy))
                                    {
                                        draw=sprays??=draw.MassLevel(owner,proxySpecies,false);
                                        if(draw.Reduced) owner.SprayCrowns++;
                                    }
                                    if(pair) RecordCrown(i,draw==proxy ? CrownTier.Tiny :
                                        draw==sprays && draw.Reduced ? CrownTier.Spray : CrownTier.Native);
                                }
                                draw.Add(owner,i,clipping,cells);
                                break;
                            }
                    }
                }
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                owner.decisions?.Through(owner,sites.Count);
#endif
                if(cells && sprays is { Reduced:true }) sprays.Flush(owner,true);
                FinishCrowns(owner,planes,clip);
                foreach (var level in levels) level.Flush(owner,cells);
                if(proxy!=null && proxy.Reduced) proxy.Flush(owner,cells);
                middleShadow?.Flush(owner,cells);
                lastShadow?.Flush(owner,cells);
                shadeMiddle?.Flush(owner,cells);
                shadeFar?.Flush(owner,cells);
            }
        }

        private sealed partial class Level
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
            private readonly List<Bounds> boxes;
            internal void Reserve(int capacity)=>boxes.Capacity=capacity;

            internal Level(Stand source,Mesh mesh,float ratio,bool retain,int[] indices,RenderParams settings,float earlier)
            {
                Mesh = mesh;
                boxes=new List<Bounds>();
                RetainOffscreen = retain;
                Earlier=earlier;
                Source=source;
                this.indices = indices;
                this.settings=settings;
                threshold = ratio * ratio;
            }

            // One shared resource per species. No generated Unity objects, no
            // duplicate per-site cache. Stands flush serially, like the LOD buffers.
            internal readonly bool Reduced;
            private Level(Level original,Mesh mesh,int[] buffer)
            {
                Reduced=true;
                Mesh=mesh;
                Source=original.Source;
                boxes=original.boxes;
                RetainOffscreen=original.RetainOffscreen;
                settings=original.settings;
                threshold=original.threshold;
                Earlier=original.Earlier;
                indices=buffer;
            }

            internal Level DistantPlant(RidgePlanting owner,string species)
            {
                if(settings.shadowCastingMode!=ShadowCastingMode.Off ||
                    settings.material.renderQueue>(int)RenderQueue.GeometryLast) return this;
                string key="Survey"+species;
                var reduced=Resources.Load<Mesh>("Valley/"+key);
                if(!Compatible(Mesh,reduced,key))
                {
                    Debug.LogWarning("Invalid distant plant "+key+". Retaining the authored level.");
                    return this;
                }
                return new Level(this,reduced,owner.proxyBuffer??=new int[Capacity]);
            }

            // Match every ValleySurface.Input channel, including the edge
            // tags for wind and cutouts. A missing or malformed proxy must
            // never make the workload look smaller than the geometry drawn.
            internal static bool Compatible(Mesh original,Mesh candidate,string key,bool pair=false)
            {
                if(!candidate || candidate.name!=key ||
                    (pair ? !PairedBounds(candidate) : !candidate.bounds.Equals(original.bounds)) ||
                    candidate.vertexCount<=0 || candidate.subMeshCount!=1 ||
                    candidate.GetTopology(0)!=MeshTopology.Triangles) return false;
                uint count=candidate.GetIndexCount(0);
                bool Channel(VertexAttribute attr,int width)=>candidate.HasVertexAttribute(attr) &&
                    candidate.GetVertexAttributeDimension(attr)==width &&
                    candidate.GetVertexAttributeFormat(attr)==original.GetVertexAttributeFormat(attr);
                return count>0 && count%3==0 && count<original.GetIndexCount(0) &&
                    Channel(VertexAttribute.Position,3) && Channel(VertexAttribute.Normal,3) &&
                    Channel(VertexAttribute.Color,4) && Channel(VertexAttribute.TexCoord0,4);
            }

            internal readonly Level? ShadowSource;
            private readonly Level? shadowShape;
            internal bool ShadowGeometry=>ShadowSource!=null;
            internal Level(Level original,Level authored,int[] buffer,Mesh? shadowMesh=null)
            {
                ShadowSource=original;
                shadowShape=authored;
                Mesh=shadowMesh??authored.Mesh;
                Source=original.Source;
                boxes=original.boxes;
                RetainOffscreen=original.RetainOffscreen;
                settings=original.settings;
                threshold=original.threshold;
                Earlier=original.Earlier;
                indices=buffer;
            }

            internal Bounds Box(int local)
            {
                if(patches!=null) return patches[local].Bounds;
                var area=boxes[local];
                if(shadowShape!=null) IncludePlant(ref area,shadowShape.boxes[local]);
                return area;
            }

            internal Bounds CacheBounds(Matrix4x4 matrix)
            {
                // Bounds follow the actual rotated, scaled mesh. Account for
                // wind even if the foliage pivot is on a narrow trunk.
                var b=Mesh.bounds;
                // Use the supporting mesh corner on each world axis.
                // Applying the margin after translation preserves the same
                // rounding order as a transformed vertex moving in wind.
                var bmin=b.min;
                var bmax=b.max;
                static void Ends(float x,float y,float z,float offset,Vector3 lo,Vector3 hi,
                    out float low,out float high)
                {
                    low=x*(x<0 ? hi.x : lo.x)+y*(y<0 ? hi.y : lo.y)+z*(z<0 ? hi.z : lo.z)+offset;
                    high=x*(x<0 ? lo.x : hi.x)+y*(y<0 ? lo.y : hi.y)+z*(z<0 ? lo.z : hi.z)+offset;
                }
                Vector3 min=default,max=default;
                Ends(matrix.m00,matrix.m01,matrix.m02,matrix.m03,bmin,bmax,out min.x,out max.x);
                Ends(matrix.m10,matrix.m11,matrix.m12,matrix.m13,bmin,bmax,out min.y,out max.y);
                Ends(matrix.m20,matrix.m21,matrix.m22,matrix.m23,bmin,bmax,out min.z,out max.z);
                // Round the transformed endpoints into world vectors
                // before displacement. Folding wind into the dot product
                // can miss the translated vertex by a representable step.
                var wind=Vector3.one*WindMargin;
                min-=wind;
                max+=wind;
                // Pulled-in arms still share the real horizontal stem.
                if(Source.Timber)
                {
                    min.x=Mathf.Min(min.x,matrix.m03-WindMargin);
                    max.x=Mathf.Max(max.x,matrix.m03+WindMargin);
                    min.z=Mathf.Min(min.z,matrix.m23-WindMargin);
                    max.z=Mathf.Max(max.z,matrix.m23+WindMargin);
                }
                var area=Enclosing(min,max);
                boxes.Add(area);
                return area;
            }

            internal void Copy(int[] selected,int first,Matrix4x4[] target,int start,int length)
            {
                for (int i=0;i<length;i++)
                {
                    int index=selected[first+i];
                    target[start+i]=ExpectedPose(index);
                }
            }

            internal void Add(RidgePlanting owner,int index,Views? planes,bool cells)
            {
                var area = Box(index);
                if(planes!=null && !owner.Contributes(planes,area,RetainOffscreen)) return;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                owner.decisions?.Through(owner,index);
                owner.decisions?.Through(owner,index+1,this);
#endif
                if(cells)
                {
                    var groups=owner.surveyCells??=new Dictionary<int[],SurveyCells>();
                    if(!groups.TryGetValue(indices,out var bins))
                        groups.Add(indices,bins=new SurveyCells());
                    bins.Add(owner,this,index,area);
                    return;
                }
                if (count==0) bounds=area;
                else IncludePlant(ref bounds,area);
                indices[count++] = index;
                if (count==Capacity) Flush(owner);
            }

            internal bool Append(RidgePlanting owner,int first,int end,ref Block block)
            {
                int length=end-first;
                // A split may interleave full submissions from different LODs.
                if (count+length>Capacity) return false;
                // Float bounds round after each site. Only reuse the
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
                    for (;i<end;i++) IncludePlant(ref bounds,boxes[i]);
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

            internal void Flush(RidgePlanting owner,bool cells=false)
            {
                if(cells && owner.surveyCells!=null && owner.surveyCells.TryGetValue(indices,out var bins))
                    bins.Flush(owner,this);
                if (count==0) return;
                owner.Flush(this,bounds,indices,count);
                count=0;
            }

            internal RenderParams Settings(Bounds bounds)
            {
                var result=settings;
                result.worldBounds=bounds;
                if(pairProperties!=null) result.matProps=pairProperties;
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
            return RidgeGrove.EstuaryStand(map.Survey,seat,index,wood,variant);
        }

        internal static float GrowingRoom((int X,int Y,int Width,int Depth) lot,int dx,int dz) =>
            Mathf.Min(lot.Width-Mathf.Abs(dx),lot.Depth-Mathf.Abs(dz))*.001f - RidgePlanting.WindMargin;
    }
}
