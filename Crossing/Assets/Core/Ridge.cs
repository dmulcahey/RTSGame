#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // Optional simulator diagnostics. The observer receives only the actor
    // and the decision, never an obstacle, location or hidden seat report.
    internal enum RidgeRouteSignal
    {
        DestinationInvalid, DestinationOccupied, Cached, Planned, Failed,
        PassageChecked, PassageInvalidated, SiteInvalidated,
        RetryDeferred, RetryPlanned, RetryFailed, SearchIncomplete
    }

    // Keep the match reference inside the authorized query. A preview
    // uses identical geometry and cannot borrow the match's route tables.
    internal readonly partial struct RuleQuery
    {
        internal Stack<(int X,int Y)>? WorkerRoute(RidgeMap map,Contact crew,int x,int y) =>
            Duel.FieldRoute(crew.X,crew.Y,x,y,map,game:game);
    }

    public sealed partial class Duel
    {
        internal event Action<int,RidgeRouteSignal>? RouteObserved;

        private bool RouteResult(Unit u,RidgeRouteSignal result,bool accepted)
        {
            RouteObserved?.Invoke(u.Id,result);
            return accepted;
        }

        // Authoritative millimetres. The clearance allowance covers rounding
        // both centres into the integer coordinates used by the client.
        private const int LeadGap = 1322, WalkerGap = 1702, MixedGap = 2102;
        private int searches;

        private int Gap(Unit a, Unit b) => Scale.Gap(a.Kind, b.Kind);
        public static int Gap(Hull a, Hull b) => Gap(a,b,RidgeScale.Default);
        // Preserve the existing centre-spacing policy for readers that do
        // not use a movement sweep. Only the resolved turning radii vary.
        internal static int Gap(Hull a, Hull b, RidgeScaleSnapshot scale) =>
            RidgeStats.Marine(a) && RidgeStats.Marine(b) ? RidgeFleet.Separation :
            RidgeConvoy.Large(a) || RidgeConvoy.Large(b) ? scale.Radius(a) + scale.Radius(b) :
            a == Hull.Lead && b == Hull.Lead ? LeadGap :
            a == Hull.Lead || b == Hull.Lead ? MixedGap : WalkerGap;

        private static void RidgeStop(Unit u)
        {
            u.Path?.Clear();
            u.TargetX = u.MapX;
            u.TargetY = u.MapY;
            u.Retry = u.Stalled = u.AvoidId = u.Turn = 0;
        }

        // The order result depends only on known terrain. A failed replacement
        // leaves the old path intact. Repeated orders must not cancel avoidance.
        private bool RidgeRoute(Unit u, int x, int y) => RidgeRoute(u,x,y,out _);

        private bool RidgeRoute(Unit u, int x, int y, out bool incomplete)
        {
            incomplete=false;
            if (RidgeStats.Marine(u.Kind)) return SeaRoute(u,x,y);
            var known = TravelFor(u.Seat);
            if (u.Speed <= 0 || !known.Contains(x,y) ||
                !RidgeConvoy.Large(u.Kind) && !DestinationFits(known,u,x,y))
                return RouteResult(u,RidgeRouteSignal.DestinationInvalid,false);
            if (u.TargetX == x && u.TargetY == y && (u.Path?.Count > 0 || Distance2(u, x, y) < .000001))
                return RouteResult(u,RidgeRouteSignal.Cached,true);
            if(!Navigation.Marches.Install(this,u.Id,x,y,out var result))
            {
                // Only an ordinary land leg can go straight
                // into the actor's inline goal. Keep lane composition and
                // chassis alignment on their existing planning paths.
                var map=PassagePlan(u,u.X,u.Y);
                var leg=FieldLeg(u.X,u.Y,x,y,map,u.Kind,this,
                    heading:RidgeConvoy.Large(u.Kind) ? TravelHeading(u) : -1);
                if(leg.Direct is { } point) u.SetPreparedPath(stackalloc (int,int)[1] { point });
                else if(leg.Path!=null) u.SetPath(leg.Path);
                result=leg.Resolution;
            }
            if(result!=Battlefield.RouteResolution.Found)
            {
                incomplete=result==Battlefield.RouteResolution.Incomplete;
                return RouteResult(u,incomplete ? RidgeRouteSignal.SearchIncomplete : RidgeRouteSignal.Failed,false);
            }
            u.TargetX = x;
            u.TargetY = y;
            u.Retry = u.Stalled = u.AvoidId = u.Turn = 0;
            return RouteResult(u,RidgeRouteSignal.Planned,true);
        }

        private bool DestinationFits(RidgeMap known,Unit actor,int x,int y)
        {
            var kind=actor.Kind;
            if(Phase!=RidgePhase.Command) return RidgeConvoy.Fits(known,kind,x,y);
            return Navigation.Marches.DestinationFits(known,actor.Seat,kind,x,y);
        }

        // Hints can be missing, stale or refused. Only the normal command
        // path owns validation, application, observations and recording.
        // Borrow either the planner's proposals or a bounded run of journal
        // entries. Never allocate an orders array from an archive count.
        internal readonly ref struct MarchHints
        {
            private readonly ReadOnlySpan<Directive> planned;
            private readonly MatchInputs issued;
            private readonly MarchPlan revised;
            internal MarchHints(ReadOnlySpan<Directive> rows) { planned=rows; issued=default; revised=default; }
            internal MarchHints(MatchInputs rows) { issued=rows; planned=default; revised=default; }
            internal MarchHints(MarchPlan plan) { revised=plan; planned=default; issued=default; }
            internal int Length => !planned.IsEmpty ? planned.Length : !issued.IsEmpty ? issued.Length : revised.Count;
            internal Directive this[int index] => !planned.IsEmpty ? planned[index] :
                !issued.IsEmpty ? issued[index].Order : revised[index];
        }

        internal void BeginPreparedMarch(int seat,ReadOnlySpan<Directive> hints) =>
            Navigation.Marches.Begin(this,seat,new MarchHints(hints));
        internal void BeginPreparedMarch(int seat,MatchInputs hints) =>
            Navigation.Marches.Begin(this,seat,new MarchHints(hints));
        internal void BeginPreparedMarch(int seat,MarchPlan plan)
        {
            MatchStream.Check(plan.Count<=units.Count,"Scout plan exceeds the current roster.");
            // This sparse block is archive input. Bound scratch by the live
            // roster and reject foreign or repeated hints before leasing it.
            var seen=new HashSet<int>();
            for(int i=0;i<plan.Count;i++)
            {
                var scout=Find(plan[i].Unit);
                MatchStream.Check(scout!=null && scout.Seat==seat && PlansScoutMarch(scout.Kind) &&
                    scout.Health>0 && seen.Add(scout.Id),"Invalid scout plan actor.");
            }
            Navigation.Marches.Begin(this,seat,new MarchHints(plan));
        }
        internal void EndPreparedMarch() => Navigation.Marches.End();

#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
        public struct MarchWork
        {
            public long EndpointTests,EndpointHits,PreparedFits;
            public long GoalTests,GoalHits,ApproachTests,ApproachHits,Disconnected;
            public long Hints,Groups,Prepared,Guides,Guided,Scans,ReverseRows,Turns,Used,Stale;
            // Prepared includes negative answers. NoPath is the subset
            // with zero turns, distinct from an unprepared overflow.
            public long Scheduled,Retries,Overflows,NoPath,Aliases,Refills,Stored;
            public long PortalTests,PortalArcs,CrossTile,PortalOverflow,LandmarkEdges,LandmarkHits;
            public long PortalProbes,PortalEvictions,UnsharedGroups;
            public long SharedTileBuilds,ReverseTileBounds;
            public long GuideSaves,GuideLoads,GuideCopyRows;
            public long SharedGoals,SharedBuilds,SharedReuses,SharedRepairs,SharedSamples;
            public long Invalidated,SharedSeeds,SharedEdges,SharedRelaxed;
            public int Peak;
        }
        public MarchWork PreparedMarchWork => Navigation.Marches.Work;
#endif

        // One private seat and immutable authorized map per lease. Numeric
        // request and output ranges borrow the host's typed phase storage.
        // Only the issuer reads the completed cut, in original command order.
        internal sealed partial class RouteBatch
        {
            private RidgeConvoy.Endpoint destination;
            private enum Plan : byte { Pending, Serial, Joined }
            private struct Request
            {
                internal int Slot,X,Y,Next,GroupSize,Offset,Count,Terminal;
                internal Plan Preparation;
                internal sbyte Endpoint;
                internal int Field;
                internal ulong Generation;
                internal Hull Kind;
                internal OrderFlags Flags;
                internal double SX,SY;
            }
            private readonly PhaseColumn<Request> requests=new(ColumnUse.Routing);
            private readonly PhaseColumn<(int X,int Y)> turns=new(ColumnUse.Routing);
            private readonly Dictionary<(int X,int Y,int Wall),int> groups=new();
            private readonly Dictionary<int,int> actors=new();
            private RidgeMap? layer;
            private int seat,tick;
            private bool open,ready;
            private readonly Lane serial=new();
            private Lane[] lanes=Array.Empty<Lane>();
            private readonly PhaseColumn<int> heads=new(ColumnUse.Routing);
            private RidgeMap.ClearanceLayer? surface;
            private readonly RouteColumn<Battlefield.Turn> goals=new();
            private Battlefield.PortalGraph? shared;
            private Battlefield.GoalFields? offered;
            private readonly Action<int,int> solve;
            private readonly Action discard;
            private int width,committed,cursor;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            internal MarchWork Work;
#endif
            internal RouteBatch() { solve=Solve; discard=Discard; }

            internal sealed class Lane
            {
                internal readonly Stack<(int X,int Y)> Working=new();
                internal Battlefield.CornerRows? Graph;
                internal Battlefield.TurnTiles.Publisher? Publisher;
                internal Battlefield.PortalGraph? Shared;
                internal int Owner,Terminal,FieldSlot;
                internal long Demand;
                internal void Tightened()
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.LandmarkHits++;
#endif
                }
                internal void Sampled()
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.Guided++; Work.SharedSamples++;
#endif
                }
                internal readonly Battlefield.SharedDestination Goal=new(retain:false);
                internal readonly Battlefield.SectorField Field=new();
                internal readonly RouteColumn<Battlefield.Corner> Search=new();
                internal readonly RouteColumn<ushort> Successors=new();
                internal readonly RouteColumn<double> Distance=new();
                internal readonly RouteColumn<ushort> Portals=new();

                // One group fixes the ordered clearance layer and destination.
                // Only directed corner -> goal tests are reusable. The start
                // and any corner without a stable graph row stay exact.
                // Two bits per corner, 16 corners per word. A single mask
                // covers the current table. Larger graphs use exact tests
                // outside the mask instead of wrapping the shift count.
                private const int ApproachWords=sizeof(ulong)*8;
                private readonly RouteColumn<uint> approaches=new(bits:true);
                private ulong initialized;
                internal bool? GoalClear;

                internal void ReserveApproaches(Duel game) =>
                    approaches.Reserve(game,Math.Min(ApproachWords,(Battlefield.CornerRows.Limit+15)/16));

                internal void BeginGroup()
                {
                    initialized=0;
                    GoalClear=null;
                }

                internal bool? Approach(int row)
                {
                    int word=row>>4;
                    if(word>=ApproachWords || (initialized&(1UL<<word))==0) return null;
                    uint code=(approaches.Span[word]>>((row&15)*2))&3;
                    return code==0 ? null : code==1;
                }

                internal void RememberApproach(int row,bool clear)
                {
                    int word=row>>4;
                    if(word>=ApproachWords) return;
                    ulong bit=1UL<<word;
                    uint code=(clear ? 1u : 2u)<<((row&15)*2);
                    ref uint entry=ref approaches.Span[word];
                    entry=(initialized&bit)==0 ? code : entry|code;
                    initialized|=bit;
                }

                internal void Bind(Duel game,Battlefield.CornerRows graph,Battlefield.TurnTiles.Publisher? publisher=null)
                {
                    // Grow each lane by complete membership words. Small
                    // differences between seat surveys stay in one bucket.
                    int words=(graph.Prepared+31)>>5,n=words*32;
                    ReserveApproaches(game);
                    Search.Reserve(game,n);
                    Successors.Reserve(game,n);
                    Distance.Reserve(game,n);
                    Portals.Reserve(game,n);
                    Field.Bind(game,words,publisher!=null || graph.Tiles?.Ready==true);
                    Graph=graph;
                    Publisher=publisher;
                }

                internal void Reset()
                {
                    Working.Clear();
                    Shared=null;
                    Demand=0;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work=default;
#endif
                }

                internal int Remaining,Samples;
                internal long ForecastRows;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                internal MarchWork Work;
#endif
                internal void Separated()
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.Disconnected++;
#endif
                }

                internal void Clearance(bool goal,bool hit)
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    if(goal) { if(hit) Work.GoalHits++; else Work.GoalTests++; }
                    else { if(hit) Work.ApproachHits++; else Work.ApproachTests++; }
#endif
                }

                // Count actual candidate turns visited by integration.
                // Bounds checks and unexpanded turns are not reverse rows.
                internal void Guided(bool built,int visits,int bounds)
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.Guided++;
                    if(built) { Work.Guides++; Work.ReverseRows+=visits; Work.ReverseTileBounds+=bounds; }
#endif
                }

                // Include rows covered by a later suffix only in the
                // projection. Both observed counters charge actual scans.
                internal void Charge(int scans,int covered)
                {
                    ForecastRows+=scans+covered;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.Scans+=scans;
#endif
                }
            }

            private void Collect(Lane lane)
            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                var work=lane.Work;
                Work.Disconnected+=work.Disconnected;
                Work.GoalTests+=work.GoalTests;
                Work.GoalHits+=work.GoalHits;
                Work.ApproachTests+=work.ApproachTests;
                Work.ApproachHits+=work.ApproachHits;
                Work.Groups+=work.Groups;
                Work.Prepared+=work.Prepared;
                Work.Guides+=work.Guides;
                Work.Guided+=work.Guided;
                Work.Scans+=work.Scans;
                Work.ReverseRows+=work.ReverseRows;
                Work.ReverseTileBounds+=work.ReverseTileBounds;
                Work.GuideSaves+=work.GuideSaves;
                Work.GuideLoads+=work.GuideLoads;
                Work.GuideCopyRows+=work.GuideCopyRows;
                Work.SharedSamples+=work.SharedSamples;
                Work.LandmarkHits+=work.LandmarkHits;
                Work.UnsharedGroups+=work.UnsharedGroups;
                Work.NoPath+=work.NoPath;
                Work.Turns+=work.Turns;
                Work.Aliases+=work.Aliases;
                Work.Overflows+=work.Overflows;
