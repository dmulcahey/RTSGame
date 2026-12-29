#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Geometry witnesses are chosen before any orders. A permit fixes
        // two X coordinates, not a row, a particular river or a player's side.
        private static RidgeMap BridgeSurvey(bool compact) =>
            PassageBoard(m=>FieldSlot(m,i=>m.SpanNearY(i)!=m.SpanFarY(i))>=0,
                "oblique field project",compact,compact ? 119 : 68231);

        internal static (int Span,int West,int East) SkewLanding(RidgeMap field,int permit=-1)
        {
            for(int i=field.PublicCount;i<field.SpanCount;i++)
            {
                if(permit>=0 && i!=permit || field.BuiltMask.Contains(i)) continue;
                int west=field.SpanNearY(i),east=field.SpanFarY(i);
                if(west!=east && field.CanBridge(i,west,east)) return (i,west,east);
            }
            // A nominally horizontal reach can still accept a legal skew.
            for(int i=field.PublicCount;i<field.SpanCount;i++)
            {
                if(permit>=0 && i!=permit || field.BuiltMask.Contains(i)) continue;
                foreach(var row in field.BridgeRanges(i))
                foreach(int dy in new[]{RidgeMap.ReliefPitch+1,1,-1,-RidgeMap.ReliefPitch-1})
                    if(field.CanBridge(i,row.Min,row.Min+dy)) return (i,row.Min,row.Min+dy);
            }
            throw new InvalidOperationException($"No oblique field landing on {field.Code}, slot {permit}");
        }

        private static IEnumerable<(int Span,int Y)> StraightSites(RidgeMap field)
        {
            for(int i=field.PublicCount;i<field.SpanCount;i++)
            {
                if(field.BuiltMask.Contains(i)) continue;
                foreach(var row in field.BridgeRanges(i))
                    if(field.CanBridge(i,row.Min)) yield return (i,row.Min);
            }
        }

        internal static (int Span,int Y) StraightLanding(RidgeMap field,Func<int,int,bool>? accepts=null)
        {
            foreach(var site in StraightSites(field))
                if(accepts==null || accepts(site.Span,site.Y)) return site;
            throw new InvalidOperationException($"No supported straight field landing on {field.Code}");
        }

        private static int WorkFace(RidgeMap survey,int span,Func<int,bool> accepts) =>
            StraightLanding(survey,(i,y)=>i==span && accepts(y)).Y;

        private static bool ServiceableRow(RidgeMap field,int span,int y)
        {
            for(int end=0;end<2;end++)
            {
                var face=RidgeBridgePermit.BridgeFace(field,span,end,y,y,Hull.Worker,0);
                if(!RidgeConvoy.Fits(field,Hull.Worker,face.X,face.Y)) return false;
            }
            return true;
        }

        public static void FreeBankChecks()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                bool compact=seat!=0;
                var survey=PassageBoard(m=>m.PublicCount>0 && m.FieldCount>=3 &&
                    StraightSites(m).Any(p=>ServiceableRow(m,p.Span,p.Y)),
                    "multiple independent field projects",compact,compact ? 119 : 11);
                BankGeometry(survey,seat);
                var host=survey.WithPrivateDeposits();
                FieldAndExtras(host,seat);
                CompetingLandings(host,seat);
                FacilityLanding(host,seat);
                Console.WriteLine($"PASS {survey.Code} seat {seat}, surveyed endpoints, service edges, " +
                    "independent paid projects, limits, crossing, collapse, repair and private contention");
            }
        }

        private static void BankGeometry(RidgeMap survey,int seat)
        {
            var free=survey.WithSites(Array.Empty<RidgeSite>());
            Require(free.FreePlacement && !survey.FreePlacement && free.Survey==survey &&
                free.BuiltMask==free.PublicMask && free.OpenMask==free.PublicMask &&
                !free.CanBridge(-1,0) && !free.CanBridge(free.SpanCount,0),
                "Survey grew an installation or admitted an unknown permit");
            for(int i=0;i<free.PublicCount;i++)
            {
                var d=free.Spans[i];
                Require(!free.CanBridge(i,d.Y,d.TY) && free.BridgeCoordinate(i,d.Y,d.TY) &&
                    !free.BridgeCoordinate(i,d.Y+1,d.TY) && !free.BridgeCoordinate(i,d.Y,d.TY-1) &&
                    free.SpanDeckHeight(i,d.X)==d.StartHeight && free.SpanDeckHeight(i,d.TX)==d.EndHeight,
                    $"Public crossing {i} moved, changed height or accepted a field order");
            }
            for(int i=free.PublicCount;i<free.SpanCount;i++)
            {
                var band=free.BridgeBand(i);
                Require(!free.CanBridge(i,band.Min-1,band.Min) && !free.CanBridge(i,band.Max,band.Max+1),
                    $"Accepted an unsupported endpoint at {i}");
                foreach(var row in free.BridgeRanges(i))
                    Require(row.Min>=band.Min && row.Max<=band.Max && free.CanBridge(i,row.Min) &&
                        free.CanBridge(i,row.Max) && free.TryBridgeSite(i,row.Min,out int exact) && exact==row.Min,
                        $"Unbuildable straight suggestion on {i}");
            }

            // A real shore tower touches the service edge. Shift it one mm
            // towards the centre and the physical and reported cases diverge.
            int sign=seat==0 ? -1 : 1;
            var size=free.Scale.Site(Hull.Tower);
            RidgeSite TowerAt(int span,int at,int shift)=>new RidgeSite(130,seat,Hull.Tower,
                free.BridgeAnchor(span,seat).X+sign*(size.HalfX-1),at+shift,0,free.Scale);
            var (slot,y)=StraightLanding(free,(i,at)=>free.Fits(TowerAt(i,at,0)));
            int half=free.FullHalfWidth(slot);
            var tower=TowerAt(slot,y,0);
            int touch=half+size.HalfY;
            Require(!free.MeetsLanding(slot,y,y,TowerAt(slot,y,touch)) &&
                free.MeetsLanding(slot,y,y,TowerAt(slot,y,touch-1)) &&
                !free.DecksOverlap(slot,y,y,slot,y+2*half,y+2*half) &&
                free.DecksOverlap(slot,y,y,slot,y+2*half-1,y+2*half-1),
                "Flush contact and positive overlap disagreed at the steel edge");
            var support=new RidgeSite(-1,seat,Hull.Depot,tower.X,tower.Y,size.HalfX,size.HalfY);
            var busy=survey.WithSites(new[]{tower});
            var equipment=survey.WithSites(Array.Empty<RidgeSite>(),new[]{support});
            Require(!busy.CanBridge(slot,y) && !equipment.CanBridge(slot,y) &&
                !busy.WithPassages(default).CanBridge(slot,y) && free.CanBridge(slot,y) &&
                (!busy.TryBridgeSite(slot,y,out int alternate) || alternate!=y && busy.CanBridge(slot,alternate)),
                "A disclosed occupied shoe survived, or an older map was mutated");
            var mask=free.PublicMask.With(slot);
            int[] ys=Enumerable.Range(0,free.SpanCount).Select(free.SpanNearY).ToArray();
            int[] ends=Enumerable.Range(0,free.SpanCount).Select(free.SpanFarY).ToArray();
            ys[slot]=ends[slot]=y;
            var built=free.WithWorks(mask,ys,mask,0,farSites:ends);
            var deck=built.Deck(slot);
            Require(built.SpanNearY(slot)==y && built.SpanFarY(slot)==y &&
                built.SpanDeckHeight(slot,deck.X)==deck.StartHeight &&
                built.SpanDeckHeight(slot,deck.TX)==deck.EndHeight &&
                built.Clear(deck.X,y,deck.TX,y) && !free.Clear(deck.X,y,deck.TX,y) &&
                !built.Fits(tower) && !built.WithPassages(free.PublicMask).Fits(tower),
                "A field deck failed to support travel or lost its broken footing");
            bool refused=false;
            try { busy.WithWorks(mask,ys,mask,0,farSites:ends); }
            catch(ArgumentException) { refused=true; }
            var partial=busy.WithReportedWorks(mask,ys,mask,0,farSites:ends);
            var prior=equipment.WithReportedWorks(mask,ys,mask,0,farSites:ends);
            Require(refused && partial.Open(slot) && partial.SpanY(slot)==y &&
                partial.Structures.Single().Id==tower.Id && prior.Supports.Single().Id==support.Id &&
                partial.Blocked(tower.X,y) && busy.BuiltMask==free.PublicMask,
                "Physical overlap accepted or a remembered obstacle disappeared");
            refused=false;
            ends[slot]++;
            try { built.WithWorks(mask,ys,mask,0,farSites:ends); }
            catch(ArgumentException) { refused=true; }
            Require(refused,"A published installation silently moved its second shoe");
        }

        private static Duel NewFreeRiver(RidgeMap survey,bool single=false)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                single?SingleLimit():RiverSettings(),false,survey,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Free crossing readiness");
            return d;
        }

        private static void FieldAndExtras(RidgeMap survey,int seat)
        {
            foreach(bool single in new[]{true,false})
            {
                var d=NewFreeRiver(survey,single);
                var prior=d.View(seat);
                var map=prior.Layout;
                int cost=d.Config.BridgePrice(prior.Own,true);
                int ticks=d.Config.BridgeTicks(prior.Own,true);
                var (slot,y)=StraightLanding(map,(i,at)=>ServiceableRow(map,i,at));
                var face=RidgeBridgePermit.BridgeFace(map,slot,seat,y,y,Hull.Worker,0);
                int a=TerrainStand(d,map,seat,Hull.Worker,face.X,face.Y);
                int extra=FieldSlot(map,i=>i!=slot &&
                    !map.DecksOverlap(slot,y,y,i,map.SpanNearY(i),map.SpanFarY(i)) &&
                    d.OpenProjectStand(Hull.Worker,CrewStand(map,i,seat).X,CrewStand(map,i,seat).Y));
                Require(extra>=0,"Second independent permit missing");
                var other=CrewStand(map,extra,seat);
                int b=TerrainStand(d,map,seat,Hull.Worker,other.X,other.Y);
                var opening=ShelterPacket(d,seat);
                var selected=new HashSet<int>{a,b};
                Require(RidgeBridgePermit.Preview(opening,slot).SelectAt(opening.Units,selected,y,out _)?.Id==a &&
                    RidgeBridgePermit.Preview(opening,extra).Select(opening.Units,selected,out _)?.Id==b &&
                    RidgeBridgePermit.Preview(opening,slot).SelectAt(opening.Units,selected,map.BridgeBand(slot).Min-1,out _)==null,
                    "Wrong work face or an unsupported location selected");
                var order=RidgeBridgePermit.Place(map,a,slot,y,y);
                CheckPermit(d,1-seat,order,false);
                CheckPermit(d,seat,order,true);
                d.Step();
                var second=RidgeBridgePermit.Place(map,b,extra,map.SpanNearY(extra),map.SpanFarY(extra));
                CheckPermit(d,seat,second,!single);
                Advance(d,ticks-1);
                int debit=cost*(single ? 1 : 2);
                var held=ShelterPacket(d,seat);
                var first=opening.Layout.OpenMask.With(slot);
                Require(held.Stock==opening.Stock-debit && held.Layout.OpenMask==first &&
                    held.Passages[slot].Left==0 && held.Passages[extra].Left==(single ? 0 : 1),
                    "Quote, cap or premature completion");
                d.Step();
                var v=ShelterPacket(d,seat);
                var mask=single ? first : first.With(extra);
                Require(v.Layout.OpenMask==mask && v.Layout.BuiltMask==mask &&
                    v.Layout.SpanNearY(slot)==y && v.Layout.SpanFarY(slot)==y &&
                    v.Stock==opening.Stock-debit && v.Layout.SameSurvey(map) && !opening.Layout.Open(slot),
                    "A deck moved, the held report changed or the crew paid twice");
                if(single) continue;
                Require(v.Layout.SpanNearY(extra)==map.SpanNearY(extra) && v.Layout.SpanFarY(extra)==map.SpanFarY(extra),
                    "Translated an independent project to a different reach");
                var exit=RidgeBridgePermit.BridgeFace(map,slot,1-seat,y,y,Hull.Worker,0);
                March(d,seat,a,exit);
                int budget=Duel.Rate*(Math.Abs(face.X-exit.X)/Math.Max(1,Actor(d,seat,a).Speed)+9);
                bool used=false;
                while(budget-->0 && !At(Actor(d,seat,a),exit))
                {
                    d.Step();
                    var worker=Actor(d,seat,a);
                    if(Math.Abs(worker.X-map.SpanX(slot))<map.GapHalf(slot) &&
                        Math.Abs(worker.Y-y)<=v.Layout.LaneClearance(slot)) used=true;
                }
                Require(used && At(Actor(d,seat,a),exit),"Worker missed the actual paid deck");
                // Fire from the deck centre. Only the movement of the gun
                // out of the doomed section is staged, never the collapse.
                int gun=TerrainStand(d,map,seat,Hull.Heavy,map.SpanX(slot),y);
                CheckPermit(d,seat,new Directive(Maneuver.Breach,gun,slot),true);
                Until(d,360,()=>d.View(seat).Passages[slot].Warning>0,"No collapse warning");
                var park=OpenStrip(map,RidgeMap.ReliefPitch,Clearance,anchor:face,
                    accept:(x,z)=>Math.Abs(z-y)>map.FullHalfWidth(slot)+map.Scale.Wall(Hull.Heavy) &&
                        d.OpenForStage(gun,x,z));
                d.StageReach(gun,park);
                Until(d,d.Config.CollapseTicks+1,()=>!d.View(seat).Layout.Open(slot),"Paid crossing stayed open");
                var gap=ShelterPacket(d,seat).Layout;
                Require(gap.SpanNearY(slot)==y && gap.SpanFarY(slot)==y && gap.Open(extra) &&
                    !gap.CanBridge(slot,y+1) && !gap.Clear(face.X,y,exit.X,y),"Collapse moved or erased a footing");
                CheckPermit(d,seat,RidgeBridgePermit.Place(map,a,slot,y+1,y+1),false);
                CheckPermit(d,seat,new Directive(Maneuver.Engineer,a,slot),true);
                Advance(d,ticks);
                var repaired=ShelterPacket(d,seat);
                Require(repaired.Layout.OpenMask==mask && repaired.Layout.SpanNearY(slot)==y &&
                    repaired.Stock==opening.Stock-debit-cost,"Paid repair moved or charged wrong rate");
            }
        }

        private static void CompetingLandings(RidgeMap survey,int seat)
        {
            int rival=1-seat;
            var live=NewFreeRiver(survey);
            var quiet=NewFreeRiver(survey);
            var map=live.View(seat).Layout;
            var (slot,y)=StraightLanding(map,(i,at)=>ServiceableRow(map,i,at) &&
                map.Spans[i].TX-map.Spans[i].X>live.Config.Sight(Hull.Worker));
            int Add(Duel game,int owner,int end)
            {
                var face=RidgeBridgePermit.BridgeFace(map,slot,end,y,y,Hull.Worker,0);
                return TerrainStand(game,map,owner,Hull.Worker,face.X,face.Y);
            }
            (int First,int Second) Stage(Duel game)=>(Add(game,seat,0),Add(game,rival,1));
            var team=Stage(live);
            Require(team==Stage(quiet),"Different paired starts");
            var first=RidgeBridgePermit.Place(map,team.First,slot,y,y);
            var second=RidgeBridgePermit.Place(map,team.Second,slot,y,y);
            CheckPermit(live,seat,first,true);
            bool Same()=>SeatPacket(live.View(rival)).SequenceEqual(SeatPacket(quiet.View(rival)));
            Require(Same(),"A concealed proposal leaked");
            foreach(var d in new[]{live,quiet}) CheckPermit(d,rival,second,true);
            Require(Same(),"Remote overlap exposed the private booking");
            foreach(var d in new[]{live,quiet}) Order(d,rival,Maneuver.Stop,team.Second);
            Require(Same() && live.View(rival).Stock==live.Config.StartAlloy,"Cancellation probed a competing order");
            CheckPermit(live,rival,second,true);
            Advance(live,2);
            var held=ShelterPacket(live,rival);
            Require(held.Stock==live.Config.StartAlloy && Actor(live,rival,team.Second).Standby==Standby.NoLane &&
                held.Units.All(x=>x.Id!=team.First) && held.Passages[slot].Builder==0 &&
                held.Passages[slot].Total==0 && held.Passages[slot].Y==map.SpanNearY(slot) &&
                held.Passages[slot].FarY==map.SpanFarY(slot) &&
                RidgeBridgePermit.Preview(held,slot).UnavailableAtBank(Actor(live,rival,team.Second)),
                "Contested footing leaked an occupant or failed to give a persistent generic refund");
            Order(live,seat,Maneuver.Stop,team.First);
            CheckPermit(live,rival,second,true);
            Advance(live,live.Config.BridgeTicks(held.Own,true));
            var retry=ShelterPacket(live,rival);
            Require(retry.Stock==held.Stock-live.Config.BridgePrice(held.Own,true) && retry.Layout.Open(slot) &&
                retry.Layout.SpanNearY(slot)==y && retry.Layout.SpanFarY(slot)==y,"Released shoe could not be reused");
        }

        // A builder and an engineer can reach opposite banks in the same
        // tick. Only the first physical handoff spends the materials.
        private static void FacilityLanding(RidgeMap survey,int seat)
        {
            // Stage opposite work faces on the same private realization.
            // Reverse the player roles without requiring a mirrored map.
            var live=NewFreeRiver(survey);
            var quiet=NewFreeRiver(survey);
            var field=live.View(seat).Layout;
            int rival=1-seat;
            var size=survey.Scale.Site(Hull.Tower);
            int stand=size.HalfY+survey.Scale.Service(Hull.Worker);
            int TowerX(int slot,int end)=>field.BridgeAnchor(slot,end).X+
                (end==0 ? -1 : 1)*(size.HalfX-RidgeMap.ReliefPitch);
            bool Face(int i,int end,int owner,int y)
            {
                int x=TowerX(i,end);
                var lot=new RidgeSite(-1,owner,Hull.Tower,x,y,0,survey.Scale);
                return field.Fits(lot) && field.MeetsLanding(i,y,y,lot) &&
                    live.OpenProjectStand(Hull.Worker,x,y-stand) &&
                    RidgeSiting.WorkFaces(field,lot).Contains((x,y-stand));
            }
            var (slot,landing)=StraightLanding(field,(i,y)=>Face(i,0,seat,y) && Face(i,1,rival,y) &&
                ServiceableRow(field,i,y) && field.Spans[i].TX-field.Spans[i].X>live.Config.Sight(Hull.Worker));
            var face=RidgeBridgePermit.BridgeFace(field,slot,0,landing,landing,Hull.Worker,0);
            int near=TowerX(slot,0),far=TowerX(slot,1);
            (int Crew,int Local,int Away) Stage(Duel d) =>
                (TerrainStand(d,field,seat,Hull.Worker,face.X,face.Y),
                 TerrainStand(d,field,seat,Hull.Worker,near,landing-stand),
                 TerrainStand(d,field,rival,Hull.Worker,far,landing-stand));
            var team=Stage(live);
            Require(team==Stage(quiet),"Different mixed starts");
            var local=new Directive(Maneuver.PlaceTower,team.Local,near,landing);
            var away=new Directive(Maneuver.PlaceTower,team.Away,far,landing);
            var bridge=RidgeBridgePermit.Place(field,team.Crew,slot,landing,landing);
            int start=live.Config.StartAlloy;
            // A paid but travelling crew has no physical claim yet.
            // Releasing either order must refund before handoff.
            Require(live.Apply(seat,local),"Owned tower reservation");
            CheckPermit(live,seat,bridge,true);
            Order(live,seat,Maneuver.Stop,team.Crew);
            Order(live,seat,Maneuver.Stop,team.Local);
            Require(live.View(seat).Stock==start,"Unstarted orders lost escrow");
            CheckPermit(live,seat,bridge,true);
            live.Step(); quiet.Step();
            Require(RidgeSiting.Probe(ShelterPacket(live,seat),team.Local,Hull.Tower,near,landing).Length>0 &&
                !live.Apply(seat,local),"Own bridge crew and foundation both reserved");
            // A hidden rival proposal is never a map obstacle.
            foreach (var d in new[]{live,quiet})
                Require(RidgeSiting.Probe(ShelterPacket(d,rival),team.Away,Hull.Tower,far,landing).Length==0 &&
                    d.Apply(rival,away),"Opposite seat exposed remote bridge order");
            Require(SeatPacket(live.View(rival)).SequenceEqual(SeatPacket(quiet.View(rival))),
                "Unequal hidden mixed booking receipts");
            Advance(live,2);
            int spent=start-live.Config.BridgePrice(live.View(seat).Own,true);
            var bounced=ShelterPacket(live,rival);
            // Construction holds its unspent quote while a work face
            // is blocked. Stop releases it exactly once.
            var builder=Actor(live,rival,team.Away);
            Require(live.View(seat).Stock==spent && builder.PaidAlloy==live.Config.Price(Hull.Tower) &&
                bounced.Stock+builder.PaidAlloy==start && builder.RouteHeld && builder.State==Work.Build &&
                builder.Standby==Standby.NoLane && bounced.Passages[slot].Builder==0 &&
                bounced.Layout.Structures.All(s=>s.X!=far || s.Y!=landing),
                $"Late tower race {survey.Code} y={landing}, seat={seat}, stock={live.View(seat).Stock}/{bounced.Stock} " +
                $"crew={Actor(live,rival,team.Away).Standby} builder={bounced.Passages[slot].Builder}");
            Order(live,rival,Maneuver.Stop,team.Away);
            Require(live.View(rival).Stock==start && Actor(live,rival,team.Away).PaidAlloy==0,
                "Cancelling a blocked tower failed to refund exactly once");
            Order(live,seat,Maneuver.Stop,team.Crew);
            Require(live.Apply(rival,away),"Stopped crew did not release landing");
            Advance(live,2);
            var foundation=ShelterPacket(live,rival);
            Require(foundation.Stock==start-live.Config.Price(Hull.Tower) &&
                foundation.Layout.Structures.Any(s=>s.X==far && s.Y==landing),
                "Reissued foundation missing or incorrectly charged");
            // Reverse the race. The tower is beyond the builder's sight.
            CheckPermit(live,seat,bridge,true);
            Advance(live,2);
            var noLane=ShelterPacket(live,seat);
            var engineer=Actor(live,seat,team.Crew);
            Require(noLane.Stock+engineer.PaidAlloy==spent && engineer.PaidAlloy==start-spent &&
                engineer.Standby==Standby.Unsafe && engineer.State==Work.Engineer &&
                noLane.Layout.CanBridge(slot,landing) && noLane.Layout.Structures.All(s=>s.X!=far || s.Y!=landing),
                $"Hidden foundation {survey.Code} stock={noLane.Stock} crew={engineer.Standby} escrow={engineer.PaidAlloy}");
            Order(live,seat,Maneuver.Stop,team.Crew);
            Require(live.View(seat).Stock==spent,"Hidden foundation consumed the bridge escrow");
            var building=foundation.Layout.Structures.Single(s=>s.X==far && s.Y==landing);
            var lookout=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(building,Hull.Scout,i))
                .First(p=>live.OpenProjectStand(Hull.Scout,p.X,p.Y) && foundation.Layout.FireLine(p.X,p.Y,far,landing));
            TerrainStand(live,field,seat,Hull.Scout,lookout.X,lookout.Y);
            live.Step();
            var spotted=ShelterPacket(live,seat);
            Require(spotted.Layout.Structures.Any(s=>s.Id==building.Id) && !spotted.Layout.CanBridge(slot,landing),
                "Scouted foundation did not obstruct the landing");
            CheckPermit(live,seat,bridge,false);
        }
    }
}
