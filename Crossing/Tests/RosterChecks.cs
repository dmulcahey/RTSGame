#nullable enable
using System;
using System.Linq;
using Limit = Crossing.RidgeCapacity;

namespace Crossing
{
    public sealed partial class Duel
    {
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
        // Count only the synchronous writer during this batch. Other readers
        // cannot race the count. The partial call disappears entirely from
        // the diagnostic worker, player, server and forced-shadow builds.
        [ThreadStatic] private static OrderReads? counting;

        static partial void OrderedActorRead(ActorRoster roster)
        {
            if(counting is not OrderReads work) return;
            if(roster==work.Game.units) ++work.Rows;
            else if(roster==work.Oracle?.units) ++work.OracleRows;
        }

        internal sealed class OrderReads : IDisposable
        {
            internal readonly Duel Game;
            internal readonly Duel? Oracle;
            internal long Rows, OracleRows;

            internal OrderReads(Duel game,Duel? oracle=null)
            {
                if(counting!=null) throw new InvalidOperationException("Nested roster sampling");
                Game=game;
                Oracle=oracle;
                counting=this;
            }

            // One shared ordered pass is admissible for a batch on a stable,
            // indexed field. Apply this exact bound to the forced scan too.
            internal bool SharedPass(long rows) =>
                Game.ActorMembership.Field<ActorRoster.IndexFrom || rows<=Game.ActorMembership.Field;
            public void Dispose() => counting=null;
        }
#endif

        internal int StageMembershipShot(int id)
        {
            var shooter=Find(id)!;
            var target=units.ForSeat(0).Actors[0];
            shooter.FiringAt=shooter.AttackId=target.Id;
            return target.Id;
        }

        internal bool RosterMatches()
        {
            if (!GroupsMatch()) return false;
            if (Find(0) != null || Find(-1) != null || Find(int.MaxValue) != null) return false;
            foreach (var actor in units)
            {
                if (Find(actor.Id) != actor || units.Scan(actor.Id) != actor) return false;
                foreach (var job in actor.Training)
                    if (job.Donor != null && Find(job.Donor.Id) != null) return false;
            }
            foreach (var room in quarters)
                foreach (var guest in room.Guests)
                    if (Find(guest.Crew.Id) != null) return false;
            return true;
        }

        private bool GroupsMatch()
        {
            if(!units.Sites.SequenceEqual(units.Where(u=>!RidgeStats.Mobile(u.Kind)))) return false;
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var team=units.ForSeat(seat);
                var all=units.Where(u=>u.Seat==seat).ToArray();
                if(!team.Actors.SequenceEqual(all) ||
                   !team.Industrial.SequenceEqual(all.Where(u=>RidgeDesigns.Industrial(u.Kind))) ||
                   !team.Landmarks.SequenceEqual(all.Where(u=>RidgeDesigns.Landmark(u.Kind))) ||
                   !team.Civic.SequenceEqual(all.Where(u=>u.Kind is Hull.Ward or Hull.Cradle or Hull.Bailiff)) ||
                   !team.Depots.SequenceEqual(all.Where(u=>u.Kind==Hull.Depot)) ||
                   !team.Clinics.SequenceEqual(all.Where(u=>u.Kind==Hull.Clinic)) ||
                   !team.Wards.SequenceEqual(all.Where(u=>u.Kind==Hull.Ward)) ||
                   !team.Parasols.SequenceEqual(all.Where(u=>u.Kind==Hull.Parasol)) ||
                   !team.Thimbles.SequenceEqual(all.Where(u=>u.Kind==Hull.Thimble)) ||
                   !team.Emitters().SequenceEqual(all.Where(u=>u.Emitting))) return false;
            }
            return true;
        }

        // A continuous move can cross an integer boundary without crossing
        // a grid cell. Check ties in both directions, including after restore.
        internal bool PublishedCentres()
        {
            var actor=units.First(u=>u.Kind==Hull.Worker);
            double x=actor.X,y=actor.Y;
            foreach(double fraction in new[]{0.5,1.5,-0.5,-1.5,0.501,-0.499})
            {
                actor.X=x+fraction;
                actor.Y=y-fraction;
                int px=(int)Math.Round(actor.X,MidpointRounding.ToEven);
                int py=(int)Math.Round(actor.Y,MidpointRounding.ToEven);
                if((actor.MapX,actor.MapY)!=(px,py)) return false;
                var restored=RestoreState(SaveState(),Scale);
                var copy=restored.Find(actor.Id);
                if(copy==null || (copy.X,copy.Y)!=(actor.X,actor.Y) || (copy.MapX,copy.MapY)!=(px,py)) return false;
                var published=restored.View(actor.Seat).ReportedContact(actor.Id);
                if(published==null || (published.X,published.Y)!=(px,py)) return false;
            }
            return true;
        }

