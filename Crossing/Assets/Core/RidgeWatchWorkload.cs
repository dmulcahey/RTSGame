#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using static Crossing.MatchStream;

namespace Crossing
{
    // Opening mobile lifetimes only. The first four sets overlap. An
    // authorized observer at the final knowledge cut may never have acted.
    public readonly struct RidgeWatchActivity
    {
        public readonly int Movement, Combat, Economy, Directed, Sensing;
        public readonly int Actors, Minimum, Maximum, Steps;
        public readonly long ActorTicks;

        internal RidgeWatchActivity(int movement,int combat,int economy,int directed,int sensing,
            int actors,int minimum,int maximum,int steps,long actorTicks)
        {
            Movement=movement; Combat=combat; Economy=economy; Directed=directed; Sensing=sensing;
            Actors=actors; Minimum=minimum; Maximum=maximum; Steps=steps; ActorTicks=actorTicks;
        }

        internal bool Same(in RidgeWatchActivity other) =>
            Movement==other.Movement && Combat==other.Combat && Economy==other.Economy &&
            Directed==other.Directed && Sensing==other.Sensing && Actors==other.Actors &&
            Minimum==other.Minimum && Maximum==other.Maximum && Steps==other.Steps && ActorTicks==other.ActorTicks;
    }

    // Private diagnostics. Live counts only on-map bodies. Foundations are
    // separate from completed sites. Queued training and reserved build sites
    // do not create an actor. A refit donor occupies one of the queued slots.
    public class RidgeWatchSeat
    {
        public int Opening { get; internal set; }
        public int OpeningMobile { get; internal set; }
        public int Live { get; internal set; }
        public int Mobile { get; internal set; }
        public int Buildings { get; internal set; }
        public int Foundations { get; internal set; }
        public int Complete => checked(Mobile+Buildings);
        public int Housed { get; internal set; }
        public int Transit { get; internal set; }
        public int Queued { get; internal set; }
        public int Refitting { get; internal set; }
        public int Reserved { get; internal set; }
        public int Sensing { get; internal set; }
        // Replacements are a subset of arrivals using a vacated handle.
        // Returns reattach a known ID. Withdrawals include embarkation,
        // shelter, refit and ownership transfer, distinct from deaths.
        public long Arrivals { get; internal set; }
        public long Replacements { get; internal set; }
        public long Returns { get; internal set; }
        public long Withdrawals { get; internal set; }
        public long Casualties { get; internal set; }
        public int Minimum { get; internal set; }=int.MaxValue;
        public int Maximum { get; internal set; }
        public long LiveTicks { get; internal set; }
        // Post-step live counts and actors doing work during the step
        // have different cuts. A shooter may die in its final volley.
        // Each ID earns at most one actor-tick. Action roles may overlap.
        public int ActiveMinimum { get; internal set; }=int.MaxValue;
        public int ActiveMaximum { get; internal set; }
        public long ActorTicks => checked(MobileTicks+BuildingTicks);
        public long MobileTicks { get; internal set; }
        public long BuildingTicks { get; internal set; }
        public long MovementTicks { get; internal set; }
        public long CombatTicks { get; internal set; }
        public long EconomyTicks { get; internal set; }
        public long ProductionTicks { get; internal set; }

        internal int Working;
        internal void Finish()
        {
            Minimum=Math.Min(Minimum,Live);
            Maximum=Math.Max(Maximum,Live);
            LiveTicks=checked(LiveTicks+Live);
            ActiveMinimum=Math.Min(ActiveMinimum,Working);
            ActiveMaximum=Math.Max(ActiveMaximum,Working);
            Working=0;
        }

        internal RidgeWatchSeat Copy() => (RidgeWatchSeat)MemberwiseClone();

        // Canonical row shared by the player receipt and admission control.
        internal string Counts() => FormattableString.Invariant(
            $"{Opening}:{OpeningMobile}:{Live}:{Mobile}:{Buildings}:{Foundations}:{Complete}:{Housed}:{Transit}:{Queued}:{Refitting}:{Reserved}:{Sensing}:{Arrivals}:{Replacements}:{Returns}:{Withdrawals}:{Casualties}:{Minimum}:{Maximum}:{LiveTicks}:{ActiveMinimum}:{ActiveMaximum}:{ActorTicks}:{MobileTicks}:{BuildingTicks}:{MovementTicks}:{CombatTicks}:{EconomyTicks}:{ProductionTicks}");
    }

    public sealed class RidgeWatchPopulation : RidgeWatchSeat
    {
        public IReadOnlyList<RidgeWatchSeat> Seats { get; }
        internal RidgeWatchPopulation(RidgeWatchSeat[] seats) => Seats=Array.AsReadOnly(seats);

        public string Row()
        {
            var rows=new string[Seats.Count+1];
            rows[0]=Counts();
            for(int i=0;i<Seats.Count;i++) rows[i+1]=Seats[i].Counts();
            return string.Join("|",rows);
        }
    }

    public sealed partial class Duel
    {
        private ActivityWindow? watchActivity;
        private enum Participation : byte { Movement=1, Combat=2, Economy=4, Directed=8, Production=16 }

        // Only the ordered writer records committed work. No per-step roster
        // scan, post-hoc reconstruction from a truncated event ring, or state
        // in saves. A reused handle slot cannot inherit the old actor's work.
        private sealed class ActivityWindow
        {
            private struct Entry
            {
                internal ulong Life;
                internal int Last;
                internal byte Roles;
                // Opening Life and Roles survive a slot replacement. Current
                // tracks the new owner, including buildings and late births.
                internal ulong Current;
                internal int Id, Seat, Worked;
                internal Participation Work;
                internal bool Mobile;
            }
            private readonly ActorColumns owner;
            private Entry[] cohort;
            private readonly Duel world;
            private readonly RidgeWatchSeat[] seats;
            private readonly RidgeWatchSeat total=new();
            private readonly Dictionary<int,Participation> departed=new();
            private int movement,combat,economy,directed,actors,now,minimum=int.MaxValue,maximum,steps;
            private long actorTicks;

