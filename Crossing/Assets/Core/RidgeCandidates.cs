#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        // This is physical broad-phase scratch for a single pass. No actor,
        // target, visibility, damage or selection survives in the buckets.
        private CandidateGrid? candidates;
        internal RidgeCandidateKernel CandidateKernel { get; set; }=RidgeCandidateKernel.Platform;
        internal void UseCandidateScans(bool blockers, bool shooters)
        {
            candidates = new CandidateGrid { Blockers = !blockers, Shooters = !shooters };
        }

        private static int CandidateWords(int count) => (count+31)>>5;

        // A summary word covers 1,024 actors. A sparse query on a large
        // field should no longer touch every such word for every mover.
        // Four or fewer are cheaper to scan without an extra header.
        private static int CandidateHeader(int words,out int roots)
        {
            int groups=CandidateWords(words);
            roots=groups>4 ? CandidateWords(groups) : 0;
            return roots+groups;
        }

#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
        // Per travel pass. Charge every completed gather, including work
        // discarded on retry or superseded by an ordered hold or redirect.
        // Publication and exact refinement are independent observations.
        public struct NeighborhoodWork
        {
            public int Prepared,Ordered,Published,Rejected,Invalidated,Used,Reused,ReusedPopulated;
            public int Changed,Escaped,Moved,Overflow,DirectQueries,OverflowQueries,PendingQueries,EscapeQueries;
            // Blocked advances can queue or try passing. Mask hits save
            // actual queries. Clipped counts cleared bits, not visits saved.
            public int Blocked,Passing,Passed,SecondPassed,MaskHits,MaskChanges;
            // Subsets of EscapeQueries, not additional grid queries.
            public int EscapeFiltered,EscapePrepared,EscapePopulated;
            public long Gathered,Visits,Sweeps,ClipRequests,Clipped;
            public int Built => Prepared+Ordered;
            public int Unused => Built-Published-Rejected;
            public int Fallback => OverflowQueries+PendingQueries+EscapeQueries;
        }
        public NeighborhoodWork TravelNeighborhoods => candidates?.TrafficWork ?? default;
