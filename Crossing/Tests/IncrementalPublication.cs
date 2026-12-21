#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void StageProjection(int id,bool pose,int heading)
        {
            using var edit=new Scenario.Edit(this);
            var actor=Find(id)!;
            if(pose) actor.Heading=heading;
            else
            {
                var orders=actor.Orders ??= new System.Collections.Generic.Queue<Directive>();
                orders.Clear();
                orders.Enqueue(new Directive(Maneuver.March,id,actor.MapX,actor.MapY,heading,OrderFlags.Append));
            }
        }
    }

    public static partial class DuelChecks
    {
        internal static void IncrementalPublication()
        {
            const int seats=RidgeCapacity.Participants,owner=3,recipient=5;
            var game=MatchFixtures.Create(seats,teamSize:seats/2,sight:true);
            Scenario.Audience(game);
            CommitRoster(game);
            int id=game.StageObservedTransfer(owner);
            var publish=game.WatchPublisher();

            void Check(DuelView[] cut)
            {
                for(int i=0;i<cut.Length;i++)
                {
                    var view=cut[i];
                    var direct=game.WatchReport(i-1);
                    var rows=view.Contacts;
                    Require(rows.Length==direct.Units.Length && view.Events.SequenceEqual(direct.Events) &&
                        view.EventSerial==direct.EventSerial && view.EffectsThrough==direct.EffectsThrough,
                        "Delta changed audience membership or event history");
                    for(int k=0;k<rows.Length;k++)
                    {
                        var row=rows[k];
                        Require(row.SharesPresentation(cut[0].ReportedContact(row.Id)!) &&
                            row.SameSighting(direct.Units[k]) && view.ReportedPosition(row.Id)==k &&
                            view.ReportedContact(row.Id)==row && (view.Reports(row) || !row.HasOwnerFacts),
                            "Stale identity, lookup, sighting or private facts");
                    }
                    Require(view.WatchCounts==direct.WatchCounts &&
                        (i==0 ? RidgeWatchWorkload.ObservationHash(view)==RidgeWatchWorkload.ObservationHash(direct) :
                            SeatPacket(view).SequenceEqual(SeatPacket(direct))),
                        "Incremental totals or serialized report diverged");
                    Require(!view.Selection.Materialized,"An indexed reader materialized an entire array");
                }
            }

            var first=publish();
            Check(first);
            int physical=first[0].Contacts.Length;
            int visible=first.Skip(1).Sum(v=>v.WatchCounts.Seen);
            Require(first[0].ProjectionWork==(physical,physical,0) && visible>0 &&
                first.Sum(v=>v.ProjectionWork.Stamps)==visible,"Cold projection work or sharing was not exercised");
            var original=first[1].ReportedContact(id)!;
            var privateBytes=SeatPacket(first[owner+1]);
            var held=first[owner+1].WithEvents(first[owner+1].Events);
            static void Blocked(Action overwrite)
            {
                try { overwrite(); }
                catch(InvalidOperationException) { return; }
                throw new InvalidOperationException("A published report accepted a write");
            }

            var worker=first[0].Units.First(c=>c.Kind==Hull.Worker);
            var own=first[worker.Seat+1];
            int index=own.ReportedPosition(worker.Id);
            var counts=own.WatchCounts;
            var lens=own.WithEvents(own.Events);
            Blocked(()=>lens.Contacts[index].Kind=Hull.Scout);
            Blocked(()=>own.Units[index]=original);
            Blocked(()=>worker.Detail=default);
            Blocked(()=>worker.Health--);
            Blocked(()=>worker.State=Work.Board);
            Blocked(()=>own.Units=Array.Empty<Contact>());
            Blocked(()=>lens.Seat=recipient);
            Blocked(()=>lens.HomePads[0]=-1);
            Blocked(()=>lens.Remaining[0]=-1);
            Blocked(()=>lens.Participants[0]=default);
            Blocked(()=>lens.Events=Array.Empty<BattleEvent>());
            var history=new[]{new BattleEvent { Source=worker.Id }};
            var withBatch=lens.WithEvents(history);
            history[0]=default;
            Blocked(()=>withBatch.Events[0]=default);
            var detached=own.Units.ToArray();
            detached[index]=original;
            Require(withBatch.Events[0].Source==worker.Id && lens.Contacts[index]==worker &&
                worker.Kind==Hull.Worker && own.WatchCounts==counts,
                "A detached array or lens edit escaped to shared storage");
            var synchronous=new RidgeWatch(game).Observe(worker.Seat);
            Blocked(()=>synchronous.Units[index]=original);
            Blocked(()=>synchronous.Contacts[index].Kind=Hull.Scout);

            var quiet=publish();
            Require(quiet[worker.Seat+1].WatchCounts==counts && quiet[0].ReportedContact(worker.Id)==worker &&
                quiet[worker.Seat+1].Units[index]==worker,"Held view poisoned a quiet owner or full count");
            Check(quiet);
            Require(quiet.All(v=>v.ProjectionWork==(0,0,0)),"Unchanged cut rebuilt viewer or owner data");
            for(int i=0;i<quiet.Length;i++)
            {
                var prior=first[i];
                var next=quiet[i];
                for(int n=0;n<next.Contacts.Length;n++)
                    Require(!next.Selection.ChangedSince(prior.Selection,n) &&
                        next.Contacts[n]==prior.Contacts[n],"Quiet row was republished");
            }

            // Same id, kind, seat and cell, with a fresh roster attachment.
            game.StageObservedTransfer(owner,id);
            var replaced=publish();
            Check(replaced);
            Require(replaced[0].ProjectionWork==(1,1,0) &&
                !replaced[0].ReportedContact(id)!.SharesPresentation(quiet[0].ReportedContact(id)!),
                "ID reuse did not invalidate both public and private sources");
            int slot=replaced[0].ReportedPosition(id);
            Require(replaced[0].Selection.ChangedSince(quiet[0].Selection,slot) &&
                replaced[0].ReportedContact(id)!=quiet[0].ReportedContact(id) &&
                replaced[0].ReportedContact(id)==replaced[owner+1].ReportedContact(id),
                "A recycled slot retained an earlier owner's row");

            game.StageObservedTransfer(recipient,id);
            var transferred=publish();
            Check(transferred);
            Require(transferred[1].ReportedContact(id)!.Seat==recipient &&
                transferred[1].ReportedContact(id)!.Sighting!=original.Sighting &&
                transferred[recipient+1].ReportedContact(id)!.HasOwnerFacts &&
                transferred[owner+1].ReportedContact(id)?.HasOwnerFacts!=true &&
                transferred[0].Selection.ChangedSince(first[0].Selection,0),
                "An old base token or recipient disclosed a transferred plan");

            // Exercise production queue capture. A second order has the
            // same queue length, coordinates and actor, only heading changes.
            game.StageProjection(id,false,0);
            var order=publish();
            Check(order);
            game.StageProjection(id,false,1);
            var revision=publish();
            Check(revision);
            var assigned=revision[recipient+1].ReportedContact(id)!;
            Require(revision[0].ProjectionWork==(0,1,0) && revision.All(v=>v.ProjectionWork.Stamps==0) &&
                order[recipient+1].ReportedContact(id)!.Orders.Single().Heading==0 &&
                assigned.Orders.Single().Heading==1 && revision[1].ReportedContact(id)==order[1].ReportedContact(id),
                "Private queue update rebuilt public data or rewrote a held order");
            Blocked(()=>assigned.Orders[0]=default);
            Blocked(()=>assigned.Orders=Array.Empty<Directive>());
            var jobs=new[]{new Job { Id=id }};
            var producer=new Contact { Jobs=jobs };
            producer.Close();
            jobs[0]=default;
            Blocked(()=>producer.Jobs[0]=default);
            Require(producer.Jobs[0].Id==id,"A job queue retained writable source storage");
            game.StageProjection(id,true,assigned.Heading==0 ? 1 : 0);
            var rotated=publish();
            Check(rotated);
            var current=rotated[recipient+1].ReportedContact(id)!;
            Require(rotated[0].ProjectionWork==(1,0,0) && rotated[1].ProjectionWork.Stamps==1 &&
                current.Heading!=assigned.Heading && current.SharesPrivate(assigned) && current.Orders==assigned.Orders,
                "A visible pose edit dropped, or recomputed, the authorized order");
            var fork=current.Fork();
            fork.Health--;
            Require(fork.Health!=current.Health && !fork.SharesPresentation(current),
                "An independent edit reached a shared presentation");

            // Readers may retain a lens, index or detached last batch through
            // arbitrarily many writer reuses. Race access to the same sealed rows.
            Parallel.For(0,seats,_=>
            {
                Require(held.Units==first[owner+1].Units && held.ReportedContact(id)!.Seat==owner &&
                    privateBytes.SequenceEqual(SeatPacket(held)),"Held generation was overwritten");
            });
            bool rejected=false;
            try { held.EditContact(0,true); }
            catch(InvalidOperationException) { rejected=true; }
            Require(rejected && first[1].ReportedContact(id)==original,"Edited a sealed selection");

            // Changing private instructions or a disclosure fence alone must
            // invalidate reuse even when position and identity are unchanged.
            var scratch=new Contact { Id=id, Seat=owner, Orders=new[]{new Directive(Maneuver.Stop,id)} };
            var old=scratch.Seal(null);
            scratch.Orders=new[]{new Directive(Maneuver.March,id)};
            var altered=scratch.Seal(old);
            Require(altered!=old && old.Orders[0].Action==Maneuver.Stop,"Order-only change reused old payload");
            scratch.SeenAfter++;
            Require(scratch.Seal(altered)!=altered,"Ignored a changed sighting fence");
            Console.WriteLine("PASS incremental Watch, cold and repeated cuts, exact private packets, recycling and retained readers");
        }
    }
}
