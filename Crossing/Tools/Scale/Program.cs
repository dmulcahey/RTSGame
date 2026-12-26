// Adapter for scale.py. All fit, foundation and clearance decisions run in
// the same pure Core resolver as a match. One invocation resolves a batch.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Crossing;

static int?[] Axes(JsonElement row, string key) =>
    row.GetProperty(key).EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? (int?)null : v.GetInt32()).ToArray();

static T? Optional<T>(JsonElement row,string key) where T : struct =>
    row.GetProperty(key).GetString() is string name ? Enum.Parse<T>(name) : null;

static RidgeSize Design(JsonElement row)
{
    var native = row.GetProperty("native");
    var size = row.GetProperty("size");
    return new RidgeSize(row.GetProperty("key").GetString()!,Optional<Side>(row,"side"),Optional<Hull>(row,"hull"),
        native[0].GetInt32(),native[1].GetInt32(),native[2].GetInt32(),
        size[0].GetInt32(),size[1].GetInt32(),size[2].GetInt32());
}

static RidgeScaleFit Fit(JsonElement row)
{
    var mm = Axes(row,"mm");
    return new RidgeScaleFit(row.GetProperty("key").GetString()!,row.GetProperty("anchor").GetString()!,
        row.GetProperty("pivot").GetString()!,Optional<RidgeFitPolicy>(row,"fit")!.Value,mm[0],mm[1],mm[2],
        row.TryGetProperty("socketY",out var offset) ? offset.GetInt32() : 0);
}

static object Component(RidgeScaleSnapshot resolved, RidgeScaleFit fit, JsonElement input)
{
    var part = new Dictionary<string,object>
    {
        ["key"] = fit.Key, ["anchor"] = fit.Anchor, ["pivot"] = fit.Pivot, ["fit"] = fit.Policy.ToString(),
        ["mm"] = new[] {fit.Width,fit.Depth,fit.Height}
    };
    if (fit.SocketY != 0)
    {
        var owner = resolved.Get(fit.Key.Split('/')[0]);
        bool city = owner.Faction == Side.Custodians;
        float height = 0;
        if (fit.Height.HasValue)
        {
            string kit = RidgeBatteryDatum.Kit(city);
            if (!input.TryGetProperty("gunBounds",out var bounds) || !bounds.TryGetProperty(kit,out var size))
                throw new ArgumentException("Missing native gun reference " + kit);
            height = size[city ? 0 : 1].GetSingle();
        }
        part["socketY"] = fit.SocketY;
        part["elevationMetres"] = RidgeBatteryDatum.Elevation(owner,fit,height);
    }
    return part;
}

static RidgeScaleEdit Edit(JsonElement row)
{
    var mm = Axes(row,"mm");
    return new RidgeScaleEdit(row.GetProperty("key").GetString()!,mm[0],mm[1],mm[2],
        row.TryGetProperty("socketY",out var offset) ? offset.GetInt32() : null);
}

static object Resolve(JsonElement input)
{
    // Validate the proposed values, including when the adapter was built
    // from an earlier catalogue. Check the widest row and wire backlog.
    var profile = input.GetProperty("capacity");
    int mobile = profile.GetProperty("mobile").GetInt32();
    int initial = profile.GetProperty("initialMobile").GetInt32();
    int orders = profile.GetProperty("command").GetProperty("orders").GetInt32();
    var save = profile.GetProperty("save");
    var wire = profile.GetProperty("wire");
    int saved = save.GetProperty("orders").GetInt32();
    int pending = wire.GetProperty("orders").GetInt32();
    var field = Enumerable.Range(0,RidgeConfig.Count).Select(RidgeConfig.WorldSetting).Single(f => f.Key == "capacity");
    if (initial < field.Min || initial > mobile || mobile * PlanRow.OrdersPerActor > orders || orders < PlanRow.LegacyBudget ||
        orders > saved || saved > PlanRow.EncodedOrders)
        throw new ArgumentException("The settings, command budget and saved plan codec are incompatible.");
    if (pending < orders + 1)
        throw new ArgumentException("The wire queue must hold the whole plan and its resume command.");
    foreach (string group in new[]{"save","wire","render"})
        if (profile.GetProperty(group).GetProperty("remembered").GetInt32() < RidgeCapacity.Remembered)
            throw new ArgumentException(group + " storage must cover remembered sites.");
    var designs = input.GetProperty("designs").EnumerateArray().Select(Design).ToArray();
    var fits = input.GetProperty("components").EnumerateArray().Select(Fit).ToArray();
    var scale = new RidgeScaleSnapshot(designs,fits,RidgeCapacity.Default);
    foreach (var kind in Enum.GetValues<Hull>())
    foreach (var side in Enum.GetValues<Side>())
    {
        bool found = scale.All.Any(s => s.Kind == kind && s.Faction == side);
        if (found != RidgeDesigns.Supports(side,kind))
            throw new ArgumentException($"Catalogue and roster disagree for {side} {kind}.");
    }
    var resolved = scale.With(input.GetProperty("edits").EnumerateArray().Select(Edit).ToArray());
    return new
    {
        physical = resolved.PhysicalRevision, presentation = resolved.PresentationRevision,
        designs = resolved.All.Select(d => new
        {
            key = d.Key, side = d.Faction?.ToString(), hull = d.Kind?.ToString(),
            native = new[] {d.SourceWidth,d.SourceDepth,d.SourceHeight},
            mm = new[] {d.Width,d.Depth,d.Height}, half = new[] {d.HalfX,d.HalfY},
            scale = new[] {d.ScaleX,d.ScaleZ,d.ScaleY}, sweep = RidgeScale.Sweep(d),
            shared = d.Kind is Hull kind ? new[] {resolved.Sweep(kind),resolved.Wall(kind),resolved.Service(kind)} : null
        }),
        components = resolved.Fits.Select(c => Component(resolved,c,input))
    };
}

try
{
    using var request = JsonDocument.Parse(Console.OpenStandardInput());
    var results = request.RootElement.EnumerateArray().Select(Resolve).ToArray();
    Console.WriteLine(JsonSerializer.Serialize(results));
    return 0;
}
catch (Exception error) when (error is ArgumentException or InvalidDataException or OverflowException or JsonException)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}
