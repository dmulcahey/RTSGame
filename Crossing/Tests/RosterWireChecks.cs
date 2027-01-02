#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crossing;

internal static partial class NetworkChecks
{
    // Corrupt a genuine packet after encoding, then exercise the outgoing
    // guard separately, so either direction can fail independently.
    internal static void RejectParticipation(DuelView source,string label,int? winner=null,int? retired=null,
        RidgeMap? preparedSurvey=null)
    {
        var changed=RoundTrip(source,preparedSurvey:preparedSurvey);
        if(winner.HasValue) changed.Winner=winner.Value;
        if(retired.HasValue)
        {
            int keep=~(1<<retired.Value);
            changed.ActiveMask&=keep;
            changed.HostileMask&=keep;
            changed.SightMask&=keep;
            changed.ControlMask&=keep;
        }
        Invalid(source,"decoded "+label,w=>
        {
            w.BaseStream.Position=sizeof(byte)+2*sizeof(int);
            w.Write(changed.Winner);
            w.BaseStream.Position=MasksOffset;
            w.Write(changed.ActiveMask);
            w.Write(changed.FriendlyMask);
            w.Write(changed.HostileMask);
            w.Write(changed.SightMask);
            w.Write(changed.ControlMask);
        },preparedSurvey:preparedSurvey);
        using var sink=new BinaryWriter(Stream.Null);
        try { DuelWire.WriteView(sink,changed); }
        catch(InvalidDataException) { return; }
        throw new InvalidOperationException("sent "+label);
    }

    internal static void CheckRosterCapabilities()
    {
        CheckWireLabel();
        const int modeOffset=6*sizeof(int);
        const int physicalOffset=modeOffset+3*sizeof(byte);
        var physical=System.Text.Encoding.ASCII.GetBytes(RidgeScale.Default.PhysicalRevision);
        Require(physical.Length>0 && DuelTransport.CapabilityBytes==physicalOffset+physical.Length,
            "Capability frame width disagrees with the encoded physical revision.");
        bool Read(byte[] frame,bool gzip)
        {
            using var input=new BinaryReader(new MemoryStream(frame,false));
            bool result=DuelTransport.Compatible(input,out bool compressed,out _);
            Require(input.BaseStream.Position==frame.Length && compressed==gzip,
                "Capability reader changed the frame layout or negotiated mode.");
            return result;
        }
        foreach(bool gzip in new[]{false,true})
        {
            using var frame=new MemoryStream();
            using var writer=new BinaryWriter(frame);
            DuelTransport.WriteCapabilities(writer,gzip);
            var current=frame.ToArray();
            byte expectedMode=gzip ? DuelTransport.Changes : DuelTransport.Report;
            Require(current.Length==DuelTransport.CapabilityBytes &&
                current[modeOffset]==expectedMode &&
                current.AsSpan(physicalOffset).SequenceEqual(physical) &&
                Read(current,gzip),
                "Current capacity, mode, survey or physical revision was rejected.");
            void RejectInt(int offset,int expected,string label)
            {
                foreach(int delta in new[]{-1,1})
                {
                    var other=(byte[])current.Clone();
                    var field=other.AsSpan(offset,sizeof(int));
                    Require(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(field)==expected,
                        "Wrong field in capability control: "+label);
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(field,checked(expected+delta));
                    Require(!Read(other,gzip),
                        $"Accepted {(delta<0 ? "lower" : "higher")} {label} with otherwise current capabilities.");
                }
            }
            void RejectMode(byte badMode,string label)
            {
                Require(badMode!=DuelTransport.Report && badMode!=DuelTransport.Changes,
                    "Invalid unknown transport mode control: "+label);
                var other=(byte[])current.Clone();
                Require(other[modeOffset]==expectedMode,
                    "Wrong transport mode in capability control: "+label);
                other[modeOffset]=badMode;
                using var input=new BinaryReader(new MemoryStream(other,false));
                Require(!DuelTransport.Compatible(input,out bool compressed,out _) &&
                    !compressed && input.BaseStream.Position==other.Length,
                    "Accepted "+label+" with otherwise current capabilities.");
            }
            void RejectPhysical(int index,string label)
            {
                var other=(byte[])current.Clone();
                int at=physicalOffset+index;
                byte original=other[at];
                other[at]=original==(byte)'0' ? (byte)'1' : (byte)'0';
                Require(!Read(other,gzip),
                    "Accepted "+label+" with otherwise current capabilities.");
            }
            RejectInt(0,RidgeCapacity.Default.Version,"capacity version");
            RejectInt(sizeof(int),RidgeCapacity.Mobile,"mobile capacity");
            RejectInt(2*sizeof(int),RidgeCapacity.Sites,"site capacity");
            RejectInt(3*sizeof(int),RidgeCapacity.Wire.Orders,"wire order capacity");
            RejectInt(4*sizeof(int),RidgeCapacity.Participants,"participant catalogue");
            RejectInt(5*sizeof(int),RidgeMap.Version,"survey version");
            if(gzip)
            {
                RejectMode(DuelTransport.Gzip,"compressed-frame tag as transport mode");
                RejectMode(unchecked((byte)(DuelTransport.Changes+1)),"unknown transport mode above changes");
            }
            else
            {
                RejectMode(0,"zero transport mode");
                RejectMode(DuelTransport.OrderFailure,"order-failure tag as transport mode");
            }
            RejectPhysical(0,"mismatched physical revision prefix");
            if(physical.Length>1)
                RejectPhysical(physical.Length-1,"mismatched physical revision suffix");
        }
        Console.WriteLine("PASS current raw and gzip capability offers; mismatched capacity dimensions, versions, transport mode and physical revision refused");
    }

    internal static void RejectRememberedOwner(DuelView view,RidgeSite site)
    {
        using var marker=new MemoryStream();
        using var fields=new BinaryWriter(marker);
        fields.Write(site.Id); fields.Write((byte)site.Seat); fields.Write((byte)site.Kind);
        fields.Write(site.X); fields.Write(site.Y);
        var row=marker.ToArray();
        Invalid(view,"accepted an out-of-roster remembered owner",w=>
        {
            var frame=((MemoryStream)w.BaseStream).ToArray().AsSpan();
            int at=frame.IndexOf(row);
            Require(at>=0 && frame.LastIndexOf(row)==at,"Missing unique remembered row");
            w.BaseStream.Position=at+sizeof(int);
            w.Write((byte)view.SeatCount);
        });
    }

    internal static void CheckRememberedFrame(DuelView view,RidgeSite first,int count)
    {
        using var marker=new MemoryStream();
        using var fields=new BinaryWriter(marker);
        fields.Write(first.Id); fields.Write((byte)first.Seat); fields.Write((byte)first.Kind);
        fields.Write(first.X); fields.Write(first.Y);
        var row=marker.ToArray();
        void Corrupt(int offset,int value,string label)
        {
            try
            {
                RoundTrip(view,w=>
                {
                    var frame=((MemoryStream)w.BaseStream).ToArray().AsSpan();
                    int at=frame.IndexOf(row);
                    Require(at>=sizeof(int) && frame.LastIndexOf(row)==at &&
                        System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(at-sizeof(int)))==count,
                        "Missing independent remembered count");
                    w.BaseStream.Position=at+offset;
                    w.Write(value);
                },preparedSurvey:view.Layout.Survey);
            }
            catch(InvalidDataException) { return; }
            throw new InvalidOperationException(label);
        }
        RoundTrip(view,preparedSurvey:view.Layout.Survey);
        Corrupt(-sizeof(int),-1,"negative building memory count");
        Corrupt(-sizeof(int),DuelTransport.MaxSiteRows+1,"oversized building memory count");
        Corrupt(-sizeof(int),DuelTransport.MaxSiteRows,"insufficient bytes for remembered row declaration");
        Corrupt(0,int.MaxValue,"reserved terminal identity");
        Corrupt(RidgeCapacity.Wire.SiteBytes,first.Id,"duplicate remembered identity");
        Corrupt(RidgeCapacity.Wire.SiteBytes-sizeof(int),checked(view.Tick+1),"future building report");
    }

    // Use the same frame offsets as the paired corruption probes. Alter the
    // final declaration, beyond the original lobby, after successful encoding.
    internal static void RejectRosterFields(DuelView view,int opponent)
    {
        int row=IdentitiesOffset+IdentityBytes*view.Seat;
        void BadInt(int offset,int value,string why) => Invalid(view,why,w=>
        {
            w.BaseStream.Position=offset;
            w.Write(value);
        });
        BadInt(sizeof(byte)+sizeof(int),view.SeatCount,"out-of-range viewer");
        BadInt(IdentitiesOffset+IdentityBytes*view.SeatCount+sizeof(int),view.SeatCount,"stale actor owner");
        BadInt(MasksOffset+3*sizeof(int),view.SightMask | (1<<opponent),"hostile sight grant");
        BadInt(MasksOffset+4*sizeof(int),view.ControlMask | (1<<opponent),"hostile control grant");
        Invalid(view,"invalid last team",w=>{w.BaseStream.Position=row; w.Write((byte)view.SeatCount);});
    }
}

