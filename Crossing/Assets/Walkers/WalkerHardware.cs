#nullable enable
using UnityEngine;

namespace Crossing
{
    internal sealed partial class WalkerMesh
    {
        private static Quaternion Outboard(int side) => Quaternion.AngleAxis(90 * side, Vector3.up);

        // Open annular housing with a machined outer lip, a flat land and a real
        // inward-facing bore. The origin is on its mounting surface.
        private void Bezel(Vector3 origin, Quaternion rotation, float outer, float inner,
            float depth, Finish finish, int segments = 24)
        {
            int first = positions.Count;
            Vector3 axis = rotation * Vector3.forward;
            float lip = Mathf.Min(.0036f, Mathf.Min(depth * .29f, (outer - inner) * .33f));
            Vector3 face = origin + axis * depth;
            for (int i = 0; i < segments; i++)
            {
                float angle = i * 2 * Mathf.PI / segments;
                Vector3 radial = rotation * new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
                Vertex(origin + outer * radial, radial, finish);
                Vertex(face + outer * radial - lip * axis, radial, finish, .27f);
                Vertex(face + (outer - lip) * radial, axis, finish, .83f);
                Vertex(face + (inner + lip) * radial, axis, finish, .36f);
                Vertex(face + inner * radial - lip * axis, -radial, finish, .13f);
                Vertex(origin + inner * radial, -radial, finish);
            }
            ConnectRings(first, segments, 6);
        }

        // The two visible surfaces of a captive socket screw.
        private void Socket(Vector3 origin, Quaternion orientation, float radius)
        {
            Vector3 axis = orientation * Vector3.forward;
            Drum(origin, radius, radius * .36f, Fastener, orientation, 10, radius * .09f);
            Drum(origin + axis * (.173f * radius), radius * .52f, radius * .055f, Seal, orientation, 6);
        }

        private void ConnectRings(int first, int segments, int width)
        {
            for (int i = 0; i < segments; i++)
            {
                int a = first + i * width;
                int b = first + (i + 1) % segments * width;
                for (int k = 0; k < width - 1; k++)
                    Quad(a + k, b + k, b + k + 1, a + k + 1);
            }
        }

        // The control points define the bend radius of a formed tube. Carry the
        // local frame down the sweep to avoid twists near vertical tangents.
        private void Tube(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float radius,
            Finish finish, int sections = 9, int sides = 8)
        {
            Vector3 tangent = (b - a).normalized;
            Vector3 axis = Vector3.Cross(tangent, Mathf.Abs(tangent.y) > .89f ?
                Vector3.right : Vector3.up).normalized;
            int first = positions.Count;
            float distance = 0;
            Vector3 last = a;
            for (int span = 0; span <= sections; span++)
            {
                float t = (float)span / sections, u = 1 - t;
                Vector3 p = u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
                tangent = (u * u * (b - a) + 2 * u * t * (c - b) + t * t * (d - c)).normalized;
                Vector3 across = Vector3.Cross(tangent, axis).normalized;
                axis = Vector3.Cross(across, tangent);
                distance += (p - last).magnitude;
                last = p;
                for (int k = 0; k <= sides; k++)
                {
                    float angle = k * 2 * Mathf.PI / sides;
                    Vector3 normal = axis * Mathf.Cos(angle) + across * Mathf.Sin(angle);
                    int at = Vertex(p + normal * radius, normal, finish, 0, distance, (float)k / sides);
                    if (at > first + sides && k > 0)
                        Quad(at - sides - 2, at - sides - 1, at, at - 1);
                }
            }
        }

        // With an outward right x up normal, model +right points toward screen
        // left when a Unity camera views this face. Reverse U, preserving winding.
        private void Mark(Vector3 center, Vector3 right, Vector3 up, Finish finish)
        {
            Vector3 normal = Vector3.Cross(right, up).normalized;
            int first = Vertex(center - right - up, normal, finish, 0, 1, 0);
            Vertex(center + right - up, normal, finish, 0, 0, 0);
            Vertex(center + right + up, normal, finish, 0, 0, 1);
            Vertex(center - right + up, normal, finish, 0, 1, 1);
            Quad(first, first + 1, first + 2, first + 3);
        }

        // Compact eight-sided section for adjacent tactical walkers. Two smooth
        // side rings and two flat caps retain the profile without fine hardware.
        private void Casting(Vector3 center, Vector3 size, Finish finish, Quaternion? pose = null,
            float cut = .57f)
        {
            Quaternion orientation = pose ?? Quaternion.identity;
            Vector3 h = .5f * size;
            float chamfer = Mathf.Min(h.x, h.y) * cut;
            int first = positions.Count;
            for (int i = 0; i < 8; i++)
            {
                float x = i < 2 || i > 5 ? 1 : -1;
                float y = i < 4 ? 1 : -1;
                bool vertical = i == 1 || i == 2 || i == 5 || i == 6;
                Vector3 q = new Vector3(x * (h.x - (vertical ? chamfer : 0)),
                    y * (h.y - (vertical ? 0 : chamfer)), 0);
                Vector3 n = new Vector3(x * (vertical ? .18f : 1), y * (vertical ? 1 : .18f), 0).normalized;
                Profile(center, orientation, q, n, 0, h.z, 0, finish);
            }
            Stitch(first, 8, 0);
        }
    }
}
