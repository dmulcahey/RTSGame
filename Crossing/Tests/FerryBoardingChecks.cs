#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private const int BoardingSeat=0, BoardingRider=19, BoardingShip=23, BoardingParked=9, BoardingBlocker=7;
        private static readonly (int X,int Y) BoardingRamp=(-1343295,-1245342);
        private static readonly (int X,int Y) BoardingBerth=(-1344823,-1257550);
        private static readonly (int X,int Y) BoardingFirstTurn=(-1342250,-1185750);
        private static readonly (int X,int Y) BoardingRetainedTurn=(-1334900,-1172700);

        private static Duel OpenPaidBoardingCut(int tick)
        {
            string id=$"ferry-boarding-{tick}";
            var folder=new DirectoryInfo(Path.GetFullPath(Path.Combine("Tests","Fixtures","Scenarios",id)));
            ScenarioCase.RequireUnlinked(folder);
            var leaves=folder.GetFileSystemInfos();
            if(leaves.Any(f=>(f.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0) ||
                !leaves.Select(f=>f.Name).OrderBy(name=>name,StringComparer.Ordinal)
                    .SequenceEqual(new[]{"original.rcm","source.json"}))
                throw new InvalidDataException("Incomplete or unlisted paid boarding boundary source.");
            var bytes=ScenarioFiles.Read(Path.Combine(folder.FullName,"original.rcm"),1<<20);
            string authority=ScenarioFiles.Json(new
            {
                format=1,origin="simulator-generated",recipe=id,seed=615,draw=120,tick,
                archiveSha256=ScenarioFiles.Hash(bytes).ToLowerInvariant()
            });
            if(ScenarioFiles.Text(ScenarioFiles.Read(Path.Combine(folder.FullName,"source.json"),1<<20))!=authority)
                throw new InvalidDataException("Changed boarding boundary source or provenance.");
            var cut=RecordedMatch.Read(bytes);
            Require(!cut.Staged && cut.Seed==615 && cut.StartTick==tick && cut.EndTick==tick && cut.InputCount==0,
                "Expected the exact played boarding cursor without a pending input");
            var cursor=cut.Open(tick,0);
            var game=cursor.VerifiedGame;
            var own=game.View(BoardingSeat);
            Require(cursor.RestoredTick==tick && cursor.Applied==0 && game.Tick==tick && game.StartDraw==120 &&
                game.CheckpointTerrain.SurveyStamp==0xC98D6399857A3B06UL && game.Config.Digest=="1A87CBB6" &&
                game.AllActiveSeatsReady && game.Config.Fog && own.Stock==10 &&
                own.Residents.All(r=>r.Id!=BoardingRider) &&
                RidgeFleet.TryRamp(own.Layout,BoardingBerth.X,BoardingBerth.Y,out var shore) && shore.Landing==BoardingRamp,
                "Wrong paid boarding authority, survey, ramp or stock");
            RequirePaidBoardingClaim(game);
            return game;
        }

        private static Contact RequirePaidBoardingClaim(Duel game)
        {
            var rider=Actor(game,BoardingSeat,BoardingRider);
            var ship=Actor(game,BoardingSeat,BoardingShip);
            var path=game.OrderedNorth(BoardingRider);
            Require(rider.Kind==Hull.Patrol && rider.State==Work.Board && rider.BoardingId==BoardingShip &&
                (rider.TargetX,rider.TargetY)==BoardingRamp && path.Length>0 && path[^1]==BoardingRamp &&
                ship.Kind==Hull.Ferry && At(ship,BoardingBerth) &&
                game.View(1-BoardingSeat).Residents.All(r=>r.Id!=BoardingRider),
                $"Original paid boarding claim, endpoint or privacy changed at tick {game.Tick}");
            return rider;
        }

        private static void CompletePaidBoarding(Duel game,Contact rider,(int X,int Y) parked)
        {
            int travel=OrderedTravelTicks(game,BoardingSeat,BoardingRider,BoardingRamp);
            var view=game.View(BoardingSeat);
            int walk=(int)(((long)RidgeGangway.Length(view.Own,0,game.Scale)*Duel.Rate+rider.Speed-1)/rider.Speed);
            int budget=checked(travel+Math.Max(travel/3,4*Duel.Rate)+RidgeGangway.OpenTicks+walk);
            int start=game.Tick,next=start;
            Until(game,budget,()=>
            {
                var poll=new Duel.ScenarioPoll(game,BoardingSeat);
                var crew=poll.Actor(BoardingRider);
                // Check the private room every tick once the rider leaves
                // the field. While it walks, the owner-local actor is enough.
                if(crew==null) return poll.View.Residents.Any(r=>
                    r.Id==BoardingRider && r.Host==BoardingShip && r.Ramp==0);
                if(game.Tick>=next)
                {
                    var route=game.OrderedNorth(BoardingRider);
                    var head=route.FirstOrDefault();
                    var blockers=route.Length==0 ? Array.Empty<int>() : poll.View.Units
                        .Where(a=>a.Id!=crew.Id && a.Health>0 && a.Speed>0 && !RidgeStats.Marine(a.Kind) &&
                            RidgeFleet.Obstructs(a.X,a.Y,crew.X,crew.Y,head.X,head.Y,game.Scale.Gap(a.Kind,crew.Kind)))
                        .Select(a=>a.Id).ToArray();
                    Console.WriteLine($"FerryBoarding voyage tick={game.Tick} rider=({crew.X},{crew.Y}) " +
                        $"state={crew.State}/{crew.Standby} held={crew.RouteHeld} next={head} turns={route.Length} " +
                        $"blockingContacts={string.Join(",",blockers)} travel={travel} budget={budget}");
                    next=game.Tick+(game.Tick==start ? 2*Duel.Rate : MatchRecording.DefaultSnapshotEvery);
                }
                return false;
            },"Unchanged boarding claim did not reach and stow on the original paid ferry");
            var owner=ShelterPacket(game,BoardingSeat);
            var rival=ShelterPacket(game,1-BoardingSeat);
            Require(owner.Residents.Count(r=>r.Id==BoardingRider && r.Host==BoardingShip &&
                    r.Ramp==0 && r.Crew.Equals(rider.Crew))==1 &&
                owner.Units.All(c=>c.Id!=BoardingRider) && rival.Residents.All(r=>r.Id!=BoardingRider) &&
                At(Actor(game,BoardingSeat,BoardingParked),parked) && At(Actor(game,BoardingSeat,BoardingShip),BoardingBerth),
                "Automatic boarding overlapped parked traffic, lost custody, or disclosed its passenger");
        }

        internal static void FerryBoardingEarly()
        {
            const int start=9606,retry=9642;
            var game=OpenPaidBoardingCut(start);
            var original=RequirePaidBoardingClaim(game);
            var parked=Actor(game,BoardingSeat,BoardingParked);
            var occupied=(X:parked.X,Y:parked.Y);
            var initial=game.OrderedNorth(BoardingRider);
            Require(initial.Length==16 && initial[0]==BoardingFirstTurn && initial.Contains(BoardingRetainedTurn) &&
                parked.Kind==Hull.Worker && parked.State==Work.Idle,"Wrong occupied bend at the original claim");

            var checkpoint=game.CaptureCheckpoint();
            var knowledge=game.CaptureKnowledge();
            var ground=game.CheckpointTerrain.DepositGround();
            Duel Twin()
            {
                var fork=checkpoint.Restore();
                fork.RestoreKnowledge(knowledge);
                return fork;
            }

            var blocked=Twin();
            using(var record=Scenario.Record(blocked,openingTerrain:ground))
            using(Scenario.TimedGameplay(blocked,"occupied-destination"))
            {
                Require(!blocked.Apply(1-BoardingSeat,new Directive(Maneuver.Shelter,BoardingRider,BoardingShip)),
                    "Rival acquired the original boarding claim");
                RequirePaidBoardingClaim(blocked);
                Scenario.Order(blocked,BoardingSeat,new Directive(Maneuver.March,BoardingRider,occupied.X,occupied.Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
                Advance(blocked,2*Duel.Rate);
                var path=blocked.OrderedNorth(BoardingRider);
                Require(At(Actor(blocked,BoardingSeat,BoardingRider),(original.X,original.Y)) &&
                    At(Actor(blocked,BoardingSeat,BoardingParked),occupied) && path.Length>0 && path[^1]==occupied,
                    "Exact order crossed or displaced the genuinely occupied destination");
                Console.WriteLine("PASS FerryBoarding occupied-destination");
            }

            var cautious=Twin();
            using(var record=Scenario.Record(cautious,openingTerrain:ground))
            using(Scenario.TimedGameplay(cautious,"cautious-destination"))
            {
                Scenario.Order(cautious,BoardingSeat,new Directive(Maneuver.March,BoardingRider,BoardingRamp.X,BoardingRamp.Y,
                    flags:OrderFlags.Cautious|OrderFlags.Exact));
                Advance(cautious,2*Duel.Rate);
                var held=Actor(cautious,BoardingSeat,BoardingRider);
                var path=cautious.OrderedNorth(BoardingRider);
                Require(At(held,(original.X,original.Y)) && held.Standby==Standby.Unsafe &&
                    path.Length>0 && path[^1]==BoardingRamp && At(Actor(cautious,BoardingSeat,BoardingParked),occupied),
                    "Explicit Cautious lost its independently unsafe route control");
                Console.WriteLine("PASS FerryBoarding cautious-destination");
            }

            var direct=Twin();
            bool directRejoined;
            string directReport;
            using(var record=Scenario.Record(direct,openingTerrain:ground))
            using(Scenario.TimedGameplay(direct,"direct-rejoin"))
            {
                Scenario.Order(direct,BoardingSeat,new Directive(Maneuver.March,BoardingRider,BoardingRamp.X,BoardingRamp.Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
                Advance(direct,2*Duel.Rate);
                var approach=direct.OrderedNorth(BoardingRider);
                var marched=Actor(direct,BoardingSeat,BoardingRider);
                var stationary=Actor(direct,BoardingSeat,BoardingParked);
                bool occupiedTurn=!BoardingSwept(direct.View(BoardingSeat),direct.Scale,marched,
                    (marched.X,marched.Y),BoardingFirstTurn);
                directRejoined=approach.Length>0 && (approach[0]!=BoardingFirstTurn || occupiedTurn) &&
                    approach[^1]==BoardingRamp && BoardingGapClear(direct,marched) &&
                    !At(marched,(original.X,original.Y)) && At(stationary,occupied);
                directReport=$"tick={direct.Tick} rider=({marched.X},{marched.Y}) status={marched.Standby} " +
                    $"head={approach.FirstOrDefault()} end={approach.LastOrDefault()} parked=({stationary.X},{stationary.Y}) " +
                    $"occupiedTurn={occupiedTurn} gap={BoardingGapClear(direct,marched)}";
                if(directRejoined) Console.WriteLine("PASS FerryBoarding direct-rejoin");
                else Console.WriteLine($"FerryBoarding direct comparison {directReport}");
            }

            using var boarding=Scenario.Record(game,openingTerrain:ground);
            using(Scenario.TimedGameplay(game,"original-boarding"))
            {
                Advance(game,retry-1-start);
                Require(game.Tick==retry-1 && game.OrderedNorth(BoardingRider).First()==BoardingFirstTurn &&
                    At(Actor(game,BoardingSeat,BoardingParked),occupied),"Missing the observed blocked pre-retry turn");
                game.Step();
                var rider=RequirePaidBoardingClaim(game);
                var path=game.OrderedNorth(BoardingRider);
                bool terrain=RidgeConvoy.Clear(game.View(BoardingSeat).Layout,rider.Kind,rider.X,rider.Y,path[0].X,path[0].Y);
                bool suffix=path.Contains(BoardingRetainedTurn);
                bool closed=BoardingPocketClosed(game,rider);
                Require(game.Tick==retry && (path[0]!=BoardingFirstTurn || closed) && suffix && terrain &&
                    BoardingGapClear(game,rider),
                    $"Original retry: tick={game.Tick} next={path[0]} turns={path.Length} suffix={suffix} " +
                    $"terrain={terrain} pocket={closed}");
                Console.WriteLine($"FerryBoarding retry tick={game.Tick} next={path[0]} turns={path.Length} host={rider.BoardingId}");
                if(closed) rider=OpenBoardingPocket(game,rider);
                CompletePaidBoarding(game,rider,occupied);
                VerifyNoRiderOrder(boarding,closed);
                Console.WriteLine("PASS FerryBoarding original-boarding");
            }
            Require(directRejoined,$"Ordinary exact March failed to rejoin around parked traffic: {directReport}");
        }

        internal static void FerryBoardingLate()
        {
            const int start=15006;
            var game=OpenPaidBoardingCut(start);
            var original=RequirePaidBoardingClaim(game);
            var parked=Actor(game,BoardingSeat,BoardingParked);
            var occupied=(X:parked.X,Y:parked.Y);
            var head=game.OrderedNorth(BoardingRider);
            Require(At(original,(-1343724,-1185932)) && original.Standby==Standby.Stalled &&
                head.Length==58 && head[0]==(-1340250,-1187500) &&
                Actor(game,BoardingSeat,BoardingBlocker) is { Kind:Hull.Worker,State:Work.Idle },
                "Wrong exact late jam or idle road blocker");
            using var boarding=Scenario.Record(game,openingTerrain:game.CheckpointTerrain);
            using(Scenario.TimedGameplay(game,"late-closed"))
            {
                var idle=Actor(game,BoardingSeat,BoardingBlocker);
                for(int elapsed=0;elapsed<=2*Duel.Rate;elapsed++)
                {
                    if(elapsed>0) game.Step();
                    var waiting=RequirePaidBoardingClaim(game);
                    Require(BoardingGapClear(game,waiting),
                        $"Late retry interpenetrated another actor at {game.Tick}: rider=({waiting.X},{waiting.Y})");
                    Require(
                        At(Actor(game,BoardingSeat,BoardingBlocker),(idle.X,idle.Y)) &&
                        At(Actor(game,BoardingSeat,BoardingParked),occupied),
                        $"Late retry displaced idle traffic at {game.Tick}");
                    if(game.Tick is 15038 or 15066)
                        Require(BoardingPocketClosed(game,waiting),$"Late retry lacked its closed pocket at {game.Tick}");
                }
                Require(game.Tick==15066 && boarding.InputCount==0,"Closed retry reissued or skipped work");
                Console.WriteLine("PASS FerryBoarding late-closed");
            }
            using(Scenario.TimedGameplay(game,"late-boarding"))
            {
                var resumed=OpenBoardingPocket(game,RequirePaidBoardingClaim(game));
                CompletePaidBoarding(game,resumed,occupied);
                VerifyNoRiderOrder(boarding,movedBlocker:true);
                Console.WriteLine("PASS FerryBoarding late-boarding");
            }
        }

        private static Contact OpenBoardingPocket(Duel game,Contact rider)
        {
            var own=game.View(BoardingSeat);
            var worker=Actor(game,BoardingSeat,BoardingBlocker);
            var start=(X:worker.X,Y:worker.Y);
            var trapped=(X:rider.X,Y:rider.Y);
            int gap=game.Scale.Gap(rider.Kind,worker.Kind);
            Require(worker.Kind==Hull.Worker && worker.State==Work.Idle && BoardingPocketClosed(game,rider),
                "Expected only the observed idle worker to receive a new order");
            var (a,b,c)=BoardingPocket(game);
            int side=Math.Sign(BoardingCross(a,b,c));
            bool departed=false;
            var prior=rider;
            var priorPocket=(A:a,B:b,C:c);

            (int X,int Y)? goal=null;
            foreach(var (dx,dy) in new[]{(0,-1),(-1,-1),(1,-1),(-1,0),(1,0),(0,1),(-1,1),(1,1)})
            {
                if((long)dx*(start.X-trapped.X)+(long)dy*(start.Y-trapped.Y)<=0) continue;
                var point=(X:start.X+dx*(2*gap+2),Y:start.Y+dy*(2*gap+2));
                if(!BoardingSwept(own,game.Scale,worker,start,point) ||
                    RidgeFleet.Obstructs(point.X,point.Y,trapped.X,trapped.Y,start.X,start.Y,gap)) continue;
                goal=point;
                break;
            }
            Require(goal.HasValue,"No independently clear displacement for the idle worker");
            var release=goal.GetValueOrDefault();
            Scenario.Order(game,BoardingSeat,new Directive(Maneuver.March,BoardingBlocker,release.X,release.Y,
                flags:OrderFlags.Direct|OrderFlags.Exact));
            int travel=OrderedTravelTicks(game,BoardingSeat,BoardingBlocker,release);
            Until(game,travel+Duel.Rate,()=>
            {
                ObserveRelease();
                return At(Actor(game,BoardingSeat,BoardingBlocker),release);
            },
                "The idle worker did not reach its authorized cleared position");
            int width=Math.Max(CrossingGap((a.X,a.Y),(b.X,b.Y)),
                Math.Max(CrossingGap((b.X,b.Y),(c.X,c.Y)),CrossingGap((c.X,c.Y),(a.X,a.Y))));
            int exitTicks=checked((int)(((long)width*Duel.Rate+rider.Speed-1)/rider.Speed)+2*Duel.Rate);
            Until(game,exitTicks,()=>{ ObserveRelease(); return departed; },
                "Rider did not clear the original traffic pocket after the authorized displacement");
            return RequirePaidBoardingClaim(game);

            void ObserveRelease()
            {
                var current=RequirePaidBoardingClaim(game);
                var next=BoardingPocket(game);
                Require(BoardingGapClear(game,current) && Clear(priorPocket.A,next.A) &&
                    Clear(priorPocket.B,next.B) && Clear(priorPocket.C,next.C),
                    $"Rider interpenetrated traffic while leaving at {game.Tick}");
                prior=current;
                priorPocket=next;
                if(At(Actor(game,BoardingSeat,BoardingBlocker),start)) return;
                departed|=Math.Sign(BoardingCross(a,b,current))==-side || Math.Sign(BoardingCross(b,c,current))==-side ||
                    Math.Sign(BoardingCross(c,a,current))==-side;

                bool Clear(Contact from,Contact to) => !RidgeFleet.Obstructs(0,0,prior.X-from.X,prior.Y-from.Y,
                    current.X-to.X,current.Y-to.Y,game.Scale.Gap(current.Kind,to.Kind));
            }
        }

        private static bool BoardingGapClear(Duel game,Contact rider) =>
            BoardingTrafficClear(game.View(BoardingSeat),game.Scale,rider,(rider.X,rider.Y),(rider.X,rider.Y));

        private static bool BoardingSwept(DuelView view,RidgeScaleSnapshot scale,Contact mover,
            (int X,int Y) from,(int X,int Y) to) =>
            RidgeConvoy.Clear(view.Layout,mover.Kind,from.X,from.Y,to.X,to.Y) &&
            BoardingTrafficClear(view,scale,mover,from,to);

        private static bool BoardingTrafficClear(DuelView view,RidgeScaleSnapshot scale,Contact mover,
            (int X,int Y) from,(int X,int Y) to) =>
            view.Units.All(a=>a.Id==mover.Id || a.Health<=0 || a.Speed<=0 || RidgeStats.Marine(a.Kind) ||
                !RidgeFleet.Obstructs(a.X,a.Y,from.X,from.Y,to.X,to.Y,scale.Gap(mover.Kind,a.Kind)));

        private static void VerifyNoRiderOrder(MatchRecording recording,bool movedBlocker)
        {
            Require(recording.InputCount==(movedBlocker ? 1 : 0),"A new command manufactured the paid boarding result");
            if(!movedBlocker) return;
            var order=recording.Input(0);
            Require(order.Origin==InputOrigin.Player && order.Seat==BoardingSeat && order.Accepted &&
                order.Order.Action==Maneuver.March && order.Order.Unit==BoardingBlocker,
                "The sole accepted order must move the idle blocker, not the original rider");
        }

        private static bool BoardingPocketClosed(Duel game,Contact rider)
        {
            var (a,b,c)=BoardingPocket(game);
            // A midpoint-independent certificate: overlapping clearance
            // discs cover the entire triangle boundary, so a continuous
            // path from an interior rider cannot leave without contact.
            int sign=Math.Sign(BoardingCross(a,b,c));
            return sign!=0 && Overlap(a,b) && Overlap(b,c) && Overlap(c,a) &&
                Math.Sign(BoardingCross(a,b,rider))==sign && Math.Sign(BoardingCross(b,c,rider))==sign &&
                Math.Sign(BoardingCross(c,a,rider))==sign;

            bool Overlap(Contact first,Contact second)
            {
                long r=game.Scale.Gap(rider.Kind,first.Kind)+game.Scale.Gap(rider.Kind,second.Kind);
                long dx=(long)first.X-second.X,dy=(long)first.Y-second.Y;
                return dx*dx+dy*dy<r*r;
            }

        }

        private static (Contact A,Contact B,Contact C) BoardingPocket(Duel game) =>
            (Actor(game,BoardingSeat,5),Actor(game,BoardingSeat,BoardingBlocker),Actor(game,BoardingSeat,BoardingParked));

        private static long BoardingCross(Contact origin,Contact end,Contact point) =>
            ((long)end.X-origin.X)*((long)point.Y-origin.Y)-((long)end.Y-origin.Y)*((long)point.X-origin.X);
    }
}
