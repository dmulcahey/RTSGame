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
        private readonly Dictionary<(string key,Material material,int sector), Stand> stands = new();
        private readonly Material canopy;
        private readonly int layer;
        private readonly Plane[] planes = new Plane[6];
        private bool captured;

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
                    stands.Add(key,stand = new Stand(name,material,layer));
                stand.Add(origin * matrix);
            }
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

            private readonly RenderParams settings;
            internal Stand(string name, Material material, int layer)
            {
                settings = new RenderParams(material) {
                    layer = layer, shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true, lightProbeUsage = LightProbeUsage.Off
                };
                var prefab = Resources.Load<GameObject>("Valley/Kits/"+name);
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
                    levels[i] = new Level(mesh,lods[i].screenRelativeTransitionHeight,casts);
                }
            }

            internal void Add(Matrix4x4 matrix)
            {
                Vector3 s = matrix.lossyScale;
                float extent = size*Mathf.Max(s.x,Mathf.Max(s.y,s.z));
                sites.Add((matrix,matrix.MultiplyPoint3x4(focus),extent));
                foreach(var level in levels) level.CacheBounds(matrix);
            }

            internal void Draw(Vector3 eye, float scale, Plane[]? planes)
            {
                for(int i=0;i<sites.Count;i++)
                {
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
            private readonly Matrix4x4[] poses = new Matrix4x4[Capacity];
            internal readonly float threshold;
            private int count;
            private Bounds bounds;
            private readonly bool casts;
            private readonly List<Bounds> boxes = new();

            internal Level(Mesh mesh, float ratio, bool casts)
            {
                this.mesh = mesh;
                this.casts = casts;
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
                boxes.Add(new Bounds(matrix.MultiplyPoint3x4(b.center),2*e+Vector3.one*.32f));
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
}
