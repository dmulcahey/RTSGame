#nullable enable
using System;

namespace Crossing
{
    // Stable across draw ordering and buffer reuse. Boarding changes the
    // coordinate system. A ship's sighting anchors an authorized resident.
    internal readonly struct RidgeActorKey : IEquatable<RidgeActorKey>
    {
        internal readonly int Id, Seat, Host, Slot;
        internal readonly Side Faction;
        internal readonly Hull Kind;
        internal readonly long Sighting;

        internal RidgeActorKey(int id,int seat,Side faction,Hull kind,long sighting,int host=0,int slot=0)
        {
            Id=id; Seat=seat; Faction=faction; Kind=kind; Sighting=sighting; Host=host; Slot=slot;
        }

        internal RidgeActorKey(DuelView view,Contact c) : this(c.Id,c.Seat,view.FactionOf(c.Seat),c.Kind,c.Sighting) { }

        internal static RidgeActorKey Passenger(DuelView view,in Resident rider)
        {
            var ship=view.ReportedContact(rider.Host);
            if(ship==null || ship.Kind!=Hull.Ferry || ship.Health<=0 || !view.Reports(ship))
                throw new InvalidOperationException("Passenger does not belong to this visible ferry.");
            return Passenger(new RidgeActorKey(view,ship),rider);
        }

        internal static RidgeActorKey Passenger(in RidgeActorKey ship,in Resident rider) =>
            new(rider.Id,ship.Seat,ship.Faction,rider.Kind,ship.Sighting,ship.Id,rider.DeckSlot);

        // Only an observed boarding or release can carry the walker's stance
        // across a change of coordinate system. Check the ferry in both reports,
        // independent of whether the walker or the ship is listed first.
        internal bool CanTransfer(in RidgeActorKey walker,DuelView shore) =>
            SameActor(walker) && shore.ReportedContact(Host) is { Kind:Hull.Ferry, Health:>0 } ship &&
            shore.Reports(ship) && new RidgeActorKey(shore,ship).Equals(new RidgeActorKey(Host,Seat,Faction,Hull.Ferry,Sighting));

        private bool SameActor(in RidgeActorKey other) =>
            Id==other.Id && Seat==other.Seat && Faction==other.Faction && Kind==other.Kind;
        public bool Equals(RidgeActorKey other) => SameActor(other) &&
            Sighting==other.Sighting && Host==other.Host && Slot==other.Slot;
        public override bool Equals(object? obj) => obj is RidgeActorKey key && Equals(key);
        public override int GetHashCode() => HashCode.Combine(Id,Seat,Faction,Kind,Sighting,Host,Slot);
    }

    // RidgeMotion seals one sample after observing the authorized report.
    // Tick alone cannot identify a paused edit, a camera cut or a repeated
    // render of the same simulation state. These counters are client-local.
    internal readonly struct RidgePresentationFrame
    {
        internal readonly DuelView Report;
        internal readonly ulong Sequence, Session;
        internal readonly float Seconds, Delta;

        internal RidgePresentationFrame(DuelView report,ulong sequence,ulong session,float seconds,float delta)
        {
            Report=report; Sequence=sequence; Session=session; Seconds=seconds; Delta=delta;
        }

        internal bool Follows(in RidgePresentationFrame prior) => prior.Report!=null && Report!=null &&
            Session==prior.Session && Sequence==prior.Sequence+1 && RidgeSelection.SameSession(prior.Report,Report);
    }
}
