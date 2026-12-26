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
        partial void DueVisit(RidgePhase phase)
        {
            if(phase==RidgePhase.Work) WorkVisits++;
            else if(phase==RidgePhase.Standing) StandingVisits++;
            else if(phase==RidgePhase.Economy) FarVisits++;
        }

        internal void CountDueWork(bool scan)
        {
            WorkVisits=StandingVisits=FarVisits=0;
            dueWork.Scan=scan;
        }

        internal int StrengthBuilds => dueWork.StrengthBuilds;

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

        internal static void DueWorkChecks()
        {
            PreparationGraph();
            PreparationCancellation();
            // Two producers enter on the same tick. A stale count would
            // double-pay. Per-producer rebuilding would mask that bug.
            for(int seat=0;seat<2;seat++)
            {
                var game=Match();
                int home=Own(game,seat,Hull.Base).Id, yard=game.ExtraWorks(seat);
                var view=game.View(seat);
                int goal=RidgeRecruitment.From(view).Strength(Hull.Patrol)+1;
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
            // Compare identical orders, every mark, the replay and actor
            // state. Include a blocked-off interval between duty deadlines,
            // a paid spawn and a cooling cycle that becomes inactive.
            byte[] Run(bool scan)
            {
                int duration=RidgeConfig.WorldSetting(GridField("Worker.ticks")).Min;
                var rules=CapacityRules(("Worker.ticks",duration),("deployTicks",0),("startAlloy",2000));
                var game=CapacityGame(rules,solo:false,
                    survey:RidgeMap.Generate(ScenarioRules.DefaultSeed).WithFrontier(true,true));
                CapacityStart(game);
                var spot=CivicGround(game.View(1));
                int rim=game.CivicFixture(1,Hull.Eccentric,spot.X,spot.Y);
                game.ChargeRim(rim);
                game.Inherit(true,game.SourceSeed);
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

            byte[] Idle(bool scan)
            {
                var game=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(game);
                game.StageActiveRoster();
                game.Inherit(true,game.SourceSeed);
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
                CapacityReplay(journal,game);
                Console.WriteLine($"DUE idle scan={scan} actors={count} work={game.WorkVisits} standing={game.StandingVisits} far={game.FarVisits}");
                return journal.Capture().Encode();
            }

            byte[] idle,active;
            using(RidgePreparation.Control(1)) { idle=Idle(true); active=Run(true); }
            using(RidgePreparation.Control(2,reverse:true))
            {
                Require(idle.SequenceEqual(Idle(false)),"Idle workload changed its archive");
                Require(active.SequenceEqual(Run(false)),"Ordered work changed an input or fingerprint");
            }
            Scenario.Isolated(() =>
            {
                foreach(bool stale in new[]{true,false})
                {
                    var game=CapacityGame(solo:false);
                    CapacityStart(game);
                    Require(game.WakeAfterReentry(stale)!=stale,"Stale membership was not detected");
                }
            });
            Console.WriteLine("PASS due work, deadlines, cooling, paid spawn, stale reentry control and exact replay");
        }
    }
}
