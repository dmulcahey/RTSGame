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
            Console.WriteLine("PASS both seats: paid scout, vacant basin with stocked and depleted readings, guard comparison, observed HQ, loss and reacquisition");
            Console.WriteLine("PASS both banks: travelling repair duty, no remote charge, revised terms, departure and resumption");
        }

        internal sealed record ScoutApproachOutputs();

        private static void ScoutApproach(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "field-decision-scout-opening-0",
                1 => "field-decision-scout-opening-1",
                _ => throw new ArgumentOutOfRangeException(nameof(seat))
            };
            var (d,_)=Scenario.Situation.LoadTimeline<ScoutApproachOutputs>(__preparedRecipe,startGameplay:false);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var opening=d.View(seat);
            var m=opening.Layout;
            var cfg=opening.Config;
            int rival=1-seat;
            int home=Own(d,seat,Hull.Base).Id;
            // The author selects the survey stands from host geometry.
            // Verify disclosure separately through the ordinary seat report.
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
            var terrain=d.CheckpointTerrain;
            int occupiedNode=RidgeLayout.HomeNode(occupied);
            var basin=terrain.Site(node);
            var otherNodes=m.Homelands.ToArray().Where(id=>id!=opening.HomePad && id!=empty)
                .Select(RidgeLayout.HomeNode).ToArray();
            var otherSeams=otherNodes.Select(terrain.Site).ToArray();
            int far=RidgeTactics.MaximumSight(cfg,cfg.Sight(Hull.Scout));
            // Sight of an HQ and a close reading of a deposit have different
            // limits. Start with the public survey geometry. The districts
            // need a legal march between them, not an unobstructed straight line.
            const int bearings=72;
            (int X,int Y) Edge((int X,int Y) from,Func<int,int,int,int,bool> suitable)
            {
                (int X,int Y) best=default;
                double distance=double.PositiveInfinity;
                for(int i=0;i<bearings;i++)
                {
                    var a=RidgeHeading.At(i*RidgeHeading.Turn/bearings);
                    int dx=(int)Math.Round(radius*a.Cos),dy=(int)Math.Round(radius*a.Sin);
                    var face=hq.Nearest(pad.X+dx,pad.Y+dy);
                    int x=face.X+dx,y=face.Y+dy;
                    double span=Battlefield.Length(x-from.X,y-from.Y);
                    if(span>=distance || !suitable(x,y,face.X,face.Y)) continue;
                    best=(x,y);
                    distance=span;
                }
                Require(!double.IsInfinity(distance),$"No scout sight line to pad {occupied} on {m.Code}");
                return best;
            }
            var edge=Edge((basin.X,basin.Y),(x,y,faceX,faceY)=>
                !m.Blocked(x,y) && RidgeConvoy.Fits(m,Hull.Patrol,x,y) &&
                RidgeConvoy.Fits(m,Hull.Scout,x,y) && m.Visible(x,y,pad.X,pad.Y) &&
                m.FireLine(x,y,faceX,faceY));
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
                    otherSeams.Any(p=>Battlefield.Length(p.X-x,p.Y-y)<=far) || m.Blocked(x,y) ||
                    !RidgeConvoy.Fits(m,Hull.Scout,x,y) || !m.FireLine(x,y,basin.X,basin.Y)) continue;
                quiet=(x,y);
                closest=span;
            }
            Require(!double.IsInfinity(closest),$"No close survey of basin {node} on {m.Code}");
            int target=post.Id;
            Require(cfg.Fog && d.View(rival).HomePad==occupied && (post.X,post.Y)==pad &&
                opening.HomeFor(rival)<0 && !opening.Units.Any(c=>c.Id==target) &&
                !opening.KnownSeam(node) && !opening.Layout.TrySite(node,out _) &&
                !opening.KnownSeam(occupiedNode) && !opening.Layout.TrySite(occupiedNode,out _) &&
                radius>RidgeTactics.MaximumSight(cfg,cfg.Sight(Hull.Patrol)) && radius<cfg.Sight(Hull.Scout) &&
                m.Visible(edge.X,edge.Y,pad.X,pad.Y) && d.OpenProjectStand(Hull.Patrol,edge.X,edge.Y) &&
                d.OpenProjectStand(Hull.Scout,quiet.X,quiet.Y),
                "Reference basin or sight fixture changed");
            int scout;
            bool Visible() => d.View(seat).Units.Any(u=>u.Id==target);
            using(Scenario.TimedGameplay(d,$"ScoutApproach/seat-{seat}/survey"))
            {
                Order(d,seat,Maneuver.Train,home,(int)Hull.Scout);
                Advance(d,cfg.Duration(Hull.Scout));
                scout=Own(d,seat,Hull.Scout).Id;
                Require(d.View(seat).Stock==opening.Stock-cfg.Price(Hull.Scout),"Scout cost");
                bool DepositHidden(DuelView report,int id) =>
                    !report.Observed(id) && !report.KnownSeam(id) && report.Remaining[id]<0 &&
                    report.SurveyTicks[id]<0 && !report.Layout.TrySite(id,out _);
                var beforeSurvey=ShelterPacket(d,seat);
                Require(DepositHidden(beforeSurvey,node) && DepositHidden(beforeSurvey,occupiedNode),
                    "Founding observers already disclosed one of the two privacy controls");
                d.SetObserverFixture(scout,quiet);
                d.Step();
                bool MeasuredBasin(DuelView report) =>
                    report.Observed(node) && report.SurveyTick(node)==d.Tick && report.KnownSeam(node) &&
                    report.Layout.TrySite(node,out var surveyed) && surveyed==basin;
                var stocked=ShelterPacket(d,seat);
                Require(MeasuredBasin(stocked) && stocked.Remaining[node]>0 &&
                    RidgeStanding.SupplyReason(stocked,node).Length==0 && stocked.HomeFor(rival)<0 && !Visible(),
                    $"Scout {seat} did not privately measure stocked basin {node} at tick {d.Tick}: " +
                    $"observed={stocked.Observed(node)}, survey={stocked.SurveyTick(node)}, raw={stocked.Remaining[node]}, " +
                    $"known={stocked.KnownSeam(node)}, rival home={stocked.HomeFor(rival)}");

                // An unused district still has a deposit. Author a later
                // depleted state at that same location and let the real scout
                // observe it on the next tick. The rival keeps its prior report.
                var rivalBefore=ShelterPacket(d,rival);
                d.HarvestRemainder(node,0);
                d.Step();
                var blank=ShelterPacket(d,seat);
                var rivalAfter=ShelterPacket(d,rival);
                Require(MeasuredBasin(blank) && blank.SurveyTick(node)==stocked.SurveyTick(node)+1 &&
                    blank.Remaining[node]==0 && blank.HomeFor(rival)<0 && !Visible(),
                    $"Scout {seat} did not measure depleted basin {node} at tick {d.Tick}: " +
                    $"observed={blank.Observed(node)}, survey={blank.SurveyTick(node)}, raw={blank.Remaining[node]}");
                Require(DepositHidden(rivalBefore,node) && DepositHidden(rivalAfter,node),
                    "Private depletion disclosed an unknown deposit to the rival");
                int worker=Own(d,seat,Hull.Worker).Id;
                Require(!d.Apply(seat,new Directive(Maneuver.Gather,worker,node)),
                    "Surveying a depleted deposit enabled extraction");
                foreach(int id in otherNodes)
                {
                    if(DepositHidden(beforeSurvey,id))
                    {
                        Require(DepositHidden(stocked,id) && DepositHidden(blank,id),
                            $"Surveying basin {node} disclosed unrelated deposit {id}");
                        continue;
                    }
                    // Keep information already learned by the stationary
                    // founding observers. Their measurement can stay current.
                    bool known=beforeSurvey.Layout.TrySite(id,out var prior);
                    Require(stocked.Layout.TrySite(id,out var found)==known &&
                        blank.Layout.TrySite(id,out var retained)==known &&
                        found==prior && retained==prior && stocked.Remaining[id]==beforeSurvey.Remaining[id] &&
                        blank.Remaining[id]==beforeSurvey.Remaining[id],
                        $"Surveying basin {node} changed unrelated deposit {id}");
                }
            }

            // Fixture authoring can use occupied geometry. The observers
            // below still learn about the HQ only through their real reports.
            var ground=d.OccupiedFixtureGround;
            var live=d.View(seat);
            var sensor=RidgeAdvance.Observe(live,Actor(d,seat,scout)) ??
                throw new InvalidOperationException("Scout has no observation sensor");
            var body=RidgeBody.From(post);
            int patrolLimit=RidgeTactics.MaximumSight(cfg,cfg.Sight(Hull.Patrol));
            bool HasScoutSight(int x,int y)
            {
                var face=body.Nearest(x,y);
                long dx=(long)x-face.X,dy=(long)y-face.Y,distance=dx*dx+dy*dy;
                return distance>(long)patrolLimit*patrolLimit &&
                    sensor.Range.Contains(ground,x,y,face.X,face.Y,distance) &&
                    ground.FireLine(x,y,face.X,face.Y);
            }
            // The first retained opening includes an obstructed stand. Keep
            // that control obligatory even if the line-of-sight query changes.
            if(seat==0)
            {
                Require(!HasScoutSight(edge.X,edge.Y),"Lost the occluded HQ approach control");
                var occluded=d.CaptureCheckpoint().Restore();
                occluded.RestoreKnowledge(d.CaptureKnowledge());
                Scenario.Staged(occluded);
                occluded.SetObserverFixture(scout,edge);
                using(Scenario.TimedGameplay(occluded,$"ScoutApproach/seat-{seat}/occluded"))
                {
                    occluded.Step();
                    var report=occluded.View(seat);
                    Require(report.ReportedContact(target)==null && report.HomeFor(rival)<0 &&
                        !occluded.Apply(seat,new Directive(Maneuver.Attack,scout,target)),
                        "Occluded scout stand disclosed or enabled an attack on the HQ");
                }

                edge=Edge(quiet,(x,y,_,_)=>
                    HasScoutSight(x,y) && d.OpenProjectStand(Hull.Patrol,x,y) &&
                    d.OpenProjectStand(Hull.Scout,x,y) &&
                    RidgeConvoy.Plan(ground,Hull.Scout,quiet.X,quiet.Y,x,y)!=null);
            }

            using var routeTiming=Scenario.TimedGameplay(d,$"ScoutApproach/seat-{seat}/route");
            Require(HasScoutSight(edge.X,edge.Y),"No clear scout approach outside patrol range");
            Console.WriteLine($"Scout {seat} on {m.Code}: basin {node} at {quiet}, HQ sight line from {edge}");

            // The Patrol can lawfully discover another seam near the HQ
            // edge without seeing the HQ. Do this after the isolated survey.
            var original=Actor(d,seat,guard);
            d.SetObserverFixture(guard,edge);
            d.Step();
            Require(!Visible() && d.View(seat).HomeFor(rival)<0,"Guard had scout sight");
            d.SetObserverFixture(guard,(original.X,original.Y));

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

        internal sealed record MobileServiceOutputs(int Direction, int Span);

        private static void MobileService(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "field-mobile-service-0",
                1 => "field-mobile-service-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<MobileServiceOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var direction=values.Direction;
            var span=values.Span;
            int w=Own(d,seat,Hull.Worker).Id, a=Own(d,seat,Hull.Patrol).Id;
            var start=d.View(seat);
            int x=start.Layout.SpanX(span), y=start.Layout.SpanY(span);
            Require(d.OpenForStage(w,x-direction*4800,y) && d.OpenForStage(a,x+direction*4800,y) &&
                RidgeConvoy.Clear(start.Layout,Hull.Worker,x-direction*4800,y,x+direction*4800,y) &&
                RidgeConvoy.Clear(start.Layout,Hull.Patrol,x+direction*4800,y,x+direction*7800,y),
                $"No clear repair lane on {start.Layout.Code}");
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
