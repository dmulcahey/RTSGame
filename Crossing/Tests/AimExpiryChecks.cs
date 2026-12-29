#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal sealed class AimWork
        {
            internal bool Reference;
            internal int Rows, Searches, Deferred, Cells, Links, Merged, Mixed, Bytes, ProbeId, ProbeSkips;
        }

        private sealed partial class CandidateGrid
        {
            internal AimWork? AimStats;
            internal bool ForceExpiry;
            internal int Wake(int i) => windows[i].Wake;
            internal long Stamp { get=>generation; set=>generation=value; }

            partial void ConfigureExpiry(int count,ref bool enabled)
            {
                if (ForceExpiry) enabled=true;
                if (AimStats==null) return;
                if (AimStats.Reference) enabled=false;
                if (enabled) AimStats.Rows+=count;
            }

            partial void CountExpiry(int id,bool skipped)
            {
                if (AimStats==null) return;
                if (skipped) ++AimStats.Deferred;
                if (skipped && id==AimStats.ProbeId) ++AimStats.ProbeSkips;
                AimStats.Bytes=windows.Length*System.Runtime.CompilerServices.Unsafe.SizeOf<AimWindow>();
            }

            partial void CountAimMerge(uint source,uint kept)
            {
                if(AimStats==null || kept==0) return;
                ++AimStats.Merged;
                if(source!=kept) ++AimStats.Mixed;
            }

            partial void CountTargetWork(int cells,int links)
            {
                if (AimStats==null || pass!=RidgePhase.Combat || revision<0) return;
                if (cells!=0) ++AimStats.Searches;
                AimStats.Cells+=cells;
                AimStats.Links+=links;
            }
        }

        internal AimWork MeasureAims(bool reference)
        {
            var work=new AimWork { Reference=reference };
            (candidates??=new CandidateGrid()).AimStats=work;
            return work;
        }

        // Staged, separated armies. Submit genuine orders and advance the real
        // game, checking the original broad phase with every step.
        internal int StageSeparatedAims(int perSeat)
        {
            using (var edit=new Scenario.Edit(this))
            {
                int travel=Scale.Gap(Hull.Patrol,Hull.Patrol), pitch=travel*2;
                var lanes=new (int X,int Y)[RidgeCapacity.PairedSeats][];
                bool full=true;
                for (int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                {
                    lanes[seat]=new (int X,int Y)[perSeat];
                    int left=perSeat, dir=seat==0?1:-1;
                    for(int y=layout.Bottom-pitch;y>layout.Top+pitch && left>0;y-=pitch)
                    for(int dx=layout.Margin-pitch;dx>layout.Margin/2 && left>0;dx-=pitch)
                    {
                        int x=OriginX-dir*dx;
                        if (!RidgeConvoy.Fits(CurrentPassages,Hull.Patrol,x,y) ||
                            !RidgeConvoy.Clear(CurrentPassages,Hull.Patrol,x,y,x+dir*pitch,y)) continue;
                        lanes[seat][perSeat-left]=(x,y);
                        --left;
                    }
                    if(left!=0) { full=false; break; }
                }
                // The outer half-bank cannot hold every installed roster.
                // Test both banks before inserting actors. Keep the original
                // march distance and every live order at either spacing.
                if(!full)
                    for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                        lanes[seat]=StagedBank(seat,Hull.Patrol,perSeat,travel);
                for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                    foreach(var point in lanes[seat]) RidgeAdd(seat,Hull.Patrol,point);
                if(!full) CheckStagedBanks();
            }
            int orders=0;
            foreach(var u in units.Where(u=>u.Kind==Hull.Patrol))
                if (Apply(u.Seat,new Directive(Maneuver.March,u.Id,Round(u.X)+(u.Seat==0?1:-1)*Scale.Gap(u.Kind,u.Kind),Round(u.Y))))
                    ++orders;
            return orders;
        }

        // Place one pair in a clear central lane, away from both staged armies.
        // Their legal counter-marches must leave an empty query, then reach
        // the first real shot on exactly the same step as a full roster scan.
        internal (int Gun,int Target) StageAimApproach()
        {
            var grid=new CandidateGrid();
            var kind=Hull.Patrol;
            int reach=Config.Range(kind);
            int search=reach+RidgeBody.Bound(kind,Scale);
            int gap=reach+grid.Pitch/2;
            int run=(gap-reach)/2+Scale.Gap(kind,kind);
            for(int y=layout.Top+grid.Pitch;y<layout.Bottom-grid.Pitch;y+=grid.Pitch/8)
            for(int x=OriginX+grid.Pitch*2;x<OriginX+layout.Margin/2-gap-grid.Pitch;x+=grid.Pitch/8)
            {
                int room=grid.Pitch-(x+search-OriginX+layout.Margin)%grid.Pitch;
                if(room>grid.Pitch/4 || room<grid.Pitch/8 ||
                    !CurrentPassages.FireLine(x,y,x+gap,y) ||
                    !RidgeConvoy.Clear(CurrentPassages,kind,x,y,x+gap,y) ||
                    !RidgeConvoy.Fits(CurrentPassages,kind,x,y) ||
                    !RidgeConvoy.Fits(CurrentPassages,kind,x+gap,y)) continue;
                int gun=StageScaleActor(0,kind,(x,y));
                int target=StageScaleActor(1,kind,(x+gap,y));
                if (Apply(0,new Directive(Maneuver.March,gun,x+run,y)) &&
                    Apply(1,new Directive(Maneuver.March,target,x+gap-run,y))) return (gun,target);
                break;
            }
            throw new InvalidOperationException("No counter-march lane");
        }

        // Deliberately staged positions and discontinuities. AimRows runs
        // the production physical query, including exact range and fire line.
        internal void CheckAimDiscontinuities()
        {
            var grid=new CandidateGrid { ForceExpiry=true };
            int x=OriginX+layout.Margin/2,y=(layout.Top+layout.Bottom)/2;
            int near=Config.Range(Hull.Patrol);
            int far=grid.Pitch*3;
            int slot=units.Count;
            var gun=RidgeAdd(0,Hull.Patrol,(x,y));
            var foe=RidgeAdd(1,Hull.Worker,(x+far,y));
            int search=gun.Range+RidgeBody.Bound(gun.Kind,Scale);
            bool FindLane()
            {
                for(y=layout.Top+grid.Pitch;y<layout.Bottom-grid.Pitch;y+=grid.Pitch/8)
                for(x=OriginX+grid.Pitch*2;x<OriginX+layout.Margin-far;x+=grid.Pitch/8)
                {
                    if(!CurrentPassages.FireLine(x,y,x+near,y) ||
                        !RidgeConvoy.Fits(CurrentPassages,Hull.Patrol,x,y) ||
                        !RidgeConvoy.Fits(CurrentPassages,Hull.Worker,x+near,y)) continue;
                    gun.X=x; gun.Y=y; foe.X=x+far; foe.Y=y;
                    grid.Build(this,RidgePhase.Combat);
                    if (AimRows(gun,false,grid,slot)==null && grid.Deferred(slot,search) &&
                        grid.Wake(slot)>Tick+3) return true;
                }
                return false;
            }
            void Check(bool ok,string error)
            {
                if (!ok) throw new InvalidOperationException("Aim expiry "+error);
            }
            Check(FindLane(),"missing clear lane");
            void Rebuild() { ++Tick; grid.Build(this,RidgePhase.Combat); }
            void Reset()
            {
                foe.X=x+far;
                grid.Build(this,RidgePhase.Combat);
                Check(AimRows(gun,false,grid,slot)==null && grid.Deferred(slot,search),"no initial window");
            }
            void Break(string name,Action change)
            {
                Reset();
                change();
                Rebuild();
                Check(!grid.Deferred(slot,search) && AimRows(gun,false,grid,slot)==AimRows(gun,false,null),name);
            }
            int due=grid.Wake(slot);
            Rebuild();
            Check(grid.Deferred(slot,search) && !grid.Deferred(slot,search+1),"range change");
            while (Tick<due)
            {
                Rebuild();
                Check(grid.Deferred(slot,search)==(Tick<due),"deadline equality");
            }
            Reset();
            long stale=grid.Stamp;
            foe.X=x+near;
            Rebuild();
            long corrected=grid.Stamp;
            var exact=AimRows(gun,false,null);
            Check(exact==foe && AimRows(gun,false,grid,slot)==foe,"jump lost first legal hit");
            grid.Stamp=stale;
            Check(AimRows(gun,false,grid,slot)!=exact,"planted stale window was not detected");
            grid.Stamp=corrected;
            Check(AimRows(gun,false,grid,slot)==exact,"repaired guard");
            Unit? extra=null;
            Break("creation",()=>extra=RidgeAdd(1,Hull.Worker,(x+far,y+grid.Pitch)));
            Break("removal",()=>units.Remove(extra!));
            Break("same-count replacement",()=>{ units.Remove(foe); foe=RidgeAdd(1,Hull.Worker,(x+far,y)); });
            Break("speed",()=>foe.Speed++);
            Break("range",()=>gun.Range++);
            gun.Range--;
            Break("rules",()=>ConfigRevision++);
            Break("topology",()=>ChangeSpan(0,!CurrentPassages.Open(0)));
            Break("missing pass",()=>Tick++);
            // A continuously changing roster must stay on the direct path
            // even when a previous pass had enough empty queries for reuse.
            var churn=new CandidateGrid();
            churn.AimStats=new AimWork();
            for (int i=0;i<RidgeCapacity.PairedSeats;i++)
            {
                ++Tick;
                churn.Build(this,RidgePhase.Combat);
                for (int j=0;j<units.Count;j++)
                    AimRows(units[j],false,churn,j);
                RidgeAdd(1,Hull.Worker,(x+far,y+grid.Pitch*(i+1)));
            }
            Check(churn.AimStats.Rows==0,"tracking a changing roster");

            Reset();
            int skipped=0, stride=Math.Max(1,foe.Speed/Rate);
            for (int remaining=far;;remaining=Math.Max(near,remaining-stride))
            {
                foe.X=x+remaining;
                Rebuild();
                var actual=AimRows(gun,false,grid,slot);
                Check(actual==AimRows(gun,false,null) && (actual==foe)==(remaining<=near),"approach");
                if (remaining==near) break;
                if (grid.Deferred(slot,search)) ++skipped;
            }
            Check(skipped>0,"no deferred observations");
            Console.WriteLine($"PASS aim expiry deadline, jump, planted stale hit, replacement, add/remove, capabilities, rules, span, gap and approach windows={skipped}");
        }
    }

    public static partial class DuelChecks
    {
        // Keep two indexed cohorts per seat in the direct-scan parity cases.
        // Exercise the installed upper bound separately on separated banks.
        private static int AimCohort => 2*Duel.IndexedRoster;

        private static void CheckApproachFire()
        {
            var game=MarchingField(CapacityRules(("fog",0)),false);
            CapacityStart(game);
            game.StageScaleDuel();
            Require(game.StageSeparatedAims(AimCohort)==RidgeCapacity.PairedSeats*AimCohort,
                "Incomplete divided field");
            var pair=game.StageAimApproach();
            var work=game.MeasureAims(false);
            work.ProbeId=pair.Gun;
            var exact=Duel.RestoreState(game.SaveState());
            exact.UseCandidateScans(blockers:false,shooters:true);
            for(int i=0;i<4*Duel.Rate;i++)
            {
                game.Step(); exact.Step();
                Require(game.SaveState().SequenceEqual(exact.SaveState()),$"Approach divergence tick {game.Tick}");
                // A launch carries no target. The shooter identifies the
                // intended actor, while a later impact can hit someone else.
                bool Launched(Duel d) => d.View(0).Events.Any(e=>e.Tick==d.Tick &&
                    e.Phase==RidgeEventPhase.Launch && e.Source==pair.Gun);
                if (!Launched(exact)) continue;
                Require(work.ProbeSkips>0 && Launched(game) &&
                    Actor(exact,0,pair.Gun).FiringAt==pair.Target && Actor(game,0,pair.Gun).FiringAt==pair.Target,
                    $"Missing first shot after {work.ProbeSkips} deferrals");
                Console.WriteLine($"PASS aim approach first shot tick={game.Tick} gunDeferrals={work.ProbeSkips} state={ScenarioFiles.Hash(game.SaveState())}");
                return;
            }
            throw new InvalidOperationException("No shot on counter-march");
        }

        private static void AimExpiryChecks()
        {
            Scenario.Isolated(() => ScaleBattle(CapacityRules(("fog",0))).CheckAimDiscontinuities());
            CheckApproachFire();
            foreach (string field in new[]{"separated","spread","dense","maximum"})
            {
                bool dense=field=="dense";
                int perSeat=field=="maximum"?RidgeCapacity.Mobile:AimCohort;
                int requested=perSeat*RidgeCapacity.PairedSeats;
                var game=MarchingField(CapacityRules(("fog",1)),dense);
                CapacityStart(game);
                game.StageScaleDuel();
                bool separated=field=="separated" || field=="maximum";
                int orders=separated?game.StageSeparatedAims(perSeat):game.StageMarchingLines(requested,dense);
                Require(orders==requested,$"Aim expiry {field} missing orders {orders}/{requested}");
                var reference=Duel.RestoreState(game.SaveState());
                var work=game.MeasureAims(false);
                var prior=reference.MeasureAims(true);
                for(int i=0;i<Duel.Rate;i++)
                {
                    game.Step(); reference.Step();
                    Require(game.SaveState().SequenceEqual(reference.SaveState()),$"Aim expiry {field} diverged tick {game.Tick}");
                    for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                        Require(SeatPacket(game.View(seat)).SequenceEqual(SeatPacket(reference.View(seat))),
                            $"Aim expiry {field} report {seat} changed tick {game.Tick}");
                }
                Require(prior.Searches>0 && prior.Searches==work.Searches+work.Deferred &&
                    work.Cells<=prior.Cells && work.Links<=prior.Links &&
                    (separated ? work.Deferred>prior.Searches-work.Deferred &&
                        prior.Cells-work.Cells>work.Rows && prior.Links-work.Links>work.Rows :
                        work.Rows==0 && work.Bytes==0),
                    $"Aim expiry accounting {field} {prior.Searches} {work.Searches} {work.Deferred}");
                var cold=Duel.RestoreState(game.SaveState());
                var coldWork=cold.MeasureAims(false);
                cold.Step(); game.Step(); reference.Step();
                Require(coldWork.Deferred==0 && cold.SaveState().SequenceEqual(reference.SaveState()) &&
                    game.SaveState().SequenceEqual(reference.SaveState()),$"Restored a deferred aim {field}");
                Console.WriteLine($"PASS aim expiry {field} orders={orders} ticks={Duel.Rate+1} previous={prior.Searches} searches={work.Searches} skipped={work.Deferred} cells={prior.Cells}/{work.Cells} links={prior.Links}/{work.Links} checked={work.Rows} bytes={work.Bytes} state={ScenarioFiles.Hash(game.SaveState())}");
            }
        }
    }
}
