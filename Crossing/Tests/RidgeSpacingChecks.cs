#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A river can cross an easting more than once. Count the segment
        // through the actual deck, in either direction, at millimetre scale.
        private static bool CrossesDeck(RidgeMap map,int id,int x,int y,int tx,int ty)
        {
            int centre=map.SpanX(id);
            if(x==tx || Math.Min(x,tx)>centre || Math.Max(x,tx)<centre) return false;
            long run=tx-x;
            long offset=run*(y-map.SpanY(id))+(long)(ty-y)*(centre-x);
            return Math.Abs(offset)<=Math.Abs(run)*map.LaneClearance(id);
        }

        private static void SpacingChecks()
        {
            var pair=RidgeMap.Reference.WithCapacity(RidgeMap.Banks);
            string text=pair.Blueprint();
            Require(RidgeMap.TryBlueprint(text,out var decoded) && decoded.Capacity==RidgeMap.Banks &&
                decoded.UpstreamDeck.Equals(pair.UpstreamDeck) && decoded.Code==pair.Code &&
                decoded.SurveyStamp==pair.SurveyStamp,
                "Cold survey changed the upstream crossing");
            // The wire has no independent spacing choice. Reject both the
            // obsolete envelope and a forged current label on the same data.
            string[] fields=text.Split(',');
            string Field(int index,string value)
            {
                var edited=(string[])fields.Clone();
                edited[index]=value;
                return string.Join(",",edited);
            }
            int last=text.LastIndexOf(',');
            int stationField=RidgeMap.LandFields+1;
            string altered=fields[^1][..^1]+(fields[^1][^1]=='0' ? "1" : "0");
            Require(!RidgeMap.TryBlueprint(Field(0,(RidgeMap.Version-1).ToString()),out _) &&
                !RidgeMap.TryBlueprint(text.Insert(text.LastIndexOf(',',last-1),",0"),out _) &&
                !RidgeMap.TryBlueprint(Field(fields.Length-1,altered),out _) &&
                !RidgeMap.TryBlueprint(text+",1",out _) && !RidgeMap.TryBlueprint(text[..last],out _) &&
                !RidgeMap.TryBlueprint(Field(fields.Length-1,"0"),out _),"Invalid survey framing");
            foreach(string bad in new[]{"-7","7","+1","1,0","2147483647",""})
                Require(!RidgeMap.TryBlueprint(Field(stationField,bad),out _),
                    "Malformed station "+bad);

            var agreements=new HashSet<int>();
            var offsets=new HashSet<(int X,int Y)>();
            var lengths=new HashSet<int>();
            foreach(bool compact in new[]{false,true})
            foreach(int station in new[]{-RidgeMap.MaxStation,RidgeMap.MaxStation})
            {
                // A particular landform need not admit every station.
                // Require real openings at both extremes of both widths.
                var choice=compact ? BridgeSurvey(true) : RidgeMap.Reference;
                Require(choice.Resite(station,RidgeMap.Breaks,compact,out var map),
                    $"Unplayable station {station}, compact {compact}");
                var deck=map.UpstreamDeck;
                const int up=RidgeMap.Upstream;
                int x=map.SpanX(up),y=map.SpanY(up);
                Require((map.Width,map.Height)==RidgeMap.SurveyDimensions(compact) && map.MainY==SouthY-station &&
                    map.SurveyedDrainage(y) && deck.Y==y && deck.TY==y && deck.X<deck.TX &&
                    map.TidalSpans.ToArray().Count(s=>s.Equals(deck))==1 &&
                    map.BridgeAnchor(up,0)==(deck.X,y) && map.BridgeAnchor(up,1)==(deck.TX,y) &&
                    x==(deck.X+deck.TX)/2 && map.SpanHalfLength(up)*2==deck.TX-deck.X &&
                    !map.DryTidalSweep(deck.X,y,deck.TX,y,0,0) &&
                    map.SpanDeckHeight(up,x)==deck.Height(x,y) &&
                    agreements.Add(map.Agreement(RidgeConfig.Standard)) &&
                    RidgeMap.TryBlueprint(map.Blueprint(),out var copy) && copy.Code==map.Code &&
                    copy.Blueprint()==map.Blueprint() && copy.UpstreamDeck.Equals(deck),
                    $"Surveyed channel, station or readiness digest drifted on {map.Code}");
                offsets.Add((x-OriginX,y-map.MainY));
                lengths.Add(deck.TX-deck.X);
                var duel=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,survey:map);
                Require(duel.Apply(0,Ready) && duel.Apply(1,Ready),"Survey fixture readiness");
                for(int seat=0;seat<RidgeMap.Banks;seat++)
                {
                    var report=ShelterPacket(duel,seat);
                    var peer=report.Layout;
                    Require(peer.FreePlacement && RidgeHomestead.FoundingHQ(report,seat)!=null &&
                        peer.Code==map.Code && peer.UpstreamDeck.Equals(deck) &&
                        peer.SpanY(2)==map.SpanY(2) && !peer.Open(2),
                        "Seat lost a public crossing or inherited a field project");
                    var worker=report.Units.First(c=>c.Seat==seat && c.Kind==Hull.Worker);
                    foreach(int id in new[]{0,up})
                    {
                        var mouth=peer.BridgeAnchor(id,seat);
                        Require(SurveyRoute(peer,(worker.X,worker.Y),mouth,Hull.Worker)>0 &&
                            peer.Clear(mouth.X,mouth.Y,peer.SpanX(id),peer.SpanY(id)),
                            $"Seat {seat} cannot reach crossing {id} on {peer.Code}");
                    }
                }
                var closed=map.ForDeployment().WithPassages(0);
                var a=closed.Approach(0,0);
                var b=closed.Approach(0,1);
                Require(closed.Route(a.X,a.Y,b.X,b.Y)==null,"Closed bank still connected");
                // A private deck must have a pair of accessible work
                // faces, even though its physical permit is less strict.
                int work=WorkFace(map,2,z=>new[]{0,1}.All(bank=>
                {
                    var stand=RidgeBridgePermit.BridgeFace(closed,2,bank,z,z,Hull.Worker,0);
                    return RidgeConvoy.Fits(closed,Hull.Worker,stand.X,stand.Y);
                }));
                foreach(int id in new[]{0,up,2})
                {
                    var one=id==2 ? closed.WithGround(1<<id,id,work,0) : closed.WithPassages(1<<id);
                    var west=one.BridgeAnchor(id,0);
                    var east=one.BridgeAnchor(id,1);
                    int cy=one.SpanY(id),cx=one.SpanX(id);
                    int edge=LaneHalfWidth-Clearance;
                    Require(one.Fingerprint==map.Fingerprint && !closed.Clear(west.X,cy,east.X,cy) &&
                        one.RiverClear(west.X,cy-edge,east.X,cy-edge,Clearance,Clearance) &&
                        one.RiverClear(west.X,cy+edge,east.X,cy+edge,Clearance,Clearance) &&
                        one.Clear(cx-RidgeMap.BreakHalf,cy-edge,cx+RidgeMap.BreakHalf,cy-edge) &&
                        one.Clear(cx-RidgeMap.BreakHalf,cy+edge,cx+RidgeMap.BreakHalf,cy+edge) &&
                        one.Blocked(cx,cy-edge-1) && one.Blocked(cx,cy+edge+1),
                        $"Lane edges or breach geometry {one.Code} span {id}");
                    (int X,int Y) Stand(int bank)
                    {
                        var lip=one.BridgeAnchor(id,bank);
                        var site=RidgeBridgePermit.BridgeFace(closed,id,bank,cy,cy,Hull.Worker,0);
                        Require(site.Y==cy && RidgeConvoy.Fits(closed,Hull.Worker,site.X,site.Y) &&
                            one.Clear(lip.X,lip.Y,site.X,site.Y),
                            $"Engineer cannot reach {one.Code} span {id} bank {bank}");
                        return site;
                    }
                    // Do not infer connectivity between distant valleys
                    // from one valid landing. ServiceDetours separately
                    // demands a reroute with the original destination.
                    var p=Stand(0);
                    var goal=Stand(1);
                    var path=RidgeConvoy.Plan(one,Hull.Worker,p.X,p.Y,goal.X,goal.Y) ??
                        throw new InvalidOperationException($"No route via {one.Code} span {id}");
                    bool crossed=false;
                    foreach(var q in path)
                    {
                        Require(one.Clear(p.X,p.Y,q.X,q.Y),"A reroute clipped a wall");
                        crossed|=CrossesDeck(one,id,p.X,p.Y,q.X,q.Y);
                        p=q;
                    }
                    Require(crossed && p==goal,$"Wrong crossing or destination {one.Code} span {id}");
                }
            }
            Require(offsets.Count>1 && lengths.Count>1,"A fixed crossing replaced the surveyed channel");
            Console.WriteLine($"PASS both widths and station extremes, {offsets.Count} upstream positions, " +
                $"{lengths.Count} lengths, seat packets, exact lane edges and isolated spans");
        }
    }
}
