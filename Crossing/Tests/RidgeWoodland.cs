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
                        !Fits(Hull.Patrol,3500,9000) || !map.FireLine(probe.X,probe.Y,eye.X,eye.Y) ||
                        Participants.Paired && !ScreenShots(map,bank,face)) continue;
                    if(map.WoodedEdge(edge,probe.X,probe.Y,key=>FeatureHealth(key)>0)!=id)continue;
                    return face;
                }
            }
            throw new InvalidOperationException($"No woodland firing lane on {map.Code} bank {bank}.");
        }
        // A scout's ray along the normal says nothing about either
        // diagonal shot. Use the actual slopes and Guard mount before
        // staging. Launch, impact and damage remain live assertions.
        private bool ScreenShots(RidgeMap map,int bank,WoodlandFace face)
        {
            var target=face.At(1900);
            var near=face.At(300,9000);
            var flank=face.At(3500,9000);
            var lip=RidgeFeature.Point(map,face.Id,near.X,near.Y);
            if(!map.FireLine(near.X,near.Y,lip.X,lip.Y) ||
                map.WoodedEdge(Config.EdgeDepth,near.X,near.Y,key=>FeatureHealth(key)>0)==face.Id ||
                !RidgeMountGeometry.TryPatrol(Scale,sides[1-bank],out var mount)) return false;
            bool Clear((int X,int Y) gun)
            {
                if(!map.FireLine(gun.X,gun.Y,target.X,target.Y)) return false;
                bool Aimed(Hull kind)
                {
                    var line=new RidgeFlightSweep.Segment(gun.X,gun.Y,map.SupportGrade(gun.X,gun.Y),
                        target.X,target.Y,map.SupportGrade(target.X,target.Y)+Scale.For(sides[bank],kind).Height/2);
                    return mount.TryAim(line,bank==0 ? -1 : 1,0,out var bore) &&
                        RidgeFlightSweep.Terrain(bore,map,out _)==RidgeFlightSweep.TerrainResult.Clear;
                }
                return Aimed(Hull.Worker) && Aimed(Hull.Heavy);
            }
            return Clear(near) && Clear(flank);
        }

        // Deliberately corrupt a detached copy. A checkpoint cannot
        // resurrect a destroyed crown or disclose an unwitnessed loss.
        internal byte[] InvalidCrownState(int seat,int id,bool disclose)
        {
            var copy=RestoreState(SaveState(),Scale);
            ulong bit=1UL<<id;
            if(disclose)
            {
                var report=copy.TravelFor(seat);
                copy.reports[seat]=report.WithClearings(report.ClearedMask|bit);
            }
            else
            {
                var map=copy.CurrentPassages;
                copy.physicalSpans=map.WithClearings(map.ClearedMask&~bit);
            }
            return copy.SaveState();
        }

        internal int AtScreen(int bank,int owner,Hull kind,int dx,int dy,bool relay=false,WoodlandFace? lane=null)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = AtScreenSemanticCore(bank, owner, kind, dx, dy, relay, lane);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.AtScreenPreparation(tick, cursor, sha, bank, owner, kind, dx, dy, relay, Scenario.PreparationWoodlandFace.From(lane), __semanticResult));
            return __semanticResult;
        }

        private int AtScreenSemanticCore(int bank,int owner,Hull kind,int dx,int dy,bool relay=false,WoodlandFace? lane=null)
        {
            (int x,int y) Site()
            {
                if(!relay)
                {
                    var face=lane??ScreenFace(bank);
                    return face.At(ScreenDistance(kind,dx),dy);
                }
                var p=layout.ServicePoint(layout.ServiceId(homePads[bank]));
                // Isolate the real station. An HQ, scout or workshop must
                // not keep the target visible after the relay is destroyed.
                // Test every exact bearing before touching either report.
                long squared=(long)dx*dx+(long)dy*dy;
                for(int along=0;(long)along*along<=squared;along++)
                {
                    long across=squared-(long)along*along;
                    int outward=(int)Math.Sqrt(across);
                    if((long)outward*outward!=across) continue;
                    for(int direction=1;direction>=-1;direction-=2)
                    for(int side=1;side>=-1;side-=2)
                    {
                        if(along==0 && side<0 || outward==0 && direction<0) break;
                        int tx=p.X+direction*outward,ty=p.Y+side*along;
                        if(ShopSight(bank,tx,ty) || units.Any(u=>u.Seat==bank &&
                            RidgeSees(u,tx,ty,RidgeTactics.Elevated(Config,CurrentPassages,
                                u.MapX,u.MapY,tx,ty,FieldSight(u))))) continue;
                        if(CurrentPassages.Overhead(tx,ty)==RidgeMap.Canopy.Open &&
                           RidgeOpen(new Unit(0,owner,kind,tx,ty,sides[owner]),tx,ty) &&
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
        internal sealed record RawPreparationMarker0a59e303de612e7a(int ObserverId, int ObserverX, int ObserverY, int Bank, int Id, int EdgeX, int EdgeY);

        // Destroy one fixed screen, leaving the underlying rock. Isolate
        // the effect at the outer fringe from an adjacent, continuous roof.
        private static void EdgeLoss(RidgeConfig settings,int bank,bool roof)
        {
            var game=Match(settings);
            Scenario.Audience(game);
            const int depth=1900;
            int rival=1-bank,range=settings.Reach(Hull.Patrol);
            var map=game.View(bank).Layout;
            var cleared=new RidgeMap?[RidgeFeature.Fixed];
            bool Clear(Duel.WoodlandFace face)
            {
                var tip=face.At(depth);
                var station=face.At(range);
                var lip=RidgeFeature.Point(map,face.Id,station.X,station.Y);
                if(!game.OpenProjectStand(Hull.Scout,tip.X,tip.Y) ||
                    !game.OpenProjectStand(Hull.Patrol,station.X,station.Y) ||
                    !roof && !game.OpenProjectStand(Hull.Worker,tip.X,tip.Y) ||
                    !map.FireLine(station.X,station.Y,lip.X,lip.Y) ||
                    !map.FireLine(station.X,station.Y,tip.X,tip.Y) ||
                    map.WoodedEdge(settings.EdgeDepth,tip.X,tip.Y,id=>id!=face.Id)>=0 ||
                    map.Overhead(tip.X,tip.Y)!=(roof ? RidgeMap.Canopy.Continuous : RidgeMap.Canopy.Patchy)) return false;
                var after=cleared[face.Id]??=map.WithClearings(map.ClearedMask|1UL<<face.Id);
                return (after.Overhead(tip.X,tip.Y)!=RidgeMap.Canopy.Open)==roof;
            }
            var lane=game.ScreenFace(bank,Clear);
            int agent=game.AtScreen(bank,bank,Hull.Scout,depth,0,lane:lane);
            int shooter=game.AtScreen(bank,rival,Hull.Patrol,range,0,lane:lane);
            var p=map.Cover(bank,lane.Id%RidgeFeature.PerBank);
            var edge=lane.At(depth);
            bool Hidden()=>ShelterPacket(game,rival).ReportedContact(agent)==null;
            var attack=new Directive(Maneuver.Attack,shooter,agent);
            Require(Hidden() && Actor(game,bank,agent).Concealed && !game.Apply(rival,attack),"Concealment bypass");
            var clear=new Directive(Maneuver.ClearSite,shooter,lane.Id);
            Require(game.Apply(rival,clear) && !game.Apply(bank,clear),"Illegal clear authority");
            game.Step();
            Require(!game.Apply(rival,clear),"Second clear accepted");
            var restored=Duel.RestoreState(game.SaveState(),game.Scale);
            var frozen=game.WatchReports(false);
            foreach(int seat in new[]{bank,rival})
            foreach(var view in new[]{game.View(seat),ShelterPacket(game,seat),restored.View(seat),frozen[seat+1]})
            {
                var terrain=view.Layout;
                Require(view.Features[lane.Id].Health==0 && !terrain.Cleared(lane.Id) && terrain.Blocked(p.X,p.Y) &&
                    !terrain.FireLine(edge.X,edge.Y,p.X,p.Y) && !terrain.WoodlandSight(edge.X,edge.Y,p.X,p.Y),
                    "Tree loss removed stone, its collision or ground fire obstruction");
                Require(terrain.WoodedEdge(settings.EdgeDepth,edge.X,edge.Y,_=>true)<0 &&
                    (terrain.Overhead(edge.X,edge.Y)!=RidgeMap.Canopy.Open)==roof &&
                    (seat==bank ? view.ReportedContact(agent)!.Concealed==roof : (view.ReportedContact(agent)==null)==roof),
                    $"Wrong retained cover after loss of screen {lane.Id}, bank {bank}, viewer {seat}, adjacent canopy {roof}");
            }
            Require(Hidden()==roof && game.Apply(rival,attack)!=roof,
                $"Wrong scout disclosure after loss of screen {lane.Id}, bank {bank}, adjacent canopy {roof}");
            if(!roof) RememberScreen(settings,bank,lane,edge,range);
        }

        // Keep the same physical strike off the other seat's sight.
        // Its observer arrives later, then withdraws into fog again.
        private static void RememberScreen(RidgeConfig settings,int bank,Duel.WoodlandFace lane,(int X,int Y) edge,int range)
        {
            var game=Match(settings);
            Scenario.Audience(game);
            int rival=1-bank,id=lane.Id;
            int shooter=game.AtScreen(bank,rival,Hull.Patrol,range,0,lane:lane);
            var observer=Own(game,bank,Hull.Worker);
            game.SetObserverFixture(observer.Id,edge);
            game.Step();
            var intact=ShelterPacket(game,bank);
            Require(intact.Features[id].Seen && intact.Features[id].Health>0,"Unseen initial screen");
            game.SetObserverFixture(observer.Id,(observer.X,observer.Y));
            game.Step();
            var before=ShelterPacket(game,bank);
            Require(!before.Features[id].Seen && before.Features[id].Health==intact.Features[id].Health,
                "Screen still visible after withdrawal");
            Order(game,rival,Maneuver.ClearSite,shooter,id);
            game.Step();
            var hidden=ShelterPacket(game,bank);
            var frozen=game.WatchReports(false);
            Require(frozen[bank+1].Layout.ClearedMask==before.Layout.ClearedMask &&
                frozen[rival+1].Features[id].Health==0 && !hidden.Features[id].Seen && hidden.Features[id].Health==before.Features[id].Health &&
                hidden.Layout.ClearedMask==before.Layout.ClearedMask &&
                hidden.Layout.Overhead(edge.X,edge.Y)==RidgeMap.Canopy.Patchy &&
                ShelterPacket(game,rival).Features[id].Health==0,"Unseen crown loss leaked");
            foreach(bool disclose in new[]{true,false})
            {
                var bad=game.InvalidCrownState(bank,id,disclose);
                RejectRecording(()=>Duel.RestoreState(bad,game.Scale),"inconsistent saved screen");
            }
            game.SetObserverFixture(observer.Id,edge);
            game.Step();
            var known=ShelterPacket(game,bank);
            var updated=game.WatchReports(false)[bank+1];
            Require(updated.Features[id].Seen && updated.Features[id].Health==0 &&
                updated.Layout.Overhead(edge.X,edge.Y)==RidgeMap.Canopy.Open && known.Features[id].Seen && known.Features[id].Health==0 &&
                known.Layout.Overhead(edge.X,edge.Y)==RidgeMap.Canopy.Open,"Observed crown loss missed");
            if (Scenario.Situation.WantsPreparationMarker("raw-rememberscreen-0a59e303de612e7a"))
                Scenario.Situation.MarkPreparation("raw-rememberscreen-0a59e303de612e7a",game,new RawPreparationMarker0a59e303de612e7a(observer.Id, observer.X, observer.Y, bank, id, edge.X, edge.Y));
            game.SetObserverFixture(observer.Id,(observer.X,observer.Y));
            game.Step();
            var saved=Duel.RestoreState(game.SaveState(),game.Scale);
            foreach(var report in new[]{ShelterPacket(game,bank),saved.View(bank),game.WatchReports(false)[bank+1]})
                Require(!report.Features[id].Seen && report.Features[id].Health==0 &&
                    report.Layout.Overhead(edge.X,edge.Y)==RidgeMap.Canopy.Open,"Last known crown loss forgotten");
        }

        internal static void Woodland()
        {
            var settings=WoodlandSettings();
            foreach(int bank in new[]{0,1})
            {
                var rival=1-bank;
                foreach(bool flank in new[]{false,true})
                    WoodlandEdgeArm(bank, flank);
                WoodlandBankRemaining(settings,bank,rival);
            }
            WoodlandCourierRemaining();
            Console.WriteLine("PASS both AI seats supply an empty Heavy through a single paid delivery under repeated decisions");
            Console.WriteLine("PASS both banks: 20% incoming edge, unprotected flank, physical canopy loss, exposed scout, retained stone and destroyed civilian watch");
        }

        private static RidgeConfig WoodlandSettings() => Preset((GridField("treeHealth"),5),(GridField("relayHealth"),5),
                (GridField("Patrol.damage"),25),(GridField("Patrol.rangeMm"),10500),(GridField("guardVsBuilding"),100));

        private static void WoodlandEdgeArm(int bank, bool flank)
        {
            var settings=WoodlandSettings();
            var rival=1-bank;
            var d=Match(settings);
            int tip=d.AtScreen(bank,bank,Hull.Worker,1900,0);
            int gun=d.AtScreen(bank,rival,Hull.Patrol,flank?3500:300,9000);
            var victim=Actor(d,bank,tip);
            var attack=d.View(rival);
            Require(attack.ReportedContact(tip) is {} seen &&
                RidgeTargeting.Shot(attack,Actor(d,rival,gun),seen).InReach,
                $"No disclosed woodland shot on bank {bank}, flank {flank}");
            Order(d,rival,Maneuver.Attack,gun,tip);
            d.Step();
            Require(d.View(rival).Events.Any(e=>e.Source==gun && e.Phase==RidgeEventPhase.Launch),
                $"No woodland launch on bank {bank}, flank {flank}");
            var hit=CompleteGuardStrike(d,rival,gun,tip);
            int raw=settings.Shot(Hull.Patrol,Hull.Worker,25);
            int scaled=flank?raw:(raw*80+50)/100;
            Require(hit.Damage==scaled && Actor(d,bank,tip).Health==victim.Health-scaled &&
                ShelterPacket(d,rival).Events.Single(q=>q.Target==tip).Damage==scaled,"Soft edge failed side test");
        }

        private static void WoodlandBankRemaining(RidgeConfig settings, int bank, int rival)
        {
            EdgeLoss(settings,bank,false);
            EdgeLoss(settings,bank,true);
            // Stage a short-range, stationary garrison with isolated
            // station sight. Real weapons and both private reports
            // must agree before, during and after the strike.
            var relay=Match(Preset((GridField("relayHealth"),5),(GridField("Patrol.damage"),25),
                (GridField("Patrol.rangeMm"),10500),(GridField("guardVsBuilding"),100),
                (GridField("sightPercent"),50),(GridField("highSight"),0)));
            relay.StageScaleDuel();
            var home=ShelterPacket(relay,bank);
            var map=home.Layout;
            int node=map.ServiceId(home.HomePad);
            Require(RidgeFeature.Relay(node) && home.Features[node].Seen &&
                home.Features[node].RelaySight && !home.Features[node].HostileRelay &&
                home.Features[node].Health==relay.Config.RelayHealth,"Missing occupied service eye");
            var other=ShelterPacket(relay,rival);
            int theirNode=map.ServiceId(other.HomePad);
            Require(theirNode!=node && other.Features[node].Equals(default(RidgeFeature)) &&
                home.Features[theirNode].Equals(default(RidgeFeature)),
                "Unseen occupancy, health or targeting grants exposed");
            foreach(int pad in map.Homelands)
            {
                int id=map.ServiceId(pad);
                if(id==node || id==theirNode) continue;
                Require(!relay.HasFeature(id) && home.Features[id].Equals(default(RidgeFeature)) &&
                    other.Features[id].Equals(default(RidgeFeature)),"Unused proposal acquired a station");
            }
            const int range=7000;
            int attacker=relay.AtScreen(bank,rival,Hull.Patrol,range,0,true);
            var post=map.ServicePoint(node);
            var patrol=Actor(relay,rival,attacker);
            long dx=patrol.X-post.X,dy=patrol.Y-post.Y;
            Require(dx*dx+dy*dy==(long)range*range,"Patrol left the measured relay ring");
            var hostile=ShelterPacket(relay,rival).Features[node];
            Require(hostile.Seen && hostile.HostileRelay && !hostile.RelaySight &&
                ShelterPacket(relay,bank).Units.Any(u=>u.Id==attacker),"Missing hostile relay contact");
            Order(relay,rival,Maneuver.ClearSite,attacker,node);
            relay.Step();
            var watch=ShelterPacket(relay,bank);
            Require(watch.Features[node].Seen && watch.Features[node].Health==0 &&
                !watch.Features[node].RelaySight && watch.Units.All(u=>u.Id!=attacker) &&
                watch.Layout.ClearedMask==map.ClearedMask &&
                !relay.Apply(rival,new Directive(Maneuver.ClearSite,attacker,node)),
                "A broken signal kept coverage, accepted fire or removed a grove");
            var restored=Duel.RestoreState(relay.SaveState(),relay.Scale);
            for(int observer=0;observer<relay.SeatCount;observer++)
                Require(ShelterPacket(restored,observer).Features.SequenceEqual(ShelterPacket(relay,observer).Features),
                    "Relay observation or grants changed across restore");
        }

        private static void WoodlandCourierRemaining()
        {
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
        }
    }
}
