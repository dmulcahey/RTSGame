#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Kit = Crossing.Editor.RidgeKitTransfer;

namespace Crossing.Editor
{
    // Add this family only. Existing authored walker assets are read-only
    // inputs, never regenerated here. Verification reopens the linked assets.
    public static class RidgeWreckTransfer
    {
        public static void Export() => Transfer(true);
        public static void Verify() => Transfer(false);

        private static void Require(bool valid,string what)
        {
            if (!valid) throw new InvalidOperationException("Wreck transfer: " + what);
        }

        private static void Transfer(bool write)
        {
            var family = new Kit.Family(RidgeWreckGeometry.Keys,RidgeWreckGeometry.Take,
                RidgeWreckGeometry.Sockets,.10f,.024f,0);
            Kit.Process(write,family);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void CheckId(string path)
            {
                string id = AssetDatabase.AssetPathToGUID(path);
                Require(id.Length==32 && ids.Add(id) && AssetDatabase.GUIDToAssetPath(id)==path,path);
            }

            foreach (string key in family.Keys)
            {
                string path = Kit.Prefab(key);
                CheckId(path);
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Kit.RequireObject(root,key);
                var levels = root.GetComponent<LODGroup>().GetLODs();
                Require(levels.Length == 3 && root.GetComponentsInChildren<Collider>(true).Length==0,key);
                bool frame = key is "WreckCU" or "WreckFS" or "WreckBare";
                if (frame)
                {
                    var pin = root.transform.Find("Bearing");
                    var feed = root.transform.Find("Cable");
                    Require(pin && feed && (pin.localPosition-new Vector3(0,.61f,-.152f)).sqrMagnitude < 1e-8f &&
                        Mathf.Abs(feed.localPosition.y)<.0001f && feed.localPosition.x>.65f,key+" pins");
                }
                for (int i=0;i<levels.Length;i++)
                {
                    string file = Kit.Asset(key,i);
                    CheckId(file);
                    var mesh = levels[i].renderers[0].GetComponent<MeshFilter>().sharedMesh;
                    Require(mesh==AssetDatabase.LoadAssetAtPath<Mesh>(file),file+" link");
                    var points = mesh.vertices;
                    var colours = mesh.colors32;
                    var normals = mesh.normals;
                    var occupied = new Bounds(points[0],Vector3.zero);
                    int grounded = 0;
                    for (int j=0;j<points.Length;j++)
                    {
                        Vector3 v = points[j];
                        occupied.Encapsulate(v);
                        Require(colours[j].a==0 && float.IsFinite(normals[j].sqrMagnitude),file+" finish");
                        if (!frame) continue;
                        Require(v.x*v.x + v.z*v.z < 1.10f*1.10f,file+" folded footprint");
                        if (Mathf.Abs(v.y)<.0002f && Mathf.Abs(v.x)>.55f && Mathf.Abs(v.z)>.22f)
                            grounded |= 1<<((v.x<0?1:0)+(v.z<0?2:0));
                    }
                    Require((occupied.min-mesh.bounds.min).sqrMagnitude<1e-6f &&
                        (occupied.max-mesh.bounds.max).sqrMagnitude<1e-6f,file+" bounds");
                    Require(Mathf.Abs(occupied.min.y)<.001f,file+" ground or mounting datum "+occupied.min);
                    if (frame)
                        Require(grounded==15 && occupied.max.y>=.60f && occupied.max.y<.85f &&
                            occupied.size.x>1.30f && occupied.size.z>1.20f,
                            file+" pads "+grounded+" min "+occupied.min+" max "+occupied.max);
                    else if (key=="WreckCable")
                        Require(occupied.size.x>.36f && occupied.max.x<.30f && occupied.max.y<.25f &&
                            occupied.max.z<.23f && occupied.min.z>-.23f,file+" wire");
                    else
                        Require(occupied.size.x>.34f && occupied.max.y<=.18f,file+" empty race");
                }
            }
            Require(ids.Count==20,"family size");
            Debug.Log($"WRECK PASS mode={(write?"export":"verify")} prefabs=5 meshes=15 uniqueGuids=20 levels=3");
        }
    }
}
#endif