            internal ActivityWindow(Duel game)
            {
                world=game;
                owner=game.units.Hot;
                seats=new RidgeWatchSeat[game.SeatCount];
                for(int i=0;i<seats.Length;i++) seats[i]=new RidgeWatchSeat();
                int extent=0;
                foreach(var u in game.units)
                    extent=Math.Max(extent,checked(u.Key.Slot+1));
                cohort=new Entry[extent];
                foreach(var u in game.units) Enter(u,true);
            }

            internal void Enter(Unit u,bool opening=false)
            {
                int slot=u.Key.Slot;
                if(slot>=cohort.Length) Array.Resize(ref cohort,checked(Math.Max(slot+1,2*cohort.Length)));
                ref var e=ref cohort[slot];
                var seat=seats[u.Seat];
                bool mobile=RidgeStats.Mobile(u.Kind);
                if(opening)
                {
                    seat.Opening++;
                    if(mobile) { seat.OpeningMobile++; e.Life=u.Generation; }
                }
                // RidgeAdd attaches before committing the monotone ID.
                // A disembarking actor keeps its earlier ID and earns no birth.
                else if(u.Id==world.nextId[world.Participants.Paired ? u.Seat : 0])
                {
                    seat.Arrivals++;
                    if(e.Id!=0 && e.Id!=u.Id) seat.Replacements++;
                }
                else seat.Returns++;
                e.Current=u.Generation;
                e.Mobile=mobile;
                e.Id=u.Id;
                e.Seat=u.Seat;
                e.Worked=departed.TryGetValue(u.Id,out e.Work) ? steps+1 : 0;
                seat.Live++;
            }

            internal void Leave(Unit u)
            {
                ref var e=ref cohort[u.Key.Slot];
                Check(e.Current==u.Generation,"Stale population removal.");
                if(e.Worked==steps+1) departed[u.Id]=e.Work;
                e.Current=0;
                var seat=seats[e.Seat];
                seat.Live--;
                if(u.Health<=0) seat.Casualties++;
                else seat.Withdrawals++;
            }

            // A command (including an accepted no-op) and sensing alone
            // cannot establish active work. Preserve the older opening
            // cohort control independently, including its directed counter.
            private void Work(ref Entry e,Participation role)
            {
                var seat=seats[e.Seat];
                if(e.Worked!=steps+1)
                {
                    e.Worked=steps+1;
                    e.Work=0;
                    seat.Working++;
                    if(e.Mobile) seat.MobileTicks++;
                    else seat.BuildingTicks++;
                }
                if((e.Work&role)!=0) return;
                e.Work|=role;
                switch(role)
                {
                    case Participation.Movement:seat.MovementTicks++; break;
                    case Participation.Combat:seat.CombatTicks++; break;
                    case Participation.Economy:seat.EconomyTicks++; break;
                    case Participation.Production:seat.ProductionTicks++; break;
                }
            }

            private bool Member(in ActorKey key) => key.Owner==owner && key.Generation!=0 &&
                (uint)key.Slot<(uint)cohort.Length && cohort[key.Slot].Life==key.Generation;

            internal void Mark(in ActorKey key,Participation role)
            {
                if(key.Owner!=owner || key.Generation==0 || (uint)key.Slot>=(uint)cohort.Length) return;
                ref var entry=ref cohort[key.Slot];
                if(entry.Current==key.Generation && role!=Participation.Directed) Work(ref entry,role);
                if(entry.Life!=key.Generation || role==Participation.Production) return;
                if(entry.Last!=steps+1) { entry.Last=steps+1; now++; }
                if((entry.Roles&(byte)role)!=0) return;
                if(entry.Roles==0) actors++;
                entry.Roles|=(byte)role;
                switch(role)
                {
                    case Participation.Movement:movement++; break;
                    case Participation.Combat:combat++; break;
                    case Participation.Economy:economy++; break;
                    case Participation.Directed:directed++; break;
                }
            }

            internal void FinishStep()
            {
                minimum=Math.Min(minimum,now);
                maximum=Math.Max(maximum,now);
                actorTicks=checked(actorTicks+now);
                total.Live=0;
                foreach(var seat in seats)
                {
                    total.Live=checked(total.Live+seat.Live);
                    total.Working=checked(total.Working+seat.Working);
                    seat.Finish();
                }
                total.Finish();
                departed.Clear();
                steps++;
                now=0;
            }

