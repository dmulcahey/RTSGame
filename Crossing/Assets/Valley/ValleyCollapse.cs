#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    internal static class ValleyCollapse
    {
        public const int Sections = 5;
        // The two distinct wet edges each contribute one surface pulse.
        internal const int CrestsPerSpan = 2;
        // Rest dimensions of the five W12 panels, before siting.
        internal const float HalfSteel = 10f;
        private static ValleyFall? fall;
        internal static ValleyFall Motion => fall ??= new ValleyFall();

        public static Vector3 Center(int index) => Vector3.right * ((index - Sections / 2) * (2 * HalfSteel / Sections));

        // Stage the working end, its opposite and then each inner bay.
        // Never bridge the central gap until the report says it is open.
        internal static bool Laid(int index, int bank, float progress)
        {
            int depth = Mathf.Min(index, Sections - 1 - index);
            int rank = 2 * depth + (bank * Center(index).x > 0 ? 0 : 1);
            return bank != 0 && index != Sections / 2 && rank <= progress * (Sections - 1);
        }

        // Share only the render data. A new collider, picker or script on a
        // future source must never come along with a falling piece of steel.
        internal static Transform Loose(Transform source, Transform parent, string name)
        {
            var part = new GameObject(name) { layer = 8 };
            part.transform.SetParent(parent, false);
            part.AddComponent<MeshFilter>().sharedMesh = source.GetComponent<MeshFilter>().sharedMesh;
            var renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = source.GetComponent<MeshRenderer>().sharedMaterial;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return part.transform;
        }

        // Unlike the rescue collapse, a failed permanent Ridge bridge loses
        // just its central leaf. An installed field crossing loses all bays.
        // One reusable set per observed site, with no private simulation.
        internal sealed class Break
        {
            private readonly Transform ends, load;
            private readonly List<(Transform part, ValleyFall.Track track, Bounds bounds)> falling = new();
            private readonly int first, last;
            private readonly ValleyFall.Entry[] contacts = new ValleyFall.Entry[Sections * 4];
            private readonly ValleyFall.Entry[] crests = new ValleyFall.Entry[CrestsPerSpan];
            private ValleyFall.Deck deck;
            private float start, covered;
            private bool running;
            internal bool Running => running;

            internal bool Public { get; }
            internal Break(ValleyScene scene, Transform parent, int span, bool surveyed)
            {
                Public=surveyed;
                float gap = surveyed ? HalfSteel / Sections : HalfSteel;
                first = 0;
                while (first < Sections && Mathf.Abs(Center(first).x) >= gap) first++;
                last = Sections - first;
                ends = new GameObject("Torn bearings " + span) { layer = 8 }.transform;
                ends.SetParent(parent, false);
                load = new GameObject("Released deck " + span) { layer = 8 }.transform;
                load.SetParent(parent, false);
                Clear();
                if (first == 0)
                    Loose(scene.BrokenEnds, ends, "Sheared anchor shoes");
                else
                {
                    // Seat the outer end of each bent tie under the remaining
                    // truss. Keep it under the road and out of the lane.
                    for (int bank = -1; bank <= 1; bank += 2)
                    for (int side = -1; side <= 1; side += 2)
                    {
                        var tie = Loose(scene.LooseFitting(ValleyFall.Part.Tie), ends, "Hanging tie");
                        tie.SetLocalPositionAndRotation(new Vector3(bank * (gap - .24f), -.56f, side * 5.09f),
                            Quaternion.Euler(17 * side, 8 * side, bank * (42 + 9 * side)));
                        var pin = Loose(scene.LooseFitting(ValleyFall.Part.Clevis), ends, "Exposed pivot");
                        pin.localPosition = new Vector3(bank * (gap + .06f), -.21f, side * 5.09f);
                    }
                }

                void Piece(Transform source, ValleyFall.Track track, string name)
                {
                    var part = Loose(source, load, name);
                    falling.Add((part, track, part.GetComponent<MeshFilter>().sharedMesh.bounds));
                }
                for (int i = first; i < last; i++)
                    Piece(scene.PassagePart(span, i) ?? throw new System.InvalidOperationException("Missing reported deck bay."),
                        Motion.Tracks[i], "Released bay " + i);
                // Three fittings share each of the sampled expansion joints.
                for (int joint = first; joint <= last; joint++)
                for (int i = 0; i < ValleyFall.PerJoint; i++)
                {
                    var track = Motion.Tracks[Sections + joint * ValleyFall.PerJoint + i];
                    Piece(scene.LooseFitting(track.Kind), track, "Loose " + track.Kind);
                }
            }

            internal void Retire()
            {
                Clear();
                Object.Destroy(ends.gameObject);
                Object.Destroy(load.gameObject);
            }

            internal void Clear()
            {
                running = false;
                if (ends.gameObject.activeSelf) ends.gameObject.SetActive(false);
                if (load.gameObject.activeSelf) load.gameObject.SetActive(false);
            }

            internal void Begin(in ValleyFall.Deck site, float seconds, RidgeMap map)
            {
                deck = site;
                start = seconds;
                covered = -1;
                running = true;
                System.Array.Clear(crests,0,crests.Length);
                for (int i = first; i < last; i++)
                for (int k = 0; k < 4; k++)
                {
                    ref var contact = ref contacts[i * 4 + k];
                    if (!Motion.Tracks[i].TryKeel(deck, k, out contact)) continue;
                    if (!RiverBanks.InChannel(map, contact.Point))
                    {
                        contact = default;
                        continue;
                    }
                    ref var crest = ref crests[k / 2];
                    if (crest.Speed == 0 || contact.Time < crest.Time) crest = contact;
                }
            }

            // Consume each corner once, only during fresh report advancement.
            internal void Spray(float seconds, int span, System.Action<int, ValleyFall.Entry, int, Quaternion> burst)
            {
                float age = seconds - start;
                for (int i = first * 4; i < last * 4; i++)
                {
                    var contact = contacts[i];
                    if (contact.Speed > 0 && contact.Time > covered && contact.Time <= age)
                        burst(span, contact, i % 4 < 2 ? -1 : 1, deck.Rotation);
                }
                covered = age;
            }

            internal void Present(in ValleyFall.Deck site, float seconds, bool repairing,
                Vector4[] hits, ref int count, float lifetime)
            {
                if (running && (deck.Origin != site.Origin || deck.Width != site.Width ||
                    deck.Length != site.Length || !deck.Rotation.Equals(site.Rotation))) Clear();
                float age = seconds - start;
                if (running && age >= deck.Duration)
                {
                    running = false;
                    load.gameObject.SetActive(false);
                }
                // A sought or newly discovered breach has static damage only.
                bool showEnds = !repairing && (!running || age >= .35f);
                if (showEnds)
                {
                    ends.SetPositionAndRotation(site.Origin, site.Rotation);
                    ends.localScale = site.Scale;
                }
                if (ends.gameObject.activeSelf != showEnds) ends.gameObject.SetActive(showEnds);
                if (!running) return;
                if (!load.gameObject.activeSelf) load.gameObject.SetActive(true);
                foreach (var (part, track, bounds) in falling)
                {
                    var pose = deck.At(track, age);
                    bool bay = track.Kind == ValleyFall.Part.Deck;
                    var scale = bay ? deck.Scale : Vector3.one;
                    // Project the *actual* scaled bounds, including tilted
                    // narrow rails and panel covers, onto world vertical.
                    var up = Vector3.Scale(Quaternion.Inverse(pose.rotation) * Vector3.up, scale);
                    var ext = bounds.extents;
                    float top = pose.position.y + Vector3.Dot(up, bounds.center) +
                        Mathf.Abs(up.x) * ext.x + Mathf.Abs(up.y) * ext.y + Mathf.Abs(up.z) * ext.z;
                    bool show = (bay || age > deck.Seconds(track.Delay)) && top > ValleyFall.Water - .08f;
                    if (part.gameObject.activeSelf != show) part.gameObject.SetActive(show);
                    if (!show) continue;
                    part.localScale = scale;
                    part.SetPositionAndRotation(pose.position, pose.rotation);
                }
                foreach (var crest in crests)
                {
                    float since = age - crest.Time;
                    if (crest.Speed <= 0 || since < 0 || since >= lifetime) continue;
                    hits[count++] = new Vector4(crest.Point.x, crest.Point.z, since, Mathf.Clamp01(crest.Speed / 11));
                }
            }
        }

        public static void Move(Transform segment, int index, float age)
        {
            Pose pose = age < 0 ? new Pose(Center(index), Quaternion.identity) : Motion.Tracks[index].At(age);
            // Project the truss and rail extents on the vertical. Let the
            // opaque water occlude each corner before retiring the renderer.
            Vector3 up = Quaternion.Inverse(pose.rotation) * Vector3.up;
            float top = pose.position.y + Mathf.Abs(up.x) * 2.04f + Mathf.Abs(up.z) * 5.78f
                        + Mathf.Max(1.11f * up.y, -1.57f * up.y);
            bool visible = top >= ValleyFall.Water - .08f;
            if (segment.gameObject.activeSelf != visible) segment.gameObject.SetActive(visible);
            if (visible) segment.SetLocalPositionAndRotation(pose.position, pose.rotation);
        }

        public static Mesh Spray() => new ValleySpray().Bake(Motion);

        public static ValleyMesh Stubs()
        {
            var stubs = new ValleyMesh();
            var random = new System.Random(7195);
            float Range(float a, float b) => Mathf.Lerp(a, b, (float)random.NextDouble());
            foreach (int bank in new[] { -1, 1 })
            {
                Vector3 Point(float x, float y, float z) => new Vector3(bank * x, y, z);
                stubs.Box(9.82f * bank, -.106f, 0, .39f, .18f, 9.87f, 0x535b63);
                for (int i = -7; i <= 7; i++)
                {
                    float z = i * .64f;
                    float length = Range(.16f, 1.96f);
                    Vector3 root = Point(9.74f, -.26f, z);
                    Vector3 bend = Point(8.41f, -.42f, z);
                    Vector3 tip = Point(8.36f - length * .39f, -.42f - length, z + Range(-.19f, .19f));
                    stubs.Beam(root, bend, .21f, .12f, 0x485059);
                    stubs.Beam(bend, tip, .18f, .119f, 0x272d31);
                    stubs.Pipe(tip, tip + Point(-.08f, -.28f, .08f), .035f, 0x876a54, 6);
                }
                foreach (int rail in new[] { -1, 1 })
                {
                    float z = rail * 5.09f;
                    Vector3 foot = Point(9.45f, -.18f, z);
                    Vector3 knee = Point(7.96f, -.47f, z);
                    Vector3 end = Point(Range(6.3f, 7.24f), Range(-3.65f, -2.12f), z + Range(-.34f, .34f));
                    stubs.Beam(foot, knee, .54f, .36f, 0xb44621);
                    stubs.Beam(knee, end, .37f, .29f, 0x7f351d);
                    Vector3 brace = Point(8.19f, -1.54f, z);
                    stubs.Beam(brace, end, .17f, .14f, 0x38434a);
                    stubs.Pipe(knee, end + Point(-.26f, -.43f, .17f), .062f, 0xb6b8ac, 7);
                    stubs.Cable(foot + Vector3.up * .13f, end + Point(-.81f, -.7f, .18f),
                                Range(.91f, 1.76f), .063f, 0x141a1d, 10);
                    stubs.Cable(knee, brace, .88f, .031f, 0xb37d47, 8);
                    stubs.Housing(Point(9.48f, .19f, z), new Vector3(1.17f, .42f, .58f), .08f, .04f, 0x462622);
                    stubs.Box(9.48f * bank, .411f, z, .92f, .044f, .177f, 0xffff3706);
                }
            }
            return stubs;
        }
    }

    // Shared opaque fitting meshes inherit the same light, shadow and wear
    // response as the deck. The basin and ValleyScene's asset list own them.
    internal sealed class ValleyDebris
    {
        private readonly Transform[] pieces = new Transform[ValleyFall.Fittings];
        internal Transform Source(ValleyFall.Part kind) => pieces[(int)kind - 1];

        public ValleyDebris(Transform basin, Material alloy, List<Object> owned)
        {
            var shapes = new[] { Clevis(), Panel(), Tie() };
            owned.AddRange(shapes);
            for (int i = 0; i < pieces.Length; i++)
            {
                ValleyFall.Track track = ValleyCollapse.Motion.Tracks[ValleyCollapse.Sections + i];
                Mesh shape = shapes[(int)track.Kind - 1];
                var item = new GameObject(shape.name);
                item.SetActive(false);
                item.transform.SetParent(basin, false);
                item.AddComponent<MeshFilter>().sharedMesh = shape;
                var renderer = item.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = alloy;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                pieces[i] = item.transform;
            }
        }

        public void Present(float age)
        {
            for (int i = 0; i < pieces.Length; i++)
            {
                Transform piece = pieces[i];
                ValleyFall.Track track = ValleyCollapse.Motion.Tracks[ValleyCollapse.Sections + i];
                Pose pose = track.At(age);
                bool visible = age > track.Delay && pose.position.y + .64f >= ValleyFall.Water;
                if (piece.gameObject.activeSelf != visible) piece.gameObject.SetActive(visible);
                if (visible) piece.SetLocalPositionAndRotation(pose.position, pose.rotation);
            }
        }

        private static Mesh Clevis()
        {
            var mesh = new ValleyMesh();
            mesh.Housing(Vector3.zero, new Vector3(.47f, .34f, .26f), .072f, .046f, 0xbb4d24);
            mesh.Pipe(Vector3.back * .21f, Vector3.forward * .21f, .187f, 0x252f34, 12);
            mesh.Pipe(Vector3.back * .23f, Vector3.forward * .23f, .123f, 0xb8c0bc, 12);
            mesh.Pipe(Vector3.back * .24f, Vector3.forward * .24f, .07f, 0x232527, 8);
            return mesh.Bake("Sheared hinge pin");
        }

        private static Mesh Panel()
        {
            var mesh = new ValleyMesh();
            mesh.Housing(Vector3.zero, new Vector3(.77f, .12f, .47f), .069f, .03f, 0xc94d1b);
            mesh.Box(0, -.057f, .01f, .68f, .079f, .27f, 0x353634);
            mesh.Box(-.11f, .061f, 0, .12f, .012f, .39f, 0xf4e9cd, 16);
            mesh.Box(.11f, .061f, 0, .12f, .012f, .39f, 0xf4e9cd, 16);
            return mesh.Bake("Kick plate cover");
        }

        private static Mesh Tie()
        {
            var mesh = new ValleyMesh();
            mesh.Box(0, 0, 0, .94f, .14f, .059f, 0x475264);
            mesh.Box(-.034f, .088f, 0, .864f, .042f, .177f, 0x8a9699);
            mesh.Box(.034f, -.088f, 0, 1.02f, .042f, .177f, 0x60574f);
            mesh.Beam(new Vector3(.39f, .09f, 0), new Vector3(.51f, .16f, -.051f),
                      .174f, .043f, 0xb5ada0);
            return mesh.Bake("Broken cross tie");
        }
    }
}
