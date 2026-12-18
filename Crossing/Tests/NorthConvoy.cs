#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Stage an engineer, loaded carrier and escort on the first shore.
        // Everything after staging goes through ordinary player commands.
        public static void NorthConvoy()
        {
            foreach (bool compact in new[] { false, true })
            foreach (int seat in new[] { 0, 1 })
            {
                var m = RidgeMap.Generate(68231, compact).WithFrontier(true, true).WithWilds();
                var cfg = RiverSettings();
                var d = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, cfg, false, m);
                Require(d.Apply(0, Ready) && d.Apply(1, Ready), "North readiness");
                const int link = 3;
                int sign = seat == 0 ? -1 : 1, y = m.MainY - 213347;
                int dy = y - m.SpanY(link);
                int here = OriginX + sign * 20000, there = OriginX - sign * 20000;
                int engineer = d.SpanFixture(seat, Hull.Worker, link, m.Approach(link, seat).X - OriginX, dy);
                int worker = d.SpanFixture(seat, Hull.Worker, link, here - OriginX, dy, true);
                int guard = d.SpanFixture(seat, Hull.Patrol, link, sign * 22800, dy);
                var side = d.View(seat).Own;
                int stock = d.View(seat).Stock, cost = cfg.BridgePrice(side, true);
                Require(!m.Clear(here, y, there, y) && m.Grade(here, y) == 3250 &&
                    m.Grade(there, y) == 3250 && m.CanBridge(link, y) &&
                    m.CanBridge(link, m.MainY - 217000) && m.CanBridge(link, m.MainY - 210000) &&
                    !m.CanBridge(link, m.MainY - 217001) && !m.CanBridge(link, m.MainY - 209999),
                    "Upper shore boundaries or datum");
                Order(d, seat, Maneuver.SiteBridge, engineer, link, y);
                Advance(d, cfg.BridgeTicks(side, true));
                var state = ShelterPacket(d, seat);
                Require(state.Stock == stock - cost && state.Layout.Open(link) &&
                    state.Layout.SpanY(link) == y && state.Layout.Clear(here, y, there, y) &&
                    !state.Layout.Clear(here, m.MainY + 15000, there, m.MainY + 15000) &&
                    !d.Apply(seat, new Directive(Maneuver.SiteBridge, engineer, link, m.MainY + 15000)),
                    "New upper crossing opened a second route or lost the selected alignment");
                var rest = (OriginX + sign * 16000, y + 5000);
                March(d, seat, engineer, rest);
                Until(d, Duel.Rate * 20, () => At(Actor(d, seat, engineer), rest), "Engineer could not clear landing");
                Order(d, seat, Maneuver.Escort, guard, worker);
                March(d, seat, worker, (there, y));
                int speed = cfg.Speed(Hull.Worker, side);
                int budget = Duel.Rate * (40000 / speed + 12), maxGap = 0;
                int courierTick = -1, escortTick = -1;
                while (budget-- > 0)
                {
                    d.Step();
                    var s = d.CrewStepSample(worker, guard);
                    long dx = s.X - s.GX, dy2 = s.Y - s.GY;
                    int gap = (int)Math.Ceiling(Math.Sqrt(dx * dx + dy2 * dy2));
                    maxGap = Math.Max(maxGap, gap);
                    Require(s.Cargo == 7 && s.Stock == stock - cost && s.Escort == worker &&
                        s.Free && s.InSight && gap >= 1700 && gap <= cfg.EscortGap + speed / 5 + 2,
                        $"Upper crossing lost formation or stock at {d.Tick}, {s}, gap {gap}");
                    if (Math.Abs(s.X - OriginX) <= RidgeMap.ThirdHalf)
                    {
                        Require(Math.Abs(s.Y - y) <= LaneHalfWidth, "Carrier outside deck");
                        if (courierTick < 0 && (s.X - OriginX) * sign <= 0) courierTick = d.Tick;
                    }
                    if (Math.Abs(s.GX - OriginX) <= RidgeMap.ThirdHalf)
                    {
                        Require(Math.Abs(s.GY - y) <= LaneHalfWidth, "Escort outside deck");
                        if (escortTick < 0 && (s.GX - OriginX) * sign <= 0) escortTick = d.Tick;
                    }
                    if (s.X != there || s.Y != y || (s.GX - OriginX) * sign >= -Bank) continue;
                    break;
                }
                Require(courierTick > 0 && escortTick > 0 && budget >= 0, "Both crew must traverse the northern deck");
                Console.WriteLine($"PASS raised convoy compact={compact} seat={seat} height=3250 y={y} carrier={courierTick} guard={escortTick} cargo=7 maxGap={maxGap} paid={cost}");
            }
        }
    }
}
