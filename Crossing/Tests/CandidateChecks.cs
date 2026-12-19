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
        }

        internal RidgePhase LastCandidateBuild => candidates?.LastBuild ?? RidgePhase.Idle;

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
                        Require(reference.LastCandidateBuild==RidgePhase.Idle &&
                            moveOnly.LastCandidateBuild==RidgePhase.Travel &&
                            fireOnly.LastCandidateBuild==RidgePhase.Combat &&
                            game.LastCandidateBuild==RidgePhase.Combat, "Expected query path was not exercised");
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
            }
            Console.WriteLine($"PASS swept blockers, resized poses, rotated fire, both query switches, " +
                $"{Limit.Walkers} legal marches per field, dense and long-range parity, restored continuation");
        }
    }
}
