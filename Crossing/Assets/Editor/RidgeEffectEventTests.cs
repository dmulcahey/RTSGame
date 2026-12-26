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
            PlayerImpacts();
            ZeroHullContacts();
            ImmediateExposure();
            NativePublication();
            DenseVolley();
            Debug.Log("RIDGE_EFFECT_EVENTS_PASS cursor,paused,redacted,rewind,cut,revoke,loss,sparse,dense,mirror,retire,capacity,zero-hull");
        }

        // Isolate privacy and lifetime from the real volley/seek controls.
        // Synthetic rows deliberately omit any source. A lethal row alone
        // does not grant an identity for a target that was never observed.
        private static void PlayerImpacts()
        {
            Contact Unit(int seat) => new() { Id=2, Health=65, Maximum=75, Kind=Hull.Worker, Seat=seat, Sighting=1 };
            var hit=Shot(1,source:-1);
            hit.X=hit.TX=122;
            hit.Y=hit.TY=-454;
            hit.Damage=10;
            DuelView Frame(BattleEvent shot,params Contact[] units) =>
                new DuelView { Tick=Tick, Map=Arena.Ridge, Layout=RidgeMap.Reference, Events=new[]{shot},
                    EventSerial=shot.Serial, Units=units }.PairedView();
            var before=Frame(hit,Unit(0));
            var cue=RidgeEffects.ListenerEvent.Hit(before,null,0);
            var empty=default(RidgeEffects.OwnImpact);
            var notice=empty.Observe(before,cue);
            Check(notice.Visible(before) && !notice.Lost && notice.Serial==1 && notice.Id==2 &&
                notice.X==122 && notice.Y==-454 && notice.Kind==Hull.Worker && notice.Damage==10 &&
                cue.Source==null,"redacted hit lost or misdirected");
            var other=Frame(hit,Unit(1));
            Check(!empty.Observe(other,RidgeEffects.ListenerEvent.Hit(other,null,0)).Visible(other) &&
                !empty.Observe(other,cue).Visible(other),"enemy or stale report admitted");
            var concealed=Unit(0);
            concealed.SeenAfter=hit.Serial;
            var hidden=Frame(hit,concealed);
            Check(!empty.Observe(hidden,RidgeEffects.ListenerEvent.Hit(hidden,null,0)).Visible(hidden),
                "stale sighting admitted");
            var publicView=DuelView.EditorAudience(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false),
                0,new[]{Unit(0)});
            Check(publicView.PublicAudience && !RidgeEffects.OwnImpact.Owned(publicView,0) &&
                !notice.Visible(publicView),"public audience gained a player alert");
            var loss=Shot(2,source:-1);
            loss.Lethal=true;
            var after=Frame(loss);
            Check(!empty.Observe(after,RidgeEffects.ListenerEvent.Hit(after,null,0)).Visible(after),
                "anonymous loss acquired an identity");
            var casualty=notice.Observe(after,RidgeEffects.ListenerEvent.Hit(after,before,0));
            Check(casualty.Visible(after) && casualty.Lost && casualty.Id==2 && casualty.Serial==2,
                "authorized loss suppressed");
            var later=Frame(Shot(3,target:3),new Contact { Id=3, Kind=Hull.Scout, Seat=0, Health=1 });
            Check(casualty.Observe(later,RidgeEffects.ListenerEvent.Hit(later,after,0)).Serial==2,
                "nonlethal volley hid a loss");
            var retired=Report(Tick,2,2);
            var switched=Report(Tick,2,0);
            switched.SwitchPairedViewer(1);
            Check(!casualty.Visible(retired) && !casualty.Visible(switched) && !casualty.Visible(before) &&
                !casualty.Visible(Report(Tick-1,2,0)) && casualty.Visible(Report(Tick+Age,2,0)) &&
                !casualty.Visible(Report(Tick+Age+1,2,0)),"retired, revoked, rewound or expired impact");
        }

        // Staged report controls. A typed zero is a real contact. Reject
        // fabricated zeros before any listener, incident or renderer can
        // consume them, while still retiring the invalid serial exactly once.
        private static void ZeroHullContacts()
        {
            var zero = Shot(1);
            zero.Damage = 0;
            zero.Outcome = RidgeImpactOutcome.ZeroHull;
            zero.TX = 125;
            zero.TY = -472;
            var masked = zero;
            masked.Source = -1;
            masked.X = masked.TX;
            masked.Y = masked.TY;
            var damage = Shot(1);
            damage.Outcome = RidgeImpactOutcome.Hull;
            var repair = Shot(1);
            repair.Damage = 0;
            repair.Repaired = 1;
            const RidgeCombatRules district = RidgeCombatRules.District;
            const RidgeCombatRules original = RidgeCombatRules.Original;
            DuelView Frame(BattleEvent shot, RidgeCombatRules rules = district, bool missing = false)
            {
                var source = new Contact { Id=1, Kind=Hull.Patrol, Health=1, Seat=1 };
                var body = new Contact { Id=2, Kind=Hull.Worker, Health=1, Sighting=1 };
                return new DuelView { Map=Arena.Ridge, Layout=RidgeMap.Reference, Tick=Tick, CombatRules=rules,
                    EventSerial=shot.Serial, Events=new[]{shot}, Units=missing ? new[]{source} : new[]{source,body} }.PairedView();
            }

            foreach (var shot in new[]{zero, masked, damage})
            {
                var view = Frame(shot);
                var cursor = new Cursor();
                Consume(ref cursor, view, false, shot.Serial, shot.Serial);
                Consume(ref cursor, view, false, shot.Serial);
                var cue = RidgeEffects.ListenerEvent.Hit(view, null, 0);
                var own = default(RidgeEffects.OwnImpact).Observe(view, cue);
                Check(cue.Allows(view) && cue.ContactOnly == (shot.Damage == 0) && own.Visible(view) &&
                    own.Serial == shot.Serial && own.Damage == shot.Damage && own.Id == shot.Target &&
                    own.X == shot.TX && own.Y == shot.TY && !own.Lost, "wrong contact or consequence");
                Check(cue.Allows(view, true) == (shot.Source > 0) &&
                    (cue.Launch(view) != RidgeEffects.ListenerEvent.Timbre.Silent) == (shot.Source > 0),
                    "wrong launch permission");
                var missing = Frame(shot, missing:true);
                Check(!RidgeEffects.ListenerEvent.Hit(missing, view, 0).Allows(missing),
                    "absent survivor received a hit");
            }
            var paid = Frame(repair);
            var payment = new Cursor();
            Consume(ref payment, paid, false, repair.Serial, repair.Serial);
            Check(!RidgeEffects.ListenerEvent.Hit(paid, null, 0).Allows(paid), "repair became a hit");

            var untyped = zero; untyped.Outcome = RidgeImpactOutcome.None;
            var lethal = zero; lethal.Lethal = true;
            var contradictory = zero; contradictory.Damage = 1;
            var forged = masked; forged.Source = 0;
            var bearing = masked; bearing.X++;
            var mixed = zero; mixed.Repaired = 1;
            var invalid = new[]{(zero,original), (damage,original), (untyped,original), (untyped,district),
                (lethal,district), (contradictory,district), (forged,district), (bearing,district), (mixed,district)};
            foreach (var (shot,rules) in invalid)
            {
                var view = Frame(shot, rules);
                var cursor = new Cursor();
                Consume(ref cursor, view, false, shot.Serial);
                Check(!RidgeEffects.ListenerEvent.Hit(view, null, 0).Allows(view), "invalid hit admitted");
            }
            foreach (bool batched in new[]{false,true})
            {
                using var pool = new Pool(batched);
                int AddTrace(BattleEvent shot, RidgeCombatRules rules) =>
                    pool.Add(shot,rules,Vector3.zero,Vector3.right,1,0,new Gun(true,Hull.Patrol));
                foreach (var (shot,rules) in invalid)
                    Check(AddTrace(shot,rules) == -1, "invalid hit entered trace pool");
                Check(AddTrace(masked,district) == -1 && AddTrace(repair,district) == -1 &&
                    AddTrace(zero,district) == 0 && AddTrace(damage,district) == 1 &&
                    AddTrace(Shot(1),original) == 2 && pool.Count == 3, "wrong trace admission");
                Check(!pool.Advance(0, 0, false, new HashSet<int>{zero.Source}), "lost zero-hit victim kept a trace");
            }
        }

        // Staged optical controls for the observed harbor and Heavy shots.
        // A shared linear fade or unweighted foil used to merge the cues.
        private static void ImmediateExposure()
        {
            foreach (bool bronze in new[]{false,true})
            foreach (var mount in new[]{Hull.Patrol,Hull.Heavy,Hull.Cutter,Hull.Base,Hull.Tower})
            {
                var gun = new Gun(bronze,mount);
                float onset = gun.TraceHeat(1);
                Check(onset == 1 && gun.TraceHeat(0) == 0, "late or residual trace");
                float mid = gun.TraceHeat(.5f);
                Check(onset > mid && mid > 0 && mid == Gun.FromProfile(gun.Profile).TraceHeat(.5f),
                    "non-decaying or inconsistent trace");
                if (mount == Hull.Heavy || mount == Hull.Cutter && !bronze)
                    Check(mid < .5f && gun.StartScale > 2 * gun.EndScale, "pressure release lost its taper");
                else Check(mid == .5f, "unrelated mount profile changed");
            }
            int maximum = RidgeStats.Hits(Hull.Patrol);
            Vector3 Release(Hull source) => RidgeEffects.FoilRelease(Vector3.forward, Vector3.right,
                RidgeEffects.HitResponse(false, RidgeStats.Damage(source), maximum));
            var patrol = Release(Hull.Patrol);
            var cutter = Release(Hull.Cutter);
            Check(cutter.sqrMagnitude > patrol.sqrMagnitude && patrol == Release(Hull.Patrol) &&
                Vector3.Dot(cutter.normalized, patrol.normalized) > .9999f,
                "superposed foil or invented ejection direction");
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

        // Staged private reports isolate the effect reader. The full observer
        // comparison belongs to retained gameplay. No engine or mixer required.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void AuthorizedWorkAndSight()
        {
            var motion = new RidgeMotion();
            var history = new RidgeEffects.WorkHistory();
            DuelView Frame(params Contact[] units) => new DuelView
            {
                Tick = Tick, Paused = true, Map = Arena.Ridge, Layout = RidgeMap.Reference, Units = units
            }.PairedView();
            RidgeEffects.WorkSet Present(DuelView view)
            {
                motion.Groups.Clear();
                foreach (var actor in view.Contacts)
                    motion.Groups.Add(view, actor, RidgeStats.Mobile(actor.Kind));
                motion.Groups.Frame = new RidgePresentationFrame(view, 1, 1, 0, 0);
                var work = RidgeEffects.WorkSet.Read(view, motion);
                Check(ReferenceEquals(work, motion.Groups.Effects), "repeated eligible report lost its groups");
                return work;
            }
            Contact Body(int id, Hull kind, int seat = 0, int health = 100, int sight = 1) =>
                new() { Id = id, Kind = kind, Seat = seat, Health = health, Maximum = 100, Sighting = sight };
            var denied = Body(1, Hull.Worker, 1);
            denied.ResupplyId = 2;
            denied.RepairId = 2;
            denied.State = Work.Repair;
            denied.WorkTicks = 10;
            var emitter = Body(2, Hull.Scout, 1);
            var scout = Body(3, Hull.Scout);
            scout.JammerId = emitter.Id;
            var vent = Body(4, Hull.Tower, 1, 65);
            var cool = Body(5, Hull.Tower, 0, 66);
            var unfinished = Body(6, Hull.Tower, 0, 30);
            unfinished.BuildTicks = 1;
            var lost = Body(7, Hull.Tower, 0, 0);
            var hand = Body(8, Hull.Worker);
            hand.State = Work.Repair;
            hand.WorkTicks = 9;
            hand.RepairId = cool.Id;
            var load = Body(9, Hull.Worker);
            load.ResupplyId = scout.Id;
            var patrol = Body(10, Hull.Patrol);
            var view = Frame(denied, emitter, scout, vent, cool, unfinished, lost, hand, load, patrol);
            var admitted = Present(view);
            Check(admitted.Scouts.Count == 1 && admitted.Scouts[0] == scout && admitted.Candidates.Count == 6 &&
                admitted.Candidates[0] == emitter && admitted.Candidates[1] == scout && admitted.Candidates[2] == cool &&
                admitted.Candidates[3] == unfinished && admitted.Candidates[4] == hand && admitted.Candidates[5] == load,
                "lost a visible jammer or reordered authorized work");
            Check(admitted.Smoke.Count == 1 && admitted.Smoke[0] == vent,
                "expected smoke only on the completed, living tower at 65 of 100");
            Check(admitted.Active.Count == 4, "unexpected active work count");
            Check(admitted.Service && admitted.Repairing.Count == 1 && admitted.Repairing[0] == hand,
                "missing resupply grant or wrong repair crew");
            // Compare exact boundaries and the first rejected points. A large
            // staged maximum catches float rounding and 32-bit overflow.
            foreach (int maximum in new[] { 100, int.MaxValue })
            {
                var tower = Body(14, Hull.Tower);
                tower.Maximum = maximum;
                tower.Health = (int)(maximum * .65m);
                Check(RidgeEffects.Smoking(tower), "smoke boundary rejected");
                tower.Health++;
                Check(!RidgeEffects.Smoking(tower), "smoke above boundary");
                tower.Health = (int)(maximum * .30m);
                Check(RidgeEffects.CriticalSmoke(tower), "critical boundary rejected");
                tower.Health++;
                Check(!RidgeEffects.CriticalSmoke(tower), "critical above boundary");
            }
            history.Accept(admitted);

            // Same tick. Lose the old emitter and hand, regain the tower with
            // a new sighting. Do not borrow prior grants while motion catches up.
            var again = Body(4, Hull.Tower, 1, 65, 2);
            var changed = Frame(denied, again, scout, patrol);
            var local = RidgeEffects.WorkSet.Read(changed, motion);
            Check(!ReferenceEquals(local, admitted) && local.Candidates.Count == 1 && !local.Service &&
                local.Repairing.Count == 0 && local.Smoke.Count == 1 && local.Smoke[0] == again,
                "missing motion frame borrowed a private work row");
            var retained = new HashSet<int>();
            foreach (int id in new[] { emitter.Id, vent.Id, hand.Id, scout.Id, scout.Id })
                RidgeEffects.KeepOwner(changed, view, id, retained);
            Check(retained.SetEquals(new[] { scout.Id }), "hidden or reacquired owner retained a cue");
            var other = Present(changed);
            Check(history.Service && history.Repairing.Count == 1 && history.Repairing[0] == hand,
                "rebuild erased the previous repair interval");
            history.Accept(other);
            Check(!history.Service && history.Repairing.Count == 0, "hidden work survived publication");
            var empty = Present(Frame());
            Check(empty.Active.Count + empty.Candidates.Count + empty.Scouts.Count + empty.Smoke.Count +
                empty.Repairing.Count == 0 && !empty.Service, "empty report retained active effects");
            history.Accept(Present(view));
            history.Accept(null);
            Check(!history.Service && history.Repairing.Count == 0, "seek retained service or repair history");

            // Fresh receipt readiness may change after the grant without
            // another revenue delta. Keep it ordered among the other cues.
            var delivered = view.WithEvents(view.Events);
            var credit = new RidgeEffects.DeliveryCredit(view, delivered);
            var cold = Present(view);
            Check(!credit.Any && !credit.For(load, load) && !cold.Actions(credit, false).Contains(load) &&
                cold.Actions(credit, true)[5] == load, "cold attempt or queued handoff lost");
            Check(RidgeEffects.CanCatch(view, load, cool.Id) && !RidgeEffects.CanCatch(changed, load, cool.Id) &&
                !RidgeEffects.CanCatch(view, load, unfinished.Id) && !RidgeEffects.CanCatch(view, load, lost.Id) &&
                !RidgeEffects.CanCatch(view, load, vent.Id), "missing or foreign receiver marked a clamp");
            delivered.AlloyFraction++;
            credit = new RidgeEffects.DeliveryCredit(view, delivered);
            Check(credit.For(load, load) && !credit.For(denied, denied) && cold.Actions(credit, false)[5] == load,
                "receipt crossed seat totals");
            delivered.AlloyFraction = view.AlloyFraction;
            delivered.DeliveredRare++;
            credit = new RidgeEffects.DeliveryCredit(view, delivered);
            Check(credit.Any && !credit.For(load, load), "wrong resource funded a receipt");
            var gather = Body(11, Hull.Worker);
            gather.State = Work.Gather;
            gather.WorkTicks = 1;
            var carry = Body(12, Hull.Worker);
            carry.State = Work.Return;
            carry.Cargo = 1;
            var moving = Body(13, Hull.Scout);
            moving.State = Work.Gather;
            var active = Present(Frame(gather, moving, load, carry));
            Check(active.Active.Count == 2 && active.Active[0] == gather && active.Active[1] == carry &&
                !active.Candidates.Contains(moving), "active extraction, loading or inactive scout misclassified");
        }

        private static void CursorBoundaries()
        {
            var a = new Cursor();
            var b = new Cursor();
            var start = Report(Tick, 5, 0, Shot(1, Tick - Age - 1), Shot(2, Tick - Age),
                Shot(3, target: 0), Shot(4, source: -1), Shot(4), Shot(5), Shot(6));
            var peek = a.Unread(start, 0);
            Check(peek.Read(out var redacted) && redacted.Serial == 4 && redacted.Source == -1 &&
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
            pool.Add(shot, RidgeCombatRules.Original, Vector3.right * x, Vector3.right * (x + 1), 10, 0, gun);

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
            Check(Add(pool, Shot(1, source: 0), 0, gun) == -1, "forged source entered native storage");
            Check(Add(pool, Shot(1, source: -1), 0, gun) == -1, "redacted source entered native storage");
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
