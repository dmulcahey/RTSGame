#nullable enable
using System;
using System.Linq;
using Limit = Crossing.RidgeCapacity;

namespace Crossing
{
    public sealed partial class Duel
    {
        private sealed partial class CandidateGrid
        {
            internal RidgePhase LastBuild => pass;

            // Retained backing payload, including unused pool capacity.
            // No object headers, transient query stack or timing estimates.
            internal void CheckStorage(string label,int rectangles=0,int cornerCells=0)
            {
                int cells=width*height, words=Words-summary;
                int retained=heads.Length*sizeof(int)+links.Length*System.Runtime.CompilerServices.Unsafe.SizeOf<Link>()+
                    wide.Capacity*5*sizeof(int);
                int prior=2*cells*words*sizeof(uint);
                Console.WriteLine($"Candidate storage {label} pitch={Pitch} cells={cells} words={words} " +
                    $"links={used}/{links.Length} rectangles={wide.Count} payload={retained} prior={prior}");
                if (wide.Count!=rectangles || retained>=prior || cornerCells!=0 && used>cornerCells*(words+2))
                    throw new InvalidOperationException($"Unexpected candidate storage for {label}");
            }
        }

        internal RidgePhase LastCandidateBuild => candidates?.LastBuild ?? RidgePhase.Idle;
        internal void CheckCandidateStorage(bool dense) => candidates!.CheckStorage(dense ? "dense" : "spread");

        // Synthetic broad-phase only. Pack the field onto an interior corner
        // (four memberships per body) except for two opposite survey edges.
        internal void CheckCandidateCells()
        {
            units.Clear();
            var grid=new CandidateGrid();
            int west=RidgeLayout.OriginX-layout.Margin, east=RidgeLayout.OriginX+layout.Margin;
            int x=west+4*grid.Pitch, y=layout.Top+3*grid.Pitch;
            for (int i=0;i<Limit.Contacts;++i)
            {
                RidgeAdd(i%RidgeMap.Players,i<Limit.Walkers ? Hull.Patrol : Hull.Tower,
                    i==0 ? (west,layout.Top) : i==Limit.Contacts-1 ? (east,layout.Bottom) : (x,y));
                if (units.Count==Limit.Walkers/2 || units.Count==Limit.Walkers)
                {
                    grid.Build(this,RidgePhase.Combat);
                    grid.CheckStorage($"corner-{units.Count}",cornerCells:4);
                }
            }
            grid.Build(this,RidgePhase.Combat);
            grid.CheckStorage("corner",cornerCells:4);
            var fine=new CandidateGrid(grid.Pitch/2);
            fine.Build(this,RidgePhase.Combat);
            // On the finer grid the tower's diagonal reaches the outer
            // ring of a 4x4 block. A patrol remains in the middle 2x2.
            fine.CheckStorage("corner",cornerCells:16);
            var rows=new uint[grid.Words];
            void Expect(int first,int count)
            {
                var scan=new CandidateRows(rows,units.Count);
                for (int i=first;i<first+count;++i)
                    if (scan.Next()!=i) throw new InvalidOperationException($"Expected candidate row {i}");
                if (scan.Next()!=-1) throw new InvalidOperationException("Unexpected extra candidate");
            }
            grid.Targets(rows,x,y,2*layout.Margin);
            Expect(0,units.Count);
            grid.Targets(rows,x,y,1);
            Expect(1,units.Count-2);
            grid.Targets(rows,west-1,layout.Top-1,0);
            Expect(0,1);
            grid.Targets(rows,east,layout.Bottom,0);
            Expect(units.Count-1,1);
            grid.Targets(rows,east,layout.Top,0);
            Expect(0,0);
            fine.Targets(rows,x+fine.Pitch,y+fine.Pitch,0);
            Expect(Limit.Walkers,units.Count-Limit.Walkers-1);

            grid.Build(this,RidgePhase.Travel);
            var probe=units[1];
            grid.Obstructions(rows,this,probe,x,y,false);
            Expect(1,Limit.Walkers-1);
            if (ConflictRows(probe,x,y,false,default,grid)!=units[2] ||
                ConflictRows(probe,x,y,false,default,null)!=units[2])
                throw new InvalidOperationException("First crowded blocker changed");
            // Extending an older word must not duplicate the starting cell's
            // rows, even though newer words are now at the head of its list.
            var local=units[33];
            local.X=x+2*grid.Pitch;
            grid.Moved(this,33,local,x,y);
            grid.CheckStorage("local");
            grid.Obstructions(rows,this,probe,local.X,local.Y,false);
            Expect(33,1);
            grid.Obstructions(rows,this,probe,x,y,false);
            Expect(1,Limit.Walkers-1);
            // An early actor crosses the field after later rows were inserted.
            // Both the old and the new bounds remain searchable for this pass.
            var mover=units[0];
            mover.X=east;
            grid.Moved(this,0,mover,west,layout.Top);
            grid.Obstructions(rows,this,probe,x,y,false);
            Expect(1,Limit.Walkers-1);
            mover.Y=layout.Bottom;
            grid.Moved(this,0,mover,west,layout.Top);
            grid.CheckStorage("diagonal",rectangles:2);
            grid.Obstructions(rows,this,probe,x,y,false);
            Expect(0,Limit.Walkers);
            grid.Obstructions(rows,this,probe,west,layout.Top,false);
            Expect(0,1);
            grid.Obstructions(rows,this,probe,east,layout.Bottom,false);
            Expect(0,1);
            grid.Build(this,RidgePhase.Travel);
            grid.CheckStorage("rebuilt");
            grid.Obstructions(rows,this,probe,west,layout.Top,false);
            Expect(0,0);
        }

