#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Crossing;
using static Crossing.RidgeLayout;
using static DrillScenarios;
using Box=System.ValueTuple<int,int,int,int>;

internal static class TerrainRejectionChecks
{
    internal static void Run()
    {
        ReliefBoundaries();
        int charts=0,points=0,unsafeSamples=0,posTies=0,negTies=0,decks=0;
        foreach(int seed in new[]{68231,615,972,25619})
        foreach(bool compact in new[]{false,true})
        {
            // Compare the requested automatic survey directly. Substituting
            // a reroll would hide a rejected draw or a moved coastline.
            var chart=RidgeMap.Generate(seed,compact);
            var fields=RidgeMap.DrawSurvey(seed,compact,RidgeMap.Breaks,true,true,0);
            Require(chart.AutomaticDistricts && chart.SourceSeed==seed && Enumerable.Range(0,RidgeMap.Fields).All(i=>chart[i]==fields[i]),
                $"Different shore drawn for seed {seed}, compact={compact}");
            var sea=chart.Coast;
            var counts=Points(sea);
            points+=counts.Checked;
            unsafeSamples+=counts.Unsafe;
            var relief=ReliefSamples(chart);
            posTies+=relief.PositiveTies;
            negTies+=relief.NegativeTies;
            decks+=relief.Decks;
            Routes(sea,chart.Code);
            if(seed==68231) Occupancy(chart);
            if(seed==615 && compact) DetachedLanding(chart);
            charts++;
        }
        Require(unsafeSamples>0,"Sampled-radius control never admitted a blocked point");
        Require(posTies>0 && negTies>0 && decks>0,
            $"Missing relief boundary evidence: posTies={posTies}, negTies={negTies}, decks={decks}");
        Console.WriteLine($"PASS {charts} shore charts and {points} soundings, rejected {unsafeSamples} false clearances");
    }

    private static (int Checked,int Unsafe) Points(RidgeCoast sea)
    {
        int count=0,bad=0,r=sea.Marine.StandOff;
        void Check(int x,int y)
        {
            count++;
            if(x<sea.Left || y<sea.Top || x>sea.Right || y>sea.Bottom)
            {
                Require(!sea.Navigable(x,y) && sea.Depth(x,y)==0,"Out-of-chart clearance");
                return;
            }
            // Exhaustive reference against raw rectangles and oblique faces.
            // The 2,048 mm sampled grid is the rejected trial, not a bound.
            const int pitch=2048;
            int distance=int.MaxValue;
            long sampled=long.MaxValue;
            foreach(var p in sea.Land)
            {
                int a=Math.Clamp(x,p.L,p.R),b=Math.Clamp(y,p.T,p.B);
                distance=Math.Min(distance,Math.Max(Math.Abs(a-x),Math.Abs(b-y)));
                long dx=(x-sea.Left)/pitch-(a-sea.Left)/pitch;
                long dy=(y-sea.Top)/pitch-(b-sea.Top)/pitch;
                sampled=Math.Min(sampled,(dx*dx+dy*dy)*pitch*pitch);
            }
            int rim=Math.Min(Math.Min(x-sea.Left,sea.Right-x),Math.Min(y-sea.Top,sea.Bottom-y));
            bool expected=rim>=r && distance>r;
            foreach(var cut in sea.Cuts)
            {
                // Square sounding against the dry triangle. Independently
                // compare the swept circle to the diagonal after the
                // half-mm snapshot allowance on both axes.
                var box=cut.Bounds;
                int gap=Math.Max(Math.Max(box.L-x,x-box.R),Math.Max(box.T-y,y-box.B));
                if(gap>r && gap>=distance) continue;
                long dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y;
                long side=dx*(y-cut.Y)-dy*(x-cut.X);
                long slope=Math.Abs(dx)+Math.Abs(dy);
                if(gap<=r)
                {
                    decimal twice=-2m*side-slope;
                    if(twice<=0 || twice*twice<=4m*r*r*(dx*dx+dy*dy)) expected=false;
                }
                int lo=Math.Max(-1,gap-1),hi=distance;
                while(hi-lo>1)
                {
                    int mid=lo+(hi-lo)/2;
                    if(side+mid*slope>=0) hi=mid;
                    else lo=mid;
                }
                distance=hi;
            }
            int depth=RidgeCoast.Sounding(Math.Min(distance,RidgeCoast.SoundingRange));
            if(sea.Navigable(x,y)!=expected || sea.Clear(x,y,x,y)!=expected || sea.Depth(x,y)!=depth)
                throw new InvalidOperationException($"Shore mismatch at {x},{y} with {r} mm clearance");
            if(rim>=r && !expected && sampled>(long)r*r) bad++;
        }
        foreach(var p in sea.Land)
        foreach(int edge in new[]{0,RidgeCoast.Draft,r,RidgeCoast.SoundingRange})
        for(int d=edge-1;d<=edge+1;d++)
        {
            Check(p.L-d,p.T-d); Check(p.R+d,p.B+d);
            Check(p.L-d,p.B+d); Check(p.R+d,p.T-d);
            Check((p.L+p.R)/2,p.T-d); Check((p.L+p.R)/2,p.B+d);
            Check(p.L-d,(p.T+p.B)/2); Check(p.R+d,(p.T+p.B)/2);
        }
        foreach(var cut in sea.Cuts)
        {
            int x=(cut.X+cut.EndX)/2,y=(cut.Y+cut.EndY)/2;
            foreach(int d in new[]{0,1,r-1,r,r+1})
                Check(x+Math.Sign(cut.EndY-cut.Y)*d,y-Math.Sign(cut.EndX-cut.X)*d);
        }
        foreach(int d in new[]{-1,0,1,r-1,r,r+1})
        {
            Check(sea.Left+d,sea.Top+d); Check(sea.Right-d,sea.Bottom-d);
            Check(sea.Left+d,sea.Bottom-d); Check(sea.Right-d,sea.Top+d);
        }
        Check(int.MinValue,int.MaxValue); Check(int.MaxValue,int.MinValue);
        return (count,bad);
    }