            // Called after the measured interval, never in the simulation
            // loop. Recount live bodies from authoritative rows independently
            // of handle transitions. Neither fog memory nor grants add bodies.
            internal RidgeWatchPopulation Population(Duel game)
            {
                Check(game==world && steps>0 && now==0,"Incomplete or foreign population window.");
                var rows=new RidgeWatchSeat[seats.Length];
                for(int i=0;i<rows.Length;i++) rows[i]=seats[i].Copy();
                var eyes=(game.dependencies.Knowledge ??
                    throw new InvalidDataException("No committed observer cut.")).Origins;
                for(int i=0;i<game.units.Count;i++)
                {
                    var u=game.units[i];
                    var eye=eyes[i];
                    Check(eye.Life==u.Generation && eye.Id==u.Id,"Stale population observer.");
                    if(u.Health<=0) continue;
                    var seat=rows[u.Seat];
                    if(eye.Alive && eye.SensorKey>=0) seat.Sensing++;
                    if(RidgeStats.Mobile(u.Kind)) seat.Mobile++;
                    else if(u.BuildTicks>0) seat.Foundations++;
                    else seat.Buildings++;
                    if(game.layout.FreePlacement && u.Kind==Hull.Worker &&
                        u.State==Crossing.Work.Build && u.Foundation<=0) seat.Reserved++;
                    if(u.Kind==Hull.Mover && u.Detail.Load>0) seat.Transit++;
                    seat.Queued=checked(seat.Queued+u.Training.Count);
                    foreach(var job in u.Training) if(job.Donor!=null) seat.Refitting++;
                }
                foreach(var room in game.quarters)
                    if(room.Host.Health>0)
                        foreach(var guest in room.Guests)
                            if(room.Host.Kind==Hull.Ferry) rows[guest.Crew.Seat].Transit++;
                            else rows[guest.Crew.Seat].Housed++;

                var p=new RidgeWatchPopulation(rows) {
                    Minimum=total.Minimum, Maximum=total.Maximum, LiveTicks=total.LiveTicks,
                    ActiveMinimum=total.ActiveMinimum, ActiveMaximum=total.ActiveMaximum
                };
                checked
                {
                    foreach(var seat in rows)
                    {
                        Check(seat.Live==seat.Complete+seat.Foundations &&
                            seat.Live==seat.Opening+seat.Arrivals+seat.Returns-seat.Withdrawals-seat.Casualties,
                            "Live actor and roster transition counts differ.");
                        p.Opening+=seat.Opening; p.OpeningMobile+=seat.OpeningMobile;
                        p.Live+=seat.Live; p.Mobile+=seat.Mobile; p.Buildings+=seat.Buildings;
                        p.Foundations+=seat.Foundations; p.Housed+=seat.Housed; p.Transit+=seat.Transit;
                        p.Queued+=seat.Queued; p.Refitting+=seat.Refitting; p.Reserved+=seat.Reserved;
                        p.Sensing+=seat.Sensing; p.Arrivals+=seat.Arrivals; p.Replacements+=seat.Replacements;
                        p.Returns+=seat.Returns; p.Withdrawals+=seat.Withdrawals; p.Casualties+=seat.Casualties;
                        p.MobileTicks+=seat.MobileTicks; p.BuildingTicks+=seat.BuildingTicks;
                        p.MovementTicks+=seat.MovementTicks; p.CombatTicks+=seat.CombatTicks;
                        p.EconomyTicks+=seat.EconomyTicks; p.ProductionTicks+=seat.ProductionTicks;
                    }
                }
                Check(p.Live==total.Live,"Population changed after the last committed step.");
                return p;
            }

            internal RidgeWatchActivity Read(Duel game)
            {
                Check(game.units.Hot==owner && steps>0 && now==0,"Incomplete or foreign activity window.");
                // Read the committed observer index once outside the live loop.
                // Do not infer sensing from hull type or request a new report.
                var index=game.dependencies.Knowledge ?? throw new InvalidDataException("No committed observer cut.");
                var eyes=index.Origins;
                int sensing=0;
                for(int i=0;i<game.units.Count;i++)
                {
                    var u=game.units[i];
                    var eye=eyes[i];
                    Check(eye.Life==u.Generation && eye.Id==u.Id,"Stale observer lifetime in workload.");
                    if(eye.Alive && eye.SensorKey>=0 && Member(u.Key)) sensing++;
                }
                return new RidgeWatchActivity(movement,combat,economy,directed,sensing,
                    actors,minimum,maximum,steps,actorTicks);
            }
        }

        internal void StartWatchActivity() => units.Hot.Activity=watchActivity=new ActivityWindow(this);
        public RidgeWatchPopulation WatchPopulation => watchActivity?.Population(this) ??
            throw new InvalidOperationException("No population window.");
        internal RidgeWatchActivity WatchActivity => watchActivity?.Read(this) ??
            throw new InvalidOperationException("No staged activity window.");

        // Diagnostic only. A restored opening starts a new interval, even
        // if its audience already contains damage from the deployment tick.
        internal long WatchDamage { get; private set; }

        // Restoring the survey validates its recorded starts. A generic
        // fixture edit can still move the actual actors away from them.
        // Check the authoritative bodies before advancing the first workload tick.
        internal void CheckWatchOpening(int active,RidgeController controller=RidgeController.Computer,int[]? shares=null)
        {
            Check(controller is RidgeController.Human or RidgeController.Computer,
                "Unknown staged workload controller.");
            Check(Config.Capacity>=RidgeWatchWorkload.RequiredCapacity(active,SeatCount,shares),
                "Opening shares exceed configured capacity.");
            var deployment=Deployment ?? throw new InvalidDataException("Expected a roster deployment.");
            var counts=new int[SeatCount];
            for(int seat=0;seat<SeatCount;seat++)
            {
                var site=deployment.Home(seat).Site;
                var hq=Find(site.Id);
                Check(hq!=null && hq.Health>0 && hq.Kind==Hull.Base && hq.Seat==seat &&
                    site.SameOccupancy(SiteOf(hq)), $"Founding HQ differs from deployment for seat {seat}.");
            }

            // Use the travel pass's blocker test and broad phase. Never
            // publish this read-only scratch as a live phase's work.
            var grid=units.Count>=CandidateGrid.MinRoster && FitsCandidateGrid(units.Count) ? new CandidateGrid() : null;
            grid?.Build(this,RidgePhase.Travel);
            foreach(var u in units)
            {
                if(!RidgeStats.Mobile(u.Kind)) continue;
                Check(IsParticipantSeat(u.Seat) && u.Health>0 && !RidgeStats.Marine(u.Kind) &&
                    RidgeConvoy.Fits(CurrentPassages,u.Kind,u.MapX,u.MapY) &&
                    ConflictRows(u,u.X,u.Y,false,default,grid)==null,
                    $"Obstructed mobile {u.Id} in workload opening.");
                if(u.State==Work.Move)
                    Check(ClearWatchLane(u.Seat,u.Kind,u.MapX,u.MapY,u.TargetX,u.TargetY),
                        $"Unreachable opening lane for actor {u.Id}.");
                counts[u.Seat]++;
            }
            for(int seat=0;seat<SeatCount;seat++)
                Check(InPlay(seat) && Participants[seat].Controller==controller &&
                    counts[seat]==RidgeWatchWorkload.MobileAt(active,SeatCount,seat,shares),
                    $"Invalid controller or opening population for seat {seat}.");
        }

