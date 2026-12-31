#nullable enable
using System;
using System.Reflection;
using System.Runtime.Serialization;
using UnityEngine;
using Read = Crossing.RidgeIncidents.Read;

namespace Crossing.Editor
{
    public static class RidgeIncidentTests
    {
        private static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("Ridge incident " + detail);
        }

        // Isolate the presentation reader from particles and devices. Feed the
        // same receipt window and endpoint resolution used by RidgeEffects.
        private sealed class Reader
        {
            private readonly RidgeIncidents book = new();
            private RidgeEffects.EventCursor cursor;
            internal int AdmittedCues { get; private set; }

            internal Read Show(DuelView view)
            {
                if (cursor.Begin(view)) book.Clear();
                if (!ReferenceEquals(cursor.Previous, view))
                {
                    var stream = cursor.Unread(view, BattleEvent.PresentationTicks);
                    while (stream.Read(out _, out int row))
                        if (book.Observe(view, cursor.Previous, row).Allows(view)) AdmittedCues++;
                    cursor.Accept(stream);
                    book.Publish(view.Tick);
                }
                return new Read(book);
            }

            // The projected motion fixture has no particle or device owner.
            // Bind only the admitted receipt and its book to the field reader.
            internal void Stage(RidgeEffects source, DuelView report)
            {
                Show(report);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(RidgeEffects).GetField("cursor", flags)!.SetValue(source, cursor);
                typeof(RidgeEffects).GetField("incidents", flags)!.SetValue(source, book);
            }

            internal void Cut(int through)
            {
                cursor.Cut(through);
                book.Clear();
            }
        }

