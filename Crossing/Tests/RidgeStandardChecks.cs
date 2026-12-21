#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;
namespace Crossing
{
    public sealed partial class Duel
    {
        // Only test assemblies include the in-place casualty and isolation fixtures.
        internal void QuietRoute(int seat)
        {
            using var edit = new Scenario.Edit(this);
            units.RemoveAll(u => u.Seat==seat ? u.Kind!=Hull.Base : u.Kind!=Hull.Base && u.Kind!=Hull.Patrol);
            foreach (var u in units) u.Damage=0;
        }
        internal void StrikeSite(int id)
        {
            using var edit = new Scenario.Edit(this);
            Find(id)!.Health=0;
        }
        internal int MarchSpeed(int id) => Find(id)!.Speed;
        internal int ShotStrength(int id) => Find(id)!.Damage;
        internal void EarnKill(int seat)
        {
            using var edit = new Scenario.Edit(this);
            var striker=units.First(u=>u.Seat==seat && u.Kind==Hull.Patrol);
            var p=RidgeAdd(1-seat,Hull.Worker,(Round(striker.X),Round(striker.Y)+2200));
            p.Health=1;
            striker.Cooldown=0;
        }
    }
    public static partial class DuelChecks
    {
        private static byte[] SeatPacket(DuelView v) => SeatPacket(v,out _);

