#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // These are the same authored prefab meshes as the courtyard trees.
    // There are too many individual hillside plants for a Renderer per
    // sprig. Use RidgeCompany's instanced path with immutable site poses.
    internal sealed class RidgePlanting
    {
        // RenderMeshInstanced includes inverse matrices for nonuniform scale.
        private const int Capacity = 511;
        internal const float WindMargin = .16f;
        private readonly Dictionary<(string key,Material material,int sector), Stand> stands = new();
        // Draw flushes every LOD before visiting the next stand. Share only
        // its temporary matrices, never the bounds, order or visibility.
        private readonly List<Matrix4x4[]> buffers = new();
        private readonly Material canopy;
        private readonly bool shadows;
        private readonly int layer;
        private readonly Plane[] planes = new Plane[6];
        private bool captured;
        private List<Rect>? clear, proposed;
        private (Vector4 west,Vector4 east,Vector4 ends,Vector4 bends) drives;
        internal float Loss { get; private set; }

        public RidgePlanting(Material foliage, int layer, bool shadows=true)
        {
            canopy = foliage;
            this.shadows=shadows;
            this.layer = layer;
        }

        public void Add(ValleyMesh tile, Transform site, Material? surface = null)
        {
            if (tile.Plants == null) return;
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
                    stands.Add(key,stand = new Stand(name,material,layer,buffers,RidgeSceneClock.ScaleOf(site),shadows));
                stand.Add(origin * matrix);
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
            Loss=loss;
            foreach (var entry in stands)
            {
                var key=entry.Key.key;
                if (Understory(key)) continue;
                bool paired=entry.Value.Trunk || key.EndsWith("Leaf",System.StringComparison.Ordinal);
                entry.Value.Shed=paired ? Mathf.InverseLerp(.2f,.94f,loss) : loss*.48f;
            }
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
                for (int seat=0; map.FreePlacement && seat<RidgeMap.Players; seat++)
                {
                    bool own = seat == state.Seat;
                    var report = own ? state.HomeWorks : state.AwayWorks;
                    if (report.Phase == SitePhase.None) continue;
                    var side = own ? state.Own : state.Rival;
                    var p = report.Point(map,seat);
                    Reserve(p.X,p.Y,report.Width(side)/2,report.Depth(side)/2);
                    if (side != Side.Custodians || report.Independent) continue;
                    var wing = CampusReport.Service(seat,map);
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
            ClearGround(areas);
            (clear,proposed) = (areas,clear);
        }

        // A legacy lobby can reuse its hillside across observer sessions.
        internal void ClearOccupied()
        {
            proposed?.Clear();
            if(clear==null) return;
            bool restore=clear.Count>0 || drives.west.w!=0 || drives.east.w!=0;
            drives=default;
            clear.Clear();
            if(restore) ClearGround(clear);
        }

        // Evaluate the two private lanes at the plant's actual depth.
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
            return Ramp(drives.west,0) || Ramp(drives.east,2);
        }

        private static bool Understory(string key) =>
            key is "NurseryGreen" or "NurseryBloom" or "StrandSedge" or "FieldBarley";

        // Separate field and shore batches supply their own observed areas.
        // Share the ground-cover test without exchanging either observer's list.
        internal void ClearGround(List<Rect> areas,bool all=false)
        {
            foreach (var entry in stands)
                if (all || Understory(entry.Key.key))
                    entry.Value.Occupied(areas,this);
        }

        // The mirrored river and the direct lens must see the same crown.
        // Let Unity cull each instanced draw for the actual camera/pass.
        public void Draw(Camera lens)
        {
            float scale = QualitySettings.lodBias / (2*Mathf.Tan(lens.fieldOfView*Mathf.Deg2Rad*.5f));
            Vector3 eye = lens.transform.position;
            // The first submission is also used by the static environment cubes.
            if (captured) GeometryUtility.CalculateFrustumPlanes(lens,planes);
            foreach (Stand group in stands.Values)
                group.Draw(eye,scale,captured ? planes : null);
            captured = true;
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

        private sealed class Stand
        {
            private readonly List<(Matrix4x4 matrix, Vector3 center, float extent)> sites = new();
            private readonly Level[] levels;
            private readonly float size;
            private readonly Vector3 focus;
            private readonly Vector3 factor;
            private bool[]? covered;
            internal readonly bool Trunk;
            internal float Shed;

            private readonly RenderParams settings;
            internal Stand(string name, Material material, int layer, List<Matrix4x4[]> buffers,RidgeScaleSnapshot scale,bool shadows)
            {
                settings = new RenderParams(material) {
                    layer = layer, shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    receiveShadows = true, lightProbeUsage = LightProbeUsage.Off
                };
                var prefab = RidgeKit.RequirePrefab(name);
                factor=PlantFactor(name,prefab.transform.localScale,scale);
                Trunk=name.EndsWith("Wood",System.StringComparison.Ordinal);
                var group = prefab.GetComponent<LODGroup>();
                size = group.size;
                focus = group.localReferencePoint;
                // Plant LODs have one identity child. Wind is evaluated after
                // transformation and may extend past the rest bounds.
                var lods = group.GetLODs();
                levels = new Level[lods.Length];
                for (int i=0;i<levels.Length;i++)
                {
                    Mesh mesh = lods[i].renderers[0].GetComponent<MeshFilter>().sharedMesh;
                    bool low = Understory(name);
                    bool casts = i==0 || (i<lods.Length-1 && !low);
                    if (i == buffers.Count) buffers.Add(new Matrix4x4[Capacity]);
                    levels[i] = new Level(mesh,lods[i].screenRelativeTransitionHeight,casts,buffers[i]);
                }
            }

            internal void Add(Matrix4x4 matrix)
            {
                // Settle the final frame before computing LOD and culling.
                matrix=PlantPose(matrix,factor);
                Vector3 s = matrix.lossyScale;
                float extent = size*Mathf.Max(s.x,Mathf.Max(s.y,s.z));
                sites.Add((matrix,matrix.MultiplyPoint3x4(focus),extent));
                foreach(var level in levels) level.CacheBounds(matrix);
            }

            internal void NearestTrunk(Vector3 near,ref float best,ref Vector3 root,ref float height)
            {
                foreach (var site in sites)
                {
                    var m=site.matrix;
                    float x=near.x-m.m03,z=near.z-m.m23;
                    float distance=x*x+z*z;
                    if (distance>=best) continue;
                    best=distance;
                    root=m.GetColumn(3);
                    height=m.m11*levels[0].Top;
                }
            }

            internal void Occupied(List<Rect> areas,RidgePlanting owner)
            {
                if (covered == null || covered.Length != sites.Count) covered = new bool[sites.Count];
                for (int i=0; i<sites.Count; i++)
                {
                    var m = sites[i].matrix;
                    var foot = new Vector2(m.m03,m.m23);
                    covered[i] = owner.InDrive(foot);
                    if(covered[i]) continue;
                    foreach (var area in areas)
                        if (area.Contains(foot)) { covered[i] = true; break; }
                }
            }

            internal void Draw(Vector3 eye, float scale, Plane[]? planes)
            {
                for(int i=0;i<sites.Count;i++)
                {
                    if (covered != null && covered[i]) continue;
                    // Wood and leaf poses have the same order and sector.
                    // A stripped fork needs its own last LOD because the
                    // distant leaf proxy normally includes the trunk.
                    bool stripped=Shed>0 && Mathf.Repeat((i+1)*.618034f,1)<Shed;
                    if (stripped && !Trunk) continue;
                    var (matrix,center,extent) = sites[i];
                    float projected = extent * scale;
                    float distance = (eye-center).sqrMagnitude;
                    foreach (Level level in levels)
                        if (projected*projected >= level.threshold*distance ||
                            (stripped && level==levels[levels.Length-1]))
                        {
                            level.Add(settings,matrix,i,planes);
                            break;
                        }
                }
                foreach (var level in levels) level.Submit(settings);
            }
        }

        private sealed class Level
        {
            private readonly Mesh mesh;
            internal float Top => mesh.bounds.max.y;
            private readonly Matrix4x4[] poses;
            internal readonly float threshold;
            private int count;
            private Bounds bounds;
            private readonly bool casts;
            private readonly List<Bounds> boxes = new();

            internal Level(Mesh mesh, float ratio, bool casts, Matrix4x4[] poses)
            {
                this.mesh = mesh;
                this.casts = casts;
                this.poses = poses;
                threshold = ratio * ratio;
            }

            internal void CacheBounds(Matrix4x4 matrix)
            {
                // Bounds follow the actual rotated, scaled mesh. Account for
                // wind even if the foliage pivot is on a narrow trunk.
                var b=mesh.bounds;
                Vector3 span=b.extents;
                Vector3 Axis(Vector3 axis)
                {
                    var v=matrix.MultiplyVector(axis);
                    return new Vector3(Mathf.Abs(v.x),Mathf.Abs(v.y),Mathf.Abs(v.z));
                }
                Vector3 e=Axis(Vector3.right*span.x) + Axis(Vector3.up*span.y)
                    + Axis(Vector3.forward*span.z);
                boxes.Add(new Bounds(matrix.MultiplyPoint3x4(b.center),2*e+Vector3.one*(2*WindMargin)));
            }

            internal void Add(RenderParams settings, Matrix4x4 matrix, int index, Plane[]? planes)
            {
                var area = boxes[index];
                if(!casts && planes != null && !GeometryUtility.TestPlanesAABB(planes,area))
                {
                    // RiverMirror reflects the eye across the water. Reflecting
                    // the bounds instead keeps any mirror-only trees submitted.
                    var reflected = area;
                    var centre = area.center;
                    centre.y = 2*ValleyFall.Water-centre.y;
                    reflected.center = centre;
                    if(!GeometryUtility.TestPlanesAABB(planes,reflected)) return;
                }
                if (count==0) bounds=area;
                else bounds.Encapsulate(area);
                poses[count++] = matrix;
                if (count==Capacity) Submit(settings);
            }

            internal void Submit(RenderParams settings)
            {
                if (count==0) return;
                settings.worldBounds=bounds;
                if(!casts) settings.shadowCastingMode=ShadowCastingMode.Off;
                Graphics.RenderMeshInstanced(settings,mesh,0,poses,count);
                count=0;
            }
        }
    }

    internal static partial class ValleyTerrain
    {
        // An off-centre crown can be wider at a distant LOD. Use the actual
        // masters and include the paired trunk, independent of planting yaw.
        private static readonly Dictionary<string,float> crownRadii = new();
        internal static float PlantRadius(string key,RidgeScaleSnapshot? scale=null)
        {
            bool standard=scale==null || ReferenceEquals(scale,RidgeScale.Default);
            float radius=0;
            if (standard && crownRadii.TryGetValue(key,out radius)) return radius;
            var prefab = RidgeKit.RequirePrefab(key);
            var factor = RidgePlanting.PlantFactor(key,prefab.transform.localScale,scale);
            var group = prefab.GetComponent<LODGroup>();
            foreach (var lod in group.GetLODs())
            {
                var b = lod.renderers[0].GetComponent<MeshFilter>().sharedMesh.bounds;
                var corner = new Vector2((Mathf.Abs(b.center.x)+b.extents.x)*factor.x,
                                         (Mathf.Abs(b.center.z)+b.extents.z)*factor.z);
                radius = Mathf.Max(radius,corner.magnitude);
            }
            if (standard) crownRadii[key] = radius;
            return radius;
        }

        // Both banks share the same master library. A lot has its own draw,
        // independent of the road, work sites, starting seat or adjacent lots.
        public static ValleyMesh Woodlot(RidgeMap map,int seat,int index,ValleyMesh wood,int variant=0)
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
                room = Mathf.Min(g.Width-Mathf.Abs(x-g.X),g.Depth-Mathf.Abs(y-g.Y))*.001f
                    - RidgePlanting.WindMargin;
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
            return leaves;
        }

        private static float Maturity(byte crop) => Mathf.Abs(crop*(2f/255)-1);
    }
}
