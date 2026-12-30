#nullable enable
using System;

namespace Crossing.Editor
{
    // Synthetic contacts exercise individual render readers. Give them the
    // same public directory and viewer grants as a published report.
    internal static class RidgeEditorViews
    {
        internal static DuelView PairedView(this DuelView view,Side west=Side.Custodians,Side east=Side.FarShore) =>
            view.WithRoster(RidgeRoster.Pair(west,east,view.Solo));

        internal static void SwitchPairedViewer(this DuelView view,int seat)
        {
            if (!view.Paired || view.SeatCount!=RidgeCapacity.PairedSeats)
                throw new InvalidOperationException("Expected a paired fixture.");
            if (!view.IsParticipantSeat(seat)) throw new ArgumentOutOfRangeException(nameof(seat));
            view.Seat=seat;
            view.HomePad=view.HomeFor(seat);
            view.HomeWorks=view.WorksFor(seat);
            view.PairedView(view.FactionOf(0),view.FactionOf(1));
        }
    }
}
