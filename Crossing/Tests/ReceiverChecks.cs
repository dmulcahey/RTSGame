#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal string ReceiverQuote(int id,out RidgeActions.HarvestLeg leg)
        {
            var u=Find(id)!;
            return RidgeActions.CargoOperation(HarvestFacts(u.Seat),HarvestContact(u),FieldOp.Unload,0,out leg);
        }
    }

    public static partial class DuelChecks
    {
        // Stage a collector and, on a separate branch, the crews occupying
        // the HQ. Loading, reservations, edits and settlement use orders.
        internal static void ReceiverChecks()
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),0),(GridField("worksEnabled"),0),
                (GridField("weatherTicks"),0),(GridField("gatherTicks"),15),(GridField("fog"),1));
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,true,ConvoyBoard(615),worldScale:true);
            using var recording=Scenario.Record(game,watch:true);
            IndustrialReady(game,0,false);
            var hq=Own(game,0,Hull.Base);
            var worker=Own(game,0,Hull.Worker);
            var start=game.View(0);
            int node=RidgeLayout.HomeNode(start.HomePad);
            var origin=Enumerable.Range(0,RidgeSite.Faces)
                .Select(i=>RidgeConvoy.Door(new RidgeSite(hq),Hull.Sluice,i))
                .First(p=>RidgeConvoy.Fits(start.Layout,Hull.Sluice,p.X,p.Y) &&
                    start.Units.All(u=>!RidgeStats.Mobile(u.Kind) ||
                        (long)(u.X-p.X)*(u.X-p.X)+(long)(u.Y-p.Y)*(u.Y-p.Y)>=
                        Math.Pow(start.Layout.Scale.Gap(Hull.Sluice,u.Kind),2)));
            int id=game.StageScaleActor(0,Hull.Sluice,origin);
            var opening=game.View(0);
            Require(RidgeActions.HarvestQuote(new RidgeHarvestFacts(opening,node),Actor(game,0,id),node,out var pickup)=="" &&
                pickup.Path!=null,"No working face for staged pickup");
            game.StageReach(id,(pickup.X,pickup.Y));
            Order(game,0,Maneuver.Gather,id,node);
            Until(game,90,()=>game.HarvestSample(id).Cargo>0,"Sluice missed its first pickup");
            Order(game,0,Maneuver.Stop,id);
            Order(game,0,Maneuver.Pause,1);
            var unload=new Directive(Maneuver.Operate,id,(int)FieldOp.Unload);
            int tick=game.Tick;
            var held=game.View(0);
            var oldPacket=SeatPacket(held);
            int cargo=game.HarvestSample(id).Cargo;
            var watch=game.WatchReport(0);
            var delayed=held.WithEvents(held.Events);
            var history=recording.Capture();

            RidgeActions.HarvestLeg Check(Duel d,string refusal="")
            {
                var before=d.SaveState();
                var view=d.View(0);
                var actor=view.Units.Single(c=>c.Id==id);
                string expected=RidgeActions.CargoOperation(new RidgeHarvestFacts(view),actor,FieldOp.Unload,0,out var a);
                string actual=d.ReceiverQuote(id,out var b);
                Require(actual==expected && actual==refusal && RidgeActions.Need(view,actor,unload)==actual &&
                    (a.Host,a.Face,a.X,a.Y)==(b.Host,b.Face,b.X,b.Y) &&
                    (a.Path==null ? b.Path==null : b.Path!=null && a.Path.SequenceEqual(b.Path)) &&
                    before.SequenceEqual(d.SaveState()),$"Receiver quote at {d.Tick}: {actual} / {expected}");
                return b;
            }

            var free=Check(game);
            var exact=new Directive(Maneuver.Operate,id,(int)FieldOp.Unload,flags:OrderFlags.Exact);
            Require(free.Host==hq.Id && free.Path!=null && RidgeActions.Need(held,Actor(game,0,id),exact)==
                "Choose a freight operation." && !game.Apply(0,exact),"Expected just the ordinary home receiver");
            Order(game,0,Maneuver.March,worker.Id,free.X,free.Y);
            var next=Check(game);
            Require(next.Path!=null && (next.X,next.Y)!=(free.X,free.Y),"Reserved stand reused in the same tick");
            Order(game,0,Maneuver.Stop,worker.Id);
            Require(Check(game).Face==free.Face && game.Tick==tick,"Released reservation stayed stale");

            // A private change across the river cannot make a hidden depot
            // eligible or disclose it through the first refusal.
            var blocked=Scenario.Fork(history,tick);
            var rival=Own(blocked,1,Hull.Base);
            var hidden=blocked.StageScaleActor(1,Hull.Depot,(rival.X,rival.Y-27000));
            Require(!blocked.View(0).Units.Any(c=>c.Id==hidden) && oldPacket.SequenceEqual(SeatPacket(blocked.View(0))) &&
                Check(blocked).Face==free.Face,"Unseen receiver affected owner facts");
            int occupied=0;
            while(blocked.ReceiverQuote(id,out var leg)=="")
            {
                Require(++occupied<=RidgeSite.Faces && leg.Host==hq.Id,"Receiver capacity or ownership");
                blocked.StageScaleActor(0,Hull.Worker,(leg.X,leg.Y));
            }
            Check(blocked,"Open a route to a working HQ or depot.");
            Require(!blocked.Apply(0,unload) && blocked.HarvestSample(id).Cargo==cargo &&
                blocked.View(0).Stock==held.Stock && blocked.Tick==tick,"Full host moved, paid or lost cargo");

            Order(game,0,Maneuver.Train,hq.Id,(int)Hull.Worker);
            var paid=Actor(game,0,hq.Id).Jobs.Single();
            ChangeActor(game,id,"Sluice.speedMm",1100);
            FutureTerm(game,"Sluice.speedMm",1200);
            Require(Actor(game,0,id).Speed==1100 && Check(game).Host==hq.Id,"Future speed changed this load");
            Adjust(game,GridField("Sluice.speedMm"),1300);
            Adjust(game,GridField("Worker.alloy"),65);
            Order(game,0,Maneuver.Train,hq.Id,(int)Hull.Worker);
            var jobs=Actor(game,0,hq.Id).Jobs;
            var quote=Check(game);
            int stock=game.View(0).Stock;
            Require(Actor(game,0,id).Speed==1300 && jobs.Length==2 && jobs[0].Equals(paid) &&
                jobs[1].Alloy==65 && stock==held.Stock-paid.Alloy-65,"Paid or future terms changed");
            Require(!game.Apply(1,unload) && game.Apply(0,unload) &&
                game.HarvestSample(id).Receiver==quote.Host && game.HarvestSample(id).Face==quote.Face &&
                !game.Apply(0,unload) && game.HarvestSample(id).Cargo==cargo && game.View(0).Stock==stock &&
                game.Tick==tick && oldPacket.SequenceEqual(SeatPacket(held)),"Paused claim, duplicate or packet lifetime");
            Order(game,0,Maneuver.Pause,0);
            Until(game,1800,()=>game.HarvestSample(id).Cargo==0,"Loaded receiver failed to settle");
            Require(game.View(0).Stock==stock+cargo && game.View(0).Delivered==cargo &&
                Check(Scenario.Fork(history,tick)).Face==free.Face &&
                new[]{held,delayed,watch}.All(v=>oldPacket.SequenceEqual(SeatPacket(v))),
                "Delivery duplicated or a branch changed an earlier report");
            Console.WriteLine("PASS receiver claims, hidden depot, full HQ, paid and future terms, paused release and single delivery");
        }
    }
}
