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
        private readonly Dictionary<Mesh,(Mesh seat,Mesh slide,Mesh? foil)> parts = new(6);

        internal static Transform Link(Transform parent,string name)
        {
            var link = new GameObject(name) { layer = parent.gameObject.layer }.transform;
            link.SetParent(parent,false);
            return link;
        }

        internal void Bind(Transform owner,Transform slide,Transform? foil=null)
        {
            var group = owner.GetComponent<LODGroup>();
            var levels = group.GetLODs();
            for (int i=0;i<levels.Length;i++)
            {
                var fixedPart = levels[i].renderers[0];
                var filter = fixedPart.GetComponent<MeshFilter>();
                var slices = Get(filter.sharedMesh,i,foil!=null);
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

        private (Mesh seat,Mesh slide,Mesh? foil) Get(Mesh source,int lod,bool fan)
        {
            if (parts.TryGetValue(source,out var known)) return known;
            // RidgeBodyGeometry.Fan orders seat, strut and foil. The first
            // section is identical to ScoutMountCU. RidgeCombatGeometry.Cordon
            // orders race, tube and fixed details. Only the tube recoils.
            var (start,end,total) = (fan,lod) switch
            {
                (true,0) => (600,1752,3864),
                (true,1) => (72,240,816),
                (true,2) => (72,108,300),
                (false,0) => (7788,9132,11304),
                (false,1) => (3834,4758,5106),
                (false,2) => (2016,2436,2436),
                _ => throw new InvalidOperationException("Unexpected walker fitting level.")
            };
            var triangles = source.GetIndices(0);
            if (source.subMeshCount!=1 || triangles.Length!=total)
                throw new InvalidOperationException("Check the updated joint boundaries in " + source.name);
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
            parts.Add(source,(seat,slide,foil));
            return (seat,slide,foil);
        }

        public void Dispose()
        {
            foreach (var (seat,slide,foil) in parts.Values)
            {
                Object.Destroy(seat);
                Object.Destroy(slide);
                if (foil!=null) Object.Destroy(foil);
            }
            parts.Clear();
        }
    }
}
