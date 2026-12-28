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
        public const int Limit=8, OrdersPerActor=2;
        internal const int CompactOrders = byte.MaxValue+1, EncodedOrders = ushort.MaxValue;
        // Use a distinct marker even for plain orders. A previous extended
        // plan also used full-size directives, but had different admission.
        private const int Format=0x20, Wide=0x40;
        internal const int MaximumBytes=1+Limit*(2*sizeof(int)+sizeof(ushort))+RidgeCapacity.Save.Orders*DirectiveCodec.Size;
        public readonly List<Directive> Orders=new List<Directive>();
        public int Revision, Foundation;

        public static bool Allowed(Maneuver action) => action<=RidgeStanding.Last &&
            action is not (Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture or Maneuver.Step or
                Maneuver.Pause or Maneuver.FoundHome or Maneuver.Commit or Maneuver.Concede);

        private static void Check(bool ok)
        {
            if(!ok) throw new InvalidDataException("Invalid private plan.");
        }

        // Only Resume can check the target, ownership and cost.
        private static bool Valid(Directive order) =>
            Allowed(order.Action) && DirectiveCodec.RidgeFrame(order,false);

        // Copy synchronously while the desk owns the editable lists. The
        // helper's file writer must never enumerate a changing UI collection.
        public static byte[] Encode(IReadOnlyList<PlanRow>? rows)
        {
            if(rows==null || rows.Count==0) return new byte[]{0};
            Check(rows.Count<=Limit);
            using var buffer=new MemoryStream();
            using var writer=new BinaryWriter(buffer);
            // Use one directive layout on the private save pipe and on disk.
            bool wide=false;
            int size=0;
            foreach(var row in rows)
            {
                Check(row.Orders.Count<=EncodedOrders && row.Orders.Count<=RidgeCapacity.Command.Orders-size);
                size+=row.Orders.Count;
                wide |= row.Orders.Count>CompactOrders;
            }
            writer.Write((byte)(rows.Count | Format | (wide ? Wide : 0)));
            int remaining=RidgeCapacity.Command.Orders;
            foreach(var row in rows)
            {
                Check(row.Revision>=0 && row.Foundation>=0 && row.Orders.Count>=1 && row.Orders.Count<=remaining);
                remaining-=row.Orders.Count;
                writer.Write(row.Revision);
                writer.Write(row.Foundation);
                // The plan selects one width for every row. Compact
                // rows use zero for 256, wide rows use their actual count.
                if(wide) writer.Write(checked((ushort)row.Orders.Count));
                else writer.Write((byte)(row.Orders.Count & byte.MaxValue));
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
            int count=file.ReadByte();
            if(count==0) return Array.Empty<PlanRow>();
            Check((count & Format)!=0);
            bool wide=(count & Wide)!=0, needsWide=false;
            int remaining=RidgeCapacity.Save.Orders;
            count &= ~(Format | Wide);
            Check(count>=1 && count<=Limit && (!wide || remaining>CompactOrders));
            var rows=new PlanRow[count];
            for(int i=0;i<count;i++)
            {
                var row=new PlanRow{ Revision=file.ReadInt32(),Foundation=file.ReadInt32() };
                int n=wide ? file.ReadUInt16() : file.ReadByte();
                if(!wide && n==0) n=CompactOrders;
                needsWide |= n>CompactOrders;
                Check(row.Revision>=0 && row.Foundation>=0 && n>0 && n<=remaining);
                remaining-=n;
                for(int j=0;j<n;j++)
                {
                    var order=DirectiveCodec.Read(file);
                    Check(Valid(order) && (j==0 || order.Action==row.Orders[0].Action));
                    row.Orders.Add(order);
                }
                rows[i]=row;
            }
            Check(needsWide==wide);
            return rows;
        }
    }
}
