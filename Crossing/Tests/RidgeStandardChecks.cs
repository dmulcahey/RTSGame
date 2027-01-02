#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using static Crossing.RidgeLayout;
namespace Crossing
{
    public sealed partial class Duel
    {
        // Only test assemblies include the in-place casualty and isolation fixtures.
        internal void QuietRoute(int seat,int scout)
        {
            using var edit = new Scenario.Edit(this);
            units.RemoveAll(u => u.Kind!=Hull.Base && (u.Seat==seat ? u.Id!=scout : u.Kind!=Hull.Patrol));
            foreach (var u in units) u.Damage=0;
        }
        internal void StrikeSite(int id)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            StrikeSiteSemanticCore(id);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StrikeSitePreparation(tick, cursor, sha, id));
        }

        private void StrikeSiteSemanticCore(int id)
        {
            using var edit = new Scenario.Edit(this);
            Find(id)!.Health=0;
        }
        // Test assembly only. Loss of sight must hide extraction from
        // the seat without restoring it to the authoritative deposit.
        internal int SeamStock(int node) => remaining[node];
        internal int MarchSpeed(int id) => Find(id)!.Speed;
        internal int ShotStrength(int id) => Find(id)!.Damage;
        internal const int GuardCreditDistance=2200;

        internal string? GuardCreditShotIssue(int patrol,int x,int y)
        {
            if(Find(patrol) is not { Kind:Hull.Patrol,Fire:FirePolicy.Free } guard ||
                guard.Health<=0 || guard.BuildTicks!=0 || guard.Damage==0 || guard.AttackId>0) return "guard readiness";
            var map=CurrentPassages;
            int ty=y+GuardCreditDistance, rival=1-guard.Seat;
            var line=new RidgeShotLine(x,y,x,ty);
            var reach=LiveFireRange(guard);
            if(!reach.Within(Config,map,x,y,line)) return "weapon range or fire line";
            if(Config.Fog)
            {
                // Use the actual field sensor from the proposed ground pose.
                // A clear centreline alone says nothing about crown disclosure.
                var eye=new SensorOrigin(x,y,FieldSensor(guard));
                if(!GroundSight(eye,x,ty)) return "ground sight";
                var cover=map.Overhead(x,ty);
                if(cover!=RidgeMap.Canopy.Open && !CrownAllows(cover,
                    new Unit(0,rival,Hull.Worker,x,ty,sides[rival]),x,y,x,ty,eye.Sight,true)) return "canopy disclosure";
            }
            var round=new GuardRound
            {
                Seat=guard.Seat,StationX=x,StationY=y,Reach=reach.Radius(Config,map,x,y,line),
                FaceX=guard.FaceX,FaceY=guard.FaceY,AimX=x,AimY=ty,
                AimZ=map.SupportGrade(x,ty)+Scale.For(sides[rival],Hull.Worker).Height/2
            };
            if(!FitGuard(map,round,out var path)) return "fitted launch path";
            return path.AimInTravel(round.Reach,round.AimX,round.AimY,round.AimZ) ? null : "flight envelope";
        }

        internal (int Gun,int Target) EarnKill(int seat,int? patrol=null)
        {
            using var edit = new Scenario.Edit(this);
            var striker=patrol.HasValue ? Find(patrol.Value)! : units.First(u=>u.Seat==seat && u.Kind==Hull.Patrol);
            var p=RidgeAdd(1-seat,Hull.Worker,(Round(striker.X),Round(striker.Y)+GuardCreditDistance));
            p.Health=1;
            striker.Cooldown=0;
            return (striker.Id,p.Id);
        }
    }
    public static partial class DuelChecks
    {
        // A second staged kill may occur while the previous flight is
        // still in history. Tie this credit to the new launch and victim.
        private static void EarnGuardCredit(Duel game,int seat,string? timingBranch=null,int? patrol=null)
        {
            var (gun,target)=game.EarnKill(seat,patrol);
            int credits=Actor(game,seat,gun).Crew.Credits;
            using var gameplay=timingBranch==null ? default : Scenario.TimedGameplay(game,timingBranch);
            game.Step();
            var view=game.View(seat);
            var launches=view.Events.Where(e=>e.Source==gun && e.Tick==game.Tick &&
                e.Phase==RidgeEventPhase.Launch).ToArray();
            Require(launches.Length==1,$"Guard {gun} launched {launches.Length} flights against {target} on {view.Layout.Code} at tick {game.Tick}");
            var launch=launches[0];
            Require(Actor(game,seat,gun).Crew.Credits==credits && launch.Target==-1 && launch.Damage==0,
                "Premature Guard credit");
            Require(game.View(1-seat).ReportedContact(target) is { Health:1 },
                $"Guard {gun} target {target} did not survive its launch tick {game.Tick}");
            Until(game,RidgeFlightPath.LongestLife,()=>game.View(seat).Events.Any(e=>
                e.LaunchSerial==launch.Serial && e.Phase==RidgeEventPhase.Impact),
                $"Guard {gun} failed to reach {target}");
            var hit=game.View(seat).Events.Single(e=>e.LaunchSerial==launch.Serial && e.Phase==RidgeEventPhase.Impact);
            Require(hit.Target==target && hit.Lethal && hit.Tick>launch.Tick &&
                Actor(game,seat,gun).Crew.Credits==credits+1,"Wrong Guard credit or casualty");
        }

        private static byte[] SeatPacket(DuelView v) => SeatPacket(v,out _);

        // Cold-read each source survey once and retain only its independently
        // decoded public ground while that exact source lives. Restored
        // surveys need not carry a generation seed.
        private static readonly ConditionalWeakTable<RidgeMap,RidgeMap> seatSurveys=new();
        private static byte[] SeatPacket(DuelView v,out DuelView x)
        {
            var source=v.Layout.Survey;
            if(v.IsAllSeatsObserver)
                return SeatPacket(v,out x,previous:null);
            seatSurveys.TryGetValue(source,out var prior);
            var bytes=SeatPacket(v,out x,preparedSurvey:prior);
            var ground=x.Layout.Survey;
            Require(!ReferenceEquals(ground,source) && ground.DepositProposal && !ground.HasPrivateDeposits &&
                (prior==null || ReferenceEquals(ground,prior)) && ground.SameSurvey(source) &&
                !ReferenceEquals(x.Layout,v.Layout) && !x.Layout.HasPrivateDeposits && x.Layout.SameDeposits(v.Layout),
                "Independent seat packet reused private state or changed survey");
            if(prior==null) seatSurveys.GetValue(source,_=>ground);
            return bytes;
        }

        // Reuse only ground independently decoded by an earlier report
        // on the same survey. An unmatched report keeps its own cold read.
        private static RidgeMap ReuseSeatSurvey(RidgeMap source, RidgeMap? previousSource)
        {
            source=source.Survey;
            if(previousSource!=null && seatSurveys.TryGetValue(previousSource.Survey,out var prior) &&
                !ReferenceEquals(prior,source) && prior.SameSurvey(source))
                seatSurveys.GetValue(source,_=>prior);
            return source;
        }

        // Give each ordered seat stream its own receiver. The first packet
        // may reuse prepared public ground. Only later packets may use this
        // receiver's prior private report.
        private sealed class SeatReceiver
        {
            private readonly RidgeMap? preparedSurvey;
            private DuelView? previous;

            internal SeatReceiver(RidgeMap? preparedSurvey = null) =>
                this.preparedSurvey = preparedSurvey?.Survey;

            // A local snapshot retains its recent event tail. The host sends
            // only unread events. Exercise that stream, but compare *all* the
            // original snapshot bytes, including the retained prefix.
            internal byte[] ReadSnapshot(DuelView view) => ReadSnapshot(view,out _);

            // Return the full local bytes for comparison. The decoded wire
            // view contains only events new to this match and seat.
            internal byte[] ReadSnapshot(DuelView view,out DuelView decoded)
            {
                if (previous == null || view.EventSerial - view.Events.Length >= previous.EventSerial)
                    return Read(view,out decoded);
                long unread = view.EventSerial - previous.EventSerial;
                Require(unread >= 0, "Seat snapshot moved backwards");
                Read(view.WithEvents(view.Events.TakeLast(checked((int)unread)).ToArray()),out decoded);
                using var bytes = new MemoryStream();
                using (var writer = new BinaryWriter(bytes)) DuelWire.WriteView(writer, view);
                return bytes.ToArray();
            }

            internal byte[] Read(DuelView v) => Read(v,out _);
            internal byte[] Read(DuelView v,out DuelView x) => Read(v,out x,corruptSurveyStamp:false);

            internal void RejectWrongSurvey(DuelView v)
            {
                Require(preparedSurvey!=null && previous==null,"Expected a prepared first-packet reader.");
                try { Read(v,out _,corruptSurveyStamp:true); }
                catch(InvalidDataException error) when(error.Message=="Changed public survey geometry.")
                {
                    Require(previous==null,"A rejected survey installed a private report.");
                    return;
                }
                throw new InvalidOperationException("A prepared receiver accepted changed public survey geometry.");
            }

            private byte[] Read(DuelView v,out DuelView x,bool corruptSurveyStamp)
            {
                byte[] bytes;
                if(previous!=null) bytes=SeatPacket(v,out x,previous);
                else if(preparedSurvey==null) bytes=SeatPacket(v,out x);
                else
                {
                    bytes=SeatPacket(v,out x,preparedSurvey:preparedSurvey,corruptSurveyStamp:corruptSurveyStamp);
                    Require(ReferenceEquals(x.Layout.Survey,preparedSurvey) &&
                        preparedSurvey.DepositProposal && !preparedSurvey.HasPrivateDeposits &&
                        !ReferenceEquals(x.Layout,v.Layout) && !x.Layout.HasPrivateDeposits &&
                        x.Seat==v.Seat && x.Layout.SameDeposits(v.Layout),
                        "A prepared receiver changed survey or reused private state.");
                }
                Require(previous==null || ReferenceEquals(x.Layout.Survey,previous.Layout.Survey),
                    "Seat receiver rebuilt an unchanged survey.");
                previous=x;
                return bytes;
            }
        }

        private static byte[] SeatPacket(DuelView v,out DuelView x,DuelView? previous=null,
            RidgeMap? preparedSurvey=null,bool corruptSurveyStamp=false)
        {
            using var bytes=new MemoryStream();
            using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true)) DuelWire.WriteView(writer,v);
            if(corruptSurveyStamp)
            {
                var packet=bytes.GetBuffer().AsSpan(0,checked((int)bytes.Length));
                Span<byte> stamp=stackalloc byte[sizeof(ulong)];
                BinaryPrimitives.WriteUInt64LittleEndian(stamp,v.Layout.Survey.SurveyStamp);
                int offset=packet.IndexOf(stamp);
                Require(offset>0 && offset==packet.LastIndexOf(stamp),"Missing or ambiguous public survey stamp.");
                packet[offset+sizeof(ulong)-1]^=0x80;
            }
            bytes.Position=0;
            using var r=new BinaryReader(bytes);
            Require(r.ReadByte()==DuelWire.Playing,"survey wire type");
            x=DuelWire.ReadView(r,previous,v.Layout.Scale,preparedSurvey);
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
            return CheckSurveySegments(m,route,a,b,role,context);
        }

        // A generic square can clip a tree beside a legal angled run. Independently
        // enclose the hull at both ends in its travel frame. Convexity covers
        // the entire translation, including the quantized heading and centre.
        private static bool SurveySweep(RidgeMap map,Hull kind,(int X,int Y) a,(int X,int Y) b,int heading)
        {
            var size=map.Scale.Site(kind);
            int x=(int)Math.Round((a.X+b.X)*.5),y=(int)Math.Round((a.Y+b.Y)*.5);
            double angle=heading*(Math.PI/RidgeHeading.HalfTurn),c=Math.Cos(angle),s=Math.Sin(angle);
            int Extent(double u,double v,int half) => half+(int)Math.Ceiling(Math.Max(
                Math.Abs((a.X-x)*u+(a.Y-y)*v),Math.Abs((b.X-x)*u+(b.Y-y)*v)));
            var sweep=new RidgeSite(0,0,kind,x,y,Extent(c,s,size.HalfX),Extent(-s,c,size.HalfY),
                heading,map.Scale);
            return map.BodyClear(sweep,a.X,a.Y,b.X,b.Y);
        }

        private static double CheckSurveySegments(RidgeMap m,Stack<(int X,int Y)> route,
            (int X,int Y) a,(int X,int Y) b,Hull? role,string context)
        {
            double length=0;
            int heading=-1;
            foreach(var c in route)
            {
                bool pass;
                if(role is Hull kind && RidgeConvoy.Large(kind))
                {
                    int next=RidgeConvoy.Bearing(c.X-a.X,c.Y-a.Y);
                    pass=(heading<0 || RidgeHeading.SameAxis(heading,next) || RidgeConvoy.Fits(m,kind,a.X,a.Y)) &&
                        SurveySweep(m,kind,a,c,next) && RidgeConvoy.Clear(m,kind,a.X,a.Y,c.X,c.Y,heading);
                    heading=next;
                }
                else pass=!m.Blocked(a.X,a.Y) && !m.Blocked(c.X,c.Y) &&
                    m.Clear(a.X,a.Y,c.X,c.Y) &&
                    (!role.HasValue || RidgeConvoy.Clear(m,role.Value,a.X,a.Y,c.X,c.Y));
                Require(pass,$"{context}{m.Code} obstructed segment {role} {a} to {c}");
                length+=Math.Sqrt(Math.Pow(c.X-a.X,2)+Math.Pow(c.Y-a.Y,2)); a=c;
            }
            Require(a==b,$"{context}Public route ended at {a} instead of {b}");
            return length;
        }
        // Hostile settlements need separate work areas and room to observe.
        // Check assigned pairs. A suggested pad need not be usable by
        // every faction against every public alternative.
        private static double CheckOpeningDistance(RidgeMap map,int first,int second)
        {
            var a=map.Pad(first);
            var b=map.Pad(second);
            long dx=b.X-a.X,dy=b.Y-a.Y;
            long work=RidgeHomestead.Radius,sight=RidgeConfig.Standard.Sight(Hull.Base);
            var hq=map.Scale.Site(Hull.Base);
            Require(dx*dx+dy*dy>4*work*work && dx*dx+dy*dy>4*sight*sight &&
                (Math.Abs(dx)>2*hq.HalfX || Math.Abs(dy)>2*hq.HalfY) &&
                !map.InHomeland(first,b.X,b.Y) && !map.InHomeland(second,a.X,a.Y),
                $"{map.Code} opposing settlements within working reach or sight {a} {b}");
            return Math.Sqrt(dx*dx+dy*dy)*.001;
        }

        internal static IEnumerable<(int X,int Y)> ReceivingPoints(RidgeSite site)
        {
            for(int i=0;i<SlotCount;i++)
            {
                yield return site.Delivery(i,false);
                yield return site.Delivery(i,true);
            }
            for(int i=0;i<RidgeSite.Faces;i++) yield return site.Approach(i);
        }

        // The recommendation needs a usable trip. Real orders below check
        // the worker's own choice, including traffic and the actual receiver.
        private static bool CheckHomeAccess(RidgeMap land,RidgeHomestead start,int pad,string label,bool block)
        {
            var site=start.Site;
            int node=HomeNode(pad);
            var seam=land.Site(node);
            var rules=RidgeConfig.Standard;
            var pickups=Enumerable.Range(0,SlotCount).Select(i=>land.PickupAt(node,i)).ToArray();
            var p=start.Pickup;
            var q=start.Receiver;
            Require(land.InHomeland(pad,site.X,site.Y) &&
                seam.Type==0 && land.Active(rules,node) && land.Deposit(rules,node,RidgeCapacity.PairedSeats)>0 &&
                pickups.Contains(p) && ReceivingPoints(site).Contains(q) &&
                RidgeConvoy.Fits(land,Hull.Worker,p.X,p.Y) && RidgeConvoy.Fits(land,Hull.Worker,q.X,q.Y) &&
                land.Visible(q.X,q.Y,site.X,site.Y) && Enumerable.Range(1,rules.StartingWorkers)
                    .Any(i=>i==start.Hauler &&
                        RidgeConvoy.Plan(land,Hull.Worker,start.Crew[i].X,start.Crew[i].Y,p.X,p.Y)!=null),
                $"{label} inaccessible advertised trip {p} to {q}");
            SurveyRoute(land,p,q,Hull.Worker,label+" ");
            if(!block) return false;

            // Invalid occupancy controls. Close only the sampled service
            // stands with one-millimetre markers, leaving the opposite end open.
            RidgeMap Block(IEnumerable<(int X,int Y)> points)
            {
                int last=land.Structures.Max(s=>s.Id);
                var stops=points.Distinct().Select((a,i)=>new RidgeSite(last+i+1,site.Seat,Hull.Tower,
                    a.X,a.Y,1,1,scale:land.Scale));
                return land.WithSites(land.Structures.Concat(stops).ToArray(),land.Supports);
            }
            void Close(IEnumerable<(int X,int Y)> points,(int X,int Y) other,string end)
            {
                var closed=Block(points);
                Require(points.All(a=>closed.Blocked(a.X,a.Y)) &&
                    RidgeConvoy.Fits(closed,Hull.Worker,other.X,other.Y) &&
                    !RidgeHomestead.WorkingLane(closed,site,node,rules,start.Crew,out _,out _),
                    $"{label} accepted a blocked {end} or invalid obstruction fixture");
            }
            Close(pickups,q,"pickup");
            Close(ReceivingPoints(site),p,"receiver");
            // Close every direct receiving face. Some hillsides offer no
            // far door. Require an actual indirect route on the sample.
            var away=Block(ReceivingPoints(site).Where(a=>pickups.Any(b=>
                RidgeConvoy.Clear(land,Hull.Worker,b.X,b.Y,a.X,a.Y))));
            bool alternate=RidgeHomestead.WorkingLane(away,site,node,rules,start.Crew,out var startAt,out var endAt);
            if(alternate)
            {
                Require(!RidgeConvoy.Clear(away,Hull.Worker,startAt.X,startAt.Y,endAt.X,endAt.Y),
                    $"{label} invalid direct route through the blocked face");
                SurveyRoute(away,startAt,endAt,Hull.Worker,label+" alternate frontage ");
            }
            Require(RidgeHomestead.WorkingLane(land,site,node,rules,start.Crew,out var load,out var drop) &&
                load==p && drop==q,$"{label} opening did not recover after closure");
            return alternate;
        }

        // Keep the twenty-second regression window for untouched starts.
        // A displaced HQ can be much farther away. Allow its actual ordered
        // travel once per leg, with no extension on retries.
        private const int OpeningLimit=20*Rate;
        internal static int WorkLegTicks(Duel game,int seat,Contact hand) =>
            OrderedTravelTicks(game,seat,hand.Id,(hand.TargetX,hand.TargetY));

        // One real gather for each participant. Check the first load at the instant
        // of extraction and first payment at the physical face, before a
        // faster neighbour could finish a second trip. Watch the host ledger
        // independently of the player's last observed resource count.
        private static int CheckFirstLoads(Duel d,int? workerSlot,string label,int movedSeat=-1,
            Scenario.Situation? restoredOpening=null) =>
            new FirstLoads(d,workerSlot,label,movedSeat,restoredOpening).Finish();

        // Preserve the observation state of the independent assertions
        // across a verified simulator checkpoint. Each continuation owns
        // its own clocks and per-seat facts; no fixture mutates the world.
        private sealed class FirstLoads
        {
            private readonly Duel game;
            private readonly int[] seats,ids,nodes,deadlines;
            private readonly DuelView[] initial;
            private readonly (int X,int Y)?[] loads;
            private readonly bool[] paid;
            private readonly int movedSeat;
            private readonly string label;
            private int offAxis,verifiedTick;

            internal FirstLoads(Duel d,int? workerSlot,string label,int movedSeat=-1,
                Scenario.Situation? restoredOpening=null)
            {
                game=d;
                this.label=label;
                this.movedSeat=movedSeat;
                verifiedTick=d.Tick;
                seats=Enumerable.Range(0,d.SeatCount).ToArray();
                // The saved opening carries the actual recommendations
                // separately. Retrieve them before issuing a new command.
                var recommendation=workerSlot==null && d.Deployment==null
                    ? (restoredOpening ?? throw new InvalidOperationException("Missing verified founding recommendation.")).Opening(d)
                    : null;
                ids=seats.Select(seat=>RidgeHomestead.OpeningId(seat,workerSlot ??
                    d.Deployment?.Home(seat).Hauler ??
                    (seat==0 ? recommendation!.FirstHauler : recommendation!.SecondHauler))).ToArray();
                foreach(int seat in seats) Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                initial=seats.Select(seat=>d.View(seat)).ToArray();
                nodes=initial.Select(v=>HomeNode(v.HomePad)).ToArray();
                loads=new (int X,int Y)?[seats.Length];
                paid=new bool[seats.Length];
                deadlines=new int[seats.Length];
                foreach(int seat in seats)
                {
                    var v=initial[seat];
                    int node=nodes[seat];
                    Require(v.Remaining[node]>0 && v.Remaining[node]==d.SeamStock(node) &&
                        v.Remaining[nodes[1-seat]]==-1 && v.Delivered==0,
                        $"{label} seat {seat} missing or disclosed opening stock");
                    Order(d,seat,Maneuver.Gather,ids[seat],node);
                    var hand=Actor(d,seat,ids[seat]);
                    Require(hand.NodeId==node && hand.Cargo==0 && Enumerable.Range(0,SlotCount)
                        .Any(i=>v.Layout.PickupAt(node,i)==(hand.TargetX,hand.TargetY)),
                        $"{label} seat {seat} worker {hand.Id} was not sent to a surveyed pickup");
                    deadlines[seat]=d.Tick+OpeningLimit+(seat==movedSeat ? WorkLegTicks(d,seat,hand) : 0);
                }
            }

            private FirstLoads(FirstLoads source,Duel branch)
            {
                Require(!ReferenceEquals(source.game,branch) && source.game.Tick==source.verifiedTick &&
                    branch.Tick==source.verifiedTick &&
                    MatchRecording.Fingerprint(source.game).SequenceEqual(MatchRecording.Fingerprint(branch)) &&
                    source.seats.All(seat=>ObservationBytes(source.game.View(seat))
                        .SequenceEqual(ObservationBytes(branch.View(seat)))),
                    $"{source.label} opening assertions require an independent exact state");
                game=branch;
                seats=source.seats;
                ids=source.ids;
                nodes=source.nodes;
                initial=source.initial;
                movedSeat=source.movedSeat;
                label=source.label;
                verifiedTick=source.verifiedTick;
                offAxis=source.offAxis;
                loads=source.loads.ToArray();
                paid=source.paid.ToArray();
                deadlines=source.deadlines.ToArray();
            }

            internal FirstLoads Fork(Duel branch) => new(this,branch);

            internal int Finish()
            {
                AdvanceThrough(int.MaxValue);
                return offAxis;
            }

            internal void AdvanceThrough(int through)
            {
                var d=game;
                Require(d.Tick==verifiedTick && through>=d.Tick,$"{label} wrong opening assertion cut");
                while(d.Tick<through && !paid.All(x=>x))
                {
                    int tick=d.Tick;
                    d.Step();
                    Require(d.Tick==tick+1 && d.Winner<0,$"{label} opening stopped at {tick}");
                    verifiedTick=d.Tick;
                    foreach(int seat in seats)
                    {
                        if(paid[seat]) continue;
                        int node=nodes[seat];
                        var before=initial[seat];
                        var v=d.View(seat);
                        var hand=v.ReportedContact(ids[seat])!;
                        Require(d.Tick<=deadlines[seat],$"{label} seat {seat} worker {hand.Id} tick {d.Tick} " +
                            $"pickup {loads[seat]} stalled at {hand.X}/{hand.Y} to {hand.TargetX}/{hand.TargetY}");
                        int load=v.Config.Load(false);
                        int mined=before.Remaining[node]-d.SeamStock(node);
                        if(v.Delivered==0)
                        {
                            Require(mined==hand.Cargo && v.Stock==before.Stock &&
                                v.AlloyFraction==before.AlloyFraction && (!loads[seat].HasValue || hand.Cargo==load),
                                $"{label} seat {seat} tick {d.Tick} extraction or credit in transit");
                            if(hand.Cargo==0 || loads[seat].HasValue) continue;
                            Require(hand.Cargo==load && hand.CargoKind==0 && hand.State==Work.Return &&
                                hand.NodeId==node && v.Observed(node) && v.Remaining[node]==d.SeamStock(node) &&
                                Enumerable.Range(0,SlotCount).Any(i=>At(hand,v.Layout.PickupAt(node,i))),
                                $"{label} seat {seat} tick {d.Tick} invalid pickup at {hand.X}/{hand.Y}");
                            loads[seat]=(hand.X,hand.Y);
                            if(seat==movedSeat) deadlines[seat]+=WorkLegTicks(d,seat,hand);
                            continue;
                        }
                        var hq=new RidgeSite(RidgeHomestead.FoundingHQ(v,seat)!);
                        int rack=v.Own==Side.Custodians ? v.Config.WorksRelease : 0;
                        int payout=(load+rack)*v.Config.RecoveryRate(false)+before.AlloyFraction;
                        Require(loads[seat].HasValue && hand.Cargo==0 && mined==load &&
                            v.Delivered==payout/100 && v.Stock==before.Stock+v.Delivered &&
                            v.AlloyFraction==payout%100 && ReceivingPoints(hq).Any(p=>At(hand,p)) &&
                            v.Layout.Visible(hand.X,hand.Y,hq.X,hq.Y),
                            $"{label} seat {seat} tick {d.Tick} wrong payment, depletion or remote delivery at {hand.X}/{hand.Y}");
                        foreach(var c in before.Units)
                            if(c.Id!=hand.Id && RidgeStats.Mobile(c.Kind))
                                Require(At(Actor(d,seat,c.Id),(c.X,c.Y)),$"{label} unordered unit {c.Id} moved");
                        var pickup=loads[seat]!.Value;
                        if(v.Layout.Site(node).X!=hq.X && pickup.X!=hand.X && pickup.Y!=hand.Y) offAxis++;
                        paid[seat]=true;
                    }
                }
            }
        }

        private static (RidgeMap Ground,string RowsHash) StandardFoundingOrigin()
        {
            var ground=Scenario.Situation.DepositSurvey(RidgeMap.Reference,"standard-first-return-origin",
                "STANDARD.DuelChecks.StandardChecks/first-return",out var source);
            Require(source.GetProperty("PhysicalRevision").GetString()==ground.Scale.PhysicalRevision &&
                source.GetProperty("RulesDigest").GetString()==RidgeConfig.Standard.Digest,
                "Standard first-return origin changed physical profile or rules.");
            return (ground,source.GetProperty("DepositRowsSha256").GetString()!);
        }

        private static int VisitStandardFoundingRequests(RidgeMap survey,Func<int,int[]> resolve)
        {
            var reached=new HashSet<int>();
            for(int draw=0;draw<survey.PairedDrawCount;draw++)
            {
                var request=survey.PairedHomes(draw);
                if(reached.Contains(request.First) && reached.Contains(request.Second)) continue;
                foreach(int home in resolve(draw)) reached.Add(home);
            }
            return reached.Count;
        }

        private static object StandardFoundingMembership(RidgeMap survey,string rowsHash,List<int[]> games) =>
            new { Survey=survey.SurveyStamp.ToString("X16"), Scale=survey.Scale.PhysicalRevision,
                Capacity=survey.Scale.Profile.Identity, Rules=RidgeConfig.Standard.Digest,
                DepositRowsSha256=rowsHash, Homes=survey.Homelands.ToArray(), Games=games };

        internal static object StandardFoundingCensus()
        {
            var survey=RidgeMap.Reference;
            var origin=StandardFoundingOrigin();
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var games=new List<int[]>();
            VisitStandardFoundingRequests(survey,draw=>
            {
                var placement=RidgeDeployment.CreatePair(roster,origin.Ground,RidgeConfig.Standard,draw);
                var homes=new[]{placement[0].Pad,placement[1].Pad};
                games.Add(new[]{draw,placement.AssignedDraw,homes[0],homes[1]});
                return homes;
            });
            return StandardFoundingMembership(survey,origin.RowsHash,games);
        }

        private static void FoundingTrips(RidgeMap survey,(RidgeMap Ground,string RowsHash) origin)
        {
            int offAxis=0,deliveries=0,sameSide=0;
            var games=new List<int[]>();
            int districts=VisitStandardFoundingRequests(survey,draw=>
            {
                var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:origin.Ground,deployments:draw);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Opening delivery readiness");
                offAxis+=CheckFirstLoads(d,null,$"{survey.Code} requested {draw} assigned {d.Deployment!.AssignedDraw}");
                // Observe the old centreline only after both real loads
                // were paid. It must never participate in start selection.
                int firstX=d.Deployment!.Home(0).Site.X-OriginX;
                int secondX=d.Deployment!.Home(1).Site.X-OriginX;
                if((long)firstX*secondX>0) sameSide++;
                var homes=new[]{d.View(0).HomePad,d.View(1).HomePad};
                games.Add(new[]{draw,d.StartDraw,homes[0],homes[1]});
                deliveries+=d.SeatCount;
                return homes;
            });
            Require(offAxis>0,$"{survey.Code} missing a delivered off-axis starting deposit");
            ReportStandardOpening("returns",StandardFoundingMembership(survey,origin.RowsHash,games));
            Console.WriteLine($"PASS {survey.Code} founding deliveries={deliveries} districts={districts} offAxis={offAxis} sameSidePairs={sameSide}");
        }

        // Wire identity describes the inputs. Compare the actual output
        // too, including alternative lots that a peer must reconstruct
        // without learning which of them is occupied.
        private static bool SameOpeningSurvey(RidgeMap first,RidgeMap restored)
        {
            var a=first.Survey;
            var b=restored.Survey;
            if(ReferenceEquals(a,b) || !a.SameSurvey(b) || a.SiteTotal!=b.SiteTotal || a.ActivePads!=b.ActivePads ||
                a.CrossingApproaches.Length!=b.CrossingApproaches.Length ||
                a.TravelApproaches.Length!=b.TravelApproaches.Length ||
                a.TidalSpans.Length!=b.TidalSpans.Length) return false;
            for(int i=0;i<a.TravelApproaches.Length;i++)
                if(!a.TravelApproaches[i].Equals(b.TravelApproaches[i])) return false;
            for(int i=0;i<a.TidalSpans.Length;i++)
                if(!a.TidalSpans[i].Equals(b.TidalSpans[i])) return false;
            for(int i=0;i<a.CrossingApproaches.Length;i++)
                if(!a.CrossingApproaches[i].Equals(b.CrossingApproaches[i])) return false;
            if(a.SpanCount!=b.SpanCount || a.OpenMask!=b.OpenMask) return false;
            for(int i=0;i<a.SpanCount;i++)
            for(int end=0;end<2;end++)
                if(a.BridgeAnchor(i,end)!=b.BridgeAnchor(i,end) || a.Approach(i,end)!=b.Approach(i,end))
                    return false;
            for(int i=0;i<a.ActivePads;i++) if(a.Pad(i)!=b.Pad(i)) return false;
            for(int i=0;i<a.SiteTotal;i++) if(a.Site(i)!=b.Site(i)) return false;
            // Both shop anchors, civic hub and service wing where offered.
            if(!a.Homelands.SequenceEqual(b.Homelands) || a.PairedDrawCount!=b.PairedDrawCount) return false;
            for(int draw=0;draw<a.PairedDrawCount;draw++)
                if(a.PairedHomes(draw)!=b.PairedHomes(draw)) return false;
            foreach(int pad in a.Homelands)
            for(int i=0;i<RidgeMap.CampusSites;i++)
            {
                bool has=a.TryCampusForHome(pad,i,out var firstSite);
                if(has!=b.TryCampusForHome(pad,i,out var secondSite) || has && firstSite!=secondSite) return false;
            }
            return true;
        }

        // The deployment is host-only. Rebuild the actual claimed surfaces
        // on the same private draw before challenging their approaches.
        private static RidgeMap OccupiedPair(RidgeDeployment deployment)
        {
            var map=deployment.Map.WithActiveDeposits(deployment.Config);
            var structures=new RidgeSite[deployment.Roster.Count];
            var supports=new List<RidgeSite>();
            for(int seat=0;seat<structures.Length;seat++)
            {
                structures[seat]=deployment.Home(seat).Site;
                if(!CampusReport.Enabled(deployment.Roster.Paired,deployment.Config)) continue;
                int pad=deployment[seat].Pad;
                var side=deployment.Roster[seat].Faction;
                Require(CampusReport.TryOpening(map,pad,side,deployment.Config,out var report),
                    $"{map.Code} lost support at home {pad}");
                RidgeSiting.AddEquipment(supports,map,seat,side,report,pad);
            }
            return map.WithSites(structures,supports);
        }

        // The occupied opening needs a Scout departure, independently of
        // whether the other district has an immediate land connection.
        private static double? CheckScoutEgress(RidgeMap land,RidgeDeployment deployment,int seat,string label,
            bool checkClosedCrossings)
        {
            var rules=deployment.Config;
            int pad=deployment[seat].Pad;
            var home=deployment.Home(seat);
            var hq=home.Site;
            var crew=Enumerable.Range(0,home.Crew.Length).Where(i=>RidgeHomestead.Included(rules,i)).ToArray();
            if(deployment.Roster[seat].Faction==Side.FarShore && CampusReport.Enabled(true,rules))
            {
                var anchor=land.CampusForHome(pad,0);
                var shop=CampusReport.Proposed(seat,Side.FarShore,anchor.X,anchor.Y,true,scale:land.Scale);
                foreach(int i in crew)
                {
                    var p=home.Crew[i];
                    Require(!Duel.BlocksFoundation(shop,Side.FarShore,RidgeHomestead.Role(i),p.X,p.Y,0),
                        $"{label} automatic crew {i} at {p} blocks the Far Shore shop");
                }
            }

            bool FreeStand((int X,int Y) p)=>
                RidgeConvoy.Fits(land,Hull.Scout,p.X,p.Y) && !crew.Any(i=>
                    Duel.TargetOverlap(Hull.Scout,p.X,p.Y,RidgeHomestead.Role(i),
                        home.Crew[i].X,home.Crew[i].Y,land.Scale));
            var doors=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(hq,Hull.Scout,i))
                .Where(FreeStand).ToArray();
            if(doors.Length==0) return null;
            var destinations=new List<(int X,int Y)>();
            const int pitch=RidgeMap.AccessPitch;
            int first=(RidgeHomestead.Radius+pitch-1)/pitch,last=RidgeHomestead.SearchReach/pitch;
            for(int ring=first;ring<=last;ring++)
            for(int y=-ring;y<=ring;y++)
            for(int x=-ring;x<=ring;x++)
            {
                if(Math.Max(Math.Abs(x),Math.Abs(y))!=ring) continue;
                var target=(X:hq.X+x*pitch,Y:hq.Y+y*pitch);
                // Public mainland cells name useful ground outside the
                // opening work area. Occupied clearance is checked separately.
                if(!land.MainlandAccess(pad,target.X,target.Y) || !FreeStand(target)) continue;
                foreach(var door in doors)
                {
                    if(!RidgeConvoy.Clear(land,Hull.Scout,door.X,door.Y,target.X,target.Y)) continue;
                    var route=RidgeConvoy.PlanLeg(null,land,Hull.Scout,door.X,door.Y,target.X,target.Y).AsStack();
                    Require(route!=null,$"{label} refused the clear Scout departure {door} to {target}");
                    return CheckLocalCourse(door,target,route!);
                }
                destinations.Add(target);
            }

            int incomplete=0,unreachable=0;
            foreach(var target in destinations)
            foreach(var door in doors)
            {
                var leg=RidgeConvoy.PlanLeg(null,land,Hull.Scout,door.X,door.Y,target.X,target.Y);
                var route=leg.AsStack();
                if(route!=null)
                    return CheckLocalCourse(door,target,route);
                if(leg.Resolution==Battlefield.RouteResolution.Incomplete) incomplete++;
                else unreachable++;
            }
            throw new InvalidOperationException($"{label} has no verified local Scout departure on {land.Code}: " +
                $"{doors.Length} fitted doors, {destinations.Count} fitted public stands, " +
                $"{incomplete} incomplete and {unreachable} unreachable route queries");

            double CheckLocalCourse((int X,int Y) from,(int X,int Y) target,Stack<(int X,int Y)> route)
            {
                double length=CheckSurveySegments(land,route,from,target,Hull.Scout,label+" local Scout ");
                if(checkClosedCrossings) CheckScoutClosedCrossings(land,from,target,label);
                return length;
            }
        }

        // Remote Scout travel remains a separate positive, with real
        // bridge traversal or a supported bypass on closed ground.
        private static void CheckScoutCourse(RidgeMap land,RidgeDeployment deployment,int seat,
            (int X,int Y) from,(int X,int Y) target,Stack<(int X,int Y)> route,string label)
        {
            CheckSurveySegments(land,route,from,target,Hull.Scout,label+" ");
            Require(land.InHomeland(deployment[1-seat].Pad,target.X,target.Y),
                $"{label} route missed the opposite district {from} to {target}");
            bool crossed=Enumerable.Range(0,land.SpanCount).Any(lane=>land.Open(lane) &&
                Duel.CrossesDeck(land,lane,from.X,from.Y,route));
            if(!crossed)
                CheckSurveySegments(land.WithPassages(default),route,from,target,Hull.Scout,label+" bypass ");
            if(deployment.Map.SourceSeed==7) CheckScoutClosedCrossings(land,from,target,label);
        }

        private static void CheckScoutClosedCrossings(RidgeMap land,(int X,int Y) from,
            (int X,int Y) target,string label)
        {
            var closed=land.WithPassages(default);
            for(int lane=0;lane<land.SpanCount;lane++)
                if(land.Open(lane))
                    Require(!RidgeConvoy.Fits(closed,Hull.Scout,land.SpanX(lane),land.SpanY(lane)),
                        $"{label} lost crossing {lane} still usable");
            Require(RidgeConvoy.Fits(closed,Hull.Scout,from.X,from.Y) &&
                RidgeConvoy.Fits(closed,Hull.Scout,target.X,target.Y),
                $"{label} closing a crossing removed an inland endpoint");
            var detour=RidgeConvoy.Plan(closed,Hull.Scout,from.X,from.Y,target.X,target.Y);
            if(detour!=null)
                CheckSurveySegments(closed,detour,from,target,Hull.Scout,label+" recovery ");
        }

        private static void Survey(int count,(RidgeMap Ground,string RowsHash) foundingOrigin)
        {
            Require(RidgeMap.Reference.Playable(),"reference");
            int paths=0, bytes=0;
            double minSpacing=double.MaxValue,longest=0;
            var placements=new HashSet<(int,int)>();
            // Catch an invalid opening before committing any of that batch's
            // private games to recording and replay. Retain only these maps.
            var privacy=new List<RidgeMap>(Math.Min(count,8));
            for(int seed=0;seed<count;seed++)
            {
                var m=seed==0 ? RidgeMap.Reference : RidgeMap.Generate(seed);
                var fields=RidgeMap.DrawSurvey(seed,false,RidgeMap.Breaks,true,true,0);
                Require(Enumerable.Range(0,RidgeMap.Fields).All(i=>m[i]==fields[i]),$"survey reproduction {seed}");
                if(seed<4)
                {
                    var repeat=RidgeMap.Generate(seed);
                    Require(SameOpeningSurvey(m,repeat),
                        $"fresh survey roll {seed}");
                }
                var host=m.WithPrivateDeposits();
                bool curved=false;
                foreach(int home in m.Homelands)
                {
                    var h=m.Pad(home);
                    placements.Add(h);
                    foreach(int prior in m.Homelands)
                    {
                        if(prior==home) break;
                        var p=m.Pad(prior);
                        long dx=h.X-p.X,dy=h.Y-p.Y;
                        long scoutSight=RidgeConfig.Standard.Sight(Hull.Scout);
                        Require(dx*dx+dy*dy>scoutSight*scoutSight,"bay within default scout radius");
                    }
                }
                CheckSurveyPairs(host,seed,ref paths,ref minSpacing,ref longest,ref curved);
                for(int id=0;id<host.DrySites;id++)
                {
                    if(host.CoastNode(id) || host.Site(id).Type==0) continue;
                    for(int i=0;i<SlotCount;i++)
                    {
                        var p=host.PickupAt(id,i);
                        Require(RidgeConvoy.Fits(host.ForDeployment(),Hull.Worker,p.X,p.Y),
                            $"seed {seed} obstructed loading {id}/{i} at {p}");
                    }
                }
                if(seed==0)
                {
                    Require(curved,$"{m.Code} missing an actual route around a closed HQ face");
                    Scenario.Probe(()=>FoundingTrips(m,foundingOrigin),"FoundingTrips");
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
                    Console.WriteLine($"SURVEY completed {seed+1}/{count} on {m.Code}, {paths} local Scout departures");
            }
            ReportStandardOpening("seeds",new { Count=count });
            Console.WriteLine($"SURVEY seeds={count} uniqueHQ={placements.Count} localScoutRoutes={paths} seatPairs={bytes} minHQMetres={minSpacing:F1} longestLocalScoutMetres={longest*.001:F1}");
        }
        private static void CheckSurveyPairs(RidgeMap host,int seed,ref int paths,ref double minSpacing,
            ref double longest,ref bool curved,Action<string>? progress=null)
        {
            var checkedHomes=new HashSet<(int Seat,int Pad)>();
            var roster=RidgeRoster.Pair(Side.FarShore,Side.Custodians,false);
            for(int draw=0;draw<host.PairedDrawCount;draw++)
            {
                var pair=host.PairedHomes(draw);
                if(checkedHomes.Contains((0,pair.First)) && checkedHomes.Contains((1,pair.Second))) continue;
                var deployment=RidgeDeployment.CreatePair(roster,host,RidgeConfig.Standard,draw);
                var assigned=host.PairedHomes(deployment.AssignedDraw);
                minSpacing=Math.Min(minSpacing,CheckOpeningDistance(host,assigned.First,assigned.Second));
                Require(assigned==(deployment[0].Pad,deployment[1].Pad) &&
                    (draw==deployment.AssignedDraw)==(deployment.DrawChange.Length==0),
                    $"{host.Code} unresolved opening substitution");
                var land=OccupiedPair(deployment);
                for(int seat=0;seat<roster.Count;seat++)
                {
                    int home=deployment[seat].Pad;
                    if(!checkedHomes.Add((seat,home))) continue;
                    string label=$"seed {seed} draw {deployment.AssignedDraw} seat {seat} home {home}";
                    progress?.Invoke($"draw={deployment.AssignedDraw} seat={seat} home={home} foundation");
                    var start=deployment.Home(seat);
                    var site=start.Site;
                    var free=land.WithSites(land.Structures.Where(s=>s.Id!=site.Id).ToArray(),land.Supports);
                    Require(start.Allowed && free.Fits(site) && site.Foundation(land).Supported &&
                        (site.X,site.Y)==land.Pad(home),$"{label} unsupported home {start.Reason}");
                    for(int i=0;i<start.Crew.Length;i++)
                    {
                        if(!RidgeHomestead.Included(deployment.Config,i)) continue;
                        var actor=start.Crew[i];
                        Require(land.InHomeland(home,actor.X,actor.Y) &&
                            RidgeConvoy.Fits(land,RidgeHomestead.Role(i),actor.X,actor.Y),
                            $"{label} obstructed opening actor {i} {actor}");
                    }
                    Require(RidgeSiting.WorkFaces(free,site).Any() &&
                        Enumerable.Range(0,BerthCount).Select(site.Muster)
                            .Any(p=>RidgeConvoy.Fits(land,Hull.Patrol,p.X,p.Y)),
                        $"{label} no construction or muster space");
                    progress?.Invoke($"draw={deployment.AssignedDraw} seat={seat} home={home} haul");
                    curved|=CheckHomeAccess(land,start,home,label,seed==0);
                    progress?.Invoke($"draw={deployment.AssignedDraw} seat={seat} home={home} scout");
                    var distance=CheckScoutEgress(land,deployment,seat,label,seed==7);
                    Require(distance is >0,$"{label} no fitted Scout door clear of the opening crew");
                    longest=Math.Max(longest,distance!.Value);
                    paths++;
                }
            }
            Require(checkedHomes.Count>=roster.Count,$"{host.Code} missing occupied starts");
        }

        private static int SurveyPrivacy(int seed,RidgeMap m)
        {
            int bytes=0,alternatives=0;
            var host=m.WithPrivateDeposits();
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var compared=new Dictionary<int,(int Foe,byte[] First,byte[] Later,string[] Probes)>();
                for(int draw=0;draw<m.PairedDrawCount;draw++)
                {
                    var d=Scenario.Open(Arena.Ridge,seed%2==0?Side.Custodians:Side.FarShore,Side.FarShore,null,false,host,draw);
                    var v=d.View(seat);
                    int own=v.HomePad,foe=d.View(1-seat).HomePad;
                    CheckOpeningDistance(m,own,foe);
                    Require(v.HomeFor(1-seat)<0 && m.AcceptsHome(own) && own!=foe &&
                        v.Units.All(c=>c.Seat==seat) && Enumerable.Range(0,m.SiteTotal)
                            .All(i=>i==HomeNode(own) || v.Remaining[i]==-1 && !v.Layout.TrySite(i,out _)),
                        "private geography leak");
                    var receiver=new SeatReceiver();
                    var first=receiver.Read(v,out var restored);
                    Require(SameOpeningSurvey(m,restored.Layout) && v.Layout.SameDeposits(restored.Layout),
                        $"cold survey restore {seed} seat {seat}");
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"both ready");
                    v=d.View(seat);
                    var worker=Own(d,seat,Hull.Worker);
                    var requested=new string[m.Homelands.Length];
                    for(int j=0;j<requested.Length;j++)
                    {
                        int blind=m.Homelands[j],node=HomeNode(blind);
                        var p=m.Pad(blind);
                        if(!v.KnownSeam(node))
                            Require(!d.Apply(seat,new Directive(Maneuver.Gather,worker.Id,node)),"hidden order probing");
                        requested[j]=RidgeSiting.Probe(v,worker.Id,Hull.Tower,p.X,p.Y);
                    }
                    Require(!d.Apply(seat,new Directive(Maneuver.Attack,Own(d,seat,Hull.Patrol).Id,
                        Own(d,1-seat,Hull.Base).Id)),"attack by hidden id");
                    for(int t=0;t<64;t++) { d.Step(); d.Think(0); d.Think(1); }
                    var next=receiver.Read(d.View(seat));
                    if(compared.TryGetValue(own,out var prior))
                    {
                        Require(first.SequenceEqual(prior.First),"different packet before discovery");
                        Require(prior.Probes.SequenceEqual(requested),"hidden construction probe");
                        Require(next.SequenceEqual(prior.Later),"AI responded to hidden occupancy");
                        if(prior.Foe!=foe) alternatives++;
                    }
                    else compared.Add(own,(foe,first,next,requested));
                    bytes++;
                }
            }
            ReportStandardOpening("privacy",new { Seed=seed, Survey=m.SurveyStamp.ToString("X16"),
                Draws=m.PairedDrawCount, Seats=RidgeCapacity.PairedSeats, Compared=bytes });
            Console.WriteLine($"Private opening {m.Code} changed opponents={alternatives}");
            return bytes;
        }

        private static void SurveyTravel(RidgeMap layout,bool compact,int seat,int slot)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,null,false,layout,slot);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Scout readiness");
            // The host checks both actual sites. The traveller still aims
            // at the public request even when the opponent was reassigned.
            CheckOpeningDistance(layout,d.View(0).HomePad,d.View(1).HomePad);
            // Choose a public approach to the physical pad. No private ore
            // position, contact or prescribed bridge is an order input.
            var advertised=layout.PairedHomes(slot);
            int far=seat==0 ? advertised.Second : advertised.First;
            var opening=RidgeHomestead.Opening(layout.ForDeployment(),1-seat,far,d.Config);
            Require(opening.Allowed,$"Unavailable public approach to home {far}");
            var target=opening.Pickup;
            int hq=Own(d,seat,Hull.Base).Id;
            Scenario.Order(d,seat,new Directive(Maneuver.Rally,hq,target.X,target.Y,flags:OrderFlags.Exact));
            Order(d,seat,Maneuver.Train,hq,(int)Hull.Scout);
            Advance(d,d.Config.Duration(Hull.Scout));
            int scout=Own(d,seat,Hull.Scout).Id;
            // Isolate the march only after both full formations have
            // deployed and the paid scout has actually left its door.
            d.QuietRoute(seat,scout);
            March(d,seat,scout,target);
            int start=d.Tick, ticks=2*OrderedTravelTicks(d,seat,scout,target);
            int bridge=0, first=0, found=0;
            double metres=0;
            var prev=Actor(d,seat,scout);
            var position=d.ScoutPosition(scout);
            var breached=d.View(seat).Layout.WithPassages(default);
            bool supported=true;
            while(!At(prev,target))
            {
                if(ticks--<=0 || d.Winner>=0)
                    throw new Exception($"{layout.Code} seat {seat} slot {slot} scout at {prev.X},{prev.Y} " +
                        $"stopped short of {target} at tick {d.Tick}");
                d.Step();
                var v=d.View(seat);
                var actor=v.Units.Single(c=>c.Id==scout);
                if(first==0 && v.Units.Any(c=>c.Seat!=seat)) first=d.Tick-start;
                var next=d.ScoutPosition(scout);
                if(bridge==0)
                {
                    for(int lane=0;lane<layout.SpanCount;lane++)
                        if(layout.Open(lane) && CrossesDeck(layout,lane,prev.X,prev.Y,actor.X,actor.Y))
                        { bridge=d.Tick-start; break; }
                    supported=supported && RidgeConvoy.Clear(breached,Hull.Scout,position.X,position.Y,next.X,next.Y);
                }
                if(found==0 && v.HomeFor(1-seat)>=0)
                {
                    Require(v.HomeFor(1-seat)==d.View(1-seat).HomePad && v.Units.Any(c=>c.Seat!=seat && c.Kind==Hull.Base),
                        "premature or incorrect home reveal");
                    found=d.Tick-start;
                }
                metres+=Math.Sqrt(Math.Pow(position.X-next.X,2)+Math.Pow(position.Y-next.Y,2))*.001;
                position=next;
                prev=actor;
            }
            Require(bridge>0 || supported,
                $"{layout.Code} seat {seat} slot {slot} unverified bypass to {target}");
            Require(layout.InHomeland(far,prev.X,prev.Y),
                $"{layout.Code} seat {seat} slot {slot} scout missed the opposite district");
            string Time(int tick) => tick==0 ? "unseen" : ((double)tick/Duel.Rate).ToString("F1");
            Console.WriteLine($"ROUTE compact={compact} seat={seat} slot={slot} m={metres:F1} " +
                $"crossSeconds={(bridge==0 ? "bypass" : Time(bridge))} firstContactSeconds={Time(first)} " +
                $"foundSeconds={Time(found)} arrivedSeconds={Time(d.Tick-start)}");
        }

        internal sealed record DoctrineProgressionInputs(int Seat,int Branch,int Home,int Worker,int Builder,
            int Lab,int LotX,int LotY,int RareNode,int InitialSpeed,int InitialShot,int FaceX,int FaceY,int Applied);

        internal static IEnumerable<Checks.Family> CheckAllDoctrineFamilies()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            for(int branch=1;branch<=2;branch++)
            {
                int owner=seat,level=branch;
                string name=$"DuelChecks.CheckAllDoctrines.Seat{owner}.Doctrine{level}";
                yield return Checks.Family.Probe(()=>CheckDoctrine(owner,level),name);
            }
        }

        private static void CheckAllDoctrines()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            for(int branch=1;branch<=2;branch++) CheckDoctrine(seat,branch);
        }

        private static void CheckDoctrine(int seat,int branch)
        {
            string key=$"doctrine-funded-{seat}-{branch}";
            var (game,inputs)=Scenario.Situation.Load<DoctrineProgressionInputs>(key,startGameplay:false);
            Require(AtDoctrineProgressionCut(game,inputs,seat,branch),"Changed funded doctrine situation");
            if(branch==2)
            {
                Progression(game,inputs,casualty:false);
                return;
            }

            // Both runs start from the same sealed paid state. Actor rows and
            // seat knowledge then evolve independently in the two outcomes.
            var intact=game.CaptureCheckpoint().Restore();
            intact.RestoreKnowledge(game.CaptureKnowledge());
            using var recording=Scenario.Record(intact,openingTerrain:game.CheckpointTerrain);
            Scenario.Situation.CompareBranch(key,intact,"intact");
            Progression(game,inputs,casualty:true);
            Progression(intact,inputs,casualty:false);
        }

        private static RidgeConfig DoctrineProgressionRules() =>
            Preset((0,1500),(1,200),(2,50),(5,50),(89,60),(90,20),(91,5),
                (94,90),(95,30),(96,10),(100,1),(101,1));

        internal static (Duel Game,DoctrineProgressionInputs Inputs) AuthorDoctrineProgression(int seat,int branch)
        {
            // Accelerated job durations and reduced, nonzero delivery thresholds.
            // Opening cash alone cannot authorize the field upgrade.
            var cfg=DoctrineProgressionRules();
            var chart=Scenario.Situation.Proposals(RidgeMap.Generate(163+seat+branch));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,seat==0,chart,seat==0?branch:3*branch);
            var recording=d.Recording??Scenario.Record(d);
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
            // just the builder at the actual work face, as in HarvestBank.
            var (lab,rareNode)=StudyDepot(d,seat,builder,Mine(seat)+1);
            int budget=4*RidgeHomestead.Radius*Duel.Rate/d.MarchSpeed(builder)+cfg.Duration(Hull.Depot);
            Until(d,budget,()=>d.View(seat).Units.Any(u=>u.Kind==Hull.Depot && u.BuildTicks==0) &&
                d.View(seat).Delivered>=30 && Actor(d,seat,worker).Veteran==2,"study site or initial veteran delivery incomplete");
            // The placement order can first send a builder to an inspection
            // point. Capture the actual finished work face before Gather.
            var placement=Actor(d,seat,builder);
            int id=Own(d,seat,Hull.Depot).Id;
            CheckDoctrinePrerequisites(d,seat,branch,h,id);
            var delivered=d.View(seat);
            Require(delivered.Delivered>=30 && delivered.DeliveredRare==0 && Actor(d,seat,worker).Veteran==2,
                "home delivery did not advance veteran worker");
            Order(d,seat,Maneuver.Gather,builder,rareNode);
            var source=delivered.Layout.PickupAt(rareNode,SlotCount/2);
            int walk=Math.Abs(source.X-lab.X)+Math.Abs(source.Y-lab.Y);
            int trips=(10+cfg.Load(true)-1)/cfg.Load(true);
            int haul=2*trips*walk*Duel.Rate/d.MarchSpeed(builder);
            Until(d,1300+haul,()=>d.View(seat).DeliveredRare>=10,"rare delivery threshold");
            Order(d,seat,Maneuver.Stop,builder);
            Order(d,seat,Maneuver.Stop,worker);
            return (d,new DoctrineProgressionInputs(seat,branch,h,worker,builder,id,lab.X,lab.Y,
                rareNode,initial,gun,placement.X,placement.Y,recording.InputCount));
        }

        private static void CheckDoctrinePrerequisites(Duel d,int seat,int branch,int home,int lab)
        {
            var choose=new Directive(Maneuver.Research,lab,branch);
            Require(!d.Apply(1-seat,choose) && !d.Apply(seat,new Directive(Maneuver.Research,home,branch)) &&
                !d.Apply(seat,choose) && !d.Apply(seat,new Directive(Maneuver.Train,lab,(int)Hull.Heavy)) &&
                !d.Apply(seat,new Directive(Maneuver.Research,lab,3)),"study prerequisite bypass");
        }

        internal static bool AtDoctrineProgressionCut(Duel d,DoctrineProgressionInputs inputs,int seat,int branch)
        {
            bool Refuse(string reason)
            {
                Console.Error.WriteLine($"Doctrine seat {seat} branch {branch}, tick {d.Tick}: {reason}.");
                return false;
            }
            // The author requests a specific draw. Production may choose a
            // viable pair on that same survey after rejecting the request.
            if(inputs.Seat!=seat || inputs.Branch!=branch || (uint)seat>=RidgeCapacity.PairedSeats ||
                branch is <1 or >2 || d.SourceSeed!=163+seat+branch ||
                !d.AllActiveSeatsReady || d.Paused || d.Solo!=(seat==0) || !d.Config.Equals(DoctrineProgressionRules()) ||
                inputs.Builder==inputs.Worker || inputs.Applied<8) return Refuse("wrong funded opening identity, roles or rules");
            var v=d.View(seat);
            if(v.Research!=0 || v.Doctrine!=0 || v.Siege || v.Delivered<30 ||
                v.DeliveredRare<10 || v.Stock<d.Config.ProjectAlloy(branch) || v.Rare<d.Config.ProjectRare(branch))
                return Refuse($"wrong funding or study state, delivered {v.Delivered}/{v.DeliveredRare}, available {v.Stock}/{v.Rare}");
            if(
                v.ReportedContact(inputs.Home) is not { Kind:Hull.Base } home || home.Seat!=seat ||
                v.ReportedContact(inputs.Worker) is not { Kind:Hull.Worker,Veteran:2 } worker || worker.Seat!=seat ||
                v.ReportedContact(inputs.Builder) is not { Kind:Hull.Worker } builder || builder.Seat!=seat ||
                v.ReportedContact(inputs.Lab) is not { Kind:Hull.Depot,BuildTicks:0 } lab || lab.Seat!=seat ||
                (lab.X,lab.Y)!=(inputs.LotX,inputs.LotY)) return Refuse("wrong HQ, veteran, builder or completed depot");
            if(inputs.InitialSpeed!=d.Config.Speed(Hull.Worker,v.Own) || inputs.InitialShot!=d.ShotStrength(inputs.Home))
                return Refuse("wrong initial movement or shot strength");
            var map=v.Layout;
            return (StudyRare(map,d.Config,inputs.RareNode) || Refuse($"node {inputs.RareNode} is not active inland rare")) &&
                (StudyWorkFace(map,new RidgeSite(lab),inputs.FaceX,inputs.FaceY) ||
                    Refuse($"work face {inputs.FaceX},{inputs.FaceY} does not fit completed depot {lab.Id} at {lab.X},{lab.Y}"));
        }

        private static bool StudyRare(RidgeMap map,RidgeConfig rules,int node) =>
            (uint)node<(uint)map.DrySites && !map.CoastNode(node) && map.Active(rules,node) &&
            IsRare(map.DepositClass(node).Type);

        private static bool StudyWorkFace(RidgeMap map,RidgeSite lab,int x,int y)
        {
            if(!RidgeConvoy.Fits(map,Hull.Worker,x,y)) return false;
            var ground=map.WithSites(map.Structures.Where(site=>site.Id!=lab.Id).ToArray(),map.Supports);
            return RidgeSiting.WorkFaces(ground,lab).Any(p=>Math.Abs((long)p.X-x)+Math.Abs((long)p.Y-y)<=1);
        }

        internal static void VerifyDoctrineProgressionHistory(Duel game,RecordedMatch prefix)
        {
            // The funded cut retains the five actual failed orders before
            // Gather and the two Stop orders after delivered rare.
            int first=prefix.InputCount-8;
            Require(first>=0,"Missing doctrine funding commands");
            var choose=prefix.Input(first);
            int seat=1-choose.Seat,branch=choose.Order.X;
            Require((uint)seat<RidgeCapacity.PairedSeats && branch is >=1 and <=2 &&
                prefix.Input(first+5).Order.Action==Maneuver.Gather &&
                prefix.Input(first+6).Order.Action==Maneuver.Stop &&
                prefix.Input(first+7).Order.Action==Maneuver.Stop,"Changed doctrine funding order sequence");
            for(int i=0;i<8;i++)
                Require(prefix.Input(first+i).Origin==InputOrigin.Player &&
                    prefix.Input(first+i).Accepted==(i>=5),"Changed doctrine funding order result");
            var before=prefix.Timeline.Open(prefix.Timeline.At(choose.Tick,first),
                game.CheckpointTerrain.DepositGround()).VerifiedGame;
            var prior=before.View(seat);
            int home=Own(before,seat,Hull.Base).Id,lab=Own(before,seat,Hull.Depot).Id;
            var gather=prefix.Input(first+5).Order;
            int worker=prefix.Input(first+7).Order.Unit;
            var expected=new (int Seat,Directive Order)[] {
                (1-seat,new Directive(Maneuver.Research,lab,branch)),
                (seat,new Directive(Maneuver.Research,home,branch)),
                (seat,new Directive(Maneuver.Research,lab,branch)),
                (seat,new Directive(Maneuver.Train,lab,(int)Hull.Heavy)),
                (seat,new Directive(Maneuver.Research,lab,3)),
                (seat,new Directive(Maneuver.Gather,gather.Unit,gather.X)),
                (seat,new Directive(Maneuver.Stop,gather.Unit)),
                (seat,new Directive(Maneuver.Stop,worker))
            };
            for(int i=0;i<expected.Length;i++)
            {
                var step=prefix.Input(first+i);
                Require(step.Seat==expected[i].Seat && step.Order.Same(expected[i].Order) &&
                    (i>=6 ? step.Tick==prefix.EndTick : step.Tick==choose.Tick),"Changed doctrine funding command");
            }
            var builder=Actor(before,seat,gather.Unit);
            Require(before.StartDraw==game.StartDraw && prior.Delivered>=30 && prior.DeliveredRare==0 &&
                gather.Unit!=worker && StudyRare(prior.Layout,before.Config,gather.X) &&
                StudyWorkFace(prior.Layout,new RidgeSite(Actor(before,seat,lab)),builder.X,builder.Y) &&
                Actor(before,seat,worker).Veteran==2,"Changed pre-rare doctrine witness");
            CheckDoctrinePrerequisites(before,seat,branch,home,lab);
        }

        private static void Progression(Duel d,DoctrineProgressionInputs inputs,bool casualty)
        {
            int seat=inputs.Seat,branch=inputs.Branch,h=inputs.Home,worker=inputs.Worker,builder=inputs.Builder,id=inputs.Lab;
            int initial=inputs.InitialSpeed,gun=inputs.InitialShot;
            var lab=(X:inputs.LotX,Y:inputs.LotY);
            var cfg=d.Config;
            var receiver=new SeatReceiver();
            var choose=new Directive(Maneuver.Research,id,branch);
            var heavy=new Directive(Maneuver.Train,id,(int)Hull.Heavy);
            var siege=new Directive(Maneuver.Research,id,3);
            var stop=new Directive(Maneuver.CancelResearch,id);
            string mode=casualty ? "casualty" : "intact";
            string predicate=$"CheckAllDoctrines/doctrine-{branch}-{mode}/seat-{seat}";
            string casePrefix=$"RIDGE_SCENARIOS.DuelChecks.CheckAllDoctrines.Seat{seat}.Doctrine{branch}";
            var funded=d.View(seat);
            using(Scenario.TimedGameplay(d,mode+"-purchase-refund-and-funded-study"))
            {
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
                Require(!d.Apply(1-seat,stop)&&d.Apply(seat,stop)&&!d.Apply(seat,stop) &&
                    d.View(seat).Stock==funded.Stock && d.View(seat).Rare==funded.Rare,
                    "research refund must use paid quote");
                if(seat==0){ Adjust(d,87,160); Adjust(d,88,20); Adjust(d,89,60); }
                Require(d.Apply(seat,choose),
                    "double cancellation, duplicate or missing refund");
                Advance(d,59);
            }
            if(casualty)
            {
                d.StrikeSite(id);
                object recovery;
                using(Scenario.TimedGameplay(d,mode+"-completion-and-next-paid-work"))
                {
                    d.Step();
                    Require(d.View(seat).Research==0 && d.View(seat).Doctrine==0 &&
                        d.View(seat).Stock==funded.Stock-cfg.ProjectAlloy(branch) && !d.Apply(seat,stop),
                        "destroyed study completed or refunded");
                    recovery=RebuildStudy(d,seat,lab,builder,id,branch);
                }
                Scenario.ObserveOutcome(predicate,recovery,casePrefix:casePrefix);
                return;
            }
            using(Scenario.TimedGameplay(d,mode+"-completion-and-next-paid-work"))
            {
                d.Step();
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
            }
            int patrol=Own(d,seat,Hull.Patrol).Id;
            var view=d.View(seat);
            var field=view.Layout;
            const int creditRange=Duel.GuardCreditDistance;
            // A clear shot near the HQ still lets its instant-fire defense
            // kill the Worker on the Patrol's launch tick. Keep competing
            // weapons outside range without changing their orders or fire.
            var otherWeapons=view.Units.Where(u=>u.Seat==seat && u.Id!=patrol && u.Damage>0).ToArray();
            bool Isolated(int x,int y) => otherWeapons.All(weapon=>
                Battlefield.Length(weapon.X-x,weapon.Y-y)>weapon.Reach+RidgeBody.Bound(weapon.Kind,field.Scale)+
                    field.Scale.Wall(Hull.Worker)+(double)weapon.Speed/Duel.Rate &&
                !RidgeTargeting.Within(view,weapon,x,y));
            bool rejected=false;
            bool Fits(int x,int y)
            {
                if(!d.OpenForStage(patrol,x,y) || !d.OpenProjectStand(Hull.Worker,x,y+creditRange) ||
                    !field.FireLine(x,y,x,y+creditRange) || !Isolated(x,y+creditRange)) return false;
                var issue=d.GuardCreditShotIssue(patrol,x,y);
                if(issue==null) return true;
                if(!rejected)
                {
                    Console.WriteLine($"Guard {patrol} lane {field.Code} at {x},{y} rejected before staging: {issue}");
                    rejected=true;
                }
                return false;
            }
            var lane=OpenStrip(field,creditRange,Clearance,anchor:field.Pad(view.HomePad),accept:Fits);
            d.StageReach(patrol,lane);
            EarnGuardCredit(d,seat,mode+"-guard-credit",patrol);
            var creditedGuard=d.View(seat).Units.FirstOrDefault(c=>c.Kind==Hull.Patrol && c.Veteran==1);
            Require(creditedGuard!=null,"guard veteran did not advance");
            d.StrikeSite(id);
            using(Scenario.TimedGameplay(d,mode+"-completed-upgrade-survives-loss"))
                d.Step();
            var completed=d.View(seat);
            Require(completed.Siege && completed.Doctrine==branch,"upgrade lost with lab");
            var fresh=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg).View(seat);
            Require(fresh.Research==0 && !fresh.Siege && fresh.Doctrine==0 && fresh.Delivered==0 &&
                fresh.Units.All(c=>c.Veteran==0),"fresh match inherited upgrades");
            Scenario.ObserveOutcome(predicate,new
            {
                Seat=seat, Branch=branch, completed.Doctrine, completed.Siege, GuardVeteran=creditedGuard!.Veteran,
                FreshDoctrine=fresh.Doctrine, FreshSiege=fresh.Siege
            },casePrefix:casePrefix);
            Console.WriteLine($"PASS progression {seat} branch={branch}, actual work, cancellation, rank and siege.");
        }
        // Commission the active depot with an ordinary paid order.
        // The surveyed ore position, service face and builder are all real.
        private static ((int X,int Y) Lot,int Node) StudyDepot(Duel game,int seat,int worker,int basis)
        {
            var host=game.ResourceFixtureMap;
            var depot=host.Scale.Site(Hull.Depot);
            int pitch=RidgeMap.ReliefPitch;
            var sources=Enumerable.Range(0,host.DrySites).Where(node=>StudyRare(host,game.Config,node))
                .OrderBy(node=>host.ReserveBase(node)!=basis);
            foreach(int node in sources)
            {
                // Stage only the surveyor. Every placement and order below
                // uses the resulting legal report, including nearby deposits.
                var source=host.PickupAt(node,SlotCount/2);
                if(game.View(seat).Layout.Blocked(source.X,source.Y)) continue;
                game.StageReach(worker,source);
                var v=game.View(seat);
                var map=v.Layout;
                if(!v.Observed(node) || v.Remaining[node]<=0 || !map.TrySite(node,out var seen) ||
                    seen!=host.Site(node) || map.PickupAt(node,SlotCount/2)!=source) continue;
                foreach(int bank in new[]{1,-1})
                for(int ring=0;ring<=RidgeHomestead.Radius/pitch;ring++)
                for(int column=-ring;column<=ring;column++)
                {
                    int x=source.X+column*pitch,y=source.Y+bank*(depot.HalfY+2*Clearance+ring*pitch);
                    var site=RidgeSiting.Site(map,0,seat,Hull.Depot,x,y);
                    var door=site.Delivery(SlotCount/2,bank>0);
                    if(!map.Fits(site) || RidgeSiting.InUse(v,site,worker) ||
                        !RidgeConvoy.Clear(map,Hull.Worker,source.X,source.Y,door.X,door.Y) ||
                        !RidgeSiting.WorkFaces(map,site).Any() ||
                        RidgeSiting.Probe(v,worker,Hull.Depot,x,y).Length>0) continue;
                    Order(game,seat,Maneuver.PlaceDepot,worker,x,y);
                    Require(!Actor(game,seat,worker).RouteHeld,$"No route to depot {x}/{y} from {map.Code} seat {seat}");
                    return ((x,y),node);
                }
            }
            throw new InvalidOperationException($"No supported depot facing an inland rare seam on {host.Code}, seat {seat}, preferred seam {basis}");
        }

        // Current inland fields split each production budget over linked
        // seams. Count each independently, then restore its total to detect
        // both a missing share and a duplicated grant.
        private static void Density(Duel game,DuelView v,bool both)
        {
            var m=v.Layout;
            int home=HomeNode(v.HomePad);
            // These palette rows are nominal resource grants. Both are
            // contestable regardless of which district this player drew.
            for(int palette=0;palette<RidgeMap.Banks;palette++)
            foreach(bool rare in new[]{false,true})
            {
                int id=Mine(palette)+(rare?1:0);
                var group=Enumerable.Range(0,m.DrySites).Where(i=>!m.CoastNode(i) &&
                    m.ReserveBase(i)==id).ToArray();
                int budget=ExpectedExpansion(v.Config,rare,v.Config.Deposit(id),v.SeatCount),share=budget/(1+m.Pairs);
                Require(group.Length==1+m.Pairs && group.All(i=>m.DepositClass(i).Bank==palette &&
                    IsRare(m.DepositClass(i).Type)==rare && m.Deposit(v.Config,i,v.SeatCount)==(i==id ? budget-share*m.Pairs : share)) &&
                    group.Sum(i=>m.Deposit(v.Config,i,v.SeatCount))==budget,$"Inland budget {id} on {m.Code}");
                var front=Enumerable.Range(0,m.FoundingSites).Single(i=>m.DepositClass(i).Bank==palette &&
                    m.DepositClass(i).Type==(rare?2:1));
                Require(group.All(i=>m.Active(v.Config,i) && game.SeamStock(i)>0) &&
                    m.Active(v.Config,front)==both && (game.SeamStock(front)>0)==both,
                    $"Inland activity {id} or front {front} on {m.Code} seat {v.Seat}");
            }
            Require(Enumerable.Range(0,m.DrySites).Where(i=>m.DepositClass(i).Type!=0)
                .All(i=>v.Observed(i) ? v.Remaining[i]==game.SeamStock(i) :
                    (v.SurveyTick(i)>=0)==(v.Remaining[i]>=0)), "Unsurveyed expansion stock leaked");
            var starters=m.Homelands.ToArray().Select(HomeNode).Distinct().ToArray();
            Require(v.Remaining[home]>0 && starters.All(i=>game.SeamStock(i)>0) &&
                Enumerable.Range(0,m.DrySites).Count(i=>!m.CoastNode(i) && game.SeamStock(i)>0)==
                starters.Length+RidgeMap.Banks*(2*(1+m.Pairs)+(both ? 2 : 0)),
                $"Wrong opening supply {m.Code} seat {v.Seat}");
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
                for(int palette=0;palette<RidgeMap.Banks;palette++)
                foreach(int region in new[]{0,1,2})
                {
                    Require(cfg.TrySet(rare?105:104,region,out var set),"zone");
                    int[] chosen=Enumerable.Range(0,board.FoundingSites).Where(i=>board.DepositClass(i).Bank==palette &&
                        board.DepositClass(i).Type!=0 && IsRare(board.DepositClass(i).Type)==rare && board.Active(set,i)).ToArray();
                    Require(chosen.Length==1 && (region==0 || (board.DepositClass(chosen[0]).Type>=3)==(region==1)),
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
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Inland home deployment");
            Order(d,0,Maneuver.Found,0,(int)WorksAction.Commission);
            d.Step();
            int w=Own(d,0,Hull.Worker).Id;
            var other=d.View(0).Units.Last(c=>c.Kind==Hull.Worker).Id;
            for(int seat=0;seat<d.SeatCount;seat++) Density(d,d.View(seat),false);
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
                int initial=Duel.InitialDeposit(d.ResourceFixtureMap,cfg,n,start.SeatCount);
                void CheckStock(string action)
                {
                    var v=d.View(0);
                    int stock=d.SeamStock(n),expected=initial-raw;
                    Require(stock==expected && (v.Observed(n) ? v.Remaining[n]==expected :
                        v.SurveyTick(n)>=0 && v.Remaining[n]>=0 && v.Remaining[n]<=initial),
                        $"{v.Layout.Code} {action} node {n} stock {stock} expected {expected}, " +
                        $"seat {v.Remaining[n]} observed {v.Observed(n)} survey {v.SurveyTick(n)}");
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
            for(int seat=0;seat<d.SeatCount;seat++) Density(d,d.View(seat),true);
            Adjust(d,10,0);Require(d.View(0).Units.Any(u=>u.Seat==1),"fog off");
            Adjust(d,10,1);Require(!d.View(0).Units.Any(u=>u.Seat==1),"fog on");
            Require(!d.Paused,"live editing paused play");
            Console.WriteLine($"PASS live density with linked shares and both supply palettes, 3 zones, 2/3/4 cuts, 112 split rates, two physical deliveries x3, running fog transitions. Revisions={d.ConfigRevision}.");
        }
        private static void ReportStandardOpening(string group,object membership) =>
            Console.WriteLine($"OPENING STANDARD {group} {System.Text.Json.JsonSerializer.Serialize(membership)}");

        internal static int StandardSurveyCount =>
            int.Parse(Environment.GetEnvironmentVariable("RIDGE_SEEDS")??"512");

        internal static void StandardChecks()
        {
            var foundingOrigin=StandardFoundingOrigin();
            Scenario.Probe(LiveEconomy);
            const int scaleSeed=613;
            var compact=RidgeMap.Generate(scaleSeed,true);
            var full=RidgeMap.Generate(scaleSeed);
            Require(compact[0]!=full[0] && Enumerable.Range(1,RidgeMap.Fields-1).All(i=>compact[i]==full[i]) &&
                Enumerable.Range(1,RidgeMap.Fields-1).Any(i=>compact[i]!=0),"mismatched scale survey");
            Console.WriteLine($"SCALE matched public survey seed={scaleSeed} except offset");
            Scenario.Probe(CheckAllDoctrines);
            Survey(StandardSurveyCount,foundingOrigin);
            foreach(var map in new[]{compact,full})
            {
                var covered=new HashSet<int>();
                var travelled=new List<int[]>();
                for(int draw=0;draw<map.PairedDrawCount;draw++)
                {
                    var pair=map.PairedHomes(draw);
                    if(covered.Contains(pair.First) && covered.Contains(pair.Second)) continue;
                    for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                    {
                        SurveyTravel(map,ReferenceEquals(map,compact),seat,draw);
                        travelled.Add(new[]{draw,seat});
                    }
                    covered.Add(pair.First);
                    covered.Add(pair.Second);
                }
                ReportStandardOpening("travel",new { Board=BoardLabel(scaleSeed,ReferenceEquals(map,compact)),
                    Survey=map.SurveyStamp.ToString("X16"), Homes=map.Homelands.ToArray(), Travelled=travelled });
            }
        }
    }
}
