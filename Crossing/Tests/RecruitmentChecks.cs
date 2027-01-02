#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // The same orders are issued by each seat. Existing fixtures place
        // actors at doors and simulate casualties. Only Apply spends money,
        // cancels, shelters, commissions and creates recruitment tickets.
        public static void RecruitmentChecks()
        {
            RecruitmentRoles();
            RecruitmentRules();
            CombinedClaims();
            foreach (int seat in new[] { 0, 1 })
            {
                RecruitmentFloor(seat);
                RecruitmentConversion(seat);
                RecruitmentStudy(seat);
                RecruitmentEscrow(seat);
            }
            Console.WriteLine("PASS both seats: live, housed, full queue and tail, reserve hysteresis, study exclusion, blocked donor, private worker escrow");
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
            Duel Start(int research) => DeployedMatch(Preset((yard, 0), (progression, research),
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
            ObserveTrail("RecruitmentChecks/RecruitmentRules",new { Reopened=Allowed(),
                Tickets=Actor(d,0,home).Jobs.Length, Locked=!RidgeAdvance.CanTrain(study.View(0),Hull.Base,Hull.Heavy) });
        }

        // Two banks of storage for 17 mobiles + 2 sites, shared by three
        // seats. The independent ceilings are 11 and 2, but the sum is 12.
        // Stage only the surplus claims that could predate a policy reduction.
        // All subsequent tickets and dispatches go through the authority.
        internal static void CombinedClaims()
        {
            var profile=RidgeCapacity.Resolve(17,2);
            var roster=new RidgeRoster(MatchFixtures.People(3));
            var map=RidgeMap.Reference.WithScale(RidgeScale.Default.WithProfile(profile));
            Duel Open(int mobile,int sites)
            {
                var rules=profile.Settings(CapacityRules(("capacity",mobile),("siteLimit",sites),
                    ("startAlloy",2000),("progression",0)));
                var game=new Duel(new RidgeDeployment(roster,map,rules));
                CommitRoster(game);
                return game;
            }
            static Directive Tower(Duel game)
            {
                var home=Own(game,0,Hull.Base);
                int worker=Own(game,0,Hull.Worker).Id;
                var p=OpportunityTower(game.View(0),home,worker,null,out _) ??
                    throw new InvalidOperationException("Combined claims require a legal tower lot.");
                return new Directive(Maneuver.PlaceTower,worker,p.X,p.Y);
            }
            static Directive Hire(Duel game)=>new Directive(Maneuver.Train,Own(game,0,Hull.Base).Id,(int)Hull.Worker);

            var crew=Open(11,1);
            crew.CapacityFixture(0,Hull.Tower,1);
            var train=Hire(crew);
            Require(crew.Apply(0,train),"A held site consumed two crew places");
            var v=crew.View(0);
            var ledger=RidgeRecruitment.From(v);
            Require(ledger.MobileLimit==10&&ledger.Occupied==10&&ledger.SiteClaims==2&&ledger.Full&&
                ledger.Check(v.ReportedContact(train.Unit)!,Hull.Worker)==Standby.Capacity&&
                !crew.Apply(0,train)&&crew.View(0).Stock==v.Stock,"A paid crew exceeded the combined share");

            var sites=Open(10,2);
            var build=Tower(sites);
            var hire=Hire(sites);
            Require(sites.Apply(0,hire),"First paid ticket rejected");
            sites.StageExcessTicket(hire.Unit);
            v=sites.View(0);
            ledger=RidgeRecruitment.From(v);
            Require(ledger.SiteLimit==1&&ledger.Occupied==11&&ledger.Queued==2&&
                RidgeSiting.Ready(v,build.Unit,Hull.Tower).Length!=0&&!sites.Apply(0,build)&&sites.View(0).Stock==v.Stock,
                "A dispatch displaced an already paid ticket.");
            Order(sites,0,Maneuver.CancelJob,hire.Unit,v.ReportedContact(hire.Unit)!.Jobs.Last().Id);
            Require(sites.Apply(0,build)&&RidgeRecruitment.From(sites.View(0)).SiteClaims==2,
                "Cancellation did not release exactly one joint place.");

            // Only Solo accepts Admin edits. Do not enable them in a host fixture.
            var solo=CapacityGame(CapacityRules(("capacity",11),("siteLimit",2),("startAlloy",2000)));
            CommitRoster(solo);
            var job=Hire(solo);
            var lot=Tower(solo);
            Require(solo.Apply(0,job)&&solo.Apply(0,job)&&solo.Apply(0,lot),"Missing real prepaid work");
            int held=solo.View(0).Stock;
            Adjust(solo,GridField("capacity"),9);
            Adjust(solo,GridField("siteLimit"),1);
            Adjust(solo,GridField("queueLimit"),1);
            foreach(var game in new[]{solo,Duel.RestoreState(solo.SaveState())})
            {
                v=game.View(0);
                ledger=RidgeRecruitment.From(v);
                Require(ledger.Occupied==11&&ledger.Queued==2&&ledger.MobileLimit==9&&ledger.SiteLimit==1&&
                    ledger.SiteClaims==2&&v.ReportedContact(lot.Unit)!.Placement&&!game.Apply(0,job)&&
                    game.View(0).Stock==held,"Live reductions must keep paid tickets and dispatches through restore");
            }
            ObserveTrail("RecruitmentChecks/CombinedClaims",new { ledger.Occupied, ledger.Queued,
                ledger.MobileLimit, ledger.SiteClaims, ledger.SiteLimit, Stock=v.Stock, Held=held });
            Console.WriteLine("PASS combined crew/site claims and retained Solo paid work");
        }

        // Start with a completed depot on a legal lot so only the orders
        // under test can change the opening balance.
        private static int RecruitmentDepot(Duel game, int seat, int worker)
        {
            var lot = LotPoint(game, seat, worker, Hull.Depot, 0);
            return game.StageLandmarkActor(seat, Hull.Depot, lot.X, lot.Y);
        }

        internal sealed record RecruitmentFloorOutputs();

        private static void RecruitmentFloor(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "recruitment-floor-0",
                1 => "recruitment-floor-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<RecruitmentFloorOutputs>(__preparedRecipe, startGameplay:false);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            int home=Own(d,seat,Hull.Base).Id, worker=Own(d,seat,Hull.Worker).Id;
            int yard=RecruitmentDepot(d,seat,worker);
            Contact Hq() => Actor(d,seat,home);
            Contact Yard() => Actor(d,seat,yard);
            RidgeRecruitment Roster() => RidgeRecruitment.From(d.View(seat));
            d.StageDoor(home,worker);
            int startTick=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,$"RecruitmentChecks/RecruitmentFloor/{seat}");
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
            ObserveTrail($"RecruitmentChecks/RecruitmentFloor/{seat}",
                new { Seat=seat, Housed=Roster().Housed, Strength=Roster().Strength(Hull.Worker),
                    Paid=Yard().Jobs.Single().Alloy, Queued=Yard().Queued, Stock=d.View(seat).Stock, StartTick=startTick, EndTick=d.Tick });
        }

        private static void RecruitmentConversion(int seat)
        {
            int capacity=GridField("capacity");
            var setup=Preset((GridField("startAlloy"),0),(capacity,RidgeConfig.Setting(capacity).Min),
                (GridField("startingWorkers"),1),(GridField("fog"),0));
            var d=DeployedMatch(setup);
            int home=Own(d,seat,Hull.Base).Id, worker=Own(d,seat,Hull.Worker).Id;
            // The last-worker control starts with zero stock and two producers.
            var lot=ScaleLot(d,Hull.Depot,RidgeSite.Access,seat:seat);
            int yard=d.StageLandmarkActor(seat,Hull.Depot,lot.X,lot.Y);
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
            ObserveTrail($"RecruitmentChecks/RecruitmentConversion/{seat}",
                new { Seat=seat, Occupied=RidgeRecruitment.From(d.View(seat)).Occupied, Full=full,
                    DonorRestored=same(), Queued=Actor(d,seat,home).Queued, Stock=d.View(seat).Stock });
        }

        private static void RecruitmentStudy(int seat)
        {
            var d=DeployedMatch(Preset((GridField("startAlloy"),500),(GridField("startRare"),50),
                (GridField("doctrine.requiredAlloy"),0),(GridField("doctrine.requiredRare"),0)));
            int lab=RecruitmentDepot(d,seat,Own(d,seat,Hull.Worker).Id), home=Own(d,seat,Hull.Base).Id;
            var begin=new Directive(Maneuver.Research,lab,1);
            var train=new Directive(Maneuver.Train,lab,(int)Hull.Worker);
            Require(d.Apply(seat,train) && !d.Apply(seat,begin),"Research displaced paid recruitment");
            Order(d,seat,Maneuver.CancelJob,lab,Actor(d,seat,lab).Jobs.Single().Id);
            Require(d.Apply(seat,begin) && !d.Apply(seat,train),"Idle study accepted a new recruit");
            var v=ShelterPacket(d,seat);
            var roster=RidgeRecruitment.From(v);
            bool studyHeld=roster.Check(Actor(d,seat,lab),Hull.Worker)==Standby.Study;
            Require(studyHeld &&
                roster.Check(Actor(d,seat,home),Hull.Worker)==Standby.Ready &&
                roster.Check(Actor(d,seat,home),Hull.Heavy)==Standby.Research,
                "Local study or siege prerequisite disagreed with preview");
            Order(d,seat,Maneuver.CancelResearch,lab);
            Require(d.Apply(seat,train) && d.View(seat).Stock==470,"Study cancellation did not reopen the depot");
            ObserveTrail($"RecruitmentChecks/RecruitmentStudy/{seat}",
                new { Seat=seat, Queued=Actor(d,seat,lab).Queued, Stock=d.View(seat).Stock,
                    StudyHeld=studyHeld });
        }

        private static void RecruitmentEscrow(int seat)
        {
            var cfg=Preset((GridField("startAlloy"),260),(GridField("fog"),0),
                (GridField("packCost"),8),(GridField("packTicks"),6),(GridField("magazine"),4));
            // Use a surveyed district with room for a separate plant on
            // both seats. The keyboard order needs an actual offered site.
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
            var actor=field.ReportedContact(worker)!;
            Require(RidgeBridgePermit.Preview(field,span).SuggestedLanding(actor,out int y,out int farY),
                "No escrow crossing");
            int end=RidgeBridgePermit.EndOf(field.Layout,span,actor.X,actor.Y,y,farY);
            var landing=(from side in new[]{end,1-end}
                         from i in Enumerable.Range(0,RidgeBridgePermit.BridgeFaces)
                         let face=RidgeBridgePermit.BridgeFace(field.Layout,span,side,y,farY,Hull.Worker,i)
                         where d.OpenForStage(worker,face.X,face.Y) &&
                             RidgeConvoy.Fits(field.Layout,Hull.Worker,face.X,face.Y)
                         select face).First();
            var build=RidgeBridgePermit.Place(field.Layout,worker,span,y,farY);
            d.StageReach(worker,landing);
            int escrowTick=d.Tick;
            using (Scenario.TimedGameplay(d,$"RecruitmentChecks/RecruitmentEscrow/{seat}/reservation"))
            {
                var ready=d.View(seat);
                var hq=Own(d,seat,Hull.Base);
                Require(!d.Apply(seat,new Directive(Maneuver.SiteWorks,worker,hq.X,hq.Y)) &&
                    !d.View(seat).HomeWorks.Pending,"Occupied plant site took a reservation");
                Held(0,260);
                Require(CampusReport.TryDestination(ready,worker,false,out int x,out int plantY) &&
                    CampusReport.Preview(ready,worker,x,plantY)=="",$"No independent plant on {map.Code}, seat {seat}");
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
                // A changed far anchor must leave the paid reservation intact.
                var shifted=new Directive(Maneuver.SiteBridge,worker,span,y,flags:OrderFlags.Exact,
                    x2:build.X2+1,y2:farY);
                Require(!RidgeBridgePermit.Allows(report,shifted) && !d.Apply(seat,shifted) &&
                    d.View(seat).HomeWorks.Pending,"Invalid anchor replaced a live plant reservation");
                Held(260,0);
                Require(RidgeBridgePermit.Allows(report,build),"Exact bridge preview lost the worker's escrow");
                Scenario.Order(d,seat,build);
                Held(150,110);
                Require(!d.View(seat).HomeWorks.Pending,"Bridge retained an independent plant claim");
                Order(d,seat,Maneuver.Stop,worker);
                Held(0,260);
            }
            int reservationTicks=d.Tick-escrowTick;

            d=DeployedMatch(cfg);
            worker=Own(d,seat,Hull.Worker).Id;
            // This checks a paid pack at pickup. The separate interrupted
            // run needs an open retreat away from HQ. Any legal working face with
            // a clear courier lane to the Heavy serves this transaction.
            int gun=d.EmptyGun(seat,worker);
            int packTick=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,$"RecruitmentChecks/RecruitmentEscrow/{seat}/ammunition");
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
            ObserveTrail($"RecruitmentChecks/RecruitmentEscrow/{seat}",
                new { Seat=seat, ReservationTicks=reservationTicks, PackTicks=d.Tick-packTick,
                    Stock=d.View(seat).Stock, OwnerPaid=Packet(seat).PaidAlloy, RivalPaid=Packet(1-seat).PaidAlloy });
        }
    }
}
