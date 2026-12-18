#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // A basin grants one protected ore entitlement. Only the opening HQ is
    // limited to this rear area. Ordinary construction uses the whole field.
    public sealed class RidgeHomestead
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
        private static int HeadquartersId(int seat) => OpeningId(seat,0)+RidgeMap.Players;
        public static int OpeningId(int seat,int index) =>
            seat+1+(index==0 ? 0 : index+1)*RidgeMap.Players;
        public static Contact? FoundingHQ(DuelView view,int seat)
        {
            foreach(var actor in view.Units)
                if(actor.Id==HeadquartersId(seat) && actor.Seat==seat && actor.Kind==Hull.Base && actor.Health>0)
                    return actor;
            return null;
        }
        internal static bool Included(RidgeConfig config,int index) =>
            index<=SlotCount ? index<=config.StartingWorkers : index-SlotCount<=config.StartingGuards;

        public static RidgeHomestead Survey(DuelView view,int x,int y) =>
            Survey(view.Layout,view.Seat,view.HomePad,view.Config,x,y);

        // The normal opening lines up pickup and unload faces with room for
        // two traffic lanes. It is a recommendation, never a snap target.
        internal static RidgeHomestead Suggest(RidgeMap map,int seat,int basin,RidgeConfig config)
        {
            var pickup=map.PickupAt(HomeNode(basin),SlotCount/2);
            var face=new RidgeSite(HeadquartersId(seat),seat,Hull.Base,0,0).Delivery(SlotCount/2,false);
            int x=pickup.X-face.X, y=pickup.Y-face.Y-4*Clearance;
            var plan=Survey(map,seat,basin,config,x,y);
            if(plan.Allowed) return plan;
            // Try nearby ground, symmetrically for either bank. No inspected
            // rival start or retry of the survey can affect the recommendation.
            for(int ring=1;ring<=Radius/Clearance;ring++)
            for(int k=-ring;k<=ring;k++)
            {
                int dx=(seat==0 ? 1 : -1)*k*Clearance;
                int dy=(ring-Math.Abs(k))*Clearance;
                plan=Survey(map,seat,basin,config,x+dx,y+dy);
                if(plan.Allowed) return plan;
                if(dy==0) continue;
                plan=Survey(map,seat,basin,config,x+dx,y-dy);
                if(plan.Allowed) return plan;
            }
            throw new InvalidOperationException("The starting alloy has no accessible headquarters site.");
        }

        internal static RidgeHomestead Survey(RidgeMap map,int seat,int basin,RidgeConfig config,int x,int y)
        {
            var site=new RidgeSite(HeadquartersId(seat),seat,Hull.Base,x,y);
            int node=HomeNode(basin);
            var ore=map.Site(node);
            long dx=(long)x-ore.X,dy=(long)y-ore.Y;
            if(!map.FreePlacement || Math.Abs(dx)>Radius || Math.Abs(dy)>Radius ||
                dx*dx+dy*dy>(long)Radius*Radius)
                return new RidgeHomestead(site,"Keep the HQ centre inside the starting ring.");
            // Tick zero is a private rehearsal. Never test against the old
            // HQ, an unseen actor, or previously explored seat geometry.
            var land=map.Survey.WithSites(Array.Empty<RidgeSite>());
            if(!land.Fits(site))
                return new RidgeHomestead(site,"The HQ needs open ground with a supported grade.");
            var field=land.WithSites(new[]{site});
            if(!Service(field,site,node,out var pickup,out var receiver,out var exit))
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
                return Accessible(field,point,pickup);
            }
        }

        private static bool Accessible(RidgeMap field,(int X,int Y) a,(int X,int Y) b) =>
            field.Clear(a.X,a.Y,b.X,b.Y) || Duel.FieldRoute(a.X,a.Y,b.X,b.Y,field)!=null;

        // Use real producer contacts, including the opposite face when a
        // wall or cliff closes the nearest side. A single working lane is
        // enough. No connectivity requirement applies to future buildings.
        private static bool Service(RidgeMap field,RidgeSite site,int node,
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
                        !Accessible(field,pickup,receiver)) continue;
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
                    : Accessible(field,exit,receiver)) return true;
            }
            return false;
        }
    }

    public sealed partial class Duel
    {
        internal static int OpeningClearance(bool lead) => lead ? MixedGap : WalkerGap;

        private void SetupHomestead(int seat)
        {
            var plan=RidgeHomestead.Suggest(layout,seat,homePads[seat],Config);
            RidgeAdd(seat,Hull.Lead,plan.Crew[0]);
            RidgeAdd(seat,Hull.Base,(plan.Site.X,plan.Site.Y));
            for(int i=1;i<plan.Crew.Length;i++)
            {
                if(!RidgeHomestead.Included(Config,i)) nextId[seat]+=RidgeMap.Players;
                else RidgeAdd(seat,i<=RidgeLayout.SlotCount ? Hull.Worker : Hull.Patrol,plan.Crew[i]);
            }
        }

        private bool ChooseHome(int seat,int x,int y)
        {
            if(!layout.FreePlacement || Tick!=0 || Winner>=0 || (uint)seat>=RidgeMap.Players || plans[seat]!=0)
                return false;
            var plan=RidgeHomestead.Survey(layout,seat,homePads[seat],Config,x,y);
            if(!plan.Allowed) return false;
            var hq=Find(plan.Site.Id);
            if(hq==null || hq.Seat!=seat || hq.Kind!=Hull.Base) return false;
            // Move existing actors as a single setup decision. IDs, weapons,
            // workforce settings, ore and opening funds all remain unchanged.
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
