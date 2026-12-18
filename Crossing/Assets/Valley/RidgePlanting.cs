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
        private readonly int layer;
        private readonly Plane[] planes = new Plane[6];
        private bool captured;
        private List<Rect>? clear, proposed;

        public RidgePlanting(Material foliage, int layer)
        {
            canopy = foliage;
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
                    stands.Add(key,stand = new Stand(name,material,layer,buffers));
                stand.Add(origin * matrix);
            }
        }

        // Only the open-ground verge batch receives this update. Never
        // carve a plant from a public plan, a stale mark or a hidden site.
        // Keep the original poses and LOD bins for immediate restoration.
        internal void Occupied(DuelView? state)
        {
            if (clear == null && state?.Layout.FreePlacement != true) return;
            clear ??= new List<Rect>();
            proposed ??= new List<Rect>();
            var areas = proposed;
            areas.Clear();
            if (state != null && state.Layout.FreePlacement)
            {
                var map = state.Layout;
                void Reserve(int x,int y,int halfX,int halfY)
                {
                    Vector3 p = RidgeField.World(x,y,map.Station);
                    // Allow the same wind margin as the nursery draw bounds.
                    float dx = halfX * .001f + 2*WindMargin, dz = halfY * .001f + 2*WindMargin;
                    areas.Add(Rect.MinMaxRect(p.x-dx,p.z-dz,p.x+dx,p.z+dz));
                }
                foreach (var u in state.Units)
                {
                    if (u.Health <= 0 || RidgeStats.Mobile(u.Kind)) continue;
                    var site = new RidgeSite(u);
                    Reserve(site.X,site.Y,site.HalfX,site.HalfY);
                }
                for (int seat=0; seat<RidgeMap.Players; seat++)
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
            if (clear.Count == areas.Count)
            {
                int i = 0;
                while (i < clear.Count && clear[i] == areas[i]) i++;
                if (i == clear.Count) return;
            }
            foreach (var entry in stands)
                if (entry.Key.key is "NurseryGreen" or "NurseryBloom")
                    entry.Value.Occupied(areas);
            (clear,proposed) = (areas,clear);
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

        private sealed class Stand
        {
            private readonly List<(Matrix4x4 matrix, Vector3 center, float extent)> sites = new();
            private readonly Level[] levels;
            private readonly float size;
            private readonly Vector3 focus;
            private bool[]? covered;

            private readonly RenderParams settings;
            internal Stand(string name, Material material, int layer, List<Matrix4x4[]> buffers)
            {
                settings = new RenderParams(material) {
                    layer = layer, shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true, lightProbeUsage = LightProbeUsage.Off
                };
                var prefab = RidgeKit.RequirePrefab(name);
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
                    bool casts = i==0 || (i<lods.Length-1 && !name.StartsWith("Nursery",System.StringComparison.Ordinal));
                    if (i == buffers.Count) buffers.Add(new Matrix4x4[Capacity]);
                    levels[i] = new Level(mesh,lods[i].screenRelativeTransitionHeight,casts,buffers[i]);
                }
            }

            internal void Add(Matrix4x4 matrix)
            {
                Vector3 s = matrix.lossyScale;
                float extent = size*Mathf.Max(s.x,Mathf.Max(s.y,s.z));
                sites.Add((matrix,matrix.MultiplyPoint3x4(focus),extent));
                foreach(var level in levels) level.CacheBounds(matrix);
            }

            internal void Occupied(List<Rect> areas)
            {
                if (covered == null || covered.Length != sites.Count) covered = new bool[sites.Count];
                for (int i=0; i<sites.Count; i++)
                {
                    var m = sites[i].matrix;
                    var foot = new Vector2(m.m03,m.m23);
                    covered[i] = false;
                    foreach (var area in areas)
                        if (area.Contains(foot)) { covered[i] = true; break; }
                }
            }

            internal void Draw(Vector3 eye, float scale, Plane[]? planes)
            {
                for(int i=0;i<sites.Count;i++)
                {
                    if (covered != null && covered[i]) continue;
                    var (matrix,center,extent) = sites[i];
                    float projected = extent * scale;
                    float distance = (eye-center).sqrMagnitude;
                    foreach (Level level in levels)
                        if (projected*projected >= level.threshold*distance)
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
        private static float PlantRadius(string key)
        {
            if (crownRadii.TryGetValue(key,out float radius)) return radius;
            var group = RidgeKit.RequirePrefab(key).GetComponent<LODGroup>();
            foreach (var lod in group.GetLODs())
            {
                var b = lod.renderers[0].GetComponent<MeshFilter>().sharedMesh.bounds;
                var corner = new Vector2(Mathf.Abs(b.center.x)+b.extents.x,
                                         Mathf.Abs(b.center.z)+b.extents.z);
                radius = Mathf.Max(radius,corner.magnitude);
            }
            return crownRadii[key] = radius;
        }

        // CU-N01 and FS-N01 share an irregular broadleaf skyline, darker
        // sheltered trees and low growth at the water. Plant the public lot
        // once. The seat's feature report controls its entire life cycle.
        private static ValleyMesh CoastalWoodlot(RidgeMap map,int seat,int index,ValleyMesh wood)
        {
            var leaves = new ValleyMesh();
            var g = map.Grove(seat,index);
            int climate = map.Dress(seat);
            var roll = new System.Random(unchecked(climate*379 + g.X*73 + g.Y*43));
            float Range(float a,float b) => Mathf.Lerp(a,b,(float)roll.NextDouble());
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

            // Follow the public saddle down towards the lower shore. Keep
            // the inland colour breaks tied to the recurring meadow washes.
            float coast = g.Y < map.ShelfTop ? Mathf.Clamp01((map.ShelfTop-g.Y)/(float)RidgeCoast.Slope) : 0;
            float Moisture(Vector3 p) => Mathf.Lerp(Hollow(climate,p.x,p.z),.74f,.46f*coast);
            float wet = Moisture(Root(Vector2.zero,out _));
            bool lowland = wet > .52f;
            int form = lowland ? 1 : roll.Next(2)*2;
            var (name,original,_) = RidgeEast.TreeDesign(form);
            float radius = Mathf.Max(PlantRadius(name+"Wood"),PlantRadius(name+"Leaf"));
            string pine = wet < .4f && roll.Next(2)==0 ? "Larch" : wet > .56f ? "FirWide" : "Fir";
            float pineRadius = PlantRadius(pine);

            // Straddle the long axis. Mature trees occupy the interior;
            // smaller stands still get one distinct crown at command height.
            int count = Mathf.Clamp(Mathf.CeilToInt(4*w*d/(lowland ? 40 : 60)),1,3);
            var trunks = new (Vector2 point,float shade)[count];
            float bend = roll.Next(2)==0 ? 1 : -1;
            for (int i=0;i<trunks.Length;i++)
            {
                float along = 1.52f*((i+Range(.35f,.65f))/trunks.Length-.5f);
                float across = Range(.07f,.33f)*bend;
                bend = -bend;
                var point = w>d ? new Vector2(along*w,across*d) : new Vector2(across*w,along*d);
                var foot = Root(point,out float room);
                float spread = Range(.77f,.96f);
                float height = Mathf.Min(original*Range(.83f,1.14f),original*room/(spread*radius));
                trunks[i] = (point,Mathf.Max(1.1f,.52f*height*spread*radius/original));
                Crown(wood,leaves,foot,form,height,roll.Next(360),spread);
            }

            // Bend the young edge with the same moisture field as the bank.
            // Leave light wells under the largest crowns. Cluster the scrub
            // just beyond these, including the flower banks in wet hollows.
            const float pitch = 2;
            int cols = Mathf.Clamp(Mathf.RoundToInt(2*w/pitch),3,7);
            int rows = Mathf.Clamp(Mathf.RoundToInt(2*d/pitch),3,7);
            float Sprig(float at,float limit)
            {
                float shift = Range(-.65f,.65f);
                return Mathf.Abs(at+shift)>limit ? at-shift : at+shift;
            }
            for (int j=0;j<rows;j++)
            {
                float drift = Range(-.18f,.18f);
                for (int i=0;i<cols;i++)
                {
                    float u = (i+drift+Range(.21f,.79f))*2/cols-1;
                    float v = (j+Range(.09f,.91f))*2/rows-1;
                    var point = new Vector2(w*u,d*v);
                    var foot = Root(point,out float room);
                    float hollow = Moisture(foot);
                    float edge = Mathf.Sqrt(u*u+v*v);
                    bool shaded = false;
                    foreach (var trunk in trunks)
                        if ((point-trunk.point).sqrMagnitude < trunk.shade*trunk.shade) { shaded = true; break; }
                    if (!shaded)
                    {
                        float growth = Smooth(.30f,.70f,hollow);
                        float high = Mathf.Lerp(8.5f,5.3f,growth);
                        float height = Mathf.Lerp(high,2.3f,Smooth(.28f,1.1f,edge))*Range(.73f,1.23f);
                        height = Mathf.Min(height,room/pineRadius);
                        leaves.AddStand(pine,Matrix4x4.TRS(foot,Quaternion.Euler(0,roll.Next(360),0),
                            Vector3.one*height));
                    }
                    if (edge<.50f && !shaded) continue;
                    bool flowers = wet>.48f && hollow>.51f && roll.Next(3)==0;
                    string brush = flowers ? "NurseryBloom" : "NurseryGreen";
                    float spread = PlantRadius(brush);
                    int stems = hollow>.52f ? 2 : 1;
                    for (int k=0;k<stems;k++)
                    {
                        var p = new Vector2(Sprig(point.x,w),Sprig(point.y,d));
                        var basePoint = Root(p,out float space);
                        float wide = Mathf.Min(Range(1.08f,1.83f),space/spread);
                        var scale = new Vector3(wide,wide*Range(.58f,.96f),wide*Range(.73f,1));
                        leaves.AddStand(brush,Matrix4x4.TRS(basePoint,Quaternion.Euler(0,roll.Next(360),0),scale));
                    }
                }
            }
            return leaves;
        }
    }
}
