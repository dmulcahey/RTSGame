#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        private sealed partial class CandidateGrid
        {
            internal int Resumed;
            partial void CheckResumedHint(int id,int observer)
            {
                if(hints[id%hints.Length].Slot!=observer || observer<=0)
                    throw new InvalidOperationException("Viewer hint was not restored.");
                ++Resumed;
            }
        }

        internal long KnowledgeUpdates(int seat) => sightings![seat]!.Updates;

        // Scheduled edits use the same rounded pose writers as Travel.
        // Check the committed masks against the uncached exact oracle.
        internal void KnowledgePose(int actor,int x,int y)
        {
            using var edit=new Scenario.Edit(this);
            if(actor==0)
            {
                foreach(var u in units)
                    if(u.Kind==Hull.Patrol) u.X+=x;
            }
            else
            {
                var u=Find(actor)!;
                u.X=x;
                u.Y=y;
            }
            PrepareKnowledge();
        }

        internal void CheckKnowledgeRows()
        {
            for(int seat=0;seat<SeatCount;seat++)
            for(int i=0;i<units.Count;i++)
            {
                var u=units[i];
                bool expected=(!layout.FreePlacement || BothReady || u.Seat==seat) && RidgeVisible(seat,u);
                bool masked=(KnownMembers(seat,i/PublicationWidth)&(1UL<<(i%PublicationWidth)))!=0;
                if(expected!=masked || expected!=KnowsActor(seat,u.Id))
                    throw new InvalidOperationException($"Disclosure disagreement at {Tick}, seat {seat}, actor {u.Id}.");
            }
        }

        // Drop every shared ray and origin. An unpublished same-tick edit
        // needs the same validation as the next command or clock boundary.
        internal int CheckUnpublished(bool scan=false,bool edit=false)
        {
            if(edit) ++Operation;
            var grid=dependencies.Knowledge!.Grid;
            grid.Sensors=!scan;
            InvalidateDerived();
            grid.Resumed=0;
            try { PrepareKnowledge(); }
            finally { grid.Sensors=true; }
            return grid.Resumed;
        }
    }

    public static partial class DuelChecks
    {
        private static void IndependentKnowledge()
        {
            var cfg=CapacityRules(("fog",1),("weatherTicks",0));
            Duel Setup()
            {
                var d=ScaleBattle(cfg);
                d.StageSensorReserve();
                d.PrepareKnowledge();
                d.Step();
                return d;
            }
            var game=Setup();
            var silent=Setup();
            var state=game.SaveState();
            var old=game.KnowledgeWork;
            for(int i=0;i<8;i++)
                for(int viewer=0;viewer<game.SeatCount;viewer++) SeatPacket(game.View(viewer));
            Require(game.KnowledgeWork==old && game.SaveState().SequenceEqual(state),
                "Diagnostics changed knowledge or history");
            game.Step(); silent.Step();
            var quiet=game.KnowledgeWork;
            Require(quiet==silent.KnowledgeWork && quiet.Full==old.Full && quiet.Tests==old.Tests &&
                game.SaveState().SequenceEqual(silent.SaveState()),
                $"Quiet visibility or subsequent work changed {old} -> {quiet} vs {silent.KnowledgeWork}");
            var west=game.View(0);
            var east=game.View(1);
            var held=west.Exploration!;
            var observer=west.Units.First(c=>c.Kind==Hull.Patrol && c.Seat==0);
            var map=west.Layout;
            const int step=RidgeExploration.Cell;
            int x=0,y=0;
            bool found=false;
            for(int j=0;j<RidgeExploration.Rows(map) && !found;j++)
            for(int i=0;i<RidgeExploration.Columns(map);i++)
            {
                x=RidgeLayout.OriginX-map.Margin+i*step+step/2;
                y=map.Bottom-j*step-step/2;
                if(held.Explored(x,y) || east.Exploration!.Explored(x,y) ||
                    !map.Contains(x,y) || !RidgeConvoy.Fits(map,Hull.Patrol,x,y)) continue;
                found=true;
                break;
            }
            Require(found,"No undiscovered exploration control");
            var checkpoint=game.CaptureKnowledge();
            game.KnowledgePose(observer.Id,x,y);
            var local=game.KnowledgeWork;
            game.CheckKnowledgeRows();
            Require(local.Full==quiet.Full && local.Local>quiet.Local && local.Tests>quiet.Tests &&
                local.Tests-quiet.Tests<game.ActorMembership.Field*game.SeatCount,
                $"Localized knowledge scanned the roster {quiet} -> {local}");
            game.KnowledgePose(observer.Id,observer.X,observer.Y);
            game.CheckKnowledgeRows();
            var after=game.View(0);
            Require(after.Exploration!.Explored(x,y) && !held.Explored(x,y) &&
                !game.View(1).Exploration!.Explored(x,y) && !RidgeVision.Current(after,x,y),
                "History was lost or leaked through a skipped publication");
            bool refused=false;
            try { held.CopyTo(1,map,new byte[RidgeExploration.Columns(map)*RidgeExploration.Rows(map)]); }
            catch(InvalidOperationException) { refused=true; }
            Require(refused,"Exploration on the wrong seat was accepted");
            var clone=Duel.RestoreState(game.SaveState(),game.Scale);
            clone.RestoreKnowledge(game.CaptureKnowledge());
            Require(after.Exploration.SameCoverage(clone.View(0).Exploration),"Checkpoint forgot explored land");
            clone.RestoreKnowledge(checkpoint);
            Require(held.SameCoverage(clone.View(0).Exploration) && !clone.View(0).Exploration!.Explored(x,y),
                "A seek retained future exploration");
            var beforeDense=game.KnowledgeWork;
            game.KnowledgePose(0,1,0);
            var dense=game.KnowledgeWork;
            game.CheckKnowledgeRows();
            Require(dense.Tests-beforeDense.Tests>local.Tests-quiet.Tests,"Dense movement control did not exercise more rows");
            // Disclose a building then withdraw without producing a lens.
            // A later seat switch must recover its last authorized timestamp.
            int gap=cfg.Sight(Hull.Heavy)/2;
            var lot=ScaleLot(game,Hull.Base,gap);
            int house=game.StageScaleActor(1,Hull.Base,(lot.X,lot.Y),hold:true);
            int eye=game.StageScaleActor(0,Hull.Heavy,lot.ToWorld(-lot.LocalHalfX-gap,0),hold:true);
            game.PrepareKnowledge();
            var active=game.Exploration(0)!;
            Require(game.KnowsActor(0,house),"Missing live building control");
            int seenAt=game.Tick;
            game.KnowledgePose(eye,observer.X,observer.Y);
            Require(!game.KnowsActor(0,house) && game.Exploration(0)!.Buildings.ToArray().Any(site=>
                site.Id==house && !site.Live && site.Tick==seenAt) &&
                active.Buildings.ToArray().Any(site=>site.Id==house && site.Live) &&
                !game.Exploration(1)!.Buildings.ToArray().Any(site=>site.Id==house),
                "A historical structure was lost, overwritten or shared with another seat");
            Console.WriteLine($"PASS knowledge work (visits, tests, full, local) start={old} quiet={quiet} local={local} dense={dense}");
        }

        internal static void SightingGapChecks()
        {
            IndependentKnowledge();
            var live=Duel.RidgeVolleyFixture(repair:true,scaled:true);
            var plain=Duel.RidgeVolleyFixture(repair:true,scaled:true);
            for(int seat=0;seat<live.SeatCount;seat++)
            {
                live.View(seat);
                plain.View(seat);
            }
            // An omitted volley may be the first disclosure of either
            // endpoint. Keep the private streams separate through two gaps.
            for(int gap=0;gap<2;gap++)
            {
                live.Step(); plain.Step();
                plain.CheckUnpublished(scan:true);
                int reused=live.CheckUnpublished();
                Require(gap==0 || reused>0,"No per-viewer observer survived a shared grid reset.");
            }
            Require(live.SaveState().SequenceEqual(plain.SaveState()),"Gap changed committed state.");
            for(int seat=0;seat<live.SeatCount;seat++)
            {
                var a=live.View(seat);
                var b=plain.View(seat);
                Require(a.Events.Length>0 && a.Events.SequenceEqual(b.Events) &&
                    SeatPacket(a).SequenceEqual(SeatPacket(b)) &&
                    a.Units.Zip(b.Units,(x,y)=>x.SameSighting(y)).All(x=>x),
                    $"Skipped volley differed from ordered sight for seat {seat}.");
            }

            // Make a scout visible as an ordinary point first. On concealment
            // a jammer invalidates the long scan without moving either end.
            var rules=CapacityRules(("fog",1),("weatherTicks",300),("nightSight",50),("highSight",50));
            var edge=CapacityGame(rules,false);
            CapacityStart(edge);
            edge.StageScaleDuel();
            edge.StageSensorReserve();
            edge.AtScreen(0,0,Hull.Scout,13500,0);
            int hidden=edge.AtScreen(0,1,Hull.Scout,rules.EdgeDepth,0);
            int jammer=edge.AtScreen(0,1,Hull.Scout,1000,3000);
            Order(edge,1,Maneuver.Signal,hidden,1);
            var before=Actor(edge,0,hidden);
            edge.CheckUnpublished(edit:true);
            Order(edge,1,Maneuver.Signal,hidden,0);
            Order(edge,1,Maneuver.Signal,jammer,1);
            Order(edge,1,Maneuver.Signal,jammer,0);
            var after=Actor(edge,0,hidden);
            Require(before.Sighting>0 && !before.SameSighting(after),
                "A stale observer bridged a jammed scan.");

            // Returning to the original owner must still break continuity
            // when both transfers occurred between publications.
            const int count=RidgeCapacity.Participants, owner=3, other=5;
            var game=MatchFixtures.Create(count,teamSize:count/2,sight:true);
            CommitRoster(game);
            int id=game.StageObservedTransfer(owner);
            var first=Actor(game,0,id);
            game.CheckUnpublished(edit:true);
            game.StageObservedTransfer(other,id);
            game.CheckUnpublished(edit:true);
            game.StageObservedTransfer(owner,id);
            Require(!first.SameSighting(Actor(game,0,id)),"Transferred contact retained its private history.");
            Console.WriteLine("PASS skipped sightings, private volleys, cold origins, jammed scanner and transfer");
        }
    }
}
