#nullable enable
using System;

namespace Crossing.Editor
{
    // Synthetic contacts exercise individual render readers. Give them the
    // same public directory and viewer grants as a published report.
    internal static class RidgeEditorViews
    {
        // Choose nearby command ground on the supplied survey. The caller
        // checks its actual movers before issuing any orders.
        internal static readonly System.Collections.Generic.IReadOnlyList<(int X,int Y)> Compass=
            Array.AsReadOnly(new (int X,int Y)[] { (1,0),(0,1),(-1,0),(0,-1),(1,1),(-1,1),(1,-1),(-1,-1) });

        internal static RidgeSelection.Target LocalMarchTarget(RidgeMap map,(int X,int Y) near,int spacing,
            Func<int,int,bool> fits)
        {
            foreach(int distance in new[]{4,2,6,8,12})
            foreach(var direction in Compass)
            {
                int x=near.X+direction.X*distance*spacing,y=near.Y+direction.Y*distance*spacing;
                if(!map.Blocked(x,y) && fits(x,y))
                    return new RidgeSelection.Target(RidgeSelection.Subject.Ground,-1,x,y);
            }
            throw new InvalidOperationException($"No local command ground on {map.Code} near {near}.");
        }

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