        internal bool MembershipChanges()
        {
            units.Clear();
            if(!GroupsMatch()) return false;
            int id=1;
            for(int copy=0;copy<2;copy++)
                foreach(Hull kind in Enum.GetValues(typeof(Hull)))
                {
                    if(RidgeStats.Mobile(kind) && (RidgeEconomy.Trainer(kind) || RidgeStanding.Producer(kind) ||
                        RidgeGrid.CanPrioritize(kind))) return false;
                    for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                        units.Add(new Unit(id++,seat,kind,0,0,sides[seat]));
                }
            if(!GroupsMatch()) return false;
            var scouts=units.Where(u=>u.Seat==0 && u.Kind==Hull.Scout).ToArray();
            foreach(var scout in scouts.Reverse()) scout.SetJamming(units,true);
            if(!GroupsMatch()) return false;
            SetHull(scouts[0],1,0);
            if(!GroupsMatch()) return false;
            scouts[0].SetJamming(units,true);
            scouts[1].SetJamming(units,false);
            if(!GroupsMatch() || !units.Remove(scouts[0]) || !GroupsMatch()) return false;
            units.Add(scouts[0]);
            if(!GroupsMatch()) return false;
            units.RemoveAll(u=>u.Seat==0 || u.Kind==Hull.Ward);
            if(!GroupsMatch()) return false;
            units.Clear();
            return GroupsMatch();
        }

        internal bool SignalCells()
        {
            units.Clear();
            var cover=layout.Cover(0,0);
            int x=cover.X-cover.Width-Config.EdgeDepth/2,y=cover.Y;
            int rival=1;
            var listener=new Unit(1,0,Hull.Scout,x,y,sides[0]);
            units.Add(listener);
            Unit Add(int offset)
            {
                var u=new Unit(units.Count+1,rival,Hull.Scout,x,y+offset,sides[rival]);
                units.Add(u);
                return u;
            }
            int outside=Config.JamRadius+1;
            for(int i=0;i<CandidateGrid.MinRoster;i++) Add(outside);
            var early=Add(1);
            var late=Add(2);
            var team=units.ForSeat(rival);
            foreach(var scout in team.Actors.AsEnumerable().Reverse()) scout.SetJamming(units,true);
            if(Jammer(listener)!=early.Id || team.Signals(this)==null) return false;
            int builds=team.SignalBuilds;
            InvalidateDerived();
            listener.Y++; listener.Y--;
            if(Jammer(listener)!=early.Id || team.SignalBuilds!=builds) return false;
            early.Health=0;
            if(Jammer(listener)!=late.Id) return false;
            early.Health=early.Maximum;
            early.SetJamming(units,false);
            late.SetJamming(units,false);
            if(Jammer(listener)!=0) return false;
            // Same tick, unchanged count, new origin and first eligible ID.
            early.Y=y+outside;
            early.SetJamming(units,true);
            if(Jammer(listener)!=0) return false;
            SetHull(early,0,-1);
            early.Y=y+1;
            early.SetJamming(units,true);
            if(Jammer(listener)!=early.Id) return false;
            late.SetJamming(units,true);
            units.Remove(early);
            if(Jammer(listener)!=late.Id) return false;
            units.Add(early);
            if(Jammer(listener)!=late.Id) return false;
            units.Remove(late);
            if(Jammer(listener)!=early.Id || !GroupsMatch()) return false;
            builds=team.SignalBuilds;
            early.Y=y+outside;
            if(Jammer(listener)!=0 || team.SignalBuilds!=builds+1) return false;
            early.Y=y+1;
            return Jammer(listener)==early.Id && team.SignalBuilds==builds+2;
        }

