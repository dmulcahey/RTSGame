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
        internal const int LegacyBudget=OrdersPerActor*RidgeEconomy.Capacity;
        private const int Extended=0x80, Wide=0x40;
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

        // Validate the frame before preserving an extended gesture. Its
        // target, ownership and costs can only be checked on Resume.
        private static bool Valid(Directive order,bool extended) => Allowed(order.Action) &&
            (extended ? DirectiveCodec.RidgeFrame(order,false,true) : !DirectiveCodec.Extended(order));

        // Copy synchronously while the desk owns the editable lists. The
        // helper's file writer must never enumerate a changing UI collection.
        public static byte[] Encode(IReadOnlyList<PlanRow>? rows)
        {
            if(rows==null || rows.Count==0) return new byte[]{0};
            Check(rows.Count<=Limit);
            using var buffer=new MemoryStream();
            using var writer=new BinaryWriter(buffer);
            // A high bit cannot collide with a historical row count (0..8).
            // The same encoding is used on the private save pipe and on disk.
            bool extended=false, wide=false;
            int size=0;
            foreach(var row in rows)
            {
                Check(row.Orders.Count<=EncodedOrders && row.Orders.Count<=RidgeCapacity.Command.Orders-size);
                size+=row.Orders.Count;
                wide |= row.Orders.Count>CompactOrders;
                if(size>LegacyBudget || row.Orders.Exists(DirectiveCodec.Extended)) extended=true;
            }
            writer.Write((byte)(rows.Count | (extended ? Extended : 0) | (wide ? Wide : 0)));
            int remaining=RidgeCapacity.Command.Orders;
            foreach(var row in rows)
            {
                Check(row.Revision>=0 && row.Foundation>=0 && row.Orders.Count>=1 && row.Orders.Count<=remaining);
                remaining-=row.Orders.Count;
                writer.Write(row.Revision);
                writer.Write(row.Foundation);
                // The plan selects one width for every row. Compact extended
                // rows use zero for 256, wide rows use their actual count.
                if(wide) writer.Write(checked((ushort)row.Orders.Count));
                else writer.Write((byte)(row.Orders.Count & byte.MaxValue));
                foreach(var order in row.Orders)
                {
                    Check(Valid(order,extended) && order.Action==row.Orders[0].Action);
                    DirectiveCodec.Write(writer,order,extended);
                }
            }
            return buffer.ToArray();
        }

        public static PlanRow[] Read(BinaryReader file, bool allowExtended=true)
        {
            int count=file.ReadByte();
            bool extended=(count & Extended)!=0, wide=(count & Wide)!=0, needsWide=false;
            int remaining=extended ? RidgeCapacity.Save.Orders : LegacyBudget;
            count &= ~(Extended | Wide);
            Check(count<=Limit && (!extended || allowExtended && count>0) &&
                (!wide || extended && remaining>CompactOrders));
            var rows=new PlanRow[count];
            for(int i=0;i<count;i++)
            {
                var row=new PlanRow{ Revision=file.ReadInt32(),Foundation=file.ReadInt32() };
                int n=wide ? file.ReadUInt16() : file.ReadByte();
                if(!wide && extended && n==0) n=CompactOrders;
                needsWide |= n>CompactOrders;
                Check(row.Revision>=0 && row.Foundation>=0 && n>0 && n<=remaining);
                remaining-=n;
                for(int j=0;j<n;j++)
                {
                    var order=DirectiveCodec.Read(file,extended);
                    Check(Valid(order,extended) && (j==0 || order.Action==row.Orders[0].Action));
                    row.Orders.Add(order);
                }
                rows[i]=row;
            }
            Check(needsWide==wide);
            return rows;
        }
    }
}
