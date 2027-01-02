#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Crossing
{
#if CROSSING_DIAGNOSTICS
    public static class DiagnosticPacket
    {
        public static void Write(BinaryWriter writer, DuelView report) => DuelWire.WriteView(writer, report);
    }
#endif
    // DL46 distinguishes authenticated opening preparation from lobby waiting.
    // Crossing slots and byte-checked clearing row counts use signed Int32.
    // Seat-private work and the home directory remain separately authorized.
    // Reject older peers at the hello, before they occupy a seat.
    // Private, unencrypted protocol for loopback and trusted LANs only.
    // No general-purpose object deserialization, client-supplied sizes or seat IDs.
    internal static class DuelWire
    {
        public const uint Version = 0x36344C44;
        public const int HelloBytes = 37, OrderBytes = DirectiveCodec.Size;
        // Reject stale or mixed layouts before reading variable-length fields.
        private const byte RidgeTag = 0xD0 | (byte)Arena.Ridge;
        public const byte Waiting = 1, Playing = 2, Denied = 3, EventFailure = 4, Pulse = 255;
        public const byte OpeningUnavailable = 8, Preparing = 10;

        public static bool ValidToken(string token)
        {
            if (token == null || token.Length != 32) return false;
            foreach (char c in token)
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) return false;
            return true;
        }

        public static IPAddress? Address(string text)
        {
            if (text == "localhost") return IPAddress.Loopback;
            if (!IPAddress.TryParse(text, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
                return null;
            byte[] b = address.GetAddressBytes();
            return IPAddress.IsLoopback(address) || b[0] == 10 ||
                   b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] >= 16 && b[1] <= 31 ||
                   b[0] == 169 && b[1] == 254 ? address : null;
        }

        public static bool NetworkError(Exception e) =>
            e is IOException or InvalidDataException or SocketException or ObjectDisposedException;

        // The array index is the public participant ID. No deployment or other
        // viewer's permission masks belong in this directory. Validate the
        // reader's count and viewer before allocating, indexing, or shifting.
        private static SeatId CheckViewer(int count,int seat,bool paired)
        {
            if((paired && count!=RidgeCapacity.PairedSeats) || !SeatId.TryCreate(seat,count,out var viewer))
                throw new InvalidDataException("Invalid participant count or viewer.");
            return viewer;
        }

        private static void CheckParticipants(DuelView v,SeatId viewer,DuelView? previous)
        {
            int all=(1<<v.SeatCount)-1, friendly=0;
            if(previous!=null && (previous.Paired!=v.Paired || previous.Seat!=v.Seat || previous.SeatCount!=v.SeatCount ||
                (v.ActiveMask & ~previous.ActiveMask)!=0 ||
                previous.Winner!=RidgeOutcome.Playing && (v.Winner!=previous.Winner || v.ActiveMask!=previous.ActiveMask)))
                throw new InvalidDataException("Participant state changed.");
            for(int seat=0;seat<v.SeatCount;seat++)
            {
                var row=v.Participants[seat];
                if(!row.ValidFor(v.SeatCount) ||
                    previous!=null && !row.Equals(previous.Participants[seat]))
                    throw new InvalidDataException("Invalid participant identity.");
                if(row.Team==v.Participants[viewer.Index].Team) friendly|=1<<seat;
            }
            int active=v.InPlay(viewer.Index) ? v.ActiveMask : 0, self=active & viewer.Bit;
            if((v.ActiveMask & ~all)!=0 || friendly==all || v.FriendlyMask!=friendly ||
                (v.HostileMask & ~(active & ~friendly))!=0 ||
                ((v.SightMask | v.ControlMask) & ~(active & friendly))!=0 ||
                (v.SightMask & v.ControlMask & self)!=self ||
                previous!=null && (v.HostileMask!=(previous.HostileMask & active) ||
                    v.SightMask!=(previous.SightMask & active) || v.ControlMask!=(previous.ControlMask & active)))
                throw new InvalidDataException("Invalid participant permissions.");
        }

        // Never infer an opponent's destination from a seat ID or a draw.
        // Verify an occupied pair only when the report already discloses both.
        private static void CheckHomes(DuelView v,DuelView? previous)
        {
            var map=v.Layout;
            if(!map.AcceptsRoster(v.SeatCount)) throw new InvalidDataException("Unsupported roster.");
            for(int seat=0;seat<v.SeatCount;seat++)
            {
                int pad=v.HomeFor(seat);
                if(pad==-1 && seat!=v.Seat) continue;
                if(!PadId.TryHome(map,pad,out var district) || seat!=v.Seat &&
                    (map.FreePlacement && v.Tick==0 && (v.Plan==0 || v.DeploymentConflict) ||
                     v.Config.Fog && !v.Paired || v.Paired && district.Index==v.HomePad) ||
                    previous!=null && previous.HomeFor(seat)>=0 && previous.HomeFor(seat)!=district.Index)
                    throw new InvalidDataException("Invalid disclosed homeland.");
            }
            if(!v.Paired || v.HomeFor(0)<0 || v.HomeFor(1)<0) return;
            for(int draw=0;draw<map.PairedDrawCount;draw++)
                if(map.PairedHomes(draw)==(v.HomeFor(0),v.HomeFor(1))) return;
            throw new InvalidDataException("Invalid occupied homeland pair.");
        }

        private static void CheckCivic(DuelView v,int seat)
        {
            var b=v.WorksFor(seat);
            if(b.Phase==SitePhase.None || v.FactionOf(seat)!=Side.Custodians) return;
            int pad=v.HomeFor(seat);
            if(!b.Independent)
            {
                if(!b.TryService(seat,v.Layout,out _) ||
                    pad>=0 && (!v.Layout.TryCampusForHome(pad,2,out var origin) || origin!=(b.X,b.Y)))
                    throw new InvalidDataException("Invalid linked civic hall.");
            }
            else if(!b.Committed && b.Phase==SitePhase.Seating && pad>=0 &&
                (!v.Layout.TryCampusForHome(pad,2,out _) || !v.Layout.TryCampusForHome(pad,3,out _)))
                throw new InvalidDataException("Missing civic return site.");
        }

        private static int ContactLimit(RidgeScaleSnapshot scale,int seats) =>
            checked(seats*RidgeCapacity.CombinedPerSeat(seats,scale.Profile));

        // Charge only what this seat is entitled to receive. An enemy's
        // public hull consumes a place, its undisclosed queue never does.
        private static void ChargeContact(ref RidgeCapacity.SeatClaims used,Contact c,bool own,
            int mobile,int sites,int combined)
        {
            used.AddLive(c.Kind,c.BuildTicks);
            if(own)
            {
                if((uint)c.Queued>mobile) throw new InvalidDataException("Invalid queue length.");
                used.Paid=checked(used.Paid+c.Queued);
            }
            if(!used.Fits(mobile,sites,combined))
                throw new InvalidDataException("Paid roster exceeds the capacity profile.");
        }

        // An unfounded dispatch or a carried workshop reserves one place
        // without appearing in the live structure list. Include it before
        // allocating the resident list even when the policy was lowered.
        private static void CheckOwner(DuelView v,RidgeCapacity.SeatClaims used,int housed)
        {
            var profile=v.Layout.Scale.Profile;
            used.Reserved=checked(RidgeCapacity.SiteCount(v)-used.Complete-used.Foundations);
            used.Housed=housed;
            if(!used.Fits(RidgeCapacity.MobilePerSeat(v.SeatCount,profile,0),profile.Sites,
                RidgeCapacity.CombinedPerSeat(v.SeatCount,profile)))
                throw new InvalidDataException("Occupied or reserved roster exceeds the capacity profile.");
        }

        // The wire carries a convenience summary of the first active depot in
        // roster order. A viewer owns only their own paid tickets.
        private static void ObserveStudy(ref Contact? first,ref int active,DuelView v,Contact c)
        {
            if(c.Seat!=v.Seat || c.Lab.Id==0) return;
            if(c.Health<=0 || c.Queued!=0 || !DirectiveCodec.ValidStudy(c.Kind,c.BuildTicks,c.GridMode,c.Lab))
                throw new InvalidDataException("Invalid active research producer.");
            // A suspended study still holds its subject. Use the admission
            // rule without repricing a paid job against newer settings.
            if(!RidgeAdvance.TryClaimSubject(ref active,c.Lab.Id))
                throw new InvalidDataException("Research subject assigned to multiple depots.");
            first??=c;
        }

        private static void CheckStudySummary(DuelView v,Contact? first)
        {
            RidgeStudy ticket=first?.Lab ?? default;
            if(v.ResearchSite!=(first?.Id ?? -1) || v.Research!=ticket.Id ||
                v.ResearchTicks!=ticket.Left || v.ResearchTotal!=ticket.Total ||
                v.StudyPaidAlloy!=ticket.Paid || v.StudyPaidRare!=ticket.PaidRare)
                throw new InvalidDataException("Research summary does not match the first active depot.");
        }

        private static void CheckPublishedRoster(DuelView v)
        {
            var profile=v.Layout.Scale.Profile;
            int limit=RidgeCapacity.MobilePerSeat(v.SeatCount,profile,0);
            int combined=RidgeCapacity.CombinedPerSeat(v.SeatCount,profile);
            Span<RidgeCapacity.SeatClaims> claims=stackalloc RidgeCapacity.SeatClaims[RidgeCapacity.Participants];
            claims.Clear();
            Contact? firstStudy=null;
            int activeStudies=0;
            foreach(var c in v.Contacts)
            {
                if(!v.InPlay(c.Seat)) throw new InvalidDataException("Invalid contact owner.");
                ChargeContact(ref claims[c.Seat],c,c.Seat==v.Seat,limit,profile.Sites,combined);
                ObserveStudy(ref firstStudy,ref activeStudies,v,c);
            }
            CheckStudySummary(v,firstStudy);
            CheckOwner(v,claims[v.Seat],v.Residents.Length);
        }

        internal static void WriteContact(BinaryWriter w,DuelView v,Contact c)
        {
            if(!v.InPlay(c.Seat) || c.Kind>RidgeDesigns.Last || !RidgeDesigns.Supports(v.FactionOf(c.Seat),c.Kind))
                throw new InvalidDataException("Invalid contact owner.");
            if(!RidgeAdvance.ValidDepotState(c.FieldStage,c.Kind,c.BuildTicks))
                throw new InvalidDataException("Invalid depot network state.");
            bool own = c.Seat == v.Seat;
            if(own && !RidgeStanding.ValidAssignment(c.Kind,c.State,c.Fire,c.Duty,c.Standby))
                throw new InvalidDataException("Invalid actor assignment.");
            if(!ActorId.TryCreate(c.Id,v.ActorIdLimit,out var actor))
                throw new InvalidDataException("Invalid contact identity.");
            w.Write(actor.Value); w.Write(c.Seat); w.Write((byte)c.Kind);
            w.Write(c.X); w.Write(c.Y); w.Write(c.Health); w.Write(c.Maximum);
            // Never serialize the rival's intent or economic state. Visible
            // foundations and the current public firing cue remain observable.
            if (own) { w.Write(c.TargetX); w.Write(c.TargetY); }
            w.Write(c.FiringAt);
            w.Write(own || !RidgeStats.Mobile(c.Kind) ? c.Pad : -1);
            w.Write(c.BuildTicks); w.Write((byte)c.FieldStage);
            bool assembly=false;
            if (RidgeFabrication.Product(c.Kind)!=default)
            {
                // A Watch contact can still carry the paid reservation.
                // Only the actual structure being assembled is public.
                assembly=c.Bay!=0 && (own || c.QueueTotal==0 || c.QueueTicks<c.QueueTotal);
                w.Write(assembly ? c.Bay : (byte)0);
                w.Write(assembly ? c.Fabricated : (byte)0);
            }
            WritePose(w,c,own,assembly);
            if (!own) return;
            w.Write((byte)c.Veteran); w.Write(c.NodeId); w.Write(c.Cargo); w.Write(c.CargoKind); w.Write(c.AttackId); w.Write(c.RepairId);
            w.Write(c.QueueTicks); w.Write(c.Queued); w.Write(c.RallyX); w.Write(c.RallyY);
            w.Write(c.QueueTotal); w.Write(c.BuildTotal); w.Write(c.PaidAlloy); w.Write(c.PaidRare);
            w.Write(c.WorkTicks); w.Write((byte)c.Next); w.Write((byte)c.State);
            w.Write((byte)c.Fire); w.Write((byte)c.Duty); w.Write((byte)c.Standby);
            if ((uint)c.Maintain > RidgeCapacity.Mobile)
                throw new InvalidDataException("Invalid production target.");
            w.Write((byte)c.Product); w.Write(c.Maintain);
            w.Write(c.HasRally); w.Write((byte)(c.RallyNode+1));
            if(c.Kind==Hull.Worker && c.State==Work.Build)
            {
                w.Write(c.Placement);
                if(c.Placement)
                {
                    w.Write((byte)c.PlannedKind); w.Write(c.PlannedX);
                    w.Write(c.PlannedY); w.Write(c.FoundationId);
                }
            }
        }

        private static void CheckProjectile(RidgeScaleSnapshot scale,int speed)
        {
            if (!Duel.TransitMounts(scale) || !Duel.GuardProjectileSpeed.Accepts(speed))
                throw new InvalidDataException("Incomplete projectile geometry or invalid speed.");
        }

        // Only the public survey chooses the number of words. The peer
        // cannot shorten a mask or address unused bits of its last word.
        internal static void WriteSeams(BinaryWriter w,SeamMask mask,int count)
        {
            if(!mask.Fits(count)) throw new InvalidDataException("Observation outside survey.");
            w.Write(mask.Low);
            if(count>SeamMask.WordBits) w.Write(mask.High);
        }

        internal static SeamMask ReadSeams(BinaryReader r,int count)
        {
            if(count<=0 || count>SeamMask.Capacity) throw new InvalidDataException("Invalid survey width.");
            var mask=new SeamMask(r.ReadUInt64(),count>SeamMask.WordBits ? r.ReadUInt64() : 0UL);
            if(!mask.Fits(count)) throw new InvalidDataException("Observation outside survey.");
            return mask;
        }

        // The public geometry stamp deliberately says nothing about private
        // deposits. Every report, including a resync, carries the complete
        // lawful subset. Rows are in survey ID order, signed millimetres.
        private static void WriteDeposits(BinaryWriter w,RidgeMap map,SeamMask known)
        {
            WriteSeams(w,known,map.SiteTotal);
            for(int id=0;id<map.SiteTotal;id++)
            {
                if(!known.Contains(id)) continue;
                if(!map.TrySite(id,out var site))
                    throw new InvalidDataException("Missing disclosed deposit.");
                w.Write(id); w.Write(site.X); w.Write(site.Y);
            }
        }

        private static void ReadDeposits(BinaryReader r,DuelView v,RidgeMap? previous)
        {
            int count=v.Layout.SiteTotal;
            var known=ReadSeams(r,count);
            if(known!=v.DisclosedSeams())
                throw new InvalidDataException("Deposit positions disagree with seat observations.");
            // The scratch lease ends after copying the disclosed subset, including on rejection.
            using var revealed=new RidgeCapacity.Scratch<(int Id,int X,int Y)>(count);
            var rows=revealed.Items;
            int used=0;
            for(int id=0;id<count;id++)
            {
                if(!known.Contains(id)) continue;
                if(r.ReadInt32()!=id)
                    throw new InvalidDataException("Unexpected deposit identity.");
                int x=r.ReadInt32(),y=r.ReadInt32();
                if(previous!=null && previous.TrySite(id,out var old) && (x!=old.X || y!=old.Y))
                    throw new InvalidDataException("A disclosed deposit moved.");
                rows[used++]=(id,x,y);
            }
            // Reuse only the previously validated immutable coordinate table.
            // All current occupancy, work, observation and grants remain new.
            try
            {
                v.Layout=previous!=null && previous.DisclosedDeposits==known
                    ? v.Layout.WithRecognizedDeposits(previous)
                    : v.Layout.WithDeposits(rows.Slice(0,used),host:false);
            }
            catch(ArgumentException e) { throw new InvalidDataException("Invalid deposit geometry.",e); }
        }

        private static void CheckReading(DuelView v,int id,int amount,int seen)
        {
            bool home=id==RidgeLayout.HomeNode(v.HomePad);
            if(seen < -1 || seen>v.Tick || amount < -1 || amount>RidgeConfig.MaxDeposit ||
                v.Observed(id) && (seen!=v.Tick || amount<0) ||
                seen<0 && (amount>=0)!=home ||
                !v.Layout.Active(v.Config,id) && (seen>=0 || amount>=0))
                throw new InvalidDataException("Invalid deposit survey or disclosure.");
            // An old measurement may exceed a newer budget. A current
            // reading can fall below the legal opening range after mining.
            if(!v.Observed(id) && (seen>=0 || amount<0)) return;
            var range=Duel.DepositRange(v.Layout,v.Config,id,v.SeatCount);
            if(amount>range.Max || !v.Observed(id) && amount<range.Min)
                throw new InvalidDataException("Invalid observed stock or opening budget.");
        }

        private static void WriteCursor(BinaryWriter w, long value)
        {
            if (value < 0) throw new InvalidDataException("Invalid event cursor.");
            w.Write(value);
        }

        public static void WriteView(BinaryWriter w, DuelView v, int sentRevision = -1, BattleEvent[]? batch = null)
        {
            if(v.IsAllSeatsObserver) throw new InvalidDataException("A local spectator report is not a player packet");
            if (v.Map != Arena.Ridge) throw new InvalidDataException("Unknown match map.");
            if (!Duel.ValidDeploymentCommitment(v.Plan)) throw new InvalidDataException("Invalid deployment commitment.");
            CheckProjectile(v.Layout.Scale,v.GuardSpeedMmPerSecond);
            if(v.Tick<0) throw new InvalidDataException("Invalid report tick.");
            var viewer=CheckViewer(v.SeatCount,v.Seat,v.Paired);
            CheckParticipants(v,viewer,null);
            if(!v.HasValidOutcome) throw new InvalidDataException("Invalid match result.");
            if((v.Paired ? !RidgeRoster.PairedReport(v) : v.Solo) ||
                v.HomePads.Length!=v.SeatCount || v.Campuses.Length!=v.SeatCount ||
                v.SurveyTicks.Length!=v.Layout.SiteTotal || v.Remaining.Length!=v.Layout.SiteTotal ||
                v.Own!=v.FactionOf(v.Seat) || v.HomePad!=v.HomeFor(v.Seat) ||
                !v.Layout.AcceptsHome(v.HomePad) ||
                !v.HomeWorks.Equals(v.WorksFor(v.Seat)) ||
                v.Contacts.Length>ContactLimit(v.Layout.Scale,v.SeatCount))
                throw new InvalidDataException("Inconsistent private view.");
            CheckHomes(v,null);
            CheckPublishedRoster(v);
            CheckWrecks(v);
            var known=v.DisclosedSeams();
            if(v.Layout.HasPrivateDeposits || v.Layout.DepositProposal || v.Layout.DisclosedDeposits!=known)
                throw new InvalidDataException("Unfiltered or incomplete deposit projection.");
            for(int i=0;i<v.Remaining.Length;i++)
                CheckReading(v,i,v.Remaining[i],v.Observed(i) ? v.Tick : v.SurveyTicks[i]);
            w.Write(Playing);
            w.Write(v.Tick); w.Write(v.Seat); w.Write(v.Winner); w.Write(v.Stock); w.Write(v.Plan);
            w.Write(RidgeTag);
            w.Write(v.Contacts.Length);
            w.Write(RidgeMountGeometry.AimRevision);
            foreach (char c in RidgeMountGeometry.Identity()) w.Write((byte)c);
            w.Write(v.GuardSpeedMmPerSecond);
            w.Write(v.SeatCount); w.Write(v.Paired);
            w.Write(v.ActiveMask); w.Write(v.FriendlyMask); w.Write(v.HostileMask);
            w.Write(v.SightMask); w.Write(v.ControlMask);
            foreach(var row in v.Participants)
            {
                w.Write((byte)row.Team);
                w.Write((byte)row.Faction); w.Write((byte)row.Controller);
            }
            DuelTransport.WriteRows(w,v,DuelTransport.Section.Contact);
            w.Write(v.Rare);
            w.Write(v.KeepAlloy); w.Write(v.KeepRare);
            // A new or resynchronizing peer receives the fixed-size public survey.
            // Subsequent states are independent of skipped snapshots.
            w.Write(v.Layout.FreePlacement);
            w.Write(v.DeploymentConflict);
            w.Write(sentRevision < 0);
            if (sentRevision < 0)
                for(int i=0;i<RidgeMap.Fields;i++) w.Write(v.Layout[i]);
            // A matching plan can produce different land under another
            // generator. Bind every frame, even when the fields are omitted.
            w.Write(v.Layout.Survey.SurveyStamp);
            w.Write((byte)v.AlloyFraction); w.Write((byte)v.RareFraction);
            foreach(int pad in v.HomePads) w.Write(pad);
            w.Write(v.Doctrine); w.Write(v.Siege); w.Write(v.Delivered); w.Write(v.DeliveredRare);
            w.Write(v.Research); w.Write(v.ResearchSite); w.Write(v.ResearchTicks); w.Write(v.ResearchTotal);
            w.Write((byte)v.Fit); w.Write(v.NetworkReady); w.Write(v.NetworkBuilt);
            w.Write(v.StudyPaidAlloy); w.Write(v.StudyPaidRare);
            WriteSeams(w,v.ObservedSeams,v.Layout.SiteTotal);
            w.Write(v.Remaining.Length);
            for(int i=0;i<v.Remaining.Length;i++)
            {
                w.Write(v.Remaining[i]);
                w.Write(v.Observed(i) ? v.Tick : v.SurveyTicks[i]);
            }
            w.Write(v.DeadPosition); w.Write(v.Solo); w.Write(v.Paused); w.Write(v.ConfigRevision); w.Write(v.Config.Hash);
            bool full = v.ConfigRevision != sentRevision;
            w.Write(full);
            if (full)
            {
                w.Write(RidgeConfig.Version);
                w.Write(RidgeConfig.Count);
                for (int i = 0; i < RidgeConfig.Count; i++) w.Write(v.Config[i]);
            }
            WriteDeposits(w,v.Layout,known);
            WriteOperations(w,v);
            // Standalone captures carry the recent local history. On TCP the
            // writer supplies only the contiguous events owed for this state.
            int eventCount=batch?.Length ?? v.Events.Length;
            long through = v.EventSerial;
            if (through < eventCount || v.EffectsThrough > through ||
                eventCount > (batch == null ? BattleEvent.HistoryLimit : BattleEvent.NetworkLimit))
                throw new InvalidDataException();
            WriteCursor(w, through); WriteCursor(w, v.EffectsThrough);
            w.Write(eventCount);
            using var slots=new RidgeCapacity.Scratch<byte>(eventCount);
            var links=new BattleEvent.FlightLinks(slots.Items);
            for(int i=0;i<eventCount;i++)
            {
                var e=batch==null ? v.Events[i] : batch[i];
                if (e.Tick < 0 || e.Tick > v.Tick || v.Tick - e.Tick >= BattleEvent.NetworkTicks)
                    throw new InvalidDataException();
                if (!ValidEvent(v, e) || e.Serial != through-eventCount+i+1 ||
                    !links.Accept(i,e))
                    throw new InvalidDataException();
                WriteCursor(w, e.Serial); w.Write(e.Tick); w.Write(e.Source); w.Write(e.Target);
                w.Write(e.X); w.Write(e.Y); w.Write(e.TX); w.Write(e.TY);
                w.Write(e.Damage); w.Write(e.Lethal); w.Write(e.Repaired);
                w.Write(BattleOutcomeCode.Encode(e));
                w.Write((byte)e.Phase); w.Write(e.LaunchSerial);
                w.Write(e.Z); w.Write(e.TZ);
                // Only an observed launch discloses its bore. No aim
                // endpoint, intended range or direction on later phases.
                if (e.Phase == RidgeEventPhase.Launch)
                {
                    w.Write(e.BoreX); w.Write(e.BoreY); w.Write(e.BoreZ);
                }
            }
        }

        private static void WriteHeading(BinaryWriter w,int heading)
        {
            if(!DirectiveCodec.Bearing(heading)) throw new InvalidDataException("Invalid bearing.");
            w.Write((ushort)heading);
        }

        private static int ReadHeading(BinaryReader r)
        {
            int heading=r.ReadUInt16();
            return DirectiveCodec.Bearing(heading) ? heading : throw new InvalidDataException("Invalid bearing.");
        }

        // Only actual visible machinery is public. A reported assembly is
        // already materialized. Intent, queued destinations and the lab are
        // filtered again here even when supplied a richer local contact.
        private static void WritePose(BinaryWriter w,Contact c,bool own,bool assembly)
        {
            WriteHeading(w,c.Heading);
            if (own || assembly) WriteHeading(w,c.PlannedHeading);
            if (assembly) { w.Write(c.PlannedX); w.Write(c.PlannedY); }
            if (!own) return;
            var orders=c.Orders;
            if (orders.Length>DirectiveCodec.QueueLimit) throw new InvalidDataException("Order queue too long.");
            w.Write((byte)c.Flags);
            w.Write(checked((ushort)orders.Length));
            foreach (var d in orders) DirectiveCodec.Write(w,d);
            w.Write(c.GridMode);
            w.Write(c.Lab.Id);
            if(c.Lab.Id!=0)
            {
                w.Write(c.Lab.Left); w.Write(c.Lab.Total);
                w.Write(c.Lab.Paid); w.Write(c.Lab.PaidRare);
            }
        }

        private static void ReadPose(BinaryReader r,Contact c,bool own)
        {
            c.Heading=ReadHeading(r);
            if (own || c.Bay!=0) c.PlannedHeading=ReadHeading(r);
            if (c.Bay!=0)
            {
                c.PlannedX=r.ReadInt32();
                c.PlannedY=r.ReadInt32();
                if(!OnMap(c.PlannedX,c.PlannedY)) throw new InvalidDataException("Invalid assembly centre.");
            }
            if (!own) return;
            c.Flags=(OrderFlags)r.ReadByte();
            int count=r.ReadUInt16();
            if(!DirectiveCodec.KnownFlags(c.Flags) || count>DirectiveCodec.QueueLimit ||
                count!=0 && !RidgeStats.Mobile(c.Kind)) throw new InvalidDataException("Invalid command state.");
            if(count!=0) c.Orders=new Directive[count];
            for (int i=0;i<count;i++)
            {
                var d=DirectiveCodec.Read(r);
                if(!DirectiveCodec.Queued(d,c.Id)) throw new InvalidDataException("Invalid pending order.");
                c.Orders[i]=d;
            }
            c.GridMode=r.ReadByte();
            var study=new RidgeStudy { Id=r.ReadInt32() };
            if(study.Id!=0)
            {
                study.Left=r.ReadInt32(); study.Total=r.ReadInt32();
                study.Paid=r.ReadInt32(); study.PaidRare=r.ReadInt32();
            }
            c.Lab=study;
            if(!DirectiveCodec.ValidStudy(c.Kind,c.BuildTicks,c.GridMode,c.Lab))
                throw new InvalidDataException("Invalid facility report.");
        }

        private static void WriteCrew(BinaryWriter w,CrewInfo c,Hull? hull,int veteran)
        {
            if(!c.ValidFor(hull,veteran)) throw new InvalidDataException("Invalid crew summary.");
            w.Write(c.Lineage); w.Write((byte)c.Members); w.Write((byte)c.Originals);
            w.Write(c.Replacements); w.Write(c.Credits); w.Write((byte)c.Honours); w.Write((byte)c.Rank);
        }

        private static CrewInfo ReadCrew(BinaryReader r,Hull? hull,int veteran)
        {
            var c=new CrewInfo { Lineage=r.ReadInt32(), Members=r.ReadByte(), Originals=r.ReadByte(),
                Replacements=r.ReadInt32(), Credits=r.ReadInt32(), Honours=r.ReadByte(), Rank=r.ReadByte() };
            if(!c.ValidFor(hull,veteran)) throw new InvalidDataException("Invalid crew summary.");
            return c;
        }

        private static void WriteJob(BinaryWriter w,Job job)
        {
            w.Write(job.Id); w.Write((byte)job.Kind); w.Write(job.Duration); w.Write(job.DeployTicks);
            w.Write(job.Alloy); w.Write(job.Rare); w.Write(job.DonorId); w.Write(job.Returning);
        }

        private static Job ReadJob(BinaryReader r)
        {
            var j=new Job { Id=r.ReadInt32(), Kind=(Hull)r.ReadByte(), Duration=r.ReadInt32(),
                DeployTicks=r.ReadInt32(), Alloy=r.ReadInt32(), Rare=r.ReadInt32(), DonorId=r.ReadInt32(), Returning=Flag(r) };
            if(j.Id<=0 || !RidgeStanding.Recruit(j.Kind) || j.Duration<=0 || j.DeployTicks<0 ||
                j.Alloy<0 || j.Rare<0 || j.DonorId<0 || (j.Returning && j.DonorId==0) ||
                (j.DonorId>0 && (j.Alloy!=0 || j.Rare!=0 || j.Kind!=Hull.Worker))) throw new InvalidDataException();
            return j;
        }

        internal static void WriteMember(BinaryWriter w,DuelView v,Contact actor)
        {
            if(actor.Seat!=v.Seat) return;
            if(RidgeStats.Mobile(actor.Kind)) WriteCrew(w,actor.Crew,actor.Kind,actor.Veteran);
            var jobs=actor.Jobs;
            if(jobs.Length!=actor.Queued) throw new InvalidDataException();
            if(actor.Queued==0) return;
            w.Write(actor.DeployTicks);
            foreach(var j in jobs) WriteJob(w,j);
        }

        // Only owner contacts appear here. Job IDs belong to one side and
        // travel with the paid quote, including during a blocked deployment.
        private static void WriteRoster(BinaryWriter w,DuelView v)
        {
            w.Write(v.Cancelled.Id!=0);
            if(v.Cancelled.Id!=0) WriteJob(w,v.Cancelled);
            if(v.HonourRoll.Length>CrewInfo.RollLimit) throw new InvalidDataException();
            w.Write((byte)v.HonourRoll.Length);
            foreach(var c in v.HonourRoll) WriteCrew(w,c,null,0);
            DuelTransport.WriteRows(w,v,DuelTransport.Section.Roster);
        }

        private static void ReadRoster(BinaryReader r,DuelView v)
        {
            if(Flag(r)) v.Cancelled=ReadJob(r);
            var paid=new PaidTicketSet();
            int count=r.ReadByte();
            if(count>CrewInfo.RollLimit) throw new InvalidDataException();
            if(count>0) v.HonourRoll=new CrewInfo[count];
            for(int i=0;i<count;i++) v.HonourRoll[i]=ReadCrew(r,null,0);
            foreach(var u in v.Units)
            {
                // Check the fixed survey boundary for both seats. Temporary
                // obstructions can legitimately appear in a paid bay.
                if (u.Bay!=0)
                {
                    var lot=RidgeFabrication.Lot(u);
                    if (!v.Layout.Contains(lot.X-lot.HalfX,lot.Y-lot.HalfY) ||
                        !v.Layout.Contains(lot.X+lot.HalfX,lot.Y+lot.HalfY))
                        throw new InvalidDataException("Assembly outside survey.");
                }
                if(u.Seat!=v.Seat) continue;
                if(RidgeStats.Mobile(u.Kind)) u.Crew=ReadCrew(r,u.Kind,u.Veteran);
                if(RidgeFabrication.Product(u.Kind)!=default &&
                    (u.Queued!=(u.Bay==0 ? 0 : 1) ||
                     u.Fabricated!=RidgeFabrication.Stage(u.QueueTotal,u.QueueTicks))) throw new InvalidDataException();
                if(u.Queued==0)
                {
                    if(u.QueueTicks!=0) throw new InvalidDataException("Training countdown without a ticket.");
                    continue;
                }
                if(!RidgeEconomy.Trainer(u.Kind)) throw new InvalidDataException();
                u.DeployTicks=r.ReadInt32();
                u.Jobs=new Job[u.Queued];
                for(int i=0;i<u.Jobs.Length;i++)
                {
                    var job=ReadJob(r);
                    if(!RidgeDesigns.Supports(v.Own,job.Kind) || !RidgeEconomy.CanTrain(u.Kind,job.Kind) ||
                        !paid.Add(v.Seat,job.Id,i==0 ? 0 : u.Jobs[i-1].Id))
                        throw new InvalidDataException();
                    u.Jobs[i]=job;
                }
                var h=u.Jobs[0];
                if(h.Kind!=u.Next || h.Duration!=u.QueueTotal || h.Alloy!=u.PaidAlloy ||
                    h.Rare!=u.PaidRare || !Duel.TrainingClockFits(u.QueueTicks,u.DeployTicks,
                        h.Duration,h.DeployTicks,h.Returning))
                    throw new InvalidDataException("Invalid reported training ticket or countdown.");
            }
        }

        // Per-seat status follows the confirmed rules. The owned roster
        // determines the number and order of contact annotations on both ends.
        // Dynamic observations are private. Only the immutable generator
        // parameters contribute to the board agreement and the saved survey.
        private static void CheckSpan(DuelView v,int i,int y,int far,RidgePassage p)
        {
            var survey=v.Layout.Survey;
            if(p.Built ? !survey.BridgeCoordinate(i,y,far) :
                survey.PublicSpan(i) || p.Open || y!=survey.SpanNearY(i) || far!=survey.SpanFarY(i))
                throw new InvalidDataException("Invalid surveyed crossing.");
            if(p.Cable && (!p.Built || !survey.IsField(i) || !v.Layout.FreePlacement))
                throw new InvalidDataException("Invalid bridge class.");
            if(p.LastSeen < -1 || p.LastSeen>v.Tick || p.Seen && p.LastSeen!=v.Tick ||
                p.Warning<0 || p.Health<0 || p.Health>p.Maximum || p.Builder<0 ||
                p.Open!=(p.Health>0 || p.Warning>0) || p.Warning>0 && p.Health>0)
                throw new InvalidDataException("Invalid observed crossing.");
            if(p.Builder==0)
            {
                if(p.Y!=y || p.FarY!=far || p.Left!=0 || p.Total!=0)
                    throw new InvalidDataException("Unowned crossing proposal.");
                return;
            }
            if(p.Built ? p.Y!=y || p.FarY!=far : !survey.BridgeCoordinate(i,p.Y,p.FarY))
                throw new InvalidDataException("Invalid proposed footings.");
            // A visible crew identifies an observed site. A rival's orders
            // and remaining work are never included in that observation.
            var actor=v.ReportedContact(p.Builder);
            if(!v.InPlay(p.Side) || actor==null || actor.Seat!=p.Side || !RidgeBridgePermit.Builder(actor.Kind) ||
                (p.Side==v.Seat ? actor.State!=Work.Engineer || p.Total<=0 || p.Left<=0 ||
                    p.Total<p.Left || actor.WorkTicks!=p.Left : !p.Seen || p.Left!=0 || p.Total!=0))
                throw new InvalidDataException("Invalid crossing builder.");
            for(int j=0;j<i;j++)
                if(v.Passages[j].Builder==p.Builder) throw new InvalidDataException("Duplicate crossing builder.");
        }

        private static void CheckOwnedSpans(DuelView v)
        {
            for(int i=0;i<v.Passages.Length;i++)
            {
                var p=v.Passages[i];
                if(p.Builder>0 && p.Side==v.Seat && v.ReportedContact(p.Builder)?.Span!=i)
                    throw new InvalidDataException("Builder assigned to another crossing.");
            }
        }

        private static void WriteSpans(BinaryWriter w,DuelView v)
        {
            var map=v.Layout;
            if(v.Passages.Length!=map.SpanCount) throw new InvalidDataException();
            for(int i=0;i<v.Passages.Length;i++)
            {
                var p=v.Passages[i];
                int y=map.SpanNearY(i), far=map.SpanFarY(i);
                if(p.Built!=map.BuiltMask.Contains(i) || p.Cable!=map.Cable(i) || p.Open!=map.Open(i))
                    throw new InvalidDataException("Crossing differs from the published map.");
                if(p.Side!=v.Seat) p.Left=p.Total=0;
                CheckSpan(v,i,y,far,p);
                w.Write(y); w.Write(far);
                w.Write(p.Built); w.Write(p.Cable);
                w.Write(p.Seen); w.Write(p.Open); w.Write(p.Health); w.Write(p.Warning); w.Write(p.LastSeen);
                w.Write(p.Builder);
                if(p.Builder>0)
                {
                    w.Write(p.Y); w.Write(p.FarY);
                    w.Write((byte)p.Side); w.Write(p.Left); w.Write(p.Total);
                }
            }
            CheckOwnedSpans(v);
        }

        private static void ReadSpans(BinaryReader r,DuelView v,DuelView? previous)
        {
            int count=v.Layout.SpanCount;
            const int MinimumSpanBytes=6*sizeof(int)+4*sizeof(byte);
            var source=r.BaseStream;
            long available=source.CanSeek ? Math.Min(DuelTransport.MaxReport,source.Length-source.Position) : DuelTransport.MaxReport;
            if((long)count*MinimumSpanBytes>available)
                throw new InvalidDataException("Truncated or oversized crossing report.");
            v.Passages=new RidgePassage[count];
            PassageSet mask=default,built=default,cables=default;
            using var scratch=new RidgeCapacity.Scratch<int>(v.Layout.DeckSiteCount);
            var sites=scratch.Items.Slice(0,count);
            var farSites=scratch.Items.Slice(count);
            for(int i=0;i<v.Passages.Length;i++)
            {
                int value=sites[i]=r.ReadInt32(), opposite=farSites[i]=r.ReadInt32();
                var p=new RidgePassage { Y=value,FarY=opposite,Built=Flag(r),Cable=Flag(r),Seen=Flag(r),Open=Flag(r),
                    Maximum=v.Config.SpanHP,Health=r.ReadInt32(),Warning=r.ReadInt32(),LastSeen=r.ReadInt32(),
                    Builder=r.ReadInt32(),Side=-1 };
                if(p.Builder>0)
                {
                    p.Y=r.ReadInt32(); p.FarY=r.ReadInt32();
                    p.Side=r.ReadByte(); p.Left=r.ReadInt32(); p.Total=r.ReadInt32();
                }
                CheckSpan(v,i,value,opposite,p);
                // A full survey refresh cannot undo a known footing. A
                // breach changes passability, never the installed endpoints.
                if(previous!=null && v.InPlay(v.Seat) && previous.Layout.BuiltMask.Contains(i) &&
                    (!p.Built || previous.Layout.SpanNearY(i)!=value || previous.Layout.SpanFarY(i)!=opposite ||
                     previous.Layout.Cable(i)!=p.Cable))
                    throw new InvalidDataException("Changed installed crossing.");
                v.Passages[i]=p;
                if(p.Open) mask=mask.With(i);
                if(p.Built) built=built.With(i);
                if(p.Cable) cables=cables.With(i);
            }
            // The prior packet can have a stale structure at a now-visible
            // landing. Decode against public geometry before adding this
            // packet's authorized sites and remembered obstacles.
            if(v.Layout.FreePlacement && built!=v.Layout.BuiltMask)
                v.Layout=v.Layout.WithSites(Array.Empty<RidgeSite>());
            try { v.Layout=v.Layout.WithWorks(mask,sites,built,0,cables,farSites); }
            catch(ArgumentException error) { throw new InvalidDataException("Invalid crossing geometry",error); }
        }

        // Scoped stat edits are private to a solo session. The preset stays
        // canonical and only the changed field/value pairs need extra bytes.
        private static void WriteProfile(BinaryWriter w,RidgeConfig source,RidgeConfig? line)
        {
            if(line!=null && line!=source)
                for(int k=0;k<RidgeConfig.Count;k++)
                    if(line[k]!=source[k]) w.Write(RidgeScope.Pack(k,line[k]));
            w.Write(-1);
        }

        private static RidgeConfig? ReadProfile(BinaryReader r,DuelView v,Contact? u)
        {
            RidgeConfig? line=null;
            int previous=-1;
            for(;;)
            {
                int pair=r.ReadInt32();
                if(pair==-1) return line;
                int key=RidgeScope.Index(pair),value=RidgeScope.Value(pair);
                if(key<=previous || !RidgeScope.Supported(key) || (u==null && !RidgeScope.Renewable(key)) ||
                    (u!=null && !RidgeScope.Matches(key,u.Kind,v.Own)) || value==v.Config[key] ||
                    !(line??v.Config).TrySet(key,value,out var updated)) throw new InvalidDataException();
                previous=key;
                line=updated;
            }
        }

        private static bool SurveyPoint(RidgeMap map,int x,int y) =>
            x>=RidgeLayout.OriginX-map.Margin && x<=RidgeLayout.OriginX+map.Margin && y>=map.Top && y<=map.Bottom;

        // Dock orders and live actors use the exact dry lip. A stale obstacle
        // retains only its centre. Recover its axes from public shore geometry.
        private static bool Building(Hull kind) =>
            RidgeDesigns.Building(kind);

        private static bool SitePoint(RidgeMap map,Hull kind,int x,int y,int heading) =>
            SurveyPoint(map,x,y) && (kind!=Hull.Dock ||
                map.Coast.TryDock(x,y,out _,heading:heading));

        // Live buildings already travel as contacts. Only the additional
        // stale silhouettes use the history count. Index just the site IDs and
        // retain map order when emitting them, even with large mobile rosters.
        // Reusing the ownership check depends only on site IDs and owners.
        // Linked actors have stable IDs, kinds and owners. Current positions,
        // headings and dimensions are always written from the new view.
        internal sealed class SiteLedger
        {
            private readonly RidgeMap.Rows<RidgeSite> sites;
            internal readonly Dictionary<int,int> Stale;
            internal readonly int Live;
            internal SiteLedger(RidgeMap.Rows<RidgeSite> sites,int live,Dictionary<int,int> stale)
            {
                this.sites=sites;
                Live=live;
                Stale=stale;
            }

            internal bool Matches(RidgeMap.Rows<RidgeSite> rows)
            {
                if(rows.Length!=sites.Length) return false;
                for(int i=0;i<rows.Length;i++)
                    if(rows[i].Id!=sites[i].Id || rows[i].Seat!=sites[i].Seat) return false;
                return true;
            }
        }

        private static void WriteRemembered(BinaryWriter w,DuelView v)
        {
            var limits=new RidgeCapacity.SiteLimits(v.Layout,v.SeatCount,v.Paired);
            var sites=v.Layout.Structures;
            if(sites.Length>(long)limits.Live+DuelTransport.MaxSiteRows)
                throw new InvalidDataException("Too many site rows.");
            var body=w.BaseStream as DuelTransport.ReportBody;
            int live;
            Dictionary<int,int> stale;
            if(body?.Sites is SiteLedger ledger && ledger.Matches(sites))
            {
                live=ledger.Live;
                stale=ledger.Stale;
            }
            else
            {
                stale=new Dictionary<int,int>(sites.Length);
                foreach(var site in sites)
                    if(!v.IsParticipantSeat(site.Seat) || site.Id<=0 || site.Id>limits.IdLimit || !stale.TryAdd(site.Id,site.Seat))
                        throw new InvalidDataException("Invalid structure owner or repeated site.");
                live=0;
                Span<int> buildings=stackalloc int[RidgeCapacity.Participants];
                buildings.Clear();
                foreach(var u in v.Contacts)
                {
                    if(!v.InPlay(u.Seat)) throw new InvalidDataException("Invalid building participant.");
                    bool mobile=RidgeStats.Mobile(u.Kind);
                    if(stale.Remove(u.Id,out int owner) && (owner!=u.Seat || mobile))
                        throw new InvalidDataException("A site has inconsistent ownership.");
                    if(mobile) continue;
                    if(++buildings[u.Seat]>v.Layout.Scale.Profile.Sites)
                        throw new InvalidDataException("Too many sites for this owner.");
                    live++;
                }
                if(body!=null) body.Sites=new SiteLedger(sites,live,stale);
            }
            if(!limits.FitsReader(live,stale.Count,DuelTransport.MaxReport-sizeof(int),RidgeCapacity.Wire.SiteBytes) ||
                stale.Count!=0 && (!v.Config.Fog || stale.ContainsValue(v.Seat)))
                throw new InvalidDataException("Too many or invalid building memories.");
            w.Write(stale.Count);
            if(stale.Count==0) return;
            var dated=new Dictionary<int,RidgeExploration.Building>(stale.Count);
            foreach(var mark in v.KnownBuildings)
                if(!mark.VisibleNow && stale.ContainsKey(mark.Id)) dated.Add(mark.Id,mark);
            foreach(var site in v.Layout.Structures)
            {
                if(!stale.ContainsKey(site.Id)) continue;
                int tick=-1;
                if(dated.TryGetValue(site.Id,out var observation))
                {
                    if(site.Seat!=observation.ObservedOwnerSeat || site.Kind!=observation.Kind ||
                        site.X!=observation.X || site.Y!=observation.Y ||
                        observation.LastSeenTick< -1 || observation.LastSeenTick>v.Tick)
                        throw new InvalidDataException("Invalid building observation.");
                    tick=observation.LastSeenTick;
                }
                w.Write(site.Id); w.Write((byte)site.Seat); w.Write((byte)site.Kind); w.Write(site.X); w.Write(site.Y);
                WriteHeading(w,site.Heading);
                w.Write(site.LocalHalfX); w.Write(site.LocalHalfY);
                w.Write(tick);
            }
        }

        private static void ReadRemembered(BinaryReader r,DuelView v)
        {
            int count=r.ReadInt32();
            var limits=new RidgeCapacity.SiteLimits(v.Layout,v.SeatCount,v.Paired);
            if((uint)count>DuelTransport.MaxSiteRows || count>0 && !v.Config.Fog)
                throw new InvalidDataException("Too many building reports");
            // Report images are bounded. For live sockets, grow only as
            // complete validated rows arrive, never from an advertised count.
            var sites=new List<RidgeSite>(Math.Min(limits.Live,v.Units.Length));
            List<RidgeExploration.Building>? marks=null;
            var ids=new HashSet<int>();
            foreach(var u in v.Units)
            {
                ids.Add(u.Id);
                if(u.Pad!=-1) throw new InvalidDataException("Fixed lot in a free match");
                if(!RidgeStats.Mobile(u.Kind))
                {
                    if(!SitePoint(v.Layout,u.Kind,u.X,u.Y,u.Heading)) throw new InvalidDataException();
                    var site=RidgeSiting.Site(v.Layout,u.Id,u.Seat,u.Kind,u.X,u.Y,u.Heading);
                    sites.Add(site);
                    if(v.Config.Fog && u.Seat!=v.Seat)
                        (marks??=new()).Add(new RidgeExploration.Building(u.Id,u.Seat,u.Kind,site.X,site.Y,true,-1));
                }
                if(u.Seat!=v.Seat || u.Kind!=Hull.Worker || u.State!=Work.Build) continue;
                if(!u.Placement || !RidgeDesigns.Supports(v.Own,u.PlannedKind) ||
                   !SitePoint(v.Layout,u.PlannedKind,u.PlannedX,u.PlannedY,u.PlannedHeading) ||
                   u.FoundationId!=0 && !v.Units.Exists(c=>c.Id==u.FoundationId && c.Seat==u.Seat &&
                        c.X==u.PlannedX && c.Y==u.PlannedY && c.Heading==u.PlannedHeading &&
                        c.Kind==u.PlannedKind && c.BuildTicks>0))
                    throw new InvalidDataException("Invalid owner work site");
            }
            long available=DuelTransport.MaxReport-sizeof(int);
            if(r.BaseStream.CanSeek) available=Math.Min(available,r.BaseStream.Length-r.BaseStream.Position);
            if(!limits.FitsReader(sites.Count,count,available,RidgeCapacity.Wire.SiteBytes))
                throw new InvalidDataException("Too many combined site rows.");
            for(int i=0;i<count;i++)
            {
                int id=r.ReadInt32(), owner=r.ReadByte(); Hull kind=(Hull)r.ReadByte();
                int x=r.ReadInt32(),y=r.ReadInt32();
                if(id<=0 || id>limits.IdLimit || !ids.Add(id) || !v.IsParticipantSeat(owner) || owner==v.Seat || !Building(kind) ||
                    !RidgeDesigns.Supports(v.FactionOf(owner),kind) || !SurveyPoint(v.Layout,x,y))
                    throw new InvalidDataException();
                int heading=ReadHeading(r);
                var site=new RidgeSite(id,owner,kind,x,y,heading,v.Layout.Scale);
                if(site.LocalHalfX!=r.ReadInt32() || site.LocalHalfY!=r.ReadInt32())
                    throw new InvalidDataException("Invalid remembered footprint.");
                int tick=r.ReadInt32();
                if(tick< -1 || tick>v.Tick) throw new InvalidDataException("Invalid building report date.");
                if(kind==Hull.Dock)
                {
                    if(!RidgeSiting.TryShore(v.Layout,site,out var shore))
                        throw new InvalidDataException("Invalid remembered dock");
                    site=RidgeSiting.Site(v.Layout,id,owner,kind,shore.X,shore.Y,heading);
                    if(site.X!=x || site.Y!=y || site.Heading!=heading) throw new InvalidDataException("Dock moved");
                }
                sites.Add(site);
                (marks??=new()).Add(new RidgeExploration.Building(id,owner,kind,x,y,false,tick));
            }
            v.Layout=v.Layout.WithSites(sites.ToArray(),
                RidgeSiting.Equipment(v));
            if(marks!=null) v.SetRememberedBuildings(marks.ToArray());
        }

        // A signed survey slot, or -1 when no crossing is ordered.
        // The physical survey owns the available slots on both peers.
        private static int CheckSpanId(int slots,int id)
        {
            if((uint)slots>RidgeMap.MaxPassages || id < -1 || id>=slots)
                throw new InvalidDataException("Crossing order outside the survey.");
            return id;
        }

        internal static void WriteSpanId(BinaryWriter w,int slots,int id) =>
            w.Write(CheckSpanId(slots,id));

        internal static int ReadSpanId(BinaryReader r,int slots) =>
            CheckSpanId(slots,r.ReadInt32());

        internal static void WriteActorOperations(BinaryWriter w,DuelView v,Contact u)
        {
            if(u.Seat==v.Seat && u.State==Work.Fell && !RidgeFeature.ValidFellingTarget(v.Layout,u.Flags,u.AimSite))
                throw new InvalidDataException("Invalid actor feature target.");
            w.Write(u.FaceX); w.Write(u.FaceY);
            WriteDetail(w,u,u.Seat==v.Seat);
            if(u.Seat!=v.Seat) return;
            w.Write(u.Speed); w.Write(u.Reach); w.Write(u.Damage); w.Write(u.Period);
            if(v.Solo) WriteProfile(w,v.Config,u.ActorStats);
            w.Write((byte)(u.AimSite+1)); w.Write(u.Rounds); w.Write(u.AmmoPack); w.Write(u.ResupplyId);
            w.Write(u.Capturing); w.Write(u.Concealed); w.Write(u.Jamming);
            if(u.Kind==Hull.Scout) w.Write(u.JammerId);
            w.Write(u.GridHeld); w.Write(u.BoardingId); w.Write(u.WreckId); w.Write(u.Scrap);
            w.Write(u.HoldPost); w.Write(u.BlockedExit); w.Write(u.Evacuating); w.Write(u.RouteHeld); w.Write(u.EscortId);
            WriteSpanId(w,v.Layout.SpanCount,u.Span);
        }

        private static ForestCue CheckBearing(DuelView view,int observer,int code,int previous)
        {
            if(!view.Config.Fog || !view.InPlay(view.Seat) || view.Winner>=0 ||
               observer<=0 || (uint)code>=ForestCue.Sectors || code<=previous)
                throw new InvalidDataException("Invalid bearing.");
            var cue=new ForestCue(observer,code);
            var actor=view.ReportedContact(observer);
            if(actor==null || actor.Seat!=view.Seat || actor.Health<=0 || actor.BuildTicks!=0 ||
                !RidgeStats.Mobile(actor.Kind) || RidgeStats.Marine(actor.Kind) ||
                cue.Kind is ForestCueKind.Scan or ForestCueKind.Return &&
                    (actor.Kind!=Hull.Scout || actor.State!=Work.Idle || cue.Focused && !actor.Jamming))
                throw new InvalidDataException("Invalid bearing receiver.");
            return cue;
        }

        private static void WriteBearings(BinaryWriter w,DuelView view)
        {
            if(view.ForestCues.Length>ForestCue.Sectors) throw new InvalidDataException("Invalid bearing count.");
            w.Write((byte)view.ForestCues.Length);
            int previous=-1;
            foreach(var cue in view.ForestCues)
            {
                int code=cue.Code;
                CheckBearing(view,cue.Observer,code,previous);
                w.Write((byte)code);
                w.Write(cue.Observer);
                previous=code;
            }
        }

        private static void ReadBearings(BinaryReader r,DuelView view)
        {
            int count=r.ReadByte();
            if(count>ForestCue.Sectors) throw new InvalidDataException("Invalid bearing count.");
            if(count==0) return;
            var cues=new ForestCue[count];
            int previous=-1;
            for(int i=0;i<count;i++)
            {
                int code=r.ReadByte();
                cues[i]=CheckBearing(view,r.ReadInt32(),code,previous);
                previous=code;
            }
            view.SetForestCues(cues);
        }

        // The report envelope budgets bytes. Cutting work itself has no
        // station allowance shared with serialization or other seats.
        private static long CutPayload(int count,bool pending,long usedBytes)
        {
            long bytes=checked((long)count*RidgeMap.CutRowBytes(pending));
            if(count<0 || usedBytes<0 || bytes>DuelTransport.MaxReport-2*sizeof(int)-usedBytes)
                throw new InvalidDataException("Clearing records exceed the report byte budget.");
            return bytes;
        }

        internal static void WriteCutRows(BinaryWriter writer,RidgeMap map,RidgeMap.Cut[] records,bool pending,long usedBytes)
        {
            CutPayload(records.Length,pending,usedBytes);
            writer.Write(records.Length);
            if(records.Length>0)
                RidgeMap.TransferCuts(new MatchStream(writer),map,records,pending,wireCount:records.Length);
        }

        internal static RidgeMap.Cut[] ReadCutRows(BinaryReader reader,RidgeMap map,bool pending,long usedBytes)
        {
            int count=reader.ReadInt32();
            long bytes=CutPayload(count,pending,usedBytes);
            if(count==0) return Array.Empty<RidgeMap.Cut>();
            var input=reader.BaseStream;
            if(input.CanSeek && input.Length-input.Position<bytes)
                throw new InvalidDataException("Truncated clearing records.");
            return RidgeMap.TransferCuts(new MatchStream(reader),map,null,pending,wireCount:count,streamRows:!input.CanSeek);
        }

        // The same eligibility applies before either field is narrowed
        // and when it is read back. Hidden sites carry no live progress.
        private static void CheckFeature(DuelView v,int id,RidgeFeature f)
        {
            if((uint)f.WorkTicks>ushort.MaxValue || f.WorkTicks>0 &&
               (!f.Seen || f.Health<=0 || !RidgeFeature.IsGrove(id) || f.WorkTicks>RidgeFelling.MaxTicks))
                throw new InvalidDataException("Invalid grove work.");
            if(RidgeFeature.Relay(id))
            {
                bool own=v.Layout.ServiceId(v.HomePad)==id;
                int peers=v.SightMask & ~(1<<v.Seat);
                if(!f.Seen && f.Health!=0 || (f.HostileRelay || f.RelaySight) && (!f.Seen || f.Health==0) ||
                    f.HostileRelay && (f.RelaySight || own || v.HostileMask==0) ||
                    f.RelaySight && (own ? !v.InPlay(v.Seat) : peers==0) ||
                    !v.IsAllSeatsObserver && own && v.InPlay(v.Seat) && f.Health>0 && !f.RelaySight)
                    throw new InvalidDataException("Invalid relay disclosure.");
            }
            else if(f.HostileRelay || f.RelaySight)
                throw new InvalidDataException("Relay permission on non-relay terrain.");
            if((uint)f.Health>ushort.MaxValue || f.Health>RidgeFeature.Strength(v.Config,id) ||
                !RidgeFeature.Exists(v.Layout,id) && (f.Seen || f.Health!=0))
                throw new InvalidDataException("Invalid feature health.");
        }

        private static void WriteOperations(BinaryWriter w,DuelView v)
        {
            if(v.Solo) WriteProfile(w,v.Config,v.FutureStats);
            WriteRoster(w,v);
            WriteSpans(w,v);
            void Campus(CampusReport b,bool own)
            {
                w.Write((byte)b.Phase);
                if(b.Phase==SitePhase.None) return;
                w.Write(b.Radial);w.Write(b.Health);w.Write(b.Committed);w.Write(b.Independent);
                w.Write(b.X);w.Write(b.Y);
                WriteHeading(w,b.Heading);
                if(!own) return;
                w.Write(b.Builder);w.Write(b.Quote);w.Write(b.Left);w.Write(b.Total);w.Write(b.Rack);w.Write(b.Arrears);
                w.Write(b.Pending);
                if(b.Pending || b.Phase==SitePhase.Moving)
                {
                    w.Write(b.TargetX); w.Write(b.TargetY);
                    WriteHeading(w,b.TargetHeading);
                }
            }
            for(int seat=0;seat<v.SeatCount;seat++)
            {
                CheckCivic(v,seat);
                Campus(v.WorksFor(seat),seat==v.Seat);
            }
            if(v.Layout.FreePlacement) WriteRemembered(w,v);
            if(v.Features.Length!=RidgeFeature.Limit) throw new InvalidDataException();
            for(int i=0;i<v.Features.Length;i++)
            {
                var f=v.Features[i];
                CheckFeature(v,i,f);
                w.Write((ushort)f.Health);
                // Publish an observed target permission, never the relay owner.
                w.Write((byte)((f.Seen?1:0)|(f.HostileRelay?2:0)|(f.RelaySight?4:0)));
                w.Write((ushort)f.WorkTicks);
            }
            var cuts=v.Layout.Cuts.Cuts;
            WriteCutRows(w,v.Layout,cuts,false,0);
            WriteCutRows(w,v.Layout,v.LaneWork,true,(long)cuts.Length*RidgeMap.CutRowBytes(false));
            w.Write(v.PowerSupply); w.Write(v.PowerDemand); w.Write(v.PowerUsed);
            w.Write(v.ComputeSupply); w.Write(v.ComputeDemand); w.Write(v.ComputeUsed);
            w.Write((byte)v.GridPriority); w.Write(v.Salvaged);
            WriteWrecks(w,v);
            if(!CrewInfo.ValidLosses(v.LostCrew,v.Evacuated)) throw new InvalidDataException("Invalid crew losses.");
            w.Write(v.Evacuated); w.Write(v.LostCrew);
            DuelTransport.WriteRows(w,v,DuelTransport.Section.Detail);
            WriteBearings(w,v);
            w.Write(v.Residents.Length);
            foreach(var u in v.Residents)
            {
                w.Write(u.Id); w.Write(u.Host); w.Write((byte)u.Kind);
                w.Write(u.Health); w.Write(u.Maximum); w.Write((byte)u.Veteran); w.Write(u.Leaving);
                WriteCrew(w,u.Crew,u.Kind,u.Veteran);
                w.Write(u.DeckSlot); w.Write(u.Ramp);
            }
        }

        private const int WreckRowBytes=4*sizeof(int)+2*sizeof(byte);

        private static bool ValidWreckRow(DuelView view,in Wreck item) =>
            ActorId.TryCreate(item.Id,view.ActorIdLimit,out _) && view.Layout.Contains(item.X,item.Y) &&
            item.Amount>=0 && (item.Amount!=0 || item.Reusable) && item.Kind is (Hull.Patrol or Hull.Heavy);

        private static void CheckWrecks(DuelView view)
        {
            int count=view.Wrecks.Length;
            if(count>view.ActorIdLimit || (long)count*WreckRowBytes>DuelTransport.MaxReport-sizeof(int))
                throw new InvalidDataException("Wreck rows exceed the report envelope.");
            if(count==0) return;
            var ids=new HashSet<int>();
            foreach(var wreck in view.Wrecks)
                if(!ValidWreckRow(view,wreck) || !ids.Add(wreck.Id))
                    throw new InvalidDataException("Invalid wreck row.");
            // Check only active identities disclosed by this very packet.
            // Ownership history and hidden loads cannot deny publication.
            foreach(var actor in view.Contacts)
                if(ids.Contains(actor.Id) || actor.Seat==view.Seat && actor.Kind==Hull.Mover &&
                    ids.Contains(actor.Detail.Load))
                    throw new InvalidDataException("A reported actor also appears as a wreck.");
            foreach(var resident in view.Residents)
                if(ids.Contains(resident.Id))
                    throw new InvalidDataException("A reported resident also appears as a wreck.");
        }

        private static void WriteWrecks(BinaryWriter w,DuelView view)
        {
            int count=view.Wrecks.Length;
            w.Write(count);
            foreach(var item in view.Wrecks)
            {
                w.Write(item.Id); w.Write(item.X); w.Write(item.Y); w.Write(item.Amount);
                w.Write((byte)item.Kind); w.Write(item.Reusable);
            }
        }

        private static void ReadWrecks(BinaryReader r,DuelView view,HashSet<int> ids)
        {
            int count=r.ReadInt32();
            long available=DuelTransport.MaxReport-sizeof(int);
            if(r.BaseStream.CanSeek) available=Math.Min(available,r.BaseStream.Length-r.BaseStream.Position);
            if(count<0 || count>view.ActorIdLimit || (long)count*WreckRowBytes>available)
                throw new InvalidDataException("Invalid wreck row count.");
            if(count==0) return;
            // Raw socket reports cannot prove their advertised size up front.
            // Grow only for rows actually read and validated.
            var rows=new List<Wreck>();
            for(int i=0;i<count;i++)
            {
                var item=new Wreck
                {
                    Id=r.ReadInt32(), X=r.ReadInt32(), Y=r.ReadInt32(), Amount=r.ReadInt32(),
                    Kind=(Hull)r.ReadByte(), Reusable=Flag(r)
                };
                if(!ValidWreckRow(view,item) || !ids.Add(item.Id))
                    throw new InvalidDataException("Invalid wreck row.");
                rows.Add(item);
            }
            view.Wrecks=rows.ToArray();
        }

        private static void ReadOperations(BinaryReader r,DuelView v,DuelView? previous,RidgeCapacity.SeatClaims owner,HashSet<int> ids)
        {
            v.FutureStats=v.Solo ? ReadProfile(r,v,null)??v.Config : v.Config;
            static int Amount(BinaryReader input)
            {
                int n=input.ReadInt32();
                return n>=0 ? n : throw new InvalidDataException();
            }
            ReadRoster(r,v);
            ReadSpans(r,v,previous);
            CampusReport Campus(bool own)
            {
                var phase=(SitePhase)r.ReadByte();
                bool enabled=CampusReport.Enabled(v.Paired,v.Config);
                if(phase==SitePhase.None)
                {
                    if(enabled && own) throw new InvalidDataException();
                    return default;
                }
                if(!enabled || phase>SitePhase.Rebuilding) throw new InvalidDataException();
                var b=new CampusReport{Scale=v.Layout.Scale,Phase=phase,Radial=Amount(r),Health=Amount(r),Max=v.Config.WorksHP,
                    Committed=Flag(r),Independent=Flag(r),X=r.ReadInt32(),Y=r.ReadInt32()};
                b.Heading=ReadHeading(r);
                if(own)
                {
                    b.Builder=Amount(r); b.Quote=Amount(r); b.Left=Amount(r); b.Total=Amount(r);
                    b.Rack=Amount(r); b.Arrears=Amount(r); b.Pending=Flag(r);
                    if(b.Pending || b.Phase==SitePhase.Moving)
                    {
                        b.TargetX=r.ReadInt32(); b.TargetY=r.ReadInt32();
                        b.TargetHeading=ReadHeading(r);
                    }
                }
                if(!SurveyPoint(v.Layout,b.X,b.Y) || b.Radial!=Math.Abs(b.X-RidgeLayout.OriginX) ||
                    b.Pending && (v.Own!=Side.Custodians || b.Builder<=0) ||
                    own && (b.Pending || b.Phase==SitePhase.Moving) && !SurveyPoint(v.Layout,b.TargetX,b.TargetY))
                    throw new InvalidDataException("Invalid support point");
                if(b.Health>b.Max ||
                    b.Rack>Math.Max(v.Config.WorksStock,v.Config.WorksPrime) || b.Arrears>v.Config.WorksSeat ||
                    b.Left>b.Total || b.Total>RidgeConfig.MaxWorkQuote ||
                    b.Quote>RidgeConfig.MaxPriceQuote ||
                    !own && (b.Builder|b.Quote|b.Left|b.Total|b.Rack|b.Arrears)!=0) throw new InvalidDataException();
                return b;
            }
            v.Campuses=new CampusReport[v.SeatCount];
            for(int seat=0;seat<v.SeatCount;seat++)
            {
                v.Campuses[seat]=Campus(seat==v.Seat);
                CheckCivic(v,seat);
            }
            v.HomeWorks=v.WorksFor(v.Seat);
            if(v.Layout.FreePlacement) ReadRemembered(r,v);
            ulong cleared=0;
            v.Features=new RidgeFeature[RidgeFeature.Limit];
            for(int i=0;i<v.Features.Length;i++)
            {
                int health=r.ReadUInt16();
                byte flags=r.ReadByte();
                if(flags is not (0 or 1 or 3 or 5)) throw new InvalidDataException("Invalid feature flags.");
                var f=new RidgeFeature{Health=health,Seen=flags!=0,HostileRelay=flags==3,RelaySight=flags==5,WorkTicks=r.ReadUInt16()};
                CheckFeature(v,i,f);
                v.Features[i]=f;
                if(f.Health==0) cleared|=RidgeFeature.CrownBit(v.Layout,i);
            }
            var known=ReadCutRows(r,v.Layout,false,0);
            v.Layout=v.Layout.WithCuts(RidgeMap.ReadCuts(known)).WithClearings(cleared);
            v.LaneWork=ReadCutRows(r,v.Layout,true,(long)known.Length*RidgeMap.CutRowBytes(false));
            v.PowerSupply=Amount(r); v.PowerDemand=Amount(r); v.PowerUsed=Amount(r);
            v.ComputeSupply=Amount(r); v.ComputeDemand=Amount(r); v.ComputeUsed=Amount(r);
            v.GridPriority=r.ReadByte(); v.Salvaged=Amount(r);
            ReadWrecks(r,v,ids);
            v.Evacuated=r.ReadInt32(); v.LostCrew=r.ReadInt32();
            if(!CrewInfo.ValidLosses(v.LostCrew,v.Evacuated)) throw new InvalidDataException("Invalid crew losses.");
            if(!RidgeGrid.Valid(v.GridPriority) || v.PowerUsed>v.PowerSupply || v.PowerUsed>v.PowerDemand ||
               v.ComputeUsed>v.ComputeSupply || v.ComputeUsed>v.ComputeDemand) throw new InvalidDataException();
            foreach(var u in v.Units)
            {
                u.FaceX=r.ReadInt32(); u.FaceY=r.ReadInt32();
                u.Detail=ReadDetail(r,u.Kind,u.Seat==v.Seat);
                // Only an owned mover identifies a second, detached actor.
                if(u.Seat==v.Seat && u.Kind==Hull.Mover && u.Detail.Load>0 &&
                    (!ActorId.TryCreate(u.Detail.Load,v.ActorIdLimit,out var packed) || !ids.Add(packed.Value)))
                    throw new InvalidDataException("Invalid packed actor identity.");
                if(Math.Abs((long)u.FaceX)>1000000 || Math.Abs((long)u.FaceY)>1000000)
                    throw new InvalidDataException();
                if(u.Seat!=v.Seat) continue;
                u.Speed=Amount(r); u.Reach=Amount(r); u.Damage=Amount(r); u.Period=Amount(r);
                if(v.Solo) u.ActorStats=ReadProfile(r,v,u);
                u.AimSite=r.ReadByte()-1;
                u.Rounds=Amount(r); u.AmmoPack=Amount(r); u.ResupplyId=Amount(r);
                u.Capturing=Flag(r); u.Concealed=Flag(r); u.Jamming=Flag(r);
                if(u.Kind==Hull.Scout)
                {
                    u.JammerId=Amount(r);
                    if(u.JammerId>0 && (u.Jamming || u.State!=Work.Idle || !v.Config.Fog ||
                        !v.Units.Exists(c=>c.Id==u.JammerId && v.Hostile(c.Seat) && c.Kind==Hull.Scout)))
                        throw new InvalidDataException("Unknown counter-signal");
                }
                if(u.State==Work.Fell && !RidgeFeature.ValidFellingTarget(v.Layout,u.Flags,u.AimSite))
                    throw new InvalidDataException("Invalid actor feature target.");
                if(u.AimSite>=RidgeFeature.Limit ||
                   u.Rounds>(u.Kind==Hull.Heavy?v.Config.Magazine:0) || u.AmmoPack>RidgeConfig.MagazineLimit ||
                   (u.AmmoPack>0 && u.Kind!=Hull.Worker && !RidgeStanding.Producer(u.Kind)) ||
                   (u.State==Work.Resupply)!=(u.ResupplyId>0) || u.ResupplyId>0 && u.Kind!=Hull.Worker ||
                   u.Capturing && u.State!=Work.Salvage || (u.Concealed || u.Jamming) && u.Kind!=Hull.Scout ||
                   u.Concealed && u.Jamming ||
                   u.Kind==Hull.Worker && u.AimSite>=0 && u.State!=Work.Fell ||
                   u.State==Work.Fell && (u.Cargo!=0 || u.AmmoPack!=0))
                    throw new InvalidDataException();
                u.GridHeld=r.ReadByte(); u.BoardingId=Amount(r); u.WreckId=Amount(r); u.Scrap=Amount(r);
                u.HoldPost=Flag(r); u.BlockedExit=Flag(r); u.Evacuating=Flag(r); u.RouteHeld=Flag(r); u.EscortId=Amount(r);
                u.Span=ReadSpanId(r,v.Layout.SpanCount);
                if(u.EscortId!=0)
                {
                    bool eligible=false;
                    foreach(var target in v.Units)
                        if(target.Id==u.EscortId && target.Seat==u.Seat && target.Kind!=Hull.Patrol &&
                           RidgeStats.Mobile(target.Kind)) { eligible=true; break; }
                    if(u.Kind!=Hull.Patrol || u.Standby==Standby.EscortEnded || !eligible) throw new InvalidDataException();
                }
                if((u.Span>=0)!=(u.State==Work.Engineer || u.State==Work.Breach)) throw new InvalidDataException();
                if((u.GridHeld & ~(RidgeGrid.Power|RidgeGrid.Compute))!=0 ||
                   u.GridHeld!=0 && RidgeStats.Mobile(u.Kind) && u.Kind!=Hull.Procession ||
                   !DirectiveCodec.ValidCargo(u.Kind,u.Cargo,u.CargoKind,u.Scrap) ||
                   (u.State==Work.Salvage)!=(u.WreckId>0) ||
                   (u.State==Work.Board)!=(u.BoardingId!=0) ||
                   (u.HoldPost || u.BlockedExit || u.Evacuating) && !RidgeShelter.Post(u.Kind) && u.Kind!=Hull.Ferry)
                    throw new InvalidDataException();
            }
            CheckOwnedSpans(v);
            ReadBearings(r,v);
            int occupied=owner.Occupied;
            int count=r.ReadInt32();
            if(count<0 || count>RidgeCapacity.MobilePerSeat(v.SeatCount,v.Layout.Scale.Profile,0)-occupied)
                throw new InvalidDataException();
            CheckOwner(v,owner,count);
            if(count==0) return;
            // Reuse the packet's ID set to reject duplicate riders. Only reported contacts
            // can host riders. A manifest need not be grouped by host.
            var loads=new Dictionary<int,int>();
            HashSet<(int Host,int Slot)>? deck=null;
            v.Residents=new Resident[count];
            for(int i=0;i<count;i++)
            {
                var z=new Resident { Id=Amount(r), Host=Amount(r), Kind=(Hull)r.ReadByte(),
                    Health=Amount(r), Maximum=Amount(r), Veteran=r.ReadByte(), Leaving=Flag(r) };
                z.Crew=ReadCrew(r,z.Kind,z.Veteran);
                z.DeckSlot=Amount(r); z.Ramp=Amount(r);
                if(!ActorId.TryCreate(z.Id,v.ActorIdLimit,out var resident)) throw new InvalidDataException("Invalid resident identity.");
                if(!RidgeDesigns.Supports(v.Own,z.Kind) || !RidgeStats.Mobile(z.Kind) || z.Health==0 ||
                    z.Maximum<z.Health) throw new InvalidDataException();
                var host=v.ReportedContact(z.Host);
                if(!ids.Add(resident.Value) || host==null || host.Seat!=v.Seat || host.BuildTicks!=0 ||
                    !RidgeShelter.CanBoard(z.Kind,host.Kind)) throw new InvalidDataException();
                bool ferry=host.Kind==Hull.Ferry;
                if(ferry ? z.DeckSlot==0 || z.DeckSlot>RidgeGangway.Stations ||
                    z.Ramp>RidgeGangway.Length(v.Own,z.DeckSlot-1,v.Layout.Scale) : (z.DeckSlot|z.Ramp)!=0)
                    throw new InvalidDataException("Invalid embarkation.");
                if(ferry)
                {
                    // Stations are one-based. Zero claims this ferry's single ramp.
                    deck??=new HashSet<(int,int)>();
                    if(!deck.Add((z.Host,z.DeckSlot)) || z.Ramp>0 && !deck.Add((z.Host,0)))
                        throw new InvalidDataException("Occupied ferry station.");
                }
                loads.TryGetValue(z.Host,out int used);
                int places=ferry ? RidgeFleet.Weight(z.Kind) : 1;
                if(places<=0 || places>(ferry ? v.Config.FerryCapacity : v.Config.Bunks)-used)
                    throw new InvalidDataException();
                loads[z.Host]=used+places;
                v.Residents[i]=z;
            }
        }

        // The hello fixes physical rules for a connection. A sealed trial can
        // supply the corresponding catalogue directly for a raw seat packet.
        public static DuelView ReadView(BinaryReader r, DuelView? previous = null, RidgeScaleSnapshot? scale = null,
            RidgeMap? preparedSurvey = null, DuelLink.FrameDeadline? deadline = null)
        {
            scale ??= previous?.Layout.Scale ?? RidgeScale.Default;
            if (previous != null && scale.PhysicalRevision != previous.Layout.Scale.PhysicalRevision)
                throw new InvalidDataException("Physical catalogue changed during the match.");
            var v = new DuelView
            {
                Tick = r.ReadInt32(), Seat = r.ReadInt32(), Winner = r.ReadInt32(),
                Stock = r.ReadInt32(), Plan = r.ReadInt32(), Map = Arena.Ridge
            };
            if (!Duel.ValidDeploymentCommitment(v.Plan)) throw new InvalidDataException("Invalid deployment commitment.");
            if (r.ReadByte() != RidgeTag || v.Tick < 0 ||
                previous != null && (v.Map != previous.Map || v.Tick < previous.Tick))
                throw new InvalidDataException("Invalid report tag or tick.");
            int count = r.ReadInt32();
            if ((uint)count > Math.Min(RidgeCapacity.Wire.Contacts,scale.Profile.Contacts))
                throw new InvalidDataException();
            if (r.ReadInt32() != RidgeMountGeometry.AimRevision)
                throw new InvalidDataException("Incompatible Patrol aim revision.");
            foreach (char c in RidgeMountGeometry.Identity())
                if (r.ReadByte() != c) throw new InvalidDataException("Incompatible Patrol geometry.");
            v.GuardSpeedMmPerSecond = r.ReadInt32();
            CheckProjectile(scale,v.GuardSpeedMmPerSecond);
            if (previous != null && previous.GuardSpeedMmPerSecond != v.GuardSpeedMmPerSecond)
                throw new InvalidDataException("Projectile speed changed during the match.");
            int seats=r.ReadInt32();
            v.Paired=Flag(r);
            var viewer=CheckViewer(seats,v.Seat,v.Paired);
            v.ActiveMask=r.ReadInt32(); v.FriendlyMask=r.ReadInt32(); v.HostileMask=r.ReadInt32();
            v.SightMask=r.ReadInt32(); v.ControlMask=r.ReadInt32();
            v.Participants=new RidgeIdentity[seats];
            for(int seat=0;seat<seats;seat++)
                v.Participants[seat]=new RidgeIdentity(r.ReadByte(),(Side)r.ReadByte(),(RidgeController)r.ReadByte());
            CheckParticipants(v,viewer,previous);
            v.Own=v.FactionOf(v.Seat);
            if (count > ContactLimit(scale,seats)) throw new InvalidDataException();
            v.Units = new Contact[count];
            var ids = new HashSet<int>();
            Contact? firstStudy=null;
            int activeStudies=0;
            // A partially observed enemy is charged only for disclosed rows.
            int mobile=RidgeCapacity.MobilePerSeat(seats,scale.Profile,0);
            int combined=RidgeCapacity.CombinedPerSeat(seats,scale.Profile);
            using var reserved=new RidgeCapacity.Scratch<RidgeCapacity.SeatClaims>(seats);
            var claims=reserved.Items;
            claims.Clear();
            for (int i = 0; i < count; i++)
            {
                var c = new Contact(scale)
                {
                    Id = r.ReadInt32(), Seat = r.ReadInt32(), Kind = (Hull)r.ReadByte(),
                    X = r.ReadInt32(), Y = r.ReadInt32(), Health = r.ReadInt32(), Maximum = r.ReadInt32()
                };
                if (!v.InPlay(c.Seat) || c.Kind > RidgeDesigns.Last ||
                    !RidgeDesigns.Supports(v.FactionOf(c.Seat),c.Kind)) throw new InvalidDataException();
                if(!ActorId.TryCreate(c.Id,v.ActorIdLimit,out var actor) || !ids.Add(actor.Value))
                    throw new InvalidDataException("Invalid contact identity.");
                bool own = c.Seat == v.Seat;
                c.Faction = v.FactionOf(c.Seat);
                c.TargetX = own ? r.ReadInt32() : c.X;
                c.TargetY = own ? r.ReadInt32() : c.Y;
                c.FiringAt = r.ReadInt32();
                ReadRidgeContact(r, c, own);
                // The physical allocation survives lower live policy limits.
                // Check paid occupancy before allocating any job arrays.
                ChargeContact(ref claims[c.Seat],c,own,mobile,scale.Profile.Sites,combined);
                ObserveStudy(ref firstStudy,ref activeStudies,v,c);
                v.Units[i] = c;
            }
            ReadRidgeState(r,v,previous,scale,claims[v.Seat],ids,preparedSurvey,deadline);
            CheckStudySummary(v,firstStudy);
            v.BindWrecks();
            return v;
        }

        // A one-byte zero is the common case. Only the owning seat gets
        // identities, progress, cargo condition or a destination. Filter again
        // at serialization, even if the caller supplied an observer report.
        private const int BraceShift=6;
        private static void WriteDetail(BinaryWriter w,Contact c,bool own)
        {
            var d=c.Detail;
            if(!RidgeCombatProfile.ValidBraces(c.Kind,d.DamagedBraces)) throw new InvalidDataException("Invalid brace condition.");
            if(!own) d=d.Observed(c.Kind);
            bool extra=d.Target!=0 || d.Left!=0 || d.Total!=0 || d.Charge!=0 || d.Partner!=0 || d.Load!=0 ||
                d.OriginX!=0 || d.OriginY!=0 || d.Destination!=0 || d.Health!=0 || d.Maximum!=0 ||
                d.SurveyX!=0 || d.SurveyY!=0 || d.Payload!=default;
            int flags=(d.Deployed?1:0)|(d.Fitted?2:0)|(d.Offline?4:0)|(d.Returning?8:0)|
                (d.Mode!=FieldOp.None?16:0)|(extra?32:0)|((int)d.DamagedBraces<<BraceShift);
            w.Write((byte)flags);
            if(d.Mode!=FieldOp.None) w.Write((byte)d.Mode);
            if(!extra) return;
            w.Write((byte)d.Payload);
            if(!own)
            {
                w.Write(d.Load!=0); w.Write(d.Charge!=0);
                return;
            }
            w.Write(d.Target); w.Write(d.Left); w.Write(d.Total); w.Write(d.Charge);
            w.Write(d.Partner); w.Write(d.Load); w.Write(d.OriginX); w.Write(d.OriginY);
            w.Write(d.Destination); w.Write(d.Health); w.Write(d.Maximum);
            w.Write(d.SurveyX); w.Write(d.SurveyY);
        }

        private static FieldDetail ReadDetail(BinaryReader r,Hull kind,bool own)
        {
            int bits=r.ReadByte();
            if(bits==0) return default;
            var braces=(GuardBrace)(bits>>BraceShift);
            if(!RidgeCombatProfile.ValidBraces(kind,braces) || !own && (bits&8)!=0)
                throw new InvalidDataException("Invalid field posture");
            var d=new FieldDetail { Deployed=(bits&1)!=0,Fitted=(bits&2)!=0,Offline=(bits&4)!=0,
                Returning=(bits&8)!=0,DamagedBraces=braces };
            if((bits&16)!=0)
            {
                d.Mode=(FieldOp)r.ReadByte();
                if(d.Mode==FieldOp.None || !d.ValidModeFor(kind))
                    throw new InvalidDataException("Invalid field assignment");
            }
            if((bits&32)==0) return d;
            d.Payload=(Hull)r.ReadByte();
            if(d.Payload!=default && (kind!=Hull.Mover || d.Payload is not (Hull.Workshop or Hull.Radiator)))
                throw new InvalidDataException("Invalid lift");
            if(!own)
            {
                d.Load=Flag(r)?1:0;
                d.Charge=Flag(r)?1:0;
                if(d.Load!=0 && (kind!=Hull.Mover || d.Payload==default) ||
                   d.Charge!=0 && kind!=Hull.Eccentric) throw new InvalidDataException("Invalid visible load");
                return d;
            }
            int Value()
            {
                int value=r.ReadInt32();
                return value>=0 ? value : throw new InvalidDataException("Invalid assignment value");
            }
            static bool Point(int x,int y) => x==0 && y==0 || OnMap(x,y);
            d.Target=Value(); d.Left=Value(); d.Total=Value(); d.Charge=Value();
            d.Partner=Value(); d.Load=Value(); d.OriginX=r.ReadInt32(); d.OriginY=r.ReadInt32();
            d.Destination=Value(); d.Health=Value(); d.Maximum=Value();
            d.SurveyX=r.ReadInt32(); d.SurveyY=r.ReadInt32();
            if(!d.ValidOwnedLoad(kind)) throw new InvalidDataException("Invalid owned field load.");
            if(d.Left>d.Total || !Point(d.OriginX,d.OriginY) || !Point(d.SurveyX,d.SurveyY))
                throw new InvalidDataException("Invalid field progress");
            return d;
        }

        private static bool OnMap(int x, int y) =>
            x >= RidgeLayout.MinX && x <= RidgeLayout.MaxX && y >= RidgeMap.LowestY && y <= RidgeLayout.MaxY;

        // Delivery may outlive either contact. Visibility was resolved at the
        // event tick. A repair has a visible worker, never a hidden muzzle.
        private static bool ValidEvent(DuelView v, BattleEvent e) =>
            e.ValidPayload() && OnMap(e.X, e.Y) && OnMap(e.TX, e.TY) &&
            e.Y >= v.Layout.Top && e.TY >= v.Layout.Top &&
            (e.Brace==GuardBrace.None || ValidBraceEvent(v,e));

        private static bool ValidBraceEvent(DuelView view,in BattleEvent item)
        {
            var patient=view.ReportedContact(item.Target);
            var provider=item.IsRepair ? view.ReportedContact(item.Source) : null;
            return BattleOutcomeCode.BraceEndpoints(item,view.Seat,patient?.Kind,patient?.Seat,provider?.Kind,provider?.Seat);
        }

        private static void ReadRidgeContact(BinaryReader r, Contact c, bool own)
        {
            c.Pad = r.ReadInt32(); c.BuildTicks = r.ReadInt32(); c.FieldStage=(DepotState)r.ReadByte();
            if(!RidgeAdvance.ValidDepotState(c.FieldStage,c.Kind,c.BuildTicks))
                throw new InvalidDataException("Invalid depot network state.");
            if(RidgeFabrication.Product(c.Kind)!=default)
            {
                c.Bay=r.ReadByte();
                c.Fabricated=r.ReadByte();
                if(c.Bay>RidgeFabrication.Assembly || c.Fabricated>RidgeFabrication.Complete ||
                    c.Bay==0 && c.Fabricated!=0 || c.Bay!=0 && c.BuildTicks!=0)
                    throw new InvalidDataException();
            }
            if (!OnMap(c.X, c.Y) || !OnMap(c.TargetX, c.TargetY) || c.Health <= 0 || c.Health > c.Maximum ||
                c.Pad < -1 || c.Pad >= RidgeLayout.PadCount || c.BuildTicks < 0) throw new InvalidDataException();
            ReadPose(r,c,own);
            if (!own) return;
            c.Veteran = r.ReadByte();
            if (c.Veteran>CrewInfo.TopRank) throw new InvalidDataException();
            c.NodeId = r.ReadInt32(); c.Cargo = r.ReadInt32(); c.CargoKind = r.ReadInt32();
            c.AttackId = r.ReadInt32(); c.RepairId = r.ReadInt32();
            c.QueueTicks = r.ReadInt32(); c.Queued = r.ReadInt32(); c.RallyX = r.ReadInt32(); c.RallyY = r.ReadInt32();
            c.QueueTotal = r.ReadInt32(); c.BuildTotal = r.ReadInt32(); c.PaidAlloy = r.ReadInt32(); c.PaidRare = r.ReadInt32();
            c.WorkTicks = r.ReadInt32(); c.Next = (Hull)r.ReadByte(); c.State = (Work)r.ReadByte();
            c.Fire=(FirePolicy)r.ReadByte(); c.Duty=(Duty)r.ReadByte(); c.Standby=(Standby)r.ReadByte();
            c.Product=(Hull)r.ReadByte(); c.Maintain=r.ReadInt32();
            c.HasRally=Flag(r); c.RallyNode=r.ReadByte()-1;
            if(c.Kind==Hull.Worker && c.State==Work.Build && Flag(r))
            {
                c.Placement=true; c.PlannedKind=(Hull)r.ReadByte(); c.PlannedX=r.ReadInt32();
                c.PlannedY=r.ReadInt32(); c.FoundationId=r.ReadInt32();
                if(!Building(c.PlannedKind) ||
                    c.FoundationId<0 || c.BuildTotal<=0 || !OnMap(c.PlannedX,c.PlannedY)) throw new InvalidDataException();
            }
            if(!RidgeStanding.ValidAssignment(c.Kind,c.State,c.Fire,c.Duty,c.Standby))
                throw new InvalidDataException("Invalid actor assignment.");
            if((uint)c.Maintain>c.Scale.Profile.Mobile || c.Maintain==0 && c.Product!=default ||
                c.Maintain!=0 && !RidgeEconomy.CanTrain(c.Kind,c.Product) ||
                (c.Maintain!=0 || c.RallyNode>=0) && !RidgeStanding.Producer(c.Kind) ||
                c.HasRally && !RidgeEconomy.Trainer(c.Kind) ||
                c.RallyNode>=RidgeLayout.MaxSites || c.HasRally && c.RallyNode>=0) throw new InvalidDataException();
            if (c.NodeId < -1 || c.NodeId >= RidgeLayout.MaxSites || c.Cargo < 0 || (uint)c.CargoKind > 1 ||
                c.AttackId < -1 || c.RepairId < -1 || c.QueueTicks < 0 ||
                (uint)c.Queued > c.Scale.Profile.Queue ||
                c.QueueTotal < 0 || c.BuildTotal < 0 || c.PaidAlloy < 0 || c.PaidRare < 0 ||
                !OnMap(c.RallyX, c.RallyY) || c.WorkTicks < 0 || c.Next > RidgeDesigns.Last ||
                c.Queued==0 && c.Next!=default)
                throw new InvalidDataException();
        }

        private static bool Flag(BinaryReader r) => r.ReadByte() switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException()
        };

        private static void ReadRules(BinaryReader r, DuelView v, DuelView? previous)
        {
            v.DeadPosition = Flag(r);
            if (!v.HasValidOutcome || previous != null && previous.Winner != RidgeOutcome.Playing &&
                previous.DeadPosition != v.DeadPosition) throw new InvalidDataException("Invalid match result.");
            v.Solo = Flag(r); v.Paused = Flag(r); v.ConfigRevision = r.ReadInt32();
            int hash = r.ReadInt32();
            if ((v.Paired ? !RidgeRoster.PairedLobby(v,v.Own,v.Solo) : v.Solo) || (!v.Solo && (v.Paused || v.ConfigRevision != 0)) ||
                v.ConfigRevision < 0 || (previous != null && (previous.Solo != v.Solo ||
                previous.ConfigRevision > v.ConfigRevision))) throw new InvalidDataException();

            // On an ordered stream only the first view and rule changes need
            // the full validated preset. A reference cannot introduce a revision.
            if (!Flag(r))
            {
                if (previous == null || previous.ConfigRevision != v.ConfigRevision ||
                    previous.Config.Hash != hash) throw new InvalidDataException();
                v.Config = previous.Config;
                return;
            }
            if (r.ReadInt32() != RidgeConfig.Version || r.ReadInt32() != RidgeConfig.Count)
                throw new InvalidDataException();
            var values = new int[RidgeConfig.Count];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = r.ReadInt32();
                if (previous != null && previous.Config[i] != values[i] &&
                    (previous.ConfigRevision == v.ConfigRevision || !RidgeConfig.Setting(i).Live))
                    throw new InvalidDataException();
            }
            if (!RidgeConfig.TryCreate(values, out var config) || config.Hash != hash)
                throw new InvalidDataException();
            v.Config=config;
        }

        private static void ReadRidgeState(BinaryReader r, DuelView v, DuelView? previous,
            RidgeScaleSnapshot scale, RidgeCapacity.SeatClaims owner, HashSet<int> ids, RidgeMap? preparedSurvey, DuelLink.FrameDeadline? deadline)
        {
            v.Rare = r.ReadInt32();
            v.KeepAlloy=r.ReadInt32(); v.KeepRare=r.ReadInt32();
            if(!RidgeStanding.Valid(Maneuver.Reserve,0,v.KeepAlloy,v.KeepRare)) throw new InvalidDataException();
            bool free=Flag(r);
            if(previous!=null && previous.Layout.FreePlacement!=free) throw new InvalidDataException();
            v.DeploymentConflict=Flag(r);
            if(v.DeploymentConflict && v.Tick!=0) throw new InvalidDataException("Late deployment conflict.");
            if (Flag(r))
            {
                // Even a full report can repeat the survey. Compare every
                // field before sharing the immutable terrain. Occupancy,
                // cleared stands and seat knowledge are decoded below.
                // A local Solo or host already prepared this survey before
                // launching the helper. Do the same full field and geometry
                // check as a later report, without sharing either seat's state.
                var known=previous?.Layout.Survey ?? preparedSurvey?.Survey;
                if(known!=null)
                {
                    var survey=known;
                    for(int i=0;i<RidgeMap.Fields;i++)
                        if(r.ReadInt32()!=survey[i]) throw new InvalidDataException("Changed public survey.");
                    v.Layout=survey.WithScale(scale);
                }
                else
                {
                    var survey=new int[RidgeMap.Fields];
                    for(int i=0;i<survey.Length;i++) survey[i]=r.ReadInt32();
                    // No socket reads in this interval. Both the fields above and
                    // the stamp below consume the same remaining wire budget.
                    deadline?.BeginSurvey();
                    try { v.Layout=new RidgeMap(survey).WithScale(scale); }
                    catch(ArgumentException e) { throw new InvalidDataException("Invalid survey",e); }
                    deadline?.EndSurvey();
                }
            }
            else v.Layout=previous?.Layout ?? throw new InvalidDataException();
            if(r.ReadUInt64()!=v.Layout.Survey.SurveyStamp)
                throw new InvalidDataException("Changed public survey geometry.");
            if(!v.Layout.AcceptsRoster(v.SeatCount))
                throw new InvalidDataException("Survey does not match the roster.");
            if(free && !v.Layout.FreePlacement) v.Layout=v.Layout.WithSites(Array.Empty<RidgeSite>());
            foreach(var c in v.Units)
            {
                if(c.Placement && !free || c.Pad>=v.Layout.ActivePads ||
                    c.NodeId>=v.Layout.SiteTotal || c.RallyNode>=v.Layout.SiteTotal ||
                    c.Y<v.Layout.Top || c.TargetY<v.Layout.Top || c.HasRally && c.RallyY<v.Layout.Top)
                    throw new InvalidDataException("Contact outside survey");
                // Use immutable geography only. Do not infer an undisclosed
                // vessel, dock or obstruction from a route in progress.
                if(c.Kind==Hull.Dock && !free ||
                    RidgeStats.Marine(c.Kind) && !v.Layout.Coast.Wet(c.X,c.Y) ||
                    c.State==Work.Land && !v.Layout.Coast.Wet(c.TargetX,c.TargetY) ||
                    c.NodeId>=0 && v.Layout.WetNode(c.NodeId)!=(c.Kind==Hull.Skimmer) ||
                    c.RallyNode>=0 && v.Layout.WetNode(c.RallyNode))
                    throw new InvalidDataException("Wrong travel surface");
            }
            v.AlloyFraction=r.ReadByte(); v.RareFraction=r.ReadByte();
            if (v.AlloyFraction>=100 || v.RareFraction>=100) throw new InvalidDataException();
            v.HomePads=new int[v.SeatCount];
            for(int seat=0;seat<v.SeatCount;seat++)
            {
                int pad=r.ReadInt32();
                if((pad!=-1 || seat==v.Seat) && !v.Layout.AcceptsHome(pad))
                    throw new InvalidDataException("Invalid home report.");
                v.HomePads[seat]=pad;
            }
            v.HomePad=v.HomeFor(v.Seat);
            v.Doctrine=r.ReadInt32(); v.Siege=Flag(r); v.Delivered=r.ReadInt32(); v.DeliveredRare=r.ReadInt32();
            v.Research=r.ReadInt32(); v.ResearchSite=r.ReadInt32(); v.ResearchTicks=r.ReadInt32(); v.ResearchTotal=r.ReadInt32();
            v.Fit=r.ReadByte(); v.NetworkReady=Flag(r); v.NetworkBuilt=Flag(r);
            v.NetworkActive=v.NetworkBuilt && v.NetworkReady;
            v.StudyPaidAlloy=r.ReadInt32(); v.StudyPaidRare=r.ReadInt32();
            if(v.StudyPaidAlloy<0 || v.StudyPaidRare<0) throw new InvalidDataException();
            if((v.Fit!=0 && v.Fit!=RidgeAdvance.Optics && v.Fit!=RidgeAdvance.Tools) ||
                (v.Doctrine==0 && (v.Fit!=0 || v.NetworkBuilt)) ||
                (v.Research==0 && (v.StudyPaidAlloy!=0 || v.StudyPaidRare!=0)) ||
                (v.Research==RidgeAdvance.Network && v.NetworkBuilt) || (v.Fit!=0 && v.Fit==v.Research))
                throw new InvalidDataException();
            if ((previous!=null && v.HomePad!=previous.HomePad) || (uint)v.Doctrine>2 ||
                (v.Siege && v.Doctrine==0) || v.Delivered<0 || v.DeliveredRare<0 || (uint)v.Research>RidgeAdvance.LastProject ||
                v.ResearchTicks<0 || v.ResearchTotal<v.ResearchTicks ||
                (v.Research==0 ? (v.ResearchSite!=-1 || v.ResearchTotal!=0) :
                    v.ResearchSite<=0 || v.ResearchTicks==0 || (v.Research>=3)!=(v.Doctrine!=0)))
                throw new InvalidDataException();
            v.ObservedSeams=ReadSeams(r,v.Layout.SiteTotal);
            if (v.Stock < 0 || v.Rare < 0 || r.ReadInt32() != v.Layout.SiteTotal) throw new InvalidDataException();
            v.Remaining = new int[v.Layout.SiteTotal];
            v.SurveyTicks=new int[v.Layout.SiteTotal];
            for(int i=0;i<v.Remaining.Length;i++)
            {
                v.Remaining[i]=r.ReadInt32();
                v.SurveyTicks[i]=r.ReadInt32();
            }

            ReadRules(r, v, previous);
            CheckHomes(v,previous);
            for(int i=0;i<v.Remaining.Length;i++)
                CheckReading(v,i,v.Remaining[i],v.SurveyTicks[i]);
            ReadDeposits(r,v,previous?.Layout);
            if (!RidgeCapacity.Admits(v.SeatCount,v.Config,scale.Profile) ||
                scale.Profile != RidgeCapacity.Default && !scale.Profile.Settings(v.Config).Equals(v.Config))
                throw new InvalidDataException("Report rules exceed the capacity profile.");

            if (v.Layout.CoverCount!=v.Config.CoverCount) throw new InvalidDataException();
            ReadOperations(r,v,previous,owner,ids);
            v.EventSerial = r.ReadInt64();
            v.EffectsThrough = r.ReadInt64();
            if (v.EffectsThrough < 0 || v.EffectsThrough > v.EventSerial ||
                previous != null && v.EffectsThrough < previous.EffectsThrough)
                throw new InvalidDataException();
            int count = r.ReadInt32();
            if ((uint)count > BattleEvent.NetworkLimit || v.EventSerial < count ||
                (previous != null && !BattleEvent.Follows(previous.EventSerial, v.EventSerial, count, v.EffectsThrough)))
                throw new InvalidDataException();
            if (count == 0) return;
            v.Events = new BattleEvent[count];
            using var slots=new RidgeCapacity.Scratch<byte>(count);
            var links=new BattleEvent.FlightLinks(slots.Items);
            long serial = v.EventSerial - count;
            int tick = 0;
            for (int i = 0; i < count; i++)
            {
                var e = new BattleEvent
                {
                    Serial = r.ReadInt64(), Tick = r.ReadInt32(), Source = r.ReadInt32(), Target = r.ReadInt32(),
                    X = r.ReadInt32(), Y = r.ReadInt32(), TX = r.ReadInt32(), TY = r.ReadInt32(),
                    Damage = r.ReadInt32(), Lethal = Flag(r), Repaired = r.ReadInt32()
                };
                BattleOutcomeCode.Decode(r.ReadByte(),ref e);
                e.Phase = (RidgeEventPhase)r.ReadByte(); e.LaunchSerial = r.ReadInt64();
                e.Z = r.ReadInt32(); e.TZ = r.ReadInt32();
                if (e.Phase == RidgeEventPhase.Launch)
                {
                    e.BoreX = r.ReadInt16(); e.BoreY = r.ReadInt16(); e.BoreZ = r.ReadInt16();
                }
                if (e.Serial != serial + 1 || e.Tick < tick || e.Tick > v.Tick ||
                    v.Tick - e.Tick >= BattleEvent.NetworkTicks || !ValidEvent(v, e) ||
                    !links.Accept(i,e))
                    throw new InvalidDataException();
                serial = e.Serial;
                tick = e.Tick;
                v.Events[i] = e;
            }
        }
    }

    public sealed class DuelLink : IDisposable
    {
        internal const int FrameTimeoutMs = 6 * 1000;

        // Only a guest constructing the first public survey needs local
        // startup time. Keep the pre-survey elapsed time on this frame.
        // A queued callback from a prior arm must recheck the current due time.
        internal sealed class FrameDeadline : IDisposable
        {
            private readonly Action expire;
            private readonly Func<long> now;
            private readonly Timer timer;
            private long due, preparationStart=-1, surveyStart=-1;
            private int left;
            private bool stopped;
            internal long SurveyMs { get; private set; }=-1;
            internal long PreparationMs { get; private set; }=-1;
            internal bool Preparing => preparationStart>=0;
            private long Deadline => Preparing && PreparationMs<0
                ? Math.Min(due,preparationStart+DuelSession.StartupTimeoutMs) : due;

            internal FrameDeadline(Action expire,Func<long>? monotonicMs=null)
            {
                this.expire=expire;
                var clock=System.Diagnostics.Stopwatch.StartNew();
                now=monotonicMs ?? (()=>clock.ElapsedMilliseconds);
                timer=new Timer(Check,null,Timeout.Infinite,Timeout.Infinite);
                Arm(now(),FrameTimeoutMs);
            }

            private void Arm(long at,int milliseconds)
            {
                due=at+milliseconds;
                timer.Change((int)(Deadline-at),Timeout.Infinite);
            }

            private void Check(object? state)
            {
                lock(timer)
                {
                    if(stopped) return;
                    long remaining=Deadline-now();
                    if(remaining>0) { timer.Change((int)remaining,Timeout.Infinite); return; }
                    stopped=true;
                }
                expire();
            }

            private long Current()
            {
                long at=now();
                if(stopped || at>=Deadline) throw new IOException("Report deadline expired.");
                return at;
            }

            internal void BeginSurvey()
            {
                lock(timer)
                {
                    if(surveyStart>=0) throw new InvalidDataException("Repeated opening survey.");
                    surveyStart=Current();
                    left=checked((int)(due-surveyStart));
                    Arm(surveyStart,DuelSession.StartupTimeoutMs);
                }
            }

            internal void EndSurvey()
            {
                lock(timer)
                {
                    if(surveyStart<0 || SurveyMs>=0) throw new InvalidDataException("Unexpected survey completion.");
                    long at=Current();
                    SurveyMs=at-surveyStart;
                    Arm(at,left);
                }
            }

            internal void NextFrame()
            {
                lock(timer)
                {
                    if(surveyStart>=0 && SurveyMs<0) throw new InvalidDataException("Unfinished opening survey.");
                    Arm(Current(),FrameTimeoutMs);
                }
            }

            internal bool AcceptPrelude(byte tag, bool opening)
            {
                if (tag is not (DuelWire.Waiting or DuelWire.Preparing)) return false;
                lock(timer)
                {
                    if (!opening || PreparationMs>=0 || Preparing && tag == DuelWire.Waiting)
                        throw new InvalidDataException("Invalid opening phase.");
                    long at=Current();
                    if (!Preparing && tag == DuelWire.Preparing) preparationStart=at;
                    Arm(at,FrameTimeoutMs);
                    return true;
                }
            }

            internal void BeginOpeningReport()
            {
                lock(timer)
                {
                    long at=Current();
                    if (Preparing && PreparationMs<0)
                    {
                        PreparationMs=at-preparationStart;
                        timer.Change((int)(due-at),Timeout.Infinite);
                    }
                }
            }

            public void Dispose()
            {
                lock(timer) { stopped=true; timer.Dispose(); }
            }
        }

        private long openingSurveyMs=-1;
        public long OpeningSurveyMs => Interlocked.Read(ref openingSurveyMs);
        private volatile bool openingPreparation;
        internal bool OpeningPreparation => openingPreparation;
        private long openingPreparationMs=-1;
        internal long OpeningPreparationMs => Interlocked.Read(ref openingPreparationMs);
        private readonly TcpClient socket = new TcpClient(AddressFamily.InterNetwork);
        private readonly DuelOrders pending = new DuelOrders();
        private int session;
        private long acknowledged;
        private bool reply;
        private readonly Queue<BattleEvent> inbox = new Queue<BattleEvent>();
        private bool unread;
        private long receivedSerial, expired;
        private int receivedTick;
        private readonly bool localBot, restored;
        internal long SubmittedOrders { get { lock (pending) return pending.Submitted; } }
        private volatile DuelView? latest;
        private volatile string status = "Connecting";
        private volatile bool closed;

        public DuelView? Latest => latest;
        public string Status => status;
        public bool Closed => closed;

        // The game thread drains new events and the corresponding latest state
        // together. A final frame remains consumable after the socket closes.
        // Latest is for observation only and can skip intermediate volleys.
        // A paused tick can contain several reports. Copy the optional
        // decisions under the same inbox → pending order as Publish.
        public DuelView? Consume(List<OrderReceipt>? receipts = null)
        {
            receipts?.Clear();
            lock (inbox)
            {
                var view = latest;
                if (!unread || view == null) return null;
                // Validated batches are consecutive and never overlap. Reuse
                // the sealed tail when it is exactly this reader's unread run.
                bool same = inbox.Count == view.Events.Length &&
                    (inbox.Count == 0 || inbox.Peek().Serial == view.Events[0].Serial);
                var events = same ? view.Events : ReportRows<BattleEvent>.Snapshot(inbox);
                // Local expiry never advances the receiver's wire baseline.
                long through = Math.Max(expired, view.EffectsThrough);
                var report = same && through == view.EffectsThrough ? view : view.WithEvents(events, through);
                if (receipts != null)
                    lock (pending) pending.Drain(receipts);
                inbox.Clear();
                unread = false;
                return report;
            }
        }

        private void Publish(DuelTransport.Receiver reports, DuelView view, (long Sequence, RidgeOrderResult Result)[] outcomes)
        {
            lock (inbox)
            {
                // Only the owner's restored loopback seat can begin part way
                // through a historical event stream. Later batches stay strict.
                if (restored && latest == null) receivedSerial = view.EventSerial - view.Events.Length;
                if (!BattleEvent.Follows(receivedSerial,view.EventSerial,view.Events.Length,view.EffectsThrough) ||
                    (view.Events.Length > 0 && view.Events[0].Tick < receivedTick))
                    throw new InvalidDataException();
                lock (pending)
                {
                    pending.Publish(outcomes, view);
                    session = reports.Epoch;
                    acknowledged = reports.Acknowledge;
                    // A validated raw opening has no delta reference. Its
                    // session epoch still releases the host's opening fence.
                    reply = latest == null || acknowledged > 0;
                    if (reply) Monitor.Pulse(pending);
                    while (inbox.Count != 0 && (inbox.Peek().Serial <= view.EffectsThrough ||
                        view.Tick - inbox.Peek().Tick >= BattleEvent.NetworkTicks))
                        expired = inbox.Dequeue().Serial;
                    foreach (var e in view.Events)
                    {
                        if (e.Serial <= view.EffectsThrough) continue;
                        if (inbox.Count == BattleEvent.NetworkLimit) expired = inbox.Dequeue().Serial;
                        inbox.Enqueue(e);
                    }
                    receivedSerial = view.EventSerial;
                    if (view.Events.Length > 0) receivedTick = view.Events[view.Events.Length - 1].Tick;
                    status = view.Winner == -1 ? "Connected" : "Match complete";
                    latest = view;
                    unread = true;
                }
            }
        }

        public DuelLink(string address, int port, string token, Side side)
            : this(address, port, token, side, false) { }

        internal DuelLink(string address, int port, string token, Side side, bool solo, bool restoring = false,
            ReportPolicy? policy = null, RidgeMap? preparedSurvey = null)
        {
            localBot = solo;
            restored = solo && restoring;
            new Thread(() => Connect(address, port, token, side, policy, preparedSurvey))
                { IsBackground = true, Name = "Duel connection" }.Start();
        }

        // The server remains paused through the last planned command. A
        // partial TCP read can delay Resume, never let a tick race the plan.
        private int submittedAt=-1;
        public bool SubmitPlan(Directive[] orders,int tick) => SubmitPlan(orders, tick, out _);

        public bool SubmitPlan(Directive[] orders, int tick, out long firstSequence)
        {
            firstSequence = 0;
            lock(pending)
            {
                var v=latest;
                if(orders==null || tick==submittedAt || closed || !localBot || v==null || !v.Solo ||
                    v.Seat!=0 || v.Tick!=tick || !v.Paused || v.Winner>=0 ||
                    orders.Length>PlanRow.OrderBudget(v.Layout.Scale.Profile.PlanBudget) ||
                    !pending.Fits(orders.Length + 1)) return false;
                foreach(var d in orders)
                    if(!PlanRow.Valid(d)) return false;
                submittedAt=tick;
                firstSequence = pending.Submitted + 1;
                foreach(var d in orders) pending.Enqueue(d);
                pending.Enqueue(new Directive(Maneuver.Pause,0));
                Monitor.Pulse(pending);
                return true;
            }
        }

        // Read on the game thread, including after the terminal view.
        public bool TryReadReceipt(out OrderReceipt receipt)
        {
            lock (pending) return pending.TryRead(out receipt);
        }

        // Return the submitted prefix so the desk can distinguish unsent
        // members from later authoritative refusals.
        public int SendFormation(IReadOnlyList<Directive> orders, out long firstSequence)
        {
            lock (pending)
            {
                firstSequence = 0;
                var view = latest;
                if (closed || view == null || view.Winner != -1)
                    return 0;
                int sent = pending.EnqueueFormation(orders, out firstSequence);
                if (sent > 0) Monitor.Pulse(pending);
                return sent;
            }
        }

        public bool Send(Directive order) => Send(order, out _);

        public bool Send(Directive order, out long sequence)
        {
            sequence = 0;
            lock (pending)
            {
                var view = latest;
                bool admin = order.Action is Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture or Maneuver.Pause or Maneuver.Step;
                if (closed || view == null || view.Winner != -1 || !pending.Fits(1) ||
                    (admin && (!localBot || !view.Solo || view.Seat != 0)) ||
                    !DirectiveCodec.ValidSubmission(order))
                    return false;
                if (order.Action == Maneuver.Commit)
                {
                    // Bind Ready to this displayed preset before queuing. This
                    // fingerprint detects drift. Only the host grants permissions.
                    order = new Directive(Maneuver.Commit, 1, view.Layout.Agreement(view.Config), view.ConfigRevision);
                }
                sequence = pending.Enqueue(order);
                Monitor.Pulse(pending);
                return true;
            }
        }

        // Closing TcpClient also disposes its cached GetStream(). A buffered
        // reader between the report tag and the body then loses CanRead,
        // even before it attempts I/O. Each thread owns its wrapper. Closing
        // the shared socket cancels I/O without disposing another thread's stream.
        internal static NetworkStream OpenTransport(TcpClient client) =>
            new NetworkStream(client.Client ?? throw new ObjectDisposedException(nameof(TcpClient)), ownsSocket:false);

        private void Connect(string address, int port, string token, Side side, ReportPolicy? policy, RidgeMap? preparedSurvey)
        {
            try
            {
                IPAddress? target = DuelWire.Address(address);
                if (target == null || port < 1 || port > 65535 || !DuelWire.ValidToken(token) || side > Side.FarShore)
                {
                    status = "Check the private IPv4 address, port and invite";
                    return;
                }
                // Bound connect and whole-frame time even when a peer trickles individual bytes.
                using var deadline = new FrameDeadline(socket.Close);
                socket.Connect(target, port);
                socket.NoDelay = true;
                socket.SendTimeout = 2000;
                socket.ReceiveTimeout = 5000;
                using NetworkStream stream = OpenTransport(socket);
                // Only this thread owns the private report cache. A terminal
                // view can outlive the connection without retaining its bytes.
                using var reports = new DuelTransport.Receiver(policy,preparedSurvey:preparedSurvey,deadline:deadline);
                using var reader = new BinaryReader(new BufferedStream(stream, 16384));
                using var output = new MemoryStream();
                using var w = new BinaryWriter(output);
                w.Write(DuelWire.Version);
                w.Write(Encoding.ASCII.GetBytes(token));
                w.Write((byte)side);
                DuelTransport.WriteCapabilities(w, true, policy);
                output.WriteTo(stream);
                new Thread(WriteOrders)
                    { IsBackground = true, Name = "Duel orders" }.Start();
                while (!closed)
                {
                    byte message = reader.ReadByte();
                    if (message == DuelWire.Denied) { status = "Invite rejected"; return; }
                    if (message == DuelTransport.OrderFailure) { status = "Match disconnected. Order delivery failed."; return; }
                    if (message == DuelWire.EventFailure) { status = "Match disconnected. Combat delivery failed."; return; }
                    if (message == DuelWire.OpeningUnavailable && latest == null && !restored)
                    {
                        status = "Could not find a playable opening. Choose another map or setup.";
                        return;
                    }
                    if (deadline.AcceptPrelude(message, latest == null))
                    {
                        openingPreparation = deadline.Preparing;
                        status = openingPreparation ? "Preparing match" : "Waiting for opponent";
                    }
                    else if (message is DuelTransport.Report or DuelTransport.Gzip or DuelTransport.Changes)
                    {
                        if (latest == null && message != DuelTransport.Changes)
                        {
                            deadline.BeginOpeningReport();
                            Interlocked.Exchange(ref openingPreparationMs,deadline.PreparationMs);
                        }
                        DuelView? view;
                        (long Sequence, RidgeOrderResult Result)[] outcomes;
                        if (message == DuelTransport.Changes)
                        {
                            view = reports.Update(reader,latest);
                            if (view == null)
                            {
                                // No usable predecessor. Keep the last validated
                                // publication until the next full report arrives.
                                lock (pending)
                                {
                                    acknowledged = 0;
                                    reply = true;
                                    Monitor.Pulse(pending);
                                }
                                // A stream of unusable states must still time out.
                                continue;
                            }
                            outcomes = Array.Empty<(long, RidgeOrderResult)>();
                        }
                        else
                            view = message == DuelTransport.Gzip
                                ? reports.Unpack(reader, latest, out outcomes)
                                : reports.Read(reader, latest, out outcomes);
                        if (!RidgeRoster.PairedLobby(view,side,localBot)) throw new InvalidDataException();
                        deadline.NextFrame();
                        if(latest==null) Interlocked.Exchange(ref openingSurveyMs,deadline.SurveyMs);
                        Publish(reports, view, outcomes);
                        if (view.Winner != -1) return;
                    }
                    else throw new InvalidDataException();
                }
            }
            catch (InvalidDataException)
            {
                if (!closed) status = "Match disconnected. Invalid data or missing combat events.";
            }
            catch (Exception e) when (DuelWire.NetworkError(e) || e is InvalidOperationException)
            {
                if (!closed) status = "Connection lost. Check the host and invite";
            }
            finally { Dispose(); }
        }

        // Explicit retries use this link's unacknowledged original bytes.
        // Never turn a new gesture into an implicit retry on payload equality.
        internal bool Retry(long sequence)
        {
            lock (pending)
            {
                if (closed || latest?.Winner != -1 || !pending.Retry(sequence)) return false;
                Monitor.Pulse(pending);
                return true;
            }
        }

        // One writer after the hello. Neither a quiet server nor a partial
        // inbound frame delays an order. Never touch the socket under the lock.
        private void WriteOrders()
        {
            try
            {
                using NetworkStream stream = OpenTransport(socket);
                using var output = new MemoryStream();
                using var w = new BinaryWriter(output);
                while (true)
                {
                    output.SetLength(0);
                    lock (pending)
                    {
                        if (!closed && !reply && pending.Count == 0) Monitor.Wait(pending, 1000);
                        if (closed || latest?.Winner >= 0) return;
                        while (pending.Count > 0) pending.WriteNext(w, session);
                        if (reply || output.Length == 0)
                        {
                            DuelTransport.WriteCommand(w, session, 0, new Directive((Maneuver)DuelWire.Pulse,
                                0, (int)(acknowledged >> 32), unchecked((int)acknowledged)));
                            reply = false;
                        }
                    }
                    output.WriteTo(stream);
                }
            }
            catch (Exception e) when (DuelWire.NetworkError(e) || e is InvalidOperationException)
            {
                // Let the reader report the outcome, including an in-flight result.
                socket.Close();
            }
        }

        public void Dispose()
        {
            lock (pending)
            {
                if (closed) return;
                closed = true;
                Monitor.Pulse(pending);
            }
            socket.Close();
        }
    }
}
