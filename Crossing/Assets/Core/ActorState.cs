#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    internal sealed partial class CrewRecord
    {
        // Retuning can leave progress above today's threshold. The largest
        // legal pre-promotion balance still fits either role's lifetime.
        private static readonly int ServiceLimit=Math.Max(
            RidgeConfig.Setting(RidgeConfig.IndexOf("veteranKills")).Max,
            RidgeConfig.Setting(RidgeConfig.IndexOf("veteranWork")).Max);

        internal static CrewInfo TransferInfo(MatchStream s,CrewInfo info,Hull? hull,int veteran)
        {
            s.Field(ref info.Lineage); s.Field(ref info.Members); s.Field(ref info.Originals);
            s.Field(ref info.Replacements); s.Field(ref info.Credits); s.Field(ref info.Honours); s.Field(ref info.Rank);
            MatchStream.Check(info.ValidFor(hull,veteran),"Invalid crew summary.");
            return info;
        }

        internal static CrewRecord? Transfer(MatchStream s,CrewRecord? crew,Hull kind,int veteran,int service,bool lost)
        {
            MatchStream.Check((uint)veteran<=CrewInfo.TopRank && (uint)service<ServiceLimit,"Invalid actor service.");
            if (!s.Flag(crew != null))
            {
                MatchStream.Check(!lost,"Missing lost crew record.");
                return null;
            }
            // A lost complement keeps the exact ring and casualty cursor.
            // Its surviving headcount and rank are both zero.
            var info = TransferInfo(s,crew?.Info ?? default,lost ? (Hull?)null : kind,veteran);
            // The number of surviving members is not the size of the ring.
            int capacity = s.Count(crew?.Capacity ?? 0, CrewInfo.Size);
            MatchStream.Check(capacity > 0 && capacity == CrewInfo.Complement(kind) && info.Members <= capacity,
                "Invalid crew complement.");
            if (s.Reading) crew = new CrewRecord(new CrewInfo { Members = capacity }, 0) { Info = info };
            s.Field(ref crew!.first);
            MatchStream.Check((uint)crew.first < capacity, "Invalid casualty cursor.");
            for (int i = 0; i < capacity; i++)
            {
                ref var station = ref crew.stations[i];
                s.Field(ref station.Rank); s.Field(ref station.Service);
                MatchStream.Check((uint)station.Rank<=CrewInfo.TopRank && (uint)station.Service<ServiceLimit,
                    "Invalid crew station.");
            }
            if(lost) return crew;
            for(int i=info.Members;i<capacity;i++)
                MatchStream.Check(crew.Station(i)==(0,0),"Service left in a vacant station.");
            MatchStream.Check(crew.Rating()==(veteran,service),"Crew rating disagrees with occupied stations.");
            return crew;
        }
    }

    // Per transfer, scoped to active paid jobs. A cancelled refit snapshot
    // may still name its returning donor. It is not a second reservation.
    internal struct PaidTicketSet
    {
        private HashSet<(int Seat,int Id)>? seen;

        internal bool Add(int seat,int id,int previous,int issued=int.MaxValue) =>
            id>previous && id<=issued && (seen??=new HashSet<(int,int)>()).Add((seat,id));
    }

    public sealed partial class Duel
    {
        private void ActorState(MatchStream stream)
        {
            if (stream.Reading) candidates = null;
            var actors = new ActorTable(stream, this);
            units.Transfer(stream, actors.RosterEntry, RidgeCapacity.Save.Contacts);
            stream.List(quarters, actors.Room, RidgeCapacity.Save.Contacts);
            stream.List(houseLifts, actors.Lift);
            actors.CheckPackedActors();
            for(int seat=0;seat<SeatCount;seat++)
                stream.List(clinicFeeds[seat],feed=>actors.Feed(feed,seat));
            if (stream.Reading) actors.CheckWreckIdentities();
            for (int i = 0; i < cancelledJobs.Length; i++)
            {
                ref var job = ref cancelledJobs[i];
                stream.Field(ref job.Id); stream.Field(ref job.Duration); stream.Field(ref job.Alloy);
                stream.Field(ref job.Rare); stream.Field(ref job.DeployTicks); stream.Field(ref job.DonorId);
                stream.Field(ref job.Kind); stream.Field(ref job.Returning);
                MatchStream.Check(job.Id>=0 && job.Id<=lastJobId[i],"Invalid paid ticket cursor.");
            }
            for(int seat=0;seat<honourRoll.Length;seat++)
            {
                MatchStream.Check(CrewInfo.ValidLosses(lostCrew[seat],evacuated[seat]),"Invalid crew losses.");
                stream.Queue(honourRoll[seat],info=>CrewRecord.TransferInfo(stream,info,null,0),CrewInfo.RollLimit);
            }
        }

        // The first occurrence defines the object under its positive immutable
        // ID. A negative ID links to that same object, never to a roster index.
        // A guest, a refit donor and a deployed unit each have a single owner.
        private sealed class ActorTable
        {
            private readonly MatchStream s;
            private readonly Duel game;
            private readonly Dictionary<int, Unit> seen;
            private readonly Func<TrainingOrder, TrainingOrder> ticket;
            private PaidTicketSet paid;
            private readonly RidgeCapacity.SeatClaims[] claims;
            private readonly int mobile,combined;
            private HashSet<int>? packedMovers, packing, liftActors;

            internal ActorTable(MatchStream stream, Duel game)
            {
                s = stream;
                this.game = game;
                // Every live row defines one identity. Extra guest and donor
                // definitions can grow the table. Never trust a file count.
                seen=new Dictionary<int,Unit>(stream.Reading ? 0 : game.units.Count);
                ticket = Ticket;
                // Both directions use physical storage. A lower live rule
                // cannot delete a paid job or invalidate its own checkpoint.
                mobile=RidgeCapacity.MobilePerSeat(game.SeatCount,game.Scale.Profile,0);
                combined=RidgeCapacity.CombinedPerSeat(game.SeatCount,game.Scale.Profile);
                claims=new RidgeCapacity.SeatClaims[game.SeatCount];
            }

            private enum Role { Field, Guest, Donor, Post, RetiringPost, Carrier, PackedSite, Site, ClinicFeed }

            internal Unit RosterEntry(Unit u) => Actor(u,Role.Field);

            private Unit Actor(Unit? u,Role role)
            {
                int? rampMm=null;
                return TransferActor(u,ref rampMm,role);
            }

            private Unit TransferActor(Unit? u,ref int? rampMm,Role role)
            {
                bool owned=role is Role.Field or Role.Guest or Role.Donor or Role.PackedSite;
                bool field=role is Role.Field or Role.RetiringPost;
                int id = u?.Id ?? 0;
                if (!s.Reading)
                {
                    MatchStream.Check(id > 0, "Missing actor.");
                    if (seen.ContainsKey(id)) id = -id;
                }
                id = s.Number(id);
                if (id < 0)
                {
                    MatchStream.Check(!owned && id != int.MinValue && seen.ContainsKey(-id), "Invalid actor reference.");
                    var linked = seen[-id];
                    MatchStream.Check(s.Reading || u == linked, "Actor ID collision.");
                    return linked;
                }
                MatchStream.Check(id > 0 && seen.Count < 200_000 && !seen.ContainsKey(id), "Invalid actor definition.");
                // Capture can change the current seat. Check the stream encoded by the ID.
                MatchStream.Check(RidgeCapacity.Issued(id,game.nextId), "Unissued actor identity.");
                int seat = s.Number(u?.Seat ?? 0);
                MatchStream.Check(role==Role.ClinicFeed ? game.IsParticipantSeat(seat) : game.InPlay(seat), "Invalid actor seat.");
                Hull kind = u?.Kind ?? default;
                s.Field(ref kind);
                if (s.Reading) u = new Unit(id, seat, kind, 0, 0, game.Participants[seat].Faction,
                    new ParkedActor(game.units.Hot.ReportIdentity));
                seen.Add(id, u!);
                Fields(u!,ref rampMm,role);
                // Consume paid capacity before reading the tickets. An
                // embarked crew, refit donor or historical reference never
                // owns a queue. Its place is charged by its containing row.
                int room=field ? RidgeCapacity.Save.Queue : 0;
                if(field)
                {
                    ref var used=ref claims[seat];
                    if(u!.Health>0)
                    {
                        used.AddLive(kind,u.BuildTicks);
                        if((game.layout.FreePlacement && kind==Hull.Worker &&
                            u.State==Work.Build && u.Foundation<=0) ||
                            (kind==Hull.Mover && u.Detail.Load>0)) ++used.Reserved;
                        if(kind==Hull.Mover && u.Detail.Load>0)
                            (packedMovers??=new HashSet<int>()).Add(u.Id);
                        // The yard and truck remain on the field until transfer.
                        // Neither may lose its operation at a checkpoint.
                        if (u.Detail.Mode==FieldOp.Pack && u.Kind is (Hull.Mover or Hull.Workshop or Hull.Radiator) ||
                            u.Kind==Hull.Mover && u.Detail.Load==0 && u.Detail.Mode==FieldOp.Unload)
                            (packing??=new HashSet<int>()).Add(u.Id);
                    }
                    room=Math.Min(room,used.FreeMobile(mobile,combined));
                    MatchStream.Check(used.Fits(mobile,game.Scale.Profile.Sites,combined),
                        "Roster exceeds the match storage limit.");
                }
                u!.Training.Transfer(s,ticket,room);
                if(s.Reading)
                {
                    var head=u.Training.Count==0 ? null : u.Training.Peek();
                    MatchStream.Check(TrainingClockFits(u.QueueTicks,u.DeployTicks,
                        head?.Duration ?? 0,head?.DeployTicks ?? 0,head?.Returning ?? false),
                        "Invalid saved training countdown.");
                }
                if(field) claims[seat].Paid=checked(claims[seat].Paid+u.Training.Count);
                int previous=0;
                foreach (var order in u.Training)
                {
                    MatchStream.Check(paid.Add(seat,order.Id,previous,game.lastJobId[seat]),"Invalid paid ticket identity.");
                    previous=order.Id;
                    MatchStream.Check(order.Donor == null || order.Donor.Seat == seat, "Foreign refit donor.");
                    // Structural producer and faction rules survive a retune.
                    // A paid ticket keeps its original duration, price and crew.
                    MatchStream.Check(RidgeEconomy.CanTrain(kind,order.Kind) &&
                        RidgeDesigns.Supports(game.Participants[seat].Faction,order.Kind),
                        "Invalid saved training producer or hull.");
                    MatchStream.Check(order.Donor==null || CanRefit(order.Donor,seat,order.Kind),
                        "Invalid saved refit ticket.");
                }
                // A positive definition in a borrowing role is retained
                // history, such as a dead truck with work left to reverse.
                // Negative references above keep their original lifetime.
                if(s.Reading && !owned) u.RestoreRetired();
                return u;
            }

            private void Fields(Unit u,ref int? rampMm,Role role)
            {
                // Borrow no mutable column across a roster edit. Decode
                // privately and publish the row only after it validates.
                var row=u.ArchiveRow();
                var cold=u.ArchiveReport();
                s.Field(ref row.Heading);
                s.Field(ref cold.PlannedHeading);
                s.Field(ref u.SpanFarY);
                s.Field(ref cold.GridMode);
                s.Field(ref cold.Lab.Id); s.Field(ref cold.Lab.Left); s.Field(ref cold.Lab.Total);
                s.Field(ref cold.Lab.Paid); s.Field(ref cold.Lab.PaidRare);
                var flags = (OrderFlags)s.Byte((byte)cold.Flags);
                MatchStream.Check(DirectiveCodec.Bearing(row.Heading) && DirectiveCodec.Bearing(cold.PlannedHeading) &&
                    DirectiveCodec.Point(0,u.SpanFarY) && DirectiveCodec.KnownFlags(flags), "Invalid actor orientation or flags.");
                if (s.Reading) cold.Flags = flags;
                Unit.PendingOrders.Transfer(s,u,ref cold);
                s.Field(ref u.Service); s.Field(ref cold.Veteran);
                Detail(ref cold.Detail);
                MatchStream.Check(cold.Detail.ValidModeFor(u.Kind),"Invalid saved field assignment.");
                MatchStream.Check(cold.Detail.ValidOwnedLoad(u.Kind) &&
                    (u.Kind!=Hull.Mover || cold.Detail.Load==0 || RidgeCapacity.Issued(cold.Detail.Load,game.nextId)),
                    "Invalid saved field load.");
                s.Field(ref row.Maximum); s.Field(ref row.Damage); s.Field(ref row.Speed); s.Field(ref row.Range); s.Field(ref row.Period);
                s.Field(ref u.BasisHealth); s.Field(ref u.BasisMax); s.Field(ref u.LastScaledHealth); s.Field(ref u.LastScaledMax);
                s.Field(ref row.Health); s.Field(ref row.Pending); s.Field(ref row.Cooldown);
                s.Field(ref u.ShotRevealUntil);
                MatchStream.Check(u.ShotRevealUntil>=0 && (long)u.ShotRevealUntil<=game.Tick+(long)BattleEvent.RetentionTicks,
                    "Invalid actor firing exposure.");
                s.Field(ref row.TargetX); s.Field(ref row.TargetY);
                s.Field(ref row.FiringAt);
                // A packed Patrol retains damage just like a deployed one.
                var braces=(GuardBrace)s.Byte((byte)cold.Detail.DamagedBraces);
                MatchStream.Check(RidgeCombatProfile.ValidBraces(u.Kind,braces),"Invalid actor brace condition.");
                if(s.Reading) cold.Detail.DamagedBraces=braces;
                s.Field(ref row.X); s.Field(ref row.Y);
                Unit.Route.Transfer(s,u,ref cold);

                s.Field(ref row.Retry); s.Field(ref row.Stalled); s.Field(ref row.AvoidId); s.Field(ref row.Turn);
                s.Field(ref row.AttackId); s.Field(ref row.PursueAt); s.Field(ref row.State);
                s.Field(ref cold.Pad); s.Field(ref row.NodeId); s.Field(ref row.Cargo); s.Field(ref row.CargoKind);
                s.Field(ref row.BuildTicks); s.Field(ref row.QueueTicks);
                // The current format gives this Int32 to the ferry passenger
                // when the host is a ferry. Never load distance into a timer.
                if(rampMm.HasValue)
                {
                    MatchStream.Check(row.WorkTicks==0,"Ferry passenger retained timed work.");
                    rampMm=s.Number(rampMm.Value);
                }
                else s.Field(ref row.WorkTicks);
                MatchStream.Check(DirectiveCodec.ValidStudy(u.Kind,row.BuildTicks,cold.GridMode,cold.Lab),
                    "Invalid actor power or research state.");
                s.Field(ref u.SalvageBasis); s.Field(ref cold.WreckId); s.Field(ref cold.Scrap);
                MatchStream.Check(DirectiveCodec.ValidCargo(u.Kind,row.Cargo,row.CargoKind,cold.Scrap),
                    "Invalid actor cargo or scrap amount.");
                s.Field(ref cold.Rounds); s.Field(ref cold.AmmoPack); s.Field(ref cold.ResupplyId); s.Field(ref row.FaceX); s.Field(ref row.FaceY);
                s.Field(ref cold.AimSite);
                MatchStream.Check(row.State!=Work.Fell || RidgeFeature.ValidFellingTarget(game.layout,flags,cold.AimSite),
                    "Invalid actor feature target.");
                s.Field(ref u.AimWorks); s.Field(ref cold.Capturing); u.TransferSignal(s,game);
                MatchStream.Check(game.Participants.Paired || !u.AimWorks, "Invalid fixed works target.");
                s.Field(ref row.LoadNode); s.Field(ref row.Slot); s.Field(ref row.Receiver); s.Field(ref row.ServiceAt);
                s.Field(ref row.GatherLoad); s.Field(ref cold.RallyX); s.Field(ref cold.RallyY);

                s.Field(ref cold.Escrow); s.Field(ref cold.RareEscrow); s.Field(ref cold.Foundation); s.Field(ref cold.ConstructionTicks);
                s.Field(ref cold.PlannedX); s.Field(ref cold.PlannedY); s.Field(ref u.DeliveryX); s.Field(ref u.DeliveryY);
                s.Field(ref cold.PlannedKind); s.Field(ref cold.RepairId);
                var repairs = s.Rules(u.RepairTerms);
                s.Field(ref u.Returning); s.Field(ref cold.HasRally); s.Field(ref cold.DropOnly);
                s.Field(ref cold.Fire); s.Field(ref cold.Duty); s.Field(ref cold.Standby); s.Field(ref cold.Product);
                MatchStream.Check(RidgeStanding.ValidAssignment(u.Kind,row.State,cold.Fire,cold.Duty,cold.Standby),
                    "Invalid actor assignment.");
                s.Field(ref cold.Maintain); s.Field(ref cold.RallyNode); s.Field(ref u.CheckAt);
                // A global slot can be valid on a larger survey only. Keep
                // the unassigned sentinel distinct from an inactive site.
                MatchStream.Check(cold.Pad>=-1 && cold.Pad<game.layout.ActivePads &&
                    row.NodeId>=-1 && row.NodeId<game.layout.SiteTotal &&
                    row.LoadNode>=-1 && row.LoadNode<game.layout.SiteTotal &&
                    cold.RallyNode>=-1 && cold.RallyNode<game.layout.SiteTotal,
                    "Actor references a site outside the recorded survey.");
                MatchStream.Check((uint)cold.Maintain<=RidgeCapacity.Mobile,"Invalid training target.");
                s.Field(ref u.PostX); s.Field(ref u.PostY); s.Field(ref row.EscortId);
                var stats = s.Rules(cold.Stats);
                var terms = s.Rules(u.SiteTerms);
                s.Field(ref cold.RouteHeld); s.Field(ref u.SpanSite); s.Field(ref u.SpanLimit);
                s.Field(ref cold.Span); s.Field(ref u.SpanEnd); s.Field(ref cold.DeployTicks);
                MatchStream.Check(cold.Span>=-1 && cold.Span<game.layout.SpanCount &&
                    (cold.Span<0 ? u.SpanEnd==-1 : u.SpanEnd is 0 or 1) && DirectiveCodec.Point(0,u.SpanSite),
                    "Actor references an invalid surveyed crossing.");
                // Live carriers were already defined by the field roster.
                // A lift can retain a dead truck while the crane reverses
                // paid work. No other role may restore its lost complement.
                bool retired=role==Role.Carrier;
                MatchStream.Check(!retired || (u.Kind==Hull.Mover && row.Health<=0),
                    "Invalid retired lift carrier.");
                bool settling=!s.Reading && game.Phase==RidgePhase.Shelter && cold.Crew?.Info.Members==0;
                var crew = CrewRecord.Transfer(s,cold.Crew,u.Kind,cold.Veteran,u.Service,retired || settling);
                if (s.Reading)
                {
                    u.RestoreRow(row);
                    u.RepairTerms = repairs; cold.Stats = stats; u.SiteTerms = terms; cold.Crew = crew;
                    u.RestoreReport(cold);
                }
            }

            private void Detail(ref FieldDetail d)
            {
                s.Field(ref d.Mode); s.Field(ref d.Target); s.Field(ref d.Left); s.Field(ref d.Total);
                s.Field(ref d.Charge); s.Field(ref d.Partner); s.Field(ref d.Load); s.Field(ref d.OriginX); s.Field(ref d.OriginY);
                s.Field(ref d.Destination); s.Field(ref d.Health); s.Field(ref d.Maximum); s.Field(ref d.Payload);
                s.Field(ref d.Deployed); s.Field(ref d.Fitted); s.Field(ref d.Offline); s.Field(ref d.Returning);
                s.Field(ref d.SurveyX); s.Field(ref d.SurveyY);
            }

            private TrainingOrder Ticket(TrainingOrder? order)
            {
                int id = s.Number(order?.Id ?? 0);
                Hull kind = order?.Kind ?? default;
                s.Field(ref kind);
                int duration = s.Number(order?.Duration ?? 0);
                int alloy = s.Number(order?.Alloy ?? 0);
                int rare = s.Number(order?.Rare ?? 0);
                int deploy = s.Number(order?.DeployTicks ?? 0);
                Unit? donor = s.Flag(order?.Donor != null) ? Actor(order?.Donor,Role.Donor) : null;
                byte bay = s.Byte(order?.Bay ?? 0);
                var stats = s.Rules(order?.Stats);
                bool returning = s.Flag(order?.Returning ?? false);
                MatchStream.Check(id > 0 && duration > 0 && alloy >= 0 && rare >= 0 && deploy >= 0 &&
                    bay == (RidgeDesigns.Landmark(kind) ? RidgeFabrication.Assembly : 0) &&
                    (!returning || donor != null), "Invalid training ticket.");
                MatchStream.Check(donor==null || (alloy | rare)==0,"Invalid saved refit ticket.");
                return s.Reading ? new TrainingOrder(id, kind, duration, alloy, rare, deploy, donor, bay)
                    { Stats = stats, Returning = returning } : order!;
            }

            internal Quarters Room(Quarters? room)
            {
                // At the Shelter boundary casualties have left the roster
                // but the room can still retain a retired host and its jobs.
                bool retiredHost=!s.Reading && game.Phase==RidgePhase.Shelter &&
                    room?.Host is { Health:<=0, Detached:false } dead && game.Find(dead.Id)==null;
                var host = Actor(room?.Host,retiredHost ? Role.RetiringPost : Role.Post);
                bool deployed=ReferenceEquals(game.Find(host.Id),host);
                bool settling=!s.Reading && host.Health<=0 && (retiredHost || deployed &&
                    game.Phase is RidgePhase.Combat or RidgePhase.Features or RidgePhase.Engineering or RidgePhase.Casualties);
                // A reference to a detached donor or a new definition is not
                // a field host in a restorable state.
                bool ferry=host.Kind==Hull.Ferry;
                MatchStream.Check((deployed && host.Health>0 || settling) &&
                    host.BuildTicks==0 && (RidgeShelter.Post(host.Kind) || ferry),
                    "Invalid saved shelter host.");
                if (s.Reading) room = new Quarters(host);
                int available=Math.Min(RidgeCapacity.Save.Mobile,claims[host.Seat].FreeMobile(mobile,combined));
                available=Math.Min(available,ferry ? game.Config.FerryCapacity : game.Config.Bunks);
                int slots = 0;
                bool moving = false;
                s.List(room!.Guests, guest =>
                {
                    int? rampMm=ferry ? (guest?.RampMm ?? 0) : null;
                    MatchStream.Check(rampMm.HasValue || (guest?.RampMm ?? 0)==0,
                        "Inland guest has a ferry position.");
                    var crew = TransferActor(guest?.Crew,ref rampMm,Role.Guest);
                    MatchStream.Check(crew.Seat == host.Seat, "Foreign shelter guest.");
                    MatchStream.Check(crew.Health>0 && crew.Health<=crew.Maximum && RidgeShelter.CanBoard(crew.Kind,host.Kind),
                        "Invalid saved shelter guest.");
                    if (rampMm is int distance)
                    {
                        MatchStream.Check((uint)crew.Slot<RidgeGangway.Stations && (slots & (1<<crew.Slot))==0 &&
                            (uint)distance<=RidgeGangway.Length(game.Participants[host.Seat].Faction,crew.Slot,s.Scale) &&
                            (!moving || distance==0), "Invalid ferry crew position.");
                        slots|=1<<crew.Slot;
                        moving|=distance>0;
                    }
                    if (s.Reading) guest = new Guest(crew){RampMm=rampMm ?? 0};
                    s.Field(ref guest!.Manual); s.Field(ref guest.Automatic); s.Field(ref guest.Blocked);
                    return guest;
                },available);
                if(ferry) MatchStream.Check(PassengerLoad(room)<=game.Config.FerryCapacity,
                    "Saved ferry exceeds its rated load.");
                claims[host.Seat].Housed=checked(claims[host.Seat].Housed+room.Guests.Count);
                s.Field(ref room.Hold); s.Field(ref room.NoticeUntil);
                return room;
            }

            internal HouseLift Lift(HouseLift? lift)
            {
                var mover = Actor(lift?.Mover,Role.Carrier);
                // Reversing a partially packed site can outlive the carrier.
                // Each lift advances one timer and owns exactly one site.
                liftActors??=new HashSet<int>();
                MatchStream.Check(liftActors.Add(mover.Id),"Duplicate lift carrier.");
                bool packed=mover.Detail.Load!=0;
                // A packed lot is a separate definition. A live building or
                // a lot already assigned to another lift cannot back this load.
                var lot = Actor(lift?.Lot,packed ? Role.PackedSite : Role.Site);
                MatchStream.Check(mover.Kind==Hull.Mover && lot.Kind is (Hull.Workshop or Hull.Radiator) &&
                    mover.Seat==lot.Seat, "Invalid lift actors.");
                MatchStream.Check(liftActors.Add(lot.Id),"Duplicate lift site.");
                if(!packed)
                {
                    // A final casualty can end the game before the lift pass.
                    // Otherwise a live yard must still own its roster position.
                    var crane=game.LiftCrane(mover.Seat,mover.Detail.Partner);
                    MatchStream.Check(crane==null || AtHook(lot,crane),"Invalid lift origin crane.");
                    bool live=lot.Health>0;
                    MatchStream.Check(mover.Detail.Target==lot.Id && lot.Detail.Partner==mover.Id &&
                        lot.Detail.Offline && lot.Detail.Mode==FieldOp.Pack &&
                        (mover.Detail.Returning ? mover.Detail.Mode==FieldOp.Unload : mover.Detail.Mode==FieldOp.Pack) &&
                        (mover.Health<=0 || packing?.Remove(mover.Id)==true) &&
                        (live ? packing?.Remove(lot.Id)==true : game.Winner!=RidgeOutcome.Playing || !s.Reading),
                        "Invalid packing relationship.");
                }
                if(packed && mover.Health>0)
                    MatchStream.Check(packedMovers?.Remove(mover.Id)==true,"Invalid saved lift carrier.");
                var before = lift?.Before ?? default;
                MatchStream.Check(before.DamagedBraces==GuardBrace.None,"Invalid brace condition on a lifted structure.");
                Detail(ref before);
                // PickupStep refuses occupied or offline yards. Reapply that
                // constraint before a reversal can restore a stranded yard.
                MatchStream.Check(!before.Offline && before.Mode==FieldOp.None,
                    "Invalid saved lift origin.");
                MatchStream.Check(before.ValidOwnedLoad(lot.Kind) && (mover.Detail.Load==0 ||
                    mover.Detail.Load==lot.Id && mover.Detail.Payload==lot.Kind), "Invalid saved lift payload.");
                return s.Reading ? new HouseLift(mover, lot, before) : lift!;
            }

            // A destroyed actor can remain linked from a retiring record.
            // A living actor and salvage must never share an issued ID.
            internal void CheckWreckIdentities()
            {
                foreach (var wreck in game.wrecks)
                    MatchStream.Check(!seen.TryGetValue(wreck.Id,out var actor) || actor.Health<=0,
                        "Live actor shares a wreck identity.");
            }

            internal void CheckPackedActors()
            {
                MatchStream.Check((packedMovers?.Count ?? 0)==0,"Packed mover has no saved lift.");
                MatchStream.Check((packing?.Count ?? 0)==0,"Packing actor has no saved lift.");
            }

            private HashSet<int>? fedClinics;

            internal ClinicFeed Feed(ClinicFeed feed,int seat)
            {
                // A live clinic has a field row. Settlement can leave a
                // destroyed clinic's allocation until the next allocation.
                feed.Site = Actor(feed.Site,Role.ClinicFeed);
                var site=feed.Site;
                MatchStream.Check(site.Kind==Hull.Clinic && (site.Health<=0 ||
                    game.InPlay(site.Seat) && ReferenceEquals(game.Find(site.Id),site)), "Invalid clinic site.");
                MatchStream.Check(site.Seat==seat,"Clinic allocation belongs to another seat.");
                MatchStream.Check((fedClinics??=new HashSet<int>()).Add(site.Id),"Duplicate clinic allocation.");
                s.Field(ref feed.Staffed); s.Field(ref feed.Charge); s.Field(ref feed.Partner);
                return feed;
            }
        }
    }
}
