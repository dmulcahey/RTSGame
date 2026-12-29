#nullable enable
using System;
using System.IO;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // A full report must exercise sight. Only starting a scout's
        // service can legitimately need new observations during the order.
        internal void CheckCrewOperations(int seat,Hull kind)
        {
            var u=Find(AtScreen(seat,seat,kind,Config.EdgeDepth,0))!;
            var start=kind==Hull.Scout ? FieldOp.Service : FieldOp.Deploy;
            var end=kind==Hull.Scout ? FieldOp.StandDown : FieldOp.Pack;
            var grid=candidates??=new CandidateGrid();
            void Check(FieldOp op,bool legal,int target=0,OrderFlags flags=OrderFlags.None)
            {
                var order=new Directive(Maneuver.Operate,u.Id,(int)op,target,flags:flags);
                grid.Probes=0;
                var view=RidgeView(seat);
                var actor=view.Units.Single(c=>c.Id==u.Id);
                bool offered=RidgeActions.Need(view,actor,order)=="";
                if(grid.Probes==0) throw new InvalidOperationException("Missing report sight control");
                grid.Probes=0;
                bool accepted=Apply(seat,order);
                if(grid.Probes!=0 && !(legal && op==FieldOp.Service))
                    throw new InvalidOperationException($"{kind} {op} surveyed the field in {grid.Probes} probes");
                var expected=legal ? (op==start ? start : FieldOp.None) : actor.Detail.Mode;
                if(offered!=legal || accepted!=legal || u.Detail.Mode!=expected || u.Detail.Deployed!=(expected==start))
                    throw new InvalidOperationException($"{kind} {op} target={target} flags={flags} " +
                        $"state={actor.State} expected={legal} preview={offered} accepted={accepted}");
            }
            try
            {
                u.State=Work.Move;
                Check(start,false);
                u.State=Work.Idle;
                Check(end,false);
                Check(start,false,u.Id);
                Check(start,false,flags:OrderFlags.Exact);
                Check(start,true,flags:OrderFlags.Cautious);
                Check(start,false);
                Check(end,false,flags:OrderFlags.Exact);
                Check(end,true);
            }
            finally { grid.Probes=-1; }
        }

        // Only the starting tick, health and cooldown are staged. Damage,
        // repair and withdrawal still go through normal simulation turns.
        internal void StageRain(int gun,int health)
        {
            using var edit = new Scenario.Edit(this);
            Tick=Config.WeatherTicks-Config.RepairTicks;
            var u=Find(gun)!;
            u.Cooldown=Config.RepairTicks;
            u.Health=health;
            CrewDamage(u);
        }
    }

    public static partial class DuelChecks
    {
        public static void TacticalIntegration()
        {
            TacticalTargets();
            var field=CapacityGame(CapacityRules(("fog",1)),false);
            CapacityStart(field);
            field.StageScaleDuel();
            for(int bank=0;bank<2;bank++)
            {
                foreach(var kind in new[]{Hull.Patrol,Hull.Heavy,Hull.Scout}) field.CheckCrewOperations(bank,kind);
                TacticalSignal(bank);
                ScoutReport(bank);
                TacticalAngles(bank);
                HiddenBearing(bank);
                WalkingCrest(bank);
                VeteranDetour(bank,true);
                VeteranDetour(bank,false);
                TacticalCrossing(bank);
            }
            foreach(bool survive in new[]{false,true})
            {
                var normal=RainVolley(10,survive);
                foreach(int speed in new[]{37,80})
                    Require(RainVolley(speed,survive).SequenceEqual(normal),"Playback changed the volley or service");
            }
            Console.WriteLine("PASS matched Watch 1x/3.7x/8x crest, rain, simultaneous last rounds, private repairs, lethal and surviving crews.");
        }

        private static void TacticalSignal(int bank)
        {
            foreach(bool disrupt in new[]{false,true})
            {
                var d=Match();
                int other=1-bank;
                int scout=d.AtScreen(bank,bank,Hull.Scout,13500,0);
                int patrol=d.AtScreen(bank,bank,Hull.Patrol,8200,0);
                int hidden=d.AtScreen(bank,other,Hull.Scout,1000,0);
                int emitter=d.AtScreen(bank,other,Hull.Scout,1000,3000);
                int decoy=d.AtScreen(bank,other,Hull.Scout,5300,0);
                Require(ShelterPacket(d,bank).Units.Any(c=>c.Id==hidden),"Scanner did not see the hidden scout");
                if(disrupt) Order(d,other,Maneuver.Signal,emitter,1);
                var report=ShelterPacket(d,bank);
                Require(report.Units.Single(c=>c.Id==scout).JammerId==(disrupt ? emitter : 0) &&
                    report.Units.Any(c=>c.Id==hidden)!=disrupt &&
                    report.Units.Single(c=>c.Id==emitter).JammerId==0 &&
                    ShelterPacket(d,other).Units.Single(c=>c.Id==scout).JammerId==0,
                    "Signal warning, enemy privacy or loss of long scan");
                if(disrupt)
                {
                    var own=report.Units.Single(c=>c.Id==scout);
                    foreach(int badId in new[]{-1,scout,patrol,hidden})
                    {
                        own.JammerId=badId;
                        bool rejected=false;
                        try { SeatPacket(report); } catch(InvalidDataException) { rejected=true; }
                        Require(rejected,"Invalid emitter identity passed the wire");
                    }
                    Order(d,other,Maneuver.Signal,emitter,0);
                    var clear=ShelterPacket(d,bank);
                    Require(clear.Units.Any(c=>c.Id==hidden) &&
                        clear.Units.Single(c=>c.Id==scout).JammerId==0,"Scan never recovered");
                    Order(d,other,Maneuver.Signal,emitter,1);
                    report=ShelterPacket(d,bank);
                }
                int picked=0;
                Duel.TrialOpponent()(report,(seat,order)=>{
                    bool ok=d.Apply(seat,order);
                    if(ok && order.Action==Maneuver.Attack && order.Unit==patrol) picked=order.X;
                    return ok;
                });
                Require(picked==(disrupt?emitter:decoy),$"Guard target {picked}, wanted {(disrupt?emitter:decoy)}");
            }
            // A radio outside optical range can disclose a compass sector,
            // never its operator. Fork before either broadcast and compare
            // the complete private packet, including all contact history.
            foreach(bool heard in new[]{false,true})
            {
                var blind=Match(Preset((GridField("jamRadius"),heard ? 30000 : 20000),
                    (GridField("Scout.sightMm"),10000)));
                int sense=bank==0 ? 1 : -1;
                int listen=blind.SpanFixture(bank,Hull.Scout,0,-sense*12000);
                int signal=blind.SpanFixture(1-bank,Hull.Scout,0,sense*12000);
                var before=blind.View(bank);
                var twin=Duel.RestoreState(blind.SaveState(),blind.Scale);
                var quiet=SeatPacket(twin.View(bank),out _,before);
                Require(before.ReportedContact(signal)==null && before.ForestCues.Length==0 &&
                    quiet.SequenceEqual(SeatPacket(before,out _,before)),"Signal twin already disclosed");
                Order(blind,1-bank,Maneuver.Signal,signal,1);
                var packet=SeatPacket(blind.View(bank),out var read,before);
                Require(read.ReportedContact(signal)==null && read.ReportedContact(listen)!.JammerId==0 &&
                    Actor(blind,bank,listen).JammerId==0 && blind.ControllerCues(bank).SequenceEqual(read.ForestCues) &&
                    !blind.Apply(bank,new Directive(Maneuver.Attack,Own(blind,bank,Hull.Patrol).Id,signal)),
                    "Unseen signal supplied a target or emitter identity");
                if(!heard)
                {
                    Require(quiet.SequenceEqual(packet),"Distant signal changed an unauthorized seat packet");
                    continue;
                }
                var cue=read.ForestCues.Single();
                Require(cue.Observer==listen && cue.Kind==ForestCueKind.Scan && !cue.Focused &&
                    cue.Bearing==(sense>0 ? "E" : "W"),"Wrong passive signal bearing");
                // The wire adds exactly one sector byte and one friendly ID.
                int at=0;
                while(at<quiet.Length && at<packet.Length && packet[at]==quiet[at]) ++at;
                Require(packet.Length==quiet.Length+1+sizeof(int) && at<quiet.Length &&
                    quiet[at]==0 && packet[at]==1 && packet[at+1]==cue.Code &&
                    System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(at+2))==listen &&
                    quiet.AsSpan(at+1).SequenceEqual(packet.AsSpan(at+2+sizeof(int))),
                    "Passive bearing disclosed extra information");
            }
            Console.WriteLine($"PASS tactical signal bank {bank}, hidden control, active scan loss and guard response.");
        }

        private static void ScoutReport(int bank)
        {
            var cfg=Preset((GridField("Scout.sightMm"),10000),(GridField("opticsPercent"),30),
                (GridField("weatherTicks"),300),(GridField("rainSight"),50));
            var d=Match(cfg);
            int dir=bank==0?1:-1, other=1-bank;
            int scout=d.SpanFixture(bank,Hull.Scout,0,-dir*6000);
            int rival=d.SpanFixture(other,Hull.Worker,0,dir*7001);
            var map=d.View(bank).Layout;
            int row=map.SpanY(0),centre=map.SpanX(0);
            void Check(bool active,int expected,bool seen)
            {
                var report=ShelterPacket(d,bank);
                var eye=report.Units.Single(c=>c.Id==scout);
                var target=Actor(d,other,rival);
                Require(eye.Detail.Deployed==active && RidgeAdvance.Sight(report,eye)==expected &&
                    RidgeTactics.Sight(report,eye,target.X,target.Y)==expected &&
                    RidgeVision.Current(report,target.X,target.Y)==seen &&
                    report.Units.Any(c=>c.Id==rival)==seen,
                    $"Stationary scout disagreed with the seat report on bank {bank} at {d.Tick}");
            }
            Check(false,10000,false);
            Require(!d.Apply(other,new Directive(Maneuver.Operate,scout,(int)FieldOp.Service)),
                "Foreign scout report accepted");
            Order(d,bank,Maneuver.Operate,scout,(int)FieldOp.Service);
            Check(true,13000,false);
            d.SetObserverFixture(rival,(centre+dir*7000,row));
            Check(true,13000,true);
            var peer=ShelterPacket(d,other);
            Require(RidgeAdvance.Sight(peer,peer.Units.Single(c=>c.Id==scout))==0 &&
                RidgeAdvance.Observe(cfg,0,peer.Own,Hull.Scout,RidgeAdvance.Optics,false,true).Radius==16000,
                "Opponent-owned observer or compounded optical gain");
            Order(d,bank,Maneuver.Operate,scout,(int)FieldOp.StandDown);
            Check(false,10000,false);
            Order(d,bank,Maneuver.Operate,scout,(int)FieldOp.Service);
            March(d,bank,scout,(centre-dir*8000,row));
            Check(false,10000,false);
            Order(d,bank,Maneuver.Stop,scout);
            Order(d,bank,Maneuver.Operate,scout,(int)FieldOp.Service);
            Advance(d,cfg.WeatherTicks);
            Check(true,6500,false);
            Advance(d,3*cfg.WeatherTicks);
            Check(true,13000,true);
            Console.WriteLine($"PASS bank {bank} stationed sight boundary, owner, stand down, march, rain and daylight.");
        }

        private static void TacticalAngles(int bank)
        {
            var ordinary=Preset((GridField("Patrol.damage"),25),(GridField("Patrol.rangeMm"),10500));
            var stacked=Preset((GridField("Patrol.damage"),25),(GridField("Patrol.rangeMm"),10500),
                (GridField("frontalGuard"),60),(GridField("coverGuard"),60));
            foreach(var cfg in new[]{ordinary,stacked})
            foreach(bool edge in new[]{true,false})
            foreach(int sector in new[]{1,0,-1})
            {
                var d=Match(cfg);
                int heavy=d.AtScreen(bank,bank,Hull.Heavy,1900,0);
                int guard=d.AtScreen(bank,1-bank,Hull.Patrol,edge?300:3500,9000);
                var victim=Actor(d,bank,heavy);
                // The facing command rejects a point in an obstruction.
                // Keep the exact forward, side and rear bearings, choosing
                // only the distance along that ray from the real survey.
                var map=d.View(bank).Layout;
                var (dx,dy)=d.ScreenFace(bank).Bearing(sector==0 ? 1 : 0,sector);
                const int stride=RidgeMap.ReliefPitch/2;
                int range=Enumerable.Range(1,cfg.Reach(Hull.Patrol)/stride)
                    .Select(i=>i*stride).First(r=>RidgeTactics.CanFace(map,victim.X,victim.Y,
                        victim.X+dx*r,victim.Y+dy*r));
                Order(d,bank,Maneuver.Face,heavy,victim.X+dx*range,victim.Y+dy*range);
                Order(d,1-bank,Maneuver.Attack,guard,heavy);
                d.Step();
                int pct=Math.Max(0,100+(sector>0?-cfg.FrontalGuard:sector<0?cfg.FlankExposure:0)-(edge?cfg.CoverGuard:0));
                int damage=(cfg.Shot(Hull.Patrol,Hull.Heavy,25)*pct+50)/100;
                var firing=ShelterPacket(d,bank);
                var intact=firing.Units.Single(c=>c.Id==heavy);
                var angle=RidgeTactics.Incoming(firing,intact);
                var hit=CompleteGuardStrike(d,1-bank,guard,heavy);
                var result=ShelterPacket(d,bank);
                var after=result.Units.Single(c=>c.Id==heavy);
                var impact=result.Events.Single(e=>e.Phase==RidgeEventPhase.Impact && e.Target==heavy);
                Require(angle==(guard,sector,edge,pct) && intact.Health==victim.Health && hit.Tick>firing.Tick &&
                    hit.Damage==damage && hit.Outcome==(damage==0?RidgeImpactOutcome.ZeroHull:RidgeImpactOutcome.Hull) &&
                    victim.Health-after.Health==damage && impact.Damage==damage && impact.Outcome==hit.Outcome,
                    $"Incoming angle report {angle} vs {pct}% and damage {damage}");
            }
            Console.WriteLine($"PASS tactical bearing bank {bank}, armour and edge versus open incoming fire.");
        }

        private static void HiddenBearing(int bank)
        {
            var d=Match(Preset((GridField("Scout.sightMm"),10000),(GridField("Patrol.rangeMm"),12500)));
            var map=d.View(bank).Layout;
            int X(int metres)=>OriginX+(2*bank-1)*metres*1000;
            int row=Enumerable.Range(0,(MaxY-MinY)/1000+1).Select(i=>MinY+1000*i)
                .First(y=>map.Clear(X(129),y,X(149),y) && map.Visible(X(129),y,X(149),y));
            int gun=Own(d,bank,Hull.Patrol).Id, other=1-bank;
            int target=d.SpanFixture(other,Hull.Scout,0,0);
            d.SetObserverFixture(gun,(X(149),row));
            d.SetObserverFixture(target,(X(137),row));
            Order(d,bank,Maneuver.Attack,gun,target);
            d.Step();
            var shot=CompleteGuardStrike(d,bank,gun,target);
            var low=ShelterPacket(d,other);
            var impact=low.Events.Single(e=>e.Target==target);
            var victim=low.Units.Single(c=>c.Id==target);
            Require(low.Units.All(c=>c.Id!=gun) && impact.Source==-1 && impact.LaunchSerial==0 &&
                impact.Phase==RidgeEventPhase.Impact && impact.Damage==shot.Damage && impact.Damage>0 &&
                impact.X==impact.TX && impact.Y==impact.TY && RidgeTactics.Incoming(low,victim)==default,
                "Bearing or direction disclosed for a hidden uphill weapon");
            Console.WriteLine($"PASS bank {bank} hidden uphill fire has no disclosed origin or bearing.");
        }

        // Keep both units inside their nominal sight and firing range. Only
        // the moving line across the crest can open and close this contact.
        private static void WalkingCrest(int bank)
        {
            var cfg=Preset((GridField("sightPercent"),150),(GridField("rangePercent"),200),
                (GridField("Patrol.rangeMm"),12500));
            var d=Match(cfg);
            var map=d.View(bank).Layout;
            int X(int metres)=>OriginX+(bank==0?-1:1)*metres*1000;
            int row=Enumerable.Range(0,(MaxY-MinY)/1000+1).Select(i=>MinY+1000*i)
                .First(y=>map.Clear(X(162),y,X(194),y) && map.Visible(X(162),y,X(194),y));
            int guard=Own(d,bank,Hull.Patrol).Id, other=1-bank, rival=Own(d,other,Hull.Patrol).Id;
            d.SetObserverFixture(guard,(X(162),row));
            d.SetObserverFixture(rival,(X(186),row));
            foreach(int s in new[]{bank,other})
                Order(d,s,Maneuver.Stance,s==bank?guard:rival,(int)FirePolicy.Hold);
            d.Step();
            bool Visible()=>ShelterPacket(d,bank).Units.Any(c=>c.Id==rival);
            Require(!Visible() && cfg.Range(Hull.Patrol)>24000 && cfg.Sight(Hull.Patrol)>24000 &&
                !d.Apply(bank,new Directive(Maneuver.Attack,guard,rival)),"Crest exposed a hidden order");
            March(d,other,rival,(X(182),row));
            Until(d,15*Duel.Rate,Visible,"Sight never opened over the lip");
            Order(d,bank,Maneuver.Attack,guard,rival);
            d.Step();
            var firing=ShelterPacket(d,bank);
            Require(firing.Units.Single(c=>c.Id==guard).FiringAt==rival &&
                firing.Events.Any(e=>e.Phase==RidgeEventPhase.Launch && e.Source==guard && e.Tick==firing.Tick),
                "Acquisition did not allow a shot");
            March(d,other,rival,(X(186),row));
            Until(d,15*Duel.Rate,()=>!Visible(),"Retreat did not break line of sight");
            d.Step();
            var after=ShelterPacket(d,bank);
            var gun=after.Units.Single(c=>c.Id==guard);
            int hp=Actor(d,other,rival).Health;
            Require(gun.AttackId<0 && gun.FiringAt<=0 && gun.X==X(162) &&
                !d.Apply(bank,new Directive(Maneuver.Attack,guard,rival)),"Followed a contact behind the lip");
            Advance(d,2*gun.Period);
            Require(Actor(d,other,rival).Health==hp,"Shot through the closed crest");
            Console.WriteLine($"PASS moving crest bank {bank}, legal shot, retreat, focus cancellation.");
        }

        private static void VeteranDetour(int bank,bool fog)
        {
            var settings=RiverSettings(fog).ToArray();
            settings[GridField("weatherTicks")]=300;
            settings[GridField("rainSight")]=50;
            settings[GridField("magazine")]=3;
            Require(RidgeConfig.TryCreate(settings,out var cfg),"Detour settings");
            var survey=PassageBoard(m=>SurveyedTrip.TryDetour(m,out _,out _),"veteran detour");
            var d=CrossingMatch(survey,cfg);
            var map=d.View(bank).Layout;
            Require(SurveyedTrip.TryDetour(map,out int entry,out int remote),"No occupied veteran bypass");
            int direction=bank==0?-1:1;
            int guard=Own(d,bank,Hull.Patrol).Id;
            d.CrewLane(guard,-direction*19500);
            for(int i=0;i<cfg.VeteranKills;i++)
                EarnGuardCredit(d,bank);
            d.StageReach(guard,(map.SpanX(entry)-direction*19500,map.SpanY(entry)));
            var start=Actor(d,bank,guard).Crew;
            string name=start.Name(d.View(bank).Own);
            Require(start.Rank>0 && start.Lineage==guard && start.Credits==cfg.VeteranKills,"No veteran");
            Order(d,bank,Maneuver.Stance,guard,(int)FirePolicy.Hold);
            // Let the clock retire the veteran's earlier shots. Stage the
            // bridge crews only when their third volley will precede rain.
            int breach=cfg.WeatherTicks-2-2*cfg.Period(Hull.Heavy);
            Advance(d,breach-d.Tick);
            Require(d.Tick==breach && d.View(bank).Events.All(e=>e.Source!=guard),
                "Earlier veteran shots survived until the breach");
            int gun=d.SpanFixture(bank,Hull.Heavy,entry,-direction*6000);
            int enemy=d.SpanFixture(1-bank,Hull.Heavy,entry,direction*6000);
            var stand=CrewStand(map,entry,bank);
            int fitter=d.StageCrossingActor(bank,Hull.Worker,stand.X,stand.Y);
            int load=d.SpanFixture(bank,Hull.Worker,entry,-direction*17000,0,true);
            var home=map.BridgeAnchor(entry,bank);
            var goal=(home.X+direction*7500,home.Y);
            Order(d,bank,Maneuver.Escort,guard,load);
            March(d,bank,load,goal);
            Order(d,bank,Maneuver.Attack,gun,enemy);
            Order(d,1-bank,Maneuver.Breach,enemy,entry);
            Until(d,2*Duel.Rate,()=>d.View(bank).Passages[entry].Warning>0,"Bridge did not close");
            var warning=ShelterPacket(d,bank);
            Require(warning.Units.Single(c=>c.Id==load).RouteHeld==fog &&
                warning.Units.Single(c=>c.Id==guard).EscortId==load,"Private hold lost the assignment");
            Require(d.Tick==cfg.WeatherTicks-1 && warning.Units.Single(c=>c.Id==gun).Rounds==0 &&
                Actor(d,1-bank,enemy).Rounds==0 && warning.Events.Count(e=>e.Source==gun && e.Target==enemy)==3,
                "Bridge fire and covering volley did not each spend three rounds");
            d.Step();
            var rain=ShelterPacket(d,bank);
            Require(rain.Units.Any(c=>c.Id==enemy)!=fog &&
                (!fog || rain.Units.Single(c=>c.Id==gun).AttackId<0),"Rain left an illegal target");
            Order(d,bank,Maneuver.Stop,gun);
            Order(d,bank,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Advance(d,warning.Passages[entry].Warning-1);
            Order(d,bank,Maneuver.Gather,load,HomeNode(warning.HomePad));
            int guardCross=0,loadCross=0,arrival=0,stalls=0;
            bool OnDeck(int x,int y,int span) => map.Deck(span).Contains(x,y) &&
                Math.Abs(map.Deck(span).Along(x,y)-map.Deck(span).Length*.5)<1000;
            int Approach(int side)
            {
                var far=map.BridgeAnchor(remote,side);
                var near=map.BridgeAnchor(entry,side);
                return Math.Abs(far.X-near.X)+Math.Abs(far.Y-near.Y);
            }
            // Keep the original local work allowance. Add travel to the
            // surveyed crossing and back only for the closed-span leg.
            int speed=cfg.Speed(Hull.Worker,warning.Own);
            int budget=400000*Duel.Rate/speed;
            long detour=Approach(0)+Approach(1)+(long)Math.Ceiling(map.Deck(remote).Length);
            long outbound=budget+detour*Duel.Rate/speed;
            for(int tick=0;tick<outbound;tick++)
            {
                d.Step();
                var p=d.CrewStepSample(load,guard);
                Require((p.Cargo==7 ? p.Stock==cfg.StartAlloy : p.Cargo==0 && p.Stock==cfg.StartAlloy+7)
                    && p.Escort==load && p.Free && p.InSight,$"Load or screen lost {d.Tick} {p}");
                if(p.Status==Standby.Stalled) stalls++;
                if(loadCross==0 && OnDeck(p.X,p.Y,remote))
                    loadCross=d.Tick;
                if(guardCross==0 && OnDeck(p.GX,p.GY,remote))
                    guardCross=d.Tick;
                long dx=p.GX-p.X,dy=p.GY-p.Y;
                if(p.Cargo==0 && dx*dx+dy*dy<=(long)cfg.EscortGap*cfg.EscortGap)
                {
                    arrival=d.Tick;
                    break;
                }
            }
            Require(arrival>0 && guardCross>0 && loadCross>0 && stalls==0,
                $"Detour stalled {d.CrewStepSample(load,guard)}");
            Order(d,bank,Maneuver.Stop,guard);
            Order(d,bank,Maneuver.Stop,load);
            var stop=d.PassageLocation(guard);
            Order(d,bank,Maneuver.Engineer,fitter,entry);
            Until(d,10*Duel.Rate,()=>d.View(bank).Layout.Open(entry),"Bridge did not reopen");
            var release=ShelterPacket(d,bank);
            var final=release.Units.Single(c=>c.Crew.Lineage==guard);
            Require(final.Id==guard && final.Crew.Equals(start) && final.Crew.Name(release.Own)==name &&
                final.EscortId==0 && final.Fire==FirePolicy.Free && d.PassageLocation(guard)==stop &&
                release.Units.Single(c=>c.Id==load).Cargo==0 && release.Delivered==7,
                "Repair revived a stopped assignment, changed the crew or lost the delivery");
            int hq=Own(d,bank,Hull.Base).Id;
            Order(d,bank,Maneuver.Shelter,guard,hq);
            Until(d,60*Duel.Rate,()=>d.View(bank).Residents.Any(r=>r.Id==guard),"Garrison after detour");
            var inside=ShelterPacket(d,bank);
            Require(inside.Units.All(c=>c.Id!=guard) && inside.Residents.Single(c=>c.Id==guard).Crew.Equals(start)
                && ShelterPacket(d,1-bank).Residents.All(c=>c.Id!=guard),"Garrison duplicated or exposed crew");
            Order(d,bank,Maneuver.Evacuate,hq,guard);
            d.Step();
            var back=ShelterPacket(d,bank);
            Require(back.Residents.All(c=>c.Id!=guard) && back.Units.Single(c=>c.Id==guard).Crew.Equals(start) &&
                back.Evacuated==1 && back.Delivered==7,"Evacuation lost the original veteran");
            // Send the original carrier back out. This time the gun is on
            // the far bank and the shortest legal route is the repaired span.
            Order(d,bank,Maneuver.Resupply,load,gun);
            bool supplied=false,main=false;
            for(int i=0;i<budget;i++)
            {
                d.Step();
                var carrier=d.PassageLocation(load);
                if(!main && Math.Abs(carrier.X-map.SpanX(entry))<1000)
                {
                    Require(OnDeck(carrier.X,carrier.Y,entry) &&
                        Actor(d,bank,load).AmmoPack==cfg.Magazine,"No pack over the repaired bridge");
                    main=true;
                }
                if(i%Duel.Rate==0 && Actor(d,bank,gun).Rounds==cfg.Magazine)
                {
                    supplied=true;
                    break;
                }
            }
            var ready=ShelterPacket(d,bank);
            Require(main && supplied && ready.Stock==back.Stock-cfg.PackCost &&
                ready.Units.Single(c=>c.Id==load).AmmoPack==0,"Missing or duplicated dispatch");
            Until(d,4*cfg.WeatherTicks,()=>d.View(bank).Units.Any(c=>c.Id==enemy),"No daylight contact");
            Order(d,bank,Maneuver.Attack,gun,enemy);
            d.Step();
            var reply=ShelterPacket(d,bank);
            Require(reply.Events.Count(e=>e.Source==gun && e.Target==enemy && e.Tick==d.Tick)==1 &&
                reply.Units.Single(c=>c.Id==gun).Rounds==cfg.Magazine-1 && reply.Stock==ready.Stock,
                "No return fire after the single paid dispatch");
            Console.WriteLine($"PASS {name} bank {bank} fog={fog}, detour cargo/guard ticks {loadCross}/{guardCross}, " +
                $"regroup {arrival}, stalls {stalls}, delivery, evacuation, paid resupply, return fire {d.Tick}.");
        }

        private static byte[] RainVolley(int speed,bool survive)
        {
            var cfg=Preset((GridField("weatherTicks"),300),(GridField("rainSight"),50),
                (GridField("repairTicks"),3),(GridField("magazine"),1),(GridField("Heavy.damage"),20));
            var board=RidgeMap.Generate(68231);
            var watch=Scenario.Watch(Side.Custodians,cfg,board,0, speed:speed);
            var d=watch.WatchFixture;
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Rain deployment");
            var guns=new int[2];
            var hands=new int[2];
            int shot=(cfg.Shot(Hull.Heavy,Hull.Heavy,cfg.Damage(Hull.Heavy))*(100-cfg.FrontalGuard)+50)/100;
            for(int seat=0;seat<2;seat++)
            {
                int sign=2*seat-1;
                guns[seat]=d.SpanFixture(seat,Hull.Heavy,0,sign*4000);
                hands[seat]=d.SpanFixture(seat,Hull.Worker,0,sign*5800);
                d.StageRain(guns[seat],survive?shot+1:shot);
                Order(d,seat,Maneuver.Face,guns[seat],board.SpanX(0),board.SpanY(0));
                Order(d,seat,Maneuver.Stance,guns[seat],(int)FirePolicy.ArmedOnly);
                Order(d,seat,Maneuver.Repair,hands[seat],guns[seat]);
            }
            for(int s=0;s<2;s++)
                Require(watch.Observe(s).Units.Any(c=>c.Id==hands[1-s]),"Daytime sight control");
            // An unrelated scout on the shelf watches another crew step just
            // inside a tangent. Rain then takes it out of observation again.
            int X(int metres)=>OriginX-metres*1000;
            int row=Enumerable.Range(0,(MaxY-MinY)/1000+1).Select(i=>MinY+1000*i)
                .First(y=>board.Clear(X(162),y,X(194),y) && board.Visible(X(162),y,X(194),y));
            int eye=d.SpanFixture(0,Hull.Scout,0,0);
            int traveller=d.SpanFixture(1,Hull.Patrol,0,0);
            d.SetObserverFixture(eye,(X(162),row));
            d.SetObserverFixture(traveller,(X(186),row));
            March(d,1,traveller,(X(182),row));
            Require(watch.Observe(0).Units.All(c=>c.Id!=traveller),"Crest did not screen the traveller");
            // Normal playback takes three reads. Accelerated playback can
            // cross multiple ticks in a frame, including the sight change.
            int frames=speed==10?3:1;
            for(int step=0;step<frames;step++)
            {
                long perFrame=(10000000L*cfg.RepairTicks+frames*speed*Duel.Rate-1)/(frames*speed*Duel.Rate);
                watch.Advance(perFrame);
                if(step+1<frames)
                {
                    Require(watch.Observe(0).Units.Any(c=>c.Id==traveller),"Missed short shelf contact");
                    foreach(int s in new[]{0,1}) Require(watch.Display(s).Events.Length==0 &&
                        Actor(d,s,guns[s]).Rounds==1,"Early cooldown shot or repair");
                }
            }
            Require(watch.Observe(0).Units.All(c=>c.Id!=traveller),"Rain did not end shelf contact");
            var all=watch.Observe(RidgeWatch.All);
            Require(all.Tick==cfg.WeatherTicks && all.Events.Count(e=>e.Damage==shot && e.Lethal!=survive)==2 &&
                all.Events.Count(e=>e.Repaired>0)==(survive?2:0),"Mutual salvo and repairs at rain");
            using var packets=new MemoryStream();
            foreach(int seat in new[]{0,1})
            {
                var report=watch.Observe(seat);
                Require(report.Units.All(c=>c.Id!=hands[1-seat]) &&
                    report.Events.Count(e=>e.Damage==shot && e.Tick==all.Tick)==2 &&
                    report.Stock==cfg.StartAlloy-(survive?cfg.RepairCost:0) &&
                    report.Events.Count(e=>e.Repaired>0 && e.Source==hands[seat])==(survive?1:0) &&
                    report.Events.All(e=>e.Repaired==0 || e.Source==hands[seat]),"Fog or repair double-spend");
                if(survive)
                {
                    var gun=report.Units.Single(c=>c.Id==guns[seat]);
                    Require(gun.Rounds==0 && gun.Health==1+cfg.RepairAmount && report.HonourRoll.Length==0,
                        "Lost final round, repair or surviving crew");
                }
                else Require(report.Units.All(c=>c.Id!=guns[seat]) &&
                    report.HonourRoll.Count(c=>c.Lineage==guns[seat] && c.Members==0)==1,
                    "Crew loss or resurrection on a lethal repair tick");
                packets.Write(SeatPacket(report));
            }
            return packets.ToArray();
        }
    }
}