        private static byte[] SeatPacket(DuelView v,out DuelView x)
        {
            using var bytes=new MemoryStream();
            using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true)) DuelWire.WriteView(writer,v);
            bytes.Position=0;
            using var r=new BinaryReader(bytes);
            Require(r.ReadByte()==DuelWire.Playing,"survey wire type");
            x=DuelWire.ReadView(r,scale:v.Layout.Scale);
            var map=x.Layout;
            Require(map.Scale.PhysicalRevision==v.Layout.Scale.PhysicalRevision &&
                x.HomePad==v.HomePad && x.HomePads.SequenceEqual(v.HomePads) && x.Research==v.Research &&
                x.AlloyFraction==v.AlloyFraction && x.RareFraction==v.RareFraction && x.Delivered==v.Delivered && x.DeliveredRare==v.DeliveredRare && x.Siege==v.Siege &&
                x.Doctrine==v.Doctrine && x.ResearchSite==v.ResearchSite && x.ResearchTicks==v.ResearchTicks &&
                Enumerable.Range(0,RidgeMap.Fields).All(i=>map[i]==v.Layout[i]) && bytes.Position==bytes.Length,
                "unfaithful private seat packet");
            return bytes.ToArray();
        }
        private static double SurveyRoute(RidgeMap m,(int X,int Y) a,(int X,int Y) b)
        {
            var route=m.Route(a.X,a.Y,b.X,b.Y);
            if (route==null) throw new Exception($"no public route {a} -> {b}");
            double length=0;
            foreach(var c in route)
            {
                Require(m.Clear(a.X,a.Y,c.X,c.Y),"corner clearance");
                length+=Math.Sqrt(Math.Pow(c.X-a.X,2)+Math.Pow(c.Y-a.Y,2)); a=c;
            }
            return length;
        }
        private static void Survey(int count)
        {
            Require(RidgeMap.Reference.Playable(),"reference");
            int paths=0, bytes=0;
            double maxRatio=1,minSpacing=double.MaxValue, longest=0;
            var placements=new HashSet<(int,int)>();
            for(int seed=0;seed<count;seed++)
            {
                var m=RidgeMap.Generate(seed);
                var repeat=seed<4 ? RidgeMap.Generate(seed) : new RidgeMap(Enumerable.Range(0,RidgeMap.Fields).Select(i=>m[i]).ToArray());
                Require(Enumerable.Range(0,RidgeMap.Fields).All(i=>m[i]==repeat[i]),"survey reproduction");
                var routes=new double[2,3];
                for(int seat=0;seat<2;seat++)
                {
                    foreach(var edge in m.Roads(seat))
                        Require(!m.Blocked(edge.X,edge.Y) && !m.Blocked(edge.U,edge.V) &&
                            m.Clear(edge.X,edge.Y,edge.U,edge.V),$"seed {seed} {seat} impassable road {edge}");
                    void Open((int X,int Y) p,string kind)
                    {
                        if(m.Blocked(p.X,p.Y)) throw new Exception($"seed {seed}, seat {seat}, blocked {kind} {p}");
                    }
                    for(int i=0;i<BerthCount;i++) Open(m.Berth(seat,i),"formation");
                    for(int j=0;j<3;j++)
                    {
                        int home=Candidate(seat,j);
                        var h=m.Pad(home);
                        placements.Add(h);
                        for(int k=0;k<j;k++)
                        {
                            var p=m.Pad(Candidate(seat,k));
                            long dx=h.X-p.X, dy=h.Y-p.Y;
                            long scoutSight=RidgeConfig.Default.Sight(Hull.Scout);
                            Require(dx*dx+dy*dy>scoutSight*scoutSight,"bay within default scout radius");
                        }
                        for(int i=0;i<9;i++) Open(m.StartAt(seat,home,i),"start "+i);
                        for(int pad=0;pad<PadCount;pad++) if(Allowed(seat,home,pad))
                        {
                            Open(m.BuildAt(pad),"construction "+pad);
                            if (Structure(pad)==Hull.Tower) continue;
                            for(int i=0;i<SlotCount;i++)
                            {
                                Open(m.ExitAt(pad,i),"exit "+pad);
                                Open(m.DeliveryAt(pad,i,false),"receiving "+pad);
                            }
                            if(j==0 || pad==home) for(int i=0;i<BerthCount;i++) Open(m.Muster(pad,i),"muster "+pad);
                        }
                        for(int i=0;i<SlotCount;i++)
                        {
                            var p=m.PickupAt(HomeNode(home),i);
                            var q=m.DeliveryAt(home,i,false);
                            Open(p,"pickup");
                            Require(m.Clear(p.X,p.Y,q.X,q.Y)&&q.Y==p.Y-4400,"home payback inequality");
                        }
                        if(seed<20)
                        {
                            var from=m.ExitAt(home,0);
                            double distance=double.MaxValue;
                            foreach(int y in new[]{m.MainY,m.BypassY})
                            {
                                var d=SurveyRoute(m,from,(OriginX,y)); paths++;
                                distance=Math.Min(distance,d);
                            }
                            routes[seat,j]=distance;
                            longest=Math.Max(longest,distance);
                        }
                    }
                    for(int id=0;id<SiteCount;id++) if (m.Site(id).Seat==seat && m.Site(id).Type!=0)
                        for(int i=0;i<SlotCount;i++) Open(m.PickupAt(id,i),"loading "+id);
                }
                for(int a=0;a<3;a++) for(int b=0;b<3;b++)
                {
                    var p=m.Pad(Candidate(0,a)); var q=m.Pad(Candidate(1,b));
                    minSpacing=Math.Min(minSpacing,(q.X-p.X)*.001);
                    if(seed<20)
                        maxRatio=Math.Max(maxRatio,Math.Max(routes[0,a]/routes[1,b],routes[1,b]/routes[0,a]));
                }
                if(seed>=8) continue;
                for(int seat=0;seat<2;seat++) for(int own=0;own<3;own++)
                {
                    byte[]? frame=null, later=null;
                    for(int foe=0;foe<3;foe++)
                    {
                        int slots=seat==0 ? own+3*foe : foe+3*own;
                        var d=Scenario.Open(Arena.Ridge,seed%2==0?Side.Custodians:Side.FarShore,Side.FarShore,null,false,m,slots, freePlacement:false);
                        var v=d.View(seat);
                        Require(v.HomeFor(1-v.Seat)<0 && v.HomePad==Candidate(seat,own) &&
                            v.Units.All(c=>c.Seat==seat) && Enumerable.Range(0,SiteCount)
                                .All(i=>m.Site(i).Seat==seat || v.Remaining[i]==-1),"private geography leak");
                        var first=SeatPacket(v);
                        Require(frame==null || first.SequenceEqual(frame),"different packet before discovery");
                        frame=first;
                        Require(d.Apply(0,Ready) && d.Apply(1,Ready),"both ready");
                        var worker=Own(d,seat,Hull.Worker);
                        for(int j=0;j<3;j++)
                        {
                            int blind=Candidate(1-seat,j);
                            Require(!d.Apply(seat,new Directive(Maneuver.Gather,worker.Id,HomeNode(blind))) &&
                                !d.Apply(seat,new Directive(Maneuver.Build,worker.Id,blind,(int)Hull.Base)),"hidden order probing");
                        }
                        Require(!d.Apply(seat,new Directive(Maneuver.Attack,Own(d,seat,Hull.Patrol).Id,
                            Own(d,1-seat,Hull.Base).Id)),"attack by hidden id");
                        for(int t=0;t<64;t++) { d.Step(); d.Think(0); d.Think(1); }
                        var next=SeatPacket(d.View(seat));
                        Require(later==null || next.SequenceEqual(later),"AI responded to hidden occupancy");
                        later=next;
                        bytes++;
                    }
                }
            }
            Console.WriteLine($"SURVEY seeds={count} uniqueHQ={placements.Count} neutralRoutes={paths} seatPairs={bytes} minSpacingMetres={minSpacing:F1} worstTravelRatio={maxRatio:F3} longestNearSpanMetres={longest*.001:F1}");
            Require(minSpacing>=390 && maxRatio<=1.18,"route fairness");
        }
        private static void SurveyTravel(bool compact,int seat,int lane)
        {
            // Same neutral candidate index on both scales. No orders rely on
            // occupancy. Travel to the nominated bay even when it would be empty.
            var layout=RidgeMap.Generate(scaleSeed,compact);
            int candidate=lane==0?0:1;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,null,false,layout,4*candidate, freePlacement:false);
            d.QuietRoute(seat);
            d.Apply(0,Ready);d.Apply(1,Ready);
            int hq=Own(d,seat,Hull.Base).Id;
            Order(d,seat,Maneuver.Train,hq,(int)Hull.Scout);
            Advance(d,d.Config.Duration(Hull.Scout));
            int scout=Own(d,seat,Hull.Scout).Id;
            int sign=seat==0 ? 1 : -1, y=lane==0 ? layout.MainY : layout.BypassY;
            var target=layout.Pad(Candidate(1-seat,candidate));
            var start=d.Tick;
            int bridge=0, first=0, found=0;
            double metres=0;
            var prev=Actor(d,seat,scout);
            foreach(var goal in new (int X,int Y)[]{(OriginX-sign*14300,y),(OriginX+sign*14300,y),
                (target.X-13500*sign,target.Y)})
            {
                March(d,seat,scout,goal);
                for(int j=0; j<5000;j++)
                {
                    d.Step();var v=d.View(seat);
                    var actor=v.Units.Single(c=>c.Id==scout);
                    if(first==0 && v.Units.Any(c=>c.Seat!=seat)) first=d.Tick-start;
                    if(bridge==0 && sign*(actor.X-OriginX)>=0) bridge=d.Tick-start;
                    if(found==0 && v.HomeFor(1-v.Seat)>=0)
                    {
                        Require(v.Units.Any(c=>c.Seat!=seat && c.Kind==Hull.Base),"premature home reveal");
                        found=d.Tick-start;
                    }
                    metres+=Math.Sqrt(Math.Pow(prev.X-actor.X,2)+Math.Pow(prev.Y-actor.Y,2))*.001;
                    prev=actor;
                    if(At(actor,goal)) break;
                    if(j==4999) throw new Exception($"scout stopped at {actor.X},{actor.Y} near {goal}");
                }
            }
            Require(bridge>0 && first>bridge && found>=first,"scout did not establish contact");
            Console.WriteLine($"ROUTE compact={compact} seat={seat} lane={lane} m={metres:F1} crossSeconds={bridge/30.0:F1} firstContactSeconds={first/30.0:F1} foundSeconds={found/30.0:F1} arrivedSeconds={(d.Tick-start)/30.0:F1}");
        }
        private static void CheckAllDoctrines()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                Progression(seat,1,true); Progression(seat,1,false); Progression(seat,2,false);
            }
        }

        private static void Progression(int seat, int branch, bool casualty)
        {
            // Accelerated job durations and reduced, nonzero delivery thresholds.
            // Opening cash alone cannot authorize the field upgrade.
            var cfg=Preset((0,1500),(1,200),(2,50),(5,50),(89,60),(90,20),(91,5),
                (94,90),(95,30),(96,10),(100,1),(101,1));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,seat==0,
                RidgeMap.Generate(163+seat+branch),seat==0?branch:3*branch, freePlacement:false);
            Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"ready for research");
            Order(d,0,Maneuver.Found,0,1); // FS deliveries require a commissioned kiln.
            var v=d.View(seat);
            int h=Own(d,seat,Hull.Base).Id;
            var workers=v.Units.Where(c=>c.Kind==Hull.Worker).OrderBy(c=>c.Id).ToArray();
            int worker=workers[0].Id, builder=workers[^1].Id;
            int node=HomeNode(v.HomePad), lab=Yard(seat);
            int initial=d.MarchSpeed(worker),gun=d.ShotStrength(h);
            Order(d,seat,Maneuver.Gather,worker,node);
            Order(d,seat,Maneuver.Build,builder,lab,(int)Hull.Depot);
            Until(d,3400,()=>d.View(seat).Units.Any(u=>u.Kind==Hull.Depot && u.BuildTicks==0),"study site incomplete");
            int id=Own(d,seat,Hull.Depot).Id;
            var choose=new Directive(Maneuver.Research,id,branch);
            var heavy=new Directive(Maneuver.Train,id,(int)Hull.Heavy);
            var siege=new Directive(Maneuver.Research,id,3);
            Require(!d.Apply(1-seat,choose) && !d.Apply(seat,new Directive(Maneuver.Research,h,branch)) &&
                !d.Apply(seat,choose) && !d.Apply(seat,heavy) && !d.Apply(seat,siege),"study prerequisite bypass");
            var delivered=d.View(seat);
            Require(delivered.Delivered>=30 && delivered.DeliveredRare==0 && Actor(d,seat,worker).Veteran==2,
                "home delivery did not advance veteran worker");
            Order(d,seat,Maneuver.Gather,builder,Mine(seat)+1);
            Until(d,1300,()=>d.View(seat).DeliveredRare>=10,"no rare delivered");
            Order(d,seat,Maneuver.Stop,builder);
            Order(d,seat,Maneuver.Stop,worker);
            var funded=d.View(seat);
            Require(d.Apply(seat,choose) && !d.Apply(seat,choose) &&
                !d.Apply(seat,new Directive(Maneuver.Train,id,(int)Hull.Worker)) &&
                d.View(seat).Stock==funded.Stock-cfg.ProjectAlloy(branch) &&
                d.View(seat).Rare==funded.Rare-cfg.ProjectRare(branch) && d.View(1-seat).Research==0,
                "improper study quote, visibility or occupation");
            SeatPacket(d.View(seat));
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
            var stop=new Directive(Maneuver.CancelResearch,id);
            Require(!d.Apply(1-seat,stop)&&d.Apply(seat,stop)&&!d.Apply(seat,stop) &&
                d.View(seat).Stock==funded.Stock && d.View(seat).Rare==funded.Rare,
                "research refund must use paid quote");
            if(seat==0){ Adjust(d,87,160); Adjust(d,88,20); Adjust(d,89,60); }
            Require(d.Apply(seat,choose),
                "double cancellation, duplicate or missing refund");
            Advance(d,59);
            if(casualty) d.StrikeSite(id);
            d.Step();
            if(casualty)
            {
                Require(d.View(seat).Research==0 && d.View(seat).Doctrine==0 &&
                    d.View(seat).Stock==funded.Stock-cfg.ProjectAlloy(branch) && !d.Apply(seat,stop),
                    "destroyed study completed or refunded");
                RebuildStudy(d,seat,lab,builder,id,branch);
                return;
            }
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
            SeatPacket(d.View(seat));
            Advance(d,cfg.Duration(Hull.Heavy));
            if(seat==1 && branch==2)
                Require(Actor(d,seat,h).Queued==0,"local reserve guard did not resume after research");
            Require(d.View(seat).Units.Any(c=>c.Kind==Hull.Heavy && c.Seat==seat),"no first heavy");
            d.EarnKill(seat);
            d.Step();
            Require(d.View(seat).Units.Any(c=>c.Kind==Hull.Patrol && c.Veteran==1),"guard veteran did not advance");
            d.StrikeSite(id); d.Step();
            Require(d.View(seat).Siege && d.View(seat).Doctrine==branch,"upgrade lost with lab");
            var fresh=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg, freePlacement:false).View(seat);
            Require(fresh.Research==0 && !fresh.Siege && fresh.Doctrine==0 && fresh.Delivered==0 &&
                fresh.Units.All(c=>c.Veteran==0),"fresh match inherited upgrades");
            Console.WriteLine($"PASS progression {seat} branch={branch}, actual work, cancellation, rank and siege.");
        }
        private static int scaleSeed;
        private static void LiveEconomy()
        {
            var cfg=Preset((0,1100),(1,110),(2,50),(5,50),(9,200),(27,7),(28,5),(102,1),(103,1),(104,1),(105,1),(107,35),(108,145));
            for(int cover=2;cover<=4;cover++)
            for(int seed=1;seed<=8;seed++)
            {
                var board=RidgeMap.Generate(seed,false,cover);
                Require(board.CoverCount==cover,"requested cuts missing");
                foreach(bool rare in new[]{false,true})
                for(int seat=0;seat<=1;seat++)
                foreach(int region in new[]{0,1,2})
                {
                    Require(cfg.TrySet(rare?105:104,region,out var set),"zone");
                    int[] chosen=Enumerable.Range(0,SiteCount).Where(i=>board.Site(i).Seat==seat &&
                        board.Site(i).Type!=0 && IsRare(board.Site(i).Type)==rare && board.Active(set,i)).ToArray();
                    Require(chosen.Length==1 && (region==0 || (board.Site(chosen[0]).Type>=3)==(region==1)),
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
            var d=Match(cfg,true);d.Step();
            int w=Own(d,0,Hull.Worker).Id;
            var other=d.View(0).Units.Last(c=>c.Kind==Hull.Worker).Id;
            int yard=Yard(0);
            var v=d.View(0);
            Require(v.Remaining.Count(n=>n>0)==3 && d.View(1).Remaining.Count(n=>n>0)==3,
                "single active alloy and rare deposit plus the home");
            Order(d,0,Maneuver.Build,w,yard,(int)Hull.Depot);
            Until(d,2700,()=>d.View(0).Units.Any(c=>c.Kind==Hull.Depot && c.BuildTicks==0),"density depot");
            Order(d,0,Maneuver.Gather,other,6);
            Adjust(d,104,2);
            Require(Actor(d,0,other).State==Work.Idle && Actor(d,0,other).NodeId==-1 &&
                !d.Apply(0,new Directive(Maneuver.Gather,other,6)), "route or claim survived closed site");
            Adjust(d,104,1);
            foreach(bool rare in new[]{false,true})
            {
                int n=rare?7:6, region=rare?105:104, load=rare?5:7;
                int[] payouts=rare?new[]{165,145,145}:new[]{45,35,35};
                int before=rare?d.View(0).Rare:d.View(0).Stock;
                int total=0,raw=0;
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
                    SeatPacket(paid);
                    Adjust(d,region,1);
                    Require(d.View(0).Remaining[n]==cfg.Deposit(n)-raw,"density toggle recreated ore");
                }
                Adjust(d,rare?74:73,rare?20:100);
                Adjust(d,rare?74:73,cfg.Deposit(n));
                Require(d.View(0).Remaining[n]==cfg.Deposit(n)-raw,"budget slider recreated ore");
                Console.WriteLine($"LIVE node={n} raw={raw} rates={string.Join(",",payouts)} stock={total/100} carry={total%100}/100 remaining={d.View(0).Remaining[n]}");
            }
            Adjust(d,102,2);Adjust(d,103,2);
            Require(d.View(0).Remaining.Count(n=>n>0)==5 && d.View(1).Remaining.Count(n=>n>0)==5,"missing expanded deposits");
            Adjust(d,10,0);Require(d.View(0).Units.Any(u=>u.Seat==1),"fog off");
            Adjust(d,10,1);Require(!d.View(0).Units.Any(u=>u.Seat==1),"fog on");
            Require(!d.Paused,"live editing paused play");
            Console.WriteLine($"PASS live density 3 to 5 per bank, 3 zones, 2/3/4 cuts, 112 split rates, two physical deliveries x3, running fog transitions. Revisions={d.ConfigRevision}.");
        }
        internal static void StandardChecks()
        {
            LiveEconomy();
            for(scaleSeed=613;scaleSeed<813;scaleSeed++)
            {
                var a=RidgeMap.Generate(scaleSeed,true);
                var b=RidgeMap.Generate(scaleSeed);
                if(a[0]!=b[0] && Enumerable.Range(1,RidgeMap.Fields-1).All(i=>a[i]==b[i]) &&
                    Enumerable.Range(1,RidgeMap.Fields-1).Any(i=>a[i]!=0)) break;
            }
            Require(scaleSeed<813,"no matched scale sample");
            Console.WriteLine($"SCALE matched public survey seed={scaleSeed} except offset");
            CheckAllDoctrines();
            Survey(int.Parse(Environment.GetEnvironmentVariable("RIDGE_SEEDS")??"512"));
            for(int lane=0;lane<2;lane++) for(int s=0;s<2;s++)
                foreach(bool compact in new[]{true,false}) SurveyTravel(compact,s,lane);
        }
    }
}