        // Admission runs once, off the timed path. A directed order can count
        // toward participation even when its recipient never leaves the origin.
        // Independently verify each physical stride before accepting that history.
        internal void CheckMovementRows(RecordedMatch source,int active,int stride,int elapsed)
        {
            const int leg=RidgeWatchWorkload.MovementLegTicks;
            int phase=elapsed%(2*leg);
            int row=0;
            foreach(var u in units)
            {
                if(!RidgeStats.Mobile(u.Kind)) continue;
                Check(row<active && u.Kind==Hull.Worker && u.Health==u.Maximum && u.Stalled==0 &&
                    u.Speed==stride*Rate,"Invalid formation worker.");
                var home=source.Input(active+row).Order;
                int dx=source.Input(row).Order.X<home.X ? -stride : stride;
                if(elapsed==0)
                {
                    Check(u.State==Work.Idle && !(u.Orders?.Count>0) && u.X==home.X && u.Y==home.Y,
                        "Movement origin differs from the worker's return point.");
                    int turn=checked(home.X+dx*leg);
                    var hq=Deployment!.Home(u.Seat).Site;
                    var sea=layout.Coast;
                    Check(RidgeConvoy.Fits(CurrentPassages,u.Kind,turn,home.Y) &&
                        !sea.Island(home.X,home.Y) && !sea.Island(turn,home.Y) &&
                        !sea.Disconnected(home.X,home.Y,hq.X,hq.Y) &&
                        ClearWatchLane(u.Seat,u.Kind,home.X,home.Y,turn,home.Y) &&
                        ClearWatchLane(u.Seat,u.Kind,turn,home.Y,home.X,home.Y),
                        "Blocked movement lane.");
                    for(int cut=0;cut<RidgeWatchWorkload.MovementLegs;cut++)
                    {
                        bool back=(cut&1)!=0;
                        var flags=back ? OrderFlags.Direct|OrderFlags.Append : OrderFlags.Direct;
                        int due=Tick+(cut/2)*(2*leg)+(back ? leg/2 : 0);
                        var order=new Directive(Maneuver.March,u.Id,back ? home.X : turn,home.Y,flags:flags);
                        var input=source.Input(cut*active+row);
                        Check(input.Origin==InputOrigin.Player && input.Tick==due && input.Seat==u.Seat &&
                            input.Accepted && input.Data==null && input.Order.Same(order),
                            "Wrong player, order, timing or admission in the movement formation.");
                    }
                }
                else
                {
                    int steps=Math.Min(phase,2*leg-phase);
                    Check(home.Unit==u.Id && u.X==home.X+steps*dx && u.Y==home.Y &&
                        u.State==(phase==0 ? Work.Idle : Work.Move) &&
                        (u.Orders?.Count??0)==(phase>leg/2 && phase<leg ? 1 : 0),
                        "Movement formation stalled, changed order or failed to renew.");
                }
                row++;
            }
            Check(row==active,"Incomplete movement formation.");
        }

        internal bool ClearWatchLane(int seat,Hull kind,int x,int y,int targetX,int targetY) =>
            RidgeConvoy.Clear(CurrentPassages,kind,x,y,targetX,targetY) &&
            RidgeConvoy.Clear(TravelFor(seat),kind,x,y,targetX,targetY) && !RampOccupied(kind,x,y);
    }

    public sealed partial class RidgeWatch
    {
        // This immutable command source stays on the sole live writer. A reader
        // receives only the journal prefix published by the normal Watch batch.
        private MatchTimeline? movementOrders;
        internal static RidgeWatch MovementControl(Duel game,MatchTimeline commands) =>
            new RidgeWatch(game) { movementOrders=commands };

        private void DispatchPlayerOrders()
        {
            var source=movementOrders!;
            var journal=game.Recording ?? throw new InvalidDataException("Missing movement journal.");
            int next=journal.InputCount;
            Check(next==source.Position(game.Tick,true),"Movement cursor slipped.");
            int through=source.Position(game.Tick);
            while(next<through) source.Dispatch(game,ref next,through,default);
            Check(journal.InputCount==through,"Incomplete movement command cut.");
        }

        public long WorkloadDamage => !Playback && advancing==null ? game.WatchDamage :
            throw new InvalidOperationException("Wait for the final live Watch publication.");
        public RidgeWatchPopulation WorkloadPopulation => !Playback && advancing==null ? game.WatchPopulation :
            throw new InvalidOperationException("Wait for the final live Watch publication.");
        public RidgeWatchActivity WorkloadActivity => !Playback && advancing==null ? game.WatchActivity :
            throw new InvalidOperationException("Wait for the final live Watch publication.");

