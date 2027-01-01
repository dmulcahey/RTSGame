#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Read each actual step without serializing two complete match views.
        internal (int X,int Y,int GX,int GY,int Cargo,int Stock,Standby Status,int Escort,bool InSight,bool Free)
            CrewStepSample(int workerId,int patrolId)
        {
            var w=Find(workerId)!;
            var g=Find(patrolId)!;
            int x=Round(w.X),y=Round(w.Y);
            return (x,y,Round(g.X),Round(g.Y),w.Cargo,stock[w.Seat],g.Standby,g.EscortId,
                RidgeSees(g,x,y,FieldSight(g)),Conflict(g,g.X,g.Y)==null && Conflict(w,w.X,w.Y)==null);
        }
    }

    public static partial class DuelChecks
    {
        // Reuse the FrontierRoutes obstruction fixture. Extend it past route
        // acceptance to measure one live worker and an assigned escort.
        public static void CrewThrough()
        {
            foreach(var family in CrewThroughFamilies()) Scenario.Probe(family.Test,family.Name);
            Console.WriteLine("PASS Frontier escorts: both banks, both defended alternatives, seven paid once, real outbound dispatch, sight and clearance every tick.");
        }

        internal static IEnumerable<Checks.Family> CrewThroughFamilies()
        {
            foreach(int seat in new[]{1,0})
            foreach(int side in new[]{-1,1})
                yield return Checks.Family.Probe(()=>CheckCrewThrough(seat,side),
                    $"DuelChecks.TrailChecks.CrewThrough.{seat}.{(side<0 ? "West" : "East")}");
        }

        internal sealed record CrewThroughInputs(int Seat,int Side,int Carrier,int Guard,int Gun,TrailPoint Ore,
            TrailPoint Escort,TrailPoint PreviousGun);

        private static RidgeConfig CrewThroughRules() =>
            Preset((GridField("worksSeat"),30),(GridField("startAlloy"),0));

        internal static (Duel Game,CrewThroughInputs Inputs) AuthorCrewThrough(int seat,int side)
        {
            var m=Scenario.Situation.Proposals(RidgeMap.Generate(ProjectSeed,seat==1));
            var cfg=CrewThroughRules();
            var d=Scenario.Open(Arena.Ridge,seat==0?Side.FarShore:Side.Custodians,Side.FarShore,cfg,false,m);
            Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"Ready");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat);
            var v=d.View(seat);
            var ore=v.HomeWorks.Ore(m,seat);
            int guard=Own(d,seat,Hull.Patrol).Id;
            int carrier=d.FleetActor(seat,Hull.Worker,ore,loaded:true);
            int clearance=m.Scale.Gap(Hull.Worker,Hull.Patrol);
            int spacing=clearance+Battlefield.CornerPad;
            var escort=new[]{(X:ore.X+side*spacing,Y:ore.Y),(X:ore.X,Y:ore.Y+side*spacing),
                (X:ore.X-side*spacing,Y:ore.Y),(X:ore.X,Y:ore.Y-side*spacing)}
                .First(p=>d.OpenForStage(guard,p.X,p.Y) && v.Layout.FireLine(ore.X,ore.Y,p.X,p.Y));
            d.StageReach(guard,escort);
            var gun=CoverWorker(d,seat,carrier,-side);
            return (d,new CrewThroughInputs(seat,side,carrier,guard,gun.Id,new(ore),new(escort),new(gun.X,gun.Y)));
        }

        internal static bool AtCrewThroughCut(Duel d,CrewThroughInputs input,int seat,int side)
        {
            if(input.Seat!=seat || input.Side!=side || input.Ore==null || input.Escort==null || input.PreviousGun==null ||
                !d.Config.Equals(CrewThroughRules()) || d.Tick!=d.Config.WorksSeat ||
                !d.StagedSource || d.Solo || !d.AllActiveSeatsReady || d.SourceSeed!=ProjectSeed ||
                (d.CheckpointSurvey[0]!=0)!=(seat==1))
                return false;
            var view=d.View(seat);
            if(view.Stock!=0 || !view.HomeWorks.Online || view.HomeWorks.Ore(d.CheckpointSurvey,seat)!=input.Ore.Position ||
                view.ReportedContact(input.Carrier) is not { Kind:Hull.Worker,Cargo:7 } worker || worker.Seat!=seat ||
                (worker.X,worker.Y)!=input.Ore.Position ||
                view.ReportedContact(input.Guard) is not { Kind:Hull.Patrol,EscortId:0 } guard || guard.Seat!=seat ||
                (guard.X,guard.Y)!=input.Escort.Position ||
                view.ReportedContact(input.Gun) is not { Kind:Hull.Patrol } gun || gun.Seat==seat ||
                (gun.X,gun.Y)==input.PreviousGun.Position) return false;
            int range=view.Config.Range(gun.Kind);
            return !RidgeTargeting.Within(view.Layout,gun,worker.X,worker.Y,range) &&
                RidgeTargeting.Within(view.Layout,gun,worker.X,worker.Y,range+worker.Speed*FrontierCampus.ReactionSeconds);
        }

        internal static void VerifyCrewThroughHistory(Duel d,RecordedMatch cut)
        {
            VerifyTrailCutOpening(d,cut,6);
            var commission=cut.Input(2);
            Require(commission.Origin==InputOrigin.Player && (uint)commission.Seat<2 && commission.Tick==0 &&
                commission.Accepted && commission.Order.Same(new Directive(Maneuver.Found,0,(int)WorksAction.Commission)) &&
                d.View(commission.Seat).HomeWorks.Online,"Trail crew cut lost the original completed commission");
            for(int entry=3;entry<6;entry++) VerifyTrailPlacement(cut,entry,d.Config.WorksSeat);
        }

        private static void CheckCrewThrough(int seat,int side)
        {
            string direction=side<0 ? "west" : "east";
            var (d,input)=Scenario.Situation.Load<CrewThroughInputs>($"trail-crew-through-{seat}-{direction}",startGameplay:false);
            var m=d.CheckpointSurvey;
            var cfg=d.Config;
            var v=d.View(seat);
            var home=RidgeHomestead.FoundingHQ(v,seat)!;
            var ore=input.Ore.Position;
            int carrier=input.Carrier,guard=input.Guard;
            int clearance=m.Scale.Gap(Hull.Worker,Hull.Patrol);
            using var gameplay=Scenario.TimedGameplay(d,"crew-through");
            Order(d,seat,Maneuver.Escort,guard,carrier);
            Order(d,seat,Maneuver.Gather,carrier,HomeNode(d.View(seat).HomePad));
            Advance(d,Duel.Rate/2);
            var held=Actor(d,seat,carrier);
            bool routeHeld=held.RouteHeld;
            int heldCargo=held.Cargo;
            Require(routeHeld && heldCargo==7 && At(held,ore) && Actor(d,seat,guard).EscortId==carrier,"Escort during hold");
            // Remove exactly one threat. No repositioning of either traveller.
            d.StageReach(input.Gun,input.PreviousGun.Position);
            string label=$"{m.Code} seat={seat} side={side}";
            string predicate=$"CrewThrough/seat-{seat}/side-{side}";
            int workerSpeed=cfg.Speed(Hull.Worker,Side.FarShore), guardSpeed=cfg.Speed(Hull.Patrol,Side.FarShore);
            int budget=Duel.Rate*2*(m.NorthEnd+m.Margin)/workerSpeed;
            int allowance=cfg.EscortGap + workerSpeed/5 + 2;
            int workerStep=workerSpeed/Duel.Rate+2, guardStep=guardSpeed/Duel.Rate+2;
            static long Span(int x,int y,int a,int b)
            {
                long dx=x-a,dy=y-b;
                return dx*dx+dy*dy;
            }
            void Trip(bool outbound)
            {
                int crossed=-1,escorted=-1,maxGap=0,t0=d.Tick;
                bool departed=false;
                string leg=outbound ? "to ore" : "to receiver";
                int Crossing(int x,int y)
                {
                    // The actual route can cross any contour. Independently
                    // require both actors to pass the perpendicular bisector
                    // of the two destinations on each leg.
                    long near=Span(x,y,ore.X,ore.Y),far=Span(x,y,home.X,home.Y);
                    if(outbound ? near>far : far>near) return -1;
                    return d.Tick;
                }
                var prev=d.CrewStepSample(carrier,guard);
                string Diagnose()
                {
                    var report=ShelterPacket(d,seat);
                    var worker=Actor(d,seat,carrier);
                    var patrol=Actor(d,seat,guard);
                    var node=HomeNode(report.HomePad);
                    return $"board={label} leg={leg} tick={d.Tick} depart={t0} budget={budget} " +
                        $"ore={ore} receiver=({home.X},{home.Y}) workerBisector={crossed} patrolBisector={escorted} " +
                        $"worker={carrier}/{worker.State}/{worker.RouteHeld} " +
                        $"{TrailRouteReadback(report.Layout,(worker.X,worker.Y),d.OrderedNorth(carrier))} " +
                        $"patrol={guard}/{patrol.State}/{patrol.RouteHeld} " +
                        $"{TrailRouteReadback(report.Layout,(patrol.X,patrol.Y),d.OrderedNorth(guard))} " +
                        $"threatSeen={report.Units.Any(u=>u.Id==input.Gun)} homeObserved={report.Observed(node)} " +
                        $"open={report.Layout.OpenMask} maxGap={maxGap} clearance={clearance} allowance={allowance}";
                }
                while(d.Tick-t0<budget && d.Winner<0)
                {
                    d.Step();
                    var s=d.CrewStepSample(carrier,guard);
                    if(d.Tick-t0==Duel.Rate && (s.X,s.Y)==(prev.X,prev.Y))
                        if(Actor(d,seat,carrier).RouteHeld)
                            throw new InvalidOperationException($"Still held a second after the only threat left: {Diagnose()} at {s}");
                    // A bare centreline can pass next to a tree while a
                    // physical worker cannot. Check the issued trip once
                    // at departure, before movement retries can hide it.
                    if(!departed && (s.X,s.Y)!=(prev.X,prev.Y))
                    {
                        departed=true;
                        var origin=(s.X,s.Y);
                        foreach(var turn in d.OrderedNorth(carrier))
                        {
                            Require(v.Layout.TurnClear(Hull.Worker,origin.X,origin.Y,turn.X,turn.Y),
                                $"{label} {leg} worker cannot clear issued leg {origin} to {turn}");
                            origin=turn;
                        }
                    }
                    long gap=Span(s.X,s.Y,s.GX,s.GY);
                    maxGap=Math.Max(maxGap,(int)Math.Ceiling(Math.Sqrt(gap)));
                    bool workerClear=v.Layout.Clear(prev.X,prev.Y,s.X,s.Y);
                    bool patrolClear=v.Layout.Clear(prev.GX,prev.GY,s.GX,s.GY);
                    // Check the sweep between successive reports as the
                    // lead guard turns aside, including the return to ore.
                    bool overlap=RidgeFleet.Obstructs(0,0,prev.X-prev.GX,prev.Y-prev.GY,
                        s.X-s.GX,s.Y-s.GY,clearance);
                    long workerStride=Span(prev.X,prev.Y,s.X,s.Y),patrolStride=Span(prev.GX,prev.GY,s.GX,s.GY);
                    if(!s.InSight || s.Escort!=carrier || s.Status!=Standby.Ready || !s.Free ||
                       !workerClear || !patrolClear || overlap || gap>(long)allowance*allowance ||
                       workerStride>workerStep*workerStep || patrolStride>guardStep*guardStep)
                        throw new InvalidOperationException($"CREW {Diagnose()} prev={prev} current={s} gap={Math.Sqrt(gap):F1} " +
                            $"workerClear={workerClear} patrolClear={patrolClear} overlap={overlap} " +
                            $"workerStride={Math.Sqrt(workerStride):F1}/{workerStep} patrolStride={Math.Sqrt(patrolStride):F1}/{guardStep}");
                    if(crossed<0) crossed=Crossing(s.X,s.Y);
                    if(escorted<0) escorted=Crossing(s.GX,s.GY);
                    if(outbound ? (s.X,s.Y)==ore : s.Stock>0)
                    {
                        var w=Actor(d,seat,carrier);
                        var g=Actor(d,seat,guard);
                        var arrived=d.View(seat);
                        Require(w.Cargo==0 && arrived.Stock==7 && g.EscortId==carrier &&
                            g.Standby==Standby.Ready && crossed>0 && escorted>0,label+" missing reunion or payment");
                        int finalGap=(int)Math.Ceiling(Math.Sqrt(gap));
                        Scenario.ObserveOutcome(predicate+(outbound ? "/to-ore" : "/to-receiver"),new
                        {
                            Board=arrived.Layout.Code, Survey=arrived.Layout.SurveyStamp, Seat=arrived.Seat, Side=side, DepartTick=t0,
                            CarrierTick=crossed, GuardTick=escorted, ArrivedTick=d.Tick,
                            MaxGapMm=maxGap, FinalGapMm=finalGap, Paid=s.Stock
                        });
                        Console.WriteLine($"CREW {label} {leg} carrier={crossed} guard={escorted} arrived={d.Tick} maxGapMm={maxGap} finalGapMm={finalGap} paid={s.Stock}");
                        return;
                    }
                    if(outbound ? s.Stock!=7 || s.Cargo!=0 : s.Stock!=0 || s.Cargo!=7)
                        throw new InvalidOperationException(label+" incorrect transfer in transit");
                    prev=s;
                }
                throw new InvalidOperationException($"CREW timeout: {Diagnose()} last={prev}");
            }
            Trip(false);
            // Reuse the same pair at the receiving lane for a real northern
            // dispatch with no restaging.
            Order(d,seat,Maneuver.Found,carrier,(int)WorksAction.Harvest);
            Trip(true);
            Order(d,seat,Maneuver.Stop,guard);
            int stoppedEscort=Actor(d,seat,guard).EscortId;
            Require(stoppedEscort==0,"Failed manual override");
            var finished=d.View(seat);
            Scenario.ObserveOutcome(predicate+"/complete",new
            {
                Board=finished.Layout.Code, Survey=finished.Layout.SurveyStamp, Seat=finished.Seat, Side=side,
                Held=routeHeld, HeldCargo=heldCargo, FinalCargo=Actor(d,seat,carrier).Cargo,
                FinalStock=finished.Stock, StoppedEscort=stoppedEscort
            });
            Console.WriteLine($"PASS Frontier CrewThrough seat={seat} side={side}: actual hold, seven paid once, physical outbound dispatch and manual escort stop");
        }
    }
}
