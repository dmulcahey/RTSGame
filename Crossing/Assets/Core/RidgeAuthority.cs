#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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
        FinalObservation, Standing, Intents, End,
        Interrupted     // terminal on this instance, recover from a sealed cut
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
        private static readonly PreparationMetrics[] bySite=
            new PreparationMetrics[Enum.GetValues(typeof(PreparationSite)).Length];

        // Sample once per diagnostic lifetime. The joined totals and all
        // per-site counts must describe exactly the same interval.
        public static PreparationMetrics[] PreparationProfile(out PreparationMetrics total)
        {
            lock(preparationSync)
            {
                total=preparationTotals;
                return (PreparationMetrics[])bySite.Clone();
            }
        }

        internal static void RecordPreparation(in RidgePreparation.Sample work,PreparationSite site)
        {
            lock(preparationSync)
            {
                preparationTotals.Add(work);
                bySite[(int)site].Add(work);
            }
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
            internal ulong Optics, OpticsChanges, Concealment, PageVersion;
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
            private readonly ulong deployments, changes;
            private readonly bool finalObservation;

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
                deployments=game.units.Hot.DeploymentVersion;
                changes=game.dependencies.OpticsChanges;
                finalObservation=game.Phase==RidgePhase.FinalObservation;
            }

            internal bool Matches(Duel game) => Matches(game,game.units.Hot.PositionVersion);

            // Only the ordered travel journal may account for a later write.
            internal bool Matches(Duel game,ulong recordedPosition) =>
                optics==game.dependencies.Optics && SameSensorRows(game,recordedPosition);

            // A building observation can cross the broad phase epoch only
            // with a separate proof for every seat and deployed optic.
            internal bool SameSensorRows(Duel game,ulong recordedPosition) =>
                tick==game.Tick && SameBodies(game,recordedPosition);

            // Only the completed final observation can lend eyes across
            // the clock. SensorPhase selects the exact FieldSensor table.
            // CurrentSensors also checks grants, research and live links.
            internal bool PursuitRows(Duel game) =>
                finalObservation && game.Phase==RidgePhase.Pursuit && tick==game.Tick-1 &&
                changes==game.dependencies.OpticsChanges && deployments==game.units.Hot.DeploymentVersion &&
                SameBodies(game,game.units.Hot.PositionVersion) &&
                game.Config.SensorPhase(tick)==game.Config.SensorPhase(game.Tick);

            private bool SameBodies(Duel game,ulong recordedPosition) =>
                owner==game && rules==game.ConfigRevision && active==game.ActiveMask && terrain==game.CurrentPassages &&
                membership==game.units.MembershipVersion && position==recordedPosition &&
                vitality==game.units.Hot.VitalVersion;
        }

        // Phase changes expire ordinary readers. Explicit edits and
        // unclassified commands also break cross-tick pursuit reuse.
        private void InvalidateOptics()
        {
            dependencies.Optics++;
            dependencies.OpticsChanges++;
        }

        // Explicit fixture edits, restoration and replacement can change
        // visibility without a command or an intervening simulation tick.
        internal void InvalidateDerived()
        {
            Revision++;
            dependencies.Knowledge?.Expire();
            InvalidateOptics();
        }

        // Called by the direct writer and by execution of queued legs.
        // A scout can start or stop scanning while its centre stays put.
        // Signal changes also have a roster version, including script edits.
        private void FinishDependencies(Directive order,bool accepted,ref OrderDecision decision)
        {
            if(!accepted || decision.Queued) return;
            if(order.Unit>0 && OrderActor(order.Unit,ref decision) is Unit changed) changed.ScanChanged();
            if(decision.Scanner!=null || order.Action==Maneuver.Face) dependencies.Concealment++;
            if(decision.LocalSight || order.Action is Maneuver.Signal or Maneuver.Face or Maneuver.Pause or
                Maneuver.Step or Maneuver.Train or Maneuver.CancelJob or Maneuver.Maintain or
                Maneuver.RallyNode) return;
            // Unclassified orders, including deployment and scope changes,
            // must reestablish sensor eligibility before another query.
            InvalidateOptics();
        }
        // Only a stopped fixture can request a physical edit. Regenerate the
        // expected survey from our own fields before comparing its full stamp.
        internal bool SameFixture(Duel other,RidgeScaleSnapshot? rebuildAt=null) => map == other.map &&
            (rebuildAt==null ? layout : layout.Survey.WithScale(rebuildAt)).SameSurvey(other.layout) &&
            layout.SameDeposits(other.layout) && layout.FreePlacement == other.layout.FreePlacement &&
            Participants.SameAs(other.Participants) && SameStarts(other) && ActiveMask == other.ActiveMask &&
            Solo == other.Solo && Tick == other.Tick &&
            Paused == other.Paused && AllActiveSeatsReady == other.AllActiveSeatsReady;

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
                // A completed turn can reach idle early after victory.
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

        // Idle can be announced to an internal observer before knowledge
        // and the journal settle. It is not a publication or reentry fence.
        private bool writingTurn, settlingPlan;

        private void CheckWriter(bool nestedController=false)
        {
            if(Phase==RidgePhase.Interrupted)
                throw new InvalidOperationException("Interrupted match. Restore a completed checkpoint.");
            if(writingTurn || (settlingPlan && !nestedController) || Phase!=RidgePhase.Idle || RidgePreparation.InRange)
                throw new InvalidOperationException("A command or tick already owns the match.");
        }

        internal void RequireAuthority() => CheckWriter();

        private void BeginTurn(bool controller=false)
        {
            CheckWriter(controller);
            if(!settlingPlan) recording?.BeforeWrite();
            writingTurn=true;
        }

        // Commands and steps can fail after physical writes and before the
        // journal or knowledge commit. Never expose that tail as an idle cut.
        private void InterruptAuthority()
        {
            if(Phase==RidgePhase.Interrupted) return;
            bool travel=Phase==RidgePhase.Travel;
            Phase=RidgePhase.Interrupted;
            dependencies.Graph=default;
            recording?.Interrupt();
            if(travel) ReleaseTravel();
        }

        private void ReleaseTravel()
        {
            candidates?.ReleasePassengers();
            dependencies.Moving?.End();
        }

        private void EnterPhase(RidgePhase phase,bool sameOrigins=false)
        {
            dependencies.Graph.Enter(Phase,phase);
            // A paused fixture or a restored state may precede the next
            // writer without an intervening command or tick.
            if(phase is RidgePhase.Clock or RidgePhase.Command) PrepareKnowledge();
            // A quiet field may skip the next grid build entirely.
            if(Phase==RidgePhase.Travel) ReleaseTravel();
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
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
        // Cumulative work on this match only. A cell touched by two
        // overlapping changed footprints is admitted once per query.
        internal (long Touched,long Scanned,long Candidates,long Pruned) KnowledgeRegions =>
            dependencies.Knowledge?.Grid.Regions??default;

        // Keep the writer's physical work separate from per-viewer repair
        // and private exploration. A discarded survey still consumed rays.
        internal struct DetectionWork
        {
            internal long Full,Remap,Dirty,Changes,Shared,Points,Private,Unchanged,BlockerCuts,Outside;
        }
        internal struct ExplorationWork
        {
            internal long Sources,Rows,Skipped,Words,ProofReads,ProofWrites,Rays,Writes,Discarded;
            internal long RepairVisits,RepairSources;
        }
        internal DetectionWork Detection => dependencies.Knowledge?.Cost??default;
        internal ExplorationWork ExplorationCost(int seat) => sightings![seat]!.Survey.Cost;
#endif

        // A sensor key names immutable optics within one rule set. Keep
        // the last lookup on the stack of its cell, block or seat loop.
        // Never retain a position, viewer, terrain test or disclosure.
        private ref struct SightProfiles
        {
            internal readonly RidgeConfig Rules;
            private RidgeAdvance.Sensor? current;

            internal SightProfiles(RidgeConfig rules) { Rules=rules; current=null; }

            internal RidgeAdvance.Sensor At(int key)
            {
                if(current==null || current.Key!=key) current=Rules.SensorAt(key);
                return current;
            }
        }

        private readonly struct EyeState
        {
            // The indexed prefix is in roster order, independent of the
            // physical hot row. A detached and reattached ID has a new Life.
            internal readonly int X,Y,SensorKey,Heading,FX,FY,Id;
            internal readonly byte Seat;
            internal readonly Hull Kind;
            private readonly byte conditions;
            internal bool Scanner => (conditions&1)!=0;
            internal bool Emitter => (conditions&2)!=0;
            internal bool FiringExposure => (conditions&16)!=0;
            internal bool Alive => (conditions&4)!=0;
            internal readonly ulong Life,Exposure;
            internal bool Deployed => (conditions&8)!=0;

            internal EyeState(Unit u,int x,int y,int key,ulong generation=0,EyeState previous=default)
                : this(u,x,y,key,generation,previous,u.Heading,u.FaceX,u.FaceY,u.Health,u.FieldDeployed) { }

            internal EyeState(Unit u,int x,int y,int key,ulong generation,in EyeState previous,
                int heading,int faceX,int faceY,int health,bool deployed)
            {
                Id=u.Id;
                Seat=checked((byte)u.Seat);
                Kind=u.Kind;
                Life=u.Generation;
                X=x; Y=y; SensorKey=key;
                Heading=heading;
                FX=faceX; FY=faceY;
                conditions=(byte)((u.Kind==Hull.Scout && Stationary(u) ? 1 : 0) |
                    (u.Emitting ? 2 : 0) | (health>0 ? 4 : 0) | (deployed ? 8 : 0) | (u.ShotRevealUntil>0 ? 16 : 0));
                Exposure=Life!=previous.Life || X!=previous.X || Y!=previous.Y || SensorKey!=previous.SensorKey ||
                    (u.ShotRevealUntil>0)!=previous.FiringExposure
                    ? generation : previous.Exposure;
            }

            internal bool Optics(in EyeState other) => Life!=other.Life || X!=other.X || Y!=other.Y || SensorKey!=other.SensorKey ||
                Scanner!=other.Scanner || Emitter!=other.Emitter;
            // A discharge changes only the shooter's disclosure. Its own
            // sensor footprint and neighboring contacts remain unchanged.
            // Detect uses the rounded centre for a point hull. Its heading
            // still publishes and affects armour, but cannot change a ray.
            // A body can rotate a nearer surface into or out of sight.
            internal bool Changed(in EyeState other) => Alive!=other.Alive || Optics(other) ||
                FiringExposure!=other.FiringExposure ||
                (Heading!=other.Heading || FX!=other.FX || FY!=other.FY) && !RidgeBody.IsPoint(Kind);
        }

        // Use the same integer rectangles as RidgeMap.Footprints(0).
        // Buildings can move, rotate, appear or retire in one cut. Strip
        // the common ordered ends and cover both versions of the middle.
        // The physical map and a seat's remembered map have distinct edits.
        private struct SightBlockers
        {
            internal bool Any;
            internal int L,T,R,B;

            internal static bool Between(RidgeMap prior,RidgeMap map,out SightBlockers span)
            {
                span=default;
                if(!prior.FreePlacement || !map.FreePlacement ||
                    !prior.SameSurvey(map) || prior.OpenMask!=map.OpenMask ||
                    prior.ClearedMask!=map.ClearedMask || !prior.SameCuts(map)) return false;
                // Travelling equipment contributes only to movement walls.
                if(!prior.SameWrecks(map))
                {
                    var was=prior.WreckBounds;
                    var now=map.WreckBounds;
                    int head=0,last=was.Length,end=now.Length;
                    while(head<last && head<end && was[head]==now[head]) head++;
                    while(head<last && head<end && was[last-1]==now[end-1]) { last--; end--; }
                    for(int j=head;j<last;j++) span.Add(was[j]);
                    for(int j=head;j<end;j++) span.Add(now[j]);
                }
                if(prior.Structures.SameStorage(map.Structures)) return true;
                var old=prior.Structures;
                var next=map.Structures;
                int i=0,a=old.Length,b=next.Length;
                while(i<a && i<b && old[i].SameOccupancy(next[i])) i++;
                while(i<a && i<b && old[a-1].SameOccupancy(next[b-1])) { a--; b--; }
                for(int j=i;j<a;j++) span.Add(old[j]);
                for(int j=i;j<b;j++) span.Add(next[j]);
                return true;
            }

            private void Add(in RidgeSite site) =>
                Add((site.X-site.HalfX,site.Y-site.HalfY,site.X+site.HalfX,site.Y+site.HalfY));

            private void Add((int L,int T,int R,int B) box)
            {
                var (l,t,r,b)=box;
                L=Any ? Math.Min(L,l) : l;
                T=Any ? Math.Min(T,t) : t;
                R=Any ? Math.Max(R,r) : r;
                B=Any ? Math.Max(B,b) : b;
                Any=true;
            }

            internal void Expand(int reach)
            {
                L-=reach; T-=reach; R+=reach; B+=reach;
            }

            internal bool InReach(int x,int y,int reach) =>
                x+reach>=L && x-reach<=R && y+reach>=T && y-reach<=B;
        }

        // The journal feeds only footprint selection. Keep the two centres
        // and their actual profiles, without copying two full actor records.
        private readonly struct SightEnd
        {
            internal readonly int X,Y,SensorKey;
            internal SightEnd(in EyeState eye)
            {
                X=eye.X; Y=eye.Y;
                // The default eye is absent. Zero is a real sensor key.
                SensorKey=eye.Life!=0 ? eye.SensorKey : -1;
            }

            internal long LimitSquared(RidgeConfig rules)
            {
                if(SensorKey<0) return -1;
                long reach=rules.SensorAt(SensorKey).Range.Limit;
                return reach*reach;
            }
        }

        private readonly struct SightChange
        {
            // A departure retains its old owner and footprint only. Its
            // rank can already belong to a survivor in the current grid.
            internal readonly int Rank;
            internal readonly SightEnd Before,After;
            internal readonly byte Seat;
            [Flags] private enum Delta : byte { Alive=1, Optics=2, OldEmitter=4, NewEmitter=8 }
            private readonly Delta changed;
            internal bool AliveChanged => (changed&Delta.Alive)!=0;
            internal bool OpticsChanged => (changed&Delta.Optics)!=0;
            internal bool WasEmitting => (changed&Delta.OldEmitter)!=0;
            internal bool Emitting => (changed&Delta.NewEmitter)!=0;

            internal SightChange(int rank,in EyeState before,in EyeState after)
            {
                Rank=rank;
                Before=new SightEnd(before);
                After=new SightEnd(after);
                Seat=rank<0 ? before.Seat : after.Seat;
                changed=(before.Alive!=after.Alive ? Delta.Alive : 0) |
                    (before.Optics(after) ? Delta.Optics : 0) |
                    (before.Emitter ? Delta.OldEmitter : 0) | (after.Emitter ? Delta.NewEmitter : 0);
            }
        }

        private sealed partial class CandidateGrid
        {
            // A complete BuildSensors owns this proof. Other uses of the
            // grid invalidate sensorRevision or change the audience. The
            // knowledge version includes the deploying scout's writer.
            private long preparedRevision=-1;
            private RidgeRoster? preparedRoster;
            private ulong preparedKnowledge;
            private (int Fit,bool Network)[]? preparedFittings;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            internal long ReusedSensors;
#endif
            private bool CurrentSensors(Duel game,int? seat,bool pursuit=false)
            {
                if(preparedRevision<0 || sensorRevision!=preparedRevision || audience!=seat ||
                    preparedRoster!=game.Participants || positionCount!=game.units.Count ||
                    !seat.HasValue && indexedOrigins!=positionCount) return false;
                // A change to orders or concealment need not move a sensor.
                // Pursuit proves each input to GatherSensor independently
                // and always rechecks detection at the ordered decision.
                if(pursuit)
                {
                    if(seat.HasValue || game.candidates!=this || !originStamp.PursuitRows(game)) return false;
                }
                else if(preparedKnowledge!=game.units.Hot.KnowledgeVersion) return false;
                // Nonlethal hits advance VitalVersion without losing an eye.
                // Only this tick's sealed combat gather can prove geometry,
                // authority and optics independently of that counter. Death,
                // revival, construction thresholds and scout deployment all
                // advance KnowledgeVersion. Check network and fit below too.
                bool volley=!seat.HasValue && game.Phase==RidgePhase.Engineering && game.candidates==this &&
                    pass==RidgePhase.Combat && revision==sensorRevision && sharedLayout.Bound &&
                    FiringInputs.SameOrigins(game);
                if(!volley && !pursuit)
                {
                    if(!originStamp.SameSensorRows(game,game.units.Hot.PositionVersion)) return false;
                    // Unknown edits outside the production observation window
                    // still require the ordinary, stricter optics stamp.
                    if(game.Phase is not (RidgePhase.Observation or RidgePhase.Work or RidgePhase.FinalObservation) &&
                        !originStamp.Matches(game)) return false;
                }
                for(int i=0;i<game.SeatCount;i++)
                    if((!seat.HasValue || game.CanSeeThrough(seat.Value,i)) &&
                        preparedFittings![i]!=(game.study[i].Fit,game.NetworkOn(i))) return false;
                return true;
            }

            private void RememberSensors(Duel game)
            {
                int seats=game.SeatCount;
                if(preparedFittings==null || preparedFittings.Length!=seats)
                    preparedFittings=new (int,bool)[seats];
                for(int i=0;i<seats;i++)
                    if(!audience.HasValue || game.CanSeeThrough(audience.Value,i))
                        preparedFittings[i]=(game.study[i].Fit,game.NetworkOn(i));
                preparedKnowledge=game.units.Hot.KnowledgeVersion;
                preparedRoster=game.Participants;
                preparedRevision=sensorRevision;
            }

            // The knowledge writer owns these rows for a single committed
            // cut. Group a touched cell once by sensor owner. Its live bounds
            // reject distant clusters before opening any individual ray.
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            internal (long Touched,long Scanned,long Candidates,long Pruned) Regions;
            internal long PointClearBytes,PointFullClearBytes,PointVisitBytes,PointSelectedBytes;
            internal long FootprintProbes,FootprintArea,Contained,DeferredEyes,JoinedFootprints;
            internal long PriorPoints,PriorOwners,TileReads;
#if CROSSING_CHECKS
            internal long TileOmitted;
            internal long DirectMarks;
#endif
            internal int PointDenseClears,PointSparseClears;
#endif
            private struct EyeGroup
            {
                internal int Left,Top,Right,Bottom,Limit,Head;
                private int peak,longest;

                // One-based links leave zero for an empty group. A knowledge
                // origin has one centre cell and belongs to one owner and
                // exposure class. Prepending preserves reverse scatter order.
                internal int Prepend(int rank,int x,int y,int radius,int grade,int limit)
                {
                    int prior=Head;
                    if(prior==0)
                    {
                        Left=Right=x; Top=Bottom=y; Limit=limit;
                        peak=grade; longest=radius;
                    }
                    else
                    {
                        // A shorter eye can lie outside the box. Moving its
                        // nearest corner by half the radius gap on each axis
                        // costs at most that gap, even on a diagonal. The
                        // nonnegative height bonus cannot decrease as radius
                        // and peak increase. Apply the same bound to the old
                        // box when this eye becomes the longest.
                        int oldInset=Math.Max(0,radius-longest)/2;
                        int inset=Math.Max(0,longest-radius)/2;
                        Left=Math.Min(Left+oldInset,x+inset);
                        Right=Math.Max(Right-oldInset,x-inset);
                        Top=Math.Min(Top+oldInset,y+inset);
                        Bottom=Math.Max(Bottom-oldInset,y-inset);
                        Limit=Math.Max(Limit,limit);
                        peak=Math.Max(peak,grade); longest=Math.Max(longest,radius);
                    }
                    Head=rank+1;
                    return prior;
                }

                internal bool CoversCell(int cx,int cy,int x,int y,int pitch,int width,int height)
                {
                    if(Head==0) return false;
                    long dx=Math.Max(cx==0 ? 0L : (long)x-Right,
                        cx+1==width ? 0L : Left-(x+pitch-1L));
                    long dy=Math.Max(cy==0 ? 0L : (long)y-Bottom,
                        cy+1==height ? 0L : Top-(y+pitch-1L));
                    dx=Math.Max(0L,dx); dy=Math.Max(0L,dy);
                    return dx*dx+dy*dy<=(long)Limit*Limit;
                }

                // The longest optics and highest ground can belong to
                // different eyes. Their combination is an upper bound for
                // this exact target. It can reject, never grant sight.
                internal long ReachSquared(Duel game,int x,int y,ref int grade)
                {
                    long closest=RidgeSpan(x,y,Math.Clamp(x,Left,Right),Math.Clamp(y,Top,Bottom));
                    long outer=(long)Limit*Limit;
                    if(closest>outer) return -1;
                    if(Limit==longest) return outer;
                    if(grade==int.MinValue) grade=game.CurrentPassages.SupportGrade(x,y);
                    int reach=RidgeTactics.GradedSight(game.Config,peak,grade,longest);
                    long bound=(long)reach*reach;
                    return closest<=bound ? bound : -1;
                }
            }

            // No visibility result survives a refresh. The masks address
            // occupied cells and roster rows, including an uneven last word.
            private struct CellEyes
            {
                internal EyeGroup Changed,Still;
            }

            // Occupants belong to this observer cell. Moving and Still
            // are the audiences of nonempty tiles at this target cell.
            private struct CellAudience
            {
                internal int Occupants,Moving,Still;
            }

            partial void CheckPriorAudience(Duel game,int i,int previous);

            private struct PointWork
            {
                internal int PaintOwners;
                internal uint ChangedSeats;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                internal int PaintCount,PriorPoints,PriorOwners,TileReads,OpenedWords;
#if CROSSING_CHECKS
                internal uint IntendedSeats;
                internal int TileOmitted;
#endif
                internal QueryWork Queries;
                internal long Pruned,Scanned,Candidates;
#endif
            }

            private sealed class PointWorkspace
            {
                internal readonly PhaseColumn<SightTiles> Tiles=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<RidgeCandidateKernel.SightWindow> Windows=new(ColumnUse.Knowledge);
                internal readonly PhaseList<WindowGroup> Batches=new(ColumnUse.Knowledge);
                internal Action<int>? Prepare;
                internal static readonly Action Discard=()=>{};
                internal readonly PhaseColumn<uint> Grouped=new(ColumnUse.Knowledge,bits:true);
                internal readonly PhaseColumn<uint> Updates=new(ColumnUse.Knowledge,bits:true);
                internal readonly PhaseColumn<CellAudience> CellOwners=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<CellEyes> Groups=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<int> NextObserver=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<int> Grants=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<uint> Points=new(ColumnUse.Knowledge,bits:true);
                internal Action<int>? Resolve;
                internal Action? Reset;
                internal readonly PhaseColumn<PointWork> Work=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<uint> Paint=new(ColumnUse.Knowledge,bits:true);
                internal int PaintOwners;
                internal bool Collect,SameGrants;
                // A nonnegative mask indexes only initialized witness slots.
                // Never a grant or a retained contact. BuildKnowledge resets all rays.
                internal int Rows,SelectedWords;
                // Validity is word-owned by the same job as the targets.
                // A reset need not write an int sentinel for every actor.
                internal readonly PhaseColumn<uint> Valid=new(ColumnUse.Knowledge,bits:true);
                internal readonly PhaseColumn<ulong> CheckedAt=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<int> Detected=new(ColumnUse.Knowledge);
                internal readonly PhaseColumn<int> Witnesses=new(ColumnUse.Knowledge);
            }
            // Bind native columns after the final resize. The point pass
            // never yields or grows the grid while this borrow is live.
            private readonly ref struct PointCut
            {
                internal readonly Span<uint> Ready,Covered;
                internal readonly Span<SightTiles> Tiles;
                internal readonly ReadOnlySpan<RidgeCandidateKernel.SightWindow> Windows;
                internal readonly Span<CellEyes> Groups;
                internal readonly Span<int> NextObserver,Witnesses;
                internal readonly Span<CellAudience> Owners;
                internal readonly ReadOnlySpan<int> X,Y,SensorKeys;
                internal readonly ReadOnlySpan<OriginTraits> Traits;
                internal readonly Span<SightLine> Rays;

                internal PointCut(CandidateGrid grid,PointWorkspace pass,Span<SightLine> rays=default)
                {
                    int words=CandidateWords(grid.width*grid.height);
                    Ready=pass.Grouped.Span.Slice(0,words);
                    Covered=pass.Grouped.Span.Slice(words,words);
                    Tiles=pass.Tiles.Span;
                    Windows=pass.Windows.Span;
                    Groups=pass.Groups.Span;
                    NextObserver=pass.NextObserver.Span.Slice(0,grid.positionCount);
                    Owners=pass.CellOwners.Span;
                    Witnesses=pass.Witnesses.Span;
                    X=grid.X; Y=grid.Y; SensorKeys=grid.sensorKeys.Span;
                    Traits=grid.originTraits.Span;
                    Rays=rays;
                }
            }
            private PointWorkspace? points;
            internal Span<uint> PointRows(int seat) => points!.Updates.Span.Slice(seat*Words,Words);
            // Enrollment may replace discardable scratch without a copy.
            internal void DropPointHints()
            {
                if(points!=null) points.Rows=0;
                knowledgeVisit=0;
            }
            internal bool ResolvedPoint(int i) => points!.Detected[i]>=0;

            internal void PlanPoints(Duel game,KnowledgeIndex index,ReadOnlySpan<EyeState> inputs,
                ReadOnlySpan<SightChange> changes,int rim)
            {
                int cells=checked(width*height),count=positionCount,seats=game.SeatCount;
                var pass=points??=new PointWorkspace();
                pass.Grouped.Reserve(game,checked(2*CandidateWords(cells))).Clear();
                if(sight<=(long)SightTiles.Radius*Pitch) pass.Tiles.Reserve(game,checked(cells*seats));
                var changesBySeat=pass.Updates.Reserve(game,checked(Words*seats));
                pass.CellOwners.Reserve(game,cells);
                pass.Groups.Reserve(game,checked(cells*seats));
                pass.NextObserver.Reserve(game,count);
                var eligible=pass.Points.Reserve(game,CandidateWords(count));
                pass.Valid.Reserve(game,eligible.Length);
                pass.Detected.Reserve(game,count);
                pass.CheckedAt.Reserve(game,count);
                pass.Witnesses.Reserve(game,checked(count*seats));
                bool sameRows=pass.Rows==count;
                if(!sameRows)
                {
                    ResetWitnesses(pass);
                    pass.Rows=count;
                }

                // Reverse the actual grants once, including self only for
                // active seats. A teammate need not grant reciprocal sight.
                Span<int> current=stackalloc int[RidgeCapacity.Participants];
                current=current.Slice(0,seats);
                current.Clear();
                for(int seat=0;seat<seats;seat++)
                {
                    uint grants=(uint)game.ObservationMask(seat);
                    while(grants!=0) current[RidgeBits.TakeBit(ref grants)]|=1<<seat;
                }
                var viewers=pass.Grants.Reserve(game,seats);
                pass.SameGrants=sameRows && current.SequenceEqual(viewers);
                current.CopyTo(viewers);

                // The union is indexed by changed origins and targets. Emit
                // transitions in roster order. Continuing point contacts have
                // no site memory or new cue. Moved sources still survey land.
                // Roster masks cannot certify the absence of a non-roster
                // observer. Only candidates within actual service or shop
                // range need a full per-seat detector with grants and LOS.
                Span<(int X,int Y,int Radius)> fixedEyes=stackalloc (int,int,int)[2*seats];
                int fixedCount=0;
                for(int owner=0;owner<seats;owner++)
                {
                    if(game.ServiceSensor(owner,false) is {} relay) fixedEyes[fixedCount++]=relay;
                    if(game.ShopSensor(owner,false) is {} shop) fixedEyes[fixedCount++]=shop;
                }
                var selection=KnowledgeRows(game,null,changes,rim);
                PlanWindows(game,pass,selection);
                var cut=new PointCut(this,pass);
                var batches=pass.Batches.Rows;
                // The writer owns concealment and lazily populated spatial
                // tables. Freeze the union once, only for selected point cells.
                pass.SelectedWords=0;
                foreach(var range in batches)
                {
                    uint words=range.Words;
                    while(words!=0)
                    {
                        int word=(range.Start>>5)+RidgeBits.TakeBit(ref words);
                        uint bits=selection[summary+word],mask=0;
                        while(bits!=0)
                        {
                            int i=(word<<5)+RidgeBits.TakeBit(ref bits);
                            index.Work.Visits++;
                            ref readonly var eye=ref inputs[i];
                            if(!eye.Alive || !RidgeBody.IsPoint(eye.Kind) ||
                                game.ForestSubject(game.units[i])) continue;
                            bool fixedRange=false;
                            for(int j=0;j<fixedCount;j++)
                            {
                                var station=fixedEyes[j];
                                if(!RidgeActions.FarNear(eye.X,eye.Y,station.X,station.Y,station.Radius)) continue;
                                fixedRange=true;
                                break;
                            }
                            if(fixedRange) continue;
                            index.Work.Tests++;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                            index.Cost.Points++;
#endif
                            mask|=1u<<(i&31);
                            ref readonly var window=ref cut.Windows[i];
                            CoverCell(game,cut,window.C,window.R,viewers,inputs,index.Generation);
                        }
                        eligible[word]=mask;
                        pass.SelectedWords++;
                    }
                }
                pass.Work.Reserve(game,batches.Length);
                pass.Collect=!game.CandidateKernel.Serial;
                pass.PaintOwners=0;
                if(pass.Collect) pass.Paint.Reserve(game,eligible.Length);
                ClearPointRows(pass);
                if(batches.Length==1) ResolvePoints(0);
                else if(batches.Length>1)
                    RidgePreparation.Run(batches.Length,pass.Resolve??=ResolvePoints,pass.Reset??=DiscardPoints,PreparationSite.Targets);

                // Each job owns whole target words. Different jobs can
                // contribute to the same summary or root, so publish those
                // two levels in ascending block order after the join.
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                PointSelectedBytes+=(long)pass.SelectedWords*seats*sizeof(uint);
#endif
                for(int block=0;block<batches.Length;block++)
                {
                    var range=batches[block];
                    int first=range.Start>>5,group=first>>5;
                    ref readonly var cost=ref pass.Work[block];
                    // Header words were cleared for every seat. Open only
                    // seats that wrote a payload bit in this completed block.
                    uint pending=cost.ChangedSeats;
                    while(pending!=0)
                    {
                        int start=RidgeBits.TakeBit(ref pending)*Words;
                        uint mask=range.Words,live=0;
                        while(mask!=0)
                        {
                            int i=RidgeBits.TakeBit(ref mask);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                            PointVisitBytes+=sizeof(uint);
#endif
                            if(changesBySeat[start+summary+first+i]!=0) live|=1u<<i;
                        }
                        if(live==0) continue;
                        changesBySeat[start+roots+group]|=live<<(first&31);
                        if(roots!=0) changesBySeat[start+(group>>5)]|=1u<<(group&31);
                    }
                    pass.PaintOwners|=cost.PaintOwners;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    // Like PointVisitBytes, count payload on the joined pass.
                    PointClearBytes+=(long)cost.OpenedWords*sizeof(uint);
                    DeferredEyes+=cost.PaintCount;
                    PriorPoints+=cost.PriorPoints;
                    PriorOwners+=cost.PriorOwners;
                    TileReads+=cost.TileReads;
#if CROSSING_CHECKS
                    TileOmitted+=cost.TileOmitted;
#endif
                    Regions.Scanned+=cost.Scanned;
                    Regions.Pruned+=cost.Pruned;
                    Regions.Candidates+=cost.Candidates;
                    if(game.RefreshCost is SurveyCost meter) meter.Queries.Add(cost.Queries);
#endif
                }
#if CROSSING_SPATIAL_SHADOW
                using var comparison=SightReference.Begin();
                var rows=new CandidateRows(selection,count);
                var physical=pass.Detected.Span;
                for(int i=rows.Next();i>=0;i=rows.Next())
                {
                    if(physical[i]<0) continue;
                    var actor=game.units[i];
                    int visible=viewers[actor.Seat];
                    uint sources=(uint)physical[i];
                    while(sources!=0) visible|=viewers[RidgeBits.TakeBit(ref sources)];
                    for(int seat=0;seat<seats;seat++)
                        if(((visible&(1<<seat))!=0)!=game.RidgeVisible(seat,actor))
                            throw new InvalidOperationException($"Shared sight mismatch for {actor.Id}, seat {seat}.");
                }
#endif
            }

            private void ResetWitnesses(PointWorkspace pass)
            {
                var valid=pass.Valid.Span.Slice(0,CandidateWords(positionCount));
                valid.Clear();
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                PointClearBytes+=valid.Length*sizeof(uint);
                PointFullClearBytes+=positionCount*sizeof(int);
#endif
            }

            // A reader can only reach payload through this cut's header.
            // Partial work and old seat strides are unreachable until the join.
            private void ClearPointRows(PointWorkspace pass)
            {
                int seats=owner.SeatCount;
                var output=pass.Updates.Span.Slice(0,checked(Words*seats));
                for(int offset=0;offset<output.Length;offset+=Words)
                    output.Slice(offset,summary).Clear();
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                PointClearBytes+=(long)summary*seats*sizeof(uint);
                PointFullClearBytes+=output.Length*sizeof(uint);
                if(pass.SelectedWords==Words-summary) PointDenseClears++;
                else PointSparseClears++;
#endif
            }

            // Each worker owns disjoint words. On a seat's first transition
            // initialize exactly the selection its header writer will inspect.
            // A retry starts from a fresh local mask even after a partial OR.
            private void OpenPointSeat(Span<uint> output,int seat,in WindowGroup range,ref PointWork work)
            {
                int start=seat*Words+summary+(range.Start>>5);
                uint words=range.Words;
                while(words!=0)
                {
                    output[start+RidgeBits.TakeBit(ref words)]=0;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    work.OpenedWords++;
#endif
                }
                work.ChangedSeats|=1u<<seat;
            }

            // Failed work may have partially changed witnesses. Retire every
            // hint before the ordered retry. No knowledge page has been touched.
            partial void AfterPointBlock(int block);
            private void DiscardPoints()
            {
                var pass=points!;
                ResetWitnesses(pass);
                ClearPointRows(pass);
            }

            private void ResolvePoints(int block)
            {
                var pass=points!;
                var game=owner;
                var index=game.dependencies.Knowledge!;
                var inputs=index.Origins;
                int seats=game.SeatCount;
                var viewers=pass.Grants.Span.Slice(0,seats);
                var range=pass.Batches.Rows[block];
                // Divide the existing bounded ray scratch by logical target
                // block. Worker count and completion order cannot change hits.
                int length=Math.Min(WindowGroup.Size,positionCount-range.Start);
                var cut=new PointCut(this,pass,hints.Span.Slice(range.Start,length));
                var physical=pass.Detected.Span;
                var valid=pass.Valid.Span;
                var checkedAt=pass.CheckedAt.Span;
                var changesBySeat=pass.Updates.Span;
                var eligible=pass.Points.Span;
                var selection=selected.Span;
                var profiles=new SightProfiles(game.Config);
                Span<ulong> members=stackalloc ulong[seats];
                int page=-1;
                PointWork work=default;
                uint words=range.Words;
                while(words!=0)
                {
                    int word=(range.Start>>5)+RidgeBits.TakeBit(ref words);
                    uint bits=selection[summary+word],mask=eligible[word];
                    uint known=valid[word],paint=0;
                    while(bits!=0)
                    {
                        int i=(word<<5)+RidgeBits.TakeBit(ref bits);
                        uint bit=1u<<(i&31);
                        uint affected;
                        if((mask&bit)==0)
                        {
                            // Bodies, concealment and retirement retain their
                            // complete per-seat detector in the ordered pass.
                            physical[i]=-1;
                            affected=(1u<<seats)-1;
                        }
                        else
                        {
                            ref readonly var eye=ref inputs[i];
                            int direct=viewers[eye.Seat];
                            int prior=(known&bit)==0 ? 0 : Math.Max(0,physical[i]);
                            int previous;
                            // Only reconstruct the PREVIOUS membership from the
                            // immediately preceding committed point and the same
                            // grant map. Current sight is always resolved below.
                            // Any skipped cut, remap, retry or non-point uses
                            // the canonical private page masks.
                            if(pass.SameGrants && (known&bit)!=0 && physical[i]>=0 &&
                                checkedAt[i]==index.Generation-1)
                            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                                work.PriorPoints++;
#endif
                                previous=direct;
                                uint owners=(uint)prior;
                                while(owners!=0)
                                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                                    work.PriorOwners++;
#endif
                                    previous|=viewers[RidgeBits.TakeBit(ref owners)];
                                }
                                CheckPriorAudience(game,i,previous);
                            }
                            else
                            {
                                if(i/PublicationWidth!=page)
                                {
                                    page=i/PublicationWidth;
                                    for(int seat=0;seat<seats;seat++) members[seat]=game.KnownMembers(seat,page);
                                }
                                previous=0;
                                ulong mark=1UL<<(i%PublicationWidth);
                                for(int seat=0;seat<seats;seat++) if((members[seat]&mark)!=0) previous|=1<<seat;
                            }
                            // A stationary hidden point cannot be disclosed by an
                            // unchanged origin. Changed permissions, terrain or
                            // rules already force the affected viewer to rebuild.
                            int revisit=eye.Exposure==index.Generation || eye.SensorKey<0 || eye.Kind==Hull.Scout
                                ? game.ActiveMask : previous;
                            int visible=PointViewers(game,cut,i,eye.X,eye.Y,direct,viewers,prior,
                                inputs,revisit,prior==0 ? 0 : checkedAt[i],out physical[i],ref work,ref profiles);
                            checkedAt[i]=index.Generation;
                            affected=(uint)((previous^visible)|(eye.Exposure==index.Generation ? direct : 0));
                            // Only the owner's continuing point can bypass the
                            // ordered disclosure writer. It has no cue or site
                            // transition. Other grants and newly visible rows
                            // still take their ordinary ordered path.
                            int own=1<<eye.Seat;
                            if(pass.Collect && eye.Exposure==index.Generation && eye.SensorKey>=0 &&
                                (previous&direct&own)!=0 && !game.sightings![eye.Seat]!.Survey.Remembers(eye.Id))
                            {
                                paint|=bit;
                                work.PaintOwners|=own;
                                affected&=~(uint)own;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                                work.PaintCount++;
#endif
                            }
                        }
#if CROSSING_CHECKS
                        work.IntendedSeats|=affected;
#endif
                        while(affected!=0)
                        {
                            int viewer=RidgeBits.TakeBit(ref affected);
                            if((work.ChangedSeats&(1u<<viewer))==0)
                                OpenPointSeat(changesBySeat,viewer,range,ref work);
                            changesBySeat[viewer*Words+summary+word]|=bit;
                        }
                    }
                    if((mask&~known)!=0) valid[word]=known|mask;
                    // Every selected word is assigned, including on retry.
                    // Unselected words are unreachable from this batch list.
                    if(pass.Collect) pass.Paint[word]=paint;
                }
                pass.Work[block]=work;
                AfterPointBlock(block);
            }

            internal bool HasPaint(int seat) => (points!.PaintOwners&(1<<seat))!=0;

            // Restore the same increasing rank order as the former single
            // collection. A worker sees only its own continuing sources and
            // the ordered writer's other authorized rows.
            internal void PaintSurvey(SurveyMemory survey,RidgeConfig rules,int seat,
                ReadOnlySpan<EyeState> inputs,ReadOnlySpan<int> ranks)
            {
                var profiles=new SightProfiles(rules);
                int cursor=0;
                if(HasPaint(seat))
                {
                    var own=Exclusions(seat,OwnerRows.Own);
                    var pass=points!;
                    var paint=pass.Paint.Span;
                    var ranges=pass.Batches.Rows;
                    var work=pass.Work.Span;
                    for(int block=0;block<ranges.Length;block++)
                    {
                        // No deferred observer of this seat in this block.
                        // Moved ranks from the ordered path still merge below.
                        if((work[block].PaintOwners&(1<<seat))==0) continue;
                        ref readonly var range=ref ranges[block];
                        uint words=range.Words;
                        while(words!=0)
                        {
                            int word=(range.Start>>5)+RidgeBits.TakeBit(ref words);
                            uint bits=paint[word]&own[word];
                            while(bits!=0)
                            {
                                int rank=(word<<5)+RidgeBits.TakeBit(ref bits);
                                while(cursor<ranks.Length && ranks[cursor]<rank)
                                    survey.Observer(ref profiles,seat,inputs[ranks[cursor++]]);
                                survey.Observer(ref profiles,seat,inputs[rank]);
                            }
                        }
                    }
                }
                while(cursor<ranks.Length) survey.Observer(ref profiles,seat,inputs[ranks[cursor++]]);
            }

            private int GroupEyes(Duel game,int cell,in PointCut cut,ReadOnlySpan<EyeState> inputs,ulong generation)
            {
                int owners=0,link=heads[cell];
                if(link==0) return 0;
                var profiles=new SightProfiles(game.Config);
                var entries=links.Span;
                var bins=cut.Groups;
                var next=cut.NextObserver;
                var traits=cut.Traits;
                var keys=cut.SensorKeys;
                var xs=cut.X; var ys=cut.Y;
                while(link!=0)
                foreach(ref readonly var entry in Range(entries,ref link))
                {
                    uint bits=entry.Bits;
                    while(bits!=0)
                    {
                        int slot=(entry.Word<<5)+RidgeBits.TakeBit(ref bits);
                        if(keys[slot]<0) continue;
                        int owner=traits[slot].Seat,mark=1<<owner;
                        ref var pair=ref bins[cell*game.SeatCount+owner];
                        if((owners&mark)==0) { pair=default; owners|=mark; }
                        ref var group=ref (inputs[slot].Exposure==generation ? ref pair.Changed : ref pair.Still);
                        var sensor=profiles.At(keys[slot]);
                        int grade=game.CurrentPassages.SupportGrade(xs[slot],ys[slot]);
                        next[slot]=group.Prepend(slot,xs[slot],ys[slot],sensor.Radius,grade,sensor.Range.Limit);
                    }
                }
                return owners;
            }

            // Occupants can coincide. Match the ray by its two endpoints
            // across seats and targets, leaving the separate slot hint alone.
            // A collision in this multiplicative hash costs an exact test.
            private static ref SightLine Ray(Span<SightLine> hints,in SensorOrigin eye,int x,int y)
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
            private readonly struct WindowGroup
            {
                internal readonly int Start;
                internal readonly uint Words;
                // A power-of-two subdivision of a 32-word summary.
                // Limit the non-stealable tail of expensive terrain rays.
                internal const int WordCount=8;
                internal const int Size=WordCount*32;
                internal WindowGroup(int start,uint words) { Start=start; Words=words; }
            }

            // Borrow the existing occupancy summary. A block contains at
            // most 32 words. Empty words never cross the native boundary.
            private void PlanWindows(Duel game,PointWorkspace pass,ReadOnlySpan<uint> selection)
            {
                pass.Windows.Reserve(game,positionCount);
                pass.Batches.Begin(game,checked((summary-roots)*(32/WindowGroup.WordCount)));
                for(int g=0;g<summary-roots;g++)
                {
                    if(roots!=0 && (selection[g>>5]&(1u<<(g&31)))==0) continue;
                    uint mask=selection[roots+g];
                    for(int start=g<<10;mask!=0;start+=WindowGroup.Size)
                    {
                        uint block=mask&(uint.MaxValue>>(32-WindowGroup.WordCount));
                        if(block!=0) pass.Batches.Add(new WindowGroup(start,block));
                        mask=(uint)((ulong)mask>>WindowGroup.WordCount);
                    }
                }
                // No commit until all ranges return. Every retry overwrites
                // all selected windows. No other rows may be read this cut.
                if(pass.Batches.Count==1) PrepareWindows(0);
                else if(pass.Batches.Count>1)
                    RidgePreparation.Run(pass.Batches.Count,pass.Prepare??=PrepareWindows,PointWorkspace.Discard,PreparationSite.Windows);
            }

            private void PrepareWindows(int block)
            {
                var pass=points!;
                var range=pass.Batches.Rows[block];
                var xs=X; var ys=Y;
                var windows=pass.Windows.Span;
                uint remaining=range.Words;
                while(remaining!=0)
                {
                    int first=RidgeBits.TakeBit(ref remaining),last=first+1;
                    while(last<WindowGroup.WordCount && (remaining&(1u<<last))!=0)
                    {
                        remaining&=remaining-1;
                        last++;
                    }
                    int start=range.Start+(first<<5);
                    int length=Math.Min((last-first)<<5,positionCount-start);
                    kernel.SightWindows(xs.Slice(start,length),ys.Slice(start,length),left,top,
                        Pitch,width,height,sight,windows.Slice(start,length));
                }
            }

            // One bit denotes a cell relative to this target cell. The
            // centre is checked first, then the same row-major order as
            // the exact query. A longer-range rule uses the full rectangle.
            private struct SightTiles
            {
                internal const int Side=sizeof(ulong);
                internal const int Radius=(Side-1)/2;
                internal const int Centre=Radius*Side+Radius;
                internal ulong Moving,Still;
            }

            private void CoverCell(Duel game,in PointCut cut,int cx,int cy,
                ReadOnlySpan<int> viewers,ReadOnlySpan<EyeState> inputs,ulong generation)
            {
                int position=cy*width+cx;
                ref uint visited=ref cut.Covered[position>>5];
                uint flag=1u<<(position&31);
                if((visited&flag)!=0) return;
                int seats=game.SeatCount;
                bool tiled=sight<=(long)SightTiles.Radius*Pitch;
                var tiles=tiled ? cut.Tiles.Slice(position*seats,seats) : default;
                tiles.Clear();
                ref var audience=ref cut.Owners[position];
                audience.Moving=audience.Still=0;
                int x=left+cx*Pitch,y=top+cy*Pitch;
                int a=Column(x-sight),b=Column(x+Pitch-1+sight);
                int first=Row(y-sight),last=Row(y+Pitch-1+sight);
                for(int r=first;r<=last;r++)
                for(int c=a;c<=b;c++)
                {
                    int cell=r*width+c;
                    uint owners=Observers(game,cell,cut,inputs,generation);
                    if(!tiled) continue;
                    ulong bit=1UL<<(SightTiles.Centre+(r-cy)*SightTiles.Side+c-cx);
                    while(owners!=0)
                    {
                        int source=RidgeBits.TakeBit(ref owners);
                        ref readonly var pair=ref cut.Groups[cell*seats+source];
                        // Clamping sends outlying positions to edge cells.
                        // Include their entire open side in the bound.
                        bool moving=pair.Changed.CoversCell(cx,cy,x,y,Pitch,width,height);
                        bool still=pair.Still.CoversCell(cx,cy,x,y,Pitch,width,height);
                        if(!moving && !still) continue;
                        if(moving) audience.Moving|=viewers[source];
                        if(still) audience.Still|=viewers[source];
                        uint recipients=(uint)viewers[source];
                        while(recipients!=0)
                        {
                            ref var tile=ref tiles[RidgeBits.TakeBit(ref recipients)];
                            if(moving) tile.Moving|=bit;
                            if(still) tile.Still|=bit;
                        }
                    }
                }
                visited|=flag;
            }

            private uint Observers(Duel game,int cell,in PointCut cut,ReadOnlySpan<EyeState> inputs,ulong generation)
            {
                ref uint word=ref cut.Ready[cell>>5];
                uint bit=1u<<(cell&31);
                if((word&bit)==0)
                {
                    cut.Owners[cell].Occupants=GroupEyes(game,cell,cut,inputs,generation);
                    word|=bit;
                }
                return (uint)cut.Owners[cell].Occupants;
            }

            private struct CellScan
            {
                private readonly int x,y,a,b,first,last;
                private int row,col;
                private uint low,high;
                private bool centre;
                internal readonly bool Tiled;

                internal CellScan(int cx,int cy,int a,int b,int first,int last,bool tiled,ulong support)
                {
                    x=cx; y=cy;
                    this.a=a; this.b=b; this.first=first; this.last=last;
                    col=a; row=first;
                    Tiled=tiled;
                    const ulong middle=1UL<<SightTiles.Centre;
                    centre=!tiled || (support&middle)!=0;
                    low=(uint)(support&~middle); high=(uint)((support&~middle)>>32);
                }

                internal int Next(int width)
                {
                    if(centre) { centre=false; return y*width+x; }
                    if(!Tiled)
                    {
                        while(row<=last)
                        {
                            int c=col++,r=row;
                            if(col>b) { col=a; row++; }
                            if(c!=x || r!=y) return r*width+c;
                        }
                        return -1;
                    }
                    while((low|high)!=0)
                    {
                        int k=low!=0 ? RidgeBits.TakeBit(ref low) : 32+RidgeBits.TakeBit(ref high);
                        int c=x+k%SightTiles.Side-SightTiles.Radius;
                        int r=y+k/SightTiles.Side-SightTiles.Radius;
                        if(c>=a && c<=b && r>=first && r<=last) return r*width+c;
                    }
                    return -1;
                }
            }


            private int PointViewers(Duel game,in PointCut cut,int index,int x,int y,int direct,ReadOnlySpan<int> viewers,
                int prior,ReadOnlySpan<EyeState> inputs,int revisit,ulong checkedAt,out int found,ref PointWork work,
                ref SightProfiles profiles)
            {
                found=0;
                int remaining=game.ActiveMask&~direct;
                ref readonly var window=ref cut.Windows[index];
                int first=window.First,last=window.Last,a=window.A,b=window.B;
                int cx=window.C,cy=window.R;
                var bins=cut.Groups;
                var next=cut.NextObserver;
                var witnessesForTarget=cut.Witnesses.Slice(index*game.SeatCount,game.SeatCount);
                var masks=cut.Owners;
                var xs=cut.X; var ys=cut.Y;
                var keys=cut.SensorKeys;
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
                    work.Queries.HintRows++;
#endif
                    if((uint)i>=(uint)positionCount || keys[i]<0 || cut.Traits[i].Seat!=seat) continue;
                    // Only the ray is reusable. The same roster, optics
                    // and map must still apply, and neither endpoint may
                    // have moved or changed range since that exact test.
                    var eye=new SensorOrigin(xs[i],ys[i],profiles.At(keys[i]));
                    ref var line=ref Ray(cut.Rays,eye,x,y);
                    if((inputs[i].Exposure>checkedAt || inputs[index].Exposure>checkedAt) &&
                        !line.Covers(eye,x,y))
                    {
                        // A witness from the prior cut can be well beyond
                        // the current search after a move or a range loss.
                        long limit=eye.Sensor.Range.Limit;
                        long distance=RidgeSpan(eye.X,eye.Y,x,y);
                        if(distance>limit*limit) continue;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        work.Queries.HintTests++;
#endif
                        if(!game.GroundSight(eye,x,y,distanceSquared:distance)) continue;
                        line.Remember(eye,x,y);
                    }
                    found|=1<<seat;
                    remaining&=~viewers[seat];
                }
                if(remaining==0) return game.ActiveMask;
                bool tiled=sight<=(long)SightTiles.Radius*Pitch;
                ulong support=0;
                if(tiled)
                {
                    var tiles=cut.Tiles.Slice((cy*width+cx)*game.SeatCount,game.SeatCount);
                    ref readonly var audience=ref masks[cy*width+cx];
                    uint waiting=(uint)(remaining&(audience.Moving|(audience.Still&revisit)));
#if CROSSING_CHECKS
                    for(uint omitted=(uint)remaining&~waiting;omitted!=0;omitted&=omitted-1) work.TileOmitted++;
#endif
                    while(waiting!=0)
                    {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        work.TileReads++;
#endif
                        int v=RidgeBits.TakeBit(ref waiting);
                        ref readonly var tile=ref tiles[v];
                        support|=tile.Moving;
                        if((revisit&(1<<v))!=0) support|=tile.Still;
                    }
                    if(support==0)
                    {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        work.Pruned++;
#endif
                        return game.ActiveMask&~remaining;
                    }
                }
                int grade=int.MinValue;
                var scan=new CellScan(cx,cy,a,b,first,last,tiled,support);
                for(int cell=scan.Next(width);cell>=0 && remaining!=0;cell=scan.Next(width))
                {
                    uint pending=(uint)masks[cell].Occupants;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    work.Scanned++;
#endif
                    while(pending!=0)
                    {
                        int seat=RidgeBits.TakeBit(ref pending);
                        if((viewers[seat]&remaining)==0) continue;
                        ref readonly var pair=ref bins[cell*game.SeatCount+seat];
                        int passes=(viewers[seat]&remaining&revisit)==0 ? 1 : 2;
                        for(int passIndex=0;passIndex<passes && (viewers[seat]&remaining)!=0;passIndex++)
                        {
                            ref readonly var group=ref (passIndex==0 ? ref pair.Changed : ref pair.Still);
                            if(group.Head==0) continue;
                            long bound=group.ReachSquared(game,x,y,ref grade);
                            if(bound<0) continue;
                            for(int link=group.Head;link!=0;link=next[link-1])
                            {
                                int i=link-1;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                                work.Candidates++;
                                work.Queries.Candidates++;
#endif
                                if((prior&(1<<seat))!=0 && witnessesForTarget[seat]==i+1) continue;
                                int ox=xs[i],oy=ys[i];
                                long distance=RidgeSpan(ox,oy,x,y);
                                if(distance>bound) continue;
                                var eye=new SensorOrigin(ox,oy,profiles.At(keys[i]));
                                // A mixed group can reach farther than this
                                // observer even with its full downhill bonus.
                                long limit=eye.Sensor.Range.Limit;
                                if(distance>limit*limit) continue;
                                // GroupEyes admitted only live eyes in this cut.
                                // FillOrigins clears geometry on map/rule changes.
                                ref var line=ref Ray(cut.Rays,eye,x,y);
                                if(!line.Covers(eye,x,y))
                                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                                    work.Queries.Probes++;
#endif
                                    if(!game.GroundSight(eye,x,y,distanceSquared:distance)) continue;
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
            // The first cell of a completed rectangle also certifies its
            // lower-right corner. Never combine the maxima of different
            // rectangles: their common corner can still be a hole.
            private struct Footprint
            {
                internal int Visit,Right,Bottom;
            }
            private readonly PhaseColumn<Footprint> knowledgeCells=new(ColumnUse.Knowledge);
            internal ReadOnlySpan<int> KnowledgeSensors => sensorKeys.Span.Slice(0,positionCount);
            internal void BuildKnowledge(Duel game)
            {
                DropPointHints();
                Reset(game);
                spare=0;
                BeginOwnerMasks(game);
                FillOrigins(game,null,true);
                FinishOwnerMasks(game);
            }

#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            internal long KeptOrigins;
#endif
            // A projection belongs to one ordered scan of this grid. Keep
            // only the nominal half-open cell, even on a clamped edge. An
            // outlying coordinate must still use the grid's own projection.
            internal struct CellProjection
            {
                private long left,right,top,bottom;
                private int column,row;
#if CROSSING_CHECKS
                internal long Reused;
#endif
                internal int Column(CandidateGrid grid,int x)
                {
                    if(x>=left && x<right)
                    {
#if CROSSING_CHECKS
                        Reused++;
#endif
                        return column;
                    }
                    int c=grid.Column(x);
                    left=grid.left+(long)c*grid.Pitch;
                    right=left+grid.Pitch;
                    return column=c;
                }

                internal int Row(CandidateGrid grid,int y)
                {
                    if(y>=top && y<bottom)
                    {
#if CROSSING_CHECKS
                        Reused++;
#endif
                        return row;
                    }
                    int r=grid.Row(y);
                    top=grid.top+(long)r*grid.Pitch;
                    bottom=top+grid.Pitch;
                    return row=r;
                }
            }

            private struct RegionProjection
            {
                internal CellProjection First,Last;
            }
#if CROSSING_CHECKS
            internal long ReusedCentres,ReusedEdges;
#endif

            // Only cell links can grow during dirty repair. Borrow the two
            // live centre columns once, after the first actual change.
            internal readonly ref struct EyePositions
            {
                private readonly Span<int> x,y;
                internal EyePositions(CandidateGrid grid)
                {
                    x=grid.sensorX.Span.Slice(0,grid.positionCount);
                    y=grid.sensorY.Span.Slice(0,grid.positionCount);
                }

                internal void Move(int index,in EyeState before,in EyeState eye)
                {
                    if(before.X!=eye.X) x[index]=eye.X;
                    if(before.Y!=eye.Y) y[index]=eye.Y;
                }
            }

            internal bool ChangeEye(Duel game,int index,Unit u,in EyeState before,in EyeState eye,
                in EyePositions positions,ref CellProjection centre)
            {
                // Both the grid and the ordered eye hold the last committed
                // centre. An unchanged axis keeps its previous cell.
                int priorX=centre.Column(this,before.X),priorY=centre.Row(this,before.Y);
                int x=before.X==eye.X ? priorX : centre.Column(this,eye.X);
                int y=before.Y==eye.Y ? priorY : centre.Row(this,eye.Y);
                int old=priorY*width+priorX,cell=y*width+x;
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
                    if(spare==0) Mark(index,x,y,x,y);
                    else
                    {
                        int reuse=spare;
                        spare=links[reuse-1].Next;
                        links[reuse-1]=new Link { Next=heads[cell],Word=word,Bits=bit };
                        heads[cell]=reuse;
                    }
                }
                // Only dirty, membership-stable cuts reach this writer.
                // A continuing positive key certifies eligibility as well as
                // the previous range. Neither identity nor owner can change.
                if(eye.SensorKey>=0 && before.SensorKey==eye.SensorKey)
                {
                    positions.Move(index,before,eye);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    KeptOrigins++;
#endif
                }
                else
                {
                    IndexOrigin(u,index,false);
                    sensorKeys[index]=eye.SensorKey;
                    if(eye.SensorKey>=0) sight=Math.Max(sight,game.Config.SensorAt(eye.SensorKey).Range.Limit);
                }
                return old!=cell;
            }

            internal int KnowledgeReach => sight;

            internal Span<uint> NearBlockers(in SightBlockers span)
            {
                var rows=Selection();
                Query(rows,span.L-sight,span.T-sight,span.R+sight,span.B+sight);
                return rows;
            }

            private void Affected(Span<uint> rows,Span<Footprint> cells,ref RegionProjection probe,
                in SightEnd eye,int reach) =>
                Affected(rows,cells,ref probe,eye.X-reach,eye.Y-reach,eye.X+reach,eye.Y+reach);

            private void Affected(Span<uint> rows,Span<Footprint> cells,ref RegionProjection probe,
                in SightEnd a,in SightEnd b,int reach)
            {
                // Equal ranges on the same axis have a rectangular union
                // exactly when their projections overlap. Never bridge a gap
                // or fill the missing corners of a diagonal pair.
                if((a.X==b.X || a.Y==b.Y) && Math.Abs((long)b.X-a.X)+Math.Abs((long)b.Y-a.Y)<=2L*reach)
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    JoinedFootprints++;
#endif
                    Affected(rows,cells,ref probe,Math.Min(a.X,b.X)-reach,Math.Min(a.Y,b.Y)-reach,
                        Math.Max(a.X,b.X)+reach,Math.Max(a.Y,b.Y)+reach);
                    return;
                }
                Affected(rows,cells,ref probe,a,reach);
                Affected(rows,cells,ref probe,b,reach);
            }

            private void Affected(Span<uint> rows,Span<Footprint> cells,ref RegionProjection probe,
                int left,int top,int right,int bottom)
            {
                int first=probe.First.Row(this,top),last=probe.Last.Row(this,bottom);
                int a=probe.First.Column(this,left),b=probe.Last.Column(this,right);
                ref var origin=ref cells[first*width+a];
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                FootprintArea+=(long)(last-first+1)*(b-a+1);
                FootprintProbes++;
#endif
                if(origin.Visit==knowledgeVisit && origin.Right>=b && origin.Bottom>=last)
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Contained++;
#endif
                    return;
                }
                for(int r=first;r<=last;r++)
                for(int c=a;c<=b;c++)
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    FootprintProbes++;
#endif
                    ref var cell=ref cells[r*width+c];
                    if(cell.Visit==knowledgeVisit) continue;
                    cell=new Footprint { Visit=knowledgeVisit, Right=b, Bottom=last };
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Regions.Touched++;
#endif
                    ReadCells(rows,heads,width,c,r,c,r);
                }
                origin.Right=b;
                origin.Bottom=last;
            }

            internal void ResetKnowledgeHints()
            {
                hints.Span.Clear();
                DropPointHints();
            }

            internal Span<uint> KnowledgeRows(Duel game,int? seat,ReadOnlySpan<SightChange> changes,int rim,
                SightBlockers walls=default)
            {
                var rows=Selection();
                rows.Slice(0,roots==0 ? summary : roots).Clear();
                int length=checked(width*height);
                bool fresh=knowledgeCells.Length<length;
                var cells=knowledgeCells.Reserve(game,length);
                if(fresh || knowledgeVisit==0 || knowledgeVisit==int.MaxValue)
                {
                    cells.Clear();
                    knowledgeVisit=0;
                }
                knowledgeVisit++;
                RegionProjection probe=default;
                if(walls.Any) Affected(rows,cells,ref probe,walls.L,walls.T,walls.R,walls.B);
                var profiles=new SightProfiles(game.Config);
                bool fog=game.Config.Fog;
                foreach(ref readonly var change in changes)
                {
                    int i=change.Rank;
                    ref readonly var a=ref change.Before;
                    ref readonly var b=ref change.After;
                    bool optics=fog && change.OpticsChanged;
                    bool through=optics && (!seat.HasValue || game.CanSeeThrough(seat.Value,change.Seat));
                    // The updated grid already contains the current rank at
                    // its new centre. Its authorized footprint includes that
                    // cell even when a previous rectangle covered it first.
                    // A target without that footprint still needs its bit.
                    if(i>=0 && (fog || change.AliveChanged) && (!through || b.SensorKey<0))
                    {
                        Include(rows,i>>5,1u<<(i&31));
#if CROSSING_CHECKS
                        DirectMarks++;
#endif
                    }
                    if(!optics) continue;
                    if(through)
                    {
                        if(a.SensorKey>=0 && a.SensorKey==b.SensorKey)
                            Affected(rows,cells,ref probe,a,b,profiles.At(a.SensorKey).Range.Limit+rim);
                        else
                        {
                            if(a.SensorKey>=0) Affected(rows,cells,ref probe,a,profiles.At(a.SensorKey).Range.Limit+rim);
                            if(b.SensorKey>=0) Affected(rows,cells,ref probe,b,profiles.At(b.SensorKey).Range.Limit+rim);
                        }
                    }
                    // A jammer can hide a scout through a second observer.
                    // Bound both legs, then apply the real line and scan.
                    if(!change.WasEmitting && !change.Emitting) continue;
                    int reach=game.Config.JamRadius+Math.Max(game.Config.ScanRadius,game.Config.CloseDetect);
                    if(change.WasEmitting) Affected(rows,cells,ref probe,a,reach);
                    if(change.Emitting) Affected(rows,cells,ref probe,b,reach);
                }
#if CROSSING_CHECKS
                ReusedEdges+=probe.First.Reused+probe.Last.Reused;
#endif
                return rows;
            }
        }

        // One writer, at most one change per surviving or new rank plus
        // one departure per retired rank. Match list growth, but publish
        // only the written portion of a single bounded span.
        private sealed class EyeJournal : IDisposable
        {
            private readonly PhaseColumn<SightChange> store=new(ColumnUse.Knowledge);
            private int reserved;

            internal Span<SightChange> Rows(Duel game,int count,int removed=0)
            {
                int bound=checked(count+removed);
                int capacity=reserved;
                if(bound>capacity)
                {
                    const int block=CandidateGrid.MinRoster;
                    int request=checked((bound+block-1)/block*block);
                    capacity=PhaseList<SightChange>.Reservation(request,reserved);
                }
                var rows=store.Reserve(game,capacity);
                reserved=capacity;
                return rows.Slice(0,bound);
            }

            public void Dispose() => store.Dispose();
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
            internal ReadOnlySpan<EyeState> Origins => origins.Span;
            private readonly EyeJournal journal=new();
            private readonly PhaseList<int> retired=new(ColumnUse.Knowledge);
            private readonly Sightings?[] owners;
            private bool enrolled;
            private int held;
            internal ulong Generation { get; private set; }
            internal (long Visits,long Tests,long Full,long Local) Work;
            internal long OriginRefreshes,BucketInsertions;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            internal long KeptProfiles;
#endif
            internal bool SharedPoints;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            internal DetectionWork Cost;
#endif
#if CROSSING_CHECKS
            internal long SkippedGrants;
            internal bool IndependentPoints;
#endif
            // Snapshots can outlive all actors and their native lease. Keep
            // only this identity token, never a reference to the directory.
            internal readonly object Directory=new();
            private readonly (int Fit,bool Network,int Shop,int X,int Y)[] grants;
            private RidgeMap? ground;
            private ulong membership,features,relays;
            private int active,light,rim;
            private object? observationRules;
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
                journal.Rows(game,held);
                Grid.Enroll(game);
                Grid.DropPointHints();
                foreach(var owner in owners) owner?.Enroll(game);
                enrolled=true;
            }
            internal void Expire() => ground=null;

            // These callbacks belong to the index, as do the seat and origin
            // directories. Borrow only this cut's immutable optics for the join.
            private Action<int>? paintSeat;
            private Action? discardSeats;
            private RidgeConfig? paintRules;

            internal readonly SurveyGrades Grades=new();
            private void PaintSeat(int seat) => owners[seat]!.Paint(paintRules!,origins.Span,Grid,Grades);

            private void DiscardSeats()
            {
                foreach(var owner in owners) owner!.Survey.Discard();
            }

            internal void PaintSeats(Duel game,int busy)
            {
                if(game.Config.HighSight!=0) Grades.Prepare(game.layout);
                paintRules=game.Config;
                try
                {
                    if(busy>1) RidgePreparation.Run(owners.Length,paintSeat??=PaintSeat,discardSeats??=DiscardSeats,PreparationSite.Survey);
                    else for(int i=0;i<owners.Length;i++) PaintSeat(i);
                    for(int seat=0;seat<owners.Length;seat++) owners[seat]!.Survey.Commit(seat,Grades);
                }
                finally { paintRules=null; }
            }

            internal SightBlockers Blockers;

            private bool Full(Duel game)
            {
                int now=RidgeTactics.Light(game.Config,game.Tick);
                bool proposal=game.layout.FreePlacement && !game.AllActiveSeatsReady;
                // SensorStamp still admits every revision. Only changes to
                // live shared optics force all eyes to refresh here. Future
                // quotes leave Config alone and actor changes use dirty rows.
                Blockers=default;
                bool changed=active!=game.ActiveMask || light!=now ||
                    observationRules!=game.Config.ObservationIdentity || opening!=proposal;
                if(ground!=game.CurrentPassages)
                    changed|=ground==null || proposal || !game.Config.Fog ||
                        !SightBlockers.Between(ground,game.CurrentPassages,out Blockers);
                ground=game.CurrentPassages;
                membership=game.units.MembershipVersion;
                active=game.ActiveMask;
                light=now;
                observationRules=game.Config.ObservationIdentity;
                opening=proposal;
                // Relay IDs follow the full 64-bit woodland range.
                // A shift by a raw relay ID would alias a surviving tree.
                ulong alive=0,stations=0;
                for(int i=0;i<RidgeFeature.WoodLimit;i++)
                    if(game.HasFeature(i) && game.FeatureHealth(i)>0) alive|=1UL<<i;
                for(int i=RidgeFeature.WoodLimit;i<RidgeFeature.Limit;i++)
                    if(game.HasFeature(i) && game.FeatureHealth(i)>0) stations|=1UL<<(i-RidgeFeature.WoodLimit);
                changed|=alive!=features || relays!=stations;
                features=alive;
                relays=stations;
                for(int i=0;i<grants.Length;i++)
                {
                    var w=game.works[i];
                    int shop=RidgeActions.ShopVision(game.sides[i],w,game.Config,game.Tick);
                    var p=shop==0 ? default : w.Point(game.layout,i);
                    var current=(game.study[i].Fit,game.NetworkOn(i),shop,p.X,p.Y);
                    changed|=current!=grants[i];
                    grants[i]=current;
                }
                if(changed) Blockers=default;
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
                var keys=Grid.KnowledgeSensors;
                int start=block*CandidateGrid.MinRoster;
                int end=Math.Min(start+CandidateGrid.MinRoster,held);
                int maximum=0;
                for(int i=start;i<end;i++)
                {
                    var actor=game.units[i];
                    rows[i]=new EyeState(actor,x[i],y[i],keys[i]);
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

            // Exposure tracks life, movement and sensor changes. If any
            // surviving target changes without advancing that stamp (e.g.
            // a rotated site), keep its owner's whole grant on the exact
            // path. Removed ranks retire before the surviving cut is read.
            internal int StampedOwners;
            private SightChange Record(int rank,in EyeState before,in EyeState after)
            {
                if(after.Exposure!=Generation) StampedOwners&=~(1<<after.Seat);
                return new SightChange(rank,before,after);
            }

            // ActorColumns appends increasing lifetimes, and compaction
            // keeps survivors in order even when physical rows move. Merge
            // the two ordered prefixes in place, always reading ahead of
            // the destination. The one rebuilt grid supplies live optics.
            private ReadOnlySpan<SightChange> Remap(Duel game,int count)
            {
                ulong last=held==0 ? 0 : origins[held-1].Life;
                int kept=count;
                while(kept>0 && game.units[kept-1].Generation>last) kept--;
                if(kept>held) throw new InvalidOperationException("Invalid surviving observer prefix.");
                int removed=held-kept;
                retired.Begin(game,removed);
                var changes=journal.Rows(game,count,removed);
                int written=0;
                int capacity=origins.Length;
                var rows=origins.Reserve(game,count>capacity ? Math.Max(count,checked(capacity*2)) : capacity,held);
                var x=Grid.X;
                var y=Grid.Y;
                var keys=Grid.KnowledgeSensors;
                int old=0;
                ulong previous=0;
                rim=0;
                for(int i=0;i<=count;i++)
                {
                    var actor=i<count ? game.units[i] : null;
                    while(old<held && (actor==null || rows[old].Life<actor.Generation))
                    {
                        var gone=rows[old];
                        if(gone.Life==0) throw new InvalidOperationException("Empty observer in live prefix.");
                        retired.Add(old++);
                        changes[written++]=new SightChange(-1,gone,default);
                        foreach(var viewer in game.sightings!) viewer!.Retire(gone.Id);
                    }
                    if(actor==null) break;
                    EyeState before=i<kept && old<held ? rows[old++] : default;
                    if(actor.Generation<=previous || (i<kept && (before.Life!=actor.Generation ||
                        before.Id!=actor.Id || before.Seat!=actor.Seat)) || (i>=kept && old!=held))
                        throw new InvalidOperationException("Observer attachment order changed.");
                    previous=actor.Generation;
                    var after=new EyeState(actor,x[i],y[i],keys[i],Generation,before);
                    if(before.Changed(after)) changes[written++]=Record(i,before,after);
                    rows[i]=after;
                    rim=Math.Max(rim,RidgeBody.Bound(actor.Kind,game.Scale));
                }
                if(retired.Count!=removed) throw new InvalidOperationException("Incomplete observer remap.");
                foreach(var viewer in game.sightings!) viewer!.Remap(game,held,retired.Rows);
                Work.Visits+=count+removed+(count-kept)+(kept==0 ? 0 : 1);
                held=count;
                return changes.Slice(0,written);
            }

            // Full has compared light, observation rules, active seats, study
            // and network links. Membership fixes the owner and hull. A live
            // key then needs only the actor's eligibility and deployment.
            private int DirtyKey(Duel game,Unit actor,in EyeState before,int health,int buildTicks,bool deployed)
            {
                if(!ObserverEligible(actor,health,buildTicks)) return -1;
                if(before.SensorKey>=0 && before.Deployed==deployed)
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    KeptProfiles++;
#endif
                    return before.SensorKey;
                }
                return game.InPlay(actor.Seat) ? game.FieldSensor(actor).Key : -1;
            }

            private ReadOnlySpan<SightChange> RefreshDirty(Duel game,ActorColumns hot,Span<EyeState> inputs)
            {
                var words=hot.KnowledgeWords;
                if(!words.MoveNext()) return default;
                Span<SightChange> changes=default;
                CandidateGrid.EyePositions positions=default;
                CandidateGrid.CellProjection centre=default;
                int written=0;
                // These columns and dirty bits use physical rows. Borrow them
                // for this synchronous pass only. One rank lookup locates the
                // ordered eye, change journal and observer grid after a swap.
                int count=hot.Count;
                var dirty=hot.KnowledgeDirty;
                var x=hot.X;
                var y=hot.Y;
                var heading=hot.Heading;
                var faceX=hot.FaceX;
                var faceY=hot.FaceY;
                var health=hot.Health;
                var build=hot.BuildTicks;
                do
                {
                    int k=words.Current;
                    uint bits=dirty[k];
                    while(bits!=0)
                    {
                        int row=(k<<5)+RidgeBits.TakeBit(ref bits);
                        if(row>=count) continue;
                        int i=hot.Rank(row);
                        var actor=hot.At(row);
                        ref var before=ref inputs[i];
                        int hp=health[row];
                        bool deployed=actor.FieldDeployed;
                        int key=DirtyKey(game,actor,before,hp,build[row],deployed);
                        var after=new EyeState(actor,Round(x[row]),Round(y[row]),key,Generation,before,
                            heading[row],faceX[row],faceY[row],hp,deployed);
                        Work.Visits++;
                        if(!before.Changed(after)) continue;
                        if(written==0)
                        {
                            changes=journal.Rows(game,count);
                            positions=new CandidateGrid.EyePositions(Grid);
                        }
                        changes[written++]=Record(i,before,after);
                        if(Grid.ChangeEye(game,i,actor,before,after,positions,ref centre)) BucketInsertions++;
                        before=after;
                        OriginRefreshes++;
                    }
                } while(words.MoveNext());
#if CROSSING_CHECKS
                Grid.ReusedCentres+=centre.Reused;
#endif
                return changes.Slice(0,written);
            }

            internal void Refresh(Duel game)
            {
                using var queryScope=Publication.MeasureQueries();
                bool roster=membership!=game.units.MembershipVersion;
                bool full=Full(game);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                if(full) Cost.Full++;
                else if(roster) Cost.Remap++;
                else Cost.Dirty++;
#endif
                Generation=checked(Generation+1);
                StampedOwners=game.ActiveMask;
                var hot=game.units.Hot;
                int count=game.units.Count;
                ReadOnlySpan<SightChange> active=default;
                // A wall can invalidate an otherwise stationary witness.
                if(roster || Blockers.Any) Grid.ResetKnowledgeHints();
                if(full || roster)
                {
                    Grid.BuildKnowledge(game);
                    // FillOrigins with no audience indexes every roster row,
                    // including dead and unfinished targets with range -1.
                    OriginRefreshes+=count;
                    BucketInsertions+=count;
                    Work.Visits+=count;
                    if(full)
                    {
                        BuildEyes(game,count);
                        Work.Visits+=count;
                    }
                    else active=Remap(game,count);
                }
                var inputs=origins.Span;
                if(!full && !roster) active=RefreshDirty(game,hot,inputs);
                if(Blockers.Any)
                {
                    // A changed line ends within one observer range of the
                    // wall. Include the far side of a body, fixed relays
                    // and the second leg of a concealed scout's jam check.
                    int reach=Grid.KnowledgeReach;
                    if(relays!=0)
                        reach=Math.Max(reach,RidgeTactics.Ambient(game.Config,game.Tick,game.Config.RelaySight));
                    foreach(var grant in grants) reach=Math.Max(reach,grant.Shop);
                    int jam=game.Config.JamRadius+Math.Max(game.Config.ScanRadius,game.Config.CloseDetect);
                    Blockers.Expand(Math.Max(reach+rim,jam));
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Cost.BlockerCuts++;
#endif
                }
                var sensors=game.Config.Fog && Grid.Sensors ? Grid : null;
                using var queryStorage=new RidgeCapacity.Scratch<uint>(sensors?.Words ?? 0);
                var eyes=new MapSight(sensors,queryStorage.Items);
                // A sparse edit keeps the existing per-seat witness path.
                // Fixed observers take the ordinary per-seat path in PlanPoints.
                SharedPoints=!full && !opening && !Blockers.Any && sensors!=null &&
                    active.Length>=CandidateGrid.MinRoster;
#if CROSSING_CHECKS
                SharedPoints&=!IndependentPoints;
#endif
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                Cost.Changes+=active.Length;
                if(SharedPoints) Cost.Shared++;
#endif
                if(SharedPoints) Grid.PlanPoints(game,this,inputs,active,rim);
                Sightings.UpdateSeats(game,eyes,this,inputs,active,rim,full);
                hot.ClearKnowledgeDirty();
            }
        }

        // Query scratch and any hints on it belong exclusively to readers.
        // A diagnostic View must not seed the next command's origin index.
        private CandidateGrid? PublicationSensors(int? seat=null,bool controller=false)
        {
            if(Phase!=RidgePhase.Idle) return PrepareSensors(seat);
            if(!Config.Fog || units.Count<CandidateGrid.MinRoster ||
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
        internal (long Serial,int Since,long After) KnownSighting(int seat,int id) => sightings![seat]!.Mark(id);
        internal RidgeExploration? Exploration(int seat) => sightings![seat]!.Explored;

        // Snapshots are an in-memory acceleration for the same recorded
        // match. They neither enter the canonical state nor grant access
        // to a different viewer. Revalidate membership after a staged edit.
        internal sealed class KnowledgeSnapshot
        {
            private readonly (long Serial,long Through,RidgeExploration? Land,
                Disclosure[] Rows)[] seats;
            internal readonly long Bytes;
            private readonly object directory;
            private readonly RidgeMap.Layers.KnowledgeOrigin terrain;
            internal KnowledgeSnapshot(Duel source)
            {
                terrain=new RidgeMap.Layers.KnowledgeOrigin(source.layout);
                directory=source.dependencies.Knowledge!.Directory;
                seats=new (long,long,RidgeExploration?,Disclosure[])[source.SeatCount];
                Bytes=40+terrain.Bytes;
                for(int i=0;i<seats.Length;i++)
                {
                    var s=source.sightings![i]!;
                    var rows=s.Current.Active.ToArray();
                    seats[i]=(s.Serial,s.Through,s.Explored,rows);
                    Bytes+=64L+MemoryMarshal.AsBytes(rows.AsSpan()).Length+(s.Explored?.Bytes??0);
                }
            }

            internal void Restore(Duel target,HashSet<int>? replaced)
            {
                if(target.SeatCount!=seats.Length) throw new InvalidOperationException("Knowledge roster mismatch.");
                if(!terrain.Matches(target.layout))
                    throw new InvalidOperationException("Knowledge terrain or deposit mismatch.");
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
            internal long Serial,After;
            internal ulong Generation;
            internal int Id,Owner,Since,Observer;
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

        // The in-memory cue includes alignment around the tick. Account for
        // the same managed stride in both live switches and frozen pages.
        private static readonly int SightingMarkBytes=SightingMarkStride();
        private static int SightingMarkStride()
        {
            (long,int,long) mark=default;
            return MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref mark,1)).Length;
        }

        private sealed class Sightings
        {
            private readonly int seat;
            private SensorStamp origins;
            private ulong signals, concealment;
            private int grants;
            private bool opening;
            internal long Serial;
            internal long Through;
            internal long Updates;
            internal CandidateGrid? Readers,Controllers;
            internal Disclosures Current=new();
            private Disclosures next=new();
            internal SurveyMemory Survey=new();
            internal RidgeExploration? Explored => Survey.Frozen;

            // A live switch must still see its old audience if a later
            // tick changes identity. Seal foreign marks in the existing
            // disclosure pass. Allocate a payload only on pages with marks.
            private (long,int,long)[]?[]? cues;
            private bool[]? sharedCues;
            internal long CopiedCueBytes,CopiedCuePages;
            private void AllocateCues(int count)
            {
                cues=new (long,int,long)[count][];
                sharedCues=new bool[count];
            }

            private void RecordCue(int index,(long,int,long) value)
            {
                if(cues==null) return;
                int page=index/PublicationWidth,slot=index%PublicationWidth;
                var rows=cues[page];
                // A retired page has no rank-correct payload until freeze.
                if(rows is { Length:0 }) return;
                if(rows==null ? value.Item1==0 : rows[slot]==value) return;
                if(rows==null || sharedCues![page])
                {
                    var moved=new (long,int,long)[PublicationWidth];
                    if(rows!=null)
                    {
                        rows.CopyTo(moved,0);
                        CopiedCueBytes+=PublicationWidth*SightingMarkBytes;
                    }
                    CopiedCuePages++;
                    rows=cues[page]=moved;
                    sharedCues![page]=false;
                }
                rows[slot]=value;
                CopiedCueBytes+=SightingMarkBytes;
            }

            internal (long,int,long)[]? FreezeCues(Duel game,int page,ref long visits)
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
                if(cues![page] is { Length:0 })
                {
                    // The old payload may still back a prior switch. Rebuild
                    // just this page from finalized foreign disclosures.
                    var rows=new (long,int,long)[PublicationWidth];
                    ulong visible=members[page]&~game.dependencies.Knowledge!.Grid.PublicationOwners(seat,page);
                    while(visible!=0)
                    {
                        int slot=WorldGeneration.Take(ref visible);
                        var actor=game.units[page*PublicationWidth+slot];
                        var seen=Current[actor.Id];
                        if(seen.Generation!=actor.Generation) throw new InvalidOperationException("Retired cue identity.");
                        rows[slot]=(seen.Serial,seen.Since,seen.After);
                        visits++;
                        CopiedCueBytes+=SightingMarkBytes;
                    }
                    cues![page]=rows;
                    CopiedCuePages++;
                }
                sharedCues![page]=true;
                return cues![page];
            }

            internal Sightings(int seat) => this.seat=seat;
            internal bool Visible(int i) => (members[i/PublicationWidth]&(1UL<<(i%PublicationWidth)))!=0;
            internal (long Serial,int Since,long After) Mark(int id)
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
            // A retained disclosure can span many directory generations.
            // Only primed rows have an observer slot in the current one.
            private readonly PhaseColumn<ulong> primed=new(ColumnUse.Knowledge,bits:true);
            private int pageCount;
            private ulong cueMembership,hintMembership;

            internal void Reset(bool retainSurvey=false)
            {
                origins=default;
                Serial=Updates=0;
                Through=pageCount=0;
                cues=null; sharedCues=null;
                layer=null;
                Current.Clear();
                next.Clear();
                if(!retainSurvey) Survey=new SurveyMemory();
            }

            internal void Enroll(Duel game)
            {
                pages.Reserve(game,pageCount,pageCount);
                members.Reserve(game,pageCount,pageCount);
                primed.Reserve(game,pageCount,pageCount);
                Current.Enroll(game);
                next.Enroll(game);
            }

            internal void Retire(int id)
            {
                if(Current.TryGetValue(id,out var seen))
                {
                    Current.Remove(id);
                    if(!RidgeStats.Mobile(seen.Kind)) Survey.SiteLost();
                }
            }

            private void ResetHints(Duel game,int count)
            {
                primed.Reserve(game,count).Clear();
                hintMembership=game.units.MembershipVersion;
                Readers?.ResetKnowledgeHints();
                Controllers?.ResetKnowledgeHints();
            }

            // Compact surviving bits left in word-sized runs. Source and
            // destination may share a word, including either partial end.
            private static void Shift(Span<ulong> mask,int from,int to,int length)
            {
                if(from==to) return;
                while(length>0)
                {
                    int read=from%PublicationWidth,write=to%PublicationWidth;
                    int take=Math.Min(length,PublicationWidth-Math.Max(read,write));
                    ulong bits=ulong.MaxValue>>(PublicationWidth-take);
                    ulong moved=(mask[from/PublicationWidth]>>read)&bits;
                    ref var dest=ref mask[to/PublicationWidth];
                    dest=(dest&~(bits<<write))|(moved<<write);
                    length-=take;
                    from+=take;
                    to+=take;
                }
            }

            internal void Remap(Duel game,int oldCount,ReadOnlySpan<int> retired)
            {
                int count=game.units.Count;
                int size=(count+PublicationWidth-1)/PublicationWidth;
                if(pageCount!=(oldCount+PublicationWidth-1)/PublicationWidth)
                    throw new InvalidOperationException("Mismatched observer page count.");
                int capacity=Math.Max(size,pageCount);
                var selected=members.Reserve(game,capacity,pageCount);
                var revisions=pages.Reserve(game,capacity,pageCount);
                ResetHints(game,size);
                int src=0,dst=0;
                foreach(int rank in retired)
                {
                    if(rank<src || rank>=oldCount) throw new InvalidOperationException("Invalid observer retirement.");
                    Shift(selected,src,dst,rank-src);
                    dst+=rank-src;
                    src=rank+1;
                }
                Shift(selected,src,dst,oldCount-src);
                int kept=oldCount-retired.Length;
                if(kept%PublicationWidth!=0)
                    selected[kept/PublicationWidth]&=(1UL<<(kept%PublicationWidth))-1;
                selected.Slice((kept+PublicationWidth-1)/PublicationWidth).Clear();

                // Keep untouched prefix versions. A tail append can share
                // its first page with old rows even if every arrival is hidden.
                int first=retired.IsEmpty ? (oldCount==count ? size : oldCount/PublicationWidth) :
                    retired[0]/PublicationWidth;
                if(cues!=null && cues.Length!=size)
                {
                    Array.Resize(ref cues,size);
                    Array.Resize(ref sharedCues,size);
                }
                for(int p=first;p<size;p++)
                {
                    revisions[p]=checked(++game.dependencies.PageVersion);
                    // Append-only changes preserve old slot positions. The
                    // ordinary cue writer fills just the new foreign rows.
                    if(cues==null || retired.IsEmpty || p>=pageCount) continue;
                    cues[p]=Array.Empty<(long,int,long)>();
                    sharedCues![p]=false;
                }
                cueMembership=game.units.MembershipVersion;
                pageCount=size;
            }

            internal ulong Page(int page) => pages[page];
            internal ulong Members(int page) => members[page];

            internal bool Pending(Duel game) => !origins.Matches(game) ||
                signals!=game.units.SignalVersion || concealment!=game.dependencies.Concealment ||
                grants!=game.ObservationMask(seat) || Through!=game.shotSerial[seat] ||
                versions!=game.units.Hot.KnowledgeVersion || layer!=game.TravelFor(seat) ||
                opening!=(game.layout.FreePlacement && !game.AllActiveSeatsReady);

            // The live viewer owns the list across resets. A changed exposure
            // appears once in the journal and at most once in each selection.
            private readonly PhaseList<int> moved=new(ColumnUse.Knowledge);

            internal static void UpdateSeats(Duel game,MapSight eyes,KnowledgeIndex index,
                ReadOnlySpan<EyeState> inputs,ReadOnlySpan<SightChange> changes,int rim,bool full)
            {
                var viewers=game.sightings!;
                bool collect=index.SharedPoints && !game.CandidateKernel.Serial;
                try
                {
                    int busy=0;
                    foreach(var row in viewers)
                    {
                        var viewer=row!;
                        viewer.Update(game,eyes,index,inputs,changes,rim,full,collect);
                        if(collect && viewer.PendingPaint(index.Grid)) busy++;
                    }
                    if(busy!=0) index.PaintSeats(game,busy);
                }
                catch
                {
                    // A failed ordered retry must make a subsequent read
                    // rebuild even if the disclosure stamps already advanced.
                    foreach(var viewer in viewers) viewer!.layer=null;
                    throw;
                }
                finally
                {
                    if(collect)
                        foreach(var row in viewers)
                        {
                            var viewer=row!;
                            viewer.Survey.Collect=null;
                            viewer.Survey.Discard();
                            viewer.moved.Clear();
                        }
                }
            }

            // Only this seat's authorized ranks can contribute to its draft.
            private bool PendingPaint(CandidateGrid grid) =>
                Survey.Collect!=null && (moved.Count!=0 || grid.HasPaint(seat));

            internal void Paint(RidgeConfig rules,ReadOnlySpan<EyeState> inputs,CandidateGrid grid,SurveyGrades grades)
            {
                if(PendingPaint(grid)) Survey.Paint(rules,seat,inputs,moved.Rows,grid,grades);
            }

            private void Update(Duel game,MapSight eyes,KnowledgeIndex index,ReadOnlySpan<EyeState> inputs,
                ReadOnlySpan<SightChange> changes,int rim,bool full,bool collect)
            {
                Updates++;
                int mask=game.ObservationMask(seat);
                bool review=full || index.Blockers.Any || !changes.IsEmpty || grants!=mask || layer!=game.TravelFor(seat);
                full|=grants!=mask || layer==null;
                opening=game.layout.FreePlacement && !game.AllActiveSeatsReady;
                grants=mask;
                if(review)
                {
                    Survey.Begin(game,seat,eyes,full);
                    full|=Survey.AllSources;
                    if(!full) Survey.Repair(game,seat,index,inputs);
                    if(collect && !full)
                    {
                        moved.Begin(game,changes.Length);
                        Survey.Collect=moved;
                    }
                    if(full)
                    {
                        int count=(game.units.Count+PublicationWidth-1)/PublicationWidth;
                        if(layer==null || game.units.MembershipVersion!=hintMembership) ResetHints(game,count);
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
                            index.Grid.KnowledgeRows(game,seat,changes,rim,index.Blockers);
                        var selection=new CandidateRows(rows,game.units.Count);
                        // A footprint can reach many unchanged friendly
                        // rows. Their grant is independent of other eyes,
                        // concealment and jamming. A grant or survey reset
                        // already took the full path above.
                        int direct=grants&index.StampedOwners;
                        bool single=!opening && !index.Blockers.Any && changes.Length==1 &&
                            changes[0].OpticsChanged && (grants&(1<<changes[0].Seat))!=0;
                        long prior=single ? changes[0].Before.LimitSquared(game.Config) : 0;
                        long nextLimit=single ? changes[0].After.LimitSquared(game.Config) : 0;
                        for(int i=selection.Next();i>=0;i=selection.Next())
                        {
                            ref readonly var eye=ref inputs[i];
                            if(eye.Exposure!=index.Generation && (direct&(1<<eye.Seat))!=0)
                            {
                                // The candidate was read even though it
                                // needs no disclosure or history update.
                                index.Work.Visits++;
#if CROSSING_CHECKS
                                index.SkippedGrants++;
#endif
                                continue;
                            }
                            // Only the changed eye can add or remove coverage of a
                            // stationary point. A loss requires the OLD eye to reach
                            // it, a gain requires the NEW one. Include ties and
                            // downhill reach. Scouts can also depend on jammers.
                            if(single && i!=changes[0].Rank && eye.Alive &&
                                eye.Kind!=Hull.Scout && RidgeBody.IsPoint(eye.Kind))
                            {
                                bool seen=(selected[i/PublicationWidth]&(1UL<<(i%PublicationWidth)))!=0;
                                ref readonly var end=ref (seen ? ref changes[0].Before : ref changes[0].After);
                                if(RidgeSpan(end.X,end.Y,eye.X,eye.Y)>(seen ? prior : nextLimit))
                                {
                                    index.Work.Visits++;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                                    index.Cost.Outside++;
#endif
                                    continue;
                                }
                            }
                            Include(game,index,eyes,i,false,revisions,selected,eye);
                        }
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
                    // Retirements were removed before this ordered pass.
                    // A continuing mobile contact has no building memory
                    // or new cue. Only a moved authorized source paints land.
                    if(was==present)
                    {
                        if(source && eye.Exposure==index.Generation)
                            Survey.Observe(game,seat,actor,i,eye,true);
                        return;
                    }
                }
                Disclosure seen=default;
                bool retained=!own && Current.TryGetValue(actor.Id,out seen) &&
                    seen.Owner==actor.Seat && seen.Kind==actor.Kind && seen.Generation==actor.Generation;
                if(present && !point)
                {
                    index.Work.Tests++;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    index.Cost.Private++;
                    // StampedOwners excludes even a heading or concealment
                    // change that did not advance the exposure stamp.
                    if(!full && eye.Exposure!=index.Generation && (index.StampedOwners&(1<<eye.Seat))!=0)
                        index.Cost.Unchanged++;
#endif
                    if(retained && seen.Observer!=0 && (primed[page]&bit)!=0)
                        eyes.Grid?.ResumeHint(actor.Id,seen.Observer);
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
                Survey.Observe(game,seat,actor,i,eye,full || eye.Exposure==index.Generation);
                if(own) return;
                if(!retained) seen=new Disclosure { Id=actor.Id, Owner=actor.Seat, Kind=actor.Kind, Generation=actor.Generation,
                    Serial=checked(++Serial), Since=game.Tick, After=Through };
                if(full || !retained) RecordCue(i,(seen.Serial,seen.Since,seen.After));
                seen.Observer=point ? witness : eyes.Grid?.ObserverHint(game,seat,actor)??0;
                if(seen.Observer!=0) primed[page]|=bit;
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
        // Match-owned public topography only. Wait for a plane's worth of
        // actual annulus lookups before building it, on the writer before
        // the join. Clearing, blockers and all exploration stay seat-local.
        private sealed class SurveyGrades
        {
            private RidgeMap? survey;
            private long remaining;
            private int[]? samples;

            internal void Prepare(RidgeMap map)
            {
                if(survey==null || !survey.SameSurvey(map))
                {
                    survey=map.Survey;
                    remaining=checked(RidgeExploration.Columns(survey)*RidgeExploration.Rows(survey));
                    samples=null;
                }
                if(remaining>0 || samples!=null) return;
                const int cell=RidgeExploration.Cell;
                int width=RidgeExploration.Columns(survey),height=RidgeExploration.Rows(survey);
                var plane=new int[checked(width*height)];
                int left=OriginX-survey.Margin;
                for(int row=0;row<height;row++)
                {
                    int y=survey.Bottom-row*cell-cell/2;
                    for(int col=0;col<width;col++)
                        plane[row*width+col]=survey.SupportGrade(left+col*cell+cell/2,y);
                }
                samples=plane;
            }

            // The public plane is safe only while every known deck and
            // its remaining supports match that survey. Never read the host's
            // hidden work to decide whether a seat can reuse public grades.
            private bool Matches(RidgeMap layer) => survey!.SameSurvey(layer) &&
                survey.OpenMask==layer.OpenMask && survey.BuiltMask==layer.BuiltMask &&
                survey.CableMask==layer.CableMask;

            internal ReadOnlyMemory<int> For(RidgeMap layer) =>
                samples!=null && Matches(layer) ? samples : default;

            internal void Credit(RidgeMap layer,long requests)
            {
                if(remaining>0 && requests!=0 && Matches(layer)) remaining-=requests;
            }
        }

        // Exploration is an append-only bit plane during play. Only a
        // changed authorized source, wall or range can expose a new cell.
        // A deployment rehearsal may be replaced before the clock starts.
        private sealed partial class SurveyMemory
        {
            private readonly RidgeMap.SurveyRays rays=new();
            // Workshops belong to seats. A relay belongs to a physical
            // homeland and can be shared by several authorized observers.
            private readonly RidgeVision.Source?[] fixedOrigins=
                new RidgeVision.Source?[RidgeCapacity.Participants+RidgeMap.MaxHomelands];
            private RidgeMap? prior,map;
            private int last=-1,left,bottom,width,height,high;
            private bool reray;
            private SightBlockers blockers;
            internal bool AllSources => reray;
            // Frozen exploration planes are retained by arbitrary readers,
            // including readers outliving the match's native storage lease.
            private uint[] cells=Array.Empty<uint>();
            // One bit per column in four adjacent sample rows. A hit can
            // retire four horizontal scans. The extra map plane is at most
            // one quarter of the survey, rounded up by one strip and word.
            private const int StripHeight=4;
            private uint[] filled=Array.Empty<uint>();
            // The private word combines explored samples with terrain
            // endpoints blocked from every origin. Only the explored plane is published.
            // Facades, docks, occluded rays and out-of-range samples still
            // require the original live tests. A draft owns this mask until
            // commit or discard. No other seat can contribute a bit.
            private uint[] settled=Array.Empty<uint>();
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            internal ExplorationWork Cost;
#endif
#if CROSSING_CHECKS
            internal bool ScanAll;
            internal long PreparedEyes;
            internal long SampleReads,FullWords,SeedWords,PrunedWords,PartialProofs;
#endif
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
                filled=Array.Empty<uint>();
                last=tick;
                marks=land.Buildings.ToArray();
                foreach(var mark in marks) known.Add(mark.Id,mark);
            }

            internal void Begin(Duel game,int seat,MapSight eyes,bool full)
            {
                blockers=default;
                if(!game.Config.Fog)
                {
                    map=prior=null;
                    ForgetSites();
                    reray=false;
                    Array.Clear(fixedOrigins,0,fixedOrigins.Length);
                    Frozen=null;
                    cells=Array.Empty<uint>();
                    filled=settled=Array.Empty<uint>();
                    last=-1;
                    return;
                }
                // An undisclosed seam cannot cast a shape into explored
                // ground. Rediscovery changes blockers, not prior coverage.
                map=game.RuleMap(seat,eyes);
                width=RidgeExploration.Columns(map);
                height=RidgeExploration.Rows(map);
                left=OriginX-map.Margin;
                bottom=map.Bottom;
                bool replacement=prior!=null && !prior.SameSurvey(map);
                reray=prior==null || high!=game.Config.HighSight || replacement ||
                    prior.OpenMask!=map.OpenMask || prior.ClearedMask!=map.ClearedMask || !prior.SameCuts(map) ||
                    prior.FreePlacement!=map.FreePlacement || !prior.SameDeposits(map);
                if(!reray && !full && prior!=map &&
                    (!prior!.Structures.SameStorage(map.Structures) || !prior.SameWrecks(map)))
                    reray=!game.AllActiveSeatsReady || !SightBlockers.Between(prior,map,out blockers);
                high=game.Config.HighSight;
                bool reset=game.Tick==0 && last==0 && !game.AllActiveSeatsReady;
                if(replacement || cells.Length==0 || game.Tick<last || reset)
                {
                    ForgetSites();
                    cells=new uint[CandidateWords(checked(width*height))];
                    filled=Array.Empty<uint>();
                    Frozen=null;
                    reray=true;
                }
                // A restore or rewind can replace coverage on identical terrain.
                bool fresh=filled.Length==0;
                if(fresh) filled=new uint[CandidateWords(checked((height+StripHeight-1)/StripHeight*width))];
                if(fresh || prior==null || prior.TerrainRows!=map.TerrainRows)
                    SeedSamples(map);
                if(reray || full || blockers.Any) { Array.Clear(fixedOrigins,0,fixedOrigins.Length); changed=true; }
            }

            // Rebuild only on the seat's actual terrain. A clearing can
            // reopen an entire strip, including cells with no live observer.
            private void SeedSamples(RidgeMap layer)
            {
                if(settled.Length!=cells.Length) settled=new uint[cells.Length];
                cells.CopyTo(settled,0);
#if CROSSING_CHECKS
                SeedWords+=cells.Length;
#endif
                Array.Clear(filled,0,filled.Length);
                const int pitch=RidgeExploration.Cell;
                int x=left+pitch/2,y=bottom-pitch/2;
                foreach(var box in layer.TerrainRows)
                {
                    if(box.R<x || box.T>y) continue;
                    int first=Math.Max(0,(box.L-x+pitch-1)/pitch);
                    int last=Math.Min(width-1,(box.R-x)/pitch);
                    if(first>last) continue;
                    int top=Math.Max(0,(y-box.B+pitch-1)/pitch);
                    int stop=Math.Min(height-1,(y-box.T)/pitch);
                    for(int j=top;j<=stop;j++)
                    {
                        int start=j*width+first,end=j*width+last;
                        for(int k=start>>5;k<=end>>5;k++) settled[k]|=WordMask(k,start,end);
                    }
                }
            }

            // Exploration only grows. Repaint the stationary sources whose
            // rays could cross a wall on this seat's map. The ordered pass
            // handles new and moved sources, and Finish handles fixed sites.
            internal void Repair(Duel game,int seat,KnowledgeIndex index,ReadOnlySpan<EyeState> inputs)
            {
                if(!blockers.Any) return;
                var grid=index.Grid;
                var profiles=new SightProfiles(game.Config);
                var rows=new CandidateRows(grid.NearBlockers(blockers),game.units.Count,grid.ExcludeObservers(seat));
                for(int i=rows.Next();i>=0;i=rows.Next())
                {
                    index.Work.Visits++;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Cost.RepairVisits++;
#endif
                    ref readonly var eye=ref inputs[i];
                    if(eye.SensorKey<0 || eye.Exposure==index.Generation ||
                        !blockers.InReach(eye.X,eye.Y,profiles.At(eye.SensorKey).Range.Limit)) continue;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Cost.RepairSources++;
#endif
                    Observer(ref profiles,seat,eye);
                }
            }

            internal PhaseList<int>? Collect;
            private uint[]? draft;
            private ReadOnlyMemory<int> grades;
            private long requests;
            partial void Painted();

            // Building centres, fixed facilities and eyes only set bits.
            // Taking the union in two passes preserves the exact coverage.
            // Workers borrow the writer's plane until the first new cell.
            internal void Paint(RidgeConfig rules,int seat,ReadOnlySpan<EyeState> inputs,ReadOnlySpan<int> ranks,
                CandidateGrid grid,SurveyGrades terrain)
            {
                if(draft!=null) throw new InvalidOperationException("Unretired survey draft.");
                grades=terrain.For(map!);
#if CROSSING_CHECKS
                if(ScanAll) grades=default;
#endif
                requests=0;
                draft=cells;
                try
                {
                    grid.PaintSurvey(this,rules,seat,inputs,ranks);
                    Painted();
                }
                finally { grades=default; rays.Clear(); }
            }

            internal void Discard()
            {
                // A failed worker may have covered samples and whole
                // strips only in its discarded draft. Rebuild both proofs
                // from the committed plane before the ordered retry.
                if(draft!=null && draft!=cells)
                {
                    SeedSamples(map!);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Cost.Discarded++;
#endif
                }
                draft=null;
            }

            internal void Commit(int seat,SurveyGrades terrain)
            {
                if(draft==null) return;
                terrain.Credit(map!,requests);
                if(draft==cells) return;
                Frozen=new RidgeExploration(map!,seat,draft,marks);
                cells=draft;
            }

            // ResolvePoints borrows the prior dictionary read-only before
            // any viewer begins this cut. Reused IDs keep normal retirement.
            internal bool Remembers(int id) => known.Count!=0 && known.ContainsKey(id);

            internal void Observer(ref SightProfiles profiles,int seat,in EyeState eye)
            {
                // Same authorized optics as RidgeVision.Observers.
                // A shared contact supplies no private fitting details.
                var sensor=eye.Seat==seat ? profiles.At(eye.SensorKey) : null;
                Source(profiles.Rules,new RidgeVision.Source(eye.Id,eye.X,eye.Y,sensor));
            }

            internal void Observe(Duel game,int seat,Unit actor,int rank,in EyeState eye,bool moved)
            {
                if(map==null) return;
                if(moved && (game.ObservationMask(seat)&(1<<actor.Seat))!=0 && eye.SensorKey>=0)
                {
                    if(Collect==null)
                    {
                        var profiles=new SightProfiles(game.Config);
                        Observer(ref profiles,seat,eye);
                    }
                    else Collect.Add(rank);
                }
                if(actor.Seat==seat || RidgeStats.Mobile(actor.Kind))
                {
                    if(known.Count!=0 && known.Remove(actor.Id)) changed=true;
                    return;
                }
                var point=RidgeExploration.BuildingCentre(map,actor.Kind,actor.MapX,actor.MapY,actor.Heading);
                if(!known.TryGetValue(actor.Id,out var old) || !old.VisibleNow || old.X!=point.X ||
                    old.Y!=point.Y || old.Kind!=actor.Kind || old.ObservedOwnerSeat!=actor.Seat)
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
                    if(current.TryGetValue(site.Id,out var seen) && seen.Owner==site.ObservedOwnerSeat && seen.Kind==site.Kind)
                        retained.Add(site.Id,site);
                    else if(!map!.FreePlacement && !game.SeesPoint(seat,site.X,site.Y,eyes))
                        retained.Add(site.Id,site.VisibleNow ? new RidgeExploration.Building(site.Id,site.ObservedOwnerSeat,
                            site.Kind,site.X,site.Y,false,last) : site);
                }
                // The private map is authoritative for remembered lots. The
                // physical roster cannot reveal remote demolition or movement.
                if(map!.FreePlacement)
                    foreach(var lot in map.Structures)
                    {
                        if(!game.IsParticipantSeat(lot.Seat) || lot.Seat==seat || retained.ContainsKey(lot.Id)) continue;
                        int tick=known.TryGetValue(lot.Id,out var old) && old.ObservedOwnerSeat==lot.Seat && old.Kind==lot.Kind
                            ? old.VisibleNow ? last : old.LastSeenTick : -1;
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
                uint grants=(uint)game.ObservationMask(seat);
                while(grants!=0)
                {
                    int owner=RidgeBits.TakeBit(ref grants);
                    if(game.ShopSensor(owner,false) is {} shop)
                        FixedSource(game.Config,new RidgeVision.Source(0,shop.X,shop.Y,shop.Radius),
                            ref fixedOrigins[owner]);
                    if(game.ServiceSensor(owner,false) is not { } relay) continue;
                    int id=map.ServiceId(game.homePads[owner]);
                    if(!RidgeFeature.Relay(id)) throw new InvalidOperationException("Missing physical relay");
                    int slot=RidgeCapacity.Participants+id-RidgeFeature.WoodLimit;
                    FixedSource(game.Config,new RidgeVision.Source(-1,relay.X,relay.Y,relay.Radius),
                        ref fixedOrigins[slot]);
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
                var plane=draft??cells;
                if((plane[word]&bit)!=0) return;
                if(draft!=null)
                {
                    if(draft==cells) plane=draft=(uint[])cells.Clone();
                }
                else if(Frozen!=null)
                {
                    plane=cells=(uint[])cells.Clone();
                    Frozen=null;
                }
                plane[word]|=bit;
                settled[word]|=bit;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                Cost.Writes++;
#endif
            }

            private void FixedSource(RidgeConfig rules,RidgeVision.Source origin,ref RidgeVision.Source? previous)
            {
                if(previous is RidgeVision.Source old && old.X==origin.X && old.Y==origin.Y && old.Radius==origin.Radius) return;
                previous=origin;
                Source(rules,origin);
            }

            private static uint WordMask(int word,int start,int end)
            {
                uint mask=uint.MaxValue;
                if(word==start>>5) mask<<=start&31;
                if(word==end>>5) mask&=uint.MaxValue>>(31-(end&31));
                return mask;
            }

            // A strip can start mid-word and each of its four sample rows
            // can have a different alignment. Express a short interval in
            // bits relative to its first column. Wider intervals keep the
            // whole-strip proof and the same exact row scan.
            private static uint RowBits(uint columns,int word,int start) =>
                word==start>>5 ? columns<<(start&31) : columns>>(32-(start&31));

            private static uint ColumnBits(uint samples,int word,int start) =>
                word==start>>5 ? samples>>(start&31) : samples<<(32-(start&31));

            private uint OpenColumns(int start,int end,bool narrow)
            {
#if CROSSING_CHECKS
                if(ScanAll) return uint.MaxValue;
#endif
                uint open=0;
                for(int k=start>>5;k<=end>>5;k++)
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Cost.ProofReads++;
#endif
                    uint bits=~filled[k]&WordMask(k,start,end);
                    if(bits==0) continue;
                    if(!narrow) return uint.MaxValue;
                    open|=ColumnBits(bits,k,start);
                }
                return open;
            }

            private void MarkSaturated(int start,int end,bool narrow,uint columns)
            {
#if CROSSING_CHECKS
                if(ScanAll) return;
#endif
                for(int k=start>>5;k<=end>>5;k++)
                {
                    uint mask=narrow ? RowBits(columns,k,start) : WordMask(k,start,end);
                    if(mask==0) continue;
                    uint prior=filled[k];
                    uint next=prior|mask;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Cost.ProofReads++;
#endif
                    if(next==prior) continue;
                    filled[k]=next;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Cost.ProofWrites++;
#endif
                }
            }

            private void Source(RidgeConfig rules,RidgeVision.Source origin)
            {
                var range=origin.Range(rules);
                var heights=grades.Span;
                int grade=int.MinValue;
                const int cell=RidgeExploration.Cell;
                int ox=origin.X,oy=origin.Y,bound=range.Limit;
                int x0=Math.Max(0,(ox-left-bound)/cell),x1=Math.Min(width-1,(ox-left+bound)/cell);
                int z0=Math.Max(0,(bottom-oy-bound)/cell),z1=Math.Min(height-1,(bottom-oy+bound)/cell);
                if(x1<x0 || z1<z0) return;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                Cost.Sources++;
                Cost.Rows+=z1-z0+1;
#endif
                bool narrow=x1-x0<sizeof(uint)*8;
#if CROSSING_CHECKS
                if(ScanAll) narrow=false;
#endif
                bool started=false;
                for(int j=z0;j<=z1;)
                {
                    int strip=j/StripHeight;
                    int limit=Math.Min((strip+1)*StripHeight,height);
                    int stop=Math.Min(limit,z1+1);
                    int row=strip*width;
                    uint open=OpenColumns(row+x0,row+x1,narrow);
                    if(open==0)
                    {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        Cost.Skipped+=stop-j;
#endif
                        j=stop;
                        continue;
                    }
                    // Learning requires every row of the strip. Partial
                    // edge strips can still use proofs from earlier eyes.
                    uint complete=j==strip*StripHeight && stop==limit ? open : 0;
                    for(;j<stop;j++)
                    {
                        int y=bottom-j*cell-cell/2;
                        long dy=y-oy;
                        int start=j*width+x0,end=j*width+x1;
                        for(int k=start>>5;k<=end>>5;k++)
                        {
                            uint mask=narrow ? RowBits(open,k,start) : WordMask(k,start,end);
                            if(mask==0)
                            {
#if CROSSING_CHECKS
                                PrunedWords++;
#endif
                                continue;
                            }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                            Cost.Words++;
#endif
                            var samples=settled;
#if CROSSING_CHECKS
                            if(ScanAll) samples=draft??cells;
                            else SampleReads++;
#endif
                            uint pending=~samples[k];
                            if(pending==0)
                            {
#if CROSSING_CHECKS
                                FullWords++;
#endif
                                continue;
                            }
                            pending&=mask;
                            if(pending!=0 && complete!=0)
                                complete=narrow ? complete&~ColumnBits(pending,k,start) : 0;
                            while(pending!=0)
                            {
                                int spot=(k<<5)+RidgeBits.TakeBit(ref pending);
                                int x=left+(spot-j*width)*cell+cell/2;
                                long dx=x-ox;
                                long square=dx*dx+dy*dy;
                                if(heights.IsEmpty)
                                {
                                    bool inside=range.Contains(map!,ox,oy,x,y,square,out bool sampled);
                                    if(sampled && draft!=null) requests++;
                                    if(!inside) continue;
                                }
                                else if(!range.Contains(map!,ox,oy,square,ref grade,heights,spot)) continue;
                                if(!started) { rays.Begin(map!,ox,oy,bound); started=true; }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                                Cost.Rays++;
#endif
                                if(rays.FireLine(x,y)) Record(spot);
                            }
                        }
                    }
                    // Even one pending sample retires its column from
                    // this proof, regardless of range or the ray outcome.
                    if(complete==0) continue;
#if CROSSING_CHECKS
                    if(complete!=open) PartialProofs++;
#endif
                    MarkSaturated(row+x0,row+x1,narrow,complete);
                }
#if CROSSING_CHECKS
                if(grade!=int.MinValue) PreparedEyes++;
#endif
            }
        }
    }

    public sealed partial class DuelView
    {
        // A peer receives only authorized marks for this report. Share
        // no mutable cache across seats, seek, grants or report generations.
        private RidgeExploration.Building[]? rememberedBuildings;
        internal void SetRememberedBuildings(RidgeExploration.Building[] rows)
        {
            RequireWriter();
            rememberedBuildings=rows;
        }

        public ReadOnlySpan<RidgeExploration.Building> KnownBuildings =>
            Exploration is RidgeExploration cut ? cut.Buildings : rememberedBuildings;
    }

    // A frozen, viewer-specific exploration plane, independent of the
    // renderer's current sight, mobile silhouettes and presentation cuts.
    public sealed class RidgeExploration
    {
        public const int Cell=2000; // millimetres per survey sample
        public readonly struct Building
        {
            // The ordinal ID is match-local and never reused. It identifies
            // the observed generation without leaking dense slot reuse.
            // A hidden capture or demolition cannot update the observer's record.
            // Visible rows use the report tick. A stored -1 gives no separate date.
            public readonly int Id,ObservedOwnerSeat,X,Y,LastSeenTick;
            public readonly Hull Kind;
            public readonly bool VisibleNow;
            internal Building(int id,int observedOwnerSeat,Hull kind,int x,int y,bool visibleNow,int lastSeenTick)
            { Id=id; ObservedOwnerSeat=observedOwnerSeat; Kind=kind; X=x; Y=y; VisibleNow=visibleNow; LastSeenTick=lastSeenTick; }

            // A current clock alone is never evidence of a recent sighting.
            public static string LastSeen(int now,int observed)
            {
                if(observed<0 || observed>now) return "Last seen · age unknown";
                int seconds=(now-observed)/Duel.Rate;
                if(seconds==0) return "Last seen just now";
                return seconds<60 ? $"Last seen {seconds}s ago" : $"Last seen {seconds/60}m ago";
            }
        }
        private readonly Building[] buildings;
        public ReadOnlySpan<Building> Buildings => buildings;
        private readonly RidgeMap survey;
        public int Seat { get; }
        private readonly uint[] bits;
        internal uint[] CloneWords() => (uint[])bits.Clone();

        // A frozen observation has a managed stride independent of both the
        // clip and wire layouts. Measure one row so the byte total stays wide.
        private static readonly int BuildingBytes=BuildingStride();
        private static int BuildingStride()
        {
            Building row=default;
            return MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref row,1)).Length;
        }
        internal long Bytes => checked(80L+sizeof(uint)*bits.LongLength+BuildingBytes*buildings.LongLength);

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
            kind==Hull.Dock && map.Coast.TryDock(x,y,out var site,heading:heading)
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
                if (ReferenceEquals(Current,next) || !Current.SameFixture(next,scale) ||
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
