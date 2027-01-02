#nullable enable
using System.IO;

namespace Crossing
{
    // A single fixed-size command, shared by the link, private plans and
    // recordings. Only the host interprets a live command for a given seat.
    public static class DirectiveCodec
    {
        public const int Size = 1 + 6 * sizeof(int) + 1;
        // Two planned orders per mobile and one Resume must fit the shared
        // unsigned 16-bit command count, even at the widest legal profile.
        private const int MaximumWalkers=RidgeCapacity.PairedSeats*((PlanRow.EncodedOrders-1)/PlanRow.OrdersPerActor);
        // Keep a full itinerary per walker representable in the signed file
        // envelope after reserving ordinary checkpoint and archive framing.
        public const int QueueLimit=(((int.MaxValue-RecordedMatch.ArchiveFrameBytes)/RecordedMatch.ArchiveCheckpointCopies-
            Duel.BlockLimit)/(MaximumWalkers-Duel.IncludedQueues)-sizeof(int))/Size;
        private const OrderFlags Known = OrderFlags.Append | OrderFlags.Direct | OrderFlags.Exact |
            OrderFlags.Cautious | OrderFlags.AttackMove | OrderFlags.Reset;

        public static bool Bearing(int heading) => (uint)heading < RidgeHeading.Turn;
        // Via exists only on complete commands. Active actor policy has no anchors.
        public static bool KnownFlags(OrderFlags flags) => (flags & ~Known) == 0 &&
            (flags & (OrderFlags.Direct|OrderFlags.Cautious)) != (OrderFlags.Direct|OrderFlags.Cautious);
        public static bool RequestFlags(OrderFlags flags) => KnownFlags(flags & ~OrderFlags.Via);
        public static bool Extended(Directive d) =>
            d.Heading != 0 || d.Flags != OrderFlags.None || d.X2 != 0 || d.Y2 != 0;

        public static bool Point(int x, int y) =>
            x >= RidgeLayout.MinX && x <= RidgeLayout.MaxX && y >= RidgeMap.LowestY && y <= RidgeLayout.MaxY;

        // Bound both coordinates before any distance arithmetic. Reserved
        // fields on heartbeats, commits and administrative frames stay zero.
        public static bool ValidExtension(Directive d)
        {
            if (!Extended(d)) return true;
            if (d.Action==Maneuver.ClearSite) return (d.Flags&OrderFlags.Exact)!=0 ? RidgeFelling.LaneFrame(d) :
                d.Heading==0 && d.X2==0 && d.Y2==0 && d.Flags is OrderFlags.Direct or OrderFlags.Cautious;
            if (!PlanRow.Allowed(d.Action) && d.Action != Maneuver.FoundHome ||
                !Bearing(d.Heading) || !RequestFlags(d.Flags) || !Point(d.X2,d.Y2) ||
                (d.Flags & OrderFlags.Append) != 0 && !RidgeStanding.Queueable(d.Action) ||
                (d.Flags & OrderFlags.AttackMove) != 0 && d.Action != Maneuver.March ||
                (d.Flags & OrderFlags.Reset) != 0 && d.Action != Maneuver.Stop) return false;
            bool exact = (d.Flags & OrderFlags.Exact) != 0;
            // A formation turn and its final slot travel in one command.
            // The reserved zero pair still means no secondary point.
            if ((d.Flags & OrderFlags.Via) != 0)
                return d.Action == Maneuver.March && !exact && Point(d.X,d.Y) && (d.X2 != 0 || d.Y2 != 0) &&
                    (d.X2 != d.X || d.Y2 != d.Y);
            // Point already bounded the far shoe. Only the active survey
            // knows which x belongs to this permit and can attest the pair.
            if (d.Action == Maneuver.SiteBridge && exact) return d.Heading==0 && d.Flags==OrderFlags.Exact;
            if (d.X2 == 0 && d.Y2 == 0) return true;
            return exact && (d.Action == Maneuver.Train && (uint)d.X <= (int)RidgeDesigns.Last &&
                RidgeDesigns.Landmark((Hull)d.X) && d.Y == 0 ||
                d.Action == Maneuver.Operate && d.X is (int)FieldOp.Relocate or (int)FieldOp.Unload);
        }

        public static bool Queued(Directive d, int owner) =>
            d.Unit == owner && owner > 0 && RidgeStanding.Queueable(d.Action) &&
            (d.Flags & OrderFlags.Append) != 0 && RidgeFrame(d, false);

        // The wire report and the local checkpoint record a worker's
        // recovered scrap as its entire carried load. Recovery never produces rare ore.
        public static bool ValidCargo(Hull kind,int cargo,int material,int scrap) =>
            cargo>=0 && (uint)material<=1 &&
            (scrap==0 || scrap>0 && kind==Hull.Worker && material==0 && scrap==cargo);

        public static bool ValidStudy(Hull kind, int construction, byte mode, RidgeStudy lab) =>
            (mode == 0 || construction == 0 && RidgeGrid.ValidMode(mode) && RidgeGrid.CanPrioritize(kind)) &&
            (lab.Id == 0 ? (lab.Left | lab.Total | lab.Paid | lab.PaidRare) == 0 :
                kind == Hull.Depot && construction == 0 && lab.Id > 0 && lab.Id <= RidgeAdvance.LastProject &&
                lab.Left > 0 && lab.Left <= lab.Total && lab.Paid >= 0 && lab.PaidRare >= 0);

