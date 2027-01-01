#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    // A handful of controlled positions exercise the real order, visibility,
    // routing, payment and casualty paths without playing a complete match.
    public sealed partial class Duel
    {
        [ThreadStatic] private static int serviceRows, serviceWarnings;
        partial void CountServiceRow(bool roster)
        {
            if (roster) serviceRows++; else serviceWarnings++;
        }

        // This staged claim test deliberately ties distances. Keep the post
        // outside the actual headquarters footprint, on a visible work face.
        private (int X,int Y) ServicePost(int seat)
        {
            var home=SiteOf(units.First(u=>u.Seat==seat && u.Kind==Hull.Base));
            var field=CurrentPassages;
            return home.WorkFrontage(field).First(p=>field.Visible(p.X,p.Y,home.X,home.Y));
        }

        internal object ServiceCompetition(int seat, bool ammunition)
        {
            using var edit = new Scenario.Edit(this);
            var yard=units.First(u=>u.Seat==seat && u.Kind==Hull.Base);
            var p=ServicePost(seat);
            Unit Post()
            {
                var u=RidgeAdd(seat,Hull.Worker,p);
                u.PostX=p.X;
                u.PostY=p.Y;
                u.Duty=Duty.Service;
                return u;
            }
            var first=Post();
            var second=Post();
            var last=Post();
            Unit Target()
            {
                var t=RidgeAdd(seat,ammunition ? Hull.Heavy : Hull.Patrol,p);
                if(ammunition) t.Rounds=0;
                else t.Health--;
                return t;
            }
            var a=Target();
            var b=Target();
            yard.AmmoPack=Config.Magazine;
            stock[seat]=ammunition ? 0 : Config.RepairCost;
            serviceRows=serviceWarnings=0;
            StandingStep();
            if(serviceRows!=units.Count || first.Standby!=Standby.Ready)
                throw new Exception($"Service did not share its roster in one pass seat={seat} ammo={ammunition} rows={serviceRows}/{units.Count} response={first.Standby} at {p}");
            int visited=serviceRows, roster=units.Count, original=ammunition ? first.ResupplyId : first.RepairId;
            if(ammunition)
            {
                if(first.ResupplyId!=a.Id || first.Receiver!=yard.Id || first.Escrow!=0 ||
                   second.Standby!=Standby.Budget || last.Standby!=Standby.Budget ||
                   second.ResupplyId!=0 || last.ResupplyId!=0 || yard.AmmoPack!=Config.Magazine)
                    throw new Exception("Service reused a paid pack, skipped the first gun or charged twice");
            }
            else if(first.RepairId!=a.Id || second.RepairId!=b.Id || last.RepairId>=0 ||
                    last.Standby!=Standby.NoWork)
                throw new Exception("Service lost roster tie order or assigned the same repair twice");

            // Cancellation between passes must release the target and the pack.
            ReleaseTask(first);
            first.Duty=Duty.Off;
            last.CheckAt=0;
            StandingStep();
            if((ammunition ? last.ResupplyId : last.RepairId)!=a.Id ||
               ammunition && last.Receiver!=yard.Id)
                throw new Exception("Cancellation left a stale service claim");

            // Start a poll with a claim, then cancel it between two idle
            // workers. Only the later worker can use the released job.
            ReleaseTask(last);
            ReleaseTask(second);
            b.Health=b.Maximum;
            b.Rounds=Config.Magazine;
            first.Duty=Duty.Service;
            if(!(ammunition ? RidgeResupply(second,a.Id) : RidgeRepair(second,a.Id)))
                throw new Exception("Could not prepare a claimed service trip");
            second.SetPath(new());
            second.Path!.Push(ServicePost(1-seat));
            first.CheckAt=second.CheckAt=last.CheckAt=0;
            StandingStep();
            if(first.Standby!=Standby.NoWork || second.Standby!=Standby.Unsafe ||
               last.Standby!=Standby.Ready || (ammunition ? last.ResupplyId : last.RepairId)!=a.Id ||
               ammunition && last.Receiver!=yard.Id)
                throw new Exception("A service claim survived an unsafe trip in the same poll");
            return new { Seat=seat, Ammunition=ammunition, Visited=visited, Roster=roster,
                Original=original, Reclaimed=ammunition ? last.ResupplyId : last.RepairId,
                Released=second.Standby.ToString(), Replacement=last.Standby.ToString() };
        }

        internal object ServiceSight(int seat,(int X,int Y) contact)
        {
            using var edit=new Scenario.Edit(this);
            var p=ServicePost(seat);
            void Post()
            {
                var worker=RidgeAdd(seat,Hull.Worker,p);
                worker.PostX=p.X;
                worker.PostY=p.Y;
                worker.Duty=Duty.Service;
            }
            Post();
            int step=(seat==0 ? -1 : 1)*Scale.Gap(Hull.Scout,Hull.Patrol);
            var scout=RidgeAdd(seat,Hull.Scout,(contact.X+step,contact.Y));
            scout.Duty=Duty.ReturnOnContact;
            scout.PostX=contact.X+2*step;
            scout.PostY=contact.Y;
            RidgeAdd(1-seat,Hull.Patrol,contact);
            if(!RidgeConvoy.Clear(CurrentPassages,Hull.Scout,scout.MapX,scout.MapY,scout.PostX,scout.PostY) ||
                !Threat(seat,scout.MapX,scout.MapY))
                throw new Exception($"Service scout lacks a threat or open return on {layout.Code}, seat {seat}");
            Post();
            RidgeAdd(seat,Hull.Patrol,p).Health--;
            stock[seat]=0;
            serviceWarnings=0;
            StandingStep();
            if(scout.Standby!=Standby.Returning || (scout.TargetX,scout.TargetY)!=(scout.PostX,scout.PostY))
                throw new Exception($"Service scout did not return on {layout.Code}, seat {seat}: {scout.Standby}");
            if(serviceWarnings!=2)
                throw new Exception($"Service reused a warning across a scout's return: {serviceWarnings} checks");
            return new { Seat=seat, Warnings=serviceWarnings, Scout=scout.Id, State=scout.Standby.ToString() };
        }

        internal object ServiceDemand(int seat, bool ammunition)
        {
            using var edit = new Scenario.Edit(this);
            var p=ServicePost(seat);
            const int width=16;
            for(int i=0;i<width;i++)
            {
                var worker=RidgeAdd(seat,Hull.Worker,p);
                worker.PostX=p.X;
                worker.PostY=p.Y;
                worker.Duty=Duty.Service;
                // Descending distances force every nearer target to be examined.
                var target=RidgeAdd(seat,ammunition ? Hull.Heavy : Hull.Patrol,(p.X+width-i,p.Y));
                if(ammunition) target.Rounds=0;
                else target.Health--;
            }
            stock[seat]=0;
            serviceRows=serviceWarnings=0;
            StandingStep();
            int refused=units.Count(u=>u.Duty==Duty.Service && u.Standby==Standby.Budget);
            if(serviceRows!=units.Count || serviceWarnings!=width || refused!=width)
                throw new Exception($"Service expansion or budget changed: {serviceRows}/{units.Count}, {serviceWarnings}/{width}");
            return new { Seat=seat, Ammunition=ammunition, Visited=serviceRows, Roster=units.Count,
                Warnings=serviceWarnings, Refused=refused };
        }

        internal int ExtraWorks(int seat)
        {
            using var edit = new Scenario.Edit(this);
            int pad=RidgeLayout.Yard(seat);
            var d=RidgeAdd(seat,Hull.Depot,layout.Pad(pad));
            d.Pad=pad;
            return d.Id;
        }
        internal void PatchSite(int worker,int target)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            PatchSiteSemanticCore(worker, target);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.PatchSitePreparation(tick, cursor, sha, worker, target));
        }

        private void PatchSiteSemanticCore(int worker,int target)
        {
            using var edit = new Scenario.Edit(this);
            var w=Find(worker)!;
            var t=Find(target)!;
            // A nominal delivery slot may be inside the placed foundation.
            // Stage the patch on a free, visible face of the actual post.
            var field=CurrentPassages;
            var p=SiteOf(t).WorkFrontage(field).First(p=>RidgeOpen(w,p.X,p.Y) &&
                field.Visible(p.X,p.Y,t.MapX,t.MapY));
            w.X=p.X; w.Y=p.Y;
            RidgeStop(w);
            if(!RepairReach(w,t)) throw new InvalidOperationException($"No repair access at {p} on {field.Code}");
            t.Health-=Config.RepairAmount*3;
        }
        internal object CheckDefence(int id,int x,int y,int gap)
        {
            var guard=Find(id)!;
            SetObserverFixture(id,(x-gap,y));
            var victim=Find(StageLandmarkActor(1,Hull.Worker,x-gap,y+gap))!;
            void Set(FirePolicy rule)
            {
                if(!Apply(0,new Directive(Maneuver.Stance,id,(int)rule))) throw new Exception("stance");
            }
            Set(FirePolicy.ArmedOnly);
            if(RidgeAim(guard)!=null) throw new Exception("armed only shot unarmed worker");
            Set(FirePolicy.Free);
            if(RidgeAim(guard)!=victim) throw new Exception("free defence failed");
            var post=(X:x+2*gap,Y:y);
            var scout=Find(StageLandmarkActor(0,Hull.Scout,post.X,post.Y))!;
            if(!Apply(0,new Directive(Maneuver.Duty,scout.Id,(int)Duty.ReturnOnContact))) throw new Exception("withdraw order");
            SetObserverFixture(scout.Id,(x+gap,y));
            if(Threat(0,scout.MapX,scout.MapY)) throw new Exception("Unarmed worker or friendly guard triggered withdrawal");
            var hostile=Find(StageLandmarkActor(1,Hull.Patrol,x,y))!;
            Set(FirePolicy.ArmedOnly);
            if(RidgeAim(guard)!=hostile) throw new Exception("armed threat missed");
            Set(FirePolicy.Hold);
            if(RidgeAim(guard)!=null || !Apply(0,new Directive(Maneuver.Attack,id,victim.Id)) ||
                RidgeAim(guard) is not { } explicitTarget || explicitTarget!=victim)
                throw new Exception("hold vs explicit target");
            if(!RidgeVisible(0,hostile) || !Threat(0,scout.MapX,scout.MapY))
                throw new Exception("Scout lacks a visible armed threat");
            using (new Scenario.Edit(this)) StandingStep();
            if(scout.Standby!=Standby.Returning || (scout.PostX,scout.PostY)!=post ||
                (scout.TargetX,scout.TargetY)!=post || !(scout.Path?.Count>0))
                throw new Exception($"Scout did not withdraw to {post}: {scout.Standby}");
            return new { Guard=guard.Id, Target=explicitTarget.Id, Unarmed=victim.Id, Armed=hostile.Id,
                Scout=scout.Id, State=scout.Standby.ToString() };
        }
        // Only the staged scout placement reads the undisclosed geometry.
        // The order and the subsequent assertion use the seat's own report.
        internal int StageRareObserver(DuelView v,int guard,RidgeSite home)
        {
            var map=CurrentPassages;
            var post=(from id in Enumerable.Range(0,map.DrySites)
                      let site=map.Site(id)
                      where RidgeLayout.IsRare(site.Type) && map.Active(v.Config,id)
                      where home.Distance(site.X,site.Y)>2*(v.Config.Sight(Hull.Patrol)+v.Config.Sight(Hull.Base))
                      from slot in Enumerable.Range(0,RidgeLayout.SlotCount)
                      let p=map.PickupAt(id,slot)
                      where OpenForStage(guard,p.X,p.Y) && map.FireLine(p.X,p.Y,site.X,site.Y) &&
                          Battlefield.Length(p.X-site.X,p.Y-site.Y)<=v.SeamSurveyRange(id)
                      select (id,p)).First();
            SetObserverFixture(guard,post.p);
            return post.id;
        }
        internal bool SeesRare(int seat)
        {
            for(int i=0;i<remaining.Length;i++)
            {
                var p=layout.Site(i);
                if(RidgeLayout.IsRare(p.Type) && layout.Active(Config,i) &&
                    RidgeVisible(seat,p.X,p.Y)) return true;
            }
            return false;
        }
        internal sealed record ReturnPost((int X,int Y) Side,(int X,int Y) Lane,
            (int X,int Y) Origin,(int X,int Y) Threat,int Slot)
        {
            internal (int X,int Y)[] Cover { get; init; }=Array.Empty<(int X,int Y)>();
        }

        internal object CheckUnsafeTrip(int id,ReturnPost post)
        {
            var w=Find(id)!;
            var near=units.First(u=>u.Kind==Hull.Base && u.Seat==w.Seat);
            int far=units.First(u=>u.Kind==Hull.Depot && u.Seat==w.Seat).Id;
            int source=RidgeLayout.HomeNode(homePads[w.Seat]);
            (int X,int Y) homeDoor;
            using (new Scenario.Edit(this))
            {
                mined[source]=InitialDeposit(layout,Config,source,SeatCount);
                RefreshSeams();
                // Blocking a delivery lane alone still leaves the HQ's
                // service stands. Cover its exposed flank too, keeping
                // the loaded worker and the paid depot's route clear.
                w.Slot=post.Slot;
                var (side,lane,origin,ambush,_)=post;
                w.X=origin.X; w.Y=origin.Y;
                w.Cargo=7; w.LoadNode=w.NodeId=source;
                w.Duty=Duty.Alloy;
                // A safe depot already preferred without the guards would
                // prove nothing about rerouting around their weapons.
                RidgeReturn(w);
                homeDoor=(w.TargetX,w.TargetY);
                if(w.Receiver!=near.Id || !(w.Path?.Count>0) || !SafeTrip(w,w.Path))
                    throw new Exception($"Unopposed HQ route missing from {origin}, worker {id} chose {w.Receiver} at {homeDoor}");
                var guard=RidgeAdd(1,Hull.Patrol,lane);
                var flank=RidgeAdd(1,Hull.Patrol,side);
                var cover=post.Cover.Select(point=>RidgeAdd(1,Hull.Patrol,point)).ToArray();
                if(!RidgeConvoy.Fits(CurrentPassages,w.Kind,w.MapX,w.MapY) ||
                    !RidgeConvoy.Fits(CurrentPassages,guard.Kind,lane.X,lane.Y) ||
                    !RidgeConvoy.Fits(CurrentPassages,flank.Kind,side.X,side.Y) ||
                    cover.Any(gun=>!RidgeConvoy.Fits(CurrentPassages,gun.Kind,gun.MapX,gun.MapY) ||
                        !Threat(w.Seat,gun.MapX,gun.MapY)) ||
                    !Threat(w.Seat,lane.X,lane.Y) || !Threat(w.Seat,side.X,side.Y) || Threat(w.Seat,w.MapX,w.MapY))
                    throw new Exception("Delivery warning did not isolate the headquarters approaches");
                RidgeReturn(w);
                if(w.Receiver!=far || !(w.Path?.Count>0) || !SafeTrip(w,w.Path))
                    throw new Exception($"Expected safe alternate works {far}, got {w.Receiver} at {(w.TargetX,w.TargetY)} " +
                        $"via [{(w.Path==null ? "" : string.Join(" ",w.Path))}] from {origin}, " +
                        $"guns {lane} {side} [{string.Join(" ",post.Cover)}], " +
                        $"terminal threat={Threat(w.Seat,w.TargetX,w.TargetY)}");
                w.Duty=Duty.Off;
                RidgeReturn(w);
                // A haul without a direct order retains its
                // reservation but waits for safety. Override on the same
                // source with the player's actual command, then delegate.
                if(w.Receiver!=near.Id || w.Cargo!=7 || w.RouteHeld &&
                    (w.Path?.Count>0 || w.Standby!=Standby.Unsafe))
                    throw new Exception($"Manual return lost the HQ reservation for {w.Id}: {w.Receiver} instead of {near.Id}, {w.Standby}, held={w.RouteHeld}, from {(w.MapX,w.MapY)} via {(w.TargetX,w.TargetY)}");
                if(!Apply(w.Seat,new Directive(Maneuver.Gather,w.Id,source,flags:OrderFlags.Direct)) ||
                    w.Receiver!=near.Id || !Committed(w) || !(w.Path?.Count>0) || SafeTrip(w,w.Path))
                    throw new Exception($"Direct haul failed for {w.Id} at {(w.TargetX,w.TargetY)}");
                if(!Apply(w.Seat,new Directive(Maneuver.Duty,w.Id,(int)Duty.Alloy)) || Committed(w))
                    throw new Exception("Resuming alloy duty retained the direct order");
                RidgeReturn(w);
                if(w.Receiver!=far || !(w.Path?.Count>0) || !SafeTrip(w,w.Path))
                    throw new Exception("Delegated haul lost the safe depot");
                var threat=RidgeAdd(1,Hull.Patrol,ambush);
                if(!RidgeConvoy.Fits(CurrentPassages,threat.Kind,threat.MapX,threat.MapY) ||
                    !Threat(w.Seat,w.MapX,w.MapY)) throw new Exception("Missing threat to the loaded worker");
                StandingStep();
                if(w.Standby!=Standby.Unsafe || w.Cargo!=7 || w.NodeId!=source || !w.Returning ||
                   w.Receiver>=0 || w.Path?.Count>0) throw new Exception("unsafe loaded worker did not hold");
                units.Remove(threat); units.Remove(flank); units.Remove(guard);
                foreach(var gun in cover) units.Remove(gun);
            }
            int before=stock[w.Seat];
            using (Scenario.TimedGameplay(this,"standing-unsafe-trip"))
            {
                // Retry once on the existing work cadence. Travel precedes work,
                // so the first two steps after the retry must move the load.
                for(int i=0;i<Rate;i++)
                {
                    Step();
                    if(w.Cargo!=7 || w.LoadNode!=source || (w.MapX,w.MapY)!=post.Origin || stock[w.Seat]!=before)
                        throw new Exception("Held cargo moved, changed source or paid before the retry");
                }
                if(w.Receiver!=near.Id || (w.TargetX,w.TargetY)!=homeDoor || !(w.Path?.Count>0) || !SafeTrip(w,w.Path))
                    throw new Exception($"Cleared HQ route changed at {Tick}: expected {near.Id} at {homeDoor}, got {w.Receiver} at {(w.TargetX,w.TargetY)}");
                Step(); Step();
                double moved=Battlefield.Length(w.MapX-post.Origin.X,w.MapY-post.Origin.Y);
                if(w.Receiver!=near.Id || w.Cargo!=7 || !(w.Path?.Count>0) || stock[w.Seat]!=before ||
                    moved<=0 || moved>2.0*w.Speed/Rate+1)
                    throw new Exception($"Last load failed from {(w.MapX,w.MapY)} to {(w.TargetX,w.TargetY)}. HQ {near.Id} yard {far} receiver {w.Receiver} state {w.State} path {w.Path?.Count} cargo {w.Cargo} stock {stock[w.Seat]}/{before}");
                if(!Apply(0,new Directive(Maneuver.Stop,id)) ||
                   !Apply(0,new Directive(Maneuver.Duty,id,(int)Duty.Alloy))) throw new Exception("resume order");
            }
            using (new Scenario.Edit(this)) StandingStep();
            if(w.Cargo!=7 || w.LoadNode!=source || w.Receiver!=near.Id || !w.Returning || remaining[source]!=0 ||
                !(w.Path?.Count>0) || !SafeTrip(w,w.Path) || stock[w.Seat]!=before)
                throw new Exception("stopped load required fresh ore");
            return new { Home=near.Id, Alternate=far, w.Receiver, w.Cargo, w.Returning,
                Source=source, w.LoadNode, Credits=stock[w.Seat]-before };
        }
    }

    public static partial class DuelChecks
    {
        private const string StandingCaseFamily="DuelChecks.StandingChecks.";

        private static Duel.ReturnPost StandingYard(Duel d)
        {
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Standing order opening");
            int worker=Own(d,0,Hull.Worker).Id;
            // Derive a geometrically distinct HQ route, threat and paid yard
            // from this occupied opening. The live receiver and standing
            // orders are exercised only after construction and replay.
            var home=new RidgeSite(Own(d,0,Hull.Base));
            var field=d.TestPhysicalDeposits;
            int gap=home.Scale.Gap(Hull.Worker,Hull.Patrol);
            int patrolGap=home.Scale.Gap(Hull.Patrol,Hull.Patrol);
            int weaponReach=d.Config.Reach(Hull.Patrol);
            double restart=4.0*d.MarchSpeed(worker)/Rate;
            var view=d.View(0);
            int source=RidgeLayout.HomeNode(view.HomePad);
            int middle=RidgeLayout.SlotCount/2;
            (int X,int Y) Door(int slot)
            {
                var pickup=view.Layout.PickupAt(source,slot);
                bool north=home.ToLocal(pickup.X,pickup.Y).Y<0;
                return home.Delivery(Duel.ReceivingLane(home,pickup,north,slot),north);
            }

            // The builder is the carrier. Keep the other occupied turns
            // in the route witness, regardless of which draw placed them.
            var parked=new System.Collections.Generic.List<(int,int,int,int)>();
            foreach(var u in view.Units)
            {
                if(u.Id==worker || !RidgeStats.Mobile(u.Kind) || RidgeStats.Marine(u.Kind)) continue;
                int r=home.Scale.Gap(Hull.Worker,u.Kind)+2;
                parked.Add((u.X-r,u.Y-r,u.X+r,u.Y+r));
            }

            static double Span((int X,int Y) a,(int X,int Y) b) =>
                Battlefield.Length(a.X-b.X,a.Y-b.Y);

            static System.Collections.Generic.IEnumerable<(int X,int Y)> Bays(RidgeSite site) =>
                Enumerable.Range(0,RidgeLayout.SlotCount).SelectMany(i=>new[]{site.Delivery(i,true),site.Delivery(i,false)});

            static bool WorkStand(RidgeMap map,RidgeSite site,(int X,int Y) p) =>
                RidgeConvoy.Fits(map,Hull.Worker,p.X,p.Y) && map.Visible(p.X,p.Y,site.X,site.Y);

            bool Outside((int X,int Y) gun,(int X,int Y) from,(int X,int Y) to) =>
                RidgeFleet.SegmentDistanceSquared(gun.X,gun.Y,from.X,from.Y,to.X,to.Y)>(long)weaponReach*weaponReach;

            var walls=parked.ToArray();
            var lanes=Bays(home).Where(p=>d.OpenProjectStand(Hull.Patrol,p.X,p.Y)).ToArray();
            var frontage=home.WorkFrontage(field).Concat(lanes).Distinct()
                .Where(p=>d.OpenProjectStand(Hull.Patrol,p.X,p.Y)).ToArray();
            var posts=new System.Collections.Generic.List<(Duel.ReturnPost Post,
                System.Collections.Generic.Stack<(int X,int Y)> Route,double Trip)>();

            int sites=0, serviceable=0, geometry=0, hqClear=0, farther=0, safe=0, isolated=0, ingress=0;
            int sampled=0, originClear=0, originRoute=0, covered=0;
            void Posts((int X,int Y) side,(int X,int Y) load,(int X,int Y) ambush,int slot)
            {
                sampled++;
                var door=Door(slot);
                if(!d.OpenForStage(worker,load.X,load.Y) || !d.OpenProjectStand(Hull.Patrol,ambush.X,ambush.Y) ||
                    !field.FireLine(ambush.X,ambush.Y,load.X,load.Y) || !WorkStand(field,home,door)) return;
                originClear++;
                bool Covers((int X,int Y) gun)=>Span(gun,door)<=weaponReach &&
                    field.FireLine(gun.X,gun.Y,door.X,door.Y);
                bool flankCovers=Covers(side);
                var guards=lanes.Where(lane=>Span(lane,side)>=patrolGap &&
                    Outside(lane,load,load) && Outside(side,load,load) &&
                    (flankCovers || Covers(lane))).ToArray();
                if(guards.Length==0) return;
                var route=RidgeConvoy.Plan(field,Hull.Worker,load.X,load.Y,door.X,door.Y,parked);
                if(route is not {Count:>0}) return;
                originRoute++;
                double trip=RidgeStanding.RouteLength(load.X,load.Y,route);
                foreach(var lane in guards)
                {
                    covered++;
                    posts.Add((new Duel.ReturnPost(side,lane,load,ambush,slot),route,trip));
                }
            }

            void Ray((int X,int Y) side,(int X,int Y) towards,int distance,int slot)
            {
                int dx=towards.X-side.X,dy=towards.Y-side.Y;
                double length=Battlefield.Length(dx,dy);
                if(length==0) return;
                (int X,int Y) Out(int mm)=>(side.X+(int)Math.Round(dx*mm/length),
                    side.Y+(int)Math.Round(dy*mm/length));
                Posts(side,Out(distance),Out(distance+gap+1),slot);
            }

            foreach(var side in frontage)
            {
                var wall=home.Nearest(side.X,side.Y);
                Ray(side,(2*side.X-wall.X,2*side.Y-wall.Y),weaponReach+gap,middle);
            }
            var normal=posts.OrderBy(x=>x.Trip).ToArray();
            var crew=Actor(d,0,worker);
            Duel.ReturnPost? station=null;
            double homeTrip=0, yardTrip=0;
            (int X,int Y) yardDoor=default;
            bool Alternate(RidgeSite site,bool align)
            {
                sites++;
                var built=field.WithSites(field.Structures.Append(site).ToArray(),field.Supports);
                var terminals=Bays(site).Concat(Enumerable.Range(0,RidgeSite.Faces).Select(site.Approach))
                    .Distinct().Where(p=>WorkStand(built,site,p)).ToArray();
                if(terminals.Length==0) return false;
                serviceable++;
                var homeStands=Bays(home).Concat(Enumerable.Range(0,RidgeSite.Faces).Select(home.Approach))
                    .Distinct().Where(p=>WorkStand(built,home,p)).ToArray();
                bool Shot((int X,int Y) gun,(int X,int Y) terminal) =>
                    Span(gun,terminal)<=weaponReach && built.FireLine(gun.X,gun.Y,terminal.X,terminal.Y);
                var choices=normal;
                if(align)
                {
                    // Project the loaded start toward actual serviceable
                    // frontage, then test its approach back to the HQ bay
                    // for a real reserved pickup slot on this survey.
                    posts.Clear();
                    foreach(var side in frontage)
                    {
                        var toward=terminals.OrderBy(p=>Span(side,p)).First();
                        if(Span(side,toward)<=weaponReach+gap) continue;
                        for(int slot=0;slot<RidgeLayout.SlotCount;slot++)
                        {
                            Ray(side,toward,weaponReach+gap/2,slot);
                            Ray(side,toward,weaponReach+gap,slot);
                        }
                    }
                    choices=posts.OrderBy(x=>x.Trip).ToArray();
                }
                foreach(var (post,route,trip) in choices)
                {
                    var (side,lane,load,ambush,_)=post;
                    if(!RidgeConvoy.Fits(built,Hull.Patrol,side.X,side.Y) ||
                        !RidgeConvoy.Fits(built,Hull.Patrol,lane.X,lane.Y) ||
                        !RidgeConvoy.Fits(built,Hull.Patrol,ambush.X,ambush.Y) ||
                        !built.FireLine(ambush.X,ambush.Y,load.X,load.Y)) continue;
                    geometry++;
                    var cursor=load;
                    bool ClearLeg((int X,int Y) to)
                    {
                        bool clear=RidgeConvoy.Clear(built,Hull.Worker,cursor.X,cursor.Y,to.X,to.Y);
                        cursor=to;
                        return clear;
                    }
                    if(!route.All(ClearLeg)) continue;
                    hqClear++;
                    double margin=trip+restart;
                    bool TooClose((int X,int Y) end)
                    {
                        if(Span(load,end)>margin) return false;
                        var approach=RidgeConvoy.Plan(built,Hull.Worker,load.X,load.Y,end.X,end.Y);
                        return approach!=null && RidgeStanding.RouteLength(load.X,load.Y,approach)<=margin;
                    }
                    if(terminals.Any(TooClose)) continue;
                    farther++;
                    foreach(var end in terminals)
                    {
                        double length=Span(load,end);
                        bool OutsideFire((int X,int Y) from,(int X,int Y) to) =>
                            Outside(side,from,to) && Outside(lane,from,to);
                        if(!OutsideFire(load,end)) continue;
                        bool direct=RidgeConvoy.Clear(built,Hull.Worker,load.X,load.Y,end.X,end.Y) &&
                            Battlefield.Clear(walls,load.X,load.Y,end.X,end.Y);
                        var waypoints=new[]{end};
                        if(!direct)
                        {
                            if(!align) continue;
                            var way=RidgeConvoy.Plan(built,Hull.Worker,load.X,load.Y,end.X,end.Y,parked);
                            if(way is not {Count:>0}) continue;
                            var here=load;
                            bool SafeLeg((int X,int Y) point)
                            {
                                bool clear=OutsideFire(here,point);
                                here=point;
                                return clear;
                            }
                            if(!way.All(SafeLeg)) continue;
                            length=RidgeStanding.RouteLength(load.X,load.Y,way);
                            waypoints=way.ToArray();
                        }
                        safe++;
                        // Receiving retries the other bays and the side work
                        // stands. Cover every reachable stand before asking
                        // the real standing order to redirect. Use only
                        // physical line of fire, fit and an unobstructed yard
                        // corridor to select these rival positions.
                        var uncovered=homeStands.Where(p=>!Shot(side,p) && !Shot(lane,p) &&
                            RidgeConvoy.Plan(built,Hull.Worker,load.X,load.Y,p.X,p.Y)!=null).ToList();
                        var extra=new System.Collections.Generic.List<(int X,int Y)>();
                        bool AwayFromYard((int X,int Y) gun)
                        {
                            var from=load;
                            foreach(var to in waypoints)
                            {
                                if(!Outside(gun,from,to)) return false;
                                from=to;
                            }
                            return true;
                        }
                        var positions=frontage.Where(gun=>Span(gun,side)>=patrolGap &&
                            Span(gun,lane)>=patrolGap && Span(gun,ambush)>=patrolGap &&
                            RidgeConvoy.Fits(built,Hull.Patrol,gun.X,gun.Y) && AwayFromYard(gun)).ToArray();
                        while(uncovered.Count>0)
                        {
                            var next=positions.Where(gun=>extra.All(g=>Span(g,gun)>=patrolGap))
                                .Select(gun=>(Gun:gun,Covered:uncovered.Count(p=>Shot(gun,p))))
                                .OrderByDescending(proposal=>proposal.Covered).FirstOrDefault();
                            if(next.Covered==0) break;
                            extra.Add(next.Gun);
                            uncovered.RemoveAll(p=>Shot(next.Gun,p));
                        }
                        if(uncovered.Count!=0) continue;
                        isolated++;
                        if(align && !RidgeSiting.WorkFaces(built,site).Any(face=>
                            RidgeConvoy.Plan(built,Hull.Worker,crew.X,crew.Y,face.X,face.Y,parked)!=null)) continue;
                        ingress++;
                        station=post with {Cover=extra.ToArray()};
                        homeTrip=trip;
                        yardTrip=length;
                        yardDoor=end;
                        return true;
                    }
                }
                return false;
            }
            const int localRadius=36000;
            int scaleRadius=4*weaponReach+2*(Math.Max(home.HalfX,home.HalfY)+gap);
            var points=new System.Collections.Generic.List<(int X,int Y)>();
            // Preserve the ordinary close placement sweep, then expand on
            // this heading and physical scale if the occupied shelf requires it.
            foreach(int shift in new[]{0,-6231,5991,-12201,13851}) points.Add((home.X,home.Y+shift-847));
            const int pitch=RidgeMap.ReliefPitch;
            for(int ring=1;ring<=Math.Max(localRadius,scaleRadius)/pitch;ring++)
            for(int x=-ring;x<=ring;x++)
            for(int y=-ring;y<=ring;y++)
                if(Math.Max(Math.Abs(x),Math.Abs(y))==ring)
                    points.Add(home.ToWorld(x*pitch,y*pitch));

            var lots=new System.Collections.Generic.List<RidgeSite>();
            var activePads=new System.Collections.Generic.HashSet<(int X,int Y)>(
                Enumerable.Range(0,view.Layout.ActivePads).Select(view.Layout.Pad));
            bool Search(out (int X,int Y) point)
            {
                foreach(var p in points.Distinct())
                {
                    if(activePads.Contains(p) || RidgeSiting.Probe(view,worker,Hull.Depot,p.X,p.Y).Length!=0) continue;
                    var site=RidgeSiting.Site(view.Layout,0,0,Hull.Depot,p.X,p.Y);
                    if(view.Units.Any(c=>site.Blocks(c.X,c.Y) || site.Blocks(c.TargetX,c.TargetY) ||
                        c.Seat==0 && Duel.BlocksFoundation(site,view.Own,c.Kind,c.X,c.Y,c.Heading))) continue;
                    lots.Add(site);
                    if(!Alternate(site,false)) continue;
                    point=p;
                    return true;
                }
                foreach(var site in lots)
                    if(Alternate(site,true))
                    {
                        point=(site.X,site.Y);
                        return true;
                    }
                point=default;
                return false;
            }
            bool found=Search(out var p);
            string evidence=$"Standing yard {d.BoardCode} draw={d.StartDraw} HQ={(home.X,home.Y)} reach={weaponReach} " +
                $"origins={sampled}/{originClear}/{originRoute}/{covered} siteChecks={sites}/{serviceable} " +
                $"pairs={geometry}/{hqClear}/{farther}/{safe}/{isolated}/{ingress}";
            Require(found,$"{evidence} (geometry, HQ return, farther, safe yard, all HQ stands covered, builder ingress)");
            Console.WriteLine($"{evidence} yard={p} load={station!.Origin} slot={station.Slot} " +
                $"HQ bay={Door(station.Slot)} {homeTrip:F0} mm safe yard bay={yardDoor} {yardTrip:F0} mm " +
                $"restart margin={restart:F0} mm guns={station.Lane} {station.Side} [{string.Join(" ",station.Cover)}]");
            Order(d,0,Maneuver.PlaceDepot,worker,p.X,p.Y);
            var claim=Actor(d,0,worker);
            var face=(claim.TargetX,claim.TargetY);
            Until(d,OrderedTravelTicks(d,0,worker,face)+Rate*60,
                ()=>new Duel.ScenarioPoll(d,0).OwnCount(Hull.Depot)==1,"standing orders builder did not reach the yard");
            int yard=Own(d,0,Hull.Depot).Id;
            Until(d,d.Config.Duration(Hull.Depot),()=>Actor(d,0,yard).BuildTicks==0,"standing orders need completed works");
            Require(At(Actor(d,0,yard),p) && d.View(0).Stock==d.Config.StartAlloy-d.Config.Price(Hull.Depot),
                "works placement or payment");
            return station??throw new InvalidOperationException("Depot lacks a staged HQ return");
        }

        internal sealed record StandingPoint(int X,int Y)
        {
            internal StandingPoint((int X,int Y) point) : this(point.X,point.Y) { }
            internal (int X,int Y) Position => (X,Y);
        }

        internal sealed record StandingYardInputs(int Yard,int Worker,int Slot,StandingPoint Side,StandingPoint Lane,
            StandingPoint Origin,StandingPoint Threat,StandingPoint[] Cover);

        private static Duel OpenStanding(RidgeConfig config,int deployment=0) =>
            Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,
                survey:Scenario.Situation.Proposals(RidgeMap.Reference),deployments:deployment);

        internal static (Duel Game,StandingYardInputs Inputs) AuthorStandingYard()
        {
            var d=OpenStanding(CapacityRules(("startAlloy",1000),("startRare",100),("fog",0)));
            var post=StandingYard(d);
            return (d,new StandingYardInputs(Own(d,0,Hull.Depot).Id,Own(d,0,Hull.Worker).Id,post.Slot,
                new(post.Side),new(post.Lane),new(post.Origin),new(post.Threat),
                post.Cover.Select(point=>new StandingPoint(point)).ToArray()));
        }

        internal static bool AtStandingYardCut(Duel d,StandingYardInputs inputs)
        {
            var view=d.View(0);
            return !d.StagedSource && !d.Solo && d.AllActiveSeatsReady && d.Tick>0 &&
                !d.Config.Fog && d.Config.StartAlloy==1000 && d.Config.StartRare==100 &&
                view.Stock==d.Config.StartAlloy-d.Config.Price(Hull.Depot) && view.Rare==d.Config.StartRare &&
                view.ReportedContact(inputs.Yard) is { Seat:0,Kind:Hull.Depot,BuildTicks:0,Queued:0,Maintain:0 } &&
                view.ReportedContact(inputs.Worker) is { Seat:0,Kind:Hull.Worker,Cargo:0,Duty:Duty.Off } &&
                (uint)inputs.Slot<RidgeLayout.SlotCount && inputs.Cover!=null &&
                inputs.Origin!=null && inputs.Side!=null && inputs.Lane!=null && inputs.Threat!=null &&
                d.OpenForStage(inputs.Worker,inputs.Origin.X,inputs.Origin.Y) &&
                view.Layout.FireLine(inputs.Threat.X,inputs.Threat.Y,inputs.Origin.X,inputs.Origin.Y);
        }

        internal static void VerifyStandingYardHistory(Duel d,RecordedMatch cut)
        {
            VerifyStandingReadyHistory(d,cut,3,staged:false);
            var placed=cut.Input(2);
            var yard=Own(d,0,Hull.Depot);
            Require(placed.Origin==InputOrigin.Player && placed.Seat==0 && placed.Tick==0 && placed.Accepted &&
                placed.Order.Action==Maneuver.PlaceDepot && (placed.Order.X,placed.Order.Y)==(yard.X,yard.Y) &&
                yard.BuildTicks==0 && d.View(0).Stock==d.Config.StartAlloy-d.Config.Price(Hull.Depot),
                "Standing yard lost the accepted placement, completed build or actual debit");
            var end=Scenario.VerifyHistory(cut,null,d.CheckpointTerrain.DepositGround()).VerifiedGame;
            Require(end.SaveState().SequenceEqual(d.SaveState()) && Enumerable.Range(0,d.SeatCount).All(seat=>
                SeatPacket(end.View(seat)).SequenceEqual(SeatPacket(d.View(seat)))),
                "Standing yard opening replay changed the completed receiver or either seat's view");
        }

        internal sealed record StandingObserverInputs(int Requested,int Prospect,int Worker);

        internal static (Duel Game,StandingObserverInputs Inputs) AuthorStandingObserver(bool reversed)
        {
            var survey=RidgeMap.Reference;
            var primary=survey.PairedHomes(0);
            int reverse=RidgeDeployment.PairedDraw(survey,primary.Second,primary.First);
            Require(reverse>0,"Missing reversed homeland assignment");
            int deployment=reversed ? reverse : 0;
            var d=OpenStanding(CapacityRules(("startingGuards",1)),deployment);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"policy ready");
            var v=d.View(0);
            int guard=Own(d,0,Hull.Patrol).Id;
            var home=new RidgeSite(Own(d,0,Hull.Base));
            // Stage reconnaissance after deployment. Far seams can be
            // outside the assigned homeland. Require a real close survey
            // and a sight gap between the HQ and this lone observer.
            int prospect=d.StageRareObserver(v,guard,home);
            var surveyed=d.View(0);
            Require(surveyed.Observed(prospect) && surveyed.Remaining[prospect]>0,"Observer failed to survey the remote seam");
            return (d,new StandingObserverInputs(deployment,prospect,Own(d,0,Hull.Worker).Id));
        }

        internal static bool AtStandingObserverCut(Duel d,StandingObserverInputs inputs,bool reversed)
        {
            var survey=d.CheckpointSurvey;
            var primary=survey.PairedHomes(0);
            int expected=reversed ? RidgeDeployment.PairedDraw(survey,primary.Second,primary.First) : 0;
            var view=d.View(0);
            return d.Tick==0 && d.StagedSource && d.AllActiveSeatsReady && !d.Solo &&
                d.Config.StartingGuards==1 && inputs.Requested==expected && (expected>0)==reversed &&
                (uint)inputs.Prospect<(uint)view.Layout.SiteTotal && view.Observed(inputs.Prospect) &&
                view.Remaining[inputs.Prospect]>0 &&
                view.ReportedContact(inputs.Worker) is { Seat:0,Kind:Hull.Worker,Duty:Duty.Off } && d.SeesRare(0);
        }

        internal sealed record StandingDefenceInputs(int Guard,int X,int Y,int Gap);

        internal static (Duel Game,StandingDefenceInputs Inputs) AuthorStandingDefence()
        {
            var d=OpenStanding(RidgeConfig.Standard);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Standing defence opening");
            var field=d.View(0).Layout;
            int gap=Math.Max(field.Scale.Gap(Hull.Scout,Hull.Patrol),
                Math.Max(field.Scale.Gap(Hull.Worker,Hull.Patrol),field.Scale.Gap(Hull.Patrol,Hull.Patrol)));
            // Stage combat on surveyed ground. Choose by fit, line of
            // sight and retreat clearance before testing threat or duty.
            var (x,y)=OpenStrip(field,2*gap,gap,across:true,accept:(a,b)=>
                d.OpenProjectStand(Hull.Patrol,a-gap,b) && d.OpenProjectStand(Hull.Patrol,a,b) &&
                d.OpenProjectStand(Hull.Worker,a-gap,b+gap) && d.OpenProjectStand(Hull.Scout,a+gap,b) &&
                d.OpenProjectStand(Hull.Scout,a+2*gap,b) && field.FireLine(a-gap,b,a-gap,b+gap) &&
                field.FireLine(a-gap,b,a,b) && field.FireLine(a,b,a+gap,b) &&
                RidgeConvoy.Clear(field,Hull.Scout,a+gap,b,a+2*gap,b));
            return (d,new StandingDefenceInputs(Own(d,0,Hull.Patrol).Id,x,y,gap));
        }

        internal static bool AtStandingDefenceCut(Duel d,StandingDefenceInputs inputs) =>
            d.Tick==0 && !d.StagedSource && d.AllActiveSeatsReady && d.Config.Equals(RidgeConfig.Standard) &&
            inputs.Gap==Math.Max(d.Scale.Gap(Hull.Scout,Hull.Patrol),
                Math.Max(d.Scale.Gap(Hull.Worker,Hull.Patrol),d.Scale.Gap(Hull.Patrol,Hull.Patrol))) &&
            d.View(0).ReportedContact(inputs.Guard) is { Seat:0,Kind:Hull.Patrol } &&
            d.OpenProjectStand(Hull.Patrol,inputs.X-inputs.Gap,inputs.Y) &&
            d.OpenProjectStand(Hull.Scout,inputs.X+2*inputs.Gap,inputs.Y);

        internal sealed record StandingWorkerInputs(int Worker,int Home);

        internal static (Duel Game,StandingWorkerInputs Inputs) AuthorStandingUnknownCarrier()
        {
            var d=OpenStanding(CapacityRules(("startingGuards",0)));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"hidden test ready");
            Order(d,0,Maneuver.Found,0,(int)WorksAction.Commission);
            Require(!d.SeesRare(0),"test needs hidden deposit");
            return (d,new StandingWorkerInputs(Own(d,0,Hull.Worker).Id,Own(d,0,Hull.Base).Id));
        }

        internal static bool AtStandingUnknownCarrierCut(Duel d,StandingWorkerInputs inputs) =>
            d.Tick==0 && !d.StagedSource && d.AllActiveSeatsReady && d.Config.StartingGuards==0 &&
            !d.SeesRare(0) && d.View(0).ReportedContact(inputs.Home) is { Seat:0,Kind:Hull.Base } &&
            d.View(0).ReportedContact(inputs.Worker) is { Seat:0,Kind:Hull.Worker,Cargo:0,Duty:Duty.Off };

        internal static (Duel Game,StandingWorkerInputs Inputs) AuthorStandingServiceReserve()
        {
            var d=OpenStanding(RidgeConfig.Standard);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Standing service opening");
            int worker=Own(d,0,Hull.Worker).Id,home=Own(d,0,Hull.Base).Id;
            d.PatchSite(worker,home);
            return (d,new StandingWorkerInputs(worker,home));
        }

        internal static bool AtStandingServiceReserveCut(Duel d,StandingWorkerInputs inputs)
        {
            var view=d.View(0);
            return d.Tick==0 && d.StagedSource && d.AllActiveSeatsReady &&
                d.Config.Equals(RidgeConfig.Standard) && view.Stock==d.Config.StartAlloy &&
                view.ReportedContact(inputs.Worker) is { Seat:0,Kind:Hull.Worker,Duty:Duty.Off } &&
                view.ReportedContact(inputs.Home) is { Seat:0,Kind:Hull.Base } home &&
                home.Health==home.Maximum-3*d.Config.RepairAmount;
        }

        private static void VerifyStandingReadyHistory(Duel d,RecordedMatch cut,int count,bool staged)
        {
            Require(cut.StartTick==0 && cut.EndTick==d.Tick && cut.InputCount==count &&
                !cut.StagedAtStart && cut.Staged==staged,"Standing cut lost its original opening");
            for(int seat=0;seat<2;++seat)
            {
                var ready=cut.Input(seat);
                Require(ready.Origin==InputOrigin.Player && ready.Seat==seat && ready.Tick==0 &&
                    ready.Accepted && ready.Order.Same(Ready),"Standing cut lost an original readiness order");
            }
        }

        internal static void VerifyStandingDefenceHistory(Duel d,RecordedMatch cut) =>
            VerifyStandingReadyHistory(d,cut,2,staged:false);

        internal static void VerifyStandingFixtureHistory(Duel d,RecordedMatch cut)
        {
            VerifyStandingReadyHistory(d,cut,3,staged:true);
            var fixture=cut.Input(2);
            Require(fixture.Origin==InputOrigin.Fixture && fixture.Seat==-1 && fixture.Tick==0 &&
                fixture.Accepted && fixture.Data!=null,"Standing cut lost the original physical placement");
        }

        internal static void VerifyStandingCarrierHistory(Duel d,RecordedMatch cut)
        {
            VerifyStandingReadyHistory(d,cut,3,staged:false);
            var found=cut.Input(2);
            Require(found.Origin==InputOrigin.Player && found.Seat==0 && found.Tick==0 && found.Accepted &&
                found.Order.Same(new Directive(Maneuver.Found,0,(int)WorksAction.Commission)),
                "Standing carrier cut lost the original kiln commission");
        }

        internal static void StandingChecks()
        {
            foreach(var family in StandingFamilies()) Scenario.Probe(family.Test,family.Name);
            Console.WriteLine("PASS Ridge owner policies, shared live/paid target, replacement, guard, scout, cargo, safer receiver, unsafe hold, last load and service reserve");
        }

        internal static IEnumerable<Checks.Family> StandingFamilies()
        {
            const string prefix=StandingCaseFamily;
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                int bank=seat;
                yield return Checks.Family.Probe(()=>CheckStandingServiceSight(bank),prefix+$"ServiceSight.{bank}");
                foreach(bool ammunition in new[]{false,true})
                {
                    string kind=ammunition ? "Ammunition" : "Repair";
                    yield return Checks.Family.Probe(()=>CheckStandingServiceCompetition(bank,ammunition),
                        prefix+$"ServiceCompetition.{kind}.{bank}");
                    yield return Checks.Family.Probe(()=>CheckStandingServiceDemand(bank,ammunition),
                        prefix+$"ServiceDemand.{kind}.{bank}");
                }
            }
            yield return Checks.Family.Probe(CheckStandingRecruitment,prefix+"PaidRecruitmentReplacement");
            yield return Checks.Family.Probe(CheckStandingDefence,prefix+"StandingDefence");
            yield return Checks.Family.Probe(CheckStandingUnsafeTrip,prefix+"UnsafeTrip");
            yield return Checks.Family.Probe(()=>CheckStandingSurveyedThreat(false),prefix+"SurveyedThreatAssigned");
            yield return Checks.Family.Probe(()=>CheckStandingSurveyedThreat(true),prefix+"SurveyedThreatReversed");
            yield return Checks.Family.Probe(CheckStandingUnknownCarrier,prefix+"UnknownAndLoadedCarrier");
            yield return Checks.Family.Probe(CheckStandingServiceReserve,prefix+"ServiceReserveOverride");
        }

        private const string StandingOutcomePrefix="RIDGE_SCENARIOS."+StandingCaseFamily;

        internal sealed record CheckStandingServiceSightOutputs();

        private static void CheckStandingServiceSight(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "standing-service-sight-0",
                1 => "standing-service-sight-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (sight,values)=Scenario.Situation.LoadTimeline<CheckStandingServiceSightOutputs>(__preparedRecipe);
            var field=sight.TestPhysicalDeposits;
            int step=(seat==0 ? -1 : 1)*field.Scale.Gap(Hull.Scout,Hull.Patrol);
            var contact=OpenStrip(field,2*Math.Abs(step),Math.Abs(step),across:true,accept:(a,b)=>
                sight.OpenProjectStand(Hull.Patrol,a,b) && sight.OpenProjectStand(Hull.Scout,a+step,b) &&
                sight.OpenProjectStand(Hull.Scout,a+2*step,b) && field.FireLine(a,b,a+step,b) &&
                RidgeConvoy.Clear(field,Hull.Scout,a+step,b,a+2*step,b));
            Scenario.ObserveOutcome($"StandingChecks/ServiceSight/seat-{seat}",sight.ServiceSight(seat,contact),casePrefix:StandingOutcomePrefix);
            Console.WriteLine($"PASS Standing ServiceSight seat-{seat}: armed contact recalled scout, two distinct service warnings");
        }

        internal sealed record CheckStandingServiceCompetitionOutputs();

        private static void CheckStandingServiceCompetition(int seat,bool ammunition)
        {
            string __preparedRecipe=(seat,ammunition) switch
            {
                (0,false) => "standing-service-competition-repair-0",
                (0,true) => "standing-service-competition-ammunition-0",
                (1,false) => "standing-service-competition-repair-1",
                (1,true) => "standing-service-competition-ammunition-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (match,values)=Scenario.Situation.LoadTimeline<CheckStandingServiceCompetitionOutputs>(__preparedRecipe);
            string kind=ammunition ? "ammunition" : "repair";
            Scenario.ObserveOutcome($"StandingChecks/ServiceCompetition-{kind}/seat-{seat}",
                match.ServiceCompetition(seat,ammunition),casePrefix:StandingOutcomePrefix);
            Console.WriteLine($"PASS Standing ServiceCompetition-{(ammunition ? "ammunition" : "repair")} seat-{seat}: one roster pass, claim tie order, cancellation and unsafe release");
        }

        internal sealed record CheckStandingServiceDemandOutputs();

        private static void CheckStandingServiceDemand(int seat,bool ammunition)
        {
            string __preparedRecipe=(seat,ammunition) switch
            {
                (0,false) => "standing-service-demand-repair-0",
                (0,true) => "standing-service-demand-ammunition-0",
                (1,false) => "standing-service-demand-repair-1",
                (1,true) => "standing-service-demand-ammunition-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (match,values)=Scenario.Situation.LoadTimeline<CheckStandingServiceDemandOutputs>(__preparedRecipe);
            string kind=ammunition ? "ammunition" : "repair";
            Scenario.ObserveOutcome($"StandingChecks/ServiceDemand-{kind}/seat-{seat}",
                match.ServiceDemand(seat,ammunition),casePrefix:StandingOutcomePrefix);
            Console.WriteLine($"PASS Standing ServiceDemand-{(ammunition ? "ammunition" : "repair")} seat-{seat}: shared roster, sixteen warnings and budget refusals");
        }

        private static void CheckStandingRecruitment()
        {
            const string id="standing-yard-paid";
            var (d,inputs)=Scenario.Situation.Load<StandingYardInputs>(id,startGameplay:false);
            int home=Own(d,0,Hull.Base).Id,worker=inputs.Worker;
            int yard=inputs.Yard,available=d.Config.StartAlloy-d.Config.Price(Hull.Depot);
            int guard=Own(d,0,Hull.Patrol).Id, count=d.Config.StartingGuards+1;
            int node=RidgeLayout.HomeNode(d.View(0).HomePad);
            int recruitDebit;
            int Queued() => Actor(d,0,home).Queued+Actor(d,0,yard).Queued;
            using (Scenario.TimedGameplay(d,"standing-paid-recruitment"))
            {
                byte[] guest=SeatPacket(d.View(1));
                Order(d,0,Maneuver.Reserve,0,available,d.Config.StartRare);
                Order(d,0,Maneuver.Maintain,home,(int)Hull.Patrol,count);
                Order(d,0,Maneuver.Maintain,yard,(int)Hull.Patrol,count);
                Order(d,0,Maneuver.RallyNode,home,node);
                Order(d,0,Maneuver.Stance,guard,(int)FirePolicy.Hold);
                Order(d,0,Maneuver.Duty,worker,(int)Duty.Alloy);
                Require(guest.SequenceEqual(SeatPacket(d.View(1))),"private standing instructions leaked under open vision");
                SeatPacket(d.View(0));
                Require(!d.Apply(1,new Directive(Maneuver.Duty,worker,(int)Duty.Alloy)) &&
                    !d.Apply(0,new Directive(Maneuver.Stance,guard,256)) &&
                    !d.Apply(0,new Directive(Maneuver.Duty,guard,(int)Duty.Alloy)) &&
                    !d.Apply(0,new Directive(Maneuver.Reserve,0,RidgeStanding.ReserveMax+1,0)) &&
                    !d.Apply(0,new Directive(Maneuver.Maintain,home,(int)Hull.Heavy,count)) &&
                    !d.Apply(0,new Directive(Maneuver.Maintain,home,(int)Hull.Patrol,d.Config.Capacity+1)),
                    "foreign, out-of-bounds or locked standing order");
                Order(d,0,Maneuver.Stop,worker);
                d.Step();
                Require(Actor(d,0,home).Standby==Standby.Budget && Actor(d,0,yard).Standby==Standby.Budget,"reserve not enforced");
                // A reserve may exceed inventory. It must not block units that
                // only cost the other currency.
                Order(d,0,Maneuver.Reserve,0,0,150);
                Until(d,Rate,()=>Queued()>0,"no automatic payment");
                Require(Queued()==1 && d.View(0).Stock==available-d.Config.Price(Hull.Patrol),"producer double-spend");
                recruitDebit=available-d.View(0).Stock;
                Order(d,0,Maneuver.Maintain,home,(int)Hull.Patrol,0);
                Require(Queued()==1 && Actor(d,0,home).RallyNode==node,"cancel deleted paid work or independent rally");
                Until(d,Rate*60,()=>Queued()==0,"automatic recruit blocked");
            }
            // Keep the paid recruitment history intact. Only the casualty control injects a loss.
            var terrain=d.CheckpointTerrain.DepositGround();
            var (paid,_)=Scenario.ReplayExport(d,d.Recording!,terrain);
            d=Scenario.Fork(paid,d.Tick,openingTerrain:terrain);
            Scenario.Situation.CompareBranch(id,d,"replayed-replacement");
            Require(d.View(0).Units.Count(u=>u.Seat==0 && u.Kind==Hull.Patrol)==count &&
                Actor(d,0,yard).Maintain==count && Queued()==0,"replayed recruitment or replacement policy");
            using var replacement=Scenario.TimedGameplay(d,"standing-paid-replacement");
            d.StrikeSite(guard);
            Until(d,Rate,()=>Queued()>0,"lost guard not replaced");
            Require(Actor(d,0,yard).Queued==1 && d.View(0).Stock==available-2*d.Config.Price(Hull.Patrol),"loss payment");
            Order(d,0,Maneuver.Stop,yard);
            Require(Actor(d,0,yard).Maintain==0 && Queued()==1,"stop refunded paid order");
            Scenario.ObserveOutcome("StandingChecks/paid-recruitment-replacement",new { RecruitDebit=recruitDebit,
                TotalDebit=available-d.View(0).Stock, Price=d.Config.Price(Hull.Patrol), Queued=Queued(),
                Actor(d,0,yard).Maintain },casePrefix:StandingOutcomePrefix);
            Console.WriteLine("PASS Standing paid-recruitment-replacement: private standing orders, one reserve-aware debit, replayed recruitment and paid casualty replacement");
        }

        private static void CheckStandingDefence()
        {
            var (d,inputs)=Scenario.Situation.Load<StandingDefenceInputs>("standing-defence",startGameplay:false);
            Scenario.ObserveOutcome("StandingChecks/StandingDefence",d.CheckDefence(inputs.Guard,inputs.X,inputs.Y,inputs.Gap),casePrefix:StandingOutcomePrefix);
            Console.WriteLine("PASS Standing StandingDefence: armed-only and free aim, hold with explicit target, and scout withdrawal");
        }

        private static void CheckStandingUnsafeTrip()
        {
            var (d,inputs)=Scenario.Situation.Load<StandingYardInputs>("standing-yard-paid",startGameplay:false);
            var post=new Duel.ReturnPost(inputs.Side.Position,inputs.Lane.Position,inputs.Origin.Position,
                inputs.Threat.Position,inputs.Slot) { Cover=inputs.Cover.Select(point=>point.Position).ToArray() };
            Scenario.ObserveOutcome("StandingChecks/unsafe-trip",d.CheckUnsafeTrip(inputs.Worker,post),casePrefix:StandingOutcomePrefix);
            Console.WriteLine("PASS Standing unsafe-trip: safe paid receiver, legal direct override, unsafe hold and unchanged loaded retry");
        }

        private static void CheckStandingSurveyedThreat(bool reversed)
        {
            string variant=reversed ? "reversed" : "assigned";
            var (d,inputs)=Scenario.Situation.Load<StandingObserverInputs>($"standing-threat-{variant}",startGameplay:false);
            bool surveyed=d.SeesRare(0);
            Require(surveyed,"test needs forward observer");
            using var gameplay=Scenario.TimedGameplay(d,"standing-surveyed-threat");
            Order(d,0,Maneuver.Duty,inputs.Worker,(int)Duty.Rare);
            d.Step();
            var idle=Actor(d,0,inputs.Worker);
            Require(idle.NodeId<0 && idle.Cargo==0 && idle.Standby==Standby.Unsafe,
                "known deposit beyond sight corridor should hold irrespective of hidden enemy start");
            Scenario.ObserveOutcome($"StandingChecks/surveyed-threat-{variant}",new { Reversed=reversed,
                RareVisible=surveyed, idle.NodeId, idle.Cargo, State=idle.Standby.ToString() },casePrefix:StandingOutcomePrefix);
            Console.WriteLine($"PASS Standing surveyed-threat-{variant}: visible rare deposit did not bypass the unsafe corridor");
        }

        private static void CheckStandingUnknownCarrier()
        {
            var (d,inputs)=Scenario.Situation.Load<StandingWorkerInputs>("standing-unknown-carrier",startGameplay:false);
            int worker=inputs.Worker;
            Require(!d.SeesRare(0),"test needs hidden deposit");
            using var gameplay=Scenario.TimedGameplay(d,"standing-unknown-and-loaded-carrier");
            Order(d,0,Maneuver.Duty,worker,(int)Duty.Rare);
            d.Step();
            Require(Actor(d,0,worker).Standby==Standby.NoWork && Actor(d,0,worker).NodeId<0 &&
                Actor(d,0,worker).Cargo==0,"unobserved remote deposit was exploited");
            var hiddenState=Actor(d,0,worker).Standby;
            Order(d,0,Maneuver.Duty,worker,(int)Duty.Alloy);
            Until(d,Rate*30,()=>Actor(d,0,worker).Cargo>0,"no visible auto pickup");
            int aboard=Actor(d,0,worker).Cargo;
            Order(d,0,Maneuver.Stop,worker);
            Require(Actor(d,0,worker).Duty==Duty.Off && Actor(d,0,worker).Cargo==aboard,"manual stop lost load");
            int stopped=Actor(d,0,worker).Cargo;
            Order(d,0,Maneuver.Duty,worker,(int)Duty.Alloy);
            Until(d,Rate*30,()=>Actor(d,0,worker).Cargo==0,"no automatic return");
            Order(d,0,Maneuver.Gather,worker,RidgeLayout.HomeNode(d.View(0).HomePad));
            Require(Actor(d,0,worker).Duty==Duty.Off,"manual order failed to override");
            var final=Actor(d,0,worker);
            Scenario.ObserveOutcome("StandingChecks/unknown-and-loaded-carrier",new { HiddenState=hiddenState.ToString(),
                Aboard=aboard, Stopped=stopped, final.Cargo, Duty=final.Duty.ToString() },casePrefix:StandingOutcomePrefix);
            Console.WriteLine("PASS Standing unknown-and-loaded-carrier: hidden rare refused, lawful pickup, stop preserved cargo, delivery and manual override");
        }

        private static void CheckStandingServiceReserve()
        {
            var (d,inputs)=Scenario.Situation.Load<StandingWorkerInputs>("standing-service-reserve",startGameplay:false);
            int worker=inputs.Worker,home=inputs.Home;
            int reserve=d.View(0).Stock-d.Config.RepairCost;
            int hp=Actor(d,0,home).Health;
            using var gameplay=Scenario.TimedGameplay(d,"standing-service-reserve-override");
            Order(d,0,Maneuver.Reserve,0,reserve,0);
            Order(d,0,Maneuver.Duty,worker,(int)Duty.Service);
            Until(d,Rate*10,()=>Actor(d,0,home).Health>hp,"service did not repair");
            for(int i=0;i<d.Config.RepairTicks+Rate;i++) d.Step();
            Require(Actor(d,0,home).Health==hp+d.Config.RepairAmount && d.View(0).Stock==reserve &&
                    Actor(d,0,worker).Standby==Standby.Budget,"second patch breached reserve");
            int gain=Actor(d,0,home).Health-hp, held=d.View(0).Stock;
            var holding=Actor(d,0,worker).Standby;
            Order(d,0,Maneuver.Repair,worker,home);
            Until(d,Rate*10,()=>d.View(0).Stock<reserve,"manual service refused override");
            Scenario.ObserveOutcome("StandingChecks/service-reserve-override",new { Gain=gain,
                Amount=d.Config.RepairAmount, Held=held, Reserve=reserve, Stock=d.View(0).Stock,
                State=holding.ToString() },casePrefix:StandingOutcomePrefix);
            Console.WriteLine("PASS Standing service-reserve-override: one paid automatic repair, second held at reserve and manual debit");
        }
    }
}
