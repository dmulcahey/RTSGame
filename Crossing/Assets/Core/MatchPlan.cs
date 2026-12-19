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
        public const int Limit=8, Budget=2*RidgeEconomy.Capacity;
        internal const int MaximumBytes=1+Limit*9+Budget*13;
        public readonly List<Directive> Orders=new List<Directive>();
        public int Revision, Foundation;

        public static bool Allowed(Maneuver action) => action<=RidgeStanding.Last &&
            action is not (Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture or Maneuver.Step or
                Maneuver.Pause or Maneuver.FoundHome or Maneuver.Commit or Maneuver.Concede);

        private static void Check(bool ok)
        {
            if(!ok) throw new InvalidDataException("Invalid private plan.");
        }

        // Copy synchronously while the desk owns the editable lists. The
        // helper's file writer must never enumerate a changing UI collection.
        public static byte[] Encode(IReadOnlyList<PlanRow>? rows)
        {
            if(rows==null || rows.Count==0) return new byte[]{0};
            Check(rows.Count<=Limit);
            using var buffer=new MemoryStream();
            using var writer=new BinaryWriter(buffer);
            writer.Write((byte)rows.Count);
            int remaining=Budget;
            foreach(var row in rows)
            {
                Check(row.Revision>=0 && row.Foundation>=0 && row.Orders.Count>=1 && row.Orders.Count<=remaining);
                remaining-=row.Orders.Count;
                writer.Write(row.Revision);
                writer.Write(row.Foundation);
                writer.Write((byte)row.Orders.Count);
                foreach(var order in row.Orders)
                {
                    Check(Allowed(order.Action) && order.Action==row.Orders[0].Action);
                    writer.Write((byte)order.Action);
                    writer.Write(order.Unit);
                    writer.Write(order.X);
                    writer.Write(order.Y);
                }
            }
            return buffer.ToArray();
        }

        public static PlanRow[] Read(BinaryReader file)
        {
            int count=file.ReadByte(),remaining=Budget;
            Check(count<=Limit);
            var rows=new PlanRow[count];
            for(int i=0;i<count;i++)
            {
                var row=new PlanRow{ Revision=file.ReadInt32(),Foundation=file.ReadInt32() };
                int n=file.ReadByte();
                Check(row.Revision>=0 && row.Foundation>=0 && n>0 && n<=remaining);
                remaining-=n;
                for(int j=0;j<n;j++)
                {
                    var action=(Maneuver)file.ReadByte();
                    Check(Allowed(action) && (j==0 || action==row.Orders[0].Action));
                    row.Orders.Add(new Directive(action,file.ReadInt32(),file.ReadInt32(),file.ReadInt32()));
                }
                rows[i]=row;
            }
            return rows;
        }
    }
}
