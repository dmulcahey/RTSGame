#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    // The instancer consumes Mesh assets directly. Never generate prefabs
    // or assign a material per walker. Export only into empty destinations.
    public static class RidgeWalkerTransfer
    {
        private const string Folder = "Assets/Valley/Resources/Valley/Kits";
        private static void Check(bool value,string problem)
        {
            if (!value) throw new InvalidOperationException("Ridge walker transfer: "+problem);
        }

        public static void Export() => Process(true);
        public static void Verify() => Process(false);

        private static void Process(bool export)
        {
            Check(AssetDatabase.IsValidFolder(Folder),"missing kit folder");
            if (export)
                Check(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode,
                    "isolated batch required");
            var inventory = new List<(bool shore,int lod,string path)>();
            var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (bool shore in new[]{false,true})
            for(int lod=0;lod<3;lod++)
            {
                string key=WalkerFactory.RidgeName(shore,lod);
                string path=Folder+"/"+key+".asset";
                Check(Path.GetFileName(key)==key && !key.Contains("..") && distinct.Add(key),key);
                inventory.Add((shore,lod,path));
                if (!export) continue;
                Check(!File.Exists(path) && !File.Exists(path+".meta") &&
                      !AssetDatabase.LoadMainAssetAtPath(path) && !Resources.Load<Mesh>("Valley/Kits/"+key),
                      "refusing existing master "+path);
            }
            if (export) Create(inventory);

            var identifiers = new HashSet<string>();
            int previous=0;
            foreach(var (shore,lod,path) in inventory)
            {
                var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                var loaded=WalkerFactory.Ridge(shore,lod);
                string guid=AssetDatabase.AssetPathToGUID(path);
                if (mesh == null || loaded == null)
                    throw new InvalidOperationException("Missing shared walker mesh at "+path);
                Check(!string.IsNullOrEmpty(guid) && identifiers.Add(guid) &&
                    AssetDatabase.GUIDToAssetPath(guid)==path &&
                    loaded==mesh && WalkerFactory.Ridge(shore,lod)==loaded,
                    "shared resource identity "+path);
                Inspect(mesh,shore,lod);
                int faces=(int)(mesh.GetIndexCount(0)/3);
                Check(lod==0 || faces<previous,"nondecreasing face count "+path);
                previous=faces;
                Debug.Log($"WALKER LINK {mesh.name} guid={guid} vertices={mesh.vertexCount} triangles={faces} bounds={mesh.bounds.size:F4} footprint=4 clips=2 centre=1");
            }
            Debug.Log($"WALKER TRANSFER PASS mode={(export?"export":"verify")} native={identifiers.Count}");
        }

        private static void Create(List<(bool shore,int lod,string path)> inventory)
        {
            var pending=new List<Mesh>();
            try
            {
                // Validate all generated streams before the first write.
                foreach(var (shore,lod,_) in inventory)
                {
                    var mesh=RidgeWalkerGeometry.Take(shore,lod);
                    pending.Add(mesh);
                    Inspect(mesh,shore,lod);
                }
                for(int i=0;i<pending.Count;i++)
                {
                    string path=inventory[i].path;
                    Check(!File.Exists(path) && !File.Exists(path+".meta"),"occupied "+path);
                    AssetDatabase.CreateAsset(pending[i],path);
                    Check(AssetDatabase.GetAssetPath(pending[i])==path,"creation "+path);
                    AssetDatabase.SaveAssetIfDirty(pending[i]);
                    AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
                }
            }
            finally
            {
                foreach (Mesh mesh in pending)
                    if (mesh && !EditorUtility.IsPersistent(mesh)) Object.DestroyImmediate(mesh);
            }
        }

        private static void Inspect(Mesh mesh,bool shore,int lod)
        {
            string key = WalkerFactory.RidgeName(shore,lod);
            if (mesh == null) throw new InvalidOperationException("Missing walker geometry "+key);
            Check(mesh.isReadable && mesh.name==key && mesh.vertexCount>0 &&
                mesh.subMeshCount==1 && mesh.GetTopology(0)==MeshTopology.Triangles &&
                mesh.GetIndexCount(0)>0 && mesh.GetIndexCount(0)%3==0,"geometry "+key);
            Check(mesh.bounds.center==new Vector3(0,.65f,0) &&
                  mesh.bounds.size==new Vector3(1.14f,1.42f,1.94f),"swept envelope "+key);
            var p=mesh.vertices;
            var n=mesh.normals;
            var c=mesh.colors;
            Check(n.Length==p.Length && c.Length==p.Length,"missing surface "+key);
            var channel = new List<Vector4>();
            var rig = new List<Vector4>();
            int jointMask=0, feet=0, clips=0;
            bool centre=false;
            float nose=0, crest=0;
            for(int i=0;i<3;i++)
            {
                var stream=i==0?rig:channel;
                mesh.GetUVs(i,stream);
                Check(stream.Count==p.Length &&
                    mesh.GetVertexAttributeDimension((VertexAttribute)((int)VertexAttribute.TexCoord0+i))==4,
                    "four-component UV"+i+" "+key);
                foreach(var item in stream)
                    if(!float.IsFinite(item.sqrMagnitude)) throw new InvalidOperationException("Invalid stream "+key);
            }
            for(int i=0;i<p.Length;i++)
            {
                Vector3 v=p[i];
                Vector4 j=rig[i];
                if (!mesh.bounds.Contains(v) || !float.IsFinite(v.sqrMagnitude) ||
                    !float.IsFinite(n[i].sqrMagnitude) || !float.IsFinite(c[i].r+c[i].g+c[i].b+c[i].a) ||
                    j.w!=lod || j.x!=(int)j.x || j.x<0 || j.x>6 ||
                    (j.x>=2 && (Mathf.Abs(j.y)!=1 || Mathf.Abs(j.z)!=1)))
                    throw new InvalidOperationException($"Invalid {key} vertex {i} {v:F5} joint {j}");
                jointMask|=1<<(int)j.x;
                if (Mathf.Abs(v.y)<.0001f && (lod==2 || j.x==4))
                    feet |= 1<<((v.x<0?1:0)+(v.z<0?2:0));
                if (j.x==0 && Mathf.Abs(v.y-1.081f)<.00001f &&
                    Mathf.Abs(Mathf.Abs(v.x)-.191f)<.00001f && Mathf.Abs(v.z+.152f)<.043f)
                    clips|= v.x<0?1:2;
                if (j.x==0 && Mathf.Abs(v.y-1.0565f)<.00001f && Mathf.Abs(v.x)<.1f)
                    centre=true;
                if (v.z>.12f)
                {
                    nose=Mathf.Max(nose,v.z);
                    crest=Mathf.Max(crest,v.y);
                }
                if (j.x==1 && v.y>1.08f)
                {
                    // Maximum idle turn and zero turn. Retain space between
                    // the head and the fixed forward armour or loaded tray.
                    for(int side=-1;side<=1;side++)
                    {
                        float a=side*.166f;
                        float x=v.x*Mathf.Cos(a)-(v.z-.307f)*Mathf.Sin(a);
                        float z=.307f+v.x*Mathf.Sin(a)+(v.z-.307f)*Mathf.Cos(a);
                        if (z<.074f || (z<=.24f && Mathf.Abs(x)>.26f) || v.y>1.28f)
                            throw new InvalidOperationException($"Equipment clearance {key} at {v:F4}");
                    }
                }
            }
            Check(jointMask==(lod==0 ? 127 : lod==1 ? 31 : 1),"missing rigid joint "+key);
            Check(feet==15 && clips==3 && centre,"missing foot or load interface "+key);
            Check(shore ? nose>.705f && crest<1.18f : nose<.705f && crest>1.18f,
                $"faction profile {key} nose={nose:F4} crest={crest:F4}");
        }
    }
}
#endif
