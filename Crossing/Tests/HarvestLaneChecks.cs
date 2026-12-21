#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        [ThreadStatic] private static int pickupHits,pickupSearches;
        partial void PickupScan(bool reused)
        {
            if(reused) pickupHits++;
            else pickupSearches++;
        }

        internal void CheckPickupChanges()
        {
            // A synthetic surveyed yard isolates the reservation geometry.
            // The separate recorded control exercises a deployed free yard.
            units.Clear();
            int node=HomeNode(homePads[0]);
            var left=layout.PickupAt(node,0);
            var right=layout.PickupAt(node,SlotCount-1);
            var worker=RidgeAdd(0,Hull.Worker,left);
            var owners=Enumerable.Range(0,SlotCount)
                .Select(i=>RidgeAdd(0,Hull.Worker,layout.PickupAt(node,i))).ToArray();
            while(units.Count<CandidateGrid.MinRoster) RidgeAdd(1,Hull.Worker,left);
            void Expect(int slot)
            {
                if(RidgeLane(worker,node)!=slot) throw new InvalidOperationException($"Expected pickup lane {slot}");
            }
            Expect(-1);
            pickupHits=pickupSearches=0;
            Expect(-1);
            if(pickupHits!=SlotCount || pickupSearches!=0)
                throw new InvalidOperationException("Repeated refusal rescanned the roster");

            var first=owners[0];
            worker.TargetY+=Gap(worker,first);
            if(RidgeLane(first,node)!=0) throw new InvalidOperationException("Worker blocked itself");
            first.TargetY+=Gap(worker,first)-1;
            Expect(-1);
            first.TargetY++;
            Expect(0);
            first.NodeId=node;
            first.Slot=0;
            first.Returning=true;
            Expect(-1);
            units.Remove(first);
            RidgeAdd(1,Hull.Worker,left);
            Expect(0);
            owners[^1].TargetY+=Gap(worker,owners[^1]);
            worker.X=(left.X+right.X)*.5;
            Expect(0);
            worker.X=right.X;
            Expect(SlotCount-1);
            worker.Slot=SlotCount-1;
            worker.NodeId=node;
            Expect(0);
        }

        internal void CheckLoadedPickup(int id,int node)
        {
            var actor=Find(id)??throw new InvalidOperationException("Missing carrier");
            actor.Cargo=1;
            actor.LoadNode=node;
            if(!Apply(actor.Seat,new Directive(Maneuver.Gather,id,node)) || actor.Cargo!=1 || !actor.DropOnly)
                throw new InvalidOperationException("Occupied lanes prevented delivery of an existing load");
        }
    }

    public static partial class DuelChecks
    {
        internal static void HarvestLaneChecks()
        {
            Scenario.Isolated(()=>new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                freePlacement:false,worldScale:false).CheckPickupChanges());
            byte[] Orders(bool scan)
            {
                var game=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(game);
                game.StageActiveRoster();
                game.Inherit(true,game.SourceSeed);
                game.UseCandidateScans(scan,false);
                var view=game.View(0);
                int node=HomeNode(view.HomePad);
                var crew=view.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).ToArray();
                bool Gather(int id)=>game.Apply(0,new Directive(Maneuver.Gather,id,node,flags:OrderFlags.Direct));
                byte[] bytes;
                int first=-1,last=-1,rejected=0;
                using(var record=Scenario.Record(game))
                {
                    foreach(var actor in crew)
                    {
                        if(Gather(actor.Id)) { if(first<0) first=actor.Id; }
                        else { last=actor.Id; rejected++; }
                    }
                    Require(first>0 && rejected>1 && Gather(first) && !Gather(last),"Full yard changed prior orders");
                    Require(game.Apply(0,new Directive(Maneuver.Stop,first)) && Gather(last),
                        "Released pickup was not reclaimed");
                    var history=record.Capture();
                    Require(history.Inputs.Count(i=>!i.Accepted && i.Order.Action==Maneuver.Gather)==rejected+1,
                        "Refused Gather commands disappeared from the recording");
                    bytes=history.Encode();
                    CapacityReplay(record,game);
                }
                Scenario.Isolated(()=>game.CheckLoadedPickup(first,node));
                return bytes;
            }
            Require(Orders(true).SequenceEqual(Orders(false)),"Pickup hints changed recorded orders or match state");
            Console.WriteLine("PASS full yard, stale lane blockers, loaded delivery and recorded refusals");
        }
    }
}
