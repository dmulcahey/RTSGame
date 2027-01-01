using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Use the same point optics and prospective bridge geometry as the
        // completed-deck publication. An unbuilt field site remains private.
        private static bool CrossingDeckSight(RidgeMap ground,int span,Func<int,int,bool> sees)
        {
            foreach(int edge in new[]{0,-1,1})
            {
                var point=SpanPoint(ground,span,edge);
                if(sees(point.X,point.Y)) return true;
            }
            return false;
        }

        internal string? CrossingDeckObserver(int seat,RidgeMap ground,int span)
        {
            if(!Config.Fog) return "fog disabled";
            foreach(var actor in units)
            {
                if(!ObserverEligible(actor) || !CanSeeThrough(seat,actor.Seat)) continue;
                var origin=new SensorOrigin(actor.MapX,actor.MapY,FieldSensor(actor));
                if(CrossingDeckSight(ground,span,(x,y)=>GroundSight(origin,x,y,proposal:ground)))
                    return $"{actor.Kind} {actor.Id} at ({origin.X},{origin.Y})";
            }
            for(uint bits=(uint)ObservationMask(seat);bits!=0;)
            {
                int owner=RidgeBits.TakeBit(ref bits);
                if(ServiceSensor(owner,false) is {} relay && CrossingDeckSight(ground,span,(x,y)=>
                    RidgeSpan(relay.X,relay.Y,x,y)<=(long)relay.Radius*relay.Radius &&
                    ground.FireLine(relay.X,relay.Y,x,y))) return $"seat {owner} relay";
                if(ShopSensor(owner,false) is {} shop && CrossingDeckSight(ground,span,(x,y)=>
                    RidgeActions.FarNear(x,y,shop.X,shop.Y,shop.Radius) && ground.FireLine(shop.X,shop.Y,x,y)))
                    return $"seat {owner} works";
            }
            return null;
        }

    }

    public static partial class DuelChecks
    {
        internal static void CrossingFirst() => TacticalCrossing(0);
        internal static void CrossingSecond() => TacticalCrossing(1);

        internal sealed record CrossingPoint(int X,int Y);
        internal sealed record CrossingInputs(int Bank,int Seed,int Entry,int Link,int LinkEnd,int First,int Far,
            int Founder,int Builder,int Other,int Gun,int Enemy,int Guard,int Load,int Exposed,int Witness,
            CrossingPoint Receiver,CrossingPoint Stand,CrossingPoint Lookout,CrossingPoint Retreat,
            CrossingPoint Goal,CrossingPoint Park,CrossingPoint Observe,CrossingPreparation? Preparation=null);

        internal sealed record CrossingRule(string Key,int Value);
        internal sealed record CrossingDeposit(int Id,int X,int Y,ushort Yield);
        internal sealed record CrossingPreparation(int Version,ulong Survey,string Scale,int RequestedDraw,
            int AssignedDraw,int ProjectileSpeed,int SnapshotEvery,int FingerprintEvery,CrossingRule[] Rules,
            CrossingDeposit[] Deposits,CrossingPoint[] Actors,CrossingPoint Founder);

        private const int CrossingOpeningInputs=3;
        private const int CrossingPreparationVersion=1;

        private static CrossingInputs RecordedCrossingInputs(int bank) => bank switch
        {
            0 => new(0,615,9,27,1,-631999,-605999,5,21,22,23,24,25,27,26,28,
                new(74819,-597180),new(61300,-590000),new(39181,-632818),new(41181,-644818),
                new(62000,-590000),new(61300,-586400),new(62600,-593600)),
            1 => new(1,615,9,27,0,-631999,-605999,6,22,21,24,23,26,28,25,27,
                new(31181,-640818),new(22700,-590000),new(66819,-605180),new(78819,-611180),
                new(22000,-590000),new(22700,-586400),new(21400,-593600)),
            _ => throw new ArgumentOutOfRangeException(nameof(bank))
        };

        private static (int Id,int Seat,Hull Kind,bool Loaded)[] CrossingStageActors(CrossingInputs inputs)
        {
            int own=inputs.Bank,rival=1-own;
            return new[]
            {
                (inputs.Builder,own,Hull.Worker,false),(inputs.Other,rival,Hull.Worker,false),
                (inputs.Gun,own,Hull.Heavy,false),(inputs.Enemy,rival,Hull.Heavy,false),
                (inputs.Guard,own,Hull.Patrol,false),(inputs.Load,own,Hull.Worker,true),
                (inputs.Exposed,rival,Hull.Worker,false),(inputs.Witness,rival,Hull.Scout,false)
            };
        }

        internal static (Duel Game,CrossingInputs Inputs) AuthorRecordedCrossing(int bank,RecordedMatch cut)
        {
            var inputs=RecordedCrossingInputs(bank);
            Require(cut.Seed==inputs.Seed && cut.Staged && cut.StartTick==0 && cut.EndTick==0 &&
                cut.InputCount==CrossingOpeningInputs && cut.Marks[^1].Applied==CrossingOpeningInputs,
                "Tactical crossing needs the staged opening before the first paid order");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Tick==0 && ready.Seat==seat && ready.Origin==InputOrigin.Player &&
                    ready.Accepted && ready.Order.Same(new Directive(Maneuver.Commit,1)),
                    $"Tactical crossing lost the original commitment for seat {seat}");
            }
            var staged=cut.Input(CrossingOpeningInputs-1);
            Require(staged.Tick==0 && staged.Origin==InputOrigin.Fixture && staged.Accepted,
                "Tactical crossing lost the original staged encounter");
            var opening=cut.Open(0,0);
            var earlier=opening.VerifiedGame;
            var terrain=earlier.CheckpointTerrain;
            Require(terrain.MatchesDraw(inputs.Seed,false,earlier.Config.CoverCount) && terrain.HasPrivateDeposits &&
                terrain.Scale.PhysicalRevision==RidgeScale.Default.PhysicalRevision,
                "Tactical crossing changed its recorded authority");
            var rules=Enumerable.Range(0,RidgeConfig.Count)
                .Select(i=>new CrossingRule(RidgeConfig.Setting(i).Key,earlier.Config[i])).ToArray();
            var deposits=Enumerable.Range(0,terrain.SiteTotal).Select(id=>
            {
                var site=terrain.Site(id);
                return new CrossingDeposit(id,site.X,site.Y,terrain.DepositYield(id));
            }).ToArray();

            opening.Advance(0,CrossingOpeningInputs);
            var game=opening.VerifiedGame;
            var reports=new[]{game.View(0),game.View(1)};
            CrossingPoint Position(int seat,int id)
            {
                var actor=reports[seat].ReportedContact(id) ??
                    throw new InvalidOperationException($"Missing recorded crossing actor {id}.");
                return new(actor.X,actor.Y);
            }
            // The original constructors requested the default paired draw.
            // Both normally settled on draw 7 under their recorded deposits.
            var preparation=new CrossingPreparation(CrossingPreparationVersion,terrain.SurveyStamp,
                terrain.Scale.PhysicalRevision,0,game.StartDraw,earlier.GuardSpeedMmPerSecond,
                cut.SnapshotEvery,cut.FingerprintEvery,rules,deposits,
                CrossingStageActors(inputs).Select(actor=>Position(actor.Seat,actor.Id)).ToArray(),
                Position(bank,inputs.Founder));
            inputs=inputs with { Preparation=preparation };
            Require(opening.Applied==CrossingOpeningInputs && AtRecordedCrossingCut(game,inputs,bank),
                $"Tactical crossing restored the wrong occupied opening for seat {bank}");
            return (game,inputs);
        }

        internal static (Duel Game,CrossingInputs Inputs) RegenerateRecordedCrossing(CrossingInputs inputs)
        {
            var preparation=inputs.Preparation ??
                throw new InvalidOperationException("Missing recorded tactical opening preparation.");
            var actors=CrossingStageActors(inputs);
            Require((inputs with { Preparation=null })==RecordedCrossingInputs(inputs.Bank) &&
                preparation.Version==CrossingPreparationVersion && preparation.RequestedDraw==0 &&
                preparation.AssignedDraw==7 && preparation.Scale==RidgeScale.Default.PhysicalRevision &&
                preparation.Actors.Length==actors.Length,"Changed tactical crossing preparation");
            var rulesByKey=preparation.Rules.ToDictionary(rule=>rule.Key,rule=>rule.Value,StringComparer.Ordinal);
            Require(rulesByKey.Count==RidgeConfig.Count,"Changed tactical crossing rules catalogue");
            var values=Enumerable.Range(0,RidgeConfig.Count).Select(i=>rulesByKey[RidgeConfig.Setting(i).Key]).ToArray();
            Require(RidgeConfig.TryCreate(values,out var rules),"Invalid tactical crossing rules");
            var survey=RidgeMap.Generate(inputs.Seed,coverCount:rules.CoverCount);
            Require(survey.SurveyStamp==preparation.Survey,"Tactical crossing survey changed");
            var authority=survey.WithDeposits(preparation.Deposits.Select(row=>(row.Id,row.X,row.Y)).ToArray(),
                host:true,yields:preparation.Deposits.Select(row=>row.Yield).ToArray());
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,rules,false,authority,
                preparation.RequestedDraw,freePlacement:true,guardProjectileSpeed:preparation.ProjectileSpeed);
            // The retained source began at the opening cursor of a staged
            // history. Keep that origin and the opening knowledge it owns.
            game.MarkStagedFixture(inputs.Seed);
            game.Record(preparation.SnapshotEvery,preparation.FingerprintEvery,watch:true,seed:inputs.Seed);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.StartDraw==preparation.AssignedDraw,
                "Tactical crossing changed its committed deployment");
            using(new Scenario.Edit(game))
            {
                for(int i=0;i<actors.Length;i++)
                {
                    var actor=actors[i];
                    var point=preparation.Actors[i];
                    Require(game.OpenProjectStand(actor.Kind,point.X,point.Y) &&
                        game.StageCrossingActor(actor.Seat,actor.Kind,point.X,point.Y,actor.Loaded)==actor.Id,
                        $"Changed tactical crossing stand for actor {actor.Id}");
                }
                game.StageReach(inputs.Founder,(preparation.Founder.X,preparation.Founder.Y));
            }
            Require(AtRecordedCrossingCut(game,inputs,inputs.Bank),"Regenerated the wrong tactical crossing opening");
            return (game,inputs);
        }

        internal static void VerifyRecordedCrossingRegeneration(CrossingInputs inputs,RecordedMatch original)
        {
            var (live,_)=RegenerateRecordedCrossing(inputs);
            using var recording=live.Recording!;
            var regenerated=recording.Capture();
            regenerated.Verify();
            Require(regenerated.StartTick==original.StartTick && regenerated.EndTick==original.EndTick &&
                regenerated.InputCount==original.InputCount && regenerated.Seed==original.Seed,
                $"Crossing recording cursor changed: ticks {original.StartTick}..{original.EndTick} -> " +
                $"{regenerated.StartTick}..{regenerated.EndTick}, operations {original.InputCount} -> " +
                $"{regenerated.InputCount}, same seed={original.Seed==regenerated.Seed}");
            Require(regenerated.StagedAtStart==original.StagedAtStart,
                "MatchRecording changed the original staged opening flag");

            void RequireCheckpoint(bool same,int applied)
            {
                if(same) return;
                var a=original.Open(0,applied).VerifiedGame;
                var b=regenerated.Open(0,applied).VerifiedGame;
                var first=a.SaveState().AsSpan().SequenceEqual(b.SaveState()) ?
                    "Duel.WriteState sizes and bytes agree after restore" : a.FirstDifference(b).Name;
                throw new InvalidOperationException($"Tactical crossing checkpoint differs at cursor 0/{applied}: " +
                    $"{first} (Duel.WriteState, RidgeMap.Layers, ActorState).");
            }

            RequireCheckpoint(regenerated.Marks[0].Hash.AsSpan().SequenceEqual(original.Marks[0].Hash),0);
            for(int i=0;i<original.InputCount;i++)
            {
                var a=original.Input(i);
                var b=regenerated.Input(i);
                bool sameOrder=a.Order.Same(b.Order),samePayload=a.Data.AsSpan().SequenceEqual(b.Data);
                Require(a.Tick==b.Tick && a.Seat==b.Seat && a.Origin==b.Origin &&
                    a.Accepted==b.Accepted && sameOrder && samePayload,
                    $"MatchInput {i} differs: {a.Origin}/{a.Order.Action} at {a.Tick}, accepted={a.Accepted} -> " +
                    $"{b.Origin}/{b.Order.Action} at {b.Tick}, accepted={b.Accepted}; " +
                    $"same seat={a.Seat==b.Seat}, order={sameOrder}, payload={samePayload}");
            }
            RequireCheckpoint(regenerated.FinalFingerprint==original.FinalFingerprint,CrossingOpeningInputs);
            Require(regenerated.Timeline.Knowledge.SameWindow(original.Timeline.Knowledge),
                $"Duel.WindowFacts differs at 0/0: opening bytes {original.Timeline.Knowledge.WindowBytes} -> " +
                $"{regenerated.Timeline.Knowledge.WindowBytes}");
            var expected=original.Open(0,CrossingOpeningInputs).VerifiedGame;
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                Require(SeatPacket(expected.View(seat)).AsSpan().SequenceEqual(SeatPacket(live.View(seat))),
                    $"Regenerated crossing changed seat {seat}'s information at the cut");
        }

        internal static bool AtRecordedCrossingCut(Duel game,CrossingInputs inputs,int bank)
        {
            if((inputs with { Preparation=null })!=RecordedCrossingInputs(bank) || game.Tick!=0 || game.StartDraw!=7 ||
                game.SourceSeed!=inputs.Seed || !game.AllActiveSeatsReady || !game.StagedSource ||
                !game.CanWatch || !game.Config.Fog) return false;

            int rival=1-bank;
            var own=game.View(bank);
            var away=game.View(rival);
            var map=own.Layout;
            var ground=game.OccupiedFixtureGround;
            bool Owns(DuelView view,int id,Hull kind) =>
                view.ReportedContact(id) is {} actor && actor.Seat==view.Seat && actor.Kind==kind && actor.HasOwnerFacts;
            return map.FreePlacement && map.Open(inputs.Entry) && ground.Open(inputs.Entry) &&
                !map.Open(inputs.Link) && !ground.Open(inputs.Link) &&
                map.CanBridge(inputs.Link,inputs.First,inputs.Far) && ground.CanBridge(inputs.Link,inputs.First,inputs.Far) &&
                Owns(own,inputs.Founder,Hull.Worker) && Owns(own,inputs.Builder,Hull.Worker) &&
                Owns(away,inputs.Other,Hull.Worker) && Owns(own,inputs.Gun,Hull.Heavy) &&
                Owns(away,inputs.Enemy,Hull.Heavy) && Owns(own,inputs.Guard,Hull.Patrol) &&
                Owns(own,inputs.Load,Hull.Worker) && Owns(away,inputs.Exposed,Hull.Worker) &&
                Owns(away,inputs.Witness,Hull.Scout) &&
                own.ReportedContact(inputs.Load)!.Cargo==7 && own.Delivered==0 &&
                own.Stock==game.Config.StartAlloy && away.Stock==game.Config.StartAlloy &&
                RidgeSiting.Probe(own,inputs.Founder,Hull.Base,inputs.Receiver.X,inputs.Receiver.Y).Length==0;
        }

        private static void TacticalCrossing(int bank)
        {
            var (d,inputs)=Scenario.Situation.Load<CrossingInputs>($"recorded-crossing-{bank}",startGameplay:false);
            var recording=d.Recording ?? throw new InvalidOperationException("Crossing situation has no continuing recording.");
            Require(AtRecordedCrossingCut(d,inputs,bank) && recording.InputCount==CrossingOpeningInputs,
                "Saved tactical crossing was not the occupied pre-order situation");
            static (int X,int Y) Position(CrossingPoint point)=>(point.X,point.Y);
            int seed=inputs.Seed,rival=1-bank,entry=inputs.Entry,link=inputs.Link,linkEnd=inputs.LinkEnd,
                first=inputs.First,far=inputs.Far;
            int founder=inputs.Founder,builder=inputs.Builder,other=inputs.Other,gun=inputs.Gun,enemy=inputs.Enemy,
                guard=inputs.Guard,load=inputs.Load,exposed=inputs.Exposed,witness=inputs.Witness;
            var receiver=Position(inputs.Receiver);
            var stand=Position(inputs.Stand);
            var lookout=Position(inputs.Lookout);
            var retreat=Position(inputs.Retreat);
            var cfg=d.Config;
            var map=d.View(bank).Layout;
            const int goods=7;
            var preview=map.WithGround(map.OpenMask.With(link),link,first,map.ClearedMask,farY:far);
            var exit=preview.Approach(link,linkEnd);
            int y=exit.Y;

            static bool Private(DuelView v)=>v.Units.All(c=>c.Seat==v.Seat ||
                c.Crew.Lineage==0 && c.EscortId==0 && c.Cargo==0 && !c.RouteHeld &&
                c.TargetX==c.X && c.TargetY==c.Y);
            // Decode each seat's wire stream with its own survey. Preserve
            // the complete snapshot bytes for the delivery comparison.
            int lastPacket=d.Tick;
            (DuelView Home,DuelView Away,byte[] HomeBytes,byte[] AwayBytes) Pair()
            {
                var left=PermitPacket(d,bank,out var a);
                var right=PermitPacket(d,rival,out var b);
                Require(a.Tick==d.Tick && b.Tick==d.Tick && a.Seat==bank && b.Seat==rival &&
                    Private(a) && Private(b),
                    $"Crossing {bank} mismatched tick or private crew leak at {d.Tick}");
                lastPacket=d.Tick;
                return (a,b,left,right);
            }

            // The opening duel outlasts the retained event tail. Read each
            // seat before any unread launch or impact drops out of its
            // stream. Leave each terminal packet for its exact assertion.
            const int packetInterval=BattleEvent.RetentionTicks-1;
            void PreserveEvents()
            {
                if(d.Tick-lastPacket>=packetInterval) Pair();
            }
            void FightUntil(int tick)
            {
                while(lastPacket+packetInterval<tick)
                {
                    Advance(d,Math.Max(0,lastPacket+packetInterval-d.Tick));
                    Pair();
                }
                Advance(d,tick-d.Tick);
            }
            void WaitFor(int ticks,Func<bool> reached,string failure) =>
                Until(d,ticks,()=>
                {
                    if(reached()) return true;
                    PreserveEvents();
                    return false;
                },failure);

            var start=Pair();
            int price=cfg.BridgePrice(start.Home.Own,true), duration=cfg.BridgeTicks(start.Home.Own,true);
            int balance=cfg.StartAlloy-price-cfg.Price(Hull.Base);
            Require(start.Home.Layout.FreePlacement &&
                first!=map.SpanNearY(link) && !start.Home.Layout.Open(link),"Expected an unbuilt free crossing");
            Order(d,bank,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,bank,Maneuver.PlaceBase,founder,receiver.X,receiver.Y);
            CheckPermit(d,bank,RidgeBridgePermit.Place(map,builder,link,first,far),true);
            Order(d,bank,Maneuver.Attack,guard,exposed);
            bool UnknownLink(DuelView v)=>!v.Layout.Open(link) && !v.Passages[link].Seen &&
                v.Passages[link].Builder==0 && v.Passages[link].Y==map.SpanNearY(link) &&
                v.Passages[link].FarY==map.SpanFarY(link);
            bool ExactLink(DuelView v)=>v.Layout.Open(link) &&
                v.Layout.SpanNearY(link)==first && v.Layout.SpanFarY(link)==far;
            string Link(DuelView v)
            {
                var r=v.Passages[link];
                return $"open={r.Open} seen={r.Seen} endpoints={r.Y}/{r.FarY} builder={r.Builder} work={r.Left}/{r.Total} stock={v.Stock}";
            }
            FightUntil(duration-1);
            var work=Pair();
            Require(!work.Home.Layout.Open(link) && work.Home.Passages[link].Builder==builder &&
                work.Home.Passages[link].Left==1 && work.Home.Stock==balance &&
                UnknownLink(work.Away) && work.Away.Stock==cfg.StartAlloy,
                $"Free bridge quote or hidden construction at {d.Tick}: owner {Link(work.Home)}, rival {Link(work.Away)}");
            d.Step();
            var installed=Pair();
            Require(ExactLink(installed.Home) && installed.Home.Stock==balance && UnknownLink(installed.Away) &&
                installed.Away.Stock==cfg.StartAlloy,
                $"Completion changed hidden crossing or charges at {d.Tick}: owner {Link(installed.Home)}, rival {Link(installed.Away)}; " +
                $"observer={d.CrossingDeckObserver(rival,d.OccupiedFixtureGround,link) ?? "none"}");
            March(d,bank,builder,stand);
            int builderDeadline=d.Tick+OrderedTravelTicks(d,bank,builder,stand)+Duel.Rate;
            March(d,rival,witness,lookout);
            WaitFor(OrderedTravelTicks(d,rival,witness,lookout)+Duel.Rate,()=>At(Actor(d,rival,witness),lookout),
                $"Rival scout failed to reach the field crossing lookout on {map.Code}");
            var open=Pair();
            Require(ExactLink(open.Home) && ExactLink(open.Away) && open.Away.Passages[link].Seen &&
                open.Home.Stock==balance && open.Away.Stock==cfg.StartAlloy,
                $"Wrong discovered endpoints or charge at {d.Tick}: owner {Link(open.Home)}, rival {Link(open.Away)}");
            March(d,rival,witness,retreat);

            // Keep the original opening deadline for commission, earning
            // and withdrawal. The builder owes a separate, measured walk
            // from the newly built field link to the original landing.
            int period=cfg.Period(Hull.Heavy);
            int openingDeadline=cfg.WeatherTicks-2-3*period;
            Require(d.Tick<=openingDeadline,"Post-completion discovery ran past the opening deadline");
            FightUntil(openingDeadline);
            var earned=Pair();
            var veteran=earned.Home.Units.Single(c=>c.Id==guard).Crew;
            Require(earned.Home.HomeWorks.Online && earned.Home.Units.Any(c=>c.Seat==bank &&
                c.Kind==Hull.Base && c.BuildTicks==0 && c.X==receiver.X && c.Y==receiver.Y),
                "Commissioning incomplete before the return");
            Require(At(earned.Away.Units.Single(c=>c.Id==witness),retreat),"Rival witness exposed the later approach by failing to withdraw");
            Require(veteran.Rank>0 && veteran.Lineage==guard &&
                veteran.Originals==CrewInfo.Size && veteran.Credits==1 && earned.Home.HonourRoll.Length==0 &&
                earned.Away.HonourRoll.Count(c=>c.Lineage==exposed && c.Members==0)==1,
                $"Patrol failed to earn one lethal credit by {d.Tick}: rank={veteran.Rank} credits={veteran.Credits} " +
                $"target={earned.Away.Units.Find(c=>c.Id==exposed)?.Health}");
            WaitFor(Math.Max(0,builderDeadline-d.Tick),()=>At(Actor(d,bank,builder),stand),
                $"Field crew never reached the original landing {stand} by {builderDeadline}");

            // Use the first day-to-rain transition that leaves time for
            // the four ordinary volleys after the whole encounter is ready.
            int cycle=cfg.WeatherTicks*RidgeTactics.Phases;
            int cycles=Math.Max(0,(d.Tick-openingDeadline+cycle-1)/cycle);
            int rainTick=cfg.WeatherTicks+cycles*cycle;
            FightUntil(rainTick-2-3*period);
            var ready=Pair();
            Require(ready.Home.HomeWorks.Online && ready.Home.Units.Any(c=>c.Seat==bank &&
                c.Kind==Hull.Base && c.BuildTicks==0 && c.X==receiver.X && c.Y==receiver.Y) &&
                At(ready.Away.Units.Single(c=>c.Id==witness),retreat) &&
                At(ready.Home.Units.Single(c=>c.Id==builder),stand) &&
                ready.Home.Units.Single(c=>c.Id==guard).Crew.Equals(veteran) &&
                ready.Home.Stock==balance && ready.Away.Stock==cfg.StartAlloy,
                $"Commission, witness withdrawal, landing, veteran or paid balance changed before {rainTick}");
            int rack=ready.Home.Own==Side.Custodians ? Math.Min(cfg.WorksRelease,ready.Home.HomeWorks.Rack) : 0;
            int total=goods+rack;
            Order(d,bank,Maneuver.Escort,guard,load);
            March(d,bank,load,Position(inputs.Goal));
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
            CheckPermit(d,rival,new Directive(Maneuver.Breach,enemy,entry),true);
            Order(d,bank,Maneuver.Attack,gun,enemy);
            Advance(d,3*period);
            var warning=Pair();
            var held=warning.Home.Units.Single(c=>c.Id==load);
            Require(d.Tick==rainTick-1 && RidgeTactics.Phase(cfg,d.Tick)==0 &&
                warning.Home.Passages[entry].Warning==cfg.CollapseTicks &&
                warning.Away.Passages[entry].Warning==cfg.CollapseTicks && held.RouteHeld && held.Cargo==goods &&
                warning.Away.Units.Single(c=>c.Id==enemy).Rounds==0 &&
                warning.Home.Events.Count(e=>e.Source==gun && e.Target==enemy)==3 &&
                warning.Home.Units.Single(c=>c.Id==gun).AttackId==enemy,
                $"Breach at {d.Tick} held={held.RouteHeld} warning={warning.Home.Passages[entry].Warning}");
            d.Step();
            var rain=Pair();
            Require(d.Tick==rainTick && RidgeTactics.Phase(cfg,d.Tick)==1 &&
                rain.Home.Units.All(c=>c.Id!=enemy) && rain.Home.Units.Single(c=>c.Id==gun).AttackId<0 &&
                rain.Away.Units.All(c=>c.Id!=gun) && rain.Away.Units.Single(c=>c.Id==enemy).Health>0 &&
                !d.Apply(bank,new Directive(Maneuver.Attack,gun,enemy)),"Rain left a legal target");
            Order(d,bank,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            FightUntil(d.Tick+cfg.CollapseTicks-1);
            var cut=Pair();
            var resumed=cut.Home.Units.Single(c=>c.Id==guard);
            Require(!cut.Home.Layout.Open(entry) && !cut.Away.Layout.Open(entry) &&
                cut.Home.Units.Single(c=>c.Id==load).RouteHeld && resumed.EscortId==load &&
                resumed.Standby==Standby.Ready && resumed.Crew.Equals(hurt.Crew),
                "Expected held load and automatic escort recovery after contact loss");

            // One replacement March for the carrier only. Leave the escort
            // assignment on the wounded veteran from the hit to the receipt.
            March(d,bank,load,exit);
            var redirect=Pair().Home.Units.Single(c=>c.Id==load);
            Require(!redirect.RouteHeld && redirect.State==Work.Move && (redirect.TargetX,redirect.TargetY)==exit,
                "Manual order failed to supersede the hold");
            int loadTick=0,guardTick=0,delivery=0;
            byte[] midspan=Array.Empty<byte>();
            bool returning=false;
            void OnDeck(int x,int row,ref int tick)
            {
                var paid=open.Home.Layout.Deck(link);
                if(!paid.Contains(x,row)) return;
                double along=paid.Along(x,row);
                if(tick==0 && (2*linkEnd-1)*(along-paid.Length*.5)>=0 &&
                    Math.Abs(along-paid.Length*.5)<=RidgeMap.BreakHalf) tick=d.Tick;
            }
            int limit=d.Tick+400000*Duel.Rate/cfg.Speed(Hull.Worker,start.Home.Own);
            while(d.Tick<limit && d.Winner<0)
            {
                PreserveEvents();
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
                    Require(!deck.Home.Layout.Open(entry) && deck.Home.Layout.Open(link) &&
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
            var home=paid.Home.Units.Single(c=>c.Seat==bank && c.Kind==Hull.Base && c.BuildTicks==0 &&
                c.X==receiver.X && c.Y==receiver.Y);
            Require(AtFace(home,(carrier.X,carrier.Y)),"Credit away from a receiving face");
            Require(paid.Home.HomeWorks.Rack==ready.Home.HomeWorks.Rack-rack && paid.Home.Delivered==total &&
                paid.Home.Units.Single(c=>c.Id==guard).Crew.Equals(hurt.Crew) &&
                paid.Away.Units.All(c=>c.Id!=load && c.Id!=guard),"Delivery, crew or fog");
            Order(d,bank,Maneuver.Stop,guard);
            Order(d,bank,Maneuver.Stop,load);
            Order(d,bank,Maneuver.Repair,load,guard);
            int deadline=d.Tick+20*Duel.Rate;
            while(d.Tick<deadline && d.Winner<0 && Actor(d,bank,guard).Health<hurt.Maximum)
            {
                PreserveEvents();
                d.Step();
            }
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

            // The two guns still occupy the damaged deck. Both orders
            // reserve alloy but neither side can start work through a gun.
            int cost=cfg.BridgePrice(start.Home.Own,false);
            int rivalCost=cfg.BridgePrice(start.Away.Own,false);
            int repairTicks=cfg.BridgeTicks(start.Home.Own,false);
            void Bid(Duel game)
            {
                CheckPermit(game,bank,new Directive(Maneuver.Engineer,builder,entry),true);
                CheckPermit(game,rival,new Directive(Maneuver.Engineer,other,entry),true);
                DuelView owner,opponent;
                if(game==d) (owner,opponent,_,_)=Pair();
                else (owner,opponent)=(PermitView(game,bank),PermitView(game,rival));
                Require(owner.Passages[entry].Builder==builder && opponent.Passages[entry].Builder==other &&
                    owner.Stock==recovery.Home.Stock-cost && opponent.Stock==cfg.StartAlloy-rivalCost,
                    "Two private escrows");
            }
            Bid(d);
            d.Step();
            var blocked=Pair();
            Require(Actor(d,bank,builder).Standby==Standby.Unsafe && Actor(d,rival,other).Standby==Standby.Unsafe &&
                blocked.Home.Passages[entry].Left==repairTicks &&
                blocked.Away.Passages[entry].Left==cfg.BridgeTicks(start.Away.Own,false),"Worked through occupied steel");
            Order(d,bank,Maneuver.Stop,builder);
            Order(d,rival,Maneuver.Stop,other);
            var refund=Pair();
            Require(refund.Home.Stock==recovery.Home.Stock && refund.Away.Stock==cfg.StartAlloy,
                "Blocked repair lost a reservation");

            // Withdraw on orders. Observe the winning crew from the field
            // crossing so the losing side sees the job, never its duration.
            var park=Position(inputs.Park);
            var observe=Position(inputs.Observe);
            // The newly commissioned HQ can now cover the retreat. Stand
            // it down after combat so both guns can leave on live orders.
            Order(d,bank,Maneuver.Stance,home.Id,(int)FirePolicy.Hold);
            Require(Actor(d,bank,home.Id).Fire==FirePolicy.Hold,
                "Forward HQ did not hold fire for the withdrawal");
            March(d,bank,gun,park);
            March(d,rival,enemy,observe);
            WaitFor(90*Duel.Rate,()=>At(Actor(d,bank,gun),park) && At(Actor(d,rival,enemy),observe),
                "Guns did not clear the damaged deck");
            var beforeHandoff=Pair().Away;
            Require(beforeHandoff.ReportedContact(builder)!=null,"No witness to contested repair");
            void CheckClaim(DuelView owner,DuelView opponent)
            {
                Require(owner.Passages[entry].Builder==builder && owner.Passages[entry].Side==bank &&
                    owner.Passages[entry].Left==repairTicks-1 &&
                    owner.Stock==recovery.Home.Stock-cost && opponent.Stock==cfg.StartAlloy &&
                    opponent.Units.Single(c=>c.Id==other).Standby==Standby.NoLane,
                    "Contested repair did not spend once, progress once, and refund the rival");
            }

            // Seeing the crew does not reveal work on steel the rival
            // cannot currently see. Exercise the same contest on this
            // naturally obscured cut without advancing the original game.
            if(bank==1 || !beforeHandoff.Passages[entry].Seen)
            {
                Require(!beforeHandoff.Passages[entry].Seen,"Eastern crossing lost its obscured-deck control");
                var hidden=d.CaptureCheckpoint().Restore();
                hidden.RestoreKnowledge(d.CaptureKnowledge());
                using var evidence=Scenario.Record(hidden,origin:"contested repair without deck sight");
                Bid(hidden);
                hidden.Step();
                var owner=PermitView(hidden,bank);
                var opponent=PermitView(hidden,rival);
                CheckClaim(owner,opponent);
                var prior=beforeHandoff.Passages[entry];
                var concealedDeck=opponent.Passages[entry];
                Require(opponent.ReportedContact(builder)!=null && !concealedDeck.Seen && concealedDeck.LastSeen==prior.LastSeen &&
                    concealedDeck.Built==prior.Built && concealedDeck.Open==prior.Open && concealedDeck.Y==prior.Y && concealedDeck.FarY==prior.FarY &&
                    concealedDeck.Builder==0 && concealedDeck.Side==-1 && concealedDeck.Left==0 && concealedDeck.Total==0,
                    "Rival saw the crew but learned work or fresh deck state through fog");
                evidence.Capture().Verify();
            }

            // Keep the public handoff assertion on a lawful observation
            // window for the same parked guns, crews, and damaged deck.
            WaitFor(cfg.WeatherTicks*RidgeTactics.Phases,()=>
            {
                var view=d.View(rival);
                return view.Passages[entry].Seen && view.ReportedContact(builder)!=null &&
                    RidgeTactics.Phase(cfg,d.Tick)==RidgeTactics.Phase(cfg,d.Tick+repairTicks);
            },"Rival never saw both the crew and damaged deck for the repair handoff");
            Bid(d);
            d.Step();
            var handoff=Pair();
            CheckClaim(handoff.Home,handoff.Away);
            Require(handoff.Away.Passages[entry].Seen && handoff.Away.Passages[entry].Builder==builder &&
                handoff.Away.Passages[entry].Side==bank && handoff.Away.Passages[entry].Left==0 &&
                handoff.Away.Passages[entry].Total==0,"Visible repair disclosed the wrong builder or private timing");
            Advance(d,repairTicks-1);
            var end=Pair();
            Require(end.Home.Layout.Open(entry) && end.Away.Layout.Open(entry) && end.Home.Layout.Open(link) &&
                end.Home.Delivered==total && end.Home.Stock==recovery.Home.Stock-cost && end.Away.Stock==cfg.StartAlloy,
                "Missing reopening or duplicate payment");
            // Reuse the live crossing, including the rejected rain order. Rewind
            // from the repaired deck to a point between checkpoints, then stop
            // just the carrier in a fork. Both branches retain the same crew.
            var bytes=recording.Capture().Encode();
            var archive=RecordedMatch.Read(bytes);
            archive.Verify();
            Require(archive.Inputs.TakeWhile(i=>i.Origin!=InputOrigin.Fixture)
                .Where(i=>i.Accepted && i.Order.Action==Maneuver.Commit).Select(i=>i.Seat).SequenceEqual(new[]{0,1}),
                "Crossing ambush preceded a legal two-seat deployment");
            Require(archive.Staged && archive.Seed==seed && archive.Inputs.Count(i=>i.Origin==InputOrigin.Fixture)==1 &&
                archive.Inputs.Any(i=>i.Tick==rain.Home.Tick && i.Order.Action==Maneuver.Attack && !i.Accepted),
                $"Crossing {bank} lost staging, seed or rejected rain order");
            var original=archive.Open(archive.EndTick);
            Require(original.Game.CanWatch,"Crossing recording lost its inspection audience");
            Require(original.Game.SaveState().SequenceEqual(d.SaveState()),$"Crossing {bank} reopening changed");
            original.Seek(loadTick-1);
            int checkpoint=original.RestoredTick;
            original.Advance(loadTick,archive.Position(loadTick));
            var fromRain=archive.Open(rain.Home.Tick,archive.Position(rain.Home.Tick,beforeOrders:true));
            Require(fromRain.RestoredTick==rain.Home.Tick,"Missing the captured rain checkpoint");
            fromRain.Advance(loadTick,archive.Position(loadTick));
            var stopped=archive.Fork(loadTick);
            Require(checkpoint>=rain.Home.Tick && checkpoint<loadTick && loadTick-1-checkpoint<archive.SnapshotEvery &&
                original.Game.SaveState().SequenceEqual(midspan) && fromRain.Game.SaveState().SequenceEqual(midspan) &&
                stopped.SaveState().SequenceEqual(midspan),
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
                SeatPacket(original.Game.View(bank)).SequenceEqual(paid.HomeBytes) &&
                SeatPacket(original.Game.View(rival)).SequenceEqual(paid.AwayBytes),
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
