#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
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

        // One connected, branch-only public network per bank. A failed
        // endpoint graph catches both the detached street stubs and the old
        // double-painted switchback without prescribing a reference shape.
        private static void HaulNetwork(RidgeMap map,int seat,(int X,int Y,int U,int V)[] roads)
        {
            var graph=new Dictionary<(int X,int Y),List<(int X,int Y)>>();
            void Link((int X,int Y) a,(int X,int Y) b)
            {
                if(!graph.TryGetValue(a,out var row)) graph.Add(a,row=new List<(int,int)>());
                Require(a!=b && !row.Contains(b),$"Duplicate service road {map.Code} {a} {b}");
                row.Add(b);
            }
            foreach(var (x,y,u,v) in roads)
            {
                Link((x,y),(u,v));
                Link((u,v),(x,y));
            }
            var visits=new HashSet<(int X,int Y)>();
            var pending=new Stack<(int X,int Y)>();
            int bank=seat==0 ? -1 : 1;
            var end=new HashSet<(int X,int Y)>();
            foreach(int y in new[]{map.MainY,map.BypassY}) end.Add(RidgeMap.RoadMouth(seat,y));
            for(int i=0;i<map.WorkyardCount;i++) end.Add(map.WorkyardEntrance(seat,i));
            for(int i=0;i<RidgeMap.StartsPerBank;i++) end.Add(map.PickupAt(HomeNode(Candidate(seat,i)),SlotCount/2));
            for(int i=SiteCount;i<map.DrySites;i++)
                if(map.Site(i).Seat==seat) end.Add(map.PickupAt(i,SlotCount/2));
            pending.Push((roads[0].X,roads[0].Y));
            while(pending.Count>0)
            {
                var p=pending.Pop();
                if(!visits.Add(p)) continue;
                Require(bank*(p.X-OriginX)>0,$"Road left its bank {map.Code} {p}");
                if(graph[p].Count==1)
                    Require(end.Contains(p) || p==map.PickupAt(Mine(seat),SlotCount/2) ||
                        p==map.PickupAt(Mine(seat)+1,SlotCount/2),$"Unserved road end {map.Code} {p}");
                foreach(var next in graph[p]) pending.Push(next);
            }
            Require(visits.Count==graph.Count && roads.Length==graph.Count-1 && end.IsSubsetOf(visits),
                $"Disconnected or cyclic haul routes {map.Code} seat {seat}");
            for(int i=0;i<2;i++)
                Require(visits.Contains(map.SurveyPoint(seat,map.GateRadius(i),RidgeMap.ShelfEntry)),
                    $"Missed public shelf pass {map.Code} seat {seat} gate {i}");
            var edge=roads[0];
            var changed=map.WithClearings(1UL<<RidgeFeature.Grove(seat,0)).WithPassages(0)
                .WithSites(new[]{new RidgeSite(809,seat,Hull.Tower,(edge.X+edge.U)/2,(edge.Y+edge.V)/2)});
            Require(changed.Fingerprint==map.Fingerprint && changed.Roads(seat).SequenceEqual(roads),
                $"Private works changed public roads {map.Code} seat {seat}");
        }

        // Public road terminals need real routes even if the grove never
        // touches the junction itself. Cover the player and inset route
        // consumers with the same generated geometry, before any clearing.
        private static void ForestRoads(RidgeMap map)
        {
            for(int seat=0;seat<RidgeMap.Banks;seat++)
            {
                var roads=map.Roads(seat).ToArray();
                var connected=new bool[map.DrySites];
                foreach(var segment in roads)
                {
                    Require(map.Clear(segment.X,segment.Y,segment.U,segment.V),
                        $"Forest crossed public road {map.Code} {seat} {segment}");
                    for(int i=SiteCount;i<map.DrySites;i++)
                        if((segment.U,segment.V)==map.PickupAt(i,SlotCount/2)) connected[i]=true;
                }
                Require(roads.Length>0,"No public routes on "+map.Code);
                HaulNetwork(map,seat,roads);
                for(int i=SiteCount;i<map.DrySites;i++)
                    if(map.Site(i).Seat==seat) Require(connected[i],$"Lost public pickup {i} on {map.Code}");
            }
        }

        // Exercise the compound obstacle in the regular estuary suite.
        // Comparing independent closed-rectangle tests with point, tile,
        // movement and sight queries catches a reverted enclosing box or
        // a single-row clearing. No screenshot or per-tick probe is needed.
        private static void EstuaryWoods(int seed,bool compact)
        {
            Require(RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,null,out var survey) &&
                survey.Estuary,"Ordinary roll missing Estuary woods");
            Require(RidgeMap.TryBlueprint(survey.Blueprint(),out var restored),"Estuary woods reload");
            var map=survey.AtScale().WithSites(Array.Empty<RidgeSite>());
            var other=restored.AtScale();
            int rows=0,notches=0,spread=0;
            ForestRoads(map);
            int matureBanks=0;
            ulong all=0;
            for(int seat=0;seat<RidgeMap.Banks;seat++)
            for(int i=0;i<map.GroveCount;i++)
            {
                int id=RidgeFeature.Grove(seat,i);
                string label=$"{map.Code} stand {id}";
                var bodies=map.GroveBodies(seat,i);
                var g=map.Grove(seat,i);
                Require(bodies.Length>=3 && bodies.SequenceEqual(other.GroveBodies(seat,i)),
                    "Missing or non-reproducible stand "+label);
                if(bodies.Length>3) spread++;
                int l=int.MaxValue,t=l,r=int.MinValue,b=r;
                int cores=0;
                for(int j=0;j<bodies.Length;j++)
                {
                    var p=bodies[j];
                    // A mature belt needs multiple connected areas big
                    // enough for 10 m canopy spans, beyond its seed patch.
                    const int radius=5000;
                    if(p.Width>=radius && p.Depth>=radius) cores++;
                    l=Math.Min(l,p.X-p.Width); r=Math.Max(r,p.X+p.Width);
                    t=Math.Min(t,p.Y-p.Depth); b=Math.Max(b,p.Y+p.Depth);
                    bool connected=j==0;
                    for(int k=0;k<j;k++)
                    {
                        var q=bodies[k];
                        if(Math.Abs(p.X-q.X)<p.Width+q.Width && Math.Abs(p.Y-q.Y)<p.Depth+q.Depth)
                            connected=true;
                    }
                    Require(connected && map.Coast!.Dry(p.X,p.Y,p.Width,p.Depth) && map.Blocked(p.X,p.Y),
                        $"Disconnected, submerged or missing body {j} {p} of {label}");
                }
                if(cores>=2) matureBanks|=1<<seat;
                Require((l,t,r,b)==(g.X-g.Width,g.Y-g.Depth,g.X+g.Width,g.Y+g.Depth),
                    "Loose broad phase "+label);
                foreach(var (x,y) in new[]{(l,t),(r,t),(l,b),(r,b)})
                {
                    bool covered=false;
                    foreach(var p in bodies)
                        covered|=Math.Abs(p.X-x)<=p.Width && Math.Abs(p.Y-y)<=p.Depth;
                    Require(covered==RidgeFeature.WoodlotContains(map,id,x,y),"False wood pick "+label);
                    if(covered || map.Blocked(x,y)) continue;
                    Require(map.Visible(x,y,x,y) && map.Clear(x,y,x,y) &&
                        RidgeTactics.Fringe(map,1,Hull.Scout,x,y,q=>q==id)==-1,
                        "An empty corner still grants cover or stops sight "+label);
                    notches++;
                }
                foreach(var e in map.GroveLips(id))
                {
                    int x=(e.L+e.R)/2,y=(e.T+e.B)/2;
                    Require(!RidgeFeature.WoodlotContains(map,id,x,y) && RidgeFeature.Point(map,id,x,y)==(x,y) &&
                        RidgeTactics.Fringe(map,1,Hull.Scout,x,y,q=>q==id)==id,
                        "Internal seam or missing fringe "+label);
                }
                all|=1UL<<id;
                rows+=bodies.Length;
            }
            var cut=map.WithClearings(all);
            Require(matureBanks==(1<<RidgeMap.Banks)-1,"No mature woodland belt on both approaches "+map.Code);
            Require(spread>0 && notches>=map.GroveCount && cut.TerrainRows.Length==map.TerrainRows.Length-rows &&
                cut.TerrainRows.SequenceEqual(cut.Terrain()) && cut.WithClearings(0).TerrainRows.SequenceEqual(map.TerrainRows),
                "Missing succession, irregular woodland edges or per-body clearings "+map.Code);
            bool rejected=false;
            try { map.GroveBodies(0,map.GroveCount); }
            catch(ArgumentOutOfRangeException) { rejected=true; }
            Require(rejected,"Grove overflow aliased a valid feature");
            Console.WriteLine($"ESTUARY woods {map.Code} bodies={rows} stands={map.GroveCount*RidgeMap.Banks} openCorners={notches} spread={spread}");
            if(seed==68231) EstuaryCut(survey,compact?1:0);
        }

        // Stage one worker at a real south-facing edge of the hill stand.
        // Use ordinary orders and decoded packets for the cut and fog checks.
        private static void EstuaryCut(RidgeMap survey,int seat)
        {
            var d=CutBoard(survey);
            int id=RidgeFeature.Grove(seat,5+2*survey.Pairs);
            var map=d.View(seat).Layout;
            var bodies=RidgeFeature.WoodlotBodies(map,id);
            var south=bodies[0];
            foreach(var p in bodies) if(p.Y+p.Depth>south.Y+south.Depth) south=p;
            int x=south.X,y=south.Y+south.Depth+RidgeSite.Access;
            int worker=d.SpanFixture(seat,Hull.Worker,0,x-OriginX,y-map.MainY);
            var start=ShelterPacket(d,seat);
            var offer=RidgeFelling.Preview(start,worker,id);
            Require(!map.Blocked(x,y) && offer.Allowed && (offer.X,offer.Y)==(x,y) &&
                !RidgeFelling.Visible(ShelterPacket(d,1-seat),id),"Unusable or revealed compound cutting face");
            Order(d,seat,Maneuver.ClearSite,worker,id);
            Advance(d,offer.Ticks);
            var open=ShelterPacket(d,seat);
            var hidden=ShelterPacket(d,1-seat);
            Require(open.Layout.ClearedMask==1UL<<id && open.Features[id].Health==0 &&
                !hidden.Layout.Cleared(id) && hidden.Features[id].Health>0 &&
                open.Layout.TerrainRows.Length==map.TerrainRows.Length-bodies.Length,
                "Compound cutting broke the single health or audience boundary");
            foreach(var p in bodies)
            {
                var site=new RidgeSite(0,seat,Hull.Tower,p.X,p.Y);
                Require(!open.Layout.Blocked(p.X,p.Y) && hidden.Layout.Blocked(p.X,p.Y) &&
                    open.Layout.SiteObstaclesClear(site) && !hidden.Layout.SiteObstaclesClear(site),
                    "Incomplete or leaked compound removal");
            }
        }

        // Geometry only. Worker, volley and recipient packet checks use the
        // normal order path in the felling and supply fixtures.
        public static void WoodlandChecks()
        {
            // The two shorter return shores projected a mine connector
            // onto water. On the sparse long survey a closed belt trapped
            // a perfectly dry street junction. Pin the offending surveys.
            foreach(var (seed,compact,expanded,rich) in new[]{
                (68231,false,false,false),(68231,false,false,true),(615,true,true,false)})
            {
                var plan=RidgeMap.Generate(seed,compact).WithFrontier(expanded,rich).WithCoast().WithEstuary();
                ForestRoads(plan.AtScale().WithSites(Array.Empty<RidgeSite>()));
            }
            foreach(bool compact in new[]{false,true})
            {
                EstuaryWoods(68231,compact);
                EstuaryWoods(615,compact);
            }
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
                        Require(map.GroveBodies(bank,i).Length==1 && map.GroveBodies(bank,i)[0]==g,
                            "A historical grove acquired compound edges");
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
