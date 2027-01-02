#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal int LiveActorCount=>units.Count(unit=>unit.Health>0);
    }

    // One match per process. The callbacks exist only in this checks assembly.
    internal static class Probe
    {
        private static string folder = "", scenario = "live";
        private static Injection injector=null!;
        private static bool active, lite, fields;
        internal static object? Signal;
        internal static readonly List<object> Denied=new();
        private static readonly Dictionary<(Duel game,int actor,int job),string> waits=new();
        internal static void Wait(Duel game,int actor,int job,string reason)
        {
            if(active) waits[(game,actor,job)]=reason;
        }
        internal static string? WaitFor(Duel game,int actor,int job)=>
            waits.TryGetValue((game,actor,job),out var reason) ? reason : null;
        private static MatchAudit? monitor;
        internal static MatchAudit? Audit => active ? monitor : null;
        private static ProbeHistory? recording;
        private static readonly Queue<string> recent = new();
        private static readonly IncrementalHash history = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private static readonly List<double> costs = new();
        private static int[] serials = Array.Empty<int>();
        private static int orders, events, missed, peakTick;
        private static long started;
        private static double peak, postWarmupPeak;
        private const int WarmupTicks=300;
        private static int damageEvents, postWarmupPeakTick, overBudget, firstOverBudgetTick;
        private static string? problem;
        private static MemoryMappedViewAccessor? progress;
        internal static int Completed { get; private set; }
        internal static bool Failed => problem != null;
        private static readonly Stopwatch clock = new();
        private static long lastBeat;
        private static string PathOf(string file) => Path.Combine(folder,file);
        internal static void Write(string name, object data)
        {
            File.WriteAllText(PathOf(name+".tmp"),JsonSerializer.Serialize(data));
            File.Move(PathOf(name+".tmp"),PathOf(name),true);
        }
        // Route trials have no mapped frame counter. Publish the actual
        // terminal tick atomically before the recorder traverses its history.
        internal static void SealRoute(int tick)
        {
            Completed = tick;
            File.WriteAllBytes(PathOf("progress.tmp"), BitConverter.GetBytes(tick));
            File.Move(PathOf("progress.tmp"), PathOf("progress.bin"));
            Beat(tick, "route-verification");
        }
        // Control scenarios can run several matches or restore a prefix.
        // Count only completed steps, independently of any match cursor.
        private static string? controlPhase;
        private static int completedControls;
        private static long stepped;
        private static ScenarioRecent? controlRecent;
        internal static void ControlStep(Duel game)
        {
            if (controlPhase == null) return;
            ++stepped;
            // Keep the last settled game tick and disclosed events, even when
            // the owning control is interrupted before its recorder closes.
            (controlRecent ??= new ScenarioRecent(PathOf("controls"))).Observe(game);
            if (clock.ElapsedMilliseconds - lastBeat >= 250) ControlBeat();
        }

        private static void ControlBeat()
        {
            Write("heartbeat.json", new { tick = 0, phase = controlPhase, completed = completedControls, stepped });
            lastBeat = clock.ElapsedMilliseconds;
        }

        internal static void Beat(int tick,string phase)
        {
            Write("heartbeat.json",new {tick,phase});
            lastBeat=clock.ElapsedMilliseconds;
        }
        private static void Log(string line)
        {
            history.AppendData(Encoding.UTF8.GetBytes(line+"\n"));
            if(recent.Count>=256) recent.Dequeue();
            recent.Enqueue(line);
        }
        internal static void Order(int tick,int seat,Directive o,bool accepted)
        {
            if(!active || lite) return;
            Audit?.ObserveOrder(tick,seat,o,accepted);
            Coverage.Order(tick,seat,o,accepted);
            orders++;
            Log($"order {tick} {seat} {o.Action} {o.Unit} {o.X} {o.Y} {accepted}");
        }
        internal static bool CaptureEvents;
        internal static readonly List<BattleEvent> Collected=new();
        internal static bool Hold=>active && injector.Hold;
        internal static void Event(int pov,BattleEvent e)
        {
            if(CaptureEvents && pov==-1) Collected.Add(e);
            if(!active || lite) return;
            Coverage.Event(pov,e);
            if(pov==-1 && e.Damage>0) damageEvents++;
            events++;
            if(e.Serial!=++serials[RidgeWatch.Index(pov,serials.Length-1)]) missed++;
            Log($"event {pov} {e.Tick} {e.Serial} {e.Source} {e.Target} {e.X} {e.Y} {e.TX} {e.TY} {e.Damage} {e.Repaired} {e.Lethal}");
        }
        internal static void Before(Duel game)
        {
            if(!active) return;
            waits.Clear();
            if(game.Tick==2 && scenario!="live") game.StageProbe(scenario);
            injector.Before(game);
            if (Hold) game.Recording?.BeforeFixture();
            started=Stopwatch.GetTimestamp();
        }
        // Catch only the gameplay step. Configuration, snapshots, recording and
        // the surrounding monitor stay on the invalid-worker path.
        private sealed class StepFailure : Exception
        {
            internal readonly int Completed;
            internal StepFailure(int tick,Exception cause):base("Gameplay step failed",cause)=>Completed=tick;
        }

        internal static void StepBoundary(int tick)
        {
            if(active) injector.InsideStep(tick);
        }

        internal static void PlayStep(Duel game)
        {
            if(!active) { game.WatchTick(); return; }
            int tick=game.Tick;
            try
            {
                game.WatchTick();
            }
            catch(Exception e) { throw new StepFailure(tick,e); }
        }

        private static int Run(string[] args)
        {
            try
            {
                int status = Execute(args);
                active = false;
                if (problem == null) recording?.Complete();
                else recording?.Failed(new InvalidDataException(problem));
                return status;
            }
            catch(StepFailure failure)
            {
                active = false;
                var error=failure.InnerException!;
                recording?.Failed(error);
                var method=error.TargetSite;
                string site=method?.DeclaringType?.FullName+"."+method?.Name;
                string exceptionType=error.GetType().FullName!;
                int tick=failure.Completed;
                Console.Error.WriteLine(error);
                Write("exception.json",new {tick,exceptionType,site,stack=error.ToString()});
                Write("recent.json",recent);
                Beat(tick,"gameplay");
                Write("result.json",new {status="incident",kind="gameplay-exception",tick,
                    exceptionType,site,detail=exceptionType+" at "+site,winner=-1,
                    stateHash=Convert.ToHexString(history.GetCurrentHash())});
                return 2;
            }
            catch (Exception error)
            {
                active = false;
                recording?.Failed(error);
                throw;
            }
            finally { recording?.Dispose(); }
        }

        internal static void After(Duel game)
        {
            if(!active) return;
            double cost=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            progress!.Write(0,game.Tick);
            Completed = game.Tick;
            costs.Add(cost);
            if(cost>peak) { peak=cost; peakTick=game.Tick; }
            if(game.Tick>WarmupTicks)
            {
                if(cost>postWarmupPeak) { postWarmupPeak=cost; postWarmupPeakTick=game.Tick; }
                if(cost>1000.0/Duel.Rate)
                {
                    overBudget++;
                    if(overBudget==1) firstOverBudgetTick=game.Tick;
                }
            }
            if(clock.ElapsedMilliseconds-lastBeat>=250) Beat(game.Tick,"step");
            if (Hold) game.Recording?.StagedGridHold();
            injector.After(game);
            Coverage.Step(game);
            problem??=game.CheckActors();
            problem??=Audit?.Check(game,game.Tick==1 ? injector.Opening(game) : null);
            if (recording!.AfterStep())
            {
                active = false;
                try { recording.Checkpoint(); }
                finally { active = true; }
            }
        }

        private static byte[] Snapshot(DuelView view)
        {
            if(problem==null) return DuelChecks.Packet(view);
            // Preserve the evidence even if an invalid actor would fail wire decoding.
            using var bytes=new MemoryStream();
            using(var writer=new BinaryWriter(bytes,Encoding.UTF8,true)) DuelWire.WriteView(writer,view);
            return bytes.ToArray();
        }

        internal static string Hash(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));

        // These synchronous spans run outside the individual gameplay timer.
        // The wall-clock result still includes them. Do not subtract them
        // from end-to-end latency or claim they include other threads' work.
        internal sealed class Cost
        {
            public int Calls { get; private set; }
            public long ThreadBytes { get; private set; }
            public double Milliseconds { get; private set; }
            private long start, bytes;

            internal void Begin()
            {
                bytes=GC.GetAllocatedBytesForCurrentThread();
                start=Stopwatch.GetTimestamp();
            }
            internal void End()
            {
                Milliseconds+=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                ThreadBytes+=GC.GetAllocatedBytesForCurrentThread()-bytes;
                Calls++;
            }
        }

        internal sealed class Projection
        {
            public Cost Intermediate { get; }=new();
            public Cost SeatViews { get; }=new();
            public Cost PacketChecks { get; }=new();
            public Cost CheckpointsIncludingSeats { get; }=new();

            internal void Observe(RidgeWatch watch)
            {
                Intermediate.Begin();
                watch.Observe(RidgeWatch.All);
                Intermediate.End();
            }

            internal string[] Oracle(Duel game)
            {
                var seats=new string[game.SeatCount];
                for(int seat=0;seat<seats.Length;seat++)
                {
                    SeatViews.Begin();
                    var view=game.View(seat);
                    SeatViews.End();
                    PacketChecks.Begin();
                    seats[seat]=Hash(Snapshot(view));
                    PacketChecks.End();
                }
                return seats;
            }
        }

        private static void Checkpoint(Duel game,StreamWriter trace,Projection projection)
        {
            projection.CheckpointsIncludingSeats.Begin();
            var state=Digest.Capture(game);
            string digest=Hash(JsonSerializer.SerializeToUtf8Bytes(state));
            var seats=projection.Oracle(game);
            Log($"state {game.Tick} {game.Winner} {digest} {string.Join(" ",seats)}");
            trace.WriteLine(JsonSerializer.Serialize(new {tick=game.Tick,winner=game.Winner,digest,seats,fieldHashes=fields?state:null,
                history=Convert.ToHexString(history.GetCurrentHash()),orders,events,missed,
                deliveries=Audit?.Deliveries(),damageEvents=lite?(int?)null:damageEvents,units=game.LiveActorCount,
                managed=GC.GetTotalMemory(false),allocated=GC.GetTotalAllocatedBytes(),collections=GC.CollectionCount(0),
                workingSet=Environment.WorkingSet,seconds=clock.Elapsed.TotalSeconds}));
            trace.Flush();
            Write("coverage.json",Coverage.Report());
            if(Audit!=null) Write("audit.json",Audit.Report(game.Tick));
            Write("recent.json",recent);
            projection.CheckpointsIncludingSeats.End();
        }

        public static int Main(string[] args)
        {
            try { return Run(args); }
            catch(Exception e) { Console.Error.WriteLine(e); return 3; }
        }
        private static int Execute(string[] args)
        {
            var flags=new Dictionary<string,string>();
            for(int i=0;i<args.Length;i+=2) flags.Add(args[i],args[i+1]);
            string Read(string key,string fallback)=>flags.Remove("--"+key,out var v)?v:fallback;
            int Number(string key,int fallback,int min,int max)
            {
                int value=int.Parse(Read(key,fallback.ToString()));
                return value>=min && value<=max?value:throw new ArgumentException(key);
            }
            folder=Read("out","");
            if(!Directory.Exists(folder)) throw new ArgumentException("Missing output directory");
            if(flags.Remove("--route",out var route))
            {
                int seat=Number("seat",0,0,RidgeCapacity.PairedSeats-1);
                if(flags.Count!=0 || route is not ("blocked" or "detour"))
                    throw new ArgumentException("Expected --route blocked|detour [--seat 0|1]");
                Beat(0,"route");
                var trial=RouteTrial.Run(seat,route=="blocked",tick=>Beat(tick,"route"),ProbeHistory.Reproduce(args, folder));
                Write("route.json",trial.evidence);
                Beat(trial.tick,"complete");
                Write("result.json",new {status=trial.incident?"incident":"passed",kind="route",trial.tick,
                    winner=-1,stateHash=Hash(File.ReadAllBytes(PathOf("route.json"))),trial.detail});
                return trial.incident?2:0;
            }
            if(flags.Remove("--host",out var host))
            {
                int cycles=Number("cycles",3,1,100);
                if(flags.Count!=0) throw new ArgumentException("Unknown host options");
                Beat(0,"host-start");
                Loopback.Run(host,folder,cycles,ProbeHistory.Reproduce(args, folder));
                Beat(cycles*Duel.Rate,"host-complete");
                Write("result.json",new {status="passed",kind="host",tick=cycles*Duel.Rate,winner=-1,stateHash=Hash(File.ReadAllBytes(host)),detail="loopback"});
                return 0;
            }
            if(flags.Remove("--controls",out var controls))
            {
                if (controls != "1" || flags.Count != 0) throw new ArgumentException("Invalid diagnostic controls");
                string reproduce = ProbeHistory.Reproduce(args, folder);
                clock.Restart();
                void Check(Action control, bool record = false)
                {
                    controlPhase = control.Method.Name;
                    ControlBeat();
                    if (record) Scenario.Run(controlPhase, control, reproduce, silent:true);
                    else control();
                    ++completedControls;
                }
                Check(DuelChecks.ProjectionChecks);
                DuelChecks.DigestChecks(control => Check(control));
                Check(DuelChecks.CarrierWindows);
                Check(DuelChecks.WatchParity, record:true);
                Check(DuelChecks.WatchPressure, record:true);
                Check(DuelChecks.EventWindows, record:true);
                Check(DuelChecks.TerminalVolley, record:true);
                ControlBeat();
                controlPhase = null;
                Write("result.json",new {status="passed",kind="controls",tick=0,winner=-1,stateHash="controls",detail="controls"});
                return 0;
            }
            int speed=Number("speed",10,0,10), ticks=Number("ticks",300,1,216000);
            int seed=Number("seed",68231,0,int.MaxValue);
            // A batch ordinal is a sampling sequence, never a user-specified draw.
            // Keep explicit requests strict. Capacity exists only after surveying.
            int? ordinal=flags.ContainsKey("--ordinal") ? Number("ordinal",0,0,int.MaxValue) : null;
            if(ordinal.HasValue && flags.ContainsKey("--starts"))
                throw new ArgumentException("Choose a batch ordinal or an explicit opening.");
            int requested=Number("starts",0,0,int.MaxValue);
            var west=Number("west",1,0,1)==1?Side.FarShore:Side.Custodians;
            bool compact=Number("compact",0,0,1)==1, pace=Number("pace",1,0,1)==1;
            bool lobby=Number("lobby",0,0,1)==1;
            fields=Number("fields",0,0,1)==1;
            lite=Number("lite",0,0,1)==1;
            bool observe=Number("observe",0,0,1)==1;
            if (lite && observe) throw new ArgumentException("Lite excludes intermediate observer projections");
            int interval=Number("interval",300,1,1800);
            scenario=Read("scenario","live");
            if (lobby && scenario!="live") throw new ArgumentException("Lobby generation requires a live case.");
            string fault=Read("fault","none");
            int trigger=Number("trigger",Injection.DefaultTrigger(fault),1,216000);
            injector=new Injection(fault,trigger,Write,() =>
            {
                Write("recent.json",recent);
                // No remaining step. Save the exact prefix before the controlled
                // process exit or infinite wait can bypass exception handlers.
                active = false;
                recording!.Failed(new InvalidOperationException("Controlled " + fault));
            });
            bool audit=Number("audit",lite || scenario!="live"?0:1,0,1)==1;
            if(audit && (lite || scenario!="live")) throw new ArgumentException("Audit requires full live tracing");
            if(!audit && (fault is "credit" or "loop" or "map" || Injection.MeasurementFixture(fault))) throw new ArgumentException("Fault requires audit");
            if(audit) monitor=new MatchAudit();
            if(flags.Count>0 || scenario is not ("live" or "strike" or "draw") ||
                !Injection.MeasurementFixture(fault) && fault is not ("none" or "freeze" or "crash" or "exception" or "diverge" or "blocked" or "hold" or "map" or "credit" or "loop"))
                throw new ArgumentException("Unknown option or fixture");
            Beat(0,"setup");
            var map=RidgeWatch.LiveBoard(seed,compact,lobby);
            int pairedDraws=map.PairedDrawCount;
            if(pairedDraws<=0) throw new InvalidDataException("Survey has no paired openings.");
            if(ordinal.HasValue) requested=ordinal.Value%pairedDraws;
            if(requested>=pairedDraws)
                throw new ArgumentException($"Opening {requested} is outside this survey's {pairedDraws} paired choices.");
            map = ProbeHistory.Opening(map, west);
            var watch = scenario == "live" ? RidgeWatch.LiveControl(west, map, requested) :
                new RidgeWatch(west, DuelChecks.StrikeRules(), map, requested);
            int starts=watch.AssignedOpening;
            if((uint)starts>=pairedDraws || !watch.AppliedOpening(requested))
                throw new InvalidDataException("The occupied opening disagrees with the requested draw.");
            var game=watch.Match;
            if (scenario != "live" && !game.CheckpointTerrain.SameDeposits(map))
                throw new InvalidDataException("Deployment replaced the requested private opening.");
            serials=new int[game.SeatCount+1];
            recording = new ProbeHistory(game, scenario + "/" + fault, args, folder);
            Write("case.json",new {seed,compact,lobby,ordinal,requested,pairedDraws,starts,west=west.ToString(),board=map.Blueprint(),code=map.Code,
                initialState=watch.InitialState,
                seats=game.SeatCount, paired=game.Participants.Paired, draw=RidgeOutcome.Draw,
                rules=game.Config.Encode(),rulesDigest=game.Config.Digest,scenario,fault,trigger,ticks,speed,pace,interval,fields,lite,audit,observe,rate=Duel.Rate,thinkTicks=game.Config.ThinkTicks,
                runtime=Environment.Version.ToString(),freePlacement=true,measurementVersion=1});
            using var trace=new StreamWriter(PathOf("checkpoints.jsonl"));
            // Share the last completed step even when the next one never returns.
            using var shared=MemoryMappedFile.CreateFromFile(PathOf("progress.bin"),FileMode.CreateNew,null,4);
            using var counter=shared.CreateViewAccessor();
            progress=counter;
            active=true;
            watch.ProbeRate(speed==0?1:speed);
            var projection=new Projection();
            clock.Start();
            Beat(0,"step");
            long micros=0;
            int multiplier=Math.Max(1,speed);
            int stride=speed==0?75:Math.Max(1,Duel.Rate*speed/20);
            long allocated=GC.GetTotalAllocatedBytes();
            while(game.Tick<ticks && game.Winner<0 && problem==null)
            {
                int next=Math.Min(ticks,Math.Min(game.Tick+stride,(game.Tick/interval+1)*interval));
                long target=((long)next*1000000+Duel.Rate*multiplier-1)/(Duel.Rate*multiplier);
                if(pace && speed>0)
                {
                    int delay=(int)((target-clock.Elapsed.TotalMicroseconds)/1000);
                    if(delay>0) Thread.Sleep(delay);
                }
                watch.Advance(target-micros);
                micros=target;
                if(game.Tick!=next && game.Winner<0 && !Failed) throw new InvalidOperationException("Clock mismatch");
                if(observe) projection.Observe(watch);
                if(game.Tick%interval==0 || game.Tick==ticks || game.Winner>=0 || problem!=null)
                    Checkpoint(game,trace,projection);
            }
            clock.Stop();
            if(missed!=0 && problem==null)
            {
                problem="event serial gap";
                Signal=new {kind="event-gap",serialMismatches=missed};
            }
            Beat(game.Tick,"complete");
            costs.Sort();
            double Quantile(double p)=>costs[(int)Math.Ceiling(p*costs.Count)-1];
            Write("result.json",new {status=problem==null?"passed":"incident",
                kind=problem!=null?"invariant":game.Winner<0?"window":"terminal",detail=problem??"",signal=Signal,denied=Denied,
                tick=game.Tick,winner=game.Winner,orders,events,missed,stateHash=Convert.ToHexString(history.GetCurrentHash()),
                seconds=clock.Elapsed.TotalSeconds,achieved=game.Tick/(Duel.Rate*clock.Elapsed.TotalSeconds),projection,
                tickMs=new {median=Quantile(.50),p95=Quantile(.95),p99=Quantile(.99),peak,peakTick,
                    warmupTicks=WarmupTicks,postWarmupPeak,postWarmupPeakTick,overBudget,firstOverBudgetTick},
                allocatedBytes=GC.GetTotalAllocatedBytes()-allocated});
            return problem==null?0:2;
        }
    }
}
