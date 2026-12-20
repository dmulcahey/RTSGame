#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // A field and its scenery own separate caches. One binding retains the
    // authored meshes, including glass, for all revisions of a single root.
    internal sealed class RidgeBuildingCabin : IDisposable
    {
        private const float Landing = 3.995f, Head = 2.409f;
        private readonly Dictionary<(Mesh source,float stop,bool publicCar,int width,int height),Mesh> variants = new();
        private readonly Dictionary<Transform,Binding> bound = new();
        internal RidgeScaleSnapshot Scale { get; private set; } = RidgeScalePresentation.Default;
        private RidgeScaleFit EntranceFit => Scale.Component("Lift-public/entrance");
        internal float PublicHeader => RidgeKit.PublicDeck + EntranceFit.Height!.Value * .001f;

        private sealed class Binding
        {
            internal readonly MeshFilter[] Filters;
            internal readonly Mesh[] Originals;
            internal readonly LODGroup[] Groups;
            internal readonly bool Public;
            internal float Stop;

            internal Binding(Transform root,bool publicCar)
            {
                Filters = root.GetComponentsInChildren<MeshFilter>(true);
                Originals = Array.ConvertAll(Filters,f => f.sharedMesh);
                Groups = root.GetComponentsInChildren<LODGroup>(true);
                Public = publicCar;
            }
        }

        internal void FitPublic(Transform car) => Bind(car,0,true);

        internal void Fit(Transform shaft,Transform car,float stop)
        {
            if (!(stop>0) || float.IsInfinity(stop)) throw new ArgumentOutOfRangeException(nameof(stop));
            Bind(shaft,stop,false);
            Bind(car,0,false);
        }

        private void Bind(Transform root,float stop,bool publicCar)
        {
            if (!bound.TryGetValue(root,out var part))
                bound.Add(root,part = new Binding(root,publicCar));
            else if (part.Stop == stop) return;
            bool moved = part.Stop != 0;
            part.Stop = stop;
            Apply(root,part);
            if (moved) Collect();
        }

        private void Apply(Transform root,Binding part)
        {
            for (int i=0;i<part.Filters.Length;i++)
            {
                var source = part.Originals[i];
                if (part.Public || part.Stop>0 || source.name.StartsWith("PublicLift_LOD",StringComparison.Ordinal))
                    part.Filters[i].sharedMesh = Fit(source,part.Stop,part.Public);
            }
            if (!part.Public && part.Stop == 0)
            {
                // Keep the moving deck at its current travel fraction. The
                // original car height, never a previous override, sets the floor.
                Vector3 scale = root.localScale;
                float height = Mathf.Max(Scale.Get("Lift-public").ScaleY,
                    EntranceFit.Height!.Value * .001f / (Head-RidgeKit.PublicDeck));
                root.localScale = new Vector3(scale.x,height,scale.z);
                root.localPosition += Vector3.up * (RidgeKit.LiftDatum(false,height)-RidgeKit.LiftDatum(false,scale.y));
            }
            // Unity derives the LOD bounds in the current local frame. A
            // previous landing height must not leak into a restored variant.
            foreach (var group in part.Groups) group.RecalculateBounds();
        }

        internal void Replace(RidgeScaleSnapshot next)
        {
            if (Scale.PresentationRevision == next.PresentationRevision) return;
            var previous = Scale;
            var door = next.Component("Lift-public/entrance");
            bool refit = !door.Equals(EntranceFit) || !Scale.Get("Lift-public").Equals(next.Get("Lift-public"));
            Scale = next;
            if (!refit) return;
            try
            {
                foreach (var (root,part) in bound)
                    if (root && part.Stop == 0) Apply(root,part);
            }
            catch
            {
                Scale = previous;
                foreach (var (root,part) in bound)
                    if (root && part.Stop == 0) Apply(root,part);
                throw;
            }
            finally { Collect(); }
        }

        internal void Release(Transform retiring)
        {
            var retired = new List<Transform>();
            foreach (var root in bound.Keys)
                if (!root || root.IsChildOf(retiring)) retired.Add(root!);
            foreach (var root in retired) bound.Remove(root);
            Collect();
        }

        // Never reclaim a mesh still installed on another building or LOD.
        // Retired scene objects disappear at the end of the frame in Unity.
        internal void Collect()
        {
            var used = new HashSet<Mesh>();
            var retired = new List<Transform>();
            foreach (var (root,part) in bound)
            {
                if (!root) { retired.Add(root!); continue; }
                foreach (var filter in part.Filters) if (filter) used.Add(filter.sharedMesh);
            }
            foreach (var root in retired) bound.Remove(root);
            var obsolete = new List<(Mesh,float,bool,int,int)>();
            foreach (var (key,mesh) in variants)
                if (!used.Contains(mesh)) { obsolete.Add(key); Object.Destroy(mesh); }
            foreach (var key in obsolete) variants.Remove(key);
        }

        private Mesh Fit(Mesh source,float stop,bool publicCar)
        {
            var door = EntranceFit;
            int width = stop>0 ? 0 : door.Width!.Value;
            int height = publicCar ? door.Height!.Value : 0;
            var key = (source,stop,publicCar,width,height);
            if (variants.TryGetValue(key,out var instance)) return instance;
            var vertices = source.vertices;
            bool lowDeck = publicCar && source.name.StartsWith("PublicLift_LOD",StringComparison.Ordinal)
                && !Array.Exists(vertices,p => Mathf.Abs(p.y-RidgeKit.PublicDeck)<.0001f);
            for (int i=0;i<vertices.Length;i++)
            {
                var p = stop > 0 ? Guide(vertices[i],stop) : Entrance(vertices[i],width);
                vertices[i] = publicCar ? Interior(p,lowDeck) : p;
            }
            instance = Object.Instantiate(source);
            instance.name = source.name + (publicCar ? " | Public landing" : " | Field landing");
            instance.vertices = vertices;
            instance.RecalculateBounds();
            variants.Add(key,instance);
            return instance;
        }

        private Vector3 Interior(Vector3 p,bool lowDeck)
        {
            // Some levels omit the upper floor disc. Bring the exposed base up
            // to the same walking surface. Keep the full-detail discs apart.
            if (lowDeck && Mathf.Abs(p.y-.261f)<.0001f) p.y = RidgeKit.PublicDeck;
            // Compress only the roof courses. The field cars instead grow
            // vertically inside their individually fitted shafts.
            const float top = 2.62f;
            if (p.y >= Head) p.y = Mathf.Lerp(PublicHeader,top,Mathf.InverseLerp(Head,top,p.y));
            return p;
        }

        // Slide the original posts on their radius. The 48 mm half-post
        // stays outside the requested opening on both body levels.
        private static Vector3 Entrance(Vector3 p,int width)
        {
            const float x = .326f, z = 1.0034f;
            if ((p.y < .001f || p.y > 2.619f) &&
                Mathf.Abs(Mathf.Abs(p.x)-x) < .049f && Mathf.Abs(p.z+z) < .049f)
            {
                float end = (width+96) / 2000f;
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
            bound.Clear();
            foreach (Mesh mesh in variants.Values) Object.Destroy(mesh);
            variants.Clear();
        }
    }
}
