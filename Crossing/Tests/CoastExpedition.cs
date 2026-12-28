#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // This scenario needs two mainland ports. Neither a permitted
        // foundation nor a dry lip alone proves a route for a home crew.
        // Check one real approach per role before spending a full match.
        // Revisit these probes when worker or patrol clearance changes.
        private static bool ExpeditionAccess(DuelView v)
        {
            var map=v.Layout;
            int bank=v.BankOf(v.Seat);
            Contact OwnCrew(Hull kind)=>v.Units.First(c=>c.Seat==v.Seat && c.Kind==kind);
            var hand=OwnCrew(Hull.Worker);
            var guard=OwnCrew(Hull.Patrol);
            bool Walk(Contact crew,(int X,int Y) q)=>map.MainlandAccess(bank,q.X,q.Y) &&
                RidgeConvoy.Fits(map,crew.Kind,q.X,q.Y) &&
                Duel.FieldRoute(crew.X,crew.Y,q.X,q.Y,map,crew.Kind)!=null;
            bool WorkFace(ShoreSite p)
            {
                var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading,bank);
                return RidgeSiting.WorkFaces(map,lot).Any(q=>Walk(hand,q));
            }
            return DockCandidates(v,hand).Any(WorkFace) &&
                map.Coast.Beaches(bank,guard.X,guard.Y,false)
                    .OrderBy(p=>Battlefield.Length(p.Landing.X-guard.X,p.Landing.Y-guard.Y))
                    .Any(p=>(p.Landing.X<map.MainCourse(p.Landing.Y))==(bank==0) &&
                        RidgeFleet.TryLanding(map,p.X,p.Y,out _) && Walk(guard,p.Landing));
        }

        // Opt in to the longer opening. No fixture actors, privileged orders,
        // extra resources or idle rival. Sample the same two private reports
        // that the running opponents receive. End on decisions, not a winner.
        public static void CoastExpedition()
        {
            var cfg=RidgeConfig.Standard;
            // CoastOpening independently checks the detached east district
            // and its refusal. It cannot supply a two-sided cutter engagement.
            var inland=RidgeMap.Generate(68231,false);
            var control=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,inland);
            Scenario.Order(control,0,Ready);
            Scenario.Order(control,1,Ready);
            control.Step();
            Require(ExpeditionAccess(control.View(0)) && !ExpeditionAccess(control.View(1)),
                $"{inland.Code} detached coast admitted or western route lost");

            var board=RidgeMap.Generate(615,false);
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,board);
            d.Think(0);
            d.Think(1);
            Require(d.BothReady && cfg.Fog && cfg.ThinkTicks<=BattleEvent.RetentionTicks,"Coast expedition setup");
            var evidence=new[]{new Expedition(),new Expedition()};
            d.Step();
            for(int seat=0;seat<2;seat++)
                Require(ExpeditionAccess(d.View(seat)),$"{board.Code} bank {seat} lost mainland port or ramp");
            while(d.Winner<0 && evidence.All(e=>e.Ready || d.Tick<=e.Deadline))
            {
                for(int seat=0;seat<2;seat++)
                {
                    var before=d.View(seat);
                    d.Think(seat);
                    evidence[seat].Observe(d,before,d.View(seat));
                }
                if(evidence.All(e=>e.Ready))
                {
                    for(int i=0;i<2;i++)
                        Console.WriteLine($"PASS autonomous {board.Code} bank {i} {d.View(i).Own} {evidence[i]}");
                    return;
                }
                Advance(d,cfg.ThinkTicks);
            }
            throw new InvalidOperationException($"Coast expedition stopped t={d.Tick} on {board.Code} " +
                $"0 {evidence[0]}, 1 {evidence[1]}");
        }

        private sealed class Expedition
        {
            private int dock,receipt,volley,guard,lineage,boarded,landed,acting,target,x,y;
            private int pickup,walking,rider,ship;
            // Retain the original decision and combat budget. Only the
            // first committed trip of each kind earns its actual travel
            // time. Waiting, repeated orders and stalls cannot extend it.
            internal int Deadline { get; private set; }=40000;
            private bool skimmer,cutter,ferry;
            internal bool Ready=>dock!=0 && skimmer && cutter && ferry && receipt!=0 && volley!=0 && acting!=0;

            internal void Observe(Duel game,DuelView before,DuelView after)
            {
                int tick=before.Tick;
                int bank=after.BankOf(after.Seat);
                void AllowTrip(Contact actor)
                {
                    Deadline+=OrderedTravelTicks(game,after.Seat,actor.Id,(actor.TargetX,actor.TargetY));
                }
                foreach(var u in after.Units)
                {
                    if(u.Seat!=after.Seat) continue;
                    if(u.Kind==Hull.Dock && u.BuildTicks==0)
                    {
                        if(dock==0) dock=tick;
                        foreach(var job in u.Jobs)
                        {
                            Require(job.Alloy==after.Config.Price(job.Kind),"Wrong ship quote");
                            skimmer|=job.Kind==Hull.Skimmer;
                            cutter|=job.Kind==Hull.Cutter;
                            ferry|=job.Kind==Hull.Ferry;
                        }
                    }
                    if(u.Kind==Hull.Skimmer && u.Crew.Credits>0 && receipt==0)
                    {
                        Require(after.Delivered>=after.Config.SkimmerLoad,"Unpaid skimmer receipt");
                        receipt=tick;
                    }
                    if(u.Kind==Hull.Cutter && volley==0)
                        foreach(var e in after.Events)
                            if(e.Source==u.Id && e.Damage>0 && after.Units.Any(c=>c.Id==e.Target &&
                                c.Seat!=u.Seat && c.Kind==Hull.Cutter))
                            {
                                long dx=e.TX-e.X,dy=e.TY-e.Y;
                                Require(Math.Sqrt(dx*dx+dy*dy)>=RidgeFleet.Separation-2,
                                    "Opposing cutter centres overlapped during fire");
                                volley=e.Tick;
                                break;
                            }
                    if(u.Kind==Hull.Patrol && u.State==Work.Board && walking==0 &&
                        after.Units.Any(c=>c.Id==u.BoardingId && c.Seat==u.Seat && c.Kind==Hull.Ferry))
                    {
                        walking=tick; rider=u.Id; ship=u.BoardingId;
                        AllowTrip(u);
                    }
                    if(u.Kind==Hull.Ferry && u.State==Work.Land && boarded==0 &&
                        RidgeFleet.TryRamp(after.Layout,u.TargetX,u.TargetY,out var p))
                    {
                        if(p.Region==bank && pickup==0)
                        {
                            pickup=tick;
                            AllowTrip(u);
                        }
                        if(p.Region==1-bank)
                            foreach(var r in after.Residents)
                                if(r.Host==u.Id && r.Kind==Hull.Patrol)
                                {
                                    Require(r.Crew.Lineage>0 && after.Units.All(c=>c.Id!=r.Id),"Invalid passenger");
                                    guard=r.Id; lineage=r.Crew.Lineage; boarded=tick;
                                    AllowTrip(u);
                                    break;
                                }
                    }
                    if(u.Id!=guard || acting!=0) continue;
                    Require(u.Crew.Lineage==lineage && after.Residents.All(r=>r.Id!=u.Id),
                        "Lost or duplicated expedition crew");
                    if(landed==0)
                    {
                        Require((u.X<after.Layout.MainCourse(u.Y))!=(bank==0) && tick>boarded &&
                            after.Layout.Coast.Dry(u.X,u.Y,RidgeLayout.Clearance,RidgeLayout.Clearance),
                            "Crew did not disembark on the far bank");
                        landed=tick;
                    }
                    // An inland walk off the ramp does not establish a
                    // tactical decision. Require a real attack on a sighting
                    // and subsequent movement or fire from the same unit.
                    if(target!=0 && (u.FiringAt==target || u.AttackId==target && (u.X!=x || u.Y!=y)))
                        acting=tick;
                    if(acting==0 && target!=u.AttackId && u.AttackId>0 &&
                        before.Units.Any(c=>c.Id==u.AttackId && c.Seat!=u.Seat))
                    {
                        target=u.AttackId; x=u.X; y=u.Y;
                    }
                }
            }

            public override string ToString()=>$"dock={dock} paid={skimmer}/{cutter}/{ferry} " +
                $"receipt={receipt} opposing volley={volley} pickup={pickup} patrol={rider} to ferry={ship} at={walking} " +
                $"crew={guard}/{lineage} sailed={boarded} landed={landed} target={target} acted={acting} deadline={Deadline}";
        }
    }
}
