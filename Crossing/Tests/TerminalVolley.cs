#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal sealed record TerminalVolleyInputs(int Seat,string Mode,int Home,int OtherHome,int Shooter,
            int Rival,int StandX,int StandY,int ReplyX,int ReplyY,int Builder,int Depot,int LotX,int LotY,int Travel);

        private static RidgeConfig TerminalVolleyRules() =>
            Preset((GridField("startAlloy"),500),(GridField("Depot.ticks"),30),
                (GridField("Base.hp"),20),(GridField("Patrol.damage"),48),
                (GridField("guardVsBuilding"),100),(GridField("startingGuards"),1));

        private static string TerminalVolleyKey(int seat,string mode) => $"ending-terminal-volley-{seat}-{mode}";

        private static int TerminalVolleyWork(string mode,int build) => mode switch
        {
            "simultaneous" => 0,
            "one-short" => build-1,
            "complete" => build,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        private static bool ClearTerminalFace(RidgeMap map,RidgeSite site,int x,int y)
        {
            var face=site.Nearest(x,y);
            return !site.Contains(x,y) && !map.Blocked(x,y) && map.FireLine(x,y,face.X,face.Y);
        }

        private static (int X,int Y) TerminalFiringStand(Duel d,int seat,int shooter,Contact home)
        {
            var site=new RidgeSite(home);
            var map=d.View(seat).Layout;
            var stand=Enumerable.Range(0,RidgeSite.ExitCount)
                .Select(i=>site.ExitAt(i,d.GuardSpeedMmPerSecond/Duel.Rate))
                .First(p=>
                {
                    var face=site.Nearest(p.X,p.Y);
                    return d.OpenForStage(shooter,p.X,p.Y) && map.FireLine(p.X,p.Y,face.X,face.Y);
                });
            Require(!site.Contains(stand.X,stand.Y) && !map.Blocked(stand.X,stand.Y),
                "Last-site firing stand obstructed");
            return stand;
        }

        private static (Duel Game,TerminalVolleyInputs Inputs) PrepareTerminalVolley(
            int seat,string mode,int travel,RidgeMap survey)
        {
            var cfg=TerminalVolleyRules();
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,survey:survey);
            if(d.Recording==null) Scenario.Record(d);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Terminal volley readiness");
            int build=cfg.Duration(Hull.Depot),work=TerminalVolleyWork(mode,build);
            int builder=0,depotId=0,lotX=0,lotY=0;
            if(work!=0)
            {
                builder=Own(d,seat,Hull.Worker).Id;
                var lot=LotPoint(d,seat,builder,Hull.Depot,seat==0?1:-1);
                (lotX,lotY)=lot;
                var view=d.View(seat);
                var depot=RidgeSiting.Site(view.Layout,0,seat,Hull.Depot,lotX,lotY);
                d.StageReach(builder,depot.WorkFrontage(view.Layout).First(p=>d.OpenForStage(builder,p.X,p.Y)));
                Order(d,seat,Maneuver.PlaceDepot,builder,lotX,lotY);
                int lead=work-travel;
                Require(lead>=0 && travel>0,"No lead time for the terminal round");
                Advance(d,lead);
                var placed=Own(d,seat,Hull.Depot);
                Require(placed.BuildTicks==build-lead,"Yard work not quoted");
                depotId=placed.Id;
            }

            int other=1-seat;
            var home=Own(d,seat,Hull.Base);
            var otherHome=Own(d,other,Hull.Base);
            int shooter=Own(d,other,Hull.Patrol).Id,rival=0;
            var stand=TerminalFiringStand(d,other,shooter,home);
            d.StageReach(shooter,stand);
            (int X,int Y) reply=default;
            if(work==0)
            {
                rival=Own(d,seat,Hull.Patrol).Id;
                // Keep the original order: stage this guard only after the
                // first Attack is accepted. Only its surveyed stand is saved.
                reply=TerminalFiringStand(d,seat,rival,otherHome);
            }
            return (d,new TerminalVolleyInputs(seat,mode,home.Id,otherHome.Id,shooter,rival,
                stand.X,stand.Y,reply.X,reply.Y,builder,depotId,lotX,lotY,travel));
        }

        internal static (Duel Game,TerminalVolleyInputs Inputs) AuthorTerminalVolley(int seat,string mode)
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            int travel=0;
            if(mode!="simultaneous")
            {
                // Determine the lead from a genuine simultaneous shot during
                // authoring. The ordinary case measures that control once and
                // checks the two saved leads against it before using the depot.
                var (control,input)=PrepareTerminalVolley(seat,"simultaneous",0,survey);
                var (launch,fire)=TerminalVolleyImpact(control,input);
                Require(fire>launch && control.Winner==RidgeOutcome.Draw,
                    "Terminal calibration did not reproduce the mutual strike");
                travel=fire-launch;
            }
            return PrepareTerminalVolley(seat,mode,travel,survey);
        }

        internal static bool AtTerminalVolleyCut(Duel d,TerminalVolleyInputs inputs,int seat,string mode)
        {
            if(inputs.Seat!=seat || inputs.Mode!=mode || d.SourceSeed!=0 || !d.Config.Equals(TerminalVolleyRules()) ||
                !d.AllActiveSeatsReady || !d.StagedSource || d.Solo || d.Paused || d.Winner!=RidgeOutcome.Playing)
                return false;
            var view=d.View(seat);
            var opponent=d.View(1-seat);
            if(view.EventSerial!=0 || opponent.EventSerial!=0 ||
                view.ReportedContact(inputs.Home) is not { Kind:Hull.Base } home || home.Seat!=seat ||
                opponent.ReportedContact(inputs.OtherHome) is not { Kind:Hull.Base } otherHome || otherHome.Seat!=1-seat ||
                opponent.ReportedContact(inputs.Shooter) is not { Kind:Hull.Patrol } shooter || shooter.Seat!=1-seat ||
                (shooter.X,shooter.Y)!=(inputs.StandX,inputs.StandY))
                return false;
            int build=d.Config.Duration(Hull.Depot),work=TerminalVolleyWork(mode,build);
            if(!ClearTerminalFace(opponent.Layout,new RidgeSite(home),inputs.StandX,inputs.StandY)) return false;
            if(work==0)
                return d.Tick==0 && inputs.Travel==0 && inputs.Depot==0 && inputs.Builder==0 &&
                    view.ReportedContact(inputs.Rival) is { Kind:Hull.Patrol } guard && guard.Seat==seat &&
                    d.OpenForStage(inputs.Rival,inputs.ReplyX,inputs.ReplyY) &&
                    ClearTerminalFace(view.Layout,new RidgeSite(otherHome),inputs.ReplyX,inputs.ReplyY);
            return inputs.Travel>0 && d.Tick==work-inputs.Travel && inputs.Rival==0 &&
                view.ReportedContact(inputs.Depot) is { Kind:Hull.Depot } depot && depot.Seat==seat &&
                depot.BuildTicks==build-d.Tick && (depot.X,depot.Y)==(inputs.LotX,inputs.LotY) &&
                view.ReportedContact(inputs.Builder) is { Kind:Hull.Worker } builder && builder.Seat==seat;
        }

        internal static void VerifyTerminalVolleyHistory(Duel d,RecordedMatch cut,int seat,string mode)
        {
            bool paid=mode!="simultaneous";
            Require(cut.StartTick==0 && cut.EndTick==d.Tick && cut.Staged && cut.InputCount==(paid?5:3),
                "Changed terminal volley starting prefix");
            for(int owner=0;owner<RidgeCapacity.PairedSeats;owner++)
            {
                var ready=cut.Input(owner);
                Require(ready.Tick==0 && ready.Seat==owner && ready.Origin==InputOrigin.Player &&
                    ready.Accepted && ready.Order.Same(Ready),"Missing terminal volley readiness");
            }
            if(paid)
            {
                var approach=cut.Input(2);
                var place=cut.Input(3);
                var depot=Own(d,seat,Hull.Depot);
                Require(approach.Tick==0 && approach.Origin==InputOrigin.Fixture && approach.Accepted &&
                    place.Tick==0 && place.Seat==seat && place.Origin==InputOrigin.Player && place.Accepted &&
                    place.Order.Action==Maneuver.PlaceDepot && (place.Order.X,place.Order.Y)==(depot.X,depot.Y) &&
                    d.View(seat).ReportedContact(place.Order.Unit) is { Kind:Hull.Worker } builder && builder.Seat==seat,
                    "Timed terminal volley cut lost its builder approach or paid placement");
            }
            var stand=cut.Input(cut.InputCount-1);
            Require(stand.Tick==d.Tick && stand.Origin==InputOrigin.Fixture && stand.Accepted,
                "Timed terminal volley cut lost its last-site firing stand");
        }

        private static (int Launch,int Fire) TerminalVolleyImpact(Duel d,TerminalVolleyInputs inputs)
        {
            int seat=inputs.Seat,other=1-seat;
            Order(d,other,Maneuver.Attack,inputs.Shooter,inputs.Home);
            if(inputs.Mode=="simultaneous")
            {
                d.StageReach(inputs.Rival,(inputs.ReplyX,inputs.ReplyY));
                Order(d,seat,Maneuver.Attack,inputs.Rival,inputs.OtherHome);
            }
            int launch=d.Tick+1;
            d.Step();
            Require(d.Winner==RidgeOutcome.Playing && d.View(other).Events.Any(e=>
                e.Tick==launch && e.Phase==RidgeEventPhase.Launch && e.Source==inputs.Shooter),
                "Last-site decision preceded the in-flight strike");
            Until(d,RidgeFlightPath.LongestLife,()=>d.View(seat).Events.Any(e=>
                e.Phase==RidgeEventPhase.Impact && e.Lethal && e.Target==inputs.Home),
                "Last-site strike did not arrive");
            return (launch,d.Tick);
        }

        internal static void TerminalVolley()
        {
            RidgeMap? ground=null;
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                int travel=0;
                foreach(string mode in new[]{"simultaneous","one-short","complete"})
                {
                    string leaf=$"TerminalVolley/seat-{seat}/{mode}";
                    var (d,inputs)=Scenario.Situation.Load<TerminalVolleyInputs>(TerminalVolleyKey(seat,mode),
                        startGameplay:false,openingTerrain:ground);
                    Require(AtTerminalVolleyCut(d,inputs,seat,mode),"Changed terminal volley firing cut");
                    ground??=d.CheckpointTerrain.DepositGround();
                    int build=d.Config.Duration(Hull.Depot),work=TerminalVolleyWork(mode,build),other=1-seat;
                    Require(work==0 || inputs.Travel==travel,"Saved depot lead differs from the actual simultaneous shot");

                    using var gameplay=Scenario.TimedGameplay(d,leaf);
                    var (launch,fire)=TerminalVolleyImpact(d,inputs);
                    if(work==0) travel=fire-launch;
                    Require(fire>launch && fire-launch==travel && (work==0 || fire==work+1),
                        "Terminal volley missed the construction boundary");
                    int expected=work==0 ? RidgeOutcome.Draw : work==build ? RidgeOutcome.Playing : other;
                    Require(d.Winner==expected,$"Wrong last-site decision, seat {seat}, completed ticks {work}, winner {d.Winner}");
                    for(int observer=0;observer<RidgeCapacity.PairedSeats;observer++)
                    {
                        var v=ShelterPacket(d,observer);
                        Require(v.Tick==fire && v.Winner==expected && !v.DeadPosition &&
                            v.Events.Count(e=>e.Tick==fire && e.Phase==RidgeEventPhase.Impact && e.Target==inputs.Home && e.Lethal)==1 &&
                            !v.Units.Any(c=>c.Id==inputs.Home),"Missing terminal impact, stale victim or spurious draw");
                        if(work==0)
                            Require(v.Events.Count(e=>e.Tick==fire && e.Phase==RidgeEventPhase.Impact && e.Target==inputs.OtherHome && e.Lethal)==1,
                                "A simultaneous final blow was lost");
                    }
                    if(work==0)
                    {
                        using var verification=Scenario.TimingVerification();
                        CheckResult(d);
                    }
                    if(work==build)
                    {
                        Order(d,seat,Maneuver.Train,inputs.Depot,(int)Hull.Worker);
                        Require(Actor(d,seat,inputs.Depot).Queued==1,"Surviving producer lost its controls");
                    }
                    else
                    {
                        if(work>0) Require(Own(d,seat,Hull.Depot).BuildTicks==1,"Foundation finished after elimination");
                        Require(!d.Apply(seat,new Directive(Maneuver.Concede)) && d.Winner==expected,
                            "A late command changed a terminal result");
                    }
                    ObserveEnding(leaf,d.View(seat));
                    Console.WriteLine($"PASS Ending {leaf}");
                }
            }
            Console.WriteLine("PASS last volley on both banks: simultaneous draw, one tick short, completed replacement, terminal hits and command lock");
        }
    }
}
