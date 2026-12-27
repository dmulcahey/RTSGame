#nullable enable
using System;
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

        // Deliberately staged positions. The stock Guard, its attack order,
        // movement, target visibility, cooldown and flight use the real host.
        private static void DockApproach(RidgeConfig rules,int owner,int heading)
        {
            var game=GuardSetup(rules);
            int seat=1-owner;
            var layout=game.View(seat).Layout;
            var sea=layout.Coast!;
            ShoreSite Bank()
            {
                // Prefer the paid ShoreRain quay (ShoreAgreement). On a
                // rotated berth the legal dry area can span survey pieces.
                bool Usable(ShoreSite s)
                {
                    var a=s.At(-18000);
                    var b=s.At(-4000,-16500);
                    return RidgeConvoy.Fits(layout,Hull.Patrol,a.X,a.Y) &&
                        RidgeConvoy.Fits(layout,Hull.Patrol,b.X,b.Y);
                }
                if(sea.TryDock(-218950,-439000,out var quay,heading:heading) && Usable(quay)) return quay;
                foreach(var edge in sea.Shores)
                {
                    if(edge.DY!=-1) continue;
                    for(int i=15001;i<edge.Length-15000;i+=1447)
                    {
                        var p=edge.At(i);
                        if(sea.TryDock(p.X,p.Y,out var s,heading:heading) && Usable(s)) return s;
                    }
                }
                throw new InvalidOperationException($"No dry Dock approach bank {owner}/{heading}");
            }
            var shore=Bank();
            var start=shore.At(-18000);
            int dock=game.StageScaleActor(owner,Hull.Dock,(shore.X,shore.Y),heading);
            int gun=game.StageScaleActor(seat,Hull.Patrol,start);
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
            FinishGuard(game,1);
            var hit=GuardTrace(game.View(seat),gun,dock);
            Require(hit.Damage>0 && Actor(game,owner,dock).Health==target.Health-hit.Damage,
                $"{label} failed to strike material");
            Console.WriteLine($"PASS staged {label} via {first.TargetX},{first.TargetY}, fired at {arrived.X},{arrived.Y}");
            if(owner!=0 || heading!=0) return;
            // The same straight setup is already in range of the original
            // dry apron. Its command still produces one instantaneous hit.
            var original=ScaleBattle(rules,map:layout);
            int priorDock=original.StageScaleActor(owner,Hull.Dock,(shore.X,shore.Y),heading);
            int priorGun=original.StageScaleActor(seat,Hull.Patrol,start);
            Order(original,seat,Maneuver.Attack,priorGun,priorDock);
            original.Step();
            Require(At(Actor(original,seat,priorGun),start) &&
                original.View(seat).Events.Any(e=>e.Source==priorGun && e.Target==priorDock &&
                    e.Phase==RidgeEventPhase.Instant),$"{label} changed original approach");
        }

        // Staged contact cuts, not a launch, damage or performance claim.
        // Use the real scale, march commands, travel writer and combat grid.
        internal static void FlightContacts()
        {
            CheckClosedExpiry();
            CheckFlightDurations();
            var rules=Preset((GridField("fog"),0));
            var prior=RidgeMap.Generate(68231).WithFrontier(true,true).WithCoast().WithBights();
            ScaleBattle(rules,map:prior).CheckLegacyFlightCut();
            var game=ScaleBattle(rules,map:prior.WithRelief());
            const int spacing=5000;
            var lot=ScaleLot(game,Hull.Tower,spacing*3);
            var origin=lot.ToWorld(-lot.LocalHalfX-spacing*3,0);
            int source=game.StageScaleActor(0,Hull.Patrol,origin,hold:true);
            int tower=game.StageScaleActor(1,Hull.Tower,(lot.X,lot.Y),hold:true);
            int ally=game.StageScaleActor(0,Hull.Patrol,(origin.X+spacing,origin.Y),hold:true);
            March(game,0,ally,(origin.X+spacing*2,origin.Y));
            game.CheckFlightCut(source,ally,tower);
            game.CheckFlightBounds(source,ally);

            // Anisotropic test fit only. A cached stock section or a
            // clearance box would give the wrong occupied native volume.
            var board=prior.WithRelief();
            RidgeScaleEdit Resize(Side side)
            {
                var s=board.Scale.For(side,Hull.Patrol);
                return new RidgeScaleEdit(s.Key,s.Width*95/100,s.Depth*110/100,s.Height*107/100);
            }
            var changed=board.Scale.With(Resize(Side.FarShore),Resize(Side.Custodians));
            var fitted=ScaleBattle(rules,map:board.WithScale(changed));
            var centre=ScaleLot(fitted,Hull.Tower,spacing);
            fitted.CheckGuardSections(centre.X,centre.Y,spacing);

            // The same parked positions and accepted posture orders must
            // expose the separate receivers only under the opt-in profile.
            void Braces(RidgeCombatRules profile,bool resized=false)
            {
                var b=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,rules,
                    survey:resized ? board.WithScale(changed) : board,combatRules:profile);
                Scenario.Order(b,0,Ready);
                Scenario.Order(b,1,Ready);
                b.StageScaleDuel();
                int fs=b.StageScaleActor(0,Hull.Patrol,(centre.X,centre.Y),hold:true);
                int cu=b.StageScaleActor(1,Hull.Patrol,(centre.X-spacing,centre.Y),hold:true);
                b.CheckBraceSections(fs,cu,resized);
            }
            Braces(RidgeCombatRules.Transit);
            Braces(RidgeCombatRules.Braced);
            Braces(RidgeCombatRules.Braced,true);

            // Use the actual foreland relief rather than a flat scale lot.
            foreach(var profile in new[]{RidgeCombatRules.Braced,RidgeCombatRules.Grounded})
            foreach(bool resized in new[]{false,true})
            {
                var land=prior.WithForeland();
                var g=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,rules,
                    survey:resized ? land.WithScale(changed) : land,combatRules:profile);
                Scenario.Order(g,0,Ready);
                Scenario.Order(g,1,Ready);
                g.StageScaleDuel();
                int cross=g.StageScaleActor(0,Hull.Patrol,(-246700,-414250),hold:true);
                int steep=g.StageScaleActor(0,Hull.Patrol,(-207900,-410525),hold:true);
                int flat=g.StageScaleActor(0,Hull.Patrol,(-205200,-412125),hold:true);
                int ward=g.StageScaleActor(1,Hull.Patrol,(-244060,-417770),hold:true);
                int bow=g.StageScaleActor(1,Hull.Patrol,(-209500,-412125),hold:true);
                g.CheckGroundStroke(cross,steep,flat,ward,bow,resized);
            }

            var compact=RidgeMap.Generate(615,true).WithFrontier(true,true).WithCoast().WithBights().WithRelief();
            ScaleBattle(rules,map:compact).CheckFlightCut();
            for(int seat=0;seat<2;seat++) GuardSetup(rules).CheckDockSections(seat,rules);
            for(int seat=0;seat<2;seat++)
            {
                DockApproach(rules,seat,0);
                DockApproach(rules,seat,seat==0?73:3527);
            }
            global::Checks.LiveGuards();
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
            var sea=layout.Coast!;
            ShoreSite FindPier()
            {
                foreach(var edge in sea.Shores)
                {
                    if(edge.DY!=-1) continue;
                    for(int along=15001;along<edge.Length-15000;along+=1447)
                    {
                        var p=edge.At(along);
                        if(!sea.TryDock(p.X,p.Y,out var s,heading:seat==0?73:3527)) continue;
                        var bank=s.At(-4000,-11829);
                        if(sea.Grade(bank.X,bank.Y)==RidgeCoast.BankHeight) return s;
                    }
                }
                throw new InvalidOperationException($"Missing oblique Dock bearing for seat {seat}");
            }
            var shore=FindPier();
            var dock=RidgeAdd(seat,Hull.Dock,(shore.X,shore.Y),heading:shore.Heading);
            var worker=RidgeAdd(seat,Hull.Worker,shore.Service);
            var gun=RidgeAdd(1-seat,Hull.Patrol,shore.At(-4000,-16000));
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
                    WorldScale=true, Id=actor.Id, Kind=actor.Kind, Seat=actor.Seat,
                    X=x,Y=y,Heading=actor.Heading,FaceX=actor.FaceX,FaceY=actor.FaceY,
                    Health=actor.Health,Maximum=actor.Maximum,BuildTicks=actor.BuildTicks,
                    Faction=sides[actor.Seat],Scale=Scale,Reach=LiveReach(actor)
                };
                var shooter=Visible(gun,pos.X,pos.Y);
                var visible=Visible(dock,dock.MapX,dock.MapY);
                var view=new DuelView { Layout=layout, Config=rules, Seat=gun.Seat,
                    CombatRules=CombatRules }.WithRoster(Participants);
                var original=RidgeTargeting.Line(shooter,visible);
                var cue=RidgeTargeting.Shot(view,shooter,visible);
                var expected=AimSurface(gun.Kind,RidgeBody.Point(pos.X,pos.Y),dock,CombatBody(dock),out _);
                bool farShore=sides[seat]==Side.FarShore;
                int supportDistance=building ? 9471 : farShore ? 8163 : 4671;
                if(Math.Abs(Math.Sqrt(expected.Square)-supportDistance)>3 || !original.Within(layout,shooter.Reach) ||
                    (cue.X,cue.Y,cue.TX,cue.TY)!=(expected.X,expected.Y,expected.TX,expected.TY) ||
                    cue.InReach==building)
                    throw new InvalidOperationException($"Dock report {seat} pending {building} " +
                        $"legacy {Math.Sqrt(original.Square)} fitted {Math.Sqrt(expected.Square)} " +
                        $"reach {shooter.Reach} cue {cue}");
                RidgeOpponent.CheckDockChoice(view,shooter,visible,!building);
                view.CombatRules=RidgeCombatRules.Original;
                var legacy=RidgeTargeting.Shot(view,shooter,visible);
                if(!legacy.InReach || (legacy.TX,legacy.TY)!=(original.TX,original.TY))
                    throw new InvalidOperationException("Original clearance projection changed");
                RidgeOpponent.CheckDockChoice(view,shooter,visible,true);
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
                (155,-488,375,653,822),(100,370,477,700,795),(250,-695,320,907,981)
            };
            internal readonly double Right,Forward,Up;
            private readonly bool far;
            internal GuardOracle(RidgeSize size)
            {
                far=size.Faction==Side.FarShore;
                Right=.75*size.Width/size.SourceWidth;
                Forward=.75*size.Depth/size.SourceDepth;
                Up=.75*size.Height/size.SourceHeight;
            }
            internal int Mid => (int)Math.Round(Up*(far ? 570 : 740));
            internal RidgeFlightSweep.Hit Sweep(RidgeFlightSweep.Segment s,Unit u,int x,int y,
                int z,int endZ,double duration)
            {
                var axes=RidgeHeading.At(RidgeConvoy.Bearing(u.FaceX==0 && u.FaceY==0 ? 1 : u.FaceX,u.FaceY));
                double a=s.X-x,b=s.Y-y;
                double dx=s.TX-s.X-(u.MapX-x)*duration,dy=s.TY-s.Y-(u.MapY-y)*duration;
                double r=(a*axes.SiteCos+b*axes.SiteSin)/Right,f=(a*axes.SiteSin-b*axes.SiteCos)/Forward;
                double dr=(dx*axes.SiteCos+dy*axes.SiteSin)/Right,df=(dx*axes.SiteSin-dy*axes.SiteCos)/Forward;
                double h=(s.Z-z)/Up,dh=(s.TZ-s.Z-(endZ-z)*duration)/Up;
                var parts=far ? Far : Custodian;
                RidgeFlightSweep.Hit best=default;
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
                        (!best.Found || lo<best.Time)) best=new RidgeFlightSweep.Hit(lo,lo*duration,i);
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

        internal void CheckGuardSections(int x,int y,int spacing)
        {
            using var staged=new Scenario.Edit(this);
            var fs=RidgeAdd(0,Hull.Patrol,(x,y));
            var cu=RidgeAdd(1,Hull.Patrol,(x-spacing,y));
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
                Point(cu,0,450,740,1);
                Point(cu,210,-620,940,2);
                Point(cu,190,0,740,-1);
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
            bool enabled=CombatRules.HasBraces();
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
                    if(rotated && enabled && deployed)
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
                    bool exposed=deployed && enabled;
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
                        string sample=$"{CombatRules} Guard {u.Id} {side} deployed={deployed} rotated={rotated} {a} to {b}";
                        if(empty || !exposed && !hull)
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
                        if(!exposed) continue;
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
            if(enabled) RejectFlightProbe(()=>ValidateFlightSection(cu,prior),"stale brace after packing");
            Console.WriteLine($"PASS staged {CombatRules} Guard supports, both sides, first contact, pack, scaled={resized}");
        }

        // Staged cuts through independently projected native rails and deck
        // sections. Reproject after a survey, tread or rig change. Keep both
        // the missing material and the false positive on the old yaw frame.
        internal void CheckGroundStroke(int cross,int steep,int flat,int wardId,int bowId,bool resized)
        {
            bool grounded=CombatRules==RidgeCombatRules.Grounded;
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
                    void Ray(Unit target,int dx,int dy,int low,GuardBrace hand,double stock,double edited)
                    {
                        int x=target.MapX+dx,y=target.MapY+dy;
                        int baseZ=CurrentPassages.Grade(target.MapX,target.MapY);
                        const int drop=800;
                        var segment=new Segment(x,y,baseZ+low+drop,x,y,baseZ+low);
                        bool found=FirstFlightContact(segment,int.MaxValue,out var hit,out int id,out var section);
                        if(!up || hand==GuardBrace.None)
                        {
                            if(found || hit.Found || id!=0 || section.Fit!=null)
                                throw new InvalidOperationException($"Phantom shin {CombatRules} at {x},{y}: {id}");
                            return;
                        }
                        double expected=resized ? edited : stock;
                        double actual=low+drop*(1-hit.Time);
                        if(!found || id!=target.Id || section.Brace!=hand || Math.Abs(actual-expected)>.05)
                            throw new InvalidOperationException($"Shin {CombatRules} at {x},{y} expected {hand}/{expected}, got {id}/{section.Brace}/{actual}");
                        ValidateFlightSection(target,section);
                    }
                    var port=grounded ? GuardBrace.Port : GuardBrace.None;
                    var starboard=grounded ? GuardBrace.Starboard : GuardBrace.None;
                    Ray(slope,241,-292,83,port,113.629,97.909);
                    Ray(slope,-77,349,280,starboard,300.563,288.533);
                    Ray(slope,176,-296,177,grounded ? GuardBrace.None : GuardBrace.Port,304.349,299.684);
                    Ray(bank,157,228,267,port,342.068,342.237);
                    Ray(bank,70,-449,-30,starboard,47.584,46.446);
                    // The uphill deck now intercepts before the shin.
                    if(grounded)
                        Plate(bank,(0,-397,1022),(0,-397,222),resized ? 0 : 1,
                            (1022-(resized ? 528.888 : 471.098))/800);
                    else Ray(bank,0,-397,222,GuardBrace.Starboard,244.005,230.711);
                    Ray(apron,resized ? -166 : -176,resized ? -280 : -296,resized ? 190 : 177,GuardBrace.Port,304.349,324.405);

                    // Measured downhill firing station and unshortened first
                    // tick. These are synthetic sweeps, with no aim or damage
                    // assumptions. The two factions see the same map axes.
                    void Plate(Unit target,(int X,int Y,int Z) a,(int X,int Y,int Z) b,
                        int part,double time,GuardBrace side=GuardBrace.None)
                    {
                        int x=target.MapX,y=target.MapY,z=CurrentPassages.Grade(x,y);
                        var segment=new Segment(x+a.X,y+a.Y,z+a.Z,x+b.X,y+b.Y,z+b.Z);
                        bool found=FirstFlightContact(segment,int.MaxValue,out var hit,out int id,out var section);
                        if(part<0)
                        {
                            if(found || hit.Found || id!=0 || section.Fit!=null)
                                throw new InvalidOperationException($"Unexpected {CombatRules} contact at {a} to {b}: {id}/{hit.Part}");
                            return;
                        }
                        if(!found || id!=target.Id || section.Ordinal!=part || section.Brace!=side ||
                            Math.Abs(hit.Time-time)>2e-6)
                            throw new InvalidOperationException($"{CombatRules} {target.Id} expected {part}/{side} at {time}, got {id}/{hit.Part}/{section.Brace} at {hit.Time}");
                        ValidateFlightSection(target,section);
                    }
                    if(!resized)
                    {
                        bool rail=up && !grounded;
                        Plate(slope,(2192,-3097,-214),(-87,123,445),rail ? 5 : 0,
                            grounded ? .896627424 : rail ? .889237881 : .918809724,
                            rail ? GuardBrace.Port : GuardBrace.None);
                    }
                    // A level deck stops this ray on a side wall. The tilted
                    // deck leaves it clear of both hull and exposed supports.
                    Plate(slope,(355,-1185,450),(-871,879,450),grounded ? -1 : 0,
                        resized ? .433022551 : .429500988);
                    // Upward and downward cuts through the Ward's tilted
                    // chassis. Both shoulder plates remain independently level.
                    Plate(ward,(0,0,200),(0,0,1150),0,grounded
                        ? (resized ? .267191017 : .235820236) : (resized ? .264532064 : .233741243));
                    Plate(ward,(0,0,1150),(0,0,200),2,grounded
                        ? (resized ? .401815579 : .454244771) : (resized ? .496847494 : .543104455));
                    foreach(int hand in new[]{-1,1})
                    {
                        var p=resized ? (521,hand*332,825) : (483,hand*345,771);
                        Plate(ward,p,p,!up ? -1 : hand<0 ? 3 : 8,0,hand<0 ? GuardBrace.Port : GuardBrace.Starboard);
                    }
                    // The measured bow approach crossed the entire
                    // lower body before the inset saddle. First entry, from
                    // the native fixed triangles, wins in both postures. The
                    // earlier profile still uses its level nose section.
                    Plate(bow,(3448,0,385),(-550,0,524),grounded ? 0 : 1,grounded
                        ? (resized ? .839796505 : .823119350) : (resized ? .734981410 : .746567756));
                    if(grounded)
                    {
                        // Reject a filled waist, the open gap under the keel
                        // and a glancing pass beside the folded chine.
                        // Approach and retreat through the adjacent solid face.
                        if(resized)
                        {
                            Plate(bow,(-252,-4,472),(-169,-12,518),-1,0);
                            Plate(bow,(82,-143,391),(-318,-113,243),-1,0);
                            Plate(bow,(155,13,540),(177,21,538),-1,0);
                            Plate(bow,(155,26,558),(158,-13,543),0,.297665420);
                            Plate(bow,(158,-13,543),(155,26,558),0,0);
                        }
                        else
                        {
                            Plate(bow,(-241,16,447),(-166,9,490),-1,0);
                            Plate(bow,(66,-134,364),(-295,-106,225),-1,0);
                            Plate(bow,(128,33,512),(149,41,511),-1,0);
                            Plate(bow,(129,48,529),(131,7,514),0,.313891620);
                            Plate(bow,(131,7,514),(129,48,529),0,0);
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

        internal void CheckLegacyFlightCut()
        {
            EnterPhase(RidgePhase.Travel);
            try { RejectFlightProbe(BeginFlightContacts,"historical survey flight cut"); }
            finally { EnterPhase(RidgePhase.Idle); }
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

                void Probe(RidgeFlightSweep.Segment s,int owner,string label,int? expected=null,double? time=null,double duration=1)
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
                            sample=new GuardOracle(size).Sweep(s,u,x,y,z,endZ,duration);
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
                    Probe(new RidgeFlightSweep.Segment(u.MapX,u.MapY,z,u.MapX,u.MapY,z),int.MaxValue,"occupied rank",u.Id,0);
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
                    int back=x-(int)Math.Round(half)+d/2,front=x+(int)Math.Round(half)+d/2;
                    int radius=(int)Math.Ceiling(2*w);
                    double early=(radius-w)/(2*radius),late=1-w/(2*radius);
                    // Final pose alone misses the first crossing. The initial
                    // pose alone hits the late miss and misses the leading edge.
                    Probe(new RidgeFlightSweep.Segment(back,y-radius,z,back,y+radius,z),source,"departing edge",ally,early);
                    Probe(new RidgeFlightSweep.Segment(back,y+radius,z,back,y-radius,z),source,"reversed edge",ally,early);
                    Probe(new RidgeFlightSweep.Segment(back,y-2*radius,z,back,y,z),source,"moved away",0);
                    Probe(new RidgeFlightSweep.Segment(front,y-2*radius,z,front,y,z),source,"approaching edge",ally,late);
                    Probe(new RidgeFlightSweep.Segment(front,y-2*radius,z,front,y,z),source,"expired before arrival",0,duration:.25);
                    Probe(new RidgeFlightSweep.Segment(back,y-2*radius,z,back,y,z),source,"early trailing edge",ally,late,.25);
                    int edge=y+(int)Math.Floor(w);
                    Probe(new RidgeFlightSweep.Segment(x,edge,z,x+d,edge,z),source,"last occupied mm",ally,0);
                    Probe(new RidgeFlightSweep.Segment(x,edge+1,z,x+d,edge+1,z),source,"first empty mm",0);
                    int gap=baseZ+(int)Math.Round(150*fit.Up);
                    Probe(new RidgeFlightSweep.Segment(x-radius,y,gap,x+d+radius,y,gap),source,"leg gap",0);
                    Probe(new RidgeFlightSweep.Segment(x,y+size.HalfX+1,z,x+d,y+size.HalfX+1,z),source,"one mm wide",0);
                    int high=Math.Max(baseZ,field.Grade(x+d,y))+size.Height+1;
                    Probe(new RidgeFlightSweep.Segment(x,y,high,x+d,y,high),source,"one mm high",0);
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
