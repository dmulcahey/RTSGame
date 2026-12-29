#nullable enable
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Crossing
{
    // One small, private PhysX scene at load. Keep only the sampled poses.
    // Both views can seek backwards and pause without stepping the game world.
    internal sealed class ValleyFall
    {
        // The simulation surveys the mean surface in millimetres. All Valley
        // geometry, camera planes, effects and shader bindings use metres.
        public const float Water = RidgeCoast.Water * .001f;
        private const int Hz = 60;
        private const int Steps = 264; // 4.4 seconds of known event time.
        private const int Decks = ValleyCollapse.Sections;
        private static readonly int[] Release = { 24, 11, 0, 14, 29 };
        private static readonly Vector3 Current = new Vector3(0, 0, -.86f);
        private static readonly Vector3[] Keel =
        {
            new Vector3(-1.93f, -1.52f, -5.11f), new Vector3(1.93f, -1.52f, -5.11f),
            new Vector3(-1.93f, -1.52f, 5.11f), new Vector3(1.93f, -1.52f, 5.11f)
        };

        internal enum Part { Deck, Clevis, Panel, Tie }

        // The rescue bridge was sampled at y=0 along +X. Keep the same
        // surveyed frame for the seated steel, service shoes, picks, loose
        // bay and wetted corners. Length is the stretch along the truss,
        // Width is measured normal to it. Neither changes a mounted cart.
        internal readonly struct Deck
        {
            internal readonly Vector3 Origin;
            internal readonly Quaternion Rotation;
            internal readonly float Width, Length, Duration;
            internal readonly bool FieldShoes;
            private readonly float drop, time, cosine, sine, cart;
            // The sloping centre retains the original five independently
            // movable panels. Fixed approaches start at their outside edges.
            internal readonly float Extension;
            internal Vector3 Scale => new(Length, 1, Width);

            private Deck(Vector3 origin, float width, bool fieldShoes, int delta,
                float rise=0, float extension=0)
            {
                Origin = origin;
                Width = width;
                FieldShoes = fieldShoes;
                float slope = delta / (2f * RidgeLayout.Bank);
                float stretch = Mathf.Sqrt(1 + slope * slope);
                cosine = 1 / stretch;
                sine = slope * cosine;
                Length = fieldShoes ? stretch * (RidgeMap.ThirdHalf * .001f / ValleyCollapse.HalfSteel) : 1;
                Extension = extension;
                cart = fieldShoes ? ValleyWorks.SillCentre :
                    (RidgeMap.ThirdHalf + RidgeLayout.Bank - RidgeLayout.Clearance) * .0005f;
                // Ground Y increases southward. A positive yaw carries
                // local +X towards Unity -Z, the same direction.
                float half = .5f * Mathf.Atan(slope);
                Rotation = new Quaternion(0, Mathf.Sin(half), 0, Mathf.Cos(half));
                if (extension>0)
                {
                    // Only the centre panels tilt. Their projected run stays
                    // exactly four metres, including the missing middle leaf.
                    half = .5f * Mathf.Atan(rise);
                    Rotation = new Quaternion(0, 0, Mathf.Sin(half), Mathf.Cos(half));
                    Length = Mathf.Sqrt(1 + rise * rise);
                    cart = extension + ValleyCollapse.HalfSteel - RidgeLayout.Clearance * .001f;
                }
                // Stretch time by the square root of the drop ratio so
                // an upper shelf does not increase apparent gravity.
                drop = (origin.y - Water) / -Water;
                time = Mathf.Sqrt(drop);
                Duration = (float)Steps / Hz * time;
            }

            internal static int Lane(RidgeMap map, int span, in RidgePassage site, DuelView? view) =>
                // A builder can carry a different kit on repair. It must
                // not resize the existing bed or the loose steel in flight.
                view == null || map.FreePlacement && site.Built ? map.LaneClearance(span) : site.ReportedClearance(view);

            internal static Deck Survey(RidgeMap map, int span, in RidgePassage site, int lane)
            {
                bool proposal = site.Builder > 0 && !map.Open(span) && !site.Built;
                bool field = map.FreePlacement && span >= 2;
                int west = proposal ? site.Y : map.SpanNearY(span);
                int east = !field ? west : proposal ? site.FarY : map.SpanFarY(span);
                int x = map.SpanX(span);
                Vector3 origin = RidgeField.SpanPoint(map,span,x,west);
                if (span == RidgeMap.Upstream)
                {
                    var bridge = map.UpstreamDeck;
                    float overhang = map.SpanHalfLength(span)*.001f - ValleyCollapse.HalfSteel;
                    if (overhang<=0 || bridge.Y!=bridge.TY || bridge.TX<=bridge.X || bridge.HalfWidth<=0)
                        throw new System.InvalidOperationException("Invalid upstream bridge seats.");
                    float rise = (bridge.EndHeight-bridge.StartHeight)/(float)(bridge.TX-bridge.X);
                    return new Deck(origin,ValleyWorks.TidalScale(bridge),false,0,rise,overhang);
                }
                // Odd-millimetre end pairs have a half-millimetre midpoint.
                origin.z -= (east - west) * .0005f;
                if (field) origin.y += ValleyWorks.SillRise;
                float width = field ? lane * .001f / ValleyWorks.SourceLane : lane / (float)RidgeLayout.LaneHalfWidth;
                return new Deck(origin, width, field, east - west);
            }

            internal static Deck Straight => new(Vector3.zero, 1, false, 0);
            internal float Along(float projected) => projected / cosine;
            internal float ServiceOffset(int lane) =>
                // A tidal repair occupies one side of the closed lane.
                // No standing strip exists beyond its outer rail.
                Extension>0 ? (lane + RidgeLayout.Clearance) * .0005f :
                FieldShoes ? (lane + RidgeMap.BridgeHalfWidth) * .0005f :
                (lane + RidgeLayout.Clearance) * .001f;

            internal Vector3 ServicePoint(int bank, float lateral) =>
                Origin + Rotation * new Vector3(bank*(Extension>0 ? cart*Length : Along(cart)),0,lateral);

            internal bool Supports(float x, float z, float halfWidth)
            {
                x -= Origin.x;
                float dz = z - Origin.z;
                float half = FieldShoes ? RidgeLayout.Bank * .001f : RidgeMap.ThirdHalf * .001f;
                return Mathf.Abs(x * cosine - dz * sine) <= Along(half) + .001f &&
                    Mathf.Abs(x * sine + dz * cosine) <= halfWidth + .001f;
            }

            // Turn the replacement leaf about the installed hinge at its
            // true grade. Water-entry scaling applies only to falling steel.
            internal Pose Seat(Vector3 centre, Quaternion turn, float hinge)
            {
                var seated=Place(new Pose(centre,turn));
                if (hinge!=0)
                {
                    var pivot=Vector3.right*(hinge*Length);
                    seated.position+=Rotation*(pivot-turn*pivot);
                }
                return seated;
            }

            internal float Seconds(float age) => age * time;
            internal Pose At(Track track, float age) => Place(track.At(age / time));
            internal Pose Place(Pose pose)
            {
                pose.position.x *= Length;
                pose.position.z *= Width;
                // Gravity remains vertical even when the bearings sit on
                // different contours. Only the seated steel follows grade.
                float fall=pose.position.y*drop;
                pose.position.y=0;
                pose.position = Origin + Rotation * pose.position;
                pose.position.y+=fall;
                pose.rotation = Rotation * pose.rotation;
                return pose;
            }
        }

        private static readonly Deck Reference = Deck.Straight;

        internal readonly struct Entry
        {
            public readonly Vector3 Point;
            public readonly float Time, Speed;
            public Entry(Vector3 point, float time, float speed)
            {
                Point = point;
                Time = time;
                Speed = speed;
            }
        }

        internal sealed class Track
        {
            public readonly Part Kind;
            public readonly int Start;
            public readonly Vector3 Launch, Spin;
            public readonly Pose[] Keys = new Pose[Steps + 1];
            public float Delay => (float)Start / Hz;

            public Track(Part kind, int start, Vector3 origin, Vector3 velocity, Vector3 spin)
            {
                Kind = kind;
                Start = start;
                Launch = velocity;
                Spin = spin;
                Keys[0] = new Pose(origin, Quaternion.identity);
            }

            public Pose At(float age)
            {
                if (age <= Delay) return Keys[0];
                if (age >= (float)Steps / Hz) return Keys[Steps];
                float frame = age * Hz;
                int first = Mathf.Min(Steps - 1, (int)frame);
                Pose a = Keys[first], b = Keys[first + 1];
                return new Pose(Vector3.Lerp(a.position, b.position, frame - first),
                                Quaternion.Slerp(a.rotation, b.rotation, frame - first));
            }

            // Entry times differ across the girder as it rolls into the water.
            public bool TryEntry(Vector3 local, out Entry entry) => TryEntry(Reference, local, out entry);

            internal bool TryKeel(in Deck deck, int corner, out Entry entry)
            {
                var local = Vector3.Scale(Keel[corner], deck.Scale);
                return TryEntry(deck, local, out entry);
            }

            private bool TryEntry(in Deck deck, Vector3 local, out Entry entry)
            {
                var first = deck.Place(Keys[0]);
                Vector3 a = first.position + first.rotation * local;
                for (int i = Start + 1; i <= Steps; i++)
                {
                    var pose = deck.Place(Keys[i]);
                    Vector3 b = pose.position + pose.rotation * local;
                    if (b.y <= Water)
                    {
                        float fraction = (a.y - Water) / (a.y - b.y);
                        Vector3 point = Vector3.Lerp(a, b, fraction);
                        point.y = Water;
                        entry = new Entry(point, deck.Seconds((i - 1 + fraction) / Hz),
                            (a.y - b.y) * Hz / deck.Seconds(1));
                        return true;
                    }
                    a = b;
                }
                entry = default;
                return false;
            }
        }

        public const int PerJoint = 3, Fittings = (Decks + 1) * PerJoint;
        public readonly Track[] Tracks = new Track[Decks + Fittings];

        public ValleyFall()
        {
            for (int i = 0; i < Decks; i++)
            {
                int sign = i < 2 ? -1 : 1;
                bool end = i == 0 || i == 4;
                Vector3 velocity = new Vector3(end ? -sign * 1.43f : -.09f, -.36f, i == 2 ? -.46f : -.17f);
                Vector3 spin = new Vector3((i % 2 == 0 ? -.15f : .21f), .041f * sign,
                    i == 2 ? -.38f : sign * (end ? 1.43f : .95f));
                Tracks[i] = new Track(Part.Deck, Release[i], ValleyCollapse.Center(i), velocity, spin);
            }

            // At each of the six expansion joints, throw a pin housing, an
            // enamel cover and a broken tie. The two rails fail out of phase.
            var random = new System.Random(8437);
            float Range(float a, float b) => Mathf.Lerp(a, b, (float)random.NextDouble());
            for (int joint = 0; joint <= Decks; joint++)
            {
                int bank = joint < 3 ? -1 : 1;
                float x = Mathf.Clamp((joint - 2.5f) * 4, -8.44f, 8.44f);
                int start = Release[joint < 3 ? joint : joint - 1];
                int side = joint % 2 == 0 ? 1 : -1;
                for (int j = 0; j < PerJoint; j++)
                {
                    Vector3 origin = new Vector3(x, j == 2 ? .13f : .63f,
                        j == 2 ? Range(-3.2f, 3.2f) : side * (j == 0 ? 5.33f : -5.1f));
                    var velocity = new Vector3(-bank * Range(.44f, 2.94f), Range(2.1f, 5.32f),
                                               Mathf.Sign(origin.z) * Range(1.37f, 3.95f));
                    var spin = new Vector3(Range(-8, 8), Range(-6, 6), side * Range(4.1f, 9.2f));
                    Tracks[Decks + joint * PerJoint + j] = new Track((Part)(j + 1), start + j * 2, origin, velocity, spin);
                }
            }

            Scene scene = SceneManager.CreateScene("Meridian fall", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            try
            {
                Simulate(scene);
            }
            finally
            {
                ReleaseProxies(scene);
            }
        }

        private static void ReleaseProxies(Scene scene)
        {
            // CommandPost.Awake can bake the fall before its own scene
            // counts as loaded. Unity refuses to unload the only scene.
            // Keep the sampled tracks usable immediately in either case.
            if (Application.isPlaying && SceneManager.loadedSceneCount == 1)
                SceneManager.sceneLoaded += AfterLoad;
            else Unload();

            void AfterLoad(Scene loaded, LoadSceneMode mode)
            {
                if (loaded == scene) return;
                SceneManager.sceneLoaded -= AfterLoad;
                if (scene.IsValid() && scene.isLoaded) Unload();
            }

            void Unload()
            {
                var release = SceneManager.UnloadSceneAsync(scene);
                if (release == null) Debug.LogError("Fall physics scene unload refused.");
                else release.completed += _ =>
                {
                    if (scene.IsValid() && scene.isLoaded) Debug.LogError("Fall physics scene still loaded.");
                    else Debug.Log("Fall physics scene released.");
                };
            }
        }

        private static BoxCollider Box(Scene scene, Vector3 position, Vector3 size)
        {
            var root = new GameObject("Fall proxy");
            SceneManager.MoveGameObjectToScene(root, scene);
            root.transform.position = position;
            var box = root.AddComponent<BoxCollider>();
            box.size = size;
            return box;
        }

        private void Simulate(Scene scene)
        {
            PhysicsScene physics = scene.GetPhysicsScene();
            // The end decks kick up against the two headwalls before slipping
            // free. Only the road and bearing surfaces transmit contact loads.
            foreach (int sign in new[] { -1, 1 })
                Box(scene, new Vector3(sign * 9.64f, -2.88f, 0), new Vector3(1.85f, 4.94f, 13.47f));

            var bodies = new Rigidbody[Tracks.Length];
            for (int i = 0; i < Tracks.Length; i++)
            {
                Track track = Tracks[i];
                bool slab = track.Kind == Part.Deck;
                Vector3 size = track.Kind switch
                {
                    Part.Deck => new Vector3(3.89f, .36f, 10.32f),
                    Part.Clevis => new Vector3(.45f, .39f, .36f),
                    Part.Panel => new Vector3(.77f, .15f, .47f),
                    _ => new Vector3(.93f, .17f, .15f)
                };
                BoxCollider box = Box(scene, track.Keys[0].position, size);
                if (slab) box.center = Vector3.down * .18f;
                var body = box.gameObject.AddComponent<Rigidbody>();
                body.mass = slab ? 14800 : track.Kind == Part.Panel ? 8 : 27;
                body.isKinematic = true;
                body.detectCollisions = slab;
                body.maxAngularVelocity = 14;
                bodies[i] = body;
            }

            for (int step = 0; step < Steps; step++)
            {
                for (int i = 0; i < bodies.Length; i++)
                {
                    Track track = Tracks[i];
                    if (step < track.Start) continue;
                    Rigidbody body = bodies[i];
                    if (step == track.Start)
                    {
                        body.detectCollisions = true;
                        body.isKinematic = false;
                        body.linearVelocity = track.Launch;
                        body.angularVelocity = track.Spin;
                    }
                    if (track.Kind == Part.Deck) DisplaceWater(body);
                    else if (track.Kind == Part.Panel)
                    {
                        // A thin cover traps air for a moment. Dampen the fall,
                        // carry it with the current, then let the cavity flood.
                        float age = (float)(step - track.Start) / Hz;
                        float wet = Mathf.Clamp01((Water + .16f - body.position.y) * 3.3f);
                        float air = Mathf.SmoothStep(1, 0, Mathf.InverseLerp(2.61f, 3.26f, age));
                        body.linearDamping = wet * (2 + 14 * air);
                        body.angularDamping = .08f + wet * 4;
                        Vector3 force = Current * body.linearDamping + Vector3.up * (wet * air * 29);
                        body.AddForce(force, ForceMode.Acceleration);
                    }
                    else if (body.position.y < Water)
                    {
                        body.linearDamping = 2;
                        body.angularDamping = 3;
                        body.AddForce(Current * body.linearDamping, ForceMode.Acceleration);
                    }
                }
                physics.Simulate(1f / Hz);
                for (int i = 0; i < bodies.Length; i++)
                    Tracks[i].Keys[step + 1] = new Pose(bodies[i].position, bodies[i].rotation);
            }
        }

        private static void DisplaceWater(Rigidbody body)
        {
            Vector3 origin = body.position;
            Quaternion rotation = body.rotation;
            float wet = 0;
            foreach (Vector3 local in Keel)
            {
                Vector3 corner = origin + rotation * local;
                float depth = Mathf.Clamp01((Water - corner.y) / .94f);
                if (depth <= 0) continue;
                // Load at the first immersed corner checks the roll before the
                // opposite rail strikes. The heavy deck still sinks completely.
                float pressure = Mathf.Clamp(2.8f - .89f * body.GetPointVelocity(corner).y, 0, 15);
                body.AddForceAtPosition(Vector3.up * (pressure * depth * .25f * body.mass), corner);
                wet += depth * .25f;
            }
            body.linearDamping = 1.27f * wet;
            body.angularDamping = .06f + 1.27f * wet;
            if (wet > 0) body.AddForce(Current * body.linearDamping, ForceMode.Acceleration);
        }
    }
}
