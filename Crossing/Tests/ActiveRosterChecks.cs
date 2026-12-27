#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Controlled player movement only. Keep the deployed buildings. A row
        // reserves its whole forward sweep, even if a neighbour has stopped.
        internal (int Seat,Directive Outward,Directive Home)[] StageMovementRoster(int active)
        {
            const Hull kind=Hull.Worker;
            int travel=RidgeWatchWorkload.MovementStrideMm(this)*RidgeWatchWorkload.MovementLegTicks;
            int gap=Scale.Gap(kind,kind),pitch=gap+travel,dx=Math.Max(0,pitch/2-travel);
            int rise=(int)Math.Ceiling(Math.Sqrt((long)gap*gap-(long)dx*dx));
            var lanes=new List<(int Seat,int X,int Y,int Target)>(active);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0 ? -1 : 1;
                var owners=Enumerable.Range(0,SeatCount).Where(i=>BankOf(i)==bank).ToArray();
                int next=0,remaining=RidgeWatchWorkload.MobileAt(active,SeatCount,owners[next]);
                for(int y=layout.Top+gap/2,row=0;y<layout.Bottom && next<owners.Length;y+=rise,++row)
                for(int offset=RidgeLayout.Bank+gap/2+(row%2)*(pitch/2);
                    offset+travel<layout.Margin && next<owners.Length;offset+=pitch)
                {
                    int x=RidgeLayout.OriginX+sign*offset,target=x+sign*travel;
                    int seat=owners[next];
                    if(layout.Coast is { } sea && (sea.Island(x,y) || sea.Island(target,y)) ||
                        !RidgeConvoy.Fits(CurrentPassages,kind,x,y) || !RidgeConvoy.Fits(CurrentPassages,kind,target,y) ||
                        !ClearWatchLane(seat,kind,x,y,target,y) || !ClearWatchLane(seat,kind,target,y,x,y))
                        continue;
                    lanes.Add((seat,x,y,target));
                    if(--remaining==0 && ++next<owners.Length)
                        remaining=RidgeWatchWorkload.MobileAt(active,SeatCount,owners[next]);
                }
                if(next!=owners.Length) throw new InvalidDataException($"Insufficient clear worker lanes on bank {bank}.");
            }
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
                        int dx=(game.BankOf(u.Seat)==0 ? -1 : 1)*u.Speed/Rate;
                        lanes.Add((u.Key,u.MapX,u.MapY,u.MapX+leg*dx,u.MapX));
                    }
                    return;
                }
                int phase=(elapsed-1)%(2*leg)+1;
                for(int i=0;i<lanes.Count;i++)
                {
                    var lane=lanes[i];
                    var u=game.units.Hot.Resolve(lane.Key);
                    int goal=phase<=leg ? lane.Far : lane.X;
                    if(u==null || u.Y!=lane.Y || u.X!=u.MapX || u.Speed<=0 ||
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
        internal void StageWatchDamageControl(bool fire,int duration)
        {
            using var edit=new Scenario.Edit(this);
            foreach(var actor in units)
                if(actor.Damage>0) actor.Cooldown=actor.Period=duration+1;
            if(fire) units.Where(u=>u.Kind==Hull.Patrol)
                .OrderBy(u=>Math.Abs(u.MapX-RidgeLayout.OriginX)).First().Cooldown=0;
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
        }

        // One direct leg per clear lane, then alternating queued waypoints.
        // Size for unobstructed motion. The real AI can replace these orders
        // and real traffic can delay them. Never silently truncate the queue.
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

        // A staged cut begins after the real simultaneous deployment. Keep the
        // headquarters, leads, guards and harvesters. No actor or order is
        // injected once the recording starts.
        internal void StageWatchRoster(int active,bool crossfire,int shuttleTicks=0,bool maneuvers=false)
        {
            using var edit=new Scenario.Edit(this);
            int[] need=Enumerable.Range(0,SeatCount)
                .Select(i=>RidgeWatchWorkload.MobileAt(active,SeatCount,i)).ToArray();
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
            // the same formation works on either bank with two or eight seats.
            Hull[] front={Hull.Heavy,Hull.Patrol,Hull.Patrol,Hull.Worker,Hull.Patrol,
                Hull.Heavy,Hull.Patrol,Hull.Patrol,Hull.Scout,Hull.Patrol};
            var kinds=ranks.Distinct().ToArray();
            var half=kinds.ToDictionary(k=>k,k=>kinds.Max(other=>
                Scale.Gap(k,other)-Scale.Gap(other,other)/2));
            int bucket=kinds.Append(Hull.Lead).Max(k=>kinds.Max(j=>Scale.Gap(k,j)))+2*stride;
            var occupied=new Dictionary<(int,int),List<(Hull Kind,int Left,int Right,int Y)>>();
            bool Reserve(Hull kind,int x,int y,int target)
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
                    if(u.Kind==Hull.Worker && u.State==Work.Idle && !Apply(u.Seat,
                        new Directive(Maneuver.Gather,u.Id,RidgeLayout.HomeNode(homePads[u.Seat]),flags:OrderFlags.Direct)))
                        throw new InvalidOperationException($"Rejected opening harvest for worker {u.Id}.");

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
                    if(layout.Coast?.Island(x,y)==true)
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

            // A contested bridge gives even the smallest cohort immediate
            // contact. Everyone else moves on independent swept lanes.
            int pitch=2*half[Hull.Patrol]+stride;
            for(int seat=0;seat<SeatCount;seat++)
            {
                int dx=(2*seat+1-SeatCount)*pitch/2;
                if(!Add(seat,Hull.Patrol,RidgeLayout.OriginX+dx,layout.MainY,Math.Sign(dx)))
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
                int start=RidgeLayout.Bank+radius+(rank%2)*(step/2);
                rows.Add((kind,y,step,start));
                previous=radius;
                cursor=y+radius;
            }
            var bases=units.Where(u=>u.Kind==Hull.Base).ToArray();
            int sight=Config.Sight(Hull.Patrol),sector=2*sight;
            // Spread the first ranks across sight bands before closing
            // the intervening gaps. Retain every legal row for the dense rungs.
            var formation=maneuvers
                ? rows.OrderBy(r=>Math.Abs(r.Y-layout.MainY)%sight).ThenBy(r=>Math.Abs(r.Y-layout.MainY))
                : rows.OrderBy(r=>Math.Abs(r.Y-layout.MainY));
            foreach(var row in formation)
            {
                if(missing+pending==0) break;
                for(int offset=row.Start;offset<layout.LandMargin-stride && missing+pending>0;offset+=row.Pitch)
                for(int bank=0;bank<RidgeMap.Banks && missing+pending>0;bank++)
                {
                    int sign=bank==0 ? -1 : 1;
                    int x=RidgeLayout.OriginX+sign*offset;
                    if(missing==0)
                    {
                        if(layout.Coast!.Island(x,row.Y) ||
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
                    int seat=crossfire ? (bank+column)%SeatCount :
                        (bank+offset/sector+(row.Y-layout.Top)/sector)%SeatCount;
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

        private static Duel RosterOpening(int active,int participants,bool computers,bool bankTeams=true,bool relief=false)
        {
            const int seed=ScenarioRules.DefaultSeed;
            CheckRosterSeats(participants);
            var standard=RidgeConfig.Standard;
            int limit=RidgeCapacity.MobilePerSeat(participants,RidgeCapacity.Default);
            if(active/participants<RidgeCapacity.OpeningMobiles(standard)+(computers ? 1 : 0) ||
                active>(long)participants*limit) throw new ArgumentOutOfRangeException(nameof(active),
                $"Need a full deployment per seat and a front patrol for AI. Installed limit is {limit} per seat.");
            int capacity=RidgeWatchWorkload.MobileAt(active,participants,0);
            if(!standard.TrySet(RidgeConfig.IndexOf("capacity"),capacity,out var rules))
                throw new ArgumentException("Invalid mobile capacity.");
            // Preserve the recorded v13/v14 workload pair across changes to
            // fresh lobby maps. Both still use the production survey checks.
            var basis=RidgeMap.Generate(seed,false,rules.CoverCount).WithFrontier(true,true).WithCoast().WithBights();
            if(!RidgeMap.TryRollBoard(seed,false,rules.CoverCount,basis,out var map,relief))
                throw new InvalidOperationException("No playable integrated survey.");
            int expected=relief ? RidgeMap.ReliefVersion : RidgeMap.BightVersion;
            Require(map.BoardVersion==expected,$"Roster survey expected v{expected}, got v{map.BoardVersion}.");
            var people=MatchFixtures.People(participants,computers);
            if(!computers && bankTeams)
                foreach(var p in people)
                    people[p.Id]=new RidgeParticipant(p.Id,p.Bank,p.Faction,p.Controller,p.Bank);
            var roster=new RidgeRoster(people);
            var game=new Duel(new RidgeDeployment(roster,map,rules));
            // Nearby deployments can exchange fire at tick one. Open every
            // audience before the first step so their event streams agree.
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
            result["version"]=1;
            result.Add("kind","movement");
            result.Add("players",work.Players);
            result.Add("legTicks",RidgeWatchWorkload.MovementLegTicks);
            result.Add("strideMm",stride);
            result.Add("arrivals",progress.Arrivals);
            result.Add("departures",progress.Departures);
            result.Add("distanceMm",progress.DistanceMm);
            return result;
        }

        internal static RecordedMatch ActiveRoster(int active,int participants,int ticks,bool crossfire=false,
            bool shuttle=false,bool maneuvers=false)
        {
            if(ticks<(crossfire ? 2 : 1)) throw new ArgumentOutOfRangeException(nameof(ticks));
            if(shuttle && crossfire || maneuvers && (shuttle || crossfire))
                throw new ArgumentException("Choose one of worker shuttles, crossfire or maneuvers.");
            var game=RosterOpening(active,participants,computers:true);
            game.WatchTick();
            long openingDamage=game.WatchDamage;
            var founders=maneuvers ? game.WatchReport(RidgeWatch.All).Units
                .Where(c=>c.Kind==Hull.Worker).Select(c=>c.Id).ToHashSet() : null;
            game.StageWatchRoster(active,crossfire,shuttle || maneuvers ? ticks : 0,maneuvers);
            game.CheckWatchOpening(active);
            using var recording=Scenario.Record(game,watch:true);
            for(int i=0;i<ticks && game.Winner<0;i++) game.WatchTick();
            var match=recording.Capture();
            Require(match.StagedAtStart && match.StartTick==1 && match.EndTick-match.StartTick==ticks &&
                game.WatchDamage>openingDamage && match.Inputs.All(i=>
                    i.Origin is InputOrigin.Controller or InputOrigin.Decision),
                "Staged Watch stopped early, had no combat or accepted a non-AI input.");
            if(crossfire) CheckCrossfire(match);
            if(shuttle || maneuvers) CheckWorkerShuttle(match,founders);
            return match;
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

        private static RecordedMatch RunRenewal(Duel game,int active,int steps)
        {
            var jobs=new Renewals(game,active,steps);
            int[] planners=Enumerable.Range(0,game.SeatCount).ToArray();
            using var journal=Scenario.Record(game,watch:true);
            long optional=2L*jobs.WorkerLanes*((steps-jobs.Opening)/jobs.Trip);
            if(optional>journal.RemainingEntries)
                Console.Error.WriteLine($"All-survivor plan could request {optional} player commands. " +
                    $"Only {journal.RemainingEntries} journal entries remain before controller inputs and marks.");
            game.StartWatchActivity();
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

        internal static RecordedMatch RenewalRoster(int active,int seats,int steps,out byte[] bytes,out object reference,
            bool relief=false)
        {
            var game=RosterOpening(active,seats,computers:false,bankTeams:false,relief:relief);
            CommitRoster(game);
            game.StageWatchRoster(active,false,RenewalOpeningTicks(game,steps),maneuvers:true);
            var history=RunRenewal(game,active,steps);
            bytes=history.Encode();
            reference=RenewalReference(bytes,active,game);
            return history;
        }

        internal static void FreshRenewal(byte[] bytes,int active)
        {
            var original=RecordedMatch.Read(bytes);
            var live=original.Fork(original.StartTick,0);
            var fresh=RunRenewal(live,active,original.EndTick-original.StartTick);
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
            if(!history.StagedAtStart || !history.WorldScale || history.StartTick!=1 ||
                history.Marks[0].Applied!=0 || game.Participants.Paired || !game.CanWatch || !game.BothReady ||
                game.Config.Capacity!=RidgeWatchWorkload.MobileAt(active,seats,0))
                throw new InvalidDataException("Expected a staged mixed opening at the first tick.");
            var jobs=new Renewals(game,active,ticks);
            var opening=game.WatchReport(RidgeWatch.All);
            var founders=opening.Units.Where(c=>c.Kind==Hull.Worker && c.State==Work.Gather).Select(c=>c.Id).ToHashSet();
            if(opening.Layout.Coast is { } coast)
            {
                var homes=opening.Units.Where(c=>c.Kind==Hull.Base).ToDictionary(c=>c.Seat);
                foreach(var actor in opening.Units)
                    if(RidgeStats.Mobile(actor.Kind)) CheckLandAccess(coast,actor.X,actor.Y,homes[actor.Seat]);
            }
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
                    $"Board {opening.Layout.Code} v{opening.Layout.BoardVersion}, active {active}, seats {seats}, "+
                    $"lanes {jobs.WorkerLanes}, reassigned {jobs.Reassigned}, player orders {players}/{jobs.Issued}, "+
                    $"refused {jobs.Refused}, completed rounds {rounds.Count(x=>x.Completed>0)}, "+
                    $"combat {a.Combat}, economy {a.Economy}, damage {game.WatchDamage}, "+
                    $"steps {a.Steps}/{ticks}, applied {cursor.Applied}/{history.InputCount}, "+
                    $"accounted {decisions+controllers+players}, activity {a.Minimum}/{a.Maximum}/{a.ActorTicks} "+
                    $"vs {perStep.Min()}/{perStep.Max()}/{perStep.Sum(x=>(long)x)}.");
            var full=game.WatchReport(RidgeWatch.All);
            string fullHash=RidgeWatchWorkload.ObservationHash(full);
            string[] Packets(Duel source) => owners.Select(seat=>ScenarioFiles.Hash(SeatPacket(source.View(seat)))).ToArray();
            string[] hashes=Packets(game);
            if(live!=null && (!a.Same(live.WatchActivity) || !live.SaveState().SequenceEqual(game.SaveState()) ||
                RidgeWatchWorkload.ObservationHash(live.WatchReport(RidgeWatch.All))!=fullHash ||
                !hashes.SequenceEqual(Packets(live))))
                throw new InvalidDataException("Renewal replay changed activation, authority or audience.");
            return new {
                version=1,kind="renewal",active,seats,rate=Duel.Rate,staged=true,controller="Human",planners=owners,
                startTick=history.StartTick,endTick=history.EndTick,applied=history.InputCount,decisions,controllers,
                refusedControllers=refused,players,refusedPlayers=jobs.Refused,workerLanes=jobs.WorkerLanes,
                assignedByAI=jobs.Assigned,withdrawnFromTracker=jobs.Reassigned,legTicks=jobs.Leg,openingTicks=jobs.Opening,
                playerWindow=RenewalWindow,firstPlayerTick=firstPlayer,playerQuietSteps=firstPlayer-history.StartTick,
                cohort=deaths.Read(),perStep,
                rounds=rounds.Select(x=>new {tick=x.Tick,started=x.Started,completedEligible=x.Completed}),
                activity=new {movement=a.Movement,combat=a.Combat,economy=a.Economy,directed=a.Directed,
                    sensing=a.Sensing,actors=a.Actors,minimum=a.Minimum,maximum=a.Maximum,steps=a.Steps,actorTicks=a.ActorTicks},
                mobile=full.Units.Count(u=>RidgeStats.Mobile(u.Kind)),damage=game.WatchDamage,
                delivered=Credits().Zip(baseline,(end,start)=>end-start),seed=history.Seed,
                board=game.BoardCode,rules=game.Config.Digest,sourceSha256=ScenarioFiles.Hash(bytes).ToLowerInvariant(),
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

        // Replay two real volleys independently. The first must kill an
        // ordered target. The second must automatically pick a new enemy
        // and submit packed combat words. Only the player can certify Burst.
        private static void CheckCrossfire(RecordedMatch match)
        {
            var cursor=match.Open(match.StartTick,0);
            var game=cursor.Game;
            var opening=game.WatchReport(RidgeWatch.All);
            var damaged=opening.Units.Where(c=>c.Kind==Hull.Heavy && c.Health==1 && c.Maximum>c.Health)
                .Select(c=>c.Id).ToHashSet();
            var kernel=CandidateKernelChecks.PackedControl();
            game.CandidateKernel=kernel;
            int first=match.StartTick+1;
            cursor.Advance(first,match.Position(first,beforeOrders:true));
            var killed=game.WatchReport(RidgeWatch.All).Events.Where(e=>e.Tick==first && e.Lethal &&
                damaged.Contains(e.Target)).Select(e=>e.Target).ToHashSet();
            var released=match.Inputs.Where(i=>i.Tick==match.StartTick && i.Origin==InputOrigin.Controller &&
                i.Accepted && i.Order.Action==Maneuver.Attack && killed.Contains(i.Order.X))
                .Select(i=>i.Order.Unit).ToHashSet();
            long before=kernel.BurstCombatWords;
            cursor.Advance(first+1,match.Position(first+1,beforeOrders:true));
            if(kernel.Failed || kernel.BurstCombatWords==before ||
                !game.WatchReport(RidgeWatch.All).Units.Any(c=>c.Kind==Hull.Patrol && released.Contains(c.Id) &&
                    c.AttackId<=0 && c.FiringAt>0 && !killed.Contains(c.FiringAt)))
                throw new InvalidDataException($"No packed automatic reacquisition after {killed.Count} Heavy losses " +
                    $"and {released.Count} released attacks. Try a larger crossfire roster. {kernel}");
        }

        // Keep the existing computer workload projection. Only a fully
        // verified player history can supply the separate movement fields.
        internal static Dictionary<string,object> WorkloadReference(RidgeWatchWorkload workload,Duel end,Duel? live=null)
        {
            var full=end.WatchReport(RidgeWatch.All);
            var a=workload.Activity;
            string fullHash=workload.FullDigest(full);
            string[] Seats(Duel game) => Enumerable.Range(0,workload.SeatCount)
                .Select(seat=>ScenarioFiles.Hash(SeatPacket(game.View(seat)))).ToArray();
            var seats=Seats(end);
            if(live!=null && (!live.WatchActivity.Same(a) || !live.SaveState().SequenceEqual(end.SaveState()) ||
                RidgeWatchWorkload.ObservationHash(live.WatchReport(RidgeWatch.All))!=fullHash ||
                !Seats(live).SequenceEqual(seats)))
                throw new InvalidDataException("Movement replay changed work, authority or an audience.");
            return new Dictionary<string,object> {
                ["version"]=3,["active"]=workload.Active,["seats"]=workload.SeatCount,["rate"]=Duel.Rate,
                ["activity"]=new { movement=a.Movement,combat=a.Combat,economy=a.Economy,directed=a.Directed,
                    sensing=a.Sensing,actors=a.Actors,minimum=a.Minimum,maximum=a.Maximum,
                    steps=a.Steps,actorTicks=a.ActorTicks },
                ["startTick"]=workload.StartTick,["endTick"]=workload.EndTick,["firstApplied"]=0,["applied"]=workload.InputCount,
                ["decisions"]=workload.Decisions,["controllers"]=workload.Controllers,["seed"]=workload.Seed,["survey"]=workload.Survey,
                ["board"]=workload.Board,["rules"]=workload.Rules,["staged"]=workload.Staged,["paired"]=workload.Paired,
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

        private static void WatchDamageWindow(RecordedMatch original,int active,int seats)
        {
            int ticks=BattleEvent.RetentionTicks+1;
            foreach(bool fire in new[]{false,true})
            {
                var game=original.Fork(original.StartTick,0);
                game.StageWatchDamageControl(fire,ticks);
                var opening=game.WatchReport(RidgeWatch.All);
                using var recording=Scenario.Record(game,watch:true);
                game.WatchTick();
                var first=game.WatchReport(RidgeWatch.All);
                long hit=first.Events.Where(e=>e.Tick>opening.Tick).Sum(e=>(long)e.Damage);
                Require((hit>0)==fire,"Unexpected opening volley.");
                for(int i=1;i<ticks;i++) game.WatchTick();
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
                Require(control.Damage==hit && live.WorkloadDamage==hit &&
                    activity.Combat>0 &&
                    live.Observe(RidgeWatch.All).Events.All(e=>e.Damage==0),
                    "A combat hit expired from workload evidence.");
                Console.WriteLine($"PASS positive damage {hit} after {ticks} ticks and repair-only rejection.");
            }
        }

        internal static void HistoryHost(string host)
        {
            // Use a real deployment with a second automatic volley. The
            // checks worker and the server independently reconstruct it.
            const int seats=RidgeCapacity.Participants,active=2*RidgeCandidateKernel.Width*seats;
            var history=ActiveRoster(active,seats,2,crossfire:true);
            var bytes=history.Encode();
            var end=history.Fork(history.EndTick);
            using var receipt=new MemoryStream();
            using(var writer=new BinaryWriter(receipt,System.Text.Encoding.UTF8,true))
            {
                writer.Write(System.Security.Cryptography.SHA256.HashData(bytes));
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
                    if(!child.WaitForExit(30000)) throw new TimeoutException("Native history verifier did not exit.");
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
            Console.WriteLine($"PASS Native history, {seats} private packets and corrupt recording rejection.");
        }

        // Independent oracle for the short, stationary-economy control. Its
        // actors survive both ticks and all shots still fit the Full history.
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
                foreach(var hit in view.Events)
                    if(hit.Tick==tick && hit.Damage>0 && previous.ContainsKey(hit.Source))
                    { firing.Add(hit.Source); now.Add(hit.Source); }
                foreach(var item in history.Inputs)
                    if(item.Tick==tick-1 && item.Accepted && item.Origin==InputOrigin.Controller &&
                        previous.ContainsKey(item.Order.Unit))
                    { orders.Add(item.Order.Unit); now.Add(item.Order.Unit); }
                counts.Add(now.Count);
                all.UnionWith(now);
            }
            var expected=new RidgeWatchActivity(moving.Count,firing.Count,working.Count,orders.Count,
                previous.Count,all.Count,counts.Min(),counts.Max(),counts.Count,counts.Sum());
            Require(expected.Same(activity) && expected.Combat>0 && expected.Actors<expected.Sensing,
                $"Activity oracle got {activity.Movement}/{activity.Combat}/{activity.Economy}/{activity.Directed}/"+
                $"{activity.Sensing}/{activity.Actors}/{activity.Minimum}/{activity.Maximum}/{activity.ActorTicks}, "+
                $"expected {moving.Count}/{firing.Count}/{working.Count}/{orders.Count}/{previous.Count}/"+
                $"{all.Count}/{counts.Min()}/{counts.Max()}/{counts.Sum()}.");
            game.CheckWatchHandles(end);
        }

        // The opening can be busy while its workers run out of orders a few
        // ticks later. Check the actual restored queues and return travel, not
        // just the option or final displacement. AI may replace any order.
        private static void CheckWorkerShuttle(RecordedMatch history,HashSet<int>? founders=null)
        {
            int duration=history.EndTick-history.StartTick;
            var cursor=history.Open(history.StartTick,0);
            var opening=cursor.Game.WatchReport(RidgeWatch.All);
            if(founders!=null && opening.Layout.Coast is { } coast)
            {
                var homes=opening.Units.Where(c=>c.Kind==Hull.Base).ToDictionary(c=>c.Seat);
                foreach(var actor in opening.Units)
                    if(RidgeStats.Mobile(actor.Kind))
                        CheckLandAccess(coast,actor.X,actor.Y,homes[actor.Seat]);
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
                throw new InvalidDataException("Expected founding harvest travel on each seat and AI-directed non-worker travel.");
            Console.Error.WriteLine($"Verified founding harvest travel on {harvesting.Count} seats and " +
                $"{advancing} AI-directed non-workers displaced by tick {sample.Tick}.");
        }

        // Both armies already deploy here. Follow the ordering seat's visible
        // attack on a forward patrol, then demand damage after the checkpoint.
        // Revisit this witness if the survey or opening assignments change.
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
                if(guard==null || (guard.X,guard.Y)!=deployment.Home(input.Seat).Site.Muster(0)) continue;
                var foe=view.Units.FirstOrDefault(c=>c.Id==input.Order.X && c.Kind==Hull.Patrol && view.Hostile(c.Seat));
                if(foe==null) continue;
                var home=deployment.Home(foe.Seat);
                long Distance(int x,int y)
                {
                    long dx=(long)x-guard.X,dy=(long)y-guard.Y;
                    return dx*dx+dy*dy;
                }
                if(home.Crew.Contains((foe.X,foe.Y)) && Distance(foe.X,foe.Y)<Distance(home.Site.X,home.Site.Y))
                    pairs.Add((guard.Id,foe.Id));
            }
            return pairs;
        }

        // The first queued return proves movement. This compact replay also
        // covers repeated decisions, combat and an actual second harvest.
        // Revisit the sample interval if standard planning or haul times change.
        private static void CheckRenewals(RecordedMatch history)
        {
            var cursor=history.Open(history.StartTick,0);
            var prior=cursor.Game.WatchReport(RidgeWatch.All);
            int seats=prior.SeatCount,interval=prior.Config.ThinkTicks;
            var guards=MusterAttacks(history,cursor.Game);
            void CheckGuard(DuelView sample)
            {
                if(!sample.Events.Any(e=>e.Tick>history.StartTick && e.Damage>0 && guards.Contains((e.Source,e.Target))))
                    throw new InvalidDataException("No confirmed opening guard hit on an assigned forward patrol.");
            }
            RejectRecording(()=>CheckGuard(prior),"opening damage before the guard assignment");
            var founders=prior.Units.Where(c=>c.Kind==Hull.Worker && c.NodeId>=0)
                .ToDictionary(c=>c.Id,c=>c.NodeId);
            var delivered=new HashSet<int>();
            var renewed=new HashSet<int>();
            var directed=new HashSet<int>();
            // The fourth seat on each bank shares a district. Keep per-seat
            // credits visible even when only one crew serves that source.
            var districts=Enumerable.Range(0,seats).Select(s=>RidgeLayout.HomeNode(prior.HomeFor(s))).ToHashSet();
            int[] Credits() => Enumerable.Range(0,seats).Select(s=>cursor.Game.View(s).Delivered).ToArray();
            var ledger=Credits();
            void CheckDistricts()
            {
                if(!districts.SetEquals(renewed.Select(id=>founders[id])))
                    throw new InvalidDataException($"Expected renewed harvest in each district. Alloy credits {string.Join(',',ledger)}.");
            }

            int input=0,rounds=0;
            bool unpaid=false;
            while(prior.Tick+interval<=history.EndTick)
            {
                int tick=prior.Tick+interval;
                int end=history.Position(tick,beforeOrders:true);
                var decisions=new HashSet<int>();
                while(input<end)
                {
                    var item=history.Inputs[input++];
                    if(item.Origin==InputOrigin.Decision && item.Tick==prior.Tick) decisions.Add(item.Seat);
                    if(item.Origin!=InputOrigin.Controller || !item.Accepted) continue;
                    if(item.Order.Action is Maneuver.March or Maneuver.Attack) directed.Add(item.Order.Unit);
                    else directed.Remove(item.Order.Unit);
                }
                cursor.Advance(tick,end);
                var report=cursor.Game.WatchReport(RidgeWatch.All);
                var old=prior.Units.ToDictionary(c=>c.Id);
                if(rounds==0)
                {
                    if(seats==RidgeCapacity.Participants)
                    {
                        CheckGuard(report);
                        Console.WriteLine($"PASS guard fire after {guards.Count} forward patrol assignments.");
                    }
                    else RejectRecording(()=>CheckGuard(report),"unrelated fire as an assigned guard hit");
                }
                if(decisions.Count!=seats || !report.Events.Any(e=>e.Tick>prior.Tick && e.Damage>0) ||
                    !report.Units.Any(c=>c.Kind is Hull.Patrol or Hull.Scout or Hull.Heavy &&
                        directed.Contains(c.Id) && old.TryGetValue(c.Id,out var before) && (c.X!=before.X || c.Y!=before.Y)))
                    throw new InvalidDataException($"Missing decisions, AI-directed travel or damage through tick {tick}.");

                var credit=Credits();
                bool loaded=false;
                foreach(var crew in report.Units)
                {
                    if(!founders.TryGetValue(crew.Id,out int node) || crew.NodeId!=node) continue;
                    if(crew.State==Work.Return && crew.Cargo>0) loaded=true;
                    if(crew.State!=Work.Gather || crew.Cargo!=0) continue;
                    if(old.TryGetValue(crew.Id,out var carrier) && carrier.NodeId==node &&
                        carrier.State==Work.Return && carrier.Cargo>0 && carrier.CargoKind==0 &&
                        credit[crew.Seat]>ledger[crew.Seat]) delivered.Add(crew.Id);
                    if(delivered.Contains(crew.Id) && crew.WorkTicks>0) renewed.Add(crew.Id);
                }
                prior=report;
                ledger=credit;
                rounds++;
                if(!unpaid && loaded && ledger.All(c=>c==0))
                {
                    RejectRecording(CheckDistricts,"a load in transit as renewed harvest");
                    unpaid=true;
                }
            }
            Require(unpaid,"Missed the negative control before the first alloy delivery.");
            CheckDistricts();
            Console.WriteLine($"PASS {rounds} mixed intervals on {seats} seats, {renewed.Count} returning harvesters " +
                $"across {districts.Count} districts. Alloy credits {string.Join(',',ledger)}.");
        }

        // Two small formations catch missing departures, false acceptance
        // from a directed no-op and stale activity after the last waypoint.
        private static void CheckMovementRoster(int active,int participants)
        {
            var history=MovementRoster(active,participants,out var bytes,out _);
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
            Require(idle.WatchActivity.Minimum==0 && idle.WatchActivity.Sensing==active,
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
                var reference=ScenarioFiles.Json(WorkloadReference(work,end));
                return ScenarioCommand.VerifyFreshAI(data,System.Text.Encoding.UTF8.GetBytes(reference));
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
        private static void CheckRenewalRoster(int active,int seats,bool relief=false)
        {
            const int ticks=2*RenewalWindow;
            var history=RenewalRoster(active,seats,ticks,out var bytes,out _,relief);
            FreshRenewal(bytes,active);
            RejectRecording(()=>RidgeWatchWorkload.Read(bytes,active,seats,ticks),"renewals as computer-only play");
            var opening=history.Fork(history.StartTick,0);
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
            int offset=Array.FindIndex(history.Inputs,i=>i.Origin==InputOrigin.Player &&
                i.Tick>first.Tick && opening.Config.AIDue(i.Tick));
            Require(offset>0 && history.Inputs.Take(offset).Any(i=>i.Tick==history.Input(offset).Tick &&
                i.Origin==InputOrigin.Decision),"Expected a fresh decision before a coincident renewal.");
            var issued=history.Input(offset);
            void Reject(int seat,Directive order,InputOrigin origin=InputOrigin.Player)
            {
                var altered=RecordedMatch.Read(bytes);
                altered.Inputs[offset]=new MatchInput(issued.Tick,seat,order,origin,true);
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
            var standard=ScenarioCommand.Branch(history,history.StartTick,0,ticks,"all");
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
            Console.WriteLine($"PASS staged renewal v{opening.View(0).Layout.BoardVersion}, "+
                $"{active} actors on {seats} seats, first owner order at {first.Tick}, {history.InputCount} inputs.");
        }

        internal static void ActiveRosterChecks()
        {
            const int active=100,ticks=2;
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
            foreach(int participants in new[]{RidgeCapacity.PairedSeats,RidgeCapacity.Participants})
            {
                static void Reject(int count,int seats,int duration,string parameter,bool crossfire=false)
                {
                    try { ActiveRoster(count,seats,duration,crossfire); }
                    catch(ArgumentOutOfRangeException e) when(e.ParamName==parameter) { return; }
                    throw new Exception("Admitted invalid Watch fixture "+parameter);
                }
                int limit=RidgeCapacity.MobilePerSeat(participants,RidgeCapacity.Default);
                // One fewer than the smallest cohort leaves the final
                // participant without its required front patrol.
                int minimum=participants*(RidgeCapacity.OpeningMobiles(RidgeConfig.Standard)+1);
                Reject(minimum-1,participants,ticks,"active");
                Reject(participants*limit+1,participants,ticks,"active");
                Reject(active,participants,0,"ticks");
                Reject(active,participants+1,ticks,"participants");
                Reject(active,participants,ticks-1,"ticks",crossfire:true);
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
                // Compare both full replays on the same roster size and interval.
                // Revisit the comparison if the survey or control policy changes.
                const int columnSize=512;
                var shuttle=ActiveRoster(columnSize,participants,Duel.Rate,shuttle:true);
                var baseline=RidgeWatchWorkload.Read(shuttle.Encode(),columnSize,participants,Duel.Rate).Activity;
                var maneuvers=ActiveRoster(columnSize,participants,Duel.Rate,maneuvers:true);
                var mixedCut=maneuvers.Fork(maneuvers.StartTick,0).WatchReport(RidgeWatch.All);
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
                var spread=RidgeWatchWorkload.Read(maneuvers.Encode(),columnSize,participants,Duel.Rate).Activity;
                Require(spread.Minimum>baseline.Minimum && spread.ActorTicks>baseline.ActorTicks,
                    $"Maneuvers lost sustained activity on {participants} seats. Minimum {spread.Minimum} vs " +
                    $"{baseline.Minimum}, actor ticks {spread.ActorTicks} vs {baseline.ActorTicks}.");
                // A half-column keeps the multi-decision control small.
                // Allow time for pickup, transport and another harvest.
                CheckRenewalRoster(columnSize/2,participants);
                // The relief opening can assign every half-column worker to
                // an AI job on eight seats. Keep the historical control and
                // exercise the same owner checks with a full column there.
                if(participants==RidgeCapacity.Participants)
                    CheckRenewalRoster(columnSize,participants,relief:true);
                var renewed=ActiveRoster(columnSize/2,participants,3*RidgeConfig.Standard.GatherTicks,maneuvers:true);
                CheckRenewals(RecordedMatch.Read(renewed.Encode()));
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
                Require(initial.PublicAudience && crews.Count==active && watch.SeatCount==participants &&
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
                Require(observed==workload.FullDigest(full) && workload.Moved(after)>0 &&
                    workload.EventDelta(after)>0 && workload.Mobile(after)>=workload.Moved(after) &&
                    workload.Damage==after.Events.Where(e=>e.Tick>initial.Tick).Sum(e=>(long)e.Damage) &&
                    watch.WorkloadDamage==workload.Damage,
                    "Full worker observation diverged or is idle.");
                RejectRecording(()=>workload.FullDigest(watch.Observe(0)),"private seat as Full");
                var incomplete=full.WithEvents(full.Events);
                incomplete.Units=full.Units.Skip(1).ToArray();
                Require(observed!=workload.FullDigest(incomplete) &&
                    observed!=workload.FullDigest(full.WithEvents(Array.Empty<BattleEvent>())),
                    "Full digest accepted missing contacts or events.");
                for(int seat=0;seat<participants;seat++)
                    Require(SeatPacket(watch.Observe(seat)).SequenceEqual(SeatPacket(end.View(seat))),
                        $"Private worker report diverged on seat {seat}.");
                Console.WriteLine($"PASS staged {active} mobile actors, {participants} AI seats, tick {history.StartTick} to {after.Tick}, " +
                    $"movement, damage, private reports, replay and worker {history.FinalFingerprint}");
            }

            // Two full candidate words per seat leave a live mix of troops
            // after the first volley. Exercise ordinary workload admission
            // and all AI inputs from the archived pre-decision opening.
            const int crossfireSeats=RidgeCapacity.Participants, mixed=2*RidgeCandidateKernel.Width*crossfireSeats;
            var source=ActiveRoster(mixed,crossfireSeats,ticks,crossfire:true).Encode();
            var crossfireWorkload=RidgeWatchWorkload.Read(source,mixed,crossfireSeats,ticks);
            var live=crossfireWorkload.Open(out var capture);
            using(capture)
            {
                var front=live.Observe(RidgeWatch.All);
                Require(ClearRosterCut(front.Layout,front.Units.Where(c=>RidgeStats.Mobile(c.Kind)).ToArray()),
                    "Crossfire swept lanes intersect.");
                live.PollLive((ticks*1_000_000L+Duel.Rate-1)/Duel.Rate);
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
