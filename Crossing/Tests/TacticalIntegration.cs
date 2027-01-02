#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal bool EscortStripGround(int x,int y,int front,int inner,int outer)
        {
            var field=CurrentPassages;
            int padding=Scale.Gap(Hull.Patrol,Hull.Sifter);
            if(units.Exists(actor=>Math.Abs(actor.X-x)<=front+padding && Math.Abs(actor.Y-y)<=outer+padding))
                return false;
            return RidgeConvoy.Fits(field,Hull.Sifter,x,y,900) &&
                RidgeConvoy.Clear(field,Hull.Patrol,x-front,y+inner,x-front,y+outer) &&
                RidgeConvoy.Clear(field,Hull.Patrol,x-front,y+outer,x+front,y+outer) &&
                RidgeConvoy.Clear(field,Hull.Patrol,x+front,y+outer,x+front,y+inner) &&
                RidgeConvoy.Clear(field,Hull.Patrol,x-front,y+inner,x+front,y+inner);
        }

        internal bool EscortStripControl(int workerId,int x,int y,int front,int inner,int outer,out string details)
        {
            var worker=Find(workerId)!;
            Unit patrol,sifter;
            using(new Scenario.Edit(this))
            {
                sifter=RidgeAdd(worker.Seat,Hull.Sifter,(x,y),heading:900);
                SetHull(sifter,1,0);
                patrol=RidgeAdd(worker.Seat,Hull.Patrol,(x-front,y+inner));
            }
            bool accepted=Apply(worker.Seat,new Directive(Maneuver.Escort,patrol.Id,workerId));
            var end=(X:x+front,Y:y+inner);
            // Both courses have the same endpoints. One traverses the
            // strip; the other turns outside it before passing alongside.
            var around=new RouteSteps(end,new[]{(x+front,y+outer),(x-front,y+outer)},3);
            var through=new RouteSteps(end,null,1);
            int heading=TravelHeading(sifter),wall=Scale.Wall(Hull.Patrol),gap=Gap(patrol,sifter);
            var strip=RidgeConvoy.SweepBody(sifter.Kind,x,y,x,y,heading,Scale);
            bool broadFlank=RidgeFleet.Obstructs(x,y,x-front,y+outer,x+front,y+outer,gap);
            bool footprintFlank=strip.IntersectsPath(x-front,y+outer,x+front,y+outer,wall,wall,false);
            bool footprintChord=strip.IntersectsPath(patrol.X,patrol.Y,end.X,end.Y,wall,wall,false);
            bool acceptedFlank=ClearsEscortTraffic(patrol,worker,around);
            bool acceptedChord=ClearsEscortTraffic(patrol,worker,through);
            details=$"escort={accepted}, hull heading={heading}, half extents={strip.HalfX}/{strip.HalfY}, " +
                $"circle flank={broadFlank}, body flank/chord={footprintFlank}/{footprintChord}, " +
                $"accepted flank/chord={acceptedFlank}/{acceptedChord}";
            return accepted && heading==900 && broadFlank && !footprintFlank && footprintChord &&
                acceptedFlank && !acceptedChord;
        }

        // A full report exercises sight. Preview uses that report alone.
        // Only an accepted change to scout service can change optics.
        internal void CheckCrewOperations(int seat,Hull kind)
        {
            int depth=ScreenDistance(kind,Config.EdgeDepth);
            var lane=ScreenFace(seat,face=>
            {
                var (x,y)=face.At(depth);
                return RidgeOpen(new Unit(0,seat,kind,x,y,sides[seat]),x,y);
            });
            var u=Find(AtScreen(seat,seat,kind,Config.EdgeDepth,0,lane:lane))!;
            var start=kind==Hull.Scout ? FieldOp.Service : FieldOp.Deploy;
            var end=kind==Hull.Scout ? FieldOp.StandDown : FieldOp.Pack;
            var grid=candidates??=new CandidateGrid();
            void Check(FieldOp op,bool legal,int target=0,OrderFlags flags=OrderFlags.None)
            {
                var order=new Directive(Maneuver.Operate,u.Id,(int)op,target,flags:flags);
                // Finish any visibility work owed by the staged position and
                // state. A read-only preview cannot settle the writer's input.
                PrepareKnowledge();
                grid.Probes=0;
                var view=RidgeView(seat);
                int reportProbes=grid.Probes;
                var actor=view.Units.Single(c=>c.Id==u.Id);
                bool offered=RidgeActions.Need(view,actor,order)=="";
                if(reportProbes==0 || grid.Probes!=reportProbes)
                    throw new InvalidOperationException("Missing report sight or preview repeated its work");
                bool stopping=legal && kind==Hull.Scout && op==FieldOp.StandDown;
                long full=KnowledgeWork.Full, origins=KnowledgeIndexWork.Origins;
                grid.Probes=0;
                bool accepted=Apply(seat,order);
                if(stopping)
                {
                    int sight=Config.Sight(kind), gain=Config.OpticsPercent;
                    int fit=view.Fit==RidgeAdvance.Optics ? gain : 0;
                    int light=RidgeTactics.Light(Config,Tick);
                    int withService=RidgeTactics.Lit((sight*(100+fit+gain)+50)/100,light);
                    int withoutService=RidgeTactics.Lit((sight*(100+fit)+50)/100,light);
                    if(withService<=withoutService || RidgeAdvance.Sight(view,actor)!=withService ||
                        FieldSensor(u).Radius!=withoutService || KnowledgeWork.Full!=full ||
                        KnowledgeIndexWork.Origins!=origins+1)
                        throw new InvalidOperationException("Scout stand-down did not replace only its changed sight origin");
                }
                else if(grid.Probes!=0 && !(legal && op==FieldOp.Service))
                    throw new InvalidOperationException($"{kind} {op} target={target} flags={flags} " +
                        $"state={actor.State} expected={legal} accepted={accepted} surveyed the field in {grid.Probes} probes");
                var expected=legal ? (op==start ? start : FieldOp.None) : actor.Detail.Mode;
                if(offered!=legal || accepted!=legal || u.Detail.Mode!=expected || u.Detail.Deployed!=(expected==start))
                    throw new InvalidOperationException($"{kind} {op} target={target} flags={flags} " +
                        $"state={actor.State} expected={legal} preview={offered} accepted={accepted}");
            }
            try
            {
                using (new Scenario.Edit(this)) u.State=Work.Move;
                Check(start,false);
                using (new Scenario.Edit(this)) u.State=Work.Idle;
                Check(end,false);
                Check(start,false,u.Id);
                Check(start,false,flags:OrderFlags.Exact);
                Check(start,true,flags:OrderFlags.Cautious);
                Check(start,false);
                Check(end,false,flags:OrderFlags.Exact);
                Check(end,true);
            }
            finally { grid.Probes=-1; }
        }

        // A detached actor supplies the production hull and current rule
        // limits while the real match stays intact during fixture selection.
        private Unit TacticalProbeActor(int seat,Hull kind,(int X,int Y) p)
        {
            var actor=new Unit(0,seat,kind,p.X,p.Y,sides[seat]) { FaceX=1000 };
            RidgeApplyStats(actor);
            return actor;
        }

        internal bool TacticalProbeSight(int owner,Hull kind,(int X,int Y) from,
            int opponent,Hull subject,(int X,int Y) to,bool deployed=false)
        {
            var target=TacticalProbeActor(opponent,subject,to);
            var sensor=RidgeAdvance.Observe(Config,Tick,sides[owner],kind,study[owner].Fit,false,deployed);
            return GroundSight(new SensorOrigin(from.X,from.Y,sensor),to.X,to.Y) &&
                CrownAllows(CoverAt(target),target,from.X,from.Y,to.X,to.Y,sensor.Radius,true);
        }

        internal bool TacticalProbeShot(int seat,(int X,int Y) from,Hull target,(int X,int Y) to)
        {
            var map=CurrentPassages;
            var gun=TacticalProbeActor(seat,Hull.Patrol,from);
            var victim=TacticalProbeActor(1-seat,target,to);
            if(!InFireRange(gun,victim) || !map.FireLine(from.X,from.Y,to.X,to.Y) ||
                !RidgeMountGeometry.TryPatrol(Scale,sides[seat],out var mount)) return false;
            var aim=new RidgeFlightSweep.Segment(from.X,from.Y,map.SupportGrade(from.X,from.Y),to.X,to.Y,
                map.SupportGrade(to.X,to.Y)+Scale.For(sides[1-seat],target).Height/2);
            return mount.TryAim(aim,gun.FaceX,gun.FaceY,out var bore) &&
                RidgeFlightSweep.Terrain(bore,map,out _)==RidgeFlightSweep.TerrainResult.Clear;
        }

        // First seat visibility can come from another observer or from a
        // different ray. This query selects a supported Guard firing stand.
        internal bool TacticalCrestCanFire(int seat,(int X,int Y) from,(int X,int Y) to)
        {
            var map=CurrentPassages;
            var gun=TacticalProbeActor(seat,Hull.Patrol,from);
            var target=TacticalProbeActor(1-seat,Hull.Patrol,to);
            var line=FiringLine(gun,target);
            var range=LiveFireRange(gun);
            if(!range.Within(Config,map,from.X,from.Y,line)) return false;
            var aim=new GuardRound
            {
                Seat=seat,StationX=from.X,StationY=from.Y,FaceX=gun.FaceX,FaceY=gun.FaceY,
                Reach=range.Radius(Config,map,from.X,from.Y,line),AimX=line.TX,AimY=line.TY,
                AimZ=map.SupportGrade(to.X,to.Y)+Scale.For(sides[1-seat],Hull.Patrol).Height/2
            };
            return FitGuard(map,aim,out var bore) && bore.AimInTravel(aim.Reach,aim.AimX,aim.AimY,aim.AimZ);
        }

        // An ordinary opening still owns all its crews and structures. Keep
        // their lawful shots and sight outside this two-actor terrain control.
        internal (int X,int Y,int Reach)[] TacticalCrestOpeningRanges()
        {
            var bounds=new System.Collections.Generic.List<(int X,int Y,int Reach)>();
            foreach(var actor in units)
            {
                if(!ObserverEligible(actor) || !InPlay(actor.Seat)) continue;
                int sight=FieldSensor(actor,true).Range.Limit;
                int fire=actor.Damage>0 ? LiveFireRange(actor,FieldSight(actor,true)).Limit : 0;
                int extent=RidgeBody.Bound(actor.Kind,Scale)+Scale.Wall(Hull.Patrol);
                bounds.Add((actor.MapX,actor.MapY,Math.Max(sight,fire)+extent));
            }
            for(int seat=0;seat<SeatCount;seat++)
            {
                if(ServiceSensor(seat,true) is {} relay) bounds.Add(relay);
                if(ShopSensor(seat,true) is {} works) bounds.Add(works);
            }
            return bounds.ToArray();
        }

        // Sample the exact axial retreat before staging. Once the fixed gun
        // loses local sight it must stay lost. Any preceding valid observation
        // must remain in the same gun's firing envelope, so it need not pursue.
        internal bool TacticalCrestStationary(int seat,(int X,int Y) from,
            (int X,int Y) visible,(int X,int Y) hidden)
        {
            var map=CurrentPassages;
            var gun=TacticalProbeActor(seat,Hull.Patrol,from);
            var range=LiveFireRange(gun);
            int dx=Math.Sign(hidden.X-visible.X),dy=Math.Sign(hidden.Y-visible.Y);
            int length=Math.Abs(hidden.X-visible.X)+Math.Abs(hidden.Y-visible.Y);
            int stride=Math.Max(1,Config.Speed(Hull.Patrol,sides[1-seat])/(2*Rate));
            bool lost=false;
            for(int offset=0;;offset=Math.Min(length,offset+stride))
            {
                int x=visible.X+dx*offset,y=visible.Y+dy*offset;
                if(map.Overhead(x,y)!=RidgeMap.Canopy.Open) return false;
                if(!GroundSight(gun,x,y)) lost=true;
                else if(lost || !range.Contains(Config,map,from.X,from.Y,new RidgeShotLine(from.X,from.Y,x,y)))
                    return false;
                if(offset==length) return lost;
            }
        }

        // Probe a detached cast against the occupied survey before assigning
        // actors. The actual commands, reports and impacts are checked below.
        internal bool TacticalProbeUnseen(int observer,int owner,Hull kind,(int X,int Y) point) =>
            !RidgeVisible(observer,TacticalProbeActor(owner,kind,point));

        // A direct ray witness for the worker's pending travel step. It uses
        // the actual path and seat geometry without asking the escort policy
        // whether movement should proceed.
        internal bool VeteranScreenedStride(int workerId,int guardId)
        {
            var worker=Find(workerId)!;
            var guard=Find(guardId)!;
            if(worker.Path is not { Count:>0 }) return true;
            var stride=new Stride(worker.X,worker.Y,worker.Path.Peek(),worker.Speed);
            return TravelFor(guard.Seat).FireLine(guard.MapX,guard.MapY,Round(stride.X),Round(stride.Y));
        }

        internal bool EscortCandidate(int workerId,int x,int y) =>
            EscortAllowsDisplacement(Find(workerId)!,x,y,alternate:true);

        internal bool BlockedTreadExit(int workerId)
        {
            var worker=Find(workerId)!;
            var stride=new Stride(worker.X,worker.Y,worker.Path!.Peek(),worker.Speed);
            int x=worker.MapX,y=worker.MapY,tx=Round(stride.X),ty=Round(stride.Y);
            bool Drops(RidgeMap ground) =>
                ground.TidalSupport(x,y,out int tread) && !ground.TidalSupport(tx,ty,out _) &&
                tread-ground.Grade(tx,ty)>RidgeMap.CliffRise &&
                !RidgeConvoy.Clear(ground,worker.Kind,worker.X,worker.Y,stride.X,stride.Y);
            return Drops(TravelFor(worker.Seat)) && Drops(CurrentPassages);
        }

        internal void CheckEscortRangeBoundary(int workerId,int guardId)
        {
            var fork=CaptureCheckpoint().Restore();
            fork.RestoreKnowledge(CaptureKnowledge());
            var worker=fork.Find(workerId)!;
            var guard=fork.Find(guardId)!;
            var known=fork.PassagePlan(guard,guard.X,guard.Y);
            var next=EscortStride(worker);
            int wx=worker.MapX,wy=worker.MapY;
            long reach=Math.Min(fork.FieldSight(guard),fork.Config.EscortGap+(worker.Speed+guard.Speed)*Math.Max(1,Rate/5)/Rate);
            long reach2=reach*reach;
            double stride=(double)guard.Speed/Rate;
            double bearing=Math.Atan2(guard.Y-wy,guard.X-wx);
            if(Distance2(guard,wx,wy)>reach2 || !known.FireLine(guard.MapX,guard.MapY,wx,wy) || guard.CheckAt<=fork.Tick)
                throw Scenario.Assertion("Expected a currently screened pair before the guard's next scheduled route choice",null);

            foreach(bool outward in new[]{false,true})
            {
                var point=ClearStride(outward);
                using (var edit=new Scenario.Edit(fork)) EscortStepTo(guard,point);
                var position=(guard.X,guard.Y);
                fork.FollowEscort(guard,worker);
                bool correctRoute=outward ? !(guard.Path?.Count>0) : guard.Path is { Count:1 } path && path.Peek()==point;
                if((guard.X,guard.Y)!=position || guard.Standby!=Standby.Ready || !correctRoute)
                    throw Scenario.Assertion(outward ? "The guard retained a clear-ray step outside the authorized escort range" :
                        "The guard dropped a clear step that still screens the carrier inside range",null);
            }

            (int X,int Y) ClearStride(bool outward)
            {
                const int directions=32;
                for(double distance=stride;distance>=1;distance/=2)
                for(int i=0;i<directions;i++)
                {
                    double angle=bearing+(outward ? 0 : Math.PI)+i*(2*Math.PI/directions);
                    int x=Round(guard.X+distance*Math.Cos(angle)),y=Round(guard.Y+distance*Math.Sin(angle));
                    var step=new Stride(guard.X,guard.Y,(x,y),guard.Speed);
                    if(step.Distance<.001 || !fork.Walkable(guard,step.X,step.Y) || fork.Conflict(guard,step.X,step.Y)!=null)
                        continue;
                    double dx=step.X-wx,dy=step.Y-wy;
                    if((dx*dx+dy*dy>reach2)!=outward) continue;
                    int sx=Round(step.X),sy=Round(step.Y);
                    if(!known.FireLine(sx,sy,wx,wy) || !fork.CurrentPassages.FireLine(sx,sy,wx,wy)) continue;
                    // The old decision must approve this direction by ray
                    // alone, so the negative control isolates range.
                    if(known.FireLine(guard.MapX,guard.MapY,next.X,next.Y) && !known.FireLine(sx,sy,next.X,next.Y)) continue;
                    return (x,y);
                }
                throw new InvalidOperationException($"The recorded cut has no physically clear {(outward ? "outward" : "inward")} guard stride with an open ray.");
            }
        }

        private sealed record EscortTrace(int Worker,int Guard,SortedDictionary<string,int> Counts,List<string>? Decisions);
        private static readonly ConditionalWeakTable<Duel,EscortTrace> escortTraces=new();

        partial void TraceEscort(Unit guard,Unit worker,string reason)
        {
            if (!escortTraces.TryGetValue(this,out var trace) || trace.Guard!=guard.Id || trace.Worker!=worker.Id) return;
            trace.Counts.TryGetValue(reason,out int count);
            trace.Counts[reason]=count+1;
            if(reason is "screened bypass approaches the carrier turn" or "screened regroup closes the pair's gap" or
                "near escort opens the carrier's approach" or "escort reaches toward the blind turn's shoulder")
                trace.Decisions?.Add(reason);
        }

        internal string VeteranEscortTrace(int workerId,int guardId,int beforeStall,bool followPrefix=false)
        {
            // Seek the existing journal to the last live approach step.
            // Retain just that cut and its bounded continuation as related
            // failure evidence; the main match stays on its original cursor.
            var history=Recording!.Freeze();
            var fork=history.Open(history.At(beforeStall),CheckpointTerrain).VerifiedGame;
            using var evidence=Scenario.Record(fork,origin:"escort pre-stall");
            var counts=new SortedDictionary<string,int>(StringComparer.Ordinal);
            var decisions=followPrefix ? new List<string>() : null;
            string Describe(Duel game)
            {
                var worker=game.Find(workerId)!;
                var guard=game.Find(guardId)!;
                var next=worker.Path is { Count:>0 } ? EscortStride(worker) : (worker.MapX,worker.MapY);
                var plan=game.PassagePlan(guard,guard.X,guard.Y);
                bool known=game.TravelFor(guard.Seat).FireLine(guard.MapX,guard.MapY,next.Item1,next.Item2);
                bool safe=plan.FireLine(guard.MapX,guard.MapY,next.Item1,next.Item2);
                string approach="no guard step";
                if(guard.Path is { Count:>0 } guardRoute)
                {
                    var turn=guardRoute.Peek();
                    var step=new Stride(guard.X,guard.Y,turn,guard.Speed);
                    var blocker=game.Conflict(guard,step.X,step.Y);
                    approach=$"guard turn {turn}, body {game.Walkable(guard,step.X,step.Y)}, " +
                        $"blocker {blocker?.Id}, stationary carrier sweep {game.ClearsWaitingCarrier(guard,worker,guardRoute.GetEnumerator())}";
                }
                return $"tick {game.Tick}, retry {guard.CheckAt}, worker {worker.Id} {worker.State}/{worker.Flags} " +
                    $"speed {worker.Speed} path {worker.Path?.Count} held {worker.RouteHeld}, " +
                    $"guard {guard.Id} {guard.Standby}/{guard.Flags} path {guard.Path?.Count} " +
                    $"target ({guard.TargetX},{guard.TargetY}), " +
                    $"speed {guard.Speed} stalled {guard.Stalled}, distance {Math.Sqrt(Distance2(guard,worker.MapX,worker.MapY)):F2} " +
                    $"gap {game.Config.EscortGap}, next {next} known {known} plan {safe}, {approach}: {game.CrewStepSample(workerId,guardId)}";
            }
            string before=Describe(fork),probe="";
            var prefix=new List<string>();
            var actor=fork.Find(workerId)!;
            var patrol=fork.Find(guardId)!;
            string Turns() => actor.Path is {} route ? $"{route.Count} [{string.Join(", ",route.Take(3))}]" : "no route";
            string afterTravel="";
            (int X,int Y) committed=default;
            void CaptureTravel(RidgePhase phase)
            {
                if(phase!=RidgePhase.Escort) return;
                afterTravel=Turns();
                committed=(actor.MapX,actor.MapY);
            }
            int steps=followPrefix ? Math.Min(2*Rate,Tick-beforeStall) : 2*EscortInterval+1;
            bool wasMoving=false;
            escortTraces.Add(fork,new EscortTrace(workerId,guardId,counts,decisions));
            if(followPrefix) fork.PhaseChanged+=CaptureTravel;
            try
            {
                for(int tick=0;tick<steps && fork.Winner<0;tick++)
                {
                    if(probe.Length==0 && patrol.CheckAt<=fork.Tick+1)
                        probe=fork.VeteranEscortGates(workerId,guardId);
                    if(!followPrefix) { fork.Step(); continue; }
                    string prior=Turns();
                    var from=(X:actor.MapX,Y:actor.MapY);
                    var guardTarget=(patrol.TargetX,patrol.TargetY);
                    afterTravel=prior;
                    committed=from;
                    decisions!.Clear();
                    fork.Step();
                    string after=Turns();
                    bool moving=from!=committed;
                    var target=(patrol.TargetX,patrol.TargetY);
                    if(prior!=afterTravel || afterTravel!=after || guardTarget!=target || moving!=wasMoving || decisions.Count>0)
                        prefix.Add($"Escort route tick {fork.Tick} {prior} → travel {afterTravel} → escort {after}, " +
                            $"carrier delta ({committed.X-from.X},{committed.Y-from.Y}), guard target {guardTarget} → {target}, " +
                            string.Join(", ",decisions));
                    wasMoving=moving;
                }
            }
            finally
            {
                if(followPrefix) fork.PhaseChanged-=CaptureTravel;
                escortTraces.Remove(fork);
            }
            return $"live {Describe(this)}; before {before}; {probe}; after {Describe(fork)}; " +
                string.Join(", ",counts.Select(row=>$"{row.Key}={row.Value}")) +
                (prefix.Count==0 ? "" : Environment.NewLine+string.Join(Environment.NewLine,prefix));
        }

        // Independently sample ordinary one-tick sweeps on the exact map.
        // Each gate is counted separately to keep a physical dead end, a
        // blocked ray, and lack of a screened rejoin distinguishable.
        private string VeteranEscortGates(int workerId,int guardId)
        {
            var worker=Find(workerId)!;
            var guard=Find(guardId)!;
            if(worker.Path is not { Count:>0 } route) return $"retry {Tick}: carrier has no path";
            var map=PassagePlan(guard,guard.X,guard.Y);
            var carrierMap=PassagePlan(worker,worker.X,worker.Y);
            var corner=route.Peek();
            var next=new Stride(worker.X,worker.Y,corner,worker.Speed);
            int nx=Round(next.X),ny=Round(next.Y);
            long reach=Math.Min(EscortReach(guard,worker),FieldSight(guard));
            int gap=Gap(guard,worker)+2;
            int carrierMoves=0,guardMoves=0,guardOnly=0,carrierOnly=0,pairs=0,advances=0,rejoins=0;
            var guards=Points(guard,map).ToArray();
            foreach(var s in guards)
            {
                if(ClearPair(s.X,s.Y,worker.X,worker.Y) && ClearPair(s.X,s.Y,next.X,next.Y) &&
                    Sweep(worker.X,worker.Y,guard.X,guard.Y,s.X,s.Y) && Sweep(s.X,s.Y,worker.X,worker.Y,next.X,next.Y)) guardOnly++;
                guardMoves++;
            }
            foreach(var c in Points(worker,carrierMap))
            {
                carrierMoves++;
                bool carrierFirst=ClearPair(guard.X,guard.Y,c.X,c.Y);
                if(carrierFirst && Sweep(guard.X,guard.Y,worker.X,worker.Y,c.X,c.Y)) carrierOnly++;
                foreach(var s in guards)
                {
                    if(!ClearPair(s.X,s.Y,worker.X,worker.Y) || !ClearPair(s.X,s.Y,c.X,c.Y)) continue;
                    if(carrierFirst && (!Sweep(guard.X,guard.Y,worker.X,worker.Y,c.X,c.Y) ||
                        !Sweep(c.X,c.Y,guard.X,guard.Y,s.X,s.Y))) continue;
                    if(!Sweep(worker.X,worker.Y,guard.X,guard.Y,s.X,s.Y) ||
                        !Sweep(s.X,s.Y,worker.X,worker.Y,c.X,c.Y)) continue;
                    pairs++;
                    if(RidgeSpan(c.X,c.Y,corner.X,corner.Y)>=RidgeSpan(worker.MapX,worker.MapY,corner.X,corner.Y)) continue;
                    advances++;
                    var following=new Stride(c.X,c.Y,corner,worker.Speed);
                    if(ClearPair(s.X,s.Y,following.X,following.Y) &&
                        RidgeConvoy.Clear(carrierMap,worker.Kind,c.X,c.Y,corner.X,corner.Y)) rejoins++;
                }
            }
            bool visible=map.Visible(guard.MapX,guard.MapY,nx,ny),woods=map.WoodlandSight(guard.MapX,guard.MapY,nx,ny);
            return $"retry {Tick}, corner {corner}, stride body known/actual " +
                $"{RidgeConvoy.Clear(carrierMap,worker.Kind,worker.X,worker.Y,next.X,next.Y)}/{Walkable(worker,next.X,next.Y)}, " +
                $"ray visible/wood/fire {visible}/{woods}/{map.FireLine(guard.MapX,guard.MapY,nx,ny)}, " +
                $"within reach {RidgeSpan(guard.MapX,guard.MapY,nx,ny)<=reach*reach}, " +
                $"assigned targets {Assigned(worker,nx,ny,guard)}, threat guard/carrier " +
                $"{Threat(guard.Seat,guard.MapX,guard.MapY)}/{Threat(worker.Seat,worker.MapX,worker.MapY)}, " +
                $"legal strides guard/carrier {guardMoves}/{carrierMoves}, screen fixed carrier/guard {guardOnly}/{carrierOnly}, " +
                $"paired strides {pairs}, forward {advances}, screened rejoin {rejoins}";

            bool ClearPair(double sx,double sy,double cx,double cy) =>
                RidgeSpan(Round(sx),Round(sy),Round(cx),Round(cy))<=reach*reach &&
                    map.FireLine(Round(sx),Round(sy),Round(cx),Round(cy));

            bool Sweep(double sx,double sy,double x,double y,double tx,double ty) =>
                !RidgeFleet.Obstructs(sx,sy,x,y,tx,ty,gap);

            IEnumerable<(int X,int Y)> Points(Unit mover,RidgeMap known)
            {
                const int slots=32;
                for(int slot=0;slot<slots;slot++)
                {
                    double angle=slot*(2*Math.PI/slots);
                    double length=(double)mover.Speed/Rate;
                    int x=Round(mover.X+length*Math.Cos(angle)),y=Round(mover.Y+length*Math.Sin(angle));
                    if(RidgeConvoy.Clear(known,mover.Kind,mover.X,mover.Y,x,y) && Walkable(mover,x,y)) yield return (x,y);
                }
            }
        }

        // Only the starting tick, health and cooldown are staged. Damage,
        // repair and withdrawal still go through normal simulation turns.
        internal void StageRain(int gun,int health)
        {
            using var edit = new Scenario.Edit(this);
            Tick=Config.WeatherTicks-Config.RepairTicks;
            var u=Find(gun)!;
            u.Cooldown=Config.RepairTicks;
            u.Health=health;
            CrewDamage(u);
        }
    }

    public static partial class DuelChecks
    {
        // This is one staged field. Each successive order observes the
        // previous one, including both sides of the operation.
        internal static void TacticalCrew()
        {
            var field=CapacityGame(CapacityRules(("fog",1)),false);
            using var recording=Scenario.Record(field);
            CapacityStart(field);
            field.StageScaleDuel();
            for(int seat=0;seat<2;seat++)
                foreach(var kind in new[]{Hull.Patrol,Hull.Heavy,Hull.Scout})
                    field.CheckCrewOperations(seat,kind);
            Console.WriteLine("PASS crew actions and command sight cost for both seats and three hulls.");
        }

        private static void ObserveTactical(string family,string predicate,object facts) =>
            Scenario.ObserveOutcome(predicate,facts,$"RIDGE_ROLES.DuelChecks.{family}");

        internal static void TacticalSignals()
        {
            for(int seat=0;seat<2;seat++) TacticalSignal(seat);
        }

        internal static void TacticalScoutReports()
        {
            RidgeMap? priorSurvey=null;
            for(int seat=0;seat<2;seat++) ScoutReport(seat,ref priorSurvey);
        }

        internal static void TacticalFiringAngles()
        {
            for(int seat=0;seat<2;seat++) TacticalAngles(seat);
        }

        internal static void TacticalBearings()
        {
            RidgeMap? priorSurvey=null;
            for(int seat=0;seat<2;seat++) HiddenBearing(seat,ref priorSurvey);
        }

        internal static void TacticalCrests()
        {
            RidgeMap? priorSurvey=null;
            for(int seat=0;seat<2;seat++) WalkingCrest(seat,ref priorSurvey);
        }

        internal static void TacticalBlockedSecondFog() => VeteranDetour(1,true,blocked:true);
        internal static void TacticalBlockedSecondOpen() => VeteranDetour(1,false,blocked:true);
        internal static void TacticalDetourFirstFog() => VeteranDetour(0,true);
        internal static void TacticalDetourFirstOpen() => VeteranDetour(0,false);
        internal static void TacticalDetourSecondFog() => VeteranDetour(1,true);
        internal static void TacticalDetourSecondOpen() => VeteranDetour(1,false);

        private sealed record EscortBoundary(string Profile,int Seed,int Draw,ulong Survey,bool Fog,int Tick,
            int Worker,int Guard,int Entry,int Remote,int Stock,Work CarrierWork,
            (int X,int Y) Carrier,(int X,int Y) Screen,(int X,int Y) Turn,(int X,int Y) Goal);

        internal static void EscortBoundaryConvoy() => CheckEscortBoundary(new("convoy",615,7,0xC98D6399857A3B06UL,
            true,3975,27,25,7,-1,740,Work.Move,(-30802,-703719),(-28656,-707210),(-30980,-703568),(66819,-605180)));

        internal static void EscortBoundaryFirstFog() => CheckEscortBoundary(new("first-fog",68231,165,0xC707320596B5D5A0UL,
            true,19608,25,15,2,1,1000,Work.Return,(-382997,-440406),(-380601,-441557),(-383000,-439000),(-1285000,-658300)));

        internal static void EscortBoundaryFirstOpen() => CheckEscortBoundary(new("first-open",68231,165,0xC707320596B5D5A0UL,
            false,3192,25,15,2,1,1000,Work.Return,(-281494,-376985),(-282844,-380845),(-231000,-371000),(-1280800,-658300)));

        internal static void EscortBoundaryUnsafe() => CheckEscortBoundary(new("unsafe",68231,165,0xC707320596B5D5A0UL,
            true,694,25,15,2,1,1000,Work.Return,(-381992,-440420),(-379721,-441601),(-380250,-437169),(-1285000,-658300)));

        internal const string EscortRejoinRecipe="escort-screened-rejoin";
        internal sealed record EscortRejoinInputs(int Seed,int Draw,int Tick,int Worker,int Guard);
        private static readonly EscortBoundary escortRejoin=new("rejoin",68231,165,0xC707320596B5D5A0UL,
            false,19608,25,15,2,1,1000,Work.Return,(-277513,-377375),(-279053,-380719),(-277441,-376992),(-1280800,-658300));
        private static readonly EscortRejoinInputs escortRejoinInputs=new(escortRejoin.Seed,escortRejoin.Draw,escortRejoin.Tick,
            escortRejoin.Worker,escortRejoin.Guard);

        internal const string EscortEntranceRecipe="escort-deck-entrance";
        private static readonly EscortBoundary escortEntrance=new("turn",68231,165,0xC707320596B5D5A0UL,
            false,8100,25,15,2,1,1000,Work.Return,(-109183,-215524),(-111397,-218083),(-107000,-213000),(-1285000,-658300));

        internal static (Duel Game,EscortRejoinInputs Inputs) AuthorEscortRejoin() =>
            AuthorEscortCut("tactical-escort-boundary-rejoin",escortRejoin);
        internal static (Duel Game,EscortRejoinInputs Inputs) AuthorEscortEntrance() =>
            AuthorEscortCut("tactical-escort-turn",escortEntrance);

        private static (Duel Game,EscortRejoinInputs Inputs) AuthorEscortCut(string source,EscortBoundary e)
        {
            // The retained simulator cut owns the starting facts. The original
            // match prefix is neither rerun nor reconstructed from the seed.
            var original=ScenarioCase.OpenOccupied(source,e.Seed,e.Tick,true,draw:e.Draw);
            var cursor=original.Open(e.Tick,0);
            Require(cursor.RestoredTick==e.Tick && cursor.Applied==0,$"Wrong retained {source} cursor");
            var game=cursor.VerifiedGame;
            var inputs=new EscortRejoinInputs(e.Seed,e.Draw,e.Tick,e.Worker,e.Guard);
            Require(AtEscortCut(game,inputs,e),$"Wrong retained {source} authority");
            return (game,inputs);
        }

        internal static bool AtEscortRejoinCut(Duel game,EscortRejoinInputs inputs) =>
            AtEscortCut(game,inputs,escortRejoin) && game.VeteranScreenedStride(escortRejoin.Worker,escortRejoin.Guard);
        internal static bool AtEscortEntranceCut(Duel game,EscortRejoinInputs inputs) =>
            AtEscortCut(game,inputs,escortEntrance);
        private static bool AtEscortCut(Duel game,EscortRejoinInputs inputs,EscortBoundary e)
        {
            if(inputs!=new EscortRejoinInputs(e.Seed,e.Draw,e.Tick,e.Worker,e.Guard) ||
                !game.StagedSource || !AtEscortAuthority(game,e)) return false;
            var before=game.CrewStepSample(e.Worker,e.Guard);
            var first=game.OrderedNorth(e.Worker);
            return (before.X,before.Y)==e.Carrier && (before.GX,before.GY)==e.Screen &&
                first.Length>0 && first[0]==e.Turn;
        }

        internal static void EscortBoundaryEntrance()
        {
            var (d,inputs)=Scenario.Situation.Load<EscortRejoinInputs>(EscortEntranceRecipe,startGameplay:false);
            var e=escortEntrance;
            Require(AtEscortEntranceCut(d,inputs),"Changed paired entrance cut");
            var map=d.OccupiedFixtureGround;
            var traffic=d.CaptureCheckpoint().Restore();
            var size=map.Scale.Site(Hull.Sifter);
            int wall=map.Scale.Wall(Hull.Patrol),margin=wall/4;
            int front=(size.Depth+1)/2+wall+margin;
            int inner=(size.Width+1)/2+wall-margin,outer=inner+2*margin;
            Require(outer<map.Scale.Gap(Hull.Patrol,Hull.Sifter),
                "The Sifter flank did not distinguish its occupied strip from the broad-phase circle");
            var strip=OpenStrip(map,front,outer,across:true,
                accept:(x,y)=>traffic.EscortStripGround(x,y,front,inner,outer));
            Require(traffic.EscortStripControl(e.Worker,strip.X,strip.Y,front,inner,outer,out string stripDetails),
                "An escort must take the routed flank and reject the chord through the same parked Sifter. "+stripDetails);
            var bridge=map.Deck(7);
            var first=d.CrewStepSample(e.Worker,e.Guard);
            var crew=Actor(d,0,e.Guard).Crew;
            var carrierBefore=Actor(d,0,e.Worker);
            Require((carrierBefore.TargetX,carrierBefore.TargetY)==e.Goal,"The retained receiving face changed");
            Require(crew.Rank>0 && map.Open(7) && !map.Open(e.Entry) &&
                !bridge.Contains(first.X,first.Y) && !bridge.Contains(first.GX,first.GY),
                "Wrong entrance, denied span or veteran");
            bool passed=false,carrierExit=false,guardExit=false;
            bool FarExit(int x,int y,int tx,int ty) => bridge.Contains(x,y) &&
                bridge.Along(tx,ty)>bridge.Length && Math.Abs(bridge.Across(tx,ty))<=bridge.HalfWidth;
            using var time=Scenario.TimedGameplay(d,"screened-deck-entrance");
            for(int i=0;i<Duel.Rate*90;i++)
            {
                if(d.Tick==8296)
                {
                    // A through-corner or sidestep cannot preempt the
                    // screened turn. Checking a displacement is read-only.
                    var prior=d.OrderedNorth(e.Worker);
                    Require(!bridge.Contains(first.X,first.Y) && bridge.Contains(-107352,-207704) &&
                        d.VeteranScreenedStride(e.Worker,e.Guard) &&
                        d.EscortCandidate(e.Worker,first.X,first.Y) &&
                        !d.EscortCandidate(e.Worker,-107352,-207704) &&
                        d.OrderedNorth(e.Worker).SequenceEqual(prior),
                        "Alternate stride skipped the paired entrance or changed the assigned path");
                }
                d.Step();
                var now=d.CrewStepSample(e.Worker,e.Guard);
                bool Clear(RidgeMap field) => field.Open(7) && field.FireLine(now.GX,now.GY,now.X,now.Y) &&
                    RidgeConvoy.Clear(field,Hull.Worker,first.X,first.Y,now.X,now.Y) &&
                    RidgeConvoy.Clear(field,Hull.Patrol,first.GX,first.GY,now.GX,now.GY);
                Require(now.Escort==e.Worker && now.Free && now.InSight && now.Cargo==7 && now.Stock==e.Stock &&
                    now.Status!=Standby.Stalled && Clear(d.OccupiedFixtureGround) && Clear(d.View(0).Layout),
                    $"Lost the screen, supported sweep or load at {d.Tick}: {now}");
                if(bridge.Contains(now.X,now.Y) && bridge.Contains(now.GX,now.GY))
                {
                    if(bridge.Along(now.X,now.Y)>bridge.Length/2 && bridge.Along(now.GX,now.GY)>bridge.Length/2)
                        passed=true;
                }
                if(passed)
                {
                    carrierExit|=FarExit(first.X,first.Y,now.X,now.Y);
                    guardExit|=FarExit(first.GX,first.GY,now.GX,now.GY);
                    if(carrierExit && guardExit) break;
                }
                first=now;
            }
            var last=d.CrewStepSample(e.Worker,e.Guard);
            var carrier=Actor(d,0,e.Worker);
            Require(carrierExit && guardExit && bridge.Along(last.X,last.Y)>bridge.Length &&
                bridge.Along(last.GX,last.GY)>bridge.Length,
                $"Pair did not clear the same supported span before delivery at {d.Tick}: {last}");
            Require(Actor(d,0,e.Guard).Crew.Equals(crew) && carrier.State==e.CarrierWork &&
                (carrier.TargetX,carrier.TargetY)==e.Goal && !carrier.RouteHeld && d.View(0).Delivered==0,
                $"Assignment changed at {d.Tick}: {carrier.State}/{carrier.RouteHeld} ({carrier.TargetX},{carrier.TargetY}) " +
                $"delivered={d.View(0).Delivered}, retained crew={Actor(d,0,e.Guard).Crew.Equals(crew)}");
            Console.WriteLine($"PASS screened deck entrance, cargo {last.Cargo}, same escort through {d.Tick}.");
        }

        internal static void EscortBoundaryRejoin()
        {
            var (game,_)=Scenario.Situation.Load<EscortRejoinInputs>(EscortRejoinRecipe,startGameplay:false);
            var e=escortRejoin;
            Require(AtEscortRejoinCut(game,escortRejoinInputs),"Changed escort cut");
            var initial=game.OrderedNorth(e.Worker);
            var crew=Actor(game,0,e.Guard).Crew;
            Require(crew.Rank>0 && initial.Length>1 && initial[1]==(-276792,-376291),
                "Veteran or forward landmark changed");
            int worker=e.Worker,guard=e.Guard;
            var first=game.CrewStepSample(worker,guard);
            bool Split(RidgeMap field) =>
                field.TidalSupport(first.X,first.Y,out int tread) &&
                !field.TidalSupport(first.GX,first.GY,out _) &&
                tread-field.Grade(first.GX,first.GY)>RidgeMap.CliffRise &&
                !RidgeConvoy.Clear(field,Hull.Patrol,first.GX,first.GY,first.X,first.Y);
            Require(Split(game.OccupiedFixtureGround) && Split(game.View(0).Layout),
                "The screen and carrier no longer straddle an unsupported deck edge");

            var previous=first;
            void Step(Duel d,bool escort)
            {
                d.Step();
                var now=d.CrewStepSample(worker,guard);
                var view=d.View(0);
                var carrier=Actor(d,0,worker);
                var screen=Actor(d,0,guard);
                bool Supported(RidgeMap field) =>
                    RidgeConvoy.Clear(field,Hull.Worker,previous.X,previous.Y,now.X,now.Y) &&
                    RidgeConvoy.Clear(field,Hull.Patrol,previous.GX,previous.GY,now.GX,now.GY) &&
                    (!escort || field.FireLine(now.GX,now.GY,now.X,now.Y));
                Require(carrier.HasOwnerFacts && screen.HasOwnerFacts && now.Free && now.Cargo==7 && now.Stock==e.Stock && view.Delivered==0 &&
                    carrier.Kind==Hull.Worker && carrier.State==e.CarrierWork && !carrier.RouteHeld &&
                    (carrier.TargetX,carrier.TargetY)==e.Goal && screen.Kind==Hull.Patrol && screen.Crew.Equals(crew) &&
                    now.Escort==(escort?worker:0) && (!escort || now.InSight) &&
                    Supported(view.Layout) && Supported(d.OccupiedFixtureGround),
                    $"Escort owner, supported sweep, screen or cargo changed at {d.Tick}: {now}");
                previous=now;
            }

            // A local reroute may settle. It must not repeatedly shorten
            // the stack by retreating under a guard on the wrong level.
            using(Scenario.TimedGameplay(game,"settle-screen"))
                for(int i=0;i<Duel.Rate;i++) Step(game,true);
            var held=previous;
            var course=game.OrderedNorth(worker);
            var station=Actor(game,0,guard);
            Require(held.Status==Standby.NoLane && !game.VeteranScreenedStride(worker,guard) &&
                course.Length>0 && game.OrderedNorth(guard).Length==0,
                $"Expected a hold without a screened next stride: {held}");
            void CheckReports(Duel d)
            {
                var enemy=ShelterPacket(d,1);
                var own=ShelterPacket(d,0);
                foreach(int id in new[]{worker,guard})
                {
                    var seen=enemy.Units.Single(c=>c.Id==id);
                    var local=own.Units.Single(c=>c.Id==id);
                    var sight=d.View(1).ReportedContact(id);
                    // The wire reader materializes a neutral destination
                    // at the sighting. The live projection shares no order.
                    bool Public(Contact row) => !row.HasOwnerFacts && row.EscortId==0 &&
                        row.Cargo==0 && row.Orders.Length==0 && row.Standby==default &&
                        (row.TargetX,row.TargetY)==(row.X,row.Y) && row.Kind==local.Kind &&
                        (row.X,row.Y)==(local.X,local.Y);
                    Require(local.HasOwnerFacts && sight!=null && !sight.HasAssignment &&
                        Public(sight) && Public(seen) &&
                        (id==worker ? local.Cargo==7 && (local.TargetX,local.TargetY)==e.Goal :
                            local.EscortId==d.CrewStepSample(worker,guard).Escort),
                        $"Private screen or load changed across the wire, seat 1 contact {id} at {d.Tick}: "+
                        $"owner {local.HasOwnerFacts}, view {sight?.HasOwnerFacts}/{sight?.HasAssignment}, "+
                        $"wire {seen.HasOwnerFacts} {seen.Standby} at {seen.X},{seen.Y} toward {seen.TargetX},{seen.TargetY}");
                }
            }
            CheckReports(game);
            var fork=game.CaptureCheckpoint().Restore();
            using var mirror=Scenario.Record(fork,origin:"escort release");
            using(Scenario.TimedGameplay(game,"held-screen"))
            for(int i=0;i<Duel.Rate;i++)
            {
                if(i==Duel.Rate/2)
                    Require(!game.Apply(1,new Directive(Maneuver.Stop,guard)),
                        "Opponent could release a veteran escort");
                Step(game,true);
                var current=Actor(game,0,guard);
                Require(previous==held && (current.TargetX,current.TargetY)==(station.TargetX,station.TargetY) &&
                    game.OrderedNorth(guard).Length==0 && game.OrderedNorth(worker).SequenceEqual(course),
                    $"Repeated detour under an unchanged screen at {game.Tick}: {previous}");
            }
            // Only a deliberate owner release may leave the screen. Judge
            // the carrier against the recorded landmark, not a shorter stack.
            previous=held;
            Require(fork.CrewStepSample(worker,guard)==held,"Release fork changed the hold");
            using(Scenario.TimedGameplay(fork,"owner-release"))
            {
                Order(fork,0,Maneuver.Stop,guard);
                for(int i=0;i<Duel.Rate;i++) Step(fork,false);
            }
            CheckReports(game);
            CheckReports(fork);
            long dx=previous.X-held.X,dy=previous.Y-held.Y;
            Require(dx*dx+dy*dy>=600L*600 && previous.X>=initial[1].X && previous.Y>=initial[1].Y &&
                (previous.GX,previous.GY)==(held.GX,held.GY),
                $"Explicit release did not free the same load past its next turn: {previous}");
            Console.WriteLine($"PASS escort hold {game.Tick}, rejected foreign release and deliberate owner release {fork.Tick}, cargo {previous.Cargo}.");
        }

        private static bool AtEscortAuthority(Duel game,EscortBoundary expected) =>
            game.Tick==expected.Tick && game.Config.Fog==expected.Fog && game.StartDraw==expected.Draw &&
            game.CheckpointTerrain.SurveyStamp==expected.Survey && game.AllActiveSeatsReady;

        private static void CheckEscortBoundary(EscortBoundary expected)
        {
            string id=$"tactical-escort-boundary-{expected.Profile}";
            var recorded=ScenarioCase.OpenOccupied(id,expected.Seed,expected.Tick,true,draw:expected.Draw);
            var cursor=recorded.Open(expected.Tick,0);
            var game=cursor.VerifiedGame;
            Require(cursor.RestoredTick==expected.Tick && cursor.Applied==0 && game.Config.Fog==expected.Fog &&
                game.StartDraw==expected.Draw && game.CheckpointTerrain.SurveyStamp==expected.Survey &&
                game.AllActiveSeatsReady,"Wrong escort boundary authority");

            const int seat=0, cargo=7;
            var before=game.CrewStepSample(expected.Worker,expected.Guard);
            string FailureTrace()
            {
                bool prefix=expected.Profile=="convoy";
                int from=prefix ? expected.Tick : Math.Max(expected.Tick,game.Tick-1);
                return game.VeteranEscortTrace(expected.Worker,expected.Guard,from,followPrefix:prefix);
            }
            var first=game.OrderedNorth(expected.Worker);
            Require((before.X,before.Y)==expected.Carrier && (before.GX,before.GY)==expected.Screen &&
                first.Length>0 && first[0]==expected.Turn && !game.VeteranScreenedStride(expected.Worker,expected.Guard) &&
                (expected.Profile!="unsafe" || before.Status==Standby.Unsafe),
                $"The recorded {expected.Profile} route or blind next stride changed: {before}, " +
                $"first turn {(first.Length>0 ? first[0] : default)}");
            var crew=Actor(game,seat,expected.Guard).Crew;
            Require(expected.Remote<0 || crew.Rank>0,"The earned veteran is missing from its detour cut");
            if(expected.Profile=="convoy") game.CheckEscortRangeBoundary(expected.Worker,expected.Guard);
            // Two saved routes leave the side of an elevated deck. Distance
            // along that shortcut cannot measure progress on a fitted ramp.
            bool obstructed=expected.Profile is "first-fog" or "unsafe";
            Require(!obstructed || game.BlockedTreadExit(expected.Worker),
                "Expected a known, physically unsupported stride before escort recovery");
            double remaining=Length(expected.Carrier,first);
            var previous=expected.Carrier;
            bool recovered=false;
            using var evidence=Scenario.Record(game,origin:id);
            Scenario.StartTimedGameplay(game);
            for(int elapsed=0;elapsed<=2*Duel.Rate;elapsed++)
            {
                if(elapsed>0) game.Step();
                var sample=game.CrewStepSample(expected.Worker,expected.Guard);
                var view=game.View(seat);
                var worker=view.ReportedContact(expected.Worker);
                var guard=view.ReportedContact(expected.Guard);
                var ground=game.OccupiedFixtureGround;
                var point=(sample.X,sample.Y);
                if(obstructed)
                {
                    Require(Math.Abs(ground.SupportGrade(point.X,point.Y)-ground.SupportGrade(previous.X,previous.Y))<=RidgeMap.CliffRise,
                        $"The escorted worker jumped off a deck on tick {game.Tick}");
                    if(!recovered && elapsed>0)
                    {
                        var ordered=game.OrderedNorth(expected.Worker);
                        Require(point==expected.Carrier && ordered.Length>0 && ordered[^1]==first[^1],
                            "An obstructed carrier moved before replanning or lost its receiver");
                        if(ordered[0]!=first[0])
                        {
                            Require(RidgeConvoy.Clear(ground,Hull.Worker,point.X,point.Y,ordered[0].X,ordered[0].Y) &&
                                RidgeConvoy.Clear(view.Layout,Hull.Worker,point.X,point.Y,ordered[0].X,ordered[0].Y),
                                "Escort recovery did not start on a supported leg");
                            // Freeze the first legal route exactly once, before
                            // any movement. Keep the original 60-tick window.
                            remaining=Length(point,ordered);
                            recovered=true;
                        }
                    }
                    previous=point;
                }
                bool intact=game.Tick==expected.Tick+elapsed && sample.Escort==expected.Worker && sample.InSight && sample.Free &&
                    sample.Cargo==cargo && sample.Stock==expected.Stock && view.Delivered==0 &&
                    worker is { Kind:Hull.Worker, HasOwnerFacts:true } && worker.State==expected.CarrierWork &&
                    !worker.RouteHeld && (worker.TargetX,worker.TargetY)==expected.Goal &&
                    guard is { Kind:Hull.Patrol, HasOwnerFacts:true } && guard.Crew.Equals(crew) &&
                    (expected.Remote>=0 ? sample.Status!=Standby.Stalled : sample.Status==Standby.Ready) &&
                    !ground.Open(expected.Entry) && !view.Layout.Open(expected.Entry) &&
                    (expected.Remote<0 || ground.Open(expected.Remote)) &&
                    view.Layout.FireLine(sample.GX,sample.GY,sample.X,sample.Y) &&
                    ground.FireLine(sample.GX,sample.GY,sample.X,sample.Y);
                if(!intact)
                {
                    Console.Error.WriteLine($"Escort boundary {FailureTrace()}");
                    Require(false,$"Lost screen, load, crew or route at the recorded {expected.Profile} boundary, tick {game.Tick}: {sample}");
                }
            }
            var after=game.CrewStepSample(expected.Worker,expected.Guard);
            Require(!obstructed || recovered,"An invalid escort leg never obtained a replacement");
            double progress=remaining-Length((after.X,after.Y),game.OrderedNorth(expected.Worker));
            if(DistanceSquared(before.X,before.Y,after.X,after.Y)<600L*600 ||
                (before.GX,before.GY)==(after.GX,after.GY) || progress<=0)
            {
                Console.Error.WriteLine($"Escort boundary {FailureTrace()}");
                Require(false,$"No sustained forward screened progress from {expected.Profile}: " +
                    $"{before} to {after}, route gain {progress:F1} mm");
            }

            static long DistanceSquared(int x,int y,int tx,int ty)
            {
                long dx=(long)tx-x, dy=(long)ty-y;
                return checked(dx*dx+dy*dy);
            }

            static double Length((int X,int Y) start,(int X,int Y)[] points)
            {
                double length=0;
                foreach(var point in points)
                {
                    length+=Math.Sqrt(DistanceSquared(start.X,start.Y,point.X,point.Y));
                    start=point;
                }
                return length;
            }
        }

        internal static void TacticalVolley()
        {
            var survey=RidgeMap.Generate(68231).WithPrivateDeposits();
            byte[]? opening=null;
            foreach(bool survive in new[]{false,true})
            {
                string predicate=$"TacticalVolley/{(survive?"survives":"lethal")}";
                var normal=RainVolley(survey,10,survive,predicate);
                opening??=normal.Opening;
                Require(opening.SequenceEqual(normal.Opening),"Volley survival branches changed the occupied opening");
                var samples=new List<TacticalRainSample>{normal.Sample};
                foreach(int speed in new[]{37,80})
                {
                    var fast=RainVolley(survey,speed,survive,predicate);
                    Require(opening.SequenceEqual(fast.Opening),"Playback speed changed the occupied opening");
                    Require(fast.Packets.SequenceEqual(normal.Packets),"Playback changed the volley or service");
                    samples.Add(fast.Sample);
                }
                ObserveTactical(nameof(TacticalVolley),predicate,new { Samples=samples });
            }
            Console.WriteLine("PASS matched Watch 1x/3.7x/8x crest, rain, simultaneous last rounds, private repairs, lethal and surviving crews.");
        }

        private static void TacticalSignal(int bank)
        {
            var survey=RidgeMap.Reference.WithPrivateDeposits();
            foreach(bool disrupt in new[]{false,true})
            {
                var d=CrossingMatch(survey,RidgeConfig.Standard);
                int other=1-bank;
                var ground=d.OccupiedFixtureGround;
                var lane=d.ScreenFace(bank,face=>
                {
                    var observer=face.At(13500);
                    var guard=face.At(8200);
                    var tip=face.At(Math.Max(1000,d.Scale.Wall(Hull.Scout)+1));
                    var radio=face.At(Math.Max(1000,d.Scale.Wall(Hull.Scout)+1),3000);
                    var exposed=face.At(5300);
                    bool Fits(Hull kind,(int X,int Y) p)=>d.OpenProjectStand(kind,p.X,p.Y);
                    bool Edge((int X,int Y) p)=>ground.WoodedEdge(d.Config.EdgeDepth,p.X,p.Y,_=>true)==face.Id;
                    bool Clear((int X,int Y) a,(int X,int Y) b)=>ground.FireLine(a.X,a.Y,b.X,b.Y);
                    return Fits(Hull.Scout,observer) && Fits(Hull.Patrol,guard) && Fits(Hull.Scout,tip) &&
                        Fits(Hull.Scout,radio) && Fits(Hull.Scout,exposed) && Edge(tip) && Edge(radio) &&
                        !Edge(exposed) && d.TacticalProbeUnseen(bank,other,Hull.Scout,tip) &&
                        Clear(observer,radio) && d.TacticalProbeSight(other,Hull.Scout,radio,bank,Hull.Scout,observer) &&
                        d.TacticalProbeSight(bank,Hull.Scout,observer,other,Hull.Scout,tip) &&
                        d.TacticalProbeSight(bank,Hull.Scout,observer,other,Hull.Scout,radio) &&
                        d.TacticalProbeShot(bank,guard,Hull.Scout,radio) && d.TacticalProbeShot(bank,guard,Hull.Scout,exposed);
                });
                int scout=d.AtScreen(bank,bank,Hull.Scout,13500,0,lane:lane);
                int patrol=d.AtScreen(bank,bank,Hull.Patrol,8200,0,lane:lane);
                int hidden=d.AtScreen(bank,other,Hull.Scout,1000,0,lane:lane);
                int emitter=d.AtScreen(bank,other,Hull.Scout,1000,3000,lane:lane);
                int decoy=d.AtScreen(bank,other,Hull.Scout,5300,0,lane:lane);
                Require(ShelterPacket(d,bank).Units.Any(c=>c.Id==hidden),"Scanner did not see the hidden scout");
                if(disrupt) Order(d,other,Maneuver.Signal,emitter,1);
                var report=ShelterPacket(d,bank);
                Require(report.Units.Single(c=>c.Id==scout).JammerId==(disrupt ? emitter : 0) &&
                    report.Units.Any(c=>c.Id==hidden)!=disrupt &&
                    report.Units.Single(c=>c.Id==emitter).JammerId==0 &&
                    ShelterPacket(d,other).Units.Single(c=>c.Id==scout).JammerId==0,
                    "Signal warning, enemy privacy or loss of long scan");
                int jammer=report.Units.Single(c=>c.Id==scout).JammerId;
                bool disclosed=report.Units.Any(c=>c.Id==hidden);
                int? invalidEmitters=null;
                bool? recovered=null;
                if(disrupt)
                {
                    int invalid=0;
                    var own=report.Units.Single(c=>c.Id==scout);
                    foreach(int badId in new[]{-1,scout,patrol,hidden})
                    {
                        own.JammerId=badId;
                        bool rejected=false;
                        try { SeatPacket(report); } catch(InvalidDataException) { rejected=true; }
                        Require(rejected,"Invalid emitter identity passed the wire");
                        if(rejected) invalid++;
                    }
                    invalidEmitters=invalid;
                    Order(d,other,Maneuver.Signal,emitter,0);
                    var clear=ShelterPacket(d,bank);
                    recovered=clear.Units.Any(c=>c.Id==hidden) && clear.Units.Single(c=>c.Id==scout).JammerId==0;
                    Require(recovered==true,"Scan never recovered");
                    Order(d,other,Maneuver.Signal,emitter,1);
                    report=ShelterPacket(d,bank);
                }
                int picked=0;
                Duel.TrialOpponent()(report,(seat,order)=>{
                    bool ok=d.Apply(seat,order);
                    if(ok && order.Action==Maneuver.Attack && order.Unit==patrol) picked=order.X;
                    return ok;
                });
                Require(picked==(disrupt?emitter:decoy),$"Guard target {picked}, wanted {(disrupt?emitter:decoy)}");
                ObserveTactical(nameof(TacticalSignals),$"TacticalSignals/seat-{bank}/disrupt-{(disrupt?"on":"off")}",
                    new { Seat=bank,Emitter=emitter,Decoy=decoy,Jammer=jammer,Disclosed=disclosed,Picked=picked,
                        Recovered=recovered,InvalidEmitters=invalidEmitters });
            }
            // A radio outside optical range can disclose a compass sector,
            // never its operator. Fork before either broadcast and compare
            // the complete private packet, including all contact history.
            foreach(bool heard in new[]{false,true})
            {
                var blind=CrossingMatch(survey,Preset((GridField("jamRadius"),heard ? 30000 : 20000),
                    (GridField("Scout.sightMm"),10000)));
                int sense=bank==0 ? 1 : -1, other=1-bank;
                var field=blind.OccupiedFixtureGround;
                var listeners=blind.View(bank).Units.Where(u=>u.Seat==bank && u.Kind==Hull.Scout).ToArray();
                int hearing=Math.Max(blind.Config.JamRadius,blind.Config.ScanRadius);
                var stand=(from here in TacticalStands(blind,bank)
                           let there=(X:here.X+sense*24000,Y:here.Y)
                           where OpenGround(blind,Hull.Scout,here) && OpenGround(blind,Hull.Scout,there) &&
                               field.FireLine(here.X,here.Y,there.X,there.Y) &&
                               listeners.All(u=>Battlefield.Length(there.X-u.X,there.Y-u.Y)>hearing) &&
                               blind.TacticalProbeUnseen(bank,other,Hull.Scout,there) &&
                               blind.TacticalProbeUnseen(bank,other,Hull.Worker,there)
                           select (Here:here,There:there)).First();
                int listen=blind.StageLandmarkActor(bank,Hull.Scout,stand.Here.X,stand.Here.Y);
                int signal=blind.StageLandmarkActor(other,Hull.Scout,stand.There.X,stand.There.Y);
                var before=blind.View(bank);
                var twin=Duel.RestoreState(blind.SaveState(),blind.Scale);
                var quiet=SeatPacket(twin.View(bank),out _,before);
                Require(before.ReportedContact(signal)==null && before.ForestCues.Length==0 &&
                    quiet.SequenceEqual(SeatPacket(before,out _,before)),"Signal twin already disclosed");
                Order(blind,1-bank,Maneuver.Signal,signal,1);
                var packet=SeatPacket(blind.View(bank),out var read,before);
                Require(read.ReportedContact(signal)==null && read.ReportedContact(listen)!.JammerId==0 &&
                    Actor(blind,bank,listen).JammerId==0 && blind.ControllerCues(bank).SequenceEqual(read.ForestCues) &&
                    !blind.Apply(bank,new Directive(Maneuver.Attack,Own(blind,bank,Hull.Patrol).Id,signal)),
                    "Unseen signal supplied a target or emitter identity");
                string predicate=$"TacticalSignals/seat-{bank}/heard-{(heard?"on":"off")}";
                void Observe(string? bearing) => ObserveTactical(nameof(TacticalSignals),predicate,
                    new { Seat=bank,Revealed=read.ReportedContact(signal)!=null,Cues=read.ForestCues.Length,
                        AddedBytes=packet.Length-quiet.Length,Bearing=bearing });
                if(!heard)
                {
                    Require(quiet.SequenceEqual(packet),"Distant signal changed an unauthorized seat packet");
                    Observe(null);
                    continue;
                }
                var cue=read.ForestCues.Single();
                Require(cue.Observer==listen && cue.Kind==ForestCueKind.Scan && !cue.Focused &&
                    cue.Bearing==(sense>0 ? "E" : "W"),"Wrong passive signal bearing");
                // The wire adds exactly one sector byte and one friendly ID.
                int at=0;
                while(at<quiet.Length && at<packet.Length && packet[at]==quiet[at]) ++at;
                Require(packet.Length==quiet.Length+1+sizeof(int) && at<quiet.Length &&
                    quiet[at]==0 && packet[at]==1 && packet[at+1]==cue.Code &&
                    System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(at+2))==listen &&
                    quiet.AsSpan(at+1).SequenceEqual(packet.AsSpan(at+2+sizeof(int))),
                    "Passive bearing disclosed extra information");
                Observe(cue.Bearing);
            }
            Console.WriteLine($"PASS tactical signal bank {bank}, hidden control, active scan loss and guard response.");
        }

        internal sealed record ScoutReportOutputs();

        private static void ScoutReport(int bank,ref RidgeMap? priorSurvey)
        {
            string __preparedRecipe=bank switch
            {
                0 => "tactical-scout-report-0",
                1 => "tactical-scout-report-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<ScoutReportOutputs>(__preparedRecipe,startGameplay:false);
            priorSurvey=ReuseSeatSurvey(d.CheckpointSurvey,priorSurvey);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var cfg=d.Config;
            int other=1-bank;
            var map=d.OccupiedFixtureGround;
            var lane=(from here in TacticalStands(d,bank)
                      from dir in TacticalDirections
                      let outside=(X:here.X+dir.X*13001,Y:here.Y+dir.Y*13001)
                      let limit=(X:here.X+dir.X*13000,Y:here.Y+dir.Y*13000)
                      let away=(X:here.X-dir.X*2000,Y:here.Y-dir.Y*2000)
                      where OpenGround(d,Hull.Scout,here) && OpenGround(d,Hull.Worker,outside) &&
                          OpenGround(d,Hull.Worker,limit) && OpenGround(d,Hull.Scout,away) &&
                          RidgeConvoy.Clear(map,Hull.Scout,here.X,here.Y,away.X,away.Y) &&
                          map.SupportGrade(here.X,here.Y)<=map.SupportGrade(limit.X,limit.Y) &&
                          map.SupportGrade(here.X,here.Y)<=map.SupportGrade(outside.X,outside.Y) &&
                          d.TacticalProbeUnseen(bank,other,Hull.Worker,limit) &&
                          d.TacticalProbeUnseen(bank,other,Hull.Worker,outside) &&
                          d.TacticalProbeSight(bank,Hull.Scout,here,other,Hull.Worker,limit,deployed:true) &&
                          d.TacticalProbeSight(other,Hull.Worker,limit,bank,Hull.Scout,here)
                      select (Here:here,Outside:outside,Limit:limit,Away:away)).First();
            int scout=d.StageLandmarkActor(bank,Hull.Scout,lane.Here.X,lane.Here.Y);
            int rival=d.StageLandmarkActor(other,Hull.Worker,lane.Outside.X,lane.Outside.Y);
            int began=d.Tick;
            string predicate=$"TacticalScoutReports/seat-{bank}";
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            var observations=new List<TacticalSightSample>();
            void Check(bool active,int expected,bool seen)
            {
                var report=ShelterPacket(d,bank);
                var eye=report.Units.Single(c=>c.Id==scout);
                var target=Actor(d,other,rival);
                var sample=new TacticalSightSample(d.Tick,eye.Detail.Deployed,RidgeAdvance.Sight(report,eye),
                    RidgeTactics.Sight(report,eye,target.X,target.Y),RidgeVision.Current(report,target.X,target.Y),
                    report.Units.Any(c=>c.Id==rival));
                Require(sample.Active==active && sample.Radius==expected && sample.TargetRadius==expected &&
                    sample.Visible==seen && sample.Reported==seen,
                    $"Stationary scout disagreed with the seat report on bank {bank} at {d.Tick}");
                observations.Add(sample);
            }
            Check(false,10000,false);
            Require(!d.Apply(other,new Directive(Maneuver.Operate,scout,(int)FieldOp.Service)),
                "Foreign scout report accepted");
            Order(d,bank,Maneuver.Operate,scout,(int)FieldOp.Service);
            Check(true,13000,false);
            d.SetObserverFixture(rival,lane.Limit);
            Check(true,13000,true);
            var peer=ShelterPacket(d,other);
            int enemyRadius=RidgeAdvance.Sight(peer,peer.Units.Single(c=>c.Id==scout));
            int optics=RidgeAdvance.Observe(cfg,0,peer.Own,Hull.Scout,RidgeAdvance.Optics,false,true).Radius;
            Require(enemyRadius==0 && optics==16000,"Opponent-owned observer or compounded optical gain");
            Order(d,bank,Maneuver.Operate,scout,(int)FieldOp.StandDown);
            Check(false,10000,false);
            Order(d,bank,Maneuver.Operate,scout,(int)FieldOp.Service);
            March(d,bank,scout,lane.Away);
            Check(false,10000,false);
            Order(d,bank,Maneuver.Stop,scout);
            Order(d,bank,Maneuver.Operate,scout,(int)FieldOp.Service);
            Advance(d,cfg.WeatherTicks);
            Check(true,6500,false);
            Advance(d,3*cfg.WeatherTicks);
            Check(true,13000,true);
            ObserveTactical(nameof(TacticalScoutReports),predicate,new { Seat=bank,Started=began,Ended=d.Tick,
                WeatherTicks=cfg.WeatherTicks,EnemyRadius=enemyRadius,Optics=optics,Checks=observations });
            Console.WriteLine($"PASS bank {bank} stationed sight boundary, owner, stand down, march, rain and daylight.");
        }

        private sealed record TacticalSightSample(int Tick,bool Active,int Radius,int TargetRadius,bool Visible,bool Reported);

        private static void TacticalAngles(int bank)
        {
            var ordinary=Preset((GridField("Patrol.damage"),25),(GridField("Patrol.rangeMm"),10500));
            var stacked=Preset((GridField("Patrol.damage"),25),(GridField("Patrol.rangeMm"),10500),
                (GridField("frontalGuard"),60),(GridField("coverGuard"),60));
            var survey=RidgeMap.Reference.WithPrivateDeposits();
            foreach(var cfg in new[]{ordinary,stacked})
            foreach(bool edge in new[]{true,false})
            foreach(int sector in new[]{1,0,-1})
            {
                var d=CrossingMatch(survey,cfg);
                var map=d.OccupiedFixtureGround;
                const int stride=RidgeMap.ReliefPitch/2;
                var lane=d.ScreenFace(bank,face=>
                {
                    var stand=face.At(1900);
                    var (fx,fy)=face.Bearing(sector==0 ? 1 : 0,sector);
                    if(!d.OpenProjectStand(Hull.Heavy,stand.X,stand.Y) ||
                        !Enumerable.Range(1,cfg.Reach(Hull.Patrol)/stride).Any(i=>RidgeTactics.CanFace(map,
                            stand.X,stand.Y,stand.X+fx*i*stride,stand.Y+fy*i*stride))) return false;
                    foreach(bool covered in new[]{true,false})
                    {
                        var gun=face.At(covered?300:3500,9000);
                        if(!d.OpenProjectStand(Hull.Patrol,gun.X,gun.Y) ||
                            map.WoodedEdge(cfg.EdgeDepth,gun.X,gun.Y,_=>true)==face.Id ||
                            RidgeTactics.CrossesEdge(map,face.Id,stand.X,stand.Y,gun.X-stand.X,gun.Y-stand.Y)!=covered ||
                            !d.TacticalProbeSight(1-bank,Hull.Patrol,gun,bank,Hull.Heavy,stand) ||
                            !d.TacticalProbeSight(bank,Hull.Heavy,stand,1-bank,Hull.Patrol,gun) ||
                            !d.TacticalProbeShot(1-bank,gun,Hull.Heavy,stand)) return false;
                    }
                    return true;
                });
                int heavy=d.AtScreen(bank,bank,Hull.Heavy,1900,0,lane:lane);
                int guard=d.AtScreen(bank,1-bank,Hull.Patrol,edge?300:3500,9000,lane:lane);
                var victim=Actor(d,bank,heavy);
                // The facing command rejects a point in an obstruction.
                // Keep the exact forward, side and rear bearings, choosing
                // only the distance along that ray from the real survey.
                var (dx,dy)=lane.Bearing(sector==0 ? 1 : 0,sector);
                int range=Enumerable.Range(1,cfg.Reach(Hull.Patrol)/stride)
                    .Select(i=>i*stride).First(r=>RidgeTactics.CanFace(map,victim.X,victim.Y,
                        victim.X+dx*r,victim.Y+dy*r));
                bool layered=ReferenceEquals(cfg,stacked);
                string heading=sector>0?"front":sector==0?"side":"rear";
                string predicate=$"TacticalFiringAngles/seat-{bank}/{(layered?"stacked":"ordinary")}/{(edge?"edge":"open")}/{heading}";
                int began=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate);
                Order(d,bank,Maneuver.Face,heavy,victim.X+dx*range,victim.Y+dy*range);
                Order(d,1-bank,Maneuver.Attack,guard,heavy);
                d.Step();
                int pct=Math.Max(0,100+(sector>0?-cfg.FrontalGuard:sector<0?cfg.FlankExposure:0)-(edge?cfg.CoverGuard:0));
                int raw=cfg.Shot(Hull.Patrol,Hull.Heavy,25);
                int damage=(raw*pct+50)/100;
                var firing=ShelterPacket(d,bank);
                var intact=firing.Units.Single(c=>c.Id==heavy);
                var angle=RidgeTactics.Incoming(firing,intact);
                var hit=CompleteGuardStrike(d,1-bank,guard,heavy);
                var result=ShelterPacket(d,bank);
                var after=result.Units.Single(c=>c.Id==heavy);
                var impact=result.Events.Single(e=>e.Phase==RidgeEventPhase.Impact && e.Target==heavy);
                Require(angle==(guard,sector,edge,pct) && intact.Health==victim.Health && hit.Tick>firing.Tick &&
                    hit.Damage==damage && hit.Outcome==(damage==0?RidgeImpactOutcome.ZeroHull:RidgeImpactOutcome.Hull) &&
                    victim.Health-after.Health==damage && impact.Damage==damage && impact.Outcome==hit.Outcome,
                    $"Incoming angle report {angle} vs {pct}% and damage {damage}");
                ObserveTactical(nameof(TacticalFiringAngles),predicate,new { Seat=bank,angle.Sector,angle.Covered,
                    angle.Percent,Raw=raw,Damage=impact.Damage,Lost=victim.Health-after.Health,
                    Outcome=impact.Outcome.ToString(),Started=began,Launch=firing.Tick,Hit=hit.Tick,Ended=d.Tick });
            }
            Console.WriteLine($"PASS tactical bearing bank {bank}, armour and edge versus open incoming fire.");
        }

        internal sealed record HiddenBearingOutputs();

        private static void HiddenBearing(int bank,ref RidgeMap? priorSurvey)
        {
            string __preparedRecipe=bank switch
            {
                0 => "hidden-bearing-0",
                1 => "hidden-bearing-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<HiddenBearingOutputs>(__preparedRecipe,startGameplay:false);
            priorSurvey=ReuseSeatSurvey(d.CheckpointSurvey,priorSurvey);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var map=d.OccupiedFixtureGround;
            int other=1-bank;
            // Keep a detectable downhill target outside the return sight
            // band. A legitimate hit must leave only an anonymous impact.
            var lane=(from here in TacticalStands(d,bank)
                      from dir in TacticalDirections
                      let there=(X:here.X+dir.X*12000,Y:here.Y+dir.Y*12000)
                      where OpenGround(d,Hull.Patrol,here) && OpenGround(d,Hull.Scout,there) &&
                          map.SupportGrade(here.X,here.Y)>map.SupportGrade(there.X,there.Y) &&
                          d.TacticalProbeUnseen(other,bank,Hull.Patrol,here) &&
                          d.TacticalProbeSight(bank,Hull.Patrol,here,other,Hull.Scout,there) &&
                          !d.TacticalProbeSight(other,Hull.Scout,there,bank,Hull.Patrol,here) &&
                          d.TacticalProbeShot(bank,here,Hull.Scout,there)
                      select (Here:here,There:there)).First();
            int gun=d.StageCrossingActor(bank,Hull.Patrol,lane.Here.X,lane.Here.Y);
            int target=d.StageLandmarkActor(other,Hull.Scout,lane.There.X,lane.There.Y);
            string predicate=$"TacticalBearings/seat-{bank}";
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            Order(d,bank,Maneuver.Attack,gun,target);
            d.Step();
            var shot=CompleteGuardStrike(d,bank,gun,target);
            CheckHiddenBearing(ShelterPacket(d,other),gun,target,shot,predicate, began,d.Tick);
            Console.WriteLine($"PASS bank {bank} hidden uphill fire has no disclosed origin or bearing.");
        }

        private static void CheckHiddenBearing(DuelView low,int gun,int target,BattleEvent shot,string predicate,int began,int ended)
        {
            // An occupied HQ can legitimately hit this same target. Its
            // instant fire has no bearing on the privacy of this projectile.
            var impacts=low.Events.Where(e=>e.Target==target && e.Tick==shot.Tick &&
                e.Phase==RidgeEventPhase.Impact).ToArray();
            Require(impacts.Length==1,
                $"Expected one Guard impact on #{target} at tick {shot.Tick}, found {impacts.Length}");
            var impact=impacts[0];
            var victim=low.Units.Single(c=>c.Id==target);
            Require(low.ReportedContact(gun)==null,
                $"Hidden Guard #{gun} appeared in seat {low.Seat}'s report at tick {shot.Tick}");
            Require(impact.Source==-1 && impact.LaunchSerial==0 &&
                impact.Phase==RidgeEventPhase.Impact && impact.Damage==shot.Damage && impact.Damage>0 &&
                (impact.X,impact.Y)==(victim.X,victim.Y) &&
                (impact.X,impact.Y,impact.Z)==(impact.TX,impact.TY,impact.TZ),
                $"Hidden Guard impact disclosed an origin or link at tick {shot.Tick}: " +
                $"source {impact.Source}, launch {impact.LaunchSerial}, " +
                $"from {impact.X},{impact.Y},{impact.Z} to {impact.TX},{impact.TY},{impact.TZ}");
            // The HUD can still show an independent visible shooter. Its
            // current bearing comes from the disclosed contact's firing cue.
            var visibleSources=low.Units.Where(c=>low.Hostile(c.Seat) && c.FiringAt==target)
                .Select(c=>c.Id).ToArray();
            var incoming=RidgeTactics.Incoming(low,victim);
            Require(visibleSources.Length==0 ? incoming==default :
                incoming.Source!=gun && visibleSources.Contains(incoming.Source) && incoming.Sector==0,
                $"Incoming cue {incoming} does not match the visible firing sources " +
                $"[{string.Join(",",visibleSources)}] for Scout #{target}");
            ObserveTactical(nameof(TacticalBearings),predicate,new { Seat=1-low.Seat, Gun=gun, impact.Source,
                impact.LaunchSerial, impact.Damage, Hidden=low.ReportedContact(gun)==null,
                CollapsedOrigin=(impact.X,impact.Y,impact.Z)==(impact.TX,impact.TY,impact.TZ),
                CueSource=incoming.Source,CueSector=incoming.Sector,VisibleSources=visibleSources,
                Started=began,Hit=impact.Tick,Ended=ended });
        }

        // Keep both units inside their nominal sight and firing range. Only
        // the moving line across the crest can open and close this contact.
        internal sealed record WalkingCrestOutputs();

        private static void WalkingCrest(int bank,ref RidgeMap? priorSurvey)
        {
            string __preparedRecipe=bank switch
            {
                0 => "tactical-walking-crest-0",
                1 => "tactical-walking-crest-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<WalkingCrestOutputs>(__preparedRecipe,startGameplay:false);
            priorSurvey=ReuseSeatSurvey(d.CheckpointSurvey,priorSurvey);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var cfg=d.Config;
            var lane=TacticalCrest(d,bank,Hull.Patrol,24000,4000);
            int other=1-bank;
            int guard=d.StageCrossingActor(bank,Hull.Patrol,lane.Watch.X,lane.Watch.Y);
            int rival=d.StageCrossingActor(other,Hull.Patrol,lane.Hidden.X,lane.Hidden.Y);
            string predicate=$"TacticalCrests/seat-{bank}";
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            foreach(int s in new[]{bank,other})
                Order(d,s,Maneuver.Stance,s==bank?guard:rival,(int)FirePolicy.Hold);
            d.Step();
            bool Visible()=>ShelterPacket(d,bank).Units.Any(c=>c.Id==rival);
            Require(!Visible() && cfg.Range(Hull.Patrol)>24000 && cfg.Sight(Hull.Patrol)>24000 &&
                !d.Apply(bank,new Directive(Maneuver.Attack,guard,rival)),"Crest exposed a hidden order");
            March(d,other,rival,lane.Visible);
            Until(d,15*Duel.Rate,Visible,"Sight never opened over the lip");
            int acquired=d.Tick;
            // A legal first report does not place a marching target at the
            // surveyed firing endpoint. Finish the ordinary march before
            // testing the Guard's independent firing opportunity there.
            Until(d,15*Duel.Rate,()=>At(Actor(d,other,rival),lane.Visible),
                "Observed rival did not reach the surveyed firing station");
            var ready=ShelterPacket(d,bank);
            Require(ready.ReportedContact(rival) is {} contact && At(contact,lane.Visible) &&
                d.TacticalCrestCanFire(bank,lane.Watch,lane.Visible),
                $"Visible crest station has no fitted firing solution for seat {bank} on {ready.Layout.Code}");
            Order(d,bank,Maneuver.Attack,guard,rival);
            d.Step();
            var firing=ShelterPacket(d,bank);
            Require(firing.Units.Single(c=>c.Id==guard).FiringAt==rival &&
                firing.Events.Any(e=>e.Phase==RidgeEventPhase.Launch && e.Source==guard && e.Tick==firing.Tick),
                $"Acquisition did not allow a shot at station {lane.Visible} on {firing.Layout.Code} tick {d.Tick}");
            March(d,other,rival,lane.Hidden);
            Until(d,15*Duel.Rate,()=>!Visible(),"Retreat did not break line of sight");
            d.Step();
            var after=ShelterPacket(d,bank);
            var gun=after.Units.Single(c=>c.Id==guard);
            Require(after.ReportedContact(rival)==null,"Rival reappeared after the crest closed");
            Require(!d.Apply(bank,new Directive(Maneuver.Attack,guard,rival)),
                "Accepted a new order against the hidden rival");
            Require(gun.AttackId<0 && gun.FiringAt<=0 && (gun.X,gun.Y)==lane.Watch,
                $"Guard #{guard} left station or retained focus after loss: " +
                $"station {lane.Watch}, reported {(gun.X,gun.Y)}, attack {gun.AttackId}, firing {gun.FiringAt}");
            int loss=d.Tick;
            // A round already in flight may finish. Inspect new launches
            // separately, then keep the original health check on settled fire.
            int speed=d.GuardSpeedMmPerSecond;
            int flightTicks=(int)((2L*cfg.Range(Hull.Patrol)*Duel.Rate+speed-1)/speed);
            void HiddenTick()
            {
                d.Step();
                var view=d.View(bank);
                Require(view.ReportedContact(rival)==null &&
                    !view.Events.Any(e=>e.Tick==view.Tick && e.Source==guard && e.Phase==RidgeEventPhase.Launch),
                    $"Closed crest disclosed the rival or launched again at tick {view.Tick} after loss {loss}");
            }
            for(int i=0;i<flightTicks;i++) HiddenTick();
            int hp=Actor(d,other,rival).Health;
            for(int i=0;i<2*gun.Period;i++) HiddenTick();
            int final=Actor(d,other,rival).Health;
            Require(final==hp,"Shot through the closed crest");
            ObserveTactical(nameof(TacticalCrests),predicate,new { Seat=bank,Started=began,Acquired=acquired,
                Launched=firing.Tick,Lost=loss,Settled=final,Before=hp,GuardTarget=gun.AttackId,
                GuardFiring=gun.FiringAt,Hidden=after.ReportedContact(rival)==null,Ended=d.Tick });
            Console.WriteLine($"PASS moving crest bank {bank}, legal shot, retreat, focus cancellation.");
        }

        private static readonly (int X,int Y)[] TacticalDirections={ (1,0),(0,1),(-1,0),(0,-1) };

        private static System.Collections.Generic.IEnumerable<(int X,int Y)> TacticalStands(Duel d,int seat)
        {
            var ground=d.OccupiedFixtureGround;
            var home=Own(d,seat,Hull.Base);
            return SurveyStands(ground,(home.X,home.Y));
        }

        private static bool OpenGround(Duel d,Hull kind,(int X,int Y) p) =>
            !d.ResourceFixtureMap.Blocked(p.X,p.Y) && d.OpenProjectStand(kind,p.X,p.Y) &&
            d.OccupiedFixtureGround.Overhead(p.X,p.Y)==RidgeMap.Canopy.Open;

        private static ((int X,int Y) Watch,(int X,int Y) Hidden,(int X,int Y) Visible) TacticalCrest(
            Duel d,int seat,Hull observer,int distance,int march,
            Func<(int X,int Y),(int X,int Y),(int X,int Y),bool>? accepts=null)
        {
            var map=d.OccupiedFixtureGround;
            var opening=d.TacticalCrestOpeningRanges();
            foreach(var eye in SurveyStands(map))
            {
                if(!OpenGround(d,observer,eye)) continue;
                foreach(var dir in TacticalDirections)
                {
                    var hidden=(X:eye.X+dir.X*distance,Y:eye.Y+dir.Y*distance);
                    var visible=(X:hidden.X-dir.X*march,Y:hidden.Y-dir.Y*march);
                    bool NearOpening((int X,int Y,int Reach) row)
                    {
                        int x=Math.Clamp(row.X,Math.Min(eye.X,hidden.X),Math.Max(eye.X,hidden.X));
                        int y=Math.Clamp(row.Y,Math.Min(eye.Y,hidden.Y),Math.Max(eye.Y,hidden.Y));
                        long dx=(long)x-row.X,dy=(long)y-row.Y;
                        return dx*dx+dy*dy<=(long)row.Reach*row.Reach;
                    }
                    if(opening.Any(NearOpening) || !OpenGround(d,Hull.Patrol,hidden) ||
                        !OpenGround(d,Hull.Patrol,visible) || !map.Visible(eye.X,eye.Y,hidden.X,hidden.Y) ||
                        !map.WoodlandSight(eye.X,eye.Y,hidden.X,hidden.Y) ||
                        map.FireLine(eye.X,eye.Y,hidden.X,hidden.Y) ||
                        !d.TacticalProbeUnseen(seat,1-seat,Hull.Patrol,hidden) ||
                        !RidgeConvoy.Clear(map,Hull.Patrol,hidden.X,hidden.Y,visible.X,visible.Y) ||
                        !RidgeConvoy.Clear(map,Hull.Patrol,visible.X,visible.Y,hidden.X,hidden.Y) ||
                        !d.TacticalProbeSight(seat,observer,eye,1-seat,Hull.Patrol,visible) ||
                        observer==Hull.Patrol && (!d.TacticalCrestCanFire(seat,eye,visible) ||
                            !d.TacticalCrestStationary(seat,eye,visible,hidden)) ||
                        accepts!=null && !accepts(eye,hidden,visible)) continue;
                    return (eye,hidden,visible);
                }
            }
            throw new InvalidOperationException($"No moving {observer} crest control on {map.Code} for seat {seat}.");
        }

        private const int VeteranDeckCenterMm=1000;

        private static bool VeteranAtDeckCenter(RidgeMap ground,int span,int x,int y)
        {
            if(!ground.Open(span)) return false;
            var deck=ground.Deck(span);
            return deck.Contains(x,y) && Math.Abs(deck.Along(x,y)-deck.Length*.5)<VeteranDeckCenterMm;
        }

        // Hold X fixed in the valid and rejected controls. Move the second
        // point beyond both ends' longitudinal extent and deck half-width.
        private static void CheckVeteranDeckCenter(RidgeMap ground,int span)
        {
            var deck=ground.Deck(span);
            int x=deck.X+(deck.TX-deck.X)/2,y=deck.Y+(deck.TY-deck.Y)/2;
            int outside=checked(Math.Min(deck.Y,deck.TY)-deck.HalfWidth-VeteranDeckCenterMm);
            var closed=ground.WithPassages(ground.OpenMask.Without(span));
            Require(Math.Abs(x-ground.SpanX(span))<VeteranDeckCenterMm &&
                VeteranAtDeckCenter(ground,span,x,y) && !deck.Contains(x,outside) &&
                !VeteranAtDeckCenter(ground,span,x,outside) && !VeteranAtDeckCenter(closed,span,x,y),
                $"Deck witness on {ground.Code} span {span} accepted off-deck or closed ground at the same X");
        }

        private static void VeteranDetour(int seat,bool fog,bool blocked=false)
        {
            var settings=RiverSettings(fog).ToArray();
            settings[GridField("weatherTicks")]=300;
            settings[GridField("rainSight")]=50;
            settings[GridField("magazine")]=3;
            Require(RidgeConfig.TryCreate(settings,out var cfg),"Detour settings");
            var survey=PassageBoard(m=>SurveyedTrip.TryDetour(m,out _,out _),"veteran detour");
            // Restore the actual deposit draw. The original second home
            // has no receiver lane from the surviving ramp. Keep it as a
            // negative and use both factions at the accessible home too.
            var authority=Scenario.Situation.DepositSurvey(survey,"detour-0-fog","RIDGE_ROLES.DuelChecks.TacticalIntegration");
            bool reversed=seat==1 && !blocked;
            int draw=reversed ? RidgeDeployment.PairedDraw(authority,0,30) : 0;
            Require(!reversed || draw==10,"The reversed occupied detour is unavailable");
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,survey:authority,deployments:draw);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.Deployment!.RequestedDraw==draw &&
                d.StartDraw==(reversed?10:165) && d.View(reversed?0:1).HomePad==0 &&
                d.View(reversed?1:0).HomePad==30,"Occupied detour or home assignment changed");
            var map=d.View(seat).Layout;
            Require(SurveyedTrip.TryDetour(map,out int entry,out int backup) && entry==2 && backup==1,
                "Original patrol detour disappeared");
            var hqSite=Own(d,seat,Hull.Base);
            int end=RidgeBridgePermit.EndOf(map,entry,hqSite.X,hqSite.Y);
            int direction=end==0?-1:1;
            int guard=Own(d,seat,Hull.Patrol).Id;
            d.CrewLane(guard,-direction*19500);
            for(int i=0;i<cfg.VeteranKills;i++)
                EarnGuardCredit(d,seat,patrol:guard);
            d.StageReach(guard,(map.SpanX(entry)-direction*19500,map.SpanY(entry)));
            var start=Actor(d,seat,guard).Crew;
            string name=start.Name(d.View(seat).Own);
            Require(start.Rank>0 && start.Lineage==guard && start.Credits==cfg.VeteranKills,"No veteran");
            Order(d,seat,Maneuver.Stance,guard,(int)FirePolicy.Hold);
            // Let the clock retire the veteran's earlier shots. Stage the
            // bridge crews only when their third volley will precede rain.
            int breach=cfg.WeatherTicks-2-2*cfg.Period(Hull.Heavy);
            Advance(d,breach-d.Tick);
            Require(d.Tick==breach && d.View(seat).Events.All(e=>e.Source!=guard),
                "Earlier veteran shots survived until the breach");
            int gun=d.SpanFixture(seat,Hull.Heavy,entry,-direction*6000);
            int enemy=d.SpanFixture(1-seat,Hull.Heavy,entry,direction*6000);
            var stand=CrewStand(map,entry,end);
            int fitter=d.StageCrossingActor(seat,Hull.Worker,stand.X,stand.Y);
            int load=d.SpanFixture(seat,Hull.Worker,entry,-direction*17000,0,true);
            var home=map.BridgeAnchor(entry,end);
            var goal=(home.X+direction*7500,home.Y);
            Order(d,seat,Maneuver.Escort,guard,load);
            March(d,seat,load,goal);
            Order(d,seat,Maneuver.Attack,gun,enemy);
            Order(d,1-seat,Maneuver.Breach,enemy,entry);
            Until(d,2*Duel.Rate,()=>d.View(seat).Passages[entry].Warning>0,"Bridge did not close");
            var warning=ShelterPacket(d,seat);
            Require(warning.Units.Single(c=>c.Id==load).RouteHeld==fog &&
                warning.Units.Single(c=>c.Id==guard).EscortId==load,"Private hold lost the assignment");
            Require(d.Tick==cfg.WeatherTicks-1 && warning.Units.Single(c=>c.Id==gun).Rounds==0 &&
                Actor(d,1-seat,enemy).Rounds==0 && warning.Events.Count(e=>e.Source==gun && e.Target==enemy)==3,
                "Bridge fire and covering volley did not each spend three rounds");
            d.Step();
            var rain=ShelterPacket(d,seat);
            Require(rain.Units.Any(c=>c.Id==enemy)!=fog &&
                (!fog || rain.Units.Single(c=>c.Id==gun).AttackId<0),"Rain left an illegal target");
            Order(d,seat,Maneuver.Stop,gun);
            Order(d,seat,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Advance(d,warning.Passages[entry].Warning-1);
            int node=HomeNode(warning.HomePad);
            var origin=d.CrewStepSample(load,guard);
            var closed=d.OccupiedFixtureGround;
            Require(d.Tick==329 && !closed.Open(entry) && closed.Open(backup) &&
                origin.InSight && origin.Cargo==7 && origin.Escort==load && d.HarvestSample(load).Source==node,
                "Breach, screen or origin of the paid load changed");
            var gather=new Directive(Maneuver.Gather,load,node);
            Require(!d.Apply(1-seat,gather),"An opponent could reassign the loaded worker");
            Require(d.Apply(seat,gather,out var receipt) && receipt.Stage==RidgeOrderStage.Accepted &&
                receipt.Reason==RidgeReason.None,"The lawful Gather order was rejected");
            var travel=d.OrderedNorth(load);
            if(blocked)
            {
                var held=ShelterPacket(d,seat);
                var carrier=held.Units.Single(c=>c.Id==load);
                var actual=d.HarvestSample(load);
                var now=d.CrewStepSample(load,guard);
                Require(held.HomePad==0 && held.Stock==cfg.StartAlloy && held.Delivered==0 &&
                    actual.Source==node && actual.Cargo==7 && actual.Receiver<0 && travel.Length==0 &&
                    carrier.HasOwnerFacts && carrier.State==Work.Return && !carrier.RouteHeld &&
                    (carrier.TargetX,carrier.TargetY)==(carrier.X,carrier.Y) &&
                    (now.X,now.Y,now.GX,now.GY)==(origin.X,origin.Y,origin.GX,origin.GY) &&
                    now.Escort==load && now.InSight && now.Free && d.Tick==329,
                    $"An inaccessible receiver kept a stale March, accepted payment or changed escort: {now}, cargo {actual}");
                Console.WriteLine($"PASS blocked occupied return seat {seat}, fog {fog}, accepted Gather at {d.Tick}, cargo {now.Cargo}.");
                return;
            }

            // The unoccupied patrol travels between two abutments. The
            // loaded trip starts on the surviving steel and ends at HQ.
            // Bind its alternate before stepping either actor.
            int remote=Enumerable.Range(0,closed.PublicCount).FirstOrDefault(id=>id!=entry && closed.Open(id) &&
                Duel.CrossesDeck(closed,id,origin.X,origin.Y,travel),-1);
            Require(remote>=0 && !Duel.CrossesDeck(closed,entry,origin.X,origin.Y,travel),
                $"The admitted loaded route has no usable bypass on {closed.Code}");
            CheckVeteranDeckCenter(closed,remote);
            int guardCross=0,loadCross=0,arrival=0,stalls=0,blindHolds=0;
            int speed=cfg.Speed(Hull.Worker,warning.Own);
            int budget=400000*Duel.Rate/speed;
            int WalkTicks(int actor,int velocity)
            {
                var point=d.PassageLocation(actor);
                var turns=new Stack<(int X,int Y)>(d.OrderedNorth(actor).Reverse());
                double length=RidgeStanding.RouteLength(point.X,point.Y,turns);
                return checked((int)Math.Ceiling(length*Duel.Rate/velocity));
            }
            int outbound=checked(budget+WalkTicks(load,speed)+cfg.WorksSeat);
            bool AtReceiverFace(int x,int y)
            {
                var worker=Actor(d,seat,load);
                return (worker.TargetX,worker.TargetY)==(x,y) && SupplyFace(hqSite,(x,y));
            }
            int commission=-1;
            var previous=d.CrewStepSample(load,guard);
            for(int tick=0;tick<outbound;tick++)
            {
                long priorX=(long)previous.GX-previous.X,priorY=(long)previous.GY-previous.Y;
                bool blind=previous.Cargo==7 && previous.Status==Standby.NoLane && previous.InSight &&
                    priorX*priorX+priorY*priorY<=(long)cfg.EscortGap*cfg.EscortGap &&
                    !d.VeteranScreenedStride(load,guard);
                d.Step();
                var p=d.CrewStepSample(load,guard);
                if(blind && (p.GX,p.GY)==(previous.GX,previous.GY))
                {
                    Require((p.X,p.Y)==(previous.X,previous.Y),
                        $"Carrier moved into a known blind step while its escort had no lane at tick {d.Tick}");
                    blindHolds++;
                }
                if(!((p.Cargo==7 ? p.Stock==cfg.StartAlloy : p.Cargo==0 && p.Stock==cfg.StartAlloy+7)
                    && p.Escort==load && p.Free && p.InSight))
                {
                    var physical=d.OccupiedFixtureGround;
                    var known=d.View(seat).Layout;
                    bool CarrierStep(RidgeMap ground)=>ground.FireLine(previous.GX,previous.GY,p.X,p.Y);
                    bool GuardStep(RidgeMap ground)=>ground.FireLine(p.GX,p.GY,previous.X,previous.Y);
                    bool Both(RidgeMap ground)=>ground.FireLine(p.GX,p.GY,p.X,p.Y);
                    var route=d.OrderedNorth(load);
                    throw Scenario.Assertion($"Load or screen lost on {physical.Code} seat {seat} fog={fog}, tick {d.Tick}: " +
                        $"previous {previous}, current {p}; physical rays carrier {CarrierStep(physical)}, " +
                        $"guard {GuardStep(physical)}, both {Both(physical)}; known rays carrier {CarrierStep(known)}, " +
                        $"guard {GuardStep(known)}, both {Both(known)}; main {entry} open={known.Open(entry)}, " +
                        $"detour {remote} open={known.Open(remote)}, remaining waypoints {route.Length}, next {(route.Length>0 ? route[0] : default)}",
                        "Keep the intact load or credit it once, and keep the same free escort in sight");
                }
                previous=p;
                // Congestion can legally change the receiver slot mid-trip.
                if(commission<0 && warning.Own==Side.FarShore && p.Cargo==7 &&
                    d.HarvestSample(load).Receiver==hqSite.Id && AtReceiverFace(p.X,p.Y))
                {
                    var held=d.View(seat);
                    Require(held.HomeWorks.Phase==SitePhase.Cold && held.Stock==cfg.StartAlloy &&
                        held.Delivered==0 && d.HarvestSample(load).Receiver==hqSite.Id,
                        "The uncommissioned receiving face lost or credited the load");
                    Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                    commission=d.Tick;
                }
                if(p.Cargo==0 && warning.Own==Side.FarShore)
                    Require(commission>=0 && d.Tick>=commission+cfg.WorksSeat && d.View(seat).HomeWorks.Online,
                        "A cold works accepted the delivery");
                if(p.Status==Standby.Stalled) stalls++;
                if(loadCross==0 && VeteranAtDeckCenter(d.OccupiedFixtureGround,remote,p.X,p.Y))
                    loadCross=d.Tick;
                if(guardCross==0 && VeteranAtDeckCenter(d.OccupiedFixtureGround,remote,p.GX,p.GY))
                    guardCross=d.Tick;
                long dx=p.GX-p.X,dy=p.GY-p.Y;
                if(p.Cargo==0 && dx*dx+dy*dy<=(long)cfg.EscortGap*cfg.EscortGap)
                {
                    arrival=d.Tick;
                    break;
                }
            }
            if (!(arrival>0 && guardCross>0 && loadCross>0 && stalls==0))
            {
                Console.Error.WriteLine($"Escort boundary {d.VeteranEscortTrace(load,guard,d.Tick-1)}");
                throw Scenario.Assertion($"Detour stalled {d.CrewStepSample(load,guard)}",
                    "Both actors cross, deliver and regroup without a stall");
            }
            var arrived=d.CrewStepSample(load,guard);
            Require(!d.Apply(1-seat,new Directive(Maneuver.Stop,guard)) &&
                d.CrewStepSample(load,guard)==arrived && Actor(d,seat,guard).Fire==FirePolicy.Hold,
                "A rival stopped the escort or changed its fire policy");
            Order(d,seat,Maneuver.Stop,guard);
            Order(d,seat,Maneuver.Stop,load);
            var stop=d.PassageLocation(guard);
            var stopped=Actor(d,seat,guard);
            Require(d.OrderedNorth(guard).Length==0 && d.OrderedNorth(load).Length==0 &&
                stopped.EscortId==0 && stopped.Fire==FirePolicy.Hold && stopped.Crew.Equals(start),
                "Ordinary Stop lost the veteran or silently released Hold Fire");
            Scenario.Order(d,seat,new Directive(Maneuver.Stop,guard,flags:OrderFlags.Reset));
            Require(Actor(d,seat,guard).Fire==FirePolicy.Free,"Explicit reset did not release Hold Fire");
            var repairing=d.View(seat);
            var permit=RidgeBridgePermit.Preview(repairing,entry);
            Require(!repairing.Layout.Open(entry) && !d.OccupiedFixtureGround.Open(entry),"Detour ended with open direct crossing");
            Order(d,seat,Maneuver.Engineer,fitter,entry);
            Require(d.View(seat).Stock==repairing.Stock-permit.Alloy,"Wrong repair charge");
            int travelTicks=WalkTicks(fitter,speed);
            Until(d,checked(travelTicks+2*Duel.Rate),()=>Actor(d,seat,fitter).Standby==Standby.Unsafe,
                "An occupied or contested crossing did not pause repair");
            var paused=d.View(seat);
            Require(paused.Passages[entry].Left==permit.Ticks && Actor(d,seat,fitter).PaidAlloy==permit.Alloy,
                "Work advanced or spent the held material under an occupied repair");
            var gunHere=d.PassageLocation(gun);
            var enemyHere=d.PassageLocation(enemy);
            int Leave(int who,int id)
            {
                var local=d.View(who);
                var unit=Actor(d,who,id);
                var field=local.Layout;
                int side=RidgeBridgePermit.EndOf(field,entry,unit.X,unit.Y);
                var a=field.BridgeAnchor(entry,side);
                int offset=field.Scale.Service(Hull.Heavy)+field.Scale.Service(Hull.Worker);
                var vacate=(X:a.X+(side==0?-offset:offset),Y:a.Y-offset);
                return WalkTo(who,id,vacate);
            }
            int WalkTo(int who,int actor,(int X,int Y) target)
            {
                March(d,who,actor,target);
                return WalkTicks(actor,Actor(d,who,actor).Speed);
            }
            int withdraw=Math.Max(Leave(seat,gun),Leave(1-seat,enemy));
            Until(d,checked(withdraw+permit.Ticks+2*Duel.Rate),()=>d.OccupiedFixtureGround.Open(entry),
                "Paid repair did not reopen the crossing after withdrawal");
            bool OriginalPlates(RidgeMap field)=>field.Open(entry) &&
                field.BridgeAnchor(entry,0)==map.BridgeAnchor(entry,0) &&
                field.BridgeAnchor(entry,1)==map.BridgeAnchor(entry,1);
            int repaired=d.Tick;
            Require(OriginalPlates(d.OccupiedFixtureGround) && d.View(seat).Stock==repairing.Stock-permit.Alloy,
                "The repair moved a landing or charged twice");
            Until(d,RidgeTactics.Phases*cfg.WeatherTicks,()=>d.View(seat).Layout.Open(entry),
                "The owner never observed the reopened crossing");
            var opened=ShelterPacket(d,seat);
            Require(OriginalPlates(opened.Layout) && (opened.Passages[entry].Seen ||
                opened.Passages[entry].LastSeen>=repaired) && opened.Stock==repairing.Stock-permit.Alloy,
                $"Missing repaired landing or charge at {d.Tick} (repair {repaired}, seen {opened.Passages[entry].LastSeen})");
            // Advance onto the far side, then place the rival one original
            // firing interval farther inland. Do not order opposing hulls
            // to pass through each other on the narrow deck.
            int outGun=WalkTo(seat,gun,enemyHere);
            Until(d,outGun+3*Duel.Rate,()=>At(Actor(d,seat,gun),enemyHere),"Advance gun across reopened deck");
            var rivalHere=(X:2*enemyHere.X-gunHere.X,Y:enemyHere.Y);
            int outOther=WalkTo(1-seat,enemy,rivalHere);
            Until(d,outOther+3*Duel.Rate,()=>At(Actor(d,1-seat,enemy),rivalHere),"Rival return to range on reopened deck");
            var release=ShelterPacket(d,seat);
            var final=release.Units.Single(c=>c.Crew.Lineage==guard);
            Require(final.Id==guard && final.Crew.Equals(start) && final.Crew.Name(release.Own)==name &&
                final.EscortId==0 && final.Fire==FirePolicy.Free && d.PassageLocation(guard)==stop &&
                release.Units.Single(c=>c.Id==load).Cargo==0 && release.Delivered==7,
                "Repair revived a stopped assignment, changed the crew or lost the delivery");
            int hq=Own(d,seat,Hull.Base).Id;
            Order(d,seat,Maneuver.Shelter,guard,hq);
            Until(d,60*Duel.Rate,()=>d.View(seat).Residents.Any(r=>r.Id==guard),"Garrison after detour");
            var inside=ShelterPacket(d,seat);
            Require(inside.Units.All(c=>c.Id!=guard) && inside.Residents.Single(c=>c.Id==guard && c.Host==hq).Crew.Equals(start)
                && ShelterPacket(d,1-seat).Residents.All(c=>c.Id!=guard),"Garrison duplicated or exposed crew");
            Order(d,seat,Maneuver.Evacuate,hq,guard);
            d.Step();
            var back=ShelterPacket(d,seat);
            var veteran=back.Units.Single(c=>c.Id==guard);
            var house=new RidgeSite(back.Units.Single(c=>c.Id==hq));
            Require(back.Residents.All(c=>c.Id!=guard) && veteran.Crew.Equals(start) &&
                Enumerable.Range(0,RidgeSite.ExitCount).Any(slot=>
                    RidgeConvoy.Door(house,Hull.Patrol,slot)==(veteran.X,veteran.Y)) &&
                back.Evacuated==inside.Evacuated+1 && back.Delivered==7,
                "Evacuation lost the original veteran or bypassed the physical HQ exits");
            // Send the original carrier back out. This time the gun is on
            // the far bank and the shortest legal route is the repaired span.
            CheckVeteranDeckCenter(d.OccupiedFixtureGround,entry);
            Order(d,seat,Maneuver.Resupply,load,gun);
            int packCross=0,supplied=0,paid=-1;
            int dispatch=checked(budget+WalkTicks(load,speed)+cfg.PackTicks);
            for(int i=0;i<dispatch;i++)
            {
                d.Step();
                var carrier=d.PassageLocation(load);
                if(paid<0 && Actor(d,seat,load).AmmoPack==cfg.Magazine)
                {
                    paid=d.Tick;
                    var course=d.OrderedNorth(load);
                    Require(Duel.CrossesDeck(d.OccupiedFixtureGround,entry,carrier.X,carrier.Y,course),
                        "The paid carrier was not sent across the repaired span");
                    dispatch=checked(i+budget+WalkTicks(load,speed));
                }
                if(packCross==0 && VeteranAtDeckCenter(d.OccupiedFixtureGround,entry,carrier.X,carrier.Y))
                {
                    Require(Actor(d,seat,load).AmmoPack==cfg.Magazine,
                        $"Carrier reached the repaired deck center without its paid pack at tick {d.Tick}, {carrier}");
                    packCross=d.Tick;
                }
                if(i%Duel.Rate==0 && Actor(d,seat,gun).Rounds==cfg.Magazine)
                {
                    supplied=d.Tick;
                    break;
                }
            }
            var ready=ShelterPacket(d,seat);
            Require(paid>0 && packCross>paid && supplied>packCross && ready.Stock==back.Stock-cfg.PackCost &&
                ready.Units.Single(c=>c.Id==load).AmmoPack==0,"Missing or duplicated dispatch");
            // A friendly contact can guide pursuit beyond the gun's
            // own rain-limited sight. Fork here to keep the firing positions
            // identical for the clear-weather comparison.
            var armed=ready.Units.Single(c=>c.Id==gun);
            var rival=ready.Units.Single(c=>c.Id==enemy);
            Require(armed.Fire==FirePolicy.Hold && armed.Rounds==cfg.Magazine &&
                At(armed,enemyHere) && At(rival,rivalHere),"The firing pair moved or lost its Hold order");
            if(fog)
            {
                Require(RidgeTactics.Phase(cfg,d.Tick)==1 && !RidgeTargeting.Shot(ready,armed,rival).InReach,
                    "Expected team contact outside the Heavy's rain-limited reach");
                var chase=Scenario.Fork(d.Recording!.Capture(),d.Tick,openingTerrain:authority);
                Order(chase,seat,Maneuver.Attack,gun,enemy);
                chase.Step();
                var wet=ShelterPacket(chase,seat);
                var pursuing=wet.Units.Single(c=>c.Id==gun);
                Require(pursuing.State==Work.Attack && !At(pursuing,enemyHere) &&
                    pursuing.Rounds==cfg.Magazine && wet.Stock==ready.Stock &&
                    Actor(chase,1-seat,enemy).Health==rival.Health &&
                    wet.Events.All(e=>e.Source!=gun || e.Tick!=chase.Tick),
                    "An accepted pursuit through rain fired, spent a round or failed to close");
                Until(d,RidgeTactics.Phases*cfg.WeatherTicks,()=>RidgeTactics.Phase(cfg,d.Tick)==0,
                    "The weather cycle failed to return to daylight");
            }
            var clear=ShelterPacket(d,seat);
            var still=clear.Units.Single(c=>c.Id==gun);
            var seen=clear.Units.Single(c=>c.Id==enemy);
            Require(At(still,enemyHere) && At(seen,rivalHere) && still.Fire==FirePolicy.Hold &&
                still.Rounds==cfg.Magazine && seen.Health==rival.Health &&
                RidgeTargeting.Shot(clear,still,seen).InReach,"A clear shot was not available from the original positions");
            Order(d,seat,Maneuver.Attack,gun,enemy);
            d.Step();
            var reply=ShelterPacket(d,seat);
            var hits=reply.Events.Where(e=>e.Source==gun && e.Target==enemy && e.Tick==d.Tick).ToArray();
            Require(hits.Length==1 && hits[0].Damage>0 && Actor(d,1-seat,enemy).Health==seen.Health-hits[0].Damage &&
                reply.Units.Single(c=>c.Id==gun).Rounds==cfg.Magazine-1 && reply.Stock==ready.Stock,
                "No return fire after the single paid dispatch");
            Console.WriteLine($"PASS {name} seat {seat} fog={fog}, detour cargo/guard ticks {loadCross}/{guardCross}, " +
                $"regroup {arrival}, blind holds {blindHolds}, stalls {stalls}, delivery, evacuation, " +
                $"paid deck crossing {packCross}, rearmed at {supplied}, return fire {d.Tick}.");
        }

        private static ((int X,int Y) Eye,(int X,int Y) Start,(int X,int Y) End) RainCrest(Duel d)
        {
            var map=d.OccupiedFixtureGround;
            var cfg=d.Config;
            var observer=d.View(0);
            double stride=(double)cfg.Speed(Hull.Patrol,d.View(1).Own)/Duel.Rate;
            long rain=RidgeAdvance.Observe(cfg,cfg.WeatherTicks,observer.Own,Hull.Scout,
                observer.Fit,observer.NetworkActive).Range.Limit;
            ((int X,int Y) Eye,(int X,int Y) Start,(int X,int Y) End) route=default;
            bool Fits((int X,int Y) eye,(int X,int Y) hidden,(int X,int Y) visible)
            {
                int dx=Math.Sign(visible.X-hidden.X),dy=Math.Sign(visible.Y-hidden.Y);
                int low=0,high=Math.Abs(visible.X-hidden.X)+Math.Abs(visible.Y-hidden.Y);
                (int X,int Y) At(int offset)=>(hidden.X+dx*offset,hidden.Y+dy*offset);
                bool Day((int X,int Y) p)=>d.TacticalProbeSight(0,Hull.Scout,eye,1,Hull.Patrol,p);
                // Find adjacent blocked and visible points on the occupied
                // transect, then leave margin on both sides of the first step.
                while(high-low>1)
                {
                    int mid=low+(high-low)/2;
                    if(Day(At(mid))) high=mid;
                    else low=mid;
                }
                int first=high-Math.Max(1,(int)(stride/2));
                var start=At(first);
                if(first<0 || first+Math.Ceiling(stride*cfg.RepairTicks)>Math.Abs(visible.X-hidden.X)+Math.Abs(visible.Y-hidden.Y) ||
                    map.FireLine(eye.X,eye.Y,start.X,start.Y) ||
                    !map.Visible(eye.X,eye.Y,start.X,start.Y) || !map.WoodlandSight(eye.X,eye.Y,start.X,start.Y) ||
                    !OpenGround(d,Hull.Patrol,start)) return false;
                for(int tick=1;tick<=cfg.RepairTicks;tick++)
                {
                    var p=At(first+(int)Math.Round(tick*stride));
                    long x=(long)p.X-eye.X,y=(long)p.Y-eye.Y;
                    if(x*x+y*y<=rain*rain || !Day(p) || !OpenGround(d,Hull.Patrol,p)) return false;
                }
                route=(eye,start,visible);
                return true;
            }
            int approach=2*RidgeMap.ReliefPitch;
            TacticalCrest(d,0,Hull.Scout,cfg.Sight(Hull.Scout)-RidgeMap.ReliefPitch,approach,Fits);
            return route;
        }

        private sealed record TacticalRainSample(int Speed,int Started,int Ended,int HitCount,int Lethal,int Repaired,
            int[] OwnedRepairs,string Opening,string Reports,bool HiddenInRain);

        private static (byte[] Opening,byte[] Packets,TacticalRainSample Sample) RainVolley(
            RidgeMap board,int speed,bool survive,string predicate)
        {
            var cfg=Preset((GridField("weatherTicks"),300),(GridField("rainSight"),50),
                (GridField("repairTicks"),3),(GridField("magazine"),1),(GridField("Heavy.damage"),20));
            var watch=Scenario.Watch(Side.Custodians,cfg,board,0, speed:speed);
            var d=watch.WatchFixture;
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Rain deployment");
            Require(board.SameSurvey(d.CheckpointTerrain) && board.SameDeposits(d.CheckpointTerrain),
                "Rain deployment changed the private survey or its deposits");
            var opening=d.SaveState();
            var guns=new int[2];
            var hands=new int[2];
            int shot=(cfg.Shot(Hull.Heavy,Hull.Heavy,cfg.Damage(Hull.Heavy))*(100-cfg.FrontalGuard)+50)/100;
            for(int seat=0;seat<2;seat++)
            {
                int sign=2*seat-1;
                guns[seat]=d.SpanFixture(seat,Hull.Heavy,0,sign*4000);
                hands[seat]=d.SpanFixture(seat,Hull.Worker,0,sign*5800);
                d.StageRain(guns[seat],survive?shot+1:shot);
                Order(d,seat,Maneuver.Face,guns[seat],board.SpanX(0),board.SpanY(0));
                Order(d,seat,Maneuver.Stance,guns[seat],(int)FirePolicy.ArmedOnly);
                Order(d,seat,Maneuver.Repair,hands[seat],guns[seat]);
            }
            for(int s=0;s<2;s++)
                Require(watch.Observe(s).Units.Any(c=>c.Id==hands[1-s]),"Daytime sight control");
            // An isolated scout sees the moving patrol cross a real crest's
            // sight boundary before rain reduces the scout's range.
            var route=RainCrest(d);
            d.StageCrossingActor(0,Hull.Scout,route.Eye.X,route.Eye.Y);
            int traveller=d.StageCrossingActor(1,Hull.Patrol,route.Start.X,route.Start.Y);
            March(d,1,traveller,route.End);
            Require(watch.Observe(0).Units.All(c=>c.Id!=traveller),"Crest did not screen the traveller");
            // Normal playback takes three reads. Accelerated playback can
            // cross multiple ticks in a frame, including the sight change.
            int frames=speed==10?3:1;
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,$"{predicate}/speed-{speed}");
            for(int step=0;step<frames;step++)
            {
                long perFrame=(10000000L*cfg.RepairTicks+frames*speed*Duel.Rate-1)/(frames*speed*Duel.Rate);
                watch.Advance(perFrame);
                if(step+1<frames)
                {
                    Require(watch.Observe(0).Units.Any(c=>c.Id==traveller),"Missed short shelf contact");
                    foreach(int s in new[]{0,1}) Require(watch.Display(s).Events.Length==0 &&
                        Actor(d,s,guns[s]).Rounds==1,"Early cooldown shot or repair");
                }
            }
            bool hidden=watch.Observe(0).Units.All(c=>c.Id!=traveller);
            Require(hidden,"Rain did not end shelf contact");
            var all=watch.Observe(RidgeWatch.All);
            var hits=all.Events.Where(e=>e.Damage==shot && e.Lethal!=survive).ToArray();
            int repaired=all.Events.Count(e=>e.Repaired>0);
            Require(all.Tick==cfg.WeatherTicks && hits.Length==2 && repaired==(survive?2:0),"Mutual salvo and repairs at rain");
            var ownedRepairs=new int[2];
            using var packets=new MemoryStream();
            foreach(int seat in new[]{0,1})
            {
                var report=watch.Observe(seat);
                ownedRepairs[seat]=report.Events.Count(e=>e.Repaired>0 && e.Source==hands[seat]);
                Require(report.Units.All(c=>c.Id!=hands[1-seat]) &&
                    report.Events.Count(e=>e.Damage==shot && e.Tick==all.Tick)==2 &&
                    report.Stock==cfg.StartAlloy-(survive?cfg.RepairCost:0) &&
                    ownedRepairs[seat]==(survive?1:0) &&
                    report.Events.All(e=>e.Repaired==0 || e.Source==hands[seat]),"Fog or repair double-spend");
                if(survive)
                {
                    var gun=report.Units.Single(c=>c.Id==guns[seat]);
                    Require(gun.Rounds==0 && gun.Health==1+cfg.RepairAmount && report.HonourRoll.Length==0,
                        "Lost final round, repair or surviving crew");
                }
                else Require(report.Units.All(c=>c.Id!=guns[seat]) &&
                    report.HonourRoll.Count(c=>c.Lineage==guns[seat] && c.Members==0)==1,
                    "Crew loss or resurrection on a lethal repair tick");
                packets.Write(SeatPacket(report));
            }
            var reports=packets.ToArray();
            return (opening,reports,new TacticalRainSample(watch.SpeedTenths,began,d.Tick,hits.Length,
                hits.Count(hit=>hit.Lethal),repaired,ownedRepairs,ScenarioFiles.Hash(opening),ScenarioFiles.Hash(reports),hidden));
        }
    }
}