#endif
            }

            // The matched opening used at most 19 turns. Round to a
            // power-of-two reservation, never a path limit. A longer
            // result leaves the command on the ordinary exact resolver.
            private const int TurnStride=32;
            // The two matched 50k openings averaged 5.0 and 5.8 turns.
            // Size an initial bucket at the next power of two. A single
            // plan can still use the entire per-request safety allowance.
            private const int InitialTurns=8;
            partial void InitialReservation(ref int count);
            private static int Reservation(int requests)
            {
                int needed=checked(requests*InitialTurns);
                int capacity=InitialTurns;
                while(capacity<needed) capacity*=2;
                return capacity;
            }

            // One field at a time on the writer. Spatially adjacent
            // endpoints share only a lower bound. Install, goal legality and
            // the ordered approach remain individual to each original group.
            private bool Share(Duel game,Battlefield.CornerRows graph,RidgeMap.ClearanceLayer geometry,
                ReadOnlySpan<int> blocks)
            {
                if(!graph.Earned || graph.Tiles is not {Ready:true} directory ||
                    graph.Network?.Overflow==true || blocks.Length>graph.Prepared) return false;
                var map=layer!;
                int wall=geometry.HalfX;
                var portals=map.LandPortals(geometry.Boxes,wall,wall,geometry);
                // Materialize the tile with the most compatible endpoints.
                // An unrelated first request cannot veto a later set. Bins
                // count at most one request per prepared turn.
                var raster=new Battlefield.TurnTiles.Raster(map);
                var bins=game.Navigation.TileScratch.Bins.Reserve(game,raster.Cells);
                bins.Clear();
                int best=0;
                Battlefield.TurnTiles.TileId tile=default;
                var rows=requests.Span;
                foreach(int head in blocks)
                {
                    ref var row=ref rows[head];
                    // Match Route's installed land certificate. This only
                    // excludes a vote. Every order still enters Group.
                    if(portals!=null)
                    {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        Work.PortalProbes++;
#endif
                        if(portals.Disconnected(map,row.SX,row.SY,row.X,row.Y)) continue;
                    }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.PortalProbes++;
#endif
                    if(!Battlefield.Clear(geometry.Boxes,row.X,row.Y,row.X,row.Y,survey:map,
                        halfX:wall,halfY:wall,index:geometry.Index)) continue;
                    // A direct leader cannot establish need for a shared
                    // detour. Other members keep the ordinary route path.
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.PortalProbes++;
#endif
                    if(Battlefield.Clear(geometry.Boxes,row.SX,row.SY,row.X,row.Y,survey:map,
                        halfX:wall,halfY:wall,index:geometry.Index)) continue;
                    // An endpoint outside the chart has no tile to vote for.
                    var cell=raster.Cell(row.X,row.Y);
                    if(!cell.Valid) continue;
                    // Terminal holds the one-based tile until selection.
                    row.Terminal=cell.Index+1;
                    if(++bins[cell.Index]>best) { best=bins[cell.Index]; tile=cell; }
                }
                if(best<2) return false;
                var selected=goals.Reserve(game,best);
                int count=0;
                foreach(int head in blocks)
                {
                    ref var row=ref rows[head];
                    if(row.Terminal!=tile.Index+1) { row.Terminal=0; continue; }
                    selected[count++]=new Battlefield.Turn(row.X,row.Y,-1);
                    row.Terminal=count;
                }
                var network=graph.Network??=new Battlefield.PortalGraph();
                double Cost(Battlefield.Turn a,Battlefield.Turn b)
                {
                    bool clear=a.Row>=0 && b.Row>=0 ?
                        graph.Allows(game,map,geometry.Index,a.Row,b.Row,a.X,a.Y,b.X,b.Y) :
                        Battlefield.Clear(geometry.Boxes,a.X,a.Y,b.X,b.Y,survey:map,
                            halfX:wall,halfY:wall,index:geometry.Index);
                    return clear ? Battlefield.Length((double)a.X-b.X,(double)a.Y-b.Y) : double.PositiveInfinity;
                }
                var work=new Battlefield.PortalGraph.Work();
                if(!network.Ready && !network.Compile(game,directory,Cost,ref work))
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.PortalTests+=work.Tests;
                    Work.PortalOverflow++;
#endif
                    return false;
                }
                network.Prepare(game,seat,directory,selected.Slice(0,count),Cost,ref work);
                shared=network;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                Work.PortalTests+=work.Tests;
                Work.PortalArcs+=work.Arcs;
                Work.CrossTile+=work.Crossings;
                Work.LandmarkEdges+=work.LandmarkEdges;
                Work.SharedGoals+=work.Goals;
                Work.Guides+=1-work.Reused;
                Work.SharedBuilds+=1-work.Reused;
                Work.SharedReuses+=work.Reused;
                Work.SharedRepairs+=work.Repairs;
                Work.Invalidated+=work.Invalidated;
                Work.SharedSeeds+=work.SeedTests;
                Work.SharedEdges+=work.Visits+work.Boundary+work.Dependencies;
                Work.SharedRelaxed+=work.Relaxed;
#endif
                return true;
            }

            // Reserve only for regional formations on a single
            // objective. Smaller and multi-goal groups keep their
            // normal admission and can never consume space from this cut.
            private void OfferFields(Duel game,Battlefield.CornerRows graph,RidgeMap.ClearanceLayer geometry,
                ReadOnlySpan<int> blocks)
            {
                if(graph.Prepared<=Battlefield.SmallGraph) return;
                var rows=requests.Span;
                bool Eligible(in Request r) => r.GroupSize>=RidgeFormation.RegionalMinimum &&
                    (shared==null || r.Terminal==0);
                int count=0;
                foreach(int head in blocks)
                    if(Eligible(rows[head])) count++;
                if(count==0) return;
                var fields=graph.Fields??=new Battlefield.GoalFields(graph);
                fields.Begin(game,layer!,geometry,seat,count);
                offered=fields;
                foreach(int head in blocks)
                {
                    ref var row=ref rows[head];
                    if(Eligible(row))
                        row.Field=fields.Find(row.X,row.Y);
                }
                foreach(int head in blocks)
                {
                    ref var row=ref rows[head];
                    if(Eligible(row) && row.Field==0)
                        row.Field=fields.Claim(row.X,row.Y);
                }
            }

            // Authorize a layer and bind all native columns once on the
            // writer. Never split a common goal across lanes. Sparse or
            // uncacheable groups keep the original packed serial path.
            private void Schedule(Duel game,int first,int count,bool parallel,ref int used)
            {
                int wall=layer!.Scale.Wall(requests[first].Kind);
                var blocks=heads.Reserve(game,groups.Count);
                int n=0,total=0;
                foreach(var pair in groups)
                {
                    int size=requests[pair.Value].GroupSize;
                    if(pair.Key.Wall!=wall || size<2) continue;
                    requests[pair.Value].Preparation=Plan.Serial;
                    blocks[n++]=pair.Value;
                    total+=size;
                }
                // Use the existing regional cutoff on the aggregate, not
                // each goal. An opening typically has many small goals.
                if(n<2 || total<RidgeFormation.RegionalMinimum) return;
                int wanted=parallel ? RidgePreparation.Lanes(n) : 1;
                var geometry=layer.ConvoyWalls(requests[first].Kind);
                // The first request may be for a detached island. Bind
                // the district around the largest connected goal group.
                // This only selects reusable work. Every group still
                // resolves each exact start and target in its own order.
                if(geometry.Boxes.Length>Battlefield.CornerRows.Limit)
                {
                    int most=0;
                    foreach(int head in blocks.Slice(0,n))
                    {
                        ref readonly var row=ref requests[head];
                        if(row.GroupSize<=most ||
                           geometry.Portals?.Disconnected(layer,row.SX,row.SY,row.X,row.Y)==true) continue;
                        first=head;
                        most=row.GroupSize;
                    }
                    if(most==0) return;
                }
                ref readonly var r=ref requests[first];
                if(wanted<2)
                {
                    // A warmed layer can also serve the serial resolver.
                    // Leave unique and unearned layers on their normal path.
                    bool eligible=false;
                    foreach(var candidate in game.Navigation.Tables)
                        if(candidate?.Eligible(layer,wall,geometry.Grade)==true) { eligible=true; break; }
                    if(!eligible) return;
                    using(var held=new Battlefield.RouteStorage.Lease(game.Navigation))
                    {
                        var prior=Battlefield.MarchGraph(game,layer,geometry,r.X,r.Y,serial);
                        if(prior==null || !Share(game,prior,geometry,blocks.Slice(0,n))) return;
                    }
                    try
                    {
                        foreach(int head in blocks.Slice(0,n))
                        {
                            Group(serial,head,geometry,game,ref used);
                            requests[head].Preparation=Plan.Joined;
                        }
                    }
                    finally { shared!.Close(); shared=null; serial.Shared=null; }
                    return;
                }
                using var lease=new Battlefield.RouteStorage.Lease(game.Navigation);
                var graph=Battlefield.MarchGraph(game,layer,geometry,r.X,r.Y,serial);
                if(graph==null) return;
                committed=cursor=used;
                int initial=Reservation(count);
                InitialReservation(ref initial);
                turns.Reserve(game,Math.Max(initial,used),used);
                if(lanes.Length<wanted) Array.Resize(ref lanes,wanted);
                surface=geometry;
                width=wanted;
                bool complete=false;
                try
                {
                    Share(game,graph,geometry,blocks.Slice(0,n));
                    OfferFields(game,graph,geometry,blocks.Slice(0,n));
                    var publisher=graph.ReserveTiles(game,layer);
                    for(int i=0;i<width;i++)
                    {
                        var lane=lanes[i]??=new Lane();
                        lane.Bind(game,graph,publisher);
                        lane.Reset();
                    }
                    Run(n);
                    if(cursor>turns.Length)
                    {
                        // Every search computed its length, including the
                        // suffix that did not fit. No result is published.
                        // Preserve earlier clearances and rerun this layer
                        // once at its exact required size after the join.
                        int required=cursor;
                        Discard();
                        turns.Reserve(game,required,committed);
                        Run(n);
                        if(cursor!=required) throw new InvalidOperationException("Unstable march footprint.");
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        Work.Refills++;
#endif
                    }
                    used=cursor;
                    for(int i=0;i<width;i++)
                    {
                        graph.SectorSeen|=lanes[i].Field.Integrated;
                        graph.Charge(lanes[i].Demand);
                        Collect(lanes[i]);
                    }
                    foreach(int head in blocks.Slice(0,n)) requests[head].Preparation=Plan.Joined;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    if(publisher!=null && graph.Tiles!.Ready) Work.SharedTileBuilds++;
                    Work.Scheduled+=n;
#endif
                    complete=true;
                }
                finally
                {
                    offered?.Close(complete);
                    offered=null;
                    for(int i=0;i<width;i++)
                        if(lanes[i] is { } lane) { lane.Graph=null; lane.Publisher=null; lane.Reset(); }
                    shared?.Close();
                    shared=null;
                    surface=null;
                    width=0;
                }
            }

            private void Run(int blocks)
            {
                RidgePreparation.RunBlocks(blocks,width,solve,discard,PreparationSite.Routes);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                var sample=RidgePreparation.Last;
                Work.Peak=Math.Max(Work.Peak,sample.Peak);
                if(sample.Retried) Work.Retries++;
#endif
            }

            private void Discard()
            {
                // RunBlocks joined all lanes before retry. Every owned
                // request gets a fresh count and offset on the ordered pass.
                // Completed static clearance facts remain valid.
                cursor=committed;
                offered?.Discard();
                for(int i=0;i<width;i++) lanes[i].Reset();
            }

            partial void FinishedGroup(int block);

            private void Solve(int lane,int block)
            {
                int unused=0;
                Group(lanes[lane],heads[block],surface!,null,ref unused);
                FinishedGroup(block);
            }

            private void Group(Lane lane,int head,RidgeMap.ClearanceLayer geometry,Duel? writer,ref int used)
            {
                var rows=requests.Span;
                int wall=geometry.HalfX;
                if(writer!=null) lane.ReserveApproaches(writer);
                lane.BeginGroup();
                lane.Owner=seat;
                lane.FieldSlot=writer==null ? rows[head].Field : 0;
                lane.Terminal=rows[head].Terminal-1;
                lane.Shared=lane.Terminal>=0 ? shared : null;
                lane.Remaining=rows[head].GroupSize;
                lane.ForecastRows=lane.Samples=0;
                if(writer==null)
                {
                    lane.Goal.Reset(rows[head].X,rows[head].Y,default);
                    lane.Field.Reset();
                }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                lane.Work.Groups++;
                if(lane.Shared==null) lane.Work.UnsharedGroups++;
#endif
                // A common goal, authorized layer and resolved clearance
                // are fixed here. Alias immutable completed ranges for
                // repeated starts within this group only, including misses.
                Span<int> recent=stackalloc int[Battlefield.SharedDestination.Recent];
                int saved=0,next=0;
                for(int i=head;i>=0;i=rows[i].Next)
                {
                    ref var r=ref rows[i];
                    int previous=-1;
                    for(int j=0;j<saved;j++)
                    {
                        ref readonly var prior=ref rows[recent[j]];
                        if(prior.SX==r.SX && prior.SY==r.SY) { previous=recent[j]; break; }
                    }
                    if(previous>=0)
                    {
                        r.Offset=rows[previous].Offset;
                        r.Count=rows[previous].Count;
                        lane.Remaining--;
                        lane.Samples++;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        lane.Work.Aliases++;
                        lane.Work.Prepared++;
                        if(r.Count<0) lane.Work.NoPath++;
                        else lane.Work.Turns+=r.Count;
#endif
                        continue;
                    }
                    var leg=Battlefield.Resolve(r.SX,r.SY,r.X,r.Y,null,layer,geometry.Boxes,
                        sea:null,halfX:wall,halfY:wall,piers:null,index:geometry.Index,game:writer,
                        batch:lane,prime:null,land:geometry);
                    var path=leg.AsStack();
                    lane.Remaining--;
                    lane.Samples++;
                    r.Count=path?.Count ?? (leg.Resolution==Battlefield.RouteResolution.Incomplete ? SearchIncomplete : NoRoute);
                    r.Offset=0;
                    if(writer==null && r.Count>TurnStride)
                    {
                        r.Count=0;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        lane.Work.Overflows++;
#endif
                        continue;
                    }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    lane.Work.Prepared++;
                    if(path==null) lane.Work.NoPath++;
                    else lane.Work.Turns+=path.Count;
#endif
                    if(writer==null)
                    {
                        recent[next]=i;
                        next=(next+1)%recent.Length;
                        if(saved<recent.Length) saved++;
                    }
                    if(path==null) continue;
                    if(writer==null)
                    {
                        // Only scratch addresses depend on worker order.
                        // Each request owns exactly its path length. Count
                        // and TurnStride bound the entire cursor before launch.
                        int end=System.Threading.Interlocked.Add(ref cursor,path.Count);
                        r.Offset=end-path.Count;
                        if(end>turns.Length) continue;
                    }
                    else
                    {
                        r.Offset=used;
                        int end=checked(used+path.Count);
                        if(used==0 || end>turns.Length)
                            turns.Reserve(writer,Math.Max(end,used==0 ? actors.Count : checked(used*2)),used);
                        used=end;
                    }
                    var dst=turns.Span.Slice(r.Offset,path.Count);
                    int k=0;
                    foreach(var p in path) dst[k++]=p;
                }
                // A straight route need never have tested the point
                // independently. Wait for the first actual command.
                rows[head].Endpoint=lane.GoalClear switch { true=>(sbyte)1,false=>(sbyte)-1,_=>(sbyte)0 };
            }

            // Only the point on this exact authorized layer is shared.
            // Install still validates the entire actor, path and warning cut.
            internal bool DestinationFits(RidgeMap known,int owner,Hull kind,int x,int y)
            {
                int slot=-1;
                if(ready && owner==seat && known==layer &&
                    groups.TryGetValue((x,y,known.Scale.Wall(kind)),out int head) && requests[head].GroupSize>1)
                {
                    int answer=requests[head].Endpoint;
                    if(answer!=0)
                    {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        Work.PreparedFits++;
#endif
                        return answer>0;
                    }
                    slot=head;
                }
                // Direct scouts can interleave several destinations. Share the
                // first real point check even if another command intervenes.
                // Unused proposals never incur a speculative fit test.
                bool clear=destination.Fits(known,kind,x,y,out bool reused);
                if(slot>=0) requests[slot].Endpoint=clear ? (sbyte)1 : (sbyte)-1;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                if(reused) Work.EndpointHits++;
                else Work.EndpointTests++;
#endif
                return clear;
            }

            internal void Begin(Duel game,int owner,MarchHints hints)
            {
                if(open) throw new InvalidOperationException("March preparation already leased.");
                open=true;
                try
                {
                    if(hints.Length<2 || !game.IsParticipantSeat(owner)) return;
                    seat=owner;
                    tick=game.Tick;
                    var map=game.TravelFor(owner);
                    layer=map;
                    // Only one request per live actor can enter a batch.
                    int limit=Math.Min(hints.Length,game.units.Count);
                    if(limit<2) return;
                    var rows=requests.Reserve(game,limit);
                    int count=0;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.Hints+=hints.Length;
#endif
                    for(int i=0;i<hints.Length;i++)
                    {
                        var order=hints[i];
                        if(order.Action!=Maneuver.March || (order.Flags&(OrderFlags.Append|OrderFlags.Via))!=0 ||
                           !map.Contains(order.X,order.Y) || actors.ContainsKey(order.Unit)) continue;
                        var u=game.Find(order.Unit);
                        if(u==null || u.Seat!=owner || u.Health<=0 || u.Speed<=0 || !RidgeStats.Mobile(u.Kind) ||
                           RidgeStats.Marine(u.Kind) || RidgeConvoy.Large(u.Kind)) continue;
                        // Keep the directional crossing planner and a worker's
                        // private warning exception on their original paths.
                        double sx=u.X,sy=u.Y;
                        if(UsesTrafficLanes(map) ||
                           (order.Flags&OrderFlags.Direct)==0 && game.PassagePlan(owner,sx,sy)!=map) continue;
                        var key=(order.X,order.Y,map.Scale.Wall(u.Kind));
                        bool found=groups.TryGetValue(key,out int prev);
                        rows[count]=new Request { Slot=u.Key.Slot,Generation=u.Generation,Kind=u.Kind,Flags=order.Flags,
                            SX=sx,SY=sy,X=order.X,Y=order.Y,Next=found ? prev : -1,
                            GroupSize=found ? rows[prev].GroupSize+1 : 1 };
                        actors.Add(u.Id,count);
                        groups[key]=count++;
                    }
                    int used=0;
                    serial.Reset();
                    // Group by resolved clearance within this seat. Finish
                    // parallel cuts before appending any serial remainder.
                    if(count>=RidgeFormation.RegionalMinimum && groups.Count>1)
                    {
                        bool parallel=RidgePreparation.Lanes(groups.Count)>1 &&
                            !game.CandidateKernel.Serial && count<=int.MaxValue/TurnStride;
                        foreach(var group in groups)
                        {
                            ref readonly var head=ref rows[group.Value];
                            if(head.GroupSize>=2 && head.Preparation==Plan.Pending)
                                Schedule(game,group.Value,count,parallel,ref used);
                        }
                    }
                    foreach(var group in groups)
                    {
                        int head=group.Value;
                        if(rows[head].GroupSize>=2 && rows[head].Preparation!=Plan.Joined)
                            Group(serial,head,map.ConvoyWalls(rows[head].Kind),game,ref used);
                    }
                    Collect(serial);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.Stored+=used;
#endif
                    ready=true;
                }
                catch { End(); throw; }
            }

            private const int NoRoute=-1,SearchIncomplete=-2;

            internal bool Install(Duel game,int actor,int x,int y,out Battlefield.RouteResolution resolution)
            {
                resolution=Battlefield.RouteResolution.Unreachable;
                if(!ready || game.Phase!=RidgePhase.Command || !actors.TryGetValue(actor,out int i)) return false;
                ref readonly var r=ref requests.Span[i];
                if(r.Count==0) return false;
                var u=game.Find(actor);
                if(u==null || u.Seat!=seat || u.Key.Slot!=r.Slot || u.Generation!=r.Generation || u.Kind!=r.Kind ||
                   tick!=game.Tick || u.Flags!=r.Flags || r.X!=x || r.Y!=y ||
                   u.X!=r.SX || u.Y!=r.SY || game.PassagePlan(u,u.X,u.Y)!=layer)
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Work.Stale++;
#endif
                    return false;
                }
                actors.Remove(actor);
                if(r.Count>0)
                {
                    resolution=Battlefield.RouteResolution.Found;
                    u.SetPreparedPath(turns.Span.Slice(r.Offset,r.Count));
                }
                else if(r.Count==SearchIncomplete) resolution=Battlefield.RouteResolution.Incomplete;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                Work.Used++;
