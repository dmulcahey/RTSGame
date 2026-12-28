#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;
namespace Crossing
{
    public sealed partial class Duel
    {
        // Private staged rules controls use one real edge for all offsets
        // in a group. A surveyed stand can be above a cut, beside another
        // stand or at the limit of the map. Seek a free flank on that bank.
        // Scouts probing the innermost fringe must stand outside the
        // closed collision wall. Leave the long and exact edge probes alone.
        private int ScreenDistance(Hull kind,int dx) =>
            kind==Hull.Scout ? Math.Max(dx,Scale.Wall(kind)+1) : dx;

        internal readonly struct WoodlandFace
        {
            internal readonly int Id;
            private readonly int x,y,normal,tangent;
            private readonly bool alongY;

            internal WoodlandFace(int id,int x,int y,int normal,int tangent,bool alongY)
            {
                Id=id;
                this.x=x;
                this.y=y;
                this.normal=normal;
                this.tangent=tangent;
                this.alongY=alongY;
            }

            internal (int X,int Y) Bearing(int outwards,int along) => alongY
                ? (along*tangent,outwards*normal)
                : (outwards*normal,along*tangent);

            internal (int X,int Y) At(int outwards,int along=0)
            {
                var direction=Bearing(outwards,along);
                return (x+direction.X,y+direction.Y);
            }
        }