        internal bool CheckTargetTie(int heavy,int post)
        {
            var gun=Find(heavy)!;
            var first=Find(post)!;
            var other=RidgeAdd(first.Seat,first.Kind,(Round(first.X),Round(first.Y)),heading:first.Heading);
            // Reverse roster order so a first-hit shortcut picks the wrong ID.
            units.Remove(first);
            units.Add(first);
            var grid=new CandidateGrid();
            grid.Build(this,RidgePhase.Combat);
            if (first.Id>=other.Id || AimRows(gun,false,null)!=first || AimRows(gun,false,grid)!=first) return false;
            gun.AttackId=other.Id;
            return AimRows(gun,false,null)==other && AimRows(gun,false,grid)==other;
        }

        // Staged deployments only. Every destination is a legal player order.
        internal int StageMarchingLines(int crew, bool dense)
        {
            int placed=0;
            using (var edit = new Scenario.Edit(this))
            {
                int pitch = dense ? 2450 : 8000;
                for (int y = layout.Bottom - 4000; y > layout.Top + 4000 && placed < crew; y -= pitch)
                for (int x = dense ? RidgeLayout.OriginX + 32000 : RidgeLayout.OriginX - layout.Margin + 6000;
                    x < RidgeLayout.OriginX + layout.Margin - 6000 && placed < crew; x+=pitch)
                {
                    int seat = placed % RidgeMap.Players;
                    int goal=x+(seat==0?1:-1)*1300;
                    if (!RidgeConvoy.Fits(CurrentPassages,Hull.Patrol,x,y) ||
                        !RidgeConvoy.Clear(CurrentPassages,Hull.Patrol,x,y,goal,y) ||
                        !RidgeConvoy.Fits(CurrentPassages,Hull.Patrol,goal,y)) continue;
                    RidgeAdd(seat,Hull.Patrol,(x,y));
                    ++placed;
                }
            }
            int accepted=0;
            foreach(var c in units.Where(u=>u.Kind==Hull.Patrol))
            {
                var order=new Directive(Maneuver.March,c.Id,Round(c.X)+(c.Seat==0?1:-1)*1300,Round(c.Y));
                if(Apply(c.Seat,order)) ++accepted;
            }
            return accepted;
        }

        // Compare two snapshots of the same pass without moving the clock.
        // Move the first actor across whole cells to make a stale bucket
        // observable, even when normal movement would only advance 50 mm.
        internal bool CheckSweepMembership()
        {
            var grid=new CandidateGrid();
            int x=RidgeLayout.OriginX+48000, y=layout.Bottom-10000;
            var a=RidgeAdd(0,Hull.Patrol,(x-3*grid.Pitch,y));
            var b=RidgeAdd(1,Hull.Patrol,(x,y));
            int index=units.Count-2;
            var before=units.Select(u=>(u.X,u.Y)).ToArray();
            grid.Build(this,RidgePhase.Travel);
            a.X=x+3*grid.Pitch;
            bool Hit(CandidateGrid? g) => ConflictRows(b,b.X,b.Y,true,before,g)==a;
            if (!Hit(null) || Hit(grid)) return false;
            grid.Moved(this,index,a,before[index].X,before[index].Y);
            if (!Hit(grid) || ConflictRows(b,b.X,b.Y,false,default,grid)!=null) return false;
            // Rebuilt and incremental sweeps also agree when A stops on B.
            a.X=x;
            grid.Moved(this,index,a,before[index].X,before[index].Y);
            if (!Hit(grid)) return false;
            grid.Build(this,RidgePhase.Travel);
            if (!Hit(grid)) return false;
            units.Remove(a);
            grid.Build(this,RidgePhase.Travel);
            return Find(a.Id)==null && ConflictRows(b,b.X,b.Y,false,default,grid)==null;
        }

        internal bool CheckTargets(int first,int second)
        {
            var grid=new CandidateGrid();
            grid.Build(this,RidgePhase.Combat);
            foreach (var u in new[]{ Find(first)!,Find(second)! })
            {
                var scan=AimRows(u,false,null);
                if (scan?.Id!=(u.Id==first?second:first) || AimRows(u,false,grid)!=scan ||
                    AimRows(u,true,grid)!=AimRows(u,true,null)) return false;
            }
            return true;
        }
    }

