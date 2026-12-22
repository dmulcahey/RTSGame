#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Batch = Crossing.RidgeEffects.TraceBatch;
using Cursor = Crossing.RidgeEffects.EventCursor;
using Gun = Crossing.RidgeEffects.Gun;
using Pool = Crossing.RidgeEffects.TracePool;

namespace Crossing.Editor
{
    public sealed class RidgeEffectEventTests
    {
        private const int Age = BattleEvent.PresentationTicks, Tick = Age + 1;
        private static BattleEvent Shot(int serial, int tick = Tick, int source = 1, int target = 2) =>
            new() { Tick = tick, Serial = serial, Source = source, Target = target, Damage = 1 };

        private static DuelView Report(int tick, int through, int retired, params BattleEvent[] events) =>
            new DuelView { Tick = tick, Map = Arena.Ridge, Layout = RidgeMap.Reference, Events = events,
                EventSerial = through, EffectsThrough = retired }.PairedView();

        private static void Check(bool valid, string issue)
        {
            if (!valid) throw new InvalidOperationException("Ridge effect event " + issue);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Verify()
        {
            CursorBoundaries();
            NativePublication();
            DenseVolley();
            Debug.Log("RIDGE_EFFECT_EVENTS_PASS cursor,paused,redacted,rewind,cut,revoke,loss,sparse,dense,mirror,retire,capacity");
        }

        private static void Consume(ref Cursor reader, DuelView view, bool retire, int serial, params int[] expected)
        {
            Check(reader.Begin(view) == retire, "wrong retirement boundary");
            if (retire) Check(reader.Previous == null, "retired report retained");
            var receipt = reader.Unread(view, Age);
            int index = 0;
            while (receipt.Read(out var action))
            {
                Check(index < expected.Length && expected[index] == action.Serial, "unexpected cue");
                index++;
            }
            reader.Accept(receipt);
            Check(index == expected.Length && reader.Serial == serial && reader.Previous == view, "wrong receipt");
        }

        private static void CursorBoundaries()
        {
            var a = new Cursor();
            var b = new Cursor();
            var start = Report(Tick, 5, 0, Shot(1, Tick - Age - 1), Shot(2, Tick - Age),
                Shot(3, target: 0), Shot(4, source: 0), Shot(4), Shot(5), Shot(6));
            var peek = a.Unread(start, 0);
            Check(peek.Read(out var redacted) && redacted.Serial == 4 && redacted.Source == 0 &&
                peek.Read(out var fresh) && fresh.Serial == 5 && !peek.Read(out _) && a.Serial == 0,
                "lethal preview advanced another reader or escaped its fence");
            // An impact can survive redaction. Its launch is independently barred by the pool.
            Consume(ref a, start, false, 5, 2, 4, 5);
            Consume(ref a, start, false, 5);
            Consume(ref b, start, false, 5, 2, 4, 5);
            var delivery = Report(Tick, 7, 0, Shot(5), Shot(6), Shot(7, Tick + 1));
            Consume(ref a, delivery, false, 6, 6);
            Consume(ref a, Report(Tick + 1, 7, 0, Shot(7, Tick + 1)), false, 7, 7);
            Check(b.Serial == 5, "independent presentation advanced");
            var paused = Report(Tick + 1, 9, 8, Shot(7), Shot(8), Shot(9));
            Consume(ref a, paused, true, 9, 9);
            Consume(ref a, paused.WithEvents(paused.Events), false, 9);
            Check(a.Retired == 8, "disclosure fence lost");
            var switched = Report(Tick + 1, 12, 0, Shot(12));
            switched.SwitchPairedViewer(1);
            Consume(ref a, switched, true, 12);
            Consume(ref a, paused, true, 9);
            Consume(ref a, Report(Tick, 9, 0, Shot(9)), true, 9);
            Consume(ref a, Report(Tick, 4, 0, Shot(4)), true, 4);
            a.Cut(5);
            Consume(ref a, Report(Tick, 6, 0, Shot(4), Shot(5), Shot(6)), false, 6, 6);
            a.Cut(0);
            Consume(ref a, Report(Tick, 2, 0, Shot(1, Tick - Age - 1), Shot(2, target: 0)), false, 2);
        }

        private static int Add(Pool pool, BattleEvent shot, int x, in Gun gun) =>
            pool.Add(shot, Vector3.right * x, Vector3.right * (x + 1), 10, 0, gun);

        private static void NativePublication()
        {
            using var pool = new Pool(true);
            using var batch = new Batch(ColorSpace.Gamma);
            var gun = new Gun(true, Hull.Patrol);
            var main = batch.Main;
            var mirror = batch.Mirror;
            var planes = GeometryUtility.CalculateFrustumPlanes(Matrix4x4.Ortho(-8, 8, -8, 8, -8, 8));
            int Publish(Batch.LensStream stream) => batch.Prepare(stream, planes, Vector3.zero,
                stream == main ? Vector3.forward : Vector3.back, Vector3.up, true);
            Check(Add(pool, Shot(1, source: 0), 0, gun) == -1, "redacted source entered native storage");
            const int count = 4, vertices = count * 4;
            for (int i = 0; i < count; i++)
                Check(Add(pool, Shot(i + 2, target: i + 2), i, gun) == i, "unordered native slots");
            batch.Gather(pool);
            Check(Publish(main) == 1 && Publish(mirror) == 1 && main.Mesh != mirror.Mesh &&
                main.Uploaded == vertices && mirror.Uploaded == vertices, "first dual-lens upload");
            Check(Publish(main) == 1 && main.Uploaded == 0, "held frame uploaded again");
            Check(pool.Advance(1, gun.Duration / 2, true, null), "sparse change lost");
            batch.Gather(pool);
            Check(Publish(main) == 1 && main.Uploaded == 4, "sparse upload");
            Check(pool.Advance(0, gun.Duration / 2, true, null) &&
                pool.Advance(2, gun.Duration / 2, true, null), "disjoint change lost");
            batch.Gather(pool);
            Check(Publish(main) == 1 && main.Uploaded == vertices, "dense fallback");
            Check(!pool.Advance(3, 0, false, new HashSet<int> { 1, 2, 3, 4 }), "lost target retained");
            batch.Gather(pool);
            Check(batch.Samples[3].Serial == 0 && Publish(main) == 1 && main.Uploaded == 4 &&
                mirror.Resident == vertices, "shrink contaminated another lens");
            CheckTail(main, vertices, count - 1);
            pool.Clear();
            Check(Add(pool, Shot(100), 2, new Gun(false, Hull.Heavy)) == 0, "slot reuse");
            Check(Publish(main) == 1 && main.Uploaded == 0 && batch.Samples[0].Profile == gun.Profile,
                "borrowed snapshot followed a reused slot");
            planes[0] = new Plane(Vector3.right, -100);
            Check(Publish(mirror) == 0 && mirror.Resident == 0 && main.Resident > 0, "frustum retirement");
            CheckTail(mirror, vertices, 0);
            pool.Clear();
            batch.Gather(pool);
            batch.Retire();
            CheckTail(main, vertices, 0);
            Check(batch.Count == 0 && batch.Occupied == 0 && batch.Samples[0].Serial == 0, "frozen batch survived");
            batch.Dispose();
            Check(!batch.Samples.IsCreated && main.Mesh == null && mirror.Mesh == null, "storage survived disposal");
        }

        private static void CheckTail(Batch.LensStream stream, int high, int count)
        {
            var mesh = stream.Mesh!;
            Check(mesh.GetSubMesh(0).indexCount == count * 6 && stream.Resident == count * 4, "stale descriptor");
            using var snapshot = Mesh.AcquireReadOnlyMeshData(mesh);
            var rows = snapshot[0].GetVertexData<Batch.Vertex>();
            for (int i = 0; i < high; i++)
                Check(rows[i].Equals(default(Batch.Vertex)) == (i >= count * 4), "wrong mesh tail at " + i);
        }

        private static void DenseVolley()
        {
            using var pool = new Pool(true);
            using var batch = new Batch(ColorSpace.Gamma);
            int limit = Math.Max(BattleEvent.Limit, BattleEvent.Backlog);
            var gun = new Gun(false, Hull.Heavy);
            for (int i = 0; i < limit; i++)
                Check(Add(pool, Shot(i + 1), 0, gun) == i, "admitted slot rejected");
            Check(Add(pool, Shot(limit + 1), 0, gun) == -1 && pool.Dropped == 1, "overflow not rejected");
            batch.Gather(pool);
            Check(batch.Count == limit && batch.Samples.Length == limit && batch.Samples[limit - 1].Serial == limit,
                "last slot missing");
        }
    }
}
