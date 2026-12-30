#if UNITY_INCLUDE_TESTS
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;
using Batch = Crossing.RidgeEffects.TraceBatch;
using Gun = Crossing.RidgeEffects.Gun;
using Pool = Crossing.RidgeEffects.TracePool;

namespace Crossing.Editor
{
    public sealed class RidgeTraceBatchTests
    {
        private static BattleEvent Shot(int serial = 1) => new()
        {
            Serial = serial, Tick = 74, Source = 10, Target = 20, Outcome = RidgeImpactOutcome.Hull, Damage = 9
        };

        private static int Fire(Pool pool, BattleEvent shot, float x = 0, float now = 0) =>
            pool.Add(shot, new Vector3(x, 2, 0), new Vector3(x + 60, 3, 10), 20, now,
                new Gun(true, Hull.Patrol));

        private static void Inside(Bounds bounds, Vector3 point)
        {
            Vector3 min = bounds.min, max = bounds.max;
            Assert.IsTrue(min.x <= point.x && point.x <= max.x && min.y <= point.y &&
                point.y <= max.y && min.z <= point.z && point.z <= max.z);
        }

        [Test]
        public void CapturedShotsUseTheObservedTickWhileOrdinaryPlayInterpolates()
        {
            // Empty authorized views isolate the real clock without terrain samples.
            var before = new DuelView { Tick = 60 }.PairedView();
            var shot = new DuelView { Tick = 61 }.PairedView();
            foreach (float delta in new[] { 0f, 1f / 120, 1f / Duel.Rate, .1f })
            {
                var motion = new RidgeMotion();
                Assert.AreEqual(0f, motion.Advance(before, null!, delta, 0, true));
                Assert.AreEqual(60f / Duel.Rate, motion.Seconds);
                Assert.AreEqual(1f / Duel.Rate, motion.Advance(shot, null!, delta, 0, true));
                Assert.AreEqual(0f, motion.Advance(shot, null!, delta, 0, true));
                Assert.AreEqual(61f / Duel.Rate, motion.Seconds);
                Assert.AreEqual(0f, motion.Advance(before, null!, delta, 0, true));
                Assert.IsTrue(motion.NewSession);
            }
            var ordinary = new RidgeMotion();
            ordinary.Advance(before, null!, .1f, 0, false);
            Assert.AreEqual(58f / Duel.Rate, ordinary.Seconds);
            ordinary.Advance(before, null!, .1f, 0, false);
            Assert.AreEqual(.45f / Duel.Rate, ordinary.Advance(shot, null!, .5f / Duel.Rate, 0, false), .000001f);
            Assert.AreEqual(60.45f / Duel.Rate, ordinary.Seconds, .000001f);
            Assert.AreEqual(0f, ordinary.Advance(new DuelView { Tick = 61, Seat = 1 }.PairedView(), null!, .1f, 0, true));
            Assert.IsTrue(ordinary.NewSession);
            Assert.AreEqual(61f / Duel.Rate, ordinary.Seconds);
        }

        [Test]
        public void RedactedLaunchCannotEnterEitherRenderer()
        {
            foreach (bool batched in new[] { false, true })
            {
                using var pool = new Pool(batched);
                var hidden = Shot();
                hidden.Source = -1;
                Assert.AreEqual(-1, Fire(pool, hidden));
                var repair = Shot();
                repair.Repaired = 8;
                Assert.AreEqual(-1, Fire(pool, repair));
                Assert.AreEqual(0, pool.Count);
                Assert.AreEqual(0, Fire(pool, Shot()));
                Assert.AreEqual(1, pool.Count);
            }
        }