        internal WoodlandFace ScreenFace(int bank,Func<WoodlandFace,bool>? supports=null)
        {
            var map=CurrentPassages;
            int outward=bank==0 ? -1 : 1;
            int edge=Config.EdgeDepth,scan=Config.ScanRadius;
            // Rigid rotations and reflections keep every bearing and range
            // on one real flank without moving the test to another map.
            for(int reverse=1;reverse>=-1;reverse-=2)
            for(int axis=0;axis<2;axis++)
            for(int flank=0;flank<2;flank++)
            for(int i=0;i<map.CoverCount;i++)
            {
                int id=bank*RidgeFeature.PerBank+i;
                if(!HasFeature(id) || FeatureHealth(id)<=0)continue;
                var body=map.Cover(bank,i);
                int side=flank==0 ? outward : -outward;
                bool alongY=axis!=0;
                int span=alongY ? body.Width : body.Depth;
                const int stride=RidgeMap.ReliefPitch/8;
                for(int step=0;step<=2*(span/stride);step++)
                {
                    int offset=((step+1)/2)*(step%2==0 ? -stride : stride);
                    int x=body.X+(alongY ? offset : side*body.Width);
                    int y=body.Y+(alongY ? side*body.Depth : offset);
                    var face=new WoodlandFace(id,x,y,side,reverse,alongY);
                    var probe=face.At(edge);
                    var eye=face.At(scan);
                    // Choose one physical edge before placing any actor.
                    // The signal pair and the two armour bearings must fit
                    // the same opening as the long and close sight controls.
                    bool Fits(Hull kind,int dx,int dy=0)
                    {
                        var site=face.At(ScreenDistance(kind,dx),dy);
                        return RidgeConvoy.Fits(map,kind,site.X,site.Y);
                    }
                    if(!Fits(Hull.Scout,edge)) continue;
                    if(supports!=null)
                    {
                        if(!supports(face)) continue;
                    }
                    else if(!Fits(Hull.Scout,scan) ||
                        !Fits(Hull.Scout,edge+Config.CloseDetect) ||
                        !Fits(Hull.Scout,1000) || !Fits(Hull.Scout,1000,3000) ||
                        !Fits(Hull.Scout,5300) || !Fits(Hull.Patrol,8200) || !Fits(Hull.Scout,13500) ||
                        !Fits(Hull.Heavy,1900) || !Fits(Hull.Patrol,300,9000) ||
                        !Fits(Hull.Patrol,3500,9000) || !map.FireLine(probe.X,probe.Y,eye.X,eye.Y))continue;
                    if(map.WoodedEdge(edge,probe.X,probe.Y,key=>FeatureHealth(key)>0)!=id)continue;
                    return face;
                }
            }
            throw new InvalidOperationException($"No woodland firing lane on {map.Code} bank {bank}.");
        }
        internal int AtScreen(int bank,int owner,Hull kind,int dx,int dy,bool relay=false,WoodlandFace? lane=null)
        {
            int direction=bank==0 ? -1 : 1;
            (int x,int y) Site()
            {
                if(!relay)
                {
                    var face=lane??ScreenFace(bank);
                    return face.At(ScreenDistance(kind,dx),dy);
                }
                var p=layout.ServicePoint(bank);
                // The relay sits just outside the cut. A second tree, wet
                // ground or a rise can block its axial approach. Rotate on
                // the open side at exactly the requested range. Select by
                // geometry before testing either seat's observations.
                long squared=(long)dx*dx+(long)dy*dy;
                for(int along=0;(long)along*along<squared;along++)
                {
                    long across=squared-(long)along*along;
                    int outward=(int)Math.Sqrt(across);
                    if((long)outward*outward!=across) continue;
                    int tx=p.X-direction*outward;
                    for(int side=1;side>=-1;side-=2)
                    {
                        if(along==0 && side<0) break;
                        int ty=p.Y+side*along;
                        if(RidgeOpen(new Unit(0,owner,kind,tx,ty,sides[owner]),tx,ty) &&
                           CurrentPassages.FireLine(p.X,p.Y,tx,ty) &&
                           CurrentPassages.FireLine(tx,ty,p.X,p.Y)) return (tx,ty);
                    }
                }
                throw new InvalidOperationException($"No clear {kind} approach to relay on {layout.Code} bank {bank} offset={dx},{dy}.");
            }
            var (x,y)=Site();
            var probe=new Unit(0,owner,kind,x,y,sides[owner]);
            if(!RidgeOpen(probe,x,y))
                throw new InvalidOperationException($"No {kind} room at {x},{y} on {layout.Code} bank {bank} offset={dx},{dy} relay={relay}.");
            using var edit=new Scenario.Edit(this);
            var u=RidgeAdd(owner,kind,(x,y));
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
                foreach(bool flank in new[]{false,true})
                {
                    var d=Match(settings);
                    int tip=d.AtScreen(bank,bank,Hull.Worker,1900,0);
                    int gun=d.AtScreen(bank,rival,Hull.Patrol,flank?3500:300,9000);
                    var victim=Actor(d,bank,tip);
                    Order(d,rival,Maneuver.Attack,gun,tip);
                    d.Step();
                    var hit=CompleteGuardStrike(d,rival,gun,tip);
                    int raw=settings.Shot(Hull.Patrol,Hull.Worker,25);
                    int scaled=flank?raw:(raw*80+50)/100;
                    Require(hit.Damage==scaled && Actor(d,bank,tip).Health==victim.Health-scaled &&
                        ShelterPacket(d,rival).Events.Single(q=>q.Target==tip).Damage==scaled,"Soft edge failed side test");
                }
                var edge=Match(settings);
                int agent=edge.AtScreen(bank,bank,Hull.Scout,1900,0);
                int shooter=edge.AtScreen(bank,rival,Hull.Patrol,300,9000);
                var map=edge.View(bank).Layout;
                int id=edge.ScreenFace(bank).Id;
                var p=map.Cover(bank,id%RidgeFeature.PerBank);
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
                const int range=7000;
                int attacker=relay.AtScreen(bank,rival,Hull.Patrol,range,0,true);
                var post=relay.View(bank).Layout.ServicePoint(bank);
                var patrol=Actor(relay,rival,attacker);
                long dx=patrol.X-post.X,dy=patrol.Y-post.Y;
                Require((bank==0 ? dx>0 : dx<0) && dx*dx+dy*dy==(long)range*range,
                    "Patrol left the cut-side relay ring");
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
