#nullable enable
using System;

namespace Crossing
{
    public sealed partial class Duel
    {
        private int serviceCandidates;
        partial void CountServiceCandidate() => ++serviceCandidates;
        private int threatCandidates;
        partial void CountThreatCandidate() => ++threatCandidates;

        private sealed partial class CandidateGrid
        {
            internal int ShapeComparisons;
            partial void CountOriginComparison() => ++ShapeComparisons;

            // For these point lists each cell has one range, with words
            // newest first for the local sensor hint. A public query still
            // combines them in ascending actor order through CandidateRows.
            internal void CheckPublishedRanges()
            {
                bool Complete()
                {
                    int through=0;
                    for(int i=0;i<width*height;i++)
                    {
                        int head=heads[i];
                        if(head==0) continue;
                        if(head!=through+1 || links[through].Next>=0) return false;
                        int last=-links[through].Next;
                        if(last<=through || last>used) return false;
                        int prior=int.MaxValue;
                        while(through<last)
                        {
                            ref var link=ref links[through++];
                            if(link.Bits==0 || link.Word>=prior) return false;
                            prior=link.Word;
                        }
                    }
                    return through==used;
                }
                if(!Complete() || used==0 || -links[0].Next<=1)
                    throw new InvalidOperationException("Missing packed candidate range");
                int end=links[0].Next;
                links[0].Next=-1;
                if(Complete()) throw new InvalidOperationException("Accepted a truncated cell");
                links[0].Next=end;
                int first=links[0].Word;
                links[0].Word=links[1].Word;
                if(Complete()) throw new InvalidOperationException("Accepted a duplicate cell word");
                links[0].Word=first;
            }
        }

        internal void CheckSpatialRanges(bool ammunition)
        {
            using var edit=new Scenario.Edit(this);
            units.Clear();
            int x=RidgeLayout.OriginX,y=layout.MainY,reach=Config.Sight(Hull.Worker);
            var probe=new CandidateGrid();
            int far=x+reach+2*probe.Pitch;
            Unit Worker()
            {
                var w=RidgeAdd(0,Hull.Worker,(x,y));
                w.PostX=x; w.PostY=y;
                w.Duty=Duty.Service;
                if(ammunition) w.AmmoPack=Config.Magazine;
                return w;
            }
            Unit Job(int where)
            {
                var actor=RidgeAdd(0,ammunition ? Hull.Heavy : Hull.Patrol,(where,y));
                if(ammunition) actor.Rounds=0;
                else actor.Health--;
                return actor;
            }
            int Claimed(Unit u) => ammunition ? u.ResupplyId : u.RepairId;
            var first=Worker();
            var second=Worker();
            int n=CandidateGrid.MinRoster;
            // Interleave distant cells across word boundaries. The two
            // equidistant local jobs fall in different words as well.
            var a=Job(x);
            for(int i=0;i<n;i++) Job(i%2==0 ? far : far+2*probe.Pitch);
            var b=Job(x);
            stock[0]=Config.RepairCost;
            keepAlloy[0]=0;
            var jobs=new ServiceJobs(this);
            var points=ammunition ? jobs.Guns : jobs.Damaged;
            probe.BuildPoints(this,points);
            probe.CheckPublishedRanges();
            var rows=probe.Selection();
            probe.Targets(rows,x,y,far-x+2*probe.Pitch);
            var all=new CandidateRows(rows,points.Count);
            for(int i=0;i<points.Count;i++)
                if(all.Next()!=i) throw new InvalidOperationException("Changed point-list order");
            if(all.Next()!=-1) throw new InvalidOperationException("Duplicate service candidate");

            serviceCandidates=0;
            if(SeekService(first,jobs)!=Standby.Ready || Claimed(first)!=a.Id || serviceCandidates!=points.Count)
                throw new InvalidOperationException("Cold service dispatch changed its tie or order");
            jobs.Claim(first);
            int before=serviceCandidates;
            if(SeekService(second,jobs)!=Standby.Ready || Claimed(second)!=b.Id || serviceCandidates-before!=2)
                throw new InvalidOperationException("Local dispatch lost a live claim or scanned distant jobs");
            var index=ammunition ? ammunitionCells : repairCells;
            if(index==null) throw new InvalidOperationException("Missing live service index");
            index.CheckPublishedRanges();
            Console.WriteLine($"PASS {(ammunition ? "Ammunition" : "Repair")} ordered service rows {before} to {serviceCandidates-before}");
        }

