#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Reuse the engineering fixture to isolate armour on a clear, level
        // deck. Only public orders change aim. Compare actual damage from
        // both wire views with the quoted guard counter and one final rounding.
        internal static void FieldAngles()
        {
            // All cuts in this case share one physical survey and private
            // deposit draw. Keep the first restore cold. Each later load
            // validates that ground and replays its own opening and occupants.
            RidgeMap? openingTerrain=null;
            void Run(int seat,string mode,string variant,Func<Duel,FieldAngleInputs,object> check)
            {
                string key=FieldAngleRecipe(seat,mode);
                var (game,inputs)=Scenario.Situation.Load<FieldAngleInputs>(key,startGameplay:false,
                    openingTerrain:openingTerrain);
                openingTerrain??=game.CheckpointTerrain.DepositGround();
                string predicate=$"FieldAngles/{variant}/seat-{seat}";
                object facts;
                using(Scenario.TimedGameplay(game,predicate)) facts=check(game,inputs);
                Scenario.ObserveOutcome(predicate,facts,casePrefix:"RIDGE_SCENARIOS.DuelChecks.FieldAngles");
                Console.WriteLine($"PASS {predicate}");
            }

            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                string mirrored=seat==0 ? "hit-east" : "hit-west";
                void Hit(string mode,string variant,int dx,int dy,int sector,bool zero=false) =>
                    Run(seat,mode,variant,(d,input)=>FaceHit(d,input,dx,dy,sector,zero));
                foreach(int side in new[]{-1,1})
                {
                    string signed=side<0 ? "signed-negative" : "signed-positive";
                    Hit(mirrored,signed+"-front-edge",2000,side*2000,1);
                    Hit(mirrored,signed+"-front-near",1999,side*2000,0);
                    Hit(mirrored,signed+"-rear-near",-1999,side*2000,0);
                    Hit(mirrored,signed+"-rear-edge",-2000,side*2000,-1);
                }
                Hit("hit-east","zero-heading",0,0,1);
                Hit(mirrored,"front",2000,0,1);
                Hit(mirrored,"rear",-2000,0,-1);
                Hit("zero","coincident-zero-heading",0,0,1,zero:true);
                Run(seat,"move","moving",FaceOnMove);
                Run(seat,"crest","crest",CrestSight);
            }
            Console.WriteLine("PASS mirrored front and rear inclusive edges, side armour, instant turret fire, Guard travel, zero hull damage, movement, crest, observed elevation and level fire");
        }

        internal sealed record FieldAngleInputs(int Seat,string Mode,int Span,int First,int Second,
            int X,int Y,int TargetX,int TargetY);

        private static string FieldAngleRecipe(int seat,string mode) => mode switch
        {
            "hit-east" => $"field-angle-hit-{seat}-east",
            "hit-west" => $"field-angle-hit-{seat}-west",
            _ => $"field-angle-{mode}-{seat}"
        };

        internal static IEnumerable<(string Id,int Seat,string Mode)> FieldAngleRecipes()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                foreach(string mode in new[]{"hit-east","zero","move","crest"})
                    yield return (FieldAngleRecipe(seat,mode),seat,mode);
                if(seat==1) yield return (FieldAngleRecipe(seat,"hit-west"),seat,"hit-west");
            }
        }

        private static RidgeConfig FieldAngleRules(string mode) => mode=="zero" ?
            Preset((GridField("Patrol.damage"),1),(GridField("guardVsHeavy"),50),
                (GridField("frontalGuard"),60)) : RidgeConfig.Standard;

        private static int FieldAngleDirection(int seat,string mode) =>
            mode=="hit-west" || mode=="move" && seat==1 ? -1 : 1;

        internal static (Duel Game,FieldAngleInputs Inputs) AuthorFieldAngle(int seat,string mode)
        {
            if(mode=="crest")
            {
                var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
                var game=CrossingMatch(survey,RidgeConfig.Standard);
                var (high,low,y)=FieldAngleCrestLine(game,seat,20000);
                int near=Own(game,seat,Hull.Patrol).Id, far=Own(game,1-seat,Hull.Patrol).Id;
                Require(game.OpenForStage(near,high,y) && game.OpenForStage(far,low,y),
                    $"Occupied observer stand on {game.View(seat).Layout.Code}");
                game.SetObserverFixture(near,(high,y));
                game.SetObserverFixture(far,(low,y));
                return (game,new FieldAngleInputs(seat,mode,-1,near,far,high,y,low,y));
            }

            int dir=FieldAngleDirection(seat,mode);
            var stands=mode=="move" ? new[]{(Hull.Heavy,0,0),(Hull.Heavy,dir*2000,0),(Hull.Patrol,dir*6000,0)} :
                new[]{(Hull.Heavy,0,0),(Hull.Patrol,dir*6000,0)};
            var (d,span)=DeployedFieldDeck(mode=="move" ? "march and face" : "armour and return fire",
                stands,FieldAngleRules(mode),pinDeposits:true);
            int first=FieldDeckActor(d,seat,Hull.Heavy,span,0);
            int second=FieldDeckActor(d,1-seat,Hull.Patrol,span,dir*6000);
            var map=d.View(seat).Layout;
            int x=map.SpanX(span), y0=map.SpanY(span);
            return (d,new FieldAngleInputs(seat,mode,span,first,second,x,y0,x+dir*6000,y0));
        }

        internal static bool AtFieldAngleCut(Duel d,FieldAngleInputs input,int seat,string mode)
        {
            if(input.Seat!=seat || input.Mode!=mode || d.Tick!=0 || !d.AllActiveSeatsReady || d.Solo ||
                d.Paused || !d.StagedSource || !d.Config.Equals(FieldAngleRules(mode)) ||
                !d.Participants.SameAs(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false))) return false;
            var view=d.View(seat);
            var map=view.Layout;
            if(view.ReportedContact(input.First) is not Contact first || first.Seat!=seat ||
                d.View(1-seat).ReportedContact(input.Second) is not { Kind:Hull.Patrol } second ||
                second.Seat!=1-seat || (first.X,first.Y)!=(input.X,input.Y) ||
                (second.X,second.Y)!=(input.TargetX,input.TargetY) || first.Health!=first.Maximum ||
                second.Health!=second.Maximum) return false;
            if(mode=="crest")
                return input.Span==-1 && first.Kind==Hull.Patrol && input.Y==input.TargetY &&
                    input.TargetX==input.X-(seat==0 ? -1 : 1)*20000 &&
                    RidgeMap.Reference.SameSurvey(d.CheckpointTerrain) &&
                    map.SupportsTravel(Hull.Patrol,input.X,input.Y,input.TargetX,input.TargetY);
            int dir=FieldAngleDirection(seat,mode);
            return first.Kind==Hull.Heavy && first.Fire==FirePolicy.Hold && second.Fire==FirePolicy.Hold &&
                (uint)input.Span<(uint)map.PublicCount && map.Open(input.Span) &&
                (input.X,input.Y)==(map.SpanX(input.Span),map.SpanY(input.Span)) &&
                (input.TargetX,input.TargetY)==(input.X+dir*6000,input.Y);
        }

        internal static void VerifyFieldAngleHistory(Duel d,RecordedMatch cut)
        {
            Require(cut.StartTick==0 && cut.EndTick==0 && d.Tick==0 && cut.InputCount==4 &&
                cut.Staged && !cut.StagedAtStart,"FieldAngles lost its original readiness or placement history");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Origin==InputOrigin.Player && ready.Seat==seat && ready.Tick==0 &&
                    ready.Accepted && ready.Order.Same(Ready),"Missing original FieldAngles readiness");
                var placement=cut.Input(seat+RidgeCapacity.PairedSeats);
                Require(placement.Origin==InputOrigin.Fixture && placement.Seat==-1 && placement.Tick==0 &&
                    placement.Accepted && placement.Data!=null,"Missing original FieldAngles placement");
            }
        }

        // The distances below isolate combat, facing and service rules. Find
        // those exact offsets on real steel, away from the occupied starts.
        private static (Duel Game,int Span) DeployedFieldDeck(string purpose,
            (Hull Kind,int DX,int DY)[] stands,RidgeConfig? rules=null,bool solo=false,RidgeMap? occupiedSurvey=null,
            bool pinDeposits=false)
        {
            bool Suitable(RidgeMap map,int span)
            {
                if(!map.Open(span)) return false;
                int x=map.SpanX(span), y=map.SpanY(span);
                var deck=map.Spans[span];
                for(int i=0;i<stands.Length;i++)
                {
                    var stand=stands[i];
                    int px=x+stand.DX, py=y+stand.DY, wall=map.Scale.Wall(stand.Kind);
                    if(!deck.Supports(px,py,wall,wall) || !RidgeConvoy.Fits(map,stand.Kind,px,py))
                        return false;
                    for(int j=0;j<i;j++)
                        if(!map.FireLine(px,py,x+stands[j].DX,y+stands[j].DY) ||
                            !map.FireLine(x+stands[j].DX,y+stands[j].DY,px,py)) return false;
                }
                return true;
            }

            int FindSpan(RidgeMap map) =>
                Enumerable.Range(0,map.PublicCount).FirstOrDefault(i=>Suitable(map,i),-1);
            var first=occupiedSurvey ?? (pinDeposits ? Scenario.Situation.Proposals(RidgeMap.Reference) : null);
            var game=first==null ? DeployedMatch(rules,solo) :
                CrossingMatch(first,rules??RidgeConfig.Standard,solo);
            var terrain=game.View(0).Layout;
            int selected=FindSpan(terrain);
            if(selected<0 && occupiedSurvey==null)
            {
                var survey=PassageBoard(m=>FindSpan(m)>=0,purpose);
                game=CrossingMatch(pinDeposits ? Scenario.Situation.Proposals(survey) : survey,
                    rules??RidgeConfig.Standard,solo);
                terrain=game.View(0).Layout;
                selected=FindSpan(terrain);
            }
            Require(selected>=0 && game.Deployment!=null &&
                stands.All(p=>game.OpenProjectStand(p.Kind,terrain.SpanX(selected)+p.DX,terrain.SpanY(selected)+p.DY)),
                $"No occupied-map support for {purpose} on {terrain.Code}");
            return (game,selected);
        }

        private static int FieldDeckActor(Duel game,int seat,Hull kind,int span,int dx,int dy=0,bool ore=false)
        {
            var map=game.View(seat).Layout;
            Require(game.OpenProjectStand(kind,map.SpanX(span)+dx,map.SpanY(span)+dy),
                $"Blocked {kind} stand on {map.Code} deck {span} at {dx}/{dy}");
            return game.SpanFixture(seat,kind,span,dx,dy,ore);
        }

        private static object FaceHit(Duel d,FieldAngleInputs input,int dx,int dy,int sector,bool zero)
        {
            int seat=input.Seat, other=1-seat;
            int dir=dx==0 && dy==0 ? 1 : seat==0 ? 1 : -1;
            int h=input.First, g=input.Second;
            var initial=Actor(d,seat,h);
            int guardHP=Actor(d,other,g).Health;
            if(dx!=0 || dy!=0) Order(d,seat,Maneuver.Face,h,initial.X+dir*dx,initial.Y+dy);
            // A turret aiming back at the shooter must not spin the hull.
            Order(d,seat,Maneuver.Attack,h,g);
            Order(d,other,Maneuver.Attack,g,h);
            d.Step();
            int raw=d.Config.Shot(Hull.Patrol,Hull.Heavy,d.Config.Damage(Hull.Patrol));
            int pct=100+(sector>0 ? -d.Config[GridField("frontalGuard")] :
                sector<0 ? d.Config[GridField("flankExposure")] : 0);
            int expected=(raw*pct+50)/100;
            int instant=d.Config.Shot(Hull.Heavy,Hull.Patrol,d.Config.Damage(Hull.Heavy));
            int launch=d.Tick;
            int instantDamage=0,guardHealthLost=0;
            foreach(int view in new[]{seat,other})
            {
                var v=ShelterPacket(d,view);
                var returnFire=v.Events.Where(e=>e.Tick==launch && e.Source==h && e.Target==g &&
                    e.Phase==RidgeEventPhase.Instant && e.Damage==instant).ToArray();
                int guardHealth=v.Units.Single(c=>c.Id==g).Health;
                Require(returnFire.Length==1 && guardHealth==guardHP-instant &&
                    v.Units.Single(c=>c.Id==h).Health==initial.Health,
                    "Heavy return or Guard launch damage mismatch");
                instantDamage=returnFire[0].Damage;
                guardHealthLost=guardHP-guardHealth;
            }
            var hit=CompleteGuardStrike(d,other,g,h);
            Require((sector==0 || (sector>0?expected<raw:expected>raw)) && (expected==0)==zero &&
                hit.Tick>launch && hit.Damage==expected && !hit.Lethal &&
                hit.Outcome==(zero ? RidgeImpactOutcome.ZeroHull : RidgeImpactOutcome.Hull) &&
                Actor(d,seat,h).Health==initial.Health-expected,
                $"Armour seat {seat} {dx}/{dy} sector {sector}: expected {expected}, lost {initial.Health-Actor(d,seat,h).Health}");
            foreach(int view in new[]{seat,other})
            {
                var v=ShelterPacket(d,view);
                Require(GuardTrace(v,g,h).Equals(hit) && v.Units.Single(c=>c.Id==h).Health==initial.Health-expected,
                    "Guard travel, impact or HP mismatch");
            }
            return new
            {
                Seat=seat, DX=dx, DY=dy, RawDamage=raw, ExpectedDamage=expected,
                InstantDamage=instantDamage, GuardHealthLost=guardHealthLost, LaunchTick=launch,
                HitTick=hit.Tick, hit.Damage, HeavyHealthLost=initial.Health-Actor(d,seat,h).Health,
                Outcome=hit.Outcome.ToString(), hit.Lethal
            };
        }

        private static object FaceOnMove(Duel d,FieldAngleInputs input)
        {
            int seat=input.Seat, dir=seat==0 ? 1 : -1, h=input.First, g=input.Second;
            var p=Actor(d,seat,h);
            var back=new Directive(Maneuver.Face,h,p.X-2000*dir,p.Y);
            Require(!d.Apply(1-seat,back) && !d.Apply(seat,new Directive(Maneuver.Face,h,p.X+dir*999,p.Y)) &&
                !d.Apply(1-seat,new Directive(Maneuver.Face,g,p.X,p.Y)) && d.Apply(seat,back),
                "Wrong owner, hull or aim threshold on Face");
            March(d,seat,h,(p.X+dir*2000,p.Y));
            d.Step();
            var u=Actor(d,seat,h);
            Require((u.X-p.X)*dir>0 && !d.Apply(seat,back),"Parked-only facing interrupted a march");
            Order(d,seat,Maneuver.Stop,h);
            Order(d,1-seat,Maneuver.Attack,g,h);
            d.Step();
            int raw=d.Config.Shot(Hull.Patrol,Hull.Heavy,d.Config.Damage(Hull.Patrol));
            int expected=(raw*(100-d.Config[GridField("frontalGuard")])+50)/100;
            int beforeHit=p.Health-Actor(d,seat,h).Health;
            Require(beforeHit==0,"Moving armour took damage before contact");
            var hit=CompleteGuardStrike(d,1-seat,g,h);
            int lost=p.Health-Actor(d,seat,h).Health;
            Require(hit.Damage==expected && lost==expected,
                "Motion did not turn the armour towards travel");
            return new { Seat=seat, Travel=(u.X-p.X)*dir, DamageBeforeHit=beforeHit,
                ExpectedDamage=expected, hit.Damage, HeavyHealthLost=lost };
        }

        private static (int High,int Low,int Y) FieldAngleCrestLine(Duel d,int seat,int span,int? crest=null)
        {
            var map=d.View(seat).Layout;
            int dir=seat==0?-1:1;
            // On a survey row the terrain is linear between consecutive
            // knots. Compare each knot to the chord in integer millimetres
            // times the number of intervals. No query of FireLine selects
            // its own positive, tangent or over-crest test.
            const int pitch=RidgeMap.ReliefPitch, eye=600;
            var grid=map.ReliefSurface;
            int count=span/pitch;
            Require(span%pitch==0,"Crest spacing must end at a survey knot");
            int outer=dir<0 ? grid.Left : grid.Right;
            for(int y=grid.Bottom-pitch;y>map.ShelfTop;y-=pitch)
            for(int x=outer-dir*pitch;(x-OriginX)*dir>span;x-=dir*pitch)
            {
                int tx=x-dir*span,a=map.Grade(x,y),b=map.Grade(tx,y);
                if(Math.Min(a,b)<=RidgeCoast.Water || (crest==null && a-b<FirstRise)) continue;
                int peak=int.MinValue;
                for(int i=1;i<count;i++)
                    peak=Math.Max(peak,(map.Grade(x-i*dir*pitch,y)-a)*count-(b-a)*i);
                // A null crest requests a walkable downhill observation lane.
                if(crest==null ? peak>=eye*count : peak<=0 || Math.Sign(peak-eye*count)!=crest) continue;
                if(!map.Clear(x,y,tx,y) || !map.Visible(x,y,tx,y) ||
                    !map.WoodlandSight(x,y,tx,y) || !map.WoodlandSight(tx,y,x,y)) continue;
                if(crest==null && (!d.OpenProjectStand(Hull.Patrol,x,y) || !d.OpenProjectStand(Hull.Patrol,tx,y) ||
                    !map.SupportsTravel(Hull.Patrol,x,y,tx,y))) continue;
                return (x,tx,y);
            }
            throw new InvalidOperationException($"Missing {(crest==null ? "slope" : "crest "+crest)} control at {span} mm for seat {seat} on {map.Code}");
        }

        private static object CrestSight(Duel d,FieldAngleInputs input)
        {
            int seat=input.Seat, dir=seat==0 ? -1 : 1;
            var map=d.View(seat).Layout;
            var forward=new List<bool>();
            var reverse=new List<bool>();
            foreach(var (span,kind) in new[]{(20000,-1),(24000,0),(30000,1)})
            {
                var (x,tx,y)=FieldAngleCrestLine(d,seat,span,kind);
                bool ahead=map.FireLine(x,y,tx,y), back=map.FireLine(tx,y,x,y);
                Require(ahead==(kind<0) && back==(kind<0),
                    $"600 mm ray on {map.Code}, {x} to {tx} at {y}, crest class {kind}");
                forward.Add(ahead);
                reverse.Add(back);
            }
            int hi=input.First, lo=input.Second;
            Order(d,seat,Maneuver.Stance,hi,(int)FirePolicy.Hold);
            Order(d,1-seat,Maneuver.Stance,lo,(int)FirePolicy.Hold);
            d.Step();
            bool higherSeesLower=ShelterPacket(d,seat).Units.Any(c=>c.Id==lo);
            bool lowerSeesHigher=ShelterPacket(d,1-seat).Units.Any(c=>c.Id==hi);
            Require(d.Config.Fog && d.Config.Sight(Hull.Patrol)<20000 && d.Config.Range(Hull.Patrol)<20000 &&
                higherSeesLower && !lowerSeesHigher,
                $"Seat {seat} failed asymmetric observation at a legal 20 m slope transect");
            bool lowerAcceptedShot=d.Apply(1-seat,new Directive(Maneuver.Attack,lo,hi));
            Require(!lowerAcceptedShot,
                $"Seat {seat} failed asymmetric observation at a legal 20 m slope transect");
            Order(d,seat,Maneuver.Attack,hi,lo);
            d.Step();
            int events=d.View(seat).Events.Length, approach=(input.X-Actor(d,seat,hi).X)*dir;
            Require(events==0 && approach>0,
                "An uphill sight advantage must start an approach without granting weapon range");
            return new { Seat=seat, Forward=forward, Reverse=reverse, HigherSeesLower=higherSeesLower,
                LowerSeesHigher=lowerSeesHigher, LowerAcceptedShot=lowerAcceptedShot, Approach=approach, Events=events };
        }
    }
}