    public static partial class DuelChecks
    {
        internal static void CandidateChecks()
        {
            Scenario.Isolated(() =>
            {
                CapacityGame().CheckCandidateCells();
                var scale=RidgeScale.Default;
                var survey=RidgeMap.Generate(68231);
                var setup=new RidgeFixture(scale,s =>
                    new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,survey:survey.WithScale(s)));
                Require(setup.Current.CheckSweepMembership(),"Missed moving blocker, stale row or lost sweep");
                var body=scale.For(Side.Custodians,Hull.Patrol);
                setup.Replace(scale.With(new RidgeScaleEdit(body.Key,width:body.Width+1600)),0);
                Require(setup.Current.CheckSweepMembership(),"Resized sweep diverged");
                setup.Reset(1);
                Require(setup.Current.CheckSweepMembership(),"Reset sweep diverged");
            });
            var battle=ScaleBattle(Preset((GridField("fog"),0)));
            var lot=ScaleLot(battle,Hull.Tower,11000,320);
            int post=battle.StageScaleActor(1,Hull.Tower,(lot.X,lot.Y),lot.Heading);
            int heavy=battle.StageScaleActor(0,Hull.Heavy,lot.ToWorld(-lot.LocalHalfX-11000,0));
            Require(battle.CheckTargets(heavy,post),"Rotated tower bidirectional aim changed");
            Scenario.Isolated(() => Require(Duel.RestoreState(battle.SaveState()).CheckTargetTie(heavy,post),
                "Tied aim or focus priority changed"));
            battle.Step();
            Require(battle.View(0).Events.Any(e=>e.Source==post && e.Target==heavy) &&
                battle.View(0).Events.Any(e=>e.Source==heavy && e.Target==post) && battle.CheckTargets(heavy,post),
                "Cooldown or opposite-direction shot changed");
            foreach (bool dense in new[] {false,true})
            {
                var game=CapacityGame(CapacityRules(("fog",0),("rangePercent",dense?100:200)),solo:false);
                using var capture=Scenario.Record(game,6,3,seed:68231);
                CapacityStart(game);
                game.StageScaleDuel();
                for (int seat=0;seat<RidgeMap.Players;++seat)
                    game.CapacityFixture(seat,Hull.Tower,Limit.Sites - Limit.SiteCount(game.View(seat)));
                int orders=game.StageMarchingLines(Limit.Walkers,dense);
                var initial=capture.Capture();
                var goals=initial.Inputs.Where(a=>a.Order.Action==Maneuver.March && a.Accepted).Select(a=>a.Order).ToArray();
                Require(orders==Limit.Walkers && goals.Select(o=>o.Unit).Distinct().Count()==Limit.Walkers &&
                    initial.Staged && game.ActorMembership.Field==Limit.Contacts,
                    $"Truncated formation {orders}/{Limit.Walkers} accepted or staging omitted");
                var reference=initial.Fork(game.Tick);
                var moveOnly=initial.Fork(game.Tick);
                var fireOnly=initial.Fork(game.Tick);
                reference.UseCandidateScans(blockers:true,shooters:true);
                moveOnly.UseCandidateScans(blockers:false,shooters:true);
                fireOnly.UseCandidateScans(blockers:true,shooters:false);
                for (int i=0;i<32;++i)
                {
                    game.Step(); reference.Step(); moveOnly.Step(); fireOnly.Step();
                    if (i==0)
                    {
                        Require(reference.LastCandidateBuild==RidgePhase.Idle &&
                            moveOnly.LastCandidateBuild==RidgePhase.Travel &&
                            fireOnly.LastCandidateBuild==RidgePhase.Combat &&
                            game.LastCandidateBuild==RidgePhase.Combat, "Expected query path was not exercised");
                        game.CheckCandidateStorage(dense);
                    }
                    var state=reference.SaveState();
                    Require(game.SaveState().SequenceEqual(state) && moveOnly.SaveState().SequenceEqual(state) &&
                        fireOnly.SaveState().SequenceEqual(state),$"Divergence on tick {game.Tick}, dense={dense}");
                }
                // A full disclosed field lets us inspect both banks' end
                // positions without relying on private orders in a peer view.
                var field=game.View(0);
                int arrived=goals.Count(o=>field.Units.Any(u=>u.Id==o.Unit && u.X==o.X && u.Y==o.Y));
                Require(dense ? arrived<goals.Length : arrived==goals.Length,
                    $"Unexpected arrivals {arrived}/{goals.Length}, dense={dense}");
                var stop=CapacityReplay(capture,game);
                // A fork may already have replayed ticks past the nearest
                // checkpoint. Inspect a cold direct restore before any step.
                var cold=Duel.RestoreState(stop.SaveState());
                Require(cold.LastCandidateBuild==RidgePhase.Idle, "Restored a derived grid");
                stop.Step(); cold.Step(); reference.Step();
                var expected=reference.SaveState();
                Require(stop.SaveState().SequenceEqual(expected) && cold.SaveState().SequenceEqual(expected),
                    "Candidate reuse after restore");
                Console.WriteLine($"Candidate continuation dense={dense} tick={reference.Tick} SHA256={ScenarioFiles.Hash(expected)}");
            }
            Console.WriteLine($"PASS swept blockers, resized poses, rotated fire, both query switches, " +
                $"{Limit.Walkers} legal marches per field, dense and long-range parity, restored continuation");
        }
    }
}
