#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // The named phase owns writes until the next boundary. Reads see all
    // preceding writes, including earlier movers in Travel. A phase is never
    // permission to retain a query across a mutation within the same phase.
    internal enum RidgePhase : byte
    {
        Idle, Command,  // orders, reservations, paused edits
        Clock,          // prior light, tick and expired events
        Grid,           // surviving facilities and held work
        Pursuit, Travel,// targets, then sequential poses and collisions
        Combat,         // volleys from all seats, then damage
        Features, Engineering, // damaged features, works and passages
        Casualties,     // crew, jobs, survivors and vacated lots
        Shelter, Escort, Works,
        Observation,    // rebuilt walls and first seat memory
        Allocation,     // current budgets and held flags
        Victory,        // all seats' survivors after the same volley
        Economy,        // per seat, civic through landmarks
        Work,           // actors present at pass entry, including training
        Research,       // study and discovery
        FinalObservation, Standing, Intents, End
    }

    public sealed partial class Duel
    {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
        // Capture both ends of an arm on any thread. All fields are
        // additive. Thread counts and load extrema are summed per join,
        // not unique CPU identities or machine topology. BusyTicks and
        // Completed describe the first attempt. ElapsedTicks includes retry.
        public struct PreparationMetrics
        {
            public long Batches,Blocks,Completed,Requested,Lanes,Threads,Peak,Smallest,Largest,
                Nested,Retries,Failures,BusyTicks,ElapsedTicks,Contended;
            internal void Add(in RidgePreparation.Sample work)
            {
                Batches++;
                Blocks+=work.Blocks; Completed+=work.Completed;
                Requested+=work.Requested; Lanes+=work.Lanes;
                Threads+=work.Threads; Peak+=work.Peak;
                Smallest+=work.Smallest; Largest+=work.Largest; Nested+=work.Nested;
                if(work.Retried) Retries++;
                if(work.Failed) Failures++;
                if(work.Requested!=work.Lanes) Contended++;
                BusyTicks+=work.BusyTicks; ElapsedTicks+=work.ElapsedTicks;
            }
            public PreparationMetrics Since(PreparationMetrics start) => new()
            {
                Batches=Batches-start.Batches, Blocks=Blocks-start.Blocks, Completed=Completed-start.Completed,
                Requested=Requested-start.Requested, Lanes=Lanes-start.Lanes, Threads=Threads-start.Threads,
                Peak=Peak-start.Peak, Smallest=Smallest-start.Smallest, Largest=Largest-start.Largest,
                Nested=Nested-start.Nested, Retries=Retries-start.Retries, Failures=Failures-start.Failures,
                BusyTicks=BusyTicks-start.BusyTicks, ElapsedTicks=ElapsedTicks-start.ElapsedTicks,
                Contended=Contended-start.Contended
            };
            public override string ToString() =>
                $"batches={Batches} blocks={Blocks} completed={Completed} requested={Requested} lanes={Lanes} "+
                $"threads={Threads} peak={Peak} smallest={Smallest} largest={Largest} nested={Nested} "+
                $"retries={Retries} failures={Failures} contended={Contended} busyTicks={BusyTicks} "+
                $"elapsedTicks={ElapsedTicks} frequency={System.Diagnostics.Stopwatch.Frequency}";
        }
        private static readonly object preparationSync=new();
        private static PreparationMetrics preparationTotals;
        public static PreparationMetrics PreparationSnapshot()
        {
            lock(preparationSync) return preparationTotals;
        }
        internal static void RecordPreparation(in RidgePreparation.Sample work)
        {
            lock(preparationSync) preparationTotals.Add(work);
        }
#endif

        // These tokens are local to this Duel. A restored match, a branch
        // and a rematch own fresh derived data. Never serialize these tokens
        // or use them to infer the archive's applied input count.
        internal RidgePhase Phase { get; private set; }
        internal long Operation { get; private set; }
        internal long Revision { get; private set; }
        internal event Action<RidgePhase>? PhaseChanged;
        // A query epoch is deliberately broader than any one reader's inputs.
        // Physical writes and roster edits have independent versions, so a
        // new pickup, rally or queue entry need not invalidate a sensor.
        private struct QueryDependencies
        {
            internal ulong Optics, Concealment, PageVersion;
            internal TickGraph Graph;
            internal KnowledgeIndex? Knowledge;
            internal WeaponProjection[]? North;
            internal NorthTravel? Moving;
        }
        private QueryDependencies dependencies;

        private readonly struct SensorStamp
        {
            private readonly Duel owner;
            private readonly RidgeMap terrain;
            private readonly int rules, active, tick;
            private readonly ulong membership, position, vitality, optics;

            internal SensorStamp(Duel game)
            {
                owner=game;
                terrain=game.CurrentPassages;
                rules=game.ConfigRevision;
                active=game.ActiveMask;
                tick=game.Tick;
                membership=game.units.MembershipVersion;
                position=game.units.Hot.PositionVersion;
                vitality=game.units.Hot.VitalVersion;
                optics=game.dependencies.Optics;
            }

            internal bool Matches(Duel game) => Matches(game,game.units.Hot.PositionVersion);

            // Only the ordered travel journal may account for a later write.
            internal bool Matches(Duel game,ulong recordedPosition) => owner==game && tick==game.Tick &&
                optics==game.dependencies.Optics && rules==game.ConfigRevision &&
                active==game.ActiveMask && membership==game.units.MembershipVersion &&
                position==recordedPosition && vitality==game.units.Hot.VitalVersion &&
                terrain==game.CurrentPassages;
        }

        // Explicit fixture edits, restoration and replacement can change
        // visibility without a command or an intervening simulation tick.
        internal void InvalidateDerived()
        {
            Revision++;
            dependencies.Knowledge?.Expire();
            dependencies.Optics++;
        }

        // Called by the direct writer and by execution of queued legs.
        // A scout can start or stop scanning while its centre stays put.
        // Signal changes also have a roster version, including script edits.
        private void FinishDependencies(int seat,Directive order,bool accepted,Unit? scanner,bool queued,bool localSight)
        {
            if(!accepted || queued) return;
            if(order.Unit>0 && Find(order.Unit) is Unit changed) changed.ScanChanged();
            if(scanner!=null || order.Action==Maneuver.Face) dependencies.Concealment++;
            if(localSight || order.Action is Maneuver.Signal or Maneuver.Face or Maneuver.Pause or
                Maneuver.Step or Maneuver.Train or Maneuver.CancelJob or Maneuver.Maintain or
                Maneuver.RallyNode) return;
            // Unclassified orders, including deployment and scope changes,
            // must reestablish sensor eligibility before another query.
            dependencies.Optics++;
        }
        internal bool SameFixture(Duel other) => map == other.map &&
            layout.Fingerprint == other.layout.Fingerprint && layout.WorldScale == other.layout.WorldScale &&
            layout.FreePlacement == other.layout.FreePlacement &&
            Participants.SameAs(other.Participants) && SameStarts(other) && ActiveMask == other.ActiveMask &&
            Solo == other.Solo && Tick == other.Tick &&
            Paused == other.Paused && BothReady == other.BothReady;

        private bool SameStarts(Duel other)
        {
            if (Participants.Paired) return StartDraw == other.StartDraw;
            for (int seat = 0; seat < SeatCount; ++seat)
                if (!Deployment![seat].Equals(other.Deployment![seat])) return false;
            return true;
        }

        // The production tick has a single ordered writer. Preparations
        // join at their first reader within a node. A phase label by itself
        // grants neither writer access nor permission to skip a dependency.
        private struct TickGraph
        {
            private int owner;
            internal void Enter(RidgePhase prior,RidgePhase next)
            {
                if(RidgePreparation.InRange)
                    throw new InvalidOperationException("A preparation cannot advance authority.");
                if(owner==0)
                {
                    if(next==RidgePhase.Clock)
                    {
                        if(prior!=RidgePhase.Idle) throw new InvalidOperationException("Overlapping tick.");
                        owner=Environment.CurrentManagedThreadId;
                    }
                    // Commands and direct, isolated phase probes do not
                    // consume the active tick's casualty or sensor cuts.
                    return;
                }
                if(owner!=Environment.CurrentManagedThreadId)
                    throw new InvalidOperationException("Only the tick writer can advance authority.");
                // The writer also unwinds here after victory or a fault.
                if(next==RidgePhase.Idle) { owner=0; return; }
                bool ready=next switch
                {
                    RidgePhase.Grid => prior==RidgePhase.Clock,
                    RidgePhase.Pursuit => prior==RidgePhase.Grid,
                    RidgePhase.Travel => prior==RidgePhase.Pursuit,
                    RidgePhase.Combat => prior==RidgePhase.Travel,
                    RidgePhase.Features => prior==RidgePhase.Combat,
                    RidgePhase.Engineering => prior==RidgePhase.Features,
                    RidgePhase.Casualties => prior==RidgePhase.Engineering,
                    RidgePhase.Shelter => prior==RidgePhase.Casualties,
                    RidgePhase.Escort => prior==RidgePhase.Shelter,
                    RidgePhase.Works => prior==RidgePhase.Escort,
                    RidgePhase.Observation => prior is RidgePhase.Works or RidgePhase.Escort,
                    RidgePhase.Allocation => prior==RidgePhase.Observation,
                    RidgePhase.Victory => prior==RidgePhase.Allocation,
                    RidgePhase.Economy => prior==RidgePhase.Victory,
                    RidgePhase.Work => prior==RidgePhase.Economy,
                    RidgePhase.Research => prior==RidgePhase.Work,
                    RidgePhase.FinalObservation => prior==RidgePhase.Research,
                    RidgePhase.Standing => prior==RidgePhase.FinalObservation,
                    RidgePhase.Intents => prior==RidgePhase.Standing,
                    RidgePhase.End => prior is RidgePhase.Intents or RidgePhase.Standing,
                    _ => false
                };
                if(!ready) throw new InvalidOperationException($"Unmet phase dependency {prior} -> {next}.");
            }
        }

        private void EnterPhase(RidgePhase phase,bool sameOrigins=false)
        {
            dependencies.Graph.Enter(Phase,phase);
            // A paused fixture or a restored state may precede the next
            // writer without an intervening command or tick.
            if(phase is RidgePhase.Clock or RidgePhase.Command) PrepareKnowledge();
            // A quiet field may skip the next grid build entirely.
            if(Phase==RidgePhase.Travel)
            {
                candidates?.ReleasePassengers();
                dependencies.Moving?.End();
            }
            long previous=Revision;
            // The phase writer owns temporary rows. Origin and contact
            // validity are independent of that scratch lifetime. Recheck
            // after pursuit, combat and works, study and standing orders.
            if(phase is RidgePhase.Travel or RidgePhase.Work or RidgePhase.Intents or RidgePhase.FinalObservation ||
                phase==RidgePhase.Idle && Phase!=RidgePhase.Command) dependencies.Optics++;
            Phase = phase;
            Revision++;
            if (phase==RidgePhase.Command || sameOrigins) candidates?.CarryOrigins(previous,Revision);
            PhaseChanged?.Invoke(phase);
        }

        // One writer updates each seat independently of presentation, diagnostics
        // and replay readers. Preserve acquisition order, never a Unit, a report
        // or an undisclosed location. Roster rows are local to this cut only.
        private Sightings?[]? sightings;

        internal void PrepareKnowledge()
        {
            sightings??=new Sightings?[SeatCount];
            var index=dependencies.Knowledge??=new KnowledgeIndex(SeatCount);
            if(sightings[0]==null) index.Expire();
            index.Enroll(this);
            bool changed=false;
            for(int seat=0;seat<SeatCount;seat++)
                changed|=(sightings[seat]??=index.Open(seat)).Pending(this);
            if(!changed) return;
            try { index.Refresh(this); }
            catch { index.Expire(); throw; }
        }

        internal (long Visits,long Tests,long Full,long Local) KnowledgeWork =>
            dependencies.Knowledge?.Work??default;
        internal (long Origins,long Inserts) KnowledgeIndexWork =>
            dependencies.Knowledge is KnowledgeIndex index ? (index.OriginRefreshes,index.BucketInsertions) : default;

        // Only the small set of inputs to disclosure is indexed. Orders,
        // continuous motion within a millimetre, HP above zero and unrelated
        // work states need not force a new visibility test.
        private readonly struct EyeState
        {
            internal readonly int X,Y,Radius,Heading,FX,FY;
            private readonly byte conditions;
            internal bool Scanner => (conditions&1)!=0;
            internal bool Emitter => (conditions&2)!=0;
            internal bool Alive => (conditions&4)!=0;
            internal readonly ulong Exposure;
            internal EyeState(Duel game,Unit u,ulong generation,EyeState previous)
                : this(u,new SensorOrigin(u.MapX,u.MapY,
                    ObserverEligible(u) && game.InPlay(u.Seat) ? game.FieldSight(u) : -1))
            {
                Exposure=X!=previous.X || Y!=previous.Y || Radius!=previous.Radius ? generation : previous.Exposure;
            }

            internal EyeState(Unit u,SensorOrigin origin)
            {
                X=origin.X; Y=origin.Y; Radius=origin.Sight;
                Heading=u.Heading;
                FX=u.FaceX; FY=u.FaceY;
                conditions=(byte)((u.Kind==Hull.Scout && Stationary(u) ? 1 : 0) |
                    (u.Emitting ? 2 : 0) | (u.Health>0 ? 4 : 0));
                Exposure=0;
            }

            internal bool Optics(in EyeState other) => X!=other.X || Y!=other.Y || Radius!=other.Radius ||
                Scanner!=other.Scanner || Emitter!=other.Emitter;
            internal bool Changed(in EyeState other) => Alive!=other.Alive || Optics(other) ||
                Heading!=other.Heading || FX!=other.FX || FY!=other.FY;
        }

        private readonly struct SightChange
        {
            internal readonly int Rank;
            internal readonly EyeState Before,After;
            internal SightChange(int rank,EyeState before,EyeState after)
            { Rank=rank; Before=before; After=after; }
        }

        private sealed partial class CandidateGrid
        {
            // The knowledge writer owns these rows for a single committed
            // cut. Group a touched cell once by sensor owner. Its live bounds
            // reject distant clusters before opening any individual ray.
            private struct EyeGroup
            {
                internal int Left,Top,Right,Bottom,Limit,Head;
                internal void Add(int x,int y,int limit,int slot)
                {
                    if(Head==0) { Left=Right=x; Top=Bottom=y; Limit=limit; }
                    else
                    {
                        Left=Math.Min(Left,x); Right=Math.Max(Right,x);
                        Top=Math.Min(Top,y); Bottom=Math.Max(Bottom,y);
                        Limit=Math.Max(Limit,limit);
                    }
                    Head=slot+1;
                }

                internal bool Reaches(int x,int y) =>
                    RidgeSpan(x,y,Math.Clamp(x,Left,Right),Math.Clamp(y,Top,Bottom))<=(long)Limit*Limit;
            }

            // No visibility result survives a refresh. The masks address
            // occupied cells and roster rows, including an uneven last word.
            private struct CellEyes
            {
                internal EyeGroup Changed,Still;
            }

            private sealed class PointWorkspace
            {
                internal readonly PhaseColumn<uint> Grouped=new(ColumnUse.Knowledge,bits:true);
                internal readonly PhaseColumn<uint> Updates=new(ColumnUse.Knowledge,bits:true);
                internal readonly PhaseColumn<int> CellOwners=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<CellEyes> Groups=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<int> NextEye=new(ColumnUse.Knowledge);
                // A nonnegative mask indexes only initialized witness slots.
                // Never a grant or a retained contact. BuildKnowledge resets all rays.
                internal int Rows;
                internal readonly PhaseColumn<ulong> CheckedAt=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<int> Detected=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<int> Witnesses=new(ColumnUse.Knowledge);
            }
            private PointWorkspace? points;
            internal Span<uint> PointRows(int seat) => points!.Updates.Span.Slice(seat*Words,Words);
            // Enrollment may replace discardable scratch without a copy.
            internal void DropPointHints() { if(points!=null) points.Rows=0; }
            internal bool ResolvedPoint(int i) => points!.Detected[i]>=0;

            internal void PlanPoints(Duel game,KnowledgeIndex index,ReadOnlySpan<EyeState> inputs,
                ReadOnlySpan<SightChange> changes,int rim)
            {
                int cells=checked(width*height),count=positionCount,seats=game.SeatCount;
                var pass=points??=new PointWorkspace();
                pass.Grouped.Reserve(game,CandidateWords(cells)).Clear();
                var changesBySeat=pass.Updates.Reserve(game,checked(Words*seats));
                changesBySeat.Clear();
                pass.CellOwners.Reserve(game,cells);
                pass.Groups.Reserve(game,checked(cells*seats));
                pass.NextEye.Reserve(game,count);
                var physical=pass.Detected.Reserve(game,count);
                var checkedAt=pass.CheckedAt.Reserve(game,count);
                pass.Witnesses.Reserve(game,checked(count*seats));
                if(pass.Rows!=count)
                {
                    physical.Fill(-1);
                    pass.Rows=count;
                }

                // Reverse the actual grants once, including self only for
                // active seats. A teammate need not grant reciprocal sight.
                Span<int> viewers=stackalloc int[seats];
                viewers.Clear();
                Span<ulong> members=stackalloc ulong[seats];
                for(int seat=0;seat<seats;seat++)
                {
                    uint grants=(uint)game.SightMask(seat);
                    while(grants!=0) viewers[RidgeBits.TakeBit(ref grants)]|=1<<seat;
                }

                // The union is indexed by changed origins and targets. Emit
                // transitions in roster order. Continuing point contacts have
                // no site memory or new cue. Moved sources still survey land.
                var rows=new CandidateRows(KnowledgeRows(game,null,changes,rim),count);
                int page=-1;
                for(int i=rows.Next();i>=0;i=rows.Next())
                {
                    index.Work.Visits++;
                    ref readonly var eye=ref inputs[i];
                    var actor=game.units[i];
                    uint affected;
                    if(eye.Alive && RidgeBody.IsPoint(actor.Kind) && !game.Concealed(actor))
                    {
                        index.Work.Tests++;
                        if(i/PublicationWidth!=page)
                        {
                            page=i/PublicationWidth;
                            for(int seat=0;seat<seats;seat++) members[seat]=game.KnownMembers(seat,page);
                        }
                        int previous=0;
                        ulong bit=1UL<<(i%PublicationWidth);
                        for(int seat=0;seat<seats;seat++) if((members[seat]&bit)!=0) previous|=1<<seat;
                        int direct=viewers[actor.Seat];
                        int prior=Math.Max(0,physical[i]);
                        // A stationary, ordinary point that was hidden from
                        // a seat still cannot be disclosed by an unchanged
                        // origin. A new grant, membership, terrain or rules
                        // change rebuilds the affected viewer. Concealment,
                        // revival and relocation require the full local set.
                        int revisit=eye.Exposure==index.Generation || eye.Radius<0 || actor.Kind==Hull.Scout
                            ? game.ActiveMask : previous;
                        int visible=PointViewers(game,i,eye.X,eye.Y,direct,viewers,prior,
                            inputs,index.Generation,revisit,prior==0 ? 0 : checkedAt[i],out physical[i]);
                        checkedAt[i]=index.Generation;
#if CROSSING_SPATIAL_SHADOW
                        for(int seat=0;seat<seats;seat++)
                            if(((visible&(1<<seat))!=0)!=game.RidgeVisible(seat,actor))
                                throw new InvalidOperationException($"Shared sight mismatch for {actor.Id}, seat {seat}.");
#endif
                        affected=(uint)((previous^visible)|(eye.Exposure==index.Generation ? direct : 0));
                    }
                    else
                    {
                        // Keep the complete existing detector for bodies,
                        // concealment, jamming and loss of a live actor.
                        physical[i]=-1;
                        affected=(1u<<seats)-1;
                    }
                    while(affected!=0)
                    {
                        int seat=RidgeBits.TakeBit(ref affected);
                        Include(changesBySeat.Slice(seat*Words,Words),i>>5,1u<<(i&31));
                    }
                }
            }

            private int GroupEyes(Duel game,int cell,Span<CellEyes> bins,Span<int> next,
                ReadOnlySpan<EyeState> inputs,ulong generation)
            {
                int owners=0,link=heads[cell];
                var entries=links.Span;
                var traits=originTraits.Span;
                var radius=ranges.Span;
                var xs=X; var ys=Y;
                while(link!=0)
                foreach(ref readonly var entry in Range(entries,ref link))
                {
                    uint bits=entry.Bits;
                    while(bits!=0)
                    {
                        int slot=(entry.Word<<5)+RidgeBits.TakeBit(ref bits);
                        if(radius[slot]<0) continue;
                        int owner=traits[slot].Seat,mark=1<<owner;
                        ref var pair=ref bins[cell*game.SeatCount+owner];
                        if((owners&mark)==0) { pair=default; owners|=mark; }
                        ref var group=ref (inputs[slot].Exposure==generation ? ref pair.Changed : ref pair.Still);
                        next[slot]=group.Head;
                        group.Add(xs[slot],ys[slot],RidgeTactics.MaximumSight(game.Config,radius[slot]),slot);
                    }
                }
                return owners;
            }

            // Occupants can coincide. Match the ray by its two endpoints
            // across seats and targets, leaving the separate slot hint alone.
            // A collision in this multiplicative hash costs an exact test.
            private ref SightLine Ray(in SensorOrigin eye,int x,int y)
            {
                const uint multiplier=0x9e3779b9u;
                uint hash=unchecked((((uint)eye.X*multiplier+(uint)eye.Y)*multiplier+
                    (uint)x)*multiplier+(uint)y);
                return ref hints[(int)(hash%(uint)hints.Length)];
            }

            // For an unconcealed point on a roster map the physical test
            // depends on the observer, never on who can borrow that eye.
            // Visit the local cell first and retire an owner on its first
            // success. Keep the exact grade and terrain test at the endpoint.
            private int PointViewers(Duel game,int index,int x,int y,int direct,ReadOnlySpan<int> viewers,
                int prior,ReadOnlySpan<EyeState> inputs,ulong generation,int revisit,ulong checkedAt,out int found)
            {
                found=0;
                int remaining=game.ActiveMask&~direct;
                int first=Row(y-sight),last=Row(y+sight),a=Column(x-sight),b=Column(x+sight);
                int cx=Column(x),cy=Row(y);
                var pass=points!;
                var bins=pass.Groups.Span;
                var next=pass.NextEye.Span;
                var witnessesForTarget=pass.Witnesses.Span.Slice(index*game.SeatCount,game.SeatCount);
                var ready=pass.Grouped.Span;
                var masks=pass.CellOwners.Span;
                var xs=X; var ys=Y;
                var radius=ranges.Span;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                var cost=game.RefreshCost;
#endif
                // Most dense contacts remain visible. Retry their actual
                // witness before traversing whole groups. Recheck even an
                // untouched target against this cut's owner, grants, live
                // radius and geometry. A stale slot only costs a failed hint.
                uint retry=(uint)prior;
                while(retry!=0 && remaining!=0)
                {
                    int seat=RidgeBits.TakeBit(ref retry);
                    if((viewers[seat]&remaining)==0) continue;
                    int i=witnessesForTarget[seat]-1;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    if(cost!=null) cost.Queries.HintRows++;
#endif
                    if((uint)i>=(uint)positionCount || radius[i]<0 || originTraits[i].Seat!=seat) continue;
                    // Only the ray is reusable. The same roster, optics
                    // and map must still apply, and neither endpoint may
                    // have moved or changed range since that exact test.
                    var eye=new SensorOrigin(xs[i],ys[i],radius[i]);
                    ref var line=ref Ray(eye,x,y);
                    if((inputs[i].Exposure>checkedAt || inputs[index].Exposure>checkedAt) &&
                        !line.Covers(eye,x,y))
                    {
                        // A witness from the prior cut can be well beyond
                        // the current search after a move or a range loss.
                        long limit=RidgeTactics.MaximumSight(game.Config,eye.Sight);
                        if(RidgeSpan(eye.X,eye.Y,x,y)>limit*limit) continue;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        if(cost!=null) cost.Queries.HintTests++;
#endif
                        if(!game.GroundSight(eye,x,y)) continue;
                        line.Remember(eye,x,y);
                    }
                    found|=1<<seat;
                    remaining&=~viewers[seat];
                }
                // Each cell appears once. In particular the centre probe
                // is never repeated on a miss.
                for(int r=first-1;r<=last && remaining!=0;r++)
                for(int c=r<first ? cx : a;c<=(r<first ? cx : b) && remaining!=0;c++)
                {
                    if(r==cy && c==cx) continue;
                    int cell=(r<first ? cy : r)*width+c;
                    ref uint word=ref ready[cell>>5];
                    uint bit=1u<<(cell&31);
                    if((word&bit)==0)
                    {
                        masks[cell]=GroupEyes(game,cell,bins,next,inputs,generation);
                        word|=bit;
                    }
                    uint pending=(uint)masks[cell];
                    while(pending!=0)
                    {
                        int seat=RidgeBits.TakeBit(ref pending);
                        if((viewers[seat]&remaining)==0) continue;
                        ref readonly var pair=ref bins[cell*game.SeatCount+seat];
                        int passes=(viewers[seat]&remaining&revisit)==0 ? 1 : 2;
                        for(int passIndex=0;passIndex<passes && (viewers[seat]&remaining)!=0;passIndex++)
                        {
                            ref readonly var group=ref (passIndex==0 ? ref pair.Changed : ref pair.Still);
                            if(group.Head==0 || !group.Reaches(x,y)) continue;
                            for(int i=group.Head-1;i>=0;i=next[i]-1)
                            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                                if(cost!=null) cost.Queries.Candidates++;
#endif
                                if((prior&(1<<seat))!=0 && witnessesForTarget[seat]==i+1) continue;
                                int ox=xs[i],oy=ys[i];
                                if(RidgeSpan(ox,oy,x,y)>(long)group.Limit*group.Limit) continue;
                                var eye=new SensorOrigin(ox,oy,radius[i]);
                                // GroupEyes admitted only live eyes in this cut.
                                // FillOrigins clears geometry on map/rule changes.
                                ref var line=ref Ray(eye,x,y);
                                if(!line.Covers(eye,x,y))
                                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                                    if(cost!=null) cost.Queries.Probes++;
#endif
                                    if(!game.GroundSight(eye,x,y)) continue;
                                    line.Remember(eye,x,y);
                                }
                                witnessesForTarget[seat]=i+1;
                                found|=1<<seat;
                                remaining&=~viewers[seat];
                                break;
                            }
                        }
                    }
                }
                return game.ActiveMask&~remaining;
            }

            internal int PointWitness(Duel game,int index,int grants)
            {
                var pass=points!;
                uint available=(uint)(pass.Detected[index]&grants);
                return available==0 ? 0 : pass.Witnesses[index*game.SeatCount+RidgeBits.TakeBit(ref available)];
            }

            // The long-lived knowledge index owns ordinary linked cells.
            // Reuse removed links, keeping one entry at most per actor.
            private int spare,knowledgeVisit;
            private readonly PhaseColumn<int> knowledgeCells=new(ColumnUse.Knowledge);
            internal ReadOnlySpan<int> KnowledgeRadii => ranges.Span.Slice(0,positionCount);
            internal void BuildKnowledge(Duel game)
            {
                DropPointHints();
                Reset(game);
                spare=0;
                BeginOwnerMasks(game);
                FillOrigins(game,null,true);
                FinishOwnerMasks(game);
            }

            internal bool ChangeEye(Duel game,int index,Unit u,in EyeState eye)
            {
                int old=Row(sensorY[index])*width+Column(sensorX[index]);
                int cell=Row(eye.Y)*width+Column(eye.X);
                if(old!=cell)
                {
                    int prior=0,link=heads[old],word=index>>5;
                    uint bit=1u<<(index&31);
                    while(link!=0 && (links[link-1].Word!=word || (links[link-1].Bits&bit)==0))
                    { prior=link; link=links[link-1].Next; }
                    if(link==0) throw new InvalidOperationException("Missing previous observer cell.");
                    ref var entry=ref links[link-1];
                    entry.Bits&=~bit;
                    if(entry.Bits==0)
                    {
                        if(prior==0) heads[old]=entry.Next;
                        else links[prior-1].Next=entry.Next;
                        entry.Next=spare;
                        spare=link;
                    }
                    if(spare==0) Mark(index,Column(eye.X),Row(eye.Y),Column(eye.X),Row(eye.Y));
                    else
                    {
                        int reuse=spare;
                        spare=links[reuse-1].Next;
                        links[reuse-1]=new Link { Next=heads[cell],Word=word,Bits=bit };
                        heads[cell]=reuse;
                    }
                }
                IndexOrigin(u,index,false);
                ranges[index]=eye.Radius;
                if(eye.Radius>0) sight=Math.Max(sight,RidgeTactics.MaximumSight(game.Config,eye.Radius));
                return old!=cell;
            }

            private void Affected(Span<uint> rows,Span<int> cells,in EyeState eye,int reach)
            {
                int first=Row(eye.Y-reach),last=Row(eye.Y+reach);
                int a=Column(eye.X-reach),b=Column(eye.X+reach);
                for(int r=first;r<=last;r++)
                for(int c=a;c<=b;c++)
                {
                    int cell=r*width+c;
                    if(cells[cell]==knowledgeVisit) continue;
                    cells[cell]=knowledgeVisit;
                    ReadCells(rows,heads,width,c,r,c,r);
                }
            }

            internal Span<uint> KnowledgeRows(Duel game,int? seat,ReadOnlySpan<SightChange> changes,int rim)
            {
                var rows=Selection();
                rows.Slice(0,roots==0 ? summary : roots).Clear();
                var cells=knowledgeCells.Reserve(game,checked(width*height));
                if(knowledgeVisit==int.MaxValue) { cells.Clear(); knowledgeVisit=0; }
                knowledgeVisit++;
                foreach(ref readonly var change in changes)
                {
                    int i=change.Rank;
                    var a=change.Before;
                    var b=change.After;
                    if(a.Alive!=b.Alive || game.Config.Fog) Include(rows,i>>5,1u<<(i&31));
                    if(!game.Config.Fog || !a.Optics(b)) continue;
                    if(!seat.HasValue || game.CanSeeThrough(seat.Value,game.units[i].Seat))
                    {
                        if(a.Radius>=0) Affected(rows,cells,a,RidgeTactics.MaximumSight(game.Config,a.Radius)+rim);
                        if(b.Radius>=0) Affected(rows,cells,b,RidgeTactics.MaximumSight(game.Config,b.Radius)+rim);
                    }
                    // A jammer can hide a scout through a second observer.
                    // Bound both legs, then apply the real line and scan.
                    int reach=game.Config.JamRadius+Math.Max(game.Config.ScanRadius,game.Config.CloseDetect);
                    if(a.Emitter) Affected(rows,cells,a,reach);
                    if(b.Emitter) Affected(rows,cells,b,reach);
                }
                return rows;
            }
        }

        private sealed class KnowledgeIndex
        {
            internal readonly WorldGeneration.Workspace Publication=new();
            internal readonly CandidateGrid Grid=new();
            private readonly PhaseColumn<int> extents=new(ColumnUse.Knowledge);
            private readonly Action<int> prepare;
            private readonly Action discard;
            private Duel? input;
            private readonly PhaseColumn<EyeState> origins=new(ColumnUse.Knowledge);
            private readonly PhaseList<SightChange> journal=new(ColumnUse.Knowledge);
            private readonly Sightings?[] owners;
            private bool enrolled;
            private int held;
            internal ulong Generation { get; private set; }
            internal (long Visits,long Tests,long Full,long Local) Work;
            internal long OriginRefreshes,BucketInsertions;
            internal bool SharedPoints;
#if CROSSING_CHECKS
            internal bool IndependentPoints;
#endif
            // Snapshots can outlive all actors and their native lease. Keep
            // only this identity token, never a reference to the directory.
            internal readonly object Directory=new();
            private readonly (int Fit,bool Network,int Shop,int X,int Y)[] grants;
            private RidgeMap? ground;
            private ulong membership,features;
            private int active,light,rules,rim;
            private bool opening;

            internal KnowledgeIndex(int seats)
            {
                prepare=PrepareBlock;
                discard=DiscardBlocks;
                grants=new (int,bool,int,int,int)[seats];
                owners=new Sightings?[seats];
            }

            // Retiring a grant or restoring a checkpoint resets the logical
            // viewer. Its buffers remain owned by this match until its join.
            internal Sightings Open(int seat)
            {
                var viewer=owners[seat];
                if(viewer==null) return owners[seat]=new Sightings(seat);
                viewer.Reset();
                return viewer;
            }

            // Setup runs before the desk binds its allocator. Transfer the
            // live prefixes once even on a quiet cut, never the last journal.
            internal void Enroll(Duel game)
            {
                if(enrolled || game.units.Hot.Allocator==null) return;
                origins.Reserve(game,held,held);
                journal.Begin(game,held);
                Grid.Enroll(game);
                Grid.DropPointHints();
                foreach(var owner in owners) owner?.Enroll(game);
                enrolled=true;
            }
            internal void Expire() => ground=null;

            private bool Full(Duel game)
            {
                int now=RidgeTactics.Light(game.Config,game.Tick);
                bool proposal=game.layout.FreePlacement && !game.BothReady;
                bool changed=ground!=game.CurrentPassages || membership!=game.units.MembershipVersion ||
                    active!=game.ActiveMask || light!=now || rules!=game.ConfigRevision || opening!=proposal;
                ground=game.CurrentPassages;
                membership=game.units.MembershipVersion;
                active=game.ActiveMask;
                light=now;
                rules=game.ConfigRevision;
                opening=proposal;
                ulong alive=0;
                for(int i=0;i<RidgeFeature.Limit;i++)
                    if(game.HasFeature(i) && game.FeatureHealth(i)>0) alive|=1UL<<i;
                changed|=alive!=features;
                features=alive;
                for(int i=0;i<grants.Length;i++)
                {
                    var w=game.works[i];
                    int shop=RidgeActions.ShopVision(game.sides[i],w,game.Config,game.Tick);
                    var p=shop==0 ? default : w.Point(game.layout,game.BankOf(i));
                    var current=(game.study[i].Fit,game.NetworkOn(i),shop,p.X,p.Y);
                    changed|=current!=grants[i];
                    grants[i]=current;
                }
                return changed;
            }

            // The grid has already resolved light, network and eligibility.
            // Workers borrow its finalized origins and write disjoint ranges.
            // No worker calls the mutable linked-site or survey caches.
            private void PrepareBlock(int block)
            {
                var game=input!;
                var rows=origins.Span;
                var x=Grid.X;
                var y=Grid.Y;
                var radius=Grid.KnowledgeRadii;
                int start=block*CandidateGrid.MinRoster;
                int end=Math.Min(start+CandidateGrid.MinRoster,held);
                int maximum=0;
                for(int i=start;i<end;i++)
                {
                    var actor=game.units[i];
                    rows[i]=new EyeState(actor,new SensorOrigin(x[i],y[i],radius[i]));
                    maximum=Math.Max(maximum,RidgeBody.Bound(actor.Kind,game.Scale));
                }
                extents[block]=maximum;
            }

            private void DiscardBlocks()
            {
                origins.Span.Slice(0,held).Clear();
                extents.Span.Clear();
            }

            private void BuildEyes(Duel game,int count)
            {
                int blocks=(count+CandidateGrid.MinRoster-1)/CandidateGrid.MinRoster;
                int capacity=origins.Length;
                origins.Reserve(game,count>capacity ? Math.Max(count,checked(capacity*2)) : count);
                var maxima=extents.Reserve(game,blocks);
                held=count;
                input=game;
                try
                {
                    if(blocks>1 && !game.CandidateKernel.Serial)
                        RidgePreparation.Run(blocks,prepare,discard);
                    else for(int i=0;i<blocks;i++) PrepareBlock(i);
                }
                finally { input=null; }
                // The first consumer of the refreshed eyes is this ordered
                // reduction, immediately before the per-seat disclosure pass.
                rim=0;
                for(int i=0;i<blocks;i++) rim=Math.Max(rim,maxima[i]);
            }

            internal void Refresh(Duel game)
            {
                using var queryScope=Publication.MeasureQueries();
                journal.Begin(game,game.units.Count);
                bool full=Full(game);
                Generation=checked(Generation+1);
                var hot=game.units.Hot;
                int count=game.units.Count;
                var inputs=origins.Span;
                if(!full)
                {
                    var dirty=hot.KnowledgeDirty;
                    for(int k=0;k<dirty.Length;k++)
                    {
                        uint bits=dirty[k];
                        while(bits!=0)
                        {
                            int row=(k<<5)+RidgeBits.TakeBit(ref bits);
                            if(row>=count) continue;
                            int i=hot.Rank(row);
                            var actor=game.units[i];
                            var after=new EyeState(game,actor,Generation,inputs[i]);
                            Work.Visits++;
                            if(!inputs[i].Changed(after)) continue;
                            journal.Add(new SightChange(i,inputs[i],after));
                            inputs[i]=after;
                            if(Grid.ChangeEye(game,i,actor,after)) BucketInsertions++;
                            OriginRefreshes++;
                        }
                    }
                }
                if(full)
                {
                    Grid.BuildKnowledge(game);
                    // FillOrigins with no audience indexes every roster row,
                    // including dead and unfinished targets with range -1.
                    OriginRefreshes+=count;
                    BucketInsertions+=count;
                    BuildEyes(game,count);
                    inputs=origins.Span;
                    Work.Visits+=2L*count;
                }
                var sensors=game.Config.Fog && game.layout.WorldScale && Grid.Sensors ? Grid : null;
                var eyes=new MapSight(sensors,stackalloc uint[sensors?.Words??0]);
                var active=journal.Rows;
                // A sparse edit keeps the existing per-seat witness path.
                // Paired relays and shops are not roster observers.
                SharedPoints=!full && !opening && sensors!=null && !game.Participants.Paired &&
                    active.Length>=CandidateGrid.MinRoster;
#if CROSSING_CHECKS
                SharedPoints&=!IndependentPoints;
#endif
                if(SharedPoints) Grid.PlanPoints(game,this,inputs,active,rim);
                foreach(var viewer in game.sightings!) viewer!.Update(game,eyes,this,inputs,active,rim,full);
                hot.ClearKnowledgeDirty();
            }
        }

        // Query scratch and any hints on it belong exclusively to readers.
        // A diagnostic View must not seed the next command's origin index.
        private CandidateGrid? PublicationSensors(int? seat=null,bool controller=false)
        {
            if(Phase!=RidgePhase.Idle) return PrepareSensors(seat);
            if(!Config.Fog || !layout.WorldScale || units.Count<CandidateGrid.MinRoster ||
                !FitsCandidateGrid(units.Count) || candidates?.Sensors==false) return null;
            var cache=sightings?[0];
            if(cache==null) return null;
            // A private observer hint can save exact ray tests on the next
            // read. Diagnostics and controllers must never prime each other.
            var grid=controller ? (cache.Controllers??=new CandidateGrid()) : (cache.Readers??=new CandidateGrid());
            if(!grid.Sensors) return null;
            grid.BuildSensors(this,seat);
            return grid;
        }

        internal ulong KnowledgePageVersion(int seat,int page) => sightings![seat]!.Page(page);
        internal ulong KnownMembers(int seat,int page) => sightings![seat]!.Members(page);
        internal bool KnowsActor(int seat,int id) => Find(id) is Unit u &&
            sightings![seat]!.Visible(units.Hot.Rank(u.Row));
        internal (long Serial,int Since,int After) KnownSighting(int seat,int id) => sightings![seat]!.Mark(id);
        internal RidgeExploration? Exploration(int seat) => sightings![seat]!.Explored;

        // Snapshots are an in-memory acceleration for the same recorded
        // match. They neither enter the canonical state nor grant access
        // to a different viewer. Revalidate membership after a staged edit.
        internal sealed class KnowledgeSnapshot
        {
            private readonly (long Serial,int Through,RidgeExploration? Land,
                Disclosure[] Rows)[] seats;
            internal readonly long Bytes;
            private readonly object directory;
            internal KnowledgeSnapshot(Duel source)
            {
                directory=source.dependencies.Knowledge!.Directory;
                seats=new (long,int,RidgeExploration?,Disclosure[])[source.SeatCount];
                Bytes=40;
                for(int i=0;i<seats.Length;i++)
                {
                    var s=source.sightings![i]!;
                    var rows=s.Current.Active.ToArray();
                    seats[i]=(s.Serial,s.Through,s.Explored,rows);
                    Bytes+=64L+40L*rows.Length+(s.Explored?.Bytes??0);
                }
            }

            internal void Restore(Duel target,HashSet<int>? replaced)
            {
                if(target.SeatCount!=seats.Length) throw new InvalidOperationException("Knowledge roster mismatch.");
                for(int i=0;i<seats.Length;i++)
                    if(seats[i].Land is RidgeExploration land && !land.Matches(target.layout,i))
                        throw new InvalidOperationException("Knowledge survey mismatch.");
                var result=new Sightings?[seats.Length];
                var index=target.dependencies.Knowledge??=new KnowledgeIndex(seats.Length);
                for(int i=0;i<seats.Length;i++)
                {
                    var saved=seats[i];
                    var viewer=index.Open(i);
                    viewer.Serial=saved.Serial;
                    viewer.Through=saved.Through;
                    if(saved.Land!=null) viewer.Survey.Restore(saved.Land,target.layout,i,target.Tick);
                    viewer.Current.Restore(target,saved.Rows,index.Directory!=directory,replaced);
                    result[i]=viewer;
                }
                target.dependencies.Knowledge?.Expire();
                target.sightings=result;
            }
        }

        internal KnowledgeSnapshot CaptureKnowledge()
        {
            PrepareKnowledge();
            return new KnowledgeSnapshot(this);
        }

        internal void RestoreKnowledge(KnowledgeSnapshot state,HashSet<int>? replaced=null)
        {
            state.Restore(this,replaced);
            PrepareKnowledge();
        }

        private struct Disclosure
        {
            internal long Serial;
            internal ulong Generation;
            internal int Id,Owner,Since,After,Observer;
            internal Hull Kind;
        }

        // Keep the ID directory sparse. The authoritative disclosure rows
        // themselves occupy a compact prefix, never a roster per viewer.
        // Only a checkpoint takes an immutable copy beyond a phase lease.
        private sealed class Disclosures
        {
            private readonly Dictionary<int,int> slots=new();
            private readonly PhaseColumn<Disclosure> rows=new(ColumnUse.Knowledge);
            internal ReadOnlySpan<Disclosure> Active => rows.Span.Slice(0,slots.Count);
            internal Disclosure this[int id] => rows[slots[id]];
            internal void Clear() => slots.Clear();
            internal void Enroll(Duel game) => rows.Reserve(game,rows.Length,slots.Count);

            internal void Restore(Duel game,ReadOnlySpan<Disclosure> saved,bool rebind,HashSet<int>? replaced)
            {
                slots.Clear();
                var output=rows.Reserve(game,saved.Length);
                for(int i=0;i<saved.Length;i++)
                {
                    var item=saved[i];
                    // A staged replacement may restore every field of the
                    // previous actor, even its owner and position.
                    if(replaced?.Contains(item.Id)==true) continue;
                    // A restored world issues new generation numbers in load
                    // order. A checkpoint in the same world must instead see
                    // any intervening retirements, even with identical IDs.
                    if(rebind)
                    {
                        var actor=game.Find(item.Id);
                        if(actor==null || actor.Seat!=item.Owner || actor.Kind!=item.Kind) continue;
                        item.Generation=actor.Generation;
                    }
                    int offset=slots.Count;
                    slots.Add(item.Id,offset);
                    output[offset]=item;
                }
            }

            internal bool TryGetValue(int id,out Disclosure seen)
            {
                if(slots.TryGetValue(id,out int i))
                {
                    seen=rows[i];
                    return true;
                }
                seen=default;
                return false;
            }

            internal void Put(Duel game,in Disclosure seen)
            {
                if(slots.TryGetValue(seen.Id,out int i))
                {
                    rows[i]=seen;
                    return;
                }
                i=slots.Count;
                var output=rows.Span;
                if(i==output.Length)
                    output=rows.Reserve(game,Math.Max(1,checked(i*2)),i);
                slots.Add(seen.Id,i);
                output[i]=seen;
            }

            internal bool Remove(int id)
            {
                if(!slots.TryGetValue(id,out int i)) return false;
                slots.Remove(id);
                int last=slots.Count;
                var output=rows.Span;
                if(i<last)
                {
                    output[i]=output[last];
                    slots[output[i].Id]=i;
                }
                output[last]=default;
                return true;
            }
        }

        private sealed class Sightings
        {
            private readonly int seat;
            private SensorStamp origins;
            private ulong signals, concealment;
            private int grants;
            private bool opening;
            internal long Serial;
            internal int Through;
            internal long Updates;
            internal CandidateGrid? Readers,Controllers;
            internal Disclosures Current=new();
            private Disclosures next=new();
            internal SurveyMemory Survey=new();
            internal RidgeExploration? Explored => Survey.Frozen;

            // A live switch must still see its old audience if a later
            // tick changes identity. Seal foreign marks in the existing
            // disclosure pass. Allocate a payload only on pages with marks.
            private (long,int,int)[]?[]? cues;
            private bool[]? sharedCues;
            internal long CopiedCueBytes,CopiedCuePages;
            private void AllocateCues(int count)
            {
                cues=new (long,int,int)[count][];
                sharedCues=new bool[count];
            }

            private void RecordCue(int index,(long,int,int) value)
            {
                if(cues==null) return;
                int page=index/PublicationWidth,slot=index%PublicationWidth;
                var rows=cues[page];
                if(rows==null ? value.Item1==0 : rows[slot]==value) return;
                if(rows==null || sharedCues![page])
                {
                    var moved=new (long,int,int)[PublicationWidth];
                    if(rows!=null)
                    {
                        rows.CopyTo(moved,0);
                        CopiedCueBytes+=PublicationWidth*(sizeof(long)+2*sizeof(int));
                    }
                    CopiedCuePages++;
                    rows=cues[page]=moved;
                    sharedCues![page]=false;
                }
                rows[slot]=value;
                CopiedCueBytes+=sizeof(long)+2*sizeof(int);
            }

            internal (long,int,int)[]? FreezeCues(Duel game,int page,ref long visits)
            {
                if(cues==null)
                {
                    // Attaching a live audience to a previously headless
                    // match does not force visibility recomputation.
                    AllocateCues(pageCount);
                    cueMembership=game.units.MembershipVersion;
                    foreach(var seen in Current.Active)
                    {
                        visits++;
                        int rank=game.units.Hot.Rank(game.Find(seen.Id)!.Row);
                        RecordCue(rank,(seen.Serial,seen.Since,seen.After));
                    }
                }
                sharedCues![page]=true;
                return cues![page];
            }

            internal Sightings(int seat) => this.seat=seat;
            internal bool Visible(int i) => (members[i/PublicationWidth]&(1UL<<(i%PublicationWidth)))!=0;
            internal (long Serial,int Since,int After) Mark(int id)
            {
                var entry=Current[id];
                return (entry.Serial,entry.Since,entry.After);
            }

            // A queue append, stock reservation or worker redirect leaves
            // visibility unchanged. Facing, a scout starting or stopping a
            // scan and signal changes are independent of origin movement.
            private ulong versions;
            private RidgeMap? layer;
            private readonly PhaseColumn<ulong> pages=new(ColumnUse.Knowledge),members=new(ColumnUse.Knowledge,bits:true);
            private int pageCount;
            private ulong cueMembership;

            internal void Reset()
            {
                origins=default;
                Serial=Updates=0;
                Through=pageCount=0;
                cues=null; sharedCues=null;
                layer=null;
                Current.Clear();
                next.Clear();
                Survey=new SurveyMemory();
            }

            internal void Enroll(Duel game)
            {
                pages.Reserve(game,pageCount,pageCount);
                members.Reserve(game,pageCount,pageCount);
                Current.Enroll(game);
                next.Enroll(game);
            }

            internal ulong Page(int page) => pages[page];
            internal ulong Members(int page) => members[page];

            internal bool Pending(Duel game) => !origins.Matches(game) ||
                signals!=game.units.SignalVersion || concealment!=game.dependencies.Concealment ||
                grants!=game.SightMask(seat) || Through!=game.shotSerial[seat] ||
                versions!=game.units.Hot.KnowledgeVersion || layer!=game.TravelFor(seat) ||
                opening!=(game.layout.FreePlacement && !game.BothReady);

            internal void Update(Duel game,MapSight eyes,KnowledgeIndex index,ReadOnlySpan<EyeState> inputs,
                ReadOnlySpan<SightChange> changes,int rim,bool full)
            {
                Updates++;
                int mask=game.SightMask(seat);
                bool review=full || !changes.IsEmpty || grants!=mask || layer!=game.TravelFor(seat);
                full|=grants!=mask || layer==null;
                opening=game.layout.FreePlacement && !game.BothReady;
                grants=mask;
                if(review)
                {
                    Survey.Begin(game,seat,eyes,full);
                    full|=Survey.AllSources;
                    if(full)
                    {
                        int count=(game.units.Count+PublicationWidth-1)/PublicationWidth;
                        var revisions=pages.Reserve(game,count);
                        var selected=members.Reserve(game,count);
                        selected.Clear();
                        if((cues!=null || game.CanWatch) && (cues==null || game.units.MembershipVersion!=cueMembership))
                        {
                            AllocateCues(count);
                            cueMembership=game.units.MembershipVersion;
                        }
                        pageCount=count;
                        for(int i=0;i<count;i++) revisions[i]=checked(++game.dependencies.PageVersion);
                        next.Clear();
                        index.Work.Full++;
                        for(int i=0;i<game.units.Count;i++) Include(game,index,eyes,i,true,revisions,selected,inputs[i]);
                        (Current,next)=(next,Current);
                        next.Clear();
                    }
                    else
                    {
                        index.Work.Local++;
                        var revisions=pages.Span;
                        var selected=members.Span;
                        var rows=index.SharedPoints ? index.Grid.PointRows(seat) :
                            index.Grid.KnowledgeRows(game,seat,changes,rim);
                        var selection=new CandidateRows(rows,game.units.Count);
                        for(int i=selection.Next();i>=0;i=selection.Next()) Include(game,index,eyes,i,false,revisions,selected,inputs[i]);
                    }
                    Survey.Finish(game,seat,eyes,Current);
                }
                Survey.Advance(game.Tick);
                Through=game.shotSerial[seat];
                origins=new SensorStamp(game);
                signals=game.units.SignalVersion;
                concealment=game.dependencies.Concealment;
                versions=game.units.Hot.KnowledgeVersion;
                layer=game.TravelFor(seat);
            }

            private void Include(Duel game,KnowledgeIndex index,MapSight eyes,int i,bool full,
                Span<ulong> revisions,Span<ulong> selected,in EyeState eye)
            {
                index.Work.Visits++;
                var actor=game.units[i];
                int page=i/PublicationWidth;
                ulong bit=1UL<<(i%PublicationWidth);
                bool own=actor.Seat==seat;
                bool was=(selected[page]&bit)!=0;
                bool present=(!opening || own) && actor.Health>0;
                bool point=!full && index.SharedPoints && index.Grid.ResolvedPoint(i);
                int witness=0;
                if(point)
                {
                    bool source=(grants&(1<<actor.Seat))!=0;
                    if(!source && grants!=0)
                        witness=index.Grid.PointWitness(game,i,grants);
                    present=source || witness!=0;
                    // Identity and membership changes force a full cut.
                    // A continuing mobile contact has no building memory
                    // or new cue. Only a moved authorized source paints land.
                    if(was==present)
                    {
                        if(source && eye.Exposure==index.Generation)
                            Survey.Observe(game,seat,actor,eye,true);
                        return;
                    }
                }
                Disclosure seen=default;
                bool retained=!own && Current.TryGetValue(actor.Id,out seen) &&
                    seen.Owner==actor.Seat && seen.Kind==actor.Kind && seen.Generation==actor.Generation;
                if(present && !point)
                {
                    index.Work.Tests++;
                    if(retained && seen.Observer!=0) eyes.Grid?.ResumeHint(actor.Id,seen.Observer);
                    present=game.Disclosed(seat,actor,eyes,i);
                }
                if(!full && (was!=present || present && !own && !retained))
                    revisions[page]=checked(++game.dependencies.PageVersion);
                if(!present)
                {
                    selected[page]&=~bit;
                    if(!own) RecordCue(i,default);
                    if(!full && Current.Remove(actor.Id) && !RidgeStats.Mobile(actor.Kind)) Survey.SiteLost();
                    return;
                }
                selected[page]|=bit;
                Survey.Observe(game,seat,actor,eye,full || eye.Exposure==index.Generation);
                if(own) return;
                if(!retained) seen=new Disclosure { Id=actor.Id, Owner=actor.Seat, Kind=actor.Kind, Generation=actor.Generation,
                    Serial=checked(++Serial), Since=game.Tick, After=Through };
                if(full || !retained) RecordCue(i,(seen.Serial,seen.Since,seen.After));
                seen.Observer=point ? witness : eyes.Grid?.ObserverHint(game,seat,actor)??0;
                (full ? next : Current).Put(game,seen);
            }

            internal Disclosure MarkFor(Contact actor)
            {
                var seen=Current[actor.Id];
                if(seen.Owner!=actor.Seat || seen.Kind!=actor.Kind)
                    throw new InvalidOperationException("Contact belongs to a different disclosure.");
                return seen;
            }

            internal void Publish(DuelView report)
            {
                report.Exploration=Explored;
                var rows=report.Selection;
                for(int i=0;i<rows.Count;i++)
                {
                    var actor=rows.At(i);
                    if(actor.Seat==seat) continue;
                    var seen=MarkFor(actor);
                    rows.Stamp(i,seen.Serial,seen.Since,seen.After);
                }
            }
        }
        // Exploration is an append-only bit plane during play. Only a
        // changed authorized source, wall or range can expose a new cell.
        // A deployment rehearsal may be replaced before the clock starts.
        private sealed class SurveyMemory
        {
            private readonly RidgeMap.SurveyRays rays=new();
            private RidgeVision.Source? previousShop,previousRelay;
            private RidgeMap? prior,map;
            private int last=-1,left,bottom,width,height,high;
            private bool reray;
            internal bool AllSources => reray;
            // Frozen exploration planes are retained by arbitrary readers,
            // including readers outliving the match's native storage lease.
            private uint[] cells=Array.Empty<uint>();
            internal RidgeExploration? Frozen { get; private set; }

            // Remember only structures in previously authorized cuts. A
            // viewer who never opened the lens gets the same last-seen age.
            private Dictionary<int,RidgeExploration.Building> known=new(), retained=new();
            private RidgeExploration.Building[] marks=Array.Empty<RidgeExploration.Building>();
            private bool changed;
            internal void Advance(int tick) => last=tick;
            internal void SiteLost() => changed=true;

            private void ForgetSites()
            {
                known.Clear();
                retained.Clear();
                marks=Array.Empty<RidgeExploration.Building>();
                changed=true;
            }

            internal void Restore(RidgeExploration land,RidgeMap layout,int seat,int tick)
            {
                if(!land.Matches(layout,seat)) throw new InvalidOperationException("Exploration belongs to another survey.");
                Frozen=land;
                cells=land.CloneWords();
                last=tick;
                marks=land.Buildings.ToArray();
                foreach(var mark in marks) known.Add(mark.Id,mark);
            }

            internal void Begin(Duel game,int seat,MapSight eyes,bool full)
            {
                if(!game.Config.Fog)
                {
                    map=prior=null;
                    ForgetSites();
                    reray=false;
                    previousShop=previousRelay=null;
                    Frozen=null;
                    cells=Array.Empty<uint>();
                    last=-1;
                    return;
                }
                map=game.ReportedPassages(seat,false,null,null,out _,eyes);
                width=RidgeExploration.Columns(map);
                height=RidgeExploration.Rows(map);
                left=OriginX-map.Margin;
                bottom=map.Bottom;
                bool replacement=prior!=null && !prior.SameSurvey(map);
                reray=prior==null || high!=game.Config.HighSight || replacement ||
                    prior.OpenMask!=map.OpenMask || prior.ClearedMask!=map.ClearedMask ||
                    prior.FreePlacement!=map.FreePlacement || prior.Structures.Length!=map.Structures.Length;
                if(!reray && prior!=map)
                    for(int i=0;i<map.Structures.Length;i++)
                        if(!prior!.Structures[i].SameOccupancy(map.Structures[i])) { reray=true; break; }
                high=game.Config.HighSight;
                bool reset=game.Tick==0 && last==0 && !game.BothReady;
                if(replacement || cells.Length==0 || game.Tick<last || reset)
                {
                    ForgetSites();
                    cells=new uint[CandidateWords(checked(width*height))];
                    Frozen=null;
                    reray=true;
                }
                if(reray || full) { previousShop=previousRelay=null; changed=true; }
            }

            internal void Observe(Duel game,int seat,Unit actor,in EyeState eye,bool moved)
            {
                if(map==null) return;
                if(moved && game.CanSeeThrough(seat,actor.Seat) && eye.Radius>=0)
                {
                    // Same authorized optics as RidgeVision.Observers.
                    // A shared contact supplies no private fitting details.
                    int radius=actor.Seat==seat ? eye.Radius : 0;
                    Source(game.Config,new RidgeVision.Source(actor.Id,eye.X,eye.Y,radius,true));
                }
                if(actor.Seat==seat || RidgeStats.Mobile(actor.Kind))
                {
                    if(known.Count!=0 && known.Remove(actor.Id)) changed=true;
                    return;
                }
                var point=RidgeExploration.BuildingCentre(map,actor.Kind,actor.MapX,actor.MapY,actor.Heading);
                if(!known.TryGetValue(actor.Id,out var old) || !old.Live || old.X!=point.X ||
                    old.Y!=point.Y || old.Kind!=actor.Kind || old.Owner!=actor.Seat)
                {
                    known[actor.Id]=new RidgeExploration.Building(actor.Id,actor.Seat,actor.Kind,point.X,point.Y,true,-1);
                    changed=true;
                }
                int col=Math.Min(width-1,(point.X-left)/RidgeExploration.Cell);
                int row=Math.Min(height-1,(bottom-point.Y)/RidgeExploration.Cell);
                if(col>=0 && row>=0) Record(row*width+col);
            }

            private void Remember(Duel game,int seat,MapSight eyes,Disclosures current)
            {
                if(!changed && (map!.FreePlacement || known.Count==0)) return;
                retained.Clear();
                foreach(var site in known.Values)
                {
                    if(current.TryGetValue(site.Id,out var seen) && seen.Owner==site.Owner && seen.Kind==site.Kind)
                        retained.Add(site.Id,site);
                    else if(!map!.FreePlacement && !game.SeesPoint(seat,site.X,site.Y,eyes))
                        retained.Add(site.Id,site.Live ? new RidgeExploration.Building(site.Id,site.Owner,
                            site.Kind,site.X,site.Y,false,last) : site);
                }
                // The private map is authoritative for remembered lots. The
                // physical roster cannot reveal remote demolition or movement.
                if(map!.FreePlacement)
                    foreach(var lot in map.Structures)
                    {
                        if(!game.Player(lot.Seat) || lot.Seat==seat || retained.ContainsKey(lot.Id)) continue;
                        int tick=known.TryGetValue(lot.Id,out var old) && old.Owner==lot.Seat && old.Kind==lot.Kind
                            ? old.Live ? last : old.Tick : -1;
                        retained.Add(lot.Id,new RidgeExploration.Building(lot.Id,lot.Seat,lot.Kind,lot.X,lot.Y,false,tick));
                    }
                (known,retained)=(retained,known);
                retained.Clear();
                if(changed || marks.Length!=known.Count)
                {
                    marks=known.Count==0 ? Array.Empty<RidgeExploration.Building>() :
                        new RidgeExploration.Building[known.Count];
                    known.Values.CopyTo(marks,0);
                }
                changed=false;
            }

            internal void Finish(Duel game,int seat,MapSight eyes,Disclosures current)
            {
                if(map==null) return;
                int bank=game.BankOf(seat);
                var shop=game.ReportWorks(seat,seat);
                int range=RidgeActions.ShopVision(game.sides[seat],shop,game.Config,game.Tick);
                if(range>0)
                {
                    var p=shop.Point(map,bank);
                    FixedSource(game.Config,new RidgeVision.Source(0,p.X,p.Y,range),ref previousShop);
                }
                int relay=RidgeFeature.Service(bank);
                if(game.Participants.Paired && game.HasFeature(relay) &&
                    game.ReportedFeature(seat,false,relay,eyes).Health>0)
                {
                    var p=map.ServicePoint(bank);
                    FixedSource(game.Config,new RidgeVision.Source(-1,p.X,p.Y,
                        RidgeTactics.Ambient(game.Config,game.Tick,game.Config.RelaySight)),ref previousRelay);
                }
                var before=marks;
                Remember(game,seat,eyes,current);
                prior=map;
                rays.Clear();
                if(Frozen==null || before!=marks) Frozen=new RidgeExploration(map,seat,cells,marks);
            }

            private void Record(int index)
            {
                uint bit=1u<<(index&31);
                int word=index>>5;
                if((cells[word]&bit)!=0) return;
                if(Frozen!=null)
                {
                    cells=(uint[])cells.Clone();
                    Frozen=null;
                }
                cells[word]|=bit;
            }

            private void FixedSource(RidgeConfig rules,RidgeVision.Source origin,ref RidgeVision.Source? previous)
            {
                if(previous is RidgeVision.Source old && old.X==origin.X && old.Y==origin.Y && old.Radius==origin.Radius) return;
                previous=origin;
                Source(rules,origin);
            }

            private void Source(RidgeConfig rules,RidgeVision.Source origin)
            {
                var range=new RidgeTactics.SightRange(rules,origin.Radius,origin.Elevated);
                const int cell=RidgeExploration.Cell;
                int ox=origin.X,oy=origin.Y,bound=range.Limit;
                int x0=Math.Max(0,(ox-left-bound)/cell),x1=Math.Min(width-1,(ox-left+bound)/cell);
                int z0=Math.Max(0,(bottom-oy-bound)/cell),z1=Math.Min(height-1,(bottom-oy+bound)/cell);
                if(x1<x0) return;
                bool started=false;
                for(int j=z0;j<=z1;j++)
                {
                    int y=bottom-j*cell-cell/2;
                    long dy=y-oy;
                    int start=j*width+x0,end=j*width+x1;
                    for(int k=start>>5;k<=end>>5;k++)
                    {
                        uint pending=~cells[k];
                        if(k==start>>5) pending&=uint.MaxValue<<(start&31);
                        if(k==end>>5) pending&=uint.MaxValue>>(31-(end&31));
                        while(pending!=0)
                        {
                            int spot=(k<<5)+RidgeBits.TakeBit(ref pending);
                            int x=left+(spot-j*width)*cell+cell/2;
                            long dx=x-ox;
                            if(!range.Contains(map!,ox,oy,x,y,dx*dx+dy*dy)) continue;
                            if(!started) { rays.Begin(map!,ox,oy,bound); started=true; }
                            if(rays.FireLine(x,y)) Record(spot);
                        }
                    }
                }
            }
        }
    }

    // A frozen, viewer-specific exploration plane, independent of the
    // renderer's current sight, mobile silhouettes and presentation cuts.
    public sealed class RidgeExploration
    {
        public const int Cell=2000; // millimetres per survey sample
        public readonly struct Building
        {
            internal readonly int Id;
            public readonly int Owner,X,Y,Tick;
            public readonly Hull Kind;
            public readonly bool Live;
            internal Building(int id,int owner,Hull kind,int x,int y,bool live,int tick)
            { Id=id; Owner=owner; Kind=kind; X=x; Y=y; Live=live; Tick=tick; }
        }
        private readonly Building[] buildings;
        public ReadOnlySpan<Building> Buildings => buildings;
        private readonly RidgeMap survey;
        public int Seat { get; }
        private readonly uint[] bits;
        internal uint[] CloneWords() => (uint[])bits.Clone();
        internal long Bytes => 80L+4L*bits.Length+24L*buildings.Length;
        public static int Columns(RidgeMap map) => (map.Margin*2+Cell-1)/Cell;
        public static int Rows(RidgeMap map) => (map.Bottom-map.Top+Cell-1)/Cell;
        internal RidgeExploration(RidgeMap map,int seat,uint[] cells,Building[] places)
        {
            survey=map.Survey;
            Seat=seat;
            bits=cells;
            buildings=places;
        }

        public static (int X,int Y) BuildingCentre(RidgeMap map,Hull kind,int x,int y,int heading) =>
            kind==Hull.Dock && map.Coast is RidgeCoast coast && coast.TryDock(x,y,out var site,heading:heading)
                ? site.At(site.Pier.Offset) : (x,y);

        internal bool Matches(RidgeMap map,int seat) => Seat==seat && survey.SameSurvey(map);

        public bool SameCoverage(RidgeExploration? other) => other!=null &&
            other.Matches(survey,Seat) && bits.AsSpan().SequenceEqual(other.bits);

        public bool Explored(int x,int y)
        {
            if(x<OriginX-survey.Margin || x>OriginX+survey.Margin || y<survey.Top || y>survey.Bottom) return false;
            int width=Columns(survey);
            int col=Math.Min(width-1,(x-OriginX+survey.Margin)/Cell);
            int row=Math.Min(Rows(survey)-1,(survey.Bottom-y)/Cell);
            int index=row*width+col;
            return (bits[index>>5]&(1u<<(index&31)))!=0;
        }

        public void CopyTo(int seat,RidgeMap map,Span<byte> output)
        {
            if(!Matches(map,seat) || output.Length!=checked(Columns(map)*Rows(map)))
                throw new InvalidOperationException("Wrong exploration viewer or terrain.");
            output.Clear();
            for(int k=0;k<bits.Length;k++)
            {
                uint pending=bits[k];
                while(pending!=0) output[(k<<5)+RidgeBits.TakeBit(ref pending)]=255;
            }
        }
    }

    // A stopped development fixture owns its own reconstruction recipe.
    // Rebuild from the original survey and inputs, never from occupied walls
    // or another match's derived state. The old match remains usable if a
    // preflight, reconstruction or validation fails.
    public sealed class RidgeFixture
    {
        private readonly Func<RidgeScaleSnapshot,Duel> reconstruct;
        private readonly RidgeScaleSnapshot original;
        private bool replacing;
        public Duel Current { get; private set; }
        public long Generation { get; private set; }
        public event Action<RidgeScaleSnapshot>? Replacing;
        public event Action<Duel>? Replaced;

        public RidgeFixture(RidgeScaleSnapshot initial, Func<RidgeScaleSnapshot,Duel> reconstruct)
        {
            this.reconstruct = reconstruct ?? throw new ArgumentNullException(nameof(reconstruct));
            original = initial ?? throw new ArgumentNullException(nameof(initial));
            Current = Build(initial);
        }

        private static bool Stopped(Duel game) => game.Phase == RidgePhase.Idle &&
            !game.StepPending && (game.Tick == 0 || game.Paused || game.Winner >= 0);

        private Duel Build(RidgeScaleSnapshot scale)
        {
            var next = reconstruct(scale);
            if (next == null || next.Map != Arena.Ridge || !ReferenceEquals(next.Scale, scale) || !Stopped(next))
                throw new InvalidOperationException("Reconstruction needs a stopped match with the requested scale.");
            return next;
        }

        public void Reset(long expectedGeneration) => Replace(original, expectedGeneration);
        public void Replace(RidgeScaleSnapshot scale, long expectedGeneration)
        {
            if (scale == null) throw new ArgumentNullException(nameof(scale));
            if (replacing || Generation != expectedGeneration || !Stopped(Current))
                throw new InvalidOperationException("Stale or running fixture.");
            replacing = true;
            try
            {
                long revision = Current.Revision;
                Replacing?.Invoke(scale);
                var next = Build(scale);
                if (ReferenceEquals(Current,next) || !Current.SameFixture(next) ||
                    Current.Revision != revision || !Stopped(Current))
                    throw new InvalidOperationException("Reconstruction did not reproduce the stopped position.");
                var previous = Current;
                Current = next;
                Generation++;
                try { Replaced?.Invoke(next); }
                catch
                {
                    Current = previous;
                    Generation--;
                    throw;
                }
            }
            finally { replacing = false; }
        }
    }
}
