#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    internal static class RouteTrial
    {
        private sealed class Incident : Exception
        {
            internal Incident(string detail) : base(detail) { }
        }

        internal static (int tick, bool incident, string detail, object evidence, string outcome)
            Run(int seat, bool blocked, Action<int> beat, string reproduce)
        {
            if ((uint)seat >= RidgeCapacity.PairedSeats) throw new ArgumentOutOfRangeException(nameof(seat));
            (int tick, bool incident, string detail, object evidence, string outcome) result = default;
            string name = "route/" + (blocked ? "blocked" : "detour") + "/" + seat;
            // These are private control inputs until their last consumer has
            // checked both arms. A shared rolling history is not their owner.
            string root = ScenarioFiles.NewFolder("routes", ProbeHistory.Root);
            int applied = -1;
            string? terminal = null;
            try
            {
                Scenario.Run(name, () =>
                {
                    var (game,receiver,span,from,node)=DuelChecks.PaidReturnSetup(seat, ProbeHistory.Opening);
                    beat(game.Tick);
                    result=game.ObserveReturn(seat,blocked,beat,receiver,span,from,node);
                    Probe.SealRoute(result.tick);
                    // A proved hold and recovery is the expected incident.
                    // Finish the complete recording through the success path.
                    if (result.incident && result.outcome != "blocked-return")
                        throw new Incident(result.detail);
                    applied = game.Recording!.InputCount;
                    terminal = Convert.ToHexString(MatchRecording.Fingerprint(game));
                }, reproduce, destination:root, silent:true, verification:ProbeHistory.Progress());
            }
            catch (Incident incident)
            {
                Probe.Write("recording.json", new { name, folder = incident.Data["ScenarioFolder"], reproduce });
                return result;
            }
            string archive = Directory.EnumerateFiles(Path.Combine(root,"simulator","completed"),"*.rcm").Single();
            var history = RecordedMatch.Read(ScenarioFiles.Read(archive));
            if (!history.Staged || history.EndTick != result.tick || history.InputCount != applied ||
                history.FinalFingerprint != terminal)
                throw new InvalidDataException("Carrier recording did not retain the verified terminal cursor");
            Probe.Write("recording.json", new { name, archive, reproduce, recording = ScenarioFiles.Summary(history) });
            return result;
        }
    }

    public sealed partial class Duel
    {
        internal (int tick, bool incident, string detail, object evidence, string outcome)
            ObserveReturn(int seat, bool blocked, Action<int> beat, int receiver, int span, (int X,int Y) from, int node)
        {
            var depot=SiteOf(Find(receiver)!);
            const int load=7;
            int before=stock[seat], delivered=study[seat].Delivered, rack=works[seat].Rack;
            int civic=sides[seat]==Side.Custodians ? Math.Min(rack,Config.WorksRelease) : 0;
            bool Unpaid()=>stock[seat]==before && study[seat].Delivered==delivered && works[seat].Rack==rack;
            var source=layout.PickupAt(node,SlotCount/2);
            Unit worker;
            using (new Scenario.Edit(this))
            {
                if(!RidgeConvoy.Fits(CurrentPassages,Hull.Worker,from.X,from.Y))
                    throw new InvalidOperationException("Missing dry loaded approach");
                worker=RidgeAdd(seat,Hull.Worker,from);
                worker.Cargo=load;
                worker.LoadNode=worker.NodeId=node;
                worker.Slot=SlotCount/2;
                worker.Duty=Duty.Alloy;
                RidgeReturn(worker);
            }
            if (worker.Receiver != receiver || !(worker.Path?.Count > 0) || worker.Speed <= 0)
                throw new InvalidOperationException("Missing initial loaded depot route");

            // System.Text.Json would otherwise emit only Count and IsEmpty.
            // Use each report's own slots and do not merge seat and host knowledge.
            static ulong[] Words(RidgeMap map) =>
                Enumerable.Range(0,PassageSet.WordCount(map.SpanCount)).Select(map.OpenMask.Word).ToArray();
            var trace = new List<object>();
            var monitor = new MatchAudit();
            void Mark(string stage) => trace.Add(new {
                stage, tick = Tick, x = worker.MapX, y = worker.MapY, cargo = worker.Cargo,
                stock = stock[seat], held = worker.RouteHeld, standby = worker.Standby.ToString(),
                delivered=study[seat].Delivered, rack=works[seat].Rack,
                openMask=Words(CurrentPassages), knownMask=Words(TravelFor(seat)),
                receiver = worker.Receiver, path = OrderedNorth(worker.Id).Select(p => new { p.X, p.Y }).ToArray()
            });
            (int, bool, string, object, string) Finish(string outcome, bool incident, string detail)
            {
                Mark(outcome);
                return (Tick, incident, detail, new {
                    outcome, seat, blocked, fixture = "PassageHaul", starts=StartDraw, freePlacement=layout.FreePlacement,
                    span, spanCount=layout.SpanCount, worksRelease=Config.WorksRelease, faction=sides[seat].ToString(),
                    west = Side.FarShore.ToString(), board = layout.Blueprint(), rules = Config.Encode(),
                    stagedCargo = load, worker = worker.Id, depot = receiver, node, pickup=new {source.X,source.Y}, trace, leads = monitor.CarrierLeads
                }, outcome);
            }

            Mark("ready");
            using (new Scenario.Edit(this))
            {
                if (!blocked) ChangeSpan(span,true);
                for(int i=0;i<layout.PublicCount;i++) ChangeSpan(i,false);
                ObservePassages();
            }
            Mark("cut");
            AuditCarriers(monitor);
            if (worker.Cargo != load || !Unpaid())
                return Finish("lost-load", true, "Span closure changed cargo or credited ore remotely");
            if (blocked)
            {
                if (!CurrentPassages.OpenMask.IsEmpty || !TravelFor(seat).OpenMask.IsEmpty)
                    throw new InvalidOperationException("The control did not close every ground link");
                for (int i = 0; i < Rate; i++)
                {
                    Step();
                    AuditCarriers(monitor);
                    if (worker.Cargo != load || !Unpaid())
                        return Finish("lost-load", true, "Cargo changed during the safety hold");
                    if (!worker.RouteHeld || worker.Standby != Standby.Unsafe || worker.Path?.Count > 0 ||
                        worker.X != from.X || worker.Y != from.Y)
                        return Finish("unsafe", true, "Carrier failed to hold at an impassable cut");
                }
                Mark("safe-hold");
                beat(Tick);
                using (new Scenario.Edit(this))
                {
                    ChangeSpan(span,true);
                    ObservePassages();
                }
                // A closure cancels the previous task. Do not infer AI recovery.
                if (!Apply(seat, new Directive(Maneuver.Gather, worker.Id, node)))
                    return Finish("refused", true, "Explicit gather refused after reopening");
                Mark("manual-recovery");
            }

            if (worker.Receiver != receiver || worker.Path==null ||
                !CrossesDeck(CurrentPassages,span,worker.X,worker.Y,worker.Path))
                return Finish("no-route", true, "Alternate crossing did not restore a depot route");
            var drop=(X:worker.DeliveryX,Y:worker.DeliveryY);
            if (drop!=depot.Delivery(worker.Slot,true) && drop!=depot.Delivery(worker.Slot,false))
                return Finish("wrong-face",true,"Worker did not target a valid receiving face");
            int budget=checked((int)Math.Ceiling(Rate*RidgeStanding.RouteLength(
                worker.MapX,worker.MapY,new(worker.Path!.Reverse()))/worker.Speed)+Rate);
            bool crossed = false;
            while (worker.Cargo > 0 && budget-- > 0)
            {
                Step();
                AuditCarriers(monitor);
                if (Tick % (Rate * 5) == 0) beat(Tick);
                if (worker.Health <= 0 || CurrentPassages.Blocked(worker.MapX, worker.MapY))
                    return Finish("invalid-crossing", true, "Carrier lost or entered a closed deck");
                if (CurrentPassages.OnFailedSection(span,worker.MapX,worker.MapY))
                {
                    if (!CurrentPassages.Open(span) || !RidgeConvoy.Fits(CurrentPassages,Hull.Worker,worker.MapX,worker.MapY))
                        return Finish("wrong-lane",true,"Carrier entered an unusable alternate lane");
                    if (!crossed) Mark("crossed");
                    crossed = true;
                }
                if (worker.Cargo > 0 && (worker.Cargo != load || !Unpaid()))
                    return Finish("in-transit-loss", true, "Cargo or stock changed before delivery");
            }
            if (!crossed || worker.Cargo != 0 || stock[seat]!=before+load+civic ||
                study[seat].Delivered!=delivered+load+civic || works[seat].Rack!=rack-civic ||
                Distance2(worker, drop.X, drop.Y) > 1)
                return Finish("delivery-failed", true, "Expected one physical seven-unit depot delivery");
            return blocked
                ? Finish("blocked-return", true, "Staged loss of every crossing. Safe hold, explicit recovery and full delivery verified.")
                : Finish("detour", false, "Automatic alternate crossing and full depot delivery verified.");
        }
    }
}
