#nullable enable
using System;
using System.Collections.Generic;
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

        // Use the candidate controls' offset-slice owner. Route 64-bit
        // membership separately so a bad sighting block cannot fail earlier
        // in the actor directory or sensor grid and satisfy this check.
        internal sealed class SightAllocator : IActorAllocator
        {
            internal readonly GridAllocator Store=new();
            internal int Origins,Journal,Contacts,Masks;
            internal bool ShortMask;
            public IActorList<T> AllocateList<T>(int capacity) where T:unmanaged =>
                new WorkRows<T>(Allocate<T>(capacity));
            public IActorColumn<T> Allocate<T>(int length,bool bits=false) where T:unmanaged
            {
                if(typeof(T)==typeof(EyeState)) Origins++;
                if(typeof(T)==typeof(SightChange)) Journal++;
                if(typeof(T)==typeof(Disclosure)) Contacts++;
                if(bits && typeof(T)==typeof(ulong))
                {
                    Masks++;
                    if(ShortMask) { ShortMask=false; --length; }
                    return Store.Allocate<T>(length);
                }
                return Store.Allocate<T>(length,bits);
            }
        }

        // Stage only restored, unrecorded copies on the two sides of the
        // light boundary. Keep poses, serials and all other inputs fixed.
        internal void CheckNightBoundary()
        {
            int night=2*Config.WeatherTicks;
            if(Recording!=null || night<=Tick || RidgeTactics.Light(Config,night-1)==RidgeTactics.Light(Config,night))
                throw new InvalidOperationException("Missing night transition control");
            Tick=night-1;
            PrepareKnowledge();
            CheckKnowledgeRows();
            long before=KnowledgeWork.Full;
            Tick=night;
            PrepareKnowledge();
            CheckKnowledgeRows();
            if(KnowledgeWork.Full!=before+SeatCount)
                throw new InvalidOperationException("Timed optics survived the night boundary");
        }

        internal ulong SightGeneration(int actor) => Find(actor)!.Generation;

        // Mutate only the route, within one tick. No command, motion,
        // other posture change or forced cache reset may mask a stale row.
        internal void CheckRouteDisclosure(int detector,int target)
        {
            var scout=Find(detector)!;
            var hidden=Find(target)!;
            int tick=Tick;
            if(!Stationary(scout) || !Concealed(hidden) || Jammer(scout)!=0)
                throw new InvalidOperationException("Missing stationary scout control");
            void Expect(bool visible)
            {
                PrepareKnowledge();
                CheckKnowledgeRows();
                if(Tick!=tick || KnowsActor(scout.Seat,target)!=visible)
                    throw new InvalidOperationException("Stale route disclosure");
            }

            Expect(true);
            var first=KnownSighting(scout.Seat,target);
            var plan=new Stack<(int X,int Y)>();
            var point=(scout.MapX,scout.MapY);
            plan.Push(point);
            scout.SetPath(plan);
            Expect(false);
            var retained=scout.Path!;
            plan.Clear();
            if(retained.Count!=1) throw new InvalidOperationException("Route retained the planner's writable stack");
            Expect(false);
            retained.Clear();
            Expect(true);
            if(KnownSighting(scout.Seat,target)==first)
                throw new InvalidOperationException("Disclosure crossed a missed scan");

            retained.Push(point);
            Expect(false);
            retained.Push(point);
            retained.Pop();
            Expect(false);
            retained.Pop();
            Expect(true);
            retained.Push(point);
            Expect(false);
            hidden.SetPath(new());
            hidden.Path!.Push((hidden.MapX,hidden.MapY));
            Expect(true);
            hidden.SetPath(null);
            Expect(false);
            scout.SetPath(new());
            Expect(true);
        }

        internal long KnowledgeUpdates(int seat) => sightings![seat]!.Updates;

        internal (long Visits,long Tests,long Rays) CheckDenseSight(int target,int x,bool independent,bool warmed=false,bool mixed=false)
        {
            var index=dependencies.Knowledge!;
            index.IndependentPoints=independent;
            var before=KnowledgeWork;
            var initial=index.Publication.Totals;
            var counters=candidates??=new CandidateGrid();
            using var edit=new Scenario.Edit(this);
            foreach(var actor in units)
                if(actor.Kind==Hull.Patrol && (!mixed || actor.Seat<2 || actor.Id==target))
                    actor.X=actor.Id==target ? x : actor.X+1;
            int rays;
            counters.Probes=0;
            try { PrepareKnowledge(); rays=counters.Probes; }
            finally { counters.Probes=-1; }
            var after=KnowledgeWork;
            var done=index.Publication.Totals;
            if(warmed && done.HintRows==initial.HintRows)
                throw new InvalidOperationException("Continuing dense sight discarded all live witness hints.");
            long searches=done.Probes+done.HintTests-initial.Probes-initial.HintTests;
            Console.WriteLine($"Dense sight independent={independent} observer probes={searches} exact tests={rays}");
            if(index.SharedPoints==independent || after.Full!=before.Full || after.Local-before.Local!=SeatCount)
                throw new InvalidOperationException("Dense movement did not exercise the selected local path.");
            CheckKnowledgeRows();
            return (after.Visits-before.Visits,after.Tests-before.Tests,rays);
        }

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
        private static void KnowledgeHandoff(Duel source)
        {
            var state=source.SaveState();
            var bound=Duel.RestoreState(state,source.Scale);
            var reference=Duel.RestoreState(state,source.Scale);
            var held=bound.View(0);
            var packet=SeatPacket(held);
            var checkpoint=bound.CaptureKnowledge();
            var observer=held.Units.First(c=>c.Seat==0 && c.Kind==Hull.Patrol);
            var prior=bound.KnowledgeWork;
            var allocator=new Duel.SightAllocator();
            using(bound.OwnActorColumns(allocator))
            {
                allocator.ShortMask=true;
                try
                {
                    bound.PrepareKnowledge();
                    throw new InvalidOperationException("Accepted short sighting membership");
                }
                catch(InvalidOperationException error) when(error.Message=="Incomplete phase column.") { }
                Require(!allocator.ShortMask,"Wrong block rejected");
                bound.PrepareKnowledge();
                int issued=allocator.Store.Issued;
                bound.PrepareKnowledge();
                Require(allocator.Store.Issued==issued && bound.KnowledgeWork==prior &&
                    allocator.Masks>bound.SeatCount && allocator.Origins>0 && allocator.Contacts>0 &&
                    packet.SequenceEqual(SeatPacket(bound.View(0))),"Handoff lost or rebuilt warm knowledge");
                bound.CheckKnowledgeRows();
                bound.RestoreKnowledge(checkpoint);
                bound.CheckKnowledgeRows();
                Require(packet.SequenceEqual(SeatPacket(bound.View(0))),"Restoring resident knowledge lost the disclosure");
                foreach(var copy in new[]{bound,reference})
                {
                    copy.KnowledgePose(observer.Id,observer.X+1,observer.Y);
                    copy.CheckKnowledgeRows();
                    copy.CheckNightBoundary();
                }
                Require(allocator.Journal>0 && bound.SaveState().SequenceEqual(reference.SaveState()),
                    "Missing resident journal or changed authority");
                for(int seat=0;seat<bound.SeatCount;seat++)
                {
                    var a=bound.View(seat);
                    var b=reference.View(seat);
                    Require(SeatPacket(a).SequenceEqual(SeatPacket(b)) && a.Exploration!.SameCoverage(b.Exploration),
                        "Storage changed sighting or exploration");
                }
            }
            Require(allocator.Store.Live==0 && packet.SequenceEqual(SeatPacket(held)),
                "A phase column leaked or a frozen report retained borrowed storage");
        }

        private static void RecycledKnowledge(Duel source)
        {
            // Use a real earlier cue. Only an explicit fixture can replace
            // the same ID while leaving all saved actor fields unchanged.
            var game=Duel.RestoreState(source.SaveState(),source.Scale);
            using var journal=game.Record(2,1);
            game.Step();
            var held=game.View(0);
            var old=held.Units.First(u=>u.Seat!=0 && u.Kind==Hull.Patrol &&
                held.Events.Any(e=>e.Target==u.Id && u.InSighting(e)));
            var cue=held.Events.First(e=>e.Target==old.Id && old.InSighting(e));
            var original=game.CaptureKnowledge();
            game.StageObservedTransfer(old.Seat,old.Id);
            var fresh=Actor(game,0,old.Id);
            Require(old.Sighting>0 && fresh.Sighting>old.Sighting && !fresh.SameSighting(old) &&
                !fresh.InSighting(cue) && old.InSighting(cue),"A replacement inherited its predecessor's hit");
            game.RestoreKnowledge(original);
            Require(fresh.SameSighting(Actor(game,0,old.Id)),
                "Same-world restore revived a retired actor");

            // Seek back into a separately allocated world. The issued
            // generations differ, yet this is the very same confirmed cut.
            var state=game.SaveState();
            var saved=game.CaptureKnowledge();
            var seek=Duel.RestoreState(state,game.Scale);
            Require(seek.SightGeneration(old.Id)!=game.SightGeneration(old.Id),
                "The restore control reused its original attachment number");
            seek.RestoreKnowledge(saved);
            seek.CheckKnowledgeRows();
            var restored=Actor(seek,0,old.Id);
            Require(restored.SameSighting(fresh) && !restored.InSighting(cue) &&
                state.SequenceEqual(seek.SaveState()) && SeatPacket(game.View(0)).SequenceEqual(SeatPacket(seek.View(0))),
                "A seek changed an uninterrupted disclosure or canonical state");
            seek.StageObservedTransfer(old.Seat,old.Id);
            Require(!restored.SameSighting(Actor(seek,0,old.Id)),
                "The reattached identity was not fenced against another reuse");

            int first=journal.InputCount;
            game.StageObservedTransfer(old.Seat,old.Id);
            var again=Actor(game,0,old.Id);
            int second=journal.InputCount;
            Require(second==first+1 && state.SequenceEqual(game.SaveState()) &&
                !fresh.SameSighting(again) && !again.InSighting(cue),
                "An identical replacement was coalesced or inherited an earlier hit");
            using(new Scenario.Edit(game)) { }
            Require(journal.InputCount==second && again.SameSighting(Actor(game,0,old.Id)),
                "An unchanged fixture issued a replacement");
            game.KnowledgePose(old.Id,again.X+1,again.Y);
            var moved=Actor(game,0,old.Id);
            Require(journal.InputCount==second+1 && moved.SameSighting(again) && moved.X==again.X+1,
                "Editing a continuing actor severed its sighting");

            var file=journal.Capture().Encode();
            var history=RecordedMatch.Read(file);
            history.Verify();
            var reader=history.Open(history.StartTick,0);
            void Expect(int applied,Contact expected)
            {
                reader.Advance(game.Tick,applied);
                var replayed=Actor(reader.Game,0,old.Id);
                Require(expected.SameSighting(replayed) && expected.X==replayed.X &&
                    expected.InSighting(cue)==replayed.InSighting(cue),
                    $"Recorded fixture changed sighting or cue eligibility at operation {applied}");
            }
            Expect(first-1,old);
            Expect(first,fresh);
            Expect(second,again);
            Expect(second+1,moved);
            Require(reader.Game.SaveState().SequenceEqual(game.SaveState()) &&
                history.Encode().SequenceEqual(file),"Fixture replay changed canonical state or bytes");
            reader.Seek(game.Tick,first);
            Expect(first,fresh);
            Expect(second,again);
            var broken=history.Input(second-1);
            broken.FixtureIds(out int length);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(broken.Data.AsSpan(length),int.MaxValue);
            RejectRecording(history.Verify,"replacement absent from the fixture");
            Console.WriteLine("PASS recorded identical replacement, adjacent edit, cue fence and rewind");
        }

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

        private static void DenseKnowledge()
        {
            CheckDenseKnowledge(false);
            CheckDenseKnowledge(true);
        }

        private static void CheckDenseKnowledge(bool partial)
        {
            // Seat 1 may borrow seat 0. The reverse is deliberately absent.
            (Duel Game,int Target) Setup()
            {
                var people=MatchFixtures.People(RidgeCapacity.Participants,teamSize:2);
                var p=people[1];
                people[1]=new RidgeParticipant(p.Id,p.Team,p.Faction,p.Controller,p.Bank,sight:1<<0);
                var game=MatchFixtures.Open(new RidgeRoster(people));
                CommitRoster(game);
                game.StageSensorReserve();
                game.StageRosterGun(0,0);
                int gap=game.Scale.Gap(Hull.Patrol,Hull.Patrol);
                int target=game.StageRosterGun(2,gap);
                // A cluster outside maximum sight can still occupy a cell
                // in the rectangular sensor query. The oracle checks misses.
                int edge=RidgeTactics.MaximumSight(game.Config,game.Config.Sight(Hull.Patrol));
                for(int seat=3;seat<game.SeatCount;seat++)
                    game.StageRosterGun(seat,-edge-(seat-2)*gap);
                game.PrepareKnowledge();
                game.CheckKnowledgeRows();
                return (game,target);
            }
            var (live,target)=Setup();
            var (reference,other)=Setup();
            var prior=live.KnownSighting(1,target);
            var allocator=new Duel.SightAllocator();
            using(live.OwnActorColumns(allocator))
            {
                int centre=RidgeLayout.OriginX;
                int near=centre+live.Scale.Gap(Hull.Patrol,Hull.Patrol);
                foreach(int x in new[]{near+1,centre+RidgeLayout.InnerToe,near})
                {
                    bool mixed=partial && x!=near+1;
                    var a=live.CheckDenseSight(target,x,false,warmed:x!=near+1,mixed:mixed);
                    var b=reference.CheckDenseSight(other,x,true,mixed:mixed);
                    // A deliberate independent rescan must fail the same
                    // work bound, with identical marks, cue order and land.
                    long limit=(long)live.ActorMembership.Field*live.SeatCount/2;
                    // Only the all-moving fixture covers the whole roster.
                    // Mixed edits already prune unrelated seats in the oracle.
                    Require(a.Tests<b.Tests && a.Visits<b.Visits && (mixed || a.Tests<limit && b.Tests>=limit),
                        $"Dense search did not remove repeated rows {a} vs {b}, bound {limit}");
#if !CROSSING_SPATIAL_SHADOW
                    // The reserve deliberately has coincident eyes on each
                    // bank. Count actual calls, independently of query totals.
                    // A second oracle scan is part of the shadow build only.
                    Require(a.Rays>0 && a.Rays<=b.Rays,
                        $"Repeated clear sight lines in the shared search {a.Rays} vs {b.Rays}");
#endif
                    for(int seat=0;seat<live.SeatCount;seat++)
                    {
                        var actual=live.View(seat);
                        var expected=reference.View(seat);
                        Require(SeatPacket(actual).SequenceEqual(SeatPacket(expected)) &&
                            actual.Exploration!.SameCoverage(expected.Exploration) &&
                            actual.Units.Zip(expected.Units,(row,otherRow)=>row.SameSighting(otherRow)).All(s=>s),
                            $"Shared point search changed disclosure at {x} for seat {seat}.");
                    }
                    if(x==near+1) Require(live.KnownSighting(1,target)==prior,"Continuing sight restarted.");
                    else if(x==near) Require(live.KnownSighting(1,target).Serial>prior.Serial,"Reacquisition kept a stale cue.");
                    else Require(!live.KnowsActor(1,target),"A stale shared witness disclosed a departed target.");
                    Console.WriteLine($"PASS dense sight (visits, tests, rays) shared={a} independent={b}");
                }
            }
            Require(allocator.Store.Live==0,"Dense sight retained a native lease.");
        }

        internal static void SightingGapChecks()
        {
            IndependentKnowledge();
            DenseKnowledge();
            var live=Duel.RidgeVolleyFixture(repair:true,scaled:true);
            var plain=Duel.RidgeVolleyFixture(repair:true,scaled:true);
            RecycledKnowledge(live);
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
            int detector=edge.AtScreen(0,0,Hull.Scout,13500,0);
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
            Duel.RestoreState(edge.SaveState(),edge.Scale).CheckRouteDisclosure(detector,hidden);
            KnowledgeHandoff(edge);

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
