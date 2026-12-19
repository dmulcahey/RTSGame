#nullable enable
using System;
using System.Collections.Generic;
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

        internal static (int tick, bool incident, string detail, object evidence)
            Run(int seat, bool blocked, Action<int> beat, string reproduce)
        {
            if ((uint)seat >= RidgeMap.Players) throw new ArgumentOutOfRangeException(nameof(seat));
            (int tick, bool incident, string detail, object evidence) result = default;
            string name = "route/" + (blocked ? "blocked" : "detour") + "/" + seat;
            try
            {
                Scenario.Run(name, () =>
                {
                    result = DuelChecks.HaulTrial().ObserveReturn(seat, blocked, beat);
                    if (result.incident) throw new Incident(result.detail);
                }, reproduce, silent:true);
            }
            catch (Incident incident)
            {
                // A controlled blocked return is still an incident under the
                // supervisor's contract. Keep the complete staged history.
                Probe.Write("recording.json", new { name, folder = incident.Data["ScenarioFolder"], reproduce });
            }
            return result;
        }
    }

    public static partial class DuelChecks
    {
        // The same fixed-pad, no-fog control as RidgePassageChecks.PassageChecks.
        internal static Duel HaulTrial() =>
            Match(Preset((GridField("fog"), 0), (GridField("alloyRecovery"), 100)));
    }

    public sealed partial class Duel
    {
        internal (int tick, bool incident, string detail, object evidence)
            ObserveReturn(int seat, bool blocked, Action<int> beat)
        {
            // PassageHaul stages this load directly. Here we must also capture
            // the transition and issue a public order after a deliberate cut.
            int pad = seat * 3 + 1;
            Recording?.BeforeFixture();
            var depot = RidgeAdd(seat, Hull.Depot, layout.Pad(pad));
            depot.Pad = pad;
            var worker = units.First(u => u.Seat == seat && u.Kind == Hull.Worker);
            int direction = seat == 0 ? -1 : 1;
            int startX = OriginX - direction * 14000;
            worker.X = startX;
            worker.Y = layout.MainY;
            RidgeStop(worker);
            const int load = 7;
            int node = HomeNode(homePads[seat]);
            worker.Cargo = load;
            worker.LoadNode = worker.NodeId = node;
            worker.Slot = 2;
            worker.Duty = Duty.Alloy;
            int before = stock[seat];
            RidgeReturn(worker);
            Recording?.Staged();
            if (worker.Receiver != depot.Id || !(worker.Path?.Count > 0) || worker.Speed <= 0)
                throw new InvalidOperationException("Missing initial loaded depot route");

            var trace = new List<object>();
            var monitor = new MatchAudit();
            void Mark(string stage) => trace.Add(new {
                stage, tick = Tick, x = Round(worker.X), y = Round(worker.Y), cargo = worker.Cargo,
                stock = stock[seat], held = worker.RouteHeld, standby = worker.Standby.ToString(),
                openMask = CurrentPassages.OpenMask, knownMask = TravelFor(seat).OpenMask,
                receiver = worker.Receiver, path = OrderedNorth(worker.Id).Select(p => new { p.X, p.Y }).ToArray()
            });
            (int, bool, string, object) Finish(string outcome, bool incident, string detail)
            {
                Mark(outcome);
                return (Tick, incident, detail, new {
                    outcome, seat, blocked, fixture = "PassageHaul", starts = 0, freePlacement = false,
                    west = Side.FarShore.ToString(), board = layout.Blueprint(), rules = Config.Encode(),
                    stagedCargo = load, worker = worker.Id, depot = depot.Id, node, trace, leads = monitor.CarrierLeads
                });
            }

            Mark("ready");
            using (new Scenario.Edit(this))
            {
                if (!blocked) ChangeSpan(2, true);
                ChangeSpan(0, false);
                ChangeSpan(1, false);
                ObservePassages();
            }
            Mark("cut");
            AuditCarriers(monitor);
            if (worker.Cargo != load || stock[seat] != before)
                return Finish("lost-load", true, "Span closure changed cargo or credited ore remotely");
            if (blocked)
            {
                if (CurrentPassages.OpenMask != 0 || TravelFor(seat).OpenMask != 0)
                    throw new InvalidOperationException("The control did not close every ground link");
                for (int i = 0; i < Rate; i++)
                {
                    Step();
                    AuditCarriers(monitor);
                    if (worker.Cargo != load || stock[seat] != before)
                        return Finish("lost-load", true, "Cargo changed during the safety hold");
                    if (!worker.RouteHeld || worker.Standby != Standby.Unsafe || worker.Path?.Count > 0 ||
                        worker.X != startX || worker.Y != layout.MainY)
                        return Finish("unsafe", true, "Carrier failed to hold at an impassable cut");
                }
                Mark("safe-hold");
                beat(Tick);
                using (new Scenario.Edit(this))
                {
                    ChangeSpan(2, true);
                    ObservePassages();
                }
                // A closure cancels the previous task. Do not infer AI recovery.
                if (!Apply(seat, new Directive(Maneuver.Gather, worker.Id, node)))
                    return Finish("refused", true, "Explicit gather refused after reopening");
                Mark("manual-recovery");
            }

            if (worker.Receiver != depot.Id || !(worker.Path?.Count > 0))
                return Finish("no-route", true, "Open middle crossing did not restore a depot route");
            var drop = layout.DeliveryAt(pad, worker.Slot, false);
            int budget = Rate * 85000 / worker.Speed + Rate; // Existing PassageHaul bound.
            bool crossed = false;
            while (worker.Cargo > 0 && budget-- > 0)
            {
                Step();
                AuditCarriers(monitor);
                if (Tick % (Rate * 5) == 0) beat(Tick);
                if (worker.Health <= 0 || CurrentPassages.Blocked(Round(worker.X), Round(worker.Y)))
                    return Finish("invalid-crossing", true, "Carrier lost or entered a closed deck");
                if (Math.Abs(worker.X - OriginX) < 1000)
                {
                    var offset = worker.Y - layout.SpanY(2);
                    if (Math.Sign(offset) != direction || Math.Abs(offset) > LaneHalfWidth)
                        return Finish("wrong-lane", true, "Carrier crossed outside its alternate lane");
                    if (!crossed) Mark("crossed");
                    crossed = true;
                }
                if (worker.Cargo > 0 && (worker.Cargo != load || stock[seat] != before))
                    return Finish("in-transit-loss", true, "Cargo or stock changed before delivery");
            }
            if (!crossed || worker.Cargo != 0 || stock[seat] != before + load ||
                Distance2(worker, drop.X, drop.Y) > 1)
                return Finish("delivery-failed", true, "Expected one physical seven-unit depot delivery");
            return blocked
                ? Finish("blocked-return", true, "Staged loss of every crossing. Safe hold, explicit recovery and full delivery verified.")
                : Finish("detour", false, "Automatic middle crossing and full depot delivery verified.");
        }
    }
}
