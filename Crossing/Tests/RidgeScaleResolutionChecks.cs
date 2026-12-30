#nullable enable
using System;
using System.Linq;
using System.IO;
using Capacity = Crossing.RidgeCapacity;
using FlightSegment = Crossing.RidgeFlightSweep.Segment;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void RidgeScaleResolutionChecks()
        {
            var basis = RidgeScale.Default;
            var keys = basis.All.Select(d => d.Key);
            Require(keys.Distinct(StringComparer.Ordinal).Count() == basis.All.Count, "Scale identities overlap");
            foreach (var side in Enum.GetValues<Side>())
            foreach (var kind in Enum.GetValues<Hull>())
            {
                var designs = basis.All.Where(d => d.Kind == kind && d.Faction == side).ToArray();
                if (!RidgeDesigns.Supports(side,kind))
                {
                    Require(designs.Length == 0, "Extra faction role " + kind);
                    continue;
                }
                var d = designs.Single();
                Require(d.Equals(basis.For(side,kind)) && d.Equals(RidgeScale.Get(d.Key)) &&
                    d.Equals(RidgeScale.For(side,kind)), "Scale role drift " + d.Key);
            }
            foreach (var d in basis.All)
            {
                var up = basis.With(new RidgeScaleEdit(d.Key,d.Width+17,d.Depth+19,d.Height+23));
                var size = up.Get(d.Key);
                Require(size.Width == d.Width+17 && size.Depth == d.Depth+19 && size.Height == d.Height+23 &&
                    size.HalfX == (size.Width+1)/2 && size.HalfY == (size.Depth+1)/2 &&
                    size.SourceWidth == d.SourceWidth && size.SourceDepth == d.SourceDepth &&
                    size.SourceHeight == d.SourceHeight && size.ScaleY == (float)size.Height/d.SourceHeight &&
                    size.ScaleZ == (float)size.Depth/d.SourceDepth && size.ScaleX == (float)size.Width/d.SourceWidth,
                    "Derived dimensions or native frame drift " + d.Key);
                bool paired = d.Kind is Hull.Tower or Hull.Base or Hull.Depot or Hull.Dock;
                foreach (var other in basis.All)
                {
                    if (other.Key == d.Key) continue;
                    var next = up.Get(other.Key);
                    Require(paired && other.Kind == d.Kind
                        ? next.Width == size.Width && next.Depth == size.Depth && next.Height == other.Height
                        : next.Equals(other), "Unrelated fit changed " + other.Key);
                }
                var back = up.With(new RidgeScaleEdit(d.Key,d.Width,d.Depth,d.Height));
                Require(back.PhysicalRevision == basis.PhysicalRevision && back.All.SequenceEqual(basis.All) &&
                    basis.Get(d.Key).Equals(d), "Reset did not restore source " + d.Key);
            }
            PatrolGeometry(basis);
            ScaleClearance(basis);
            ScaleBoundary(basis);
            ScaleInputs(basis);
            ScaleAdmission(basis);
            CapacityIdentity(basis);
            Scenario.Isolated(BoundedSeatReports);
            FormationDestinations();
            Console.WriteLine($"PASS {basis.All.Count} scale keys, all faction roles, paired pads, Heavy bounds and isolated admission");
        }

        // SCALE owns this in-memory oracle for stale per-snapshot terms.
        // Revisit the equations when clearance policy or hull roles change.
        private static void ScaleClearance(RidgeScaleSnapshot basis)
        {
            foreach (bool catalogueFirst in new[]{false,true})
                WithColdRules("cold clearance",assembly=>
                {
                    var probe=assembly.GetType(typeof(DuelChecks).FullName!,true)!
                        .GetMethod(nameof(ColdClearance),System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!
                        .CreateDelegate<Action<bool>>();
                    probe(catalogueFirst);
                });

            var edits=new[]{new RidgeScaleEdit("FS-Mover",1,1),new RidgeScaleEdit("CU-Heavy",width:4000),
                new RidgeScaleEdit("CU-Lead",depth:5000),new RidgeScaleEdit("FS-Ferry",depth:30000)};
            var edited=basis.With(edits);
            var reset=edited.With(edits.Select(e=>basis.Get(e.Key)).Select(d=>new RidgeScaleEdit(d.Key,d.Width,d.Depth)).ToArray());
            CheckClearance(basis);
            CheckClearance(edited);
            CheckClearance(reset);
            // A ship may dominate destination indexing. It cannot enlarge
            // the ground guard search or dictate the width of a woodland cut.
            var ship=basis.With(new RidgeScaleEdit("FS-Ferry",depth:2*basis.MaximumHullGap));
            CheckClearance(ship);
            Require(ship.MaximumHullGap>basis.MaximumHullGap && ship.MaximumLandGap==basis.MaximumLandGap &&
                ship.MaximumLaneWidth==basis.MaximumLaneWidth,"Marine edit changed land-only clearance.");
            InvalidScale(()=>basis.With(new RidgeScaleEdit("CU-Procession",width:RidgeLayout.MaxX-RidgeLayout.MinX)));
            CheckClearance(basis);
            // Deliberately read a warm parent in place of the edited convoy.
            Require(!MatchesClearance(basis,Hull.Mover,DirectClearance(edited,Hull.Mover)),
                "Clearance oracle accepted a stale mover");

            static void Reject(Func<int> read)
            {
                try { _=read(); }
                catch (IndexOutOfRangeException) { return; }
                throw new InvalidOperationException("Unknown hull received installed clearance");
            }
            foreach (var bad in new[]{(Hull)(RidgeDesigns.Last+1),(Hull)byte.MaxValue})
            {
                Require(edited.Radius(bad)==RidgeLayout.Clearance,"Unknown radius changed");
                Reject(()=>edited.Wall(bad));
                Reject(()=>edited.Service(bad));
                Reject(()=>edited.Gap(bad,Hull.Mover));
                Reject(()=>edited.Gap(Hull.Mover,bad));
            }
        }

        private static void ColdClearance(bool catalogueFirst)
        {
            if (catalogueFirst) _=RidgeDesigns.Get(Hull.Mover);
            _=RidgeScale.Service(Hull.Mover);
            CheckClearance(RidgeScale.Default);
        }

        private static (bool Large,int Sweep,int Radius,int Wall) DirectClearance(RidgeScaleSnapshot scale,Hull kind)
        {
            var designs=scale.All.Where(d=>d.Kind==kind && d.Faction.HasValue);
            int sweep=designs.Max(d=>RidgeScale.Sweep(d));
            bool large=RidgeDesigns.Added(kind) && RidgeStats.Speed(kind)>0;
            var body=designs.First();
            int radius=large ? RidgeConvoy.TurningRadius(body.Width,body.Depth) : RidgeLayout.Clearance;
            int wall=large ? radius : kind==Hull.Lead ? RidgeLayout.Clearance : Math.Max(RidgeLayout.Clearance,sweep+100);
            return (large,sweep,radius,wall);
        }

        private static bool MatchesClearance(RidgeScaleSnapshot scale,Hull kind,(bool Large,int Sweep,int Radius,int Wall) expected) =>
            scale.Radius(kind)==expected.Radius && scale.Wall(kind)==expected.Wall &&
            scale.Service(kind)==expected.Wall+RidgeSite.Access-RidgeLayout.Clearance;

        private static void CheckClearance(RidgeScaleSnapshot scale)
        {
            var kinds=Enum.GetValues<Hull>();
            var direct=kinds.ToDictionary(k=>k,k=>DirectClearance(scale,k));
            static bool Ground(Hull kind)=>RidgeStats.Speed(kind)>0 && !RidgeStats.Marine(kind);
            int all=0,land=0,width=0;
            foreach (var a in kinds)
            {
                var left=direct[a];
                Require(MatchesClearance(scale,a,left),$"Wrong radius, wall or service for {a}");
                if(Ground(a))
                {
                    int half=(int)Math.Ceiling(left.Wall*Math.Sqrt(2));
                    width=Math.Max(width,2*(half+RidgeMap.MaxFlare+1));
                }
                foreach (var b in kinds)
                {
                    var right=direct[b];
                    bool large=left.Large || right.Large;
                    int gap=large ? left.Radius+right.Radius : Duel.Gap(a,b);
                    if (RidgeStats.Marine(a) && RidgeStats.Marine(b)) gap=scale.Marine.Separation;
                    else if (!RidgeStats.Marine(a) && !RidgeStats.Marine(b) && (a!=Hull.Lead || b!=Hull.Lead))
                        gap=Math.Max(gap,large ? left.Wall+right.Wall : left.Sweep+right.Sweep+100);
                    Require(scale.Gap(a,b)==gap,$"Wrong clearance for {a}/{b}");
                    all=Math.Max(all,gap);
                    if(Ground(a) && Ground(b)) land=Math.Max(land,gap);
                }
            }
            Require(scale.MaximumHullGap==all && scale.MaximumLandGap==land && scale.MaximumLaneWidth==width,
                "Compiled pair or turning bounds differ from direct physical profiles.");
            long before=GC.GetAllocatedBytesForCurrentThread();
            foreach (var kind in kinds)
                if (!MatchesClearance(scale,kind,direct[kind]) || scale.Gap(kind,kind)<=0)
                    throw new InvalidOperationException("Warm clearance changed");
            Require(GC.GetAllocatedBytesForCurrentThread()==before,"Warm clearance allocated");
        }

        private static void ScaleBoundary(RidgeScaleSnapshot basis)
        {
            const string cu = "CU-Heavy", fs = "FS-Heavy";
            var initial = basis.With(new RidgeScaleEdit(cu,1450,1860,1000),new RidgeScaleEdit(fs,1520,1950,980));
            var tied = initial.With(new RidgeScaleEdit(cu,width:1600));
            var larger = tied.With(new RidgeScaleEdit(cu,width:1700));
            var reset = larger.With(new RidgeScaleEdit(cu,width:1450));
            foreach (var (scale,own,shared) in new[] {(initial,1300,1350),(tied,1350,1350),(larger,1400,1400),(reset,1300,1350)})
            {
                Require(RidgeScale.Sweep(scale.Get(cu)) == own && RidgeScale.Sweep(scale.Get(fs)) == 1350 &&
                    scale.Sweep(Hull.Heavy) == shared && scale.Wall(Hull.Heavy) == shared+100 &&
                    scale.Service(Hull.Heavy) == shared+100+RidgeSite.Access-RidgeLayout.Clearance &&
                    scale.Gap(Hull.Heavy,Hull.Heavy) == 2*shared+100 &&
                    scale.Get(fs).Equals(initial.Get(fs)) && scale.Get(cu).Height == 1000,
                    "Shared Heavy clearance or faction-specific surface drift");
                Require(scale.Gap(Hull.Lead,Hull.Lead) == Duel.Gap(Hull.Lead,Hull.Lead) &&
                    scale.Gap(Hull.Ferry,Hull.Ferry) == Duel.Gap(Hull.Ferry,Hull.Ferry),
                    "Ship or lead changed with a ground chassis");
            }
            var convoy = initial.Get("CU-Procession");
            var longer = initial.With(new RidgeScaleEdit(convoy.Key,depth:convoy.Depth+3000));
            Require(longer.Radius(Hull.Procession) > initial.Radius(Hull.Procession) &&
                longer.Wall(Hull.Procession) == longer.Radius(Hull.Procession) &&
                longer.Gap(Hull.Procession,Hull.Worker) > initial.Gap(Hull.Procession,Hull.Worker) &&
                reset.PhysicalRevision == initial.PhysicalRevision &&
                tied.PhysicalRevision != initial.PhysicalRevision && initial.Get(cu).Width == 1450,
                "Stale convoy radius or branch contamination");
        }

        // The scale owner checks neutral world-space measurements from both
        // native frames. Revisit these witnesses upon an approved refit.
        private static void PatrolGeometry(RidgeScaleSnapshot basis)
        {
            static void Check(RidgeScaleSnapshot scale,Side side,(int,int,int,int,int,int) expected)
            {
                Require(RidgeMountGeometry.TryPatrol(scale,side,out var p) &&
                    (p.PivotRight,p.PivotUp,p.PivotForward,p.PortRight,p.PortUp,p.PortForward)==expected,
                    "Neutral Patrol seat or port drift " + side);
            }
            var initial=basis.With(new RidgeScaleEdit("CU-Patrol",940,1300,1010),
                new RidgeScaleEdit("FS-Patrol",1020,1520,840));
            var changed=initial.With(new RidgeScaleEdit("CU-Patrol",depth:1700,height:1300),
                new RidgeScaleEdit("FS-Patrol",depth:2000,height:920));
            Check(changed,Side.Custodians,(0,899,-193,0,354,748));
            Check(changed,Side.FarShore,(0,586,0,0,222,900)); // travel stop
            Check(initial,Side.Custodians,(0,699,-148,0,275,572));
            Check(initial,Side.FarShore,(0,535,0,0,203,860));
            // The fitted socket can be positive even when rounding consumes
            // all hull clearance. These legal dimension edits must only fail
            // mount admission. Revisit the thresholds on a chassis refit.
            foreach (var (side,key,first) in new[]{(Side.Custodians,"CU-Patrol",9),(Side.FarShore,"FS-Patrol",10)})
            {
                foreach (int height in new[]{3,first-1})
                {
                    var tiny=initial.With(new RidgeScaleEdit(key,height:height));
                    Require(tiny.For(side,Hull.Patrol).Height==height &&
                        !RidgeMountGeometry.TryPatrol(tiny,side,out var refused) && refused.Equals(default(RidgeMountGeometry)) &&
                        tiny.With(new RidgeScaleEdit(key,height:initial.Get(key).Height)).PhysicalRevision==initial.PhysicalRevision,
                        "Collapsed Patrol arc or scale rollback "+key+" "+height);
                }
                var boundary=initial.With(new RidgeScaleEdit(key,height:first));
                Require(RidgeMountGeometry.TryPatrol(boundary,side,out var ready) &&
                    ready.TryAim(new FlightSegment(0,0,0,0,-10000,ready.PivotUp+ready.PortUp),0,-1,out _),
                    "First clear Patrol could not fire level "+key);
            }
            PatrolAim(initial,changed);
            var folded=initial.With(new RidgeScaleEdit("CU-Patrol",depth:10),
                new RidgeScaleEdit("FS-Patrol",height:1));
            Require(!RidgeMountGeometry.TryPatrol(folded,Side.Custodians,out _) &&
                !RidgeMountGeometry.TryPatrol(folded,Side.FarShore,out _) &&
                !RidgeMountGeometry.TryPatrol(initial,(Side)byte.MaxValue,out _),
                "Reversed tube, collapsed port or unknown side accepted");
        }

        // Independent angle oracle and signed stations. Exercise real fits,
        // not a second set of manually supplied pivots or port offsets.
        private static void PatrolAim(RidgeScaleSnapshot initial,RidgeScaleSnapshot changed)
        {
            Require(!default(RidgeMountGeometry).TryAim(default,1,0,out _),"Accepted missing bore");
            foreach (var side in new[]{Side.Custodians,Side.FarShore})
            foreach (var scale in new[]{initial,changed})
            {
                Require(RidgeMountGeometry.TryPatrol(scale,side,out var m),"Missing Patrol fit");
                const int east=-15000,south=5030,ground=-100,run=10000;
                int py=south-m.PivotForward, pz=ground+m.PivotUp;
                FlightSegment Axial(int distance,int z) => new(east,south,ground,east,py-distance,pz+z);
                var flat=Axial(run,m.PortUp);
                Require(m.TryAim(flat,0,-1,out var line) && line.X==east && line.Y==py-m.PortForward &&
                    line.Z==pz+m.PortUp && line.TX==flat.TX && line.TY==flat.TY && line.TZ==flat.TZ,
                    "Patrol bore lost seat, height, face or endpoint");
                Require(!m.TryAim(flat,0,0,out _) && !m.TryAim(Axial(0,0),0,-1,out _) &&
                    !m.TryAim(Axial(0,run),0,-1,out _) &&
                    !m.TryAim(Axial(m.PortForward-1,m.PortUp),0,-1,out _) &&
                    !m.TryAim(Axial(m.PortForward,m.PortUp),0,-1,out _) &&
                    m.TryAim(Axial(m.PortForward+1,m.PortUp),0,-1,out _),
                    "Degenerate Patrol or incorrect first forward millimetre");

                // A line with slope t intersects the vertical axis at
                // portHeight / cos(pitch). Probe both sides of the strict
                // envelope, allowing for the final integer muzzle position.
                foreach (double t in new[]{-m.MaxFallPerRun,m.MaxRisePerRun})
                {
                    int limit=(int)Math.Round(m.PortUp*Math.Sqrt(1+t*t)+run*t);
                    int step=Math.Sign(t)*(int)Math.Ceiling(2*(1+Math.Abs(t)));
                    Require(m.TryAim(Axial(run,limit-step),0,-1,out _) &&
                        !m.TryAim(Axial(run,limit+step),0,-1,out _),"Unsafe Patrol pitch "+side);
                }
                // Resolve a rear-quarter shot with the independent angular
                // form used by the client. Heading (3,4) displaces the seat.
                var aim=new FlightSegment(east,south,ground,east-run,south-run,pz-m.PortUp);
                double ox=.6*m.PivotForward,oy=.8*m.PivotForward;
                double x=aim.TX-east-ox,y=aim.TY-south-oy,z=aim.TZ-pz;
                double horizontal=Math.Sqrt(x*x+y*y);
                double pitch=Math.Atan2(z,horizontal) -
                    Math.Asin(m.PortUp/Math.Sqrt(horizontal*horizontal+z*z));
                double arm=m.PortForward*Math.Cos(pitch)-m.PortUp*Math.Sin(pitch);
                double rise=m.PortUp*Math.Cos(pitch)+m.PortForward*Math.Sin(pitch);
                Require(m.TryAim(aim,3,4,out var rear) &&
                    Math.Abs(rear.X-east-ox-x*arm/horizontal)<=.5 &&
                    Math.Abs(rear.Y-south-oy-y*arm/horizontal)<=.5 &&
                    Math.Abs(rear.Z-pz-rise)<=.5 && rear.TX==aim.TX && rear.TY==aim.TY && rear.TZ==aim.TZ,
                    "Patrol traversal inherited chassis yaw "+side);

                // A wide, low hull cannot retain its standard depression.
                var size=scale.For(side,Hull.Patrol);
                var wide=scale.With(new RidgeScaleEdit(size.Key,width:size.Width*2,height:size.Height/4));
                Require(RidgeMountGeometry.TryPatrol(wide,side,out var lower) &&
                    lower.MaxFallPerRun<m.MaxFallPerRun &&
                    m.TryAim(Axial(run,m.PortUp-run/8),0,-1,out _) &&
                    !lower.TryAim(new FlightSegment(0,0,0,0,-run,
                        lower.PivotUp+lower.PortUp-run/8),0,-1,out _),"Stale Patrol fall limit "+side);
            }
        }

        private static void InvalidScale(Action test)
        {
            try { test(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Invalid scale input accepted.");
        }

        private static void ScaleInputs(RidgeScaleSnapshot basis)
        {
            var start = basis.PhysicalRevision;
            InvalidScale(() => basis.With(new RidgeScaleEdit("missing",width:123)));
            InvalidScale(() => basis.With(new RidgeScaleEdit("CU-Tower",width:0)));
            InvalidScale(() => basis.With(new RidgeScaleEdit("CU-Tower",width:int.MaxValue-1,depth:int.MaxValue-1)));
            InvalidScale(() => basis.With(new RidgeScaleEdit("CU-Tower",depth:9),new RidgeScaleEdit("FS-Tower",depth:10)));
            InvalidScale(() => basis.With(new RidgeScaleEdit("FS-Heavy",depth:9),new RidgeScaleEdit("FS-Heavy",height:10)));
            InvalidScale(() => basis.WithFits(new RidgeScaleFit("CU-Base/gun","Elevation","",RidgeFitPolicy.Battery,null,null,null)));
            InvalidScale(() => basis.WithFits(new RidgeScaleFit("CU-Base/gun/gun","Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null)));
            var mounted = basis.WithFits(new RidgeScaleFit("CU-Base/gun","Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null));
            var fitted = mounted.With(new RidgeScaleEdit("CU-Base/gun",width:1234));
            Require(fitted.PhysicalRevision == start && fitted.PresentationRevision != mounted.PresentationRevision &&
                mounted.Component("CU-Base/gun").Width == null && fitted.Component("CU-Base/gun").Width == 1234 &&
                basis.PhysicalRevision == start, "Cosmetic edit invalidated physical state");
            const string tower="CU-Tower/gun";
            var towerFit=basis.WithFits(new RidgeScaleFit(tower,"Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null));
            var lowered=towerFit.With(new RidgeScaleEdit(tower,socketY:-12));
            var restored=lowered.With(new RidgeScaleEdit(tower,socketY:0));
            Require(lowered.PhysicalRevision==start && towerFit.PresentationRevision!=lowered.PresentationRevision &&
                restored.PresentationRevision==towerFit.PresentationRevision && towerFit.Component(tower).SocketY==0 &&
                lowered.With(new RidgeScaleEdit(tower,width:2200)).Component(tower).SocketY==-12,
                "Socket edit lost native offset, changed rules or failed to restore identity");
            InvalidScale(()=>mounted.With(new RidgeScaleEdit("CU-Base/gun",socketY:1)));
            InvalidScale(()=>towerFit.With(new RidgeScaleEdit(tower,socketY:int.MinValue)));
            InvalidScale(()=>towerFit.With(new RidgeScaleEdit("CU-Tower",socketY:0)));
        }

        // The physical catalogue participates in the survey stamp. Use a real
        // reduced game for positive reports and keep geometry rejection separate
        // from deliberately malformed occupancy and quota controls.
        private static void BoundedSeatReports()
        {
            var basis=RidgeScale.Default;
            var hard=basis.WithProfile(Capacity.Resolve(Capacity.InitialMobile));
            var small=basis.WithProfile(Capacity.Resolve(16,1));
            var survey=RidgeMap.Generate(68231);
            var hardSurvey=survey.WithScale(hard);
            var smallSurvey=survey.WithScale(small);
            var missed=new System.Collections.Generic.List<string>();
            static DuelView Read(byte[] packet,RidgeScaleSnapshot? scale,DuelView? previous=null)
            {
                using var input=new BinaryReader(new MemoryStream(packet,false));
                Require(input.ReadByte()==DuelWire.Playing,"Missing raw report");
                var view=DuelWire.ReadView(input,previous,scale);
                Require(input.BaseStream.Position==packet.Length,"Trailing raw report");
                return view;
            }
            byte[] BoundControl(DuelView report,RidgeMap target)
            {
                // First validate the payload under an envelope wide enough to
                // carry it. The production writer itself refuses overfull site
                // rows. To exercise the reader, change only the stamp in this
                // detached test packet to that of the actual reduced survey.
                var source=report.Layout;
                var known=Enumerable.Range(0,source.SiteTotal).Where(id=>source.TrySite(id,out _))
                    .Select(id=>{ var p=source.Site(id); return (Id:id,p.X,p.Y); }).ToArray();
                byte[] bytes;
                try
                {
                    report.Layout=survey.WithSites(source.Structures,source.Supports).WithDeposits(known,host:false);
                    bytes=SeatPacket(report);
                }
                finally { report.Layout=source; }
                var stamp=BitConverter.GetBytes(survey.SurveyStamp);
                int offset=bytes.AsSpan().IndexOf(stamp);
                Require(offset>=0 && offset==bytes.AsSpan().LastIndexOf(stamp),"Ambiguous public survey stamp");
                BitConverter.GetBytes(target.SurveyStamp).CopyTo(bytes,offset);
                return bytes;
            }
            void Reject(DuelView report,RidgeMap target,string field,DuelView? previous=null)
            {
                var bytes=BoundControl(report,target);
                try { Read(bytes,target.Scale,previous); missed.Add(field); }
                catch (InvalidDataException) { }
            }

            var enlarged=CapacityGame(CapacityRules(("capacity",Capacity.Mobile),("queueLimit",Capacity.Queue)),survey:survey);
            Reject(enlarged.View(0),hardSurvey,"enlarged preset");
            var profile=small.Profile;
            // A single site has no room for a research depot.
            var config=profile.Settings(CapacityRules(("progression",0),("fog",0),("startAlloy",2000),("Worker.alloy",5)));
            var open=CapacityGame(config,solo:false,survey:survey);
            CapacityStart(open);
            foreach (string key in new[]{"capacity","queueLimit","siteLimit","hqLimit"})
            {
                var settings=open.View(0);
                int index=GridField(key);
                Require(config.TrySet(index,config[index]+1,out var modified),"Invalid wide rule control");
                settings.Config=modified;
                Reject(settings,smallSurvey,key);
            }
            var build=open.View(0);
            var worker=build.Units.First(u=>u.Seat==0 && u.Kind==Hull.Worker);
            worker.State=Work.Build;
            worker.Placement=true;
            worker.PlannedKind=Hull.Depot;
            worker.PlannedX=worker.X;
            worker.PlannedY=worker.Y;
            worker.BuildTotal=1;
            Require(Capacity.SiteCount(build)==profile.Sites+1,"Missing site reservation");
            Reject(build,smallSurvey,"owner dispatch");
            open.CapacityFixture(1,Hull.Depot,1);
            Reject(open.View(0),smallSurvey,"rival buildings");
            open.StageScaleDuel();
            open.CapacityFixture(1,Hull.Worker,profile.Mobile+1);
            var crowd=open.View(0);
            Require(crowd.Units.Length<=profile.Contacts &&
                crowd.Units.Count(u=>u.Seat==1 && RidgeStats.Mobile(u.Kind))==profile.Mobile+1,
                "Missing visible rival overflow");
            Reject(crowd,smallSurvey,"rival mobiles");

            // Lower live quotas after filling all places. Neither existing
            // jobs nor a previously accepted production target may disappear.
            var d=CapacityGame(config,survey:smallSurvey);
            CapacityStart(d);
            int hq=Own(d,0,Hull.Base).Id;
            Order(d,0,Maneuver.Maintain,hq,(int)Hull.Worker,profile.Mobile);
            for (int i=RidgeRecruitment.From(d.View(0)).Occupied;i<profile.Mobile;i++)
                Order(d,0,Maneuver.Train,hq,(int)Hull.Worker);
            var actual=SeatPacket(d.View(0));
            Require(actual.SequenceEqual(BoundControl(d.View(0),smallSurvey)),
                "Reduced control did not reproduce the production packet");
            var before=Read(actual,small);
            RejectSeat(()=>Read(actual,basis),"the same plan with a different physical survey");
            Adjust(d,GridField("capacity"),9);
            Adjust(d,GridField("queueLimit"),1);
            var lowered=d.View(0);
            var bytes=SeatPacket(lowered);
            var prior=Read(bytes,null,before);
            var producer=prior.Units.Single(c=>c.Id==hq);
            Require(prior.Layout.Scale.Profile==profile && profile.Fits(prior) &&
                RidgeRecruitment.From(prior).Occupied==profile.Mobile && producer.Maintain==profile.Mobile &&
                prior.Config.Capacity==9 && producer.Queued>prior.Config.QueueLimit &&
                producer.Jobs.SequenceEqual(before.Units.Single(c=>c.Id==hq).Jobs),"Lost existing orders under a lower policy");
            var targets=d.View(0);
            targets.Units.Single(c=>c.Id==hq).Maintain++;
            Reject(targets,smallSurvey,"production target",prior);
            foreach(int extra in new[]{1,profile.Queue+1-producer.Queued})
            {
                var paid=d.View(0);
                var site=paid.Units.Single(c=>c.Id==hq);
                var job=site.Jobs[^1];
                var jobs=site.Jobs.ToArray();
                Array.Resize(ref jobs,site.Queued+extra);
                site.Jobs=jobs;
                for(int i=0;i<extra;i++) { job.Id++; site.Jobs[site.Queued++]=job; }
                Reject(paid,smallSurvey,extra==1 ? "paid occupancy" : "individual job queue",prior);
            }
            var housed=d.View(0);
            housed.Residents=new[]{new Resident { Id=1000000,Host=hq,Kind=Hull.Worker,Health=1,Maximum=1,
                Crew=new CrewInfo { Lineage=1000000,Members=1,Originals=1 } }};
            Reject(housed,smallSurvey,"resident occupancy",prior);
            using var stream=new MemoryStream();
            using var writer=new BinaryWriter(stream);
            DuelWire.WriteView(writer,lowered,lowered.ConfigRevision);
            Require(bytes.SequenceEqual(SeatPacket(prior)) &&
                bytes.SequenceEqual(SeatPacket(Read(stream.ToArray(),null,prior))),
                "Rejected report changed the prior state or prevented recovery");
            Require(missed.Count==0,"Explicit profile admitted "+string.Join(", ",missed));
            Console.WriteLine($"PASS {NetworkChecks.WireLabel} explicit profile {profile.Mobile}/{profile.Sites}, paid occupancy, lower live rules and unchanged recovery");
        }

        private static void CapacityIdentity(RidgeScaleSnapshot basis)
        {
            // Storage growth alone must preserve the stock physical stamp,
            // while an explicitly reduced reader has its own hard envelope.
            var floor = Capacity.Resolve(sites:Capacity.PairedSiteFloor);
            Require(Capacity.Default.Compatible("capacity/1/128/64/128/64") &&
                !Capacity.Default.Compatible(floor.Identity) &&
                !floor.Compatible(Capacity.Resolve(sites:floor.Sites-1).Identity),
                "Stock identity changed with storage or aliases a restricted site profile");
            var profile = Capacity.Resolve(mobile:Capacity.InitialMobile);
            var bounded = basis.WithProfile(profile);
            // The private placement and yield are inputs to the save too.
            // Change only the reader envelope or the live starting rules.
            var ground = RidgeMap.Generate(68231);
            var survey = ground.WithPrivateDeposits();
            var ids = Enumerable.Range(0,survey.SiteTotal);
            var rows = ids.Select(id=>{var site=survey.Site(id); return (Id:id,site.X,site.Y);}).ToArray();
            var restrictedSurvey = ground.WithScale(bounded).WithDeposits(rows,true,ids.Select(survey.DepositYield).ToArray());
            var enlarged = CapacityRules(("capacity",Capacity.Mobile),("queueLimit",Capacity.Queue));
            var normal = CapacityGame(survey:survey);
            var capped = CapacityGame(survey:restrictedSurvey);
            var large = CapacityGame(enlarged,survey:survey);
            Require(normal.ResourceFixtureMap.SameDeposits(capped.ResourceFixtureMap) &&
                normal.ResourceFixtureMap.SameDeposits(large.ResourceFixtureMap),
                "Reader or preset comparison changed the hidden deposits");
            Require(normal.Config.Equals(capped.Config) && !normal.Config.Equals(large.Config) &&
                !profile.Compatible(basis.Profile.Identity) && !profile.Compatible(Capacity.Resolve(Capacity.Mobile-1).Identity) &&
                bounded.PhysicalRevision != basis.PhysicalRevision && profile.Settings(enlarged).Equals(normal.Config),
                "Starting rules and a hard fixture ceiling alias");
            var stock = normal.SaveState();
            var restricted = capped.SaveState();
            var expanded = large.SaveState();
            var hashes = new[] {stock,restricted,expanded}.Select(bytes =>
                Convert.ToHexString(MatchRecording.Fingerprint(bytes)));
            Require(hashes.Distinct().Count() == 3 && Duel.RestoreState(restricted,bounded).Config.Equals(capped.Config) &&
                Duel.RestoreState(expanded).Config.Equals(enlarged), "Lost a hard ceiling or an enlarged match rule");
            RejectRecording(() => Duel.RestoreState(stock,bounded), "normal save in a restricted fixture");
            RejectRecording(() => Duel.RestoreState(restricted), "restricted fixture as a normal save");
            RejectRecording(() => Duel.RestoreState(expanded,bounded), "enlarged save in a restricted fixture");
            RejectRecording(() => Duel.CheckpointFormat(expanded,basis,normal.Config), "wrong opening rules");
            Console.WriteLine($"PASS separate checkpoint identities for starting policy, hard {profile.Mobile} and preset {enlarged.Capacity}");
        }

        private static void ScaleAdmission(RidgeScaleSnapshot basis)
        {
            InvalidScale(() => Capacity.Resolve(mobile:0));
            InvalidScale(() => Capacity.Resolve(mobile:Capacity.Mobile+1));
            InvalidScale(() => Capacity.Resolve(sites:Capacity.Sites+1));
            var limit = Capacity.Resolve(mobile:Capacity.InitialMobile-1);
            int missing = RidgeCapacity.PairedSeats * (Capacity.Mobile - limit.Mobile);
            var fixture = basis.WithProfile(limit);
            Require(!basis.Profile.Compatible(limit.Identity) && !limit.Compatible("capacity/0") &&
                basis.PhysicalRevision != fixture.PhysicalRevision &&
                fixture.WithProfile(basis.Profile).PhysicalRevision == basis.PhysicalRevision &&
                limit.PlanBudget == limit.Mobile*PlanRow.OrdersPerActor &&
                limit.Contacts == Capacity.Contacts-missing &&
                limit.Walkers == Capacity.Walkers-missing &&
                Capacity.Contacts == BattleEvent.Limit && BattleEvent.Backlog >= Capacity.Contacts &&
                BattleEvent.HistoryLimit == checked(2*Capacity.Contacts+2*Duel.FlightLimit) &&
                BattleEvent.NetworkLimit == checked(2*BattleEvent.Backlog+2*Duel.FlightLimit),
                "Physical profile or simulation history mismatch");
            Require(Capacity.Render.Apertures >= Capacity.Mobile && Capacity.Render.DrawBatch > 0 &&
                Capacity.Render.Walkers >= Capacity.Walkers && Capacity.Render.Contacts >= Capacity.Contacts &&
                Capacity.Render.Sites >= Capacity.Sites &&
                Capacity.Render.SiteCapacity >= Capacity.Sites*Capacity.Participants,
                "Render storage cannot hold the active population");
            Require(Capacity.Command.Orders >= Capacity.Default.PlanBudget &&
                Capacity.Save.Orders >= Capacity.Command.Orders && Capacity.Save.Orders <= PlanRow.EncodedOrders &&
                Capacity.Save.Contacts >= Capacity.Contacts && Capacity.Save.Queue >= Capacity.Queue &&
                Capacity.Save.Sites >= Capacity.Sites && Capacity.Save.SiteRows >= Capacity.Sites*Capacity.Participants &&
                Capacity.Save.MarkRows >= Capacity.Sites*Capacity.Participants,
                "Saved plan or roster storage is too small");
            Require(DirectiveCodec.QueueLimit == byte.MaxValue &&
                BattleEvent.Backlog == Capacity.Wire.Contacts && BattleEvent.Backlog >= BattleEvent.Limit &&
                Capacity.Wire.Contacts >= Capacity.Contacts && Capacity.Wire.Mobile >= Capacity.Mobile &&
                Capacity.Wire.Sites >= Capacity.Sites &&
                DuelTransport.MaxSiteRows >= Capacity.Render.SiteCapacity &&
                Capacity.Wire.Orders >= Capacity.Command.Orders+1 && DuelWire.OrderBytes == DirectiveCodec.Size,
                "Report or plan plus Resume does not fit the wire format");

            // Embarked actors are absent from Units and already present in
            // Residents. A paid job remains occupied until cancellation.
            var manifest = new DuelView { Seat = 0, Config = limit.Settings(),
                Units = new[] { new Contact { Id=1, Health=1, Kind=Hull.Ferry },
                    new Contact { Id=2, Health=1, Kind=Hull.Base, Queued=1, Jobs=new[] {new Job { Id=1, Kind=Hull.Worker }} },
                    new Contact { Id=4, Health=1, Seat=1, Kind=Hull.Heavy } },
                Residents = new[] { new Resident { Id=3, Host=1, Health=1, Kind=Hull.Patrol } } }.WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false));
            var manifestCount = RidgeRecruitment.From(manifest);
            Require(manifestCount.Mobile == 1 && manifestCount.Housed == 1 && manifestCount.Queued == 1 &&
                manifestCount.Occupied == 3 && Capacity.SiteCount(manifest) == 1, "Double-counted passenger or paid ticket");

            var config = limit.Settings();
            var game = CapacityGame(config);
            using var record = Scenario.Record(game,2,1,seed:68231);
            CapacityStart(game);
            int hq = Own(game,0,Hull.Base).Id;
            var train = new Directive(Maneuver.Train,hq,(int)Hull.Worker);
            int free = limit.Mobile - RidgeRecruitment.From(game.View(0)).Occupied;
            game.FundWorkerQueue(0,free);
            int before = game.View(0).Stock;
            for (int i=0; i<free; ++i) Scenario.Order(game,0,train);
            var at = game.View(0);
            int paid = at.Stock;
            int ticket = at.Units.Single(c => c.Id == hq).Jobs.Last().Id;
            Require(paid >= config.Price(Hull.Worker) && paid == before - free*config.Price(Hull.Worker) &&
                limit.Fits(at) && RidgeRecruitment.From(at).Full &&
                !Capacity.Resolve(mobile:limit.Mobile-1).Fits(at) &&
                !game.Apply(0,train) && game.View(0).Stock == paid &&
                RidgeRecruitment.From(game.View(0)).Occupied == limit.Mobile &&
                !game.View(1).Units.Any(c => c.Seat == 0 && c.Jobs.Length > 0),
                "Over-capacity admission changed payment, exposed jobs or truncated the roster");
            var cancel = new Directive(Maneuver.CancelJob,hq,ticket);
            Require(game.Apply(0,cancel) && !game.Apply(0,cancel) && game.View(0).Stock == paid+config.Price(Hull.Worker) &&
                game.Apply(0,train) && game.View(0).Stock == paid && RidgeConfig.Standard.Capacity == Capacity.InitialMobile &&
                Capacity.Default.Compatible(basis.Profile.Identity), "Fixture leaked, dropped payment or refunded twice");
            var restored = CapacityReplay(record,game);
            Require(restored.View(0).Stock == paid && !restored.Apply(0,cancel) &&
                !restored.Apply(0,train) && restored.View(0).Stock == paid,
                "Restored queue forgot an applied replacement or refunded a canceled ticket");
        }
    }
}