        // Deliberate phase edits around the last ranked observer. A cold
        // scan must see the same edge through every current grant. A stale
        // inactive row must fail before the production reader repairs it.
        internal void CheckEngineeringEyes(bool shared)
        {
            const int viewer=2,ally=3,enemy=1;
            units.Clear();
            var (x,y)=SpanPoint(CurrentPassages,0,0);
            int far=RidgeLayout.OriginX+layout.Margin-1;
            while(units.Count<CandidateGrid.MinRoster) RidgeAdd(enemy,Hull.Patrol,(far,y));
            var eye=RidgeAdd(ally,Hull.Scout,(x,y));
            var grid=candidates=new CandidateGrid();
            int rank=units.Count-1;
            int repairs=0,kept=0,refused=0;
            bool Indexed(int seat) => SeeSpan(seat,0,new MapSight(grid,grid.Selection()));
            void Check(bool ok,string why)
            {
                if(!ok) throw new InvalidOperationException("Passage observations: "+why);
            }
            void Cut(string label,Action change,bool visible,bool reuse=false,bool moved=false,bool stale=false)
            {
                Tick++;
                EnterPhase(RidgePhase.Combat);
                long rows=grid.OriginRows;
                grid.Build(this,Phase);
                grid.VolleyOrigins(this);
                Check(grid.OriginRows==rows && grid.Ready(this,Phase),label+" repeated combat origin walk");
                change();
                rows=grid.OriginRows;
                EnterPhase(RidgePhase.Engineering);
                bool ordered=SeeSpan(ally,0,default);
                Check(ordered==visible && SeeSpan(viewer,0,default)==(visible && shared),label+" ordered control");
                if(stale)
                {
                    Check(Indexed(ally)!=ordered,label+" stale negative was ineffective");
                    refused++;
                }
                long warmed=grid.ReusedSensors;
                int compared=grid.ShapeComparisons;
                ObservePassages();
                Check((grid.ReusedSensors>warmed)==reuse && grid.OriginRows-rows==(reuse ? 0 : units.Count) &&
                    (grid.ShapeComparisons>compared)==moved,label+" incorrect invalidation range");
                Check(Indexed(ally)==ordered && Indexed(viewer)==(ordered && shared) &&
                    (lastSpan[ally,0]?.LastSeen==Tick)==ordered &&
                    (lastSpan[viewer,0]?.LastSeen==Tick)==(ordered && shared),label+" disclosure or tick");
                if(visible)
                    Check(grid.LiveObserver(this,ally,rank) && grid.Origin(this,rank).Sensor==FieldSensor(eye),
                        label+" stale profile");
                if(reuse) kept++; else repairs++;
            }
            try
            {
                Cut("unchanged",()=>{},true,reuse:true);
                Cut("nonlethal",()=>eye.Health--,true,reuse:true);
                Cut("reversed casualty",()=>{ eye.Health=0; eye.Health=eye.Maximum; },true);
                Cut("private reader",()=>grid.BuildSensors(this,enemy),true);
                Cut("reversed move",()=>{ eye.X++; eye.X--; },true,moved:true);
                Cut("deployment",()=>eye.FieldDeployed=true,true);
                Cut("foundation",()=>eye.BuildTicks=1,false);
                Cut("completed",()=>eye.BuildTicks=0,true,stale:true);
                Cut("casualty",()=>eye.Health=0,false);
                Cut("restored",()=>eye.Health=eye.Maximum,true,stale:true);
                Cut("missing centre",()=>eye.X=far,false,moved:true);
                Cut("returned centre",()=>eye.X=x,true,moved:true,stale:true);
                Cut("owner replacement",()=>
                {
                    units.Remove(eye);
                    units.Add(new Unit(eye.Id,enemy,eye.Kind,x,y,sides[enemy]));
                },false,moved:true);
                Console.WriteLine($"PASS passage grants={shared} kept={kept} refreshed={repairs} stale={refused} rows={units.Count}");
            }
            finally { EnterPhase(RidgePhase.Idle); }
        }

