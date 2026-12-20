#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Each seat keeps a different, possibly stale, terrain layer. Rebuild
        // derived geometry from the original parameters, never from current sight.
        internal sealed class Layers
        {
            private readonly MatchStream io;
            private readonly List<RidgeMap> maps = new();

            internal Layers(MatchStream stream, RidgeMap? source, bool scaled, RidgeScaleSnapshot scale)
            {
                io = stream;
                int[] values = source?.plan ?? new int[Fields];
                io.Fixed(values);
                maps.Add(source?.Survey ?? new RidgeMap(values, scaled, scale));
            }

            internal RidgeMap? Transfer(RidgeMap? layer)
            {
                // First-turn terrain on a newly constructed game is unrelated
                // to the number of buildings and supports in the saved layer.
                if (io.Reading) layer = null;
                if (!io.Flag(layer != null)) return null;
                MatchStream.Check(io.Reading || layer!.WorldScale == maps[0].WorldScale &&
                    layer.Scale.PhysicalRevision == maps[0].Scale.PhysicalRevision, "Mixed terrain scales.");
                int id = io.Reading ? 0 : maps.IndexOf(layer!);
                id = io.Number(id < 0 ? maps.Count : id);
                MatchStream.Check(id >= 0 && id <= maps.Count, "Invalid terrain reference.");
                if (id < maps.Count) return maps[id];
                var survey = maps[0];
                int open = io.Number(layer?.OpenMask ?? 0);
                int built = io.Number(layer?.BuiltMask ?? 0);
                int cable = io.Number(layer?.CableMask ?? 0);
                ulong cleared = io.Bits(layer?.ClearedMask ?? 0);
                int[]? deck = layer?.deckSites;
                if (io.Flag(deck != null))
                {
                    deck ??= new int[survey.DeckSiteCount];
                    MatchStream.Check(deck.Length == survey.DeckSiteCount, "Invalid deck count.");
                    io.Fixed(deck);
                }
                bool free = io.Flag(layer?.FreePlacement ?? false);
                var structures = free ? Sites(layer?.Structures) : null;
                var supports = free ? Sites(layer?.Supports) : null;
                if (io.Reading)
                {
                    int valid = (1 << survey.SpanCount) - 1;
                    MatchStream.Check((built & ~valid) == 0 && (open & ~built) == 0 &&
                        (built & OriginalPassages) == OriginalPassages && (cable & (~built | OriginalPassages)) == 0,
                        "Invalid bridge masks.");
                    if (survey.WorldScale && (deck != null || built != survey.BuiltMask || cleared != 0))
                    {
                        // Replay the map's own footing checks without adding
                        // stale seat obstacles or replacing stored arrays.
                        var ground = free ? survey.WithSites(Array.Empty<RidgeSite>()) : survey;
                        int n = survey.SpanCount;
                        Span<int> sites = stackalloc int[survey.SpanCount];
                        for (int i=0; i<n; ++i) sites[i] = deck == null ? survey.SpanY(i) : deck[i];
                        try
                        {
                            ground.WithWorks(open,sites,built,cleared,cable,
                                deck != null && deck.Length > n ? deck.AsSpan(n) : default);
                        }
                        catch (ArgumentException e)
                        {
                            throw new System.IO.InvalidDataException("Invalid saved bridge geometry.",e);
                        }
                    }
                    layer = new RidgeMap(survey, open, deck, built, cleared, structures, supports, cable);
                }
                maps.Add(layer!);
                return layer;
            }

            private RidgeSite[] Sites(RidgeSite[]? source)
            {
                int n = io.Count(source?.Length ?? 0, maps[0].WorldScale ? RidgeCapacity.Save.Remembered : 4*RidgeConfig.MaxBuildingsPerSide);
                // Snapshot uses identity to avoid publishing a change and
                // replanning paths when the reported sites are still empty.
                if (n == 0) return Array.Empty<RidgeSite>();
                var items = source ?? new RidgeSite[n];
                for (int i = 0; i < n; ++i)
                {
                    var site = items[i];
                    int id = io.Number(site.Id), seat = io.Number(site.Seat);
                    Hull kind = site.Kind;
                    io.Field(ref kind);
                    int x = io.Number(site.X), y = io.Number(site.Y);
                    // HalfX/Y are the enclosing world axes. Rotating those
                    // again after restoring a diagonal building expands it.
                    int halfX = io.Number(site.LocalHalfX), halfY = io.Number(site.LocalHalfY);
                    bool scaled = maps[0].WorldScale;
                    int heading = scaled ? io.Number(site.Heading) : 0;
                    if (scaled)
                    {
                        MatchStream.Check((uint)seat < Players && DirectiveCodec.Point(x,y) &&
                            halfX > 0 && halfY > 0 && halfX <= maps[0].Margin && halfY <= maps[0].Margin &&
                            DirectiveCodec.Bearing(heading), "Invalid oriented footprint.");
                    }
                    if (io.Reading) items[i] = new RidgeSite(id, seat, kind, x, y, halfX, halfY, heading, scaled, maps[0].Scale);
                }
                return items;
            }
        }
    }
}
