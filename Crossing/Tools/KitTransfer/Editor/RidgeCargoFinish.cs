#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing.Editor
{
    // One-time colour transfer on the isolated Foundry cast01 masters.
    // Only Export saves. Verify opens the imported result in a fresh process.
    public static class RidgeCargoFinish
    {
        private const string Valley = "Assets/Valley/Resources/Valley/";
        private const string Kits = Valley + "Kits/";
        private const string Tray = "CollectorFS";
        private const string Ore = "AssayAlloy";
        private const int Stride = 44, Rgb = 24;

        // SHA-256 of the original UInt16 indices followed by the complete
        // interleaved vertex buffer. Verify reconstructs the preimage in RAM.
        private static readonly (string key,int lod,string guid,int count,string hash)[] Inventory =
        {
            (Tray,0,"b0698c37244fc46abbfb6bada82b1195",  30,"025b77fd87f253ba125f1427cdb1133d41b23e4ac1410e10e7dbd8287ef53b9e"),
            (Tray,1,"4d65aba3d08f845f4967e7cd409713ba",  30,"f48d7451568d67cf0e321d8542a18dcda5c541d258b4acd66863dacd31442cf1"),
            (Tray,2,"c0a3ea891b41f4335883e837d4bde7bb",  30,"43a3dbc0d3d9a3fca550f95035770f9c6d28879433c16bae3752d5d28cde72e1"),
            (Ore, 0,"91284881831d14a9c8963f001a4354c2",2877,"774b4bfaa4188b55a2bca5017e3c5bcb573fa1f485dc3539447b1178e1281e84"),
            (Ore, 1,"0818ef66c303742d6ae652fcbe3a859e", 528,"13d3752053b7e35c0287c9a5c46afda55c0b86ed7bacf3e068d142264bddbf59"),
            (Ore, 2,"74afaa6a611db42468c5ab91ff96789a", 162,"14e696798622f94400fc2432797ba6a6743e5df726697f7526ee84ee36fbc448")
        };

        // Same sRGB authoring convention as ValleyMesh.Swatch. No emission.
        private static Color32 Metal(uint rgb)
        {
            Color color = new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 0);
            return color.linear;
        }

        // FS-T01, FS-Y02 and FS-Y25. Keep the dark gangue, matte skirt,
        // mica and pyrite. Widen the silver read across existing fracture
        // faces, including the unsplit faces on the coarse stones. CU-U06
        // and the depot samples use the same ore and retain the same fill.
        private static readonly (Color32 from,Color32 to)[] Fractures =
        {
            (Metal(0x414550),Metal(0x768b99)),
            (Metal(0x565759),Metal(0xbdcdd7)),
            (Metal(0x87949d),Metal(0xdde5e8))
        };
        private static readonly (Color32 from,Color32 to)[] Lining =
        {
            (Metal(0x3c3938),Metal(RidgeBodyGeometry.CollectorBed))
        };

        private static void Check(bool valid, string item)
        {
            if (!valid) throw new InvalidOperationException("Cargo finish refused " + item);
        }

        public static void Export() => Process(true);
        public static void Verify() => Process(false);

        private static void Process(bool write)
        {
            Check(BitConverter.IsLittleEndian && !EditorApplication.isPlayingOrWillChangePlaymode,
                  "unsupported editor state");
            var works = AssetDatabase.LoadAssetAtPath<Material>(Valley+"RidgeWorks.mat");
            Check(works && works.GetTexture("_Plate") && works.GetTexture("_PlateBump")
                  && works.GetTexture("_PlateRough"), "RidgeWorks plate set");
            var pending = new List<(Mesh mesh,Color32[] paint)>();
            foreach (var (key,lod,guid,count,hash) in Inventory)
            {
                string name = key+"_LOD"+lod, path = Kits+name+".asset";
                Check(AssetDatabase.GUIDToAssetPath(guid)==path && AssetDatabase.AssetPathToGUID(path)==guid,
                      "master identity "+path);
                Mesh m = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                RidgeKitTransfer.RequireObject(m,name);
                Check(m.name==name && m.isReadable && !EditorUtility.IsDirty(m)
                     && m.subMeshCount==1 && m.indexFormat==IndexFormat.UInt16 && m.vertexBufferCount==1
                     && m.GetVertexBufferStride(0)==Stride && m.GetVertexAttributeOffset(VertexAttribute.Color)==Rgb
                     && m.GetVertexAttributeFormat(VertexAttribute.Color)==VertexAttributeFormat.UNorm8
                     && m.GetVertexAttributeDimension(VertexAttribute.TexCoord0)==4, "vertex streams "+path);
                if (write)
                    Check(Application.isBatchMode && AssetDatabase.IsOpenForEdit(path)
                          && (File.GetAttributes(path)&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint))==0,
                          "unavailable for isolated transfer "+path);
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(Kits+key+".prefab");
                var levels = root.GetComponent<LODGroup>().GetLODs();
                RidgeKitTransfer.CheckRigidRenderers(root,levels.Length);
                Check(levels.Length==3 && levels[lod].renderers.Length==1, "LOD "+name);
                var renderer = levels[lod].renderers[0];
                Check(renderer.sharedMaterial==works && renderer.GetComponent<MeshFilter>().sharedMesh==m,
                      "prefab link "+name);

                bool tray = key==Tray;
                float floor = 0;
                if (tray)
                {
                    var load = root.transform.Find("Load");
                    RidgeKitTransfer.RequireObject(load,"Load socket");
                    Check(load.localPosition==new Vector3(0,.0495f,0), "Load socket");
                    floor = load.localPosition.y;
                }
                var paint = m.colors32;
                Check(Original(m,paint,tray,floor,write,count)==hash, "original payload "+path);
                pending.Add((m,paint));
                Debug.Log($"CARGO FINISH {name} vertices={m.vertexCount} recoloured={count} source={hash}");
            }

            // No object is dirtied until all six independent source locks pass.
            // Replaying Export on finished or mixed inputs fails before this loop.
            if (write)
                foreach (var (mesh,paint) in pending)
                {
                    mesh.colors32=paint;
                    EditorUtility.SetDirty(mesh);
                    AssetDatabase.SaveAssetIfDirty(mesh);
                }
            Debug.Log($"CARGO FINISH PASS mode={(write?"export":"verify")} meshes={pending.Count}");
        }

        private static string Original(Mesh mesh, Color32[] paint, bool tray, float floor, bool write, int expected)
        {
            using var data = Mesh.AcquireReadOnlyMeshData(mesh);
            var indices = data[0].GetIndexData<ushort>().ToArray();
            var raw = data[0].GetVertexData<byte>(0).ToArray();
            Check(raw.Length==paint.Length*Stride && indices.Length==mesh.GetIndexCount(0), mesh.name);
            var palette = tray ? Lining : Fractures;
            var points = mesh.vertices;
            var normals = mesh.normals;
            int changed = 0;
            for (int i=0;i<paint.Length;i++)
            {
                if (tray && (points[i].y!=floor || normals[i].y<.9999f)) continue;
                foreach (var (from,to) in palette)
                {
                    if (!paint[i].Equals(write ? from : to)) continue;
                    if (write) paint[i]=to;
                    else
                    {
                        int p = i*Stride+Rgb;
                        raw[p]=from.r;
                        raw[p+1]=from.g;
                        raw[p+2]=from.b;
                    }
                    changed++;
                    break;
                }
            }
            Check(changed==expected, $"{mesh.name} expected {expected} colour vertices, saw {changed}");
            int bytes = indices.Length*sizeof(ushort);
            var source = new byte[bytes+raw.Length];
            Buffer.BlockCopy(indices,0,source,0,bytes);
            Buffer.BlockCopy(raw,0,source,bytes,raw.Length);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(source)).Replace("-","").ToLowerInvariant();
        }
    }
}
#endif
