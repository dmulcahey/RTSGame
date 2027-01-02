#nullable enable
using System;
using System.Linq;
using RouteResolution = Crossing.Battlefield.RouteResolution;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal const string BridgeAccessRecipe="bridge-access-incomplete";
        internal sealed record BridgeAccessInputs(int Seat,int Span,int Draw,string SurveyStamp,
            int NearX,int NearY,int FarX,int FarY,int ExitX,int ExitY);

        internal static (Duel Game,BridgeAccessInputs Inputs) AuthorBridgeAccess(RecordedMatch history)
        {
            var game=history.Fork(1,2);
            VerifyBridgeAccessHistory(game,history);
            return (game,new BridgeAccessInputs(0,5,121,"A7B6268D5C396869",
                -13158,8000,25158,8000,-1127700,-63200));
        }

        internal static void VerifyBridgeAccessHistory(Duel game,RecordedMatch history)
        {
            Require(history.Seed==0 && !history.Staged && history.StartTick==0 && history.EndTick==1 &&
                history.InputCount==2 && game.Tick==history.EndTick,"Changed original bridge-access recording cursor");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var input=history.Input(seat);
                Require(input.Tick==0 && input.Seat==seat && input.Origin==InputOrigin.Player &&
                    input.Accepted && input.Order.Same(Ready),"Changed original bridge-access readiness");
            }
        }

        internal static bool AtBridgeAccessCut(Duel game,BridgeAccessInputs inputs)
        {
            if(inputs is not {Seat:0,Span:5,Draw:121,SurveyStamp:"A7B6268D5C396869"} ||
                game.Tick!=1 || game.StartDraw!=inputs.Draw || game.SourceSeed!=0 || !game.AllActiveSeatsReady ||
                game.Solo || game.StagedSource || !game.Config.Equals(RiverSettings())) return false;
            var view=game.View(inputs.Seat);
            var map=view.Layout;
            if(!map.SameSurvey(RidgeMap.Reference) || map.SurveyStamp.ToString("X16")!=inputs.SurveyStamp ||
                !map.Open(inputs.Span)) return false;

            var hq=view.Units.SingleOrDefault(u=>u.Seat==inputs.Seat && u.Kind==Hull.Base && u.BuildTicks==0);
            if(hq==null) return false;
            var site=new RidgeSite(hq);
            int end=RidgeBridgePermit.EndOf(map,inputs.Span,site.X,site.Y);
            return (inputs.NearX,inputs.NearY)==(-13158,8000) && (inputs.FarX,inputs.FarY)==(25158,8000) &&
                (inputs.ExitX,inputs.ExitY)==(-1127700,-63200) &&
                map.Approach(inputs.Span,end)==(inputs.NearX,inputs.NearY) &&
                map.Approach(inputs.Span,1-end)==(inputs.FarX,inputs.FarY) &&
                Enumerable.Range(0,RidgeSite.ExitCount).Any(k=>RidgeConvoy.Door(site,Hull.Patrol,k)==
                    (inputs.ExitX,inputs.ExitY));
        }

        internal const string BridgeNavigationPaidFirst="bridge-navigation-paid-0";
        internal const string BridgeNavigationPaidSecond="bridge-navigation-paid-1";
        internal const string BridgeNavigationDetour="bridge-navigation-detached-detour";

        internal sealed record BridgePaidNavigationInputs(int Seat,int Span,int EndTick,int Applied)
        {
            internal int EngineerCursor => Seat==0 ? 8 : 7;
        }
        internal sealed record BridgeDetachedNavigationInputs(int Seat,int Patrol,int X,int Y);

        private static BridgePaidNavigationInputs BridgePaidInputs(int seat) => seat switch
        {
            0 => new(0,6,913,19),
            1 => new(1,6,883,18),
            _ => throw new ArgumentOutOfRangeException(nameof(seat))
        };

        internal static (Duel Game,BridgePaidNavigationInputs Inputs) AuthorBridgePaidNavigation(int seat,RecordedMatch history)
        {
            var inputs=BridgePaidInputs(seat);
            var game=history.Fork(inputs.EndTick,inputs.Applied);
            VerifyBridgePaidNavigationHistory(game,history,inputs);
            return (game,inputs);
        }

        internal static bool AtBridgePaidNavigation(Duel game,BridgePaidNavigationInputs inputs) =>
            (uint)inputs.Seat<RidgeCapacity.PairedSeats && inputs==BridgePaidInputs(inputs.Seat) &&
            game.SourceSeed==119 && game.StartDraw==121 && game.Tick==inputs.EndTick &&
            game.AllActiveSeatsReady && game.StagedSource && game.Config.Equals(RiverSettings()) &&
            game.OccupiedFixtureGround.SurveyStamp==0x10B2CE3612B048EDUL &&
            game.View(inputs.Seat).Layout.Open(inputs.Span);

        internal static void VerifyBridgePaidNavigationHistory(Duel game,RecordedMatch history,BridgePaidNavigationInputs inputs)
        {
            Require(AtBridgePaidNavigation(game,inputs) && history.StartTick==0 && history.EndTick==inputs.EndTick &&
                history.InputCount==inputs.Applied && history.Seed==119 && history.Staged && !history.StagedAtStart,
                "Changed paid navigation history or boundary");
            VerifyPairedOpeningCommits(history);
            int gun=21+inputs.Seat,worker=23+inputs.Seat;
            var breach=history.Input(3);
            var withdraw=history.Input(4);
            var engineer=history.Input(inputs.EngineerCursor);
            Require(Ordered(breach,1,new Directive(Maneuver.Breach,gun,inputs.Span)) &&
                Ordered(withdraw,56,new Directive(Maneuver.March,gun,inputs.Seat==0 ? 13150 : -47150,-684000)) &&
                Ordered(engineer,853,new Directive(Maneuver.Engineer,worker,inputs.Span)),
                "Changed original bridge breach, withdrawal or paid repair");

            bool Ordered(MatchInput input,int tick,Directive directive) =>
                input.Seat==inputs.Seat && input.Tick==tick && input.Origin==InputOrigin.Player &&
                input.Accepted && input.Order.Same(directive);
        }

        internal static (Duel Game,BridgeDetachedNavigationInputs Inputs) AuthorBridgeDetachedNavigation(RecordedMatch history)
        {
            var game=history.Fork(1,2);
            VerifyBridgeDetachedNavigationHistory(game,history);
            var patrol=game.View(1).Units.Single(u=>u.Seat==1 && u.Kind==Hull.Patrol &&
                (u.X,u.Y)==(-1634900,-489000));
            return (game,new BridgeDetachedNavigationInputs(1,patrol.Id,patrol.X,patrol.Y));
        }

        internal static bool AtBridgeDetachedNavigation(Duel game,BridgeDetachedNavigationInputs inputs) =>
            inputs.Seat==1 && (inputs.X,inputs.Y)==(-1634900,-489000) &&
            game.SourceSeed==905595137 && game.StartDraw==0 && game.Tick==1 &&
            game.AllActiveSeatsReady && !game.StagedSource && game.Config.Equals(RiverSettings()) &&
            game.OccupiedFixtureGround.SurveyStamp==0xADE8A30DAC3B23FBUL &&
            game.View(1).ReportedContact(inputs.Patrol) is {Seat:1,Kind:Hull.Patrol} patrol &&
            (patrol.X,patrol.Y)==(inputs.X,inputs.Y);

        internal static void VerifyBridgeDetachedNavigationHistory(Duel game,RecordedMatch history)
        {
            Require(history.StartTick==0 && history.EndTick==1 && history.InputCount==2 &&
                history.Seed==905595137 && !history.Staged && game.Tick==1,
                "Changed detached Patrol navigation history");
            VerifyPairedOpeningCommits(history);
        }

        internal static void VerifyPairedOpeningCommits(RecordedMatch history)
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var input=history.Input(seat);
                Require(input.Seat==seat && input.Tick==0 && input.Accepted &&
                    input.Origin==InputOrigin.Player && input.Order.Same(Ready),
                    "Missing original paired readiness");
            }
        }

        internal static void BridgeNavigationPaid0() => CheckBridgeNavigationPaid(BridgeNavigationPaidFirst);
        internal static void BridgeNavigationPaid1() => CheckBridgeNavigationPaid(BridgeNavigationPaidSecond);

        private static void CheckBridgeNavigationPaid(string recipe)
        {
            var (game,inputs)=Scenario.Situation.Load<BridgePaidNavigationInputs>(recipe,startGameplay:false);
            var history=game.Recording!.Capture();
            var terrain=game.CheckpointTerrain.DepositGround();
            var opening=history.Timeline.Open(history.Timeline.At(1,2),terrain).VerifiedGame;
            var collapsed=history.Timeline.Open(history.Timeline.At(56,4),terrain).VerifiedGame;
            var east=(X:9158,Y:-684000);
            var west=(X:-43158,Y:-684000);
            int end=inputs.Seat==0 ? 1 : 0;
            var from=end==1 ? east : west;
            var to=end==1 ? west : east;
            var initial=opening.OccupiedFixtureGround.OpenMask;
            var first=Both(opening,true);
            var loss=Both(collapsed,false);
            var repaired=Both(game,true);
            var found=(RouteResolution.Found,RouteResolution.Found);
            var blocked=(RouteResolution.Unreachable,RouteResolution.Unreachable);
            Require(first==found && loss==blocked && repaired==found,
                $"Seat {inputs.Seat} span {inputs.Span}: opening {first}, collapse {loss}, restored {repaired}");
            int cursor=inputs.EngineerCursor;
            var recorded=history.Input(cursor);
            var decision=history.Timeline.Open(history.Timeline.At(recorded.Tick,cursor),terrain).VerifiedGame;
            var report=PermitView(decision,inputs.Seat);
            Require(RidgeBridgePermit.Allows(report,recorded.Order),"Independent paid control lacked a legal bid");
            int repairs=0;
            Duel.TrialOpponent()(report,(seat,order)=>
            {
                if(order.Action is not (Maneuver.Engineer or Maneuver.SiteBridge))
                    return decision.Apply(seat,order);
                int balance=decision.View(seat).Stock;
                Require(seat==inputs.Seat && order.Same(recorded.Order) && decision.Apply(seat,order) &&
                    decision.View(seat).Stock==balance-report.Config.BridgePrice(report.Own,false),
                    "Blocked bridge AI did not issue the same legal paid repair");
                repairs++;
                return true;
            });
            Require(repairs==1 && Actor(decision,inputs.Seat,recorded.Order.Unit).State==Work.Engineer,
                "Blocked bridge AI did not start the paid repair");
            Scenario.ObserveOutcome("bridge-navigation-paid",new
            {
                inputs.Seat,inputs.Span,Opening=first.Physical.ToString(),Collapsed=loss.Physical.ToString(),
                Restored=repaired.Physical.ToString(),AuthorizedOpening=first.Authorized.ToString(),
                AuthorizedCollapsed=loss.Authorized.ToString(),AuthorizedRestored=repaired.Authorized.ToString()
            });

            (RouteResolution Physical,RouteResolution Authorized) Both(Duel phase,bool open)
            {
                var physical=phase.OccupiedFixtureGround;
                var view=phase.View(inputs.Seat).Layout;
                var expected=open ? initial : initial.Without(inputs.Span);
                Require(physical.OpenMask==expected && view.OpenMask==expected &&
                    !expected.Without(inputs.Span).IsEmpty &&
                    physical.Approach(inputs.Span,end)==from && physical.Approach(inputs.Span,1-end)==to &&
                    view.Approach(inputs.Span,end)==from && view.Approach(inputs.Span,1-end)==to &&
                    RidgeConvoy.Fits(physical,Hull.Patrol,from.X,from.Y) &&
                    RidgeConvoy.Fits(physical,Hull.Patrol,to.X,to.Y) &&
                    RidgeConvoy.Fits(view,Hull.Patrol,from.X,from.Y) &&
                    RidgeConvoy.Fits(view,Hull.Patrol,to.X,to.Y) &&
                    RidgeConvoy.Clear(physical,Hull.Patrol,from.X,from.Y,to.X,to.Y)==open &&
                    RidgeConvoy.Clear(view,Hull.Patrol,from.X,from.Y,to.X,to.Y)==open,
                    $"Changed directed bridge sweep or alternative at tick {phase.Tick}");
                return (BridgeNavigationLeg(physical,from,to),BridgeNavigationLeg(view,from,to));
            }
        }

        internal static void BridgeNavigationIncomplete()
        {
            var (game,inputs)=Scenario.Situation.Load<BridgeAccessInputs>(BridgeAccessRecipe,startGameplay:false);
            var map=game.View(inputs.Seat).Layout;
            var cut=map.WithPassages(map.OpenMask.Without(inputs.Span));
            var far=(inputs.FarX,inputs.FarY);
            var approach=BridgeNavigationLeg(cut,(inputs.NearX,inputs.NearY),far);
            var egress=BridgeNavigationLeg(cut,(inputs.ExitX,inputs.ExitY),far);
            Require(approach==RouteResolution.Found && egress==RouteResolution.Incomplete,
                $"Retained bridge evidence changed: approach {approach}, egress {egress}");
            // Continue the original opening through a real observed loss.
            // An available worker and legal quote make no repair an AI
            // decision, even when it cannot resolve the producer's egress.
            var hq=Own(game,inputs.Seat,Hull.Base);
            int end=RidgeBridgePermit.EndOf(map,inputs.Span,hq.X,hq.Y);
            game.CutObservedSpans(inputs.Span);
            int eye=ReportLoss(game,map,inputs.Seat,inputs.Span,end);
            game.StageBeyondBridge(eye,inputs.Span,end);
            var stand=CrewStand(map,inputs.Span,end);
            int worker=TerrainStand(game,map,inputs.Seat,Hull.Worker,stand.X,stand.Y);
            var observed=PermitView(game,inputs.Seat);
            Require(observed.Layout.OpenMask==cut.OpenMask && !observed.Layout.OpenMask.IsEmpty &&
                !observed.Passages[inputs.Span].Open && observed.Passages[inputs.Span].LastSeen>=0 &&
                RidgeBridgePermit.Allows(observed,new Directive(Maneuver.Engineer,worker,inputs.Span)),
                "Incomplete-bridge control lacked a known legal repair");
            int attempts=0,accepted=0;
            Duel.TrialOpponent()(observed,(seat,order)=>
            {
                if(order.Action is not (Maneuver.Engineer or Maneuver.SiteBridge)) return false;
                attempts++;
                bool issued=game.Apply(seat,order);
                if(issued) accepted++;
                return issued;
            });
            Require(attempts==0 && game.View(inputs.Seat).Stock==observed.Stock &&
                Actor(game,inputs.Seat,worker).State!=Work.Engineer,
                $"AI attempted {attempts} repairs for an incomplete producer route, {accepted} accepted");
            Scenario.ObserveOutcome("bridge-navigation-incomplete",new
                {inputs.Seat,inputs.Span,Approach=approach.ToString(),Egress=egress.ToString()});
        }

        internal static void BridgeNavigationDetachedDetour()
        {
            var (game,inputs)=Scenario.Situation.Load<BridgeDetachedNavigationInputs>(BridgeNavigationDetour,startGameplay:false);
            var map=game.View(inputs.Seat).Layout;
            var from=(inputs.X,inputs.Y);
            var candidates=new[]
            {
                (Span:1,Near:(-11158,2000),Far:(23158,2000)),
                (Span:3,Near:(82842,4000),Far:(171158,4000)),
                (Span:4,Near:(92842,-242000),Far:(163158,-242000))
            };
            var spans=candidates.Select(candidate=>
            {
                var (span,near,far)=candidate;
                var cut=map.WithPassages(map.OpenMask.Without(span));
                Require(map.Open(span) && map.Approach(span,0)==near && map.Approach(span,1)==far &&
                    !cut.OpenMask.IsEmpty,"Changed retained detached Patrol approaches");
                var approach=BridgeNavigationLeg(cut,near,far);
                var patrol=BridgeNavigationLeg(cut,from,far);
                Require(approach==RouteResolution.Found && patrol==RouteResolution.Unreachable,
                    $"Retained detour span {span}: local approach {approach}, founding Patrol {patrol}");
                return new {candidate.Span,Approach=approach.ToString(),FoundingPatrol=patrol.ToString()};
            }).ToArray();
            Scenario.ObserveOutcome("bridge-navigation-detached-detour",new {inputs.Seat,Spans=spans});
        }

        private static RouteResolution BridgeNavigationLeg(RidgeMap map,(int X,int Y) from,(int X,int Y) to) =>
            RidgeConvoy.PlanLeg(null,map,Hull.Patrol,from.X,from.Y,to.X,to.Y).Resolution;
    }
}
