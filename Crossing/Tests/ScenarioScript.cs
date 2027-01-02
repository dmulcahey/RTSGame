#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace Crossing
{
    // Local test runner only. Compile the complete script (including paths and
    // argument types) before opening the archive.
    internal static class ScenarioScript
    {
        internal const int Version = MatchIssue.StepsVersion;
        internal static int Assertions(string json) => Parse(json).Assertions;

        internal sealed record Mismatch(string Path, string Operator, string? Delta, object Expected, object? Actual)
        {
            internal string Describe() => Actual == null ? $"{Path} expected {Operator} {Expected}, actual unavailable" :
                $"{Path}{(Delta == null ? "" : $" - ${Delta}")} expected {Operator} {Expected}, actual {Actual}";
        }

        internal sealed record AssertionFailure(int Step, int Tick, int Seat, int Stock, int Rare, bool Paused,
            bool Ready, int Winner, Mismatch[] Mismatches);

        // Inspection binds only the opening selectors. Do not apply any
        // orders or claim the assertions passed until the case actually runs.
        internal static (int Tick, int Applied, Func<Duel, (int Seat, Dictionary<string, int> Actors)> Select)
            Opening(string json)
        {
            var script = Parse(json);
            return (script.Tick, script.Applied, game =>
            {
                var branch = new Branch(game);
                script.Steps[0](branch);
                return (branch.Perspective, branch.Actors);
            });
        }

        internal static RecordedMatch Run(string json, RecordedMatch source, Action<Duel>? observe = null)
        {
            var script = Parse(json);
            using var branch = new Branch(new RecordedMatch.WindowReader(source, script.Tick, script.Applied), observe);
            try
            {
                observe?.Invoke(branch.Game);
                foreach (var step in script.Steps)
                {
                    step(branch);
                    ++branch.Step;
                }
                return branch.Capture();
            }
            catch (Exception error)
            {
                try { error.Data["ScenarioRun"] = branch.Capture(); }
                catch (Exception capture) { error.Data["ScenarioCaptureError"] = capture.Message; }
                throw;
            }
        }

        internal static void Advance(Duel game, int[] seats)
        {
            game.ThinkSelectedControllers(seats);
            game.Step();
        }

        private static InvalidDataException Invalid(string problem) => new InvalidDataException("Scenario: " + problem);

        internal static JsonDocument Document(string json)
        {
            if (json.Length > 1_048_576) throw Invalid("script exceeds 1,048,576 characters.");
            try { return JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 12 }); }
            // Duplicate-key checking decodes property names eagerly. A lone
            // UTF-16 surrogate can fail here or later when reading a value.
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            { throw new InvalidDataException("Scenario JSON: " + ex.Message, ex); }
        }

        private static Script Parse(string json)
        {
            using var doc = Document(json);
            try { return new Script(doc.RootElement); }
            catch (InvalidOperationException ex) { throw new InvalidDataException("Scenario JSON: " + ex.Message, ex); }
        }

        private static void Fields(JsonElement obj, params string[] allowed)
        {
            if (obj.ValueKind != JsonValueKind.Object || !obj.EnumerateObject().Any()) throw Invalid("expected a nonempty object.");
            foreach (var field in obj.EnumerateObject())
                if (allowed.Length != 0 && !allowed.Contains(field.Name)) throw Invalid($"unknown field '{field.Name}'.");
        }

        private static JsonElement Need(JsonElement obj, string field) =>
            obj.TryGetProperty(field, out var value) ? value : throw Invalid($"missing '{field}'.");

        private static int Number(JsonElement e, int min = int.MinValue, int max = int.MaxValue) =>
            e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out int n) && n >= min && n <= max
                ? n : throw Invalid($"expected integer in [{min}, {max}], got {e.GetRawText()}.");

        private static string Text(JsonElement e) => e.ValueKind == JsonValueKind.String
            ? e.GetString()! : throw Invalid("expected a string.");

        private static string Name(string name) =>
            name.Length is > 0 and <= 64 && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
                ? name : throw Invalid($"invalid name '{name}'.");

        private static object Member(Type type, string name) =>
            Enum.IsDefined(type, name) ? Enum.Parse(type, name) : throw Invalid($"unknown {type.Name} '{name}'.");

        private static OrderFlags Flags(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.String) return (OrderFlags)Member(typeof(OrderFlags), Text(e));
            if (e.ValueKind != JsonValueKind.Array) throw Invalid("expected an order flag or array of names.");
            OrderFlags flags = OrderFlags.None;
            foreach (var name in e.EnumerateArray())
            {
                var flag = (OrderFlags)Member(typeof(OrderFlags), Text(name));
                if (flag == OrderFlags.None || (flags & flag) != 0) throw Invalid("invalid or duplicate order flag.");
                flags |= flag;
            }
            if (!DirectiveCodec.RequestFlags(flags)) throw Invalid("conflicting order flags.");
            return flags;
        }

        // Evaluate against fresh authorized seat facts. Resolve selectors and
        // diagnose timeouts with full views. Store IDs, never prior contacts.
        private sealed class Branch : IDisposable
        {
            internal Duel Game { get; private set; }
            private RecordedMatch.WindowReader? window;
            private MatchRecording? recording;
            private readonly Action<Duel>? observe;
            internal readonly Dictionary<string, int> Actors = new();
            internal readonly Dictionary<string, object> Saved = new();
            internal int Step, Perspective;
            private int[] ai = Array.Empty<int>();
            internal DuelView View => Game.View(Perspective);
            internal Branch(Duel game) => Game = game;
            internal Branch(RecordedMatch.WindowReader source, Action<Duel>? observe) : this(source.Game)
            {
                window = source;
                this.observe = observe;
            }

            // Reading views or waiting never discards the recording. Only an
            // explicit intervention takes ownership of the verified prefix.
            internal void Detach()
            {
                if (window == null) return;
                recording = Game.Continue(window.Capture());
                window = null;
            }

            internal void Controllers(int[] selected)
            {
                Detach();
                ai = selected;
            }

            internal RecordedMatch Capture() => window != null ? window.Capture() : recording!.Capture();
            public void Dispose() => recording?.Dispose();

            internal InvalidOperationException Failure(string detail, DuelView? observed = null, Mismatch[]? mismatches = null)
            {
                var v = observed ?? View;
                bool ready = Game.AllActiveSeatsReady;
                var actors = v.Units.Where(u => Actors.ContainsValue(u.Id)).Take(8)
                    .Select(u => $"{u.Kind}#{u.Id} {u.State} hp={u.Health} queue={u.Queued} ticks={u.QueueTicks} paid={u.PaidAlloy}");
                var failure = new InvalidOperationException($"Scenario step {Step}, tick {v.Tick}, seat {v.Seat}: {detail}. " +
                    $"Stock={v.Stock} Rare={v.Rare} Paused={v.Paused} Ready={ready} Winner={v.Winner} " +
                    string.Join(", ", actors));
                if (mismatches != null)
                    failure.Data[typeof(AssertionFailure)] = new AssertionFailure(Step, v.Tick, v.Seat, v.Stock,
                        v.Rare, v.Paused, ready, v.Winner, mismatches);
                return failure;
            }

            internal void Next(string? waiting = null)
            {
                int tick = Game.Tick;
                if (window != null)
                {
                    if (tick >= window.EndTick)
                        throw Failure($"recording ends at tick {tick}{waiting}. Provide more history or select ai for a new branch.");
                    window.Advance(tick + 1);
                    if (!ReferenceEquals(Game, window.Game))
                    {
                        Game = window.Game;
                        observe?.Invoke(Game);
                    }
                    return;
                }
                Advance(Game, ai);
                if (Game.Tick != tick + 1)
                    throw Failure($"expected tick {tick + 1}, actual {Game.Tick} (clock held){waiting}");
                if (Game.Recording == null) throw Failure("recording stopped");
            }
        }

        private delegate object? Read(Branch branch, Duel.ScenarioPoll poll);
        private delegate Mismatch? Test(Branch branch, Duel.ScenarioPoll poll);

        private sealed class Script
        {
            internal readonly int Tick, Applied;
            internal readonly List<Action<Branch>> Steps = new();
            internal int Assertions;
            private readonly HashSet<string> actors = new();
            private readonly Dictionary<string, Type> saved = new();
            // Script execution work is independent of the history storage profile.
            private int remaining = 1_000_000;
            private int highestSeat;

            internal Script(JsonElement root)
            {
                if (Number(Need(root, "version")) != Version) throw Invalid($"unsupported script version. Expected {Version}.");
                Fields(root, "version", "tick", "applied", "perspective", "ai", "actors", "steps");
                Tick = Number(Need(root, "tick"), 0);
                Applied = root.TryGetProperty("applied", out var applied) ? Number(applied, 0) : -1;
                int seat = root.TryGetProperty("perspective", out var perspective) ? Seat(perspective) : 0;
                int[]? ai = root.TryGetProperty("ai", out var controllers) ? Seats(controllers) : null;
                var select = root.TryGetProperty("actors", out var aliases) ? Select(aliases) : null;
                // Each declaration has a contiguous seat ID. Validate every
                // reference at setup, before even the first order can run.
                Steps.Add(b =>
                {
                    if (!b.Game.IsParticipantSeat(highestSeat)) throw Invalid($"seat {highestSeat} is outside the recording.");
                    b.Perspective = seat;
                    if (ai != null) b.Controllers(ai);
                    select?.Invoke(b);
                });
                var steps = Need(root, "steps");
                if (steps.ValueKind != JsonValueKind.Array) throw Invalid("steps must be an array.");
                foreach (var step in steps.EnumerateArray())
                {
                    Fields(step);
                    if (step.EnumerateObject().Count() != 1) throw Invalid("each step needs exactly one operation.");
                    var op = step.EnumerateObject().First();
                    Steps.Add(Compile(op.Name, op.Value));
                }
                if (Assertions == 0) throw Invalid("at least one assertion is required.");
            }

            private int Seat(JsonElement e) => TrackSeat(Number(e, 0, RidgeCapacity.Participants - 1));

            private int TrackSeat(int seat)
            {
                highestSeat = Math.Max(seat, highestSeat);
                return seat;
            }

            private int[] Seats(JsonElement e)
            {
                if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() > RidgeCapacity.Participants)
                    throw Invalid("ai must be an array of seats.");
                var seats = e.EnumerateArray().Select(Seat).ToArray();
                if (seats.Distinct().Count() != seats.Length) throw Invalid("duplicate AI seat.");
                return seats;
            }

            private int Budget(JsonElement e)
            {
                int ticks = Number(e, 1, remaining);
                remaining -= ticks;
                return ticks;
            }

            private Action<Branch> Compile(string op, JsonElement e)
            {
                switch (op)
                {
                    case "perspective":
                        int seat = Seat(e);
                        return b => b.Perspective = seat;
                    case "ai":
                        int[] seats = Seats(e);
                        return b => b.Controllers(seats);
                    case "actors": return Select(e);
                    case "order": return Order(e);
                    case "advance":
                        int ticks = Budget(e);
                        return b => { for (int i = 0; i < ticks; ++i) b.Next(); };
                    case "remember":
                        Fields(e);
                        var captures = new List<(string name, string path, Read read)>();
                        foreach (var item in e.EnumerateObject())
                        {
                            string key = Name(item.Name), path = Text(item.Value);
                            var (type, read) = Path(path);
                            if (!saved.TryAdd(key, type)) throw Invalid($"duplicate memory '{key}'.");
                            captures.Add((key, path, read));
                        }
                        return b =>
                        {
                            var view = new Duel.ScenarioPoll(b.Game,b.Perspective);
                            foreach (var item in captures)
                                b.Saved.Add(item.name, item.read(b, view) ?? throw b.Failure($"cannot read {item.path}"));
                        };
                    case "expect": return Expect(e, 0);
                    case "waitUntil":
                        Fields(e, "expect", "timeout");
                        return Expect(Need(e, "expect"), Budget(Need(e, "timeout")));
                    default: throw Invalid($"unknown operation '{op}'.");
                }
            }

            private Action<Branch> Select(JsonElement e)
            {
                Fields(e);
                var selectors = new List<Action<Branch, DuelView>>();
                foreach (var item in e.EnumerateObject())
                {
                    string key = Name(item.Name);
                    if (key is "view" or "count" || !actors.Add(key)) throw Invalid($"duplicate or reserved actor '{key}'.");
                    var s = item.Value;
                    Fields(s, "id", "kind", "seat", "index");
                    int? id = s.TryGetProperty("id", out var i) ? Number(i, 1) : null;
                    Hull? kind = s.TryGetProperty("kind", out var k) ? (Hull)Member(typeof(Hull), Text(k)) : null;
                    int? seat = s.TryGetProperty("seat", out var p) ? Seat(p) : null;
                    int? index = s.TryGetProperty("index", out var n) ? Number(n, 0) : null;
                    if (kind == null && id == null || id != null && index != null) throw Invalid($"invalid selector for '{key}'.");
                    selectors.Add((b, v) =>
                    {
                        var matches = v.Units.Where(u => (id == null || u.Id == id) && (kind == null || u.Kind == kind)
                            && (seat == null || u.Seat == seat)).OrderBy(u => u.Id).ToArray();
                        if (index == null ? matches.Length != 1 : index >= matches.Length)
                            throw b.Failure($"actor '{key}' expected {(index == null ? "one match" : $"index {index}")}, actual {matches.Length} matches");
                        b.Actors.Add(key, matches[index ?? 0].Id);
                    });
                }
                return b => { var v = b.View; foreach (var select in selectors) select(b, v); };
            }

            private string Memory(string reference, Type type)
            {
                if (!reference.StartsWith('$') || !saved.TryGetValue(reference[1..], out var found) || found != type)
                    throw Invalid($"expected saved {type.Name}, got '{reference}'.");
                return reference[1..];
            }

            private Func<Branch, int> Argument(JsonElement order, string key, int min=int.MinValue, int max=int.MaxValue)
            {
                if (!order.TryGetProperty(key, out var e)) return _ => 0;
                if (e.ValueKind == JsonValueKind.Number) { int n = Number(e,min,max); return _ => n; }
                string value = Text(e);
                if (actors.Contains(value)) return b => b.Actors[value];
                if (value.StartsWith("Hull.", StringComparison.Ordinal))
                {
                    int kind = (int)(Hull)Member(typeof(Hull), value[5..]);
                    return _ => kind;
                }
                string name = Memory(value, typeof(int));
                return b => (int)b.Saved[name];
            }

            private static int Rule(string key)
            {
                int index = RidgeConfig.IndexOf(key);
                return index >= 0 ? index : throw Invalid($"unknown Admin rule '{key}'.");
            }

            private Action<Branch> Order(JsonElement e)
            {
                Fields(e, "action", "seat", "unit", "x", "y", "heading", "flags", "x2", "y2");
                var action = (Maneuver)Member(typeof(Maneuver), Text(Need(e, "action")));
                int? seat = e.TryGetProperty("seat", out var p) ? Seat(p) : null;
                Func<Branch,int> unit;
                if (action is Maneuver.Tune or Maneuver.TuneFuture && e.TryGetProperty("unit", out var field) &&
                    field.ValueKind == JsonValueKind.String && Text(field).StartsWith("Rule.", StringComparison.Ordinal))
                {
                    int index = Rule(Text(field)[5..]);
                    unit = _ => index;
                }
                else unit = Argument(e, "unit");
                var x = Argument(e, "x");
                var y = Argument(e, "y");
                var heading = Argument(e,"heading",0,3599);
                var flags = e.TryGetProperty("flags",out var selected) ? Flags(selected) : OrderFlags.None;
                var anchorX = Argument(e,"x2",RidgeLayout.MinX,RidgeLayout.MaxX);
                var anchorY = Argument(e,"y2",RidgeMap.LowestY,RidgeLayout.MaxY);
                return b =>
                {
                    int issuer = seat ?? b.Perspective;
                    var order = new Directive(action, unit(b), x(b), y(b), heading(b), flags, anchorX(b), anchorY(b));
                    if (!DirectiveCodec.ValidExtension(order))
                        throw b.Failure($"invalid {action} heading, flags or secondary point for this recording");
                    b.Detach();
                    // Report the issuer's own authoritative result, never a guessed cause.
                    if (!b.Game.Apply(issuer, order, out var result))
                        throw b.Failure($"seat {issuer} {action} {order.Unit} ({order.X},{order.Y}) expected accepted, actual rejected " +
                            $"(stage {result.Stage}, reason {result.Reason})",
                            mismatches: new[] { new Mismatch($"order.{issuer}.{action}.{order.Unit}.reason", "eq", null,
                                nameof(RidgeReason.None), result.Reason.ToString()) });
                };
            }

            // Restrict reflection to public scalar data of the named report
            // types. No arbitrary object traversal, methods or private state.
            private (Type, Read) Path(string path)
            {
                const string setting = "view.Rule.";
                if (path.StartsWith(setting, StringComparison.Ordinal))
                {
                    int index = Rule(path[setting.Length..]);
                    return (typeof(int), (_, report) => report.View.Config[index]);
                }
                var parts = path.Split('.');
                if (parts.Length < 2 || parts.Length > 3) throw Invalid($"unknown path '{path}'.");
                if (parts[0] == "count" && parts.Length == 3)
                {
                    int? seat = null;
                    if (parts[1] != "*")
                    {
                        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int id) ||
                            id >= RidgeCapacity.Participants || id.ToString(CultureInfo.InvariantCulture) != parts[1])
                            throw Invalid($"unknown path '{path}'.");
                        seat = TrackSeat(id);
                    }
                    Hull? kind = parts[2] == "*" ? null : (Hull)Member(typeof(Hull), parts[2]);
                    return (typeof(int), (b, v) => seat == b.Perspective ? v.OwnCount(kind) :
                        v.View.Units.Count(u => (seat == null || u.Seat == seat) && (kind == null || u.Kind == kind)));
                }
                string key = parts[0];
                Contact? Actor(Branch b, Duel.ScenarioPoll v) => v.Actor(b.Actors[key]);
                Type owner;
                Read row;
                if (key == "view" && parts.Length == 2)
                {
                    if (parts[1] == "SeatCount") return (typeof(int), (b,_) => b.Game.SeatCount);
                    if (parts[1] == "Seat") return (typeof(int), (b,_) => b.Perspective);
                    if (parts[1] == "Tick") return (typeof(int), (b,_) => b.Game.Tick);
                    if (parts[1] == "Winner") return (typeof(int), (b,_) => b.Game.Winner);
                    if (parts[1] == "Paused") return (typeof(bool), (b,_) => b.Game.Paused);
                    if (parts[1] == nameof(DuelView.EventSerial))
                        return (typeof(long), (_, report) => report.View.EventSerial);
                    owner = typeof(DuelView);
                    row = (_, v) => v.View;
                }
                else if (actors.Contains(key))
                {
                    if (parts.Length == 2)
                    {
                        if (parts[1] == "visible") return (typeof(bool), (b, v) => Actor(b, v) != null);
                        if (parts[1] == "jobs") return (typeof(int), (b, v) => Actor(b, v)?.Jobs.Length);
                        if (parts[1] == "orders") return (typeof(int), (b, v) => Actor(b, v)?.Orders.Length);
                        owner = typeof(Contact);
                        row = Actor;
                    }
                    else if (parts[1] == "order")
                    {
                        owner = typeof(Directive);
                        row = (b, v) => Actor(b, v)?.Orders is { Length: > 0 } orders ? orders[0] : null;
                    }
                    else if (parts[1] == "lab")
                    {
                        owner = typeof(RidgeStudy);
                        row = (b, v) => Actor(b, v)?.Lab;
                    }
                    else if (parts[1] == "job")
                    {
                        owner = typeof(Job);
                        row = (b, v) => Actor(b, v)?.Jobs is { Length: > 0 } jobs ? jobs[0] : null;
                    }
                    else if (parts[1] == "detail")
                    {
                        owner = typeof(FieldDetail);
                        row = (b, v) => Actor(b, v)?.Detail;
                    }
                    else throw Invalid($"unknown actor path '{path}'.");
                }
                else throw Invalid($"unknown path '{path}'.");
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
                var field = owner.GetField(parts[^1],flags);
                // Owner-only Contact data is sparse. Keep the same scalar
                // whitelist for its public properties and inline fields.
                var property = owner == typeof(Contact) || owner == typeof(DuelView) ? owner.GetProperty(parts[^1],flags) : null;
                var type = field?.FieldType ?? property?.PropertyType ?? throw Invalid($"unknown field '{path}'.");
                object? ReadValue(object item) => field != null ? field.GetValue(item) : property!.GetValue(item);
                if (type == typeof(byte)) return (typeof(int), (b, v) => row(b, v) is object o ? (int)(byte)ReadValue(o)! : null);
                if (type != typeof(int) && type != typeof(bool) && !type.IsEnum) throw Invalid($"unsupported field '{path}'.");
                return (type, (b, v) => row(b, v) is object item ? ReadValue(item) : null);
            }

            private Func<Branch, object> Operand(JsonElement e, Type type)
            {
                if (e.ValueKind == JsonValueKind.String && Text(e).StartsWith('$'))
                {
                    string key = Memory(Text(e), type);
                    return b => b.Saved[key];
                }
                if (type == typeof(long))
                {
                    if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt64(out long serial) || serial < 0)
                        throw Invalid("expected a nonnegative 64-bit event serial.");
                    return _ => serial;
                }
                object value = type == typeof(OrderFlags) ? Flags(e) : type.IsEnum ? Member(type, Text(e)) :
                    type == typeof(int) ? Number(e) :
                    e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() :
                    throw Invalid("expected a boolean.");
                return _ => value;
            }

            private Test Condition(string path, JsonElement e)
            {
                var (type, read) = Path(path);
                string op = "eq";
                string? delta = null;
                if (e.ValueKind == JsonValueKind.Object)
                {
                    Fields(e, "eq", "ne", "gt", "lt", "ge", "le", "delta");
                    var comparisons = e.EnumerateObject().Where(p => p.Name != "delta").ToArray();
                    if (comparisons.Length != 1) throw Invalid($"expected one comparison at '{path}'.");
                    op = comparisons[0].Name;
                    if (e.TryGetProperty("delta", out var from)) delta = Memory(Text(from), typeof(int));
                    if (type != typeof(int) && (delta != null || op is not ("eq" or "ne")))
                        throw Invalid($"numeric comparison on '{path}'.");
                    e = comparisons[0].Value;
                }
                var operand = Operand(e, type);
                return (b, v) =>
                {
                    object expected = operand(b);
                    object? actual = read(b, v);
                    if (actual == null) return new Mismatch(path, op, delta, expected, null);
                    if (delta != null) actual = (long)(int)actual - (int)b.Saved[delta];
                    int cmp = type == typeof(int) ? Convert.ToInt64(actual).CompareTo((long)(int)expected) : actual.Equals(expected) ? 0 : 1;
                    bool ok = op switch { "eq" => cmp == 0, "ne" => cmp != 0, "gt" => cmp > 0,
                        "lt" => cmp < 0, "ge" => cmp >= 0, "le" => cmp <= 0, _ => throw Invalid("bad comparison.") };
                    return ok ? null : new Mismatch(path, op, delta, expected, actual);
                };
            }

            private Action<Branch> Expect(JsonElement e, int timeout)
            {
                Fields(e);
                var tests = e.EnumerateObject().Select(p => Condition(p.Name, p.Value)).ToArray();
                Assertions += tests.Length;
                return b =>
                {
                    for (int elapsed = 0; ; ++elapsed)
                    {
                        var v = new Duel.ScenarioPoll(b.Game,b.Perspective);
                        var mismatches = tests.Select(test => test(b, v)).OfType<Mismatch>().ToArray();
                        if (mismatches.Length == 0) return;
                        string diff = string.Join(", ", mismatches.Select(mismatch => mismatch.Describe()));
                        if (elapsed == timeout)
                            throw b.Failure(timeout == 0 ? diff : $"timeout after {timeout} ticks: {diff}",
                                v.View, mismatches);
                        b.Next(", waiting for " + diff);
                    }
                };
            }
        }
    }
}
