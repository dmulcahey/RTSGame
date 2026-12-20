#if UNITY_INCLUDE_TESTS
#nullable enable
using System;
using System.Collections.Generic;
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
            Serial = serial, Tick = 74, Source = 10, Target = 20, Damage = 9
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
            var before = new DuelView { Tick = 60 };
            var shot = new DuelView { Tick = 61 };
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
            Assert.AreEqual(0f, ordinary.Advance(new DuelView { Tick = 61, Seat = 1 }, null!, .1f, 0, true));
            Assert.IsTrue(ordinary.NewSession);
            Assert.AreEqual(61f / Duel.Rate, ordinary.Seconds);
        }

        [Test]
        public void RedactedLaunchCannotEnterEitherRenderer()
        {
            foreach (bool batched in new[] { false, true })
            {
                var pool = new Pool(batched);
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

        [Test]
        public void FrozenReplacementRetiresBothSightingsAndScrubsTheBorrowedPrefix()
        {
            var pool = new Pool(true);
            var batch = new Batch();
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

        [Test]
        public void PoolsAgreeOnTheSamePresentationClockAndWholeVolley()
        {
            var reference = new Pool(false);
            var batched = new Pool(true);
            var batch = new Batch();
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
                Assert.GreaterOrEqual(Fire(batched, Shot(2000 + i), -12, duration), 0);
            Assert.AreEqual(BattleEvent.Limit, batched.Count);
            Assert.AreEqual(BattleEvent.Limit, batched.Allocated);
        }

        [Test]
        public void AFullBacklogSurvivesBeforeTheExplicitOverflowAndClears()
        {
            var pool = new Pool(true);
            var batch = new Batch();
            int capacity = Math.Max(BattleEvent.Limit, BattleEvent.Backlog);
            Assert.AreEqual(capacity, batch.Samples.Length);
            for (int i = 0; i < capacity; i++) Assert.AreEqual(i, Fire(pool, Shot(i + 1), i % 4));
            for (int i = 1; i <= 7; i++) Assert.AreEqual(-1, Fire(pool, Shot(capacity + i), i));
            batch.Gather(pool);
            Assert.AreEqual(capacity, batch.Count);
            Assert.AreEqual(7, pool.Dropped);
            for (int i = 0; i < capacity; i++) Assert.AreEqual(i + 1, batch.Samples[i].Serial);
            Assert.AreEqual(1, batch.Occupied);
            var draw = batch.Append(0, 0, pool, Vector3.up * 5, Vector3.forward, Vector3.up, false);
            Assert.AreEqual(4 * capacity, draw.vertexCount);
            Assert.AreEqual(6 * capacity, draw.indexCount);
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
            var pool = new Pool(true);
            var batch = new Batch();
            for (int i = 0; i < 5; i++) Fire(pool, Shot(i + 1), i * 64);
            Fire(pool, Shot(6), 64);
            batch.Gather(pool);
            var direct = batch.Append(1, 0, pool, Vector3.up, Vector3.forward, Vector3.up, false);
            var right = batch.Append(4, direct.vertexCount / 4, pool, Vector3.up, Vector3.forward, Vector3.up, false);
            var mirror = batch.Append(4, 0, pool, Vector3.down, Vector3.forward, Vector3.up, false);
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
            var pool = new Pool(true);
            var batch = new Batch();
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

        [Test]
        public void RibbonKeepsTheSocketTaperSignedDistanceAndFadedHeat()
        {
            Assert.AreEqual(48, Marshal.SizeOf<RidgeTraceSample>());
            Assert.AreEqual(24, Marshal.SizeOf<Batch.Vertex>());
            var vertices = new Batch.Vertex[4];
            foreach (var mount in new[] { Hull.Patrol, Hull.Cutter, Hull.Heavy, Hull.Tower })
            foreach (bool bronze in new[] { false, true })
            {
                var pool = new Pool(true);
                var gun = new Gun(bronze, mount);
                var start = new Vector3(4, 0, 3);
                var end = new Vector3(9, 0, 3);
                pool.Add(Shot(), start, end, 10, 0, gun);
                pool.Advance(0, gun.Duration / 2, true, null);
                var sample = pool.Live[0].Sample;
                Assert.AreEqual(gun.Duration, Gun.FromProfile(sample.Profile).Duration);
                foreach (bool orthographic in new[] { false, true })
                {
                    Batch.Ribbon(vertices, 0, sample, gun, start + Vector3.left, Vector3.forward,
                        Vector3.up, orthographic);
                    Assert.AreEqual(start, (vertices[0].Point + vertices[1].Point) * .5f);
                    Assert.AreEqual(end, (vertices[2].Point + vertices[3].Point) * .5f);
                    Assert.AreEqual(sample.Width * (bronze ? .90f : 1.17f),
                        (vertices[1].Point - vertices[0].Point).magnitude, .00001f);
                    Assert.AreEqual(sample.Width * (bronze ? 1.14f : .89f),
                        (vertices[2].Point - vertices[3].Point).magnitude, .00001f);
                    Assert.AreEqual(0, vertices[0].Uv.x);
                    Assert.AreEqual((bronze && mount != Hull.Heavy ? -5f : 5f) / gun.Weight,
                        vertices[2].Uv.x, .00001f);
                    Assert.AreEqual(128, vertices[0].Tint.a, 1);
                    Assert.AreEqual(vertices[0].Tint.a, vertices[3].Tint.a);
                }
            }
        }
    }
}
#endif
