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
            int n=map.CoverCount+map.GroveCount;
            for(int bank=0;bank<RidgeMap.Banks;++bank)
            for(int i=0;i<n;++i)
            {
                int g=i-map.CoverCount;
                int id=g<0 ? bank*RidgeFeature.PerBank+i : RidgeFeature.Grove(bank,g);
                // At the easternmost face use its last occupied station.
                // A compound stand need not occupy its enclosing corner.
                var p=g<0 ? map.Cover(bank,i) : map.GroveBodies(bank,g)[0];
                if(g>=0)
                    foreach(var body in map.GroveBodies(bank,g))
                        if(body.X+body.Width>p.X+p.Width || body.X+body.Width==p.X+p.Width &&
                            body.Y+body.Depth>p.Y+p.Depth) p=body;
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

        // Count ground once, even where branches overlap. Measure on
        // terrain cells so a pile of small rectangles cannot masquerade as
        // a continuous stand with room for mature trees.
        private const int WoodlandCrownRadius=5000;
        private static (int Cells,int Deep,int Return,int Opening,int Mature,int Bodies) WoodlandMass(RidgeMap m,int seat)
        {
            const int pitch=RidgeMap.ReliefPitch;
            int First(int x)=>x/pitch*pitch+(x%pitch>0 ? pitch : 0);
            var cells=new Dictionary<(int X,int Y),int>();
            int bodies=0;
            for(int i=0;i<m.GroveCount;i++)
            foreach(var p in m.GroveBodies(seat,i))
            {
                bodies++;
                int radial=p.X-OriginX;
                for(int x=First(radial-p.Width);x<=radial+p.Width;x+=pitch)
                for(int y=First(p.Y-p.Depth);y<=p.Y+p.Depth;y+=pitch)
                {
                    int room=Math.Min(p.Width-Math.Abs(x-radial),p.Depth-Math.Abs(y-p.Y));
                    if(!cells.TryGetValue((x,y),out int old) || room>old) cells[(x,y)]=room;
                }
            }
            int flank=cells.Keys.Count(p=>Math.Abs(p.X)>=m.LandMargin && p.Y>=m.ShelfTop && p.Y<=SouthY-RidgeMap.ShelfEntry);
            int opening=0,mature=0;
            foreach(var p in cells)
                if(p.Key.Y>=MinY && Math.Abs(p.Key.X)<m.LandMargin)
                {
                    opening++;
                    if(p.Value>=WoodlandCrownRadius) mature++;
                }
            return (cells.Count,cells.Values.Count(n=>n>=WoodlandCrownRadius),flank,opening,mature,bodies);
        }

        // Start from an actual pickup, independent of the stand's storage
        // order. An external lip needs both clearance and a worker route.
        private static (int X,int Y)? WoodlandApproach(RidgeMap map,int pad,int id)
        {
            var start=map.PickupAt(HomeNode(pad),SlotCount/2);
            bool Face(int x,int y)
            {
                if(map.Blocked(x,y) || !RidgeConvoy.Fits(map,Hull.Worker,x,y)) return false;
                var p=RidgeFeature.Point(map,id,x,y);
                return map.Clear(x,y,p.X,p.Y) && map.FireLine(x,y,p.X,p.Y) &&
                    RidgeConvoy.Plan(map,Hull.Worker,start.X,start.Y,x,y)!=null;
            }
            foreach(var p in RidgeFeature.WoodlotBodies(map,id))
            {
                int w=p.Width+RidgeSite.Access,d=p.Depth+RidgeSite.Access;
                if(Face(p.X,p.Y+d)) return (p.X,p.Y+d);
                if(Face(p.X,p.Y-d)) return (p.X,p.Y-d);
                if(Face(p.X-w,p.Y)) return (p.X-w,p.Y);
                if(Face(p.X+w,p.Y)) return (p.X+w,p.Y);
                // A narrow channel can close the middle of a working
                // edge but leave the outer end reachable.
                for(int sign=-1;sign<=1;sign+=2)
                {
                    int x=p.X+sign*p.Width,y=p.Y+sign*p.Depth;
                    if(Face(x,p.Y+d)) return (x,p.Y+d);
                    if(Face(x,p.Y-d)) return (x,p.Y-d);
                    if(Face(p.X-w,y)) return (p.X-w,y);
                    if(Face(p.X+w,y)) return (p.X+w,y);
                }
            }
            return null;
        }

        // Close public crossings and test both occupied homes against
        // every shoreline section. A pad is neither a seat nor a coast.
        private static void WoodlandDocks(RidgeMap map,int seat,int pad)
        {
            var start=map.PickupAt(HomeNode(pad),SlotCount/2);
            Require(map.ClearedMask==0 && map.GroveCount>0,"Woodland dock needs intact stands");
            var ports=map.Coast.Beaches(start.X,start.Y,true)
                .OrderBy(p=>Battlefield.Length(p.X-start.X,p.Y-start.Y))
                .Where(p=>RidgeFleet.CanLaunch(map,p,seat))
                .Select(p=>(p,lot:RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y,p.Heading)))
                .Where(c=>RidgeSiting.FitsDock(map,c.lot));
            foreach(var (pier,lot) in ports)
            foreach(var face in DockStations(map,pier,lot))
            {
                if(!map.MainlandAccess(pad,face.X,face.Y) ||
                    RidgeConvoy.Plan(map,Hull.Worker,start.X,start.Y,face.X,face.Y)==null) continue;
                Require(RidgeSiting.TryShore(map,lot,out var shore) && shore.Berth==pier.Berth &&
                    map.Visible(face.X,face.Y,pier.X,pier.Y) &&
                    !map.Coast.Wet(face.X,face.Y) && map.Coast.Wet(pier.Berth.X,pier.Berth.Y),
                    $"Bad woodland dock {map.Code} home {pad} at {pier.X}/{pier.Y} face {face}");
                return;
            }
            throw new InvalidOperationException($"No reachable woodland dock {map.Code} home {pad} from {start}");
        }

        private static bool ReachedStand(RidgeMap map,int id)
        {
            var stand=RidgeFeature.Woodlot(map,id);
            // The index ranks plausible access. Only the exact route can
            // prove it, including where an intervening bridge has closed.
            var pads=map.Homelands.ToArray().OrderBy(pad=>
            {
                var start=map.Pad(pad);
                return Battlefield.Length(start.X-stand.X,start.Y-stand.Y);
            });
            return pads.Any(pad=>WoodlandApproach(map,pad,id).HasValue);
        }

        private static void ForestAccess(RidgeMap survey,int seat)
        {
            var game=CutBoard(survey);
            var closed=game.ResourceFixtureMap.WithSites(Array.Empty<RidgeSite>()).WithPassages(default);
            Require(!closed.TidalWalls.IsEmpty,"No active tributary on "+closed.Code);
            for(int owner=0;owner<game.SeatCount;owner++)
                WoodlandDocks(closed,owner,game.View(owner).HomePad);
            for(int section=0;section<RidgeMap.Banks;section++)
            for(int i=0;i<closed.GroveCount;i++)
            {
                int id=RidgeFeature.Grove(section,i);
                Require(ReachedStand(closed,id),$"Lost woodland access {closed.Code} stand {id}");
            }
            CutSurveyStand(game,seat);
            Scenario.ObserveOutcome($"woodland/occupied-{(seat==0 ? "wide" : "compact")}-seat-{seat}",
                new { Seat=seat, closed.SurveyStamp, MapSpan=closed.Span, closed.GroveCount, game.Tick,
                     OwnerCleared=game.View(seat).Layout.ClearedMask, RivalCleared=game.View(1-seat).Layout.ClearedMask }, casePrefix: "ESTUARY.");
        }

        // A centre may be dry but leave too little room to turn. Find
        // such an exposed face from the current geometry. The worker still
        // needs either an actionable endpoint or an explicit refusal.
        private static void RejectShallowCut(RidgeMap survey)
        {
            var d=CutBoard(survey);
            var map=d.View(0).Layout;
            for(int i=0;i<map.GroveCount;i++)
            foreach(var body in map.GroveBodies(0,i))
            foreach(int direction in new[]{-1,1})
            {
                int x=body.X,y=body.Y+direction*(body.Depth+RidgeSite.Access);
                if(map.Blocked(x,y) || RidgeConvoy.Fits(map,Hull.Worker,x,y)) continue;
                int id=RidgeFeature.Grove(0,i);
                int worker=d.StageCrossingActor(0,Hull.Worker,x,y);
                var view=ShelterPacket(d,0);
                Require(RidgeFelling.Visible(view,id),$"Shallow woodland control was hidden {map.Code} {id}");
                var offer=RidgeFelling.Preview(view,worker,id);
                Require(!offer.Allowed || RidgeConvoy.Fits(map,Hull.Worker,offer.X,offer.Y),
                    $"Worker offered an unusable edge {map.Code} {offer.X}/{offer.Y}");
                Scenario.ObserveOutcome("woodland/shallow-face-refusal",
                    new { Seat=0, map.SurveyStamp, MapSpan=map.Span, Feature=id, Worker=worker, Dry=!map.Blocked(x,y),
                         StartFits=RidgeConvoy.Fits(map,Hull.Worker,x,y), offer.Allowed,
                         OfferedFaceFits=offer.Allowed && RidgeConvoy.Fits(map,Hull.Worker,offer.X,offer.Y) }, casePrefix: "ESTUARY.");
                return;
            }
            throw new InvalidOperationException("Missing shallow woodland control "+map.Code);
        }

        private static RidgeMap WoodlandGeometry(RidgeMap survey)
        {
            Require(RidgeMap.TryBlueprint(survey.Blueprint(),out var restored),"Survey woods reload");
            var map=survey.WithSites(Array.Empty<RidgeSite>());
            Require(restored.SameSurvey(survey) && restored.GroveCount==RidgeFeature.GroveSlots &&
                map.GroveCount==restored.GroveCount,"Woodland slots or survey changed on reload");
            CheckWoodEdges(map);
            var footprints=new List<(int Id,int X,int Y,int W,int D)>();
            void Add(int id,(int X,int Y,int Width,int Depth) p)
            {
                Require(map.Coast.Dry(p.X,p.Y,p.Width,p.Depth) && !map.TidalBank(p.X,p.Y,p.Width,p.Depth),
                    $"Water in planted body {map.Code} {id} {p}");
                foreach(var q in footprints)
                    if(id!=q.Id && Math.Abs(p.X-q.X)<=p.Width+q.W && Math.Abs(p.Y-q.Y)<=p.Depth+q.D)
                        throw new InvalidOperationException($"Overlapping features {map.Code} {q.Id} and {id}");
                footprints.Add((id,p.X,p.Y,p.Width,p.Depth));
            }
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<map.CoverCount;i++)
            {
                var p=map.Cover(bank,i);
                Require(restored.Cover(bank,i)==p && map.Blocked(p.X,p.Y),"Cover drift "+map.Code);
                Add(bank*RidgeFeature.PerBank+i,p);
            }
            int rows=0,notches=0,spread=0;
            int matureBanks=0;
            ulong all=0;
            for(int seat=0;seat<RidgeMap.Banks;seat++)
            for(int i=0;i<map.GroveCount;i++)
            {
                int id=RidgeFeature.Grove(seat,i);
                string label=$"{map.Code} stand {id}";
                var bodies=map.GroveBodies(seat,i);
                var g=map.Grove(seat,i);
                Require(RidgeFeature.Exists(map,id) && RidgeFeature.Bank(id)==seat &&
                    RidgeFeature.GroveIndex(id)==i && (all&(1UL<<id))==0 &&
                    RidgeFeature.Woodlot(restored,id)==g,"Duplicate or moved woodlot "+label);
                Require(!bodies.IsEmpty && bodies.SequenceEqual(restored.GroveBodies(seat,i)),
                    "Missing or non-reproducible stand "+label);
                // Growth can exhaust the available ground before a seed
                // patch becomes a mature belt. Verify the entire footprint
                // and its removal even for those small stands.
                if(bodies.Length<3)
                {
                    var remaining=map.TerrainRows.ToArray().ToList();
                    foreach(var p in bodies)
                        Require(remaining.Remove((p.X-p.Width,p.Y-p.Depth,p.X+p.Width,p.Y+p.Depth)),
                            "Small stand absent from the physical terrain "+label);
                    var felled=map.WithClearings(1UL<<id);
                    Require(felled.Cleared(id) && !map.Cleared(id) && !restored.Cleared(id) &&
                        felled.TerrainRows.SequenceEqual(remaining.ToArray()) &&
                        felled.WithClearings(0).TerrainRows.SequenceEqual(map.TerrainRows),
                        "Small stand clearing changed another obstacle or its source "+label);
                }
                if(bodies.Length>3) spread++;
                int l=int.MaxValue,t=l,r=int.MinValue,b=r;
                int cores=0;
                for(int j=0;j<bodies.Length;j++)
                {
                    var p=bodies[j];
                    // A mature belt needs multiple connected areas big
                    // enough for 10 m canopy spans, beyond its seed patch.
                    if(p.Width>=WoodlandCrownRadius && p.Depth>=WoodlandCrownRadius) cores++;
                    l=Math.Min(l,p.X-p.Width); r=Math.Max(r,p.X+p.Width);
                    t=Math.Min(t,p.Y-p.Depth); b=Math.Max(b,p.Y+p.Depth);
                    bool connected=j==0;
                    for(int k=0;k<j;k++)
                    {
                        var q=bodies[k];
                        if(Math.Abs(p.X-q.X)<p.Width+q.Width && Math.Abs(p.Y-q.Y)<p.Depth+q.Depth)
                            connected=true;
                    }
                    Add(id,p);
                    Require(connected && map.Blocked(p.X,p.Y),
                        $"Disconnected, submerged or missing body {j} {p} of {label}");
                }
                if(bodies.Length>=3 && cores>=2) matureBanks|=1<<seat;
                Require(l>=g.X-g.Width && t>=g.Y-g.Depth && r<=g.X+g.Width && b<=g.Y+g.Depth &&
                    2*g.Width-(r-l)<=1 && 2*g.Depth-(b-t)<=1,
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
                Require(!map.GroveLips(id).IsEmpty,"No exposed face "+label);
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
            Require(cut.ClearedMask==all && cut.Survey==survey && survey.ClearedMask==0,
                "Clearing mutated the public survey "+map.Code);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int high=RidgeFeature.Grove(bank,map.GroveCount-1);
                var upper=map.WithClearings(1UL<<high);
                Require(high>=32 && upper.ClearedMask==(1UL<<high) && upper.Cleared(high) && !upper.Cleared(high-32) &&
                    upper.TerrainRows.Length==map.TerrainRows.Length-map.GroveBodies(bank,map.GroveCount-1).Length,
                    "High bit aliased another woodlot");
                var lip=map.GroveLips(high)[0];
                bool Known(int id)=>id==high && !upper.Cleared(id);
                Require(RidgeTactics.Fringe(upper,RidgeConfig.Standard.EdgeDepth,Hull.Scout,lip.L,lip.T,Known)==-1,
                    "Felled stand retained woodland protection");
            }
            Require(matureBanks==(1<<RidgeMap.Banks)-1,"No mature woodland belt on both approaches "+map.Code);
            Require(spread>0 && notches>=map.GroveCount && cut.TerrainRows.Length==map.TerrainRows.Length-rows &&
                cut.TerrainRows.SequenceEqual(cut.Terrain()) && cut.WithClearings(0).TerrainRows.SequenceEqual(map.TerrainRows),
                "Missing succession, irregular woodland edges or per-body clearings "+map.Code);
            bool rejected=false;
            try { map.GroveBodies(0,map.GroveCount); }
            catch(ArgumentOutOfRangeException) { rejected=true; }
            Require(rejected,"Grove overflow aliased a valid feature");
            CrownBoundaries(map);
            Console.WriteLine($"Survey woods {map.Code} bodies={rows} stands={map.GroveCount*RidgeMap.Banks} openCorners={notches} spread={spread}");
            return map;
        }

        private static void CrownBoundaries(RidgeMap map)
        {
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int id=bank*RidgeFeature.PerBank;
                if(map.CoverCount>0)
                {
                    var rock=map.Cover(bank,0);
                    var bare=map.WithClearings(1UL<<id);
                    Require(!bare.Cleared(id) && bare.Blocked(rock.X,rock.Y) &&
                        bare.TerrainRows.SequenceEqual(map.TerrainRows),"Crown loss removed solid stone");
                }
                // Only a real tree may address the clearing mask.
                int empty=bank*RidgeFeature.PerBank+RidgeMap.Breaks;
                bool rejected=false;
                try { map.WithClearings(1UL<<empty); }
                catch(ArgumentException) { rejected=true; }
                Require(rejected,"Unplanted cover accepted as a woodland screen");
            }
            var stations=new HashSet<int>();
            foreach(int pad in map.Homelands)
            {
                int id=map.ServiceId(pad);
                Require(stations.Add(id) && id>=RidgeFeature.WoodLimit && id<RidgeFeature.Limit &&
                    RidgeFeature.Exists(map,id) && RidgeFeature.Relay(id) && !RidgeFeature.IsGrove(id) &&
                    RidgeFeature.CrownBit(map,id)==0 &&
                    RidgeFeature.Point(map,id,0,0)==map.ServicePoint(id),"A station collided with a wood or another station");
            }
            Require(map.ServiceId(-1)<0 && !RidgeFeature.Exists(map,RidgeFeature.Limit) &&
                !RidgeFeature.Relay(RidgeFeature.WoodLimit-1) && !RidgeFeature.Relay(RidgeFeature.Limit),
                "Unknown home or out-of-range signal accepted");
            foreach(int id in new[]{RidgeFeature.WoodLimit-1,RidgeFeature.WoodLimit+map.Homelands.Length})
            {
                try { map.ServicePoint(id); }
                catch(ArgumentOutOfRangeException) { continue; }
                throw new InvalidOperationException("A wood or missing post supplied relay geometry");
            }
        }

        // Stage one worker at a reachable opening or hill stand.
        // Use ordinary orders and decoded packets for the cut and fog checks.
        private static void CutSurveyStand(Duel d,int seat)
        {
            var view=d.View(seat);
            var other=d.View(1-seat);
            int home=view.HomePad;
            var map=view.Layout;
            var origin=map.Pad(home);
            (int Id,int X,int Y) Select()
            {
                var stands=Enumerable.Range(RidgeFeature.Fixed,RidgeFeature.WoodLimit-RidgeFeature.Fixed)
                    .Where(id=>RidgeFeature.Exists(map,id) && !RidgeFelling.Visible(other,id))
                    .OrderBy(id=>
                    {
                        var q=RidgeFeature.Woodlot(map,id);
                        return Battlefield.Length(q.X-origin.X,q.Y-origin.Y);
                    });
                foreach(int id in stands)
                    if(WoodlandApproach(map,home,id) is {} p && d.OpenProjectStand(Hull.Worker,p.X,p.Y))
                        return (id,p.X,p.Y);
                throw new InvalidOperationException($"No working stand on {map.Code} for home {home}");
            }
            var (id,x,y)=Select();
            var bodies=RidgeFeature.WoodlotBodies(map,id);
            int worker=d.StageCrossingActor(seat,Hull.Worker,x,y);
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

        public static void WoodlandSurveys()
        {
            Require(RidgeFeature.Grove(0,0)==10 && RidgeFeature.Grove(1,0)==18 &&
                RidgeFeature.Grove(1,7)==25 && RidgeFeature.Grove(1,RidgeFeature.GroveSlots-1)==RidgeFeature.WoodLimit-1,
                "Grove identities outside the report or clearing mask");
            // The first unallocated grove would be the first real relay if
            // the two address spaces were joined by unchecked arithmetic.
            static void RejectWood(Func<int> read)
            {
                try { read(); }
                catch(ArgumentOutOfRangeException) { return; }
                throw new InvalidOperationException("A woodland lookup aliased another feature");
            }
            RejectWood(()=>RidgeFeature.Grove(0,RidgeFeature.GroveSlots));
            RejectWood(()=>RidgeFeature.Grove(RidgeMap.Banks,0));
            RejectWood(()=>RidgeFeature.Grove(0,-1));
            RejectWood(()=>RidgeFeature.Bank(RidgeFeature.WoodLimit));
            RejectWood(()=>RidgeFeature.GroveIndex(RidgeFeature.WoodLimit));
            CheckWoodEdges(RidgeMap.Reference);
            int boards=0,cells=0,deep=0;
            foreach(int seed in new[]{68231,615})
            foreach(bool compact in new[]{false,true})
            foreach(bool expanded in new[]{false,true})
            foreach(bool rich in new[]{false,true})
            {
                var survey=RidgeMap.Generate(seed,compact,expanded:expanded,rich:rich);
                var map=WoodlandGeometry(survey);
                boards++;
                if(!expanded || !rich) continue;
                Require(RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,null,out var fresh) &&
                    fresh.SameSurvey(survey),"Ordinary roll replaced the surveyed forest");
                for(int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    var mass=WoodlandMass(map,bank);
                    Require(mass.Cells>0 && mass.Deep*5>=mass.Cells && mass.Bodies>map.GroveCount,
                        $"Thin woodland {map.Code} bank {bank} {mass}");
                    cells+=mass.Cells;
                    deep+=mass.Deep;
                }
            }
            Console.WriteLine($"PASS Woodland {boards} surveys, {deep}/{cells} cells with mature crown clearance on ordinary rolls");
        }

        public static void WoodlandChecks()
        {
            // A closed tributary once isolated the east stand on this draw.
            const int pocket=-1620270563;
            var direct=RidgeMap.Generate(pocket,true);
            Require(RidgeMap.TryRollBoard(pocket,true,RidgeConfig.Standard.CoverCount,null,out var rolled) &&
                direct.SourceSeed==(pocket&int.MaxValue) && rolled.SourceSeed==direct.SourceSeed &&
                direct.SameSurvey(rolled) && !direct.SameSurvey(RidgeMap.Generate(pocket,false)),
                "Signed seed must resolve to the same compact forest in the lobby and the direct generator");
            var inlet=direct.WithSites(Array.Empty<RidgeSite>()).WithPassages(default);
            Require(!inlet.TidalWalls.IsEmpty && ReachedStand(inlet,RidgeFeature.Grove(1,6)),
                "Tidal arms enclosed the surveyed stand "+inlet.Code);
            var wide=RidgeMap.Generate(68231);
            ForestAccess(wide,0);
            ForestAccess(RidgeMap.Generate(615,true),1);
            RejectShallowCut(wide);
        }
    }
}
