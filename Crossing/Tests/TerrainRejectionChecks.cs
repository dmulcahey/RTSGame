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
            var map=RidgeMap.Generate(seed,compact).WithFrontier(true,true).WithWilds().WithCoast();
            foreach(var shape in new[]{map,map.WithFlanks(),map.WithBights()})
            {
                var chart=shape.AtScale(compact!=shape.Bights);
                var sea=chart.Coast!;
                var counts=Points(sea);
                points+=counts.Checked;
                unsafeSamples+=counts.Unsafe;
                Routes(sea);
                if(seed==68231 && chart.Bights) Occupancy(chart);
                charts++;
            }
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
            // Compare every original rectangle without using shoreline rows.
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
        foreach(int d in new[]{-1,0,1,r-1,r,r+1})
        {
            Check(sea.Left+d,sea.Top+d); Check(sea.Right-d,sea.Bottom-d);
            Check(sea.Left+d,sea.Bottom-d); Check(sea.Right-d,sea.Top+d);
        }
        Check(int.MinValue,int.MaxValue); Check(int.MaxValue,int.MinValue);
        return (count,bad);
    }

    private static void Routes(RidgeCoast sea)
    {
        int r=sea.Marine.StandOff;
        var sailing=sea.Land.ToArray().Select(p=>(p.L-r,p.T-r,p.R+r,p.B+r)).ToArray();
        int x=OriginX-80000,tx=OriginX+80000,y=sea.BaseY-145000;
        bool Across(double start,int lane,List<Box>? parked=null)
        {
            var expected=Battlefield.Route(start,lane,tx,lane,parked,null,sailing,sea);
            var actual=sea.Route(start,lane,tx,lane,parked);
            Require(expected==null ? actual==null : actual!=null && expected.SequenceEqual(actual),
                "Shore index changed the ordered route");
            return actual!=null;
        }
        var traffic=new List<Box>{(OriginX-10000,sea.Top,OriginX+10000,y)};
        Require(Across(x,y) && Across(x+.5,y) && Across(x,y,traffic),"Lost island detour");
        traffic[0]=(OriginX-10000,sea.Top,OriginX+10000,sea.Bottom);
        int open=sea.BaseY-92000;
        Require(!Across(x,y,traffic) && Across(x,open) && !Across(x,open,traffic),
            "Moving traffic was skipped after the indexed shore");
        foreach(var p in sea.Land)
        foreach(double offset in new[]{-.501,-.5,0,.5,.501,1.0})
        {
            double sy=p.T-r+offset;
            int left=p.L-2,right=p.R+2;
            bool clear=left>=sea.Left+r && right<=sea.Right-r && sy>=sea.Top+r && sy<=sea.Bottom-r &&
                Battlefield.Clear(sailing,left,sy,right,sy);
            Require(sea.Clear(left,sy,right,sy)==clear,"Changed fractional shore clip");
        }
    }

    private static void Occupancy(RidgeMap map)
    {
        var empty=map.WithSites(Array.Empty<RidgeSite>());
        var sea=map.Coast!;
        foreach(var edge in sea.Shores)
        {
            if(edge.Region!=0 || edge.DY!=-1 || edge.Length<2*sea.Pier.DockHalf) continue;
            var p=edge.At(edge.Length/2);
            var site=RidgeSiting.Site(map,7,0,Hull.Dock,p.X,p.Y,p.Heading);
            if(!RidgeSiting.TryShore(map,site,out var dock) || !RidgeSiting.FitsDock(empty,site)) continue;
            var q=dock.Berth;
            if(!sea.Navigable(q.X,q.Y)) continue;
            var occupied=empty.WithSites(new[]{site});
            var removed=occupied.WithSites(Array.Empty<RidgeSite>());
            bool Allows(RidgeMap chart,int seat)=>RidgeFleet.Navigable(chart,q.X,q.Y,seat);
            Require(ReferenceEquals(sea,occupied.Coast) && Allows(empty,1) && Allows(occupied,0) &&
                !Allows(occupied,1) && Allows(removed,1) && Allows(empty,1),"Stale or unauthorized berth");
            Require(RidgeFleet.Route(occupied,dock.Exit.X,dock.Exit.Y,q.X,q.Y,1)==null &&
                RidgeFleet.Route(occupied,dock.Exit.X,dock.Exit.Y,q.X,q.Y,0)!=null,"Dock route lost seat authority");
            if(map.WorldScale)
            {
                var ferry=RidgeScale.For(Side.Custodians,Hull.Ferry);
                var scale=map.Scale.With(new RidgeScaleEdit(ferry.Key,ferry.Width*11/10,ferry.Depth*11/10));
                var larger=map.WithScale(scale).Coast!;
                var touch=dock.At(sea.Marine.StandOff);
                var clear=dock.At(sea.Marine.StandOff+1);
                Require(larger.Marine.StandOff>sea.Marine.StandOff && !sea.Navigable(touch.X,touch.Y) &&
                    sea.Navigable(clear.X,clear.Y) && !larger.Navigable(clear.X,clear.Y) &&
                    !larger.Clear(clear.X,clear.Y,clear.X,clear.Y) && sea.Clear(clear.X,clear.Y,clear.X,clear.Y),
                    "Changed turning radius reused the previous shore");
            }
            return;
        }
        throw new InvalidOperationException($"No usable dock on {map.Code}");
    }
}