        // Feed both paths a valid muzzle point and a tempting nonzero line.
        // Neither supplied geometry nor an allocated slot can turn it into a beam.
        [Test]
        public void OnlyInstantReceiptsCanExposeARibbon()
        {
            var launch = new BattleEvent { Phase=RidgeEventPhase.Launch, Tick=1, Source=10, Target=-1,
                Serial=1, LaunchSerial=1, BoreX=short.MaxValue, Z=1200, TZ=1200 };
            var segment = new BattleEvent { Phase=RidgeEventPhase.Segment, Tick=2, Source=-1, Target=-1,
                Serial=2, LaunchSerial=1, Z=1200, TZ=1200, TX=1000 };
            var end = new BattleEvent { Phase=RidgeEventPhase.Expire, Tick=2, Source=-1, Target=-1,
                Serial=3, LaunchSerial=1, Z=1200, TZ=1200, X=1000, TX=1000 };
            var impact = end;
            impact.Phase=RidgeEventPhase.Impact;
            impact.Target=20;
            impact.Outcome=RidgeImpactOutcome.Hull;
            impact.Damage=1;
            var instant=Shot(4);
            instant.Outcome=RidgeImpactOutcome.Hull;
            foreach (bool batched in new[] { false, true })
            {
                using var pool=new Pool(batched);
                foreach (var fact in new[] { launch, segment, end, impact })
                {
                    Assert.IsTrue(fact.ValidPayload());
                    Assert.AreEqual(-1,pool.Add(fact,Vector3.zero,Vector3.right,20,0,new Gun(true,Hull.Patrol)));
                }
                Assert.AreEqual(0,pool.Allocated);
                Assert.AreEqual(0,pool.Dropped);
                Assert.AreEqual(0,pool.Add(instant,Vector3.zero,Vector3.right,20,0,new Gun(true,Hull.Heavy)));
                Assert.AreEqual(1,pool.Count);
                Assert.IsTrue(pool.Live[0].Gun.Heavy);
            }
        }

        [Test]
        public void FrozenReplacementRetiresBothSightingsAndScrubsTheBorrowedPrefix()
        {
            using var pool = new Pool(true);
            using var batch = new Batch(ColorSpace.Gamma);
            var sourceLost = Shot();
            sourceLost.Source = 11;
            var targetLost = Shot(2);
            targetLost.Target = 21;
            var terminal = Shot(3);
            terminal.Target = 21;
            terminal.Lethal = true;
            int a = Fire(pool, sourceLost), b = Fire(pool, targetLost), c = Fire(pool, terminal);
            batch.Gather(pool);
            Assert.AreEqual(3, batch.Count);
            var kept = new HashSet<int> { 10, 20 };
            Assert.IsFalse(pool.Advance(a, 0, false, kept));
            Assert.IsFalse(pool.Advance(b, 0, false, kept));
            Assert.IsTrue(pool.Advance(c, 0, false, kept));
            batch.Gather(pool);
            Assert.AreEqual(1, batch.Count);
            Assert.AreEqual(terminal.Serial, batch.Samples[0].Serial);
            Assert.AreEqual(0, batch.Samples[1].Serial);
            Assert.AreEqual(0, batch.Samples[2].Serial);
            Assert.AreEqual(0, pool.Live[a].Source);
            Assert.AreEqual(0, pool.Live[b].Target);
            uint seed = batch.Samples[0].Seed;
            pool.Clear();
            batch.Gather(pool);
            Assert.AreEqual(0, batch.Count);
            Assert.AreEqual(0, batch.Occupied);
            Assert.AreEqual(Vector3.zero, batch.WorldBounds.size);
            Assert.AreEqual(0, batch.Samples[0].Serial);
            Assert.AreEqual(0, Fire(pool, terminal));
            batch.Gather(pool);
            Assert.AreEqual(seed, batch.Samples[0].Seed);
            Assert.AreNotEqual(0u, seed);
        }

