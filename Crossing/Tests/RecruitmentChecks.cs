#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // The same orders are issued from each bank. Existing fixtures place
        // actors at doors and simulate casualties. Only Apply spends money,
        // cancels, shelters, commissions and creates recruitment tickets.
        public static void RecruitmentChecks()
        {
            RecruitmentRoles();
            RecruitmentRules();
            foreach (int seat in new[] { 0, 1 })
            {
                RecruitmentFloor(seat);
                RecruitmentConversion(seat);
                RecruitmentStudy(seat);
                RecruitmentEscrow(seat);
            }
            Console.WriteLine("PASS both banks: live, housed, full queue and tail, reserve hysteresis, study exclusion, blocked donor, private worker escrow");
        }

        // Independent menus by site. Check the entire byte domain so an
        // unknown role cannot alias a valid bit after a shift. Review these
        // expectations when adding a hull or changing its production rights.
        private static void RecruitmentRoles()
        {
            static bool Offers(Hull site, Hull kind) => site switch
            {
                Hull.Base => kind is Hull.Worker or Hull.Scout or Hull.Patrol or Hull.Heavy or Hull.Thimble,
                Hull.Depot => Offers(Hull.Base, kind) ||
                    kind is Hull.Sluice or Hull.Sifter or Hull.Parasol or Hull.Shuttle or Hull.Eccentric,
                Hull.Dock => kind is Hull.Skimmer or Hull.Cutter or Hull.Ferry,
                Hull.Hall => kind is Hull.Cradle or Hull.Ward or Hull.Bailiff,
                Hull.Substation => kind == Hull.Procession,
                Hull.Workshop => kind is Hull.Thimble or Hull.Sifter or Hull.Parasol or Hull.Shuttle or Hull.Eccentric,
                Hull.Crane => kind == Hull.Mover,
                _ => false
            };

            for (int i = 0; i <= byte.MaxValue; ++i)
            {
                var role = (Hull)i;
                bool trainer = false, recruit = false;
                for (int j = 0; j <= byte.MaxValue; ++j)
                {
                    var product = (Hull)j;
                    bool expected = Offers(role, product);
                    if (RidgeEconomy.CanTrain(role, product) != expected ||
                        RidgeDesigns.CanProduce(role, product) != (expected && product > Hull.Ferry))
                        Require(false, $"Unexpected training rights for {role} and {product}");
                    trainer |= expected;
                    recruit |= Offers(product, role);
                }
                bool armed = role is Hull.Base or Hull.Tower or Hull.Patrol or Hull.Heavy or
                    Hull.Lead or Hull.Cutter or Hull.Eccentric;
                Require(RidgeStanding.Armed(role) == armed && RidgeStanding.Recruit(role) == recruit &&
                    RidgeStanding.Producer(role) == Offers(role, Hull.Worker) && RidgeEconomy.Trainer(role) == trainer,
                    $"Unexpected standing or training role for {role}");

                // Every recruit and the untrainable lead can move. Mobile
                // rejects unknown hulls, but Large is a total predicate.
                bool? mobile;
                try { mobile = RidgeStats.Mobile(role); }
                catch (ArgumentOutOfRangeException error) when (error.ParamName == "k") { mobile = null; }
                bool? expectedMobile = Enum.IsDefined(role) ? recruit || role == Hull.Lead : null;
                Require(mobile == expectedMobile && RidgeConvoy.Large(role) == (recruit && role > Hull.Ferry),
                    $"Unexpected movement or convoy eligibility for {role}");
            }
        }

        // Progression is fixed at setup. A live yard restriction changes
        // the next order, even on the same tick, without revoking a paid one.
        private static void RecruitmentRules()
        {
            int yard = GridField("heavyYard"), progression = GridField("progression");
            Duel Start(int research) => Match(Preset((yard, 0), (progression, research),
                (GridField("startAlloy"), 500), (GridField("startRare"), 100)), solo:true);
            var study = Start(1);
            var locked = new Directive(Maneuver.Train, Own(study, 0, Hull.Base).Id, (int)Hull.Heavy);
            Require(!RidgeAdvance.CanTrain(study.View(0), Hull.Base, Hull.Heavy) && !study.Apply(0, locked),
                "HQ bypassed siege research");

            var d = Start(0);
            d.Step(); // Admin edits open after the first simulation tick.
            Require(!d.Apply(0, new Directive(Maneuver.Tune, progression, 1, d.ConfigRevision)),
                "Progression changed after setup");
            int home = Own(d, 0, Hull.Base).Id;
            var order = new Directive(Maneuver.Train, home, (int)Hull.Heavy);
            bool Allowed() => RidgeAdvance.CanTrain(d.View(0), Hull.Base, Hull.Heavy);
            Require(Allowed() && !d.Apply(1, order) && d.Apply(0, order), "Unrestricted heavy training or ownership");
            int ticket = Actor(d, 0, home).Jobs.Single().Id;
            Adjust(d, yard, 1);
            Require(!Allowed() && RidgeAdvance.CanTrain(d.View(0), Hull.Depot, Hull.Heavy) && !d.Apply(0, order) &&
                Actor(d, 0, home).Jobs.Single().Id == ticket, "Depot restriction missed or revoked a heavy");
            Adjust(d, yard, 0);
            Require(Allowed() && d.Apply(0, order) && !RidgeAdvance.CanTrain(study.View(0), Hull.Base, Hull.Heavy),
                "HQ did not reopen or shared progression across matches");
        }

        private static void RecruitmentFloor(int seat)
        {
            var setup = Preset((GridField("startAlloy"),500), (GridField("capacity"),12),
                (GridField("queueLimit"),2));
            var d = Match(setup,solo:true);
            int yard=d.ExtraWorks(seat), home=Own(d,seat,Hull.Base).Id;
            int worker=Own(d,seat,Hull.Worker).Id;
            Contact Hq() => Actor(d,seat,home);
            Contact Yard() => Actor(d,seat,yard);
            RidgeRecruitment Roster() => RidgeRecruitment.From(d.View(seat));
            d.StageDoor(home,worker);
            Order(d,seat,Maneuver.Shelter,worker,home);
            Require(Roster().Mobile==9 && Roster().Housed==0, "Boarding counted twice");
            Until(d,4*Rate,()=>d.View(seat).Residents.Length==1,"Crew never reached shelter");
            Require(Roster().Mobile==8 && Roster().Live==9 && Roster().LiveWorkers==5,
                "Shelter removed a worker from capacity");

            // The second paid item keeps the other works from retraining it.
            Order(d,seat,Maneuver.Train,home,(int)Hull.Patrol);
            Order(d,seat,Maneuver.Train,home,(int)Hull.Worker);
            Order(d,seat,Maneuver.Maintain,yard,(int)Hull.Worker,6);
            d.Step();
            var before=Roster();
            Require(before.Strength(Hull.Worker)==6 && before.Queued==2 && before.Occupied==11 &&
                Yard().Standby==Standby.Enough && before.Check(Hq(),Hull.Scout)==Standby.Capacity &&
                before.Check(Yard(),Hull.Scout)==Standby.Ready && d.View(seat).Stock==400,
                "Paid tail, queue limit or replacement floor");
            Order(d,seat,Maneuver.Train,yard,(int)Hull.Scout);
            var stale=new Directive(Maneuver.Train,yard,(int)Hull.Worker);
            Require(before.Occupied==11 && Roster().Full && Roster().Occupied==12 &&
                Roster().Check(Yard(),Hull.Worker)==Standby.Capacity &&
                !d.Apply(seat,stale) && d.View(seat).Stock==355,"Last slot sold twice in one tick");

            int workerTicket=Hq().Jobs[1].Id, scoutTicket=Yard().Jobs.Single().Id;
            Adjust(d,GridField("capacity"),9);
            Adjust(d,GridField("costPercent"),200);
            Order(d,seat,Maneuver.CancelJob,home,workerTicket);
            Order(d,seat,Maneuver.CancelJob,yard,scoutTicket);
            Order(d,seat,Maneuver.Reserve,0,380,100);
            Advance(d,Rate);
            Require(Yard().Standby==Standby.Capacity && Hq().Jobs.Single().Alloy==70 &&
                Roster().Occupied==10 && d.View(seat).Stock==430,"Changed cap destroyed a job or repriced a refund");
            Adjust(d,GridField("capacity"),11);
            Advance(d,Rate);
            Require(Yard().Standby==Standby.Budget && Yard().Queued==0 && d.View(seat).Stock==430,
                "Automatic order crossed protected stock");
            Order(d,seat,Maneuver.Reserve,0,370,100);
            Advance(d,Rate);
            Require(Yard().Jobs.Single().Alloy==60 && d.View(seat).Stock==370 &&
                Roster().Strength(Hull.Worker)==6,"Exact floor, unrelated rare reserve or repeated debit");
            Order(d,seat,Maneuver.Reserve,0,500,500);
            Advance(d,Rate);
            Require(Yard().Queued==1 && Yard().Standby==Standby.Enough && d.View(seat).Stock==370,
                "Raising reserves revoked or recharged a paid job");
        }

        private static void RecruitmentConversion(int seat)
        {
            int capacity=GridField("capacity");
            var setup=Preset((GridField("startAlloy"),0),(capacity,RidgeConfig.Setting(capacity).Min),
                (GridField("startingWorkers"),1),(GridField("fog"),0));
            var d=Match(setup);
            int home=Own(d,seat,Hull.Base).Id, yard=d.ExtraWorks(seat);
            int worker=Own(d,seat,Hull.Worker).Id;
            int guard=Own(d,seat,Hull.Patrol).Id;
            d.StageDoor(home,worker);
            Order(d,seat,Maneuver.Shelter,worker,home);
            Until(d,4*Rate,()=>d.View(seat).Residents.Length==1,"Expected a housed last worker");
            var convert=new Directive(Maneuver.Train,yard,(int)Hull.Worker,guard);
            Require(RidgeEconomy.RetrainId(ShelterPacket(d,seat))<0 && !d.Apply(seat,convert),
                "Converted a guard while a housed worker survived");
            Order(d,seat,Maneuver.Evacuate,home,worker);
            Until(d,Rate,()=>d.View(seat).Residents.Length==0,"Worker never exited");
            d.StrikeSite(worker);
            d.Step();

            // Only combatants can block the actual doors here. Adding even
            // one staged worker would disable the last-worker conversion.
            var plugs=d.PlugDoors(home, guardsOnly:true);
            int occupied=1+setup.StartingGuards+plugs.Length;
            int full=setup.Capacity;
            var host=new RidgeSite(Actor(d,seat,home));
            for(int i=0;i<RidgeLayout.BerthCount && occupied<full;i++)
            {
                var p=host.Muster(i);
                if(!d.OpenProjectStand(Hull.Patrol,p.X,p.Y)) continue;
                d.StageLandmarkActor(seat,Hull.Patrol,p.X,p.Y);
                occupied++;
            }
            Require(occupied==full,"Insufficient legal reserve berths at the last-worker HQ");
            var v=ShelterPacket(d,seat);
            var roster=RidgeRecruitment.From(v);
            var shop=v.Units.Single(c=>c.Id==home);
            int chosen=v.Units.First(c=>c.Seat==seat && c.Kind==Hull.Patrol && c.Id!=guard).Id;
            var same=d.TrackDonor(chosen);
            Require(roster.LiveWorkers==0 && roster.Occupied==full && roster.Full && roster.RetrainId==guard &&
                roster.Check(shop,Hull.Worker)==Standby.Capacity &&
                roster.Check(shop,Hull.Worker,true)==Standby.Ready &&
                !d.Apply(seat,new Directive(Maneuver.Train,home,(int)Hull.Worker,Own(d,1-seat,Hull.Patrol).Id)),
                "Emergency conversion eligibility or wrong owner");
            Order(d,seat,Maneuver.Train,home,(int)Hull.Worker,chosen);
            var ticket=Actor(d,seat,home).Jobs.Single();
            Require(ticket.DonorId==chosen && !same() && ticket.Alloy==0 && ticket.Rare==0 &&
                RidgeRecruitment.From(ShelterPacket(d,seat)).Occupied==full,"Donor transfer released a place");
            Order(d,seat,Maneuver.CancelJob,home,ticket.Id);
            d.Step();
            var blocked=ShelterPacket(d,seat);
            var pending=RidgeRecruitment.From(blocked);
            Require(Actor(d,seat,home).State==Work.Blocked && pending.Occupied==full &&
                pending.RetrainId<0 && !d.Apply(seat,convert) && !same() &&
                !ShelterPacket(d,1-seat).Units.Single(c=>c.Id==home).Jobs.Any(),
                "A blocked return released a slot, disclosed a job or allowed a second conversion");
            d.StrikeSite(plugs[0]);
            d.Step();
            Require(same() && Actor(d,seat,home).Queued==0 && d.View(seat).Stock==0 &&
                RidgeRecruitment.From(ShelterPacket(d,seat)).Occupied==full-1,"Reopening lost or cloned a crew");
        }

        private static void RecruitmentStudy(int seat)
        {
            var d=Match(Preset((GridField("startAlloy"),500),(GridField("startRare"),50),
                (GridField("doctrine.requiredAlloy"),0),(GridField("doctrine.requiredRare"),0)));
            int lab=d.ExtraWorks(seat), home=Own(d,seat,Hull.Base).Id;
            var begin=new Directive(Maneuver.Research,lab,1);
            var train=new Directive(Maneuver.Train,lab,(int)Hull.Worker);
            Require(d.Apply(seat,train) && !d.Apply(seat,begin),"Research displaced paid recruitment");
            Order(d,seat,Maneuver.CancelJob,lab,Actor(d,seat,lab).Jobs.Single().Id);
            Require(d.Apply(seat,begin) && !d.Apply(seat,train),"Idle study accepted a new recruit");
            var v=ShelterPacket(d,seat);
            var roster=RidgeRecruitment.From(v);
            Require(roster.Check(Actor(d,seat,lab),Hull.Worker)==Standby.Study &&
                roster.Check(Actor(d,seat,home),Hull.Worker)==Standby.Ready &&
                roster.Check(Actor(d,seat,home),Hull.Heavy)==Standby.Research,
                "Local study or siege prerequisite disagreed with preview");
            Order(d,seat,Maneuver.CancelResearch,lab);
            Require(d.Apply(seat,train) && d.View(seat).Stock==470,"Study cancellation did not reopen the depot");
        }

        private static void RecruitmentEscrow(int seat)
        {
            var cfg=Preset((GridField("startAlloy"),260),(GridField("fog"),0),
                (GridField("packCost"),8),(GridField("packTicks"),6),(GridField("magazine"),4));
            // Use a surveyed district with room for a separate plant on
            // both banks. The keyboard order needs an actual offered site.
            var map=RidgeMap.Generate(119,true);
            var d=Scenario.Open(Arena.Ridge,seat==0?Side.Custodians:Side.FarShore,Side.Custodians,cfg,false,map);
            Order(d,0,Maneuver.Commit,1);
            Order(d,1,Maneuver.Commit,1);
            int worker=Own(d,seat,Hull.Worker).Id;
            Contact Packet(int owner) => ShelterPacket(d,owner).Units.Single(c=>c.Id==worker);
            void Held(int held,int stock)
            {
                var own=Packet(seat);
                var rival=Packet(1-seat);
                Require(own.PaidAlloy==held && own.PaidRare==0 && d.View(seat).Stock==stock &&
                    rival.PaidAlloy==0 && rival.PaidRare==0,"Incorrect private worker reservation");
            }
            // Start at a legal field landing. Nothing may move or release
            // the worker between the paid plant order and the request to
            // replace it with an unbuilt deck using its existing escrow.
            var field=d.View(seat);
            int span=RidgeBridgePermit.NextSpan(field);
            Require(span>=0,"No field bridge slot");
            Require(field.Layout.TryBridgeSite(span,field.Layout.MainY,out int y),"No escrow crossing");
            var landing=RidgeBridgePermit.BridgeFace(field.Layout,span,field.BankOf(seat),y,y,Hull.Worker,0);
            d.StageReach(worker,landing);
            var ready=d.View(seat);
            var hq=Own(d,seat,Hull.Base);
            Require(!d.Apply(seat,new Directive(Maneuver.SiteWorks,worker,hq.X,hq.Y)) &&
                !d.View(seat).HomeWorks.Pending,"Occupied plant site took a reservation");
            Held(0,260);
            Require(CampusReport.TryDestination(ready,worker,false,out int x,out int plantY) &&
                CampusReport.Preview(ready,worker,x,plantY)=="",$"No independent plant on {map.Code}, bank {seat}");
            Order(d,seat,Maneuver.Found,worker,(int)WorksAction.TravelOrBuild);
            var claim=d.View(seat).HomeWorks;
            Require(claim.Pending && claim.Builder==worker && (claim.TargetX,claim.TargetY)==(x,plantY),
                "Worker did not reserve the offered plant");
            Held(260,0);
            // A quote alone neither claims a wreck nor releases a reservation.
            var report=ShelterPacket(d,seat);
            var roster=RidgeRecruitment.From(report);
            var chassis=new Wreck { Kind=Hull.Patrol, Reusable=true };
            var other=report.Units.First(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Id!=worker);
            Require(roster.CheckCapture(Packet(seat),chassis)==Standby.Ready &&
                roster.CheckCapture(other,chassis)==Standby.Budget &&
                RidgeRecruitment.From(ShelterPacket(d,1-seat)).CheckCapture(Packet(seat),chassis)==Standby.NoWork,
                "Capture preview borrowed another worker's escrow or accepted another seat's worker");
            Held(260,0);
            Order(d,seat,Maneuver.SiteBridge,worker,span,y);
            Held(150,110);
            Require(!d.View(seat).HomeWorks.Pending,"Bridge retained an independent plant claim");
            Order(d,seat,Maneuver.Stop,worker);
            Held(0,260);

            d=Match(cfg);
            worker=Own(d,seat,Hull.Worker).Id;
            // This checks a paid pack at pickup. The separate interrupted
            // run needs an open retreat away from HQ. Any legal working face with
            // a clear courier lane to the Heavy serves this transaction.
            int gun=d.EmptyGun(seat,worker);
            Order(d,seat,Maneuver.Resupply,worker,gun);
            Held(8,252);
            Order(d,seat,Maneuver.Stop,worker);
            Held(0,260);
            Order(d,seat,Maneuver.Resupply,worker,gun);
            Advance(d,6);
            Require(Packet(seat).AmmoPack==4,"Paid ammunition did not become physical");
            Held(0,252);
            Order(d,seat,Maneuver.Stop,worker);
            Held(0,252);
        }
    }
}