        internal void CheckThreatRanges(bool shared)
        {
            const int viewer=2, ally=3, enemy=1, neutral=0;
            // A threat query can sample any point. A route control needs
            // clear ground in both the real and the requesting seat's map.
            // Use a live founding worker's usable ground rather than the
            // old geographic origin, which need not lie on a surveyed deck.
            (int X,int Y,int EndX,int EndY) RouteControl()
            {
                int step=RidgeLayout.Clearance;
                foreach(var worker in units.ForSeat(viewer).Actors)
                {
                    if(worker.Kind!=Hull.Worker || worker.Health<=0 || worker.BuildTicks!=0) continue;
                    int a=worker.MapX,b=worker.MapY;
                    var known=PassagePlan(viewer,a,b);
                    foreach(var (dx,dy) in new[]{(step,0),(-step,0),(0,step),(0,-step)})
                    {
                        int tx=a+dx,ty=b+dy;
                        if(known.Clear(a,b,tx,ty) && CurrentPassages.Clear(a,b,tx,ty))
                            return (a,b,tx,ty);
                    }
                }
                throw new InvalidOperationException("Threat route fixture has no clear founding leg in both maps");
            }
            var (routeX,routeY,endX,endY)=RouteControl();
            int x=RidgeLayout.OriginX,y=layout.MainY;
            int margin=layout.Margin-1;
            int far=RidgeLayout.OriginX+(routeX>=RidgeLayout.OriginX ? -margin : margin);
            units.Clear();
            // Distant armed rows precede the only nearby weapon.
            // A non-owner can disclose it only when the team grants sight.
            while(units.Count<CandidateGrid.MinRoster) RidgeAdd(enemy,Hull.Patrol,(far,y));
            var eye=RidgeAdd(ally,Hull.Worker,(x,y));
            var gun=RidgeAdd(enemy,Hull.Patrol,(x,y));
            gun.Damage=gun.Range=0; // A private reduction must not change the public warning.
            EnterPhase(RidgePhase.FinalObservation);
            var grid=PrepareSensors() ?? throw new InvalidOperationException("Missing shared threat control");
            EnterPhase(RidgePhase.Standing);

            int Check(bool expected)
            {
                grid.Sensors=false;
                threatCandidates=0;
                bool ordered=Threat(viewer,x,y);
                int direct=threatCandidates;
                grid.Sensors=true;
                threatCandidates=0;
                bool local=Threat(viewer,x,y);
                if(ordered!=expected || local!=ordered || !grid.SharedOrigins(this) || threatCandidates>=direct)
                    throw new InvalidOperationException($"Threat {local}/{ordered}, expected {expected}, rows {threatCandidates}/{direct}");
                return threatCandidates;
            }
            grid.ShapeComparisons=0;
            int visits=Check(shared);
            grid.BuildSensors(this,null);
            if(Check(shared)!=1 || visits!=1 || grid.ShapeComparisons!=0)
                throw new InvalidOperationException("A current threat cut revisited distant rows or rechecked all origins");
            Console.WriteLine($"PASS shared sight {shared}, ordered threat rows {units.Count} to {visits}");

            eye.X=far;
            if(grid.SharedOrigins(this)) throw new InvalidOperationException("A moved eye kept its sight stamp");
            Check(false);
            if(grid.ShapeComparisons==0) throw new InvalidOperationException("A stale shape bypassed validation");
            eye.X=x;
            Check(shared);
            gun.BuildTicks=1;
            Check(false);
            gun.BuildTicks=0;
            Check(shared);

            // Allied and neutral guns at the same point as a disclosed
            // hostile must agree with the industrial route check. Physical
            // projectile interception is exercised separately in GuardLane.
            x=routeX; y=routeY;
            gun.X=x; gun.Y=y;
            var allied=RidgeAdd(ally,Hull.Patrol,(x,y));
            RidgeAdd(neutral,Hull.Patrol,(x,y));
            var own=RidgeAdd(viewer,Hull.Patrol,(x,y));
            var route=new System.Collections.Generic.Stack<(int X,int Y)>();
            route.Push((endX,endY));
            if(!SeesPoint(viewer,endX,endY,default))
                throw new InvalidOperationException("Threat route fixture endpoint is outside the owner's sight");
            void Trip(bool expected,string reason)
            {
                grid.Sensors=false;
                bool ordered=SafeTrip(own,route);
                grid.Sensors=true;
                bool local=SafeTrip(own,route);
                if(ordered!=expected || local!=ordered)
                    throw new InvalidOperationException($"Threat route {local}/{ordered}, expected {expected}: {reason}");
            }
            Check(true);
            Trip(false,"visible hostile weapon");
            units.Remove(gun);
            Check(false);
            Trip(true,"living allied, neutral and own weapons only");
            allied.Health=0;
            Check(false);
            Trip(true,"dead allied weapon with neutral and own weapons");
            EnterPhase(RidgePhase.Work);
            if(Threat(viewer,x,y) || grid.SharedOrigins(this) || Threat(viewer,x,y) || !grid.SharedOrigins(this))
                throw new InvalidOperationException("Work did not defer a cold threat index until a repeat");
            EnterPhase(RidgePhase.Pursuit);
            grid.BuildBookings(this);
            if(Threat(viewer,x,y) || grid.SharedOrigins(this) || ThreatIndex()!=null)
                throw new InvalidOperationException("Threat search replaced live bookings");
            EnterPhase(RidgePhase.Travel);
            grid.Build(this,RidgePhase.Travel);
            if(Threat(viewer,x,y) || !grid.Ready(this,RidgePhase.Travel))
                throw new InvalidOperationException("Threat search replaced the live travel index");
            EnterPhase(RidgePhase.Idle);
        }
    }