    private static void Routes(RidgeCoast sea,string chart)
    {
        int r=sea.Marine.StandOff;
        var sailing=sea.Land.ToArray().Select(p=>(p.L-r,p.T-r,p.R+r,p.B+r)).ToArray();
        var (x,tx,y,axis)=DuelChecks.IslandSection(sea);
        bool ReferenceClear(double start,double lane,double end)
        {
            if(start<sea.Left+r || start>sea.Right-r || end<sea.Left+r || end>sea.Right-r ||
                lane<sea.Top+r || lane>sea.Bottom-r || !Battlefield.Clear(sailing,start,lane,end,lane)) return false;
            foreach(var cut in sea.Cuts)
            {
                double first=0,last=1;
                if(cut.Clip(start,lane,end-start,0,r,r,true,ref first,ref last)) return false;
            }
            return true;
        }
        bool Across(double start,int lane,List<Box>? parked=null)
        {
            var expected=Battlefield.Route(start,lane,tx,lane,parked,null,sailing,sea);
            var actual=sea.Route(start,lane,tx,lane,parked);
            Require(expected==null ? actual==null : actual!=null && expected.SequenceEqual(actual),
                $"{chart} shore index changed the ordered route from ({start},{lane}), traffic={parked!=null}");
            return actual!=null;
        }
        var traffic=new List<Box>{(axis,sea.Top,axis,y)};
        Require(Across(x,y),$"{chart} lost integer island detour from ({x},{y})");
        double fractional=x+.5;
        // An integer island approach can be 1 mm off the expanded shore.
        // Moving half a millimetre toward land reaches its closed margin.
        if(!ReferenceClear(fractional,y,fractional))
        {
            Require(!Across(fractional,y),$"{chart} route started on a blocked half-mm shore margin");
            fractional=x-.5;
        }
        Require(ReferenceClear(fractional,y,fractional) && Across(fractional,y),
            $"{chart} lost fractional island detour from ({fractional},{y})");
        Require(Across(x,y,traffic),$"{chart} lost island detour with one channel blocked from ({x},{y})");
        traffic[0]=(axis,sea.Top,axis,sea.Bottom);
        int open=sea.Top+r;
        while(open<sea.Bottom-r && !sea.Clear(x,open,tx,open)) open+=RidgeMap.ReliefPitch;
        Require(!Across(x,y,traffic) && Across(x,open) && !Across(x,open,traffic),
            "Moving traffic was skipped after the indexed shore");
        foreach(var p in sea.Land)
        foreach(double offset in new[]{-.501,-.5,0,.5,.501,1.0})
        {
            double sy=p.T-r+offset;
            int left=p.L-2,right=p.R+2;
            Require(sea.Clear(left,sy,right,sy)==ReferenceClear(left,sy,right),"Changed fractional shore clip");
        }
    }

