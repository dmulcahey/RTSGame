#nullable enable
using System;
using System.Buffers.Binary;
using System.Linq;
using System.IO;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Deliberately staged history: exercise current cutting with a
        // large hidden prefix without playing out thousands of old orders.
        internal void StageLaneHistory(RidgeMap.Cut[] pending) => laneWork.AddRange(pending);

        // Differential encoding deliberately changes only the target word.
        // The alternate bytes locate the field, not a gameplay fixture.
        internal byte[] SavedFellingAddress(int actorId,int target)
        {
            var actor=Find(actorId)!;
            int original=actor.AimSite;
            try { actor.AimSite=target; return SaveState(); }
            finally { actor.AimSite=original; }
        }
    }

    public static partial class DuelChecks
    {
        public static void WorkerClearing()
        {
            for (int bank=0;bank<2;bank++)
            {
                var survey=ClearingSurvey(bank!=0);
                int id=CuttingStand(survey,bank);
                FellAndBuild(survey,bank,id);
                FellRace(survey,bank,id);
                // A second actual stand has its own health and clearing
                // bit. Unknown feature IDs must never share a valid slot.
                var other=CutBoard(survey);
                int second=CuttingStand(survey,bank,id);
                int hand=AtWood(other,survey,bank,second,RidgeSite.Access);
                Order(other,bank,Maneuver.ClearSite,hand,second);
                Advance(other,other.Config.FellTicks);
                var map=ShelterPacket(other,bank).Layout;
                Require(map.Cleared(second) && !map.Cleared(id) && map.Blueprint()==survey.Blueprint() &&
                    !other.Apply(bank,new Directive(Maneuver.ClearSite,hand,RidgeFeature.Limit)),
                    "Clearing changed a neighbouring stand or accepted an invalid feature");
                Scenario.ObserveOutcome($"worker/second-stand/seat-{bank}",
                    new { Seat=bank, survey.SurveyStamp, MapSpan=survey.Span, First=id, Second=second, Worker=hand,
                         map.ClearedMask, other.Tick }, casePrefix: "ESTUARY.");
                Console.WriteLine($"PASS worker clearing bank {bank}, wood {id}, approach, Stop, dry access, paid depot, " +
                    "hidden seat, simultaneous volley and competing hands");
            }
            LaneClearing();
            FellTerms();
            HiddenFelling();
            PublicationChecks();
        }

        private static RidgeMap ClearingSurvey(bool compact)=>
            RidgeMap.Generate(compact ? 615 : 905595137,compact);

        private static Duel CutBoard(RidgeMap map,bool solo=false,bool fog=true,int work=6)
        {
            var config=Preset((GridField("fellTicks"),work),(GridField("treeHealth"),5),
                (GridField("Worker.hp"),20),(GridField("Patrol.damage"),48),(GridField("guardVsBuilding"),100),
                (GridField("Depot.ticks"),30),(GridField("startAlloy"),1000),(GridField("weatherTicks"),0),
                (GridField("fog"),fog?1:0));
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,solo,map,freePlacement:true);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady,"Woodland readiness");
            return game;
        }

        // A compound stand's centre and bounding corner can be empty.
        // Use the most southerly real face, independent of the order preview.
        private static (int X,int Y,int Width,int Depth) CuttingBody(RidgeMap survey,int id)
        {
            var bodies=RidgeFeature.WoodlotBodies(survey,id);
            var body=bodies[0];
            foreach(var p in bodies)
                if(p.Y+p.Depth>body.Y+body.Depth) body=p;
            return body;
        }

        // Select a real outer face by geometry alone. A compound wood's
        // southernmost body can end on a cliff, with other exposed faces
        // and supported ground within the same wood. Test the two crews,
        // loaded bystander, guard and cleared lane before issuing any order.
        private static (int X,int Y,int Depth)? WorkingFace(RidgeMap map,int id)
        {
            RidgeMap? open=null;
            foreach(var body in RidgeFeature.WoodlotBodies(map,id))
            for(int i=0;;i++)
            {
                int dx=((i+1)/2)*RidgeMap.ReliefPitch*(i%2==0?1:-1);
                if(Math.Abs(dx)+3900>body.Width) break;
                int x=body.X+dx,y=body.Y+body.Depth,stand=y+RidgeSite.Access;
                if(!RidgeConvoy.Clear(map,Hull.Worker,x,y+2100,x,stand) ||
                    !RidgeConvoy.Fits(map,Hull.Worker,x+1900,stand) ||
                    !RidgeConvoy.Fits(map,Hull.Worker,x-2200,y+1900) ||
                    !RidgeConvoy.Fits(map,Hull.Patrol,x+3900,y+1900) ||
                    !RidgeConvoy.Fits(map,Hull.Patrol,x,y+2100) ||
                    !map.FireLine(x+3900,y+1900,x,stand) || !map.FireLine(x,stand,x,y+1) ||
                    !map.FireLine(x,y+2100,x,y+1) || RidgeFeature.Point(map,id,x,stand)!=(x,y+1)) continue;
                open??=map.WithClearings(1UL<<id);
                // This is a detached footprint, without territorial ownership.
                var depot=new RidgeSite(0,0,Hull.Depot,x+137,body.Y-219,scale:map.Scale);
                if(open.Clear(x,y+2100,x,body.Y) && RidgeConvoy.Clear(open,Hull.Patrol,x,y+2100,x,body.Y) &&
                    RidgeConvoy.Fits(open,Hull.Scout,x+1700,body.Y) &&
                    !map.SiteObstaclesClear(depot) && open.Fits(depot)) return (x,body.Y,body.Depth);
            }
            return null;
        }

        private static int CuttingStand(RidgeMap survey,int seat,int exclude=-1)
        {
            var map=survey.WithSites(Array.Empty<RidgeSite>());
            int pad=map.PairedHome(0,seat);
            var origin=map.Pad(pad);
            var stands=Enumerable.Range(RidgeFeature.Fixed,RidgeFeature.WoodLimit-RidgeFeature.Fixed)
                .Where(id=>id!=exclude && RidgeFeature.Exists(map,id))
                .OrderBy(id=>
                {
                    var wood=RidgeFeature.Woodlot(map,id);
                    return Battlefield.Length(wood.X-origin.X,wood.Y-origin.Y);
                });
            foreach(int id in stands)
                if(WorkingFace(map,id).HasValue) return id;
            throw new InvalidOperationException($"No exposed compound stand for worker controls on {map.Code} seat {seat}");
        }

        private static (int X,int Y,int Depth) CuttingPoint(RidgeMap survey,int id) =>
            WorkingFace(survey.WithSites(Array.Empty<RidgeSite>()),id) ??
            throw new InvalidOperationException($"No working face on {survey.Code} wood {id}");

        // Stage the approach only. Ownership, contact, work, death and
        // construction after dispatch use normal orders and public reports.
        private static int AtWood(Duel d,RidgeMap survey,int seat,int id,int outside,
            Hull kind=Hull.Worker,int dx=0,bool loaded=false)
        {
            var g=CuttingPoint(survey,id);
            int x=g.X+dx, y=g.Y+g.Depth+outside;
            Require(!d.View(seat).Layout.Blocked(x,y) && d.OpenProjectStand(kind,x,y),
                $"Wood {id} needs a free {kind} approach {x} {y}");
            return d.StageCrossingActor(seat,kind,x,y,loaded);
        }

        private static void CheckFellingAddress(Duel game,int seat,int worker,int grove,DuelView owner)
        {
            const string invalid="Invalid actor feature target.";
            int alternate=RidgeFeature.Grove(0,0);
            if(alternate==grove) alternate=RidgeFeature.Grove(0,1);
            int relay=RidgeFeature.WoodLimit;
            Require(RidgeFeature.Relay(relay) && RidgeFeature.Exists(owner.Layout,relay),"Missing relay alias control");

            int ChangedByte(byte[] before,byte[] after)
            {
                Require(before.Length==after.Length,"Target address changed archive width");
                return Enumerable.Range(0,before.Length).Single(i=>before[i]!=after[i]);
            }
            void Refuses(Action decode,string label)
            {
                try { decode(); }
                catch(InvalidDataException error) when(error.Message==invalid) { return; }
                throw new InvalidOperationException("Accepted invalid fell address in "+label);
            }

            byte[] saved=game.SaveState();
            var restored=Duel.RestoreState(saved,game.Scale,game.CheckpointTerrain);
            var original=Actor(game,seat,worker);
            var kept=Actor(restored,seat,worker);
            Require(kept.State==Work.Fell && kept.AimSite==grove && kept.WorkTicks==original.WorkTicks,
                "Restore lost an active grove assignment");
            int savedAt=ChangedByte(saved,game.SavedFellingAddress(worker,alternate));
            Require(BinaryPrimitives.ReadInt32LittleEndian(saved.AsSpan(savedAt))==grove,"Wrong saved address offset");
            foreach(int target in new[]{relay,-2})
            {
                var poisoned=(byte[])saved.Clone();
                BinaryPrimitives.WriteInt32LittleEndian(poisoned.AsSpan(savedAt),target);
                Refuses(()=>Duel.RestoreState(poisoned,game.Scale,game.CheckpointTerrain),"checkpoint read");
                Refuses(()=>game.SavedFellingAddress(worker,target),"checkpoint write");
            }

            var reportActor=owner.Units.Single(u=>u.Id==worker);
            Require(reportActor.AimSite==grove && reportActor.State==Work.Fell,
                "Private packet lost an active grove assignment");
            byte[] PacketWith(int target)
            {
                try { reportActor.AimSite=target; return SeatPacket(owner); }
                finally { reportActor.AimSite=grove; }
            }
            byte[] report=SeatPacket(owner);
            int reportAt=ChangedByte(report,PacketWith(alternate));
            Require(report[reportAt]==grove+1,"Wrong private packet address offset");
            report[reportAt]=checked((byte)(relay+1));
            Refuses(()=>
            {
                using var reader=new BinaryReader(new MemoryStream(report));
                Require(reader.ReadByte()==DuelWire.Playing,"Missing private report marker");
                DuelWire.ReadView(reader,null,owner.Layout.Scale,owner.Layout.Survey);
            },"private report read");
            Refuses(()=>PacketWith(relay),"private report write");
            Require(game.SaveState().SequenceEqual(saved),"Address controls changed the live match");
        }

        private static void FellAndBuild(RidgeMap survey,int seat,int id)
        {
            var g=CuttingPoint(survey,id);
            int rival=1-seat, edge=g.Y+g.Depth;
            var host=survey.WithPrivateDeposits();
            var d=CutBoard(host);
            var quiet=CutBoard(host);
            Require(d.ResourceFixtureMap.SameDeposits(quiet.ResourceFixtureMap),
                "Fog controls did not share the same private realization");
            int worker=AtWood(d,survey,seat,id,2100);
            Require(worker==AtWood(quiet,survey,seat,id,2100),"Paired worker identity");
            var start=ShelterPacket(d,seat);
            var offer=RidgeFelling.Preview(start,worker,id);
            Require(offer.Allowed && offer.Ticks==6 && offer.X==g.X && offer.Y==edge+RidgeSite.Access &&
                !start.Layout.Clear(g.X,edge+2100,g.X,g.Y),"Offer is not the physical exterior edge");
            var lot=(X:g.X+137,Y:g.Y-219);
            var build=new Directive(Maneuver.PlaceDepot,worker,lot.X,lot.Y);
            var clear=new Directive(Maneuver.ClearSite,worker,id);
            Require(!d.Apply(seat,build) && !d.Apply(rival,clear) &&
                !d.Apply(rival,new Directive(Maneuver.ClearSite,Own(d,rival,Hull.Worker).Id,id)) &&
                !d.Apply(seat,new Directive(Maneuver.ClearSite,worker,start.Layout.ServiceId(d.View(rival).HomePad))) &&
                !d.Apply(seat,new Directive(Maneuver.ClearSite,worker,seat*RidgeFeature.PerBank)) &&
                !d.Apply(seat,new Directive(Maneuver.ClearSite,worker,id,1)),
                "A standing wood, unknown target, rock or relay accepted the wrong order");
            bool Hidden()
            {
                Advance(quiet,d.Tick-quiet.Tick);
                return SeatPacket(quiet.View(rival)).SequenceEqual(SeatPacket(d.View(rival)));
            }
            Require(d.Apply(seat,clear),"Approach rejected");
            d.Step();
            var walking=Actor(d,seat,worker);
            Require(walking.State==Work.Fell && walking.AimSite==id && walking.WorkTicks==0 &&
                walking.Y>offer.Y && Hidden(),"Clearance started before contact or exposed a worker");
            Until(d,420,()=>Actor(d,seat,worker).WorkTicks>0,"No worker contact");
            var cuttingView=ShelterPacket(d,seat);
            var cutting=cuttingView.Units.Single(c=>c.Id==worker);
            if(seat==0) CheckFellingAddress(d,seat,worker,id,cuttingView);
            Require(cutting.WorkTicks==5 && At(cutting,(offer.X,offer.Y)) && d.Apply(seat,clear) &&
                Actor(d,seat,worker).WorkTicks==5,"Duplicate restarted the quoted work");
            Advance(d,4);
            Order(d,seat,Maneuver.Stop,worker);
            d.Step();
            var stopped=ShelterPacket(d,seat);
            var idle=stopped.Units.Single(c=>c.Id==worker);
            Require(idle.AimSite==-1 && idle.WorkTicks==0 && idle.State==Work.Idle &&
                stopped.Features[id].Health==5 && stopped.Layout.Blocked(g.X,g.Y) && Hidden(),
                "Last-tick Stop cut a tree or disclosed the plan");
            Require(d.Apply(seat,clear),"Reissue after Stop");
            Require(stopped.Features[id].WorkTicks==1 && RidgeFelling.Preview(stopped,worker,id).Ticks==1 &&
                !d.View(seat).Layout.Cleared(id) && !d.Apply(seat,build),"Lost work, early cut or building");
            d.Step();
            var open=ShelterPacket(d,seat);
            Require(open.Layout.ClearedMask==(1UL<<id) && open.Features[id].Health==0 &&
                open.Layout.Clear(g.X,edge+2100,g.X,g.Y) && !open.Layout.Blocked(g.X,g.Y) &&
                open.Stock==start.Stock && open.Delivered==start.Delivered && open.Rare==start.Rare &&
                !d.Apply(seat,clear) && Hidden() && !ShelterPacket(d,rival).Layout.Cleared(id),
                "Bad physical opening, repeated action, free resources or remote discovery");
            Require(RidgeSiting.Probe(open,worker,Hull.Depot,lot.X,lot.Y).Length==0 && d.Apply(seat,build),
                "Cleared land did not accept a depot at the requested point");
            Until(d,450,()=>d.View(seat).Units.Any(c=>c.Kind==Hull.Depot && c.Seat==seat &&
                At(c,lot) && c.BuildTicks==0),"Exact cleared lot never commissioned");
            var finished=ShelterPacket(d,seat);
            Require(finished.Stock==start.Stock-d.Config.Price(Hull.Depot) &&
                finished.Delivered==start.Delivered && finished.Layout.Blocked(lot.X,lot.Y),
                "Depot must cost one payment and occupy the new land");
            AtWood(d,survey,rival,id,1900,Hull.Scout,3700);
            d.Step();
            Require(ShelterPacket(d,rival).Layout.Cleared(id),"A scout failed to learn the opened grove");
            Scenario.ObserveOutcome($"worker/fell-and-build/seat-{seat}",
                new { Seat=seat, survey.SurveyStamp, MapSpan=survey.Span, Feature=id, Worker=worker, d.Tick,
                     finished.Stock, finished.Delivered, RivalCleared=d.View(rival).Layout.Cleared(id) }, casePrefix: "ESTUARY.");
        }

        private static void FellRace(RidgeMap survey,int seat,int id)
        {
            var redirect=CutBoard(survey);
            int moving=AtWood(redirect,survey,seat,id,RidgeSite.Access);
            Order(redirect,seat,Maneuver.ClearSite,moving,id);
            redirect.Step();
            var stand=Actor(redirect,seat,moving);
            March(redirect,seat,moving,(stand.X,stand.Y+700));
            var order=ShelterPacket(redirect,seat).Units.Single(c=>c.Id==moving);
            Require(order.AimSite==-1 && order.WorkTicks==0 && order.State==Work.Move,
                "An accepted march retained the old cutting job");
            Advance(redirect,6);
            Require(!redirect.View(seat).Layout.Cleared(id),"A displaced worker finished remotely");
            var killed=CutBoard(survey);
            int hand=AtWood(killed,survey,seat,id,RidgeSite.Access);
            int gun=AtWood(killed,survey,1-seat,id,1900,Hull.Patrol,3900);
            Order(killed,seat,Maneuver.ClearSite,hand,id);
            // Launch one tick before the final cut. Damage must land on
            // that exact work tick, not on the decision to fire.
            Advance(killed,4);
            Order(killed,1-seat,Maneuver.Attack,gun,hand);
            killed.Step();
            Require(Actor(killed,seat,hand).WorkTicks==1,"No final tick to interrupt");
            int final=killed.Tick+1;
            var strike=CompleteGuardStrike(killed,1-seat,gun,hand);
            Require(strike.Tick==final && strike.Lethal,"Guard missed the final cut");
            var lost=ShelterPacket(killed,seat);
            Require(lost.Units.All(u=>u.Id!=hand) && !lost.Layout.Cleared(id) && lost.Features[id].Health==5,
                "Dead worker completed the cut");

            var together=CutBoard(survey);
            int a=AtWood(together,survey,seat,id,RidgeSite.Access);
            int b=AtWood(together,survey,seat,id,RidgeSite.Access,Hull.Worker,1900);
            int loaded=AtWood(together,survey,seat,id,1900,Hull.Worker,-2200,true);
            Require(!together.Apply(seat,new Directive(Maneuver.ClearSite,loaded,id)) &&
                Actor(together,seat,loaded).Cargo==7,"Clearing discarded a load");
            Order(together,seat,Maneuver.ClearSite,a,id);
            together.Step();
            Order(together,seat,Maneuver.ClearSite,b,id);
            Advance(together,5);
            var single=ShelterPacket(together,seat);
            Require(single.Layout.ClearedMask==(1UL<<id) && single.Stock==1000 &&
                single.Units.Where(c=>c.Id==a || c.Id==b).All(c=>c.State==Work.Idle && c.AimSite==-1),
                "A competing hand continued after visible completion");

            var armed=CutBoard(survey);
            int cutter=AtWood(armed,survey,seat,id,RidgeSite.Access);
            int guard=AtWood(armed,survey,seat,id,1900,Hull.Patrol,3900);
            Order(armed,seat,Maneuver.ClearSite,cutter,id);
            Advance(armed,5);
            Order(armed,seat,Maneuver.ClearSite,guard,id);
            armed.Step();
            var volley=ShelterPacket(armed,seat);
            Require(volley.Layout.ClearedMask==(1UL<<id) && volley.Stock==1000 &&
                Actor(armed,seat,cutter).AimSite==-1 && Actor(armed,seat,guard).AimSite==-1,
                "Gun and worker contest changed the single terrain result");
            Scenario.ObserveOutcome($"worker/fell-race/seat-{seat}",
                new { Seat=seat, survey.SurveyStamp, MapSpan=survey.Span, Feature=id, LethalTick=strike.Tick,
                     LostBeforeCut=!lost.Layout.Cleared(id), LoadedCargo=Actor(together,seat,loaded).Cargo,
                     JointMask=single.Layout.ClearedMask, VolleyMask=volley.Layout.ClearedMask }, casePrefix: "ESTUARY.");
        }

        private static void FellTerms()
        {
            var survey=ClearingSurvey(false);
            int id=CuttingStand(survey,0);
            var d=CutBoard(survey,solo:true);
            int worker=AtWood(d,survey,0,id,2100);
            Order(d,0,Maneuver.ClearSite,worker,id);
            d.Step();
            Order(d,0,Maneuver.Tune,GridField("fellTicks"),15,d.ConfigRevision);
            Until(d,390,()=>Actor(d,0,worker).WorkTicks>0,"Retuned approach");
            Require(Actor(d,0,worker).WorkTicks==14,"Travel incorrectly locked the quote");
            Order(d,0,Maneuver.Tune,GridField("fellTicks"),3,d.ConfigRevision);
            Advance(d,13);
            Require(Actor(d,0,worker).WorkTicks==1 && !d.View(0).Layout.Cleared(id),
                "Retune shortened an active cut");
            d.Step();
            Require(ShelterPacket(d,0).Layout.Cleared(id),"Pinned quote failed");
            Scenario.ObserveOutcome("worker/arrival-terms",
                new { Seat=0, survey.SurveyStamp, MapSpan=survey.Span, Feature=id, Worker=worker, d.Tick,
                     d.Config.FellTicks, Cleared=d.View(0).Layout.Cleared(id) }, casePrefix: "ESTUARY.");
            Console.WriteLine("PASS worker clearing, live terms at arrival and retained final tick");
        }

        private static void HiddenFelling()
        {
            var survey=ClearingSurvey(false).WithPrivateDeposits();
            // Keep the same private deposits across the two fog comparisons.
            // Start normally. A rival guard cannot deploy into our homeland.
            // Stage only the late encounter on physically open ground, and
            // let normal seat sight and orders resolve the unseen clearance.
            (Duel Game,int Tree,int Worker,int Guard) Encounter()
            {
                var d=CutBoard(survey,solo:true,fog:false);
                var v=d.View(0);
                var other=d.View(1);
                var map=v.Layout;
                var hand=Own(d,0,Hull.Worker);
                int reach=RidgeTactics.MaximumSight(v.Config,RidgeAdvance.Sight(v,hand));
                int distance=reach+hand.Speed+RidgeSite.Access;
                for(int i=0;i<map.GroveCount;i++)
                {
                    int wood=RidgeFeature.Grove(0,i);
                    foreach(var body in RidgeFeature.WoodlotBodies(map,wood))
                    {
                        int x=body.X, y=body.Y+body.Depth, start=y+distance,guardY=y+1900;
                        if(RidgeFeature.Point(map,wood,x,start)!=(x,y+1) ||
                            !map.FireLine(x,y+RidgeSite.Access,x,y+1) || !map.FireLine(x,guardY,x,y+1) ||
                            !RidgeConvoy.Clear(map,Hull.Worker,x,start,x,y+RidgeSite.Access) ||
                            map.InHomeland(other.HomePad,x,guardY) ||
                            !d.OpenProjectStand(Hull.Worker,x,start) || !d.OpenProjectStand(Hull.Patrol,x,guardY))
                            continue;
                        int worker=d.StageCrossingActor(0,Hull.Worker,x,start);
                        int guard=d.StageCrossingActor(1,Hull.Patrol,x,guardY);
                        return (d,wood,worker,guard);
                    }
                }
                throw new InvalidOperationException($"No concealed approach on {map.Code}");
            }
            var (live,id,worker,guard)=Encounter();
            var (control,twin,hand,gun)=Encounter();
            Require((id,worker,guard)==(twin,hand,gun),"Fog fixture identity");
            foreach (var d in new[]{live,control})
            {
                d.Step();
                Order(d,0,Maneuver.ClearSite,worker,id);
                Order(d,0,Maneuver.Tune,GridField("fog"),1,d.ConfigRevision);
                var hidden=ShelterPacket(d,0);
                Require(!hidden.Features[id].Seen && !RidgeFelling.Visible(hidden,id) &&
                    !d.Apply(0,new Directive(Maneuver.ClearSite,worker,id)),
                    "New orders require sight even for previously identified ground");
            }
            Order(live,1,Maneuver.ClearSite,guard,id);
            Advance(live,3);
            Advance(control,3);
            Require(live.View(1).Layout.Cleared(id) && !control.View(1).Layout.Cleared(id) &&
                Actor(live,0,worker).State==Work.Fell &&
                SeatPacket(live.View(0)).SequenceEqual(SeatPacket(control.View(0))),
                "An unobserved clearance changed an accepted approach or leaked through a packet");
            Order(live,0,Maneuver.Tune,GridField("fog"),0,live.ConfigRevision);
            live.Step();
            Require(ShelterPacket(live,0).Layout.Cleared(id) && Actor(live,0,worker).State==Work.Idle,
                "Revealed empty grove did not release the approach");
            Scenario.ObserveOutcome("worker/hidden-felling",
                new { Seat=0, survey.SurveyStamp, MapSpan=survey.Span, Feature=id, Worker=worker,
                     LiveCleared=live.View(0).Layout.Cleared(id), ControlCleared=control.View(1).Layout.Cleared(id),
                     Released=Actor(live,0,worker).State==Work.Idle }, casePrefix: "ESTUARY.");
            Console.WriteLine("PASS accepted worker route survives unseen rival clearing, matched packet, released on legal sight");
        }

        // Width uses the same effective catalogue as travel, in survey mm.
        // The old bridge-size ceiling excluded five installed land hulls.
        // Keep this on the clearing suite so later catalogue changes reach
        // the codec and both boundary controls before a player build.
        private static void LaneProfiles(RidgeMap map,RidgeConfig config)
        {
            var scale=map.Scale;
            // The bearing and width encodings overlap numerically. The
            // action tag has to distinguish them even with identical bits.
            var turnOrder=new Directive(Maneuver.March,1,OriginX,map.MainY,2700);
            var cutOrder=new Directive(Maneuver.ClearSite,1,OriginX,map.MainY,2700,
                OrderFlags.Exact,OriginX,map.MainY-RidgeMap.StationStep);
            Require(DirectiveCodec.RidgeFrame(turnOrder,false) && DirectiveCodec.RidgeFrame(cutOrder,false) &&
                RidgeFelling.Width(cutOrder)==2700,"Invalid bearing and width controls.");
            bool rejected=false;
            try { _=RidgeFelling.Width(turnOrder); }
            catch(ArgumentException e) when(e.ParamName=="d") { rejected=true; }
            Require(rejected,"A march bearing became a lane width.");
            int widest=0,profiles=0;
            for(int h=0;h<=(int)RidgeDesigns.Last;h++)
            {
                var kind=(Hull)h;
                if(!RidgeStats.Mobile(kind) || RidgeStats.Marine(kind)) continue;
                int turn=RidgeFelling.GroupWidth(scale,kind);
                int axis=RidgeFelling.AlignedWidth(scale,kind,0,-RidgeMap.StationStep);
                int diagonal=RidgeFelling.AlignedWidth(scale,kind,RidgeMap.StationStep,RidgeMap.StationStep);
                if(RidgeConvoy.Large(kind))
                {
                    profiles++;
                    Require(axis>=scale.Site(kind).Width && axis<turn && diagonal>=scale.Site(kind).Width,
                        $"Aligned {kind} lost its real beam or retained its turning box.");
                    foreach(int sign in new[]{-1,1})
                    {
                        int run=sign*RidgeMap.StationStep;
                        Require(axis==RidgeFelling.AlignedWidth(scale,kind,run,0) &&
                            axis==RidgeFelling.AlignedWidth(scale,kind,0,run),
                            $"Cardinal heading changed the aligned width of {kind}.");
                    }
                }
                else Require(diagonal==turn && axis<turn,$"Wrong cross-section for {kind}.");
                widest=Math.Max(widest,turn);
                foreach(int width in new[]{axis,diagonal,turn})
                {
                    var command=new Directive(Maneuver.ClearSite,1,OriginX,map.MainY,width,
                        OrderFlags.Exact,OriginX,map.MainY-RidgeMap.StationStep);
                    Require(DirectiveCodec.RidgeFrame(command,false) && RidgeFelling.Width(command)==width,
                        $"Lane excluded {kind} at {width} mm.");
                }
            }
            Require(profiles>0 && widest==scale.MaximumLaneWidth,"No land profile uses the final lane width.");
            var full=new RidgeMap.Cut(OriginX,map.MainY,widest);
            long diameter=2L*full.Radius;
            long required=checked((long)widest*widest+(long)RidgeSite.Access*RidgeSite.Access);
            Require(diameter*diameter>=required && full.Valid(map,false),"Wide clearing radius overflowed.");
            const int approach=2*RidgeMap.BridgeHalfWidth;
            long area=(long)approach*approach;
            int cost=full.Quote(config);
            long work=(long)widest*RidgeSite.Access*config.FellTicks;
            Require((cost-1)*area<work && cost*area>=work && cost<=RidgeFelling.MaxTicks,
                "Wider physical clearance discounted or overflowed the station quote.");
            var step=new RidgeMap.Cut(OriginX,map.MainY,approach);
            int station=step.Quote(config),n=(approach+RidgeSite.Access-1)/RidgeSite.Access;
            Require(station>0 && (long)station*n>=config.FellTicks,
                "Full approach area became cheaper than its whole-woodlot basis.");
            Console.WriteLine($"PASS {profiles} specialist lane profiles up to {widest} mm. "+
                $"Grove {config.FellTicks} ticks, {n} full approach stations × {station} = {n*station} before travel.");
        }

        // Stage only a second body and one independent obstruction. Use
        // actual surveyed woodland, the issuing seat and production travel.
        private static void LaneEscort(DuelView v,int hand,int x,int y,int stop)
        {
            var source=v.ReportedContact(hand)!;
            var escort=new Contact { Seat=v.Seat,Id=hand+1,Health=1,Kind=Hull.Heavy,X=x,Y=y+2100 };
            var cutter=new Contact { Seat=v.Seat,Id=hand,Health=source.Health,Kind=source.Kind,
                X=source.X,Y=source.Y,Speed=source.Speed };
            var view=new DuelView{Seat=v.Seat,Map=v.Map,Layout=v.Layout,Config=v.Config,Passages=v.Passages,
                Units=new[]{cutter,escort}}.WithRoster(RidgeRoster.Pair(v.FactionOf(0),v.FactionOf(1),false));
            var group=new[]{hand,escort.Id};
            int width=RidgeFelling.GroupWidth(view,group,0,stop-y);
            RidgeLaneOffer Trial(int mm)=>RidgeFelling.PreviewLane(view,hand,x,y,x,stop,mm,group);
            var lane=Trial(width);
            Require(lane.Allowed && lane.Order.Unit==hand && lane.BlockedCount==0,
                $"A reachable heavy could not use a cleared lane on {v.Layout.Code}: {lane.Reason}");
            var thin=Trial(width-1);
            Require(!thin.Allowed && thin.BlockedCount==1 && thin.FirstBlockedId==escort.Id &&
                thin.FirstBlockedKind==escort.Kind && thin.Order.Unit==0 &&
                RidgeFelling.PreviewLane(view,hand,x,y,x,stop,width-1).Allowed,
                "A worker-only line promised group passage or lost the explicit worker option.");
            // A tower beside the far end leaves a worker through line
            // but takes the heavy's turn. The unobserved seat stays identical.
            int gap=(v.Layout.Scale.Wall(Hull.Worker)+v.Layout.Scale.Wall(escort.Kind))/2;
            var tower=v.Layout.Scale.Site(Hull.Tower);
            var site=new RidgeSite(-1,1-v.Seat,Hull.Tower,x+gap+tower.HalfX,stop-tower.HalfY,
                scale:v.Layout.Scale);
            view.Layout=v.Layout.WithSites(v.Layout.Structures.Append(site).ToArray(),v.Layout.Supports);
            var turn=Trial(width);
            Require(!turn.Allowed && turn.BlockedCount==1 && turn.FirstBlockedId==escort.Id &&
                turn.Reason.Contains("exit") && RidgeFelling.PreviewLane(view,hand,x,y,x,stop,width).Allowed,
                $"A worker-only exit certified a heavy turn: {turn.Reason}");
            // The placement is observed only in the replacement layer.
            // Compare the directed query with exact turn and sweep tests on
            // both layers. Reversing the order reverses the deficient end.
            var path=new RidgeFelling.Lane(lane.Order);
            var cuts=Enumerable.Range(0,path.Steps+1).Select(path.At).ToArray();
            var held=v.Layout.ExtendCuts(cuts);
            var changed=view.Layout.ExtendCuts(cuts);
            var kind=escort.Kind;
            Require(RidgeConvoy.Fits(held,kind,x,y) && RidgeConvoy.Fits(held,kind,x,stop) &&
                RidgeConvoy.Clear(held,kind,x,y,x,stop,RidgeConvoy.Bearing(0,stop-y)) &&
                held.CheckLandPassage(kind,x,y,x,stop)==RidgeMap.LandPassage.Clear &&
                RidgeConvoy.Fits(changed,kind,x,y) && !RidgeConvoy.Fits(changed,kind,x,stop) &&
                changed.CheckLandPassage(kind,x,y,x,stop)==RidgeMap.LandPassage.ExitBlocked &&
                changed.CheckLandPassage(kind,x,stop,x,y)==RidgeMap.LandPassage.StartBlocked &&
                changed.CheckLandPassage(Hull.Worker,x,y,x,stop)==RidgeMap.LandPassage.Clear &&
                held.CheckLandPassage(kind,x,y,x,stop)==RidgeMap.LandPassage.Clear,
                "A seat's directed passage claimed the wrong turn, hull or survey generation.");
            Require(held.CheckLandPassage(kind,x,y,x,y)==RidgeMap.LandPassage.Invalid &&
                held.CheckLandPassage(kind,x,y,int.MaxValue,stop)==RidgeMap.LandPassage.Invalid &&
                new[]{Hull.Ferry,Hull.Base,(Hull)byte.MaxValue}.All(bad=>
                    held.CheckLandPassage(bad,x,y,x,stop)==RidgeMap.LandPassage.Invalid),
                "An invalid endpoint or non-land role received a land passage.");
            view.Layout=v.Layout;
            var restored=Trial(width);
            Require(restored.Allowed && restored.Order.Same(lane.Order) && restored.Ticks==lane.Ticks &&
                v.Layout.CutBounds.IsEmpty,"Unobserved obstruction changed the seat's preview.");
        }

        // A valid custom scale used to exceed the installed lane ceiling.
        // Stage only the approach. Exercise the real order, work, seat packet,
        // checkpoint and journal on that effective profile. Keep the widened
        // cut local to this control, never the default game or a second survey.
        private static void ScaledLane(RidgeMap source,int id)
        {
            var original=source.Scale;
            var hull=original.Site(Hull.Procession);
            var smaller=original.With(new RidgeScaleEdit(hull.Key,hull.Width/2,hull.Depth/2));
            var larger=original.With(new RidgeScaleEdit(hull.Key,width:2*hull.Depth));
            int stock=original.MaximumLaneWidth,maximum=larger.MaximumLaneWidth;
            Require(smaller.MaximumLaneWidth<stock && stock<maximum &&
                RidgeFelling.AlignedWidth(larger,hull.Kind!.Value,0,-RidgeMap.StationStep)>stock &&
                original.MaximumLaneWidth==stock,"A changed land profile retained the installed lane width.");
            var map=source.WithScale(larger);
            var game=CutBoard(map,work:RidgeConfig.Setting(GridField("fellTicks")).Initial);
            int hand=AtWood(game,map,0,id,RidgeSite.Access);
            var body=CuttingPoint(map,id);
            int x=body.X,y=body.Y+body.Depth,end=y-Math.Min(body.Depth,RidgeMap.ReliefPitch);
            Directive Cut(int mm)=>new(Maneuver.ClearSite,hand,x,y,mm,OrderFlags.Exact,x,end);
            int wall=Math.Min(MaxX-MinX,MaxY-RidgeMap.LowestY)/2;
            int frame=2*((int)Math.Ceiling(wall*Math.Sqrt(2))+RidgeMap.MaxFlare+1);
            Require(DirectiveCodec.RidgeFrame(Cut(frame),false) && !DirectiveCodec.RidgeFrame(Cut(frame+1),false) &&
                DirectiveCodec.RidgeFrame(Cut(maximum+1),false) && !RidgeFelling.ValidLane(Cut(stock),smaller) &&
                RidgeFelling.ValidLane(Cut(smaller.MaximumLaneWidth),smaller) &&
                !RidgeFelling.ValidLane(Cut(maximum),original) && RidgeFelling.ValidLane(Cut(maximum),larger),
                "Structural and effective lane limits were confused.");
            var held=game.View(0);
            var offer=RidgeFelling.PreviewLane(held,hand,x,y,x,end,maximum);
            Require(offer.Allowed && offer.Order.Same(Cut(maximum)) &&
                !RidgeFelling.PreviewLane(held,hand,x,y,x,end,maximum+1).Allowed &&
                !game.Apply(0,Cut(maximum+1)),"Scale-specific worker preview or host bound failed. "+offer.Reason);
            using var journal=Scenario.Record(game);
            Scenario.Order(game,0,offer.Order);
            Until(game,3*Duel.Rate,()=>Actor(game,0,hand).WorkTicks>0,"Scaled lane work never started.");
            SeatPacket(game.View(0),out var packet);
            Require(packet.LaneWork.Length==1 && packet.LaneWork[0].Width==maximum &&
                !packet.LaneWork[0].Valid(source,true) && packet.LaneWork[0].Valid(map,true),
                "A pending width was truncated or reused by an incompatible survey.");
            var saved=game.SaveState();
            var again=Duel.RestoreState(saved,larger);
            int left=Actor(game,0,hand).WorkTicks;
            Advance(game,left);
            Advance(again,left);
            Require(game.View(0).Layout.Cuts.Done(new RidgeMap.Cut(x,y,maximum)) &&
                !held.Layout.CutAt(x,y) && game.SaveState().SequenceEqual(again.SaveState()),
                "Scaled lane changed on restore or mutated held seat geometry.");
            var captured=journal.Capture();
            captured.Verify();
            // ScaledLane has a staged approach, so use the simulator reader.
            var replay=RecordedMatch.Read(captured.Encode(),larger);
            Require(replay.Staged,"The archive lost its development-only origin.");
            var player=replay.Open(game.Tick);
            player.Seek(replay.StartTick,0);
            player.Seek(game.Tick);
            Require(player.Game.SaveState().SequenceEqual(game.SaveState()) &&
                player.Game.View(0).Layout.CutAt(x,y) && !held.Layout.CutAt(x,y) &&
                !player.Game.View(1).Layout.CutAt(x,y),
                "Cold replay of the completed cut changed geometry, old knowledge or rival disclosure.");
            Console.WriteLine($"PASS land profile widths {smaller.MaximumLaneWidth}/{stock}/{maximum} mm, frame {frame}, shared order, restore and replay");
        }

        // Exercise the network path where a reported length cannot be trusted.
        private sealed class LaneInput : MemoryStream
        {
            internal LaneInput(byte[] data,int size) : base(data,0,size,false) { }
            public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }
        }

        // Synthetic rows exercise framing and resource refusal. The
        // separate hidden-history test exercises an actual paid cut.
        private static void LaneWireLimits(RidgeMap map)
        {
            const int n=ushort.MaxValue+1;
            var rows=new RidgeMap.Cut[n];
            int x=OriginX-n/2,y=map.MainY;
            for(int i=0;i<n;i++) rows[i]=new RidgeMap.Cut(x+i,y,
                i==n-1 ? map.Scale.MaximumLaneWidth : RidgeFelling.MinWidth);
            using var data=new MemoryStream();
            using var writer=new BinaryWriter(data);
            using var reader=new BinaryReader(data);
            DuelWire.WriteCutRows(writer,map,rows,false,0);
            long payload=(long)n*3*sizeof(int);
            long bytes=sizeof(int)+payload;
            Require(data.Length==bytes && BinaryPrimitives.ReadInt32LittleEndian(data.GetBuffer())==n,
                "Clearing count did not carry 65,536 records.");
            data.Position=0;
            var decoded=DuelWire.ReadCutRows(reader,map,false,0);
            Require(decoded.Length==n && decoded[^1].Same(rows[^1]) && data.Position==bytes,
                "Lost the final clearing record.");
            // A live reader cannot seek or trust a size declaration. It
            // must validate each complete row before admitting the array.
            using(var pipe=new BinaryReader(new LaneInput(data.GetBuffer(),(int)bytes)))
            {
                var streamed=DuelWire.ReadCutRows(pipe,map,false,0);
                Require(streamed.SequenceEqual(decoded),"Streamed clearing rows differed from a bounded packet.");
            }
            using(var shortPipe=new BinaryReader(new LaneInput(data.GetBuffer(),(int)bytes-1)))
            {
                try
                {
                    DuelWire.ReadCutRows(shortPipe,map,false,0);
                    throw new InvalidOperationException("Partial last clearing row was published.");
                }
                catch(EndOfStreamException) { }
            }
            var layer=RidgeMap.ReadCuts(decoded);
            Require(layer.Bounds.Length==n && layer.Contains(rows[^1].X,rows[^1].Y,true),
                "A broad final cut disappeared from the physical index.");
            data.SetLength(0);
            RidgeMap.TransferCuts(new MatchStream(writer),map,rows,false);
            Require(data.Length==bytes,"Saved clearing rows changed framing.");
            data.Position=0;
            var saved=RidgeMap.TransferCuts(new MatchStream(reader),map,null,false);
            Require(saved.Length==n && saved[^1].Same(rows[^1]) && data.Position==bytes,
                "Save omitted the final clearing record.");

            static void Refuse(Action read,string label)
            {
                try { read(); }
                catch(InvalidDataException) { return; }
                throw new InvalidOperationException("Accepted invalid clearing "+label);
            }
            void Reset(int count)
            {
                data.SetLength(0);
                writer.Write(count);
            }
            long used=DuelTransport.MaxReport-2*sizeof(int)-4*sizeof(int);
            var next=new[]{new RidgeMap.Cut(x-1,y,map.Scale.MaximumLaneWidth,1)};
            Refuse(()=>DuelWire.WriteCutRows(writer,map,next,true,used+1),"outbound report byte overflow");
            Reset(1);
            writer.Write(next[0].X); writer.Write(next[0].Y);
            writer.Write(next[0].Width); writer.Write(next[0].Left);
            data.Position=0;
            Refuse(()=>DuelWire.ReadCutRows(reader,map,true,used+1),"inbound report byte overflow");
            data.Position=0;
            Require(DuelWire.ReadCutRows(reader,map,true,used).Single().Same(next[0]),
                "Rejected the last pending row that fits the report byte budget.");
            data.Position=data.Length-sizeof(int);
            int maximum=LaneStationTicks(next[0].Width,RidgeFelling.MaxTicks);
            writer.Write(maximum);
            data.Position=0;
            Require(DuelWire.ReadCutRows(reader,map,true,0).Single().Left==maximum,
                "Rejected the maximum legal work for this physical station.");
            data.Position=data.Length-sizeof(int);
            writer.Write(checked(maximum+1));
            data.Position=0;
            Refuse(()=>DuelWire.ReadCutRows(reader,map,true,0),"impossible pending duration");

            Reset(-1);
            data.Position=0;
            Refuse(()=>DuelWire.ReadCutRows(reader,map,false,0),"negative count");
            Reset(int.MaxValue);
            data.Position=0;
            Refuse(()=>DuelWire.ReadCutRows(reader,map,false,0),"oversized count");
            Reset(2);
            writer.Write(x); writer.Write(y); writer.Write(RidgeFelling.MinWidth);
            data.Position=0;
            Refuse(()=>DuelWire.ReadCutRows(reader,map,false,0),"short body");
            data.Position=0;
            Refuse(()=>RidgeMap.TransferCuts(new MatchStream(reader),map,null,false),"short saved body");
            data.Position=data.Length;
            writer.Write(x); writer.Write(y); writer.Write(RidgeFelling.MinWidth);
            data.Position=0;
            Refuse(()=>DuelWire.ReadCutRows(reader,map,false,0),"duplicate centre");
            Reset(1);
            writer.Write(x); writer.Write(y); writer.Write(map.Scale.MaximumLaneWidth+1);
            data.Position=0;
            Refuse(()=>DuelWire.ReadCutRows(reader,map,false,0),"invalid width");
            Reset(1);
            writer.Write(x); writer.Write(y); writer.Write(RidgeFelling.MinWidth); writer.Write(0);
            data.Position=0;
            Refuse(()=>DuelWire.ReadCutRows(reader,map,true,0),"zero pending work");

            data.SetLength(0);
            DuelWire.WriteCutRows(writer,map,next,true,payload);
            data.Position=0;
            var active=DuelWire.ReadCutRows(reader,map,true,payload);
            Require(active.Length==1 && active[0].Same(next[0]) && active[0].Left==1,
                "Lost unfinished work after 65,536 completed records.");
            Console.WriteLine($"PASS clearing wire and save {n} rows, {bytes} bytes, byte-budget and malformed controls");
        }

        private static void LaneWithHiddenHistory(RidgeMap survey,int id)
        {
            // Hold the private resource draw fixed. Only the first history
            // contains the hidden work being tested.
            var host=survey.WithPrivateDeposits();
            var live=CutBoard(host,work:RidgeConfig.Setting(GridField("fellTicks")).Initial);
            var control=CutBoard(host,work:live.Config.FellTicks);
            Require(live.ResourceFixtureMap.SameDeposits(control.ResourceFixtureMap),
                "Hidden lane controls used different private deposits.");
            int hand=AtWood(live,survey,0,id,RidgeSite.Access);
            Require(AtWood(control,survey,0,id,RidgeSite.Access)==hand,"Matched lane crew");
            var enemy=Own(live,1,Hull.Base);
            var old=new RidgeMap.Cut[ushort.MaxValue];
            for(int i=0;i<old.Length;i++)
            {
                int x=enemy.X+i%256-128,y=enemy.Y+i/256-128;
                old[i]=new RidgeMap.Cut(x,y,RidgeFelling.MinWidth,1,x,y);
            }
            live.StageLaneHistory(old);
            var before=live.View(0);
            var without=control.View(0);
            Require(before.LaneWork.Length==0 && SeatPacket(before).SequenceEqual(SeatPacket(without)),
                $"A hidden prefix changed the seat's report ({before.LaneWork.Length} visible work rows).");
            var g=CuttingPoint(survey,id);
            int width=RidgeFelling.GroupWidth(before,new[]{hand});
            var a=RidgeFelling.PreviewLane(before,hand,g.X,g.Y+g.Depth,g.X,
                g.Y+g.Depth-Math.Min(g.Depth,RidgeMap.ReliefPitch*3),width);
            var b=RidgeFelling.PreviewLane(without,hand,g.X,g.Y+g.Depth,g.X,
                g.Y+g.Depth-Math.Min(g.Depth,RidgeMap.ReliefPitch*3),width);
            Require(a.Allowed && b.Allowed && a.Order.Same(b.Order) && a.Ticks==b.Ticks && a.TravelTicks==b.TravelTicks,
                "A hidden prefix changed the cutting offer.");
            var mark=new RidgeFelling.Lane(a.Order).At(a.First);
            Scenario.Order(live,0,a.Order);
            Scenario.Order(control,0,b.Order);
            Until(live,3*Duel.Rate,()=>Actor(live,0,hand).WorkTicks>0,"The 65,536th working station was refused.");
            Advance(control,live.Tick-control.Tick);
            int remainder=LaneStationTicks(mark.Width,live.Config.FellTicks)-1;
            var seat=ShelterPacket(live,0);
            Require(seat.LaneWork.Single().Same(mark) && seat.LaneWork[0].Left==remainder &&
                SeatPacket(seat).SequenceEqual(SeatPacket(ShelterPacket(control,0))),
                "The first tick of the extra station differed or disclosed hidden work.");
            var saved=live.SaveState();
            var restored=Duel.RestoreState(saved);
            Require(restored.SaveState().SequenceEqual(saved),"Restore lost staged or new pending work.");
            Advance(live,remainder); Advance(restored,remainder); Advance(control,remainder);
            Require(live.View(0).Layout.Cuts.Done(mark) && live.SaveState().SequenceEqual(restored.SaveState()) &&
                SeatPacket(live.View(0)).SequenceEqual(SeatPacket(control.View(0))),
                "The additional station did not complete like the control after restore.");
            Console.WriteLine("PASS 65,536th physical clearing station, matched seat knowledge, work and restore");
        }

        private static int LaneStationTicks(int width,int groveTicks) =>
            checked((int)Math.Ceiling((decimal)width*RidgeSite.Access*groveTicks /
                (4L*RidgeMap.BridgeHalfWidth*RidgeMap.BridgeHalfWidth)));

        private static void CheckLaneClockPacket(DuelView view,RidgeMap.Cut station,int remaining,int limit)
        {
            Require(view.Tick>limit && view.Tick<=RidgeFelling.MaxTicks,
                $"Expected an elapsed tick above the station limit and within the grove limit. Tick {view.Tick}, station {limit}.");
            Require(view.LaneWork.Length==1 && view.LaneWork[0].Same(station) && view.LaneWork[0].Left==remaining,
                "The report did not retain the first lane station's remaining work.");

            // One count, three signed mm fields, one remaining-work field.
            // Define the layout independently of both codec directions.
            var expected=new byte[20];
            BinaryPrimitives.WriteInt32LittleEndian(expected,1);
            BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(4),station.X);
            BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(8),station.Y);
            BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(12),station.Width);
            BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(16),remaining);
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            using var reader=new BinaryReader(bytes);
            DuelWire.WriteCutRows(writer,view.Layout,view.LaneWork,true,0);
            Require(bytes.ToArray().SequenceEqual(expected),"Pending lane packet changed its packed layout.");
            bytes.Position=0;
            var read=DuelWire.ReadCutRows(reader,view.Layout,true,0);
            Require(bytes.Position==expected.Length && read.Length==1 && read[0].Same(station) &&
                read[0].Left==remaining,"The legal pending lane row lost its remaining duration.");

            // Change just the remaining value. This is a valid global grove
            // duration and the actual match tick, but too long for this width.
            bytes.Position=expected.Length-sizeof(int);
            writer.Write(view.Tick);
            bytes.Position=0;
            try { _=DuelWire.ReadCutRows(reader,view.Layout,true,0); }
            catch(InvalidDataException) { return; }
            throw new InvalidOperationException("Absolute match tick was accepted as the remaining lane duration.");
        }

        // Deliberately staged geometry. Identical knowledge reached via
        // different scouting directions must produce the same route corners
        // and closest working lips. A wider pass cannot regrow a narrow one.
        private static void LaneOrderGeometry(RidgeMap map,int id,int width)
        {
            var body=map.StandingWood(id)[0];
            int x=(body.L+body.R)/2,y=(body.T+body.B)/2;
            var marks=new[]{new RidgeMap.Cut(x,y,width),new RidgeMap.Cut(x+1900,y+1000,width),
                new RidgeMap.Cut(x+600,y+1900,width)};
            var a=map.ExtendCuts(marks);
            var b=map.ExtendCuts(marks.Reverse().ToArray());
            Require(a.CutPatches.SequenceEqual(b.CutPatches) && a.StandingWood(id).SequenceEqual(b.StandingWood(id)) &&
                a.GroveLips(id).SequenceEqual(b.GroveLips(id)),"Discovery order changed the remaining woodland.");
            var broader=a.ExtendCuts(new[]{new RidgeMap.Cut(x,y,width+1)});
            foreach(var p in a.CutPatches)
                Require(broader.CutAt(p.L,p.T) && broader.CutAt(p.R,p.B),"Widening put a stem back.");

            // Known radii for the 1,300 mm service reach, including a cap
            // radius exactly on a strip boundary. Canopy opens at 7,200 mm.
            var narrow=new RidgeMap.Cut(x-5000,y-1357,2700);
            var below=new RidgeMap.Cut(x,y-753,7199);
            var equal=new RidgeMap.Cut(x,y-753,7200);
            var wide=new RidgeMap.Cut(x,y+5200,7890);
            var before=map.ExtendCuts(new[]{wide,below,narrow,new RidgeMap.Cut(below.X,below.Y,narrow.Width)});
            var after=before.ExtendCuts(new[]{equal});
            var narrowStrips=ExpectedStrips(narrow.X,narrow.Y,1500);
            var belowStrips=ExpectedStrips(below.X,below.Y,3659);
            var equalStrips=ExpectedStrips(equal.X,equal.Y,3660);
            var wideStrips=ExpectedStrips(wide.X,wide.Y,4000);
            CheckStrips(before,narrowStrips.Concat(belowStrips).Concat(wideStrips).ToArray(),wideStrips);
            CheckStrips(after,narrowStrips.Concat(equalStrips).Concat(wideStrips).ToArray(),
                equalStrips.Concat(wideStrips).ToArray());
            Require(before.CutAt(below.X,below.Y) && !before.CanopyCutAt(below.X,below.Y) &&
                after.CanopyCutAt(equal.X,equal.Y),"The canopy changed at the wrong lane width.");

            // Independent little-endian row oracle. No strip, lookup, work
            // timer or visibility state belongs to a completed cut row.
            var raw=new byte[10*sizeof(int)];
            int offset=0;
            foreach(int value in new[]{3,narrow.X,narrow.Y,2700,equal.X,equal.Y,7200,wide.X,wide.Y,7890})
            {
                BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(offset),value);
                offset+=sizeof(int);
            }
            using var encoded=new MemoryStream();
            using var writer=new BinaryWriter(encoded);
            RidgeMap.TransferCuts(new MatchStream(writer),map,after.Cuts.Cuts,false);
            Require(encoded.ToArray().SequenceEqual(raw),"Completed cut rows changed shape or order.");
            RidgeMap DecodeRows()
            {
                using var reader=new BinaryReader(new MemoryStream(raw,false));
                var input=new MatchStream(reader);
                var rows=RidgeMap.TransferCuts(input,map,null,false);
                Require(input.Exhausted,"Unconsumed completed station bytes.");
                return map.WithCuts(RidgeMap.ReadCuts(rows));
            }
            var restored=DecodeRows();
            Require(restored.CutBounds.Length==3 && !ReferenceEquals(restored.Cuts,after.Cuts) &&
                restored.CutPatches.SequenceEqual(after.CutPatches) &&
                restored.CanopyCutAt(equal.X,equal.Y) && !restored.CanopyCutAt(narrow.X,narrow.Y),
                "Fresh cut index disagreed with completed physical rows.");
            raw.AsSpan(sizeof(int),3*sizeof(int)).CopyTo(raw.AsSpan(4*sizeof(int)));
            try { DecodeRows(); throw new InvalidOperationException("Accepted duplicate completed cut centre."); }
            catch(InvalidDataException) { }

            static (int L,int T,int R,int B)[] ExpectedStrips(int cx,int cy,int radius) =>
                Enumerable.Range(-radius,2*radius+1)
                    .GroupBy(offset=>Math.Floor(offset/500.0))
                    .Select(strip=>
                    {
                        int nearest=strip.Min(offset=>Math.Abs(offset));
                        int reach=(int)Math.Ceiling(Math.Sqrt(radius*radius-nearest*nearest));
                        return (cx-reach,cy+strip.Min(),cx+reach,cy+strip.Max());
                    }).ToArray();

            static void CheckStrips(RidgeMap field,(int L,int T,int R,int B)[] ground,
                (int L,int T,int R,int B)[] canopy)
            {
                int index=0;
                foreach(var patch in field.CutPatches)
                {
                    Require(index<ground.Length && patch==ground[index],"Cut strips changed shape or order.");
                    index++;
                }
                Require(index==ground.Length,"Missing canonical cut strips.");
                foreach(var strip in ground)
                    foreach(int px in new[]{strip.L-1,strip.L,(strip.L+strip.R)/2,strip.R,strip.R+1})
                        foreach(int py in new[]{strip.T-1,strip.T,strip.B,strip.B+1})
                        {
                            bool Inside((int L,int T,int R,int B) p) =>
                                p.L<=px && px<=p.R && p.T<=py && py<=p.B;
                            Require(field.CutAt(px,py)==ground.Any(Inside) &&
                                field.CanopyCutAt(px,py)==canopy.Any(Inside),
                                $"Ground or canopy cut differs at ({px},{py}).");
                        }
            }
        }

        // Staged service approach only. Record ordinary commands and read
        // the resulting route from a fresh seat packet, including the rival.
        public static void LaneClearing()
        {
            for(int seat=0;seat<2;seat++)
            {
                var survey=ClearingSurvey(seat!=0);
                int id=CuttingStand(survey,seat);
                var g=CuttingPoint(survey,id);
                var d=CutBoard(survey,work:RidgeConfig.Setting(GridField("fellTicks")).Initial);
                int hand=AtWood(d,survey,seat,id,RidgeSite.Access);
                var v=d.View(seat);
                int width=RidgeFelling.GroupWidth(v,new[]{hand});
                int x=g.X,y=g.Y+g.Depth,x2=x+seat*RidgeMap.ReliefPitch/2,y2=y-Math.Min(g.Depth,RidgeMap.ReliefPitch*3);
                if(seat==0)
                {
                    LaneProfiles(v.Layout,v.Config);
                    LaneWireLimits(v.Layout);
                    Scenario.Isolated(()=>LaneWithHiddenHistory(survey,id));
                    LaneOrderGeometry(v.Layout,id,width);
                    LaneEscort(v,hand,x,y,y2);
                    Scenario.Isolated(()=>ScaledLane(survey,id));
                }
                var lane=RidgeFelling.PreviewLane(v,hand,x,y,x2,y2,width);
                Require(lane.Allowed && lane.Width==width && lane.Ticks>1 && !lane.Exposed &&
                    RidgeFelling.GroupWidth(v,Array.Empty<int>())==0 && DirectiveCodec.RidgeFrame(lane.Order,false),
                    $"Seat {seat} lane: {lane.Reason} at {x},{y} to {x2},{y2}, width={width}.");
                var wide=RidgeFelling.PreviewLane(v,hand,x,y,x2,y2,2*RidgeMap.BridgeHalfWidth);
                var largest=RidgeFelling.PreviewLane(v,hand,x,y,x2,y2,v.Layout.Scale.MaximumLaneWidth);
                Require(wide.Allowed && wide.Exposed && wide.Ticks>lane.Ticks && largest.Allowed &&
                    largest.Exposed && largest.Ticks>=wide.Ticks,"Wide cut must quote more work and exposure.");
                Require(!v.Layout.WoodlandClear(x,y,x2,y2,0,0) && v.Layout.CutBounds.IsEmpty &&
                    !RidgeFelling.PreviewLane(v,hand,x,y,x,y,width).Allowed &&
                    !RidgeFelling.PreviewLane(v,hand,x,y,x2,y2,RidgeFelling.MinWidth-1).Allowed &&
                    !RidgeFelling.PreviewLane(v,hand,x,y,x2,y2,v.Layout.Scale.MaximumLaneWidth+1).Allowed &&
                    !d.Apply(1-seat,lane.Order),"Invalid or remote lane accepted.");
                Require(DirectiveCodec.RidgeFrame(new Directive(Maneuver.ClearSite,hand,id,flags:OrderFlags.Cautious),false) &&
                    DirectiveCodec.RidgeFrame(new Directive(Maneuver.ClearSite,hand,id,flags:OrderFlags.Direct),false),
                    "Plain clearing lost its travel policy.");
                var bad=new Directive(Maneuver.ClearSite,hand,x,y,width,OrderFlags.Exact|OrderFlags.Append,x2,y2);
                Require(!DirectiveCodec.RidgeFrame(bad,false) && !d.Apply(seat,bad),"Invalid lane extension accepted.");
                // Deliberately invalid preview: a known wreck on the face
                // must block cutting without exposing any remote salvage.
                var obstruction=ShelterPacket(d,seat);
                obstruction.Wrecks=new[]{new Wreck { Id=hand, Kind=Hull.Patrol,X=x,Y=y+RidgeSite.Access,Amount=1,Reusable=true }};
                Require(!RidgeFelling.PreviewLane(obstruction,hand,x,y,x2,y2,width).Allowed &&
                    RidgeFelling.PreviewLane(v,hand,x,y,x2,y2,width).Allowed,"Wreck obstructed the wrong survey.");
                var stripped=obstruction.Wrecks[0];
                stripped.Reusable=false; obstruction.Wrecks=new[]{stripped};
                Require(RidgeFelling.PreviewLane(obstruction,hand,x,y,x2,y2,width).Allowed,
                    "Recoverable parts still blocked a work face after removing the hull.");
                var firstStation=new RidgeFelling.Lane(lane.Order).At(lane.First);
                int stationLimit=LaneStationTicks(firstStation.Width,RidgeFelling.MaxTicks);
                Advance(d,Math.Max(0,stationLimit+1-d.Tick));
                Scenario.Order(d,seat,lane.Order);
                Until(d,3*Duel.Rate,()=>Actor(d,seat,hand).WorkTicks>0,"Lane crew never reached the first station.");
                int left=Actor(d,seat,hand).WorkTicks;
                Require(left==LaneStationTicks(firstStation.Width,d.Config.FellTicks)-1,
                    "Elapsed time changed the independently calculated work after the first cutting tick.");
                var before=ShelterPacket(d,seat);
                Require(before.Layout.CutBounds.IsEmpty && before.LaneWork.Length==1 && before.LaneWork[0].Left==left &&
                    ShelterPacket(d,1-seat).LaneWork.Length==0,$"Partial lane mismatch: ours {before.LaneWork.Length}, left {left}, rival {ShelterPacket(d,1-seat).LaneWork.Length}, stations {before.Layout.CutBounds.Length}.");
                CheckLaneClockPacket(before,firstStation,left,stationLimit);
                Scenario.Order(d,seat,lane.Order);
                Require(Actor(d,seat,hand).WorkTicks==left,"Repeat restarted lane work.");
                Order(d,seat,Maneuver.Stop,hand);
                const int heldTicks=3;
                Advance(d,heldTicks);
                var interrupted=ShelterPacket(d,seat);
                Require(interrupted.Tick==before.Tick+heldTicks && Actor(d,seat,hand).WorkTicks==0 &&
                    interrupted.Layout.Blocked(x2,y2),"The stopped crew retained work or elapsed time opened the lane.");
                CheckLaneClockPacket(interrupted,firstStation,left,stationLimit);
                var resume=RidgeFelling.PreviewLane(interrupted,hand,x,y,x2,y2,width);
                Require(resume.Allowed && resume.Ticks==lane.Ticks-1 && interrupted.Layout.CutBounds.IsEmpty,
                    $"Interrupted lane changed the quote: {lane.Ticks} to {resume.Ticks} ({resume.Reason}).");
                Scenario.Order(d,seat,resume.Order);
                var saved=d.SaveState();
                var restored=Duel.RestoreState(saved);
                Require(saved.SequenceEqual(restored.SaveState()),"Lane work changed at restore.");
                Advance(d,left); Advance(restored,left);
                var part=ShelterPacket(d,seat);
                Require(part.Layout.CutAt(x,y) && !part.Layout.CutAt(x2,y2) && !part.Layout.CanopyCutAt(x,y) &&
                    !v.Layout.CutAt(x,y) && part.Layout.Blocked(x2,y2) && ShelterPacket(d,1-seat).Layout.CutBounds.IsEmpty &&
                    d.SaveState().SequenceEqual(restored.SaveState()),"Opening leaked, skipped work or diverged after restore.");
                var midway=d.SaveState();
                var again=Duel.RestoreState(midway);
                Require(midway.SequenceEqual(again.SaveState()),"Cut geometry or job changed at restore.");
                int tick=d.Tick;
                Until(d,10*Duel.Rate,()=>Actor(d,seat,hand).State!=Work.Fell,"Lane did not advance.");
                Advance(again,d.Tick-tick);
                var done=ShelterPacket(d,seat);
                var mover=Actor(d,seat,hand);
                Require(done.Layout.CutAt(x2,y2) && RidgeConvoy.Clear(done.Layout,Hull.Worker,x,y,x2,y2) &&
                    done.Layout.WoodlandSight(x,y,x2,y2) && !done.Layout.Cleared(id) && done.Stock==v.Stock && d.SaveState().SequenceEqual(again.SaveState()) &&
                    ShelterPacket(d,1-seat).Layout.CutBounds.IsEmpty,
                    $"Incomplete lane or changed economy: {mover.Standby}, ({mover.X},{mover.Y}), tick={d.Tick}.");
                // Move the cutter clear first. A hostile worker can discover
                // and traverse a real opening without any ownership grant.
                var aside=(X:x+1900,Y:y+RidgeSite.Access);
                March(d,seat,hand,aside);
                Until(d,10*Duel.Rate,()=>At(Actor(d,seat,hand),aside),"Cutter failed to release the lane.");
                int rival=AtWood(d,survey,1-seat,id,1900);
                d.Step();
                var discovered=ShelterPacket(d,1-seat);
                Require(discovered.Layout.CutAt(x,y) && discovered.Layout.CutAt(x2,y2),
                    "Observed opening never reached the other seat.");
                March(d,1-seat,rival,(x2,y2));
                Until(d,10*Duel.Rate,()=>At(Actor(d,1-seat,rival),(x2,y2)),"Rival could not traverse the lane.");
                if(seat==0)
                {
                    March(d,1-seat,rival,(x,y+1900));
                    Until(d,10*Duel.Rate,()=>At(Actor(d,1-seat,rival),(x,y+1900)),"Rival lost the reverse route.");
                    March(d,1-seat,rival,(x-2200,y+1900));
                    Until(d,10*Duel.Rate,()=>At(Actor(d,1-seat,rival),(x-2200,y+1900)),"Failed to release the rival.");
                    var widen=RidgeFelling.PreviewLane(d.View(seat),hand,x,y,x2,y2,largest.Width);
                    Require(widen.Allowed && widen.Exposed,"A legal widening was refused: "+widen.Reason);
                    Scenario.Order(d,seat,widen.Order);
                    // Include the separately quoted trip between stations.
                    // The end-of-step dispatch can add one tick per mark.
                    int allowance=widen.TravelTicks+widen.Ticks+new RidgeFelling.Lane(widen.Order).Steps+Duel.Rate;
                    Until(d,allowance,()=>Actor(d,seat,hand).State!=Work.Fell,
                        $"Broad lane failed to advance ({widen.TravelTicks} travel + {widen.Ticks} work).");
                    var open=ShelterPacket(d,seat).Layout;
                    Require(open.Cuts.Done(new RidgeMap.Cut(x,y,widen.Width)) && open.CanopyCutAt(x,y) &&
                        open.Overhead(x,y)==RidgeMap.Canopy.Open &&
                        !done.Layout.CanopyCutAt(x,y),"Wide clearance retained cover or changed the old layer.");
                }
                Scenario.ObserveOutcome($"worker/lane/seat-{seat}",
                    new { Seat=seat, survey.SurveyStamp, MapSpan=survey.Span, Feature=id, Worker=hand, Width=width, d.Tick,
                         RivalArrived=At(Actor(d,1-seat,rival),seat==0 ? (x-2200,y+1900) : (x2,y2)),
                         RivalKnowsLane=discovered.Layout.CutAt(x2,y2) }, casePrefix: "ESTUARY.");
                Console.WriteLine($"PASS durable lane seat {seat} width {width} mm, approach {lane.TravelTicks}, work {lane.Ticks}, broad {wide.Ticks}, interruption, hostile traversal, observation and replay");
            }
        }
    }
}