#endif

        private sealed partial class CandidateGrid
        {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            internal NeighborhoodWork TrafficWork;
#endif
            private RidgeCandidateKernel kernel=RidgeCandidateKernel.Platform;
            private readonly PhaseColumn<uint> pointTargets=new(ColumnUse.Spatial,bits:true);
            private int positionCount;
            internal ReadOnlySpan<int> X => sensorX.Span.Slice(0,positionCount);
            internal ReadOnlySpan<int> Y => sensorY.Span.Slice(0,positionCount);
            internal ReadOnlySpan<uint> Points => pointTargets.Span.Slice(0,CandidateWords(positionCount));
            internal RidgeCandidateKernel Kernel => kernel;

            internal CandidateWindow SightWindow((int X,int Y,int Rim) point) =>
                new CandidateWindow(this,point.X,point.Y,sight+point.Rim,false);

            internal const int MinRoster=64;
            // Cleared before each focus pass. Never reused by a report.
            internal readonly Dictionary<(int Seat,int Target),bool> Focus=new();
            internal bool Blockers = true, Shooters = true, Sensors = true;
            private readonly int defaultPitch;
            internal int Pitch { get; private set; }
            // Coalesce consecutive roster words while building. Publish
            // contiguous cell ranges before the first read. A later move
            // can prepend a delta without relocating any other occupant.
            private struct Link
            {
                // Positive chains are one-based. A negative value heads
                // a contiguous range ending at the negated exclusive end.
                internal int Next, Word;
                internal uint Bits;
            }
            // Heads address occupied words, not actors. Start narrow and
            // promote a tier on its first larger one-based link. Existing
            // chains retain their full indices, including across a move.
            private sealed class CellHeads
            {
                internal PhaseColumn<ushort>? Short=new(ColumnUse.Spatial);
                internal readonly PhaseColumn<int> Full=new(ColumnUse.Spatial);
                private Duel owner=null!;
                private int length;

                internal void Reset(Duel game,int count)
                {
                    owner=game;
                    length=count;
                    if(Short!=null) Short.Reserve(game,count).Clear();
                    else Full.Reserve(game,count).Clear();
                }

                internal void Enroll(Duel game)
                {
                    if(length==0) return;
                    if(Short!=null) Short.Reserve(game,length,length);
                    else Full.Reserve(game,length,length);
                }

                // Individual observer repairs also use the promoting writer.
                internal int this[int cell]
                {
                    get => Short!=null ? Short[cell] : Full[cell];
                    set
                    {
                        var writer=new Writer(this);
                        writer[cell]=value;
                    }
                }

                // Serial insertion and prefixing each own one borrow. Reset,
                // enrollment and other writers cannot overlap it. Promotion
                // first reserves the full tier, then replaces this borrow
                // before retiring its source. A failed reserve leaves the
                // narrow prefix untouched for inspection or a fresh build.
                internal ref struct Writer
                {
                    private readonly CellHeads cells;
                    private Span<ushort> narrow;
                    private Span<int> full;
                    internal Writer(CellHeads cells)
                    {
                        this.cells=cells;
                        narrow=cells.Short==null ? default : cells.Short.Span.Slice(0,cells.length);
                        full=cells.Short!=null ? default : cells.Full.Span.Slice(0,cells.length);
                    }

                    internal int this[int cell]
                    {
                        get => narrow.IsEmpty ? full[cell] : narrow[cell];
                        set
                        {
                            if(!narrow.IsEmpty)
                            {
                                if(value<=ushort.MaxValue) { narrow[cell]=(ushort)value; return; }
                                full=cells.Full.Reserve(cells.owner,cells.length);
                                for(int i=0;i<narrow.Length;i++) full[i]=narrow[i];
                                narrow=default;
                                cells.Short!.Dispose();
                                cells.Short=null;
                            }
                            full[cell]=value;
                        }
                    }
                }
            }
            private readonly CellHeads heads=new();
            // Wide bodies use cells eight times as wide. Both tiers share
            // the same ordered word pool and return one deduplicated set.
            private const int TierShift=3;
            private readonly CellHeads coarse=new();
            private int coarseWidth;
            private bool hasCoarse;
            private readonly PhaseColumn<Link> links=new(ColumnUse.Spatial);
            private readonly PhaseColumn<uint> excluded=new(ColumnUse.Spatial,bits:true);
            private int exclusions;

            // Only one obstruction, detour or aim query is active in a pass.
            // A nested jammer query uses its seat's separate signal grid.
            // Observation keeps caller-owned rows for concurrent readers.
            // Query clears the root. Include overwrites stale descendant words.
            private readonly PhaseColumn<uint> selected=new(ColumnUse.Spatial,bits:true);
            private void PrepareSelection(Duel game) =>
                selected.Reserve(game,Words>selected.Length ? Math.Max(Words,selected.Length*2) : Words);

            internal Span<uint> Selection()
            {
                // A team signal index can still be valid across attachment.
                // Only the serial query writer ever borrows this scratch.
                if(!native && owner.units.Hot.Allocator!=null) Enroll(owner);
                return selected.Span.Slice(0,Words);
            }
            private int width, height, left, top, used, summary, roots, sight;
            private readonly PhaseColumn<(int Index,int Left,int Top,int Right,int Bottom)> wide=new(ColumnUse.Spatial);
            private int wideCount;
            private Duel owner=null!;
            private bool native;

            // Opening setup and restored knowledge can already own a valid
            // index when the player attaches its allocator. Migrate once on
            // the writer, including old cells, reusable hints and deadlines.
            internal void Enroll(Duel game)
            {
                if(owner!=null && owner!=game) throw new InvalidOperationException("Foreign candidate grid.");
                owner=game;
                if(native || game.units.Hot.Allocator==null) return;
                void Keep<T>(PhaseColumn<T> column,int count) where T:unmanaged
                {
                    if(column.Length>0) column.Reserve(game,column.Length,count);
                }
                heads.Enroll(game);
                coarse.Enroll(game);
                Keep(links,used);
                Keep(wide,wideCount);
                Keep(excluded,exclusions);
                Keep(sensorX,positionCount);
                Keep(sensorY,positionCount);
                Keep(originIds,positionCount);
                Keep(originTraits,positionCount);
                Keep(sensorKeys,Math.Min(sensorKeys.Length,positionCount));
                Keep(hints,hints.Length);
                Keep(opticsProfiles,0);
                Keep(targets,Math.Min(targets.Length,positionCount));
                Keep(pointTargets,Math.Min(pointTargets.Length,CandidateWords(positionCount)));
                Keep(routes,marchCount);
                Keep(pages,CandidateWords(marchCount));
                Keep(neighbors,checked(allocatedPages*PageRanks*NeighborSlots));
                Keep(edits,editWords);
                Keep(dirtyWords,touchedCount);
                Keep(windows,Math.Min(windows.Length,roster));
                PrepareSelection(game);
                native=true;
            }

            // Borrowing the storage for a report invalidates physical rows,
            // while retaining the identity of the last simulation pass.
            private long revision = -1, sensorRevision = -1;
            private SensorStamp originStamp;
            private RidgePhase pass;

            internal CandidateGrid(int pitch=16000) { defaultPitch=Pitch=pitch; }
            internal int Words { get; private set; }
            internal bool Ready(Duel game,RidgePhase phase) =>
                game.Phase==phase && (phase==RidgePhase.Idle ? sensorRevision==game.Revision :
                    pass==phase && revision==game.Revision);

            // Wall includes the large-chassis turning radius. Include a
            // resized Lead's actual sweep too, plus rounded endpoint slack.
            private static int Pad(RidgeScaleSnapshot scale,Hull kind) =>
                RidgeStats.Marine(kind) ? scale.Marine.Separation/2+1 :
                    Math.Max(scale.Wall(kind),scale.Sweep(kind))+1;

            private int Column(double x) => Math.Clamp((int)((x-left)/Pitch),0,width-1);
            private int Row(double y) => Math.Clamp((int)((y-top)/Pitch),0,height-1);

            // During travel only. The shelter phase moves passengers later,
            // so these references are stationary for this complete sweep.
            private readonly List<Unit> passengers=new();
            internal int Passengers => passengers.Count;
            internal Unit Passenger(int index) => passengers[index];
            internal void ReleasePassengers() => passengers.Clear();

            private void Reset(Duel game,bool travel=false,int? count=null,bool combat=false)
            {
                Enroll(game);
                pendingCells=false;
                kernel=game.CandidateKernel;
                revision = sensorRevision = preparedRevision = -1;
                originStamp=default;
                sharedLayout=default;
                indexedOrigins=-1;
                var map = game.layout;
                left = RidgeLayout.OriginX-map.Margin;
                top = map.Top;
                Pitch=defaultPitch;
                if(travel || combat)
                {
                    // Subdivide only where the roster amortizes the cell
                    // heads. Travel visits shorter ranges than firing.
                    int gap=game.Scale.Gap(Hull.Worker,Hull.Worker);
                    while(Pitch/2>=gap)
                    {
                        int next=Pitch/2;
                        long cells=(2L*map.Margin/next+1)*((map.Bottom-top)/next+1);
                        if(cells>(travel ? 4L : 1L)*game.units.Count) break;
                        Pitch=next;
                        // One finer combat tier cuts the crowded target set.
                        // Smaller cells cost more to scan at weapon range.
                        if(combat) break;
                    }
                }
                width = 2*map.Margin/Pitch+1;
                height = (map.Bottom-top)/Pitch+1;
                int words=CandidateWords(count??game.units.Count);
                summary=CandidateHeader(words,out roots);
                Words=summary+words;
                PrepareSelection(game);
                heads.Reset(game,width*height);
                // Mark can append links after initial sealing. Only that
                // writer can grow the pool and carries its current prefix.
                links.Reserve(game,links.Length);
                used=0;
                wideCount=0;
                hasCoarse=false;
            }

            // A point list can be indexed while its positions and membership
            // are fixed. Signals and service dispatch share this builder.
            private int lowX,lowY,highX,highY;
            internal void BuildPoints(Duel game,List<Unit> points)
            {
                Reset(game,count:points.Count);
                lowX=lowY=int.MaxValue;
                highX=highY=int.MinValue;
                for(int i=0;i<points.Count;i++)
                {
                    var u=points[i];
                    int x=u.MapX,y=u.MapY;
                    lowX=Math.Min(lowX,x); lowY=Math.Min(lowY,y);
                    highX=Math.Max(highX,x); highY=Math.Max(highY,y);
                    int a=Column(x),b=Row(y);
                    Mark(i,a,b,a,b);
                }
                SealRanges();
            }

            internal bool Distant(int x,int y,int reach) =>
                (long)x+reach<lowX || (long)x-reach>highX ||
                (long)y+reach<lowY || (long)y-reach>highY;

            // A private report indexes just the viewer's authorized sources.
            // A shared grid also records the exact owner and identity of each
            // slot. Deployment can change range without moving the origin.
            // Keep full-width IDs in their own aligned column. Hull is a
            // byte. The owner already fits a seat mask, so one additional
            // eligibility bit fits beside it without struct padding.
            private readonly struct OriginTraits
            {
                private readonly Hull kind;
                private readonly byte ownerAndEligibility;
                internal int Seat => ownerAndEligibility>>1;
                internal bool Eligible => (ownerAndEligibility&1)!=0;
                internal Hull Kind => kind;

                private static int Encode(Unit actor) => actor.Seat*2+(ObserverEligible(actor) ? 1 : 0);
                internal OriginTraits(Unit actor)
                {
                    kind=actor.Kind;
                    ownerAndEligibility=checked((byte)Encode(actor));
                }
                internal bool Matches(Unit actor) => kind==actor.Kind && ownerAndEligibility==Encode(actor);
            }
            private readonly PhaseColumn<int> originIds=new(ColumnUse.Spatial);
            private readonly PhaseColumn<OriginTraits> originTraits=new(ColumnUse.Spatial);
            private bool MatchesOrigin(Unit actor,int i) => originIds[i]==actor.Id && originTraits[i].Matches(actor);
            private RidgeRoster? originRoster;
            private int originActive;
            private readonly PhaseColumn<int> sensorX=new(ColumnUse.Spatial),sensorY=new(ColumnUse.Spatial),sensorKeys=new(ColumnUse.Spatial);
            private int? audience;
            // A hint is a slot, never an identity. A ground sight proof
            // binds the two rounded endpoints to this map and rule set.
            // Recheck the live observer, range and concealment on every use.
            private struct SightLine
            {
                internal int Slot,X,Y,TX,TY,Radius;

                // This certifies only a geometric ray, never membership,
                // owner, concealment or a previous viewer's permission.
                internal bool Covers(in SensorOrigin eye,int x,int y) =>
                    Radius>0 && Radius<=eye.Sight && X==eye.X && Y==eye.Y && TX==x && TY==y;

                internal void Remember(in SensorOrigin eye,int x,int y)
                {
                    X=eye.X; Y=eye.Y; TX=x; TY=y; Radius=eye.Sight;
                }
            }
            private readonly PhaseColumn<SightLine> hints=new(ColumnUse.Spatial);
            private RidgeMap? ground;
            private int optics;
            internal void Suggest(int id,int slot) => hints[id%hints.Length].Slot=slot+1;

            // The writer can re-prime a shared hint before a gap query.
            // Save only an authorized candidate, never a ray or a result.
            internal int ObserverHint(Duel game,int seat,Unit target)
            {
                if(!RidgeBody.IsPoint(target.Kind) || game.CanSeeThrough(seat,target.Seat)) return 0;
                int slot=hints[target.Id%hints.Length].Slot-1;
                return (uint)slot<(uint)game.units.Count && game.CanSeeThrough(seat,game.units[slot].Seat)
                    ? slot+1 : 0;
            }

            internal void ResumeHint(int id,int observer)
            {
                Suggest(id,observer-1);
                CheckResumedHint(id,observer);
            }
            partial void CheckResumedHint(int id,int observer);
            internal SensorOrigin Origin(Duel game,int i) =>
                new SensorOrigin(sensorX[i],sensorY[i],game.Config.SensorAt(sensorKeys[i]));

            // The committed knowledge grid already partitions roster rows
            // by owner. Combine two words in roster order on every platform.
            internal ulong PublicationOwners(int seat,int page)
            {
                var words=Exclusions(seat,OwnerRows.Own);
                int first=page*2;
                return words[first] | (first+1<words.Length ? (ulong)words[first+1]<<32 : 0UL);
            }

            internal ReadOnlySpan<uint> ExcludeObservers(int seat)
            {
                if(!audience.HasValue) return Exclusions(seat,OwnerRows.NonObserver);
                if(audience!=seat) throw new InvalidOperationException("Wrong sensor audience.");
                return default;
            }

            // Index only observer origins. A large detector should enlarge
            // the search, never turn into a sensor at its nearest wall.
            private int indexedOrigins=-1;

            // A combat footprint contains the rounded centre. Retain the
            // membership rows only for identical ordered actors, ownership,
            // eligibility, grants and rounded centres. Always refresh ranges.
            partial void CountOriginComparison();
            private bool CoversOrigins(Duel game)
            {
                if(indexedOrigins!=game.units.Count || indexedOrigins<MinRoster ||
                    originRoster!=game.Participants || originActive!=game.ActiveMask) return false;
                // Membership covers ordered identity, owner and hull. Position
                // covers both axes and vitality covers health and construction.
                // After a stamp miss, unchanged rounded centres and eligibility
                // can still justify reusing the buckets with fresh ranges.
                if(CommandOrigins(game)) return true;
                for(int i=0;i<indexedOrigins;++i)
                {
                    CountOriginComparison();
                    var actor=game.units[i];
                    if(actor.MapX!=sensorX[i] || actor.MapY!=sensorY[i] ||
                        !MatchesOrigin(actor,i)) return false;
                }
                return true;
            }

            internal void BuildSensors(Duel game,int? seat)
            {
                if(seat.HasValue && !game.Player(seat.Value))
                    throw new ArgumentOutOfRangeException(nameof(seat));
                Enroll(game);
                if(CurrentSensors(game,seat))
                {
                    // Keep both ordered building observations and every
                    // viewer query. Only the identical origin walk is elided.
                    if(seat.HasValue) BeginSensorRows(seat.Value);
                    revision=-1;
                    sensorRevision=preparedRevision=game.Revision;
                    originStamp=new SensorStamp(game);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    ReusedSensors++;
#endif
                    return;
                }
                preparedRevision=-1;
                // Losing an eye or completing a foundation changes sensor
                // eligibility, not the cell containing its centre. A sealed
                // shared layout proves the exact ordered rows and owner masks.
                // Re-read every live optic and refresh the eligibility bits.
                bool geometry=!seat.HasValue && !audience.HasValue && indexedOrigins==game.units.Count &&
                    originRoster==game.Participants && originActive==game.ActiveMask && sharedLayout.Current(game);
                sharedLayout=default;
                if(geometry || !seat.HasValue && CoversOrigins(game))
                {
                    revision=-1;
                    FillOrigins(game,null,false,refreshEligibility:geometry);
                }
                else
                {
                    Reset(game);
                    if(seat.HasValue) BeginSensorRows(seat.Value);
                    else BeginOwnerMasks(game);
                    FillOrigins(game,seat,true);
                    if(!seat.HasValue) FinishOwnerMasks(game);
                    SealRanges();
                }
                RememberSensors(game);
                if(!seat.HasValue && game.candidates==this) sharedLayout=new OriginLayout(game);
            }

            // Only the origin columns survive a redirect. Concealment,
            // interference and every detection decision still read live state.
            internal void CarryOrigins(long previous,long current)
            {
                if(sensorRevision==previous && !audience.HasValue) sensorRevision=current;
            }

            internal bool SharedOrigins(Duel game) =>
                indexedOrigins>=MinRoster && CommandOrigins(game);

            // The combat index covers every actor's centre as well as its
            // body. Reuse its cell rows and seat masks through the volley.
            // An invalidated or isolated volley still needs current ranges.
            internal void VolleyOrigins(Duel game)
            {
                Enroll(game);
                if(sensorRevision!=game.Revision) FillOrigins(game,null,false);
            }

            private readonly PhaseColumn<AimClass> targets=new(ColumnUse.Spatial);
            internal int PreparedGuns { get; private set; }
            internal int FiringParts { get; private set; }
            internal ReadOnlySpan<int> Ids => originIds.Span.Slice(0,positionCount);
            internal ReadOnlySpan<AimClass> AimTypes => targets.Span.Slice(0,positionCount);
            internal int FiringSeat(int i) => originTraits[i].Seat;
            internal Hull FiringKind(int i) => originTraits[i].Kind;
            internal AimClass Classification(int i) => targets[i];
            internal RidgeShotLine Line(int x,int y,int i) => new RidgeShotLine(x,y,sensorX[i],sensorY[i]);

            private void EnsurePositions(Duel game,int count)
            {
                int n=sensorX.Length;
                if(n<count) n=Math.Max(count,Math.Max(n*2,MinRoster));
                sensorX.Reserve(game,n);
                sensorY.Reserve(game,n);
                originIds.Reserve(game,n);
                originTraits.Reserve(game,n);
                positionCount=count;
            }

            private void IndexOrigin(Unit actor,int i,bool shared)
            {
                sensorX[i]=actor.MapX;
                sensorY[i]=actor.MapY;
                originIds[i]=actor.Id;
                originTraits[i]=new OriginTraits(actor);
                if(!shared) return;
                if(!originRoster!.Contains(actor.Seat))
                    throw new InvalidOperationException("Actor outside the participant roster.");
                Exclude(actor.Seat,i);
            }

            // The sole grid writer owns these profiles until the ordered
            // gather ends. A negative key denotes an ineligible observer.
            private readonly PhaseColumn<int> opticsProfiles=new(ColumnUse.Spatial);
            private Span<int> BeginOrigins(Duel game,int? seat)
            {
                audience=seat;
                EnsurePositions(game,game.units.Count);
                int n=game.units.Count;
                bool reset=hints.Length<n || ground!=game.CurrentPassages || optics!=game.ConfigRevision;
                sensorKeys.Reserve(game,n>sensorKeys.Length ? sensorX.Length : n);
                hints.Reserve(game,n>hints.Length ? sensorX.Length : hints.Length,reset ? 0 : hints.Length);
                if(reset) hints.Span.Clear();
                ground=game.CurrentPassages;
                optics=game.ConfigRevision;
                // Within a pass only seat, hull and deployment distinguish
                // optics. Refresh after every rules, weather or study change.
                const int hulls=RidgeConfig.RoleCount;
                int count=game.SeatCount*hulls*2;
                var profiles=opticsProfiles.Reserve(game,count);
                profiles.Fill(-1);
                sight=0;
                return profiles;
            }

            private void GatherSensor(Duel game,Unit o,int i,bool eligible,Span<int> profiles)
            {
                if(!eligible || !game.InPlay(o.Seat))
                {
                    // Foundations are valid targets but never observers.
                    sensorKeys[i]=-1;
                    return;
                }
                ref int key=ref profiles[(o.Seat*RidgeConfig.RoleCount+(int)o.Kind)*2+(o.Detail.Deployed?1:0)];
                if(key<0)
                {
                    var sensor=game.FieldSensor(o);
                    key=sensor.Key;
                    sight=Math.Max(sight,sensor.Range.Limit);
                }
                sensorKeys[i]=key;
            }

            private void SealOrigins(Duel game)
            {
                sensorRevision=game.Revision;
                originStamp=new SensorStamp(game);
            }

            partial void CountOriginWalk(int count);
            private void FillOrigins(Duel game,int? seat,bool index,bool refreshEligibility=false)
            {
                CountOriginWalk(game.units.Count);
                var profiles=BeginOrigins(game,seat);
                for (int i=0;i<game.units.Count;++i)
                {
                    var o=game.units[i];
                    if (seat.HasValue && !game.CanSeeThrough(seat.Value,o.Seat)) continue;
                    if(index)
                    {
                        IndexOrigin(o,i,!seat.HasValue);
                        int x=Column(sensorX[i]),y=Row(sensorY[i]);
                        Mark(i,x,y,x,y);
                    }
                    bool eligible=index ? originTraits[i].Eligible : ObserverEligible(o);
                    if(refreshEligibility && originTraits[i].Eligible!=eligible)
                        originTraits[i]=new OriginTraits(o);
                    GatherSensor(game,o,i,eligible,profiles);
                }
                SealOrigins(game);
            }

            // Both the direct path and a partition use this numeric query.
            // Only the owner gathers bounds and interprets the returned rows.
            internal void EvaluateSensor((int X,int Y,int Rim) target,Span<uint> row) =>
                Targets(row,target.X,target.Y,sight+target.Rim);

            // A district can be seen from either facade. Both rotated
            // boxes include the rounding of their nearest world point.
            internal void WorksObservers(in RidgeSite main,in RidgeSite wing,Span<uint> row) =>
                Query(row,Math.Min(main.X-main.HalfX,wing.X-wing.HalfX)-sight,
                    Math.Min(main.Y-main.HalfY,wing.Y-wing.HalfY)-sight,
                    Math.Max(main.X+main.HalfX,wing.X+wing.HalfX)+sight,
                    Math.Max(main.Y+main.HalfY,wing.Y+wing.HalfY)+sight);

            // Only the checks supply a partition. Production has no buffer,
            // selector or worker to initialize, schedule or join.
            partial void BeginSensorRows(int seat);
            partial void Partition(Duel game,int index,Span<uint> rows,ref bool completed);

            internal bool LiveObserver(Duel game,int seat,int slot)
            {
                var actor=game.units[slot];
                return sensorKeys[slot]>=0 && ObserverEligible(actor) && game.CanSeeThrough(seat,actor.Seat) &&
                    MatchesOrigin(actor,slot) && sensorX[slot]==actor.MapX && sensorY[slot]==actor.MapY;
            }

            private bool ConfirmsSight(Duel game,int seat,int slot,Unit target,int x,int y,ref SightLine line)
            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                var cost=game.RefreshCost;
                if(cost!=null) cost.Queries.HintRows++;
#endif
                if(!LiveObserver(game,seat,slot)) return false;
                var eye=Origin(game,slot);
                if(!line.Covers(eye,x,y))
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    if(cost!=null) cost.Queries.HintTests++;
#endif
                    if(!game.GroundSight(eye,x,y)) return false;
                    line.Remember(eye,x,y);
                }
                if(target.Kind!=Hull.Scout) return true;
                // Both scan modes include this inner radius. Concealed
                // contacts outside it need the full jammer-aware check.
                long close=Math.Min(game.Config.CloseDetect,game.Config.ScanRadius);
                return RidgeSpan(eye.X,eye.Y,x,y)<=close*close || !game.Concealed(target);
            }

            // One current observer can prove sight. Try the target cell
            // first. A miss always runs the full ordered query, including
            // larger bodies, concealed scouts and non-roster sensors.
            internal bool LocalSight(Duel game,int seat,Unit target,int index,Span<uint> rows,bool supplied=false)
            {
                // Only a single endpoint query supplies rows. A hint hit
                // alone never prepares the bounds for the next viewer.
                bool completed=supplied;
                if(index>=0) Partition(game,index,rows,ref completed);
                if(RidgeBody.IsPoint(target.Kind))
                {
                    int x=target.MapX,y=target.MapY;
                    var exclude=ExcludeObservers(seat);
                    ref var line=ref hints[target.Id%hints.Length];
                    int hint=line.Slot-1;
                    if((uint)hint<(uint)game.units.Count &&
                        ConfirmsSight(game,seat,hint,target,x,y,ref line)) return true;
                    int link=heads[Row(y)*width+Column(x)];
                    while(link!=0)
                    foreach(ref readonly var entry in Range(links.Span,ref link))
                    {
                        uint bits=entry.Bits;
                        if(!exclude.IsEmpty) bits&=~exclude[entry.Word];
                        if(bits==0) continue;
                        int slot=(entry.Word<<5)+RidgeBits.TakeBit(ref bits);
                        if(slot!=hint && ConfirmsSight(game,seat,slot,target,x,y,ref line))
                        {
                            line.Slot=slot+1;
                            return true;
                        }
                        link=0;
                        break;
                    }
                }
                if(!completed)
                {
                    EvaluateSensor(game.SensorBounds(target),rows);
                    OpenedSightRows(target);
                }
                return false;
            }
            partial void OpenedSightRows(Unit target);

            // Only an empty hostile broad phase is reusable. The padded grid
            // already covers every opposing body's rounded, rotated reach.
            // Keep no targets or viewer data and never defer a live decision.
            private struct AimWindow
            {
                internal int Id, Seat, X, Y, Speed, Range, Search, Wake;
                internal Hull Kind;
                internal long Generation;
            }
            private readonly PhaseColumn<AimWindow> windows=new(ColumnUse.Spatial);
            private RidgeMap? topology;
            private RidgeRoster? priorRoster;
            private int priorActive;
            private int roster, rules, observedTick, step, quiet;
            private long generation;
            private bool tracking;

            partial void ConfigureExpiry(int count,ref bool enabled);
            partial void CountExpiry(int id,bool skipped);
            partial void CountTargetWork(int cells,int links);
            partial void CountAimMerge(uint source,uint kept);

            // Recheck all physical assumptions inside the grid build before
            // any skip. Adjacent steps may differ by one rounding unit. A
            // jump, replacement (even in-place), missed pass, changed speed,
            // rule or bridge invalidates all prior deadlines in constant time.
            private bool BeginExpiry(Duel game)
            {
                // Pay for validating the whole roster only while most slots
                // yielded an empty hostile query on the preceding pass.
                bool continuous=game.Tick==observedTick+1 && game.CurrentPassages==topology &&
                    game.ConfigRevision==rules && roster==game.units.Count &&
                    priorRoster==game.Participants && priorActive==game.ActiveMask;
                bool enabled=continuous && quiet>game.units.Count-quiet;
                quiet=0;
                ConfigureExpiry(game.units.Count,ref enabled);
                if (!continuous || !tracking) generation++;
                tracking=enabled;
                topology=game.CurrentPassages;
                priorRoster=game.Participants;
                priorActive=game.ActiveMask;
                observedTick=game.Tick;
                rules=game.ConfigRevision;
                roster=game.units.Count;
                if(tracking)
                    windows.Reserve(game,roster>windows.Length ? Math.Max(roster,windows.Length*2) : roster);
                return tracking;
            }

            private void ObserveMotion(Unit actor,int index,int x,int y)
            {
                ref var w=ref windows[index];
                if (w.Id!=actor.Id || w.Seat!=actor.Seat || w.Kind!=actor.Kind ||
                    w.Speed!=actor.Speed || w.Range!=actor.Range ||
                    Math.Abs(x-w.X)>step || Math.Abs(y-w.Y)>step) generation++;
                w.Id=actor.Id; w.Seat=actor.Seat; w.Kind=actor.Kind;
                w.Speed=actor.Speed; w.Range=actor.Range;
                w.X=x; w.Y=y;
            }

            internal bool Deferred(int index,int search)
            {
                if (index<0 || !tracking) return false;
                ref var w=ref windows[index];
                bool skip=w.Generation==generation && w.Search==search && observedTick<w.Wake;
                if (skip) ++quiet;
                CountExpiry(w.Id,skip);
                return skip;
            }

            // Exhausting the hostile rows before testing targets proves that
            // no opposing padded footprint touched any searched cell. On
            // each axis at most two per-tick steps can close that margin.
            // Wake on equality. At a clamped map edge a negative margin
            // simply leaves the next query due.
            internal void EmptyAim(int index,int x,int y,int search)
            {
                if (index<0) return;
                ++quiet;
                if (!tracking) return;
                int a=x-search,b=x+search,c=y-search,d=y+search;
                int dx=Math.Min(a-(left+Pitch*Column(a)),left+Pitch*(Column(b)+1)-b);
                int dy=Math.Min(c-(top+Pitch*Row(c)),top+Pitch*(Row(d)+1)-d);
                int margin=Math.Min(dx,dy);
                if (margin<=2*step) return;
                ref var w=ref windows[index];
                w.Generation=generation;
                w.Search=search;
                w.Wake=(int)Math.Min(int.MaxValue,(long)observedTick+(margin-1)/(2*step)+1);
            }

            private void ResetMasks(int groups)
            {
                ReopenOrigins();
                int length=groups*(Words-summary);
                int n=excluded.Length;
                excluded.Reserve(owner,length>n ? Math.Max(length,n*2) : length).Slice(0,length).Clear();
                exclusions=length;
            }

            private void Exclude(int group,int index) =>
                excluded[group*(Words-summary)+(index>>5)]|=1u<<(index&31);

            // One owner row per participant, then independent exclusion
            // rows for combat and observation. Fold whole words once per
            // build so each query still reads a single mask in roster order.
            private enum OwnerRows : byte { Own, NonHostile, NonObserver }
            private void BeginOwnerMasks(Duel game)
            {
                originRoster=game.Participants;
                originActive=game.ActiveMask;
                ResetMasks(3*game.SeatCount);
            }

            private void MergeOwners(int destination,int owners)
            {
                int words=Words-summary;
                destination*=words;
                var masks=excluded.Span;
                uint pending=(uint)owners;
                while(pending!=0)
                {
                    int src=RidgeBits.TakeBit(ref pending)*words;
                    for(int i=0;i<words;i++) masks[destination+i]|=masks[src+i];
                }
            }

            private void FinishOwnerMasks(Duel game)
            {
                int n=game.SeatCount;
                for(int seat=0;seat<n;seat++)
                {
                    MergeOwners((int)OwnerRows.NonHostile*n+seat,game.Participants.All & ~game.HostileMask(seat));
                    MergeOwners((int)OwnerRows.NonObserver*n+seat,game.Participants.All & ~game.SightMask(seat));
                }
                indexedOrigins=game.units.Count;
            }

            private ReadOnlySpan<uint> Exclusions(int seat,OwnerRows rows)
            {
                if(originRoster==null || !originRoster.Contains(seat))
                    throw new ArgumentOutOfRangeException(nameof(seat));
                int group=(int)rows*originRoster.Count+seat;
                return excluded.Span.Slice(group*(Words-summary),Words-summary);
            }

            // Each route encloses both endpoints of a usable sweep. Pad
            // includes the turning radius and independently rounded centres.
            // Any displacement within the rectangle, including a redirect,
            // is safe. A departure requires a fresh ordered grid query.
            internal enum Clearance : byte { Unknown, Check, Clear }
            internal struct TravelBox
            {
                internal readonly int L,T;
                private readonly ushort width,height;
                internal readonly int R => L+width;
                internal readonly int B => T+height;
                internal readonly Hull Kind;
                // The roster version binds the immutable seat and identity.
                // Keep mobility, terrain and reuse in the existing flag byte.
                private const byte Moving=1,TerrainBits=3<<1,NewList=1<<3,Wait=1<<4,Passing=1<<5;
                private byte flags;
                internal readonly bool Mobile => (flags&Moving)!=0;
                internal Clearance Terrain
                {
                    readonly get => (Clearance)((flags&TerrainBits)>>1);
                    set => flags=(byte)((flags&~TerrainBits)|((int)value<<1));
                }
                internal bool Fresh
                {
                    readonly get => (flags&NewList)!=0;
                    set => flags=(byte)(value ? flags|NewList : flags&~NewList);
                }
                internal bool Deferred
                {
                    readonly get => (flags&Wait)!=0;
                    set => flags=(byte)(value ? flags|Wait : flags&~Wait);
                }
                internal ushort Traffic;

                // A short cached horizon limits both rebuilds and the
                // number of speculative neighbors in a dense crossing.
                internal const int PassingStrides=4;
                internal readonly bool Turning => (flags&Passing)!=0;

                // Reserve the next possible tangent before workers gather
                // neighbors. This is only a renewal hint. The ordered pass
                // still checks the actual endpoints and publishes escapes.
                internal readonly bool CoversTurn(double x,double y,int speed)
                {
                    double stride=(double)speed/Rate;
                    return x-L>=stride && R-x>=stride && y-T>=stride && B-y>=stride;
                }

                internal TravelBox(Unit u,int distance,bool moves,double sx,double sy)
                {
                    int x=Round(sx),y=Round(sy);
                    Kind=u.Kind;
                    flags=moves ? Moving : (byte)0;
                    Traffic=0;
                    // Round outward only where the continuous centre needs
                    // it. Integer bounds contain both raw and rounded poses.
                    // A step leaving this interval invalidates nearby lists.
                    bool routed=moves && u.Path?.Count>0;
                    var (tx,ty)=routed ? u.Path!.Peek() : (x,y);
                    // A sidestep can continue on either side. Cache only
                    // the next few strides, bounded by the waypoint's
                    // longest axis and the grid horizon. Any departure
                    // still goes through Moved before the next reader.
                    if(routed && u.Turn!=0 && !RidgeStats.Marine(Kind))
                    {
                        flags|=Passing;
                        long goal=Math.Max(Math.Abs((long)tx-x),Math.Abs((long)ty-y));
                        int steps=(int)Math.Ceiling((double)PassingStrides*u.Speed/Rate+.5);
                        int reach=(int)Math.Min(Math.Min(distance,steps),Math.Max(1,goal));
                        L=x-reach; T=y-reach;
                        width=height=checked((ushort)(2*reach));
                        return;
                    }
                    L=Math.Max(x-distance,Math.Min(sx<x ? x-1 : x,tx));
                    width=checked((ushort)(Math.Min(x+distance,Math.Max(sx>x ? x+1 : x,tx))-L));
                    T=Math.Max(y-distance,Math.Min(sy<y ? y-1 : y,ty));
                    height=checked((ushort)(Math.Min(y+distance,Math.Max(sy>y ? y+1 : y,ty))-T));
                }

                internal readonly bool Separate(in TravelBox other,int gap)
                {
                    // Each positive integer separation d bounds both raw and
                    // rounded relative endpoints. Reflect the axis so a,b >= d.
                    // a-d is exact (integer d lies on a's binary64 grid and
                    // subtraction only shrinks it). Thus even for a long sweep
                    // rounded a-b <= a-d. Multiplying by a clamped t cannot
                    // increase that upper bound. The projected gap stays >= d.
                    long dx=Math.Max((long)L-other.R,(long)other.L-R);
                    if(dx>=gap) return true;
                    long dy=Math.Max((long)T-other.B,(long)other.T-B);
                    if(dy>=gap) return true;
                    if(dx<=0 || dy<=0) return false;
                    // Strict overlap permits contact. Both components are
                    // below an int gap. Require an exact binary64 sum too.
                    long squared=dx*dx+dy*dy;
                    return squared<=(1L<<53) && squared>=(long)gap*gap;
                }

                internal readonly bool Contains(double x,double y) => x>=L && x<=R && y>=T && y<=B;
                internal readonly bool Covers(Hull kind,bool moves,double x,double y) =>
                    Kind==kind && CoversPose(moves,x,y);
                internal readonly bool CoversPose(bool moves,double x,double y) =>
                    Mobile==moves && (!moves || Contains(x,y));
            }

            private readonly PhaseColumn<TravelBox> routes=new(ColumnUse.Movement);
            // A singleton stays inside the existing 16-byte box. A rank
            // too high to encode follows the same path as a longer list.
            // Wider neighborhoods get at most 32 bytes per rank, allocated
            // by occupied roster word after observed demand. Never truncate
            // contacts. Revisit this storage budget with overflow counters.
            private const int NeighborSlots=32/sizeof(int), PageRanks=8*sizeof(uint);
            private const ushort Empty=1,Overflow=2,Pending=3,ListStart=4,Single=ListStart+NeighborSlots;
            private readonly PhaseColumn<int> pages=new(ColumnUse.Movement),neighbors=new(ColumnUse.Movement);
            private int allocatedPages,requestedPages;
            private readonly PhaseColumn<uint> edits=new(ColumnUse.Movement,bits:true);
            private readonly PhaseColumn<int> dirtyWords=new(ColumnUse.Movement);
            private int editWords,touchedCount;
            private bool allChanged,routesSealed;
            private RidgeMap? routeMap;
            private int marchCount,routePitch;
            private ulong routeRoster;
            internal ulong RouteGeneration { get; private set; }
            private bool borrowed;

            // The serial travel writer can publish proof flags and movement
            // deltas. Its borrowed prefix cannot be replaced until release.
            private void RequireUnborrowed()
            {
                if(borrowed) throw new InvalidOperationException("Travel cut is in use.");
            }

            private bool PrepareMarch(Duel game,int moving)
            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                TrafficWork=default;
