#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Linked works are located by their reported hall. A detached
        // plant cannot identify the pad to which it might be cancelled.
        // Exercise both owners on the same ground with no observer pad.
        internal static void CampusDisclosure()
        {
            var map=RidgeMap.Reference.ForDeployment();
            int checkedSites=0;
            foreach(int pad in map.Homelands)
            {
                if(!map.TryCampusForHome(pad,2,out var main)) continue;
                var origin=map.CampusForHome(pad,3);
                Require(CampusReport.TryOpening(map,pad,Side.Custodians,RidgeConfig.Standard,out var civic) &&
                    (civic.X,civic.Y)==main && !civic.Independent,"Missing surveyed civic hall");
                var invalid=civic;
                invalid.X++;
                Require(!invalid.TryService(0,map,out _),"Unsited civic hall inherited a service wing");
                for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                {
                    var roster=seat==0 ? RidgeRoster.Pair(Side.Custodians,Side.FarShore,false) :
                        RidgeRoster.Pair(Side.FarShore,Side.Custodians,false);
                    var v=new DuelView{Seat=1-seat,Layout=map}.WithRoster(roster);
                    Require(v.HomeFor(seat)<0 && RidgeSiting.Equipment(v).Length==0,"Hidden start disclosed support");
                    v.Campuses[seat]=civic;
                    var linked=RidgeSiting.Equipment(v);
                    var gun=RidgeBody.Point(origin.X,origin.Y);
                    Require(linked.Length==2 && linked[0].Seat==seat && linked[1].Seat==seat &&
                        (linked[0].X,linked[0].Y)==main && (linked[1].X,linked[1].Y)==origin &&
                        linked[0].Id!=linked[1].Id &&
                        RidgeTargeting.WorksLine(map,gun,civic,seat,Side.Custodians).Square==0 &&
                        v.HomeFor(seat)<0,"Visible wing did not follow the occupied hall");
                    var detached=civic;
                    detached.Phase=SitePhase.Seating;
                    detached.Independent=true;
                    (detached.X,detached.Y)=map.Pad(pad);
                    v.Campuses[seat]=detached;
                    var unknown=RidgeSiting.Equipment(v);
                    Require(unknown.Length==1 && unknown[0].SameOccupancy(detached.Footprint(seat,Side.Custodians)),
                        "A detached plant disclosed an unknown return site");
                    v.HomePads[seat]=pad;
                    var known=RidgeSiting.Equipment(v);
                    Require(known.Length==3 && known[0].SameOccupancy(unknown[0]) &&
                        (known[1].X,known[1].Y)==main && known[2].SameOccupancy(linked[1]),
                        "Missing cancellation support on known ground");
                    detached.Committed=true;
                    v.Campuses[seat]=detached;
                    Require(RidgeSiting.Equipment(v).Length==1,"Committed plant retained a cancellation reservation");
                    checkedSites++;
                }
            }
            Require(checkedSites>=RidgeCapacity.PairedSeats,"No shared-origin civic control");
            Console.WriteLine($"PASS {checkedSites} surveyed civic owner swaps, targeting, hidden and known cancellation");
        }

        // Independent surveyed clearances in mm. These are the minimum physical
        // dimensions in the FS-U01, FS-L01, CU-L01 and CU-U03 study. Changing
        // a production constant must not shrink its own acceptance test.
        internal static void ReachApproaches()
        {
            CampusDisclosure();
            ReliefClearance();
            foreach(bool narrow in new[]{false,true})
                TraversalChecks(narrow ? 615 : 905595137,narrow);
        }

        internal static IEnumerable<(int Seed,bool Compact)> ReachCharts =>
            from compact in new[]{true,false} from seed in Enumerable.Range(615,5) select (seed,compact);

        internal static void ReachClearance()
        {
            ReachApproaches();
            var works=new HashSet<(int X,int Y)>();
            int packets=0,comparisons=0;
            foreach(var (seed,compact) in ReachCharts)
            {
                var evidence=CheckReachMap(seed,compact);
                works.UnionWith(evidence.Works);
                packets+=evidence.Packets;
                comparisons+=evidence.Comparisons;
            }
            // The former two fixed sites cannot satisfy this corpus.
            Require(works.Count>2 && comparisons>0,"Missing distinct generated campuses or private alternatives");
            Console.WriteLine($"Reach geometry: {works.Count} distinct campuses, {packets} packets, {comparisons} changed opponents");
        }

        internal sealed record ReachMapEvidence((int X,int Y)[] Works,int Packets,int Comparisons,
            int DrawCount,ulong Survey);

        internal static ReachMapEvidence CheckReachMap(int seed,bool compact)
        {
            var m=RidgeMap.Generate(seed,compact);
            string blueprint=m.Blueprint();
            Require(RidgeMap.TryBlueprint(blueprint,out var copy) &&
                m.Top==RidgeMap.LowestY && m.Bottom==MaxY &&
                (m.Width,m.Height)==RidgeMap.SurveyDimensions(compact) &&
                m.Width*1000==2*m.Margin && m.Height*1000==m.Bottom-m.Top &&
                copy.Code==m.Code && copy.Blueprint()==blueprint &&
                copy.WithPassages(default).Blueprint()==blueprint,"Survey bounds or persistent identity");
            var field=m.ForDeployment();
            var closed=field.WithPassages(default);
            var changed=closed.WithClearings(1UL<<RidgeFeature.Grove(0,0));
            var works=new HashSet<(int X,int Y)>();
            foreach(int pad in m.Homelands)
            {
                CheckWorksites(m,pad,field,changed);
                if(m.TryCampusForHome(pad,0,out var point)) works.Add(point);
            }
            for(int end=0;end<2;end++)
            for(int id=0;id<field.SpanCount;id++)
            {
                if(!field.Open(id)) continue;
                var a=field.BridgeAnchor(id,end);
                var b=field.BridgeAnchor(id,1-end);
                var from=field.Approach(id,end);
                var to=field.Approach(id,1-end);
                Require(!closed.RiverClear(a.X,a.Y,b.X,b.Y,Clearance,Clearance) &&
                    field.RiverClear(a.X,a.Y,b.X,b.Y,Clearance,Clearance) &&
                    RidgeConvoy.Clear(field,Hull.Worker,from.X,from.Y,to.X,to.Y) &&
                    !RidgeConvoy.Clear(closed,Hull.Worker,from.X,from.Y,to.X,to.Y),
                    $"Broken/available crossing support {m.Code} deck {id} end {end}");
            }
            // Hold all private resources fixed. Every draw still runs the production
            // deployment and each seat starts with an independent wire receiver.
            var host=m.WithPrivateDeposits().ForDeployment();
            var frames=new Dictionary<(int Seat,int Pad),(int Other,byte[] Bytes)>();
            int comparisons=0,packets=0,draw=0;
            for(;draw<m.PairedDrawCount;draw++)
            {
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,null,false,host,draw,
                    origin:nameof(ReachClearance));
                var views=new[]{game.View(0),game.View(1)};
                for(int seat=0;seat<game.SeatCount;seat++)
                {
                    var v=views[seat];
                    int other=views[1-seat].HomePad;
                    var key=(seat,v.HomePad);
                    // Keep one actual cold wire read on each survey. The other
                    // first packets validate against the separately decoded public
                    // blueprint and never inherit a previous seat's report.
                    var packet=new SeatReceiver(packets==0 ? null : copy).Read(v);
                    Require(v.Layout.FreePlacement && v.HomePad==game.Deployment![seat].Pad &&
                        v.HomeFor(1-seat)<0 && v.Layout.Blueprint()==blueprint,"Hidden selection disclosed");
                    if(frames.TryGetValue(key,out var prior))
                    {
                        Require(prior.Bytes.SequenceEqual(packet),"Hidden selection altered public survey or opening");
                        if(prior.Other!=other) comparisons++;
                    }
                    else frames.Add(key,(other,packet));
                    packets++;
                }
            }
            Scenario.ObserveOutcome("reach-map",new { Seed=seed, Compact=compact, Board=m.Code, Survey=m.SurveyStamp,
                DrawCount=draw, m.Capacity, Packets=packets, Comparisons=comparisons,
                Works=works.OrderBy(p=>p.X).ThenBy(p=>p.Y).Select(p=>new[]{p.X,p.Y}).ToArray() },
                casePrefix:"REACH.DuelChecks.ReachClearance.");
            return new ReachMapEvidence(works.ToArray(),packets,comparisons,draw,m.SurveyStamp);
        }

        // Public offers are selected by physical home. A shop can have a
        // different set of usable districts than a Custodian hall.
        private static void CheckWorksites(RidgeMap map,int pad,RidgeMap field,RidgeMap changed)
        {
            RidgeSite Check(int i,string key,int width,int depth)
            {
                var p=map.CampusForHome(pad,i);
                var size=map.Scale.Get(key);
                string label=$"{map.Code} home {pad} {key} {p}";
                Require(size.Width>=width && size.Depth>=depth && p==changed.CampusForHome(pad,i),
                    "Wrong or unstable campus "+label);
                var body=i<2 ? CampusReport.Proposed(0,Side.FarShore,p.X,p.Y,true,scale:map.Scale) :
                    i==2 ? CampusReport.Landed(0,map,pad) : CampusReport.ServiceForHome(0,map,pad);
                Require(body.LocalHalfX==size.HalfX && body.LocalHalfY==size.HalfY &&
                    field.Fits(body) && !field.RiverWet(p.X,p.Y),"Unsupported works "+label);
                var foundation=body.Foundation(map);
                Require(foundation.Floor==map.Grade(p.X,p.Y) &&
                    foundation.Low==foundation.Floor-foundation.Fill && foundation.High==foundation.Floor+foundation.Cut,
                    "Inconsistent cut or fill "+label);
                int door=p.Y+size.HalfY+CampusReport.StandOff;
                Require(field.MainlandAccess(pad,p.X,door) && RidgeConvoy.Fits(field,Hull.Worker,p.X,door),
                    "Disconnected or blocked works entrance "+label);
                if(i<2)
                {
                    var a=CampusReport.DoorAt(field,Side.FarShore,p.X,p.Y,true);
                    var b=CampusReport.OreAt(field,p.X,p.Y);
                    Require(RidgeConvoy.Clear(field,Hull.Worker,a.X,a.Y,b.X,b.Y),"Blocked ore access "+label);
                }
                return body;
            }
            bool shop=map.TryCampusForHome(pad,0,out _),hall=map.TryCampusForHome(pad,2,out _);
            Require(shop==map.TryCampusForHome(pad,1,out _) && hall==map.TryCampusForHome(pad,3,out _),
                $"Orphan worksite {map.Code} home {pad}");
            if(shop) Require(!Check(0,"FS-Anchored",35000,35000).Overlaps(Check(1,"FS-Anchored",35000,35000)),
                "Overlapping anchored works "+map.Code);
            if(hall) Require(!Check(2,"CU-District",65000,18000).Overlaps(Check(3,"CU-Service",26000,16000)),
                "Overlapping civic works "+map.Code);
        }

        // Saving the public plan excludes the height cache. A cold reader
        // must reconstruct the same vertices without a generation seed.
        // Distinct surveys own separate caches. Seat-specific changes to
        // obstructions may share the immutable array, never the reverse.
        private static void ReliefRestore(RidgeMap map)
        {
            string blueprint=map.Blueprint();
            static void CheckCold(RidgeMap survey)
            {
                var source=survey.ReliefSurface;
                Require(RidgeMap.TryBlueprint(survey.Blueprint(),out var cold) && !cold.SourceSeed.HasValue &&
                    cold.SameSurvey(survey),$"{survey.Code} cannot reload the public survey");
                var restored=cold.ReliefSurface;
                Require(!ReferenceEquals(source,restored) && restored.Maximum==source.Maximum &&
                    (source.Left,source.Top,source.Right,source.Bottom)==
                    (restored.Left,restored.Top,restored.Right,restored.Bottom),"Cold survey reused a cache or changed relief bounds");
                for(int j=0;j<=(source.Bottom-source.Top)/RidgeMap.ReliefPitch;j++)
                for(int i=0;i<=(source.Right-source.Left)/RidgeMap.ReliefPitch;i++)
                    if(source.Height(i,j)!=restored.Height(i,j))
                        throw new Exception($"{survey.Code} cold relief mismatch at cell {i},{j}");
            }
            int id=RidgeFeature.Grove(0,0);
            var cleared=map.WithClearings(1UL<<id);
            var closed=map.WithPassages(default);
            var placed=map.WithSites(Array.Empty<RidgeSite>());
            var grid=cleared.ReliefSurface; // Publish via a derived layer first.
            Require(!map.Cleared(id) && cleared.Cleared(id) && closed.OpenMask!=map.OpenMask &&
                placed.FreePlacement && ReferenceEquals(grid,map.ReliefSurface) &&
                ReferenceEquals(grid,closed.ReliefSurface) && ReferenceEquals(grid,placed.ReliefSurface) &&
                cleared.Blueprint()==blueprint && placed.Blueprint()==blueprint,
                "Private obstructions altered the public survey");
            CheckCold(map);
            Require(map.Resite(map.Station,map.CoverCount-1,map.Span!=0,out var thinner) &&
                thinner.CoverCount==map.CoverCount-1 && thinner.Station==map.Station &&
                thinner.LandMargin==map.LandMargin && !thinner.SameSurvey(map),"Cover change refused or reused the survey");
            Require(map.Resite(map.Station,map.CoverCount,map.Span==0,out var changed) &&
                changed.LandMargin!=map.LandMargin && grid.Left!=changed.ReliefSurface.Left &&
                !ReferenceEquals(grid,changed.ReliefSurface),"A different district retained stale relief");
            CheckCold(thinner);
            var rebuilt=thinner.ReliefSurface;
            Require(!ReferenceEquals(grid,rebuilt) && (grid.Left,grid.Top,grid.Right,grid.Bottom)==
                (rebuilt.Left,rebuilt.Top,rebuilt.Right,rebuilt.Bottom),"Cover resite changed the relief lattice or reused its cache");
            var originalWater=map.Tributaries;
            var revisedWater=thinner.Tributaries;
            Require(originalWater.Length==revisedWater.Length,"Cover resite altered the drainage network");
            for(int i=0;i<originalWater.Length;i++)
            {
                var a=originalWater[i]; var b=revisedWater[i];
                Require((a.X,a.Low,a.High,a.Group)==(b.X,b.Low,b.High,b.Group),"Cover resite moved a drainage reach");
            }
            CheckUnworkedRelief(map,thinner);
        }

        // Cover participates in approach selection. Only the survey's road
        // and abutment footprints and their cut/fill shoulders can regrade it.
        private static void CheckUnworkedRelief(RidgeMap before,RidgeMap after)
        {
            var original=before.ReliefSurface;
            var revised=after.ReliefSurface;
            const int pitch=RidgeMap.ReliefPitch,fillRise=2*RidgeMap.CliffRise/3;
            int columns=(original.Right-original.Left)/pitch+1;
            int rows=(original.Bottom-original.Top)/pitch+1;
            static RidgeMap.ReliefGrid Natural(RidgeMap survey)
            {
                var raw=new RidgeMap.ReliefGrid(new RidgeMap.ReliefGrid(survey),survey.LandMargin);
                raw.CutTides(survey,survey.Tributaries);
                raw.CarveSound(survey,new List<(int L,int T,int R,int B)>());
                return raw;
            }
            var natural=Natural(before);
            var naturalAfter=Natural(after);
            Require(natural.Elevations.SequenceEqual(naturalAfter.Elevations),"Cover resite changed natural relief");

            bool[] Earthworks(RidgeMap survey,RidgeMap.ReliefGrid final)
            {
                var core=new bool[rows*columns];
                void Stamp(int x,int y,int extent)
                {
                    for(int j=Math.Max(1,(y-original.Top-extent+pitch-1)/pitch);
                        j<=Math.Min(rows-2,(y-original.Top+extent)/pitch);j++)
                    for(int i=Math.Max(1,(x-original.Left-extent+pitch-1)/pitch);
                        i<=Math.Min(columns-2,(x-original.Left+extent)/pitch);i++)
                        core[j*columns+i]=true;
                }
                foreach(var road in survey.CrossingApproaches)
                {
                    int dx=road.TX-road.X,dy=road.TY-road.Y;
                    int steps=(Math.Max(Math.Abs(dx),Math.Abs(dy))+pitch-1)/pitch;
                    for(int step=0;step<=steps;step++)
                        Stamp(road.X+(int)((long)dx*step/Math.Max(1,steps)),
                            road.Y+(int)((long)dy*step/Math.Max(1,steps)),road.GradingExtent);
                }
                foreach(var deck in survey.TidalSpans)
                {
                    int apron=2*(deck.HalfWidth+pitch);
                    Stamp(deck.X,deck.Y,apron);
                    Stamp(deck.TX,deck.TY,apron);
                }

                // Only an observed cut or fill at the edge of a swept
                // grade can authorize a nearby shoulder. A change outside
                // those cores cannot widen its own allowance.
                var work=(bool[])core.Clone();
                for(int j=1;j<rows-1;j++)
                for(int i=1;i<columns-1;i++)
                {
                    int p=j*columns+i;
                    if(!core[p] || core[p-1] && core[p+1] && core[p-columns] && core[p+columns]) continue;
                    int top=final.Height(i,j);
                    int shift=top-natural.Height(i,j);
                    if(shift==0) continue;
                    int radius=pitch+(int)((long)Math.Abs(shift)*pitch/(shift<0 ? RidgeMap.CliffRise : fillRise));
                    int reach=radius/pitch;
                    for(int y=Math.Max(1,j-reach);y<=Math.Min(rows-2,j+reach);y++)
                    for(int x=Math.Max(1,i-reach);x<=Math.Min(columns-2,i+reach);x++)
                    {
                        int dx=(x-i)*pitch,dy=(y-j)*pitch;
                        long distance=(long)dx*dx+(long)dy*dy;
                        if(distance>=(long)radius*radius) continue;
                        int bank=natural.Height(x,y);
                        if((shift<0 ? bank-top : top-bank)<=(long)(int)Math.Sqrt(distance)*fillRise/pitch) continue;
                        work[y*columns+x]=true;
                    }
                }
                return work;
            }
            var oldWork=Earthworks(before,original);
            var newWork=Earthworks(after,revised);
            bool Agrees(int i,int j,int expected,int actual)
            {
                if(expected==actual) return true;
                int raw=natural.Height(i,j),p=j*columns+i;
                return (expected==raw || oldWork[p]) && (actual==raw || newWork[p]);
            }
            int low=0;
            foreach(int h in original.Elevations) low=Math.Min(low,h);
            foreach(int h in revised.Elevations) low=Math.Min(low,h);
            int oldShoulder=pitch+(int)(((long)Math.Max(original.Maximum,revised.Maximum)-low)*pitch/fillRise);
            var oldBounds=new List<(int L,int T,int R,int B)>();
            void PriorBound(int x,int y,int tx,int ty,int extent) =>
                oldBounds.Add((Math.Min(x,tx)-extent-oldShoulder,Math.Min(y,ty)-extent-oldShoulder,
                    Math.Max(x,tx)+extent+oldShoulder,Math.Max(y,ty)+extent+oldShoulder));
            foreach(var survey in new[]{before,after})
            {
                foreach(var road in survey.TravelApproaches)
                    PriorBound(road.X,road.Y,road.TX,road.TY,road.GradingExtent);
                foreach(var deck in survey.TidalSpans)
                {
                    int apron=2*(deck.HalfWidth+pitch);
                    PriorBound(deck.X,deck.Y,deck.X,deck.Y,apron);
                    PriorBound(deck.TX,deck.TY,deck.TX,deck.TY,apron);
                }
            }
            bool adverse=false;
            for(int j=0;j<rows;j++)
            for(int i=0;i<columns;i++)
            {
                int expected=original.Height(i,j),actual=revised.Height(i,j);
                if(!Agrees(i,j,expected,actual))
                    throw new Exception($"{before.Code} to {after.Code} changed unworked relief at cell {i},{j}");
                int p=j*columns+i;
                if(adverse || oldWork[p] || newWork[p] || expected!=actual || actual!=natural.Height(i,j) ||
                    i==0 || i==columns-1 || j==0 || j==rows-1) continue;
                int x=original.Left+i*pitch,y=original.Top+j*pitch;
                foreach(var bound in oldBounds)
                {
                    if(x<bound.L || x>bound.R || y<bound.T || y>bound.B) continue;
                    Require(!Agrees(i,j,expected,checked(actual+1)),
                        "Accepted an unrelated relief change inside the former bounds");
                    adverse=true;
                    break;
                }
            }
            Require(adverse,"No undisturbed relief inside the former bounds for the mismatch control");
        }

        // Read every cell independently, including signed creek beds.
        // The two real faces have a common NW-SE diagonal. The opposite
        // split and a mirrored heightfield are deliberate bad controls.
        private static void ReliefClearance()
        {
            const int pitch=RidgeMap.ReliefPitch,half=pitch/2;
            static int Rounded(int numerator,int denominator) =>
                (numerator+Math.Sign(numerator)*(denominator/2))/denominator;
            foreach(bool compact in new[]{false,true})
            foreach(int seed in new[]{0,615})
            {
                // Both test surveys must also admit the other width.
                var map=RidgeMap.Generate(seed,compact,expanded:seed==0,rich:true);
                ReliefRestore(map);
                InletClearance(map);
                var surface=map.ReliefSurface;
                int At(int seat,int r,int n)=>map.Grade(OriginX+(seat==0 ? -r : r),SouthY-n);
                int peak=0,diagonals=0,cliffs=0,submerged=0;
                long steepest=0;
                for(int y=surface.Top;y<surface.Bottom;y+=pitch)
                for(int x=surface.Left;x<surface.Right;x+=pitch)
                {
                    int i=(x-surface.Left)/pitch,j=(y-surface.Top)/pitch;
                    int nw=surface.Height(i,j),ne=surface.Height(i+1,j);
                    int sw=surface.Height(i,j+1),se=surface.Height(i+1,j+1);
                    peak=Math.Max(peak,Math.Max(Math.Max(nw,ne),Math.Max(sw,se)));
                    static long Squared(long delta)=>delta*delta;
                    long face=Math.Max(Squared(nw-ne)+Squared(ne-se),Squared(nw-sw)+Squared(sw-se));
                    steepest=Math.Max(steepest,face);
                    if(i==0 || j==0 || x+pitch==surface.Right || y+pitch==surface.Bottom) continue;
                    bool cliff=face>Squared(RidgeMap.CliffRise);
                    if(map.CliffBank(x+half,y+half)!=cliff)
                        throw new Exception($"{map.Code} cliff classification disagrees at {x},{y}");
                    if(cliff) cliffs++;
                    if(Rounded(nw+se,2)==Rounded(ne+sw,2)) continue;
                    if(nw+se<0) submerged++;
                    diagonals++;
                    bool Sample(int u,int v,int height)
                    {
                        int px=x+u,py=y+v;
                        return map.Grade(px,py)==height && surface.Sample((double)px,py)==height &&
                            Math.Abs(1000*map.Terrace((px-OriginX)*.001f,(map.MainY-py)*.001f)-height)<.01f;
                    }
                    if(!Sample(half,half,Rounded(nw+se,2)) ||
                        !Sample(half+half/2,half/2,Rounded(nw+2*ne+se,4)) ||
                        !Sample(half/2,half+half/2,Rounded(nw+2*sw+se,4)))
                        throw new Exception($"{map.Code} survey triangle, grade or world conversion at {x},{y}");
                }
                Require(diagonals>submerged && submerged>0 && cliffs>0 && peak==map.HighGround &&
                    peak>FirstRise+FinalRise &&
                    RidgeLensFit.PublicHeight(0,map.Scale,peak)>=peak*.001f+map.Scale.Site(Hull.Tower).HeightM,
                    $"{map.Code} peak {peak}, gradient {Math.Sqrt(steepest)/pitch}, cliffs {cliffs}, submerged {submerged}, triangles {diagonals}");
                void CheckPlate((int X,int Y) p,int hx,int hy)
                {
                    var site=new RidgeSite(0,0,Hull.Depot,p.X,p.Y,hx,hy);
                    var grade=site.Grade(map);
                    for(int i=-hx;i<hx+pitch;i+=pitch)
                    for(int j=-hy;j<hy+pitch;j+=pitch)
                    {
                        int h=map.Grade(p.X+Math.Min(hx,i),p.Y+Math.Min(hy,j));
                        if(h<grade.Low || h>grade.High)
                            throw new Exception($"{map.Code} survey plate missed grade at {p}, offset {i},{j}");
                    }
                }
                foreach(int pad in map.Homelands)
                {
                    var size=map.Scale.Site(Hull.Base);
                    CheckPlate(map.Pad(pad),size.HalfX,size.HalfY);
                    if(map.TryCampusForHome(pad,0,out var first)) CheckPlate(first,RidgeMap.RingDiameter/2,RidgeMap.RingDiameter/2);
                    if(map.TryCampusForHome(pad,1,out var other)) CheckPlate(other,RidgeMap.RingDiameter/2,RidgeMap.RingDiameter/2);
                    if(map.TryCampusForHome(pad,2,out var hall)) CheckPlate(hall,RidgeMap.CivicWidth/2,RidgeMap.CivicDepth/2);
                    if(map.TryCampusForHome(pad,3,out var wing)) CheckPlate(wing,RidgeMap.DepotWidth/2,RidgeMap.DepotDepth/2);
                }
                for(int seat=0;seat<RidgeMap.Banks;seat++)
                {
                    int sign=seat==0 ? -1 : 1;
                    int rear=OriginX+sign*map.LandMargin;
                    int lowSide=int.MaxValue,highSide=int.MinValue;
                    int lowMouth=int.MaxValue,highMouth=int.MinValue;
                    for(int y=map.ShelfTop;y<=map.Bottom;y+=pitch)
                    {
                        int side=map.Grade(rear,y);
                        lowSide=Math.Min(lowSide,side); highSide=Math.Max(highSide,side);
                        Require(side==map.Coast.DryGrade(rear,y) && side==surface.Sample(rear,y),
                            "Rear coast split from the inland grid");
                    }
                    int south=0,north=0,asymmetric=0;
                    for(int r=RidgeMap.ReliefShoe;r<map.LandMargin;r+=pitch)
                    {
                        int x=OriginX+sign*r;
                        int lip=map.Grade(x,map.ShelfTop);
                        Require(lip==surface.Sample(x,map.ShelfTop) && lip==map.Coast.DryGrade(x,map.ShelfTop),
                            "North coast split from the inland grid");
                        lowMouth=Math.Min(lowMouth,lip); highMouth=Math.Max(highMouth,lip);
                        if(r<RidgeMap.ShelfNear || r>=map.LandMargin-RidgeMap.CompactInset) continue;
                        int Rise(int first,int last)
                        {
                            int low=int.MaxValue,high=int.MinValue;
                            for(int n=first;n<=last;n+=pitch)
                            {
                                int h=At(seat,r,n);
                                low=Math.Min(low,h); high=Math.Max(high,h);
                                asymmetric=Math.Max(asymmetric,Math.Abs(h-At(1-seat,r,n)));
                            }
                            return high-low;
                        }
                        if(Rise(SouthY-MaxY+half,RidgeMap.OldNorth-half)>=FirstRise) south++;
                        if(Rise(RidgeMap.ShelfEntry+half,map.NorthEnd-RidgeMap.ReliefCollar)>=FirstRise) north++;
                    }
                    Require(highSide-lowSide>=FirstRise && highMouth-lowMouth>=FirstRise,
                        $"{map.Code} bank {seat} flat perimeter side={highSide-lowSide}, mouth={highMouth-lowMouth}");
                    // Verify geologic support for both nominal resource palettes,
                    // independently of which home uses each deposit.
                    Require(Enumerable.Range(map.FoundingSites,map.DrySites-map.FoundingSites).Select(map.Site)
                        .Any(p=>p.Bank==seat && p.Type==3 && !map.RiverWet(p.X,p.Y) &&
                            map.Grade(p.X,p.Y)>RidgeCoast.Water),$"{map.Code} palette {seat} lost its dry alloy");
                    // At least a full anchor diameter of interior sections
                    // on both approaches must vary by one tactical rise.
                    Require(Math.Min(south,north)*pitch>=RidgeMap.RingDiameter && asymmetric>=FirstRise,
                        $"{map.Code} bank {seat} lacks cross-slopes or distinct approaches ({south}/{north}/{asymmetric})");
                    for(int i=0;i<map.WorkyardCount;i++)
                    {
                        var p=map.Workyard(seat,i);
                        CheckPlate((p.X,p.Y),p.Width,p.Depth);
                    }
                    CatchmentApproaches(map,seat);
                    Console.WriteLine($"PASS {map.Code} bank {seat} peak={peak}mm cross-slope widths={south*pitch}/{north*pitch}mm bank delta={asymmetric}mm perimeter={highSide-lowSide}/{highMouth-lowMouth}mm mixed cells={diagonals}");
                }
            }
        }

        // Docks need a load-bearing apron and a navigable launch axis.
        // A ferry landing needs a passable exit at the actual shoreline
        // contact. Check both on the mouth and the long return, without
        // requiring the same centre or only axis-aligned coast segments.
        private static void InletClearance(RidgeMap survey)
        {
            var map=survey.ForDeployment();
            var sea=map.Coast;
            bool Recedes(ShoreSite p)
            {
                foreach(int side in new[]{-1,1})
                {
                    // The cut lip is closed dry. Test the water beyond it.
                    int edge=side*sea.Pier.DockHalf;
                    var lip=p.At(RidgeCoast.Draft,edge);
                    var rear=p.At(-sea.Pier.DryLength/2,edge);
                    if(!sea.Wet(lip.X,lip.Y) || !sea.Dry(rear.X,rear.Y,0,0)) return false;
                }
                return true;
            }
            var coastSlips=sea.Beaches(OriginX,map.ShelfTop,true);
            var coastRamps=sea.Beaches(OriginX,map.ShelfTop,false);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                string label=$"{map.Code} bank {bank}";
                bool Mouth(ShoreSite p)=>p.Y<=map.ShelfTop && Math.Abs(p.X-OriginX)<RidgeCoast.Reach;
                bool Rear(ShoreSite p)=>p.Y>map.ShelfTop && Math.Abs(p.X-OriginX)>=map.LandMargin;
                bool Dock(ShoreSite p)=>sea.TryDock(p.X,p.Y,out var dock,heading:p.Heading) &&
                    Enumerable.Range(0,RidgeCapacity.PairedSeats).All(owner=>RidgeFleet.CanLaunch(map,dock,owner));
                bool Landing(ShoreSite p)=>RidgeFleet.TryLanding(map,p.X,p.Y,out var landing) &&
                    RidgeConvoy.Fits(map,Hull.Worker,landing.Landing.X,landing.Landing.Y);
                var slips=coastSlips.Where(p=>p.Region==bank).ToArray();
                var ramps=coastRamps.Where(p=>p.Region==bank).ToArray();
                Require(slips.Any(p=>Mouth(p) && Dock(p)) && ramps.Any(p=>Mouth(p) && Landing(p)),
                    "Mouth missing launch or approach "+label);
                Require(slips.Any(p=>Dock(p) && Landing(p) && Recedes(p)),
                    "No shared launch and disembarkation bearing "+label);
                // Require three independent dock-width approaches on each
                // return. Adjacent samples along one short lip count once.
                const int independentDockBearings=3;
                int before=map.ShelfTop-2*sea.Pier.DockHalf,count=0;
                foreach(var p in slips.Where(Rear).OrderBy(p=>p.Y))
                {
                    if(p.Y-before<2*sea.Pier.DockHalf || !Recedes(p) || !Dock(p)) continue;
                    before=p.Y;
                    count++;
                }
                Require(count>=independentDockBearings && ramps.Any(p=>Rear(p) && Landing(p)),
                    $"Missing return ferry exit or independent launch bearings {count} "+label);
            }
        }

        // Test actual relief across both sides of the catchment. A
        // coastline-only change leaves flat or mirrored inland approaches.
        private static void CatchmentApproaches(RidgeMap map,int seat)
        {
            // Follow the oblique reaches back from the mouth. The bank
            // must widen and recede, with actual relief-scale displacement
            // along both axes. One straight wall or a square elbow fails.
            static bool Flared(RidgeCoast chart,int bank)
            {
                bool narrow=false,widen=false;
                int low=int.MaxValue,high=int.MinValue;
                int left=int.MaxValue,right=int.MinValue;
                foreach(var cut in chart.Cuts)
                {
                    if(cut.Region!=bank || cut.Bounds.B>chart.ShelfTop ||
                        Math.Max(Math.Abs(cut.X-OriginX),Math.Abs(cut.EndX-OriginX))>RidgeCoast.Apron+RidgeCoast.Slope) continue;
                    low=Math.Min(low,cut.Bounds.T); high=Math.Max(high,cut.Bounds.B);
                    left=Math.Min(left,cut.Bounds.L); right=Math.Max(right,cut.Bounds.R);
                    if(cut.Bounds.R-cut.Bounds.L<RidgeMap.ReliefPitch) continue;
                    bool east=(cut.EndX>cut.X)==(cut.EndY>cut.Y);
                    if(east==(bank==0)) narrow=true; else widen=true;
                }
                return narrow && widen && high-low>=RidgeCoast.DryLength && right-left>=RidgeCoast.DryLength;
            }
            Require(Flared(map.Coast!,seat),$"{map.Code} bank {seat} has a square river mouth");
            const int pitch=RidgeMap.ReliefPitch,rear=FirstRise+FinalRise;
            int upper=map.Spine-RidgeMap.RingDiameter/2-RidgeMap.GateHalf;
            int asymmetric=0,high=0,peak=0;
            for(int r=RidgeMap.ShelfNear;r<map.LandMargin-RidgeMap.CompactInset;r+=pitch)
            for(int n=SouthY-MaxY+RidgeMap.GateHalf;n<upper;n+=pitch)
            {
                var p=map.SurveyPoint(seat,r,n);
                if(map.Blocked(p.X,p.Y)) continue;
                int h=map.Grade(p.X,p.Y);
                if(Math.Abs(h-map.Grade(2*OriginX-p.X,p.Y))>=FirstRise) asymmetric++;
                if(h>=rear+FirstRise) high++;
                peak=Math.Max(peak,h);
            }
            // Measure a continuous open rise, without assuming that the
            // old feeder coordinates are still walkable after generation.
            int climb=0;
            for(int r=RidgeMap.ShelfNear;r<map.LandMargin-RidgeMap.CompactInset;r+=4*pitch)
            {
                int lo=int.MaxValue,hi=int.MinValue;
                for(int n=RidgeMap.OldNorth;n<=upper;n+=pitch)
                {
                    var p=map.SurveyPoint(seat,r,n);
                    if(!map.Clear(p.X,p.Y+pitch,p.X,p.Y)) { lo=int.MaxValue;hi=int.MinValue;continue; }
                    int h=map.Grade(p.X,p.Y);
                    lo=Math.Min(lo,h);hi=Math.Max(hi,h);
                    climb=Math.Max(climb,hi-lo);
                }
            }
            // A real area of new relief and reachable high ground, plus
            // a longitudinal climb. Isolated spikes and edge-only changes fail.
            string label=$"{map.Code} bank {seat} interior peak={peak}mm "+
                $"high/asymmetric={high}/{asymmetric} cells open rise={climb}mm";
            Require((long)asymmetric*pitch*pitch>=RidgeMap.RingDiameter*RidgeMap.RingDiameter &&
                (long)high*pitch*pitch>=RidgeMap.GateHalf*RidgeMap.GateHalf &&
                climb>=2*FirstRise,"Insufficient catchment relief "+label);
            Console.WriteLine("PASS catchment "+label);
        }
    }
}
