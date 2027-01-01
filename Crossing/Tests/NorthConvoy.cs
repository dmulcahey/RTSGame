#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Three paid installations. No control may borrow another deck's
        // geometry, a spare permit or an undisclosed footing from the host.
        public static void NorthConvoy()
        {
            foreach(var family in NorthConvoyFamilies()) Scenario.Probe(family.Test,family.Name);
        }

        internal static IEnumerable<Checks.Family> NorthConvoyFamilies()
        {
            foreach(bool compact in new[]{false,true})
            foreach(int seat in new[]{0,1})
                yield return Checks.Family.Probe(()=>CheckNorthConvoy(compact,seat),
                    $"DuelChecks.TrailChecks.NorthConvoy.{(compact ? "Compact" : "Wide")}.{seat}");
        }

        internal sealed record TrailPoint(int X,int Y)
        {
            internal TrailPoint((int X,int Y) point) : this(point.X,point.Y) { }
            internal (int X,int Y) Position => (X,Y);
        }

        internal sealed record NorthConvoyInputs(bool Compact,int Seat,int Worker,int Guard,int Link,
            TrailPoint Start,TrailPoint End,TrailPoint Escort,int[] Chosen);

        private const int NorthConvoyPermits=3;

        private static RidgeConfig NorthConvoyRules()
        {
            Require(RiverSettings().TrySet(GridField("outerLimit"),NorthConvoyPermits,out var config),"Three field permits");
            return config;
        }

        internal static (Duel Game,NorthConvoyInputs Inputs) AuthorNorthConvoy(bool compact,int seat)
        {
            const int permits=NorthConvoyPermits;
            var cfg=NorthConvoyRules();
            var survey=PassageBoard(m=>m.FieldCount>=permits,"three field permits",compact,compact ? 119 : 68231);
            var d=CrossingMatch(Scenario.Situation.Proposals(survey),cfg);
            var view=d.View(seat);
            var map=view.Layout;
            int sign=seat==0 ? -1 : 1;
            bool Free(int i)
            {
                var pair=map.Spans[i];
                var stand=CrewStand(map,i,seat);
                return map.CanBridge(i,pair.Y,pair.TY) && d.OpenProjectStand(Hull.Worker,stand.X,stand.Y);
            }
            var slots=Enumerable.Range(map.PublicCount,map.FieldCount).Where(Free).ToArray();
            Require(slots.Length>=permits,"Missing independent, legal service faces on "+map.Code);
            // Find a full run through the physical deck plus the dry
            // approach, keeping the original 40 m minimum in both widths.
            (int Link,(int X,int Y) Start,(int X,int Y) End,(int X,int Y) Guard) Lane()
            {
                foreach(int i in slots)
                {
                    var p=map.Spans[i];
                    var preview=map.WithGround(map.OpenMask.With(i),i,p.Y,map.ClearedMask,farY:p.TY);
                    var foot=map.BridgeAnchor(i,seat);
                    var far=map.BridgeAnchor(i,1-seat);
                    var stand=CrewStand(map,i,seat);
                    int spacing=map.Scale.Gap(Hull.Patrol,Hull.Worker)+RidgeSite.Access;
                    (int X,int Y) Extend((int X,int Y) at,int mm)=>
                        (at.X+(int)Math.Round(mm*p.Cos),at.Y+(int)Math.Round(mm*p.Sin));
                    int clearance=map.Scale.Service(Hull.Worker)+map.Scale.Gap(Hull.Worker,Hull.Worker);
                    int minimum=Math.Max(clearance,(int)Math.Ceiling((40000-p.Length)/2));
                    for(int offset=minimum;offset<=minimum+4*RidgeMap.ReliefPitch;offset+=RidgeMap.ReliefPitch/8)
                    {
                        var a=Extend(foot,sign*offset);
                        var b=Extend(far,-sign*offset);
                        var guard=Extend(a,sign*spacing);
                        if(map.RiverWet(a.X,a.Y) || map.RiverWet(b.X,b.Y) ||
                            !d.OpenProjectStand(Hull.Worker,a.X,a.Y) || !d.OpenProjectStand(Hull.Patrol,guard.X,guard.Y) ||
                            !RidgeConvoy.Clear(preview,Hull.Worker,a.X,a.Y,b.X,b.Y) ||
                            !RidgeConvoy.Clear(preview,Hull.Patrol,guard.X,guard.Y,b.X,b.Y) ||
                            RidgeConvoy.Clear(map,Hull.Worker,a.X,a.Y,b.X,b.Y) ||
                            !RidgeConvoy.Fits(preview,Hull.Worker,stand.X,stand.Y)) continue;
                        return (i,a,b,guard);
                    }
                }
                throw new InvalidOperationException($"No supported paid convoy lane on {map.Code} for seat {seat}");
            }
            var (link,here,there,escort)=Lane();
            int worker=d.StageCrossingActor(seat,Hull.Worker,here.X,here.Y,true);
            int guard=d.StageCrossingActor(seat,Hull.Patrol,escort.X,escort.Y);
            var chosen=slots.Where(i=>i!=link).Take(permits-1).Append(link).ToArray();
            return (d,new NorthConvoyInputs(compact,seat,worker,guard,link,new(here),new(there),new(escort),chosen));
        }

        internal static bool AtNorthConvoyCut(Duel d,NorthConvoyInputs input,bool compact,int seat)
        {
            if(input.Compact!=compact || input.Seat!=seat || d.Tick!=0 || d.Solo ||
                !d.StagedSource || !d.AllActiveSeatsReady || !d.Config.Equals(NorthConvoyRules()) ||
                input.Start==null || input.End==null || input.Escort==null ||
                input.Chosen is not { Length:NorthConvoyPermits } || input.Chosen.Distinct().Count()!=NorthConvoyPermits ||
                input.Chosen[^1]!=input.Link) return false;
            var view=d.View(seat);
            var map=view.Layout;
            if((map[0]!=0)!=compact || view.Stock!=d.Config.StartAlloy ||
                input.Chosen.Any(slot=>slot<map.PublicCount || slot>=map.SpanCount || map.Open(slot) ||
                    !map.CanBridge(slot,map.SpanNearY(slot),map.SpanFarY(slot)))) return false;
            var p=map.Spans[input.Link];
            var preview=map.WithGround(map.OpenMask.With(input.Link),input.Link,p.Y,map.ClearedMask,farY:p.TY);
            return view.ReportedContact(input.Worker) is { Kind:Hull.Worker,Cargo:7 } worker && worker.Seat==seat &&
                (worker.X,worker.Y)==input.Start.Position &&
                view.ReportedContact(input.Guard) is { Kind:Hull.Patrol,EscortId:0 } guard && guard.Seat==seat &&
                (guard.X,guard.Y)==input.Escort.Position &&
                !RidgeConvoy.Clear(map,Hull.Worker,input.Start.X,input.Start.Y,input.End.X,input.End.Y) &&
                RidgeConvoy.Clear(preview,Hull.Worker,input.Start.X,input.Start.Y,input.End.X,input.End.Y) &&
                RidgeConvoy.Clear(preview,Hull.Patrol,input.Escort.X,input.Escort.Y,input.End.X,input.End.Y);
        }

        private static void VerifyTrailCutOpening(Duel d,RecordedMatch cut,int inputs)
        {
            Require(cut.StartTick==0 && cut.EndTick==d.Tick && cut.InputCount==inputs &&
                cut.Staged && !cut.StagedAtStart,"Trail cut lost its original captured opening");
            for(int seat=0;seat<2;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Origin==InputOrigin.Player && ready.Seat==seat && ready.Tick==0 &&
                    ready.Accepted && ready.Order.Same(Ready),"Trail cut lost an original readiness order");
            }
        }

        private static void VerifyTrailPlacement(RecordedMatch cut,int index,int tick)
        {
            var placed=cut.Input(index);
            Require(placed.Origin==InputOrigin.Fixture && placed.Seat==-1 && placed.Tick==tick &&
                placed.Accepted && placed.Data!=null,"Trail cut lost a physical placement fixture");
        }

        internal static void VerifyNorthConvoyHistory(Duel d,RecordedMatch cut)
        {
            VerifyTrailCutOpening(d,cut,4);
            VerifyTrailPlacement(cut,2,0);
            VerifyTrailPlacement(cut,3,0);
        }

        // Intersect a real step with the oriented midline without using
        // TidalSpan.Along or the world's X coordinate as the crossing axis.
        private static (int X,int Y)? TrailDeckMidline(RidgeMap.TidalSpan deck,
            (int X,int Y) from,(int X,int Y) to,int direction=0)
        {
            long axisX=deck.TX-deck.X,axisY=deck.TY-deck.Y;
            long axisSquared=axisX*axisX+axisY*axisY;
            long Side((int X,int Y) p)=>2*((p.X-deck.X)*axisX+(p.Y-deck.Y)*axisY)-axisSquared;
            long a=Side(from),b=Side(to);
            if(a==b || a!=0 && b!=0 && Math.Sign(a)==Math.Sign(b) ||
                direction!=0 && (direction*a<=0 || direction*b>0)) return null;
            double t=(double)a/(a-b);
            double x=from.X+(to.X-from.X)*t,y=from.Y+(to.Y-from.Y)*t;
            double cross=(y-deck.Y)*axisX-(x-deck.X)*axisY;
            return cross*cross<=((double)deck.HalfWidth*deck.HalfWidth)*axisSquared
                ? ((int)Math.Round(x),(int)Math.Round(y)) : null;
        }

        private static string TrailRouteReadback(RidgeMap map,(int X,int Y) start,(int X,int Y)[] steps)
        {
            var portals=new List<int>();
            foreach(int slot in map.OpenMask)
            {
                var deck=map.Deck(slot);
                var from=start;
                foreach(var step in steps)
                {
                    if(TrailDeckMidline(deck,from,step)!=null) { portals.Add(slot); break; }
                    from=step;
                }
            }
            return $"turns={steps.Length}, head=[{string.Join(" ",steps.Take(4))}], " +
                $"end={steps.LastOrDefault()}, observedMidlines=[{string.Join(",",portals.Take(8))}]/{portals.Count}";
        }

        private static void CheckNorthConvoy(bool compact,int seat)
        {
            string width=compact ? "compact" : "wide";
            var (d,input)=Scenario.Situation.Load<NorthConvoyInputs>($"trail-north-convoy-{width}-{seat}",startGameplay:false);
            var cfg=d.Config;
            var view=d.View(seat);
            var map=view.Layout;
            var here=input.Start.Position;
            var there=input.End.Position;
            int sign=seat==0 ? -1 : 1;
            int link=input.Link,worker=input.Worker,guard=input.Guard;
            var chosen=input.Chosen;
            using var gameplay=Scenario.TimedGameplay(d,"north-convoy");
            var expected=map.OpenMask;
            int engineer=-1;
            foreach(int slot in chosen)
            {
                var pair=map.Spans[slot];
                var limits=map.BridgeBand(slot);
                Require(!map.BridgeCoordinate(slot,limits.Min-1,pair.TY) &&
                    !map.BridgeCoordinate(slot,pair.Y,limits.Max+1),"Unsurveyed field bearing");
                foreach(int other in chosen.Where(j=>j!=slot))
                    Require(!map.DecksOverlap(slot,pair.Y,pair.TY,other,map.SpanNearY(other),map.SpanFarY(other)),
                        "Overlapping field installations");
                var face=CrewStand(map,slot,seat);
                int crew=d.StageCrossingActor(seat,Hull.Worker,face.X,face.Y);
                if(slot==link) engineer=crew;
                CheckPermit(d,seat,RidgeBridgePermit.Place(map,crew,slot,pair.Y,pair.TY),true);
                expected=expected.With(slot);
            }
            int paid=NorthConvoyPermits*cfg.BridgePrice(view.Own,true);
            Advance(d,cfg.BridgeTicks(view.Own,true));
            var state=ShelterPacket(d,seat);
            Require(state.Stock==view.Stock-paid && state.Layout.OpenMask==expected &&
                chosen.All(i=>state.Layout.Open(i) && state.Layout.BridgeAnchor(i,0)==map.BridgeAnchor(i,0) &&
                    state.Layout.BridgeAnchor(i,1)==map.BridgeAnchor(i,1)) &&
                state.Layout.Clear(here.X,here.Y,there.X,there.Y) &&
                !d.Apply(seat,RidgeBridgePermit.Place(map,engineer,link,map.SpanNearY(link)+1,map.SpanFarY(link))),
                "Field crossing changed its quote, opening or surveyed bearings");
            var deck=state.Layout.Deck(link);
            var stand=CrewStand(map,link,seat);
            var rest=new[]{1,-1}.Select(side=>
                (X:stand.X-(int)Math.Round(side*deck.Sin*5000),Y:stand.Y+(int)Math.Round(side*deck.Cos*5000)))
                .First(p=>d.OpenForStage(engineer,p.X,p.Y));
            March(d,seat,engineer,rest);
            Until(d,Duel.Rate*20,()=>At(Actor(d,seat,engineer),rest),"Engineer could not clear landing");

            Order(d,seat,Maneuver.Escort,guard,worker);
            March(d,seat,worker,there);
            int depart=d.Tick;
            var initialRoute=d.OrderedNorth(worker);
            int speed=cfg.Speed(Hull.Worker,view.Own);
            double run=Math.Sqrt(Math.Pow(there.X-here.X,2)+Math.Pow(there.Y-here.Y,2));
            int budget=Duel.Rate*((int)Math.Ceiling(run/speed)+12),maxGap=0;
            int clearance=map.Scale.Gap(Hull.Worker,Hull.Patrol);
            int courierTick=-1,escortTick=-1,physicalCourier=-1,physicalEscort=-1;
            int centreExit=-1,partialExit=-1,parkedExit=-1;
            int wall=map.Scale.Wall(Hull.Patrol);
            long axisX=deck.TX-deck.X,axisY=deck.TY-deck.Y;
            long footprint=(Math.Abs(axisX)+Math.Abs(axisY))*wall;
            double crossLimit=deck.HalfWidth*Math.Sqrt(axisX*axisX+axisY*axisY);
            var far=sign<0 ? (X:deck.TX,Y:deck.TY) : (X:deck.X,Y:deck.Y);
            var sample=d.CrewStepSample(worker,guard);
            void CheckTread(int x,int y,ref int tick)
            {
                double at=deck.Along(x,y);
                if(at<0 || at>deck.Length) return;
                Require(Math.Abs(deck.Across(x,y))<=deck.HalfWidth && state.Layout.TidalSupport(x,y,out _),
                    "Convoy left the actual deck");
                if(tick<0 && sign*(at-deck.Length*.5)<=0) tick=d.Tick;
            }
            void CheckMidline((int X,int Y) from,(int X,int Y) to,ref int tick)
            {
                if(tick<0 && TrailDeckMidline(deck,from,to,sign) is {} p &&
                    state.Layout.TidalSupport(p.X,p.Y,out int height) && height==deck.Height(p.X,p.Y))
                    tick=d.Tick;
            }
            string Diagnose()
            {
                var report=ShelterPacket(d,seat);
                var courier=Actor(d,seat,worker);
                var patrol=Actor(d,seat,guard);
                return $"board={map.Code} seat={seat} width={width} tick={d.Tick} depart={depart} chosen={string.Join(",",chosen)} " +
                    $"selected={link} frame=({deck.X},{deck.Y})->({deck.TX},{deck.TY}) halfWidth={deck.HalfWidth} " +
                    $"ingress={here} goal={there} engineer={engineer}/{rest} open={report.Layout.OpenMask} " +
                    $"firstRoute={TrailRouteReadback(state.Layout,here,initialRoute)} " +
                    $"worker={worker}/{courier.State}/{courier.RouteHeld} at=({sample.X},{sample.Y}) " +
                    $"deck=({deck.Along(sample.X,sample.Y):F1},{deck.Across(sample.X,sample.Y):F1}) " +
                    $"mid={courierTick}/{physicalCourier} remaining={TrailRouteReadback(report.Layout,(sample.X,sample.Y),d.OrderedNorth(worker))} " +
                    $"patrol={guard}/{patrol.State}/{patrol.RouteHeld} at=({sample.GX},{sample.GY}) " +
                    $"deck=({deck.Along(sample.GX,sample.GY):F1},{deck.Across(sample.GX,sample.GY):F1}) " +
                    $"mid={escortTick}/{physicalEscort} remaining={TrailRouteReadback(report.Layout,(sample.GX,sample.GY),d.OrderedNorth(guard))} " +
                    $"centreExit={centreExit} partialExit={partialExit} parkedExit={parkedExit} " +
                    $"remainingBudget={budget} maxGap={maxGap} sample={sample}";
            }
            while(budget-->0)
            {
                var previous=sample;
                d.Step();
                sample=d.CrewStepSample(worker,guard);
                long dx=sample.X-sample.GX,dy=sample.Y-sample.GY;
                int gap=(int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy));
                maxGap=Math.Max(maxGap,gap);
                if(!(sample.Cargo==7 && sample.Stock==view.Stock-paid && sample.Escort==worker &&
                    sample.Free && sample.InSight && dx*dx+dy*dy>=(long)clearance*clearance &&
                    gap<=cfg.EscortGap+speed/5+2))
                    throw new InvalidOperationException($"Convoy lost formation or cargo: {Diagnose()}");
                CheckMidline((previous.X,previous.Y),(sample.X,sample.Y),ref physicalCourier);
                CheckMidline((previous.GX,previous.GY),(sample.GX,sample.GY),ref physicalEscort);
                CheckTread(sample.X,sample.Y,ref courierTick);
                CheckTread(sample.GX,sample.GY,ref escortTick);
                // The last corner of the guard's clearance square must pass the exit plane.
                long ahead=-sign*((sample.GX-far.X)*axisX+(sample.GY-far.Y)*axisY);
                if(physicalEscort>0 && partialExit<0 && ahead>0 && ahead<=footprint)
                {
                    int cornerX=sample.GX+sign*Math.Sign(axisX)*wall;
                    int cornerY=sample.GY+sign*Math.Sign(axisY)*wall;
                    if(Math.Abs((cornerY-far.Y)*axisX-(cornerX-far.X)*axisY)<=crossLimit)
                        partialExit=d.Tick;
                }
                if((sample.X,sample.Y)==there && sign*(deck.Along(sample.GX,sample.GY)-deck.Length*.5)<-deck.Length*.5)
                {
                    if(centreExit<0) centreExit=d.Tick;
                    if(ahead>footprint && sample.Status==Standby.Ready && Actor(d,seat,guard).State==Work.Idle)
                    {
                        parkedExit=d.Tick;
                        break;
                    }
                }
            }
            if(courierTick<=0 || escortTick<=0 || centreExit<=0 || physicalCourier<=0 || physicalEscort<=0)
                throw new InvalidOperationException($"Both actors must traverse the selected installation: {Diagnose()}");
            if(partialExit<=0 || parkedExit<centreExit || parkedExit<=partialExit)
                throw new InvalidOperationException($"Escort must clear the occupied arrival before parking: {Diagnose()}");
            var openMask=state.Layout.OpenMask;
            Scenario.ObserveOutcome($"NorthConvoy/{width}/seat-{seat}",new
            {
                Board=state.Layout.Code, Survey=state.Layout.SurveyStamp, Compact=state.Layout[0]!=0, state.Seat, Slot=link,
                SpanCount=state.Layout.SpanCount, OpenMask=Enumerable.Range(0,PassageSet.WordCount(state.Layout.SpanCount))
                    .Select(openMask.Word).ToArray(),
                DepartTick=depart, CarrierTick=courierTick, GuardTick=escortTick,
                PhysicalCarrierTick=physicalCourier, PhysicalGuardTick=physicalEscort,
                sample.Cargo, MaxGapMm=maxGap, Paid=view.Stock-sample.Stock, CentreExitTick=centreExit,
                PartialExitTick=partialExit, ParkedExitTick=parkedExit
            });
            Console.WriteLine($"PASS field convoy compact={compact} seat={seat} slot={link} carrier={courierTick} guard={escortTick} cargo=7 maxGap={maxGap} openMask={expected} paid={paid} partialExit={partialExit} parkedExit={parkedExit}");
        }
    }
}
