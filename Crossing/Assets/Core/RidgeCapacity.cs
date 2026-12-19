#nullable enable

namespace Crossing
{
    // Storage envelope of one current match, independent of a lower match
    // rule. A paid ticket occupies its crew slot until exit or cancellation.
    public static class RidgeCapacity
    {
        public const int Mobile = 128, Queue = Mobile, Sites = 64;
        public const int Contacts = RidgeMap.Players * (Mobile + Sites);
        public const int Remembered = byte.MaxValue; // one byte on the wire
        public const int Outer = RidgeMap.MaxPassages - RidgeMap.PassageCount;

        // A foundation replaces its dispatch. A carried building still needs
        // its original place on the roster until unloaded or lost.
        public static int SiteCount(DuelView view, int exceptWorker = 0)
        {
            int used = RidgeActions.InTransit(view, Hull.Workshop) +
                RidgeActions.InTransit(view, Hull.Radiator);
            foreach (var c in view.Units)
                if (c.Seat == view.Seat && c.Health > 0 && (!RidgeStats.Mobile(c.Kind) ||
                    c.Placement && c.FoundationId == 0 && c.Id != exceptWorker)) used++;
            return used;
        }
    }
}
