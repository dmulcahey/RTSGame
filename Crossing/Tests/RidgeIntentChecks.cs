#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;
using static Crossing.OrderFlags;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal (bool Linear,bool Indexed,bool Physical) IntentPickupBody(int moverId,(int X,int Y) point)
        {
            var mover=Find(moverId) ?? throw new InvalidOperationException("Missing pickup observer");
            var grid=candidates??=new CandidateGrid();
            grid.BuildSensors(this,null);
            return (PickupOccupied(mover,point,null),PickupOccupied(mover,point,grid),Conflict(mover,point.X,point.Y,false)!=null);
        }

        // Deliberate staging. Compare the live rank stream to actor fields
        // after each ownership, queue and layout change, including the tail.
        internal void CheckIntentRanks()
        {
            var hot=units.Hot;
            void Check(bool ok,string why)
            {
                if(!ok) throw new InvalidOperationException("Intent ranks: "+why);
            }
            void Verify()
            {
                var cursor=units.GetEnumerator();
                foreach(var actor in units)
                {
                    if(!RidgeStats.Mobile(actor.Kind)) continue;
                    if(actor.RouteHeld ? actor.State!=Work.Blocked :
                        actor.State!=Work.Idle || actor.Flags==OrderFlags.None && !(actor.Orders?.Count>0))
                        continue;
                    Check(cursor.MoveNextIntent() && cursor.Current==actor,"missed or reordered actor");
                }
                Check(!cursor.MoveNextIntent(),"stale actor");
            }
            var workers=units.Where(u=>u.Kind==Hull.Worker).ToArray();
            int last=units.Count-1;
            var tail=workers[^1];
            const int width=sizeof(uint)*8;
            Check(tail==units[last] && last>width && units.Count%width!=0 &&
                hot.IntentRanks.Length==last/width+1,"partial last page required");
            Verify();
            tail.Flags=Direct;
            Check(hot.NextIntent(0)==last && hot.NextIntent(last+1)==units.Count,"last active rank");
            try { _=hot.IntentRanks[hot.IntentRanks.Length]; throw new Exception("Spare intent rank visible."); }
            catch(IndexOutOfRangeException) { }
            hot.Reserve(2*units.Count+1);
            Verify();
            tail.State=Work.Build;
            Verify();
            tail.RouteHeld=true;
            Verify();
            tail.State=Work.Blocked;
            Verify();
            tail.RouteHeld=false;
            Verify();
            tail.State=Work.Idle;
            Verify();
            tail.Flags=OrderFlags.None;
            var queue=tail.Orders=new Unit.PendingOrders(tail);
            var queued=new Directive(Maneuver.Attack,tail.Id,int.MaxValue,flags:Append);
            Verify();
            queue.Enqueue(queued);
            Verify();
            queue.Dequeue();
            Verify();
            queue.Enqueue(queued);
            queue.Clear();
            Verify();
            tail.Orders=null;
            queue.Enqueue(queued);
            Verify();
            tail.Orders=queue;
            Verify();
            queue.Clear();
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
            long Rows(bool scan)
            {
                CountDueWork(scan);
                using var counts=new OrderReads(this);
                AdvanceIntents();
                return counts.Rows;
            }
            foreach(bool scan in new[]{true,false})
            {
                long empty=Rows(scan);
                workers[0].Flags=tail.Flags=Direct;
                long sparse=Rows(scan);
                Check(workers[0].Flags==OrderFlags.None && tail.Flags==OrderFlags.None,"flags not cleared");
                foreach(var actor in workers) actor.Flags=Direct;
                long dense=Rows(scan);
                Check(empty==(scan ? units.Count : 0) && sparse==(scan ? units.Count : 2) &&
                    dense==(scan ? units.Count : workers.Length),"inactive or duplicated pass");
                Console.WriteLine($"INTENT scan={scan} roster={units.Count} empty={empty} sparse={sparse} dense={dense}");
            }
#endif
            // A rejected ID leg publishes a result synchronously. During
            // that callback wake an earlier rank and a later rank within
            // this word, and cancel an already pending later actor.
            void Queue(Unit u) => (u.Orders??=new Unit.PendingOrders(u)).Enqueue(
                new Directive(Maneuver.Attack,u.Id,int.MaxValue,flags:Append));
            foreach(bool scan in new[]{true,false})
            {
                CountDueWork(scan);
                var events=new System.Collections.Generic.List<int>();
                void Changed(RidgeOrderResult result)
                {
                    if(result.Reason!=RidgeReason.QueueEnded) return;
                    events.Add(result.Unit);
                    if(result.Unit!=workers[1].Id) return;
                    Queue(workers[0]);
                    Queue(workers[2]);
                    workers[3].Orders=null;
                }
                Queue(workers[1]);
                Queue(workers[3]);
                Queue(tail);
                OrderChanged+=Changed;
                try
                {
                    AdvanceIntents();
                    Check(events.SequenceEqual(new[]{workers[1].Id,workers[2].Id,tail.Id}),"same-tick queue order");
                    AdvanceIntents();
                    Check(events.Count==4 && events[3]==workers[0].Id,"earlier rank was lost or revisited");
                }
                finally { OrderChanged-=Changed; }
                Verify();
            }
            foreach(var u in workers.Where((u,i)=>i%3==0)) u.Flags=Direct;
            tail.Flags=Direct;
            var old=workers[1].Key;
            units.Remove(workers[1]);
            Verify();
            Queue(workers[1]);
            units.Add(workers[1]);
            Check(hot.Resolve(old)==null,"rebound old generation");
            Verify();
            units.RemoveAll(u=>u.Id%5==0);
            Verify();
            foreach(var u in units.Where(u=>u.Id%4==0)) u.Health=0;
            units.RetireDead();
            Verify();
            units.Clear();
            Verify();
        }

        // Deliberate invalid queue head. Keep the refusal write a no-op to
        // count only changes to the owner and its intent membership. Exercise
        // the last slot with and without a retained tail or an active policy.
        internal void CheckIntentHandoff()
        {
            var hot=units.Hot;
            int rank=units.Count-1;
            var actor=units[rank];
            int foreign=units[rank-1].Id;
            foreach(bool scan in new[]{true,false})
            foreach(bool preserve in new[]{true,false})
            foreach(bool keep in new[]{true,false})
            {
                CountDueWork(scan);
                actor.Standby=Standby.NoWork;
                actor.FieldMode=preserve ? FieldOp.Transfer : FieldOp.None;
                actor.Flags=Direct;
                var queue=actor.Orders=new Unit.PendingOrders(actor);
                queue.Enqueue(new Directive(Maneuver.March,foreign,actor.MapX,actor.MapY,flags:Direct|Append));
                var next=new Directive(Maneuver.March,actor.Id,actor.MapX,actor.MapY,flags:Direct|Append);
                if(keep) queue.Enqueue(next);
                var token=queue.Mark();
                hot.ClearReportDirty();
                int word=actor.Row>>5;
                uint bit=1u<<(actor.Row&31);
                if(((hot.ReportDirty[word]|hot.OwnerWrites[word])&bit)!=0)
                    throw new InvalidOperationException("Stale owner bit before queue handoff");
                ulong before=hot.ReportVersion;
                AdvanceIntents();
                ulong writes=hot.ReportVersion-before;
                if(actor.Orders!=null || actor.Standby!=Standby.NoWork || actor.State!=Work.Idle ||
                    actor.Flags!=(preserve ? Direct : OrderFlags.None) ||
                    hot.NextIntent(rank)!=(preserve ? rank : units.Count) ||
                    (keep ? queue.Count!=1 || !queue.Peek().Equals(next) || queue.Version!=token :
                        queue.Count!=0 || queue.Version!=null))
                    throw new InvalidOperationException("Invalid queue head leaked a leg, policy or stale rank");
                // The reference dirties on dequeue, detach and any flag
                // change. A merged handoff must still publish exactly once.
                if((hot.ReportDirty[word]&hot.OwnerWrites[word]&bit)==0)
                    throw new InvalidOperationException("Lost owner bit at queue handoff");
                if(writes!=(scan ? preserve ? 2UL : 3UL : 1UL))
                    throw new InvalidOperationException($"Queue handoff published {writes} times");
                queue.Clear();
                if(hot.ReportVersion-before!=writes)
                    throw new InvalidOperationException("Detached queue still writes its owner");
            }

            // A lost ID target has no hold. A matching policy on an ID
            // order must be gone before the synchronous failure notice.
            actor.FieldMode=FieldOp.None;
            foreach(bool scan in new[]{true,false})
            {
                CountDueWork(scan);
                actor.Flags=Direct;
                var pending=actor.Orders=new Unit.PendingOrders(actor);
                pending.Enqueue(new Directive(Maneuver.Attack,actor.Id,int.MaxValue,flags:Direct|Append));
                pending.Enqueue(new Directive(Maneuver.March,actor.Id,actor.MapX,actor.MapY,flags:Direct|Append));
                int failures=0;
                void Fail(RidgeOrderResult result)
                {
                    if(result.Unit!=actor.Id || result.Reason!=RidgeReason.QueueEnded) return;
                    if(actor.Flags!=OrderFlags.None || actor.Orders!=null || hot.NextIntent(rank)!=units.Count)
                        throw new InvalidOperationException("Refused ID retained a policy or pending rank");
                    failures++;
                }
                OrderChanged+=Fail;
                try { AdvanceIntents(); }
                finally { OrderChanged-=Fail; }
                if(failures!=1 || actor.RouteHeld || actor.State!=Work.Idle || pending.Count!=1)
                    throw new InvalidOperationException("Lost ID attempted the return leg or a held point");
            }
        }

        // Deliberate invalid controls. A command can call observers inside
        // routing, so neither its ID nor a retained object proves membership.
        internal void CheckOrderActor(int travel)
        {
            void Check(bool ok,string why)
            {
                if(!ok) throw new InvalidOperationException("Order actor: "+why);
            }
            var tail=units[units.Count-1];
            var other=units[units.Count-2];
            Directive March(Unit u) => new Directive(Maneuver.March,u.Id,
                u.MapX+(u.Seat==0?-travel:travel),u.MapY,flags:Direct|Exact);
            var march=March(tail);
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
            // Force ID resolution through the ordered roster to count the
            // work removed, separately from the existing active-rank pass.
            UseActorScan();
            ulong directWrites=0;
            foreach(bool samePolicy in new[]{false,true})
            foreach(bool scan in new[]{true,false})
            {
                CountDueWork(scan);
                tail.SetPath(null);
                tail.TargetX=tail.MapX;
                tail.TargetY=tail.MapY;
                tail.State=Work.Idle;
                tail.Flags=samePolicy ? Direct|Exact : Direct;
                var pending=tail.Orders=new Unit.PendingOrders(tail);
                var first=new Directive(Maneuver.March,tail.Id,march.X,march.Y,flags:Direct|Exact|Append);
                var next=new Directive(Maneuver.March,tail.Id,tail.MapX,tail.MapY,flags:Direct|Append);
                pending.Enqueue(first);
                pending.Enqueue(next);
                var version=pending.Mark();
                using var reads=new OrderReads(this);
                ulong start=units.Hot.ReportVersion,atRoute=0;
                void ObserveLeg(int id,RidgeRouteSignal signal)
                {
                    if(id!=tail.Id) return;
                    Check(units.Hot.NextIntent(units.Count-1)==units.Count-1 &&
                        tail.Orders==null && tail.Flags==(Direct|Exact) && pending.Version==version &&
                        pending.Count==1 && pending.Peek().Equals(next),"route observed a partial handoff");
                    atRoute=units.Hot.ReportVersion-start;
                }
                RouteObserved+=ObserveLeg;
                try { AdvanceIntents(); }
                finally { RouteObserved-=ObserveLeg; }
                if(scan) directWrites=atRoute;
                // The direct path clears flags, dequeues and detaches
                // separately, then reapplies the leg policy for routing.
                Check(atRoute>0 && (scan || directWrites==atRoute+(samePolicy ? 3UL : 2UL)),
                    "extra or missing writes before routing");
                Check(tail.State==Work.Move && tail.TargetX==march.X && tail.Flags==(Direct|Exact) &&
                    tail.Orders==pending && pending.Count==1 && pending.Peek().Equals(next) &&
                    pending.Version==version,"lost or reordered the next leg");
                Console.WriteLine($"ORDER_ACTOR scan={scan} roster={units.Count} rows={reads.Rows} samePolicy={samePolicy} beforeRoute={atRoute}");
                Check(scan ? reads.Rows>units.Count : reads.Rows==1,"repeated or skipped actor scan");
                tail.Orders=null;
            }
#endif
            var old=tail.Key;
            var decision=new OrderDecision { Subject=old };
            Check(OrderActor(other.Id,ref decision)==other,"wrong ID");
            var foreign=new ActorRoster(SeatCount);
            decision.Subject=new ActorKey(foreign.Hot,old.Slot,old.Generation);
            Check(OrderActor(tail.Id,ref decision)==tail && decision.Subject.Owner==units.Hot,"foreign world");
            foreign.Hot.Close();
            int hp=tail.Health;
            tail.Health=0;
            Check(!Execute(tail,march),"accepted dead actor");
            tail.Health=hp;
            tail.BuildTicks=1;
            Check(!Execute(tail,march),"accepted unfinished actor");
            tail.BuildTicks=0;
            units.Remove(units.First(u=>u.Kind==Hull.Worker));
            Check(OrderActor(tail.Id,ref decision)==tail,"compacted actor");
            // Interleave a second command and rebind the same object while
            // its original command is still on the stack.
            bool observed=false;
            void Observe(int id,RidgeRouteSignal signal)
            {
                if(id!=tail.Id || observed) return;
                observed=true;
                Check(Execute(other,March(other)),"nested march");
                units.Remove(tail);
                Check(units.Hot.Resolve(old)==null,"removed generation");
                units.Add(tail);
            }
            RouteObserved+=Observe;
            try { Check(Execute(tail.Seat,march,ref decision),"outer march"); }
            finally { RouteObserved-=Observe; }
            Check(observed && decision.Subject.Generation!=old.Generation &&
                units.Hot.Resolve(decision.Subject)==tail && units.Hot.Resolve(old)==null &&
                other.State==Work.Move && tail.State==Work.Move,"nested or rebound command");
            var detached=decision.Subject;
            units.Remove(tail);
            Check(OrderActor(tail.Id,ref decision)==null,"detached actor");
            int enemy=1-tail.Seat;
            var replacement=new Unit(tail.Id,enemy,Hull.Worker,tail.MapX,tail.MapY,sides[enemy]);
            units.Add(replacement);
            decision=new OrderDecision { Subject=detached };
            Check(!Execute(tail.Seat,march,ref decision) && units.Hot.Resolve(decision.Subject)==replacement &&
                replacement.State==Work.Idle,"stale entitlement to a reused slot");
        }

        [ThreadStatic] private static int cleanWorkerReleases;

        // Deliberately stage one stale field at a time at the last rank.
        // Check the live release against the original unconditional writer,
        // including fields that never touch the publication version.
        internal void CheckTaskRelease(int travel)
        {
            var actor=units[units.Count-1];
            int seat=actor.Seat;
            void Check(bool ok,string field)
            {
                if(!ok) throw new InvalidOperationException("Task release: "+field);
            }
            Check(actor.Kind==Hull.Worker,"worker required");
            var marks=new (string Name,Action<Unit> Change)[]
            {
                ("state",u=>u.State=Work.Move), ("hold",u=>u.RouteHeld=true),
                ("return",u=>u.Returning=true), ("capture",u=>u.Capturing=true),
                ("aim",u=>u.AimWorks=true), ("signal",u=>u.SetJamming(units,true)),
                ("drop",u=>u.DropOnly=true), ("kind",u=>u.PlannedKind=Hull.Worker),
                ("site terms",u=>u.SiteTerms=Config), ("repair terms",u=>u.RepairTerms=Config),
                ("escrow",u=>u.Escrow=Config.Load(false)), ("rare",u=>u.RareEscrow=Config.Load(true)),
                ("heading",u=>u.PlannedHeading=1), ("planned x",u=>u.PlannedX=1),
                ("planned y",u=>u.PlannedY=1), ("delivery x",u=>u.DeliveryX=1),
                ("delivery y",u=>u.DeliveryY=1), ("wreck",u=>u.WreckId=1),
                ("resupply",u=>u.ResupplyId=1), ("construction",u=>u.ConstructionTicks=1),
                ("pad",u=>u.Pad=0), ("foundation",u=>u.Foundation=0),
                ("site",u=>u.AimSite=0), ("repair",u=>u.RepairId=0),
                ("node",u=>u.NodeId=0), ("lane",u=>u.Slot=0), ("receiver",u=>u.Receiver=0),
                ("attack",u=>u.AttackId=0), ("work",u=>u.WorkTicks=1),
                ("quote",u=>u.GatherLoad=1), ("service",u=>u.ServiceAt=1)
            };
            var hot=units.Hot;
            CountDueWork(true);
            ReleaseTask(actor);
            actor.Cargo=Config.Load(false);
            foreach(var item in marks)
            {
                ulong expected=0;
                foreach(bool scan in new[]{true,false})
                {
                    CountDueWork(scan);
                    item.Change(actor);
                    int alloy=stock[seat]+actor.Escrow,ore=rare[seat]+actor.RareEscrow;
                    int hits=cleanWorkerReleases;
                    ulong version=hot.ReportVersion;
                    ReleaseTask(actor);
                    ulong writes=hot.ReportVersion-version;
                    if(scan) expected=writes;
                    Check(hits==cleanWorkerReleases && writes==expected &&
                        stock[seat]==alloy && rare[seat]==ore && actor.Cargo==Config.Load(false),item.Name);
                    // The ordinary writer must leave an eligible clean actor.
                    // A forgotten reset makes the next release miss this check.
                    CountDueWork(false);
                    ReleaseTask(actor);
                    Check(cleanWorkerReleases==hits+1 && hot.ReportVersion==version+writes &&
                        stock[seat]==alloy && rare[seat]==ore,"repeat "+item.Name);
                }
            }

            // External ownership and linked work must still cancel even
            // when all scalar task fields are at their defaults.
            works[seat].Builder=actor.Id;
            actor.FieldMode=FieldOp.Service;
            actor.Span=0;
            actor.SpanEnd=0;
            int clean=cleanWorkerReleases;
            ReleaseTask(actor);
            Check(cleanWorkerReleases==clean+1 && actor.Span==-1 && actor.SpanEnd==-1 &&
                actor.FieldMode==FieldOp.None && works[seat].Builder==0,"external owner");

            // The route callback runs after eligibility and before release.
            // Install a fresh claim and credit inside the callback.
            var pending=actor.Orders=new Unit.PendingOrders(actor);
            pending.Enqueue(new Directive(Maneuver.March,actor.Id,
                actor.MapX+(seat==0?-travel:travel),actor.MapY,flags:Direct|Append));
            int before=stock[seat],observed=0;
            void Observe(int id,RidgeRouteSignal signal)
            {
                if(id!=actor.Id) return;
                observed++;
                actor.Escrow=Config.Load(false);
                actor.Receiver=actor.Id;
            }
            RouteObserved+=Observe;
            try { AdvanceIntents(); }
            finally { RouteObserved-=Observe; }
            Check(observed==1 && cleanWorkerReleases==clean+1 && actor.Escrow==0 &&
                stock[seat]==before+Config.Load(false) && actor.Receiver==-1 &&
                actor.State==Work.Move && actor.Orders==null && pending.Count==0,"observer");
            Console.WriteLine($"TASK_RELEASE single={marks.Length} clean={marks.Length*2+1} observer={observed}");
        }

        internal void RestoreIntentPassage()
        {
            using var edit = new Scenario.Edit(this);
            ChangeSpan(0, true);
            ObservePassages();
        }
    }

    public static partial class DuelChecks
    {
        internal static void IntentChecks()
        {
            OpeningIntent();
            Scenario.Isolated(() =>
            {
                var game=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(game);
                game.StageActiveRoster();
                game.CheckIntentRanks();
                var commands=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(commands);
                int travel=commands.StageActiveRoster();
                commands.CheckIntentHandoff();
                commands.CheckOrderActor(travel);
                var release=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(release);
                release.CheckTaskRelease(release.StageActiveRoster());
            });
            QueuedIntent();
            MovementIntent();
            WorkIntent();
            VisibilityIntent();
            NorthernIntent();
            RallyIntent();
            SpanIntent();
            InterruptedRally();
            InterruptedMarch();
        }

        private static Duel IntentRiver() => new Duel(Arena.Ridge, Side.Custodians, Side.FarShore,
            RiverSettings(false), survey:RidgeMap.Generate(68231, false));

        internal static void InterruptedRally()
        {
            var d = IntentRiver();
            using var capture = Scenario.Record(d, seed:68231);
            CapacityStart(d);
            var before = d.View(0);
            int home = Own(d, 0, Hull.Base).Id;
            int x = OriginX + 18000, y = before.Layout.MainY;
            Require(d.Apply(0, new Directive(Maneuver.Rally, home, x, y, flags:Direct | Exact)), "Cross-bank rally");
            Order(d, 0, Maneuver.Train, home, (int)Hull.Worker);
            int paid = d.View(0).Stock;
            d.CutPublicSpans();
            Until(d, Rate * 30, () => Actor(d, 0, home).Queued == 0, "Clear local exit was blocked by the cut");
            var created = d.View(0).Units.Single(u => u.Seat == 0 && u.Kind == Hull.Worker &&
                !before.Units.Any(old => old.Id == u.Id));
            Require(created.RouteHeld && created.Standby == Standby.NoLane && created.TargetX == x &&
                created.TargetY == y && created.Flags == (Direct | Exact) && d.View(0).Layout.OpenMask.IsEmpty,
                $"Lost rally while isolated, target ({created.TargetX},{created.TargetY}), {created.State}, {created.Flags}");
            Order(d, 0, Maneuver.Stop, home);
            Advance(d, Rate);
            Require(At(Actor(d, 0, created.Id), (created.X, created.Y)), "Rally silently substituted a muster");
            d.RestoreIntentPassage();
            Advance(d, 3 * Rate);
            var moving = Actor(d, 0, created.Id);
            Require(!moving.RouteHeld && moving.State == Work.Move && moving.TargetX == x && moving.TargetY == y &&
                !At(moving, (created.X, created.Y)) && d.View(0).Stock == paid &&
                d.View(0).Units.Count(c => c.Seat == 0 && c.Kind == Hull.Worker) ==
                before.Units.Count(c => c.Seat == 0 && c.Kind == Hull.Worker) + 1,
                "Restored rally did not resume exactly one paid deployment");
            Console.WriteLine("PASS exact rally retains the original point through isolation and resumes one paid recruit");
        }

        internal static void InterruptedMarch()
        {
            // A non-Direct leg can be held with only a pending queue, or
            // already activated from that queue. The controller must keep
            // both reservations through retry and release them on arrival.
            foreach (var policy in new[] { Direct | Exact, OrderFlags.None })
            foreach (bool between in new[] { false, true }) CheckInterruptedMarch(policy,between);
            Console.WriteLine("PASS held direct and queued marches, restoration, stop, replacement and physical arrival");
        }

        private static void CheckInterruptedMarch(OrderFlags policy,bool between)
        {
            var d = IntentRiver();
            using var capture = Scenario.Record(d, 90, 30, seed:68231);
            CapacityStart(d);
            int id = d.SpanFixture(0, Hull.Worker, 0, -16000, ore:true);
            int x = OriginX + 18000, y = d.View(0).Layout.MainY;
            bool delegated=policy==OrderFlags.None;
            var activePolicy=between && delegated ? Append : policy;
            if (between)
                Require(d.Apply(0, new Directive(Maneuver.March, id, OriginX - 14000, y, flags:policy)),
                    "Short near-bank leg rejected");
            var first = new Directive(Maneuver.March, id, x, y, flags:between ? policy | Append : policy);
            var last = new Directive(Maneuver.March, id, x + 4000, y, flags:policy | Append);
            Require(d.Apply(0, first) && d.Apply(0, last), "Cross-bank queue");
            Advance(d, 2);
            d.CutPublicSpans();
            Advance(d, 3 * Rate);
            var held = Actor(d, 0, id);
            Require(held.RouteHeld && held.Standby == Standby.NoLane && held.TargetX == x && held.TargetY == y &&
                held.Orders.SequenceEqual(new[] { last }) && held.Flags == activePolicy && held.Cargo == 7 &&
                d.View(0).Layout.OpenMask.IsEmpty,
                $"Cut between legs={between}, target ({held.TargetX},{held.TargetY}), {held.State}, {held.Orders.Length} queued");
            if(delegated) d.CheckMarchOffers(0,0,id);
            var own = ShelterPacket(d, 0).Units.Single(c => c.Id == id);
            var other = ShelterPacket(d, 1).Units.Single(c => c.Id == id);
            Require(own.RouteHeld && own.State == Work.Blocked && own.TargetX == x && own.TargetY == y &&
                own.Orders.SequenceEqual(held.Orders) && !other.RouteHeld && other.Flags == OrderFlags.None &&
                other.Orders.Length == 0 && other.TargetX == other.X && other.TargetY == other.Y,
                "Held waypoint or pending route missing from owner packet or disclosed to opponent");

            var history = RecordedMatch.Read(capture.Capture().Encode());
            history.Verify();
            int heldTick=d.Tick;
            var stopped = Scenario.Fork(history, d.Tick);
            var replaced = Scenario.Fork(history, d.Tick);
            Require(stopped.SaveState().SequenceEqual(d.SaveState()), "Held itinerary failed restoration");
            Order(stopped, 0, Maneuver.Stop, id);
            var alternate = new Directive(Maneuver.March, id, held.X - 1200, y, flags:policy);
            Require(replaced.Apply(0, alternate) && !d.Apply(1, alternate) &&
                !d.Apply(0, new Directive(Maneuver.March, id, int.MaxValue, y, flags:policy)),
                "Replacement or authority check failed while held");
            foreach (var branch in new[] { d, stopped, replaced })
            {
                branch.RestoreIntentPassage();
                Advance(branch, Rate * 3);
            }
            Scenario.Isolated(() =>
            {
                var scan=Scenario.Fork(history,heldTick);
                scan.CountDueWork(true);
                scan.RestoreIntentPassage();
                Advance(scan,Rate*3);
                Require(scan.SaveState().SequenceEqual(d.SaveState()), "Restored retry tick diverged from full scan");
            });
            if(delegated) d.CheckMarchOffers(0,0,id);
            var active = Actor(d, 0, id);
            Require(!active.RouteHeld && active.TargetX == x && active.TargetY == y && active.X > held.X &&
                active.Orders.SequenceEqual(new[] { last }) && active.Cargo == 7,
                "Reopened crossing skipped a point, dropped cargo or stranded the queue");
            Require(At(Actor(stopped, 0, id), (held.X, held.Y)) && At(Actor(replaced, 0, id), (alternate.X, alternate.Y)) &&
                new[] { stopped, replaced }.All(branch => Actor(branch, 0, id).Orders.Length == 0 &&
                    !Actor(branch, 0, id).RouteHeld && Actor(branch, 0, id).State == Work.Idle),
                "Reopening resurrected a canceled or replaced route");
            Until(d, Rate * 60, () => Actor(d, 0, id).Orders.Length == 0, "Second point never activated");
            Require(At(Actor(d, 0, id), (x, y)), "Released the second point before physical arrival");
            if(delegated) d.CheckMarchOffers(0,0,id);
            Until(d, Rate * 10, () => At(Actor(d, 0, id), (last.X, last.Y)), "Last waypoint never reached");
            if(delegated) d.CheckMarchOffers(0,id);
        }

        private static Duel IntentMatch(bool fog = false, bool solo = true, RidgeMap? ground = null)
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore,
                RiverSettings(fog), solo:solo, survey:ground);
            Require(game.Apply(0, Ready) && game.Apply(1, Ready) && ReferenceEquals(game.View(0).Layout.Scale,game.Scale),
                "Tactical orders require a scaled Ridge match");
            return game;
        }

        // No actor placement or fixture edits. This case must also be valid
        // through the player archive decoder, which rejects staged games.
        private static void OpeningIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            var actor = Own(d, 0, Hull.Patrol);
            int target = Own(d, 1, Hull.Base).Id;
            int y = d.View(0).Layout.MainY;
            Order(d, 0, Maneuver.Stance, actor.Id, (int)FirePolicy.Hold);
            var first = new Directive(Maneuver.March, actor.Id, OriginX - 6200, y, flags:Direct | Append);
            var second = new Directive(Maneuver.March, actor.Id, OriginX - 3000, y, flags:Direct | Exact | Append);
            var attack = new Directive(Maneuver.Attack, actor.Id, target, flags:Direct | Append);
            Require(d.Apply(0, first) && d.Apply(0, second) && d.Apply(0, attack) &&
                Actor(d, 0, actor.Id).Orders.Length == 2, "Opening itinerary");
            d.Step();
            var saved = RecordedMatch.Decode(capture.Capture().Encode());
            saved.Verify();
            var copy = Scenario.Fork(saved, d.Tick);
            var restored = Actor(copy, 0, actor.Id);
            Require(restored.Orders.SequenceEqual(new[] { second, attack }) && restored.Flags == Direct &&
                restored.TargetX == first.X && copy.SaveState().SequenceEqual(d.SaveState()),
                "Player save lost original actor, point, target or active policy");
            // Same verified player checkpoint, ordered reference versus
            // indexed resume. Compare all authoritative state on each tick.
            Scenario.Isolated(() =>
            {
                var reference=IntentMatch(ground:d.CheckpointTerrain.DepositGround());
                Require(reference.StartDraw==d.StartDraw && reference.CheckpointTerrain.SameDeposits(d.CheckpointTerrain),
                    "Intent reference changed the opening or private deposits");
                reference.CountDueWork(true);
                Order(reference,0,Maneuver.Stance,actor.Id,(int)FirePolicy.Hold);
                Require(reference.Apply(0,first) && reference.Apply(0,second) && reference.Apply(0,attack),
                    "Direct actor lookup rejected opening orders");
                reference.Step();
                Require(reference.SaveState().SequenceEqual(d.SaveState()),"Live opening actor resolution diverged");
                var indexed=Scenario.Fork(saved,d.Tick);
                var scan=Scenario.Fork(saved,d.Tick);
                scan.CountDueWork(true);
                for(int i=0;i<Rate;i++)
                {
                    indexed.Step();
                    scan.Step();
                    Require(indexed.SaveState().SequenceEqual(scan.SaveState()), "Opening intent scan diverged");
                }
                Order(scan,0,Maneuver.Stop,actor.Id);
                Order(indexed,0,Maneuver.Stop,actor.Id);
                Require(indexed.SaveState().SequenceEqual(scan.SaveState()), "Cancellation diverged from scan");
            });
            Order(copy, 0, Maneuver.Stop, actor.Id);
            Require(Actor(copy, 0, actor.Id).Orders.Length == 0 && Actor(d, 0, actor.Id).Orders.Length == 2,
                "Player branch wrote through to the original queue");
            Console.WriteLine("PASS unstaged player save, replay and independent branch");
        }

        private static (int Start,int First,int Second,int Target,int Y) QueuedIntentLane(Duel d)
        {
            const int toFirst = 1700, toSecond = 2400, toTarget = 7900;
            var ground = d.OccupiedFixtureGround;
            bool Sweep(int from, int to, int y) => RidgeConvoy.Clear(ground, Hull.Patrol, from, y, to, y);
            bool Suitable(int first, int y)
            {
                int start = first - toFirst, second = first + toSecond, target = second + toTarget;
                return d.OpenProjectStand(Hull.Patrol, start, y) && d.OpenProjectStand(Hull.Patrol, first, y) &&
                    d.OpenProjectStand(Hull.Patrol, second, y) && d.OpenProjectStand(Hull.Worker, target, y) &&
                    Sweep(start, first, y) && Sweep(first, second, y) && Sweep(second, first, y) &&
                    ground.FireLine(second, y, target, y);
            }
            var (first, y) = OpenStrip(ground, toSecond + toTarget, ground.Scale.Wall(Hull.Patrol),
                across:true, accept:Suitable);
            return (first - toFirst, first, first + toSecond, first + toSecond + toTarget, y);
        }

        // Two paused waypoints and an original enemy ID survive recording
        // and restoration. Forking away a target must never select a decoy.
        private static void QueuedIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d, 7, 3);
            var lane = QueuedIntentLane(d);
            int id = d.StageCrossingActor(0, Hull.Patrol, lane.Start, lane.Y);
            int target = d.StageCrossingActor(1, Hull.Worker, lane.Target, lane.Y);
            d.Step();
            int pausedTick = d.Tick;
            Order(d, 0, Maneuver.Pause, 1);
            var first = new Directive(Maneuver.March, id, lane.First, lane.Y, flags:Direct | Exact);
            var second = new Directive(Maneuver.March, id, lane.Second, lane.Y, flags:Append | Direct);
            var attack = new Directive(Maneuver.Attack, id, target, flags:Append | Direct);
            Require(d.Apply(0, first, out var initial), $"Queued fixture approach {lane} was refused: {initial.Reason}");
            Require(d.Apply(0, second) && d.Apply(0, attack), "Queue submission");
            var waiting = Actor(d, 0, id);
            Require(waiting.Orders.SequenceEqual(new[]{second, attack}) && waiting.Flags == first.Flags &&
                waiting.AttackId < 0 && waiting.TargetX == first.X && At(waiting, (lane.Start, lane.Y)) &&
                Actor(d, 1, id).Orders.Length == 0 && Actor(d, 1, id).Flags == OrderFlags.None,
                "Append changed the active leg or exposed private intent");
            Require(!d.Apply(1, second) && !d.Apply(0, new Directive(Maneuver.Attack, id, id, flags:Append)) &&
                !d.Apply(0, new Directive(Maneuver.March, id, int.MaxValue, lane.Y, flags:Cautious)) &&
                !DirectiveCodec.RidgeFrame(new Directive(Maneuver.March, id, first.X, lane.Y, flags:Direct | Cautious), true) &&
                Actor(d, 0, id).Orders.SequenceEqual(waiting.Orders) && Actor(d, 0, id).Flags == first.Flags,
                "Foreign or invalid order changed a paid or active route");
            d.Step();
            Require(d.Tick == pausedTick && At(Actor(d, 0, id), (waiting.X, waiting.Y)), "Paused queue advanced");
            int paused = capture.InputCount;
            var checkpoint = d.SaveState();
            Order(d, 0, Maneuver.Pause, 0);
            int submitted = capture.InputCount;
            Until(d, Rate * 20, () => Actor(d, 0, id).Orders.Length == 1, "First waypoint");
            var middle = Actor(d, 0, id);
            Require(middle.X == first.X && middle.TargetX == second.X && middle.AttackId < 0 &&
                middle.Flags == Direct, "A waypoint was skipped or carried stale policy");
            Until(d, Rate * 20, () => Actor(d, 0, id).AttackId == target, "Queued focus");
            var arrived = Actor(d, 0, id);
            Require(arrived.X == second.X && arrived.Orders.Length == 0 && arrived.Fire == FirePolicy.Hold &&
                capture.InputCount == submitted, "Activation moved, fired, or recorded duplicate input");
            var match = RecordedMatch.Read(capture.Capture().Encode());
            match.Verify();
            var fork = Scenario.Fork(match, pausedTick, paused);
            Require(fork.Paused && checkpoint.SequenceEqual(fork.SaveState()) &&
                match.Fork(d.Tick).SaveState().SequenceEqual(d.SaveState()), "Queued replay or checkpoint drift");
            Scenario.Isolated(() =>
            {
                var scan=Scenario.Fork(match,pausedTick,paused);
                scan.CountDueWork(true);
                Order(scan,0,Maneuver.Pause,0);
                Advance(scan,d.Tick-pausedTick);
                Require(scan.SaveState().SequenceEqual(d.SaveState()), "Queued activation changed under full scan");
            });
            fork.StrikeSite(target);
            fork.StageCrossingActor(1, Hull.Worker, lane.Target, lane.Y);
            Order(fork, 0, Maneuver.Pause, 0);
            Advance(fork, d.Tick - pausedTick + 1);
            var lost = Actor(fork, 0, id);
            Require(lost.State == Work.Idle && lost.AttackId < 0 && lost.Orders.Length == 0 &&
                lost.X == second.X && Actor(d, 0, id).AttackId == target, "Stale ID substituted or parent altered");
            Order(d, 0, Maneuver.Stance, id, (int)FirePolicy.ArmedOnly);
            Require(Actor(d, 0, id).AttackId == target, "Stance interrupted focus");
            Require(d.Apply(0, first) && d.Apply(0, second) && d.Apply(0, first) &&
                Actor(d, 0, id).Orders.Length == 0, "Plain replacement did not clear the queue");
            for (int i = 0; i < DirectiveCodec.QueueLimit; i++)
                Require(d.Apply(0, second), "Queue refused a legal waypoint within capacity");
            Require(!d.Apply(0, second) && Actor(d, 0, id).Orders.Length == DirectiveCodec.QueueLimit, "Queue bound");
            Order(d, 0, Maneuver.Stop, id);
            var stopped = Actor(d, 0, id);
            Require(stopped.State == Work.Idle && stopped.Fire == FirePolicy.ArmedOnly &&
                stopped.Orders.Length == 0 && stopped.Flags == OrderFlags.None, "Stop lost stance or retained a leg");
            Require(d.Apply(0, new Directive(Maneuver.Stop, id, flags:Reset)) &&
                Actor(d, 0, id).Fire == FirePolicy.Free, "Explicit reset did not restore free fire");
            Console.WriteLine("PASS paused queue, replay, branch, identity, replacement, capacity, Stop and reset");
        }

        internal sealed record QueuedIntentInputs(int Patrol, int StartX, int FirstX, int SecondX, int Y);

        internal static (Duel Game, QueuedIntentInputs Inputs) AuthorQueuedIntent()
        {
            // Both seats need a legal outbound report for the redaction check.
            var d = IntentMatch(solo:false, ground:Scenario.Situation.Proposals(RidgeMap.Reference));
            Scenario.Record(d, 7, 3);
            var lane = QueuedIntentLane(d);
            int id = d.StageCrossingActor(0, Hull.Patrol, lane.Start, lane.Y);
            d.Step();
            Require(At(Actor(d, 0, id), (lane.Start, lane.Y)) &&
                d.View(1).ReportedContact(id)?.Seat == 0, "Queued fixture lost its placed Patrol or guest contact");
            return (d, new QueuedIntentInputs(id, lane.Start, lane.First, lane.Second, lane.Y));
        }

        internal static void QueuedIntentBoundary()
        {
            var (d, inputs) = Scenario.Situation.Load<QueuedIntentInputs>("queued-intent");
            CheckQueuedIntent(d, inputs);
        }

        internal static void CheckQueuedIntent(Duel d, QueuedIntentInputs inputs)
        {
            var capture = d.Recording!;
            int id = inputs.Patrol;
            var opening = Actor(d, 0, id);
            Require(d.Tick == 1 && !d.Solo && !d.Paused && opening.Kind == Hull.Patrol &&
                At(opening, (inputs.StartX, inputs.Y)) && opening.Orders.Length == 0 &&
                d.View(1).ReportedContact(id)?.Seat == 0, "Queued intent situation changed before the first command");
            Order(d, 0, Maneuver.Stance, id, (int)FirePolicy.Hold);
            var first = new Directive(Maneuver.March, id, inputs.FirstX, inputs.Y, flags:Direct | Exact);
            var repeat = new Directive(Maneuver.March, id, inputs.SecondX, inputs.Y, flags:Direct | Append);
            var last = new Directive(Maneuver.March, id, first.X, inputs.Y, flags:Direct | Append);
            int limit = DirectiveCodec.QueueLimit;
            Require(limit>=256, "The actor queue cannot represent the 256th append");
            var expected = Enumerable.Repeat(repeat, limit - 1).Append(last).ToArray();
            Require(d.Apply(0, first, out var initial), $"Queued fixture approach {inputs} was refused: {initial.Reason}");
            for (int i = 0; i < expected.Length; i++)
            {
                Require(d.Apply(0, expected[i], out var accepted) && accepted.Stage == RidgeOrderStage.Queued &&
                    accepted.Pending == i + 1, $"Legal queued leg {i + 1} was refused or miscounted");
                if (i+1 is 255 or 256)
                {
                    SeatPacket(d.View(0),out var boundary);
                    Require(boundary.ReportedContact(id)!.Orders.SequenceEqual(expected.Take(i+1)),
                        $"Owner report changed the first {i+1} legs");
                }
            }
            var before = Actor(d, 0, id);
            Require(before.Orders.SequenceEqual(expected), "Accepted route changed the ordered legs");
            Require(!d.Apply(0, repeat, out var refused) && refused.Stage == RidgeOrderStage.Refused &&
                refused.Reason == RidgeReason.QueueFull, "First over-budget append was not explicitly refused");
            var after = Actor(d, 0, id);
            Require(after.Orders.SequenceEqual(expected) && after.State == before.State && after.Fire == before.Fire &&
                after.Flags == before.Flags && after.TargetX == before.TargetX && after.TargetY == before.TargetY,
                "Refused append changed the active route, queued legs or fire policy");

            SeatPacket(d.View(0), out var owner);
            SeatPacket(d.View(1), out var guest);
            var own = owner.ReportedContact(id);
            var other = guest.ReportedContact(id);
            Require(own != null && own.Orders.SequenceEqual(expected) && own.Flags == before.Flags &&
                other != null && other.Orders.Length == 0 && other.Flags == OrderFlags.None,
                "Seat packets lost an accepted leg or disclosed the private route");

            var checkpoint = d.SaveState();
            var recorded = RecordedMatch.Read(capture.Capture().Encode());
            recorded.Verify();
            foreach (var copy in new[] { Duel.RestoreState(checkpoint, d.Scale), recorded.Fork(d.Tick) })
            {
                Require(copy.SaveState().SequenceEqual(checkpoint) && Actor(copy, 0, id).Orders.SequenceEqual(expected),
                    "Restore or replay changed the route at capacity");
                Until(copy, limit + Rate * 20, () => Actor(copy, 0, id).Orders.Length == 0,
                    "Activate the distinct last queued leg");
                var active = Actor(copy, 0, id);
                Require(At(active, (repeat.X, repeat.Y)) && active.TargetX == last.X && active.TargetY == last.Y,
                    "The final leg did not activate after the preceding waypoint");
                Until(copy, Rate * 20, () => At(Actor(copy, 0, id), (last.X, last.Y)),
                    "Reach the distinct last queued waypoint");
            }
            Console.WriteLine($"PASS queued intent through {limit} legs, refusal, seat reports, restore and replay");
        }

        private static void MovementIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            int id = d.SpanFixture(0, Hull.Patrol, 0, -7400);
            int nearby = d.SpanFixture(1, Hull.Worker, 0, -3100);
            int y = d.View(0).Layout.MainY;
            Order(d, 0, Maneuver.Stance, id, (int)FirePolicy.Free);
            var control = Scenario.Fork(capture.Capture(), d.Tick);
            int x = Actor(d, 0, id).X;
            int hp = Actor(d, 0, nearby).Health;
            Require(d.Apply(0, new Directive(Maneuver.March, id, x - 1600, y, flags:Direct | AttackMove)) &&
                control.Apply(0, new Directive(Maneuver.March, id, x - 1600, y, flags:Direct)) &&
                Actor(d, 0, nearby).Health == hp, "Attack-move dealt instant damage or was rejected");
            d.Step();
            control.Step();
            var fighting = Actor(d, 0, id);
            Require(fighting.X == x && fighting.TargetX == x - 1600 && fighting.FiringAt == nearby &&
                Actor(d, 0, nearby).Health == hp && Actor(control, 0, id).X < x,
                "Attack-move did not pause for launch or March was diverted");
            var hit = CompleteGuardStrike(d, 0, id, nearby);
            Require(hit.Damage > 0 && Actor(d, 0, nearby).Health == hp - hit.Damage,
                "Attack-move round did not hit the nearby worker");
            d.StrikeSite(nearby);
            Until(d, Rate * 10, () => Actor(d, 0, id).X == x - 1600, "Attack-move lost original endpoint");
            Console.WriteLine("PASS attack-move pauses, fires through combat and resumes the route");
        }

        private static void WorkIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            int worker = d.SpanFixture(0, Hull.Worker, 0, -8400, ore:true);
            int guard = d.SpanFixture(0, Hull.Patrol, 0, -15800);
            d.SpanFixture(1, Hull.Patrol, 0, -4300);
            int node = HomeNode(d.View(0).HomePad);
            var alternative = Scenario.Fork(capture.Capture(), d.Tick);
            int x = Actor(d, 0, worker).X;
            int stock = d.View(0).Stock;
            void Assign(Duel game, OrderFlags flags)
            {
                Require(game.Apply(0, new Directive(Maneuver.Gather, worker, node, flags:flags)) &&
                    game.Apply(0, new Directive(Maneuver.Escort, guard, worker, flags:flags)), "Risk policy rejected");
                Require(Actor(game, 0, worker).X == x && Actor(game, 0, worker).Cargo == 7 &&
                    game.View(0).Stock == stock, "Accepted haul moved or paid instantly");
            }
            Assign(d, Direct);
            Assign(alternative, Cautious);
            int destination = d.HarvestSample(worker).Receiver;
            Advance(d, 4);
            Advance(alternative, 4);
            var committed = Actor(d, 0, worker);
            var held = Actor(alternative, 0, worker);
            Require(destination > 0 && committed.X < x && d.HarvestSample(worker).Receiver == destination && committed.Cargo == 7 &&
                held.X == x && alternative.HarvestSample(worker).Receiver == destination && held.Cargo == 7 && held.Standby == Standby.Unsafe &&
                Actor(d, 0, guard).Standby != Standby.Unsafe && Actor(alternative, 0, guard).Standby == Standby.Unsafe,
                "Danger policy failed to preserve the loaded worker, destination or escort");
            Assign(alternative, Direct);
            alternative.Step();
            Require(Actor(alternative, 0, worker).X < x && alternative.HarvestSample(worker).Receiver == destination,
                "Changing a held haul to Direct discarded the order");
            Console.WriteLine("PASS risky haul and close escort versus cautious work from the same checkpoint");
        }

        private static void VisibilityIntent()
        {
            var d = IntentMatch(fog:true);
            using var capture = Scenario.Record(d);
            var terrain=d.OccupiedFixtureGround;
            var opening=d.View(0);
            const int spacing=23400, run=12000;
            bool Suitable(int cx,int laneY)
            {
                int patrolX=cx-spacing/2, targetX=patrolX+run, heavyX=cx+spacing/2;
                return d.OpenProjectStand(Hull.Patrol,patrolX,laneY) &&
                    d.OpenProjectStand(Hull.Patrol,targetX,laneY) &&
                    d.OpenProjectStand(Hull.Heavy,heavyX,laneY) &&
                    terrain.Overhead(heavyX,laneY)==RidgeMap.Canopy.Open &&
                    RidgeConvoy.Clear(terrain,Hull.Patrol,patrolX,laneY,targetX,laneY) &&
                    terrain.FireLine(patrolX,laneY,targetX,laneY) &&
                    terrain.FireLine(patrolX,laneY,heavyX,laneY) &&
                    terrain.FireLine(heavyX,laneY,targetX,laneY) &&
                    !RidgeVision.Current(opening,heavyX,laneY);
            }
            // Use a surveyed open lane with three physical stands. Public
            // span identities and the historical river axis are irrelevant
            // to the threat and admission rules under test.
            var (center,y)=OpenStrip(terrain,spacing/2,terrain.Scale.Wall(Hull.Patrol),
                across:true,accept:Suitable);
            int from=center-spacing/2, goal=from+run, heavy=center+spacing/2;
            int id=d.StageCrossingActor(0,Hull.Patrol,from,y);
            int worker=Own(d,0,Hull.Worker).Id;
            var face=(heavy,y);
            var vacant=d.IntentPickupBody(worker,face);
            int gun=d.StageCrossingActor(1,Hull.Heavy,heavy,y);
            var weapon=Actor(d,1,gun);
            var hidden=d.IntentPickupBody(worker,face);
            Require(spacing>RidgeTactics.MaximumSight(d.Config,d.Config.Sight(Hull.Patrol)) &&
                run<d.Config.Sight(Hull.Patrol) &&
                RidgeTargeting.Within(terrain,weapon,goal,y,weapon.Reach),
                "The physical lane lost the hidden-gun or exposed-goal control");

            bool Spotted() => d.View(0).ReportedContact(gun)!=null;
            var cautious=new Directive(Maneuver.March,id,goal,y,flags:Cautious);
            var focus=new Directive(Maneuver.Attack,id,gun,flags:Append|Direct);
            Require(!Spotted(),"Heavy was already visible before the march");
            Require(!vacant.Physical && !vacant.Linear && !vacant.Indexed && hidden.Physical &&
                hidden.Linear==vacant.Linear && hidden.Indexed==vacant.Indexed,
                "A physically present but undisclosed hull changed pickup eligibility");
            Require(d.Apply(0,cautious),$"Cautious march rejected surveyed lane {from},{y} to {goal},{y}");
            Require(!Spotted() && !d.Apply(0,focus) && Actor(d,0,id).Orders.Length==0,
                "A hidden ID became a legal queued focus");

            d.Step();
            Require(!Spotted() && Actor(d,0,id).X>from,
                "Caution exposed an unseen gun covering the end of the route");
            Until(d,Rate*10,()=>Actor(d,0,id).Standby==Standby.Unsafe,"Newly observed threat did not hold the march");
            var held=Actor(d,0,id);
            Require(Spotted() && held.X>from && held.X<goal && held.TargetX==goal && held.TargetY==y &&
                held.Flags==Cautious,"Known threat did not hold the original cautious endpoint");
            var seen=d.IntentPickupBody(worker,face);
            Require(At(Actor(d,1,gun),face) && seen.Physical && seen.Linear && seen.Indexed,
                "The same disclosed hull was not an occupied pickup face for both readers");
            Require(d.Apply(0,focus) && Actor(d,0,id).Orders.SequenceEqual(new[]{focus}),
                "Visible hostile focus could not be queued");
            Require(d.Apply(0,new Directive(Maneuver.March,id,goal,y,flags:Direct)),
                "Direct replacement rejected the same endpoint");
            d.Step();
            var released=Actor(d,0,id);
            Require(released.X>held.X && released.TargetX==goal && released.TargetY==y &&
                released.Flags==Direct && released.Orders.Length==0,
                "Direct order retained the voluntary safety hold or queued focus");
            Console.WriteLine("PASS caution and pickup occupancy use the same live disclosure while physical occupancy persists");
        }

        private static void SpanIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            int gun = d.SpanFixture(0, Hull.Heavy, 0, -6000);
            int worker = d.SpanFixture(0, Hull.Worker, 0, 3100, ore:true);
            int y = d.View(0).Layout.MainY;
            Order(d, 0, Maneuver.Breach, gun);
            Until(d, Rate * 4, () => d.View(0).Passages[0].Warning > 0, "Direct test span warning");
            Require(!d.Apply(0, new Directive(Maneuver.March, worker, OriginX, y, flags:Cautious)) &&
                d.Apply(0, new Directive(Maneuver.March, worker, OriginX, y, flags:Direct)),
                "Voluntary travel could not enter a warned open span");
            d.Step();
            Require(Actor(d, 0, worker).X < OriginX + 3100 && Actor(d, 0, worker).Cargo == 7,
                "Direct crossing did not move physically");
            Until(d, Rate * 2, () => !d.View(0).Layout.Open(0), "Warning failed to collapse");
            Require(!d.View(0).Units.Any(c => c.Id == worker) && d.View(0).Delivered == 0,
                "An occupied collapse rescued the worker or deposited cargo");
            Console.WriteLine("PASS voluntary warned crossing and physical collapse");
        }

        private static void NorthernIntent()
        {
            var survey = RidgeMap.Generate(68231);
            var d = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, RiverSettings(false),
                survey:survey);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Northern readiness");
            using var capture = Scenario.Record(d, seed:68231);
            var start = d.View(0).HomeWorks.Ore(survey,0);
            Require(!d.View(0).Layout.Blocked(start.X,start.Y),"Unsupported northern pickup");
            int worker = d.FleetActor(0,Hull.Worker,start,loaded:true);
            CoverWorker(d,0,worker,-1);
            int node = HomeNode(d.View(0).HomePad);
            int stock = d.View(0).Stock;
            Require(d.Apply(0, new Directive(Maneuver.Gather, worker, node, flags:Cautious)),
                "Suspended haul rejected");
            int recipient = d.HarvestSample(worker).Receiver;
            Advance(d, Rate / 2);
            var held = Actor(d, 0, worker);
            Require(recipient > 0 && held.RouteHeld && At(held, start) && held.Cargo == 7 &&
                d.OrderedNorth(worker).Length == 0, "Cautious return lost the loaded reservation");
            Require(d.Apply(0, new Directive(Maneuver.Gather, worker, node, flags:Direct)) &&
                d.OrderedNorth(worker).Length > 0 && d.HarvestSample(worker).Receiver == recipient &&
                At(Actor(d, 0, worker), start), "Direct order replaced a northern reservation or moved instantly");
            Advance(d, Rate / 2);
            var moving = Actor(d, 0, worker);
            Require(!moving.RouteHeld && !At(moving, start) && moving.Cargo == 7 &&
                d.HarvestSample(worker).Receiver == recipient && d.View(0).Stock == stock,
                "Northern safety review overrode the direct haul");
            Console.WriteLine("PASS northern covered pickup hold and explicit release with the original recipient");
        }

        private static void RallyIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            var owner = Own(d, 0, Hull.Base);
            var occupied = Own(d, 0, Hull.Patrol);
            int original = d.View(0).Units.Max(c => c.Id);
            Require(d.Apply(0, new Directive(Maneuver.Rally, owner.Id, occupied.X, occupied.Y, flags:Exact)),
                "Occupied rally rejected");
            Order(d, 0, Maneuver.Train, owner.Id, (int)Hull.Worker);
            var source = Scenario.Fork(capture.Capture(), d.Tick);
            int node = HomeNode(source.View(0).HomePad);
            Require(source.Apply(0, new Directive(Maneuver.RallyNode, owner.Id, node, flags:Exact)),
                "Pinned source rejected");
            source.GridDeplete(node);
            Contact? Recruit(Duel game) => game.View(0).Units.FirstOrDefault(c =>
                c.Seat == 0 && c.Kind == Hull.Worker && c.Id > original);
            Until(d, Rate * 30, () => Recruit(d) != null, "Exact rally launch");
            Until(source, Rate * 30, () => Recruit(source) != null, "Pinned gathering launch");
            var child = Recruit(d)!;
            var idle = Recruit(source)!;
            Require(child.State == Work.Move && child.TargetX == occupied.X && child.TargetY == occupied.Y &&
                !At(child, (occupied.X, occupied.Y)) && idle.NodeId < 0 && idle.Duty == Duty.Off &&
                idle.State == Work.Idle && idle.Standby == Standby.NoWork, "Rally operated instantly or substituted a goal");
            Console.WriteLine("PASS occupied exact rally and depleted pinned node wait without fallback");
        }
    }
}
