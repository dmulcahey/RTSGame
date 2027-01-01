#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal sealed record WorksRecoveryInputs(int Seed,int Draw,bool Reversed,int Seat,int Worker,int Sponsor,int Backup,int Heavy);

        private static RidgeConfig WorksRecoveryRules() =>
            Preset((GridField("worksHP"),50),(GridField("worksSeat"),30),
                (GridField("worksRecovery"),65),(GridField("Heavy.damage"),48),(GridField("siege"),200));

        internal static string WorksRecoveryRecipe(bool reverse,int seat) =>
            $"works-recovery-{(reverse ? "reversed" : "normal")}-seat-{seat}";

        internal static (Duel Game,WorksRecoveryInputs Inputs) AuthorWorksRecovery(bool reverse,int seat)
        {
            int seed=reverse ? 731 : 615;
            var map=Scenario.Situation.Proposals(RidgeMap.Generate(seed,reverse));
            var first=reverse ? Side.Custodians : Side.FarShore;
            var second=reverse ? Side.FarShore : Side.Custodians;
            var game=new Duel(Arena.Ridge,first,second,WorksRecoveryRules(),false,map,0);
            Scenario.Record(game,seed:seed);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Support readiness");
            int worker=Own(game,seat,Hull.Worker).Id,sponsor=Own(game,seat,Hull.Base).Id;
            int backup=game.FrontierDepot(seat).Id;
            int heavy=game.SpanFixture(1-seat,Hull.Heavy,0,0);
            return (game,new WorksRecoveryInputs(seed,game.StartDraw,reverse,seat,worker,sponsor,backup,heavy));
        }

        internal static bool AtWorksRecoveryCut(Duel game,WorksRecoveryInputs inputs,bool reverse,int seat)
        {
            string recipe=WorksRecoveryRecipe(reverse,seat);
            Require(inputs.Reversed==reverse && inputs.Seat==seat && inputs.Seed==(reverse ? 731 : 615),
                $"Wrong works recovery recipe inputs for {recipe}");
            Require(game.Tick==0 && !game.Solo && game.StagedSource && game.AllActiveSeatsReady && game.Participants.Paired,
                $"Wrong works recovery lifecycle for {recipe}: tick {game.Tick}, staged {game.StagedSource}, ready {game.AllActiveSeatsReady}");
            Require(game.StartDraw==inputs.Draw && game.SourceSeed==inputs.Seed,
                $"Wrong deployed works recovery opening for {recipe}: seed {game.SourceSeed}, draw {game.StartDraw}/{inputs.Draw}");
            var rules=WorksRecoveryRules();
            if(game.Scale.Profile!=RidgeCapacity.Default) rules=game.Scale.Profile.Settings(rules);
            Require(game.Config.Equals(rules),$"Wrong effective works recovery rules for {recipe}");
            var map=game.CheckpointTerrain;
            Require(map.MatchesDraw(inputs.Seed,reverse,game.Config.CoverCount),
                $"Wrong public works recovery survey for {recipe}: {map.Code}");
            var own=game.View(seat);
            var rival=game.View(1-seat);
            var faction=reverse==(seat==0) ? Side.Custodians : Side.FarShore;
            Require(own.Own==faction && rival.Own!=faction && own.HomeWorks.Phase==SitePhase.Cold,
                $"Wrong works recovery factions or site phase for {recipe}: {own.Own}/{rival.Own}, {own.HomeWorks.Phase}");
            var friendly=new Duel.ScenarioPoll(game,seat);
            Require(friendly.Actor(inputs.Worker) is {Kind:Hull.Worker,HasOwnerFacts:true} worker && worker.Seat==seat,
                $"Missing works recovery worker for {recipe}: {inputs.Worker}");
            Require(friendly.Actor(inputs.Sponsor) is {Kind:Hull.Base,HasOwnerFacts:true} sponsor && sponsor.Seat==seat,
                $"Missing works recovery sponsor for {recipe}: {inputs.Sponsor}");
            Require(friendly.Actor(inputs.Backup) is {Kind:Hull.Depot,HasOwnerFacts:true,BuildTicks:0} depot && depot.Seat==seat,
                $"Missing completed works recovery backup for {recipe}: {inputs.Backup}");
            var heavy=new Duel.ScenarioPoll(game,1-seat).Actor(inputs.Heavy);
            Require(heavy is {Kind:Hull.Heavy,HasOwnerFacts:true,Fire:FirePolicy.Hold} && heavy.Seat==1-seat &&
                heavy.Rounds>0 && (heavy.X,heavy.Y)==(map.SpanX(0),map.SpanY(0)),
                $"Wrong works recovery heavy for {recipe}: {inputs.Heavy}");
            return true;
        }

        internal static void VerifyWorksRecoveryHistory(Duel game,RecordedMatch cut)
        {
            Require(cut.Staged && cut.Seed==game.SourceSeed && cut.StartTick==0 && cut.EndTick==game.Tick &&
                cut.InputCount==4,"Changed works recovery preparation history");
            for(int seat=0;seat<2;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Seat==seat && ready.Tick==0 && ready.Accepted &&
                    ready.Origin==InputOrigin.Player && ready.Order.Same(Ready),"Missing original readiness order");
            }
            for(int i=2;i<4;i++)
            {
                var placement=cut.Input(i);
                Require(placement.Seat==-1 && placement.Tick==0 && placement.Accepted &&
                    placement.Origin==InputOrigin.Fixture,"Missing original depot or heavy placement");
            }
        }

        // Preserve each original before/after branch and its independent
        // mutable state. Reuse only the validated ground within a survey.
        internal static void WorksRecoveryEdges()
        {
            foreach(bool reverse in new[]{false,true})
            {
                RidgeMap? openingTerrain=null;
                foreach(int seat in new[]{0,1})
                foreach(bool before in new[]{true,false})
                {
                    var (d,inputs)=Scenario.Situation.Load<WorksRecoveryInputs>(WorksRecoveryRecipe(reverse,seat),
                        startGameplay:false,openingTerrain:openingTerrain);
                    Require(AtWorksRecoveryCut(d,inputs,reverse,seat),"Wrong works recovery opening");
                    openingTerrain??=d.CheckpointTerrain.DepositGround();
                    string branch=$"WorksRecoveryEdges/{(reverse ? "reversed" : "normal")}/seat-{seat}/{(before ? "before" : "after")}";
                    object facts;
                    using(Scenario.TimedGameplay(d,branch))
                        facts=CheckWorksRecovery(d,inputs,before);
                    Scenario.ObserveOutcome(branch,facts,casePrefix:"REACH.DuelChecks.WorksRecoveryEdges");
                    Console.WriteLine($"PASS {branch}");
                }
            }
            Console.WriteLine("PASS both banks and factions: unseen refusal, legal site hit, sponsor destroyed just before or after recovery, cancellation refund, funded retry and last command loss");
        }

        // The cold site is restored. Commission, disclosure, recovery and
        // sponsor loss all still happen through their original live path.
        private static object CheckWorksRecovery(Duel d,WorksRecoveryInputs inputs,bool before)
        {
            int seat=inputs.Seat,other=1-seat;
            var map=d.CheckpointTerrain.Survey;
            var cfg=d.Config;
            var reports=new SeatReceiver();
            DuelView Report()
            {
                reports.Read(d.View(seat),out var decoded);
                return decoded;
            }
            var start=d.View(seat);
            int worker=inputs.Worker,sponsor=inputs.Sponsor,backup=inputs.Backup,heavy=inputs.Heavy;
            var safe=Actor(d,other,heavy);
            var job=new Directive(Maneuver.Found,worker,4);
            Require(start.HomeWorks.Phase==SitePhase.Cold && !d.Apply(seat,job),"Premature reconstruction");
            Order(d,seat,Maneuver.Found,0,1);
            Until(d,cfg.WorksSeat+1,()=>d.View(seat).HomeWorks.Online,"Original site never entered service");
            var active=Report().HomeWorks;
            var lot=active.Footprint(seat,start.Own);
            var apron=lot.ToWorld(0,lot.LocalHalfY+CampusReport.StandOff);
            Require(active.Committed && active.Rack>0 && !map.Blocked(apron.X,apron.Y),"Service door blocked");
            var unseenPhase=d.View(other).WorksFor(seat).Phase;
            Require(unseenPhase==SitePhase.None,"Unknown worksite was targetable");
            bool unseenAttackAccepted=d.Apply(other,new Directive(Maneuver.Found,heavy,5));
            Require(!unseenAttackAccepted,"Unknown worksite was targetable");
            // The service apron supports a worker. The gun needs
            // its own footprint and a clear shot to an actual face.
            var attack=Enumerable.Range(0,RidgeSite.ExitCount)
                .Select(i=>lot.ExitAt(i,map.Scale.Wall(Hull.Heavy)+CampusReport.StandOff))
                .First(p=>
                {
                    var face=active.Face(map,seat,start.Own,p.X,p.Y);
                    return d.OpenForStage(heavy,p.X,p.Y) &&
                        map.FireLine(p.X,p.Y,face.X,face.Y);
                });
            d.StageReach(heavy,attack);
            var observed=ShelterPacket(d,other).WorksFor(seat);
            Require(observed.Online && observed.Rack==0 && observed.Quote==0 &&
                observed.Builder==0 && observed.Left==0,"Missing visible target or private service leak");
            Order(d,other,Maneuver.Found,heavy,5);
            d.Step();
            var hit=d.View(seat).HomeWorks;
            int roundsSpent=safe.Rounds-Actor(d,other,heavy).Rounds;
            Require(hit.Phase==SitePhase.Disabled && hit.Committed && hit.Health==0 &&
                roundsSpent==1,"Legal face shot failed or spent incorrect ammunition");
            d.StageReach(heavy,(safe.X,safe.Y));
            Require(d.View(other).WorksFor(seat).Phase==SitePhase.None,"Remote camera retained a hidden site");
            var service=RidgeSiting.WorkFaces(d.View(seat).Layout,lot)
                .Prepend(apron)
                .First(p=>lot.Distance(p.X,p.Y)<=CampusReport.StandOff+1 &&
                    d.OpenForStage(worker,p.X,p.Y));
            d.StageReach(worker,service);
            int balance=d.View(seat).Stock;
            Require(!d.Apply(other,job) && d.Apply(seat,job) && !d.Apply(seat,job),"Recovery owner or duplicate payment");
            void LastStep()
            {
                // The assigned face may be around the corner from
                // the service apron. Recovery starts on contact.
                Require(d.View(seat).HomeWorks.Left==cfg.WorksSeat,"Recovery carried progress");
                int walk=(int)Math.Ceiling(2d*(lot.HalfX+lot.HalfY)*Duel.Rate/
                    cfg.Speed(Hull.Worker,start.Own));
                Until(d,walk+Duel.Rate,()=>d.View(seat).HomeWorks.Left<cfg.WorksSeat,
                    $"No legal repair contact {map.Code} seat {seat}");
                Require(d.View(seat).HomeWorks.Left==cfg.WorksSeat-1,"Missed first repair tick");
                Advance(d,cfg.WorksSeat-2);
            }
            LastStep();
            var progress=Report();
            Require(progress.HomeWorks.Phase==SitePhase.Rebuilding && progress.HomeWorks.Left==1 &&
                progress.HomeWorks.Quote==cfg.WorksRecovery && progress.HomeWorks.Builder==worker &&
                progress.Stock==balance-cfg.WorksRecovery,
                $"Wrong recovery {map.Code} seat {seat}: {progress.HomeWorks.Phase} ticks={progress.HomeWorks.Left} builder={progress.HomeWorks.Builder} stock={progress.Stock}/{balance}");
            int? refundedStock=null, retryStock=null;
            if(before)
            {
                Order(d,seat,Maneuver.Found,0,(int)WorksAction.Cancel);
                var cancelled=d.View(seat);
                Require(cancelled.HomeWorks.Phase==SitePhase.Disabled && cancelled.Stock==balance &&
                    cancelled.HomeWorks.Left==0 && Actor(d,seat,worker).State!=Work.Commission,
                    "Cancellation completed, stranded the worker or kept payment");
                refundedStock=cancelled.Stock;
                Require(!d.Apply(seat,new Directive(Maneuver.Found,0,(int)WorksAction.Cancel)) &&
                    d.Apply(seat,job),"Duplicate refund or unpaid retry");
                retryStock=d.View(seat).Stock;
                Require(retryStock==balance-cfg.WorksRecovery,
                    "Duplicate refund or unpaid retry");
                LastStep();
                Require(d.View(seat).HomeWorks.Left==1,"Interrupted work transferred progress");
            }
            else d.Step();
            d.DamagePost(sponsor,1);
            int gun=d.StageSiege(sponsor);
            Order(d,other,Maneuver.Attack,gun,sponsor);
            d.Step();
            var lost=Report();
            bool lostSponsor=lost.Events.Any(ev=>ev.Target==sponsor && ev.Lethal) &&
                lost.Units.All(c=>c.Id!=sponsor);
            bool backupPresent=lost.Units.Any(c=>c.Id==backup);
            Require(lost.Winner<0 && lostSponsor && backupPresent &&
                lost.HomeWorks.Builder==0 && lost.HomeWorks.Quote==0,"Missing sponsor casualty or unreleased worker");
            // Completion survives a producer change. The other
            // sponsor is recorded in the same authoritative step.
            Require(lost.HomeWorks.Online && lost.Stock==balance-cfg.WorksRecovery &&
                lost.HomeWorks.Left==0 && Actor(d,seat,worker).State!=Work.Commission,
                "Lost the funded project, double charged or stranded the worker");
            Require(lost.HomeWorks.Online && lost.HomeWorks.Health==active.Max &&
                lost.HomeWorks.Radial==active.Radial && lost.HomeWorks.Rack==active.Rack &&
                lost.Stock==balance-cfg.WorksRecovery && !d.Apply(seat,job),
                "Rebuilt twice, refilled, relocated, lost the restored site or paid an incorrect amount");
            d.StrikeSite(backup);
            d.Step();
            int winner=d.View(seat).Winner;
            Require(winner==other,"A support facility counted as a surviving command structure");
            return new
            {
                Seat=seat, inputs.Reversed, Before=before, Faction=start.Own.ToString(),
                UnseenPhase=unseenPhase.ToString(), UnseenAttackAccepted=unseenAttackAccepted,
                HitPhase=hit.Phase.ToString(), HitHealth=hit.Health, RoundsSpent=roundsSpent,
                ProgressLeft=progress.HomeWorks.Left, StockBefore=balance, RecoveryPrice=progress.HomeWorks.Quote,
                DebitedStock=progress.Stock, RefundedStock=refundedStock, RetryStock=retryStock,
                LostSponsor=lostSponsor, BackupPresent=backupPresent, RecoveredOnline=lost.HomeWorks.Online,
                RecoveredHealth=lost.HomeWorks.Health, OriginalHealth=active.Max, RecoveredRack=lost.HomeWorks.Rack,
                OriginalRack=active.Rack, RecoveredRadial=lost.HomeWorks.Radial, OriginalRadial=active.Radial,
                RecoveredStock=lost.Stock, Winner=winner
            };
        }
    }
}
