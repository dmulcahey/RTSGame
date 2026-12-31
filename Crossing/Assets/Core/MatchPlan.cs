#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace Crossing
{
    // One local planning gesture. These are unsent proposals, separate from
    // the authoritative orders recorded in the simulation. Only the owner
    // stores them, and only explicit Resume may validate and submit them.
    public sealed class PlanRow
    {
        public const int OrdersPerActor=2;
        internal const int EncodedOrders=ushort.MaxValue;
        private const byte Format=0x10;
        private const int RowBytes=2*sizeof(int)+sizeof(ushort);
        // Every row consumes at least one order from the shared plan budget.
        internal const int MaximumBytes=sizeof(byte)+sizeof(ushort)+
            RidgeCapacity.Save.Orders*(RowBytes+DirectiveCodec.Size);
        public readonly List<Directive> Orders=new List<Directive>();
        public int Revision, Foundation;

        public static bool Allowed(Maneuver action) => action<=RidgeStanding.Last &&
            action is not (Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture or Maneuver.Step or
                Maneuver.Pause or Maneuver.FoundHome or Maneuver.Commit or Maneuver.Concede);

        private static bool RouteOrder(Maneuver action) => RidgeSiting.IsPlacement(action) ||
            action is Maneuver.March or Maneuver.Land or Maneuver.Gather or Maneuver.ResumeSite or
            Maneuver.Build or Maneuver.Attack or Maneuver.Shelter or Maneuver.Repair or Maneuver.Recover or
            Maneuver.Breach or Maneuver.Engineer or Maneuver.SiteBridge or Maneuver.Escort or Maneuver.Resupply or Maneuver.ClearSite;

        public static bool PlannedRoute(Directive order) => RouteOrder(order.Action) ||
            order.Action==Maneuver.SiteWorks || order.Action==Maneuver.Found && order.Unit!=0 ||
            order.Action==Maneuver.Operate && (order.Flags&OrderFlags.Exact)!=0;

        public static bool ReplacesRoute(Directive order) =>
            (order.Flags&OrderFlags.Append)==0 && (PlannedRoute(order) || order.Action==Maneuver.Stop);

        internal static int OrderBudget(int profileBudget) => Math.Min(profileBudget,RidgeCapacity.Command.Orders);

        // The player edits one gesture at a time. Only commit a whole gesture
        // if its surviving rows can be saved and submitted on this profile.
        public static bool TryMerge(List<PlanRow> committed,PlanRow gesture,int budget,out int replaced)
        {
            replaced=0;
            int limit=OrderBudget(budget);
            if (gesture.Orders.Count==0 || gesture.Orders.Count>limit ||
                gesture.Revision<0 || gesture.Foundation<0 || committed.Contains(gesture)) return false;
            var actors=new HashSet<int>();
            foreach (var order in gesture.Orders)
            {
                if (!Valid(order) || order.Action!=gesture.Orders[0].Action) return false;
                // Appended legs never replace the actor's earlier route.
                if (ReplacesRoute(order)) actors.Add(order.Unit);
            }
            bool Replace(Directive prior) => actors.Contains(prior.Unit) && PlannedRoute(prior);
            int remaining=limit-gesture.Orders.Count;
            foreach (var row in committed)
            {
                int kept=row.Orders.Count;
                if (actors.Count!=0)
                    foreach (var prior in row.Orders)
                        if (Replace(prior)) kept--;
                if (kept>remaining) return false;
                remaining-=kept;
            }
            if (actors.Count!=0)
                for (int i=committed.Count-1;i>=0;i--)
                {
                    var orders=committed[i].Orders;
                    replaced+=orders.RemoveAll(Replace);
                    if (orders.Count==0) committed.RemoveAt(i);
                }
            committed.Add(gesture);
            return true;
        }

        private static void Check(bool ok)
        {
            if(!ok) throw new InvalidDataException("Invalid private plan.");
        }

        // Only Resume can check the target, ownership and cost.
        internal static bool Valid(Directive order) =>
            Allowed(order.Action) && DirectiveCodec.RidgeFrame(order,false);

        // Copy synchronously while the desk owns the editable lists. The
        // helper's file writer must never enumerate a changing UI collection.
        public static byte[] Encode(IReadOnlyList<PlanRow>? rows)
        {
            if(rows==null || rows.Count==0) return new byte[]{0};
            Check(rows.Count<=RidgeCapacity.Command.Orders && rows.Count<=EncodedOrders);
            using var buffer=new MemoryStream();
            using var writer=new BinaryWriter(buffer);
            writer.Write(Format);
            writer.Write(checked((ushort)rows.Count));
            int remaining=RidgeCapacity.Command.Orders;
            foreach(var row in rows)
            {
                Check(row.Revision>=0 && row.Foundation>=0 && row.Orders.Count>=1 &&
                    row.Orders.Count<=remaining && row.Orders.Count<=EncodedOrders);
                remaining-=row.Orders.Count;
                writer.Write(row.Revision);
                writer.Write(row.Foundation);
                writer.Write(checked((ushort)row.Orders.Count));
                foreach(var order in row.Orders)
                {
                    Check(Valid(order) && order.Action==row.Orders[0].Action);
                    DirectiveCodec.Write(writer,order);
                }
            }
            return buffer.ToArray();
        }

        public static PlanRow[] Read(BinaryReader file)
        {
            byte format=file.ReadByte();
            if(format==0) return Array.Empty<PlanRow>();
            Check(format==Format);
            int count=file.ReadUInt16(), remaining=RidgeCapacity.Save.Orders;
            Check(count>0 && count<=remaining);
            var source=file.BaseStream;
            Check(!source.CanSeek || (long)count*(RowBytes+DirectiveCodec.Size)<=source.Length-source.Position);
            var rows=new PlanRow[count];
            for(int i=0;i<count;i++)
            {
                var row=new PlanRow{ Revision=file.ReadInt32(),Foundation=file.ReadInt32() };
                int n=file.ReadUInt16();
                // Reserve one directive for each row that still follows.
                Check(row.Revision>=0 && row.Foundation>=0 && n>0 && n<=remaining-(count-i-1));
                remaining-=n;
                for(int j=0;j<n;j++)
                {
                    var order=DirectiveCodec.Read(file);
                    Check(Valid(order) && (j==0 || order.Action==row.Orders[0].Action));
                    row.Orders.Add(order);
                }
                rows[i]=row;
            }
            return rows;
        }
    }
}