#endif
                int n=game.units.Count;
                bool same=routesSealed && marchCount==n && routeRoster==game.units.MembershipVersion &&
                    routeMap==game.CurrentPassages && routeMap!.Scale==game.Scale && routePitch==Pitch;
                // A failed gather must leave no partially rebuilt index.
                RouteGeneration=checked(RouteGeneration+1);
                routesSealed=false;
                if(moving<MinRoster)
                {
                    marchCount=editWords=touchedCount=allocatedPages=requestedPages=0;
                    routeMap=null;
                    return false;
                }
                ReserveRoutes(game,n,same);
                int words=CandidateWords(checked(width*height));
                var changed=edits.Reserve(game,words,same ? words : 0);
                dirtyWords.Reserve(game,words,same ? touchedCount : 0);
                if(!same)
                {
                    changed.Clear();
                    touchedCount=0;
                    allChanged=false;
                }
                editWords=words;
                routeMap=game.CurrentPassages;
                routeRoster=game.units.MembershipVersion;
                marchCount=n;
                routePitch=Pitch;
                return same;
            }

            private void ReserveRoutes(Duel game,int n,bool same)
            {
                RequireUnborrowed();
                // A count change invalidates every proof. Grow geometrically
                // as reinforcements arrive, without copying obsolete rows.
                int capacity=routes.Length<n ? Math.Max(n,Math.Min(RidgeCapacity.Contacts,routes.Length*2)) : n;
                routes.Reserve(game,capacity,same ? n : 0);
                int words=CandidateWords(n);
                var offsets=pages.Reserve(game,CandidateWords(capacity),same ? words : 0).Slice(0,words);
                if(!same)
                {
                    offsets.Clear();
                    allocatedPages=requestedPages=0;
                }
                if(requestedPages==0) return;
                int demand=checked((allocatedPages+requestedPages)*PageRanks);
                int retained=neighbors.Length/NeighborSlots;
                int slots=demand>retained ? Math.Max(demand,Math.Min(checked(words*PageRanks),checked(retained*2))) : demand;
                neighbors.Reserve(game,checked(slots*NeighborSlots),checked(allocatedPages*PageRanks*NeighborSlots));
                foreach(ref int page in offsets)
                    if(page<0) page=++allocatedPages;
                requestedPages=0;
            }

            private static int NeighborOffset(int page,int slot) =>
                checked(((page-1)*PageRanks+(slot&31))*NeighborSlots);

            private Span<int> NeighborRow(int slot)
            {
                int page=pages[slot>>5];
                if(page<=0) return default;
                return neighbors.Span.Slice(NeighborOffset(page,slot),NeighborSlots);
            }

            // Old and new padded extents invalidate both departed neighbors
            // and newcomers absent from the previous lists.
            private void MarkChangedRoute(in TravelBox box)
            {
                if(!box.Mobile || RidgeStats.Marine(box.Kind)) return;
                int r=Pad(routeMap!.Scale,box.Kind);
                Touch(Column(box.L-r),Row(box.T-r),Column(box.R+r),Row(box.B+r));
            }

            // Limit cell visits even on map-wide moves. Use the coarse
            // tier's maximum fine-cell coverage for the dense fallback.
            private const int MaxDirtyCells=MaxCells<<(2*TierShift);
            private void Touch(int a,int first,int b,int last)
            {
                if(allChanged) return;
                if((long)(b-a+1)*(last-first+1)>MaxDirtyCells) { allChanged=true; return; }
                var changed=edits.Span;
                for(int y=first;y<=last;y++)
                for(int x=a;x<=b;x++)
                {
                    int cell=y*width+x,word=cell>>5;
                    if(changed[word]==0) dirtyWords[touchedCount++]=word;
                    changed[word]|=1u<<(cell&31);
                }
            }

            // After sealing, invalidate ranks in touched cells once. Reuse
            // the grid's deduplication and include coarse or wide blockers.
            private void InvalidateNeighbors()
            {
                if(touchedCount==0 && !allChanged) return;
                var cells=edits.Span;
                var dirty=dirtyWords.Span.Slice(0,touchedCount);
                var rows=Selection();
                rows.Slice(0,roots==0 ? summary : roots).Clear();
                foreach(int word in dirty)
                {
                    uint bits=cells[word];
                    cells[word]=0;
                    if(allChanged) continue;
                    while(bits!=0)
                    {
                        int cell=(word<<5)+RidgeBits.TakeBit(ref bits);
                        int y=cell/width,x=cell-y*width;
                        ReadCells(rows,heads,width,x,y,x,y);
                        if(hasCoarse)
                            ReadCells(rows,coarse,coarseWidth,x>>TierShift,y>>TierShift,x>>TierShift,y>>TierShift);
                    }
                }
                foreach(var large in wide.Span.Slice(0,wideCount))
                    Include(rows,large.Index>>5,1u<<(large.Index&31));
                var scan=new CandidateRows(allChanged ? default : rows,marchCount+Passengers);
                for(int i=scan.Next();i>=0 && i<marchCount;i=scan.Next())
                {
                    ref var box=ref routes[i];
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    if(box.Traffic!=0) ++TrafficWork.Invalidated;
#endif
                    box.Traffic=0;
                }
                touchedCount=0;
                allChanged=false;
            }

            // During ordered travel, even a same-cell escape invalidates
            // overlapping pending and active proofs before the next read.
            private bool EscapedNear(in TravelBox box)
            {
                if(allChanged) return true;
                if(touchedCount==0) return false;
                int r=Pad(routeMap!.Scale,box.Kind);
                int a=Column(box.L-r),b=Column(box.R+r),first=Row(box.T-r),last=Row(box.B+r);
                if((long)(b-a+1)*(last-first+1)>MaxDirtyCells) return true;
                var cells=edits.Span;
                for(int y=first;y<=last;y++)
                for(int x=a;x<=b;x++)
                {
                    int cell=y*width+x;
                    if((cells[cell>>5]&(1u<<(cell&31)))!=0) return true;
                }
                return false;
            }

            internal bool OnRoute(int index,Hull kind,(double X,double Y) from,double x,double y,
                in GroundRanks ranks=default) =>
                routesSealed && !RidgeStats.Marine(kind) && ranks.Covers(this,index,kind,from,x,y);

            internal bool OpenGround(int index)
            {
                ref var box=ref routes[index];
                if(box.Terrain==Clearance.Unknown)
                    box.Terrain=routeMap!.OpenTravel(box.Kind,box.L,box.T,box.R,box.B) ? Clearance.Clear : Clearance.Check;
                return box.Terrain==Clearance.Clear;
            }

            private static ushort Singleton(int rank) => (uint)rank<=ushort.MaxValue-Single ?
                (ushort)(Single+rank) : Pending;

            // Workers own disjoint, already invalid slots. A failed join,
            // cancelled step or changed route cannot publish a partial list.
            private ushort GatherNeighbors(Span<uint> rows,int slot,out int visited)
            {
                // Worker lanes must never publish or read deferred cells.
                if(pendingCells) throw new InvalidOperationException("Unindexed travel proposal.");
                ref readonly var box=ref routes[slot];
                var scale=routeMap!.Scale;
                int r=Pad(scale,box.Kind);
                Query(rows,box.L-r,box.T-r,box.R+r,box.B+r);
                RemoveRank(rows,slot);
                var scan=new CandidateRows(rows,marchCount+Passengers,OtherMedium(false));
                var ranks=NeighborRow(slot);
                int count=0,first=-1;
                visited=0;
                for(int i=scan.Next();i>=0 && i<marchCount;i=scan.Next())
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    ++visited;
#endif
                    ref readonly var other=ref routes[i];
                    if(box.Separate(in other,scale.Gap(box.Kind,other.Kind))) continue;
                    if(count==NeighborSlots) return Overflow;
                    if(count==0) first=i;
                    else if(!ranks.IsEmpty) ranks[count]=i;
                    ++count;
                }
                if(count==0) return Empty;
                if(count==1)
                {
                    ushort single=Singleton(first);
                    if(single!=Pending) return single;
                }
                if(ranks.IsEmpty) return Pending;
                ranks[0]=first;
                return (ushort)(ListStart+count-1);
            }

            private void PublishNeighbors(int slot,ushort traffic)
            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                ++TrafficWork.Published;
