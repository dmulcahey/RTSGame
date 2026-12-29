#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Funded positions and actors are staged. Commands, refits, surveys,
        // travel, contact, payment, damage and disclosure run on actual ticks.
        public static void SpecialistBridges()
        {
            for (int seat=0;seat<2;seat++)
            foreach (bool cable in new[]{false,true})
                SpecialistBridge(seat,cable);
            Console.WriteLine("PASS specialist bridges, both banks, refit and survey, disputed handoff, " +
                "private dispatch, cable traffic, breach and repair");
        }

        private static void SpecialistBridge(int seat,bool cable)
        {
            const int slot=2;
            var survey=BridgeSurvey(seat!=0);
            var (upper,extra,_)=FieldSites(survey);
            int y=upper;
            var cfg=RiverSettings();
            int rival=1-seat, sign=seat==0 ? -1 : 1;
            var side=cable ? Side.FarShore : Side.Custodians;
            var other=cable ? Side.Custodians : Side.FarShore;
            var d=Scenario.Open(Arena.Ridge,seat==0 ? side : other,seat==0 ? other : side,
                cfg,false,survey,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Specialist river readiness");
            int Add(int owner,Hull kind,int along,int dy=0,bool load=false) =>
                d.SpanFixture(owner,kind,slot,sign*along,y+dy-survey.SpanY(slot),load);
            var kind=cable ? Hull.Shuttle : Hull.Cradle;
            int start=cable ? 20500 : 25750;
            int rig=Add(seat,kind,start),marker=0;
            var order=new Directive(Maneuver.SiteBridge,rig,slot,y);
            CheckPermit(d,seat,order,false);
            if (cable)
            {
                marker=Add(seat,Hull.Thimble,13000,9000);
                Order(d,seat,Maneuver.Operate,marker,(int)FieldOp.Survey);
                Until(d,10*Duel.Rate,()=>Actor(d,seat,marker).Detail.Deployed,"No bank survey");
                CheckPermit(d,seat,order,false);
                Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                Advance(d,cfg.WorksSeat);
                var v=ShelterPacket(d,seat);
                // A deployed Thimble certifies the matching pair from one
                // physical shoe. The other bank does not gain optical sight.
                var shoe=survey.BridgeAnchor(slot,seat);
                Require(v.HomeWorks.Online && RidgeActions.Surveyed(v,shoe.X,y) &&
                    RidgeBridgePermit.SurveyPair(v.Layout,slot,seat,y,y,v,
                        (view,x,z)=>RidgeActions.Surveyed(view,x,z)),"Missing paired bank survey");
                var offer=RidgeBridgePermit.Preview(v,slot);
                Require(offer.SuggestedLanding(v.Units.Single(c=>c.Id==rig),out int at) && at==y,
                    "Preview ignored the certified approach");
                CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,rig,slot,extra),false);
            }
            else
            {
                int hall=Add(seat,Hull.Hall,start+20250);
                Order(d,seat,Maneuver.Operate,rig,(int)FieldOp.BridgeKit,hall);
                CheckPermit(d,seat,order,false);
                Advance(d,cfg.RepairTicks);
                Require(Actor(d,seat,rig).Detail.Fitted,"Hall did not supply floats");
            }
            int cost=cfg.BridgePrice(side,true), ticks=cfg.BridgeTicks(side,true);
            var opening=ShelterPacket(d,seat);
            Require(RidgeBridgePermit.Preview(opening,slot).SelectAt(opening.Units,new HashSet<int>{rig},
                y,out _)?.Id==rig,"Specialist missing from crossing selection");
            CheckPermit(d,rival,order,false);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,rig,slot,survey.MainY),false);
            var dark=SeatPacket(d.View(rival));
            CheckPermit(d,seat,order,true);
            CheckPermit(d,seat,order,true);
            var enRoute=ShelterPacket(d,seat);
            Require(enRoute.Passages[slot].Builder==rig && enRoute.Passages[slot].Left==ticks &&
                enRoute.Stock==opening.Stock-cost && dark.SequenceEqual(SeatPacket(d.View(rival))),
                "Private dispatch, duplicate fee or missing builder");
            Order(d,seat,Maneuver.Stop,rig);
            Require(d.View(seat).Stock==opening.Stock,"Unstarted materials lost");
            CheckPermit(d,seat,order,true);
            Until(d,20*Duel.Rate,()=>d.View(seat).Passages[slot].Left==ticks-1,"No specialist handoff");
            var work=ShelterPacket(d,seat);
            Require(work.Passages[slot].ReportedClearance(work)==(cable?1500:3600) &&
                !work.Layout.Open(slot) && !work.Layout.Cable(slot) && Actor(d,seat,rig).PaidAlloy==0,
                "Proposed deck became passable or escrow did not settle");
            Advance(d,ticks-2);
            int block=Add(rival,Hull.Worker,-11000);
            Advance(d,4);
            var held=ShelterPacket(d,seat);
            Require(held.Passages[slot].Left==1 && !held.Layout.Open(slot) &&
                Actor(d,seat,rig).Standby==Standby.Unsafe && held.Stock==opening.Stock-cost,
                "Disputed final step opened, lost paid sections or charged again");
            if (cable)
            {
                d.StageReach(marker,(OriginX+sign*13000,extra));
                Order(d,seat,Maneuver.Operate,marker,(int)FieldOp.Survey);
                Advance(d,2*cfg.RepairTicks);
                Require(!RidgeActions.Surveyed(d.View(seat),OriginX+sign*11000,y),"Stale survey kept working");
            }
            int park=WorkFace(survey,slot,at=>Math.Abs(at-y)>2*RidgeMap.BridgeHalfWidth &&
                d.OpenForStage(block,OriginX-sign*13500,at));
            d.StageReach(block,(OriginX-sign*13500,park));
            if (cable)
            {
                Advance(d,3);
                Require(d.View(seat).Passages[slot].Left==1,"Reels advanced after loss of survey");
                d.StageReach(marker,(OriginX+sign*13000,y+9000));
                Order(d,seat,Maneuver.Operate,marker,(int)FieldOp.Survey);
                Until(d,2*cfg.RepairTicks,()=>RidgeActions.Surveyed(d.View(seat),OriginX+sign*11000,y),
                    "Survey failed to recertify the anchors");
            }
            d.Step();
            var open=ShelterPacket(d,seat);
            Require(open.Layout.Open(slot) && open.Passages[slot].Cable==cable &&
                open.Layout.LaneClearance(slot)==(cable?1500:3600) && open.Layout.SpanY(slot)==y &&
                open.Stock==opening.Stock-cost && Actor(d,seat,rig).State==Work.Idle,
                "Physical and reported decks diverged on resumption");
            var only=open.Layout.WithPassages(1<<slot);
            int approach=Bank+only.Scale.Service(Hull.Thimble);
            int a=OriginX+sign*approach,b=OriginX-sign*approach;
            Require(RidgeConvoy.Plan(only,Hull.Thimble,a,y,b,y)!=null &&
                (RidgeConvoy.Plan(only,Hull.Bailiff,a,y,b,y)==null)==cable &&
                RidgeConvoy.Plan(only,Hull.Mover,OriginX+sign*24000,y,OriginX-sign*24000,y)==null,
                $"Rated deck {survey.Code} cable={cable} y={y} Thimble={RidgeConvoy.Clear(only,Hull.Thimble,a,y,b,y)} Bailiff={RidgeConvoy.Clear(only,Hull.Bailiff,a,y,b,y)}");
            if (cable)
            {
                March(d,seat,rig,(OriginX+sign*start,y));
                Until(d,10*Duel.Rate,()=>At(Actor(d,seat,rig),(OriginX+sign*start,y)),"Reel rig failed to withdraw");
                int runner=Add(seat,Hull.Thimble,15500,load:true);
                March(d,seat,runner,(b,y));
                Until(d,35*Duel.Rate,()=>At(Actor(d,seat,runner),(b,y)),"Thimble failed to cross cable");
                Require(Actor(d,seat,runner).Cargo==7,"Crossing shed the physical load");
                CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,runner,3,extra),false);
            }
            int gun=Add(seat,Hull.Heavy,-11000);
            CheckPermit(d,seat,new Directive(Maneuver.Breach,gun,slot),true);
            Advance(d,55);
            var breach=ShelterPacket(d,seat);
            Require(!breach.Layout.Open(slot) && breach.Layout.Cable(slot)==cable && breach.Layout.SpanY(slot)==y,
                "Breach lost footing or cable rating");
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,rig,slot,y+1),false);
            // The demolition gun still occupies the surviving shoe.
            // Move it clear before testing restoration.
            int retreat=WorkFace(survey,slot,at=>Math.Abs(at-y)>2*RidgeMap.BridgeHalfWidth &&
                d.OpenForStage(gun,OriginX-sign*17000,at));
            d.StageReach(gun,(OriginX-sign*17000,retreat));
            CheckPermit(d,seat,new Directive(Maneuver.Engineer,rig,slot),true);
            Until(d,ticks+20*Duel.Rate,()=>d.View(seat).Layout.Open(slot),"Specialist failed to restore crossing");
            var fixedDeck=ShelterPacket(d,seat);
            Require(fixedDeck.Stock==opening.Stock-2*cost && fixedDeck.Layout.Cable(slot)==cable &&
                fixedDeck.Layout.SpanY(slot)==y,"Repair changed alignment, rating or price");
        }
    }
}