    private static void DetachedLanding(RidgeMap map)
    {
        var sea=map.Coast;
        var home=map.Pad(map.Homelands[0]);
        foreach(var lip in sea.Beaches(home.X,home.Y,false))
        {
            if(lip.Region<RidgeMap.Banks || !RidgeFleet.TryLanding(map,lip.X,lip.Y,out var landing)) continue;
            var foot=landing.Landing;
            var berth=landing.LandingBerth;
            if(!RidgeConvoy.Fits(map,Hull.Worker,foot.X,foot.Y) || !sea.Disconnected(home.X,home.Y,foot.X,foot.Y))
                continue;
            if(!RidgeFleet.TryRamp(map,berth.X,berth.Y,out var inverse) ||
                inverse.Region!=lip.Region || inverse.Landing!=foot) continue;
            Require(!RidgeFleet.TryLanding(map,berth.X,berth.Y,out _),
                "Detached landing did not round-trip or admitted the water-side berth as a landing");
            return;
        }
        throw new InvalidOperationException($"No legal detached landing on {map.Code}");
    }

    private static void Occupancy(RidgeMap map)
    {
        var empty=map.WithSites(Array.Empty<RidgeSite>());
        var sea=map.Coast!;
        var home=map.Pad(map.Homelands[0]);
        // A physical coastal section grants no seat the right to use a berth.
        foreach(var p in sea.Beaches(home.X,home.Y,true))
        {
            if(p.Region>=RidgeMap.Banks) continue;
            var site=RidgeSiting.Site(map,7,0,Hull.Dock,p.X,p.Y,p.Heading);
            if(!RidgeSiting.TryShore(map,site,out var dock) || !RidgeSiting.FitsDock(empty,site)) continue;
            var q=dock.Berth;
            if(!RidgeFleet.CanLaunch(empty,dock,0)) continue;
            var occupied=empty.WithSites(new[]{site});
            var removed=occupied.WithSites(Array.Empty<RidgeSite>());
            bool Allows(RidgeMap chart,int seat)=>RidgeFleet.Navigable(chart,q.X,q.Y,seat);
            Require(ReferenceEquals(sea,occupied.Coast) && Allows(empty,1) && Allows(removed,1) &&
                Allows(removed,0),"Stale or unauthorized berth");
            for(int owner=0;owner<RidgeCapacity.PairedSeats;owner++)
            {
                var owned=owner==0 ? occupied : empty.WithSites(new[]{
                    RidgeSiting.Site(map,7,owner,Hull.Dock,p.X,p.Y,p.Heading)});
                int rival=1-owner;
                Require(Allows(owned,owner) && !Allows(owned,rival) &&
                    RidgeFleet.Route(owned,dock.Exit.X,dock.Exit.Y,q.X,q.Y,rival)==null &&
                    RidgeFleet.Route(owned,dock.Exit.X,dock.Exit.Y,q.X,q.Y,owner)!=null,
                    "Dock route lost seat authority when the same physical dock changed owner");
            }
            var ferry=RidgeScale.For(Side.Custodians,Hull.Ferry);
            var scale=map.Scale.With(new RidgeScaleEdit(ferry.Key,ferry.Width*11/10,ferry.Depth*11/10));
            var larger=map.WithScale(scale).Coast!;
            // Find the first unblocked lattice point on the real normal.
            var n=dock.Normal;
            (int X,int Y) At(int d)=>(dock.X+(int)Math.Round(d*n.X),dock.Y+(int)Math.Round(d*n.Y));
            int d=sea.Marine.StandOff;
            while(d<larger.Marine.StandOff && !sea.Navigable(At(d).X,At(d).Y)) d++;
            var touch=At(d-1);
            var clear=At(d);
            Require(larger.Marine.StandOff>sea.Marine.StandOff && !sea.Navigable(touch.X,touch.Y) &&
                sea.Navigable(clear.X,clear.Y) && !larger.Navigable(clear.X,clear.Y) &&
                !larger.Clear(clear.X,clear.Y,clear.X,clear.Y) && sea.Clear(clear.X,clear.Y,clear.X,clear.Y),
                "Changed turning radius reused the previous shore");
            return;
        }
        throw new InvalidOperationException($"No usable dock on {map.Code}");
    }

