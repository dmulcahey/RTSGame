#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Reopening a blueprint runs the same generator twice. Pin its
        // physical result alongside the peer identity on the shelf and
        // the existing mixed-route replay draw. A changed physical survey
        // requires a version change and independently verified witnesses.
        private static string SurveyWitness(RidgeMap map)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            writer.Write(map.Blueprint());
            writer.Write(map.Fingerprint);
            writer.Write(map.LoadSeed);
            writer.Write(map.Width);
            writer.Write(map.Height);
            writer.Write(map.Tributaries.Length);
            foreach(var reach in map.Tributaries)
            {
                writer.Write(reach.X);
                writer.Write(reach.Low);
                writer.Write(reach.High);
                writer.Write(reach.Group);
                writer.Write(map.Grade(reach.X,(reach.Low+reach.High)/2));
            }
            // Also cover dry divides and shelves between surveyed channels.
            const int step=16*RidgeMap.ReliefPitch;
            for(int y=map.Top;y<map.Bottom;y+=step)
            for(int x=map.Coast.Left;x<map.Coast.Right;x+=step)
                writer.Write(map.Grade(x,y));
            // Start coordinates and route classifications can change without
            // touching the coarse relief samples. Include order and widths
            // for both the traversable hints and the actual engineered cuts.
            for(int index=0;index<map.ActivePads;index++)
            {
                var pad=map.Pad(index);
                writer.Write(pad.X);
                writer.Write(pad.Y);
            }
            writer.Write(RidgeMap.CampusSites);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int slot=0;slot<RidgeMap.CampusSites;slot++)
            {
                var site=map.Campus(bank,slot);
                writer.Write(site.X);
                writer.Write(site.Y);
            }
            void Legs(ReadOnlySpan<RidgeMap.CrossingApproach> legs)
            {
                writer.Write(legs.Length);
                foreach(var leg in legs)
                {
                    writer.Write(leg.Span);
                    writer.Write(leg.X);
                    writer.Write(leg.Y);
                    writer.Write(leg.TX);
                    writer.Write(leg.TY);
                    writer.Write(leg.HalfWidth);
                    writer.Write(leg.Natural ? 1 : 0);
                }
            }
            Legs(map.TravelApproaches);
            Legs(map.CrossingApproaches);
            // A travel hint alone cannot establish a deck or its grade.
            writer.Write(map.TidalSpans.Length);
            foreach(var span in map.TidalSpans)
            {
                writer.Write(span.X);
                writer.Write(span.Y);
                writer.Write(span.TX);
                writer.Write(span.TY);
                writer.Write(span.HalfWidth);
                writer.Write(span.StartHeight);
                writer.Write(span.EndHeight);
            }
            // A shifted sea edge or missing rock apron can leave the public
            // fields, inland relief grid and every crossing unchanged.
            writer.Write(map.Coast.Cuts.Length);
            foreach(var cut in map.Coast.Cuts)
            {
                writer.Write(cut.X);
                writer.Write(cut.Y);
                writer.Write(cut.EndX);
                writer.Write(cut.EndY);
                writer.Write(cut.Region);
                writer.Write(cut.ApronDepth);
            }
            // Resource placement depends on earlier deposits and dry
            // clearance. A map can keep every pad and still move a seam.
            writer.Write(map.SiteTotal);
            for(int index=0;index<map.SiteTotal;index++)
            {
                var site=map.Site(index);
                writer.Write(site.Seat);
                writer.Write(site.Type);
                writer.Write(site.X);
                writer.Write(site.Y);
            }
            // Root sockets and their flare sizes govern travel and founding
            // clearance. They can change even when all surveyed lots survive.
            writer.Write(RidgeMap.FlareMmPerMetre);
            writer.Write(RidgeMap.MinFlare);
            writer.Write(RidgeMap.MaxFlare);
            foreach(var stem in map.HighlandForest())
            {
                writer.Write(stem.X);
                writer.Write(stem.Y);
                writer.Write(stem.Radius);
            }
            writer.Flush();
            return Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0,(int)bytes.Length)));
        }

        private static bool TidalLink(RidgeMap.CrossingApproach leg,RidgeMap.TidalSpan span)=>
            (leg.X,leg.Y,leg.TX,leg.TY)==(span.X,span.Y,span.TX,span.TY);

        private static bool HasNaturalGround(RidgeMap map)
        {
            var spans=map.TidalSpans.ToArray();
            return map.TravelApproaches.ToArray().Any(leg=>leg.Natural && !spans.Any(span=>TidalLink(leg,span)));
        }

        // A Thimble wheel could overhang the wet edge by one millimetre
        // when the water clip used the parked width during translation.
        // Test the clip itself so an unrelated later blockage cannot pass.
        private static void CheckTidalWheel(RidgeMap field,RidgeMap.TidalSpan deck)
        {
            const Hull kind=Hull.Thimble;
            int dx=Math.Sign(deck.TX-deck.X),dy=Math.Sign(deck.TY-deck.Y);
            int heading=RidgeConvoy.Bearing(dx,dy);
            int edge=deck.HalfWidth-RidgeConvoy.Half(field.Scale.Site(kind).Width);
            bool Clear(int offset)
            {
                int x=deck.X+dy*offset,y=deck.Y+dx*offset;
                int tx=deck.TX+dy*offset,ty=deck.TY+dx*offset;
                var body=RidgeConvoy.SweepBody(kind,x,y,tx,ty,heading,field.Scale);
                return field.SiteObstaclesClear(body,(x,y,tx,ty));
            }
            Require(edge>0 && Clear(edge) && !Clear(edge+1),
                $"Tidal wheel clearance changed at the surveyed edge on {field.Code}");
        }

        // Use real survey contacts independently of the route solver. A
        // straight hint must not grade the bed or admit other wet footprints.
        private static void CheckTidalSpans(RidgeMap map)
        {
            // The active upstream crossing belongs to the main river. Its
            // two ends can lie on the same side of the chart origin. Only
            // permanent switchbacks follow a single bank's natural hints.
            const int id=RidgeMap.Upstream;
            var deck=map.UpstreamDeck;
            int centre=map.SpanX(id),y0=map.SpanY(id),half=map.SpanHalfLength(id);
            Require(map.Open(id) && map.TidalSpans.ToArray().Count(s=>s.Equals(deck))==1 &&
                half>RidgeMap.GapHalf(id) && (deck.X,deck.Y)==(centre-half,y0) &&
                (deck.TX,deck.TY)==(centre+half,y0) && map.BridgeAnchor(id,0)==(deck.X,deck.Y) &&
                map.BridgeAnchor(id,1)==(deck.TX,deck.TY) &&
                deck.X<map.MainCourse(y0) && map.MainCourse(y0)<deck.TX && map.TributaryWet(map.MainCourse(y0),y0),
                $"Lost the surveyed upstream crossing on {map.Code}");
            var closed=map.WithPassages(map.OpenMask&~(1<<id));
            Require(!closed.TidalSupport(centre,y0,out _) &&
                !RidgeConvoy.Clear(closed,Hull.Worker,deck.X,deck.Y,deck.TX,deck.TY) &&
                closed.TidalSpans.ToArray().Where(s=>!closed.UpstreamSection(s))
                    .SequenceEqual(map.TidalSpans.ToArray().Where(s=>!s.Equals(deck))),
                $"Upstream breach left a crossing or changed a permanent deck on {map.Code}");
            // Both approaches may cross tributaries on the same bank.
            // Two decks with slightly different seats can overlap and disagree
            // on the running height. Compare physical extents independently.
            static bool Separate(ReadOnlySpan<RidgeMap.TidalSpan> spans)
            {
                for(int i=1;i<spans.Length;i++)
                for(int j=0;j<i;j++)
                {
                    var a=spans[i];
                    var b=spans[j];
                    if(Math.Max(a.Left,b.Left)<=Math.Min(a.Right,b.Right) &&
                        Math.Max(a.Top,b.Top)<=Math.Min(a.Bottom,b.Bottom)) return false;
                }
                return true;
            }
            var inset=new RidgeMap.TidalSpan(deck,deck.X+1,deck.TX-1);
            Require(!Separate(new[]{deck,inset}) && Separate(map.TidalSpans),
                $"Overlapping surveyed deck footprints on {map.Code}");
            foreach(var span in map.TidalSpans)
            {
                int bank=RidgeBridgePermit.BankOf(span.X);
                var links=map.TravelApproaches.ToArray().Where(leg=>TidalLink(leg,span)).ToArray();
                bool upstream=span.Equals(deck);
                Require(map.UpstreamSection(span)==upstream &&
                    (span.X==span.TX)!=(span.Y==span.TY) && span.HalfWidth>=RidgeLayout.LaneHalfWidth &&
                    (upstream || RidgeBridgePermit.BankOf(span.TX)==bank &&
                        links.Length==1 && links[0].Bank==bank && links[0].Natural && links[0].HalfWidth==span.HalfWidth) &&
                    !map.CrossingApproaches.ToArray().Any(leg=>TidalLink(leg,span)),
                    $"Missing, duplicate or graded tidal route on {map.Code} bank {bank}");
                bool Landing(int x,int y,int height)=>height==map.InlandGrade(x,y) &&
                    span.Height(x,y)==height && height-RidgeMap.TidalSpan.Thickness>RidgeCoast.Water &&
                    !map.RiverWet(x,y) && map.DryTidalSweep(x,y,x,y,span.HalfWidth,span.HalfWidth);
                Require(Landing(span.X,span.Y,span.StartHeight) && Landing(span.TX,span.TY,span.EndHeight) &&
                    RidgeConvoy.Clear(map,Hull.Worker,span.X,span.Y,span.TX,span.TY) &&
                    RidgeConvoy.Clear(map,Hull.Worker,span.TX,span.TY,span.X,span.Y),
                    $"Unsupported tidal landing or blocked worker on {map.Code} bank {bank}");
                int dx=Math.Sign(span.TX-span.X),dy=Math.Sign(span.TY-span.Y);
                int run=Math.Abs(span.TX-span.X)+Math.Abs(span.TY-span.Y);
                bool crossed=false;
                for(int step=RidgeMap.ReliefPitch/2;step<run;step+=RidgeMap.ReliefPitch/2)
                {
                    int x=span.X+dx*step,y=span.Y+dy*step;
                    if(!map.TributaryWet(x,y)) continue;
                    long rise=(long)(span.EndHeight-span.StartHeight)*step;
                    long plane=(long)span.StartHeight*run+rise;
                    int top=(int)Math.Round((decimal)plane/run,MidpointRounding.AwayFromZero);
                    // Visibility uses the continuous plane. Integer actor
                    // support can round below it on an inclined deck.
                    var bound=map.FanHeight(x,y,x,y);
                    Require(bound.Low<=top && bound.High>=top &&
                        (long)bound.Low*run<=plane && (long)bound.High*run>=plane,
                        $"Visibility clipped the tidal deck on {map.Code} at {x},{y}");
                    Require(map.RiverWet(x,y) && map.InlandGrade(x,y)<=RidgeCoast.Water &&
                        top==span.Height(x,y) && top-RidgeMap.TidalSpan.Thickness>RidgeCoast.Water &&
                        map.TidalSupport(x,y,out int support) && support==top && map.SupportGrade(x,y)==top,
                        $"Missing water or submerged girder on {map.Code} at {x},{y}");
                    if(crossed) continue;
                    for(int row=0;row<map.TidalWalls.Length;row++)
                    {
                        var box=map.TidalWalls[row];
                        if(x<box.L || x>box.R || y<box.T || y>box.B) continue;
                        int wall=map.WaterWallStart+map.Coast.WaterBoxes.Length+row;
                        bool Pass(int r,int offset=0,int error=0)=>
                            map.DryTidalMargin(wall,(box.L-r+error,box.T-r,box.R+r,box.B+r),
                                x+dy*offset,y+dx*offset,x+dy*offset,y+dx*offset,r,r,0,1);
                        int worker=map.Scale.Wall(Hull.Worker);
                        int outside=span.HalfWidth+1;
                        Require(!map.TidalSupport(x+dy*outside,y+dx*outside,out _) &&
                            Pass(worker) && !Pass(worker,error:1) && !Pass(span.HalfWidth+1) &&
                            !Pass(span.HalfWidth-1,offset:2),
                            $"Tidal support or wall identity changed on {map.Code} at {x},{y}");
                        crossed=true;
                        break;
                    }
                }
                Require(crossed,$"Tidal span has no wet channel on {map.Code} bank {bank}");
            }
        }

        // Check both widths against the chart the simulation actually uses.
        // Probe 125 mm to either side, clear of integer lip rounding but
        // within the shallow fringe. Exposed rock is already part of land.
        private static void CheckShoreContact(RidgeMap map)
        {
            const int probe=125;
            var coast=map.Coast;
            // Both return channels must stay connected around the northern
            // capes. Check actual swept hull clearance and reject even one
            // millimetre beyond each of the four playable limits.
            int pad=coast.Marine.StandOff;
            int left=coast.Left+pad,right=coast.Right-pad,top=coast.Top+pad,bottom=coast.Bottom-pad;
            Require(coast.Clear(left,bottom,left,top) && coast.Clear(left,top,right,top) &&
                coast.Clear(right,top,right,bottom),$"Closed outer shipping lane on {map.Code}");
            Require(!coast.Navigable(left-1,top) && !coast.Navigable(right+1,top) &&
                !coast.Navigable(left,top-1) && !coast.Navigable(left,bottom+1) &&
                !coast.Navigable(right,bottom+1),$"Ship crossed the survey limit on {map.Code}");
            Require(map.Contains(coast.Left,coast.Top) && map.Contains(coast.Right,coast.Bottom) &&
                !map.Contains(coast.Left-1,coast.Top) && !map.Contains(coast.Right+1,coast.Bottom) &&
                !map.Contains(coast.Left,coast.Top-1) && !map.Contains(coast.Right,coast.Bottom+1) &&
                DirectiveCodec.Point(coast.Left,coast.Top) && DirectiveCodec.Point(coast.Right,coast.Bottom),
                $"Command bounds disagree with the coastal chart on {map.Code}");
            // Drainage may use the entire catchment to choose its course.
            // No reach may be published in the outer coastal triangles.
            foreach(var reach in map.Tributaries)
                Require(Math.Abs(reach.X-RidgeLayout.OriginX)+RidgeMap.ReliefCollar<=map.LandMargin,
                    $"Inland channel meets the side sound on {map.Code} at {reach.X}");
            int exposed=0;
            foreach(var cut in coast.Cuts)
            {
                if(cut.ApronDepth<=0) continue;
                exposed++;
                var lip=cut.At(cut.Length/2);
                var normal=ShoreSite.Unit(cut.EndY-cut.Y,cut.X-cut.EndX);
                int dx=(int)Math.Round(probe*normal.X),dy=(int)Math.Round(probe*normal.Y);
                // Wet and Dry both read the same directed chord. Check
                // its outward direction independently of that half-plane.
                // Northern aprons face north, flank aprons face their sea.
                int east=lip.X-RidgeLayout.OriginX;
                bool seaward=Math.Abs(east)<coast.SideStart ? normal.Y<0 : normal.X*east>0;
                Require(seaward && !coast.Wet(lip.X,lip.Y) && coast.Dry(lip.X-dx,lip.Y-dy,1,1) &&
                    coast.Wet(lip.X+dx,lip.Y+dy) && !coast.Navigable(lip.X+dx,lip.Y+dy),
                    $"Broken rock and water contact on {map.Code} at {lip}");
            }
            Require(exposed>0,$"Missing exposed shore rock on {map.Code}");

            // Cheap whole-map regression on the two public survey fixtures.
            // Sample the actual waterline, independent of the construction
            // margin. Broad bays must survive across several transects, with
            // separate headlands and different returns on opposite sides.
            // Revisit these proportions when the basin scale changes.
            const int rows=32,pitch=8000;
            int depth=coast.Bottom-coast.ShelfTop;
            int Inset(int edge,int direction,int y)
            {
                int distance=0;
                while(distance<(coast.Right-coast.Left)/2 && coast.Wet(edge+direction*distance,y))
                    distance+=pitch;
                return distance;
            }
            bool OpenCoast(int[] a,int[] b)
            {
                int deep=0,offset=0;
                for(int i=0;i<rows;i++)
                {
                    if(Math.Max(a[i],b[i])>depth/3) deep++;
                    offset+=Math.Abs(a[i]-b[i]);
                }
                return deep>=rows/8 && offset>=rows*depth/12 &&
                    a.Max()-a.Min()>depth/6 && b.Max()-b.Min()>depth/6;
            }
            var west=new int[rows];
            var eastBank=new int[rows];
            for(int i=0;i<rows;i++)
            {
                int y=coast.ShelfTop+(2*i+1)*depth/(2*rows);
                west[i]=Inset(coast.Left,1,y);
                eastBank[i]=Inset(coast.Right,-1,y);
            }
            Require(OpenCoast(west,eastBank),$"Boxed or mirrored coast on {map.Code}");
            int[] Boxed(int[] bank)=>bank.Select(d=>Math.Min(d,depth/4)).ToArray();
            Require(!OpenCoast(west,west) && !OpenCoast(Boxed(west),Boxed(eastBank)),
                "Asymmetric bay check accepted a mirrored or clipped coast");
        }

        private const string WideSurveyWitness="7B00E72C3B3124A920201ABAC3D06F98C6FCF6B0C3DCD5AE0698AD2709AB7BEB";

        // The public blueprint, raw survey and deployed view must agree.
        // Reject an obsolete header even when the fields and checksum are valid.
        private static void SurveyRecords()
        {
            int extension=RidgeMap.Fields-1;
            var first=RidgeMap.Generate(0,true,expanded:false,rich:false);
            var last=RidgeMap.Generate(RidgeMap.ShelfVariants-1,false);
            static void CheckPhysical(RidgeMap map,string expected)
            {
                CheckTidalSpans(map);
                string actual=SurveyWitness(map);
                Require(actual==expected,
                    $"Physical survey changed for v{RidgeMap.Version} {map.Code}: {actual}");
            }
            // A physically dry approach can lose its exit after grading.
            // Check all six founding sites on the finished wide survey.
            Require(last.Playable(),$"Unusable crossing approaches on {last.Code}");
            CheckPhysical(last,WideSurveyWitness);
            // The compact opening also exercises a deposit near a workshop
            // whose swept footprint must clear the earlier ore sites.
            var compactControl=RidgeMap.Generate(68231,true);
            CheckPhysical(compactControl,"3D12AB5BC4661444CAD494D0CFE419F267B4CC391EF9B8C58D91FC2BB308D4E4");
            // The diagnostic workload admits 68231 wide only. A copied
            // compact stamp can defeat every camera for the same draw.
            Require(!DuelView.AdmittedLandscape(compactControl,68231),
                "Compact draw was admitted as the measured wide landscape");
            Require(!first.Expanded && !first.Rich && last.Expanded && last.Rich &&
                last[extension]-first[extension]+1==4*RidgeMap.ShelfVariants,
                "Missing resource settings or survey shapes");
            foreach(var survey in new[]{first,last})
            {
                CheckShoreContact(survey);
                string line=survey.Blueprint();
                var raw=Enumerable.Range(0,RidgeMap.Fields).Select(i=>survey[i]).ToArray();
                var wire=new RidgeMap(raw);
                Require(line.StartsWith(RidgeMap.Version.ToString(CultureInfo.InvariantCulture)+",0,",StringComparison.Ordinal) &&
                    survey.AutomaticDistricts && survey[RidgeMap.LandFields]==0 &&
                    survey.ActivePads==RidgeLayout.PairedPadCount &&
                    wire.SameSurvey(survey) && wire.Code==survey.Code && wire.SurveyStamp==survey.SurveyStamp &&
                    wire.TidalSpans.ToArray().SequenceEqual(survey.TidalSpans.ToArray()) &&
                    wire.HighlandForest().SequenceEqual(survey.HighlandForest()) &&
                    RidgeMap.TryBlueprint(line,out var copy) && copy.SameSurvey(survey) && copy.SurveyStamp==survey.SurveyStamp && copy.Blueprint()==line &&
                    copy.TidalSpans.ToArray().SequenceEqual(survey.TidalSpans.ToArray()) &&
                    copy.HighlandForest().SequenceEqual(survey.HighlandForest()) &&
                    copy.Coast.Cuts.ToArray().SequenceEqual(survey.Coast.Cuts.ToArray()) && copy.Coast.Seams.SequenceEqual(survey.Coast.Seams) &&
                    copy.Coast.Shoals.SequenceEqual(survey.Coast.Shoals),
                    $"Survey, public wire or terrain changed across reload {survey.Code}");
                var worker=wire.Scale.For(Side.FarShore,Hull.Worker);
                // Test an oversize vehicle on the full shelf and one just
                // inside the original clearance diameter on compact ground.
                int radius=wire.Scale.Wall(Hull.Worker);
                int width=survey==last ? 3*radius : 2*radius-1;
                var physical=wire.Scale.With(new RidgeScaleEdit(worker.Key,width:width));
                var changed=wire.WithScale(physical);
                Require(!wire.SameSurvey(changed) && changed.SurveyStamp!=wire.SurveyStamp &&
                    changed.ForDeployment().SameSurvey(changed) && changed.ForDeployment().SurveyStamp==changed.SurveyStamp &&
                    changed.Playable() && changed.WithScale(wire.Scale).SameSurvey(survey),
                    $"Scale change lost a supported opening or reused stale geometry on {wire.Code}");

                string payload=line[line.IndexOf(',')..];
                foreach(int wrong in new[]{RidgeMap.Version-1,RidgeMap.Version+1})
                    Require(!RidgeMap.TryBlueprint(wrong.ToString(CultureInfo.InvariantCulture)+payload,out _),
                        $"Unexpected blueprint version {wrong} accepted");
                // Keep field and stamp controls separate. The decimal string
                // previously accepted on its own is no longer a full blueprint.
                int end=line.LastIndexOf(',');
                string fields=line[..end], suffix=line[end..];
                int start=fields.LastIndexOf(',')+1;
                Require(suffix==","+survey.SurveyStamp.ToString("X16",CultureInfo.InvariantCulture) &&
                    fields[start..]==survey[extension].ToString(CultureInfo.InvariantCulture),
                    "Wrong extension or missing survey stamp");
                string wrongStamp=(survey.SurveyStamp^0x100000001UL).ToString("X16",CultureInfo.InvariantCulture);
                foreach(string bad in new[]{fields,fields+",",line[..^1],fields+","+wrongStamp,fields+",0"+suffix})
                    Require(!RidgeMap.TryBlueprint(bad,out _),"Missing, stale or displaced survey stamp accepted");
                string prefix=fields[..start];
                foreach(int field in new[]{0,first[extension]-1,last[extension]+1})
                {
                    raw[extension]=field;
                    bool rejected=false;
                    try { _=new RidgeMap(raw); }
                    catch(ArgumentException) { rejected=true; }
                    Require(rejected && !RidgeMap.TryBlueprint(prefix+field.ToString(CultureInfo.InvariantCulture)+suffix,out _),
                        $"Unassigned wire or blueprint extension {field} accepted");
                }
                // A stale stamp alone cannot prove the district field was
                // rejected. Exercise the same malformed counts on raw input.
                raw[extension]=survey[extension];
                foreach(int capacity in new[]{RidgeMap.Banks-1,RidgeMap.MaxStarts+1,
                    RidgeMap.Banks*(RidgeCapacity.Participants+1)})
                {
                    raw[RidgeMap.LandFields]=capacity;
                    bool rejected=false;
                    try { RidgeMap.ValidatePlan(raw); }
                    catch(ArgumentException) { rejected=true; }
                    Require(rejected && !RidgeMap.TryBlueprint(RidgeMap.Version+","+capacity+line[line.IndexOf(',',line.IndexOf(',')+1)..],out _),
                        $"Invalid board capacity {capacity} accepted");
                }
            }
        }

        // Menu draws are signed. Verify normalization before replaying the
        // public seed and exercising the same cover edit made by Admin.
        private static void FreshCoasts()
        {
            int cover=RidgeConfig.Standard.CoverCount;
            // Compact 1 was refused when the nearest and largest eastern
            // districts coincided. Confirm the original draw, an actual
            // Watch opening, and rejection of a deliberately blocked haul.
            Require(RidgeMap.TryRollBoard(1,true,cover,null,out var inlet) &&
                inlet.SourceSeed==1 && inlet.Playable(RidgeConfig.Standard) &&
                inlet.SameSurvey(RidgeMap.Generate(1,true,cover)),"Lost the compact inland opening");
            var live=Scenario.Watch(Side.FarShore,RidgeConfig.Standard,inlet,0);
            var east=live.Observe(1);
            var home=RidgeHomestead.FoundingHQ(east,1);
            Require(home!=null && (home.X,home.Y)==inlet.Pad(east.HomePad),"Changed the selected eastern district");
            var yard=new RidgeSite(home!);
            int lane=RidgeLayout.SlotCount/2;
            int node=RidgeLayout.HomeNode(east.HomePad);
            var load=east.Layout.OpeningPickup(node,lane);
            var deposit=east.Layout.Site(node);
            var door=yard.Delivery(lane,deposit.Y<yard.Y);
            var wall=new RidgeSite(-1,1,Hull.Tower,door.X,door.Y,scale:inlet.Scale);
            var blocked=east.Layout.WithSites(new[]{yard,wall},east.Layout.Supports);
            bool Clear(RidgeMap field)=>RidgeConvoy.Clear(field,Hull.Worker,load.X,load.Y,door.X,door.Y);
            Require(load.X!=door.X && Clear(east.Layout) && !Clear(blocked),
                $"Missing off-axis delivery or obstruction on {inlet.Code}: {load} to {door}");
            var field=RidgeConfig.Setting(RidgeConfig.CoverIndex);
            int change=cover==field.Min ? field.Max : field.Min;
            foreach(int seed in new[]{int.MinValue,-76039,int.MaxValue})
            foreach(bool compact in new[]{false,true})
            {
                Require(RidgeMap.TryRollBoard(seed,compact,cover,null,out var map) &&
                    map.Expanded && map.Rich && map.AutomaticDistricts && map.Capacity==RidgeMap.MaxStarts &&
                    (map.Width,map.Height)==RidgeMap.SurveyDimensions(compact) &&
                    map.Coast.Right-map.Coast.Left==map.Width*1000 &&
                    map.Coast.Bottom-map.Coast.Top==map.Height*1000 && map.CoverCount==cover &&
                    map.SourceSeed==(seed&int.MaxValue) && map.SameSurvey(RidgeMap.Generate(seed,compact,cover)),
                    $"Fresh roll seed={seed} compact={compact} returned v{RidgeMap.Version} {map.Code}");
                Require(map.Playable(RidgeConfig.Standard) &&
                    RidgeConfig.Standard.TrySet(RidgeConfig.CoverIndex,change,out var mismatched) &&
                    !map.Playable(mismatched) &&
                    !RidgeMap.TryRollBoard(seed,compact,field.Max+field.Step,map,out var retained) && retained==map,
                    $"Opening settings disagreement or invalid roll replaced survey {map.Code}");
                // A new survey must start the same match that Playable admitted.
                // Seed zero previously put a headquarters on unsupported ground.
                if(map.SourceSeed==0)
                {
                    foreach(int draw in new[]{0,RidgeMap.PairedDrawCount-1})
                    {
                        var watch=Scenario.Watch(Side.Custodians,RidgeConfig.Standard,map,draw);
                        for(int seat=0;seat<RidgeMap.Banks;seat++)
                        {
                            var report=watch.Observe(seat);
                            int slot=seat==0 ? draw%RidgeMap.StartsPerBank : draw/RidgeMap.StartsPerBank;
                            int pad=RidgeLayout.Candidate(seat,slot);
                            var hq=RidgeHomestead.FoundingHQ(report,seat);
                            Require(report.HomePad==pad && report.HomeFor(1-seat)<0 &&
                                report.Layout.SameSurvey(map) && report.Layout.FreePlacement &&
                                hq!=null && (hq.X,hq.Y)==map.Pad(pad) && new RidgeSite(hq).Foundation(report.Layout).Supported &&
                                report.Stock==report.Config.StartAlloy && report.Rare==report.Config.StartRare,
                                $"Invalid or disclosed opening {map.Code} draw={draw} seat={seat}");
                        }
                        watch.Advance((1000000L+Duel.Rate-1)/Duel.Rate);
                        Require(watch.Tick==1,$"Fresh Watch did not start {map.Code} draw={draw}");
                    }
                }
                Require(map.Resite(map.Station,change,compact,out var edited) &&
                    edited.CoverCount==change && edited.SourceSeed==map.SourceSeed &&
                    RidgeMap.TryBlueprint(edited.Blueprint(),out var loaded) && loaded.SameSurvey(edited) &&
                    edited.Resite(map.Station,cover,compact,out var original) && original.SameSurvey(map),
                    $"Cover edit changed survey generation seed={seed} compact={compact} {map.Code}");
                Require(!map.Resite(map.Station,field.Max+field.Step,compact,out var kept) && kept==map,
                    "Invalid cover edit replaced the original survey");
                Console.WriteLine($"BOARD draw={seed} compact={compact} seed={map.SourceSeed} board={map.Code} stamp={map.SurveyStamp:X16}");
            }
        }

        public static void BoardLibraryChecks()
        {
            var root=Directory.CreateTempSubdirectory("RidgeBoardLibrary-");
            try
            {
                var host=new RidgePresets(root.FullName);
                var guest=new RidgePresets(Path.Combine(root.FullName,"guest"));
                var initial=RidgeConfig.Standard;
                Require(!host.TryOpenBoard(0,initial,out int empty,out _,out string error) &&
                    empty==0 && error.Length>0,"Empty map history");
                var draft=initial.ToArray();
                for(int i=0;i<draft.Length;i++)
                {
                    var field=RidgeConfig.Setting(i);
                    // Vary each category independently of the writer's key list.
                    // Cover travels in the survey. The rest must survive an ore save.
                    if(field.Group is "Deposits" or "Inland" or "Density" or "Coastal ore")
                        draft[i]=field.Initial==field.Min ? field.Max : field.Min;
                }
                Require(RidgeConfig.TryCreate(draft,out var ore),"Map-specific deposit setup");
                Require(initial.TrySet(0,initial[0]+RidgeConfig.Setting(0).Step,out var local) &&
                    host.TrySetDefault(local,out _),"Other draft setup");
                SurveyRecords();
                FreshCoasts();
                var basis=RidgeMap.Generate(68231,false,ore.CoverCount);
                Require(RidgeMap.TryRollBoard(68231,false,ore.CoverCount,null,out var regular) &&
                    regular.SameSurvey(basis) && RidgeMap.SurveyDimensions(false)==(regular.Width,regular.Height),
                    "Fresh roll changed the production survey");
                // At paired size, an explicit full set of districts and
                // automatic expansion offer the same number of pads. Only
                // the latter may expand for a larger roster.
                var fixedSize=regular.WithCapacity(regular.Capacity);
                string fixedLine=fixedSize.Blueprint();
                Require(regular.AutomaticDistricts && !fixedSize.AutomaticDistricts &&
                    fixedSize[RidgeMap.LandFields]==regular.Capacity && fixedSize.ActivePads==regular.ActivePads &&
                    !regular.SameSurvey(fixedSize) && regular.SurveyStamp!=fixedSize.SurveyStamp &&
                    regular.MatchesDraw(68231,false,ore.CoverCount) && !fixedSize.MatchesDraw(68231,false,ore.CoverCount) &&
                    RidgeMap.TryBlueprint(fixedLine,out var explicitCopy) && !explicitCopy.AutomaticDistricts &&
                    explicitCopy.SameSurvey(fixedSize) && explicitCopy.AutomaticCapacity().SameSurvey(regular) &&
                    !RidgeMap.TryBlueprint(fixedLine[..fixedLine.LastIndexOf(',')]+","+
                        regular.SurveyStamp.ToString("X16",CultureInfo.InvariantCulture),out _),
                    "Automatic and explicit districts merged or accepted a stale survey stamp");
                var a=regular.WithCapacity(RidgeMap.MaxStarts-1);
                // Only this private lens is calibrated to an exact survey.
                // Check that it still crosses a real cliff before capture.
                var compact=RidgeMap.Generate(615,true,initial.CoverCount);
                Require(DuelView.AdmittedLandscape(compact,615) &&
                    DuelView.AdmittedLandscape(RidgeMap.Generate(249806689,true),249806689),
                    "Compact Watch landscape drifted from the admitted physical survey");
                CheckTidalSpans(regular);
                CheckTidalSpans(compact);
                // Cliff heights alone missed a stranded western landing on
                // compact 615. Recheck its surveyed endpoints (mm) both ways
                // and the actual graded vertices after a cold blueprint load.
                var lip=(X:-59774,Y:-1101752);
                var inland=(X:-83158,Y:-1091000);
                int wall=compact.Scale.Wall(Hull.Worker),rise=compact.TurnGrade(Hull.Worker);
                bool Joined(RidgeMap m)=>m.GroundPassage(lip.X,lip.Y,inland.X,inland.Y,wall,wall,rise) &&
                    m.GroundPassage(inland.X,inland.Y,lip.X,lip.Y,wall,wall,rise);
                Require(!compact.Coast.Fans.IsEmpty && Joined(compact) &&
                    RidgeMap.TryBlueprint(compact.Blueprint(),out var rebuilt) && Joined(rebuilt) &&
                    compact.Coast.Fans.SequenceEqual(rebuilt.Coast.Fans) &&
                    compact.Coast.Fans.ToArray().All(p=>p.Height>RidgeCoast.Water &&
                        rebuilt.Coast.CoastalVertex(p.X,p.Y)==p.Height),
                    $"Missing or displaced coastal landing on {compact.Code}");
                Require(regular.TidalSpans.ToArray().Any(s=>!regular.UpstreamSection(s)) ||
                        compact.TidalSpans.ToArray().Any(s=>!compact.UpstreamSection(s)),
                    "No fixed tidal crossing on either production control");
                const int x=RidgeLayout.OriginX-583000,run=4*RidgeMap.ReliefPitch;
                int y=compact.MainY-610000;
                int near=compact.Grade(x,y),far=compact.Grade(x,y-run);
                Require(far-near>run && compact.CliffBank(x,y-run/2,0,run/2) && near==21545 && far==37186,
                    $"Compact cliff ground changed on {compact.Code}: {near}/{far} mm. Recheck Watch motion witnesses.");
                Require(RidgeMap.TryRollBoard(615,true,initial.CoverCount,a,out var b) &&
                    b.Expanded==a.Expanded && b.Rich==a.Rich && !b.AutomaticDistricts && b.Capacity==a.Capacity &&
                    b.CoverCount==initial.CoverCount && b.Width!=a.Width && b.SurveyStamp!=a.SurveyStamp &&
                    b.SameSurvey(compact.WithCapacity(a.Capacity)),
                    "Reroll lost the selected resources, width or capacity");
                Require(!RidgeMap.TryRollBoard(0,true,0,b,out var kept) && kept==b,
                    "Invalid roll replaced the current map");
                foreach(string invalid in new[]{"","  ","/","..","A\nB"," Port","North ",new string('x',RidgePresets.NameLength+1)})
                    Require(!host.TrySaveBoard(invalid,a,null,out int slot,out string why) &&
                        slot==0 && why.Length>0,"Invalid map name "+invalid);
                const string title="Meridian bay 1";
                Require(host.TrySaveBoard(title,a,ore,out int first,out error) && first==1,
                    "Cannot name a board "+error);
                string path=Path.Combine(root.FullName,"Boards");
                string Slot(int n)=>Path.Combine(path,n.ToString("D8",CultureInfo.InvariantCulture)+".txt");
                string record=File.ReadAllText(Slot(1));
                for(int i=0;i<draft.Length;i++)
                {
                    if(i==RidgeConfig.CoverIndex || draft[i]==initial[i]) continue;
                    string key=RidgeConfig.Setting(i).Key;
                    Require(record.Contains("\n"+key+"="+draft[i].ToString(CultureInfo.InvariantCulture)+"\n"),
                        $"Named map omitted or changed ore setting {key}");
                }
                Require(!record.Contains("startAlloy") && !record.Contains("thinkTicks") &&
                    !record.Contains("attackStrength") && !record.Contains("fog") && !a.Blueprint().Contains(title),
                    "Map contains unrelated local preferences or title is public");
                Require(host.TrySaveBoard(title,b,null,out int second,out _) && second==2 &&
                    host.TrySaveBoard("Renamed on land",b,null,out int third,out _) && third==3 &&
                    File.ReadAllText(Slot(1))==record,"Reuse of a name overwrote a map");
                var reopened=new RidgePresets(root.FullName);
                Require(reopened.TryOpenBoard(0,local,out int last,out var renamed,out _) &&
                    last==3 && renamed.Slot==3 && !renamed.HasDeposits && renamed.Setup.Equals(local) &&
                    renamed.Title=="Renamed on land" && renamed.Map.Blueprint()==b.Blueprint() &&
                    renamed.Map.TidalSpans.ToArray().SequenceEqual(b.TidalSpans.ToArray()),
                    "Latest lost a name or changed the current rules");
                Require(reopened.TryOpenBoard(2,local,out _,out var loadedB,out _) &&
                    loadedB.Title==title && loadedB.Map.SameSurvey(renamed.Map) &&
                    loadedB.Map.Agreement(local)==renamed.Map.Agreement(local),
                    "Private name changed agreement");
                Require(reopened.TryOpenBoard(1,local,out _,out var loadedA,out _) &&
                    loadedA.Title==title && loadedA.HasDeposits,"Missing named survey");
                draft[0]=local[0];
                for(int i=0;i<draft.Length;i++)
                    Require(loadedA.Setup[i]==draft[i],
                        $"Reopened {RidgeConfig.Setting(i).Key} as {loadedA.Setup[i]}, expected {draft[i]}");
                Require(loadedA.Map.Blueprint()==a.Blueprint() && loadedA.Map.Code==a.Code &&
                    loadedA.Map.TidalSpans.ToArray().SequenceEqual(a.TidalSpans.ToArray()),
                    "Saved deposits changed the survey");
                Require(reopened.TryBoot(out var personal,out _) && personal.Equals(local),
                    "Opening a map replaced the personal default");
                Require(!guest.TryOpenBoard(1,initial,out _,out _,out _),
                    "A different profile opened the host's private map");
                for(int seat=0;seat<2;seat++)
                {
                    Require(a.Dress(seat)==loadedA.Map.Dress(seat) &&
                        Enumerable.Range(0,a.GroveCount).All(i=>a.GroveBodies(seat,i).SequenceEqual(loadedA.Map.GroveBodies(seat,i))) &&
                        Enumerable.Range(0,a.SiteTotal).All(i=>a.Site(i)==loadedA.Map.Site(i)),
                        "A after B changed the public terrain, cover or sites");
                    var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,loadedA.Setup,false,loadedA.Map,0);
                    var other=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,loadedA.Setup,false,loadedA.Map,
                        seat==0 ? 1 : RidgeMap.StartsPerBank);
                    Require(game.View(seat).HomePad!=other.View(seat).HomePad &&
                        game.View(1-seat).HomeFor(seat)<0 &&
                        SeatPacket(game.View(1-seat)).SequenceEqual(SeatPacket(other.View(1-seat))) &&
                        game.BoardAgreement==other.BoardAgreement,
                        "Map fixed a private opening or exposed a change to the enemy");
                }
                // A correct outer checksum cannot make an obsolete survey current.
                Require(host.TrySaveBoard(title,a,null,out int fourth,out _) && fourth==4,
                    "Cannot save board without deposits");
                void WriteChecked(int slot,string body)
                {
                    var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
                    File.WriteAllText(Slot(slot),"# SHA256 "+hash+"\n"+body);
                }
                string obsolete=File.ReadAllText(Slot(4));
                string line=a.Blueprint();
                string removed=(RidgeMap.Version-1).ToString(CultureInfo.InvariantCulture)+line[line.IndexOf(',')..];
                WriteChecked(4,obsolete[(obsolete.IndexOf('\n')+1)..].Replace(line,removed));
                string preserved=File.ReadAllText(Slot(4));
                Require(!reopened.TryOpenBoard(4,local,out int newest,out var rejected,out string rejection) &&
                    newest==4 && rejected.Slot==0 && rejection.Length>0 && File.ReadAllText(Slot(4))==preserved &&
                    reopened.TryOpenBoard(1,local,out _,out var valid,out _) && valid.Map.SameSurvey(a),
                    "Obsolete or silently rewritten board, missing refusal, or damaged current board");
                string body=record.Substring(record.IndexOf('\n')+1).Replace("00000001\n","00000005\n");
                void Rejected()
                {
                    Require(!reopened.TryOpenBoard(0,local,out int count,out _,out string reason) &&
                        count==5 && reason.Length>0 && reopened.TryOpenBoard(1,local,out _,out var intact,out _) &&
                        intact.Map.SameSurvey(a) && intact.Setup.Equals(loadedA.Setup),"Invalid latest replaced a good copy");
                }
                WriteChecked(5,body);
                Require(reopened.TryOpenBoard(5,local,out _,out _,out _),"Control for damaged cases");
                string[] terms=body.Split('\n');
                string unmarked=terms[0]+"\n# Name Ridge "+a.Code+"\n"+a.Blueprint()+"\n";
                foreach(string changed in new[]{unmarked,body.Replace(title,"/bad"),body.Replace("# Board 1","# Board 2"),
                    body.Replace(line,"1,2"),body.Replace(terms[4],terms[5]),
                    body.Replace(line,line[..line.LastIndexOf(',')]),
                    body.Replace(line,line[..(line.LastIndexOf(',')+1)]+
                        (a.SurveyStamp^0x100000001UL).ToString("X16",CultureInfo.InvariantCulture)),
                    body.Replace(terms[4],"west.home=101"),body.Replace(terms[4]+"\n",""),
                    body.Replace("frontierReserve="+ore.FrontierReserve.ToString(CultureInfo.InvariantCulture)+"\n",""),
                    body.Replace(terms[4],"thinkTicks=3"),body.Replace("# Board 1 "+a.Code,"# Board 1 00000000")})
                {
                    Require(body!=changed,"Damaged control has not changed");
                    WriteChecked(5,changed);
                    string before=File.ReadAllText(Slot(5));
                    Rejected();
                    Require(File.ReadAllText(Slot(5))==before,"Opening a rejected board rewrote the input");
                }
                File.WriteAllText(Slot(5),record.Replace(title,"Other"));
                Rejected();
                File.WriteAllBytes(Slot(5),new byte[]{255,254,250});
                Rejected();
                File.WriteAllText(Slot(5),new string('x',RidgeConfig.MaxTextLength+1));
                Rejected();

                Require(File.ReadAllText(Slot(1))==record && File.ReadAllText(Slot(4))==preserved,
                    "Failed reads rewrote another board");
                Console.WriteLine($"PASS named maps {a.Code} and {b.Code}, optional ore, private starts on both banks, " +
                    "obsolete format, illegal fields and damaged latest copies rejected without rewriting");
            }
            finally { root.Delete(true); }
        }
    }
}
