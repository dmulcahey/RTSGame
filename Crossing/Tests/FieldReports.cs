#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Full Watch and the west seat share a numeric index. Their access to
        // unit details, residents and orders must never become interchangeable.
        internal sealed record FieldReportsOutputs();

        public static void FieldReports()
        {
            var (d,values)=Scenario.Situation.LoadTimeline<FieldReportsOutputs>("field-reports",startGameplay:false);
            using var __assertions=Scenario.Situation.PreparationAssertions("field-reports");
            Scenario.Audience(d);
            const string residents="ResidentsAndPaidTicket";
            using (Scenario.TimedGameplay(d,residents))
            {
                int[] crew=new int[2], post=new int[2];
                for(int seat=0;seat<2;seat++)
                {
                    post[seat]=Own(d,seat,Hull.Base).Id;
                    crew[seat]=Own(d,seat,Hull.Worker).Id;
                    d.StageDoor(post[seat],crew[seat],loaded:true);
                    Order(d,seat,Maneuver.HoldPost,post[seat],1);
                    Order(d,seat,Maneuver.Shelter,crew[seat],post[seat]);
                }
                var lens=new RidgeWatch.Lens();
                var full=lens.Read(d,RidgeWatch.All);
                Require(full.IsAllSeatsObserver && full.Units.All(full.Reports),"Missing full observer rights");
                foreach(int index in new[]{0,1})
                {
                    var rider=full.Units.Single(c=>c.Id==crew[index]);
                    Require(rider.BoardingId==post[index] && rider.Cargo>0,"Observer lost reporting bank");
                    var rival=lens.Read(d,1-index);
                    var visible=rival.Units.Single(c=>c.Id==rider.Id);
                    Require(!rival.IsAllSeatsObserver && !rival.Reports(visible) && visible.Cargo==0 &&
                        visible.BoardingId==0 && visible.Detail.Target==0,"Exposed private passenger information");
                }
                var a=SeatPacket(d.View(0));
                var b=SeatPacket(d.View(1));
                bool refused=false;
                try { SeatPacket(full); } catch(InvalidDataException) { refused=true; }
                Require(refused,"Serialized omniscient report");
                for(int step=0;step<200 && d.View(0).Residents.Length+d.View(1).Residents.Length<2;step++) d.Step();
                full=lens.Read(d,RidgeWatch.All);
                Require(full.Residents.Length==2,"Full Watch must show both residents");
                // Full has both guest rows, but only its ledger owner's crew.
                var claims=new RidgeSeatOverview(full).Roster;
                var query=new RuleQuery(full);
                Require(claims.Housed==1 && claims.LiveWorkers==d.Config.StartingWorkers &&
                    query.HasResident(post[0]) && !query.HasResident(post[1]) && query.Sheltered(Hull.Worker),
                    "Full Watch charged a foreign resident to the ledger owner");
                foreach(int index in new[]{1,0,1,0})
                {
                    var seat=lens.Read(d,index);
                    Require(seat.Residents.Length==1 && seat.Residents[0].Id==crew[index] &&
                        seat.Residents[0].Host==post[index] && !seat.IsAllSeatsObserver,"Wrong passenger after perspective switch");
                    Require(!SeatPacket(seat).SequenceEqual(index==0?a:b),"Admission did not change the packet");
                    Require(lens.Read(d,RidgeWatch.All).Residents.Length==2,"Observer did not recover both post records");
                }

                // A paid ticket occupies a slot while its body is still pending.
                d.StartWatchActivity();
                Order(d,0,Maneuver.Train,post[0],(int)Hull.Worker);
                d.Step();
                var population=d.WatchPopulation;
                CheckPopulation(d,population);
                var paid=population.Seats[0];
                Require(paid.Housed==1 && paid.Queued==1 && paid.Buildings==1 &&
                    population.Housed==2 && population.Queued==1 && population.Live==population.Opening &&
                    Actor(d,0,post[0]).Jobs.Single().Kind==Hull.Worker,
                    "A guest or paid ticket changed the on-map population");
                foreach(int pov in new[]{RidgeWatch.All,0,1})
                {
                    var report=lens.Read(d,pov);
                    var row=RidgeRecruitment.From(report);
                    int jobs=pov==1 ? 0 : 1;
                    Require(row.Housed==1 && row.Mobile==population.Seats[report.Seat].Mobile &&
                        row.Live==row.Mobile+1 && row.Queued==jobs && row.Occupied==row.Live+jobs,
                        "A perspective switch changed a paid or housed seat claim");
                }
                Order(d,0,Maneuver.Evacuate,post[0],crew[0]);
                Until(d,4*Rate,()=>d.View(0).Residents.Length==0,"Missing resident return");
                full=lens.Read(d,RidgeWatch.All);
                Require(full.Residents.Length==1 && full.Residents[0].Host==post[1] &&
                    !new RuleQuery(full).Sheltered(Hull.Worker) && RidgeRecruitment.From(full).Housed==0 &&
                    RidgeRecruitment.From(lens.Read(d,1)).Housed==1,
                    "The rival's remaining guest satisfied the owner's shelter query");
                Require(Actor(d,0,crew[0]).Cargo>0 && !new RuleQuery(full).HasResident(post[1]),
                    "Evacuation lost the original crew or admitted the rival's shelter");
                Scenario.ObserveOutcome(residents,new { WestCrew=crew[0], EastCrew=crew[1], WestPost=post[0], EastPost=post[1],
                    population.Housed, population.Queued, RemainingHost=full.Residents[0].Host, d.Tick },
                    "RIDGE_ROLES.DuelChecks.FieldReports");
            }

            // The issuing seat never gains access to the opposite faction's
            // training line. Nor may an untrusted byte enter any role lookup.
            var board=RidgeMap.Generate(68231,false);
            var battle=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                Preset((GridField("worksEnabled"),0),(GridField("fog"),0)),false,board);
            Require(battle.Apply(0,Ready) && battle.Apply(1,Ready),"Deployment failed");
            battle.Step();
            for(int seat=0;seat<2;seat++)
            {
                var view=battle.View(seat);
                var hq=Own(battle,seat,Hull.Base);
                var worker=Own(battle,seat,Hull.Worker);
                var before=SeatPacket(view);
                foreach(var design in RidgeDesigns.All)
                {
                    if(design.Side==view.Own) continue;
                    if(RidgeDesigns.Building(design.Kind))
                    {
                        var action=RidgeSiting.Action(design.Kind);
                        Require(RidgeSiting.Kind(action)==design.Kind &&
                            RidgeSiting.Ready(view,worker.Id,design.Kind)!="" &&
                            !battle.Apply(seat,new Directive(action,worker.Id,worker.X,worker.Y)),"Foreign site");
                    }
                    Require(!battle.Apply(seat,new Directive(Maneuver.Train,hq.Id,(int)design.Kind)),"Foreign product");
                }
                foreach(var invalid in new[]{-1,0,256,int.MaxValue,int.MinValue})
                    Require(!battle.Apply(seat,new Directive(Maneuver.Operate,worker.Id,invalid,0)),"Unknown assignment");
                Require(!battle.Apply(seat,new Directive(Maneuver.Train,hq.Id,255)) &&
                    before.SequenceEqual(SeatPacket(battle.View(seat))),"Rejected order changed public state");
                var contact=view.Units.Single(c=>c.Id==worker.Id);
                void Refuse(FieldDetail detail)
                {
                    contact.Detail=detail;
                    try { SeatPacket(view); } catch(InvalidDataException) { return; }
                    throw new InvalidOperationException("Invalid specialist packet accepted");
                }
                Refuse(new FieldDetail{Mode=(FieldOp)255});
                Refuse(new FieldDetail{Total=10,Left=11});
                Refuse(new FieldDetail{Charge=-1});
                Refuse(new FieldDetail{Target=-1});
                Refuse(new FieldDetail{OriginY=int.MaxValue});
                Refuse(new FieldDetail{Payload=Hull.Crane});
                contact.Detail=default;
                var enemy=Own(battle,1-seat,Hull.Base);
                var rival=view.Units.Single(c=>c.Id==enemy.Id);
                rival.Detail=new FieldDetail { Target=99, Charge=111, Left=4, Total=8,
                    Load=123, Deployed=true, Returning=true, Mode=FieldOp.Recover };
                Require(before.SequenceEqual(SeatPacket(view)),"Reserve or private assignment disclosed");
                Scenario.ObserveOutcome($"ForeignOrders/seat-{seat}",new { Seat=seat, Faction=view.Own.ToString(),
                    Base=hq.Id, Worker=worker.Id, battle.Tick },
                    "RIDGE_ROLES.DuelChecks.FieldReports");
            }
            Console.WriteLine($"PASS {NetworkChecks.WireLabel} Full Watch, both resident lists, two filtered reports, malformed assignments and foreign builds");
        }
    }
}
