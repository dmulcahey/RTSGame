#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;
namespace Crossing
{
    public sealed partial class Duel
    {
        // Only test assemblies include the in-place casualty and isolation fixtures.
        internal void QuietRoute(int seat)
        {
            using var edit = new Scenario.Edit(this);
            units.RemoveAll(u => u.Seat==seat ? u.Kind!=Hull.Base : u.Kind!=Hull.Base && u.Kind!=Hull.Patrol);
            foreach (var u in units) u.Damage=0;
        }
        internal void StrikeSite(int id)
        {
            using var edit = new Scenario.Edit(this);
            Find(id)!.Health=0;
        }
        // Test assembly only. Loss of sight must hide extraction from
        // the seat without restoring it to the authoritative deposit.
        internal int SeamStock(int node) => remaining[node];
        internal int MarchSpeed(int id) => Find(id)!.Speed;
        internal int ShotStrength(int id) => Find(id)!.Damage;
        internal (int Gun,int Target) EarnKill(int seat)
        {
            using var edit = new Scenario.Edit(this);
            var striker=units.First(u=>u.Seat==seat && u.Kind==Hull.Patrol);
            var p=RidgeAdd(1-seat,Hull.Worker,(Round(striker.X),Round(striker.Y)+2200));
            p.Health=1;
            striker.Cooldown=0;
            return (striker.Id,p.Id);
        }
    }
    public static partial class DuelChecks
    {
        // A second staged kill may occur while the previous flight is
        // still in history. Tie this credit to the new launch and victim.
        private static void EarnGuardCredit(Duel game,int seat)
        {
            var (gun,target)=game.EarnKill(seat);
            int credits=Actor(game,seat,gun).Crew.Credits;
            game.Step();
            var launch=game.View(seat).Events.Single(e=>e.Source==gun && e.Tick==game.Tick &&
                e.Phase==RidgeEventPhase.Launch);
            Require(Actor(game,seat,gun).Crew.Credits==credits && launch.Target==-1 && launch.Damage==0,
                "Premature Guard credit");
            Until(game,RidgeFlightPath.LongestLife,()=>game.View(seat).Events.Any(e=>
                e.LaunchSerial==launch.Serial && e.Phase==RidgeEventPhase.Impact),
                $"Guard {gun} failed to reach {target}");
            var hit=game.View(seat).Events.Single(e=>e.LaunchSerial==launch.Serial && e.Phase==RidgeEventPhase.Impact);
            Require(hit.Target==target && hit.Lethal && hit.Tick>launch.Tick &&
                Actor(game,seat,gun).Crew.Credits==credits+1,"Wrong Guard credit or casualty");
        }

        private static byte[] SeatPacket(DuelView v) => SeatPacket(v,out _);

        // Give each ordered seat stream its own receiver. Send every full
        // packet and cold-decode the first one. The wire reader validates
        // every repeated survey field and decodes current private state.
        private sealed class SeatReceiver
        {
            private DuelView? previous;
            // A local snapshot retains its recent event tail. The host sends
            // only unread events. Exercise that stream, but compare *all* the
            // original snapshot bytes, including the retained prefix.
            internal byte[] ReadSnapshot(DuelView view)
            {
                if (previous == null || view.EventSerial - view.Events.Length >= previous.EventSerial)
                    return Read(view);
                long unread = view.EventSerial - previous.EventSerial;
                Require(unread >= 0, "Seat snapshot moved backwards");
                Read(view.WithEvents(view.Events.TakeLast(checked((int)unread)).ToArray()));
                using var bytes = new MemoryStream();
                using (var writer = new BinaryWriter(bytes)) DuelWire.WriteView(writer, view);
                return bytes.ToArray();
            }

            internal byte[] Read(DuelView v) => Read(v,out _);
            internal byte[] Read(DuelView v,out DuelView x)
            {
                var bytes=SeatPacket(v,out x,previous);
                Require(previous==null || ReferenceEquals(x.Layout.Survey,previous.Layout.Survey),
                    "Seat receiver rebuilt an unchanged survey.");
                previous=x;
                return bytes;
            }
        }