#endif
                if(traffic==Pending && pages[slot>>5]==0)
                {
                    pages[slot>>5]=-1;
                    ++requestedPages;
                }
                ref var box=ref routes[slot];
                box.Traffic=traffic;
                box.Deferred=false;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                box.Fresh=true;
#endif
            }

#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            internal void UseNeighborhood(bool fresh,bool populated)
            {
                ++TrafficWork.Used;
                if(!fresh)
                {
                    ++TrafficWork.Reused;
                    if(populated) ++TrafficWork.ReusedPopulated;
                }
            }
#endif

            private static bool Complete(ushort traffic) =>
                traffic!=0 && traffic!=Overflow && traffic!=Pending;

            // Direct marches can build on the ordered writer. Pending wider
            // lists use exact queries until the next writer-side reservation.
            // Resolve the status before borrowing the neighbor span. A zero
            // result always requests the live scan, including an escaped rank
            // without a usable frozen list. Empty is a positive proof.
            internal ushort Neighborhood(int slot,ushort preview,in GroundRanks ground,out bool supplement,
                bool near=false,bool masked=false)
            {
                ref readonly var box=ref ground.Read(this,slot);
                if(masked)
                {
                    // Selection is still borrowed by this mover. Never gather
                    // into it. Merge a complete list with live escapes, even
                    // when the tangent will need a different cell window.
                    ushort saved=preview!=0 ? preview : box.Traffic;
                    supplement=Complete(saved);
                    return supplement ? saved : (ushort)0;
                }
                supplement=preview!=0 || near || EscapedNear(box);
                if(supplement)
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    ++TrafficWork.EscapeQueries;
#endif
                    // Every unchanged trajectory is still covered. A full
                    // list from the cut can narrow the live grid to those
                    // that departed, even when it cannot be published.
                    ushort frozen=preview!=0 ? preview : box.Traffic;
                    if(!Complete(frozen))
                    {
                        supplement=false;
                        return 0;
                    }
                }
                else if(box.Traffic==0)
                {
                    if(pendingCells) PublishCells();
                    ushort result=GatherNeighbors(Selection(),slot,out int visited);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    ++TrafficWork.Ordered;
                    TrafficWork.Gathered+=visited;
                    if(result==Overflow) ++TrafficWork.Overflow;
#endif
                    PublishNeighbors(slot,result);
                }
                ushort traffic=preview!=0 ? preview : box.Traffic;
                if(traffic==Overflow || traffic==Pending)
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    if(traffic==Overflow) ++TrafficWork.OverflowQueries;
                    else ++TrafficWork.PendingQueries;
