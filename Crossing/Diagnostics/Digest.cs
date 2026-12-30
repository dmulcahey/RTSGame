#nullable enable
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // The digest visits live map storage. Pickup rows, district indexes
        // and working faces can all be rebuilt from the stored ground.
        internal static bool IsDigestCache(FieldInfo field) =>
            (field.DeclaringType==typeof(SurveyResources) && field.Name==nameof(SurveyResources.Pickups) &&
                field.FieldType==typeof((int,int)[])) ||
            (field.DeclaringType==typeof(RidgeMap) &&
                ((field.Name==nameof(woodCut) && field.FieldType==typeof(WoodCut)) ||
                 (field.Name==nameof(districts) && field.FieldType==typeof(DryDistricts))));
    }

    public sealed partial class Duel
    {
        // The save writer reads one hot and one cold row per actor. Recover
        // those same logical fields at every depth, including detached donors
        // and guests. Never walk a live column owner, cache or Room backlink.
        internal readonly struct DigestRow
        {
            private const BindingFlags Local=BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            private static readonly ConcurrentDictionary<Type,FieldInfo[]> Cache=new();
            private readonly object source;
            private readonly object? hot, cold;
            internal readonly FieldInfo[] Fields;

            internal DigestRow(object source)
            {
                this.source=source;
                Fields=Cache.GetOrAdd(source.GetType(),Describe);
                hot=cold=null;
                if(source is Unit actor)
                {
                    hot=actor.ArchiveRow();
                    cold=actor.ArchiveReport();
                }
            }

            internal static string Name(FieldInfo field) =>
                field.DeclaringType==typeof(Unit) && field.Name=="training" ? nameof(Unit.Training) : field.Name;

            // Route.GetEnumerator delegates to the exact stack written by
            // Route.Transfer. Keep the stack's archive identity and consume
            // that enumerator directly, without copying or following its owner.
            internal static Type ArchiveType(object value) =>
                value is Unit.Route ? typeof(Stack<(int X,int Y)>) : value.GetType();

            private static FieldInfo[] Describe(Type type)
            {
                IEnumerable<FieldInfo> fields=type.GetFields(Local);
                if(type==typeof(Unit))
                    fields=fields.Where(f=>f.FieldType!=typeof(Unit.ReportValues))
                        .Concat(typeof(ValuesRow).GetFields(Local))
                        .Concat(typeof(Unit.ReportValues).GetFields(Local));
                bool Included(FieldInfo f)
                {
                    if(type==typeof(Duel) && f.Name is "audience" or "audienceSerial") return false;
                    if(RidgeMap.IsDigestCache(f)) return false;
                    // Rebuilt alongside siteBuffer from authorized equipment before each read.
                    if(f.DeclaringType==typeof(Duel) && f.Name==nameof(supportBuffer) &&
                        f.FieldType==typeof(List<RidgeSite>)) return false;
                    // Include the installed profile just once at the map.
                    if(type==typeof(RidgeMap) && f.Name=="<Scale>k__BackingField") return true;
                    return !MatchSchema.Derived(type,f.Name);
                }
                return fields.Where(Included).OrderBy(Name,StringComparer.Ordinal).ToArray();
            }

            internal object? Read(FieldInfo field)
            {
                var value=field.GetValue(field.DeclaringType==typeof(ValuesRow) ? hot :
                    field.DeclaringType==typeof(Unit.ReportValues) ? cold : source);
                // The codec writes the ordered legs. The actor backlink and
                // inspection token belong to the live queue's implementation.
                if(value is Unit.PendingOrders orders) return orders.ToArray();
                if(source is not Duel game) return value;
                // Follow the recorded identity. Paired games retain their occupied
                // pads even when the founding rehearsal has gone away. A custom
                // roster retains each founder's exact ordered start.
                if(field.Name=="<Deployment>k__BackingField" && field.FieldType==typeof(RidgeDeployment))
                {
                    if(game.Participants.Paired) return game.StartDraw;
                    var roster=game.Deployment ?? throw new InvalidDataException("Missing roster deployment");
                    var starts=new RidgeStart[game.SeatCount];
                    for(int seat=0;seat<starts.Length;seat++) starts[seat]=roster[seat];
                    return starts;
                }
                if(value is BattleHistory[] streams)
                    return streams.Select(h=>new Queue<BattleEvent>(h.ToArray())).ToArray();
                if(value!=null) return value;
                // Saving initializes these arrays to their all-clear values.
                // Describe that same state without touching the match.
                return field.Name switch
                {
                    nameof(Duel.bridgeDamage) or nameof(Duel.bridgeVolley) or nameof(Duel.bridgeFalls) => new int[game.PassageCapacity],
                    nameof(Duel.history) => new RidgePassage?[game.SeatCount,game.PassageCapacity],
                    _ => null
                };
            }
        }
    }

    // Diagnostic assembly only. Capture without generating views, advancing
    // random streams or warming game caches.
    internal static class Digest
    {
        internal static SortedDictionary<string,string> Capture(Duel game)
        {
            var result = new SortedDictionary<string,string>(StringComparer.Ordinal);
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8);
            var state = new Encoder(game.Tick);
            void Record(string path, object? value)
            {
                stream.SetLength(0);
                state.Write(writer, value, 0);
                result.Add(path, Convert.ToHexString(SHA256.HashData(
                    stream.GetBuffer().AsSpan(0, checked((int)stream.Length)))));
            }

            var world=new Duel.DigestRow(game);
            foreach (var field in world.Fields)
            {
                object? value = world.Read(field);
                // Use the roster's authoritative order without visiting the
                // optional by-ID index or depending on its scan threshold.
                if (field.Name is "units" or "opponents" && value is IReadOnlyList<object?> entries)
                {
                    Record(field.Name + ".Count", entries.Count);
                    for (int i = 0; i < entries.Count; i++)
                    {
                        object? entry = entries[i];
                        string path = FormattableString.Invariant($"{field.Name}[{i}]");
                        if (entry == null) Record(path, null);
                        else
                        {
                            var row=new Duel.DigestRow(entry);
                            foreach (var part in row.Fields)
                                Record(path + "." + Duel.DigestRow.Name(part), row.Read(part));
                        }
                    }
                }
                else Record(field.Name, value);
            }
            return result;
        }

        // Only ancestor references indicate a cycle. Reusing an immutable config
        // or reconstructing the same config must give identical value hashes.
        internal sealed class Encoder
        {
            private readonly Dictionary<object,int> ancestors = new(ReferenceEqualityComparer.Instance);
            private readonly int tick;
            internal Encoder(int tick) => this.tick = tick;
            private int remaining = 5_000_000;

            internal void Write(BinaryWriter output, object? value, int depth)
            {
                if (--remaining < 0 || depth > 64)
                    throw new InvalidDataException("Checkpoint traversal bound exceeded");
                if (value == null) { output.Write((byte)0); return; }
                // MatchSchema defines only this immutable wrapper as an
                // ordered array. Keep its array identity, rank and length.
                if (value is RidgeMap.Rows<RidgeSite> sites) value=sites.Span.ToArray();
                // MatchTerrain and the seat codec persist the ordered completed
                // stations. Strips, tile ranges and the width lookup derive from them.
                if (value is RidgeMap.CutLayer layer) value=layer.Cuts;
                var type = Duel.DigestRow.ArchiveType(value);
                output.Write((byte)1);
                output.Write(type.FullName ?? type.Name);
                switch (value)
                {
                    case int n: output.Write(n); return;
                    case uint n: output.Write(n); return;
                    case long n: output.Write(n); return;
                    case ulong n: output.Write(n); return;
                    case short n: output.Write(n); return;
                    case ushort n: output.Write(n); return;
                    case byte n: output.Write(n); return;
                    case sbyte n: output.Write(n); return;
                    case double n: output.Write(n); return;
                    case float n: output.Write(n); return;
                    case bool flag: output.Write(flag); return;
                    case string text: output.Write(text); return;
                    case RidgeScaleSnapshot profile:
                        // Immutable identities cover capacity, authored dimensions
                        // and presentation fits. No dictionary order enters here.
                        output.Write(profile.PhysicalRevision);
                        output.Write(profile.PresentationRevision);
                        return;
                    case Enum code: output.Write(code.ToString("D")); return;
                    case Delegate _: throw new InvalidDataException("Unexpected callable in Duel state");
                }

                if (ancestors.TryGetValue(value, out int level)) { output.Write(level); return; }
                output.Write(-1);
                if (!type.IsValueType) ancestors.Add(value, depth);
                try
                {
                    if (value is Array array)
                    {
                        for (int i = 0; i < array.Rank; i++)
                        {
                            output.Write(array.GetLowerBound(i));
                            output.Write(array.GetLength(i));
                        }
                    }
                    if (value is IDictionary dictionary)
                    {
                        // Preserve the key type for lookups, including the Hull retry table.
                        static int Code(object key) => key switch
                        {
                            int id => id, Hull kind => (int)kind,
                            _ => throw new InvalidDataException("Unsupported table key " + key.GetType())
                        };
                        output.Write(dictionary.Count);
                        foreach (object key in dictionary.Keys.Cast<object>().OrderBy(Code))
                        {
                            output.Write(Code(key));
                            Write(output, dictionary[key], depth + 1);
                        }
                    }
                    else if (value is IEnumerable items)
                    {
                        // Fail closed on new unordered containers. Never hash a
                        // hash set's iteration order or its backing buckets.
                        if (value is not IList && !(type.IsGenericType &&
                            (type.GetGenericTypeDefinition() == typeof(Queue<>) ||
                             type.GetGenericTypeDefinition() == typeof(Stack<>))))
                            throw new InvalidDataException("Unsupported collection " + type);
                        foreach (object? item in items)
                            if (item is not BattleEvent hit || tick - hit.Tick < BattleEvent.RetentionTicks)
                                Write(output, item, depth + 1);
                        output.Write((byte)2);
                    }
                    else
                    {
                        var row=new Duel.DigestRow(value);
                        foreach (var field in row.Fields)
                        {
                            output.Write(Duel.DigestRow.Name(field));
                            Write(output, row.Read(field), depth + 1);
                        }
                    }
                }
                finally
                {
                    if (!type.IsValueType) ancestors.Remove(value);
                }
            }
        }
    }
}
