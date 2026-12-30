#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Crossing
{
    public sealed partial class Duel
    {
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
        internal void CheckFieldSelection()
        {
            units.ForSeat(0);
            int n=units.Count;
            if(n<=sizeof(uint)*8 || n%32==0) throw new InvalidOperationException("Need a partial final page");
            bool Matches(bool spans)
            {
                var rows=dueWork.Field(this,spans);
                for(int i=0;i<units.Count;i++)
                {
                    var u=units[i];
                    if((spans ? u.Span>=0 : u.AimSite>=0 || u.State==Work.Fell) && rows.Next()!=i)
                        return false;
                }
                return rows.Next()<0;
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
            if(frozen.Next()!=0 || frozen.Next()!=n-1 || frozen.Next()>=0 || !Matches(false))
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
                if(units[i].State==Work.Board && (boarding.Previous()!=i || !units.Remove(units[i])))
                    throw new InvalidOperationException("Wrong reverse boarding priority");
            if(boarding.Previous()>=0 || units.Count==n) throw new InvalidOperationException("Unexpected arrivals");
            first.Health=0;
            if(units.RetireDead()!=1) throw new InvalidOperationException("Missing retired active rank");
            units.ForSeat(0);
            if(!Matches(true) || !Matches(false)) throw new InvalidOperationException("Casualty kept a field order");
        }

        internal int IntactPasses => dueWork.IntactPasses;
        internal int StrengthBuilds => dueWork.StrengthBuilds;

        // Fill the actual packed casualty reader to its contact limit.
        // These deliberately overlapping idle rows never advance the world
        // or enter a recording. They exercise roster storage and settlement.
        internal void CheckPackedCasualtyRoster()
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
            CheckIntactRoster(true);
        }

        // Isolated invalid and boundary controls. Move the only qualifying
        // building on a bank to the final packed and ordered slot. Changing
        // only health or completion must invalidate an earlier answer.
        internal void CheckIntactRoster(bool full)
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
            if(destroyed!=2 || IntactPasses!=before || homes.Any(u=>Find(u.Id)!=null))
                throw new InvalidOperationException("Lost a synchronous producer death");
        }

        internal void CheckTickGraph()
        {
            bool blocked=false;
            void InvalidEdge(RidgePhase phase)
            {
                if(phase!=RidgePhase.Grid) return;
                try { EnterPhase(RidgePhase.Combat); }
                catch(InvalidOperationException error) when(error.Message.StartsWith("Unmet phase dependency",StringComparison.Ordinal))
                { blocked=Phase==RidgePhase.Grid; }
            }
            PhaseChanged+=InvalidEdge;
            try { Step(); }
            finally { PhaseChanged-=InvalidEdge; }
            if(!blocked || Phase!=RidgePhase.Idle)
                throw new InvalidOperationException("A tick skipped pursuit or travel");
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
        internal bool WakeAfterReentry(bool stale)
        {
            var crew=units.First(u=>u.Seat==0 && u.Kind==Hull.Worker);
            if(!Apply(0,new Directive(Maneuver.Duty,crew.Id,(int)Duty.Service)))
                throw new InvalidOperationException("Could not post the service crew");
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

        // Start both variants from the same verified play-and-fixture cut.
        // Closing their orders again must immediately suppress both scans.
        private static void RecordedFieldOrders()
        {
            var board=RidgeMap.Generate(IndustrialSeed,false);
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,board);
            using var setup=Scenario.Record(game,seed:IndustrialSeed);
            CapacityStart(game);
            var crew=Own(game,0,Hull.Worker);
            int builder=crew.Id, passenger=Own(game,1,Hull.Worker).Id, home=Own(game,1,Hull.Base).Id;
            var place=StageDueEngineering(game,crew);
            game.StageDoor(home,passenger);
            Console.WriteLine($"CHECK due field orders on {game.View(0).Layout.Code}, span {place.X}, tick {game.Tick}");
            var ready=setup.Capture();
            ready.Verify();
            byte[] Run(bool scan)
            {
                var branch=ready.Fork(game.Tick,ready.InputCount);
                using var journal=Scenario.Record(branch,Duel.Rate,1);
                var before=branch.View(0);
                int fee=branch.Config.BridgePrice(before.Own,true);
                Scenario.Order(branch,0,place);
                var booked=Actor(branch,0,builder);
                Require(booked.PaidAlloy==fee && branch.View(0).Stock==before.Stock-fee &&
                    (booked.X,booked.Y)!=(booked.TargetX,booked.TargetY),"No paid bridge approach before work");
                Order(branch,1,Maneuver.Shelter,passenger,home);
                branch.CountDueWork(scan);
                branch.Step();
                int expected=scan ? game.ActorMembership.Field : 1;
                var walking=Actor(branch,0,builder);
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
                CapacityReplay(journal,branch);
                return journal.Capture().Encode();
            }
            Require(Run(true).SequenceEqual(Run(false)),"Boarding or engineering changed a recorded result");
        }

        internal static void DueWorkChecks()
        {
            RecordedFieldOrders();
            PreparationGraph();
            PreparationCancellation();
            // Two producers enter on the same tick. A stale count would
            // double-pay. Per-producer rebuilding would mask that bug.
            for(int seat=0;seat<2;seat++)
            {
                var game=DeployedMatch();
                int home=Own(game,seat,Hull.Base).Id, yard=game.FrontierDepot(seat).Id;
                var view=game.View(seat);
                var roster=RidgeRecruitment.From(view);
                Require(roster.Check(Actor(game,seat,home),Hull.Patrol)==Standby.Ready &&
                    roster.Check(Actor(game,seat,yard),Hull.Patrol)==Standby.Ready,
                    "Both occupied producers must be able to fill the same order");
                int goal=roster.Strength(Hull.Patrol)+1;
                int before=game.StrengthBuilds;
                Order(game,seat,Maneuver.Maintain,home,(int)Hull.Patrol,goal);
                Order(game,seat,Maneuver.Maintain,yard,(int)Hull.Patrol,goal);
                game.Step();
                var now=game.View(seat);
                Require(game.StrengthBuilds-before==1 &&
                    RidgeRecruitment.From(now).Strength(Hull.Patrol)==goal &&
                    now.Stock==view.Stock-view.Config.Price(Hull.Patrol) &&
                    Actor(game,seat,home).Queued==1 && Actor(game,seat,yard).Queued==0,
                    "Standing orders repeated a roster or paid twice");
            }
            Console.WriteLine("PASS simultaneous standing producers on both seats");
            byte[] Idle(Duel game,bool scan)
            {
                game.CountDueWork(scan);
                int first=game.View(0).Units.First(c=>c.Kind==Hull.Worker && c.Seat==0).Id;
                int last=game.View(1).Units.Last(c=>c.Kind==Hull.Worker && c.Seat==1).Id;
                int count=game.ActorMembership.Field;
                using var journal=Scenario.Record(game,2,1);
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
                CapacityReplay(journal,game);
                Console.WriteLine($"DUE fields scan={scan} actors={count} terrain={game.TerrainVisits} span={game.SpanVisits} board={game.BoardingVisits}");
                Console.WriteLine($"DUE idle scan={scan} actors={count} work={game.WorkVisits} standing={game.StandingVisits} far={game.FarVisits}");
                return journal.Capture().Encode();
            }

            var idle=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
            CapacityStart(idle);
            idle.StageActiveRoster();
            idle.MarkStagedFixture();
            CompareDueWork(idle,Idle,"Idle workload changed its archive");

            DueWorkTransitions();
        }

        // A production opening rolls private deposits and can settle
        // a different paired draw for the same public survey. Begin
        // both executions with one realized authority and its knowledge.
        private static void CompareDueWork(Duel start,Func<Duel,bool,byte[]> execute,string mismatch)
        {
            var knowledge=start.CaptureKnowledge();
            var origin=start.CaptureCheckpoint();
            byte[] Branch(bool scan)
            {
                var game=origin.Restore();
                game.RestoreKnowledge(knowledge);
                Require(origin.State.SequenceEqual(game.SaveState()),
                    "Restored due-work branch changed its opening authority");
                return execute(game,scan);
            }
            byte[] baseline;
            using(RidgePreparation.Control(1)) baseline=Branch(true);
            using(RidgePreparation.Control(2,reverse:true))
                Require(baseline.SequenceEqual(Branch(false)),mismatch);
        }

        internal static void DueWorkTransitions()
        {
            // Compare identical orders, every mark, the replay and actor
            // state. Include a blocked-off interval between duty deadlines,
            // a paid spawn and a cooling cycle that becomes inactive.
            int duration=RidgeConfig.Setting(GridField("Worker.ticks")).Min;
            byte[] Run(Duel game,bool scan,int rim)
            {
                game.CountDueWork(scan);
                int worker=Own(game,0,Hull.Worker).Id, hq=Own(game,0,Hull.Base).Id;
                int before=game.ActorMembership.Field;
                using var journal=Scenario.Record(game,Duel.Rate,1);
                Order(game,0,Maneuver.Train,hq,(int)Hull.Worker);
                Order(game,0,Maneuver.Duty,worker,(int)Duty.Service);
                game.Step();
                Require(Actor(game,1,rim).Detail.Charge==1 && Actor(game,0,hq).QueueTicks==duration-1,
                    "Cooling or paid work missed its first tick");
                int first=game.StandingVisits;
                game.Step();
                Require(Actor(game,1,rim).Detail.Charge==0 && (scan || first==1 && game.StandingVisits==first),
                    "Repeated a sleeping duty or missed a cooling tick");
                Scenario.Advance(game,duration-2);
                Require(game.ActorMembership.Field==before+1 && Actor(game,0,hq).Queued==0 &&
                    game.StandingVisits>first,"Lost spawn or standing deadline");
                Order(game,0,Maneuver.Stop,worker);
                int done=game.WorkVisits;
                game.Step();
                Require(scan || game.WorkVisits==done && game.FarVisits==2,
                    "Empty production or cooled equipment remained due");
                CapacityReplay(journal,game);
                Console.WriteLine($"DUE scan={scan} work={game.WorkVisits} standing={game.StandingVisits} far={game.FarVisits}");
                return journal.Capture().Encode();
            }

            var active=CapacityGame(CapacityRules(("Worker.ticks",duration),("deployTicks",0),("startAlloy",2000)),
                solo:false,survey:RidgeMap.Generate(ScenarioRules.DefaultSeed));
            CapacityStart(active);
            var spot=CivicUnitGround(active,1,(Hull.Eccentric,0));
            int civic=active.CivicFixture(1,Hull.Eccentric,spot.X,spot.Y);
            active.ChargeRim(civic);
            active.MarkStagedFixture();
            CompareDueWork(active,(game,scan)=>Run(game,scan,civic),"Ordered work changed an input or fingerprint");
            Scenario.Isolated(() =>
            {
                var field=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(field);
                field.StageActiveRoster();
                using(var reverse=RidgePreparation.Control(2,reverse:true)) field.CheckFieldSelection();
                var cut=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(cut);
                cut.StageActiveRoster();
                using(var reverse=RidgePreparation.Control(2,reverse:true)) cut.CheckIntactRoster(false);
            });
            DueWorkPackedTail();
            Console.WriteLine("PASS due work, deadlines, cooling, paid spawn, stale reentry control and exact replay");
        }

        private static void DueWorkPackedTail()
        {
            Scenario.Isolated(() =>
            {
                var full=CapacityGame(CapacityRules(("fog",0),("capacity",RidgeCapacity.Mobile),
                    ("siteLimit",RidgeCapacity.Sites)),solo:false);
                CapacityStart(full);
                full.CheckPackedCasualtyRoster();
                Console.WriteLine($"PASS full packed casualty field at {RidgeCapacity.Contacts} rows");
                var paid=CapacityGame(solo:false);
                CapacityStart(paid);
                for(int seat=0;seat<paid.SeatCount;seat++)
                    Order(paid,seat,Maneuver.Train,Own(paid,seat,Hull.Base).Id,(int)Hull.Worker);
                paid.CheckLinkedDeaths();
                foreach(bool stale in new[]{true,false})
                {
                    var game=CapacityGame(solo:false);
                    CapacityStart(game);
                    Require(game.WakeAfterReentry(stale)!=stale,"Stale membership was not detected");
                }
            });
            Console.WriteLine("PASS linked producer deaths and stale reentry control");
        }
    }
}