#endif
                    return 0;
                }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                if(supplement)
                {
                    ++TrafficWork.EscapeFiltered;
                    if(preview!=0) ++TrafficWork.EscapePrepared;
                    if(traffic!=Empty) ++TrafficWork.EscapePopulated;
                }
                else UseNeighborhood(box.Fresh,traffic!=Empty);
#endif
                return traffic;
            }

            // Only a complete, unchanged travel cut can omit the index.
            // The frozen boxes already include every position covered by a
            // prior stride. Index that same cut before any live delta, even
            // one that never crosses a cell boundary.
            private bool pendingCells;

            private void MarkTravel(int slot,in TravelBox box,ref Span<Link> entries,ref CellHeads.Writer fine)
            {
                int r=Pad(routeMap!.Scale,box.Kind);
                Mark(slot,Column(box.L-r),Row(box.T-r),Column(box.R+r),Row(box.B+r),ref entries,ref fine);
            }

            private void MarkPrefix(ReadOnlySpan<TravelBox> boxes,ref Span<Link> entries,ref CellHeads.Writer fine)
            {
                for(int i=0;i<boxes.Length;i++)
                    if(boxes[i].Mobile) MarkTravel(i,in boxes[i],ref entries,ref fine);
            }

            private void PublishCells()
            {
                if(!routesSealed) throw new InvalidOperationException("Unsealed travel cells.");
                routesSealed=false;
                try
                {
                    var entries=links.Span;
                    var fine=new CellHeads.Writer(heads);
                    MarkPrefix(routes.Span.Slice(0,marchCount),ref entries,ref fine);
                    SealRanges();
                    pendingCells=false;
                    routesSealed=true;
                }
                catch
                {
                    // An aborted writer cannot expose a partial index or
                    // reuse those proofs on the next capture.
                    revision=-1;
                    throw;
                }
            }

            partial void CountBuild(RidgePhase phase);

            internal void Build(Duel game,RidgePhase phase,int moving=0,MarchBatch? cut=null)
            {
                RequireUnborrowed();
                bool travel = phase == RidgePhase.Travel;
                if(cut!=null)
                {
                    if(!travel) throw new InvalidOperationException("Travel membership supplied outside travel.");
                    cut.CheckCut(game);
                }
                CountBuild(phase);
                passengers.Clear();
                if(travel)
                    foreach(var room in game.quarters)
                        if(RampPassenger(room) is Unit rider) passengers.Add(rider);
                // A valid match counts field and housed actors together.
                // If an oversized fixture breaks this, scan every blocker.
                int count=game.units.Count+passengers.Count;
                if(!FitsCandidateGrid(count)) { revision=-1; return; }
                Reset(game,travel,count,combat:!travel);
                if(!travel) StampFiringRows(game);
                bool reuse=travel && PrepareMarch(game,moving);
                if(!travel)
                {
                    EnsurePositions(game,count);
                    targets.Reserve(game,targets.Length<count ? sensorX.Length : count);
                    int words=CandidateWords(count);
                    pointTargets.Reserve(game,pointTargets.Length<words ? CandidateWords(sensorX.Length) : words)
                        .Slice(0,words).Clear();
                }
                bool observe=!travel && BeginExpiry(game);
                int fastest=0;
                PreparedGuns=FiringParts=0;
                // Travel excludes the other medium. Combat and observation
                // resolve independent participant grants from the same rows.
                if(travel)
                {
                    ResetMasks(marchCount==0 ? 2 : 3);
                    if(marchCount!=0) EscapeMask.Fill(uint.MaxValue);
                }
                else BeginOwnerMasks(game);
                // Engineering observes the passages after every volley.
                // Capture its initial sensor keys while the combat writer
                // already owns each live actor. Never lend travel rows, a
                // private audience or a partially gathered index.
                bool eyes=phase==RidgePhase.Combat && game.Phase==phase && game.candidates==this &&
                    Sensors && game.Config.Fog;
                var profiles=eyes ? BeginOrigins(game,null) : default;
                var classifications=targets.Span;
                var points=pointTargets.Span;
                // Both insertion paths update this borrow if the pool grows.
                // No link span survives the ordered build.
                var fine=new CellHeads.Writer(heads);
                var combatLinks=travel ? default : links.Span;
                var hot=game.units.Hot;
                var firing=travel ? default : new FiringColumns(hot);
                var speeds=travel && cut==null ? hot.Speed : default;
                var positionsX=travel && cut==null ? hot.X : default;
                var positionsY=travel && cut==null ? hot.Y : default;
                ReadOnlySpan<(double X,double Y)> origins=cut==null ? default : cut.Start;
                ReadOnlySpan<uint> sea=cut==null ? default : cut.Sea;
                ReadOnlySpan<uint> land=cut==null ? default : cut.Land;
                if(cut!=null)
                {
                    // Exclusions outlive this gather through the ordered
                    // pass. Passenger ranks follow the final field bit.
                    sea.CopyTo(excluded.Span);
                    land.CopyTo(excluded.Span.Slice(Words-summary));
                }
                var boxes=travel ? routes.Span.Slice(0,marchCount) : default;
                bool defer=reuse && cut!=null && Passengers==0 && touchedCount==0 && !allChanged;
                ReadOnlySpan<int> proposals=defer ? cut!.Slots.Slice(0,marchCount) : default;
                var travelLinks=travel ? links.Span : default;
                int horizon=Math.Min(Pitch,ushort.MaxValue)/2;
                for (int i=0; i<game.units.Count; ++i)
                {
                    if (!travel)
                    {
                        var actor=game.units[i];
                        // One rounded pose supplies membership, firing,
                        // motion bounds and any disclosure during the volley.
                        IndexOrigin(actor,i,true);
                        if(eyes) GatherSensor(game,actor,i,originTraits[i].Eligible,profiles);
                        int x=sensorX[i],y=sensorY[i];
                        if (observe)
                        {
                            ObserveMotion(actor,i,x,y);
                            fastest=Math.Max(fastest,actor.Speed);
                        }
                        var classification=FiringClass(game,actor,i,in firing);
                        classifications[i]=classification;
                        if((classification&AimClass.PreparedGun)!=0) PreparedGuns++;
                        // A classified point has zero broad-phase radius.
                        // Its rounded centre selects one clamped fine cell.
                        if((classification&AimClass.Point)!=0)
                        {
                            int word=i>>5;
                            uint bit=1u<<(i&31);
                            points[word]|=bit;
                            MarkCell(ref fine,Row(y)*width+Column(x),word,bit,ref combatLinks);
                            PointCell(i);
                            continue;
                        }
                        if(classification!=AimClass.Dead) FiringParts+=RidgeBody.FiringParts(actor.Kind);
                        int bound=RidgeBody.Bound(actor.Kind,game.Scale);
                        Mark(i,Column(x-bound),Row(y-bound),Column(x+bound),Row(y+bound),ref combatLinks,ref fine);
                        continue;
                    }
                    // Membership binds each rank to one immutable hull. Read
                    // the actor and its current goal only to replace a box.
                    int row=cut==null ? hot.RosterRow(i) : 0;
                    bool mobile=cut==null ? speeds[row]>0 : ((sea[i>>5]|land[i>>5])&(1u<<(i&31)))!=0;
                    var (sx,sy)=cut==null ? (positionsX[row],positionsY[row]) : origins[i];
                    if(boxes.IsEmpty)
                    {
                        if(!mobile) continue;
                        var kind=hot.At(cut==null ? row : hot.RosterRow(i)).Kind;
                        if(cut==null) Exclude(RidgeStats.Marine(kind) ? 0 : 1,i);
                        int r=Pad(game.Scale,kind);
                        Mark(i,Column(sx-r),Row(sy-r),Column(sx+r),Row(sy+r),ref travelLinks,ref fine);
                        continue;
                    }
                    ref var box=ref boxes[i];
                    bool keep=reuse && box.CoversPose(mobile,sx,sy);
                    // When an escape already invalidates the neighborhood,
                    // recenter a passing member near its limit on the same
                    // cut. A quiet neighborhood keeps its full cached life.
                    if(keep && (touchedCount!=0 || allChanged) && box.Turning &&
                        !box.CoversTurn(sx,sy,hot.Speed[cut==null ? row : hot.RosterRow(i)]) && EscapedNear(box))
                        keep=false;
                    if(!keep)
                    {
                        if(reuse) MarkChangedRoute(box);
                        var unit=hot.At(cut==null ? row : hot.RosterRow(i));
                        box=new TravelBox(unit,horizon,mobile,sx,sy);
                        if(reuse)
                        {
                            MarkChangedRoute(box);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                            ++TrafficWork.Changed;
#endif
                        }
                    }
                    else
                    {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        box.Fresh=false;
#endif
                        if(box.Traffic==Pending) box.Traffic=0;
                    }
                    if(defer)
                    {
                        // Positive slots are exactly the worker proposals.
                        // Recreate a skipped prefix before invalidation or
                        // a possible gather. Include every idle blocker.
                        if(keep && (box.Traffic!=0 || box.Deferred || proposals[i]<=0)) continue;
                        MarkPrefix(boxes.Slice(0,i),ref travelLinks,ref fine);
                        defer=false;
                    }
                    if(!mobile) continue;
                    if(cut==null) Exclude(RidgeStats.Marine(box.Kind) ? 0 : 1,i);
                    MarkTravel(i,in box,ref travelLinks,ref fine);
                }
                // Ramp walkers are considered after every field actor in
                // shelter order. They can only block ground movement.
                for(int j=0;j<passengers.Count;j++)
                {
                    int i=game.units.Count+j;
                    var rider=passengers[j];
                    int r=Pad(game.Scale,rider.Kind);
                    Exclude(1,i);
                    Mark(i,Column(rider.X-r),Row(rider.Y-r),Column(rider.X+r),Row(rider.Y+r),ref travelLinks,ref fine);
                }
                pendingCells=defer;
                if(!travel) FinishOwnerMasks(game);
                SealRanges();
                if(travel && marchCount!=0)
                {
                    InvalidateNeighbors();
                    routesSealed=true;
                }
                if (observe) step=(fastest+Rate-1)/Rate+1;
                if(eyes)
                {
                    SealOrigins(game);
                    RememberSensors(game);
                }
                if(!travel && game.candidates==this) sharedLayout=FiringInputs.Layout;
                pass = phase;
                revision = game.Revision;
            }

            // The broad phase omits teammates, neutrals and inactive owners.
            // Reach, detection and damage eligibility remain live per shot.
            internal ReadOnlySpan<uint> ExcludeNonHostile(int seat) => Exclusions(seat,OwnerRows.NonHostile);

            // Standing orders warn on every other seat, even an ally.
            // The unmerged row contains exactly this owner's slots.
            internal ReadOnlySpan<uint> ExcludeOwner(int seat) => Exclusions(seat,OwnerRows.Own);

            internal ReadOnlySpan<uint> OtherMedium(bool sea) =>
                excluded.Span.Slice(sea ? Words-summary : 0,Words-summary);

            // Reuse the owner mask column after pursuit. In the third row
            // a cleared bit admits an escaped ground rank, regardless of
            // seat or sight. This row lives only for this ordered pass.
            private Span<uint> EscapeMask => excluded.Span.Slice(2*(Words-summary),Words-summary);
            internal ReadOnlySpan<uint> Unescaped => EscapeMask;

            partial void PointCell(int slot);

            private const int MaxCells=16;
            private void Mark(int index,int a,int first,int b,int last)
            {
                var entries=links.Span;
                var fine=new CellHeads.Writer(heads);
                Mark(index,a,first,b,last,ref entries,ref fine);
            }

            private void Mark(int index,int a,int first,int b,int last,ref Span<Link> entries,ref CellHeads.Writer fine)
            {
                // A tier covers the whole padded rectangle, including at
                // coarse boundaries. Only exceptional long sweeps spill.
                if ((b-a+1)*(last-first+1)>MaxCells)
                {
                    int ca=a>>TierShift,cf=first>>TierShift,cb=b>>TierShift,cl=last>>TierShift;
                    // A map-spanning sweep has no locality along that axis.
                    // Keep the exact rows instead of widening a narrow strip.
                    if((cb-ca+1)*(cl-cf+1)>MaxCells || b-a==width-1 || last-first==height-1)
                    {
                        if(wideCount==wide.Length) wide.Reserve(owner,Math.Max(1,wideCount*2),wideCount);
                        wide[wideCount++]=(index,a,first,b,last);
                        return;
                    }
                    if(!hasCoarse)
                    {
                        coarseWidth=((width-1)>>TierShift)+1;
                        int coarseHeight=((height-1)>>TierShift)+1;
                        coarse.Reset(owner,coarseWidth*coarseHeight);
                        hasCoarse=true;
                    }
                    var large=new CellHeads.Writer(coarse);
                    FillCells(index,ca,cf,cb,cl,coarseWidth,ref large,ref entries);
                    return;
                }
                FillCells(index,a,first,b,last,width,ref fine,ref entries);
            }

            private void FillCells(int index,int a,int first,int b,int last,int stride,
                ref CellHeads.Writer cells,ref Span<Link> entries)
            {
                int word=index>>5;
                uint bit=1u<<(index&31);
                for (int y=first;y<=last;++y)
                for (int x=a;x<=b;++x)
                    MarkCell(ref cells,y*stride+x,word,bit,ref entries);
            }

            private void MarkCell(ref CellHeads.Writer cells,int cell,int word,uint bit,ref Span<Link> entries)
            {
                int head=cells[cell];
                if(head!=0 && entries[head-1].Word==word)
                {
                    entries[head-1].Bits|=bit;
                    return;
                }
                // Occupied words can just outgrow a power of two.
                // Keep geometric growth without doubling the retained pool.
                if(used==entries.Length)
                    entries=links.Reserve(owner,Math.Max(MaxCells,used+used/2),used);
                entries[used]=new Link { Next=head,Word=word,Bits=bit };
                cells[cell]=++used;
            }

            // Later movers test the entire relative segment. Keep the old
            // cells through the pass and add the swept rectangle immediately.
            internal void Moved(Duel game,int index,Hull kind,double x,double y,double mx,double my,
                in GroundRanks ranks,bool covered=false)
            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                ++TrafficWork.Moved;