        // Structural grammar for local submissions and accepted history rows.
        // A replay can seek past an order. Its shape must stand on its own
        // without consulting the actors, grants or rules of a later position.
        internal static bool ValidSubmission(Directive order)
        {
            if (!ValidExtension(order)) return false;
            var action = order.Action;
            int unit = order.Unit, x = order.X, y = order.Y;
            return action switch
            {
                Maneuver.Commit => unit == 1 && x == 0 && y == 0,
                Maneuver.Concede => unit == 0 && x == 0 && y == 0,
                Maneuver.Build => unit > 0 && (uint)x < RidgeLayout.PadCount && y == (int)RidgeLayout.Structure(x),
                Maneuver.ClearSite when (order.Flags&OrderFlags.Exact)!=0 => true, // LaneFrame checked above.
                Maneuver.March or Maneuver.Rally => unit > 0 && Point(x,y),
                Maneuver.FoundHome when unit>0 =>
                    order.Flags==OrderFlags.Exact && Point(x,y),
                Maneuver.Stance or Maneuver.Duty or Maneuver.Maintain or Maneuver.RallyNode or Maneuver.Reserve
                    or Maneuver.Grid or Maneuver.Shelter or Maneuver.HoldPost or Maneuver.Evacuate or Maneuver.Recover or Maneuver.CancelJob or Maneuver.Breach or Maneuver.Engineer or Maneuver.Escort
                    or Maneuver.Face or Maneuver.Signal or Maneuver.Resupply or Maneuver.ClearSite or Maneuver.Found or Maneuver.SiteBridge
                    or Maneuver.PlaceBase or Maneuver.PlaceDepot or Maneuver.PlaceTower or Maneuver.ResumeSite
                    or Maneuver.SiteWorks or Maneuver.FoundHome or Maneuver.PlaceDock or Maneuver.Land
                    or >= Maneuver.PlaceHall and <= Maneuver.PlaceCrane or Maneuver.Operate
                    => RidgeStanding.Valid(action,unit,x,y),
                Maneuver.Gather => unit > 0 && (uint)x < RidgeLayout.MaxSites && y == 0,
                Maneuver.Attack or Maneuver.Repair => unit > 0 && x > 0 && y == 0,
                Maneuver.Research => unit > 0 && x>=1 && x<=RidgeAdvance.LastProject && y==0,
                Maneuver.CancelResearch => unit>0 && x==0 && y==0,
                Maneuver.Train => unit > 0 && (uint)x <= (int)RidgeDesigns.Last &&
                    RidgeStanding.Recruit((Hull)x) &&
                    (y == 0 || (x == (int)Hull.Worker && y > 0)) &&
                    ((order.Flags & OrderFlags.Exact) == 0 || RidgeDesigns.Landmark((Hull)x)),
                Maneuver.Stop => unit > 0 && x == 0 && y == 0,
                Maneuver.TuneActor => unit>0 && y>=0 && RidgeScope.Supported(RidgeScope.Index(x)) &&
                    RidgeConfig.Setting(RidgeScope.Index(x)).Accepts(RidgeScope.Value(x)),
                Maneuver.TuneFuture => y>=0 && RidgeScope.Renewable(unit) && RidgeConfig.Setting(unit).Accepts(x),
                Maneuver.Tune => y>=0 && (uint)unit < RidgeConfig.Count && RidgeConfig.Setting(unit).Accepts(x),
                Maneuver.Pause => (uint)unit <= 1 && x == 0 && y == 0,
                Maneuver.Step => unit == 0 && x == 0 && y == 0,
                _ => false
            };
        }

        // Fixed-pad Build is local. The host verifies Ready against the offered
        // survey and revision before submitting the normalized Commit. Only the
        // host launch can admit administrative frames on this link.
        public static bool RidgeFrame(Directive order, bool solo) =>
            ValidSubmission(order) && (order.Action switch
            {
                Maneuver.Commit or Maneuver.Build => false,
                Maneuver.FoundHome when order.Unit>0 => order.Heading==0,
                Maneuver.TuneActor or Maneuver.TuneFuture or Maneuver.Tune or Maneuver.Pause or Maneuver.Step => solo,
                _ => true
            });

        public static void Write(BinaryWriter writer, Directive d)
        {
            writer.Write((byte)d.Action);
            writer.Write(d.Unit);
            writer.Write(d.X);
            writer.Write(d.Y);
            writer.Write(d.Heading);
            writer.Write((byte)d.Flags);
            writer.Write(d.X2);
            writer.Write(d.Y2);
        }

        public static Directive Read(BinaryReader reader)
        {
            var action = (Maneuver)reader.ReadByte();
            int unit = reader.ReadInt32(), x = reader.ReadInt32(), y = reader.ReadInt32();
            return new Directive(action, unit, x, y, reader.ReadInt32(), (OrderFlags)reader.ReadByte(),
                reader.ReadInt32(), reader.ReadInt32());
        }
    }
}
