#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Only the late position is staged. Both seats commit normally.
        // Use the same physical map, orders and fogged packets as a live match.
        internal void LastBanks(int seat, int alloy = 0)
        {
            using var edit = new Scenario.Edit(this);
            units.RemoveAll(u => u.Kind != Hull.Base);
            stock[seat] = alloy;
            stock[1 - seat] = rare[0] = rare[1] = 0;
            for (int i = 0; i < mined.Length; ++i) mined[i] = InitialDeposit(layout, Config, i, SeatCount);
            RefreshSeams();
            if (remaining.Any(n => n != 0)) throw new InvalidOperationException("Exhausted ending retained ore");
            RefreshBuildings();
        }

        internal bool LastBanksExhausted(int seat,int alloy) =>
            units.Count==RidgeCapacity.PairedSeats && units.All(u=>u.Kind==Hull.Base) &&
            stock[seat]==alloy && stock[1-seat]==0 && rare.All(n=>n==0) && remaining.All(n=>n==0);

        internal bool LastCutterCanReachHQ(int seat,int? cutter=null)
        {
            var hq=units.Single(u=>u.Seat==1-seat && u.Kind==Hull.Base);
            int reach=Config.Range(Hull.Cutter);
            if(cutter is int id)
            {
                var gun=Find(id) ?? throw new InvalidOperationException("Missing ending Cutter");
                if(gun.Seat!=seat || gun.Kind!=Hull.Cutter) throw new InvalidOperationException("Wrong ending Cutter");
                reach=Config.Fog ? Math.Min(gun.Range,FieldSight(gun,true)) : gun.Range;
            }
            return ReachesSea(CombatBody(hq),reach,Scale.For(sides[seat],Hull.Cutter).HalfY);
        }

        internal double LastPierSurfaceOverhang(int id)
        {
            var dock=Find(id) ?? throw new InvalidOperationException("Missing ending pier");
            if(dock.Kind!=Hull.Dock) throw new InvalidOperationException("Wrong ending pier");
            var obstacle=SiteOf(dock);
            var body=CombatBody(dock);
            double overhang=0;
            for(int i=0;i<body.Parts;i++)
            {
                var part=body.Part(i).Core;
                foreach(int dx in new[]{-part.LocalHalfX,part.LocalHalfX})
                foreach(int dy in new[]{-part.LocalHalfY,part.LocalHalfY})
                {
                    var corner=part.ToWorld(dx,dy);
                    overhang=Math.Max(overhang,obstacle.Distance(corner.X,corner.Y));
                }
            }
            return overhang;
        }

        internal bool LastPierHiddenObstruction(int seat,(int X,int Y) start,(int X,int Y) goal) =>
            RidgeFleet.Clear(TravelFor(seat),seat,start.X,start.Y,goal.X,goal.Y) &&
            !RidgeFleet.Clear(CurrentPassages,seat,start.X,start.Y,goal.X,goal.Y);

        internal int LastShoal(int seat)
        {
            using var edit = new Scenario.Edit(this);
            int node = layout.DrySites + seat;
            if (!layout.WetNode(node) || !layout.Active(Config, node) || mined[node] == 0)
                throw new InvalidOperationException("A finite submerged deposit is required");
            --mined[node];
            RefreshSeams();
            return node;
        }

        internal bool LastSiteFits(int owner,Hull kind,(int X,int Y) p) =>
            CurrentPassages.Fits(new RidgeSite(0,owner,kind,p.X,p.Y));

        internal int LastSite(int owner, Hull kind, (int X, int Y) p)
        {
            using var edit = new Scenario.Edit(this);
            if (!LastSiteFits(owner,kind,p))
                throw new InvalidOperationException($"No ground for {kind} at {p}");
            var site = RidgeAdd(owner, kind, p);
            RefreshBuildings();
            return site.Id;
        }

        internal void LastQualifications(int seat)
        {
            using var edit = new Scenario.Edit(this);
            study[seat].Delivered = Math.Max(Config.RequiredAlloy(1), Config.RequiredAlloy(3));
            study[seat].Rare = Math.Max(Config.RequiredRare(1), Config.RequiredRare(3));
            rare[seat] = Config.ProjectRare(1) + Config.ProjectRare(3) + Config.RareCost(Hull.Heavy);
        }
    }

    public static partial class DuelChecks
    {
        private const string EndingCaseFamily="DuelChecks.Endings.";

        private static void PrepareLastCoast(Duel d,int seat,int alloy)
        {
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Endings admission");
            d.LastBanks(seat,alloy);
        }

        private static Duel IsolatedCutterStart(RidgeMap survey,RidgeConfig cfg,int seat)
        {
            // A hidden Cutter can reach any coast the ending rule admits.
            // Choose a real paired deployment whose opposing HQ falls outside
            // even the full weapon envelope. Do not ask whether the game draws.
            var west=seat==0 ? Side.FarShore : Side.Custodians;
            for(int draw=0;draw<survey.PairedDrawCount;draw++)
            {
                Duel candidate;
                try
                {
                    candidate=new Duel(Arena.Ridge,west,RidgeSeats.OtherFaction(west),cfg,false,survey,draw);
                }
                catch(ArgumentException error) when(RidgeMap.IsUnavailable(error)) { continue; }
                if(candidate.LastCutterCanReachHQ(seat)) continue;
                Scenario.Record(candidate);
                PrepareLastCoast(candidate,seat,0);
                Require(!candidate.LastCutterCanReachHQ(seat),"Committed isolated HQ moved into Cutter range");
                return candidate;
            }
            throw new InvalidOperationException($"No admitted draw on {survey.Code} isolates the Cutter for seat {seat}.");
        }

        internal sealed record EndingStartInputs(int Seat,string Mode,ulong Survey,int Alloy);

        private static RidgeConfig EndingCoastRules() =>
            Preset((GridField("worksEnabled"),0),(GridField("renewTicks"),30),(GridField("Worker.alloy"),40));

        private static string EndingStartRecipe(int seat,string mode) => $"ending-{mode}-{seat}";

        private static readonly Lazy<RidgeScaleSnapshot> CompactEndingScale=new(()=>
        {
            var stock=RidgeScale.Default;
            // Both mirrored pairs assign Far Shore to the attacker.
            var gun=stock.For(Side.FarShore,Hull.Cutter);
            var ferry=stock.For(Side.Custodians,Hull.Ferry);
            return stock.With(new RidgeScaleEdit(gun.Key,width:2500,depth:5500),
                new RidgeScaleEdit(ferry.Key,width:4000,depth:8000));
        });

        private static readonly Lazy<RidgeScaleSnapshot> PierDenialScale=new(()=>
        {
            var stock=RidgeScale.Default;
            // The oversized Ferry supplies the shared exclusion radius, so
            // its pier also needs a slip long enough to berth that ferry.
            return stock.With(new RidgeScaleEdit("FS-Cutter",width:2500,depth:5500),
                new RidgeScaleEdit("CU-Ferry",depth:48000),
                new RidgeScaleEdit(stock.Site(Hull.Dock).Key,depth:72000));
        });

        internal static RidgeScaleSnapshot EndingStartScale(int seat,string mode) => mode switch
        {
            "guns-compact" => CompactEndingScale.Value,
            "pier-denied" or "pier-hidden" => PierDenialScale.Value,
            _ => RidgeScale.Default
        };

        private static (RidgeConfig Rules,int Alloy) EndingStudyRules(bool paid)
        {
            var cfg=Preset((GridField("worksEnabled"),0),(GridField("Heavy.alloy"),5),
                (GridField("doctrine.alloy"),10),(GridField("siege.alloy"),10),
                (GridField("doctrine.ticks"),30),(GridField("siege.ticks"),30));
            int cost=cfg.Price(Hull.Heavy)+cfg.ProjectAlloy(1)+cfg.ProjectAlloy(3);
            Require(cost<cfg.Price(Hull.Worker),"The study must be the last way out");
            return (cfg,paid ? cost : cost-1);
        }

        private static (RidgeConfig Rules,int Alloy) EndingStartRules(string mode)
        {
            var coast=EndingCoastRules();
            return mode switch
            {
                "coast" or "isolated-cutter" or "watch-ready" => (coast,0),
                "paid-surveyor" => (coast,coast.Price(Hull.Thimble)),
                "reserve-surveyor" => (RidgeConfig.Standard,0),
                "guns-tower" => (Preset((GridField("worksEnabled"),0),(GridField("rangePercent"),150)),0),
                "guns-short" or "guns-compact" => (Preset((GridField("worksEnabled"),0),(GridField("rangePercent"),50)),0),
                "pier-20000" => (Preset((GridField("worksEnabled"),0),(GridField("Cutter.rangeMm"),20000)),0),
                "pier-24000" => (Preset((GridField("worksEnabled"),0),(GridField("Cutter.rangeMm"),24000)),0),
                "pier-denied" => (Preset((GridField("worksEnabled"),0),(GridField("Cutter.rangeMm"),20000)),0),
                "pier-hidden" => (Preset((GridField("worksEnabled"),0),(GridField("Cutter.rangeMm"),24000),
                    (GridField("Cutter.sightMm"),24500),(GridField("highSight"),0)),0),
                "launch" => (coast,coast.Price(Hull.Cutter)),
                "study-short" => EndingStudyRules(paid:false),
                "study-paid" => EndingStudyRules(paid:true),
                "salvage" => (Preset((GridField("worksEnabled"),0),(GridField("salvagePercent"),50)),0),
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
        }

        internal static (Duel Game,EndingStartInputs Inputs) AuthorEndingStart(int seat,string mode)
        {
            var (cfg,alloy)=EndingStartRules(mode);
            // Only the resized denial case needs the wide survey's open
            // water for its 74 m exit. Keep both stock paired surveys.
            bool compact=seat!=0 && mode is not ("pier-denied" or "pier-hidden");
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(615,compact).WithScale(EndingStartScale(seat,mode)));
            var west=seat==0 ? Side.FarShore : Side.Custodians;
            Duel game;
            if(mode is "isolated-cutter" or "guns-compact" or "pier-denied" or "pier-hidden")
                game=IsolatedCutterStart(survey,cfg,seat);
            else
            {
                game=mode=="watch-ready" ? Scenario.Watch(west,cfg,survey,0).WatchFixture :
                    Scenario.Open(Arena.Ridge,west,RidgeSeats.OtherFaction(west),cfg,false,survey);
                PrepareLastCoast(game,seat,alloy);
            }
            return (game,new EndingStartInputs(seat,mode,game.CheckpointSurvey.SurveyStamp,alloy));
        }

        internal static bool AtEndingStart(Duel game,EndingStartInputs inputs,int seat,string mode)
        {
            var (cfg,alloy)=EndingStartRules(mode);
            var west=seat==0 ? Side.FarShore : Side.Custodians;
            var scale=EndingStartScale(seat,mode);
            return inputs.Seat==seat && inputs.Mode==mode && inputs.Alloy==alloy &&
                game.Map==Arena.Ridge && game.SourceSeed==615 && game.Tick==0 && game.StagedSource &&
                game.CheckpointSurvey.SurveyStamp==inputs.Survey && game.Config.Equals(cfg) &&
                game.Winner==RidgeOutcome.Playing && game.AllActiveSeatsReady && game.CanWatch==(mode=="watch-ready") &&
                game.Scale.PhysicalRevision==scale.PhysicalRevision && game.Scale.PresentationRevision==scale.PresentationRevision &&
                game.Scale.Profile.Identity==scale.Profile.Identity &&
                game.Participants.SameAs(RidgeRoster.Pair(west,RidgeSeats.OtherFaction(west),false)) &&
                game.LastBanksExhausted(seat,alloy) &&
                (mode is not ("pier-denied" or "pier-hidden") || game.CheckpointSurvey.Span==0) &&
                (!(mode is "isolated-cutter" or "guns-compact" or "pier-denied" or "pier-hidden") ||
                    !game.LastCutterCanReachHQ(seat));
        }

        internal static void VerifyEndingStartHistory(Duel game,RecordedMatch cut) =>
            VerifyEndingHistory(game,cut,3);

        private static void VerifyEndingHistory(Duel game,RecordedMatch cut,int inputs)
        {
            Require(cut.StartTick==0 && cut.EndTick==game.Tick && cut.Staged && !cut.StagedAtStart &&
                cut.Seed==game.SourceSeed && cut.InputCount==inputs,"Last coast lost its original readiness and depleted state");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Tick==0 && ready.Seat==seat && ready.Origin==InputOrigin.Player &&
                    ready.Accepted && ready.Order.Same(Ready),"Last coast lost one real readiness order");
            }
            for(int i=2;i<inputs;i++)
            {
                var stage=cut.Input(i);
                Require(stage.Tick==0 && stage.Seat==-1 && stage.Origin==InputOrigin.Fixture && stage.Accepted,
                    "Last coast lost a staged precondition");
            }
        }

        private sealed class EndingCoast
        {
            private readonly string id;
            private readonly Duel.RecordingCheckpoint checkpoint;
            private readonly Duel.KnowledgeSnapshot knowledge;
            private readonly RidgeMap ground;
            internal readonly Duel Opening;

            internal EndingCoast(int seat,string mode="coast")
            {
                id=EndingStartRecipe(seat,mode);
                var (opening,_)=Scenario.Situation.Load<EndingStartInputs>(id,startGameplay:false);
                Opening=opening;
                checkpoint=Opening.CaptureCheckpoint();
                knowledge=Opening.CaptureKnowledge();
                ground=Opening.CheckpointTerrain.DepositGround();
            }

            internal Duel Branch(string leaf)
            {
                var branch=checkpoint.Restore();
                branch.RestoreKnowledge(knowledge);
                Scenario.Record(branch,openingTerrain:ground);
                Scenario.Situation.CompareBranch(id,branch,leaf);
                return branch;
            }

        }

        private static Duel ForkEnding(Duel source,string id,string leaf)
        {
            var cut=source.CaptureCheckpoint();
            var branch=cut.Restore();
            branch.RestoreKnowledge(source.CaptureKnowledge());
            Require(cut.State.SequenceEqual(branch.SaveState()) &&
                Enumerable.Range(0,source.SeatCount).All(seat=>
                    ObservationBytes(source.View(seat)).SequenceEqual(ObservationBytes(branch.View(seat)))),
                $"Last coast fork changed its live cargo or legal observation for {leaf}");
            Scenario.Record(branch,openingTerrain:source.CheckpointTerrain.DepositGround());
            Scenario.Situation.CompareBranch(id,branch,leaf);
            return branch;
        }

        private static void ObserveEnding(string leaf,DuelView view)
        {
            var outcome=view.Outcome;
            Scenario.ObserveOutcome(leaf,new { Finish=outcome.Finish.ToString(),
                Winner=outcome.Finish==RidgeFinish.Victory ? (int?)outcome.Seat : null,
                view.DeadPosition, view.Tick },casePrefix:"RIDGE_ROLES."+EndingCaseFamily);
        }

        private static void SharedDead(Duel match, string name)
        {
            int due = match.Tick + 1;
            match.Step();
            foreach (int seat in new[] { 0, 1 })
            {
                var v = ShelterPacket(match, seat);
                Require(v.Winner == RidgeOutcome.Draw && v.DeadPosition && v.Tick == due, $"No shared dead position after {name}");
                Require(!match.Apply(seat, new Directive(Maneuver.Concede)), $"Late command changed {name}");
            }
            match.Step();
            Require(match.Winner == RidgeOutcome.Draw && match.Tick == due, $"Terminal tick moved after {name}");
        }

        private static void LastPassengers(int seat,EndingCoast coast)
        {
            string leaf=$"LastPassengers/seat-{seat}";
            var d=coast.Branch(leaf);
            var opening=d.View(seat);
            var shore=FleetLanding(opening.Layout,seat);
            int boat = d.FleetActor(seat, Hull.Ferry, shore.LandingBerth);
            int hand = d.FleetActor(seat, Hull.Worker, shore.Landing, loaded: true);
            int speed=Actor(d,seat,hand).Speed;
            int walk=(RidgeGangway.Length(opening.Own,0,d.Scale)*Duel.Rate+speed-1)/speed;
            using var gameplay=Scenario.TimedGameplay(d,leaf);
            Order(d, seat, Maneuver.Shelter, hand, boat);
            Until(d,RidgeGangway.OpenTicks+walk+2,
                ()=>d.View(seat).Residents.Any(r=>r.Id==hand && r.Host==boat && r.Ramp==0),
                "Last passenger never boarded");
            d.Step();
            var held = ShelterPacket(d, seat);
            Require(held.Winner < 0 && held.Residents.Single().Id == hand &&
                held.Units.All(u => u.Kind is Hull.Base or Hull.Ferry) &&
                ShelterPacket(d, 1 - seat).Residents.Length == 0, "Last passenger lost or disclosed");
            Order(d, seat, Maneuver.Evacuate, boat, hand);
            Until(d,walk+2,()=>d.View(seat).Residents.Length==0,"Last passenger never evacuated");
            Require(d.Winner < 0 && Actor(d, seat, hand).Cargo == 7 &&
                d.View(seat).Residents.Length == 0, "Valid evacuation, identity or cargo lost");
            ObserveEnding(leaf,d.View(seat));
            Console.WriteLine($"PASS Ending {leaf}");
        }

        internal sealed record EndingDeliveryInputs(int Seat,ulong Survey,int Node,int Dock,int Boat,int BerthX,int BerthY);

        internal static (Duel Game,EndingDeliveryInputs Inputs) AuthorEndingDelivery(int seat)
        {
            var (d,_)=AuthorEndingStart(seat,"coast");
            int node = d.LastShoal(seat);
            // Stage the skimmer on host ground. Its actual sight must
            // disclose the offshore fragment before it can be ordered.
            var src = d.ResourceFixtureMap.Site(node);
            var board=d.View(seat).Layout;
            ShoreSite? receiver=null;
            double distance=double.PositiveInfinity;
            var shoreSites=board.Coast.Beaches(src.X,src.Y,dock:true).Select(p=>(p.X,p.Y)).Distinct()
                .Select(p=>board.Coast.TryDock(p.X,p.Y,out var fitted) ? (ShoreSite?)fitted : null)
                .Where(p=>p.HasValue).Select(p=>p.GetValueOrDefault())
                .OrderBy(p=>Battlefield.Length(src.X-p.Berth.X,src.Y-p.Berth.Y));
            foreach(var fitted in shoreSites)
            {
                var berth=fitted.Berth;
                if(Battlefield.Length(src.X-berth.X,src.Y-berth.Y)>=distance) break;
                if(!RidgeSiting.FitsDock(board,RidgeSiting.Site(board,0,seat,Hull.Dock,fitted.X,fitted.Y,fitted.Heading)) ||
                    !RidgeFleet.CanLaunch(board,fitted,seat)) continue;
                var exit=fitted.Exit;
                var route=RidgeFleet.Route(board,src.X,src.Y,exit.X,exit.Y,seat);
                if(route==null) continue;
                double length=RidgeStanding.RouteLength(src.X,src.Y,route)+Battlefield.Length(exit.X-berth.X,exit.Y-berth.Y);
                if(length>=distance) continue;
                receiver=fitted;
                distance=length;
            }
            var shore=receiver ?? throw new InvalidOperationException($"No fitted receiver reachable from shoal {node} on {board.Code}");
            int dock = d.FleetActor(seat, Hull.Dock, (shore.X, shore.Y));
            int boat = d.FleetActor(seat, Hull.Skimmer, (src.X, src.Y));
            return (d,new EndingDeliveryInputs(seat,d.CheckpointSurvey.SurveyStamp,node,dock,boat,shore.Berth.X,shore.Berth.Y));
        }

        internal static bool AtEndingDelivery(Duel d,EndingDeliveryInputs x,int seat)
        {
            if(x.Seat!=seat || x.Survey!=d.CheckpointSurvey.SurveyStamp || d.SourceSeed!=615 ||
                d.Tick!=0 || !d.StagedSource || !d.AllActiveSeatsReady || d.Winner!=RidgeOutcome.Playing ||
                !d.Config.Equals(EndingCoastRules())) return false;
            var field=d.ResourceFixtureMap;
            if(x.Node!=field.DrySites+seat || !field.WetNode(x.Node) || d.SeamStock(x.Node)!=1) return false;
            var src=field.Site(x.Node);
            var view=d.View(seat);
            var boat=view.Units.SingleOrDefault(a=>a.Id==x.Boat && a.Seat==seat && a.Kind==Hull.Skimmer);
            var dock=view.Units.SingleOrDefault(a=>a.Id==x.Dock && a.Seat==seat && a.Kind==Hull.Dock);
            return view.Stock==0 && d.View(1-seat).Stock==0 && boat is { Cargo:0, State:Work.Idle } &&
                At(boat,(src.X,src.Y)) && dock is { BuildTicks:0 } &&
                field.Coast.TryDock(dock.X,dock.Y,out var shore,heading:dock.Heading) && shore.Berth==(x.BerthX,x.BerthY);
        }

        internal static void VerifyEndingDeliveryHistory(Duel game,RecordedMatch cut) =>
            VerifyEndingHistory(game,cut,6);

        private static void LastDelivery(int seat)
        {
            string id=$"ending-delivery-{seat}";
            string leaf=$"LastDelivery/seat-{seat}";
            var (d,x)=Scenario.Situation.Load<EndingDeliveryInputs>(id,startGameplay:false);
            int node=x.Node,dock=x.Dock,boat=x.Boat;
            var src=d.ResourceFixtureMap.Site(node);
            var berth=(X:x.BerthX,Y:x.BerthY);
            using(Scenario.TimedGameplay(d,leaf+"/loading"))
            {
                d.Step();
                var sight = d.View(seat);
                Require(d.Winner < 0 && sight.Observed(node) && sight.Remaining[node] == 1 &&
                    sight.Layout.TrySite(node,out var known) && known == src, "A legal offshore claim drew or lost its survey");
                Order(d, seat, Maneuver.Gather, boat, node);
                Until(d, 5 * Duel.Rate, () => Actor(d, seat, boat).Cargo == 1, "Final ore never lifted");
                var held = ShelterPacket(d, seat);
                Require(held.Winner < 0 && held.Stock == 0 && held.Remaining[node] == 0,
                    "Final offshore fragment drew or paid in transit");
                Order(d, seat, Maneuver.Stop, boat);
                d.Step();
                Require(d.Winner < 0, "Stopping a loaded boat forfeited the last receipt");
                Order(d, seat, Maneuver.Gather, boat, node);
                Require(d.HarvestSample(boat).Receiver==dock,"Final load did not reserve the fitted berth");
                ObserveEnding($"{leaf}/loading",d.View(seat));
                Console.WriteLine($"PASS Ending {leaf}/loading");
            }
            int returnTicks=Voyage(d,seat,boat,berth);
            var lost=ForkEnding(d,id,leaf+"/lost-dock");
            using(Scenario.TimingFixture(lost)) lost.StrikeSite(dock);
            using(Scenario.TimedGameplay(lost,leaf+"/lost-dock"))
            {
                SharedDead(lost,"last receiver lost with cargo at sea");
                Require(Actor(lost,seat,boat).Cargo==1 && lost.View(seat).Stock==0,
                    "Lost receiver paid a stranded load");
                ObserveEnding($"{leaf}/lost-dock",lost.View(seat));
                Console.WriteLine($"PASS Ending {leaf}/lost-dock");
            }
            using var gameplay=Scenario.TimedGameplay(d,leaf+"/retained-dock");
            Until(d,returnTicks,()=>d.Winner>=0,"Bad last-berth settlement");
            var paid=ShelterPacket(d,seat);
            Require(paid.Winner==RidgeOutcome.Draw && paid.DeadPosition && paid.Stock==1 && paid.Delivered==1 &&
                Actor(d,seat,boat).Cargo==0 && At(Actor(d,seat,boat),berth) &&
                ShelterPacket(d,1-seat).DeadPosition,"Ending must follow one physical ore credit");
            ObserveEnding($"{leaf}/retained-dock",paid);
            Console.WriteLine($"PASS Ending {leaf}/retained-dock");
        }

        private static (ShoreSite Shore,(int X,int Y) Lot) LastGunShore(Duel game,int seat,bool fromShip)
        {
            var sailor=game.View(seat);
            var ground=game.View(1-seat);
            var map=sailor.Layout;
            Hull facility=fromShip ? Hull.Depot : Hull.Tower;
            Hull vessel=fromShip ? Hull.Cutter : Hull.Ferry;
            Hull shooter=fromShip ? vessel : facility;
            int range=game.Config.Range(shooter);
            int sight=RidgeAdvance.Sight(fromShip ? sailor : ground,shooter);
            var size=map.Scale.Site(facility);
            var home=map.Pad(sailor.HomePad);
            foreach(var shore in map.Coast.Beaches(home.X,home.Y,dock:false))
            {
                var start=shore.Exit;
                var berth=shore.LandingBerth;
                if(!RidgeFleet.Clear(map,seat,start.X,start.Y,berth.X,berth.Y)) continue;
                var hull=RidgeBody.From(vessel,berth.X,berth.Y,0,-shore.DX,-shore.DY,sailor.Own,map.Scale);
                var normal=shore.Normal;
                int lip=(int)Math.Ceiling(Math.Abs(normal.X)*size.HalfX+Math.Abs(normal.Y)*size.HalfY);
                for(int depth=lip+1;depth<=lip+range;depth+=RidgeMap.StationStep/2)
                {
                    var lot=shore.At(-depth);
                    var body=RidgeBody.From(facility,lot.X,lot.Y,0,0,0,ground.Own,map.Scale);
                    var shot=fromShip ? hull.To(body) : body.To(hull);
                    if(!shot.Within(map,range)) continue;
                    if(fromShip ?
                        CrossingGap(start,body.Nearest(start.X,start.Y))<=RidgeTactics.MaximumSight(game.Config,sight) ||
                        !RidgeBody.Point(berth.X,berth.Y).To(body).Within(map,sight) :
                        CrossingGap(lot,start)<=range+map.Scale.For(sailor.Own,vessel).HalfY+body.Radius ||
                        !RidgeBody.Point(lot.X,lot.Y).To(hull).Within(map,sight)) continue;
                    if(game.LastSiteFits(1-seat,facility,lot)) return (shore,lot);
                }
            }
            throw new InvalidOperationException($"No fitted {facility} firing approach on {map.Code} for seat {seat}");
        }

        private static void LastGuns(int seat,ShoreSite shore,EndingCoast coast)
        {
            string leaf=$"LastGuns/seat-{seat}";
            var d=coast.Branch(leaf+"/ship-v-land");
            int owner=1-seat;
            var (attack,depotLot)=LastGunShore(d,seat,fromShip:true);
            int depot = d.LastSite(owner, Hull.Depot, depotLot);
            int cutter = d.FleetActor(seat, Hull.Cutter, attack.Exit);
            using(Scenario.TimedGameplay(d,leaf+"/ship-v-land"))
            {
                d.Step();
                Require(d.Winner < 0 && ShelterPacket(d, seat).Units.All(c => c.Id != depot),
                    "A reachable hidden structure drew or became visible");
                March(d, seat, cutter, attack.LandingBerth);
                Until(d, 15 * Duel.Rate, () => d.View(seat).EventSerial > 0, "Last ship never fired on dry ground");
                Require(d.Winner < 0 && ShelterPacket(d, seat).Events.Any(e => e.Source == cutter && e.Target == depot),
                    "Legal shore broadside was not reported");
                ObserveEnding($"{leaf}/ship-v-land",d.View(seat));
                Console.WriteLine($"PASS Ending {leaf}/ship-v-land");
            }

            d=new EndingCoast(seat,"guns-tower").Branch(leaf+"/shore-v-boat");
            var (battery,towerLot)=LastGunShore(d,seat,fromShip:false);
            int tower = d.LastSite(owner, Hull.Tower, towerLot);
            int ferry = d.FleetActor(seat, Hull.Ferry, battery.Exit);
            using(Scenario.TimedGameplay(d,leaf+"/shore-v-boat"))
            {
                d.Step();
                Require(d.Winner < 0 && ShelterPacket(d, 1 - seat).EventSerial == 0,
                    "A shore battery could still engage");
                March(d, seat, ferry, battery.LandingBerth);
                Until(d, 15 * Duel.Rate, () => d.View(seat).EventSerial > 0, "Last boat evaded the shore battery");
                Require(ShelterPacket(d, 1 - seat).Events.Any(e => e.Source == tower && e.Target == ferry),
                    "Shore battery never fired");
                ObserveEnding($"{leaf}/shore-v-boat",d.View(1-seat));
                Console.WriteLine($"PASS Ending {leaf}/shore-v-boat");
            }

            d=coast.Branch(leaf+"/broadside-immediate");
            ferry = d.FleetActor(1 - seat, Hull.Ferry, shore.LandingBerth);
            cutter = d.FleetActor(seat, Hull.Cutter, shore.At(36000));
            using(Scenario.TimedGameplay(d,leaf+"/broadside-immediate"))
            {
                d.Step();
                Require(d.Winner<0 && ShelterPacket(d,seat).Events.Any(e=>e.Source==cutter && e.Target==ferry && e.Damage>0),
                    "The original 36 m placement did not report its immediate legal broadside");
                ObserveEnding($"{leaf}/broadside-immediate",d.View(seat));
                Console.WriteLine($"PASS Ending {leaf}/broadside-immediate");
            }

            d=coast.Branch(leaf+"/broadside");
            var own=d.View(seat);
            var foe=d.View(owner);
            int shipExtent=d.Scale.For(own.Own,Hull.Cutter).HalfY;
            int ferryExtent=d.Scale.For(foe.Own,Hull.Ferry).HalfY;
            int guns=d.Config.Range(Hull.Cutter);
            int beyond=Math.Max(guns+shipExtent,RidgeTactics.MaximumSight(d.Config,RidgeAdvance.Sight(own,Hull.Cutter)))+
                ferryExtent+2;
            var broadside=FleetShore(own.Layout,seat,p=>
            {
                var start=p.At(p.Marine.FerryDistance+beyond);
                var end=p.Exit;
                var target=p.LandingBerth;
                var aim=RidgeBody.From(Hull.Cutter,end.X,end.Y,0,-p.DX,-p.DY,own.Own,d.Scale);
                var hull=RidgeBody.From(Hull.Ferry,target.X,target.Y,0,1,0,foe.Own,d.Scale);
                return CrossingGap(end,target)>=p.Marine.Separation &&
                    RidgeFleet.Clear(own.Layout,seat,start.X,start.Y,end.X,end.Y) && aim.To(hull).Within(own.Layout,guns);
            });
            ferry=d.FleetActor(owner,Hull.Ferry,broadside.LandingBerth);
            cutter=d.FleetActor(seat,Hull.Cutter,broadside.At(broadside.Marine.FerryDistance+beyond));
            using(Scenario.TimedGameplay(d,leaf+"/broadside"))
            {
                d.Step();
                Require(d.Winner < 0 && d.View(seat).EventSerial == 0, "Opposing ships cannot settle early");
                March(d, seat, cutter, broadside.Exit);
                Until(d,Voyage(d,seat,cutter,broadside.Exit),()=>d.View(seat).EventSerial>0,"Last broadside never fired");
                Require(ShelterPacket(d, seat).Events.Any(e => e.Source == cutter && e.Target == ferry),
                    "Missing ship engagement");
                ObserveEnding($"{leaf}/broadside",d.View(seat));
                Console.WriteLine($"PASS Ending {leaf}/broadside");
            }

            d=new EndingCoast(seat,"guns-short").Branch(leaf+"/short-gun");
            var shortGuns=d.Config;
            ferry=d.FleetActor(owner,Hull.Ferry,shore.LandingBerth);
            cutter=d.FleetActor(seat,Hull.Cutter,shore.At(36000));
            var view=d.View(seat);
            var berth=shore.LandingBerth;
            var witness=shore.At(shore.Marine.FerryDistance+shore.Marine.Separation+2);
            var aim=RidgeBody.From(Hull.Cutter,witness.X,witness.Y,0,-shore.DX,-shore.DY,view.Own,d.Scale);
            Require(CrossingGap(berth,witness)>=shore.Marine.Separation &&
                RidgeFleet.Clear(view.Layout,seat,shore.At(36000).X,shore.At(36000).Y,witness.X,witness.Y) &&
                aim.To(RidgeBody.From(Actor(d,owner,ferry))).Within(view.Layout,shortGuns.Range(Hull.Cutter)),
                "The stock short gun needs a lawful fitted shot at vessel separation");
            using(Scenario.TimedGameplay(d,leaf+"/short-gun"))
            {
                d.Step();
                Require(d.Winner<0,"The stock short gun still has a legal shot");
                March(d,seat,cutter,witness);
                Until(d,10*Duel.Rate,()=>d.View(seat).EventSerial>0,"Stock short gun did not reach its legal shot");
                Require(ShelterPacket(d,seat).Events.Any(e=>e.Source==cutter && e.Target==ferry),"Missing stock short gun shot");
                ObserveEnding($"{leaf}/short-gun",d.View(seat));
                Console.WriteLine($"PASS Ending {leaf}/short-gun");
            }

            d=new EndingCoast(seat,"guns-compact").Branch(leaf+"/short-gun-separated");
            var compact=d.Scale;
            var compactShore=FleetShore(d.View(seat).Layout,seat);
            d.FleetActor(owner,Hull.Ferry,compactShore.LandingBerth);
            d.FleetActor(seat,Hull.Cutter,compactShore.At(36000));
            Require((long)shortGuns.Range(Hull.Cutter)+compact.For(view.Own,Hull.Cutter).HalfY+
                compact.For(d.View(owner).Own,Hull.Ferry).HalfY+2<compact.Marine.Separation,
                "Compact vessels still permit a short shot at minimum separation");
            using(Scenario.TimedGameplay(d,leaf+"/short-gun-separated"))
            {
                SharedDead(d,"short gun cannot reach across minimum hull separation");
                ObserveEnding($"{leaf}/short-gun-separated",d.View(seat));
                Console.WriteLine($"PASS Ending {leaf}/short-gun-separated");
            }
        }

        private static ShoreSite PierDenialShore(Duel game,int owner)
        {
            var map=game.View(owner).Layout;
            var home=FleetOrigin(map,owner);
            foreach(var shore in map.Coast.Beaches(home.X,home.Y,dock:true)
                .OrderBy(p=>(long)(p.X-home.X)*(p.X-home.X)+(long)(p.Y-home.Y)*(p.Y-home.Y)))
            {
                var dock=RidgeSiting.Site(map,0,owner,Hull.Dock,shore.X,shore.Y,shore.Heading);
                // Fits checks the installed slip, dry apron and actual work
                // faces, including side access when the centre is blocked.
                if(map.Fits(dock) && dock.Distance(shore.Exit.X,shore.Exit.Y)>map.Marine.HullRadius)
                    return shore;
            }
            var pier=RidgePier.For(map.Scale);
            throw new InvalidOperationException($"No fitted denial pier with a clear installed turn on {map.Code}: " +
                $"seat={owner}, wet={pier.WetLength}, exit={pier.ExitDistance}, radius={map.Marine.HullRadius}.");
        }

        private static void LastPierHidden(int seat)
        {
            string leaf=$"LastPier/seat-{seat}/24000-hidden";
            var game=new EndingCoast(seat,"pier-hidden").Branch(leaf);
            var shore=PierDenialShore(game,1-seat);
            int dock=game.FleetActor(1-seat,Hull.Dock,(shore.X,shore.Y));
            int cutter=game.FleetActor(seat,Hull.Cutter,shore.Exit);
            var pier=shore.Pier;
            int sight=game.Config.Sight(Hull.Cutter);
            int radius=shore.Marine.HullRadius;
            // The mouth is empty between the arms, while an abeam Cutter
            // can see the outside face from beyond the same exclusion.
            long mouth=(long)radius*radius+(long)pier.SlipHalf*pier.SlipHalf;
            Require(sight>radius+2 && (long)sight*sight<mouth,
                "Sight cannot distinguish the hidden mouth from the exposed flank");
            int step=game.Config.Speed(Hull.Cutter,game.View(seat).Own)/Duel.Rate;
            var goal=shore.At(pier.WetLength+radius-2*step);
            var physical=game.View(1-seat).Layout;
            int side=pier.DockHalf+radius+2;
            var flank=new[]{side,-side}.Select(along=>(
                Turn:shore.At(pier.ExitDistance+radius/3,along),
                Fire:shore.At(pier.WetLength-2*RidgeMap.ReliefPitch,along)))
                .First(p=>RidgeFleet.Clear(physical,seat,shore.Exit.X,shore.Exit.Y,p.Turn.X,p.Turn.Y) &&
                    RidgeFleet.Clear(physical,seat,p.Turn.X,p.Turn.Y,p.Fire.X,p.Fire.Y));
            using var gameplay=Scenario.TimedGameplay(game,leaf);
            game.Step();
            var initial=ShelterPacket(game,seat);
            Require(game.Config.Range(Hull.Cutter)==24000 && game.Winner==RidgeOutcome.Playing &&
                game.View(0).Stock==0 && game.View(1).Stock==0 &&
                !game.LastCutterCanReachHQ(seat,cutter) &&
                initial.Units.All(c=>c.Id!=dock) && initial.EventSerial==0 &&
                game.LastPierHiddenObstruction(seat,shore.Exit,goal),
                "The hidden pier must block a physically clear authorized order before disclosure");
            March(game,seat,cutter,goal);
            Until(game,5*Duel.Rate,()=>Actor(game,seat,cutter).RouteHeld,"Hidden slip was ignored");
            var held=ShelterPacket(game,seat);
            Require(game.Winner==RidgeOutcome.Playing && held.Units.All(c=>c.Id!=dock) &&
                held.EventSerial==initial.EventSerial,
                "Physical denial drew or exposed the unseen berth");
            March(game,seat,cutter,flank.Turn);
            Until(game,20*Duel.Rate,()=>At(Actor(game,seat,cutter),flank.Turn),"Held Cutter could not turn offshore");
            var turned=ShelterPacket(game,seat);
            Require(!Actor(game,seat,cutter).RouteHeld && turned.EventSerial==held.EventSerial,
                "Cutter did not recover its route, or fired before the flank approach");
            March(game,seat,cutter,flank.Fire);
            Until(game,40*Duel.Rate,()=>At(Actor(game,seat,cutter),flank.Fire),"Recovered Cutter could not come abeam");
            bool Hit() => ShelterPacket(game,seat).Events.Any(e=>e.Tick>turned.Tick && e.Source==cutter &&
                e.Target==dock && e.Damage>0);
            Until(game,game.Config.Period(Hull.Cutter)+1,Hit,"Recovered Cutter did not hit the exposed arm");
            ObserveEnding(leaf,game.View(seat));
            Console.WriteLine($"PASS Ending {leaf}");
        }

        private static void LastPier(int seat)
        {
            string denial=$"LastPier/seat-{seat}/20000";
            var blocked=new EndingCoast(seat,"pier-denied").Branch(denial);
            var view=blocked.View(seat);
            var blockedShore=PierDenialShore(blocked,1-seat);
            int blockedDock=blocked.FleetActor(1-seat,Hull.Dock,(blockedShore.X,blockedShore.Y));
            int blockedShip=blocked.FleetActor(seat,Hull.Cutter,blockedShore.Exit);
            // A separately rounded arm can extend beyond the collision
            // rectangle at an oblique shore. By convexity the farthest
            // corner bounds every damage point. Reserve two millimetres
            // for projecting that corner and a hull extremity to the grid.
            double overhang=blocked.LastPierSurfaceOverhang(blockedDock);
            int reach=blocked.Config.Range(Hull.Cutter);
            int keel=blocked.Scale.For(view.Own,Hull.Cutter).HalfY;
            Require(reach==20000 && blocked.Scale.Marine.HullRadius>reach+keel+overhang+2 &&
                !blocked.LastCutterCanReachHQ(seat,blockedShip),
                $"Dock or HQ still reachable at {reach} mm: {overhang:F2} mm damage overhang.");
            using(Scenario.TimedGameplay(blocked,denial))
            {
                SharedDead(blocked,"target pier excludes all firing positions");
                ObserveEnding(denial,blocked.View(seat));
                Console.WriteLine($"PASS Ending {denial}");
            }

            string stock=$"LastPier/seat-{seat}/20000-stock";
            var ordinary=new EndingCoast(seat,"pier-20000").Branch(stock);
            var ordinaryShore=FleetShore(ordinary.View(seat).Layout,seat);
            int ordinaryDock=ordinary.FleetActor(1-seat,Hull.Dock,(ordinaryShore.X,ordinaryShore.Y));
            int ordinaryShip=ordinary.FleetActor(seat,Hull.Cutter,ordinaryShore.Exit);
            using(Scenario.TimedGameplay(ordinary,stock))
            {
                ordinary.Step();
                Require(ordinary.Winner<0 && ShelterPacket(ordinary,seat).Events.Any(e=>
                    e.Source==ordinaryShip && e.Target==ordinaryDock && e.Damage>0),
                    "The stock 20 m pier shot must keep the match open");
                ObserveEnding(stock,ordinary.View(seat));
                Console.WriteLine($"PASS Ending {stock}");
            }

            LastPierHidden(seat);
            {
                string leaf=$"LastPier/seat-{seat}/24000";
                var d=new EndingCoast(seat,"pier-24000").Branch(leaf);
                var shore=FleetShore(d.View(seat).Layout,seat);
                int dock = d.FleetActor(1 - seat, Hull.Dock, (shore.X, shore.Y));
                var map = d.View(1 - seat).Layout;
                var broadside = new[] { 22000, -22000 }.Select(along =>
                    (Turn: shore.At(RidgeCoast.ExitDistance, along), Fire: shore.At(11000, along)))
                    .First(q => RidgeFleet.Clear(map, seat, shore.Exit.X, shore.Exit.Y, q.Turn.X, q.Turn.Y) &&
                        RidgeFleet.Clear(map, seat, q.Turn.X, q.Turn.Y, q.Fire.X, q.Fire.Y));
                int cutter = d.FleetActor(seat, Hull.Cutter, shore.Exit);
                using var gameplay=Scenario.TimedGameplay(d,leaf);
                d.Step();
                Require(d.Winner < 0, "An exposed broadside was overlooked");
                March(d, seat, cutter, broadside.Turn);
                Until(d, 20 * Duel.Rate, () => At(Actor(d, seat, cutter), broadside.Turn), "Turn abeam failed");
                int turned=d.Tick;
                March(d, seat, cutter, broadside.Fire);
                Until(d, 40 * Duel.Rate, () => At(Actor(d,seat,cutter),broadside.Fire),
                    "Cutter never reached the exposed berth");
                bool Hit() => ShelterPacket(d,seat).Events.Any(e=>e.Tick>turned && e.Source==cutter && e.Target==dock && e.Damage>0);
                Until(d, d.Config.Period(Hull.Cutter)+1, Hit, "Pier never entered reach");
                ObserveEnding(leaf,d.View(seat));
                Console.WriteLine($"PASS Ending {leaf}");
            }
        }

        internal sealed record EndingFacadeInputs(int Seat,int Seed,ulong Survey,int Range,
            int StartX,int StartY,int ShotX,int ShotY,int LotX,int LotY,int DeniedX,int DeniedY,int FaceX,int FaceY);

        private static RidgeConfig LastFacadeRules(int range) =>
            Preset((GridField("worksEnabled"),0),(GridField("renewTicks"),30),(GridField("Worker.alloy"),40),
                (GridField("Cutter.rangeMm"),range),(GridField("Cutter.sightMm"),40000));

        private static bool LastFacadeSeaClosed(RidgeCoast sea,RidgeSite lot,int range,int extent)
        {
            int gap=sea.Marine.StandOff;
            // Enclose every possible centre, including the shot-line's integer
            // rounding. Exclude whole cells by convex dry land before checking
            // only the remaining integer stations against the real hull bounds.
            int envelope=range+extent+2;
            int left=Math.Max(sea.Left+gap,lot.X-lot.HalfX-envelope);
            int right=Math.Min(sea.Right-gap,lot.X+lot.HalfX+envelope);
            int top=Math.Max(sea.Top+gap,lot.Y-lot.HalfY-envelope);
            int bottom=Math.Min(sea.Bottom-gap,lot.Y+lot.HalfY+envelope);
            if(left>right || top>bottom) return true;
            var land=sea.Land.ToArray().Where(p=>p.L-gap<=right && p.R+gap>=left &&
                p.T-gap<=bottom && p.B+gap>=top).ToArray();
            var cuts=sea.Cuts.ToArray().Where(c=>
            {
                var p=c.Bounds;
                return p.L-gap<=right && p.R+gap>=left && p.T-gap<=bottom && p.B+gap>=top;
            }).ToArray();
            var body=new RidgeBody(lot);
            bool Closed(int l,int t,int r,int b)
            {
                int dx=Math.Max(0,Math.Max(l-lot.X,lot.X-r)-lot.HalfX);
                int dy=Math.Max(0,Math.Max(t-lot.Y,lot.Y-b)-lot.HalfY);
                if((long)dx*dx+(long)dy*dy>(long)envelope*envelope) return true;
                foreach(var p in land)
                    if(l>=p.L-gap && r<=p.R+gap && t>=p.T-gap && b<=p.B+gap) return true;
                foreach(var cut in cuts)
                {
                    bool Dry(int x,int y)
                    {
                        double first=0,last=1;
                        return cut.Clip(x,y,0,0,gap,gap,true,ref first,ref last);
                    }
                    if(Dry(l,t) && Dry(l,b) && Dry(r,t) && Dry(r,b)) return true;
                }
                if(l==r && t==b)
                    return RidgeBody.Point(l,t,extent).To(body).Square>(long)range*range || !sea.Navigable(l,t);
                if(r-l>=b-t)
                {
                    int mid=l+(r-l)/2;
                    return Closed(l,t,mid,b) && Closed(mid+1,t,r,b);
                }
                int column=t+(b-t)/2;
                return Closed(l,t,r,column) && Closed(l,column+1,r,b);
            }
            return Closed(left,top,right,bottom);
        }

        internal static (Duel Game,EndingFacadeInputs Inputs) AuthorEndingFacade(int seat)
        {
            var west=seat==0 ? Side.FarShore : Side.Custodians;
            // Start with the original survey. The established standard
            // opening is also a valid source for this physical control.
            foreach(var (seed,alternate) in new[]{(615,seat!=0),(615,seat==0),
                (ScenarioRules.DefaultSeed,seat!=0),(ScenarioRules.DefaultSeed,seat==0)})
            {
                var survey=Scenario.Situation.Proposals(RidgeMap.Generate(seed,alternate));
                var sample=new Duel(Arena.Ridge,west,RidgeSeats.OtherFaction(west),EndingCoastRules(),false,survey);
                var view=sample.View(seat);
                var map=view.Layout;
                // The opposing seat also qualifies against the same surveyed
                // coastal witness. Rank the west draw first on a shared map.
                var home=map.Pad(sample.View(alternate==(seat!=0) ? seat : 0).HomePad);
                var size=map.Scale.Site(Hull.Clinic);
                int extent=map.Scale.For(view.Own,Hull.Cutter).HalfY;
                var ranges=Enumerable.Range(0,21).Select(i=>20000+500*i).OrderBy(r=>Math.Abs(r-24000)).ToArray();
                foreach(var p in map.Coast.Beaches(home.X,home.Y,dock:false))
                {
                    var start=p.Exit;
                    int near=0,far=p.Marine.FerryDistance;
                    if(!map.Coast.Navigable(p.LandingBerth.X,p.LandingBerth.Y)) continue;
                    while(far-near>1)
                    {
                        int mid=near+(far-near)/2;
                        var q=p.At(mid);
                        if(map.Coast.Navigable(q.X,q.Y)) far=mid;
                        else near=mid;
                    }
                    var shot=p.At(far);
                    if(!RidgeFleet.Clear(map,seat,start.X,start.Y,shot.X,shot.Y)) continue;
                    var gun=RidgeBody.From(Hull.Cutter,shot.X,shot.Y,0,shot.X-start.X,shot.Y-start.Y,view.Own,map.Scale);
                    int cx=Math.Sign(p.DX)*size.HalfX,cy=Math.Sign(p.DY)*size.HalfY;
                    int nx=Math.Abs(p.DX)>=Math.Abs(p.DY) ? Math.Sign(p.DX) : 0;
                    int ny=nx==0 ? Math.Sign(p.DY) : 0;
                    foreach(int range in ranges)
                    {
                        var face=p.At(far-range-extent);
                        // The lip, hull axis, and lattice each round by a
                        // fraction of a station. Check the adjacent cells.
                        for(int dx=-2;dx<=2;dx++)
                        for(int dy=-2;dy<=2;dy++)
                        {
                            var lot=(X:face.X-cx+dx,Y:face.Y-cy+dy);
                            var denied=(X:lot.X-nx,Y:lot.Y-ny);
                            var visible=new RidgeSite(0,1-seat,Hull.Clinic,lot.X,lot.Y,scale:map.Scale);
                            var hidden=new RidgeSite(0,1-seat,Hull.Clinic,denied.X,denied.Y,scale:map.Scale);
                            var line=gun.To(new RidgeBody(visible));
                            if(line.Square>(long)range*range ||
                                RidgeBody.Point(shot.X,shot.Y,extent).To(new RidgeBody(hidden)).Square<=(long)range*range ||
                                !sample.LastSiteFits(1-seat,Hull.Clinic,lot) ||
                                !sample.LastSiteFits(1-seat,Hull.Clinic,denied) ||
                                !line.Within(map,range) ||
                                !LastFacadeSeaClosed(map.Coast,hidden,range,extent)) continue;
                            var game=IsolatedCutterStart(survey,LastFacadeRules(range),seat);
                            var inputs=new EndingFacadeInputs(seat,seed,game.CheckpointSurvey.SurveyStamp,range,
                                start.X,start.Y,shot.X,shot.Y,lot.X,lot.Y,denied.X,denied.Y,line.TX,line.TY);
                            Require(AtEndingFacade(game,inputs,seat),"Facade author changed the measured shore or occupancy");
                            return (game,inputs);
                        }
                    }
                }
            }
            throw new InvalidOperationException($"No fitted adjacent 1 mm facade boundary for seat {seat}");
        }

        internal static bool AtEndingFacade(Duel game,EndingFacadeInputs x,int seat)
        {
            if(x.Seat!=seat || x.Seed is not (615 or ScenarioRules.DefaultSeed) || game.SourceSeed!=x.Seed ||
                x.Range<20000 || x.Range>30000 || x.Range%500!=0 || !game.Config.Equals(LastFacadeRules(x.Range)) ||
                game.CheckpointSurvey.SurveyStamp!=x.Survey || game.Tick!=0 || !game.StagedSource ||
                game.Winner!=RidgeOutcome.Playing || !game.AllActiveSeatsReady || !game.LastBanksExhausted(seat,0) ||
                game.LastCutterCanReachHQ(seat) || Math.Abs(x.LotX-x.DeniedX)+Math.Abs(x.LotY-x.DeniedY)!=1 ||
                !game.LastSiteFits(1-seat,Hull.Clinic,(x.LotX,x.LotY)) ||
                !game.LastSiteFits(1-seat,Hull.Clinic,(x.DeniedX,x.DeniedY))) return false;
            var view=game.View(seat);
            var map=view.Layout;
            var target=new RidgeBody(new RidgeSite(0,1-seat,Hull.Clinic,x.LotX,x.LotY,scale:map.Scale));
            var denied=new RidgeSite(0,1-seat,Hull.Clinic,x.DeniedX,x.DeniedY,scale:map.Scale);
            var gun=RidgeBody.From(Hull.Cutter,x.ShotX,x.ShotY,0,x.ShotX-x.StartX,x.ShotY-x.StartY,view.Own,map.Scale);
            var line=gun.To(target);
            return RidgeFleet.Clear(map,seat,x.StartX,x.StartY,x.ShotX,x.ShotY) &&
                (line.TX,line.TY)==(x.FaceX,x.FaceY) && line.Within(map,x.Range) &&
                RidgeBody.Point(x.ShotX,x.ShotY).To(target).Within(map,RidgeAdvance.Sight(view,Hull.Cutter)) &&
                RidgeBody.Point(x.ShotX,x.ShotY).To(RidgeBody.Point(x.LotX,x.LotY)).Square>(long)x.Range*x.Range &&
                LastFacadeSeaClosed(map.Coast,denied,x.Range,map.Scale.For(view.Own,Hull.Cutter).HalfY);
        }

        private static void LastFacade(int seat)
        {
            string id=$"ending-facade-{seat}";
            var (opening,x)=Scenario.Situation.Load<EndingFacadeInputs>(id,startGameplay:false);
            var checkpoint=opening.CaptureCheckpoint();
            var knowledge=opening.CaptureKnowledge();
            foreach(int offset in new[]{1,0})
            {
                string leaf=$"LastFacade/seat-{seat}/{offset}-mm";
                var d=checkpoint.Restore();
                d.RestoreKnowledge(knowledge);
                Scenario.Record(d,openingTerrain:opening.CheckpointTerrain.DepositGround());
                Scenario.Situation.CompareBranch(id,d,leaf);
                int clinic=d.LastSite(1-seat,Hull.Clinic,offset==0 ? (x.LotX,x.LotY) : (x.DeniedX,x.DeniedY));
                int ship=d.FleetActor(seat,Hull.Cutter,(x.StartX,x.StartY));
                using var gameplay=Scenario.TimedGameplay(d,leaf);
                if(offset!=0)
                {
                    SharedDead(d,"one millimetre beyond the last legal shot");
                    ObserveEnding(leaf,d.View(seat));
                    Console.WriteLine($"PASS Ending {leaf}");
                    continue;
                }
                d.Step();
                Require(d.Winner<0,"Clinic face in range lost to a draw");
                var shot=(X:x.ShotX,Y:x.ShotY);
                March(d,seat,ship,shot);
                Until(d,Voyage(d,seat,ship,shot),()=>d.View(seat).EventSerial>0,"Last shot never reached the clinic");
                var observed=ShelterPacket(d,seat);
                Require(observed.Units.Any(c=>c.Id==clinic) &&
                    observed.Events.Any(e=>e.Source==ship && e.Target==clinic && e.Damage>0 &&
                        (e.TX,e.TY)==(x.FaceX,x.FaceY)),"Clinic was hidden or the shot missed its legal face");
                ObserveEnding(leaf,observed);
                Console.WriteLine($"PASS Ending {leaf}");
            }
        }

        private static void LastLaunch(int seat)
        {
            string leaf=$"LastLaunch/seat-{seat}";
            var d=new EndingCoast(seat,"launch").Branch(leaf);
            var shore=FleetShore(d.View(seat).Layout,seat);
            var cfg=d.Config;
            int fee = cfg.Price(Hull.Cutter);
            int dock = d.FleetActor(seat, Hull.Dock, (shore.X, shore.Y));
            int blocker = d.FleetActor(seat, Hull.Ferry, shore.Exit);
            var remote = FleetShore(d.View(1 - seat).Layout, 1 - seat);
            d.FleetActor(1 - seat, Hull.Dock, (remote.X, remote.Y));
            using var gameplay=Scenario.TimedGameplay(d,leaf);
            Order(d, seat, Maneuver.Train, dock, (int)Hull.Cutter);
            int ticket = Actor(d, seat, dock).Jobs.Single().Id;
            int batch = cfg.Duration(Hull.Cutter) + cfg.DeployTicks;
            Advance(d, batch + 1);
            var paid = Actor(d, seat, dock);
            Require(d.Winner < 0 && paid.State == Work.Blocked && paid.Jobs.Single().Id == ticket &&
                d.View(seat).Stock == 0, "Held launch drew or lost its ticket");
            Order(d, seat, Maneuver.CancelJob, dock, ticket);
            d.Step();
            Require(d.Winner < 0 && d.View(seat).Stock == fee &&
                !d.Apply(seat, new Directive(Maneuver.CancelJob, dock, ticket)),
                "Last launch refund failed or duplicated");
            Order(d, seat, Maneuver.Train, dock, (int)Hull.Cutter);
            var free = RidgeFleet.ExitOptions(shore).First(p =>
                RidgeFleet.Navigable(d.View(seat).Layout, p.X, p.Y, seat));
            March(d, seat, blocker, free);
            Advance(d, batch + 1);
            var live = ShelterPacket(d, seat);
            Require(live.Winner < 0 && live.Stock == 0 && Actor(d, seat, dock).Queued == 0 &&
                live.Units.Count(c => c.Seat == seat && c.Kind == Hull.Cutter) == 1,
                "Reopened launch or distant opposing pier ignored");
            ObserveEnding(leaf,live);
            Console.WriteLine($"PASS Ending {leaf}");
        }

        // A custom preset can make a doctrine, siege study and a Heavy
        // together cost less than any single currently available recruit.
        private static void LastStudy(int seat)
        {
            foreach (bool paid in new[] { false, true })
            {
                string leaf=$"LastStudy/seat-{seat}/{(paid ? "paid" : "unpaid")}";
                var d=new EndingCoast(seat,paid ? "study-paid" : "study-short").Branch(leaf);
                var cfg=d.Config;
                var shore=FleetShore(d.View(seat).Layout,seat);
                int lab = d.LastSite(seat, Hull.Depot, shore.At(-10000));
                d.LastQualifications(seat);
                using var gameplay=Scenario.TimedGameplay(d,leaf);
                if(!paid)
                {
                    SharedDead(d,"one alloy short of the last legal purchase");
                    ObserveEnding(leaf,d.View(seat));
                    Console.WriteLine($"PASS Ending {leaf}");
                    continue;
                }
                d.Step();
                Require(d.Winner < 0, "A fully funded path through study was ignored");
                foreach (int project in new[] { 1, 3 })
                {
                    Order(d, seat, Maneuver.Research, lab, project);
                    Advance(d, cfg.ProjectTicks(project));
                    Require(d.Winner < 0 && d.View(seat).Research == 0, "Study was interrupted by a draw");
                }
                Order(d, seat, Maneuver.Train, lab, (int)Hull.Heavy);
                Advance(d, cfg.Duration(Hull.Heavy) + cfg.DeployTicks);
                var last = ShelterPacket(d, seat);
                Require(last.Winner < 0 && last.Stock == 0 && last.Rare == 0 && Own(d, seat, Hull.Heavy).Health > 0,
                    "The earned Heavy did not launch on its original budget");
                ObserveEnding(leaf,last);
                Console.WriteLine($"PASS Ending {leaf}");
            }
        }

        private static void LastSalvage(int seat)
        {
            var coast=new EndingCoast(seat,"salvage");
            foreach (bool crew in new[] { false, true })
            {
                string leaf=$"LastSalvage/seat-{seat}/{(crew ? "crew" : "no-crew")}";
                var d=coast.Branch(leaf);
                var map = d.View(seat).Layout;
                var home = new RidgeSite(Own(d, seat, Hull.Base));
                var p = Enumerable.Range(0, RidgeSite.ExitCount).Select(home.Exit)
                    .First(q => !map.Blocked(q.X, q.Y) && map.FireLine(home.X, home.Y, q.X, q.Y));
                var q = Enumerable.Range(0, RidgeSite.ExitCount).Select(home.Exit)
                    .First(t => !map.Blocked(t.X, t.Y) && Math.Abs(t.X - p.X) + Math.Abs(t.Y - p.Y) > 3500);
                int hand = crew ? d.FleetActor(seat, Hull.Worker, q) : 0;
                int guard = d.FleetActor(1 - seat, Hull.Patrol, p, 1);
                using var gameplay=Scenario.TimedGameplay(d,leaf);
                Order(d, 1 - seat, Maneuver.Stance, guard, (int)FirePolicy.Hold);
                d.Step();
                var wreck = ShelterPacket(d, seat);
                Require(wreck.Wrecks.Single().Id == guard && wreck.Stock == 0 &&
                    wreck.DeadPosition == !crew && (wreck.Winner < 0) == crew,
                    "Stranded salvage confused with an attainable load");
                if(!crew)
                {
                    ObserveEnding(leaf,wreck);
                    Console.WriteLine($"PASS Ending {leaf}");
                    continue;
                }
                Order(d, seat, Maneuver.Recover, hand, guard);
                Until(d, 30 * Duel.Rate, () => d.View(seat).Salvaged > 0, "Final salvage never reached HQ");
                var paid = ShelterPacket(d, seat);
                Require(paid.Winner < 0 && paid.Stock == paid.Salvaged && paid.Delivered == 0 &&
                    paid.Salvaged + paid.Wrecks.Single().Amount == wreck.Wrecks.Single().Amount,
                    "The last salvaged load changed the material budget");
                ObserveEnding(leaf,paid);
                Console.WriteLine($"PASS Ending {leaf}");
            }
        }

        private static void LastObserver(int seat)
        {
            var coast=new EndingCoast(seat,"watch-ready");
            var cfg=coast.Opening.Config;
            var shore=FleetShore(coast.Opening.View(seat).Layout,seat);
            Side west = seat == 0 ? Side.FarShore : Side.Custodians;
            byte[]? owner = null, rival = null;
            foreach (int speed in new[] { 10, 37, 80 })
            {
                string leaf=$"LastObserver/seat-{seat}/rate-{speed}";
                var d=coast.Branch(leaf);
                Require(d.CanWatch && d.AllActiveSeatsReady,"Saved Watch lacks its original ready audience");
                var watch=new RidgeWatch(d) { SpeedTenths=speed };
                int boat = d.FleetActor(seat, Hull.Ferry, shore.Exit);
                using var gameplay=Scenario.TimedGameplay(d,leaf);
                Require(watch.Advance(100000) == 1 && watch.Advance(100000) == 0 && watch.Winner == RidgeOutcome.Draw,
                    "Watch missed or crossed the terminal tick");
                var visible = watch.Display(seat);
                var hidden = watch.Display(1 - seat);
                var all = watch.Display(RidgeWatch.All);
                Require(visible.DeadPosition && hidden.DeadPosition && all.DeadPosition &&
                    visible.Units.Any(c => c.Id == boat) && hidden.Units.All(c => c.Id != boat) &&
                    all.Units.Any(c => c.Id == boat), "Observer transfer changed the terminal report");
                owner ??= SeatPacket(visible);
                rival ??= SeatPacket(hidden);
                Require(owner.SequenceEqual(SeatPacket(visible)) && rival.SequenceEqual(SeatPacket(hidden)),
                    "Watch rate changed a final private packet");
                ObserveEnding(leaf,visible);
                Console.WriteLine($"PASS Ending {leaf}");
            }
            var next = Scenario.Watch(west, cfg, RidgeMap.Generate(615,seat!=0), 0);
            var initial = next.Display(seat);
            using var fresh=Scenario.TimedGameplay(next.WatchFixture,$"LastObserver/seat-{seat}/fresh");
            Require(next.Winner < 0 && next.Tick == 0 && !initial.DeadPosition && initial.EventSerial == 0 &&
                initial.Units.All(c => !RidgeStats.Marine(c.Kind)) && next.Advance(100000) == 3 && next.Winner < 0,
                "New Watch match inherited result, events or fleet");
            ObserveEnding($"LastObserver/seat-{seat}/fresh",next.Display(seat));
            Console.WriteLine($"PASS Ending LastObserver/seat-{seat}/fresh");
        }

        // Stage only the last forces on a public survey. An instant countershot
        // kills the gun in the launch tick. For a miss the other HQ also
        // kills the Heavy, leaving the flight with an empty line of fire.
        internal sealed record EndingGuardInputs(bool Miss,ulong Survey,int Gun,int Target);

        internal static (Duel Game,EndingGuardInputs Inputs) AuthorEndingGuard(bool miss)
        {
            var map=Scenario.Situation.Proposals(RidgeMap.Generate(ScenarioRules.DefaultSeed));
            var cfg = CapacityRules(("worksEnabled", 0), ("fog", 0));
            var d = Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore, cfg, survey: map);
            Scenario.Order(d, 0, Ready);
            Scenario.Order(d, 1, Ready);
            d.LastBanks(0);
            var hq = Own(d, miss ? 0 : 1, Hull.Base);
            // Eight metres from the HQ centre, parallel to its service face.
            int x = hq.X, y = hq.Y - 8000;
            var board = d.View(0).Layout;
            Require(RidgeConvoy.Fits(board, Hull.Patrol, x, y), "No room for the last Patrol");
            int gun = d.FleetActor(0, Hull.Patrol, (x, y), hp: 1);
            int target = hq.Id;
            if (miss)
            {
                // Same seven-metre shot as GuardLane, clear of the HQ wall.
                int flank = x + 7000;
                Require(RidgeConvoy.Fits(board, Hull.Heavy, flank, y), "No room for the last Heavy");
                target = d.FleetActor(1, Hull.Heavy, (flank, y), hp: 1);
            }
            else d.DamagePost(target, 1);
            return (d,new EndingGuardInputs(miss,d.CheckpointSurvey.SurveyStamp,gun,target));
        }

        internal static bool AtEndingGuard(Duel d,EndingGuardInputs x,bool miss)
        {
            if(x.Miss!=miss || d.SourceSeed!=ScenarioRules.DefaultSeed ||
                d.CheckpointSurvey.SurveyStamp!=x.Survey || d.Tick!=0 || !d.StagedSource ||
                !d.Config.Equals(CapacityRules(("worksEnabled",0),("fog",0))) ||
                !d.AllActiveSeatsReady || d.Winner!=RidgeOutcome.Playing ||
                d.View(0).Stock!=0 || d.View(1).Stock!=0 || d.GuardRoundsForCheck()!=0) return false;
            var units=d.View(0).Units;
            var home=units.SingleOrDefault(a=>a.Seat==(miss ? 0 : 1) && a.Kind==Hull.Base);
            var gun=units.SingleOrDefault(a=>a.Id==x.Gun && a.Seat==0 && a.Kind==Hull.Patrol && a.Health==1);
            var target=units.SingleOrDefault(a=>a.Id==x.Target && a.Seat==1 && a.Health==1 &&
                a.Kind==(miss ? Hull.Heavy : Hull.Base));
            return units.Count(a=>a.Kind==Hull.Base)==2 && units.Length==(miss ? 4 : 3) &&
                home!=null && gun!=null && target!=null && At(gun,(home.X,home.Y-8000)) &&
                (!miss || At(target,(gun.X+7000,gun.Y)));
        }

        internal static void VerifyEndingGuardHistory(Duel game,RecordedMatch cut) =>
            VerifyEndingHistory(game,cut,5);

        private static void LastGuardRound(bool miss,bool concede=false)
        {
            var (d,x)=Scenario.Situation.Load<EndingGuardInputs>(miss ? "ending-guard-miss" : "ending-guard-hit",
                startGameplay:false);
            int gun=x.Gun,target=x.Target;
            string variant=concede ? "concede" : miss ? "miss" : "hit";
            string leaf=$"LastGuardRound/{variant}";
            using var gameplay=Scenario.TimedGameplay(d,leaf);
            if(miss) Order(d,1,Maneuver.Attack,target,gun);
            Order(d, 0, Maneuver.Attack, gun, target);
            d.Step();
            var start = d.View(0);
            Require(start.Units.Length == 2 && start.Units.All(u => u.Kind == Hull.Base) &&
                start.Events.Any(e => e.Phase == RidgeEventPhase.Instant && e.Target == gun && e.Lethal) &&
                start.Events.Any(e => e.Phase == RidgeEventPhase.Launch && e.Source == gun) &&
                d.GuardRoundsForCheck() == 1, "Expected a live round after the last Patrol fell");
            Require(d.Winner == RidgeOutcome.Playing && !start.DeadPosition,
                $"Premature draw with one pending round, miss={miss}");
            if (concede)
            {
                Scenario.Order(d, 0, new Directive(Maneuver.Concede));
                d.Step();
                Require(d.Winner == 1 && d.Tick == start.Tick && !d.View(1).DeadPosition,
                    "A pending round delayed surrender");
                ObserveEnding(leaf,d.View(1));
                Console.WriteLine($"PASS Ending {leaf}");
                return;
            }
            FinishGuard(d, 1);
            foreach (int seat in new[] { 0, 1 })
            {
                var view = d.View(seat);
                var end = GuardTrace(view, gun, miss ? -1 : target);
                Require(end.Tick == view.Tick && view.DeadPosition == miss &&
                    (miss ? view.Winner == RidgeOutcome.Draw && end.Damage == 0 && !end.Lethal :
                        view.Winner == 0 && end.Damage > 0 && end.Lethal),
                    $"Last round failed to settle seat {seat} on {end.Phase} at {end.Tick}");
            }
            ObserveEnding(leaf,d.View(0));
            Console.WriteLine($"PASS Ending {leaf}");
        }

        private static void EndingSurveyors(int seat)
        {
            var cfg=EndingCoastRules();
            var (d,_)=Scenario.Situation.Load<EndingStartInputs>(EndingStartRecipe(seat,"paid-surveyor"),
                startGameplay:false);
            using(Scenario.TimedGameplay(d,$"PaidLastSurveyor/seat-{seat}"))
            {
                int hq=Own(d,seat,Hull.Base).Id;
                Require(d.View(seat).Stock<cfg.Price(Hull.Worker) &&
                    RidgeDesigns.Eligible(d.View(seat),Actor(d,seat,hq),Hull.Thimble)=="",
                    "Last paid surveyor is not a legal recovery");
                d.Step();
                Require(d.Winner<0,"Specialist-only purchase lost to a draw");
                Order(d,seat,Maneuver.Train,hq,(int)Hull.Thimble);
                Advance(d,cfg.Duration(Hull.Thimble)+cfg.DeployTicks);
                Require(d.Winner<0 && Own(d,seat,Hull.Thimble).Health>0 &&
                    d.View(seat).Stock==0,"The last paid surveyor never left HQ");
                ObserveEnding($"PaidLastSurveyor/seat-{seat}",d.View(seat));
                Console.WriteLine($"PASS Ending PaidLastSurveyor/seat-{seat}");
            }

            (d,_)=Scenario.Situation.Load<EndingStartInputs>(EndingStartRecipe(seat,"reserve-surveyor"),
                startGameplay:false);
            using(Scenario.TimedGameplay(d,$"ReserveLastSurveyor/seat-{seat}"))
            {
                int hq=Own(d,seat,Hull.Base).Id;
                Require(RidgeActions.Need(d.View(seat),Actor(d,seat,hq),FieldOp.Recover,0)=="",
                    "The cold works needs a reserve surveyor");
                d.Step();
                Require(d.Winner<0,"Reserve surveyor lost to a draw");
                Order(d,seat,Maneuver.Operate,hq,(int)FieldOp.Recover);
                d.Step();
                Require(Actor(d,seat,hq).Queued==1 && d.View(seat).Stock==0 && d.Winner<0,
                    "Free emergency recovery failed");
                Advance(d,d.Config.Duration(Hull.Thimble)+d.Config.DeployTicks);
                Require(Own(d,seat,Hull.Thimble).Health>0 &&
                    !d.Apply(seat,new Directive(Maneuver.Operate,hq,(int)FieldOp.Recover)),
                    "Emergency crew failed or duplicated");
                using(Scenario.TimingFixture(d)) d.StrikeSite(Own(d,seat,Hull.Thimble).Id);
                Require(!d.Apply(seat,new Directive(Maneuver.Operate,hq,(int)FieldOp.Recover)),
                    "Spent surveyor returned after loss");
                SharedDead(d,"spent reserve with no other crew");
                ObserveEnding($"ReserveLastSurveyor/seat-{seat}",d.View(seat));
                Console.WriteLine($"PASS Ending ReserveLastSurveyor/seat-{seat}");
            }
        }

        private static void EndingIsolation(int seat)
        {
            var coast=new EndingCoast(seat);
            var shore=FleetShore(coast.Opening.View(seat).Layout,seat);
            foreach(var kind in new[]{Hull.Ferry,Hull.Skimmer})
            {
                string leaf=$"IsolatedVessel/seat-{seat}/{kind}";
                var d=coast.Branch(leaf);
                int ship=d.FleetActor(seat,kind,shore.Exit);
                if(kind==Hull.Skimmer) d.LastShoal(seat);
                using var gameplay=Scenario.TimedGameplay(d,leaf);
                var rival=ShelterPacket(d,1-seat);
                Require(rival.Winner<0 && rival.Units.All(c=>c.Id!=ship),"Opponent saw the lone boat");
                SharedDead(d,$"isolated {kind} on bank {seat}");
                Require(ShelterPacket(d,1-seat).Units.All(c=>c.Id!=ship),"Dead position exposed the boat");
                ObserveEnding(leaf,d.View(seat));
                Console.WriteLine($"PASS Ending {leaf}");
            }

            string spent=$"SpentSea/seat-{seat}";
            var exhausted=coast.Branch(spent);
            exhausted.FleetActor(seat,Hull.Dock,(shore.X,shore.Y));
            exhausted.FleetActor(seat,Hull.Skimmer,shore.Exit);
            using(Scenario.TimedGameplay(exhausted,spent))
            {
                SharedDead(exhausted,"spent sea with dry renewal");
                ObserveEnding(spent,exhausted.View(seat));
                Console.WriteLine($"PASS Ending {spent}");
            }

            // Keep the occupied start that disproved the old isolated-ship
            // assumption. The boat is hidden, but a legal shore shot remains.
            if(seat==0)
            {
                string leaf="CutterWithReachableHQ/seat-0";
                var open=coast.Branch(leaf);
                int ship=open.FleetActor(seat,Hull.Cutter,shore.Exit);
                Require(open.LastCutterCanReachHQ(seat,ship) &&
                    ShelterPacket(open,1-seat).Units.All(c=>c.Id!=ship),
                    "Expected a hidden Cutter with a physically reachable HQ");
                using var gameplay=Scenario.TimedGameplay(open,leaf);
                open.Step();
                Require(open.Winner==RidgeOutcome.Playing &&
                    !ShelterPacket(open,1-seat).DeadPosition &&
                    ShelterPacket(open,1-seat).Units.All(c=>c.Id!=ship),
                    "Reachable shore shot drew or disclosed the Cutter");
                ObserveEnding(leaf,open.View(seat));
                Console.WriteLine($"PASS Ending {leaf}");
            }

            var isolated=new EndingCoast(seat,"isolated-cutter");
            var remote=FleetShore(isolated.Opening.View(seat).Layout,seat);
            string cutterLeaf=$"IsolatedVessel/seat-{seat}/Cutter";
            var closed=isolated.Branch(cutterLeaf);
            int cutter=closed.FleetActor(seat,Hull.Cutter,remote.Exit);
            Require(!closed.LastCutterCanReachHQ(seat,cutter) && closed.Winner<0 &&
                ShelterPacket(closed,1-seat).Units.All(c=>c.Id!=cutter),
                "An isolated Cutter has a reachable HQ or was disclosed");
            using(Scenario.TimedGameplay(closed,cutterLeaf))
            {
                SharedDead(closed,$"isolated Cutter on bank {seat}");
                Require(ShelterPacket(closed,1-seat).Units.All(c=>c.Id!=cutter),"Dead position exposed the boat");
                ObserveEnding(cutterLeaf,closed.View(seat));
                Console.WriteLine($"PASS Ending {cutterLeaf}");
            }
        }

        internal static System.Collections.Generic.IEnumerable<Checks.Family> EndingFamilies()
        {
            static Checks.Family Case(string leaf,Action run) =>
                Checks.Family.Probe(run,EndingCaseFamily+leaf);
            yield return Case("LastGuardRound.Hit",()=>LastGuardRound(miss:false));
            yield return Case("LastGuardRound.Miss",()=>LastGuardRound(miss:true));
            yield return Case("LastGuardRound.Concede",()=>LastGuardRound(miss:false,concede:true));
            foreach(int seat in new[]{0,1})
            {
                yield return Case($"Surveyors.{seat}",()=>EndingSurveyors(seat));
                yield return Case($"IsolatedVessels.{seat}",()=>EndingIsolation(seat));
                yield return Case($"LastPassengers.{seat}",()=>LastPassengers(seat,new EndingCoast(seat)));
                yield return Case($"LastDelivery.{seat}",()=>LastDelivery(seat));
                yield return Case($"LastGuns.{seat}",()=>
                {
                    var coast=new EndingCoast(seat);
                    LastGuns(seat,FleetShore(coast.Opening.View(seat).Layout,seat),coast);
                });
                yield return Case($"LastFacade.{seat}",()=>LastFacade(seat));
                yield return Case($"LastPier.{seat}",()=>LastPier(seat));
                yield return Case($"LastLaunch.{seat}",()=>LastLaunch(seat));
                yield return Case($"LastStudy.{seat}",()=>LastStudy(seat));
                yield return Case($"LastSalvage.{seat}",()=>LastSalvage(seat));
                yield return Case($"LastObserver.{seat}",()=>LastObserver(seat));
            }
            yield return Case("NetworkDeadPosition",NetworkChecks.DeadPosition);
            yield return Case("RecoveryEdges",RecoveryEdges);
            yield return Case("LastWatch",LastWatch);
            yield return Case("TerminalVolley",TerminalVolley);
        }

    }
}
