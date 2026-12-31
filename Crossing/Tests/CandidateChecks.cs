#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Limit = Crossing.RidgeCapacity;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal ForestCue[] ControllerCues(int seat) => ControllerView(seat).Rules.ForestCues.ToArray();

        // Scoped to one match. The test borrows a pool thread for a block
        // and joins it before any visibility decision or next phase.
        internal sealed class SensorRun : IDisposable
        {
            internal const int BlockRows=64;
            private readonly CandidateGrid grid;
            internal readonly int Owner=Environment.CurrentManagedThreadId;
            internal readonly bool Available;
            internal int Started, Joined, Fallback, NumericRows, Probes, WorkerRows;

            internal readonly Random? Schedule;
            internal int OwnerFirst, WorkerFirst;

            internal SensorRun(Duel game,bool available=true,Random? schedule=null)
            {
                grid=game.SensorReader;
                Available=available;
                Schedule=schedule;
                grid.Attach(this);
            }

            internal void CheckOwner()
            {
                if (Environment.CurrentManagedThreadId!=Owner || Started!=Joined)
                    throw new InvalidOperationException("Owner work overlapped sensor evaluation");
            }

            public void Dispose()
            {
                CheckOwner();
                grid.Detach(this);
            }
        }

        private sealed partial class CandidateGrid
        {
            internal long BorrowedQueries;
            internal static int RowBudget => NeighborSlots;
            internal int Slots => neighbors.Length;
            internal int CoarsePitch=>Pitch<<TierShift;
            internal int SweepPad(Hull kind) => Pad(owner.Scale,kind);
            internal int RouteBytes => System.Runtime.CompilerServices.Unsafe.SizeOf<TravelBox>();
            internal long BufferedBytes => (long)(neighbors.Length+pages.Length+dirtyWords.Length)*sizeof(int)+
                (long)edits.Length*sizeof(uint);
            internal bool WaitingCells => pendingCells && used==0 && wideCount==0 && !hasCoarse;
            internal void CheckCellFailure(Duel game,TravelMeter meter)
            {
                var box=meter.Find<TravelBox>(routes.Span);
                box.Short=marchCount-1;
                try
                {
                    PublishCells();
                    throw new InvalidOperationException("Accepted truncated deferred cells");
                }
                catch(ArgumentOutOfRangeException) { }
                finally { box.Short=0; }
                if(Ready(game,RidgePhase.Travel) || routesSealed)
                    throw new InvalidOperationException("Published an aborted travel index");
                try
                {
                    PublishCells();
                    throw new InvalidOperationException("Read a failed travel index");
                }
                catch(InvalidOperationException e) when(e.Message=="Unsealed travel cells.") { }
            }
            // Stage a full spill in the last active row of a partial page.
            // The first live blocker is also the last listed rank.
            internal void CheckNeighborLease(Duel game,TravelMeter meter,int last)
            {
                var actor=game.units[last];
                for(int i=0;i<NeighborSlots;i++)
                {
                    var peer=game.units[i];
                    peer.X=actor.X; peer.Y=actor.Y;
                    peer.SetPath(null);
                    peer.Health=i==NeighborSlots-1 ? actor.Health : 0;
                }
                var blocker=game.units[NeighborSlots-1];
                for(int i=0;i<2;i++)
                {
                    Build(game,RidgePhase.Travel,game.units.Count);
                    if(game.ConflictRows(actor,actor.X,actor.Y,true,default,this,last)!=blocker ||
                        game.ConflictRows(actor,actor.X,actor.Y,true,default,null)!=blocker)
                        throw new InvalidOperationException("Missing last listed rank");
                }
                if(routes[last].Traffic!=ListStart+NeighborSlots-1)
                    throw new InvalidOperationException("Missing complete neighbor spill");
                var offsets=meter.Find<int>(pages.Span);
                var rows=meter.Find<int>(neighbors.Span);
                void Short(TravelMeter.Block<int> block,int count)
                {
                    block.Short=count-1;
                    try
                    {
                        using var invalid=new TravelBlockers(game);
                        throw new InvalidOperationException("Short neighbor storage accepted");
                    }
                    catch(ArgumentOutOfRangeException) { }
                    finally { block.Short=0; }
                    if(borrowed) throw new InvalidOperationException("Rejected neighbor borrow leaked");
                }
                Short(offsets,CandidateWords(marchCount));
                Short(rows,allocatedPages*PageRanks*NeighborSlots);
                int before=offsets.Reads+rows.Reads;
                using var live=new TravelBlockers(game);
                if(live.Kinds.Listed(this,last)[NeighborSlots-1]!=NeighborSlots-1)
                    throw new InvalidOperationException("Borrow lost the last listed rank");
                try
                {
                    _=live.Kinds.Listed(this,last+1);
                    throw new InvalidOperationException("Borrow exposed spare neighbor storage");
                }
                catch(ArgumentOutOfRangeException) { }
                for(int i=0;i<2;i++)
                    if(game.ConflictRows(actor,actor.X,actor.Y,true,default,this,last,in live)!=blocker)
                        throw new InvalidOperationException("Listed contact changed during borrow");
                if(offsets.Reads+rows.Reads!=before+2)
                    throw new InvalidOperationException("Reopened leased neighbor storage");
            }
            internal bool Unpublished(int index) => routes[index].Traffic==0;
            internal bool Alone(int index) => routesSealed && routes[index].Traffic==Empty && !EscapedNear(routes[index]);
            internal bool Proven(int index) => marchCount!=0 && routes[index].Terrain==Clearance.Clear && Alone(index);
            // Deliberately outside the survey. Check widened subtraction
            // and the fallback past exact integer squares without moving.
            internal static void CheckWideBounds(Unit actor)
            {
                TravelBox Point(int x,int y) => new TravelBox(actor,0,false,x,y);
                var left=Point(int.MinValue+1,0);
                var right=Point(int.MaxValue-1,0);
                var top=Point(0,int.MinValue+1);
                var bottom=Point(0,int.MaxValue-1);
                var origin=Point(0,0);
                const int side=1<<26;
                const int gap=side+2;
                var exact=Point(side,side);
                var beyond=Point(side+1,side);
                if(!left.Separate(in right,int.MaxValue) || !right.Separate(in left,int.MaxValue) ||
                    !top.Separate(in bottom,int.MaxValue) || !bottom.Separate(in top,int.MaxValue) ||
                    !origin.Separate(in exact,gap) || origin.Separate(in beyond,gap))
                    throw new InvalidOperationException("Travel separation lost a wide bound");
            }
            internal void CheckMarchGrowth(Duel game)
            {
                long allocated=0;
                for(int n=MinRoster;n<=Limit.Contacts;n++)
                {
                    int prior=routes.Length;
                    ReserveRoutes(game,n,false);
                    if(routes.Length!=prior) allocated+=routes.Length;
                    if(routes.Length<n || routes.Length>Limit.Contacts || pages.Length!=CandidateWords(routes.Length))
                        throw new InvalidOperationException("Route storage escaped roster bounds");
                }
                // Doubling through the final capped growth uses fewer
                // than three complete rosters, including the retained one.
                if(allocated>=3L*Limit.Contacts)
                    throw new InvalidOperationException("Route growth copied the roster too often");
                int last=ushort.MaxValue-Single;
                if(Singleton(last)!=ushort.MaxValue || Singleton(last+1)!=Pending || Singleton(-1)!=Pending)
                    throw new InvalidOperationException("A high roster rank wrapped into an inline neighborhood");
                // Replacing a roster must not double retained storage on
                // every repeated request for the same single page.
                for(int pass=0;pass<2;pass++)
                {
                    ReserveRoutes(game,Limit.Contacts,false);
                    pages[0]=-1;
                    requestedPages=1;
                    ReserveRoutes(game,Limit.Contacts,true);
                    if(neighbors.Length!=PageRanks*NeighborSlots)
                        throw new InvalidOperationException("An unchanged spill demand grew after roster replacement");
                }
                ReserveRoutes(game,Limit.Contacts,false);
                pages.Span.Fill(-1);
                requestedPages=pages.Length;
                ReserveRoutes(game,Limit.Contacts,true);
                int tail=Limit.Contacts-1;
                NeighborRow(tail)[NeighborSlots-1]=tail;
                if(neighbors.Length!=CandidateWords(Limit.Contacts)*PageRanks*NeighborSlots ||
                    neighbors[Limit.Contacts*NeighborSlots-1]!=tail)
                    throw new InvalidOperationException("Last active neighborhood did not fit the paged column");
            }

            internal int Grades, TravelBuilds;
            partial void CountBuild(RidgePhase phase)
            {
                if(phase==RidgePhase.Travel) ++TravelBuilds;
            }
            internal RidgePhase LastBuild => pass;
            internal int Probes=-1, CombatProbes;
            internal void ForgetObservers() => hints.Span.Clear();
            internal bool CanReuse(Duel game) => CoversOrigins(game);

            private sealed class SensorBlock
            {
                internal readonly (int X,int Y,int Rim)[] Targets=new (int,int,int)[SensorRun.BlockRows];
                internal uint[] Rows=Array.Empty<uint>();
                internal int Count, Next, Seat;
                internal bool Ready;
            }
            private SensorBlock? block;
            internal SensorRun? Run;
            internal void Attach(SensorRun run)
            {
                if (Run!=null) throw new InvalidOperationException("Nested sensor dispatch");
                Run=run;
                block=new SensorBlock();
            }

            internal void Detach(SensorRun run)
            {
                if (Run!=run) throw new InvalidOperationException("Wrong sensor owner");
                Run=null;
                block=null;
                sensorRevision=-1;
            }

            partial void BeginSensorRows(int seat)
            {
                if (block==null) return;
                Run!.CheckOwner();
                block.Next=block.Count=0;
                block.Seat=seat;
            }

            partial void Partition(Duel game,int index,Span<uint> rows,ref bool completed)
            {
                var work=block;
                if (work==null) return;
                var run=Run!;
                run.CheckOwner();
                // Gather on the owner. Consume results in the same order as
                // RidgeView, even if the last row finished first.
                if (work.Next==work.Count)
                {
                    work.Next=work.Count=0;
                    for (int i=index;i<game.units.Count && work.Count<work.Targets.Length;++i)
                        if (game.units[i].Seat!=work.Seat && game.units[i].Health>0)
                            work.Targets[work.Count++]=game.SensorBounds(game.units[i]);
                    int size=work.Targets.Length*Words;
                    if (work.Rows.Length<size) work.Rows=new uint[size];
                    work.Ready=Dispatch(work,run);
                }
                int next=work.Next++;
                if (!work.Ready) return; // Use the normal direct query.
                work.Rows.AsSpan(next*Words,Words).CopyTo(rows);
                if (Probes>=0 || run.Schedule!=null) CheckRow(game,index,rows);
                completed=true;
            }

            // In the staged differential also compare every selected actor,
            // including those after detection would have stopped scanning.
            private void CheckRow(Duel game,int index,ReadOnlySpan<uint> actual)
            {
                Span<uint> direct=stackalloc uint[Words];
                EvaluateSensor(game.SensorBounds(game.units[index]),direct);
                var expected=new CandidateRows(direct,game.units.Count);
                var selected=new CandidateRows(actual,game.units.Count);
                int next;
                do
                {
                    next=expected.Next();
                    if (selected.Next()!=next)
                        throw new InvalidOperationException($"Sensor row changed at tick {game.Tick}, seat {block!.Seat}, " +
                            $"target {game.units[index].Id}, roster index {index}");
                } while (next>=0);
            }

            private void EvaluateRows(SensorBlock work,int first,int end)
            {
                for (int i=first;i<end;++i)
                    EvaluateSensor(work.Targets[i],work.Rows.AsSpan(i*Words,Words));
            }

            private enum SensorOrder { Concurrent, OwnerFirst, WorkerFirst }

            private bool Dispatch(SensorBlock work,SensorRun run)
            {
                run.NumericRows+=work.Count;
                if (!run.Available || work.Count<2) { ++run.Fallback; return false; }
                // Keep the alternating extreme splits as a control. Seeded runs
                // also force both completion orders without races or sleeps.
                int split=run.Schedule?.Next(1,work.Count) ?? ((run.Started&1)==0 ? 1 : work.Count-1);
                var order=run.Schedule==null ? SensorOrder.Concurrent :
                    (SensorOrder)run.Schedule.Next((int)SensorOrder.WorkerFirst+1);
                if (order==SensorOrder.OwnerFirst) { EvaluateRows(work,0,split); ++run.OwnerFirst; }
                var done=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { EvaluateRows(work,split,work.Count); done.SetResult(Environment.CurrentManagedThreadId); }
                    catch (Exception error) { done.SetException(error); }
                })) { ++run.Fallback; return false; }
                ++run.Started;
                try { if (order==SensorOrder.Concurrent) EvaluateRows(work,0,split); }
                finally
                {
                    try
                    {
                        if (done.Task.GetAwaiter().GetResult()==run.Owner)
                            throw new InvalidOperationException("No distinct sensor worker");
                    }
                    finally { ++run.Joined; }
                }
                if (order==SensorOrder.WorkerFirst) { EvaluateRows(work,0,split); ++run.WorkerFirst; }
                run.WorkerRows+=work.Count-split;
                return true;
            }

            internal static void CheckHeadWriter(Duel game,TravelMeter meter)
            {
                var cells=new CellHeads();
                const int length=3;
                cells.Reset(game,length);
                var block=meter.Find<ushort>(cells.Short!.Span);
                block.Short=length-1;
                try
                {
                    _=new CellHeads.Writer(cells);
                    throw new InvalidOperationException("A short narrow tier was writable");
                }
                catch(ArgumentOutOfRangeException) { }
                finally { block.Short=0; }
                int opened=block.Reads;
                {
                    var writer=new CellHeads.Writer(cells);
                    writer[0]=ushort.MaxValue;
                    writer[length-1]=1;
                    if(writer[0]!=ushort.MaxValue || writer[length-1]!=1 || block.Reads!=opened+1)
                        throw new InvalidOperationException("Reopened a narrow head during insertion");
                    meter.ShortInt=length;
                    try
                    {
                        writer[1]=ushort.MaxValue+1;
                        throw new InvalidOperationException("Accepted an incomplete promoted tier");
                    }
                    catch(InvalidOperationException e) when(e.Message=="Incomplete phase column.") { }
                    if(writer[0]!=ushort.MaxValue || writer[length-1]!=1 || cells.Short==null)
                        throw new InvalidOperationException("Failed promotion lost a head");
                    writer[1]=ushort.MaxValue+1;
                    if(cells.Short!=null || writer[1]!=ushort.MaxValue+1 || writer[0]!=ushort.MaxValue ||
                        writer[length-1]!=1 || cells[length-1]!=1)
                        throw new InvalidOperationException("Borrowed head lost promotion");
                }
                cells[length-1]=ushort.MaxValue+1;
                if(cells[length-1]!=ushort.MaxValue+1)
                    throw new InvalidOperationException("An individual cell repair lost its head");
                cells.Reset(game,length-1);
                var wide=meter.Find<int>(cells.Full.Span);
                wide.Short=length-2;
                try
                {
                    _=new CellHeads.Writer(cells);
                    throw new InvalidOperationException("A short full tier was writable");
                }
                catch(ArgumentOutOfRangeException) { }
                finally { wide.Short=0; }
                opened=wide.Reads;
                var current=new CellHeads.Writer(cells);
                current[length-2]=int.MaxValue;
                if(current[length-2]!=int.MaxValue || wide.Reads!=opened+1)
                    throw new InvalidOperationException("Reopened a full head during insertion");
                try
                {
                    current[length-1]=0;
                    throw new InvalidOperationException("Accepted a retired head");
                }
                catch(IndexOutOfRangeException) { }
            }

            internal void CheckSparseRows(Duel game)
            {
                Enroll(game);
                uint all=uint.MaxValue;
                for(int bit=0;bit<32;bit++)
                {
                    uint single=1u<<bit;
                    if(RidgeBits.TakeBit(ref single)!=bit || single!=0 || RidgeBits.TakeBit(ref all)!=bit)
                        throw new InvalidOperationException("Unstable low-bit order");
                }
                if(all!=0) throw new InvalidOperationException("Bit iteration did not terminate");
                // A one-based link at the narrow limit, its first successor
                // and a full index must survive promotion, reset and growth.
                heads.Reset(game,3);
                {
                    var writer=new CellHeads.Writer(heads);
                    writer[0]=ushort.MaxValue;
                    writer[1]=ushort.MaxValue+1;
                    writer[2]=int.MaxValue;
                }
                if(heads[0]!=ushort.MaxValue || heads[1]!=ushort.MaxValue+1 || heads[2]!=int.MaxValue)
                    throw new InvalidOperationException("Truncated an occupied word during head promotion");
                heads.Reset(game,3);
                if(heads[0]!=0 || heads[1]!=0 || heads[2]!=0)
                    throw new InvalidOperationException("Promoted grid leaked a stale link");
                heads.Reset(game,4);
                if(heads[3]!=0) throw new InvalidOperationException("Lost promoted grid growth");
                // Cross summary boundaries and a partial tail. Poison every
                // borrowed word, then mix duplicate, out-of-order and masked rows.
                foreach(int n in new[]{1,31,32,33,1024,1025,4096,4097,32768,32769,50000,65537,33,1})
                {
                    int data=CandidateWords(n);
                    summary=CandidateHeader(data,out roots);
                    if(n==50000 && roots!=2)
                        throw new InvalidOperationException("A sparse query still scans every group");
                    Words=summary+data;
                    PrepareSelection(game);
                    var borrowed=Selection();
                    borrowed.Fill(uint.MaxValue);
                    if(!Selection().Overlaps(borrowed) || borrowed.Length!=Words || Selection()[^1]!=uint.MaxValue)
                        throw new InvalidOperationException("Candidate query failed to reuse its active words");
                    var rows=selected;
                    var excluded=new uint[data];
                    var seen=new bool[n];
                    void Fill(int i,bool omit)
                    {
                        uint bit=1u<<(i&31);
                        Include(rows.Span,i>>5,bit);
                        if(omit) excluded[i>>5]|=bit;
                        seen[i]=(excluded[i>>5]&bit)==0;
                    }
                    void Read()
                    {
                        var scan=new CandidateRows(rows.Span,n,excluded);
                        for(int i=0;i<n;i++)
                            if(seen[i] && scan.Next()!=i)
                                throw new InvalidOperationException($"Sparse candidate lost row {i} of {n}");
                        if(scan.Next()!=-1) throw new InvalidOperationException("Stale sparse candidate");
                    }
                    width=height=1;
                    heads.Reset(game,1);
                    Targets(rows.Span,0,0,0);
                    Read();
                    for(int i=n-1;i>=0;i-=997) Fill(i,i%5==0);
                    foreach(int i in new[]{0,1,31,32,1023,1024,4095,4096,32767,32768,n-1})
                        if(i<n) Fill(i,false);
                    Read();
                    Targets(rows.Span,0,0,0);
                    Array.Clear(seen);
                    Fill(n-1,false);
                    Read();

                    // Only the first request clears an active bit. Test a
                    // duplicate and a stale branch at both header depths.
                    var before=TrafficWork;
                    Clip(rows.Span,n-1);
                    Clip(rows.Span,n-1);
                    Fill(n-1,false);
                    Targets(rows.Span,0,0,0);
                    Clip(rows.Span,n-1);
                    if(TrafficWork.Clipped-before.Clipped!=1 || TrafficWork.ClipRequests-before.ClipRequests!=3)
                        throw new InvalidOperationException($"Clipped an inactive candidate of {n}");
                }
            }

            // Synthetic cell and fog-off march comparisons only. Review
            // under fog can retain a focus dictionary on the combat grid.
            // Count backing payload including unused pool capacity, excluding
            // object headers and transient query stack.
            internal void CheckStorageWithoutFocus(string label,int rectangles=0,int cornerCells=0)
            {
                int cells=width*height, words=Words-summary;
                int focusCapacity=Focus.EnsureCapacity(0);
                if(focusCapacity!=0) throw new InvalidOperationException("Storage comparison requires no focus capacity.");
                static long HeadBytes(CellHeads cells) =>
                    (long)(cells.Short?.Length ?? 0)*sizeof(ushort)+(long)cells.Full.Length*sizeof(int);
                long buffered=BufferedBytes;
                long retained=buffered+HeadBytes(heads)+HeadBytes(coarse)+
                    (sensorX.Length+sensorY.Length+sensorKeys.Length+originIds.Length+opticsProfiles.Length)*sizeof(int)+
                    hints.Length*System.Runtime.CompilerServices.Unsafe.SizeOf<SightLine>()+
                    originTraits.Length*System.Runtime.CompilerServices.Unsafe.SizeOf<OriginTraits>()+
                    windows.Length*System.Runtime.CompilerServices.Unsafe.SizeOf<AimWindow>()+
                    targets.Length*System.Runtime.CompilerServices.Unsafe.SizeOf<AimClass>()+
                    (excluded.Length+selected.Length+pointTargets.Length)*sizeof(uint)+
                    links.Length*System.Runtime.CompilerServices.Unsafe.SizeOf<Link>()+
                    routes.Length*System.Runtime.CompilerServices.Unsafe.SizeOf<TravelBox>()+wide.Length*5*sizeof(int)+
                    passengers.Capacity*IntPtr.Size;
                long prior=2L*((width*Pitch+defaultPitch-1)/defaultPitch)*
                    ((height*Pitch+defaultPitch-1)/defaultPitch)*words*sizeof(uint);
                Console.WriteLine($"Candidate storage {label} pitch={Pitch} cells={cells} words={words} " +
                    $"links={used}/{links.Length} rectangles={wideCount} payload={retained} prior={prior} neighbors={buffered} " +
                    $"focusCapacity={focusCapacity}");
                if (wideCount!=rectangles || retained>=prior || cornerCells!=0 && used>cornerCells*(words+2))
                    throw new InvalidOperationException($"Unexpected candidate storage for {label}");
            }
        }

        internal int TravelBuilds => candidates?.TravelBuilds ?? 0;
        internal long BufferedTravelBytes => candidates?.BufferedBytes ?? 0;
        private sealed partial class MarchBatch
        {
            internal long CounterBytes => (long)gathers.Length*System.Runtime.CompilerServices.Unsafe.SizeOf<(int,int,long)>();
        }
        internal long TravelCounterBytes => marchBatch?.CounterBytes ?? 0;
        internal static int IndexedRoster => CandidateGrid.MinRoster;
        internal RidgePhase LastCandidateBuild => candidates?.LastBuild ?? RidgePhase.Idle;
        private CandidateGrid SensorReader => sightings![0]!.Readers??=new CandidateGrid();
        internal bool SensorsCurrent => sightings?[0]?.Readers?.Ready(this,RidgePhase.Idle)==true;
        internal bool HasSensorRun => sightings?[0]?.Readers?.Run!=null;
#if CROSSING_SPATIAL_SHADOW
        [ThreadStatic] private static long referenceProbes;