    private static void ExpectThrows<TException>(Action action,string message) where TException:Exception
    {
        try { action(); }
        catch(TException) { return; }
        throw new InvalidOperationException(message);
    }

    private static void ReliefBoundaries()
    {
        const int pitch=RidgeMap.ReliefPitch,half=pitch/2;
        static void Check(int nw,int ne,int sw,int se,int a,int b,int expected,string label)
        {
            Require(RidgeMap.ReliefGrid.InterpolateCell(nw,ne,sw,se,a,b)==expected &&
                RidgeMap.ReliefGrid.InterpolateCell(nw,ne,sw,se,(double)a,(double)b)==expected,
                $"Relief conversion mismatch ({label})");
        }

        // Exact ties away from zero, NW-SE split, 32-bit numerator/bias overflow
        // (int.MaxValue / ReliefPitch = 1,073,741 mm) and full int32 extremes.
        int wide=int.MaxValue/pitch;
        Check(0,1,0,0,half,0,1,"+0.5");
        Check(0,-1,0,0,half,0,-1,"-0.5");
        Check(1,2,1,1,half,0,2,"+1.5");
        Check(-1,-2,-1,-1,half,0,-2,"-1.5");
        Check(0,1,0,0,half-1,0,0,"<+0.5");
        Check(0,-1,0,0,half-1,0,0,">-0.5");
        Check(0,pitch,-pitch,0,half,half,0,"diag");
        Check(0,pitch,-pitch,0,half+1,half,1,"upper");
        Check(0,pitch,-pitch,0,half,half+1,-1,"lower");
        Check(wide+1,wide+1,wide+1,wide+1,750,250,wide+1,"wide+");
        Check(-(wide+1),-(wide+1),-(wide+1),-(wide+1),250,750,-(wide+1),"wide-");
        Check(wide,wide+1,wide,wide+1,half,0,wide+1,"bias+");
        Check(-wide,-(wide+1),-wide,-(wide+1),half,0,-(wide+1),"bias-");
        Check(int.MaxValue,int.MaxValue,int.MaxValue,int.MaxValue,750,250,int.MaxValue,"max");
        Check(int.MinValue,int.MinValue,int.MinValue,int.MinValue,250,750,int.MinValue,"min");
        Check(int.MaxValue,int.MinValue,int.MinValue,int.MaxValue,half,0,-1,"opp upper");
        Check(int.MaxValue,int.MinValue,int.MinValue,int.MaxValue,0,half,-1,"opp lower");

        // Invalid offsets, non-finite/overflowing heights and default span.
        ExpectThrows<ArgumentOutOfRangeException>(()=>RidgeMap.ReliefGrid.InterpolateCell(0,0,0,0,-1,0),"a<0");
        ExpectThrows<ArgumentOutOfRangeException>(()=>RidgeMap.ReliefGrid.InterpolateCell(0,0,0,0,0,pitch+1),"b>Pitch");
        ExpectThrows<ArgumentOutOfRangeException>(()=>RidgeMap.ReliefGrid.InterpolateCell(0,0,0,0,double.NaN,0),"NaN a");
        ExpectThrows<ArgumentOutOfRangeException>(()=>RidgeMap.ReliefGrid.InterpolateCell(0,0,0,0,0,double.PositiveInfinity),"+Inf b");
        ExpectThrows<OverflowException>(()=>RidgeMap.ReliefGrid.RoundScaled((long)int.MaxValue*pitch+half),"long+");
        ExpectThrows<OverflowException>(()=>RidgeMap.ReliefGrid.RoundScaled((long)int.MinValue*pitch-half),"long-");
        ExpectThrows<OverflowException>(()=>RidgeMap.ReliefGrid.RoundScaled(double.NaN),"double NaN");
        ExpectThrows<OverflowException>(()=>RidgeMap.ReliefGrid.RoundScaled(double.PositiveInfinity),"double +Inf");
        ExpectThrows<OverflowException>(()=>RidgeMap.ReliefGrid.RoundScaled(((double)int.MaxValue+1)*pitch),"double+");
        ExpectThrows<OverflowException>(()=>RidgeMap.ReliefGrid.RoundScaled(((double)int.MinValue-1)*pitch),"double-");
        var emptySpan=default(RidgeMap.TidalSpan);
        ExpectThrows<InvalidOperationException>(()=>emptySpan.Height(0,0),"default span Height");
        ExpectThrows<InvalidOperationException>(()=>emptySpan.Elevation(0,0),"default span Elevation");
    }

