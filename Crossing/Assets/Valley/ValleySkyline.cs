#nullable enable
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        // HighCity and the divide's cirque share an authored radius. Wider
        // surveys translate each side outwards without stretching the city.
        private static float DivideExtension(RidgeMap? survey) =>
            (FlankLimit(survey)-EstuaryFlank)/1000f;

        internal sealed class SkylineSites
        {
            private readonly List<(Transform root,Mesh authored)> districts = new();

            internal void Add(Transform root,Mesh authored) => districts.Add((root,authored));

            internal SkylineFootprints Place(RidgeMap survey)
            {
                var footprints=new SkylineFootprints();
                foreach (var (root,authored) in districts)
                {
                    // Both render layers live below this root. Always rebase
                    // from native bounds so changing surveys cannot drift.
                    float dx=footprints.Add(survey,authored);
                    root.localPosition=new Vector3(dx,0,0);
                }
                return footprints;
            }
        }

        // The split vertices of each HighCity terrace form a twelve-sided
        // horizontal fan. Use the native rim and elevation, including both
        // ends of the high walk. The smaller drums have at most nine sides.
        // Only inspect the first tier, once at placement, never per camera.
        internal sealed class SkylineFootprints : IReadOnlyList<Rect>
        {
            private const int RimSides=12;
            private readonly List<Rect> lots=new();
            private readonly List<(Vector3 Centre,Vector2 Radius)> terraces=new();
            private readonly List<(float X,float Deck,float First,float Last,float Width)> walks=new();
            public int Count => lots.Count;
            public Rect this[int index] => lots[index];
            public List<Rect>.Enumerator GetEnumerator() => lots.GetEnumerator();
            IEnumerator<Rect> IEnumerable<Rect>.GetEnumerator() => GetEnumerator();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

            internal float Add(RidgeMap survey,Mesh mesh)
            {
                var b=mesh.bounds;
                if (!mesh.isReadable || mesh.subMeshCount!=1 ||
                    b.min.x<EstuaryFlank/1000f && b.max.x> -EstuaryFlank/1000f)
                    throw new InvalidDataException("Invalid native skyline footing: "+mesh.name);
                float dx=Mathf.Sign(b.center.x)*DivideExtension(survey);
                if (Mathf.Abs(b.center.x+dx)-b.extents.x<=survey.Margin*.001f)
                    throw new InvalidDataException("Skyline overlaps the survey: "+mesh.name);
                var vertices=mesh.vertices;
                var triangles=mesh.triangles;
                var fans=new Dictionary<Vector3,(int Count,Vector2 Radius)>();
                void Corner(Vector3 centre,Vector3 end)
                {
                    fans.TryGetValue(centre,out var fan);
                    var span=new Vector2(Mathf.Abs(end.x-centre.x),Mathf.Abs(end.z-centre.z));
                    fans[centre]=(fan.Count+1,Vector2.Max(fan.Radius,span));
                }
                for(int i=0;i<triangles.Length;i+=3)
                {
                    var a=vertices[triangles[i]];
                    var c=vertices[triangles[i+1]];
                    var d=vertices[triangles[i+2]];
                    if(Mathf.Abs(c.y-a.y)>.001f || Mathf.Abs(d.y-a.y)>.001f) continue;
                    Corner(a,c); Corner(c,d); Corner(d,a);
                }
                int first=terraces.Count;
                foreach(var pair in fans)
                {
                    if(pair.Value.Count!=RimSides) continue;
                    var r=pair.Value.Radius;
                    if(Mathf.Min(r.x,r.y)<DividePitch) throw new InvalidDataException("Degenerate skyline rim");
                    var p=pair.Key+Vector3.right*dx;
                    // Only the arcade has terminal platforms at a common
                    // elevation and station. Keep the open notch between them.
                    for(int j=first;j<terraces.Count;j++)
                    {
                        var (q,s)=terraces[j];
                        if(Mathf.Abs(p.x-q.x)>.001f || Mathf.Abs(p.y-q.y)>.001f) continue;
                        walks.Add((p.x,p.y,Mathf.Min(p.z,q.z),Mathf.Max(p.z,q.z),Mathf.Min(r.x,s.x)));
                    }
                    terraces.Add((p,r));
                }
                if(terraces.Count==first) throw new InvalidDataException("Missing skyline terraces: "+mesh.name);
                lots.Add(Rect.MinMaxRect(b.min.x+dx,b.min.z,b.max.x+dx,b.max.z));
                return dx;
            }

            // Raise broken buttresses into the backs of the terraces. The
            // lower courts face the water, with spurs merging behind them
            // and a steep eroded apron on the front. Work only on existing
            // divide vertices within the public, tree-free district bounds.
            internal float Headland(float x,float z,float h,float phase,float reserve,
                float shelf,float detail,ref float woods,ref float fines)
            {
                float inside=0;
                foreach(var lot in lots)
                    if(x>lot.xMin && x<lot.xMax && z>lot.yMin && z<lot.yMax)
                        inside=Mathf.Min(Mathf.Min(x-lot.xMin,lot.xMax-x),Mathf.Min(z-lot.yMin,lot.yMax-z));
                if(inside<=0 || Mathf.Abs(reserve)<=28) return h;
                float joint=Mathf.PerlinNoise(phase+.024f*x-.011f*z,47+.015f*z+.008f*x);
                float seam=Mathf.PerlinNoise(19+.048f*z+.023f*x,phase+.014f*x-.019f*z);
                float bed=Smooth(.25f,.75f,.54f*joint+.31f*shelf+.15f*detail);
                float cleft=1-Smooth(.02f,.33f,Mathf.Abs(2*seam-1));
                float support=h,ceiling=float.PositiveInfinity,weight=0;
                foreach(var (p,r) in terraces)
                {
                    float away=(x-p.x)*Mathf.Sign(p.x);
                    float transverse=z-p.z;
                    if(Mathf.Abs(away)>5*r.x || Mathf.Abs(transverse)>4*r.y) continue;
                    float u=away/r.x,v=Mathf.Abs(transverse)/r.y;
                    float front=Smooth(.04f,.62f,-u);
                    float rear=Smooth(.26f,1.61f,u);
                    float end=Smooth(.57f,1.21f,v);
                    // The terraces are cut into a common rock mass. Keep
                    // the native top and the descending outer row exposed.
                    float bench=p.y-2-18*front;
                    float rim=Mathf.Sqrt(u*u+v*v);
                    float relief=Smooth(.53f,1.33f,rim);
                    float crag=rear*(8+25*bed)+(1-front)*end*(3+11*bed)-cleft*(3+8*end);
                    float cap=bench+relief*crag;
                    ceiling=Mathf.Min(ceiling,cap+Smooth(1.16f,2.05f,rim)*p.y);
                    float run=Mathf.Max(0,Mathf.Abs(away)-r.x*(1+.64f*rear));
                    float across=Mathf.Max(0,Mathf.Abs(transverse+away*(joint-.5f))-r.y);
                    float apron=Mathf.Sqrt(run*run+across*across);
                    float slope=Smooth(6,42,apron);
                    support=Mathf.Max(support,cap-apron*(.46f+.24f*front)-
                        slope*(17*cleft+7*(1-bed)));
                    weight=Mathf.Max(weight,1-Smooth(23,86,apron));
                }
                foreach(var (station,deck,first,last,radius) in walks)
                {
                    float along=Mathf.Min(z-first,last-z);
                    float throat=Smooth(.62f*radius,1.65f*radius,along)*
                        (1-Smooth(.45f*radius,1.65f*radius,Mathf.Abs(x-station)));
                    // Even a high natural saddle must leave daylight below
                    // the soffit. Reach both ends without cutting the piers.
                    ceiling=Mathf.Min(ceiling,Mathf.Lerp(support,deck-radius,throat));
                    weight=Mathf.Max(weight,throat);
                }
                // Finish the blend before the closest lower court, just
                // over four divide pitches inside the western footprint.
                weight*=Smooth(0,4*DividePitch,inside)*Smooth(28,62,Mathf.Abs(reserve));
                if(weight<=0) return h;
                float moss=Mathf.Clamp01(.31f+joint*.67f-.55f*bed+.31f*cleft);
                woods=Mathf.Lerp(woods,moss,weight);
                fines=Mathf.Lerp(fines,.22f+.57f*seam+.16f*bed,weight);
                return BlendHeight(h,Mathf.Min(support,ceiling),weight);
            }
        }

        // Public geography in basin coordinates. Each side is one static batch per
        // camera. The main and reflected views use disjoint layers, so a mirror
        // never changes the main camera's LOD or draws the full district as well.
        internal static SkylineSites Skylines(Transform basin, Material alloy, int mainLayer, int reflectionOnlyLayer)
        {
            const string folder = "Valley/Horizons/";
            if ((uint)mainLayer >= 32 || (uint)reflectionOnlyLayer >= 32 || mainLayer == reflectionOnlyLayer)
                throw new InvalidDataException("Expected separate skyline and reflection layers");
            var policy = new RidgeLod.Catalogue(Resources.Load<TextAsset>(folder + "HorizonLod").text);
            if (policy.Maximum != RidgeLod.Maximum)
                throw new InvalidDataException("Skyline and kit LOD limits disagree");

            var sites = new SkylineSites();
            foreach (string district in policy.Names)
            {
                var profile = policy.For(district);
                if (profile.Pixels)
                    throw new InvalidDataException("Use a relative skyline profile for " + district);
                var root = new GameObject(district) { layer = mainLayer };
                root.transform.SetParent(basin, false);
                var group = root.AddComponent<LODGroup>();
                var levels = new LOD[profile.Count];
                Mesh authored = null!;
                for (int i = 0; i < levels.Length; i++)
                {
                    string key = district + "_LOD" + i;
                    var mesh = Resources.Load<Mesh>(folder + key);
                    if (!mesh || mesh.subMeshCount != 1)
                        throw new InvalidDataException("Expected one skyline mesh for " + key);
                    var surface = Attach(root.transform, mesh, mainLayer);
                    levels[i] = new LOD(profile.thresholds[i], new Renderer[] { surface });
                    if (i == profile.reflection)
                        Attach(root.transform, mesh, reflectionOnlyLayer);
                    if (i == 0) authored = mesh;
                }
                group.SetLODs(levels);
                // Use the projected vertical extent. The long, low skirts
                // along the valley would otherwise keep the near tier live.
                group.localReferencePoint = authored.bounds.center;
                group.size = authored.bounds.size.y;
                sites.Add(root.transform,authored);
            }
            return sites;

            MeshRenderer Attach(Transform parent, Mesh mesh, int layer)
            {
                var child = new GameObject(mesh.name) { layer = layer };
                child.transform.SetParent(parent, false);
                child.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = child.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = alloy;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                return renderer;
            }
        }
    }
}