        // Deliberate control for input ownership, not a rendering or order
        // acceptance claim. The first successor expires one tick before the
        // other two. All three active rows compete with one waiting worker.
        internal static void Submitted(RidgeField field, DuelView sample, Action<DuelView,double> submit)
        {
            int X(int id) => RidgeLayout.OriginX + (2 * id + 1) * RidgeIncidents.Radius;
            Contact Worker(int id)
            {
                var worker = Body(id, Hull.Worker);
                worker.Maximum = 75;
                worker.X = X(id);
                worker.Y = sample.Layout.MainY;
                if (id == 4)
                {
                    worker.Duty = Duty.Alloy;
                    worker.Standby = Standby.Unsafe;
                }
                return worker;
            }
            DuelView Stage(int tick, params BattleEvent[] hits) =>
                new DuelView { Map = Arena.Ridge, Layout = sample.Layout, Tick = tick, EventSerial = 3,
                    Events = hits, Units = new[] { Worker(1), Worker(2), Worker(3), Worker(4) } }
                    .PairedView(sample.FactionOf(0), sample.FactionOf(1));
            int y = sample.Layout.MainY, end = Tick + BattleEvent.PresentationTicks;
            var first = Stage(Tick, Hit(1, 1, y, Tick - 1, x: X(1)), Hit(2, 2, y, x: X(2)),
                Hit(3, 3, y, x: X(3)));
            var expired = Stage(end);
            var quiet = Stage(end + 1);
            var reader = new Reader();
            var effects = (RidgeEffects)FormatterServices.GetUninitializedObject(typeof(RidgeEffects));
            var binding = typeof(RidgeField).GetField("effects", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var previous = binding.GetValue(field);
            // PickField skips construction. ResetRidge releases the seat's
            // inset through the field's real survey, even without a texture.
            var survey = typeof(RidgeField).GetField("shroud", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var priorSurvey = survey.GetValue(field);
            using var shroud = new RidgeShroud();
            var owner = new GameObject("Incident input control");
            owner.SetActive(false);
            double at = Time.realtimeSinceStartupAsDouble;
            try
            {
                binding.SetValue(field, effects);
                survey.SetValue(field, shroud);
                owner.AddComponent<DuelDesk>().CheckIncidentInput(field, first, expired, quiet, report =>
                {
                    reader.Stage(effects, report);
                    submit(report, ++at);
                }, Check);
            }
            finally
            {
                survey.SetValue(field, priorSurvey);
                binding.SetValue(field, previous);
                UnityEngine.Object.DestroyImmediate(owner);
            }
            Debug.Log("RIDGE_INCIDENT_INPUT_PASS submitted,operations,worker,focus,stale,cycle,ack,return,watch,reset");
        }

        // The victim comes from the paid crossing order, independently
        // of the impact report. Replaying the held frame cannot warn twice.
        internal static void RecordedLoss(DuelView before,DuelView view,DuelView other,int victim)
        {
            var seat=new Reader();
            Check(seat.Show(before).Count==0,"Seek replayed a previous attack.");
            var active=seat.Show(view);
            Check(active.Count==1 && active.TryTop(out var front) && front.Impact.Id==victim &&
                front.Impact.Lost && front.Losses==1 && front.Hits==1 && active.TakeAlert(out _) &&
                !seat.Show(view).TakeAlert(out _),"Recorded impact warning lost or duplicated.");
            Check(other.IsAllSeatsObserver && new Reader().Show(other).Count==0 &&
                seat.Show(other).Count==0 && active.Count==0,"Observer acquired the victim warning.");
        }

        // Deliberately stage simultaneous hits on separated fronts.
        internal static void TwoFronts(DuelView before,DuelView view,DuelView other,int north,int south)
        {
            var seat = new Reader();
            Check(seat.Show(before).Count == 0, "seek replayed the approach");
            var active = seat.Show(view);
            Check(active.Count == 2 && active.TryTop(out var first) && first.Impact.Id == south &&
                first.Losses == 1 && first.Impact.Lost && active.TryNext(first.Key, out var second) &&
                second.Impact.Id == north && second.Losses == 0 &&
                first.Hits == 1 && second.Hits == 1, "staged casualties or fronts changed");
            Check(active.TakeAlert(out _) && active.TakeAlert(out _) && !seat.Show(view).TakeAlert(out _),
                "simultaneous warnings missing or repeated");
            Check(other.IsAllSeatsObserver && new Reader().Show(other).Count == 0 &&
                seat.Show(other).Count == 0 && active.Count == 0, "all-seat observer received a command warning");
        }

        // Staged timing, locality, disclosure and stale input controls. The
        // struck IDs and anonymous sources are deliberately independent.
        private const int Tick = BattleEvent.PresentationTicks + 1;
        private static int North => South - 2 * RidgeIncidents.Radius;
        private static int South => RidgeMap.Reference.MainY;
        private static Contact Body(int id, Hull kind = Hull.Patrol, int seat = 0) =>
            new() { Id = id, Seat = seat, Health = 1, Kind = kind, Sighting = 1 };

        private static BattleEvent Hit(long serial, int target, int y, int tick = Tick,
            bool loss = false, int x = RidgeLayout.OriginX) =>
            new() { Serial = serial, Tick = tick, Source = -1, Target = target, X = x, Y = y, TX = x, TY = y,
                Outcome = RidgeImpactOutcome.Hull, Damage = 1, Lethal = loss };

        private static DuelView Frame(int tick, long serial, BattleEvent[] events, params Contact[] bodies) =>
            new DuelView { Tick = tick, Map = Arena.Ridge, Layout = RidgeMap.Reference, EventSerial = serial,
                Events = events, Units = bodies }.PairedView();

        // Deliberately staged owner-only controls for the compact advisory. The
        // production proof is the paid gather and dock repair in the private replay.
        private static void RepairFeedback()
        {
            var selected=new System.Collections.Generic.HashSet<int> { 5, 7, 9 };
            var paid=new BattleEvent { Serial=1, Tick=Tick, Source=7, Target=21, Repaired=8 };
            DuelView Sample(int hp,Work state,BattleEvent? receipt=null,int ticks=0,int now=Tick,
                int sourceSeat=0,int targetSeat=0,bool missing=false)
            {
                var worker=Body(7,Hull.Worker,sourceSeat);
                worker.State=state; worker.WorkTicks=ticks;
                worker.RepairId=state==Work.Repair ? 21 : -1;
                var dock=Body(21,Hull.Dock,targetSeat);
                dock.Health=hp; dock.Maximum=600;
                var events=receipt.HasValue ? new[] { receipt.Value } : Array.Empty<BattleEvent>();
                return Frame(now,events.Length,events,missing ? new[] { worker } : new[] { worker,dock });
            }
            var enRoute=DuelDesk.RepairAdvice(Sample(582,Work.Repair),selected,7);
            var onSite=DuelDesk.RepairAdvice(Sample(582,Work.Repair,ticks:1),selected,7);
            var patch=paid; patch.Repaired=10;
            var progress=DuelDesk.RepairAdvice(Sample(592,Work.Repair,patch),selected,7);
            Check(enRoute?.Title=="Dock #21 repair assigned" && onSite?.Title=="Repairing Dock #21" &&
                onSite?.Detail=="Worker #7 · 582/600 HP" && progress?.Detail=="+10 HP · 592/600 HP",
                "assignment, execution and paid progress must stay distinct");
            var finished=Sample(600,Work.Idle,paid,now:Tick+BattleEvent.PresentationTicks);
            var done=DuelDesk.RepairAdvice(finished,selected,0);
            Check(done?.Id==21 && done?.Title=="Dock #21 repaired" && done?.Detail=="+8 HP · 600/600 HP",
                "owner lost the final partial repair at the presentation boundary");
            var refit=new BattleEvent { Serial=1,Tick=Tick,Source=7,Target=19,
                Brace=GuardBrace.Port,Outcome=RidgeImpactOutcome.BraceRepair };
            var guard=Body(19);
            guard.Health=guard.Maximum=75;
            var frame=Frame(Tick,1,new[]{refit},Body(7,Hull.Worker),guard);
            frame.GuardSpeedMmPerSecond=Duel.GuardProjectileSpeed.Initial;
            Check(DuelDesk.RepairAdvice(frame,selected,0)?.Detail=="Port brace restored · 75/75 HP",
                "component repair lost or reported as health");
            var invalidRefit=refit;
            invalidRefit.Brace=GuardBrace.Both;
            Check(!DuelDesk.RepairAdvice(Frame(Tick,1,new[]{invalidRefit},Body(7,Hull.Worker),guard),selected,0).HasValue,
                "a single refit claimed both braces");
            var mixed=paid; mixed.Damage=1;
            var future=paid; future.Tick++;
            foreach(var sample in new[] {
                Sample(600,Work.Idle), Sample(600,Work.Idle,mixed), Sample(600,Work.Idle,future),
                Sample(600,Work.Idle,paid,now:Tick+BattleEvent.PresentationTicks+1),
                Sample(592,Work.Idle,paid), Sample(600,Work.Move,paid), Sample(600,Work.Idle,paid,sourceSeat:1),
                Sample(600,Work.Idle,paid,targetSeat:1), Sample(600,Work.Idle,paid,missing:true)
            }) Check(!DuelDesk.RepairAdvice(sample,selected,0).HasValue,
                "ineligible, stale or unconfirmed completion reached the advisory");
            selected.Remove(7);
            Check(!DuelDesk.RepairAdvice(finished,selected,0).HasValue &&
                !DuelDesk.RepairAdvice(Sample(582,Work.Repair),selected,7).HasValue,
                "selection change kept repair authority");
            Check(DuelDesk.CarriedOre(8,false)=="8 raw alloy" && DuelDesk.CarriedOre(2,true)=="2 rare ore",
                "cargo was labelled as spendable stock");
        }

        // Synthetic contacts isolate the actual group reader and labels from
        // rendering. CargoProjectionChecks supplies the same owner facts from
        // real recovery, extraction, wire and delivery. No scene or player IO.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyCargo()
        {
            var scrap=Body(11,Hull.Worker);
            scrap.Cargo=scrap.Scrap=7;
            scrap.State=Work.Move;
            var empty=Body(12,Hull.Worker);
            var ore=Body(13,Hull.Worker);
            ore.Cargo=3;
            var rare=Body(14,Hull.Worker);
            rare.Cargo=2; rare.CargoKind=1;
            var guard=Body(15);
            guard.Fire=FirePolicy.Hold;
            guard.EscortId=scrap.Id;
            var opponent=Body(16,Hull.Worker,seat:1);
            opponent.Cargo=51; // Deliberate private sentinel, never display it.
            var idle=Body(17,Hull.Worker);
            var rill=Body(21,Hull.Skimmer);
            rill.Cargo=9;
            var sluice=Body(22,Hull.Sluice);
            sluice.Cargo=4; sluice.CargoKind=1;
            var courier=Body(23,Hull.Worker);
            courier.AmmoPack=1;
            const int delivered=19,deliveredRare=5;
            var report=new DuelView { Tick=Tick, Map=Arena.Ridge, Layout=RidgeMap.Reference,
                Delivered=delivered, DeliveredRare=deliveredRare,
                Units=new[]{guard,empty,rare,ore,scrap,opponent,idle,rill,sluice,courier} }.PairedView();
            var owner=new GameObject("Grouped cargo control");
            owner.SetActive(false);
            try
            {
                var desk=owner.AddComponent<DuelDesk>();
                const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
                const BindingFlags shared=BindingFlags.Static|BindingFlags.NonPublic;
                var type=typeof(DuelDesk);
                type.GetField("view",instance)!.SetValue(desk,report);
                var ids=(System.Collections.Generic.HashSet<int>)type.GetField("selected",instance)!.GetValue(desk);
                object Select(params Contact[] actors)
                {
                    ids.Clear();
                    foreach(var actor in actors) ids.Add(actor.Id);
                    return type.GetMethod("CountRidge",instance)!.Invoke(desk,new object[]{report});
                }
                string Group(params Contact[] actors) =>
                    (string)type.GetMethod("GroupLoad",shared)!.Invoke(null,new[]{Select(actors)});
                string Single(Contact actor) =>
                    (string)type.GetMethod("RidgeStatus",instance)!.Invoke(desk,new object[]{report,actor});

                string grouped=Group(scrap,empty);
                string mixed=Group(ore,scrap);
                string convoy=(string)type.GetMethod("ConvoyLine",shared)!.Invoke(null,
                    new[]{report,Select(scrap,guard)});
                Select(scrap);
                object cue=type.GetMethod("FirstOrder",instance)!.Invoke(desk,new object[]{report});
                string title=(string)cue.GetType().GetField("Item3")!.GetValue(cue);
                Check(Single(scrap)=="Moving   ·   7 scrap" && Single(ore)=="Idle   ·   Carrying 3 raw alloy" &&
                    Group(empty,idle)=="Empty cargo" && Group(ore,rare)=="3 raw alloy · 2 rare ore",
                    "lost single, empty or genuine ore");
                Check(Group(rill,sluice,courier)=="1 worker · 9 raw alloy · 4 rare ore · 1 round" &&
                    Single(courier)=="Idle   ·   1 round","fleet, industrial or ammunition load changed");
                Check(grouped=="7 scrap" && mixed=="3 raw alloy · 7 scrap" &&
                    convoy=="Escorting  ·  7 scrap  ·  Hold fire" && title=="7 scrap aboard",
                    $"loads grouped=[{grouped}] mixed=[{mixed}] convoy=[{convoy}] marching=[{title}]");
                Check(Group(empty,scrap,scrap,opponent)==grouped &&
                    Group(rare,empty,ore,scrap)=="3 raw alloy · 2 rare ore · 7 scrap",
                    "selection order, duplicate or foreign ID changed physical cargo");

                const string threeCarriers="3 raw alloy · 7 scrap";
                void CheckCarriers(params Contact[] selection)
                {
                    object totals=Select(selection);
                    int count=(int)totals.GetType().GetProperty("Count")!.GetValue(totals);
                    string label=(string)type.GetMethod("GroupLoad",shared)!.Invoke(null,new[]{totals});
                    Check(count==3 && label==threeCarriers,$"expected three carriers, saw {count}: [{label}]");
                }
                CheckCarriers(scrap,empty,ore);
                Check(Group(empty)=="Empty cargo","changing the group retained an earlier load");
                CheckCarriers(ore,empty,scrap);
                Check(Group(opponent,Body(31,Hull.Worker))=="Empty cargo",
                    "foreign or unreported selection contributed a load");
                CheckCarriers(ore,scrap,scrap,empty,opponent,Body(31,Hull.Worker));
                Check((report.Delivered,report.DeliveredRare)==(delivered,deliveredRare),
                    "displaying pending loads changed study delivery credit");
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
            Debug.Log("RIDGE_CARGO_PASS single,group,mixed,empty,convoy,marching,private");
        }

        // Adverse reports isolate the Stage observer. The standard supply
        // route cannot order recovery. A salvage-enabled rule may reuse the
        // same service lane and report an unrelated income rise on that tick.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyDistrictCargo()
        {
            var home=Body(18,Hull.Base);
            var district=new StageSupply(19);
            var ledger=(System.Collections.Generic.Dictionary<int,(int Node,int Tick)>)
                typeof(StageSupply).GetField("laden",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(district);
            bool Registers(int time,int raw,int scrap,int kind)
            {
                var hand=Body(19,Hull.Worker);
                hand.State=Work.Return;
                hand.NodeId=RidgeLayout.HomeNode(0);
                hand.Cargo=raw; hand.Scrap=scrap; hand.CargoKind=kind;
                var report=new DuelView { Solo=true,Tick=time,Map=Arena.Ridge,
                    Layout=RidgeMap.Reference,Units=new[]{home,hand} }.PairedView();
                Check(!district.Next(report).HasValue,"insufficient crew issued a live supply order");
                return ledger.ContainsKey(hand.Id);
            }
            Check(Registers(Tick,3,0,0) && !Registers(Tick+1,7,7,0) &&
                !Registers(Tick+2,2,0,1) && Registers(Tick+3,7,0,0),
                "Stage mistook salvage, rare ore or stale cargo for a new district alloy load");
        }

        // A stale button and the current alert share the low 32 bits.
        // They must remain distinct for keyboard, pointer and direct reads.
        private static void WideAlerts()
        {
            const long key = (1L << 32) + 1;
            var reader = new Reader();
            var report = reader.Show(Frame(Tick, key + 1,
                new[] { Hit(key, 1, North), Hit(key + 1, 2, South) }, Body(1), Body(2)));
            Check(report.Count == 2 && !report.TryGet(1, out _) && report.TryGet(key, out var first) &&
                first.AlertSerial == key && first.Impact.Serial == key && report.TryNext(key, out var second) &&
                second.Key == key + 1 && !report.Acknowledge(key, 1) && report.Acknowledge(key, key),
                "incident alias or stale acknowledgement");
            var live = new FieldHud.HudTarget(key, target:key);
            Check(live.Same(new FieldHud.HudTarget(key, target:key)) &&
                !live.Same(new FieldHud.HudTarget(1, target:key)) &&
                !live.Same(new FieldHud.HudTarget(key, target:1)), "stale incident retained focus");
        }

        private static void Fronts()
        {
            var reader = new Reader();
            var first = Frame(Tick, 3, new[] { Hit(1, 1, North), Hit(2, 1, North), Hit(3, 2, South) },
                Body(1), Body(2, Hull.Worker));
            var report = reader.Show(first);
            ulong listener = report.Cut;
            Check(listener != 0 && report.Count == 2 && !report.TryAt(-1, out _) && !report.TryAt(report.Count, out _) &&
                report.TryAt(report.Count - 1, out _) && report.TryGet(1, out var north) &&
                north.Hits == 2 && north.Damage == 2 && north.Serial == 2 && north.AlertSerial == 1,
                "repeated hit changed front, damage, bounds or alert identity");
            Check(report.TryNext(0, out var top) && top.Key == 3 && top.Urgency == IncidentUrgency.High &&
                report.TryNext(3, out var next) && next.Key == 1 && report.TryNext(1, out var loop) &&
                loop.Key == 3 && !loop.Acknowledged, "ranking, wrap or passive read");
            var copy = report;
            Check(report.TakeAlert(out var a) && copy.TakeAlert(out var b) && a.Key != b.Key &&
                !reader.Show(first).TakeAlert(out _) && report.Acknowledge(3, 3) &&
                !copy.Acknowledge(3, 3) && report.TryTop(out var remaining) && remaining.Key == 1 &&
                report.TryGet(3, out var known) && known.Acknowledged, "attention cursor or acknowledgement");

            var later = reader.Show(Frame(Tick + 1, 4, new[] { Hit(4, 2, South, Tick + 1) }, Body(2, Hull.Worker)));
            Check(report.Count == 0 && report.Cut == 0 && later.Cut == listener &&
                !report.Acknowledge(1, 1) && !later.TakeAlert(out _) &&
                later.TryGet(3, out var quiet) && quiet.Acknowledged && quiet.Hits == 2,
                "repeated casualty warning or stale read");
            var loss = reader.Show(Frame(Tick + 2, 6, new[] { Hit(5, 2, South, Tick + 2, true),
                Hit(6, 3, South, Tick + 2) }, Body(3, Hull.Worker)));
            Check(loss.TakeAlert(out var changed) && changed.Key == 3 && changed.AlertSerial == 5 &&
                changed.Impact.Id == 2 && changed.Impact.Lost && changed.Losses == 1 && changed.Hits == 4 &&
                !loss.TakeAlert(out _) && !loss.Acknowledge(3, 3) && loss.Acknowledge(3, 5),
                "lost identity, aggregate or stale acknowledgement");
            var critical = reader.Show(Frame(Tick + 3, 7, new[] { Hit(7, 4, South, Tick + 3) }, Body(4, Hull.Base)));
            Check(critical.TryTop(out var alarm) && alarm.Key == 3 && alarm.Urgency == IncidentUrgency.Critical &&
                alarm.Impact.Id == 4 && alarm.Losses == 1 && critical.TakeAlert(out _) &&
                critical.Acknowledge(3, 7) && critical.Acknowledge(1, 1) && !critical.TryTop(out _) &&
                critical.TryNext(0, out var history) && history.Acknowledged, "escalation or unresolved history");
            reader.Cut(7);
            var reset = reader.Show(first);
            Check(critical.Count == 0 && critical.Cut == 0 && reset.Cut != 0 && reset.Cut != listener &&
                reset.Count == 0, "explicit cut replayed a stale tail");
        }

        // A ShoreRain volley removes its victim before the report arrives.
        // A single pass must count both hits, including interleaved attacks,
        // without replaying the vanished actor's earlier effects or warnings.
        private static void LossVolley()
        {
            var first = Hit(1, 1, North);
            first.Damage = 5;
            var loss = Hit(3, 1, North, loss: true);
            loss.Damage = 10;
            var reader = new Reader();
            reader.Show(Frame(Tick - 1, 0, Array.Empty<BattleEvent>(), Body(1), Body(2), Body(3)));
            var end = Frame(Tick, 4, new[] { first, Hit(2, 2, South), loss, Hit(4, 3, South) }, Body(3));
            var log = reader.Show(end);
            Check(log.Count == 2 && log.TryTop(out var dead) && dead.Impact.Id == 1 && dead.Impact.Lost &&
                dead.Hits == 2 && dead.Damage == 15 && dead.Losses == 1 && dead.AlertSerial == 3 &&
                DuelDesk.IncidentText(dead, Side.Custodians) == ("Guard #1 lost", "1 lost · 2 hits") &&
                log.TryNext(dead.Key, out var other) && other.Impact.Id == 3 && other.Hits == 1 &&
                other.Damage == 1 && reader.AdmittedCues == 2, "incomplete volley, invented cue or crossed fronts");
            Check(log.TakeAlert(out var danger) && danger.AlertSerial == 3 &&
                log.TakeAlert(out var normal) && normal.AlertSerial == 4 && !log.TakeAlert(out _) &&
                log.Acknowledge(3, 3) && !reader.Show(end).TakeAlert(out _) && reader.AdmittedCues == 2,
                "volley emitted an extra warning or replayed a held receipt");

            // Missing, stale and foreign contacts cannot contribute totals.
            var missing = new Reader();
            missing.Show(Frame(Tick - 1, 0, Array.Empty<BattleEvent>(), Body(1)));
            Check(missing.Show(Frame(Tick, 1, new[] { first })).Count == 0 && missing.AdmittedCues == 0,
                "a disappearance without an authorized casualty raised a warning");
            missing.Show(Frame(Tick, 1, Array.Empty<BattleEvent>(), Body(1)));
            var later = missing.Show(Frame(Tick, 3, new[] { first, loss }));
            Check(later.TryTop(out var fresh) && fresh.Hits == 1 && fresh.Damage == 10,
                "a previous receipt supplied an unconfirmed hit");
            var retired = Body(1);
            retired.SeenAfter = 1;
            var stale = new Reader();
            stale.Show(Frame(Tick, 0, Array.Empty<BattleEvent>(), retired));
            Check(stale.Show(Frame(Tick, 3, new[] { first, loss })).TryTop(out var seen) &&
                seen.Hits == 1 && seen.Damage == 10, "retired sighting increased loss totals");
            var enemy = new Reader();
            enemy.Show(Frame(Tick - 1, 0, Array.Empty<BattleEvent>(), Body(1, seat: 1)));
            Check(enemy.Show(Frame(Tick, 3, new[] { first, loss })).Count == 0,
                "a foreign loss raised a defending warning");
        }

        // Deliberately staged District receipts. All survivors have one HP,
        // including the HQ. Neither health nor role proves a damaging hit.
        private static void ZeroHull()
        {
            BattleEvent Strike(int serial, int target, int tick, bool zero, bool loss = false, int? y = null)
            {
                var row = Hit(serial, target, y ?? North, tick, loss);
                row.Outcome = zero ? RidgeImpactOutcome.ZeroHull : RidgeImpactOutcome.Hull;
                if (zero) row.Damage = 0;
                return row;
            }
            var reader = new Reader();
            var hq = Body(1, Hull.Base);
            var zero = Strike(1, 1, Tick, true);
            var notice = reader.Show(Frame(Tick, 1, new[] { zero }, hq));
            Check(DuelDesk.IncidentPair(notice, 0, out var shown, out var next) && next.Key == 0 &&
                shown.Key == 1 && shown.AlertSerial == 1 && shown.Impact.Id == 1 && shown.Impact.Y == North &&
                shown.Urgency == IncidentUrgency.Information && shown.Damage == 0 && shown.Losses == 0 &&
                DuelDesk.IncidentText(shown, Side.Custodians) == ("HQ #1 hit", "No hull damage") &&
                !notice.TakeAlert(out _) && notice.Acknowledge(1, 1), "zero hull raised an alarm or lost navigation");
            var repeat = reader.Show(Frame(Tick, 2, new[] { zero, Strike(2, 1, Tick, true) }, hq));
            Check(repeat.TryGet(1, out var known) && known.Hits == 2 && known.Acknowledged &&
                DuelDesk.IncidentText(known, Side.Custodians).Detail == "2 hits · no hull damage" &&
                !repeat.TryTop(out _) && !repeat.TakeAlert(out _), "zero hull replay or repeat rearmed a notice");

            var mixed = reader.Show(Frame(Tick + 1, 4, new[] { Strike(3, 2, Tick + 1, false),
                Strike(4, 1, Tick + 1, true) }, hq, Body(2)));
            Check(mixed.TryTop(out var hurt) && hurt.Key == 1 && hurt.AlertSerial == 3 && hurt.Serial == 4 &&
                hurt.Hits == 4 && hurt.Damage == 1 && hurt.Impact.Id == 2 && !mixed.Acknowledge(1, 1) &&
                DuelDesk.IncidentText(hurt, Side.Custodians) == ("Guard #2 hit", "4 hits seen · 1 damage") &&
                DuelDesk.AttackWindow.TakeHighest(mixed) == IncidentUrgency.Moderate && !mixed.TakeAlert(out _) &&
                mixed.Acknowledge(1, 3), "zero hull masked or escalated real damage");
            var loss = reader.Show(Frame(Tick + 3, 6, new[] { Strike(5, 2, Tick + 2, false, true),
                Strike(6, 1, Tick + 3, true) }, hq));
            Check(loss.TryTop(out var lost) && lost.AlertSerial == 5 && lost.Impact.Lost && lost.Damage == 2 &&
                DuelDesk.IncidentText(lost, Side.Custodians) == ("Guard #2 lost", "1 lost · 6 hits") &&
                DuelDesk.AttackWindow.TakeHighest(loss) == IncidentUrgency.High,
                "zero hull displaced the casualty or changed its warning");
            int end = Tick + 3 + BattleEvent.PresentationTicks;
            var tail = reader.Show(Frame(end, 6, Array.Empty<BattleEvent>(), hq));
            Check(tail.TryTop(out var quiet) && quiet.Key == 1 && quiet.Impact.Id == 1 && quiet.Hits == 1 &&
                quiet.Damage == 0 && quiet.Losses == 0 && quiet.Urgency == IncidentUrgency.Information &&
                !tail.Acknowledge(1, 5) && !tail.TakeAlert(out _), "zero hull sustained an expired loss");
            var resumed = reader.Show(Frame(end, 8, new[] { Strike(7, 1, end, false),
                Strike(8, 3, end, true, y: South) }, hq, Body(3, Hull.Worker)));
            Check(DuelDesk.IncidentPair(resumed, 0, out var urgent, out var other) && urgent.Key == 1 &&
                urgent.AlertSerial == 7 && other.Key == 8 && other.Urgency == IncidentUrgency.Information &&
                DuelDesk.AttackWindow.TakeHighest(resumed) == IncidentUrgency.Critical && !resumed.TakeAlert(out _),
                "simultaneous zero hull suppressed a real HQ warning or displaced the other front");

            var untyped = zero;
            untyped.Outcome = RidgeImpactOutcome.None;
            Check(new Reader().Show(Frame(Tick, 1, new[] { zero }, hq)).Count == 1 &&
                new Reader().Show(Frame(Tick, 3, new[] { untyped, Strike(2, 1, Tick, true, true),
                    Strike(3, 2, Tick, true) }, hq, Body(2, seat: 1))).Count == 0,
                "typed zero hull and invalid or foreign contacts were not distinguished");
        }

        // Staged seat reports for one admitted hit. Compare the HUD with
        // the real pointer preview, never assume the host accepted an order.
        private static void BraceFunding(RidgeIncident fault, BattleEvent hit, Contact guard)
        {
            var worker = Body(7, Hull.Worker);
            var spare = Body(8, Hull.Worker);
            var report = Frame(Tick, hit.Serial, new[] { hit }, worker, spare, guard);
            report.GuardSpeedMmPerSecond = Duel.GuardProjectileSpeed.Initial;
            int cost = report.Config.RepairCost;
            var target = new RidgeSelection.Target(RidgeSelection.Subject.Unit, guard.Id);
            RidgeOrders.Order Preview(Contact who) => RidgeOrders.Resolve(report, new[] { who.Id }, target);
            string Detail(bool compact = false) => DuelDesk.IncidentText(fault, report.Own, report, compact).Detail;
            string empty = $"Broken · {cost} alloy to fix, 0 in stock";
            Check(!Preview(worker).Allowed && Detail() == empty &&
                DuelDesk.IncidentText(fault, report.Own, report, true) ==
                    ("Guard #19 · Port", $"Brace out · 0/{cost} alloy"), "unfunded repair prompted a dispatch");

            var hud = new FieldHud { LayoutOnly = true, Display = new RidgeHudSettings() };
            hud.Begin(default);
            hud.BeginLayout(1440, 810, default);
            float width = Mathf.Max(hud.LabelWidth("Guard #19 · Port", 13, true),
                hud.LabelWidth($"Brace out · 0/{cost} alloy", 13, false)) + 1;
            Check(DuelDesk.IncidentText(fault, report.Own, report, hud: hud, width: width) ==
                DuelDesk.IncidentText(fault, report.Own, report, true), "alert ignored its measured text area");

            worker.State = Work.Build;
            worker.PaidAlloy = cost;
            Check(Preview(worker).WorkerId == worker.Id && !Preview(spare).Allowed && Detail() == empty,
                "refundable escrow became stock or paid for a different worker");
            worker.State = Work.Idle;
            worker.PaidAlloy = 0;
            report.KeepAlloy = report.Stock = cost;
            var offered = Preview(worker);
            int dispatched = 0;
            int Send(RidgeOrders.Order order) =>
                RidgeOrders.Issue(report, new[] { worker.Id }, order, _ => { dispatched++; return true; });
            Check(offered.Action == Maneuver.Repair && Send(offered) == 1 && dispatched == 1 &&
                Detail() == $"Broken · {cost} alloy to fix" &&
                Detail(true) == $"Brace out · {cost} alloy", "manual quote subtracted the Service reserve");
            Check(report.Config.TrySet(RidgeConfig.IndexOf("repairCost"), cost + 1, out var changed), "repair edit");
            report.Config = changed;
            report.AlloyFraction = 25;
            Check(!Preview(worker).Allowed && Detail() == $"Broken · {cost + 1} alloy to fix, {cost}.25 in stock",
                "stale price or rounded wallet after a live edit");

            worker.State = Work.Repair;
            worker.RepairId = guard.Id;
            var prior = new RidgeSeatOverview(report);
            string Fee() => DuelDesk.OperationFee(report, guard);
            var existing = Preview(worker);
            Check(prior.HasService(guard.Id) && !existing.Allowed && existing.WorkerId == worker.Id &&
                existing.Hint.Contains("assigned") && Fee() == "Repair assigned" &&
                Detail() == "Broken · Repair assigned" &&
                Detail(true) == "Brace out · Assigned", "existing order lost its claim after stock changed");
            var second = Preview(spare);
            Check(!second.Allowed && second.Hint == existing.Hint && Send(existing) == 0 && dispatched == 1,
                "stock concealed the existing job or let a duplicate through");
            report.Stock = changed.RepairCost;
            Check(Send(offered) == 0 && dispatched == 1, "a stale repair click submitted the same worker twice");
            Check(!Preview(spare).Allowed && Detail() == "Broken · Repair assigned",
                "a second worker could displace a posted repair");
            worker.Duty = Duty.Service;
            Check(Detail() == "Broken · Repair assigned", "reserve changed an assignment into a payment");
            worker.Seat = 1;
            Check(Detail() == $"Broken · {changed.RepairCost} alloy to fix" &&
                DuelDesk.OperationFee(report, guard, prior) == $"Repair · {changed.RepairCost} alloy per brace",
                "foreign job influenced a private quote");
            worker.Seat = 0;
            worker.RepairId = spare.Id;
            Check(Detail() == $"Broken · {changed.RepairCost} alloy to fix", "unrelated repair claimed this Guard");
            worker.Duty = Duty.Off;
            worker.State = Work.Idle;
            worker.Kind = Hull.Workshop;
            worker.RepairId = guard.Id;
            worker.Detail = new FieldDetail { Mode = FieldOp.Service, Target = guard.Id };
            Check(Detail() == "Broken · Repair assigned" && Fee() == "Repair assigned" &&
                !Preview(spare).Allowed && Preview(spare).Hint.Contains("Workshop"),
                "workshop service omitted or offered a duplicate repair");
            report.Stock = 0;
            Check(Preview(spare).Hint.Contains("Workshop"), "a posted service request became a new bill");
            report.Stock = changed.RepairCost;
            worker.Kind = Hull.Cradle;
            worker.RepairId = -1;
            worker.Detail = new FieldDetail { Mode = FieldOp.Recover, Target = guard.Id };
            Check(Detail() == "Broken · Repair assigned" && Fee() == "Repair assigned",
                "Cradle recovery omitted");
            worker.Detail = default;
            Check(Fee() == $"Repair · {changed.RepairCost} alloy per brace" && Preview(spare).Allowed,
                "ended recovery still owns the job");
            report.EffectsThrough = hit.Serial;
            Check(Detail() == "Failed" && Detail(true) == "Port brace failed", "seek retained a private quote");
            report.EffectsThrough = 0;
            report.SwitchPairedViewer(1);
            Check(Detail() == "Failed" && Detail(true) == "Port brace failed", "other seat retained a private quote");
        }

        // Ordered, staged Braced receipts through the real listener and
        // front reader. Full HP alone proves neither failure nor recovery.
        private static void BraceFailures()
        {
            Contact Guard(GuardBrace failed, int damage = 0)
            {
                var body = Body(19);
                body.Maximum = body.Health + damage;
                body.Detail = new FieldDetail { Deployed = true, DamagedBraces = failed };
                return body;
            }
            DuelView Report(int tick, long serial, BattleEvent[] events, params Contact[] actors)
            {
                var view = Frame(tick, serial, events, actors);
                view.GuardSpeedMmPerSecond = Duel.GuardProjectileSpeed.Initial;
                return view;
            }
            BattleEvent Strike(int serial, int tick, GuardBrace side)
            {
                var hit = Hit(serial, 19, North, tick);
                hit.Phase = RidgeEventPhase.Impact;
                hit.Damage = 0;
                hit.Brace = side;
                hit.Outcome = side == GuardBrace.None ? RidgeImpactOutcome.ZeroHull : RidgeImpactOutcome.BraceHit;
                return hit;
            }
            var broken = Guard(GuardBrace.Port);
            var port = Strike(1, Tick, GuardBrace.Port);
            var reader = new Reader();
            var first = Report(Tick, 1, new[] { port }, broken);
            var alarm = reader.Show(first);
            Check(alarm.TryTop(out var fault) && fault.Impact.Brace == GuardBrace.Port &&
                !fault.Impact.Harmless && fault.Urgency == IncidentUrgency.High &&
                fault.Damage == 0 && fault.Losses == 0 && fault.Hits == 1 &&
                DuelDesk.IncidentText(fault, first.Own, first) ==
                    ("Guard #19 · Port brace", $"Broken · {first.Config.RepairCost} alloy to fix, 0 in stock") &&
                DuelDesk.IncidentText(fault, first.Own).Detail == "Failed" &&
                DuelDesk.AttackWindow.TakeHighest(alarm) == IncidentUrgency.High && !alarm.TakeAlert(out _) &&
                alarm.Acknowledge(1, 1), "intact hull silenced a real support failure");
            BraceFunding(fault, port, broken);
            var stopped = Strike(2, Tick + 1, GuardBrace.None);
            var follow = reader.Show(Report(Tick + 1, 2, new[] { stopped }, broken));
            Check(follow.TryGet(1, out var kept) && kept.Hits == 2 && kept.Acknowledged &&
                kept.Impact.Serial == 1 && !follow.TakeAlert(out _), "stopped round displaced the brace");
            int end = Tick + BattleEvent.PresentationTicks;
            var tail = reader.Show(Report(end + 1, 2, Array.Empty<BattleEvent>(), broken));
            Check(tail.TryGet(1, out var quiet) && quiet.Hits == 1 && quiet.Impact.Harmless &&
                quiet.Urgency == IncidentUrgency.Information && quiet.AlertSerial == 2 && !tail.TakeAlert(out _),
                "harmless tail kept the failure active");
            var renewed = reader.Show(Report(end + 1, 3, new[] { Strike(3, end + 1, GuardBrace.Starboard) },
                Guard(GuardBrace.Both)));
            Check(renewed.TryTop(out var second) && second.Key == 1 && second.AlertSerial == 3 &&
                second.Impact.Brace == GuardBrace.Starboard && renewed.TakeAlert(out _) &&
                !renewed.Acknowledge(1, 1), "fresh support failure inherited its predecessor's acknowledgement");

            var volley = new Reader();
            var hit = Hit(3, 19, North);
            hit.Outcome = RidgeImpactOutcome.Hull;
            var mixed = Report(Tick, 4, new[] { port, Strike(2, Tick, GuardBrace.Starboard), hit,
                Strike(4, Tick, GuardBrace.None) }, Guard(GuardBrace.Both, 1));
            var front = volley.Show(mixed);
            Check(front.Count == 1 && front.TryTop(out var batch) && batch.Impact.Brace == GuardBrace.Starboard &&
                batch.Damage == 1 && batch.Hits == 4 && batch.Losses == 0 &&
                DuelDesk.IncidentText(batch, mixed.Own, mixed).Detail == "Broken · 4 hits · 1 hull dmg" &&
                DuelDesk.IncidentText(batch, mixed.Own, mixed, true).Detail == "Starboard brace out" &&
                front.TakeAlert(out _) && !front.TakeAlert(out _), "mixed volley invented hull damage or duplicate alerts");
            var lost = Hit(5, 19, North, Tick + 1, true);
            lost.Outcome = RidgeImpactOutcome.Hull;
            Check(front.Acknowledge(1, 1), "failed to acknowledge support loss");
            var casualty = volley.Show(Report(Tick + 1, 5, new[] { lost }));
            Check(casualty.TryTop(out var dead) && dead.AlertSerial == 5 && dead.Impact.Lost &&
                dead.Hits == 5 && dead.Losses == 1 && dead.Damage == 2 && casualty.TakeAlert(out _),
                "component failure swallowed a fresh casualty");
            var service = new BattleEvent { Serial = 2, Tick = Tick + 1, Source = 7, Target = 19,
                Brace = GuardBrace.Port, Outcome = RidgeImpactOutcome.BraceRepair };
            var repaired = Report(Tick + 1, 2, new[] { service }, Guard(GuardBrace.None), Body(7, Hull.Worker));
            var history = new Reader();
            Check(history.Show(first).TakeAlert(out _), "missing prior support loss");
            var restored = history.Show(repaired);
            Check(restored.TryGet(1, out var past) && past.Damage == 0 && past.Hits == 1 && !restored.TakeAlert(out _) &&
                DuelDesk.IncidentText(past, repaired.Own, repaired) == ("Guard #19 · Port brace", "Now intact") &&
                DuelDesk.IncidentText(past, repaired.Own, repaired, true).Detail == "Port brace intact",
                "service became a hit or retained a stale repair instruction");

            string? Selected(DuelView v) => DuelDesk.BraceStatus(v,RidgeSelection.Find(v,19)!);
            var packed = Guard(GuardBrace.Starboard);
            packed.Detail = new FieldDetail { DamagedBraces = GuardBrace.Starboard };
            var cut = Report(Tick + 1, 2, new[] { service }, Guard(GuardBrace.None));
            cut.EffectsThrough = service.Serial;
            var ally = Guard(GuardBrace.None);
            ally.Seat = 1;
            var shared = Report(Tick + 1, 2, new[] { service }, ally);
            Check(Selected(first) == "Port broken · No brace cover" &&
                Selected(repaired) == "Port restored · Deployed" &&
                Selected(Report(Tick + 1, 2, new[] { service }, Guard(GuardBrace.Starboard))) ==
                    "Starboard broken · No brace cover" &&
                Selected(Report(Tick + 1, 2, new[] { service }, packed)) == "Starboard broken · Repair to deploy" &&
                Selected(Report(end + 1, 2, new[] { service }, Guard(GuardBrace.None))) != null &&
                Selected(Report(end + 2, 2, new[] { service }, Guard(GuardBrace.None))) == null &&
                Selected(cut) == null && Selected(shared) == null,
                "wrong deployed or packed instruction, stale restoration or private status");
            foreach (var kind in new[] { Hull.Worker, Hull.Cradle, Hull.Workshop, Hull.Patrol })
            {
                var provider = Body(7, kind);
                Check(RidgeEffects.PaidBrace(repaired, service, provider, Guard(GuardBrace.None)) ==
                        (kind != Hull.Patrol) &&
                    !RidgeEffects.PaidBrace(repaired, service, provider, broken) &&
                    !RidgeEffects.PaidBrace(repaired, service, provider, packed) &&
                    !RidgeEffects.PaidBrace(repaired, service, Body(7, kind, 1), Guard(GuardBrace.None)),
                    "structural service ignored provider, seat, pose or later condition");
            }
            var mixedDamage = Guard(GuardBrace.Port, 1);
            var hullDamage = Guard(GuardBrace.None, 1);
            var mixedWork = Report(Tick, 1, new[] { port }, mixedDamage);
            var hullWork = Report(Tick + 1, 2, new[] { service }, hullDamage);
            Check(!RidgeEffects.HullInterval(mixedWork, mixedDamage) &&
                !RidgeEffects.HullInterval(mixedWork, hullDamage) &&
                !RidgeEffects.HullInterval(hullWork, mixedDamage) &&
                !RidgeEffects.HullInterval(hullWork, Guard(GuardBrace.None)) &&
                RidgeEffects.HullInterval(hullWork, Guard(GuardBrace.None, 1)),
                "hull weld replaced support work, crossed a refit or missed a real hull interval");
            var wrongTarget = service;
            wrongTarget.Target = 21;
            Check(Selected(Report(Tick + 1, 2, new[] { wrongTarget }, Guard(GuardBrace.None))) == null,
                "another guard's refit claimed");

            var invalid = Strike(1, Tick, GuardBrace.Both);
            var disguised = port;
            disguised.Outcome = RidgeImpactOutcome.ZeroHull;
            var incomplete = port;
            incomplete.Brace = GuardBrace.None;
            foreach (var rejected in new[] { Report(Tick, 1, new[] { incomplete }, broken), Report(Tick, 1, new[] { invalid }, broken),
                Report(Tick, 1, new[] { disguised }, broken), Report(Tick, 1, new[] { port }, Body(19, Hull.Worker)),
                Report(Tick, 1, new[] { port }, Body(19, seat: 1)) })
                Check(new Reader().Show(rejected).Count == 0, "wrong side, payload, role or audience gained a brace");
        }

        // Staged Transit impacts. One casualty is acknowledged, then
        // ordinary strikes keep that same front alive across its expiry.
        // Exercise both a falling priority and continuing industrial danger.
        private static void TransitRecovery()
        {
            const int age = BattleEvent.PresentationTicks;
            DuelView Report(int tick, long serial, bool loss, int target, params Contact[] bodies)
            {
                var hit = Hit(serial, target, North, tick, loss);
                hit.Phase = RidgeEventPhase.Impact;
                hit.Outcome = RidgeImpactOutcome.Hull;
                var view = Frame(tick, serial, target == 0 ? Array.Empty<BattleEvent>() : new[] { hit }, bodies);
                view.GuardSpeedMmPerSecond = Duel.GuardProjectileSpeed.Initial;
                return view;
            }
            foreach (var role in new[] { Hull.Patrol, Hull.Worker })
            {
                var reader = new Reader();
                var survivor = Body(2, role);
                reader.Show(Report(Tick - 1, 0, false, 0, Body(1), survivor));
                var first = reader.Show(Report(Tick, 1, true, 1, survivor));
                Check(DuelDesk.AttackWindow.TakeHighest(first) == IncidentUrgency.High &&
                    first.Acknowledge(1, 1), "first Transit loss or acknowledgement");
                var repeat = reader.Show(Report(Tick + age / 2, 2, false, 2, survivor));
                Check(!repeat.TakeAlert(out _), "routine damage repeated an acknowledged loss");
                var edge = reader.Show(Report(Tick + age, 3, false, 2, survivor));
                Check(edge.TryGet(1, out var prior) && prior.Impact.Lost && prior.Acknowledged &&
                    !edge.TakeAlert(out _), "casualty retired at the inclusive boundary");
                var same = reader.Show(Report(Tick + age + 1, 3, false, 0, survivor));
                var expected = role == Hull.Worker ? IncidentUrgency.High : IncidentUrgency.Moderate;
                Check(same.TryGet(1, out var now) && now.Impact.Id == 2 && now.Urgency == expected &&
                    now.Acknowledged && !same.TakeAlert(out _), "expired loss pinned priority on " + role);
                var loss = reader.Show(Report(Tick + age + 2, 4, true, 2));
                Check(loss.TryTop(out var renewed) && renewed.Key == 1 && renewed.AlertSerial == 4 &&
                    renewed.Impact.Id == 2 && renewed.Impact.Lost && renewed.Losses == 2 &&
                    DuelDesk.AttackWindow.TakeHighest(loss) == IncidentUrgency.High && !loss.TakeAlert(out _) &&
                    !loss.Acknowledge(1, 1) && loss.Acknowledge(1, 4), "new Transit loss suppressed on " + role);
            }

            var sector = new Reader();
            var hq = Body(1, Hull.Base);
            var worker = Body(2, Hull.Worker);
            var guard = Body(3);
            var alarm = sector.Show(Report(Tick, 1, false, 1, hq));
            Check(alarm.Acknowledge(1, 1), "missing HQ notice");
            sector.Show(Report(Tick + age / 2, 2, false, 2, hq, worker));
            sector.Show(Report(Tick + age, 3, false, 3, hq, worker, guard));
            var active = sector.Show(Report(Tick + age + 1, 3, false, 0, hq, worker, guard));
            Check(active.TryGet(1, out var high) && high.Urgency == IncidentUrgency.High &&
                high.Impact.Id == 2 && !active.TakeAlert(out _), "lost a current high-priority witness");
            var fresh = sector.Show(Report(Tick + age + 2, 4, false, 1, hq, worker, guard));
            Check(fresh.TryTop(out var critical) && critical.AlertSerial == 4 &&
                DuelDesk.AttackWindow.TakeHighest(fresh) == IncidentUrgency.Critical && !fresh.TakeAlert(out _),
                "renewed HQ strike stayed acknowledged");
        }

        private static void Locality()
        {
            const int anchor = -1, reach = RidgeIncidents.Radius, age = BattleEvent.PresentationTicks;
            var reader = new Reader();
            var active = reader.Show(Frame(Tick, 4, new[] {
                Hit(1, 1, North, x: anchor), Hit(2, 2, North, x: anchor + reach),
                Hit(3, 3, North, x: anchor + 2 * reach), Hit(4, 2, North, x: anchor + reach)
            }, Body(1), Body(2), Body(3)));
            Check(active.Count == 2 && active.TryGet(1, out var near) && near.Hits == 3 &&
                active.TryGet(3, out var far) && far.Hits == 1 && active.Acknowledge(1, 1),
                "signed edge, nearest anchor tie or chained merge");
            int last = Tick + age;
            var late = reader.Show(Frame(last + 1, 5, new[] { Hit(5, 1, North, last, x: anchor) }, Body(1)));
            Check(late.Count == 1 && late.TryGet(1, out var same) && same.Hits == 4 && same.Acknowledged &&
                !late.TakeAlert(out _), "delivery time split a continuous front or retained an expired alarm");
            var fresh = reader.Show(Frame(last + age + 1, 6,
                new[] { Hit(6, 1, North, last + age + 1, x: anchor) }, Body(1)));
            Check(fresh.Count == 1 && fresh.TakeAlert(out var resumed) && resumed.Key == 6 &&
                resumed.Hits == 1 && !resumed.Acknowledged, "quiet front failed to rearm");
        }

        private static void Privacy()
        {
            var reader = new Reader();
            var hidden = Body(2);
            hidden.SeenAfter = 2;
            var omitted = Frame(Tick, 3, new[] { Hit(1, 1, North), Hit(2, 2, South), Hit(3, 3, North, loss: true) },
                Body(1, seat: 1), hidden);
            Check(reader.Show(omitted).Count == 0, "enemy, revoked sighting or anonymous loss disclosed");
            var live = reader.Show(Frame(Tick, 4, new[] { Hit(4, 4, South) }, Body(4)));
            Check(live.Count == 1 && live.TryGet(4, out _), "hidden source suppressed own damage");
            var fence = Frame(Tick, 4, Array.Empty<BattleEvent>());
            fence.EffectsThrough = 4;
            ulong initial = live.Cut;
            var empty = reader.Show(fence);
            Check(empty.Count == 0 && empty.Cut != 0 && empty.Cut != initial && live.Cut == 0 &&
                !live.TakeAlert(out _), "retirement left a pending warning");
            ulong retired = empty.Cut;
            var incoming = Frame(Tick, 5, new[] { Hit(5, 1, North) }, Body(1, seat: 1));
            incoming.SwitchPairedViewer(1);
            var switched = reader.Show(incoming);
            Check(switched.Count == 0 && switched.Cut != retired && switched.Cut != 0 && empty.Cut == 0,
                "seat cut issued pre-existing warnings");
            Check(reader.Show(omitted).Count == 0, "rewind replayed foreign events");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Verify()
        {
            Check(DuelDesk.IncomingEffect(0,false) == "No hull damage" &&
                DuelDesk.IncomingEffect(0,true) == "0 damage", "bearing invented a hull hit");
            Check(DuelDesk.IncomingEffect(1,false) == "1% damage" &&
                DuelDesk.IncomingEffect(1,true) == "1%", "bearing confused a multiplier and a hit");
            var owner=new GameObject("Paused plan control");
            owner.SetActive(false);
            try
            {
                var paused=new DuelView { Tick=1, Map=Arena.Ridge, Layout=RidgeMap.Reference,
                    Solo=true, Paused=true, Winner=-1, Seat=0 }.PairedView();
                owner.AddComponent<DuelDesk>().CheckPlanInput(paused,Check);
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
            Fronts();
            WideAlerts();
            LossVolley();
            ZeroHull();
            BraceFailures();
            TransitRecovery();
            RepairFeedback();
            VerifyCargo();
            var reader=new Reader();
            var active=reader.Show(Frame(Tick,3,new[] {Hit(1,1,North),Hit(2,2,South),
                Hit(3,3,North,x:RidgeLayout.OriginX+3*RidgeIncidents.Radius)},
                Body(1),Body(2),Body(3,Hull.Worker)));
            long current=0;
            foreach(int expect in new[]{3,1,2,3})
            {
                Check(DuelDesk.IncidentPair(active,current,out var shown,out var next) &&
                    shown.Key==expect && next.Key==expect%3+1,
                    "next and displayed incident diverged on the third front");
                current=next.Key;
            }
            Check(DuelDesk.IncidentPair(active,current,out var chosen,out _) &&
                  active.Acknowledge(chosen.Key,chosen.AlertSerial) && chosen.Key==1 &&
                  DuelDesk.IncidentPair(active,0,out var urgent,out _) && urgent.Key==3 && !urgent.Acknowledged,
                  "acknowledging a cycled warning silenced another front");
            var expired=reader.Show(Frame(Tick+BattleEvent.PresentationTicks+1,3,Array.Empty<BattleEvent>()));
            Check(!DuelDesk.IncidentPair(expired,current,out _,out _) &&
                !DuelDesk.IncidentPair(active,0,out _,out _),"removed incident returned after expiry");
            Locality();
            Privacy();
            Debug.Log("RIDGE_INCIDENTS_PASS fronts,loss,escalation,acknowledgement,cycle,expiry,late,cut,privacy");
        }
    }
}
