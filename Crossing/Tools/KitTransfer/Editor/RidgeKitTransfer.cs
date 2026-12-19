#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing.Editor
{
    // Run in an isolated authoring project. The resulting prefabs and meshes
    // are ordinary editable Unity assets with shared materials and LODs.
    public static class RidgeKitTransfer
    {
        private const string Valley = "Assets/Valley/Resources/Valley/";
        private const string Folder = Valley + "Kits/";
        private const int MovingLayer = 8;

        internal sealed class Family
        {
            public readonly string[] Keys;
            public readonly Func<string,int,Mesh> Take;
            public readonly Func<string,(string name, Vector3 point)[]> Sockets;
            public readonly float[] Cut;
            // A separately glazed assembly can share one projected LOD size.
            internal Action<string,LODGroup>? Align { get; set; }
            public Family(string[] keys, Func<string,int,Mesh> take,
                Func<string,(string name, Vector3 point)[]> sockets,
                float close, float medium, float far)
            {
                Keys=keys; Take=take; Sockets=sockets;
                Cut=new[]{close,medium,far};
            }
        }

        private static readonly Family[] Families = {
            new(RidgeBodyGeometry.Keys,RidgeBodyGeometry.Take,RidgeBodyGeometry.Sockets,.08f,.008f,0),
            new(RidgeCombatGeometry.Keys,RidgeCombatGeometry.Take,RidgeCombatGeometry.Sockets,.085f,.008f,0),
            new(RidgeIndustrialGeometry.Keys,RidgeIndustrialGeometry.Take,RidgeIndustrialGeometry.Sockets,.10f,.025f,.002f),
            new(RidgeCourtGeometry.Keys,RidgeCourtGeometry.Take,RidgeCourtGeometry.Sockets,.085f,.025f,.004f)
                {Align=RidgeCourtGeometry.AlignMarket}
        };

        private static bool Clear(string key) => key.Contains("Glass",StringComparison.Ordinal);
        internal static string Asset(string key,int lod) => Folder+key+"_LOD"+lod+".asset";
        internal static string Prefab(string key) => Folder+key+".prefab";

        internal static void RequireObject(UnityEngine.Object value,string key)
        {
            if (!value) throw new InvalidOperationException("Missing kit object "+key);
        }

        private static void Check(bool good,string reason)
        {
            if(!good) throw new InvalidOperationException("Kit transfer: "+reason);
        }

        // These rigid kit masters contain only their declared equipment. An idle
        // figure must never ride a socket, even on an inactive or distant LOD.
        // Independently spawned game units have no part in this prefab inventory.
        internal static void CheckRigidRenderers(GameObject root, int expected)
        {
            var renderers=root.GetComponentsInChildren<Renderer>(true);
            var filters=root.GetComponentsInChildren<MeshFilter>(true);
            Check(renderers.Length==expected && filters.Length==expected,
                "unexpected attached geometry "+root.name);
            foreach(var renderer in renderers)
            {
                var filter=renderer.GetComponent<MeshFilter>();
                Check(renderer is MeshRenderer && filter && filter.sharedMesh &&
                    renderer.name==filter.sharedMesh.name && renderer.sharedMaterials.Length==1,
                    "unexpected renderer, mesh or material slots "+root.name+"/"+renderer.name);
            }
        }

        public static void Export() => Process(true,Families);
        public static void Verify() => Process(false,Families);

        internal static void Process(bool write,params Family[] families)
        {
            Material works=AssetDatabase.LoadAssetAtPath<Material>(Valley+"RidgeWorks.mat");
            Material glass=AssetDatabase.LoadAssetAtPath<Material>(Valley+"RidgeGlass.mat");
            RequireObject(works, nameof(works));
            RequireObject(glass, nameof(glass));
            Check(works!=glass && glass.renderQueue==3000,"invalid materials");
            Check(AssetDatabase.IsValidFolder(Valley+"Kits"),"missing Kits folder");
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Reserve(string path)
            {
                Check(paths.Add(path),"duplicate master "+path);
                if(write)
                    Check(!File.Exists(path) && !File.Exists(path+".meta") &&
                        !AssetDatabase.LoadMainAssetAtPath(path),"refusing to overwrite "+path);
            }
            foreach(var family in families)
            foreach(string key in family.Keys)
            {
                Check(!string.IsNullOrWhiteSpace(key) && Path.GetFileName(key)==key && !key.Contains(".."),key);
                Reserve(Prefab(key));
                for(int i=0;i<family.Cut.Length;i++) Reserve(Asset(key,i));
                var names=new HashSet<string>();
                foreach(var (n,p) in family.Sockets(key))
                    Check(!string.IsNullOrWhiteSpace(n) && names.Add(n) && !n.Contains("/") &&
                        float.IsFinite(p.sqrMagnitude),"invalid socket "+key+"/"+n);
            }
            if(write)
            {
                foreach(var family in families)
                foreach(string key in family.Keys)
                    Save(family,key,Clear(key)?glass:works);
                AssetDatabase.SaveAssets();
            }
            int masters=0, meshes=0;
            foreach(var family in families)
            foreach(string key in family.Keys)
            {
                if(write) AssetDatabase.ImportAsset(Prefab(key),ImportAssetOptions.ForceSynchronousImport);
                Inspect(family,key,Clear(key)?glass:works);
                masters++; meshes+=family.Cut.Length;
            }
            Debug.Log($"KIT TRANSFER PASS mode={(write?"export":"verify")} prefabs={masters} meshes={meshes}");
        }

        private static void Save(Family family,string key,Material material)
        {
            var root=new GameObject(key){layer=MovingLayer};
            try
            {
                foreach(var (name,point) in family.Sockets(key))
                {
                    var socket=new GameObject(name){layer=MovingLayer}.transform;
                    socket.SetParent(root.transform,false);
                    socket.localPosition=point;
                }
                var levels=new LOD[family.Cut.Length];
                for(int i=0;i<levels.Length;i++)
                {
                    Mesh mesh=family.Take(key,i);
                    RequireObject(mesh,key);
                    Check(mesh.name==key+"_LOD"+i && mesh.vertexCount>0,"empty or misnamed "+key+" LOD"+i);
                    AssetDatabase.CreateAsset(mesh,Asset(key,i));
                    var child=new GameObject(mesh.name){layer=MovingLayer};
                    child.transform.SetParent(root.transform,false);
                    child.AddComponent<MeshFilter>().sharedMesh=mesh;
                    var renderer=child.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial=material;
                    renderer.lightProbeUsage=LightProbeUsage.Off;
                    renderer.reflectionProbeUsage=Clear(key)?ReflectionProbeUsage.BlendProbesAndSkybox:ReflectionProbeUsage.Off;
                    renderer.shadowCastingMode=Clear(key)?ShadowCastingMode.Off:ShadowCastingMode.On;
                    levels[i]=new LOD(family.Cut[i],new Renderer[]{renderer});
                }
                var group=root.AddComponent<LODGroup>();
                group.SetLODs(levels);
                group.RecalculateBounds();
                family.Align?.Invoke(key,group);
                CheckRigidRenderers(root,levels.Length);
                PrefabUtility.SaveAsPrefabAsset(root,Prefab(key),out bool ok);
                Check(ok,"failed to create "+key);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        private static void Inspect(Family family,string key,Material surface)
        {
            var root=PrefabUtility.LoadPrefabContents(Prefab(key));
            try
            {
                var group=root.GetComponent<LODGroup>();
                var sockets=family.Sockets(key);
                RequireObject(group, key);
                CheckRigidRenderers(root,family.Cut.Length);
                Check(root.layer==MovingLayer && group.size>0 && root.transform.localPosition==Vector3.zero &&
                    root.transform.localRotation==Quaternion.identity && root.transform.localScale==Vector3.one &&
                    root.transform.childCount==family.Cut.Length+sockets.Length,"bad origin or count "+key);
                foreach(var (name,point) in sockets)
                {
                    var mount=root.transform.Find(name);
                    Check(mount && mount.localPosition==point && mount.localRotation==Quaternion.identity &&
                        mount.localScale==Vector3.one,"bad attachment "+key+"/"+name);
                }
                var levels=group.GetLODs();
                Check(levels.Length==family.Cut.Length,"missing level "+key);
                for(int i=0;i<levels.Length;i++)
                {
                    var level=levels[i];
                    string path=Asset(key,i);
                    Check(level.renderers.Length==1 &&
                        Mathf.Approximately(level.screenRelativeTransitionHeight,family.Cut[i]),"bad level "+path);
                    var r=level.renderers[0];
                    RequireObject(r,key);
                    Check(r.sharedMaterial==surface && r.gameObject.layer==MovingLayer &&
                        r.transform.parent==root.transform && r.transform.localPosition==Vector3.zero &&
                        r.transform.localRotation==Quaternion.identity && r.transform.localScale==Vector3.one &&
                        r.shadowCastingMode==(Clear(key)?ShadowCastingMode.Off:ShadowCastingMode.On) &&
                        r.reflectionProbeUsage==(Clear(key)?ReflectionProbeUsage.BlendProbesAndSkybox:ReflectionProbeUsage.Off),
                        "bad renderer "+path);
                    var mesh=r.GetComponent<MeshFilter>().sharedMesh;
                    RequireObject(mesh,key);
                    Check(mesh.name==key+"_LOD"+i && AssetDatabase.GetAssetPath(mesh)==path && mesh.isReadable &&
                        mesh.vertexCount>0 && mesh.subMeshCount==1 && mesh.GetIndexCount(0)>0 &&
                        mesh.HasVertexAttribute(VertexAttribute.Normal) && mesh.colors32.Length==mesh.vertexCount &&
                        mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0)==4,"bad vertex streams "+path);
                    foreach(Vector3 v in mesh.vertices) Check(float.IsFinite(v.sqrMagnitude),"nonfinite "+path);
                    Debug.Log($"KIT LINK {mesh.name} prefab={AssetDatabase.AssetPathToGUID(Prefab(key))} mesh={AssetDatabase.AssetPathToGUID(path)} material={surface.name} sockets={sockets.Length} vertices={mesh.vertexCount} triangles={mesh.GetIndexCount(0)/3} min={mesh.bounds.min:F4} max={mesh.bounds.max:F4}");
                }
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }
    }
}
#endif
