#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;
using Batch = Crossing.RidgeEffects.TraceBatch;
using Cursor = Crossing.RidgeEffects.EventCursor;
using Gun = Crossing.RidgeEffects.Gun;
using Pool = Crossing.RidgeEffects.TracePool;

namespace Crossing.Editor
{
    public sealed class RidgeEffectEventTests
    {
        private const int Age = BattleEvent.PresentationTicks, Tick = Age + 1;
        private static BattleEvent Shot(long serial, int tick = Tick, int source = 1, int target = 2) =>
            new() { Tick = tick, Serial = serial, Source = source, Target = target, Damage = 1 };

        private static DuelView Report(int tick, long through, long retired, params BattleEvent[] events) =>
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
            WideCursor();
            PlayerImpacts();
            ZeroHullContacts();
            PatrolTransit();
            ImmediateExposure();
            CutwaterExposure();
            HeldCutwater(false);
            HeldCutwater(true);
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

        // Staged private delivery. Keep the real cursor, sighting and marker
        // paths, with explicit adverse rows outside the normal host stream.
        private static void PatrolTransit()
        {
            const long launchId = (1L << 32) + 1;
            var fire = new BattleEvent { Serial=launchId, LaunchSerial=launchId, Tick=Tick,
                Phase=RidgeEventPhase.Launch, Source=1, Target=-1, BoreX=short.MaxValue,
                X=1000, TX=1000, Y=-2500, TY=-2500, Z=-1250, TZ=-1250 };
            var move = new BattleEvent { Serial=launchId+1, LaunchSerial=launchId, Tick=Tick+1,
                Phase=RidgeEventPhase.Segment, Source=-1, Target=-1,
                X=fire.TX, Y=fire.TY, Z=fire.TZ, TX=5000, TY=fire.TY, TZ=fire.TZ };
            var end = new BattleEvent { Serial=launchId+2, LaunchSerial=launchId, Tick=move.Tick,
                Phase=RidgeEventPhase.Expire, Source=-1, Target=-1,
                X=move.TX, Y=move.TY, Z=move.TZ, TX=move.TX, TY=move.TY, TZ=move.TZ };
            var hit=end;
            hit.Phase=RidgeEventPhase.Impact;
            hit.Target=2;
            hit.Outcome=RidgeImpactOutcome.Hull;
            hit.Damage=1;
            var gun=new Contact { Id=1, Seat=1, Kind=Hull.Patrol, Health=12, Sighting=1 };
            var target=new Contact { Id=2, Seat=0, Kind=Hull.Worker, Health=8, Sighting=1 };
            DuelView Frame(Contact? source, params BattleEvent[] events)
            {
                var last=events[events.Length-1];
                return new DuelView { Map=Arena.Ridge, Layout=RidgeMap.Reference, Tick=last.Tick,
                    CombatRules=RidgeCombatRules.Transit, EventSerial=last.Serial, Events=events,
                    Units=source==null ? new[]{target} : new[]{source!,target} }.PairedView();
            }
            var first=Frame(gun,fire);
            var next=Frame(gun,move);
            var finish=Frame(gun,move,end);
            var launch=RidgeEffects.ListenerEvent.Fire(first,0);
            var marks=new RidgeEffects.FlightMarks();
            var point=new ParticleSystem.Particle[1];
            int Sample(DuelView view) => marks.Sample(view,Vector3.zero,point);
            void Begin()
            {
                marks.Clear();
                Check(marks.Start(first,launch) && !marks.Start(first,launch) && Sample(first)==0 &&
                    marks.Count==1,"launch missing, replayed or moved before travel");
            }
            Check(launch.Allows(first,true) && !launch.Allows(first) && !launch.Allows(next,true) &&
                launch.Target==null && !RidgeEffects.ListenerEvent.Hit(first,null,0).Allows(first),
                "muzzle became a hit, target or cross-report voice");
            var absent=Frame(null,fire);
            var wrongHull=Frame(new Contact { Id=1, Seat=1, Kind=Hull.Heavy, Health=12, Sighting=1 },fire);
            Check(!RidgeEffects.ListenerEvent.Fire(absent,0).Allows(absent,true) &&
                !RidgeEffects.ListenerEvent.Fire(wrongHull,0).Allows(wrongHull,true) &&
                !marks.Start(next,launch),"absent, unsupported or displaced launch admitted");
            var stale=Frame(new Contact { Id=1, Kind=Hull.Patrol, Health=12, Sighting=2, SeenAfter=launchId },fire);
            Check(!RidgeEffects.ListenerEvent.Fire(stale,0).Allows(stale,true),"stale launch admitted");
            for(int i=0;i<2;i++)
                Check(!RidgeEffects.ListenerEvent.Fire(finish,i).Allows(finish,true) &&
                    !RidgeEffects.ListenerEvent.Hit(finish,next,i).Allows(finish),"travel or expiry produced sound");
            Begin();
            marks.Read(move);
            var expected=RidgeField.World(move.TX,move.TY,next.Layout.Station) + Vector3.down*1.25f;
            Check(marks.Sample(next,expected,point)==1 && point[0].position==expected && point[0].velocity==Vector3.zero &&
                point[0].startSize>Gun.At(first,gun).TipDiameter && point[0].remainingLifetime==1f/Duel.Rate &&
                Sample(next)==1 && point[0].position==expected,"flight glint, position, elevation or hold");
            Check((expected-RidgeEffects.FlightPoint(first,fire)-Vector3.right*4).sqrMagnitude<.000001f,
                "launch and segment did not share the survey transform");
            marks.Read(end);
            Check(Sample(finish)==0 && marks.Count==0,"expiry retained a point");
            marks.Read(move);
            Check(Sample(next)==0,"unlinked segment revived a flight");
            Begin();
            marks.Read(move);
            marks.Read(hit);
            Check(marks.Count==0,"terminal sample appeared beside an impact");
            foreach(bool linked in new[]{false,true})
            foreach(bool zero in new[]{false,true})
            {
                var arrival=hit;
                if(!linked) arrival.LaunchSerial=0;
                if(zero) { arrival.Damage=0; arrival.Outcome=RidgeImpactOutcome.ZeroHull; }
                var view=Frame(null,arrival);
                var cue=RidgeEffects.ListenerEvent.Hit(view,null,0);
                Check(cue.Allows(view) && !cue.Allows(view,true) && cue.Source==null &&
                    cue.Target?.Id==2 && cue.ContactOnly==zero && RidgeEffects.FlightPoint(view,cue.Shot)==expected &&
                    default(RidgeEffects.OwnImpact).Observe(view,cue).Damage==arrival.Damage,
                    "receiver disclosure, elevation or consequence");
            }
            foreach(bool linked in new[]{false,true})
            {
                var failed=hit;
                failed.Damage=0;
                failed.Brace=GuardBrace.Starboard;
                failed.Outcome=RidgeImpactOutcome.BraceHit;
                if(!linked) failed.LaunchSerial=0;
                var recipient=Frame(null,failed);
                recipient.CombatRules=RidgeCombatRules.Braced;
                Check(!RidgeEffects.ListenerEvent.Hit(recipient,null,0).Allows(recipient),
                    "worker acquired a guard brace");
                var guard=new Contact { Id=2, Seat=0, Kind=Hull.Patrol, Health=8, Sighting=1 };
                recipient.Units=new[]{guard};
                var heard=RidgeEffects.ListenerEvent.Hit(recipient,null,0);
                Check(heard.Allows(recipient) && !heard.Allows(recipient,true) && !heard.ContactOnly &&
                    heard.RedactedBrace!=linked &&
                    default(RidgeEffects.OwnImpact).Observe(recipient,heard).Brace==GuardBrace.Starboard,
                    "neutral point became a socket or a real failure was suppressed");
            }
            var wrong=move;
            wrong.Z++;
            var skipped=move;
            skipped.Tick++;
            var low=move;
            low.LaunchSerial=1;
            foreach(var rejected in new[]{wrong,skipped,low})
            {
                Begin();
                marks.Read(rejected);
                Check(Sample(Frame(gun,rejected))==0 && marks.Count==0,"broken or truncated link survived");
            }
            foreach(var hidden in new[]{ Frame(null,move), Frame(new Contact {
                Id=1, Seat=1, Kind=Hull.Patrol, Health=12, Sighting=2 },move) })
            {
                Begin();
                marks.Read(move);
                Check(Sample(hidden)==0 && marks.Count==0 && Sample(next)==0,"lost or reacquired source survived");
            }
            var both=Frame(gun,fire,move);
            var queued=RidgeEffects.ListenerEvent.Fire(both,0);
            Check(marks.Start(both,queued),"coalesced launch refused");
            marks.Read(move);
            Check(Sample(both)==1 && point[0].position==expected,"coalesced travel did not settle at the latest point");
            marks.Clear();
            marks.Read(move);
            Check(Sample(both)==0 && marks.Count==0,"seek resurrected an earlier launch");
            var cursor=new Cursor();
            Consume(ref cursor,both,false,move.Serial,fire.Serial,move.Serial);
            Consume(ref cursor,both,false,move.Serial);
            var outgoing=Frame(gun,move);
            outgoing.SwitchPairedViewer(1);
            Consume(ref cursor,outgoing,true,move.Serial);
            Consume(ref cursor,first,true,fire.Serial);
            cursor.Cut(move.Serial);
            Consume(ref cursor,both,false,move.Serial);
            var forged=move;
            forged.Source=1;
            var invalid=Frame(gun,forged);
            cursor=default;
            Consume(ref cursor,invalid,false,move.Serial);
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

        // Staged oblique instant hit. A full ribbon used to join the two
        // flashes for the life of the shot. Exercise the actual publication
        // and both sight cuts without a camera, scene or shader build.
        private static void CutwaterExposure()
        {
            using var pool = new Pool(true);
            using var batch = new Batch(ColorSpace.Gamma);
            var gun = new Gun(false, Hull.Cutter);
            var port = new Vector3(3, 1, -2);
            var hit = port + new Vector3(6, -1, 8);
            var shot = Shot(1);
            shot.Outcome = RidgeImpactOutcome.Hull;
            bool Local(Vector3 tip)
            {
                Vector3 arm = tip - port;
                return arm.sqrMagnitude > 0 && arm.magnitude < gun.Weight &&
                    Vector3.Dot(arm.normalized, (hit - port).normalized) > .9999f;
            }
            Check(!Local(hit) && !Local(port) && !Local(port + Vector3.up), "bad flare controls");
            var hidden = shot;
            hidden.Source = -1;
            Check(hidden.ValidPayload(RidgeCombatRules.Transit) &&
                pool.Add(hidden, RidgeCombatRules.Transit, port, hit, 10, 0, gun) == -1, "hidden barrel exposed");
            foreach (int retained in new[]{shot.Source, shot.Target})
            {
                int slot = pool.Add(shot, RidgeCombatRules.Transit, port, hit, 10, 0, gun);
                Check(slot >= 0 && pool.Live[slot].Sample.End == hit, "lost fitted target");
                batch.Gather(pool);
                var onset = batch.Samples[0];
                Check(batch.Count == 1 && onset.Start == port && Local(onset.End) &&
                    onset.Tick == shot.Tick && onset.Duration == gun.Duration, "full, late or misplaced flare");
                pool.Advance(slot, gun.Duration / 2, true, null);
                batch.Gather(pool);
                Check(batch.Samples[0].End == onset.End && batch.Samples[0].Duration < onset.Duration,
                    "moving instead of cooling");
                batch.Gather(pool, withImpacts:false);
                Check(batch.Samples[0].End == hit, "effects-off aim cue lost");
                // A detail change clears particles even if time is held. A
                // surviving barrel flare cannot replace a missing hit at range.
                // The old path shortened this to the muzzle on resume.
                Check(Local(pool.Live[slot].VisibleEnd(true)), "missing short-flare control");
                pool.ClearImpacts();
                Check(pool.Advance(slot, gun.Duration / 2, false, null), "paused trace expired");
                batch.Gather(pool);
                Check(batch.Count == 1 && batch.Samples[0].End == hit &&
                    pool.Live[slot].VisibleEnd(true) == hit, "detail switch lost the authorized endpoint");
                pool.ClearImpacts();
                Check(pool.Live[slot].VisibleEnd(true) == hit && pool.Live[slot].Sample.End == hit,
                    "cleared impact reappeared after another detail switch");
                Check(!pool.Advance(slot, gun.Duration / 2, false, new HashSet<int>{retained}),
                    "one-sided sight retained a flash");
                batch.Gather(pool);
                Check(batch.Count == 0 && batch.Samples[0].Serial == 0, "ghost flash after sight cut");
            }
            Vector3 near = Vector3.Lerp(port, hit, .01f);
            Vector3 shortTip = gun.ExposureEnd(port, near, true);
            Check(Local(shortTip) && (shortTip - port).sqrMagnitude < (near - port).sqrMagnitude &&
                new Gun(true, Hull.Cutter).ExposureEnd(port, hit, true) == hit &&
                new Gun(false, Hull.Heavy).ExposureEnd(port, hit, true) == hit,
                "near-contact overrun or unrelated profile clipped");
        }

        // Staged seat report, like the detached field in RidgeMotionTests.
        // Exercise the actual setting, receipt, Cutwater sockets and submission.
        // No district, display, audio listener or saved preferences are needed.
        private static void HeldCutwater(bool batched)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            T Empty<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));
            void Bind(object owner, string name, object? value) =>
                owner.GetType().GetField(name, flags)!.SetValue(owner, value);
            var root = new GameObject("Held Cutwater control");
            try
            {
                using var motion = new RidgeMotion();
                var local = new RidgeLocalSettings(Array.Empty<string>());
                var detail = RidgeLocalSettings.EffectsDetail;
                using var fleet = new RidgeFleetView(root.transform, local);
                var lens = root.AddComponent<Camera>();
                lens.enabled = false;
                lens.transform.position = Vector3.forward * 1000; // Cull the draw after gathering.
                var mirror = Empty<RiverMirror>();
                Bind(mirror, "reflected", lens);
                var rig = Empty<ViewRig>();
                Bind(rig, nameof(ViewRig.Tactical), lens);
                Bind(rig, "commandMirror", mirror);
                var valley = Empty<ValleyScene>();
                Bind(valley, "features", new Transform?[RidgeFeature.Limit]);
                var field = Empty<RidgeField>();
                Bind(field, "valley", valley);
                Bind(field, "settings", local);
                Bind(field, "rig", rig);
                Bind(field, "fleet", fleet);
                Bind(field, "layout", RidgeMap.Reference);
                Bind(field, "motion", motion);
                var effects = new RidgeEffects(root.transform, field);
                T Read<T>(string name) => (T)typeof(RidgeEffects).GetField(name, flags)!.GetValue(effects)!;
                try
                {
                    // Select the diagnostic line backend without changing launch arguments.
                    if ((Read<Batch?>("batch") != null) != batched)
                    {
                        Read<Batch?>("batch")?.Dispose();
                        Read<Pool>("shots").Dispose();
                        Bind(effects, "shots", new Pool(batched));
                        Bind(effects, "batch", batched ? new Batch() : null);
                        Bind(effects, "lines", batched ? Array.Empty<LineRenderer>() : new LineRenderer[BattleEvent.Limit]);
                    }
                    var batch = Read<Batch?>("batch");
                    var lines = Read<LineRenderer[]>("lines");
                    var pool = Read<Pool>("shots");
                    var chips = Read<ParticleSystem>("impact");
                    var shot = Shot(1);
                    shot.Outcome = RidgeImpactOutcome.Hull;
                    shot.X = RidgeLayout.OriginX;
                    shot.TX = shot.X + 2 * RidgeLayout.Bank;
                    shot.Y = shot.TY = RidgeMap.Reference.MainY;
                    var source = new Contact { Id=shot.Source, Kind=Hull.Cutter, Seat=1, Health=8, Maximum=8,
                        X=shot.X, Y=shot.Y, Sighting=1 };
                    var target = new Contact { Id=shot.Target, Kind=Hull.Skimmer, Seat=0, Health=7, Maximum=8,
                        X=shot.TX, Y=shot.TY, Sighting=1 };
                    DuelView Frame(params Contact[] units) => new DuelView { Map=Arena.Ridge, Layout=RidgeMap.Reference,
                        Tick=shot.Tick, CombatRules=RidgeCombatRules.Transit, EventSerial=shot.Serial,
                        Events=new[]{shot}, Units=units }.PairedView(Side.FarShore,Side.Custodians);
                    void Show(DuelView view) => effects.Present(view, motion, RidgeWatch.Scale, playbackPaused:true);
                    Vector3 Tip() => batch == null ? lines[0].GetPosition(1) : batch.Samples[0].End;
                    bool Submitted() => batch == null ? lines[0].enabled : batch.Count == 1;
                    void Set(int level) => Check(local.TrySet(detail.Key, level) && field.EffectsDetail == level,
                        "detail change not applied");
                    int off = detail.Min, reduced = detail.Adjust(off,1), full = detail.Max;
                    foreach (var (first, next, kept) in new[]{(off,reduced,source),(reduced,full,target),(full,off,source)})
                    {
                        effects.CutView(0);
                        Set(first);
                        var held = Frame(source,target);
                        Show(held);
                        var receipt = effects.Incidents(held);
                        Check(pool.Count == 1 && Submitted() && receipt.Count == 1, "missing Cutwater at onset");
                        var trace = pool.Live[0];
                        var hit = trace.Sample.End;
                        Check(trace.Source == source.Id && trace.Target == target.Id && trace.Gun.Cutwater &&
                            trace.Sample.Tick == shot.Tick && trace.Sample.Duration == trace.Gun.Duration &&
                            (first == off ? Tip() == hit && chips.particleCount == 0 :
                                Tip() != hit && chips.particleCount > 0), "wrong target, time or onset exposure");
                        foreach (int setting in new[]{next,first,full})
                        {
                            Set(setting);
                            Show(held);
                            Check(pool.Count == 1 && Submitted() && Tip() == hit && chips.particleCount == 0 &&
                                pool.Live[0].Sample.Duration == trace.Sample.Duration && pool.Live[0].Until == trace.Until &&
                                Read<float>("elapsed") == 0, "held switch lost or restarted contact, batch=" + batched);
                            // Publish invalidates the prior reader even for an identical serial.
                            Check(receipt.TryTop(out var front) && front.Hits == 1 && front.Serial == shot.Serial &&
                                front.Impact.Id == shot.Target && front.Damage == shot.Damage &&
                                Read<Cursor>("cursor").Serial == shot.Serial, "held receipt replayed or lost");
                        }
                        Show(Frame(kept));
                        Check(pool.Count == 0 && !Submitted(), "one-sided sight left a submitted shot");
                    }
                }
                finally
                {
                    // The player defers destruction. Edit-mode fixtures release their own native objects now.
                    Read<Batch?>("batch")?.Dispose();
                    Read<Pool>("shots").Dispose();
                    foreach (string name in new[]{"ink","contact","glints","railReport","heavyReport","contactReport"})
                        if (Read<Object?>(name) is { } item) Object.DestroyImmediate(item);
                    foreach (var clip in Read<AudioClip[]>("clips")) Object.DestroyImmediate(clip);
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static void Consume(ref Cursor reader, DuelView view, bool retire, long serial, params long[] expected)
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

        // Staged discontinuities cross both signed and unsigned low-word
        // boundaries without replaying a retired hit or losing its successor.
        private static void WideCursor()
        {
            var cursor = new Cursor();
            foreach (long fence in new long[] { int.MaxValue, uint.MaxValue, long.MaxValue - 1 })
            {
                long next = fence + 1;
                var view = Report(Tick, next, fence, Shot(fence), Shot(next));
                Consume(ref cursor, view, true, next, next);
                Consume(ref cursor, view, false, next);
                Check(cursor.Retired == fence, "narrow retirement fence");
                var unit = new Contact { Sighting = 1, SeenFrom = Tick, SeenAfter = fence };
                Check(!unit.InSighting(Shot(fence)) && unit.InSighting(Shot(next)), "reacquisition crossed the fence");
            }
            Consume(ref cursor, Report(Tick, 1, 0, Shot(1)), true, 1);
            using var pool = new Pool(true);
            var gun = new Gun(false, Hull.Heavy);
            const long high = (1L << 32) + 1;
            Check(Add(pool, Shot(1), 0, gun) == 0 && Add(pool, Shot(high), 1, gun) == 1 &&
                pool.Live[0].Sample.Serial == pool.Live[1].Sample.Serial &&
                pool.Live[0].Serial == 1 && pool.Live[1].Serial == high, "packed trace replaced the receipt");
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