        private static (int West, int East, DuelView First, DuelView Hidden, DuelView Again, RecordedMatch Clip)
            ObserveReciprocalRetreat()
        {
            const int seed = 68231, west = 17, east = 16;
            var values = RidgeConfig.Standard.ToArray();
            void Set(string key, int value) => values[RidgeConfig.IndexOf(key)] = value;
            Set("startAlloy", 310);
            Set("sightPercent", 50);
            Set("rangePercent", 110);
            Set("weatherTicks", 0);
            Set("highSight", 0);
            int speed = RidgeConfig.IndexOf("speedPercent");
            values[speed] = RidgeConfig.Setting(speed).Max;
            if (!RidgeConfig.TryCreate(values, out var rules))
                throw new InvalidOperationException("Invalid reciprocal Guard rules.");

            var survey = RidgeMap.Generate(seed);
            var (game, goals) = GuardEncounter.Opening(survey, rules, west, east);
            GuardEncounter.Approach(game, west, east, chosen: goals);
            bool Sees(int seat, int id) => game.View(seat).ReportedContact(id) != null;
            void Need(bool ok, string reason)
            {
                if (!ok) throw new InvalidOperationException($"{reason} on {survey.Code} at tick {game.Tick}.");
            }
            bool Mutual() => Sees(0, east) && Sees(1, west);
            bool Hidden() => !Sees(0, east) && !Sees(1, west);
            void Order(int seat, Directive order) => Need(game.Apply(seat, order), $"Guard {order.Action} refused");
            void March((int X, int Y) point) => Order(0, new Directive(Maneuver.March, west, point.X, point.Y));
            void Until(Func<bool> condition, string reason)
            {
                int deadline = game.Tick + 12 * Duel.Rate;
                while (game.Tick < deadline && !condition()) game.Step();
                Need(condition(), reason);
            }

            // The approach has a retained contact from each actual seat. Put
            // the west Guard just beyond that contact on the same legal ground.
            Need(Mutual(), "Missing starting Guard contact");
            var view = game.View(0);
            var own = view.ReportedContact(west)!;
            var rival = view.ReportedContact(east)!;
            var map = view.Layout;
            double dx = own.X - rival.X, dy = own.Y - rival.Y;
            double separation = Math.Sqrt(dx * dx + dy * dy);
            Need(separation > 0, "Overlapping Guard stands");
            int reach = Math.Max(rules.Sight(Hull.Patrol), rules.Range(Hull.Patrol)) + map.Scale.Gap(Hull.Patrol, Hull.Patrol);
            (int X, int Y) RetreatPoint()
            {
                // Check a small local fan. Both directions must be contiguous
                // sweeps before the ordinary orders are submitted.
                foreach (double turn in new[] { 0d, -.2, .2 })
                {
                    var x = rival.X + (int)Math.Round(reach * (dx * Math.Cos(turn) - dy * Math.Sin(turn)) / separation);
                    var y = rival.Y + (int)Math.Round(reach * (dy * Math.Cos(turn) + dx * Math.Sin(turn)) / separation);
                    if (!RidgeConvoy.Fits(map, Hull.Patrol, x, y)) continue;
                    if (RidgeConvoy.Plan(map, Hull.Patrol, own.X, own.Y, x, y) is { Count: 1 } &&
                        RidgeConvoy.Plan(map, Hull.Patrol, x, y, own.X, own.Y) is { Count: 1 })
                        return (x, y);
                }
                throw new InvalidOperationException($"No local Guard retreat from {goals[0]} on {survey.Code}.");
            }
            March(RetreatPoint());
            Until(Hidden, "Retreat did not break both contacts");
            var outside = game.View(0).ReportedContact(west)!;

            // Record only the short return, volley and physical retreat.
            // At the saved origin both participants have real prior knowledge.
            using var history = game.Record(snapshotEvery: 1, watch: true);
            Order(0, new Directive(Maneuver.Stance, west, (int)FirePolicy.Free));
            Order(1, new Directive(Maneuver.Stance, east, (int)FirePolicy.Free));
            March(goals[0]);
            Until(() => Sees(0, east), "No Guard sight on return");
            Need(Mutual(), "Return sight is asymmetric");
            var first = game.View(0);
            var launches = first.Events.Where(e => e.Tick == first.Tick && e.Phase == RidgeEventPhase.Launch).ToArray();
            Need(launches.Length == 2 && launches.Any(e => e.Source == west) && launches.Any(e => e.Source == east),
                "Missing same-tick reciprocal launches");

            March((outside.X, outside.Y));
            game.Step();
            var hidden = game.View(0);
            Need(Hidden(), "The first retreat tick retained contact");
            March(goals[0]);
            game.Step();
            var again = game.View(0);
            Need(Mutual(), "The first return tick did not reacquire both contacts");
            Need(again.ReportedContact(east) is { } reacquired &&
                !reacquired.SameSighting(first.ReportedContact(east)), "Return retained the retired sighting");
            return (west, east, first, hidden, again, history.Capture());
        }

