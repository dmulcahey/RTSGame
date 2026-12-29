#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // A seat keeps its surveyed seam when it chooses a different HQ or
    // heading. Rehearse the resulting work on that seat's ground alone.
    public sealed partial class RidgeHomestead
    {
        public const int Radius = 18000; // millimetres for nearby pickup and expanding placement search
        public readonly RidgeSite Site;
        public readonly (int X,int Y)[] Crew;
        public readonly string Reason;
        public bool Allowed => Reason.Length==0;
        public readonly (int X,int Y) Pickup, Receiver;

        private RidgeHomestead(RidgeSite site,string reason)
        {
            Site=site;
            Reason=reason;
            Crew=Array.Empty<(int,int)>();
        }
        private RidgeHomestead(RidgeSite site,(int X,int Y)[] crew,(int X,int Y) pickup,(int X,int Y) receiver)
        {
            Site=site;
            Crew=crew;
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
                InitialHQ(view.Seat,view.Paired),view.BankOf(view.Seat),view.Paired);

        public static bool CanPlaceCrew(DuelView view,int id,int x,int y) =>
            CanPlaceCrew(new RuleQuery(view),view.HomePad,id,x,y);

        internal static bool CanPlaceCrew(RuleQuery view,int basin,int id,int x,int y)
        {
            var field=view.Layout;
            if(!field.FreePlacement || view.Tick!=0 || view.Plan!=0 ||
                !field.Contains(x,y) || !field.InHomeland(view.BankOf(view.Seat),basin,x,y) ||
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
                if(c.Kind==Hull.Base) home=new RidgeSite(c,view.BankOf(c.Seat));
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
                WorkingLane(field,home.Value,HomeNode(basin),config,crew,out _,out _);
        }

        internal static RidgeHomestead Opening(RidgeMap field,int bank,int basin,RidgeConfig rules)
        {
            if((uint)bank>=RidgeMap.Banks || (uint)basin>=field.ActivePads) return new RidgeHomestead(default,"Unknown starting district.");
            var p=field.Pad(basin);
            RidgeMap? land=null;
            return SurveyAt(field,bank,basin,rules,p.X,p.Y,0,InitialHQ(bank,true),bank,true,ref land,out _);
        }

        // Suggested and manually chosen homes use the same service test.
        internal static RidgeHomestead Suggest(RidgeMap map,int seat,int basin,RidgeConfig config)
        {
            var home=Opening(map,seat,basin,config);
            if(!home.Allowed) throw new InvalidOperationException($"Starting basin {basin}. {home.Reason}");
            return home;
        }

        internal const int SearchReach=4*Radius; // mm from a public suggestion to a shared-district founder
        internal static RidgeHomestead? TryAssign(RidgeMap map,int seat,int basin,RidgeConfig config,
            Func<RidgeHomestead,bool> available,Func<RidgeSite,bool>? occupied,
            (int X,int Y,int Heading)[]? preferred=null,bool preferredOnly=false,
            Func<RidgeHomestead,int>? worstDeliveryTicks=null)
        {
            if((uint)basin>=map.ActivePads || Structure(basin)!=Hull.Base) return null;
            int bank=Owner(basin), id=InitialHQ(seat,false);
            var (x,y)=map.Pad(basin);
            // Share only the empty rehearsal ground for this search. Each
            // candidate still gets its own rotated HQ and crew occupancy.
            RidgeMap? land=null;
            RidgeHomestead? Try(int px,int py,int heading=0)
            {
                var candidate=SurveyAt(map,seat,basin,config,px,py,heading,id,bank,false,ref land,out var field,occupied);
                // One working lane does not prove that a worker mustered on
                // the other side of a cut can join it. Reuse the candidate's
                // exact ground only for otherwise viable host proposals.
                bool accepted=candidate.Allowed && available(candidate);
                for(int i=1;accepted && i<=config.StartingWorkers;i++)
                    accepted=WorkerRoute(field!,candidate.Crew[i],candidate.Pickup)<double.PositiveInfinity;
                TrialProbe(seat,px,py,accepted);
                return accepted ? candidate : null;
            }
            // Distinct founder positions supplied by the host use the
            // same private ground, footprint, workforce and lane checks.
            if(preferred!=null)
            {
                RidgeHomestead? best=null;
                int ticks=int.MaxValue;
                foreach(var point in preferred)
                {
                    var option=Try(point.X,point.Y,point.Heading);
                    if(option==null) continue;
                    if(worstDeliveryTicks==null) return option;
                    int cost=worstDeliveryTicks(option);
                    if(cost<ticks) { best=option; ticks=cost; }
                    // Compare both ends of the actual loading row with the
                    // nearest viable ordinary approach. Larger rings remain
                    // available when the first ring is obstructed.
                    if(point.Heading==0 && best!=null) break;
                }
                if(best!=null) return best;
            }
            // Give every district a chance before spending the full
            // fine search on a single unsuitable shared settlement.
            if(preferredOnly) return null;
            var plan=Try(x,y);
            if(plan!=null) return plan;
            // An assigned basin can already have a crew at its pickup.
            // Check distinct muster areas first, then the fine search.
            for(int delta=2*Radius;delta<=SearchReach;delta+=Radius)
            {
                plan=Try(x,y+delta) ?? Try(x,y-delta) ?? Try(x+delta,y) ?? Try(x-delta,y);
                if(plan!=null) return plan;
            }
            for(int ring=1;ring<=SearchReach/Clearance;ring++)
            for(int k=-ring;k<=ring;k++)
            {
                int dx=k*Clearance;
                int dy=(ring-Math.Abs(k))*Clearance;
                plan=Try(x+dx,y+dy);
                if(plan!=null) return plan;
                if(dy==0) continue;
                plan=Try(x+dx,y-dy);
                if(plan!=null) return plan;
            }
            return null;
        }

        internal static RidgeHomestead Survey(RidgeMap map,int seat,int basin,RidgeConfig config,int x,int y,
            int heading,int hq,int bank,bool paired=false)
        {
            RidgeMap? land=null;
            return SurveyAt(map,seat,basin,config,x,y,heading,hq,bank,paired,ref land,out _);
        }

        static partial void ColdGround(ref RidgeMap? land);
        static partial void GroundProbe(RidgeMap source,RidgeMap ground);
        static partial void MusterProbe(Hull role,ref int flank,ref int berth);
        static partial void CrewProbe();
        static partial void TrialProbe(int seat,int x,int y,bool accepted);
        static partial void OverlapProbe();
        static partial void FieldProbe(RidgeMap land,RidgeMap field);

        private static RidgeMap EmptyGround(RidgeMap map)
        {
            var ground=map.Survey.WithSites(Array.Empty<RidgeSite>(),map.Supports);
            GroundProbe(map.Survey,ground);
            return ground;
        }

        private static RidgeHomestead SurveyAt(RidgeMap map,int seat,int basin,RidgeConfig config,int x,int y,
            int heading,int hq,int bank,bool paired,ref RidgeMap? land,out RidgeMap? field,
            Func<RidgeSite,bool>? occupied=null)
        {
            field=null;
            if((uint)bank>=RidgeMap.Banks || (uint)basin>=map.ActivePads || Owner(basin)!=bank || Structure(basin)!=Hull.Base)
                return new RidgeHomestead(default,"Unknown starting district.");
            if(!DirectiveCodec.Bearing(heading) || !map.Contains(x,y))
                return new RidgeHomestead(default,"Choose a position and facing on the map.");
            var site=new RidgeSite(hq,seat,Hull.Base,x,y,heading,map.Scale,bank:bank);
            if(!map.FreePlacement) return new RidgeHomestead(site,"Choose a position on the deployment map.");
            if(!map.InHomeland(bank,basin,x,y))
                return new RidgeHomestead(site,"Choose connected ground in your starting district.");
            // Tick zero is a private rehearsal. Never test against the old
            // HQ, an unseen actor, or previously explored seat geometry.
            ColdGround(ref land);
            land??=EmptyGround(map);
            if(!land.Fits(site))
                return new RidgeHomestead(site,"The HQ needs open ground with a supported grade.");
            if(occupied!=null)
            {
                OverlapProbe();
                if(occupied(site)) return new RidgeHomestead(site,"The starting footprints overlap.");
            }
            field=land.WithSites(new[]{site},land.Supports);
            FieldProbe(land,field);
            return Deploy(field,site,basin,config,paired);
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

        // Tick-zero workers have no prior orders. Use their actual target
        // claims, the nearest unclaimed pickup in RidgeLane order, and the
        // receiving faces tried by TryReceiver. A direct sweep is sufficient
        // on clear ground. Corners and grades use the normal worker planner.
        internal static bool WorkingLane(RidgeMap field,RidgeSite site,int node,RidgeConfig config,
            (int X,int Y)[] crew,out (int X,int Y) pickup,out (int X,int Y) receiver) =>
            FirstTrip(field,site,node,config,crew,out pickup,out receiver)<double.PositiveInfinity;

        internal static double FirstTrip(RidgeMap field,RidgeSite site,int node,RidgeConfig config,
            (int X,int Y)[] crew,out (int X,int Y) pickup,out (int X,int Y) receiver)
        {
            pickup=receiver=default;
            if((uint)node>=field.DrySites || !field.FreePlacement || site.Kind!=Hull.Base ||
                !field.Active(config,node)) return double.PositiveInfinity;
            var source=field.Site(node);
            if(source.Type!=0 || source.Seat!=site.Bank || RidgeMap.HomeStock(config,source.Seat)<=0) return double.PositiveInfinity;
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
                    if(cost>=best || !Available(p)) continue;
                    slot=i; best=cost; load=p;
                }
                if(slot<0 || !RidgeConvoy.Fits(field,Hull.Worker,load.X,load.Y)) continue;
                double outwards=WorkerRoute(field,crew[hand],load);
                if(double.IsInfinity(outwards)) continue;
                bool north=site.ToLocal(load.X,load.Y).Y<0;
                slot=Duel.ReceivingLane(site,load,north,slot);
                double shortest=double.PositiveInfinity;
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
                    pickup=load;
                    receiver=p;
                    if(i==0) break;
                }
                if(!double.IsInfinity(shortest)) return outwards+shortest;
            }
            return double.PositiveInfinity;
        }

        private static RidgeHomestead Deploy(RidgeMap field,RidgeSite site,int basin,RidgeConfig config,bool paired)
        {
            // The paired survey can open with Far Shore on either bank.
            // Leave room for its anchored shop, including the travel wall.
            // This guides automatic muster only. Players can still park
            // here deliberately and must then clear the site to commission.
            RidgeSite? shop=null;
            if(CampusReport.Enabled(paired,config))
            {
                var anchor=field.Campus(site.Bank,0);
                shop=CampusReport.Proposed(site.Seat,Side.FarShore,anchor.X,anchor.Y,true,scale:field.Scale);
            }
            int node=HomeNode(basin);
            var seam=field.Site(node);
            var centre=field.OpeningPickup(node,SlotCount/2);
            int dx=centre.X-seam.X,dy=centre.Y-seam.Y;
            double length=Math.Max(1,Math.Sqrt((double)dx*dx+(double)dy*dy));
            var crew=new (int X,int Y)[1+SlotCount+RidgeMap.GuardStartCount];
            bool Try(int i,(int X,int Y) p,bool assembled=false)
            {
                CrewProbe();
                if(!field.InHomeland(site.Bank,basin,p.X,p.Y) ||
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
                        found=Try(i,site.ToWorld(RidgeMap.Lane(site.Bank,i-1,north),north ? -run : run));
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
            if(WorkingLane(field,site,node,config,crew,out var pickup,out var receiver))
                return new RidgeHomestead(site,crew,pickup,receiver);
            // A nearest pickup can be stranded even with another working
            // slot on the same seam. Move a founder to that actual stand,
            // never an outlying mine or an unassignable destination.
            for(int slot=0;slot<SlotCount;slot++)
            {
                var load=field.OpeningPickup(node,slot);
                var door=site.Nearest(load.X,load.Y);
                long a=load.X-door.X,b=load.Y-door.Y;
                if(a*a+b*b>(long)Radius*Radius || !Try(1,load,assembled:true)) continue;
                if(WorkingLane(field,site,node,config,crew,out pickup,out receiver))
                    return new RidgeHomestead(site,crew,pickup,receiver);
            }
            return new RidgeHomestead(site,"A worker needs a route to the starting seam and back to an open HQ door.");
        }
    }

    public sealed partial class Duel
    {
        internal static int OpeningClearance(bool lead) => lead ? MixedGap : WalkerGap;

        private void SetupHomestead(int seat)
        {
            // StartWorks has seated this faction's campus. Rehearse on the
            // same private supports as manual placement, before either HQ
            // or an opponent's equipment may enter the seat's travel map.
            siteBuffer.Clear();
            var plan=Deployment?.Home(seat) ??
                RidgeHomestead.Suggest(WithObservedSites(layout,seat),seat,homePads[seat],Config);
            RidgeAdd(seat,RidgeHomestead.Role(0),plan.Crew[0]);
            RidgeAdd(seat,Hull.Base,(plan.Site.X,plan.Site.Y),heading:plan.Site.Heading);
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
            if(!layout.FreePlacement || Tick!=0 || Winner>=0 || !Participants.Paired || !Player(seat) || plans[seat]!=0)
                return false;
            var plan=RidgeHomestead.Survey(TravelFor(seat),seat,homePads[seat],Config,x,y,heading,
                RidgeHomestead.InitialHQ(seat,true),BankOf(seat),true);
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
