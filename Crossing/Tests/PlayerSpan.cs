#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Only the initial landing positions are staged, using the existing
        // river fixture. Construction, disclosure and travel use public orders.
        public static void PlayerSpan()
        {
            var v8 = RidgeMap.Generate(68231, false).WithFrontier(true, true);
            var map = v8.WithWilds();
            var cfg = RiverSettings();
            Require(map.Wilds && map.SpanCount == 5 && v8.SpanCount == 3,
                "The new survey changed the old river");
            Duel Start(RidgeMap m)
            {
                var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg, false, m, freePlacement:false);
                Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Bridge readiness");
                return d;
            }
            var old = Start(v8);
            int legacyWorker = Own(old, 0, Hull.Worker).Id;
            Require(!old.Apply(0, new Directive(Maneuver.SiteBridge, legacyWorker, 2, v8.SpanY(2))),
                "A saved board accepted a movable alignment");

            foreach (int i in new[] { 2, 3 })
            {
                int lo = i == 2 ? map.BypassY + 9000 : map.MainY + 10000;
                int hi = i == 2 ? map.MainY - 9000 : map.MainY + 20000;
                Require(map.CanBridge(i, lo) && map.CanBridge(i, hi) &&
                    !map.CanBridge(i, lo - 1) && !map.CanBridge(i, hi + 1),
                    $"Wrong bank clearance for crossing {i}");
                foreach (int seat in new[] { 0, 1 })
                {
                    int rival = 1 - seat;
                    // An off-grid point tests a player location, not a preset.
                    int y = seat == 0 ? lo + 237 : hi - 679;
                    int from = map.Approach(i, seat).X, to = map.Approach(i, rival).X;
                    int workerY = y - map.SpanY(i);
                    var live = Start(map);
                    var idle = Start(map);
                    int worker = live.SpanFixture(seat, Hull.Worker, i, from - OriginX, workerY);
                    idle.SpanFixture(seat, Hull.Worker, i, from - OriginX, workerY);
                    int stock = live.View(seat).Stock;
                    var side = live.View(seat).Own;
                    int price = cfg.BridgePrice(side, true), ticks = cfg.BridgeTicks(side, true);
                    bool SameHiddenView() =>
                        SeatPacket(live.View(rival)).SequenceEqual(SeatPacket(idle.View(rival)));
                    Require(SameHiddenView() && !map.Clear(from, y, to, y) &&
                        !live.Apply(rival, new Directive(Maneuver.SiteBridge, worker, i, y)) &&
                        !live.Apply(seat, new Directive(Maneuver.SiteBridge, worker, i, lo - 1)) &&
                        !live.Apply(seat, new Directive(Maneuver.SiteBridge, worker, i, hi + 1)) &&
                        !live.Apply(seat, new Directive(Maneuver.SiteBridge, worker, 0, y)) &&
                        live.View(seat).Stock == stock, "Invalid placement altered the job or stock");
                    Order(live, seat, Maneuver.SiteBridge, worker, i, y);
                    var owner = ShelterPacket(live, seat);
                    Require(owner.Passages[i].Builder == worker && owner.Passages[i].Y == y &&
                        owner.Stock == stock - price && owner.Passages[i].Total == ticks &&
                        !owner.Layout.Open(i) && SameHiddenView(), "Private bridge quote or chosen point lost");
                    Advance(live, ticks - 1);
                    Advance(idle, ticks - 1);
                    Require(live.View(seat).Passages[i].Left == 1 &&
                        !live.View(seat).Layout.Clear(from, y, to, y) && SameHiddenView(),
                        "A site opened early or was disclosed from under fog");
                    live.Step();
                    idle.Step();
                    var deck = ShelterPacket(live, seat);
                    Require(deck.Stock == stock - price && deck.Layout.Open(i) &&
                        deck.Layout.SpanY(i) == y && deck.Layout.Clear(from, y, to, y) &&
                        !deck.Layout.Clear(from, seat == 0 ? hi : lo, to, seat == 0 ? hi : lo) &&
                        SameHiddenView() && !map.Open(i), "Opening moved, leaked or changed the base survey");
                    live.SpanFixture(rival, Hull.Scout, i, to - OriginX, workerY + 2700);
                    var seen = ShelterPacket(live, rival);
                    Require(seen.Passages[i].Seen && seen.Layout.Open(i) &&
                        seen.Layout.SpanY(i) == y && seen.Passages[i].Y == y &&
                        seen.Passages[i].Total == 0 && seen.Passages[i].Left == 0,
                        "Scout failed to discover the crossing or saw private costs");
                    March(live, seat, worker, (to, y));
                    bool used = false;
                    int budget = Duel.Rate * (Math.Abs(to - from) / Math.Max(1, Actor(live, seat, worker).Speed) + 9);
                    while (budget-- > 0)
                    {
                        live.Step();
                        var a = Actor(live, seat, worker);
                        if (Math.Abs(a.X - OriginX) < 1000)
                        {
                            Require(Math.Abs(a.Y - y) <= LaneHalfWidth, "Worker used a different crossing");
                            used = true;
                        }
                        if (At(a, (to, y))) break;
                    }
                    Require(used && At(Actor(live, seat, worker), (to, y)), "Worker failed to traverse its new deck");
                    Console.WriteLine($"PASS player bridge bank={seat} span={i} y={y} paid={price} ticks={ticks} hidden=equal revealed=1 crossed=1");
                }
            }
        }
    }
}
