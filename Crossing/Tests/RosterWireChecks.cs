#nullable enable
using System;
using System.IO;
using System.Linq;
using Crossing;

internal static partial class NetworkChecks
{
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
        private static void SiteRows()
        {
            const int count=RidgeCapacity.Participants;
            var roster=new RidgeRoster(MatchFixtures.People(count));
            var rules=MatchFixtures.Rules(count);
            Require(rules.TrySet(RidgeConfig.IndexOf("fog"),0,out var clear),"Cannot stage open survey");
            Require(RidgeMap.TryRollBoard(68231,false,rules.CoverCount,null,out var map),"Missing extended survey");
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
            var current=fog.View(0);
            int live=current.Layout.Structures.Length;
            Require(live==count*sites && current.Config.Fog,"Missing shared live sites under fog");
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
            var paired=new RidgeCapacity.SiteLimits(view.Layout,RidgeCapacity.PairedSeats,true);
            Require(paired.Fits(paired.Live,remembered-paired.Live) &&
                !paired.Fits(paired.Live,remembered-paired.Live+1),"Paired eviction boundary changed");
            Console.WriteLine($"PASS {count*sites} live sites and {live} shared + {remembered} stale, saved and decoded");
        }

        internal static void RosterWire()
        {
            SiteRows();
            var game=MatchFixtures.Create(RidgeCapacity.Participants);
            CommitRoster(game);
            int viewer=game.SeatCount-1;
            var opening=game.View(viewer);
            int other=Enumerable.Range(0,viewer).First(i=>opening.FactionOf(i)==opening.Own && opening.BankOf(i)!=opening.BankOf(viewer));
            var foreign=game.View(other);
            var bytes=SeatPacket(opening,out var decoded);
            Require(decoded.Seat==viewer && decoded.Hostile(other) && !decoded.Controls(other) &&
                decoded.Participants.SequenceEqual(opening.Participants) &&
                decoded.Units.All(u=>u.Seat!=other) && decoded.HomeFor(other)==-1 &&
                !RidgeRoster.PairedLobby(decoded,decoded.Own,false),"mixed seat became a lobby peer or shared a faction's private view");
            game.CheckViewerRows(decoded);
            NetworkChecks.RejectRosterFields(opening,other);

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
                var events=prior==null ? view.Events : view.Events.Where(e=>e.Serial>prior.EventSerial).ToArray();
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

            var paired=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,worldScale:true);
            CommitRoster(paired);
            SeatPacket(paired.View(1),out var guest);
            Require(RidgeRoster.PairedLobby(guest,guest.Own,false) && guest.Hostile(0),"paired lobby control");
            Console.WriteLine($"PASS seat {viewer} full, delta, private grants, cross-seat rejection and elimination recovery");
        }
    }
}
