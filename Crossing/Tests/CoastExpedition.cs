#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Opt in to the longer opening. No fixture actors, privileged orders,
        // extra resources or idle rival. Sample the same two private reports
        // that the running opponents receive. End on decisions, not a winner.
        public static void CoastExpedition()
        {
            var board=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds().WithCoast();
            var cfg=RidgeConfig.Default;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,board,worldScale:false);
            d.Think(0);
            d.Think(1);
            Require(d.BothReady && cfg.Fog && cfg.ThinkTicks<=BattleEvent.RetentionTicks,"Coast expedition setup");
            var evidence=new[]{new Expedition(),new Expedition()};
            d.Step();
            while(d.Winner<0 && d.Tick<=40000)
            {
                for(int seat=0;seat<2;seat++)
                {
                    var before=d.View(seat);
                    d.Think(seat);
                    evidence[seat].Observe(before,d.View(seat));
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
            private bool skimmer,cutter,ferry;
            internal bool Ready=>dock!=0 && skimmer && cutter && ferry && receipt!=0 && volley!=0 && acting!=0;

            internal void Observe(DuelView before,DuelView after)
            {
                int tick=before.Tick;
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
                    if(u.Kind==Hull.Ferry && u.State==Work.Land && landed==0 &&
                       RidgeFleet.TryRamp(after.Layout,u.TargetX,u.TargetY,out var p) && p.Region==1-after.Seat)
                        foreach(var r in after.Residents)
                            if(r.Host==u.Id && r.Kind==Hull.Patrol && guard!=r.Id)
                            {
                                Require(r.Crew.Lineage>0 && after.Units.All(c=>c.Id!=r.Id),"Invalid passenger");
                                guard=r.Id; lineage=r.Crew.Lineage; boarded=tick;
                            }
                    if(u.Id!=guard || acting!=0) continue;
                    Require(u.Crew.Lineage==lineage && after.Residents.All(r=>r.Id!=u.Id),
                        "Lost or duplicated expedition crew");
                    if(landed==0)
                    {
                        Require((u.X<RidgeLayout.OriginX)!=(u.Seat==0) && tick>boarded &&
                            after.Layout.Coast!.Dry(u.X,u.Y,RidgeLayout.Clearance,RidgeLayout.Clearance),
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
                $"receipt={receipt} opposing volley={volley} crew={guard}/{lineage} aboard={boarded} " +
                $"landed={landed} target={target} acted={acting}";
        }
    }
}
