#nullable enable
using System;
using System.IO;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal byte[] OpponentBytes(int seat)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            OpponentState(new MatchStream(writer), seat);
            return bytes.ToArray();
        }

        internal void LoadOpponent(int seat, byte[] state)
        {
            using var reader = new BinaryReader(new MemoryStream(state,false));
            LoadOpponent(seat,new MatchStream(reader));
        }

        internal void LoadOpponent(int seat,MatchStream record)
        {
            MatchStream.Check(record.Reading && (uint)seat < opponents.Length, "Invalid opponent seat.");
            var old = opponents[seat];
            try
            {
                OpponentState(record, seat);
                MatchStream.Check(record.Exhausted, "Trailing opponent data.");
            }
            catch { opponents[seat] = old; throw; }
        }

        // A decision can update memory without submitting any orders. Snapshot
        // and recorded-decision playback both replace the whole seat controller.
        internal void OpponentState(MatchStream stream, int seat)
        {
            MatchStream.Check((uint)seat < opponents.Length, "Invalid opponent seat.");
            var opponent = opponents[seat];
            if (!stream.Flag(opponent != null))
            {
                if (stream.Reading) opponents[seat] = null;
                return;
            }
            if (stream.Reading) opponent = new RidgeOpponent();
            opponent!.Transfer(stream,layout.ResourceSlots,layout.ActivePads);
            if (stream.Reading) opponents[seat] = opponent;
        }

        private sealed partial class RidgeOpponent
        {
            internal void Transfer(MatchStream stream,int resourceSlots,int activePads)
            {
                // A larger storage ceiling must not change the recorded
                // scout memory or replay identity of a smaller survey.
                for(int i=0;i<activePads;i++) stream.Field(ref inspected[i]);
                for(int i=0;i<activePads;i++) stream.Field(ref lastOccupied[i]);
                for(int i=0;i<resourceSlots;i++) stream.Field(ref exhausted[i]);
                stream.Field(ref advancing);
                stream.Field(ref bayMarch.Host);
                stream.Field(ref bayMarch.Actor);
                stream.Field(ref bayMarch.X);
                stream.Field(ref bayMarch.Y);
                stream.Field(ref sweeping);
                stream.Field(ref observedTick);

                stream.Table(watches, watch =>
                {
                    stream.Field(ref watch.First);
                    stream.Field(ref watch.Second);
                    stream.Field(ref watch.Last);
                    stream.Field(ref watch.Heavy);
                    return watch;
                });

                (int, (int, int)) Pickup((int Node, (int X, int Y) Point) p) =>
                    (stream.Number(p.Node), stream.Point(p.Point));
                (int, int, int, int) Return((int X, int Y, int Tick, int Cargo) r) =>
                    (stream.Number(r.X), stream.Number(r.Y), stream.Number(r.Tick), stream.Number(r.Cargo));
                stream.Table(pickups, Pickup);
                stream.Table(priorPickups, Pickup);
                stream.Table(returns, Return);
                stream.Table(lastReturns, Return);
                // waitingCarriers only holds contacts within one plan. Its sole
                // reader requires a free-placement SupplyMap, and every such plan
                // clears and rebuilds it in ObserveReturns before that loop.

                // ScoutTerrain breaks ties in list order, including equal ages.
                stream.List(search, item =>
                {
                    var point = stream.Point(stream.Reading ? default : item.Point);
                    int id = stream.Number(stream.Reading ? 0 : item.BuildingId);
                    if (stream.Reading) item = new Observation(point.X, point.Y, id);
                    stream.Field(ref item.Last);
                    stream.Field(ref item.RetryAfter);
                    return item;
                });

                // Hull is a byte enum. Keep typed keys and a canonical order
                // independent of insertion history and dictionary iteration.
                int count = stream.Count(reconsider.Count, byte.MaxValue + 1);
                if(stream.Reading)
                {
                    for(int i=0;i<count;i++)
                    {
                        Hull kind=default;
                        stream.Field(ref kind);
                        MatchStream.Check(!reconsider.ContainsKey(kind), "Duplicate opponent retry.");
                        reconsider.Add(kind,stream.Number());
                    }
                }
                else if(count!=0)
                {
                    // Hull uses one byte. Its natural order is the canonical
                    // key order regardless of dictionary storage or history.
                    Span<bool> present=stackalloc bool[byte.MaxValue+1];
                    present.Clear();
                    foreach(var kind in reconsider.Keys) present[(byte)kind]=true;
                    for(int code=0;code<present.Length;code++)
                        if(present[code]) { stream.Number(code); stream.Number(reconsider[(Hull)code]); }
                }
            }
        }
    }
}
