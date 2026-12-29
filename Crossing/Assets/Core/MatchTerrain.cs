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
            private readonly RidgeRoster roster;
            internal RidgeMap Survey => maps[0];

            internal Layers(MatchStream stream, RidgeMap? source, RidgeScaleSnapshot scale, RidgeRoster roster,
                RidgeMap? survey=null)
            {
                io = stream;
                this.roster = roster;
                if(survey!=null)
                {
                    MatchStream.Check(io.Reading && source==null && survey.Survey==survey &&
                        ReferenceEquals(survey.Scale,scale), "Invalid checkpoint survey source.");
                    // Share public geography only. Transfer below reconstructs
                    // every occupied, cleared, destroyed and remembered layer.
                    CheckSurvey(io,survey);
                    maps.Add(survey);
                    return;
                }
                int[] values = source?.plan ?? new int[Fields];
                io.Fixed(values);
                try { maps.Add(source?.Survey ?? new RidgeMap(values, scale)); }
                catch (ArgumentException error) when (io.Reading)
                { throw new System.IO.InvalidDataException("Invalid saved survey.",error); }
                // The same public parameters can produce different terrain.
                // Verify the generated survey before restoring any occupancy.
                SurveyIdentity(io,Survey.SurveyStamp);
            }

            private static void SurveyIdentity(MatchStream io,ulong stamp) =>
                MatchStream.Check(io.Bits(stamp)==stamp,"Generated survey changed during replay.");

            // Reading a journal header must not materialize a whole landscape.
            // Retain both identities for skipped marks and fixtures. Cold
            // restoration compares that stamp with real regenerated content.
            internal static (int[] Plan,ulong Stamp) ReadPlan(MatchStream io)
            {
                var values=new int[Fields];
                io.Fixed(values);
                try { ValidatePlan(values); }
                catch (ArgumentException error)
                { throw new System.IO.InvalidDataException("Invalid saved survey.",error); }
                return (values,io.Bits());
            }

            internal static void CheckSurvey(MatchStream io, RidgeMap survey) =>
                CheckSurvey(io,survey.plan,survey.SurveyStamp);

            internal static void CheckSurvey(MatchStream io,int[] plan,ulong stamp)
            {
                foreach (int value in plan)
                    MatchStream.Check(io.Number() == value, "Deployment survey changed during replay.");
                SurveyIdentity(io,stamp);
            }

            // A roster's immutable starting layout is derived by RidgeDeployment.
            // Later layers may reference this exact object. Register it in both
            // directions, avoiding a second copy with a different reference ID.
            internal void RegisterDeployment(RidgeMap layout)
            {
                if (layout != Survey) maps.Add(layout);
            }

            internal RidgeMap? Transfer(RidgeMap? layer,bool observed=false)
            {
                // First-turn terrain on a newly constructed game is unrelated
                // to the number of buildings and supports in the saved layer.
                if (io.Reading) layer = null;
                if (!io.Flag(layer != null)) return null;
                MatchStream.Check(io.Reading || layer!.Scale.PhysicalRevision == maps[0].Scale.PhysicalRevision, "Mixed terrain scales.");
                int id = io.Reading ? 0 : maps.IndexOf(layer!);
                id = io.Number(id < 0 ? maps.Count : id);
                MatchStream.Check(id >= 0 && id <= maps.Count, "Invalid terrain reference.");
                if (id < maps.Count) return maps[id];
                var survey = maps[0];
                int open = io.Number(layer?.OpenMask ?? 0);
                int built = io.Number(layer?.BuiltMask ?? 0);
                int cable = io.Number(layer?.CableMask ?? 0);
                ulong cleared = io.Bits(layer?.ClearedMask ?? 0);
                var cuts=TransferCuts(io,survey,layer?.Cuts.Cuts,false);
                var wrecks=TransferWreckLayer(io,survey,layer);
                int[]? deck = layer?.deckSites;
                if (io.Flag(deck != null))
                {
                    deck ??= new int[survey.DeckSiteCount];
                    MatchStream.Check(deck.Length == survey.DeckSiteCount, "Invalid deck count.");
                    io.Fixed(deck);
                }
                bool free = io.Flag(layer?.FreePlacement ?? false);
                var limits = new RidgeCapacity.SiteLimits(survey,roster.Count,roster.Paired);
                int maximum = observed ? RidgeCapacity.Save.SiteRows : limits.Live;
                Rows<RidgeSite>? structures = free ? Sites(layer?.Structures,maximum) : null;
                Rows<RidgeSite>? supports = free ? Sites(layer?.Supports,
                    roster.Paired ? roster.Count*RidgeSiting.EquipmentPerSeat : 0,equipment:true) : null;
                if (io.Reading)
                {
                    int valid = (1 << survey.SpanCount) - 1;
                    MatchStream.Check((built & ~valid) == 0 && (open & ~built) == 0 &&
                        (built & OriginalPassages) == OriginalPassages && (cable & (~built | OriginalPassages)) == 0,
                        "Invalid bridge masks.");
                    if (deck != null || built != survey.BuiltMask || cleared != 0)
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
                    layer = new RidgeMap(survey, open, deck, built, cleared, structures, supports, cable, ReadCuts(cuts)){wreckLayer=wrecks};
                }
                maps.Add(layer!);
                return layer;
            }

            private Rows<RidgeSite> Sites(Rows<RidgeSite>? source,int maximum,bool equipment=false)
            {
                int n = io.FixedRows(source?.Length ?? 0, maximum, RidgeCapacity.Save.SiteBytes);
                // Snapshot uses identity to avoid publishing a change and
                // replanning paths when the reported sites are still empty.
                if (n == 0) return default;
                var items = io.Reading ? new RidgeSite[n] : null;
                var ids = new HashSet<int>(n);
                for (int i = 0; i < n; ++i)
                {
                    var site = source?[i] ?? default;
                    int id = io.Number(site.Id), seat = io.Number(site.Seat);
                    MatchStream.Check(roster.Contains(seat) && (equipment ? id<0 : id>0) && ids.Add(id),
                        "Invalid site owner or duplicate structure.");
                    Hull kind = site.Kind;
                    io.Field(ref kind);
                    int x = io.Number(site.X), y = io.Number(site.Y);
                    // HalfX/Y are the enclosing world axes. Rotating those
                    // again after restoring a diagonal building expands it.
                    int halfX = io.Number(site.LocalHalfX), halfY = io.Number(site.LocalHalfY);
                    int heading = io.Number(site.Heading);
                    MatchStream.Check(DirectiveCodec.Point(x,y) &&
                        halfX > 0 && halfY > 0 && halfX <= maps[0].Margin && halfY <= maps[0].Margin &&
                        DirectiveCodec.Bearing(heading), "Invalid oriented footprint.");
                    if (items != null) items[i] = new RidgeSite(id, seat, kind, x, y, halfX, halfY, heading,
                        maps[0].Scale, bank:roster[seat].Bank);
                }
                return items != null ? new Rows<RidgeSite>(items) : source.GetValueOrDefault();
            }
        }
    }
}
