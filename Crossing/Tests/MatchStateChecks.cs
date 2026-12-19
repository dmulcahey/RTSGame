#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void MatchStateChecks()
        {
            void Test(Duel d, string label, int ticks, bool watch)
            {
                void Move(Duel game)
                {
                    if (watch) game.WatchTick();
                    else { game.Think(0); game.Think(1); game.Step(); }
                }

                if (watch) d.OpenAudience();
                using var source = Scenario.Record(d);
                int size = 0, checks = 0;
                foreach (int target in new[] {0, 1, 31, 301, 911, ticks})
                {
                    while (d.Tick < target && d.Winner < 0) Move(d);
                    byte[] state = d.SaveState();
                    var other = Duel.RestoreState(state);
                    using var restored = Scenario.Record(other);
                    Require(other.SaveState().SequenceEqual(state), $"Restore {label} tick {d.Tick}");
                    size = Math.Max(size, state.Length);
                    for (int n = 0; n < 63 && other.Winner < 0; n++)
                    {
                        _ = watch ? other.WatchReport(n % 3 - 1) : other.View(n & 1);
                        Move(other);
                    }
                    Require(state.SequenceEqual(d.SaveState()), "Restored graph mutated its source");
                    while (d.Tick < other.Tick && d.Winner < 0) Move(d);
                    Require(d.SaveState().SequenceEqual(other.SaveState()), $"Continuation {label} tick {d.Tick}");
                    checks++;
                }
                Console.WriteLine($"PASS {label} {checks} checkpoint continuations through {d.Tick}, peak {size} bytes");
            }

            var survey = RidgeMap.Generate(68231, false).WithFrontier(true, true);
            Test(new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, RidgeConfig.Default, false,
                survey.WithWilds(), 5), "Inland Watch", 4100, true);
            Test(new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, RidgeConfig.Default, true,
                survey.WithCoast(), 7), "Coastal solo", 5200, false);
            Test(new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, freePlacement:false), "Fixed pads", 1500, false);
            Test(new Duel(Arena.Narrows, Side.FarShore, Side.Custodians), "Narrows", 1000, false);
            Test(new Duel(Arena.Divide, Side.Custodians, Side.FarShore), "Divide", 1000, false);

            var original = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians).SaveState();
            foreach (var bytes in new[] {original[..^1], original.Concat(new byte[]{ 0 }).ToArray(), new byte[24]})
            {
                try { Duel.RestoreState(bytes); throw new Exception("Malformed checkpoint loaded"); }
                catch (InvalidDataException) { }
                catch (EndOfStreamException) { }
            }
        }
    }
}