        internal bool EscortRows()
        {
            units.Clear();
            var carrier=RidgeAdd(0,Hull.Worker,(0,0));
            var first=RidgeAdd(0,Hull.Patrol,(1,0));
            var other=RidgeAdd(0,Hull.Worker,(2,0));
            var second=RidgeAdd(0,Hull.Patrol,(3,0));
            var third=RidgeAdd(0,Hull.Patrol,(4,0));
            var before=new (double X,double Y)[units.Count];
            first.EscortId=third.EscortId=carrier.Id;
            second.EscortId=other.Id;
            first.State=third.State=Work.Board;
            first.Receiver=second.Receiver=third.Receiver=other.Id;
            units.PrepareTravel(before);
            int line=units.Arrivals(other.Id);
            if(line==0 || units.TravelActor(ref line)!=first || line==0 ||
               units.TravelActor(ref line)!=third || line!=0 || units.Arrivals(carrier.Id)!=0) return false;
            for(int i=0;i<before.Length;i++)
                if(before[i]!=(units[i].X,units[i].Y)) return false;
            int a=units.Screen(carrier.Id),b=units.Screen(other.Id);
            if(a==0 || b==0 || units.TravelActor(ref a)!=first || a==0 || units.TravelActor(ref b)!=second ||
               b!=0 || units.TravelActor(ref a)!=third || a!=0 || units.Screen(first.Id)!=0) return false;
            units.Remove(first);
            second.EscortId=0;
            third.EscortId=other.Id;
            third.State=Work.Idle;
            units.PrepareTravel(default);
            if(units.Arrivals(other.Id)!=0) return false;
            b=units.Screen(other.Id);
            return units.Screen(carrier.Id)==0 && b!=0 && units.TravelActor(ref b)==third && b==0;
        }

        // Compare a fresh creation after rejection with a branch that never
        // attempted the invalid insert. Exercise both ID layouts and indexes.
        internal void RejectedCreation()
        {
            int seat=SeatCount-1, stream=Participants.Paired ? seat : 0;
            int next=nextId[stream], count=units.Count;
            var original=units.First(u=>u.Kind==Hull.Worker && u.Seat==seat);
            var before=SaveState();
            void Reject(Hull kind)
            {
                int pending=nextId[stream];
                try { RidgeAdd(seat,kind,(RidgeLayout.OriginX,layout.MainY)); }
                catch(InvalidOperationException)
                {
                    if(nextId[stream]!=pending || units.Count!=count || Find(original.Id)!=original)
                        throw new InvalidOperationException(
                            $"Rejected {kind} on seat {seat} changed next ID {pending} to {nextId[stream]} " +
                            $"or roster size {count} to {units.Count}.");
                    return;
                }
                throw new InvalidOperationException($"Admitted invalid {kind} on seat {seat}.");
            }
            Reject(Hull.Dock);
            nextId[stream]=original.Id;
            Reject(Hull.Worker);
            nextId[stream]=next;
            if(!SaveState().SequenceEqual(before)) throw new InvalidOperationException("Rejected creation changed state.");

            var branch=RestoreState(before,Scale);
            foreach(var game in new[]{this,branch})
            {
                var old=game.Find(original.Id)!;
                if(!game.units.Remove(old) || game.RidgeAdd(seat,old.Kind,(old.MapX,old.MapY)).Id!=next)
                    throw new InvalidOperationException("Failed creation skipped the next identity.");
            }
            if(!SaveState().SequenceEqual(branch.SaveState()))
                throw new InvalidOperationException("A rejected creation changed the next successful insertion.");

            // The last valid slot must leave room for the exhausted cursor.
            int last=int.MaxValue-nextId.Length;
            last-=(last-next)%nextId.Length;
            nextId[stream]=last;
            if(RidgeAdd(seat,Hull.Worker,(RidgeLayout.OriginX,layout.MainY)).Id!=last)
                throw new InvalidOperationException("Last usable actor identity rejected.");
            count=units.Count;
            original=units.First(u=>u.Kind==Hull.Worker && u.Seat==seat);
            Reject(Hull.Worker);
        }

