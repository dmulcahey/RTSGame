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

            var compact=RidgeMap.Generate(615,true).WithFrontier(true,true).WithCoast().WithBights().WithRelief();
            ScaleBattle(rules,map:compact).CheckFlightCut();
            global::Checks.LiveGuards();
        }
    }

    public sealed partial class Duel
    {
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
            int x=at.MapX,y=at.MapY,z=CurrentPassages.Grade(x,y)+1;
            var ray=new RidgeFlightSweep.Segment(x,y,z,x,y,z);
            try
            {
                while(units.Count<RidgeCapacity.Contacts-1) RidgeAdd(1,Hull.Worker,(from.MapX,from.MapY));
                var last=RidgeAdd(0,Hull.Patrol,(x,y));
                EnterPhase(RidgePhase.Travel);
                BeginFlightContacts();
                EndFlightContacts();
                if(!FirstFlightContact(ray,source,out var tie,out int winner) || winner!=ally || tie.Time!=0 ||
                    !FirstFlightContact(ray,ally,out var end,out int tail) || tail!=last.Id || end.Time!=0)
                    throw new InvalidOperationException("Lost flight rank tie or last installed slot");
                RidgeAdd(1,Hull.Worker,(from.MapX,from.MapY));
                RejectFlightProbe(()=>FirstFlightContact(ray,ally,out _,out _),"changed flight membership");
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
                if(FirstFlightContact(ray,ally,out var hit,out int stale) || hit.Found || stale!=0)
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
                RejectFlightProbe(()=>FirstFlightContact(default,source,out _,out _),"unfinished motion");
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
                    int id=first.Found ? -1 : 0;
                    for(int i=0;i<starts.Length;i++)
                    {
                        var u=units[i];
                        var (key,x,y)=starts[i];
                        if(u.Id!=key) throw new InvalidOperationException("Reordered flight input");
                        if(u.Id==owner || u.Health<=0) continue;
                        var side=sides[u.Seat];
                        var size=Scale.For(side,u.Kind);
                        // Construct measured patrol boxes directly. Neither
                        // broad bounds nor instant point contacts are an oracle.
                        var body=u.Kind==Hull.Patrol ?
                            new RidgeBody(new RidgeSite(key,u.Seat,u.Kind,x,y,size.HalfX,size.HalfY,
                                RidgeConvoy.Bearing(u.FaceX,u.FaceY),true,Scale)) :
                            RidgeBody.From(u.Kind,x,y,u.Heading,u.FaceX,u.FaceY,side,Scale);
                        if(!RidgeFlightSweep.Actor(s,body,u.MapX-x,u.MapY-y,field.Grade(x,y),
                            field.Grade(u.MapX,u.MapY),size.Height,out var sample,duration)) continue;
                        if(first.Found && sample.Time>=first.Time) continue;
                        first=sample; id=key;
                    }
                    bool found=FirstFlightContact(s,owner,out var at,out int actual,duration);
                    if(found!=first.Found || found!=at.Found || id!=actual || at.Time!=first.Time ||
                        at.Part!=first.Part || expected.HasValue && actual!=expected || time.HasValue && at.Time!=time)
                        throw new InvalidOperationException($"{label} expected {expected}@{time:R}, exhaustive {id}@{first.Time:R}/{first.Part}, indexed {actual}@{at.Time:R}/{at.Part}");
                    probes++;
                }

                foreach(var start in starts)
                {
                    var u=Find(start.Id)!;
                    if(u.Kind!=Hull.Patrol) continue;
                    if(u.MapX!=start.X || u.MapY!=start.Y) movers++;
                    var size=Scale.For(sides[u.Seat],u.Kind);
                    int z=field.Grade(u.MapX,u.MapY)+size.Height/2;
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
                    int half=size.HalfY,w=size.HalfX,baseZ=field.Grade(x,y),z=baseZ+size.Height/2;
                    if(d<4 || d>=half || u.MapY!=y || u.FaceX<=0 || u.FaceY!=0 || !CombatBody(u).Core.Contains(u.MapX,y) ||
                        CombatBody(u).Core.Contains(u.MapX,y+1))
                        throw new InvalidOperationException($"Expected eastbound instant point, got {d},{u.MapY-y} facing {u.FaceX},{u.FaceY}");
                    int back=x-half+d/2,front=x+half+d/2;
                    // Final pose alone misses the first crossing. The initial
                    // pose alone hits the late miss and misses the leading edge.
                    Probe(new RidgeFlightSweep.Segment(back,y-2*w,z,back,y+2*w,z),source,"departing edge",ally,.25);
                    Probe(new RidgeFlightSweep.Segment(back,y+2*w,z,back,y-2*w,z),source,"reversed edge",ally,.25);
                    Probe(new RidgeFlightSweep.Segment(back,y-4*w,z,back,y,z),source,"moved away",0);
                    Probe(new RidgeFlightSweep.Segment(front,y-4*w,z,front,y,z),source,"approaching edge",ally,.75);
                    Probe(new RidgeFlightSweep.Segment(front,y-4*w,z,front,y,z),source,"expired before arrival",0,duration:.25);
                    Probe(new RidgeFlightSweep.Segment(back,y-4*w,z,back,y,z),source,"early trailing edge",ally,.75,.25);
                    Probe(new RidgeFlightSweep.Segment(x,y+w+1,z,x+d,y+w+1,z),source,"one mm wide",0);
                    int high=Math.Max(baseZ,field.Grade(x+d,y))+size.Height+1;
                    Probe(new RidgeFlightSweep.Segment(x,y,high,x+d,y,high),source,"one mm high",0);
                    int far=field.Grade(victim.MapX,y)+Scale.For(sides[victim.Seat],victim.Kind).Height/4;
                    var line=new RidgeFlightSweep.Segment(x-2*half,y,z,victim.MapX,y,far);
                    Probe(line,source,"ally occludes enemy",ally);
                    Probe(line,ally,"own hull excluded",tower);
                    Probe(new RidgeFlightSweep.Segment(x,y,baseZ-1,x,y,z),source,"buried", -1,0);
                    Probe(new RidgeFlightSweep.Segment(x,y,z,x,y,z),ally,"source only",0);
                }

                var outside=new RidgeFlightSweep.Segment(RidgeLayout.OriginX,field.Top-1,0,RidgeLayout.OriginX,field.Bottom,0);
                RejectFlightProbe(()=>FirstFlightContact(outside,source,out _,out _),"outside survey");
                var watch=units[0];
                var valid=new RidgeFlightSweep.Segment(watch.MapX,watch.MapY,0,watch.MapX,watch.MapY,0);
                RejectFlightProbe(()=>FirstFlightContact(valid,0,out _,out _),"invalid source");
                foreach(double bad in DuelChecks.BadFlightDurations)
                    RejectFlightProbe(()=>FirstFlightContact(valid,source,out _,out _,bad),"invalid flight duration");
                double original=watch.X;
                watch.X+=1;
                watch.X=original;
                RejectFlightProbe(()=>FirstFlightContact(valid,source,out _,out _),"reversed position edit");
                Console.WriteLine($"PASS staged flight contacts, {probes} indexed/exhaustive comparisons, {movers} movers, {pruned} local queries pruned");
            }
            finally { EnterPhase(RidgePhase.Idle); }
        }
    }
}
