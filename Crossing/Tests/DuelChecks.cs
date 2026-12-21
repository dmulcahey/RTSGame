#nullable enable

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void Require(bool pass, string message,
            [System.Runtime.CompilerServices.CallerArgumentExpression("pass")] string? predicate = null)
        {
            if (!pass) throw Scenario.Assertion(message, predicate);
        }

        private static void Advance(Duel duel, int ticks) => Scenario.Advance(duel, ticks);

        private static bool Go(Duel d, int seat, int id, int x, int y) =>
            d.Apply(seat, new Directive(Maneuver.March, id, x, y));

        public static void Run() => RidgeMatch();
    }
}
