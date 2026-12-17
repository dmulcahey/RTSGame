#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Extend the existing seekable spray mesh with a continuous sheet along
    // each rolling impact line. Sheet vertices and loose droplets share the
    // measured release positions, gravity and the same absolute event clock.
    internal sealed class ValleySpray
    {
        private enum Kind { Mist, Drop, Spark, Sheet, Dust, Plume }
        private const int Columns = 16, Rows = 5;
        private const float Gravity = 9.81f;
        private static readonly int Impacts = Shader.PropertyToID("_ValleyImpacts");
        private static readonly int Detail = Shader.PropertyToID("_ValleySprayDetail");
        internal static readonly Vector4[] Contacts = new Vector4[ValleyCollapse.Sections];

        private readonly System.Random random = new System.Random(4577);
        private readonly List<Vector3> positions = new List<Vector3>(24000);
        private readonly List<Vector2> offsets = new List<Vector2>(24000);
        private readonly List<Vector4> dynamics = new List<Vector4>(24000);
        private readonly List<Vector4> schedule = new List<Vector4>(24000);
        private readonly List<Color32> colors = new List<Color32>(24000);
        private readonly List<int> triangles = new List<int>(48000);

        private float Range(float a, float b) => Mathf.Lerp(a, b, (float)random.NextDouble());

        public Mesh Bake(ValleyFall fall)
        {
            var points = new Vector4[ValleyCollapse.Sections];
            for (int index = 0; index < ValleyCollapse.Sections; index++)
            {
                ValleyFall.Track track = fall.Tracks[index];
                float near = Curtain(track, -1, out float nearSpeed);
                float far = Curtain(track, 1, out float farSpeed);
                float first = Mathf.Min(near, far);
                Vector3 center = track.At(first).position;
                Contacts[index] = new Vector4(center.x, center.z, near < far ? nearSpeed : farSpeed, first);
                Debug.Log($"WATER CONTACT {index} position={center.x:F3},{center.z:F3} time={first:F4} speed={Contacts[index].z:F3}");
                points[index] = new Vector4(center.x, ValleyFall.Water, center.z, first);
            }
            Shader.SetGlobalVectorArray(Impacts, points);
            // Use the river's existing mipmapped slope, turbulence and cell
            // channels for aeration on both sides of the waterline.
            Shader.SetGlobalTexture(Detail, Resources.Load<Texture2D>("CurrentDetail"));

            for (int i = ValleyCollapse.Sections; i < fall.Tracks.Length; i++)
            {
                ValleyFall.Track part = fall.Tracks[i];
                if (part.Kind == ValleyFall.Part.Clevis) Fracture(part);
                if (part.TryEntry(Vector3.zero, out ValleyFall.Entry hit))
                    Droplets(hit, Vector3.zero, 16, .43f);
            }

            var mesh = new Mesh { name = "Truss wash, spindrift and joint sparks" };
            mesh.SetVertices(positions);
            mesh.SetUVs(0, offsets);
            mesh.SetUVs(1, dynamics);
            mesh.SetUVs(2, schedule);
            mesh.SetColors(colors);
            mesh.SetTriangles(triangles, 0);
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(54, 26, 66));
            mesh.UploadMeshData(true);
            return mesh;
        }

        private void Vertex(Vector3 origin, Vector2 offset, Vector3 velocity, float gravity,
                            float start, float life, float size, Kind kind, Color32 color)
        {
            positions.Add(origin);
            offsets.Add(offset);
            dynamics.Add(new Vector4(velocity.x, velocity.y, velocity.z, gravity));
            schedule.Add(new Vector4(start, life, size, (float)kind));
            colors.Add(color);
        }

        private void Quad(int a, int b, int c, int d)
        {
            triangles.Add(a); triangles.Add(b); triangles.Add(c);
            triangles.Add(a); triangles.Add(c); triangles.Add(d);
        }

        private void Sprite(Vector3 origin, Vector3 velocity, float gravity, float start,
                            float life, float size, Kind kind, Color32 color)
        {
            int n = positions.Count;
            for (int i = 0; i < 4; i++)
            {
                Vector2 corner = new Vector2(i == 0 || i == 3 ? -1 : 1, i < 2 ? -1 : 1);
                Vertex(origin, corner, velocity, gravity, start, life, size, kind, color);
            }
            Quad(n, n + 1, n + 2, n + 3);
        }

        // Interleaved droplets have their own vertices, so connect columns
        // using their saved base indices rather than a fixed stride.
        private int WaterColumn(int previous, float u, Vector3 origin, Vector3 jet,
                                float start, float phase, Kind kind)
        {
            Color32 tint = kind == Kind.Plume ? new Color(.71f, .87f, .89f, .89f)
                                             : new Color(.57f, .82f, .85f, .93f);
            int bottom = positions.Count;
            for (int row = 0; row <= Rows; row++)
            {
                Vector2 uv = new Vector2(u, (float)row / Rows);
                Vertex(origin, uv, jet, Gravity, start, 2 * jet.y / Gravity, phase, kind, tint);
                if (previous != -1 && row > 0)
                    Quad(previous + row - 1, bottom + row - 1, bottom + row, previous + row);
            }
            return bottom;
        }

        private float Curtain(ValleyFall.Track track, int side, out float speed)
        {
            speed = 0;
            float first = 1000; // No impulse for a dry section.
            int previous = -1;
            float phase = Range(0, 6.28f);
            int nextPlume = random.Next(1, 5);
            for (int column = 0; column <= Columns; column++)
            {
                float u = (float)column / Columns;
                Vector3 keel = new Vector3(Mathf.Lerp(-1.93f, 1.93f, u), -1.52f, side * 5.11f);
                if (!track.TryEntry(keel, out ValleyFall.Entry hit))
                {
                    previous = -1;
                    continue;
                }
                if (hit.Time < first) { first = hit.Time; speed = hit.Speed; }
                Vector3 outward = track.At(hit.Time).rotation * Vector3.forward * side;
                outward.y = 0;
                outward.x += (u - .5f) * .52f;
                outward.Normalize();
                float pulse = Mathf.Sin(phase + u * 11.56f) * .79f + Range(-.72f, .81f);
                float rise = Mathf.Clamp(hit.Speed * .76f + pulse, 3.84f, 7.87f);
                Vector3 jet = outward * (1.64f + rise * .21f) + Vector3.up * rise;
                previous = WaterColumn(previous, u, hit.Point, jet, hit.Time, phase, Kind.Sheet);
                Droplets(hit, outward, 7, .92f);

                // A second, heavier pulse follows the wider road surface through
                // the first opening. The fine mist trails the fast white crown.
                Vector3 skin = new Vector3(keel.x, -.17f, side * 4.81f);
                if (!track.TryEntry(skin, out ValleyFall.Entry wash)) continue;
                Droplets(wash, outward, 7, 1.14f);
                // A few faster tongues carry material above the torn lip of
                // the sheet. The gaps between them let the eye follow debris.
                if (column >= nextPlume && column < Columns)
                {
                    Plume(wash, outward, pulse);
                    nextPlume = column + random.Next(3, 6);
                }
                if (column % 3 == 1 && pulse > -.57f) Mist(hit, outward, false);
                if (column % 3 == 2 && pulse > -.26f) Mist(wash, outward, true);
            }
            return first;
        }

        private void Mist(ValleyFall.Entry hit, Vector3 outward, bool late)
        {
            float start = hit.Time + (late ? Range(.04f, .38f) : Range(.01f, .17f));
            float life = Mathf.Min(4.39f - start, late ? Range(1.36f, 2.24f) : Range(.77f, 1.27f));
            if (life <= 0) return;
            Vector3 velocity = outward * Range(.19f, 1.27f);
            velocity.x += Range(-.52f, .52f);
            velocity.y = late ? Range(.61f, 1.47f) : Range(1.87f, 3.59f);
            velocity.z -= Range(.43f, 1.19f);
            Sprite(hit.Point, velocity, late ? .74f : 3.16f, start, life,
                   late ? Range(.86f, 1.91f) : Range(.72f, 1.31f), Kind.Mist,
                   new Color(.53f, .73f, .78f, late ? .14f : .32f));
        }

        private void Plume(ValleyFall.Entry hit, Vector3 outward, float pulse)
        {
            Vector3 across = new Vector3(outward.z, 0, -outward.x);
            float rise = Mathf.Clamp(hit.Speed * .88f + pulse + Range(-.91f, .93f), 4.3f, 8.16f);
            float width = Range(.16f, .39f);
            float start = hit.Time + Range(.012f, .1f);
            float phase = Range(0, 6.28f);
            Vector3 velocity = outward * Range(1.4f, 3.36f) + across * Range(-1.27f, 1.27f);
            velocity.y = rise;
            const int strips = 6;
            int previous = -1;
            for (int strip = 0; strip <= strips; strip++)
            {
                float u = (float)strip / strips;
                float side = 2 * u - 1;
                Vector3 foot = hit.Point + across * (side * width);
                Vector3 jet = velocity + across * (side * width * .71f);
                if (strip != strips / 2) jet.y += Range(-.37f, .44f) - side * side * .91f;
                previous = WaterColumn(previous, u, foot, jet, start, phase, Kind.Plume);
                // Pin fine spray to the falling tip, with a little separation
                // in velocity. It has the same launch time and acceleration.
                for (int fleck = 0; fleck < 3; fleck++)
                {
                    Vector3 peel = jet + across * Range(-.23f, .23f) + Vector3.up * Range(-.13f, .87f);
                    Sprite(foot, peel, Gravity, start, 2 * peel.y / Gravity, Range(.006f, .022f),
                           Kind.Drop, new Color(.64f, .83f, .9f, Range(.43f, .78f)));
                }
            }

            // The returning tongue throws a short, low crown on re-entry.
            float flight = 2 * rise / Gravity;
            Vector3 landing = hit.Point + velocity * flight;
            landing.y = ValleyFall.Water;
            if (Mathf.Abs(landing.x) > 8.25f) return;
            var strike = new ValleyFall.Entry(landing, start + flight, rise);
            Droplets(strike, outward * .22f, 13, .31f);
        }

        private void Droplets(ValleyFall.Entry hit, Vector3 outward, int number, float force)
        {
            float velocity = Mathf.Clamp(hit.Speed, 5.7f, 9.8f) * force;
            for (int i = 0; i < number; i++)
            {
                Vector3 jet = outward * Range(1.23f, 4.16f);
                jet += new Vector3(Range(-1.78f, 1.78f), Range(.53f, 1.21f) * velocity, Range(-1.42f, .84f));
                jet.y = Mathf.Min(11.81f, jet.y);
                // Small drops carry highlights. Opaque, decimetre-sized discs
                // used to stand in for water masses and read as falling snow.
                float size = i == 0 ? Range(.014f, .023f) : Range(.004f, .014f);
                Sprite(hit.Point, jet, Gravity, hit.Time + Range(0, .14f), 2 * jet.y / Gravity,
                       size, Kind.Drop, new Color(.61f, .83f, .9f, Range(.32f, .71f)));
            }
        }

        private void Fracture(ValleyFall.Track fitting)
        {
            Vector3 origin = fitting.Keys[0].position;
            for (int side = -1; side <= 1; side += 2)
            {
                float start = fitting.Delay + Range(0, .048f);
                Vector3 pin = new Vector3(origin.x, .09f, side * 5.21f);
                for (int spark = 0; spark < 24; spark++)
                {
                    Vector3 jet = new Vector3(Range(-3.76f, 3.76f), Range(1.25f, 6.61f), side * Range(-1.74f, 4.94f));
                    Sprite(pin, jet, Gravity, start + Range(0, .09f), Range(.21f, .68f),
                           Range(.016f, .041f), Kind.Spark, new Color(1, Range(.24f, .55f), .039f, .96f));
                }
                for (int puff = 0; puff < 4; puff++)
                {
                    Vector3 joint = new Vector3(pin.x, .03f, side * Range(.12f, 5.16f));
                    Vector3 drift = new Vector3(Range(-.64f, .64f), Range(.9f, 2.19f), Range(-1.18f, .4f));
                    Sprite(joint, drift, .81f, start + Range(0, .19f), Range(.72f, 1.81f),
                           Range(.68f, 1.46f), Kind.Dust, new Color(.37f, .27f, .19f, .46f));
                }
            }
        }
    }
}
