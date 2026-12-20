#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void WatchPressure()
        {
            foreach (Side west in new[] { Side.FarShore, Side.Custodians })
            {
                Duel Opening()
                {
                    var d = Scenario.Open(Arena.Ridge, west, Side.FarShore);
                    Scenario.Audience(d);
                    return d;
                }
                var ab = Opening();
                var ba = Opening();
                ab.WatchTick();
                ba.WatchTick(true);
                Require(ab.Tick == 1 && ba.Tick == 1, "Observer deployment order");
                // Only the contact's position is staged. The opponents have yet
                // to choose their opening economic and military orders.
                foreach (var d in new[] { ab, ba })
                {
                    for (int seat = 0; seat < 2; seat++)
                    {
                        var v = d.View(seat);
                        var unit = Own(d, seat, Hull.Patrol);
                        d.SetObserverFixture(unit.Id, (RidgeLayout.OriginX + (2 * seat - 1) * 3000, v.Layout.MainY));
                    }
                    for (int seat = 0; seat < 2; seat++)
                        Require(d.View(seat).Units.Count(c => c.Seat != seat) == 1, "First contact was not isolated");
                }
                int decisions = ab.View(0).Config.ThinkTicks + 1;
                for (int i = 0; i < decisions; i++)
                {
                    ab.WatchTick();
                    ba.WatchTick(true);
                    Require(ab.Tick == i + 2 && ab.Tick == ba.Tick, "Decision clock diverged");
                    if (i == 0)
                        Require(ab.WatchReport(-1).Events.Count(e => e.Tick == ab.Tick && e.Damage > 0) >= 2,
                            "First contact needs real reciprocal fire");
                    for (int seat = 0; seat < 2; seat++)
                        Require(SeatPacket(ab.View(seat)).SequenceEqual(SeatPacket(ba.View(seat))),
                            $"First-contact order changed {west}, tick {ab.Tick}, seat {seat}");
                }
                Console.WriteLine($"PASS first contact {west} both AI evaluation orders, reciprocal fire and both reports through tick {ab.Tick}");
            }

            HeldVolleys(false);
            HeldVolleys(true);
        }

        private static void HeldVolleys(bool scaled)
        {
            // Same 70-guard simultaneous volley and paid service as the real
            // host transport check. Step without AI so neither fixture can
            // recruit or move an extra defender. Compare each viewer against
            // that viewer's every-tick events, never another seat's list.
            const int delayMs = 50;
            int window = Duel.Rate * RidgeWatch.Maximum * delayMs / (1000 * RidgeWatch.Scale);
            Require(window == 12, "Update the observation window if the clock changes");
            var frequent = Duel.RidgeVolleyFixture(repair: true, scaled: scaled);
            var skipped = Duel.RidgeVolleyFixture(repair: true, scaled: scaled);
            // Keep both original observation windows. Under the larger
            // history allowance, continue until every perspective rolls over
            // or the fixture has had time to expend a full guard's health.
            int minimum=scaled ? 16 : 8;
            int volleys=skipped.Config.Hits(Hull.Patrol) / skipped.Config.Damage(Hull.Patrol) + 1;
            int maximum=minimum + volleys * skipped.Config.Period(Hull.Patrol) / window;
            Scenario.Audience(frequent);
            Scenario.Audience(skipped);
            // Read the desk's presentation stream in addition to the raw
            // histories. Rotate the active perspective between live volleys.
            var lens = new RidgeWatch.Lens();
            int active = RidgeWatch.All;
            int cut = lens.Read(skipped, active).EventSerial;
            int[] seen = new int[3], repairs = new int[3], deaths = new int[3];
            int frames = 0;
            for (; frames < minimum || (frames < maximum && seen.Min() <= BattleEvent.HistoryLimit(scaled)); frames++)
            {
                var expected = new[] { new List<BattleEvent>(), new List<BattleEvent>(), new List<BattleEvent>() };
                for (int i = 0; i < window; i++)
                {
                    frequent.Step();
                    skipped.Step();
                    for (int bank = -1; bank <= 1; bank++)
                    {
                        var v = bank < 0 ? frequent.WatchReport(-1) : frequent.View(bank);
                        expected[bank + 1].AddRange(v.Events.Where(e => e.Tick == frequent.Tick));
                    }
                }
                Require(skipped.Tick == (frames + 1) * window, "Skipped observation lost a step");
                var live = lens.Read(skipped, active);
                Require(live.EffectsThrough == cut &&
                    live.Events.Where(e => e.Serial > live.EffectsThrough).SequenceEqual(expected[active + 1]),
                    $"Observer lens lost new events at {live.Tick}");
                Require(lens.Read(skipped, active).EffectsThrough == cut, "Rereading the active view cleared its new volley");
                // Full → A → B → Full, plus one step, all at a held tick.
                for (int swap = 0; swap < 4; swap++)
                {
                    int bank = active == 1 ? RidgeWatch.All : active + 1;
                    var switched = lens.Read(skipped, bank);
                    var raw = skipped.WatchReport(bank);
                    Require(switched.EffectsThrough == raw.EventSerial &&
                        switched.Events.SequenceEqual(raw.Events) && raw.EffectsThrough == 0,
                        $"Old volley remained eligible after switching to {bank} at {switched.Tick}");
                    active = bank;
                    cut = switched.EffectsThrough;
                }
                foreach (int bank in new[] { 1, -1, 0 })
                {
                    int k = bank + 1;
                    var v = skipped.WatchReport(bank);
                    var events = v.Events.Where(e => e.Serial > seen[k]).ToArray();
                    Require(events.SequenceEqual(expected[k]), $"Lost or duplicated event in view {bank} at {v.Tick}");
                    foreach (var e in events)
                    {
                        Require(e.Serial == ++seen[k], "Gap in local event stream");
                        if (e.Lethal) deaths[k]++;
                        repairs[k] += e.Repaired;
                    }
                    Require(v.EventSerial == seen[k] && !skipped.WatchReport(bank).Events.Any(e => e.Serial > seen[k]),
                        "Viewing the same tick reissued an event");
                }
            }
            Require(seen.Min() > BattleEvent.HistoryLimit(scaled) && deaths.Min() >= 1,
                $"No sustained pressure or lethal event, scaled {scaled}, seen {seen.Min()}, lethal {deaths.Min()}");
            Require(repairs[0] == 7 && repairs[1] == 7 && repairs[2] == 0, "Paid service lost or leaked");
            Console.WriteLine($"PASS {4*frames} held-tick perspective switches, no stale cues, next volleys and private histories intact");
            Console.WriteLine($"PASS observer 8x {delayMs}ms gaps x{frames}, Full/A/B events {string.Join("/", seen)}, repair {string.Join("/", repairs)}, lethal {string.Join("/", deaths)}");
        }
    }
}