namespace Crossing
{
    public sealed partial class Duel
    {
        // Deliberately corrupt one saved roster after the authority has
        // already refused the same purchase. Preserve the real ticket shape.
        internal void StageExcessTicket(int host)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            StageExcessTicketSemanticCore(host);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageExcessTicketPreparation(tick, cursor, sha, host));
        }

        private void StageExcessTicketSemanticCore(int host)
        {
            using var edit=new Scenario.Edit(this);
            var site=Find(host)!;
            var kind=Hull.Worker;
            ReserveTraining(site,new TrainingOrder(++lastJobId[site.Seat],kind,Config.Duration(kind),
                Config.Price(kind),Config.RareCost(kind),Config.DeployTicks,null){Stats=QuoteStats(site.Seat,kind)});
        }

        // Follow the actual roster checkpoint reader to the clock. Alter
        // single fields in the stored bytes without consulting the writer.
        internal byte[] CorruptResult(int? winner=null,int? active=null,bool? dead=null)
        {
            var bytes=SaveState();
            using var data=new MemoryStream(bytes,true);
            using var reader=new BinaryReader(data);
            var io=new MatchStream(reader);
            Header(io,null,Scale,out _,out _);
            Setup(io,null,out var roster,out _,out _);
            if(roster.Paired) throw new InvalidOperationException("Expected an explicit roster");
            _=new RidgeMap.Layers.Origin(io,layout).Restore(Scale,layout);
            long result=data.Position+sizeof(int);
            ClockState(io,null,roster);
            long mask=data.Position-sizeof(int);
            using var writer=new BinaryWriter(data);
            if(winner.HasValue) { data.Position=result; writer.Write(winner.Value); }
            if(active.HasValue) { data.Position=mask; writer.Write(active.Value); }
            if(dead.HasValue) { data.Position=mask-sizeof(byte); writer.Write(dead.Value); }
            return bytes;
        }

        internal bool RetiredClinicPlan(int seat,int id) => !InPlay(seat) &&
            clinicFeeds[seat].Any(plan=>plan.Site.Id==id && plan.Site.Health==0);

        // Stage storage pressure without charging a match for hundreds of
        // build orders. The sites still need disjoint, supported footprints.
        internal void StageSiteRows(int excess=0)
        {
            using var edit=new Scenario.Edit(this);
            var size=Scale.Site(Hull.Depot);
            int needed=SeatCount*Scale.Profile.Sites-units.Sites.Count+excess;
            for(int y=layout.ShelfTop+size.HalfY;y<=layout.Bottom-size.HalfY;y+=2*size.HalfY)
            for(int x=RidgeLayout.OriginX-layout.Margin+size.HalfX;
                x<=RidgeLayout.OriginX+layout.Margin-size.HalfX;x+=2*size.HalfX)
            {
                int seat=(needed-1)%SeatCount;
                var site=RidgeSiting.Site(layout,0,seat,Hull.Depot,x,y);
                if(!CurrentPassages.Fits(site)) continue;
                RidgeAdd(seat,Hull.Depot,(x,y));
                if(--needed!=0) continue;
                RefreshBuildings();
                return;
            }
            throw new InvalidOperationException($"Missing {needed} supported test sites.");
        }

        // Relief can hide a depot as well as a starting base. Use the full
        // sensor scan to stage a witness only where sight is actually missing.
        // The normal observation pass must still publish every physical ID.
        internal RidgeSite[] StageSiteWitnesses(int viewer,int? requiredOwner=null)
        {
            var field=CurrentPassages;
            foreach(var site in field.Structures)
            {
                if(requiredOwner.HasValue && site.Seat!=requiredOwner.Value) continue;
                if(!Hostile(viewer,site.Seat) || SiteVisible(viewer,site,default)) continue;
                bool placed=false;
                foreach(var p in site.WorkFrontage(field).Concat(Enumerable.Range(0,RidgeLayout.BerthCount).Select(site.Muster)))
                {
                    var face=site.Nearest(p.X,p.Y);
                    if(!OpenProjectStand(Hull.Worker,p.X,p.Y) || !field.FireLine(p.X,p.Y,face.X,face.Y)) continue;
                    int id=StageLandmarkActor(viewer,Hull.Worker,p.X,p.Y);
                    if(!SiteVisible(viewer,site,default))
                        throw new InvalidOperationException($"Worker {id} cannot see {site.Kind} {site.Id} from {p}.");
                    Console.WriteLine($"STAGED worker {id} at {p} overlooking {site.Kind} {site.Id} for seat {viewer}");
                    placed=true;
                    break;
                }
                if(!placed) throw new InvalidOperationException($"No open witness at {site.Kind} {site.Id} ({site.X},{site.Y}).");
            }
            RefreshSiteRows();
            return field.Structures.ToArray();
        }

        // Previously occupied lots can have several successive owners.
        // Give each report its own monotonically allocated actor identity.
        internal RidgeSite[] StageHiddenRows(int viewer,int count)
        {
            using var edit=new Scenario.Edit(this);
            var size=Scale.Site(Hull.Depot);
            // Keep the same occupied seat layer as ObserveBuildings. TravelFor
            // is the filtered planner view and cannot back a saved host report.
            var known=HostRoute(viewer);
            var owners=Enumerable.Range(0,SeatCount).Where(owner=>Hostile(viewer,owner)).ToArray();
            for(int y=layout.Bottom-size.HalfY;y>=layout.ShelfTop+size.HalfY;y-=2*size.HalfY)
            for(int x=RidgeLayout.OriginX-layout.Margin+size.HalfX;
                x<=RidgeLayout.OriginX+layout.Margin-size.HalfX;x+=2*size.HalfX)
            {
                var lot=RidgeSiting.Site(layout,0,SeatCount-1,Hull.Depot,x,y);
                if(!CurrentPassages.Fits(lot) || SiteVisible(viewer,lot,default)) continue;
                var history=new RidgeSite[count];
                for(int i=0;i<count;i++)
                {
                    int owner=owners[i%owners.Length];
                    history[i]=RidgeSiting.Site(layout,AllocateId(owner),owner,Hull.Depot,x,y);
                }
                reports[viewer]=known.WithSites(known.Structures.Concat(history).ToArray(),known.Supports);
                return history;
            }
            throw new InvalidOperationException("Missing hidden control lot.");
        }

        internal void RefreshSiteRows()
        {
            using var edit=new Scenario.Edit(this);
            ObserveBuildings();
        }

        // Exercise the real checkpoint writer with two invalid seat layers
        // on a cold copy. A matching public survey cannot certify private rows.
        internal void CheckSiteOrigin(int viewer)
        {
            var host=HostRoute(viewer);
            var prior=reports[viewer];
            var disclosed=TravelFor(viewer);
            if(!host.HasPrivateDeposits || !host.SameDeposits(layout) || disclosed.HasPrivateDeposits)
                throw new InvalidOperationException("Restored host and viewer deposit roles differ.");
            void Reject(RidgeMap candidate)
            {
                if(!host.SameSurvey(candidate) || host.SameDeposits(candidate))
                    throw new InvalidOperationException("Invalid same-survey deposit control.");
                reports[viewer]=candidate;
                try { _=SaveState(); }
                catch(InvalidDataException e) when(e.Message=="Mixed terrain or private deposit layers.") { return; }
                finally { reports[viewer]=prior; RefreshTravelDeposits(viewer); }
                throw new InvalidOperationException("Saved an unrelated deposit layer.");
            }
            Reject(disclosed);
            var ids=Enumerable.Range(0,host.SiteTotal);
            var rows=ids.Select(i=>(i,host.Site(i).X,host.Site(i).Y)).ToArray();
            var yields=ids.Select(host.DepositYield).ToArray();
            yields[0]^=1;
            Reject(host.Survey.WithDeposits(rows,true,yields));
        }

        // Staged identity exhaustion, independent of the population and
        // elapsed match duration. Never materialize the intervening roster.
        internal byte[] CheckSiteSequence()
        {
            using var edit=new Scenario.Edit(this);
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            for(int i=0;i<nextId.Length;i++)
            {
                int limit=int.MaxValue-nextId.Length;
                int last=limit-(limit-1-i)%nextId.Length;
                nextId[i]=last;
                if(RidgeCapacity.Issued(last,nextId) || AllocateId(i)!=last ||
                    !RidgeCapacity.Issued(last,nextId) || RidgeCapacity.Issued(nextId[i],nextId))
                    throw new InvalidOperationException("Last actor lifetime changed.");
                try { _=AllocateId(i); }
                catch(InvalidOperationException e) when(e.Message=="Actor identity exhausted.")
                {
                    writer.Write(last);
                    writer.Write(nextId[i]);
                    writer.Write(true);
                    continue;
                }
                throw new InvalidOperationException("Reused terminal actor lifetime.");
            }
            writer.Flush();
            return bytes.ToArray();
        }
    }

    public static partial class DuelChecks
    {
        // Prove the installed endpoint with arithmetic. Exercise the actual
        // readers with a deliberately smaller profile and paid work.
        private static void SeatClaimBounds()
        {
            var unset=default(RidgeCapacity.SiteLimits);
            Require(!unset.Fits(0,0) && !unset.FitsReader(0,0,0,RidgeCapacity.Wire.SiteBytes),
                "Uninitialized site limits admitted an empty report");
            var installed=RidgeCapacity.Default;
            for(int seats=RidgeCapacity.PairedSeats;seats<=RidgeCapacity.Participants;seats++)
            {
                int sites=installed.Sites;
                int combined=installed.Contacts/seats;
                int last=Math.Min(installed.Walkers/seats,combined-sites);
                var use=new RidgeCapacity.SeatClaims { Field=last-3, Paid=2, Housed=1,
                    Complete=sites-2, Foundations=1, Reserved=1 };
                Require(RidgeCapacity.MobilePerSeat(seats,installed,sites)==last &&
                    use.FreeMobile(last,combined)==0 && use.Fits(last,sites,combined) &&
                    !use.Fits(last-1,sites,combined) && !use.Fits(last,sites-1,combined) &&
                    !use.Fits(last,sites,last+sites-1),"Wrong per-seat reader boundary");
                use.Paid++; use.Reserved++;
                Require(use.FreeMobile(last,combined)<0 && !use.SitesFit(sites),"Extra paid or reserved slot admitted");
                use.Paid=use.Reserved=int.MaxValue;
                Require(use.FreeMobile(last,combined)<0 && !use.SitesFit(sites),"Roster arithmetic overflow");
                var rows=new RidgeCapacity.SiteLimits(RidgeMap.Reference,seats,seats==RidgeCapacity.PairedSeats);
                int live=checked(seats*sites);
                long bytes=checked((long)live*RidgeCapacity.Wire.SiteBytes);
                Require(rows.Fits(0,0) && rows.FitsReader(0,0,0,RidgeCapacity.Wire.SiteBytes) &&
                    rows.FitsReader(live,0,0,RidgeCapacity.Wire.SiteBytes) &&
                    !rows.FitsReader(0,0,-1,RidgeCapacity.Wire.SiteBytes) && !rows.FitsReader(0,0,0,0),
                    "Empty memory payload confused with missing limits or invalid framing");
                Require(rows.Live==live && rows.Fits(live,rows.IdLimit-live) &&
                    !rows.Fits(live+1,0) && !rows.Fits(live,rows.IdLimit-live+1) &&
                    rows.FitsReader(0,live,bytes,RidgeCapacity.Wire.SiteBytes) &&
                    !rows.FitsReader(0,live,bytes-1,RidgeCapacity.Wire.SiteBytes),
                    "Installed site rows exceeded a count, identity or byte bound");
            }
        }

        private static void PaidFieldRosterClaims()
        {
            const int seat=0;
            var game=LoadRosterWire("paid-field-production");
            var profile=game.Scale.Profile;
            var rules=game.Config;
            int hq=Own(game,seat,Hull.Base).Id;
            var train=new Directive(Maneuver.Train,hq,(int)Hull.Worker);
            game.StartWatchActivity();
            int stock=game.View(seat).Stock,tick=game.Tick;
            Require(game.Apply(seat,train) && !game.Apply(seat,train),"Last or first excess field roster order");
            game.Step();
            var view=ShelterPacket(game,seat);
            var current=RidgeRecruitment.From(view);
            var paid=game.WatchPopulation.Seats[seat];
            Require(view.SeatCount==3 && !view.Paired && view.Tick==tick+1 && profile.Fits(view) &&
                view.Residents.Length==0 && current.Mobile==9 && current.Live==9 && current.Queued==1 && current.Full &&
                paid.Mobile==9 && paid.Buildings==1 && paid.Queued==1 && paid.Reserved==0 &&
                paid.ProductionTicks==1 && paid.ActorTicks==1 && view.Stock==stock-rules.Price(Hull.Worker),
                "Paid recruitment miscounted as live work or charged twice");
            Console.WriteLine("PASS three-seat paid roster reports all nine field actors and one paid worker after one tick");
        }

        private static void PaidRosterClaims()
        {
            const string recipe="roster-wire-paid-shelter-production";
            var d=LoadRosterWire("paid-shelter-production",out var inputs,startGameplay:false);
            var scale=d.Scale;
            var profile=scale.Profile;
            var rules=d.Config;
            Require(RidgeCapacity.Admits(3,rules,profile) &&
                rules.TrySet(GridField("capacity"),11,out var excess) && !RidgeCapacity.Admits(3,excess,profile),
                "Invalid three-seat admission");
            int hq=Own(d,0,Hull.Base).Id;
            var train=new Directive(Maneuver.Train,hq,(int)Hull.Worker);
            int passenger=Own(d,0,Hull.Worker).Id;
            int[] fieldIds=d.View(0).Units.Where(c=>c.Seat==0 && RidgeStats.Mobile(c.Kind))
                .Select(c=>c.Id).Where(id=>id!=passenger).OrderBy(id=>id).ToArray();
            using(Scenario.TimedGameplay(d,"shelter"))
            {
                Order(d,0,Maneuver.HoldPost,hq,1);
                Order(d,0,Maneuver.Shelter,passenger,hq);
                Until(d,4*Rate,()=>d.View(0).Residents.Length==1,"Missing roster fixture passenger");
            }

            // A 14-per-side physical profile supplies nine mobile places
            // on three seats. It can hold the live crew, not an added ticket.
            var undersized=RidgeCapacity.Resolve(14,2);
            Require(undersized.Fits(ShelterPacket(d,0)),"Smaller control lost the last live crew");
            d.StartWatchActivity();
            int stock=d.View(0).Stock;
            using(Scenario.TimedGameplay(d,"first-paid-worker"))
            {
                Require(d.Apply(0,train) && !d.Apply(0,train),"Last or first excess worker order");
                d.Step();
            }
            var checkpoint=d.SaveState();
            var view=ShelterPacket(d,0);
            void CheckMixed(DuelView owner)
            {
                var field=owner.Units.Where(c=>c.Seat==0 && RidgeStats.Mobile(c.Kind)).ToArray();
                var resident=owner.Residents.Single();
                var producer=owner.Units.Single(c=>c.Id==hq);
                var job=producer.Jobs.Single();
                var current=RidgeRecruitment.From(owner);
                Require(field.Length==8 && field.Select(c=>c.Id).OrderBy(id=>id).SequenceEqual(fieldIds) &&
                    resident.Id==passenger && resident.Host==hq && resident.Kind==Hull.Worker &&
                    job.Kind==Hull.Worker && job.Id>0 && job.Alloy==rules.Price(Hull.Worker) &&
                    job.Rare==rules.RareCost(Hull.Worker) &&
                    current.Mobile==8 && current.Housed==1 && current.Live==9 && current.Queued==1 &&
                    current.Occupied==10 && current.Full && current.SiteClaims==1 &&
                    current.LiveWorkers==field.Count(c=>c.Kind==Hull.Worker)+1 &&
                    current.Strength(Hull.Worker)==field.Count(c=>c.Kind==Hull.Worker)+2 &&
                    owner.Stock==stock-job.Alloy && profile.Fits(owner) && !undersized.Fits(owner),
                    "Owned field identities, sheltered worker or paid ticket changed at the claim limit");
            }
            CheckMixed(view);
            var paid=d.WatchPopulation.Seats[0];
            Require(paid.Mobile==8 && paid.Housed==1 && paid.Buildings==1 && paid.Foundations==0 &&
                paid.Queued==1 && paid.Reserved==0 && paid.Complete==9 && paid.Live==9 &&
                paid.ProductionTicks==1 && paid.ActorTicks==1,
                "Paid or housed crew entered the on-map or activity denominator");
            var ground=d.CheckpointTerrain.DepositGround();
            var bad=Duel.RestoreState(checkpoint,scale,ground);
            CheckMixed(ShelterPacket(bad,0));
            Require(checkpoint.SequenceEqual(bad.SaveState()) &&
                SeatPacket(d.View(0)).SequenceEqual(SeatPacket(bad.View(0))),
                "Last paid and housed claims changed during restore");
            bad.StageExcessTicket(hq);
            Require(!profile.Fits(bad.View(0)),"Paired allowance leaked into a three-seat roster");
            RejectRecording(()=>Duel.RestoreState(bad.SaveState(),scale),"one excess saved ticket");
            RejectRecording(()=>SeatPacket(bad.View(0)),"one excess published ticket");

            // A paid dispatch takes its site before the foundation exists.
            int builder=Own(d,0,Hull.Worker).Id;
            var lot=OpportunityTower(d.View(0),Own(d,0,Hull.Base),builder,null,out _)
                ?? throw new InvalidOperationException("No reachable site for the paid dispatch");
            using(Scenario.TimedGameplay(d,"paid-dispatch"))
                Order(d,0,Maneuver.PlaceTower,builder,lot.X,lot.Y);
            var reserved=ShelterPacket(d,0);
            var buildingRows=reserved.Units.Where(c=>c.Seat==0 && !RidgeStats.Mobile(c.Kind)).ToArray();
            var dispatched=reserved.Units.Single(c=>c.Id==builder);
            Require(buildingRows.Length==1 && buildingRows[0].Id==hq && buildingRows[0].BuildTicks==0 &&
                dispatched.Placement && dispatched.FoundationId==0 &&
                RidgeCapacity.SiteCount(reserved)==2 && RidgeRecruitment.From(reserved).SiteClaims==2,
                "Missing paid tower dispatch or counted an unbuilt foundation as a live site");
            byte[] paidConstruction=d.SaveState();
            var dispatch=Duel.RestoreState(paidConstruction,scale,ground);
            dispatch.StageSiteRows();
            Require(RidgeCapacity.SiteCount(dispatch.View(0))==3,"Missing excess site control");
            RejectRecording(()=>Duel.RestoreState(dispatch.SaveState(),scale),"dispatch plus two saved sites");
            RejectRecording(()=>SeatPacket(dispatch.View(0)),"dispatch plus two published sites");
            var foundation=Duel.RestoreState(checkpoint,scale,ground);
            Scenario.Situation.CompareDirect(recipe,inputs,foundation,"paid-foundation",() =>
                (WireCommandEvidence(CheckTowerFoundation(foundation,hq,builder)),1),validEndReport:true);

            using(Scenario.TimedGameplay(d,"evacuation"))
            {
                Order(d,0,Maneuver.Evacuate,hq,passenger);
                Until(d,4*Rate,()=>d.View(0).Units.Any(c=>c.Id==passenger),"Missing roster fixture return");
            }
            Console.WriteLine("PASS compact mixed roster: 8 field, 1 housed, 1 paid, 1 complete site; reserved site and undersized profile checked");

            // Stage one casualty, then pay for the replacement through
            // normal production. Neither the ticket nor its assigned
            // future identity contributes before a real exit.
            var replacement=d; // Only the original carries its recording provenance.
            int victim=Own(replacement,0,Hull.Patrol).Id;
            replacement.DamagePost(victim,0);
            using(Scenario.TimedGameplay(replacement,"casualty"))
                replacement.Step();
            var before=replacement.View(0);
            Require(RidgeRecruitment.From(before).Occupied==9 && before.ReportedContact(victim)==null,
                "Casualty did not release a physical slot");
            replacement.Recording!.Dispose();
            replacement.OpenAudience();
            // This reduced physical profile owns its recording. Automatic
            // scenario bundles are read under the installed profile.
            using var recording=replacement.Record(watch:true);
            Scenario.Situation.CompareDirect(recipe,inputs,replacement,"paid-replacement",() =>
            {
                using(Scenario.TimedGameplay(replacement,"paid-replacement"))
                {
                    Require(replacement.Apply(0,train) && replacement.View(0).Stock==before.Stock-rules.Price(Hull.Worker),
                        "Could not purchase a replacement after loss");
                    Require(RidgeRecruitment.From(replacement.View(0)).Queued==2,
                        "Lost a paid job while replacing a casualty");
                    Until(replacement,2*rules.Duration(Hull.Worker)+10*Duel.Rate,
                        ()=>RidgeRecruitment.From(replacement.View(0)).Live==10,"Paid replacement never entered play");
                    var ready=ShelterPacket(replacement,0);
                    Require(RidgeRecruitment.From(ready).Queued==0 && RidgeRecruitment.From(ready).Full &&
                        ready.Units.Count(c=>c.Seat==0 && c.Kind==Hull.Worker)==rules.StartingWorkers+2,
                        "Paid replacement duplicated or missing after deployment");
                }
                using var verification=Scenario.TimingVerification();
                var archive=recording.Capture().Encode();
                RejectRecording(()=>RecordedMatch.Read(archive),"compact roster under the installed profile");
                var read=RecordedMatch.Read(archive,scale,out var verified,rules,ground);
                Scenario.VerifyHistory(read,null,verified);
                Require(read.Encode().SequenceEqual(archive),"Paid roster changed on compact replay");
                return (archive,recording.InputCount);
            },validEndReport:true);
            Console.WriteLine("PASS per-seat paid roster, reserved sites, deployed replacement and restore");
        }

        // The original dispatch exercises reserved claims. Give the later
        // foundation its own vacant lot and legal nearby construction stand
        // without modifying the mixed cut or its blocked/excess controls.
        private static byte[] WireCommandEvidence(Directive order)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            DirectiveCodec.Write(writer,order);
            writer.Write(true);
            writer.Flush();
            return bytes.ToArray();
        }

        private static Directive CheckTowerFoundation(Duel branch,int hq,int builder)
        {
            const int seat=0;
            var before=branch.View(seat);
            bool VacantFace(RidgeSite footprint,(int X,int Y) p) =>
                branch.OpenForStage(builder,p.X,p.Y) &&
                !Duel.BlocksFoundation(footprint,before.Own,Hull.Worker,p.X,p.Y,0);
            var lot=LotPoint(branch,seat,builder,Hull.Tower,0,suitable:candidate=>
                RidgeSiting.WorkFaces(before.Layout,candidate).Any(p=>VacantFace(candidate,p)));
            var site=RidgeSiting.Site(before.Layout,0,seat,Hull.Tower,lot.X,lot.Y);
            var stand=RidgeSiting.WorkFaces(before.Layout,site).First(p=>VacantFace(site,p));
            branch.StageReach(builder,stand);

            var place=new Directive(Maneuver.PlaceTower,builder,lot.X,lot.Y);
            using var gameplay=Scenario.TimedGameplay(branch,"paid-foundation");
            Scenario.Order(branch,seat,place);
            var reserved=ShelterPacket(branch,seat);
            var order=reserved.Units.Single(c=>c.Id==builder);
            Require(order.Placement && order.FoundationId==0 && !order.RouteHeld &&
                reserved.Stock==before.Stock-before.Config.Price(Hull.Tower) &&
                RidgeCapacity.SiteCount(reserved)==2 && RidgeRecruitment.From(reserved).SiteClaims==2,
                "Adjacent builder did not reserve and pay for the same legal tower lot");
            bool Here(Contact c) => c.Seat==seat && c.Kind==Hull.Tower && At(c,lot);
            branch.StartWatchActivity();
            for(int elapsed=0;elapsed<Rate && !branch.View(seat).Units.Any(Here);elapsed++) branch.Step();
            var last=Actor(branch,seat,builder);
            Require(branch.View(seat).Units.Any(Here),
                $"Paid adjacent builder did not found tower {lot} from {stand}: " +
                $"position {(last.X,last.Y)}, target {(last.TargetX,last.TargetY)}, " +
                $"state {last.State}, held {last.RouteHeld}, standby {last.Standby}, foundation {last.FoundationId}");
            var view=ShelterPacket(branch,seat);
            var shell=view.Units.Single(Here);
            var siteRows=view.Units.Where(c=>c.Seat==seat && c.Health>0 && !RidgeStats.Mobile(c.Kind)).ToArray();
            int tickets=view.Units.Single(c=>c.Id==hq).Jobs.Length;
            var population=branch.WatchPopulation;
            CheckPopulation(branch,population);
            var owner=population.Seats[seat];
            var claims=RidgeRecruitment.From(view);
            Require(shell.BuildTicks>0 && shell.PaidAlloy==view.Config.Price(Hull.Tower) &&
                view.Units.Single(c=>c.Id==builder).FoundationId==shell.Id && view.Stock==reserved.Stock &&
                siteRows.Length==2 && siteRows.Single(c=>c.BuildTicks==0).Id==hq &&
                owner.Buildings==1 && owner.Foundations==1 && owner.Reserved==0 &&
                owner.Live==owner.Complete+1 && owner.Housed==1 && owner.Queued==tickets && owner.ActorTicks>0 &&
                claims.SiteClaims==2 && RidgeCapacity.SiteCount(view)==2 && claims.Queued==tickets,
                "A paid foundation was counted as a completed site, an unstarted reservation, or a second charge");
            using(Scenario.TimingVerification())
            {
                var cut=branch.SaveState();
                var restored=Duel.RestoreState(cut,branch.Scale,branch.CheckpointTerrain.DepositGround());
                Require(SeatPacket(branch.View(seat)).SequenceEqual(SeatPacket(restored.View(seat))),
                    "Occupied foundation changed on restore");
            }
            Console.WriteLine("PASS paid tower foundation replaces its reservation; active, funded and restored claims agree");
            return place;
        }

        // The production parser must validate the byte span before any
        // allocation. Only the count exists here. No simulated actors or
        // hundreds of MB of fake payload are needed for boundary admission.
        private sealed class SiteRowDeclaration : MemoryStream
        {
            private readonly long payload;
            internal SiteRowDeclaration(int count,long payload) : base(BitConverter.GetBytes(count),false)
                => this.payload=payload;
            public override long Length => sizeof(int)+payload;
            public override bool CanSeek => false;
        }

        private static void SiteReaderBounds()
        {
            const int now=120*Duel.Rate;
            Require(RidgeExploration.Building.LastSeen(now,-1)=="Last seen · age unknown" &&
                RidgeExploration.Building.LastSeen(now,now+1)=="Last seen · age unknown" &&
                RidgeExploration.Building.LastSeen(now,now)=="Last seen just now" &&
                RidgeExploration.Building.LastSeen(now,now-Duel.Rate)=="Last seen 1s ago" &&
                RidgeExploration.Building.LastSeen(now,0)=="Last seen 2m ago",
                "HUD confused unknown, future or dated building sightings");
            void Check(int limit,int width)
            {
                int Read(int count,long bytes)
                {
                    using var data=new BinaryReader(new SiteRowDeclaration(count,bytes));
                    return new MatchStream(data).FixedRows(0,limit,width);
                }
                long last=checked((long)width*limit);
                Require(last<=Duel.BlockLimit && last+width>Duel.BlockLimit && Read(limit,last)==limit,
                    "Last archive site row was not admitted");
                RejectRecording(()=>Read(limit,last-1),"one byte short in saved observation data");
                RejectRecording(()=>Read(limit+1,last+width),"first excess observation count");
                RejectRecording(()=>Read(-1,last),"negative observation count");
            }
            Require(RidgeCapacity.Save.SiteBytes==8*sizeof(int) && RidgeCapacity.Save.MarkBytes==6*sizeof(int)+sizeof(byte),
                "Saved footprint or dated clip row width changed");
            Check(RidgeCapacity.Save.SiteRows,RidgeCapacity.Save.SiteBytes);
            Check(RidgeCapacity.Save.MarkRows,RidgeCapacity.Save.MarkBytes);
        }

        // A paired lobby is not an explicit two-seat roster. The first
        // paired profile over one byte used to fail both readers even with
        // fog off. Stage real disjoint sites at that boundary and the ceiling.
        private static void PairedLiveSiteRows(int n)
        {
            const int seats=RidgeCapacity.PairedSeats;
            var game=LoadRosterWire($"paired-live-{n}",out _,startGameplay:false,pairedSites:n);
            var scale=game.Scale;
            game.StageSiteRows();
            var view=game.View(0);
            var occupied=view.Layout.Structures;
            int live=seats*n;
            var limits=new RidgeCapacity.SiteLimits(game.CheckpointTerrain,seats,true);
            Require(view.Paired && !view.Config.Fog && occupied.Length==live &&
                Enumerable.Range(0,seats).All(i=>occupied.Count(s=>s.Seat==i)==n) &&
                limits.Live==live && limits.Fits(live,limits.IdLimit-live) &&
                !limits.Fits(live+1,0) && !limits.Fits(live,limits.IdLimit-live+1) &&
                !limits.Fits(-1,0) && !limits.Fits(0,-1),
                "Paired live and additional site limits are not independent");
            var packet=SeatPacket(view,out var copy);
            var snapshot=game.SaveState();
            var restored=Duel.RestoreState(snapshot,scale);
            Require(copy.Layout.Structures.SequenceEqual(occupied) &&
                snapshot.SequenceEqual(restored.SaveState()) && packet.SequenceEqual(SeatPacket(restored.View(0))),
                "Lost an occupied paired site on the wire or during restore");
            restored.StageSiteRows(excess:1);
            RejectRecording(()=>restored.SaveState(),"paired stale allowance borrowed for a live site");
            RejectRecording(()=>SeatPacket(restored.View(0)),"paired excess live contact on the wire");
            Console.WriteLine($"PASS paired {n} sites per seat, {live} live and first excess rejected");
        }

        private static void PairedRememberedSiteRows()
        {
            const int seats=RidgeCapacity.PairedSeats;
            // Reuse a single occupied position. Public issued IDs remain
            // distinct even after their dense generations have retired.
            var fog=LoadRosterWire("paired-held-rows",out _,startGameplay:false);
            var map=fog.CheckpointTerrain;
            var held=fog.View(0);
            var first=new SeatReceiver();
            var second=new SeatReceiver();
            var original=first.ReadSnapshot(held);
            var foreign=second.ReadSnapshot(fog.View(1));
            var visible=held.Layout.Structures;
            long initialBytes=fog.CaptureKnowledge().Bytes;
            int stride=System.Runtime.CompilerServices.Unsafe.SizeOf<RidgeExploration.Building>();
            var history=Array.Empty<RidgeSite>();
            var readers=new RidgeCapacity.SiteLimits(map,seats,true);
            foreach(int count in new[]{254,255,256,Math.Max(257,readers.Live+1)}.Distinct())
            {
                history=history.Concat(fog.StageHiddenRows(0,count-history.Length)).ToArray();
                fog.RefreshSiteRows();
                var expected=visible.Concat(history).ToArray();
                var allowed=fog.View(0);
                var mixed=first.ReadSnapshot(allowed,out var decoded);
                // Only this seat gained rows. Count the real packed report and
                // the retained knowledge separately, including managed padding.
                Require(mixed.LongLength-original.LongLength==count*(long)RidgeCapacity.Wire.SiteBytes &&
                    fog.CaptureKnowledge().Bytes-initialBytes==count*(long)stride,
                    $"Packed or retained building memory accounted incorrectly at {count}");
                var saved=fog.SaveState();
                var replay=Duel.RestoreState(saved,map.Scale);
                Require(allowed.Layout.Structures.SequenceEqual(expected) &&
                    decoded.Layout.Structures.SequenceEqual(expected) &&
                    decoded.KnownBuildings.Length==count &&
                    decoded.KnownBuildings.ToArray().Select(x=>x.Id).SequenceEqual(history.Select(x=>x.Id)) &&
                    allowed.Units.Length==held.Units.Length && history.All(row=>allowed.ReportedContact(row.Id)==null) &&
                    original.SequenceEqual(first.ReadSnapshot(held)) && foreign.SequenceEqual(second.ReadSnapshot(fog.View(1))) &&
                    saved.SequenceEqual(replay.SaveState()) && mixed.SequenceEqual(first.ReadSnapshot(replay.View(0))),
                    $"Lost, disclosed or rewrote an authorized remembered generation at {count}");
                if(count==256)
                {
                    NetworkChecks.RejectRememberedOwner(allowed,history[0]);
                    NetworkChecks.CheckRememberedFrame(allowed,history[0],count);
                }
                Console.WriteLine($"PASS paired {visible.Length} live + {count} distinct unresolved, held cut and restore");
            }
            long bytes=checked((long)DuelTransport.MaxSiteRows*RidgeCapacity.Wire.SiteBytes);
            Require(readers.FitsReader(readers.Live,DuelTransport.MaxSiteRows,bytes,RidgeCapacity.Wire.SiteBytes) &&
                !readers.FitsReader(readers.Live,DuelTransport.MaxSiteRows,bytes-1,RidgeCapacity.Wire.SiteBytes) &&
                !readers.FitsReader(readers.Live,DuelTransport.MaxSiteRows+1,bytes,RidgeCapacity.Wire.SiteBytes),
                "History bytes or deliberately short reader admitted an invalid declaration");
            fog.CheckSiteSequence();
        }

        // Loss of a real allied witness leaves a dated, unselectable memory.
        // A secret demolition and an unchanged building have identical
        // reports until the viewer actually sees the lot again.
        private const string SiteWitnessRecipe="roster-wire-site-origin-and-witness";

        private static void LostSiteWitness(Duel game,RosterWireInputs inputs,int owner,RidgeSite[] history)
        {
            const int viewer=0,donor=1;
            var lot=ScaleLot(game,Hull.Depot,5700,137,owner);
            var near=lot.ToWorld(-lot.LocalHalfX-5700,0);
            int id=game.StageScaleActor(owner,Hull.Depot,(lot.X,lot.Y),lot.Heading);
            var scout=Own(game,donor,Hull.Worker);
            var eye=Own(game,viewer,Hull.Worker);
            Require(game.View(viewer).ReportedContact(id)==null,"Shared sight control is already exposed");
            game.StageReach(scout.Id,near);
            using(Scenario.TimedGameplay(game,"acquire-witness"))
                game.Step();
            var prior=game.View(viewer);
            byte[] held=SeatPacket(prior,out var joined);
            var storedIds=history.Select(row=>row.Id).ToHashSet();
            var seen=joined.KnownBuildings.ToArray().Single(b=>b.Id==id);
            Require(game.CanSeeThrough(viewer,donor) && joined.ReportedContact(id)!=null &&
                seen.VisibleNow && seen.ObservedOwnerSeat==owner && seen.LastSeenTick==-1 &&
                storedIds.SetEquals(joined.KnownBuildings.ToArray().Where(row=>!row.VisibleNow).Select(row=>row.Id)) &&
                joined.KnownBuildings.ToArray().ToHashSet().SetEquals(prior.KnownBuildings.ToArray()) &&
                !game.View(donor).Layout.Structures.Any(row=>storedIds.Contains(row.Id)),
                "Shared sight omitted a live witness or published another seat's private history");
            using var capture=Scenario.Record(game,watch:true);
            Scenario.Situation.CompareBranch(SiteWitnessRecipe,game,"revoke-and-rescout");
            int before=capture.InputCount;
            using(Scenario.TimedGameplay(game,"revoke-witness"))
                Scenario.Order(game,donor,new Directive(Maneuver.Concede));
            var lost=game.View(viewer);
            var updated=SeatPacket(lost,out var fresh);
            var mark=fresh.KnownBuildings.ToArray().Single(b=>b.Id==id);
            var recording=capture.Capture();
            var ground=game.CheckpointTerrain.DepositGround();
            Scenario.VerifyHistory(recording,null,ground);
            Duel Fork(int applied=-1) =>
                recording.Timeline.Open(recording.Timeline.At(game.Tick,applied),ground).VerifiedGame;
            var earlier=Fork(before);
            var end=Fork();
            Require(!game.CanSeeThrough(viewer,donor) && !mark.VisibleNow && fresh.ReportedContact(id)==null,
                "Revoked observer still reports a live target");
            Require(mark.LastSeenTick==prior.Tick && mark.ObservedOwnerSeat==owner && mark.X==lot.X && mark.Y==lot.Y,
                $"Sighting changed from {prior.Tick} @ {owner} ({lot.X},{lot.Y}) to {mark.LastSeenTick} @ {mark.ObservedOwnerSeat} ({mark.X},{mark.Y})");
            Require(fresh.KnownBuildings.ToArray().ToHashSet().SetEquals(lost.KnownBuildings.ToArray()) &&
                storedIds.IsSubsetOf(lost.Layout.Structures.Select(s=>s.Id)),
                $"Lost private reports at observer revocation. Received {fresh.KnownBuildings.Length} of {lost.KnownBuildings.Length}");
            void Same(byte[] expected,DuelView report,string cut)
            {
                var actual=SeatPacket(report);
                int offset=0;
                while(offset<expected.Length && offset<actual.Length && actual[offset]==expected[offset]) offset++;
                Require(offset==actual.Length && offset==expected.Length,
                    $"{cut} diverged at byte {offset} of {expected.Length} vs {actual.Length}");
            }
            Same(held,prior,"Held report");
            Same(held,earlier.View(viewer),"Seek before revocation");
            Same(updated,end.View(viewer),"Seek after revocation");
            Same(updated,fresh,"Forwarded revocation");
            // A new hostile at the departed donor's last position is a
            // positive contact for its owner only, including after seek.
            var unseen=Fork();
            Scenario.Situation.CompareDirect(SiteWitnessRecipe,inputs,unseen,"hidden-arrival",() =>
            {
                var arrival=Own(unseen,owner,Hull.Worker);
                unseen.StageReach(arrival.Id,near);
                using(Scenario.TimedGameplay(unseen,"hidden-arrival"))
                    unseen.Step();
                var after=unseen.View(viewer);
                Require(unseen.View(owner).ReportedContact(arrival.Id)!=null &&
                    after.ReportedContact(arrival.Id)==null && after.ReportedContact(id)==null &&
                    after.KnownBuildings.ToArray().Single(b=>b.Id==id).LastSeenTick==prior.Tick,
                    "Departed donor revealed a new arrival or refreshed its older report");
                return (SeatPacket(after),0);
            },validEndReport:true);

            Scenario.Situation.CompareDirect(SiteWitnessRecipe,inputs,end,"hidden-demolition-and-rescout",() =>
            {
                end.StrikeSite(id);
                using(Scenario.TimedGameplay(game,"unseen-intact"))
                    game.Step();
                using(Scenario.TimedGameplay(end,"unseen-demolition"))
                    end.Step();
                var hidden=SeatPacket(end.View(viewer));
                Require(end.View(owner).ReportedContact(id)==null && game.View(owner).ReportedContact(id)!=null &&
                    SeatPacket(game.View(viewer)).SequenceEqual(hidden) &&
                    game.View(viewer).KnownBuildings.ToArray().Single(b=>b.Id==id).Equals(mark) &&
                    end.View(viewer).KnownBuildings.ToArray().Single(b=>b.Id==id).Equals(mark),
                    "Secret demolition changed a private packet");
                game.StageReach(eye.Id,near);
                end.StageReach(eye.Id,near);
                using(Scenario.TimedGameplay(game,"rescout-intact"))
                    game.Step();
                using(Scenario.TimedGameplay(end,"rescout-demolition"))
                    end.Step();
                Require(game.View(viewer).ReportedContact(id)!=null &&
                    game.View(viewer).KnownBuildings.ToArray().Any(b=>b.Id==id && b.VisibleNow) &&
                    !end.View(viewer).KnownBuildings.ToArray().Any(b=>b.Id==id) &&
                    !end.View(viewer).Layout.Structures.Any(row=>row.Id==id) &&
                    held.SequenceEqual(SeatPacket(prior)) && updated.SequenceEqual(SeatPacket(lost)),
                    "Lawful rescout failed to disprove a report or rewrote an earlier cut");
                return (hidden,0);
            },validEndReport:true);
            Console.WriteLine($"PASS allied witness {id}, private date, revocation, seek, hidden demolition and rescout");
        }

        private static int SiteRowExercise(int maximum) =>
            Math.Min(maximum,byte.MaxValue/RidgeCapacity.PairedSeats+1);

        internal sealed record RosterWireInputs(string Family, int PairedSites, int? Seed, int Seats,
            bool Paired, bool Fog, int MobileCapacity, int SiteCapacity);

        private static (int Seats,int TeamSize) RosterWireSettlementRoster(string family) => family switch
        {
            "team-settlement" => (4,2),
            "retired-site-and-clinic" => (4,1),
            "seat-seven-recovery" => (RidgeCapacity.Participants,1),
            _ => default,
        };

        private static RidgeCapacityProfile RosterWireFixtureProfile(string family,int pairedSites)
        {
            if (family is "paid-field-production" or "paid-shelter-production")
                return RidgeCapacity.Resolve(16,2);
            if (family=="site-origin-and-witness" || RosterWireSettlementRoster(family).Seats!=0)
                return RidgeCapacity.Default;
            int sites=pairedSites==0 ? SiteRowExercise(RidgeCapacity.Default.Sites) : pairedSites;
            return RidgeCapacity.Resolve(sites:sites);
        }

        internal static RidgeScaleSnapshot RosterWireFixtureScale(string family,int pairedSites=0)
        {
            var profile=RosterWireFixtureProfile(family,pairedSites);
            return profile==RidgeCapacity.Default ? RidgeScale.Default : RidgeScale.Default.WithProfile(profile);
        }

        internal static (Duel Game,RosterWireInputs Inputs) AuthorRosterWire(string family,int pairedSites=0)
        {
            const int count=RidgeCapacity.Participants, opponents=2;
            var scale=RosterWireFixtureScale(family,pairedSites);
            var profile=scale.Profile;
            var settlement=RosterWireSettlementRoster(family);
            Duel game;
            if (family is "paid-field-production" or "paid-shelter-production")
            {
                var rules=family=="paid-shelter-production"
                    ? CapacityRules(("capacity",10),("siteLimit",2),("bunks",1))
                    : CapacityRules(("capacity",10),("siteLimit",2));
                var roster=new RidgeRoster(MatchFixtures.People(3));
                var board=Scenario.Situation.Proposals(RidgeMap.Reference.WithScale(scale));
                game=new Duel(new RidgeDeployment(roster,board,profile.Settings(rules)));
            }
            else if (settlement.Seats!=0)
            {
                var roster=new RidgeRoster(MatchFixtures.People(settlement.Seats,teamSize:settlement.TeamSize));
                var board=Scenario.Situation.Proposals(RidgeMap.Reference);
                game=new Duel(new RidgeDeployment(roster,board,MatchFixtures.Rules(settlement.Seats)));
            }
            else
            {
                var rules=MatchFixtures.Rules(count);
                Require(rules.TrySet(RidgeConfig.IndexOf("fog"),0,out var clear),"Cannot stage open survey");
                Require(RidgeMap.TryRollBoard(68231,false,rules.CoverCount,null,out var map),"Missing extended survey");
                var board=Scenario.Situation.Proposals(map.WithScale(scale));
                if (pairedSites>0 || family=="paired-held-rows")
                    game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                        pairedSites>0 ? profile.Settings(clear) : rules,survey:board);
                else
                {
                    bool fog=family is "site-origin-and-witness" or "explicit-mixed-rows";
                    var roster=new RidgeRoster(MatchFixtures.People(count,teamSize:fog ? count-opponents : 1,sight:fog));
                    game=new Duel(new RidgeDeployment(roster,board,fog ? rules : clear));
                }
            }
            Scenario.Record(game);
            CommitRoster(game);
            if(family=="paid-shelter-production")
                game.StageDoor(Own(game,0,Hull.Base).Id,Own(game,0,Hull.Worker).Id);
            var view=game.View(0);
            return (game,new RosterWireInputs(family,pairedSites,game.SourceSeed,game.SeatCount,
                view.Paired,game.Config.Fog,profile.Mobile,profile.Sites));
        }

        internal static bool AtRosterWireCut(Duel game,RosterWireInputs inputs,string family,int pairedSites=0)
        {
            var profile=RosterWireFixtureProfile(family,pairedSites);
            bool paid=family is "paid-field-production" or "paid-shelter-production";
            bool paired=pairedSites>0 || family=="paired-held-rows";
            var settlement=RosterWireSettlementRoster(family);
            if (settlement.Seats!=0)
            {
                var rules=MatchFixtures.Rules(settlement.Seats);
                var roster=new RidgeRoster(MatchFixtures.People(settlement.Seats,teamSize:settlement.TeamSize));
                if (pairedSites!=0 || game.Solo || game.StagedSource || game.ActiveMask!=roster.All ||
                    !game.Participants.SameAs(roster) || !game.Config.Equals(rules) || inputs.Seed!=0 ||
                    !game.CheckpointTerrain.MatchesDraw(0,false,rules.CoverCount))
                    return false;
                for (int seat=0;seat<roster.Count;seat++)
                    if (new Duel.ScenarioPoll(game,seat).OwnCount(Hull.Base)!=1) return false;
            }
            var view=game.View(0);
            return inputs.Family==family && inputs.PairedSites==pairedSites && game.Tick==1 && game.AllActiveSeatsReady &&
                game.Winner==RidgeOutcome.Playing && !game.Paused && game.SourceSeed==inputs.Seed &&
                (paid || settlement.Seats!=0 || inputs.Seed==68231) && game.SeatCount==inputs.Seats &&
                inputs.Paired==paired && view.Paired==paired &&
                inputs.Seats==(paid ? 3 : paired ? RidgeCapacity.PairedSeats :
                    settlement.Seats!=0 ? settlement.Seats : RidgeCapacity.Participants) &&
                game.Config.Fog==inputs.Fog && inputs.Fog==(family!="explicit-live-rows" && pairedSites==0) &&
                game.Scale.Profile.Identity==profile.Identity && inputs.MobileCapacity==profile.Mobile &&
                inputs.SiteCapacity==profile.Sites && view.Residents.Length==0 &&
                (!paid || (game.Config.Capacity==10 && game.Config.SiteLimit==2 &&
                    (family!="paid-shelter-production" || game.Config.Bunks==1 && game.StagedSource &&
                        Own(game,0,Hull.Worker).Veteran==1) &&
                    view.Units.Count(c=>c.Seat==0 && RidgeStats.Mobile(c.Kind))==9)) &&
                view.Units.Count(c=>c.Seat==0 && !RidgeStats.Mobile(c.Kind))==1 &&
                view.Units.Where(c=>c.Seat==0).All(c=>c.Jobs.Length==0);
        }

        private static Duel LoadRosterWire(string family,int pairedSites=0) =>
            LoadRosterWire(family,out _,startGameplay:true,pairedSites);

        private static Duel LoadRosterWire(string family,out RosterWireInputs inputs,bool startGameplay,int pairedSites=0)
        {
            var (game,cut)=Scenario.Situation.Load<RosterWireInputs>("roster-wire-"+family,startGameplay);
            Require(AtRosterWireCut(game,cut,family,pairedSites),"Changed roster wire situation");
            inputs=cut;
            return game;
        }

        private static void SiteOriginAndWitness()
        {
            const int count=RidgeCapacity.Participants, opponents=2;
            int remembered=checked(count*SiteRowExercise(RidgeCapacity.Default.Sites)+1);
            var small=LoadRosterWire("site-origin-and-witness",out var inputs,startGameplay:false);
            var rememberedOnly=small.StageHiddenRows(0,remembered);
            small.RefreshSiteRows();
            var saved=small.SaveState();
            var cold=Duel.RestoreState(saved);
            cold.CheckSiteOrigin(0);
            Require(saved.SequenceEqual(cold.SaveState()) &&
                cold.View(0).Layout.SameDeposits(small.View(0).Layout) && !cold.View(0).Layout.HasPrivateDeposits,
                "Cold restore changed a seat's authorized deposit projection");
            Console.WriteLine("PASS cold private site layer and refusal of projected and mismatched yields");
            small.Recording!.Dispose();
            LostSiteWitness(small,inputs,count-opponents,rememberedOnly);
            Scenario.Situation.CompareDirect(SiteWitnessRecipe,inputs,small,"terminal-site-identities",() =>
                (small.CheckSiteSequence(),0),validEndReport:false);
        }

        private static void ExplicitLiveSiteRows()
        {
            const int count=RidgeCapacity.Participants;
            var game=LoadRosterWire("explicit-live-rows",out _,startGameplay:false);
            var scale=game.Scale;
            game.StageSiteRows();
            int viewer=count-1;
            var view=game.View(viewer);
            int sites=view.Layout.Scale.Profile.Sites;
            Require(view.Layout.Structures.Length==count*sites &&
                Enumerable.Range(0,count).All(i=>view.Layout.Structures.Count(s=>s.Seat==i)==sites),
                "Missing live structures at the per-owner limit");
            var bytes=game.SaveState();
            var restored=Duel.RestoreState(bytes,scale);
            var packet=SeatPacket(view,out var copy);
            Require(bytes.SequenceEqual(restored.SaveState()) &&
                packet.SequenceEqual(SeatPacket(restored.View(viewer))) &&
                view.Layout.Structures.SequenceEqual(copy.Layout.Structures),
                "Checkpoint or private packet changed an occupied site");
            restored.StageSiteRows(excess:1);
            RejectRecording(()=>restored.SaveState(),"first excess live site in a checkpoint");
            RejectRecording(()=>SeatPacket(restored.View(viewer)),"first excess live site in a private packet");
        }

        private static void ExplicitMixedSiteRows()
        {
            const int count=RidgeCapacity.Participants;
            var fog=LoadRosterWire("explicit-mixed-rows",out _,startGameplay:false);
            var scale=fog.Scale;
            int sites=scale.Profile.Sites;
            int remembered=checked(count*sites+1);
            fog.StageSiteRows();
            var physical=fog.StageSiteWitnesses(0);
            var current=fog.View(0);
            int live=current.Layout.Structures.Length;
            Require(live==count*sites && current.Config.Fog && (current.SightMask&current.HostileMask)==0 &&
                current.Layout.Structures.SequenceEqual(physical),$"Shared sites under fog: {live} of {count*sites}.");
            fog.CheckViewerRows(current);
            var history=fog.StageHiddenRows(0,remembered);
            fog.RefreshSiteRows();
            var allowed=fog.View(0);
            var expected=current.Layout.Structures.Concat(history).ToArray();
            Require(allowed.Layout.Structures.SequenceEqual(expected),"Lost live sites or older building reports");
            var mixed=SeatPacket(allowed,out var observed);
            var snapshot=fog.SaveState();
            var replay=Duel.RestoreState(snapshot,scale);
            Require(observed.Layout.Structures.SequenceEqual(expected) &&
                snapshot.SequenceEqual(replay.SaveState()) && mixed.SequenceEqual(SeatPacket(replay.View(0))),
                "Live sites and last-seen reports did not survive restoration");
            NetworkChecks.RejectRememberedOwner(allowed,history[0]);
            var old=expected[^1];
            var other=history.First(row=>row.Seat!=old.Seat);
            expected[^1]=RidgeSiting.Site(allowed.Layout,other.Id,old.Seat,old.Kind,old.X,old.Y);
            allowed.Layout=allowed.Layout.WithSites(expected,allowed.Layout.Supports);
            RejectRecording(()=>SeatPacket(allowed),"duplicate remembered actor");
            Console.WriteLine($"PASS bounded profile {count*sites} live sites and {live} shared + {remembered} stale, saved and decoded");
        }

        private static RidgeMap CheckResult(Duel game)
        {
            var state=game.SaveState();
            var restored=Duel.RestoreState(state);
            Require(state.SequenceEqual(restored.SaveState()),"Result changed in a checkpoint");
            // Decode the first full report cold. Only that public survey may
            // be shared. Each seat and the restored match get a fresh reader.
            RidgeMap? survey=null;
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var source=game.View(seat);
                var packet=SeatPacket(source,out var view,preparedSurvey:survey);
                survey??=view.Layout.Survey;
                Require(!survey.HasPrivateDeposits && !ReferenceEquals(source.Layout.Survey,survey) &&
                    ReferenceEquals(view.Layout.Survey,survey) && view.Winner==game.Winner && view.ActiveMask==game.ActiveMask &&
                    view.DeadPosition==game.View(seat).DeadPosition &&
                    packet.SequenceEqual(SeatPacket(restored.View(seat),out _,preparedSurvey:survey)),
                    "Result changed in a private packet");
            }
            return survey ?? throw new InvalidOperationException("No independent seat report.");
        }

        private static void RejectResult(Duel game,int viewer,int winner,string label,RidgeMap survey)
        {
            var bytes=game.CorruptResult(winner);
            RejectRecording(()=>Duel.CheckpointFormat(bytes,game.Scale),label+" in a seek");
            RejectRecording(()=>Duel.RestoreState(bytes,game.Scale,game.CheckpointTerrain),label+" in a restore");
            NetworkChecks.RejectParticipation(game.View(viewer),label,winner,preparedSurvey:survey);
        }

        private static void TeamSettlement()
        {
            var team=LoadRosterWire("team-settlement");
            var concede=new Directive(Maneuver.Concede);
            const int representative=2,teammate=3;
            Require(team.Apply(0,concede) && team.Apply(1,concede) && team.Winner==representative,"Team settlement");
            var survey=CheckResult(team);
            RejectResult(team,0,teammate,"higher surviving representative",survey);
            RejectResult(team,0,RidgeOutcome.Draw,"draw with a sole surviving team",survey);
            RejectResult(team,0,RidgeOutcome.Playing,"ongoing match with a sole surviving team",survey);
            RejectRecording(()=>Duel.RestoreState(team.CorruptResult(RidgeOutcome.Draw,dead:true),team.Scale,team.CheckpointTerrain),
                "dead position with a sole surviving team");
        }

        internal sealed record RosterWireEndingInputs(bool Paired,int FirstHome,int SecondHome);

        private static readonly Lazy<RidgeMap> RosterWireEndingGround=new(()=>
            Scenario.Situation.DepositSurvey(RidgeMap.Reference,"scout-approach-0",
                "RIDGE_ROLES.DuelChecks.ScoutOrders.Approaches.0"));

        internal static (Duel Game,RosterWireEndingInputs Inputs) AuthorRosterWireEnding(bool paired)
        {
            var ground=RosterWireEndingGround.Value;
            var game=paired ? new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,survey:ground) :
                new Duel(new RidgeDeployment(new RidgeRoster(MatchFixtures.People(RidgeCapacity.PairedSeats)),
                    ground,MatchFixtures.Rules(RidgeCapacity.PairedSeats)));
            Scenario.Record(game,seed:ground.SourceSeed,openingTerrain:game.CheckpointTerrain.DepositGround());
            CommitRoster(game);
            return (game,new RosterWireEndingInputs(paired,game.View(0).HomePad,game.View(1).HomePad));
        }

        internal static bool AtRosterWireEndingCut(Duel game,RosterWireEndingInputs inputs,bool paired)
        {
            const int seats=RidgeCapacity.PairedSeats;
            var roster=paired ? RidgeRoster.Pair(Side.FarShore,Side.Custodians,false) :
                new RidgeRoster(MatchFixtures.People(seats));
            var rules=paired ? RidgeConfig.Standard : MatchFixtures.Rules(seats);
            var ground=RosterWireEndingGround.Value;
            if(inputs.Paired!=paired || game.Solo || game.StagedSource || game.Tick!=1 || game.Paused ||
                game.SourceSeed!=ground.SourceSeed || game.ActiveMask!=roster.All || game.Winner!=RidgeOutcome.Playing ||
                !game.AllActiveSeatsReady || !game.Participants.SameAs(roster) || !game.Config.Equals(rules) ||
                !ground.SameSurvey(game.CheckpointTerrain) || !ground.SameDeposits(game.ResourceFixtureMap)) return false;
            for(int seat=0;seat<seats;seat++)
            {
                var view=game.View(seat);
                if(view.HomePad!=(seat==0 ? inputs.FirstHome : inputs.SecondHome) || view.DeadPosition ||
                    view.Units.Count(u=>u.Seat==seat && u.Kind==Hull.Base)!=1 ||
                    !view.Units.Any(u=>u.Seat==seat && u.Kind==Hull.Worker)) return false;
            }
            return true;
        }

        internal static void VerifyRosterWireEndingHistory(Duel game,RecordedMatch cut)
        {
            Require(!cut.Staged && cut.StartTick==0 && cut.EndTick==game.Tick &&
                cut.InputCount==RidgeCapacity.PairedSeats,"Missing original roster settlement readiness.");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Seat==seat && ready.Tick==0 && ready.Accepted && ready.Origin==InputOrigin.Player &&
                    ready.Order.Same(Ready),"Missing original seat commitment before roster settlement.");
            }
        }

        private static void StalledDraw()
        {
            // Two explicitly deployed seats still retire normally. With only
            // their bases left and no spending power they can draw by impasse.
            var (stalled,_)=Scenario.Situation.Load<RosterWireEndingInputs>("roster-wire-stalled-draw",startGameplay:false);
            using var history=stalled.Recording!;
            int before=stalled.Tick;
            stalled.StageScaleDuel();
            Require(stalled.Winner==RidgeOutcome.Playing && stalled.ActiveMask==stalled.Participants.All,
                "Preparing the contested impasse settled it before the next step.");
            for(int seat=0;seat<stalled.SeatCount;seat++)
            {
                var view=stalled.View(seat);
                Require(view.Stock==0 && view.Rare==0 &&
                    view.Units.Where(u=>u.Seat==seat).Single().Kind==Hull.Base,
                    "A contested impasse still had a funded or mobile alternative.");
            }
            stalled.Step();
            Require(stalled.Tick==before+1 && stalled.Winner==RidgeOutcome.Draw && stalled.View(0).DeadPosition &&
                stalled.ActiveMask==stalled.Participants.All,"Missing contested dead position");
            CheckResult(stalled);
            RejectRecording(()=>Duel.RestoreState(stalled.CorruptResult(dead:false),stalled.Scale,stalled.CheckpointTerrain),"unexplained contested draw");
        }

        private static void RetiredSiteAndClinic()
        {
            var concede=new Directive(Maneuver.Concede);
            var fog=LoadRosterWire("retired-site-and-clinic");
            var old=fog.StageHiddenRows(0,1).Single();
            Require(fog.Apply(old.Seat,concede) && !fog.InPlay(old.Seat) &&
                fog.View(0).Layout.Structures.Any(s=>s.Id==old.Id && s.Seat==old.Seat),
                "Missing last-seen building of a retired participant");
            CheckResult(fog);

            // Concede immediately after an allocation. A retained plan is a
            // reference to a destroyed clinic, never a live roster member.
            var lot=ScaleLot(fog,Hull.Clinic,fog.Scale.Gap(Hull.Worker,Hull.Worker),seat:0);
            int clinic=fog.StageScaleActor(0,Hull.Clinic,(lot.X,lot.Y));
            Require(fog.Apply(0,concede) && fog.RetiredClinicPlan(0,clinic),
                "Missing retired clinic allocation");
            CheckResult(fog);
        }

        internal static void OutgoingQueueAdmission()
        {
            int limit = RidgeCapacity.Wire.Orders;
            var pending = new DuelOrders();
            Require(pending.Fits(2) && pending.Fits(1) && pending.Fits(limit) && !pending.Fits(limit + 1) &&
                !pending.Fits(0) && !pending.Fits(int.MinValue), "incorrect empty outgoing queue admission");

            var order = new Directive(Maneuver.Pause, 0);
            for (int i = 0; i < limit - 1; i++) pending.Enqueue(order);
            Require(pending.Count == limit - 1 && pending.Fits(1) && !pending.Fits(2) &&
                !pending.Fits(int.MaxValue), "incorrect outgoing queue admission with one slot left");
            Require(pending.Enqueue(order) == limit && pending.Count == limit && !pending.Fits(1),
                "last outgoing queue slot or first refusal incorrect");
            Require(pending.Dequeue().Sequence == 1 && pending.Fits(1) && !pending.Fits(2),
                "draining one outgoing slot did not restore exactly one place");
        }

        internal static void RosterWire() => Checks.RunFamilies("ROSTER_WIRE");

        internal static IEnumerable<Checks.Family> RosterWireFamilies()
        {
            yield return Checks.Family.Probe(NetworkChecks.CheckRosterCapabilities,"capabilities");
            yield return Checks.Family.Probe(OutgoingQueueAdmission,"outgoing-queue");
            yield return Checks.Family.Probe(SeatClaimBounds,"seat-claim-bounds");
            yield return Checks.Family.Probe(PaidFieldRosterClaims,"paid-field-production");
            yield return Checks.Family.Probe(PaidRosterClaims,"paid-shelter-production");
            yield return Checks.Family.Probe(SiteReaderBounds,"saved-row-bounds");
            yield return Checks.Family.Probe(SiteOriginAndWitness,"site-origin-and-witness");
            int lastByte=byte.MaxValue/RidgeCapacity.PairedSeats;
            int maximum=SiteRowExercise(RidgeCapacity.Default.Sites);
            foreach(int sites in new[]{lastByte,lastByte+1,maximum}.Where(n=>n<=maximum).Distinct())
                yield return Checks.Family.Probe(()=>PairedLiveSiteRows(sites),$"paired-live-{sites}");
            yield return Checks.Family.Probe(PairedRememberedSiteRows,"paired-held-rows");
            yield return Checks.Family.Probe(ExplicitLiveSiteRows,"explicit-live-rows");
            yield return Checks.Family.Probe(ExplicitMixedSiteRows,"explicit-mixed-rows");
            yield return Checks.Family.Probe(TeamSettlement,"team-settlement");
            yield return Checks.Family.Probe(StalledDraw,"stalled-draw");
            yield return Checks.Family.Probe(RetiredSiteAndClinic,"retired-site-and-clinic");
            yield return Checks.Family.Probe(SeatSevenRecovery,"seat-seven-recovery");
            yield return Checks.Family.Probe(PairedSettlement,"paired-settlement");
            yield return Checks.Family.Probe(SoloChannel,"solo-channel");
        }

        private static void SeatSevenRecovery()
        {
            var game=LoadRosterWire("seat-seven-recovery");
            int viewer=game.SeatCount-1;
            // Distant homelands need not see one another on tick one.
            // Stage a real witness to one hostile base, keeping the unrelated
            // same-faction seat hidden as the independent privacy control.
            int other=Enumerable.Range(0,viewer).First(i=>game.Participants[i].Faction==game.Participants[viewer].Faction &&
                game.Hostile(viewer,i) && !game.View(viewer).Units.Exists(u=>u.Seat==i));
            int seen=Enumerable.Range(0,viewer).First(i=>i!=other && game.Hostile(viewer,i));
            game.StageSiteWitnesses(viewer,seen);
            var opening=game.View(viewer);
            Require(opening.Units.Any(u=>u.Seat==seen && u.Kind==Hull.Base),"Missing hostile HQ witness");
            var foreign=game.View(other);
            var bytes=SeatPacket(opening,out var decoded,previous:null);
            var survey=decoded.Layout.Survey;
            Require(decoded.Seat==viewer && decoded.Hostile(other) && !decoded.Controls(other) &&
                decoded.Participants.SequenceEqual(opening.Participants) &&
                decoded.Units.All(u=>u.Seat!=other) && decoded.HomeFor(other)==-1 &&
                !RidgeRoster.PairedLobby(decoded,decoded.Own,false),"mixed seat became a lobby peer or shared a faction's private view");
            game.CheckViewerRows(decoded);
            NetworkChecks.RejectRosterFields(opening,other);
            RejectResult(game,viewer,viewer,"victory in a contested FFA",survey);
            NetworkChecks.RejectParticipation(opening,"live contact from a retired seat",retired:seen,preparedSurvey:survey);
            RejectRecording(()=>Duel.RestoreState(game.CorruptResult(active:game.ActiveMask & ~(1<<seen)),
                game.Scale,game.CheckpointTerrain),
                "saved live actor from a retired seat");
            RejectResult(game,viewer,RidgeOutcome.Draw,"contested draw without a dead position",survey);

            const int epoch=47;
            using var sender=new ReportChanges();
            using var stranger=new ReportChanges();
            var receiver=new DuelTransport.Receiver();
            static byte[] Frame(DuelView view,long revision,ReportChanges? encoder=null,long ack=0,DuelView? prior=null)
            {
                using var raw=new MemoryStream();
                using var packed=new MemoryStream();
                using var writer=new BinaryWriter(raw);
                // Like the host's event queue, deliver each authorized impact once.
                var events=prior==null ? view.Events.ToArray() : view.Events.Where(e=>e.Serial>prior.EventSerial).ToArray();
                DuelTransport.WriteReport(writer,epoch,revision,view,events,0,Array.Empty<(long,RidgeOrderResult)>());
                return (encoder==null ? raw : encoder.Select(raw,packed,epoch,view.Seat,revision,ack,
                    events.Length==0 && view.Winner==RidgeOutcome.Playing)).ToArray();
            }
            DuelView? Read(byte[] packet,DuelView? prior)
            {
                using var r=new BinaryReader(new MemoryStream(packet,false));
                var view=r.ReadByte() switch
                {
                    DuelTransport.Report=>receiver.Read(r,prior,out _),
                    DuelTransport.Gzip=>receiver.Unpack(r,prior,out _),
                    DuelTransport.Changes=>receiver.Update(r,prior),
                    _=>throw new InvalidDataException()
                };
                Require(r.BaseStream.Position==packet.Length,"trailing private report data");
                return view;
            }
            void Reject(Action action,string why)
            {
                long ack=receiver.Acknowledge, revision=receiver.Revision;
                try { action(); }
                catch(Exception e) when(e is InvalidDataException or EndOfStreamException)
                {
                    Require(receiver.Acknowledge==ack && receiver.Revision==revision,"rejected frame advanced history");
                    return;
                }
                throw new InvalidOperationException("Accepted "+why);
            }

            var full=Frame(opening,1,sender);
            Reject(()=>Read(full[..^1],null),"short anchor");
            var first=Read(full,null)!;
            Require(full[0]==DuelTransport.Gzip && receiver.Acknowledge==1 &&
                bytes.SequenceEqual(SeatPacket(first)),"last seat anchor changed disclosure");
            // Open the local audience on a detached copy of this exact world.
            // An active private recorder must never acquire an all-seat audience.
            var observer=game.CaptureCheckpoint().Restore();
            var all=new RidgeWatch(observer).Observe(RidgeWatch.All);
            Require(all.IsAllSeatsObserver && all.Tick==opening.Tick && !game.CanWatch,
                "Local full report missing or attached to a private recorder");
            Reject(()=>Frame(all,2),"local full observation");
            Reject(()=>Frame(foreign,2,sender,1),"sender changed participant");
            Reject(()=>Read(Frame(foreign,2),first),"receiver changed participant");
            // Nearby players can exchange fire on the first tick. An anchor
            // without the already delivered effects establishes the stable size.
            if(first.Events.Length>0) Reject(()=>Read(Frame(opening,2),first),"duplicate opening effects");
            var anchor=Read(Frame(opening,2,sender,prior:first),first)!;
            Require(anchor.Events.Length==0 && anchor.EventSerial==first.EventSerial && receiver.Acknowledge==2,
                "opening event cursor changed on the independent anchor");
            _=Frame(foreign,1,stranger);
            _=Frame(foreign,2,stranger,prior:foreign);
            Require(game.Apply(other,new Directive(Maneuver.Reserve,0,30,5)) &&
                bytes.SequenceEqual(SeatPacket(game.View(viewer))),"same-faction reserve disclosed");
            var alien=Frame(game.View(other),3,stranger,2,foreign);
            Require(alien[0]==DuelTransport.Changes,"missing other seat delta");
            Reject(()=>Read(alien,anchor),"cross-seat delta");
            Require(game.Apply(viewer,new Directive(Maneuver.Reserve,0,20,10)),"last seat reserve");
            var changed=game.View(viewer);
            var delta=Frame(changed,3,sender,2,anchor);
            Require(delta[0]==DuelTransport.Changes,"last seat update was not a delta");
            Reject(()=>Read(delta[..^1],anchor),"short delta");
            Reject(()=>Read(delta,foreign),"cross-seat predecessor");
            var current=Read(delta,anchor)!;
            Require(receiver.Acknowledge==3 && current.KeepAlloy==changed.KeepAlloy &&
                anchor.KeepAlloy==opening.KeepAlloy,"private delta lost or rewrote its base");
            Reject(()=>Read(delta,current),"stale delta");

            // Simulate loss of a full reference. An elimination before the
            // replacement anchor must revoke permissions without replacing IDs.
            _=Frame(changed,4,sender,prior:current);
            var gap=Frame(changed,5,sender,4,current);
            Require(gap[0]==DuelTransport.Changes && Read(gap,current)==null &&
                receiver.Revision==3 && receiver.Acknowledge==0,"missing base was published");
            Require(game.Apply(other,new Directive(Maneuver.Concede)) && game.Winner==RidgeOutcome.Playing,"early victory");
            var recovered=Read(Frame(game.View(viewer),6,sender,receiver.Acknowledge,current),current)!;
            Require(receiver.Acknowledge==6 && recovered.ActiveMask==game.ActiveMask &&
                recovered.IsParticipantSeat(other) && !recovered.InPlay(other) && !recovered.Hostile(other) &&
                recovered.Participants.SequenceEqual(first.Participants),"recovery restored a lost participant");
            var stale=Frame(changed,7,prior:current);
            Reject(()=>Read(stale,recovered),"restored eliminated participant");
            Reject(()=>Read(stale,current),"pre-elimination baseline");
            var next=Read(Frame(game.View(viewer),7,prior:recovered),recovered)!;
            Require(next.ActiveMask==game.ActiveMask && receiver.Revision==7,"valid raw recovery refused");
            Console.WriteLine($"PASS seat {viewer} full, delta, private grants, cross-seat rejection and elimination recovery");
        }

        private static void PairedSettlement()
        {
            var (paired,_)=Scenario.Situation.Load<RosterWireEndingInputs>("roster-wire-paired-settlement",startGameplay:false);
            using var history=paired.Recording!;
            int before=paired.Tick;
            int active=paired.ActiveMask;
            SeatPacket(paired.View(1),out var guest);
            Require(RidgeRoster.PairedLobby(guest,guest.Own,false) && guest.Hostile(0),"paired lobby control");
            NetworkChecks.RejectParticipation(guest,"retired paired participant",retired:0);
            Require(paired.Apply(0,new Directive(Maneuver.Concede)) && paired.Winner==1 && paired.Tick==before &&
                paired.ActiveMask==active && !paired.View(1).DeadPosition,"Paired settlement froze the wrong result or participants");
            CheckResult(paired);
            Console.WriteLine("PASS paired human report admission, retirement refusal and settled restore");
        }

        private static void SoloChannel()
        {
            var solo=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true);
            var bot=solo.View(1);
            Require(RidgeRoster.PairedReport(bot) && !RidgeRoster.PairedLobby(bot,bot.Own,true),
                "Solo report admission conflated a recording with a human connection");
            using(var botBytes=new MemoryStream())
            {
                using(var writer=new BinaryWriter(botBytes,System.Text.Encoding.UTF8,true)) DuelWire.WriteView(writer,bot);
                botBytes.Position=0;
                using var reader=new BinaryReader(botBytes);
                Require(reader.ReadByte()==DuelWire.Playing,"Missing bot report");
                RejectRecording(()=>DuelWire.ReadView(reader,scale:bot.Layout.Scale),"a solo bot on the human channel");
            }
            SeatPacket(solo.View(0),out var human);
            Require(RidgeRoster.PairedLobby(human,human.Own,true),"Solo human admission failed");
            Console.WriteLine("PASS Solo human admission and bot report refusal on the human channel");
        }
    }
}
