#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Stage the builder at a real work face. The chosen paid depot
        // may not consume the endpoint of the lane we are trying to test.
        private static RidgeSite ReceivingYard(Duel d,int seat,int builder,int y,int near,int sign)
        {
            var view=d.View(seat);
            var m=view.Layout;
            for(int depth=RidgeMap.ReliefPitch;depth<=30_000;depth+=RidgeMap.ReliefPitch)
            foreach(int i in new[]{0,-1,1,-2,2,-3,3,-4,4,-5,5,-6,6})
            {
                int ux=near+sign*depth, uy=y+i*RidgeMap.ReliefPitch;
                var site=RidgeSiting.Site(m,0,seat,Hull.Depot,ux,uy);
                if(!m.Fits(site) || depth<=site.HalfX+Clearance) continue;
                var occupied=m.WithSites(m.Structures.Append(site).ToArray(),m.Supports);
                var receivingFaces=Enumerable.Range(0,SlotCount)
                    .SelectMany(slot=>new[]{site.Delivery(slot,true),site.Delivery(slot,false)})
                    .Concat(Enumerable.Range(0,RidgeSite.Faces).Select(site.Approach))
                    .Distinct()
                    .Where(p=>occupied.Visible(p.X,p.Y,ux,uy) &&
                        RidgeConvoy.Clear(occupied,Hull.Worker,near,y,p.X,p.Y))
                    .ToArray();
                if(receivingFaces.Length==0) continue;
                int gap=m.Scale.Gap(Hull.Worker,Hull.Worker);
                foreach(var stand in site.WorkFrontage(m))
                {
                    if(!d.OpenForStage(builder,stand.X,stand.Y) ||
                        !receivingFaces.Any(p=>!RidgeFleet.Obstructs(stand.X,stand.Y,near,y,p.X,p.Y,gap)) ||
                        Math.Abs(stand.Y-y)<m.Scale.Gap(Hull.Worker,Hull.Patrol) &&
                        sign*(stand.X-near)<=0) continue;
                    d.StageReach(builder,stand);
                    if(RidgeSiting.Probe(d.View(seat),builder,Hull.Depot,ux,uy)=="") return site;
                }
            }
            throw new InvalidOperationException($"No receiving yard on {m.Code} near ({near},{y}) for seat {seat}");
        }

        // #280. Commit both ordinary homesteads before staging the inbound
        // load and ambush. Exercise the convoy through ordinary commands.
        public static void ConvoyDecision()
        {
            foreach (int seat in new[] { 0, 1 }) ConvoyDecision(seat, null);
            Scenario.Probe(ConvoyDeliveryLane);
        }

        private static RidgeMap ConvoySurvey() => PassageBoard(m=>m.PublicCount>0 && FieldSlot(m,i=>
            m.SpanNearY(i)==m.SpanFarY(i))>=0,"public and private convoy approaches",true,615);

        // Keep the two joined convoy journeys above, which may use an ordinary
        // approach. Isolate the receiving leg with a paid depot on open frontage.
        internal static void ConvoyDeliveryLane()
        {
            const int seat=1, rival=0, load=7;
            var cfg=Preset((GridField("startAlloy"),500));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,ConvoySurvey());
            Require(d.Apply(rival,Ready) && d.Apply(seat,Ready) && d.AllActiveSeatsReady,
                "Numbered delivery lane: homesteads failed to commit");
            var opening=ShelterPacket(d,seat);
            var map=opening.Layout;
            var hq=Own(d,seat,Hull.Base);
            int builder=Own(d,seat,Hull.Worker).Id, node=HomeNode(opening.HomePad);
            var pickups=Enumerable.Range(0,SlotCount).Select(i=>map.PickupAt(node,i)).ToArray();
            int pitch=RidgeMap.ReliefPitch;
            static long Distance((int X,int Y) a,(int X,int Y) b)
            {
                long x=(long)a.X-b.X, y=(long)a.Y-b.Y;
                return x*x+y*y;
            }
            (RidgeSite Site,(int X,int Y) Start) Yard()
            {
                foreach(var centre in SurveyStands(map,(hq.X,hq.Y)))
                {
                    long distance=Distance(centre,(hq.X,hq.Y));
                    if(distance<64L*pitch*pitch || pickups.Any(p=>p.Y>=centre.Y)) continue;
                    var site=RidgeSiting.Site(map,0,seat,Hull.Depot,centre.X,centre.Y);
                    if(!map.Fits(site)) continue;
                    var occupied=map.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
                    var lanes=Enumerable.Range(0,SlotCount).Select(i=>site.Delivery(i,true)).ToArray();
                    foreach(var edge in new[]{lanes[0],lanes[^1]})
                    {
                        var start=(X:edge.X,Y:edge.Y-pitch);
                        if(!d.OpenProjectStand(Hull.Worker,start.X,start.Y) || !lanes.All(p=>
                            occupied.Visible(p.X,p.Y,site.X,site.Y) &&
                            RidgeConvoy.Clear(occupied,Hull.Worker,start.X,start.Y,p.X,p.Y))) continue;
                        int nearest=Enumerable.Range(0,SlotCount).OrderBy(i=>Distance(start,pickups[i])).First();
                        if(nearest==SlotCount/2 || !d.OpenProjectStand(Hull.Worker,pickups[nearest].X,pickups[nearest].Y))
                            continue;
                        foreach(var stand in site.WorkFrontage(map))
                        {
                            if(stand.Y<=site.Y || !d.OpenForStage(builder,stand.X,stand.Y)) continue;
                            d.StageReach(builder,stand);
                            if(RidgeSiting.Probe(d.View(seat),builder,Hull.Depot,site.X,site.Y)=="")
                                return (site,start);
                        }
                    }
                }
                throw new InvalidOperationException($"No clear numbered Depot frontage on {map.Code}");
            }

            var (yard,departure)=Yard();
            int startTick=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,"ConvoyDecision/ConvoyDeliveryLane");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,seat,Maneuver.PlaceDepot,builder,yard.X,yard.Y);
            int Receiver() => d.View(seat).Units.SingleOrDefault(c=>c.Seat==seat && c.Kind==Hull.Depot &&
                c.X==yard.X && c.Y==yard.Y && c.BuildTicks==0)?.Id ?? 0;
            Until(d,Math.Max(cfg.Duration(Hull.Depot),cfg.WorksSeat)+Duel.Rate,
                ()=>Receiver()>0 && d.View(seat).HomeWorks.Online,"Numbered delivery Depot did not open");
            int depot=Receiver();
            Require(d.OpenProjectStand(Hull.Worker,departure.X,departure.Y),"Numbered delivery approach occupied");
            int worker=d.StageCrossingActor(seat,Hull.Worker,departure.X,departure.Y,ore:true);
            var before=ShelterPacket(d,seat);
            int rack=Math.Min(before.HomeWorks.Rack,cfg.WorksRelease);
            Require(rack>0 && before.HomeWorks.Arrears==0 && before.KnownSeam(node) &&
                before.Stock==cfg.StartAlloy-cfg.Price(Hull.Depot) && before.Delivered==0 &&
                before.Units.Single(c=>c.Id==worker).Cargo==load && d.HarvestSample(worker).Source==node,
                "Numbered delivery did not start with a paid yard, known load and active rack");

            Order(d,seat,Maneuver.Gather,worker,node);
            var dispatch=ShelterPacket(d,seat);
            var carrier=dispatch.Units.Single(c=>c.Id==worker);
            var receiver=new RidgeSite(dispatch.Units.Single(c=>c.Id==depot));
            var target=(X:carrier.TargetX,Y:carrier.TargetY);
            int lane=Array.FindIndex(Enumerable.Range(0,SlotCount).Select(i=>receiver.Delivery(i,true)).ToArray(),
                p=>p==target);
            Require(lane>=0 && !Enumerable.Range(0,RidgeSite.Faces).Any(i=>receiver.Approach(i)==target) &&
                d.HarvestSample(worker).Receiver==depot && target!=departure && At(carrier,departure) &&
                carrier.Cargo==load && dispatch.Stock==before.Stock && dispatch.Delivered==before.Delivered &&
                dispatch.HomeWorks.Rack==before.HomeWorks.Rack,
                $"Convoy selected a different receiver or a generic approach at {target} on {map.Code}");
            Until(d,TravelTicks(d,seat,worker,target)+10*Duel.Rate,
                ()=>d.View(seat).Delivered>before.Delivered,"Numbered delivery stalled");
            var receipt=ShelterPacket(d,seat);
            var arrived=receipt.Units.Single(c=>c.Id==worker);
            var other=ShelterPacket(d,rival);
            int total=load+rack;
            Require(At(arrived,receiver.Delivery(lane,true)) && arrived.Cargo==0 && receipt.Tick>before.Tick &&
                receipt.Stock==before.Stock+total && receipt.Delivered==before.Delivered+total &&
                receipt.HomeWorks.Rack==before.HomeWorks.Rack-rack && other.ReportedContact(worker)==null &&
                other.Stock==cfg.StartAlloy && other.Delivered==0,
                $"Numbered delivery {lane} failed to settle once at {target} on {map.Code}");
            Order(d,seat,Maneuver.Stop,worker);
            Advance(d,Duel.Rate);
            Require(d.View(seat).Delivered==receipt.Delivered && d.View(seat).Stock==receipt.Stock,
                "Numbered delivery credited twice");
            ObserveTrail("ConvoyDecision/ConvoyDeliveryLane",
                new { Seat=seat, Depot=depot, Lane=lane, Cargo=carrier.Cargo, Rack=before.HomeWorks.Rack-receipt.HomeWorks.Rack,
                    Delivered=receipt.Delivered-before.Delivered, FinalDelivered=d.View(seat).Delivered,
                    RivalDelivered=other.Delivered, StartTick=startTick, ReceiptTick=receipt.Tick, EndTick=d.Tick });
            Console.WriteLine($"PASS convoy numbered Depot {depot} lane={lane} {departure}->{target} " +
                $"ticks={receipt.Tick-before.Tick} cargo={load} rack={rack} stock={before.Stock}->{receipt.Stock}");
        }

        // Optional capture stops expose only a pair of decoded player reports.
        internal static void ConvoyDecision(int seat, Action<string, DuelView, DuelView>? capture)
        {
            var cfg=Preset((GridField("startAlloy"),500));
            const int load=7;
            int rival=1-seat;
            // The two approaches are a comparison of directions. Neither the
            // permit nor its receiving end belongs to a particular player.
            var survey=ConvoySurvey();
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,survey);
            // Commit can accept both inputs and still refuse the pair. The
            // remote builder and ambush actors are outside the opening setup.
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,
                $"Convoy homesteads failed to commit on {survey.Code}");
            var initial=d.View(seat);
            var m=initial.Layout;
            var origin=Own(d,seat,Hull.Base);
            // Cover the real approach to the public deck with the patrol. A parallel
            // buildable reach must leave an independently clear reconnaissance
            // lane and a covered return across the new footing.
            (int Slot,int Y,int Sign,int Far,int Near,int Ambush,int ScoutX,int Main,int Approach,int Along) Footing()
            {
                int pitch=RidgeMap.ReliefPitch/4;
                for(int slot=m.PublicCount;slot<m.SpanCount;slot++)
                {
                    int end=RidgeBridgePermit.EndOf(m,slot,origin.X,origin.Y);
                    int sign=end==0 ? -1 : 1;
                    int entry=m.BridgeAnchor(slot,1-end).X,exit=m.BridgeAnchor(slot,end).X;
                    var band=m.BridgeBand(slot);
                    int start=m.SpanY(slot)+237;
                    for(int j=0;j<=(band.Max-band.Min)/pitch*2+4;j++)
                    {
                        int at=start+(j%2==0 ? -j/2 : (j+1)/2)*pitch;
                        if(at==m.SpanY(slot) || !m.CanBridge(slot,at)) continue;
                        var deck=m.WithGround(m.OpenMask.With(slot),slot,at,m.ClearedMask);
                        foreach(int main in Enumerable.Range(0,m.PublicCount).Where(m.Open)
                            .OrderBy(i=>Math.Abs((long)m.SpanY(i)-at)))
                        {
                            int approach=m.SpanY(main),along=Math.Sign(approach-at);
                            if(along==0 || m.CanBridge(slot,approach) ||
                                Math.Abs(approach-at)>40*cfg.Speed(Hull.Worker,initial.Own)) continue;
                            for(int depth=2*Clearance;depth<=12_500;depth+=pitch)
                            {
                                int a=entry-sign*depth,b=exit+sign*7500;
                                if(!deck.Clear(a,at,b,at) || !RidgeConvoy.Clear(m,Hull.Worker,a,at,a,approach) ||
                                    !RidgeConvoy.Fits(m,Hull.Patrol,a-sign*2800,at) ||
                                    !RidgeConvoy.Clear(deck,Hull.Worker,a,at,b,at) ||
                                    !RidgeConvoy.Clear(deck,Hull.Patrol,a-sign*2800,at,b,at)) continue;
                                foreach(int offset in new[]{-6000,2800,6000})
                                {
                                    int lookout=a+sign*offset;
                                    int recon=approach-along*4800;
                                    if(!RidgeConvoy.Clear(m,Hull.Scout,lookout,at,lookout,recon)) continue;
                                    var forward=new RidgeVision.Source(0,lookout,recon,
                                        RidgeAdvance.Observe(cfg,0,initial.Own,Hull.Scout,0,false));
                                    if(!forward.Covers(initial,a,approach)) continue;
                                    for(int h=approach+along*cfg.Sight(Hull.Patrol);
                                        along*(h-at)>cfg.Sight(Hull.Scout);h-=along*pitch)
                                        if(m.FireLine(a,h,a,approach) && forward.Covers(initial,a,h) &&
                                            RidgeConvoy.Clear(m,Hull.Patrol,a,h,a,approach-along*6300))
                                            return (slot,at,sign,a,b,h,lookout,main,approach,along);
                                }
                            }
                        }
                    }
                }
                throw new InvalidOperationException($"No convoy crossing and scout approach on {m.Code}, seat {seat}");
            }
            var (link,y,sign,far,near,ambush,scoutX,main,approach,along)=Footing();
            int end=sign<0 ? 0 : 1;
            Require(m.CanBridge(link,y) && !m.CanBridge(link,approach) && m.Open(main),
                $"Invalid field footing or public approach on {m.Code}");
            // A fixed pad can be entirely surrounded by timber. Use the
            // actual placement command at an accessible service face.
            int builder=Own(d,seat,Hull.Worker).Id;
            var yard=ReceivingYard(d,seat,builder,y,near,sign);
            int Stage(int team,Hull role,int x,int at,bool load=false)
            {
                Require(d.OpenProjectStand(role,x,at),$"No {role} stand {(x,at)}");
                return d.SpanFixture(team,role,link,x-m.SpanX(link),at-m.SpanY(link),load);
            }
            var face=RidgeBridgePermit.BridgeFace(m,link,end,y,y,Hull.Worker,0);
            int engineer=Stage(seat,Hull.Worker,face.X,face.Y);
            int worker=Stage(seat,Hull.Worker,far,y,true);
            int guard=Stage(seat,Hull.Patrol,far-sign*2800,y);
            int scout=Stage(seat,Hull.Scout,scoutX,y);
            int gun=Stage(rival,Hull.Patrol,far,ambush);
            void Mark(string name) => capture?.Invoke(name, ShelterPacket(d,seat), ShelterPacket(d,rival));
            bool Knows(int s,int id) => d.View(s).Units.Any(c=>c.Id==id);
            Require(cfg.Fog && !Knows(seat,gun) &&
                !Knows(rival,worker) && !m.Clear(far,y,near,y) && m.CanBridge(link,y),
                "Convoy must start under fog with no middle route");

            var side = d.View(seat).Own;
            int price = cfg.BridgePrice(side,true), duration = cfg.BridgeTicks(side,true);
            int balance = cfg.StartAlloy-cfg.Price(Hull.Depot)-price;
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,seat,Maneuver.PlaceDepot,builder,yard.X,yard.Y);
            var unseen = SeatPacket(d.View(rival));
            Require(d.Apply(seat,RidgeBridgePermit.Place(m,engineer,link,y,y)),"Exact field installation rejected");
            var quote = ShelterPacket(d,seat).Passages[link];
            Require(quote.Builder==engineer && quote.Total==duration && quote.Y==y &&
                d.View(seat).Stock==balance && unseen.SequenceEqual(SeatPacket(d.View(rival))),
                "Convoy lost the quote or disclosed the site");
            Advance(d,duration-1);
            var almost = ShelterPacket(d,seat);
            var dark = ShelterPacket(d,rival);
            Require(almost.Passages[link].Left==1 && !almost.Layout.Clear(far,y,near,y) &&
                !dark.Passages[link].Seen && dark.Passages[link].Y==m.SpanY(link) &&
                dark.Passages[link].Builder==0 && dark.Passages[link].Total==0,
                "Early deck or leaked construction");
            Mark("last-work");
            d.Step();
            var open = ShelterPacket(d,seat);
            var unobserved = ShelterPacket(d,rival);
            Require(!unobserved.Layout.Open(link) && !unobserved.Passages[link].Seen &&
                !unobserved.Passages[link].Built && unobserved.Passages[link].LastSeen<0 &&
                unobserved.Passages[link].Y==m.SpanNearY(link) && unobserved.Passages[link].FarY==m.SpanFarY(link),
                $"Installed crossing {link} disclosed before observation on {m.Code} to seat {rival}");
            Require(open.Layout.Open(link) && open.Layout.SpanY(link)==y && open.Layout.Clear(far,y,near,y) &&
                open.Stock==balance && open.HomeWorks.Online &&
                open.Units.Any(c=>c.Seat==seat && c.Kind==Hull.Depot && c.X==yard.X && c.Y==yard.Y && c.BuildTicks==0),
                $"Missing receiving works, hidden deck or paid footing {seat} on {m.Code} at {y}, open={open.Layout.Open(link)}, clear={open.Layout.Clear(far,y,near,y)}, rival={unobserved.Layout.Open(link)}, stock={open.Stock}/{balance}, works={open.HomeWorks.Online}");
            var paidDeck=open.Layout.Deck(link);
            var entrance=Actor(d,seat,engineer);
            var rest=(from depth in Enumerable.Range(0,12)
                from dir in new[]{1,-1}
                let x=entrance.X+sign*depth*(RidgeMap.ReliefPitch/4)
                let dy=dir*(LaneHalfWidth+m.Scale.Gap(Hull.Worker,Hull.Patrol))
                where d.OpenProjectStand(Hull.Worker,x,y+dy) &&
                    RidgeConvoy.Clear(open.Layout,Hull.Worker,entrance.X,entrance.Y,x,y+dy)
                select (x,y+dy)).First();
            March(d,seat,engineer,rest);
            Until(d,Duel.Rate*10,()=>At(Actor(d,seat,engineer),rest),"Clear landing");
            Mark("open");

            Order(d,seat,Maneuver.Escort,guard,worker);
            Order(d,seat,Maneuver.Stance,guard,(int)FirePolicy.ArmedOnly);
            int crossed = -1, followed = -1, peak = 0;
            int clearance=m.Scale.Gap(Hull.Worker,Hull.Patrol);
            int stride = cfg.Speed(Hull.Worker,side)/Duel.Rate;
            int leash = cfg.EscortGap+cfg.Speed(Hull.Worker,side)/5+2;
            var prev = d.CrewStepSample(worker,guard);
            int extra = side==Side.Custodians ? Math.Min(open.HomeWorks.Rack,cfg.WorksRelease) : 0;
            int total = load+extra;
            bool unloading = false, takingField = false;
            static double Length(int x,int y) => Math.Sqrt((double)x*x+(double)y*y);
            int ReturnBudget((int X,int Y) destination)
            {
                var route=d.OrderedNorth(worker);
                Require(route.Length>0 && route[^1]==destination,
                    $"Convoy {seat} has no accepted route from ({prev.X},{prev.Y}) to {destination} at {d.Tick}");
                double mm=RidgeStanding.RouteLength(prev.X,prev.Y,new Stack<(int X,int Y)>(route.Reverse()));
                int speed=Math.Min(cfg.Speed(Hull.Worker,side),cfg.Speed(Hull.Patrol,side));
                // The slower convoy member sets the travel bound. Allow
                // the same ten seconds as the occupied landing turn.
                return checked((int)Math.Ceiling(mm*Duel.Rate/speed)+10*Duel.Rate);
            }
            void Travel(string leg, Func<bool> arrived, int budget=40*Duel.Rate)
            {
                int limit = d.Tick+budget;
                while (!arrived())
                {
                    Require(d.Tick<limit && d.Winner<0,$"Convoy {seat} {leg} stalled at {d.Tick}: {prev}");
                    d.Step();
                    var s = d.CrewStepSample(worker,guard);
                    int gap = (int)Math.Ceiling(Length(s.X-s.GX,s.Y-s.GY));
                    peak = Math.Max(peak,gap);
                    bool paid = unloading && s.Stock==balance+total && s.Cargo==0;
                    if (!s.Free || !s.InSight || s.Escort!=worker || gap<clearance || gap>leash ||
                        Length(prev.X-s.X,prev.Y-s.Y)>stride+2 ||
                        Length(prev.GX-s.GX,prev.GY-s.GY)>cfg.Speed(Hull.Patrol,side)/Duel.Rate+2 ||
                        (!paid && (s.Cargo!=load || s.Stock!=balance)))
                        throw new InvalidOperationException($"Convoy {seat} {leg} t={d.Tick} gap={gap} {prev} -> {s}");
                    void Deck(int x,int yy,ref int tick)
                    {
                        if(!takingField) return;
                        bool onDeck=paidDeck.Contains(x,yy);
                        Require(onDeck || !m.RiverWet(x,yy),
                            $"Convoy {seat} entered water off the paid deck {link} at ({x},{yy}), tick {d.Tick}");
                        if(!onDeck || tick>0) return;
                        double middle=paidDeck.Along(x,yy)-paidDeck.Length/2;
                        if(sign*middle>=0 && Math.Abs(middle)<=RidgeMap.BreakHalf) tick=d.Tick;
                    }
                    Deck(s.X,s.Y,ref crossed);
                    Deck(s.GX,s.GY,ref followed);
                    prev = s;
                }
            }
            // The scout's longer sight warns the convoy on its run to Main.
            March(d,seat,worker,(far,approach));
            March(d,seat,scout,(scoutX,approach-along*4800));
            Travel("recon",()=>Knows(seat,gun));
            var spotted = ShelterPacket(d,seat);
            var foe = spotted.Units.Single(c=>c.Id==gun);
            var withoutScout = d.View(seat);
            withoutScout.Units = withoutScout.Units.Where(c=>c.Id!=scout).ToArray();
            Require(foe.Seat==rival && foe.Kind==Hull.Patrol && along*(prev.Y-y)>0 && along*(approach-prev.Y)>0 &&
                !Knows(rival,worker) && RidgeVision.Current(spotted,foe.X,foe.Y) &&
                !RidgeVision.Current(withoutScout,foe.X,foe.Y),$"Scout did not reveal the initial danger on {m.Code} at {(far,y)}, watch {ambush}, scout={Actor(d,seat,scout).Y}, worker={prev.Y}, seen={Knows(rival,worker)}, private={RidgeVision.Current(withoutScout,foe.X,foe.Y)}");
            Mark("spotted");
            Order(d,seat,Maneuver.Stop,worker);
            int halt = prev.Y;
            March(d,rival,gun,(far,approach-along*6300));
            Travel("approach",()=>At(Actor(d,rival,gun),(far,approach-along*6300)));
            var seen = ShelterPacket(d,rival);
            if(seen.ReportedContact(worker)==null || seen.ReportedContact(guard)==null)
            {
                // The scout can pick up the rival much earlier on this bank,
                // leaving the convoy outside the patrol's first observation.
                // Sweep the known approach toward the public survey row.
                // Stop only on simultaneous contacts and a legal carrier shot.
                var observer=seen.Units.Single(c=>c.Id==gun);
                int pitch=RidgeMap.ReliefPitch/4;
                int surveyY=seen.Layout.SpanY(link);
                int direction=Math.Sign(surveyY-observer.Y);
                int sweepY=observer.Y;
                for(int distance=pitch;distance<=Math.Abs(surveyY-observer.Y);distance+=pitch)
                {
                    int row=observer.Y+direction*distance;
                    if(!RidgeConvoy.Clear(seen.Layout,Hull.Patrol,observer.X,observer.Y,observer.X,row)) break;
                    sweepY=row;
                }
                Require(sweepY!=observer.Y,
                    $"Convoy {seat} has no known patrol sweep from ({observer.X},{observer.Y}) toward survey {surveyY} on {m.Code}");
                var sweep=(X:observer.X,Y:sweepY);
                March(d,rival,gun,sweep);
                bool contactInReach=false;
                Travel("confirm convoy contact",()=>
                {
                    var present=d.View(rival);
                    var patrol=present.Units.Single(c=>c.Id==gun);
                    var carrier=present.ReportedContact(worker);
                    contactInReach=carrier!=null && present.ReportedContact(guard)!=null &&
                        RidgeTargeting.Shot(present,patrol,carrier).InReach;
                    return contactInReach || At(patrol,sweep);
                });
                Require(contactInReach,
                    $"Convoy {seat} patrol finished its sweep without a legal engagement at {sweep}, tick {d.Tick}, " +
                    $"carrier visible={Knows(rival,worker)}, guard visible={Knows(rival,guard)}");
                Order(d,rival,Maneuver.Stop,gun);
                seen=ShelterPacket(d,rival);
            }
            var target = seen.ReportedContact(worker) ??
                throw new InvalidOperationException($"Convoy {seat} carrier {worker} not visible to seat {rival} at {d.Tick}");
            var observedGuard = seen.ReportedContact(guard) ??
                throw new InvalidOperationException($"Convoy {seat} escort {guard} not visible to seat {rival} at {d.Tick}");
            var convoy = ShelterPacket(d,seat);
            Require(convoy.Units.Single(c=>c.Id==worker).Cargo==load &&
                convoy.Units.Single(c=>c.Id==guard).EscortId==worker,
                "Convoy owner lost the physical load or assigned escort");
            Require(target.Cargo==0 && observedGuard.EscortId==0 &&
                (target.TargetX,target.TargetY)==(target.X,target.Y) &&
                (observedGuard.TargetX,observedGuard.TargetY)==(observedGuard.X,observedGuard.Y),
                "Visible actors exposed cargo, escort or destinations to the rival");

            // Contact on the Main approach need not put the paid bridge in
            // sight. Check its disclosure with a scout at the installed shoe
            // in a separate replayable branch, leaving the ambush intact.
            var scouting = Scenario.Staged(d.CaptureCheckpoint().Restore());
            var lookout = CrewStand(open.Layout,link,1-end,Hull.Scout);
            TerrainStand(scouting,open.Layout,rival,Hull.Scout,lookout.X,lookout.Y);
            var surveyed = ShelterPacket(scouting,rival);
            var discovered = surveyed.Passages[link];
            Require(discovered.Seen && discovered.Built && discovered.Open && discovered.LastSeen==scouting.Tick &&
                discovered.Y==y && discovered.FarY==y && discovered.Builder==0 && discovered.Total==0 &&
                surveyed.Layout.Open(link) && surveyed.Layout.SpanNearY(link)==y && surveyed.Layout.SpanFarY(link)==y,
                $"Scout at {lookout} did not observe the finished crossing {link} at {y} on {m.Code}, " +
                $"seat {rival}, seen={discovered.Seen}, built={discovered.Built}, shoes=({discovered.Y},{discovered.FarY})");
            Order(d,rival,Maneuver.Attack,gun,target.Id);
            Travel("fire",()=>prev.Status==Standby.Unsafe && Actor(d,seat,worker).Health<target.Health);
            var interrupted = ShelterPacket(d,seat);
            // A physical impact discloses the target. The shooter is
            // reported on the matching launch, never inferred from aim.
            bool Hit(DuelView view,int from,int to)
            {
                foreach(var shot in view.Events)
                    if(shot.Source==from && shot.Phase==RidgeEventPhase.Launch &&
                        view.Events.Any(hit=>hit.Phase==RidgeEventPhase.Impact &&
                            hit.LaunchSerial==shot.Serial && hit.Target==to && hit.Damage>0))
                        return GuardTrace(view,from,to,shot.Serial).Damage>0;
                return false;
            }
            var heldGuard=interrupted.Units.Single(c=>c.Id==guard);
            string support=RidgeStanding.Support(interrupted,heldGuard).Status;
            Require(prev.Y==halt && prev.X==far && Hit(interrupted,gun,worker) && support.Contains("enemy"),
                $"Convoy {seat} lost interrupted haul proof at tick {d.Tick}: {prev}, " +
                $"expected ({far},{halt}), support={support}");

            // The first hit can land before a trailing escort has a shot.
            // Have the rival press the attack through a clear flank visible
            // in its own report, with room for the convoy guard to respond.
            if(!Hit(interrupted,guard,gun))
            {
                var attack=ShelterPacket(d,rival);
                var terrain=attack.Layout;
                var attacker=attack.Units.Single(c=>c.Id==gun);
                var carrier=attack.Units.Single(c=>c.Id==worker);
                var screen=attack.Units.Single(c=>c.Id==guard);
                int reach=cfg.Reach(Hull.Patrol);
                int pitch=Clearance;
                int steps=reach/pitch;
                int patrolGap=terrain.Scale.Gap(Hull.Patrol,Hull.Patrol);
                int shotGap=RidgeBody.Bound(Hull.Worker,terrain.Scale)+Clearance;
                var positions=from i in Enumerable.Range(-steps,2*steps+1)
                    from j in Enumerable.Range(1,steps)
                    let x=carrier.X+i*pitch
                    let at=carrier.Y+along*j*pitch
                    where RidgeTargeting.Within(terrain,screen,x,at,reach) &&
                        RidgeTargeting.Within(terrain,carrier,x,at,reach) &&
                        !RidgeFleet.Obstructs(carrier.X,carrier.Y,screen.X,screen.Y,x,at,shotGap) &&
                        !RidgeFleet.Obstructs(carrier.X,carrier.Y,attacker.X,attacker.Y,x,at,clearance) &&
                        !RidgeFleet.Obstructs(screen.X,screen.Y,attacker.X,attacker.Y,x,at,patrolGap) &&
                        RidgeConvoy.Clear(terrain,Hull.Patrol,attacker.X,attacker.Y,x,at)
                    orderby Length(attacker.X-x,attacker.Y-at), x, at
                    select (X:x,Y:at);
                var flank=positions.Select(p=>((int X,int Y)?)p).FirstOrDefault() ??
                    throw new InvalidOperationException($"Convoy {seat} has no reported counterfire flank at {d.Tick} " +
                        $"on {m.Code}: attacker=({attacker.X},{attacker.Y}), carrier=({carrier.X},{carrier.Y}), " +
                        $"escort=({screen.X},{screen.Y}), reach={reach}");
                March(d,rival,gun,flank);
                Travel("counterfire approach",()=>At(Actor(d,rival,gun),flank));
                Require(Knows(seat,gun) && Knows(rival,worker),
                    $"Convoy {seat} lost live contact at counterfire position {flank} at {d.Tick}");
                Order(d,rival,Maneuver.Attack,gun,worker);
                int volley=cfg.Period(Hull.Patrol)+RidgeFlightPath.LongestLife;
                Travel($"counterfire at {flank}",()=>Actor(d,rival,gun).Health<attacker.Health,volley);
            }
            var fight = ShelterPacket(d,seat);
            var rivalCombat = ShelterPacket(d,rival);
            Require(prev.Y==halt && prev.X==far && Hit(fight,guard,gun) && Hit(rivalCombat,guard,gun) &&
                prev.Cargo==load && prev.Stock==balance && fight.Delivered==0,
                $"Convoy {seat} lost counterfire or premature credit control at {d.Tick}: {prev}, " +
                $"guard={guard}, rival={gun}, first impact by {interrupted.Tick}, " +
                $"owner events={string.Join(",",fight.Events.Select(e=>$"{e.Tick}/{e.Phase}/{e.Source}/{e.Target}/{e.Damage}"))}");
            Mark("under-fire");
            // Deny the road the worker was ordered to use. A patrol at
            // the bridge midpoint may be beyond sight across a wide reach.
            var mainApproach=(X:far,Y:approach);
            March(d,rival,gun,mainApproach);
            Travel("guard Main",()=>At(Actor(d,rival,gun),mainApproach) && prev.Status==Standby.Ready);
            var redirect=ShelterPacket(d,seat);
            var blocker=redirect.ReportedContact(gun);
            Require(prev.Y==halt && prev.X==far && blocker!=null && blocker.Seat==rival &&
                blocker.Health>0 && blocker.Kind==Hull.Patrol && At(blocker,mainApproach) &&
                RidgeVision.Current(redirect,mainApproach.X,mainApproach.Y),
                $"Convoy {seat} cannot confirm the armed patrol on Main {main} at {mainApproach}, " +
                $"tick {d.Tick}, carrier=({prev.X},{prev.Y}), halted=({far},{halt}), visible={blocker!=null}");
            var mouth=(X:m.BridgeAnchor(link,1-end).X-sign*m.Scale.Wall(Hull.Worker),Y:y);
            March(d,seat,worker,mouth);
            Mark("redirect");
            Travel("turn",()=>(prev.X,prev.Y)==mouth,ReturnBudget(mouth));
            var exit=(X:near,Y:y);
            March(d,seat,worker,exit);
            takingField=true;
            int deadline=d.Tick+ReturnBudget(exit);
            Travel("deck",()=>crossed>0,deadline-d.Tick);
            var transit=ShelterPacket(d,seat);
            Require(transit.Delivered==0 && transit.Units.Single(c=>c.Id==worker).Cargo==load &&
                !Knows(rival,worker),$"Convoy {seat} was revealed or paid on the deck at {d.Tick}");
            Mark("deck");
            Travel("landing",()=>(prev.X,prev.Y)==exit,deadline-d.Tick);
            Require(followed>0 && sign*(prev.GX-m.BridgeAnchor(link,end).X)>0 && prev.Status==Standby.Ready,
                $"Convoy {seat} escort failed to land at {d.Tick}: crossed={crossed}, escort={followed}, {prev}");
            var landing = ShelterPacket(d,seat);
            var receiver=landing.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Depot &&
                c.X==yard.X && c.Y==yard.Y && c.BuildTicks==0);
            int sourceNode=HomeNode(landing.HomePad);
            Require(landing.Delivered==0 && landing.KnownSeam(sourceNode) &&
                d.HarvestSample(worker).Source==sourceNode,
                $"Convoy {seat} landing has early credit or lost its known source {sourceNode} at {d.Tick}");
            Order(d,seat,Maneuver.Gather,worker,sourceNode);
            var order=Actor(d,seat,worker);
            var drop=(X:order.TargetX,Y:order.TargetY);
            int payee=d.HarvestSample(worker).Receiver;
            Require(payee==receiver.Id && AtFace(receiver,drop),
                $"Convoy {seat} expected paid depot {receiver.Id}, got {payee} at {drop}, " +
                $"state={order.State}/{order.Standby}, tick={d.Tick}");
            unloading=true;
            Travel("receive",()=>prev.Stock!=balance,ReturnBudget(drop));
            var receipt = ShelterPacket(d,seat);
            Require(AtFace(receiver,(prev.X,prev.Y)) && prev.Cargo==0 &&
                receipt.Delivered==total && receipt.Stock==balance+total &&
                receipt.HomeWorks.Rack==open.HomeWorks.Rack-extra && !Knows(rival,worker),
                $"Convoy {seat} incorrect depot, private load, rack or credit at {d.Tick}: {prev}, " +
                $"delivered={receipt.Delivered}/{total}, rack={receipt.HomeWorks.Rack}/{open.HomeWorks.Rack-extra}");
            Mark("receipt");
            Order(d,seat,Maneuver.Stop,worker);
            int finish=d.Tick+Duel.Rate;
            Travel("settle",()=>d.Tick==finish);
            Require(prev.Status==Standby.Ready && d.View(seat).Delivered==total &&
                d.View(rival).Stock==cfg.StartAlloy && d.View(rival).Delivered==0,"Duplicated or rival payment");
            ObserveTrail($"ConvoyDecision/{seat}",
                new { Seat=seat, Bridge=link, Approach=main, ScoutTick=spotted.Tick, InterruptedTick=interrupted.Tick,
                    CounterTick=fight.Tick, CarrierTick=crossed, EscortTick=followed, ReceiptTick=receipt.Tick,
                    Load=convoy.Units.Single(c=>c.Id==worker).Cargo, Rack=open.HomeWorks.Rack-receipt.HomeWorks.Rack,
                    Delivered=receipt.Delivered, RivalDelivered=d.View(rival).Delivered, EndTick=d.Tick });
            Console.WriteLine($"PASS convoy seat={seat} slot={link} approach={main} y={y} quote={price}/{duration} scout={spotted.Tick} interrupted={interrupted.Tick} counter={fight.Tick} worker={worker}@{crossed} guard={guard}@{followed} peak={peak} depot={yard.X}/{yard.Y}@{receipt.Tick} cargo={load} rack={extra} stock={balance}->{receipt.Stock}");
        }
    }
}
