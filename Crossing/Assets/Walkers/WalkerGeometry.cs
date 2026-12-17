#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    /// <summary>
    /// A single submesh, including moving parts. The UV sets carry the rigid joint
    /// and the surface parameters so every material on one walker can draw together.
    /// </summary>
    internal sealed partial class WalkerMesh
    {
        private enum Joint { Chassis, Head, Upper, Lower, Foot, Barrel, Plunger }

        // Matched to WalkerSurface.hlsl. Surface modes select geometry-specific
        // finishes in the same draw call, including the recessed optical elements.
        private enum Treatment { Standard, Painted, Rubber, Lens, Stencil, Warning, Cable, Body }

        private readonly struct Finish
        {
            public readonly Color Albedo;
            public readonly Vector4 Response;
            public readonly Treatment Kind;

            public Finish(int rgb, float roughness, float metal = 0, float stripe = 0, float light = 0,
                Treatment kind = Treatment.Standard)
            {
                var color = new Color32((byte)((rgb >> 16) & 255), (byte)((rgb >> 8) & 255),
                    (byte)(rgb & 255), 255);
                Albedo = ((Color)color).linear;
                Response = new Vector4(roughness, metal, stripe, light);
                Kind = kind;
            }
        }

        // The metal substrate shows only where a painted service edge has chipped.
        private static readonly Finish Shell = new Finish(0xb9b6a4, .516f, kind: Treatment.Body);
        private static readonly Finish Ceramic = new Finish(0x969e9b, .519f, kind: Treatment.Painted);
        private static readonly Finish Stripe = new Finish(0xffffff, .425f, stripe: 1, kind: Treatment.Painted);
        private static readonly Finish Tire = new Finish(0x3e3d39, .86f, kind: Treatment.Rubber);
        private static readonly Finish Seal = new Finish(0x161c21, .661f, kind: Treatment.Rubber);
        private static readonly Finish Carbon = new Finish(0x515c60, .568f, kind: Treatment.Painted);
        private static readonly Finish Alloy = new Finish(0xb2b7b9, .407f, .84f);
        private static readonly Finish Piston = new Finish(0xcacece, .205f, .99f);
        private static readonly Finish Copper = new Finish(0xcd8254, .388f, .92f);
        private static readonly Finish Glass = new Finish(0x081112, .119f);
        private static readonly Finish OpticalMount = new Finish(0x56aab4, .235f, .41f, light: .42f);
        private static readonly Finish Lens = new Finish(0x0b1d20, .122f, light: .31f, kind: Treatment.Lens);
        private static readonly Finish Aqua = new Finish(0x86e2e7, .222f, light: .92f);
        private static readonly Finish Ice = new Finish(0xf3ebd4, .215f, light: 1.92f);
        private static readonly Finish Marker = new Finish(0xff7e28, .298f, light: -2.33f);
        private static readonly Finish Loom = new Finish(0x303337, .629f, kind: Treatment.Cable);
        private static readonly Finish Fastener = new Finish(0x90969b, .372f, .78f);
        private static readonly Finish Identification = new Finish(0xc5c3aa, .59f, kind: Treatment.Stencil);
        private static readonly Finish Caution = new Finish(0xe7ac45, .47f, kind: Treatment.Warning);

        private static readonly Quaternion Across = Quaternion.AngleAxis(90, Vector3.up);
        private static readonly Quaternion Upright = Quaternion.AngleAxis(-90, Vector3.right);
        private readonly List<Vector3> positions = new List<Vector3>();
        private readonly List<Vector3> normals = new List<Vector3>();
        private readonly List<Color> colors = new List<Color>();
        private readonly List<Vector4> joints = new List<Vector4>();
        private readonly List<Vector4> surfaces = new List<Vector4>();
        private readonly List<Vector4> details = new List<Vector4>();
        private readonly List<int> triangles = new List<int>();
        private readonly int lod;
        private Vector4 joint;

        public WalkerMesh(int lod)
        {
            this.lod = lod;
            Bind(Joint.Chassis);
        }

        private void Bind(Joint part, float fore = 0, float side = 0)
        {
            joint = new Vector4((float)part, fore, side, lod);
        }

        private Mesh FinishMesh()
        {
            var mesh = new Mesh
            {
                name = $"Lark recovery walker LOD{lod}",
                indexFormat = positions.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetColors(colors);
            mesh.SetUVs(0, joints);
            mesh.SetUVs(1, surfaces);
            mesh.SetUVs(2, details);
            mesh.SetTriangles(triangles, 0, false);
            // Includes the swept volume of the toes and the articulated sensor head.
            mesh.bounds = new Bounds(new Vector3(0, .65f, 0), new Vector3(1.14f, 1.42f, 1.94f));
            return mesh;
        }

        private int Vertex(Vector3 position, Vector3 normal, Finish finish,
            float wear = 0, float u = 0, float v = 0)
        {
            int index = positions.Count;
            positions.Add(position);
            normals.Add(normal);
            Color color = finish.Albedo;
            color.a = lod == 0 ? Accessibility(position, normal) : 1;
            colors.Add(color);
            details.Add(new Vector4(wear, (float)finish.Kind, u, v));
            surfaces.Add(finish.Response);
            joints.Add(joint);
            return index;
        }

        // Integrate approximate solid angle of the largest neighbouring assemblies
        // once at construction. Direct illumination still uses the live shadow map.
        private static float Accessibility(Vector3 p, Vector3 normal)
        {
            float Mask(Vector3 center, float radius)
            {
                Vector3 d = center - p;
                float facing = Vector3.Dot(d, normal);
                if (facing <= 0) return 0;
                float squared = Mathf.Max(.0001f, d.sqrMagnitude);
                return facing / Mathf.Sqrt(squared) * Mathf.Min(1, radius * radius / squared);
            }

            float side = Mathf.Sign(p.x), fore = Mathf.Sign(p.z);
            float cover = Mask(new Vector3(0, .765f, -.244f), .216f)
                        + Mask(new Vector3(0, .765f, .242f), .214f)
                        + Mask(new Vector3(0, .925f, -.364f), .166f)
                        + Mask(new Vector3(0, 1.114f, .395f), .164f)
                        + Mask(new Vector3(.395f * side, .737f, .329f * fore), .156f)
                        + Mask(new Vector3(.395f * side, .425f, .548f * fore), .092f)
                        + Mask(new Vector3(.395f * side, .076f, .382f * fore), .078f);
            return Mathf.Max(.175f, 1 / (1 + 1.65f * cover));
        }

        private void Triangle(int a, int b, int c)
        {
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }

        private void Quad(int a, int b, int c, int d)
        {
            Triangle(a, b, c);
            Triangle(c, d, a);
        }

        private void Face(Vector3 center, Vector3 right, Vector3 up, Finish finish)
        {
            Vector3 normal = Vector3.Cross(right.normalized, up.normalized).normalized;
            int start = Vertex(center - right - up, normal, finish);
            Vertex(center + right - up, normal, finish);
            Vertex(center + right + up, normal, finish);
            Vertex(center - right + up, normal, finish);
            Quad(start, start + 1, start + 2, start + 3);
        }

        // A zero radius produces a cheap flat-sided part. Otherwise sweep a rounded
        // rectangle around the local Z axis, insetting both ends to catch rim light.
        private void Panel(Vector3 center, Vector3 size, Finish finish, float radius = 0,
            Quaternion? orientation = null, int steps = 2)
        {
            Quaternion rotation = orientation ?? Quaternion.identity;
            Vector3 half = size * .5f;
            if (radius <= 0)
            {
                Vector3 x = rotation * new Vector3(half.x, 0, 0);
                Vector3 y = rotation * new Vector3(0, half.y, 0);
                Vector3 z = rotation * new Vector3(0, 0, half.z);
                Face(center + z, x, y, finish);
                Face(center - z, -x, y, finish);
                Face(center + x, -z, y, finish);
                Face(center - x, z, y, finish);
                Face(center + y, x, -z, finish);
                Face(center - y, x, z, finish);
                return;
            }

            float round = Mathf.Min(radius, Mathf.Min(half.x, half.y) * .98f);
            float bevel = Mathf.Min(round * .51f, half.z * .58f);
            int first = positions.Count;
            for (int corner = 0; corner < 4; corner++)
            {
                float x = corner == 0 || corner == 3 ? 1 : -1;
                float y = corner < 2 ? 1 : -1;
                var origin = new Vector3(x * (half.x - round), y * (half.y - round), 0);
                for (int step = 0; step <= steps; step++)
                {
                    float angle = (corner + step / (float)steps) * Mathf.PI * .5f;
                    var radial = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
                    Profile(center, rotation, origin, radial, round, half.z, bevel, finish);
                }
            }
            Stitch(first, (steps + 1) * 4, bevel);
        }

        private void Drum(Vector3 center, float radius, float length, Finish finish,
            Quaternion? orientation = null, int facets = 12, float lip = 0)
        {
            Quaternion rotation = orientation ?? Quaternion.identity;
            float bevel = Mathf.Min(lip, Mathf.Min(length * .32f, radius * .65f));
            int first = positions.Count;
            for (int sector = 0; sector < facets; sector++)
            {
                float angle = sector * 2 * Mathf.PI / facets;
                var radial = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
                Profile(center, rotation, Vector3.zero, radial, radius, length * .5f, bevel, finish);
            }
            Stitch(first, facets, bevel);
        }

        // True quarter-circle fillets. The tangent normal at each end matches
        // the adjacent wall or cap, avoiding a bright pinch on broad panels.
        private void Profile(Vector3 center, Quaternion rotation, Vector3 origin, Vector3 radial,
            float radius, float depth, float bevel, Finish finish)
        {
            Vector3 side = rotation * radial;
            Vector3 front = rotation * Vector3.forward;
            Vector3 edge = center + rotation * origin + radius * side;
            Vector3 cap = edge - bevel * side;
            float tangent = depth - bevel;
            const float diagonal = .70710678f;
            Vertex(cap - depth * front, -front, finish);
            if (bevel >= .005f)
                Vertex(cap + bevel * diagonal * side - (tangent + diagonal * bevel) * front,
                    (side - front) * diagonal, finish, 1);
            Vertex(edge - tangent * front, side, finish, bevel > 0 ? .23f : 0);
            Vertex(edge + tangent * front, side, finish, bevel > 0 ? .23f : 0);
            if (bevel >= .005f)
                Vertex(cap + bevel * diagonal * side + (tangent + diagonal * bevel) * front,
                    (side + front) * diagonal, finish, 1);
            Vertex(cap + depth * front, front, finish);
        }

        private void Stitch(int first, int sections, float bevel)
        {
            int stride = bevel >= .005f ? 6 : 4;
            int last = stride - 1;
            // Without a fillet the rim and cap positions coincide. Skip their
            // degenerate triangles and retain the hard normal discontinuity.
            int skip = bevel > 0 ? 0 : 1;
            for (int section = 0; section < sections; section++)
            {
                int a = first + section * stride;
                int b = first + (section + 1) % sections * stride;
                for (int index = skip; index < last - skip; index++)
                    Quad(a + index, b + index, b + index + 1, a + index + 1);
                if (section == 0 || section == sections - 1)
                    continue;
                Triangle(first, b, a);
                Triangle(first + last, a + last, b + last);
            }
        }

        private void Rod(Vector3 a, Vector3 b, float radius, Finish finish, int facets = 8)
        {
            Drum((a + b) * .5f, radius, (b - a).magnitude, finish, Quaternion.LookRotation(b - a,
                Mathf.Abs((b - a).normalized.y) > .9f ? Vector3.forward : Vector3.up), facets);
        }
    }
}
