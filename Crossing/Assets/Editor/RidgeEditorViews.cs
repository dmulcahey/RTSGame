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

        internal static DuelView WithRoster(this DuelView view,RidgeRoster roster)
        {
            view.Paired=roster.Paired;
            view.ActiveMask=roster.All;
            view.Participants=new RidgeIdentity[roster.Count];
            view.HomePads=new int[roster.Count];
            Array.Fill(view.HomePads,-1);
            view.Campuses=new CampusReport[roster.Count];
            for (int i=0;i<roster.Count;i++)
            {
                var p=roster[i];
                view.Participants[i]=new RidgeIdentity(p.Team,p.Bank,p.Faction,p.Controller);
            }
            int seat=view.Seat;
            view.Own=view.FactionOf(seat);
            view.FriendlyMask=roster.FriendlyMask(seat);
            view.HostileMask=roster.HostileMask(seat);
            view.SightMask=roster.SightMask(seat);
            view.ControlMask=roster.ControlMask(seat);
            view.HomePads[seat]=view.HomePad;
            view.Campuses[seat]=view.HomeWorks;
            return view;
        }

        internal static void SwitchPairedViewer(this DuelView view,int seat)
        {
            if (!view.Paired || view.SeatCount!=RidgeCapacity.PairedSeats)
                throw new InvalidOperationException("Expected a paired fixture.");
            if (!view.Player(seat)) throw new ArgumentOutOfRangeException(nameof(seat));
            view.Seat=seat;
            view.HomePad=view.HomeFor(seat);
            view.HomeWorks=view.WorksFor(seat);
            view.PairedView(view.FactionOf(0),view.FactionOf(1));
        }
    }
}
