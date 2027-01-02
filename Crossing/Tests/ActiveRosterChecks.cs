#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Stage a wounded, empty light machine at a current production
        // exit. The field order, debit and identity transfer remain live.
        internal (int Officer,int Worker) StagePopulationCapture()
        {
            const int seat=0,rival=1;
            ((int X,int Y) Officer,(int X,int Y) Worker)? Stands(RidgeSite post)
            {
                var map=CurrentPassages;
                const int pitch=RidgeSite.Access/2;
                int reach=RidgeActions.RampReach+Scale.Radius(Hull.Bailiff)+Scale.Radius(Hull.Worker);
                for(int slot=0;slot<RidgeSite.ExitCount;slot++)
                {
                    var door=RidgeConvoy.Door(post,Hull.Worker,slot);
                    if(!OpenProjectStand(Hull.Worker,door.X,door.Y) ||
                        !BlocksCivicDoor(map,post,Hull.Worker,Hull.Worker,door.X,door.Y)) continue;
                    var worker=new RidgeSite(0,rival,Hull.Worker,door.X,door.Y,scale:Scale);
                    for(int ring=1;ring*pitch<=reach;ring++)
                    for(int dx=-ring;dx<=ring;dx++)
                    for(int dy=-ring;dy<=ring;dy++)
                    {
                        if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=ring) continue;
                        int x=door.X+dx*pitch,y=door.Y+dy*pitch;
                        if(TargetOverlap(Hull.Bailiff,x,y,Hull.Worker,door.X,door.Y,Scale) ||
                            !OpenProjectStand(Hull.Bailiff,x,y)) continue;
                        var officer=new RidgeSite(0,seat,Hull.Bailiff,x,y,scale:Scale);
                        if(RidgeActions.CivicReach(map,officer,worker,RidgeActions.RampReach))
                            return ((x,y),door);
                    }
                }
                return null;
            }

            var home=SiteOf(Find(FoundingId(seat))!);
            var scene=Stands(home) ?? Stands(FrontierDepot(seat)) ??
                throw new InvalidOperationException($"No supported capture stands at an occupied exit on {layout.Code}");
            return (CivicFixture(seat,Hull.Bailiff,scene.Officer.X,scene.Officer.Y),
                CivicFixture(rival,Hull.Worker,scene.Worker.X,scene.Worker.Y,1));
        }

        // Controlled player movement only. Keep the deployed buildings. A row
        // reserves its whole forward sweep, even if a neighbour has stopped.
        internal (int Seat,Directive Outward,Directive Home)[] StageMovementRoster(int active)
        {
            const Hull kind=Hull.Worker;
            int travel=RidgeWatchWorkload.MovementStrideMm(this)*RidgeWatchWorkload.MovementLegTicks;
            int gap=Scale.Gap(kind,kind),pitch=gap+travel,dx=Math.Max(0,pitch/2-travel);
            int rise=(int)Math.Ceiling(Math.Sqrt((long)gap*gap-(long)dx*dx));
            var lanes=new List<(int Seat,int X,int Y,int Target)>(active);
            int seat=0,remaining=RidgeWatchWorkload.MobileAt(active,SeatCount,seat);
            var deployment=Deployment ?? throw new InvalidDataException("Missing movement deployment.");
            for(int y=layout.Top+gap/2,row=0;y<layout.Bottom && seat<SeatCount;y+=rise,++row)
            for(int offset=(gap+1)/2+(row%2)*(pitch/2);offset+travel<layout.Margin && seat<SeatCount;offset+=pitch)
            for(int sign=-1;sign<=1 && seat<SeatCount;sign+=2)
            {
                int x=RidgeLayout.OriginX+sign*offset,target=x+sign*travel;
                var hq=deployment.Home(seat).Site;
                if(layout.Coast.Island(x,y) || layout.Coast.Island(target,y) ||
                    layout.Coast.Disconnected(x,y,hq.X,hq.Y) ||
                    !RidgeConvoy.Fits(CurrentPassages,kind,x,y) || !RidgeConvoy.Fits(CurrentPassages,kind,target,y) ||
                    !ClearWatchLane(seat,kind,x,y,target,y) || !ClearWatchLane(seat,kind,target,y,x,y))
                    continue;
                lanes.Add((seat,x,y,target));
                if(--remaining==0 && ++seat<SeatCount)
                    remaining=RidgeWatchWorkload.MobileAt(active,SeatCount,seat);
            }
            if(seat!=SeatCount) throw new InvalidDataException($"Insufficient connected worker lanes for seat {seat}.");
            using var edit=new Scenario.Edit(this);
            units.RemoveAll(u=>RidgeStats.Mobile(u.Kind));
            var plan=new (int,Directive,Directive)[active];
            for(int i=0;i<lanes.Count;i++)
            {
                var p=lanes[i];
                int id=RidgeAdd(p.Seat,kind,(p.X,p.Y)).Id;
                plan[i]=(p.Seat,
                    new Directive(Maneuver.March,id,p.Target,p.Y,flags:OrderFlags.Direct),
                    new Directive(Maneuver.March,id,p.X,p.Y,flags:OrderFlags.Direct|OrderFlags.Append));
            }
            InvalidateDerived();
            RefreshBuildings();
            return plan;
        }

        // Measure the deltas of actual opening lifetimes independently of
        // commands and participation. An accepted March can leave a worker
        // stationary, while a completed round trip has zero net displacement.
        internal sealed class MovementProgress
        {
            private readonly List<(ActorKey Key,int X,int Y,int Far,int Previous)> lanes=new();
            internal int Arrivals,Departures;
            internal long DistanceMm;

            internal void Observe(Duel game,int elapsed)
            {
                const int leg=RidgeWatchWorkload.MovementLegTicks;
                if(elapsed==0)
                {
                    foreach(var u in game.units)
                    {
                        if(!RidgeStats.Mobile(u.Kind)) continue;
                        lanes.Add((u.Key,u.MapX,u.MapY,u.MapX,u.MapX));
                    }
                    return;
                }
                int phase=(elapsed-1)%(2*leg)+1;
                for(int i=0;i<lanes.Count;i++)
                {
                    var lane=lanes[i];
                    var u=game.units.Hot.Resolve(lane.Key);
                    // The first measured step supplies orientation. Validate every
                    // stride and the same two endpoints independently of the journal.
                    if(u==null) throw new InvalidDataException($"Lost movement actor in lane {i}.");
                    if(elapsed==1) lane.Far=checked(lane.X+leg*(u.MapX-lane.X));
                    int goal=phase<=leg ? lane.Far : lane.X;
                    if(u.Y!=lane.Y || u.X!=u.MapX || u.Speed<=0 ||
                        Math.Abs(u.X-lane.Previous)*Rate!=u.Speed ||
                        Math.Abs(u.X-goal)>=Math.Abs(lane.Previous-goal) ||
                        u.TargetX!=(phase<leg ? lane.Far : lane.X) || u.TargetY!=lane.Y)
                        throw new InvalidDataException($"Missing stride at tick {game.Tick}, lane {i} " +
                            $"from {lane.Previous},{lane.Y} toward {goal}, got {u?.X},{u?.Y}.");
                    if(lane.Previous==lane.X || lane.Previous==lane.Far) Departures++;
                    if(u.X==goal) Arrivals++;
                    DistanceMm+=Math.Abs(u.MapX-lane.Previous);
                    lane.Previous=u.MapX;
                    lanes[i]=lane;
                }
            }
        }

        // Slot reuse and parked rows must never inflate the opening cohort.
        // Exercise the last occupied handle even when it is beyond Count-1.
        internal void CheckWatchHandles(Duel other)
        {
            var window=new ActivityWindow(this);
            ActorKey last=default;
            foreach(var unit in units)
                if(RidgeStats.Mobile(unit.Kind) && unit.Key.Slot>=last.Slot) last=unit.Key;
            if(last.Generation==0) throw new Exception("Missing mobile handle control.");
            window.Mark(last,Participation.Movement);
            window.Mark(last,Participation.Movement);
            window.Mark(last,Participation.Combat);
            window.Mark(new ActorKey(other.units.Hot,last.Slot,last.Generation),Participation.Directed);
            window.Mark(new ActorKey(units.Hot,last.Slot+1,last.Generation),Participation.Directed);
            window.Mark(new ActorKey(units.Hot,last.Slot,last.Generation+1),Participation.Directed);
            window.Mark(default,Participation.Directed);
            window.FinishStep();
            window.FinishStep();
            window.Mark(last,Participation.Movement);
            window.FinishStep();
            var a=window.Read(this);
            if(a.Movement!=1 || a.Combat!=1 || a.Directed!=0 || a.Economy!=0 || a.Actors!=1 ||
                a.Minimum!=0 || a.Maximum!=1 || a.ActorTicks!=2 || a.Steps!=3)
                throw new Exception("Repeated, foreign, replaced or out-of-range handle counted as new work.");
            var count=window.Population(this);
            if(count.ActorTicks!=2 || count.MobileTicks!=2 || count.BuildingTicks!=0 ||
                count.MovementTicks!=2 || count.CombatTicks!=1 || count.ActiveMinimum!=0 || count.ActiveMaximum!=1)
                throw new Exception("Overlapping roles, idle steps or invalid handles inflated combined activity.");
        }

        // A generic staged archive may contain deliberately relocated sites.
        // It must not pass as the surveyed opening of an integrated workload.
        internal void ShiftWatchHeadquarters()
        {
            using var edit=new Scenario.Edit(this);
            var site=units.Last(u=>u.Kind==Hull.Base);
            site.X++;
            RefreshBuildings();
            InvalidateDerived();
        }

        internal void ObstructWatchCrew(bool overlap)
        {
            using var edit=new Scenario.Edit(this);
            var actor=units.Last(u=>u.Kind==Hull.Worker);
            var blocker=units.First(u=>u.Kind==(overlap ? Hull.Worker : Hull.Base));
            if(overlap)
            {
                actor.X=blocker.X;
                actor.Y=blocker.Y;
            }
            actor.State=Work.Move;
            actor.TargetX=blocker.MapX;
            actor.TargetY=blocker.MapY;
            InvalidateDerived();
        }

        // Stage one paid repair and, optionally, one ready patrol. Every
        // other weapon starts cooling down for the duration of the control.
        // After this cut only Watch drives the decisions, service and volley.
        internal int StageWatchDamageControl(bool fire,int duration)
        {
            using var edit=new Scenario.Edit(this);
            foreach(var actor in units)
                if(actor.Damage>0) actor.Cooldown=actor.Period=duration+1;
            // The first staged patrol rank is contiguous in creation order.
            // Arm one of its two nearest opponents at the formation centre.
            var patrol=units.Where(u=>u.Kind==Hull.Patrol && u.State==Work.Move &&
                Math.Abs(u.TargetX-u.X)==WorkerLaneMm).OrderBy(u=>u.Id).ElementAt(SeatCount/2-1);
            if(fire) patrol.Cooldown=0;
            var site=units.First(u=>u.Kind==Hull.Base);
            var worker=units.Where(u=>u.Seat==site.Seat && u.Kind==Hull.Worker)
                .OrderBy(u=>Distance2(u,site.X,site.Y)).First();
            var point=SiteOf(site).WorkFrontage(CurrentPassages).First(p=>
                RidgeConvoy.Fits(CurrentPassages,worker.Kind,p.X,p.Y) &&
                !Assigned(worker,p.X,p.Y) && units.All(u=>u==worker || !RidgeStats.Mobile(u.Kind) ||
                    Distance2(u,p.X,p.Y)>=(long)Gap(worker,u)*Gap(worker,u)));
            worker.X=point.X;
            worker.Y=point.Y;
            RidgeStop(worker);
            site.Health--;
            InvalidateDerived();
            if(!RepairReach(worker,site) || !Apply(site.Seat,new Directive(Maneuver.Repair,worker.Id,site.Id)))
                throw new InvalidDataException("Could not stage a real repair order.");
            return patrol.Id;
        }

        // One direct leg per clear lane, then alternating queued waypoints.
        // Size for unobstructed motion. Real traffic can delay a leg.
        // Never silently truncate the queue.
        // Authority evidence only. Neither the owner nor a controller can
        // choose an order using these private cross-seat observations.
        internal sealed class RenewalLosses : IDisposable
        {
            private readonly Duel game;
            private readonly HashSet<int> original=new(),fallen=new();
            internal RenewalLosses(Duel game)
            {
                this.game=game;
                foreach(var u in game.units)
                    if(RidgeStats.Mobile(u.Kind)) original.Add(u.Id);
                game.PhaseChanged+=BeforeRemoval;
            }
            private void BeforeRemoval(RidgePhase phase)
            {
                if(phase!=RidgePhase.Casualties) return;
                foreach(var u in game.units)
                    if(u.Health<=0 && original.Contains(u.Id)) fallen.Add(u.Id);
            }
            internal object Read()
            {
                int field=0,housed=0,otherField=0;
                foreach(var u in game.units)
                    if(RidgeStats.Mobile(u.Kind))
                    {
                        if(original.Contains(u.Id)) field++;
                        else otherField++;
                    }
                foreach(var room in game.quarters)
                    foreach(var guest in room.Guests)
                        if(original.Contains(guest.Crew.Id)) housed++;
                int deaths=fallen.Count;
                return new {field,housed,deaths,otherExits=original.Count-field-housed-deaths,otherField};
            }
            public void Dispose() => game.PhaseChanged-=BeforeRemoval;
        }

        internal const int WorkerLaneMm=200;

        internal static int WatchReturns(int distance,int speed,int ticks)
        {
            if(distance<=0 || speed<=0) throw new ArgumentException("Invalid worker lane.");
            long leg=((long)distance*Rate+speed-1)/speed;
            if(ticks<leg*2 || (ticks-1)/leg>DirectiveCodec.QueueLimit)
                throw new ArgumentOutOfRangeException(nameof(ticks),
                    $"Worker shuttles require {leg*2} to {leg*(DirectiveCodec.QueueLimit+1)} ticks at this speed.");
            return (int)((ticks-1)/leg);
        }

        // Exercise the actual private controller cut. A full viewer sees
        // complete queues and can mask a missing pending order in planning.
        internal void CheckCrewOffers(DuelView view)
        {
            var input=ControllerView(view.Seat);
            if(input.Patrol || !SameController(input,view))
                throw new InvalidDataException("Crew planning projection lost private order facts.");
            using var plan=new RidgeOpponent.Decision(input.Rules,null);
            var queued=view.Units.Where(c=>c.Seat==view.Seat && c.Kind==Hull.Worker &&
                c.State==Work.Move && c.Orders.Length>0).Select(c=>c.Id).ToHashSet();
            if(queued.Count==0 || !queued.IsSubsetOf(plan.Team.Select(c=>c.Id)) ||
                plan.Workers.Any(c=>queued.Contains(c.Id)) || !plan.Workers.Any(c=>c.NodeId>=0))
                throw new InvalidDataException("Committed crew offered or founding crews missing.");
        }

        // Exercise both seats in the same preparation cut. Also check the
        // foreign projection when a worker happens to be outside enemy sight.
        internal void CheckMarchOffers(int seat,int eligible,params int[] reserved)
        {
            int enemy=1-seat,owners=(1<<seat)|(1<<enemy);
            var own=View(seat);
            var foe=View(enemy);
            using var cut=controllerScratch.BeginCut(this);
            var input=ControllerView(seat,owners);
            var other=ControllerView(enemy,owners);
            if(input.Patrol || !SameController(input,own) || !SameController(other,foe))
                throw new InvalidDataException($"Wrong crew planning or seat projection at {Tick}.");
            using var plan=new RidgeOpponent.Decision(input.Rules,null);
            if(eligible>0 && !plan.Workers.Any(c=>c.Id==eligible))
                throw new InvalidDataException($"Crew {eligible} unavailable after release.");
            foreach(int id in reserved)
            {
                var crew=plan.Team.Single(c=>c.Id==id);
                var foreign=controllerScratch.Foreign(Find(id)!.Row,crew);
                if(plan.Workers.Contains(crew) || foreign.HasOwnerFacts || foreign.OrderInputs.Length!=0 ||
                    other.Rules.ReportedContact(id)?.HasOwnerFacts==true)
                    throw new InvalidDataException($"Crew {id} reassigned or exposed at {Tick}.");
            }
        }

        // A staged cut begins after the real simultaneous deployment. Keep the
        // headquarters, leads, guards and harvesters. No actor or order is
        // injected once the recording starts.
        internal void StageWatchRoster(int active,bool crossfire,int shuttleTicks=0,bool maneuvers=false,
            int[]? shares=null)
        {
            using var edit=new Scenario.Edit(this);
            int[] need=Enumerable.Range(0,SeatCount)
                .Select(i=>RidgeWatchWorkload.MobileAt(active,SeatCount,i,shares)).ToArray();
            int missing=active;
            // The dense mixed ranks and 200 mm first stride come from the
            // 50k placement control. Resolve actual clearances at this scale.
            const int stride=WorkerLaneMm;
            Hull[] ranks={Hull.Patrol,Hull.Patrol,Hull.Scout,Hull.Worker,
                Hull.Worker,Hull.Worker,Hull.Worker,Hull.Scout,Hull.Worker,
                Hull.Scout,Hull.Heavy,Hull.Worker,Hull.Worker,Hull.Worker,Hull.Worker,Hull.Worker};
            // Keep the rank mix and swept lane spacing. Group like hulls so
            // fewer scouts have to cross a worker queue on their first AI order.
            if(maneuvers) ranks=ranks.GroupBy(k=>k).OrderByDescending(g=>g.Count()).SelectMany(g=>g).ToArray();
            // Opposing patrols prefer a nearby Heavy. Stagger the sides so
            // the same formation works in either direction with two or eight seats.
            Hull[] front={Hull.Heavy,Hull.Patrol,Hull.Patrol,Hull.Worker,Hull.Patrol,
                Hull.Heavy,Hull.Patrol,Hull.Patrol,Hull.Scout,Hull.Patrol};
            var kinds=ranks.Distinct().ToArray();
            var half=kinds.ToDictionary(k=>k,k=>kinds.Max(other=>
                Scale.Gap(k,other)-Scale.Gap(other,other)/2));
            int bucket=kinds.Append(Hull.Lead).Max(k=>kinds.Max(j=>Scale.Gap(k,j)))+2*stride;
            var occupied=new Dictionary<(int,int),List<(Hull Kind,int Left,int Right,int Y)>>();
            bool Reserve(Hull kind,int x,int y,int target,bool commit=true)
            {
                int left=Math.Min(x,target),right=Math.Max(x,target);
                int col=(x-RidgeLayout.MinX)/bucket,row=(y-layout.Top)/bucket;
                for(int i=col-1;i<=col+1;i++)
                for(int j=row-1;j<=row+1;j++)
                {
                    if(!occupied.TryGetValue((i,j),out var lanes)) continue;
                    foreach(var other in lanes)
                    {
                        long dx=Math.Max(0,Math.Max(left-other.Right,other.Left-right));
                        long dy=y-other.Y, gap=Scale.Gap(kind,other.Kind);
                        if(dx*dx+dy*dy<gap*gap) return false;
                    }
                }
                if(!commit) return true;
                if(!occupied.TryGetValue((col,row),out var cell))
                    occupied.Add((col,row),cell=new());
                cell.Add((kind,left,right,y));
                return true;
            }
            foreach(var u in units)
            {
                if(!RidgeStats.Mobile(u.Kind)) continue;
                if(!Reserve(u.Kind,u.MapX,u.MapY,u.MapX))
                    throw new InvalidDataException("Opening crews overlap.");
                need[u.Seat]--;
                missing--;
            }
            if(need.Any(n=>n<1)) throw new ArgumentException("Each seat needs room for a front patrol.");

            // Give the deployed crews first access to their own pickup slots,
            // before the reinforcements arrive. Keep any existing assignments.
            if(maneuvers)
                foreach(var u in units)
                {
                    if(u.Kind!=Hull.Worker || u.State!=Work.Idle) continue;
                    int home=RidgeLayout.HomeNode(homePads[u.Seat]);
                    var gather=new Directive(Maneuver.Gather,u.Id,home,flags:OrderFlags.Direct);
                    if(!Apply(u.Seat,gather,out var result))
                        throw new InvalidOperationException($"Rejected opening harvest for worker {u.Id}, seat {u.Seat} " +
                            $"at ({u.MapX},{u.MapY}) on {BoardCode}, node {home}, tick {Tick}: {result.Stage}/{result.Reason}.");
                }

            var marches=new List<(int Seat,Directive Order)>(missing);
            // The AI shares failed search goals across a seat. An island
            // scout without a ferry can exhaust every goal for its land army.
            // Keep the original ranks, owners and spawn order. Rehome only
            // island lanes after filling the original roster.
            var plan=new List<(int Seat,Hull Kind,int X,int Y,int Target)>(maneuvers ? missing : 0);
            var offshore=kinds.ToDictionary(k=>k,_=>new Queue<int>());
            var widest=kinds.OrderByDescending(k=>half[k]).ToArray();
            int pending=0;
            void Place(int seat,Hull kind,int x,int y,int target)
            {
                var actor=RidgeAdd(seat,kind,(x,y));
                // Stage the last live hit point. Leave armor, cooldown, ammo
                // and all orders alone. Only the simulation can land the hit.
                if(crossfire && kind==Hull.Heavy)
                {
                    if(actor.Health!=actor.Maximum || actor.Maximum<=1 || actor.Pending!=0)
                        throw new InvalidDataException("Expected a healthy newly staged Heavy.");
                    actor.Health=1;
                }
                marches.Add((seat,new Directive(Maneuver.March,actor.Id,target,y,flags:OrderFlags.Direct)));
            }
            bool Add(int seat,Hull kind,int x,int y,int direction)
            {
                int target=x+direction*stride;
                if(!ClearWatchLane(seat,kind,x,y,target,y) || !Reserve(kind,x,y,target)) return false;
                if(maneuvers)
                {
                    if(layout.Coast.Island(x,y))
                    {
                        offshore[kind].Enqueue(plan.Count);
                        pending++;
                    }
                    plan.Add((seat,kind,x,y,target));
                }
                else Place(seat,kind,x,y,target);
                --need[seat];
                --missing;
                return true;
            }

            // Place the whole contested rank together. Prefer an actual open
            // crossing. A survey without one can support the same fight on land.
            int pitch=2*half[Hull.Patrol]+stride;
            int PatrolOffset(int seat)=>(2*seat+1-SeatCount)*pitch/2;
            bool FitsFront(int centre,int y)
            {
                for(int seat=0;seat<SeatCount;seat++)
                {
                    int dx=PatrolOffset(seat),x=centre+dx,target=x+Math.Sign(dx)*stride;
                    if(layout.Coast.Island(x,y) || layout.Coast.Island(target,y) ||
                        !ClearWatchLane(seat,Hull.Patrol,x,y,target,y) ||
                        !Reserve(Hull.Patrol,x,y,target,commit:false)) return false;
                }
                return true;
            }
            (int X,int Y) Front()
            {
                for(int i=0;i<layout.PublicCount;i++)
                {
                    int x=layout.SpanX(i),y=layout.SpanY(i);
                    if(layout.Open(i) && FitsFront(x,y)) return (x,y);
                }
                int step=SeatCount*pitch;
                for(int d=0;d<layout.Bottom-layout.Top;d+=step)
                for(int sign=-1;sign<=1;sign+=2)
                {
                    int y=layout.MainY+sign*d;
                    if(y<=layout.Top || y>=layout.Bottom) continue;
                    for(int r=0;r<layout.LandMargin;r+=step)
                    {
                        if(FitsFront(RidgeLayout.OriginX-r,y)) return (RidgeLayout.OriginX-r,y);
                        if(FitsFront(RidgeLayout.OriginX+r,y)) return (RidgeLayout.OriginX+r,y);
                    }
                }
                throw new InvalidDataException("No clear contested patrol formation.");
            }
            var encounter=Front();
            for(int seat=0;seat<SeatCount;seat++)
            {
                int dx=PatrolOffset(seat);
                if(!Add(seat,Hull.Patrol,encounter.X+dx,encounter.Y,Math.Sign(dx)))
                    throw new InvalidOperationException($"No legal patrol lane for participant {seat}.");
            }

            // Stagger equal-width ranks, reserving the entire forward stride
            // even if a neighbour stops. Finish the rows nearest the crossing
            // first and keep opposing armies away from the opening HQs.
            var rows=new List<(Hull Kind,int Y,int Pitch,int Start)>();
            int cursor=layout.Top,previous=0;
            for(int rank=0;cursor<layout.Bottom;rank++)
            {
                Hull kind=ranks[rank%ranks.Length];
                int radius=crossfire ? half.Values.Max() : half[kind],step=2*radius+stride;
                int y=cursor+radius;
                if(previous==radius)
                {
                    long dx=step/2-stride;
                    y=cursor-radius+(int)Math.Ceiling(Math.Sqrt(4L*radius*radius-dx*dx));
                }
                // A clear sweep can still be outside the survey. Check the
                // rank centre, not just the preceding edge in the loop guard.
                if(y>layout.Bottom) break;
                int start=radius+(rank%2)*(step/2);
                rows.Add((kind,y,step,start));
                previous=radius;
                cursor=y+radius;
            }
            var bases=units.Where(u=>u.Kind==Hull.Base).ToArray();
            int sight=Config.Sight(Hull.Patrol),sector=2*sight;
            // Spread the first ranks across sight bands before closing
            // the intervening gaps. Retain every legal row for the dense rungs.
            var formation=maneuvers
                ? rows.OrderBy(r=>Math.Abs(r.Y-encounter.Y)%sight).ThenBy(r=>Math.Abs(r.Y-encounter.Y))
                : rows.OrderBy(r=>Math.Abs(r.Y-encounter.Y));
            // A single full-width rank can supply an entire small game on
            // a broad coast. Cover a share of every rank in the role
            // cycle before extending it. Retain all candidate lanes,
            // per-role proximity order and swept clearances. Crossfire
            // already interleaves the role cycle across columns.
            int[] directions={-1,1};
            IEnumerable<(Hull Kind,int Y,int Pitch,int Start,int End)> Bands()
            {
                if(crossfire)
                {
                    foreach(var row in formation)
                        yield return (row.Kind,row.Y,row.Pitch,row.Start,layout.LandMargin-stride);
                    yield break;
                }
                var byKind=formation.GroupBy(r=>r.Kind).ToDictionary(g=>g.Key,
                    g=>new Queue<(Hull Kind,int Y,int Pitch,int Start)>(g));
                // Try a complete role cycle before one hull can fill a
                // small cohort. Each column tests both physical directions.
                int slots=Math.Max(1,missing/(ranks.Length*directions.Length));
                int width=Math.Min(sector,slots*rows.Min(r=>r.Pitch));
                var bands=new List<(Hull Kind,int Y,int Pitch,int Start)>();
                for(int first=0;first<rows.Count;first+=ranks.Length)
                {
                    bands.Clear();
                    for(int i=first;i<Math.Min(rows.Count,first+ranks.Length);i++)
                        bands.Add(byKind[ranks[i%ranks.Length]].Dequeue());
                    for(int step=0;step*width<layout.LandMargin;step++)
                    foreach(var row in bands)
                    {
                        int col=(step*width+row.Pitch-1)/row.Pitch;
                        yield return (row.Kind,row.Y,row.Pitch,row.Start+col*row.Pitch,
                            Math.Min(row.Start+(step+1)*width,layout.LandMargin-stride));
                    }
                }
            }
            foreach(var row in Bands())
            {
                if(missing+pending==0) break;
                for(int offset=row.Start;offset<row.End && missing+pending>0;offset+=row.Pitch)
                for(int side=0;side<directions.Length && missing+pending>0;side++)
                {
                    int sign=directions[side];
                    int x=RidgeLayout.OriginX+sign*offset;
                    if(missing==0)
                    {
                        if(layout.Coast.Island(x,row.Y) ||
                            bases.Any(h=>Distance2(h,x,row.Y)<(long)sector*sector)) continue;
                        // A spare wide lane can take a narrower hull only
                        // after checking its real terrain and body clearance.
                        int target=x+sign*stride;
                        foreach(var kind in widest)
                        {
                            if(half[kind]>half[row.Kind] || !offshore[kind].TryPeek(out int index)) continue;
                            int owner=plan[index].Seat;
                            if(!ClearWatchLane(owner,kind,x,row.Y,target,row.Y) || !Reserve(kind,x,row.Y,target)) continue;
                            plan[offshore[kind].Dequeue()]=(owner,kind,x,row.Y,target);
                            --pending;
                            break;
                        }
                        continue;
                    }
                    int column=(offset-row.Start)/row.Pitch;
                    int seat=crossfire ? (side+column)%SeatCount :
                        (side+offset/sector+(row.Y-layout.Top)/sector)%SeatCount;
                    while(need[seat]==0) seat=(seat+1)%SeatCount;
                    // Assign nearby reinforcements to their local garrison.
                    // Sites sharing a neighbourhood cannot host hostile starts.
                    bool near=false, contested=false;
                    foreach(var h in bases)
                    {
                        if(Distance2(h,x,row.Y)>=(long)sector*sector) continue;
                        if(near) { contested=true; break; }
                        seat=h.Seat;
                        near=true;
                    }
                    if(contested || need[seat]==0) continue;
                    Add(seat,crossfire ? front[column%front.Length] : row.Kind,x,row.Y,sign);
                }
            }
            if(missing!=0) throw new InvalidOperationException(
                $"Only {active-missing}/{active} legal mobile lanes on {layout.Code}. Missing per seat {string.Join(',',need)}.");
            if(pending!=0) throw new InvalidOperationException(
                $"Missing {pending} mainland lanes for the original roles on {layout.Code}.");
            foreach(var lane in plan) Place(lane.Seat,lane.Kind,lane.X,lane.Y,lane.Target);
            InvalidateDerived();
            RefreshBuildings();
            int workers=0;
            foreach(var (seat,order) in marches)
            {
                if(!Apply(seat,order)) throw new InvalidOperationException($"Rejected staged march for actor {order.Unit}.");
                if(shuttleTicks==0 || Find(order.Unit) is not { Kind:Hull.Worker } worker) continue;
                int returns=WatchReturns(stride,worker.Speed,shuttleTicks);
                int origin=worker.MapX;
                for(int i=0;i<returns;i++)
                {
                    var leg=new Directive(Maneuver.March,worker.Id,i%2==0 ? origin : order.X,order.Y,
                        flags:OrderFlags.Direct|OrderFlags.Append);
                    if(!Apply(seat,leg) || worker.Orders?.Count!=i+1)
                        throw new InvalidOperationException($"Rejected queued march for worker {worker.Id}.");
                }
                workers++;
            }
            if(shuttleTicks!=0 && workers==0)
                throw new ArgumentException("This roster has no staged worker lanes for shuttles.");
            MarkStagedFixture();
        }
    }

    public static partial class DuelChecks
    {
        // The integrated profile owns the qualification ladder. A smaller
        // installed profile must refuse at admission, before allocating lanes.
        private static void CheckRosterSeats(int participants)
        {
            if(participants!=RidgeCapacity.PairedSeats && participants!=RidgeCapacity.Participants)
                throw new ArgumentOutOfRangeException(nameof(participants));
        }

        // Only this staged fixture starts with exactly one completed HQ per seat.
        // Check the actual deployment separately. The live count must follow
        // construction, casualties and changes of owner throughout play.
        internal static int[] CombinedShares(int total,int participants,int[]? combined=null)
        {
            CheckRosterSeats(participants);
            int minimum=RidgeCapacity.OpeningMobiles(RidgeConfig.Standard)+1; // one AI patrol
            int limit=RidgeCapacity.MobilePerSeat(participants,RidgeCapacity.Default,RidgeConfig.Standard.SiteLimit);
            if(total<(minimum+1L)*participants || total>(limit+1L)*participants)
                throw new ArgumentOutOfRangeException(nameof(total),
                    $"Allow a founding HQ and {minimum}–{limit} mobile actors per seat.");
            if(combined!=null && combined.Length!=participants)
                throw new ArgumentException("Provide one combined count per seat.",nameof(combined));
            var shares=new int[participants];
            long assigned=0;
            for(int seat=0;seat<participants;seat++)
            {
                int target=combined?[seat] ?? RidgeWatchWorkload.MobileAt(total,participants,seat);
                if(target<=minimum || target>limit+1L)
                    throw new ArgumentOutOfRangeException(nameof(combined),
                        $"Seat {seat} needs one HQ and {minimum}–{limit} mobile actors.");
                assigned+=target;
                shares[seat]=target-1;
            }
            if(assigned!=total) throw new ArgumentException("Seat counts must sum to the combined total.",nameof(combined));
            return shares;
        }

        private static void CheckCombinedOpening(DuelView full,int[] shares)
        {
            if(!full.IsAllSeatsObserver || full.SeatCount!=shares.Length)
                throw new InvalidDataException("Combined staging requires a complete authority view.");
            var mobile=new int[shares.Length];
            var buildings=new int[shares.Length];
            var seen=new HashSet<int>();
            foreach(var actor in full.Contacts)
            {
                if((uint)actor.Seat>=shares.Length || actor.Id<=0 || !seen.Add(actor.Id) ||
                    actor.Health<=0 || actor.BuildTicks!=0)
                    throw new InvalidDataException("Incomplete, duplicate or unowned opening actor.");
                if(RidgeStats.Mobile(actor.Kind)) mobile[actor.Seat]++;
                else if(actor.Kind==Hull.Base) buildings[actor.Seat]++;
                else throw new InvalidDataException("Unexpected site in staged combined opening.");
            }
            if(!shares.SequenceEqual(mobile) || buildings.Any(n=>n!=1))
                throw new InvalidDataException("The deployed mobile or headquarters counts differ by seat.");
        }

        private static RidgeConfig RosterRules(int active,int participants,bool computers,
            int[]? shares=null)
        {
            CheckRosterSeats(participants);
            var standard=RidgeConfig.Standard;
            int limit=RidgeCapacity.MobilePerSeat(participants,RidgeCapacity.Default,RidgeConfig.Standard.SiteLimit);
            if(active/participants<RidgeCapacity.OpeningMobiles(standard)+(computers ? 1 : 0) ||
                active>(long)participants*limit) throw new ArgumentOutOfRangeException(nameof(active),
                $"Need a full deployment per seat and a front patrol for AI. Installed limit is {limit} per seat.");
            int capacity=RidgeWatchWorkload.RequiredCapacity(active,participants,shares);
            if(shares!=null && (!computers || capacity>limit ||
                shares.Any(n=>n<=RidgeCapacity.OpeningMobiles(standard))))
                throw new ArgumentException("Invalid staged mobile seat counts.",nameof(shares));
            if(!standard.TrySet(RidgeConfig.IndexOf("capacity"),capacity,out var rules))
                throw new ArgumentException("Invalid mobile capacity.");
            return rules;
        }

        private static Duel RosterOpening(int active,int participants,bool computers,int[]? shares=null,
            string? depositFixture=null)
        {
            const int seed=ScenarioRules.DefaultSeed;
            var rules=RosterRules(active,participants,computers,shares);
            if(!RidgeMap.TryRollBoard(seed,false,rules.CoverCount,null,out var map))
                throw new InvalidOperationException("No integrated survey.");
            Require(map.SourceSeed is int accepted && map.SameSurvey(RidgeMap.Generate(accepted,false,rules.CoverCount)),
                $"Roster opening lost its generated survey {map.Code}.");
            if(depositFixture!=null) map=Scenario.Situation.DepositSurvey(map,depositFixture,depositFixture);
            var roster=new RidgeRoster(MatchFixtures.People(participants,computers));
            var game=new Duel(new RidgeDeployment(roster,map,rules));
            // Include the committed deployment and first step in every
            // audience before any deliberate combat staging.
            game.OpenAudience();
            return game;
        }

        // Two complete out-and-back trips. Enqueue the return midway
        // through each outbound leg. Renew only once the queue is empty.
        internal static RecordedMatch MovementRoster(int active,int participants,out byte[] bytes,out object reference)
        {
            var game=RosterOpening(active,participants,computers:false);
            CommitRoster(game);
            var plan=game.StageMovementRoster(active);
            game.CheckWatchOpening(active,RidgeController.Human);
            const int leg=RidgeWatchWorkload.MovementLegTicks;
            using var journal=Scenario.Record(game,2*leg,leg,watch:true);
            var live=new Duel.MovementProgress();
            live.Observe(game,0);
            game.StartWatchActivity();
            for(int i=0;i<leg*RidgeWatchWorkload.MovementLegs;i++)
            {
                int phase=i%(2*leg);
                if(phase==0 || phase==leg/2)
                    foreach(var p in plan) Scenario.Order(game,p.Seat,phase==0 ? p.Outward : p.Home);
                game.Step();
                live.Observe(game,i+1);
            }
            var history=journal.Capture();
            bytes=history.Encode();
            reference=MovementReference(bytes,active,participants,game);
            return history;
        }

        internal static object MovementReference(byte[] bytes,int active,int participants,Duel? live=null)
        {
            const int steps=RidgeWatchWorkload.MovementLegTicks*RidgeWatchWorkload.MovementLegs;
            var progress=new Duel.MovementProgress();
            var work=RidgeWatchWorkload.Movement(bytes,active,participants,steps,out var end,progress.Observe);
            int stride=RidgeWatchWorkload.MovementStrideMm(end);
            var a=work.Activity;
            if(a.Minimum!=active || a.Maximum!=active || a.Movement!=active || a.ActorTicks!=(long)active*steps ||
                progress.Arrivals!=work.Players || progress.Departures!=work.Players ||
                progress.DistanceMm!=a.ActorTicks*stride)
                throw new InvalidDataException("Incomplete individual movement or endpoint coverage.");
            var result=WorkloadReference(work,end,live);
            result["version"]=2;
            result.Add("kind","movement");
            result.Add("players",work.Players);
            result.Add("legTicks",RidgeWatchWorkload.MovementLegTicks);
            result.Add("strideMm",stride);
            result.Add("arrivals",progress.Arrivals);
            result.Add("departures",progress.Departures);
            result.Add("distanceMm",progress.DistanceMm);
            return result;
        }

        // The contested opening launches on one step. A swept hit can
        // release an attack on the next, and retargeting needs another.
        private const int CrossfireTicks=3;

        internal static RecordedMatch ActiveRoster(int active,int participants,int ticks,bool crossfire=false,
            bool shuttle=false,bool maneuvers=false,int[]? shares=null,bool harvestRenewal=false)
        {
            if(ticks<(crossfire ? CrossfireTicks : 1)) throw new ArgumentOutOfRangeException(nameof(ticks));
            if(shuttle && crossfire || maneuvers && (shuttle || crossfire))
                throw new ArgumentException("Choose one of worker shuttles, crossfire or maneuvers.");
            return RecordActiveRoster(RosterOpening(active,participants,computers:true,shares:shares),
                active,ticks,crossfire,shuttle,maneuvers,shares,harvestRenewal);
        }

        private static RecordedMatch RecordActiveRoster(Duel game,int active,int ticks,bool crossfire=false,
            bool shuttle=false,bool maneuvers=false,int[]? shares=null,bool harvestRenewal=false)
        {
            game.WatchTick();
            long openingDamage=game.WatchDamage;
            HashSet<int>? founders;
            // A failed staged assignment must retain its private occupied
            // opening. The Watch witness still starts after setup with no inputs.
            var setup=maneuvers ? game.CaptureCheckpoint() : default;
            try
            {
                founders=maneuvers ? game.WatchReport(RidgeWatch.All).Units
                    .Where(c=>c.Kind==Hull.Worker).Select(c=>c.Id).ToHashSet() : null;
                game.StageWatchRoster(active,crossfire,shuttle || maneuvers ? ticks : 0,maneuvers,shares);
                game.CheckWatchOpening(active,shares:shares);
                if(shares!=null) CheckCombinedOpening(game.WatchReport(RidgeWatch.All),shares);
            }
            catch(Exception error) when(maneuvers)
            {
                try
                {
                    using var failedOpening=Scenario.Record(setup.Restore(),watch:true,origin:"Active roster setup");
                }
                catch(Exception captureError) when(captureError is IOException or InvalidDataException or InvalidOperationException)
                {
                    error.Data["SetupRecordingError"]=captureError.Message;
                }
                throw;
            }
            using var recording=Scenario.Record(game,watch:true);
            return RunActiveRoster(game,recording,ticks,openingDamage,crossfire,shuttle || maneuvers,founders,harvestRenewal);
        }

        private static RecordedMatch RunActiveRoster(Duel game,MatchRecording recording,int ticks,long openingDamage,
            bool crossfire,bool workerShuttle,HashSet<int>? founders,bool harvestRenewal,
            HarvestRetargetInputs? retarget=null)
        {
            using var harvest=Scenario.TimedGameplay(game,"harvest-journey",casePrefix:"ACTIVE_ROSTER.HarvestJourney.2");
            for(int i=0;i<ticks && game.Winner<0;i++) game.WatchTick();
            var match=recording.Capture();
            Require(match.StagedAtStart && match.StartTick==1 && match.EndTick-match.StartTick==ticks &&
                game.WatchDamage>openingDamage && match.Inputs.All(i=>
                    i.Origin is InputOrigin.Controller or InputOrigin.Decision),
                "Staged Watch stopped early, had no combat or accepted a non-AI input.");
            if(crossfire) CheckCrossfire(match);
            if(workerShuttle) CheckWorkerShuttle(match,founders);
            if(!harvestRenewal) return match;

            // Keep the original staging and mixed-play cut. Founders can still
            // be walking back to their seam at that cut after a paid delivery.
            int renewalEnd=game.Tick+game.Config.GatherTicks+game.Config.ThinkTicks;
            while(game.Tick<renewalEnd && game.Winner<0) game.WatchTick();
            Require(game.Tick==renewalEnd,"Watch ended before the harvest renewal observation.");
            CheckRenewals(RecordedMatch.Read(recording.Capture().Encode()),ticks,recording,game,retarget);
            return recording.Capture();
        }

        // Private mixed control. The game owns every step and action. Explicit
        // human seats also ask the normal scenario planners to play every turn.
        // An accepted planner assignment withdraws the worker permanently.
        // Reserve the same finite player window as the independent
        // movement control. Use the mixed formation's existing short lanes.
        private const int RenewalWindow=RidgeWatchWorkload.MovementLegTicks*RidgeWatchWorkload.MovementLegs;
        private static int RenewalLegTicks(Duel game)
        {
            int stride=RidgeWatchWorkload.MovementStrideMm(game);
            if(Duel.WorkerLaneMm%stride!=0)
                throw new InvalidDataException("A worker leg must finish in whole strides.");
            return Duel.WorkerLaneMm/stride;
        }
        private static int RenewalOpeningTicks(Duel game,int ticks)
        {
            int leg=RenewalLegTicks(game);
            int initial=ticks-RenewalWindow;
            if(initial<2*leg || initial%(2*leg)!=0 || RenewalWindow%(2*leg)!=0)
                throw new ArgumentException($"Renewals need at least {RenewalWindow+2*leg} steps in complete {2*leg}-step trips.");
            Duel.WatchReturns(Duel.WorkerLaneMm,game.Config.Speed(Hull.Worker,game.Participants[0].Faction),initial);
            return initial;
        }

        private sealed class Renewals
        {
            private sealed class Lane
            {
                internal readonly int Seat,Home,Y,Far;
                internal bool Away,Issued;
                internal Lane(Contact c) { Seat=c.Seat; Home=c.X; Y=c.Y; Far=c.TargetX; }
            }
            private readonly Dictionary<int,Lane> lanes=new();
            private readonly int duration;
            private readonly HashSet<int> workers=new(),assigned=new();
            internal int WorkerLanes => workers.Count;
            internal int Assigned => assigned.Count;
            internal readonly int Leg,Opening;
            internal int Trip => 2*Leg;
            internal readonly List<(int Tick,int Started,int Completed)> Rounds=new();
            internal int Issued,Refused,Reassigned;
            internal Renewals(Duel game,int active,int ticks)
            {
                Leg=RenewalLegTicks(game);
                Opening=RenewalOpeningTicks(game,ticks);
                duration=ticks;
                game.CheckWatchOpening(active,RidgeController.Human);
                int distance=Duel.WorkerLaneMm;
                for(int seat=0;seat<game.SeatCount;seat++)
                {
                    var p=game.Participants[seat];
                    if(p.Team!=seat || p.Control!=0 || p.Sight!=0 || p.Neutral!=0)
                        throw new InvalidDataException("Expected independent seats without grants.");
                    foreach(var c in game.View(seat).Contacts)
                    {
                        if(c.Seat!=seat || c.Kind!=Hull.Worker || c.State!=Work.Move) continue;
                        if(Math.Abs(c.X-c.TargetX)!=distance || c.Y!=c.TargetY ||
                            c.Orders.Length!=Opening/Leg-1)
                            throw new InvalidDataException($"Worker lane {c.Id} has the wrong distance or queue.");
                        for(int i=0;i<c.Orders.Length;i++)
                            if(!c.Orders[i].Equals(new Directive(Maneuver.March,c.Id,i%2==0 ? c.X : c.TargetX,
                                c.Y,flags:OrderFlags.Direct|OrderFlags.Append)))
                                throw new InvalidDataException($"Unexpected worker waypoint {c.Id} at {i}.");
                        lanes.Add(c.Id,new Lane(c));
                        workers.Add(c.Id);
                    }
                }
                if(WorkerLanes==0) throw new InvalidDataException("No mixed worker lanes to renew.");
            }

            internal void Planner(in MatchInput input)
            {
                if(input.Origin!=InputOrigin.Controller || !input.Accepted || !workers.Contains(input.Order.Unit)) return;
                assigned.Add(input.Order.Unit);
                if(!lanes.TryGetValue(input.Order.Unit,out var lane)) return;
                if(lane.Seat!=input.Seat) throw new InvalidDataException("Wrong planner assigned a worker.");
                lanes.Remove(input.Order.Unit);
                Reassigned++;
            }

            // Read the owner's own worker only. Seeing both endpoints is
            // required for another job. Do not retry a refusal or a slowdown.
            internal void Sample(Duel game,int elapsed,Func<int,Directive,bool> issue)
            {
                if(elapsed<Opening-Leg || elapsed%Leg!=0) return;
                bool atHome=elapsed%Trip==0;
                int started=0,completed=0;
                for(int seat=0;seat<game.SeatCount;seat++)
                {
                    if(!game.InPlay(seat)) continue;
                    var view=game.View(seat);
                    foreach(var c in view.Contacts)
                    {
                        if(c.Seat!=seat || !lanes.TryGetValue(c.Id,out var lane)) continue;
                        if(c.Kind!=Hull.Worker || c.Seat!=lane.Seat || c.Health<=0)
                            throw new InvalidDataException($"Worker identity differs for {c.Id}.");
                        bool arrived=atHome ? lane.Away && c.X==lane.Home && c.State==Work.Idle &&
                            c.Orders.Length==0 && c.NodeId<0 && c.WorkTicks==0 && c.ResupplyId<=0 && c.Cargo==0 :
                            c.X==lane.Far;
                        if(!arrived || c.Y!=lane.Y)
                        {
                            lanes.Remove(c.Id);
                            continue;
                        }
                        if(!atHome) { lane.Away=true; continue; }
                        lane.Away=false;
                        if(lane.Issued) completed++;
                        if(duration-elapsed<Trip) continue;
                        bool Send(int x,OrderFlags flag)
                        {
                            Issued++;
                            return issue(seat,new Directive(Maneuver.March,c.Id,x,lane.Y,flags:flag));
                        }
                        if(!Send(lane.Far,OrderFlags.Direct) ||
                            !Send(lane.Home,OrderFlags.Direct|OrderFlags.Append))
                        {
                            Refused++;
                            lanes.Remove(c.Id);
                            continue;
                        }
                        lane.Issued=true;
                        started++;
                    }
                }
                if(atHome) Rounds.Add((game.Tick,started,completed));
            }
        }

        private static RecordedMatch RunRenewal(Duel game,int active,int steps,int? snapshotEvery=null,
            int? fingerprintEvery=null,string timingBranch="renewal-source")
        {
            var jobs=new Renewals(game,active,steps);
            int[] planners=Enumerable.Range(0,game.SeatCount).ToArray();
            using var journal=Scenario.Record(game,snapshotEvery,fingerprintEvery,watch:true);
            long optional=2L*jobs.WorkerLanes*((steps-jobs.Opening)/jobs.Trip);
            if(optional>journal.RemainingEntries)
                Console.Error.WriteLine($"All-survivor plan could request {optional} player commands. " +
                    $"Only {journal.RemainingEntries} journal entries remain before controller inputs and marks.");
            game.StartWatchActivity();
            using var gameplay=Scenario.TimedGameplay(game,timingBranch,casePrefix:"ACTIVE_ROSTER.Renewal");
            for(int i=0;i<steps;i++)
            {
                int before=game.Tick,start=journal.InputCount;
                game.ThinkSelectedControllers(planners);
                for(int n=start;n<journal.InputCount;n++) jobs.Planner(journal.Input(n));
                bool Send(int seat,Directive order)
                {
                    int remaining=order.Flags.HasFlag(OrderFlags.Append) ? 1 : 2;
                    if(journal.RemainingEntries<remaining ||
                        journal.RemainingBytes<remaining*(RecordedMatch.InputBytes+DirectiveCodec.Size))
                        throw new InvalidDataException($"No journal room for the worker job at tick {before}.");
                    return game.Apply(seat,order);
                }
                jobs.Sample(game,i,Send);
                game.Step();
                if(game.Tick!=before+1 || game.Winner!=RidgeOutcome.Playing || journal.Error!=null)
                    throw new InvalidDataException($"Incomplete mixed recording at {game.Tick}. {journal.Error}");
            }
            return journal.Capture();
        }

        private static Duel StageRenewalRoster(int active,int seats,int steps,string? depositFixture=null)
        {
            var game=RosterOpening(active,seats,computers:false,depositFixture:depositFixture);
            CommitRoster(game);
            game.StageWatchRoster(active,false,RenewalOpeningTicks(game,steps),maneuvers:true);
            return game;
        }

        internal static byte[] PrepareRenewalRoster(int active,int seats,int steps,int snapshotEvery,int fingerprintEvery,
            string depositFixture)
        {
            var game=StageRenewalRoster(active,seats,steps,depositFixture);
            var bytes=RunRenewal(game,active,steps,snapshotEvery,fingerprintEvery).Encode();
            RenewalReference(bytes,active,game);
            return bytes;
        }

        internal static RecordedMatch RenewalRoster(int active,int seats,int steps,out byte[] bytes,out object reference,
            byte[]? openingBytes=null)
        {
            var opening=openingBytes==null ? null : RecordedMatch.Read(openingBytes);
            Duel game;
            if(opening==null)
            {
                game=StageRenewalRoster(active,seats,steps);
            }
            else
            {
                var rules=RosterRules(active,seats,computers:false);
                const int seed=ScenarioRules.DefaultSeed;
                if(!opening.StagedAtStart || opening.StartTick!=1 || opening.Marks[0].Applied!=0 ||
                    opening.EndTick-opening.StartTick!=steps || opening.Seed!=seed ||
                    opening.GuardSpeedMmPerSecond!=Duel.GuardProjectileSpeed.Initial)
                    throw new InvalidDataException("Expected the staged renewal recording and its original work interval.");
                game=opening.Open(opening.StartTick,0).VerifiedGame;
                var roster=new RidgeRoster(MatchFixtures.People(seats,computers:false));
                if(!game.Participants.SameAs(roster) || !game.Config.Equals(rules) || !game.CanWatch ||
                    !game.AllActiveSeatsReady || !game.CheckpointTerrain.HasPrivateDeposits ||
                    !game.CheckpointSurvey.MatchesDraw(seed,compact:false,rules.CoverCount))
                    throw new InvalidDataException("Renewal opening differs from the requested roster, rules or survey.");
            }
            var history=RunRenewal(game,active,steps,opening?.SnapshotEvery,opening?.FingerprintEvery);
            bytes=history.Encode();
            reference=RenewalReference(bytes,active,game);
            if(openingBytes!=null && !bytes.AsSpan().SequenceEqual(openingBytes))
                throw new InvalidDataException("Regenerated renewal commands, AI decisions or outcomes differ.");
            return history;
        }

        internal static void FreshRenewal(byte[] bytes,int active)
        {
            var original=RecordedMatch.Read(bytes);
            var live=original.Fork(original.StartTick,0);
            var fresh=RunRenewal(live,active,original.EndTick-original.StartTick,
                original.SnapshotEvery,original.FingerprintEvery,timingBranch:"renewal-fresh");
            if(!fresh.Encode().AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("Regenerated renewal commands, AI decisions or outcomes differ.");
        }

        // Validate recorded input order against the observed authorized cut.
        // MatchCursor performs all command work, including march preparation.
        internal static object RenewalReference(byte[] bytes,int active,Duel? live=null)
        {
            var history=RecordedMatch.Read(bytes);
            int ticks=history.EndTick-history.StartTick;
            var cursor=history.Open(history.StartTick,0);
            var game=cursor.Game;
            int seats=game.SeatCount;
            CheckRosterSeats(seats);
            if(!history.StagedAtStart || history.StartTick!=1 ||
                history.Marks[0].Applied!=0 || game.Participants.Paired || !game.CanWatch || !game.AllActiveSeatsReady ||
                game.Config.Capacity!=RidgeWatchWorkload.MobileAt(active,seats,0))
                throw new InvalidDataException("Expected a staged mixed opening at the first tick.");
            var jobs=new Renewals(game,active,ticks);
            var opening=game.WatchReport(RidgeWatch.All);
            var founders=opening.Units.Where(c=>c.Kind==Hull.Worker && c.State==Work.Gather).Select(c=>c.Id).ToHashSet();
            var homes=opening.Units.Where(c=>c.Kind==Hull.Base).ToDictionary(c=>c.Seat);
            foreach(var actor in opening.Units)
                if(RidgeStats.Mobile(actor.Kind)) CheckLandAccess(opening.Layout.Coast,actor.X,actor.Y,homes[actor.Seat]);
            var owners=Enumerable.Range(0,seats).ToArray();
            int[] Credits() => owners.Select(s=>game.View(s).Delivered).ToArray();
            int[] baseline=Credits();
            int decisions=0,controllers=0,refused=0,players=0,firstPlayer=0;
            using var deaths=new Duel.RenewalLosses(game);
            var perStep=new int[ticks];
            long prior=0;
            game.StartWatchActivity();
            for(int elapsed=0;elapsed<=ticks;elapsed++)
            {
                int tick=history.StartTick+elapsed;
                int first=history.Position(tick,beforeOrders:true),limit=history.Position(tick);
                cursor.Advance(tick,first);
                if(!ReferenceEquals(cursor.Game,game) || game.Winner!=RidgeOutcome.Playing)
                    throw new InvalidDataException($"Renewal play interrupted at tick {tick}.");
                if(elapsed==jobs.Trip) CheckManeuverWork(history,opening,game.WatchReport(RidgeWatch.All),founders);
                if(elapsed>0)
                {
                    long paid=game.WatchActivity.ActorTicks;
                    perStep[elapsed-1]=checked((int)(paid-prior));
                    prior=paid;
                }
                bool planning=elapsed<ticks && game.Config.AIDue(tick);
                int next=first,decided=0;
                while(next<limit && history.Input(next).Origin!=InputOrigin.Player)
                {
                    var input=history.Input(next++);
                    if(!planning || !game.InPlay(input.Seat))
                        throw new InvalidDataException($"Unexpected planner at tick {tick}.");
                    if(input.Origin==InputOrigin.Decision)
                    {
                        while(decided<seats && !game.InPlay(decided)) decided++;
                        if(input.Seat!=decided++) throw new InvalidDataException("Unexpected AI decision order.");
                        decisions++;
                    }
                    else if(input.Origin==InputOrigin.Controller)
                    {
                        jobs.Planner(input);
                        controllers++;
                        if(!input.Accepted) refused++;
                    }
                    else throw new InvalidDataException($"Unexpected renewal input {input.Origin}.");
                }
                if(planning)
                    for(;decided<seats;decided++) if(game.InPlay(decided))
                        throw new InvalidDataException($"Missing AI decision for seat {decided} at {tick}.");
                if(next>first) cursor.Advance(tick,next);
                bool Recorded(int seat,Directive order)
                {
                    if(next>=limit) throw new InvalidDataException($"Missing player order for {order.Unit}.");
                    var attempt=history.Input(next++);
                    if(attempt.Origin!=InputOrigin.Player || attempt.Seat!=seat ||
                        !attempt.Order.Equals(order) || attempt.Tick!=tick)
                        throw new InvalidDataException($"Unexpected owner or command at tick {tick}, operation {next}.");
                    if(players==0) firstPlayer=tick;
                    players++;
                    return attempt.Accepted;
                }
                jobs.Sample(game,elapsed,Recorded);
                if(next!=limit) throw new InvalidDataException($"Unexpected extra renewal input at tick {tick}.");
            }
            var a=game.WatchActivity;
            var rounds=jobs.Rounds;
            if(cursor.Applied!=history.InputCount || cursor.Applied!=decisions+controllers+players ||
                a.Steps!=ticks || a.Combat==0 || a.Economy==0 || game.WatchDamage==0 ||
                players!=jobs.Issued || rounds.Count(x=>x.Completed>0)<2 || a.Minimum!=perStep.Min() ||
                a.Maximum!=perStep.Max() || a.ActorTicks!=perStep.Sum(x=>(long)x))
                throw new InvalidDataException("Missing mixed work or two completed renewal rounds. "+
                    $"Board {opening.Layout.Code} v{RidgeMap.Version}, active {active}, seats {seats}, "+
                    $"lanes {jobs.WorkerLanes}, reassigned {jobs.Reassigned}, player orders {players}/{jobs.Issued}, "+
                    $"refused {jobs.Refused}, completed rounds {rounds.Count(x=>x.Completed>0)}, "+
                    $"combat {a.Combat}, economy {a.Economy}, damage {game.WatchDamage}, "+
                    $"steps {a.Steps}/{ticks}, applied {cursor.Applied}/{history.InputCount}, "+
                    $"accounted {decisions+controllers+players}, activity {a.Minimum}/{a.Maximum}/{a.ActorTicks} "+
                    $"vs {perStep.Min()}/{perStep.Max()}/{perStep.Sum(x=>(long)x)}.");
            var full=game.WatchReport(RidgeWatch.All);
            string fullHash=RidgeWatchWorkload.ObservationHash(full);
            string[] Packets(Duel source) => owners.Select(seat=>ScenarioFiles.Hash(SeatPacket(source.View(seat)))).ToArray();
            var population=game.WatchPopulation;
            var hashes=new string[seats];
            CheckPopulation(game,population,hashes);
            if(live!=null && (!a.Same(live.WatchActivity) || live.WatchPopulation.Row()!=population.Row() ||
                !live.SaveState().SequenceEqual(game.SaveState()) ||
                RidgeWatchWorkload.ObservationHash(live.WatchReport(RidgeWatch.All))!=fullHash ||
                !hashes.SequenceEqual(Packets(live))))
                throw new InvalidDataException("Renewal replay changed activation, authority or audience.");
            return new {
                version=RenewalReferenceVersion,kind="renewal",active,seats,rate=Duel.Rate,staged=true,controller="Human",planners=owners,
                startTick=history.StartTick,endTick=history.EndTick,applied=history.InputCount,decisions,controllers,
                refusedControllers=refused,players,refusedPlayers=jobs.Refused,workerLanes=jobs.WorkerLanes,
                assignedByAI=jobs.Assigned,withdrawnFromTracker=jobs.Reassigned,legTicks=jobs.Leg,openingTicks=jobs.Opening,
                playerWindow=RenewalWindow,firstPlayerTick=firstPlayer,playerQuietSteps=firstPlayer-history.StartTick,
                cohort=deaths.Read(),perStep,population=PopulationReference(population),
                rounds=rounds.Select(x=>new {tick=x.Tick,started=x.Started,completedEligible=x.Completed}),
                activity=new {movement=a.Movement,combat=a.Combat,economy=a.Economy,directed=a.Directed,
                    sensing=a.Sensing,actors=a.Actors,minimum=a.Minimum,maximum=a.Maximum,steps=a.Steps,actorTicks=a.ActorTicks},
                mobile=full.Units.Count(u=>RidgeStats.Mobile(u.Kind)),damage=game.WatchDamage,
                delivered=Credits().Zip(baseline,(end,start)=>end-start),seed=history.Seed,
                board=game.BoardCode,surveyStamp=full.Layout.Survey.SurveyStamp.ToString("X16",System.Globalization.CultureInfo.InvariantCulture),
                rules=game.Config.Digest,sourceSha256=ScenarioFiles.Hash(bytes).ToLowerInvariant(),
                canonicalHash=history.WorkloadHash(),openingFingerprint=RecordedMatch.Hex(history.Marks[0].Hash),
                finalFingerprint=history.FinalFingerprint,fullHash,seatsHash=hashes
            };
        }

        // Restore before any orders and use the same worker, publication
        // boundary and journal comparison as a staged Watch cycle.
        internal static void CheckFreshRoster(RidgeWatchWorkload workload,Duel replay)
        {
            var live=workload.Open(out var journal);
            using var owner=journal;
            live.PollLive((workload.Activity.Steps*1_000_000L+Duel.Rate-1)/Duel.Rate);
            while(live.Tick<workload.EndTick && !live.Finished)
            {
                live.DrainLive();
                if(live.PollLive(1)<=0) break; // Validate reports the incomplete cursor.
            }
            workload.Validate(live,journal,out _);
            if(workload.FullDigest(live.Observe(RidgeWatch.All))!=workload.FullDigest(replay.WatchReport(RidgeWatch.All)))
                throw new InvalidDataException("Fresh AI changed the Full observation.");
            for(int seat=0;seat<workload.SeatCount;seat++)
                if(!SeatPacket(live.WatchFixture.View(seat)).AsSpan().SequenceEqual(SeatPacket(replay.View(seat))))
                    throw new InvalidDataException($"Fresh AI changed private packet {seat}.");
        }

        // Link an ordered launch to a later lethal impact. During that
        // impact step there is no replacement aim. The next step must
        // acquire a new target and submit packed combat words. Only the
        // player can certify Burst.
        private static void CheckCrossfire(RecordedMatch match,RidgeMap? openingTerrain=null)
        {
            var cursor=match.Timeline.Open(match.Timeline.At(match.StartTick,0),openingTerrain);
            var game=cursor.Game;
            var opening=game.WatchReport(RidgeWatch.All);
            var damaged=opening.Units.Where(c=>c.Kind==Hull.Heavy && c.Health==1 && c.Maximum>c.Health)
                .Select(c=>c.Id).ToHashSet();
            var kernel=CandidateKernelChecks.PackedControl();
            game.CandidateKernel=kernel;
            int launch=match.StartTick+1,impact=launch+1,acquire=impact+1;
            if(match.EndTick<acquire)
                throw new InvalidDataException("Missing the step after impact.");
            if(damaged.Count==0)
                throw new InvalidDataException("No damaged Heavies in the staged opening.");
            cursor.Advance(launch,match.Position(launch,beforeOrders:true));
            var fired=game.WatchReport(RidgeWatch.All);
            var directed=match.Inputs.Where(i=>i.Tick==match.StartTick && i.Origin==InputOrigin.Controller &&
                i.Accepted && i.Order.Action==Maneuver.Attack && damaged.Contains(i.Order.X))
                .Select(i=>(i.Order.Unit,i.Order.X)).ToHashSet();
            var aims=fired.Units.Where(c=>c.Kind==Hull.Patrol && directed.Contains((c.Id,c.FiringAt)))
                .ToDictionary(c=>c.Id,c=>c.FiringAt);
            // Instant weapons can damage other targets in this same volley.
            // Only credit casualties linked to these actual Guard launches.
            var rounds=fired.Events.Where(e=>e.Tick==launch && e.Phase==RidgeEventPhase.Launch &&
                aims.ContainsKey(e.Source) && e.Damage==0 && !e.Lethal).ToDictionary(e=>e.Serial,e=>e.Source);
            cursor.Advance(impact,match.Position(impact,beforeOrders:true));
            var arrived=game.WatchReport(RidgeWatch.All);
            var killed=arrived.Events.Where(e=>e.Tick==impact && e.Phase==RidgeEventPhase.Impact &&
                e.Lethal && e.Damage>0 && rounds.TryGetValue(e.LaunchSerial,out int shooter) &&
                aims[shooter]==e.Target).Select(e=>e.Target).ToHashSet();
            var released=aims.Where(p=>killed.Contains(p.Value)).Select(p=>p.Key).ToHashSet();
            void CheckSimultaneous(Contact patrol)
            {
                if(released.Contains(patrol.Id) && patrol.FiringAt>0 && patrol.FiringAt!=aims[patrol.Id])
                    throw new InvalidDataException("A patrol switched targets inside the simultaneous impact step.");
            }
            foreach(var c in arrived.Units) CheckSimultaneous(c);
            long before=kernel.BurstCombatWords;
            cursor.Advance(acquire,match.Position(acquire,beforeOrders:true));
            var next=game.WatchReport(RidgeWatch.All).Units.FirstOrDefault(c=>c.Kind==Hull.Patrol &&
                released.Contains(c.Id) && c.AttackId<=0 && c.FiringAt>0 && !killed.Contains(c.FiringAt));
            if(kernel.Failed || kernel.BurstCombatWords==before || next==null)
                throw new InvalidDataException($"No packed automatic reacquisition after {killed.Count} Heavy losses " +
                    $"and {released.Count} released attacks. Try a larger crossfire roster. {kernel}");
            // Moving the actual new aim back one step must fail.
            RejectRecording(()=>CheckSimultaneous(next),"a replacement target before casualties committed");
        }

        internal const int AIReferenceVersion=4, RenewalReferenceVersion=2;
        private static readonly JsonSerializerOptions PopulationOptions=new() { PropertyNamingPolicy=JsonNamingPolicy.CamelCase };
        private static JsonElement PopulationReference(RidgeWatchPopulation population) =>
            JsonSerializer.SerializeToElement(population,PopulationOptions);

        // Each owner knows its own rows. Counting contacts from every report
        // would also count sightings and allies with delegated command.
        private static void CheckPopulation(Duel game,RidgeWatchPopulation population,string[]? packets=null)
        {
            var seen=new HashSet<int>();
            int mobile=0,buildings=0,foundations=0,queued=0;
            if(population.Seats.Count!=game.SeatCount)
                throw new InvalidDataException("Incomplete population report.");
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var owner=game.View(seat);
                int crew=0,sites=0,begun=0,jobs=0;
                foreach(var actor in owner.Contacts)
                {
                    if(actor.Seat!=seat || actor.Health<=0) continue;
                    if(!seen.Add(actor.Id)) throw new InvalidDataException("Duplicate live actor ID.");
                    if(RidgeStats.Mobile(actor.Kind)) crew++;
                    else if(actor.BuildTicks>0) begun++;
                    else sites++;
                    jobs=checked(jobs+actor.Queued);
                }
                var row=population.Seats[seat];
                if(row.Live!=crew+sites+begun || row.Mobile!=crew || row.Buildings!=sites ||
                    row.Foundations!=begun || row.Queued!=jobs)
                    throw new InvalidDataException($"Population differs from owner {seat} at tick {game.Tick}.");
                mobile+=crew; buildings+=sites; foundations+=begun; queued=checked(queued+jobs);
                if(packets!=null) packets[seat]=ScenarioFiles.Hash(SeatPacket(owner));
            }
            if(population.Live!=seen.Count || population.Complete!=mobile+buildings ||
                population.Mobile!=mobile || population.Buildings!=buildings ||
                population.Foundations!=foundations || population.Queued!=queued)
                throw new InvalidDataException("Live combined roster differs from unique owned rows.");
        }

        // Keep the opening mobile cohort, live field population and actual
        // participation distinct. Only private authority gets all seat rows.
        internal static Dictionary<string,object> WorkloadReference(RidgeWatchWorkload workload,Duel end,Duel? live=null)
        {
            var full=end.WatchReport(RidgeWatch.All);
            var a=workload.Activity;
            string fullHash=workload.FullDigest(full);
            var seats=new string[workload.SeatCount];
            CheckPopulation(end,workload.Population,seats);
            if(live!=null && (!live.WatchActivity.Same(a) || live.WatchPopulation.Row()!=workload.Population.Row() ||
                !live.SaveState().SequenceEqual(end.SaveState()) ||
                RidgeWatchWorkload.ObservationHash(live.WatchReport(RidgeWatch.All))!=fullHash ||
                !Enumerable.Range(0,live.SeatCount).Select(i=>ScenarioFiles.Hash(SeatPacket(live.View(i)))).SequenceEqual(seats)))
                throw new InvalidDataException("Movement replay changed work, authority or an audience.");
            return new Dictionary<string,object> {
                ["version"]=AIReferenceVersion,["active"]=workload.Active,["seats"]=workload.SeatCount,["rate"]=Duel.Rate,
                ["population"]=PopulationReference(workload.Population),
                ["activity"]=new { movement=a.Movement,combat=a.Combat,economy=a.Economy,directed=a.Directed,
                    sensing=a.Sensing,actors=a.Actors,minimum=a.Minimum,maximum=a.Maximum,
                    steps=a.Steps,actorTicks=a.ActorTicks },
                ["startTick"]=workload.StartTick,["endTick"]=workload.EndTick,["firstApplied"]=0,["applied"]=workload.InputCount,
                ["decisions"]=workload.Decisions,["controllers"]=workload.Controllers,["seed"]=workload.Seed,["survey"]=workload.Survey,
                ["board"]=workload.Board,["surveyStamp"]=workload.SurveyStamp,["rules"]=workload.Rules,
                ["staged"]=workload.Staged,["paired"]=workload.Paired,
                ["controller"]=workload.Controller,["winner"]=workload.Winner,["draw"]=RidgeOutcome.Draw,
                ["moved"]=workload.Moved(full),["events"]=workload.EventDelta(full),["damage"]=workload.Damage,
                ["mobile"]=workload.Mobile(full),["sourceSha256"]=workload.SourceSha256,["canonicalHash"]=workload.CanonicalHash,
                ["openingFingerprint"]=workload.OpeningFingerprint,["finalFingerprint"]=workload.FinalFingerprint,
                ["fullHash"]=fullHash,["seatsHash"]=seats
            };
        }

        // Independently check the small replay cut. Compare each pair of
        // horizontal segments directly, without the staging grid or its radii.
        private static bool ClearRosterCut(RidgeMap field,Contact[] actors)
        {
            foreach(var a in actors)
            {
                if(a.Y!=a.TargetY || !RidgeConvoy.Clear(field,a.Kind,a.X,a.Y,a.TargetX,a.TargetY))
                    return false;
                foreach(var b in actors)
                {
                    if(a==b) continue;
                    int gap=field.Scale.Gap(a.Kind,b.Kind);
                    if(RidgeFleet.Obstructs(b.X,b.Y,a.X,a.Y,a.TargetX,a.TargetY,gap) ||
                        RidgeFleet.Obstructs(b.TargetX,b.TargetY,a.X,a.Y,a.TargetX,a.TargetY,gap))
                        return false;
                }
            }
            return true;
        }

        private const string FreshWatchOutcomePrefix="ACTIVE_ROSTER.FreshWatch.";

        private static void WatchDamageWindow(RecordedMatch original,int active,int seats)
        {
            // The short contested shot crosses on the first sweep after
            // launch. Age the impact itself through the complete cue window.
            const int ticks=BattleEvent.RetentionTicks+2;
            long? repairOnlyDamage=null;
            foreach(bool fire in new[]{false,true})
            {
                var game=original.Fork(original.StartTick,0);
                int patrol=game.StageWatchDamageControl(fire,ticks);
                var opening=game.WatchReport(RidgeWatch.All);
                using var recording=Scenario.Record(game,watch:true);
                game.WatchTick();
                var first=game.WatchReport(RidgeWatch.All);
                var launches=first.Events.Where(e=>e.Tick==first.Tick && e.Phase==RidgeEventPhase.Launch).ToArray();
                Require(launches.Length==(fire ? 1 : 0) && game.WatchDamage==0 &&
                    first.Events.All(e=>e.Tick<=opening.Tick || e.Damage==0) &&
                    (!fire || launches[0].Source==patrol && launches[0].Target==-1 && !launches[0].Lethal),
                    "Expected a damage-free launch step and only the armed patrol firing.");
                int target=first.Units.Single(u=>u.Id==patrol).FiringAt;
                game.WatchTick();
                var arrival=game.WatchReport(RidgeWatch.All);
                var hits=arrival.Events.Where(e=>e.Tick==arrival.Tick && e.Damage>0).ToArray();
                long hit=hits.Sum(e=>(long)e.Damage);
                Require(hits.Length==(fire ? 1 : 0) && game.WatchDamage==hit &&
                    (!fire || hits[0].Phase==RidgeEventPhase.Impact && hits[0].Target==target &&
                        hits[0].LaunchSerial==launches[0].Serial && arrival.Events.Any(e=>
                            e.Tick==arrival.Tick && e.Phase==RidgeEventPhase.Segment &&
                            e.LaunchSerial==launches[0].Serial && e.Serial<hits[0].Serial)),
                    "Expected exactly the linked swept hit, or no damage on the repair-only cut.");
                for(int i=2;i<ticks-1;i++) game.WatchTick();
                var retained=game.WatchReport(RidgeWatch.All);
                Require(retained.Events.Sum(e=>(long)e.Damage)==hit,"Impact expired before its final retained tick.");
                game.WatchTick();
                var final=game.WatchReport(RidgeWatch.All);
                Require(final.Tick==opening.Tick+ticks && final.Events.All(e=>e.Damage==0) &&
                    final.Events.Any(e=>e.Repaired>0) && game.WatchDamage==hit &&
                    final.EventSerial>opening.EventSerial &&
                    final.Units.Any(u=>opening.Units.Any(v=>u.Id==v.Id && (u.X!=v.X || u.Y!=v.Y))),
                    $"Expected a moving roster, a paid repair and no surviving combat cue at {final.Tick}, " +
                    $"recorded {final.EventSerial-opening.EventSerial} events, {game.WatchDamage} damage and " +
                    $"{final.Events.Sum(e=>e.Repaired)} repaired.");
                var bytes=recording.Capture().Encode();
                if(!fire)
                {
                    RejectRecording(()=>RidgeWatchWorkload.Read(bytes,active,seats,ticks),
                        "a moving repair-only roster as combat");
                    repairOnlyDamage=game.WatchDamage;
                    continue;
                }
                var control=RidgeWatchWorkload.Read(bytes,active,seats,ticks);
                var live=control.Open(out var journal);
                using var owner=journal;
                live.PollLive((ticks*1_000_000L+Duel.Rate-1)/Duel.Rate);
                while(live.Tick<control.EndTick)
                {
                    live.DrainLive();
                    Require(live.PollLive(1)>0,"Stalled long workload control.");
                }
                control.Validate(live,journal,out var activity);
                var finalCues=live.Observe(RidgeWatch.All).Events;
                Require(control.Damage==hit && live.WorkloadDamage==hit &&
                    activity.Combat>0 && finalCues.All(e=>e.Damage==0),
                    "A combat hit expired from workload evidence.");
                Scenario.ObserveOutcome("paid-watch-damage-window",new
                {
                    Ticks=live.Tick-opening.Tick,
                    Damage=hit,
                    WorkerDamage=live.WorkloadDamage,
                    CombatActors=activity.Combat,
                    RemainingCueDamage=finalCues.Sum(e=>(long)e.Damage),
                    RepairOnlyDamage=repairOnlyDamage,
                    RepairOnlyRejected=repairOnlyDamage.HasValue
                },casePrefix:FreshWatchOutcomePrefix);
                Console.WriteLine($"PASS positive damage {hit} after {ticks} ticks and repair-only rejection.");
            }
        }

        internal static void HistoryHost(string host)
        {
            // The managed reader and the native host independently replay
            // the exact tracked crossfire, including automatic reacquisition.
            const int seats=RidgeCapacity.Participants,active=2*RidgeCandidateKernel.Width*seats;
            var (history,bytes,terrain)=Scenario.Situation.ReadHostInput(OrderBatchesRecipe);
            CheckCrossfire(history,terrain);
            var cursor=history.Timeline.Open(history.Timeline.At(history.StartTick,0),terrain);
            cursor.Game.CheckWatchOpening(active);
            long openingDamage=cursor.Game.WatchDamage;
            cursor.Advance(history.EndTick,history.InputCount);
            var end=cursor.VerifiedGame;
            VerifyOrderBatchesHistory(end,history);
            Require(end.SeatCount==seats && end.WatchDamage>openingDamage,
                "Tracked native crossfire changed its roster or dealt no damage.");
            var archive=System.Security.Cryptography.SHA256.HashData(bytes);
            using var receipt=new MemoryStream();
            using(var writer=new BinaryWriter(receipt,System.Text.Encoding.UTF8,true))
            {
                writer.Write(archive);
                writer.Write(history.EndTick);
                writer.Write(history.InputCount);
                writer.Write(Convert.FromHexString(history.FinalFingerprint));
                writer.Write(seats);
                for(int seat=0;seat<seats;seat++)
                    writer.Write(System.Security.Cryptography.SHA256.HashData(SeatPacket(end.View(seat))));
            }
            void Check(bool valid)
            {
                using var child=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName=host,UseShellExecute=false,CreateNoWindow=true,ArgumentList={"--verify-history"},
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
                }) ?? throw new IOException("Missing native history worker.");
                try
                {
                    var error=child.StandardError.ReadToEndAsync();
                    using var result=new MemoryStream();
                    var output=child.StandardOutput.BaseStream.CopyToAsync(result);
                    using(var input=new BinaryWriter(child.StandardInput.BaseStream))
                    {
                        input.Write(bytes.Length);
                        input.Write(bytes);
                    }
                    // The scenario runner owns the deadline and the entire process group.
                    // A valid replay can exceed a fixed child timeout on a dense roster.
                    child.WaitForExit();
                    output.GetAwaiter().GetResult();
                    string detail=error.GetAwaiter().GetResult();
                    Require(child.ExitCode==(valid ? 0 : 3) && (valid ?
                        receipt.ToArray().SequenceEqual(result.ToArray()) : result.Length==0),
                        $"Native history mismatch valid={valid}, exit={child.ExitCode}, size={result.Length}. {detail}");
                }
                finally { if(!child.HasExited) child.Kill(true); }
            }
            Check(true);
            bytes[^1]^=1;
            Check(false);
            Scenario.ObserveDirectOutcome("HISTORY_HOST","fresh-crossfire-source",new
            {
                Archive=Convert.ToHexString(archive), history.EndTick, history.InputCount,
                Fingerprint=history.FinalFingerprint, end.SeatCount, Damage=end.WatchDamage-openingDamage
            });
            Console.WriteLine($"PASS Native history, {seats} private packets and corrupt recording rejection.");
        }

        // Independent oracle for the short, stationary-economy control. Its
        // actors survive the cut and every firing event fits the Full history.
        // Later crossfire and long-window controls deliberately violate these
        // assumptions, which is why the real counters run at ordered commit.
        private static void CheckActivity(RecordedMatch history,Duel end,RidgeWatchActivity activity)
        {
            var cursor=history.Open(history.StartTick,0);
            var game=cursor.Game;
            var previous=game.WatchReport(RidgeWatch.All).Units.Where(u=>RidgeStats.Mobile(u.Kind))
                .ToDictionary(u=>u.Id);
            var moving=new HashSet<int>();
            var firing=new HashSet<int>();
            var working=new HashSet<int>();
            var orders=new HashSet<int>();
            var all=new HashSet<int>();
            var counts=new List<int>();
            for(int tick=history.StartTick+1;tick<=history.EndTick;tick++)
            {
                cursor.Advance(tick,history.Position(tick,beforeOrders:true));
                var view=game.WatchReport(RidgeWatch.All);
                var now=new HashSet<int>();
                foreach(var u in view.Units)
                {
                    if(!previous.TryGetValue(u.Id,out var old)) continue;
                    if(u.X!=old.X || u.Y!=old.Y) { moving.Add(u.Id); now.Add(u.Id); }
                    if(u.Kind==Hull.Worker && (u.NodeId>=0 || u.ResupplyId>0 ||
                        u.State is Work.Repair or Work.Salvage or Work.Build))
                    { working.Add(u.Id); now.Add(u.Id); }
                    previous[u.Id]=u;
                }
                // Firing commits activity even if the round later misses
                // or is stopped. A swept terminal cannot credit a second shot.
                foreach(var shot in view.Events)
                    if(shot.Tick==tick && !shot.IsRepair &&
                        shot.Phase is RidgeEventPhase.Launch or RidgeEventPhase.Instant &&
                        previous.ContainsKey(shot.Source))
                    { firing.Add(shot.Source); now.Add(shot.Source); }
                foreach(var item in history.Inputs)
                    if(item.Tick==tick-1 && item.Accepted && item.Origin==InputOrigin.Controller &&
                        previous.ContainsKey(item.Order.Unit))
                    { orders.Add(item.Order.Unit); now.Add(item.Order.Unit); }
                counts.Add(now.Count);
                all.UnionWith(now);
            }
            long actorTicks=counts.Sum(n=>(long)n);
            var expected=new RidgeWatchActivity(moving.Count,firing.Count,working.Count,orders.Count,
                previous.Count,all.Count,counts.Min(),counts.Max(),counts.Count,actorTicks);
            Require(expected.Same(activity) && expected.Combat>0 && expected.Actors<expected.Sensing,
                $"Activity oracle got {activity.Movement}/{activity.Combat}/{activity.Economy}/{activity.Directed}/"+
                $"{activity.Sensing}/{activity.Actors}/{activity.Minimum}/{activity.Maximum}/{activity.ActorTicks}, "+
                $"expected {moving.Count}/{firing.Count}/{working.Count}/{orders.Count}/{previous.Count}/"+
                $"{all.Count}/{counts.Min()}/{counts.Max()}/{actorTicks}.");
            game.CheckWatchHandles(end);
        }

        // Reuse one paired opening. A non-Direct return used to be offered
        // for a tower while pending, then again on its last active leg.
        // Keep a free worker alongside it so a silent planner cannot pass.
        private static void CheckWorkerAuthority(RecordedMatch history)
        {
            const int seat=0;
            var game=history.Fork(history.StartTick,0);
            // The distant shuttle rows guarantee a short march, not a route
            // to work. Free a founding harvester on its legal pickup approach.
            var workers=game.View(seat).Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).ToArray();
            var free=workers.First(c=>c.State==Work.Gather && c.NodeId>=0);
            var crew=workers.Where(c=>c.State==Work.Move && c.Orders.Length>0).Take(4).ToArray();
            var back=crew[0]; var direct=crew[1]; var careful=crew[2]; var manual=crew[3];
            using var log=Scenario.Record(game,watch:true);
            void Start(Contact c,OrderFlags flags=OrderFlags.None) =>
                Require(game.Apply(seat,new Directive(Maneuver.March,c.Id,c.TargetX,c.TargetY,flags:flags)),
                    $"Worker {c.Id} declined its clear lane.");
            void Return(Contact c,OrderFlags flags=OrderFlags.None) =>
                Require(game.Apply(seat,new Directive(Maneuver.March,c.Id,c.X,c.Y,flags:flags|OrderFlags.Append)),
                    $"Worker {c.Id} declined its return.");
            Start(free);
            var released=game.View(seat).ReportedContact(free.Id)!;
            Require(released.State==Work.Move && released.Flags==OrderFlags.None && released.Orders.Length==0,
                "Expected an unqueued, non-direct march before automatic assignment.");
            Start(back); Return(back);
            Start(direct,OrderFlags.Direct);
            Start(careful); Return(careful,OrderFlags.Cautious);
            Start(manual); Return(manual,OrderFlags.Direct);
            game.CheckMarchOffers(seat,free.Id,back.Id,direct.Id,careful.Id,manual.Id);
            game.CaptureCheckpoint().Restore().CheckMarchOffers(seat,free.Id,back.Id,direct.Id,careful.Id,manual.Id);
            game.Think(seat);
            var orders=Enumerable.Range(0,log.InputCount).Select(log.Input)
                .Where(i=>i.Origin==InputOrigin.Controller).ToArray();
            Require(!orders.Any(i=>crew.Any(c=>c.Id==i.Order.Unit)),
                "Automatic work attempted to replace a direct or pending march.");
            Require(orders.Any(i=>i.Seat==seat && i.Order.Unit==free.Id && i.Accepted) &&
                game.View(seat).ReportedContact(free.Id)?.State is Work.Build or Work.Gather,
                $"No accepted automatic work for free crew {free.Id}.");
            int leg=RenewalLegTicks(game);
            for(int i=0;i<leg;i++) game.Step();
            var restored=game.CaptureCheckpoint().Restore();
            foreach(var branch in new[]{game,restored})
            {
                var view=branch.View(seat);
                foreach(var c in new[]{back,careful,manual})
                {
                    var moving=view.ReportedContact(c.Id)!;
                    var expected=c==manual ? OrderFlags.Direct :
                        c==careful ? OrderFlags.Cautious|OrderFlags.Append : OrderFlags.Append;
                    Require(moving.State==Work.Move && moving.X==c.TargetX && moving.TargetX==c.X &&
                        moving.Orders.Length==0 && moving.Flags==expected,$"Lost active return policy {c.Id}.");
                }
                branch.CheckMarchOffers(seat,0,back.Id,careful.Id,manual.Id);
            }
            var stop=new Directive(Maneuver.Stop,back.Id);
            Require(!game.Apply(1-seat,stop) && !game.Apply(seat,new Directive(Maneuver.March,back.Id,int.MaxValue,0)),
                "Foreign or malformed replacement accepted.");
            game.CheckMarchOffers(seat,0,back.Id);
            Require(game.Apply(seat,stop),"Manual stop refused.");
            game.CheckMarchOffers(seat,back.Id);
            for(int i=0;i<leg;i++) { game.Step(); restored.Step(); }
            var stopped=game.View(seat).ReportedContact(back.Id)!;
            var returned=restored.View(seat).ReportedContact(back.Id)!;
            Require(stopped.X==back.TargetX && stopped.State==Work.Idle && returned.X==back.X &&
                returned.State==Work.Idle && returned.Flags==OrderFlags.None,"Stop or saved return lost.");
            restored.CheckMarchOffers(seat,back.Id);
            log.Capture().Verify();
        }

        // Reuse the mixed opening instead of regenerating a second survey.
        // A revealed Heavy several valleys away used to trigger one whole-map
        // search per firing position, while a nearby patrol needs an actual shot.
        // Revisit the witnesses if the formation or target priorities change.
        private static void CheckManeuverOrders(Duel opening,RecordedMatch history)
        {
            CheckWorkerAuthority(history);
            int shots=0,approaches=0;
            int actor=-1,owner=-1,enemy=-1;
            Contact? guard=null;
            long Gap(int x,int y,Contact c) => (long)(x-c.X)*(x-c.X)+(long)(y-c.Y)*(y-c.Y);
            for(int seat=0;seat<opening.SeatCount;seat++)
            {
                var view=opening.View(seat);
                opening.CheckCrewOffers(view);
                var seen=view.Units.Where(c=>view.Hostile(c.Seat) && c.Kind==Hull.Heavy).ToArray();
                foreach(var input in history.Inputs.TakeWhile(i=>i.Tick==history.StartTick))
                {
                    if(input.Seat!=seat || input.Origin!=InputOrigin.Controller) continue;
                    var order=input.Order;
                    var unit=view.ReportedContact(order.Unit);
                    if(unit==null || unit.Kind!=Hull.Patrol || unit.State!=Work.Move) continue;
                    int sight=RidgeAdvance.Sight(view,unit.Kind);
                    long chase=(long)sight+FrontierCampus.ReactionSeconds*unit.Speed;
                    if(order.Action==Maneuver.Attack && view.ReportedContact(order.X) is { } foe)
                    {
                        var shot=RidgeTargeting.Line(unit,foe);
                        if(shot.Square>Math.Max((long)unit.Reach*unit.Reach,chase*chase))
                            throw new InvalidDataException("Requested an exact firing position outside local pursuit.");
                        if(input.Accepted && shot.Within(view.Layout,unit.Reach))
                        {
                            shots++;
                            guard??=unit;
                        }
                    }
                    if(!input.Accepted || order.Action!=Maneuver.March || seen.Length==0) continue;
                    var heavy=seen.OrderBy(c=>Gap(unit.X,unit.Y,c)).First();
                    long start=Gap(unit.X,unit.Y,heavy);
                    if(start<=chase*chase || Gap(order.X,order.Y,unit)>(long)sight*sight ||
                        Gap(order.X,order.Y,heavy)>=start) continue;
                    approaches++;
                    actor=unit.Id; owner=seat; enemy=heavy.Id;
                }
            }
            if(guard==null || approaches==0) throw new InvalidDataException("Missing local fire or advancing survey leg.");
            // The policy belongs only to fresh AI. A player can still select the
            // distant target by ID. A hostile seat cannot order the same patrol.
            using var recording=Scenario.Record(opening,watch:true);
            // Automatic defence must still fire while an individual order
            // and its pending return are in force. No AI turn on this branch.
            var march=new Directive(Maneuver.March,guard.Id,guard.X,guard.Y,
                flags:OrderFlags.Direct|OrderFlags.Append);
            Require(opening.Apply(guard.Seat,march),"Rejected pending return.");
            opening.Step();
            var viewAfter=opening.View(guard.Seat);
            var moving=viewAfter.ReportedContact(guard.Id)!;
            Require(moving.State==Work.Move && moving.AttackId<0 && moving.Orders.Length==1 &&
                moving.Orders[0].Equals(march) && viewAfter.Events.Any(e=>e.Source==guard.Id &&
                    e.Tick==viewAfter.Tick && e.Phase is RidgeEventPhase.Launch or RidgeEventPhase.Instant),
                "Automatic fire missing or displaced a queued return.");
            var manual=new Directive(Maneuver.Attack,actor,enemy,flags:OrderFlags.Direct);
            Require(!opening.Apply(1-owner,manual) && opening.Apply(owner,manual) &&
                opening.View(owner).ReportedContact(actor)?.AttackId==enemy,"Manual attack authority or target lost.");
            recording.Capture().Verify();
            Console.WriteLine($"Verified mixed AI shots={shots} advancing={approaches}, exact manual attack and hostile refusal.");
        }

        // The opening can be busy while its workers run out of orders a few
        // ticks later. Check the actual restored queues and return travel, not
        // just the option or final displacement. Account for later accepted orders.
        private static void CheckWorkerShuttle(RecordedMatch history,HashSet<int>? founders=null)
        {
            int duration=history.EndTick-history.StartTick;
            var cursor=history.Open(history.StartTick,0);
            var opening=cursor.Game.WatchReport(RidgeWatch.All);
            if(founders!=null)
            {
                var homes=opening.Units.Where(c=>c.Kind==Hull.Base).ToDictionary(c=>c.Seat);
                foreach(var actor in opening.Units)
                    if(RidgeStats.Mobile(actor.Kind))
                        CheckLandAccess(opening.Layout.Coast,actor.X,actor.Y,homes[actor.Seat]);
            }
            var starts=new Dictionary<int,(int X,int Y,int End)>();
            foreach(var u in opening.Units)
            {
                if(u.Kind!=Hull.Worker || u.State!=Work.Move || u.X==u.TargetX) continue;
                Require(u.Speed>0,"Worker cannot advance.");
                int dx=u.TargetX-u.X;
                int steps=0;
                for(long d=Math.Abs(dx)*Duel.Rate;d>0;d-=u.Speed) steps++;
                if(u.Y!=u.TargetY || u.Orders.Length!=(duration-1)/steps || u.Orders.Length==0)
                    throw new InvalidDataException("Missing queued worker return in restored opening.");
                for(int i=0;i<u.Orders.Length;i++)
                {
                    var order=u.Orders[i];
                    Require(order.Unit==u.Id && order.Action==Maneuver.March && order.Y==u.Y &&
                        order.Flags==(OrderFlags.Append|OrderFlags.Direct) &&
                        order.X==(i%2==0 ? u.X : u.TargetX),"Changed worker waypoint.");
                }
                starts.Add(u.Id,(u.X,u.Y,u.TargetX));
            }
            if(starts.Count==0) throw new InvalidDataException("No staged workers carried queued marches.");
            var outbound=new HashSet<int>();
            int next=0;
            for(int tick=history.StartTick+1;tick<=history.EndTick;tick++)
            {
                // A new controller order must not masquerade as a return.
                int limit=history.Position(tick,beforeOrders:true);
                while(next<limit)
                {
                    var input=history.Inputs[next++];
                    if(input.Origin==InputOrigin.Controller && input.Accepted) starts.Remove(input.Order.Unit);
                }
                cursor.Advance(tick,limit);
                var sample=cursor.Game.WatchReport(RidgeWatch.All);
                foreach(var u in sample.Units)
                {
                    if(!starts.TryGetValue(u.Id,out var start)) continue;
                    if(u.X==start.End && u.Y==start.Y) outbound.Add(u.Id);
                    if(u.X!=start.X || u.Y!=start.Y || !outbound.Contains(u.Id)) continue;
                    if(founders!=null) CheckManeuverWork(history,opening,sample,founders);
                    Console.Error.WriteLine($"Verified queued worker {u.Id} reached both endpoints by tick {tick}.");
                    return;
                }
            }
            throw new InvalidDataException("No staged worker completed a queued return.");
        }

        // Independently check the restored bodies against the chart's
        // land components. Local movement alone also works on a detached island.
        private static void CheckLandAccess(RidgeCoast sea,int x,int y,Contact home)
        {
            if(sea.Disconnected(x,y,home.X,home.Y))
                throw new InvalidDataException($"Detached land lane at {x},{y} for seat {home.Seat}.");
        }

        // Observe actual travel on the same replay cut as the first round trip.
        // An accepted order or an observer alone cannot establish displacement.
        private static void CheckManeuverWork(RecordedMatch history,DuelView opening,DuelView sample,
            HashSet<int> founders)
        {
            var initial=opening.Units.ToDictionary(c=>c.Id);
            if(founders.Count!=opening.SeatCount*opening.Config.StartingWorkers ||
                founders.Any(id=>!initial.TryGetValue(id,out var c) || c.Kind!=Hull.Worker ||
                    c.NodeId!=RidgeLayout.HomeNode(opening.HomeFor(c.Seat))))
                throw new InvalidDataException("Missing opening harvest assignment.");
            var directed=history.Inputs.TakeWhile(i=>i.Tick==history.StartTick)
                .Where(i=>i.Origin==InputOrigin.Controller && i.Accepted &&
                    i.Order.Action is Maneuver.March or Maneuver.Attack)
                .Select(i=>i.Order.Unit).ToHashSet();
            var harvesting=new HashSet<int>();
            int advancing=0;
            foreach(var c in sample.Units)
            {
                if(!initial.TryGetValue(c.Id,out var old) || c.X==old.X && c.Y==old.Y) continue;
                if(founders.Contains(c.Id) && c.NodeId==old.NodeId) harvesting.Add(c.Seat);
                if(c.Kind is Hull.Patrol or Hull.Scout or Hull.Heavy && directed.Contains(c.Id)) advancing++;
            }
            if(harvesting.Count!=opening.SeatCount || advancing==0)
                throw new InvalidDataException($"Expected founding harvest travel and AI-directed non-worker travel by tick {sample.Tick}. " +
                    $"Founding seats moved {harvesting.Count}/{opening.SeatCount}. Directed actors {directed.Count}, non-workers moved {advancing}.");
        }

        // Only score the guard's own legal sight and accepted attack on
        // a founding patrol. Staging moves the patrol after deployment,
        // never the headquarters or the observer.
        private static HashSet<(int Guard,int Patrol)> MusterAttacks(RecordedMatch history,Duel game)
        {
            var deployment=game.Deployment ?? throw new InvalidDataException("Missing Watch deployment.");
            var pairs=new HashSet<(int,int)>();
            foreach(var input in history.Inputs.TakeWhile(i=>i.Tick==history.StartTick))
            {
                if(input.Origin!=InputOrigin.Controller || !input.Accepted || input.Order.Action!=Maneuver.Attack)
                    continue;
                var view=game.View(input.Seat);
                var guard=view.Units.FirstOrDefault(c=>c.Id==input.Order.Unit && c.Seat==input.Seat && c.Kind==Hull.Lead);
                if(guard==null || (guard.X,guard.Y)!=deployment.Home(input.Seat).Crew[0]) continue;
                var foe=view.Units.FirstOrDefault(c=>c.Id==input.Order.X && c.Kind==Hull.Patrol && view.Hostile(c.Seat));
                if(foe==null) continue;
                var home=deployment.Home(foe.Seat);
                long Distance(int x,int y)
                {
                    long dx=(long)x-guard.X,dy=(long)y-guard.Y;
                    return dx*dx+dy*dy;
                }
                int rank=foe.Id-home.Site.Id-RidgeLayout.SlotCount;
                if(rank>0 && rank<=game.Config.StartingGuards && Distance(foe.X,foe.Y)<Distance(home.Site.X,home.Site.Y))
                    pairs.Add((guard.Id,foe.Id));
            }
            return pairs;
        }

        private static bool GuardHit(DuelView sample,int issued,(int Guard,int Patrol) pair) =>
            sample.Events.Any(e=>e.Tick>issued && e.Tick<=issued+sample.Config.ThinkTicks &&
                e.Phase==RidgeEventPhase.Instant && !e.IsRepair && e.Damage>0 &&
                e.Source==pair.Guard && e.Target==pair.Patrol);

        private static void CheckGuardFire(DuelView sample,int issued,HashSet<(int Guard,int Patrol)> assigned)
        {
            if(!assigned.Any(pair=>GuardHit(sample,issued,pair)))
                throw new InvalidDataException("No confirmed opening guard hit on an assigned forward patrol.");
        }

        // The separate close-range control stages real rivals on open
        // approaches. The saved out-of-range pursuit starts from its own cut.
        private static void StageForwardPatrols(Duel game)
        {
            var deployment=game.Deployment!;
            var all=game.WatchReport(RidgeWatch.All);
            var leads=all.Units.Where(c=>c.Kind==Hull.Lead).ToArray();
            var pairs=from first in leads
                from second in leads
                where first.Id<second.Id && game.Hostile(first.Seat,second.Seat) &&
                    deployment[first.Seat].Pad!=deployment[second.Seat].Pad
                let dx=(long)first.X-second.X
                let dy=(long)first.Y-second.Y
                orderby dx*dx+dy*dy descending
                select (First:first,Second:second);
            foreach(var pair in pairs)
            {
                var first=ForwardPatrols(game,all,pair.First,pair.Second);
                if(first==null) continue;
                var second=ForwardPatrols(game,all,pair.Second,pair.First,first);
                if(second==null) continue;
                foreach(var (actor,point) in first.Concat(second)) game.StageReach(actor.Id,point);
                foreach(var (guard,rivals) in new[]{(pair.First,first),(pair.Second,second)})
                {
                    var view=game.View(guard.Seat);
                    foreach(var (patrol,_) in rivals.Where(p=>view.Hostile(p.Actor.Seat)))
                    {
                        var target=view.ReportedContact(patrol.Id);
                        Require(target!=null && RidgeTargeting.Line(guard,target).Within(view.Layout,guard.Reach),
                            "Staged patrol missing from the requested engagement distance");
                    }
                }
                return;
            }
            throw new InvalidOperationException($"No clear scaled Patrol approaches at distinct occupied HQs on {all.Layout.Code}");
        }

        private static (Contact Actor,(int X,int Y) Point)[]? ForwardPatrols(Duel game,DuelView all,
            Contact guard,Contact other,(Contact Actor,(int X,int Y) Point)[]? occupied=null)
        {
            var home=game.Deployment!.Home(guard.Seat).Site;
            var field=all.Layout;
            var patrol=all.Units.FirstOrDefault(c=>c.Kind==Hull.Patrol && c.Seat!=guard.Seat && c.Seat!=other.Seat &&
                game.Hostile(guard.Seat,c.Seat) && (occupied==null || !occupied.Any(p=>p.Actor.Id==c.Id)));
            if(patrol==null) return null;
            int range=guard.Reach-RidgeLayout.Clearance;
            // Preserve the four cardinal trials and include oblique approaches
            // around the same HQ. Keep distances relative to the actual reach.
            const int bearings=16;
            var directions=Enumerable.Range(0,bearings)
                .Select(i=>i*2*Math.PI/bearings)
                .Select(a=>(X:Math.Cos(a),Y:Math.Sin(a)))
                .OrderByDescending(a=>(guard.X-home.X)*a.X+(guard.Y-home.Y)*a.Y);
            foreach(var (dx,dy) in directions)
            {
                var p=(X:guard.X+(int)Math.Round(dx*range),Y:guard.Y+(int)Math.Round(dy*range));
                bool room=game.OpenForStage(patrol.Id,p.X,p.Y) &&
                    (occupied==null || !occupied.Any(o=>Duel.TargetOverlap(patrol.Kind,p.X,p.Y,
                        o.Actor.Kind,o.Point.X,o.Point.Y,field.Scale)));
                if(room &&
                    field.FireLine(guard.X,guard.Y,p.X,p.Y) &&
                    RidgeConvoy.Clear(field,guard.Kind,guard.X,guard.Y,p.X,p.Y) &&
                    RidgeConvoy.Clear(field,patrol.Kind,p.X,p.Y,guard.X,guard.Y))
                    return new[]{(patrol,p)};
            }
            return null;
        }

        private static void CheckMusterFire(RidgeDeployment source)
        {
            var game=new Duel(source);
            game.OpenAudience();
            game.WatchTick();
            Require(game.WatchDamage==0,"Hostile deployment fired before deliberate staging");
            StageForwardPatrols(game);
            using var recording=Scenario.Record(game,watch:true);
            for(int tick=0;tick<game.Config.ThinkTicks;tick++) game.WatchTick();
            var history=recording.Capture();
            var cursor=history.Open(history.StartTick,0);
            var assigned=MusterAttacks(history,cursor.Game);
            var opening=cursor.Game.WatchReport(RidgeWatch.All);
            RejectRecording(()=>CheckGuardFire(opening,history.StartTick,assigned),"damage before the guard assignment");
            cursor.Advance(history.EndTick,history.InputCount);
            CheckGuardFire(cursor.Game.WatchReport(RidgeWatch.All),history.StartTick,assigned);
            Console.WriteLine($"PASS first-interval fire after {assigned.Count} close guard assignments.");
        }

        // A wider map used to fill a complete maneuver workload from
        // only the first few ranks. Check the actual recorded mobile mix
        // before interpreting any service, AI or combat measurements.
        private static void CheckWatchRoles(DuelView opening)
        {
            foreach(var kind in new[]{Hull.Worker,Hull.Patrol,Hull.Scout,Hull.Heavy})
                Require(opening.Units.Any(u=>u.Kind==kind),$"Missing {kind} in the mixed Watch opening");
        }

        private static BattleEvent GuardRelease(DuelView report,int issued,int guard,int patrol)
        {
            var lead=report.ReportedContact(guard);
            if(lead==null || lead.Health<=0 || lead.State!=Work.Idle || lead.AttackId>=0 ||
                report.ReportedContact(patrol)!=null)
                throw new InvalidDataException($"Lost guard {guard} assignment to {patrol} at {report.Tick}.");
            var hit=report.Events.FirstOrDefault(e=>e.Tick>issued && e.Tick<=report.Tick && e.Target==patrol &&
                e.Damage>0 && e.Lethal && !e.IsRepair && e.Phase is (RidgeEventPhase.Instant or RidgeEventPhase.Impact));
            if(hit.Serial<=0)
                throw new InvalidDataException($"Guard {guard} released {patrol} without a verified lethal hit by {report.Tick}.");
            return hit;
        }

        private static (Contact Lead,Contact Target,RidgeMap Field) PursuitBeforeDeath(RecordedMatch history,
            RidgeMap terrain,BattleEvent hit,int guard,int patrol)
        {
            // A death later in an interval must not excuse an earlier lost
            // assignment. Use the last actual cut before the lethal step.
            int tick=hit.Tick-1;
            var game=history.Timeline.Open(history.Timeline.At(tick),terrain).Game;
            var opening=game.WatchReport(RidgeWatch.All);
            var lead=opening.ReportedContact(guard);
            var target=opening.ReportedContact(patrol);
            if(lead==null || lead.State!=Work.Attack || lead.AttackId!=patrol || target==null || target.Health<=0 ||
                game.View(lead.Seat).ReportedContact(patrol)==null)
                throw new InvalidDataException($"Guard {guard} lost {patrol} before the lethal hit at {hit.Tick}.");
            return (lead,target,opening.Layout);
        }

        // The first queued return proves movement. This compact replay also
        // covers repeated decisions, combat and an actual second harvest.
        // Revisit the sample interval if standard planning or haul times change.
        private static void CheckRenewals(RecordedMatch history,int mixedTicks,MatchRecording? recording=null,Duel? live=null,
            HarvestRetargetInputs? retarget=null)
        {
            Require((recording==null)==(live==null),"Renewal continuation needs both the recorder and its live match.");
            var playback=history.Timeline;
            if(recording!=null && live!=null)
            {
                Require(recording.Records(live) && live.Tick==history.EndTick,"Renewal continuation needs the original live record.");
                playback=recording.Freeze();
            }
            var cursor=playback.Open(playback.At(history.StartTick,0),live?.CheckpointTerrain);
            var prior=cursor.Game.WatchReport(RidgeWatch.All);
            CheckWatchRoles(prior);
            int seats=prior.SeatCount,interval=prior.Config.ThinkTicks;
            int combatEnd=history.StartTick+3*prior.Config.GatherTicks;
            int mixedEnd=history.StartTick+mixedTicks;
            var guards=MusterAttacks(history,cursor.Game);
            if(retarget!=null)
                Require(guards.Contains((retarget.Guard,retarget.Primary)),"Missing the original legal pursuit in the saved opening.");
            // The staged pursuit starts outside range. Credit only
            // the current authorized assignment in each decision interval.
            var pursuit=guards.ToDictionary(p=>p.Guard,p=>p.Patrol);
            // A released guard keeps its authority to acquire a new target.
            var leads=pursuit.Keys.ToHashSet();
            bool retargeted=false;
            if(seats==RidgeCapacity.Participants)
            {
                var deployment=cursor.Game.Deployment!;
                Require(guards.Select(p=>deployment[prior.ReportedContact(p.Guard)!.Seat].Pad).Distinct().Count()==
                    RidgeCapacity.PairedSeats,"Missing a guard pursuit from a distinct occupied homeland.");
                CheckMusterFire(deployment);
            }
            var founders=prior.Units.Where(c=>c.Kind==Hull.Worker && c.NodeId>=0)
                .Select(c=>(c.Id,c.Seat,c.NodeId)).ToArray();
            var paidAt=new int[founders.Length];
            var workAt=new int[founders.Length];
            var firstLeg=new ((int X,int Y) Goal,double Remaining)?[founders.Length];
            var deadlines=new int[founders.Length];
            var workers=new Contact?[founders.Length];
            var renewed=new HashSet<int>();
            var directed=new HashSet<int>();
            // Score the actual founding deposits and preserve per-seat delivery credits.
            var districts=Enumerable.Range(0,seats).Select(s=>RidgeLayout.HomeNode(prior.HomeFor(s))).ToHashSet();
            int Credit(int seat) => cursor.Game.StudyStatus(seat).Delivered;
            var ledger=Enumerable.Range(0,seats).Select(Credit).ToArray();
            var stepCredit=new int[seats];
            int cut=history.EndTick;
            bool unpaid=false;
            Contact? Worker(int i)
            {
                var (id,seat,node)=founders[i];
                var crew=cursor.Game.RuleContact(seat,id);
                return crew!=null && crew.Seat==seat && crew.Kind==Hull.Worker &&
                    crew.NodeId==node && crew.Health>0 ? crew : null;
            }
            for(int i=0;i<workers.Length;i++) workers[i]=Worker(i);

            ((int X,int Y) Goal,double Remaining)? PickupLeg(Contact? crew)
            {
                if(crew is not { State:Work.Gather,Cargo:0,RouteHeld:false,Standby:Standby.Ready,Speed:>0 })
                    return null;
                var route=cursor.Game.OrderedNorth(crew.Id);
                var goal=(crew.TargetX,crew.TargetY);
                if(route.Length==0 || route[^1]!=goal) return null;
                return (goal,RidgeStanding.RouteLength(crew.X,crew.Y,new Stack<(int X,int Y)>(route.Reverse())));
            }

            int ExtensionTicks(double before,double remaining,int speed,bool held) =>
                held || remaining<=0 || before<=remaining || speed<=0 ? 0 :
                    checked((int)Math.Ceiling(remaining*Duel.Rate/speed)+interval);

            void CheckDistricts()
            {
                if(districts.SetEquals(renewed)) return;
                var unfinished=Enumerable.Range(0,founders.Length).Where(i=>!renewed.Contains(founders[i].NodeId))
                    .Select(i=>$"{founders[i].NodeId}/{founders[i].Id}: paid {paidAt[i]}, work {workAt[i]}, deadline {deadlines[i]}, " +
                        (workers[i] is Contact crew ? $"{crew.State}/{crew.Standby}, cargo {crew.Cargo}" : "off assignment"));
                throw new InvalidDataException($"Expected renewed harvest in each district. Alloy credits {string.Join(',',ledger)}. " +
                    $"Missing districts {string.Join(',',districts.Except(renewed))}. Founders {string.Join("; ",unfinished)}.");
            }

            void ObserveHarvestThrough(int endTick)
            {
                while(cursor.Tick<endTick)
                {
                    int next=cursor.Tick+1;
                    int decisions=playback.Position(cursor.Tick);
                    if(decisions!=cursor.Applied)
                    {
                        cursor.Advance(cursor.Tick,decisions);
                        for(int i=0;i<workers.Length;i++) workers[i]=Worker(i);
                        for(int seat=0;seat<seats;seat++) ledger[seat]=Credit(seat);
                    }
                    // Bracket the simulation step with no intervening order. A
                    // loaded worker can only resume gathering empty through
                    // its receiving step. A teammate's credit alone cannot pay it.
                    cursor.Advance(next,playback.Position(next,beforeOrders:true));
                    for(int seat=0;seat<seats;seat++)
                    {
                        int credit=Credit(seat);
                        stepCredit[seat]=credit-ledger[seat];
                        ledger[seat]=credit;
                    }
                    bool loaded=false;
                    for(int i=0;i<workers.Length;i++)
                    {
                        var before=workers[i];
                        var crew=workers[i]=Worker(i);
                        if(crew==null) continue;
                        if(recording!=null && next==cut-interval && paidAt[i]>0 && workAt[i]==0)
                            firstLeg[i]=PickupLeg(crew);
                        if(crew.State==Work.Return && crew.Cargo>0) loaded=true;
                        if(crew.State!=Work.Gather || crew.Cargo!=0) continue;
                        if(paidAt[i]==0 && before is { State:Work.Return,Cargo:>0,CargoKind:0,Scrap:0 } &&
                            stepCredit[crew.Seat]>0)
                            paidAt[i]=next;
                        if(workAt[i]==0 && paidAt[i]>0 && paidAt[i]<next && crew.WorkTicks>0 &&
                            (next<=cut || next<=deadlines[i]))
                        {
                            workAt[i]=next;
                            renewed.Add(founders[i].NodeId);
                        }
                    }
                    if(!unpaid && loaded && ledger.All(c=>c==0))
                    {
                        RejectRecording(CheckDistricts,"a load in transit as renewed harvest");
                        unpaid=true;
                    }
                }
            }

            int input=0,rounds=0;
            while(prior.Tick+interval<=history.EndTick)
            {
                int tick=prior.Tick+interval;
                int end=history.Position(tick,beforeOrders:true);
                var decisions=new HashSet<int>();
                bool authorizedRetarget=false;
                while(input<end)
                {
                    var item=history.Inputs[input++];
                    if(item.Origin==InputOrigin.Decision && item.Tick==prior.Tick) decisions.Add(item.Seat);
                    if(item.Origin!=InputOrigin.Controller || !item.Accepted) continue;
                    int id=item.Order.Unit;
                    if(seats==RidgeCapacity.Participants && tick<=combatEnd && item.Tick!=history.StartTick && leads.Contains(id))
                    {
                        var view=cursor.Game.View(item.Seat);
                        var foe=view.ReportedContact(item.Order.X);
                        if(item.Tick!=prior.Tick || item.Order.Action!=Maneuver.Attack ||
                            view.ReportedContact(id)?.Seat!=item.Seat ||
                            foe==null || foe.Kind!=Hull.Patrol || !view.Hostile(foe.Seat))
                            throw new InvalidDataException($"Invalid guard assignment for {id} at {item.Tick}.");
                        pursuit[id]=foe.Id;
                        if(retarget!=null && item.Seat==retarget.GuardSeat && id==retarget.Guard && foe.Id==retarget.Alternate)
                            authorizedRetarget=true;
                    }
                    if(item.Order.Action is Maneuver.March or Maneuver.Attack) directed.Add(item.Order.Unit);
                    else directed.Remove(item.Order.Unit);
                }
                ObserveHarvestThrough(tick);
                var report=cursor.Game.WatchReport(RidgeWatch.All);
                var old=prior.Units.ToDictionary(c=>c.Id);
                if(seats==RidgeCapacity.Participants && tick<=combatEnd)
                {
                    var released=new List<int>();
                    foreach(var (guard,patrol) in pursuit)
                    {
                        var lead=report.ReportedContact(guard);
                        var target=report.ReportedContact(patrol);
                        var field=report.Layout;
                        if(lead==null || target==null || lead.State!=Work.Attack || lead.AttackId!=patrol)
                        {
                            var hit=GuardRelease(report,prior.Tick,guard,patrol);
                            var withoutHit=report.WithEvents(report.Events.Where(e=>e.Serial!=hit.Serial).ToArray());
                            RejectRecording(()=>GuardRelease(withoutHit,prior.Tick,guard,patrol),"a missing lethal release event");
                            (lead,target,field)=PursuitBeforeDeath(history,cursor.Game.CheckpointTerrain.DepositGround(),hit,guard,patrol);
                            released.Add(guard);
                            Console.WriteLine($"Guard {guard} released Patrol {patrol} after lethal hit {hit.Serial} at tick {hit.Tick}.");
                        }
                        if((lead.X,lead.Y)==(old[guard].X,old[guard].Y) &&
                            (rounds==0 || !RidgeTargeting.Line(lead,target).Within(field,lead.Reach)))
                            throw new InvalidDataException($"Guard {guard} stalled on approach to {patrol} through tick {tick}.");
                        if(!guards.Contains((guard,patrol)) && GuardHit(report,prior.Tick,(guard,patrol)) &&
                            (retarget==null || authorizedRetarget && guard==retarget.Guard && patrol==retarget.Alternate))
                        {
                            var withoutFire=report.WithEvents(report.Events.Where(e=>e.Source!=guard || e.Target!=patrol).ToArray());
                            Require(!GuardHit(withoutFire,prior.Tick,(guard,patrol)),"A retarget without its own hit was credited.");
                            retargeted=true;
                        }
                    }
                    foreach(int guard in released) pursuit.Remove(guard);
                }
                else if(rounds==0)
                    RejectRecording(()=>CheckGuardFire(report,prior.Tick,guards),"unrelated fire as an assigned guard hit");
                if(tick<=mixedEnd && (decisions.Count!=seats || !report.Events.Any(e=>e.Tick>prior.Tick && e.Damage>0) ||
                    !report.Units.Any(c=>c.Kind is Hull.Patrol or Hull.Scout or Hull.Heavy &&
                        directed.Contains(c.Id) && old.TryGetValue(c.Id,out var before) && (c.X!=before.X || c.Y!=before.Y))))
                    throw new InvalidDataException($"Missing decisions, AI-directed travel or damage through tick {tick}.");

                prior=report;
                if(tick<=mixedEnd) rounds++;
            }
            Require(unpaid,"Missed the negative control before the first alloy delivery.");
            if(recording!=null && live!=null)
            {
                void CheckLiveCut() => Require(cursor.Tick==live.Tick && cursor.Applied==playback.End.Applied &&
                    MatchRecording.Fingerprint(cursor.Game).SequenceEqual(MatchRecording.Fingerprint(live)),
                    "The harvest replay differs from the live Watch cut.");
                CheckLiveCut();
                if(!districts.SetEquals(renewed))
                {
                    // A late witness already paid and must be closing on the
                    // same pickup. Freeze each deadline from its issued route.
                    RejectRecording(CheckDistricts,"the former cutoff without renewed extraction");
                    for(int i=0;i<workers.Length;i++)
                    {
                        if(renewed.Contains(founders[i].NodeId) || workers[i] is not Contact crew ||
                            firstLeg[i] is not {} before || PickupLeg(crew) is not {} now || before.Goal!=now.Goal)
                            continue;
                        int extra=ExtensionTicks(before.Remaining,now.Remaining,crew.Speed,crew.RouteHeld);
                        if(extra==0) continue;
                        Require(ExtensionTicks(now.Remaining,now.Remaining,crew.Speed,false)==0 &&
                            ExtensionTicks(before.Remaining,now.Remaining,crew.Speed,true)==0,
                            "A stationary or held pickup route received renewed harvest time.");
                        deadlines[i]=checked(cut+extra);
                    }
                    var ready=Enumerable.Range(0,founders.Length).Where(i=>deadlines[i]>cut)
                        .Select(i=>founders[i].NodeId);
                    if(districts.IsSubsetOf(renewed.Concat(ready)))
                    {
                        int end=deadlines.Max();
                        while(live.Tick<end && live.Winner<0) live.WatchTick();
                        Require(live.Tick==end,"Watch ended before the routed harvest tail.");
                        playback=recording.Freeze();
                        var previous=cursor.Position;
                        cursor.Follow(playback,previous,previous,default);
                        ObserveHarvestThrough(end);
                        CheckLiveCut();
                        Console.WriteLine($"Verified harvest continuation from tick {cut} through {end}.");
                    }
                }
            }
            CheckDistricts();
            if(seats==RidgeCapacity.Participants)
            {
                Require(retargeted,"No confirmed fire on an authorized guard retarget.");
                Console.WriteLine($"PASS {guards.Count} staged guard pursuits including a confirmed retarget.");
            }
            Console.WriteLine($"PASS {rounds} mixed intervals on {seats} seats, {workAt.Count(t=>t>0)} returning harvesters " +
                $"across {districts.Count} districts. Alloy credits {string.Join(',',ledger)}.");
        }

        // Two small formations catch missing departures, false acceptance
        // from a directed no-op and stale activity after the last waypoint.
        private static void CheckMovementRoster(int active,int participants)
        {
            var history=MovementRoster(active,participants,out var bytes,out var reference);
            CheckMovementWatch(history,bytes,active,participants);
            int start=history.StartTick,renewal=start+2*RidgeWatchWorkload.MovementLegTicks;
            var resumed=history.Open(renewal,history.Position(renewal,beforeOrders:true));
            var second=new Duel.MovementProgress();
            second.Observe(resumed.Game,0);
            resumed.Advance(renewal+1,history.Position(renewal+1,beforeOrders:true));
            second.Observe(resumed.Game,1);
            Require(resumed.RestoredTick==renewal && second.Departures==active,"Missing movement renewal.");
            RejectRecording(()=>RidgeWatchWorkload.Read(bytes,active,participants,history.EndTick-start),
                "player movement as combat AI");
            var game=history.Fork(start,0);
            CheckReferenceSurvey(reference,game);
            var probe=new Duel.MovementProgress();
            probe.Observe(game,0);
            game.StartWatchActivity();
            var last=history.Input(active-1);
            var still=game.WatchReport(RidgeWatch.All).Units.Single(u=>u.Id==last.Order.Unit);
            for(int i=0;i<active-1;i++)
            {
                var input=history.Input(i);
                Scenario.Order(game,input.Seat,input.Order);
            }
            Scenario.Order(game,last.Seat,new Directive(Maneuver.March,still.Id,still.X,still.Y,flags:OrderFlags.Direct));
            game.Step();
            Require(game.WatchActivity.Minimum==active && game.WatchActivity.Movement==active-1,
                "Missing accepted stationary command.");
            RejectRecording(()=>probe.Observe(game,1),"stationary worker credited as moving");
            var idle=history.Fork(history.EndTick);
            idle.StartWatchActivity();
            idle.Step();
            var population=idle.WatchPopulation;
            Require(idle.WatchActivity.Minimum==0 && idle.WatchActivity.Sensing==active &&
                population.ActorTicks==0 && population.Mobile==active,
                "Exhausted worker movement credited from sensing.");
        }

        // This exercises the same worker as the diagnostic player. Read every
        // cut for two seats, then collect longer grants with eight. An accepted
        // order alone cannot prove a physical step, nor an end hash its timing.
        private static void CheckMovementWatch(RecordedMatch history,byte[] bytes,int active,int participants)
        {
            int ticks=history.EndTick-history.StartTick;
            var work=RidgeWatchWorkload.Movement(bytes,active,participants,ticks,out var end);
            RejectRecording(()=>RidgeWatchWorkload.Movement(bytes,active,participants,ticks-1,out _),
                "short movement window");
            var opening=history.Fork(history.StartTick,0);
            int stride=RidgeWatchWorkload.MovementStrideMm(opening);
            void Reject(MatchInput changed,string reason)
            {
                var entries=history.Inputs.ToArray();
                entries[0]=changed;
                var altered=new RecordedMatch(entries,history.Marks,history.SnapshotEvery,
                    history.FingerprintEvery,history.Seed,true,history.Scale);
                RejectRecording(()=>opening.CheckMovementRows(altered,active,stride,0),reason);
            }
            var first=history.Input(0);
            Reject(new MatchInput(first.Tick,first.Seat,first.Order,InputOrigin.Controller,true),
                "controller directive as player movement");
            Reject(new MatchInput(first.Tick,(first.Seat+1)%participants,first.Order,InputOrigin.Player,true),
                "movement by a different seat");
            Reject(new MatchInput(first.Tick+1,first.Seat,first.Order,InputOrigin.Player,true),
                "late movement renewal");
            var order=first.Order;
            var origin=history.Input(active).Order;
            Reject(new MatchInput(first.Tick,first.Seat,new Directive(Maneuver.March,order.Unit,origin.X,origin.Y,
                flags:OrderFlags.Direct),InputOrigin.Player,true),"stationary outbound lane");
            Reject(new MatchInput(first.Tick,first.Seat,new Directive(Maneuver.March,order.Unit,order.X,order.Y,
                flags:OrderFlags.Direct|OrderFlags.Append),InputOrigin.Player,true),"queued departure");

            var live=work.Open(out var journal);
            using(journal)
            {
                bool single=participants==RidgeCapacity.PairedSeats;
                live.StampTicksPerStep=single ? System.Diagnostics.Stopwatch.Frequency : 0;
                long grant=((ticks+1)*1_000_000L+Duel.Rate-1)/Duel.Rate;
                Require(!live.Playback && live.Tick==history.StartTick && live.Applied==0 &&
                    live.SpeedTenths==RidgeWatch.Scale && live.PollLive(grant)==0,
                    "Movement bypassed the live worker or applied future orders.");
                int received=0;
                while(received<ticks)
                {
                    live.DrainLive();
                    int paid=live.PollLive(1);
                    received+=paid;
                    Require((single ? paid==1 : paid>1) && live.Tick==history.StartTick+received &&
                        live.Applied==history.Position(live.Tick,beforeOrders:true),
                        "Incorrect movement publication or command prefix.");
                }
                var saved=work.Validate(live,journal,out var activity);
                Require(received==ticks && activity.Minimum==active && activity.ActorTicks==(long)active*ticks &&
                    saved.Encode().SequenceEqual(bytes) && work.Moved(live.Observe(RidgeWatch.All))==0 &&
                    work.FullDigest(live.Observe(RidgeWatch.All))==work.FullDigest(end.WatchReport(RidgeWatch.All)),
                    "Live movement diverged from the recorded formation.");
                for(int seat=0;seat<participants;seat++)
                    Require(SeatPacket(live.Observe(seat)).SequenceEqual(SeatPacket(end.View(seat))),
                        $"Private movement report changed for seat {seat}.");
            }
        }

        // A short board code cannot establish identity on its own.
        // Compare the exported control with the reconstructed opening.
        private static void CheckReferenceSurvey(object reference,Duel game)
        {
            using var document=System.Text.Json.JsonDocument.Parse(ScenarioFiles.Json(reference));
            var row=document.RootElement;
            string expected=game.CheckpointSurvey.SurveyStamp.ToString("X16",System.Globalization.CultureInfo.InvariantCulture);
            Require(row.GetProperty("board").GetString()==game.BoardCode &&
                row.GetProperty("surveyStamp").GetString()==expected,"Missing or incorrect survey identity");
        }

        // A historical policy may have tried one additional, refused order.
        // Archive replay remains valid. Fresh AI must still disagree even
        // when that attempted order changed neither the state nor the winner.
        private static void CheckFreshRosterMismatch(RecordedMatch history,int active,int seats)
        {
            int ticks=history.EndTick-history.StartTick;
            string Check(RecordedMatch match)
            {
                byte[] data=match.Encode();
                var work=new RidgeWatchWorkload(data,active,seats,ticks,out var end);
                var projection=WorkloadReference(work,end);
                CheckReferenceSurvey(projection,end);
                var reference=System.Text.Encoding.UTF8.GetBytes(ScenarioFiles.Json(projection));
                if(ReferenceEquals(match,history) && seats==RidgeCapacity.PairedSeats)
                {
                    projection["surveyStamp"]=(end.CheckpointSurvey.SurveyStamp^1UL)
                        .ToString("X16",System.Globalization.CultureInfo.InvariantCulture);
                    var altered=System.Text.Encoding.UTF8.GetBytes(ScenarioFiles.Json(projection));
                    RejectRecording(()=>ScenarioCommand.VerifyRosterAI(data,altered,true),"wrong survey stamp on the same board code");
                }
                return ScenarioCommand.VerifyRosterAI(data,reference,true);
            }
            using var result=System.Text.Json.JsonDocument.Parse(Check(history));
            Require(result.RootElement.GetProperty("applied").GetInt32()==history.InputCount,
                "Lost fresh AI commands.");
            var game=history.Fork(history.StartTick,0);
            using var journal=game.Record(history.SnapshotEvery,history.FingerprintEvery,watch:true);
            var denied=new Directive(Maneuver.Gather,game.FoundingId(0));
            Require(!game.Submit(0,denied,InputOrigin.Controller),"A headquarters gathered ore.");
            for(int i=0;i<ticks;i++) game.WatchTick();
            var prior=journal.Capture();
            prior.Verify();
            Require(prior.FinalFingerprint==history.FinalFingerprint && prior.InputCount==history.InputCount+1,
                "Extra refused order changed the endpoint.");
            try { Check(prior); }
            catch(InvalidDataException e) when(e.Message.Contains($"Actual tick={history.EndTick} inputs={history.InputCount} winner={game.Winner}") &&
                                              e.Message.Contains($"Expected tick={prior.EndTick} inputs={prior.InputCount} winner={game.Winner}"))
            { return; }
            throw new InvalidOperationException("Recorded commands passed as current AI decisions.");
        }

        // Exercise both an AI cut with player renewals and an intervening one.
        // The rejected commands below exist only in detached archive copies.
        private static void CheckRenewalRoster(int active,int seats)
        {
            const int ticks=2*RenewalWindow;
            // Replay the live renewal interval from its occupied opening. A fresh
            // private deposit draw need not admit all five simultaneous claims.
            byte[]? recorded=active==ActiveRosterColumnSize/2 && seats==RidgeCapacity.Participants
                ? Scenario.Situation.ReadHostInput(Scenario.Situation.RenewalHalfEightRecipe).Bytes : null;
            var history=RenewalRoster(active,seats,ticks,out var bytes,out var reference,openingBytes:recorded);
            FreshRenewal(bytes,active);
            RejectRecording(()=>RidgeWatchWorkload.Read(bytes,active,seats,ticks),"renewals as computer-only play");
            var opening=history.Fork(history.StartTick,0);
            CheckReferenceSurvey(reference,opening);
            int leg=RenewalLegTicks(opening);
            int least=RenewalWindow+2*leg;
            int last=RenewalWindow+leg*(DirectiveCodec.QueueLimit+1);
            Require(RenewalOpeningTicks(opening,least)==least-RenewalWindow &&
                RenewalOpeningTicks(opening,last)==last-RenewalWindow,"Incorrect opening queue bounds.");
            foreach(int length in new[]{least-2*leg,least-1,last+1,last+2*leg})
            {
                try { RenewalOpeningTicks(opening,length); }
                catch(ArgumentException) { continue; }
                throw new InvalidOperationException($"Invalid worker renewal duration {length} admitted.");
            }
            var first=history.Inputs.First(i=>i.Origin==InputOrigin.Player);
            var worker=first.Order.Unit;
            int offset=history.Inputs.FindIndex(i=>i.Origin==InputOrigin.Player &&
                i.Tick>first.Tick && opening.Config.AIDue(i.Tick));
            Require(offset>0 && history.Inputs.Take(offset).Any(i=>i.Tick==history.Input(offset).Tick &&
                i.Origin==InputOrigin.Decision),"Expected a fresh decision before a coincident renewal.");
            var issued=history.Input(offset);
            void Reject(int seat,Directive order,InputOrigin origin=InputOrigin.Player)
            {
                var altered=RecordedMatch.Read(bytes);
                altered.Inputs.SetForTest(offset,new MatchInput(issued.Tick,seat,order,origin,true));
                try { RenewalReference(altered.Encode(),active); }
                catch(InvalidDataException e) when(e.Message.Contains("Unexpected owner or command") ||
                    e.Message.Contains("Unexpected extra renewal input")) { return; }
                throw new InvalidOperationException("Accepted a renewal outside the verified worker lane.");
            }
            Reject((issued.Seat+1)%seats,issued.Order);
            // Relabel an accepted outward command as a same-tick planner
            // takeover. Its following player return must no longer be admitted.
            Reject(issued.Seat,issued.Order,InputOrigin.Controller);
            var home=history.Input(offset+1).Order;
            Reject(issued.Seat,new Directive(Maneuver.March,issued.Order.Unit,home.X,home.Y,flags:OrderFlags.Direct));

            // The untouched controller sequence must agree up to the first
            // player order. Check actual displacement, not the accepted flag.
            var standard=ScenarioCommand.Branch(history,history.StartTick,0,ticks,"all",
                timingBranch:"renewal-controller-only");
            var prefix=history.Position(first.Tick,beforeOrders:true);
            var cut=history.Fork(first.Tick,prefix);
            var other=standard.Fork(first.Tick,standard.Position(first.Tick,beforeOrders:true));
            Require(cut.SaveState().SequenceEqual(other.SaveState()) &&
                standard.Inputs.All(r=>r.Origin is InputOrigin.Decision or InputOrigin.Controller),
                "Mixed control differed before any renewal.");
            var reader=history.Open(first.Tick,prefix);
            Contact Recipient(int tick)
            {
                reader.Advance(tick,history.Position(tick,beforeOrders:true));
                return reader.Game.View(first.Seat).Units.Single(u=>u.Id==worker);
            }
            var from=Recipient(first.Tick);
            var away=Recipient(first.Tick+leg);
            var back=Recipient(first.Tick+2*leg);
            Require(from.State==Work.Idle && from.X!=away.X && away.X==first.Order.X &&
                away.Y==from.Y && back.X==from.X && back.Y==from.Y && back.State==Work.Idle,
                "The first controlled worker did not complete its own round trip.");
            Console.WriteLine($"PASS staged renewal v{RidgeMap.Version}, "+
                $"{active} actors on {seats} seats, first owner order at {first.Tick}, {history.InputCount} inputs.");
        }

        // Cheap admission checks exercise the requested ordinary and larger
        // totals. Real large recordings are explicit trials, never inferred
        // from admission or added to every small regression run.
        private static void CheckCombinedLimits(int seats)
        {
            int first=RidgeCapacity.OpeningMobiles(RidgeConfig.Standard)+2; // HQ and a front patrol
            int last=RidgeCapacity.MobilePerSeat(seats,RidgeCapacity.Default,RidgeConfig.Standard.SiteLimit)+1;
            void Reject(int total,int[]? shares=null)
            {
                try { CombinedShares(total,seats,shares); }
                catch(ArgumentException) { return; }
                throw new Exception($"Invalid combined staging admitted for {total} actors.");
            }
            Require(CombinedShares(first*seats,seats).All(n=>n==first-1) &&
                CombinedShares(last*seats,seats).All(n=>n==last-1),"Lost a legal combined boundary.");
            Reject(first*seats-1);
            Reject(last*seats+1);
            Reject(int.MaxValue);
            Reject(first*seats,new[]{first});
            Reject(first*seats,Enumerable.Repeat(first+1,seats).ToArray());
            var uneven=Enumerable.Repeat(first,seats).ToArray();
            uneven[0]--; uneven[^1]++;
            Reject(first*seats,uneven);
            uneven=Enumerable.Repeat(last,seats).ToArray();
            uneven[0]--; uneven[^1]++;
            Reject(last*seats,uneven);
            foreach(int total in new[]{checked(2_000*seats),50_000})
            {
                if((long)last*seats<total)
                {
                    Reject(total);
                    Console.WriteLine($"Combined {total} on {seats} seats requires a larger profile.");
                    continue;
                }
                var mobile=CombinedShares(total,seats);
                Require(mobile.Sum()+seats==total && mobile.All(n=>n+1==total/seats) &&
                    RidgeConfig.Standard.TrySet(RidgeConfig.IndexOf("capacity"),mobile.Max(),out var rules) &&
                    RidgeCapacity.Admits(seats,rules,RidgeCapacity.Default),
                    "Combined trial disagrees with the deployed capacity policy.");
                Console.WriteLine($"Combined admission only {total} on {seats} seats with {mobile.Sum()} mobiles.");
            }
        }

        // Neither a grant nor a second accepted order creates another body.
        // Keep a paid job separate while it is still inside the producer.
        private static void CheckCombinedGrants()
        {
            var game=MatchFixtures.Create(RidgeCapacity.Participants,teamSize:2,sight:true,control:true);
            game.OpenAudience();
            using var history=Scenario.Record(game,watch:true);
            CommitRoster(game);
            var ally=game.View(1).Units.Single(c=>c.Seat==1 && c.Kind==Hull.Lead);
            var order=new Directive(Maneuver.March,ally.Id,ally.X,ally.Y);
            var baseId=game.FoundingId(0);
            game.StartWatchActivity();
            Require(game.View(0).Controls(1) && game.Apply(0,order) && game.Apply(1,order) &&
                !game.Apply(2,order),"Missing delegated order or accepted hostile command.");
            game.Step();
            var before=game.WatchPopulation;
            CheckPopulation(game,before);
            Require(before.Live==before.Opening && before.OpeningMobile+game.SeatCount==before.Live &&
                before.MovementTicks==0 && game.WatchActivity.Directed==1,
                "A repeated stationary command counted twice or moved an actor.");
            Scenario.Order(game,0,new Directive(Maneuver.Train,baseId,(int)Hull.Worker));
            game.Step();
            var paid=game.WatchPopulation;
            CheckPopulation(game,paid);
            Require(paid.Live==before.Live && paid.Queued==1 && paid.ProductionTicks>0 &&
                paid.Seats[0].ProductionTicks>0 && paid.Seats[1].ProductionTicks==0,
                "Queued production inflated the field roster or credited the wrong owner.");
            // The same grant that allowed March must never assign an allied
            // worker to a treasury, including via the standing order queue.
            var owner=game.View(1);
            var allyView=game.View(0);
            var hand=owner.Units.First(c=>c.Seat==1 && c.Kind==Hull.Worker);
            int node=RidgeLayout.HomeNode(owner.HomePad);
            var gather=new Directive(Maneuver.Gather,hand.Id,node);
            var prior=game.SaveState();
            Require(allyView.Controls(1) && allyView.ReportedContact(hand.Id) is Contact shared &&
                RidgeStanding.WorkerGatherEligibility(allyView,shared,node)=="Select your worker." &&
                !game.Apply(0,gather) &&
                !game.Apply(0,new Directive(Maneuver.Gather,hand.Id,node,flags:OrderFlags.Append)) &&
                prior.SequenceEqual(game.SaveState()) &&
                RidgeStanding.WorkerGatherEligibility(owner,hand,node)=="" && game.Apply(1,gather),
                "A tactical grant acquired resource rights or denied the actual owner.");
            history.Capture().Verify();
        }

        // Use the real Bailiff transfer. A new ID replaces the damaged crew
        // under its new owner. Neither a death nor an additional live unit.
        private static void CheckCombinedCapture()
        {
            var rules=Preset((GridField("captureTicks"),RidgeConfig.Setting(GridField("captureTicks")).Min));
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,false,
                RidgeMap.Generate(ScenarioRules.DefaultSeed,false));
            CommitRoster(game);
            var (officer,worker)=game.StagePopulationCapture();
            game.OpenAudience();
            using var history=Scenario.Record(game,watch:true);
            // The intended transfer takes three ticks. A live opening guard
            // previously killed the wounded target on the first one. Hold
            // through normal orders recorded alongside the capture.
            for(int seat=0;seat<game.SeatCount;seat++)
                foreach(var c in game.View(seat).Units)
                    if(c.Seat==seat && c.Health>0 && RidgeStanding.Armed(c.Kind) && c.Fire!=FirePolicy.Hold)
                        Order(game,seat,Maneuver.Stance,c.Id,(int)FirePolicy.Hold);
            var start=game.View(0);
            var original=Actor(game,1,worker);
            int alloy=RidgeGrid.CaptureCost(rules.Price(Hull.Worker),rules);
            int rare=RidgeGrid.CaptureCost(rules.RareCost(Hull.Worker),rules);

            void CheckCapture(bool ok,string message)
            {
                if(ok) return;
                var owner=game.View(0);
                var pilot=owner.ReportedContact(officer);
                var target=game.View(1).ReportedContact(worker);
                var impacts=owner.Events.Where(e=>e.Target==worker)
                    .Select(e=>$"{e.Source}/{e.Tick}/{e.Damage}/lethal={e.Lethal}");
                throw new InvalidOperationException($"{message} Tick {game.Tick}. " +
                    $"Bailiff {officer}: state {pilot?.State}, mode {pilot?.Detail.Mode}, " +
                    $"target {pilot?.Detail.Target}, ticks left {pilot?.Detail.Left}. Worker {worker}: " +
                    $"health {target?.Health}, state {target?.State}, coordinates {(target?.X,target?.Y)}. " +
                    $"Balance {owner.Stock}/{owner.Rare}. Impacts {string.Join(", ",impacts)}.");
            }

            game.StartWatchActivity();
            CivicAction(game,0,officer,FieldOp.Dislodge,worker);
            Advance(game,rules.CaptureTicks-1);
            var before=game.WatchPopulation;
            CheckPopulation(game,before);
            var pending=game.View(0);
            var plant=pending.ReportedContact(officer);
            var oldTarget=game.View(1).ReportedContact(worker);
            CheckCapture(plant!=null && plant.Detail.Mode==FieldOp.Dislodge && plant.Detail.Target==worker &&
                plant.Detail.Left==1 && oldTarget!=null && oldTarget.Seat==1 && oldTarget.Health==original.Health &&
                pending.Stock==start.Stock && pending.Rare==start.Rare && before.Casualties==0,
                "Transfer did not remain armed and unpaid through the last pending tick.");

            game.Step();
            var after=game.WatchPopulation;
            CheckPopulation(game,after);
            var finish=game.View(0);
            var transferred=finish.Units.Where(c=>c.Seat==0 && c.Crew.Lineage==worker).ToArray();
            CheckCapture(transferred.Length==1,
                $"Expected one transferred hull with the original lineage. Found {transferred.Length}.");
            var captured=transferred[0];
            CheckCapture(captured.Id!=worker && captured.Kind==original.Kind && captured.Health==original.Health &&
                game.View(1).ReportedContact(worker)==null && finish.Stock==start.Stock-alloy &&
                finish.Rare==start.Rare-rare && after.Live==before.Live && after.Mobile==before.Mobile &&
                after.Seats[0].Mobile==before.Seats[0].Mobile+1 &&
                after.Seats[1].Mobile==before.Seats[1].Mobile-1 && after.Seats[0].Arrivals==1 &&
                after.Seats[1].Withdrawals==1 && after.Casualties==0,"Transfer duplicated, lost or mischarged a live actor.");
            history.Capture().Verify();
            Console.WriteLine($"PASS paid transfer {worker} to {captured.Id}, live {before.Live}, zero casualties and verified replay.");
        }

        private static void CheckCombinedRoster(int seats)
        {
            CheckCombinedLimits(seats);
            int first=RidgeCapacity.OpeningMobiles(RidgeConfig.Standard)+2;
            var combined=Enumerable.Repeat(first+2,seats).ToArray();
            combined[0]=first;
            combined[^1]+=2;
            int total=combined.Sum();
            var shares=CombinedShares(total,seats,combined);
            int mobiles=shares.Sum();
            var history=ActiveRoster(mobiles,seats,CrossfireTicks,shares:shares);
            var data=history.Encode();
            var workload=new RidgeWatchWorkload(data,mobiles,seats,CrossfireTicks,out var end,shares:shares);
            var start=history.Fork(history.StartTick,0);
            var opening=start.WatchReport(RidgeWatch.All);
            CheckCombinedOpening(opening,shares);
            start.CheckWatchHandles(end);
            var population=workload.Population;
            Require(population.Opening==total && population.OpeningMobile==mobiles &&
                population.Seats.Select(s=>s.Opening).SequenceEqual(combined) &&
                population.Seats.Select(s=>s.OpeningMobile).SequenceEqual(shares),
                "Lost an unequal combined share at the first cut.");
            var projection=WorkloadReference(workload,end);
            var reference=System.Text.Encoding.UTF8.GetBytes(ScenarioFiles.Json(projection));
            ScenarioCommand.VerifyRosterAI(data,reference,true,total,combined);
            RejectRecording(()=>ScenarioCommand.VerifyRosterAI(data,reference,false,mobiles),"mobiles as all actors");
            RejectRecording(()=>ScenarioCommand.VerifyRosterAI(data,reference,false,total,combined.Reverse().ToArray()),
                "wrong seat split with the right total");
            // Exercise the restored ownership check directly without
            // decoding the same survey a second time for each bad split.
            RejectRecording(()=>start.CheckWatchOpening(mobiles,shares:shares.Reverse().ToArray()),
                "wrong seat ownership in a valid recording");
            RejectRecording(()=>start.CheckWatchOpening(mobiles),
                "unequal ownership as an even mobile stress control");
            RejectRecording(()=>CheckCombinedOpening(opening,shares.Reverse().ToArray()),"swapped occupied seats");
            Console.WriteLine($"PASS staged combined opening {total} on {seats} seats, " +
                $"{mobiles} mobiles, {population.Live} live after {CrossfireTicks} steps, fresh AI replay.");
        }

        internal static void ActiveRosterChecks() => Checks.RunFamilies("ACTIVE_ROSTER");

        private const int ActiveRosterColumnSize=512;

        internal static IEnumerable<Checks.Family> ActiveRosterFamilies()
        {
            yield return new("QueueBounds",CheckActiveRosterQueueBounds);
            yield return new("SharedGrants",CheckCombinedGrants);
            yield return new("Capture",CheckCombinedCapture);
            foreach(int seats in new[]{RidgeCapacity.PairedSeats,RidgeCapacity.Participants})
            {
                yield return new($"Combined.{seats}",()=>CheckCombinedRoster(seats));
                yield return new($"Movement.{seats}",()=>CheckActiveRosterMovement(seats));
                yield return new($"Maneuvers.{seats}",()=>CheckActiveRosterManeuvers(seats));
                yield return new($"RenewalHalf.{seats}",()=>CheckRenewalRoster(ActiveRosterColumnSize/2,seats));
                // A full column also exercises renewal when eight seats
                // can fill every smaller column with AI jobs.
                if(seats==RidgeCapacity.Participants)
                    yield return new($"RenewalFull.{seats}",()=>CheckRenewalRoster(ActiveRosterColumnSize,seats));
                yield return new($"HarvestJourney.{seats}",()=>CheckActiveRosterHarvest(seats));
                yield return new($"FreshWatch.{seats}",()=>CheckActiveRosterWatch(seats));
            }
            yield return new("PackedCrossfire",CheckActiveRosterCrossfire);
        }

        private static void CheckActiveRosterQueueBounds()
        {
            // Exactly one millimetre per tick, two ticks per leg. The queue
            // excludes the outbound order, including at its last legal slot.
            const int last=2*(DirectiveCodec.QueueLimit+1);
            Require(WatchReturnsAt(last)==DirectiveCodec.QueueLimit,"Lost the last worker waypoint.");
            foreach(int invalid in new[]{3,last+1})
                Require(WatchReturnsAt(invalid)==-1,"Accepted a missing or overlong worker queue.");
            static int WatchReturnsAt(int steps)
            {
                try { return Duel.WatchReturns(2,Duel.Rate,steps); }
                catch(ArgumentOutOfRangeException e) when(e.ParamName=="ticks") { return -1; }
            }
        }

        private static void CheckActiveRosterMovement(int participants)
        {
            const int active=100,ticks=CrossfireTicks;
            static void Reject(int count,int seats,int duration,string parameter,bool crossfire=false)
            {
                try { ActiveRoster(count,seats,duration,crossfire); }
                catch(ArgumentOutOfRangeException e) when(e.ParamName==parameter) { return; }
                throw new Exception("Admitted invalid Watch fixture "+parameter);
            }
            int limit=RidgeCapacity.MobilePerSeat(participants,RidgeCapacity.Default,RidgeConfig.Standard.SiteLimit);
            // One fewer than the smallest cohort leaves the final
            // participant without its required front patrol.
            int minimum=participants*(RidgeCapacity.OpeningMobiles(RidgeConfig.Standard)+1);
            Reject(minimum-1,participants,ticks,"active");
            Reject(participants*limit+1,participants,ticks,"active");
            Reject(active,participants,0,"ticks");
            Reject(active,participants+1,ticks,"participants");
            for(int shortCut=1;shortCut<CrossfireTicks;shortCut++)
                Reject(active,participants,shortCut,"ticks",crossfire:true);
            // Test the installed human roster boundary through deployment.
            // Opening the game needs only the founding crews. The small
            // formation below exercises every order and worker slot.
            int maximum=checked(participants*limit);
            var movement=RosterOpening(maximum,participants,computers:false);
            Require(movement.Config.Capacity==limit,"Movement lost the last mobile slot.");
            try
            {
                RosterOpening(maximum+1,participants,computers:false);
                throw new Exception("Movement admitted an extra mobile.");
            }
            catch(ArgumentOutOfRangeException error) when(error.ParamName=="active") { }
            Console.WriteLine($"PASS movement seats={participants} admitted={maximum} rejected={maximum+1}");
            CheckMovementRoster(active,participants);
        }

        private static void CheckActiveRosterManeuvers(int participants)
        {
            // The public seed does not fix private deposits. Freeze one
            // occupied opening and run the two workloads in independent worlds.
            var opening=RosterOpening(ActiveRosterColumnSize,participants,computers:true);
            var alternate=opening.CaptureCheckpoint().Restore();
            alternate.OpenAudience();
            Require(opening.CheckpointTerrain.SameDeposits(alternate.CheckpointTerrain) &&
                opening.SaveState().SequenceEqual(alternate.SaveState()),"Mixed activity comparison changed its opening.");
            var shuttle=RecordActiveRoster(opening,ActiveRosterColumnSize,Duel.Rate,shuttle:true);
            var baseline=RidgeWatchWorkload.Read(shuttle.Encode(),ActiveRosterColumnSize,participants,Duel.Rate).Activity;
            var maneuvers=RecordActiveRoster(alternate,ActiveRosterColumnSize,Duel.Rate,maneuvers:true);
            var mixedStart=maneuvers.Fork(maneuvers.StartTick,0);
            var mixedCut=mixedStart.WatchReport(RidgeWatch.All);
            if(participants==RidgeCapacity.PairedSeats) CheckManeuverOrders(mixedStart,maneuvers);
            CheckWatchRoles(mixedCut);
            var assigned=mixedCut.Units.Where(c=>c.Kind==Hull.Worker && c.NodeId>=0).Select(c=>c.Id).ToHashSet();
            // A clear legal scout start can still be on the wrong landmass.
            var coast=mixedCut.Layout.Coast ?? throw new Exception("Expected the coastal workload.");
            var island=coast.Islands.ToArray().Select(b=>(X:(b.L+b.R)/2,Y:(b.T+b.B)/2))
                .First(p=>RidgeConvoy.Fits(mixedCut.Layout,Hull.Scout,p.X,p.Y));
            var baseSite=mixedCut.Units.First(c=>c.Kind==Hull.Base);
            RejectRecording(()=>CheckLandAccess(coast,island.X,island.Y,baseSite),"detached scout lane");
            RejectRecording(()=>CheckManeuverWork(maneuvers,mixedCut,mixedCut,assigned),
                "deployment and commands without travel");
            RejectRecording(()=>CheckWorkerShuttle(shuttle,assigned),"missing founding harvest orders");
            var spread=RidgeWatchWorkload.Read(maneuvers.Encode(),ActiveRosterColumnSize,participants,Duel.Rate).Activity;
            Require(spread.Minimum>baseline.Minimum && spread.ActorTicks>baseline.ActorTicks,
                $"Maneuvers lost sustained activity on {participants} seats. Minimum {spread.Minimum} vs " +
                $"{baseline.Minimum}, actor ticks {spread.ActorTicks} vs {baseline.ActorTicks}.");
        }

        internal const string HarvestEightRetargetRecipe="harvest-eight-retarget";
        internal sealed record HarvestRetargetInputs(int Mobiles,int GuardSeat,int Guard,int Primary,int Alternate);

        internal static bool AtHarvestRetargetCut(Duel game,HarvestRetargetInputs expected)
        {
            if(game.Tick!=1 || !game.StagedSource || game.SeatCount!=RidgeCapacity.Participants ||
                !game.AllActiveSeatsReady || expected.Mobiles!=ActiveRosterColumnSize/2 ||
                (uint)expected.GuardSeat>=game.SeatCount || expected.Primary==expected.Alternate ||
                game.Deployment is not RidgeDeployment deployment) return false;
            var view=game.View(expected.GuardSeat);
            var guard=view.ReportedContact(expected.Guard);
            if(guard is not { Kind:Hull.Lead,Health:>0 } || guard.Seat!=expected.GuardSeat ||
                (guard.X,guard.Y)!=deployment.Home(expected.GuardSeat).Crew[0]) return false;
            bool RivalOutsideReach(int id) => view.ReportedContact(id) is { Kind:Hull.Patrol,Health:>0 } rival &&
                view.Hostile(rival.Seat) && !RidgeTargeting.Line(guard,rival).Within(view.Layout,guard.Reach);
            return RivalOutsideReach(expected.Primary) && RivalOutsideReach(expected.Alternate);
        }

        private static void CheckActiveRosterHarvest(int participants)
        {
            // Keep the mixed commands and combat window. Observe the paid
            // return to the off-axis seam on the same recorded match.
            int mixedTicks=5*RidgeConfig.Standard.GatherTicks;
            if(participants==RidgeCapacity.Participants)
            {
                var (game,expected)=Scenario.Situation.Load<HarvestRetargetInputs>(HarvestEightRetargetRecipe);
                Require(AtHarvestRetargetCut(game,expected),"Changed the saved eight-seat pursuit opening.");
                game.CheckWatchOpening(expected.Mobiles);
                var founders=Enumerable.Range(0,game.SeatCount)
                    .SelectMany(seat=>Enumerable.Range(1,game.Config.StartingWorkers)
                        .Select(slot=>RidgeHomestead.InitialHQ(seat,paired:false)+slot)).ToHashSet();
                using var recording=game.Recording!;
                RunActiveRoster(game,recording,mixedTicks,game.WatchDamage,crossfire:false,workerShuttle:true,
                    founders,harvestRenewal:true,retarget:expected);
                return;
            }
            ActiveRoster(ActiveRosterColumnSize/2,participants,mixedTicks,
                maneuvers:true,harvestRenewal:true);
        }

        private static void CheckActiveRosterWatch(int participants)
        {
            // Give the ordinary negative control the same time as crossfire.
            const int active=100,ticks=CrossfireTicks;
            var bytes=ActiveRoster(active,participants,ticks).Encode();
            var history=RecordedMatch.Read(bytes);
            history.Verify();
            CheckFreshRosterMismatch(history,active,participants);
            RejectRecording(()=>CheckCrossfire(history),"ordinary opening offered as automatic reacquisition");
            RejectRecording(()=>CheckWorkerShuttle(history),"ordinary opening offered as queued worker returns");
            if(participants==RidgeCapacity.PairedSeats) WatchDamageWindow(history,active,participants);
            RejectRecording(()=>RecordedMatch.Decode(bytes),"staged Watch player import");
            RejectRecording(()=>new RidgeWatch(history),"staged ordinary Watch");
            var opening=history.Window(history.StartTick,history.StartTick,0,0);
            var recovery=opening.Encode();
            RidgeWatchWorkload.VerifySaved(opening,recovery);
            RidgeWatchWorkload.VerifySaved(history,bytes);
            RejectRecording(()=>RidgeWatchWorkload.VerifySaved(history,recovery),"truncated completion as recovery");
            recovery[recovery.Length/2]^=1;
            RejectRecording(()=>RidgeWatchWorkload.VerifySaved(opening,recovery),"corrupt staged recovery");
            void BadCut(byte[] data,int count,int seats,int steps,string label) =>
                RejectRecording(()=>RidgeWatchWorkload.Read(data,count,seats,steps),label);
            foreach(bool overlap in new[]{false,true})
            {
                var blocked=history.Fork(history.StartTick,0);
                blocked.ObstructWatchCrew(overlap);
                RejectRecording(()=>blocked.CheckWatchOpening(active),
                    overlap ? "overlapping mobile bodies" : "a direct march through a headquarters");
            }
            var shifted=history.Fork(history.StartTick,0);
            shifted.ShiftWatchHeadquarters();
            using(var shiftedJournal=shifted.Record(watch:true))
            {
                for(int i=0;i<ticks;i++) shifted.WatchTick();
                var movedSite=shiftedJournal.Capture();
                movedSite.Verify();
                BadCut(movedSite.Encode(),active,participants,ticks,"relocated founding HQ");
            }
            // A player can submit the exact same order and reach the same
            // state. The input provenance must still fail both validators.
            var altered=history.Inputs.ToArray();
            int command=Array.FindIndex(altered,input=>input.Origin==InputOrigin.Controller);
            Require(command>=0,"No controller orders in the activity control.");
            var oldCommand=altered[command];
            altered[command]=new MatchInput(oldCommand.Tick,oldCommand.Seat,oldCommand.Order,
                InputOrigin.Player,oldCommand.Accepted);
            var forged=new RecordedMatch(altered,history.Marks,history.SnapshotEvery,
                history.FingerprintEvery,history.Seed,true,history.Scale);
            forged.Verify();
            var changed=forged.Encode();
            BadCut(changed,active,participants,ticks,"player order relabelled as an AI workload");
            RejectRecording(()=>RidgeWatchWorkload.VerifySaved(history,changed),"changed input with identical final state");
            BadCut(bytes,active-1,participants,ticks,"incorrect opening total");
            BadCut(bytes,active,participants==RidgeCapacity.PairedSeats ? RidgeCapacity.Participants :
                RidgeCapacity.PairedSeats,ticks,"incorrect participant count");
            BadCut(bytes,active,0,ticks,"missing participant count");
            BadCut(bytes,0,participants,ticks,"missing mobile total");
            BadCut(bytes,active,participants,0,"missing duration");
            BadCut(bytes,active,participants,ticks-1,"short duration");
            BadCut(history.Window(history.StartTick+1,history.EndTick).Encode(),active,participants,ticks-1,
                "wrong opening epoch");
            BadCut(history.Window(history.StartTick,history.EndTick).Encode(),active,participants,ticks,
                "same-tick opening after the AI inputs");
            var workload=new RidgeWatchWorkload(bytes,active,participants,ticks,out var end);
            // The path used for the receipt must reject a valid prefix, a
            // damaged file and a changed order with the same final state.
            string path=Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(path,bytes);
                Require(workload.ReadCompletedCycle(path).SequenceEqual(bytes),"Staged cycle did not round trip.");
                foreach(var invalid in new[]{opening.Encode(),recovery,changed})
                {
                    File.WriteAllBytes(path,invalid);
                    RejectRecording(()=>workload.ReadCompletedCycle(path),"wrong saved cycle");
                }
            }
            finally { File.Delete(path); }
            var watch=workload.Open(out var journal);
            using var owner=journal;
            Require(watch.Tick==history.StartTick && watch.Applied==0 && !watch.Playback &&
                workload.Decisions>=participants && workload.Decisions+workload.Controllers==history.InputCount &&
                workload.SourceSha256==ScenarioFiles.Hash(bytes).ToLowerInvariant(),"Wrong live opening cursor.");
            RejectRecording(()=>workload.Validate(watch,owner,out _),"premature worker completion");
            RejectRecording(()=>_ = watch.WorkloadActivity,"empty activity interval");
            var initial=watch.Observe(RidgeWatch.All);
            var crews=initial.Units.Where(c=>RidgeStats.Mobile(c.Kind)).ToDictionary(c=>c.Id);
            Require(initial.IsAllSeatsObserver && crews.Count==active && watch.SeatCount==participants &&
                initial.Config.Capacity==(active+participants-1)/participants &&
                crews.Values.All(c=>c.Health>0),"Incorrect active opening.");
            var lanes=crews.Values.ToArray();
            Require(ClearRosterCut(initial.Layout,lanes),"Restored Watch lanes intersect.");
            lanes[0]=lanes[1].Fork();
            Require(!ClearRosterCut(initial.Layout,lanes),"Accepted overlapping Watch lanes.");
            for(int seat=0;seat<participants;seat++)
            {
                var view=watch.Observe(seat);
                int expected=active/participants+(seat<active%participants ? 1 : 0);
                var counts=RidgeRecruitment.From(view);
                Require(initial.Participants[seat].Controller==RidgeController.Computer &&
                    counts.Mobile==expected && counts.Occupied==expected &&
                    history.Inputs.Any(i=>i.Seat==seat && i.Origin==InputOrigin.Decision),
                    $"Wrong population or missing AI decision on seat {seat}.");
            }
            RejectRecording(()=>workload.FullDigest(initial),"stale Full observation");
            // The player pins the final report even with excess credit.
            // Force distinct worker publications through that endpoint.
            watch.LiveStop=history.EndTick;
            watch.StampTicksPerStep=System.Diagnostics.Stopwatch.Frequency;
            long grant=((ticks+1)*1_000_000L+Duel.Rate-1)/Duel.Rate;
            Require(watch.PollLive(grant)==0,"Staged worker advanced on activation.");
            for(int step=1;step<=ticks;step++)
            {
                watch.DrainLive();
                long owed=(grant+step)*watch.SpeedTenths*Duel.Rate-step*(1_000_000L*RidgeWatch.Scale);
                Require(watch.PollLive(1)==1 && watch.Tick==initial.Tick+step &&
                    watch.LiveBacklog==(owed,step<ticks),"Staged worker skipped a publication or overshot its stop.");
            }
            var replay=workload.Validate(watch,owner,out var activity);
            CheckActivity(history,end,activity);
            var after=watch.Observe(RidgeWatch.All);
            var again=workload.Open(out var branch);
            using(branch)
            {
                var reopened=again.Observe(RidgeWatch.All);
                Require(after.IsPublished && reopened.IsPublished &&
                    !new DuelView().WithRoster(again.WatchFixture.Participants).IsPublished &&
                    again.Tick==initial.Tick && again.Applied==0 && again.WatchFixture!=watch.WatchFixture &&
                    RidgeWatchWorkload.ObservationHash(reopened)==RidgeWatchWorkload.ObservationHash(initial) &&
                    !ReferenceEquals(initial.Units[0],reopened.Units[0]),
                    "Reused input shared a mutable world, reports or future knowledge");
                RejectRecording(()=>workload.Validate(again,branch,out _),"end proof reused after reset");
                RejectRecording(()=>_ = again.WorkloadActivity,"prior actor counts reused after reset");
            }
            Require(after.Tick==history.EndTick && after.Events.Any(hit=>hit.Tick>initial.Tick && hit.Damage>0) &&
                after.Units.Any(c=>crews.TryGetValue(c.Id,out var old) && (c.X!=old.X || c.Y!=old.Y)),
                "Watch worker produced no movement or damage.");
            Require(replay.Encode().SequenceEqual(bytes),"Fresh worker changed AI inputs or authoritative state.");
            var full=end.WatchReport(RidgeWatch.All);
            string observed=workload.FullDigest(after);
            var moved=workload.Moved(after);
            var eventDelta=workload.EventDelta(after);
            Require(observed==workload.FullDigest(full) && moved>0 &&
                eventDelta>0 && workload.Mobile(after)>=moved &&
                workload.Damage==after.Events.Where(e=>e.Tick>initial.Tick).Sum(e=>(long)e.Damage) &&
                watch.WorkloadDamage==workload.Damage,
                "Full worker observation diverged or is idle.");
            RejectRecording(()=>workload.FullDigest(watch.Observe(0)),"private seat as Full");
            var incomplete=full.WithEvents(full.Events);
            incomplete.Units=full.Units.Skip(1).ToArray();
            Require(observed!=workload.FullDigest(incomplete) &&
                observed!=workload.FullDigest(full.WithEvents(Array.Empty<BattleEvent>())),
                "Full digest accepted missing contacts or events.");
            int privateReports=0;
            for(int seat=0;seat<participants;seat++)
            {
                Require(SeatPacket(watch.Observe(seat)).SequenceEqual(SeatPacket(end.View(seat))),
                    $"Private worker report diverged on seat {seat}.");
                privateReports++;
            }
            Scenario.ObserveOutcome($"fresh-worker-and-private-history/{participants}",new
            {
                Mobiles=crews.Count,
                Seats=watch.SeatCount,
                Start=initial.Tick,
                End=after.Tick,
                Moved=moved,
                Damage=watch.WorkloadDamage,
                EventDelta=eventDelta,
                PrivateReports=privateReports,
                SourceFingerprint=history.FinalFingerprint,
                ReplayFingerprint=replay.FinalFingerprint
            },casePrefix:FreshWatchOutcomePrefix);
            Console.WriteLine($"PASS staged {active} mobile actors, {participants} AI seats, tick {history.StartTick} to {after.Tick}, " +
                $"movement, damage, private reports, replay and worker {history.FinalFingerprint}");
        }

        private static void CheckActiveRosterCrossfire()
        {
            // Two full candidate words per seat leave a live mix of troops
            // after the first volley. Exercise ordinary workload admission
            // and all AI inputs from the archived pre-decision opening.
            const int crossfireSeats=RidgeCapacity.Participants, mixed=2*RidgeCandidateKernel.Width*crossfireSeats;
            var (history,source,terrain)=Scenario.Situation.ReadHostInput(OrderBatchesRecipe);
            CheckCrossfire(history,terrain);
            var changed=(byte[])source.Clone();
            changed[^1]^=1;
            RejectRecording(()=>RidgeWatchWorkload.ReadVerifiedFixture(history,changed,terrain,
                mixed,crossfireSeats,CrossfireTicks),"changed crossfire bytes with a verified journal");
            var crossfireWorkload=RidgeWatchWorkload.ReadVerifiedFixture(history,source,terrain,
                mixed,crossfireSeats,CrossfireTicks);
            var live=crossfireWorkload.Open(out var capture);
            using(capture)
            {
                var front=live.Observe(RidgeWatch.All);
                Require(ClearRosterCut(front.Layout,front.Units.Where(c=>RidgeStats.Mobile(c.Kind)).ToArray()),
                    "Crossfire swept lanes intersect.");
                live.PollLive((CrossfireTicks*1_000_000L+Duel.Rate-1)/Duel.Rate);
                while(live.Tick<crossfireWorkload.EndTick)
                {
                    live.DrainLive();
                    Require(live.PollLive(1)>0,"Stalled crossfire control.");
                }
                var saved=crossfireWorkload.Validate(live,capture,out _);
                Require(saved.Encode().SequenceEqual(source),"Crossfire changed AI inputs or state.");
                Console.WriteLine($"PASS {mixed} mobile crossfire, packed automatic reacquisition and live replay {saved.FinalFingerprint}");
            }
        }
    }
}