        internal bool RosterEdges()
        {
            // Isolated malformed input and failed construction must leave
            // the old actor (and the next generated ID) alone.
            if (units.Indexed != 0) return false;
            while (units.Count < ActorRoster.IndexFrom-1) RidgeAdd(0,Hull.Worker,(0,0));
            nextId[0] += 1_000_000;
            var pivot = RidgeAdd(0,Hull.Worker,(0,0));
            if (units.Indexed != units.Count || Find(pivot.Id) != pivot) return false;
            if (!units.Remove(pivot) || units.Indexed != 0 || Find(pivot.Id) != null) return false;
            units.Add(pivot);
            if (units.Indexed != units.Count || !RosterMatches()) return false;
            var original = units[0];
            int size = units.Count, next = nextId[0];
            var duplicate = new Unit(original.Id,original.Seat,original.Kind,0,0,sides[original.Seat]);
            try { units.Add(duplicate); return false; }
            catch (InvalidOperationException) { }
            if (units.Remove(duplicate) || Find(original.Id) != original) return false;
            try { RidgeAdd(0,Hull.Dock,(0,0)); return false; }
            catch (InvalidOperationException) { }
            if (units.Count != size || nextId[0] != next || !RosterMatches()) return false;
            nextId[0] += 1_000_000;
            var gap = RidgeAdd(0,Hull.Worker,(0,0));
            gap.Health = 0;
            if (Find(next) != null || Find(gap.Id) != gap || Find(gap.Id - 1) != null) return false;
            units.RemoveAll(u => u.Health <= 0);
            if (Find(gap.Id) != null || !RosterMatches()) return false;
            units.Clear();
            return Find(original.Id) == null && ActorMembership == (0,0);
        }
    }

    public static partial class DuelChecks
    {
        private static void PublishedMembership()
        {
            var game=MatchFixtures.Create(Limit.PairedSeats);
            CommitRoster(game);
            int id=game.StageObservedTransfer(1);
            int target=game.StageMembershipShot(id);
            var publish=game.NetworkPublisher();
            int both=game.Participants.All;
            var world=publish(both);
            var owner=world.View(1);
            var other=world.View(0);
            Require(owner.Selection.MembershipWork.Builds==1 && other.Selection.MembershipWork.Builds==1 &&
                !owner.Selection.SharesMembership(other.Selection),"Dense redaction lost its table or crossed viewers");
            Require(owner.ReportedContact(id) is { HasOwnerFacts:true } mine && mine.AttackId==target &&
                other.ReportedContact(id) is { HasOwnerFacts:false, AttackId:-1 } theirs && theirs.FiringAt==target,
                "Viewer role changed authorized target fields");
            var denseBuilds=DuelView.ContactRows.MembershipBuilds;
            game.StageDensePresentation();
            var dense=publish(both);
            var latest=dense.View(1);
            var foreign=dense.View(0);
            Require(dense.Workload.Dense==game.SeatCount && owner.Selection.SharesMembership(latest.Selection) &&
                other.Selection.SharesMembership(foreign.Selection) &&
                DuelView.ContactRows.MembershipBuilds==denseBuilds,"Same-ID refresh reindexed redaction scratch");
            game.StageObservedTransfer(0,id);
            var changed=publish(both);
            Require(changed.View(0).ReportedContact(id)!.HasOwnerFacts &&
                changed.View(1).ReportedContact(id)?.HasOwnerFacts!=true && owner.ReportedContact(id)!.AttackId==target,
                "Reused identity retained private facts or rewrote the old owner");
        }

        private static void DelayedMembership(int stride)
        {
            const int count=Duel.PublicationWidth+1;
            Contact Entry(int i)=>new Contact { Id=(count-i)*stride, Health=1 };
            var first=new DuelView.ContactRows(null,Enumerable.Range(0,count).Select(Entry).ToArray(),count,0);
            var quiet=new DuelView.ContactRows(first,Array.Empty<Contact>(),count,0,Array.Empty<int>(),0);
            var tail=Entry(count-1);
            tail.Seat=1;
            var sparse=new DuelView.ContactRows(quiet,new[]{tail},count,0,new[]{count-1},1);
            Require(first.MembershipWork.Builds==0 && first.SharesMembership(quiet) && quiet.SharesMembership(sparse) &&
                !quiet.ChangedSince(first,0),"Quiet generation rebuilt membership before any lookup");
            System.Threading.Tasks.Parallel.For(0,count,i=>
            {
                var rows=i%3==0 ? first : i%3==1 ? quiet : sparse;
                Require(rows.Position((count-i)*stride)==i && rows.Position(int.MaxValue)<0,
                    "A delayed reader saw stale authorized positions");
            });
            Require(first.MembershipWork==(1,2*count,stride!=1) && sparse.At(count-1).Seat==1 &&
                first.At(count-1).Seat==0,"Delayed lookup rebuilt the table or retained role state");
            try
            {
                _=new DuelView.ContactRows(sparse,new[]{new Contact { Id=int.MaxValue }},count,0,new[]{0},1);
                throw new Exception("Sparse writer replaced an authorized ID");
            }
            catch(InvalidOperationException ex) when(ex.Message=="Sparse membership changed.") { }
            var moved=Enumerable.Range(0,count).Select(Entry).Reverse().ToArray();
            moved[0].Id=int.MaxValue;
            var replacement=new DuelView.ContactRows(sparse,moved,count,0);
            Require(!replacement.SharesMembership(sparse) && replacement.Position(int.MaxValue)==0 &&
                replacement.Position(stride)<0 && replacement.Position(count*stride)==count-1 &&
                first.Position(stride)==count-1 && first.Position(int.MaxValue)<0,
                "A same-length replacement reused an obsolete membership");
        }

        private static void ReportMembership()
        {
            // This fixture contains exactly the positive multiples of stride.
            // Membership is independent of both report indexes, even at capacity.
            // Use the same tick for all cuts, with holes and non-monotone IDs.
            foreach (int stride in new[] { 1, 1009 })
            {
                var rows = Enumerable.Range(1,Limit.Contacts).Reverse()
                    .Select(i => new Contact { Id=i*stride, X=i, Y=-i, Health=i%2,
                        TargetX=7, TargetY=8, State=Work.Repair, WorkTicks=23 }).ToArray();
                for (int i=0; i<rows.Length; i++)
                {
                    var c=rows[i];
                    c.FiringAt=i%2==0 ? rows[^1].Id : int.MaxValue;
                    c.AttackId=i%3==0 ? rows[0].Id : 0;
                    c.RepairId=i%5==0 ? c.Id : int.MaxValue;
                }
                bool Present(int id) => id>0 && id%stride==0 && id/stride<=rows.Length;
                var expected=rows.Select(c=>(fire:Present(c.FiringAt) ? c.FiringAt : -1,
                    attack:Present(c.AttackId) ? c.AttackId : -1, repair:Present(c.RepairId))).ToArray();
                var report=new DuelView { Units=rows }.WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false));
                var cold=report.WithEvents(Array.Empty<BattleEvent>());
                report.RedactTargets();
                Require(cold.ReportedContact(rows[0].Id)==rows[0],"Unread event copy lost a shared sighting");
                for (int i=0; i<rows.Length; i++)
                {
                    var c=rows[i];
                    var want=expected[i];
                    Require(report.ReportedContact(c.Id)==c && c.FiringAt==want.fire && c.AttackId==want.attack &&
                        (want.repair ? c.RepairId==c.Id && c.State==Work.Repair && c.WorkTicks==23 && c.TargetX==7 && c.TargetY==8 :
                        c.RepairId==-1 && c.State==Work.Idle && c.WorkTicks==0 && c.TargetX==c.X && c.TargetY==c.Y),
                        "Target filtering differs from the authorized report");
                }
                Require(report.Selection.MembershipWork==(1,2*rows.Length,stride!=1),
                    "Repeated authorized contact lookups rebuilt the table");
                DelayedMembership(stride);
                var old=report.WithEvents(Array.Empty<BattleEvent>());
                var lost=rows[^1];
                var replacement=new Contact { Id=rows[0].Id,FiringAt=lost.Id };
                report.Units=new[] {replacement};
                report.RedactTargets();
                Require(replacement.FiringAt==-1 && report.ReportedContact(lost.Id)==null &&
                    old.ReportedContact(lost.Id)==lost && report.ReportedContact(replacement.Id)==replacement &&
                    old.ReportedContact(replacement.Id)==rows[0],"Membership escaped the report or viewer");
                report.Units=Array.Empty<Contact>();
                report.RedactTargets();
                Require(report.ReportedContact(replacement.Id)==null,"Empty report retained an old contact");
            }
        }

        internal static void RosterChecks()
        {
            Scenario.Isolated(ReportMembership);
            Scenario.Isolated(PublishedMembership);
            Scenario.Isolated(() => Require(DeployedMatch().PublishedCentres(),"Stale centre after movement or checkpoint"));
            Scenario.Isolated(() => Require(DeployedMatch().MembershipChanges(),"Seat, role or signal membership drifted"));
            Scenario.Isolated(() => Require(DeployedMatch().SignalCells(),"Stale signal grid or changed first emitter"));
            Scenario.Isolated(() => Require(DeployedMatch().EscortRows(),"Escort index changed guard order or retained a lost assignment"));
            Scenario.Isolated(() => DeployedMatch().RejectedCreation());
            Scenario.Isolated(() => MatchFixtures.Create(RidgeCapacity.Participants).RejectedCreation());
            Scenario.Isolated(() => Require(DeployedMatch().RosterEdges(),"Invalid, duplicate, gap, casualty or teardown lookup"));
            var game = FullStorageGame(CapacityRules(("fog",0)));
            using var history = Scenario.Record(game,2,1,seed:ScenarioRules.DefaultSeed);
            CapacityStart(game);
            game.FillStorage();
            Require(game.ActorMembership == (Limit.Contacts,Limit.Contacts) && game.RosterMatches(),
                "Capacity fixture did not index every deployed actor");
            var scan = CapacityReplay(history,game);
            scan.UseActorScan();
            long start=history.AbsoluteInputCount;
            int tick=game.Tick,commands=0;
            bool IsStop(int seat,int actor)
            {
                if(history.AbsoluteInputCount!=start+commands || history.InputCount==0) return false;
                var input=history.Input(history.InputCount-1);
                return input.Seat==seat && input.Tick==tick && input.Origin==InputOrigin.Player && input.Accepted &&
                    input.Order.Same(new Directive(Maneuver.Stop,actor));
            }
            for (int seat=0; seat<RidgeCapacity.PairedSeats; ++seat)
            {
                var view = game.View(seat);
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
                using var work=new Duel.OrderReads(game,scan);
#endif
                foreach (var actor in view.Units.Where(u => u.Seat == seat && RidgeStats.Mobile(u.Kind)))
                {
                    var order = new Directive(Maneuver.Stop,actor.Id);
                    Require(game.Apply(seat,order) && scan.Apply(seat,order), "Lost mobile order " + actor.Id);
                    ++commands;
                    Require(IsStop(seat,actor.Id), "Full roster journal omitted, reordered or changed stop " + actor.Id);
                    if(commands==1)
                        Require(!IsStop(1-seat,actor.Id), "Journal check accepted the other seat's directive");
                }
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
                Require(work.SharedPass(work.Rows) && !work.SharedPass(work.OracleRows),
                    $"Stop traversal, seat {seat}, indexed {work.Rows}, scan {work.OracleRows}");
                Console.WriteLine($"ROSTER stop seat={seat} indexedReads={work.Rows} scanReads={work.OracleRows}");
#endif
            }
            Require(commands == Limit.Walkers && scan.ActorMembership == (Limit.Contacts,0) &&
                scan.RosterMatches() && scan.SaveState().SequenceEqual(game.SaveState()), "Ordered scan diverged");
            Require(commands>0 && history.AbsoluteInputCount==start+commands,"Full roster journal count changed");
            Scenario.ObserveOutcome("dense-roster-orders",new { Rows=game.ActorMembership.Field,
                Commands=commands, Logged=history.AbsoluteInputCount-start, OracleRows=scan.ActorMembership.Field,
                OracleIndexed=scan.ActorMembership.Indexed });
            var branch = CapacityReplay(history,game);
            Require(branch.ActorMembership == game.ActorMembership && branch.RosterMatches(), "Failed index restoration");
            int id = Own(branch,0,Hull.Worker).Id;
            branch.StrikeSite(id);
            branch.Step();
            Require(branch.ActorMembership.Field == Limit.Contacts-1 && branch.RosterMatches() &&
                game.ActorMembership == (Limit.Contacts,Limit.Contacts) && game.RosterMatches(),
                "Branch casualty changed source or left a stale field entry");
            var rematch = CapacityGame(solo:false);
            CapacityStart(rematch);
            Require(rematch.ActorMembership.Indexed==0 && rematch.RosterMatches() &&
                game.ActorMembership.Field == Limit.Contacts, "New match reused old roster");
            Scenario.ObserveOutcome("roster-restore-loss-and-rematch",new { Source=game.ActorMembership.Field,
                Branch=branch.ActorMembership.Field, FreshIndexed=rematch.ActorMembership.Indexed });
            Console.WriteLine($"PASS roster index, sparse IDs, failed insertions, {Limit.Contacts} actors, " +
                $"{commands} same-tick orders, scan parity, restore, branch, casualty and fresh match");
        }
    }
}
