#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace Crossing.Editor
{
    // One-off, lossless partition of the two existing CampusShoe masters.
    // Leave the input prefab, its LODs, GUIDs and material untouched.
    public static class RidgeBogieTransfer
    {
        private const string Kits="Assets/Valley/Resources/Valley/Kits/";
        private const string Key="CampusBogie", Source="CampusShoe";
        private const string Path=Kits+Key+".prefab";
        private static string Part(int level,bool track)=>(track?"CampusTrack":"CampusArm")+"_LOD"+level;
        private static string FileName(int level,bool track)=>Kits+Part(level,track)+".asset";
        private static void Need(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("CampusBogie transfer: "+reason);
        }

        // The original author placed the first bearing drum immediately
        // after the lower housing. Use that actual cap centre as kingpin
        // and reject unexpected topology instead of reassigning faces.
        private sealed class Level
        {
            internal readonly Mesh Input;
            internal readonly int Split;
            internal readonly Vector3 Pin;
            private readonly Vector3[] vertices,normals;
            private readonly Color32[] colors;
            private readonly List<Vector4> uv=new();
            private readonly int[] triangles;

            internal Level(int lod)
            {
                Input=AssetDatabase.LoadAssetAtPath<Mesh>(Kits+Source+"_LOD"+lod+".asset");
                RidgeKitTransfer.RequireObject(Input,Source);
                Need(Input.isReadable && Input.subMeshCount==1 &&
                     Input.GetTopology(0)==MeshTopology.Triangles &&
                     Input.GetVertexAttributeDimension(VertexAttribute.TexCoord0)==4,"source LOD"+lod);
                vertices=Input.vertices;
                normals=Input.normals;
                colors=Input.colors32;
                Input.GetUVs(0,uv);
                triangles=Input.triangles;
                Need(normals.Length==vertices.Length && colors.Length==vertices.Length &&
                     uv.Count==vertices.Length && triangles.Length>0,"original vertex streams");
                Split=Array.FindIndex(vertices,p=>(p-new Vector3(-.32f,1.57f,0)).sqrMagnitude<1e-8f);
                Need(Split>0 && Split+1<vertices.Length && normals[Split]==Vector3.down &&
                     normals[Split+1]==Vector3.up && Mathf.Abs(vertices[Split+1].y-1.83f)<.0001f,"bearing identity");
                Pin=vertices[Split];
                for(int i=0;i<vertices.Length;i++)
                    Need(i<Split ? vertices[i].y<=1.596f : vertices[i].y>=1.56f,"unsplit suspension or tread");
                for(int j=0;j<triangles.Length;j+=3)
                {
                    bool track=triangles[j]<Split;
                    Need((triangles[j+1]<Split)==track && (triangles[j+2]<Split)==track,"triangle crosses bearing");
                }
            }

            private int[] Indices(bool track)
            {
                int offset=track?0:Split;
                var result=new List<int>();
                foreach(int index in triangles)if((index<Split)==track)result.Add(index-offset);
                Need(result.Count>0 && result.Count%3==0,"empty half");
                return result.ToArray();
            }

            internal Mesh Save(int lod,bool track)
            {
                int start=track?0:Split,count=track?Split:vertices.Length-Split;
                var mesh=new Mesh{name=Part(lod,track)};
                mesh.SetVertices(vertices,start,count);
                mesh.SetNormals(normals,start,count);
                mesh.SetColors(colors,start,count);
                mesh.SetUVs(0,uv,start,count);
                mesh.SetTriangles(Indices(track),0,true);
                mesh.UploadMeshData(false);
                string path=FileName(lod,track);
                AssetDatabase.CreateAsset(mesh,path);
                Need(AssetDatabase.GetAssetPath(mesh)==path,"failed saving "+path);
                return mesh;
            }

            internal void Match(Mesh output,int lod,bool track)
            {
                int start=track?0:Split,count=track?Split:vertices.Length-Split;
                RidgeKitTransfer.RequireObject(output,Part(lod,track));
                Need(output.name==Part(lod,track) && output.isReadable &&
                    output.vertexCount==count && AssetDatabase.GetAssetPath(output)==FileName(lod,track),
                    "wrong mesh "+Part(lod,track));
                var v=output.vertices;var n=output.normals;var c=output.colors32;
                var tex=new List<Vector4>();output.GetUVs(0,tex);
                Need(n.Length==count && c.Length==count && tex.Count==count &&
                    output.GetVertexAttributeDimension(VertexAttribute.TexCoord0)==4,"missing stream");
                for(int i=0;i<count;i++)
                    Need(vertices[start+i].Equals(v[i]) && normals[start+i].Equals(n[i]) &&
                        colors[start+i].Equals(c[i]) && uv[start+i].Equals(tex[i]),"changed source vertex");
                var expected=Indices(track);var actual=output.triangles;
                Need(actual.Length==expected.Length,"lost triangles");
                for(int j=0;j<actual.Length;j++)Need(actual[j]==expected[j],"changed face winding");
                Debug.Log($"BOGIE LINK {output.name} vertices={count} triangles={actual.Length/3} pin={Pin:F4}");
            }
        }

        public static void Export()=>Process(true);
        public static void Verify()=>Process(false);

        private static void Process(bool export)
        {
            var source=AssetDatabase.LoadAssetAtPath<GameObject>(Kits+Source+".prefab");
            RidgeKitTransfer.RequireObject(source,Source);
            var group=source.GetComponent<LODGroup>();
            RidgeKitTransfer.RequireObject(group,"source LODs");
            Need(group.lodCount==2,"source LODs");
            RidgeKitTransfer.CheckRigidRenderers(source,group.lodCount);
            var old=group.GetLODs();
            var data=new[]{new Level(0),new Level(1)};
            Need(data[0].Pin==data[1].Pin,"LOD kingpin mismatch");
            for(int i=0;i<data.Length;i++)
                Need(old[i].renderers.Length==1 &&
                    old[i].renderers[0].GetComponent<MeshFilter>().sharedMesh==data[i].Input,"source prefab changed");
            if(export && !AssetDatabase.LoadAssetAtPath<GameObject>(Path))
            {
                void Reserve(string path)=>Need(!File.Exists(path) && !File.Exists(path+".meta") &&
                    !AssetDatabase.LoadMainAssetAtPath(path),"refusing to overwrite "+path);
                Reserve(Path);
                for(int i=0;i<data.Length;i++){Reserve(FileName(i,false));Reserve(FileName(i,true));}
                Build(data,old);
                AssetDatabase.SaveAssets();
                AssetDatabase.ImportAsset(Path,ImportAssetOptions.ForceSynchronousImport);
            }
            Inspect(data,old);
            Debug.Log("BOGIE TRANSFER PASS original=CampusShoe rigid=CampusBogie LODs=2 meshes=4");
        }

        private static void Build(Level[] data,LOD[] old)
        {
            var root=new GameObject(Key){layer=8};
            try
            {
                var steering=new GameObject("Steering"){layer=8}.transform;
                steering.SetParent(root.transform,false);
                steering.localPosition=data[0].Pin;
                var levels=new LOD[data.Length];
                for(int i=0;i<data.Length;i++)
                {
                    var previous=old[i].renderers[0];
                    Renderer Add(bool track)
                    {
                        var go=new GameObject(Part(i,track)){layer=8};
                        go.transform.SetParent(track?steering:root.transform,false);
                        if(track)go.transform.localPosition=-steering.localPosition;
                        go.AddComponent<MeshFilter>().sharedMesh=data[i].Save(i,track);
                        var r=go.AddComponent<MeshRenderer>();
                        r.sharedMaterial=previous.sharedMaterial;
                        r.shadowCastingMode=previous.shadowCastingMode;
                        r.receiveShadows=previous.receiveShadows;
                        r.reflectionProbeUsage=previous.reflectionProbeUsage;
                        r.lightProbeUsage=previous.lightProbeUsage;
                        return r;
                    }
                    levels[i]=new LOD(old[i].screenRelativeTransitionHeight,new[]{Add(false),Add(true)});
                }
                var group=root.AddComponent<LODGroup>();
                group.SetLODs(levels);
                group.RecalculateBounds();
                RidgeKitTransfer.CheckRigidRenderers(root,levels.Length*2);
                PrefabUtility.SaveAsPrefabAsset(root,Path,out bool ok);
                Need(ok,"failed saving "+Path);
            }
            finally{Object.DestroyImmediate(root);}
        }

        private static void Inspect(Level[] data,LOD[] old)
        {
            var root=PrefabUtility.LoadPrefabContents(Path);
            try
            {
                var group=root.GetComponent<LODGroup>();
                var pin=root.transform.Find("Steering");
                RidgeKitTransfer.RequireObject(group,"reopened LODs");
                RidgeKitTransfer.RequireObject(pin,"steering pivot");
                RidgeKitTransfer.CheckRigidRenderers(root,old.Length*2);
                Need(root.layer==8 && group.lodCount==old.Length &&
                    pin.localPosition==data[0].Pin && pin.localRotation==Quaternion.identity &&
                    pin.localScale==Vector3.one && root.GetComponentsInChildren<MeshRenderer>(true).Length==4,
                    "reopened hierarchy");
                var lods=group.GetLODs();
                for(int i=0;i<lods.Length;i++)
                {
                    var prior=old[i].renderers[0];
                    Need(lods[i].renderers.Length==2 &&
                        Mathf.Approximately(lods[i].screenRelativeTransitionHeight,old[i].screenRelativeTransitionHeight),
                        "reopened LOD"+i);
                    for(int j=0;j<2;j++)
                    {
                        bool track=j==1;
                        var r=lods[i].renderers[j];
                        RidgeKitTransfer.RequireObject(r,Part(i,track));
                        Need(r.name==Part(i,track) && r.gameObject.layer==8 &&
                            r.transform.parent==(track?pin:root.transform) &&
                            r.transform.localPosition==(track?-pin.localPosition:Vector3.zero) &&
                            r.transform.localRotation==Quaternion.identity && r.transform.localScale==Vector3.one &&
                            r.sharedMaterial==prior.sharedMaterial && r.shadowCastingMode==prior.shadowCastingMode &&
                            r.receiveShadows==prior.receiveShadows && r.lightProbeUsage==prior.lightProbeUsage &&
                            r.reflectionProbeUsage==prior.reflectionProbeUsage,"reopened "+Part(i,track));
                        data[i].Match(r.GetComponent<MeshFilter>().sharedMesh,i,track);
                    }
                }
            }
            finally{PrefabUtility.UnloadPrefabContents(root);}
        }
    }
}
#endif
