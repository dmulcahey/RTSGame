#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Use the genuine owner packets and checkpoint. Change just one active
        // ticket number, leaving the full price, stage and other producer intact.
        private static void TicketScope(Duel game,int seat,int site)
        {
            int rival=1-seat;
            int home=Own(game,seat,Hull.Base).Id, other=Own(game,rival,Hull.Base).Id;
            Order(game,seat,Maneuver.Train,home,(int)Hull.Worker);
            Order(game,rival,Maneuver.Train,other,(int)Hull.Worker);
            var view=game.View(seat);
            var frame=SeatPacket(view,out var packet,preparedSurvey:view.Layout.Survey);
            var job=packet.Units.Single(u=>u.Id==home).Jobs.Single();
            var existing=packet.Units.Single(u=>u.Id==site).Jobs.First();
            var saved=game.SaveState();
            var restored=Duel.RestoreState(saved,game.Scale);
            Require(existing.Id!=job.Id && Actor(restored,seat,home).Jobs.Single().Equals(job) &&
                Actor(restored,seat,site).Jobs.First().Equals(existing) &&
                Actor(restored,rival,other).Jobs.Single().Id==existing.Id,
                "Different seats must be able to issue the same private ticket number");
            byte[] Change(byte[] input,bool wire,int replacement)
            {
                using var row=new MemoryStream();
                using var w=new BinaryWriter(row);
                w.Write(job.Id);
                if(wire)
                {
                    w.Write((byte)job.Kind); w.Write(job.Duration); w.Write(job.DeployTicks);
                    w.Write(job.Alloy); w.Write(job.Rare); w.Write(job.DonorId); w.Write(job.Returning);
                }
                else
                {
                    w.Write((int)job.Kind); w.Write(job.Duration); w.Write(job.Alloy);
                    w.Write(job.Rare); w.Write(job.DeployTicks); w.Write(false); // no donor
                }
                var probe=(byte[])input.Clone();
                var find=row.ToArray();
                int offset=probe.AsSpan().IndexOf(find);
                Require(offset>=0 && offset==probe.AsSpan().LastIndexOf(find),"Ambiguous paid ticket field");
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(probe.AsSpan(offset),replacement);
                return probe;
            }
            bool Refused(Action read)
            {
                try { read(); }
                catch(InvalidDataException) { return true; }
                return false;
            }
            bool duplicate=Refused(()=>Duel.RestoreState(Change(saved,false,existing.Id),game.Scale));
            bool unissued=Refused(()=>Duel.RestoreState(Change(saved,false,checked(job.Id+1)),game.Scale));
            using var bytes=new MemoryStream(Change(frame,true,existing.Id),false);
            using var r=new BinaryReader(bytes);
            Require(r.ReadByte()==DuelWire.Playing,"Wrong ticket packet");
            bool wire=Refused(()=>DuelWire.ReadView(r,null,view.Layout.Scale,view.Layout.Survey));
            Require(duplicate && unissued && wire,
                $"Paid ticket rejection, duplicate checkpoint {duplicate}, unissued {unissued}, duplicate report {wire}");
        }

        // A paid order is identified independently from the slot it now occupies.
        private static void JobClaims()
        {
            var setup = Preset((GridField("startAlloy"), 1200), (GridField("startRare"), 200),
                (GridField("progression"), 0), (GridField("fog"), 0),
                (GridField("deployTicks"), 15), (GridField("queueLimit"), 3));
            // Share the realized deposits, not the mutable duel or either seat's report.
            var survey=RidgeMap.Generate(68231).WithPrivateDeposits();
            (Duel Game,int Depot) TicketPost(int owner,bool solo)
            {
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,setup,solo,survey);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady,"Siege readiness");
                var opening=game.View(owner);
                Require(survey.SameDeposits(game.ResourceFixtureMap) && !opening.Layout.HasPrivateDeposits &&
                    opening.Layout.DisclosedDeposits==opening.DisclosedSeams(),"Ticket opening changed the draw or disclosure");
                int worker=Own(game,owner,Hull.Worker).Id;
                // PlugDoors puts a Patrol at the first usable door. Removing it
                // must leave turn room for the paid Heavy at that same door.
                bool Release(RidgeSite candidate)
                {
                    var ground=opening.Layout;
                    var occupied=ground.WithSites(ground.Structures.Append(candidate).ToArray(),ground.Supports);
                    bool Open(Hull kind,int index)
                    {
                        var p=RidgeConvoy.Door(candidate,kind,index);
                        return game.OpenProjectStand(kind,p.X,p.Y) && RidgeConvoy.Fits(occupied,kind,p.X,p.Y);
                    }
                    for(int i=0;i<RidgeSite.ExitCount;i++)
                        if(Open(Hull.Patrol,i)) return Open(Hull.Heavy,i);
                    return false;
                }
                var lot=LotPoint(game,owner,worker,Hull.Depot,0,suitable:Release);
                int id=game.StageLandmarkActor(owner,Hull.Depot,lot.X,lot.Y);
                var placed=game.View(owner);
                Require(RidgeSiting.Probe(placed,worker,Hull.Depot,lot.X,lot.Y,0,out var reason).Length!=0 &&
                    reason==RidgeReason.Position && !RidgeConvoy.Fits(placed.Layout,Hull.Heavy,lot.X,lot.Y),
                    "Occupied depot admitted another foundation or a Heavy turn");
                return (game,id);
            }
            foreach (int seat in new[] { 0, 1 })
            {
                int rival = 1 - seat;
                var (d,site)=TicketPost(seat,solo:true);
                int hq = Own(d, seat, Hull.Base).Id;
                int alloy = d.View(seat).Stock, rare = d.View(seat).Rare;
                int fee = setup.Price(Hull.Heavy), premium = setup.RareCost(Hull.Heavy);
                var old = d.View(seat).Units.Select(u => u.Id).ToArray();
                string predicate=$"JobClaims/seat-{seat}";
                var purchase=Scenario.TimedGameplay(d,predicate+"/purchase");
                for (int i = 0; i < 3; i++) Order(d, seat, Maneuver.Train, site, (int)Hull.Heavy);
                Advance(d, 5);
                purchase.Dispose();
                // A solo helper cannot serialize seat 1. Read both wire views
                // from identically issued jobs in a genuine two-seat game.
                var (peer,peerSite)=TicketPost(seat,solo:false);
                var peerPurchase=Scenario.TimedGameplay(peer,predicate+"/paired");
                for(int k=0;k<3;k++) Order(peer,seat,Maneuver.Train,peerSite,(int)Hull.Heavy);
                Advance(peer,5);
                Require(peerSite==site && Actor(d,seat,site).Jobs.SequenceEqual(Actor(peer,seat,site).Jobs) &&
                    (Actor(d,seat,site).X,Actor(d,seat,site).Y)==(Actor(peer,seat,site).X,Actor(peer,seat,site).Y),
                    "Fixture must agree before applying solo tuning");
                var first = ShelterPacket(peer, seat).Units.Single(u => u.Id == site);
                var ids = first.Jobs.Select(j => j.Id).ToArray();
                int peerTickets = ShelterPacket(peer, rival).Units.Single(u => u.Id == site).Jobs.Length;
                Require(ids.Length == 3 && ids.Distinct().Count() == 3 &&
                    first.Jobs.All(j => j.Kind == Hull.Heavy && j.Alloy == fee && j.Rare == premium &&
                        j.Duration == setup.Duration(j.Kind) && j.DeployTicks == 15) &&
                    peerTickets == 0,
                    "Duplicate orders lost identity, quote or privacy");
                if(seat==0) TicketScope(peer,seat,peerSite);
                peerPurchase.Dispose();
                using var final=Scenario.TimedGameplay(d,predicate+"/release-and-loss");
                Directive Cancel(int i) => new Directive(Maneuver.CancelJob, site, ids[i]);
                var next = new Directive(Maneuver.Train, site, (int)Hull.Worker);
                Require(!d.Apply(rival, Cancel(0)) && !d.Apply(seat,
                    new Directive(Maneuver.CancelJob, hq, ids[0])) && !d.Apply(seat, next),
                    "Foreign cancellation, misplaced ticket or overbooking");
                // Queue depth and terms change while the current order is in progress.
                Adjust(d, GridField("costPercent"), 150);
                Adjust(d, GridField("trainPercent"), 50);
                Adjust(d, GridField("deployTicks"), 3);
                Adjust(d, GridField("queueLimit"), 1);
                Require(Actor(d, seat, site).Queued == 3 && d.Apply(seat, Cancel(1)) &&
                    !d.Apply(seat, Cancel(1)) && Actor(d, seat, site).QueueTicks == first.QueueTicks &&
                    Actor(d, seat, site).Jobs.Select(j => j.Id).SequenceEqual(new[] { ids[0], ids[2] }) &&
                    d.View(seat).Stock == alloy - 2 * fee && d.View(seat).Rare == rare - 2 * premium,
                    "Middle cancellation disturbed paid terms or refunded twice");
                Require(d.Apply(seat, Cancel(0)) && !d.Apply(seat, Cancel(0)) && !d.Apply(seat, next) &&
                    Actor(d, seat, site).Jobs.Single().Id == ids[2] &&
                    d.View(seat).Stock == alloy - fee && d.View(seat).Rare == rare - premium,
                    "Stale head cancellation reached its successor or repriced the refund");
                Advance(d, setup.Duration(Hull.Heavy));
                var ready = Actor(d, seat, site);
                Require(ready.QueueTicks == 0 && ready.DeployTicks == 15 && ready.State != Work.Blocked,
                    "Quoted dispatch delay lost or confused with a blocked exit");
                var plugs = d.PlugDoors(site);
                Advance(d, ready.DeployTicks + 1);
                var held = Actor(d, seat, site);
                Require(held.State == Work.Blocked && held.DeployTicks == 0 &&
                    held.Jobs.Single().Id == ids[2], "Blocked dispatch lost its ticket");
                int heldTicket = held.Jobs.Single().Id;
                d.StrikeSite(plugs[0]);
                Until(d, 8, () => Actor(d, seat, site).Queued == 0, "Exit did not release");
                Advance(d, 20);
                Require(d.View(seat).Units.Count(u => u.Seat == seat && u.Kind == Hull.Heavy &&
                    !old.Contains(u.Id)) == 1 && !d.Apply(seat, Cancel(2)) &&
                    d.View(seat).Stock == alloy - fee && d.View(seat).Rare == rare - premium,
                    "Release duplicated a recruit, recharged or allowed a post-deployment refund");
                Order(d, seat, Maneuver.Train, site, (int)Hull.Worker);
                var fresh = Actor(d, seat, site).Jobs.Single();
                Require(!ids.Contains(fresh.Id) && fresh.Alloy == d.Config.Price(Hull.Worker) &&
                    fresh.Duration == d.Config.Duration(Hull.Worker) && fresh.DeployTicks == 3,
                    "Next order failed to use the new quote");
                int balance = d.View(seat).Stock;
                d.DamagePost(site, 1);
                int attacker = d.StageSiege(site);
                Order(d, rival, Maneuver.Attack, attacker, site);
                Until(d, 12, () => d.View(seat).Units.All(u => u.Id != site), "Attack did not destroy producer");
                Advance(d, fresh.Duration + fresh.DeployTicks + 1);
                Require(!d.Apply(seat, new Directive(Maneuver.CancelJob, site, fresh.Id)) &&
                    d.View(seat).Stock == balance && d.View(seat).Rare == rare - premium &&
                    d.View(seat).Units.Where(u => u.Seat == seat && u.Kind == Hull.Worker)
                        .All(u => old.Contains(u.Id) || plugs.Contains(u.Id)),
                    "Producer death granted cash or an orphan recruit");
                Scenario.ObserveOutcome(predicate, new {
                    Tickets = ids, HeldTicket = heldTicket, NewTicket = fresh.Id,
                    PeerTickets = peerTickets,
                    Remnant = d.View(seat).Units.Count(u=>u.Id==site),
                    Refund = d.View(seat).Stock-balance, RareSpent = rare-d.View(seat).Rare, Premium = premium
                }, "RIDGE_SCENARIOS.DuelChecks.JobClaims");
            }
            Console.WriteLine("PASS both banks: quoted jobs, private IDs, cancel/replay, deployment, blocked release and producer loss");
        }
    }
}
