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
            var kind=cable ? Hull.Shuttle : Hull.Cradle;
            int sign=seat==0 ? -1 : 1;
            bool Suitable(RidgeMap map,int i)
            {
                var s=map.Spans[i];
                if(s.Y!=s.TY) return false;
                var crew=CrewStand(map,i,seat,kind);
                int step=map.Scale.Wall(kind);
                return RidgeConvoy.Clear(map,kind,crew.X+sign*step,crew.Y,crew.X,crew.Y);
            }
            var survey=PassageBoard(m=>FieldSlot(m,i=>Suitable(m,i))>=0,"specialist",true);
            int slot=FieldSlot(survey,i=>Suitable(survey,i));
            int y=survey.SpanNearY(slot),extra=survey.BridgeBand(slot).Max+1;
            int rating=cable ? RidgeMap.CableHalfWidth : survey.Spans[slot].HalfWidth;
            int shoeX=survey.BridgeAnchor(slot,seat).X,farX=survey.BridgeAnchor(slot,1-seat).X;
            var cfg=RiverSettings();
            int rival=1-seat;
            var side=cable ? Side.FarShore : Side.Custodians;
            var other=cable ? Side.Custodians : Side.FarShore;
            var d=Scenario.Open(Arena.Ridge,seat==0 ? side : other,seat==0 ? other : side,
                cfg,false,survey,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Specialist river readiness");
            int Add(int owner,Hull type,int x,int dy=0,bool load=false) =>
                d.StageCrossingActor(owner,type,x,y+dy,load);
            (int X,int Y) Park(int id)=>OpenStrip(survey,RidgeMap.ReliefPitch,Clearance,anchor:(farX,y),
                accept:(x,z)=>Math.Abs(z-y)>2*survey.FullHalfWidth(slot)+cfg.Sight(Hull.Thimble) &&
                    d.OpenForStage(id,x,z));
            int start=CrewStand(survey,slot,seat,kind).X+sign*survey.Scale.Wall(kind);
            int rig=Add(seat,kind,start),marker=0;
            int surveyX=shoeX+sign*survey.Scale.Service(Hull.Thimble);
            var order=RidgeBridgePermit.Place(survey,rig,slot,y,y);
            string predicate=$"SpecialistBridge/seat-{seat}/{(cable ? "cable" : "field")}";
            int began=d.Tick;
            var gameplay=Scenario.TimedGameplay(d,predicate);
            VerifyAnchorOrder(survey,rig,slot,y,y);
            CheckPermit(d,seat,order,false);
            if (cable)
            {
                marker=Add(seat,Hull.Thimble,surveyX,9000);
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
                Require(offer.SuggestedLanding(v.Units.Single(c=>c.Id==rig),out int at,out int far) && at==y && far==y,
                    "Preview ignored the certified approach");
                CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,rig,slot,extra),false);
            }
            else
            {
                var field=d.OccupiedFixtureGround;
                int hallX=start+sign*20250;
                var hallSite=new RidgeSite(0,seat,Hull.Hall,hallX,y,0,field.Scale);
                var refit=(X:start,Y:y);
                if(!d.OpenProjectStand(Hull.Hall,hallX,y) ||
                    !RidgeActions.CivicReach(field,new RidgeSite(Actor(d,seat,rig)),hallSite,RidgeActions.RampReach))
                {
                    int spacing=field.Scale.Gap(Hull.Hall,kind)+2;
                    bool found=false;
                    foreach(var lot in SurveyStands(field,(hallX,y)))
                    {
                        if(Math.Abs(lot.X-hallX)>60000 || Math.Abs(lot.Y-y)>60000) break;
                        if(!d.OpenProjectStand(Hull.Hall,lot.X,lot.Y)) continue;
                        var site=new RidgeSite(0,seat,Hull.Hall,lot.X,lot.Y,0,field.Scale);
                        if(RidgeConvoy.Blocks(site,kind,start,y)) continue;
                        const int bearings=16;
                        for(int bearing=0;bearing<bearings;bearing++)
                        {
                            var axis=RidgeHeading.At(bearing*RidgeHeading.Turn/bearings);
                            var stand=(X:lot.X+(int)Math.Round(spacing*axis.Cos),
                                Y:lot.Y+(int)Math.Round(spacing*axis.Sin));
                            if(Duel.TargetOverlap(Hull.Hall,lot.X,lot.Y,kind,stand.X,stand.Y,field.Scale) ||
                                !d.OpenForStage(rig,stand.X,stand.Y) || RidgeConvoy.Blocks(site,kind,stand.X,stand.Y))
                                continue;
                            var body=new RidgeSite(rig,seat,kind,stand.X,stand.Y,0,field.Scale);
                            if(!RidgeActions.CivicReach(field,body,site,RidgeActions.RampReach)) continue;
                            hallSite=site;
                            refit=stand;
                            found=true;
                            break;
                        }
                        if(found) break;
                    }
                    Require(found,"No lawful Hall and Cradle refit stand beside the original bridge approach");
                    d.StageReach(rig,refit);
                }
                int hall=TerrainStand(d,survey,seat,Hull.Hall,hallSite.X,hallSite.Y);
                Order(d,seat,Maneuver.Operate,rig,(int)FieldOp.BridgeKit,hall);
                CheckPermit(d,seat,order,false);
                Advance(d,cfg.RepairTicks);
                Require(Actor(d,seat,rig).Detail.Fitted,"Hall did not supply floats");
                if(refit!=(start,y)) d.StageReach(rig,(start,y));
            }
            int cost=cfg.BridgePrice(side,true), ticks=cfg.BridgeTicks(side,true);
            var opening=ShelterPacket(d,seat);
            Require(RidgeBridgePermit.Preview(opening,slot).SelectAt(opening.Units,new HashSet<int>{rig},
                y,out _)?.Id==rig,"Specialist missing from crossing selection");
            CheckPermit(d,rival,order,false);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,rig,slot,survey.BridgeBand(slot).Min-1),false);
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
            Require(work.Passages[slot].ReportedClearance(work,slot)==rating &&
                !work.Layout.Open(slot) && !work.Layout.Cable(slot) && Actor(d,seat,rig).PaidAlloy==0,
                "Proposed deck became passable or escrow did not settle");
            Advance(d,ticks-2);
            int block=Add(rival,Hull.Worker,farX);
            Advance(d,4);
            var held=ShelterPacket(d,seat);
            Require(held.Passages[slot].Left==1 && !held.Layout.Open(slot) &&
                Actor(d,seat,rig).Standby==Standby.Unsafe && held.Stock==opening.Stock-cost,
                "Disputed final step opened, lost paid sections or charged again");
            if (cable)
            {
                d.StageReach(marker,Park(marker));
                Order(d,seat,Maneuver.Operate,marker,(int)FieldOp.Survey);
                Advance(d,2*cfg.RepairTicks);
                Require(!RidgeActions.Surveyed(d.View(seat),shoeX,y),"Stale survey kept working");
            }
            d.StageReach(block,Park(block));
            if (cable)
            {
                Advance(d,3);
                Require(d.View(seat).Passages[slot].Left==1,"Reels advanced after loss of survey");
                d.StageReach(marker,(surveyX,y+9000));
                Order(d,seat,Maneuver.Operate,marker,(int)FieldOp.Survey);
                Until(d,2*cfg.RepairTicks,()=>RidgeActions.Surveyed(d.View(seat),shoeX,y),
                    "Survey failed to recertify the anchors");
            }
            d.Step();
            var open=ShelterPacket(d,seat);
            Require(open.Layout.Open(slot) && open.Passages[slot].Cable==cable &&
                open.Layout.LaneClearance(slot)==rating && open.Layout.SpanY(slot)==y &&
                open.Stock==opening.Stock-cost && Actor(d,seat,rig).State==Work.Idle,
                "Physical and reported decks diverged on resumption");
            var only=open.Layout.WithPassages(PassageSet.Only(slot));
            int a=shoeX+sign*only.Scale.Service(Hull.Thimble),b=farX-sign*only.Scale.Service(Hull.Thimble);
            // Test the actual running lane. A different bridge or a dry
            // overland detour may also exist outside this straight sweep.
            Require(RidgeConvoy.Clear(only,Hull.Thimble,a,y,b,y) &&
                RidgeConvoy.Clear(only,Hull.Bailiff,a,y,b,y)!=cable &&
                !RidgeConvoy.Clear(only,Hull.Mover,a,y,b,y),
                $"Rated deck {survey.Code} cable={cable} y={y} clearance={rating}");
            if (cable)
            {
                March(d,seat,rig,(start,y));
                Until(d,10*Duel.Rate,()=>At(Actor(d,seat,rig),(start,y)),"Reel rig failed to withdraw");
                int runner=Add(seat,Hull.Thimble,a,load:true);
                March(d,seat,runner,(b,y));
                Until(d,35*Duel.Rate,()=>At(Actor(d,seat,runner),(b,y)),"Thimble failed to cross cable");
                Require(Actor(d,seat,runner).Cargo==7,"Crossing shed the physical load");
                CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,runner,slot,extra),false);
                if(!d.OpenProjectStand(Hull.Heavy,farX,y))
                {
                    // The completed run can leave the loaded Thimble in
                    // the firing approach. Keep the same load and shoe.
                    Require(RidgeConvoy.Fits(d.OccupiedFixtureGround,Hull.Heavy,farX,y),
                        "The cable shoe cannot fit the demolition gun");
                    d.StageReach(runner,Park(runner));
                    Require(Actor(d,seat,runner).Cargo==7 && d.OpenProjectStand(Hull.Heavy,farX,y),
                        "Clearing the cable approach lost the load or left the gun's stand blocked");
                }
            }
            int gun=TerrainStand(d,survey,seat,Hull.Heavy,farX,y),spotter=0;
            var demolish=new Directive(Maneuver.Breach,gun,slot);
            var offered=PermitView(d,seat);
            var ground=d.OccupiedFixtureGround;
            if(!RidgeBridgePermit.Target(offered,slot))
            {
                CheckPermit(d,seat,demolish,false);
                int cx=ground.SpanX(slot);
                var sensor=RidgeAdvance.Observe(cfg,d.Tick,side,Hull.Scout,offered.Fit,offered.NetworkActive);
                // A known footing need not expose the center. Stage a legal
                // observer on the running deck while the Heavy approaches.
                int sight=Math.Min(cfg.Sight(Hull.Scout),sensor.Radius);
                for(int offset=sight-RidgeMap.ReliefPitch;offset>0;offset-=RidgeMap.ReliefPitch)
                {
                    int x=cx+sign*offset;
                    int z=(int)Math.Round(ground.SpanYAt(slot,x));
                    long dx=(long)x-cx,dy=(long)z-y;
                    if(!d.OpenProjectStand(Hull.Scout,x,z) || !ground.FireLine(x,z,cx,y) ||
                        !sensor.Range.Contains(ground,x,z,cx,y,dx*dx+dy*dy)) continue;
                    spotter=TerrainStand(d,ground,seat,Hull.Scout,x,z);
                    break;
                }
                Require(spotter>0 && RidgeBridgePermit.Target(PermitView(d,seat),slot),
                    "No legal spotter for the open deck center");
            }
            CheckPermit(d,seat,demolish,true);
            int breachDeadline=d.Tick+30*Duel.Rate;
            Until(d,breachDeadline-d.Tick,()=>d.View(seat).Passages[slot].Warning>0,
                "Specialist did not trigger a collapse warning");
            int warningTick=d.Tick,casualtyTicks=0;
            gameplay.Dispose();
            var exposed=Actor(d,seat,gun);
            bool withdrawGun=ground.OnFailedSection(slot,exposed.X,exposed.Y);
            if(withdrawGun)
            {
                // Retain the casualty on the unchanged warning cut. The
                // successful repair arm stages withdrawal after real fire.
                var unwithdrawn=d.CaptureCheckpoint().Restore();
                unwithdrawn.RestoreKnowledge(d.CaptureKnowledge());
                Scenario.Staged(unwithdrawn);
                using(Scenario.TimedGameplay(unwithdrawn,predicate+"/unwithdrawn-casualty"))
                {
                    Until(unwithdrawn,breachDeadline-unwithdrawn.Tick,
                        ()=>!unwithdrawn.View(seat).Layout.Open(slot),"Unwithdrawn breach did not collapse");
                    Require(unwithdrawn.View(seat).ReportedContact(gun)==null,
                        "Heavy survived the unsupported deck section");
                    casualtyTicks=unwithdrawn.Tick-warningTick;
                }
                d.StageReach(gun,Park(gun));
            }
            bool withdrawSpotter=false;
            if(spotter!=0)
            {
                var eye=Actor(d,seat,spotter);
                withdrawSpotter=ground.OnFailedSection(slot,eye.X,eye.Y);
                if(withdrawSpotter) d.StageReach(spotter,Park(spotter));
            }
            using var completion=Scenario.TimedGameplay(d,predicate+"/withdraw-and-repair");
            Until(d,breachDeadline-d.Tick,()=>!d.View(seat).Layout.Open(slot),"Specialist did not breach");
            var breach=ShelterPacket(d,seat);
            Require(!breach.Layout.Open(slot) && breach.Layout.Cable(slot)==cable && breach.Layout.SpanY(slot)==y,
                "Breach lost footing or cable rating");
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,rig,slot,y+1),false);
            // The demolition gun still occupies the surviving shoe.
            // Move it clear before testing restoration.
            if(!withdrawGun) d.StageReach(gun,Park(gun));
            if(spotter!=0 && !withdrawSpotter) d.StageReach(spotter,Park(spotter));
            CheckPermit(d,seat,new Directive(Maneuver.Engineer,rig,slot),true);
            Until(d,ticks+20*Duel.Rate,()=>d.View(seat).Layout.Open(slot),"Specialist failed to restore crossing");
            var fixedDeck=ShelterPacket(d,seat);
            Require(fixedDeck.Stock==opening.Stock-2*cost && fixedDeck.Layout.Cable(slot)==cable &&
                fixedDeck.Layout.SpanY(slot)==y,"Repair changed alignment, rating or price");
            Scenario.ObserveOutcome(predicate,new { Seat=seat, Cable=cable, Slot=slot, Rig=rig, Stock=fixedDeck.Stock,
                StartTick=began, WarningTick=warningTick, BreachTick=breach.Tick,
                WithdrewGun=withdrawGun, CasualtyTicks=casualtyTicks, d.Tick },
                "RIDGE_ROLES.DuelChecks.SpecialistBridges");
        }
    }
}