        // Paired Watch drives both seats independently of the lobby's role labels.
        // Prove that from the journal, then replay from the original checkpoint.
        public Duel VerifyOrdinary(RecordedMatch saved,RidgeMap board,Side west,int starts,
            out int decisions,out string fullHash)
        {
            Check(!Playback && advancing==null && game.Participants.Paired && !saved.Staged &&
                saved.StartTick==0 && saved.EndTick==Tick && saved.InputCount==Applied &&
                saved.Seed.HasValue && saved.Seed==board.SourceSeed &&
                saved.FinalFingerprint==RecordedMatch.Hex(MatchRecording.Fingerprint(game)),
                "Wrong live Watch recording or cursor.");
            var cursor=saved.Open(0,0);
            var replay=cursor.Game;
            Check(replay.Participants.Paired && !replay.Solo && replay.CanWatch && replay.West==west &&
                replay.StartDraw==starts && replay.BoardCode==board.Code && replay.BoardVersion==RidgeMap.Version &&
                replay.CheckpointSurvey.SurveyStamp==board.SurveyStamp &&
                replay.Config.Digest==game.Config.Digest &&
                replay.GuardSpeedMmPerSecond==game.GuardSpeedMmPerSecond,
                "Wrong recorded Watch deployment.");
            decisions=0;
            int committed=0, planned=0;
            foreach(var input in saved.Inputs)
            {
                Check(replay.IsParticipantSeat(input.Seat) && input.Tick<Tick &&
                    input.Origin is InputOrigin.Controller or InputOrigin.Decision,
                    "Unexpected live Watch input.");
                if(input.Tick==0)
                {
                    Check(input.Origin==InputOrigin.Controller && input.Accepted &&
                        input.Order.Action==Maneuver.Commit,"Expected a Watch controller commitment.");
                    committed|=1<<input.Seat;
                }
                if(input.Origin!=InputOrigin.Decision) continue;
                decisions++;
                if(input.Tick==1) planned|=1<<input.Seat;
            }
            Check(committed==replay.Participants.All && planned==committed,
                "Missing opening Watch controller decisions.");
            // Same traversal as RecordedMatch.Verify. Keep the result for the
            // independent Full and private packet comparisons, without a seek.
            // Ordinary Watch remains free of profiling. Count the occupied
            // world on its already required verification replay, post-clock.
            cursor.Advance(0,saved.Position(0));
            replay.StartWatchActivity();
            cursor.Advance(Tick,saved.InputCount);
            var full=Observe(All);
            fullHash=RidgeWatchWorkload.ObservationHash(full);
            Check(replay.Winner==Winner && replay.WatchDamage==WorkloadDamage &&
                full.Paired && full.Layout.Code==board.Code && full.Layout.Survey.SurveyStamp==board.SurveyStamp &&
                full.Config.Digest==game.Config.Digest &&
                full.GuardSpeedMmPerSecond==game.GuardSpeedMmPerSecond &&
                fullHash==RidgeWatchWorkload.ObservationHash(replay.WatchReport(All)),
                "Live Watch Full observation differs from the verified replay.");
            return replay;
        }
    }

    public sealed partial class RecordedMatch
    {
        // Compare the same canonical archive across runtimes, independent of
        // DEFLATE block choices. Keep the exact input file hash separately.
        internal string WorkloadHash() => RidgeWatchWorkload.Digest(WriteBody);
    }

    // Privileged local controls only. Player imports still use Decode, which
    // refuses staged data. An accepted source never becomes a playback desk.
    public sealed class RidgeWatchWorkload
    {
        private readonly RecordedMatch source;
        private readonly RidgeMap? openingTerrain;
        private readonly Dictionary<int,(int X,int Y)> opening = new();
        private readonly long openingSerial;
        // The stress control splits the remainder by seat order. A declared
        // uneven workload must match every seat, its sum and its largest share.
        internal static int MobileAt(int active,int participants,int seat,int[]? shares=null) =>
            shares!=null ? shares[seat] : active/participants+(seat<active%participants ? 1 : 0);

        internal static int RequiredCapacity(int active,int participants,int[]? shares)
        {
            if(shares==null) return MobileAt(active,participants,0);
            Check(shares.Length==participants,"Expected one mobile share per seat.");
            long sum=0;
            int maximum=0;
            foreach(int count in shares)
            {
                Check(count>0,"Each deployed seat needs a positive mobile share.");
                sum+=count;
                maximum=Math.Max(maximum,count);
            }
            Check(sum==active,"Mobile shares differ from declared count.");
            return maximum;
        }

        public int Active => opening.Count;
        public int SeatCount { get; }
        public int StartTick => source.StartTick;
        public int EndTick => source.EndTick;
        public int InputCount => source.InputCount;
        public long Damage { get; }
        public RidgeWatchActivity Activity { get; }
        public RidgeWatchPopulation Population { get; }
        public int Decisions { get; }
        public int Controllers => InputCount-Decisions-Players;
        public int Players { get; }
        // The fixed diagnostic covers two complete outbound/return journeys.
        // Each return is queued halfway through the preceding outbound leg.
        public const int MovementLegTicks=2*Duel.Rate/3;
        public const int MovementLegs=4;
        public string? MovementProof { get; }
        internal static int MovementStrideMm(Duel game)
        {
            int speed=game.Config.Speed(Hull.Worker,game.Participants[0].Faction);
            Check(speed>0 && speed%Duel.Rate==0,"Movement needs an integral worker stride.");
            for(int seat=1;seat<game.SeatCount;seat++)
                Check(speed==game.Config.Speed(Hull.Worker,game.Participants[seat].Faction),
                    "Movement needs equal worker speeds.");
            return speed/Duel.Rate;
        }
        public int Seed { get; }
        public int Survey { get; }
        public int Winner { get; }
        public string Board { get; }
        public string SurveyStamp { get; }
        public string Rules { get; }
        public bool Staged => source.StagedAtStart;
        public bool Paired { get; }
        public string Controller { get; }
        public string SourceSha256 { get; }
        public string CanonicalHash { get; }
        public string OpeningFingerprint => RecordedMatch.Hex(source.Marks[0].Hash);
        public string FinalFingerprint => source.FinalFingerprint;