#endif
                return true;
            }

            internal void End()
            {
                ready=open=false;
                committed=cursor=0;
                layer=null;
                actors.Clear();
                groups.Clear();
                serial.Reset();
            }
        }

        // Fixed-pad traffic can keep opposing lanes on a surveyed deck.
        // No side or centre line determines whether a route exists.
        private static bool UsesTrafficLanes(RidgeMap map) => !map.FreePlacement && !map.OpenMask.IsEmpty;

        // Never direct a new trip into a known collapse warning. A unit already
        // on that section still needs the original surface to walk back off it.
        private RidgeMap PassagePlan(int seat, double x, double y)
        {
            var known = TravelFor(seat);
            var mask = known.OpenMask;
            for (int i = 0; i < known.SpanCount; i++)
            {
                if (!known.Open(i) || !PassageHazard(seat, i)) continue;
                if (known.OnFailedSection(i,Round(x),Round(y))) continue;
                mask=mask.Without(i);
            }
            return known.WithPassages(mask);
        }

        // Keep the directional lanes from Ridge Field. Approach and arrival
        // use the existing corner graph, as do local moves and clicks on a span.
        private Stack<(int X, int Y)>? FieldRoute(Unit u, int x, int y) =>
            FieldRoute(u, x, y, PassagePlan(u, u.X, u.Y));

        private Stack<(int X, int Y)>? FieldRoute(Unit u, int x, int y, RidgeMap map) =>
            RidgeStats.Marine(u.Kind) ? RidgeFleet.Plan(map,u.X,u.Y,x,y,u.Seat,game:this) :
            RidgeConvoy.Large(u.Kind) ? RidgeConvoy.Plan(this,map,u.Kind,u.X,u.Y,x,y,heading:TravelHeading(u)) :
                FieldRoute(u.X, u.Y, x, y, map, u.Kind,this);

        // Let the physical planner choose the route, including dry bypasses
        // and multiple crossings. For fixed-pad traffic separate opposite
        // flows only on segments that actually cross a reported deck. Keep
        // the original leg whenever an offset would miss a turn or a shoe.
        internal static Stack<(int X,int Y)>? FieldRoute(double sx, double sy, int x, int y, RidgeMap map,
            Hull kind=Hull.Worker,Duel? game=null) => FieldLeg(sx,sy,x,y,map,kind,game).AsStack();

        // The same route with the planner's answer. A caller that ranks or
        // remembers a miss can tell a closed leg from an unfinished search.
        private static Battlefield.Leg FieldLeg(double sx,double sy,int x,int y,RidgeMap map,
            Hull kind=Hull.Worker,Duel? game=null,int heading=-1)
        {
            var leg=RidgeConvoy.PlanLeg(game,map,kind,sx,sy,x,y,heading:heading);
            return leg.Resolution!=Battlefield.RouteResolution.Found || !UsesTrafficLanes(map) || RidgeConvoy.Large(kind)
                ? leg : new Battlefield.Leg(TrafficLanes(leg.AsStack()!,sx,sy,map,kind));
        }

        private static Stack<(int X,int Y)> TrafficLanes(Stack<(int X,int Y)> path,double sx,double sy,RidgeMap map,Hull kind)
        {
            var points=path.ToArray();
            path.Clear();
            int wall=map.Scale.Wall(kind);
            for(int j=points.Length-1;j>=0;j--)
            {
                var q=points[j];
                path.Push(q);
                double px=j==0 ? sx : points[j-1].X,py=j==0 ? sy : points[j-1].Y;
                if(px==q.X) continue;
                int dir=q.X>px ? 1 : -1;
                foreach(int i in map.OpenMask)
                {
                    int middle=map.SpanX(i),half=map.GapHalf(i);
                    if((middle-px)*dir<half || (q.X-middle)*dir<half) continue;
                    int width=map.LaneClearance(i);
                    int offset=Math.Min(width/2,width-wall);
                    if(offset<=0) continue;
                    var a=map.BridgeAnchor(i,0);
                    var b=map.BridgeAnchor(i,1);
                    double slope=(double)(b.Y-a.Y)/(b.X-a.X);
                    double scale=Math.Sqrt(1+slope*slope);
                    double yAtMid=py+(q.Y-py)*(middle-px)/(q.X-px);
                    if(Math.Abs(yAtMid-map.SpanYAt(i,middle))>width*scale) continue;
                    int shift=dir*(int)Math.Floor(offset*scale);
                    int x1=middle-dir*half,x2=middle+dir*half;
                    int y1=Round(map.SpanYAt(i,x1))+shift,y2=Round(map.SpanYAt(i,x2))+shift;
                    if(!RidgeConvoy.Clear(map,kind,px,py,x1,y1) ||
                        !RidgeConvoy.Clear(map,kind,x1,y1,x2,y2) ||
                        !RidgeConvoy.Clear(map,kind,x2,y2,q.X,q.Y)) continue;
                    path.Push((x2,y2));
                    path.Push((x1,y1));
                    break;
                }
            }
            return path;
        }

        // Called only when this seat learns of damage. Preserve the order and
        // any paid work or load. A fresh player order may still explore fog.
        private void PassageReplan(int seat,RidgeMap previous,PassageSet warningChanges)
        {
            var known = TravelFor(seat);
            var lost=previous.OpenMask.Except(known.OpenMask);
            // An opening, a felled tree or a lifted warning cannot break
            // a valid path. Do not consult the unobserved physical layer.
            for (int i=0; i<known.SpanCount; i++)
                if (previous.Open(i) && (warningChanges.Contains(i) && PassageHazard(seat,i) ||
                    previous.LaneClearance(i)>known.LaneClearance(i) ||
                    previous.SpanNearY(i)!=known.SpanNearY(i) || previous.SpanFarY(i)!=known.SpanFarY(i)))
                    lost=lost.With(i);
            if (lost.IsEmpty) return;
            foreach (var u in units)
            {
                if (u.Seat != seat || u.Health <= 0 || u.Speed <= 0 || RidgeStats.Marine(u.Kind) || !(u.Path?.Count > 0)) continue;
                RidgeMap? map = null;
                bool broken = false;
                double x = u.X, y = u.Y;
                foreach (var point in u.Path)
                {
                    if (previous.AffectedPassage(lost,known.Scale.Wall(u.Kind),x,y,point.X,point.Y))
                    {
                        map ??= PassagePlan(u, u.X, u.Y);
                        RouteObserved?.Invoke(u.Id,RidgeRouteSignal.PassageChecked);
                        if (!RidgeConvoy.Clear(map,u.Kind,x,y,point.X,point.Y)) { broken = true; break; }
                    }
                    x = point.X;
                    y = point.Y;
                }
                if (!broken || map == null) continue;
                RouteObserved?.Invoke(u.Id,RidgeRouteSignal.PassageInvalidated);
                var path = FieldRoute(u, u.TargetX, u.TargetY, map);
                if (!Committed(u) && !SafeTrip(u, path))
                {
                    path = null;
                    // The cheapest route may be threatened while the other
                    // bridge is both observed and safe.
                    for (int i = 0; i < map.SpanCount; i++)
                    {
                        if (!map.Open(i) || map.OpenMask == PassageSet.Only(i)) continue;
                        var alternate = FieldRoute(u, u.TargetX, u.TargetY, map.WithPassages(PassageSet.Only(i)));
                        if (!SafeTrip(u, alternate)) continue;
                        path = alternate;
                        break;
                    }
                }
                if (path == null) { HoldRoute(u); continue; }
                u.SetPath(path);
                u.Retry = u.Stalled = u.AvoidId = u.Turn = 0;
            }
        }

        // Fixed pads are already included in Battlefield.Blocked. This extra
        // test is for actual local occupancy (e.g. spawn), never order validity.
        private bool RidgeOpen(Unit u, int x, int y) =>
            (RidgeStats.Marine(u.Kind) ? RidgeFleet.Navigable(CurrentPassages,x,y,u.Seat) : RidgeConvoy.Fits(CurrentPassages,u.Kind,x,y)) &&
            Conflict(u,x,y,false)==null;

        // Only the joined travel writer borrows these spans. Orders and
        // origins use roster rank. Live positions and eligibility use the
        // current packed row, including every earlier commit this tick.
        private readonly ref struct TravelBlockers
        {
            private readonly ActorRoster? roster;
            private readonly object storage;
            private readonly long revision;
            private readonly ulong members;
            internal readonly ReadOnlySpan<double> X,Y;
            internal readonly ReadOnlySpan<int> Health,Speed,Rows;
            internal readonly CandidateGrid.GroundRanks Kinds;
            private readonly int prefix;
            internal int Row(int rank) => (uint)rank<(uint)prefix ? rank : Rows[rank];

            internal TravelBlockers(Duel game)
            {
                roster=game.units;
                revision=game.Revision;
                members=roster.MembershipVersion;
                var hot=roster.Hot;
                storage=hot.StorageIdentity;
                X=hot.X; Y=hot.Y; Health=hot.Health; Speed=hot.Speed;
                Rows=hot.RosterRows(out prefix);
                Kinds=new CandidateGrid.GroundRanks(game);
            }

            public void Dispose() => Kinds.Release();

            internal bool Ready(Duel game,Unit? mover=null)
            {
                if(roster==null) return false;
                if(game.Phase!=RidgePhase.Travel || game.Revision!=revision || game.units!=roster ||
                    roster.MembershipVersion!=members || mover!=null && mover.Key.Owner!=roster.Hot ||
                    storage!=roster.Hot.StorageIdentity)
                    throw new InvalidOperationException("Stale travel columns.");
                return true;
            }
        }

        partial void CountTravelRank(CandidateGrid grid,bool contact);
        partial void CountTravelBorrow(CandidateGrid grid);

        private Unit? Conflict(Unit u,double x,double y,bool sweep=true,int marchIndex=-1,
            in TravelBlockers blockers=default)
        {
            var mask=default(CandidateGrid.SweepMask);
            return Conflict(u,x,y,ref mask,default,marchIndex,sweep,in blockers);
        }

        private Unit? Conflict(Unit u,double x,double y,ref CandidateGrid.SweepMask mask,
            ReadOnlySpan<(double X,double Y)> before,int marchIndex,bool sweep=true,in TravelBlockers blockers=default,
            bool covered=false,ushort published=0)
        {
            var grid=candidates?.Ready(this,RidgePhase.Travel)==true ? candidates : null;
            var hit=ConflictRows(u,x,y,sweep,before,grid,ref mask,marchIndex,in blockers,covered,published);
#if CROSSING_SPATIAL_SHADOW
            if(grid!=null && hit!=ConflictRows(u,x,y,sweep,before,null))
                throw new InvalidOperationException($"Blocker mismatch for {u.Id} at {Tick}.");
#endif
            return hit;
        }

        private Unit? ConflictRows(Unit u,double x,double y,bool sweep,
            ReadOnlySpan<(double X,double Y)> before,CandidateGrid? grid,int marchIndex=-1,
            in TravelBlockers blockers=default)
        {
            var mask=default(CandidateGrid.SweepMask);
            return ConflictRows(u,x,y,sweep,before,grid,ref mask,marchIndex,in blockers);
        }

        // Merge an immutable, rank-ordered list with the live grid's
        // escaped ranks. A listed actor can also have moved out of its
        // box. Consume the tie once, at the same position as a full scan.
        private ref struct SweepRanks
        {
            private readonly ReadOnlySpan<int> remaining;
            private const int ReadNext=-2;
            private int listed,extra,p;

            internal SweepRanks(int first,ReadOnlySpan<int> ranks,bool supplement)
            {
                listed=first;
                remaining=ranks;
                extra=supplement ? ReadNext : -1;
                p=0;
            }

            internal int Next(ref CandidateRows scan)
            {
                if(extra==ReadNext) extra=scan.Next();
                if(extra>=0 && (listed<0 || extra<listed))
                {
                    int rank=extra;
                    extra=ReadNext;
                    return rank;
                }
                if(listed>=0 && listed==extra) extra=ReadNext;
                int result=listed;
                listed=p<remaining.Length ? remaining[p++] : -1;
                return result;
            }
        }

        partial void CountTravelRounding(bool skipped);

        private static bool Separated(double ax,double ay,double bx,double by,double r) =>
            ax>r && bx>r || ax< -r && bx< -r || ay>r && by>r || ay< -r && by< -r;

        private Unit? ConflictRows(Unit u,double x,double y,bool sweep,
            ReadOnlySpan<(double X,double Y)> before,CandidateGrid? grid,ref CandidateGrid.SweepMask mask,int marchIndex,
            in TravelBlockers blockers=default,bool covered=false,ushort published=0)
        {
            bool sea=RidgeStats.Marine(u.Kind);
            bool ground=sweep && !sea;
            // A matched forward step has already checked this live borrow
            // and its swept bounds. Every other probe starts unproved.
            // Delay opening the centre until a nonempty list needs it.
            bool live=covered || grid!=null && blockers.Ready(this,u) && ground;
            int passengers=grid?.Passengers ?? 0;
            int first=-1;
            double sx=0,sy=0;
            bool eligible=covered;
            if(!covered)
            {
                bool origin=sweep || marchIndex>=0 || mask.Reach>0;
                sx=live ? blockers.X[u.Row] : origin ? u.X : x;
                sy=live ? blockers.Y[u.Row] : origin ? u.Y : y;
                // A tangent can leave the route without leaving the same
                // grid cells. Check both endpoints before using its list.
                eligible=marchIndex>=0 && passengers==0 && grid!=null &&
                    grid.OnRoute(marchIndex,u.Kind,(sx,sy),x,y,in blockers.Kinds);
            }
            bool supplement=false,masked=mask.Cells!=null;
            // The ordered writer just checked for escapes when publishing
            // this list. Only the exact forward probe can borrow that result.
            // Tangents, rejected previews and partial spills still go through
            // Neighborhood, which may merge live escapes or request a scan.
            ushort traffic=covered ? published : (ushort)0;
            if(traffic==0)
                traffic=eligible ? grid!.Neighborhood(marchIndex,mask.Preview,in blockers.Kinds,out supplement,mask.Near,masked) :
                    (ushort)0;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            else grid!.UseNeighborhood(true,true);
#endif
            bool buffered=traffic!=0;
            var ranks=buffered ? blockers.Kinds.DecodeNeighbors(grid!,marchIndex,traffic,out first) : default;
            if(buffered && !supplement && first<0) return null;
            if(covered)
            {
                sx=blockers.X[u.Row]; sy=blockers.Y[u.Row];
            }
            Span<uint> rows=default;
            if(grid!=null && (!buffered || supplement))
            {
                rows=grid.Selection();
                bool reused=grid.Obstructions(rows,this,u,(sx,sy),x,y,sweep,ref mask);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                if(reused) ++grid.TrafficWork.MaskHits;
                else if(!eligible || masked) ++grid.TrafficWork.DirectQueries;
#endif
            }
            double clip=rows.IsEmpty || mask.Cells==null || mask.Last ? 0 : mask.Reach+2;
            // Keep Selection complete for a later off-route tangent. Only
            // this reader applies the escape filter, never the shared mask.
            var scan=new CandidateRows(rows,units.Count+passengers,
                grid==null ? default : supplement ? grid.Unescaped : grid.OtherMedium(sea));
            if(live) CountTravelBorrow(grid!);
            bool ranked=covered || live && blockers.Kinds.Matches(this,grid!);
            var order=new SweepRanks(first,ranks,supplement);
            for(int i=buffered ? order.Next(ref scan) : scan.Next();i>=0;i=buffered ? order.Next(ref scan) : scan.Next())
            {
                if(i>=units.Count)
                {
                    var guest=grid!.Passenger(i-units.Count);
                    if(BlocksRamp(guest,u,x,y,sweep)) return guest;
                    continue;
                }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                if(grid!=null) ++grid.TrafficWork.Visits;
#endif
                // The packed path can reject a whole run of clear ranks
                // without chasing Unit references. Only an actual contact
                // needs the live hull orientation or a returned actor.
                Unit? v=null;
                int row,r;
                if(ranked)
                {
                    CountTravelRank(grid!,false);
                    row=blockers.Row(i);
                    if(row==u.Row || blockers.Health[row]<=0 || blockers.Speed[row]<=0) continue;
                    var kind=blockers.Kinds[i];
                    if(RidgeStats.Marine(kind)) continue;
                    r=Scale.Gap(u.Kind,kind);
                }
                else
                {
                    v=units[i];
                    row=v.Row;
                    if(v==u || (live ? blockers.Health[row] : v.Health)<=0 ||
                        (live ? blockers.Speed[row] : v.Speed)<=0 || sea!=RidgeStats.Marine(v.Kind)) continue;
                    if(sea)
                    {
                        if(HullConflict(v,sweep?u.X:x,sweep?u.Y:y,x,y)) return v;
                        continue;
                    }
                    r=Gap(u,v);
                    if(!ground)
                    {
                        if(sweep && (RidgeConvoy.Large(u.Kind) || RidgeConvoy.Large(v.Kind)))
                        {
                            if(RidgeFleet.Obstructs(v.X,v.Y,u.X,u.Y,x,y,r)) return v;
                            continue;
                        }
                        if(Math.Abs(v.X-x)>r || Math.Abs(v.Y-y)>r) continue;
                        if(Distance2(v,x,y)<(long)r*r) return v;
                        continue;
                    }
                }
                // Earlier actors have already moved. Check the relative
                // segment across the same tick, including independently
                // rounded endpoints used for player interpolation.
                double vx=live ? blockers.X[row] : v!.X,vy=live ? blockers.Y[row] : v!.Y;
                var from=before.IsEmpty ? (X:vx,Y:vy) : before[i];
                double ax=sx-from.X,ay=sy-from.Y,bx=x-vx,by=y-vy;
                // Every probe that can reuse these cells starts at (sx,sy).
                // Test the blocker's whole sweep against that fixed centre
                // expanded by one reach. Reuse checks both axes before a
                // clipped bit can be read. Keep two mm for independent
                // endpoint rounding and floating-point projection.
                if(clip>0 && Separated(ax,ay,sx-vx,sy-vy,r+clip))
                {
                    grid!.Clip(rows,i);
                    continue;
                }
                if(Separated(ax,ay,bx,by,r+1)) continue;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                if(grid!=null) ++grid.TrafficWork.Sweeps;
#endif
                double distance=RidgeFleet.SegmentDistanceSquared(0,0,ax,ay,bx,by);
                if(!(distance<(long)r*r))
                {
                    // Each relative endpoint can shift by one mm per axis.
                    // Interpolation stays within sqrt(2) mm of the raw
                    // segment. Two mm also cover projection roundoff on
                    // the signed survey. Keep the direct scan unfiltered.
                    double bound=r+2d;
                    bool skip=grid!=null && distance>=bound*bound;
                    CountTravelRounding(skip);
                    if(skip || !RidgeFleet.Obstructs(0,0,Round(sx)-Round(from.X),Round(sy)-Round(from.Y),
                        Round(x)-Round(vx),Round(y)-Round(vy),r)) continue;
                }
                if(v==null)
                {
                    CountTravelRank(grid!,true);
                    v=units.Hot.At(row);
                }
                if(!AlignedTrafficClear(u,x,y,v,from)) return v;
            }
            return grid==null && !sea ? RampObstruction(u,x,y,sweep) : null;
        }

        // Traffic can anticipate another member of its own column moving.
        // A foreign body occupies its current footprint until it moves.
        // Only the owner can inspect its path, target or stall counter.
        private static bool HoldsPosition(Unit mover,Unit body) =>
            body.Seat!=mover.Seat || !(body.Path?.Count>0) || body.Stalled>=Rate/2;

        private bool FerryBoardingClaim(Unit rider) => rider.State==Work.Board &&
            Find(rider.Receiver) is { Kind:Hull.Ferry } ferry && ferry.Seat==rider.Seat;

        private bool SettlingPickup(Unit rider,Unit worker,int gap) =>
            worker.Seat==rider.Seat && worker.Kind==Hull.Worker && worker.State==Work.Gather &&
            worker.NodeId>=0 && worker.Cargo==0 && worker.Path is {Count:1} &&
            worker.Path.Peek()==(worker.TargetX,worker.TargetY) &&
            Distance2(worker,worker.TargetX,worker.TargetY)<=(long)gap*gap;

        // In a narrow aisle a mover can be outside the clearance disc but
        // inside its planning square. If neither tangent escapes, step back
        // to a legal face before planning around the parked unit. The step
        // back becomes a normal waypoint, never an instantaneous displacement.
        private (int X, int Y)? LeaveSquare(Unit u, Unit v,bool keepDestination=true,Func<int,int,bool>? sweep=null)
        {
            bool Clear(int x,int y)=>sweep==null ? Walkable(u,x,y) && Conflict(u,x,y)==null : sweep(x,y);
            int gap = Gap(u, v);
            double dx = u.X - v.X, dy = u.Y - v.Y;
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) > gap + 4) return null;
            // A diagonal goal can lie in the planning square but outside
            // the turning circle. Keep a genuinely occupied goal pending.
            bool large=RidgeConvoy.Large(u.Kind);
            int margin=gap+3;
            if(keepDestination && (large ? Distance2(v,u.TargetX,u.TargetY)<=(long)margin*margin :
                Math.Max(Math.Abs(u.TargetX-v.X),Math.Abs(u.TargetY-v.Y))<=margin)) return null;
            if(large && dx*dx+dy*dy<(double)gap*gap)
            {
                // A long chassis may be beside a parked rig, inside turning
                // clearance. Back along the current axis until a turn fits.
                // A diagonal approach cannot escape with a sideways step.
                int heading=TravelHeading(u);
                ref readonly var axis=ref RidgeHeading.At(heading);
                double fx=axis.Sin,fy=-axis.Cos;
                if(fx*dx+fy*dy<0) { fx=-fx; fy=-fy; }
                double Reach(double offset,double component) => Math.Abs(component)<1e-8 ? double.PositiveInfinity :
                    (Math.Sign(component)*(gap+12)-offset)/component;
                double run=Math.Min(Reach(dx,fx),Reach(dy,fy));
                // Integer endpoints must preserve the original quantized
                // bearing. Allow a few millimetres for rounding at short runs.
                for(int i=0;i<=32;i++,run+=1)
                {
                    int x=Round(u.X+fx*run),y=Round(u.Y+fy*run);
                    if(!RidgeHeading.SameAxis(RidgeConvoy.Bearing(x-u.X,y-u.Y),heading)) continue;
                    if(Clear(x,y)) return (x,y);
                }
                return null;
            }
            for (int i = 0; i < 2; i++)
            {
                bool across = (Math.Abs(dx) >= Math.Abs(dy)) == (i == 0);
                if ((across ? dx : dy) == 0) continue;
                int x = across ? v.MapX + Math.Sign(dx) * (gap + 12) : u.MapX;
                int y = across ? u.MapY : v.MapY + Math.Sign(dy) * (gap + 12);
                if(Clear(x,y)) return (x,y);
            }
            return null;
        }

        // Reuse Battlefield.Route for bounded local detours. Keep the
        // intended endpoint even when an approach waypoint must change.
        // One idle list per duel. A nested search (including a shadow
        // comparison) borrows its own. The live roster bounds parked boxes,
        // with route-specific docks or one extraction rig appended by Plan.
        private List<(int L,int T,int R,int B)>? idleObstacles;
        private readonly ref struct DetourScratch
        {
            private readonly Duel game;
            internal readonly List<(int L,int T,int R,int B)> Boxes;
            internal DetourScratch(Duel game)
            {
                this.game=game;
                Boxes=game.idleObstacles ?? new();
                game.idleObstacles=null;
            }
            public void Dispose()
            {
                // List.Clear can leave private coordinates in a value array.
                for(int i=0;i<Boxes.Count;i++) Boxes[i]=default;
                Boxes.Clear();
                game.idleObstacles=Boxes;
            }
        }

        private const int TrafficX=8000, TrafficY=13000;
        private const int LocalReach=1<<RidgeTileRanges.Shift;

        internal static bool TrafficHit(double x,double y,double tx,double ty,(int L,int T,int R,int B) box)
        {
            double enter=0,leave=1;
            return Battlefield.Clip(x,tx-x,box.L,box.R,ref enter,ref leave) &&
                Battlefield.Clip(y,ty-y,box.T,box.B,ref enter,ref leave);
        }

        // A short sidestep can leave several corners before a shared
        // destination. Never suppress a longer route or an intermediate
        // order whose real end lies beyond this local search.
        private static bool LocalArrival(Unit u,double x,double y)
        {
            if(u.Path is not { Count:>0 } route) return false;
            (int X,int Y) end=default;
            foreach(var step in route)
            {
                if(Math.Abs(step.X-x)>LocalReach || Math.Abs(step.Y-y)>LocalReach) return false;
                end=step;
            }
            return end==(u.TargetX,u.TargetY);
        }

        private (bool Queue,bool Held) Parked(Unit u,double sx,double sy,CandidateGrid? grid,List<(int L,int T,int R,int B)> boxes,
            bool keepDestination=true,Unit? except=null)
        {
            bool sea=RidgeStats.Marine(u.Kind);
            bool ferryClaim=FerryBoardingClaim(u);
            int dx=sea ? layout.Marine.Separation*2 : TrafficX;
            int dy=sea ? dx : TrafficY;
            bool final=!sea && LocalArrival(u,sx,sy);
            bool queue=false,other=false,held=false;
            Span<uint> rows=grid==null ? default : grid.Selection();
            grid?.Detours(rows,this,u,dx,dy);
            // Detours only use parked field actors. Decode the complete
            // travel header and stop before any boarding passengers.
            var scan=new CandidateRows(rows,units.Count+(grid?.Passengers ?? 0),grid==null ? default : grid.OtherMedium(sea));
            for(int i=scan.Next();i>=0 && i<units.Count;i=scan.Next())
            {
                var v=units[i];
                if (v == u || v==except || v.Health <= 0 || v.Speed <= 0 || sea!=RidgeStats.Marine(v.Kind)) continue;
                int gap=Gap(u,v), r=gap+2, x=v.MapX, y=v.MapY;
                int extra = sea ? 0 : Math.Max(0, r - MixedGap - 2);
                if (Math.Abs(v.X-u.X)>dx+extra || Math.Abs(v.Y-u.Y)>dy+extra ||
                    (v.Seat != u.Seat && !RidgeVisible(u.Seat, v))) continue;
                // A worker settling onto an owned pickup can still occupy
                // the repaired boarding leg. Cover the actual last step to
                // its claim while repairing the rider's existing approach.
                bool pickup=ferryClaim && SettlingPickup(u,v,gap);
                if(!pickup && !HoldsPosition(u,v)) continue;
                // Only our own column can share its destination.
                bool together=final && v.Seat==u.Seat && v.State==Work.Move &&
                    v.Path is { Count:>0 } && v.TargetX==u.TargetX && v.TargetY==u.TargetY;
                if (keepDestination && Math.Abs(x - u.TargetX) <= r && Math.Abs(y - u.TargetY) <= r)
                {
                    // A wider road cannot free an occupied destination.
                    // Require actual overlap, not just the planning square.
                    // Recheck at each attempt, as in RidgeMove.
                    if(final && v.Seat==u.Seat && (together || !(v.Path?.Count>0)) &&
                        !RidgeConvoy.Large(v.Kind) && Distance2(v,u.TargetX,u.TargetY)<(long)gap*gap)
                        held=true;
                    continue;
                }
                if(Math.Abs(x-sx)<=r+1 && Math.Abs(y-sy)<=r+1) continue;
                var box=(L:x-r,T:y-r,R:x+r,B:y+r);
                if(pickup)
                {
                    var sweep=(L:Math.Min(x,v.TargetX)-r,T:Math.Min(y,v.TargetY)-r,
                        R:Math.Max(x,v.TargetX)+r,B:Math.Max(y,v.TargetY)+r);
                    // The rider may already occupy the worker's future
                    // stand. Keep the current body without enclosing the
                    // rider in a position the worker cannot yet enter.
                    if(sx<sweep.L-1 || sx>sweep.R+1 || sy<sweep.T-1 || sy>sweep.B+1) box=sweep;
                }
                boxes.Add(box);
                if(!final) continue;
                if(together) queue=true;
                else if(TrafficHit(sx,sy,u.TargetX,u.TargetY,box)) other=true;
            }
            return (queue && !other,held);
        }

        // Rejoin a known route just beyond parked actors. A route to the far
        // goal can go around an inlet when a short turn around a neighbour
        // is all that changed. Retain the original suffix and crossing choice.
        private bool RejoinPastTraffic(Unit u,RidgeMap map,double x,double y,
            List<(int L,int T,int R,int B)> boxes,bool queue,out bool pending,(int X,int Y)? departure=null)
        {
            pending=false;
            if(u.Path is not { Count:>0 } route) return false;
            List<(double X,double Y,int Gap)>? touching=null;
            const OrderFlags exactDirect=OrderFlags.Direct|OrderFlags.Exact;
            bool boarding=FerryBoardingClaim(u);
            if(boarding || u.State==Work.Move && (u.Flags&exactDirect)==exactDirect)
            {
                // Parked excludes squares containing the origin so the
                // graph can leave it. A rider just outside an actual body
                // still needs the exact swept gap while it escapes the box.
                var grid=candidates?.Ready(this,RidgePhase.Travel)==true ? candidates : null;
                Span<uint> rows=grid==null ? default : grid.Selection();
                grid?.Detours(rows,this,u,TrafficX,TrafficY);
                var scan=new CandidateRows(rows,units.Count,grid==null ? default : grid.OtherMedium(false));
                for(int i=scan.Next();i>=0 && i<units.Count;i=scan.Next())
                {
                    var other=units[i];
                    if(other==u || other.Seat!=u.Seat || other.Health<=0 || other.Speed<=0 ||
                        RidgeStats.Marine(other.Kind)) continue;
                    int gap=Gap(u,other);
                    if(Math.Abs(x-other.MapX)>gap+3 || Math.Abs(y-other.MapY)>gap+3 ||
                        !HoldsPosition(u,other) && !SettlingPickup(u,other,gap)) continue;
                    if(RidgeFleet.Obstructs(other.X,other.Y,x,y,x,y,gap) ||
                        RidgeFleet.Obstructs(other.MapX,other.MapY,Round(x),Round(y),Round(x),Round(y),gap)) continue;
                    (touching??=new()).Add((other.X,other.Y,gap));
                }
            }
            if(boxes.Count==0 && touching==null) return false;
            bool Free(double ax,double ay,double bx,double by)
            {
                foreach (var box in boxes)
                    if(TrafficHit(ax,ay,bx,by,box)) return false;
                if(touching!=null)
                    foreach(var body in touching)
                        if(RidgeFleet.Obstructs(body.X,body.Y,ax,ay,bx,by,body.Gap) ||
                            RidgeFleet.Obstructs(Round(body.X),Round(body.Y),Round(ax),Round(ay),Round(bx),Round(by),body.Gap))
                            return false;
                return true;
            }
            bool Open(double ax,double ay,double bx,double by) =>
                Free(ax,ay,bx,by) && map.TurnClear(u.Kind,ax,ay,bx,by);
            var front=route.Peek();
            pending=queue && !Open(x,y,u.TargetX,u.TargetY);
            if(route.Count==1)
            {
                // A sidestep can put the last corner behind a rail. Try a
                // swept local path to the shared goal. A separate blocker
                // on this leg keeps the wider route search available.
                if(!pending) return false;
                var bypass=new Stack<(int X,int Y)>();
                bypass.Push(front);
                if(!Battlefield.RejoinTrail(map,x,y,front,Open,bypass)) return false;
                if(departure is {} start) bypass.Push(start);
                if(!Committed(u) && !SafeTrip(u,bypass)) return false;
                u.SetPath(bypass);
                return true;
            }
            if (Free(x,y,front.X,front.Y)) return false;
            int skip=0;
            foreach (var p in route)
            {
                if (skip!=0 && Free(p.X,p.Y,p.X,p.Y))
                {
                    // Include the join for the threat check, then leave it in
                    // place on the original stack. Never cut a corner on trust.
                    var leg=new Stack<(int X,int Y)>();
                    leg.Push(p);
                    if (!Open(x,y,p.X,p.Y) && !Battlefield.RejoinTrail(map,x,y,p,Open,leg)) break;
                    if(departure is {} start) leg.Push(start);
                    if (!Committed(u) && !SafeTrip(u,leg)) break;
                    var steps=leg.ToArray();
                    for (int j=0;j<skip;j++) route.Pop();
                    for (int j=steps.Length-2;j>=0;j--) route.Push(steps[j]);
                    return true;
                }
                if (Math.Abs(p.X-x)>TrafficX || Math.Abs(p.Y-y)>TrafficY) break;
                skip++;
            }
            if(touching==null && !boarding || !Open(x,y,x,y)) return false;

            // A locally observed section of the next leg can be available
            // before the whole turn. Test the exact collinear join and sweep
            // the rest of that leg instead of replacing the distant route.
            const int pitch=RidgeMap.ReliefPitch/8;
            var prior=(X:Round(x),Y:Round(y));
            (int X,int Y) join=default;
            int keep=-1,index=0;
            double best=double.PositiveInfinity;
            bool straight=false;
            foreach(var p in route)
            {
                int skipped=index++;
                bool currentLeg=skipped==0;
                if(currentLeg && !boarding) { prior=p; continue; }
                int dx=p.X-prior.X,dy=p.Y-prior.Y;
                double enter=0,leave=1;
                if(!Battlefield.Clip(prior.X,dx,x-TrafficX,x+TrafficX,ref enter,ref leave) ||
                    !Battlefield.Clip(prior.Y,dy,y-TrafficY,y+TrafficY,ref enter,ref leave) || enter>=leave) break;
                int samples=Math.Max(1,(int)Math.Ceiling(Battlefield.Length(dx,dy)*(leave-enter)/pitch));
                for(int i=0;i<=samples;i++)
                {
                    double t=enter+(leave-enter)*i/samples;
                    var q=(X:Round(prior.X+dx*t),Y:Round(prior.Y+dy*t));
                    // The live origin can be fractional. On this leg keep
                    // its original head and check the complete new chord
                    // from the rounded station; no retained leg is cut.
                    if(q==prior || q==p || !currentLeg && (long)(q.X-prior.X)*dy!=(long)(q.Y-prior.Y)*dx ||
                        !Open(q.X,q.Y,p.X,p.Y)) continue;
                    bool direct=Open(x,y,q.X,q.Y);
                    double length=Battlefield.Length(x-q.X,y-q.Y);
                    if(!direct && straight || direct==straight && length>=best) continue;
                    (join,keep,best,straight)=(q,skipped,length,direct);
                }
                if(leave<1) break;
                prior=p;
            }
            if(keep<0) return false;
            var prefix=new Stack<(int X,int Y)>();
            prefix.Push(join);
            if(!straight && !Battlefield.RejoinTrail(map,x,y,join,Open,prefix)) return false;
            if(departure is {} back) prefix.Push(back);
            if(!Committed(u) && !SafeTrip(u,prefix)) return false;
            var repaired=prefix.ToArray();
            for(int i=0;i<keep;i++) route.Pop();
            for(int i=repaired.Length-1;i>=0;i--) route.Push(repaired[i]);
            return true;
        }

        // A small mover can sidestep inside a long body's turning
        // clearance forever. Tiny forward strides reset its own stall.
        // Require a mutual blockage on our own active orders and use
        // the vehicle's continuous stall as evidence of the deadlock.
        private static bool YieldToConvoy(Unit u,Unit other) =>
            u.Seat==other.Seat && other.Stalled>=Rate &&
            other.AvoidId==u.Id && u.AvoidId==other.Id &&
            other.Path is { Count:>0 } && RidgeConvoy.Large(other.Kind) &&
            !RidgeConvoy.Large(u.Kind) && !RidgeStats.Marine(u.Kind);

        // In a single-file aisle a laden carrier and an outgoing worker
        // can hold each other indefinitely. Back the empty worker to a
        // clear point beyond the oncoming leg. Keep the original route
        // and task. Normal movement checks every stride in both directions.
        private static bool SharedDelivery(Unit worker,Unit carrier) =>
            worker.Seat==carrier.Seat && worker.Kind==Hull.Worker && worker.State==Work.Gather &&
            worker.Cargo==0 && worker.NodeId>=0 && worker.NodeId==carrier.NodeId &&
            carrier.Kind==Hull.Worker && carrier.State==Work.Return && carrier.Cargo>0 &&
            !worker.RouteHeld && !carrier.RouteHeld &&
            worker.Path is { Count:>0 } && carrier.Path is { Count:>0 };

        private bool YieldToDelivery(Unit u,Unit v,bool immediate=false)
        {
            if (u.Kind!=Hull.Worker || v.Kind!=Hull.Worker || u.Seat!=v.Seat ||
                u.Cargo!=0 || v.Cargo<=0 || v.State!=Work.Return || !immediate && u.Stalled<Rate ||
                u.Path is not { Count:>0 } path || v.Path is not { Count:>0 } incoming ||
                v.RouteHeld || u.RouteHeld) return false;
            var next=path.Peek();
            var stop=incoming.Peek();
            double dx=u.X-next.X,dy=u.Y-next.Y;
            double length=Math.Sqrt(dx*dx+dy*dy);
            if (length<1 || (u.X-v.X)*dx+(u.Y-v.Y)*dy<=0 ||
                (stop.X-v.X)*dx+(stop.Y-v.Y)*dy<=0) return false;
            dx/=length; dy/=length;
            double forward=(stop.X-u.X)*dx+(stop.Y-u.Y)*dy;
            int gap=Gap(u,v);
            bool finalLeg=incoming.Count==1 && SharedDelivery(u,v);
            if (forward>LocalReach || immediate && forward>0 && !finalLeg) return false;
            bool north=NorthernJob(u);
            if(forward>0 && north && !finalLeg) return false;
            var target=(X:Round(u.X+dx*(forward+gap+2)),Y:Round(u.Y+dy*(forward+gap+2)));
            if(forward<=0 || finalLeg)
            {
                if(u.NodeId<0 || u.NodeId!=v.NodeId) return false;
                var turns=incoming.GetEnumerator();
                turns.MoveNext();
                var after=turns.MoveNext() ? turns.Current : stop;
                if (ClearIncoming(u.X,u.Y)) return false;
                if(immediate && path.Count==2 && incoming.Count>1 && u.Slot!=v.Slot && next==stop &&
                    SharedDelivery(u,v) && PassSharedTurn()) return true;
                // Reversing on the approach can leave the empty worker
                // beside the busy leg. First offer the nearest shoulder of
                // the actual turn, then the reverse of its own approach.
                double sx=after==stop ? stop.Y-v.Y : after.Y-stop.Y;
                double sy=after==stop ? v.X-stop.X : stop.X-after.X;
                double side=Math.Sqrt(sx*sx+sy*sy);
                bool Shoulder(out (int X,int Y) point)
                {
                    point=default;
                    if(side<1) return false;
                    double sign=(u.X-stop.X)*sx+(u.Y-stop.Y)*sy<0 ? -1 : 1;
                    return Retreat(sign*sx/side,sign*sy/side,out point);
                }
                return Shoulder(out target) && TakeYield(target) ||
                    Retreat(dx,dy,out target) && TakeYield(target);

                bool PassSharedTurn()
                {
                    var outbound=path.GetEnumerator();
                    outbound.MoveNext();
                    outbound.MoveNext();
                    var pickup=outbound.Current;
                    double ax=after.X-stop.X,ay=after.Y-stop.Y;
                    double leg=Battlefield.Length(ax,ay);
                    if(leg<1 || v.Speed<=0 || u.Speed<=0 ||
                        (pickup.X-stop.X)*ax+(pickup.Y-stop.Y)*ay>0 ||
                        Battlefield.Length(pickup.X-stop.X,pickup.Y-stop.Y)>gap) return false;
                    double nx=ay/leg,ny=-ax/leg;
                    double lateral=(u.X-stop.X)*nx+(u.Y-stop.Y)*ny;
                    if(lateral<0) { nx=-nx; ny=-ny; lateral=-lateral; }
                    // Keep advancing along the open shoulder instead of
                    // turning back into the occupied waypoint. Leave enough
                    // lateral room to clear the returning hull on entry.
                    double clearance=gap+2+Math.Max(0,gap-lateral)/3;
                    if(clearance<=lateral) return false;
                    var shoulder=(X:Round(stop.X+nx*clearance),Y:Round(stop.Y+ny*clearance));
                    double travel=Battlefield.Length(shoulder.X-u.X,shoulder.Y-u.Y);
                    double entry=travel*Math.Max(0,gap+2-lateral)/(clearance-lateral);
                    if(travel>LocalReach ||
                        entry/u.Speed>=Battlefield.Length(stop.X-v.X,stop.Y-v.Y)/v.Speed ||
                        !ClearIncoming(shoulder.X,shoulder.Y)) return false;
                    return TakeYield(shoulder,pickup);
                }

                bool ClearIncoming(double px,double py) =>
                    !RidgeFleet.Obstructs(px,py,v.X,v.Y,stop.X,stop.Y,gap+2) &&
                    !RidgeFleet.Obstructs(px,py,stop.X,stop.Y,after.X,after.Y,gap+2);

                bool Retreat(double rx,double ry,out (int X,int Y) point)
                {
                    point=default;
                    double high=gap+2,low=0;
                    if(!ClearIncoming(Round(u.X+rx*high),Round(u.Y+ry*high))) return false;
                    while(high-low>1)
                    {
                        double middle=(high+low)/2;
                        if(ClearIncoming(Round(u.X+rx*middle),Round(u.Y+ry*middle))) high=middle;
                        else low=middle;
                    }
                    point=(Round(u.X+rx*high),Round(u.Y+ry*high));
                    return point!=(u.MapX,u.MapY);
                }
            }
            return TakeYield(target);

            bool TakeYield((int X,int Y) point,(int X,int Y)? bypass=null)
            {
                var rejoin=bypass??next;
                var known=PassagePlan(u,u.X,u.Y);
                if (!known.TurnClear(u.Kind,u.X,u.Y,point.X,point.Y) ||
                    !known.TurnClear(u.Kind,point.X,point.Y,rejoin.X,rejoin.Y) ||
                    RidgeFleet.Obstructs(v.X,v.Y,u.X,u.Y,point.X,point.Y,gap)) return false;
                using var lease=new DetourScratch(this);
                var boxes=lease.Boxes;
                Parked(u,u.X,u.Y,candidates?.Ready(this,RidgePhase.Travel)==true ? candidates : null,boxes,
                    except:forward<=0 || finalLeg ? v : null);
                foreach (var box in boxes)
                    if (TrafficHit(u.X,u.Y,point.X,point.Y,box)) return false;
                if (!Committed(u))
                {
                    var turn=new Stack<(int X,int Y)>(2);
                    turn.Push(rejoin);
                    turn.Push(point);
                    if (north ? !HarvestSafe(u.Seat,known,u.Speed,u.MapX,u.MapY,turn) : !SafeTrip(u,turn)) return false;
                }
                if(bypass.HasValue) path.Pop();
                path.Push(point);
                return true;
            }
        }

        // Spread retries by actor. Step admission reads the longest wait.
        private const int RetrySpread=11, LongestRetry=Rate+RetrySpread-1;
        private static int RetryDelay(Unit u) => Rate+u.Id%RetrySpread;

        private bool GiveWayToDelivery(Unit worker,Unit carrier)
        {
            if(searches==0 || worker.Retry>Tick || !YieldToDelivery(worker,carrier,immediate:true)) return false;
            searches--;
            worker.Retry=Tick+RetryDelay(worker);
            worker.Turn=worker.AvoidId=0;
            RouteResult(worker,RidgeRouteSignal.RetryPlanned,true);
            return true;
        }

        private bool Detour(Unit u, Unit? trappedBy = null, (int X,int Y)? exit = null)
        {
            if (u.Retry > Tick) return false;
            if (searches == 0) return RouteResult(u,RidgeRouteSignal.RetryDeferred,false);
            searches--;
            int delay=RetryDelay(u);
            int previous=u.Retry-delay;
            u.Retry=Tick+delay;
            if (trappedBy!=null && YieldToDelivery(u,trappedBy))
            {
                u.Turn=u.AvoidId=0;
                return RouteResult(u,RidgeRouteSignal.RetryPlanned,true);
            }
            // A stalled worker can have a live order while inside a
            // long vehicle's turning circle. Both need room to back out
            // before either can follow the detour around the other's body.
            // A boarding rider can be pinned beside a worker's final short
            // pickup step even though that worker still has a live path.
            if (trappedBy != null && u.Stalled >= Rate / 2 &&
                (trappedBy.Seat!=u.Seat || !(trappedBy.Path?.Count > 0) || HoldsPosition(u,trappedBy) &&
                    (RidgeConvoy.Large(u.Kind) || RidgeConvoy.Large(trappedBy.Kind)) ||
                    FerryBoardingClaim(u) && SettlingPickup(u,trappedBy,Gap(u,trappedBy))) &&
                (trappedBy.Seat == u.Seat || RidgeVisible(u.Seat, trappedBy)))
                exit = LeaveSquare(u, trappedBy);
            double sx = exit.HasValue ? exit.Value.X : u.X;
            double sy = exit.HasValue ? exit.Value.Y : u.Y;
            var departure=exit.HasValue && FerryBoardingClaim(u) ? exit : null;
            var path=PlanDetour(u,sx,sy,!exit.HasValue || departure.HasValue,previous,out bool rejoined,departure);
            if (!rejoined)
            {
                if (path==null) return RouteResult(u,RidgeRouteSignal.RetryFailed,false);
                if (exit.HasValue) path.Push(exit.Value);
                u.SetPath(path);
            }
            u.Turn = u.AvoidId = 0;
            return RouteResult(u,RidgeRouteSignal.RetryPlanned,true);
        }

        // Broaden a persistent queue once per trip across the local search
        // square and back. Compare the actual prior retry, not an exact tick
        // modulus that a deferred mover could miss. Stagger by actor. Retry
        // and the authoritative speed already survive save, wire and replay.
        private static bool WiderSearch(int previous,int tick,int id,int speed,int stalled)
        {
            if(previous<0) return false;
            long period=(4L*LocalReach*Rate+speed-1)/speed;
            long offset=(long)id*Rate;
            // A stale retry from an earlier, unobstructed part of this
            // same trip is not a continuing jam. A stalled actor that
            // missed an entire period under load still gets its turn.
            if(tick-previous>=period && stalled==0) return false;
            return (previous+offset)/period!=(tick+offset)/period;
        }

        private Stack<(int X,int Y)>? PlanDetour(Unit u,double sx,double sy,bool repair,int previous,out bool rejoined,
            (int X,int Y)? departure)
        {
            var grid=candidates?.Ready(this,RidgePhase.Travel)==true ? candidates : null;
            using var lease=new DetourScratch(this);
            var boxes=lease.Boxes;
            var traffic=Parked(u,sx,sy,grid,boxes);
#if CROSSING_SPATIAL_SHADOW
            if(grid!=null)
            {
                using var reference=new DetourScratch(this);
                var expected=Parked(u,sx,sy,null,reference.Boxes);
                if(traffic!=expected || !System.Linq.Enumerable.SequenceEqual(boxes,reference.Boxes))
                    throw new InvalidOperationException($"Detour mismatch for {u.Id} at {Tick}.");
            }
#endif
            bool sea=RidgeStats.Marine(u.Kind);
            bool pending=false;
            rejoined=repair && !sea && !RidgeConvoy.Large(u.Kind) && !NorthernJob(u) &&
                RejoinPastTraffic(u,PassagePlan(u,sx,sy),sx,sy,boxes,traffic.Queue,out pending,departure);
            if (rejoined || pending && (traffic.Held || !WiderSearch(previous,Tick,u.Id,u.Speed,u.Stalled)))
                return null;
            if(u.Kind==Hull.Thimble && u.Cargo>0 && HarvestChute(u.Seat,u.Detail.Partner,sx,sy,grid) is RidgeSite chute)
                return RidgeActions.FromChute(this,PassagePlan(u,sx,sy),chute,sx,sy,TravelHeading(u),u.TargetX,u.TargetY,boxes);
            return sea ? RidgeFleet.Plan(TravelFor(u.Seat),sx,sy,u.TargetX,u.TargetY,u.Seat,boxes,this) :
                u.Kind==Hull.Thimble && u.Detail.Mode==FieldOp.Transfer && !u.Returning &&
                    Find(u.Detail.Partner) is { Kind: Hull.Sifter } rig ?
                    RidgeActions.ToChute(this,PassagePlan(u,sx,sy),SiteOf(rig),u.Kind,sx,sy,u.TargetX,u.TargetY,TravelHeading(u),boxes) :
                RidgeConvoy.Large(u.Kind) ? RidgeConvoy.Plan(this,PassagePlan(u,sx,sy),u.Kind,sx,sy,u.TargetX,u.TargetY,boxes,TravelHeading(u)) :
                NorthernJob(u)
                ? FrontierCampus.Plan(NorthReport(u),u.Speed,sx,sy,u.TargetX,u.TargetY,boxes,this)
                : RidgeConvoy.Plan(this,PassagePlan(u,sx,sy),u.Kind,sx,sy,u.TargetX,u.TargetY,boxes);
        }

        private bool Walkable(Unit u, double x, double y) =>
            RidgeStats.Marine(u.Kind) ? RidgeFleet.Clear(CurrentPassages,u.Seat,u.X,u.Y,x,y) :
                RidgeConvoy.Clear(CurrentPassages,u.Kind,u.X,u.Y,x,y,TravelHeading(u));

        // Look one body radius ahead while there is still room to use the
        // corner graph. A square obstacle cannot enclose either graph endpoint.
        private bool ParkedAhead(Unit u,double x,double y,CandidateGrid? march,int index,in TravelBlockers blockers)
        {
            // An out-of-box preview takes the ordinary grid query.
            var v=Conflict(u,x,y,marchIndex:march==null ? -1 : index,blockers:in blockers);
            if(v==null) return false;
            // The existing corner sweep can see the crossing before the
            // two hulls meet. Yield while there is still room to leave the
            // lane. GiveWay checks both live jobs and the return corridor,
            // and spends the same budget as an ordinary local detour.
            if(SharedDelivery(u,v) &&
                (v.Path!.Count==1 || u.Slot!=v.Slot && u.Path!.Count>1 && u.Path.Peek()==v.Path.Peek()) &&
                GiveWayToDelivery(u,v)) return true;
            if (!HoldsPosition(u,v) || (v.Seat != u.Seat && !RidgeVisible(u.Seat, v))) return false;
            int edge = Gap(u, v) + 3;
            if (Math.Max(Math.Abs(u.X - v.X), Math.Abs(u.Y - v.Y)) <= edge ||
                Math.Max(Math.Abs(u.TargetX - v.X), Math.Abs(u.TargetY - v.Y)) <= edge) return false;
            // A hauler service stop is shorter than many corner previews.
            // Replanning for each end of the shuttle can send the same
            // builder around a parked row indefinitely. Use only our own
            // active job and defer until contact is possible. Live sweeps
            // and stalled-route recovery still enforce the physical gap.
            if (v.Seat==u.Seat && v.Kind==Hull.Worker && v.NodeId>=0 &&
                !v.RouteHeld && !(v.Path?.Count>0))
            {
                int dwell=v.State==Work.Gather ? (v.WorkTicks>0 ? v.WorkTicks : Config.GatherTicks) :
                    v.State==Work.Return && v.Receiver>0 && !ColdShop(v.Seat) ? 1 : 0;
                double reach=edge+(double)u.Speed*dwell/Rate;
                if (dwell>0 && Distance2(u,v.MapX,v.MapY)>reach*reach) return false;
            }
            return Detour(u);
        }

        // A waiting unit holds its footprint. Keep the same passing side through
        // contact. Opposite directions naturally take opposite sides head-on.
        private bool Pass(Unit u, Unit other, double vx, double vy, double step,
            ReadOnlySpan<(double X,double Y)> before,ref CandidateGrid.SweepMask mask,int marchIndex,in TravelBlockers blockers,
            bool covered)
        {
            double nx = u.X - other.X, ny = u.Y - other.Y;
            double length = Math.Sqrt(nx * nx + ny * ny);
            if (length < .001) return false;
            if (u.AvoidId != other.Id)
            {
                u.AvoidId = other.Id;
                u.Turn = nx * vy - ny * vx > 0 ? 1 : -1;
                if (!RidgeStats.Marine(u.Kind) && HoldsPosition(u,other) && Math.Abs(nx) > .001)
                {
                    // Choose a rail only when the parked vehicle actually
                    // occupies one of this seat's known deck corridors.
                    var known=TravelFor(u.Seat);
                    foreach(int i in known.BuiltMask)
                    {
                        if(Math.Abs(other.X-known.SpanX(i))>=known.SpanHalfLength(i)) continue;
                        double side=other.Y-known.SpanYAt(i,other.X);
                        int width=known.LaneClearance(i);
                        if(Math.Abs(side)>width) continue;
                        int room=width-Gap(u,other);
                        if(side < -room) u.Turn=Math.Sign(nx);
                        else if(side > room) u.Turn=-Math.Sign(nx);
                        break;
                    }
                }
            }
            bool yieldEarly=!HoldsPosition(u,other) && u.Stalled<Rate/2;
            for (int side = 0; side < 2; side++)
            {
                mask.Last=side==1 || yieldEarly;
                int turn = side == 0 ? u.Turn : -u.Turn;
                double x = u.X - turn * ny * step / length;
                double y = u.Y + turn * nx * step / length;
                // A tangent is a temporary diversion. A large hull may fit
                // straight into a slot it cannot turn out of on the next tick.
                // The matched proposal proved the entire sealed rectangle
                // clear, including this unchanged start. Only reuse terrain
                // for a tangent still inside it. Always resolve live traffic.
                bool large=RidgeConvoy.Large(u.Kind);
                bool clear=covered && !large && blockers.Kinds.Read(candidates!,marchIndex).Contains(x,y);
                CheckPassingGround(u,marchIndex,x,y,covered,clear);
                if (!clear && !Walkable(u,x,y) ||
                    large && !CurrentPassages.TurnClear(u.Kind,x,y,x,y) ||
                    Conflict(u,x,y,ref mask,before,marchIndex,blockers:in blockers) != null ||
                    !EscortAllowsDisplacement(u,x,y,alternate:true))
                {
                    // At a rail, let the oncoming mover take the open side.
                    if(yieldEarly) return false;
                    continue;
                }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                if(side==1 && candidates?.Ready(this,RidgePhase.Travel)==true)
                    ++candidates.TrafficWork.SecondPassed;
#endif
                u.X = x;
                u.Y = y;
                u.Turn = turn;
                return true;
            }
            return false;
        }

        // The same arithmetic feeds prepared movement and any order that
        // changes after the cut. Keep continuous centres through the sweep.
        private readonly struct Stride
        {
            internal const double ArrivalTolerance=.001;
            internal readonly double X,Y,VX,VY,Distance;
            internal readonly bool End;
            internal Stride(double x,double y,(int X,int Y) p,int speed)
            {
                double dx=p.X-x,dy=p.Y-y;
                Distance=Math.Sqrt(dx*dx+dy*dy);
                if(Distance<ArrivalTolerance) { X=x; Y=y; VX=VY=0; End=true; return; }
                double step=Math.Min(Distance,(double)speed/Rate);
                VX=dx/Distance; VY=dy/Distance;
                End=step==Distance;
                X=End ? p.X : x+step*VX;
                Y=End ? p.Y : y+step*VY;
            }
        }

        private sealed partial class CandidateGrid
        {
            // Borrow the sealed route prefix once for the ordered writer.
            // A rank follows roster order even after a packed-row swap.
            // Proof state stays live through this read-only view. Publication
            // and invalidation still go through the grid's owning column.
            internal readonly ref struct GroundRanks
            {
                private readonly CandidateGrid? source;
                private readonly ReadOnlySpan<TravelBox> boxes;
                private readonly ReadOnlySpan<int> pages,neighbors;

                internal GroundRanks(Duel game)
                {
                    source=null;
                    pages=neighbors=default;
                    boxes=default;
                    var grid=game.candidates;
                    if(grid==null || !grid.routesSealed || grid.Passengers!=0 ||
                        !grid.Ready(game,RidgePhase.Travel)) return;
                    if(grid.marchCount!=game.units.Count || grid.routeRoster!=game.units.MembershipVersion ||
                        grid.routeMap!=game.CurrentPassages || grid.routeMap!.Scale!=game.Scale)
                        throw new InvalidOperationException("Stale travel ranks.");
                    grid.RequireUnborrowed();
                    boxes=grid.routes.Span.Slice(0,grid.marchCount);
                    // Attachment and reservation finish before the join.
                    // ReserveRoutes refuses an active borrow. A pending
                    // page cannot become usable until the next reservation.
                    // Live rank writes remain visible here.
                    if(grid.allocatedPages!=0)
                    {
                        pages=grid.pages.Span.Slice(0,CandidateWords(grid.marchCount));
                        neighbors=grid.neighbors.Span.Slice(0,checked(grid.allocatedPages*PageRanks*NeighborSlots));
                    }
                    source=grid;
                    grid.borrowed=true;
                }

                internal void Release()
                {
                    if(source!=null) source.borrowed=false;
                }

                internal bool Holds(CandidateGrid grid) => grid==source;

                internal bool Matches(Duel game,CandidateGrid grid) =>
                    Holds(grid) && grid==game.candidates && grid.routesSealed && grid.Passengers==0;

                internal ref readonly TravelBox Read(CandidateGrid grid,int slot) =>
                    ref (source==grid ? ref boxes[slot] : ref grid.routes[slot]);

                internal ReadOnlySpan<int> DecodeNeighbors(CandidateGrid grid,int slot,ushort traffic,out int first)
                {
                    first=-1;
                    if(traffic>=Single) first=traffic-Single;
                    else if(traffic!=Empty)
                    {
                        var ranks=Listed(grid,slot);
                        first=ranks[0];
                        return ranks.Slice(1,traffic-ListStart);
                    }
                    return default;
                }

                internal ReadOnlySpan<int> Listed(CandidateGrid grid,int slot)
                {
                    if(source!=grid) return grid.NeighborRow(slot);
                    if((uint)slot>=(uint)boxes.Length) throw new ArgumentOutOfRangeException(nameof(slot));
                    int page=pages[slot>>5];
                    return neighbors.Slice(NeighborOffset(page,slot),NeighborSlots);
                }

                internal bool Covers(CandidateGrid grid,int slot,Hull kind,(double X,double Y) from,double x,double y)
                {
                    ref readonly var box=ref Read(grid,slot);
                    return box.Covers(kind,true,from.X,from.Y) && box.Contains(x,y);
                }

                internal Hull this[int rank] => boxes[rank].Kind;
            }

            // Preparation writes only unowned neighbor slices. The live
            // ordered reader still decides clearance against each blocker.
            internal readonly struct MarchProof
            {
                internal readonly bool Clear,Ground;
                internal readonly ushort Traffic;
                internal readonly int Visited;
                internal bool OverBudget => Traffic==Overflow;
                internal MarchProof(bool clear,bool ground,ushort traffic,int visited)
                { Clear=clear; Ground=ground; Traffic=traffic; Visited=visited; }
            }

            internal MarchProof Propose(Span<uint> rows,int slot,Hull kind,int heading,
                (double X,double Y) from,in Stride step)
            {
                var map=routeMap!;
                ref readonly var box=ref routes[slot];
                bool onRoute=box.Contains(step.X,step.Y);
                bool ground=onRoute && (box.Terrain==Clearance.Clear || box.Terrain==Clearance.Unknown &&
                    map.OpenTravel(kind,box.L,box.T,box.R,box.B));
                bool clear=ground || RidgeConvoy.Clear(map,kind,from.X,from.Y,step.X,step.Y,heading);
                bool traffic=clear && onRoute && Passengers==0 && box.Traffic==0 && !box.Deferred;
                int visited=0;
                ushort result=traffic ? GatherNeighbors(rows,slot,out visited) : (ushort)0;
                return new MarchProof(clear,ground,result,visited);
            }

            // A hold depends on earlier movements. Never predict that
            // decision in preparation. Defer the next gather to first use
            // while the same envelope survives. A release still performs
            // the exact ordered test and can publish a fresh list.
            internal void Held(int slot) => routes[slot].Deferred=true;

            // These observations belong only to the matched forward sweep.
            // Unknown includes deferred gathers, spills and blocked terrain.
            internal enum ForwardStep : byte { Unknown, FreshEmpty, ReusedEmpty, Escaped, Listed }

            // A rejected proposal cannot become a persistent proof. Its
            // immutable rows can still supplement escaped actors during
            // this matched leg only, after all worker writes have joined.
            internal (ushort Preview,ForwardStep Step) AcceptProof(int slot,in MarchProof proof,
                in GroundRanks ranks=default,bool forward=false)
            {
                ref readonly var box=ref ranks.Read(this,slot);
                var terrain=proof.Ground ? Clearance.Clear : Clearance.Check;
                if(box.Deferred || box.Terrain!=terrain)
                {
                    ref var update=ref routes[slot];
                    update.Deferred=false;
                    update.Terrain=terrain;
                }
                if(proof.Traffic==0)
                {
                    if(!forward || box.Traffic!=Empty) return default;
                    return (0,EscapedNear(box) ? ForwardStep.Escaped :
                        box.Fresh ? ForwardStep.FreshEmpty : ForwardStep.ReusedEmpty);
                }
                if(!EscapedNear(box))
                {
                    PublishNeighbors(slot,proof.Traffic);
                    if(!forward || !Complete(proof.Traffic)) return default;
                    return (0,proof.Traffic==Empty ? ForwardStep.FreshEmpty : ForwardStep.Listed);
                }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                ++TrafficWork.Rejected;
#endif
                return (proof.Traffic,ForwardStep.Unknown);
            }
        }

        private sealed partial class MarchBatch
        {
            private readonly struct Leg
            {
                internal readonly int Slot,Id,Speed,Heading;
                internal readonly Hull Kind;
                internal readonly (int X,int Y) Goal;
                internal Leg(int slot,Unit u,int speed,(int X,int Y) goal)
                {
                    Slot=slot; Id=u.Id; Kind=u.Kind; Speed=speed;
                    Heading=TravelHeading(u); Goal=goal;
                }
            }

            private readonly PhaseList<Leg> legs=new(ColumnUse.Movement);
            private readonly PhaseColumn<int> offsets=new(ColumnUse.Movement);
            // One roster cut. The ordered handler and the two collision
            // media have different membership (idle actors still block).
            private readonly PhaseColumn<uint> membership=new(ColumnUse.Movement,bits:true);
            private int words,handlers;
            private bool joined;
            private ulong generation;
            private ulong members,writes,routeGeneration;
            private long revision;
            private readonly PhaseColumn<(Stride Step,CandidateGrid.MarchProof Proof)> steps=new(ColumnUse.Movement);
            private readonly PhaseColumn<uint> scratch=new(ColumnUse.Movement,bits:true);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            private readonly PhaseColumn<(int Built,int Overflow,long Visited)> gathers=new(ColumnUse.Movement);
#endif
            private PhaseColumn<(double X,double Y)> origins=null!;
            private CandidateGrid? grid;
            private RidgeMap? map;
            private readonly Action<int,int> evaluate;
            private readonly Action discard;
            internal MarchBatch() { evaluate=Evaluate; discard=Discard; }

            internal void Begin(Duel game,PhaseColumn<(double X,double Y)> before)
            {
                if(origins!=null || game.Phase!=RidgePhase.Travel || !ReferenceEquals(before,game.travelOrigins))
                    throw new InvalidOperationException("Invalid travel owner or phase.");
                legs.Begin(game,game.units.Count);
                offsets.Reserve(game,game.units.Count);
                words=CandidateWords(game.units.Count);
                membership.Reserve(game,checked(3*words));
                handlers=-1;
                members=game.units.MembershipVersion;
                writes=game.units.Hot.ReportVersion;
                revision=game.Revision;
                origins=before;
            }

            internal Span<uint> Masks => origins==null ?
                throw new InvalidOperationException("Retired travel masks.") : membership.Span.Slice(0,3*words);
            internal void RequireOrigins(Span<(double X,double Y)> rows,int count)
            {
                if(origins==null || handlers>=0 || rows.Length!=count ||
                    !rows.Overlaps(origins.Span,out int offset) || offset!=0)
                    throw new InvalidOperationException("Invalid travel origins.");
            }
            internal void Gathered(int active) => handlers=active;
            internal void CheckCut(Duel game)
            {
                if(handlers<0 || game.Phase!=RidgePhase.Travel || origins==null ||
                    !ReferenceEquals(game.travelOrigins,origins) || game.Revision!=revision ||
                    game.units.MembershipVersion!=members || game.units.Hot.ReportVersion!=writes)
                    throw new InvalidOperationException("Stale travel membership.");
            }
            internal ReadOnlySpan<(double X,double Y)> Start => origins.Span;
            internal ReadOnlySpan<uint> Sea => Masks.Slice(words,words);
            internal ReadOnlySpan<uint> Land => Masks.Slice(2*words,words);

            // One pass over the words plus one extraction and one visit
            // per handler. Keep the linear slot walk for dense rosters.
            internal ReadOnlySpan<uint> Sparse(int count) =>
                2*handlers+words<count ? Masks.Slice(0,words) : default;
            internal int Handlers => handlers;

            // One writer fills all entries alongside the origin cut. Zero
            // skips only this actor's commit. Negative entries need the
            // ordered handler and positive entries also name a proposal.
            internal Span<int> Slots => origins==null ?
                throw new InvalidOperationException("Retired travel cut.") : offsets.Span;
            internal int Add(int slot,Unit u,int speed,(int X,int Y) goal)
            {
                legs.Add(new Leg(slot,u,speed,goal));
                return legs.Count;
            }

            internal void Prepare(Duel game)
            {
                joined=false;
                if(legs.Count<CandidateGrid.MinRoster || game.candidates?.Ready(game,RidgePhase.Travel)!=true) return;
                int blocks=(legs.Count+CandidateGrid.MinRoster-1)/CandidateGrid.MinRoster;
                int lanes=game.CandidateKernel.Serial ? 1 : RidgePreparation.Lanes(blocks);
                grid=game.candidates!;
                map=game.CurrentPassages;
                routeGeneration=grid.RouteGeneration;
                steps.Reserve(game,legs.Count);
                scratch.Reserve(game,checked(lanes*grid.Words));
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                var totals=gathers.Reserve(game,lanes);
                totals.Clear();
                try
                {
#endif
                    RidgePreparation.RunBlocks(blocks,lanes,evaluate,discard);
                    generation=checked(generation+1);
                    joined=true;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                }
                finally
                {
                    // RunBlocks joins even on failure. Include completed
                    // work from a discarded attempt and any serial retry.
                    foreach(var lane in totals)
                    {
                        grid.TrafficWork.Prepared+=lane.Built;
                        grid.TrafficWork.Overflow+=lane.Overflow;
                        grid.TrafficWork.Gathered+=lane.Visited;
                    }
                }
#endif
            }

            partial void PreparedBlock(int block);

            private void Evaluate(int lane,int block)
            {
                var index=grid!;
                var rows=scratch.Span.Slice(lane*index.Words,index.Words);
                var jobs=legs.Rows;
                ReadOnlySpan<(double X,double Y)> from=origins.Span;
                var results=steps.Span;
                int first=block*CandidateGrid.MinRoster;
                int end=Math.Min(jobs.Length,first+CandidateGrid.MinRoster);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                var work=gathers[lane];
                try
                {
#endif
                    for(int i=first;i<end;i++)
                    {
                        ref readonly var job=ref jobs[i];
                        var p=from[job.Slot];
                        var step=new Stride(p.X,p.Y,job.Goal,job.Speed);
                        var proof=step.Distance<Stride.ArrivalTolerance ? default :
                            index.Propose(rows,job.Slot,job.Kind,job.Heading,p,step);
                        results[i]=(step,proof);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        if(proof.Traffic==0) continue;
                        ++work.Built;
                        if(proof.OverBudget) ++work.Overflow;
                        work.Visited+=proof.Visited;
#endif
                    }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                }
                finally { gathers[lane]=work; }
#endif
                PreparedBlock(block);
            }

            // Borrow the published leg columns once, after the worker join.
            // Only this writer can retire or retry the batch. A later join
            // may reuse the same buffers, even within the same phase.
            internal readonly ref struct Joined
            {
                private readonly MarchBatch? owner;
                private readonly ulong generation;
                private readonly ReadOnlySpan<Leg> jobs;
                private readonly ReadOnlySpan<(Stride Step,CandidateGrid.MarchProof Proof)> results;
                private readonly ReadOnlySpan<(double X,double Y)> starts;
                internal readonly ReadOnlySpan<int> Slots;

                internal Joined(Duel game,MarchBatch? batch)
                {
                    this=default;
                    if(batch==null) return;
                    batch.CheckCut(game);
                    int count=game.units.Count;
                    Slots=batch.Slots.Slice(0,count);
                    if(!batch.joined) return;
                    owner=batch;
                    if(batch.grid!=game.candidates || batch.grid!.RouteGeneration!=batch.routeGeneration)
                        throw new InvalidOperationException("Expired travel cut.");
                    generation=batch.generation;
                    jobs=batch.legs.Rows;
                    if(jobs.Length!=batch.legs.Count) throw new InvalidOperationException("Incomplete march legs.");
                    starts=batch.Start.Slice(0,count);
                    results=batch.steps.Span.Slice(0,jobs.Length);
                }

                internal void Held(int slot)
                {
                    if(owner!=null && owner.joined && owner.generation==generation && Slots[slot]>0)
                        owner.grid!.Held(slot);
                }

                // Match the live state after holds and redirects. A changed
                // leg takes the same exact local stride as an unprepared one.
                internal bool TryStep(Duel game,int slot,Unit actor,(int X,int Y) goal,
                    (double X,double Y) from,int speed,out Stride step,out CandidateGrid.MarchProof proof)
                {
                    step=default; proof=default;
                    if(owner==null || !owner.joined || generation!=owner.generation ||
                        owner.grid!=game.candidates || owner.map!=game.CurrentPassages ||
                        owner.revision!=game.Revision || owner.members!=game.units.MembershipVersion ||
                        owner.grid?.Ready(game,RidgePhase.Travel)!=true) return false;
                    int i=Slots[slot]-1;
                    if((uint)i>=(uint)jobs.Length) return false;
                    ref readonly var leg=ref jobs[i];
                    if(leg.Slot!=slot || leg.Goal!=goal || leg.Id!=actor.Id || leg.Kind!=actor.Kind ||
                        leg.Speed!=speed || leg.Heading!=TravelHeading(actor) || starts[slot]!=from) return false;
                    (step,proof)=results[i];
                    return true;
                }
            }

            private void Discard() => steps.Span.Slice(0,legs.Count).Clear();
            internal void Release()
            {
                joined=false;
                grid=null; map=null; origins=null!;
                handlers=-1;
                legs.Clear();
            }
        }

        private readonly PhaseColumn<(double X,double Y)> travelOrigins=new(ColumnUse.Movement);
        private MarchBatch? marchBatch;

        partial void CheckPassingGround(Unit u,int slot,double x,double y,bool covered,bool clear);
        partial void CountClearStep(CandidateGrid grid);
        partial void CountForward(CandidateGrid grid,bool endpoint);

        // True only on committing the exact covered endpoint. Steering,
        // terrain fallback and side steps go through ordinary displacement.
        private bool RidgeMove(Unit u,ReadOnlySpan<(double X,double Y)> before,int index,in MarchBatch.Joined plans,
            in TravelBlockers blockers,ref double mx,ref double my)
        {
            var path=u.Path;
            bool live=blockers.Ready(this,u);
            int speedNow=live ? blockers.Speed[u.Row] : u.Speed;
            if((live ? blockers.Health[u.Row] : u.Health)<=0 || speedNow<=0 || path==null || path.Count==0) return false;
            double sx=live ? blockers.X[u.Row] : u.X,sy=live ? blockers.Y[u.Row] : u.Y;
            var p=path.Peek();
            // A graph corner may be inside a parked footprint. Avoid the
            // corner before entering the wedge between that unit and a wall.
            bool prepared=plans.TryStep(this,index,u,p,(sx,sy),speedNow,out var stride,out var proof);
            if(!prepared) stride=new Stride(sx,sy,p,speedNow);
            double distance=stride.Distance;
            if (distance < Stride.ArrivalTolerance) { path.Pop(); return false; }
            double speed=(double)speedNow/Rate,vx=stride.VX,vy=stride.VY;
            double x=stride.X,y=stride.Y;
            // Ground was proved only inside this actor's sealed box.
            // TryStep matched the cut, start, goal, speed and heading.
            // Keep the full checks when a route observer can intervene.
            bool covered=prepared && proof.Ground && RouteObserved==null &&
                blockers.Kinds.Holds(candidates!);
            var march=covered || candidates?.Ready(this,RidgePhase.Travel)==true &&
                candidates.OnRoute(index,u.Kind,(sx,sy),x,y,in blockers.Kinds)
                ? candidates : null;
            var accepted=prepared && march!=null
                ? march.AcceptProof(index,proof,in blockers.Kinds,covered) : default;
            if (u.Retry <= Tick && searches > 0)
            {
                bool sea=RidgeStats.Marine(u.Kind);
                int look=sea?layout.Marine.HullRadius:Math.Max(1500,Scale.Radius(u.Kind));
                if (path.Count > 1 && distance < (sea?layout.Marine.Separation:7200) && ParkedAhead(u,p.X,p.Y,march,index,in blockers)) return false;
                if (distance > look && (Tick + u.Id) % 6 == 0 &&
                    ParkedAhead(u,u.X+look*vx,u.Y+look*vy,march,index,in blockers)) return false;
            }
            // An internal turn does not consume a whole tick of a worker's
            // return when its remaining stride has a clear line past it.
            // Check the actual chord against live terrain and moving traffic.
            if(u.Kind==Hull.Worker && u.State==Work.Return && u.Returning && u.Receiver>0 && u.Cargo>0 &&
                path.Count>1 && distance<speed)
            {
                var turns=path.GetEnumerator();
                turns.MoveNext();
                turns.MoveNext();
                var next=turns.Current;
                double rest=speed-distance,dx=next.X-p.X,dy=next.Y-p.Y;
                double nextLength=Battlefield.Length(dx,dy);
                if(nextLength>0)
                {
                    bool arrives=nextLength<=rest;
                    double throughX=arrives ? next.X : p.X+rest*dx/nextLength;
                    double throughY=arrives ? next.Y : p.Y+rest*dy/nextLength;
                    var sweep=default(CandidateGrid.SweepMask);
                    if(Walkable(u,throughX,throughY) &&
                        Conflict(u,throughX,throughY,ref sweep,before,-1,blockers:in blockers)==null &&
                        EscortAllowsDisplacement(u,throughX,throughY,alternate:true))
                    {
                        u.CompleteStride(throughX,throughY);
                        path.Pop();
                        if(arrives) path.Pop();
                        else if(path.Count==1 && u.Returning) PreferReleasedReceivingLane(u);
                        return false;
                    }
                }
            }
            bool open=prepared ? proof.Clear : march?.OpenGround(index)==true;
#if CROSSING_SPATIAL_SHADOW
            if((open || prepared) && open!=Walkable(u,x,y))
                throw new InvalidOperationException($"Terrain mismatch for {u.Id} at {Tick}.");
#endif
            if (!open && (prepared || !Walkable(u, x, y)))
            {
                // Only contact with the actual gap can stop an order based
                // on stale information. Never inspect a hidden future step.
                var known = TravelFor(u.Seat);
                if (known!=CurrentPassages && (RidgeStats.Marine(u.Kind)
                    ? RidgeFleet.Clear(known,u.Seat,u.X,u.Y,x,y) : RidgeConvoy.Clear(known,u.Kind,u.X,u.Y,x,y,TravelHeading(u))))
                {
                    HoldRoute(u);
                    return false;
                }
                // A sidestep can leave the next corner on the far side of a rail.
                u.Stalled++;
                // The owner may now know that the last point itself is
                // obstructed. Preserve the active intent and queued orders
                // for normal revalidation instead of retrying a known wall.
                if(u.Retry<=Tick && path.Count==1 && p==(u.TargetX,u.TargetY) &&
                    HasMarchIntent(u) && u.Detail.Mode==FieldOp.None &&
                    !RidgeStats.Marine(u.Kind) && !RidgeConvoy.Large(u.Kind) && !DestinationFits(known,u,p.X,p.Y))
                {
                    HoldWaypoint(u,p.X,p.Y);
                    return false;
                }
                if (Detour(u)) return false;
                // A floating-point residual on the clear axis is not a
                // slide. It must not complete a stride and reset Stalled.
                if (Math.Abs(x-u.X)>=Stride.ArrivalTolerance && Walkable(u, x, u.Y)) y = u.Y;
                else if (Math.Abs(y-u.Y)>=Stride.ArrivalTolerance && Walkable(u, u.X, y)) x = u.X;
                else return false;
            }
            // Both axial fallback steps above stay inside the same box.
            int rank=march==null ? -1 : index;
            if(covered) CountForward(march!,false);
            // Lookahead may abandon the step, but cannot move an actor
            // between acceptance and this probe. Only a matched ground
            // sweep with no earlier escape can consume an empty list here.
            var mask=default(CandidateGrid.SweepMask);
            Unit? blocker=null;
            if(accepted.Step==CandidateGrid.ForwardStep.FreshEmpty || accepted.Step==CandidateGrid.ForwardStep.ReusedEmpty)
            {
                CountClearStep(march!);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                march!.UseNeighborhood(accepted.Step==CandidateGrid.ForwardStep.FreshEmpty,false);
#endif
#if CROSSING_SPATIAL_SHADOW
                if(ConflictRows(u,x,y,true,before,null)!=null)
                    throw new InvalidOperationException($"Empty sweep mismatch for {u.Id} at {Tick}.");
#endif
            }
            else
            {
                mask=new CandidateGrid.SweepMask(speed,accepted.Preview,accepted.Step==CandidateGrid.ForwardStep.Escaped);
                ushort published=accepted.Step==CandidateGrid.ForwardStep.Listed ? proof.Traffic : (ushort)0;
                blocker=Conflict(u,x,y,ref mask,before,rank,blockers:in blockers,covered:covered,published:published);
            }
            if (blocker != null)
            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                if(candidates?.Ready(this,RidgePhase.Travel)==true) ++candidates.TrafficWork.Blocked;
#endif
                u.Stalled++;
                int gap = Gap(u, blocker);
                if(RecoverBlockedHarvestPickup(u,blocker)) return false;
                if(u.Stalled==1 && u.Seat==blocker.Seat)
                {
                    if(u.Cargo==0 && blocker.Cargo>0 && GiveWayToDelivery(u,blocker) ||
                        u.Cargo>0 && blocker.Cargo==0 && GiveWayToDelivery(blocker,u)) return false;
                }
                if(u.Stalled<Rate/2 && blocker.Path is { Count:1 } && SharedDelivery(u,blocker))
                {
                    var returning=new Stride(blocker.X,blocker.Y,blocker.Path!.Peek(),blocker.Speed);
                    // Do not sidestep into an oncoming paid load when it
                    // has room to pass the empty worker's current position.
                    // Mutual obstruction still takes the yielding path.
                    if(!RidgeFleet.Obstructs(u.X,u.Y,blocker.X,blocker.Y,returning.X,returning.Y,gap))
                        return false;
                }
                // A shared endpoint stays pending and recovers as soon as the
                // owner leaves or dies. Never push an idle neighbour aside.
                if (path.Count == 1 && Distance2(blocker, p.X, p.Y) < (long)gap * gap &&
                    (blocker.Seat!=u.Seat || !(blocker.Path?.Count > 0) ||
                    (long)(blocker.TargetX - p.X) * (blocker.TargetX - p.X) +
                    (long)(blocker.TargetY - p.Y) * (blocker.TargetY - p.Y) < (long)gap * gap))
                {
                    RouteObserved?.Invoke(u.Id,RidgeRouteSignal.DestinationOccupied);
                    return false;
                }
                // Queue briefly behind traffic going the same way. Do not
                // queue forever behind a slow or stationary convoy.
                if (!HoldsPosition(u,blocker) && u.Stalled < Rate / 2 &&
                    vx * (blocker.TargetX - blocker.X) + vy * (blocker.TargetY - blocker.Y) > 0) return false;
                int passingSide=u.AvoidId==blocker.Id ? u.Turn : 0;
                bool passed=Pass(u,blocker,vx,vy,speed,before,ref mask,rank,in blockers,covered);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                if(candidates?.Ready(this,RidgePhase.Travel)==true)
                {
                    ++candidates.TrafficWork.Passing;
                    if(passed) ++candidates.TrafficWork.Passed;
                }
#endif
                // A loaded skimmer can advance alongside a parked friendly ship
                // without taking the direct stride. Keep its passing side
                // and dock reservation while each swept step gets closer to
                // the same corner. Reversing around the same blocker stays
                // stalled even on the forward half of an oscillation.
                if(passed && passingSide==u.Turn && u.Kind==Hull.Skimmer && u.Returning && u.Cargo>0 && u.Receiver>=0 &&
                    blocker.Seat==u.Seat && !(blocker.Path?.Count>0) &&
                    Distance2(u,p.X,p.Y)<distance*distance)
                {
                    u.Stalled=0;
                    return false;
                }
                if(u.Retry<=Tick && searches!=0 && YieldToConvoy(u,blocker) &&
                    LeaveSquare(u,blocker) is {} back)
                    Detour(u,exit:back);
                else if(!passed || u.Stalled>=Rate) Detour(u,blocker);
                return false;
            }
            if(!EscortAllowsDisplacement(u,x,y,alternate:x!=stride.X || y!=stride.Y))
            {
                plans.Held(index);
                return false;
            }
            u.CompleteStride(x,y);
            if(stride.End && x==p.X && y==p.Y)
            {
                path.Pop();
                if(path.Count==1 && u.Returning) PreferReleasedReceivingLane(u);
            }
            if(covered) { mx=x; my=y; }
            return covered;
        }

        partial void CheckNorthMove(Unit actor,ref bool notified);
        partial void VisitingTravel(int index);

        private void PublishNorthMove(int index,Unit actor,double x,double y,ulong before,bool changedScan)
        {
            if(changedScan) dependencies.Concealment++;
            dependencies.Moving?.Commit(this,index,actor,x,y,before,changedScan);
        }

        private void RidgeTravel()
        {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            if(candidates!=null) candidates.TrafficWork=default;
#endif
            searches = 2;
            // This scratch span exists only during movement. Boarding,
            // deployment and casualty removal occur outside the loop.
            int count=units.Count;
            var plans=count>=CandidateGrid.MinRoster && candidates?.Blockers!=false ?
                (marchBatch??=new MarchBatch()) : null;
            try
            {
                var before=travelOrigins.Reserve(this,count);
                plans?.Begin(this,travelOrigins);
                int moving=units.PrepareTravel(before,plans);
                PrepareCandidates(RidgePhase.Travel,moving,plans);
                plans?.Prepare(this);
                CommitTravel(before,plans);
            }
            catch { focusLines?.Release(); throw; }
            finally { plans?.Release(); }
        }

        // Begin inside the first word. Its lower ranks are read on wrap,
        // after every higher rank, even when the roster ends mid-word.
        private ref struct TravelRanks
        {
            private readonly ReadOnlySpan<uint> words;
            private int word,remaining;
            private readonly uint lower;
            private uint bits;
            internal TravelRanks(ReadOnlySpan<uint> words,int first)
            {
                this.words=words;
                word=first>>5;
                remaining=words.Length;
                lower=~(uint.MaxValue<<(first&31));
                bits=words.IsEmpty ? 0 : words[word] & ~lower;
            }
            internal int Next()
            {
                while(bits==0)
                {
                    if(remaining==0) throw new InvalidOperationException("Incomplete travel membership.");
                    if(++word==words.Length) word=0;
                    bits=words[word];
                    if(--remaining==0) bits&=lower;
                }
                return (word<<5)+RidgeBits.TakeBit(ref bits);
            }
        }

        private void CommitTravel(ReadOnlySpan<(double X,double Y)> before,MarchBatch? plans)
        {
            // Rotate the first mover across the current live roster. Avoidance
            // belongs to the unit, so a casualty never changes another retry.
            int count=units.Count;
            if(count==0) return;
            var joined=new MarchBatch.Joined(this,plans);
            using var blockers=plans!=null && candidates?.Ready(this,RidgePhase.Travel)==true
                ? new TravelBlockers(this) : default;
            var slots=joined.Slots;
            int next=Tick%count;
            var sparse=plans==null ? default : plans.Sparse(count);
            var ranks=new TravelRanks(sparse,next);
            int visits=sparse.IsEmpty ? count : plans!.Handlers;
            for(int i=0;i<visits;i++)
            {
                int index;
                if(!sparse.IsEmpty) index=ranks.Next();
                else
                {
                    index=next;
                    if(++next==count) next=0;
                    if(!slots.IsEmpty && slots[index]==0) continue;
                }
                VisitingTravel(index);
                // Borrow current packed rows, never the pre-commit pose
                // of another actor. Every movement and release stays ordered.
                bool live=blockers.Ready(this);
                var u=live ? units.Hot.At(blockers.Row(index)) : units[index];
                double x=live ? blockers.X[u.Row] : u.X,y=live ? blockers.Y[u.Row] : u.Y;
                ulong beforeMove=units.Hot.PositionVersion;
                bool worker=u.Kind==Hull.Worker;
                bool stationaryScout=u.Kind==Hull.Scout && Stationary(u);
                if(worker) ReviewNorth(u);
                double mx=0,my=0;
                bool covered=false;
                if(!FerryCrossing(u) && !IntentHold(u) && !(worker && EscortRegroup(u)))
                    covered=RidgeMove(u,before,index,in joined,in blockers,ref mx,ref my);
                else joined.Held(index);
                bool sea=RidgeStats.Marine(u.Kind);
                // The exact forward writer just published both values.
                // Holds, side steps and uncertified moves need a live read.
                if(!covered)
                {
                    live=blockers.Ready(this,u);
                    mx=live ? blockers.X[u.Row] : u.X;
                    my=live ? blockers.Y[u.Row] : u.Y;
                }
                bool moved=mx!=x || my!=y;
                if(moved)
                {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
                    watchActivity?.Mark(u.Key,Participation.Movement);
#endif
                    if(!sea) RecordEngine(u);
                    if(sea && RidgeFleet.Slip(CurrentPassages,mx,my,out var slip))
                    {
                        bool forward=slip.Along(mx,my)>slip.Along(x,y) && slip.Along(slip.X+u.FaceX,slip.Y+u.FaceY)>0;
                        int sign=forward?1:-1;
                        var axis=slip.At(1000000);
                        SetHull(u,sign*(axis.X-slip.X),sign*(axis.Y-slip.Y));
                    }
                    else if (RidgeConvoy.Large(u.Kind))
                    {
                        int line=RidgeConvoy.Bearing(mx-x,my-y);
                        // Back out without flipping a long chassis in a
                        // passage that only has room for straight travel.
                        if ((line+RidgeHeading.HalfTurn)%RidgeHeading.Turn!=TravelHeading(u) ||
                            CurrentPassages.TurnClear(u.Kind,x,y,x,y) && Conflict(u,x,y,false)==null)
                            SetHull(u,mx-x,my-y);
                        u.Heading=TravelHeading(u);
                    }
                    else SetHull(u,mx-x,my-y);
                }
                if(sea && (u.State==Work.Land || moved)) SeaArrival(u);
                if (u.State == Work.Move && !(u.Path?.Count > 0)) u.State = Work.Idle;
                bool changedScan=u.Kind==Hull.Scout && stationaryScout!=Stationary(u);
                if(changedScan || moved)
                {
                    PublishNorthMove(index,u,x,y,beforeMove,changedScan);
                    // Heading and landing do not move the centre. Only an
                    // interleaved callback can invalidate the accepted pose.
                    bool notified=false;
                    CheckNorthMove(u,ref notified);
                    if(notified)
                    {
                        blockers.Ready(this,u);
                        covered=false;
                        mx=u.X; my=u.Y;
                    }
                }
                if (moved && candidates?.Ready(this,RidgePhase.Travel)==true)
                {
                    if(covered) CountForward(candidates,true);
                    candidates.Moved(this,index,u.Kind,x,y,mx,my,in blockers.Kinds,covered);
                }
            }
        }
    }
}
