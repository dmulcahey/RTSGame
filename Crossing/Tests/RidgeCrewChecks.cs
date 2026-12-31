#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // A replay seek checks the complete origin and private deposit set
        // against its retained survey before decoding the same actor table.
        internal Duel ReadCrewCheckpoint(byte[] state) =>
            RestoreState(state,Scale,state.Length,null,null,layout);

        internal void StageCrewLosses(int lost,int rescued)
        {
            using var edit=new Scenario.Edit(this);
            lostCrew[0]=lost;
            evacuated[0]=rescued;
        }

        // Put the participants in an isolated main-span lane. Only the test
        // sets initial positions. Combat, repairs and refits use real orders.
        internal void CrewLane(int actor, int offset)
        {
            using var edit = new Scenario.Edit(this);
            var u = Find(actor)!;
            u.X = RidgeLayout.OriginX + offset;
            u.Y = layout.MainY;
            RidgeStop(u);
            u.State = Work.Idle;
        }
    }

    public static partial class DuelChecks
    {
        // Keep the two binary oracles independent of the shared domain
        // check. Look up a unique, real crew row before changing one field.
        private static void CrewReceipt(Duel game,CrewInfo row,bool retired=false,bool resident=false)
        {
            var save=game.SaveState();
            var resumed=Duel.RestoreState(save,game.Scale);
            var view=game.View(0);
            var packet=SeatPacket(view,out var read);
            Require(resumed.SaveState().SequenceEqual(save) && SeatPacket(resumed.View(0)).SequenceEqual(packet),
                "Crew restore changed authority or private report");
            var away=game.View(1);
            // The other Solo seat is an AI observer, never a human peer.
            if(view.Solo) RejectSeat(()=>SeatPacket(away),"second player on a Solo link");
            else SeatPacket(away,out away);
            Require(!away.Units.Any(c=>c.Crew.Lineage==row.Lineage) && !away.Residents.Any(c=>c.Crew.Lineage==row.Lineage) &&
                !away.HonourRoll.Any(c=>c.Lineage==row.Lineage),"Crew summary escaped its seat");
            var decoded=retired ? read.HonourRoll.Single() : resident ? read.Residents.Single().Crew :
                read.Units.Single(c=>c.Crew.Lineage==row.Lineage).Crew;
            Require(decoded.Equals(row),"Crew summary changed in transit");

            int Locate(byte[] data,bool wire)
            {
                using var bytes=new MemoryStream();
                using var w=new BinaryWriter(bytes);
                void Small(int value) { if(wire) w.Write(checked((byte)value)); else w.Write(value); }
                w.Write(row.Lineage); Small(row.Members); Small(row.Originals);
                w.Write(row.Replacements); w.Write(row.Credits); Small(row.Honours); Small(row.Rank);
                var expected=bytes.ToArray();
                int pos=data.AsSpan().IndexOf(expected);
                Require(pos>0 && pos==data.AsSpan().LastIndexOf(expected),
                    $"Crew row missing or ambiguous, wire={wire}, resident={resident}, retired={retired}");
                return pos;
            }
            int raw=Locate(packet,true);
            DuelView Decode(byte[] data)
            {
                using var r=new BinaryReader(new MemoryStream(data,false));
                Require(r.ReadByte()==DuelWire.Playing,"Crew marker");
                var result=DuelWire.ReadView(r,null,game.Scale,view.Layout);
                Require(r.BaseStream.Position==data.Length,"Trailing crew report bytes");
                return result;
            }
            Require(Decode(packet).Seat==view.Seat,"Prepared crew report lost its seat");
            void BadWire(int offset,int value,string label,bool word=false)
            {
                var damaged=packet.ToArray();
                if(word) BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(raw+offset),value);
                else damaged[raw+offset]=checked((byte)value);
                RejectSeat(()=>Decode(damaged),"crew packet "+label);
            }
            if(resident)
            {
                BadWire(15,0,"rank differs from embarked veteran");
                return; // An initial crew need not have allocated stations.
            }
            int state=Locate(save,false);
            Require(game.ReadCrewCheckpoint(save).SaveState().SequenceEqual(save),"Prepared crew checkpoint changed");
            void BadSave(int field,int value,string label)
            {
                var damaged=save.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(state+field*sizeof(int)),value);
                RejectRecording(()=>game.ReadCrewCheckpoint(damaged),"crew checkpoint "+label);
            }
            BadSave(3,-1,"negative replacements"); BadWire(6,-1,"negative replacements",true);
            BadSave(4,-1,"negative credits"); BadWire(10,-1,"negative credits",true);
            if(retired)
            {
                BadSave(1,1,"retired member"); BadWire(4,1,"retired member");
                BadSave(6,1,"retired rank"); BadWire(15,1,"retired rank");
                BadSave(-1,CrewInfo.RollLimit+1,"roll length"); BadWire(-1,CrewInfo.RollLimit+1,"roll length");
                // Corrupt only the detached copy. Neither writer may turn
                // a negative counter into a valid save or seat report.
                foreach(var (lost,rescued) in new[]{(-1,0),(0,-1)})
                {
                    resumed.StageCrewLosses(lost,rescued);
                    RejectRecording(()=>resumed.SaveState(),"negative crew loss or rescue");
                    var invalid=view.WithEvents(view.Events);
                    invalid.LostCrew=lost;
                    invalid.Evacuated=rescued;
                    using var writer=new BinaryWriter(Stream.Null);
                    RejectSeat(()=>DuelWire.WriteView(writer,invalid),"negative crew loss or rescue");
                }
                return;
            }
            BadSave(5,0,"rank above honours"); BadWire(14,0,"rank above honours");
            BadSave(1,0,"empty active crew"); BadWire(4,0,"empty active crew");
            BadSave(1,CrewInfo.Size+1,"excess members"); BadWire(4,CrewInfo.Size+1,"excess members");
            BadSave(7,row.Members,"short casualty ring");
            BadSave(7,CrewInfo.Size+1,"long casualty ring");
            BadSave(8,CrewInfo.Size,"casualty cursor");
            BadSave(9,CrewInfo.TopRank+1,"station rank");
            BadSave(10,-1,"negative station service");
        }

        private const int CrewGunOffset=4000;

        // Keep the same short repair, Guard-credit and Heavy firing lanes.
        // Neither the old origin nor the main river station implies clear ground.
        private static (int X,int Y) CrewEngagement(Duel d,int subject,int worker,int offset)
        {
            var field=d.View(0).Layout;
            var kind=Actor(d,0,subject).Kind;
            var p=OpenStrip(field,CrewGunOffset,2200,across:true,accept:(x,y)=>
                d.OpenProjectStand(kind,x,y) && d.OpenProjectStand(Hull.Worker,x-offset,y) &&
                d.OpenProjectStand(Hull.Heavy,x+CrewGunOffset,y) &&
                field.FireLine(x-offset,y,x+CrewGunOffset,y) &&
                (kind==Hull.Lead
                    ? d.OpenProjectStand(Hull.Heavy,x,y-CrewGunOffset) && field.FireLine(x,y,x,y-CrewGunOffset)
                    : d.OpenProjectStand(Hull.Worker,x,y+2200) && field.FireLine(x,y,x,y+2200)));
            d.StageReach(subject,p);
            d.StageReach(worker,(p.X-offset,p.Y));
            return p;
        }

        private static void CrewChecks()
        {
            var cfg = Preset((GridField("fog"), 0), (GridField("startAlloy"), 10),
                (GridField("startingWorkers"), 1), (GridField("startingGuards"), 1),
                (GridField("veteranKills"), 1), (GridField("veteranWork"), 1),
                (GridField("Patrol.hp"), 120), (GridField("Heavy.damage"), 48),
                (GridField("heavyVsGuard"), 200), (GridField("repairAmount"), 96),
                (GridField("repairCost"), 1), (GridField("repairTicks"), 3),
                (GridField("Worker.hp"), 240), (GridField("Worker.ticks"), 30), (GridField("Patrol.ticks"), 30),
                (GridField("Patrol.alloy"), 5));
            var d = DeployedMatch(cfg, true);
            int guard = Own(d, 0, Hull.Patrol).Id, worker = Own(d, 0, Hull.Worker).Id;
            int hq = Own(d, 0, Hull.Base).Id;
            int repairGap=d.Scale.Gap(Hull.Worker,Hull.Patrol)+1;
            var post=CrewEngagement(d,guard,worker,repairGap);
            EarnGuardCredit(d,0);
            EarnGuardCredit(d,0);
            var veteran = Actor(d, 0, guard).Crew;
            Require(veteran.Lineage == guard && veteran.Members == 5 && veteran.Originals == 5 &&
                veteran.Rank == 2 && veteran.Honours == 2 && veteran.Credits == 2,
                "Two lethal volleys did not train the original crew");
            Order(d, 0, Maneuver.Stance, guard, (int)FirePolicy.Hold);
            int enemy = d.StageLandmarkActor(1,Hull.Heavy,post.X+CrewGunOffset,post.Y);
            Order(d, 1, Maneuver.Attack, enemy, guard);
            d.Step();
            Order(d, 1, Maneuver.Stance, enemy, (int)FirePolicy.Hold);
            var last = Actor(d, 0, guard);
            Require(last.Health == 24 && last.Crew.Members == 1 && last.Crew.Originals == 1 &&
                last.Crew.Honours == 2 && last.Crew.Rank == 1 && last.Veteran == 1 &&
                Actor(d, 1, guard).Crew.Lineage == 0, "A surviving veteran lost identity or leaked to opponent");
            CrewReceipt(d,last.Crew);

            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("healthPercent"), 150);
            var scaled = Actor(d, 0, guard);
            Require(scaled.Health == 36 && scaled.Crew.Equals(last.Crew), "HP tuning altered the crew");
            Adjust(d, GridField("healthPercent"), 100);
            Order(d, 0, Maneuver.Pause, 0);
            Order(d, 0, Maneuver.Repair, worker, guard);
            Advance(d, 2);
            Require(Actor(d, 0, guard).Crew.Equals(last.Crew), "Unpaid work supplied replacements");
            d.Step();
            var repaired = Actor(d, 0, guard).Crew;
            Require(repaired.Members == 5 && repaired.Originals == 1 && repaired.Replacements == 4 &&
                repaired.Rank == 1 && repaired.Honours == 2 && repaired.Credits == 2 &&
                d.View(0).Stock == 9, "New crew inherited service or reset the surviving veteran");

            d.StrikeSite(worker);
            d.Step();
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Worker, guard);
            int[] plugs = d.PlugDoors(hq);
            Advance(d, 30);
            Require(Actor(d, 0, hq).State == Work.Blocked &&
                d.View(0).Units.All(c => c.Crew.Lineage != guard) &&
                d.View(0).HonourRoll.All(c => c.Lineage != guard), "Blocked refit duplicated or retired crew");
            d.StrikeSite(plugs[0]);
            d.Step();
            var child = d.View(0).Units.Single(c => c.Crew.Lineage == guard);
            Require(child.Id != guard && child.Kind == Hull.Worker && child.Crew.Equals(repaired) &&
                child.Crew.Name(Side.FarShore) == veteran.Name(Side.FarShore), "Refit lost crew history");
            Order(d, 0, Maneuver.Stop, child.Id);
            d.StageReach(child.Id,(post.X-repairGap,post.Y));
            int target = d.StageScaleActor(0,Hull.Patrol,post,hold:true);
            d.DamagePost(target,1);
            Order(d, 0, Maneuver.Repair, child.Id, target);
            Advance(d, 3);
            Require(Actor(d, 0, child.Id).Crew.Rank == 1, "Replacements jumped to expert in one job");
            Advance(d, 3);
            var trained = Actor(d, 0, child.Id);
            Require(trained.Crew.Credits == 4 && trained.Crew.Rank == 2 && trained.Veteran == 2,
                "Paid work did not teach the replacements");
            // The same heavy now takes exactly one of five stations. Its
            // first volley removed four founders from the previous vehicle.
            Order(d, 1, Maneuver.Attack, enemy, child.Id);
            d.Step();
            Order(d, 1, Maneuver.Stance, enemy, (int)FirePolicy.Hold);
            var successors = ShelterPacket(d, 0).Units.Single(c => c.Id == child.Id);
            Require(successors.Health == 192 && successors.Crew.Members == 4 && successors.Crew.Originals == 0 &&
                successors.Crew.Replacements == 4 && successors.Crew.Rank == 2 && successors.Veteran == 2 &&
                successors.Crew.Honours == 2 && successors.Crew.Credits == 4 &&
                successors.Crew.Lineage == guard && successors.Crew.Name(Side.FarShore) == veteran.Name(Side.FarShore) &&
                Actor(d, 1, child.Id).Crew.Lineage == 0 && d.View(0).HonourRoll.All(c => c.Lineage != guard),
                "Trained successors did not continue the crew after its last original fell");
            d.StrikeSite(child.Id);
            d.Step();
            var retired = d.View(0).HonourRoll.Single(c => c.Lineage == guard);
            Require(retired.Members == 0 && retired.Originals == 0 && retired.Rank == 0 &&
                retired.Honours == 2 && retired.Credits == 4 && retired.Replacements == 4 &&
                d.View(1).HonourRoll.All(c => c.Lineage != guard), "Retirement lost honours or disclosed them");
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Patrol);
            Advance(d, 30);
            var fresh = d.View(0).Units.Single(c => c.Seat == 0 && c.Kind == Hull.Patrol && c.Id != target);
            Require(fresh.Crew.Lineage == fresh.Id && fresh.Crew.Lineage != guard && fresh.Crew.Originals == 5 &&
                fresh.Crew.Credits == 0 && fresh.Crew.Honours == 0 && fresh.Veteran == 0,
                "Unrelated recruits borrowed a retired crew's name or service");

            var siteTerms=cfg.ToArray();
            siteTerms[GridField("startAlloy")]=cfg.Price(Hull.Depot);
            Require(RidgeConfig.TryCreate(siteTerms,out var siteRules),"Crew shelter terms");
            int depot;
            (d, depot) = SiegePost(siteRules, 0, solo: false);
            guard = Own(d, 0, Hull.Patrol).Id;
            d.StageDoor(depot, guard);
            Order(d, 0, Maneuver.Shelter, guard, depot);
            Until(d, 90, () => d.View(0).Residents.Length == 1, "Guard failed to board");
            var resident = ShelterPacket(d, 0).Residents.Single();
            Require(resident.Crew.Lineage == guard && resident.Crew.Rank == 1 &&
                ShelterPacket(d, 1).Residents.Length == 0, "Resident identity or privacy lost");
            CrewReceipt(d,resident.Crew,resident:true);
            d.StageFatalHit(depot);
            d.Step();
            var roll = ShelterPacket(d, 0).HonourRoll.Single();
            Require(roll.Lineage == guard && roll.Members == 0 && roll.Honours == 1 &&
                ShelterPacket(d, 1).HonourRoll.Length == 0, "Lost shelter failed to retire its crew privately");
            CrewReceipt(d,roll,retired:true);

            d = DeployedMatch(cfg);
            d.FrontierDepot(0);
            hq = Own(d, 0, Hull.Base).Id;
            guard = Own(d, 0, Hull.Patrol).Id;
            d.StrikeSite(Own(d, 0, Hull.Worker).Id);
            d.Step();
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Worker, guard);
            d.StrikeSite(hq);
            d.Step();
            Require(d.View(0).HonourRoll.Count(c => c.Lineage == guard) == 1 &&
                d.View(0).Units.All(c => c.Crew.Lineage != guard), "Lost producer retained a live donor");
            d = DeployedMatch(cfg);
            Require(d.View(0).HonourRoll.Length == 0 && d.View(1).HonourRoll.Length == 0 &&
                Own(d, 0, Hull.Patrol).Crew.Rank == 0, "Crew record crossed matches");
            IndividualLeads();
            Console.WriteLine("PASS crew: five to one, retune, refit, trained successors, private retirement, individual leads, reset.");
        }

        private static void IndividualLeads()
        {
            var d = DeployedMatch(Preset((GridField("fog"), 0), (GridField("Lead.hp"), 120), (GridField("frontalGuard"), 0),
                (GridField("Lead.damage"), 20), (GridField("Lead.periodTicks"), 12),
                (GridField("Heavy.hp"), 20), (GridField("Heavy.damage"), 48), (GridField("veteranKills"), 1),
                (GridField("repairTicks"), 3), (GridField("repairAmount"), 96)), true);
            d.Step();
            for (int seat = 0; seat < 2; seat++)
            {
                var lead = Own(d, seat, Hull.Lead);
                Require(lead.Crew.Lineage == lead.Id && lead.Crew.Members == 1 && lead.Crew.Originals == 1 &&
                    Actor(d, 1 - seat, lead.Id).Crew.Lineage == 0, "A unique lead gained a crew or leaked its record");
            }
            int id = Own(d, 0, Hull.Lead).Id, worker = Own(d, 0, Hull.Worker).Id;
            var post=CrewEngagement(d,id,worker,d.Scale.Gap(Hull.Worker,Hull.Lead)+1);
            // Two lethal volleys train one occupant. The second exchange
            // leaves 24/120 HP, with no fictitious casualty or replacement.
            for (int i = 0; i < 2; i++)
            {
                // Leave the first wreck in place. Both firing positions
                // have the same range and passed the occupied survey above.
                int foe = i==0 ? d.StageLandmarkActor(1,Hull.Heavy,post.X+CrewGunOffset,post.Y)
                               : d.StageLandmarkActor(1,Hull.Heavy,post.X,post.Y-CrewGunOffset);
                Order(d, 1, Maneuver.Attack, foe, id);
                Order(d, 0, Maneuver.Attack, id, foe);
                d.Step();
                if (i == 0) Advance(d, 11);
            }
            var wounded = Actor(d, 0, id);
            Require(wounded.Health == 24 && wounded.Crew.Rank == 2 && wounded.Crew.Members == 1 &&
                wounded.Crew.Credits == 2 && wounded.Crew.Replacements == 0, "Lead rank or health used squad size");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("healthPercent"), 150);
            Require(Actor(d, 0, id).Health == 36 && Actor(d, 0, id).Crew.Equals(wounded.Crew),
                "Retune altered the individual record");
            Adjust(d, GridField("healthPercent"), 100);
            Order(d, 0, Maneuver.Pause, 0);
            Order(d, 0, Maneuver.Repair, worker, id);
            Advance(d, 3);
            var restored = ShelterPacket(d, 0).Units.Single(c => c.Id == id);
            Require(restored.Health == 120 && restored.Crew.Equals(wounded.Crew),
                "Lead repair recruited a replacement or reset personal service");
        }
    }
}
