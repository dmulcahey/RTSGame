#nullable enable
using System;
using System.IO;
using System.Linq;
using Crossing;

internal static partial class NetworkChecks
{
    // Corrupt a genuine packet after encoding, then exercise the outgoing
    // guard separately, so either direction can fail independently.
    internal static void RejectParticipation(DuelView source,string label,int? winner=null,int? retired=null)
    {
        var changed=RoundTrip(source);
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
        });
        using var sink=new BinaryWriter(Stream.Null);
        try { DuelWire.WriteView(sink,changed); }
        catch(InvalidDataException) { return; }
        throw new InvalidOperationException("sent "+label);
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

    // Use the same frame offsets as the paired corruption probes. Alter the
    // final declaration, beyond the original lobby, after successful encoding.
    internal static void RejectRosterFields(DuelView view,int opponent)
    {
        int row=IdentitiesOffset+4*view.Seat*sizeof(byte);
        void BadInt(int offset,int value,string why) => Invalid(view,why,w=>
        {
            w.BaseStream.Position=offset;
            w.Write(value);
        });
        BadInt(sizeof(byte)+sizeof(int),view.SeatCount,"out-of-range viewer");
        BadInt(IdentitiesOffset+4*view.SeatCount*sizeof(byte)+sizeof(int),view.SeatCount,"stale actor owner");
        BadInt(MasksOffset+3*sizeof(int),view.SightMask | (1<<opponent),"hostile sight grant");
        BadInt(MasksOffset+4*sizeof(int),view.ControlMask | (1<<opponent),"hostile control grant");
        Invalid(view,"invalid last team",w=>{w.BaseStream.Position=row; w.Write((byte)view.SeatCount);});
    }
}

namespace Crossing
{
    public sealed partial class Duel
    {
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
            RidgeMap.Layers.CheckSurvey(io,layout.Survey);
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
                var site=RidgeSiting.Site(layout,0,seat,Hull.Depot,x,y,bank:BankOf(seat));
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
            var known=TravelFor(viewer);
            var owners=Enumerable.Range(0,SeatCount).Where(owner=>Hostile(viewer,owner)).ToArray();
            for(int y=layout.Bottom-size.HalfY;y>=layout.ShelfTop+size.HalfY;y-=2*size.HalfY)
            for(int x=RidgeLayout.OriginX-layout.Margin+size.HalfX;
                x<=RidgeLayout.OriginX+layout.Margin-size.HalfX;x+=2*size.HalfX)
            {
                var lot=RidgeSiting.Site(layout,0,SeatCount-1,Hull.Depot,x,y,bank:BankOf(SeatCount-1));
                if(!CurrentPassages.Fits(lot) || SiteVisible(viewer,lot,default)) continue;
                var history=new RidgeSite[count];
                for(int i=0;i<count;i++)
                {
                    int owner=owners[i%owners.Length];
                    history[i]=RidgeSiting.Site(layout,AllocateId(owner),owner,Hull.Depot,x,y,bank:BankOf(owner));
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
    }

    public static partial class DuelChecks
    {
        // A paired lobby is not an explicit two-seat roster. The first
        // paired profile over one byte used to fail both readers even with
        // fog off. Stage real disjoint sites at that boundary and the ceiling.
        private static void PairedSiteRows(RidgeMap map,RidgeConfig rules,RidgeConfig clear)
        {
            int stale=RidgeCapacity.Remembered, seats=RidgeCapacity.PairedSeats;
            int lastByte=byte.MaxValue/seats, maximum=map.Scale.Profile.Sites;
            foreach(int n in new[]{lastByte,lastByte+1,maximum}.Where(n=>n<=maximum).Distinct())
            {
                var profile=RidgeCapacity.Resolve(sites:n);
                var scale=n==maximum ? map.Scale : map.Scale.WithProfile(profile);
                var board=map.WithScale(scale);
                var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,profile.Settings(clear),survey:board);
                CommitRoster(game);
                game.StageSiteRows();
                var view=game.View(0);
                var occupied=view.Layout.Structures;
                int live=seats*n;
                var limits=new RidgeCapacity.SiteLimits(board,seats,true);
                Require(view.Paired && !view.Config.Fog && occupied.Length==live &&
                    Enumerable.Range(0,seats).All(i=>occupied.Count(s=>s.Seat==i)==n) &&
                    limits.Layer==live+stale && limits.Fits(live,stale) &&
                    !limits.Fits(live+1,0) && !limits.Fits(0,stale+1) &&
                    !limits.Fits(-1,0) && !limits.Fits(0,-1),
                    "Paired live and additional site limits are not independent");
                var packet=SeatPacket(view,out var copy);
                var snapshot=game.SaveState();
                var restored=Duel.RestoreState(snapshot,scale);
                Require(copy.Layout.Structures.SequenceEqual(occupied) &&
                    snapshot.SequenceEqual(restored.SaveState()) && packet.SequenceEqual(SeatPacket(restored.View(0))),
                    "Lost an occupied paired site on the wire or during restore");
                game.StageSiteRows(excess:1);
                RejectRecording(()=>game.SaveState(),"paired stale allowance borrowed for a live site");
                RejectRecording(()=>SeatPacket(game.View(0)),"paired excess live contact on the wire");
                Console.WriteLine($"PASS paired {n} sites per seat, {live} live and first excess rejected");
            }

            // The opponent observes no part of this private history. There
            // are spare live slots, but only one byte of extra rows per seat.
            var fog=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,survey:map);
            CommitRoster(fog);
            var visible=fog.View(0).Layout.Structures;
            var history=fog.StageHiddenRows(0,stale+1);
            RejectRecording(()=>fog.SaveState(),"spare paired slots borrowed for memories in a checkpoint");
            RejectRecording(()=>SeatPacket(fog.View(0)),"spare paired slots borrowed for memories on the wire");
            fog.RefreshSiteRows();
            var expected=visible.Concat(history.Take(stale)).ToArray();
            var allowed=fog.View(0);
            var mixed=SeatPacket(allowed,out var decoded);
            var saved=fog.SaveState();
            var replay=Duel.RestoreState(saved);
            Require(allowed.Layout.Structures.SequenceEqual(expected) &&
                decoded.Layout.Structures.SequenceEqual(expected) &&
                !fog.View(1).Layout.Structures.Any(site=>history.Any(row=>row.Id==site.Id)) &&
                saved.SequenceEqual(replay.SaveState()) && mixed.SequenceEqual(SeatPacket(replay.View(0))),
                "Paired site eviction, ownership or private restoration changed");
            NetworkChecks.RejectRememberedOwner(allowed,history[0]);
            Console.WriteLine($"PASS paired {visible.Length} observed + {stale} private stale, ordered eviction");
        }