        public static RidgeWatchWorkload Read(string path,int active,int participants,int ticks,bool movement=false,int[]? shares=null)
        {
            var bytes=ReadBytes(path);
            return new RidgeWatchWorkload(bytes,active,participants,ticks,out _,movement,shares:shares);
        }

        private static byte[] ReadBytes(string path)
        {
            using var reader=new BinaryReader(File.OpenRead(path));
            long size=reader.BaseStream.Length;
            Check(size>0 && size<=RecordedMatch.FileLimit,"Invalid workload file length.");
            var bytes=reader.ReadBytes((int)size);
            Check(bytes.Length==size && reader.BaseStream.ReadByte()==-1,"Workload length changed while reading.");
            return bytes;
        }

        public static RidgeWatchWorkload Read(byte[] source,int active,int participants,int ticks,int[]? shares=null) =>
            new RidgeWatchWorkload(source,active,participants,ticks,out _,shares:shares);

        internal static RidgeWatchWorkload Movement(byte[] bytes,int active,int participants,int ticks,
            out Duel end,Action<Duel,int>? observe=null) =>
            new RidgeWatchWorkload(bytes,active,participants,ticks,out end,true,observe);

        // The reference writer can consume the fully verified cursor directly.
        internal RidgeWatchWorkload(byte[] bytes,int active,int participants,int ticks,out Duel end,
            bool movement=false,Action<Duel,int>? observe=null,int[]? shares=null)
            : this(null,null,bytes,active,participants,ticks,out end,movement,observe,shares) { }

#if CROSSING_CHECKS
        // The saved-situation reader already verified this exact archive. Bind
        // the bytes again and let each cursor validate the same private ground.
        internal static RidgeWatchWorkload ReadVerifiedFixture(RecordedMatch verified,byte[] bytes,
            RidgeMap terrain,int active,int participants,int ticks)
        {
            Check(verified.Encode().AsSpan().SequenceEqual(bytes),"Workload archive differs from its verified fixture.");
            return new RidgeWatchWorkload(verified,terrain.DepositGround(),bytes,active,participants,ticks,out _);
        }
#endif