#endif
        partial void CountSensorProbe()
        {
            var run=sightings?[0]?.Readers?.Run;
            run?.CheckOwner();
#if CROSSING_SPATIAL_SHADOW
            if(SightReference.Active) { referenceProbes++; return; }
#endif
            if (candidates is { Probes: >=0 } grid)
            {
                Interlocked.Increment(ref grid.Probes);
                if(Phase==RidgePhase.Combat) ++grid.CombatProbes;
            }
            if(run!=null) ++run.Probes;
        }

        internal (DuelView View,int Probes) SensorReport(int seat,bool scan,bool partitions=false,bool cold=false)
        {
            PrepareKnowledge();
            var grid=candidates??=new CandidateGrid();
            var reader=SensorReader;
            if(cold) reader.ForgetObservers();
            using var run=partitions ? new SensorRun(this) : null;
            reader.Sensors=!scan;
            reader.Probes=grid.Probes=0;
            try
            {
                var report=View(seat);
                if (!scan && !SensorsCurrent) throw new InvalidOperationException("Sensor grid not exercised");
                if (run!=null && (run.Joined==0 || run.NumericRows!=units.Count(u=>u.Seat!=seat && u.Health>0) ||
                    run.Fallback!=(run.NumericRows%SensorRun.BlockRows==1 ? 1 : 0)))
                    throw new InvalidOperationException("Incomplete partitioned sensor report");
                return (report,grid.Probes);
            }
            finally { reader.Sensors=true; reader.Probes=grid.Probes=-1; }
        }

        // The actor list is already known. Only the ground survey may
        // probe sensors. Rival diagnostics must not prime that work.
        internal (int Cold,int Warm,int Isolated) ControllerSensorWork(int seat)
        {
            PrepareKnowledge();
            var counters=candidates??=new CandidateGrid();
            var cache=sightings![0]!.Controllers??=new CandidateGrid();
            try
            {
                cache.ForgetObservers();
                counters.Probes=0;
                int before=ReportConstructions;
                var first=ControllerView(seat);
                int cold=counters.Probes;
                counters.Probes=0;
                ControllerView(seat);
                int warm=counters.Probes;
                cache.ForgetObservers();
                View(HostileViewerForCheck(seat));
                View(seat);
                var oracle=View(seat);
                counters.Probes=0;
                var isolated=ControllerView(seat);
                int probes=counters.Probes;
                if(ReportConstructions!=before+3 || !SameController(first,oracle) || !SameController(isolated,oracle))
                    throw new InvalidOperationException("Diagnostic changed a controller disclosure.");
                return (cold,warm,probes);
            }
            finally { counters.Probes=-1; }
        }

        private int HostileViewerForCheck(int owner) =>
            Enumerable.Range(0,SeatCount).First(viewer=>Hostile(viewer,owner));

        internal void CheckConcealedFocus(int id)
        {
            var target=Find(id)!;
            EnterPhase(RidgePhase.Pursuit);
            CandidateGrid? focus=null;
            int seat=HostileViewerForCheck(target.Seat);
            try
            {
                target.State=Work.Move;
                bool moving=FocusVisible(seat,target,ref focus);
                target.State=Work.Idle;
                bool stopped=FocusVisible(seat,target,ref focus);
                if(!moving || stopped)
                    throw new InvalidOperationException("Focus retained a scout after concealment");
            }
            finally { EnterPhase(RidgePhase.Idle); }
        }

        internal void CheckFocusSight(int target,int lookout)
        {
            var grid=candidates??=new CandidateGrid();
            var eye=Find(lookout)!;
            var squad=units.Where(u=>u.Seat==eye.Seat && u!=eye && u.Kind==Hull.Patrol).ToArray();
            if(squad.Length<2) throw new InvalidOperationException("No second attacker");
            int Pass(bool scan,RidgePhase phase,bool expected)
            {
                foreach(var u in squad)
                {
                    u.AttackId=target;
                    u.PursueAt=Tick+1;
                }
                EnterPhase(phase);
                grid.Sensors=!scan;
                grid.Probes=0;
                if(phase==RidgePhase.Pursuit) RidgePursuit();
                else RidgeReviewFire(false);
                if(squad.Any(u=>u.AttackId!=(expected?target:-1)))
                    throw new InvalidOperationException($"Stale focus after observer change in {phase}");
                return grid.Probes;
            }
            try
            {
                int full=Pass(true,RidgePhase.Pursuit,true);
                int seen=Pass(false,RidgePhase.Pursuit,true);
                // The volley removes the only observer. Focus must end now,
                // even though neither the target nor the tick has changed.
                eye.Health=0;
                int lost=Pass(false,RidgePhase.Combat,false);
                int missing=Pass(true,RidgePhase.Combat,false);
                if(seen==0 || seen*squad.Length>full || lost*squad.Length>missing)
                    throw new InvalidOperationException($"Repeated focus scans for {squad.Length} attacks: {full}/{seen}, {missing}/{lost}");
                Console.WriteLine($"Focus sight {squad.Length} attacks probes={full}->{seen}, {missing}->{lost}");
            }
            finally
            {
                grid.Sensors=true;
                grid.Probes=-1;
                EnterPhase(RidgePhase.Idle);
            }
        }

        internal int MapProbes(RidgePhase phase,bool scan)
        {
            var grid=candidates??=new CandidateGrid();
            grid.Sensors=!scan;
            grid.Probes=0;
            try
            {
                EnterPhase(phase);
                if(phase==RidgePhase.Engineering) ObservePassages();
                else ObserveBuildings();
                return grid.Probes;
            }
            finally
            {
                grid.Sensors=true;
                grid.Probes=-1;
                EnterPhase(RidgePhase.Idle);
            }
        }

        // The crest fixture has exactly one successful observer here.
        // Exercise the hit and every dependency on a private restored copy.
        internal void CheckSightLine(int origin,int id)
        {
            var eye=Find(origin)!;
            var target=Find(id)!;
            int slot=Enumerable.Range(0,units.Count).Single(i=>units[i]==eye);
            var grid=candidates??=new CandidateGrid();
            void Verify(bool visible,bool reused=false)
            {
                grid.BuildSensors(this,eye.Seat);
                grid.Suggest(target.Id,slot);
                if(GroundSight(eye,target.MapX,target.MapY)!=visible)
                    throw new InvalidOperationException("Unexpected crest sight control");
                grid.Probes=0;
                bool seen=grid.LocalSight(this,eye.Seat,target,-1,new uint[grid.Words]);
                if(seen!=visible || (grid.Probes==0)!=reused)
                    throw new InvalidOperationException($"Invalid sight reuse or disclosure at {Tick}, expected {visible}/{reused}, saw {seen} in {grid.Probes} probes");
                grid.Probes=-1;
            }

            Verify(true);
            Verify(true,true);
            double x=target.X;
            int tooFar=RidgeTactics.MaximumSight(Config,FieldSight(eye))+1;
            target.X=eye.MapX-tooFar;
            Verify(false);
            target.X=x;
            double from=eye.X;
            eye.X=target.MapX+tooFar;
            Verify(false);
            eye.X=from;
            Verify(true,true);
            // Place a new obstruction without changing either endpoint.
            var map=CurrentPassages;
            var block=new RidgeSite(int.MaxValue,eye.Seat,Hull.Tower,
                (eye.MapX+target.MapX)/2,target.MapY,scale:Scale);
            physicalSpans=map.WithSites(new[]{block});
            Verify(false);
            physicalSpans=map;
            Verify(true);
            ++ConfigRevision;
            Verify(true);
            Verify(true,true);
            StageSensorNight();
            Verify(false);
        }

        internal void CheckStaleObserver(int seat,int id)
        {
            var actor=Find(id) ?? throw new InvalidOperationException("Missing scout");
            var grid=PrepareSensors() ?? throw new InvalidOperationException("Missing sensor grid");
            if(RidgeVisible(seat,actor)) throw new InvalidOperationException("Scout should be hidden");
            var eyes=new MapSight(grid,new uint[grid.Words]);
            int slot=Enumerable.Range(0,units.Count).Single(i=>units[i]==actor);
            // A stale hint can now point at the rival itself, or beyond
            // the compacted roster. Neither may grant this seat sight.
            foreach(int stale in new[]{slot,units.Count})
            {
                grid.Suggest(actor.Id,stale);
                if(Disclosed(seat,actor,eyes)) throw new InvalidOperationException("Stale observer disclosed a rival");
            }
        }

        internal (DuelView View,int Probes) OrderReport(int seat,RidgePhase phase,bool scan)
        {
            var grid=candidates??=new CandidateGrid();
            grid.ForgetObservers();
            grid.Sensors=!scan;
            EnterPhase(phase);
            grid.Probes=0;
            try { return (InspectPhaseView(seat),grid.Probes); }
            finally
            {
                grid.Probes=-1;
                grid.Sensors=true;
                EnterPhase(RidgePhase.Idle);
            }
        }

        internal void CheckGroupSight()
        {
            var grid=candidates??=new CandidateGrid();
            var before=View(0);
            View(1);
            grid.Probes=0;
            try
            {
                int sent=0;
                foreach(var u in units)
                {
                    if(u.Kind!=Hull.Patrol) continue;
                    var leg=new Directive(Maneuver.March,u.Id,u.TargetX,u.TargetY);
                    Scenario.Order(this,u.Seat,leg);
                    Scenario.Order(this,u.Seat,new Directive(Maneuver.March,u.Id,u.MapX,u.MapY,flags:OrderFlags.Append));
                    Scenario.Order(this,u.Seat,new Directive(Maneuver.Stop,u.Id));
                    Scenario.Order(this,u.Seat,new Directive(Maneuver.Operate,u.Id,(int)FieldOp.Deploy));
                    Scenario.Order(this,u.Seat,new Directive(Maneuver.Operate,u.Id,(int)FieldOp.Pack));
                    ++sent;
                }
                Scenario.Order(this,0,new Directive(Maneuver.Reserve));
                if(sent<CandidateGrid.MinRoster || grid.Probes!=0)
                    throw new InvalidOperationException($"Group of {sent} rescanned {grid.Probes} sight lines");
            }
            finally { grid.Probes=-1; }
            var after=View(0);
            if(!before.Units.Any(c=>c.Seat!=0) ||
                !before.Units.Select(c=>(c.Id,c.Sighting)).SequenceEqual(after.Units.Select(c=>(c.Id,c.Sighting))))
                throw new InvalidOperationException("Group orders reset uninterrupted contacts");
        }

        // A disposable match with actual participant grants. Only the actors,
        // their transfer and elimination are staged. Every comparison uses
        // the production broad phase and the independent ordered scan.
        internal static void CheckOriginTransfer(Duel game)
        {
            const int before=3,after=5;
            if(!game.InPlay(before) || !game.InPlay(after))
                throw new InvalidOperationException("Missing transfer participants");
            var roster=game.units;
            roster.Clear();
            var point=(RidgeLayout.OriginX,game.layout.MainY);
            while(roster.Count<CandidateGrid.MinRoster-2)
                game.RidgeAdd(roster.Count%game.SeatCount,Hull.Scout,point);
            var peer=game.RidgeAdd(after,Hull.Scout,point);
            var actor=game.RidgeAdd(before,Hull.Scout,point);
            var grid=new CandidateGrid();
            var report=new CandidateGrid();

            void Compare(int viewer,CandidateGrid index,bool shared,string stage)
            {
                var rows=new uint[index.Words];
                index.Targets(rows,0,0,int.MaxValue);
                var indexed=new ObserverScan(game,viewer,new MapSight(index,rows));
                var serial=new ObserverScan(game,viewer,default);
                var targets=new CandidateRows(rows,roster.Count,shared ? index.ExcludeNonHostile(viewer) : default);
                for(int i=0;i<roster.Count;i++)
                {
                    var unit=roster[i];
                    if(shared && game.Hostile(viewer,unit.Seat) && targets.Next()!=i)
                        throw new InvalidOperationException($"Hostile row {stage} viewer {viewer} slot {i}");
                    if(!game.CanSeeThrough(viewer,unit.Seat) || unit.Health<=0 || unit.BuildTicks!=0) continue;
                    if(!indexed.Next(out var origin,out int row) || indexed.Observer(row)!=unit ||
                        !serial.Next(out var expected,out int ordered) || serial.Observer(ordered)!=unit ||
                        origin.X!=expected.X || origin.Y!=expected.Y || origin.Sight!=expected.Sight)
                        throw new InvalidOperationException($"Observer {stage} viewer {viewer} slot {i}");
                }
                if(indexed.Next(out _,out _) || serial.Next(out _,out _) || shared && targets.Next()!=-1)
                    throw new InvalidOperationException($"Surplus row {stage} viewer {viewer}");
            }

            void Check(bool reuse,string stage)
            {
                if(grid.CanReuse(game)!=reuse || grid.SharedOrigins(game)!=reuse)
                    throw new InvalidOperationException($"CoversOrigins incorrectly classified {stage}");
                grid.BuildSensors(game,null);
                for(int viewer=0;viewer<game.SeatCount;viewer++)
                {
                    Compare(viewer,grid,true,stage);
                    report.BuildSensors(game,viewer);
                    Compare(viewer,report,false,stage);
                }
            }

            grid.Build(game,RidgePhase.Combat);
            grid.VolleyOrigins(game);
            Check(true,"unchanged combat roster");
            foreach(int invalid in new[]{-1,game.SeatCount})
            {
                bool combat=false,observation=false,reportRejected=false;
                try { _=grid.ExcludeNonHostile(invalid); }
                catch(ArgumentOutOfRangeException) { combat=true; }
                try { _=grid.ExcludeObservers(invalid); }
                catch(ArgumentOutOfRangeException) { observation=true; }
                try { report.BuildSensors(game,invalid); }
                catch(ArgumentOutOfRangeException) { reportRejected=true; }
                if(!combat || !observation || !reportRejected)
                    throw new InvalidOperationException($"Accepted viewer outside roster {invalid}");
            }
            if(!roster.Remove(actor)) throw new InvalidOperationException("Transfer missed actor");
            var next=new Unit(actor.Id,after,actor.Kind,actor.MapX,actor.MapY,game.Participants[after].Faction);
            roster.Add(next);
            if(grid.LiveObserver(game,before,roster.Count-1))
                throw new InvalidOperationException("Transferred actor kept an earlier observer hint");
            Check(false,"owner 3->5 at unchanged slot and point");
            Check(true,"unchanged transferred actor");
            void Substitute(int id,Hull kind,string stage)
            {
                roster.Remove(next);
                var replacement=new Unit(id,after,kind,next.MapX,next.MapY,game.Participants[after].Faction);
                roster.Add(replacement);
                Check(false,stage);
                roster.Remove(replacement);
                roster.Add(next);
                Check(false,"restored original actor");
            }
            Substitute(next.Id+(1<<16),next.Kind,"ID differs only above the low word");
            Substitute(next.Id,Hull.Patrol,"same ID, owner and point with another hull");
            next.X+=1;
            Check(false,"movement within the cell");
            next.X=actor.X;
            Check(false,"return to the same point");
            next.BuildTicks=1;
            Check(false,"observer under construction");
            next.BuildTicks=0;
            Check(false,"observer completed");
            next.Health=0;
            Check(false,"observer lost");
            next.Health=next.Maximum;
            Check(false,"observer restored");
            roster.Remove(peer);
            roster.Add(peer);
            Check(false,"reordered equal-owner actors");
            roster.Remove(peer);
            game.RidgeAdd(after,peer.Kind,point);
            Check(false,"replacement at same owner and point");
            int active=game.ActiveMask;
            try
            {
                game.ActiveMask&=~(1<<after);
                Check(false,"eliminated owner");
            }
            finally { game.ActiveMask=active; }
            Check(false,"restored grants");
            roster.Remove(next);
            Check(false,"removed observer");
        }

        // Use one bank and both banks at the same tick. The owner always
        // reads the rows in the authoritative roster order.
        private int CheckObserverRows(CandidateGrid grid,int? filter,int seat,bool fullDay=false)
        {
            if (Phase==RidgePhase.Combat)
            {
                grid.Build(this,Phase);
                grid.VolleyOrigins(this);
            }
            else grid.BuildSensors(this,filter);
            var mask=new uint[grid.Words];
            grid.Targets(mask,0,0,int.MaxValue);
            var sight=new MapSight(grid,mask);
            var scan=new ObserverScan(this,seat,sight,fullDay);
            int count=0;
            foreach(var actor in units)
            {
                if(!CanSeeThrough(seat,actor.Seat) || actor.Health<=0 || actor.BuildTicks!=0) continue;
                ++count;
                if(!scan.Next(out var source,out int index) || scan.Observer(index)!=actor ||
                   source.X!=Round(actor.X) || source.Y!=Round(actor.Y) ||
                   source.Sight!=FieldSight(actor,fullDay))
                    throw new InvalidOperationException("Observer columns escaped the current ordered survey");
            }
            if(scan.Next(out _,out _)) throw new InvalidOperationException("Stale observer row");
            return count;
        }

        internal void CheckObserverOrigins()
        {
            var grid=new CandidateGrid();
            void Compare(int? filter,int seat,bool fullDay=false) => CheckObserverRows(grid,filter,seat,fullDay);
            for(int seat=0;seat<SeatCount;seat++)
            {
                Compare(null,seat);
                Compare(seat,seat);
                bool refused=false;
                try { _=new ObserverScan(this,HostileViewerForCheck(seat),new MapSight(grid,new uint[grid.Words])); }
                catch(InvalidOperationException) { refused=true; }
                if(!refused) throw new InvalidOperationException("Private observer rows crossed banks");
            }
            var left=RidgeAdd(0,Hull.Scout,(units[0].MapX,units[0].MapY));
            var right=RidgeAdd(0,Hull.Scout,(units[1].MapX,units[1].MapY));
            left.FieldDeployed=true;
            Compare(null,0);
            left.FieldDeployed=false;
            right.FieldDeployed=true;
            if(!grid.CanReuse(this)) throw new InvalidOperationException("Optics invalidated positions");
            Compare(null,0);
            // Same number of rows, same points, different audience.
            units.Remove(right);
            var other=RidgeAdd(1,Hull.Scout,(right.MapX,right.MapY));
            if(grid.CanReuse(this)) throw new InvalidOperationException("Lent a sensor to the rival");
            Compare(null,1);
            other.Health=0;
            Compare(null,1);
            other.Health=other.Maximum;
            other.BuildTicks=1;
            Compare(null,1);
            other.BuildTicks=0;
            Compare(null,1);
            var prior=units[0];
            prior.X+=1.75;
            if(grid.CanReuse(this)) throw new InvalidOperationException("Moved observer used old position");
            units[1].Health=0;
            units[units.Count-1].BuildTicks=1;
            StageSensorNight();
            // A casualty inside a block must not lend its row to the next
            // live opponent. Check each returned row as well as the count.
            var fallen=units.Skip(units.Count/2).First(u=>u.Kind==Hull.Patrol);
            fallen.Health=0;
            SensorReport(HostileViewerForCheck(fallen.Seat),false,true);
            Compare(null,0);
            Compare(null,1);
            Compare(0,0,true);
            Compare(1,1,true);
            // Dead actors and foundations are still in the combat rows.
            // Neither can see, and a nested disclosure must leave the
            // shooter's selected candidates intact.
            EnterPhase(RidgePhase.Combat);
            try
            {
                Compare(null,0);
                Compare(null,1);
                var targets=grid.Selection();
                grid.Targets(targets,prior.MapX,prior.MapY,FieldSight(prior));
                var saved=targets.ToArray();
                var sight=new MapSight(grid,new uint[grid.Words]);
                foreach(var actor in units)
                {
                    int seat=HostileViewerForCheck(actor.Seat);
                    if(Disclosed(seat,actor,sight)!=RidgeVisible(seat,actor))
                        throw new InvalidOperationException("Volley disclosed the wrong actor");
                }
                if(!targets.SequenceEqual(saved)) throw new InvalidOperationException("Disclosure replaced target rows");
                if(!grid.CanReuse(this)) throw new InvalidOperationException("Volley lost positions");
            }
            finally { EnterPhase(RidgePhase.Idle); }
        }

        internal (int Volley,int Gap) DisclosureProbes(bool scan)
        {
            var grid=candidates??=new CandidateGrid();
            grid.Sensors=!scan;
            try
            {
                for(int seat=0;seat<SeatCount;seat++) View(seat);
                grid.Probes=grid.CombatProbes=0;
                Step();
                int volley=grid.CombatProbes;
                grid.Probes=0;
                // Keep the volley unpublished until the next command.
                if(!Apply(0,new Directive(Maneuver.Reserve,0)))
                    throw new InvalidOperationException("Rejected gap control");
                return (volley,grid.Probes);
            }
            finally { grid.Sensors=true; grid.Probes=-1; }
        }

        // Isolated deployments away from the sensor under test.
        internal void StageSensorReserve()
        {
            using var edit=new Scenario.Edit(this);
            // The reserve only activates the candidate grid. Place disjoint
            // files on clear ground well away from the central sight controls.
            const int columns=8,rows=4;
            int step=Math.Max(2300,Scale.Gap(Hull.Patrol,Hull.Patrol));
            int width=(columns-1)*step,depth=(rows-1)*step;
            int separation=RidgeTactics.MaximumSight(Config,Config.Sight(Hull.Patrol))+step;
            int next=0;
            for(int y=layout.Bottom-6000-depth;y>=layout.Top+step && next<SeatCount;y-=depth+separation)
            for(int dx=170000;dx+width+step<layout.Margin && next<SeatCount;dx+=width+separation)
            for(int sign=-1;sign<=1 && next<SeatCount;sign+=2)
            {
                int x=RidgeLayout.OriginX+sign*dx;
                if(!CurrentPassages.OpenTravel(Hull.Patrol,Math.Min(x,x+sign*width),y,
                       Math.Max(x,x+sign*width),y+depth)) continue;
                for(int row=0;row<rows;row++)
                for(int col=0;col<columns;col++)
                    RidgeAdd(next,Hull.Patrol,(x+sign*col*step,y+depth-row*step));
                next++;
            }
            if(next!=SeatCount) throw new InvalidOperationException("Missing clear sensor reserve ground");
        }

        private int ObserverSight(Unit o,int x,int y) =>
            RidgeTactics.Elevated(Config,layout,Round(o.X),Round(o.Y),x,y,FieldSight(o));

        partial void CountGradeProbe()
        {
#if CROSSING_SPATIAL_SHADOW
            if(SightReference.Active) return;
#endif
            if(candidates!=null) Interlocked.Increment(ref candidates.Grades);
        }

        internal void CheckGradeBand(int id)
        {
            var grid=candidates??=new CandidateGrid();
            var o=Find(id)!;
            int x=Round(o.X), y=Round(o.Y), sight=FieldSight(o);
            int maximum=RidgeTactics.MaximumSight(Config,sight);
            int builds=RidgeTactics.RangeBuilds;
            foreach(int d in new[]{0,sight-1,sight,sight+1,maximum-1,maximum,maximum+1})
            foreach(int cap in new[]{sight,int.MaxValue})
            foreach(int sign in new[]{-1,1})
            {
                int tx=x+d*sign;
                int before=grid.Grades;
                bool expected=RidgeSees(o,tx,y,Math.Min(cap,ObserverSight(o,tx,y)));
                bool seen=GroundSight(o,tx,y,cap);
                int budget=d>sight && d<=Math.Min(cap,maximum) ? 1 : 0;
                if(expected!=seen || grid.Grades-before!=budget)
                    throw new InvalidOperationException($"Grade sight changed at {tx},{y}, cap {cap} and range {sight}..{maximum}");
            }
            if(builds!=RidgeTactics.RangeBuilds)
                throw new InvalidOperationException("A warm ground ray rebuilt its sensor bounds.");
        }

        internal int StageServiceContact(int seat,bool relay)
        {
            var p=relay ? layout.ServicePoint(layout.ServiceId(homePads[seat])) : works[seat].Point(layout,seat);
            for(int radius=2000;radius<24000;radius+=1000)
            for(int dx=-1;dx<=1;dx++)
            for(int dy=-1;dy<=1;dy++)
            {
                if(dx==0 && dy==0) continue;
                int x=p.X+dx*radius,y=p.Y+dy*radius;
                if (!layout.Contains(x,y) || CurrentPassages.Blocked(x,y) ||
                    ServiceSight(seat,x,y)!=relay || ShopSight(seat,x,y)==relay ||
                    units.Any(u=>u.Seat==seat && RidgeSees(u,x,y,ObserverSight(u,x,y)))) continue;
                return RidgeAdd(HostileViewerForCheck(seat),Hull.Worker,(x,y)).Id;
            }
            throw new InvalidOperationException($"No isolated service contact relay={relay}");
        }

        private (int X,int Y,int Step) TravelLane()
        {
            const Hull kind=Hull.Worker;
            int gap=Scale.Gap(kind,kind),step=(Config.Speed(kind,sides[0])+Rate-1)/Rate;
            for(int x=RidgeLayout.OriginX-layout.Margin+gap;x+2*step+gap<RidgeLayout.OriginX+layout.Margin;x+=gap)
            for(int y=layout.Top+gap;y<layout.Bottom-gap;y+=gap)
                if(CurrentPassages.OpenTravel(kind,x-1,y-1,x+2*step+1,y+1)) return (x,y,step);
            throw new InvalidOperationException("No clear travel bounds");
        }

        // Staged ranks exercise the production origin cut and worker join.
        // The final field rank is an idle mobile blocker with no proposal.
        // The unindexed, live roster remains the first-contact oracle.
        internal void CheckDeferredTravel()
        {
            units.Clear();
            quarters.Clear();
            var grid=candidates=new CandidateGrid();
            var (x,y,step)=TravelLane();
            int far=x+3*grid.Pitch;
            var a=RidgeAdd(0,Hull.Worker,(x,y));
            var crossing=RidgeAdd(1,Hull.Worker,(far,y+grid.Pitch));
            int last=CandidateGrid.MinRoster+1;
            while(units.Count<last) RidgeAdd(0,Hull.Worker,(far,y));
            var idle=RidgeAdd(1,Hull.Worker,(x,y));
            for(int i=0;i<last;i++)
            {
                if(i==1) continue;
                var actor=units[i];
                actor.SetPath(new());
                actor.Path!.Push((actor.MapX+step,actor.MapY));
            }
            var meter=new TravelMeter();
            using var lease=OwnActorColumns(meter);
            CandidateGrid.CheckHeadWriter(this,meter);
            var batch=new MarchBatch();
            EnterPhase(RidgePhase.Travel);
            void Capture(bool deferred,bool publish=false,bool abort=false,bool truncate=false)
            {
                var origins=travelOrigins.Reserve(this,units.Count);
                batch.Begin(this,travelOrigins);
                try
                {
                    int moving=units.PrepareTravel(origins,batch);
                    if(truncate)
                    {
                        var slots=meter.Find<int>(batch.Slots);
                        slots.Short=units.Count-1;
                        try
                        {
                            PrepareCandidates(Phase,moving,batch);
                            throw new InvalidOperationException("Accepted truncated travel proposals");
                        }
                        catch(ArgumentOutOfRangeException) { }
                        finally { slots.Short=0; }
                        if(grid.Ready(this,Phase)) throw new InvalidOperationException("Published short proposals");
                        return;
                    }
                    PrepareCandidates(Phase,moving,batch);
                    if(!grid.Ready(this,Phase) || grid.WaitingCells!=deferred)
                        throw new InvalidOperationException("Unexpected travel cell publication");
                    batch.AfterWrite=abort ? _=>throw new OperationCanceledException() : null;
                    batch.Prepare(this);
                    if(deferred && (!grid.WaitingCells || grid.TrafficWork.Prepared!=0))
                        throw new InvalidOperationException("Worker opened deferred travel cells");
                    if(!publish) return;
                    for(int i=0;i<last;i++)
                    {
                        if(i==1) continue;
                        var actor=units[i];
                        var hit=ConflictRows(actor,actor.X,actor.Y,true,origins,grid,i);
                        if(hit!=ConflictRows(actor,actor.X,actor.Y,true,origins,null) || grid.Unpublished(i))
                            throw new InvalidOperationException("Unverified deferred travel seed");
                    }
                }
                finally { batch.AfterWrite=null; batch.Release(); }
            }
            void Hit(Unit expected,bool direct=false)
            {
                var origins=travelOrigins.Span.Slice(0,units.Count);
                if(ConflictRows(a,x+step,y,true,origins,grid,direct ? -1 : 0)!=expected ||
                    ConflictRows(a,x+step,y,true,origins,null)!=expected)
                    throw new InvalidOperationException("Lost occupied travel cells or rank priority");
            }
            try
            {
                Capture(false,true);
                Capture(true);
                Capture(false,truncate:true);
                Capture(false,true);
                Capture(true);
                Hit(idle);
                if(!grid.WaitingCells) throw new InvalidOperationException("A retained list opened the grid");
                Hit(idle,true);
                if(grid.WaitingCells) throw new InvalidOperationException("Direct obstruction missed publication");
                Capture(true);
                idle.SetPath(new());
                idle.Path!.Push((x+step,y));
                Capture(false);
                idle.Path!.Clear();
                Capture(true);
                {
                    var cut=travelOrigins.Span.Slice(0,units.Count);
                    var hit=ConflictRows(idle,x,y,true,cut,grid,last);
                    if(hit!=a || hit!=ConflictRows(idle,x,y,true,cut,null) || grid.WaitingCells ||
                        grid.TrafficWork.Ordered!=1 || grid.Unpublished(last))
                        throw new InvalidOperationException("First ordered gather lost the deferred blocker");
                }
                Capture(true);
                var before=(crossing.X,crossing.Y);
                crossing.X=x; crossing.Y=y;
                grid.Moved(this,1,crossing,before.X,before.Y);
                if(grid.WaitingCells || grid.TrafficWork.Escaped!=1)
                    throw new InvalidOperationException("An early escape missed deferred cells");
                Hit(crossing);
                Capture(false);
                Hit(crossing);
                crossing.X=before.X; crossing.Y=before.Y;
                Capture(false,true);
                Capture(true);
                // An escape inside one cell still dirties the next cut.
                idle.Y+=1;
                grid.Moved(this,last,idle,x,y);
                if(grid.WaitingCells || grid.TrafficWork.Escaped!=1)
                    throw new InvalidOperationException("Same-cell escape missed publication");
                Hit(idle);
                idle.Y=y;
                Capture(false,true);
                Capture(true);
                grid.CheckCellFailure(this,meter);
                Capture(false,true);
                Capture(true);
                try
                {
                    using var order=RidgePreparation.Control(1,reverse:true);
                    Capture(true,abort:true);
                    throw new InvalidOperationException("Missing proposal abort");
                }
                catch(OperationCanceledException) { }
                Capture(true);
                Hit(idle,true);
                EnterPhase(RidgePhase.Idle);
                units.Remove(idle);
                idle=RidgeAdd(1,Hull.Worker,(x,y));
                EnterPhase(RidgePhase.Travel);
                Capture(false,true);
                Capture(true);
                int speed=idle.Speed;
                idle.Speed=0;
                Capture(false,true);
                idle.Speed=speed;
                Capture(false,true);
                Capture(true);
                var map=physicalSpans;
                physicalSpans=CurrentPassages.WithSites(new[]{new RidgeSite(idle.Id,1,Hull.Tower,x,y,scale:Scale)});
                Capture(false);
                physicalSpans=map;
                Capture(false,true);
                Capture(true);
                Hit(idle,true);
                grid.CheckNeighborLease(this,meter,last);
                Console.WriteLine($"Travel cells finalRank={last} direct=1 early=1 local=1 rollback=1");
            }
            finally { EnterPhase(RidgePhase.Idle); }
        }

        // A clear stretch of a march must survive ordinary movement, never
        // a new occupant, a crossing mover, or a change to the physical map.
        internal void CheckMarchBounds()
        {
            units.Clear();
            new CandidateGrid().CheckMarchGrowth(this);
            var grid=new CandidateGrid();
            const Hull kind=Hull.Worker;
            int gap=Scale.Gap(kind,kind);
            var (x,y,step)=TravelLane();
            var a=RidgeAdd(0,kind,(x,y));
            var b=RidgeAdd(1,kind,(x,y+2*gap));
            a.SetPath(new());
            a.Path!.Push((x+2*step,y));
            while(units.Count<CandidateGrid.MinRoster)
                RidgeAdd(1,kind,(x,y+2*gap));
            int n=units.Count;
            grid.Build(this,RidgePhase.Travel,n-1);
            if(grid.OnRoute(0,a.Kind,(a.X,a.Y),x,y)) throw new InvalidOperationException("Small march created a route cache");
            void Build() => grid.Build(this,RidgePhase.Travel,n);
            // Recheck the ordinary solver whenever the proof is absent.
            bool Alone()
            {
                var hit=ConflictRows(a,x+2*step,y,true,default,grid,0);
                if(hit!=ConflictRows(a,x+2*step,y,true,default,null))
                    throw new InvalidOperationException("Different first blocker inside travel bounds");
                return grid.Alone(0);
            }
            Build();
            if(!grid.OnRoute(0,a.Kind,(a.X,a.Y),x+step,y) || grid.OnRoute(0,a.Kind,(a.X,a.Y),x+step,y+step) ||
                !grid.OpenGround(0) || !Alone())
                throw new InvalidOperationException("Expected a bounded, empty route");
            a.X+=step;
            grid.Moved(this,0,a,x,y);
            Build();
            if(!grid.Proven(0)) throw new InvalidOperationException("March discarded unchanged clearance");
            var prior=units.Select(u=>(u.X,u.Y)).ToArray();
            b.X=a.X;
            b.Y=y;
            grid.Moved(this,1,b,prior[1].X,prior[1].Y);
            if(grid.Alone(0) ||
                ConflictRows(a,x+2*step,y,true,prior,grid)!=b || ConflictRows(a,x+2*step,y,true,prior,null)!=b)
                throw new InvalidOperationException("Crossing mover escaped a cached sweep");
            // A blocker still outside the gap is heading into this actor's
            // corridor. Its current centre alone cannot certify clearance.
            b.Y=y+gap+step;
            b.SetPath(new());
            b.Path!.Push((a.MapX,y+gap-step));
            // The changed envelope must refresh without a quiet pass.
            Build();
            if(Alone()) throw new InvalidOperationException("Missed an approaching blocker");
            int speed=b.Speed;
            b.Speed=0;
            Build(); Build();
            if(!Alone() || !grid.OpenGround(0))
                throw new InvalidOperationException("Removed mover still occupies the route");
            b.Speed=speed;
            Build(); Build();
            if(Alone()) throw new InvalidOperationException("Mobility change kept stale clearance");
            b.Y=y+2*gap;
            b.Path!.Clear();
            Build(); Build();
            if(!Alone() || !grid.OpenGround(0))
                throw new InvalidOperationException("Expected an open approach");
            // Keep the count fixed and replace a distant unit with a new
            // blocker in the same slot. Then take it out of the roster.
            units.Remove(units[n-1]);
            var rider=RidgeAdd(1,kind,(x+2*step,y));
            Build();
            if(grid.Alone(0) || ConflictRows(a,x+2*step,y,true,default,grid,0)!=rider)
                throw new InvalidOperationException("Reinforcement inherited a distant clearance");
            units.Remove(rider);
            var room=new Quarters(RidgeAdd(1,Hull.Ferry,(x,y+2*gap)));
            var passenger=new Guest(rider);
            room.Guests.Add(passenger);
            quarters.Add(room);
            Build(); Build();
            if(!Alone()) throw new InvalidOperationException("Stowed rider blocked a march");
            passenger.RampMm=1;
            Build();
            if(!grid.Alone(0) || ConflictRows(a,x+2*step,y,true,default,grid,0)!=rider ||
                ConflictRows(a,x+2*step,y,true,default,null)!=rider ||
                grid.TrafficWork.DirectQueries!=1 || grid.TrafficWork.Fallback!=0)
                throw new InvalidOperationException("Cached route ignored active ferry ramp");
            passenger.RampMm=0;
            Build();
            if(grid.Passengers!=0 || !Alone()) throw new InvalidOperationException("Reboarded rider kept a stale ramp");
            CheckWetTravelBounds(kind);
            var priorMap=physicalSpans;
            physicalSpans=CurrentPassages.WithSites(new[]{new RidgeSite(b.Id,1,Hull.Tower,a.MapX,y,scale:Scale)});
            Build();
            if(grid.Alone(0) || grid.OpenGround(0) || Walkable(a,a.X,a.Y))
                throw new InvalidOperationException("Changed walls kept stale clearance");
            physicalSpans=priorMap;
            CheckSweepProjection();
            CheckTravelRounding();
            CheckLaneBounds(x,y,step);
            CheckPassingTravel();
            CheckFrozenClips(step);
            CheckEscapedRanks(step);
            CheckSweepMasks(y,step);
            CheckHeldTravel(x,y,step);
            CheckBufferedTravel(x,y,step);
        }

        private void CheckWetTravelBounds(Hull kind)
        {
            var map=CurrentPassages;
            if(!map.FreePlacement)
                throw new InvalidOperationException("Expected an occupied free-placement survey");
            // The dry lane can share its latitude with dry ground at OriginX.
            // Select unsupported water from the survey before consulting travel.
            foreach(var wall in map.TidalWalls)
            {
                int x=wall.L+(wall.R-wall.L)/2, y=wall.T+(wall.B-wall.T)/2;
                if(!map.Contains(x-1,y) || !map.Contains(x+1,y) ||
                    !map.TributaryWet(x,y) || map.TidalSupport(x,y,out _)) continue;
                if(map.OpenTravel(kind,x-1,y,x+1,y) ||
                    map.TurnClear(kind,x-1,y,x+1,y))
                    throw new InvalidOperationException($"March bypassed unsupported survey water at {x},{y}");
                return;
            }
            throw new InvalidOperationException("Missing unsupported survey water for march clearance control");
        }

        // Only the opposing-files control repeats each claimed proof
        // against the full physical sweep and the sealed route bounds.
        internal bool AuditPassingGround;
        internal int PassingProofs,PassingEscapes;
        partial void CheckPassingGround(Unit u,int slot,double x,double y,bool covered,bool clear)
        {
            if(!AuditPassingGround) return;
            if(!clear)
            {
                if(covered && !RidgeConvoy.Large(u.Kind)) ++PassingEscapes;
                return;
            }
            if(!covered || candidates==null || !candidates.OnRoute(slot,u.Kind,(u.X,u.Y),x,y) ||
                !CurrentPassages.TurnClear(u.Kind,u.X,u.Y,x,y))
                throw new InvalidOperationException($"Unproved passing tangent for {u.Id} at {Tick}");
            ++PassingProofs;
        }

        // After a sidestep, the next turn can continue on either side.
        // Cover a stride and one reuse. A farther move must
        // still invalidate the list before the next actor reads occupancy.
        internal void CheckPassingTravel()
        {
            units.Clear(); quarters.Clear();
            var a=RidgeAdd(0,Hull.Worker,(0,0));
            var b=RidgeAdd(1,Hull.Worker,(0,0));
            int gap=Gap(a,b);
            while(units.Count<CandidateGrid.MinRoster) RidgeAdd(0,Hull.Worker,(0,4*gap));
            a.SetPath(new());
            a.Path!.Push((gap,0));
            double stride=(double)a.Speed/Rate;
            foreach(int sign in new[]{-1,1})
            {
                var grid=candidates=new CandidateGrid();
                a.Turn=sign;
                a.AvoidId=b.Id;
                a.X=.25; a.Y=sign*.5;
                b.X=a.X; b.Y=a.Y+sign*(gap+stride-1);
                var cut=units.Select(u=>(u.X,u.Y)).ToArray();
                void Build() => grid.Build(this,RidgePhase.Travel,units.Count);
                double next=a.Y+sign*stride;
                void Check(bool warm)
                {
                    Build();
                    if(!grid.OnRoute(0,a.Kind,cut[0],a.X,next) ||
                        !grid.OnRoute(0,a.Kind,cut[0],a.X,a.Y-sign*stride) ||
                        ConflictRows(a,a.X,next,true,cut,grid,0)!=b ||
                        ConflictRows(a,a.X,next,true,cut,null)!=b ||
                        TravelNeighborhoods.Fallback!=0 || TravelNeighborhoods.Reused!=(warm?1:0))
                        throw new InvalidOperationException("Repeated passing stride lost its ordered neighborhood");
                }
                Check(false); Check(true);
                a.Y-=sign*stride;
                grid.Moved(this,0,a,cut[0].X,cut[0].Y);
                if(TravelNeighborhoods.Escaped!=0)
                    throw new InvalidOperationException("A single passing stride escaped its rebuilt bound");
                cut[0]=(a.X,a.Y);
                Build();
                if(!grid.OnRoute(0,a.Kind,cut[0],a.X,a.Y-sign*stride) ||
                    ConflictRows(a,a.X,a.Y-sign*stride,true,cut,grid,0)!=null ||
                    ConflictRows(a,a.X,a.Y-sign*stride,true,cut,null)!=null ||
                    TravelNeighborhoods.Reused!=1)
                    throw new InvalidOperationException("Passing actor rebuilt its list before the next legal turn");
                double reach=CandidateGrid.TravelBox.PassingStrides*stride;
                a.Y=sign*(reach+2);
                grid.Moved(this,0,a,cut[0].X,cut[0].Y);
                if(TravelNeighborhoods.Escaped!=1 ||
                    ConflictRows(b,b.X,b.Y,true,cut,grid,1)!=a ||
                    ConflictRows(b,b.X,b.Y,true,cut,null)!=a)
                    throw new InvalidOperationException("Passing bound masked a later overlap");

                // A distant goal must not carry the passing width down
                // the full lane. A blocker beyond the cached horizon
                // starts clear even though it overlaps a longer route.
                a.X=0; a.Y=0;
                b.X=gap+Math.Ceiling(reach)+2; b.Y=0;
                cut[0]=(a.X,a.Y); cut[1]=(b.X,b.Y);
                grid=candidates=new CandidateGrid();
                Build();
                if(ConflictRows(a,stride,0,true,cut,grid,0)!=null ||
                    ConflictRows(a,stride,0,true,cut,null)!=null ||
                    TravelNeighborhoods.Visits!=0 || !grid.Alone(0))
                    throw new InvalidOperationException("Passing stride kept a remote blocker");

                // A last covered turn stays valid while the area is quiet.
                // When the nearby blocker leaves its own bounds, renew the
                // turn on that same cut before preparing the next lists.
                a.Y=sign*reach;
                grid.Moved(this,0,a,0,0);
                if(TravelNeighborhoods.Escaped!=0)
                    throw new InvalidOperationException("Spent passing margin reported an early escape");
                cut[0]=(a.X,a.Y);
                Build();
                if(TravelNeighborhoods.Changed!=0)
                    throw new InvalidOperationException("Quiet turn lost its cached envelope");
                b.X=a.X; b.Y=a.Y+sign*(gap+stride-1);
                grid.Moved(this,1,b,cut[1].X,cut[1].Y);
                cut[1]=(b.X,b.Y);
                Build();
                double edge=a.Y+sign*stride;
                if(TravelNeighborhoods.Changed!=2 || !grid.OnRoute(0,a.Kind,cut[0],a.X,edge) ||
                    ConflictRows(a,a.X,edge,true,cut,grid,0)!=b || ConflictRows(a,a.X,edge,true,cut,null)!=b)
                    throw new InvalidOperationException("Passing preview outlived its next full tangent");
                a.Y+=sign*(reach+2);
                grid.Moved(this,0,a,cut[0].X,cut[0].Y);
                if(TravelNeighborhoods.Escaped!=1)
                    throw new InvalidOperationException("Renewed passing margin suppressed an overrun");
            }
        }

        // Staged relative motion only. Each pair has a single closest
        // corner. Test both signs, the exact axis tangent, a staggered miss
        // and the first millimetre inside. Compare with unpruned sweeps.
        private void CheckLaneBounds(int x,int y,int step)
        {
            units.Clear();
            quarters.Clear();
            var a=RidgeAdd(0,Hull.Worker,(x,y));
            var b=RidgeAdd(1,Hull.Worker,(x,y));
            CandidateGrid.CheckWideBounds(a);
            int gap=Gap(a,b),dx=gap/2;
            int dy=(int)Math.Ceiling(Math.Sqrt((long)gap*gap-(long)dx*dx));
            int stride=Math.Min(step,dx/2);
            if(stride<=0 || dy>=gap) throw new InvalidOperationException("Missing staggered travel envelope");
            while(units.Count<CandidateGrid.MinRoster) RidgeAdd(0,Hull.Worker,(x,y+4*gap));
            a.SetPath(new()); b.SetPath(new());

            void Lane(int sign,int run,int offset,int rise,bool clear,bool skip,int ulp=0)
            {
                var grid=candidates=new CandidateGrid();
                int end=x+sign*run;
                b.X=end+sign*offset; b.Y=y+sign*rise;
                if(ulp!=0)
                    b.X=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(b.X)+ulp*sign*Math.Sign(b.X));
                a.Path!.Clear(); a.Path.Push((end,y));
                b.Path!.Clear(); b.Path.Push((b.MapX+sign*run,b.MapY));
                var prior=units.Select(u=>(u.X,u.Y)).ToArray();
                void Check(Unit? expected)
                {
                    if(ConflictRows(a,end,y,true,prior,grid,0)!=expected ||
                        ConflictRows(a,end,y,true,prior,null)!=expected)
                        throw new InvalidOperationException($"Lane contact changed at {offset},{rise} sign={sign}");
                }
                void Build() => grid.Build(this,RidgePhase.Travel,units.Count);
                Build(); Check(clear ? null : b);
                Build(); Check(clear ? null : b);
                var w=TravelNeighborhoods;
                if(w.Reused!=1 || w.Visits!=(skip?0:1) || w.Sweeps!=w.Visits || grid.Alone(0)!=skip)
                    throw new InvalidOperationException($"Wrong lane proof at {offset},{rise} step={run} sign={sign}");
                if(!skip || rise!=0 || ulp!=0) return;

                // A sub-millimetre departure can block a tangent even when
                // the rounded centre and the occupied grid cells do not move.
                b.X-=sign*.25;
                grid.Moved(this,1,b,prior[1].X,prior[1].Y);
                Check(b);
                w=TravelNeighborhoods;
                if(grid.Alone(0) || w.Escaped!=1 || w.EscapeQueries!=1)
                    throw new InvalidOperationException("A fractional departure kept a stale tangent proof");
                prior[1]=(b.X,b.Y);
                Build(); Check(b);
                if(grid.Alone(0) || TravelNeighborhoods.Changed!=1)
                    throw new InvalidOperationException("A fractional origin was rounded inward");
            }
            foreach(int sign in new[]{1,-1})
            {
                Lane(sign,stride,gap,0,true,true);
                Lane(sign,stride,dx,dy,true,true);
                Lane(sign,stride,dx,dy-1,false,false);
                // Wide staggered corridors and long parallel sweeps.
                // Test adjacent representable origins on either side.
                Lane(sign,dx,dx,dy,true,true);
                Lane(sign,dx,dx,dy-1,false,false);
                int wide=2*gap;
                Lane(sign,wide,gap,0,true,true);
                Lane(sign,wide,gap-1,0,false,false);
                Lane(sign,wide,gap,0,false,false,-1);
                Lane(sign,wide,gap,0,true,true,1);
                Lane(sign,wide,0,gap,true,true);
                Lane(sign,wide,0,gap-1,false,false);
            }
        }

        // Test-only counters. Keep the unindexed scan as the full oracle.
        // Scoped to this grid. A restore or scan-mode change starts cold.
        internal long TravelBorrowed => candidates?.BorrowedQueries ?? 0;
        partial void CountTravelBorrow(CandidateGrid grid) => grid.BorrowedQueries++;

        // Count actual host span acquisitions. Locate the four live columns
        // by overlap, independent of actor schema and allocation order.
        private sealed class TravelMeter : IActorAllocator
        {
            internal int ShortInt;
            internal readonly GridAllocator Host=new();
            private readonly System.Collections.Generic.List<object> issued=new();
            public IActorList<T> AllocateList<T>(int capacity) where T:unmanaged => new WorkRows<T>(Allocate<T>(capacity));
            public IActorColumn<T> Allocate<T>(int length,bool bits=false) where T:unmanaged
            {
                if(length>0 && typeof(T)==typeof(int) && length==ShortInt) { ShortInt=0; return Host.Allocate<T>(length-1,bits); }
                var block=new Block<T>(Host.Allocate<T>(length,bits));
                issued.Add(block);
                return block;
            }

            internal sealed class Block<T> : IActorColumn<T> where T:unmanaged
            {
                private readonly IActorColumn<T> inner;
                internal int Reads,Short;
                internal Block(IActorColumn<T> inner) => this.inner=inner;
                public Span<T> Span
                {
                    get { Reads++; return Short>0 ? inner.Span.Slice(0,Short) : inner.Span; }
                }
                public void Dispose() => inner.Dispose();
            }

            internal Block<T> Find<T>(ReadOnlySpan<T> live) where T:unmanaged
            {
                foreach(var item in issued)
                    if(item is Block<T> block && live.Overlaps(block.Span)) return block;
                throw new InvalidOperationException("Unmetered actor column");
            }
        }

        // Isolated staged contacts. Force two ties into reverse physical
        // order, with one obstacle in each of the last rank and last row.
        internal void CheckTravelBorrow()
        {
            var restored=RestoreState(SaveState());
            units.Clear();
            quarters.Clear();
            int gap=Scale.Gap(Hull.Worker,Hull.Worker);
            var actor=RidgeAdd(0,Hull.Worker,(0,0));
            var spare=RidgeAdd(1,Hull.Worker,(0,0));
            int count=CandidateGrid.MinRoster+1;
            while(units.Count<count-1) RidgeAdd(1,Hull.Worker,(gap,gap));
            var first=RidgeAdd(1,Hull.Worker,(gap,0));
            var last=RidgeAdd(1,Hull.Worker,(gap,0));
            if(!units.Remove(spare) || units.Count!=count || first.Row!=count-1 || last.Row!=1 ||
                units[count-2]!=first || units[count-1]!=last)
                throw new InvalidOperationException("Missing compacted blocker pair");
            var meter=new TravelMeter();
            using(var lease=OwnActorColumns(meter))
            {
                EnterPhase(RidgePhase.Travel);
                restored.EnterPhase(RidgePhase.Travel);
                var grid=candidates=new CandidateGrid();
                grid.Build(this,RidgePhase.Travel);
                var hot=units.Hot;
                var x=meter.Find(hot.X); var y=meter.Find(hot.Y);
                var health=meter.Find(hot.Health); var speed=meter.Find(hot.Speed);
                int Reads() => x.Reads+y.Reads+health.Reads+speed.Reads;
                int capacity=x.Span.Length;
                x.Short=count-1;
                try
                {
                    using var invalid=new TravelBlockers(this);
                    throw new InvalidOperationException("Short blocker column accepted");
                }
                catch(ArgumentOutOfRangeException) { }
                finally { x.Short=0; }

                var before=units.Select(v=>(v.X,v.Y)).ToArray();
                using(var warm=new TravelBlockers(this))
                {
                    if(warm.X.Length!=count || warm.Y.Length!=count || warm.Health.Length!=count || warm.Speed.Length!=count)
                        throw new InvalidOperationException("Borrow escaped the live prefix");
                    if(ConflictRows(actor,0,0,true,before,grid)!=null ||
                        ConflictRows(actor,0,0,true,before,grid,blockers:in warm)!=null)
                        throw new InvalidOperationException("A tangent blocked the warmup");
                }
                const int attempts=8;
                int start=Reads();
                long visits=grid.TrafficWork.Visits;
                for(int i=0;i<attempts;i++)
                    if(ConflictRows(actor,0,0,true,before,grid)!=null)
                        throw new InvalidOperationException("Unexpected scalar obstruction");
                int scalar=Reads()-start;
                visits=grid.TrafficWork.Visits-visits;
                start=Reads();
                long allocated=GC.GetAllocatedBytesForCurrentThread();
                void Check(in TravelBlockers view,Unit? expected,bool swept=true)
                {
                    var origins=swept ? before.AsSpan() : default;
                    if(ConflictRows(actor,0,0,true,origins,grid,blockers:in view)!=expected ||
                        ConflictRows(actor,0,0,true,origins,null)!=expected)
                        throw new InvalidOperationException("Stale or reordered live blocker");
                }
                static void Reject(Duel game,Unit mover,in TravelBlockers view)
                {
                    try
                    {
                        game.ConflictRows(mover,0,0,true,default,new CandidateGrid(),blockers:in view);
                        throw new InvalidOperationException("Expired travel borrow accepted");
                    }
                    catch(InvalidOperationException e) when(e.Message=="Stale travel columns.") { }
                }

                using(var live=new TravelBlockers(this))
                {
                    int opened=Reads()-start;
                    long visited=grid.TrafficWork.Visits;
                    for(int i=0;i<attempts;i++)
                        if(ConflictRows(actor,0,0,true,before,grid,blockers:in live)!=null)
                            throw new InvalidOperationException("Unexpected borrowed obstruction");
                    int borrowed=Reads()-start;
                    if(GC.GetAllocatedBytesForCurrentThread()!=allocated || opened!=4 ||
                        visits!=attempts*(count-1) || visits!=grid.TrafficWork.Visits-visited ||
                        scalar-borrowed+opened<4*visits || borrowed>opened+4*attempts)
                        throw new InvalidOperationException($"Travel reads scalar={scalar} borrowed={borrowed} visits={visits}");
                    Console.WriteLine($"Travel span acquisitions scalar={scalar} borrowed={borrowed} opened={opened} visits={visits}");

                    int hp=first.Health;
                    first.X=last.X=gap-.25;
                    Check(in live,first);
                    first.Health=0;
                    Check(in live,last);
                    last.Speed=0;
                    Check(in live,null);
                    first.Health=hp;
                    first.X=0; first.Y=2*gap;
                    before[count-2]=(first.X,first.Y);
                    grid.Build(this,RidgePhase.Travel);
                    first.Y= -2*gap;
                    grid.Moved(this,count-2,first,0,2*gap);
                    Check(in live,first);
                    Check(in live,null,swept:false);
                    if(TravelBorrowed==0 || restored.TravelBorrowed!=0)
                        throw new InvalidOperationException("Missing active or cold travel grid");
                    Reject(restored,actor,in live);
                    hot.Reserve(capacity+1);
                    Reject(this,actor,in live);
                }
                using(var grown=new TravelBlockers(this))
                {
                    Check(in grown,first);
                    ulong generation=last.Generation;
                    units.Remove(last);
                    var next=RidgeAdd(1,Hull.Worker,(gap,gap));
                    if(units.Count!=count || next.Generation==generation)
                        throw new InvalidOperationException("Missing same-count replacement");
                    Reject(this,actor,in grown);
                }
                using(var replaced=new TravelBlockers(this))
                {
                    grid.Build(this,RidgePhase.Travel);
                    Check(in replaced,first);
                    EnterPhase(RidgePhase.Idle);
                    EnterPhase(RidgePhase.Travel);
                    Reject(this,actor,in replaced);
                }
                EnterPhase(RidgePhase.Idle);
                UseCandidateScans(blockers:true,shooters:true);
                if(TravelBorrowed!=0) throw new InvalidOperationException("Replacement retained a travel counter");
                restored.EnterPhase(RidgePhase.Idle);
            }
            if(meter.Host.Live!=0) throw new InvalidOperationException("Retained travel storage");
        }

        // On a restored sight checkpoint, stage only the rival's earlier
        // position. Its long sweep crosses the patrol with both endpoints
        // clear. A physical hit cannot require or grant a disclosure.
        internal void CheckTravelDisclosure(int patrol,int rival,bool visible)
        {
            var mover=Find(patrol)!;
            var other=Find(rival)!;
            int seat=mover.Seat,rank=units.Hot.Rank(other.Row);
            double dx=mover.X-other.X,dy=mover.Y-other.Y;
            double fraction=(Gap(mover,other)+1)/Math.Sqrt(dx*dx+dy*dy);
            if(!(fraction>0 && fraction<1) || (View(seat).ReportedContact(rival)!=null)!=visible)
                throw new InvalidOperationException("Missing separated sight control");
            var before=units.Select(u=>(u.X,u.Y)).ToArray();
            before[rank]=(mover.X+dx*fraction,mover.Y+dy*fraction);
            EnterPhase(RidgePhase.Travel);
            try
            {
                var grid=new CandidateGrid();
                grid.Build(this,RidgePhase.Travel);
                grid.Moved(this,rank,other,before[rank].X,before[rank].Y);
                using var live=new TravelBlockers(this);
                if(ConflictRows(mover,mover.X,mover.Y,true,default,grid,blockers:in live)!=null ||
                    ConflictRows(mover,mover.X,mover.Y,true,before,grid,blockers:in live)!=other ||
                    ConflictRows(mover,mover.X,mover.Y,true,before,null)!=other ||
                    grid.BorrowedQueries!=2 || RidgeVisible(seat,other)!=visible)
                    throw new InvalidOperationException("Disclosure changed physical traffic");
            }
            finally { EnterPhase(RidgePhase.Idle); }
            if(KnowsActor(seat,rival)!=visible || (View(seat).ReportedContact(rival)!=null)!=visible)
                throw new InvalidOperationException("A physical sweep changed disclosure");
        }

        internal long RoundedExecuted,RoundedSkipped;
        partial void CountTravelRounding(bool skipped)
        {
            if(skipped) ++RoundedSkipped; else ++RoundedExecuted;
        }

        // Staged relative sweeps. Keep the full clamped projection as a
        // bitwise oracle, independent of the shared endpoint fast paths.
        private void CheckSweepProjection()
        {
            static double Project(double x,double y,double ax,double ay,double bx,double by)
            {
                double dx=bx-ax,dy=by-ay;
                x-=ax; y-=ay;
                double step=dx*dx+dy*dy;
                double t=step==0 ? 0 : Math.Clamp((x*dx+y*dy)/step,0,1);
                x-=t*dx; y-=t*dy;
                return x*x+y*y;
            }

            int probes=0;
            foreach(int gap in new[]{Scale.Gap(Hull.Worker,Hull.Worker),layout.Marine.Separation})
            {
                long limit=(long)gap*gap;
                void Probe(double x,double y,double ax,double ay,double bx,double by)
                {
                    double value=Project(x,y,ax,ay,bx,by);
                    double actual=RidgeFleet.SegmentDistanceSquared(x,y,ax,ay,bx,by);
                    if(BitConverter.DoubleToInt64Bits(actual)!=BitConverter.DoubleToInt64Bits(value) ||
                        RidgeFleet.Obstructs(x,y,ax,ay,bx,by,gap)!=(value<limit))
                        throw new InvalidOperationException($"Changed sweep ({x},{y}) against ({ax},{ay}) to ({bx},{by})");
                    ++probes;
                }

                // Invalid shortcut. Directly subtracting B would collide.
                // Reconstructing B after the long displacement rounds the
                // same one-ULP miss back to contact, which is legal.
                double inside=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(gap)-1);
                double far=RidgeLayout.MaxX;
                if(!(inside*inside<limit) || Project(0,0,far,0,inside,0)!=limit)
                    throw new InvalidOperationException("Missing endpoint cancellation control");
                Probe(0,0,far,0,inside,0);
                Probe(0,0,inside,0,far,0);
                double outside=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(gap)+1);
                foreach(int sign in new[]{-1,1})
                foreach(double r in new[]{inside,gap,outside})
                {
                    // Underflow on the unconstrained axis and cancellation
                    // at a far endpoint must keep the same strict comparison.
                    Probe(0,0,sign*r,double.Epsilon,sign*r,-double.Epsilon);
                    Probe(0,0,sign*far,double.Epsilon,sign*r,0);
                    Probe(0,0,0,sign*r,-double.Epsilon,sign*far);
                }
                Probe(0,0,RidgeLayout.MinX,RidgeMap.LowestY,far,RidgeLayout.MaxY);
                Probe(0,0,far,RidgeLayout.MaxY,RidgeLayout.MinX,RidgeMap.LowestY);

                // Stationary, clamped endpoints (including exact ties),
                // interior tangencies and points on both sides of each.
                foreach(int sign in new[]{-1,1})
                foreach(double r in new[]{gap-.25,gap,gap+.25})
                {
                    double x=RidgeLayout.OriginX,y=RidgeLayout.SouthY;
                    double line=y+sign*r;
                    Probe(x,y,x,line,x,line);
                    foreach(double shift in new[]{-r,0,r,2*r,3*r})
                    {
                        double a=x+shift,b=a-2*r;
                        Probe(x,y,a,line,b,line);
                        Probe(x,y,b,line,a,line);
                    }
                }
            }
            Console.WriteLine($"Travel projection probes={probes}");
        }

        // Staged geometry, including deliberately overlong sweeps across the
        // signed wire envelope. Earlier movement is synthetic. Neither motion
        // policy nor a map route is being exercised by these probes.
        private void CheckTravelRounding()
        {
            units.Clear();
            quarters.Clear();
            var grid=candidates=new CandidateGrid();
            const Hull kind=Hull.Worker;
            int gap=Scale.Gap(kind,kind);
            var a=RidgeAdd(0,kind,(0,0));
            var b=RidgeAdd(1,kind,(0,0));
            var prior=new (double X,double Y)[2];
            void Probe(double x,double y,double ax,double ay,double bx,double by,
                bool hit,bool skip=false,bool raw=false)
            {
                // Reverse which member has committed. This also reverses
                // the sign of the relative segment and the rank ordering.
                foreach(bool earlier in new[]{false,true})
                {
                    prior[0]=(a.X=x+ax,a.Y=y+ay);
                    prior[1]=(b.X=x,b.Y=y);
                    grid.Build(this,RidgePhase.Travel);
                    if(earlier)
                    {
                        a.X=x+bx;a.Y=y+by;
                        grid.Moved(this,0,a,prior[0].X,prior[0].Y);
                    }
                    var mover=earlier ? b:a;
                    var expected=hit ? (earlier ? a:b) : null;
                    double tx=earlier ? b.X:x+bx,ty=earlier ? b.Y:y+by;
                    long full=RoundedExecuted,omitted=RoundedSkipped;
                    if(ConflictRows(mover,tx,ty,true,prior,grid)!=expected ||
                        RoundedExecuted-full!=(raw || skip ? 0:1) || RoundedSkipped-omitted!=(skip?1:0))
                        throw new InvalidOperationException($"Wrong rounded sweep for ({ax},{ay}) to ({bx},{by}), earlier={earlier}");
                    full=RoundedExecuted;omitted=RoundedSkipped;
                    if(ConflictRows(mover,tx,ty,true,prior,null)!=expected ||
                        RoundedSkipped!=omitted || RoundedExecuted-full!=(raw?0:1))
                        throw new InvalidOperationException("Direct sweep skipped the unfiltered oracle");
                }
            }

            // Pick the worst pair of independently rounded even neighbours
            // for this clearance. At 1702 mm the rounded delta (1062,1330)
            // hits even though the exact delta (1063,1331) clears by >1 mm.
            int dx=0,dy=0;
            double maximum=(gap+1d)*(gap+1d);
            for(int i=2;i<gap;i+=2)
            {
                int j=(int)Math.Sqrt((long)gap*gap-1-(long)i*i)&~1;
                double d=(i+1d)*(i+1d)+(j+1d)*(j+1d);
                if(d>maximum) { maximum=d;dx=i;dy=j; }
            }
            if(dx==0 || dy==0) throw new InvalidOperationException("Missing one-mm radial counterexample");
            Probe(-.5,-.5,dx+2,dy+1,dx+1,dy+1,true);
            Probe(-.5,-.5,dx+1,dy+1,dx+1,dy+1,true);
            Probe(0,0,gap,gap,gap,gap,false,skip:true);
            Probe(0,0,gap+.25,0,gap+.25,0,false);
            Probe(0,0,gap-.25,0,gap-.25,0,true,raw:true);

            // Clear endpoints with a possible interior hit. Cover exact
            // tangency, either side of the boundary, and a far diagonal.
            int lo=RidgeLayout.MinX,hi=RidgeLayout.MaxX;
            Probe(0,0,lo,gap,hi,gap,false);
            Probe(0,0,hi,gap,lo,gap,false);
            Probe(0,0,lo,gap-1,hi,gap-1,true,raw:true);
            Probe(0,0,lo,RidgeMap.LowestY,hi,RidgeLayout.MaxY,false,skip:true);
        }

        // A frozen list spans the whole route, beyond the current step's
        // cell query. Seed a stale leaf for the far rank. Only the nearby
        // escape is an active candidate bit when both misses are clipped.
        private void CheckFrozenClips(int step)
        {
            units.Clear();
            quarters.Clear();
            var grid=candidates=new CandidateGrid();
            const Hull kind=Hull.Worker;
            const int word=8*sizeof(uint);
            int gap=Scale.Gap(kind,kind);
            int edge=RidgeLayout.OriginX-layout.Margin+grid.Pitch;
            int x=edge-gap-step,y=layout.Top+grid.Pitch/2;
            var mover=RidgeAdd(0,kind,(x,y));
            var near=RidgeAdd(1,kind,(x,y+2*gap));
            while(units.Count<CandidateGrid.MinRoster+1) RidgeAdd(1,kind,(x+3*grid.Pitch,y));
            var far=units[word];
            far.X=edge+gap+step;
            mover.SetPath(new()); mover.Path!.Push((far.MapX,y));
            int n=units.Count;
            grid.Build(this,RidgePhase.Travel,n);
            var prior=units.Select(v=>(v.X,v.Y)).ToArray();
            if(ConflictRows(mover,x+step,y,true,prior,grid,0)!=null || TravelNeighborhoods.Visits!=1)
                throw new InvalidOperationException("Expected one distant frozen rank");
            grid.Build(this,RidgePhase.Travel,n);
            ++near.Y;
            grid.Moved(this,1,near,prior[1].X,prior[1].Y);
            var rows=grid.Selection();
            grid.Obstructions(rows,this,far,far.X,far.Y,false);
            int header=CandidateHeader(CandidateWords(n),out _);
            if((rows[header+1]&1u)==0) throw new InvalidOperationException("Missing stale leaf control");
            var mask=new CandidateGrid.SweepMask(step);
            if(ConflictRows(mover,x+step,y,true,prior,grid,ref mask,0)!=null ||
                ConflictRows(mover,x+step,y,true,prior,null)!=null ||
                TravelNeighborhoods.EscapeFiltered!=1 || TravelNeighborhoods.Visits!=2 ||
                TravelNeighborhoods.ClipRequests!=2 || TravelNeighborhoods.Clipped!=1)
                throw new InvalidOperationException("Counted a frozen rank outside the active sweep cells");
            Console.WriteLine($"Travel clip requests={TravelNeighborhoods.ClipRequests} cleared={TravelNeighborhoods.Clipped}");
        }

        // Staged sweeps only. The frozen blocker lies between two later
        // crossings in roster order, independent of cell insertion order.
        // A second probe leaves the route inside the same query cells.
        private void CheckEscapedRanks(int step)
        {
            units.Clear();
            quarters.Clear();
            var grid=candidates=new CandidateGrid();
            const Hull kind=Hull.Worker;
            int gap=Scale.Gap(kind,kind),x=RidgeLayout.OriginX-layout.Margin+grid.Pitch/2;
            int y=layout.Top+grid.Pitch+grid.Pitch/2,n=CandidateGrid.MinRoster+1;
            var a=RidgeAdd(0,kind,(x,y));
            a.SetPath(new()); a.Path!.Push((x+step,y));
            var side=RidgeAdd(1,kind,(x,y+gap+step-1));
            while(units.Count<n) RidgeAdd(1,kind,(x+3*grid.Pitch,y));
            const int word=8*sizeof(uint);
            var low=units[word-1]; var fixedRank=units[word]; var high=units[n-1];
            low.X=x; low.Y=y+2*gap;
            fixedRank.X=x+gap+step-1;
            high.X=x; high.Y=y+grid.Pitch;
            var prior=units.Select(v=>(v.X,v.Y)).ToArray();
            int health=low.Health;
            void Check(ref CandidateGrid.SweepMask mask,Unit expected,bool tangent=false)
            {
                int tx=tangent ? x : x+step,ty=tangent ? y+step : y;
                if(ConflictRows(a,tx,ty,true,prior,grid,ref mask,0)!=expected ||
                    ConflictRows(a,tx,ty,true,prior,null)!=expected)
                    throw new InvalidOperationException($"Escaped rank lost the first blocker {expected.Id}");
            }
            var cold=new CandidateGrid.SweepMask(step);
            grid.Build(this,RidgePhase.Travel,n);
            Check(ref cold,fixedRank);
            grid.Build(this,RidgePhase.Travel,n);
            high.Y=y-grid.Pitch;
            grid.Moved(this,n-1,high,prior[n-1].X,prior[n-1].Y);
            var earlier=new CandidateGrid.SweepMask(step);
            Check(ref earlier,fixedRank);
            // One covered tangent reaches the listed blocker. At exact
            // tangency the later crossing wins. Both reuse the same mask
            // without a new gather or a scan of every unchanged rank.
            void Covered(ref CandidateGrid.SweepMask mask,double endpoint,Unit expected)
            {
                if(ConflictRows(a,endpoint,y,true,prior,grid,ref mask,0)!=expected ||
                    ConflictRows(a,endpoint,y,true,prior,null)!=expected)
                    throw new InvalidOperationException($"Masked sweep lost contact {expected.Id}");
            }
            var old=TravelNeighborhoods;
            Covered(ref earlier,x+step-.25,fixedRank);
            Covered(ref earlier,x+step-1,high);
            var now=TravelNeighborhoods;
            if(now.MaskHits!=old.MaskHits+2 || now.Visits-old.Visits!=3 ||
                now.Built!=old.Built || now.EscapeQueries!=old.EscapeQueries)
                throw new InvalidOperationException("Covered tangent rescanned the full mask");
            fixedRank.Health=0;
            var later=new CandidateGrid.SweepMask(step);
            Check(ref later,high);
            fixedRank.Health=health;
            low.Y=y-2*gap;
            grid.Moved(this,word-1,low,prior[word-1].X,prior[word-1].Y);
            var same=new CandidateGrid.SweepMask(step);
            Check(ref same,low);
            Check(ref same,side,true);
            if(TravelNeighborhoods.MaskHits!=3 || TravelNeighborhoods.EscapeFiltered!=3 ||
                TravelNeighborhoods.EscapePopulated!=3 || TravelNeighborhoods.EscapePrepared!=0 ||
                TravelNeighborhoods.EscapeQueries!=3 || TravelNeighborhoods.Escaped!=2)
                throw new InvalidOperationException("Missing filtered escape or full tangent mask");

            // The listed rank now escapes too. Its exact tangent clears.
            // Read it once, between a dead escape and the live crossing.
            low.Health=0;
            fixedRank.X++;
            grid.Moved(this,word,fixedRank,prior[word].X,prior[word].Y);
            long start=GC.GetAllocatedBytesForCurrentThread(),visits=TravelNeighborhoods.Visits;
            for(int i=0;i<n;i++)
            {
                var mask=new CandidateGrid.SweepMask(step);
                Check(ref mask,high);
            }
            if(GC.GetAllocatedBytesForCurrentThread()!=start || TravelNeighborhoods.Visits-visits!=3*n)
                throw new InvalidOperationException("Escape merge allocated or duplicated a rank");
            Console.WriteLine($"Travel escaped probes={TravelNeighborhoods.EscapeQueries} " +
                $"filtered={TravelNeighborhoods.EscapeFiltered} mergedVisits={TravelNeighborhoods.Visits-visits}");
            grid.Build(this,RidgePhase.Travel,n);
            if(!grid.Unpublished(0) || grid.Unescaped.Length!=CandidateWords(n))
                throw new InvalidOperationException("New cut kept an escaped list or omitted a rank word");
            foreach(uint bits in grid.Unescaped)
                if(bits!=uint.MaxValue) throw new InvalidOperationException("Escape mask outlived the cut");
        }

        // Focused staged geometry. The second tangent can hit a row missed
        // by the first. Force a new search on a changed cell or a deliberately
        // oversized step, even when the other bound still matches.
        private void CheckSweepMasks(int y,int step)
        {
            units.Clear();
            quarters.Clear();
            var grid=candidates=new CandidateGrid();
            const Hull kind=Hull.Worker;
            int left=RidgeLayout.OriginX-layout.Margin,centre=left+grid.Pitch/2;
            int gap=Scale.Gap(kind,kind);
            var a=RidgeAdd(0,kind,(centre,y));
            var b=RidgeAdd(1,kind,(centre+gap+step-1,y));
            void Probe(ref CandidateGrid.SweepMask mask,int dx,Unit? expected)
            {
                double x=a.X+dx;
                var hit=ConflictRows(a,x,y,true,default,grid,ref mask,-1);
                if(hit!=expected || hit!=ConflictRows(a,x,y,true,default,null))
                    throw new InvalidOperationException($"Passing mask lost first blocker at {a.X} + {dx}");
            }

            grid.Build(this,RidgePhase.Travel);
            var mask=new CandidateGrid.SweepMask(step);
            Probe(ref mask,-step,null);
            Probe(ref mask,step,b);
            if(TravelNeighborhoods.MaskHits!=1 || TravelNeighborhoods.Clipped!=0 || TravelNeighborhoods.Visits!=2)
                throw new InvalidOperationException("Same-cell tangent lost a blocker or revisited its mover");

            long allocated=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<CandidateGrid.MinRoster;i++)
            {
                mask=new CandidateGrid.SweepMask(step);
                Probe(ref mask,-step,null);
                Probe(ref mask,step,b);
            }
            if(GC.GetAllocatedBytesForCurrentThread()!=allocated)
                throw new InvalidOperationException("Warmed passing probes allocated storage");

            // A near miss just beyond one stride used to survive a mask
            // built on the approach, then get read again on the retreat.
            // The reachable control above must still hit on probe two.
            b.X=centre+gap+step+4;
            grid.Build(this,RidgePhase.Travel);
            mask=new CandidateGrid.SweepMask(step);
            Probe(ref mask,step,null);
            Probe(ref mask,-step,null);
            if(TravelNeighborhoods.Clipped!=1 || TravelNeighborhoods.MaskHits!=1 ||
                TravelNeighborhoods.Visits!=1)
                throw new InvalidOperationException("Revisited a blocker outside the passing radius");
            // A larger probe in the same cells must discard the clipped
            // selection before reading the newly reachable blocker.
            Probe(ref mask,step+5,b);

            int far=3*(step+1);
            b.X=centre+gap+far;
            grid.Build(this,RidgePhase.Travel);
            mask=new CandidateGrid.SweepMask(step);
            Probe(ref mask,-step,null);
            Probe(ref mask,step,null);
            Probe(ref mask,far+1,b);
            var w=TravelNeighborhoods;
            if(w.DirectQueries!=2 || w.MaskHits!=1 || w.Clipped!=1 || w.Visits!=2)
                throw new InvalidOperationException("Overlong sweep kept clipped rows or ordinary tangents repeated them");

            // Only the second probe reaches the adjacent cell. Align its
            // blocker to the first millimetre of that cell after padding.
            int edge=left+grid.Pitch,pad=grid.SweepPad(kind);
            a.X=edge-pad-1;
            b.X=edge+pad;
            int cross=b.MapX-a.MapX-gap+1;
            grid.Build(this,RidgePhase.Travel);
            mask=new CandidateGrid.SweepMask(cross);
            Probe(ref mask,-cross,null);
            Probe(ref mask,cross,b);
            if(TravelNeighborhoods.MaskChanges!=1 || TravelNeighborhoods.DirectQueries!=2 ||
                TravelNeighborhoods.MaskHits!=0 || TravelNeighborhoods.Visits!=1)
                throw new InvalidOperationException("Passing across a cell boundary did not refresh the mask");

            // Compact the last actor into row zero while keeping the
            // blocker at rank zero. Clearing the row loses this blocker.
            var moved=RidgeAdd(0,kind,(b.MapX-gap,b.MapY));
            if(!units.Remove(a) || moved.Row!=0 || units[0]!=b || units[1]!=moved)
                throw new InvalidOperationException("Missing compacted mover");
            grid.Build(this,RidgePhase.Travel);
            mask=new CandidateGrid.SweepMask(step);
            foreach(int dx in new[]{-step,step})
            {
                var expected=dx<0 ? null : b;
                if(ConflictRows(moved,moved.X+dx,y,true,default,grid,ref mask,-1)!=expected ||
                    ConflictRows(moved,moved.X+dx,y,true,default,null)!=expected)
                    throw new InvalidOperationException("A compacted mover hid its blocker");
            }
            if(TravelNeighborhoods.Visits!=2)
                throw new InvalidOperationException("Compacted mover remained in the passing mask");
        }

        // Staged tie at a ferry ramp. Only these two boarding legs have
        // nonzero displacement. The live arrival queue holds the later ID
        // after both workers have prepared their overlapping neighborhoods.
        private void CheckHeldTravel(int x,int y,int step)
        {
            units.Clear();
            quarters.Clear();
            var grid=candidates=new CandidateGrid();
            var leader=RidgeAdd(0,Hull.Worker,(x,y));
            var held=RidgeAdd(0,Hull.Worker,(x,y));
            var ship=RidgeAdd(0,Hull.Ferry,(x,y));
            foreach(var actor in new[]{leader,held})
            {
                actor.State=Work.Board;
                actor.Receiver=ship.Id;
                actor.TargetX=x+2*step; actor.TargetY=y;
                actor.SetPath(new());
                actor.Path!.Push((actor.TargetX,y));
            }
            int first=units.Count;
            for(int i=0;i<CandidateGrid.MinRoster;i++)
                RidgeAdd(0,Hull.Worker,(x+3*grid.Pitch,y)).SetPath(new());
            NeighborhoodWork Pass()
            {
                // Keep the batch active even after the leading rider
                // cancels. Empty steps contribute no neighborhood work.
                for(int i=first;i<units.Count;i++)
                    units[i].Path!.Push((units[i].MapX,y));
                EnterPhase(RidgePhase.Travel);
                try { RidgeTravel(); }
                finally { EnterPhase(RidgePhase.Idle); }
                return TravelNeighborhoods;
            }
            var cold=Pass();
            if(leader.Id>=held.Id || !grid.Unpublished(1) || grid.Unpublished(0) ||
                cold.Used!=1 || cold.Gathered!=2 || cold.Prepared!=2 || cold.Ordered!=0 ||
                cold.Published!=1 || cold.Unused!=1 || cold.DirectQueries!=0 || cold.Fallback!=0)
                throw new InvalidOperationException($"Unconsumed ferry proposal hidden: gathered={cold.Gathered} used={cold.Used}");
            var waiting=Pass();
            if(waiting.Built!=0 || waiting.Gathered!=0 || waiting.ReusedPopulated!=1 || !grid.Unpublished(1))
                throw new InvalidOperationException("An unchanged hold repeated traffic gathering");
            CancelBoarding(leader);
            var resumed=Pass();
            if(resumed.Gathered!=1 || resumed.Used!=1 || resumed.Visits!=1 || grid.Unpublished(1) ||
                resumed.Prepared!=0 || resumed.Ordered!=1 || resumed.Published!=1 || resumed.Unused!=0 ||
                ConflictRows(held,x+step,y,true,default,null)!=leader || held.X!=x)
                throw new InvalidOperationException("Released rider missed a live local blocker");
            var warm=Pass();
            if(warm.Gathered!=0 || warm.ReusedPopulated!=1 || held.X!=x)
                throw new InvalidOperationException("Released rider failed to reuse its complete list");
            Console.WriteLine($"Travel hold prepared={cold.Prepared} published={cold.Published} unused={cold.Unused} " +
                $"gathered={cold.Gathered} waiting={waiting.Built} resumedOrdered={resumed.Ordered} warm={warm.ReusedPopulated}");
        }

        // Focused staged geometry. The ordinary full-roster solver remains
        // the oracle for every contact, including deliberately coincident
        // actors and the first blocker beyond the storage budget.
        private void CheckBufferedTravel(int x,int y,int step)
        {
            units.Clear();
            quarters.Clear();
            var grid=candidates=new CandidateGrid();
            int local=CandidateGrid.RowBudget,remote=local+2;
            int reserve=x+3*grid.Pitch,far=x+6*grid.Pitch;
            var a=RidgeAdd(0,Hull.Worker,(x,y));
            var b=RidgeAdd(1,Hull.Worker,(x,y));
            while(units.Count<remote) RidgeAdd(1,Hull.Worker,(reserve,y));
            RidgeAdd(0,Hull.Worker,(far,y));
            var d=RidgeAdd(1,Hull.Worker,(far,y));
            while(units.Count<CandidateGrid.MinRoster+local-1) RidgeAdd(1,Hull.Worker,(reserve,y));
            int n=units.Count,health=b.Health;
            void Build() => grid.Build(this,RidgePhase.Travel,n);
            void Check(int slot,Unit? expected)
            {
                var actor=units[slot];
                var hit=ConflictRows(actor,actor.X,actor.Y,true,default,grid,slot);
                if(hit!=expected || hit!=ConflictRows(actor,actor.X,actor.Y,true,default,null))
                    throw new InvalidOperationException($"Buffered first blocker diverged at rank {slot}");
            }

            // An incomplete spill is never a proof, even when the same
            // cells are already open for a second covered probe.
            void Spill(Unit expected)
            {
                var mask=new CandidateGrid.SweepMask(step);
                var old=TravelNeighborhoods;
                if(ConflictRows(a,x,y,true,default,grid,ref mask,0)!=expected ||
                    ConflictRows(a,x,y,true,default,grid,ref mask,0)!=expected ||
                    ConflictRows(a,x,y,true,default,null)!=expected ||
                    TravelNeighborhoods.MaskHits!=old.MaskHits+1 ||
                    TravelNeighborhoods.Fallback!=old.Fallback+1)
                    throw new InvalidOperationException("A masked sweep trusted an incomplete spill");
            }

            Build(); Check(0,b); Check(remote,d);
            if(TravelNeighborhoods.Built!=2 || TravelNeighborhoods.Reused!=0 || grid.Slots!=0)
                throw new InvalidOperationException("Cold singleton traffic allocated spill storage");
            Build(); Check(0,b); Check(remote,d);
            b.Health=0;
            Check(0,null);
            b.Health=health;
            if(TravelNeighborhoods.ReusedPopulated!=3 || TravelNeighborhoods.Gathered!=0)
                throw new InvalidOperationException("Warm traffic lost a singleton or cached a health decision");

            int gap=Gap(a,b);
            b.Y=y+2*gap;
            Build(); Check(0,null); Check(remote,d);
            if(TravelNeighborhoods.Built!=1 || TravelNeighborhoods.ReusedPopulated!=1 ||
                TravelNeighborhoods.Invalidated!=1 || TravelNeighborhoods.Changed!=1)
                throw new InvalidOperationException("A local departure retained a stale blocker or erased distant reuse");

            // A long, stationary chassis can rotate across a neighbor
            // without changing centre, roster or conservative radius.
            var spare=units[n-1];
            units.Remove(spare);
            d.X=reserve;
            var hull=Scale.Site(Hull.Procession);
            int offset=Scale.Wall(Hull.Worker)+(hull.HalfX+hull.HalfY)/2;
            var truck=RidgeAdd(0,Hull.Procession,(far+offset,y));
            SetHull(truck,0,-1);
            Build(); Check(remote,null);
            SetHull(truck,1,0);
            Build(); Check(remote,truck);
            if(TravelNeighborhoods.ReusedPopulated!=1 || TravelNeighborhoods.Sweeps!=1)
                throw new InvalidOperationException("Hull turn lost live refinement or rebuilt an unchanged envelope");
            units.Remove(truck);
            units.Add(spare);
            d.X=far;
            Build(); Check(0,null);

            // Both endpoints miss. Only the relative segment hits. Abort
            // after writing an entire proposal block, then retry and escape
            // after the join but before the matching proposal is accepted.
            foreach(var actor in units)
            {
                actor.SetPath(new());
                actor.Path!.Push((actor.MapX+step,actor.MapY));
            }
            var replacement=units[n-1];
            ulong generation=replacement.Generation;
            units.Remove(replacement);
            units.Add(replacement);
            if(replacement.Generation==generation)
                throw new InvalidOperationException("Missing replacement attachment");
            void Retry(bool crossing)
            {
                // The descending leg gather puts rank zero in the last
                // block. Run that block first to abort after filling it.
                using var order=RidgePreparation.Control(1,reverse:true);
                EnterPhase(RidgePhase.Travel);
                var batch=new MarchBatch();
                var origins=travelOrigins.Reserve(this,n);
                batch.Begin(this,travelOrigins);
                try
                {
                    int moving=units.PrepareTravel(origins,batch);
                    PrepareCandidates(Phase,moving,batch);
                    var goal=a.Path!.Peek();
                    if(!grid.Unpublished(0)) throw new InvalidOperationException("Stale movement retained a proof");
                    batch.AfterWrite=_=>throw new OperationCanceledException();
                    try
                    {
                        batch.Prepare(this);
                        throw new InvalidOperationException("Missing aborted preparation");
                    }
                    catch(OperationCanceledException) { }
                    if(!grid.Unpublished(0) || new MarchBatch.Joined(this,batch).TryStep(this,0,a,goal,(a.X,a.Y),a.Speed,out _,out _) ||
                        TravelNeighborhoods.Prepared==0 || TravelNeighborhoods.Unused!=TravelNeighborhoods.Prepared)
                        throw new InvalidOperationException("Published an unjoined movement proposal");
                    batch.AfterWrite=null;
                    batch.Prepare(this);
                    if(!new MarchBatch.Joined(this,batch).TryStep(this,0,a,goal,(a.X,a.Y),a.Speed,out var stride,out var proof) || proof.Traffic==0 ||
                        !grid.Unpublished(0)) throw new InvalidOperationException("Missing joined proof control");
                    using var live=new TravelBlockers(this);
                    if(!proof.Ground || !live.Kinds.Holds(grid))
                        throw new InvalidOperationException("Missing forward sweep control");
                    if(!crossing)
                    {
                        var accepted=grid.AcceptProof(0,proof,in live.Kinds,true);
                        var first=new CandidateGrid.SweepMask(step);
                        if(accepted.Step!=CandidateGrid.ForwardStep.Listed || accepted.Preview!=0 ||
                            ConflictRows(a,stride.X,stride.Y,true,origins,grid,ref first,0,in live,true,proof.Traffic)!=units[local] ||
                            ConflictRows(a,stride.X,stride.Y,true,origins,null)!=units[local] ||
                            TravelNeighborhoods.Visits!=local || TravelNeighborhoods.Fallback!=0 || TravelNeighborhoods.Used!=1)
                            throw new InvalidOperationException("Rejoined spill read a partial list");
                        return;
                    }
                    b.Y=y-2*gap;
                    grid.Moved(this,1,b,origins[1].X,origins[1].Y);
                    var rejected=grid.AcceptProof(0,proof,in live.Kinds,true);
                    var mask=new CandidateGrid.SweepMask(step,rejected.Preview);
                    if(rejected.Step!=CandidateGrid.ForwardStep.Unknown || rejected.Preview==0 ||
                        !grid.Unpublished(0) || TravelNeighborhoods.Escaped!=1 || TravelNeighborhoods.Rejected!=1 ||
                        ConflictRows(a,stride.X,stride.Y,true,origins,grid,ref mask,0)!=b ||
                        TravelNeighborhoods.EscapePrepared!=1 || TravelNeighborhoods.EscapeFiltered!=1 ||
                        ConflictRows(a,stride.X,stride.Y,true,origins,null)!=b ||
                        ConflictRows(a,stride.X,stride.Y,false,default,grid,0)!=null ||
                        TravelNeighborhoods.EscapeQueries!=2 || TravelNeighborhoods.DirectQueries!=0)
                        throw new InvalidOperationException("Accepted an escaped sweep or missed the crossing");
                }
                finally { batch.Release(); EnterPhase(RidgePhase.Idle); }
            }
            Retry(crossing:true);

            for(int i=1;i<=local;i++)
            {
                units[i].X=x; units[i].Y=y;
                units[i].Health=i==local ? health : 0;
            }
            Build(); Check(0,units[local]);
            if(TravelNeighborhoods.PendingQueries!=1 || TravelNeighborhoods.Fallback!=1 ||
                TravelNeighborhoods.Overflow!=0 || grid.Slots!=0)
                throw new InvalidOperationException("Cold multi-neighbor request skipped exact fallback");
            Spill(units[local]);
            Build(); Check(0,units[local]);
            if(TravelNeighborhoods.Fallback!=0 || TravelNeighborhoods.Used!=1 ||
                TravelNeighborhoods.Visits!=local || grid.Slots==0)
                throw new InvalidOperationException("Last buffered neighbor was not used");
            Build(); Check(0,units[local]);
            if(TravelNeighborhoods.ReusedPopulated!=1 || TravelNeighborhoods.Visits!=local)
                throw new InvalidOperationException("Multi-neighbor traffic did not survive a stable pass");
            units[1].Y=y-2; // Just beyond the lower edge, still overlapping.
            Retry(crossing:false);
            units[1].Health=health;
            Check(0,units[1]);
            units[1].Health=0;
            long start=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<CandidateGrid.MinRoster;i++) { Build(); Check(0,units[local]); }
            if(GC.GetAllocatedBytesForCurrentThread()!=start)
                throw new InvalidOperationException("Warmed travel neighborhood allocated storage");

            units[local].Health=0;
            var beyond=units[local+1];
            beyond.X=x;
            Build(); Check(0,beyond);
            if(TravelNeighborhoods.Overflow!=1 || TravelNeighborhoods.Fallback!=1 ||
                TravelNeighborhoods.OverflowQueries!=1 || TravelNeighborhoods.Visits<=local)
                throw new InvalidOperationException("The spill bound clipped a real blocker");
            Spill(beyond);
            Build(); Check(0,beyond);
            if(TravelNeighborhoods.Built!=0 || TravelNeighborhoods.Fallback!=1)
                throw new InvalidOperationException("An unchanged overflow repeatedly gathered a partial list");
            beyond.X=reserve;
            units[local].Health=health;
            Build(); Check(0,units[local]);
            if(TravelNeighborhoods.Fallback!=0) throw new InvalidOperationException("Overflow never expired");

            Console.WriteLine($"Travel spill actors={n} row={local} ranks={grid.Slots} bufferedBytes={grid.BufferedBytes} " +
                $"boxBytes={grid.RouteBytes} proofBytes={System.Runtime.CompilerServices.Unsafe.SizeOf<(Stride,CandidateGrid.MarchProof)>()}");
            // Late player attachment migrates the actual list. A deliberately
            // short column must fail at reservation, then remain retryable.
            var allocator=new ShortNeighborStorage();
            using(OwnActorColumns(allocator))
            {
                allocator.Shorten=grid.Slots;
                try
                {
                    grid.Enroll(this);
                    throw new InvalidOperationException("Accepted a short neighbor column");
                }
                catch(InvalidOperationException e) when(e.Message=="Incomplete phase column.") { }
                grid.Enroll(this);
                int issued=allocator.Storage.Issued;
                Build(); Check(0,units[local]);
                if(allocator.Shorten!=0 || allocator.Storage.Issued!=issued || TravelNeighborhoods.ReusedPopulated!=1)
                    throw new InvalidOperationException("Late enrollment lost a list or regrew live storage");
            }
            if(allocator.Storage.Live!=0) throw new InvalidOperationException("Leaked movement columns");
        }

        private sealed class ShortNeighborStorage : IActorAllocator
        {
            internal readonly GridAllocator Storage=new();
            internal int Shorten;
            public IActorList<T> AllocateList<T>(int capacity) where T:unmanaged => Storage.AllocateList<T>(capacity);
            public IActorColumn<T> Allocate<T>(int length,bool bits=false) where T:unmanaged
            {
                if(typeof(T)==typeof(int) && length==Shorten && length>0) { Shorten=0; --length; }
                return Storage.Allocate<T>(length,bits);
            }
        }

        internal void CheckDetourScratch()
        {
            try
            {
                using var outer=new DetourScratch(this);
                outer.Boxes.Add((1,2,3,4));
                using var nested=new DetourScratch(this);
                nested.Boxes.Add((5,6,7,8));
                if(outer.Boxes.Count!=1 || outer.Boxes[0]!=(1,2,3,4))
                    throw new InvalidOperationException("Detour leases overlapped");
                throw new OperationCanceledException();
            }
            catch(OperationCanceledException) { }
            long start=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<32;i++)
            {
                using var lease=new DetourScratch(this);
                if(lease.Boxes.Count!=0) throw new InvalidOperationException("Stale detour obstacles");
                lease.Boxes.Add((i,i,i,i));
            }
            if(GC.GetAllocatedBytesForCurrentThread()!=start)
                throw new InvalidOperationException("Warmed detour scratch allocated storage");
        }

        // Test-only synchronous trace. Keep instrumentation outside match state
        // and never collect another world's visits on this thread.
        private static class TravelTrace
        {
            [ThreadStatic] internal static Duel? Owner;
            [ThreadStatic] internal static System.Collections.Generic.List<int>? Visits;
        }
        partial void VisitingTravel(int index)
        {
            if(ReferenceEquals(TravelTrace.Owner,this)) TravelTrace.Visits!.Add(index);
        }

        internal void CheckRotatingTravel()
        {
            units.Clear();
            int count=CandidateGrid.MinRoster+1;
            var mover=RidgeAdd(0,Hull.Worker,(0,0));
            while(units.Count<count-2) RidgeAdd(1,Hull.Worker,(0,0));
            var landing=RidgeAdd(0,Hull.Ferry,(0,0));
            var held=RidgeAdd(0,Hull.Worker,(0,0));
            var scout=RidgeAdd(0,Hull.Scout,(0,0));
            // Compact the physical rows. The final scout now lives near
            // the start of the packed columns but retains the final turn.
            units.Remove(units[1]);
            Tick=count-2;
            mover.SetPath(new());
            mover.Path!.Push((mover.MapX,mover.MapY));
            mover.State=Work.Move;
            landing.State=Work.Land;
            held.RouteHeld=true;
            scout.State=Work.Move;
            void Visit(params int[] expected)
            {
                var visits=new System.Collections.Generic.List<int>();
                if(TravelTrace.Owner!=null) throw new InvalidOperationException("Nested travel trace");
                EnterPhase(RidgePhase.Travel);
                TravelTrace.Owner=this;
                TravelTrace.Visits=visits;
                try { RidgeTravel(); }
                finally
                {
                    TravelTrace.Visits=null;
                    TravelTrace.Owner=null;
                    EnterPhase(RidgePhase.Idle);
                }
                if(!visits.SequenceEqual(expected))
                    throw new InvalidOperationException("Lost rotating order or visited idle travel rows");
                Tick++;
            }
            Visit(count-2,count-1,0,count-3);
            if(scout.State!=Work.Idle || landing.State!=Work.Idle || mover.State!=Work.Idle ||
                mover.Path!.Count!=0 || !held.RouteHeld)
                throw new InvalidOperationException("Skipped a pathless arrival, held job or final turn");
            held.RouteHeld=false;
            Visit();
            int speed=mover.Speed;
            mover.Speed=0;
            mover.Path!.Push((mover.MapX,mover.MapY));
            Visit(0);
            if(mover.Path!.Count!=1) throw new InvalidOperationException("Immobile path advanced");
            mover.Speed=speed;
            Visit(0);
            if(mover.Path!.Count!=0) throw new InvalidOperationException("Restored movement never resumed");
            Visit();
            foreach(var actor in units) actor.RouteHeld=true;
            Visit(Enumerable.Range(0,count).Select(i=>(Tick+i)%count).ToArray());
        }

        // The handler mask may skip idle actors. Neither collision mask may
        // drop a mobile blocker. Check all rotations independently, especially
        // across a compacted row, a word boundary and a partial final word.
        internal void CheckTravelMembership()
        {
            units.Clear();
            const int word=32;
            int count=Math.Max(CandidateGrid.MinRoster,2*word)+1;
            for(int i=0;i<=count;i++) RidgeAdd(i%2,i%3==0 ? Hull.Ferry : Hull.Worker,(i,0));
            units.Remove(units[1]);
            int[] turns={0,1,word-2,word-1,word,word+1,count-2,count-1};
            foreach(int i in turns) units[i].RouteHeld=true;
            units[word].Speed=0;
            units[2].Speed=0;
            var allocator=new GridAllocator();
            using var lease=OwnActorColumns(allocator);
            EnterPhase(RidgePhase.Travel);
            var batch=new MarchBatch();
            var before=travelOrigins.Reserve(this,count);
            allocator.ShortMask=true;
            try
            {
                batch.Begin(this,travelOrigins);
                throw new InvalidOperationException("Short travel mask accepted");
            }
            catch(InvalidOperationException e) when(e.Message=="Incomplete phase column.") { }
            if(allocator.ShortMask) throw new InvalidOperationException("Wrong travel column rejected");
            batch.Begin(this,travelOrigins);
            try
            {
                units.PrepareTravel(new (double,double)[count],batch);
                throw new InvalidOperationException("Foreign travel origins accepted");
            }
            catch(InvalidOperationException e) when(e.Message=="Invalid travel origins.") { }
            batch.Masks.Fill(uint.MaxValue);
            int moving=units.PrepareTravel(before,batch);
            batch.CheckCut(this);
            var mask=batch.Sparse(count);
            if(mask.IsEmpty || batch.Handlers!=turns.Length)
                throw new InvalidOperationException("Wrong travel handler count");
            for(int start=0;start<count;start++)
            {
                var ordered=new TravelRanks(mask,start);
                for(int j=0;j<count;j++)
                {
                    int rank=(start+j)%count;
                    if(turns.Contains(rank) && ordered.Next()!=rank)
                        throw new InvalidOperationException("Travel membership changed cyclic priority");
                }
                try
                {
                    ordered.Next();
                    throw new InvalidOperationException("Stale travel tail or duplicate handler");
                }
                catch(InvalidOperationException e) when(e.Message=="Incomplete travel membership.") { }
            }
            var reference=new CandidateGrid();
            var gathered=new CandidateGrid();
            reference.Build(this,Phase,moving);
            gathered.Build(this,Phase,moving,batch);
            if(!gathered.OtherMedium(false).SequenceEqual(reference.OtherMedium(false)) ||
                !gathered.OtherMedium(true).SequenceEqual(reference.OtherMedium(true)))
                throw new InvalidOperationException("Travel lost a blocker or changed media");
            units[0].Speed++;
            try
            {
                gathered.Build(this,Phase,moving,batch);
                throw new InvalidOperationException("Changed mobility reused an old travel cut");
            }
            catch(InvalidOperationException e) when(e.Message=="Stale travel membership.") { }
            batch.Release();
            try
            {
                _=batch.Slots.Length;
                throw new InvalidOperationException("Retired travel ranks were still readable");
            }
            catch(InvalidOperationException e) when(e.Message=="Retired travel cut.") { }
            EnterPhase(RidgePhase.Idle);
        }

        // Two ramp walkers in reverse host order, plus a field actor.
        // Cross the 32 by 32 summary boundary, then the legal last slot.
        internal void CheckRampRows()
        {
            units.Clear();
            int x=RidgeLayout.OriginX,y=layout.MainY,gap=Scale.Gap(Hull.Worker,Hull.Worker);
            var probe=RidgeAdd(0,Hull.Worker,(x-gap,y));
            var peer=RidgeAdd(0,Hull.Worker,(x+2*gap,y));
            var ship=RidgeAdd(0,Hull.Ferry,(x,y));
            var other=RidgeAdd(1,Hull.Ferry,(x,y));
            foreach(var u in new[]{probe,peer})
            {
                u.State=Work.Board;
                u.Receiver=ship.Id;
                u.TargetX=x;
                u.TargetY=y;
                u.SetPath(new());
                u.Path!.Push((x,y));
            }
            peer.X=probe.X;
            units.PrepareTravel(default);
            if(FerryCrossing(probe) || !FerryCrossing(peer))
                throw new InvalidOperationException("Ferry arrival lost its ID tie break");
            peer.X=x;
            if(!FerryCrossing(probe)) throw new InvalidOperationException("Earlier movement did not update the queue");
            CancelBoarding(peer);
            if(FerryCrossing(probe)) throw new InvalidOperationException("Canceled passenger retained priority");

            Guest Rider(Unit host)
            {
                var crew=RidgeAdd(host.Seat,Hull.Worker,(x,y));
                units.Remove(crew);
                var room=new Quarters(host);
                var rider=new Guest(crew){RampMm=1};
                room.Guests.Add(rider);
                quarters.Add(room);
                return rider;
            }
            var first=Rider(other);
            var second=Rider(ship);
            var grid=new CandidateGrid();
            EnterPhase(RidgePhase.Travel);
            void Expect(Unit? expected)
            {
                grid.Build(this,RidgePhase.Travel);
                using var indexed=new DetourScratch(this);
                using var linear=new DetourScratch(this);
                Parked(probe,probe.X,y,grid,indexed.Boxes);
                Parked(probe,probe.X,y,null,linear.Boxes);
                if(!grid.Ready(this,RidgePhase.Travel) ||
                    ConflictRows(probe,x,y,true,default,grid)!=expected ||
                    ConflictRows(probe,x,y,true,default,null)!=expected ||
                    !indexed.Boxes.SequenceEqual(linear.Boxes))
                    throw new InvalidOperationException("Passenger changed field priority, shelter order or detours");
            }
            const int summary=32*32;
            void Fill(int count)
            {
                while(units.Count<count) RidgeAdd(0,Hull.Worker,(x,y+3*gap));
            }
            Fill(Math.Min(summary,Limit.Contacts-2));
            Expect(peer);
            peer.Y=y+3*gap;
            Expect(first.Crew);
            first.RampMm=0;
            Expect(second.Crew);
            first.RampMm=1;
            Fill(Limit.Contacts-2);
            Expect(first.Crew);
            candidates=grid;
            EnterPhase(RidgePhase.Idle);
            if(grid.Passengers!=0) throw new InvalidOperationException("Travel retained passengers without a rebuild");
            EnterPhase(RidgePhase.Travel);
            Fill(Limit.Contacts-1);
            grid.Build(this,RidgePhase.Travel);
            if(grid.Ready(this,RidgePhase.Travel))
                throw new InvalidOperationException("Oversized ramp pass exposed a partial index");
            EnterPhase(RidgePhase.Idle);
        }

        internal void CheckBookingChanges()
        {
            if(!FitsCandidateGrid(Limit.Contacts) || FitsCandidateGrid(Limit.Contacts+1) || FitsCandidateGrid(-1))
                throw new InvalidOperationException("Candidate grid lost its roster boundary");
            units.Clear();
            var grid=new CandidateGrid();
            int x=RidgeLayout.OriginX,y=layout.MainY;
            var gun=RidgeAdd(0,Hull.Patrol,(x,y));
            var blocker=RidgeAdd(0,Hull.Heavy,(x,y));
            var other=RidgeAdd(1,Hull.Patrol,(x,y));
            var tower=RidgeAdd(0,Hull.Tower,(x,y));
            int gap=Gap(gun,blocker);
            int old=x-grid.Pitch*3,newer=x+grid.Pitch*3;
            gun.TargetX=other.TargetX=tower.TargetX=old;
            gun.TargetY=other.TargetY=tower.TargetY=blocker.TargetY=y;
            blocker.TargetX=old;
            grid.BuildBookings(this);
            var rows=new uint[grid.Words];
            bool Same(int tx,bool expected)
            {
                grid.Obstructions(rows,this,gun,tx,y,false);
                return AssignedScan(gun,tx,y,null,rows)==expected && Assigned(gun,tx,y)==expected;
            }
            bool Place(int tx,bool expected) =>
                FiringPlaceTaken(gun,tx,y,grid,rows)==expected &&
                FiringPlaceTaken(gun,tx,y,null,default)==expected;
            if(!Same(old,true) || !Same(old+gap-1,true) || !Same(old+gap,false) || !Same(newer,false))
                throw new InvalidOperationException("Pursuit used the wrong separation or the physical position");
            blocker.TargetX=newer;
            grid.Book(this,1);
            if(!Same(old,false) || !Same(newer,true))
                throw new InvalidOperationException("Pursuit lost a rebooked destination or retained an old one");
            RidgeStop(blocker);
            grid.Book(this,1);
            if(!Same(newer,false) || !Same(x,true))
                throw new InvalidOperationException("Pursuit lost a stopped mover");

            // New target claims must not hide the old body or expose a
            // foreign order. The synthetic owner and enemy overlap above
            // tests reservations. Separate the poses for physical checks.
            blocker.TargetX=newer;
            other.X=x-3*Gap(gun,other);
            grid.BuildBookings(this);
            if(!Same(x,false) || !Place(x,true) || !Place(old,false) || !Place(newer,true))
                throw new InvalidOperationException("Pursuit confused current positions and destination claims");
            if(!RidgeVisible(gun.Seat,other) || !Place(other.MapX,true) ||
                !Place(other.MapX-Gap(gun,other),false))
                throw new InvalidOperationException("Visible occupied firing point or exact contact was misclassified");
            other.TargetX=x-grid.Pitch*5;
            grid.Book(this,2);
            if(!Place(other.MapX,true) || !Place(other.TargetX,false) || !Place(old,false))
                throw new InvalidOperationException("An enemy order changed the available firing positions");
        }

        internal void StageSensorNight()
        {
            Tick=2*Config.WeatherTicks;
            InvalidateDerived();
        }
        internal void CheckCandidateStorageWithoutFocus(bool dense) => candidates!.CheckStorageWithoutFocus(dense ? "dense" : "spread");

        // Synthetic broad-phase only. Pack the field onto an interior corner
        // (one cell per patrol, four per tower) except for the two map edges.
        internal void CheckCandidateCells()
        {
            units.Clear();
            new CandidateGrid().CheckSparseRows(this);
            var grid=new CandidateGrid();
            int west=RidgeLayout.OriginX-layout.Margin, east=RidgeLayout.OriginX+layout.Margin;
            int x=west+4*grid.Pitch, y=layout.Top+3*grid.Pitch;
            for (int i=0;i<Limit.Contacts;++i)
            {
                RidgeAdd(i%SeatCount,i<Limit.Walkers ? Hull.Patrol : Hull.Tower,
                    i==0 ? (west,layout.Top) : i==Limit.Contacts-1 ? (east,layout.Bottom) : (x,y));
                if (units.Count==Limit.Walkers/2 || units.Count==Limit.Walkers)
                {
                    grid.Build(this,RidgePhase.Combat);
                    grid.CheckStorageWithoutFocus($"corner-{units.Count}",cornerCells:4);
                }
            }
            grid.Build(this,RidgePhase.Combat);
            grid.CheckStorageWithoutFocus("corner",cornerCells:4);
            var fine=new CandidateGrid(grid.Pitch/2);
            fine.Build(this,RidgePhase.Combat);
            // On the finer grid the tower's diagonal reaches the outer
            // ring of a 4x4 block. A patrol needs only its rounded centre.
            fine.CheckStorageWithoutFocus("corner",cornerCells:16);
            var rows=new uint[grid.Words];
            void Expect(int first,int count)
            {
                var scan=new CandidateRows(rows,units.Count);
                for (int i=first;i<first+count;++i)
                    if (scan.Next()!=i) throw new InvalidOperationException($"Expected candidate row {i}");
                if (scan.Next()!=-1) throw new InvalidOperationException("Unexpected extra candidate");
            }
            grid.Targets(rows,x,y,2*layout.Margin);
            Expect(0,units.Count);
            grid.Targets(rows,x,y,1);
            Expect(1,units.Count-2);
            grid.Targets(rows,west-1,layout.Top-1,0);
            Expect(0,1);
            grid.Targets(rows,east,layout.Bottom,0);
            Expect(units.Count-1,1);
            // Synthetic storage boundary only. This actor is alone in the
            // final cell. Truncating the consumer by one word must lose it.
            bool rejected=false;
            try { grid.Targets(rows.AsSpan(0,rows.Length-1),east,layout.Bottom,0); }
            catch(IndexOutOfRangeException) { rejected=true; }
            if(!rejected) throw new InvalidOperationException("Undersized candidate rows accepted the final cell");
            // Exercise every installed origin independently of how many
            // non-overlapping patrol lanes the two combat surveys can fit.
            var sensors=new CandidateGrid();
            for(int seat=0;seat<SeatCount;++seat)
            {
                int expected=units.Count(u=>u.Seat==seat);
                if(CheckObserverRows(sensors,null,seat)!=expected || CheckObserverRows(sensors,seat,seat)!=expected)
                    throw new InvalidOperationException($"Incomplete full-grid observer set for seat {seat}");
            }
            Console.WriteLine($"Candidate storage boundary actors={units.Count} words={rows.Length} " +
                $"short={rows.Length-1} shared and private observers");
            grid.Targets(rows,east,layout.Top,0);
            Expect(0,0);
            fine.Targets(rows,x+fine.Pitch,y+fine.Pitch,0);
            Expect(Limit.Walkers,units.Count-Limit.Walkers-1);

            grid.Build(this,RidgePhase.Travel);
            var probe=units[1];
            grid.Obstructions(rows,this,probe,x,y,false);
            Expect(1,Limit.Walkers-1);
            if (ConflictRows(probe,x,y,false,default,grid)!=units[2] ||
                ConflictRows(probe,x,y,false,default,null)!=units[2])
                throw new InvalidOperationException("First crowded blocker changed");
            var parked=units[3];
            double startX=parked.X;
            parked.X=probe.X+Gap(probe,parked)+WalkerGap;
            grid.Moved(this,3,parked,startX,parked.Y);
            using(var indexed=new DetourScratch(this))
            using(var linear=new DetourScratch(this))
            {
                Parked(probe,probe.X,probe.Y,grid,indexed.Boxes);
                Parked(probe,probe.X,probe.Y,null,linear.Boxes);
                if(indexed.Boxes.Count!=1 || !indexed.Boxes.SequenceEqual(linear.Boxes))
                    throw new InvalidOperationException("Detour missed or duplicated a parked mover");
            }
            parked.X=startX;
            // Extending an older word must not duplicate the starting cell's
            // rows, even though newer words are now at the head of its list.
            var local=units[33];
            // Leave a whole empty cell between the earlier parked sweep
            // and this endpoint, including on the adaptive fine grid.
            int span=Gap(probe,parked)+WalkerGap+2*(Scale.Wall(probe.Kind)+1);
            local.X=x+(1+(span+grid.Pitch-1)/grid.Pitch)*grid.Pitch;
            grid.Moved(this,33,local,x,y);
            grid.CheckStorageWithoutFocus("local");
            grid.Obstructions(rows,this,probe,local.X,local.Y,false);
            Expect(33,1);
            grid.Obstructions(rows,this,probe,x,y,false);
            Expect(1,Limit.Walkers-1);
            // An early actor crosses the field after later rows were inserted.
            // Both the old and the new bounds remain searchable for this pass.
            var mover=units[0];
            mover.X=east;
            grid.Moved(this,0,mover,west,layout.Top);
            grid.Obstructions(rows,this,probe,x,y,false);
            Expect(1,Limit.Walkers-1);
            mover.Y=layout.Bottom;
            grid.Moved(this,0,mover,west,layout.Top);
            grid.CheckStorageWithoutFocus("diagonal",rectangles:2);
            grid.Obstructions(rows,this,probe,x,y,false);
            Expect(0,Limit.Walkers);
            grid.Obstructions(rows,this,probe,west,layout.Top,false);
            Expect(0,1);
            grid.Obstructions(rows,this,probe,east,layout.Bottom,false);
            Expect(0,1);
            grid.Build(this,RidgePhase.Travel);
            grid.CheckStorageWithoutFocus("rebuilt");
            grid.Obstructions(rows,this,probe,west,layout.Top,false);
            Expect(0,0);
            // A cleared dictionary still owns its backing arrays. The same
            // rebuilt grid must now be rejected by the comparison above.
            grid.Focus[(probe.Seat,parked.Id)]=true;
            grid.Focus.Clear();
            try
            {
                grid.CheckStorageWithoutFocus("retained-focus");
                throw new InvalidOperationException("Reported storage with omitted focus capacity.");
            }
            catch(InvalidOperationException e) when(e.Message=="Storage comparison requires no focus capacity.") { }
            CheckMixedCells();
        }

        // An origin can lie outside the fine query while its padded hull
        // reaches across a coarse boundary. Verify both directions, live
        // movement, a repeated mark, layer exclusion and a smaller rebuild.
        private void CheckMixedCells()
        {
            units.Clear();
            var grid=new CandidateGrid(Scale.Gap(Hull.Worker,Hull.Worker));
            // Centre the overlap one fine cell past a coarse boundary. A
            // different map margin can otherwise put the old ship centre
            // inside the cutter's conservative bucket as well.
            int boundary=RidgeLayout.OriginX-layout.Margin%grid.CoarsePitch;
            int x=boundary+grid.Pitch, y=(layout.Top+layout.Bottom)/2;
            int radius=Scale.Marine.Separation/2;
            var ship=RidgeAdd(1,Hull.Ferry,(x-radius,y));
            var walker=RidgeAdd(0,Hull.Worker,(x,y));
            var other=RidgeAdd(0,Hull.Cutter,(x+radius,y));
            grid.Build(this,RidgePhase.Travel);
            var rows=new uint[grid.Words];
            void At(int px,bool sea,params int[] expected)
            {
                grid.Targets(rows,px,y,0);
                var scan=new CandidateRows(rows,units.Count,grid.OtherMedium(sea));
                foreach(int id in expected)
                {
                    int i=scan.Next();
                    if(i<0 || units[i].Id!=id) throw new InvalidOperationException("Lost a mixed-size cell or its roster order");
                }
                int extra=scan.Next();
                if(extra!=-1) throw new InvalidOperationException(
                    $"Unexpected travel candidate {units[extra].Kind} at {px}, sea={sea}");
            }
            At(x,true,ship.Id,other.Id);
            At(x,false,walker.Id);
            int end=x+2*radius+grid.CoarsePitch+grid.Pitch;
            ship.X=end;
            grid.Moved(this,0,ship,x-radius,y);
            grid.Moved(this,0,ship,x-radius,y);
            At(x-radius,true,ship.Id);
            At(end,true,ship.Id);
            units.Remove(ship);
            units.Remove(other);
            grid.Build(this,RidgePhase.Travel);
            At(x,true);
            At(x,false,walker.Id);
        }

        internal void CheckSalvageSight()
        {
            StageSensorReserve();
            var west=units.First(a=>a.Seat==0 && a.Kind==Hull.Patrol);
            var east=units.First(a=>a.Seat==1 && a.Kind==Hull.Patrol);
            var vacant=layout.Cover(0,0);
            if(RidgeVisible(0,vacant.X,vacant.Y) || RidgeVisible(1,vacant.X,vacant.Y) ||
               RidgeVisible(0,east) || RidgeVisible(1,west))
                throw new InvalidOperationException("Salvage test needs distinct observers and an unseen site");
            // Keep the exact casualties and issuance order. Move an
            // observer between the two trials, without moving any victim.
            var witnessed=RestoreState(SaveState(),Scale);
            var observer=witnessed.Find(west.Id)!;
            observer.X=vacant.X;
            observer.Y=vacant.Y;
            witnessed.InvalidateDerived();
            if(!witnessed.RidgeVisible(0,vacant.X,vacant.Y))
                throw new InvalidOperationException("Moved observer cannot see the control point");
            int[] Drop(Duel game)
            {
                const int casualties=260;
                var expected=new int[casualties];
                for(int i=0;i<expected.Length;i++)
                {
                    var point=i%3==0 ? (vacant.X,vacant.Y) : (east.MapX,east.MapY);
                    var victim=game.RidgeAdd(1,Hull.Patrol,point);
                    game.GridSalvage(west.Seat,victim);
                    game.units.Remove(victim);
                    expected[i]=victim.Id;
                }
                game.BindWrecks();
                return expected;
            }
            int[] ids=Drop(this);
            if(!Drop(witnessed).SequenceEqual(ids) || !wrecks.Select(w=>w.Id).SequenceEqual(ids) ||
                !witnessed.wrecks.SequenceEqual(wrecks))
                throw new InvalidOperationException("A changed observer altered physical salvage.");
            foreach(var game in new[]{this,witnessed})
                for(int seat=0;seat<SeatCount;++seat)
                {
                    var expected=game.wrecks.Where(w=>game.RidgeVisible(seat,w.X,w.Y)).ToArray();
                    if(!game.View(seat).Wrecks.SequenceEqual(expected))
                        throw new InvalidOperationException("Salvage report crossed the sight boundary");
                }
            if(View(0).Wrecks.Any(w=>w.X==vacant.X && w.Y==vacant.Y) ||
                !witnessed.View(0).Wrecks.Any(w=>w.X==vacant.X && w.Y==vacant.Y))
                throw new InvalidOperationException("Visibility control did not change disclosure.");
        }

        internal void CheckRankedFire()
        {
            StageSensorReserve();
            int fringe=Config.EdgeDepth, offset=fringe+Config.CloseDetect+1;
            var gun=Find(AtScreen(0,0,Hull.Patrol,offset,0))!;
            gun.Fire=FirePolicy.Free;
            var hidden=Find(AtScreen(0,1,Hull.Scout,fringe,0))!;
            var farther=Find(AtScreen(0,1,Hull.Worker,offset+LiveReach(gun),0))!;
            EnterPhase(RidgePhase.Combat);
            try
            {
                PrepareCandidates(Phase);
                var grid=candidates!;
                var eyes=new MapSight(grid,new uint[grid.Words]);
                if(!Concealed(hidden) || RidgeVisible(0,hidden) || !RidgeVisible(0,farther) ||
                    AimRows(gun,false,grid,rank:true)!=hidden || AimRows(gun,false,null)!=farther ||
                    RidgeAim(gun,eyes:eyes)!=farther)
                    throw new InvalidOperationException("Nearest concealed scout displaced a legal shot");
                gun.Fire=FirePolicy.ArmedOnly;
                if(RidgeAim(gun,eyes:eyes)!=null) throw new InvalidOperationException("Unarmed fallback fired");
                // Both coordinates round into the cell to the right. Using
                // raw doubles for insertion would drop this boundary shot.
                int x=RidgeLayout.OriginX-layout.Margin+grid.Pitch;
                hidden.X=x-0.25;
                farther.X=x;
                grid.Build(this,Phase);
                var rows=new uint[grid.Words];
                grid.Targets(rows,x,hidden.MapY,0);
                var scan=new CandidateRows(rows,units.Count);
                bool found=false;
                for(int i=scan.Next();i>=0;i=scan.Next()) if(units[i]==hidden) found=true;
                if(!found || RidgeBody.Bound(hidden.Kind,Scale)!=0 || hidden.MapX!=x)
                    throw new InvalidOperationException("Rounded combat point lost its cell");
            }
            finally { EnterPhase(RidgePhase.Idle); }
        }

        internal bool CheckTargetTie(int heavy,int post)
        {
            var gun=Find(heavy)!;
            var first=Find(post)!;
            var other=RidgeAdd(first.Seat,first.Kind,(Round(first.X),Round(first.Y)),heading:first.Heading);
            // Reverse roster order so a first-hit shortcut picks the wrong ID.
            units.Remove(first);
            units.Add(first);
            var grid=new CandidateGrid();
            grid.Build(this,RidgePhase.Combat);
            if (first.Id>=other.Id || AimRows(gun,false,null)!=first || AimRows(gun,false,grid)!=first) return false;
            gun.AttackId=other.Id;
            return AimRows(gun,false,null)==other && AimRows(gun,false,grid)==other;
        }

        // The last slot changes sides without changing the clock, position,
        // hull or roster length. A stale seat mask must miss this first shot.
        internal bool CheckTargetTurnover(int heavy,int post)
        {
            var target=Find(heavy)!;
            var gun=Find(post)!;
            if (units[units.Count-1]!=target || !units.Remove(target)) return false;
            var ally=RidgeAdd(gun.Seat,target.Kind,(Round(target.X),Round(target.Y)));
            var grid=new CandidateGrid();
            grid.Build(this,RidgePhase.Combat);
            units.Remove(ally);
            units.Add(target);
            if (AimRows(gun,false,null)!=target || AimRows(gun,false,grid)==target) return false;
            grid.Build(this,RidgePhase.Combat);
            return AimRows(gun,false,grid)==target && AimRows(gun,false,null)==target;
        }

        // Compare actual candidate visits against the unfiltered grid, in
        // order, before the two fields run against the full per-tick scan.
        internal void CheckCombatGroups(bool dense)
        {
            var grid=new CandidateGrid();
            grid.Build(this,RidgePhase.Combat);
            Span<uint> rows=stackalloc uint[grid.Words];
            int before=0, after=0;
            foreach (var gun in units)
            {
                if (gun.Damage<=0 || gun.BuildTicks!=0) continue;
                grid.Targets(rows,Round(gun.X),Round(gun.Y),LiveReach(gun)+RidgeBody.Bound(gun.Kind,Scale));
                var all=new CandidateRows(rows,units.Count);
                var enemies=new CandidateRows(rows,units.Count,grid.ExcludeNonHostile(gun.Seat));
                for (int i=all.Next();i>=0;i=all.Next())
                {
                    ++before;
                    if (!Hostile(gun.Seat,units[i].Seat)) continue;
                    if (enemies.Next()!=i) throw new InvalidOperationException($"Missing target {i} for {gun.Id}");
                    ++after;
                }
                if (enemies.Next()!=-1) throw new InvalidOperationException($"Unexpected target for {gun.Id}");
            }
            if (after==0 || after>=before) throw new InvalidOperationException("Unexercised combat masks");
            Console.WriteLine($"Combat candidate visits dense={dense} before={before} after={after}");
        }

        // Staged opposing Scout files. Each centre starts at legal contact.
        // Place destinations beyond the opposing file so that a blocked
        // advance tries passing instead of holding for a shared endpoint.
        internal int StageOpposingFiles()
        {
            const Hull kind=Hull.Scout;
            int side=(int)Math.Ceiling(Math.Sqrt(CandidateGrid.MinRoster));
            if((side&1)!=0) ++side;
            int gap=Scale.Gap(kind,kind),reach=3*gap;
            (int X,int Y) ClearGround()
            {
                for(int x=RidgeLayout.OriginX-layout.Margin+reach;x+(side-1)*gap+reach<RidgeLayout.OriginX+layout.Margin;x+=gap)
                for(int y=layout.Top+gap;y+side*gap<layout.Bottom;y+=gap)
                    if(CurrentPassages.OpenTravel(kind,x-reach,y-gap,x+(side-1)*gap+reach,y+side*gap))
                        return (x,y);
                throw new InvalidOperationException("No open crossing for opposing files");
            }
            var start=ClearGround();
            var orders=new Directive[side*side];
            using(var edit=new Scenario.Edit(this))
            {
                for(int row=0;row<side;row++)
                for(int col=0;col<side;col++)
                {
                    int x=start.X+col*gap,y=start.Y+row*gap;
                    var actor=RidgeAdd(0,kind,(x,y));
                    int target=x+((col&1)==0 ? reach : -reach);
                    if(!RidgeOpen(actor,x,y) || !ClearWatchLane(0,kind,x,y,target,y))
                        throw new InvalidOperationException("Illegal Scout approach");
                    orders[row*side+col]=new Directive(Maneuver.March,actor.Id,target,y,flags:OrderFlags.Direct);
                }
            }
            foreach(var order in orders)
                if(!Apply(0,order)) throw new InvalidOperationException("Rejected Scout crossing");
            return orders.Length;
        }

        // Staged patrols. Keep the spread and dense topologies fixed across
        // capacity profiles. The survey and the issuing seat must both permit
        // the sweep. Alternate owners only after finding a complete lane.
        internal const int MarchTravelMm=1300;
        private const int SpreadPitchMm=8000, DensePitchMm=2450;
        private IEnumerable<(int Seat,int X,int Y,int Goal)> MarchingSlots(bool dense)
        {
            int pitch=dense ? DensePitchMm : SpreadPitchMm;
            if(pitch<Scale.Gap(Hull.Patrol,Hull.Patrol))
                throw new InvalidOperationException("Marching patrols would overlap at deployment");
            int rank=0;
            for(int y=layout.Bottom-4000; y>layout.Top+4000; y-=pitch)
            for(int x=dense ? RidgeLayout.OriginX+32000 : RidgeLayout.OriginX-layout.Margin+6000;
                x<RidgeLayout.OriginX+layout.Margin-6000; x+=pitch)
            {
                int seat=rank%SeatCount;
                int goal=x+((rank&1)==0 ? MarchTravelMm : -MarchTravelMm);
                if(!RidgeConvoy.Fits(CurrentPassages,Hull.Patrol,x,y) ||
                    !ClearWatchLane(seat,Hull.Patrol,x,y,goal,y) ||
                    !RidgeConvoy.Fits(CurrentPassages,Hull.Patrol,goal,y)) continue;
                yield return (seat,x,y,goal);
                rank++;
            }
        }

        internal int MarchingRoom(bool dense) => MarchingSlots(dense).Count();

        internal int StageMarchingLines(int crew,bool dense)
        {
            // A partial fixture would make a truncated order stream look
            // legal. Refuse it before changing the roster or the recording.
            var slots=MarchingSlots(dense).Take(crew).ToArray();
            if(slots.Length!=crew)
                throw new ArgumentOutOfRangeException(nameof(crew),crew,
                    $"Only {slots.Length} clear patrol lanes, dense={dense}");
            var ids=new int[slots.Length];
            using(var edit=new Scenario.Edit(this))
                for(int i=0;i<slots.Length;i++)
                {
                    var slot=slots[i];
                    ids[i]=RidgeAdd(slot.Seat,Hull.Patrol,(slot.X,slot.Y)).Id;
                }
            int accepted=0;
            for(int i=0;i<slots.Length;i++)
            {
                var slot=slots[i];
                var order=new Directive(Maneuver.March,ids[i],slot.Goal,slot.Y);
                if(Apply(slot.Seat,order)) ++accepted;
            }
            return accepted;
        }

        internal void CheckPreparedTreadStride(int patrol,(int X,int Y) start,(int X,int Y) goal)
        {
            var setup=CaptureCheckpoint().Restore();
            int otherLegs=CandidateGrid.MinRoster-1;
            if(setup.StageMarchingLines(otherLegs,dense:false)!=otherLegs)
                throw new InvalidOperationException("Missing legal supporting marches for the tread proposal.");
            var blocked=setup.CaptureCheckpoint().Restore();
            blocked.StageReach(patrol,start);
            var actor=blocked.Find(patrol)!;
            var ground=blocked.CurrentPassages;
            if(ground.TidalSupport(start.X,start.Y,out _) || !ground.TidalSupport(goal.X,goal.Y,out int tread) ||
                tread-ground.SupportGrade(start.X,start.Y)<=RidgeMap.CliffRise)
                throw new InvalidOperationException("Lost the unsupported tread transition for prepared travel.");

            // Deliberately retain the obsolete direct waypoint. The regular
            // order already tested the legal route around this side.
            actor.State=Work.Move;
            actor.TargetX=goal.X;
            actor.TargetY=goal.Y;
            actor.SetPath(new());
            actor.Path!.Push(goal);
            Compare(blocked,goal,allowed:false);
            Console.WriteLine("PASS prepared Patrol stride refused the raised deck side and matched ordered travel");

            var reached=setup.Find(patrol)!;
            var deckMap=setup.CurrentPassages;
            var onDeck=(X:reached.MapX,Y:reached.MapY);
            int length=reached.Speed/(2*Rate);
            foreach(ref readonly var deck in deckMap.TidalSpans)
            {
                if(!deck.Contains(onDeck.X,onDeck.Y)) continue;
                int dx=(int)Math.Round(deck.Cos*length),dy=(int)Math.Round(deck.Sin*length);
                foreach(int sign in new[]{-1,1})
                {
                    var next=(X:onDeck.X+sign*dx,Y:onDeck.Y+sign*dy);
                    if(next==onDeck || !deck.Contains(next.X,next.Y) ||
                        !RidgeConvoy.Clear(deckMap,reached.Kind,reached.X,reached.Y,next.X,next.Y)) continue;
                    Scenario.Order(setup,reached.Seat,new Directive(Maneuver.March,patrol,next.X,next.Y,
                        flags:OrderFlags.Direct|OrderFlags.Exact));
                    Compare(setup,next,allowed:true);
                    Console.WriteLine("PASS prepared and ordered Patrol strides advanced along the occupied tread");
                    return;
                }
            }
            throw new InvalidOperationException("No supported longitudinal stride from the reached deck position.");

            void Compare(Duel branch,(int X,int Y) target,bool allowed)
            {
                var cut=branch.CaptureCheckpoint();
                var prepared=cut.Restore();
                var ordered=cut.Restore();
                ordered.UseCandidateScans(true,true);
                int measured=0;
                var batch=prepared.marchBatch??=new MarchBatch();
                prepared.CheckOrderBatch(false,block=>
                {
                    if(batch.ExpectedTreadStride(block,patrol,target,allowed) is bool correct)
                        Interlocked.Exchange(ref measured,correct ? 1 : -1);
                });
                ordered.CheckOrderBatch(false,_=>{});
                var moved=prepared.Find(patrol)!;
                bool onTread=prepared.CurrentPassages.TidalSupport(moved.MapX,moved.MapY,out _);
                if(measured!=1 || onTread!=allowed || allowed && (moved.MapX,moved.MapY)!=target ||
                    !prepared.SaveState().SequenceEqual(ordered.SaveState()))
                    throw new InvalidOperationException($"Prepared tread stride disagreed with the ordered scan (allowed={allowed}).");
            }
        }

        private sealed partial class MarchBatch
        {
            internal bool? ExpectedTreadStride(int block,int patrol,(int X,int Y) goal,bool allowed)
            {
                int first=block*CandidateGrid.MinRoster;
                int end=Math.Min(first+CandidateGrid.MinRoster,legs.Count);
                for(int i=first;i<end;i++)
                {
                    if(legs.Rows[i].Id!=patrol) continue;
                    var (step,proof)=steps.Span[i];
                    return step.Distance>.001 && step.End && (step.X,step.Y)==goal &&
                        proof.Clear==allowed && (allowed || !proof.Ground);
                }
                return null;
            }
        }

        // Compare two snapshots of the same pass without moving the clock.
        // Move the first actor across whole cells to make a stale bucket
        // observable, even when normal movement would only advance 50 mm.
        internal bool CheckSweepMembership()
        {
            var grid=new CandidateGrid();
            int x=RidgeLayout.OriginX+48000, y=layout.Bottom-10000;
            var a=RidgeAdd(0,Hull.Patrol,(x-3*grid.Pitch,y));
            var b=RidgeAdd(1,Hull.Patrol,(x,y));
            int index=units.Count-2;
            var before=units.Select(u=>(u.X,u.Y)).ToArray();
            grid.Build(this,RidgePhase.Travel);
            a.X=x+3*grid.Pitch;
            bool Hit(CandidateGrid? g) => ConflictRows(b,b.X,b.Y,true,before,g)==a;
            if (!Hit(null) || Hit(grid)) return false;
            grid.Moved(this,index,a,before[index].X,before[index].Y);
            if (!Hit(grid) || ConflictRows(b,b.X,b.Y,false,default,grid)!=null) return false;
            // Rebuilt and incremental sweeps also agree when A stops on B.
            a.X=x;
            grid.Moved(this,index,a,before[index].X,before[index].Y);
            if (!Hit(grid)) return false;
            grid.Build(this,RidgePhase.Travel);
            if (!Hit(grid)) return false;
            units.Remove(a);
            grid.Build(this,RidgePhase.Travel);
            return Find(a.Id)==null && ConflictRows(b,b.X,b.Y,false,default,grid)==null;
        }

        internal bool CheckTargets(int first,int second)
        {
            var grid=new CandidateGrid();
            grid.Build(this,RidgePhase.Combat);
            foreach (var u in new[]{ Find(first)!,Find(second)! })
            {
                var scan=AimRows(u,false,null);
                if (scan?.Id!=(u.Id==first?second:first) || AimRows(u,false,grid)!=scan ||
                    AimRows(u,true,grid)!=AimRows(u,true,null)) return false;
            }
            return true;
        }
    }

    public static partial class DuelChecks
    {
        private static DuelView CompareSensors(Duel game,int seat,bool partitions=false)
        {
            long revision=game.Revision;
            var before=game.SaveState();
            var reference=game.SensorReport(seat,true);
            var local=game.SensorReport(seat,false,cold:partitions);
            var packet=SeatPacket(local.View);
            Require(SeatPacket(reference.View).SequenceEqual(packet) && revision==game.Revision &&
                before.SequenceEqual(game.SaveState()),$"Sensor report changed seat {seat} at {game.Tick}");
            Require(local.Probes<=reference.Probes,"Local sensors added sight tests");
            if (partitions)
            {
                // Give each schedule the same initial hints and the same
                // chance to reuse the last successful observer.
                var warm=game.SensorReport(seat,false);
                var two=game.SensorReport(seat,false,true,cold:true);
                var again=game.SensorReport(seat,false,true);
                Require(SeatPacket(two.View).SequenceEqual(packet) && SeatPacket(warm.View).SequenceEqual(packet) &&
                    SeatPacket(again.View).SequenceEqual(packet) && !game.HasSensorRun &&
                    before.SequenceEqual(game.SaveState()),"Partitioned sensor report changed");
                Require(two.Probes==local.Probes && again.Probes==warm.Probes,
                    $"Unequal cold or warm sight tests {local.Probes}/{warm.Probes} vs {two.Probes}/{again.Probes}");
                Require(local.Probes<reference.Probes,"Full formation did not remove sight tests");
                var ai=game.ControllerSensorWork(seat);
                Require(ai.Warm<=ai.Cold && ai.Cold==ai.Isolated && ai.Cold<local.Probes &&
                    game.SaveState().SequenceEqual(before),
                    $"Controller/diagnostic overlap seat {seat} probes {ai.Cold}/{ai.Warm}/{ai.Isolated}");
                Console.WriteLine($"Controller seat={seat} cold={ai.Cold} warm={ai.Warm} after diagnostic={ai.Isolated}");
                Console.WriteLine($"Sensor seat={seat} tick={game.Tick} probes={reference.Probes}->{local.Probes}->{warm.Probes} " +
                    $"workers=1/2 packet={ScenarioFiles.Hash(packet)}");
            }
            return local.View;
        }

        // Unstaged match. Both headquarters pay for their scouts, dispatch
        // them through real doors and rally on opposite approaches.
        // Use the same public deck for the meeting, with an approach
        // determined by the occupied HQ in each independent player report.
        private static (int X,int Y) SensorApproach(DuelView view)
        {
            var baseUnit=view.Units.First(c=>c.Seat==view.Seat && c.Kind==Hull.Base);
            int span=Enumerable.Range(0,view.Layout.SpanCount).First(view.Layout.Open);
            int end=RidgeBridgePermit.EndOf(view.Layout,span,baseUnit.X,baseUnit.Y);
            return view.Layout.Approach(span,end);
        }

        private static RecordedMatch PlayedSensors()
        {
            var cfg=CapacityRules(("fog",1),("startAlloy",2000),("Scout.ticks",30),("Scout.speedMm",3000),
                ("speedPercent",200),("sightPercent",200),("weatherTicks",0));
            var one=CapacityGame(cfg,false);
            var two=CapacityGame(cfg,false,one.CheckpointTerrain.DepositGround());
            Require(two.StartDraw==one.StartDraw && two.CheckpointTerrain.SameDeposits(one.CheckpointTerrain),
                "Sensor reference changed the opening or private deposits");
            using var a=one.Record(120,30,watch:true,seed:68231);
            using var b=two.Record(120,30,watch:true,seed:68231);
            using var run=new Duel.SensorRun(two);
            const int scouts=23;
            foreach (var game in new[]{one,two})
            {
                CapacityStart(game);
                for (int seat=0;seat<game.SeatCount;++seat)
                {
                    var v=game.View(seat);
                    int hq=v.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Base).Id;
                    var point=SensorApproach(v);
                    Scenario.Order(game,seat,new Directive(Maneuver.Rally,hq,point.X,point.Y));
                    Scenario.Order(game,seat,new Directive(Maneuver.Train,hq,(int)Hull.Scout));
                }
            }
            Require(run.NumericRows==0 && !two.SensorsCurrent,"Opening bypassed the short scan");
            // Each independent seat stream cold-reads its own survey.
            // Continue validating all private fields and comparing every byte.
            var feeds=Enumerable.Range(0,one.SeatCount)
                .Select(_=>(Direct:new SeatReceiver(),Split:new SeatReceiver())).ToArray();
            int expected=one.ActorMembership.Field+2*scouts+1;
            int contacts=0, moving=0;
            // Send a paid scout ahead from each HQ. Size the march from
            // the issued routes, including turns. Queue the full reserve
            // before the longer column enters sight of its approach.
            int hire=cfg.Duration(Hull.Scout), muster=scouts*hire;
            int reinforce=-1, limit=hire+muster;
            for(int step=0;step<limit;++step)
            {
                if(step==hire)
                {
                    int longest=0, approach=0;
                    for(int seat=0;seat<one.SeatCount;++seat)
                    {
                        var scout=Own(one,seat,Hull.Scout);
                        var goal=SensorApproach(one.View(seat));
                        int turns=one.OrderedNorth(scout.Id).Length;
                        int travel=OrderedTravelTicks(one,seat,scout.Id,goal);
                        longest=Math.Max(longest,travel+turns);
                        approach=Math.Max(approach,(cfg.Sight(Hull.Scout)*Duel.Rate+scout.Speed-1)/scout.Speed);
                        Console.WriteLine($"Sensor lead seat={seat} travel={travel} turns={turns} target={goal}");
                    }
                    reinforce=hire+Math.Max(0,longest-muster-approach);
                    limit=hire+2*longest+muster;
                }
                if(step==reinforce)
                {
                    foreach(var game in new[]{one,two})
                    for(int seat=0;seat<game.SeatCount;++seat)
                    {
                        int hq=Own(game,seat,Hull.Base).Id;
                        for(int i=1;i<scouts+seat;++i)
                            Scenario.Order(game,seat,new Directive(Maneuver.Train,hq,(int)Hull.Scout));
                    }
                    Console.WriteLine($"Sensor reinforcements at tick {one.Tick}, actors due={expected}");
                }
                one.Step(); two.Step();
                if (one.Tick%Duel.Rate!=0) continue;
                contacts=moving=0;
                for (int seat=0;seat<one.SeatCount;++seat)
                {
                    var v=one.View(seat);
                    var feed=feeds[seat];
                    Require(feed.Direct.ReadSnapshot(v).SequenceEqual(feed.Split.ReadSnapshot(two.View(seat))),
                        $"Live seat {seat} drift at {one.Tick}");
                    if (v.Units.Any(c=>c.Seat!=seat)) ++contacts;
                    moving+=v.Units.Count(c=>c.Seat==seat && c.Kind==Hull.Scout && c.State==Work.Move);
                }
                Require(one.SaveState().SequenceEqual(two.SaveState()),$"Live authority drift at {one.Tick}");
                if(one.Tick%(60*Duel.Rate)==0) Console.WriteLine(
                    $"Sensor march tick={one.Tick} actors={one.ActorMembership.Field} moving={moving} contacts={contacts}");
                if (one.ActorMembership.Field==expected && contacts==one.SeatCount && moving>0) break;
            }
            Require(one.ActorMembership.Field==expected && contacts==one.SeatCount && moving>0 && run.Joined>0,
                $"Paid scouts at {one.Tick} actors={one.ActorMembership.Field}/{expected} contacts={contacts} moving={moving}");
            var bytes=a.Capture().Encode();
            Require(bytes.SequenceEqual(b.Capture().Encode()),"Paid opening histories changed");
            var played=RecordedMatch.Decode(bytes);
            played.Verify();
            Require(!played.Staged && played.Seed==68231,"Sensor opening used a fixture");
            Console.WriteLine($"Sensor paid tick={one.Tick} actors={expected} movingScouts={moving} " +
                $"inputs={played.InputCount} batches={run.Joined} archive={ScenarioFiles.Hash(bytes)}");
            return played;
        }

        private static void SensorTrace()
        {
            var opening=PlayedSensors();
            SensorSchedules(opening);
            var practice=opening.Practice(opening.EndTick);
            using var origin=practice.Record(12,3,watch:true);
            var prefix=origin.Capture();
            var one=prefix.Fork(prefix.EndTick);
            var two=prefix.Fork(prefix.EndTick);
            using var a=one.Continue(prefix);
            using var b=two.Continue(prefix);
            var directSeat=new SeatReceiver();
            var splitSeat=new SeatReceiver();
            int stops=0;
            void Same()
            {
                ++stops;
                // Solo only sends the player packet. Compare the controller's
                // filtered contact order locally, including acquisition IDs.
                Require(directSeat.ReadSnapshot(one.View(0)).SequenceEqual(splitSeat.ReadSnapshot(two.View(0))) &&
                    one.View(1).Units.Select(c=>(c.Id,c.X,c.Y,c.Sighting,c.SeenFrom,c.SeenAfter))
                    .SequenceEqual(two.View(1).Units.Select(c=>(c.Id,c.X,c.Y,c.Sighting,c.SeenFrom,c.SeenAfter))),
                    $"Sensor report drift at {one.Tick}/{a.InputCount}");
                Require(a.InputCount==b.InputCount && one.Operation==two.Operation &&
                    one.SaveState().SequenceEqual(two.SaveState()),$"Sensor authority drift at stop {stops}");
            }
            void OrderBoth(int seat,Directive order,bool expected=true)
            {
                Require(one.Apply(seat,order)==expected && two.Apply(seat,order)==expected,
                    $"Sensor trace order {order.Action} at {one.Tick}");
                Same();
            }
            void StepBoth()
            {
                one.Think(1); two.Think(1);
                one.Step(); two.Step(); Same();
            }
            using (var unavailable=new Duel.SensorRun(two,false))
            {
                Same();
                Require(unavailable.Fallback==two.SeatCount && unavailable.Started==0,
                    "Unavailable worker did not take the direct path");
            }
            int pending;
            var run=new Duel.SensorRun(two);
            using (run)
            {
                for (int i=0;i<4;++i) StepBoth();
                OrderBoth(0,new Directive(Maneuver.Pause,1));
                int held=one.Tick;
                StepBoth();
                OrderBoth(1,new Directive(Maneuver.Pause),false);
                OrderBoth(0,new Directive(Maneuver.Tune,RidgeConfig.FogIndex,0,one.ConfigRevision));
                Require(!two.SensorsCurrent,"Fog-off report retained sensor work");
                OrderBoth(0,new Directive(Maneuver.Tune,RidgeConfig.FogIndex,1,one.ConfigRevision));
                OrderBoth(0,new Directive(Maneuver.Step));
                pending=a.InputCount;
                Require(one.Tick==held && two.StepPending,"Paused inputs advanced the sensor clock");
                var cold=Duel.RestoreState(two.SaveState());
                Require(!cold.HasSensorRun && !cold.SensorsCurrent,"Restored a worker or frozen sensor read");
                using (var resumed=new Duel.SensorRun(cold))
                {
                    cold.Think(1); cold.Step(); StepBoth();
                    Require(cold.Tick==held+1 && cold.Paused && cold.SaveState().SequenceEqual(one.SaveState()) &&
                        SeatPacket(cold.View(0)).SequenceEqual(SeatPacket(Duel.RestoreState(one.SaveState()).View(0))) &&
                        resumed.Joined>0,"Saved step or fresh sensor ownership diverged");
                }
                OrderBoth(0,new Directive(Maneuver.Pause,0));
                for (int i=0;i<20;++i) StepBoth();
            }
            Require(!two.HasSensorRun && run.Joined>2 && run.Joined==run.Started && run.Probes>0 &&
                run.WorkerRows>0 && run.WorkerRows<run.NumericRows,"Unjoined or unused sensor partition");
            Same();
            using (var again=new Duel.SensorRun(two))
            {
                Same();
                Require(again.Joined==two.SeatCount,"Sensor dispatch did not re-enter");
            }
            var bytes=a.Capture().Encode();
            Require(bytes.SequenceEqual(b.Capture().Encode()),"Recorded command, result or tick trace changed");
            var played=RecordedMatch.Decode(bytes);
            played.Verify();
            Require(!played.Staged && played.Fork(prefix.EndTick+4,pending).StepPending,
                "Replay lost the pending step");
            SensorPlayback(played,prefix);
            Console.WriteLine($"Sensor live actors={one.ActorMembership.Field} ticks={prefix.EndTick}..{one.Tick} " +
                $"inputs={played.InputCount} stops={stops} batches={run.Joined} workerRows={run.WorkerRows}/{run.NumericRows} " +
                $"probes={run.Probes} archive={ScenarioFiles.Hash(bytes)} state={played.FinalFingerprint}");
        }

        // Reuse the paid scouts. A second legal order overwrites a one-operation
        // fault on the same tick, before the next recorded fingerprint.
        private static void SensorSchedules(RecordedMatch opening)
        {
            var game=opening.Fork(opening.EndTick);
            using var capture=game.Record(8,4,watch:true,seed:opening.Seed);
            int hq=Own(game,0,Hull.Base).Id;
            var goal=SensorApproach(game.View(0));
            Order(game,0,Maneuver.Rally,hq,goal.X,goal.Y);
            Advance(game,2);
            int faultTick=game.Tick;
            Order(game,0,Maneuver.Rally,hq,goal.X,goal.Y);
            Advance(game,2);
            var match=capture.Capture();
            Require(!match.Staged && match.Marks[1].Tick>faultTick,"Sensor control needs a gap between marks");
            foreach (int seed in new[]{11,7237})
            {
                int owner=0,worker=0,concurrent=0;
                void Observe(Duel trial,bool inject)
                {
                    var schedule=new Random(seed);
                    var direct=match.Open(match.StartTick,0);
                    var feeds=Enumerable.Range(0,trial.SeatCount)
                        .Select(_=>(Direct:new SeatReceiver(),Split:new SeatReceiver())).ToArray();
                    if (inject) trial.InjectRallyOffset(hq,faultTick,RidgePhase.Combat);
                    trial.PhaseChanged+=phase=>
                    {
                        if (phase!=RidgePhase.Idle) return;
                        var (end,count,_)=ReplayDivergence.Next(match,direct);
                        direct.Advance(end,count);
                        using (var run=new Duel.SensorRun(trial,schedule:schedule))
                        {
                            for (int seat=0;seat<trial.SeatCount;++seat)
                            {
                                var reference=direct.Game.SensorReport(seat,true).View;
                                // Only the owner sees the changed rally coordinate.
                                if (inject && end==faultTick && count==1 && seat==0)
                                    ++reference.Units.Single(u=>u.Id==hq).RallyX;
                                var feed=feeds[seat];
                                Require(feed.Direct.ReadSnapshot(reference).SequenceEqual(feed.Split.ReadSnapshot(trial.InspectPhaseView(seat))),
                                    $"Sensor packet seed {seed}, tick {end}/{count}, seat {seat}");
                            }
                            Require(run.Joined==trial.SeatCount && run.Fallback==0,"Seeded split did not run");
                            owner+=run.OwnerFirst;
                            worker+=run.WorkerFirst;
                            concurrent+=run.Joined-run.OwnerFirst-run.WorkerFirst;
                        }
                        Require(!trial.HasSensorRun && !trial.SensorsCurrent,"Sensor schedule survived reset");
                    };
                }
                Require(ReplayDivergence.First(match,d=>Observe(d,false))==null && owner>0 && worker>0 && concurrent>0,
                    $"Seed {seed} missed a completion order or changed authority");
                var recovered=match.Open(match.StartTick,0);
                Observe(recovered.Game,true);
                recovered.Advance(match.EndTick,match.InputCount);
                Require(recovered.Game.SaveState().SequenceEqual(game.SaveState()),"Transient fault failed to clear");
                var diff=ReplayDivergence.First(match,d=>Observe(d,true));
                Require(diff!=null && diff.Tick==faultTick && diff.Applied==1 && diff.RelatedInput==0 &&
                    diff.Phase==RidgePhase.Travel && diff.Field==new ReplayDivergence.Field(hq,"RallyX",goal.X,goal.X+1),
                    $"Missed transient divergence, seed {seed}, tick {faultTick}/1: {diff}");
                Console.WriteLine($"PASS sensor seed={seed} ownerFirst={owner} workerFirst={worker} concurrent={concurrent} " +
                    $"tick={diff!.Tick}/{diff.Applied} {diff.Phase} actor={hq} {diff.Field} recovered={match.EndTick}");
            }
        }

        private static void SensorPlayback(RecordedMatch played,RecordedMatch prefix)
        {
            var direct=new RidgeWatch(played);
            var split=new RidgeWatch(played);
            foreach (int speed in new[]{10,37,80})
            {
                foreach (var watch in new[]{direct,split})
                {
                    watch.Seek(prefix.EndTick,prefix.InputCount);
                    watch.SpeedTenths=speed;
                    watch.PlaybackPaused=false;
                }
                // A seek starts three independent streams at the new cursor.
                var directSeat=new SeatReceiver();
                var splitSeat=new SeatReceiver();
                var referenceSeat=new SeatReceiver();
                using var run=new Duel.SensorRun(split.WatchFixture);
                for (int frame=0;frame<60 && !direct.Finished;++frame)
                {
                    direct.Advance(33791);
                    split.Advance(973);
                    split.Advance(32818);
                    // Playback projects frozen knowledge. Exercise the independent
                    // partitioned reader explicitly, keeping the other schedule clean.
                    int joined=run.Joined;
                    var actual=splitSeat.ReadSnapshot(split.Observe(0));
                    Require(run.Joined==joined,"Playback consulted the diagnostic sensor reader");
                    var game=split.WatchFixture;
                    var expected=game.CanWatch ? game.WatchReport(0) : game.View(0);
                    Require(direct.Tick==split.Tick && direct.Applied==split.Applied &&
                        direct.WatchFixture.SaveState().SequenceEqual(game.SaveState()) &&
                        directSeat.ReadSnapshot(direct.Observe(0)).SequenceEqual(actual) &&
                        actual.SequenceEqual(referenceSeat.ReadSnapshot(expected)),
                        $"Observation schedule changed the replay at {speed}/{frame}");
                }
                Require(direct.Finished && split.Finished && run.Joined>0 &&
                    ScenarioFiles.Hash(split.WatchFixture.SaveState())==played.FinalFingerprint,
                    $"Sensor replay did not settle at {speed}");
            }
        }

        // Fixed 1,000-mobile workload from the production ladder. Preserve
        // the ordinary host policy, map and exact orders when storage grows.
        // Also run the full clear lane set under the raised policy. Synthetic
        // grid tests separately cover the last installed contact.
        private const int ScanWorkload = 1_000;
        private const int ScanPerSeat = ScanWorkload/Limit.PairedSeats;
        private static readonly int[] ScanPolicies = new[] { ScanPerSeat, Limit.Mobile }.Distinct().ToArray();

        private static int StageScanMarch(Duel game,bool dense)
        {
            int requested=game.SeatCount*game.Config.Capacity;
            int room=game.MarchingRoom(dense);
            int count=Math.Min(requested,room);
            Require(count>=ScanWorkload && (requested==ScanWorkload || count>ScanWorkload),
                $"Lost patrol lanes {count}/{requested}, dense={dense}");
            // A deliberately impossible placement must fail before the
            // first actor or order, even on an ordinary storage profile.
            var before=game.SaveState();
            bool refused=false;
            try { game.StageMarchingLines(room+1,dense); }
            catch(ArgumentOutOfRangeException ex) when(ex.ParamName=="crew" && ex.ActualValue is int n && n==room+1)
            { refused=true; }
            Require(refused && game.SaveState().SequenceEqual(before),"An oversized march altered the field");
            int accepted=game.StageMarchingLines(count,dense);
            Require(accepted==count,$"Incomplete patrol march {accepted}/{count}, dense={dense}");
            Console.WriteLine($"Staged march dense={dense} policy={requested} clear={room} refused={room+1} accepted={accepted}");
            return accepted;
        }

        // The original 478 x 108 survey fits fewer than 1,000 patrols at
        // eight-metre intervals, even before terrain or buildings. Keep the
        // spacing for long-range parity and use the current playable board.
        private static Duel MarchingField(RidgeConfig config, bool dense, int perSeat=Limit.Mobile)
        {
            var rules = config.ToArray();
            rules[GridField("capacity")] = perSeat;
            Require(RidgeConfig.TryCreate(rules,out var host),"Full formation settings");
            if (dense) return CapacityGame(host,solo:false);
            Require(RidgeMap.TryRollBoard(68231,false,host.CoverCount,null,out var board),
                "Missing playable survey for spread formation");
            return CapacityGame(host,solo:false,survey:board);
        }

        private static void BuildingSensorChecks()
        {
            var rules=CapacityRules(("fog",1),("sightPercent",50),("highSight",0));
            var setup=ScaleBattle(rules,map:RidgeMap.Generate(68231));
            setup.StageSensorReserve();
            int reach=rules.Sight(Hull.Heavy);
            var lot=ScaleLot(setup,Hull.Base,reach+1);
            (int X,int Y) Position(int gap)=>lot.ToWorld(-lot.LocalHalfX-gap,0);
            int house=setup.StageScaleActor(1,Hull.Base,(lot.X,lot.Y),hold:true);
            int eye=setup.StageScaleActor(0,Hull.Heavy,Position(reach+1),hold:true);
            // Sample one actual wing face on both sides of the sight
            // boundary. Its east stand can be wet or hidden by the hall.
            var owner=setup.View(1);
            var wing=owner.HomeWorks.Service(1,owner.Layout);
            var hall=owner.WorksFor(1).Footprint(1,Side.Custodians);
            bool WingStand(int index,int gap)
            {
                var p=wing.ExitAt(index,gap);
                var face=wing.Nearest(p.X,p.Y);
                return setup.OpenForStage(eye,p.X,p.Y) && hall.Distance(p.X,p.Y)>gap &&
                    owner.Layout.FireLine(p.X,p.Y,face.X,face.Y);
            }
            int stand=Enumerable.Range(0,RidgeSite.ExitCount)
                .First(i=>WingStand(i,reach) && WingStand(i,reach+1));
            var snapshot=setup.SaveState();
            var grid=Duel.RestoreState(snapshot);
            var scan=Duel.RestoreState(snapshot);
            long serial=0;
            void Sample(RidgePhase phase,int gap,bool service=false)
            {
                var point=service ? wing.ExitAt(stand,gap) : Position(gap);
                foreach(var d in new[]{grid,scan}) d.SetObserverFixture(eye,point);
                int full=scan.MapProbes(phase,true), tested=grid.MapProbes(phase,false);
                Require(tested<full,$"Building observers scanned the full reserve at {phase}: {tested}/{full}");
                Require(grid.SaveState().SequenceEqual(scan.SaveState()),"Building memory changed the simulation");
                for(int seat=0;seat<grid.SeatCount;seat++)
                {
                    var v=grid.View(seat);
                    Require(SeatPacket(v).SequenceEqual(SeatPacket(scan.View(seat))),"Building observation changed a packet");
                    if(seat!=0) continue;
                    var live=v.Units.SingleOrDefault(c=>c.Id==house);
                    bool known=v.Layout.Structures.Any(s=>s.Id==house);
                    Require((live!=null)==(!service && gap<=reach) && known==(live!=null || serial!=0),
                        "A building face, hidden lot or remembered wall changed");
                    bool visible=service && gap<=reach;
                    Require((v.WorksFor(1).Phase!=SitePhase.None)==visible &&
                        v.Layout.Supports.Any(s=>s.Seat==1)==visible,"Service wing lost or leaked the district");
                    if(live==null) continue;
                    Require(live.Sighting>serial,"Reacquisition kept the previous sighting");
                    serial=live.Sighting;
                }
            }
            // One tick, same roster. Each pass must rebuild from the current
            // rounded origins and keep memory separate from live contacts.
            Sample(RidgePhase.Observation,reach+1);
            Sample(RidgePhase.FinalObservation,reach);
            Sample(RidgePhase.Observation,reach+1);
            Sample(RidgePhase.FinalObservation,reach);
            Sample(RidgePhase.Observation,reach,service:true);
            Sample(RidgePhase.FinalObservation,reach+1,service:true);
        }

        private static void SensorFormation(RidgeConfig cfg,int perSeat)
        {
            var field=MarchingField(cfg,false,perSeat);
            byte[] opening;
            using(var capture=Scenario.Record(field,seed:ScenarioRules.DefaultSeed))
            {
                CapacityStart(field);
                field.StageScaleDuel();
                int orders=StageScanMarch(field,false);
                var history=capture.Capture();
                history.Verify();
                opening=field.SaveState();
                Require(history.Staged && history.Inputs.Count(a=>a.Accepted && a.Order.Action==Maneuver.March)==orders &&
                    history.Fork(field.Tick).SaveState().SequenceEqual(opening),"Sensor formation replay changed");
            }
            Duel.RestoreState(opening).CheckObserverOrigins();
            Duel.RestoreState(opening).CheckGroupSight();
            // All four phases can request a private view for production,
            // crew operations or the last chance to buy a unit.
            var directOrders=Duel.RestoreState(opening);
            var localOrders=Duel.RestoreState(opening);
            foreach(var phase in new[]{RidgePhase.Command,RidgePhase.Standing,RidgePhase.Intents,RidgePhase.End})
                for(int seat=0;seat<field.SeatCount;seat++)
                {
                    var plain=directOrders.OrderReport(seat,phase,true);
                    var indexedOrder=localOrders.OrderReport(seat,phase,false);
                    Require(indexedOrder.Probes<plain.Probes && SeatPacket(plain.View).SequenceEqual(SeatPacket(indexedOrder.View)),
                        $"Order report {phase} seat {seat} sight checks {plain.Probes}->{indexedOrder.Probes}");
                }
            var ordered=Duel.RestoreState(opening);
            var shared=Duel.RestoreState(opening);
            var cost=ordered.DisclosureProbes(true);
            var reduced=shared.DisclosureProbes(false);
            Require(ordered.SaveState().SequenceEqual(shared.SaveState()),"Shared volley changed the field");
            for(int seat=0;seat<ordered.SeatCount;seat++)
            {
                var a=ordered.View(seat);
                var b=shared.View(seat);
                Require(a.Events.Length>0 && SeatPacket(a).SequenceEqual(SeatPacket(b)) &&
                    a.Units.Select(c=>(c.Sighting,c.SeenFrom,c.SeenAfter))
                        .SequenceEqual(b.Units.Select(c=>(c.Sighting,c.SeenFrom,c.SeenAfter))),
                    "Omitted volley changed an event or sighting");
            }
            Require(reduced.Volley<cost.Volley && reduced.Gap==0 && cost.Gap==0,
                $"Expected fewer volley probes and no deferred disclosure probes {cost} -> {reduced}");
            Console.WriteLine($"Volley and gap sight tests {cost} -> {reduced}");
            var reference=Duel.RestoreState(opening);
            int baseline=reference.MapProbes(RidgePhase.Engineering,true);
            int indexed=field.MapProbes(RidgePhase.Engineering,false);
            Require(indexed<baseline,$"Passage observation scanned every origin {indexed}/{baseline}");
            Require(field.SaveState().SequenceEqual(reference.SaveState()),"Indexed passage memory changed");
            for (int seat=0;seat<field.SeatCount;++seat) CompareSensors(field,seat,true);
            var brute=Duel.RestoreState(field.SaveState());
            brute.UseCandidateScans(blockers:true,shooters:true);
            field.Step(); brute.Step();
            Require(field.LastCandidateBuild==RidgePhase.Combat && brute.LastCandidateBuild==RidgePhase.Idle &&
                field.SaveState().SequenceEqual(brute.SaveState()),"Combat under fog diverged from the full scan");
            Require(!field.SensorsCurrent,"Step kept the idle sensor read");
            var cold=Duel.RestoreState(field.SaveState());
            for (int seat=0;seat<field.SeatCount;++seat)
            {
                var packet=SeatPacket(CompareSensors(field,seat,true));
                Require(packet.SequenceEqual(SeatPacket(brute.SensorReport(seat,true).View)),"Combat changed a filtered report");
                Require(packet.SequenceEqual(SeatPacket(CompareSensors(cold,seat))),
                    "Cold sensor report mismatch");
            }
        }

        // Both listeners are 24 m apart with only 10 m of optical reach.
        // An exposed radio may add one compass sector. Every surrounding
        // byte, including remembered contacts and order feedback, stays put.
        private static void ForestSignals()
        {
            var rules=CapacityRules(("fog",1),("jamRadius",30000),("scanRadius",26000),
                ("engineHearing",24000),("cutHearing",30000),("Scout.sightMm",10000));
            var blind=CapacityGame(rules,false);
            CapacityStart(blind);
            blind.StageScaleDuel();
            blind.StageSensorReserve();
            Scenario.Audience(blind);
            int listener=blind.SpanFixture(0,Hull.Scout,0,-12000);
            int signal=blind.SpanFixture(1,Hull.Scout,0,12000);
            var quiet=CompareSensors(blind,0);
            Require(quiet.Units.All(c=>c.Id!=signal) && quiet.ForestCues.Length==0 &&
                blind.Apply(1,new Directive(Maneuver.Signal,signal,1)),"Unseen signal control failed");
            var noisy=CompareSensors(blind,0);
            var old=SeatPacket(quiet,out _,quiet);
            var bytes=SeatPacket(noisy,out var read,quiet);
            var cue=read.ForestCues.Single();
            int at=0;
            while(at<old.Length && bytes[at]==old[at]) ++at;
            Require(noisy.Units.Single(c=>c.Id==listener).JammerId==0 && read.ReportedContact(signal)==null &&
                cue.Observer==listener && cue.Kind==ForestCueKind.Scan && !cue.Focused && cue.Bearing=="E" &&
                bytes.Length==old.Length+5 && at<old.Length && old[at]==0 && bytes[at]==1 && bytes[at+1]==18 &&
                System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at+2))==listener &&
                old.AsSpan(at+1).SequenceEqual(bytes.AsSpan(at+6)),"A bearing disclosed more than the listener and sector");
            void Reject(int offset,byte value)
            {
                var bad=(byte[])bytes.Clone();
                bad[at+offset]=value;
                using var stream=new System.IO.MemoryStream(bad);
                using var reader=new System.IO.BinaryReader(stream);
                Require(reader.ReadByte()==DuelWire.Playing,"Bearing fixture had no seat packet");
                try { DuelWire.ReadView(reader,quiet,noisy.Layout.Scale); }
                catch(System.IO.InvalidDataException) { return; }
                throw new InvalidOperationException("Accepted a malformed or unauthorized bearing");
            }
            Reject(0,byte.MaxValue);
            Reject(1,byte.MaxValue);
            Reject(1,24); // Private receiver did not emit a scan.
            Reject(2,(byte)signal);
            var active=blind.View(1);
            var focus=active.ForestCues.Single();
            int guard=active.Units.First(c=>c.Seat==1 && c.Kind==Hull.Patrol).Id;
            Require(focus.Observer==signal && focus.Focused && focus.Bearing=="W" &&
                active.ReportedContact(listener)==null && blind.ControllerCues(0).SequenceEqual(read.ForestCues) &&
                blind.ControllerCues(1).SequenceEqual(active.ForestCues) &&
                !blind.Apply(1,new Directive(Maneuver.Attack,guard,listener)),
                "Scan created a precision lock or exposed different controller facts");
            var live=blind.WatchPublisher();
            var first=live();
            Require(first.View(RidgeWatch.All).ForestCues.Length==0 &&
                first.View(0).ForestCues.SequenceEqual(read.ForestCues) &&
                first.View(1).ForestCues.SequenceEqual(active.ForestCues),"Audience changed a bearing");
            Require(blind.Apply(1,new Directive(Maneuver.Signal,signal,0)) &&
                SeatPacket(blind.View(0),out _,quiet).SequenceEqual(old) &&
                live().View(0).ForestCues.Length==0 && first.View(0).ForestCues.Length==1,
                "Stopped signal persisted or rewrote a published bearing");
            var start=blind.View(1).ReportedContact(signal)!;
            Require(blind.Apply(1,new Directive(Maneuver.March,signal,start.X-2000,start.Y)) &&
                blind.View(0).ForestCues.Length==0,"An intent alone made engine noise");
            blind.Step();
            var moved=blind.View(0);
            var motor=moved.ForestCues.Single();
            Require(motor.Kind==ForestCueKind.Engine && motor.Observer==listener && motor.Bearing=="E" &&
                moved.ReportedContact(signal)==null && blind.View(1).ReportedContact(signal)!.X<start.X &&
                SeatPacket(moved,out _,quiet).SequenceEqual(SeatPacket(Duel.RestoreState(blind.SaveState()).View(0),out _,quiet)),
                "Motion or checkpoint lost the engine bearing");
            Order(blind,1,Maneuver.Stop,signal);
            blind.Step();
            Require(blind.View(0).ForestCues.Length==0,"Quiet tick kept engine noise");

            // Use a real working face and actual worker orders. Stage the
            // listening scout on open ground within earshot but beyond sight.
            var survey=quiet.Layout.Survey;
            int grove=CuttingStand(survey,1);
            int worker=AtWood(blind,survey,1,grove,RidgeSite.Access);
            var hand=blind.View(1).ReportedContact(worker)!;
            int hearer=0;
            foreach(var (dx,dy) in new (int,int)[]{(24000,0),(-24000,0),(0,24000),(0,-24000),
                (16000,16000),(-16000,16000),(16000,-16000),(-16000,-16000)})
            {
                int x=hand.X+dx,y=hand.Y+dy;
                if(!RidgeConvoy.Fits(survey,Hull.Scout,x,y) || !blind.OpenProjectStand(Hull.Scout,x,y)) continue;
                hearer=blind.StageScaleActor(0,Hull.Scout,(x,y));
                break;
            }
            Require(hearer!=0 && blind.View(0).ReportedContact(worker)==null,"Missing blind cutting witness");
            Order(blind,1,Maneuver.ClearSite,worker,grove);
            Require(blind.View(0).ForestCues.Length==0,"Intent disclosed future clearing");
            blind.Step();
            var cut=blind.View(0);
            Require(cut.ForestCues.Any(c=>c.Kind==ForestCueKind.Cutting && !c.Focused && c.Observer==hearer) &&
                cut.ReportedContact(worker)==null && !cut.Layout.Cleared(grove) &&
                blind.ControllerCues(0).SequenceEqual(cut.ForestCues),"Hidden cut failed to stay directional");
            Order(blind,1,Maneuver.Stop,worker);
            Require(blind.View(0).ForestCues.Length==0,"Cancelled cut kept a bearing");
            int seen=blind.SpanFixture(0,Hull.Worker,0,8000);
            Require(blind.View(1).ReportedContact(seen)!=null &&
                blind.Apply(1,new Directive(Maneuver.Attack,guard,seen)),
                "The same gun could not focus a genuinely seen actor");
        }

        private static void SensorChecks()
        {
            BuildingSensorChecks();
            var cfg=CapacityRules(("fog",1),("weatherTicks",300),("nightSight",50),("highSight",50));
            var ranking=CapacityGame(cfg,false);
            CapacityStart(ranking);
            ranking.StageScaleDuel();
            ranking.CheckRankedFire();
            var salvage=CapacityGame(cfg,false);
            CapacityStart(salvage);
            salvage.StageScaleDuel();
            salvage.CheckSalvageSight();
            foreach(int perSeat in ScanPolicies) SensorFormation(cfg,perSeat);

            foreach (int gap in new[]{9500,9501})
            {
                var d=ScaleBattle(CapacityRules(("fog",1),("sightPercent",50)));
                d.StageSensorReserve();
                var lot=ScaleLot(d,Hull.Base,gap);
                int hq=d.StageScaleActor(1,Hull.Base,(lot.X,lot.Y),hold:true);
                int gun=d.StageScaleActor(0,Hull.Heavy,lot.ToWorld(-lot.LocalHalfX-gap,0));
                Require(CompareSensors(d,0).Units.Any(c=>c.Id==hq)==(gap==9500) &&
                    CompareSensors(d,1).Units.All(c=>c.Id!=gun),"Sight origin or target rim changed");
            }

            var edge=CapacityGame(cfg,false);
            CapacityStart(edge);
            edge.StageScaleDuel();
            edge.StageSensorReserve();
            int scout=edge.AtScreen(0,0,Hull.Scout,13500,0);
            int hidden=edge.AtScreen(0,1,Hull.Scout,cfg.EdgeDepth,0);
            int emitter=edge.AtScreen(0,1,Hull.Scout,1000,3000);
            Require(CompareSensors(edge,0).Units.Any(c=>c.Id==hidden) &&
                CompareSensors(edge,1).Units.Single(c=>c.Id==hidden).Concealed,"Unjammed fringe control failed");
            // Lose a long scan and regain it without publishing or moving.
            // Then stop the other scout first, changing which seat loses contact.
            var initial=Actor(edge,0,hidden);
            var observer=Actor(edge,0,scout);
            void Depart(int seat,Contact c) => March(edge,seat,c.Id,(c.X,c.Y));
            Depart(0,observer);
            Order(edge,0,Maneuver.Stop,scout);
            Require(!edge.SensorsCurrent && !edge.HasSightGap(0) && edge.KnowsActor(0,hidden),
                "A committed rescan used a stale private report");
            var rescan=Actor(edge,0,hidden);
            Require(!rescan.SameSighting(initial),"March bridged an unpublished scan loss");
            Depart(1,rescan);
            Depart(0,observer);
            Require(Actor(edge,0,hidden).SameSighting(rescan),"An exposed scout lost contact");
            Order(edge,1,Maneuver.Stop,hidden);
            Order(edge,0,Maneuver.Stop,scout);
            var returned=Actor(edge,0,hidden);
            Require(!returned.SameSighting(rescan),"Stopping in cover bridged a sighting");
            // Populate the scanner's list with the rival out of cover.
            // Re-conceal within the scan, then drop it before either seat
            // publishes. The previous list must be rebuilt on that stop.
            Depart(1,returned);
            Depart(0,observer);
            Order(edge,0,Maneuver.Stop,scout);
            Order(edge,1,Maneuver.Stop,hidden);
            Depart(0,observer);
            Order(edge,0,Maneuver.Stop,scout);
            Require(!Actor(edge,0,hidden).SameSighting(returned),"A new concealment reused the exposed list");

            Require(edge.Apply(1,new Directive(Maneuver.Signal,emitter,1)) && !edge.SensorsCurrent,
                "Same-tick signal retained a sensor read");
            var jammed=CompareSensors(edge,0);
            Require(jammed.Units.All(c=>c.Id!=hidden) && jammed.Units.Single(c=>c.Id==scout).JammerId==emitter,
                "Hidden scout or jammer changed");

            edge.CheckStaleObserver(0,hidden);
            Duel.RestoreState(edge.SaveState()).CheckConcealedFocus(hidden);

            ForestSignals();

            var slope=CapacityGame(cfg,false);
            CapacityStart(slope);
            slope.StageScaleDuel();
            slope.StageSensorReserve();
            int crest=RidgeLayout.OriginX+RidgeLayout.InnerCrest;
            var ground=slope.View(0).Layout;
            int y=Enumerable.Range(0,(ground.Bottom-ground.Top)/1000).Select(i=>ground.Top+1000*i)
                .First(row=>ground.Clear(crest,row,crest-24000,row) && ground.FireLine(crest,row,crest-24000,row));
            int lookout=slope.StageScaleActor(0,Hull.Patrol,(crest,y));
            int low=slope.StageScaleActor(1,Hull.Worker,(crest-24000,y));
            slope.CheckGradeBand(lookout);
            var down=CompareSensors(slope,0);
            var up=CompareSensors(slope,1);
            Require(down.Units.Any(c=>c.Id==low) && up.Units.All(c=>c.Id!=lookout),
                $"Expected one-way grade sight at {y}, down={down.Units.Any(c=>c.Id==low)} up={up.Units.Any(c=>c.Id==lookout)}");
            Duel.RestoreState(slope.SaveState()).CheckSightLine(lookout,low);
            Duel.RestoreState(slope.SaveState()).CheckFocusSight(low,lookout);
            slope.StageSensorNight();
            slope.CheckGradeBand(lookout);
            Require(CompareSensors(slope,0).Units.All(c=>c.Id!=low),"Night kept a daylight sighting");

            // A station must be the only observer in this control. Keep
            // HQs in place, but shorten their independent local optics.
            var isolated=CapacityRules(("fog",1),("sightPercent",50),("highSight",0));
            var works=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,isolated,false,RidgeMap.Generate(68231));
            CapacityStart(works);
            works.StageScaleDuel();
            works.StageSensorReserve();
            int relay=works.StageServiceContact(0,true);
            int shop=works.StageServiceContact(1,false);
            Require(CompareSensors(works,0).Units.Any(c=>c.Id==relay) &&
                CompareSensors(works,1).Units.Any(c=>c.Id==shop),"Relay or shop sight lost");
        }

        // Enlarging buffers must not change the event suffix of a busy
        // standard match. The queue itself participates in saved fingerprints.
        private static void StandardVolleyHistory()
        {
            var game=CapacityGame(CapacityRules(("fog",0),("rangePercent",100)),solo:false);
            using var capture=Scenario.Record(game,6,3,seed:68231);
            CapacityStart(game);
            game.StageScaleDuel();
            for (int seat=0;seat<game.SeatCount;++seat)
                game.CapacityFixture(seat,Hull.Tower,game.Config.SiteLimit - Limit.SiteCount(game.View(seat)));
            int crew=game.SeatCount*game.Config.Capacity;
            Require(game.StageMarchingLines(crew,true)==crew,"Incomplete standard volley");
            int window=crew + game.SeatCount*game.Config.SiteLimit;
            // Reconstruct the suffix from deliveries at the sender's actual
            // tick boundary. Guard travel and impact can share one tick.
            // Even an oversized publication must survive until the next one.
            var delivered=Enumerable.Range(0,game.SeatCount).Select(_=>new List<BattleEvent>()).ToArray();
            var retained=new int[game.SeatCount];
            var wrapped=new bool[game.SeatCount];
            var oversized=new bool[game.SeatCount];
            Require(Duel.Rate+2<BattleEvent.RetentionTicks,"Volley test crossed event expiry");
            for(int i=0;i<Duel.Rate+2;++i)
            {
                game.Step();
                for(int seat=0;seat<game.SeatCount;++seat)
                {
                    var stream=delivered[seat];
                    var batch=game.EventsSince(seat,stream.Count);
                    Require(batch.Through==stream.Count+batch.Events.Length && batch.Revoked==0,
                        $"Seat {seat} lost an unsent volley at tick {game.Tick}");
                    if(batch.Events.Length==0) continue;
                    foreach(var item in batch.Events)
                    {
                        Require(item.Serial==stream.Count+1 && item.Tick==game.Tick,"Volley gap or stale event");
                        stream.Add(item);
                    }
                    int count=Math.Min(stream.Count,Math.Max(window,batch.Events.Length));
                    var tail=game.EventsSince(seat,0);
                    Require(tail.Retired==stream.Count-count && tail.Events.SequenceEqual(stream.Skip(stream.Count-count)),
                        $"Seat {seat} kept the wrong suffix at tick {game.Tick}, expected {count}/{stream.Count}");
                    retained[seat]=count;
                    wrapped[seat]|=count==window && stream.Count>window;
                    oversized[seat]|=count>window;
                }
            }
            var restored=CapacityReplay(capture,game);
            for(int seat=0;seat<game.SeatCount;++seat)
            {
                var report=game.View(seat);
                var stream=delivered[seat];
                Require(wrapped[seat] && oversized[seat],
                    $"Seat {seat} did not exercise both window eviction and unsent overflow");
                Require(report.EventSerial==stream.Count &&
                    report.Events.SequenceEqual(stream.Skip(stream.Count-retained[seat])) &&
                    report.Events.SequenceEqual(restored.View(seat).Events),
                    $"Seat {seat} lost the standard {window}-event suffix or changed on replay");
            }
            Console.WriteLine($"PASS two standard volleys, window {window}, final suffix {string.Join(",",retained)} across replay");
        }

        // Admission can shrink while a paid army is in the field. A quiet
        // history window must still deliver every new serial to the sender.
        private static void ReducedVolleyHistory()
        {
            int initial=Limit.PairedMobileFloor;
            int window=Limit.PairedSeats*(initial+Math.Max(Limit.PairedSiteFloor,RidgeConfig.Standard.SiteLimit));
            int perSeat=Math.Min(Limit.Mobile,window);
            if (Limit.PairedSeats*perSeat<=window) return;
            var rules=CapacityRules(("fog",0),("capacity",perSeat),("rangePercent",100));
            var game=CapacityGame(rules,solo:true);
            using var capture=Scenario.Record(game,6,3,seed:68231);
            CapacityStart(game);
            game.StageScaleDuel();
            Scenario.Audience(game);
            int crew=game.SeatCount*perSeat;
            Require(game.StageMarchingLines(crew,true)==crew,"Incomplete lowered-policy volley");
            Adjust(game,GridField("capacity"),initial);
            game.Step();
            var report=game.View(0);
            var sender=new DuelHost.ViewWriter();
            Require(report.EventSerial>window && sender.Send(report),
                $"Lowering admission split a volley before delivery ({report.Events.Length}/{report.EventSerial})");
            Require(report.Events.Length==report.EventSerial && report.Events[0].Serial==1 &&
                game.WatchReport(0).Events.SequenceEqual(report.Events) &&
                game.AudienceView().Events.Length==report.Events.Length,
                "Missing first volley at a viewer boundary");
            var restored=CapacityReplay(capture,game);
            for(int seat=0;seat<game.SeatCount;++seat)
                Require(game.View(seat).Events.SequenceEqual(restored.View(seat).Events),
                    "Lowered-policy volley diverged on recovery");
            Console.WriteLine($"PASS lowered to {initial} with {perSeat} live per side, {report.EventSerial} events intact");
        }

        // Staged dense march and two scouts on a wooded lip. Changing
        // the donor's scan affects the viewer's orders, never the physical
        // neighbors. Withdrawal also removes movers, so rebuild once.
        private static void TravelKnowledge()
        {
            const int viewer=0,donor=1,enemy=2;
            var game=MatchFixtures.Create(3,teamSize:2,sight:true);
            using var history=Scenario.Record(game,watch:true);
            CommitRoster(game);
            game.StageScaleDuel();
            // Both actors share one tested woodland face, unrelated to ownership.
            const int sector=0;
            var lane=game.ScreenFace(sector);
            int eye=game.AtScreen(sector,donor,Hull.Scout,game.Config.ScanRadius,0,lane:lane);
            int target=game.AtScreen(sector,enemy,Hull.Scout,game.Config.EdgeDepth,0,lane:lane);
            int crew=game.SeatCount*((Duel.IndexedRoster+1)/2);
            Require(game.StageMarchingLines(crew,true)==crew,"Incomplete march through a sight change");
            var start=history.Capture();
            var direct=start.Fork(game.Tick);
            direct.UseCandidateScans(blockers:true,shooters:true);
            int patrol=game.View(viewer).Units.First(u=>u.Seat==viewer && u.Kind==Hull.Patrol).Id;
            var attack=new Directive(Maneuver.Attack,patrol,target,flags:OrderFlags.Append);

            void Both(int seat,Directive order,bool expected=true)
            {
                Require(game.Apply(seat,order)==expected && direct.Apply(seat,order)==expected,
                    $"Unexpected {order.Action} admission on tick {game.Tick}");
            }
            Duel.NeighborhoodWork Advance(bool grant,bool visible)
            {
                long queries=game.TravelBorrowed;
                game.Step(); direct.Step();
                var w=game.TravelNeighborhoods;
                Require(w.Moved>0 && direct.TravelBuilds==0,"Missing indexed and direct movement controls");
                Require(game.TravelBorrowed>queries && direct.TravelBorrowed==0,"Travel sight missed live and direct controls");
                for(int seat=0;seat<game.SeatCount;++seat)
                {
                    if(!game.InPlay(seat)) continue;
                    var report=game.View(seat);
                    game.CheckViewerRows(report);
                    Require(SeatPacket(report).SequenceEqual(SeatPacket(direct.View(seat))),
                        $"Travel changed seat {seat} on tick {game.Tick}");
                }
                Require(game.CanSeeThrough(viewer,donor)==grant && game.KnowsActor(viewer,target)==visible &&
                    (game.View(viewer).ReportedContact(target)!=null)==visible && game.KnowsActor(enemy,target) &&
                    game.SaveState().SequenceEqual(direct.SaveState()),$"Stale travel sight on tick {game.Tick}");
                return w;
            }
            int Build(bool grant)
            {
                var cold=Advance(grant,grant);
                Require(cold.Built>0 && cold.Reused==0,"Changed roster reused retired neighbors");
                // Multi-neighbor rows reserve storage on the next pass.
                if(cold.PendingQueries!=0)
                {
                    var pending=Advance(grant,grant);
                    Require(pending.Built==cold.PendingQueries && pending.Fallback==0,
                        "Unrelated gathers while filling pending neighborhoods");
                }
                return cold.Built;
            }
            int Warm(bool grant,bool visible)
            {
                var w=Advance(grant,visible);
                Require(w.ReusedPopulated>0 && w.Visits>=w.ReusedPopulated && w.Built==0 && w.Gathered==0 &&
                    w.Fallback==0,$"Unexpected travel work on tick {game.Tick}, moved={w.Moved} " +
                    $"built={w.Built} populated={w.ReusedPopulated} gathered={w.Gathered}");
                Scenario.Isolated(()=>Duel.RestoreState(game.SaveState()).CheckTravelDisclosure(patrol,target,visible));
                return w.ReusedPopulated;
            }

            Build(true);
            var held=game.View(viewer);
            var original=SeatPacket(held);
            Both(donor,new Directive(Maneuver.Signal,eye,1));
            Both(viewer,attack,false);
            int lost=Warm(true,false);
            Both(donor,new Directive(Maneuver.Signal,eye,0));
            Both(viewer,attack);
            int regained=Warm(true,true);
            Require(!Actor(game,viewer,target).SameSighting(held.ReportedContact(target)!),
                "Borrowed sight resumed a stale contact");
            Both(donor,new Directive(Maneuver.Concede));
            Both(viewer,attack,false);
            int rebuilt=Build(false);
            int warm=Warm(false,false);
            Require(original.SequenceEqual(SeatPacket(held)),"Sight loss rewrote a prior report");
            CapacityReplay(history,game);
            Console.WriteLine($"Travel sight lost={lost} regained={regained} withdrawnBuilt={rebuilt} warm={warm}");
        }

        private static void OpposingFiles()
        {
            var game=MarchingField(RidgeConfig.Standard,true,ScanPerSeat);
            using var history=Scenario.Record(game,watch:true);
            CapacityStart(game);
            game.StageScaleDuel();
            int count=game.StageOpposingFiles();
            var start=history.Capture();
            Require(start.Staged && count>=Duel.IndexedRoster,"Missing staged Scout crossing");
            var direct=start.Fork(game.Tick);
            direct.UseCandidateScans(blockers:true,shooters:true);
            game.AuditPassingGround=direct.AuditPassingGround=true;
            long hits=0,changed=0,queries=0,clipped=0,visits=0,sweeps=0,passed=0,second=0,blocked=0,attempts=0;
            // Independent seat streams on each side of the comparison.
            // Cold-decode the first full packet per feed. Subsequent reads
            // still check every survey field and all live private state.
            var feeds=Enumerable.Range(0,game.SeatCount)
                .Select(_=>(Indexed:new SeatReceiver(),Direct:new SeatReceiver())).ToArray();
            for(int i=0;i<Duel.Rate;++i)
            {
                game.Step(); direct.Step();
                var w=game.TravelNeighborhoods;
                Require(game.SaveState().SequenceEqual(direct.SaveState()),$"Opposing files diverged at {i}");
                for(int seat=0;seat<game.SeatCount;++seat)
                {
                    var feed=feeds[seat];
                    var packet=feed.Indexed.Read(game.View(seat),out var received);
                    var expected=feed.Direct.Read(direct.View(seat),out var reference);
                    Require(received.Seat==seat && reference.Seat==seat && packet.SequenceEqual(expected),
                        $"Crossing changed seat {seat} at {i}");
                    if(i!=0) continue;
                    int wrong=(seat+1)%game.SeatCount;
                    RejectRecording(()=>feed.Indexed.Read(game.View(wrong)),"wrong indexed crossing seat");
                    RejectRecording(()=>feed.Direct.Read(direct.View(wrong)),"wrong direct crossing seat");
                }
                hits+=w.MaskHits; changed+=w.MaskChanges; queries+=w.DirectQueries+w.Fallback;
                clipped+=w.Clipped; visits+=w.Visits; sweeps+=w.Sweeps;
                blocked+=w.Blocked; attempts+=w.Passing; passed+=w.Passed; second+=w.SecondPassed;
                if(i==0)
                    Require(w.Blocked==count && w.Passing==count && w.Passed>0 && w.Passed<count &&
                        w.Moved==w.Passed && w.MaskHits>0 && w.Clipped>0 && w.EscapeQueries>0 &&
                        direct.TravelBuilds==0,"Missing blocked and clear tangents after earlier movers escaped");
            }
            // A complete list can answer either tangent without a cell
            // mask. Count actual successes on both sides independently.
            Require(second>0 && second<passed && hits>0 && changed>0 && clipped>0 &&
                sweeps>0 && passed<attempts && attempts<=blocked,
                "Opposing files never exercised both tangents and a fresh sweep");
            Require(game.TravelBorrowed>0 && direct.TravelBorrowed==0,"Opposing files missed live and direct controls");
            Require(game.PassingProofs>0 && game.PassingEscapes>0 &&
                direct.PassingProofs==0 && direct.PassingEscapes==0,
                "Opposing files missed a covered or out-of-bounds passing tangent");
            Console.WriteLine($"Borrowed travel queries={game.TravelBorrowed} direct={direct.TravelBorrowed}");
            Require(game.RoundedSkipped>0 && game.RoundedExecuted>0 && direct.RoundedSkipped==0 && direct.RoundedExecuted>0,
                "Missing filtered and unfiltered rounded collision paths");
            Console.WriteLine($"Rounded sweeps skipped={game.RoundedSkipped} kept={game.RoundedExecuted} direct={direct.RoundedExecuted}");
            Console.WriteLine($"Opposing {count} blocked={blocked} attempts={attempts} passed={passed} second={second} " +
                $"hits={hits} changes={changed} queries={queries} clipped={clipped} visits={visits} sweeps={sweeps}");
            CapacityReplay(history,game);
        }

        internal static void CandidateChecks()
        {
            TravelKnowledge();
            AimExpiryChecks();
            StandardVolleyHistory();
            ReducedVolleyHistory();
            Scenario.Isolated(() =>
            {
                CapacityGame().CheckCandidateCells();
                CapacityGame().CheckBookingChanges();
                MarchingField(RidgeConfig.Standard,false).CheckMarchBounds();
                MarchingField(RidgeConfig.Standard,false).CheckDeferredTravel();
                MarchingField(RidgeConfig.Standard,false).CheckTravelBorrow();
                MarchingField(RidgeConfig.Standard,false).CheckRotatingTravel();
                MarchingField(RidgeConfig.Standard,false).CheckTravelMembership();
                MarchingField(RidgeConfig.Standard,false).CheckRampRows();
                SensorTrace();
                SensorChecks();
                var scale=RidgeScale.Default;
                var survey=RidgeMap.Generate(68231).WithPrivateDeposits();
                var setup=new RidgeFixture(scale,s =>
                    new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,survey:FixtureDeposits(survey,survey.Survey.WithScale(s))));
                Require(setup.Current.CheckSweepMembership(),"Missed moving blocker, stale row or lost sweep");
                var body=scale.For(Side.Custodians,Hull.Patrol);
                setup.Replace(scale.With(new RidgeScaleEdit(body.Key,width:body.Width+1600)),0);
                Require(setup.Current.CheckSweepMembership(),"Resized sweep diverged");
                setup.Reset(1);
                Require(setup.Current.CheckSweepMembership(),"Reset sweep diverged");
            });
            OpposingFiles();
            var battle=ScaleBattle(Preset((GridField("fog"),0)));
            var lot=ScaleLot(battle,Hull.Tower,11000,320);
            int post=battle.StageScaleActor(1,Hull.Tower,(lot.X,lot.Y),lot.Heading);
            int heavy=battle.StageScaleActor(0,Hull.Heavy,lot.ToWorld(-lot.LocalHalfX-11000,0));
            Require(battle.CheckTargets(heavy,post),"Rotated tower bidirectional aim changed");
            Scenario.Isolated(() => Require(Duel.RestoreState(battle.SaveState()).CheckTargetTurnover(heavy,post),
                "Same-size roster change did not expose and correct a stale combat mask"));
            Scenario.Isolated(() => Require(Duel.RestoreState(battle.SaveState()).CheckTargetTie(heavy,post),
                "Tied aim or focus priority changed"));
            battle.Step();
            Require(battle.View(0).Events.Any(e=>e.Source==post && e.Target==heavy) &&
                battle.View(0).Events.Any(e=>e.Source==heavy && e.Target==post) && battle.CheckTargets(heavy,post),
                "Cooldown or opposite-direction shot changed");
            foreach(int perSeat in ScanPolicies)
            foreach (bool dense in new[] {false,true})
                MarchComparison(perSeat,dense);
            Console.WriteLine("PASS swept blockers, resized poses, rotated fire, both query switches, " +
                "dense and long-range parity, restored continuation");
        }

        // Independent of the travel grid. Patrols alternate directions on
        // straight, individually clear lanes. Only adjacent neighbors on a
        // row can close below their hull gap or cross before reaching goal.
        private static HashSet<int> BlockedMarchGoals(Duel game,Directive[] goals)
        {
            var starts=game.View(0).Units.Where(u=>u.Kind==Hull.Patrol).ToDictionary(u=>u.Id);
            Require(starts.Count==goals.Length && goals.All(o=>starts.TryGetValue(o.Unit,out var u) &&
                u.Y==o.Y && Math.Abs(o.X-u.X)==Duel.MarchTravelMm),"Missing patrol or invalid march lane");
            var lanes=goals.OrderBy(o=>o.Y).ThenBy(o=>starts[o.Unit].X).ToArray();
            var blocked=new HashSet<int>();
            int gap=game.Scale.Gap(Hull.Patrol,Hull.Patrol);
            for(int i=1;i<lanes.Length;++i)
            {
                var left=lanes[i-1];
                var right=lanes[i];
                if(left.Y!=right.Y || right.X-left.X>=gap) continue;
                Require(left.X>starts[left.Unit].X && right.X<starts[right.Unit].X,
                    "Expected counter-marching neighbors");
                blocked.Add(left.Unit);
                blocked.Add(right.Unit);
            }
            return blocked;
        }

        private static void MarchComparison(int perSeat,bool dense)
        {
            var game=MarchingField(CapacityRules(("fog",0),("rangePercent",dense?100:200)),dense,perSeat);
            using var capture=Scenario.Record(game,6,3,seed:68231);
            CapacityStart(game);
            game.StageScaleDuel();
            for (int seat=0;seat<game.SeatCount;++seat)
                game.CapacityFixture(seat,Hull.Tower,Limit.Sites - Limit.SiteCount(game.View(seat)));
            int orders=StageScanMarch(game,dense);
            var initial=capture.Capture();
            var goals=initial.Inputs.Where(a=>a.Order.Action==Maneuver.March && a.Accepted).Select(a=>a.Order).ToArray();
            Require(goals.Length==orders && goals.Select(o=>o.Unit).Distinct().Count()==orders &&
                initial.Staged && game.ActorMembership.Field==orders+game.SeatCount*Limit.Sites,
                $"Truncated formation {goals.Length}/{orders} accepted or staging omitted");
            game.CheckCombatGroups(dense);
            var reference=initial.Fork(game.Tick);
            var blocked=BlockedMarchGoals(reference,goals);
            var moveOnly=initial.Fork(game.Tick);
            var fireOnly=initial.Fork(game.Tick);
            reference.UseCandidateScans(blockers:true,shooters:true);
            moveOnly.UseCandidateScans(blockers:false,shooters:true);
            fireOnly.UseCandidateScans(blockers:true,shooters:false);
            long peakBytes=0,populated=0;
            for (int i=0;i<32;++i)
            {
                game.Step(); reference.Step();
                using(RidgePreparation.Control(2,reverse:true)) moveOnly.Step();
                fireOnly.Step();
                var work=game.TravelNeighborhoods;
                peakBytes=Math.Max(peakBytes,game.BufferedTravelBytes);
                populated+=work.ReusedPopulated;
                Require(work.Equals(moveOnly.TravelNeighborhoods) && reference.TravelNeighborhoods.Used==0 &&
                    fireOnly.TravelNeighborhoods.Used==0,"The shared index changed movement work on identical inputs");
                if(i==0)
                    Require(work.Built==orders && work.Reused==0 && work.Gathered>0,
                        "Recorded formation did not exercise cold ordered neighborhoods");
                if(i==1)
                    Require(work.Built==0 && work.Reused==orders && work.Gathered==0 &&
                        (dense ? work.ReusedPopulated>0 && work.Visits>=work.ReusedPopulated :
                            work.ReusedPopulated==0 && work.Visits==0),
                        "A warm formation repeated gathering or skipped live neighbors");
                if(i<2) Console.WriteLine($"Travel dense={dense} tick={i} built={work.Built} used={work.Used} " +
                    $"reused={work.Reused} populated={work.ReusedPopulated} overflow={work.Overflow} " +
                    $"prepared={work.Prepared} ordered={work.Ordered} published={work.Published} unused={work.Unused} " +
                    $"direct={work.DirectQueries} pendingQueries={work.PendingQueries} overflowQueries={work.OverflowQueries} " +
                    $"escapeQueries={work.EscapeQueries} changed={work.Changed} invalidated={work.Invalidated} escaped={work.Escaped} " +
                    $"gathered={work.Gathered} visits={work.Visits} sweeps={work.Sweeps} moved={work.Moved}");
                if (i==0)
                {
                    Require(reference.LastCandidateBuild==RidgePhase.Idle &&
                        moveOnly.LastCandidateBuild==RidgePhase.Travel &&
                        fireOnly.LastCandidateBuild==RidgePhase.Combat &&
                        game.LastCandidateBuild==RidgePhase.Combat, "Expected query path was not exercised");
                    game.CheckCandidateStorageWithoutFocus(dense);
                }
                var state=reference.SaveState();
                Require(game.SaveState().SequenceEqual(state) && moveOnly.SaveState().SequenceEqual(state) &&
                    fireOnly.SaveState().SequenceEqual(state),$"Divergence on tick {game.Tick}, dense={dense}");
            }
            Console.WriteLine($"Travel retained dense={dense} peakBytes={peakBytes} counters={game.TravelCounterBytes} " +
                $"reusedNonempty={populated}");
            // A full disclosed field lets us inspect both banks' end
            // positions without relying on private orders in a peer view.
            var field=game.View(0);
            var positions=field.Units.Where(u=>u.Kind==Hull.Patrol).ToDictionary(u=>u.Id,u=>(u.X,u.Y));
            int arrived=0;
            foreach(var goal in goals)
            {
                Require(positions.TryGetValue(goal.Unit,out var end),$"Missing patrol {goal.Unit} at march end");
                bool reached=end==(goal.X,goal.Y);
                Require(reached!=blocked.Contains(goal.Unit),$"Wrong march outcome for patrol {goal.Unit}, dense={dense}");
                if(reached) ++arrived;
            }
            Require(dense ? arrived>0 && arrived<goals.Length : arrived==goals.Length,
                $"Unexpected arrivals {arrived}/{goals.Length}, dense={dense}");
            Console.WriteLine($"March parity dense={dense} arrivals={arrived}/{orders} sites={game.SeatCount*Limit.Sites}");
            var stop=CapacityReplay(capture,game);
            // A fork may already have replayed ticks past the nearest
            // checkpoint. Inspect a cold direct restore before any step.
            var cold=Duel.RestoreState(stop.SaveState());
            Require(cold.LastCandidateBuild==RidgePhase.Idle, "Restored a derived grid");
            stop.Step(); cold.Step(); reference.Step();
            var expected=reference.SaveState();
            Require(stop.SaveState().SequenceEqual(expected) && cold.SaveState().SequenceEqual(expected),
                "Candidate reuse after restore");
            Console.WriteLine($"Candidate continuation dense={dense} tick={reference.Tick} SHA256={ScenarioFiles.Hash(expected)}");
        }
    }
}
