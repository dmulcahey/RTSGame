#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Stage the builder at a real work face. The chosen paid depot
        // may not consume the endpoint of the lane we are trying to test.
        private static RidgeSite ReceivingYard(Duel d,int seat,int builder,int y,int near,int? lane=null)
        {
            var view=d.View(seat);
            var m=view.Layout;
            int sign=view.BankOf(seat)==0 ? -1 : 1;
            for(int depth=Bank*2;depth<=Bank*4;depth+=RidgeMap.ReliefPitch)
            foreach(int i in new[]{0,-1,1,-2,2,-3,3,-4,4,-5,5,-6,6})
            {
                int ux=OriginX+sign*depth, uy=y+i*RidgeMap.ReliefPitch;
                var site=RidgeSiting.Site(m,0,seat,Hull.Depot,ux,uy);
                if(!m.Fits(site) || depth<=Math.Abs(near-OriginX)+site.HalfX+Clearance) continue;
                bool FaceClear((int X,int Y) stand)
                {
                    if(lane is not int slot) return true;
                    foreach(bool upper in new[]{true,false})
                    {
                        var point=site.Delivery(slot,upper);
                        int gap=m.Scale.Gap(Hull.Worker,Hull.Worker);
                        if(Math.Abs(point.X-stand.X)+Math.Abs(point.Y-stand.Y)>=gap &&
                            RidgeConvoy.Fits(m,Hull.Worker,point.X,point.Y) &&
                            RidgeConvoy.Clear(m,Hull.Worker,OriginX+sign*Math.Abs(near-OriginX),point.Y,
                                point.X,point.Y)) return true;
                    }
                    return false;
                }
                foreach(var stand in site.WorkFrontage(m))
                {
                    if(!d.OpenForStage(builder,stand.X,stand.Y) || !FaceClear(stand) ||
                        Math.Abs(stand.Y-y)<m.Scale.Gap(Hull.Worker,Hull.Patrol) &&
                        Math.Abs(stand.X-OriginX)<=Math.Abs(near-OriginX)) continue;
                    d.StageReach(builder,stand);
                    if(RidgeSiting.Probe(d.View(seat),builder,Hull.Depot,ux,uy)=="") return site;
                }
            }
            throw new InvalidOperationException($"No receiving yard on {m.Code} bank {seat}");
        }

        // #280. Stage one inbound load and the people at the two landings.
        // From readiness onwards both sides use the ordinary command path.
        public static void ConvoyDecision()
        {
            foreach (int seat in new[] { 0, 1 }) ConvoyDecision(seat, null);
        }

        // Optional capture stops expose only a pair of decoded player reports.
        internal static void ConvoyDecision(int seat, Action<string, DuelView, DuelView>? capture)
        {
            var survey = RidgeMap.Generate(615, true);
            var cfg = Preset((GridField("startAlloy"), 500));
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg, false, survey);
            var initial=d.View(seat);
            var m=initial.Layout;
            const int link = 2, load = 7;
            int rival = 1-seat, sign = seat == 0 ? -1 : 1;
            // An off-centre footing in the working reach. The upstream
            // crossing can be on a different course altogether.
            (int Y,int Far,int Near,int Ambush,int ScoutX) Footing()
            {
                int pitch=RidgeMap.ReliefPitch/4;
                var band=m.BridgeBand(link);
                int start=m.SpanY(link)+237;
                for(int j=0;j<=(band.Max-band.Min)/pitch+2;j++)
                {
                    int at=start+(j%2==0 ? -j/2 : (j+1)/2)*pitch;
                    if(at==m.SpanY(link) || !m.CanBridge(link,at)) continue;
                    var deck=m.WithGround(m.OpenMask|(1<<link),link,at,m.ClearedMask);
                    for(int depth=Bank+2*Clearance;depth<=Bank*2;depth+=pitch)
                    {
                        int a=OriginX-sign*depth, b=OriginX+sign*20000;
                        if(!deck.Clear(a,at,b,at) || !RidgeConvoy.Clear(m,Hull.Worker,a,at,a,m.MainY) ||
                            !RidgeConvoy.Fits(m,Hull.Patrol,a-sign*2800,at) ||
                            !RidgeConvoy.Clear(deck,Hull.Worker,a,at,b,at) ||
                            !RidgeConvoy.Clear(deck,Hull.Patrol,a-sign*2800,at,b,at)) continue;
                        foreach(int offset in new[]{-6000,2800,6000})
                        {
                            int lookout=a+sign*offset;
                            int entry=m.MainY-4800;
                            if(!RidgeConvoy.Clear(m,Hull.Scout,lookout,at,lookout,entry)) continue;
                            var forward=new RidgeVision.Source(0,lookout,entry,
                                RidgeAdvance.Observe(cfg,0,initial.Own,Hull.Scout,0,false));
                            for(int h=m.MainY+cfg.Sight(Hull.Patrol);h-at>cfg.Sight(Hull.Scout);h-=pitch)
                                if(m.FireLine(a,h,a,m.MainY) && forward.Covers(initial,a,h) &&
                                    RidgeConvoy.Clear(m,Hull.Patrol,a,h,a,m.MainY-6300))
                                    return (at,a,b,h,lookout);
                        }
                    }
                }
                throw new InvalidOperationException($"No convoy crossing and scout approach on {m.Code}, bank {seat}");
            }
            var (y,far,near,ambush,scoutX)=Footing();
            Require(m.CanBridge(link,y) && !m.CanBridge(link,m.MainY),
                $"Invalid field footing or overlapping main deck on {m.Code}");
            // A fixed pad can be entirely surrounded by timber. Use the
            // actual placement command at an accessible service face.
            int builder=Own(d,seat,Hull.Worker).Id;
            var yard=ReceivingYard(d,seat,builder,y,near);
            int Stage(int team,Hull role,int x,int at,bool load=false)
            {
                Require(d.OpenProjectStand(role,x,at),$"No {role} stand {(x,at)}");
                return d.SpanFixture(team,role,link,x-m.SpanX(link),at-m.SpanY(link),load);
            }
            int engineer=Stage(seat,Hull.Worker,RidgeBridgePermit.StandX(m,link,seat,Hull.Worker),y);
            int worker=Stage(seat,Hull.Worker,far,y,true);
            int guard=Stage(seat,Hull.Patrol,far-sign*2800,y);
            int scout=Stage(seat,Hull.Scout,scoutX,y);
            int gun=Stage(rival,Hull.Patrol,far,ambush);
            void Mark(string name) => capture?.Invoke(name, ShelterPacket(d,seat), ShelterPacket(d,rival));
            bool Knows(int s,int id) => d.View(s).Units.Any(c=>c.Id==id);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && cfg.Fog && !Knows(seat,gun) &&
                !Knows(rival,worker) && !m.Clear(far,y,near,y) && m.CanBridge(link,y),
                "Convoy must start under fog with no middle route");

            var side = d.View(seat).Own;
            int price = cfg.BridgePrice(side,true), duration = cfg.BridgeTicks(side,true);
            int balance = cfg.StartAlloy-cfg.Price(Hull.Depot)-price;
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,seat,Maneuver.PlaceDepot,builder,yard.X,yard.Y);
            var unseen = SeatPacket(d.View(rival));
            Order(d,seat,Maneuver.SiteBridge,engineer,link,y);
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
            Require(open.Layout.Open(link) && open.Layout.SpanY(link)==y && open.Layout.Clear(far,y,near,y) &&
                open.Stock==balance && open.HomeWorks.Online && !d.View(rival).Layout.Open(link) &&
                open.Units.Any(c=>c.Seat==seat && c.Kind==Hull.Depot && c.X==yard.X && c.Y==yard.Y && c.BuildTicks==0),
                $"Missing receiving works, hidden deck or paid footing {seat} on {m.Code} at {y}, open={open.Layout.Open(link)}, clear={open.Layout.Clear(far,y,near,y)}, rival={d.View(rival).Layout.Open(link)}, stock={open.Stock}/{balance}, works={open.HomeWorks.Online}");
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
            bool unloading = false;
            static double Length(int x,int y) => Math.Sqrt((double)x*x+(double)y*y);
            void Travel(string leg, Func<bool> arrived)
            {
                int limit = d.Tick+40*Duel.Rate;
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
                        if (Math.Abs(x-OriginX)>RidgeMap.ThirdHalf) return;
                        Require(Math.Abs(yy-y)<=LaneHalfWidth,"Convoy used the wrong bridge");
                        if (tick<0 && (x-OriginX)*sign>=0) tick=d.Tick;
                    }
                    Deck(s.X,s.Y,ref crossed);
                    Deck(s.GX,s.GY,ref followed);
                    prev = s;
                }
            }
            // The scout's longer sight warns the convoy on its run to Main.
            March(d,seat,worker,(far,m.MainY));
            March(d,seat,scout,(scoutX,m.MainY-4800));
            Travel("recon",()=>Knows(seat,gun));
            var spotted = ShelterPacket(d,seat);
            var foe = spotted.Units.Single(c=>c.Id==gun);
            var withoutScout = d.View(seat);
            withoutScout.Units = withoutScout.Units.Where(c=>c.Id!=scout).ToArray();
            Require(foe.Seat==rival && foe.Kind==Hull.Patrol && prev.Y>y && prev.Y<m.MainY &&
                !Knows(rival,worker) && RidgeVision.Current(spotted,foe.X,foe.Y) &&
                !RidgeVision.Current(withoutScout,foe.X,foe.Y),$"Scout did not reveal the initial danger on {m.Code} at {(far,y)}, watch {ambush}, scout={Actor(d,seat,scout).Y}, worker={prev.Y}, seen={Knows(rival,worker)}, private={RidgeVision.Current(withoutScout,foe.X,foe.Y)}");
            Mark("spotted");
            Order(d,seat,Maneuver.Stop,worker);
            int halt = prev.Y;
            March(d,rival,gun,(far,m.MainY-6300));
            Travel("approach",()=>At(Actor(d,rival,gun),(far,m.MainY-6300)));
            var seen = ShelterPacket(d,rival);
            var target = seen.Units.Single(c=>c.Id==worker);
            Require(seen.Passages[link].Seen && seen.Passages[link].Y==y && target.Cargo==0 &&
                seen.Units.Single(c=>c.Id==guard).EscortId==0 && target.TargetY==target.Y,
                "Visible actors exposed cargo or escort policy");
            Order(d,rival,Maneuver.Attack,gun,target.Id);
            Travel("fire",()=>prev.Status==Standby.Unsafe && Actor(d,seat,worker).Health<target.Health);
            var fight = ShelterPacket(d,seat);
            // A physical impact discloses the target. The shooter is
            // reported on the matching launch, never inferred from aim.
            bool Hit(int from,int to)
            {
                foreach(var shot in fight.Events)
                    if(shot.Source==from && shot.Phase==RidgeEventPhase.Launch &&
                        fight.Events.Any(hit=>hit.Phase==RidgeEventPhase.Impact &&
                            hit.LaunchSerial==shot.Serial && hit.Target==to && hit.Damage>0))
                        return GuardTrace(fight,from,to,shot.Serial).Damage>0;
                return false;
            }
            Require(prev.Y==halt && prev.X==far && Hit(gun,worker) && Hit(guard,gun) &&
                RidgeStanding.Support(fight,fight.Units.Single(c=>c.Id==guard)).Status.Contains("enemy"),
                "Expected an interrupted haul and local counterfire");
            Mark("under-fire");
            March(d,rival,gun,(OriginX,m.MainY));
            Travel("guard Main",()=>At(Actor(d,rival,gun),(OriginX,m.MainY)) && prev.Status==Standby.Ready);
            Require(prev.Y==halt && Knows(seat,gun),"Main must be visibly defended at redirect");
            int mouth = OriginX-sign*Bank;
            March(d,seat,worker,(mouth,y));
            Mark("redirect");
            Travel("turn",()=>prev.X==mouth && prev.Y==y);
            March(d,seat,worker,(near,y));
            Travel("deck",()=>crossed>0);
            Mark("deck");
            Travel("landing",()=>prev.X==near && prev.Y==y);
            Require(followed>0 && sign*(prev.GX-OriginX)>Bank && prev.Status==Standby.Ready,
                "Escort failed to land");
            var landing = ShelterPacket(d,seat);
            Require(landing.Delivered==0,"Credit before reaching the depot");
            Order(d,seat,Maneuver.Gather,worker,HomeNode(landing.HomePad));
            unloading=true;
            Travel("receive",()=>prev.Stock!=balance);
            var receipt = ShelterPacket(d,seat);
            var receiver=new RidgeSite(receipt.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Depot &&
                c.X==yard.X && c.Y==yard.Y && c.BuildTicks==0));
            Require(Enumerable.Range(0,SlotCount).Any(i=>receiver.Delivery(i,true)==(prev.X,prev.Y) ||
                receiver.Delivery(i,false)==(prev.X,prev.Y)) &&
                prev.Cargo==0 && receipt.Delivered==total && receipt.Stock==balance+total &&
                receipt.HomeWorks.Rack==open.HomeWorks.Rack-extra && !Knows(rival,worker),
                "Incorrect depot, private load, rack or credit");
            Mark("receipt");
            Order(d,seat,Maneuver.Stop,worker);
            int finish=d.Tick+Duel.Rate;
            Travel("settle",()=>d.Tick==finish);
            Require(prev.Status==Standby.Ready && d.View(seat).Delivered==total &&
                d.View(rival).Stock==cfg.StartAlloy && d.View(rival).Delivered==0,"Duplicated or rival payment");
            Console.WriteLine($"PASS convoy bank={seat} y={y} quote={price}/{duration} scout={spotted.Tick} hit={fight.Tick} worker={worker}@{crossed} guard={guard}@{followed} peak={peak} depot={yard.X}/{yard.Y}@{receipt.Tick} cargo={load} rack={extra} stock={balance}->{receipt.Stock}");
        }
    }
}