        private RidgeWatchWorkload(RecordedMatch? verified,RidgeMap? openingTerrain,byte[] bytes,
            int active,int participants,int ticks,out Duel end,bool movement=false,Action<Duel,int>? observe=null,
            int[]? shares=null)
        {
            Check(active>0 && (participants==RidgeCapacity.PairedSeats || participants==RidgeCapacity.Participants)
                && ticks>0,"Missing or invalid workload counts.");
            source=verified??RecordedMatch.Read(bytes);
            this.openingTerrain=openingTerrain;
            Check(Staged && StartTick==1 && source.Marks[0].Applied==0 &&
                EndTick-StartTick==ticks,"Expected a complete staged Watch cut from tick one.");
            Seed=source.Seed ?? throw new InvalidDataException("Missing workload seed.");
            // The default fork already includes that tick's orders. Verification
            // and live execution both start before the first order or decision.
            var cursor=source.Timeline.Open(source.Timeline.At(StartTick,0),openingTerrain);
            var game=cursor.Game;
            SeatCount=game.SeatCount;
            Paired=game.Participants.Paired;
            Check(SeatCount==participants && !Paired && game.CanWatch && game.AllActiveSeatsReady &&
                game.Map==Arena.Ridge && !game.Solo && game.Winner==RidgeOutcome.Playing &&
                game.Config.Capacity==RequiredCapacity(active,participants,shares),
                "Wrong deployment, capacity or Watch audience.");
            if(movement && shares!=null)
                for(int i=0;i<SeatCount;i++)
                    Check(shares[i]==MobileAt(active,participants,i),"Movement requires the balanced worker control.");
            game.CheckWatchOpening(active,movement ? RidgeController.Human : RidgeController.Computer,shares);
            Board=game.BoardCode;
            SurveyStamp=game.CheckpointSurvey.SurveyStamp.ToString("X16",CultureInfo.InvariantCulture);
            Rules=game.Config.Digest;
            Controller=game.Participants[0].Controller.ToString();
            var initial=game.WatchReport(RidgeWatch.All);
            Survey=RidgeMap.Version;
            openingSerial=initial.EventSerial;
            foreach(var unit in initial.Contacts)
            {
                if(!RidgeStats.Mobile(unit.Kind)) continue;
                Check((uint)unit.Seat<SeatCount && unit.Health>0 && opening.TryAdd(unit.Id,(unit.X,unit.Y)),
                    "Invalid mobile in workload opening.");
            }
            Check(opening.Count==active,"Incomplete Full opening roster.");
            if(movement)
            {
                Check(active>=SeatCount && ticks==MovementLegs*MovementLegTicks &&
                    InputCount==(long)active*MovementLegs && source.SnapshotEvery==2*MovementLegTicks &&
                    source.FingerprintEvery==MovementLegTicks,"Incomplete movement workload.");
                int stride=MovementStrideMm(game);
                Players=InputCount;
                for(int seat=0;seat<SeatCount;seat++)
                {
                    var p=game.Participants[seat];
                    Check(p.Control==0 && p.Sight==0 && p.Neutral==0,
                        "Movement requires independent control without grants.");
                }
                game.StartWatchActivity();
                for(int elapsed=0;elapsed<=ticks;elapsed++)
                {
                    int at=StartTick+elapsed;
                    if(elapsed!=0) cursor.Advance(at,source.Position(at,beforeOrders:true));
                    game.CheckMovementRows(source,active,stride,elapsed);
                    observe?.Invoke(game,elapsed);
                }
                long distance=checked((long)active*ticks*stride);
                MovementProof=FormattableString.Invariant($"{Players},{MovementLegTicks},{stride},{Players},{Players},{distance}");
            }
            else
            {
                var decided=new bool[SeatCount];
                foreach(var input in source.Inputs)
                {
                    Check((uint)input.Seat<SeatCount && input.Tick<EndTick &&
                        (input.Origin is InputOrigin.Decision or InputOrigin.Controller),
                        "Expected only AI inputs before the final tick.");
                    if(input.Origin!=InputOrigin.Decision) continue;
                    Decisions++;
                    if(input.Tick==StartTick) decided[input.Seat]=true;
                }
                for(int seat=0;seat<SeatCount;seat++)
                    Check(decided[seat],$"Missing opening AI decision for seat {seat}.");
                game.StartWatchActivity();
                cursor.Advance(EndTick,InputCount);
            }
            end=cursor.Game;
            Activity=end.WatchActivity;
            Population=end.WatchPopulation;
            Check(Population.OpeningMobile==active,"Opening mobile census differs from staged control.");
            Check(Activity.Steps==ticks,"Incomplete staged activity interval.");
            Winner=end.Winner;
            var last=end.WatchReport(RidgeWatch.All);
            Damage=end.WatchDamage;
            if(movement)
                Check(Winner==RidgeOutcome.Playing && Moved(last)==0 && EventDelta(last)==0 && Damage==0 &&
                    Activity.Movement==active && Activity.Directed==active && Activity.Sensing==active &&
                    Activity.Minimum==active && Activity.Maximum==active && Activity.Actors==active &&
                    Activity.ActorTicks==(long)active*ticks && Activity.Combat==0 && Activity.Economy==0,
                    "Movement requires every worker on every step without combat or economic actions.");
            else
                Check(Moved(last)>0 && EventDelta(last)>0 && Damage>0,
                    "The workload must include movement and positive combat damage.");
            SourceSha256=RecordedMatch.Hex(MatchRecording.Fingerprint(bytes)).ToLowerInvariant();
            CanonicalHash=source.WorkloadHash();
        }

        public RidgeWatch Open(out MatchRecording journal)
        {
            var game=source.Timeline.Open(source.Timeline.At(StartTick,0),openingTerrain).VerifiedGame;
            game.StartWatchActivity();
            var watch=Players>0 ? RidgeWatch.MovementControl(game,source.Timeline) : new RidgeWatch(game);
            watch.LiveStop=EndTick;
            journal=game.Record(source.SnapshotEvery,source.FingerprintEvery,watch:true);
            return watch;
        }

        public RecordedMatch Validate(RidgeWatch live,MatchRecording journal,out RidgeWatchActivity activity)
        {
            // The final state can agree even if a fresh controller now skips a
            // refused command. Keep the recorded and live cursors distinct.
            InvalidDataException Mismatch(string detail) => new InvalidDataException(
                FormattableString.Invariant($"Staged {(Players==0 ? "fresh AI" : "human orders")} mismatch. Actual tick={live.Tick} inputs={live.Applied} winner={live.Winner} seats={live.SeatCount} playback={live.Playback}. Expected tick={EndTick} inputs={InputCount} winner={Winner} seats={SeatCount} playback=False. {detail}"));
            if(live.Playback || live.SeatCount!=SeatCount || live.Tick!=EndTick ||
                live.Applied!=InputCount || live.Winner!=Winner) throw Mismatch("Publication or input position.");
            var result=live.CaptureAfterBatch(journal);
            activity=live.WorkloadActivity;
            if(Population.Row()!=live.WorkloadPopulation.Row()) throw Mismatch("Live population or participation differs.");
            if(!Activity.Same(activity)) throw Mismatch($"Actor activity differs. Actor steps {activity.ActorTicks}, expected {Activity.ActorTicks}.");
            if(live.WorkloadDamage!=Damage) throw Mismatch($"Damage {live.WorkloadDamage}, expected {Damage}.");
            if(result.FinalFingerprint!=FinalFingerprint)
                throw Mismatch($"Final state {result.FinalFingerprint}, expected {FinalFingerprint}.");
            string canonical=result.WorkloadHash();
            if(canonical!=CanonicalHash)
                throw Mismatch($"Inputs or checkpoints {canonical}, expected {CanonicalHash}.");
            return result;
        }

        // Replay the reference once at admission. A completed file must decode
        // to that same canonical body, including every order and checkpoint.
        // Read from disk before issuing its receipt, outside the live clock.
        public byte[] ReadCompletedCycle(string path)
        {
            var bytes=ReadBytes(path);
            CheckSaved(bytes,CanonicalHash);
            return bytes;
        }

        private static RecordedMatch CheckSaved(byte[] data,string expected)
        {
            var saved=RecordedMatch.Read(data);
            Check(saved.StagedAtStart && expected==saved.WorkloadHash(),
                "Saved workload differs from the captured staged journal.");
            return saved;
        }

