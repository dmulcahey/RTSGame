#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // Test assembly only. Stage a damaged veteran just outside a real doorway,
    // then use ordinary orders, the actual traffic simulation and seat packets.
    public sealed partial class Duel
    {
        internal void StageDoor(int siteId, int actorId, int slot = 0, bool loaded = false)
        {
            using var edit = new Scenario.Edit(this);
            var site = Find(siteId)!;
            var actor = Find(actorId)!;
            var p = layout.ExitAt(site.Pad,slot);
            // The home gun pad starts 1.7 m beyond the centre door. Keep
            // this 1.5 m approach between the two public collision boxes.
            int x = p.X + Math.Sign(p.X - site.X) * 1500;
            if (!RidgeOpen(actor, x, p.Y) || !layout.Clear(x, p.Y, p.X, p.Y))
                throw new Exception("Fixture needs a clear approach");
            actor.X = x;
            actor.Y = p.Y;
            actor.Health -= 5;
            actor.Veteran = 1;
            RidgeStop(actor);
            if (loaded)
            {
                actor.Cargo = 3;
                actor.LoadNode = RidgeLayout.HomeNode(homePads[actor.Seat]);
            }
        }

        internal int[] PlugDoors(int siteId)
        {
            using var edit = new Scenario.Edit(this);
            var host = Find(siteId)!;
            var ids = new int[RidgeLayout.SlotCount];
            for (int i = 0; i < ids.Length; i++)
            {
                var exit = layout.ExitAt(host.Pad,i);
                if (!RidgeOpen(host, exit.X, exit.Y)) throw new Exception("Fixture expected open exit");
                ids[i] = RidgeAdd(host.Seat, Hull.Worker, exit).Id;
            }
            return ids;
        }

        internal void DamagePost(int id, int hp)
        {
            using var edit = new Scenario.Edit(this);
            Find(id)!.Health = hp;
        }
        internal bool IsWalkingToPost(int id) => Find(id)?.State == Work.Board;

        internal int StageSiege(int siteId)
        {
            using var edit = new Scenario.Edit(this);
            var host = Find(siteId)!;
            int x = Round(host.X) + Math.Sign(RidgeLayout.OriginX - host.X) * 9000;
            int y = Round(host.Y);
            if (!RidgeOpen(host,x,y) || !layout.Visible(x,y,Round(host.X),y))
                throw new Exception("Fixture needs a clear shot at the depot");
            return RidgeAdd(1-host.Seat,Hull.Heavy,(x,y)).Id;
        }
    }

    public static partial class DuelChecks
    {
        private static int ShelterKey(string key) =>
            Enumerable.Range(0,RidgeConfig.Count).Single(i => RidgeConfig.Setting(i).Key == key);

        private static DuelView ShelterPacket(Duel d, int seat)
        {
            SeatPacket(d.View(seat),out var decoded);
            return decoded;
        }

        // Quote the decoded private report both ways, then submit the real
        // command. A retry keeps its own reservation even if the post is full.
        private static void ShelterAdmissionChecks()
        {
            ProcessionBoardingChecks();
            var d=Match(Preset((ShelterKey("fog"),0),(ShelterKey("bunks"),1),(ShelterKey("evacPercent"),50)));
            var home=Own(d,0,Hull.Base);
            int crew=Own(d,0,Hull.Worker).Id, guard=Own(d,0,Hull.Patrol).Id;
            int threshold=(home.Maximum*d.Config.EvacPercent+99)/100;
            d.StageDoor(home.Id,crew);
            void Check(int expected)
            {
                var view=ShelterPacket(d,0);
                var post=view.Units.Single(c=>c.Id==home.Id);
                int guests=view.Residents.Count(r=>r.Host==home.Id);
                int inbound=view.Units.Count(c=>c.Seat==view.Seat && c.BoardingId==home.Id);
                var rival=ShelterPacket(d,1);
                Require(RidgeShelter.Available(view,post)==expected &&
                    RidgeShelter.Available(view,post,guests,inbound)==expected &&
                    RidgeShelter.Available(rival,rival.Units.Single(c=>c.Id==home.Id))==0,
                    $"Wrong shelter quote at {post.Health} HP, hold={post.HoldPost}, {guests} inside, {inbound} inbound");
            }
            d.DamagePost(home.Id,threshold-1);
            Check(0);
            Require(!d.Apply(0,new Directive(Maneuver.Shelter,crew,home.Id)),"Unsafe post accepted boarding");
            Order(d,0,Maneuver.HoldPost,home.Id,1);
            Check(1);
            Order(d,0,Maneuver.Shelter,crew,home.Id);
            Order(d,0,Maneuver.Shelter,crew,home.Id);
            Check(0);
            Require(!d.Apply(0,new Directive(Maneuver.Shelter,guard,home.Id)),"Overbooked last bunk");
            Order(d,0,Maneuver.HoldPost,home.Id,0);
            d.Step();
            Require(!d.IsWalkingToPost(crew) && d.View(0).Residents.Length==0,"Unsafe arrival kept reservation");
            d.DamagePost(home.Id,threshold);
            Check(1);
            Order(d,0,Maneuver.Shelter,crew,home.Id);
            Until(d,Rate*4,()=>d.View(0).Residents.Any(r=>r.Id==crew),"Threshold admission failed");
            Check(0);
            Require(!d.Apply(0,new Directive(Maneuver.Shelter,guard,home.Id)),"Occupied bunk admitted another crew");
        }

        private static void ProcessionBoardingChecks()
        {
            bool caught=false;
            try { RidgeShelter.CheckBoardingReport(Hull.Procession,Work.Idle,true); }
            catch(InvalidOperationException) { caught=true; }
            Require(caught,"Idle Procession with an active path escaped the projection check");

            const int seat=0;
            var (d,host,_,_,_)=ProjectRoad(seat,Hull.Procession);
            var start=Actor(d,seat,host);
            // Reuse the open workshop approach and lane in ConcourseCheck.
            const int approach=21000;
            int crew=d.StageLandmarkActor(seat,Hull.Worker,start.X+approach,start.Y);
            ProjectOp(d,seat,host,FieldOp.Service);
            d.Step();
            void Check(Work state,int room)
            {
                var view=ShelterPacket(d,seat);
                var post=view.Units.Single(c=>c.Id==host);
                int inbound=view.Units.Count(c=>c.BoardingId==host && c.Seat==seat);
                Require(post.State==state && RidgeShelter.ReadyPost(post) &&
                    RidgeShelter.Available(view,post)==room &&
                    RidgeShelter.Available(view,post,0,inbound)==room,
                    $"Procession boarding preview disagreed with {state} and {inbound} incoming");
            }
            Check(Work.Idle,d.Config.Bunks);
            Order(d,seat,Maneuver.Shelter,crew,host);
            March(d,seat,host,(start.X,start.Y-8000));
            Order(d,seat,Maneuver.HoldPost,host,1);
            Check(Work.Move,0);
            Require(Actor(d,seat,host).HoldPost &&
                !d.Apply(seat,new Directive(Maneuver.Shelter,crew,host)),
                "Moving Procession lost hold access or allowed repeated boarding");
            d.Step();
            Require(!d.IsWalkingToPost(crew) && !d.View(seat).Residents.Any(r=>r.Id==crew) &&
                !d.Apply(seat,new Directive(Maneuver.Shelter,crew,host)),
                "Moving Procession admitted or reserved a crew");
            var rival=ShelterPacket(d,1).Units.Single(c=>c.Id==host);
            Require(rival.State==Work.Idle && !rival.HoldPost && rival.TargetX==rival.X && rival.TargetY==rival.Y,
                "The moving post disclosed private work, hold or destination");
            Order(d,seat,Maneuver.Stop,host);
            Check(Work.Idle,d.Config.Bunks);
            Order(d,seat,Maneuver.Shelter,crew,host);
            int budget=2*Rate*(1+approach/d.Config.Speed(Hull.Worker,d.View(seat).Own));
            Until(d,budget,()=>d.View(seat).Residents.Any(r=>r.Id==crew && r.Host==host),
                "Parked Procession did not admit the same crew");
        }

        private static void ShelterFireChecks()
        {
            var d = Match(Preset((ShelterKey("Heavy.damage"),10), (ShelterKey("siege"),100),
                (ShelterKey("coverPerGuard"),20)), solo:true);
            int depot = d.ExtraWorks(0), guard = Own(d,0,Hull.Patrol).Id, worker = Own(d,0,Hull.Worker).Id;
            d.StageDoor(depot,guard);
            d.StageDoor(depot,worker,1,loaded:true);
            Order(d,0,Maneuver.Shelter,guard,depot);
            Order(d,0,Maneuver.Shelter,worker,depot);
            Until(d,Rate*4,()=>d.View(0).Residents.Length==2,"Guard and worker admission");
            Require(RidgeShelter.Reduction(0,d.Config)==0 && RidgeShelter.Reduction(3,d.Config)==50,
                "Protection cap");
            int shooter = d.StageSiege(depot);
            Order(d,1,Maneuver.Attack,shooter,depot);
            void Shot(int expected)
            {
                int hp = Actor(d,0,depot).Health;
                Until(d,d.Config.Period(Hull.Heavy)+1,()=>Actor(d,0,depot).Health<hp,"No siege shot");
                var v = d.View(0);
                var hit = v.Events.Single(e=>e.Tick==v.Tick && e.Target==depot);
                Require(hit.Source==shooter && hit.Damage==expected && hp-Actor(d,0,depot).Health==expected &&
                    v.Events.All(e=>e.Source!=guard && e.Source!=worker), "Shot and protected HP mismatch or resident fired");
            }
            Shot(10);
            Order(d,0,Maneuver.HoldPost,depot,1);
            Shot(8);
            Order(d,0,Maneuver.Tune,ShelterKey("coverPerGuard"),10,d.ConfigRevision);
            Shot(9);
            Order(d,0,Maneuver.Evacuate,depot,guard);
            d.Step();
            Order(d,0,Maneuver.Stance,guard,(int)FirePolicy.Hold);
            Shot(10);
            Require(d.View(0).Residents.Single().Id==worker && d.View(0).Delivered==0 &&
                d.View(0).Units.Count(c=>c.Id==guard)==1, "Evacuation duplicated a guard or sold cargo");
            Order(d,0,Maneuver.Evacuate,depot,0);
            d.Step();
            Require(Actor(d,0,worker).Cargo==3 && d.View(0).Evacuated==2, "Sheltered cargo changed under fire");
        }

        // Reproduce the actual paused opening from the HUD without drawing
        // intervening frames. Each patrol starts afresh in both deployments.
        private static void OpeningShelterChecks()
        {
            var map = RidgeMap.Generate(615,true);
            for (int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            for (int index=0;index<RidgeConfig.Default.StartingGuards;index++)
            {
                var d = Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,null,true,map,5, freePlacement:false);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Opening shelter readiness");
                Advance(d,30);
                var v = d.View(seat);
                var baseId = Own(d,seat,Hull.Base).Id;
                var guard = v.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).ElementAt(index);
                Order(d,0,Maneuver.Pause,1);
                Order(d,seat,Maneuver.Grid,0,RidgeGrid.Defence);
                Order(d,seat,Maneuver.HoldPost,baseId,1);
                Order(d,seat,Maneuver.Shelter,guard.Id,baseId);
                Order(d,0,Maneuver.Pause,0);
                var moving = Actor(d,seat,guard.Id);
                double dx = moving.TargetX-guard.X, dy = moving.TargetY-guard.Y;
                int minimum = (int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy)*Duel.Rate/v.Config.Speed(guard.Kind,v.Own));
                int start = d.Tick;
                int budget = minimum*2+4*Duel.Rate;
                for (int i=0; i<budget && d.IsWalkingToPost(guard.Id) && d.Winner<0; i++) d.Step();
                var arrived = d.View(seat);
                var actor = arrived.Units.FirstOrDefault(c=>c.Id==guard.Id);
                Require(arrived.Residents.Any(r=>r.Id==guard.Id && r.Host==baseId) && actor==null,
                    $"Opening guard {guard.Id} failed to reach post {baseId}, state={actor?.State}, pos={actor?.X},{actor?.Y}");
                Order(d,seat,Maneuver.Evacuate,baseId,guard.Id);
                d.Step();
                var released = d.View(seat);
                Require(released.Residents.Length==0 && released.Evacuated==1 &&
                    released.Units.Count(c=>c.Id==guard.Id && c.Kind==Hull.Patrol && c.Seat==seat)==1,
                    "Opening patrol failed to leave under its own identity");
                Console.WriteLine($"Ridge shelter seat={seat} guard={guard.Id} host={baseId} min={minimum} elapsed={arrived.Tick-start} boarded={arrived.Tick} released={released.Tick}");
            }
        }

        private static void ShelterChecks()
        {
            var d = Match(Preset((ShelterKey("fog"),0), (ShelterKey("bunks"),1),
                (ShelterKey("capacity"),9)));
            int hq = Own(d,0,Hull.Base).Id, other = Own(d,1,Hull.Base).Id;
            int crew = Own(d,0,Hull.Worker).Id, lead = Own(d,0,Hull.Lead).Id;
            d.StageDoor(hq,crew,loaded:true);
            var before = Actor(d,0,crew);
            int stock = d.View(0).Stock;
            bool Denied(int seat, Maneuver action, int actor, int x, int y = 0) =>
                !d.Apply(seat,new Directive(action,actor,x,y));
            Require(Denied(1,Maneuver.Shelter,crew,hq) && Denied(0,Maneuver.Shelter,crew,other) &&
                Denied(0,Maneuver.Shelter,crew,lead) && Denied(0,Maneuver.Shelter,hq,hq) &&
                Denied(0,Maneuver.Shelter,crew,hq,1) && Denied(0,Maneuver.HoldPost,hq,2) &&
                Denied(1,Maneuver.HoldPost,hq,1), "Invalid site, passenger, argument or owner accepted");
            byte[] rival = SeatPacket(d.View(1));
            Order(d,0,Maneuver.HoldPost,hq,1);
            Order(d,0,Maneuver.Shelter,crew,hq);
            Order(d,0,Maneuver.Shelter,crew,hq);
            Require(rival.SequenceEqual(SeatPacket(d.View(1))) && Denied(0,Maneuver.Shelter,lead,hq),
                "Reservation leaked or oversubscribed one bunk");
            var boarding = ShelterPacket(d,0).Units.Single(c=>c.Id==crew);
            Require(boarding.State==Work.Board && boarding.BoardingId==hq, "Missing boarding acknowledgment");
            d.Step();
            Require(Actor(d,0,crew).State==Work.Board && d.View(0).Residents.Length==0,
                "Boarding teleported before arrival");
            Order(d,0,Maneuver.Stop,crew);
            d.Step();
            Require(Actor(d,0,crew).BoardingId==0 && d.View(0).Residents.Length==0,
                "Stop admitted a passenger");
            Order(d,0,Maneuver.Shelter,crew,hq);
            Until(d,Rate*4,()=>d.View(0).Residents.Length==1,"Failed to reach the door");
            var inside = ShelterPacket(d,0);
            var guest = inside.Residents.Single();
            Require(guest.Id==crew && guest.Host==hq && guest.Health==before.Health &&
                guest.Veteran==1 && !guest.Leaving && inside.Units.All(c=>c.Id!=crew) &&
                inside.Stock==stock && inside.Delivered==0 && Actor(d,0,hq).HoldPost,
                "Crew duplicated, healed, lost rank or deposited cargo on entry");
            var opponent = ShelterPacket(d,1);
            Require(opponent.Residents.Length==0 && opponent.Units.All(c=>c.Id!=crew) &&
                !opponent.Units.Single(c=>c.Id==hq).HoldPost &&
                Denied(1,Maneuver.Evacuate,hq,crew) && Denied(1,Maneuver.Evacuate,other,crew) &&
                Denied(0,Maneuver.Evacuate,hq,lead) && Denied(0,Maneuver.March,crew,before.X,before.Y) &&
                Denied(0,Maneuver.Train,hq,(int)Hull.Worker), "Private roster, capacity or command leak");
            Order(d,0,Maneuver.Maintain,hq,(int)Hull.Worker,d.Config.StartingWorkers);
            d.Step();
            Require(Actor(d,0,hq).Standby==Standby.Enough && d.View(0).Stock==stock,
                "Automatic replacement treated a sheltered worker as a casualty");

            // Solo has a single public wire seat. Exercise admin edits in a
            // fresh skirmish, never forge a multiplayer guest on a solo link.
            d = Match(solo:true);
            hq = Own(d,0,Hull.Base).Id;
            crew = Own(d,0,Hull.Worker).Id;
            d.StageDoor(hq,crew,loaded:true);
            before = Actor(d,0,crew);
            stock = d.View(0).Stock;
            Order(d,0,Maneuver.HoldPost,hq,1);
            Order(d,0,Maneuver.Shelter,crew,hq);
            Until(d,Rate*4,()=>d.View(0).Residents.Length==1,"Solo admission");
            Order(d,0,Maneuver.Pause,1);
            Order(d,0,Maneuver.Tune,ShelterKey("healthPercent"),200,d.ConfigRevision);
            Require(d.View(0).Residents.Single().Health==before.Health*2,"Resident missed live HP edit");
            Order(d,0,Maneuver.Evacuate,hq,crew);
            d.Step();
            Require(d.View(0).Residents.Single().Leaving && d.View(0).Evacuated==0,
                "Paused evacuation advanced");
            Order(d,0,Maneuver.Step,0);
            d.Step();
            var returned = Actor(d,0,crew);
            Require(returned.Health==before.Health*2 && returned.Veteran==1 && returned.Cargo==3 &&
                returned.NodeId<0 && d.View(0).Stock==stock && d.View(0).Delivered==0 &&
                d.View(0).Evacuated==1 && d.View(0).Residents.Length==0 &&
                At(returned,d.View(0).Layout.ExitAt(Actor(d,0,hq).Pad,0)),
                "Manual evacuation failed to override hold or changed cargo, rank, health or location");

            // Use the other seat's depot. The first safe exit must be the
            // actual hole in traffic. A second resident remains trapped.
            d = Match(Preset((ShelterKey("fog"),0),(ShelterKey("evacPercent"),50)));
            int depot = d.ExtraWorks(1), a = Own(d,1,Hull.Worker).Id, b = Own(d,1,Hull.Patrol).Id;
            d.StageDoor(depot,a);
            d.StageDoor(depot,b,1);
            Order(d,1,Maneuver.Shelter,a,depot);
            Until(d,Rate*4,()=>d.View(1).Residents.Length==1,"Depot first arrival");
            Order(d,1,Maneuver.Shelter,b,depot);
            Until(d,Rate*4,()=>d.View(1).Residents.Length==2,"Depot second arrival");
            int[] plugs = d.PlugDoors(depot);
            int half = Actor(d,1,depot).Maximum/2;
            d.DamagePost(depot,half);
            d.Step();
            Require(!Actor(d,1,depot).Evacuating, "Evacuation began at equality");
            Order(d,1,Maneuver.HoldPost,depot,1);
            d.DamagePost(depot,half-1);
            d.Step();
            Require(!Actor(d,1,depot).Evacuating && d.View(1).Residents.All(r=>!r.Leaving),
                "Explicit hold ignored under damage");
            Order(d,1,Maneuver.HoldPost,depot,0);
            d.Step();
            var alarm = ShelterPacket(d,1);
            var site = alarm.Units.Single(c=>c.Id==depot);
            var unseen = ShelterPacket(d,0).Units.Single(c=>c.Id==depot);
            Require(site.BlockedExit && site.Evacuating && alarm.Residents.Length==2 &&
                alarm.Residents.All(r=>r.Leaving) && !unseen.BlockedExit && !unseen.Evacuating &&
                d.View(0).Residents.Length==0 && alarm.Evacuated==0, "Blocked warning or privacy");
            Order(d,1,Maneuver.HoldPost,depot,1);
            Order(d,1,Maneuver.Evacuate,depot,b);
            d.Step();
            Require(d.View(1).Residents.Single(r=>r.Leaving).Id==b && Actor(d,1,depot).BlockedExit,
                "Hold failed to stop automatic evacuation or cancelled a manual exit");
            d.StrikeSite(plugs[2]);
            d.Step();
            Require(At(Actor(d,1,b),d.View(1).Layout.ExitAt(site.Pad,2)) &&
                d.View(1).Evacuated==1 && d.View(1).Residents.Single().Id==a &&
                d.View(0).Evacuated==0, "Cleared doorway did not release only the requested passenger");
            Order(d,1,Maneuver.HoldPost,depot,0);
            d.Step();
            Require(Actor(d,1,depot).BlockedExit && d.View(1).Residents.Single().Leaving,
                "Second crew overlapped first evacuee");
            d.StrikeSite(depot);
            d.Step();
            Require(d.View(1).LostCrew==1 && d.View(1).Residents.Length==0 &&
                d.View(1).Units.All(c=>c.Id!=a) && d.View(0).LostCrew==0 &&
                d.Winner<0 && Denied(1,Maneuver.Evacuate,depot,0), "Collapse leaked or revived a trapped crew");

            d = Match(Preset((ShelterKey("startAlloy"),0),(ShelterKey("startingWorkers"),1)));
            hq = Own(d,0,Hull.Base).Id;
            crew = Own(d,0,Hull.Worker).Id;
            d.StageDoor(hq,crew);
            Order(d,0,Maneuver.Shelter,crew,hq);
            Until(d,Rate*4,()=>d.View(0).Residents.Length==1,"Last worker admission");
            Require(!RidgeEconomy.CanRetrain(d.View(0)) && d.View(0).LostCrew==0 &&
                d.View(0).Evacuated==0 && !Actor(d,0,hq).HoldPost, "Fresh match or emergency recovery leak");
            d.DamagePost(hq,1);
            d.Step();
            Require(d.View(0).Evacuated==1 && Actor(d,0,hq).Evacuating &&
                Actor(d,0,crew).Health>0 && d.View(0).Residents.Length==0, "Automatic evacuation failed");
            ShelterFireChecks();
            OpeningShelterChecks();
            Console.WriteLine("PASS Ridge physical boarding, private residents, capacity, armed hold, blocked retry, collapse and cargo");
        }
    }
}
