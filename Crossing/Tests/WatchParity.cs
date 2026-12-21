#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Exercise the same public observer entry point as the player. The
        // reference consumes neither playback time nor observer requests.
        internal static void WatchParity()
        {
            foreach (Side west in new[] { Side.FarShore, Side.Custodians })
            {
                bool compact = west == Side.Custodians;
                int starts = compact ? RidgeMap.StartsPerBank * RidgeMap.StartsPerBank - 1 : 0;
                RidgeMap Board() => RidgeMap.Generate(68231, compact);
                // Enter from an existing no-fog sandbox preset. Neither
                // changing it in place nor passing it to either AI is valid.
                var saved = Preset((GridField("fog"), 0));
                var watch = Scenario.Watch(west, saved, Board(), starts);
                var reference = Scenario.Open(Arena.Ridge, west, Side.FarShore,
                    Preset((GridField("fog"), 1)), false, Board(), starts);
                Require(watch.Tick == 0 && !saved.Fog, "Observer changed the preset or advanced on open");
                long credit = 0;
                int pairs = 0;
                void Check(int tenth, int micros)
                {
                    watch.SpeedTenths = tenth;
                    credit += (long)micros * tenth * Duel.Rate;
                    int expected = (int)(credit / 10000000);
                    watch.Advance(micros);
                    string label = $"{west}, rate {tenth}/10, tick {expected}";
                    Require(watch.Tick == expected && watch.SpeedTenths == tenth, label + " lost time");
                    while (reference.Tick < expected)
                    {
                        reference.Think(0);
                        reference.Think(1);
                        Require(reference.BothReady && reference.Winner < 0, label + " reference stopped");
                        reference.Step();
                    }
                    if (expected == 0) return;
                    // Each observation is bracketed by a look at the other
                    // side. A saved snapshot must survive that operation.
                    var a = watch.Observe(0);
                    var all = watch.Display(RidgeWatch.All);
                    var b = watch.Observe(1);
                    Require(all.Tick == expected && all.Units.Any(c => c.Seat == 0) &&
                        all.Units.Any(c => c.Seat == 1), label + " incomplete public view");
                    foreach (var v in new[] { a, b })
                    {
                        int seat = ReferenceEquals(v, a) ? 0 : 1;
                        var shown = watch.Display(seat);
                        Require(shown.EffectsThrough == v.EventSerial && shown.Events.SequenceEqual(v.Events),
                            label + $" retained old cues or changed the history for seat {seat}");
                        Require(v.Seat == seat && v.Config.Fog && v.HomeFor(1-v.Seat) < 0 &&
                            v.Units.All(c => c.Seat == seat), label + " leaked rival");
                        Require(SeatPacket(v).SequenceEqual(SeatPacket(reference.View(seat))),
                            label + $" changed seat {seat} after looking");
                    }
                    Require(watch.Tick == expected && !saved.Fog, label + " observation changed state");
                    pairs++;
                }
                // One second per hold. Changing the speed mid-frame below
                // also tests fractional carry over all 71 slider positions.
                foreach (int speed in new[] { 10, 11, 80 })
                    for (int n = 0; n < 50; n++) Check(speed, 20000);
                for (int speed = 10; speed <= 80; speed++) Check(speed, 13789);
                Check(10, 0);
                Console.WriteLine($"PASS Observer parity {west} board={Board().Code} ticks={watch.Tick} pairedReports={pairs} rates=71");
            }
        }
    }
}
