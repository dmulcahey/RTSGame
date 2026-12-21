#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void CheckWoodEdges(RidgeMap map)
        {
            var depth=RidgeConfig.Setting(RidgeConfig.IndexOf("edgeDepth"));
            int n=map.CoverCount+(map.Wilds?map.GroveCount:0);
            for(int bank=0;bank<RidgeCapacity.PairedSeats;++bank)
            for(int i=0;i<n;++i)
            {
                int g=i-map.CoverCount;
                int id=g<0 ? bank*RidgeFeature.PerBank+i : RidgeFeature.Grove(bank,g);
                var p=g<0 ? map.Cover(bank,i) : map.Grove(bank,g);
                foreach(int d in new[]{depth.Min,depth.Max})
                {
                    int x=p.X+p.Width+d,y=p.Y+p.Depth;
                    bool Only(int candidate)=>candidate==id;
                    if(RidgeTactics.Fringe(map,d,Hull.Scout,x,y,Only)!=id ||
                       RidgeTactics.Fringe(map,d,Hull.Scout,x,y+1,Only)!=-1 ||
                       RidgeTactics.Fringe(map,d,Hull.Scout,x,y,_=>false)!=-1 ||
                       RidgeTactics.Fringe(map,d,Hull.Base,x,y,Only)!=-1)
                        throw new InvalidOperationException($"Woodland edge, visibility or mobile filter failed for {id} on {map.Code}");
                }
            }
        }

        // Geometry only. Worker, volley and recipient packet checks use the
        // normal order path in the felling and supply fixtures.
        public static void WoodlandChecks()
        {
            Require(RidgeFeature.Grove(0,0)==10 && RidgeFeature.Grove(1,0)==18 &&
                RidgeFeature.Grove(1,7)==25 && RidgeFeature.Grove(1,26)==63,
                "grove identities outside the old and extended reports");
            CheckWoodEdges(RidgeMap.Reference);
            int placements=0,min=int.MaxValue,max=0,boards=0;
            long area=0;
            foreach(int seed in new[]{68231,615})
            foreach(bool compact in new[]{false,true})
            foreach(bool expanded in new[]{false,true})
            foreach(bool rich in new[]{false,true})
            {
                var old=RidgeMap.Generate(seed,compact).WithFrontier(expanded,rich).WithWilds();
                var roll=old.WithCoast();
                var map=roll.WithSites(Array.Empty<RidgeSite>());
                CheckWoodEdges(old);
                CheckWoodEdges(map);
                var sea=map.Coast??throw new InvalidOperationException("missing wooded coast");
                Require(RidgeMap.TryBlueprint(roll.Blueprint(),out var saved) &&
                    saved.GroveCount==roll.GroveCount && saved.Code==roll.Code,"reloaded woodland");
                int first=4+(rich?2:0)+(expanded?2:0);
                Require(old.GroveCount==first && map.GroveCount>=first+8 && map.GroveCount<=27,
                    "forest distribution or capacity "+roll.Code);
                min=Math.Min(min,map.GroveCount);
                max=Math.Max(max,map.GroveCount);
                ulong occupied=0;
                for(int bank=0;bank<2;bank++)
                {
                    for(int i=0;i<map.GroveCount;i++)
                    {
                        int id=RidgeFeature.Grove(bank,i);
                        var g=map.Grove(bank,i);
                        Require(RidgeFeature.Exists(map,id) && RidgeFeature.Bank(id)==bank &&
                            RidgeFeature.GroveIndex(id)==i && (occupied&(1UL<<id))==0 &&
                            RidgeFeature.Woodlot(saved,id)==g,"duplicate or moved woodlot");
                        occupied|=1UL<<id;
                        if(i<first)
                        {
                            Require(old.Grove(bank,i)==g,"inland location changed");
                            continue;
                        }
                        Require(map.Blocked(g.X,g.Y) && sea.Dry(g.X,g.Y,g.Width,g.Depth),
                            "dry blocking woodlot "+id);
                        foreach(var p in sea.Seams)
                            Require(Math.Abs(g.X-p.X)>g.Width+5350 || Math.Abs(g.Y-p.Y)>g.Depth+3600,
                                "covered mine lane");
                        placements++;
                        area+=4L*g.Width*g.Depth;
                    }

                    var cape=map.Grove(bank,first);
                    int head=RidgeFeature.Grove(bank,first);
                    Require(sea.TryDock(cape.X,cape.Y-6000,out var shore) &&
                        !map.Blocked(shore.Service.X,shore.Service.Y),"forested shore lost work face");
                    var rear=shore.At(-9000);
                    var open=map.WithClearings(1UL<<head);
                    bool Known(int id)=>id==head && !open.Cleared(id);
                    if(RidgeTactics.Fringe(open,RidgeConfig.Default.EdgeDepth,Hull.Scout,rear.X,rear.Y,Known)!=-1)
                        throw new InvalidOperationException("Felled cape retained its woodland bonus");
                    Require(map.Blocked(rear.X,rear.Y) && !open.Blocked(rear.X,rear.Y) &&
                        open.Cleared(head) && !roll.Cleared(head) && open.Survey==roll,
                        "opening did not free the dock apron independently");

                    int idSlope=RidgeFeature.Grove(bank,first+1);
                    var slope=map.Grove(bank,first+1);
                    int x=slope.X,a=slope.Y-slope.Depth-1300,b=slope.Y+slope.Depth+1300;
                    var depot=new RidgeSite(1,bank,Hull.Depot,x,slope.Y);
                    var cut=map.WithClearings(1UL<<idSlope);
                    Require(!map.Clear(x,a,x,b) && !map.Visible(x,a,x,b) && !map.Fits(depot) &&
                        cut.Clear(x,a,x,b) && cut.Visible(x,a,x,b) && cut.Fits(depot) &&
                        cut.Blocked(cape.X,cape.Y) && !cut.Cleared(head),"slope remained closed or cleared a neighbour");
                    var built=cut.WithSites(new[]{depot});
                    Require(!built.Clear(x,a,x,b) && built.Cleared(idSlope) &&
                        built.WithSites(Array.Empty<RidgeSite>()).Clear(x,a,x,b),"construction reset the cut");

                    int high=RidgeFeature.Grove(bank,map.GroveCount-1);
                    var point=map.Grove(bank,map.GroveCount-1);
                    var upper=map.WithClearings(1UL<<high);
                    Require(high>=32 && upper.ClearedMask==(1UL<<high) && !upper.Cleared(high-32) &&
                        !upper.Blocked(point.X,point.Y),"high bit aliases a different woodlot");
                }
                bool rejected=false;
                try { map.WithClearings(1UL); }
                catch(ArgumentException) { rejected=true; }
                Require(rejected,"removed stone using woodlot mask");
                boards++;
            }
            Console.WriteLine($"PASS Woodland {boards} surveys, {min}–{max} lots/bank, {placements} added across both banks, {area/1000000} m2 added blocker footprints across surveys. Cape, slope, depot and high bits.");
        }
    }
}
