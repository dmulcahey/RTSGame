#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Crossing
{
    public sealed partial class MatchRecording
    {
        internal void SealDueFieldCut()
        {
            CheckFixtureComplete();
            SealPosition();
        }
    }

    public sealed partial class Duel
    {
        // For a disposable adverse checkpoint only. No rule can assign a
        // match timestamp to an existing paid ticket's countdown.
        internal void CorruptTrainingClock(int producer,int remaining) => Find(producer)!.QueueTicks=remaining;

        internal int WorkVisits, StandingVisits, FarVisits;
        internal int TerrainVisits, SpanVisits, BoardingVisits;
        partial void DueVisit(RidgePhase phase)
        {
            if(phase==RidgePhase.Features) TerrainVisits++;
            else if(phase==RidgePhase.Engineering) SpanVisits++;
            else if(phase==RidgePhase.Shelter) BoardingVisits++;
            else if(phase==RidgePhase.Work) WorkVisits++;
            else if(phase==RidgePhase.Standing) StandingVisits++;
            else if(phase==RidgePhase.Economy) FarVisits++;
        }

        internal void CountDueWork(bool scan)
        {
            WorkVisits=StandingVisits=FarVisits=0;
            TerrainVisits=SpanVisits=BoardingVisits=0;
            dueWork.Scan=scan;
            dueWork.IntactPasses=0;
        }

        // Deliberate transition controls. Use sparse and dense selections,
        // invalid simultaneous jobs and an omitted live member only here.
        // No order may settle by slot or activation order after compaction.
        internal void CheckFieldSelection(BinaryWriter witness)
        {
            units.ForSeat(0);
            int n=units.Count;
            if(n<=sizeof(uint)*8 || n%32==0) throw new InvalidOperationException("Need a partial final page");
            bool Matches(bool spans)
            {
                var rows=dueWork.Field(this,spans);
                witness.Write(spans);
                for(int i=0;i<units.Count;i++)
                {
                    var u=units[i];
                    if(!(spans ? u.Span>=0 : u.AimSite>=0 || u.State==Work.Fell)) continue;
                    int actual=rows.Next();
                    witness.Write(actual);
                    if(actual!=i) return false;
                }
                int end=rows.Next();
                witness.Write(end);
                return end<0;
            }
            for(int i=n-1;i>=0;i--)
            {
                var u=units[i];
                u.Span=0;
                u.AimSite=0;
                u.State=Work.Board;
            }
            if(!Matches(true) || !Matches(false)) throw new InvalidOperationException("Dense field order lost");
            for(int i=n-2;i>0;i--)
            {
                var u=units[i];
                if(i%2==0) u.Span=-1;
                u.AimSite=-1;
                if(i%3!=0) u.State=Work.Idle;
            }
            var first=units[0];
            first.State=Work.Fell;
            first.AimSite=-1;
            if(!Matches(true) || !Matches(false)) throw new InvalidOperationException("Compact field order lost");
            var selected=units.FieldOrders(true)!;
            var missing=selected[^1];
            selected.RemoveAt(selected.Count-1);
            if(Matches(true)) throw new InvalidOperationException("Omitted active span did not diverge");
            selected.Add(missing);
            var frozen=dueWork.Field(this,false);
            first.State=Work.Idle;
            int head=frozen.Next(), tail=frozen.Next(), end=frozen.Next();
            witness.Write(head);
            witness.Write(tail);
            witness.Write(end);
            if(head!=0 || tail!=n-1 || end>=0 || !Matches(false))
                throw new InvalidOperationException("Settling a row skipped its successor or kept a cancelled order");
            if(!units.Remove(first) || selected.Count!=0) throw new InvalidOperationException("Held crew retained");
            first.AimSite=0;
            units.Add(first);
            units.ForSeat(0);
            if(!Matches(true) || !Matches(false)) throw new InvalidOperationException("Rebound rank mismatch");
            // Removing a higher rank can move a physical row but cannot
            // change any lower rank. Exercise that property across pages.
            var boarding=dueWork.Select(this,RidgePhase.Shelter);
            for(int i=units.Count-1;i>=0;i--)
                if(units[i].State==Work.Board)
                {
                    int actual=boarding.Previous();
                    witness.Write(actual);
                    if(actual!=i || !units.Remove(units[i]))
                        throw new InvalidOperationException("Wrong reverse boarding priority");
                }
            end=boarding.Previous();
            witness.Write(end);
            if(end>=0 || units.Count==n) throw new InvalidOperationException("Unexpected arrivals");
            first.Health=0;
            if(units.RetireDead()!=1) throw new InvalidOperationException("Missing retired active rank");
            units.ForSeat(0);
            if(!Matches(true) || !Matches(false)) throw new InvalidOperationException("Casualty kept a field order");
        }

        internal int IntactPasses => dueWork.IntactPasses;
        internal int StrengthBuilds => dueWork.StrengthBuilds;

        // These fields describe the state touched by the direct controls.
        // Some combinations they leave behind are intentionally not saveable.
        internal void WriteDueControlState(BinaryWriter writer)
        {
            writer.Write(Tick);
            writer.Write((int)Phase);
            writer.Write(Winner);
            writer.Write(dueWork.IntactPasses);
            writer.Write(dueWork.Rebuilds);
            writer.Write(dueWork.LastWorkWordEmpty);
            writer.Write(units.Count);
            foreach(var unit in units)
            {
                writer.Write(unit.Id);
                writer.Write(unit.Seat);
                writer.Write((int)unit.Kind);
                writer.Write(unit.Row);
                writer.Write(unit.X);
                writer.Write(unit.Y);
                writer.Write(unit.Health);
                writer.Write(unit.BuildTicks);
                writer.Write((int)unit.State);
                writer.Write(unit.Span);
                writer.Write(unit.SpanEnd);
                writer.Write(unit.AimSite);
                writer.Write(unit.CheckAt);
            }
        }

        // Fill the actual packed casualty reader to its contact limit.
        // These deliberately overlapping idle rows never advance the world
        // or enter a recording. They exercise roster storage and settlement.
        internal void CheckPackedCasualtyRoster(BinaryWriter witness)
        {
            using var edit=new Scenario.Edit(this);
            units.Hot.Reserve(RidgeCapacity.Contacts);
            if(Config.SiteLimit!=RidgeCapacity.Sites || Config.Capacity!=RidgeCapacity.Mobile)
                throw new InvalidOperationException("Packed role counts require the full site and mobile policy");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var actors=units.ForSeat(seat).Actors;
                var home=actors.Single(u=>u.Kind==Hull.Base);
                int sites=actors.Count(u=>RidgeDesigns.Building(u.Kind)), mobile=actors.Count-sites;
                // Unfinished towers occupy sites without qualifying for survival.
                // Leaving the last Base as the only deciding site catches a lost tail.
                for(;sites<RidgeCapacity.Sites;sites++)
                    RidgeAdd(seat,Hull.Tower,(home.MapX,home.MapY)).BuildTicks=1;
                for(;mobile<RidgeCapacity.Mobile;mobile++)
                    RidgeAdd(seat,Hull.Worker,(home.MapX,home.MapY));
                var rows=units.ForSeat(seat).Actors;
                if(rows.Count(u=>RidgeDesigns.Building(u.Kind))!=RidgeCapacity.Sites ||
                    rows.Count(u=>RidgeStats.Mobile(u.Kind))!=RidgeCapacity.Mobile)
                    throw new InvalidOperationException("Packed casualty control lost a live site or mobile row");
            }
            CheckIntactRoster(true,witness);
        }

        // Isolated invalid and boundary controls. Move the only qualifying
        // building on a bank to the final packed and ordered slot. Changing
        // only health or completion must invalidate an earlier answer.
        internal void CheckIntactRoster(bool full,BinaryWriter witness)
        {
            int n=units.Count;
            var home=units.First(u=>u.Seat==0 && u.Kind==Hull.Base);
            units.Remove(home);
            units.Add(home);
            if(home.Row!=n-1 || units[n-1]!=home || units.Hot.Health.Length!=n)
                throw new InvalidOperationException("Missing final casualty slot");
            try { _=units.Hot.Health[n]; throw new Exception("Spare health visible"); }
            catch(IndexOutOfRangeException) { }
            void Check(bool intact)
            {
                int prior=IntactPasses;
                var live=units.Where(u=>u.Health>0).ToArray();
                int mask=live.Where(u=>u.BuildTicks==0 && RidgeDesigns.Qualifies(u.Kind))
                    .Aggregate(0,(bits,u)=>bits|1<<u.Seat);
                int survivors=SettleCasualties();
                witness.Write(survivors);
                witness.Write(IntactPasses-prior);
                witness.Write(units.Count);
                foreach(var unit in units) witness.Write(unit.Id);
                if(survivors!=mask || !units.SequenceEqual(live) || IntactPasses-prior!=(intact ? 1 : 0))
                    throw new InvalidOperationException("Lost survivor, changed roster order or skipped a death");
            }
            if(units.Count(u=>u.Seat==0 && u.BuildTicks==0 && RidgeDesigns.Qualifies(u.Kind))!=1)
                throw new InvalidOperationException("Expected one deciding base in the final slot");
            if(!full)
            {
                if(n%(sizeof(uint)*8)==0)
                    throw new InvalidOperationException("Expected final partial page with deciding base");
                home.BuildTicks=1;
                Check(true);
                home.BuildTicks=0;
                if(!CandidateKernel.Serial) dueWork.FailIntactTail=true;
                Check(true);
                if(!CandidateKernel.Serial && (dueWork.FailIntactTail || !RidgePreparation.Last.Retried ||
                    !dueWork.LastWorkWordEmpty))
                    throw new InvalidOperationException("Interrupted due pass was not retried");
            }
            else if(n!=RidgeCapacity.Contacts) throw new InvalidOperationException("Short casualty field");
            Check(true);
            var first=units.First(u=>u.Kind==Hull.Worker);
            var old=home.Key;
            home.Health=0;
            if(dueWork.TryPrepareIntact(this,out _)) throw new InvalidOperationException("Skipped dead tail");
            first.Health=-1;
            Check(false);
            if(units.Hot.Resolve(old)!=null || units.Count!=n-2) throw new InvalidOperationException("Stale retired row");
            Check(true);
        }

        // A ticket can cause a later loss synchronously. The second paid
        // producer must be observed in rank order before either row retires.
        internal void CheckLinkedDeaths()
        {
            var homes=units.Where(u=>u.Kind==Hull.Base).ToArray();
            if(homes.Length!=2 || homes.Any(u=>u.Training.Count!=1))
                throw new InvalidOperationException("Missing paid producers");
            var before=IntactPasses;
            int destroyed=0;
            void Enter(RidgePhase phase)
            {
                if(phase==RidgePhase.Casualties) homes[0].Health=0;
            }
            void Lost(RidgeOrderResult result)
            {
                if(result.Stage!=RidgeOrderStage.Destroyed) return;
                if(destroyed>=homes.Length || result.Unit!=homes[destroyed].Id || result.Ticket<=0)
                    throw new InvalidOperationException("Destruction order changed");
                if(++destroyed==1) homes[1].Health=-1;
            }
            PhaseChanged+=Enter;
            OrderChanged+=Lost;
            try { Step(); }
            finally { OrderChanged-=Lost; PhaseChanged-=Enter; }
            int remaining=homes.Count(u=>Find(u.Id)!=null);
            if(destroyed!=2 || IntactPasses!=before || remaining!=0)
                throw new InvalidOperationException("Lost a synchronous producer death");
            Scenario.ObserveOutcome("linked-producer-deaths",new
            {
                Producers=homes.Length, Destroyed=destroyed, Remaining=remaining, ExtraRebuilds=IntactPasses-before
            });
        }

        internal void CheckTickGraph()
        {
            bool blocked=false;
            RuleSurface source=default;
            RidgeMap? ground=null;
            RidgeMap.ClearanceLayer? walls=null;
            int at=-1;
            bool reused=false;
            void InvalidEdge(RidgePhase phase)
            {
                if(phase==RidgePhase.Pursuit)
                {
                    // The grid writer yielded within this tick. Only the
                    // immutable clearance layer may cross the boundary.
                    var current=new RuleSurface(this,0,-1,out _);
                    reused=Tick==at && !source.Current && current.Current &&
                        ground!=null && ground.ConvoyWalls(Hull.Worker)==walls &&
                        current.Ground.ConvoyWalls(Hull.Worker)==walls;
                    return;
                }
                if(phase!=RidgePhase.Grid) return;
                at=Tick;
                source=new RuleSurface(this,0,-1,out _);
                ground=source.Ground;
                walls=ground.ConvoyWalls(Hull.Worker);
                try { EnterPhase(RidgePhase.Combat); }
                catch(InvalidOperationException error) when(error.Message.StartsWith("Unmet phase dependency",StringComparison.Ordinal))
                { blocked=Phase==RidgePhase.Grid && source.Current; }
            }
            PhaseChanged+=InvalidEdge;
            try { Step(); }
            finally { PhaseChanged-=InvalidEdge; }
            if(!blocked || Phase!=RidgePhase.Idle)
                throw new InvalidOperationException("A tick skipped pursuit or travel");
            if(!reused || source.Current)
                throw new InvalidOperationException("A grid lease survived pursuit or unchanged worker clearance was rebuilt");
        }

        internal void CheckDueInputs(bool scan)
        {
            // No casualty cut exists here. Querying this graph node directly
            // must schedule a complete rebuild against the live roster.
            var rows=dueWork.Select(this,RidgePhase.Standing);
            int visits=0;
            for(int i=rows.Next();i>=0;i=rows.Next()) visits++;
            if(visits!=(scan ? units.Count : 2) || units.Count<=sizeof(uint)*8)
                throw new InvalidOperationException("Invalidated membership lost an ordered due range");
            int rejected=0;
            RidgePreparation.Run(2,_=>
            {
                try { EnterPhase(RidgePhase.Command); }
                catch(InvalidOperationException e) when(e.Message=="A preparation cannot advance authority.")
                { Interlocked.Increment(ref rejected); }
            },()=>throw new InvalidOperationException("Unstable preparation owner"));
            if(rejected!=2 || Phase!=RidgePhase.Idle) throw new InvalidOperationException("Worker committed a command");
        }

        internal void ChargeRim(int id)
        {
            using var edit=new Scenario.Edit(this);
            Find(id)!.FieldCharge=2;
        }

        // Removing a crew and returning it changes the ordered position
        // with no change to the population or stable identity. Relabel the
        // stale selection only in the negative control.
        internal bool WakeAfterReentry(bool stale,Action<int,Directive> submit)
        {
            var crew=units.First(u=>u.Seat==0 && u.Kind==Hull.Worker);
            submit(0,new Directive(Maneuver.Duty,crew.Id,(int)Duty.Service));
            int initial=units.Count, builds=dueWork.Rebuilds;
            void Reenter(RidgePhase phase)
            {
                if(phase!=RidgePhase.Standing) return;
                if(!units.Remove(crew)) throw new InvalidOperationException("Missing due crew");
                units.Add(crew);
                if(stale) dueWork.Seal(this);
            }
            PhaseChanged+=Reenter;
            try { Step(); }
            finally { PhaseChanged-=Reenter; }
            if(units.Count!=initial || units[initial-1]!=crew ||
                dueWork.Rebuilds-builds!=(stale ? 0 : 1))
                throw new InvalidOperationException("Unexpected membership rebuild");
            return crew.CheckAt>Tick;
        }
    }

    public static partial class DuelChecks
    {
        private static void PreparationGraph()
        {
            const int blocks=sizeof(uint)*8+1;
            var initial=Duel.PreparationSnapshot();
            var output=new int[blocks];
            int expected=blocks;
            void Unexpected() => throw new InvalidOperationException("Unexpected worker failure");
            using(RidgePreparation.Control(1,reverse:true))
            {
                RidgePreparation.Run(blocks,i=>
                {
                    Require(i==--expected,"Missing reverse scheduling control");
                    output[i]=i+1;
                },Unexpected);
                Require(expected==0 && RidgePreparation.Last.Lanes==1,"Serial scheduling failed");
            }
            using var limit=RidgePreparation.Control(2);
            int lanes=RidgePreparation.Lanes(blocks);
            int[] occupied=new int[lanes],actual=new int[blocks];
            // Block one lane until its peer drains the remaining dynamic
            // queue. A strided assignment or a missing join must fail.
            using var first=new ManualResetEventSlim();
            using var done=new ManualResetEventSlim();
            var timeout=TimeSpan.FromSeconds(10);
            RidgePreparation.RunBlocks(blocks,lanes,(lane,block)=>
            {
                Require(Interlocked.Increment(ref occupied[lane])==1,"Concurrent writers to one lane");
                try
                {
                    if(lanes>1 && block==0)
                    {
                        first.Set();
                        Require(done.Wait(timeout),"Static partition stranded work");
                    }
                    if(lanes>1 && block==1) Require(first.Wait(timeout),"Missing writer lane");
                    int owner=Environment.CurrentManagedThreadId;
                    RidgePreparation.Run(2,j=>
                    {
                        Require(RidgePreparation.Lanes(blocks)==1 && Environment.CurrentManagedThreadId==owner,
                            "Nested work borrowed new workers");
                        actual[block]+=j==0 ? block : 1;
                    },Unexpected);
                    if(block==blocks-1) done.Set();
                }
                finally { Interlocked.Decrement(ref occupied[lane]); }
            },Unexpected);
            var live=RidgePreparation.Last;
            Require(output.SequenceEqual(actual) && live.Completed==blocks && live.Nested==blocks &&
                live.Peak==lanes && live.Threads==lanes && (lanes==1 || live.Smallest==1 && live.Largest==blocks-1),
                "Missing utilization, duplicate range or unstable indexed output");

            int executing=0,discarded=0,replayed=0;
            int writer=Environment.CurrentManagedThreadId;
            RidgePreparation.RunBlocks(blocks,lanes,(lane,block)=>
            {
                Interlocked.Increment(ref executing);
                try
                {
                    if(discarded!=0) Require(writer==Environment.CurrentManagedThreadId && lane==0 && block==replayed++,
                        "Retry left the writer or changed commit order");
                    actual[block]+=block+1;
                    if(discarded==0 && block==0) throw new InvalidOperationException("Injected after write");
                }
                finally { Interlocked.Decrement(ref executing); }
            },()=>
            {
                Require(Volatile.Read(ref executing)==0 && ++discarded==1,"Rollback before join or duplicate retry");
                Array.Clear(actual,0,actual.Length);
            });
            Require(discarded==1 && replayed==blocks && actual.SequenceEqual(output) &&
                RidgePreparation.Last.Retried && !RidgePreparation.Last.Failed,"Failed preparation did not recover");

            // Deliberate partial writes on both attempts. The nested range
            // retires its own draft on its owner. Only the joined writer
            // can clear the outer rows, preserving an earlier committed row.
            int attempts=0,rollbacks=0,draft=0;
            int[] rows={actual[0],0,0};
            var fault=new InvalidOperationException("Persistent worker fault");
            try
            {
                RidgePreparation.Run(rows.Length-1,i=>
                {
                    rows[i+1]=i+1;
                    if(i==0) return;
                    attempts++;
                    int owner=Environment.CurrentManagedThreadId;
                    RidgePreparation.Run(2,j=>
                    {
                        draft++;
                        if(j==1) throw fault;
                    },()=>
                    {
                        Require(owner==Environment.CurrentManagedThreadId && draft==2,"Missing nested partial write");
                        draft=0;
                    });
                },()=>
                {
                    Require(writer==Environment.CurrentManagedThreadId && RidgePreparation.InRange &&
                        draft==0 && rows[^1]!=0 && attempts==++rollbacks,"Incorrect rollback owner or order");
                    Array.Clear(rows,1,rows.Length-1);
                });
                throw new InvalidOperationException("Persistent worker failure accepted");
            }
            catch(InvalidOperationException e) when(ReferenceEquals(e,fault)) { }
            Require(rows[0]==output[0] && rows[1]==0 && rows[2]==0 && draft==0 && rollbacks==2,
                "Failed ordered retry retained partial output or changed a committed row");
            var total=Duel.PreparationSnapshot().Since(initial);
            var failed=RidgePreparation.Last;
            Require(attempts==2 && !RidgePreparation.InRange && failed.Retried && failed.Failed &&
                failed.Completed<failed.Blocks && failed.Nested==2 && total.Batches==4 && total.Nested==blocks+2 &&
                total.Retries==2 && total.Failures==1,"Retry, ownership or telemetry drift");
            // A separate producer while all helper permits are held must
            // make progress on its own thread. It is not a nested callback.
            if(Environment.ProcessorCount>1)
            {
                int capacity=Environment.ProcessorCount;
                using var all=RidgePreparation.Control(capacity);
                RidgePreparation.Run(capacity,i=>
                {
                    if(i!=0) return;
                    var rival=Task.Factory.StartNew(()=>
                    {
                        int here=Environment.CurrentManagedThreadId,seen=0;
                        RidgePreparation.Run(2,_=>
                        {
                            Require(Environment.CurrentManagedThreadId==here,"Worker budget exceeded");
                            seen++;
                        },Unexpected);
                        return seen==2 && RidgePreparation.Last.Requested==2 && RidgePreparation.Last.Lanes==1;
                    },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                    Require(rival.Wait(timeout) && rival.Result,"Preparation stalled while helpers were busy");
                },Unexpected);
                var load=Duel.PreparationSnapshot().Since(initial);
                Require(load.Contended==1 && load.Batches==total.Batches+2,"Unaccounted helper contention");
                total=load;
            }
            Console.WriteLine($"PASS preparation {total}");
        }

        private static void PreparationCancellation()
        {
            // Inject after a write. Only Parallel.For may add an exception
            // wrapper. A fatal cause anywhere in a group forbids recovery.
            static bool Cleanup(Exception cause,int width,bool fatal=false,bool retry=false)
            {
                using var limit=RidgePreparation.Control(width);
                int writer=Environment.CurrentManagedThreadId,attempts=0,discards=0;
                var rows=new int[2];
                Exception? observed=null;
                try
                {
                    RidgePreparation.Run(rows.Length,i=>
                    {
                        rows[i]++;
                        if(i!=0) return;
                        attempts++;
                        if(retry && attempts==1) throw new InvalidOperationException("Force ordered retry");
                        throw cause;
                    },()=>
                    {
                        Require(writer==Environment.CurrentManagedThreadId && RidgePreparation.InRange &&
                            rows[0]==1,"Cancellation rollback lost its owner or partial write");
                        discards++;
                        Array.Clear(rows,0,rows.Length);
                    });
                }
                catch(Exception e) { observed=e; }
                var sample=RidgePreparation.Last;
                bool propagated=retry || sample.Lanes==1 ? ReferenceEquals(observed,cause) :
                    observed is AggregateException group && group.InnerExceptions.Count==1 &&
                    ReferenceEquals(group.InnerExceptions[0],cause);
                int retries=retry ? 1 : 0;
                Require(propagated && attempts==1+retries && sample.Failed && sample.Retried==retry &&
                    !RidgePreparation.InRange,"Cancellation or fatal failure was retried, replaced or suppressed");
                return fatal ? discards==retries : rows.All(row=>row==0) && discards==attempts;
            }
            bool direct=Cleanup(new OperationCanceledException(),1);
            bool wrapped=Cleanup(new InvalidOperationException("Wrapped cancellation",new OperationCanceledException()),1);
            bool group=Cleanup(new AggregateException(new InvalidOperationException(),new OperationCanceledException()),1);
            bool parallel=Cleanup(new OperationCanceledException(),2);
            bool ordered=Cleanup(new OperationCanceledException(),2,retry:true);
            var mixed=new AggregateException(new OperationCanceledException(),new OutOfMemoryException());
            bool fatal=Cleanup(mixed,1,fatal:true);
            bool fatalRetry=Cleanup(mixed,1,fatal:true,retry:true);
            Require(direct && wrapped && group && parallel && ordered && fatal && fatalRetry,
                $"Rollback policy direct={direct} wrapped={wrapped} aggregate={group} parallel={parallel} "+
                $"ordered={ordered} fatal={fatal} fatalRetry={fatalRetry}");
        }

        // Choose a short, clear approach to an actual skew landing. Keep
        // the first step before handoff so Stop must refund both branches.
        private static Directive StageDueEngineering(Duel game,Contact builder)
        {
            var field=game.View(builder.Seat).Layout;
            int approach=Math.Max(RidgeMap.ReliefPitch,3*builder.Speed/Duel.Rate);
            for(int span=field.PublicCount;span<field.SpanCount;span++)
            {
                int west=field.SpanNearY(span),east=field.SpanFarY(span);
                if(west==east || !field.CanBridge(span,west,east)) continue;
                int near=RidgeBridgePermit.EndOf(field,span,builder.X,builder.Y,west,east);
                foreach(int end in new[]{near,1-near})
                {
                    var face=RidgeBridgePermit.BridgeFace(field,span,end,west,east,builder.Kind,0);
                    int x=face.X+(end==0 ? -approach : approach);
                    if(!game.OpenForStage(builder.Id,x,face.Y) ||
                        !game.OpenForStage(builder.Id,face.X,face.Y) ||
                        !game.ClearWatchLane(builder.Seat,builder.Kind,x,face.Y,face.X,face.Y)) continue;
                    game.StageReach(builder.Id,(x,face.Y));
                    return RidgeBridgePermit.Place(field,builder.Id,span,west,east);
                }
            }
            throw new InvalidOperationException($"No clear skew landing approach on {field.Code}.");
        }

        internal sealed record DueWorkInputs(int Tick,int? Seed,string Rules,int Rows);
        internal sealed record DueFieldInputs(DueWorkInputs Start,int Builder,int Passenger,int Home,int Span,int West,int East);
        internal sealed record DuePaidInputs(DueWorkInputs Start,int Civic);

        private static DueWorkInputs DueStart(Duel game) =>
            new(game.Tick,game.SourceSeed,game.Config.Digest,game.ActorMembership.Field);

        private static bool AtDueStart(Duel game,DueWorkInputs inputs,RidgeConfig rules,bool staged) =>
            game.Tick==inputs.Tick && game.SourceSeed==inputs.Seed && game.Config.Digest==inputs.Rules &&
            inputs.Rules==rules.Digest && game.ActorMembership.Field==inputs.Rows &&
            game.SeatCount==RidgeCapacity.PairedSeats && game.AllActiveSeatsReady && !game.Solo &&
            game.StagedSource==staged && game.Winner==RidgeOutcome.Playing;

        internal static (Duel Game,DueFieldInputs Inputs) AuthorDueFieldOrders()
        {
            var board=Scenario.Situation.Proposals(RidgeMap.Generate(IndustrialSeed,false));
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,board);
            var recorder=Scenario.Record(game,Duel.Rate,1,seed:IndustrialSeed);
            CapacityStart(game);
            var crew=Own(game,0,Hull.Worker);
            int passenger=Own(game,1,Hull.Worker).Id, home=Own(game,1,Hull.Base).Id;
            var place=StageDueEngineering(game,crew);
            game.StageDoor(home,passenger);
            // Capture seals this position in the exported prefix. Retain
            // the same mark in the author recorder before either variant.
            recorder.SealDueFieldCut();
            return (game,new DueFieldInputs(DueStart(game),crew.Id,passenger,home,place.X,place.Y,place.Y2));
        }

        internal static bool AtDueFieldOrdersCut(Duel game,DueFieldInputs inputs)
        {
            if(!AtDueStart(game,inputs.Start,RiverSettings(),staged:true) ||
                game.SourceSeed!=IndustrialSeed) return false;
            var ours=game.View(0);
            var theirs=game.View(1);
            return ours.Layout.IsField(inputs.Span) && inputs.West!=inputs.East &&
                ours.Layout.CanBridge(inputs.Span,inputs.West,inputs.East) &&
                ours.ReportedContact(inputs.Builder) is Contact builder && builder.Seat==0 &&
                builder.Kind==Hull.Worker && builder.PaidAlloy==0 &&
                theirs.ReportedContact(inputs.Passenger) is Contact passenger && passenger.Seat==1 &&
                passenger.Kind==Hull.Worker && !game.IsWalkingToPost(inputs.Passenger) &&
                theirs.ReportedContact(inputs.Home) is Contact home && home.Seat==1 && home.Kind==Hull.Base;
        }

        internal static void VerifyDueFieldHistory(Duel game,RecordedMatch cut)
        {
            Require(game.Tick==cut.EndTick && cut.StartTick==0 && cut.InputCount==4 && cut.Staged &&
                !cut.StagedAtStart && cut.Seed==IndustrialSeed && cut.SnapshotEvery==Duel.Rate &&
                cut.FingerprintEvery==1,"The original paid field approach lost its recorded prefix");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Origin==InputOrigin.Player && ready.Seat==seat && ready.Tick==0 &&
                    ready.Accepted && ready.Order.Same(Ready),"Missing due-work deployment command");
                var fixture=cut.Input(RidgeCapacity.PairedSeats+seat);
                Require(fixture.Origin==InputOrigin.Fixture && fixture.Seat==-1 && fixture.Tick==game.Tick &&
                    fixture.Accepted && fixture.Data!=null && fixture.FixtureIds(out _).IsEmpty,
                    "Missing original engineering or boarding placement");
            }
        }

        // Start both variants from the same verified play-and-fixture cut.
        // Closing their orders again must immediately suppress both scans.
        private static void RecordedFieldOrders()
        {
            var (game,inputs)=Scenario.Situation.Load<DueFieldInputs>("due-field-orders",startGameplay:false);
            Require(AtDueFieldOrdersCut(game,inputs),"Wrong paid field approach");
            var place=RidgeBridgePermit.Place(game.View(0).Layout,inputs.Builder,inputs.Span,inputs.West,inputs.East);
            int builder=inputs.Builder, passenger=inputs.Passenger, home=inputs.Home;
            Console.WriteLine($"CHECK due field orders on {game.View(0).Layout.Code}, span {place.X}, tick {game.Tick}");
            CompareDueWork(game,(branch,scan)=>
            {
                var before=branch.View(0);
                int fee=branch.Config.BridgePrice(before.Own,true);
                Scenario.Order(branch,0,place);
                var booked=Actor(branch,0,builder);
                Require(booked.PaidAlloy==fee && branch.View(0).Stock==before.Stock-fee &&
                    (booked.X,booked.Y)!=(booked.TargetX,booked.TargetY),"No paid bridge approach before work");
                Order(branch,1,Maneuver.Shelter,passenger,home);
                branch.CountDueWork(scan);
                branch.Step();
                int expected=scan ? inputs.Start.Rows : 1;
                var walking=Actor(branch,0,builder);
                int firstSpan=branch.SpanVisits, firstBoarding=branch.BoardingVisits;
                bool approaching=branch.IsWalkingToPost(passenger);
                Require(branch.IntactPasses==(scan ? 0 : 1) &&
                    branch.SpanVisits==expected && branch.BoardingVisits==expected &&
                    walking.State==Work.Engineer && walking.PaidAlloy==fee &&
                    (walking.X,walking.Y)!=(booked.X,booked.Y) && branch.IsWalkingToPost(passenger),
                    "An assigned approach missed its first check");
                Order(branch,0,Maneuver.Stop,builder);
                Order(branch,1,Maneuver.Stop,passenger);
                branch.Step();
                Require(branch.IntactPasses==(scan ? 0 : 2) &&
                    branch.View(0).Stock==before.Stock && Actor(branch,0,builder).PaidAlloy==0 &&
                    !branch.IsWalkingToPost(passenger) &&
                    branch.SpanVisits==(scan ? 2*expected : 1) && branch.BoardingVisits==branch.SpanVisits,
                    "Cancellation retained a pending order or bridge payment");
                Scenario.ObserveOutcome(scan ? "scan-field" : "indexed-field",new
                {
                    Actors=inputs.Start.Rows, Fee=fee, Booked=booked.PaidAlloy,
                    Walking=walking.State==Work.Engineer && (walking.X,walking.Y)!=(booked.X,booked.Y),
                    Approaching=approaching, FirstSpan=firstSpan, FirstBoarding=firstBoarding,
                    FinalSpan=branch.SpanVisits, FinalBoarding=branch.BoardingVisits,
                    Refunded=branch.View(0).Stock==before.Stock, RemainingPayment=Actor(branch,0,builder).PaidAlloy,
                    StillApproaching=branch.IsWalkingToPost(passenger)
                });
            },"Boarding or engineering changed a recorded result",replayPrefix:true);
            Console.WriteLine("PASS due field orders: paid approach, shelter, cancellation, refund and exact replay");
        }

        internal sealed record DueStandingInputs(DueWorkInputs Start,int Seat,int Home,int Depot,
            int X,int Y,int OpeningRows,int OpeningStock);

        internal static (Duel Game,DueStandingInputs Inputs) AuthorDueStandingProducers(int seat)
        {
            if((uint)seat>=RidgeCapacity.PairedSeats) throw new ArgumentOutOfRangeException(nameof(seat));
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                survey:Scenario.Situation.Proposals(RidgeMap.Reference));
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady,"Deployment readiness");
            int home=Own(game,seat,Hull.Base).Id;
            int rows=game.ActorMembership.Field, stock=game.View(seat).Stock;
            Require(Enumerable.Range(0,game.SeatCount).All(i=>!game.View(i).Units.Any(c=>c.Seat==i && c.Kind==Hull.Depot)),
                "Standing production requires a founding world before adding one depot");
            var depot=game.FrontierDepot(seat);
            return (game,new DueStandingInputs(DueStart(game),seat,home,depot.Id,depot.X,depot.Y,rows,stock));
        }

        internal static bool AtDueStandingProducersCut(Duel game,DueStandingInputs inputs,int seat)
        {
            if((uint)seat>=RidgeCapacity.PairedSeats || inputs.Seat!=seat || game.Tick!=0 ||
                !AtDueStart(game,inputs.Start,RidgeConfig.Standard,staged:true) ||
                game.ActorMembership.Field!=inputs.OpeningRows+1) return false;
            var view=game.View(seat);
            var rival=game.View(1-seat);
            bool Unpaid(Contact producer,Hull kind) => producer.Seat==seat && producer.Kind==kind &&
                producer.Health>0 && producer.BuildTicks==0 && producer.State==Work.Idle &&
                producer.PaidAlloy==0 && producer.Queued==0 && producer.Jobs.Length==0;
            return view.Stock==inputs.OpeningStock && view.ReportedContact(inputs.Home) is Contact home &&
                Unpaid(home,Hull.Base) && view.ReportedContact(inputs.Depot) is Contact depot &&
                Unpaid(depot,Hull.Depot) && (depot.X,depot.Y)==(inputs.X,inputs.Y) &&
                view.Units.Count(c=>c.Seat==seat && c.Kind==Hull.Depot)==1 &&
                !rival.Units.Any(c=>c.Seat==rival.Seat && c.Kind==Hull.Depot) &&
                view.Layout.Structures.Any(s=>s.Id==depot.Id && s.Seat==seat && s.Kind==Hull.Depot &&
                    (s.X,s.Y)==(inputs.X,inputs.Y));
        }

        private static RidgeConfig DueIdleRules() => CapacityRules(("capacity",Duel.IndexedRoster));
        private static Duel DueCapacityGame(RidgeConfig? rules=null,int seed=68231) =>
            CapacityGame(rules,solo:false,survey:Scenario.Situation.Proposals(RidgeMap.Generate(seed)));

        internal static (Duel Game,DueWorkInputs Inputs) AuthorDueIdleRoster()
        {
            var game=DueCapacityGame(DueIdleRules());
            CapacityStart(game);
            game.StageActiveRoster();
            game.MarkStagedFixture();
            _=Scenario.Record(game,2,1);
            return (game,DueStart(game));
        }

        internal static bool AtDueIdleRosterCut(Duel game,DueWorkInputs inputs) =>
            AtDueStart(game,inputs,DueIdleRules(),staged:true) && game.Config.Capacity==Duel.IndexedRoster &&
            game.ActorMembership.Field>sizeof(uint)*8;

        internal static void DueWorkChecks() => Checks.RunFamilies("DUE_WORK");

        internal static IEnumerable<Checks.Family> DueWorkFamilies()
        {
            yield return new("RecordedFieldOrders",RecordedFieldOrders);
            yield return new("PreparationGraph",PreparationGraph);
            yield return new("PreparationCancellation",PreparationCancellation);
            yield return new("StandingProducers.Seat0",()=>StandingProducers(0));
            yield return new("StandingProducers.Seat1",()=>StandingProducers(1));
            yield return new("IdleDueWork",IdleDueWork);
            yield return new("PaidDueWork",PaidDueWork);
            yield return new("FieldSelection",()=>CheckDueRoster(fieldSelection:true));
            yield return new("PartialCasualtyTail",()=>CheckDueRoster(fieldSelection:false));
            yield return new("PackedCasualtyTail",PackedCasualtyTail);
            yield return new("LinkedProducerDeaths",LinkedProducerDeaths);
            yield return new("StaleMembership",StaleMembership);
        }

        private static void StandingProducers(int seat)
        {
            // Two producers enter on the same tick. A stale count would
            // double-pay. Per-producer rebuilding would mask that bug.
            var (game,inputs)=Scenario.Situation.Load<DueStandingInputs>($"due-standing-producers-{seat}",startGameplay:false);
            Require(AtDueStandingProducersCut(game,inputs,seat),"Wrong occupied depot before standing production");
            int home=inputs.Home, yard=inputs.Depot;
            var view=game.View(seat);
            var roster=RidgeRecruitment.From(view);
            Require(roster.Check(Actor(game,seat,home),Hull.Patrol)==Standby.Ready &&
                roster.Check(Actor(game,seat,yard),Hull.Patrol)==Standby.Ready,
                "Both occupied producers must be able to fill the same order");
            int goal=roster.Strength(Hull.Patrol)+1;
            int before=game.StrengthBuilds;
            Scenario.StartTimedGameplay(game);
            Order(game,seat,Maneuver.Maintain,home,(int)Hull.Patrol,goal);
            Order(game,seat,Maneuver.Maintain,yard,(int)Hull.Patrol,goal);
            game.Step();
            var now=game.View(seat);
            Require(game.StrengthBuilds-before==1 &&
                RidgeRecruitment.From(now).Strength(Hull.Patrol)==goal &&
                now.Stock==view.Stock-view.Config.Price(Hull.Patrol) &&
                Actor(game,seat,home).Queued==1 && Actor(game,seat,yard).Queued==0,
                "Standing orders repeated a roster or paid twice");
            Scenario.ObserveOutcome("standing-producers",new
            {
                Seat=seat, Rebuilds=game.StrengthBuilds-before, Goal=goal,
                Strength=RidgeRecruitment.From(now).Strength(Hull.Patrol),
                Fee=view.Config.Price(Hull.Patrol), StockSpent=view.Stock-now.Stock,
                HomeQueued=Actor(game,seat,home).Queued, YardQueued=Actor(game,seat,yard).Queued
            });
            Console.WriteLine($"PASS simultaneous standing producers on seat {seat}");
        }

        private static void IdleDueWork()
        {
            void Idle(Duel game,bool scan)
            {
                game.CountDueWork(scan);
                int first=game.View(0).Units.First(c=>c.Kind==Hull.Worker && c.Seat==0).Id;
                int last=game.View(1).Units.Last(c=>c.Kind==Hull.Worker && c.Seat==1).Id;
                int count=game.ActorMembership.Field;
                Order(game,0,Maneuver.Duty,first,(int)Duty.Service);
                Order(game,1,Maneuver.Duty,last,(int)Duty.Service);
                game.CheckDueInputs(scan);
                game.CheckTickGraph();
                Require(game.StandingVisits==(scan ? count : 2) && game.WorkVisits==(scan ? count : 0) &&
                    game.FarVisits==(scan ? game.View(1).Units.Count(c=>c.Seat==1) : 0),
                    "Idle rows or a final-page posting escaped the work selection");
                int baseline=scan ? count : 0;
                Require(game.TerrainVisits==2*baseline && game.SpanVisits==baseline && game.BoardingVisits==baseline,
                    "Idle terrain, engineering or boarding scan");
                Scenario.ObserveOutcome(scan ? "scan-idle" : "indexed-idle",new
                {
                    Actors=count, Terrain=game.TerrainVisits, Spans=game.SpanVisits, Boarding=game.BoardingVisits,
                    Work=game.WorkVisits, Standing=game.StandingVisits, Far=game.FarVisits
                });
                Console.WriteLine($"DUE fields scan={scan} actors={count} terrain={game.TerrainVisits} span={game.SpanVisits} board={game.BoardingVisits}");
                Console.WriteLine($"DUE idle scan={scan} actors={count} work={game.WorkVisits} standing={game.StandingVisits} far={game.FarVisits}");
            }

            var (idle,idleInputs)=Scenario.Situation.Load<DueWorkInputs>("due-idle-roster",startGameplay:false);
            Require(AtDueIdleRosterCut(idle,idleInputs),"Wrong idle workload roster");
            CompareDueWork(idle,Idle,"Idle workload changed its archive");
            Console.WriteLine("PASS idle due work: scan and indexed visit bounds and exact replay");
        }

        // Run the full scan and indexed selector against the identical cut.
        // The managed case retains the indexed stream; the scan archive must
        // be byte-identical and independently replays before that comparison.
        private static void CompareDueWork(Duel start,Action<Duel,bool> execute,
            string mismatch,bool replayPrefix=false)
        {
            var journal=start.Recording!;
            var cut=journal.Capture();
            var origin=start.CaptureCheckpoint();
            var knowledge=start.CaptureKnowledge();
            byte[] baseline;
            int scanTick, scanReplayTick;
            using(RidgePreparation.Control(1))
            {
                var scan=replayPrefix ? cut.Fork(cut.EndTick,cut.InputCount) : origin.Restore();
                if(!replayPrefix) scan.RestoreKnowledge(knowledge);
                Require(origin.State.SequenceEqual(scan.SaveState()) && start.Phase==RidgePhase.Idle &&
                    scan.Phase==start.Phase && scan.StagedSource==start.StagedSource &&
                    Enumerable.Range(0,start.SeatCount).All(seat=>
                    {
                        var before=start.View(seat);
                        var after=scan.View(seat);
                        return before.Exploration is { } prior && after.Exploration is { } current &&
                            prior.SameCoverage(current) && prior.Buildings.ToArray().SequenceEqual(current.Buildings.ToArray()) &&
                            ObservationBytes(before).SequenceEqual(ObservationBytes(after));
                    }),"Restored due-work branch changed its opening authority or permitted observations");
                using var reference=scan.Continue(cut);
                using(Scenario.TimedGameplay(scan,"scan")) execute(scan,true);
                using var verification=Scenario.TimingVerification();
                scanTick=scan.Tick;
                scanReplayTick=CapacityReplay(reference,scan).Tick;
                baseline=reference.Capture().Encode();
            }
            using(RidgePreparation.Control(2,reverse:true))
            {
                using(Scenario.TimedGameplay(start,"indexed")) execute(start,false);
                using var verification=Scenario.TimingVerification();
                int indexedReplayTick=CapacityReplay(journal,start,start.CheckpointTerrain).Tick;
                bool sameArchive=baseline.SequenceEqual(journal.Capture().Encode());
                Require(sameArchive,mismatch);
                Scenario.ObserveOutcome("replay-equivalence",new
                {
                    ScanTick=scanTick, IndexedTick=start.Tick, ScanReplayTick=scanReplayTick,
                    IndexedReplayTick=indexedReplayTick, SameArchive=sameArchive
                });
            }
        }

        private static int DuePaidDuration => RidgeConfig.Setting(GridField("Worker.ticks")).Min;
        private static RidgeConfig DuePaidRules() =>
            CapacityRules(("Worker.ticks",DuePaidDuration),("deployTicks",0),("startAlloy",2000));

        internal static (Duel Game,DuePaidInputs Inputs) AuthorDuePaidWork()
        {
            var game=DueCapacityGame(DuePaidRules(),ScenarioRules.DefaultSeed);
            CapacityStart(game);
            var spot=CivicUnitGround(game,1,(Hull.Eccentric,0));
            int civic=game.CivicFixture(1,Hull.Eccentric,spot.X,spot.Y);
            game.ChargeRim(civic);
            game.MarkStagedFixture();
            _=Scenario.Record(game,Duel.Rate,1);
            return (game,new DuePaidInputs(DueStart(game),civic));
        }

        internal static bool AtDuePaidWorkCut(Duel game,DuePaidInputs inputs) =>
            AtDueStart(game,inputs.Start,DuePaidRules(),staged:true) &&
            game.SourceSeed==ScenarioRules.DefaultSeed &&
            game.View(1).ReportedContact(inputs.Civic) is Contact civic && civic.Seat==1 &&
            civic.Kind==Hull.Eccentric && civic.Detail.Charge==2 && Own(game,0,Hull.Base).Queued==0;

        private static void PaidDueWork()
        {
            // Compare identical orders, every mark, the replay and actor
            // state. Include a blocked-off interval between duty deadlines,
            // a paid spawn and a cooling cycle that becomes inactive.
            int duration=DuePaidDuration;
            var (active,inputs)=Scenario.Situation.Load<DuePaidInputs>("due-paid-work",startGameplay:false);
            Require(AtDuePaidWorkCut(active,inputs),"Wrong charged Eccentric before the paid work transition");
            int rim=inputs.Civic;
            void Run(Duel game,bool scan)
            {
                game.CountDueWork(scan);
                int worker=Own(game,0,Hull.Worker).Id, hq=Own(game,0,Hull.Base).Id;
                int before=game.ActorMembership.Field;
                int stock=game.View(0).Stock, start=game.Tick;
                var notifications=new List<RidgeOrderResult>();
                void Observe(RidgeOrderResult result)
                {
                    if(result.Unit==hq) notifications.Add(result);
                }
                game.OrderChanged+=Observe;
                try
                {
                    Order(game,0,Maneuver.Train,hq,(int)Hull.Worker);
                    var ticket=Actor(game,0,hq).Jobs.Single();
                    int stockSpent=stock-game.View(0).Stock;
                    Require(ticket.Id>0 && ticket.Kind==Hull.Worker &&
                        ticket.Alloy==game.Config.Price(Hull.Worker) && game.View(0).Stock==stock-ticket.Alloy,
                        "No real paid worker reservation");
                    Order(game,0,Maneuver.Duty,worker,(int)Duty.Service);
                    game.Step();
                    int firstCharge=Actor(game,1,rim).Detail.Charge, firstQueue=Actor(game,0,hq).QueueTicks;
                    Require(Actor(game,1,rim).Detail.Charge==1 && Actor(game,0,hq).QueueTicks==duration-1,
                        "Cooling or paid work missed its first tick");
                    int first=game.StandingVisits;
                    game.Step();
                    int secondCharge=Actor(game,1,rim).Detail.Charge;
                    Require(Actor(game,1,rim).Detail.Charge==0 && (scan || first==1 && game.StandingVisits==first),
                        "Repeated a sleeping duty or missed a cooling tick");
                    Scenario.Advance(game,duration-2);
                    Require(game.ActorMembership.Field==before+1 && Actor(game,0,hq).Queued==0 &&
                        game.StandingVisits>first,"Lost spawn or standing deadline");
                    Require(notifications.Count==2 && notifications.All(r=>r.Seat==0 && r.Ticket==ticket.Id &&
                        r.Alloy==ticket.Alloy && r.Rare==ticket.Rare) &&
                        notifications[0].Stage==RidgeOrderStage.Reserved && notifications[0].Tick==start &&
                        notifications[0].Pending==1 && notifications[1].Stage==RidgeOrderStage.Completed &&
                        notifications[1].Tick==game.Tick && notifications[1].Pending==0 &&
                        notifications[1].Actor>0 && Actor(game,0,notifications[1].Actor).Kind==Hull.Worker,
                        "The paid worker must emit one reservation and one completion for the same ticket");
                    Order(game,0,Maneuver.Stop,worker);
                    int done=game.WorkVisits;
                    game.Step();
                    Require(scan || game.WorkVisits==done && game.FarVisits==2,
                        "Empty production or cooled equipment remained due");
                    Scenario.ObserveOutcome(scan ? "scan-paid" : "indexed-paid",new
                    {
                        Duration=duration, Fee=ticket.Alloy, StockSpent=stockSpent, FirstCharge=firstCharge,
                        FirstQueue=firstQueue, SecondCharge=secondCharge, NewActors=game.ActorMembership.Field-before,
                        RemainingJobs=Actor(game,0,hq).Queued, Ticket=ticket.Id, ReservationTicket=notifications[0].Ticket,
                        CompletionTicket=notifications[1].Ticket, ReservedAt=notifications[0].Tick,
                        CompletedAt=notifications[1].Tick, ReservedPending=notifications[0].Pending,
                        CompletedPending=notifications[1].Pending, Spawned=notifications[1].Actor,
                        WorkAfterStop=game.WorkVisits-done, FarAfterStop=game.FarVisits
                    });
                }
                finally { game.OrderChanged-=Observe; }
                Console.WriteLine($"DUE scan={scan} work={game.WorkVisits} standing={game.StandingVisits} far={game.FarVisits}");
            }

            CompareDueWork(active,Run,"Ordered work changed an input or fingerprint");
            CheckPaidTrainingClock(active.CaptureCheckpoint().Restore());
            Console.WriteLine("PASS due work deadlines, cooling, paid spawn and exact replay");
        }

        private static void CheckPaidTrainingClock(Duel game)
        {
            const int seat=0;
            int hq=Own(game,seat,Hull.Base).Id;
            int stock=game.View(seat).Stock;
            Order(game,seat,Maneuver.Train,hq,(int)Hull.Worker);
            var ticket=Actor(game,seat,hq).Jobs.Single();
            Require(ticket.Alloy>0 && game.View(seat).Stock==stock-ticket.Alloy,
                "Countdown control needs a real paid ticket");
            var terrain=game.CheckpointTerrain.DepositGround();
            void CheckAccepted(int remaining)
            {
                var checkpoint=Duel.RestoreState(game.SaveState(),game.Scale,terrain);
                SeatPacket(game.View(seat),out var report);
                var saved=Actor(checkpoint,seat,hq);
                var received=report.ReportedContact(hq);
                Require(saved.QueueTicks==remaining && saved.Jobs.Single().Equals(ticket) &&
                    received!=null && received.QueueTicks==remaining && received.Jobs.Single().Equals(ticket),
                    "Legal paid countdown changed across checkpoint or report");
            }
            CheckAccepted(ticket.Duration);
            int initial=Actor(game,seat,hq).QueueTicks;
            game.Step();
            CheckAccepted(ticket.Duration-1);
            int afterStep=Actor(game,seat,hq).QueueTicks;
            Require(game.Tick>ticket.Duration+1,"Match clock did not exceed the countdown bound");

            void CheckRejected(int wrong)
            {
                game.CorruptTrainingClock(hq,wrong);
                byte[] checkpoint=game.SaveState();
                using var packet=new MemoryStream();
                using(var writer=new BinaryWriter(packet,System.Text.Encoding.UTF8,leaveOpen:true))
                    DuelWire.WriteView(writer,game.View(seat));
                packet.Position=0;
                using var reader=new BinaryReader(packet);
                Require(reader.ReadByte()==DuelWire.Playing,"Missing paid countdown report");
                RejectRecording(()=>Duel.RestoreState(checkpoint,game.Scale,terrain),$"saved training countdown {wrong}");
                RejectRecording(()=>DuelWire.ReadView(reader,scale:game.Scale),$"reported training countdown {wrong}");
            }
            CheckRejected(ticket.Duration+1);
            CheckRejected(game.Tick);
            game.CorruptTrainingClock(hq,ticket.Duration-1);
            Order(game,seat,Maneuver.CancelJob,hq,ticket.Id);
            Require(Actor(game,seat,hq) is { Queued:0, QueueTicks:0 },"Cancellation kept a head or its countdown");
            var canceled=Actor(game,seat,hq);
            Scenario.ObserveOutcome("paid-clock",new
            {
                Initial=initial, AfterStep=afterStep, BadDuration=ticket.Duration+1, BadTick=game.Tick,
                RemainingJobs=canceled.Queued, RemainingTicks=canceled.QueueTicks
            });
            CheckRejected(1);
        }

        // Deliberate invalid orders and casualties stay outside the replay
        // archive. Compare the actual detached branch and its observations.
        private static void CheckDueRoster(bool fieldSelection)
        {
            const string id="due-idle-roster";
            var (game,inputs)=Scenario.Situation.Load<DueWorkInputs>(id,startGameplay:false,compareRecording:false);
            Require(AtDueIdleRosterCut(game,inputs),"Wrong idle roster for the packed-page control");
            var branch=ForkDueControl(game)();
            RunDueControl(id,inputs,branch,fieldSelection ? "field-selection" : "partial-tail",(witness,_) =>
            {
                using var reverse=RidgePreparation.Control(2,reverse:true);
                if(fieldSelection) branch.CheckFieldSelection(witness);
                else branch.CheckIntactRoster(false,witness);
            },validEndReport:false);
            Console.WriteLine(fieldSelection
                ? "PASS due field selection: dense and sparse order, omitted member, reverse boarding and retirement"
                : "PASS due partial casualty tail: final-slot survivor and retirement");
        }

        private static RidgeConfig DueTailRules(bool packed) => packed ?
            CapacityRules(("fog",0),("capacity",RidgeCapacity.Mobile),("siteLimit",RidgeCapacity.Sites)) :
            RidgeConfig.Standard;

        internal static (Duel Game,DueWorkInputs Inputs) AuthorDueTail(bool packed)
        {
            var game=DueCapacityGame(DueTailRules(packed));
            CapacityStart(game);
            return (game,DueStart(game));
        }

        internal static bool AtDueTailCut(Duel game,DueWorkInputs inputs,bool packed) =>
            AtDueStart(game,inputs,DueTailRules(packed),staged:false) &&
            Own(game,0,Hull.Base).Queued==0 && Own(game,1,Hull.Base).Queued==0;

        private static Func<Duel> ForkDueControl(Duel game)
        {
            var origin=game.CaptureCheckpoint();
            var knowledge=game.CaptureKnowledge();
            return ()=>
            {
                var branch=origin.Restore();
                branch.RestoreKnowledge(knowledge);
                return branch;
            };
        }

        private static void RunDueControl(string id,DueWorkInputs inputs,Duel game,string mode,
            Action<BinaryWriter,Action<int,Directive>> run,bool validEndReport)
        {
            Scenario.Situation.CompareDirect(id,inputs,game,mode,() =>
            {
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                var results=new List<RidgeOrderResult>();
                int commands=0;
                void Submit(int seat,Directive order)
                {
                    int tick=game.Tick;
                    bool accepted=game.Apply(seat,order);
                    commands++;
                    writer.Write(tick);
                    writer.Write(seat);
                    DirectiveCodec.Write(writer,order);
                    writer.Write(accepted);
                    Require(accepted,$"Due work rejected {order.Action} from seat {seat} at tick {tick}");
                }
                void Observe(RidgeOrderResult result) => results.Add(result);
                game.OrderChanged+=Observe;
                try
                {
                    using var timed=Scenario.TimedGameplay(game,mode);
                    run(writer,Submit);
                }
                finally { game.OrderChanged-=Observe; }
                writer.Write(results.Count);
                foreach(var result in results)
                {
                    writer.Write(result.Tick);
                    writer.Write(result.Seat);
                    writer.Write(result.Unit);
                    writer.Write((int)result.Stage);
                    writer.Write((int)result.Reason);
                    writer.Write(result.Ticket);
                    writer.Write(result.Alloy);
                    writer.Write(result.Rare);
                    writer.Write(result.Actor);
                    writer.Write(result.Pending);
                }
                if(!validEndReport) game.WriteDueControlState(writer);
                writer.Flush();
                return (bytes.ToArray(),commands);
            },validEndReport);
        }

        private static void PackedCasualtyTail()
        {
            const string id="due-tail-packed";
            var (game,inputs)=Scenario.Situation.Load<DueWorkInputs>(id,startGameplay:false,compareRecording:false);
            Require(AtDueTailCut(game,inputs,packed:true),"Wrong opening for the packed casualty control");
            var full=ForkDueControl(game)();
            RunDueControl(id,inputs,full,"packed-tail",(witness,_) => full.CheckPackedCasualtyRoster(witness),
                validEndReport:false);
            Console.WriteLine($"PASS full packed casualty field at {RidgeCapacity.Contacts} rows");
        }

        private const string DueNeutralCut="due-tail-ready";

        private static (Func<Duel> Fork,DueWorkInputs Inputs) DueTailBranches()
        {
            var (game,inputs)=Scenario.Situation.Load<DueWorkInputs>(DueNeutralCut,startGameplay:false,compareRecording:false);
            Require(AtDueTailCut(game,inputs,packed:false),"Wrong opening for the due membership control");
            return (ForkDueControl(game),inputs);
        }

        private static void LinkedProducerDeaths()
        {
            var (fork,inputs)=DueTailBranches();
            var game=fork();
            RunDueControl(DueNeutralCut,inputs,game,"linked-producers",(_,submit) =>
            {
                for(int seat=0;seat<game.SeatCount;seat++)
                    submit(seat,new Directive(Maneuver.Train,Own(game,seat,Hull.Base).Id,(int)Hull.Worker));
                game.CheckLinkedDeaths();
            },validEndReport:true);
            Console.WriteLine("PASS linked producer deaths");
        }

        private static void StaleMembership()
        {
            var (fork,inputs)=DueTailBranches();
            bool Wake(bool stale)
            {
                var game=fork();
                bool woke=false;
                RunDueControl(DueNeutralCut,inputs,game,stale ? "stale" : "current",(witness,submit) =>
                {
                    woke=game.WakeAfterReentry(stale,submit);
                    witness.Write(woke);
                },validEndReport:true);
                return woke;
            }
            bool staleWoke=Wake(true), currentWoke=Wake(false);
            Require(!staleWoke && currentWoke,"Stale membership was not detected");
            Scenario.ObserveOutcome("membership-wake",new { StaleWoke=staleWoke, CurrentWoke=currentWoke });
            Console.WriteLine("PASS stale reentry control");
        }
    }
}
