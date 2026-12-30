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
        private static bool OverlapsSteel(RidgeSite site,RidgeMap.TidalSpan span,int width)
        {
            // Independently project the four actual corners onto both
            // face normals. Touching, with no positive overlap, is legal.
            double dx=span.TX-span.X,dy=span.TY-span.Y;
            double length=Math.Sqrt(dx*dx+dy*dy);
            var a=site.ToLocal(span.X,span.Y);
            var b=site.ToLocal(span.TX,span.TY);
            double tx=(b.X-a.X)/length,ty=(b.Y-a.Y)/length;
            bool Separate(double nx,double ny)
            {
                double first=a.X*nx+a.Y*ny,last=b.X*nx+b.Y*ny;
                double extent=site.LocalHalfX*Math.Abs(nx)+site.LocalHalfY*Math.Abs(ny)+
                    width*Math.Abs(tx*ny-ty*nx);
                return Math.Min(first,last)+1e-5>=extent || Math.Max(first,last)-1e-5<=-extent;
            }
            return !Separate(1,0) && !Separate(0,1) && !Separate(tx,ty) && !Separate(-ty,tx);
        }

        // Completed work isolates the wall, route and sight consumers. Free
        // endpoints can straddle a cliff. Choose each positive by immutable
        // ground support before cutting and retain the unsupported detour.
        private static void WoodlandLanes(RidgeMap field)
        {
            const Hull small=Hull.Worker,large=Hull.Eccentric;
            const int step=RidgeMap.CutLayer.Pitch;
            int narrow=RidgeFelling.GroupWidth(field.Scale,small)-2*RidgeMap.MaxFlare;
            int wide=RidgeFelling.GroupWidth(field.Scale,large);
            bool checkedDetour=false;
            void Cross(int direction)
            {
                for(int tree=0;tree<field.GroveCount;tree++)
                foreach(var p in field.GroveBodies(0,tree))
                {
                    int x=p.X,y=p.Y,edge=Math.Min(p.Width,p.Depth)+field.Scale.Wall(large);
                    int first=(edge/step+1)*step;
                    for(int reach=first;reach<=first+field.Scale.MaximumLaneWidth;reach+=RidgeMap.StationStep)
                    {
                        int ax=x-reach,ay=y-direction*reach,bx=x+reach,by=y+direction*reach;
                        if(!RidgeConvoy.Fits(field,large,ax,ay) || !RidgeConvoy.Fits(field,large,bx,by)) continue;
                        bool supported=field.SupportsTravel(large,ax,ay,bx,by);
                        if(!supported && (checkedDetour || field.SupportsTravel(small,ax,ay,bx,by) ||
                            field.SupportsTravel(large,ax,ay,bx,by,RidgeConvoy.Bearing(bx-ax,by-ay)))) continue;
                        bool Clear(RidgeMap m,Hull kind)=>RidgeConvoy.Clear(m,kind,ax,ay,bx,by);
                        RidgeMap Line(int width,int end)
                        {
                            var disks=new RidgeMap.Cut[1+(end+reach)/step];
                            for(int i=0;i<disks.Length;i++)
                            {
                                int j=i*step-reach;
                                disks[i]=new RidgeMap.Cut(x+j,y+direction*j,width);
                                Require(disks[i].Valid(field,false),"Invalid staged woodland cut");
                            }
                            return field.ExtendCuts(disks);
                        }
                        var stopped=Line(narrow,0);
                        var slit=Line(RidgeFelling.MinWidth,reach);
                        var tight=Line(narrow,reach);
                        var broad=Line(wide,reach);
                        Require(!Clear(field,small) && !field.Visible(ax,ay,bx,by) && !field.WoodlandSight(ax,ay,bx,by) &&
                            stopped.CutAt(ax,ay) && !stopped.CutAt(bx,by) && !Clear(stopped,small) &&
                            !stopped.Visible(ax,ay,bx,by),"Interrupted work opened the far side");
                        Require(slit.Visible(ax,ay,bx,by) && slit.WoodlandSight(ax,ay,bx,by) && !Clear(slit,small) &&
                            !tight.Visible(x,y-p.Depth,x,y+p.Depth),"A clear ray granted vehicle access or erased the sides");
                        var route=RidgeConvoy.Plan(tight,small,ax,ay,bx,by);
                        if(!supported)
                        {
                            int worker=field.Scale.Wall(small),vehicle=field.Scale.Wall(large);
                            Require(tight.WoodlandClear(ax,ay,bx,by,worker,worker) &&
                                broad.WoodlandClear(ax,ay,bx,by,vehicle,vehicle) &&
                                !Clear(tight,small) && !Clear(broad,large) && route is { Count:>1 },
                                "A completed cut crossed unsupported ground or lost the worker detour");
                            CheckSurveySegments(tight,route!,(ax,ay),(bx,by),small,"Woodland detour ");
                            checkedDetour=true;
                            continue;
                        }
                        string lane=$"Angled lane at {x},{y} direction {direction} reach {reach}";
                        Require(Clear(tight,small) && RidgeConvoy.Clear(tight,small,bx,by,ax,ay) &&
                            route!=null && route.Count==1 && route.Peek()==(bx,by),
                            $"{lane} lost direct worker transit or return");
                        Require(!Clear(tight,large) && !RidgeConvoy.Fits(tight,large,x,y),
                            $"{lane} admitted a large hull through the narrow cut");
                        Require(Clear(broad,large) && RidgeConvoy.Clear(broad,large,bx,by,ax,ay) &&
                            RidgeConvoy.Fits(broad,large,x,y),$"{lane} blocked a large hull after widening");
                        var point=new RidgeSite(-1,0,Hull.Depot,x,y,step,step,scale:field.Scale);
                        var overlap=new RidgeSite(-1,0,Hull.Depot,x,y,p.Width,p.Depth,scale:field.Scale);
                        bool Placed()=>!field.SiteObstaclesClear(point) && tight.SiteObstaclesClear(point) &&
                            !tight.SiteObstaclesClear(overlap);
                        Require(Placed(),"Terrain tiles ignored a cut or exposed a retained shoulder");
                        using(var scan=new RidgeMap.PlacementSample { Direct=true })
                            Require(Placed(),"Direct placement and terrain tiles disagree");
                        var whole=tight.WithClearings(1UL<<RidgeFeature.Grove(0,tree));
                        var held=whole.WithClearings(0);
                        var hidden=tight.WithCuts(RidgeMap.CutLayer.Empty);
                        foreach(var m in new[]{field,stopped,slit,tight,broad,whole,held,hidden})
                            Require(m.TerrainTiles==field.TerrainTiles && m.TerrainRows.SequenceEqual(m.Terrain()),
                                "Clearing republished public tiles or reordered the wall rows");
                        Require(held.SameCuts(tight) && held.TerrainRows.SequenceEqual(tight.TerrainRows) &&
                            Clear(held,small) && !Clear(hidden,small) && !hidden.Visible(ax,ay,bx,by) && !field.CutAt(x,y),
                            "A held or unobserved map borrowed a different clearing");
                        return;
                    }
                }
                throw new InvalidOperationException("No exterior woodland crossing for this diagonal");
            }
            Cross(-1); Cross(1);
            Require(checkedDetour,"Missing unsupported woodland crossing");
            var cover=field.Cover(0,0);
            var rock=field.TerrainRows[0];
            int rx=(rock.L+rock.R)/2,ry=(rock.T+rock.B)/2;
            var patch=field.ExtendCuts(new[]{new RidgeMap.Cut(cover.X,cover.Y,wide),new RidgeMap.Cut(rx,ry,wide)});
            Require(field.Blocked(cover.X,cover.Y) && !patch.Blocked(cover.X,cover.Y) &&
                patch.Blocked(rx,ry) && patch.TerrainRows[0]==rock,"A local cut ignored cover or removed fixed rock");
        }

        // Bounded geometry control. Production placement and the seat-specific
        // clearing in FreeTerrain cover the rules around this predicate.
        // Revisit these edges when the bank shapes or footprint order change.
        private static void PlacementRangeChecks()
        {
            var chart=PassageBoard(m=>m.PublicCount>0,"placement and root clearance",true,119);
            var fitted=chart.Scale.WithFits(new RidgeScaleFit("CU-Tower/gun","Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null));
            var cosmetic=chart.WithScale(fitted);
            int last=chart.GroveCount-1;
            ulong bit=1UL<<RidgeFeature.Grove(1,last);
            var cleared=chart.WithClearings(bit).WithSites(Array.Empty<RidgeSite>());
            var free=chart.WithSites(Array.Empty<RidgeSite>());
            var grove=free.GroveBodies(1,last)[0];
            var point=new RidgeSite(-1,1,Hull.Depot,grove.X,grove.Y,1,1,0);
            // Deployment removes reserved pad footprints, while keeping
            // the survey tiles shared and each seat's clearing private.
            Require(cleared.SiteObstaclesClear(point) && !free.SiteObstaclesClear(point) &&
                cleared.TerrainTiles==free.TerrainTiles && free.TerrainTiles==chart.TerrainTiles &&
                free.TerrainRows==chart.TerrainRows && free.LotRows.SequenceEqual(chart.LotRows.Slice(chart.ActivePads)) &&
                !cleared.WithClearings(0).SiteObstaclesClear(point),"First reader published its private grove mask");
            var closed=free.WithPassages(default);
            Require(closed.TerrainTiles==free.TerrainTiles && closed.WithPassages(free.OpenMask).TerrainTiles==free.TerrainTiles &&
                closed.OpenMask.IsEmpty && free.OpenMask==chart.PublicMask,"Passage state replaced public terrain");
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

            var reference=RidgeMap.Reference.ForDeployment();
            WoodlandLanes(reference);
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
                // Apply the same public bridge occupation as the road
                // controls. Scan every nearby root independently of tiles.
                var roadbed=new System.Collections.Generic.HashSet<(int X,int Y)>();
                map.TrimSpurRoots(roadbed);
                for(int i=0;i<map.SpanCount;i++) map.TrimDeckRoots(i,roadbed);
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
                        if(roadbed.Contains((tree.X,tree.Y)) || map.CutAt(tree.X,tree.Y)) continue;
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
                    // Compare both rectangles on the four edge normals.
                    // A diagonal footprint need not fill its bounding box.
                    if(!mobile)
                    {
                        foreach(var road in map.CrossingApproaches)
                            if(site.IntersectsPath(road.X,road.Y,road.TX,road.TY,road.HalfWidth,
                                road.HalfWidth,false)) return false;
                        foreach(var span in map.TidalSpans)
                        {
                            int id=map.DeckSection(span);
                            int width=id<0 ? span.HalfWidth : Math.Max(span.HalfWidth,RidgeMap.BridgeHalfWidth);
                            if(OverlapsSteel(site,span,width)) return false;
                        }
                    }
                    if((site.Id<0 || mobile) && StandingRoot(site)) return false;
                    // Ordinary foundation water belongs to Fits. Dock slips
                    // exclude whole arms. A mobile body needs actual contact.
                    if(site.Kind==Hull.Dock || mobile && site.Grade(map).Low<=RidgeCoast.Water)
                        foreach(var box in map.TidalWalls)
                            if(site.X+site.HalfX>=box.L && site.X-site.HalfX<=box.R &&
                                site.Y+site.HalfY>=box.T && site.Y-site.HalfY<=box.B && Touch(box)) return false;
                    foreach(var box in terrain) if(Touch(box)) return false;
                    foreach(var building in map.Structures) if(site.Overlaps(building)) return false;
                    int first=map.FreePlacement ? map.Structures.Length : map.ActivePads;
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
                    for(int span=0;span<map.PublicCount;span++)
                    {
                        Edge(map.SpanX(span),map.SpanY(span),angle);
                        foreach(int bank in new[]{0,1})
                        {
                            var lip=map.BridgeAnchor(span,bank);
                            Edge(lip.X,lip.Y,angle);
                        }
                    }
                    Edge(grove.X,grove.Y,angle);
                }
                if(edgesOnly) return;
                foreach(var span in map.TidalSpans)
                    Check(new RidgeSite(-1,0,Hull.Depot,(span.X+span.TX)/2,(span.Y+span.TY)/2,1,1,0));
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
                for(int i=0;i<map.SpanCount;i++)
                    Check(new RidgeSite(-1,0,Hull.Depot,map.SpanX(i),map.SpanY(i),pitch*2,pitch,137));
                Check(new RidgeSite(-1,0,Hull.Depot,OriginX+map.Margin,map.Bottom,1,1,0));
                // The current survey always has enough deposits to index.
                // Exercise the independent lot fallback on a clear preview
                // without disabling tile filtering for terrain.
                work.LotScan=true;
                Check(new RidgeSite(1,0,Hull.Depot,OriginX+map.Margin,map.Bottom,1,1,0));
                work.LotScan=false;
            }
            Compare(RidgeMap.Reference);
            Compare(reference);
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
