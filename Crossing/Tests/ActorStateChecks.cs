#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        private static Stack<(int X,int Y)> StagedTurns() => new(new[] { (9,13), (8,11), (3,7) });

        // Compare the owned route against the archive's path grammar.
        // A round trip alone cannot catch a reversal in both directions.
        internal static void CheckActorPathCodec()
        {
            var source=new Unit(1,0,Hull.Scout,0,0,Side.FarShore);
            var target=new Unit(1,0,Hull.Scout,0,0,Side.FarShore);
            void Check(Stack<(int X,int Y)>? plan)
            {
                source.SetPath(plan);
                var row=source.ArchiveReport();
                using var emitted=new MemoryStream();
                using(var output=new BinaryWriter(emitted)) Unit.Route.Transfer(new MatchStream(output),source,ref row);
                using var expected=new MemoryStream();
                using(var output=new BinaryWriter(expected)) new MatchStream(output).Path(plan);
                var bytes=expected.ToArray();
                if(!bytes.SequenceEqual(emitted.ToArray()))
                    throw new InvalidOperationException("Actor route changed the saved point sequence.");

                using var input=new BinaryReader(new MemoryStream(bytes));
                var decoded=target.ArchiveReport();
                Unit.Route.Transfer(new MatchStream(input),target,ref decoded);
                target.RestoreReport(decoded);
                var path=target.Path;
                if(input.BaseStream.Position!=input.BaseStream.Length ||
                    (plan==null ? path!=null : path==null || !path.OwnedBy(target) || !path.SequenceEqual(plan)))
                    throw new InvalidOperationException("Actor route lost its owner, presence or order.");
            }

            Check(null);
            Check(new());
            Check(new Stack<(int X,int Y)>(new[]{(2,3)}));
            Check(StagedTurns());
            var words=StagedTurns().ToArray();
            source.SetPreparedPath(words);
            words[0]=default;
            var saved=source.Path!.ToArray();
            saved[0]=default;
            if(!source.Path!.SequenceEqual(StagedTurns())) throw new InvalidOperationException("Route borrowed scratch");
            var reused=source.Path!;
            reused.Clear();
            reused.Push((1,2));
            reused.Push((3,4));
            reused.Pop();
            if(reused.Peek()!=(1,2)) throw new InvalidOperationException("Inline goal overwritten");
            source.SetPreparedPath(StagedTurns().ToArray());
            var held=target.Path;
            try
            {
                target.RestoreReport(source.ArchiveReport());
                throw new InvalidOperationException("Accepted another actor's writable route.");
            }
            catch(InvalidOperationException error) when(error.Message=="Foreign actor route.") { }
            if(target.Path!=held) throw new InvalidOperationException("Rejected route replaced the decoded path.");
            Check(null);
        }

        // Replace only the actor graph at the same tick. The rest of the
        // match is untouched, so subsequent real orders exercise every link.
        internal byte[] ActorBytes()
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            ActorState(new MatchStream(writer));
            writer.Flush();
            return bytes.ToArray();
        }

        internal void ReadActorBytes(byte[] bytes)
        {
            using var reader = new BinaryReader(new MemoryStream(bytes));
            ActorState(new MatchStream(reader));
            if (reader.BaseStream.Position != bytes.Length) throw new InvalidDataException("Extra actor rows.");
        }

        internal bool ReplaceActors()
        {
            var original = units.ToArray();
            var bytes = ActorBytes();
            if (!original.SequenceEqual(units) || !ActorBytes().SequenceEqual(bytes)) return false;
            ReadActorBytes(bytes);
            return !original.Intersect(units).Any() && ActorBytes().SequenceEqual(bytes) &&
                units.Count(u=>u.Room!=null)==quarters.Count &&
                quarters.All(q => Find(q.Host.Id) == q.Host && q.Host.Room==q && q.Guests.All(g => Find(g.Crew.Id) == null)) &&
                houseLifts.All(h => Find(h.Mover.Id) == h.Mover &&
                    Find(h.Lot.Id) == (h.Mover.Detail.Load == 0 ? h.Lot : null)) &&
                clinicFeeds.SelectMany(x => x).All(p => Find(p.Site.Id) == p.Site);
        }

        private void CheckRestoredActorOrigin(Unit actor)
        {
            if(!actor.Detached || Find(actor.Id)!=null)
                throw new InvalidOperationException("Origin control needs a detached actor.");
            var foreign=new ActorRoster(SeatCount);
            var version=units.MembershipVersion;
            try
            {
                try
                {
                    foreign.Add(actor);
                    throw new InvalidOperationException("Accepted a restored actor from another world.");
                }
                catch(InvalidOperationException e) when(e.Message=="Wrong actor origin.") { }
                if(foreign.Count!=0 || foreign.MembershipVersion!=0 || units.MembershipVersion!=version ||
                    !actor.Detached || Find(actor.Id)!=null)
                    throw new InvalidOperationException("Origin refusal changed actor membership.");
            }
            finally { foreign.Hot.Close(); }
        }

        internal void CheckRestoredGuestOrigin(int host,int guest) =>
            CheckRestoredActorOrigin(quarters.Single(q=>q.Host.Id==host).Guests.Single(g=>g.Crew.Id==guest).Crew);

        internal void CheckRestoredDonorOrigin(int host,int ticket)
        {
            foreach(var job in Find(host)!.Training)
            {
                if(job.Id!=ticket || job.Donor==null) continue;
                CheckRestoredActorOrigin(job.Donor);
                return;
            }
            throw new InvalidOperationException("Origin control needs a restored refit donor.");
        }

        internal void CheckRestoredPackedOrigin(int mover,int lot) =>
            CheckRestoredActorOrigin(houseLifts.Single(lift=>lift.Mover.Id==mover && lift.Lot.Id==lot).Lot);

        internal void CheckSavedWorkerMode(int workerId,int clinicId,List<string> accepted)
        {
            var state=SaveState();
            var ground=CheckpointTerrain.DepositGround();
            var restored=RestoreState(state,Scale,ground);
            var expected=new FieldDetail { Mode=FieldOp.Service,Target=clinicId };
            if(restored.Find(workerId)?.Detail.Equals(expected)!=true || !state.SequenceEqual(restored.SaveState()))
                throw new InvalidOperationException("Saved clinic assignment lost its worker or changed the checkpoint.");

            // Locate the genuine assignment and change only its discriminator.
            int at=SavedPart(state,SavedWords((int)FieldOp.Service,clinicId,0,0,0,0,0,0,0,0,0,0,0));
            foreach(var mode in new[]{FieldOp.Pack,FieldOp.StandDown})
            {
                var wrong=state.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(wrong.AsSpan(at),(int)mode);
                RejectSavedActorState(wrong,"Invalid saved field assignment.",$"Worker {mode}",accepted,ground);
            }
        }

        internal void CheckSavedPackedTrainingClocks(int mover,int lot)
        {
            var site=houseLifts.Single(lift=>lift.Mover.Id==mover && lift.Lot.Id==lot).Lot;
            var ground=CheckpointTerrain.DepositGround();
            if(site.Training.Count!=0 || site.QueueTicks!=0 || site.DeployTicks!=0)
                throw new InvalidOperationException("Packed site control must start without work or a paid ticket.");
            try
            {
                foreach(var (work,deploy) in new[]{(1,0),(0,1)})
                {
                    site.QueueTicks=work;
                    site.DeployTicks=deploy;
                    RejectSavedActorState(SaveState(),"Invalid saved training countdown.",
                        $"packed site training countdown ({work}, {deploy})",ground:ground);
                }
            }
            finally
            {
                site.QueueTicks=0;
                site.DeployTicks=0;
            }
        }

        private static byte[] SavedWords(params int[] words)
        {
            var bytes=new byte[words.Length*sizeof(int)];
            for(int i=0;i<words.Length;i++)
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i*sizeof(int)),words[i]);
            return bytes;
        }

        private static int SavedPart(ReadOnlySpan<byte> bytes,ReadOnlySpan<byte> part)
        {
            int at=bytes.IndexOf(part);
            if(at<0 || bytes.Slice(at+1).IndexOf(part)>=0)
                throw new InvalidOperationException("Saved fixture marker is missing or ambiguous.");
            return at;
        }

        private static int SavedActorOffset(byte[] bytes,Unit actor,int start,int end) =>
            start+SavedPart(bytes.AsSpan(start,end-start),SavedWords(
                actor.Id,actor.Seat,(int)actor.Kind,actor.Heading,actor.PlannedHeading,actor.SpanFarY));

        // A short HQ identity can also occur across adjacent words in a
        // different actor. Match through physical stats, before profile refs.
        private int FieldOffset(byte[] state, Unit actor)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            new ActorTable(new MatchStream(writer),this).RosterEntry(actor);
            writer.Flush();
            return SavedPart(state,bytes.ToArray().AsSpan(0,128));
        }

        private void RejectSavedActorState(byte[] bytes,string expected,string subject,
            List<string>? unexpectedlyAccepted=null,RidgeMap? ground=null)
        {
            // Only the immutable origin is shared. The reader checks the
            // recorded origin and rebuilds every actor and occupied layer.
            try { _=RestoreState(bytes,Scale,ground); }
            catch(InvalidDataException error) when(error.Message==expected) { return; }
            if(unexpectedlyAccepted!=null) { unexpectedlyAccepted.Add(subject); return; }
            throw new InvalidOperationException($"Restored an invalid saved {subject}.");
        }

        internal void CheckSavedRoomCapacity(int hostId,string setting,int capacity,int guestCount,
            string expected,List<string> unexpectedlyAccepted)
        {
            int key=RidgeConfig.IndexOf(setting);
            if(Config[key]!=capacity || !Config.TrySet(key,capacity-1,out var smaller))
                throw new InvalidOperationException("Wrong capacity boundary setup.");
            byte[] state=SaveState();
            var valid=RestoreState(state,Scale);
            var guests=valid.Find(hostId)?.Room?.Guests;
            if(guests==null || guests.Count!=guestCount || !state.SequenceEqual(valid.SaveState()))
                throw new InvalidOperationException("Saved capacity control lost its exact passengers.");

            // Keep the genuine actor graph and change only the immutable
            // setup row and its digest. One additional place is required.
            int setup=SavedPart(state,SavedWords(Enumerable.Range(0,RidgeConfig.Count).Select(i=>Config[i]).ToArray()));
            var digest=state.AsSpan(setup+RidgeConfig.Count*sizeof(int),sizeof(int));
            if(BinaryPrimitives.ReadInt32LittleEndian(digest)!=Config.Hash)
                throw new InvalidOperationException("Wrong saved setup marker.");
            BinaryPrimitives.WriteInt32LittleEndian(state.AsSpan(setup+key*sizeof(int)),smaller[key]);
            BinaryPrimitives.WriteInt32LittleEndian(digest,smaller.Hash);
            RejectSavedActorState(state,expected,setting,unexpectedlyAccepted,valid.CheckpointTerrain.DepositGround());
        }

        private static int SavedHealth(byte[] state,int position,Unit actor)
        {
            var row=actor.ArchiveRow();
            var prefix=SavedWords(row.Maximum,row.Damage,row.Speed,row.Range,row.Period,
                actor.BasisHealth,actor.BasisMax,actor.LastScaledHealth,actor.LastScaledMax,row.Health);
            return position+SavedPart(state.AsSpan(position),prefix)+prefix.Length-sizeof(int);
        }

        internal void CheckRetiredLift(byte[] state,int id,int other,int far)
        {
            var lift=houseLifts.Single();
            var truck=lift.Mover;
            if(truck.Id!=id) throw new InvalidOperationException("Wrong retained carrier.");
            if(Find(id)!=null || truck.Health>0 || truck.Crew?.Info.Members!=0 || !truck.Detail.Returning)
                throw new InvalidOperationException("Wrong reverse lift casualty state.");
            var ground=CheckpointTerrain.DepositGround();
            var restored=RestoreState(state,Scale,ground);
            var retained=restored.houseLifts.Single().Mover;
            if(retained.Id!=id || retained.Health>0 || !retained.Detail.Returning)
                throw new InvalidOperationException("Restore lost its retained carrier.");
            void RefuseAttachment(ActorRoster roster)
            {
                ulong version=roster.MembershipVersion;
                try
                {
                    roster.Add(retained);
                    throw new InvalidOperationException("Accepted a retired carrier.");
                }
                catch(InvalidOperationException e) when(e.Message==$"Invalid or duplicate actor {id}.") { }
                if(roster.MembershipVersion!=version || roster.Lookup(id)!=null)
                    throw new InvalidOperationException("Retired carrier refusal changed membership.");
            }
            RefuseAttachment(restored.units);
            var foreign=new ActorRoster(SeatCount);
            try { RefuseAttachment(foreign); }
            finally { foreign.Hot.Close(); }
            if(!state.SequenceEqual(restored.SaveState()))
                throw new InvalidOperationException("Retired carrier refusal changed the checkpoint.");
            int offset=SavedActorOffset(state,truck,0,state.Length);
            var revived=state.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(revived.AsSpan(SavedHealth(state,offset,truck)),1);
            RejectSavedActorState(revived,"Invalid retired lift carrier.","revived lift carrier",ground:ground);

            // The one live site is referenced after the retired truck row.
            // Duplicate both references, keeping the exact paid work and
            // leaving the independently observed field roster unchanged.
            int count=offset-sizeof(int);
            if(BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(count))!=1)
                throw new InvalidOperationException("Wrong lift count in the reverse fixture.");
            var before=lift.Before;
            int site=offset+SavedPart(state.AsSpan(offset),SavedWords(
                -lift.Lot.Id,(int)before.Mode,before.Target,before.Left,before.Total,before.Charge));
            // The current FieldDetail payload has 15 Int32 values and four flags.
            int tail=site+sizeof(int)+15*sizeof(int)+4*sizeof(byte);
            var duplicate=state.AsSpan(0,tail).ToArray().Concat(SavedWords(-id)).Concat(state.AsSpan(site,tail-site).ToArray())
                .Concat(state.AsSpan(tail).ToArray()).ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(duplicate.AsSpan(count),2);
            RejectSavedActorState(duplicate,"Duplicate lift carrier.","duplicate carrier",ground:ground);

            // Reuse an already retired ID for a distinct, complete second
            // definition. Both trucks would now own the same live yard.
            if(other==id || Find(other)!=null) throw new InvalidOperationException("Expected a retired test ID.");
            var shared=state.AsSpan(0,tail).ToArray().Concat(state.AsSpan(offset,tail-offset).ToArray())
                .Concat(state.AsSpan(tail).ToArray()).ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(shared.AsSpan(count),2);
            BinaryPrimitives.WriteInt32LittleEndian(shared.AsSpan(tail),other);
            RejectSavedActorState(shared,"Duplicate lift site.","duplicate lifted site",ground:ground);

            // A valid yard starts online. Both handoff and reversal restore
            // this original detail, so an offline or busy image strands it.
            var invalidOrigin=state.ToArray();
            int detail=site+sizeof(int);
            int offline=tail-2*sizeof(int)-2*sizeof(byte); // Before.Offline, Returning, SurveyX, SurveyY
            if(before.Offline || state[offline]!=0)
                throw new InvalidOperationException("Expected an available original yard.");
            invalidOrigin[offline]=1;
            // Keep an original cold load of the changed lift origin.
            RejectSavedActorState(invalidOrigin,"Invalid saved lift origin.","offline origin");
            foreach(var mode in new[]{FieldOp.Pack,FieldOp.Service,FieldOp.Deploy})
            {
                invalidOrigin=state.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(invalidOrigin.AsSpan(detail),(int)mode);
                RejectSavedActorState(invalidOrigin,"Invalid saved lift origin.","busy origin",ground:ground);
            }

            var accepted=new List<string>();
            var orphan=state.AsSpan(0,offset).ToArray().Concat(state.AsSpan(tail).ToArray()).ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(orphan.AsSpan(count),0);
            RejectSavedActorState(orphan,"Packing actor has no saved lift.","unclaimed yard",accepted,ground);

            // Identity and seat still agree when the wrong operation is named.
            byte[] WrongLink(Unit actor,int index,int value)
            {
                var d=actor.Detail;
                int at=SavedPart(state,SavedWords((int)d.Mode,d.Target,d.Left,d.Total,d.Charge,d.Partner,
                    d.Load,d.OriginX,d.OriginY,d.Destination,d.Health,d.Maximum,(int)d.Payload));
                var result=state.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at+index*sizeof(int)),value);
                return result;
            }
            if(LiftCrane(truck.Seat,far) is not Unit remote || AtHook(lift.Lot,remote))
                throw new InvalidOperationException("Expected a live crane beyond hook reach.");
            RejectSavedActorState(WrongLink(truck,5,far),"Invalid lift origin crane.","remote origin crane",accepted);
            RejectSavedActorState(WrongLink(truck,1,other),"Invalid packing relationship.","swapped mover target",accepted,ground);
            RejectSavedActorState(WrongLink(lift.Lot,5,other),"Invalid packing relationship.","swapped yard partner",accepted,ground);

            // Move the original living site from the roster to the lift.
            // Its identity, type, partner and complete operation all survive.
            int actorTable=SavedPart(state,ActorBytes().AsSpan(0,64));
            int begin=FieldOffset(state,lift.Lot);
            using var storage=new MemoryStream();
            using(var writer=new BinaryWriter(storage,System.Text.Encoding.UTF8,true))
                new ActorTable(new MatchStream(writer),this).RosterEntry(lift.Lot);
            var row=storage.ToArray();
            int end=begin+row.Length;
            if(!(actorTable<begin && end<offset) || !state.AsSpan(begin,row.Length).SequenceEqual(row))
                throw new InvalidOperationException("Missing active yard row.");
            var detached=state.AsSpan(0,begin).ToArray().Concat(state.AsSpan(end,site-end).ToArray())
                .Concat(row).Concat(state.AsSpan(site+sizeof(int)).ToArray()).ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(detached.AsSpan(actorTable),units.Count-1);
            RejectSavedActorState(detached,"Invalid packing relationship.","detached active yard",accepted,ground);
            if(accepted.Count!=0) throw new InvalidOperationException("Restored "+string.Join(", ",accepted));
        }

        internal void CheckSavedRefitTerms(int producerId,List<string> unexpectedlyAccepted)
        {
            var producer=Find(producerId)!;
            var job=producer.Training.Peek();
            var donor=job.Donor!;
            byte[] state=SaveState();
            int ticket=SavedPart(state,SavedWords(job.Id,(int)job.Kind,job.Duration,job.Alloy,job.Rare,job.DeployTicks));
            int donorRow=SavedActorOffset(state,donor,ticket,state.Length);
            if(!job.Returning || job.Kind!=Hull.Worker || job.Alloy!=0 || job.Rare!=0 ||
                donor.Kind!=Hull.Patrol || donorRow!=ticket+6*sizeof(int)+sizeof(byte))
                throw new InvalidOperationException("Wrong returning refit control.");
            var ground=CheckpointTerrain.DepositGround();
            // Both clocks are already zero on a returning donor. Only the
            // paid term distinguishes this invalid ticket from a legal hold.
            var noTerm=state.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(noTerm.AsSpan(ticket+2*sizeof(int)),0);
            RejectSavedActorState(noTerm,"Invalid training ticket.","zero refit duration",unexpectedlyAccepted,ground);

            foreach(var (offset,value,subject) in new[]
            {
                (SavedHealth(state,donorRow,donor),0,"dead refit donor"),
                (SavedHealth(state,donorRow,donor),donor.Maximum+1,"overfull refit donor"),
                (ticket+sizeof(int),(int)Hull.Scout,"refit product"),
                (ticket+3*sizeof(int),1,"refit alloy"),
                (ticket+4*sizeof(int),1,"refit rare payment"),
                (donorRow+2*sizeof(int),(int)Hull.Thimble,"refit donor hull")
            })
            {
                var changed=state.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(offset),value);
                RejectSavedActorState(changed,"Invalid saved refit ticket.",subject,unexpectedlyAccepted,ground);
            }
        }

        internal void CheckShelterPhaseBytes(int hostId,Action settle)
        {
            var host=Find(hostId)!;
            var ground=CheckpointTerrain.DepositGround();
            byte[]? beforeRetirement=null, afterRetirement=null;
            void Observe(RidgePhase phase)
            {
                if(host.Health>0) return;
                if(phase==RidgePhase.Features && ReferenceEquals(Find(hostId),host))
                    beforeRetirement=PhaseBytes();
                if(phase==RidgePhase.Shelter && Find(hostId)==null)
                    afterRetirement=PhaseBytes();
            }
            PhaseChanged+=Observe;
            try { settle(); }
            finally { PhaseChanged-=Observe; }
            if(beforeRetirement==null || afterRetirement==null)
                throw new InvalidOperationException("Missing diagnostic shelter casualty boundaries.");
            RejectSavedActorState(beforeRetirement,"Invalid saved shelter host.","unsettled field casualty",ground:ground);
            RejectSavedActorState(afterRetirement,"Invalid crew summary.","unsettled retired casualty",ground:ground);
        }

        internal void CheckSavedRoomAdmission(int hostId,int guestId,int bystanderId,List<string> unexpectedlyAccepted)
        {
            var host=Find(hostId)!;
            var guest=host.Room!.Guests.Single().Crew;
            var bystander=Find(bystanderId)!;
            if(guest.Id!=guestId || bystander.Seat!=host.Seat || bystander.Kind!=Hull.Patrol ||
                guest.Kind!=Hull.Worker || quarters.Count!=1) throw new InvalidOperationException("Wrong shelter control.");

            byte[] state=SaveState();
            var ground=CheckpointTerrain.DepositGround();
            // The first 64 bytes precede any profile reference in the row.
            int actorTable=SavedPart(state,ActorBytes().AsSpan(0,64));
            if(BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(actorTable))!=units.Count)
                throw new InvalidOperationException("Wrong saved field roster count.");
            int guestRow=SavedActorOffset(state,guest,actorTable,state.Length);
            // Room list count, host reference, guest list count, first guest row.
            int reference=guestRow-2*sizeof(int);
            if(!state.AsSpan(reference-sizeof(int),3*sizeof(int)).SequenceEqual(SavedWords(1,-hostId,1)))
                throw new InvalidOperationException("Wrong saved shelter host marker.");

            int health=SavedHealth(state,guestRow,guest);
            foreach(int value in new[]{0,guest.Maximum+1})
            {
                var invalid=state.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(health),value);
                RejectSavedActorState(invalid,"Invalid saved shelter guest.","passenger health "+value,unexpectedlyAccepted,ground);
            }

            var wrongGuest=state.ToArray();
            // Both are supported mobile hulls on Far Shore and have the same crew complement.
            BinaryPrimitives.WriteInt32LittleEndian(wrongGuest.AsSpan(guestRow+2*sizeof(int)),(int)Hull.Thimble);
            RejectSavedActorState(wrongGuest,"Invalid saved shelter guest.","passenger type",ground:ground);

            var wrongHost=state.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(wrongHost.AsSpan(reference),-bystanderId);
            RejectSavedActorState(wrongHost,"Invalid saved shelter host.","deployed host type",ground:ground);

            // Move the same complete, living HQ definition out of the roster
            // and into the room. Identity, seat, role and passenger all agree.
            int rank=Array.IndexOf(units.ToArray(),host);
            if(rank<0 || rank+1==units.Count) throw new InvalidOperationException("Missing HQ row boundary.");
            int begin=FieldOffset(state,host);
            int end=FieldOffset(state,units[rank+1]);
            if(!(actorTable<begin && begin<end && end<reference))
                throw new InvalidOperationException("Misordered HQ row boundary.");
            var detached=state.AsSpan(0,begin).ToArray().Concat(state.AsSpan(end,reference-end).ToArray())
                .Concat(state.AsSpan(begin,end-begin).ToArray()).Concat(state.AsSpan(reference+sizeof(int)).ToArray())
                .ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(detached.AsSpan(actorTable),units.Count-1);
            RejectSavedActorState(detached,"Invalid saved shelter host.","detached HQ identity",ground:ground);

            var valid=RestoreState(state,Scale);
            if(valid.Find(hostId)?.Room?.Guests.Single().Crew.Id!=guestId || valid.Find(guestId)!=null ||
                !state.SequenceEqual(valid.SaveState())) throw new InvalidOperationException("Saved shelter changed its lawful owner.");
        }

        internal Duel CheckSavedTrainingAdmission(int producerId)
        {
            var producer=Find(producerId)!;
            var job=producer.Training.Peek();
            if(producer.Kind!=Hull.Base || sides[producer.Seat]!=Side.Custodians || job.Kind!=Hull.Worker ||
                job.Alloy<=0 || job.Donor!=null) throw new InvalidOperationException("Wrong paid job control.");
            byte[] state=SaveState();
            var ground=CheckpointTerrain.DepositGround();
            int kind=SavedPart(state,SavedWords(job.Id,(int)job.Kind,job.Duration,job.Alloy,job.Rare,job.DeployTicks))+sizeof(int);
            foreach(var hull in new[]{Hull.Ferry,Hull.Thimble})
            {
                // Ferry belongs to either faction but requires a Dock.
                // Thimble fits an HQ but is specific to Far Shore.
                var changed=state.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(kind),(int)hull);
                RejectSavedActorState(changed,"Invalid saved training producer or hull.",$"HQ training ticket for {hull}",ground:ground);
            }
            return RestoreState(state,Scale,ground);
        }

        internal void CheckRoomLifetime()
        {
            var host=units.First(u=>u.Kind==Hull.Base);
            var room=new Quarters(host);
            quarters.Add(room);
            try
            {
                _=new Quarters(host);
                throw new InvalidOperationException("Accepted duplicate shelter host");
            }
            catch(InvalidDataException) { }
            if(host.Room!=room) throw new InvalidOperationException("Duplicate room replaced an occupant");
            ShelterStep();
            if(host.Room!=null || quarters.Count!=0) throw new InvalidOperationException("Closed shelter stayed attached");
            quarters.Add(new Quarters(host) { Hold=true });
            if(!ReplaceActors()) throw new InvalidOperationException("Reopened shelter lost on restore");
        }

        // Staged private state never represented by a seat packet.
        internal bool ActorMemoryFixture()
        {
            var worker = units.First(u => u.Kind == Hull.Worker);
            CrewCredit(worker);
            worker.Health = worker.Maximum / 2;
            CrewDamage(worker);
            worker.Health = worker.Maximum;
            CrewRepair(worker);
            var crew = worker.Crew!;
            var stations = Enumerable.Range(0, crew.Capacity).Select(i => crew.Station(i)).ToArray();
            var site = RidgeAdd(1, Hull.Clinic, (0, 0));
            clinicFeeds[1].Add(new ClinicFeed { Site = site, Staffed = true, Charge = 3, Partner = 2 });
            worker.X += 0.123456789;
            worker.Y -= 0.987654321;
            worker.Stats = worker.SiteTerms = worker.RepairTerms = Config;
            worker.SetPath(StagedTurns());
            site.SetPath(new Stack<(int, int)>());
            units[0].SetPath(null);
            if (!ReplaceActors()) return false;
            var restored = Find(worker.Id)!;
            bool preserved=restored.X == worker.X && restored.Y == worker.Y &&
                restored.Stats != null && restored.Stats == restored.RepairTerms && restored.Stats == restored.SiteTerms &&
                restored.Path!.SequenceEqual(worker.Path!) && Find(site.Id)!.Path?.Count == 0 && units[0].Path == null &&
                restored.Crew != crew && restored.Crew!.Info.Equals(crew.Info) && crew.Info.Replacements > 0 &&
                stations.Distinct().Count() > 1 && stations.SequenceEqual(
                    Enumerable.Range(0, crew.Capacity).Select(i => restored.Crew.Station(i)));
            if(preserved) CheckClinicFeedArchive(Find(site.Id)!);
            return preserved;
        }

        private void CheckClinicFeedArchive(Unit clinic)
        {
            var plan=clinicFeeds[clinic.Seat].Single();
            if(!ReferenceEquals(plan.Site,clinic) || clinic.Health<=0)
                throw new InvalidOperationException("Live allocation did not resolve to the field clinic.");

            // Keep the production archive and issued actor unchanged. Move
            // just the clinic's definition from the roster to its feed.
            var state=ActorBytes();
            using var storage=new MemoryStream();
            using(var writer=new BinaryWriter(storage,System.Text.Encoding.UTF8,true))
                new ActorTable(new MatchStream(writer),this).RosterEntry(clinic);
            var row=storage.ToArray();
            int start=SavedPart(state,row);
            int end=start+row.Length;
            var reference=SavedWords(-clinic.Id).Concat(new[]{plan.Staffed ? (byte)1 : (byte)0})
                .Concat(SavedWords(plan.Charge,plan.Partner)).ToArray();
            int feed=end+SavedPart(state.AsSpan(end),reference);
            int count=feed-sizeof(int), firstSeat=count-sizeof(int), after=feed+reference.Length;
            if(clinic.Seat!=1 || BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(firstSeat))!=0 ||
                BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(count))!=1)
                throw new InvalidOperationException("Expected a single clinic allocation for the second seat.");

            var detached=state.AsSpan(0,start).ToArray().Concat(state.AsSpan(end,feed-end).ToArray())
                .Concat(row).Concat(state.AsSpan(feed+sizeof(int)).ToArray()).ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(detached,units.Count-1);
            Refuse(detached,"Invalid clinic site.");

            var duplicate=state.AsSpan(0,after).ToArray().Concat(reference).Concat(state.AsSpan(after).ToArray()).ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(duplicate.AsSpan(count),2);
            Refuse(duplicate,"Duplicate clinic allocation.");

            var wrongSeat=state.AsSpan(0,firstSeat).ToArray().Concat(SavedWords(1)).Concat(reference)
                .Concat(SavedWords(0)).Concat(state.AsSpan(after).ToArray()).ToArray();
            Refuse(wrongSeat,"Clinic allocation belongs to another seat.");

            void Refuse(byte[] archive,string reason)
            {
                try { ReadActorBytes(archive); }
                catch(InvalidDataException e) when(e.Message==reason)
                {
                    ReadActorBytes(state);
                    return;
                }
                throw new InvalidOperationException("Restored an invalid clinic allocation: "+reason);
            }
        }
    }

    public static partial class DuelChecks
    {
        internal sealed record ActorStateBunksInputs(int Home,int Worker,int Patrol);
        internal sealed record ActorStateFerryInputs(int Ferry,int Heavy,int ExitX,int ExitY);
        internal sealed record ActorStateLandAdmissionInputs(int Home,int Worker,int Bystander);

        private static Duel OpenActorState(RidgeConfig? config=null)
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,survey:survey);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady,"Deployment readiness");
            return game;
        }

        internal static (Duel Game,ActorStateBunksInputs Inputs) AuthorActorStateBunks()
        {
            const int capacity=2;
            var d=OpenActorState(Preset((GridField("bunks"),capacity)));
            int home=Own(d,0,Hull.Base).Id;
            Order(d,0,Maneuver.HoldPost,home,1);
            foreach(var (kind,count) in new[]{(Hull.Worker,1),(Hull.Patrol,2)})
            {
                int actor=Own(d,0,kind).Id;
                d.StageDoor(home,actor,count-1);
                Order(d,0,Maneuver.Shelter,actor,home);
                Until(d,Rate*4,()=>d.View(0).Residents.Length==count,"Full inland shelter");
            }
            var guests=d.View(0).Residents;
            return (d,new ActorStateBunksInputs(home,guests.Single(r=>r.Kind==Hull.Worker).Id,
                guests.Single(r=>r.Kind==Hull.Patrol).Id));
        }

        internal static bool AtActorStateBunksCut(Duel game,ActorStateBunksInputs inputs)
        {
            var view=game.View(0);
            return game.AllActiveSeatsReady && !game.Solo && !game.Paused && game.Config.Bunks==2 &&
                view.ReportedContact(inputs.Home) is { Seat:0,Kind:Hull.Base,HoldPost:true } &&
                view.Residents.Length==2 &&
                view.Residents.Any(r=>r.Id==inputs.Worker && r.Host==inputs.Home && r.Kind==Hull.Worker && !r.Leaving) &&
                view.Residents.Any(r=>r.Id==inputs.Patrol && r.Host==inputs.Home && r.Kind==Hull.Patrol && !r.Leaving);
        }

        private static void CheckActorBunks()
        {
            var (game,inputs)=Scenario.Situation.Load<ActorStateBunksInputs>("actor-state-bunks",startGameplay:false);
            var unexpectedlyAccepted=new List<string>();
            game.CheckSavedRoomCapacity(inputs.Home,"bunks",2,2,"Invalid collection size in match data.",unexpectedlyAccepted);
            RequireMalformedRefusals(unexpectedlyAccepted);
        }

        internal static (Duel Game,ActorStateFerryInputs Inputs) AuthorActorStateFerry()
        {
            var chart=Scenario.Situation.Proposals(RidgeMap.Generate(68231,false));
            var d=PortTrial(chart,0,2);
            var beach=FleetLanding(d.View(0).Layout,0);
            int ferry=d.FleetActor(0,Hull.Ferry,beach.LandingBerth);
            int heavy=d.FleetActor(0,Hull.Heavy,beach.Landing);
            Order(d,0,Maneuver.Shelter,heavy,ferry);
            Until(d,350,()=>d.View(0).Residents.Any(r=>r.Id==heavy && r.Ramp>0),"Heavy on the ferry ramp");
            return (d,new ActorStateFerryInputs(ferry,heavy,beach.Exit.X,beach.Exit.Y));
        }

        internal static bool AtActorStateFerryCut(Duel game,ActorStateFerryInputs inputs)
        {
            var view=game.View(0);
            return game.SourceSeed==68231 && game.AllActiveSeatsReady && !game.Solo && !game.Paused &&
                game.Config.FerryCapacity==2 && view.Layout.Coast.Navigable(inputs.ExitX,inputs.ExitY) &&
                view.ReportedContact(inputs.Ferry) is { Seat:0,Kind:Hull.Ferry } && view.Residents.Length==1 &&
                view.Residents.Any(r=>r.Id==inputs.Heavy && r.Host==inputs.Ferry && r.Kind==Hull.Heavy && r.Ramp>0 && !r.Leaving);
        }

        private static void CheckActorFerry()
        {
            var (ferryGame,inputs)=Scenario.Situation.Load<ActorStateFerryInputs>("actor-state-ferry",startGameplay:false);
            int ferry=inputs.Ferry;
            ferryGame.CheckRestoredGuestOrigin(ferry,inputs.Heavy);
            var unexpectedlyAccepted=new List<string>();
            ferryGame.CheckSavedRoomCapacity(ferry,"ferryCapacity",2,1,"Saved ferry exceeds its rated load.",unexpectedlyAccepted);
            RequireMalformedRefusals(unexpectedlyAccepted);
            ferryGame.DamagePost(ferry,1);
            int gun=ferryGame.FleetActor(1,Hull.Cutter,(inputs.ExitX,inputs.ExitY));
            using var gameplay=Scenario.TimedGameplay(ferryGame,"lethal-impact");
            Order(ferryGame,1,Maneuver.Attack,gun,ferry);
            ferryGame.CheckShelterPhaseBytes(ferry,()=>Until(ferryGame,5,()=>ferryGame.View(0).LostCrew==1,
                "Occupied ferry casualty"));
            var sunk=ferryGame.CaptureCheckpoint().Restore();
            Require(sunk.View(0).LostCrew==1 && sunk.View(0).Residents.Length==0 &&
                sunk.View(0).Units.All(u=>u.Id!=ferry),"Settled ferry restored a destroyed host or its rider.");
        }

        internal static (Duel Game,ActorStateLandAdmissionInputs Inputs) AuthorActorStateLandAdmission()
        {
            var d = OpenActorState();
            int home = Own(d, 0, Hull.Base).Id, worker = Own(d, 0, Hull.Worker).Id;
            d.StageDoor(home, worker, loaded: true);
            Order(d, 0, Maneuver.HoldPost, home, 1);
            Order(d, 0, Maneuver.Shelter, worker, home);
            Until(d, Rate * 4, () => d.View(0).Residents.Length == 1, "Actor snapshot admission");
            return (d,new ActorStateLandAdmissionInputs(home,worker,Own(d,0,Hull.Patrol).Id));
        }

        internal static bool AtActorStateLandAdmissionCut(Duel game,ActorStateLandAdmissionInputs inputs)
        {
            var view=game.View(0);
            return game.AllActiveSeatsReady && !game.Solo && !game.Paused &&
                view.ReportedContact(inputs.Home) is { Seat:0,Kind:Hull.Base,HoldPost:true } &&
                view.ReportedContact(inputs.Bystander) is { Seat:0,Kind:Hull.Patrol } && view.Residents.Length==1 &&
                view.Residents.Any(r=>r.Id==inputs.Worker && r.Host==inputs.Home && r.Kind==Hull.Worker && !r.Leaving) &&
                game.View(1).Units.All(u=>u.Kind!=Hull.Base || u.Seat!=1 || u.Jobs.Length==0);
        }

        private static void CheckActorLandAdmission()
        {
            var (d,inputs)=Scenario.Situation.Load<ActorStateLandAdmissionInputs>("actor-state-land-admission",startGameplay:false);
            var (home,worker,_)=inputs;
            var unexpectedlyAccepted=new List<string>();
            d.CheckSavedRoomAdmission(home,worker,inputs.Bystander,unexpectedlyAccepted);
            RequireMalformedRefusals(unexpectedlyAccepted);
            using var gameplay=Scenario.TimedGameplay(d,"evacuation-and-paid-ticket");
            Order(d, 0, Maneuver.Evacuate, home, worker);
            Require(d.ReplaceActors() && Actor(d, 0, home).HoldPost && d.View(0).Residents.Single().Leaving,
                "Restored host lost its guest or exit order");
            d.CheckRestoredGuestOrigin(home,worker);
            d.Step();
            Require(Actor(d, 0, worker).Cargo == 3 && d.View(0).Evacuated == 1, "Restored guest failed to leave once");

            int custodianHome=Own(d,1,Hull.Base).Id;
            int alloy=d.View(1).Stock;
            Order(d,1,Maneuver.Train,custodianHome,(int)Hull.Worker);
            var paid=Actor(d,1,custodianHome).Jobs.Single();
            var restored=d.CheckSavedTrainingAdmission(custodianHome);
            bool sameTicket=Actor(restored,1,custodianHome).Jobs.Single().Equals(paid);
            bool privateJobs=restored.View(0).Units.All(u=>u.Id!=custodianHome || u.Jobs.Length==0);
            int debit=alloy-restored.View(1).Stock;
            Require(sameTicket && debit==d.Config.Price(Hull.Worker) && privateJobs,
                "Saved HQ did not preserve the exact owned, paid worker ticket");
            using var verify=Scenario.TimingVerification();
            Scenario.ObserveOutcome("evacuation-and-paid-ticket",new
            {
                Cargo=Actor(d,0,worker).Cargo, d.View(0).Evacuated,
                TicketRestored=sameTicket, Private=privateJobs, Debit=debit, Price=d.Config.Price(Hull.Worker)
            },casePrefix:"SCENARIOS.DuelChecks.ActorStateChecks.LandAdmission");
        }

        private static void CheckActorRetunedRefund()
        {
            var solo=DeployedMatch(solo:true);
            solo.Step();
            int soloHome=Own(solo,0,Hull.Base).Id, originalStock=solo.View(0).Stock;
            Order(solo,0,Maneuver.Train,soloHome,(int)Hull.Worker);
            var originalJob=Actor(solo,0,soloHome).Jobs.Single();
            Order(solo,0,Maneuver.Pause,1);
            int price=GridField("Worker.alloy");
            Adjust(solo,price,solo.Config[price]+RidgeConfig.Setting(price).Step);
            var retuned=solo.CaptureCheckpoint().Restore();
            Require(Actor(retuned,0,soloHome).Jobs.Single().Equals(originalJob) &&
                retuned.Config.Price(Hull.Worker)!=originalJob.Alloy,
                "Saved paid worker matched the new price instead of its original terms.");
            Order(retuned,0,Maneuver.CancelJob,soloHome,originalJob.Id);
            Require(retuned.View(0).Stock==originalStock,"Restored paid worker refunded the wrong price.");
        }

        private static void CheckActorRefit()
        {
            var unexpectedlyAccepted=new List<string>();
            var cfg = Preset((GridField("startAlloy"), 0), (GridField("startingWorkers"), 1),
                (GridField("startingGuards"), 1), (GridField("deployTicks"), 3));
            var d = DeployedMatch(cfg);
            int home = Own(d, 0, Hull.Base).Id;
            int donor = Own(d, 0, Hull.Patrol).Id;
            d.StrikeSite(Own(d, 0, Hull.Worker).Id);
            d.Step();
            d.StageDoor(home, donor);
            Order(d, 0, Maneuver.Train, home, (int)Hull.Worker, donor);
            int ticket = Actor(d, 0, home).Jobs.Single().Id;
            var refitting=d.CaptureCheckpoint().Restore();
            var pending=Actor(refitting,0,home).Jobs.Single();
            Require(pending.Id==ticket && pending.DonorId==donor && !pending.Returning &&
                refitting.View(0).Units.All(u=>u.Id!=donor),"Saved refit lost its detached working donor.");
            var plugs = d.PlugDoors(home);
            Order(d, 0, Maneuver.CancelJob, home, ticket);
            d.Step();
            Require(d.ReplaceActors() && Actor(d, 0, home).State == Work.Blocked &&
                d.View(0).Cancelled.DonorId == donor && d.View(0).HonourRoll.Length == 1,
                "Lost casualty, blocked donor or cancellation");
            d.CheckSavedRefitTerms(home,unexpectedlyAccepted);
            var blocked=d.CaptureCheckpoint().Restore();
            Require(Actor(blocked,0,home).Jobs.Single().Returning && blocked.View(0).Units.All(u=>u.Id!=donor),
                "Saved blocked return released the donor prematurely");
            blocked.CheckRestoredDonorOrigin(home,ticket);
            blocked.StrikeSite(plugs[0]);
            blocked.Step();
            Require(Actor(blocked,0,donor).Veteran==1 && Actor(blocked,0,home).Queued==0 && blocked.View(0).Stock==0,
                "Saved blocked return required a new order or returned extra resources");
            d.StrikeSite(plugs[0]);
            d.Step();
            Require(Actor(d, 0, donor).Veteran == 1 && Actor(d, 0, home).Queued == 0 && d.View(0).Stock == 0,
                "Restored donor changed veteran or payment");
            RequireMalformedRefusals(unexpectedlyAccepted);
        }

        private static void RequireMalformedRefusals(List<string> unexpectedlyAccepted) =>
            Require(unexpectedlyAccepted.Count==0,
                "Accepted malformed saved actor state: "+string.Join(", ",unexpectedlyAccepted));

        internal sealed record ActorStateFreightInputs(int Mover,int Near,int Far,int Lot);

        internal static (Duel Game,ActorStateFreightInputs Inputs) AuthorActorStateFreight()
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(ProjectSeed));
            var (road,mover,near,far,lot)=ProjectRoad(0,Hull.Mover,survey:survey);
            return (road,new ActorStateFreightInputs(mover,near,far,lot));
        }

        internal static bool AtActorStateFreightCut(Duel road,ActorStateFreightInputs inputs)
        {
            if(road.Map!=Arena.Ridge || road.SourceSeed!=ProjectSeed || road.Solo || road.Paused ||
                !road.AllActiveSeatsReady || road.Tick!=road.Config.WorksSeat || road.Config.Fog ||
                road.Config.WeatherTicks!=0 || !road.Participants.SameAs(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false)))
                return false;
            var view=road.View(0);
            return view.HomeWorks.Online && inputs.Near!=inputs.Far &&
                view.ReportedContact(inputs.Mover) is { Seat:0,Kind:Hull.Mover,Detail:{ Mode:FieldOp.None,Load:0 } } &&
                view.ReportedContact(inputs.Near) is { Seat:0,Kind:Hull.Crane } near &&
                view.ReportedContact(inputs.Far) is { Seat:0,Kind:Hull.Crane } far &&
                view.ReportedContact(inputs.Lot) is { Seat:0,Kind:Hull.Radiator,Detail:{ Offline:false } } lot &&
                RidgeActions.LiftReach(near.X,near.Y,lot.X,lot.Y) && !RidgeActions.LiftReach(far.X,far.Y,lot.X,lot.Y) &&
                view.Layout.Structures.Count(s=>s.Id==inputs.Lot)==1;
        }

        private static void CheckFreightActorState()
        {
            var (road,inputs)=Scenario.Situation.Load<ActorStateFreightInputs>("actor-state-freight",startGameplay:false);
            Require(AtActorStateFreightCut(road,inputs),"Changed freight actor state before packing");
            var (mover,near,far,lot)=inputs;
            using var gameplay=Scenario.TimedGameplay(road,"freight-actor-state");
            var before = Actor(road, 0, lot).Detail;
            ProjectOp(road, 0, mover, FieldOp.MoveShop, lot);
            Advance(road, 22);
            Require(Actor(road, 0, lot).Detail.Offline && road.ReplaceActors(), "Lost shared lot during packing");
            Until(road, 600, () => Actor(road, 0, mover).Detail.Load == lot, "Actor snapshot freight pickup");
            Require(road.ReplaceActors(), "Packed shop was still deployed");
            road.CheckRestoredPackedOrigin(mover,lot);
            var packed=road.CaptureCheckpoint().Restore();
            Require(Actor(packed,0,mover).Detail.Load==lot && packed.View(0).Units.All(u=>u.Id!=lot),
                "Saved packed workshop lost the distinction between field and detached actors");
            packed.CheckSavedPackedTrainingClocks(mover,lot);
            // A rejected detour through the solid origin crane must preserve
            // the loaded route. Budget travel and actual lowering separately.
            var origin = Actor(road, 0, near);
            Require(!Go(road, 0, mover, origin.X, origin.Y), "Loaded mover entered the origin crane");
            var cargo = Actor(road, 0, mover).Detail;
            Require(cargo.Mode == FieldOp.Relocate && cargo.Destination == far && cargo.Load == lot,
                "Restored mover lost its load or receiver");
            int travel = HaulTicks(road, 0, mover);
            Until(road, travel, () => Actor(road, 0, mover).Detail.Mode == FieldOp.Unload,
                "Restored mover failed to reach the receiving crane");
            var landing = Actor(road, 0, mover).Detail;
            Require(landing.Load == lot && landing.Left == road.Config.Duration(cargo.Payload) &&
                !road.View(0).Units.Any(u => u.Id == lot), "Packed shop released before unloading");
            Advance(road, landing.Left - 1);
            Require(Actor(road, 0, mover).Detail.Load == lot, "Restored mover released its shop early");
            road.Step();
            var shop = Actor(road, 0, lot);
            var crane = Actor(road, 0, far);
            Require(Actor(road, 0, mover).Detail.Load == 0 && shop.Detail.Equals(before) &&
                RidgeActions.LiftReach(crane.X, crane.Y, shop.X, shop.Y) &&
                road.View(0).Layout.Structures.Count(s => s.Id == lot) == 1,
                "Restored freight lost the original shop detail, destination or single release");
        }

        internal static IEnumerable<Checks.Family> ActorStateFamilies()
        {
            const string root="DuelChecks.ActorStateChecks.";
            yield return Checks.Family.Probe(CheckActorCodec,root+"Codec");
            yield return Checks.Family.Probe(CheckActorBunks,root+"Bunks");
            yield return Checks.Family.Probe(CheckActorFerry,root+"Ferry");
            yield return Checks.Family.Probe(CheckActorLandAdmission,root+"LandAdmission");
            yield return Checks.Family.Probe(CheckActorRetunedRefund,root+"RetunedRefund");
            yield return Checks.Family.Probe(CheckActorRefit,root+"Refit");
            yield return Checks.Family.Probe(CheckFreightActorState,root+"Freight");
            yield return Checks.Family.Probe(SnapshotFields,root+"SnapshotFields") with { ProbeTitle=nameof(SnapshotFields) };
        }

        private static void CheckActorCodec()
        {
            // Artificial codec-only graphs and rejected payloads never enter
            // a live simulation or become a recorded gameplay condition.
            Scenario.Isolated(() => Require(DeployedMatch().ActorMemoryFixture(),
                "Lost casualty ring, clinic, path, terms or sub-millimetre position"));
            Scenario.Isolated(()=>DeployedMatch().CheckRoomLifetime());
            Scenario.Isolated(RejectActorHeaders);
            CheckWorkerFieldMode();
        }

        private static void CheckWorkerFieldMode()
        {
            const int seat=0;
            var config=Preset((GridField("fog"),0));
            var survey=RidgeMap.Generate(ProjectSeed);
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,config,survey:survey);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Clinic readiness");
            var (x,y)=CivicGround(game.View(seat),28000,18000,(Hull.Clinic,-12500,0));
            int clinic=game.CivicFixture(seat,Hull.Clinic,x-12500,y);
            int worker=Own(game,seat,Hull.Worker).Id;
            game.StageReach(worker,new RidgeSite(Actor(game,seat,clinic)).Approach(0));
            CivicAction(game,seat,clinic,FieldOp.Service,worker);

            var accepted=new List<string>();
            game.CheckSavedWorkerMode(worker,clinic,accepted);
            foreach(int viewer in new[]{seat,1-seat})
            {
                var view=game.View(viewer);
                SeatPacket(view,out var report,preparedSurvey:view.Layout.Survey);
                var actor=report.Units.Single(u=>u.Id==worker);
                Require(actor.Detail.Mode==FieldOp.Service && actor.Detail.Target==(viewer==seat ? clinic : 0),
                    "The staffing mode must survive the packet with its target private.");

                // No supplemental fields: the discriminator itself is invalid.
                foreach(var mode in new[]{FieldOp.Pack,FieldOp.StandDown})
                {
                    actor.Detail=new FieldDetail { Mode=mode };
                    using var bytes=new MemoryStream();
                    using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                        DuelWire.WriteView(writer,report);
                    bytes.Position=0;
                    using var reader=new BinaryReader(bytes);
                    Require(reader.ReadByte()==DuelWire.Playing,"Wrong field mode packet.");
                    try { DuelWire.ReadView(reader,scale:game.Scale,preparedSurvey:view.Layout.Survey); }
                    catch(InvalidDataException e) when(e.Message=="Invalid field assignment") { continue; }
                    accepted.Add($"seat {viewer} packet Worker {mode}");
                }
            }
            Require(accepted.Count==0,"Accepted invalid field mode: "+string.Join(", ",accepted));
        }

        private static void RejectActorHeaders()
        {
            // The roster begins with its size, then a positive identity, a
            // seat and a hull. A reference has no legal target at this point.
            var initial=DeployedMatch();
            var checkpoint=initial.CaptureCheckpoint();
            byte[] template=initial.ActorBytes();
            foreach (var (word, invalid) in new[] { (0, int.MaxValue), (1, 0), (1, -1), (1, int.MinValue),
                (2, RidgeCapacity.PairedSeats), (3, 256) })
            {
                var bad=checkpoint.Restore();
                byte[] bytes=template.ToArray();
                using var writer = new BinaryWriter(new MemoryStream(bytes));
                writer.BaseStream.Position = word * sizeof(int);
                writer.Write(invalid);
                try { bad.ReadActorBytes(bytes); }
                catch (InvalidDataException) { continue; }
                throw new InvalidOperationException($"Accepted invalid actor header word {word} = {invalid}");
            }
        }
    }
}