#endif
                if(covered || routesSealed && ranks.Read(this,index).Contains(mx,my)) return;
                if(pendingCells) PublishCells();
                ReopenOrigins();
                int r=Pad(game.Scale,kind);
                int a=Column(Math.Min(x,mx)-r), b=Column(Math.Max(x,mx)+r);
                int first=Row(Math.Min(y,my)-r), last=Row(Math.Max(y,my)+r);
                if(routesSealed && !RidgeStats.Marine(kind))
                {
                    // Invalidate even when the entire sweep fits in one
                    // existing cell. Padded boxes may have been disjoint.
                    EscapeMask[index>>5]&=~(1u<<(index&31));
                    Touch(a,first,b,last);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    ++TrafficWork.Escaped;
#endif
                }
                if (a==Column(x-r) && b==Column(x+r) && first==Row(y-r) && last==Row(y+r)) return;
                Mark(index,a,first,b,last);
            }

            // Pursuit owns the same cells before travel. Mark assigned
            // endpoints and current centres. Pursuit can change reservations
            // but cannot move a body. Mark positions once and append only
            // changed targets. Exact tests discard obsolete bookings.
            internal void BuildBookings(Duel game)
            {
                Reset(game,true);
                for(int i=0;i<game.units.Count;i++) AddBooking(game,i,includePosition:true);
                SealRanges();
            }

            internal void Book(Duel game,int index)
            {
                ReopenOrigins();
                AddBooking(game,index);
            }

            private void AddBooking(Duel game,int index,bool includePosition=false)
            {
                var u=game.units[index];
                if(!RidgeStats.Mobile(u.Kind)) return;
                int r=Pad(game.Scale,u.Kind);
                double x=u.TargetX,y=u.TargetY;
                Mark(index,Column(x-r),Row(y-r),Column(x+r),Row(y+r));
                if(includePosition && (u.MapX!=x || u.MapY!=y))
                {
                    x=u.MapX;
                    y=u.MapY;
                    Mark(index,Column(x-r),Row(y-r),Column(x+r),Row(y+r));
                }
            }

            // One ordered mover can try the forward sweep and both tangents.
            // The mask borrows Selection only between those probes. No search,
            // movement, callback or other grid writer can intervene there.
            internal ref struct SweepMask
            {
                internal readonly double Reach;
                internal readonly ushort Preview;
                // The writer has already found an escape beside an
                // existing empty list. Keep the live merge on this leg.
                internal readonly bool Near;
                internal bool Last;
                internal (int L,int T,int R,int B)? Cells;
                internal SweepMask(double step,ushort preview=0,bool near=false)
                {
                    Near=near;
                    Preview=preview;
                    Last=false;
                    Reach=step+1; // cover rounding on a tangent at full speed
                    Cells=null;
                }
            }

            internal void Obstructions(Span<uint> rows,Duel game,Unit u,double x,double y,bool sweep)
            {
                var from=sweep ? (u.X,u.Y) : (x,y);
                Query(rows,ObstructionBounds(game,u.Kind,from,x,y,sweep));
            }

            private (int L,int T,int R,int B) ObstructionBounds(Duel game,Hull kind,
                (double X,double Y) from,double x,double y,bool sweep)
            {
                int r=Pad(game.Scale,kind);
                return Bounds(sweep ? Math.Min(x,from.X)-r : x-r,sweep ? Math.Min(y,from.Y)-r : y-r,
                    sweep ? Math.Max(x,from.X)+r : x+r,sweep ? Math.Max(y,from.Y)+r : y+r);
            }

            internal bool Obstructions(Span<uint> rows,Duel game,Unit mover,(double X,double Y) from,
                double x,double y,bool sweep,ref SweepMask mask)
            {
                var cells=ObstructionBounds(game,mover.Kind,from,x,y,sweep);
                if(mask.Reach>0 && Math.Abs(x-from.X)<=mask.Reach && Math.Abs(y-from.Y)<=mask.Reach)
                {
                    if(mask.Cells==cells) return true;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    if(mask.Cells!=null) ++TrafficWork.MaskChanges;
#endif
                    mask.Cells=cells;
                }
                else mask.Cells=null;
                Query(rows,cells);
                // The forward step and both tangents have the same mover.
                // Remove it once per fresh query, including overlong probes.
                // Never confuse a packed row or a detached guest with a rank.
                var hot=game.units.Hot;
                if(mover.Key.Owner==hot) RemoveRank(rows,hot.Rank(mover.Row));
                return false;
            }

            // Clearing a leaf does not change iteration order. Its summary
            // may still ask the next probe to inspect a now empty word.
            private void RemoveRank(Span<uint> rows,int rank) =>
                rows[summary+(rank>>5)]&=~(1u<<(rank&31));

            internal void Clip(Span<uint> rows,int i)
            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                // A frozen rank may lie outside this step's selection.
                // The grid clears only the top level between queries.
                // Require the full active path before charging a removal.
                ++TrafficWork.ClipRequests;
                int word=i>>5,group=word>>5;
                if((roots==0 || (rows[group>>5]&(1u<<(group&31)))!=0) &&
                    (rows[roots+group]&(1u<<(word&31)))!=0 &&
                    (rows[summary+word]&(1u<<(i&31)))!=0) ++TrafficWork.Clipped;
