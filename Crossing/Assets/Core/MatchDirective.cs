#nullable enable
using System.IO;

namespace Crossing
{
    // A single fixed-size command, shared by the link, private plans and
    // recordings. Only the host interprets a live command for a given seat.
    public static class DirectiveCodec
    {
        internal const int LegacySize = 1 + 3 * sizeof(int);
        public const int Size = LegacySize + 3 * sizeof(int) + 1;
        public const int QueueLimit = byte.MaxValue;
        private const OrderFlags Known = OrderFlags.Append | OrderFlags.Direct | OrderFlags.Exact |
            OrderFlags.Cautious | OrderFlags.AttackMove | OrderFlags.Reset;

        public static bool Bearing(int heading) => (uint)heading < RidgeHeading.Turn;
        public static bool KnownFlags(OrderFlags flags) => (flags & ~Known) == 0 &&
            (flags & (OrderFlags.Direct|OrderFlags.Cautious)) != (OrderFlags.Direct|OrderFlags.Cautious);
        public static bool Extended(Directive d) =>
            d.Heading != 0 || d.Flags != OrderFlags.None || d.X2 != 0 || d.Y2 != 0;

        public static bool Point(int x, int y) =>
            x >= RidgeLayout.MinX && x <= RidgeLayout.MaxX && y >= RidgeMap.LowestY && y <= RidgeLayout.MaxY;

        // Bound both coordinates before any distance arithmetic. Reserved
        // fields on heartbeats, commits and administrative frames stay zero.
        public static bool ValidExtension(Directive d, bool worldScale)
        {
            if (!Extended(d)) return true;
            if (!worldScale || !PlanRow.Allowed(d.Action) && d.Action != Maneuver.FoundHome ||
                !Bearing(d.Heading) || !KnownFlags(d.Flags) || !Point(d.X2,d.Y2) ||
                (d.Flags & OrderFlags.Append) != 0 && !RidgeStanding.Queueable(d.Action) ||
                (d.Flags & OrderFlags.AttackMove) != 0 && d.Action != Maneuver.March ||
                (d.Flags & OrderFlags.Reset) != 0 && d.Action != Maneuver.Stop) return false;
            bool exact = (d.Flags & OrderFlags.Exact) != 0;
            if (d.Action == Maneuver.SiteBridge && exact) return d.X2 == RidgeLayout.OriginX + RidgeLayout.Bank;
            if (d.X2 == 0 && d.Y2 == 0) return true;
            return exact && (d.Action == Maneuver.Train && (uint)d.X <= (int)RidgeDesigns.Last &&
                RidgeDesigns.Landmark((Hull)d.X) && d.Y == 0 ||
                d.Action == Maneuver.Operate && d.X is (int)FieldOp.Relocate or (int)FieldOp.Unload);
        }

        public static bool Queued(Directive d, int owner) =>
            d.Unit == owner && owner > 0 && RidgeStanding.Queueable(d.Action) &&
            (d.Flags & OrderFlags.Append) != 0 && RidgeFrame(d, false, true);

        public static bool ValidStudy(Hull kind, int construction, byte mode, RidgeStudy lab) =>
            (mode == 0 || construction == 0 && RidgeGrid.ValidMode(mode) && RidgeGrid.CanPrioritize(kind)) &&
            (lab.Id == 0 ? (lab.Left | lab.Total | lab.Paid | lab.PaidRare) == 0 :
                kind == Hull.Depot && construction == 0 && lab.Id > 0 && lab.Id <= RidgeAdvance.LastProject &&
                lab.Left > 0 && lab.Left <= lab.Total && lab.Paid >= 0 && lab.PaidRare >= 0);

        // The host determines solo mode from its launch, never from a
        // client field. Duel still checks ownership, visibility and cost.
        public static bool RidgeFrame(Directive order, bool solo, bool worldScale)
        {
            if (!ValidExtension(order, worldScale)) return false;
            var action = order.Action;
            int unit = order.Unit, x = order.X, y = order.Y;
            return action switch
            {
                Maneuver.Concede => unit == 0 && x == 0 && y == 0,
                Maneuver.March or Maneuver.Rally => unit > 0 && Point(x,y),
                Maneuver.FoundHome when worldScale && unit>0 =>
                    order.Flags==OrderFlags.Exact && order.Heading==0 && Point(x,y),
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
                    (y == 0 || (x == (int)Hull.Worker && y > 0)),
                Maneuver.Build => false, // the public host accepts world-space orders only
                Maneuver.Stop => unit > 0 && x == 0 && y == 0,
                Maneuver.TuneActor => solo && unit>0 && RidgeScope.Supported(RidgeScope.Index(x)) && y>=0,
                Maneuver.TuneFuture => solo && RidgeScope.Renewable(unit) && y>=0,
                Maneuver.Tune => solo && (uint)unit < RidgeConfig.Count && y >= 0,
                Maneuver.Pause => solo && (uint)unit <= 1 && x == 0 && y == 0,
                Maneuver.Step => solo && unit == 0 && x == 0 && y == 0,
                _ => false
            };
        }

        public static void Write(BinaryWriter writer, Directive d, bool extended = true)
        {
            if (!extended && Extended(d)) throw new InvalidDataException("Extended order in a legacy match.");
            writer.Write((byte)d.Action);
            writer.Write(d.Unit);
            writer.Write(d.X);
            writer.Write(d.Y);
            if (!extended) return;
            writer.Write(d.Heading);
            writer.Write((byte)d.Flags);
            writer.Write(d.X2);
            writer.Write(d.Y2);
        }

        public static Directive Read(BinaryReader reader, bool extended = true)
        {
            var action = (Maneuver)reader.ReadByte();
            int unit = reader.ReadInt32(), x = reader.ReadInt32(), y = reader.ReadInt32();
            return extended
                ? new Directive(action, unit, x, y, reader.ReadInt32(), (OrderFlags)reader.ReadByte(),
                    reader.ReadInt32(), reader.ReadInt32())
                : new Directive(action, unit, x, y);
        }
    }
}
