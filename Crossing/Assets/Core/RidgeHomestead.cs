#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // A seat keeps its surveyed seam when it chooses a different HQ or
    // heading. Rehearse the resulting work on that seat's ground alone.
    public sealed partial class RidgeHomestead
    {
        public const int Radius = 18000; // millimetres for nearby pickup and expanding placement search
        // Local survey window for the opening deposit's worker flood.
        // It does not limit the placement search or live hauling.
        internal const int SearchReach=4*Radius;
        public readonly RidgeSite Site;
        public readonly (int X,int Y)[] Crew;
        public readonly string Reason;
        internal readonly double Haul;
        internal readonly int Hauler;
        public bool Allowed => Reason.Length==0;
        public readonly (int X,int Y) Pickup, Receiver;

        private RidgeHomestead(RidgeSite site,string reason)
        {
            Site=site;
            Reason=reason;
            Crew=Array.Empty<(int,int)>();
        }
        private RidgeHomestead(RidgeSite site,(int X,int Y)[] crew,(int X,int Y) pickup,(int X,int Y) receiver,double haul,int hauler)
        {
            Site=site;
            Crew=crew;
            Haul=haul;
            Hauler=hauler;
            Pickup=pickup;
            Receiver=receiver;
            Reason="";
        }

        // The head of each seat's ID sequence is lead, HQ, workers, patrols.
        // Keep omitted roster slots reserved even when starting with one crew.
        // The paired opening preserves the recorded script's exact IDs.
        // These are creation slots, never evidence of current ownership.
        internal static int InitialHQ(int seat,bool paired) => paired ?
            OpeningId(seat,0)+RidgeCapacity.PairedSeats : checked(seat*(2+SlotCount+RidgeMap.GuardStartCount)+2);
        public static int OpeningId(int seat,int index)
        {
            if((uint)seat>=RidgeCapacity.PairedSeats || (uint)index>SlotCount+RidgeMap.GuardStartCount)
                throw new ArgumentOutOfRangeException();
            return seat+1+(index==0 ? 0 : index+1)*RidgeCapacity.PairedSeats;
        }
        public static Contact? FoundingHQ(DuelView view,int seat)
        {
            foreach(var actor in view.Units)
                if(actor.Id==InitialHQ(seat,view.Paired) && actor.Seat==seat && actor.Kind==Hull.Base && actor.Health>0)
                    return actor;
            return null;
        }
        internal static Hull Role(int index) => index==0 ? Hull.Lead : index<=SlotCount ? Hull.Worker : Hull.Patrol;
        internal static bool Included(RidgeConfig config,int index) =>
            index<=SlotCount ? index<=config.StartingWorkers : index-SlotCount<=config.StartingGuards;

        public static RidgeHomestead Survey(DuelView view,int x,int y,int heading=0) =>
            Survey(view.Layout,view.Seat,view.HomePad,view.Config,x,y,heading,
                InitialHQ(view.Seat,view.Paired),view.Paired);

        public static bool CanPlaceCrew(DuelView view,int id,int x,int y) =>
            CanPlaceCrew(new RuleQuery(view),view.HomePad,id,x,y);

        internal static bool CanPlaceCrew(RuleQuery view,int pad,int id,int x,int y)
        {
            var field=view.Layout;
            if(!field.FreePlacement || view.Tick!=0 || view.Plan!=0 ||
                !field.Contains(x,y) || !field.InHomeland(pad,x,y) ||
                field.Blocked(x,y)) return false;
            var own=view.Contact(id);
            if(own==null || own.Seat!=view.Seat || own.Health<=0 || !RidgeStats.Mobile(own.Kind) ||
                RidgeStats.Marine(own.Kind) || !RidgeConvoy.Fits(field,own.Kind,x,y)) return false;
            // Keep the actual destinations of the other crew. A worker
            // move or a guard parking across a door must still leave a
            // working route. The setup report contains only this seat.
            var config=view.Config;
            var crew=new (int X,int Y)[1+SlotCount+RidgeMap.GuardStartCount];
            RidgeSite? home=null;
            int workers=0,guards=0;
            bool lead=false;
            foreach(var c in view.OwnContacts)
            {
                if(c.Seat!=view.Seat || c.Health<=0) continue;
                if(c.Kind==Hull.Base) home=new RidgeSite(c);
                if(!RidgeStats.Mobile(c.Kind)) continue;
                if(c.Id!=id && Duel.TargetOverlap(own.Kind,x,y,c.Kind,c.X,c.Y,field.Scale)) return false;
                int index=c.Kind switch
                {
                    Hull.Lead=>0, Hull.Worker=>++workers, Hull.Patrol=>SlotCount+(++guards), _=>-1
                };
                if(index<0 || workers>config.StartingWorkers || guards>config.StartingGuards) return false;
                if(index==0) lead=true;
                crew[index]=c.Id==id ? (x,y) : (c.X,c.Y);
            }
            return home.HasValue && lead && workers==config.StartingWorkers && guards==config.StartingGuards &&
                WorkingLane(field,home.Value,HomeNode(pad),config,crew,out _,out _);
        }

        internal static RidgeHomestead Opening(RidgeMap field,int seat,int pad,RidgeConfig rules)
        {
            if((uint)seat>=RidgeCapacity.PairedSeats || !field.AcceptsHome(pad))
                return new RidgeHomestead(default,"Unknown starting district.");
            var p=field.Pad(pad);
            return Survey(field,seat,pad,rules,p.X,p.Y,0,InitialHQ(seat,true),true);
        }

        internal static RidgeHomestead Survey(RidgeMap map,int seat,int pad,RidgeConfig config,int x,int y,
            int heading,int hq,bool paired=false)
        {
            RidgeMap? land=null;
            if(!SeatId.TryCreate(seat,paired ? RidgeCapacity.PairedSeats : RidgeCapacity.Participants,out var owner) ||
                !PadId.TryHome(map,pad,out var district))
                return new RidgeHomestead(default,"Unknown starting district.");
            return SurveyAt(map,owner,district,config,x,y,heading,hq,paired,ref land);
        }

        // One immutable rehearsal ground belongs to a single host search.
        // Every pose still needs its own footprint, doors, crew and service.
        internal static RidgeHomestead Proposal(RidgeMap map,SeatId owner,RidgeStart start,RidgeConfig rules,
            bool paired,Side side,ref RidgeMap? ground)
        {
            if(!PadId.TryHome(map,start.Pad,out var district))
                return new RidgeHomestead(default,"Unknown starting district.");
            int seat=owner.Index;
            if(CampusReport.Enabled(paired,rules))
            {
                var equipment=new List<RidgeSite>();
                if(!Support(equipment,map,seat,start.Pad,side,rules))
                    return new RidgeHomestead(default,"Missing required starting works.");
                // The equipment and doors depend on the actual district
                // and faction. Never share this ground with another option.
                map=map.WithSites(Array.Empty<RidgeSite>(),equipment);
                ground=null;
            }
            var home=SurveyAt(map,owner,district,rules,start.X,start.Y,start.Heading,
                InitialHQ(seat,paired),paired,ref ground);
            TrialProbe(seat,start.X,start.Y,home.Allowed);
            return home;
        }

        internal static bool Support(List<RidgeSite> equipment,RidgeMap field,int seat,int pad,Side side,RidgeConfig rules)
        {
            if(!CampusReport.TryOpening(field,pad,side,rules,out var report)) return false;
            RidgeSiting.AddEquipment(equipment,field,seat,side,report,pad);
            return true;
        }

        static partial void ColdGround(ref RidgeMap? land);
        static partial void GroundProbe(RidgeMap source,RidgeMap ground);
        static partial void MusterProbe(Hull role,ref int flank,ref int berth);
        static partial void CrewProbe();
        static partial void TrialProbe(int seat,int x,int y,bool accepted);
        static partial void FieldProbe(RidgeMap land,RidgeMap field);

        private static RidgeMap EmptyGround(RidgeMap map)
        {
            var ground=map.DepositGround().WithSites(Array.Empty<RidgeSite>(),map.Supports);
            GroundProbe(map.Survey,ground);
            return ground;
        }

        private static RidgeHomestead SurveyAt(RidgeMap map,SeatId owner,PadId district,RidgeConfig config,int x,int y,
            int heading,int hq,bool paired,ref RidgeMap? land)
        {
            int seat=owner.Index,pad=district.Index;
            if(!DirectiveCodec.Bearing(heading) || !map.Contains(x,y))
                return new RidgeHomestead(default,"Choose a position and facing on the map.");
            var site=new RidgeSite(hq,seat,Hull.Base,x,y,heading,map.Scale);
            if(!map.FreePlacement) return new RidgeHomestead(site,"Choose a position on the deployment map.");
            if(!map.InHomeland(pad,x,y))
                return new RidgeHomestead(site,"Choose connected ground in your starting district.");
            // Tick zero is a private rehearsal. Never test against the old
            // HQ, an unseen actor, or previously explored seat geometry.
            ColdGround(ref land);
            land??=EmptyGround(map);
            if(!land.Fits(site))
                return new RidgeHomestead(site,"The HQ needs open ground with a supported grade.");
            var field=land.WithSites(new[]{site},land.Supports);
            FieldProbe(land,field);
            return Deploy(field,site,pad,config,paired);
        }

        // Swept worker route in millimetres. Use the same direct path or
        // detour for admission and for comparing occupied starting sites.
        private static double WorkerRoute(RidgeMap field,(int X,int Y) a,(int X,int Y) b)
        {
            if(RidgeConvoy.Clear(field,Hull.Worker,a.X,a.Y,b.X,b.Y))
                return Battlefield.Length((double)b.X-a.X,(double)b.Y-a.Y);
            var leg=Duel.FieldRoute(a.X,a.Y,b.X,b.Y,field);
            return leg==null ? double.PositiveInfinity : RidgeStanding.RouteLength(a.X,a.Y,leg);
        }

        // A working trip for the first worker cannot hide a crew stranded
        // on the other side of a cutting or a second HQ.
        private static bool CrewCanJoin(RidgeMap field,RidgeConfig config,(int X,int Y)[] crew,(int X,int Y) pickup)
        {
            for(int i=1;i<=config.StartingWorkers;i++)
                if(double.IsInfinity(WorkerRoute(field,crew[i],pickup))) return false;
            return true;
        }

        // Tick-zero workers have no prior orders. Use their actual target
        // claims, the nearest unclaimed pickup in RidgeLane order, and the
        // receiving faces tried by TryReceiver. A direct sweep is sufficient
        // on clear ground. Corners and grades use the normal worker planner.
        internal static bool WorkingLane(RidgeMap field,RidgeSite site,int node,RidgeConfig config,
            (int X,int Y)[] crew,out (int X,int Y) pickup,out (int X,int Y) receiver) =>
            FirstTrip(field,site,node,config,crew,out pickup,out receiver,out _)<double.PositiveInfinity;

        // Keep the real occupied trip on the accepted proposal. A rival's
        // footprint can change which worker, pickup or receiving face wins.
        internal RidgeHomestead? OccupiedService(RidgeMap field,int node,RidgeConfig config)
        {
            double haul=FirstTrip(field,Site,node,config,Crew,out var pickup,out var receiver,out int hauler);
            if(double.IsInfinity(haul)) return null;
            return hauler==Hauler && pickup==Pickup && receiver==Receiver && haul==Haul ? this :
                new RidgeHomestead(Site,Crew,pickup,receiver,haul,hauler);
        }

        private static double FirstTrip(RidgeMap field,RidgeSite site,int node,RidgeConfig config,
            (int X,int Y)[] crew,out (int X,int Y) pickup,out (int X,int Y) receiver,out int hauler)
        {
            pickup=receiver=default;
            hauler=0;
            double trip=double.PositiveInfinity;
            if((uint)node>=field.DrySites || !field.FreePlacement || site.Kind!=Hull.Base ||
                !field.Active(config,node)) return double.PositiveInfinity;
            if(!field.TrySite(node,out var source)) return double.PositiveInfinity;
            if(source.Type!=0 || field.OpeningStock(config,node)<=0) return double.PositiveInfinity;
            bool present=false;
            foreach(var body in field.Structures)
                if(body.SameOccupancy(site)) { present=true; break; }
            if(!present) return double.PositiveInfinity;
            for(int hand=1;hand<=config.StartingWorkers;hand++)
            {
                bool Available((int X,int Y) point)
                {
                    if(field.Blocked(point.X,point.Y)) return false;
                    for(int i=0;i<crew.Length;i++)
                        if(i!=hand && Included(config,i) && Duel.TargetOverlap(Hull.Worker,point.X,point.Y,
                            Role(i),crew[i].X,crew[i].Y,field.Scale)) return false;
                    return true;
                }
                int slot=-1;
                long best=long.MaxValue;
                (int X,int Y) load=default;
                for(int i=0;i<SlotCount;i++)
                {
                    var p=field.OpeningPickup(node,i);
                    long dx=p.X-crew[hand].X,dy=p.Y-crew[hand].Y,cost=dx*dx+dy*dy;
                    // RidgeLane checks the worker sweep before ranking.
                    // A blocked near slot must leave the other lanes open.
                    if(cost>=best || !Available(p) || !RidgeConvoy.Fits(field,Hull.Worker,p.X,p.Y)) continue;
                    slot=i; best=cost; load=p;
                }
                if(slot<0) continue;
                double outwards=WorkerRoute(field,crew[hand],load);
                if(outwards>=trip) continue;
                bool north=site.ToLocal(load.X,load.Y).Y<0;
                slot=Duel.ReceivingLane(site,load,north,slot);
                double shortest=double.PositiveInfinity;
                (int X,int Y) drop=default;
                for(int i=0;i<2*SlotCount+RidgeSite.Faces;i++)
                {
                    if(i==2*SlotCount && !double.IsInfinity(shortest)) break;
                    var p=i<2*SlotCount ? site.Delivery((slot+i/2)%SlotCount,(i&1)==0 ? north : !north)
                        : site.Approach(i-2*SlotCount);
                    if(!Available(p) || !field.Visible(p.X,p.Y,site.X,site.Y) ||
                        !RidgeConvoy.Fits(field,Hull.Worker,p.X,p.Y)) continue;
                    double loaded=WorkerRoute(field,load,p);
                    if(loaded>=shortest) continue;
                    shortest=loaded;
                    drop=p;
                    if(i==0) break;
                }
                if(outwards+shortest>=trip || !CrewCanJoin(field,config,crew,load)) continue;
                trip=outwards+shortest;
                hauler=hand;
                pickup=load;
                receiver=drop;
            }
            return trip;
        }

        private static RidgeHomestead Deploy(RidgeMap field,RidgeSite site,int pad,RidgeConfig config,bool paired)
        {
            // A paired survey can open with Far Shore at either home.
            // Leave room for its anchored shop, including the travel wall.
            // This guides automatic muster only. Players can still park
            // here deliberately and must then clear the site to commission.
            RidgeSite? shop=null;
            if(CampusReport.Enabled(paired,config) && field.TryCampusForHome(pad,0,out var anchor))
            {
                shop=CampusReport.Proposed(site.Seat,Side.FarShore,anchor.X,anchor.Y,true,scale:field.Scale);
            }
            int node=HomeNode(pad);
            if(!field.TrySite(node,out var seam)) return new RidgeHomestead(site,"Survey the loading ground.");
            var centre=field.OpeningPickup(node,SlotCount/2);
            int dx=centre.X-seam.X,dy=centre.Y-seam.Y;
            double length=Math.Max(1,Math.Sqrt((double)dx*dx+(double)dy*dy));
            var crew=new (int X,int Y)[1+SlotCount+RidgeMap.GuardStartCount];
            bool Try(int i,(int X,int Y) p,bool assembled=false)
            {
                CrewProbe();
                if(!field.InHomeland(pad,p.X,p.Y) ||
                    shop is RidgeSite lot && Duel.BlocksFoundation(lot,Side.FarShore,Role(i),p.X,p.Y,0) ||
                    !RidgeConvoy.Fits(field,Role(i),p.X,p.Y))
                    return false;
                int count=assembled ? crew.Length : i;
                for(int j=0;j<count;++j)
                {
                    if(i==j || !Included(config,j)) continue;
                    long a=(long)p.X-crew[j].X,b=(long)p.Y-crew[j].Y,gap=field.Scale.Gap(Role(i),Role(j));
                    if(a*a+b*b<gap*gap) return false;
                }
                // An empty berth can be cut off behind the HQ. On automatic
                // muster, check the approach before committing a worker to it.
                // The occupied trip still validates the actual load and return.
                if(!assembled && Role(i)==Hull.Worker &&
                    double.IsInfinity(WorkerRoute(field,p,centre))) return false;
                crew[i]=p;
                return true;
            }
            // For the same role, a failed berth stays blocked and a chosen
            // berth is now occupied. Only the role changes the clearance.
            int flank=0,berth=0;
            Hull role=Hull.Lead;
            for(int i=0;i<crew.Length;i++)
            {
                if(!Included(config,i)) continue;
                if(Role(i)!=role) { role=Role(i); flank=berth=0; }
                MusterProbe(role,ref flank,ref berth);
                bool found=false;
                if(i>0 && i<=SlotCount)
                {
                    var q=field.OpeningPickup(node,i-1);
                    // A sideways HQ can approach the end of the row. Muster
                    // at its own receiving frontage instead of stacking a
                    // second crew on the original founder's starting line.
                    if(!paired && site.Heading%RidgeHeading.HalfTurn==RidgeHeading.QuarterTurn)
                    {
                        bool north=site.ToLocal(centre.X,centre.Y).Y<0;
                        int run=site.LocalHalfY+site.ServiceOffset+2*Clearance;
                        found=Try(i,site.ToWorld(RidgeMap.Lane(i-1,north),north ? -run : run));
                    }
                    // Stand out from the actual pickup face. Distant crews
                    // muster with the chosen HQ instead of the old deposit.
                    if(Math.Abs((long)site.X-q.X)<Radius && Math.Abs((long)site.Y-q.Y)<Radius)
                    {
                        var face=site.ToLocal(q.X,q.Y).Y<0;
                        // Keep the nearest unloading face free of the other
                        // workers' initial claims. With an offset deposit,
                        // a worker opposite its own lane can block a neighbour.
                        for(int run=2*Clearance;run>=0 && !found;run-=Clearance)
                        {
                            int x=q.X+(int)Math.Round(dx*run/length),y=q.Y+(int)Math.Round(dy*run/length);
                            bool clear=true;
                            for(int lane=0;lane<SlotCount;lane++)
                            {
                                var door=site.Delivery(lane,face);
                                if(Duel.TargetOverlap(role,x,y,Hull.Worker,door.X,door.Y,field.Scale))
                                { clear=false; break; }
                            }
                            if(clear) found=Try(i,(x,y));
                        }
                    }
                }
                // Put the suggested watch along the flanks first. Front and
                // back remain available, including for deliberate blockades.
                if(role!=Hull.Worker)
                    for(;!found && flank<BerthCount;flank++)
                        if(flank%4<2) found=Try(i,site.Muster(flank));
                for(;!found && berth<BerthCount;berth++)
                    if(role==Hull.Worker || berth%4>=2) found=Try(i,site.Muster(berth));
                // A constrained frontage can still admit a nearby stand
                // in its own district. Do not seed a distant island.
                int step=field.Scale.Gap(Hull.Patrol,Hull.Patrol);
                for(int ring=1;!found && ring*step<=Math.Max(site.HalfX,site.HalfY)+Radius;ring++)
                    for(int k=-ring;!found && k<ring;k++)
                    {
                        int a=step*ring,b=step*k;
                        found=Try(i,(site.X+a,site.Y+b)) || Try(i,(site.X-b,site.Y+a)) ||
                              Try(i,(site.X-a,site.Y-b)) || Try(i,(site.X+b,site.Y-a));
                    }
                if(!found) return new RidgeHomestead(site,"No ground for the starting crew.");
            }
            double haul=FirstTrip(field,site,node,config,crew,out var pickup,out var receiver,out int hauler);
            if(!double.IsInfinity(haul)) return new RidgeHomestead(site,crew,pickup,receiver,haul,hauler);
            // A nearest pickup can be stranded even with another working
            // slot on the same seam. Move a founder to that actual stand,
            // never an outlying mine or an unassignable destination.
            for(int slot=0;slot<SlotCount;slot++)
            {
                var load=field.OpeningPickup(node,slot);
                if(!Try(1,load,assembled:true)) continue;
                haul=FirstTrip(field,site,node,config,crew,out pickup,out receiver,out hauler);
                if(!double.IsInfinity(haul)) return new RidgeHomestead(site,crew,pickup,receiver,haul,hauler);
            }
            return new RidgeHomestead(site,"A worker needs a route to the starting seam and back to an open HQ door.");
        }
    }

    public sealed partial class Duel
    {
        internal static int OpeningClearance(bool lead) => lead ? MixedGap : WalkerGap;

        private void SetupHomestead(int seat,RidgeHomestead plan)
        {
            // Both paired and roster founders use the same resolved draw.
            // Never rehearse a substitute after issuing any actor IDs.
            RidgeAdd(seat,RidgeHomestead.Role(0),plan.Crew[0]);
            var headquarters=RidgeAdd(seat,Hull.Base,(plan.Site.X,plan.Site.Y),heading:plan.Site.Heading);
            if(!layout.FreePlacement) headquarters.Pad=homePads[seat];
            for(int i=1;i<plan.Crew.Length;i++)
            {
                if(!RidgeHomestead.Included(Config,i)) AllocateId(seat);
                else RidgeAdd(seat,RidgeHomestead.Role(i),plan.Crew[i]);
            }
        }

        private bool ChooseCrew(int seat,int id,int x,int y)
        {
            if(!Participants.Paired || !RidgeHomestead.CanPlaceCrew(new RuleQuery(this,seat),homePads[seat],id,x,y)) return false;
            var actor=Find(id);
            if(actor==null || actor.Seat!=seat) return false;
            actor.X=actor.TargetX=x;
            actor.Y=actor.TargetY=y;
            return true;
        }

        private bool DeploymentConflict()
        {
            foreach(var west in units)
            {
                if(!InPlay(west.Seat)) continue;
                foreach(var east in units)
                {
                    if(east.Seat<=west.Seat || !InPlay(east.Seat)) continue;
                    // Neither private preview examines a rival's positions.
                    // Check hostile ranges symmetrically on simultaneous commit.
                    bool hostile=Hostile(west.Seat,east.Seat);
                    if(hostile && RidgeDeployment.InOpeningRange(Config,west.Kind,CombatBody(west),east.Kind,CombatBody(east)))
                        return true;
                    if(west.Kind==Hull.Base && east.Kind==Hull.Base)
                    {
                        if(SiteOf(west).Overlaps(SiteOf(east)) || hostile &&
                            !RidgeDeployment.Separated(layout,Config,west.MapX,west.MapY,east.MapX,east.MapY)) return true;
                        continue;
                    }
                    if(west.Kind==Hull.Base || east.Kind==Hull.Base)
                    {
                        var hq=west.Kind==Hull.Base ? west : east;
                        var other=hq==west ? east : west;
                        if(RidgeDeployment.BlocksStart(SiteOf(hq),sides[other.Seat],other.Kind,other.MapX,other.MapY,other.Heading)) return true;
                        continue;
                    }
                    long gap=Scale.Gap(west.Kind,east.Kind);
                    if(Distance2(west,east.X,east.Y)<gap*gap) return true;
                }
            }
            // An occupied footprint may invalidate an otherwise legal haul.
            // Expose only a joint conflict, never the other seat's position.
            if(layout.FreePlacement && Participants.Paired)
                for(int seat=0;seat<SeatCount;seat++)
                {
                    var home=Find(FoundingId(seat));
                    if(home==null || home.Kind!=Hull.Base || home.Seat!=seat) return true;
                    var crew=new (int X,int Y)[1+RidgeLayout.SlotCount+RidgeMap.GuardStartCount];
                    for(int i=0;i<crew.Length;i++)
                    {
                        if(!RidgeHomestead.Included(Config,i)) continue;
                        var actor=Find(RidgeHomestead.OpeningId(seat,i));
                        if(actor==null || actor.Seat!=seat || actor.Kind!=RidgeHomestead.Role(i)) return true;
                        crew[i]=(actor.MapX,actor.MapY);
                    }
                    if(!RidgeHomestead.WorkingLane(CurrentPassages,SiteOf(home),RidgeLayout.HomeNode(homePads[seat]),
                        Config,crew,out _,out _)) return true;
                }
            return false;
        }

        private bool ChooseHome(int seat,int x,int y,int heading)
        {
            if(!layout.FreePlacement || Tick!=0 || Winner>=0 || !Participants.Paired || !IsParticipantSeat(seat) || plans[seat]!=0)
                return false;
            var plan=RidgeHomestead.Survey(TravelFor(seat),seat,homePads[seat],Config,x,y,heading,
                RidgeHomestead.InitialHQ(seat,true),true);
            if(!plan.Allowed) return false;
            var hq=Find(plan.Site.Id);
            if(hq==null || hq.Seat!=seat || hq.Kind!=Hull.Base) return false;
            // Move existing actors as a single setup decision. IDs, weapons,
            // workforce settings, ore and opening funds all remain unchanged.
            hq.Heading=heading;
            hq.X=hq.TargetX=x;
            hq.Y=hq.TargetY=y;
            for(int i=0;i<plan.Crew.Length;i++)
            {
                if(!RidgeHomestead.Included(Config,i)) continue;
                var actor=Find(RidgeHomestead.OpeningId(seat,i))!;
                actor.X=actor.TargetX=plan.Crew[i].X;
                actor.Y=actor.TargetY=plan.Crew[i].Y;
            }
            return true;
        }
    }
}