        // A failed worker may recover only its opening checkpoint or an
        // earlier complete prefix. Verify the bytes without returning a
        // playable archive or treating a prefix as a completed workload.
        public static void VerifySaved(RecordedMatch expected,byte[] data)
        {
            Check(expected.StagedAtStart,"Expected a staged workload.");
            CheckSaved(data,expected.WorkloadHash()).Verify();
        }

        private void RequireFull(DuelView full)
        {
            Check(full.IsAllSeatsObserver && full.Tick==EndTick && full.SeatCount==SeatCount &&
                full.Winner==Winner && full.Paired==Paired && full.Layout.Code==Board &&
                full.Layout.Survey.SurveyStamp.ToString("X16",CultureInfo.InvariantCulture)==SurveyStamp &&
                RidgeMap.Version==Survey && full.Config.Digest==Rules &&
                full.GuardSpeedMmPerSecond==source.GuardSpeedMmPerSecond,
                "Expected the final Full observation for this workload.");
        }

        public int Mobile(DuelView full)
        {
            RequireFull(full);
            int count=0;
            foreach(var actor in full.Contacts)
                if(RidgeStats.Mobile(actor.Kind) && actor.Health>0) count++;
            return count;
        }

        public int Moved(DuelView full)
        {
            RequireFull(full);
            int count=0;
            foreach(var actor in full.Contacts)
                if(RidgeStats.Mobile(actor.Kind) && actor.Health>0 && opening.TryGetValue(actor.Id,out var old) &&
                    (actor.X!=old.X || actor.Y!=old.Y)) count++;
            return count;
        }

        public long EventDelta(DuelView full)
        {
            RequireFull(full);
            return full.EventSerial-openingSerial;
        }

        internal static string Digest(Action<BinaryWriter> write)
        {
            using var hash=SHA256.Create();
            using(var sink=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write))
            using(var writer=new BinaryWriter(new BufferedStream(sink)))
                write(writer);
            return RecordedMatch.Hex(hash.Hash!);
        }

        // A local observation control, separate from the authoritative archive
        // and each private wire packet. Full is never sent through DuelWire.
        public string FullDigest(DuelView full)
        {
            RequireFull(full);
            return ObservationHash(full);
        }

        internal static string ObservationHash(DuelView full)
        {
            Check(full.IsAllSeatsObserver,"Expected a Full Watch observation.");
            // Bind even a quiet observation to its launch speed and mount geometry.
            Check(Duel.GuardProjectileSpeed.Accepts(full.GuardSpeedMmPerSecond),
                "Invalid projectile speed in Full observation.");
            return Digest(w=>{
                w.Write((byte)Duel.SimulationVersion);
                w.Write(RidgeMap.Version);
                w.Write(RidgeMountGeometry.AimRevision);
                w.Write(RidgeMountGeometry.Identity());
                w.Write(full.GuardSpeedMmPerSecond);
                w.Write(full.Tick); w.Write(full.Winner); w.Write(full.ActiveMask);
                w.Write(full.Layout.Code); w.Write(full.Layout.Survey.SurveyStamp);
                w.Write(full.Config.Digest); w.Write(full.SeatCount);
                foreach(var p in full.Participants)
                {
                    w.Write(p.Team); w.Write((int)p.Faction); w.Write((int)p.Controller);
                }
                w.Write(full.Contacts.Length);
                foreach(var a in full.Contacts)
                {
                    w.Write(a.Id); w.Write(a.Seat); w.Write((int)a.Kind); w.Write((int)a.Detail.Mode);
                    w.Write(a.Detail.Target); w.Write(a.Detail.Left); w.Write(a.Detail.Total);
                    w.Write(a.Detail.Deployed); w.Write(a.Detail.Fitted); w.Write(a.Detail.Offline);
                    if(a.Kind==Hull.Patrol)
                        w.Write((byte)a.Detail.DamagedBraces);
                    w.Write(a.X); w.Write(a.Y); w.Write(a.Heading); w.Write(a.FaceX); w.Write(a.FaceY);
                    w.Write(a.Health); w.Write(a.Maximum); w.Write(a.TargetX); w.Write(a.TargetY);
                    w.Write(a.FiringAt); w.Write(a.AttackId); w.Write((int)a.State); w.Write((int)a.Duty);
                    // The Watch digest keeps its original 32-bit field width.
                    w.Write(a.BuildTicks); w.Write((int)a.FieldStage); w.Write(a.QueueTicks); w.Write(a.Queued);
                    w.Write(a.WorkTicks); w.Write(a.Cargo); w.Write(a.CargoKind); w.Write(a.RepairId);
                }
                w.Write(full.EventSerial); w.Write(full.EffectsThrough); w.Write(full.Events.Length);
                foreach(var e in full.Events)
                {
                    w.Write(e.Serial); w.Write(e.Tick); w.Write(e.Source); w.Write(e.Target);
                    w.Write(e.X); w.Write(e.Y); w.Write(e.TX); w.Write(e.TY);
                    w.Write(e.Damage); w.Write(e.Repaired); w.Write(e.Lethal);
                    w.Write((byte)e.Outcome); w.Write((byte)e.Brace);
                    w.Write((byte)e.Phase); w.Write(e.LaunchSerial);
                    w.Write(e.Z); w.Write(e.TZ);
                    if(e.Phase==RidgeEventPhase.Launch)
                    {
                        w.Write(e.BoreX); w.Write(e.BoreY); w.Write(e.BoreZ);
                    }
                }
            });
        }
    }
}
#endif
