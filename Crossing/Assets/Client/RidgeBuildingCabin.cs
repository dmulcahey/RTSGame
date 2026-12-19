#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Lift variants share the original shaft, glazing and car streams.
    // Only the two entry posts, landing height and headroom need refitting.
    // No source asset edits or per-building private meshes.
    internal sealed class RidgeBuildingCabin : IDisposable
    {
        private const float Landing = 3.995f, Head = 2.409f, Clear = 2.22f;
        internal const float PublicHeader = RidgeKit.PublicDeck + Clear;
        private readonly Dictionary<(Mesh,float,bool),Mesh> variants = new();

        internal void FitPublic(Transform car)
        {
            // The glass is already attached. Raise its top with the header
            // and keep the deck, sill and outer dimensions at their datums.
            foreach (var filter in car.GetComponentsInChildren<MeshFilter>(true))
                filter.sharedMesh = Fit(filter.sharedMesh,0,publicCar:true);
            foreach (var group in car.GetComponentsInChildren<LODGroup>(true))
                group.RecalculateBounds();
        }

        internal void Fit(Transform shaft,Transform car,float stop)
        {
            foreach (var filter in shaft.GetComponentsInChildren<MeshFilter>(true))
                filter.sharedMesh = Fit(filter.sharedMesh,stop);
            foreach (var filter in car.GetComponentsInChildren<MeshFilter>(true))
                if (filter.sharedMesh.name.StartsWith("PublicLift_LOD",StringComparison.Ordinal))
                    filter.sharedMesh = Fit(filter.sharedMesh,0);
            shaft.GetComponent<LODGroup>().RecalculateBounds();
            Vector3 scale = car.localScale;
            float height = Mathf.Max(scale.y,Clear / (Head-RidgeKit.PublicDeck));
            car.localScale = new Vector3(scale.x,height,scale.z);
            car.localPosition = Vector3.up * RidgeKit.LiftDatum(false,height);
        }

        private Mesh Fit(Mesh source,float stop,bool publicCar=false)
        {
            var key = (source,stop,publicCar);
            if (variants.TryGetValue(key,out var instance)) return instance;
            bool lowDeck = publicCar && source.name == "PublicLift_LOD1";
            var vertices = source.vertices;
            for (int i=0;i<vertices.Length;i++)
            {
                var p = stop > 0 ? Guide(vertices[i],stop) : Entrance(vertices[i]);
                vertices[i] = publicCar ? Interior(p,lowDeck) : p;
            }
            instance = Object.Instantiate(source);
            instance.name = source.name + (publicCar ? " | Public landing" : " | Field landing");
            instance.vertices = vertices;
            instance.RecalculateBounds();
            variants.Add(key,instance);
            return instance;
        }

        private static Vector3 Interior(Vector3 p,bool lowDeck)
        {
            // LOD1 omits the upper floor disc. Bring its exposed base up
            // to the same walking surface. Keep the full-detail discs apart.
            if (lowDeck && Mathf.Abs(p.y-.261f)<.0001f) p.y = RidgeKit.PublicDeck;
            // Compress only the roof courses. The field cars instead grow
            // vertically inside their individually fitted shafts.
            const float top = 2.62f;
            if (p.y >= Head) p.y = Mathf.Lerp(PublicHeader,top,Mathf.InverseLerp(Head,top,p.y));
            return p;
        }

        // The full-height posts on the entry chord are only 556 mm apart.
        // Slide them on the same radius to leave a 1.24 m clear opening.
        private static Vector3 Entrance(Vector3 p)
        {
            const float x = .326f, z = 1.0034f, end = .668f;
            if ((p.y < .001f || p.y > 2.619f) &&
                Mathf.Abs(Mathf.Abs(p.x)-x) < .049f && Mathf.Abs(p.z+z) < .049f)
            {
                p.x += Mathf.Sign(p.x) * (end-x);
                p.z += z-Mathf.Sqrt(x*x+z*z-end*end);
            }
            return p;
        }

        // The signed shaft opens to the quay below, to the hall above.
        // Extend the straight guides between openings. Shorten the upper
        // housing below the gun sweep, keeping its glass and frame together.
        private static Vector3 Guide(Vector3 p,float stop)
        {
            const float lower = 2.743f, upper = 3.72f;
            float y = p.y;
            if (y > Landing) p.y = stop + (y-Landing)*.87f;
            else if (y > lower) p.y += (stop-Landing)*Mathf.Clamp01((y-lower)/(upper-lower));
            return p;
        }

        public void Dispose()
        {
            foreach (Mesh mesh in variants.Values) Object.Destroy(mesh);
            variants.Clear();
        }
    }
}
