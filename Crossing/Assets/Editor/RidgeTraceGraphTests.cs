#nullable enable
using System;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    // Invoke in a disposable offscreen Metal Editor. No match, scene or art is loaded.
    public static class RidgeTraceGraphTests
    {
        private static void Require(bool valid, string condition)
        {
            if (!valid) throw new InvalidOperationException("Trace contract failed at " + condition);
        }

        private static RidgeTraceSample Sample(int serial, float y, Hull mount, bool warm)
        {
            uint profile = ((uint)mount << 1) | (warm ? 1u : 0u);
            return new RidgeTraceSample
            {
                Start = new Vector3(-2,y,0), End = new Vector3(2,y,0), Width = .15f,
                Duration = RidgeEffects.TraceProfile(profile).w * .75f, Seed = 0xE8701000u + (uint)serial,
                Serial = serial, Tick = 41, Profile = profile
            };
        }

        private static void VerifyBoth(RidgeTraceGraph graph, RidgeTraceParticles particles,
                                       NativeArray<RidgeTraceSample> input, int count, Bounds bounds)
        {
            graph.Present(input, count, bounds);
            particles.Present(input, count, bounds);
            Require(graph.Count == count && particles.Count == count, "snapshot count");
            Require(graph.WorldBounds == particles.WorldBounds && graph.WorldBounds == bounds, "bounds");
            var vfx = graph.Effect!;
            Require(vfx.GetFloat("TraceSlots") == RidgeEffects.TracePool.BatchLimit, "persistent burst size");
            Require(vfx.GetFloat("TraceCount") == count, "visible count");
            Require(vfx.GetVector3("TraceCenter") == bounds.center && vfx.GetVector3("TraceSize") == bounds.size,
                    "graph bounds");
            var pool = particles.System!;
            Require(pool.particleCount == count, "native particle count " + pool.particleCount);
            if (count > 0) Require(particles.Renderer!.bounds == bounds, "native particle bounds");
            var actual = new RidgeTraceSample[graph.Samples!.count];
            graph.Samples.GetData(actual);
            var marks = new ParticleSystem.Particle[actual.Length];
            Require(pool.GetParticles(marks) == count, "readable native particles");
            for (int i = 0; i < count; i++)
            {
                Require(actual[i].Equals(input[i]), "GPU record " + i);
                var s = input[i];
                var p = marks[i];
                Require(p.position == (s.Start + s.End) * .5f && p.velocity == (s.End - s.Start).normalized &&
                        p.startSize3D == new Vector3((s.End-s.Start).magnitude,s.Width,s.Width),
                        "endpoints and width " + i);
                Require(p.randomSeed == s.Seed && Mathf.Approximately(p.remainingLifetime,s.Duration),
                        "seed and remaining lifetime " + i);
            }
            for (int i = count; i < actual.Length; i++)
                Require(actual[i].Equals(default(RidgeTraceSample)), "private suffix " + i);
        }

        private static void CheckPublisher(RidgeTraceGraph graph, RidgeTraceParticles particles)
        {
            using var live = new RidgeEffects.TracePool(true);
            using var batch = new RidgeEffects.TraceBatch();
            var gun = new RidgeEffects.Gun(true,Hull.Heavy);
            var shot = new BattleEvent { Source=0, Target=12, Serial=99, Tick=50, Outcome = RidgeImpactOutcome.Hull, Damage = 17 };
            int Add() => live.Add(shot, Vector3.zero, 4*Vector3.forward, 15, 0, gun);
            void Publish()
            {
                batch.Gather(live);
                VerifyBoth(graph,particles,batch.Samples,batch.Count,batch.WorldBounds);
            }
            Require(Add() == -1, "invalid zero source rejected");
            shot.Source = -1;
            Require(Add() == -1, "redacted source rejected");
            Publish();
            shot.Source = 5;
            int slot = Add();
            Require(slot >= 0, "active visible shot");
            Publish();
            var visible = new System.Collections.Generic.HashSet<int> { 5, 12 };
            Require(live.Advance(slot,gun.Duration * .5f,true,visible), "live shot after half life");
            Publish();
            float held = batch.Samples[0].Duration;
            Require(live.Advance(slot,gun.Duration * .75f,false,visible), "hold");
            Publish();
            Require(batch.Samples[0].Duration == held, "retained pause lifetime");
            visible.Remove(12);
            Require(!live.Advance(slot,gun.Duration * .75f,true,visible), "loss of target");
            Publish();
            Require(batch.Count==0, "empty prefix after loss");
            shot.Serial++;
            slot=Add();
            Publish();
            Require(!live.Advance(slot,gun.Duration,true,null), "retire at deadline");
            Publish();
            Require(batch.Count==0, "empty prefix after expiry");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void CheckCapacity()
        {
            int n = RidgeEffects.TracePool.BatchLimit;
            Require(RidgeTraceGraph.MatchesCapacity(n, n, n), "matching capacity");
            Require(!RidgeTraceGraph.MatchesCapacity(n - 1, n, n), "undersized graph");
            Require(!RidgeTraceGraph.MatchesCapacity(n + 1, n, n), "oversized graph");
            Require(!RidgeTraceGraph.MatchesCapacity(n, n - 1, n), "undersized buffer");
            Require(!RidgeTraceGraph.MatchesCapacity(n, n, n - 1), "undersized burst");
        }

        public static void Run()
        {
            Require(Application.isBatchMode && !Application.isPlaying, "offscreen Editor");
            CheckCapacity();
            VerifyGraphics();
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyGraphics()
        {
            Require(Application.isBatchMode && !Application.isPlaying, "offscreen Editor");
            var t = typeof(RidgeTraceSample);
            Require(Marshal.SizeOf(t) == 48, "stride");
            string[] names = { "Start", "Width", "End", "Duration", "Seed", "Serial", "Tick", "Profile" };
            int[] offsets = { 0, 12, 16, 28, 32, 36, 40, 44 };
            for (int i = 0; i < names.Length; ++i)
                Require(Marshal.OffsetOf(t, names[i]).ToInt32() == offsets[i], "offset " + names[i]);

            var parent = new GameObject("Trace contract") { layer = 8 };
            try
            {
                using var graph = new RidgeTraceGraph(parent.transform, RidgeEffects.TracePool.BatchLimit);
                using var particles = new RidgeTraceParticles(parent.transform, RidgeEffects.TracePool.BatchLimit);
                Require(graph.Ready && particles.Ready, "supported graph and particles");
                CheckPublisher(graph, particles);
                using var samples = new NativeArray<RidgeTraceSample>(RidgeEffects.TracePool.BatchLimit, Allocator.Temp);
                var rows = samples.AsSpan();
                for (int i = 0; i < samples.Length; ++i)
                    rows[i] = Sample(i+1, i % 2 == 0 ? 1 : -1, i % 2 == 0 ? Hull.Cutter : Hull.Heavy, i % 2 != 0);
                var bounds = new Bounds(Vector3.zero,new Vector3(5,3,1));
                VerifyBoth(graph, particles, samples, 0, default);
                VerifyBoth(graph, particles, samples, samples.Length, bounds);
                VerifyBoth(graph, particles, samples, 2, bounds);
                rows[0].Duration *= .5f;
                VerifyBoth(graph, particles, samples, 2, bounds);
                // Simulate loss of contact with sample zero. The rejected suffix
                // deliberately contains live private records, never uploaded.
                rows[0] = rows[1];
                var single = new Bounds(Vector3.down,new Vector3(5,.5f,.5f));
                VerifyBoth(graph, particles, samples, 1, single);
                rows[0] = Sample(701,-1,Hull.Patrol,false);
                VerifyBoth(graph, particles, samples, 1, single);
                rows[0].Duration = 0;
                foreach (var sink in new RidgeTraceSink[] { graph, particles })
                {
                    bool rejected = false;
                    try { sink.Present(samples,1,single); } catch (ArgumentException) { rejected = true; }
                    Require(rejected && sink.Count == 0, "expired record clears");
                }
                VerifyBoth(graph, particles, samples, 0, default);
                rows[0] = Sample(702,1,Hull.Tower,true);
                VerifyBoth(graph, particles, samples, 1, bounds);
                VerifyBoth(graph, particles, samples, 0, default);
                Require(!graph.Effect!.gameObject.activeInHierarchy && !particles.System!.gameObject.activeInHierarchy, "switch");
                var gpu = graph.Samples!;
                graph.Dispose(); particles.Dispose();
                graph.Dispose(); particles.Dispose();
                Require(!graph.Ready && !particles.Ready && parent.transform.childCount == 0 && !gpu.IsValid(), "disposal");
                Debug.Log("RIDGE_TRACE_PASS stride=48 offsets=8 capacity=" + RidgeEffects.TracePool.BatchLimit +
                          " GPU=" + SystemInfo.graphicsDeviceType + " snapshot=full,shrink,lifetime,loss,replace,expire,cut,reuse,dispose");
            }
            finally { Object.DestroyImmediate(parent); }
        }
    }
}