        private static void SiteRows()
        {
            const int count=RidgeCapacity.Participants;
            var roster=new RidgeRoster(MatchFixtures.People(count));
            var rules=MatchFixtures.Rules(count);
            Require(rules.TrySet(RidgeConfig.IndexOf("fog"),0,out var clear),"Cannot stage open survey");
            Require(RidgeMap.TryRollBoard(68231,false,rules.CoverCount,null,out var map),"Missing extended survey");
            PairedSiteRows(map,rules,clear);
            var game=new Duel(new RidgeDeployment(roster,map,clear));
            CommitRoster(game);
            game.StageSiteRows();
            int viewer=count-1;
            var view=game.View(viewer);
            int sites=view.Layout.Scale.Profile.Sites;
            Require(view.Layout.Structures.Length==count*sites &&
                Enumerable.Range(0,count).All(i=>view.Layout.Structures.Count(s=>s.Seat==i)==sites),
                "Missing live structures at the per-owner limit");
            var bytes=game.SaveState();
            var restored=Duel.RestoreState(bytes);
            var packet=SeatPacket(view,out var copy);
            Require(bytes.SequenceEqual(restored.SaveState()) &&
                packet.SequenceEqual(SeatPacket(restored.View(viewer))) &&
                view.Layout.Structures.SequenceEqual(copy.Layout.Structures),
                "Checkpoint or private packet changed an occupied site");
            game.StageSiteRows(excess:1);
            RejectRecording(()=>game.SaveState(),"first excess live site in a checkpoint");
            RejectRecording(()=>SeatPacket(game.View(viewer)),"first excess live site in a private packet");

            const int opponents=2;
            int remembered=RidgeCapacity.Remembered;
            var teams=new RidgeRoster(MatchFixtures.People(count,teamSize:count-opponents,sight:true));
            var deployment=new RidgeDeployment(teams,map,rules);
            var small=new Duel(deployment);
            CommitRoster(small);
            small.StageHiddenRows(0,remembered+1);
            RejectRecording(()=>small.SaveState(),"empty live slots used for stale checkpoint rows");
            RejectRecording(()=>SeatPacket(small.View(0)),"empty live slots used for stale packet rows");
            var fog=new Duel(deployment);
            CommitRoster(fog);
            fog.StageSiteRows();
            var physical=fog.StageSiteWitnesses(0);
            var current=fog.View(0);
            int live=current.Layout.Structures.Length;
            Require(live==count*sites && current.Config.Fog && (current.SightMask&current.HostileMask)==0 &&
                current.Layout.Structures.SequenceEqual(physical),$"Shared sites under fog: {live} of {count*sites}.");
            fog.CheckViewerRows(current);
            var history=fog.StageHiddenRows(0,remembered+1);
            RejectRecording(()=>fog.SaveState(),"excess stale checkpoint rows");
            RejectRecording(()=>SeatPacket(fog.View(0)),"wrapped stale byte count");
            fog.RefreshSiteRows();
            var allowed=fog.View(0);
            var expected=current.Layout.Structures.Concat(history.Take(remembered)).ToArray();
            Require(allowed.Layout.Structures.SequenceEqual(expected),"Lost live sites or changed stale eviction order");
            var mixed=SeatPacket(allowed,out var observed);
            var snapshot=fog.SaveState();
            var replay=Duel.RestoreState(snapshot);
            Require(observed.Layout.Structures.SequenceEqual(expected) &&
                snapshot.SequenceEqual(replay.SaveState()) && mixed.SequenceEqual(SeatPacket(replay.View(0))),
                "Live sites and last-seen reports did not survive restoration");
            NetworkChecks.RejectRememberedOwner(allowed,history[0]);
            var old=expected[^1];
            var other=history.First(row=>row.Seat!=old.Seat);
            expected[^1]=RidgeSiting.Site(allowed.Layout,other.Id,old.Seat,old.Kind,old.X,old.Y,
                bank:allowed.BankOf(old.Seat));
            allowed.Layout=allowed.Layout.WithSites(expected,allowed.Layout.Supports);
            RejectRecording(()=>SeatPacket(allowed),"duplicate remembered actor");
            Console.WriteLine($"PASS {count*sites} live sites and {live} shared + {remembered} stale, saved and decoded");
        }

