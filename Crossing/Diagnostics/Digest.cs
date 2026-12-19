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
    // Diagnostic assembly only. Inspect private instance fields without calling
    // game getters, generating views, advancing random streams or warming caches.
    internal static class Digest
    {
        private static readonly ConcurrentDictionary<Type,FieldInfo[]> Fields = new();

        private static bool Included(FieldInfo field)
        {
            // The spectator backlog is consumed/pruned at the viewer's cadence.
            // Compare event delivery separately. Preview and site buffers are scratch.
            if (field.DeclaringType == typeof(Duel))
                return field.Name is not ("audience" or "audienceSerial" or "gridPreview" or "siteBuffer" or
                    "clinicForecast" or "civicTeams" or "intactEdge" or "recording" or "stagedSource" or "recordedSeed");
            // Lazily derived from the survey. Include the survey, placement,
            // cleared/built masks and deck sites even when no cache was touched.
            if (field.DeclaringType == typeof(RidgeMap))
                return field.Name is not ("sourceSeed" or "coast" or "estuaryLots" or "bridgeRuns" or "convoyWalls" or
                    "shores" or "valleyCuts");
            if (field.DeclaringType?.DeclaringType == typeof(Duel) && field.DeclaringType.Name == "RidgeOpponent")
                return field.Name != "waitingCarriers";
            return true;
        }

        private static FieldInfo[] Members(Type type) => Fields.GetOrAdd(type, t =>
            t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .Where(Included).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray());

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

            foreach (var field in Members(typeof(Duel)))
            {
                object? value = field.GetValue(game);
                if (field.Name is "units" or "opponents" && value is IList entries)
                {
                    Record(field.Name + ".Count", entries.Count);
                    for (int i = 0; i < entries.Count; i++)
                    {
                        object? entry = entries[i];
                        string path = FormattableString.Invariant($"{field.Name}[{i}]");
                        if (entry == null) Record(path, null);
                        else foreach (var part in Members(entry.GetType()))
                            Record(path + "." + part.Name, part.GetValue(entry));
                    }
                }
                else Record(field.Name, value);
            }
            return result;
        }

        // Only ancestor references indicate a cycle. Reusing an immutable config
        // or reconstructing the same config must give identical value hashes.
        private sealed class Encoder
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
                var type = value.GetType();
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
                            if (item is not BattleEvent hit || tick - hit.Tick < BattleEvent.Lifetime)
                                Write(output, item, depth + 1);
                        output.Write((byte)2);
                    }
                    else
                    {
                        foreach (var field in Members(type))
                        {
                            output.Write(field.Name);
                            Write(output, field.GetValue(value), depth + 1);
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
