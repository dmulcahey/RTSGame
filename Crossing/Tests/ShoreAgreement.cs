#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // The outlines and terrain cells are public. Check the edge itself
        // and one millimetre to either side, including the short island faces.
        private static void ShoreContours(RidgeMap map,RidgeCoast original)
        {
            var sea=map.Coast ?? throw new InvalidOperationException("Missing shore in seat report");
            Require(sea.Land.SequenceEqual(original.Land) && sea.Rocks.SequenceEqual(original.Rocks) &&
                sea.Shores.Length==original.Shores.Length,map.Code+" changed coastal survey");
            foreach(var edge in original.Shores)
            {
                var lip=edge.At(edge.Length/2);
                var dry=lip.At(-1);
                var wet=lip.At(1);
                Require(sea.Dry(dry.X,dry.Y,0,0) && sea.Dry(lip.X,lip.Y,0,0) &&
                    map.Grade(lip.X,lip.Y)==RidgeCoast.BankHeight && sea.Wet(wet.X,wet.Y) &&
                    sea.Depth(wet.X,wet.Y)>0 && sea.Bed(wet.X,wet.Y)<RidgeCoast.Water &&
                    map.Grade(wet.X,wet.Y)==RidgeCoast.Water && map.Blocked(wet.X,wet.Y) &&
                    !sea.Navigable(wet.X,wet.Y),map.Code+$" wet/dry split at {lip.X}/{lip.Y}");
            }
            // Sight tests rocks. A low shot must also clear the island lip.
            var rock=sea.Rocks.ToArray().Single(r=>r.L<OriginX && r.R>OriginX);
            int near=sea.BaseY-92000,far=sea.BaseY-192000;
            int side=rock.R+3000;
            Require(!map.Visible(OriginX,near,OriginX,far) && map.Visible(side,near,side,far) &&
                !map.FireLine(side,near,side,far) && !map.FireLine(side,far,side,near) &&
                !sea.Clear(side,near,side,far) && sea.Clear(side,near,side+10000,near) &&
                map.FireLine(side,near,side+10000,near),map.Code+" island cover or open water fire");
            int y=sea.ShelfTop;
            Require(!map.BridgeCoordinate(RidgeMap.NorthSite,y+RidgeMap.BridgeHalfWidth-1) &&
                map.BridgeCoordinate(RidgeMap.NorthSite,y+RidgeMap.BridgeHalfWidth) &&
                map.DeckHeight(y+RidgeMap.BridgeHalfWidth)==RidgeMap.ShelfRise &&
                map.Grade(OriginX+RidgeMap.ThirdHalf,y)==RidgeMap.ShelfRise,map.Code+" bridge on slope");
            foreach(int dx in new[]{1-RidgeMap.ThirdHalf,0,RidgeMap.ThirdHalf-1})
            {
                int x=OriginX+dx;
                Require(sea.Wet(x,y) && map.Grade(x,y)==RidgeCoast.Water && map.Grade(x,y-1)==RidgeCoast.Water &&
                    map.Grade(x,y+1)==RidgeMap.ShelfRise,
                    map.Code+$" inlet seam {x}/{y} grade {map.Grade(x,y)} vs {sea.Grade(x,y)}");
            }
        }

        internal static void ShoreAgreement()
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            foreach(var (seed,compact) in new[]{(68231,false),(615,true)})
            {
                var inland=RidgeMap.Generate(seed,compact).WithFrontier(true,true).WithWilds();
                var map=inland.WithCoast();
                var sea=map.Coast!;
                Require(inland.Coast==null && inland.Grade(OriginX,inland.ShelfTop)==RidgeMap.ShelfRise &&
                    inland.ShelfTop==sea.ShelfTop,map.Code+" changed inland chart");
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map,worldScale:false);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Shore readiness");
                game.Step();
                for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                {
                    ShoreContours(ShelterPacket(game,seat).Layout,sea);
                    ShoreSite North(int region,int x)
                    {
                        foreach(var edge in sea.Shores)
                            if(edge.Region==region && edge.DY==-1 && x>edge.X && x<edge.X+edge.Length)
                                return edge.At(x-edge.X);
                        throw new InvalidOperationException(map.Code+" missing northern edge");
                    }
                    var shore=North(seat,OriginX+(seat==0?-41473:41473));
                    var lot=shore.At(-PadHalfZ);
                    var island=North(2,OriginX+3171).At(-PadHalfZ);
                    int id=Own(game,seat,Hull.Worker).Id;
                    var site=new RidgeSite(0,seat,Hull.Depot,lot.X,lot.Y);
                    game.StageReach(id,site.Approach(0));
                    var v=ShelterPacket(game,seat);
                    var hidden=SeatPacket(game.View(1-seat));
                    void Reject((int X,int Y) p,bool fits)
                    {
                        var at=new RidgeSite(0,seat,Hull.Depot,p.X,p.Y);
                        Require(v.Layout.Fits(at)==fits &&
                            RidgeSiting.SelectBuilder(v,new[]{id},Hull.Depot,p.X,p.Y,out var why)==null &&
                            why.Length>0 && !game.Apply(seat,new Directive(Maneuver.PlaceDepot,id,p.X,p.Y)) &&
                            game.View(seat).Stock==v.Stock,map.Code+$" accepted invalid lot {p}");
                    }
                    Reject(shore.At(1-PadHalfZ),false);
                    Reject(island,true);
                    var pointer=shore.At(RidgeCoast.DryLength);
                    Require(v.Layout.Coast!.TryDock(pointer.X,pointer.Y,out var dock,RidgeCoast.DryLength) &&
                        (dock.X,dock.Y)==(shore.X,shore.Y) &&
                        !game.Apply(seat,new Directive(Maneuver.PlaceDock,id,pointer.X,pointer.Y)) &&
                        game.View(seat).Stock==v.Stock,map.Code+" preview assistance changed a submitted order");
                    Require(RidgeSiting.SelectBuilder(v,new[]{id},Hull.Depot,lot.X,lot.Y,out var need)?.Id==id &&
                        need.Length==0 && RidgeSiting.WorkFaces(v.Layout,site).Contains(site.Approach(0)),
                        map.Code+" dry lip has no builder or service face");
                    Order(game,seat,Maneuver.PlaceDepot,id,lot.X,lot.Y);
                    var paid=ShelterPacket(game,seat);
                    var worker=paid.Units.Single(c=>c.Id==id);
                    Require((worker.PlannedX,worker.PlannedY)==lot && paid.Stock==v.Stock-cfg.Price(Hull.Depot) &&
                        hidden.SequenceEqual(SeatPacket(game.View(1-seat))),map.Code+" quote, location or disclosure");
                    Order(game,seat,Maneuver.Stop,id);
                    Require(game.View(seat).Stock==v.Stock,map.Code+" cancelled site charged");
                    Order(game,seat,Maneuver.PlaceDepot,id,lot.X,lot.Y);
                    game.Step();
                    var built=ShelterPacket(game,seat);
                    var foundation=built.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Depot);
                    Require(At(foundation,lot) && foundation.BuildTicks>0 && built.Stock==paid.Stock &&
                        !built.Layout.Fits(site) && built.Layout.Structures.Any(b=>b.Id==foundation.Id &&
                            (b.X,b.Y,b.HalfX,b.HalfY)==(lot.X,lot.Y,site.HalfX,site.HalfY)),
                        map.Code+" moved, resized, overlapping or unpaid foundation");
                    Console.WriteLine($"PASS {map.Code} seat {seat}, {sea.Shores.Length} edges, inlet seam, island cover, dock snap, depot {lot} and 1 mm denial");
                }
            }
        }
    }
}
