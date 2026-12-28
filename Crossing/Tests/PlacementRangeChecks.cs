#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        [ThreadStatic] private static PlacementSample? placement;

        // Share the physical flare definition, never its tile search or
        // occupancy cache, with the independently ordered placement scan.
        internal static int PlacementFlare(int radius)=>StemRadius(radius);

        internal sealed class PlacementSample : IDisposable
        {
            internal bool Direct,LotScan;
            internal int Tiled,Masked,GroundFallback,LotFallback,Ground,Lot;
            internal int Edges,EdgeFallback,DirectWalls,Portals,RiverScans;
            internal PlacementSample() => placement=this;
            public void Dispose() => placement=null;
        }

        partial void FrontageIndex(ref Battlefield.WallIndex? index)
        {
            if(placement is { Direct:true }) index=null;
        }

        partial void FrontageWall(bool indexed)
        {
            if(placement is not { } cost) return;
            if(cost.Direct)
            {
                if(indexed) throw new InvalidOperationException("A direct frontage scan still used the index");
                cost.DirectWalls++;
            }
            else if(indexed) cost.Edges++;
            else cost.EdgeFallback++;
        }

        partial void FrontageRiver(ref BridgePortals? portals)
        {
            if(placement is not { } cost) return;
            if(cost.Direct)
            {
                portals=null;
                cost.RiverScans++;
            }
            else if(portals!=null) cost.Portals++;
        }

        partial void PlacementRanges(ref RidgeTileRanges? tiles,ref Battlefield.WallIndex? lots)
        {
            if(placement is { Direct:true }) { tiles=null; lots=null; }
            else if(placement is { LotScan:true }) lots=null;
        }

        partial void PlacementProbe(bool terrainRow,bool indexed)
        {
            if(placement is not { } cost) return;
            if(cost.Direct)
            {
                if(terrainRow) cost.Ground++; else cost.Lot++;
            }
            else if(terrainRow)
            {
                if(indexed) cost.Tiled++; else cost.GroundFallback++;
            }
            else if(indexed) cost.Masked++; else cost.LotFallback++;
        }
    }

    public static partial class DuelChecks
    {
        // Bounded geometry control. Production placement and the seat-specific
        // clearing in FreeTerrain cover the rules around this predicate.
        // Revisit these edges when the bank shapes or footprint order change.
        private static void PlacementRangeChecks()
        {
            var chart=RidgeMap.Generate(68231,true);
            var fitted=chart.Scale.WithFits(new RidgeScaleFit("CU-Tower/gun","Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null));
            var cosmetic=chart.WithScale(fitted);
            int last=chart.GroveCount-1;
            ulong bit=1UL<<RidgeFeature.Grove(1,last);
            var cleared=chart.WithClearings(bit).WithSites(Array.Empty<RidgeSite>());
            var free=chart.WithSites(Array.Empty<RidgeSite>());
            var grove=free.GroveBodies(1,last)[0];
            var point=new RidgeSite(-1,1,Hull.Depot,grove.X,grove.Y,1,1,0);
            // First build through the reader that already knows the clearing.
            Require(cleared.SiteObstaclesClear(point) && !free.SiteObstaclesClear(point) &&
                cleared.TerrainTiles==free.TerrainTiles && free.TerrainTiles!=chart.TerrainTiles &&
                !cleared.WithClearings(0).SiteObstaclesClear(point),"First reader published its private grove mask");
            var closed=free.WithPassages(0);
            Require(closed.TerrainTiles==free.TerrainTiles && closed.WithPassages(free.OpenMask).TerrainTiles==free.TerrainTiles &&
                !closed.Open(0) && free.Open(0),"Passage state replaced public terrain");
            var visual=cosmetic.WithSites(Array.Empty<RidgeSite>());
            var warm=chart.WithScale(fitted).WithSites(Array.Empty<RidgeSite>());
            var ship=fitted.Get("CU-Ferry");
            var physical=chart.WithScale(fitted.With(new RidgeScaleEdit(ship.Key,width:ship.Width+1)));
            Require(visual.Scale.PhysicalRevision==free.Scale.PhysicalRevision &&
                visual.Scale.PresentationRevision!=free.Scale.PresentationRevision &&
                visual.TerrainTiles==free.TerrainTiles && warm.TerrainTiles==free.TerrainTiles &&
                physical.Scale.PhysicalRevision!=chart.Scale.PhysicalRevision &&
                physical.TerrainTiles!=chart.TerrainTiles,"Scale revision lost or reused the wrong ranges");

            int pitch=1<<RidgeTileRanges.Shift;
            // Staged obstacles exercise both words of the local index, a
            // multi-tile corner, and the final row moving across a tile edge.
            const int count=sizeof(uint)*8+1;
            var buildings=new RidgeSite[count];
            int left=OriginX-free.Margin,top=free.Top;
            for(int i=0;i<count;i++)
                buildings[i]=new RidgeSite(i+1,0,Hull.Tower,left+pitch*(1+i%8),top+pitch*(1+i/8),i*31,free.Scale);
            var occupied=cleared.WithSites(buildings);
            buildings[count-1]=new RidgeSite(count,0,Hull.Tower,grove.X,grove.Y,457,free.Scale);
            var moved=occupied.WithSites(buildings);
            Require(occupied.SiteObstaclesClear(point) && !moved.SiteObstaclesClear(point) &&
                occupied.SiteObstaclesClear(point) && moved.TerrainTiles==occupied.TerrainTiles,
                "Last footprint failed to move independently of the held map");

            int probes=0,frontages=0;
            using var work=new RidgeMap.PlacementSample();
            void Compare(RidgeMap map,bool edgesOnly=false)
            {
                var terrain=map.Terrain();
                var lots=map.Footprints(0);
                Require(map.TerrainRows.SequenceEqual(terrain) && map.LotRows.SequenceEqual(lots),
                    "Compacted rows changed order or retained a removed obstacle");
                // Search by easting instead of using the production tiles.
                // Test covered roots against the actual occupied bodies.
                var trees=map.HighlandForest().OrderBy(t=>t.X).ToArray();
                bool StandingRoot(RidgeSite site)
                {
                    int low=site.X-site.HalfX-RidgeMap.MaxFlare;
                    int high=site.X+site.HalfX+RidgeMap.MaxFlare;
                    int first=0,last=trees.Length;
                    while(first<last)
                    {
                        int mid=(first+last)/2;
                        if(trees[mid].X<low) first=mid+1; else last=mid;
                    }
                    for(int i=first;i<trees.Length && trees[i].X<=high;i++)
                    {
                        var tree=trees[i];
                        if(Math.Abs(tree.Y-site.Y)>site.HalfY+RidgeMap.MaxFlare) continue;
                        int radius=RidgeMap.PlacementFlare(tree.Radius);
                        if(!site.Blocks(tree.X,tree.Y,radius)) continue;
                        bool seated=false;
                        foreach(var body in map.Structures)
                            if(body.Blocks(tree.X,tree.Y,radius)) { seated=true; break; }
                        if(seated) continue;
                        foreach(var body in map.Supports)
                            if(body.Blocks(tree.X,tree.Y,radius)) { seated=true; break; }
                        if(!seated) return true;
                    }
                    return false;
                }
                // Independent enumeration in the original geometry order.
                bool Expected(RidgeSite site)
                {
                    bool Touch((int L,int T,int R,int B) q) => site.OverlapsBox(q.L,q.T,q.R,q.B);
                    bool mobile=RidgeStats.Mobile(site.Kind);
                    if((site.Id<0 || mobile) && StandingRoot(site)) return false;
                    // Ordinary foundation water belongs to Fits. Dock slips
                    // exclude whole arms. A mobile body needs actual contact.
                    if(site.Kind==Hull.Dock || mobile && site.Grade(map).Low<=RidgeCoast.Water)
                        foreach(var box in map.TidalWalls)
                            if(site.X+site.HalfX>=box.L && site.X-site.HalfX<=box.R &&
                                site.Y+site.HalfY>=box.T && site.Y-site.HalfY<=box.B && Touch(box)) return false;
                    foreach(var box in terrain) if(Touch(box)) return false;
                    foreach(var building in map.Structures) if(site.Overlaps(building)) return false;
                    int first=map.FreePlacement ? map.Structures.Length : PadCount;
                    for(int i=first;i<lots.Length;i++) if(Touch(lots[i])) return false;
                    foreach(var support in map.Supports)
                        if(!(site.Id<0 && site.Id==support.Id && site.Seat==support.Seat) && site.Overlaps(support)) return false;
                    return true;
                }
                void Check(RidgeSite site)
                {
                    bool expected=Expected(site);
                    work.Direct=false;
                    bool fast=map.SiteObstaclesClear(site);
                    work.Direct=true;
                    bool slow=map.SiteObstaclesClear(site);
                    work.Direct=false;
                    if(fast!=expected || slow!=expected)
                        throw new InvalidOperationException($"Placement mismatch on {map.Code} at {site.X},{site.Y}, heading {site.Heading} {site.Kind}, expected={expected} indexed={fast} direct={slow}");
                    probes++;
                }
                // A filtered edge must yield every original candidate
                // in order. Include off-chart clipping, rotated walls,
                // held snapshots and the two directions of a deck.
                void Edge(int x,int y,int bearing)
                {
                    var site=new RidgeSite(-1,0,Hull.Base,x,y,bearing,map.Scale);
                    var fast=map.ExposedFrontage(site).ToArray();
                    work.Direct=true;
                    bool same=map.ExposedFrontage(site).SequenceEqual(fast);
                    work.Direct=false;
                    Require(same,$"Frontage changed on {map.Code} at {x},{y}, heading {bearing}");
                    frontages++;
                }
                foreach(int angle in new[]{0,1,437,900,1799,2781})
                {
                    foreach(var lot in map.Structures) Edge(lot.X-lot.HalfX,lot.Y,angle);
                    Edge(OriginX-map.Margin,map.Bottom,angle);
                    Edge(OriginX,map.MainY,angle);
                    Edge(OriginX-Bank,map.MainY,angle);
                    Edge(OriginX+Bank,map.BypassY,angle);
                    Edge(grove.X,grove.Y,angle);
                }
                if(edgesOnly) return;
                if(!map.TidalWalls.IsEmpty)
                {
                    var arm=map.TidalWalls[map.TidalWalls.Length/2];
                    int x=(arm.L+arm.R)/2;
                    Check(new RidgeSite(0,0,Hull.Shuttle,x,arm.T,RidgeHeading.QuarterTurn,map.Scale));
                    Check(new RidgeSite(0,0,Hull.Shuttle,x,(arm.T+arm.B)/2,0,map.Scale));
                    Check(new RidgeSite(1,0,Hull.Dock,x,arm.T,0,map.Scale));
                }
                for(int y=map.Top;y<=map.Bottom;y+=pitch)
                for(int x=OriginX-map.Margin;x<=OriginX+map.Margin;x+=pitch)
                {
                    Check(new RidgeSite(-1,0,Hull.Depot,x-1,y-1,1,1,0));
                    Check(new RidgeSite(-1,0,Hull.Base,x,y,437,map.Scale));
                }
                foreach(var box in terrain)
                {
                    Check(new RidgeSite(-1,1,Hull.Depot,box.R+1,box.T,1,1,0));
                    Check(new RidgeSite(-1,1,Hull.Depot,box.R,box.T,1,1,0));
                }
                Check(new RidgeSite(-1,0,Hull.Depot,OriginX,map.MiddleY,pitch*2,pitch,137));
                Check(new RidgeSite(-1,0,Hull.Depot,OriginX+map.Margin,map.Bottom,1,1,0));
                // The current survey always has enough deposits to index.
                // Exercise the independent lot fallback on a clear preview
                // without disabling tile filtering for terrain.
                work.LotScan=true;
                Check(new RidgeSite(1,0,Hull.Depot,OriginX+map.Margin,map.Bottom,1,1,0));
                work.LotScan=false;
            }
            Compare(RidgeMap.Reference);
            Compare(RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>()));
            Compare(chart); Compare(free); Compare(cleared); Compare(occupied); Compare(moved);
            ulong all=0;
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<chart.GroveCount;i++) all|=1UL<<RidgeFeature.Grove(bank,i);
            var open=cleared.WithClearings(all);
            Compare(open);
            Compare(closed,edgesOnly:true);
            Compare(occupied,edgesOnly:true);
            // Even a small survey can have enough movement walls to
            // index. Force the unindexed path for every direct comparison.
            string visits=$"frontage {frontages} ordered cases, walls {work.Edges}+{work.EdgeFallback}/{work.DirectWalls}, "+
                $"bridge projections {work.Portals}/{work.RiverScans}";
            Require(work.Edges>0 && work.Edges+work.EdgeFallback<work.DirectWalls &&
                work.Portals>0 && work.Portals==work.RiverScans,"Missing candidate reuse in "+visits);
            Console.WriteLine("PASS "+visits);
            Require(open.TerrainTiles==free.TerrainTiles && open.WithClearings(0).TerrainRows.SequenceEqual(free.TerrainRows),
                "Dense clearing or restore rebuilt tiles or changed terrain order");
            Require(work.Tiled>0 && work.GroundFallback>0 && work.Tiled+work.GroundFallback<work.Ground &&
                work.Masked>0 && work.LotFallback>0 && work.Masked+work.LotFallback<work.Lot,
                $"Placement missing indexed or fallback rows, terrain {work.Tiled}+{work.GroundFallback}/{work.Ground}, lots {work.Masked}+{work.LotFallback}/{work.Lot}");
            Console.WriteLine($"PASS placement {probes} comparisons, terrain {work.Tiled}+{work.GroundFallback}/{work.Ground}, "+
                $"lots {work.Masked}+{work.LotFallback}/{work.Lot} (indexed + fallback / direct)");
        }
    }
}
