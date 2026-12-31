#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal bool IndustrialBuilderCanStart(int worker,RidgeSite lot,RidgeMap physical,int budget,
            (int X,int Y)? afterFirst=null)
        {
            var crew=Find(worker) ?? throw new InvalidOperationException("Missing industrial builder.");
            var from=afterFirst ?? (crew.MapX,crew.MapY);
            var chart=afterFirst.HasValue ? physical : PassagePlan(crew,crew.X,crew.Y);
            var grid=PositionCandidates();
            Span<uint> rows=stackalloc uint[grid?.Words??0];
            int radius=FaceRadius(crew.Kind,grid);
            long maxDistance=(long)crew.Speed*(budget-Config.Duration(lot.Kind))/Rate;
            double Distance((int X,int Y) a,(int X,int Y) b) => Battlefield.Length(a.X-b.X,a.Y-b.Y);
            bool Clear((int X,int Y) a,(int X,int Y) b) =>
                RidgeConvoy.Clear(chart,crew.Kind,a.X,a.Y,b.X,b.Y) &&
                RidgeConvoy.Clear(physical,crew.Kind,a.X,a.Y,b.X,b.Y);
            foreach(var stand in ConstructionFaces(chart,lot).OrderBy(p=>Distance(from,p)))
            {
                if(!OccupiedFace(crew,stand.X,stand.Y,grid,rows,radius) &&
                    Distance(from,stand)<=maxDistance)
                {
                    if(Clear(from,stand)) return true;
                    if(afterFirst.HasValue)
                    {
                        bool Via((int X,int Y) bend) => Distance(from,bend)+Distance(bend,stand)<=maxDistance &&
                            Clear(from,bend) && Clear(bend,stand);
                        if(Via((from.X,stand.Y)) || Via((stand.X,from.Y))) return true;
                    }
                }
            }
            return false;
        }

        internal (int X,int Y)? IndustrialFirstWorkFace(int worker,RidgeSite lot,RidgeMap physical,int budget)
        {
            var crew=Find(worker) ?? throw new InvalidOperationException("Missing industrial builder.");
            var chart=PassagePlan(crew,crew.X,crew.Y);
            var grid=PositionCandidates();
            Span<uint> rows=stackalloc uint[grid?.Words??0];
            int radius=FaceRadius(crew.Kind,grid);
            long maxDistance=(long)crew.Speed*(budget-Config.Duration(lot.Kind))/Rate;
            // Require an exact direct route to the first available face in
            // RouteBuilder order. The later paid construction checks the realized face.
            foreach(var stand in ConstructionFaces(chart,lot).OrderBy(p=>Distance2(crew,p.X,p.Y))
                .ThenBy(p=>p.X).ThenBy(p=>p.Y))
            {
                if(OccupiedFace(crew,stand.X,stand.Y,grid,rows,radius)) continue;
                return Distance2(crew,stand.X,stand.Y)<=maxDistance*maxDistance &&
                    RidgeConvoy.Clear(chart,crew.Kind,crew.X,crew.Y,stand.X,stand.Y) &&
                    RidgeConvoy.Clear(physical,crew.Kind,crew.X,crew.Y,stand.X,stand.Y) ? stand : null;
            }
            return null;
        }

        internal (int X,int Y)[]? IndustrialBackupRoute(int worker,RidgeSite lot,RidgeSite completed,int budget,
            out string detail)
        {
            var crew=Find(worker) ?? throw new InvalidOperationException("Missing industrial builder.");
            var chart=PassagePlan(crew,crew.X,crew.Y);
            var actual=CurrentPassages;
            var grid=PositionCandidates();
            Span<uint> rows=stackalloc uint[grid?.Words??0];
            int radius=FaceRadius(crew.Kind,grid);
            long maxDistance=(long)crew.Speed*(budget-Config.Duration(lot.Kind))/Rate;
            var from=(X:crew.MapX,Y:crew.MapY);
            int pad=Scale.Wall(crew.Kind)+Clearance;
            int left=completed.X-completed.HalfX-pad,right=completed.X+completed.HalfX+pad;
            int top=completed.Y-completed.HalfY-pad,bottom=completed.Y+completed.HalfY+pad;
            var corners=new[]{(X:left,Y:top),(X:right,Y:top),(X:right,Y:bottom),(X:left,Y:bottom)};
            detail="no open work face within the construction budget";
            bool Clear((int X,int Y) a,(int X,int Y) b) =>
                RidgeConvoy.Clear(chart,crew.Kind,a.X,a.Y,b.X,b.Y) &&
                RidgeConvoy.Clear(actual,crew.Kind,a.X,a.Y,b.X,b.Y);
            double Distance((int X,int Y) a,(int X,int Y) b) => Battlefield.Length(a.X-b.X,a.Y-b.Y);
            foreach(var stand in ConstructionFaces(chart,lot).OrderBy(p=>Distance2(crew,p.X,p.Y))
                .ThenBy(p=>p.X).ThenBy(p=>p.Y))
            {
                if(OccupiedFace(crew,stand.X,stand.Y,grid,rows,radius) ||
                    Distance2(crew,stand.X,stand.Y)>maxDistance*maxDistance) continue;
                detail=$"work face {stand}: no short clear approach around depot {completed.Id}";
                if(Clear(from,stand)) return new[]{stand};
                foreach(var bend in corners.Append((from.X,stand.Y)).Append((stand.X,from.Y)))
                {
                    if(Distance(from,bend)+Distance(bend,stand)<=maxDistance && Clear(from,bend) && Clear(bend,stand))
                        return new[]{bend,stand};
                }
                for(int i=0;i<corners.Length;i++)
                foreach(int side in new[]{-1,1})
                {
                    var a=corners[i];
                    var b=corners[(i+side+corners.Length)%corners.Length];
                    if(Distance(from,a)+Distance(a,b)+Distance(b,stand)<=maxDistance &&
                        Clear(from,a) && Clear(a,b) && Clear(b,stand)) return new[]{a,b,stand};
                }
            }
            return null;
        }

        internal (int X,int Y) IndustrialSurveyStand(int worker,int node,Hull? collector=null) =>
            TryIndustrialSurveyStand(worker,node,collector) ??
            throw new InvalidOperationException($"No legal close observer for industrial deposit {node} on {CurrentPassages.Code}.");

        internal (int X,int Y)? TryIndustrialSurveyStand(int worker,int node,Hull? collector)
        {
            var unit=Find(worker) ?? throw new InvalidOperationException("Missing industrial survey worker.");
            var roads=CurrentPassages;
            var ore=roads.Site(node);
            int reach=DuelView.SeamSurveyRange(roads,Config,node);
            var size=roads.Scale.DryOre(ore.Type);
            var field=new RidgeSite(node,unit.Seat,Hull.Worker,ore.X,ore.Y,size.HalfX,size.HalfY,scale:roads.Scale);
            bool PreservesApproach((int X,int Y) p)
            {
                if(collector is not Hull kind) return true;
                int gap=roads.Scale.Gap(kind,Hull.Worker);
                return Enumerable.Range(0,kind==Hull.Sifter ? 4 : RidgeSite.Faces).Any(face=>
                {
                    var q=RidgeConvoy.Door(field,kind,face);
                    long dx=(long)p.X-q.X,dy=(long)p.Y-q.Y;
                    return dx*dx+dy*dy>=(long)gap*gap && RidgeConvoy.Fits(roads,kind,q.X,q.Y) && roads.Visible(q.X,q.Y,ore.X,ore.Y);
                });
            }
            bool Visible((int X,int Y) p) => RidgeOpen(unit,p.X,p.Y) &&
                GroundLine(roads,new SensorOrigin(p.X,p.Y,FieldSensor(unit)),ore.X,ore.Y,reach,out _) && PreservesApproach(p);

            var berths=Enumerable.Range(0,SlotCount).OrderBy(face=>Math.Abs(face-SlotCount/2));
            foreach(int face in berths)
            {
                var stand=roads.PickupAt(node,face);
                if(Visible(stand)) return stand;
            }
            int inner=roads.Scale.Wall(Hull.Worker)+Math.Max(size.HalfX,size.HalfY);
            for(int ring=0;ring<=3;ring++)
            for(int bearing=0;bearing<16;bearing++)
            {
                int radius=inner+(reach-inner)*ring/3;
                double angle=bearing*Math.PI/8;
                var stand=(ore.X+(int)Math.Round(radius*Math.Cos(angle)),ore.Y+(int)Math.Round(radius*Math.Sin(angle)));
                if(Visible(stand)) return stand;
            }
            return null;
        }

        internal bool IndustrialMineSight(int worker,int node,(int X,int Y) position)
        {
            var unit=Find(worker) ?? throw new InvalidOperationException("Missing mine survey worker.");
            var map=CurrentPassages;
            var ore=map.Site(node);
            int reach=DuelView.SeamSurveyRange(map,Config,node);
            var eye=new SensorOrigin(position.X,position.Y,FieldSensor(unit));
            return RidgeOpen(unit,position.X,position.Y) && GroundLine(map,eye,ore.X,ore.Y,int.MaxValue,out _) &&
                !GroundLine(map,eye,ore.X,ore.Y,reach,out _);
        }

        internal bool IndustrialMineReturn(int worker,int home,int node,int face,int budget)
        {
            var crew=Find(worker) ?? throw new InvalidOperationException("Missing industrial mine worker.");
            var physical=CurrentPassages;
            var pickup=physical.PickupAt(node,face);
            var destination=Find(home) ?? throw new InvalidOperationException("Missing industrial mine receiver.");
            var hq=SiteOf(destination);
            double dx=Math.Max(0,Math.Abs(pickup.X-hq.X)-hq.HalfX-RidgeSite.Access);
            double dy=Math.Max(0,Math.Abs(pickup.Y-hq.Y)-hq.HalfY-RidgeSite.Access);
            if(Battlefield.Length(dx,dy)*Rate/crew.Speed>budget) return false;
            if(!TryReceiver(crew,node,face,pickup.X,pickup.Y,out int receiver,out var door,out var path,out double length,
                ReceiverSearch.Loaded) || receiver!=home || path==null ||
                Math.Ceiling(length*Rate/crew.Speed)+path.Count>budget) return false;
            var from=pickup;
            foreach(var to in path)
            {
                if(!RidgeConvoy.Clear(physical,Hull.Worker,from.X,from.Y,to.X,to.Y)) return false;
                from=to;
            }
            return from==door;
        }

        internal RidgeMap IndustrialOccupiedTerrain => CurrentPassages;

        internal string IndustrialReceiverState(int carrier,int expected)
        {
            var unit=Find(carrier) ?? throw new InvalidOperationException("Missing loaded industrial carrier.");
            var receiver=Find(expected) ?? throw new InvalidOperationException("Missing surviving industrial receiver.");
            var blocking=Conflict(unit,unit.X,unit.Y,false);
            var map=CurrentPassages;
            var door=(uint)unit.Slot>=RidgeSite.Faces ? ((int X,int Y)?)null : RidgeConvoy.Door(SiteOf(receiver),unit.Kind,unit.Slot);
            var doorBlock=door is { } target ? Conflict(unit,target.X,target.Y,false) : null;
            int heading=TravelHeading(unit),needed=RidgeConvoy.Bearing(receiver.X-unit.X,receiver.Y-unit.Y);
            string ActorAt(Unit? actor)=>actor==null ? "none" : $"{actor.Id}/{actor.Seat}/{actor.Kind} at {(actor.MapX,actor.MapY)}";
            return $"carrier {carrier} {unit.State}/{unit.Standby} at {(unit.MapX,unit.MapY)}, target {(unit.TargetX,unit.TargetY)}, " +
                $"heading {heading} needs {needed}, cargo {unit.Cargo}, remaining legs {unit.Path?.Count ?? 0}, stalled {unit.Stalled}, " +
                $"receiver {unit.Receiver} expected {ActorAt(receiver)}, slot {unit.Slot}, door {door}, " +
                $"terrain turn={map.TurnClear(unit.Kind,unit.X,unit.Y,unit.X,unit.Y)}, pose blocker {ActorAt(blocking)}, door blocker {ActorAt(doorBlock)}";
        }

        internal void CheckIndustrialChuteRetry(int carrier,int source,bool exhausted)
        {
            var mover=Find(carrier) ?? throw new InvalidOperationException("Missing loaded retry witness.");
            var rig=Find(source) ?? throw new InvalidOperationException("Missing Sifter retry witness.");
            var site=SiteOf(rig);
            var board=PassagePlan(mover,mover.X,mover.Y);
            int heading=TravelHeading(mover);
            int cargo=mover.Cargo,receiver=mover.Receiver;
            if(!mover.Returning || cargo<=0 || receiver<=0 ||
                !RidgeActions.InsideChute(board,site,mover.X,mover.Y) ||
                (exhausted ? rig.Detail.Partner!=0 || mover.Detail.Partner!=0 : mover.Detail.Partner!=rig.Id))
                throw new InvalidOperationException($"Missing occupied rear retry witness, exhausted={exhausted}.");

            var retry=PlanDetour(mover,mover.X,mover.Y,false,Tick,out bool rejoined,departure:null);
            if(rejoined || retry is not {Count:>0} || retry.Last()!=(mover.TargetX,mover.TargetY))
                throw new InvalidOperationException("Rear retry did not find the assigned receiver through the real traffic planner.");
            var first=retry.Peek();
            if(RidgeActions.InsideChute(board,site,first.X,first.Y) ||
                !RidgeHeading.SameAxis(RidgeConvoy.Bearing(first.X-mover.X,first.Y-mover.Y),heading))
                throw new InvalidOperationException("Rear retry pivoted before leaving the Sifter.");

            int radius=Scale.Gap(Hull.Thimble,Hull.Worker)+2;
            var held=new List<(int L,int T,int R,int B)>{(first.X-radius,first.Y-radius,first.X+radius,first.Y+radius)};
            if(RidgeActions.FromChute(this,board,site,mover.X,mover.Y,heading,mover.TargetX,mover.TargetY,held)!=null ||
                mover.Cargo!=cargo || mover.Receiver!=receiver)
                throw new InvalidOperationException("Occupied rear route accepted a pivot or changed the loaded return.");
        }

        // Constrain a field to its final loads without changing its location,
        // extraction quotes or ledger. Stage an exposed one-hit target and a
        // firing position, then require an actual ordered lethal volley.
        internal void HarvestRemainder(int node,int raw)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            HarvestRemainderSemanticCore(node, raw);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.HarvestRemainderPreparation(tick, cursor, sha, node, raw));
        }

        private void HarvestRemainderSemanticCore(int node,int raw)
        {
            using var edit = new Scenario.Edit(this);
            int amount=InitialDeposit(layout,Config,node,SeatCount);
            if((uint)raw>amount) throw new ArgumentOutOfRangeException(nameof(raw));
            mined[node]=amount-raw;
            RefreshSeams();
        }

        // Preflight the whole withdrawal on the occupied field before
        // staging a gun. Recheck the surviving seat's actual knowledge
        // after the shot, then retreat with an ordinary movement order.
        private static (int X,int Y,int Range) HarvestRetreat(
            RidgeMap roads,int x,int y,int reach,(int X,int Y)[]? protectedTrip=null)
        {
            bool BeyondTrip(int tx,int ty)
            {
                if(protectedTrip==null) return true;
                int envelope=reach+RidgeBody.Bound(Hull.Heavy,roads.Scale);
                for(int i=1;i<protectedTrip.Length;i++)
                {
                    var from=protectedTrip[i-1];
                    var to=protectedTrip[i];
                    double dx=to.X-from.X,dy=to.Y-from.Y;
                    double f=Math.Clamp(((tx-from.X)*dx+(ty-from.Y)*dy)/Math.Max(1,dx*dx+dy*dy),0,1);
                    double ax=tx-(from.X+f*dx),ay=ty-(from.Y+f*dy);
                    if(ax*ax+ay*ay<=(long)envelope*envelope) return false;
                }
                return true;
            }
            foreach(int range in new[]{4*reach,3*reach,2*reach})
            for(int j=0;j<32;j++)
            {
                int tx=x+(int)Math.Round(range*Math.Cos(j*Math.PI/16));
                int ty=y+(int)Math.Round(range*Math.Sin(j*Math.PI/16));
                if(BeyondTrip(tx,ty) && RidgeConvoy.Fits(roads,Hull.Heavy,tx,ty) &&
                    RidgeConvoy.Clear(roads,Hull.Heavy,x,y,tx,ty)) return (tx,ty,range);
            }
            return default;
        }

        internal (int Gun,int X,int Y,int Range) HarvestRaid(int id,int retreat,(int X,int Y)[]? protectedTrip=null)
        {
            using var edit = new Scenario.Edit(this);
            var target=Find(id)!;
            int rival=1-target.Seat,tx=Round(target.X),ty=Round(target.Y);
            var gun=new Unit(-1,rival,Hull.Heavy,tx,ty,sides[rival]);
            for(int i=0;i<32;i++)
            {
                int x=tx+Round(11200*Math.Cos(i*Math.PI/16)),y=ty+Round(11200*Math.Sin(i*Math.PI/16));
                bool Exposed(int px,int py)
                {
                    var hit=RidgeBody.From(target.Kind,px,py,target.Heading,target.FaceX,target.FaceY,
                        sides[target.Seat],Scale).Nearest(x,y);
                    return CurrentPassages.FireLine(x,y,hit.X,hit.Y);
                }
                if(!RidgeOpen(gun,x,y) || !Exposed(tx,ty) || target.Returning && !Exposed(target.TargetX,target.TargetY))
                    continue;
                var exit=retreat>0 ? HarvestRetreat(CurrentPassages,x,y,retreat,protectedTrip) : default;
                if(retreat>0 && exit.Range==0) continue;
                target.Health=1;
                return (RidgeAdd(rival,Hull.Heavy,(x,y)).Id,exit.X,exit.Y,exit.Range);
            }
            throw new InvalidOperationException($"No open firing position against {id}");
        }
        // Sample production counters during long travel without publishing a seat report each tick.
        internal int HarvestCredits(int id)=>CrewStatus(Find(id)!).Credits;
        internal bool HarvestArrival(int id)
        {
            var u=Find(id)!;
            double step=(double)u.Speed/Rate;
            return u.Path?.Count==1 && Distance2(u,u.DeliveryX,u.DeliveryY)<=step*step;
        }
        // A visible shell can strike the near side of the hull. Keep the
        // actual centre for this assertion through removal of the casualty.
        internal Func<bool> HarvestAtDoor(int id)
        {
            var u=Find(id)!;
            int x=u.DeliveryX,y=u.DeliveryY;
            return ()=>u.Health<=0 && Distance2(u,x,y)<=1;
        }
        internal (int Cargo,int Source,int Receiver,int WorkTicks,int Left,int Face) HarvestSample(int id)
        {
            var u=Find(id)!;
            return (u.Cargo,u.LoadNode,u.Receiver,u.WorkTicks,u.Detail.Left,u.Slot);
        }
    }

    public static partial class DuelChecks
    {
        private const int IndustrialConstructionBudget=1800;
        private const int IndustrialMineReturnBudget=1800;

        public static void IndustrialHarvest()
        {
            foreach(var family in IndustrialHarvestFamilies()) family.Test();
        }

        internal static IEnumerable<Checks.Family> IndustrialHarvestFamilies()
        {
            yield return Checks.Family.Probe(IndustrialMineWorker,"mine-worker");
            foreach(string id in IndustrialCollectorSituations)
                yield return Checks.Family.Probe(()=>HarvestBank(id),id);
            yield return Checks.Family.Probe(()=>RunIndustrialLate(rare:false),"industrial-standing-thimble");
            yield return Checks.Family.Probe(()=>RunIndustrialLate(rare:true),"industrial-lethal-arrival");
            yield return Checks.Family.Probe(()=>RunIndustrialLate(rare:false,seat:1),"industrial-east-standing-thimble");
            yield return Checks.Family.Probe(()=>RunIndustrialLate(rare:true,seat:1),"industrial-east-lethal-arrival");
        }

        private static RidgeConfig IndustrialHarvestRules() =>
            Preset((GridField("startAlloy"),1600),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0),(GridField("worksEnabled"),0),
                (GridField("gatherTicks"),15),(GridField("alloyRecovery"),125),(GridField("rareRecovery"),125));

        internal sealed record IndustrialMineWorkerInputs(int Worker,int Receiver,int Node,int Face,int X,int Y);

        private static readonly (int Seed,bool Compact)[] IndustrialMineSurveys =
        {
            (671,false),(671,true),(615,true),(615,false),(IndustrialSeed,true),(IndustrialSeed,false)
        };

        internal static (Duel Game,IndustrialMineWorkerInputs Inputs) AuthorIndustrialMineWorker()
        {
            var cfg=IndustrialHarvestRules();
            var failures=new List<string>();
            foreach(var (seed,compact) in IndustrialMineSurveys)
            {
                if(!RidgeMap.TryRollBoard(seed,compact,cfg.CoverCount,null,out var survey))
                {
                    failures.Add($"seed {seed}, compact {compact}: unavailable survey");
                    continue;
                }
                var map=Scenario.Situation.Proposals(survey);
                var found=AuthorIndustrialMineOn(map,cfg,out string evaluated);
                if(found.HasValue) return found.Value;
                failures.Add(evaluated);
            }
            throw new InvalidOperationException($"No legal distant mine sight line and bounded loaded return: {string.Join("; ",failures)}");
        }

        private static (Duel Game,IndustrialMineWorkerInputs Inputs)? AuthorIndustrialMineOn(RidgeMap map,RidgeConfig cfg,
            out string evaluated)
        {
            Duel Open(int draw)=>new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,survey:map,deployments:draw);
            void ReadyBoth(Duel match)
            {
                bool west=match.Apply(0,Ready),east=match.Apply(1,Ready);
                Require(west && east && match.AllActiveSeatsReady,
                    $"{map.Code} mine-worker commitment failed: seats accepted {west}/{east}, plans {match.View(0).Plan}/{match.View(1).Plan}, conflict {match.View(0).DeploymentConflict}");
            }
            var mines=Enumerable.Range(0,map.DrySites).Where(node=>IndustrialMineNode(map,cfg,node)).ToArray();
            evaluated=$"{map.Code}: no active inland alloy";
            if(mines.Length==0) return null;
            double Distance(int x,int y,int node)
            {
                var ore=map.Site(node);
                return Battlefield.Length(x-ore.X,y-ore.Y);
            }
            int baseline=SupplyDraw(map);
            var draws=Enumerable.Range(0,map.PairedDrawCount).OrderBy(draw=>draw==baseline ? 0 : 1)
                .ThenBy(draw=>
                {
                    var hq=map.Pad(map.PairedHomes(draw).First);
                    return mines.Min(node=>Distance(hq.X,hq.Y,node));
                }).DistinctBy(draw=>map.PairedHomes(draw).First);
            var checkedHomes=new HashSet<(int X,int Y,int Heading)>();
            foreach(int draw in draws)
            {
                Duel probe;
                try { probe=Open(draw); }
                catch(ArgumentException error) when(RidgeMap.IsUnavailable(error)) { continue; }
                ReadyBoth(probe);
                var occupied=probe.ResourceFixtureMap;
                var start=probe.View(0);
                int worker=Own(probe,0,Hull.Worker).Id;
                var hq=Own(probe,0,Hull.Base);
                if(!checkedHomes.Add((hq.X,hq.Y,hq.Heading))) continue;
                foreach(int node in mines.OrderBy(node=>node==Mine(0) ? 0 : 1).ThenBy(node=>Distance(hq.X,hq.Y,node)))
                {
                    if(start.Observed(node)) continue;
                    var mine=occupied.Site(node);
                    int near=start.SeamSurveyRange(node);
                    int range=near+(cfg.Sight(Hull.Worker)-near)/2;
                    Require(range>near,"Worker cannot distinguish a sighting from a close survey");
                    var posts=from face in Enumerable.Range(0,SlotCount)
                        where probe.IndustrialMineReturn(worker,hq.Id,node,face,IndustrialMineReturnBudget)
                        let goal=occupied.PickupAt(node,face)
                        from p in new[]{(X:mine.X+range,Y:mine.Y),(X:mine.X-range,Y:mine.Y),
                                       (X:mine.X,Y:mine.Y+range),(X:mine.X,Y:mine.Y-range)}
                        where probe.IndustrialMineSight(worker,node,p) && RidgeConvoy.Clear(occupied,Hull.Worker,p.X,p.Y,goal.X,goal.Y)
                        select new IndustrialMineWorkerInputs(worker,hq.Id,node,face,p.X,p.Y);
                    var inputs=posts.FirstOrDefault();
                    if(inputs==null) continue;
                    var d=Open(draw);
                    _=Scenario.Record(d);
                    ReadyBoth(d);
                    d.StageReach(worker,(inputs.X,inputs.Y));
                    d.Step();
                    if(AtIndustrialMineWorkerCut(d,inputs)) return (d,inputs);
                    d.Recording!.Dispose();
                }
            }
            evaluated=$"{map.Code}: {checkedHomes.Count} occupied homes, {mines.Length} active inland alloys";
            return null;
        }

        private static bool IndustrialMineNode(RidgeMap map,RidgeConfig rules,int node) => (uint)node<map.DrySites &&
            !map.CoastNode(node) && map.Active(rules,node) && map.DepositClass(node).Type is 1 or 3;

        internal static bool AtIndustrialMineWorkerCut(Duel d,IndustrialMineWorkerInputs inputs)
        {
            if(d.Tick!=1 || !IndustrialMineSurveys.Any(s=>s.Seed==d.SourceSeed) || !d.StagedSource || !d.AllActiveSeatsReady || d.Solo ||
                !d.Participants.Paired || d.ActiveMask!=d.Participants.All || d.Winner!=RidgeOutcome.Playing ||
                !d.Config.Equals(IndustrialHarvestRules()) || !IndustrialMineNode(d.ResourceFixtureMap,d.Config,inputs.Node) ||
                (uint)inputs.Face>=SlotCount)
                return false;
            var view=d.View(0);
            if(view.ReportedContact(inputs.Worker) is not Contact worker || worker.Kind!=Hull.Worker || worker.Seat!=0 ||
                !At(worker,(inputs.X,inputs.Y)) || worker.Cargo!=0 || worker.WorkTicks!=0 ||
                view.ReportedContact(inputs.Receiver) is not Contact receiver || receiver.Kind!=Hull.Base || receiver.Seat!=0 ||
                !view.Layout.TrySite(inputs.Node,out var seen) || seen!=d.ResourceFixtureMap.Site(inputs.Node) ||
                view.SurveyTick(inputs.Node)>=0 || view.Remaining[inputs.Node]>=0 || view.Delivered!=0 ||
                view.Stock!=d.Config.StartAlloy || !view.TryProspect(inputs.Node,out _)) return false;
            var goal=view.Layout.PickupAt(inputs.Node,inputs.Face);
            return d.IndustrialMineSight(inputs.Worker,inputs.Node,(inputs.X,inputs.Y)) &&
                RidgeConvoy.Clear(view.Layout,Hull.Worker,inputs.X,inputs.Y,goal.X,goal.Y) &&
                d.IndustrialMineReturn(inputs.Worker,inputs.Receiver,inputs.Node,inputs.Face,IndustrialMineReturnBudget);
        }

        internal static void VerifyIndustrialMineWorkerHistory(Duel d,RecordedMatch prefix)
        {
            Require(!prefix.StagedAtStart && prefix.Staged && prefix.Seed==d.SourceSeed &&
                prefix.StartTick==0 && prefix.EndTick==d.Tick && prefix.InputCount==3,
                "Mine-worker cut lost its occupied start or staged sight line");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var commitment=prefix.Input(seat);
                Require(commitment.Seat==seat && commitment.Tick==0 && commitment.Origin==InputOrigin.Player &&
                    commitment.Accepted && commitment.Order.Same(Ready),"Missing mine-worker player commitment");
            }
            var stage=prefix.Input(2);
            Require(stage.Seat==-1 && stage.Tick==0 && stage.Origin==InputOrigin.Fixture && stage.Accepted,
                "Missing mine-worker sight-line fixture");
        }

        private static void IndustrialMineWorker()
        {
            var (d,inputs)=Scenario.Situation.Load<IndustrialMineWorkerInputs>("industrial-mine-worker");
            var map=d.ResourceFixtureMap;
            var cfg=d.Config;
            int worker=inputs.Worker,node=inputs.Node;
            var mine=map.Site(node);
            var start=d.View(0);
            var packet=SeatPacket(start);
            Require(start.SurveyTick(node)<0 && start.Remaining[node]<0 && start.TryProspect(node,out _) &&
                !d.Apply(0,new Directive(Maneuver.Gather,worker,node)) && SeatPacket(d.View(0)).SequenceEqual(packet),
                $"An unmeasured deposit authorized extraction or changed the worker's orders on {map.Code}");
            var origin=Actor(d,0,worker);
            int stock=start.Stock;
            var receiver=Actor(d,0,inputs.Receiver);
            Require(start.KnownSeam(node) && start.Layout.TrySite(node,out var seen) && seen==mine,
                "Expected the worker to identify the deposit without measuring it");
            March(d,0,worker,start.Layout.PickupAt(node,inputs.Face));
            Until(d,1800,()=>d.View(0).Observed(node),"No close observation on the walk to the mine");
            var report=d.View(0);
            Require(report.SurveyTick(node)==d.Tick && report.Remaining[node]>0 &&
                RidgeStanding.SupplyReason(report,node).Length==0,"Inland mine never surveyed");
            Order(d,0,Maneuver.Gather,worker,node);
            Until(d,1800,()=>d.HarvestSample(worker).WorkTicks>0,"Worker did not reach the mine");
            var c=Actor(d,0,worker);
            Require(!At(c,(origin.X,origin.Y)) && At(c,report.Layout.PickupAt(node,d.HarvestSample(worker).Face)) &&
                c.WorkTicks==cfg.GatherTicks-1 && c.Cargo==0 && d.View(0).Stock==stock,"Mine work location or payment");
            Until(d,cfg.GatherTicks,()=>d.HarvestSample(worker).Cargo>0,"Worker could not extract ore");
            int load=Actor(d,0,worker).Cargo;
            var returnTrip=Actor(d,0,worker);
            Require(d.View(0).Stock==stock && d.HarvestSample(worker).Receiver==receiver.Id &&
                SupplyFace(receiver,(returnTrip.TargetX,returnTrip.TargetY)),"Mine pickup paid early or misdirected");
            try { Until(d,IndustrialMineReturnBudget,()=>d.HarvestSample(worker).Cargo==0,"Worker could not return from the mine"); }
            catch(InvalidOperationException error) when(ReferenceEquals(error.Data["Match"],d))
            {
                throw Scenario.Timeout(d,$"mine delivery; {d.IndustrialReceiverState(worker,receiver.Id)}");
            }
            int credit=load*125/100;
            var paid=Actor(d,0,worker);
            Require(SupplyFace(receiver,(paid.X,paid.Y)) && d.View(0).Delivered==credit &&
                d.View(0).Stock==stock+credit,"Mine delivery location or amount");
            Console.WriteLine($"PASS mine worker {worker} loaded {load} credited {credit} at {d.Tick}");
        }

        // A fresh controller chooses from its own view before the final-load
        // fixture below. Competing workers must not deplete that tiny staged
        // remainder before the industrial hull reaches its first work face.
        private static void CollectorChoice(Duel ai,int rig)
        {
            Until(ai,ai.Config.ThinkTicks,()=>ai.Config.PlanDue(ai.Tick),"Collector planning");
            var v=ai.View(0);
            var idle=Actor(ai,0,rig);
            ai.Think(0);
            var sent=Actor(ai,0,rig);
            int node=sent.NodeId;
            Require(sent.State==Work.Gather && node>=0 && v.Remaining[node]>0 &&
                !IsRare(v.Layout.Site(node).Type) && RidgeActions.HarvestAccess(v,idle,node),
                $"No authorized {sent.Kind} deposit selected");
            Console.WriteLine($"AI choice {sent.Kind} #{node} t={ai.Tick}");
            Until(ai,2400,()=>ai.HarvestSample(rig).Cargo>0,$"AI {sent.Kind} did not extract from {node}");
            Require(ai.HarvestSample(rig).Source==node && !At(Actor(ai,0,rig),(idle.X,idle.Y)),
                "AI collector credited the wrong source");
            Console.WriteLine($"PASS fresh {sent.Kind} gathered at {node} t={ai.Tick}");
        }

        private static void ObserveIndustrialOre(Duel game,int seat,int worker,int node,Hull? collector,bool current=false)
        {
            var view=game.View(seat);
            if(view.Observed(node) || !current && !view.Layout.CoastNode(node) && view.SurveyTick(node)>=0) return;
            var stand=game.IndustrialSurveyStand(worker,node,collector);
            game.StageReach(worker,stand);
            game.Step();
            var seen=game.View(seat);
            Require(seen.Observed(node) && seen.Remaining[node]>=0,
                $"Expected a current sighting of deposit {node} for seat {seat} at {stand} on tick {game.Tick}");
        }

        private static void CollectorRefusals(string situation,RecordedMatch cut,RidgeMap ground,int worker,int rig,int alloy)
        {
            var d=Scenario.Fork(cut,cut.EndTick,openingTerrain:ground);
            Scenario.Situation.CompareBranch(situation,d,"collector-refusals");
            using var timing=Scenario.TimedGameplay(d,"collector-refusals");
            var v=d.View(0);
            var mover=Actor(d,0,rig);
            // Select by the obstacle itself, independently of Fits and
            // the collector's planner. A coast row has no guaranteed forest.
            // Select the hidden obstacle from the occupied test fixture.
            // Every refusal and the eventual discovery use the player's view.
            var map=d.ResourceFixtureMap;
            int radius=map.Scale.Wall(mover.Kind);
            (int X,int Y) Door(int id,int face)
            {
                var ore=map.Site(id);
                var size=map.Scale.DryOre(ore.Type);
                var box=new RidgeSite(id,0,Hull.Worker,ore.X,ore.Y,size.HalfX,size.HalfY,scale:map.Scale);
                return RidgeConvoy.Door(box,mover.Kind,face);
            }
            int node=-1;
            (int X,int Y) sight=default;
            foreach(int id in Enumerable.Range(0,map.DrySites))
            {
                if(!map.CoastNode(id) || !map.Active(v.Config,id) || v.KnownSeam(id)) continue;
                var target=map.Site(id);
                int reach=v.SeamSurveyRange(id);
                bool Clear((int X,int Y) p)
                {
                    long dx=p.X-target.X,dy=p.Y-target.Y;
                    return dx*dx+dy*dy<=(long)reach*reach && d.OpenForStage(worker,p.X,p.Y) &&
                        map.FireLine(p.X,p.Y,target.X,target.Y);
                }
                var stand=Enumerable.Range(0,SlotCount).Select(k=>map.PickupAt(id,k)).FirstOrDefault(Clear);
                if(stand==default) continue;
                bool Wooded(int face)
                {
                    var q=Door(id,face);
                    return map.SupportsTravel(mover.Kind,q.X,q.Y,q.X,q.Y) &&
                        !map.TimberBoxClear(q.X,q.Y,radius,radius);
                }
                if(!Enumerable.Range(0,RidgeSite.Faces).All(Wooded)) continue;
                (node,sight)=(id,stand);
                break;
            }
            Require(node>=0,$"{map.Code} missing an observable shore with timber on every collector face");
            void Denied(int id,string reason)
            {
                var report=d.View(0);
                string offer=RidgeActions.HarvestReason(report,mover,id);
                Require(offer==reason && !d.Apply(0,new Directive(Maneuver.Gather,rig,id),out var receipt) &&
                    receipt.Stage==RidgeOrderStage.Refused && receipt.Reason==RidgeReason.Unavailable &&
                    receipt.Unit==rig && receipt.Ticket==0 && receipt.Alloy==0 && receipt.Rare==0 &&
                    SeatPacket(report).SequenceEqual(SeatPacket(d.View(0))),
                    $"Deposit {id} changed owner state or gave the wrong refusal '{offer}'");
            }
            // Root flares on this shore block every turning face. The owner
            // cannot learn that from a quote until a worker has seen the seam.
            Require(!v.Observed(node) && !v.KnownSeam(node) && !v.Layout.TrySite(node,out _) &&
                v.Remaining[node]==-1,"Unexpected coastal sight");
            Denied(node,"Bring this deposit into sight.");
            d.StageReach(worker,sight);
            d.Step();
            v=d.View(0);
            Require(v.Observed(node) && v.Remaining[node]>0 && v.Layout.Site(node)==map.Site(node),
                $"Worker did not expose wooded shore {node} from {sight}, remaining {v.Remaining[node]}");
            for(int i=0;i<RidgeSite.Faces;i++)
            {
                var q=Door(node,i);
                Require(!RidgeConvoy.Fits(v.Layout,mover.Kind,q.X,q.Y),
                    $"Missing timber obstruction at face {i} of deposit {node}");
            }
            Denied(node,"No open approach for this collector.");
            // This second control isolates traffic. A coastal alloy needs
            // a current reading, which the timber witness just left behind.
            ObserveIndustrialOre(d,0,worker,alloy,mover.Kind,current:true);
            mover=Actor(d,0,rig);
            var open=d.View(0);
            string eligibility=RidgeStanding.SupplyReason(open,alloy);
            string approach=RidgeActions.HarvestReason(open,mover,alloy);
            Require(eligibility=="" && approach=="",
                $"Alloy {alloy} must have a legal opening before occupying its stands: observed={open.Observed(alloy)}, survey='{eligibility}', approach='{approach}'");
            // Park a real worker inside each offered turning envelope.
            // The exact destination can overlap the idle collector itself,
            // which the collector's own route quote correctly excludes.
            bool Occupy(int x,int y)
            {
                int gap=map.Scale.Gap(mover.Kind,Hull.Worker);
                foreach(int distance in new[]{0,gap/2,gap-1})
                for(int angle=0;angle<(distance==0?1:16);angle++)
                {
                    int px=x+(int)Math.Round(distance*Math.Cos(Math.PI*angle/8));
                    int py=y+(int)Math.Round(distance*Math.Sin(Math.PI*angle/8));
                    if(!d.OpenProjectStand(Hull.Worker,px,py)) continue;
                    d.StageScaleActor(0,Hull.Worker,(px,py));
                    return new RidgeHarvestFacts(d.View(0),alloy).Taken(mover,null,x,y);
                }
                return false;
            }
            int occupied=0;
            while(RidgeActions.HarvestQuote(new RidgeHarvestFacts(d.View(0),alloy),mover,alloy,out var leg)=="")
                Require(++occupied<=RidgeSite.Faces && Occupy(leg.X,leg.Y),
                    $"Cannot occupy offered turn {(leg.X,leg.Y)} with collector at {(mover.X,mover.Y)}");
            Require(occupied>0,"Inland mine was already blocked");
            Denied(alloy,"No open approach for this collector.");
            Console.WriteLine($"PASS timber {node} and {occupied} occupied mine stands");
        }

        private enum CollectorRun { Sluice, Sifter, BlockedSifter }

        internal static readonly string[] IndustrialCollectorSituations =
        {
            "industrial-west-sluice", "industrial-west-blocked-sifter", "industrial-west-sifter",
            "industrial-east-sluice", "industrial-east-sifter"
        };

        private static (int Seed,int Seat,CollectorRun Run) IndustrialCollector(string id) => id switch
        {
            "industrial-west-sluice" => (671,0,CollectorRun.Sluice),
            "industrial-west-blocked-sifter" => (671,0,CollectorRun.BlockedSifter),
            "industrial-west-sifter" => (615,0,CollectorRun.Sifter),
            "industrial-east-sluice" => (IndustrialSeed,1,CollectorRun.Sluice),
            "industrial-east-sifter" => (IndustrialSeed,1,CollectorRun.Sifter),
            _ => throw new ArgumentOutOfRangeException(nameof(id))
        };

        internal sealed record IndustrialCollectorInputs(int Tick,int Worker,int Depot,int Backup,int Rig,int Alloy,int Rare);

        private const int IndustrialSifterFaces=4;

        private static RidgeSite IndustrialField(RidgeMap map,int seat,int node,int x,int y)
        {
            var size=map.Scale.DryOre(map.DepositClass(node).Type);
            return new RidgeSite(node,seat,Hull.Worker,x,y,size.HalfX,size.HalfY,scale:map.Scale);
        }

        private static IEnumerable<(int X,int Y)> IndustrialYards(RidgeMap map,int x,int y,int sign,int across,bool second)
        {
            foreach(int centre in second ? new[]{across,-across,0} : new[]{0})
            foreach(int dy in new[]{14500,-14500,17500,-17500,21000,-21000})
            foreach(int dx in new[]{0,4200,-4200,8800,-8800})
                yield return (x+sign*(centre+dx),y+dy);

            var size=map.Scale.Site(Hull.Depot);
            for(int row=0;row<=4;row++)
            foreach(int offset in new[]{0,1,-1,2,-2})
                yield return (x+sign*(across+offset*(size.Width+2*Clearance)),y+22500+row*(size.Depth+2*Clearance));
        }

        private static IEnumerable<(int X,int Y)> IndustrialServiceYards(RidgeMap map,RidgeSite field,RidgeSite peer,
            int sign,int across,bool second) => IndustrialYards(map,field.X,field.Y,sign,across,second)
                .Concat(IndustrialYards(map,field.X+(peer.X-field.X)/2,field.Y+(peer.Y-field.Y)/2,sign,0,false))
                .Concat(IndustrialYards(map,peer.X,peer.Y,sign,0,false)).Distinct();

        private static (int X,int Y)? IndustrialApproach(RidgeMap roads,RidgeSite yard,Hull kind,RidgeSite field,
            bool allowTurns=true,bool plan=true,int maxDistance=int.MaxValue)
        {
            ((int X,int Y) Door,(int X,int Y) Load,long Span)? nearest=null;
            for(int i=0;i<(kind==Hull.Sifter?IndustrialSifterFaces:RidgeSite.Faces);i++)
            {
                var q=RidgeConvoy.Door(field,kind,i);
                if(!RidgeConvoy.Fits(roads,kind,q.X,q.Y) || !roads.Visible(q.X,q.Y,field.X,field.Y)) continue;
                for(int j=0;j<RidgeSite.ExitCount;j++)
                {
                    var p=RidgeConvoy.Door(yard,kind,j);
                    if(!RidgeConvoy.Fits(roads,kind,p.X,p.Y) || !roads.Visible(p.X,p.Y,yard.X,yard.Y)) continue;
                    long dx=(long)p.X-q.X,dy=(long)p.Y-q.Y,span=dx*dx+dy*dy;
                    if(span>(long)maxDistance*maxDistance) continue;
                    bool Segment((int X,int Y) a,(int X,int Y) b) => RidgeConvoy.Clear(roads,kind,a.X,a.Y,b.X,b.Y);
                    if(Segment(p,q)) return q;
                    if(!allowTurns) continue;
                    bool Via((int X,int Y) corner) => RidgeConvoy.Fits(roads,kind,corner.X,corner.Y) &&
                        Battlefield.Length(p.X-corner.X,p.Y-corner.Y)+Battlefield.Length(q.X-corner.X,q.Y-corner.Y)<=maxDistance &&
                        Segment(p,corner) && Segment(corner,q);
                    if(Via((p.X,q.Y)) || Via((q.X,p.Y))) return q;
                    if(!nearest.HasValue || span<nearest.Value.Span) nearest=(p,q,span);
                }
            }
            // Try the closest fitted door pair once after the cheap sweeps.
            // Verify every leg and the exact destination independently.
            if(plan && nearest is { } pair && RidgeConvoy.Plan(roads,kind,pair.Door.X,pair.Door.Y,pair.Load.X,pair.Load.Y) is { } path &&
                RidgeStanding.RouteLength(pair.Door.X,pair.Door.Y,path)<=maxDistance)
            {
                var from=pair.Door;
                foreach(var to in path)
                {
                    if(!RidgeConvoy.Clear(roads,kind,from.X,from.Y,to.X,to.Y)) return null;
                    from=to;
                }
                if(from==pair.Load) return pair.Load;
            }
            return null;
        }

        private static (int X,int Y)? IndustrialThimbleOrigin(RidgeMap map,RidgeSite ore,Func<int,int,bool> vacant)
        {
            int step=map.Scale.Gap(Hull.Thimble,Hull.Worker)*2;
            for(int face=0;face<RidgeSite.Faces;face++)
            {
                var q=RidgeConvoy.Door(ore,Hull.Thimble,face);
                if(!RidgeConvoy.Fits(map,Hull.Thimble,q.X,q.Y) || !map.Visible(q.X,q.Y,ore.X,ore.Y)) continue;
                foreach(var p in new[]{(q.X+step,q.Y),(q.X-step,q.Y),(q.X,q.Y+step),(q.X,q.Y-step)})
                    if(vacant(p.Item1,p.Item2) && RidgeConvoy.Fits(map,Hull.Thimble,p.Item1,p.Item2) &&
                        RidgeConvoy.Clear(map,Hull.Thimble,p.Item1,p.Item2,q.X,q.Y)) return p;
            }
            return null;
        }

        private static (RidgeMap Map,int Alloy,int Rare) IndustrialServiceSurvey(RidgeMap survey,RidgeConfig cfg,int seat,
            CollectorRun run,int peerRange)
        {
            var proposal=Scenario.Situation.Proposals(survey);
            var map=proposal.ForDeployment().WithActiveDeposits(cfg);
            var nodes=Enumerable.Range(0,map.DrySites).Where(id=>map.Active(cfg,id) && map.DepositClass(id).Type!=0).ToArray();
            var alloy=nodes.Where(id=>!IsRare(map.DepositClass(id).Type)).ToArray();
            var rare=nodes.Where(id=>IsRare(map.DepositClass(id).Type)).ToArray();
            RidgeSite Field(RidgeMap roads,int id)
            {
                var p=roads.Site(id);
                return IndustrialField(roads,seat,id,p.X,p.Y);
            }
            if(run==CollectorRun.BlockedSifter)
            {
                // Find an alloy berth for the real paid Sifter separately
                // from the rare deposit used for the obstruction control.
                int alloyId=alloy.FirstOrDefault(id=>
                {
                    var source=Field(map,id);
                    return IndustrialYards(map,source.X,source.Y,1,0,false).Any(p=>
                    {
                        var yard=RidgeSiting.Site(map,0,seat,Hull.Depot,p.X,p.Y);
                        return map.Fits(yard) && IndustrialApproach(map.WithSites(new[]{yard},map.Supports),
                            yard,Hull.Sifter,source,plan:false).HasValue;
                    });
                },-1);
                Require(alloyId>=0,$"No independently serviceable Sifter alloy on {map.Code}");
                bool Blocked(RidgeMap roads,int id)
                {
                    var ore=Field(roads,id);
                    return Enumerable.Range(0,IndustrialSifterFaces).All(face=>
                    {
                        var q=RidgeConvoy.Door(ore,Hull.Sifter,face);
                        return !RidgeConvoy.Fits(roads,Hull.Sifter,q.X,q.Y);
                    }) && IndustrialThimbleOrigin(roads,ore,(_,_)=>true).HasValue;
                }
                foreach(int id in rare)
                    if(Blocked(map,id)) return (proposal,alloyId,id);

                // The original rare control has been observed with a blocked
                // aperture inside its legal prospect. Keep other strata fixed.
                int node=Mine(seat)+1;
                var source=survey.Site(node);
                var area=survey.ProspectArea(node);
                var rows=Enumerable.Range(0,survey.SiteTotal).Select(id=>
                {
                    var site=survey.Site(id);
                    return (Id:id,site.X,site.Y);
                }).ToArray();
                var yields=new ushort[rows.Length];
                int half=DuelView.ProspectHalfWidth;
                int radius=(2*half)/Clearance;
                for(int dy=-radius;dy<=radius;dy++)
                for(int dx=-radius;dx<=radius;dx++)
                {
                    int x=source.X+dx*Clearance,y=source.Y+dy*Clearance;
                    if(!survey.Contains(x,y) || survey.ProspectArea(x,y)!=area) continue;
                    rows[node]=(node,x,y);
                    RidgeMap adjusted;
                    try { adjusted=survey.WithDeposits(rows,host:true,yields:yields); }
                    catch(ArgumentException e) when(e.ParamName=="rows") { continue; }
                    if(Blocked(adjusted.ForDeployment().WithActiveDeposits(cfg),node)) return (adjusted,alloyId,node);
                }
                throw new InvalidOperationException($"No rare with blocked Sifter faces and a swept Thimble approach in {map.Code} near {(source.X,source.Y)}.");
            }

            bool sluice=run==CollectorRun.Sluice;
            var collector=sluice ? Hull.Sluice : Hull.Sifter;
            var carrier=sluice ? Hull.Sluice : Hull.Thimble;
            var pairs=from a in alloy from r in rare
                let ax=map.Site(a) let rx=map.Site(r)
                let distance=Battlefield.Length(ax.X-rx.X,ax.Y-rx.Y)
                orderby distance,a,r select (Alloy:a,Rare:r,Distance:distance);
            int budgetTicks=sluice ? 4200 : 6500;
            int maxDistance=checked(cfg.Speed(carrier,sluice ? Side.Custodians : Side.FarShore)*budgetTicks/Duel.Rate);
            int pairsChecked=0;
            foreach(var pair in pairs)
            {
                if(pair.Distance>maxDistance) break;
                pairsChecked++;
                var source=Field(map,sluice ? pair.Alloy : pair.Rare);
                var peer=Field(map,sluice ? pair.Rare : pair.Alloy);
                foreach(var point in IndustrialServiceYards(map,source,peer,1,0,false))
                {
                    var yard=RidgeSiting.Site(map,0,seat,Hull.Depot,point.X,point.Y);
                    if(!map.Fits(yard)) continue;
                    var roads=map.WithSites(new[]{yard},map.Supports);
                    if(!IndustrialApproach(roads,yard,collector,source,plan:false).HasValue) continue;
                    foreach(var p in IndustrialServiceYards(map,source,peer,1,0,true))
                    {
                        var backup=RidgeSiting.Site(map,-1,seat,Hull.Depot,p.X,p.Y);
                        if(yard.Overlaps(backup) || !roads.Fits(backup)) continue;
                        var both=roads.WithSites(new[]{yard,backup},roads.Supports);
                        if(IndustrialApproach(both,yard,collector,source,plan:false).HasValue &&
                            IndustrialApproach(both,backup,carrier,source,plan:false).HasValue &&
                            IndustrialApproach(both,backup,carrier,peer,plan:false,maxDistance:peerRange).HasValue &&
                            IndustrialApproach(both,yard,carrier,peer,plan:false,maxDistance:peerRange).HasValue)
                            return (proposal,pair.Alloy,pair.Rare);
                    }
                }
            }
            throw new InvalidOperationException($"No {run} alloy/rare service pair on {map.Code}: {pairsChecked} within the existing {maxDistance} mm travel budget.");
        }

        // Survey proposals guarantee worker service only. Keep the other
        // deposits fixed and select a legal rare berth with the collector
        // relationship this case requires on the original geography.
        private static RidgeMap IndustrialCollectorSurvey(RidgeMap survey,RidgeConfig cfg,int seat,CollectorRun run)
        {
            var proposed=Scenario.Situation.Proposals(survey);
            if(run==CollectorRun.Sluice) return proposed;

            int node=Mine(seat)+1;
            var ore=survey.Site(node);
            var rows=Enumerable.Range(0,survey.SiteTotal).Select(id=>
            {
                var site=survey.Site(id);
                return (Id:id,site.X,site.Y);
            }).ToArray();
            var yields=new ushort[rows.Length];
            bool blocked=run==CollectorRun.BlockedSifter;
            var area=survey.ProspectArea(node);
            int limit=(DuelView.ProspectHalfWidth+Math.Max(Math.Abs(ore.X-area.X),Math.Abs(ore.Y-area.Y)))/Clearance+1;
            int candidateCount=0,validDeposits=0,matchingFaces=0,fittingYards=0,collectorYards=0,receiverYards=0;
            bool allowTurns=seat==0;
            (int X,int Y)? matchingRare=null;
            for(int ring=0;ring<=limit;ring++)
            for(int y=-ring;y<=ring;y++)
            for(int x=-ring;x<=ring;x++)
            {
                if(Math.Max(Math.Abs(x),Math.Abs(y))!=ring) continue;
                int px=ore.X+x*Clearance,py=ore.Y+y*Clearance;
                if(!survey.Contains(px,py) || survey.ProspectArea(px,py)!=area) continue;
                candidateCount++;
                var rare=IndustrialField(survey,seat,node,px,py);
                bool Open(RidgeMap roads) => Enumerable.Range(0,IndustrialSifterFaces).Any(face=>
                {
                    var q=RidgeConvoy.Door(rare,Hull.Sifter,face);
                    return RidgeConvoy.Fits(roads,Hull.Sifter,q.X,q.Y);
                });
                if(!blocked && !Open(survey)) continue;

                rows[node]=(node,px,py);
                RidgeMap authority;
                try { authority=survey.WithDeposits(rows,host:true,yields:yields); }
                catch(ArgumentException e) when(e.ParamName=="rows") { continue; }
                validDeposits++;
                var map=authority.ForDeployment().WithActiveDeposits(cfg);
                if(Open(map)==blocked) continue;
                matchingFaces++;
                matchingRare=(px,py);
                var alloy=map.Site(node-1);
                var alloyField=IndustrialField(map,seat,node-1,alloy.X,alloy.Y);
                var launch=blocked ? alloyField : rare;
                IEnumerable<(int X,int Y)> Yards(int sign,int across,bool second) => allowTurns ?
                    IndustrialServiceYards(map,rare,alloyField,sign,across,second) :
                    IndustrialYards(map,px,py,sign,across,second);
                foreach(var point in Yards(1,0,false).Concat(Yards(-1,0,false)).Distinct())
                {
                    var yard=RidgeSiting.Site(map,0,seat,Hull.Depot,point.X,point.Y);
                    if(!map.Fits(yard)) continue;
                    fittingYards++;
                    var roads=map.WithSites(map.Structures.Append(yard).ToArray(),map.Supports);
                    if(!IndustrialApproach(roads,yard,Hull.Sifter,launch,allowTurns).HasValue) continue;
                    collectorYards++;
                    if(!IndustrialApproach(roads,yard,Hull.Thimble,rare,allowTurns).HasValue) continue;
                    receiverYards++;
                    if(blocked) return authority;
                    foreach(int sign in new[]{1,-1})
                    foreach(var backup in Yards(sign,sign*(point.X-px)-16000,true))
                    {
                        var spare=RidgeSiting.Site(map,-1,seat,Hull.Depot,backup.X,backup.Y);
                        if(yard.Overlaps(spare) || !roads.Fits(spare)) continue;
                        var joined=roads.WithSites(roads.Structures.Append(spare).ToArray(),roads.Supports);
                        if(IndustrialApproach(joined,yard,Hull.Sifter,launch,allowTurns).HasValue &&
                            IndustrialApproach(joined,spare,Hull.Thimble,rare,allowTurns).HasValue)
                            return authority;
                    }
                }
            }
            throw new InvalidOperationException($"No legal {(blocked ? "blocked" : "working")} industrial rare berth and service yard on {survey.Code}: {candidateCount} sampled positions, {validDeposits} legal deposits, {matchingFaces} matching Sifter clearances (last at {matchingRare}), {fittingYards} fitting depot footprints, {collectorYards} admitted Sifter approaches, {receiverYards} also admitted Thimble approaches. Alloy at {(survey.Site(node-1).X,survey.Site(node-1).Y)}.");
        }

        private static void CheckIndustrialBlockedFaces(DuelView view,int node)
        {
            var map=view.Layout;
            var ore=map.Site(node);
            var size=map.Scale.DryOre(ore.Type);
            var field=new RidgeSite(node,view.Seat,Hull.Worker,ore.X,ore.Y,size.HalfX,size.HalfY,scale:map.Scale);
            for(int face=0;face<IndustrialSifterFaces;face++)
            {
                var stand=RidgeConvoy.Door(field,Hull.Sifter,face);
                Require(!RidgeConvoy.Fits(map,Hull.Sifter,stand.X,stand.Y),
                    $"Expected a blocked Sifter face {face} before construction on {map.Code}");
            }
        }

        // Stage access to the two surveys. All yards and the tested collector
        // are commissioned and trained with paid player orders in this prefix.
        internal static (Duel Game,IndustrialCollectorInputs Inputs) AuthorIndustrialCollector(string situation) =>
            AuthorIndustrialCollector(situation,forLate:false);

        private static readonly (int Seed,bool Compact)[] EastIndustrialLateSurveys =
        {
            (IndustrialSeed,false),(IndustrialSeed,true),(615,true),(671,true),(615,false),(671,false)
        };

        private static readonly (int X,int Y) EastStandingYard=(813017,-221150),
            EastStandingWorkFace=(819817,-225150);
        private const int EastStandingAlloy=6,EastStandingRare=53;

        private static void EastStandingProgress(string message)
        {
            Console.WriteLine($"East standing Thimble: {message}");
            Console.Out.Flush();
        }

        private static int IndustrialLateServiceRange(RidgeConfig cfg,bool rare)
        {
            int trips=rare ? 1 : 2,ticks=rare ? 4200 : 6500;
            int speed=cfg.Speed(rare ? Hull.Sluice : Hull.Thimble,rare ? Side.Custodians : Side.FarShore);
            return speed*(ticks-trips*cfg.GatherTicks)/(2*trips*Duel.Rate);
        }

        private sealed class IndustrialYardsUnavailable : InvalidOperationException
        {
            internal IndustrialYardsUnavailable(string reason) : base(reason) { }
        }

        private static (Duel Game,IndustrialCollectorInputs Inputs) AuthorIndustrialCollector(string situation,bool forLate)
        {
            var (seed,seat,run)=IndustrialCollector(situation);
            var cfg=IndustrialHarvestRules();
            var survey=RidgeMap.Generate(seed);
            if(seat==1 && forLate) return AuthorEastIndustrialLateOpening(cfg,run);
            bool pair=seat==0;
            var fields=pair ? IndustrialServiceSurvey(survey,cfg,seat,run,int.MaxValue) :
                (IndustrialCollectorSurvey(survey,cfg,seat,run),Mine(seat),Mine(seat)+1);
            return AuthorIndustrialCollectorOn(cfg,seat,run,fields,pair,int.MaxValue,selectingLate:false);
        }

        private static (Duel Game,IndustrialCollectorInputs Inputs) AuthorEastIndustrialLateOpening(
            RidgeConfig cfg,CollectorRun run)
        {
            bool sluice=run==CollectorRun.Sluice;
            int ticks=sluice ? 4200 : 6500;
            int speed=cfg.Speed(sluice ? Hull.Sluice : Hull.Thimble,sluice ? Side.Custodians : Side.FarShore);
            int peerRange=IndustrialLateServiceRange(cfg,rare:sluice);
            if(!sluice)
            {
                var survey=RidgeMap.Generate(IndustrialSeed,compact:true);
                var proposal=Scenario.Situation.Proposals(survey);
                var alloy=proposal.Site(EastStandingAlloy);
                var rare=proposal.Site(EastStandingRare);
                Require(proposal.Code=="A8D8C49D" && (alloy.X,alloy.Y)==(774317,-244500) &&
                    (rare.X,rare.Y)==(860117,-226800),"Changed original east standing-haul survey or deposits");
                EastStandingProgress($"using {proposal.Code}, rare {EastStandingRare}, alloy {EastStandingAlloy}");
                return AuthorIndustrialCollectorOn(cfg,1,run,(proposal,EastStandingAlloy,EastStandingRare),
                    pair:true,peerRange,selectingLate:false,fixedFirst:EastStandingYard);
            }
            var failures=new List<string>();
            foreach(var (seed,compact) in EastIndustrialLateSurveys)
            {
                if(!RidgeMap.TryRollBoard(seed,compact,cfg.CoverCount,null,out var survey)) continue;
                var proposal=Scenario.Situation.Proposals(survey);
                var map=proposal.ForDeployment().WithActiveDeposits(cfg);
                var nodes=Enumerable.Range(0,map.DrySites).Where(id=>map.Active(cfg,id) && map.DepositClass(id).Type!=0).ToArray();
                var pairs=from alloy in nodes where !IsRare(map.DepositClass(alloy).Type)
                    from rare in nodes where IsRare(map.DepositClass(rare).Type)
                    let a=map.Site(alloy) let r=map.Site(rare)
                    let distance=Battlefield.Length(a.X-r.X,a.Y-r.Y)
                    where distance<=(long)speed*ticks/Duel.Rate
                    orderby distance,alloy,rare
                    select (Alloy:alloy,Rare:rare);
                foreach(var pair in pairs)
                {
                    try
                    {
                        return AuthorIndustrialCollectorOn(cfg,1,run,(proposal,pair.Alloy,pair.Rare),
                            pair:true,peerRange,selectingLate:true);
                    }
                    catch(IndustrialYardsUnavailable rejected) { failures.Add(rejected.Message); }
                }
            }
            throw new InvalidOperationException($"No occupied east {run} opening served both deposits: " +
                $"{failures.Count} refused pairs. {string.Join(" | ",failures.TakeLast(3))}");
        }

        private static (Duel Game,IndustrialCollectorInputs Inputs) AuthorIndustrialCollectorOn(RidgeConfig cfg,
            int seat,CollectorRun run,(RidgeMap Map,int Alloy,int Rare) fields,bool pair,int peerRange,bool selectingLate,
            (int X,int Y)? fixedFirst=null)
        {
            var (map,alloy,rare)=fields;
            bool far=run!=CollectorRun.Sluice,blocked=run==CollectorRun.BlockedSifter;
            var collector=far ? Hull.Sifter : Hull.Sluice;
            var side=far ? Side.FarShore : Side.Custodians;
            Duel Open() => new Duel(Arena.Ridge,seat==0 ? side : far ? Side.Custodians : Side.FarShore,side,cfg,survey:fields.Map);
            var d=Open();
            if(!selectingLate) _=Scenario.Record(d);
            int node=far ? rare : alloy;
            var occupied=d.ResourceFixtureMap;
            var ore=occupied.Site(node);
            int worker=Own(d,seat,Hull.Worker).Id;
            Require(map.Active(cfg,node) && IsRare(ore.Type)==far,
                $"{map.Code} deposit {node} is not the expected active ore type for seat {seat}");
            // Commit the original occupied deployment. Moving the only
            // worker first would change the joint opening service check.
            // The paired fields can be well outside each other's sight.
            // Survey both through the opening worker. The AI and each
            // later order must use the seat's real dated observations.
            int other=far ? alloy : rare;
            DuelView Survey(int target)
            {
                var stand=d.TryIndustrialSurveyStand(worker,target,null) ??
                    throw new IndustrialYardsUnavailable($"{map.Code} seat {seat} has no lawful observer for deposit {target}.");
                var site=occupied.Site(target);
                d.StageReach(worker,stand);
                d.Step();
                var owner=d.View(seat);
                var rival=d.View(1-seat);
                var current=Actor(d,seat,worker);
                Require(owner.Observed(target) && owner.Remaining[target]>0 &&
                    owner.Layout.TrySite(target,out var seen) && seen==site,
                    $"{map.Code} deposit {target} at {(site.X,site.Y)} from worker {worker} staged {stand} now {(current.X,current.Y)} at {d.Tick}: seat {seat} observed={owner.Observed(target)} known={owner.KnownSeam(target)} surveyed={owner.SurveyTick(target)} remaining={owner.Remaining[target]}, seat {1-seat} observed={rival.Observed(target)} known={rival.KnownSeam(target)} surveyed={rival.SurveyTick(target)}");
                return owner;
            }
            DuelView SurveyOpening()
            {
                bool first=d.Apply(0,Ready),second=d.Apply(1,Ready);
                var west=d.View(0);
                var east=d.View(1);
                Require(first && second && d.AllActiveSeatsReady,
                    $"{map.Code} collector commitment at {d.Tick}: seats accepted {first}/{second}, plans {west.Plan}/{east.Plan}, deployment conflict {west.DeploymentConflict}/{east.DeploymentConflict}");
                Survey(other);
                var sight=Survey(node);
                Require(sight.Observed(node) && sight.Remaining[node]>0 &&
                    sight.SurveyTick(other)>=0 && sight.Remaining[other]>0 &&
                    sight.Layout.Site(node)==ore && sight.Layout.Site(other)==occupied.Site(other),
                    $"Seat {seat} missing the live or retained survey for {node}/{other}");
                return sight;
            }
            var sight=SurveyOpening();
            map=sight.Layout;
            DuelView V()=>d.View(seat);
            Contact A(int id)=>Actor(d,seat,id);
            int Place((int X,int Y) p,int budget=IndustrialConstructionBudget)
            {
                var reason=RidgeSiting.Probe(V(),worker,Hull.Depot,p.X,p.Y);
                Require(reason.Length==0,$"Bank {seat} {side} collector depot {p} blocked {reason}");
                int before=V().Stock;
                Order(d,seat,Maneuver.PlaceDepot,worker,p.X,p.Y);
                Require(V().Stock==before-cfg.Price(Hull.Depot),"Depot escrow was not charged exactly once");
                bool Here(Contact c)=>c.Seat==seat && c.Kind==Hull.Depot && At(c,p) && c.BuildTicks==0;
                int orderedTick=d.Tick;
                for(int elapsed=0;elapsed<budget && !V().Units.Any(Here) && d.Winner<0;elapsed++)
                {
                    int previous=d.Tick;
                    d.Step();
                    if(d.Tick==previous) break;
                }
                var crew=A(worker);
                Require(V().Units.Any(Here),$"Depot at {p} ordered at {orderedTick} never opened by {d.Tick}: worker at {(crew.X,crew.Y)} target {(crew.TargetX,crew.TargetY)} state {crew.State} standby {crew.Standby} placement {crew.Placement} foundation {crew.FoundationId}");
                return V().Units.Single(Here).Id;
            }
            RidgeSite Field(int id)
            {
                var seam=map.Site(id);
                return IndustrialField(map,seat,id,seam.X,seam.Y);
            }
            // Sifters load head-on. Check the four cardinal stands before
            // either depot can obstruct a turn or change a release point.
            if(blocked) CheckIndustrialBlockedFaces(sight,node);
            if(blocked) Survey(alloy);
            int launch=blocked ? alloy : node;
            var anchor=occupied.Site(launch);
            int sign=anchor.X<Own(d,seat,Hull.Base).X ? -1 : 1;
            // A clear door can still lead into an isolated pocket. Plan
            // both paid yards on the occupied survey, after adding the
            // proposed footprint. Require a real swept approach from a
            // mine face, independently of the collector route planner.
            (int X,int Y)? Approach(RidgeMap roads,RidgeSite yard,Hull kind,int source) =>
                IndustrialApproach(roads,yard,kind,Field(source),allowTurns:pair,plan:!fixedFirst.HasValue,
                    maxDistance:source==other ? peerRange : int.MaxValue);
            int BackupOffset((int X,int Y) point) => sign*(point.X-anchor.X)+(far ? -16000 : 16000);
            var failures=new Dictionary<string,int>();
            string? firstBackupRouteRefusal=null;
            bool? firstCanSurvive=null;
            void Reject(string reason) => failures[reason]=failures.TryGetValue(reason,out int count) ? count+1 : 1;
            string SiteFailure()
            {
                var peer=occupied.Site(other);
                var crew=A(worker);
                return $"deposit {node} at {(ore.X,ore.Y)}, peer {other} at {(peer.X,peer.Y)} ({Battlefield.Length(ore.X-peer.X,ore.Y-peer.Y):F0} mm), worker {worker} at {(crew.X,crew.Y)} tick {d.Tick}, {string.Join(", ",failures.Select(entry=>$"{entry.Key}: {entry.Value}"))}{firstBackupRouteRefusal}";
            }
            (int X,int Y)? plannedBuilder=null,plannedBackup=null;
            (int X,int Y)[]? fixedBackupRoute=null;
            (int X,int Y)? Yard(int across,bool second=false,RidgeSite? plannedFirst=null,
                (int X,int Y)? afterFirst=null)
            {
                var v=V();
                var crew=A(worker);
                bool Possible((int X,int Y) p)
                {
                    string reason=RidgeSiting.Probe(v,worker,Hull.Depot,p.X,p.Y);
                    if(reason.Length!=0) { Reject(reason); return false; }
                    var yard=RidgeSiting.Site(v.Layout,plannedFirst.HasValue ? -1 : 0,seat,Hull.Depot,p.X,p.Y);
                    if(RidgeSiting.InUse(v,yard,worker) || plannedFirst is RidgeSite prior && prior.Overlaps(yard))
                    { Reject("occupied footprint"); return false; }
                    var baseRoads=plannedFirst is RidgeSite planned ?
                        v.Layout.WithSites(v.Layout.Structures.Append(planned).ToArray(),v.Layout.Supports) : v.Layout;
                    var roads=baseRoads.WithSites(baseRoads.Structures.Append(yard).ToArray(),baseRoads.Supports);
                    var first=plannedFirst ?? (second ? new RidgeSite(v.Units.Single(c=>c.Kind==Hull.Depot && c.Seat==seat)) : yard);
                    if(!Approach(roads,first,collector,launch).HasValue)
                    { Reject("collector approach"); return false; }
                    var carrier=far ? Hull.Thimble : Hull.Sluice;
                    if(fixedFirst.HasValue && second)
                    {
                        bool ServesAfterRaid(RidgeMap remaining,RidgeSite survivor) =>
                            Approach(remaining,survivor,carrier,node).HasValue &&
                            Approach(remaining,survivor,carrier,other).HasValue;
                        // The original recipient only receives the loaded rare
                        // trip before it is destroyed. Its alternative must
                        // receive rare and support both later alloy trips.
                        firstCanSurvive??=ServesAfterRaid(baseRoads,first);
                        bool firstReceives=Approach(roads,first,carrier,node).HasValue;
                        bool backupReceives=Approach(roads,yard,carrier,node).HasValue;
                        if(!(backupReceives && firstCanSurvive.Value))
                        {
                            var withoutFirst=roads.WithSites(roads.Structures.Where(site=>site.Id!=first.Id).ToArray(),roads.Supports);
                            if(!firstReceives || !ServesAfterRaid(withoutFirst,yard))
                            { Reject("neither paid recipient can survive with both later service legs"); return false; }
                        }
                        fixedBackupRoute=d.IndustrialBackupRoute(worker,yard,first,IndustrialConstructionBudget,out string detail);
                        if(fixedBackupRoute!=null) return true;
                        firstBackupRouteRefusal??=$"; first failed backup {p}: {detail}";
                        Reject("worker access");
                        return false;
                    }
                    if(!blocked && ((second || far) && !Approach(roads,yard,carrier,node).HasValue ||
                        pair && !Approach(roads,yard,carrier,other).HasValue))
                    { Reject("receiver approach"); return false; }
                    var firstWork=selectingLate && !second ?
                        d.IndustrialFirstWorkFace(worker,yard,baseRoads,IndustrialConstructionBudget) : null;
                    bool builder=selectingLate && !second ? firstWork.HasValue : pair ?
                        d.IndustrialBuilderCanStart(worker,yard,baseRoads,IndustrialConstructionBudget,afterFirst) :
                        RidgeSiting.WorkFaces(baseRoads,yard).Any(f=>
                            RidgeConvoy.Plan(baseRoads,Hull.Worker,crew.X,crew.Y,f.X,f.Y)!=null);
                    if(!builder)
                    { Reject("worker access"); return false; }
                    if(second || blocked) return true;
                    var backup=Yard(BackupOffset(p),true,yard,firstWork);
                    if(backup.HasValue)
                    {
                        if(selectingLate) (plannedBuilder,plannedBackup)=(firstWork,backup);
                        return true;
                    }
                    Reject("no compatible backup");
                    return false;
                }
                var points=pair && !blocked ? IndustrialServiceYards(v.Layout,Field(node),Field(other),sign,across,second)
                    : IndustrialYards(v.Layout,anchor.X,anchor.Y,sign,across,second);
                foreach(var point in points)
                    if(Possible(point)) return point;
                return null;
            }
            var near=fixedFirst ?? Yard(0) ?? throw new IndustrialYardsUnavailable(
                $"No {run} first yard with required backup on {map.Code}: {SiteFailure()}");
            if(selectingLate)
            {
                var start=SeatPacket(V());
                d=Open();
                _=Scenario.Record(d);
                map=SurveyOpening().Layout;
                Require(start.SequenceEqual(SeatPacket(V())),"Selected east industrial opening changed in the recorded run");
            }
            if(fixedFirst.HasValue) EastStandingProgress($"workers surveyed both deposits at tick {d.Tick}; paying first depot {near}");
            int depot=Place(near);
            if(fixedFirst.HasValue)
            {
                Require(At(A(worker),EastStandingWorkFace),$"Original east depot changed its construction face: " +
                    $"expected {EastStandingWorkFace}, received {(A(worker).X,A(worker).Y)} on {map.Code}");
                EastStandingProgress($"paid depot {depot} open at tick {d.Tick}; checking local backup footprints from {EastStandingWorkFace}");
            }
            // Blocked Sifters have one depot; the working branches prepare
            // a second legal receiver for the actual later loss and reroute.
            failures.Clear();
            if(selectingLate)
                Require(plannedBuilder is { } work && At(A(worker),work) && plannedBackup.HasValue,
                    $"Selected east {run} first depot built from an unexpected face: expected {plannedBuilder}, " +
                    $"received {(A(worker).X,A(worker).Y)} on {map.Code}");
            int backup=0;
            if(!blocked)
            {
                var backupLot=plannedBackup ?? Yard(BackupOffset(near),true) ?? throw new InvalidOperationException(
                    $"No live {run} backup on {map.Code} with first yard at {near}: {SiteFailure()}");
                int begun=d.Tick;
                if(fixedBackupRoute is { } route)
                {
                    EastStandingProgress($"selected backup {backupLot} by {string.Join(", ",route)}");
                    foreach(var point in route)
                    {
                        if(At(A(worker),point)) continue;
                        int ticks=IndustrialConstructionBudget-(d.Tick-begun)-cfg.Duration(Hull.Depot);
                        Require(ticks>0,"Backup approach exhausted the shared construction budget");
                        Require(d.Apply(seat,new Directive(Maneuver.March,worker,point.X,point.Y,
                            flags:OrderFlags.Direct|OrderFlags.Exact)), $"Backup approach to {point} refused");
                        Until(d,ticks,()=>At(A(worker),point),$"Worker did not traverse backup approach to {point}");
                    }
                }
                backup=Place(backupLot,IndustrialConstructionBudget-(d.Tick-begun));
                if(fixedFirst.HasValue) EastStandingProgress($"paid backup {backup} open at tick {d.Tick}");
            }
            var rally=Approach(V().Layout,new RidgeSite(A(depot)),collector,launch)
                ?? throw new InvalidOperationException($"No live collector frontage on {map.Code} at {launch}");
            Order(d,seat,Maneuver.Rally,depot,rally.X,rally.Y);
            int rig=TrainIndustrialCollector(d,seat,depot,collector);
            if(fixedFirst.HasValue) EastStandingProgress($"paid Sifter {rig} ready at tick {d.Tick}");
            return (d,new IndustrialCollectorInputs(d.Tick,worker,depot,backup,rig,alloy,rare));
        }

        private static int TrainIndustrialCollector(Duel d,int seat,int producer,Hull kind)
        {
            var cfg=d.Config;
            int previous=d.View(seat).Stock;
            Order(d,seat,Maneuver.Train,producer,(int)kind);
            Require(d.View(seat).Stock==previous-cfg.Price(kind),$"Unpaid {kind}");
            bool ReadyCrew(Contact c)=>c.Seat==seat && c.Kind==kind;
            Until(d,cfg.Duration(kind)+Duel.Rate,()=>d.View(seat).Units.Any(ReadyCrew),$"No {kind} exit");
            var u=d.View(seat).Units.Single(ReadyCrew);
            Order(d,seat,Maneuver.Stop,u.Id);
            Require(RidgeConvoy.Fits(d.View(seat).Layout,kind,u.X,u.Y),$"{kind} spawned inside the depot");
            return u.Id;
        }

        internal static int IndustrialCollectorHistoryCount(string id) => 9;

        internal static bool AtIndustrialCollectorCut(Duel d,IndustrialCollectorInputs inputs,string id)
        {
            var (seed,seat,run)=IndustrialCollector(id);
            bool far=run!=CollectorRun.Sluice,blocked=run==CollectorRun.BlockedSifter;
            var kind=far ? Hull.Sifter : Hull.Sluice;
            var cfg=d.Config;
            if(d.SourceSeed!=seed || d.Tick<=1 || d.Tick!=inputs.Tick || !d.StagedSource ||
                !d.Participants.Paired || d.Solo || !d.AllActiveSeatsReady ||
                d.ActiveMask!=d.Participants.All || d.Winner!=RidgeOutcome.Playing ||
                !cfg.Equals(IndustrialHarvestRules())) return false;
            var v=d.View(seat);
            int node=far ? inputs.Rare : inputs.Alloy,other=far ? inputs.Alloy : inputs.Rare;
            if((uint)inputs.Alloy>=v.Layout.DrySites || (uint)inputs.Rare>=v.Layout.DrySites ||
                IsRare(v.Layout.DepositClass(inputs.Alloy).Type) || !IsRare(v.Layout.DepositClass(inputs.Rare).Type)) return false;
            bool Depot(int actor) => v.ReportedContact(actor) is Contact site &&
                site.Seat==seat && site.Kind==Hull.Depot && site.BuildTicks==0;
            return v.Own==(far ? Side.FarShore : Side.Custodians) && v.SurveyTick(node)>=0 &&
                v.SurveyTick(other)>=0 && v.Remaining[node]>0 && v.Remaining[other]>0 &&
                v.Delivered==0 && v.DeliveredRare==0 &&
                v.Stock==cfg.StartAlloy-(blocked ? 1 : 2)*cfg.Price(Hull.Depot)-cfg.Price(kind) &&
                v.ReportedContact(inputs.Worker) is Contact worker && worker.Seat==seat && worker.Kind==Hull.Worker &&
                Depot(inputs.Depot) && v.ReportedContact(inputs.Depot)!.HasRally &&
                (blocked ? inputs.Backup==0 : inputs.Depot!=inputs.Backup && Depot(inputs.Backup)) &&
                v.ReportedContact(inputs.Rig) is Contact rig && rig.Seat==seat && rig.Kind==kind && rig.Cargo==0 &&
                rig.WorkTicks==0 && RidgeConvoy.Fits(v.Layout,kind,rig.X,rig.Y);
        }

        internal static void VerifyIndustrialCollectorHistory(Duel d,RecordedMatch prefix,string id)
        {
            var (seed,seat,run)=IndustrialCollector(id);
            int count=IndustrialCollectorHistoryCount(id);
            Require(!prefix.StagedAtStart && prefix.Staged && prefix.StartTick==0 &&
                prefix.EndTick==d.Tick && prefix.Seed==seed && prefix.InputCount==count,
                "Industrial cut lost its paid setup or survey");
            void Fixture(int index,int tick)
            {
                var row=prefix.Input(index);
                Require(row.Origin==InputOrigin.Fixture && row.Tick==tick && row.Seat==-1 && row.Accepted,
                    "Missing original staged survey reach");
            }
            void Command(int index,int sender,Directive expected,int? tick=null)
            {
                var row=prefix.Input(index);
                Require(row.Origin==InputOrigin.Player && row.Seat==sender && row.Accepted &&
                    (!tick.HasValue || row.Tick==tick.Value) && row.Order.Same(expected),
                    "Missing original industrial readiness, depot, rally, purchase or release command");
            }
            for(int i=0;i<RidgeCapacity.PairedSeats;i++) Command(i,i,Ready,tick:0);
            Fixture(2,0);
            Fixture(3,1);
            bool blocked=run==CollectorRun.BlockedSifter;
            if(blocked) Fixture(4,2);
            var v=d.View(seat);
            int worker=Own(d,seat,Hull.Worker).Id;
            var depots=v.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Depot).OrderBy(u=>u.Id).ToArray();
            Require(depots.Length==(blocked ? 1 : 2),"Unexpected commissioned industrial receiver count");
            int next=blocked ? 5 : 4;
            foreach(var yard in depots)
                Command(next++,seat,new Directive(Maneuver.PlaceDepot,worker,yard.X,yard.Y));
            var depot=depots[0];
            var kind=run==CollectorRun.Sluice ? Hull.Sluice : Hull.Sifter;
            Command(next++,seat,new Directive(Maneuver.Rally,depot.Id,depot.RallyX,depot.RallyY));
            Command(next++,seat,new Directive(Maneuver.Train,depot.Id,(int)kind));
            Command(next,seat,new Directive(Maneuver.Stop,Own(d,seat,kind).Id),tick:d.Tick);
        }

        private static void HarvestBank(string situation)
        {
            var (d,inputs)=Scenario.Situation.Load<IndustrialCollectorInputs>(situation,startGameplay:false);
            _=IndustrialPrimary(d,inputs,situation,recordBranches:true);
        }

        private static (int Gun,int X,int Y,int Range) IndustrialRaid(Duel d,int seat,int target,int retreat,
            (int X,int Y)[]? protectedTrip=null,bool trace=false)
        {
            var raid=d.HarvestRaid(target,retreat,protectedTrip);
            int gun=raid.Gun;
            var exposed=ShelterPacket(d,1-seat).Units.Single(c=>c.Id==target);
            Require(exposed.Cargo==0 && exposed.Detail.Partner==0 && exposed.Detail.Target==0 &&
                exposed.Detail.Left==0 && exposed.Detail.Total==0 && exposed.Detail.Charge==0,
                "Visible target disclosed private cargo, contact clock or recipient");
            Order(d,1-seat,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Order(d,1-seat,Maneuver.Attack,gun,target);
            if(trace) EastStandingProgress($"raid ordered against depot {target} at tick {d.Tick}; stepping impact and receiver loss");
            d.Step();
            var view=d.View(seat);
            Require(!view.Units.Any(c=>c.Id==target) && view.Events.Any(e=>e.Tick==d.Tick && e.Target==target && e.Lethal),
                "The staged raid never resolved its lethal hit");
            return raid;
        }

        private static void IndustrialGather(Duel d,int seat,int actor,int deposit)
        {
            var view=d.View(seat);
            var contact=Actor(d,seat,actor);
            string reason=RidgeActions.HarvestReason(view,contact,deposit);
            var source=d.ResourceFixtureMap.Site(deposit);
            Require(d.Apply(seat,new Directive(Maneuver.Gather,actor,deposit),out var receipt),
                $"Gather refused for actor {actor} at {(contact.X,contact.Y)} and deposit {deposit} at {(source.X,source.Y)}, tick {d.Tick}: {receipt.Reason}, survey '{RidgeStanding.SupplyReason(view,deposit)}', approach '{reason}'");
        }

        internal sealed record IndustrialLateInputs(int Tick,int Seat,int Worker,int Carrier,int Node,int Backup,
            int DeliveredRare,int Premium,int Stock);

        internal sealed record IndustrialRerouteInputs(int Tick,int Seat,int Worker,int Rig,int Carrier,int Node,
            int Peer,int Receiver,int Backup,int Stock,int Premium);

        private static IndustrialLateInputs? IndustrialPrimary(Duel d,IndustrialCollectorInputs inputs,string situation,bool recordBranches)
        {
            var prefix=IndustrialReroutePrefix(d,inputs,situation,recordBranches);
            return prefix==null ? null : FinishIndustrialReroute(d,prefix,situation,recordBranches);
        }

        private static void WithdrawIndustrialRaider(Duel d,int seat,(int Gun,int X,int Y,int Range) raid,
            bool beforeNext=false)
        {
            var (gun,x,y,range)=raid;
            var shooter=Actor(d,1-seat,gun);
            var roads=d.View(1-seat).Layout;
            Require(range>0 && RidgeConvoy.Fits(roads,Hull.Heavy,x,y) &&
                RidgeConvoy.Clear(roads,Hull.Heavy,shooter.X,shooter.Y,x,y) &&
                d.Apply(1-seat,new Directive(Maneuver.March,gun,x,y,flags:OrderFlags.Direct)),
                $"No legal withdrawal for raider {gun} on {roads.Code}");
            if(beforeNext)
                Until(d,Duel.Rate*range*3/shooter.Speed,()=>d.PassageLocation(gun)==(x,y),
                    "Raider did not withdraw before replacement handoff");
        }

        private static IndustrialRerouteInputs? IndustrialReroutePrefix(Duel d,IndustrialCollectorInputs inputs,
            string situation,bool recordBranches)
        {
            var (_,seat,run)=IndustrialCollector(situation);
            bool far=run!=CollectorRun.Sluice,blocked=run==CollectorRun.BlockedSifter;
            var side=far ? Side.FarShore : Side.Custodians;
            var cfg=d.Config;
            int node=far ? inputs.Rare : inputs.Alloy,raw=cfg.Load(far)+(far ? 2 : -1);
            int worker=inputs.Worker,depot=inputs.Depot,backup=inputs.Backup,rig=inputs.Rig;
            DuelView V()=>d.View(seat);
            Contact A(int actor)=>Actor(d,seat,actor);
            Contact Packet(int actor)=>ShelterPacket(d,seat).Units.Single(c=>c.Id==actor);
            bool Refused(Maneuver action,int actor,int x,int y=0)=>!d.Apply(seat,new Directive(action,actor,x,y));
            var map=V().Layout;
            var ore=map.Site(node);
            int reach=cfg.Range(Hull.Heavy)+FrontierCampus.ReactionSeconds*cfg.Speed(far ? Hull.Thimble : Hull.Sluice,side);
            // Retain the staged escape. Searching again in the shooter's
            // fog can instead select a destination inside an unseen yard.
            if(blocked)
            {
                var opening=d.Recording!.Capture();
                var ground=d.CheckpointTerrain.DepositGround();
                var adverse=opening.Timeline.Open(opening.Timeline.At(2,4),ground).VerifiedGame;
                CheckIndustrialBlockedFaces(adverse.View(seat),node);
                var cut=opening.Window(d.Tick,d.Tick,ground);
                var thimble=Scenario.Fork(cut,cut.EndTick,openingTerrain:ground);
                Scenario.Situation.CompareBranch(situation,thimble,"thimble-access");
                using(Scenario.TimedGameplay(thimble,"thimble-access"))
                {
                    ObserveIndustrialOre(thimble,seat,worker,node,Hull.Thimble,current:true);
                    var roads=thimble.ResourceFixtureMap;
                    var field=IndustrialField(roads,seat,node,ore.X,ore.Y);
                    var origin=IndustrialThimbleOrigin(roads,field,(x,y)=>thimble.OpenProjectStand(Hull.Thimble,x,y))
                        ?? throw new InvalidOperationException($"No physical Thimble origin at blocked deposit {node} on {roads.Code}");
                    int carrier=thimble.StageScaleActor(seat,Hull.Thimble,origin);
                    thimble.Step();
                    var view=thimble.View(seat);
                    string thimbleOffer=RidgeActions.HarvestReason(view,Actor(thimble,seat,carrier),node);
                    Require(view.Observed(node) && thimbleOffer=="",
                        $"Thimble could not see or quote physically reachable rare {node}: observed={view.Observed(node)}, survey='{RidgeStanding.SupplyReason(view,node)}', approach='{thimbleOffer}', origin={origin}");
                    Order(thimble,seat,Maneuver.Gather,carrier,node);
                    Until(thimble,240,()=>thimble.HarvestSample(carrier).Cargo>0,"Thimble did not work the blocked Sifter deposit");
                    Require(thimble.HarvestSample(carrier).Source==node && thimble.View(seat).DeliveredRare==0,
                        "Thimble loaded the wrong ore or was credited before delivery");
                    Console.WriteLine($"PASS Thimble reached and worked rare deposit {node} physically blocked to the Sifter");
                }
                using var refusedTiming=Scenario.TimedGameplay(d,"blocked-and-ai-choice");
                int alloyRig=rig;
                ObserveIndustrialOre(d,seat,worker,node,null,current:true);
                var v=V();
                var before=SeatPacket(v);
                string refusal=RidgeActions.HarvestReason(v,A(alloyRig),node);
                Require(v.Observed(node) && v.Remaining[node]>0 && refusal=="No open approach for this collector." &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,alloyRig,node)) &&
                    before.SequenceEqual(SeatPacket(V())),
                    $"Sifter on {map.Code} expected an inaccessible rare face at {node}, got '{refusal}' with current sight={v.Observed(node)}");
                Console.WriteLine($"PASS Sifter refused surveyed deposit {node} on {map.Code} without changing orders");
                ObserveIndustrialOre(d,seat,worker,inputs.Alloy,Hull.Sifter);
                CollectorChoice(d,alloyRig);
                return null;
            }
            if(recordBranches && seat==0 && !far)
            {
                var ground=d.CheckpointTerrain.DepositGround();
                var cut=d.Recording!.Capture().Window(d.Tick,d.Tick,ground);
                CollectorRefusals(situation,cut,ground,worker,rig,inputs.Alloy);
                var collector=Scenario.Fork(cut,cut.EndTick,openingTerrain:ground);
                Scenario.Situation.CompareBranch(situation,collector,"collector-choice");
                using(Scenario.TimedGameplay(collector,"collector-choice"))
                {
                    ObserveIndustrialOre(collector,seat,worker,inputs.Alloy,Hull.Sluice);
                    CollectorChoice(collector,rig);
                }
            }
            using var timing=recordBranches ? Scenario.TimedGameplay(d,"paid-delivery") : default;
            ObserveIndustrialOre(d,seat,worker,node,far ? Hull.Sifter : Hull.Sluice);
            d.HarvestRemainder(node,raw);
            var start=Packet(rig);
            var report=V();
            int unseen=Enumerable.Range(0,map.DrySites).First(i=>
                map.CoastNode(i) && map.Active(cfg,i) && !report.KnownSeam(i));
            Require(!report.Observed(unseen) && report.Remaining[unseen]==-1 &&
                !report.Observed(map.DrySites) && report.Remaining[map.DrySites]==-1,"Coastal stock disclosed");
            var claims=new RidgeHarvestFacts(report,node);
            string offer=RidgeActions.HarvestQuote(claims,start,node,out var preview);
            Require(!RidgeActions.HarvestAccess(report,start,unseen) &&
                Refused(Maneuver.Gather,rig,unseen) && Refused(Maneuver.Gather,rig,map.DrySites) &&
                Refused(Maneuver.Gather,rig,node,1) && !d.Apply(1-seat,new Directive(Maneuver.Gather,rig,node)) &&
                Refused(Maneuver.Operate,rig,(int)FieldOp.Unload),$"Collector authority on bank {seat} {side}");
            Require(offer=="" && preview.Path!=null,$"{map.Code} {start.Kind} cannot approach deposit {node}: {offer}");
            Order(d,seat,Maneuver.Gather,rig,node);
            Require(preview.Face==d.HarvestSample(rig).Face && preview.Path!.SequenceEqual(d.OrderedNorth(rig)),
                "Industrial pickup departed from the authorized route preview");
            if(recordBranches && !far && seat==1)
            {
                // The east Sluice on the industrial draw took a 146 m detour
                // to the nominally nearest face despite a 14 m open approach.
                // Bound the real order by any unreserved, straight approach
                // in this unopposed opening, without rerunning the planner.
                var roads=report.Layout;
                var size=roads.Scale.DryOre(ore.Type);
                var seam=new RidgeSite(node,seat,Hull.Worker,ore.X,ore.Y,size.HalfX,size.HalfY,scale:roads.Scale);
                double direct=double.PositiveInfinity;
                for(int i=0;i<RidgeSite.Faces;i++)
                {
                    var q=RidgeConvoy.Door(seam,start.Kind,i);
                    if(claims.Taken(start,null,q.X,q.Y) || !roads.Visible(q.X,q.Y,ore.X,ore.Y) ||
                        !RidgeConvoy.Fits(roads,start.Kind,q.X,q.Y) ||
                        !RidgeConvoy.Clear(roads,start.Kind,start.X,start.Y,q.X,q.Y,start.Heading)) continue;
                    double dx=q.X-start.X,dy=q.Y-start.Y;
                    direct=Math.Min(direct,Math.Sqrt(dx*dx+dy*dy));
                }
                double traveled=0,x=start.X,y=start.Y;
                var routePoints=d.OrderedNorth(rig);
                foreach(var q in routePoints)
                {
                    double dx=q.X-x,dy=q.Y-y;
                    traveled+=Math.Sqrt(dx*dx+dy*dy);
                    x=q.X;y=q.Y;
                }
                Require(routePoints.Length>0 && double.IsFinite(direct) && traveled<=direct,
                    $"Sluice ordered {traveled:F0} mm with a {direct:F0} mm direct approach");
            }
            Until(d,2400,()=>d.HarvestSample(rig).WorkTicks>0,$"{side} rig did not reach seam {node}");
            var quote=Packet(rig);
            Require(quote.WorkTicks==cfg.GatherTicks-1 && quote.Detail.Total==cfg.GatherTicks &&
                !At(quote,(start.X,start.Y)) && V().Remaining[node]==raw && quote.Cargo==0,"Premature debit");
            Order(d,seat,Maneuver.Stop,rig);
            Advance(d,cfg.GatherTicks);
            Require(V().Remaining[node]==raw && A(rig).Cargo==0 && A(rig).WorkTicks==0,"Stopped scoop took ore");
            Order(d,seat,Maneuver.Gather,rig,node);
            Until(d,90,()=>d.HarvestSample(rig).WorkTicks==1,"No final scoop tick");
            Order(d,seat,Maneuver.Gather,rig,node);
            Require(A(rig).WorkTicks==1 && V().Remaining[node]==raw,"Repeat gather changed a quote");
            d.Step();
            int first=Math.Min(raw,cfg.Load(far));
            var load=Packet(rig);
            Require(load.Cargo==first && load.CargoKind==(far ? 1 : 0) && d.HarvestSample(rig).Source==node &&
                V().Remaining[node]==raw-first && V().DeliveredRare==0 && V().Delivered==0,
                "Raw load changed kind, source, amount or credited remotely");
            int rider=rig;
            if(far)
            {
                rider=TrainIndustrialCollector(d,seat,depot,Hull.Thimble);
                var firstIngress=Packet(rider);
                bool fixedEast=seat==1 && !recordBranches;
                const int transfer=(int)FieldOp.Transfer;
                Require(Refused(Maneuver.Operate,rig,(int)FieldOp.Unload) &&
                    Refused(Maneuver.Operate,rig,transfer,worker) &&
                    Refused(Maneuver.Operate,rig,transfer,Own(d,1-seat,Hull.Worker).Id) &&
                    RidgeActions.HarvestNeed(V(),A(rig),FieldOp.Transfer,rider)=="","Wrong transfer target rules");
                Order(d,seat,Maneuver.Operate,rig,transfer,rider);
                var ingressTrip=fixedEast ? d.OrderedNorth(rider).Prepend((firstIngress.X,firstIngress.Y)).ToArray() : null;
                Require(A(rider).State==Work.Move && A(rig).Detail.Partner==rider && A(rider).Detail.Partner==rig &&
                    A(rider).Cargo==0 && Refused(Maneuver.Operate,rig,transfer,rider),"Duplicate or remote handoff");
                Until(d,1800,()=>d.HarvestSample(rig).Left==1,"Waiting Thimble never reached bin");
                var rear=RidgeConvoy.Door(new RidgeSite(A(rig)),Hull.Thimble,d.HarvestSample(rider).Face);
                var receiving=Packet(rider);
                int delta=Math.Abs(A(rig).Heading-receiving.Heading);
                Require(d.HarvestSample(rider).Face==3 && Math.Min(delta,3600-delta)<=1,
                    $"Bay alignment {A(rig).Heading} / {receiving.Heading} face {d.HarvestSample(rider).Face}");
                Require(At(receiving,rear) && receiving.Detail.Left==1 && receiving.Detail.Partner==rig &&
                    receiving.Detail.Mode==FieldOp.Transfer && receiving.Cargo==0 && Packet(rig).Cargo==first,
                    "Thimble received material before physical handoff");
                Order(d,seat,Maneuver.Stop,rider);
                Advance(d,2);
                Require(A(rig).Detail.Mode==FieldOp.None && A(rider).Detail.Partner==0 &&
                    A(rig).Cargo==first && A(rider).Cargo==0,"Interrupted transfer lost or duplicated load");
                Order(d,seat,Maneuver.Operate,rig,transfer,rider);
                Until(d,90,()=>d.HarvestSample(rig).Left==1,"Handoff could not restart");
                int lostCarrier=rider;
                var raider=IndustrialRaid(d,seat,rider,reach,ingressTrip);
                Require(A(rig).Cargo==first && A(rig).Detail.Partner==0 && A(rig).Detail.Left==0 &&
                    A(rig).Crew.Credits==0 && Refused(Maneuver.Operate,rig,transfer,rider),
                    "Killed Thimble took material or awarded service at handoff");
                WithdrawIndustrialRaider(d,seat,raider,beforeNext:true);
                rider=TrainIndustrialCollector(d,seat,depot,Hull.Thimble);
                int replacementDeadline=d.Tick+1800;
                if(fixedEast)
                {
                    var entry=(firstIngress.X,firstIngress.Y);
                    var empty=Packet(rider);
                    var replacementView=V();
                    var sifter=Packet(rig);
                    string replacementOffer=RidgeActions.HarvestNeed(replacementView,sifter,FieldOp.Transfer,rider);
                    Require(!replacementView.Wrecks.Any(w=>w.Id==lostCarrier),
                        "The failed handoff unexpectedly left a solid carrier wreck");
                    if(replacementOffer.Length!=0)
                    {
                        var witness=new Stack<(int X,int Y)>(ingressTrip!.Skip(1).Reverse());
                        var facts=new RidgeHarvestFacts(replacementView);
                        var rearFace=RidgeConvoy.Door(new RidgeSite(sifter),Hull.Thimble,3);
                        var approach=RidgeActions.ToChute(null,replacementView.Layout,new RidgeSite(sifter),Hull.Thimble,
                            empty.X,empty.Y,rearFace.X,rearFace.Y,empty.Heading,null);
                        bool witnessSafe=FrontierCampus.Safe(replacementView,empty.Speed,entry.X,entry.Y,witness);
                        bool approachSafe=approach!=null && FrontierCampus.Safe(replacementView,empty.Speed,empty.X,empty.Y,approach);
                        Require(!d.Apply(seat,new Directive(Maneuver.Operate,rig,transfer,rider),out var denied) &&
                            denied.Stage==RidgeOrderStage.Refused && SeatPacket(replacementView).SequenceEqual(SeatPacket(V())),
                            "Refused replacement approach changed the loaded Sifter or empty carrier");
                        throw new InvalidOperationException($"Replacement {rider} at {(empty.X,empty.Y)} heading {empty.Heading}, " +
                            $"prior ingress {entry} heading {firstIngress.Heading}, rear {rearFace}: {replacementOffer} " +
                            $"(raider at {d.PassageLocation(raider.Gun)}, original route safe={witnessSafe}, " +
                            $"rear reserved={facts.Taken(empty,sifter,rearFace.X,rearFace.Y)}, " +
                            $"rear fits={RidgeConvoy.Fits(replacementView.Layout,Hull.Thimble,rearFace.X,rearFace.Y)}, " +
                            $"rear visible={replacementView.Layout.Visible(rearFace.X,rearFace.Y,sifter.X,sifter.Y)}, " +
                            $"route found={approach!=null}, route safe={approachSafe})");
                    }
                    EastStandingProgress($"replacement Thimble {rider} has an admitted rear approach at tick {d.Tick}");
                }
                Order(d,seat,Maneuver.Operate,rig,transfer,rider);
                Until(d,replacementDeadline-d.Tick,()=>d.HarvestSample(rider).Cargo!=0,"Replacement Thimble could not collect");
                Require(A(rig).Cargo==0 && A(rider).Cargo==first && A(rider).CargoKind==1 &&
                    Packet(rig).Detail.Charge==d.Tick && d.HarvestSample(rider).Source==node &&
                    V().DeliveredRare==0,"Transfer minted, lost or refined material");
                var loaded=A(rider);
                var source=A(rig);
                int clearance=d.Scale.Gap(loaded.Kind,source.Kind);
                long sx=(long)loaded.X-source.X,sy=(long)loaded.Y-source.Y;
                bool rearWitness=recordBranches && situation=="industrial-east-sifter";
                if(rearWitness)
                {
                    Require(sx*sx+sy*sy<(long)clearance*clearance,"East Sifter must load inside the actual turning envelope");
                    d.CheckIndustrialChuteRetry(rider,rig,exhausted:false);
                }
                if(sx*sx+sy*sy<(long)clearance*clearance)
                {
                    var exit=d.OrderedNorth(rider);
                    Require(exit.Length>0,"Loaded Thimble at the rear chute has no departure leg");
                    var firstMove=exit[0];
                    long dx=(long)firstMove.X-loaded.X,dy=(long)firstMove.Y-loaded.Y;
                    long x=(long)firstMove.X-source.X,y=(long)firstMove.Y-source.Y;
                    Require(sx*dx+sy*dy>0 && x*x+y*y>=(long)clearance*clearance &&
                        RidgeHeading.SameAxis(RidgeConvoy.Bearing(firstMove.X-loaded.X,firstMove.Y-loaded.Y),loaded.Heading),
                        "Loaded Thimble must reverse beyond the Sifter's turning clearance before a pivot");
                }
            }
            else
            {
                Require(load.Detail.Charge==d.Tick,"Sluice did not mark its committed scoop");
                Order(d,seat,Maneuver.Stop,rig);
                Advance(d,Duel.Rate);
                Require(A(rig).Cargo==first && A(rig).State==Work.Idle && V().Delivered==0 &&
                    RidgeActions.HarvestNeed(V(),A(rig),FieldOp.Unload,0)=="","Held load was lost");
                Order(d,seat,Maneuver.Operate,rig,(int)FieldOp.Unload);
            }

            int stock=V().Stock,premium=V().Rare;
            // The working face determines the nearer depot. Destroy the
            // assigned receiver, and require the other actual paid building.
            int receiver=d.HarvestSample(rider).Receiver;
            Require(A(rider).State==Work.Return && (receiver==depot || receiver==backup),"Wrong original receiver");
            if(receiver==backup) (backup,depot)=(depot,backup);
            var route=A(rider);
            Require((route.TargetX,route.TargetY)==RidgeConvoy.Door(new RidgeSite(A(depot)),route.Kind,
                d.HarvestSample(rider).Face),"Carrier not aimed at the assigned door");
            if(seat==1 && far && !recordBranches)
            {
                var roads=V().Layout;
                var surviving=roads.WithSites(roads.Structures.Where(site=>site.Id!=depot).ToArray(),roads.Supports);
                var receiverSite=new RidgeSite(A(backup));
                RidgeSite Field(int id)
                {
                    var seam=surviving.Site(id);
                    return IndustrialField(surviving,seat,id,seam.X,seam.Y);
                }
                Require(IndustrialApproach(surviving,receiverSite,Hull.Thimble,Field(node),plan:false).HasValue &&
                    IndustrialApproach(surviving,receiverSite,Hull.Thimble,Field(inputs.Alloy),plan:false,
                        maxDistance:IndustrialLateServiceRange(cfg,rare:false)).HasValue,
                    $"Actual rare recipient {depot} would leave depot {backup} without the required post-raid service on {roads.Code}");
                EastStandingProgress($"loaded Thimble selected depot {depot}; surviving depot {backup} has both required service legs");
            }
            return new IndustrialRerouteInputs(d.Tick,seat,worker,rig,rider,node,far ? inputs.Alloy : inputs.Rare,
                depot,backup,stock,premium);
        }

        private static IndustrialLateInputs FinishIndustrialReroute(Duel d,IndustrialRerouteInputs inputs,
            string situation,bool recordBranches)
        {
            var (_,seat,run)=IndustrialCollector(situation);
            bool far=run!=CollectorRun.Sluice;
            bool trace=seat==1 && far && !recordBranches;
            var side=far ? Side.FarShore : Side.Custodians;
            var cfg=d.Config;
            var (_,_,worker,rig,rider,node,peer,depot,backup,stock,premium)=inputs;
            int raw=cfg.Load(far)+(far ? 2 : -1),first=Math.Min(raw,cfg.Load(far));
            DuelView V()=>d.View(seat);
            Contact A(int actor)=>Actor(d,seat,actor);
            Contact Packet(int actor)=>ShelterPacket(d,seat).Units.Single(c=>c.Id==actor);
            bool Refused(Maneuver action,int actor,int x)=>!d.Apply(seat,new Directive(action,actor,x));
            int reach=cfg.Range(Hull.Heavy)+FrontierCampus.ReactionSeconds*cfg.Speed(far ? Hull.Thimble : Hull.Sluice,side);
            using var timing=recordBranches || trace ? Scenario.TimedGameplay(d,"receiver-loss-and-delivery") : default;
            if(trace) EastStandingProgress($"before receiver loss at tick {d.Tick}, {d.IndustrialReceiverState(rider,backup)}");
            var attacker=IndustrialRaid(d,seat,depot,reach,trace:trace);
            if(trace) EastStandingProgress($"receiver lost at tick {d.Tick}, {d.IndustrialReceiverState(rider,backup)}");
            Require(Packet(rider).Cargo==first && (d.HarvestSample(rider).Receiver==backup ||
                    d.HarvestSample(rider).Receiver<0 && A(rider).Standby==Standby.NoLane) &&
                V().Stock==stock && V().Rare==premium,"Destroyed receiver settled or duplicated a load");
            WithdrawIndustrialRaider(d,seat,attacker);
            if(trace) EastStandingProgress($"raider withdrawal ordered at tick {d.Tick}; waiting for backup {backup}");
            Until(d,1800,()=>d.HarvestSample(rider).Receiver==backup,"No route to the surviving paid depot");
            if(trace) EastStandingProgress($"backup assigned at tick {d.Tick}; waiting for the first physical credit");
            Require(Packet(rider).Cargo==first && V().Stock==stock && V().Rare==premium,
                "Rerouting credited or discarded the undelivered load");
            try { Until(d,2400,()=>d.HarvestSample(rider).Cargo==0,"No delivery to backup"); }
            catch(InvalidOperationException error) when(ReferenceEquals(error.Data["Match"],d))
            {
                throw Scenario.Timeout(d,$"delivery to backup; {d.IndustrialReceiverState(rider,backup)}");
            }
            Require(Enumerable.Range(0,RidgeSite.Faces).Any(i=>At(A(rider),
                RidgeConvoy.Door(new RidgeSite(A(backup)),A(rider).Kind,i))),"Credit away from receiver");
            if(trace) EastStandingProgress($"first rare credit settled at tick {d.Tick}; waiting for the final partial load");
            if(far)
            {
                Require(A(rig).Cargo==raw-first && A(rig).Detail.Partner==rider && V().DeliveredRare==first*125/100,
                    "Standing Sifter did not prepare the second load");
                int deadline=d.Tick+3600;
                if(recordBranches && situation=="industrial-east-sifter")
                {
                    Until(d,deadline-d.Tick,()=>d.HarvestSample(rider).Cargo>0,"Exhausted Sifter never released its last load");
                    Require(d.HarvestSample(rider).Cargo==raw-first && d.HarvestSample(rider).Source==node &&
                        A(rig).Cargo==0 && V().DeliveredRare==first*125/100,"Exhausted Sifter changed the queued cargo");
                    d.CheckIndustrialChuteRetry(rider,rig,exhausted:true);
                }
                Until(d,deadline-d.Tick,()=>d.HarvestCredits(rider)==2,"Last partial load never reached depot");
            }
            Advance(d,Duel.Rate);
            int credit=raw*125/100,fraction=raw*125%100;
            var end=V();
            Require(A(rig).State==Work.Idle && A(rig).Detail.Partner==0 && A(rider).Cargo==0 &&
                A(rider).Crew.Lineage==rider && A(rider).Crew.Credits==(far ? 2 : 1) &&
                A(rig).Crew.Lineage==rig && A(rig).Crew.Credits==(far ? 2 : 1) &&
                end.Stock==stock+(far ? 0 : credit) && end.Rare==premium+(far ? credit : 0) &&
                (far ? end.RareFraction : end.AlloyFraction)==fraction &&
                (far ? end.DeliveredRare : end.Delivered)==credit && (far || A(rider).Detail.Charge==0) &&
                Refused(Maneuver.Operate,rider,(int)FieldOp.Unload),"Final fractional receipt or release");
            if(recordBranches && seat==1 && !far)
            {
                int remote=peer;
                Require(RidgeStanding.SupplyReason(end,remote)=="" &&
                    RidgeActions.HarvestReason(end,A(rig),remote)=="No open approach for this collector.",
                    "The distant surveyed rare must preserve the physical approach refusal");
                var before=SeatPacket(end);
                Require(!d.Apply(seat,new Directive(Maneuver.Gather,rig,remote),out var rejected) &&
                    rejected.Stage==RidgeOrderStage.Refused && rejected.Reason==RidgeReason.Unavailable &&
                    before.SequenceEqual(SeatPacket(V())),"A refused remote haul changed the Sluice state");
            }
            Console.WriteLine($"PASS bank {seat} {side} paid collectors, interrupted scoop and delivery, {raw} raw, {credit}.{fraction:00} refined");
            return new IndustrialLateInputs(d.Tick,seat,worker,rider,peer,
                backup,end.DeliveredRare,end.Rare,end.Stock);
        }

        private const string EastIndustrialReroute="industrial-east-standing-reroute";

        internal static (Duel Game,IndustrialRerouteInputs Inputs) AuthorEastIndustrialReroute()
        {
            const string primary="industrial-east-sifter";
            var (d,opened)=AuthorIndustrialCollector(primary,forLate:true);
            var inputs=IndustrialReroutePrefix(d,opened,primary,recordBranches:false) ??
                throw new InvalidOperationException("Missing paid standing Thimble before the receiver raid");
            Require(AtEastIndustrialRerouteCut(d,inputs),"Paid standing Thimble did not reach its loaded pre-raid cut");
            return (d,inputs);
        }

        internal static bool AtEastIndustrialRerouteCut(Duel d,IndustrialRerouteInputs inputs)
        {
            if(inputs.Tick!=d.Tick || !d.StagedSource || !d.AllActiveSeatsReady || !d.Participants.Paired || d.Solo ||
                d.Winner!=RidgeOutcome.Playing || d.SourceSeed!=IndustrialSeed || inputs.Seat!=1 ||
                inputs.Node!=EastStandingRare || inputs.Peer!=EastStandingAlloy || inputs.Receiver==inputs.Backup ||
                !d.Config.Equals(IndustrialHarvestRules())) return false;
            var report=d.View(inputs.Seat);
            bool Depot(int id) => report.ReportedContact(id) is {Kind:Hull.Depot,Seat:1,BuildTicks:0,Health:>0};
            if(report.Layout.Code!="A8D8C49D" || report.Own!=Side.FarShore ||
                report.Stock!=inputs.Stock || report.Rare!=inputs.Premium || report.DeliveredRare!=0 || report.Delivered!=0 ||
                !Depot(inputs.Receiver) || !Depot(inputs.Backup) ||
                report.ReportedContact(inputs.Worker) is not {Kind:Hull.Worker,Seat:1} ||
                report.ReportedContact(inputs.Rig) is not {Kind:Hull.Sifter,Seat:1} rig ||
                report.ReportedContact(inputs.Carrier) is not {Kind:Hull.Thimble,Seat:1,State:Work.Return} carrier ||
                rig.Detail.Partner!=carrier.Id || carrier.Detail.Partner!=rig.Id ||
                rig.Cargo!=0 || rig.Crew.Credits!=1 || carrier.Crew.Credits!=0) return false;
            var load=d.HarvestSample(carrier.Id);
            return load.Receiver==inputs.Receiver && load.Source==inputs.Node && load.Cargo==d.Config.Load(true) &&
                carrier.CargoKind==1 && (uint)load.Face<RidgeSite.Faces &&
                (carrier.TargetX,carrier.TargetY)==RidgeConvoy.Door(new RidgeSite(report.ReportedContact(inputs.Receiver)!),
                    Hull.Thimble,load.Face) && d.OrderedNorth(carrier.Id).Length>0;
        }

        private static void RunEastIndustrialStanding()
        {
            var (d,inputs)=Scenario.Situation.Load<IndustrialRerouteInputs>(EastIndustrialReroute,startGameplay:false);
            var ground=d.CheckpointTerrain.DepositGround();
            var cut=d.Recording!.Capture().Window(d.Tick,d.Tick,ground);
            var intact=Scenario.Fork(cut,cut.EndTick,openingTerrain:ground);
            Scenario.Situation.CompareBranch(EastIndustrialReroute,intact,"receiver-intact");
            using(Scenario.TimedGameplay(intact,"receiver-intact"))
            {
                var carrier=Actor(intact,inputs.Seat,inputs.Carrier);
                var start=(carrier.X,carrier.Y);
                Until(intact,Duel.Rate,()=>!At(Actor(intact,inputs.Seat,inputs.Carrier),start),
                    "Control carrier never left its rear bay while its paid receiver survived");
                var view=intact.View(inputs.Seat);
                var load=intact.HarvestSample(inputs.Carrier);
                Require(view.ReportedContact(inputs.Receiver) is {Health:>0} && load.Receiver==inputs.Receiver &&
                    load.Cargo==carrier.Cargo && view.Stock==inputs.Stock && view.Rare==inputs.Premium &&
                    view.DeliveredRare==0,"Intact receiver control rerouted or credited cargo before arrival");
            }
            var standing=FinishIndustrialReroute(d,inputs,"industrial-east-sifter",recordBranches:false);
            using var timing=Scenario.TimedGameplay(d,"standing-alloy-deliveries");
            ObserveIndustrialOre(d,standing.Seat,standing.Worker,standing.Node,Hull.Thimble);
            d.HarvestRemainder(standing.Node,d.Config.Load(false)+1);
            CheckIndustrialStandingTrip(d,standing);
        }

        internal static (Duel Game,IndustrialLateInputs Inputs) AuthorIndustrialLate(bool rare,int seat=0)
        {
            string primary=(seat,rare) switch
            {
                (0,true)=>"industrial-west-sluice",
                (0,false)=>"industrial-west-sifter",
                (1,true)=>"industrial-east-sluice",
                _=>throw new ArgumentOutOfRangeException(nameof(seat))
            };
            var (d,opened)=AuthorIndustrialCollector(primary,forLate:seat==1);
            var inputs=IndustrialPrimary(d,opened,primary,recordBranches:false) ??
                throw new InvalidOperationException("Missing legal paid industrial prefix.");
            ObserveIndustrialOre(d,inputs.Seat,inputs.Worker,inputs.Node,rare ? Hull.Sluice : Hull.Thimble);
            d.HarvestRemainder(inputs.Node,rare ? 2 : d.Config.Load(false)+1);
            if(rare)
            {
                IndustrialGather(d,inputs.Seat,inputs.Carrier,inputs.Node);
                Until(d,4200,()=>d.HarvestSample(inputs.Carrier).Cargo==2 && d.HarvestArrival(inputs.Carrier),
                    "Loaded Sluice never reached the last delivery step");
            }
            return (d,inputs with { Tick=d.Tick });
        }

        internal static bool AtIndustrialLateCut(Duel d,IndustrialLateInputs inputs,bool rare,int seat=0)
        {
            if(d.Tick!=inputs.Tick || d.Tick<=0 || !d.StagedSource || !d.AllActiveSeatsReady ||
                !d.Participants.Paired || d.Solo || d.Winner!=RidgeOutcome.Playing || inputs.Seat!=seat ||
                !d.Config.Equals(IndustrialHarvestRules()) ||
                (seat==1 ? !EastIndustrialLateSurveys.Any(board=>d.SourceSeed==board.Seed &&
                    d.ResourceFixtureMap.Span==(board.Compact ? RidgeMap.CompactInset : 0)) : d.SourceSeed!=(rare ? 671 : 615)) ||
                (uint)inputs.Node>=d.ResourceFixtureMap.DrySites ||
                IsRare(d.ResourceFixtureMap.DepositClass(inputs.Node).Type)!=rare) return false;
            var view=d.View(inputs.Seat);
            var rival=d.View(1-seat);
            if(seat==1 && !rare && (view.Layout.Code!="A8D8C49D" || inputs.Node!=EastStandingAlloy)) return false;
            if(view.Stock!=inputs.Stock || view.Rare!=inputs.Premium || view.DeliveredRare!=inputs.DeliveredRare ||
                view.Own!=(rare ? Side.Custodians : Side.FarShore) || rival.Own==view.Own ||
                !view.Layout.SameSurvey(rival.Layout) ||
                view.ReportedContact(inputs.Worker) is not {Kind:Hull.Worker} worker || worker.Seat!=seat ||
                view.ReportedContact(inputs.Backup) is not {Kind:Hull.Depot,BuildTicks:0} receiver || receiver.Seat!=seat ||
                view.ReportedContact(inputs.Carrier) is not Contact carrier || carrier.Seat!=seat ||
                carrier.Crew.Lineage!=inputs.Carrier || carrier.Detail.Partner!=0) return false;
            if(rival.ReportedContact(inputs.Carrier) is Contact disclosed &&
                (disclosed.Cargo!=0 || disclosed.Detail.Partner!=0 || disclosed.Detail.Target!=0 ||
                 disclosed.Detail.Left!=0 || disclosed.Detail.Total!=0 || disclosed.Detail.Charge!=0)) return false;
            var load=d.HarvestSample(inputs.Carrier);
            return rare ? carrier.Kind==Hull.Sluice && carrier.State==Work.Return && carrier.Crew.Credits==1 &&
                inputs.Premium==0 && inputs.DeliveredRare==0 && load.Cargo==2 && load.Source==inputs.Node &&
                load.Receiver==inputs.Backup && d.HarvestArrival(inputs.Carrier) :
                carrier.Kind==Hull.Thimble && carrier.State==Work.Idle && carrier.Crew.Credits==2 && load.Cargo==0 &&
                view.Delivered==0 && inputs.DeliveredRare==inputs.Premium && inputs.DeliveredRare>0 &&
                view.Remaining[inputs.Node]==d.Config.Load(false)+1 && RidgeStanding.SupplyReason(view,inputs.Node)=="";
        }

        private static void RunIndustrialLate(bool rare,int seat=0)
        {
            if(seat==1 && !rare) { RunEastIndustrialStanding(); return; }
            string id=(seat==1 ? "industrial-east-" : "industrial-")+(rare ? "lethal-arrival" : "standing-thimble");
            var (d,inputs)=Scenario.Situation.Load<IndustrialLateInputs>(id);
            int carrier=inputs.Carrier,node=inputs.Node;
            if(rare)
            {
                var atDoor=d.HarvestAtDoor(carrier);
                IndustrialRaid(d,seat,carrier,0);
                Require(atDoor(),"Sluice was killed away from the delivery face");
                Advance(d,Duel.Rate);
                var lost=d.View(seat);
                Require(lost.DeliveredRare==0 && lost.Rare==inputs.Premium && lost.Stock==inputs.Stock,
                    "Lethal arrival credited the cargo");
                Console.WriteLine($"PASS lethal Sluice arrival at paid depot {inputs.Backup} kept the two raw units uncredited");
                return;
            }
            CheckIndustrialStandingTrip(d,inputs);
        }

        private static void CheckIndustrialStandingTrip(Duel d,IndustrialLateInputs inputs)
        {
            int seat=inputs.Seat,carrier=inputs.Carrier,node=inputs.Node;
            int credit=(d.Config.Load(false)+1)*125;
            Order(d,seat,Maneuver.Operate,carrier,(int)FieldOp.Survey);
            var busy=d.View(seat);
            Require(RidgeActions.HarvestReason(busy,Actor(d,seat,carrier),node)=="Stop the current assignment first." &&
                !d.Apply(seat,new Directive(Maneuver.Gather,carrier,node),out var denied) &&
                denied.Stage==RidgeOrderStage.Refused && denied.Reason==RidgeReason.Unavailable &&
                SeatPacket(busy).SequenceEqual(SeatPacket(d.View(seat))),"A working surveyor was reassigned");
            Until(d,900,()=>Actor(d,seat,carrier).Detail.Deployed,"Survey never completed");
            var survey=Actor(d,seat,carrier);
            IndustrialGather(d,seat,carrier,node);
            Until(d,6500,()=>d.HarvestCredits(carrier)==survey.Crew.Credits+2,"Standing Thimble haul stalled");
            var final=d.View(seat);
            var after=ShelterPacket(d,seat).Units.Single(c=>c.Id==carrier);
            Require(after.Detail.Deployed && (after.Detail.SurveyX,after.Detail.SurveyY)==(survey.X,survey.Y) &&
                after.Crew.Lineage==survey.Crew.Lineage && after.Crew.Credits==survey.Crew.Credits+2 &&
                after.Cargo==0 && after.State==Work.Idle && final.Delivered==credit/100 &&
                final.DeliveredRare==inputs.DeliveredRare && final.Stock==inputs.Stock+credit/100 &&
                final.AlloyFraction==credit%100,"Standing haul lost survey, qualification or material");
            var exhausted=SeatPacket(final);
            Require(final.Remaining[node]==0 && !d.Apply(seat,new Directive(Maneuver.Gather,carrier,node)) &&
                !d.Apply(seat,new Directive(Maneuver.Operate,carrier,(int)FieldOp.Unload)) &&
                exhausted.SequenceEqual(SeatPacket(d.View(seat))),"Depleted stock or consumed cargo remained actionable");
            Console.WriteLine($"PASS standing Thimble {carrier} kept its survey through two paid alloy loads and refused spent cargo");
        }
    }
}