        [Test]
        public void RetreatDuringReciprocalFireRevokesBothBeamsAndSeekClearsTheBurst()
        {
            var (west, east, first, hidden, again, clip) = ObserveReciprocalRetreat();
            Assert.IsNull(RidgeSelection.Find(hidden, east));
            var rival = RidgeSelection.Find(again, east)!;
            Assert.IsNotNull(rival);
            Assert.IsFalse(rival.SameSighting(RidgeSelection.Find(first, east)));

            using var pool = new Pool(true);
            using var batch = new Batch(ColorSpace.Gamma);
            // Preserve the production disclosure cut, including a seek to
            // the shot. A travelling Guard round must never enter this pool.
            var launches=first.Events.Where(e=>e.Tick==first.Tick && e.Phase==RidgeEventPhase.Launch).ToArray();
            CollectionAssert.AreEquivalent(new[]{west,east},launches.Select(e=>e.Source));
            void Launch(DuelView view)
            {
                var seen=view.Events.Where(e=>e.Tick==first.Tick && e.Phase==RidgeEventPhase.Launch).ToArray();
                CollectionAssert.AreEqual(launches,seen);
                foreach (var launch in seen)
                {
                    var actor=RidgeSelection.Find(view,launch.Source)!;
                    var victim=RidgeSelection.Find(view,actor.Id==west ? east : west)!;
                    Assert.IsTrue(launch.ValidPayload() && launch.Target==-1 && launch.LaunchSerial==launch.Serial &&
                        actor.InSighting(launch) && !rival.InSighting(launch));
                    var start=RidgeField.World(actor.X,actor.Y);
                    var end=RidgeField.World(victim.X,victim.Y);
                    bool far=view.FactionOf(actor.Seat)==Side.FarShore;
                    Assert.AreEqual(-1,pool.Add(launch,start,end,20,0,new Gun(far,Hull.Patrol)));
                    // Stage reciprocal instant fire at the same disclosed
                    // endpoints, independently of the flight receipts.
                    var shot=new BattleEvent { Serial=launch.Serial, Tick=launch.Tick, Source=actor.Id,
                        Target=victim.Id, X=actor.X, Y=actor.Y, TX=victim.X, TY=victim.Y,
                        Damage=1, Outcome=RidgeImpactOutcome.Hull };
                    Assert.IsTrue(victim.InSighting(shot));
                    if (shot.Target==east)
                    {
                        Assert.AreSame(victim,RidgeSelection.ImpactTarget(view,null,shot));
                        Assert.IsNull(RidgeSelection.ImpactTarget(again,view,shot));
                    }
                    Assert.GreaterOrEqual(pool.Add(shot,start,end,20,0,new Gun(far,Hull.Heavy)),0);
                }
                batch.Gather(pool);
                CollectionAssert.AreEquivalent(new[] { west, east },
                    pool.Live.Slice(0, pool.Allocated).ToArray().Where(t => t.Until > 0).Select(t => t.Source));
                Assert.AreEqual(2, batch.Count);
            }
            // A held live cut still owns both endpoints. Clear these
            // positive-control samples before exercising contact loss.
            Launch(first);
            var held = new HashSet<int>(first.Units.Where(u => u.Health > 0).Select(u => u.Id));
            for (int i = 0; i < pool.Allocated; i++)
                Assert.IsTrue(pool.Advance(i, 0, false, held));
            batch.Gather(pool);
            Assert.AreEqual(2, batch.Count);
            pool.Clear();

            foreach (var report in new[] { hidden, again })
            {
                Launch(first);
                // Also test a client which missed the intermediate hidden frame.
                var continuity = new HashSet<int>(report.Units.Where(u => u.Health > 0 &&
                    u.SameSighting(RidgeSelection.Find(first, u.Id))).Select(u => u.Id));
                float age = (report.Tick - first.Tick) / (float)Duel.Rate;
                for (int i = 0; i < pool.Allocated; i++)
                {
                    Assert.Less(age, pool.Live[i].Until, "The beam expired before the sight cut.");
                    Assert.IsTrue(pool.Advance(i, age, true, null));
                    Assert.IsFalse(pool.Advance(i, age, false, continuity));
                }
                batch.Gather(pool);
                Assert.AreEqual(0, batch.Count);
                Assert.AreEqual(0, batch.Occupied);
                Assert.IsTrue(batch.Samples.All(s => s.Equals(default(RidgeTraceSample))));
            }

            var watch = new RidgeWatch(clip);
            watch.Seek(first.Tick - 1);
            watch.SingleStep();
            Launch(watch.Display(0));
            watch.Seek(first.Tick - 1);
            pool.Clear();
            batch.Gather(pool);
            Assert.AreEqual(0, batch.Count);
            Assert.AreEqual(0, pool.Allocated);
            Assert.IsTrue(batch.Samples.All(s => s.Equals(default(RidgeTraceSample))));
            watch.SingleStep();
            Launch(watch.Display(0));
        }

