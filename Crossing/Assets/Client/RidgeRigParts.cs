#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Index-only bindings for two authored kits with moving parts in one
    // stream. Retain the source vertices, paint, UVs, triangle order within
    // each rigid part and LOD thresholds. Share the slices across the scene.
    internal sealed class RidgeRigParts : IDisposable
    {
        private readonly Dictionary<(Mesh,RidgeLod.Slice,bool),(Mesh seat,Mesh slide,Mesh? foil)> parts = new();

        internal static Transform Link(Transform parent,string name)
        {
            var link = new GameObject(name) { layer = parent.gameObject.layer }.transform;
            link.SetParent(parent,false);
            return link;
        }

        internal void Bind(Transform owner,Transform slide,Transform? foil=null,bool fixedAxle=false)
        {
            var group = owner.GetComponent<LODGroup>();
            var levels = group.GetLODs();
            string key = owner.name;
            if (levels.Length!=RidgeLod.Count(key))
                throw new InvalidOperationException("Check the moving levels for " + key);
            for (int i=0;i<levels.Length;i++)
            {
                if (levels[i].renderers.Length!=1)
                    throw new InvalidOperationException("Expected one moving renderer for " + key + "_LOD" + i);
                var fixedPart = levels[i].renderers[0];
                var filter = fixedPart.GetComponent<MeshFilter>();
                var range = RidgeLod.Part(key,i);
                if (!filter || !filter.sharedMesh || filter.sharedMesh.name!=key+"_LOD"+i)
                    throw new InvalidOperationException("Unexpected moving renderer for " + key);
                var slices = Get(filter.sharedMesh,range,foil!=null,fixedAxle && range.stop!=0);
                Renderer Copy(Transform parent,Mesh part)
                {
                    var copy = Object.Instantiate(filter,parent,false);
                    copy.sharedMesh = part;
                    return copy.GetComponent<MeshRenderer>();
                }
                filter.sharedMesh = slices.seat;
                var moving = Copy(slide,slices.slide);
                levels[i].renderers = foil==null ? new[] {fixedPart,moving}
                    : new[] {fixedPart,moving,Copy(foil,slices.foil!)};
            }
            group.SetLODs(levels);
        }

        private (Mesh seat,Mesh slide,Mesh? foil) Get(Mesh source,RidgeLod.Slice range,bool fan,bool fixedAxle)
        {
            var key = (source,range,fixedAxle);
            if (parts.TryGetValue(key,out var known)) return known;
            // RidgeBodyGeometry.Fan orders seat, strut and foil. The first
            // section is identical to ScoutMountCU. RidgeCombatGeometry.Cordon
            // orders race, tube and fixed details. Only the tube recoils.
            int start=range.start,end=range.end,total=range.total;
            if (source.subMeshCount!=1 || source.GetIndexCount(0)!=total || fan && end==total ||
                fixedAxle && (!fan || range.stop-range.axle==end-start))
                throw new InvalidOperationException("Check the updated joint boundaries in " + source.name);
            var triangles = source.GetIndices(0);
            if (fan && fixedAxle)
            {
                // On levels that include the bearing drums, keep them concentric
                // with the heel by assigning them to the fixed yoke. Each
                // original triangle is still drawn once, in the same batch.
                int axle = range.axle, count = range.stop-axle;
                var journal = new int[count];
                Array.Copy(triangles,axle,journal,0,count);
                Array.Copy(triangles,start,triangles,start+count,axle-start);
                Array.Copy(journal,0,triangles,start,count);
                start += count;
            }
            Mesh Part(string name,int first,int count)
            {
                var mesh = Object.Instantiate(source);
                mesh.name = source.name + name;
                mesh.SetIndices(triangles,first,count,MeshTopology.Triangles,0,true);
                return mesh;
            }
            var slide = Part(fan ? " arm" : " barrel",start,end-start);
            var foil = fan ? Part(" foil",end,total-end) : null;
            // Rejoin fixed Cordon detail to its race after lifting the barrel.
            if (!fan) Array.Copy(triangles,end,triangles,start,total-end);
            var seat = Part(" seat",0,fan ? start : start+total-end);
            parts.Add(key,(seat,slide,foil));
            return (seat,slide,foil);
        }

        public void Dispose()
        {
            // Only the instanced slices belong to this rig. Retire them
            // with the same Edit Mode and player lifetime as their owner.
            foreach (var (seat,slide,foil) in parts.Values)
            {
                RidgeRoles.DestroyOwned(seat);
                RidgeRoles.DestroyOwned(slide);
                if (foil!=null) RidgeRoles.DestroyOwned(foil);
            }
            parts.Clear();
        }
    }
}
