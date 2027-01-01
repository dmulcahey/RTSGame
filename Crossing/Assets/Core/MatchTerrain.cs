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
            internal RidgeMap Survey { get; }

            internal Layers(MatchStream stream, RidgeMap? source, RidgeScaleSnapshot scale, RidgeRoster roster,
                RidgeMap? survey=null)
            {
                io = stream;
                this.roster = roster;
                if(io.Reading)
                {
                    Survey=new Origin(io,survey).Restore(scale,survey);
                    return;
                }
                Survey=source ?? throw new ArgumentNullException(nameof(source));
                MatchStream.Check(Survey.HasPrivateDeposits,"A player report cannot create a checkpoint.");
                io.Fixed(Survey.plan);
                io.Bits(Survey.SurveyStamp);
                int count=DepositCount(io,Survey.SiteTotal);
                for(int id=0;id<count;id++)
                {
                    var site=Survey.Site(id);
                    Deposit(io,id,site.X,site.Y,Survey.DepositYield(id));
                }
            }

            // A retained knowledge mark must not pin an occupied map,
            // route indexes or visibility buffers from an earlier seek.
            // These arrays are immutable. Charge their full size even
            // when several marks share a single recorded origin.
            internal readonly struct KnowledgeOrigin
            {
                private readonly int[] fields;
                private readonly ulong stamp;
                private readonly string revision;
                private readonly (int Seat,int Type,int X,int Y)[] sites;
                private readonly ushort[] yields;

                internal KnowledgeOrigin(RidgeMap source)
                {
                    fields=source.plan;
                    stamp=source.SurveyStamp;
                    revision=source.Scale.PhysicalRevision;
                    sites=source.resources.Sites;
                    yields=source.resources.Yields ??
                        throw new InvalidOperationException("A player report cannot supply knowledge history.");
                }

                internal long Bytes=>4L*IntPtr.Size+sizeof(ulong)+4L*24+2L*revision.Length+
                    sizeof(int)*(long)fields.Length+(4*sizeof(int)+sizeof(ushort))*(long)sites.Length;

                internal bool Matches(RidgeMap target)=>target.HasPrivateDeposits &&
                    stamp==target.SurveyStamp && revision==target.Scale.PhysicalRevision &&
                    fields.AsSpan().SequenceEqual(target.plan) &&
                    sites.AsSpan().SequenceEqual(target.resources.Sites) &&
                    yields.AsSpan().SequenceEqual(target.resources.Yields);
            }

            // Host recovery only. Record the realized rows, never random
            // generator state. Deposit IDs are stable and coordinates are mm.
            private static int DepositCount(MatchStream io,int count=0)
            {
                MatchStream.Check(io.Number(DepositVersion)==DepositVersion,"Incompatible private deposit version.");
                int n=io.FixedRows(count,RidgeLayout.MaxSites,4*sizeof(int));
                MatchStream.Check(n>0,"Missing private deposits.");
                return n;
            }

            private static (int X,int Y,ushort Yield) Deposit(MatchStream io,int id,int x=0,int y=0,ushort code=0)
            {
                MatchStream.Check(io.Number(id)==id,"Invalid private deposit identity.");
                x=io.Number(x);
                y=io.Number(y);
                int value=io.Number(code);
                MatchStream.Check(DirectiveCodec.Point(x,y) && (uint)value<=ushort.MaxValue,
                    "Invalid private deposit position or yield.");
                return (x,y,(ushort)value);
            }

            // Check skipped checkpoints and fixture inputs against the entire
            // opening without rebuilding the landscape for every journal mark.
            internal sealed class Origin
            {
                private readonly int[] values=new int[Fields];
                private readonly ulong stamp;
                private readonly (int Id,int X,int Y)[] rows;
                private readonly ushort[] yields;

                internal Origin(MatchStream io,RidgeMap? prior=null)
                {
                    io.Fixed(values);
                    if(prior!=null)
                        MatchStream.Check(prior.HasPrivateDeposits && values.AsSpan().SequenceEqual(prior.plan),
                            "Deployment survey changed during replay.");
                    try { ValidatePlan(values); }
                    catch(ArgumentException error)
                    { throw new System.IO.InvalidDataException("Invalid saved survey.",error); }
                    stamp=io.Bits();
                    int count=DepositCount(io);
                    rows=new (int,int,int)[count];
                    yields=new ushort[count];
                    for(int id=0;id<count;id++)
                    {
                        var row=Deposit(io,id);
                        rows[id]=(id,row.X,row.Y);
                        yields[id]=row.Yield;
                    }
                }

                internal void Check(MatchStream io)
                {
                    foreach(int value in values)
                        MatchStream.Check(io.Number()==value,"Deployment survey changed during replay.");
                    MatchStream.Check(io.Bits()==stamp,"Generated survey changed during replay.");
                    MatchStream.Check(DepositCount(io)==rows.Length,"Private deposit count changed during replay.");
                    foreach(var row in rows)
                        MatchStream.Check(Deposit(io,row.Id)==(row.X,row.Y,yields[row.Id]),
                            "Private deposits changed during replay.");
                }

                // A private origin carries no source seed. For a repeat, bind
                // the decoded rows to the exact generated survey supplied by
                // the caller so subsequent live recordings retain their seed.
                internal RidgeMap RestoreOpening(RidgeMap survey)
                {
                    MatchStream.Check(survey.DepositProposal && values.AsSpan().SequenceEqual(survey.plan),
                        "Private opening does not match the requested survey.");
                    return Restore(survey.Scale, survey, null);
                }

                internal RidgeMap Restore(RidgeScaleSnapshot scale,RidgeMap? prior=null) =>
                    Restore(scale,prior?.Survey,prior);

                private RidgeMap Restore(RidgeScaleSnapshot scale,RidgeMap? survey,RidgeMap? prior)
                {
                    // A warm cursor may share the verified public geography.
                    // Occupants, cuts, reports and private rows come from disk.
                    MatchStream.Check(prior==null || ReferenceEquals(prior.Scale,scale),
                        "Invalid checkpoint survey source.");
                    try
                    {
                        var ground=survey ?? new RidgeMap(values,scale);
                        MatchStream.Check(ground.SurveyStamp==stamp,"Generated survey changed during replay.");
                        var map=ground.WithDeposits(rows,true,yields);
                        MatchStream.Check(map.HasPrivateDeposits && (prior==null || map.SameDeposits(prior)),
                            "Private deposits changed during replay.");
                        return map;
                    }
                    catch(ArgumentException error)
                    { throw new System.IO.InvalidDataException("Invalid saved survey or private deposits.",error); }
                }
            }

            // A roster's immutable starting layout is derived by RidgeDeployment.
            // Later layers may reference this exact object. Register it in both
            // directions, avoiding a second copy with a different reference ID.
            internal void RegisterDeployment(RidgeMap layout)
            {
                maps.Add(layout);
            }

            internal RidgeMap? Transfer(RidgeMap? layer,bool observed=false,RidgeConfig? activeRules=null)
            {
                // First-turn terrain on a newly constructed game is unrelated
                // to the number of buildings and supports in the saved layer.
                if (io.Reading) layer = null;
                if (!io.Flag(layer != null)) return null;
                MatchStream.Check(io.Reading || layer!.SameSurvey(Survey) && layer.SameDeposits(Survey),
                    "Mixed terrain or private deposit layers.");
                int id = io.Reading ? 0 : maps.IndexOf(layer!);
                id = io.Number(id < 0 ? maps.Count : id);
                MatchStream.Check(id >= 0 && id <= maps.Count, "Invalid terrain reference.");
                if (id < maps.Count) return maps[id];
                var survey = Survey;
                var open=io.Passages(survey.SpanCount,layer?.OpenMask ?? default);
                var built=io.Passages(survey.SpanCount,layer?.BuiltMask ?? default);
                var cable=io.Passages(survey.SpanCount,layer?.CableMask ?? default);
                // Public footings survive a breach. Only installed field
                // spans can carry cable, and no bit names an unsurveyed site.
                MatchStream.Check(open.IsSubsetOf(built) && survey.PublicMask.IsSubsetOf(built) &&
                    cable.IsSubsetOf(built) && !cable.Overlaps(survey.PublicMask),"Invalid bridge masks.");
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
                    if (deck != null || built != survey.BuiltMask || cleared != 0)
                    {
                        // Replay the map's own footing checks without adding
                        // stale seat obstacles or replacing stored arrays.
                        var ground = free ? survey.WithSites(Array.Empty<RidgeSite>()) : survey;
                        int n = survey.SpanCount;
                        // An unchanged skew span has two distinct surveyed
                        // endpoints even when there is no installed deck array.
                        using var scratch=new RidgeCapacity.Scratch<int>(survey.DeckSiteCount);
                        var ends=scratch.Items;
                        if(deck!=null) deck.AsSpan().CopyTo(ends);
                        else for(int i=0;i<n;i++)
                        {
                            ends[i]=survey.Spans[i].Y;
                            ends[n+i]=survey.Spans[i].TY;
                        }
                        try
                        {
                            ground.WithWorks(open,ends.Slice(0,n),built,cleared,cable,ends.Slice(n));
                        }
                        catch (ArgumentException e)
                        {
                            throw new System.IO.InvalidDataException("Invalid saved bridge geometry.",e);
                        }
                    }
                    layer = new RidgeMap(survey, open, deck, built, cleared, structures, supports, cable, ReadCuts(cuts)){wreckLayer=wrecks};
                    // Restore activity before registration so a wreck layer
                    // sharing this terrain still resolves to the same object.
                    if(activeRules!=null) layer=layer.WithActiveDeposits(activeRules);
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
                        halfX > 0 && halfY > 0 && halfX <= Survey.Margin && halfY <= Survey.Margin &&
                        DirectiveCodec.Bearing(heading), "Invalid oriented footprint.");
                    if (items != null) items[i] = new RidgeSite(id, seat, kind, x, y, halfX, halfY, heading,
                        Survey.Scale);
                }
                return items != null ? new Rows<RidgeSite>(items) : source.GetValueOrDefault();
            }
        }
    }
}
