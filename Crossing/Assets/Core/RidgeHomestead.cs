#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // The drawn basin determines the starting seam, independently of the
    // chosen base. Older recordings used a ring around that seam.
    public sealed partial class RidgeHomestead
    {
        public const int Radius = 18000; // millimetres from the starting seam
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
            Survey(view.Layout,view.Seat,view.HomePad,view.Config,x,y,heading,InitialHQ(view.Seat,view.Paired),view.BankOf(view.Seat));

        public static bool CanPlaceCrew(DuelView view,int id,int x,int y) =>
            CanPlaceCrew(new RuleQuery(view),id,x,y);

        internal static bool CanPlaceCrew(RuleQuery view,int id,int x,int y)
        {
            var field=view.Layout;
            if(!field.WorldScale || !field.FreePlacement || view.Tick!=0 || view.Plan!=0 ||
                !field.Contains(x,y) || field.Blocked(x,y)) return false;
            var own=view.Contact(id);
            if(own==null || own.Seat!=view.Seat || own.Health<=0 || !RidgeStats.Mobile(own.Kind) ||
                RidgeStats.Marine(own.Kind) || !RidgeConvoy.Fits(field,own.Kind,x,y)) return false;
            foreach(var c in view.OwnContacts)
            {
                if(c.Id==id || c.Seat!=view.Seat || !RidgeStats.Mobile(c.Kind)) continue;
                long dx=(long)x-c.X,dy=(long)y-c.Y,gap=view.Layout.Scale.Gap(own.Kind,c.Kind);
                if(dx*dx+dy*dy<gap*gap) return false;
            }
            return true;
        }

        // The normal opening lines up pickup and unload faces with room for
        // two traffic lanes. It is a recommendation, never a snap target.
        internal static RidgeHomestead Suggest(RidgeMap map,int seat,int basin,RidgeConfig config,
            Func<RidgeHomestead,bool>? available=null,Func<RidgeSite,bool>? occupied=null,Duel? game=null)
        {
            int bank=Owner(basin), id=InitialHQ(seat,available==null);
            var pickup=map.PickupAt(HomeNode(basin),SlotCount/2);
            var face=new RidgeSite(map.WorldScale,id,seat,Hull.Base,0,0,scale:map.Scale,bank:bank)
                .Delivery(SlotCount/2,false);
            int x=pickup.X-face.X, y=pickup.Y-face.Y-4*Clearance;
            // Share only the empty rehearsal ground for this search. Each
            // candidate still gets its own rotated HQ and crew occupancy.
            RidgeMap? land=null;
            RidgeHomestead? Try(int px,int py)
            {
                if(available!=null && RidgeBridgePermit.BankOf(px)!=bank) return null;
                var candidate=SurveyAt(map,seat,basin,config,px,py,0,id,bank,game,ref land,occupied);
                bool accepted=candidate.Allowed && (available==null || available(candidate));
                TrialProbe(seat,px,py,accepted);
                return accepted ? candidate : null;
            }
            var plan=Try(x,y);
            if(plan!=null) return plan;
            // An assigned basin can already have a crew at its pickup.
            // Check distinct muster areas first, then the fine search.
            int reach=map.WorldScale ? 4*Radius : Radius;
            if(available!=null)
                for(int delta=2*Radius;delta<=reach;delta+=Radius)
                {
                    plan=Try(x,y+delta) ?? Try(x,y-delta) ?? Try(x+delta,y) ?? Try(x-delta,y);
                    if(plan!=null) return plan;
                }
            // Paired private suggestions keep their original tie order.
            for(int ring=1;ring<=reach/Clearance;ring++)
            for(int k=-ring;k<=ring;k++)
            {
                int dx=(bank==0 ? 1 : -1)*k*Clearance;
                int dy=(ring-Math.Abs(k))*Clearance;
                plan=Try(x+dx,y+dy);
                if(plan!=null) return plan;
                if(dy==0) continue;
                plan=Try(x+dx,y-dy);
                if(plan!=null) return plan;
            }
            throw new InvalidOperationException($"No accessible headquarters site for participant {seat} in basin {basin}.");
        }

        internal static RidgeHomestead Survey(RidgeMap map,int seat,int basin,RidgeConfig config,int x,int y,int heading=0,int? hq=null,int? bank=null,Duel? game=null)
        {
            RidgeMap? land=null;
            return SurveyAt(map,seat,basin,config,x,y,heading,hq,bank,game,ref land);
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
            var ground=map.Survey.WithSites(Array.Empty<RidgeSite>(),map.WorldScale ? map.Supports : null);
            GroundProbe(map.Survey,ground);
            return ground;
        }

        private static RidgeHomestead SurveyAt(RidgeMap map,int seat,int basin,RidgeConfig config,int x,int y,
            int heading,int? hq,int? bank,Duel? game,ref RidgeMap? land,Func<RidgeSite,bool>? occupied=null)
        {
            if(!DirectiveCodec.Bearing(heading) || !map.WorldScale && heading!=0 || !map.Contains(x,y))
                return new RidgeHomestead(default,"Choose a position and facing on the map.");
            var site=new RidgeSite(map.WorldScale,hq??InitialHQ(seat,true),seat,Hull.Base,x,y,heading,map.Scale,bank:bank);
            int node=HomeNode(basin);
            var ore=map.Site(node);
            long dx=(long)x-ore.X,dy=(long)y-ore.Y;
            if(!map.FreePlacement || !map.WorldScale && (Math.Abs(dx)>Radius || Math.Abs(dy)>Radius ||
                dx*dx+dy*dy>(long)Radius*Radius))
                return new RidgeHomestead(site,"Keep the HQ centre inside the starting ring.");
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
            var field=land.WithSites(new[]{site},map.WorldScale ? land.Supports : null);
            FieldProbe(land,field);
            if(map.WorldScale) return Deploy(field,site,node,config);
            if(!Service(game,field,site,node,out var pickup,out var receiver,out var exit))
                return new RidgeHomestead(site,"Leave a route from the alloy to the HQ and an open exit.");

            var crew=new (int X,int Y)[1+SlotCount+RidgeMap.GuardStartCount];
            // Start each hauler in its own approach lane where possible.
            // If the player built across one lane, use the clear muster area.
            for(int i=1;i<crew.Length;i++)
            {
                if(!Included(config,i)) continue;
                if(i>SlotCount)
                {
                    crew[i]=field.GuardStart(seat,i-SlotCount-1);
                    if(ClearFor(i,crew[i],false)) continue;
                }
                else
                {
                    var load=field.PickupAt(node,i-1);
                    crew[i]=(load.X,load.Y-2*Clearance);
                    if(ClearFor(i,crew[i],true)) continue;
                }
                if(!Muster(i)) return new RidgeHomestead(site,"Leave room for the opening crews.");
            }
            if(!Muster(0)) return new RidgeHomestead(site,"Leave room for the lead unit.");
            return new RidgeHomestead(site,crew,pickup,receiver);

            bool Muster(int i)
            {
                for(int at=0;at<BerthCount;at++)
                {
                    var p=site.Muster(at);
                    if(!ClearFor(i,p,true)) continue;
                    crew[i]=p;
                    return true;
                }
                return false;
            }
            bool ClearFor(int i,(int X,int Y) point,bool local)
            {
                if(field.Blocked(point.X,point.Y)) return false;
                int gap=Duel.OpeningClearance(i==0);
                bool Near((int X,int Y) other)
                {
                    long a=point.X-other.X,b=point.Y-other.Y;
                    return a*a+b*b<(long)gap*gap;
                }
                for(int j=1;j<(i==0 ? crew.Length : i);j++)
                    if(Included(config,j) && Near(crew[j])) return false;
                if(!local) return true; // certified forward patrol deployment
                if(Near(pickup) || Near(receiver) || Near(exit)) return false;
                return Accessible(game,field,point,pickup);
            }
        }

        // A suggestion spends no resources and makes no claim on the road.
        // An unworkable route is a choice. Only bodies must physically fit.
        private static RidgeHomestead Deploy(RidgeMap field,RidgeSite site,int node,RidgeConfig config)
        {
            var pickup=field.PickupAt(node,SlotCount/2);
            var receiver=site.Delivery(SlotCount/2,false);
            var crew=new (int X,int Y)[1+SlotCount+RidgeMap.GuardStartCount];
            bool Try(int i,(int X,int Y) p)
            {
                CrewProbe();
                if(!RidgeConvoy.Fits(field,Role(i),p.X,p.Y)) return false;
                for(int j=0;j<i;++j)
                {
                    if(!Included(config,j)) continue;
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
                    var q=field.PickupAt(node,i-1);
                    // Keep the familiar efficient start near the suggested
                    // base. For a remote deployment move the crew with it.
                    if(Math.Abs((long)site.X-q.X)<Radius && Math.Abs((long)site.Y-q.Y)<Radius)
                        found=Try(i,(q.X,q.Y-2*Clearance));
                }
                // Put the suggested watch along the flanks first. Front and
                // back remain available, including for deliberate blockades.
                if(role!=Hull.Worker)
                    for(;!found && flank<BerthCount;flank++)
                        if(flank%4<2) found=Try(i,site.Muster(flank));
                for(;!found && berth<BerthCount;berth++)
                    if(role==Hull.Worker || berth%4>=2) found=Try(i,site.Muster(berth));
                // A cliff or a small island can enclose a base. Find a valid
                // nearby spot on available land without requiring a path home.
                int step=field.Scale.Gap(Hull.Patrol,Hull.Patrol);
                for(int ring=1;!found && ring<=Math.Max(field.Margin*2,field.Bottom-field.Top)/step+1;ring++)
                    for(int k=-ring;!found && k<ring;k++)
                    {
                        int a=step*ring,b=step*k;
                        found=Try(i,(site.X+a,site.Y+b)) || Try(i,(site.X-b,site.Y+a)) ||
                              Try(i,(site.X-a,site.Y-b)) || Try(i,(site.X+b,site.Y-a));
                    }
                if(!found) return new RidgeHomestead(site,"No ground for the starting crew.");
            }
            return new RidgeHomestead(site,crew,pickup,receiver);
        }

        private static bool Accessible(Duel? game,RidgeMap field,(int X,int Y) a,(int X,int Y) b) =>
            field.Clear(a.X,a.Y,b.X,b.Y) || Duel.FieldRoute(a.X,a.Y,b.X,b.Y,field,game:game)!=null;

        // Use real producer contacts, including the opposite face when a
        // wall or cliff closes the nearest side. A single working lane is
        // enough. No connectivity requirement applies to future buildings.
        private static bool Service(Duel? game,RidgeMap field,RidgeSite site,int node,
            out (int X,int Y) pickup,out (int X,int Y) receiver,out (int X,int Y) exit)
        {
            pickup=receiver=exit=default;
            bool found=false;
            for(int step=0;step<SlotCount && !found;step++)
            {
                int i=(SlotCount/2+step)%SlotCount;
                pickup=field.PickupAt(node,i);
                if(field.Blocked(pickup.X,pickup.Y)) continue;
                for(int n=0;n<SlotCount*2+RidgeSite.Faces;n++)
                {
                    receiver=n<SlotCount*2 ? site.Delivery((i+n/2)%SlotCount,n%2==1) : site.Approach(n-SlotCount*2);
                    if(field.Blocked(receiver.X,receiver.Y) || !field.Visible(receiver.X,receiver.Y,site.X,site.Y) ||
                        !Accessible(game,field,pickup,receiver)) continue;
                    found=true;
                    break;
                }
            }
            if(!found) return false;
            // The receiving point often doubles as an exit. Avoid a
            // route search around the HQ on every pointer movement.
            for(int pass=0;pass<2;pass++)
            for(int i=0;i<RidgeSite.ExitCount;i++)
            {
                exit=site.Exit(i);
                if(field.Blocked(exit.X,exit.Y)) continue;
                if(pass==0 ? field.Clear(exit.X,exit.Y,receiver.X,receiver.Y)
                    : Accessible(game,field,exit,receiver)) return true;
            }
            return false;
        }
    }

    public sealed partial class Duel
    {
        internal static int OpeningClearance(bool lead) => lead ? MixedGap : WalkerGap;

        private void SetupHomestead(int seat)
        {
            var plan=Deployment?.Home(seat) ?? RidgeHomestead.Suggest(layout,seat,homePads[seat],Config,game:this);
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
            if(!Participants.Paired || !RidgeHomestead.CanPlaceCrew(new RuleQuery(this,seat),id,x,y)) return false;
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
                    if(west.Kind==Hull.Base && east.Kind==Hull.Base)
                    {
                        if(SiteOf(west).Overlaps(SiteOf(east))) return true;
                        continue;
                    }
                    if(west.Kind==Hull.Base || east.Kind==Hull.Base)
                    {
                        var hq=west.Kind==Hull.Base ? west : east;
                        var other=hq==west ? east : west;
                        if(IndustryOverlap(SiteOf(hq),sides[other.Seat],other.Kind,other.MapX,other.MapY,other.Heading)) return true;
                        continue;
                    }
                    long gap=Scale.Gap(west.Kind,east.Kind);
                    if(Distance2(west,east.X,east.Y)<gap*gap) return true;
                }
            }
            return false;
        }

        private bool ChooseHome(int seat,int x,int y,int heading)
        {
            if(!layout.FreePlacement || Tick!=0 || Winner>=0 || !Participants.Paired || !Player(seat) || plans[seat]!=0)
                return false;
            var plan=RidgeHomestead.Survey(layout.WorldScale ? TravelFor(seat) : layout,seat,homePads[seat],Config,x,y,heading,game:this);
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
