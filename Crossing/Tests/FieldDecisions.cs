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
            // The round trip can span several weather phases. Compare the two
            // observers at the same daylight level with ordinary fog of war.
            var d=DeployedMatch(Preset((GridField("weatherTicks"),0)));
            var opening=d.View(seat);
            var m=opening.Layout;
            var cfg=opening.Config;
            int rival=1-seat;
            int home=Own(d,seat,Hull.Base).Id;
            // The staged observer controls use ground truth only to select
            // a vacant district. Neither player receives the rival's pad.
            var post=Own(d,rival,Hull.Base);
            int occupied=d.View(rival).HomePad;
            int empty=m.Homelands.ToArray().Where(id=>id!=occupied && id!=opening.HomePad)
                .OrderBy(id=>Battlefield.Length(m.Pad(id).X-post.X,m.Pad(id).Y-post.Y)).First();
            int node=RidgeLayout.HomeNode(empty);
            int guard=Own(d,seat,Hull.Patrol).Id;
            int radius=(cfg.Sight(Hull.Patrol)+cfg.Sight(Hull.Scout))/2;
            // Observe a deployed headquarters at its near face. Fixed-pad
            // sight boxes admit only their centre, unlike the live frontage.
            var pad=(post.X,post.Y);
            var hq=new RidgeSite(post);
            var basin=m.Site(node);
            var other=m.Site(RidgeLayout.HomeNode(occupied));
            int far=RidgeTactics.MaximumSight(cfg,cfg.Sight(Hull.Scout));
            // Sight of an HQ and a close reading of a deposit have different
            // limits. Choose each stand from public geometry. The districts
            // need a legal march between them, not an unobstructed straight line.
            const int bearings=72;
            (int X,int Y) Edge()
            {
                (int X,int Y) best=default;
                double distance=double.PositiveInfinity;
                for(int i=0;i<bearings;i++)
                {
                    var a=RidgeHeading.At(i*RidgeHeading.Turn/bearings);
                    int dx=(int)Math.Round(radius*a.Cos),dy=(int)Math.Round(radius*a.Sin);
                    var face=hq.Nearest(pad.X+dx,pad.Y+dy);
                    int x=face.X+dx,y=face.Y+dy;
                    double span=Battlefield.Length(x-basin.X,y-basin.Y);
                    if(span>=distance || m.Blocked(x,y) || !RidgeConvoy.Fits(m,Hull.Patrol,x,y) ||
                        !RidgeConvoy.Fits(m,Hull.Scout,x,y) || !m.Visible(x,y,pad.X,pad.Y) ||
                        !m.FireLine(x,y,face.X,face.Y)) continue;
                    best=(x,y);
                    distance=span;
                }
                Require(!double.IsInfinity(distance),$"No scout sight line to pad {occupied} on {m.Code}");
                return best;
            }
            var edge=Edge();
            // Stay one millimetre inside the survey cap after coordinate rounding.
            int range=opening.SeamSurveyRange(node)-1;
            (int X,int Y) quiet=default;
            double closest=double.PositiveInfinity;
            for(int i=0;i<bearings;i++)
            {
                var a=RidgeHeading.At(i*RidgeHeading.Turn/bearings);
                int x=basin.X+(int)Math.Round(range*a.Cos),y=basin.Y+(int)Math.Round(range*a.Sin);
                var near=hq.Nearest(x,y);
                double span=Battlefield.Length(x-edge.X,y-edge.Y);
                if(span>=closest || Battlefield.Length(near.X-x,near.Y-y)<=far ||
                    Battlefield.Length(other.X-x,other.Y-y)<=far || m.Blocked(x,y) ||
                    !RidgeConvoy.Fits(m,Hull.Scout,x,y) || !m.FireLine(x,y,basin.X,basin.Y)) continue;
                quiet=(x,y);
                closest=span;
            }
            Require(!double.IsInfinity(closest),$"No close survey of basin {node} on {m.Code}");
            int target=post.Id;
            Console.WriteLine($"Scout {seat} on {m.Code}: basin {node} at {quiet}, HQ sight line from {edge}");
            Require(cfg.Fog && d.View(rival).HomePad==occupied && (post.X,post.Y)==pad &&
                opening.HomeFor(rival)<0 && !opening.Units.Any(c=>c.Id==target) &&
                radius>RidgeTactics.MaximumSight(cfg,cfg.Sight(Hull.Patrol)) && radius<cfg.Sight(Hull.Scout) &&
                m.Visible(edge.X,edge.Y,pad.X,pad.Y) && d.OpenProjectStand(Hull.Patrol,edge.X,edge.Y) &&
                d.OpenProjectStand(Hull.Scout,quiet.X,quiet.Y),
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
            Require(blank.Observed(node) && blank.SurveyTick(node)==d.Tick && blank.Remaining[node]==0 &&
                !blank.KnownSeam(node) && blank.HomeFor(rival)<0 && !Visible(),
                "The scout failed to survey the vacant basin privately");
            foreach(int candidate in m.Homelands)
            {
                if(candidate==opening.HomePad) continue;
                int id=RidgeLayout.HomeNode(candidate);
                if(id!=node) Require(!blank.Observed(id) && !blank.KnownSeam(id) && blank.Remaining[id]<0,
                    $"Surveying basin {node} disclosed home stock {id}");
            }
            void Travel((int X,int Y) p)
            {
                March(d,seat,scout,p);
                // Each turn can use the rest of its tick.
                int start=d.Tick, turns=d.OrderedNorth(scout).Length;
                int travel=OrderedTravelTicks(d,seat,scout,p);
                Until(d,checked(travel+turns+2*Duel.Rate),()=>At(Actor(d,seat,scout),p),
                    $"Survey path blocked for scout {scout} to {p}, march={travel}, turns={turns}");
                Console.WriteLine($"Scout {scout} reached {p}, march={travel}, turns={turns}, elapsed={d.Tick-start}");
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
