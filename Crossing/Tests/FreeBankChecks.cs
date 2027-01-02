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
                int seed=compact ? 119 : 11;
                var survey=PassageBoard(m=>m.PublicCount>0 && m.FieldCount>=3 &&
                    StraightSites(m).Any(p=>ServiceableRow(m,p.Span,p.Y)),
                    "multiple independent field projects",compact,seed);
                var geometrySurvey=survey;
                var geometry=BankFootprint(survey,seat);
                if(!geometry.HasValue)
                    geometrySurvey=PassageBoard(m=>(geometry=BankFootprint(m,seat)).HasValue,
                        $"buildable tower overlapping a bridge shoe for seat {seat}",compact,seed);
                BankGeometry(geometrySurvey,seat,geometry!.Value);

                var host=survey.WithPrivateDeposits();
                FieldAndExtras(host,seat);
                CompetingLandings(host,seat);
                FacilityLanding(host,seat);
                Console.WriteLine($"PASS {survey.Code} seat {seat}, surveyed endpoints, service edges, " +
                    "independent paid projects, limits, crossing, collapse, repair and private contention");
            }
        }

        private static IEnumerable<RidgeSite> ShoeTowers(RidgeMap map,int span,int west,int east,int end,int seat,int id)
        {
            var size=map.Scale.Site(Hull.Tower);
            int half=map.FullHalfWidth(span);
            int edge=half+size.HalfY-1;
            int anchor=map.BridgeAnchor(span,end).X;
            int y=end==0 ? west : east;
            int sign=end==0 ? -1 : 1;
            foreach(int offset in new[]{0,half,-half,edge,-edge,half/2,-half/2})
            foreach(int bite in id>=0 ? new[]{1} : new[]{1,Math.Min(RidgeMap.ReliefPitch,size.HalfX)})
            {
                int x=anchor+sign*(size.HalfX-bite);
                var tower=new RidgeSite(id,seat,Hull.Tower,x,y+offset,0,map.Scale);
                if(map.Fits(tower) && map.MeetsLanding(span,west,east,tower)) yield return tower;
            }
        }

        // A worker service pad does not promise a dry, level tower footprint.
        // Select this overlap control independently of the live convoy survey.
        private static (int Span,int Y,RidgeSite Tower)? BankFootprint(RidgeMap survey,int seat)
        {
            var free=survey.WithSites(Array.Empty<RidgeSite>());
            foreach(var (span,y) in StraightSites(free))
            foreach(var tower in ShoeTowers(free,span,y,y,seat,seat,130))
                return (span,y,tower);
            return null;
        }

        private static void BankGeometry(RidgeMap survey,int seat,(int Span,int Y,RidgeSite Tower) control)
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
            var (slot,y,tower)=control;
            int half=free.FullHalfWidth(slot);
            int touch=half+tower.HalfY;
            RidgeSite AtOffset(int shift)=>new RidgeSite(tower.Id,seat,Hull.Tower,
                tower.X,y+shift,0,free.Scale);
            Require(free.Fits(tower) && free.MeetsLanding(slot,y,y,tower) &&
                !free.MeetsLanding(slot,y,y,AtOffset(touch)) &&
                free.MeetsLanding(slot,y,y,AtOffset(touch-1)) &&
                !free.DecksOverlap(slot,y,y,slot,y+2*half,y+2*half) &&
                free.DecksOverlap(slot,y,y,slot,y+2*half-1,y+2*half-1),
                "Flush contact and positive overlap disagreed at the steel edge");
            var support=new RidgeSite(-1,seat,Hull.Depot,tower.X,tower.Y,tower.HalfX,tower.HalfY,scale:free.Scale);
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
                partial.Blocked(tower.X,tower.Y) && busy.BuiltMask==free.PublicMask,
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
                int extra=-1;
                var (slot,y)=StraightLanding(map,(i,at)=>
                {
                    if(!ServiceableRow(map,i,at)) return false;
                    var work=RidgeBridgePermit.BridgeFace(map,i,seat,at,at,Hull.Worker,0);
                    if(!d.OpenProjectStand(Hull.Worker,work.X,work.Y)) return false;
                    extra=FieldSlot(map,j=>j!=i &&
                        !map.DecksOverlap(i,at,at,j,map.SpanNearY(j),map.SpanFarY(j)) &&
                        d.OpenProjectStand(Hull.Worker,CrewStand(map,j,seat).X,CrewStand(map,j,seat).Y));
                    return extra>=0;
                });
                var face=RidgeBridgePermit.BridgeFace(map,slot,seat,y,y,Hull.Worker,0);
                int a=TerrainStand(d,map,seat,Hull.Worker,face.X,face.Y);
                var other=CrewStand(map,extra,seat);
                int b=TerrainStand(d,map,seat,Hull.Worker,other.X,other.Y);
                var opening=ShelterPacket(d,seat);
                var selected=new HashSet<int>{a,b};
                Require(RidgeBridgePermit.Preview(opening,slot).SelectAt(opening.Units,selected,y,out _)?.Id==a &&
                    RidgeBridgePermit.Preview(opening,extra).Select(opening.Units,selected,out _)?.Id==b &&
                    RidgeBridgePermit.Preview(opening,slot).SelectAt(opening.Units,selected,map.BridgeBand(slot).Min-1,out _)==null,
                    "Wrong work face or an unsupported location selected");
                string predicate=$"FreeBankChecks/FieldAndExtras/seat-{seat}/{(single?"single":"multiple")}";
                using var gameplay=Scenario.TimedGameplay(d,predicate);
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
                void Observe(bool crossed,bool collapsed,int? repairDebit) =>
                    ObserveSiting(nameof(FreeBankChecks),predicate,new { Seat=seat,Quote=cost,
                        Debit=opening.Stock-v.Stock,FirstOpen=v.Layout.Open(slot),ExtraOpen=v.Layout.Open(extra),
                        Crossed=crossed,Collapsed=collapsed,RepairDebit=repairDebit });
                if(single)
                {
                    Observe(false,false,null);
                    continue;
                }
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
                Observe(used,!gap.Open(slot),v.Stock-repaired.Stock);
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
            var refused=Actor(live,rival,team.Second).Standby;
            Order(live,seat,Maneuver.Stop,team.First);
            CheckPermit(live,rival,second,true);
            Advance(live,live.Config.BridgeTicks(held.Own,true));
            var retry=ShelterPacket(live,rival);
            Require(retry.Stock==held.Stock-live.Config.BridgePrice(held.Own,true) && retry.Layout.Open(slot) &&
                retry.Layout.SpanNearY(slot)==y && retry.Layout.SpanFarY(slot)==y,"Released shoe could not be reused");
            ObserveSiting(nameof(FreeBankChecks),$"FreeBankChecks/CompetingLandings/{seat}",new { Seat=seat,
                Refusal=refused.ToString(),HeldBuilder=held.Passages[slot].Builder,
                HeldDebit=live.Config.StartAlloy-held.Stock,RetryDebit=held.Stock-retry.Stock,
                Quote=live.Config.BridgePrice(held.Own,true),Opened=retry.Layout.Open(slot) });
        }

        private readonly struct FacilitySite
        {
            internal readonly int Slot,West,East;
            internal readonly (int X,int Y) Engineer,NearWork,FarWork;
            internal readonly RidgeSite Near,Far;

            internal FacilitySite(int slot,int west,int east,(int X,int Y) engineer,
                RidgeSite near,(int X,int Y) nearWork,RidgeSite far,(int X,int Y) farWork)
            {
                Slot=slot;West=west;East=east;Engineer=engineer;
                Near=near;NearWork=nearWork;Far=far;FarWork=farWork;
            }
        }

        private static FacilitySite? FacilityWitness(Duel game,int seat)
        {
            var map=game.OccupiedFixtureGround;
            int rival=1-seat;
            var own=game.View(seat);
            var opposed=game.View(rival);
            var occupants=own.Units.Where(u=>u.Seat==seat)
                .Concat(opposed.Units.Where(u=>u.Seat==rival)).ToArray();
            long sight=RidgeTactics.MaximumSight(game.Config,game.Config.Sight(Hull.Worker));
            bool Distant((int X,int Y) a,(int X,int Y) b)
            {
                long dx=(long)a.X-b.X,dy=(long)a.Y-b.Y;
                return dx*dx+dy*dy>sight*sight;
            }
            bool Open((int X,int Y) at)=>game.OpenProjectStand(Hull.Worker,at.X,at.Y);
            bool Collides((int X,int Y) a,(int X,int Y) b)=>
                Duel.TargetOverlap(Hull.Worker,a.X,a.Y,Hull.Worker,b.X,b.Y,map.Scale);
            bool CrewClear(RidgeSite lot)=>!occupants.Any(u=>
                Duel.BlocksFoundation(lot,own.FactionOf(u.Seat),u.Kind,u.X,u.Y,u.Heading));
            IEnumerable<(int Slot,int West,int East)> Permits()
            {
                foreach(var (slot,y) in StraightSites(map)) yield return (slot,y,y);
                for(int i=map.PublicCount;i<map.SpanCount;i++)
                    if(map.TryBridgeSite(i,map.SpanNearY(i),out int west,out int east) && west!=east)
                        yield return (i,west,east);
            }
            foreach(var (slot,west,east) in Permits())
            {
                var crew=RidgeBridgePermit.BridgeFace(map,slot,0,west,east,Hull.Worker,0);
                if(!Open(crew)) continue;
                foreach(var near in ShoeTowers(map,slot,west,east,0,seat,-1).Where(CrewClear))
                {
                    foreach(var local in RidgeSiting.WorkFaces(map,near).Where(p=>Open(p) && !Collides(p,crew)))
                    foreach(var far in ShoeTowers(map,slot,west,east,1,rival,-1).Where(CrewClear))
                    {
                        if(!Distant((far.X,far.Y),crew) || !Distant((far.X,far.Y),local)) continue;
                        foreach(var away in RidgeSiting.WorkFaces(map,far).Where(Open))
                            if(Distant(away,crew) && Distant(away,local))
                                return new FacilitySite(slot,west,east,crew,near,local,far,away);
                    }
                }
            }
            return null;
        }

        // Competing paid work needs separate supported footprints and work
        // faces. Its visibility checks are independent of deck alignment.
        private static void FacilityLanding(RidgeMap survey,int seat)
        {
            var rules=RiverSettings();
            RidgeMap? authority=null;
            Duel? prepared=null;
            FacilitySite? witness=null;
            bool Prepare(RidgeMap map)
            {
                RidgeMap field;
                Duel trial;
                try
                {
                    field=map.WithPrivateDeposits();
                    trial=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,rules,false,field);
                }
                catch(ArgumentException e) when(RidgeMap.IsUnavailable(e)) { return false; }
                var selected=FacilityWitness(trial,seat);
                if(!selected.HasValue) return false;
                authority=field;
                prepared=trial;
                witness=selected;
                return true;
            }
            if(!Prepare(survey))
                _=PassageBoard(Prepare,$"opposed supported tower and bridge handoff for seat {seat}",seat!=0);
            var control=witness!.Value;
            Console.WriteLine($"CHECK tower and bridge handoff {authority!.Code} seat {seat}, span {control.Slot}, shoes {control.West}/{control.East}");
            var live=Scenario.Staged(prepared!);
            Require(live.Apply(0,Ready) && live.Apply(1,Ready),"Mixed landing readiness");
            var quiet=NewFreeRiver(authority!);
            var field=live.View(seat).Layout;
            int rival=1-seat,slot=control.Slot,west=control.West,east=control.East;
            var near=control.Near;
            var far=control.Far;
            bool FarSupport(RidgeSite site)=>site.X==far.X && site.Y==far.Y;
            (int Crew,int Local,int Away) Stage(Duel d) =>
                (TerrainStand(d,field,seat,Hull.Worker,control.Engineer.X,control.Engineer.Y),
                 TerrainStand(d,field,seat,Hull.Worker,control.NearWork.X,control.NearWork.Y),
                 TerrainStand(d,field,rival,Hull.Worker,control.FarWork.X,control.FarWork.Y));
            var team=Stage(live);
            Require(team==Stage(quiet),"Different mixed starts");
            var local=new Directive(Maneuver.PlaceTower,team.Local,near.X,near.Y);
            var away=new Directive(Maneuver.PlaceTower,team.Away,far.X,far.Y);
            var bridge=RidgeBridgePermit.Place(field,team.Crew,slot,west,east);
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
            Require(RidgeSiting.Probe(ShelterPacket(live,seat),team.Local,Hull.Tower,near.X,near.Y).Length>0 &&
                !live.Apply(seat,local),"Own bridge crew and foundation both reserved");
            // A hidden rival proposal is never a map obstacle.
            foreach (var d in new[]{live,quiet})
                Require(RidgeSiting.Probe(ShelterPacket(d,rival),team.Away,Hull.Tower,far.X,far.Y).Length==0 &&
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
                bounced.Layout.Structures.All(s=>!FarSupport(s)),
                $"Late tower race {field.Code} shoes={west}/{east}, seat={seat}, stock={live.View(seat).Stock}/{bounced.Stock} " +
                $"crew={Actor(live,rival,team.Away).Standby} builder={bounced.Passages[slot].Builder}");
            var heldTower=builder.Standby;
            Order(live,rival,Maneuver.Stop,team.Away);
            Require(live.View(rival).Stock==start && Actor(live,rival,team.Away).PaidAlloy==0,
                "Cancelling a blocked tower failed to refund exactly once");
            Order(live,seat,Maneuver.Stop,team.Crew);
            Require(live.Apply(rival,away),"Stopped crew did not release landing");
            Advance(live,2);
            var foundation=ShelterPacket(live,rival);
            Require(foundation.Stock==start-live.Config.Price(Hull.Tower) &&
                foundation.Layout.Structures.Any(FarSupport),
                "Reissued foundation missing or incorrectly charged");
            // Reverse the race. The tower is beyond the builder's sight.
            CheckPermit(live,seat,bridge,true);
            Advance(live,2);
            var noLane=ShelterPacket(live,seat);
            var engineer=Actor(live,seat,team.Crew);
            Require(noLane.Stock+engineer.PaidAlloy==spent && engineer.PaidAlloy==start-spent &&
                engineer.Standby==Standby.Unsafe && engineer.State==Work.Engineer &&
                noLane.Layout.CanBridge(slot,west,east) && noLane.Layout.Structures.All(s=>!FarSupport(s)),
                $"Hidden foundation {field.Code} stock={noLane.Stock} crew={engineer.Standby} escrow={engineer.PaidAlloy}");
            var heldBridge=engineer.Standby;
            Order(live,seat,Maneuver.Stop,team.Crew);
            Require(live.View(seat).Stock==spent,"Hidden foundation consumed the bridge escrow");
            var building=foundation.Layout.Structures.Single(FarSupport);
            var lookout=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(building,Hull.Scout,i))
                .First(p=>live.OpenProjectStand(Hull.Scout,p.X,p.Y) && foundation.Layout.FireLine(p.X,p.Y,far.X,far.Y));
            TerrainStand(live,field,seat,Hull.Scout,lookout.X,lookout.Y);
            live.Step();
            var spotted=ShelterPacket(live,seat);
            Require(spotted.Layout.Structures.Any(s=>s.Id==building.Id) && !spotted.Layout.CanBridge(slot,west,east),
                "Scouted foundation did not obstruct the landing");
            CheckPermit(live,seat,bridge,false);
            ObserveSiting(nameof(FreeBankChecks),$"FreeBankChecks/FacilityLanding/{seat}",new { Seat=seat,
                HeldTower=heldTower.ToString(),HeldBridge=heldBridge.ToString(),Foundation=building.Id,
                FoundationDebit=start-foundation.Stock,TowerQuote=live.Config.Price(Hull.Tower),
                RefundedBridge=live.View(seat).Stock==spent,Scouted=spotted.Layout.Structures.Any(s=>s.Id==building.Id),
                Allowed=spotted.Layout.CanBridge(slot,west,east) });
        }
    }
}