        [Test]
        public void PoolsAgreeOnTheSamePresentationClockAndWholeVolley()
        {
            using var reference = new Pool(false);
            using var batched = new Pool(true);
            using var batch = new Batch(ColorSpace.Gamma);
            for (int i = 0; i < BattleEvent.Limit; i++)
            {
                var shot = Shot(i + 1);
                Assert.AreEqual(i, Fire(reference, shot, 4));
                Assert.AreEqual(i, Fire(batched, shot, 4));
            }
            Assert.AreEqual(-1, Fire(reference, Shot(BattleEvent.Limit + 1)));
            Assert.AreEqual(1, reference.Dropped);
            Assert.AreEqual(0, batched.Dropped);
            batch.Gather(batched);
            Assert.AreEqual(BattleEvent.Limit, batch.Count);
            Assert.AreEqual(1, batch.Occupied);
            var duration = batch.Samples[0].Duration;
            for (int i = 0; i < BattleEvent.Limit; i++)
            {
                Assert.IsTrue(reference.Advance(i, duration / 2, true, null));
                Assert.IsTrue(batched.Advance(i, duration / 2, true, null));
                Assert.IsTrue(batched.Advance(i, duration / 2, false, null));
                Assert.AreEqual(.5f, reference.Live[i].Energy);
                Assert.AreEqual(reference.Live[i].Energy, batched.Live[i].Energy);
                Assert.AreEqual(reference.Live[i].Sample.Width, batched.Live[i].Sample.Width);
                Assert.AreEqual(reference.Live[i].Sample.Seed, batched.Live[i].Sample.Seed);
            }
            batch.Gather(batched);
            Assert.AreEqual(duration / 2, batch.Samples[0].Duration);
            for (int i = 0; i < BattleEvent.Limit; i++)
                Assert.IsFalse(batched.Advance(i, duration, true, null));
            batch.Gather(batched);
            Assert.AreEqual(0, batch.Count);
            for (int i = 0; i < BattleEvent.Limit; i++)
                Assert.GreaterOrEqual(Fire(batched, Shot(BattleEvent.Limit + 2 + i), -12, duration), 0);
            Assert.AreEqual(BattleEvent.Limit, batched.Count);
            Assert.AreEqual(BattleEvent.Limit, batched.Allocated);
        }

