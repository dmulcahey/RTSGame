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
            double crossing=y+(ty-(double)y)*(centre-x)/(tx-x);
            return map.Open(id) && map.Deck(id).Contains(centre,crossing);
        }

        private static void SpacingChecks()
        {
            var pair=RidgeMap.Reference.WithCapacity(RidgeCapacity.PairedSeats);
            string text=pair.Blueprint();
            Require(RidgeMap.TryBlueprint(text,out var decoded) && decoded.Capacity==RidgeCapacity.PairedSeats &&
                decoded.PublicCount==pair.PublicCount && decoded.Spans.ToArray().SequenceEqual(pair.Spans.ToArray()) && decoded.Code==pair.Code &&
                decoded.SurveyStamp==pair.SurveyStamp,
                "Cold survey changed a crossing or field proposal");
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
            var widths=new List<(bool Compact,int Station,int PublicCount,int Participants)>();
            foreach(bool compact in new[]{false,true})
            foreach(int station in new[]{-RidgeMap.MaxStation,RidgeMap.MaxStation})
            {
                // A particular landform need not admit every station.
                // Require real openings at both extremes of both widths.
                bool Eligible(RidgeMap m)=>m.PublicCount>=2 &&
                    Enumerable.Range(0,m.PublicCount).Any(i=>m.SurveyedDrainage(m.SpanY(i))) &&
                    FieldSlot(m.ForDeployment(),i=>m.SpanNearY(i)==m.SpanFarY(i))>=0;
                var choice=PassageBoard(m=>m.Resite(station,RidgeMap.Breaks,compact,out var site) &&
                    Eligible(site),"two public approaches and a field site",compact,compact ? 119 : 68231);
                Require(choice.Resite(station,RidgeMap.Breaks,compact,out var map) && Eligible(map),
                    $"Unplayable station {station}, compact {compact}");
                int up=Enumerable.Range(0,map.PublicCount).OrderBy(map.SpanY)
                    .First(i=>map.SurveyedDrainage(map.SpanY(i)));
                int other=Enumerable.Range(0,map.PublicCount).First(i=>i!=up);
                var deck=map.Spans[up];
                int x=map.SpanX(up),y=map.SpanY(up);
                Require((map.Width,map.Height)==RidgeMap.SurveyDimensions(compact) && map.MainY==SouthY-station &&
                    map.SurveyedDrainage(y) && deck.Y+(deck.TY-deck.Y)/2==y && deck.X<deck.TX &&
                    map.TidalSpans.ToArray().Count(s=>s.Equals(deck))==1 &&
                    map.BridgeAnchor(up,0)==(deck.X,deck.Y) && map.BridgeAnchor(up,1)==(deck.TX,deck.TY) &&
                    x==deck.X+(deck.TX-deck.X)/2 && map.SpanHalfLength(up)==(deck.TX-deck.X)/2 &&
                    !map.DryTidalSweep(deck.X,deck.Y,deck.TX,deck.TY,0,0) &&
                    map.SpanDeckHeight(up,x)==deck.Height(x,(int)Math.Round(map.SpanYAt(up,x))) &&
                    agreements.Add(map.Agreement(RidgeConfig.Standard)) &&
                    RidgeMap.TryBlueprint(map.Blueprint(),out var copy) && copy.Code==map.Code &&
                    copy.Blueprint()==map.Blueprint() && copy.Spans[up].Equals(deck),
                    $"Surveyed channel, station or readiness digest drifted on {map.Code}");
                offsets.Add((x-OriginX,y-map.MainY));
                lengths.Add(deck.TX-deck.X);
                var closed=map.ForDeployment().WithPassages(default);
                int field=FieldSlot(closed,i=>closed.SpanNearY(i)==closed.SpanFarY(i) &&
                    new[]{0,1}.All(end=>
                    {
                        var stand=CrewStand(closed,i,end);
                        return RidgeConvoy.Fits(closed,Hull.Worker,stand.X,stand.Y);
                    }));
                Require(field>=0,"A field proposal needs two accessible work faces");
                var duel=CrossingMatch(map,RidgeConfig.Standard);
                for(int seat=0;seat<duel.SeatCount;seat++)
                {
                    var report=ShelterPacket(duel,seat);
                    var peer=report.Layout;
                    Require(peer.FreePlacement && RidgeHomestead.FoundingHQ(report,seat)!=null &&
                        peer.Code==map.Code && peer.PublicCount==map.PublicCount &&
                        peer.Spans[up].Equals(deck) && peer.Spans[other].Equals(map.Spans[other]) &&
                        peer.Spans[field].Equals(map.Spans[field]) && !peer.Open(field),
                        "Seat lost a public crossing or inherited a field project");
                    var worker=report.Units.First(c=>c.Seat==seat && c.Kind==Hull.Worker);
                    foreach(int id in new[]{other,up})
                    {
                        int end=RidgeBridgePermit.EndOf(peer,id,worker.X,worker.Y);
                        var mouth=peer.BridgeAnchor(id,end);
                        Require(SurveyRoute(peer,(worker.X,worker.Y),mouth,Hull.Worker)>0 &&
                            peer.Clear(mouth.X,mouth.Y,peer.SpanX(id),peer.SpanY(id)),
                            $"Seat {seat} cannot reach crossing {id} on {peer.Code}");
                    }
                }
                var a=closed.Approach(other,0);
                var b=closed.Approach(other,1);
                Require(closed.Route(a.X,a.Y,b.X,b.Y)==null,"The isolated river remains connected after all breaches");
                foreach(int id in new[]{other,up,field})
                {
                    var one=id==field ? closed.WithGround(PassageSet.Only(id),id,closed.SpanNearY(id),closed.ClearedMask) :
                        closed.WithPassages(PassageSet.Only(id));
                    var west=one.BridgeAnchor(id,0);
                    var east=one.BridgeAnchor(id,1);
                    int cy=one.SpanY(id),cx=one.SpanX(id);
                    Require(one.Fingerprint==map.Fingerprint && !closed.Clear(west.X,west.Y,east.X,east.Y) &&
                        one.Clear(west.X,west.Y,east.X,east.Y),$"Breach or restoration on {one.Code} span {id}");
                    if(west.Y==east.Y)
                    {
                        int edge=one.LaneClearance(id)-Clearance;
                        int gap=one.GapHalf(id);
                        Require(one.RiverClear(west.X,cy-edge,east.X,cy-edge,Clearance,Clearance) &&
                            one.RiverClear(west.X,cy+edge,east.X,cy+edge,Clearance,Clearance) &&
                            one.Clear(cx-gap,cy-edge,cx+gap,cy-edge) &&
                            one.Clear(cx-gap,cy+edge,cx+gap,cy+edge) &&
                            one.Blocked(cx,cy-edge-1) && one.Blocked(cx,cy+edge+1),
                            $"Lane edges or breach geometry {one.Code} span {id}");
                    }
                    else
                    {
                        var plate=one.Deck(id);
                        double y0=one.SpanYAt(id,cx),edge=plate.HalfWidth/plate.Cos;
                        foreach(int sign in new[]{-1,1})
                            Require(plate.Contains(cx,y0+sign*(edge-.5)) && !plate.Contains(cx,y0+sign*(edge+.5)),
                                "A skew deck lost its projected edge");
                    }
                    (int X,int Y) Stand(int end)
                    {
                        var lip=one.BridgeAnchor(id,end);
                        var site=CrewStand(one,id,end);
                        Require(RidgeConvoy.Fits(closed,Hull.Worker,site.X,site.Y) &&
                            one.Clear(lip.X,lip.Y,site.X,site.Y),
                            $"Engineer cannot reach {one.Code} span {id} end {end}");
                        return site;
                    }
                    var p=Stand(0);
                    var goal=Stand(1);
                    var path=RidgeConvoy.Plan(one,Hull.Worker,p.X,p.Y,goal.X,goal.Y) ??
                        throw new InvalidOperationException($"No route via {one.Code} span {id}");
                    Require(Duel.CrossesDeck(one,id,p.X,p.Y,path),"A path failed to cross both breach lips");
                    bool crossed=false;
                    foreach(var q in path)
                    {
                        Require(one.Clear(p.X,p.Y,q.X,q.Y),"A reroute clipped a wall");
                        crossed|=CrossesDeck(one,id,p.X,p.Y,q.X,q.Y);
                        p=q;
                    }
                    Require(crossed && p==goal,$"Wrong crossing or destination {one.Code} span {id}");
                }
                widths.Add((compact,station,map.PublicCount,duel.SeatCount));
            }
            Require(offsets.Count>1 && lengths.Count>1,"A fixed crossing replaced the surveyed channel");
            foreach(var width in widths.GroupBy(row=>row.Compact))
                Scenario.ObserveOutcome(width.Key ? "SpacingChecks/occupied-compact" : "SpacingChecks/occupied-wide",new {
                    Compact=width.Key, Stations=width.Select(r=>r.Station).ToArray(),
                    PublicCounts=width.Select(r=>r.PublicCount).ToArray(),
                    Participants=width.Select(r=>r.Participants).ToArray(),
                    UpstreamPositions=offsets.Count, DeckLengths=lengths.Count });
            Console.WriteLine($"PASS both widths and station extremes, {offsets.Count} upstream positions, " +
                $"{lengths.Count} lengths, seat packets, exact lane edges and isolated spans");
        }
    }
}