    internal static class SpatialRangeChecks
    {
        internal static void Run() => DuelChecks.SpatialRanges();
    }

    public static partial class DuelChecks
    {
        internal static void SpatialRanges()
        {
            const string suite="SPATIAL_RANGES";
            foreach(bool ammunition in new[]{false,true})
            {
                var game=CapacityGame(CapacityRules(("fog",1)),solo:false);
                CapacityStart(game);
                game.CheckSpatialRanges(ammunition);
                Scenario.ObserveDirectOutcome(suite,$"spatial-ranges/{(ammunition?"live-ammunition":"empty-ammunition")}",
                    new { Ammunition=ammunition,game.SeatCount,game.Tick });
            }
            foreach(bool shared in new[]{false,true})
            {
                object? threat=null,engineering=null;
                Scenario.Isolated(()=>
                {
                    var people=MatchFixtures.People(4,teamSize:2,sight:shared);
                    foreach(int i in new[]{0,2})
                    {
                        var p=people[i];
                        people[i]=new RidgeParticipant(i,p.Team,p.Faction,p.Controller,
                            neutral:1<<(2-i),sight:p.Sight);
                    }
                    var game=MatchFixtures.Open(new RidgeRoster(people));
                    CommitRoster(game);
                    game.CheckThreatRanges(shared);
                    threat=new { Shared=shared,game.SeatCount,game.Tick };
                    var passage=MatchFixtures.Create(4,teamSize:2,sight:shared);
                    CommitRoster(passage);
                    passage.CheckEngineeringEyes(shared);
                    engineering=new { Shared=shared,passage.SeatCount,passage.Tick };
                });
                string grant=shared?"shared":"private";
                if(threat!=null && engineering!=null)
                {
                    Scenario.ObserveDirectOutcome(suite,$"threat-authorization/{grant}",threat);
                    Scenario.ObserveDirectOutcome(suite,$"engineering-eyes/{grant}",engineering);
                }
            }
        }
    }
}