        [Test]
        public void AFullBacklogSurvivesBeforeTheExplicitOverflowAndClears()
        {
            using var pool = new Pool(true);
            using var batch = new Batch(ColorSpace.Gamma);
            int capacity = Math.Max(BattleEvent.Limit, BattleEvent.Backlog);
            Assert.AreEqual(capacity, batch.Samples.Length);
            for (int i = 0; i < capacity - 1; i++) Assert.AreEqual(i, Fire(pool, Shot(i + 1)));
            var lost = Shot(capacity);
            lost.Target++;
            int final = Fire(pool, lost);
            Assert.AreEqual(capacity - 1, final);
            var hidden = Shot(capacity + 1);
            hidden.Source = -1;
            Assert.AreEqual(-1, Fire(pool, hidden));
            Assert.AreEqual(0, pool.Dropped, "A private launch must not consume or disclose capacity.");
            Assert.AreEqual(-1, Fire(pool, Shot(capacity + 2)));
            batch.Gather(pool);
            Assert.AreEqual(capacity, batch.Count);
            Assert.AreEqual(1, pool.Dropped);
            for (int i = 0; i < capacity; i++) Assert.AreEqual(i + 1, batch.Samples[i].Serial);
            Assert.AreEqual(1, batch.Occupied);
            var draw = batch.Append(0, 0, batch.Main, Vector3.up * 5, Vector3.forward, Vector3.up, false);
            Assert.AreEqual(4 * capacity, draw.vertexCount);
            Assert.AreEqual(6 * capacity, draw.indexCount);

            // Free exactly one live slot by revoking a target. Its successor
            // must fit without displacing any other disclosure or changing age.
            var common = Shot();
            var sight = new HashSet<int> { common.Source, common.Target };
            float age = batch.Samples[0].Duration / 2;
            for (int i = 0; i < capacity; i++)
                Assert.AreEqual(i != final, pool.Advance(i, age, true, sight));
            batch.Gather(pool);
            Assert.AreEqual(capacity - 1, batch.Count);
            Assert.AreEqual(default(RidgeTraceSample), batch.Samples[batch.Count]);
            var next = Shot(capacity + 3);
            Assert.AreEqual(final, Fire(pool, next, now: age));
            batch.Gather(pool);
            Assert.AreEqual(capacity, batch.Count);
            Assert.AreEqual(1, pool.Dropped);
            Assert.AreEqual(next.Serial, batch.Samples[final].Serial);
            Assert.AreEqual(1, pool.Live[final].Energy);
            for (int i = 0; i < final; i++)
            {
                Assert.AreEqual(i + 1, batch.Samples[i].Serial);
                Assert.AreEqual(.5f, pool.Live[i].Energy);
            }
            pool.Clear();
            batch.Gather(pool);
            Assert.AreEqual(0, pool.Dropped);
            Assert.AreEqual(0, batch.Count);
            foreach (var s in batch.Samples) Assert.AreEqual(0, s.Serial);
        }

        [Test]
        public void OnlyTheOptionalBoreLightYieldsToALargerProjection()
        {
            float[] light = { .5f, .04f, .021f, .18f };
            Assert.AreEqual(-1, RidgeEffects.LightBudget.Slot(light, .7f, false));
            Assert.AreEqual(-1, RidgeEffects.LightBudget.Slot(light, .021f, true));
            Assert.AreEqual(2, RidgeEffects.LightBudget.Slot(light, .1f, true));
            light[3] = 0;
            Assert.AreEqual(3, RidgeEffects.LightBudget.Slot(light, .7f, true));
        }

        [Test]
        public void SkippedRegionsDoNotOpenHolesInEitherLens()
        {
            using var pool = new Pool(true);
            using var batch = new Batch(ColorSpace.Gamma);
            for (int i = 0; i < 5; i++) Fire(pool, Shot(i + 1), i * 64);
            Fire(pool, Shot(6), 64);
            batch.Gather(pool);
            var direct = batch.Append(1, 0, batch.Main, Vector3.up, Vector3.forward, Vector3.up, false);
            var right = batch.Append(4, direct.vertexCount / 4, batch.Main, Vector3.up, Vector3.forward, Vector3.up, false);
            var mirror = batch.Append(4, 0, batch.Mirror, Vector3.down, Vector3.forward, Vector3.up, false);
            Assert.AreEqual(2 * 6, direct.indexCount);
            Assert.AreEqual(direct.indexCount, right.indexStart);
            Assert.AreEqual(direct.vertexCount, right.firstVertex);
            Assert.AreEqual(0, mirror.indexStart);
            Assert.AreEqual(0, mirror.firstVertex);
            Assert.AreEqual(right.indexCount, mirror.indexCount);
            Inside(mirror.bounds, batch.Samples[5].End);
        }