        private static byte[] SeatPacket(DuelView v,out DuelView x,DuelView? previous=null)
        {
            using var bytes=new MemoryStream();
            using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true)) DuelWire.WriteView(writer,v);
            bytes.Position=0;
            using var r=new BinaryReader(bytes);
            Require(r.ReadByte()==DuelWire.Playing,"survey wire type");
            x=DuelWire.ReadView(r,previous,v.Layout.Scale);
            var map=x.Layout;
            Require(map.Scale.PhysicalRevision==v.Layout.Scale.PhysicalRevision &&
                x.HomePad==v.HomePad && x.HomePads.SequenceEqual(v.HomePads) && x.Research==v.Research &&
                x.AlloyFraction==v.AlloyFraction && x.RareFraction==v.RareFraction && x.Delivered==v.Delivered && x.DeliveredRare==v.DeliveredRare && x.Siege==v.Siege &&
                x.Doctrine==v.Doctrine && x.ResearchSite==v.ResearchSite && x.ResearchTicks==v.ResearchTicks &&
                Enumerable.Range(0,RidgeMap.Fields).All(i=>map[i]==v.Layout[i]) && bytes.Position==bytes.Length,
                "unfaithful private seat packet");
            return bytes.ToArray();
        }
        private static double SurveyRoute(RidgeMap m,(int X,int Y) a,(int X,int Y) b,Hull? role=null,string context="")
        {
            var route=role.HasValue ? RidgeConvoy.Plan(m,role.Value,a.X,a.Y,b.X,b.Y) :
                m.Route(a.X,a.Y,b.X,b.Y);
            if (route==null) throw new Exception($"{context}{m.Code} no public route {role} {a} -> {b}");
            double length=0;
            foreach(var c in route)
            {
                Require(!m.Blocked(a.X,a.Y) && !m.Blocked(c.X,c.Y) &&
                    m.Clear(a.X,a.Y,c.X,c.Y) &&
                    (!role.HasValue || RidgeConvoy.Clear(m,role.Value,a.X,a.Y,c.X,c.Y)),
                    $"{context}{m.Code} obstructed segment {role} {a} to {c}");
                length+=Math.Sqrt(Math.Pow(c.X-a.X,2)+Math.Pow(c.Y-a.Y,2)); a=c;
            }
            Require(a==b,$"{context}Public route ended at {a} instead of {b}");
            return length;
        }
        // Preserve the minimum legal approach, including on a meander.
        // A crossing can be anywhere in its full lane. A straight segment
        // to the nearest such point is a lower bound even with an obstacle.
        private static double ApproachSeparation(RidgeMap map,(int X,int Y) a,(int X,int Y) b)
        {
            double shortest=double.PositiveInfinity;
            for(int lane=0;lane<map.SpanCount;lane++)
            {
                if(!map.Open(lane)) continue;
                double Reach((int X,int Y) p)
                {
                    double dx=p.X-OriginX;
                    double dy=Math.Max(0,Math.Abs(p.Y-map.SpanY(lane))-map.LaneClearance(lane));
                    return Math.Sqrt(dx*dx+dy*dy);
                }
                shortest=Math.Min(shortest,Reach(a)+Reach(b));
            }
            return shortest;
        }

        private static double CheckOpeningDistance(RidgeMap map,(int X,int Y) a,(int X,int Y) b)
        {
            long dx=b.X-a.X,dy=b.Y-a.Y,sight=RidgeConfig.Standard.Sight(Hull.Scout);
            var hq=map.Scale.Site(Hull.Base);
            Require(dx*dx+dy*dy>sight*sight && (Math.Abs(dx)>2*hq.HalfX || Math.Abs(dy)>2*hq.HalfY),
                $"{map.Code} opposing openings overlap or are in sight {a} {b}");
            double separation=ApproachSeparation(map,a,b);
            const int minimumMetres=390;
            Require(!double.IsInfinity(separation) && separation>=minimumMetres*1000,
                $"{map.Code} opposing ground approach {separation*.001:F1} m below {minimumMetres} m {a} {b}");
            return separation*.001;
        }

        // Wire identity describes the inputs. Compare the actual output
        // too, including alternative lots that a peer must reconstruct
        // without learning which of them is occupied.
        private static bool SameOpeningSurvey(RidgeMap first,RidgeMap restored)
        {
            var a=first.Survey;
            var b=restored.Survey;
            if(ReferenceEquals(a,b) || !a.SameSurvey(b) || a.SiteTotal!=b.SiteTotal ||
                a.CrossingApproaches.Length!=b.CrossingApproaches.Length) return false;
            for(int i=0;i<a.CrossingApproaches.Length;i++)
                if(!a.CrossingApproaches[i].Equals(b.CrossingApproaches[i])) return false;
            for(int i=0;i<PadCount;i++) if(a.Pad(i)!=b.Pad(i)) return false;
            for(int i=0;i<a.SiteTotal;i++) if(a.Site(i)!=b.Site(i)) return false;
            // Both shop anchors, civic hub and service wing on each bank.
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<4;i++) if(a.Campus(bank,i)!=b.Campus(bank,i)) return false;
            return true;
        }

        // A fitting first exit on seed 7 once had no public route from
        // the occupied HQ. Pair the real approaches on this map with a
        // closed-span refusal. Recheck both when exits or crossings change.
        private static double ScoutApproach(RidgeMap land,(int X,int Y) door,int seed,string label,ref int paths)
        {
            const int isolatedExitSeed=7;
            var closed=seed==isolatedExitSeed ? land.WithPassages(0) : null;
            double distance=double.MaxValue;
            foreach(int y in new[]{land.MainY,land.BypassY})
            {
                double d=SurveyRoute(land,door,(OriginX,y),Hull.Scout,label+" ");
                Require(d>0,$"{label} impassable approach {y}");
                if(closed!=null)
                    Require(RidgeConvoy.Fits(closed,Hull.Scout,door.X,door.Y) &&
                        !RidgeConvoy.Fits(closed,Hull.Scout,OriginX,y) &&
                        RidgeConvoy.Plan(closed,Hull.Scout,door.X,door.Y,OriginX,y)==null,
                        $"{label} invalid closed approach {door} to {(OriginX,y)}");
                distance=Math.Min(distance,d); paths++;
            }
            return distance;
        }

        private static void Survey(int count)
        {
            Require(RidgeMap.Reference.Playable(),"reference");
            int paths=0, bytes=0;
            double maxRatio=1,minSpacing=double.MaxValue, longest=0;
            var placements=new HashSet<(int,int)>();
            // Catch an invalid opening before committing any of that batch's
            // private games to recording and replay. Retain only these maps.
            var privacy=new List<RidgeMap>(Math.Min(count,8));
            for(int seed=0;seed<count;seed++)
            {
                var m=seed==0 ? RidgeMap.Reference : RidgeMap.Generate(seed);
                var fields=RidgeMap.DrawSurvey(seed,false,RidgeMap.Breaks,true,true,RidgeMap.MaxStarts);
                Require(Enumerable.Range(0,RidgeMap.Fields).All(i=>m[i]==fields[i]),$"survey reproduction {seed}");
                if(seed<4)
                {
                    var repeat=RidgeMap.Generate(seed);
                    Require(SameOpeningSurvey(m,repeat),
                        $"fresh survey roll {seed}");
                }
                var routes=new double[RidgeMap.Banks,RidgeMap.StartsPerBank];
                var field=m.ForDeployment();
                for(int seat=0;seat<RidgeMap.Banks;seat++)
                {
                    for(int j=0;j<RidgeMap.StartsPerBank;j++)
                    {
                        int home=Candidate(seat,j);
                        var h=m.Pad(home);
                        placements.Add(h);
                        for(int k=0;k<j;k++)
                        {
                            var p=m.Pad(Candidate(seat,k));
                            long dx=h.X-p.X,dy=h.Y-p.Y;
                            long scoutSight=RidgeConfig.Standard.Sight(Hull.Scout);
                            Require(dx*dx+dy*dy>scoutSight*scoutSight,"bay within default scout radius");
                        }
                        var start=RidgeHomestead.Opening(field,seat,home,RidgeConfig.Standard);
                        string label=$"seed {seed} seat {seat} basin {j}";
                        var site=start.Site;
                        Require(start.Allowed && field.Fits(site) && site.Foundation(field).Supported &&
                            (site.X,site.Y)==h,$"{label} unsupported home {start.Reason}");
                        var land=field.WithSites(new[]{site});
                        for(int i=0;i<start.Crew.Length;i++)
                        {
                            if(!RidgeHomestead.Included(RidgeConfig.Standard,i)) continue;
                            var actor=start.Crew[i];
                            Require(RidgeConvoy.Fits(land,RidgeHomestead.Role(i),actor.X,actor.Y),
                                $"{label} obstructed opening actor {i} {actor}");
                        }
                        // Occupied buildings need real service and deployment
                        // space. Unchosen sites need not reserve empty roads.
                        Require(RidgeSiting.WorkFaces(field,site).Any() &&
                            Enumerable.Range(0,BerthCount).Select(site.Muster)
                                .Any(p=>RidgeConvoy.Fits(land,Hull.Patrol,p.X,p.Y)),
                            $"{label} no construction or muster space");
                        for(int i=0;i<SlotCount;i++)
                        {
                            var p=land.PickupAt(HomeNode(home),i);
                            var q=site.Delivery(i,false);
                            Require(q.X==p.X && q.Y==p.Y-RidgeHomestead.Haul &&
                                RidgeConvoy.Fits(land,Hull.Worker,p.X,p.Y) &&
                                RidgeConvoy.Fits(land,Hull.Worker,q.X,q.Y) &&
                                RidgeConvoy.Clear(land,Hull.Worker,p.X,p.Y,q.X,q.Y),
                                $"{label} unequal or obstructed haul lane {i}: {p} to {q}");
                        }
                        var doors=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(site,Hull.Scout,i))
                            .Where(p=>RidgeConvoy.Fits(land,Hull.Scout,p.X,p.Y)).ToArray();
                        Require(doors.Length>0,$"{label} no supported scout launch");
                        if(seed>=20 && j!=0) continue;
                        double distance=ScoutApproach(land,doors[0],seed,label,ref paths);
                        routes[seat,j]=distance;
                        longest=Math.Max(longest,distance);
                    }
                    for(int id=0;id<m.DrySites;id++)
                    {
                        if(m.CoastNode(id) || m.Site(id).Seat!=seat || m.Site(id).Type==0) continue;
                        for(int i=0;i<SlotCount;i++)
                        {
                            var p=field.PickupAt(id,i);
                            Require(RidgeConvoy.Fits(field,Hull.Worker,p.X,p.Y),
                                $"seed {seed} seat {seat} obstructed loading {id}/{i} at {p}");
                        }
                    }
                }
                for(int a=0;a<3;a++) for(int b=0;b<3;b++)
                {
                    minSpacing=Math.Min(minSpacing,CheckOpeningDistance(m,m.Pad(Candidate(0,a)),m.Pad(Candidate(1,b))));
                    if(seed<20)
                        maxRatio=Math.Max(maxRatio,Math.Max(routes[0,a]/routes[1,b],routes[1,b]/routes[0,a]));
                }
                if(seed<8) privacy.Add(m);
                if(seed+1==Math.Min(count,8))
                {
                    for(int i=0;i<privacy.Count;i++)
                    {
                        int index=i;
                        Scenario.Probe(()=>bytes+=SurveyPrivacy(index,privacy[index]),$"SurveyPrivacy-{index}");
                    }
                    privacy.Clear();
                }
                if((seed+1)%64==0)
                    Console.WriteLine($"SURVEY completed {seed+1}/{count} on {m.Code}, {paths} routes");
            }
            Console.WriteLine($"SURVEY seeds={count} uniqueHQ={placements.Count} neutralRoutes={paths} seatPairs={bytes} minGroundApproachMetres={minSpacing:F1} worstTravelRatio={maxRatio:F3} longestNearSpanMetres={longest*.001:F1}");
            Require(maxRatio<=1.18,$"route fairness ratio {maxRatio:F3}");
        }
        private static int SurveyPrivacy(int seed,RidgeMap m)
        {
            int bytes=0;
            for(int seat=0;seat<2;seat++) for(int own=0;own<3;own++)
            {
                byte[]? frame=null,later=null;
                string[]? previews=null;
                for(int foe=0;foe<3;foe++)
                {
                    int slots=seat==0 ? own+3*foe : foe+3*own;
                    var d=Scenario.Open(Arena.Ridge,seed%2==0?Side.Custodians:Side.FarShore,Side.FarShore,null,false,m,slots);
                    var v=d.View(seat);
                    Require(v.HomeFor(1-v.Seat)<0 && v.HomePad==Candidate(seat,own) &&
                        v.Units.All(c=>c.Seat==seat) && Enumerable.Range(0,m.SiteTotal)
                            .All(i=>m.Site(i).Seat==seat || v.Remaining[i]==-1),"private geography leak");
                    var receiver=new SeatReceiver();
                    var first=receiver.Read(v,out var restored);
                    Require(SameOpeningSurvey(m,restored.Layout),
                        $"cold survey restore {seed} seat {seat}");
                    Require(frame==null || first.SequenceEqual(frame),"different packet before discovery");
                    frame=first;
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"both ready");
                    v=d.View(seat);
                    var worker=Own(d,seat,Hull.Worker);
                    var requested=new string[RidgeMap.StartsPerBank];
                    for(int j=0;j<requested.Length;j++)
                    {
                        int blind=Candidate(1-seat,j);
                        var p=m.Pad(blind);
                        Require(!d.Apply(seat,new Directive(Maneuver.Gather,worker.Id,HomeNode(blind))),"hidden order probing");
                        requested[j]=RidgeSiting.Probe(v,worker.Id,Hull.Tower,p.X,p.Y);
                    }
                    Require(previews==null || previews.SequenceEqual(requested),"hidden construction probe");
                    previews=requested;
                    Require(!d.Apply(seat,new Directive(Maneuver.Attack,Own(d,seat,Hull.Patrol).Id,
                        Own(d,1-seat,Hull.Base).Id)),"attack by hidden id");
                    for(int t=0;t<64;t++) { d.Step(); d.Think(0); d.Think(1); }
                    var next=receiver.Read(d.View(seat));
                    Require(later==null || next.SequenceEqual(later),"AI responded to hidden occupancy");
                    later=next;
                    bytes++;
                }
            }
            return bytes;
        }

        private static void SurveyTravel(RidgeMap layout,bool compact,int seat,int lane)
        {
            // Same neutral candidate index on both scales. No orders rely on
            // occupancy. Travel to the nominated bay even when it would be empty.
            int candidate=lane==0?0:1;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,null,false,layout,4*candidate);
            d.QuietRoute(seat);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.BothReady,"Scout readiness");
            int hq=Own(d,seat,Hull.Base).Id;
            Order(d,seat,Maneuver.Train,hq,(int)Hull.Scout);
            Advance(d,d.Config.Duration(Hull.Scout));
            int scout=Own(d,seat,Hull.Scout).Id;
            int sign=seat==0 ? 1 : -1;
            var entry=layout.Approach(lane,seat);
            var exit=layout.Approach(lane,1-seat);
            Require(RidgeConvoy.Clear(d.View(seat).Layout,Hull.Scout,entry.X,entry.Y,exit.X,exit.Y),
                $"{layout.Code} obstructed scout crossing {lane}");
            var target=layout.PickupAt(HomeNode(Candidate(1-seat,candidate)),SlotCount/2);
            int ticks=(layout.Width+layout.Height)*1000*Duel.Rate/d.MarchSpeed(scout);
            var start=d.Tick;
            int bridge=0, first=0, found=0;
            double metres=0;
            var prev=Actor(d,seat,scout);
            foreach(var goal in new[]{entry,exit,target})
            {
                March(d,seat,scout,goal);
                for(int j=0; j<ticks;j++)
                {
                    d.Step();var v=d.View(seat);
                    var actor=v.Units.Single(c=>c.Id==scout);
                    if(first==0 && v.Units.Any(c=>c.Seat!=seat)) first=d.Tick-start;
                    if(bridge==0 && sign*(prev.X-OriginX)<0 && sign*(actor.X-OriginX)>=0 &&
                        Math.Abs(actor.Y-layout.SpanY(lane))<=layout.LaneClearance(lane)) bridge=d.Tick-start;
                    if(found==0 && v.HomeFor(1-v.Seat)>=0)
                    {
                        Require(v.Units.Any(c=>c.Seat!=seat && c.Kind==Hull.Base),"premature home reveal");
                        found=d.Tick-start;
                    }
                    metres+=Math.Sqrt(Math.Pow(prev.X-actor.X,2)+Math.Pow(prev.Y-actor.Y,2))*.001;
                    prev=actor;
                    if(At(actor,goal)) break;
                    if(j==ticks-1) throw new Exception($"scout stopped at {actor.X},{actor.Y} near {goal}");
                }
            }
            Require(bridge>0 && first>bridge && found>=first,"scout did not establish contact");
            Console.WriteLine($"ROUTE compact={compact} seat={seat} lane={lane} m={metres:F1} crossSeconds={bridge/30.0:F1} firstContactSeconds={first/30.0:F1} foundSeconds={found/30.0:F1} arrivedSeconds={(d.Tick-start)/30.0:F1}");
        }
        private static void CheckAllDoctrines()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                Progression(seat,1,true); Progression(seat,1,false); Progression(seat,2,false);
            }
        }

        private static void Progression(int seat, int branch, bool casualty)
        {
            // Accelerated job durations and reduced, nonzero delivery thresholds.
            // Opening cash alone cannot authorize the field upgrade.
            var cfg=Preset((0,1500),(1,200),(2,50),(5,50),(89,60),(90,20),(91,5),
                (94,90),(95,30),(96,10),(100,1),(101,1));
            var receiver=new SeatReceiver();
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,seat==0,
                RidgeMap.Generate(163+seat+branch),seat==0?branch:3*branch);
            Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"ready for research");
            Order(d,0,Maneuver.Found,0,(int)WorksAction.Commission); // FS deliveries require a commissioned kiln.
            var v=d.View(seat);
            int h=Own(d,seat,Hull.Base).Id;
            var workers=v.Units.Where(c=>c.Kind==Hull.Worker).OrderBy(c=>c.Id).ToArray();
            int worker=workers[0].Id, builder=workers[^1].Id;
            int node=HomeNode(v.HomePad);
            int initial=d.MarchSpeed(worker),gun=d.ShotStrength(h);
            Order(d,seat,Maneuver.Gather,worker,node);
            // Isolate research from the remote overland approach. Stage
            // just the builder at the actual public seam, as in HarvestBank.
            var (lab,rareNode)=StudyDepot(d,seat,builder,Mine(seat)+1);
            int budget=4*RidgeHomestead.Radius*Duel.Rate/d.MarchSpeed(builder)+cfg.Duration(Hull.Depot);
            Until(d,budget,()=>d.View(seat).Units.Any(u=>u.Kind==Hull.Depot && u.BuildTicks==0) &&
                d.View(seat).Delivered>=30 && Actor(d,seat,worker).Veteran==2,"study site or initial veteran delivery incomplete");
            int id=Own(d,seat,Hull.Depot).Id;
            var choose=new Directive(Maneuver.Research,id,branch);
            var heavy=new Directive(Maneuver.Train,id,(int)Hull.Heavy);
            var siege=new Directive(Maneuver.Research,id,3);
            Require(!d.Apply(1-seat,choose) && !d.Apply(seat,new Directive(Maneuver.Research,h,branch)) &&
                !d.Apply(seat,choose) && !d.Apply(seat,heavy) && !d.Apply(seat,siege),"study prerequisite bypass");
            var delivered=d.View(seat);
            Require(delivered.Delivered>=30 && delivered.DeliveredRare==0 && Actor(d,seat,worker).Veteran==2,
                "home delivery did not advance veteran worker");
            Order(d,seat,Maneuver.Gather,builder,rareNode);
            var source=v.Layout.PickupAt(rareNode,SlotCount/2);
            int walk=Math.Abs(source.X-lab.X)+Math.Abs(source.Y-lab.Y);
            int trips=(10+cfg.Load(true)-1)/cfg.Load(true);
            int haul=2*trips*walk*Duel.Rate/d.MarchSpeed(builder);
            Until(d,1300+haul,()=>d.View(seat).DeliveredRare>=10,"rare delivery threshold");
            Order(d,seat,Maneuver.Stop,builder);
            Order(d,seat,Maneuver.Stop,worker);
            var funded=d.View(seat);
            Require(d.Apply(seat,choose) && !d.Apply(seat,choose) &&
                !d.Apply(seat,new Directive(Maneuver.Train,id,(int)Hull.Worker)) &&
                d.View(seat).Stock==funded.Stock-cfg.ProjectAlloy(branch) &&
                d.View(seat).Rare==funded.Rare-cfg.ProjectRare(branch) && d.View(1-seat).Research==0,
                "improper study quote, visibility or occupation");
            receiver.Read(d.View(seat));
            if(seat==0)
            {
                Adjust(d,87,320);
                Adjust(d,88,35);
                Adjust(d,89,120);
                Require(d.View(0).ResearchTotal==60,"research duration changed after purchase");
                Order(d,0,Maneuver.Pause,1);
                d.Step();Require(d.View(seat).ResearchTicks==60,"paused project advanced");
                Order(d,0,Maneuver.Step,0); d.Step(); Require(d.View(seat).ResearchTicks==59,"bad single step");
                Order(d,0,Maneuver.Pause,0);
            }
            var stop=new Directive(Maneuver.CancelResearch,id);
            Require(!d.Apply(1-seat,stop)&&d.Apply(seat,stop)&&!d.Apply(seat,stop) &&
                d.View(seat).Stock==funded.Stock && d.View(seat).Rare==funded.Rare,
                "research refund must use paid quote");
            if(seat==0){ Adjust(d,87,160); Adjust(d,88,20); Adjust(d,89,60); }
            Require(d.Apply(seat,choose),
                "double cancellation, duplicate or missing refund");
            Advance(d,59);
            if(casualty) d.StrikeSite(id);
            d.Step();
            if(casualty)
            {
                Require(d.View(seat).Research==0 && d.View(seat).Doctrine==0 &&
                    d.View(seat).Stock==funded.Stock-cfg.ProjectAlloy(branch) && !d.Apply(seat,stop),
                    "destroyed study completed or refunded");
                RebuildStudy(d,seat,lab,builder,id,branch);
                return;
            }
            Require(d.View(seat).Doctrine==branch && !d.Apply(seat,new Directive(Maneuver.Research,id,3-branch)) &&
                !d.Apply(seat,heavy) && d.Apply(seat,siege),"permanent branch or siege eligibility");
            if(seat==0) Require(branch==1 ? d.MarchSpeed(worker)>initial : d.ShotStrength(h)>gun,"Far Shore effect");
            else if(branch==2)
            {
                Order(d,seat,Maneuver.Train,h,(int)Hull.Patrol);
                var guard=Actor(d,seat,h);
                Require(guard.QueueTotal<cfg.Duration(Hull.Patrol),"local reserve did not accelerate guards");
                // Production wins the default compute allocation. Count only
                // funded research ticks, then verify that the guard resumes.
                int left=d.View(seat).ResearchTicks;
                d.Step();
                Require(Actor(d,seat,id).GridHeld==RidgeGrid.Compute &&
                    d.View(seat).ResearchTicks==left && Actor(d,seat,h).QueueTicks==guard.QueueTicks-1,
                    "guard and research both advanced under contention");
                Order(d,seat,Maneuver.Grid,0,RidgeGrid.Research);
                Require(Actor(d,seat,h).GridHeld==RidgeGrid.Compute,"siege priority did not hold the guard");
            }
            Advance(d,cfg.ProjectTicks(3)-1);
            Require(!d.View(seat).Siege && d.View(seat).ResearchTicks==1,"siege unlocked before its last funded tick");
            d.Step();
            Require(d.View(seat).Siege && d.Apply(seat,heavy) && d.View(1-seat).Doctrine==0 &&
                !d.View(1-seat).Siege,"private siege unlock");
            receiver.Read(d.View(seat));
            Advance(d,cfg.Duration(Hull.Heavy));
            if(seat==1 && branch==2)
                Require(Actor(d,seat,h).Queued==0,"local reserve guard did not resume after research");
            Require(d.View(seat).Units.Any(c=>c.Kind==Hull.Heavy && c.Seat==seat),"no first heavy");
            d.CrewLane(Own(d,seat,Hull.Patrol).Id,0);
            EarnGuardCredit(d,seat);
            Require(d.View(seat).Units.Any(c=>c.Kind==Hull.Patrol && c.Veteran==1),"guard veteran did not advance");
            d.StrikeSite(id); d.Step();
            Require(d.View(seat).Siege && d.View(seat).Doctrine==branch,"upgrade lost with lab");
            var fresh=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg).View(seat);
            Require(fresh.Research==0 && !fresh.Siege && fresh.Doctrine==0 && fresh.Delivered==0 &&
                fresh.Units.All(c=>c.Veteran==0),"fresh match inherited upgrades");
            Console.WriteLine($"PASS progression {seat} branch={branch}, actual work, cancellation, rank and siege.");
        }
        // Commission the active depot with an ordinary paid order.
        // The surveyed ore position, service face and builder are all real.
        private static ((int X,int Y) Lot,int Node) StudyDepot(Duel game,int seat,int worker,int basis)
        {
            var v=game.View(seat);
            var map=v.Layout;
            var depot=map.Scale.Site(Hull.Depot);
            int pitch=RidgeMap.ReliefPitch;
            for(int node=basis;node<map.DrySites;node++)
            {
                if(map.CoastNode(node) || RidgeMap.ReserveBase(node)!=basis || !map.Active(v.Config,node)) continue;
                var source=map.PickupAt(node,SlotCount/2);
                for(int ring=0;ring<=RidgeHomestead.Radius/pitch;ring++)
                for(int column=-ring;column<=ring;column++)
                {
                    int x=source.X+column*pitch,y=source.Y+depot.HalfY+2*Clearance+ring*pitch;
                    var site=RidgeSiting.Site(map,0,seat,Hull.Depot,x,y);
                    var door=site.Delivery(SlotCount/2,true);
                    if(!map.Fits(site) || RidgeSiting.InUse(v,site,worker) ||
                        !RidgeConvoy.Clear(map,Hull.Worker,source.X,source.Y,door.X,door.Y) ||
                        !RidgeSiting.WorkFaces(map,site).Any() ||
                        RidgeSiting.Probe(v,worker,Hull.Depot,x,y).Length>0) continue;
                    game.StageReach(worker,source);
                    Order(game,seat,Maneuver.PlaceDepot,worker,x,y);
                    Require(!Actor(game,seat,worker).RouteHeld,$"No route to depot {x}/{y} from {map.Code} seat {seat}");
                    return ((x,y),node);
                }
            }
            throw new InvalidOperationException($"No supported depot facing seam {basis} on {map.Code}");
        }

        // Current inland fields split each production budget over linked
        // seams. Count each independently, then restore its total to detect
        // both a missing share and a duplicated grant.
        private static void Density(DuelView v,bool both)
        {
            var m=v.Layout;
            int bank=v.BankOf(v.Seat);
            int home=HomeNode(v.HomePad);
            int mine=Mine(bank);
            foreach(bool rare in new[]{false,true})
            {
                int id=mine+(rare?1:0);
                var group=Enumerable.Range(0,m.DrySites).Where(i=>!m.CoastNode(i) &&
                    RidgeMap.ReserveBase(i)==id).ToArray();
                int budget=v.Config.Deposit(id),share=budget/(1+m.Pairs);
                Require(group.Length==1+m.Pairs && group.All(i=>m.Site(i).Seat==bank &&
                    IsRare(m.Site(i).Type)==rare && m.Deposit(v.Config,i)==(i==id ? budget-share*m.Pairs : share)) &&
                    group.Sum(i=>m.Deposit(v.Config,i))==budget,$"Inland budget {id} on {m.Code}");
                int front=bank*3+(rare?2:1);
                Require(group.All(i=>m.Active(v.Config,i) && v.Remaining[i]>0) &&
                    m.Active(v.Config,front)==both && (v.Remaining[front]>0)==both,
                    $"Inland activity {id} or front {front} on {m.Code} seat {v.Seat}");
            }
            Require(v.Remaining[home]>0 && Enumerable.Range(0,m.DrySites)
                .Count(i=>!m.CoastNode(i) && m.Site(i).Seat==bank && v.Remaining[i]>0)==
                1+2*(1+m.Pairs)+(both ? 2 : 0),$"Wrong opening supply {m.Code} seat {v.Seat}");
        }

        private static void LiveEconomy()
        {
            const int alloyLoad=7,rareLoad=5;
            var cfg=Preset((0,1100),(1,110),(2,50),(5,50),(9,200),(27,alloyLoad),(28,rareLoad),(102,1),(103,1),(104,1),(105,1),(107,35),(108,145));
            for(int cover=2;cover<=4;cover++)
            for(int seed=1;seed<=8;seed++)
            {
                var board=RidgeMap.Generate(seed,false,cover);
                Require(board.CoverCount==cover,"requested cuts missing");
                foreach(bool rare in new[]{false,true})
                for(int seat=0;seat<=1;seat++)
                foreach(int region in new[]{0,1,2})
                {
                    Require(cfg.TrySet(rare?105:104,region,out var set),"zone");
                    int[] chosen=Enumerable.Range(0,SiteCount).Where(i=>board.Site(i).Seat==seat &&
                        board.Site(i).Type!=0 && IsRare(board.Site(i).Type)==rare && board.Active(set,i)).ToArray();
                    Require(chosen.Length==1 && (region==0 || (board.Site(chosen[0]).Type>=3)==(region==1)),
                        "density or region diverged");
                }
            }
            foreach(bool rare in new[]{false,true})
            for(int rate=25;rate<=300;rate+=5)
            {
                int f=0, f2=0, sum=0;
                Require(cfg.TrySet(rare?108:107,rate,out var c),"rate");
                foreach(int load in new[]{1,6,3,11,92}) sum+=c.Refine(rare,load,ref f);
                Require(c.Refine(rare,113,ref f2)==sum && f==f2 && sum*100+f==113*rate,"fraction lost on split cargo");
            }
            var receiver=new SeatReceiver();
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,true,RidgeMap.Reference);
            var start=d.View(0);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.BothReady,"Inland home deployment");
            Order(d,0,Maneuver.Found,0,(int)WorksAction.Commission);
            d.Step();
            int w=Own(d,0,Hull.Worker).Id;
            var other=d.View(0).Units.Last(c=>c.Kind==Hull.Worker).Id;
            for(int seat=0;seat<RidgeMap.Banks;seat++) Density(d.View(seat),false);
            // The two resources need not share a valley. As in the
            // doctrine cases, only the worker's initial walk is staged.
            // Each depot, load, closure and return is a real paid action.
            foreach(bool rare in new[]{false,true})
            {
                int basis=Mine(0)+(rare?1:0),region=rare?105:104,load=rare?rareLoad:alloyLoad;
                var (lot,n)=StudyDepot(d,0,w,basis);
                Until(d,2700,()=>d.View(0).Units.Any(c=>c.Kind==Hull.Depot && At(c,lot) &&
                    c.BuildTicks==0),$"density depot for {n}");
                Order(d,0,Maneuver.Gather,other,n);
                Adjust(d,region,2);
                Require(Actor(d,0,other).State==Work.Idle && Actor(d,0,other).NodeId==-1 &&
                    !d.Apply(0,new Directive(Maneuver.Gather,other,n)), "route or claim survived closed site");
                Adjust(d,region,1);
                int[] payouts=rare?new[]{165,145,145}:new[]{45,35,35};
                int before=rare?d.View(0).Rare:d.View(0).Stock;
                int total=0,raw=0;
                int initial=start.Layout.Deposit(cfg,n);
                void CheckStock(string action)
                {
                    var v=d.View(0);
                    int stock=d.SeamStock(n),expected=initial-raw;
                    Require(stock==expected && v.Remaining[n]==(v.Observed(n)?expected:initial),
                        $"{v.Layout.Code} {action} node {n} stock {stock} expected {expected}, " +
                        $"seat {v.Remaining[n]} observed {v.Observed(n)} nominal {initial}");
                }
                foreach(int payout in payouts)
                {
                    Order(d,0,Maneuver.Gather,w,n);
                    Until(d,1500,()=>Actor(d,0,w).Cargo>0,"ore not loaded");
                    Require(Actor(d,0,w).Cargo==load,"load changed");
                    if(d.Config.RecoveryRate(rare)!=payout) Adjust(d,rare?108:107,payout);
                    Adjust(d,region,2);
                    Require(Actor(d,0,w).Cargo==load && (rare?d.View(0).Rare:d.View(0).Stock)==before+total/100,
                       "closing site changed loaded cargo or credited too soon");
                    Until(d,900,()=>Actor(d,0,w).Cargo==0,"loaded worker stranded");
                    total+=load*payout;raw+=load;
                    var paid=d.View(0);
                    Require(Actor(d,0,w).NodeId==-1 && (rare?paid.Rare:paid.Stock)==before+total/100 &&
                        (rare?paid.RareFraction:paid.AlloyFraction)==total%100,"wrong recovered stock");
                    receiver.Read(paid);
                    Adjust(d,region,1);
                    CheckStock("density toggle");
                }
                Adjust(d,rare?74:73,rare?20:100);
                Adjust(d,rare?74:73,cfg.Deposit(basis));
                CheckStock("budget slider");
                Console.WriteLine($"LIVE node={n} raw={raw} rates={string.Join(",",payouts)} stock={total/100} carry={total%100}/100 remaining={d.SeamStock(n)}");
            }
            Adjust(d,102,2);Adjust(d,103,2);
            for(int seat=0;seat<RidgeMap.Banks;seat++) Density(d.View(seat),true);
            Adjust(d,10,0);Require(d.View(0).Units.Any(u=>u.Seat==1),"fog off");
            Adjust(d,10,1);Require(!d.View(0).Units.Any(u=>u.Seat==1),"fog on");
            Require(!d.Paused,"live editing paused play");
            Console.WriteLine($"PASS live density with linked shares and both fronts per bank, 3 zones, 2/3/4 cuts, 112 split rates, two physical deliveries x3, running fog transitions. Revisions={d.ConfigRevision}.");
        }
        internal static void StandardChecks()
        {
            Scenario.Probe(LiveEconomy);
            int scaleSeed;
            RidgeMap compact,full;
            for(scaleSeed=613;;scaleSeed++)
            {
                Require(scaleSeed<813,"no matched scale sample");
                compact=RidgeMap.Generate(scaleSeed,true);
                full=RidgeMap.Generate(scaleSeed);
                if(compact[0]!=full[0] && Enumerable.Range(1,RidgeMap.Fields-1).All(i=>compact[i]==full[i]) &&
                    Enumerable.Range(1,RidgeMap.Fields-1).Any(i=>compact[i]!=0)) break;
            }
            Console.WriteLine($"SCALE matched public survey seed={scaleSeed} except offset");
            foreach(var map in new[]{compact,full})
                for(int west=0;west<RidgeMap.StartsPerBank;west++)
                for(int east=0;east<RidgeMap.StartsPerBank;east++)
                    CheckOpeningDistance(map,map.Pad(Candidate(0,west)),map.Pad(Candidate(1,east)));
            Scenario.Probe(CheckAllDoctrines);
            Survey(int.Parse(Environment.GetEnvironmentVariable("RIDGE_SEEDS")??"512"));
            for(int lane=0;lane<2;lane++) for(int s=0;s<2;s++)
            {
                SurveyTravel(compact,true,s,lane);
                SurveyTravel(full,false,s,lane);
            }
        }
    }
}
