#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Stage a patrol at the edge of the far bank, then use real orders to
        // move in and out of sight. Geometry is public. Occupancy is an assertion.
        private static void FieldDecisions()
        {
            for (int seat=0;seat<2;seat++)
            {
                ScoutApproach(seat);
                MobileService(seat);
            }
            Console.WriteLine("PASS both banks: paid scout, empty basin, guard comparison, observed HQ, loss and reacquisition");
            Console.WriteLine("PASS both banks: travelling repair duty, no remote charge, revised terms, departure and resumption");
        }

        private static void ScoutApproach(int seat)
        {
            var d=Match();
            var opening=d.View(seat);
            var m=opening.Layout;
            var cfg=opening.Config;
            int rival=1-seat;
            int home=Own(d,seat,Hull.Base).Id, target=Own(d,rival,Hull.Base).Id;
            int empty=RidgeLayout.Alternative(rival), occupied=RidgeLayout.Candidate(rival,0);
            int node=RidgeLayout.HomeNode(empty);
            int guard=Own(d,seat,Hull.Patrol).Id;
            int radius=(cfg.Sight(Hull.Patrol)+cfg.Sight(Hull.Scout))/2;
            int sign= Math.Sign(m.Pad(occupied).X-RidgeLayout.OriginX);
            var edge=(X:m.Pad(occupied).X+sign*radius,Y:m.Pad(occupied).Y);
            var quiet=(edge.X,m.Site(node).Y);
            Require(d.View(rival).HomePad==occupied && opening.HomeFor(1-opening.Seat)<0 &&
                radius>cfg.Sight(Hull.Patrol) && radius<cfg.Sight(Hull.Scout) &&
                m.Visible(edge.X,edge.Y,m.Pad(occupied).X,m.Pad(occupied).Y),
                "Reference basin or sight fixture changed");
            Order(d,seat,Maneuver.Train,home,(int)Hull.Scout);
            Advance(d,cfg.Duration(Hull.Scout));
            int scout=Own(d,seat,Hull.Scout).Id;
            Require(d.View(seat).Stock==opening.Stock-cfg.Price(Hull.Scout),"Scout cost");
            d.SetObserverFixture(guard,edge);
            d.Step();
            bool Visible() => d.View(seat).Units.Any(u=>u.Id==target);
            Require(!Visible() && d.View(seat).HomeFor(rival)<0,"Guard had scout sight");
            var original=opening.Units.Single(u=>u.Id==guard);
            d.SetObserverFixture(guard,(original.X,original.Y));
            d.SetObserverFixture(scout,quiet);
            d.Step();
            var blank=ShelterPacket(d,seat);
            Require(blank.Observed(node) && blank.Remaining[node]==0 &&
                !blank.Observed(RidgeLayout.HomeNode(occupied)) && blank.HomeFor(1-blank.Seat)<0 && !Visible(),
                "An empty basin exposed a second home");
            void Travel((int X,int Y) p)
            {
                March(d,seat,scout,p);
                int limit=Duel.Rate*(2+Math.Abs(edge.Y-quiet.Y)/cfg.Speed(Hull.Scout,opening.Own));
                Until(d,limit,()=>At(Actor(d,seat,scout),p),"Survey path blocked");
            }
            Travel(edge);
            Require(Visible() && d.View(seat).HomeFor(rival)==occupied &&
                !d.Apply(seat,new Directive(Maneuver.Attack,scout,target)),
                "Survey failed to discover HQ or enabled a scout weapon");
            Travel(quiet);
            Require(!Visible() && d.View(seat).HomeFor(rival)==occupied &&
                !d.Apply(seat,new Directive(Maneuver.Attack,guard,target)),
                "Last-known district provided current targeting");
            Travel(edge);
            Require(Visible() && ShelterPacket(d,seat).Units.Single(c=>c.Id==target).Health==
                Actor(d,rival,target).Health,"Reacquisition did not return the real contact");
        }

        private static void MobileService(int seat)
        {
            var d=Match(solo:true);
            int w=Own(d,seat,Hull.Worker).Id, a=Own(d,seat,Hull.Patrol).Id;
            var start=d.View(seat);
            int x=RidgeLayout.OriginX,y=start.Layout.MainY;
            int direction=seat==0?1:-1;
            d.SetObserverFixture(w,(x-direction*4800,y));
            d.SetObserverFixture(a,(x+direction*4800,y));
            int top=Actor(d,seat,a).Maximum;
            var cfg=d.Config;
            int missing=cfg.RepairAmount+4;
            d.DamagePost(a,top-missing);
            Order(d,seat,Maneuver.Duty,w,(int)Duty.Service);
            Advance(d,Duel.Rate);
            var enroute=Actor(d,seat,w);
            Require(enroute.RepairId==a && enroute.WorkTicks==0 && enroute.X!=x-direction*4800 &&
                Actor(d,seat,a).Health==top-missing && d.View(seat).Stock==start.Stock,
                "Repair did not travel or paid out of reach");
            Until(d,Duel.Rate*12,()=>Actor(d,seat,w).WorkTicks>0,"No physical service");
            int left=Actor(d,seat,w).WorkTicks;
            Adjust(d,GridField("repairCost"),5);
            Adjust(d,GridField("repairAmount"),8);
            Adjust(d,GridField("repairTicks"),12);
            Advance(d,left);
            int paid=start.Stock-cfg.RepairCost;
            Require(d.View(seat).Stock==paid && Actor(d,seat,a).Health==top-4,"First terms changed in flight");
            Advance(d,d.Config.RepairTicks-1);
            Require(d.View(seat).Stock==paid && Actor(d,seat,a).Health==top-4,"Next patch charged early");
            March(d,seat,a,(x+direction*7800,y));
            d.Step();
            Require(d.View(seat).Stock==paid && Actor(d,seat,a).Health==top-4,"Departed target received a patch");
            Until(d,12*Duel.Rate,()=>Actor(d,seat,a).Health==top,"Did not reacquire a stationary friend");
            var end=d.View(seat);
            Require(end.Stock==paid-d.Config.RepairCost && end.Events.Any(e=>e.Tick==end.Tick &&
                e.Source==w && e.Target==a && e.Repaired==4),"Partial patch lost charge or event");
            Order(d,seat,Maneuver.Stop,w);
            d.DamagePost(a,top-3);
            Advance(d,2*Duel.Rate);
            Require(Actor(d,seat,w).Duty==Duty.Off && Actor(d,seat,a).Health==top-3 &&
                d.View(seat).Stock==end.Stock,"Manual stop failed");
        }
    }
}
