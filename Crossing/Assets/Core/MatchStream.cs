#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Crossing
{
    // Local match archives have no connection to the seat protocol. Keep one
    // field order for both directions, independent of runtime reflection/AOT.
    internal sealed class MatchStream
    {
        private readonly BinaryReader? input;
        private readonly BinaryWriter? output;
        internal const int CollectionBudget = 8_000_000;
        private int remaining = CollectionBudget;
        // Only pending directives may spend the additional checkpoint slots.
        private const int PendingLimit = checked(RidgeCapacity.Walkers * DirectiveCodec.QueueLimit);
        private int pending;
        // Each controller decision is a separate record, including after
        // validation throws. No collection charge or rules ID crosses it.
        internal void ResetRecord()
        {
            remaining=CollectionBudget;
            pending=0;
            profiles.Clear();
            profileIds?.Clear();
        }
        internal bool Reading => input != null;
        internal bool Exhausted => input!.BaseStream.Position==input.BaseStream.Length;
        internal RidgeScaleSnapshot Scale { get; set; } = RidgeScale.Default;

        // The resolver supplies a fixed uppercase SHA-256 hex string, never
        // a file-controlled length, object graph or presentation revision.
        internal void Physical(RidgeScaleSnapshot scale)
        {
            foreach (char c in scale.PhysicalRevision)
                Check(Byte((byte)c) == c, "Incompatible physical dimensions or capacity profile.");
        }
        internal MatchStream(BinaryReader reader) => input = reader;
        internal MatchStream(BinaryWriter writer) => output = writer;

        internal static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidDataException(reason);
        }

        internal byte Byte(byte value = 0)
        {
            if (input != null) return input.ReadByte();
            output!.Write(value);
            return value;
        }

        internal bool Flag(bool value = false)
        {
            byte b = Byte(value ? (byte)1 : (byte)0);
            Check(b <= 1, "Invalid flag in match data.");
            return b == 1;
        }

        internal int Number(int value = 0)
        {
            if (input != null) return input.ReadInt32();
            output!.Write(value);
            return value;
        }

        internal ulong Bits(ulong value = 0)
        {
            if (input != null) return input.ReadUInt64();
            output!.Write(value);
            return value;
        }

        // The verified survey supplies the width, never the sender.
        // No words are stored on terrain without surveyed crossings.
        internal PassageSet Passages(int slots,PassageSet value=default)
        {
            Check((uint)slots<=RidgeMap.MaxPassages,"Invalid saved crossing count.");
            int count=PassageSet.WordCount(slots);
            if(!Reading)
            {
                Check(value.Fits(slots),"Crossing outside the saved survey.");
                for(int i=0;i<count;i++) Bits(value.Word(i));
                return value;
            }
            var source=input!.BaseStream;
            Check(!source.CanSeek || checked((long)count*sizeof(ulong))<=source.Length-source.Position,
                "Truncated crossing set.");
            using var storage=new RidgeCapacity.Scratch<ulong>(count);
            var words=storage.Items;
            try
            {
                for(int i=0;i<count;i++) words[i]=Bits();
                return PassageSet.Read(words,slots);
            }
            catch(EndOfStreamException error)
            { throw new InvalidDataException("Truncated crossing set.",error); }
            catch(ArgumentException error)
            { throw new InvalidDataException("Crossing outside the saved survey.",error); }
        }

        internal double Real(double value = 0)
        {
            if (input != null) value = input.ReadDouble();
            else output!.Write(value);
            Check(!double.IsInfinity(value) && !double.IsNaN(value), "Invalid position in match data.");
            return value;
        }

        internal int Count(int size, int limit = 200_000)
            => Count(size,limit,false);

        internal int FixedRows(int size,int limit,int rowBytes)
        {
            int count=Count(size,limit);
            if(input!=null)
            {
                var source=input.BaseStream;
                // Paged archives expose length and cursor without permitting
                // seeks. Never allocate a declared slice beyond that cursor.
                Check(rowBytes>0 && checked((long)count*rowBytes)<=source.Length-source.Position,
                    "Truncated fixed rows in match data.");
            }
            return count;
        }

        private int Count(int size,int limit,bool actorOrders)
        {
            int n = Number(size);
            int extra = actorOrders ? Math.Max(0,Duel.ExtraOrders-pending) : 0;
            Check(n >= 0 && n <= limit && n - extra <= remaining &&
                (!actorOrders || n <= PendingLimit-pending), "Invalid collection size in match data.");
            remaining -= Math.Max(0,n-extra);
            if (actorOrders) pending += n;
            return n;
        }

        internal (int X, int Y) Point((int X, int Y) p) => (Number(p.X), Number(p.Y));

        internal Directive Order(Directive order)
        {
            if (input != null) return DirectiveCodec.Read(input);
            DirectiveCodec.Write(output!, order);
            return order;
        }

        internal void Field(ref short value)
        {
            if (input != null) value = input.ReadInt16();
            else output!.Write(value);
        }

        internal void Field(ref int value)
        {
            if (input != null) value = input.ReadInt32();
            else output!.Write(value);
        }

        internal void Field(ref bool value)
        {
            if (Reading) value = Flag();
            else Flag(value);
        }

        internal void Field(ref double value)
        {
            if (Reading) value = Real();
            else Real(value);
        }

        internal void Field(ref byte value)
        {
            if (Reading) value = Byte();
            else Byte(value);
        }

        private static class EnumCode<T> where T : struct, Enum
        {
            // Actor flags and modes use byte enums but occupy four bytes in
            // the archive. Widen the underlying byte without boxing per row.
            internal static readonly bool Byte=Enum.GetUnderlyingType(typeof(T))==typeof(byte);
        }

        internal void Field<T>(ref T value) where T : struct, Enum
        {
            if (Reading)
            {
                int code = Number();
                T item = (T)Enum.ToObject(typeof(T), code);
                Check(Convert.ToInt32(item) == code && Enum.IsDefined(typeof(T), item), "Unknown state in match data.");
                value = item;
            }
            else if(EnumCode<T>.Byte)
                Number(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value,1))[0]);
            else Number(Convert.ToInt32(value));
        }

        internal void Fixed(int[] values)
        {
            for (int i = 0; i < values.Length; i++) Field(ref values[i]);
        }
        internal void Fixed(bool[] values)
        {
            for (int i = 0; i < values.Length; i++) Field(ref values[i]);
        }
        internal void Fixed(int[,] values)
        {
            for (int i = 0; i < values.GetLength(0); i++)
                for (int j = 0; j < values.GetLength(1); j++) Field(ref values[i, j]);
        }

        internal void List<T>(List<T> values, Func<T,T> transfer, int limit = 200_000)
        {
            int count = Count(values.Count, limit);
            if (Reading)
            {
                values.Clear();
                for (int i = 0; i < count; i++) values.Add(transfer(default!));
            }
            else foreach (var item in values) transfer(item);
        }

        internal void Queue<T>(Queue<T> values, Func<T,T> transfer, int limit = 200_000) =>
            Queue(values,transfer,limit,false);

        internal void Pending(Queue<Directive> values, Func<Directive,Directive> transfer, int limit) =>
            Queue(values,transfer,limit,true);

        private void Queue<T>(Queue<T> values, Func<T,T> transfer, int limit, bool actorOrders)
        {
            int count = Count(values.Count, limit, actorOrders);
            if (Reading)
            {
                values.Clear();
                for (int i = 0; i < count; i++) values.Enqueue(transfer(default!));
            }
            else foreach (var item in values) transfer(item);
        }

        internal void Table<T>(Dictionary<int,T> values, Func<T,T> transfer)
        {
            int count = Count(values.Count);
            if (Reading)
            {
                values.Clear();
                for (int i = 0; i < count; i++) values.Add(Number(), transfer(default!));
            }
            else if(count!=0)
            {
                var keys=ArrayPool<int>.Shared.Rent(count);
                try
                {
                    values.Keys.CopyTo(keys,0);
                    Array.Sort(keys,0,count);
                    for(int i=0;i<count;i++)
                    {
                        int key=keys[i];
                        Number(key);
                        transfer(values[key]);
                    }
                }
                finally { ArrayPool<int>.Shared.Return(keys,clearArray:true); }
            }
        }

        internal Stack<(int X, int Y)>? Path(Stack<(int X, int Y)>? path)
        {
            if (!Flag(path != null)) return null;
            int n = Count(path?.Count ?? 0);
            if (Reading)
            {
                var reversed = new (int, int)[n];
                for (int i = n - 1; i >= 0; --i) reversed[i] = Point(default);
                return new Stack<(int, int)>(reversed);
            }
            foreach (var point in path!) Point(point);
            return path;
        }

        private static readonly int ProfilePayloadBytes=checked(RidgeConfig.Count*sizeof(int));
        private static readonly int ProfileRowBytes=checked(sizeof(byte)+sizeof(int)+ProfilePayloadBytes);
        private readonly List<RidgeConfig> profiles = new();
        private Dictionary<RidgeConfig,int>? profileIds;

        internal RidgeConfig? Rules(RidgeConfig? rules)
        {
            if (!Flag(rules != null)) return null;
            if (!Reading) profileIds??=new Dictionary<RidgeConfig,int>();
            int id = Number(!Reading && profileIds!.TryGetValue(rules!,out int known) ? known : profiles.Count);
            if (id >= 0 && id < profiles.Count) return profiles[id];
            Check(id == profiles.Count, "Invalid rules reference.");

            // Setup, clock, actor definitions and paid tickets supply the
            // available slots. Every new ID consumes a full row in this
            // checkpoint; references and absent values consume no ID.
            Check(id < Duel.StateLimit/ProfileRowBytes, "Match rules exceed the checkpoint byte budget.");
            if(input==null)
            {
                for(int i=0;i<RidgeConfig.Count;i++) Number(rules![i]);
                profileIds!.Add(rules!,id);
            }
            else
            {
                var source=input.BaseStream;
                Check(!source.CanSeek || ProfilePayloadBytes<=source.Length-source.Position, "Truncated rules in match data.");
                var values=new int[RidgeConfig.Count];
                Fixed(values);
                Check(RidgeConfig.TryCreate(values, out var imported), "Invalid match rules.");
                if (Scale.Profile != RidgeCapacity.Default)
                    Check(Scale.Profile.Settings(imported).Equals(imported), "Match rules exceed the capacity profile.");
                rules = imported;
            }
            profiles.Add(rules!);
            return rules;
        }
    }
}
