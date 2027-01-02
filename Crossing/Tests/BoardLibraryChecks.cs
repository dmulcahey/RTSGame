#nullable enable
using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Before the HQ and civic service were solid, the public approach
        // crossed both. Empty-land acceptance must not certify that pocket.
        internal void CheckOccupiedSeam(int pad)
        {
            int id=RidgeLayout.HomeNode(pad);
            var kind=DepositClass(id);
            var size=Scale.DryOre(kind.Type);
            var hq=PadSite(pad);
            // Put a hypothetical worker loading face inside the proposed HQ.
            // Bare-ground access can succeed but the occupied route must fail.
            int x=hq.X,y=hq.Y-size.HalfY-Scale.Service(Hull.Worker);
            var service=SurveyPickup((kind.Bank,kind.Type,x,y),RidgeLayout.SlotCount/2,id);
            int r=Scale.Wall(Hull.Worker);
            if(!hq.IntersectsPath(service.X,service.Y,service.X,service.Y,r,r,false) ||
                !MainlandAccess(pad,service.X,service.Y) ||
                access.SuppliesHome(id,x,y,service.Y,size.HalfX,size.HalfY))
                throw new InvalidOperationException("Empty-land access was not distinguished from occupied service.");
        }

        // 68231 compact admitted a public ore seam and then placed a
        // campus over its loading clearance. Inspect the final footprint
        // and service row before the authority draws a private position.
        internal void CheckOpeningGround()
        {
            var size=Scale.DryOre(0);
            foreach(int pad in Homelands)
            {
                int id=RidgeLayout.HomeNode(pad);
                var p=PreferredSite(id);
                var edge=OpeningPickup(id,0);
                int reach=Math.Abs(p.X-edge.X);
                if(access.Worksite(p.X,p.Y,size.HalfX+RidgeLayout.Clearance,size.HalfY+RidgeLayout.Clearance) ||
                   access.Worksite(p.X,edge.Y,reach+RidgeLayout.Clearance,RidgeLayout.Clearance) ||
                   WoodedEdge(size.HalfX+size.HalfY+RidgeLayout.Clearance,p.X,p.Y,static _=>true)>=0)
                    throw new InvalidOperationException($"Campus or canopy displaced opening ore on {Code} pad {pad}.");
                for(int slot=0;slot<CampusSites;slot++)
                    if(TryCampusForHome(pad,slot,out var site) && !access.Worksite(site.X,site.Y,0,0))
                        throw new InvalidOperationException("Missing occupied worksite witness.");
            }
        }

        // Staged pair-clearance only. Either first choice fits alone, but one
        // prevents every landing at the second site. No game state is edited.
        internal void CheckSharedFrontage()
        {
            var near=Site(0);
            var far=Site(3);
            var points=new List<(int Id,int X,int Y)>[]
            {
                new(){(0,near.X,near.Y),(0,far.X,far.Y)},
                new(){(1,near.X-1,near.Y),(1,near.X+1,near.Y)}
            };
            var rows=new (int Id,int X,int Y)[points.Length];
            if(FitDeposits(points,rows,1,out bool exhausted) || !exhausted ||
                !FitDeposits(points,rows,4,out exhausted) || exhausted ||
                rows[0]!=points[0][1] || rows[1]!=points[1][0])
                throw new InvalidOperationException("Joint siting failed to revisit the conflicting candidate.");
            points[0].RemoveAt(1);
            if(FitDeposits(points,rows,4,out exhausted) || exhausted)
                throw new InvalidOperationException("A shared mineral frontage passed an impossible assignment.");
        }
    }

    public sealed partial class Duel
    {
        internal RidgeMap TestPhysicalDeposits=>CurrentPassages;
        internal RidgeMap TestTravelDeposits(int seat)=>TravelFor(seat);
    }

    public static partial class DuelChecks
    {
        // Reopening a blueprint runs the same generator twice. Pin its
        // physical result alongside the peer identity on the shelf and
        // the existing mixed-route replay draw. A changed physical survey
        // requires a version change and independently verified witnesses.
        internal static string SurveyWitness(RidgeMap map)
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
            writer.Write(map.ActivePads);
            writer.Write(map.Capacity);
            foreach(int pad in map.Homelands) writer.Write(pad);
            writer.Write(map.PairedDrawCount);
            for(int i=0;i<map.PairedDrawCount;i++)
            {
                var pair=map.PairedHomes(i);
                writer.Write(pair.First);
                writer.Write(pair.Second);
            }
            for(int index=0;index<map.ActivePads;index++)
            {
                var pad=map.Pad(index);
                writer.Write(pad.X);
                writer.Write(pad.Y);
            }
            writer.Write(RidgeMap.CampusSites);
            foreach(int pad in map.Homelands)
            for(int slot=0;slot<RidgeMap.CampusSites;slot++)
            {
                bool available=map.TryCampusForHome(pad,slot,out var site);
                writer.Write(available);
                if(available)
                {
                    writer.Write(site.X);
                    writer.Write(site.Y);
                }
            }
            void Legs(ReadOnlySpan<RidgeMap.CrossingApproach> legs)
            {
                writer.Write(legs.Length);
                foreach(var leg in legs)
                {
                    writer.Write(leg.Span);
                    writer.Write(leg.Bank);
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
            void Spans(ReadOnlySpan<RidgeMap.TidalSpan> spans)
            {
                writer.Write(spans.Length);
                foreach(var span in spans)
                {
                    writer.Write(span.X);
                    writer.Write(span.Y);
                    writer.Write(span.TX);
                    writer.Write(span.TY);
                    writer.Write(span.HalfWidth);
                    writer.Write(span.StartHeight);
                    writer.Write(span.EndHeight);
                }
            }
            writer.Write(map.PublicCount);
            Spans(map.Spans);
            Spans(map.TidalSpans);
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
                writer.Write(site.Bank);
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
            // A usable dry bank requires no road or route hint. Independently
            // sweep the two real landings out and back onto surveyed ground.
            int radius=map.Scale.Wall(Hull.Worker);
            int distance=radius+RidgeMap.ReliefPitch;
            foreach(var deck in map.TidalSpans.ToArray())
            {
                int dx=(int)Math.Round(distance*deck.Cos),dy=(int)Math.Round(distance*deck.Sin);
                bool Walk(int x,int y,int tx,int ty)=>
                    !map.CrossesWake(x,y,tx,ty,radius,radius) &&
                    map.DryTidalSweep(x,y,tx,ty,radius,radius) &&
                    RidgeConvoy.Clear(map,Hull.Worker,x,y,tx,ty) &&
                    RidgeConvoy.Clear(map,Hull.Worker,tx,ty,x,y);
                if(Walk(deck.X,deck.Y,deck.X-dx,deck.Y-dy) &&
                    Walk(deck.TX,deck.TY,deck.TX+dx,deck.TY+dy)) return true;
            }
            return false;
        }

        // A Thimble wheel could overhang the wet edge by one millimetre
        // when the water clip used the parked width during translation.
        // Test the clip itself so an unrelated later blockage cannot pass.
        private static bool CheckTidalWheel(RidgeMap field,RidgeMap.TidalSpan deck)
        {
            // This narrow regression exercises a straight wheel run. The
            // oblique rail and its true oriented footprint are checked below.
            if(deck.X!=deck.TX && deck.Y!=deck.TY) return false;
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
            // A dry shoulder can support an overhanging tyre. Isolate an
            // actual tidal run where both margins encounter the wet bed.
            bool Wet(int offset)
            {
                int x=deck.X+dy*offset,y=deck.Y+dx*offset;
                int tx=deck.TX+dy*offset,ty=deck.TY+dx*offset;
                var size=field.Scale.Site(kind);
                return !field.DryTidalSweep(x,y,tx,ty,size.HalfX,size.HalfY,heading:heading);
            }
            if(edge<=0 || !Wet(edge) || !Wet(edge+1) || !Clear(edge))return false;
            Require(!Clear(edge+1),$"Thimble overhung wet steel by 1 mm on {field.Code}");
            return true;
        }

        // Geometry control only. Do not require a diagonal site on any
        // generated board. Fit all four corners independently of the clip.
        internal static void CheckObliqueDeck(RidgeMap map)
        {
            var origin=map.Pad(map.Homelands[0]);
            foreach(int sign in new[]{-1,1})
            {
                int heading=RidgeConvoy.Bearing(1,sign);
                var body=RidgeConvoy.SweepBody(Hull.Thimble,0,0,0,0,heading,map.Scale);
                int width=Math.Max(RidgeLayout.LaneHalfWidth,body.LocalHalfX+1);
                int run=2*Math.Max(width,body.LocalHalfY);
                var road=new RidgeMap.TidalSpan(map,origin.X-run,origin.Y-sign*run,
                    origin.X+run,origin.Y+sign*run,width);
                int dx=road.TX-road.X,dy=road.TY-road.Y;
                double norm=(double)dx*dx+(double)dy*dy;
                double angle=heading*Math.PI/1800;
                bool Fits(double x,double y)
                {
                    for(int i=-1;i<=1;i+=2)
                    for(int j=-1;j<=1;j+=2)
                    {
                        double px=x-road.X+i*body.LocalHalfX*Math.Cos(angle)-j*body.LocalHalfY*Math.Sin(angle);
                        double py=y-road.Y+i*body.LocalHalfX*Math.Sin(angle)+j*body.LocalHalfY*Math.Cos(angle);
                        double area=px*dy-py*dx,along=px*dx+py*dy;
                        if(area*area>norm*width*width || along<0 || along>norm) return false;
                    }
                    return true;
                }
                bool Clear(double x,double y,int hx,int hy,int turn)
                {
                    double enter=0,leave=1;
                    return road.Clip(x,y,x,y,hx,hy,ref enter,ref leave,heading:turn);
                }
                double margin=width-body.LocalHalfX-.1;
                double tx=dx/Math.Sqrt(norm),ty=dy/Math.Sqrt(norm);
                double x=origin.X-ty*margin,y=origin.Y+tx*margin;
                Require(Fits(x,y) && !Fits(x-ty,y+tx) &&
                    Clear(x,y,body.LocalHalfX,body.LocalHalfY,heading) &&
                    !Clear(x-ty,y+tx,body.LocalHalfX,body.LocalHalfY,heading) &&
                    !Clear(x,y,body.HalfX,body.HalfY,0),
                    $"Incorrect wheel clearance at the diagonal rail on {map.Code} heading {heading}");
            }
        }

        // Use real survey contacts independently of the route solver. A
        // straight hint must not grade the bed or admit other wet footprints.
        private static void CheckTidalSpans(RidgeMap map)
        {
            var decks=map.TidalSpans.ToArray();
            Require(map.SpanCount<=RidgeMap.MaxPassages && map.PublicCount<=map.SpanCount &&
                map.PublicCount<=decks.Length && map.OpenMask==map.PublicMask &&
                map.BuiltMask==map.PublicMask && map.CableMask.IsEmpty,
                $"Invalid surveyed public crossings on {map.Code}");
            for(int i=0;i<map.SpanCount;i++)
            {
                var deck=map.Spans[i];
                bool active=i<map.PublicCount;
                Require(map.PublicSpan(i)==active && map.IsField(i)!=active && map.Open(i)==active &&
                    deck.X<deck.TX && map.BridgeAnchor(i,0)==(deck.X,deck.Y) &&
                    map.BridgeAnchor(i,1)==(deck.TX,deck.TY),
                    $"Lost a surveyed crossing endpoint on {map.Code} slot {i}");
                if(!active) continue;
                Require(decks[i].Equals(deck) && map.SpanHalfLength(i)>map.GapHalf(i),
                    $"Lost the installed public deck on {map.Code} slot {i}");
                var closed=map.WithPassages(map.OpenMask.Without(i));
                int centre=map.SpanX(i),y=(int)Math.Round(map.SpanYAt(i,centre));
                Require(!closed.TidalSupport(centre,y,out _) &&
                    !RidgeConvoy.Clear(closed,Hull.Worker,deck.X,deck.Y,deck.TX,deck.TY) &&
                    closed.TidalSpans.ToArray().Where(s=>closed.DeckSection(s)!=i)
                        .SequenceEqual(decks.Where((s,j)=>j!=i)),
                    $"Breach at {i} left support or displaced another deck on {map.Code}");
            }
            // Axis-aligned bounds of distinct oblique spans can overlap.
            // Compare projected footprints on each bed's two axes instead.
            static bool Separate(RidgeMap.TidalSpan a,RidgeMap.TidalSpan b)
            {
                static double Radius(RidgeMap.TidalSpan s,double x,double y)
                {
                    double dx=s.TX-s.X,dy=s.TY-s.Y;
                    return Math.Abs(x*dx+y*dy)/2+s.HalfWidth*Math.Abs(x*dy-y*dx)/Math.Sqrt(dx*dx+dy*dy);
                }
                bool Gap(double x,double y)=>Math.Abs((a.X+a.TX-b.X-b.TX)*x+(a.Y+a.TY-b.Y-b.TY)*y)/2>
                    Radius(a,x,y)+Radius(b,x,y);
                bool Axis(RidgeMap.TidalSpan s)=>Gap(s.TX-s.X,s.TY-s.Y) || Gap(s.Y-s.TY,s.TX-s.X);
                return Axis(a) || Axis(b);
            }
            for(int i=0;i<decks.Length;i++)
            {
                Require(!Separate(decks[i],decks[i]),"Coincident decks passed overlap control");
                for(int j=0;j<i;j++) Require(Separate(decks[i],decks[j]),
                    $"Overlapping surveyed decks on {map.Code} rows {j},{i}");
            }
            for(int index=0;index<decks.Length;index++)
            {
                var span=decks[index];
                var links=map.TravelApproaches.ToArray().Where(leg=>TidalLink(leg,span)).ToArray();
                bool installed=index<map.PublicCount;
                Require(map.PublicSection(span)==installed &&
                    (span.X!=span.TX || span.Y!=span.TY) && span.HalfWidth>=RidgeLayout.LaneHalfWidth &&
                    (installed || links.Length==1 && links[0].Natural && links[0].HalfWidth==span.HalfWidth) &&
                    !map.CrossingApproaches.ToArray().Any(leg=>TidalLink(leg,span)),
                    $"Missing, duplicate or graded tidal route on {map.Code} row {index}");
                bool Landing(int x,int y,int height)=>height==map.InlandGrade(x,y) &&
                    span.Height(x,y)==height && height-RidgeMap.TidalSpan.Thickness>RidgeCoast.Water &&
                    !map.RiverWet(x,y) && map.DryTidalSweep(x,y,x,y,span.HalfWidth,span.HalfWidth);
                Require(Landing(span.X,span.Y,span.StartHeight) && Landing(span.TX,span.TY,span.EndHeight) &&
                    RidgeConvoy.Clear(map,Hull.Worker,span.X,span.Y,span.TX,span.TY) &&
                    RidgeConvoy.Clear(map,Hull.Worker,span.TX,span.TY,span.X,span.Y),
                    $"Unsupported tidal landing or blocked worker on {map.Code} row {index}");
                int dx=span.TX-span.X,dy=span.TY-span.Y;
                // A diagonal deck does not occlude the open corners of its chart bounds.
                if(dx!=0 && dy!=0)
                foreach(int px in new[]{span.Left,span.Right})
                foreach(int py in new[]{span.Top,span.Bottom})
                {
                    if(!map.InlandBounds(px,py,px,py) || map.TidalSupport(px,py,out _)) continue;
                    int surface=RidgeTactics.Surface(map.SupportGrade(px,py));
                    Require(map.FanHeight(px,py,px,py)==(surface,surface),
                        $"Sight found a phantom deck on {map.Code} at {px},{py}");
                }
                int run=Math.Max(Math.Abs(dx),Math.Abs(dy));
                long square=(long)dx*dx+(long)dy*dy;
                double length=Math.Sqrt(square);
                bool crossed=false;
                Require(map.CrossesWake(span.X,span.Y,span.TX,span.TY,0,0) ||
                    !map.DryTidalSweep(span.X,span.Y,span.TX,span.TY,0,0),
                    $"No channel under installed crossing {map.Code} row {index}");
                for(int step=RidgeMap.ReliefPitch/2;step<run;step+=RidgeMap.ReliefPitch/2)
                {
                    int x=span.X+(int)((long)dx*step/run),y=span.Y+(int)((long)dy*step/run);
                    bool tidal=map.TributaryWet(x,y);
                    if(!tidal && !map.RiverWet(x,y) && map.InlandGrade(x,y)>RidgeCoast.Water) continue;
                    long along=(long)dx*(x-span.X)+(long)dy*(y-span.Y);
                    decimal plane=(decimal)span.StartHeight*square+(decimal)(span.EndHeight-span.StartHeight)*along;
                    int top=(int)Math.Round(plane/square,MidpointRounding.AwayFromZero);
                    // Visibility uses the continuous plane. Integer actor
                    // support can round below it on an inclined deck.
                    var bound=map.FanHeight(x,y,x,y);
                    Require(bound.Low<=top && bound.High>=top &&
                        (decimal)bound.Low*square<=plane && (decimal)bound.High*square>=plane,
                        $"Visibility clipped the tidal deck on {map.Code} at {x},{y}");
                    Require(top==span.Height(x,y) && top-RidgeMap.TidalSpan.Thickness>RidgeCoast.Water &&
                        map.TidalSupport(x,y,out int support) && support==top && map.SupportGrade(x,y)==top,
                        $"Missing water or submerged girder on {map.Code} at {x},{y}");
                    if(crossed) continue;
                    if(!tidal)
                    {
                        // The outlet has a water corridor distinct from the
                        // inland tidal-wall index. Crossing it still requires steel.
                        int wall=map.Scale.Wall(Hull.Worker);
                        Require(map.CrossesWake(x,y,x,y,0,0) && map.RiverClear(x,y,x,y,wall,wall),
                            $"Unsupported outlet on {map.Code} row {index}");
                        crossed=true;
                        continue;
                    }
                    for(int row=0;row<map.TidalWalls.Length;row++)
                    {
                        var box=map.TidalWalls[row];
                        if(x<box.L || x>box.R || y<box.T || y>box.B) continue;
                        int wall=map.WaterWallStart+map.Coast.WaterBoxes.Length+row;
                        double side=((long)dx*(y-span.Y)-(long)dy*(x-span.X))/length;
                        double nx=-dy/length,ny=dx/length;
                        bool Pass(int r,double offset=0,int error=0)=>
                            map.DryTidalMargin(wall,(box.L-r+error,box.T-r,box.R+r,box.B+r),
                                x+nx*offset,y+ny*offset,x+nx*offset,y+ny*offset,r,r,0,1);
                        int worker=map.Scale.Wall(Hull.Worker);
                        double rail=span.HalfWidth-worker*(Math.Abs(dx)+Math.Abs(dy))/length-side;
                        double outside=span.HalfWidth+1-side;
                        double rx=x+nx*(rail+1),ry=y+ny*(rail+1),enter=0,leave=1;
                        bool dry=map.DryTidalSweep(rx,ry,rx,ry,worker,worker);
                        Require(!map.TidalSupport((int)Math.Round(x+nx*outside),(int)Math.Round(y+ny*outside),out _) &&
                            Pass(worker) && !Pass(worker,error:1) && !Pass(span.HalfWidth+1) &&
                            !span.Clip(rx,ry,rx,ry,worker,worker,ref enter,ref leave) &&
                            Pass(worker,rail+1)==dry,
                            $"Tidal support or wall identity changed on {map.Code} at {x},{y}");
                        crossed=true;
                        break;
                    }
                }
                Require(crossed,$"Tidal span has no wet channel on {map.Code} row {index}");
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

        private const string WideSurveyWitness="9B8BEC4F5918EC22B4A1CD38576B29D2F39B0562A3F1FEB74EE55F014499B032";

        // The public blueprint, raw survey and deployed view must agree.
        // Reject an obsolete header even when the fields and checksum are valid.
        private static void SurveyRecords()
        {
            int extension=RidgeMap.Fields-1;
            var first=RidgeMap.Generate(0,true,expanded:false,rich:false);
            var last=RidgeMap.Generate(RidgeMap.ShelfVariants-1,false);
            CheckObliqueDeck(last);
            static void CheckPhysical(RidgeMap map,string expected)
            {
                CheckTidalSpans(map);
                string actual=SurveyWitness(map);
                Require(actual==expected,
                    $"Physical survey changed for v{RidgeMap.Version} {map.Code}: {actual}");
            }
            // A physically dry approach can lose its exit after grading.
            // Check the offered founding sites on the finished wide survey.
            Require(last.Playable(),$"Unusable crossing approaches on {last.Code}");
            CheckPhysical(last,WideSurveyWitness);
            // The compact opening also exercises a deposit near a workshop
            // whose swept footprint must clear the earlier ore sites.
            var compactControl=RidgeMap.Generate(68231,true);
            CheckPhysical(compactControl,"7774BC7A42D01CC6295CEFAA325DC7CB4EB4742B8234D918AB2391C3CD05A7F6");
            // The old measured motion witness remains exact. A new still
            // can use this actual compact draw, with no historical camera.
            Require(!DuelView.AdmittedLandscape(compactControl,68231) &&
                DuelView.CurrentLandscapeDraw(compactControl,68231,true),
                "Current compact still or historical wide witness drifted");
            Require(!DuelView.CurrentLandscapeDraw(compactControl,68231,false) &&
                !DuelView.CurrentLandscapeDraw(compactControl,615,true) &&
                !DuelView.CurrentLandscapeDraw(compactControl.WithPrivateDeposits(),68231,true) &&
                !DuelView.CurrentLandscapeDraw(compactControl.ForDeployment(),68231,true) &&
                !DuelView.CurrentLandscapeDraw(RidgeMap.Reference,0,false),
                "Landscape admitted wrong geometry, altered audience or fallback");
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
                    survey.Capacity==survey.Homelands.Length && survey.Capacity<=survey.ActivePads &&
                    survey.Homelands.ToArray().Distinct().Count()==survey.Capacity &&
                    survey.Homelands.ToArray().All(survey.AcceptsHome) &&
                    survey.Homelands.SequenceEqual(wire.Homelands) && survey.Spans.ToArray().SequenceEqual(wire.Spans.ToArray()) &&
                    wire.SameSurvey(survey) && wire.Code==survey.Code && wire.SurveyStamp==survey.SurveyStamp &&
                    wire.TidalSpans.ToArray().SequenceEqual(survey.TidalSpans.ToArray()) &&
                    wire.HighlandForest().SequenceEqual(survey.HighlandForest()) &&
                    RidgeMap.TryBlueprint(line,out var copy) && copy.SameSurvey(survey) && copy.SurveyStamp==survey.SurveyStamp && copy.Blueprint()==line &&
                    survey.Homelands.SequenceEqual(copy.Homelands) && survey.Spans.ToArray().SequenceEqual(copy.Spans.ToArray()) &&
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
                foreach(int capacity in new[]{-1,RidgeCapacity.PairedSeats-1,RidgeMap.MaxHomelands+1,int.MaxValue})
                {
                    raw[RidgeMap.LandFields]=capacity;
                    bool rejected=false;
                    try { RidgeMap.ValidatePlan(raw); }
                    catch(ArgumentException) { rejected=true; }
                    Require(rejected && !RidgeMap.TryBlueprint(RidgeMap.Version+","+capacity+line[line.IndexOf(',',line.IndexOf(',')+1)..],out _),
                        $"Invalid board capacity {capacity} accepted");
                }
            }
            CheckIntentBoundary(compactControl);
            Console.WriteLine("PASS survey records, stamps and invalid wire and blueprint fields");

            // A held public witness and its host deposit layer survive an
            // Admin cover edit, which Resite turns into a new stamped survey.
            // Realized deposit rows never sit on the public proposal, so the
            // same witness reader distinguishes the private layer.
            static void CheckIntentBoundary(RidgeMap survey)
            {
                string intent=survey.Blueprint(), publicWitness=SurveyWitness(survey);
                var host=survey.WithPrivateDeposits();
                string privateWitness=SurveyWitness(host);
                Require(host.SameSurvey(survey) && host.SurveyStamp==survey.SurveyStamp &&
                    host.Blueprint()==intent && privateWitness!=publicWitness,
                    $"Private deposits changed public identity or matched the proposal on {survey.Code}");
                var field=RidgeConfig.Setting(RidgeConfig.CoverIndex);
                int cover=survey.CoverCount==field.Min ? field.Max : field.Min;
                Require(survey.Resite(survey.Station,cover,survey.Span!=0,out var edited) &&
                    edited.CoverCount==cover && edited.Station==survey.Station && edited.Span==survey.Span &&
                    edited.SourceSeed==survey.SourceSeed && edited.SurveyStamp!=survey.SurveyStamp &&
                    !edited.SameSurvey(survey) && !host.SameSurvey(edited),
                    $"Cover {cover} edit refused or reused the survey on {survey.Code}");
                Require(SurveyWitness(survey)==publicWitness && SurveyWitness(host)==privateWitness &&
                    host.SameSurvey(survey) && survey.Blueprint()==intent,
                    $"Cover edit changed the held survey or its private layer on {survey.Code}");
                string revised=edited.Blueprint();
                string Fields(string line)=>line[..line.LastIndexOf(',')];
                string Stamp(string line)=>line[line.LastIndexOf(',')..];
                Require(Fields(revised)!=Fields(intent) && Stamp(revised)!=Stamp(intent) &&
                    !RidgeMap.TryBlueprint(Fields(intent)+Stamp(revised),out _) &&
                    !RidgeMap.TryBlueprint(Fields(revised)+Stamp(intent),out _),
                    $"Crossed survey stamp accepted across cover edit on {survey.Code}");
                Console.WriteLine($"PASS held survey {survey.Code} and private layer across cover {survey.CoverCount}->{cover} ({edited.Code}); crossed stamps refused");
            }
        }

        // Menu draws are signed. Verify normalization before replaying the
        // public seed and exercising the same cover edit made by Admin.
        // Private deposits can move the working pickup and the return door.
        // Use the assigned worker and validate both legs on the occupied map,
        // with the same walls and supports except for the denied destination.
        private static void VerifyInletService(RidgeMap inlet)
        {
            var live=Scenario.Watch(Side.FarShore,RidgeConfig.Standard,inlet,0);
            const int seat=1;
            var report=live.Observe(seat);
            var home=RidgeHomestead.FoundingHQ(report,seat);
            var assignment=live.WatchFixture.Deployment ?? throw new InvalidOperationException("Missing paired deployment");
            var trip=assignment.Home(seat);
            var yard=trip.Site;
            Require(home!=null && (home.X,home.Y)==inlet.Pad(report.HomePad) &&
                yard.SameOccupancy(new RidgeSite(home)) && report.HomePad==assignment[seat].Pad,
                "Changed the selected district or HQ");
            int node=RidgeLayout.HomeNode(report.HomePad);
            var load=trip.Pickup;
            var door=trip.Receiver;
            var worker=report.ReportedContact(RidgeHomestead.OpeningId(seat,trip.Hauler));
            var observed=report.Layout;
            Require(worker!=null && worker.Seat==seat && worker.Kind==Hull.Worker &&
                At(worker,trip.Crew[trip.Hauler]) && observed.TrySite(node,out _) &&
                Enumerable.Range(0,RidgeLayout.SlotCount).Any(i=>observed.OpeningPickup(node,i)==load) &&
                (Enumerable.Range(0,RidgeLayout.SlotCount).Any(i=>yard.Delivery(i,true)==door ||
                    yard.Delivery(i,false)==door) || Enumerable.Range(0,RidgeSite.Faces).Any(i=>yard.Approach(i)==door)),
                $"Missing occupied opening worker, pickup or receiving face on {inlet.Code}");
            var physical=live.WatchFixture.TestPhysicalDeposits;
            var wall=new RidgeSite(-1,seat,Hull.Tower,door.X,door.Y,scale:inlet.Scale);
            var blocked=physical.WithSites(physical.Structures.ToArray().Append(wall).ToArray(),physical.Supports);
            bool Reach(RidgeMap field,(int X,int Y) from,(int X,int Y) to) =>
                RidgeConvoy.Plan(field,Hull.Worker,from.X,from.Y,to.X,to.Y)!=null;
            Require(load.X!=door.X && Reach(physical,trip.Crew[trip.Hauler],load) && Reach(physical,load,door) &&
                !Reach(blocked,load,door) && !RidgeConvoy.Clear(blocked,Hull.Worker,load.X,load.Y,door.X,door.Y),
                $"Missing off-axis delivery or obstruction on {inlet.Code}: {load} to {door}");
            Console.WriteLine($"PASS occupied off-axis service {inlet.Code} pickup={load} return={door} blocked control");
        }

        private static void FreshInlet()
        {
            int cover=RidgeConfig.Standard.CoverCount;
            // Compact 1 was refused when the nearest and largest eastern
            // districts coincided. Confirm the original draw, an actual
            // Watch opening, and rejection of a deliberately blocked haul.
            Require(RidgeMap.TryRollBoard(1,true,cover,null,out var inlet) &&
                inlet.SourceSeed==1 && inlet.Playable(RidgeConfig.Standard) &&
                inlet.SameSurvey(RidgeMap.Generate(1,true,cover)),"Lost the compact inland opening");
            VerifyInletService(inlet);
        }

        private static void FreshCoast(int seed,bool compact)
        {
            int cover=RidgeConfig.Standard.CoverCount;
            var field=RidgeConfig.Setting(RidgeConfig.CoverIndex);
            int change=cover==field.Min ? field.Max : field.Min;
            Require(RidgeMap.TryRollBoard(seed,compact,cover,null,out var map) &&
                map.Expanded && map.Rich && map.AutomaticDistricts && map.AcceptsRoster(RidgeCapacity.PairedSeats) &&
                map.Capacity==map.Homelands.Length && map.Capacity<=RidgeMap.MaxHomelands && map.PairedDrawCount>0 &&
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
                foreach(int draw in new[]{0,map.PairedDrawCount-1}.Distinct())
                {
                    var watch=Scenario.Watch(Side.Custodians,RidgeConfig.Standard,map,draw,origin:nameof(FreshCoasts));
                    var pair=map.PairedHomes(watch.AssignedOpening);
                    for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                    {
                        var report=watch.Observe(seat);
                        int pad=seat==0 ? pair.First : pair.Second;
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

        private static void FreshCoasts()
        {
            FreshInlet();
            foreach(int seed in new[]{int.MinValue,-76039,int.MaxValue})
            foreach(bool compact in new[]{false,true})
                FreshCoast(seed,compact);
            Console.WriteLine("PASS normalized coast draws, Watch openings, private home pads and cover edits");
        }

        // The public survey and a seat's filtered layers outlive individual
        // reports. Hidden ore must affect neither their site rows nor routes.
        internal static void PrivateDepositGeometry()
        {
            static void Reject(Action bad)
            {
                try { bad(); }
                catch(ArgumentException) { return; }
                catch(InvalidOperationException) { return; }
                throw new InvalidOperationException("Invalid or hidden deposit accepted.");
            }

            RidgeMap.Reference.CheckSharedFrontage();
            var enlarged=RidgeMap.Generate(68231,true).ForRoster(new RidgeRoster(MatchFixtures.People(RidgeCapacity.Participants)));
            Require(enlarged.SiteTotal>SeamMask.WordBits,"Need a second-word mineral identity.");
            foreach(var survey in new[]{RidgeMap.Reference,RidgeMap.Generate(615,true),enlarged})
            {
                survey.CheckOpeningGround();
                var authority=survey.WithPrivateDeposits();
                var other=survey.WithPrivateDeposits();
                Require(authority.HasPrivateDeposits && ReferenceEquals(authority,authority.WithPrivateDeposits()) &&
                    !authority.SameDeposits(other) && authority.SameSurvey(other) &&
                    authority.SurveyStamp==survey.SurveyStamp && authority.Blueprint()==survey.Blueprint() &&
                    other.Blueprint()==survey.Blueprint() && ReferenceEquals(authority.Survey,survey),
                    "A private outcome was published or a match was rerolled.");
                var original=authority.ForDeployment();
                var held=original.WithDisclosedDeposits(default);
                var hidden=other.ForDeployment().WithDisclosedDeposits(default);
                Require(!held.HasPrivateDeposits && held.SameDeposits(hidden) &&
                    held.DisclosedDeposits==default && held.LotRows.SequenceEqual(hidden.LotRows) &&
                    !held.Survey.HasPrivateDeposits && held.SameSurvey(original),
                    "Authority leaked through a seat or physical layer.");
                var rows=new (int Id,int X,int Y)[survey.SiteTotal];
                var yields=new ushort[rows.Length];
                int changedDry=0,changedWet=0,changedStarts=0;
                for(int i=0;i<rows.Length;i++)
                {
                    var p=authority.Site(i);
                    var q=other.Site(i);
                    rows[i]=(i,p.X,p.Y);
                    yields[i]=authority.DepositYield(i);
                    Require(yields[i]!=0 && !held.TrySite(i,out _) &&
                        authority.ProspectArea(i)==hidden.ProspectArea(i) &&
                        authority.ProspectArea(p.X,p.Y)==survey.ProspectArea(i) &&
                        held.Blocked(p.X,p.Y)==hidden.Blocked(p.X,p.Y),
                        "A public clue, hidden footprint or yield depended on undiscovered geometry.");
                    if(p!=q)
                    {
                        if(survey.WetNode(i)) changedWet++;
                        else if(p.Type==0) changedStarts++;
                        else changedDry++;
                    }
                }
                Require(changedDry>0 && changedWet>0 && changedStarts>0,
                    "Deposit positions reconstructed by the public survey.");
                var known=default(SeamMask).With(0).With(survey.SiteTotal-1);
                var seat=original.WithDisclosedDeposits(known);
                var read=survey.WithDeposits(new[]{rows[0],rows[^1]},false).ForDeployment();
                Require(seat.SameDeposits(read) && !seat.SameDeposits(held) &&
                    seat.LotRows.Length==held.LotRows.Length+1 && seat.LotRows.SequenceEqual(read.LotRows) &&
                    seat.DisclosedDeposits==known && seat.DepositGround().SameDeposits(seat) &&
                    seat.PickupAt(0,0)==authority.PickupAt(0,0) && !seat.TrySite(1,out _) &&
                    seat.TrySite(rows.Length-1,out var bar) && bar==authority.Site(rows.Length-1),
                    "Disclosed rows did not survive publication.");
                var restore=survey.WithDeposits(rows,true,yields);
                Require(authority.SameDeposits(restore) && !restore.SameDeposits(read),
                    "Private restore changed site identity.");
                foreach(int pad in survey.Homelands)
                {
                    var first=RidgeHomestead.Opening(original,0,pad,RidgeConfig.Standard);
                    if(first.Allowed) continue;
                    var second=RidgeHomestead.Opening(original,1,pad,RidgeConfig.Standard);
                    if(second.Allowed) continue;
                    int node=RidgeLayout.HomeNode(pad);
                    var deposit=authority.Site(node);
                    Require(false,$"Private placement prevented a supported opening on {survey.Code} " +
                        $"survey={survey.SurveyStamp:X16} pad={pad} home={survey.Pad(pad)} node={node} " +
                        $"seam=({deposit.X}, {deposit.Y}). Seat 0: {first.Reason} Seat 1: {second.Reason}");
                }
                Reject(()=>seat.Site(1));
                Reject(()=>held.PickupAt(0,0));
                Reject(()=>seat.DepositYield(0));
                Reject(()=>seat.WithPrivateDeposits());
                Reject(()=>seat.WithDisclosedDeposits(known.With(1)));
                Reject(()=>survey.WithDeposits(rows,false,yields));
                Reject(()=>survey.WithDeposits(rows,true));
                Reject(()=>survey.WithDeposits(new[]{rows[0],rows[0]},false));
                Reject(()=>survey.WithDeposits(new[]{(0,int.MaxValue,0)},false));
                Reject(()=>survey.WithDeposits(new[]{(rows.Length,0,0)},false));
                rows[0]=default; yields[0]=0;
                Require(!held.TrySite(0,out _) && restore.SameDeposits(authority) &&
                    seat.Site(0)==authority.Site(0) && seat.SameDeposits(read),
                    "Held reader changed with another viewer or caller-owned data.");
                Console.WriteLine($"PASS private terrain {survey.Code} openings {changedStarts}, dry {changedDry}, " +
                    $"wet {changedWet}, hidden twins and owner-only restore");
            }
        }

        // Exercise the public producer and the private draw on the real
        // occupied opening. This is geometry evidence, never a seat order to
        // a deposit it has not seen. Observation and payment run separately.
        // A private roll on compact 68231 put a worker on a legal footprint
        // behind the HQ. All five loaded lanes worked, but that worker could
        // not reach the ore. Keep only the row needed to reproduce the fault.
        internal static void OccupiedCrewAccess()
        {
            var survey=RidgeMap.Generate(68231,true).ForRoster(new RidgeRoster(MatchFixtures.People(RidgeCapacity.Participants)));
            const int pad=36;
            int node=RidgeLayout.HomeNode(pad);
            var field=survey.WithDeposits(new[]{(node,1233073,-234699)},false).ForDeployment();
            var rules=RidgeConfig.Standard;
            var opening=RidgeHomestead.Opening(field,0,pad,rules);
            Require(opening.Allowed,$"Stranded worker at {pad} on {survey.Code}. {opening.Reason}");
            var occupied=field.DepositGround().WithSites(new[]{opening.Site},field.Supports);
            bool Connected((int X,int Y) p,(int X,int Y) q) =>
                RidgeConvoy.Plan(occupied,Hull.Worker,p.X,p.Y,q.X,q.Y)!=null;
            var stranded=(X:1217100,Y:-247300);
            Require(RidgeConvoy.Fits(occupied,Hull.Worker,stranded.X,stranded.Y) &&
                !Connected(stranded,opening.Pickup),"Blocked muster control did not distinguish fit from travel.");
            for(int hand=1;hand<=rules.StartingWorkers;hand++)
                Require(Connected(opening.Crew[hand],opening.Pickup),$"Missing approach for worker {hand}");
            Require(Connected(opening.Pickup,opening.Receiver),"No loaded return from the private seam.");
            Console.WriteLine($"PASS occupied muster {survey.Code} pad={pad} workers={rules.StartingWorkers} pickup={opening.Pickup} door={opening.Receiver}");
        }

        internal static void OccupiedDepositAccess()
        {
            const int draw=-288792590;
            var config=RidgeConfig.Standard;
            Require(RidgeMap.TryRollBoard(draw,false,config.CoverCount,null,out var survey),
                "Occupied frontage regression failed to generate.");
            // This draw admitted starter 15 with a clear ore row but a sealed
            // return. Check that exact public anchor before the private draw.
            const int starter=15;
            int pad=survey.Homelands.ToArray().Single(i=>RidgeLayout.HomeNode(i)==starter);
            var ore=survey.Site(starter);
            _=survey.WithDeposits(new[]{(starter,ore.X,ore.Y)},false);
            var location=survey.Pad(pad);
            foreach(var faction in new[]{Side.Custodians,Side.FarShore})
            {
                RidgeMap? ground=null;
                Require(SeatId.TryCreate(0,RidgeCapacity.PairedSeats,out var owner),"Missing opening seat");
                var opening=RidgeHomestead.Proposal(survey.ForDeployment(),owner,
                    new RidgeStart(pad,location.X,location.Y),config,true,faction,ref ground);
                Require(opening.Allowed,$"Starter {starter} lost {faction} service on {survey.Code}: {opening.Reason}");
            }
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,config,true,survey);
            game.ThinkControllers();
            Require(game.Apply(0,Ready) && game.AllActiveSeatsReady,"Occupied frontage did not start.");
            game.Step();
            var seat=game.View(0);
            var physical=game.TestPhysicalDeposits;
            var baseSite=physical.Structures.Single(p=>p.Seat==0 && p.Kind==Hull.Base);
            int node=RidgeLayout.HomeNode(seat.HomePad);
            survey.CheckOccupiedSeam(seat.HomePad);
            var service=seat.HomeWorks.Service(seat.Seat,physical);
            Require((baseSite.X,baseSite.Y)==survey.Pad(seat.HomePad) &&
                physical.Supports.Any(s=>s.SameOccupancy(service)),"Opening lost the occupied HQ or civic wing.");
            bool Reach((int X,int Y) load)
            {
                foreach(var worker in seat.Units)
                {
                    if(worker.Seat!=0 || worker.Kind!=Hull.Worker ||
                        RidgeConvoy.Plan(physical,Hull.Worker,worker.X,worker.Y,load.X,load.Y)==null) continue;
                    for(int i=0;i<2*RidgeLayout.SlotCount;i++)
                    {
                        var unload=baseSite.Delivery(i/2,(i&1)!=0);
                        if(RidgeConvoy.Plan(physical,Hull.Worker,load.X,load.Y,unload.X,unload.Y)!=null)
                            return true;
                    }
                }
                return false;
            }
            Require(Enumerable.Range(0,RidgeLayout.SlotCount).Any(i=>Reach(physical.PickupAt(node,i))),
                $"No two-way worker service to occupied starter deposit on {physical.Code}.");
            Console.WriteLine($"PASS occupied supply {physical.Code} {physical.SurveyStamp:X16} rejected sealed frontage");
        }

        internal sealed record PrivateTravelInputs(int Walker,int Node,int X,int Y);

        internal static (Duel Game,PrivateTravelInputs Inputs) AuthorPrivateTravelGeometry()
        {
            const int player=0;
            var authority=FreezeSupplyGeometry(RidgeMap.Reference);
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:authority);
            CommitRoster(game);
            game.Step();
            var initial=game.View(player);
            var held=game.TestTravelDeposits(player);
            int walker=Own(game,player,Hull.Worker).Id;
            var candidate=game.CaptureCheckpoint().Restore();
            candidate.RestoreKnowledge(game.CaptureKnowledge());
            foreach(int i in Enumerable.Range(0,authority.DrySites))
            {
                var p=authority.Site(i);
                if(!authority.Active(game.Config,i) || initial.KnownSeam(i) ||
                    held.Blocked(p.X,p.Y) || !RidgeConvoy.Fits(held,Hull.Worker,p.X,p.Y)) continue;
                if(candidate.Apply(player,new Directive(Maneuver.March,walker,p.X,p.Y)))
                    return (game,new PrivateTravelInputs(walker,i,p.X,p.Y));
            }
            throw new InvalidOperationException("A hidden obstacle rejected every prospective route.");
        }

        internal static void PrivateTravelGeometry()
        {
            const int player=0;
            var (game,inputs)=Scenario.Situation.Load<PrivateTravelInputs>("private-travel-geometry");
            var authority=game.CheckpointTerrain;
            var initial=game.View(player);
            var held=game.TestTravelDeposits(player);
            int node=inputs.Node,walker=inputs.Walker;
            Require(game.Tick==2 && authority.HasPrivateDeposits && (uint)node<authority.DrySites &&
                walker==Own(game,player,Hull.Worker).Id && !held.HasPrivateDeposits &&
                ReferenceEquals(held,game.TestTravelDeposits(player)) && held.SameDeposits(initial.Layout),
                "Route reader was not bound to the lawful seat.");
            var site=authority.Site(node);
            Require((site.X,site.Y)==(inputs.X,inputs.Y) && authority.Active(game.Config,node) &&
                !initial.KnownSeam(node) && !held.Blocked(site.X,site.Y) &&
                RidgeConvoy.Fits(held,Hull.Worker,site.X,site.Y) && authority.Blocked(site.X,site.Y) &&
                !held.TrySite(node,out _),
                "Missing private collision control.");
            Require(game.Apply(player,new Directive(Maneuver.March,walker,site.X,site.Y)),
                "The hidden deposit rejected a prospective route.");
            game.SetObserverFixture(walker,authority.PickupAt(node,RidgeLayout.SlotCount/2));
            game.Step();
            var revealed=game.TestTravelDeposits(player);
            Require(game.View(player).Observed(node) && revealed.TrySite(node,out var actual) && actual==site &&
                !held.TrySite(node,out _) && !held.Blocked(site.X,site.Y) && revealed.Blocked(site.X,site.Y) &&
                !game.Apply(player,new Directive(Maneuver.March,walker,site.X,site.Y)),
                "Discovery did not invalidate only the newly known movement obstacle.");
            var restored=game.CaptureCheckpoint().Restore();
            Require(restored.TestTravelDeposits(player).SameDeposits(revealed) &&
                !restored.Apply(player,new Directive(Maneuver.March,walker,site.X,site.Y)),
                "Restored route lost its observed obstruction.");
            Console.WriteLine("PASS hidden march accepted, discovered obstruction refused, held reader and restore");
        }


        internal sealed record PrivateDepositActivationInputs(int Node,int Worker,int X,int Y,int ApproachX,int ApproachY);

        internal static (Duel Game,PrivateDepositActivationInputs Inputs) AuthorPrivateDepositActivation()
        {
            int fronts=GridField("alloyFronts");
            var rules=Preset((fronts,1),(GridField("alloyRegion"),1),(GridField("fog"),0));
            var field=FreezeSupplyGeometry(RidgeMap.Reference);
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,rules,true,field);
            CommitRoster(game);
            game.Step();
            var held=game.TestPhysicalDeposits;
            Require(held.HasPrivateDeposits && held.SameDeposits(field),
                "Deactivation changed the recorded deposit table.");
            int worker=Own(game,0,Hull.Worker).Id;
            foreach(int i in Enumerable.Range(0,field.DrySites))
            {
                var p=field.Site(i);
                if(field.Active(rules,i)) continue;
                var entry=field.PickupAt(i,RidgeLayout.SlotCount/2);
                if(!RidgeConvoy.Fits(field,Hull.Worker,entry.X,entry.Y) ||
                    !RidgeConvoy.Clear(held,Hull.Worker,entry.X,entry.Y,p.X,p.Y)) continue;
                return (game,new PrivateDepositActivationInputs(i,worker,p.X,p.Y,entry.X,entry.Y));
            }
            throw new InvalidOperationException("No passable disabled alloy approach.");
        }

        // Stage only the initial approach. Move by a real order, then edit
        // the live Solo rules. A missing wall cannot survive on restore and
        // a reactivated one must never enclose an already occupied square.
        internal static void PrivateDepositActivation()
        {
            int fronts=GridField("alloyFronts");
            var rules=Preset((fronts,1),(GridField("alloyRegion"),1),(GridField("fog"),0));
            var (game,inputs)=Scenario.Situation.Load<PrivateDepositActivationInputs>("private-deposit-activation",
                startGameplay:false);
            var field=game.CheckpointTerrain;
            var initial=game.View(0);
            var held=game.TestPhysicalDeposits;
            int id=inputs.Node,worker=inputs.Worker;
            var approach=(X:inputs.ApproachX,Y:inputs.ApproachY);
            Require(game.Tick==2 && game.Solo && game.Config.Equals(rules) && (uint)id<field.DrySites &&
                worker==Own(game,0,Hull.Worker).Id && held.HasPrivateDeposits && held.SameDeposits(field),
                "Deactivation changed the recorded deposit table or opening situation.");
            var site=field.Site(id);
            Require((site.X,site.Y)==(inputs.X,inputs.Y) && !field.Active(rules,id) &&
                approach==field.PickupAt(id,RidgeLayout.SlotCount/2) &&
                RidgeConvoy.Fits(field,Hull.Worker,approach.X,approach.Y) &&
                RidgeConvoy.Clear(held,Hull.Worker,approach.X,approach.Y,site.X,site.Y) &&
                !initial.Layout.TrySite(id,out _) && !initial.Layout.Blocked(site.X,site.Y) &&
                !game.TestTravelDeposits(0).Blocked(site.X,site.Y) && !held.Blocked(site.X,site.Y) && field.Blocked(site.X,site.Y),
                "An inactive field still has a hidden physical obstacle.");
            game.SetObserverFixture(worker,approach);
            using(Scenario.TimedGameplay(game,"cross-disabled-deposit"))
            {
                Order(game,0,Maneuver.March,worker,site.X,site.Y);
                for(int i=0;i<15*Duel.Rate;i++)
                {
                    var unit=game.View(0).ReportedContact(worker)!;
                    if(unit.X==site.X && unit.Y==site.Y) break;
                    game.Step();
                }
                var arrived=game.View(0).ReportedContact(worker)!;
                Require(arrived.X==site.X && arrived.Y==site.Y,"A disabled seam still stopped legal travel.");
            }
            var restore=game.CaptureCheckpoint().Restore();
            Require(game.SaveState().SequenceEqual(restore.SaveState()),
                "Inactive terrain changed saved layer ownership across restore.");
            int revision=game.ConfigRevision;
            var command=new Directive(Maneuver.Tune,fronts,2,revision);
            bool refused;
            using(Scenario.TimedGameplay(game,"refuse-occupied-activation"))
                refused=!restore.TestPhysicalDeposits.Blocked(site.X,site.Y) &&
                    !game.Apply(0,command) && game.ConfigRevision==revision;
            if(refused)
            {
                using(Scenario.TimedGameplay(restore,"refuse-restored-occupied-activation"))
                    refused=!restore.Apply(0,command);
            }
            Require(refused && !game.TestPhysicalDeposits.Blocked(site.X,site.Y),
                "An occupied field reactivated or changed a rejected revision.");
            game.SetObserverFixture(worker,approach);
            using(Scenario.TimedGameplay(game,"activate-and-disable-cleared-deposit"))
            {
                bool RestoredSiteBlocked()
                {
                    using var verification=Scenario.TimingVerification();
                    return game.CaptureCheckpoint().Restore().TestPhysicalDeposits.Blocked(site.X,site.Y);
                }
                Require(game.Apply(0,command) && game.TestPhysicalDeposits.Blocked(site.X,site.Y) &&
                    RestoredSiteBlocked() &&
                    game.TestTravelDeposits(0).Blocked(site.X,site.Y) && game.View(0).Layout.TrySite(id,out var known) && known==site &&
                    !held.Blocked(site.X,site.Y) && !initial.Layout.TrySite(id,out _),
                    "A cleared field failed to reactivate exactly or mutated a held reader.");
                Order(game,0,Maneuver.Tune,fronts,1,game.ConfigRevision);
                Require(!game.TestPhysicalDeposits.Blocked(site.X,site.Y) &&
                    !game.TestTravelDeposits(0).Blocked(site.X,site.Y) && !game.View(0).Layout.TrySite(id,out _),
                    "Disabling a live field left a collision or an observable position.");
            }
            Console.WriteLine("PASS disabled crossing, occupied activation refused, cleared reactivation, both restores");
        }
        internal static IEnumerable<Checks.Family> BoardLibraryFamilies() =>
            Checks.FromProbe(BoardLibraryChecks, BoardCases())
                .Concat(Checks.FromProbe(ShoreAgreement, ShoreAgreementFamilies()))
                .Concat(Checks.FromProbe(CarryingChecks, CarryingFamilies()));

        private static IEnumerable<Checks.Family> BoardCases()
        {
            yield return Checks.Family.Probe(PrivateDepositGeometry,"private-deposit-geometry");
            yield return Checks.Family.Probe(DepositAccessChecks,"deposit-access");
            yield return Checks.Family.Probe(OccupiedDepositAccess,"occupied-deposit");
            yield return Checks.Family.Probe(OccupiedCrewAccess,"occupied-crew");
            yield return Checks.Family.Probe(PrivateTravelGeometry,"private-travel");
            yield return Checks.Family.Probe(PrivateDepositActivation,"deposit-activation");
            yield return Checks.Family.Probe(SurveyRecords,"survey-records");
            yield return Checks.Family.Probe(FreshInlet,"fresh-coast.inlet-1C");
            foreach(int seed in new[]{int.MinValue,-76039,int.MaxValue})
            foreach(bool compact in new[]{false,true})
            {
                string width=compact ? "C" : "W";
                yield return Checks.Family.Probe(() => FreshCoast(seed,compact),
                    "fresh-coast.seed-"+seed.ToString(CultureInfo.InvariantCulture)+width);
            }
            yield return Checks.Family.Probe(SavedBoardLibrary,"saved-boards");
        }

        public static void BoardLibraryChecks()
        {
            PrivateDepositGeometry();
            DepositAccessChecks();
            OccupiedDepositAccess();
            OccupiedCrewAccess();
            PrivateTravelGeometry();
            PrivateDepositActivation();
            SurveyRecords();
            FreshCoasts();
            SavedBoardLibrary();
        }

        private static void SavedBoardLibrary()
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
                var a=regular.WithCapacity(Math.Max(RidgeCapacity.PairedSeats,regular.Capacity-1));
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
                Require(regular.TidalSpans.ToArray().Concat(compact.TidalSpans.ToArray())
                    .Any(s=>s.X!=s.TX && s.Y!=s.TY),
                    "No actual oblique service crossing on either production control");
                const int x=RidgeLayout.OriginX+381000,run=4*RidgeMap.ReliefPitch;
                int y=compact.MainY-405000;
                int near=compact.Grade(x,y),far=compact.Grade(x,y-run);
                Require(far-near>run && compact.CliffBank(x,y-run/2,0,run/2) && near==9933 && far==37663,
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
                var shared=loadedA.Map.WithPrivateDeposits();
                Duel OpenPair(int draw)=>Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,loadedA.Setup,false,shared,draw);
                var game=OpenPair(0);
                for(int seat=0;seat<2;seat++)
                {
                    Require(a.Dress(seat)==loadedA.Map.Dress(seat) &&
                        Enumerable.Range(0,a.GroveCount).All(i=>a.GroveBodies(seat,i).SequenceEqual(loadedA.Map.GroveBodies(seat,i))) &&
                        Enumerable.Range(0,a.SiteTotal).All(i=>a.Site(i)==loadedA.Map.Site(i)),
                        "A after B changed the public terrain, cover or sites");
                    // A requested draw may be reassigned for joint clearance.
                    // Select by actual occupied homes before inspecting any packets.
                    int observer=1-seat,held=game.View(observer).HomePad,changed=game.View(seat).HomePad;
                    bool witnessed=false;
                    for(int draw=1;draw<shared.PairedDrawCount;draw++)
                    {
                        var pair=shared.PairedHomes(draw);
                        if((observer==0 ? pair.First : pair.Second)!=held ||
                            (seat==0 ? pair.First : pair.Second)==changed) continue;
                        var other=OpenPair(draw);
                        int alternate=other.View(seat).HomePad;
                        if(other.View(observer).HomePad!=held || alternate==changed) continue;
                        var before=game.View(observer);
                        var after=other.View(observer);
                        Require(before.HomeFor(seat)<0 && after.HomeFor(seat)<0 &&
                            SeatPacket(before).SequenceEqual(SeatPacket(after)) &&
                            !SeatPacket(game.View(seat)).SequenceEqual(SeatPacket(other.View(seat))) &&
                            game.BoardAgreement==other.BoardAgreement,
                            $"Changing seat {seat} from {changed} to {alternate} compromised seat {observer} at {held}");
                        Console.WriteLine($"BOARD observer={observer} held={held} hidden={changed}->{alternate} identical private report");
                        witnessed=true;
                        break;
                    }
                    Require(witnessed,$"No distinct occupied alternative for seat {seat} with seat {observer} fixed at {held}");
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
