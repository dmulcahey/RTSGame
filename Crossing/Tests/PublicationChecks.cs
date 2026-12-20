#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Two starting workers, continuous fog and no fixture inputs. Shorten
        // travel, sight and the work quote, hold daylight and omit guards.
        private static void PublicationChecks()
        {
            foreach(bool compact in new[]{false,true})
            {
                var survey=RidgeMap.Generate(ProjectSeed,compact).WithFrontier(true,true).WithCoast().WithBights();
                Require(survey.BoardVersion==13 && survey.Code==(compact?"83A0B02B":"58C578EC"),
                    $"Unexpected v13 survey {survey.Code}");
                // The inner faces of these estuary woods have a dry approach
                // and a retreat beyond sight on both banks of the fixed roll.
                for(int bank=0;bank<RidgeMap.Players;bank++)
                    ClearingPublication(survey,bank,compact?22:21);
            }
        }

        private static void ClearingPublication(RidgeMap survey,int bank,int index)
        {
            int seat=1-bank, id=RidgeFeature.Grove(bank,index);
            var g=RidgeFeature.Woodlot(survey,id);
            (int X,int Y) Outside(int distance)=>(g.X+(bank==0?1:-1)*(g.Width+distance),g.Y);
            var edge=Outside(RidgeSite.Access);
            var near=Outside(5500);
            var far=Outside(20000);
            var cfg=CapacityRules(("fellTicks",6),("weatherTicks",0),("speedPercent",200),
                ("Worker.speedMm",1500),("startingWorkers",1),("startingGuards",0),("sightPercent",70));
            var d=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,survey);
            using var record=Scenario.Record(d,120,30,watch:true,seed:ProjectSeed);
            CapacityStart(d);
            int hand=Own(d,bank,Hull.Worker).Id, observer=Own(d,seat,Hull.Worker).Id;
            var label=$"{survey.Code} bank {bank} grove {id} worker {hand} observer {observer}";
            var stops=new List<(string Name,int Tick,int Applied,bool Cut,byte[] Owner,byte[] Rival,string Hash)>();
            void Ground(DuelView view,bool seen,bool open,string at)
            {
                Require(view.Layout.Code==survey.Code && view.Features[id].Seen==seen &&
                    view.Features[id].Health==(open?0:cfg.TreeHealth) &&
                    view.Layout.ClearedMask==(open?1UL<<id:0) && view.Layout.Blocked(g.X,g.Y)!=open,
                    $"Grove publication {label} at {at}, tick {view.Tick}");
            }
            void Stop(string name,bool contact,bool cut)
            {
                var owner=SeatPacket(d.View(bank),out var own);
                var rival=SeatPacket(d.View(seat),out var other);
                Ground(own,true,cut,name);
                Ground(other,contact,contact && cut,name);
                Require(other.Config.Fog && other.Units.Any(u=>u.Id==hand)==contact &&
                    own.Units.Any(u=>u.Id==hand && At(u,edge)),$"Worker contact {label} at {name}");
                stops.Add((name,d.Tick,record.InputCount,cut,owner,rival,ScenarioFiles.Hash(d.SaveState())));
            }
            void Arrive((int X,int Y) point)
            {
                Until(d,200*Duel.Rate,()=>d.Tick%15==0 && At(Actor(d,seat,observer),point) &&
                    At(Actor(d,bank,hand),edge),$"Missing worker rendezvous {label} at {point}");
            }
            March(d,bank,hand,edge);
            March(d,seat,observer,near);
            Arrive(near);
            Stop("contact",true,false);
            March(d,seat,observer,far);
            Arrive(far);
            Stop("lost",false,false);

            // Fork the same hidden position. Only one worker gets ClearSite.
            var quiet=Duel.RestoreState(d.SaveState(),d.Scale);
            void Hidden(string name,bool cut)
            {
                Stop(name,false,cut);
                Advance(quiet,d.Tick-quiet.Tick);
                Require(!ShelterPacket(quiet,bank).Layout.Cleared(id) &&
                    SeatPacket(quiet.View(seat)).SequenceEqual(stops[^1].Rival),
                    $"Hidden cut leaked {label} at {name}");
            }
            Order(d,bank,Maneuver.ClearSite,hand,id);
            Hidden("ordered",false);
            Advance(d,cfg.FellTicks-1);
            var worker=ShelterPacket(d,bank).Units.Single(u=>u.Id==hand);
            Require(worker.State==Work.Fell && worker.AimSite==id && worker.WorkTicks==1,
                $"Missing last tick of work {label}");
            Hidden("cutting",false);
            d.Step();
            Hidden("stale",true);

            // Restore while the terrain reports disagree. Return by the same
            // legal march on both timelines and compare the authoritative end.
            var checkpoint=d.SaveState();
            var copy=Duel.RestoreState(checkpoint,d.Scale);
            Require(checkpoint.SequenceEqual(copy.SaveState()) &&
                SeatPacket(copy.View(seat)).SequenceEqual(stops[^1].Rival) &&
                SeatPacket(copy.View(bank)).SequenceEqual(stops[^1].Owner),$"Stale restore {label}");
            March(d,seat,observer,near);
            March(copy,seat,observer,near);
            Arrive(near);
            Advance(copy,d.Tick-copy.Tick);
            Stop("revealed",true,true);
            Require(copy.SaveState().SequenceEqual(d.SaveState()),$"Restored reveal diverged {label}");

            var bytes=record.Capture().Encode();
            var history=RecordedMatch.Decode(bytes,d.Scale,cfg);
            Require(!history.Staged && history.WorldScale && history.Seed==ProjectSeed &&
                history.FinalFingerprint==stops[^1].Hash,$"Played history {label}");
            history.Verify();
            var watch=new RidgeWatch(history);
            // Seek backwards through the reveal and both sides of the order.
            // Cutting through All must not replace either bank's private view.
            foreach(var stop in stops.AsEnumerable().Reverse())
            {
                watch.Seek(stop.Tick,stop.Applied);
                var all=watch.Display(RidgeWatch.All);
                Ground(all,true,stop.Cut,stop.Name);
                Require(watch.Tick==stop.Tick && watch.Applied==stop.Applied && all.PublicAudience &&
                    all.Units.Any(u=>u.Id==hand) &&
                    SeatPacket(watch.Display(seat)).SequenceEqual(stop.Rival) &&
                    SeatPacket(watch.Display(bank)).SequenceEqual(stop.Owner) &&
                    SeatPacket(watch.Observe(seat)).SequenceEqual(stop.Rival) &&
                    SeatPacket(watch.Display(seat)).SequenceEqual(stop.Rival) &&
                    ScenarioFiles.Hash(history.Fork(stop.Tick,stop.Applied).SaveState())==stop.Hash,
                    $"Watch cut {label} at {stop.Name} tick {stop.Tick}/{stop.Applied}");
            }
            string cursors=string.Join(" ",stops.Select(s=>$"{s.Name}={s.Tick}/{s.Applied}"));
            Console.WriteLine($"PASS v13 {label} unstaged {cursors} archive {ScenarioFiles.Hash(bytes)}");
        }
    }
}