#endif
                RemoveRank(rows,i);
            }

            // Each waiting body already covers its own pad. Adding the
            // mover's pad covers the extra clearance of every large or
            // resized pair. The live test still decides visibility and gap.
            internal void Detours(Span<uint> rows,Duel game,Unit u,int dx,int dy)
            {
                int pad=Pad(game.Scale,u.Kind);
                Query(rows,u.X-dx-pad,u.Y-dy-pad,u.X+dx+pad,u.Y+dy+pad);
            }

            internal void Targets(Span<uint> rows,int x,int y,int search,ReadOnlySpan<uint> omit=default) =>
                Query(rows,Bounds((double)x-search,(double)y-search,(double)x+search,(double)y+search),omit);

            // Clear only the outermost level. First touch overwrites stale
            // summary and data words, later links merge into the same rows.
            private void Include(Span<uint> rows,int word,uint bits)
            {
                int group=word>>5;
                ref uint present=ref rows[roots+group];
                if(roots!=0)
                {
                    ref uint root=ref rows[group>>5];
                    uint mark=1u<<(group&31);
                    if((root&mark)==0)
                    {
                        root|=mark;
                        present=0;
                    }
                }
                uint bit=1u<<(word&31);
                ref uint value=ref rows[summary+word];
                value=(present&bit)==0 ? bits : value|bits;
                present|=bit;
            }

            private (int L,int T,int R,int B) Bounds(double x0,double y0,double x1,double y1) =>
                (Column(x0),Row(y0),Column(x1),Row(y1));

            private void Query(Span<uint> rows,double x0,double y0,double x1,double y1) =>
                Query(rows,Bounds(x0,y0,x1,y1));

            private void Query(Span<uint> rows,(int L,int T,int R,int B) cells,ReadOnlySpan<uint> omit=default)
            {
                if(pendingCells) PublishCells();
                rows.Slice(0,roots==0 ? summary : roots).Clear();
                var (a,first,b,last)=cells;
                ReadCells(rows,heads,width,a,first,b,last,omit);
                if(hasCoarse)
                    ReadCells(rows,coarse,coarseWidth,a>>TierShift,first>>TierShift,b>>TierShift,last>>TierShift,omit);
                if (wideCount==0) return;
                foreach (var box in wide.Span.Slice(0,wideCount))
                    if (box.Left<=b && box.Right>=a && box.Top<=last && box.Bottom>=first)
                        IncludeTarget(rows,box.Index>>5,1u<<(box.Index&31),omit);
            }

            // Prefix each cell by its number of occupied words. Reuse Next
            // for the destination permutation, encoding each end with ~.
            // No second occupant pool or per-cell cursor array is retained.
            private void Prefix(CellHeads cells,int length,ref int offset)
            {
                var writer=new CellHeads.Writer(cells);
                var entries=links.Span;
                for(int i=0;i<length;i++)
                {
                    int head=writer[i];
                    if(head==0) continue;
                    writer[i]=offset+1;
                    while(head!=0)
                    {
                        ref int next=ref entries[head-1].Next;
                        head=next;
                        next=head==0 ? ~offset : offset;
                        ++offset;
                    }
                }
            }

            private void SealRanges()
            {
                if(used==0) return;
                int count=0;
                Prefix(heads,width*height,ref count);
                if(hasCoarse) Prefix(coarse,coarseWidth*(((height-1)>>TierShift)+1),ref count);
                if(count!=used) throw new InvalidOperationException("Incomplete spatial index");
                // Each swap fixes a destination permanently. Keep the
                // original word order for local sight hints. CandidateRows
                // still merges duplicates and visits actors in roster order.
                var entries=links.Span;
                int first=0;
                for(int i=0;i<used;i++)
                {
                    while(true)
                    {
                        int dest=entries[i].Next;
                        if(dest<0) dest=~dest;
                        if(dest==i) break;
                        (entries[dest],entries[i])=(entries[i],entries[dest]);
                    }
                    if(entries[i].Next>=0) continue;
                    entries[first].Next=-(i+1);
                    first=i+1;
                }
            }

            private static ReadOnlySpan<Link> Range(ReadOnlySpan<Link> entries,ref int head)
            {
                int first=head-1;
                int next=entries[first].Next;
                head=Math.Max(0,next);
                return entries.Slice(first,next<0 ? -next-first : 1);
            }

            // Removing the same owners from every link commutes with the
            // union across cells. Skip empty writes to both summary levels.
            // Keep occupied hostile cells even for later range misses.
            private void IncludeTarget(Span<uint> rows,int word,uint bits,ReadOnlySpan<uint> omit)
            {
                if(!omit.IsEmpty)
                {
                    uint kept=bits&~omit[word];
                    CountAimMerge(bits,kept);
                    if(kept==0) return;
                    bits=kept;
                }
                Include(rows,word,bits);
            }

            private void ReadCells(Span<uint> rows,CellHeads cells,int stride,int a,int first,int b,int last,
                ReadOnlySpan<uint> omit=default)
            {
                CountTargetWork((b-a+1)*(last-first+1),0);
                ReadOnlySpan<ushort> narrow=cells.Short==null ? default : cells.Short.Span;
                ReadOnlySpan<int> full=cells.Full.Span;
                ReadOnlySpan<Link> entries=links.Span;
                for (int y=first;y<=last;++y)
                for (int x=a;x<=b;++x)
                {
                    int cell=y*stride+x;
                    for (int p=narrow.IsEmpty ? full[cell] : narrow[cell];p!=0;)
                    {
                        var range=Range(entries,ref p);
                        CountTargetWork(0,range.Length);
                        foreach(ref readonly var link in range) IncludeTarget(rows,link.Word,link.Bits,omit);
                    }
                }
            }
        }

        // Borrow the active coordinates once per query. No allocation and
        // no full-width kernel read into spare or previous-roster capacity.
        private readonly ref struct CandidateWindow
        {
            private readonly ReadOnlySpan<int> x,y;
            private readonly ReadOnlySpan<uint> points;
            private readonly RidgeCandidateKernel.Bounds box;
            private readonly bool combat;
            internal readonly RidgeCandidateKernel? Kernel;
            internal CandidateWindow(CandidateGrid grid,int x,int y,int reach,bool combat)
            {
                Kernel=grid.Kernel;
                this.x=grid.X;
                this.y=grid.Y;
                this.combat=combat;
                points=combat ? grid.Points : default;
                box=new RidgeCandidateKernel.Bounds(x,y,reach);
            }

            // A weapon can hit the near face of a body outside the centre
            // bounds. Only a point target is rejectable by centre in combat.
            private uint Test(int word,uint bits) => combat ? bits & points[word] : bits;

            internal bool Eligible(int word,uint bits) =>
                RidgeCandidateKernel.Eligible(x.Length,word,Test(word,bits));

            internal uint Filter(int word,uint bits)
            {
                uint test=Test(word,bits);
                return (bits & ~test) | Kernel!.Select(x,y,word,box,test,combat);
            }

            internal ulong FilterPair(int word,uint bits,int next,uint other)
            {
                ulong active=bits|((ulong)other<<RidgeCandidateKernel.Width);
                ulong test=Test(word,bits)|((ulong)Test(next,other)<<RidgeCandidateKernel.Width);
                return (active&~test)|Kernel!.SelectBatch(x,y,word,next,box,test,combat);
            }

            internal void Consume() => Kernel!.Consume(combat);
        }

        // Visit active words, then actors, in low-bit order regardless of
        // insertion order. Empty rows still select the original full scan.
        private ref struct CandidateRows
        {
            private readonly ReadOnlySpan<uint> rows, excluded;
            private readonly CandidateWindow window;
            private readonly int count, summary, roots;
            private int offset, group, word;
            private uint bits, present, occupied, pendingBits;
            private int pendingWord;
            internal bool OccupiedCells { get; private set; }
            internal CandidateRows(ReadOnlySpan<uint> rows,int count,ReadOnlySpan<uint> excluded=default,
                CandidateWindow window=default)
            {
                this.rows=rows; this.count=count; this.excluded=excluded;
                this.window=window;
                OccupiedCells=false;
                bits=present=occupied=pendingBits=0; offset=group=word=pendingWord=-1;
                summary=CandidateHeader(CandidateWords(count),out roots);
            }
            internal int Next() => rows.IsEmpty ? (++offset<count ? offset : -1) : Selected();

            private uint Included(int index)
            {
                uint value=rows[summary+index];
                return excluded.IsEmpty ? value : value&~excluded[index];
            }

            private int Selected()
            {
                while (bits==0)
                {
                    if(pendingWord>=0)
                    {
                        word=pendingWord;
                        bits=pendingBits;
                        pendingWord=-1;
                        window.Consume();
                        continue;
                    }
                    while (present==0)
                    {
                        if(roots==0)
                        {
                            if (++offset>=summary) return -1;
                            group=offset;
                        }
                        else
                        {
                            while(occupied==0)
                            {
                                if(++offset>=roots) return -1;
                                occupied=rows[offset];
                            }
                            group=(offset<<5)+RidgeBits.TakeBit(ref occupied);
                        }
                        present=rows[roots+group];
                    }
                    word=(group<<5)+RidgeBits.TakeBit(ref present);
                    bits=Included(word);
                    if(bits!=0 && window.Kernel!=null)
                    {
                        // A range miss is not an empty broad phase. Keep
                        // its wake deadline due even for a one-mm miss.
                        OccupiedCells=true;
                        // Pair at most the next occupied word in this
                        // summary. Stop at a sparse or partial word. The
                        // second result never changes the first word's order.
                        if(present!=0 && window.Eligible(word,bits))
                        {
                            uint rest=present;
                            int next;
                            uint other;
                            do
                            {
                                next=(group<<5)+RidgeBits.TakeBit(ref rest);
                                other=Included(next);
                                if(other==0) present=rest;
                            } while(other==0 && rest!=0);
                            if(other!=0 && window.Eligible(next,other))
                            {
                                ulong pair=window.FilterPair(word,bits,next,other);
                                present=rest;
                                bits=(uint)pair;
                                pendingBits=(uint)(pair>>RidgeCandidateKernel.Width);
                                pendingWord=next;
                                continue;
                            }
                        }
                        bits=window.Filter(word,bits);
                    }
                }
                return (word<<5)+RidgeBits.TakeBit(ref bits);
            }
        }

        // A rotated hull, dock or foundation can be seen at its near edge.
        private (int X,int Y,int Rim) SensorBounds(Unit target) =>
            SensorBounds(target.MapX,target.MapY,target.Kind);

        private (int X,int Y,int Rim) SensorBounds(int x,int y,Hull kind) =>
            (x,y,RidgeBody.Bound(kind,Scale));

        // A map observation shares one immutable set of origins. Exact
        // tests recheck the observer. Private reports index only sources
        // authorized by the viewer's sight grants. Rebuild on every
        // pass, including after same-tick edits, deployment and research.
        private bool SeenAfterRedirect(int seat,Unit scout)
        {
            var grid=PrepareSensors(redirect:true);
            return Disclosed(seat,scout,new MapSight(grid,stackalloc uint[grid?.Words ?? 0]));
        }

        private CandidateGrid? PrepareSensors(int? seat=null,bool redirect=false)
        {
            bool eligible=Phase is RidgePhase.Observation or RidgePhase.FinalObservation ||
                // Commands, automatic orders and end checks may ask for a
                // private report too. Rebuild from the current roster unless
                // the live pursuit, travel or combat pass owns the scratch.
                (redirect || Phase is not (RidgePhase.Pursuit or RidgePhase.Travel or RidgePhase.Combat)) &&
                units.Count>=CandidateGrid.MinRoster;
            if (!Config.Fog || !eligible ||
                !FitsCandidateGrid(units.Count) || candidates?.Sensors==false) return null;
            var grid=candidates??=new CandidateGrid();
            if(!redirect || !grid.SharedOrigins(this)) grid.BuildSensors(this,seat);
            else grid.Enroll(this);
            return grid;
        }

        // Each result lasts until the next query on this scratch span.
        // Empty rows select the ordered scan for a short or unindexed field.
        private readonly ref struct MapSight
        {
            internal readonly CandidateGrid? Grid;
            internal readonly Span<uint> Rows;
            internal readonly CandidateWindow Window;
            internal readonly SurveyCost? Cost;
            internal MapSight(CandidateGrid? grid,Span<uint> rows,CandidateWindow window=default,SurveyCost? cost=null)
            {
                Cost=cost;
                Grid=grid;
                Rows=rows;
                Window=window;
            }
            internal MapSight Bounded((int X,int Y,int Rim) point) =>
                Grid==null ? this : new MapSight(Grid,Rows,Grid.SightWindow(point),Cost);
            internal MapSight Near((int X,int Y,int Rim) point)
            {
                Grid?.EvaluateSensor(point,Rows);
                return Bounded(point);
            }
        }

        private readonly struct SensorOrigin
        {
            internal readonly int X,Y;
            internal readonly RidgeAdvance.Sensor Sensor;
            internal int Sight => Sensor.Radius;
            internal SensorOrigin(int x,int y,RidgeAdvance.Sensor sensor) { X=x; Y=y; Sensor=sensor; }
        }

        // Health remains readable after retirement, construction may not.
        private static bool ObserverEligible(Unit o) => ObserverEligible(o,o.Health);
        private static bool ObserverEligible(Unit actor,int health,int? buildTicks=null) =>
            health>0 && (buildTicks??actor.BuildTicks)==0;

        private ref struct ObserverScan
        {
            private readonly Duel game;
            private readonly CandidateGrid? grid;
            private readonly int seat;
            private readonly List<Unit>? team;
            private readonly bool fullDay;
            private readonly SurveyCost? cost;
            private CandidateRows scan;

            internal ObserverScan(Duel game,int seat,MapSight sight,bool fullDay=false,bool personal=false)
            {
                this.game=game;
                this.seat=seat;
                this.fullDay=fullDay;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                cost=sight.Cost??game.RefreshCost;
#else
                cost=sight.Cost;
#endif
                // A live daylight test must not inherit the shorter night horizon.
                // A personal rehearsal must not borrow the team's observers.
                grid=fullDay || personal ? null : sight.Grid;
                // A single source owner can use the ordered seat list. A union
                // must visit the global roster once to preserve exact order.
                team=grid==null && (personal || game.SightMask(seat)==(1<<seat))
                    ? game.units.ForSeat(seat,cost).Actors : null;
                scan=grid==null ? new CandidateRows(default,team?.Count ?? game.units.Count) :
                    new CandidateRows(sight.Rows,game.units.Count,grid.ExcludeObservers(seat),sight.Window);
            }

            internal Unit Observer(int index) => team==null ? game.units[index] : team[index];

            internal bool Next(out SensorOrigin point,out int index)
            {
                while((index=scan.Next())>=0)
                {
                    if(cost!=null) cost.Queries.Candidates++;
                    if(grid!=null)
                    {
                        if(!grid.LiveObserver(game,seat,index)) continue;
                        if(cost!=null) cost.Queries.Probes++;
                        point=grid.Origin(game,index);
#if CROSSING_SPATIAL_SHADOW
                        using(SightReference.Begin())
                        {
                            var live=game.units[index];
                            if(!game.CanSeeThrough(seat,live.Seat) || !ObserverEligible(live) ||
                               point.X!=Round(live.X) || point.Y!=Round(live.Y) || point.Sensor!=game.FieldSensor(live,fullDay))
                                throw new InvalidOperationException($"Stale observer {live.Id} at {game.Tick}.");
                        }
#endif
                        return true;
                    }
                    var o=Observer(index);
                    if(!ObserverEligible(o) || !game.CanSeeThrough(seat,o.Seat)) continue;
                    if(cost!=null) cost.Queries.Probes++;
                    point=new SensorOrigin(o.MapX,o.MapY,game.FieldSensor(o,fullDay,cost));
                    return true;
                }
                point=default;
                return false;
            }
        }

        private static bool FitsCandidateGrid(int count) => (uint)count<=RidgeCapacity.Contacts;

        // Live body queries borrow a complete centre grid, never a seat's
        // filtered observations or a travel index with passenger rows. The
        // caller owns its selection words and rechecks exact live geometry.
        private CandidateGrid? PositionCandidates()
        {
            if(units.Count<CandidateGrid.MinRoster ||
                !FitsCandidateGrid(units.Count) || candidates?.Blockers==false ||
                Phase is RidgePhase.Pursuit or RidgePhase.Travel or RidgePhase.Combat) return null;
            if(sightings?[0] is Sightings known && !known.Pending(this))
                return dependencies.Knowledge!.Grid;
            var grid=candidates??=new CandidateGrid();
            if(!grid.SharedOrigins(this)) grid.BuildSensors(this,null);
            return grid;
        }

        private CandidateGrid? PrepareBookings(CandidateGrid? focus)
        {
            if(units.Count<CandidateGrid.MinRoster || !FitsCandidateGrid(units.Count) ||
                candidates?.Blockers==false) return null;
            // Bookings are mutable until the last pursuit order. Never
            // reset the grid that is still serving live disclosures.
            var grid=focus!=null && focus==candidates ? (focusOrigins??=new CandidateGrid()) :
                (candidates??=new CandidateGrid());
            grid.BuildBookings(this);
            return grid;
        }

        private void PrepareCandidates(RidgePhase phase,int moving=0,MarchBatch? cut=null)
        {
            // The ordered scan wins for short lists, particularly for
            // aiming. Avoid filling even an eligible grid for idle fields.
            const int minActive=12;
            bool travel=phase==RidgePhase.Travel;
            if (units.Count < CandidateGrid.MinRoster ||
                !FitsCandidateGrid(units.Count)) return;
            if (travel)
            {
                if (moving<minActive || candidates?.Blockers==false) return;
            }
            else
            {
                if (candidates?.Shooters==false) return;
                // A few automatic weapons can each scan a very large field.
                // Charge one roster gather and require at least the candidate
                // volume of the smallest indexed volley. This only predicts
                // work. ResolveVolley still checks every weapon in order.
                int needed=Math.Max(2,1+(minActive*CandidateGrid.MinRoster-1)/units.Count);
                int guns=0,automatic=0;
                foreach(var actor in units)
                {
                    if(actor.Damage<=0 || actor.BuildTicks!=0) continue;
                    if(++guns>=minActive) break;
                    if(actor.AttackId<=0 && actor.Fire!=FirePolicy.Hold && actor.Health>0 &&
                        InPlay(actor.Seat) && HasRound(actor) && ++automatic>=needed) break;
                }
                if(guns<minActive && automatic<needed) return;
            }
            (candidates ??= new CandidateGrid()).Build(this,phase,moving,cut);
        }
    }

    internal static class RidgeBits
    {
        // Each isolated bit has a unique top five bits after this
        // de Bruijn multiply. Callers supply a nonempty word.
        private static readonly byte[] positions={
            0,1,28,2,29,14,24,3,30,22,20,15,25,17,4,8,
            31,27,13,23,21,19,16,7,26,12,18,6,11,5,10,9
        };

        internal static int TakeBit(ref uint bits)
        {
            uint word=bits;
            bits&=bits-1;
            return positions[unchecked((word^bits)*0x077cb531u)>>27];
        }
    }
}
