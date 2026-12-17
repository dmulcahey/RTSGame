#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed class Guide
    {
        private static readonly Color Selected = new Color(.15f, 1, .79f, .93f);
        private static readonly Color Amber = new Color(1, .54f, .105f, .94f);
        private readonly List<Vector3> points = new List<Vector3>(8192);
        private readonly List<Color32> colors = new List<Color32>(8192);
        private readonly List<int> indices = new List<int>(12300);
        private readonly Material material = new Material(Resources.Load<Shader>("Mark"));
        private readonly Mesh mesh = new Mesh { name = "Orders", indexFormat = IndexFormat.UInt32 };
        private Vector3 ping;
        private float sent = -10;
        private int pingSequence;
        internal int SubmittedPing { get; private set; }
        internal int PingFrame { get; private set; } = -1;
        private static readonly Vector3 Ground = Vector3.up * .11f;

        internal void Ping(Vector3 where, float when, int sequence)
        {
            ping = where;
            sent = when;
            pingSequence = sequence;
        }

        private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color32 color)
        {
            int start = points.Count;
            points.Add(a); points.Add(b); points.Add(c); points.Add(d);
            for (int i = 0; i < 4; i++) colors.Add(color);
            indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
            indices.Add(start + 2); indices.Add(start + 3); indices.Add(start);
        }

        private void Ring(Vector3 centre, float radius, float width, Color color, int steps = 24)
        {
            Vector3 a = Vector3.right;
            for (int i = 1; i <= steps; i++)
            {
                float angle = 2 * Mathf.PI * i / steps;
                var b = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                if (steps < 32 || i % 8 != 0)
                    Quad(centre + a * radius, centre + b * radius, centre + b * (radius - width),
                        centre + a * (radius - width), color);
                a = b;
            }
        }

        private void Path(Vector3 a, Vector3 b, float width, Color color)
        {
            Vector3 axis = b - a;
            float length = axis.magnitude;
            if (length < .1f) return;
            axis /= length;
            Vector3 side = new Vector3(axis.z, 0, -axis.x) * width;
            float gap = Mathf.Max(.98f, width * 12);
            for (float d = (Time.unscaledTime * 1.6f) % gap; d < length; d += gap)
            {
                Vector3 start = a + d * axis;
                Vector3 end = a + Mathf.Min(length, d + gap * .64f) * axis;
                Quad(start - side, start + side, end + side, end - side, color);
            }
        }

        internal void Draw(Drill drill, int[] selection, ViewRig rig, FormationView formation, float fraction, float age)
        {
            points.Clear(); colors.Clear(); indices.Clear();
            float width = Mathf.Max(.045f, rig.Distance * .00125f);
            Ring(new Vector3(32, .14f, -7), 5.1f, .17f, drill.BeaconInside == 12 ? Selected : Amber, 64);
            float feedback = Time.unscaledTime - sent;
            bool includePing = feedback < 1;
            if (includePing) Ring(ping + Ground, (1 + feedback * 4) * Mathf.Max(.5f, width * 8), width * 2,
                new Color(.4f, 1, .8f, 1 - feedback));
            for (int s = 0; s < Mathf.Min(selection.Length, 24); s++)
            {
                int group = selection[s];
                bool guided = false;
                for (int index = group * Drill.SquadSize; index < Mathf.Min((group + 1) * Drill.SquadSize, drill.Units.Length); index++)
                {
                    ref Walker w = ref drill.Units[index];
                    if (!w.Alive || w.State == Phase.Garrisoned) continue;
                    Vector3 point = formation.Position(w, fraction, age) + Ground;
                    Color color = w.State == Phase.Holding || index == 0 ? Amber : Selected;
                    Ring(point, Mathf.Max(.96f, width * 3), width, color, 16);
                    if (guided || !w.InTransit || s > 3) continue;
                    guided = true;
                    Vector3 target = formation.Destination(w.TargetX, w.TargetZ);
                    Vector3 goal = formation.Destination(w.GoalX, w.GoalZ);
                    Path(point, target, width, Selected);
                    if (w.State == Phase.Approach)
                    {
                        Vector3 exit = new Vector3(-target.x, target.y, target.z);
                        Path(target, exit, width, Selected);
                        target = exit;
                    }
                    if (w.State != Phase.Arrive) Path(target, goal, width, Selected);
                    Ring(goal, .85f, width * 1.4f, Selected);
                }
            }
            mesh.Clear();
            mesh.SetVertices(points);
            mesh.SetColors(colors);
            mesh.SetTriangles(indices, 0);
            var draw = new RenderParams(material)
            {
                camera = rig.Tactical, shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false, worldBounds = mesh.bounds
            };
            Graphics.RenderMesh(draw, mesh, 0, Matrix4x4.identity);
            // Submission identifies the ring in this mesh. The trial also waits
            // for the tactical camera, the HUD repaint and the end of the frame.
            if (includePing)
            {
                SubmittedPing = pingSequence;
                PingFrame = Time.frameCount;
            }
        }
    }
}