        private static void CheckResult(Duel game)
        {
            var state=game.SaveState();
            var restored=Duel.RestoreState(state);
            Require(state.SequenceEqual(restored.SaveState()),"Result changed in a checkpoint");
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var packet=SeatPacket(game.View(seat),out var view);
                Require(view.Winner==game.Winner && view.ActiveMask==game.ActiveMask &&
                    view.DeadPosition==game.View(seat).DeadPosition &&
                    packet.SequenceEqual(SeatPacket(restored.View(seat))),"Result changed in a private packet");
            }
        }

        private static void RejectResult(Duel game,int viewer,int winner,string label)
        {
            var bytes=game.CorruptResult(winner);
            RejectRecording(()=>Duel.CheckpointFormat(bytes,game.Scale),label+" in a seek");
            RejectRecording(()=>Duel.RestoreState(bytes),label+" in a restore");
            NetworkChecks.RejectParticipation(game.View(viewer),label,winner);
        }

        private static void ResultAuthority()
        {
            var team=MatchFixtures.Create(4,teamSize:2);
            CommitRoster(team);
            var concede=new Directive(Maneuver.Concede);
            const int representative=2,teammate=3;
            Require(team.Apply(0,concede) && team.Apply(1,concede) && team.Winner==representative,"Team settlement");
            CheckResult(team);
            RejectResult(team,0,teammate,"higher surviving representative");
            RejectResult(team,0,RidgeOutcome.Draw,"draw with a sole surviving team");
            RejectResult(team,0,RidgeOutcome.Playing,"ongoing match with a sole surviving team");
            RejectRecording(()=>Duel.RestoreState(team.CorruptResult(RidgeOutcome.Draw,dead:true)),
                "dead position with a sole surviving team");

            // Two explicitly deployed seats still retire normally. With only
            // their bases left and no spending power they can draw by impasse.
            var stalled=MatchFixtures.Create(RidgeCapacity.PairedSeats);
            CommitRoster(stalled);
            stalled.StageScaleDuel();
            stalled.Step();
            Require(stalled.Winner==RidgeOutcome.Draw && stalled.View(0).DeadPosition &&
                stalled.ActiveMask==stalled.Participants.All,"Missing contested dead position");
            CheckResult(stalled);
            RejectRecording(()=>Duel.RestoreState(stalled.CorruptResult(dead:false)),"unexplained contested draw");

            var fog=MatchFixtures.Create(4);
            CommitRoster(fog);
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

        internal static void RosterWire()
        {
            SiteRows();
            var game=MatchFixtures.Create(RidgeCapacity.Participants);
            CommitRoster(game);
            int viewer=game.SeatCount-1;
            // Distant homelands need not see one another on tick one.
            // Stage a real witness to one hostile base, keeping the unrelated
            // same-faction seat hidden as the independent privacy control.
            int other=Enumerable.Range(0,viewer).First(i=>game.Participants[i].Faction==game.Participants[viewer].Faction &&
                game.BankOf(i)!=game.BankOf(viewer));
            int seen=Enumerable.Range(0,viewer).First(i=>i!=other && game.Hostile(viewer,i));
            game.StageSiteWitnesses(viewer,seen);
            var opening=game.View(viewer);
            Require(opening.Units.Any(u=>u.Seat==seen && u.Kind==Hull.Base),"Missing hostile HQ witness");
            var foreign=game.View(other);
            var bytes=SeatPacket(opening,out var decoded);
            Require(decoded.Seat==viewer && decoded.Hostile(other) && !decoded.Controls(other) &&
                decoded.Participants.SequenceEqual(opening.Participants) &&
                decoded.Units.All(u=>u.Seat!=other) && decoded.HomeFor(other)==-1 &&
                !RidgeRoster.PairedLobby(decoded,decoded.Own,false),"mixed seat became a lobby peer or shared a faction's private view");
            game.CheckViewerRows(decoded);
            NetworkChecks.RejectRosterFields(opening,other);
            RejectResult(game,viewer,viewer,"victory in a contested FFA");
            NetworkChecks.RejectParticipation(opening,"live contact from a retired seat",retired:seen);
            RejectRecording(()=>Duel.RestoreState(game.CorruptResult(active:game.ActiveMask & ~(1<<seen))),
                "saved live actor from a retired seat");
            RejectResult(game,viewer,RidgeOutcome.Draw,"contested draw without a dead position");
            ResultAuthority();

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
            var all=new RidgeWatch(game).Observe(RidgeWatch.All);
            Require(all.PublicAudience,"missing local full report");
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
                recovered.Player(other) && !recovered.InPlay(other) && !recovered.Hostile(other) &&
                recovered.Participants.SequenceEqual(first.Participants),"recovery restored a lost participant");
            var stale=Frame(changed,7,prior:current);
            Reject(()=>Read(stale,recovered),"restored eliminated participant");
            Reject(()=>Read(stale,current),"pre-elimination baseline");
            var next=Read(Frame(game.View(viewer),7,prior:recovered),recovered)!;
            Require(next.ActiveMask==game.ActiveMask && receiver.Revision==7,"valid raw recovery refused");

            var paired=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians);
            CommitRoster(paired);
            SeatPacket(paired.View(1),out var guest);
            Require(RidgeRoster.PairedLobby(guest,guest.Own,false) && guest.Hostile(0),"paired lobby control");
            NetworkChecks.RejectParticipation(guest,"retired paired participant",retired:0);
            Require(paired.Apply(0,new Directive(Maneuver.Concede)) && paired.Winner==1,"Paired settlement");
            CheckResult(paired);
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
                Reject(()=>DuelWire.ReadView(reader,scale:bot.Layout.Scale),"a solo bot on the human channel");
            }
            SeatPacket(solo.View(0),out var human);
            Require(RidgeRoster.PairedLobby(human,human.Own,true),"Solo human admission failed");
            Console.WriteLine("PASS active actor membership, team settlement, dead position, retired memory and paired freeze");
            Console.WriteLine($"PASS seat {viewer} full, delta, private grants, cross-seat rejection and elimination recovery");
        }
    }
}
