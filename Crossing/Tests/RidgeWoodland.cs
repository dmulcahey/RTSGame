#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;
namespace Crossing
{
    public sealed partial class Duel
    {
        internal int AtScreen(int bank,int owner,Hull kind,int dx,int dy,bool relay=false)
        {
            using var edit = new Scenario.Edit(this);
            int direction=bank==0?-1:1;
            var p=layout.Cover(bank,relay?1:0);
            int x=relay?layout.ServicePoint(bank).X-direction*dx:p.X+direction*(p.Width+dx);
            if(layout.Blocked(x,p.Y+dy)) throw new Exception($"Bad site {x},{p.Y+dy}");
            var u=RidgeAdd(owner,kind,(x,p.Y+dy));
            if(RidgeStanding.Armed(kind)) u.Fire=FirePolicy.Hold;
            return u.Id;
        }
    }
    public static partial class DuelChecks
    {
        internal static void Woodland()
        {
            var settings=Preset((GridField("treeHealth"),5),(GridField("relayHealth"),5),
                (GridField("Patrol.damage"),25),(GridField("Patrol.rangeMm"),10500),(GridField("guardVsBuilding"),100));
            foreach(int bank in new[]{0,1})
            {
                var rival=1-bank;
                int id=bank*RidgeFeature.PerBank;
                foreach(bool flank in new[]{false,true})
                {
                    var d=Match(settings);
                    int tip=d.AtScreen(bank,bank,Hull.Worker,1900,0);
                    int gun=d.AtScreen(bank,rival,Hull.Patrol,flank?3500:300,9000);
                    var victim=Actor(d,bank,tip);
                    Order(d,rival,Maneuver.Attack,gun,tip);
                    d.Step();
                    int raw=settings.Shot(Hull.Patrol,Hull.Worker,25);
                    int scaled=flank?raw:(raw*80+50)/100;
                    Require(Actor(d,bank,tip).Health==victim.Health-scaled &&
                        ShelterPacket(d,rival).Events.Single(q=>q.Target==tip).Damage==scaled,"Soft edge failed side test");
                }
                var edge=Match(settings);
                int agent=edge.AtScreen(bank,bank,Hull.Scout,1900,0);
                int shooter=edge.AtScreen(bank,rival,Hull.Patrol,300,9000);
                var map=edge.View(bank).Layout;
                var p=map.Cover(bank,0);
                bool Hidden()=>ShelterPacket(edge,rival).Units.All(c=>c.Id!=agent);
                Require(Hidden() && Actor(edge,bank,agent).Concealed &&
                    !edge.Apply(rival,new Directive(Maneuver.Attack,shooter,agent)),"Concealment bypass");
                var clear=new Directive(Maneuver.ClearSite,shooter,id);
                Require(edge.Apply(rival,clear) && !edge.Apply(bank,clear),"Illegal clear authority");
                edge.Step();
                Require(!Hidden() && !Actor(edge,bank,agent).Concealed && edge.View(bank).Features[id].Health==0 &&
                    map.Blocked(p.X,p.Y) && !edge.Apply(rival,clear),"Tree loss removed rock, contact or legal order guard");
                var relay=Match(settings);
                int node=RidgeFeature.Service(bank);
                int attacker=relay.AtScreen(bank,rival,Hull.Patrol,7000,0,true);
                Require(ShelterPacket(relay,bank).Units.Any(u=>u.Id==attacker),"No cut-side civil watch");
                Order(relay,rival,Maneuver.ClearSite,attacker,node);
                relay.Step();
                var watch=ShelterPacket(relay,bank);
                Require(watch.Features[node].Health==0 && watch.Units.All(u=>u.Id!=attacker) &&
                    !relay.Apply(rival,new Directive(Maneuver.ClearSite,attacker,node)),"Relay death did not drop coverage");
            }
            for(int seat=0;seat<2;seat++)
            {
                var d=CourierBoard(seat,out _,out int gun);
                var brain=Duel.TrialOpponent();
                int dispatch=0;
                void Decide()=>brain(d.View(seat),(side,order)=>{
                    bool ok=d.Apply(side,order);
                    if(ok && order.Action==Maneuver.Resupply && order.X==gun) dispatch++;
                    return ok;
                });
                Decide();
                Require(dispatch==1,"AI never dispatched a courier");
                for(int tick=0;tick<25*Duel.Rate && Actor(d,seat,gun).Rounds==0;tick++)
                {
                    d.Step();
                    if(tick%Duel.Rate==0) Decide();
                }
                Require(Actor(d,seat,gun).Rounds==4 && dispatch==1 && d.View(seat).Stock==2,
                    "AI interrupted or overpaid a dispatched courier");
            }
            Console.WriteLine("PASS both AI seats supply an empty Heavy through a single paid delivery under repeated decisions");
            Console.WriteLine("PASS both banks: 20% incoming edge, unprotected flank, physical canopy loss, exposed scout, retained stone and destroyed civilian watch");
        }
    }
}
