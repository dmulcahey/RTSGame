#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void RecordedCrossings()
        {
            for(int bank=0;bank<2;bank++) TacticalCrossing(bank);
        }

        // Stage an inbound load, the crews and their starting positions. From
        // Ready onwards the duel uses the player order path and ordinary ticks.
        private static void TacticalCrossing(int bank)
        {
            var settings=RiverSettings().ToArray();
            settings[GridField("weatherTicks")]=600;
            settings[GridField("rainSight")]=50;
            settings[GridField("magazine")]=4;
            settings[GridField("veteranKills")]=1;
            settings[GridField("Patrol.hp")]=120;
            settings[GridField("heavyVsGuard")]=200;
            settings[GridField("repairAmount")]=96;
            Require(RidgeConfig.TryCreate(settings,out var cfg),"Crossing settings");
            const int seed=68231;
            var map=RidgeMap.Generate(seed).WithFrontier(true,true).WithWilds(RidgeMap.FeederVersion);
            // Original v2 bridge IDs, widths and weather ticks are part of this recording.
            var d=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map,freePlacement:true,worldScale:false);
            // The rain checkpoint precedes the rejected attack and the detour.
            // The staged crossing also supplies offscreen inspection of the
            // breach, collapse and repair. Enroll its audience before staging.
            using var recording=Scenario.Record(d,snapshotEvery:cfg.WeatherTicks,watch:true);
            const int link=2, goods=7;
            int sign=bank*2-1, rival=1-bank, y=map.MainY-12437;
            int builder, other, gun, enemy, guard, load, exposed;
            using (new Scenario.Edit(d))
            {
                builder=d.SpanFixture(bank,Hull.Worker,0,sign*RidgeMap.ApproachOffset,y-map.MainY);
                other=d.SpanFixture(rival,Hull.Worker,0,-sign*RidgeMap.ApproachOffset);
                gun=d.SpanFixture(bank,Hull.Heavy,0,sign*6000);
                enemy=d.SpanFixture(rival,Hull.Heavy,0,-sign*6000);
                guard=d.SpanFixture(bank,Hull.Patrol,0,-sign*18000);
                load=d.SpanFixture(bank,Hull.Worker,0,-sign*20500,0,true);
                exposed=d.SpanFixture(rival,Hull.Worker,0,-sign*18000,2200);
            }
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Crossing readiness");

            static bool Private(DuelView v)=>v.Units.All(c=>c.Seat==v.Seat ||
                c.Crew.Lineage==0 && c.EscortId==0 && c.Cargo==0 && !c.RouteHeld &&
                c.TargetX==c.X && c.TargetY==c.Y);
            (DuelView Home,DuelView Away) Pair()
            {
                var a=ShelterPacket(d,bank);
                var b=ShelterPacket(d,rival);
                Require(a.Tick==d.Tick && b.Tick==d.Tick && a.Seat==bank && b.Seat==rival &&
                    Private(a) && Private(b),
                    $"Crossing {bank} mismatched tick or private crew leak at {d.Tick}");
                return (a,b);
            }

            var start=Pair();
            int price=cfg.BridgePrice(start.Home.Own,true), duration=cfg.BridgeTicks(start.Home.Own,true);
            int balance=cfg.StartAlloy-price;
            Require(start.Home.Layout.Extended && start.Home.Layout.FreePlacement && start.Home.Layout.FreeBanks &&
                y!=map.SpanY(link) && !start.Home.Layout.Open(link),"Expected an unbuilt free crossing");
            Order(d,bank,Maneuver.Found,0,(int)WorksAction.Commission);
            CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,builder,link,y),true);
            Order(d,bank,Maneuver.Attack,guard,exposed);
            Advance(d,duration-1);
            var work=Pair();
            Require(!work.Home.Layout.Open(link) && work.Home.Passages[link].Builder==builder &&
                work.Home.Passages[link].Left==1 && work.Home.Stock==balance &&
                work.Away.Passages[link].Builder==0 && work.Away.Passages[link].Y==map.SpanY(link),
                "Free bridge quote or hidden construction");
            d.Step();
            var open=Pair();
            Require(open.Home.Layout.Open(link) && open.Home.Layout.SpanY(link)==y &&
                open.Away.Layout.Open(link) && open.Away.Layout.SpanY(link)==y && open.Home.Stock==balance,
                "Wrong free bridge alignment, discovery or charge");
            var stand=map.Approach(0,bank);
            March(d,bank,builder,stand);

            // Start one attack and three regular breach volleys so the span
            // closes to new routes exactly one tick before rainfall.
            int period=cfg.Period(Hull.Heavy);
            Advance(d,cfg.WeatherTicks-2-3*period-d.Tick);
            var ready=Pair();
            int rack=ready.Home.Own==Side.Custodians ? Math.Min(cfg.WorksRelease,ready.Home.HomeWorks.Rack) : 0;
            int total=goods+rack;
            var veteran=ready.Home.Units.Single(c=>c.Id==guard).Crew;
            Require(ready.Home.HomeWorks.Online,"Commissioning incomplete before the return");
            Require(veteran.Rank>0 && veteran.Lineage==guard &&
                veteran.Originals==CrewInfo.Size && veteran.Credits==1 && ready.Home.HonourRoll.Length==0 &&
                ready.Away.HonourRoll.Count(c=>c.Lineage==exposed && c.Members==0)==1 &&
                At(ready.Home.Units.Single(c=>c.Id==builder),stand),"Expected veteran and clear landing");
            Order(d,bank,Maneuver.Escort,guard,load);
            March(d,bank,load,(OriginX+sign*20000,map.MainY));
            Order(d,rival,Maneuver.Attack,enemy,guard);
            d.Step();
            var hit=Pair();
            var hurt=hit.Home.Units.Single(c=>c.Id==guard);
            bool Wound(BattleEvent e)=>e.Tick==hit.Home.Tick && e.Source==enemy && e.Target==guard &&
                !e.Lethal && e.Damage==hurt.Maximum-hurt.Health;
            Require(hurt.Crew.Originals>0 && hurt.Crew.Originals<CrewInfo.Size &&
                hurt.Crew.Members==hurt.Crew.Originals && hurt.Crew.Replacements==0 &&
                hurt.EscortId==load && hurt.Standby==Standby.Unsafe &&
                RidgeStanding.Support(hit.Home,hurt).Status.Contains("enemy") &&
                hit.Away.Units.Single(c=>c.Id==guard).Health==hurt.Health &&
                hit.Home.Events.Count(Wound)==1 && hit.Away.Events.Count(Wound)==1,
                $"Expected a surviving escort casualty at {d.Tick} hp={hurt.Health} crew={hurt.Crew.Members}");
            CheckPermit(d,rival,new Directive(Maneuver.Breach,enemy,0),true);
            Order(d,bank,Maneuver.Attack,gun,enemy);
            Advance(d,3*period);
            var warning=Pair();
            var held=warning.Home.Units.Single(c=>c.Id==load);
            Require(d.Tick==cfg.WeatherTicks-1 && warning.Home.Passages[0].Warning==cfg.CollapseTicks &&
                warning.Away.Passages[0].Warning==cfg.CollapseTicks && held.RouteHeld && held.Cargo==goods &&
                warning.Away.Units.Single(c=>c.Id==enemy).Rounds==0 &&
                warning.Home.Events.Count(e=>e.Source==gun && e.Target==enemy)==3 &&
                warning.Home.Units.Single(c=>c.Id==gun).AttackId==enemy,
                $"Breach at {d.Tick} held={held.RouteHeld} warning={warning.Home.Passages[0].Warning}");
            d.Step();
            var rain=Pair();
            Require(rain.Home.Units.All(c=>c.Id!=enemy) && rain.Home.Units.Single(c=>c.Id==gun).AttackId<0 &&
                rain.Away.Units.All(c=>c.Id!=gun) && rain.Away.Units.Single(c=>c.Id==enemy).Health>0 &&
                !d.Apply(bank,new Directive(Maneuver.Attack,gun,enemy)),"Rain left a legal target");
            Order(d,bank,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Advance(d,cfg.CollapseTicks-1);
            var cut=Pair();
            var resumed=cut.Home.Units.Single(c=>c.Id==guard);
            Require(!cut.Home.Layout.Open(0) && !cut.Away.Layout.Open(0) &&
                cut.Home.Units.Single(c=>c.Id==load).RouteHeld && resumed.EscortId==load &&
                resumed.Standby==Standby.Ready && resumed.Crew.Equals(hurt.Crew),
                "Expected held load and automatic escort recovery after contact loss");

            // One replacement March for the carrier only. Leave the escort
            // assignment on the wounded veteran from the hit to the receipt.
            var exit=(OriginX+sign*16000,y);
            March(d,bank,load,exit);
            var redirect=Pair().Home.Units.Single(c=>c.Id==load);
            Require(!redirect.RouteHeld && redirect.State==Work.Move && (redirect.TargetX,redirect.TargetY)==exit,
                "Manual order failed to supersede the hold");
            int loadTick=0,guardTick=0,delivery=0;
            byte[] midspan=Array.Empty<byte>();
            bool returning=false;
            void OnDeck(int x,int row,ref int tick)
            {
                if(Math.Abs(x-OriginX)>RidgeMap.ThirdHalf) return;
                if(Math.Abs(row-y)>LaneHalfWidth)
                    throw new InvalidOperationException($"Wrong deck {bank} at {d.Tick} ({x},{row})");
                if(tick==0 && sign*(x-OriginX)>=0) tick=d.Tick;
            }
            int limit=d.Tick+400000*Duel.Rate/cfg.Speed(Hull.Worker,start.Home.Own);
            while(d.Tick<limit && d.Winner<0)
            {
                d.Step();
                var p=d.CrewStepSample(load,guard);
                if(!p.Free || !p.InSight || p.Escort!=load || p.Status!=Standby.Ready ||
                    (p.Cargo==goods ? p.Stock!=balance : !returning || p.Cargo!=0 || p.Stock!=balance+total))
                    throw new InvalidOperationException($"Crossing {bank} lost convoy at {d.Tick} {p}");
                OnDeck(p.X,p.Y,ref loadTick);
                OnDeck(p.GX,p.GY,ref guardTick);
                if(loadTick==d.Tick)
                {
                    midspan=d.SaveState();
                    var deck=Pair();
                    Require(!deck.Home.Layout.Open(0) && deck.Home.Layout.Open(link) &&
                        deck.Home.Units.Single(c=>c.Id==load).Cargo==goods && deck.Home.Delivered==0 &&
                        deck.Away.Units.All(c=>c.Id!=load && c.Id!=guard),"Detour receipt or hidden crossing");
                }
                if(!returning && (p.X,p.Y)==exit)
                {
                    Require(loadTick>0 && guardTick>0,"Wrong detour");
                    Order(d,bank,Maneuver.Gather,load,HomeNode(start.Home.HomePad));
                    returning=true;
                }
                if(p.Cargo==0) { delivery=d.Tick; break; }
            }
            var paid=Pair();
            byte[] receipt=d.SaveState();
            var carrier=paid.Home.Units.Single(c=>c.Id==load);
            Require(delivery>0,$"No delivery bank={bank} t={d.Tick} {d.CrewStepSample(load,guard)} " +
                $"{carrier.State}/{carrier.Standby} to ({carrier.TargetX},{carrier.TargetY}) " +
                $"online={paid.Home.HomeWorks.Online}");
            var home=paid.Home.Units.Single(c=>c.Seat==bank && c.Kind==Hull.Base);
            Require(AtFace(home,(carrier.X,carrier.Y)),"Credit away from a receiving face");
            Require(paid.Home.HomeWorks.Rack==ready.Home.HomeWorks.Rack-rack && paid.Home.Delivered==total &&
                paid.Home.Units.Single(c=>c.Id==guard).Crew.Equals(hurt.Crew) &&
                paid.Away.Units.All(c=>c.Id!=load && c.Id!=guard),"Delivery, crew or fog");
            Order(d,bank,Maneuver.Stop,guard);
            Order(d,bank,Maneuver.Stop,load);
            Order(d,bank,Maneuver.Repair,load,guard);
            int deadline=d.Tick+20*Duel.Rate;
            while(d.Tick<deadline && d.Winner<0 && Actor(d,bank,guard).Health<hurt.Maximum) d.Step();
            var recovery=Pair();
            var restored=recovery.Home.Units.Single(c=>c.Id==guard);
            Require(restored.Health==hurt.Maximum,$"No crew recovery {bank} t={d.Tick} hp={restored.Health} " +
                $"members={restored.Crew.Members} {d.CrewStepSample(load,guard)}");
            var crew=restored.Crew;
            Require(crew.Lineage==guard && crew.Members==CrewInfo.Size && crew.Originals==hurt.Crew.Originals &&
                crew.Replacements==CrewInfo.Size-crew.Originals && crew.Honours==veteran.Honours &&
                crew.Credits==veteran.Credits && crew.Rank==hurt.Crew.Rank && recovery.Home.HonourRoll.Length==0 &&
                recovery.Home.Stock==balance+total-cfg.RepairCost && recovery.Home.Delivered==total &&
                recovery.Home.Events.Count(e=>e.Tick==d.Tick && e.Source==load && e.Target==guard &&
                    e.Repaired==hurt.Maximum-hurt.Health)==1 &&
                recovery.Away.Events.All(e=>e.Source!=load && e.Target!=guard),"Paid crew replacement or hidden service");

            // Opposite crews submit orders before the same work tick.
            // Only the successful crew receives the remaining work time.
            CheckPermit(d,bank,new Directive(Maneuver.Engineer,builder,0),true);
            CheckPermit(d,rival,new Directive(Maneuver.Engineer,other,0),true);
            var booked=Pair();
            int cost=cfg.BridgePrice(start.Home.Own,false);
            Require(booked.Home.Passages[0].Builder==builder && booked.Away.Passages[0].Builder==other &&
                booked.Home.Stock==recovery.Home.Stock-cost &&
                booked.Away.Stock==cfg.StartAlloy-cfg.BridgePrice(start.Away.Own,false),"Two private escrows");
            d.Step();
            var handoff=Pair();
            Require(handoff.Home.Passages[0].Builder==builder && handoff.Away.Stock==cfg.StartAlloy &&
                handoff.Home.Passages[0].Left==cfg.BridgeTicks(start.Home.Own,false)-1 &&
                handoff.Away.Passages[0].Builder==builder && handoff.Away.Passages[0].Total==0 &&
                handoff.Away.Units.Single(c=>c.Id==other).Standby==Standby.NoLane,"Contested repair handoff");
            Advance(d,cfg.BridgeTicks(start.Home.Own,false)-1);
            var end=Pair();
            Require(end.Home.Layout.Open(0) && end.Away.Layout.Open(0) && end.Home.Layout.Open(link) &&
                end.Home.Delivered==total && end.Home.Stock==booked.Home.Stock && end.Away.Stock==cfg.StartAlloy,
                "Missing reopening or duplicate payment");
            // Reuse the live crossing, including the rejected rain order. Rewind
            // from the repaired deck to a point between checkpoints, then stop
            // just the carrier in a fork. Both branches retain the same crew.
            var bytes=recording.Capture().Encode();
            var archive=RecordedMatch.Read(bytes);
            archive.Verify();
            Require(archive.Staged && archive.Seed==seed && archive.Inputs.Count(i=>i.Origin==InputOrigin.Fixture)==1 &&
                archive.Inputs.Any(i=>i.Tick==rain.Home.Tick && i.Order.Action==Maneuver.Attack && !i.Accepted),
                $"Crossing {bank} lost staging, seed or rejected rain order");
            var original=archive.Open(archive.EndTick);
            Require(original.Game.CanWatch,"Crossing recording lost its inspection audience");
            Require(original.Game.SaveState().SequenceEqual(d.SaveState()),$"Crossing {bank} reopening changed");
            original.Seek(loadTick);
            int checkpoint=original.RestoredTick;
            var stopped=archive.Fork(loadTick);
            Require(checkpoint==rain.Home.Tick && checkpoint<loadTick && loadTick-checkpoint<archive.SnapshotEvery &&
                original.Game.SaveState().SequenceEqual(midspan) && stopped.SaveState().SequenceEqual(midspan),
                $"Crossing {bank} seek from {checkpoint} to {loadTick} changed convoy state");
            var carried=Actor(stopped,bank,load);
            Order(stopped,bank,Maneuver.Stop,load);
            Advance(stopped,delivery-loadTick);
            var waiting=stopped.View(bank);
            var waitingLoad=waiting.Units.Single(c=>c.Id==load);
            var waitingGuard=waiting.Units.Single(c=>c.Id==guard);
            Require(waiting.Tick==delivery && At(waitingLoad,(carried.X,carried.Y)) && waitingLoad.Cargo==goods &&
                waitingLoad.Crew.Lineage==load && waitingLoad.Crew.Equals(carried.Crew) && waitingGuard.Crew.Equals(hurt.Crew) &&
                waitingGuard.EscortId==load && waiting.Delivered==0 && waiting.Stock==balance &&
                original.Game.SaveState().SequenceEqual(midspan),
                $"Crossing {bank} fork lost crew, credited a stationary load or changed its source at {delivery}");
            // Continue this restored convoy without loading a later checkpoint.
            original.Advance(delivery,archive.Position(delivery,beforeOrders:true));
            Require(original.Game.SaveState().SequenceEqual(receipt) &&
                SeatPacket(original.Game.View(bank)).SequenceEqual(SeatPacket(paid.Home)) &&
                SeatPacket(original.Game.View(rival)).SequenceEqual(SeatPacket(paid.Away)),
                $"Crossing {bank} original delivery or fog changed after branching at {loadTick}");
            Console.WriteLine($"PASS recorded crossing bank={bank} checkpoint={checkpoint} fork={loadTick} " +
                $"stopped/delivered=0/{total}@{delivery} inputs={archive.InputCount} bytes={bytes.Length} " +
                $"fingerprint={archive.FinalFingerprint}");
            Console.WriteLine($"PASS free crossing bank={bank} {start.Home.Own} {map.Code} y={y} open={open.Home.Tick} " +
                $"hit={hit.Home.Tick} survivors={hurt.Crew.Originals} " +
                $"warning={warning.Home.Tick} rain={rain.Home.Tick} cut={cut.Home.Tick} " +
                $"load/guard={loadTick}/{guardTick} credit={goods}+{rack}@{delivery} " +
                $"replacements={crew.Replacements}@{recovery.Home.Tick} " +
                $"contested repair={d.Tick} stock={end.Home.Stock}/{end.Away.Stock}.");
        }
    }
}
