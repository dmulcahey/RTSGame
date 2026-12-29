#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // Stage positions only. Movement, extraction and disclosure use normal fog.
    public static partial class DuelChecks
    {
        internal static void HiddenOre()
        {
            for(int seat=0;seat<2;seat++)
            {
                var quiet=DeployedMatch();
                var raid=DeployedMatch();
                int other=1-seat;
                var start=raid.View(seat);
                var map=start.Layout;
                // A hidden seam can have a pickup in HQ sight. Gather may
                // assign a different lane from the worker's initial position.
                bool BlindReserve(int i)
                {
                    var site=map.Site(i);
                    if(site.Seat!=start.BankOf(seat) || site.Type==0 || RidgeLayout.IsRare(site.Type) ||
                        map.CoastNode(i) || !map.Active(start.Config,i) || start.KnownSeam(i)) return false;
                    int open=0;
                    for(int slot=0;slot<RidgeLayout.SlotCount;slot++)
                    {
                        var p=map.PickupAt(i,slot);
                        if(RidgeVision.Current(start,p.X,p.Y)) return false;
                        if(!map.Blocked(p.X,p.Y)) open++;
                    }
                    return open>=2;
                }
                int node=Enumerable.Range(0,map.DrySites).Where(BlindReserve).DefaultIfEmpty(-1).First();
                Require(start.Config.Fog && node>=0,$"Seat {seat} needs an unseen alloy reserve and pickup lanes");
                var lanes=Enumerable.Range(0,RidgeLayout.SlotCount).Select(slot=>map.PickupAt(node,slot))
                    .Where(p=>!map.Blocked(p.X,p.Y)).ToArray();
                var pick=lanes.First();
                int raider=Own(raid,other,Hull.Worker).Id;
                int before=map.Deposit(start.Config,node,start.SeatCount);
                int home=RidgeLayout.HomeNode(start.HomePad);
                var seam=map.Site(node);
                Require(!start.KnownSeam(node) && start.SurveyTick(node)==-1 && start.Remaining[node]==-1 &&
                    start.TryProspect(node,out var area) &&
                    Math.Abs(area.X-seam.X)<=DuelView.ProspectHalfWidth &&
                    Math.Abs(area.Y-seam.Y)<=DuelView.ProspectHalfWidth && area!=(seam.X,seam.Y) &&
                    start.KnownSeam(home) && !start.TryProspect(home,out _) &&
                    !start.TryProspect(-1,out _) && !start.TryProspect(map.SiteTotal,out _),
                    "Undiscovered reserve exposed its seam, or home and region disclosure failed");
                int scout=Own(raid,seat,Hull.Patrol).Id;
                var origin=map.PickupAt(home,RidgeLayout.SlotCount/2);
                (int X,int Y) Ground(int x,int y,int radius,bool sight)
                {
                    for(int d=radius;d<=radius+start.Config.CloseDetect*2;d+=RidgeLayout.Clearance)
                    for(int cross=-d;cross<=d;cross+=RidgeLayout.Clearance)
                    foreach(var p in new[]{(x+d,y+cross),(x-d,y+cross),(x+cross,y+d),(x+cross,y-d)})
                        if(!map.Blocked(p.Item1,p.Item2) && (!sight || map.FireLine(p.Item1,p.Item2,x,y)))
                            return p;
                    throw new InvalidOperationException($"No open staging ground for {seat} near {x},{y} at {radius} mm");
                }
                var away=Ground(origin.X,origin.Y,0,false);
                int surveyed=-1;
                void Hidden(DuelView view)
                {
                    Require(!view.Observed(node) && !view.Units.Any(c=>c.Id==raider),
                        $"Seat {seat} saw reserve {node} or raider {raider} before scouting at tick {view.Tick}");
                    Require(view.KnownSeam(node)==(surveyed>=0) && view.SurveyTick(node)==surveyed &&
                        view.Remaining[node]==(surveyed<0 ? -1 : before),"Hidden reserve disclosed live stock or lost its date");
                }
                // The two worlds receive the same lawful sighting. Only
                // one is mined later. Reporting has no effect on discovery.
                var sample=lanes.Last();
                var size=map.Scale.DryOre(seam.Type);
                int reach=start.Config.CloseDetect+Math.Max(size.HalfX,size.HalfY);
                var edge=Ground(seam.X,seam.Y,reach+1,true);
                Require(start.SeamSurveyRange(node)==reach,"Changed close survey scale");
                foreach(var d in new[]{quiet,raid})
                {
                    Hidden(d.View(seat));
                    d.SetObserverFixture(scout,edge);
                    d.Step();
                }
                SeatPacket(quiet.View(seat),out var discovered);
                Require(discovered.KnownSeam(node) && !discovered.Observed(node) &&
                    discovered.SurveyTick(node)==-1 && discovered.Remaining[node]==-1,
                    "Distant scouting should discover the seam without a reserve reading");
                foreach(var d in new[]{quiet,raid})
                {
                    d.SetObserverFixture(scout,sample);
                    d.Step();
                }
                var found=quiet.View(seat);
                surveyed=quiet.Tick;
                Require(found.KnownSeam(node) && found.Observed(node) && found.Remaining[node]==before &&
                    found.SurveyTick(node)==surveyed,"Discovery failed to date the visible reserve");
                foreach(var d in new[]{quiet,raid})
                {
                    d.SetObserverFixture(scout,away);
                    d.SetObserverFixture(raider,pick);
                    Hidden(d.View(seat));
                    var thief=d.View(other);
                    Require(thief.Observed(node) && thief.Remaining[node]==before,"Raider needs sight of a full reserve");
                }
                Order(raid,other,Maneuver.Gather,raider,node);
                Until(raid,30*Duel.Rate,()=>
                {
                    Hidden(raid.View(seat));
                    return Actor(raid,other,raider).Cargo>0;
                },"Raid did not extract");
                Advance(quiet,raid.Tick-quiet.Tick);
                int stolen=Actor(raid,other,raider).Cargo;
                var actual=raid.View(other);
                Require(stolen>0 && actual.Observed(node) && actual.Remaining[node]==before-stolen,"No real difference in ore");
                var control=SeatPacket(quiet.View(seat),out var a);
                var taken=SeatPacket(raid.View(seat),out var b);
                Hidden(a);
                Hidden(b);
                Require(control.SequenceEqual(taken),"Opponent extraction disclosed outside sight on the observer's bank");
                b.SurveyTicks[node]=raid.Tick+1;
                RejectRecording(()=>SeatPacket(b),"future stock date");
                b.SurveyTicks[node]=-1;
                RejectRecording(()=>SeatPacket(b),"undated hidden stock");
                var copy=raid.CaptureCheckpoint().Restore();
                Hidden(copy.View(seat));
                using(var journal=Scenario.Record(copy,1,1))
                {
                    int tick=copy.Tick;
                    copy.Step();
                    var bytes=journal.Capture().Encode();
                    RejectRecording(()=>RecordedMatch.Decode(bytes),"development ore fixture as player match");
                    var movie=RecordedMatch.Read(bytes);
                    var cursor=movie.Open(copy.Tick);
                    Hidden(cursor.Game.View(seat));
                    cursor.Seek(tick);
                    Hidden(cursor.Game.View(seat));
                    cursor.Seek(copy.Tick);
                    Require(cursor.Game.SaveState().SequenceEqual(copy.SaveState()),"Survey diverged after a seek");
                }
                foreach(var d in new[]{quiet,raid})
                {
                    d.SetObserverFixture(scout,sample);
                    d.Step();
                    SeatPacket(d.View(seat),out var seen);
                    Require(seen.KnownSeam(node) && seen.Observed(node) && seen.SurveyTick(node)==d.Tick &&
                        seen.SurveyTick(node)>surveyed && seen.Units.Any(c=>c.Id==raider) &&
                        seen.Remaining[node]==(d==quiet ? before : before-stolen),"Scouting failed to reveal the extraction");
                }
            }
            Console.WriteLine("PASS both banks: area, discovery, hidden theft, dated survey, restore, seek and legal rescout");
            ResourceOrderParity();
        }
    }
}
