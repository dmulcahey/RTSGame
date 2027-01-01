#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeFlightSweep;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static double[] BadFlightDurations =>
            new[]{0d,-1d,1.001,double.NaN,double.NegativeInfinity,double.PositiveInfinity};

        // Integer distances are an independent clock. In each approach
        // X closes monotonically and Y reaches zero only at the second
        // expiry. Their first possible contact is that shared instant.
        private static void CheckClosedExpiry()
        {
            const int step=2000;
            var a=new RidgeFlightSweep.Segment(0,0,0,step,0,0);
            for(int k=1;k<step;k++)
            {
                double end=(double)k/step;
                for(int extra=0;extra<=2;extra++)
                {
                    int x=k+extra;
                    var b=new RidgeFlightSweep.Segment(x,-k,0,x,0,0);
                    // Both representable neighbors must miss the point,
                    // even if multiplying the skewed time gives k exactly.
                    if(extra==0)
                    for(int offset=-1;offset<=1;offset+=2)
                    {
                        double skew=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(end)+offset);
                        if(RidgeFlightSweep.Crossing(a,b,0,out _,1,skew) ||
                            RidgeFlightSweep.Crossing(b,a,0,out _,skew,1))
                            throw new InvalidOperationException($"Distinct crossing clocks at {k}, offset {offset}");
                    }
                    int radius=extra==0 ? 0 : 1;
                    bool f=RidgeFlightSweep.Crossing(a,b,radius,out var ab,1,end);
                    bool r=RidgeFlightSweep.Crossing(b,a,radius,out var ba,end,1);
                    if(f!=(extra<=1) || f!=r || f && (ab.Time!=end || ba.Time!=1))
                        throw new InvalidOperationException($"Expiry {k}/{step}, gap {extra}, forward {f}@{ab.Time:R}, reverse {r}@{ba.Time:R}");
                }
            }

            const double limit=1001d/step;
            var cross=new RidgeFlightSweep.Segment(1001,-1001,0,1001,0,0);
            var partial=new RidgeFlightSweep.Segment(0,0,0,1201,0,0);
            const double longer=1201d/step;
            Require(RidgeFlightSweep.Crossing(partial,cross,0,out var first,longer,limit) &&
                RidgeFlightSweep.Crossing(cross,partial,0,out var reverse,limit,longer) &&
                first.Time==limit/longer && reverse.Time==1,"Unequal partial clocks");
            // The two paths cross before expiry. Projecting the longer ray
            // to a fractional endpoint can make the two axis times disagree.
            var diagonal=new RidgeFlightSweep.Segment(1000,-750,0,1000,251,0);
            Require(RidgeFlightSweep.Crossing(a,diagonal,0,out var inside,1,1001d/1500) && inside.Time==.5,
                "Interior crossing at different admitted velocities");
            Console.WriteLine($"PASS {step-1} final distances, both orders, exact touch, radius and near misses");
        }

        private static void CheckFlightDurations()
        {
            // A 3 mm diagonal travels 1.5 mm in half a tick. Rounding even
            // one axis early either loses contact or changes its instant.
            var point=RidgeBody.Point(0,0);
            var ray=new RidgeFlightSweep.Segment(1,1,1,1,1,1);
            Require(RidgeFlightSweep.Actor(ray,point,3,3,0,3,0,out var half,.5) && half.Time==2d/3 &&
                RidgeFlightSweep.Actor(ray,point,3,3,0,3,0,out var whole) && whole.Time==1d/3 &&
                RidgeFlightSweep.Actor(ray,point,3,3,0,3,0,out var same,1) && whole.Time==same.Time &&
                !RidgeFlightSweep.Actor(ray,point,3,3,0,3,0,out _,.25),"Fractional actor contact");

            // The first shot is only 2.5 mm along at the second expiry.
            var a=new RidgeFlightSweep.Segment(0,0,0,5,0,0);
            var b=new RidgeFlightSweep.Segment(1,-2,0,1,3,0);
            var late=new RidgeFlightSweep.Segment(4,-4,0,4,1,0);
            Require(RidgeFlightSweep.Crossing(a,b,0,out var ab,1,.5) &&
                RidgeFlightSweep.Crossing(b,a,0,out var ba,.5,1) && ab.Time==.2 && ba.Time*.5==ab.Time,
                "Common flight lifetime and elapsed time on reversal");
            Require(RidgeFlightSweep.Crossing(a,late,0,out var first) && first.Time==.8 &&
                RidgeFlightSweep.Crossing(a,late,0,out var full,1,1) && first.Time==full.Time &&
                !RidgeFlightSweep.Crossing(a,late,0,out _,1,.5) &&
                !RidgeFlightSweep.Crossing(late,a,0,out _,.5,1),"Crossing after expiry");
            foreach(double bad in BadFlightDurations)
            {
                MustReject(()=>RidgeFlightSweep.Actor(ray,point,3,3,0,3,0,out _,bad));
                MustReject(()=>RidgeFlightSweep.Crossing(a,b,0,out _,bad,1));
                MustReject(()=>RidgeFlightSweep.Crossing(a,b,0,out _,1,bad));
            }
            static void MustReject(Action probe)
            {
                try { probe(); }
                catch(ArgumentOutOfRangeException) { return; }
                throw new InvalidOperationException("Invalid sweep duration accepted");
            }
        }

        internal static int DockCant(int owner)=>owner==0 ? 73 : RidgeHeading.Turn-73;

        // Search the surveyed shoreline used by player placement, including
        // oblique faces. The angle is relative to each face's own normal.
        internal static (ShoreSite Dock,(int X,int Y) Gun,(int X,int Y) Crew) FlightPier(
            RidgeMap map,int owner,int yawOffset,bool approach)
        {
            var sea=map.Coast;
            var home=FleetOrigin(map,owner);
            var banks=sea.Beaches(home.X,home.Y,dock:true).ToArray();
            bool wetControl=owner==0 && yawOffset==0;
            (ShoreSite Dock,(int X,int Y) Gun,(int X,int Y) Crew)? shorelineCentre=null;
            int launchable=0, dryStands=0, exposed=0, clear=0, wetCentres=0, wetBodies=0;
            // Five metres alongshore from the firing witness is outside
            // both fitted reaches. Try the witness line first, then sample
            // toward the water on the survey pitch for a clear approach.
            const int row=4000;
            for(int rear=row;rear>0;rear-=approach ? RidgeMap.ReliefPitch : row)
            foreach(var p in banks)
            {
                int bearing=(p.Heading+yawOffset)%RidgeHeading.Turn;
                if(yawOffset!=0 && bearing%RidgeHeading.QuarterTurn==0) continue;
                if(!sea.TryDock(p.X,p.Y,out var s,heading:bearing) || s.Region!=p.Region ||
                    !map.Fits(RidgeSiting.Site(map,0,owner,Hull.Dock,s.X,s.Y,s.Heading)) ||
                    !RidgeFleet.CanLaunch(map,s,owner)) continue;
                launchable++;
                var stand=s.At(-row,-16500);
                var start=approach ? s.At(-rear,-21500) : s.At(-row,-16000);
                if(!RidgeConvoy.Fits(map,Hull.Patrol,start.X,start.Y) ||
                    !RidgeConvoy.Fits(map,Hull.Patrol,stand.X,stand.Y)) continue;
                dryStands++;
                // A valid bearing can leave a low receiver buried in the
                // shore. Use an exposed apron, never a flat-grade sentinel.
                bool Exposed(int depth)
                {
                    var support=s.At(-depth,-11829);
                    return map.Grade(support.X,support.Y)<RidgeCoast.Water+821;
                }
                if(!Exposed(row) || rear!=row && !Exposed(rear)) continue;
                exposed++;
                if(approach && !RidgeConvoy.Clear(map,Hull.Patrol,start.X,start.Y,stand.X,stand.Y)) continue;
                clear++;
                if(wetControl)
                {
                    var lip=s.At(0,-16500);
                    bool wetCentre=sea.Wet(lip.X,lip.Y);
                    if(wetCentre) wetCentres++;
                    if(!FlightLipOverlapsWater(map,1-owner,lip) ||
                        RidgeConvoy.Fits(map,Hull.Patrol,lip.X,lip.Y)) continue;
                    wetBodies++;
                    // The exact centre can be a dry shoreline lattice point
                    // while the turn footprint crosses into water.
                    if(approach && !wetCentre)
                    {
                        shorelineCentre??=(s,start,default);
                        continue;
                    }
                    if(!approach && !wetCentre) continue;
                }
                if(approach) return (s,start,default);
                if(owner==1 && RidgeConvoy.Fits(map,Hull.Worker,s.Service.X,s.Service.Y)) continue;
                // Construction can finish beside an apron with a blocked
                // central station. Use a real face clear of the staged gun.
                var lot=RidgeSiting.Site(map,0,owner,Hull.Dock,s.X,s.Y,s.Heading);
                int gap=map.Scale.Gap(Hull.Worker,Hull.Patrol);
                var faction=owner==0 ? Side.FarShore : Side.Custodians;
                foreach(var q in RidgeSiting.WorkFaces(map,lot))
                    if(RidgeConvoy.Fits(map,Hull.Worker,q.X,q.Y) &&
                        !Duel.BlocksFoundation(lot,faction,Hull.Worker,q.X,q.Y,0) &&
                        Battlefield.Length(start.X-q.X,start.Y-q.Y)>=gap) return (s,start,q);
            }
            if(shorelineCentre is {} exact) return exact;
            throw new InvalidOperationException($"No legal Dock contact for seat {owner}/{yawOffset}, approach {approach}, " +
                $"survey {map.Code}: anchors={banks.Length}, launchable={launchable}, dry={dryStands}, " +
                $"exposed={exposed}, clear={clear}, wet-centre={wetCentres}, wet-body={wetBodies}");
        }

        private static bool FlightLipOverlapsWater(RidgeMap map,int seat,(int X,int Y) lip)
        {
            int wall=map.Scale.Wall(Hull.Patrol);
            var footprint=new RidgeSite(0,seat,Hull.Patrol,lip.X,lip.Y,wall,wall,scale:map.Scale);
            return map.Coast.OverlapsWater(footprint);
        }

        // Survey zero has exposed low apron plates for the two staged owners.
        // Deliberately staged positions. The stock Guard, its attack order,
        // movement, target visibility, cooldown and flight use the real host.
        private static Duel DockTrial(RidgeConfig rules)=>ScaleBattle(rules,map:RidgeMap.Generate(0));

        internal sealed record FlightDockInputs(int Owner,bool Canted,int Dock,int Gun,
            int DockX,int DockY,int Heading,int GunX,int GunY);

        internal static string FlightDockApproachRecipe(int owner,bool canted) =>
            $"flight-dock-approach-{owner}-{(canted ? "canted" : "normal")}";

        private static RidgeConfig FlightContactRules() => Preset((GridField("fog"),0));

        internal static (Duel Game,FlightDockInputs Inputs) AuthorFlightDockApproach(int owner,bool canted)
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(0));
            var game=ScaleBattle(FlightContactRules(),map:survey);
            int heading=canted ? DockCant(owner) : 0;
            var (shore,start,_)=FlightPier(game.View(1-owner).Layout,owner,heading,true);
            int dock=game.StageScaleActor(owner,Hull.Dock,(shore.X,shore.Y),shore.Heading);
            int gun=game.StageScaleActor(1-owner,Hull.Patrol,start);
            return (game,new FlightDockInputs(owner,canted,dock,gun,shore.X,shore.Y,shore.Heading,start.X,start.Y));
        }

        internal static bool AtFlightDockApproachCut(Duel game,FlightDockInputs inputs,int owner,bool canted)
        {
            int seat=1-owner;
            if(!AtFlightStart(game,0,RidgeScale.Default) || inputs.Owner!=owner || inputs.Canted!=canted ||
                game.View(owner).ReportedContact(inputs.Dock) is not { Kind:Hull.Dock } dock || dock.Seat!=owner ||
                game.View(seat).ReportedContact(inputs.Gun) is not { Kind:Hull.Patrol } guard || guard.Seat!=seat ||
                (dock.X,dock.Y,dock.Heading)!=(inputs.DockX,inputs.DockY,inputs.Heading) ||
                (guard.X,guard.Y)!=(inputs.GunX,inputs.GunY) || dock.BuildTicks!=0 ||
                dock.Health!=dock.Maximum || guard.Health!=guard.Maximum || guard.AttackId>=0 ||
                game.GuardCooldownForCheck(inputs.Gun)!=0 || game.GuardRoundsForCheck()!=0) return false;
            var coast=game.View(seat).Layout.Coast;
            if(!coast.TryDock(inputs.DockX,inputs.DockY,out var natural)) return false;
            int expectedHeading=(natural.Heading+(canted ? DockCant(owner) : 0))%RidgeHeading.Turn;
            return inputs.Heading==expectedHeading &&
                (!canted || expectedHeading%RidgeHeading.QuarterTurn!=0) &&
                coast.TryDock(inputs.DockX,inputs.DockY,out var shore,heading:inputs.Heading) &&
                (shore.X,shore.Y,shore.Heading,shore.Region)==
                    (inputs.DockX,inputs.DockY,expectedHeading,natural.Region);
        }

        internal static void VerifyFlightDockApproachHistory(Duel game,RecordedMatch cut) =>
            VerifyFlightContactHistory(game,cut,5);

        private static void DockApproach(int owner,bool canted)
        {
            var (game,inputs)=Scenario.Situation.Load<FlightDockInputs>(FlightDockApproachRecipe(owner,canted),
                startGameplay:false);
            int seat=1-owner, heading=canted ? DockCant(owner) : 0;
            int dock=inputs.Dock, gun=inputs.Gun;
            var layout=game.View(seat).Layout;
            Require(layout.Coast.TryDock(inputs.DockX,inputs.DockY,out var shore,heading:inputs.Heading),
                "Saved Dock lost its surveyed apron");
            Require(layout.Coast.TryDock(inputs.DockX,inputs.DockY,out var natural),
                "Saved Dock lost its surveyed normal");
            var start=(X:inputs.GunX,Y:inputs.GunY);
            string predicate=$"dock-approach/seat-{owner}/{(canted ? "canted" : "normal")}";
            using var gameplay=Scenario.TimedGameplay(game,predicate);
            var view=game.View(seat);
            var target=view.Units.Single(u=>u.Id==dock);
            var patrol=view.Units.Single(u=>u.Id==gun);
            var stand=shore.At(-4000,-16500);
            var point=ScalePiece(Hull.Patrol,stand.X,stand.Y,seat:seat);
            point.Reach=patrol.Reach;
            var proof=RidgeTargeting.Shot(view,point,target);
            var label=$"Guard {seat} to Dock {owner}/{heading} at {shore.X},{shore.Y}";
            Require(!RidgeTargeting.Shot(view,patrol,target).InReach && proof.InReach &&
                RidgeConvoy.Fits(view.Layout,Hull.Patrol,stand.X,stand.Y),$"{label} missing witness, range {patrol.Reach}");
            if(owner==0 && heading==0)
            {
                // The range check alone accepts this lip of the bank, but
                // the Guard's swept body crosses the water. Do not route to it.
                var lip=shore.At(0,-16500);
                var bad=ScalePiece(Hull.Patrol,lip.X,lip.Y,seat:seat);
                bad.Reach=patrol.Reach;
                Require(RidgeTargeting.Shot(view,bad,target).InReach &&
                    FlightLipOverlapsWater(view.Layout,seat,lip) &&
                    !RidgeConvoy.Fits(view.Layout,Hull.Patrol,lip.X,lip.Y),$"{label} wet control");
                double gap=Math.Sqrt(new RidgeShotLine(proof.X,proof.Y,proof.TX,proof.TY).Square);
                Require(Math.Abs(gap-8162.44)<1,$"{label} expected 8162 mm to material, got {gap}");
            }
            Order(game,seat,Maneuver.Attack,gun,dock);
            game.Step();
            var first=Actor(game,seat,gun);
            Require(first.AttackId==dock && (first.TargetX,first.TargetY)!=start &&
                (first.TargetX,first.TargetY)!=(0,0) && game.GuardCooldownForCheck(gun)==0,
                $"{label} no approach from {start} to {first.TargetX},{first.TargetY}, focus {first.AttackId}, " +
                $"legal {stand} at {Math.Sqrt(new RidgeShotLine(proof.X,proof.Y,proof.TX,proof.TY).Square)}");
            var end=ScalePiece(Hull.Patrol,first.TargetX,first.TargetY,seat:seat);
            end.Reach=patrol.Reach;
            Require(RidgeConvoy.Fits(view.Layout,Hull.Patrol,end.X,end.Y) &&
                RidgeTargeting.Shot(view,end,target).InReach,$"{label} invalid firing destination {end.X},{end.Y}");
            // Sufficient time to walk around either end of this legal bank.
            int limit=2*44000*Duel.Rate/patrol.Speed;
            while(game.Tick<limit && game.GuardRoundsForCheck()==0) game.Step();
            var last=game.View(seat);
            var arrived=last.Units.Single(u=>u.Id==gun);
            Require(game.GuardRoundsForCheck()==1 && (arrived.X,arrived.Y)!=start &&
                RidgeTargeting.Shot(last,arrived,last.Units.Single(u=>u.Id==dock)).InReach &&
                last.Events.Any(e=>e.Phase==RidgeEventPhase.Launch && e.Source==gun),
                $"{label} did not reach and launch by {game.Tick}, now {arrived.X},{arrived.Y}");
            int launchTick=last.Events.Single(e=>e.Phase==RidgeEventPhase.Launch && e.Source==gun).Tick;
            FinishGuard(game,1);
            var hit=GuardTrace(game.View(seat),gun,dock);
            Require(hit.Damage>0 && Actor(game,owner,dock).Health==target.Health-hit.Damage,
                $"{label} failed to strike material");
            Scenario.ObserveOutcome(predicate,new
            {
                Owner=target.Seat, Attacker=arrived.Seat, target.Heading, NaturalHeading=natural.Heading,
                DockX=target.X, DockY=target.Y, StartX=patrol.X, StartY=patrol.Y,
                ApproachX=first.TargetX, ApproachY=first.TargetY, FiringX=arrived.X, FiringY=arrived.Y,
                LaunchTick=launchTick, ImpactTick=hit.Tick, HullLoss=hit.Damage
            });
            Console.WriteLine($"PASS staged {label} via {first.TargetX},{first.TargetY}, fired at {arrived.X},{arrived.Y}");
        }

        // Pick the current survey's level and inclined footprints by
        // geometry alone, before any bodies are staged or contacts queried.
        private static (int X,int Y)[] GuardGround(RidgeMap map)
        {
            const int radius=RidgeMap.ReliefPitch/2;
            var points=new (int X,int Y)[6];
            int level=0,hill=2;
            var sea=map.Coast;
            for(int y=sea.Top+2*radius;y<sea.Bottom-radius;y+=2*radius)
            for(int x=sea.Left+2*radius;x<sea.Right-radius;x+=2*radius)
            {
                int z=map.Grade(x,y);
                if(z==RidgeCoast.Water) continue;
                int e=map.Grade(x+radius,y),w=map.Grade(x-radius,y);
                int n=map.Grade(x,y-radius),b=map.Grade(x,y+radius);
                bool flat=e==z && w==z && n==z && b==z;
                if(flat ? level==2 : hill==points.Length) continue;
                if(!flat)
                {
                    // Significantly inclined, with room to inspect the shin
                    // above the ground without cutting across a cliff.
                    double dx=(e-w)/(2d*radius),dy=(b-n)/(2d*radius);
                    if(dx*dx+dy*dy<.15*.15 || dx*dx+dy*dy>.38*.38 ||
                        Math.Abs(e+w-2*z)>50 || Math.Abs(n+b-2*z)>50) continue;
                }
                if(!sea.Dry(x,y,radius,radius) || map.Blocked(x,y)) continue;
                if(flat && (map.Grade(x-radius,y-radius)!=z || map.Grade(x+radius,y-radius)!=z ||
                    map.Grade(x-radius,y+radius)!=z || map.Grade(x+radius,y+radius)!=z)) continue;
                bool apart=true;
                for(int i=0;i<hill;i++)
                    if((i<level || i>=2) && Math.Abs(x-points[i].X)<4*radius && Math.Abs(y-points[i].Y)<4*radius)
                        apart=false;
                if(!apart) continue;
                points[flat ? level++ : hill++]=(x,y);
                if(level==2 && hill==points.Length) return points;
            }
            throw new InvalidOperationException($"Survey {map.Code} lacks level and graded Guard sites {level}/{hill-2}");
        }

        private static readonly Lazy<RidgeScaleSnapshot> ResizedFlightContactScale=new(() =>
        {
            var basis=RidgeScale.Default;
            RidgeScaleEdit Resize(Side side)
            {
                var size=basis.For(side,Hull.Patrol);
                return new RidgeScaleEdit(size.Key,size.Width*95/100,size.Depth*110/100,size.Height*107/100);
            }
            return basis.With(Resize(Side.FarShore),Resize(Side.Custodians));
        });

        internal static RidgeScaleSnapshot FlightContactScale(bool resized) =>
            resized ? ResizedFlightContactScale.Value : RidgeScale.Default;

        private static bool AtFlightStart(Duel game,int seed,RidgeScaleSnapshot scale) =>
            game.Tick==0 && game.SourceSeed==seed && game.AllActiveSeatsReady && !game.Solo && !game.Paused &&
            game.StagedSource && game.Scale.PhysicalRevision==scale.PhysicalRevision &&
            game.Config.Equals(FlightContactRules()) &&
            game.Participants.SameAs(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false));

        private static void VerifyFlightContactHistory(Duel game,RecordedMatch cut,int inputs)
        {
            Require(cut.StartTick==0 && cut.EndTick==0 && game.Tick==0 && cut.InputCount==inputs &&
                cut.Staged && !cut.StagedAtStart,"Flight contact lost its original deployment or fixture history");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var item=cut.Input(seat);
                Require(item.Origin==InputOrigin.Player && item.Seat==seat && item.Tick==0 &&
                    item.Accepted && item.Order.Same(Ready),"Missing original flight contact readiness");
            }
            for(int i=RidgeCapacity.PairedSeats;i<inputs;i++)
            {
                var item=cut.Input(i);
                Require(item.Origin==InputOrigin.Fixture && item.Seat==-1 && item.Tick==0 &&
                    item.Accepted && item.Data!=null,"Missing original flight contact fixture");
            }
        }

        internal sealed record FlightPostureActor(int Id,int X,int Y);
        internal sealed record FlightPostureInputs(bool Resized,bool Brace,FlightPostureActor[] Actors);

        internal static string FlightPostureRecipe(bool resized,bool brace) =>
            $"flight-posture-{(brace ? "brace" : "ground")}-{(resized ? "resized" : "native")}";

        internal static (Duel Game,FlightPostureInputs Inputs) AuthorFlightPosture(bool resized,bool brace)
        {
            var board=RidgeMap.Generate(68231);
            var survey=Scenario.Situation.Proposals(resized ? board.WithScale(FlightContactScale(true)) : board);
            var game=ScaleBattle(FlightContactRules(),map:survey);
            var ground=GuardGround(board);
            var actors=brace ? new[]{(0,0),(1,1)} : new[]{(0,2),(0,3),(0,0),(1,4),(1,5)};
            return (game,new FlightPostureInputs(resized,brace,actors.Select(entry =>
            {
                var (seat,point)=entry;
                var p=ground[point];
                return new FlightPostureActor(game.StageScaleActor(seat,Hull.Patrol,p,hold:true),p.X,p.Y);
            }).ToArray()));
        }

        internal static bool AtFlightPostureCut(Duel game,FlightPostureInputs inputs,bool resized,bool brace)
        {
            if(inputs.Brace!=brace || inputs.Resized!=resized ||
                !AtFlightStart(game,68231,FlightContactScale(resized)) ||
                inputs.Actors==null || inputs.Actors.Length!=(brace ? 2 : 5) ||
                inputs.Actors.Any(actor=>actor==null) ||
                inputs.Actors.Select(a=>a.Id).Distinct().Count()!=inputs.Actors.Length) return false;
            for(int i=0;i<inputs.Actors.Length;i++)
            {
                int seat=i<(brace ? 1 : 3) ? 0 : 1;
                var stance=inputs.Actors[i];
                if(game.View(seat).ReportedContact(stance.Id) is not { Kind:Hull.Patrol,Fire:FirePolicy.Hold } guard ||
                    (guard.Seat,guard.X,guard.Y)!=(seat,stance.X,stance.Y) || guard.Detail.Deployed ||
                    guard.Health!=guard.Maximum) return false;
            }
            return true;
        }

        internal static void VerifyFlightPostureHistory(Duel game,RecordedMatch cut,bool brace) =>
            VerifyFlightContactHistory(game,cut,brace ? 5 : 8);

        private static void FlightPosture(bool resized,bool brace)
        {
            var (game,inputs)=Scenario.Situation.Load<FlightPostureInputs>(FlightPostureRecipe(resized,brace),
                startGameplay:false);
            var actors=inputs.Actors;
            if(brace) game.CheckBraceSections(actors[0].Id,actors[1].Id,resized);
            else game.CheckGroundStroke(actors[0].Id,actors[1].Id,actors[2].Id,actors[3].Id,actors[4].Id,resized);
        }

        private static void WideFlightContacts()
        {
            var game=ScaleBattle(FlightContactRules(),map:RidgeMap.Generate(68231));
            const int spacing=5000;
            var lot=ScaleLot(game,Hull.Tower,spacing*3);
            var origin=lot.ToWorld(-lot.LocalHalfX-spacing*3,0);
            int source=game.StageScaleActor(0,Hull.Patrol,origin,hold:true);
            int tower=game.StageScaleActor(1,Hull.Tower,(lot.X,lot.Y),hold:true);
            int ally=game.StageScaleActor(0,Hull.Patrol,(origin.X+spacing,origin.Y),hold:true);
            March(game,0,ally,(origin.X+spacing*2,origin.Y));
            game.CheckFlightCut(source,ally,tower);
            game.CheckFlightBounds(source,ally);
        }

        private static void ResizedGuardSections()
        {
            var board=RidgeMap.Generate(68231);
            var fitted=ScaleBattle(FlightContactRules(),map:board.WithScale(FlightContactScale(true)));
            var ground=GuardGround(board);
            fitted.CheckGuardSections(ground[0],ground[1]);
        }

        internal static void FlightContacts() => global::Checks.RunFamilies("FLIGHT_CONTACTS");

        internal static IEnumerable<global::Checks.Family> FlightContactFamilies()
        {
            static global::Checks.Family Case(string leaf,Action test) => global::Checks.Family.Probe(() =>
            {
                test();
                Console.WriteLine($"PASS FlightContacts/{leaf}");
            },leaf.Replace('/','.'));

            yield return Case("closed-expiry",CheckClosedExpiry);
            yield return Case("flight-durations",CheckFlightDurations);
            yield return Case("wide/ordered-ally-and-tower",WideFlightContacts);
            yield return Case("compact/contacts",()=>
                ScaleBattle(FlightContactRules(),map:RidgeMap.Generate(615,true)).CheckFlightCut());
            yield return Case("resized-guard-sections",ResizedGuardSections);
            foreach(bool resized in new[]{false,true})
            {
                string fit=resized ? "resized" : "native";
                yield return Case($"brace/{fit}",()=>FlightPosture(resized,true));
                yield return Case($"ground/{fit}",()=>FlightPosture(resized,false));
            }
            foreach(int owner in new[]{0,1})
            {
                yield return Case($"dock-sections/seat-{owner}",()=>
                {
                    var rules=FlightContactRules();
                    DockTrial(rules).CheckDockSections(owner,rules);
                });
                yield return Case($"dock-approach/seat-{owner}/normal",()=>DockApproach(owner,false));
                yield return Case($"dock-approach/seat-{owner}/canted",()=>DockApproach(owner,true));
            }

            yield return Case("real-paid-guard-transit",PaidGuardFire);
            foreach(var (mode,leaf) in new[]{
                (GuardCase.Clear,"clear"),(GuardCase.Displaced,"displaced"),(GuardCase.VictimKilled,"victim-killed"),
                (GuardCase.ShooterKilled,"shooter-killed"),(GuardCase.Friendly,"friendly"),(GuardCase.Zero,"zero")})
                yield return Case($"GuardLane/{leaf}",()=>GuardLane(mode));
            foreach(bool indexed in new[]{false,true})
            {
                string mode=indexed ? "indexed" : "scalar";
                yield return Case($"GuardVolley/{mode}",()=>GuardVolley(indexed));
                yield return Case($"GuardPromotion/{mode}",()=>GuardPromotion(indexed));
            }
            yield return Case("GuardClock/unequal-interval-order",GuardClock);
            yield return Case("GuardSight/visible-at-launch",()=>GuardSight(true));
            yield return Case("GuardSight/hidden-at-launch",()=>GuardSight(false));
            yield return Case("GuardSightCut/window",GuardSightCut);
            yield return Case("GuardSegmentSight/segment",GuardSegmentSight);
            yield return Case("GuardSegmentPublication/publication",GuardSegmentPublication);
            yield return Case("GuardRejected/rejected-mount",GuardRejected);
        }
    }

    public sealed partial class Duel
    {
        // Deliberately stage the last construction tick. Probe the measured
        // native support interiors and the gaps between them, before and
        // after the normal commissioning operation on the same dock.
        private sealed partial class RidgeOpponent
        {
            // Exercise one scalar and one forced indexed choice on exactly
            // the same deliberately staged report. The index is ordinarily
            // reserved for larger rosters.
            internal static void CheckDockChoice(DuelView view,Contact gun,Contact dock,bool expected)
            {
                var seen=new[]{dock};
                var search=new FireSearch();
                try
                {
                    var single=search.Target(gun,seen,false,view);
                    search.Build(view,seen);
                    if(search.Prepare(view,seen,true)==null)
                        throw new InvalidOperationException("Missing Dock query index");
                    var indexed=search.Target(gun,seen,false,view);
                    if(single!=indexed || (single==dock)!=expected)
                        throw new InvalidOperationException($"Dock choice {dock.Seat}/{dock.BuildTicks} " +
                            $"expected {expected} scalar {single?.Id} indexed {indexed?.Id}");
                }
                finally { search.Dispose(); }
            }
        }

        internal void CheckDockSections(int seat,RidgeConfig rules)
        {
            using var staged=new Scenario.Edit(this);
            var (shore,position,face)=DuelChecks.FlightPier(layout,seat,DuelChecks.DockCant(seat),false);
            var centre=shore.Service;
            if(seat==1 && (face==centre || RidgeConvoy.Fits(layout,Hull.Worker,centre.X,centre.Y)))
                throw new InvalidOperationException("Lost obstructed Custodian service point");
            var dock=RidgeAdd(seat,Hull.Dock,(shore.X,shore.Y),heading:shore.Heading);
            var worker=RidgeAdd(seat,Hull.Worker,face);
            var gun=RidgeAdd(1-seat,Hull.Patrol,position);
            dock.State=worker.State=Work.Build;
            dock.BuildTicks=dock.ConstructionTicks=1;
            worker.Foundation=dock.Id;
            RefreshBuildings();
            Check(true);
            RidgeConstruct(worker);
            if(dock.BuildTicks!=0 || dock.State!=Work.Idle) throw new InvalidOperationException("Dock still pending");
            var boat=RidgeAdd(seat,Hull.Skimmer,shore.At(12000));
            FaceOffshore(boat,shore);
            Check(false,boat.Id);

            void Check(bool building,int skimmer=0)
            {
                // Incomplete racks are farther from the Guard than the
                // apron. A different range verdict after commissioning is
                // expected for both oblique placements, with no motion.
                var pos=shore.At(-4000,-16500);
                Contact Visible(Unit actor,int x,int y) => new Contact
                {
                    Id=actor.Id, Kind=actor.Kind, Seat=actor.Seat,
                    X=x,Y=y,Heading=actor.Heading,FaceX=actor.FaceX,FaceY=actor.FaceY,
                    Health=actor.Health,Maximum=actor.Maximum,BuildTicks=actor.BuildTicks,
                    Faction=sides[actor.Seat],Scale=Scale,Reach=LiveReach(actor)
                };
                var shooter=Visible(gun,pos.X,pos.Y);
                var visible=Visible(dock,dock.MapX,dock.MapY);
                var view=new DuelView { Layout=layout, Config=rules, Seat=gun.Seat }.WithRoster(Participants);
                var envelope=RidgeTargeting.Line(shooter,visible);
                var cue=RidgeTargeting.Shot(view,shooter,visible);
                var expected=AimSurface(gun.Kind,RidgeBody.Point(pos.X,pos.Y),dock,CombatBody(dock),out _);
                bool farShore=sides[seat]==Side.FarShore;
                int supportDistance=building ? 9471 : farShore ? 8163 : 4671;
                if(Math.Abs(Math.Sqrt(expected.Square)-supportDistance)>3 || !envelope.Within(layout,shooter.Reach) ||
                    (cue.X,cue.Y,cue.TX,cue.TY)!=(expected.X,expected.Y,expected.TX,expected.TY) ||
                    cue.InReach==building)
                    throw new InvalidOperationException($"Dock report {seat} pending {building} " +
                        $"clearance {Math.Sqrt(envelope.Square)} fitted {Math.Sqrt(expected.Square)} " +
                        $"reach {shooter.Reach} cue {cue}");
                RidgeOpponent.CheckDockChoice(view,shooter,visible,!building);
                EnterPhase(RidgePhase.Travel);
                try
                {
                    BeginFlightContacts();
                    EndFlightContacts();
                    void Point(int r,int f,int up,int part)
                    {
                        var p=shore.At(f,r);
                        int z=RidgeCoast.Water+up;
                        var ray=new Segment(p.X,p.Y,z,p.X,p.Y,z);
                        bool found=FirstFlightContact(ray,building ? gun.Id : skimmer,out var hit,out int actor,out var section);
                        CheckFittedSection(section,dock,part);
                        if(found!=(part>=0) || actor!=(part<0 ? 0 : dock.Id) ||
                            found && (hit.Part!=part || hit.Time!=0 || hit.Elapsed!=0))
                            throw new InvalidOperationException($"Dock {seat}/{building} ({r},{f},{up}) expected {part}, got {actor}/{hit.Part}");
                    }
                    int i=0;
                    foreach(int r in new[]{-6720,-6000,-5280,5280,6000,6720})
                        Point(r,-4000,1535,building ? i++ : -1);
                    Point(6360,-4000,1535,-1);
                    Point(6900,12000,450,building ? -1 : 4);
                    Point(-6900,12000,450,building ? -1 : 5);
                    Point(0,12000,450,-1);
                    if(farShore)
                    {
                        Point(10032,1100,1670,building ? -1 : 0);
                        Point(-10032,1100,1670,building ? -1 : 1);
                        Point(-9100,1100,1670,building ? -1 : 2);
                        Point(9100,1100,1670,building ? -1 : 3);
                        Point(9999,1100,1670,-1);
                    }
                    else
                    {
                        Point(-11500,-4000,838,building ? -1 : 0); // Both plates overlap here.
                        Point(-11500,-4000,930,building ? -1 : 1);
                        Point(-11500,-4000,1320,building ? -1 : 2);
                        Point(11000,-4000,1750,building ? -1 : 3);
                    }
                    var line=FiringLine(gun,dock);
                    var aim=AimSurface(gun.Kind,CombatBody(gun),dock,CombatBody(dock),out int up);
                    int right=building ? -7029 : farShore ? -10049 : -11829;
                    int forward=building || !farShore ? -4000 : 1001;
                    int height=building ? 1535 : farShore ? 1670 : 821;
                    if(!line.Equals(aim) || Math.Abs(shore.Across(line.TX,line.TY)-right)>2 ||
                        Math.Abs(shore.Along(line.TX,line.TY)-forward)>2 || up!=height)
                        throw new InvalidOperationException($"Dock {seat}/{building} wrong surface at {line.TX},{line.TY},{up}");
                    if(building) return;
                    // A later roster row blocks the far arm. Excluding that
                    // boat exposes the arm. Reversing the ray hits it first.
                    var a=shore.At(12000,-4500);
                    var b=shore.At(12000,7400);
                    const int z=RidgeCoast.Water+450;
                    var ray=new Segment(a.X,a.Y,z,b.X,b.Y,z);
                    var reverse=new Segment(b.X,b.Y,z,a.X,a.Y,z);
                    if(!FirstFlightContact(ray,gun.Id,out var near,out int first,out var ordinary) || first!=skimmer || ordinary.Fit!=null ||
                        !FirstFlightContact(ray,skimmer,out var far,out int last,out _) || last!=dock.Id || far.Part!=4 ||
                        !(near.Elapsed>0 && near.Elapsed<far.Elapsed && far.Elapsed<1) ||
                        !FirstFlightContact(reverse,gun.Id,out var arm,out int back,out _) || back!=dock.Id ||
                        arm.Part!=4 || arm.Elapsed!=0)
                        throw new InvalidOperationException($"Dock {seat} wrong foreground contact");
                }
                finally { EnterPhase(RidgePhase.Idle); }
            }
        }

        // Independent deck axes from surveyed tread samples. A straight
        // segment through this frame can be compared with native material
        // without invoking the flight pose, contact grid or section clipper.
        private readonly struct GuardDeck
        {
            private readonly double c,s,r,f,u;
            internal GuardDeck(RidgeMap map,RidgeSize size,int x,int y,int bearing)
            {
                var a=RidgeHeading.At(bearing);
                c=a.SiteCos;s=a.SiteSin;
                bool heavy=size.Faction==Side.FarShore;
                double track=.75*size.ScaleX*(heavy ? RidgePatrolTread.HeavyTrack : RidgePatrolTread.LightTrack);
                double ankle=.75*size.ScaleZ*(heavy ? RidgePatrolTread.HeavyAnkle : RidgePatrolTread.LightAnkle);
                int tread=(int)Math.Round(Math.Sqrt(track*track+ankle*ankle));
                int w=map.Grade(x-tread,y),e=map.Grade(x+tread,y);
                int n=map.Grade(x,y-tread),b=map.Grade(x,y+tread);
                if(map.Grade(x,y)==RidgeCoast.Water || w==RidgeCoast.Water || e==RidgeCoast.Water ||
                    n==RidgeCoast.Water || b==RidgeCoast.Water)
                {
                    r=f=0;u=1;
                    return;
                }
                double dx=w-e,dy=n-b,dz=2*tread;
                double length=Math.Sqrt(dx*dx+dy*dy+dz*dz);
                r=(dx*c+dy*s)/length;
                f=(dx*s-dy*c)/length;
                u=dz/length;
            }
            internal (double R,double F,double U) Local(double x,double y,double z)
            {
                double a=c*x+s*y,b=s*x-c*y;
                double along=(a*r+b*f)/(1+u);
                return (a-r*(z+along),b-f*(z+along),a*r+b*f+z*u);
            }
            internal (double X,double Y,double Z) World(double right,double forward,double up)
            {
                double slope=right*r+forward*f;
                double a=right+r*(up-slope/(1+u)),b=forward+f*(up-slope/(1+u));
                return (c*a+s*b,s*a-c*b,u*up-slope);
            }
        }

        // The lower Custodian chassis is a closed, faceted shell. Intersect
        // its measured native triangles directly, without the runtime band's
        // half-space clipping or convexity assumptions. For shots beginning
        // inside, use the even/odd rule on the section at the start station.
        private static class GuardShell
        {
            private static (double R,double F,double U)[] Ring(double f,double w,double keel,double bottom,
                double low,double high,double crown,double top)=>new[]
            {
                (-w,f,low),(-keel,f,bottom),(keel,f,bottom),(w,f,low),
                (w,f,high),(crown,f,top),(-crown,f,top),(-w,f,high)
            };
            private static readonly (double R,double F,double U)[][] Body={
                Ring(-491,183,158.22,629,659.15,802,141,847),
                Ring(-311,248,216.14,569,601.83,843,194,892),
                Ring(-45,195,167.27,594,628.17,814,148,865),
                Ring(318,237,200.42,586,628.21,825,175,888),
                Ring(478,112,91.94,677,692.41,805,78,828)
            };
            internal static double Entry(double r,double f,double u,double dr,double df,double du)
            {
                double best=double.PositiveInfinity;
                void Triangle((double R,double F,double U) a,(double R,double F,double U) b,
                    (double R,double F,double U) c)
                {
                    double ax=b.R-a.R,ay=b.F-a.F,az=b.U-a.U;
                    double bx=c.R-a.R,by=c.F-a.F,bz=c.U-a.U;
                    double px=df*bz-du*by,py=du*bx-dr*bz,pz=dr*by-df*bx;
                    double det=ax*px+ay*py+az*pz;
                    if(det==0) return;
                    double x=r-a.R,y=f-a.F,z=u-a.U;
                    double v=(px*x+py*y+pz*z)/det;
                    if(v<0 || v>1) return;
                    double qx=y*az-z*ay,qy=z*ax-x*az,qz=x*ay-y*ax;
                    double w=(dr*qx+df*qy+du*qz)/det;
                    if(w<0 || v+w>1) return;
                    double t=(bx*qx+by*qy+bz*qz)/det;
                    if(t>=0 && t<=1) best=Math.Min(best,t);
                }
                for(int k=1;k<Body.Length;k++)
                {
                    var a=Body[k-1];
                    var b=Body[k];
                    double s=(f-a[0].F)/(b[0].F-a[0].F);
                    bool inside=false;
                    void Edge(double x,double y,double endX,double endY)
                    {
                        if((y>u)!=(endY>u) && r<x+(endX-x)*(u-y)/(endY-y)) inside=!inside;
                    }
                    for(int i=0;i<a.Length;i++)
                    {
                        int j=(i+1)%a.Length;
                        Triangle(a[i],a[j],b[j]);
                        Triangle(a[i],b[j],b[i]);
                        if(k==1) Triangle((0,a[0].F,740),a[i],a[j]);
                        if(k==Body.Length-1) Triangle((0,b[0].F,740),b[i],b[j]);
                        if(s<0 || s>1) continue;
                        double x=a[i].R*(1-s)+b[j].R*s, y=a[i].U*(1-s)+b[j].U*s;
                        Edge(a[i].R*(1-s)+b[i].R*s,a[i].U*(1-s)+b[i].U*s,x,y);
                        Edge(x,y,a[j].R*(1-s)+b[j].R*s,a[j].U*(1-s)+b[j].U*s);
                    }
                    if(inside) return 0;
                }
                return best;
            }
        }

        // Measured LOD0 supports in authored mm, in part order. Recheck
        // against the fitted masters if the occupied supports change.
        // Invert the moving ray into native space independently of the
        // game's fitted sections, grid, rounded site and clipping code.
        private readonly struct GuardOracle
        {
            private static readonly (int HalfWidth,int Rear,int Nose,int Low,int High)[] Far =
            {
                (225,-460,460,480,660),(225,-540,540,550,625),(43,582,682,545,595),
                (11,693,703,555,584),(31,684,691,546,594)
            }, Custodian =
            {
                (250,-695,320,907,981)
            };
            internal readonly double Right,Forward,Up;
            private readonly bool far;
            private readonly RidgeSize size;
            internal GuardOracle(RidgeSize size)
            {
                this.size=size;
                far=size.Faction==Side.FarShore;
                Right=.75*size.Width/size.SourceWidth;
                Forward=.75*size.Depth/size.SourceDepth;
                Up=.75*size.Height/size.SourceHeight;
            }
            internal int Mid => (int)Math.Round(Up*(far ? 570 : 740));
            internal RidgeFlightSweep.Hit Sweep(RidgeFlightSweep.Segment s,Unit u,int x,int y,
                int z,int endZ,double duration,RidgeMap field)
            {
                int bearing=RidgeConvoy.Bearing(u.FaceX==0 && u.FaceY==0 ? 1 : u.FaceX,u.FaceY);
                var deck=new GuardDeck(field,size,x,y,bearing);
                var start=deck.Local(s.X-x,s.Y-y,s.Z-z);
                var delta=deck.Local(s.TX-s.X-(u.MapX-x)*duration,s.TY-s.Y-(u.MapY-y)*duration,
                    s.TZ-s.Z-(endZ-z)*duration);
                double r=start.R/Right,f=start.F/Forward,h=start.U/Up;
                double dr=delta.R/Right,df=delta.F/Forward,dh=delta.U/Up;
                var parts=far ? Far : Custodian;
                RidgeFlightSweep.Hit best=default;
                if(!far)
                {
                    double t=GuardShell.Entry(r,f,h,dr,df,dh);
                    if(t<=1) best=new RidgeFlightSweep.Hit(t,t*duration,0);
                }
                for(int i=0;i<parts.Length;i++)
                {
                    var p=parts[i];
                    double lo=0,hi=1;
                    bool Clip(double start,double delta,int left,int right)
                    {
                        if(delta==0) return start>=left && start<=right;
                        if(delta<0) (left,right)=(right,left);
                        lo=Math.Max(lo,(left-start)/delta);
                        hi=Math.Min(hi,(right-start)/delta);
                        return lo<=hi;
                    }
                    if(Clip(r,dr,-p.HalfWidth,p.HalfWidth) && Clip(f,df,p.Rear,p.Nose) && Clip(h,dh,p.Low,p.High) &&
                        (!best.Found || lo<best.Time)) best=new RidgeFlightSweep.Hit(lo,lo*duration,far ? i : 2);
                }
                return best;
            }
        }

        // The same ordinal may belong to a rack, quay or chassis. Keep
        // these cheap checks beside the independent measured-section cuts.
        private void CheckFittedSection(FlightSection section,Unit target,int expected)
        {
            var fit=Scale.FlightPlate(sides[target.Seat],target.Kind,target.BuildTicks!=0)!;
            section.Validate(expected<0 ? null : fit);
            if(expected>=0 && section.Ordinal!=expected)
                throw new InvalidOperationException($"Expected fitted section {expected}, got {section.Ordinal}.");
            if(expected!=0) return;
            RejectFlightProbe(()=>default(FlightSection).Validate(fit),"missing fitted section zero");
            RejectFlightProbe(()=>section.Validate(null),"fitted contact on an ordinary body");
            RejectFlightProbe(()=>new FlightSection(fit,-1).Validate(fit),"negative section");
            RejectFlightProbe(()=>new FlightSection(fit,fit.Sections.Length).Validate(fit),"outside fitted section");
            if(target.Kind==Hull.Dock)
                RejectFlightProbe(()=>section.Validate(Scale.DockPlate(sides[target.Seat],target.BuildTicks==0)),
                    "section from a different commissioning state");
        }

        internal void CheckGuardSections((int X,int Y) a,(int X,int Y) b)
        {
            using var staged=new Scenario.Edit(this);
            var fs=RidgeAdd(0,Hull.Patrol,a);
            var cu=RidgeAdd(1,Hull.Patrol,b);
            fs.SetFacing(0,0); // The default forward axis is east.
            cu.SetFacing(0,-1);
            EnterPhase(RidgePhase.Travel);
            try
            {
                BeginFlightContacts();
                EndFlightContacts();
                void Point(Unit u,int right,int forward,int up,int part)
                {
                    var fit=new GuardOracle(Scale.For(sides[u.Seat],Hull.Patrol));
                    int r=(int)Math.Round(right*fit.Right),f=(int)Math.Round(forward*fit.Forward);
                    int px=u.MapX+(u==fs ? f : r),py=u.MapY+(u==fs ? r : -f);
                    int z=CurrentPassages.Grade(u.MapX,u.MapY)+(int)Math.Round(up*fit.Up);
                    var ray=new RidgeFlightSweep.Segment(px,py,z,px,py,z);
                    bool found=FirstFlightContact(ray,int.MaxValue,out var hit,out int actor,out var section);
                    CheckFittedSection(section,u,part);
                    if(found!=(part>=0) || actor!=(part<0 ? 0 : u.Id) ||
                        found && (hit.Part!=part || hit.Time!=0 || hit.Elapsed!=0))
                        throw new InvalidOperationException($"Guard {u.Id} ({right},{forward},{up}) expected part {part}, got {actor}/{hit.Part}");
                }
                Point(fs,0,0,570,0); // Two overlapping supports choose the first.
                Point(fs,0,510,580,1);
                Point(fs,0,620,575,2);
                Point(fs,0,698,570,3);
                Point(fs,0,688,570,4);
                Point(fs,0,560,570,-1);
                Point(fs,20,698,570,-1);
                Point(fs,0,0,150,-1);
                Point(cu,0,0,740,0);
                Point(cu,0,450,740,0); // The bow belongs to the continuous shell.
                Point(cu,210,-620,940,2);
                Point(cu,190,0,740,0);
                Point(cu,210,0,740,-1);
                Point(cu,0,0,150,-1);
            }
            finally { EnterPhase(RidgePhase.Idle); }
            Console.WriteLine("PASS staged fitted Guard sections, part ties, nose, saddle and empty gaps");
        }

        // Deliberately staged straight rays through exposed solid material.
        // These are independent fitted-mm section measurements (stock and
        // the anisotropic edit above), not launches or damage claims. Recut
        // with the native flight-plate controls after any fit or rig change.
        internal void CheckBraceSections(int fsId,int cuId,bool resized)
        {
            var fs=Find(fsId)!;
            var cu=Find(cuId)!;
            FlightSection prior=default;
            void Posture(FieldOp op)
            {
                Scenario.Order(this,fs.Seat,new Directive(Maneuver.Operate,fs.Id,(int)op));
                Scenario.Order(this,cu.Seat,new Directive(Maneuver.Operate,cu.Id,(int)op));
            }

            void Cut(bool deployed,bool rotated=false)
            {
                using var staged=new Scenario.Edit(this);
                foreach(var unit in new[]{fs,cu})
                {
                    if(unit.Detail.Deployed!=deployed) throw new InvalidOperationException("Missing Guard posture");
                    unit.SetFacing(rotated ? 707 : 0,rotated ? -707 : -1000);
                    if(rotated && deployed)
                    {
                        var d=unit.Detail;
                        d.DamagedBraces=GuardBrace.Both;
                        unit.Detail=d;
                    }
                }
                EnterPhase(RidgePhase.Travel);
                try
                {
                    BeginFlightContacts();
                    EndFlightContacts();
                    void Probe(Unit u,int side,(int R,int F,int U) a,(int R,int F,int U) b,
                        int distance,bool forward=false,bool empty=false,bool hull=false)
                    {
                        int floor=CurrentPassages.Grade(u.MapX,u.MapY);
                        (int X,int Y,int Z) World((int R,int F,int U) v)
                        {
                            int r=side*v.R,f=v.F;
                            int dx=rotated ? (int)Math.Round((r+f)/Math.Sqrt(2)) : r;
                            int dy=rotated ? (int)Math.Round((r-f)/Math.Sqrt(2)) : -f;
                            return (u.MapX+dx,u.MapY+dy,floor+v.U);
                        }
                        var p=World(a);
                        var q=World(b);
                        var ray=new RidgeFlightSweep.Segment(p.X,p.Y,p.Z,q.X,q.Y,q.Z);
                        bool found=FirstFlightContact(ray,int.MaxValue,out var hit,out int id,out var section,.5);
                        string sample=$"grounded Guard {u.Id} {side} deployed={deployed} rotated={rotated} {a} to {b}";
                        if(empty || !deployed && !hull)
                        {
                            if(found || hit.Found || id!=0 || section.Fit!=null || section.Brace!=GuardBrace.None)
                                throw new InvalidOperationException($"Phantom {sample} hit {id}/{hit.Part}");
                            return;
                        }
                        if(!found || id!=u.Id || section.Ordinal!=hit.Part || hit.Elapsed!=hit.Time*.5)
                            throw new InvalidOperationException($"Missing {sample} hit {id}/{hit.Part}");
                        ValidateFlightSection(u,section);
                        GuardBrace expected=hull ? GuardBrace.None : side<0 ? GuardBrace.Port : GuardBrace.Starboard;
                        double at=forward ? a.F+(b.F-a.F)*hit.Time : a.R+(b.R-a.R)*hit.Time;
                        if(section.Brace!=expected || Math.Abs(at-distance)>(rotated ? 3 : 1))
                            throw new InvalidOperationException($"{sample} expected {expected}/{distance}, got {section.Brace}/{at}");
                        if(hull) return;
                        if(u==cu) prior=section;
                        var packed=Scale.FlightPlate(sides[u.Seat],Hull.Patrol,false)!;
                        RejectFlightProbe(()=>section.Validate(packed),"deployed support as chassis");
                        if(section.Fit!.Radius<Math.Sqrt((a.R+(b.R-a.R)*hit.Time)*(a.R+(b.R-a.R)*hit.Time)+
                            (a.F+(b.F-a.F)*hit.Time)*(a.F+(b.F-a.F)*hit.Time)))
                            throw new InvalidOperationException("Support outside the flight grid radius");
                    }

                    for(int side=-1;side<=1;side+=2)
                    {
                        // Each transverse cut crosses both sides. The nearer
                        // one wins even when its ordinal follows the other.
                        Probe(fs,side,(1200,0,235),(-1200,0,235),resized ? 394 : 405);
                        Probe(cu,side,(1200,444,720),(-1200,444,720),resized ? 537 : 489);
                        Probe(cu,side,(480,1200,720),(480,0,720),resized ? 473 : 448,forward:true);
                        Probe(fs,side,(1200,100,235),(0,100,235),0,empty:true);
                        Probe(cu,side,(1200,0,720),(0,0,720),0,empty:true);
                        if(!deployed) continue;
                        Probe(fs,side,(1200,100,198),(-1200,-100,302),resized ? 395 : 407);
                        // Reverse the same oblique cut. Starting in the
                        // chassis must never attribute damage to a brace.
                        Probe(fs,side,(700,0,130),(0,0,450),resized ? 353 : 361);
                        Probe(fs,side,(0,0,450),(700,0,130),0,hull:true);
                        Probe(cu,side,(600,560,730),(0,0,631),resized ? 495 : 482);
                        Probe(cu,side,(0,0,631),(600,560,730),0,hull:true);
                    }
                }
                finally { EnterPhase(RidgePhase.Idle); }
            }

            Cut(false);
            Posture(FieldOp.Deploy);
            Cut(true);
            Cut(true,rotated:true);
            Posture(FieldOp.Pack);
            Cut(false,rotated:true);
            RejectFlightProbe(()=>ValidateFlightSection(cu,prior),"stale brace after packing");
            Console.WriteLine($"PASS staged grounded Guard supports, both sides, first contact, pack, scaled={resized}");
        }

        // Project measured native cuts onto the selected survey. Keep the
        // declared solids and gaps fixed when the slope or rig scale changes.
        internal void CheckGroundStroke(int cross,int steep,int flat,int wardId,int bowId,bool resized)
        {
            var slope=Find(cross)!;
            var bank=Find(steep)!;
            var apron=Find(flat)!;
            var ward=Find(wardId)!;
            var bow=Find(bowId)!;
            foreach(bool up in new[]{true,false})
            {
                var op=up ? FieldOp.Deploy : FieldOp.Pack;
                foreach(int id in new[]{cross,steep,flat})
                    Scenario.Order(this,0,new Directive(Maneuver.Operate,id,(int)op));
                foreach(int id in new[]{wardId,bowId})
                    Scenario.Order(this,1,new Directive(Maneuver.Operate,id,(int)op));
                using var staged=new Scenario.Edit(this);
                ward.SetFacing(1000000,0);
                bow.SetFacing(1000,0);
                slope.SetFacing(1000000,592593);
                bank.SetFacing(-1000,0);
                apron.SetFacing(1000000,-592593);
                EnterPhase(RidgePhase.Travel);
                try
                {
                    BeginFlightContacts();
                    EndFlightContacts();
                    void Probe(Unit target,Segment shot,int part,GuardBrace hand=GuardBrace.None,double? entry=null)
                    {
                        int x=target.MapX,y=target.MapY,z=CurrentPassages.Grade(x,y);
                        var fit=new GuardOracle(Scale.For(sides[target.Seat],Hull.Patrol));
                        var hull=fit.Sweep(shot,target,x,y,z,z,1,CurrentPassages);
                        if(hand==GuardBrace.None && (hull.Found ? hull.Part : -1)!=part)
                            throw new InvalidOperationException($"Invalid native witness {part} on {target.Id}: {hull.Part}");
                        bool found=FirstFlightContact(shot,int.MaxValue,out var hit,out int id,out var section);
                        if(part<0)
                        {
                            if(found || hit.Found || id!=0 || section.Fit!=null)
                                throw new InvalidOperationException($"Unexpected contact {id}/{hit.Part} at {shot.X},{shot.Y}");
                            return;
                        }
                        double time=entry??hull.Time;
                        if(!found || id!=target.Id || section.Ordinal!=part || section.Brace!=hand ||
                            Math.Abs(hit.Time-time)>(entry.HasValue ? 1e-5 : 1e-9))
                            throw new InvalidOperationException($"Guard {target.Id} expected {part}/{hand} at {time}, got {id}/{hit.Part}/{section.Brace} at {hit.Time}, resized={resized}");
                        ValidateFlightSection(target,section);
                    }
                    foreach(var target in new[]{slope,bank,apron,ward,bow})
                    {
                        var size=Scale.For(sides[target.Seat],Hull.Patrol);
                        var fit=new GuardOracle(size);
                        int x=target.MapX,y=target.MapY,z=CurrentPassages.Grade(x,y);
                        int bearing=FlightBearing(target.FaceX,target.FaceY);
                        var deck=new GuardDeck(CurrentPassages,size,x,y,bearing);
                        (int X,int Y,int Z) World(double r,double f,double h)
                        {
                            var p=deck.World(r,f,h);
                            return (x+(int)Math.Round(p.X),y+(int)Math.Round(p.Y),z+(int)Math.Round(p.Z));
                        }
                        void Plate((int R,int F,int U) a,(int R,int F,int U) b,int part)
                        {
                            var p=World(a.R*fit.Right,a.F*fit.Forward,a.U*fit.Up);
                            var q=World(b.R*fit.Right,b.F*fit.Forward,b.U*fit.Up);
                            Probe(target,new Segment(p.X,p.Y,p.Z,q.X,q.Y,q.Z),part);
                        }
                        if(target.Seat==1)
                        {
                            // Native saddle above the continuous shell. Test
                            // waist indentation, keel gap, chamfer, entry and
                            // retreat, including a ray starting in material.
                            Plate((0,0,200),(0,0,1150),0);
                            Plate((0,0,1150),(0,0,200),2);
                            Plate((0,1200,740),(0,-350,740),0);
                            Plate((215,-60,740),(215,-25,740),-1);
                            Plate((0,-60,580),(0,-25,580),-1);
                            Plate((192,-50,600),(192,-40,600),-1);
                            Plate((215,-45,740),(215,-250,740),0);
                            Plate((215,-250,740),(215,-45,740),0);
                            continue;
                        }
                        Plate((0,0,200),(0,0,920),0);
                        Plate((0,570,570),(0,555,570),-1);
                        // The native shin has two rails and an open middle.
                        // Compute the pin and the grounded heel independently,
                        // then cut each rail normally at half its actual run.
                        foreach(int side in new[]{-1,1})
                        {
                            double gauge=Math.Min(fit.Right,fit.Forward);
                            double hip=side*322*fit.Right,foot=side*665*fit.Right,rim=108*gauge;
                            double height=440*fit.Up;
                            double Rise(double r,double f)
                            {
                                var p=deck.World(r,f,0);
                                return CurrentPassages.Grade(x+(int)Math.Round(p.X),y+(int)Math.Round(p.Y))-z-p.Z;
                            }
                            double lift=Math.Max(Rise(foot,0),Math.Max(Math.Max(Rise(foot-rim,0),Rise(foot+rim,0)),
                                Math.Max(Rise(foot,-rim),Rise(foot,rim))));
                            var shift=deck.Local(0,0,lift);
                            double dr=foot-hip+shift.R,df=shift.F,du=70*gauge-height+shift.U;
                            double norm=Math.Sqrt(dr*dr+du*du);
                            (int X,int Y,int Z) Rail(double offset) =>
                                World(hip+.5*dr-offset*gauge*du/norm,.5*df,height+.5*du+offset*gauge*dr/norm);
                            double Across((int X,int Y,int Z) point)
                            {
                                var p=deck.Local(point.X-x,point.Y-y,point.Z-z);
                                return ((p.U-height)*dr-(p.R-hip)*du)/(gauge*norm);
                            }
                            var gap=Rail(0);
                            Probe(target,new Segment(gap.X,gap.Y,gap.Z,gap.X,gap.Y,gap.Z),-1);
                            foreach(int rail in new[]{-1,1})
                            {
                                var p=Rail(rail*95);
                                var q=Rail(rail*48);
                                var shot=new Segment(p.X,p.Y,p.Z,q.X,q.Y,q.Z);
                                if(!up) { Probe(target,shot,-1); continue; }
                                double t=(rail*67-Across(p))/(Across(q)-Across(p));
                                int part=5+(side<0 ? 0 : 4)+(rail<0 ? 0 : 1);
                                Probe(target,shot,part,side<0 ? GuardBrace.Port : GuardBrace.Starboard,t);
                            }
                        }
                    }
                    foreach(var target in new[]{ward,slope})
                    {
                        var fit=Scale.FlightPlate(sides[target.Seat],Hull.Patrol,false,up)!;
                        foreach(ref readonly var p in fit.Sections)
                        {
                            // Any yaw and tread rotation must fit the grid,
                            // including a high corner outside the yaw circle.
                            double r=Math.Max(Math.Abs(p.Left),Math.Abs(p.Right));
                            double f=Math.Max(Math.Abs(p.Rear),Math.Abs(p.Nose));
                            if(fit.GroundRadius<Math.Sqrt(r*r+f*f+p.High*p.High))
                                throw new InvalidOperationException("Inclined Guard outside flight candidate radius");
                        }
                    }
                }
                finally { EnterPhase(RidgePhase.Idle); }
            }
        }

        private static void RejectFlightProbe(Action operation,string why)
        {
            try { operation(); }
            catch(InvalidOperationException) { return; }
            catch(ArgumentOutOfRangeException) { return; }
            throw new InvalidOperationException("Accepted "+why);
        }

        // Deliberately overlapping stationary inputs isolate rank ties
        // and installed storage. They are not legal deployment examples.
        internal void CheckFlightBounds(int source,int ally)
        {
            using var staged=new Scenario.Edit(this);
            var original=units.Select(u=>u.Id).ToHashSet();
            var from=Find(source)!;
            var at=Find(ally)!;
            int x=at.MapX,y=at.MapY,z=CurrentPassages.Grade(x,y)+new GuardOracle(Scale.For(sides[at.Seat],at.Kind)).Mid;
            var ray=new RidgeFlightSweep.Segment(x,y,z,x,y,z);
            try
            {
                while(units.Count<RidgeCapacity.Contacts-1) RidgeAdd(1,Hull.Worker,(from.MapX,from.MapY));
                var last=RidgeAdd(0,Hull.Patrol,(x,y));
                EnterPhase(RidgePhase.Travel);
                BeginFlightContacts();
                EndFlightContacts();
                if(!FirstFlightContact(ray,source,out var tie,out int winner,out _) || winner!=ally || tie.Time!=0 ||
                    !FirstFlightContact(ray,ally,out var end,out int tail,out _) || tail!=last.Id || end.Time!=0)
                    throw new InvalidOperationException("Lost flight rank tie or last installed slot");
                RidgeAdd(1,Hull.Worker,(from.MapX,from.MapY));
                RejectFlightProbe(()=>FirstFlightContact(ray,ally,out _,out _,out _),"changed flight membership");
                EnterPhase(RidgePhase.Idle);
                EnterPhase(RidgePhase.Travel);
                RejectFlightProbe(BeginFlightContacts,"oversized flight roster");
            }
            finally
            {
                EnterPhase(RidgePhase.Idle);
                units.RemoveAll(u=>!original.Contains(u.Id));
            }
            EnterPhase(RidgePhase.Travel);
            try
            {
                BeginFlightContacts();
                EndFlightContacts();
                if(FirstFlightContact(ray,ally,out var hit,out int stale,out _) || hit.Found || stale!=0)
                    throw new InvalidOperationException("Retired flight body survived a smaller rebuild");
            }
            finally { EnterPhase(RidgePhase.Idle); }
            Console.WriteLine($"PASS flight rank ties, {RidgeCapacity.Contacts} contacts, overflow, reset and fractional expiry");
        }

        // The grid owner risks losing an early crossing at a cell seam or
        // borrowing post-travel point masks. For short, bounded probes scan
        // every live body separately, including the final rank. Revisit the
        // analytic edge controls if the discrete hull-axis model changes.
        internal void CheckFlightCut(int source=0,int ally=0,int tower=0)
        {
            bool formation=source==0;
            if(formation)
            {
                int count=CandidateGrid.MinRoster+1;
                if(StageMarchingLines(count,false)!=count) throw new InvalidOperationException("Missing flight march");
                source=units[0].Id;
            }
            using var staged=new Scenario.Edit(this);
            if(!formation) Find(ally)!.SetFacing(0,-1000);
            var starts=units.Select(u=>(u.Id,X:u.MapX,Y:u.MapY)).ToArray();
            int probes=0,movers=0,pruned=0;
            try
            {
                EnterPhase(RidgePhase.Travel);
                RejectFlightProbe(EndFlightContacts,"end without motion inputs");
                BeginFlightContacts();
                RejectFlightProbe(BeginFlightContacts,"recapture during travel");
                RejectFlightProbe(()=>FirstFlightContact(default,source,out _,out _,out _),"unfinished motion");
                RidgeTravel();
                EndFlightContacts();
                RejectFlightProbe(EndFlightContacts,"duplicate travel seal");
                EnterPhase(RidgePhase.Combat);
                PrepareCandidates(RidgePhase.Combat);
                var field=CurrentPassages;

                RidgeFlightSweep.Hit Probe(RidgeFlightSweep.Segment s,int owner,string label,int? expected=null,double? time=null,double duration=1)
                {
                    var result=RidgeFlightSweep.Terrain(s,field,out var first);
                    if(result==TerrainResult.Unsupported) throw new InvalidOperationException("Invalid fixture "+label);
                    first=first.FromSegment(duration);
                    int id=first.Found ? -1 : 0;
                    for(int i=0;i<starts.Length;i++)
                    {
                        var u=units[i];
                        var (key,x,y)=starts[i];
                        if(u.Id!=key) throw new InvalidOperationException("Reordered flight input");
                        if(u.Id==owner || u.Health<=0) continue;
                        var side=sides[u.Seat];
                        var size=Scale.For(side,u.Kind);
                        int z=field.Grade(x,y),endZ=field.Grade(u.MapX,u.MapY);
                        RidgeFlightSweep.Hit sample;
                        if(u.Kind==Hull.Patrol)
                            sample=new GuardOracle(size).Sweep(s,u,x,y,z,endZ,duration,field);
                        else
                            RidgeFlightSweep.Actor(s,RidgeBody.From(u.Kind,x,y,u.Heading,u.FaceX,u.FaceY,side,Scale),
                                u.MapX-x,u.MapY-y,z,endZ,size.Height,out sample,duration);
                        if(!sample.Found || first.Found && sample.Elapsed>=first.Elapsed) continue;
                        first=sample; id=key;
                    }
                    bool found=FirstFlightContact(s,owner,out var at,out int actual,out var section,duration);
                    if(actual<=0 && section.Fit!=null)
                        throw new InvalidOperationException($"{label} fitted terrain or miss");
                    // Only the independent inverse-fit comparison allows
                    // floating error. Occupancy, rank and part stay exact.
                    static bool Same(double a,double b)=>Math.Abs(a-b)<=1e-12;
                    if(found!=first.Found || found!=at.Found || id!=actual || !Same(at.Time,first.Time) ||
                        !Same(at.Elapsed,first.Elapsed) || at.Part!=first.Part || expected.HasValue && actual!=expected ||
                        time.HasValue && !Same(at.Time,time.Value))
                        throw new InvalidOperationException($"{label} expected {expected}@{time:R}, exhaustive {id}@{first.Time:R}/{first.Part}, indexed {actual}@{at.Time:R}/{at.Part}");
                    probes++;
                    return at;
                }

                foreach(var start in starts)
                {
                    var u=Find(start.Id)!;
                    if(u.Kind!=Hull.Patrol) continue;
                    if(u.MapX!=start.X || u.MapY!=start.Y) movers++;
                    var size=Scale.For(sides[u.Seat],u.Kind);
                    int z=field.Grade(start.X,start.Y)+new GuardOracle(size).Mid;
                    int r=Scale.Sweep(u.Kind);
                    // No implicit target or source lookup. A launched round
                    // can outlive its owner. This invalid ID is deliberately absent.
                    var frame=new GuardDeck(field,size,start.X,start.Y,FlightBearing(u.FaceX,u.FaceY));
                    var core=frame.World(0,0,new GuardOracle(size).Mid);
                    int cx=start.X+(int)Math.Round(core.X),cy=start.Y+(int)Math.Round(core.Y);
                    int cz=field.Grade(start.X,start.Y)+(int)Math.Round(core.Z);
                    Probe(new Segment(cx,cy,cz,cx,cy,cz),int.MaxValue,"occupied rank",u.Id,0);
                    var shortRay=new RidgeFlightSweep.Segment(start.X-r,start.Y,z,u.MapX+r,u.MapY,z);
                    Probe(shortRay,source,"forward");
                    Probe(new RidgeFlightSweep.Segment(shortRay.TX,u.MapY,z,shortRay.X,start.Y,z),source,"reverse");
                    Probe(new RidgeFlightSweep.Segment(start.X,start.Y-r,z,u.MapX,u.MapY+r,z),source,"transverse");
                    var ranks=new CandidateRows(flightContacts!.Grid.FlightRows(shortRay),units.Count);
                    int visited=0;
                    while(ranks.Next()>=0) visited++;
                    if(visited==0 || visited>units.Count) throw new InvalidOperationException("Invalid flight grid occupancy");
                    if(visited<units.Count) pruned++;
                }
                if(movers==0 || pruned==0) throw new InvalidOperationException("Missing movement or broad rejection");

                if(!formation)
                {
                    var lane=starts.Single(p=>p.Id==ally);
                    var u=Find(ally)!;
                    var victim=Find(tower)!;
                    int x=lane.X,y=lane.Y,d=u.MapX-x;
                    var size=Scale.For(sides[u.Seat],u.Kind);
                    // Cross below the second FS support. At this height
                    // only the first core has material along the centre.
                    var fit=new GuardOracle(size);
                    double half=460*fit.Forward,w=225*fit.Right;
                    int baseZ=field.Grade(x,y),z=baseZ+(int)Math.Round(510*fit.Up);
                    if(d<4 || d>=half || u.MapY!=y || u.FaceX<=0 || u.FaceY!=0 || !CombatBody(u).Core.Contains(u.MapX,y) ||
                        CombatBody(u).Core.Contains(u.MapX,y+1))
                        throw new InvalidOperationException($"Expected eastbound instant point, got {d},{u.MapY-y} facing {u.FaceX},{u.FaceY}");
                    var deck=new GuardDeck(field,size,x,y,FlightBearing(u.FaceX,u.FaceY));
                    int dz=field.Grade(x+d,y)-baseZ;
                    int radius=(int)Math.Ceiling(2*w);
                    // Offset a cross-cut by half of the actual displacement.
                    // The end pose alone misses the early trailing contact.
                    // The starting pose alone misses the late leading one.
                    Segment Cut(int end,int start,int finish)
                    {
                        var p=deck.World(start,end*half,510*fit.Up);
                        var q=deck.World(finish,end*half,510*fit.Up);
                        return new Segment(x+(int)Math.Round(p.X+d*.5),y+(int)Math.Round(p.Y),
                            baseZ+(int)Math.Round(p.Z+dz*.5),x+(int)Math.Round(q.X+d*.5),
                            y+(int)Math.Round(q.Y),baseZ+(int)Math.Round(q.Z+dz*.5));
                    }
                    var rear=Cut(-1,-2*radius,0);
                    var nose=Cut(1,-2*radius,0);
                    var early=Probe(Cut(-1,-radius,radius),source,"departing edge",ally);
                    var reverse=Probe(Cut(-1,radius,-radius),source,"reversed edge",ally);
                    Probe(rear,source,"moved away",0);
                    var late=Probe(nose,source,"approaching edge",ally);
                    Probe(nose,source,"expired before arrival",0,duration:.25);
                    var shortHit=Probe(rear,source,"early trailing edge",ally,duration:.25);
                    if(early.Time is <=0 or >=.5 || reverse.Time is <=0 or >=.5 ||
                        late.Time is <=.5 or >=1 || shortHit.Elapsed is <=0 or >=.25)
                        throw new InvalidOperationException("Guard contact escaped the expected movement interval");
                    // Intersect the measured right face with a line parallel
                    // to world Y. Carry the complete chassis motion, including
                    // vertical travel, so exactly one mm changes the verdict.
                    var mid=deck.World(0,0,510*fit.Up);
                    int mx=(int)Math.Round(mid.X),mz=(int)Math.Round(mid.Z);
                    int edge=(int)Math.Floor((w-deck.Local(mx,0,mz).R)/deck.Local(0,1,0).R);
                    Segment Along(int across)=>new Segment(x+mx,y+across,baseZ+mz,x+mx+d,y+across,baseZ+mz+dz);
                    Probe(Along(edge),source,"last occupied mm",ally,0);
                    Probe(Along(edge+1),source,"first empty mm",0);
                    var low=deck.World(0,0,150*fit.Up);
                    int ax=x+(int)Math.Round(low.X),ay=y+(int)Math.Round(low.Y),az=baseZ+(int)Math.Round(low.Z);
                    Probe(new Segment(ax,ay,az,ax+d,ay,az+dz),source,"leg gap",0);
                    Probe(Along(edge+size.HalfX+1),source,"outside width",0);
                    int high=Math.Max(baseZ,baseZ+dz)+size.Height+1;
                    Probe(new Segment(x,y,high,x+d,y,high),source,"one mm high",0);
                    int far=field.Grade(victim.MapX,y)+Scale.For(sides[victim.Seat],victim.Kind).Height/4;
                    // Pass through the occupied core on the way to the
                    // tower. A line through empty clearance cannot occlude it.
                    int run=(int)Math.Ceiling(2*half),centre=baseZ+fit.Mid;
                    int launch=centre-(int)Math.Round((double)(far-centre)*run/(victim.MapX-x));
                    var line=new RidgeFlightSweep.Segment(x-run,y,launch,victim.MapX,y,far);
                    Probe(line,source,"ally occludes enemy",ally);
                    Probe(line,ally,"own hull excluded",tower);
                    Probe(new RidgeFlightSweep.Segment(x,y,baseZ-1,x,y,z),source,"buried", -1,0);
                    Probe(new RidgeFlightSweep.Segment(x,y,z,x,y,z),ally,"source only",0);
                }

                var outside=new RidgeFlightSweep.Segment(RidgeLayout.OriginX,field.Top-1,0,RidgeLayout.OriginX,field.Bottom,0);
                RejectFlightProbe(()=>FirstFlightContact(outside,source,out _,out _,out _),"outside survey");
                var watch=units[0];
                var valid=new RidgeFlightSweep.Segment(watch.MapX,watch.MapY,0,watch.MapX,watch.MapY,0);
                RejectFlightProbe(()=>FirstFlightContact(valid,0,out _,out _,out _),"invalid source");
                foreach(double bad in DuelChecks.BadFlightDurations)
                    RejectFlightProbe(()=>FirstFlightContact(valid,source,out _,out _,out _,bad),"invalid flight duration");
                double original=watch.X;
                watch.X+=1;
                watch.X=original;
                RejectFlightProbe(()=>FirstFlightContact(valid,source,out _,out _,out _),"reversed position edit");
                Console.WriteLine($"PASS staged flight contacts, {probes} indexed/exhaustive comparisons, {movers} movers, {pruned} local queries pruned");
            }
            finally { EnterPhase(RidgePhase.Idle); }
        }
    }
}