    private static (int PositiveTies,int NegativeTies,int Decks) ReliefSamples(RidgeMap map)
    {
        const int pitch=RidgeMap.ReliefPitch,half=pitch/2;
        var grid=map.ReliefSurface;
        int columns=(grid.Right-grid.Left)/pitch+1,rows=(grid.Bottom-grid.Top)/pitch+1;

        int RawOracle(decimal u,decimal v)
        {
            int col=(int)(u/pitch),row=(int)(v/pitch);
            decimal a=u-col*pitch,b=v-row*pitch;
            int nw=grid.Height(col,row),ne=grid.Height(col+1,row);
            int sw=grid.Height(col,row+1),se=grid.Height(col+1,row+1);
            decimal h=a>b ? (pitch-a)*nw+(a-b)*ne+b*se : (pitch-b)*nw+(b-a)*sw+a*se;
            return (int)Math.Round(h/pitch,MidpointRounding.AwayFromZero);
        }
        int Oracle(decimal x,decimal y) => RawOracle(
            Math.Min(Math.Max(x,grid.Left+half),grid.Right-half)-grid.Left,
            Math.Min(Math.Max(y,grid.Top+half),grid.Bottom-half)-grid.Top);
        void Verify(int x,int y)
        {
            int expected=Oracle(x,y);
            Require(grid.Sample(x,y)==expected && grid.Sample((double)x,(double)y)==expected &&
                map.InlandGrade(x,y)==expected && (y>grid.Bottom-half || grid.TerraceSample(x,y)==expected),
                $"{map.Code} relief sample mismatch at ({x},{y})");
            if(y>map.ShelfTop && y<=map.Bottom && Math.Abs((long)x-OriginX)<=map.LandMargin)
            {
                int support=map.TidalSupport(x,y,out int deck) ? deck : expected;
                Require(map.Grade(x,y)==expected && map.SupportGrade(x,y)==support,
                    $"{map.Code} public support mismatch at ({x},{y})");
            }
        }

        // Clamped inland edges, extreme int/double coordinates and southern skirt.
        foreach(int x in new[]{int.MinValue,grid.Left+half-1,grid.Left+half,OriginX,grid.Right-half,grid.Right-half+1,int.MaxValue})
        foreach(int y in new[]{int.MinValue,grid.Top+half-1,grid.Top+half,map.MainY,grid.Bottom-half,grid.Bottom-half+1,int.MaxValue})
            Verify(x,y);
        Require(grid.Sample(double.MinValue,double.MinValue)==grid.Sample(int.MinValue,int.MinValue) &&
            grid.Sample(double.MaxValue,double.MaxValue)==grid.Sample(int.MaxValue,int.MaxValue) &&
            grid.Sample(-0.0,-0.0)==grid.Sample(0,0),$"{map.Code} extreme finite double clamping mismatch");

        int skirtEnd=grid.Bottom+RidgeMap.TidalSkirt-half;
        foreach(int x in new[]{int.MinValue,grid.Left+half,OriginX,grid.Right-half,int.MaxValue})
        {
            int cx=Math.Clamp(x,grid.Left+half,grid.Right-half);
            Require(grid.TerraceSample(x,grid.Bottom-1)==RawOracle(cx-grid.Left,grid.Bottom-1-grid.Top),
                $"{map.Code} bottom guard terrace mismatch at x={x}");
            int skirt=grid.TerraceSample(x,skirtEnd);
            Require(grid.TerraceSample(x,skirtEnd+1)==skirt && grid.TerraceSample(x,int.MaxValue)==skirt,
                $"{map.Code} clamped southern skirt mismatch at x={x}");
        }
        Require(grid.TerraceSample(grid.Left+pitch,grid.Bottom)==grid.Height(1,rows-1) &&
            grid.TerraceSample(grid.Left+(columns-2)*pitch,grid.Bottom)==grid.Height(columns-2,rows-1),
            $"{map.Code} southern skirt seam mismatch");

        // Actual coastal DryGrade/Grade extreme coordinates (widened delta & clamping).
        var sea=map.Coast;
        int outerRight=sea.Left+(sea.Right-sea.Left+pitch-1)/pitch*pitch;
        int outerBottom=sea.Top+(sea.Bottom-sea.Top+pitch-1)/pitch*pitch;
        int minDeltaX=int.MinValue+OriginX;
        Require(map.Grade(minDeltaX,map.ShelfTop)==map.Grade(int.MinValue,map.ShelfTop) &&
            sea.DryGrade(minDeltaX,map.MainY)==sea.DryGrade(int.MinValue,map.MainY) &&
            sea.DryGrade(int.MaxValue,sea.Top)==sea.DryGrade(outerRight,sea.Top) &&
            sea.DryGrade(sea.Left,int.MaxValue)==sea.DryGrade(sea.Left,outerBottom) &&
            sea.DryGrade(int.MinValue,sea.Top)==sea.DryGrade(sea.Left,sea.Top) &&
            sea.DryGrade(outerRight,int.MinValue)==sea.DryGrade(outerRight,sea.Top),
            $"{map.Code} extreme coastal Grade/DryGrade wrap");

        // Actual Terrace metre->wire conversion: lawful float/nearest-even preserved,
        // non-finite and conversion/origin overflow rejected.
        var lawful=map.Pad(map.Homelands[0]);
        float mx=(lawful.X-OriginX)*.001f,mz=(map.MainY-lawful.Y)*.001f;
        Require(map.Terrace(mx,mz)==grid.TerraceSample(OriginX+(int)Math.Round(mx*1000f),
            map.MainY-(int)Math.Round(mz*1000f))*.001f &&
            map.Terrace(12.3445f,-12.3455f)==grid.TerraceSample(OriginX+(int)Math.Round(12.3445f*1000f),
            map.MainY-(int)Math.Round(-12.3455f*1000f))*.001f,$"{map.Code} Terrace lawful rounding drifted");
        ExpectThrows<ArgumentOutOfRangeException>(()=>map.Terrace(float.NaN,0f),$"{map.Code} Terrace NaN x");
        ExpectThrows<ArgumentOutOfRangeException>(()=>map.Terrace(0f,float.PositiveInfinity),$"{map.Code} Terrace +Inf z");
        ExpectThrows<OverflowException>(()=>map.Terrace(float.MaxValue,0f),$"{map.Code} Terrace float overflow");
        ExpectThrows<OverflowException>(()=>map.Terrace(3_000_000f,0f),$"{map.Code} Terrace int overflow");
        ExpectThrows<OverflowException>(()=>map.Terrace(2_147_483.5f,0f),$"{map.Code} Terrace OriginX overflow");
        float overflowZ=map.MainY>=0 ? -2_147_483.75f : 2_147_483.5f;
        ExpectThrows<OverflowException>(()=>map.Terrace(0f,overflowZ),$"{map.Code} Terrace MainY overflow");

        // Independent decimal proof on actual survey positive tie, negative tie and non-planar cells.
        int posTies=0,negTies=0;
        bool nonPlanar=false;
        for(int row=1;row<rows-1 && (posTies==0 || negTies==0 || !nonPlanar);row++)
        for(int col=1;col<columns-1 && (posTies==0 || negTies==0 || !nonPlanar);col++)
        {
            int nw=grid.Height(col,row),ne=grid.Height(col+1,row);
            int sw=grid.Height(col,row+1),se=grid.Height(col+1,row+1);
            bool odd=((nw+se)&1)!=0;
            bool takePos=posTies==0 && odd && nw+se>0;
            bool takeNeg=negTies==0 && odd && nw+se<0;
            bool takeSplit=!nonPlanar && nw+se!=ne+sw;
            if(!takePos && !takeNeg && !takeSplit) continue;
            if(takePos) posTies++;
            if(takeNeg) negTies++;
            if(takeSplit) nonPlanar=true;

            int x=grid.Left+col*pitch,y=grid.Top+row*pitch;
            Verify(x,y);
            Verify(x+half,y+half);
            Verify(x+half+1,y+half);
            Verify(x+half,y+half+1);
            Verify(x+half+half/2,y+half/2);
            Verify(x+half/2,y+half+half/2);
            Require(grid.Sample(x+500.25,y+125.75)==Oracle(x+500.25m,y+125.75m) &&
                grid.Sample(x+125.75,y+500.25)==Oracle(x+125.75m,y+500.25m),
                $"{map.Code} sub-mm triangle mismatch at ({x},{y})");
        }

        // Actual TidalSpan Height/Elevation extremes and invalid inputs.
        int decks=0;
        foreach(ref readonly var span in map.TidalSpans)
        {
            decks++;
            int loX=span.TX>=span.X ? int.MinValue : int.MaxValue;
            int loY=span.TY>=span.Y ? int.MinValue : int.MaxValue;
            int hiX=span.TX>=span.X ? int.MaxValue : int.MinValue;
            int hiY=span.TY>=span.Y ? int.MaxValue : int.MinValue;
            Require(map.TidalSupport(span.X,span.Y,out int deck) && map.SupportGrade(span.X,span.Y)==deck &&
                deck==span.StartHeight && span.Height(loX,loY)==span.StartHeight &&
                span.Height(hiX,hiY)==span.EndHeight &&
                span.Elevation(span.X,span.Y)==span.StartHeight && span.Elevation(span.TX,span.TY)==span.EndHeight,
                $"{map.Code} tidal span extreme height/elevation mismatch");
            var copy=span;
            ExpectThrows<ArgumentOutOfRangeException>(()=>copy.Elevation(double.NaN,copy.Y),$"{map.Code} span NaN");
            ExpectThrows<ArgumentOutOfRangeException>(()=>copy.Elevation(copy.X,double.PositiveInfinity),$"{map.Code} span +Inf");
            bool wideX=Math.Abs((long)copy.TX-copy.X)>=Math.Abs((long)copy.TY-copy.Y);
            ExpectThrows<OverflowException>(()=>copy.Elevation(wideX ? double.MaxValue : copy.X,
                wideX ? copy.Y : double.MaxValue),$"{map.Code} span overflow");
        }

        // Reject non-finite ReliefGrid.Sample inputs and preserve deterministic held lawful query.
        ulong stamp=map.SurveyStamp;
        int fingerprint=map.Fingerprint;
        int heldSample=grid.Sample(lawful.X,lawful.Y);
        int heldGrade=map.Grade(lawful.X,lawful.Y);
        int heldSupport=map.SupportGrade(lawful.X,lawful.Y);
        ExpectThrows<ArgumentOutOfRangeException>(()=>grid.Sample(double.NaN,lawful.Y),$"{map.Code} NaN x");
        ExpectThrows<ArgumentOutOfRangeException>(()=>grid.Sample(lawful.X,double.NaN),$"{map.Code} NaN y");
        ExpectThrows<ArgumentOutOfRangeException>(()=>grid.Sample(double.PositiveInfinity,lawful.Y),$"{map.Code} +Inf x");
        ExpectThrows<ArgumentOutOfRangeException>(()=>grid.Sample(lawful.X,double.NegativeInfinity),$"{map.Code} -Inf y");

        var held=map.WithSites(Array.Empty<RidgeSite>());
        Require(ReferenceEquals(grid,held.ReliefSurface) &&
            map.SurveyStamp==stamp && map.Fingerprint==fingerprint &&
            held.SurveyStamp==stamp && held.Fingerprint==fingerprint &&
            grid.Sample(lawful.X,lawful.Y)==heldSample &&
            grid.Sample((double)lawful.X,(double)lawful.Y)==heldSample &&
            held.Grade(lawful.X,lawful.Y)==heldGrade &&
            held.SupportGrade(lawful.X,lawful.Y)==heldSupport,
            $"{map.Code} held lawful physical query drifted");

        return (posTies,negTies,decks);
    }
}
