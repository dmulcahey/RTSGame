#nullable enable
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    // Only the fixed opaque shell participates. No scene, glass, tenants,
    // changing stock, lamps or ground. Reuse the same local field at both
    // public sites, on authored maps and on newly rolled surveys.
    internal static class ArcadeSkyBake
    {
        private const string Path = "Assets/Resources/" + RidgeCourtSky.Resource + ".asset";
        private const GraphicsFormat Format = GraphicsFormat.R8G8B8A8_UNorm;

        // Equal solid angle over the sky. The azimuthal pairs cancel exactly
        // on a complete ring. Stagger rings to avoid spokes through the doors.
        private static Vector3[] Directions()
        {
            const int rings=8, rays=12;
            var result=new Vector3[rings*rays];
            for(int j=0;j<rings;j++)
            {
                float y=(j+.5f)/rings, r=Mathf.Sqrt(1-y*y);
                for(int i=0;i<rays;i++)
                {
                    float a=2*Mathf.PI*(i+j*.618034f)/rays;
                    result[j*rays+i]=new Vector3(Mathf.Cos(a)*r,y,Mathf.Sin(a)*r);
                }
            }
            return result;
        }

        // R is the covered fraction of the upper hemisphere. G is the
        // cosine-weighted loss for an up-facing surface. B,A store the
        // signed horizontal components of that first moment, zero at 128.
        private static Color32[] Bake(Mesh shell,Vector3Int grid)
        {
            var owner=new GameObject("Public sky bake") { hideFlags=HideFlags.HideAndDontSave };
            bool backfaces=Physics.queriesHitBackfaces;
            try
            {
                var surface=owner.AddComponent<MeshCollider>();
                surface.sharedMesh=shell;
                Physics.queriesHitBackfaces=true;
                var bounds=shell.bounds;
                var sky=Directions();
                float span=2*(bounds.size.magnitude+RidgeCourtSky.Step);
                var data=new Color32[grid.x*grid.y*grid.z];
                int ordinal=0;
                for(int z=0;z<grid.z;z++)
                for(int y=0;y<grid.y;y++)
                for(int x=0;x<grid.x;x++)
                {
                    var p=RidgeCourtSky.Point(bounds,grid,x,y,z);
                    int hits=0;
                    Vector3 sum=default;
                    // Taper only the exterior halo. The complete interior and
                    // both entries keep their measured response up to the wall.
                    float fade=RidgeCourtSky.Fade(bounds,p);
                    if(p.y<bounds.max.y && fade>0)
                        foreach(var direction in sky)
                            if(surface.Raycast(new Ray(p,direction),out _,span))
                            { hits++; sum+=direction; }
                    float scale=fade/sky.Length;
                    sum*=2*scale;
                    static byte Code(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v),0,255);
                    data[ordinal++]=new Color32(Code(255*hits*scale),Code(255*sum.y),
                        Code(128+127*sum.x),Code(128+127*sum.z));
                }
                return data;
            }
            finally
            {
                Physics.queriesHitBackfaces=backfaces;
                Object.DestroyImmediate(owner);
            }
        }

        internal static void Prepare()
        {
            var mesh=Resources.Load<Mesh>("Valley/Kits/"+RidgeCourtPlan.Arcade+"_LOD0");
            if(!mesh) throw new InvalidOperationException("Missing public arcade shell.");
            var grid=RidgeCourtSky.Grid(mesh.bounds);
            var values=Bake(mesh,grid);
            var cached=AssetDatabase.LoadAssetAtPath<Texture3D>(Path);
            if(cached && cached.graphicsFormat==Format && cached.width==grid.x &&
               cached.height==grid.y && cached.depth==grid.z && cached.mipmapCount==1 &&
               cached.wrapMode==TextureWrapMode.Clamp && cached.filterMode==FilterMode.Bilinear &&
               cached.isReadable && Same(cached,values)) return;

            var texture=new Texture3D(grid.x,grid.y,grid.z,Format,TextureCreationFlags.None)
            {
                name=RidgeCourtSky.Resource, filterMode=FilterMode.Bilinear, wrapMode=TextureWrapMode.Clamp
            };
            texture.SetPixelData(values,0);
            texture.Apply(false,false);
            if(!cached) AssetDatabase.CreateAsset(texture,Path);
            else
            {
                EditorUtility.CopySerialized(texture,cached);
                EditorUtility.SetDirty(cached);
                Object.DestroyImmediate(texture);
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"Baked public arcade sky {grid.x}x{grid.y}x{grid.z}");
        }

        internal static void Verify()
        {
            bool backfaces=Physics.queriesHitBackfaces;
            Prepare();
            if(Physics.queriesHitBackfaces!=backfaces)
                throw new InvalidOperationException("The public sky bake changed backface queries.");
            var field=Resources.Load<Texture3D>(RidgeCourtSky.Resource);
            var mesh=Resources.Load<Mesh>("Valley/Kits/"+RidgeCourtPlan.Arcade+"_LOD0");
            var bounds=mesh.bounds;
            var grid=RidgeCourtSky.Grid(bounds);
            if(!field || field.width!=grid.x || field.height!=grid.y || field.depth!=grid.z ||
               field.graphicsFormat!=Format || field.wrapMode!=TextureWrapMode.Clamp ||
               field.filterMode!=FilterMode.Bilinear || field.mipmapCount!=1)
                throw new InvalidOperationException("Wrong public sky field.");
            var values=field.GetPixelData<Color32>(0);
            int covered=0,open=0;
            for(int z=0;z<grid.z;z++)
            for(int y=0;y<grid.y;y++)
            for(int x=0;x<grid.x;x++)
            {
                var v=values[x+grid.x*(y+grid.y*z)];
                if(x==0 || z==0 || x==grid.x-1 || z==grid.z-1 || y==grid.y-1)
                    if(v.r!=0 || v.g!=0 || v.b!=128 || v.a!=128)
                        throw new InvalidOperationException("Sky field leaks at the exterior or above the shell.");
                if(y==1 && v.g>127) covered++;
                if(y==1 && v.g==0) open++;
            }
            if(covered==0 || open==0)
                throw new InvalidOperationException("Missing sheltered or open sky samples.");
            var reference=Resources.Load<GameObject>("Valley/Kits/"+RidgeCourtPlan.Arcade);
            var root=new GameObject("Public field poses");
            try
            {
                foreach(int facing in new[]{1,-1})
                {
                    var room=Object.Instantiate(reference,root.transform);
                    room.name=RidgeCourtPlan.Arcade;
                    room.transform.localPosition=new Vector3(facing*40,2,15);
                    room.transform.localRotation=Quaternion.Euler(0,facing<0 ? 180 : 0,0);
                    room.transform.localScale=new Vector3(1.25f,.85f,1.2f);
                    var level=room.GetComponent<LODGroup>().GetLODs()[0].renderers[0];
                    if(level.GetComponent<MeshFilter>().sharedMesh!=mesh)
                        throw new InvalidOperationException("Public light source disagrees with the installed arcade.");
                    var frame=RidgeCourtSky.Frame(level.transform,field,level.bounds.center.y);
                    var point=RidgeCourtSky.Point(bounds,grid,2,3,5);
                    var world=level.transform.TransformPoint(point);
                    var measured=Vector3.Scale(world-level.bounds.center,(Vector3)frame)+Vector3.one*.5f;
                    var expected=new Vector3(2.5f/grid.x,3.5f/grid.y,5.5f/grid.z);
                    if((measured-expected).sqrMagnitude>1e-9f)
                        throw new InvalidOperationException("Street rotation, scale or field sample origin drifted.");
                }
                // Exercise the actual public binding before the first survey,
                // on a repeated frame, on an empty map and after disposal.
                var fieldId=Shader.PropertyToID("_ArcadeSky");
                var frameId=Shader.PropertyToID("_ArcadeFrame");
                using(var weather=new RidgeWeather())
                {
                    weather.BindCourts(root.transform);
                    weather.BindCourts(root.transform);
                    var frames=Shader.GetGlobalVectorArray(frameId);
                    if(Shader.GetGlobalTexture(fieldId)!=field || frames.Length!=2 ||
                       !(frames[0].x>0 && frames[1].x<0 && frames[0].y==frames[1].y))
                        throw new InvalidOperationException("Wrong public sky bindings.");
                    weather.BindCourts(null);
                    if(Shader.GetGlobalTexture(fieldId) || Array.Exists(Shader.GetGlobalVectorArray(frameId),f=>f!=Vector4.zero))
                        throw new InvalidOperationException("An empty map kept the public sky field.");
                    weather.BindCourts(root.transform);
                }
                if(Shader.GetGlobalTexture(fieldId) || Array.Exists(Shader.GetGlobalVectorArray(frameId),f=>f!=Vector4.zero))
                    throw new InvalidOperationException("The retired scene kept the public sky field.");
            }
            finally { Object.DestroyImmediate(root); }
            Debug.Log($"PUBLIC SKY floor sheltered={covered} open={open} bytes={values.Length*4}");
        }

        private static bool Same(Texture3D field,Color32[] expected)
        {
            var actual=field.GetPixelData<Color32>(0);
            if(actual.Length!=expected.Length) return false;
            for(int i=0;i<actual.Length;i++)
            {
                var a=actual[i];
                var b=expected[i];
                if(a.r!=b.r || a.g!=b.g || a.b!=b.b || a.a!=b.a) return false;
            }
            return true;
        }
    }
}