        [Test]
        public void SpillBoundsIncludeEveryLongCrossingAndPreserveDistinctSeeds()
        {
            using var pool = new Pool(true);
            using var batch = new Batch(ColorSpace.Gamma);
            for (int i = 0; i < Batch.Regions + 8; i++) Fire(pool, Shot(i + 1), i * 64 - 1);
            Fire(pool, Shot(99), -2);
            batch.Gather(pool);
            Assert.AreEqual(Batch.Regions, batch.Occupied);
            Assert.AreEqual(2, batch.Areas[0].Count);
            Assert.AreEqual(9, batch.Areas[Batch.Regions - 1].Count);
            var seeds = new HashSet<uint>();
            for (int r = 0; r < batch.Occupied; r++)
            {
                var region = batch.Areas[r];
                for (int i = region.First; i < region.First + region.Count; i++)
                {
                    var s = batch.Samples[i];
                    Assert.IsTrue(seeds.Add(s.Seed));
                    Inside(region.Bounds, s.Start);
                    Inside(region.Bounds, s.End);
                    Inside(batch.WorldBounds, s.End);
                }
            }
            Assert.AreEqual(pool.Count, seeds.Count);
        }

        [Test, Category("UnityEngine")]
        public void RibbonMatchesTheNativeLineColorsAtBothEndsAndThroughFade()
        {
            var owner = new GameObject("Trace color reference");
            var baked = new Mesh();
            var ink = new Material(Resources.Load<Shader>("RidgeImpulse"));
            try
            {
                var lens = owner.AddComponent<Camera>();
                lens.enabled = false;
                var line = owner.AddComponent<LineRenderer>();
                line.useWorldSpace = true;
                ink.SetFloat("_Ribbon", 1);
                line.sharedMaterial = ink;
                var paint = new MaterialPropertyBlock();
                var bound = new MaterialPropertyBlock();
                const string spanKey = "_RidgeLineSpan";
                Assert.AreEqual(new Vector4(1, 1, 0, 0), ink.GetVector(spanKey));
                var start = Vector3.forward * 5;
                var end = start + Vector3.right * 5;
                line.positionCount = 2;
                line.SetPosition(0, start);
                line.SetPosition(1, end);
                using var batch = new Batch();
                var vertices = new Batch.Vertex[4];
                // One byte allows rounding the input gradient before or after
                // transfer to working space. Compare alpha independently.
                void Same(Color32 native, Color32 actual)
                {
                    Assert.AreEqual(native.r, actual.r, 1);
                    Assert.AreEqual(native.g, actual.g, 1);
                    Assert.AreEqual(native.b, actual.b, 1);
                    Assert.AreEqual(native.a, actual.a, 1);
                }
                foreach (bool bronze in new[] { true, false })
                foreach (var mount in new[] { Hull.Patrol, Hull.Heavy, Hull.Cutter })
                foreach (float energy in new[] { 1f, .5f, .125f, 1f })
                {
                    var gun = new Gun(bronze, mount);
                    RidgeEffects.SetLineProfile(line, paint, gun, Vector3.Distance(start, end));
                    RidgeEffects.Expose(line, gun, energy);
                    var taper = line.widthCurve;
                    Assert.AreEqual(gun.StartScale / gun.EndScale, taper.Evaluate(0) / taper.Evaluate(1), .00001f);
                    line.BakeMesh(baked, lens, false);
                    var points = baked.vertices;
                    var colors = baked.colors32;
                    Assert.AreEqual(vertices.Length, colors.Length);
                    var sample = new RidgeTraceSample { Start = start, End = end, Width = line.widthMultiplier,
                        Profile = gun.Profile, Duration = energy * gun.Duration };
                    batch.Ribbon(vertices, sample, Vector3.zero, Vector3.forward, Vector3.up, false);
                    // Check effective UVs from the baked mesh and the actual
                    // renderer binding. Neither a lost sign nor a normalized
                    // U mistaken for world metres may pass after slot reuse.
                    line.GetPropertyBlock(bound);
                    var scale = bound.GetVector(spanKey);
                    var nativeUv = baked.uv;
                    Assert.AreEqual(4, nativeUv.Length);
                    for (int i = 0; i < points.Length; i++)
                    {
                        int at = points[i].x == start.x ? 0 : 2;
                        Same(colors[i], vertices[at].Tint);
                        float u = at == 0 ? 0 : (bronze && mount != Hull.Heavy ? -5f : 5f) / gun.Weight;
                        Assert.AreEqual(u, nativeUv[i].x * scale.x, .00001f);
                        Assert.AreEqual(u, vertices[at].Uv.x, .00001f);
                    }
                    var expectedV = vertices.Select(v => v.Uv.y).ToArray();
                    if (mount == Hull.Heavy)
                        // The failed native control supplied unsigned V.
                        CollectionAssert.AreNotEquivalent(expectedV, nativeUv.Select(uv => uv.y));
                    CollectionAssert.AreEquivalent(expectedV, nativeUv.Select(uv => uv.y * scale.y));
                    Assert.AreEqual(vertices[0].Tint, vertices[1].Tint);
                    Assert.AreEqual(vertices[2].Tint, vertices[3].Tint);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(baked);
                UnityEngine.Object.DestroyImmediate(ink);
                UnityEngine.Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void RibbonKeepsTheSocketTaperSignedDistanceAndFadedHeat()
        {
            Assert.AreEqual(48, Marshal.SizeOf<RidgeTraceSample>());
            Assert.AreEqual(24, Marshal.SizeOf<Batch.Vertex>());
            var vertices = new Batch.Vertex[4];
            using var batch = new Batch(ColorSpace.Gamma);
            foreach (var mount in new[] { Hull.Patrol, Hull.Cutter, Hull.Heavy, Hull.Tower })
            foreach (bool bronze in new[] { false, true })
            {
                using var pool = new Pool(true);
                var gun = new Gun(bronze, mount);
                var start = new Vector3(4, 0, 3);
                var end = new Vector3(9, 0, 3);
                pool.Add(Shot(), start, end, 10, 0, gun);
                pool.Advance(0, gun.Duration / 2, true, null);
                var sample = pool.Live[0].Sample;
                Assert.AreEqual(gun.Duration, Gun.FromProfile(sample.Profile).Duration);
                foreach (bool orthographic in new[] { false, true })
                {
                    batch.Ribbon(vertices, sample, start + Vector3.left, Vector3.forward,
                        Vector3.up, orthographic);
                    Assert.AreEqual(start, (vertices[0].Point + vertices[1].Point) * .5f);
                    Assert.AreEqual(end, (vertices[2].Point + vertices[3].Point) * .5f);
                    bool pressure = mount == Hull.Heavy || mount == Hull.Cutter && !bronze;
                    Assert.AreEqual(sample.Width * (pressure ? 1.28f : bronze ? .90f : 1.17f),
                        (vertices[1].Point - vertices[0].Point).magnitude, .00001f);
                    Assert.AreEqual(sample.Width * (pressure ? .60f : bronze ? 1.14f : .89f),
                        (vertices[2].Point - vertices[3].Point).magnitude, .00001f);
                    Assert.AreEqual(0, vertices[0].Uv.x);
                    Assert.AreEqual(0, vertices[0].Uv.y);
                    Assert.AreEqual(mount == Hull.Heavy ? -1 : 1, vertices[1].Uv.y);
                    Assert.AreEqual(vertices[1].Uv.y, vertices[2].Uv.y);
                    Assert.AreEqual(0, vertices[3].Uv.y);
                    Assert.AreEqual((bronze && mount != Hull.Heavy ? -5f : 5f) / gun.Weight,
                        vertices[2].Uv.x, .00001f);
                    Color startColor = gun.Breech, endColor = gun.Tip;
                    startColor.a = endColor.a = mount == Hull.Heavy ? .25f : pressure ? .375f : .5f;
                    Assert.AreEqual((Color32)startColor, vertices[0].Tint);
                    Assert.AreEqual((Color32)endColor, vertices[3].Tint);
                }
            }
        }
    }
}
#endif
