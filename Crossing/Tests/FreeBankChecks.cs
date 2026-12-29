#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Independent 68231 west-bank probes shared by the collision and
        // order tests. The two oblique lips differ by an odd 10,501 mm.
        private const int HighField = -12000, HighExtra = 26921;
        private const int ObliqueRise = 10501;
        private static RidgeMap BridgeSurvey(bool compact)=>RidgeMap.Generate(compact ? 119 : 68231,compact);

        // A free permit addresses both banks of the working reach. Do
        // not infer its location from the distant public crossing.
        internal static int SkewWest(RidgeMap survey)
        {
            var field=survey.FreePlacement ? survey : survey.ForDeployment();
            foreach(var run in field.BridgeRanges(2))
            {
                // Avoid the edge so both the straight and skew orders fit.
                int west=run.Max-ObliqueRise-347;
                if(west>=run.Min && field.CanBridge(2,west,west+ObliqueRise)) return west;
            }
            throw new InvalidOperationException($"No skew work face on {survey.Code}");
        }

        // Two upper decks and one lower deck deliberately permute project
        // order. The off-grid test points leave room to probe contact at
        // each exact service edge and the millimetre immediately inside.
        private static (int Field,int Extra,int Third) FieldSites(RidgeMap map)
        {
            var runs=map.ForDeployment().BridgeRanges(2);
            int width=2*RidgeMap.BridgeHalfWidth;
            var north=runs.First(r=>r.Max<map.MainY && r.Max-r.Min>=width+2000);
            var south=runs.First(r=>r.Min>map.MainY && r.Max-r.Min>=width);
            int upper=north.Min+1750;
            return (upper,south.Min+1421,upper+width+237);
        }

        private static int WorkFace(RidgeMap survey,int span,Func<int,bool> accepts)
        {
            var field=survey.ForDeployment();
            foreach(var run in field.BridgeRanges(span))
            for(int y=run.Min;y<=run.Max;y+=RidgeMap.ReliefPitch/8)
                if(field.CanBridge(span,y) && accepts(y)) return y;
            throw new InvalidOperationException($"No supported landing on {field.Code} permit {span}");
        }

        public static void FreeBankChecks()
        {
            for (int bank=0;bank<2;bank++)
            {
                var survey=BridgeSurvey(bank!=0);
                BankGeometry(survey,bank);
                FieldAndExtras(survey,bank);
                CompetingLandings(survey,bank);
                FacilityLanding(bank);
                Console.WriteLine($"PASS free banks {bank}, full-width edge and supports, five crossings, " +
                    "independent positions, paid limits, physical crossing, collapse, repair and private contention");
            }
        }

        private static void BankGeometry(RidgeMap survey,int bank)
        {
            var free=survey.WithSites(Array.Empty<RidgeSite>());
            var (upper,extra,lo)=FieldSites(survey);
            int end=free.BridgeRanges(2)[0].Min;
            Require(free.FreePlacement && !survey.FreePlacement && free.Survey==survey &&
                !survey.CanBridge(2,upper) && !survey.CanBridge(3,upper) && !survey.CanBridge(4,extra),
                "Public survey inherited player construction");
            Require(free.DeckHeight(upper)==0 && free.RiverWet(OriginX,upper) &&
                !free.CanBridge(2,SouthY-156347) && !free.CanBridge(2,free.ShelfTop+5750) && free.DeckHeight(lo)==0 &&
                !free.CanBridge(2,SouthY-82000) && !free.CanBridge(4,end-1) && free.CanBridge(4,end) &&
                free.CanBridge(2,free.Bottom-5750) && !free.CanBridge(2,free.Bottom-5749) &&
                !free.CanBridge(3,survey.MainY-11499) && free.CanBridge(3,survey.MainY-11500) &&
                !free.CanBridge(4,survey.SpanY(RidgeMap.Upstream)) &&
                free.BridgeCoordinate(RidgeMap.Upstream,survey.SpanY(RidgeMap.Upstream)) &&
                !free.BridgeCoordinate(RidgeMap.Upstream,survey.SpanY(RidgeMap.Upstream)+1),
                "Missing dry bank, unsupported slope or clipped fixed abutment");
            for (int slot=2;slot<5;slot++)
            {
                Require(free.CanBridge(slot,upper) && free.CanBridge(slot,lo) &&
                    free.TryBridgeSite(slot,upper,out int aim) && aim==upper &&
                    free.TryBridgeSite(slot,int.MinValue,out int first) && first==end,
                    "Permit still selects one strip");
                foreach (var run in free.BridgeRanges(slot))
                    Require(free.CanBridge(slot,run.Min) && free.CanBridge(slot,run.Max) &&
                        !free.CanBridge(slot,run.Min-1) && !free.CanBridge(slot,run.Max+1) &&
                        free.DeckHeight(run.Min)==free.DeckHeight(run.Max),"Non-maximal or sloping interval");
            }

            int x=OriginX+(bank==0?-11500:11500);
            var tower=new RidgeSite(130,bank,Hull.Tower,x,upper,1150,1150);
            var support=new RidgeSite(-1,bank,Hull.Depot,x,extra,1150,1150);
            Require(free.Fits(tower),"Unoccupied landing must permit an ordinary shore tower");
            var busy=survey.WithSites(new[]{tower},new[]{support});
            // Steel touches a flush 1.15 m test half-lot at exactly 6.9 m.
            foreach (var y in new[]{upper,extra})
                Require(!busy.CanBridge(4,y+6899) && busy.CanBridge(4,y+6900) &&
                    busy.TryBridgeSite(4,y+6899,out int near) && near==y+6900 &&
                    !busy.WithPassages(0).CanBridge(4,y) && free.CanBridge(4,y),
                    "Known occupation must trim both deck edges on only the supplied map");
            var placed=busy.WithGround(19,4,lo,0);
            Require(!placed.CanBridge(2,upper) && !placed.CanBridge(3,extra) &&
                placed.Structures.Length==1 && placed.Supports.Length==1,
                "Passage overlay dropped a building or support");
            int[] ys=Enumerable.Range(0,survey.SpanCount).Select(survey.SpanY).ToArray();
            ys[2]=upper;
            ys[3]=upper+11499;
            bool refused=false;
            try { free.WithWorks(15,ys,15,0); }
            catch (ArgumentException) { refused=true; }
            Require(refused,"One report created two overlapping decks");
            ys[3]++;
            var pair=free.WithWorks(15,ys,15,0);
            Require(!pair.Fits(tower) && !pair.WithPassages(3).Fits(tower) &&
                pair.Clear(OriginX-11000,upper,OriginX+11000,upper) &&
                !pair.Clear(OriginX-11000,upper+5750,OriginX+11000,upper+5750) &&
                pair.Clear(OriginX-11000,ys[3],OriginX+11000,ys[3]), "Joined separate lanes or lost a footing");
            // A report of steel on the opposite lip is authoritative about
            // that bridge only. It must not erase a dark remembered tower.
            refused=false;
            try { busy.WithWorks(15,ys,15,0); }
            catch (ArgumentException) { refused=true; }
            var partial=busy.WithReportedWorks(15,ys,15,0);
            Require(refused && partial.Open(2) && partial.SpanY(2)==upper &&
                partial.Structures.Single().Id==130 && partial.Supports.Single().Id==-1 &&
                partial.Blocked(x,upper) && busy.BuiltMask==3,
                "Physical overlap accepted or an unobserved tower disappeared on sight of a bridge");
        }

        private static Duel NewFreeRiver(RidgeMap survey,bool single=false)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                single?SingleLimit():RiverSettings(),false,survey,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Free crossing readiness");
            return d;
        }

        private static void FieldAndExtras(RidgeMap survey,int bank)
        {
            int sign=bank==0?-1:1, cost=bank==0?120:150, ticks=bank==0?90:60;
            var (upper,extra,lo)=FieldSites(survey);
            int Place(Duel d,int slot,int y) => d.SpanFixture(bank,Hull.Worker,slot,sign*(Bank+survey.Scale.Service(Hull.Worker)),y-survey.SpanY(slot));
            foreach (bool single in new[]{true,false})
            {
                var d=NewFreeRiver(survey,single);
                int a=Place(d,2,upper), b=Place(d,3,extra), c=Place(d,4,lo);
                var opening=ShelterPacket(d,bank);
                var selected=new HashSet<int>{a,b,c};
                var offer=RidgeBridgePermit.Preview(opening,2);
                Require(offer.SelectAt(opening.Units,selected,extra,out _)?.Id==b &&
                    offer.SelectAt(opening.Units,selected,lo,out _)?.Id==c &&
                    offer.SelectAt(opening.Units,selected,survey.MainY,out _)==null,
                    "Worker was bound to a permit instead of the requested point");
                CheckPermit(d,1-bank,new Directive(Maneuver.SiteBridge,a,2,upper),false);
                CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,a,2,upper),true);
                // A crew in transit is not occupied steel. Start construction
                // before the overlapping reservation is put to the authority.
                d.Step();
                CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,b,3,upper+11499),false);
                CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,b,3,extra),true);
                CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,c,4,lo),!single);
                int debit=cost*(single?2:3);
                Advance(d,ticks-1);
                var held=ShelterPacket(d,bank);
                Require(held.Stock==1000-debit && held.Layout.OpenMask==7 && held.Passages[2].Left==0 &&
                    held.Passages[3].Left==1 && held.Passages[4].Left==(single?0:1),"Quote, cap or premature deck");
                d.Step();
                var v=ShelterPacket(d,bank);
                Require(v.Layout.OpenMask==(single?15:31) && v.Layout.BuiltMask==v.Layout.OpenMask &&
                    v.Layout.SpanY(2)==upper && v.Layout.SpanY(3)==extra && v.Stock==1000-debit &&
                    v.Layout.Blueprint()==survey.Blueprint() && !v.Layout.Clear(OriginX-11000,survey.MainY-RidgeMap.BridgeHalfWidth,
                        OriginX+11000,survey.MainY-RidgeMap.BridgeHalfWidth),"A fixed hole, extra charge or saved footing remained");
                if (single) continue;
                Require(v.Layout.SpanY(4)==lo,"Lower placement shifted");
                for(int span=0;span<5;span++)
                {
                    var west=v.Layout.BridgeAnchor(span,0);
                    var east=v.Layout.BridgeAnchor(span,1);
                    Require(v.Layout.Clear(west.X,west.Y,east.X,east.Y),"Incorrect crossing order "+span);
                }
                int exit=OriginX-sign*11000;
                March(d,bank,b,(exit,extra));
                int budget=Duel.Rate*(22000/Math.Max(1,Actor(d,bank,b).Speed)+9);
                while (budget-->0 && !At(Actor(d,bank,b),(exit,extra))) d.Step();
                Require(At(Actor(d,bank,b),(exit,extra)),"Real worker failed to cross the outer deck");
                int gun=d.SpanFixture(bank,Hull.Heavy,2,sign*11000,upper-survey.SpanY(2));
                CheckPermit(d,bank,new Directive(Maneuver.Breach,gun,2),true);
                Until(d,360,()=>!d.View(bank).Layout.Open(2),"Paid field crossing was not breached");
                var gap=ShelterPacket(d,bank).Layout;
                Require(!gap.Open(2) && gap.SpanY(2)==upper && gap.Open(3) &&
                    !gap.CanBridge(2,upper+1) && !gap.CanBridge(4,upper) &&
                    !gap.Clear(OriginX-11000,upper,OriginX+11000,upper),"Collapse moved or erased a footing");
                CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,a,2,upper+1),false);
                d.StageReach(gun,(OriginX+sign*18000,lo));
                CheckPermit(d,bank,new Directive(Maneuver.Engineer,a,2),true);
                Advance(d,ticks);
                var fixedDeck=ShelterPacket(d,bank);
                Require(fixedDeck.Layout.OpenMask==31 && fixedDeck.Layout.SpanY(2)==upper &&
                    fixedDeck.Stock==1000-4*cost,"Paid repair moved or charged wrong rate");
            }
        }

        private static void CompetingLandings(RidgeMap survey,int bank)
        {
            int rival=1-bank, sign=bank==0?-1:1;
            int upper=FieldSites(survey).Field;
            var live=NewFreeRiver(survey);
            var quiet=NewFreeRiver(survey);
            (int First,int Second) Stage(Duel game) =>
                (game.SpanFixture(bank,Hull.Worker,2,sign*(Bank+survey.Scale.Service(Hull.Worker)),upper-survey.SpanY(2)),
                 game.SpanFixture(rival,Hull.Worker,3,-sign*(Bank+survey.Scale.Service(Hull.Worker)),upper-survey.SpanY(3)));
            var team=Stage(live);
            Require(team==Stage(quiet),"Different paired starts");
            var first=new Directive(Maneuver.SiteBridge,team.First,2,upper);
            var second=new Directive(Maneuver.SiteBridge,team.Second,3,upper);
            CheckPermit(live,bank,first,true);
            bool Same()=>SeatPacket(live.View(rival)).SequenceEqual(SeatPacket(quiet.View(rival)));
            Require(Same(),"Hidden proposal leaked to opposite shore");
            foreach (var d in new[]{live,quiet}) CheckPermit(d,rival,second,true);
            Require(Same(),"Remote overlap exposed the private booking");
            foreach (var d in new[]{live,quiet}) Order(d,rival,Maneuver.Stop,team.Second);
            Require(Same() && live.View(rival).Stock==1000,"Cancellation probed the opposing order");
            CheckPermit(live,rival,second,true);
            Advance(live,2);
            var held=ShelterPacket(live,rival);
            Require(held.Stock==1000 && Actor(live,rival,team.Second).Standby==Standby.NoLane &&
                held.Units.All(x=>x.Id!=team.First) && held.Passages[2].Builder==0 &&
                held.Passages[2].Total==0 && held.Passages[2].Y==survey.SpanY(2) &&
                RidgeBridgePermit.Preview(held,3).UnavailableAtBank(Actor(live,rival,team.Second)),
                "Contested footing leaked an occupant or failed to give a persistent generic refund");
            Order(live,bank,Maneuver.Stop,team.First);
            CheckPermit(live,rival,second,true);
            Advance(live,bank==0?60:90);
            var retry=ShelterPacket(live,rival);
            Require(retry.Stock==1000-(bank==0?150:120) && retry.Layout.Open(3) &&
                !retry.Layout.Open(2) && retry.Layout.SpanY(3)==upper,"Released shore could not be reused");
        }

        // A builder and an engineer can reach opposite banks in the same
        // tick. Only the first physical handoff spends the materials.
        private static void FacilityLanding(int bank)
        {
            // A genuine dry footing must support the two rival towers,
            // their crews and the bridge. Test both races on the same site.
            var survey=BridgeSurvey(true);
            var field=survey.ForDeployment();
            int sign=bank==0?-1:1,rival=1-bank;
            int tower=Bank+survey.Scale.Site(Hull.Tower).HalfX-2000;
            int stand=survey.Scale.Site(Hull.Tower).HalfY+survey.Scale.Service(Hull.Worker);
            bool Face(int side,int y)
            {
                int x=OriginX+side*tower;
                var lot=new RidgeSite(-1,side<0?0:1,Hull.Tower,x,y,0,survey.Scale);
                return field.Fits(lot) && RidgeConvoy.Fits(field,Hull.Worker,x,y-stand) &&
                    RidgeSiting.WorkFaces(field,lot).Contains((x,y-stand));
            }
            int landing=WorkFace(survey,2,y=>Face(-1,y) && Face(1,y) &&
                RidgeConvoy.Fits(field,Hull.Worker,OriginX+sign*(Bank+survey.Scale.Service(Hull.Worker)),y));
            int dy=landing-survey.SpanY(2);
            var live=NewFreeRiver(survey);
            var quiet=NewFreeRiver(survey);
            (int Crew,int Local,int Away) Stage(Duel d) =>
                (d.SpanFixture(bank,Hull.Worker,2,sign*(Bank+survey.Scale.Service(Hull.Worker)),dy),
                 d.SpanFixture(bank,Hull.Worker,2,sign*tower,dy-stand),
                 d.SpanFixture(rival,Hull.Worker,2,-sign*tower,dy-stand));
            var team=Stage(live);
            Require(team==Stage(quiet),"Different mixed starts");
            int near=OriginX+sign*tower, far=OriginX-sign*tower;
            var local=new Directive(Maneuver.PlaceTower,team.Local,near,landing);
            var away=new Directive(Maneuver.PlaceTower,team.Away,far,landing);
            var bridge=new Directive(Maneuver.SiteBridge,team.Crew,2,landing);
            // A paid but travelling crew has no physical claim yet.
            // Releasing either order must refund before handoff.
            Require(live.Apply(bank,local),"Owned tower reservation");
            CheckPermit(live,bank,bridge,true);
            Order(live,bank,Maneuver.Stop,team.Crew);
            Order(live,bank,Maneuver.Stop,team.Local);
            Require(live.View(bank).Stock==1000,"Unstarted orders lost escrow");
            CheckPermit(live,bank,bridge,true);
            live.Step(); quiet.Step();
            Require(RidgeSiting.Probe(ShelterPacket(live,bank),team.Local,Hull.Tower,near,landing).Length>0 &&
                !live.Apply(bank,local),"Own bridge crew and foundation both reserved");
            // A hidden rival proposal is never a map obstacle.
            foreach (var d in new[]{live,quiet})
                Require(RidgeSiting.Probe(ShelterPacket(d,rival),team.Away,Hull.Tower,far,landing).Length==0 &&
                    d.Apply(rival,away),"Opposite bank exposed remote bridge order");
            Require(SeatPacket(live.View(rival)).SequenceEqual(SeatPacket(quiet.View(rival))),
                "Unequal hidden mixed booking receipts");
            Advance(live,2);
            int spent=1000-(bank==0?120:150);
            var bounced=ShelterPacket(live,rival);
            // Construction holds its unspent quote while a work face
            // is blocked. Stop releases it exactly once.
            var builder=Actor(live,rival,team.Away);
            Require(live.View(bank).Stock==spent && builder.PaidAlloy==live.Config.Price(Hull.Tower) &&
                bounced.Stock+builder.PaidAlloy==1000 && builder.RouteHeld && builder.State==Work.Build &&
                builder.Standby==Standby.NoLane && bounced.Passages[2].Builder==0 &&
                bounced.Layout.Structures.All(s=>s.X!=far || s.Y!=landing),
                $"Late tower race {survey.Code} y={landing}, bank={bank}, stock={live.View(bank).Stock}/{bounced.Stock} " +
                $"crew={Actor(live,rival,team.Away).Standby} builder={bounced.Passages[2].Builder}");
            Order(live,rival,Maneuver.Stop,team.Away);
            Require(live.View(rival).Stock==1000 && Actor(live,rival,team.Away).PaidAlloy==0,
                "Cancelling a blocked tower failed to refund exactly once");
            Order(live,bank,Maneuver.Stop,team.Crew);
            Require(live.Apply(rival,away),"Stopped crew did not release landing");
            Advance(live,2);
            var foundation=ShelterPacket(live,rival);
            Require(foundation.Stock==1000-live.Config.Price(Hull.Tower) &&
                foundation.Layout.Structures.Any(s=>s.X==far && s.Y==landing),
                "Reissued foundation missing or incorrectly charged");
            // Reverse the race. The tower is beyond the builder's sight.
            CheckPermit(live,bank,bridge,true);
            Advance(live,2);
            var noLane=ShelterPacket(live,bank);
            var engineer=Actor(live,bank,team.Crew);
            Require(noLane.Stock+engineer.PaidAlloy==spent && engineer.PaidAlloy==1000-spent &&
                engineer.Standby==Standby.Unsafe && engineer.State==Work.Engineer &&
                noLane.Layout.CanBridge(2,landing) && noLane.Layout.Structures.All(s=>s.X!=far || s.Y!=landing),
                $"Hidden foundation {survey.Code} stock={noLane.Stock} crew={engineer.Standby} escrow={engineer.PaidAlloy}");
            Order(live,bank,Maneuver.Stop,team.Crew);
            Require(live.View(bank).Stock==spent,"Hidden foundation consumed the bridge escrow");
            var building=foundation.Layout.Structures.Single(s=>s.X==far && s.Y==landing);
            var lookout=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(building,Hull.Scout,i))
                .First(p=>live.OpenProjectStand(Hull.Scout,p.X,p.Y) && foundation.Layout.FireLine(p.X,p.Y,far,landing));
            live.SpanFixture(bank,Hull.Scout,2,lookout.X-OriginX,lookout.Y-survey.SpanY(2));
            live.Step();
            var spotted=ShelterPacket(live,bank);
            Require(spotted.Layout.Structures.Any(s=>s.Id==building.Id) && !spotted.Layout.CanBridge(2,landing),
                "Scouted foundation did not obstruct the landing");
            CheckPermit(live,bank,bridge,false);
        }
    }
}
