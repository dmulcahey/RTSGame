#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        [ThreadStatic] private static PlacementSample? placement;

        internal sealed class PlacementSample : IDisposable
        {
            internal bool Direct;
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
            var chart=RidgeMap.Generate(68231,true).WithFrontier(true,true).WithWilds().WithCoast().WithBights().AtScale();
            var fitted=chart.Scale.WithFits(new RidgeScaleFit("CU-Tower/gun","Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null));
            var cosmetic=chart.WithScale(fitted);
            int last=chart.GroveCount-1;
            ulong bit=1UL<<RidgeFeature.Grove(1,last);
            var cleared=chart.WithClearings(bit).WithSites(Array.Empty<RidgeSite>());
            var free=chart.WithSites(Array.Empty<RidgeSite>());
            var grove=free.Grove(1,last);
            var point=new RidgeSite(-1,1,Hull.Depot,grove.X,grove.Y,1,1,0,true);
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
                buildings[i]=new RidgeSite(true,i+1,0,Hull.Tower,left+pitch*(1+i%8),top+pitch*(1+i/8),i*31,free.Scale);
            var occupied=cleared.WithSites(buildings);
            buildings[count-1]=new RidgeSite(true,count,0,Hull.Tower,grove.X,grove.Y,457,free.Scale);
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
                // Independent enumeration in the original geometry order.
                bool Expected(RidgeSite site)
                {
                    bool Touch((int L,int T,int R,int B) q) => map.WorldScale ?
                        site.OverlapsBox(q.L,q.T,q.R,q.B) :
                        site.X+site.HalfX>=q.L && site.Y+site.HalfY>=q.T &&
                        site.X-site.HalfX<=q.R && site.Y-site.HalfY<=q.B;
                    foreach(var box in terrain) if(Touch(box)) return false;
                    if(map.WorldScale)
                        foreach(var building in map.Structures) if(site.Overlaps(building)) return false;
                    int first=!map.FreePlacement ? PadCount : map.WorldScale ? map.Structures.Length : 0;
                    for(int i=first;i<lots.Length;i++) if(Touch(lots[i])) return false;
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
                        throw new InvalidOperationException($"Placement mismatch on {map.Code} at {site.X},{site.Y}, heading {site.Heading}");
                    probes++;
                }
                // A filtered edge must yield every original candidate
                // in order. Include off-chart clipping, rotated walls,
                // held snapshots and the two directions of a deck.
                void Edge(int x,int y,int bearing)
                {
                    var site=new RidgeSite(map.WorldScale,-1,0,Hull.Base,x,y,bearing,map.Scale);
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
                for(int y=map.Top;y<=map.Bottom;y+=pitch)
                for(int x=OriginX-map.Margin;x<=OriginX+map.Margin;x+=pitch)
                {
                    Check(new RidgeSite(-1,0,Hull.Depot,x-1,y-1,1,1,0,map.WorldScale));
                    Check(new RidgeSite(map.WorldScale,-1,0,Hull.Base,x,y,437,map.Scale));
                }
                foreach(var box in terrain)
                {
                    Check(new RidgeSite(-1,1,Hull.Depot,box.R+1,box.T,1,1,0,map.WorldScale));
                    Check(new RidgeSite(-1,1,Hull.Depot,box.R,box.T,1,1,0,map.WorldScale));
                }
                Check(new RidgeSite(-1,0,Hull.Depot,OriginX,map.MiddleY,pitch*2,pitch,137,map.WorldScale));
                Check(new RidgeSite(-1,0,Hull.Depot,OriginX+map.Margin,map.Bottom,1,1,0,map.WorldScale));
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
                "Placement did not exercise both indexes and their direct fallbacks");
            Console.WriteLine($"PASS placement {probes} comparisons, terrain {work.Tiled}+{work.GroundFallback}/{work.Ground}, "+
                $"lots {work.Masked}+{work.LotFallback}/{work.Lot} (indexed + fallback / direct)");
        }
    }
}
