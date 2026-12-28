#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // The numbers below are independent probes of the deck, not centres
        // returned by the placement helper. They deliberately permute the
        // order of the permits along the channel in survey 68231.
        private const int HighField = -51000, HighExtra = 26921;

        // The two original bridges are at least 25 m apart. North of the
        // bypass, reserve one full width plus the opposite anchor offset.
        internal static int SkewWest(RidgeMap survey)=>survey.BypassY-2*RidgeMap.BridgeHalfWidth-10501-347;

        public static void FreeBankChecks()
        {
            for (int bank=0;bank<2;bank++)
            {
                var survey=RidgeMap.Generate(68231,bank!=0);
                BankGeometry(survey,bank);
                FieldAndExtras(survey,bank);
                CompetingLandings(survey,bank);
                FacilityLanding(survey,bank);
                Console.WriteLine($"PASS free banks {bank}, full-width edge and supports, five crossings, " +
                    "independent positions, paid limits, physical crossing, collapse, repair and private contention");
            }
        }

        private static void BankGeometry(RidgeMap survey,int bank)
        {
            var free=survey.WithSites(Array.Empty<RidgeSite>());
            int lo=survey.MainY-41037, end=free.BridgeRanges(2)[0].Min;
            Require(free.FreePlacement && !survey.FreePlacement && free.Survey==survey &&
                !survey.CanBridge(2,HighField) && !survey.CanBridge(3,HighField) && !survey.CanBridge(4,HighExtra),
                "Public survey inherited player construction");
            Require(free.DeckHeight(HighField)==0 && free.RiverWet(OriginX,HighField) &&
                !free.CanBridge(2,SouthY-156347) && !free.CanBridge(2,free.ShelfTop+5750) && free.DeckHeight(lo)==0 &&
                !free.CanBridge(2,SouthY-82000) && !free.CanBridge(4,end-1) && free.CanBridge(4,end) &&
                free.CanBridge(2,free.Bottom-5750) && !free.CanBridge(2,free.Bottom-5749) &&
                !free.CanBridge(3,survey.MainY-11499) && free.CanBridge(3,survey.MainY-11500) &&
                !free.CanBridge(4,survey.BypassY-11499) && free.CanBridge(4,survey.BypassY-11500),
                "Missing dry bank, unsupported slope or clipped fixed abutment");
            for (int slot=2;slot<5;slot++)
            {
                Require(free.CanBridge(slot,HighField) && free.CanBridge(slot,lo) &&
                    free.TryBridgeSite(slot,HighField,out int aim) && aim==HighField &&
                    free.TryBridgeSite(slot,int.MinValue,out int first) && first==end,
                    "Permit still selects one strip");
                foreach (var run in free.BridgeRanges(slot))
                    Require(free.CanBridge(slot,run.Min) && free.CanBridge(slot,run.Max) &&
                        !free.CanBridge(slot,run.Min-1) && !free.CanBridge(slot,run.Max+1) &&
                        free.DeckHeight(run.Min)==free.DeckHeight(run.Max),"Non-maximal or sloping interval");
            }

            int x=OriginX+(bank==0?-11500:11500);
            var tower=new RidgeSite(130,bank,Hull.Tower,x,HighField,1150,1150);
            var support=new RidgeSite(-1,bank,Hull.Depot,x,HighExtra,1150,1150);
            Require(free.Fits(tower),"Unoccupied landing must permit an ordinary shore tower");
            var busy=survey.WithSites(new[]{tower},new[]{support});
            // Steel touches a flush 1.15 m test half-lot at exactly 6.9 m.
            foreach (var y in new[]{HighField,HighExtra})
                Require(!busy.CanBridge(4,y+6899) && busy.CanBridge(4,y+6900) &&
                    busy.TryBridgeSite(4,y+6899,out int near) && near==y+6900 &&
                    !busy.WithPassages(0).CanBridge(4,y) && free.CanBridge(4,y),
                    "Known occupation must trim both deck edges on only the supplied map");
            var placed=busy.WithGround(19,4,lo,0);
            Require(!placed.CanBridge(2,HighField) && !placed.CanBridge(3,HighExtra) &&
                placed.Structures.Length==1 && placed.Supports.Length==1,
                "Passage overlay dropped a building or support");
            int[] ys=Enumerable.Range(0,survey.SpanCount).Select(survey.SpanY).ToArray();
            ys[2]=HighField;
            ys[3]=HighField+11499;
            bool refused=false;
            try { free.WithWorks(15,ys,15,0); }
            catch (ArgumentException) { refused=true; }
            Require(refused,"One report created two overlapping decks");
            ys[3]++;
            var pair=free.WithWorks(15,ys,15,0);
            Require(!pair.Fits(tower) && !pair.WithPassages(3).Fits(tower) &&
                pair.Clear(OriginX-11000,HighField,OriginX+11000,HighField) &&
                !pair.Clear(OriginX-11000,HighField+5750,OriginX+11000,HighField+5750) &&
                pair.Clear(OriginX-11000,ys[3],OriginX+11000,ys[3]), "Joined separate lanes or lost a footing");
            // A report of steel on the opposite lip is authoritative about
            // that bridge only. It must not erase a dark remembered tower.
            refused=false;
            try { busy.WithWorks(15,ys,15,0); }
            catch (ArgumentException) { refused=true; }
            var partial=busy.WithReportedWorks(15,ys,15,0);
            Require(refused && partial.Open(2) && partial.SpanY(2)==HighField &&
                partial.Structures.Single().Id==130 && partial.Supports.Single().Id==-1 &&
                partial.Blocked(x,HighField) && busy.BuiltMask==3,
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
            int lo=survey.MainY-41037;
            int Place(Duel d,int slot,int y) => d.SpanFixture(bank,Hull.Worker,slot,sign*(Bank+survey.Scale.Service(Hull.Worker)),y-survey.SpanY(slot));
            foreach (bool single in new[]{true,false})
            {
                var d=NewFreeRiver(survey,single);
                int a=Place(d,2,HighField), b=Place(d,3,HighExtra), c=Place(d,4,lo);
                var opening=ShelterPacket(d,bank);
                var selected=new HashSet<int>{a,b,c};
                var offer=RidgeBridgePermit.Preview(opening,2);
                Require(offer.SelectAt(opening.Units,selected,HighExtra,out _)?.Id==b &&
                    offer.SelectAt(opening.Units,selected,lo,out _)?.Id==c &&
                    offer.SelectAt(opening.Units,selected,survey.MainY,out _)==null,
                    "Worker was bound to a permit instead of the requested point");
                CheckPermit(d,1-bank,new Directive(Maneuver.SiteBridge,a,2,HighField),false);
                CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,a,2,HighField),true);
                // A crew in transit is not occupied steel. Start construction
                // before the overlapping reservation is put to the authority.
                d.Step();
                CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,b,3,HighField+11499),false);
                CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,b,3,HighExtra),true);
                CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,c,4,lo),!single);
                int debit=cost*(single?2:3);
                Advance(d,ticks-1);
                var held=ShelterPacket(d,bank);
                Require(held.Stock==1000-debit && held.Layout.OpenMask==7 && held.Passages[2].Left==0 &&
                    held.Passages[3].Left==1 && held.Passages[4].Left==(single?0:1),"Quote, cap or premature deck");
                d.Step();
                var v=ShelterPacket(d,bank);
                Require(v.Layout.OpenMask==(single?15:31) && v.Layout.BuiltMask==v.Layout.OpenMask &&
                    v.Layout.SpanY(2)==HighField && v.Layout.SpanY(3)==HighExtra && v.Stock==1000-debit &&
                    v.Layout.Blueprint()==survey.Blueprint() && !v.Layout.Clear(OriginX-11000,survey.MiddleY,
                        OriginX+11000,survey.MiddleY),"A fixed hole, extra charge or saved footing remained");
                if (single) continue;
                Require(v.Layout.SpanY(4)==lo,"Lower placement shifted");
                foreach (int y in new[]{HighField,HighExtra,lo,survey.MainY,survey.BypassY})
                    Require(v.Layout.Clear(OriginX-11000,y,OriginX+11000,y),"Incorrect river ordering at "+y);
                int exit=OriginX-sign*11000;
                March(d,bank,b,(exit,HighExtra));
                int budget=Duel.Rate*(22000/Math.Max(1,Actor(d,bank,b).Speed)+9);
                while (budget-->0 && !At(Actor(d,bank,b),(exit,HighExtra))) d.Step();
                Require(At(Actor(d,bank,b),(exit,HighExtra)),"Real worker failed to cross the outer deck");
                int gun=d.SpanFixture(bank,Hull.Heavy,2,sign*11000,HighField-survey.SpanY(2));
                CheckPermit(d,bank,new Directive(Maneuver.Breach,gun,2),true);
                Until(d,360,()=>!d.View(bank).Layout.Open(2),"Paid field crossing was not breached");
                var gap=ShelterPacket(d,bank).Layout;
                Require(!gap.Open(2) && gap.SpanY(2)==HighField && gap.Open(3) &&
                    !gap.CanBridge(2,HighField+1) && !gap.CanBridge(4,HighField) &&
                    !gap.Clear(OriginX-11000,HighField,OriginX+11000,HighField),"Collapse moved or erased a footing");
                CheckPermit(d,bank,new Directive(Maneuver.SiteBridge,a,2,HighField+1),false);
                d.StageReach(gun,(OriginX+sign*18000,lo));
                CheckPermit(d,bank,new Directive(Maneuver.Engineer,a,2),true);
                Advance(d,ticks);
                var fixedDeck=ShelterPacket(d,bank);
                Require(fixedDeck.Layout.OpenMask==31 && fixedDeck.Layout.SpanY(2)==HighField &&
                    fixedDeck.Stock==1000-4*cost,"Paid repair moved or charged wrong rate");
            }
        }

        private static void CompetingLandings(RidgeMap survey,int bank)
        {
            int rival=1-bank, sign=bank==0?-1:1;
            var live=NewFreeRiver(survey);
            var quiet=NewFreeRiver(survey);
            (int First,int Second) Stage(Duel game) =>
                (game.SpanFixture(bank,Hull.Worker,2,sign*(Bank+survey.Scale.Service(Hull.Worker)),HighField-survey.SpanY(2)),
                 game.SpanFixture(rival,Hull.Worker,3,-sign*(Bank+survey.Scale.Service(Hull.Worker)),HighField-survey.SpanY(3)));
            var team=Stage(live);
            Require(team==Stage(quiet),"Different paired starts");
            var first=new Directive(Maneuver.SiteBridge,team.First,2,HighField);
            var second=new Directive(Maneuver.SiteBridge,team.Second,3,HighField);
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
                !retry.Layout.Open(2) && retry.Layout.SpanY(3)==HighField,"Released shore could not be reused");
        }

        // A builder and an engineer can reach opposite banks in the same
        // tick. Only the first physical handoff spends the materials.
        private static void FacilityLanding(RidgeMap survey,int bank)
        {
            // Both tower footprints must be dry and within the foundation
            // budget. These two surveys independently seat both sides.
            survey=RidgeMap.Generate(bank==0 ? 7634 : 3105,bank!=0);
            const int landing=-57250;
            int sign=bank==0?-1:1, rival=1-bank, dy=landing-survey.SpanY(2);
            int tower=Bank+survey.Scale.Site(Hull.Tower).HalfX-2000;
            int stand=survey.Scale.Site(Hull.Tower).HalfY+survey.Scale.Service(Hull.Worker);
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
            Require(live.View(bank).Stock==spent && bounced.Stock==1000 &&
                Actor(live,rival,team.Away).Standby==Standby.NoLane && bounced.Passages[2].Builder==0 &&
                bounced.Layout.Structures.All(s=>s.X!=far || s.Y!=landing),
                "Late tower charged twice, replaced paid steel or disclosed an unseen crew");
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
            Require(noLane.Stock==spent && Actor(live,bank,team.Crew).Standby==Standby.NoLane &&
                noLane.Layout.CanBridge(2,landing) && noLane.Layout.Structures.All(s=>s.X!=far || s.Y!=landing),
                "Hidden foundation leaked or the wrong reservation was refunded");
            live.SpanFixture(bank,Hull.Scout,2,-sign*20500,dy);
            live.Step();
            Require(!ShelterPacket(live,bank).Layout.CanBridge(2,landing),
                "Scouted foundation did not obstruct the landing");
            CheckPermit(live,bank,bridge,false);
        }
    }
}
