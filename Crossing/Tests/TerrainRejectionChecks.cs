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
        int charts=0,points=0,unsafeSamples=0;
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
            Routes(sea,chart.Code);
            if(seed==68231) Occupancy(chart);
            if(seed==615 && compact) DetachedLanding(chart);
            charts++;
        }
        Require(unsafeSamples>0,"Sampled-radius control never admitted a blocked point");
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
}
