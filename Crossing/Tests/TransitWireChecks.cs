#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private const int TransitReportHeader=sizeof(byte)+2*sizeof(int)+2*sizeof(long);

        // Link owns these field widths and the live reader. Use a normal game
        // opening, then stage only detached wire rows to cross the old cursor
        // ceiling cheaply. Replay and shot resolution have separate controls.
        private static void TransitWire()
        {
            const RidgeCombatRules transit=RidgeCombatRules.Transit;
            var prior=RidgeMap.Generate(ScenarioRules.DefaultSeed).WithFrontier(true,true).WithCoast().WithBights();
            var survey=prior.WithCapes();
            Require(RidgeConfig.Standard.TrySet(RidgeConfig.IndexOf("fog"),0,out var config),"Transit wire sight");
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,config,survey:survey,combatRules:transit);
            var ready=new Directive(Maneuver.Commit,1);
            Require(game.Apply(0,ready) && game.Apply(1,ready),"Transit wire opening");
            game.Step();
            var live=game.View(0);
            var quiet=SeatPacket(live,out var staged);
            const int map=sizeof(byte)+5*sizeof(int), profile=map+sizeof(byte)+sizeof(int);
            const int geometry=profile+sizeof(int);
            int speed=geometry+LaunchGeometry.Length;
            Require(GeometryOffset(quiet,transit)==geometry,"Transit packet changed its recorded fit");
            Require(live.Events.Length==0 && live.CombatRules==transit && staged.CombatRules==transit &&
                staged.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial &&
                quiet[map]==(0x80|0x20|(byte)Arena.Ridge) &&
                BinaryPrimitives.ReadInt32LittleEndian(quiet.AsSpan(profile))==RidgeMountGeometry.AimRevision &&
                BinaryPrimitives.ReadInt32LittleEndian(quiet.AsSpan(speed))==staged.GuardSpeedMmPerSecond,
                "Transit wire lost active profile");

            static void Write(DuelView view)
            {
                using var sink=new BinaryWriter(Stream.Null);
                DuelWire.WriteView(sink,view);
            }
            static void RefusePacket(byte[] changed,string reason)
            {
                using var reader=new BinaryReader(new MemoryStream(changed,false));
                Require(reader.ReadByte()==DuelWire.Playing,"corrupt control marker");
                RejectRecording(()=>DuelWire.ReadView(reader),reason);
            }
            static void Bad(byte[] valid,int offset,byte value,string reason)
            {
                var changed=(byte[])valid.Clone();
                changed[offset]=value;
                RefusePacket(changed,reason);
            }
            Bad(quiet,map,(byte)(quiet[map]|0x40),"combined District and Transit");
            foreach(int invalid in new[]{ClearanceAimRevision,RidgeMountGeometry.AimRevision+1})
            {
                var changed=(byte[])quiet.Clone();
                BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(profile),invalid);
                RefusePacket(changed,$"Transit packet aim revision {invalid}");
            }
            Bad(quiet,geometry,(byte)(quiet[geometry]^1),"foreign Patrol geometry");
            var wrongFit=(byte[])quiet.Clone();
            ReplaceGeometry(wrongFit,transit,RidgeCombatRules.Grounded);
            RefusePacket(wrongFit,"Grounded fit in a Transit packet");
            Bad(quiet,speed,(byte)(quiet[speed]^1),"off-step projectile speed");
            var flat=staged.WithEvents(staged.Events);
            flat.Layout=prior.ForDeployment(true);
            RejectRecording(()=>Write(flat),"Transit on a pre-relief survey");
            foreach(var rules in new[]{RidgeCombatRules.Original,RidgeCombatRules.District})
            {
                var old=staged.WithEvents(staged.Events);
                old.CombatRules=rules;
                RejectRecording(()=>Write(old),"inactive rule carrying projectile speed");
                old.GuardSpeedMmPerSecond=0;
                old.EventSerial=int.MaxValue;
                SeatPacket(old,out var previous);
                Require(previous.EventSerial==old.EventSerial,"legacy last cursor");
                old.EventSerial++;
                RejectRecording(()=>Write(old),"wrapped legacy cursor");
            }

            // Deliberate packet-only stress. Include an altitude-only segment,
            // an anonymous contact, an unlinked expiry and an instant action.
            const long cut=(long)uint.MaxValue+1;
            var guard=staged.Units.First(c=>c.Seat==0 && c.Kind==Hull.Patrol);
            int x=guard.X,y=guard.Y,z=staged.Layout.Grade(x,y);
            var launch=new BattleEvent { Serial=cut+1, LaunchSerial=cut+1, Tick=live.Tick,
                Source=guard.Id, Target=-1, X=x,Y=y,Z=z,TX=x,TY=y,TZ=z,Phase=RidgeEventPhase.Launch };
            var travel=launch;
            // (2,-3,6) has length seven. This mixed-sign launch has an exact
            // encoding, and all axes and their order are independently visible.
            const short unit=short.MaxValue/7;
            launch.BoreX=2*unit; launch.BoreY=-3*unit; launch.BoreZ=6*unit;
            travel.Serial++;
            travel.Phase=RidgeEventPhase.Segment;
            travel.Source=-1;
            travel.TZ++;
            var hit=travel;
            hit.Serial++;
            hit.Phase=RidgeEventPhase.Impact;
            hit.Target=guard.Id;
            hit.Z=hit.TZ;
            hit.Outcome=RidgeImpactOutcome.ZeroHull;
            var expiry=hit;
            expiry.Serial++;
            expiry.Phase=RidgeEventPhase.Expire;
            expiry.LaunchSerial=0;
            expiry.Target=-1;
            expiry.Outcome=RidgeImpactOutcome.None;
            var instant=hit;
            instant.Serial=expiry.Serial+1;
            instant.Phase=RidgeEventPhase.Instant;
            instant.LaunchSerial=instant.Z=instant.TZ=0;
            instant.Damage=1;
            instant.Outcome=RidgeImpactOutcome.Hull;
            var rows=new[]{launch,travel,hit,expiry,instant};
            staged.Events=rows;
            staged.EventSerial=instant.Serial;
            staged.EffectsThrough=cut;
            var data=SeatPacket(staged,out var copy);
            const int row=2*sizeof(long)+11*sizeof(int)+3*sizeof(byte), bore=3*sizeof(short);
            int axis=quiet.Length+row;
            Require(data.Length==quiet.Length+rows.Length*row+bore && copy.Events.SequenceEqual(rows) &&
                copy.EventSerial==staged.EventSerial && copy.EffectsThrough==cut &&
                BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(axis))==launch.BoreX &&
                BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(axis+sizeof(short)))==launch.BoreY &&
                BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(axis+2*sizeof(short)))==launch.BoreZ,
                "Transit phase, launch direction or cursor width changed");
            // Stress this opening with the widest row in every backlog slot
            // and full queue, sighting and receipt reserves at the same time.
            const int receipt=sizeof(long)+7*sizeof(int)+2*sizeof(byte), mark=2*sizeof(long)+sizeof(int);
            int backlog=BattleEvent.NetworkLimit(transit);
            long reserved=(long)RidgeCapacity.Wire.Contacts*(DirectiveCodec.QueueLimit*DirectiveCodec.Size+mark)
                +(long)DuelOrders.OutcomeLimit*receipt;
            Require(TransitReportHeader+quiet.Length+(long)backlog*(row+bore)+reserved<=DuelTransport.MaxReport,
                "Transit launch pressure exhausted the report reserve");
            var excess=(byte[])quiet.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(excess.AsSpan(quiet.Length-sizeof(int)),checked(backlog+1));
            BinaryPrimitives.WriteInt64LittleEndian(excess.AsSpan(quiet.Length-sizeof(int)-2*sizeof(long)),backlog+1L);
            using(var over=new BinaryReader(new MemoryStream(excess,false)))
            {
                Require(over.ReadByte()==DuelWire.Playing,"pressure control marker");
                RejectRecording(()=>DuelWire.ReadView(over),"oversized Transit backlog");
            }
            const int phase=row-2*sizeof(int)-sizeof(long)-sizeof(byte);
            Bad(data,quiet.Length+phase,byte.MaxValue,"unknown flight phase");
            Bad(data,quiet.Length+phase+1,(byte)(data[quiet.Length+phase+1]^1),"foreign launch correlation");
            Bad(data,quiet.Length+2*row+bore+phase,(byte)RidgeEventPhase.Instant,"physical contact replayed as instant fire");
            // All individual rows remain valid. Change only the positive
            // link, both on outbound objects and in an otherwise good packet.
            void Relink(int skip,int index,long replacement,string reason,bool segment=false)
            {
                var tail=rows.Skip(skip).ToArray();
                if(segment)
                {
                    var anonymousSpan=travel;
                    anonymousSpan.Serial=tail[index-skip].Serial;
                    anonymousSpan.LaunchSerial=0;
                    tail[index-skip]=anonymousSpan;
                }
                var part=staged.WithEvents(tail,cut+skip);
                var bytes=SeatPacket(part,out var accepted);
                Require(accepted.Events.SequenceEqual(tail),"lost valid retained or clipped link");
                int offset=quiet.Length+(index-skip)*row+(skip==0 ? bore : 0)+phase+1;
                Require(BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(offset))==tail[index-skip].LaunchSerial,
                    "wrong launch-link byte control");
                tail[index-skip].LaunchSerial=replacement;
                Require(tail[index-skip].ValidPayload(transit),"control failed row validation");
                RejectRecording(()=>Write(staged.WithEvents(tail,cut+skip)),reason+" sent");
                BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(offset),replacement);
                using var input=new BinaryReader(new MemoryStream(bytes,false));
                Require(input.ReadByte()==DuelWire.Playing,"changed link marker");
                RejectRecording(()=>DuelWire.ReadView(input),reason+" received");
            }
            Relink(0,2,travel.Serial,"impact linked to retained segment");
            Relink(0,3,launch.Serial,"expiry after impact");
            Relink(1,3,launch.Serial,"duplicate terminal after clipped launch");
            Relink(0,3,launch.Serial,"segment after impact",segment:true);
            Relink(1,3,launch.Serial,"segment after impact with clipped launch",segment:true);

            foreach(short component in new short[]{0,short.MinValue,short.MaxValue/2})
            {
                var malformed=(BattleEvent[])rows.Clone();
                malformed[0].BoreX=component;
                malformed[0].BoreY=malformed[0].BoreZ=0;
                RejectRecording(()=>Write(staged.WithEvents(malformed)),"invalid outgoing bore");
                var bits=(byte[])data.Clone();
                bits.AsSpan(axis,bore).Clear();
                BinaryPrimitives.WriteInt16LittleEndian(bits.AsSpan(axis),component);
                using var input=new BinaryReader(new MemoryStream(bits,false));
                Require(input.ReadByte()==DuelWire.Playing,"malformed launch marker");
                RejectRecording(()=>DuelWire.ReadView(input),"invalid incoming bore");
            }
            var unlinked=hit;
            unlinked.LaunchSerial=0;
            unlinked.Serial=instant.Serial;
            var hidden=SeatPacket(staged.WithEvents(new[]{unlinked}),out var anonymous);
            Require(hidden.Length==quiet.Length+row && anonymous.Events[0].Equals(unlinked) &&
                anonymous.Events[0].Source==-1 && anonymous.Events[0].LaunchSerial==0,
                "anonymous contact exposed a bore or launch");
            unlinked.BoreX=short.MaxValue;
            RejectRecording(()=>Write(staged.WithEvents(new[]{unlinked})),"bore on a hidden-source contact");
            var leak=hit;
            leak.Source=guard.Id;
            RejectRecording(()=>Write(staged.WithEvents(new[]{leak})),"source on physical impact");
            var fake=launch;
            fake.Target=guard.Id;
            RejectRecording(()=>Write(staged.WithEvents(new[]{fake})),"target on physical launch");
            foreach(var c in staged.Units)
                if(!staged.Reports(c))
                {
                    c.Sighting=live.Units.First(u=>u.Id==c.Id).Sighting;
                    c.SeenFrom=live.Tick;
                    c.SeenAfter=cut;
                }
            TransitDelivery(staged,rows,map,speed);
            BracedWire(survey,config,quiet,map,speed,RidgeCombatRules.Braced,0x10);
            BracedWire(survey,config,quiet,map,speed,RidgeCombatRules.Grounded,0x08);
        }

        // Stage just the condition and two detached cue rows. Check a
        // production publication and incremental send as well as raw bytes.
        // These tests do not establish physical exposure or legal recovery.
        private static void BracedWire(RidgeMap survey,RidgeConfig config,byte[] transit,int map,int speed,
            RidgeCombatRules profile,byte tag)
        {
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,config,survey:survey,combatRules:profile);
            var ready=new Directive(Maneuver.Commit,1);
            Require(game.Apply(0,ready) && game.Apply(1,ready),$"{profile} deployment");
            game.Step();
            var publish=game.NetworkPublisher();
            using var body=new DuelTransport.ReportBody();
            using var receiver=new DuelTransport.Receiver();
            DuelView? previous=null;
            DuelView Deliver(Duel.WorldGeneration cut)
            {
                var view=cut.View(0);
                using var buffer=new MemoryStream();
                body.Build(1,cut.Number,view,Array.Empty<BattleEvent>(),0,
                    Array.Empty<(long,RidgeOrderResult)>(),cut.Number).WriteTo(buffer);
                buffer.Position=0;
                using var reader=new BinaryReader(buffer);
                Require(reader.ReadByte()==DuelTransport.Report,"Braced delivery marker");
                previous=receiver.Read(reader,previous,out _,bounded:true);
                return previous;
            }
            var first=Deliver(publish(game.Participants.All));
            var quiet=SeatPacket(first);
            var expected=(byte[])transit.Clone();
            expected[map]=(byte)(0x80|tag|(byte)Arena.Ridge);
            ReplaceGeometry(expected,RidgeCombatRules.Transit,profile);
            Require(first.CombatRules==profile && quiet.SequenceEqual(expected),$"Quiet {profile} report changed legacy layout");
            static void Refuse(byte[] bad,DuelView? prior=null)
            {
                using var input=new BinaryReader(new MemoryStream(bad,false));
                Require(input.ReadByte()==DuelWire.Playing,"Braced control marker");
                RejectRecording(()=>DuelWire.ReadView(input,prior),"invalid brace report or rules change");
            }
            Refuse(transit,first);
            var stale=(byte[])quiet.Clone();
            ReplaceGeometry(stale,profile,profile==RidgeCombatRules.Grounded ?
                RidgeCombatRules.Braced : RidgeCombatRules.Grounded);
            Refuse(stale);
            // Other known flags must conflict. The next low bit would
            // instead be an unknown arena. Neither may silently alias Ridge.
            foreach(byte flag in new byte[]{0x40,0x20,0x10,0x08,0x04})
            {
                if(flag==tag) continue;
                var mixed=(byte[])quiet.Clone();
                mixed[map]|=flag;
                Refuse(mixed);
            }
            var actor=first.Units.First(c=>c.Kind==Hull.Patrol && c.Seat==0);
            int id=actor.Id;
            game.StageArchivedBraces(id,GuardBrace.Port);
            var cut=publish(game.Participants.All);
            var current=Deliver(cut);
            var packed=SeatPacket(current,out var staged);
            int posture=Enumerable.Range(0,quiet.Length).Single(i=>packed[i]!=quiet[i]);
            var rival=cut.View(1);
            SeatPacket(rival,out var visible);
            Require(quiet.Length==packed.Length && (packed[posture]^quiet[posture])==0x40 &&
                actor.Detail.DamagedBraces==GuardBrace.None &&
                current.ReportedContact(id)!.Detail.DamagedBraces==GuardBrace.Port &&
                visible.ReportedContact(id)!.Detail.DamagedBraces==GuardBrace.Port &&
                visible.ReportedContact(id)!.Detail.Target==0 && visible.Events.Length==0,
                "Lost brace-only update, changed frozen row or disclosed service");
            NetworkChecks.PrivateView(visible);
            var old=(byte[])packed.Clone();
            old[map]=transit[map];
            ReplaceGeometry(old,profile,RidgeCombatRules.Transit);
            Refuse(old);
            var worker=staged.Units.First(c=>c.Seat==0 && c.Kind==Hull.Worker);
            void BadPosture(Contact unit,GuardBrace value)
            {
                var saved=unit.Detail;
                var invalid=saved;
                invalid.DamagedBraces=value;
                unit.Detail=invalid;
                RejectRecording(()=>SeatPacket(staged),"brace on wrong hull or unassigned bit");
                unit.Detail=saved;
            }
            BadPosture(worker,GuardBrace.Port);
            BadPosture(staged.ReportedContact(id)!,(GuardBrace)4);

            const long retired=(long)uint.MaxValue+1;
            var hit=new BattleEvent { Source=-1,Target=id,Serial=retired+2,Tick=game.Tick,
                X=actor.X,Y=actor.Y,TX=actor.X,TY=actor.Y,Phase=RidgeEventPhase.Impact,
                Outcome=RidgeImpactOutcome.BraceHit,Brace=GuardBrace.Port };
            var repair=new BattleEvent { Source=worker.Id,Target=id,Serial=retired+1,Tick=game.Tick,
                X=worker.X,Y=worker.Y,TX=actor.X,TY=actor.Y,Outcome=RidgeImpactOutcome.BraceRepair,Brace=GuardBrace.Starboard };
            // Starboard repair followed by a fresh port strike. Only the
            // resulting port failure belongs in the resumed condition.
            var rows=new[]{repair,hit};
            staged.Events=rows;
            staged.EventSerial=hit.Serial;
            staged.EffectsThrough=retired;
            var packet=SeatPacket(staged,out var received);
            const int row=2*sizeof(long)+11*sizeof(int)+3*sizeof(byte);
            const int code=sizeof(long)+9*sizeof(int)+sizeof(byte);
            Require(packet.Length==quiet.Length+2*row && packet[quiet.Length+code]==0x84 &&
                packet[quiet.Length+row+code]==0x43 && received.Events.SequenceEqual(rows),
                "Braced cue layout or side changed");
            NetworkChecks.PrivateView(received);
            foreach(var item in rows)
            {
                var bytes=game.WriteArchiveEvents(item);
                int offset=sizeof(int)+code;
                Require(bytes.Length==sizeof(int)+row && bytes[offset]==(item.IsRepair ? 0x84 : 0x43) &&
                    game.ReadArchiveEvent(bytes).Equals(item),"Braced checkpoint lost event flags");
                var damaged=(byte[])packet.Clone();
                bytes[offset]&=0x3f;
                damaged[quiet.Length+code+(item.IsRepair ? 0 : row)]&=0x3f;
                RejectRecording(()=>game.ReadArchiveEvent(bytes),"missing archived brace side");
                Refuse(damaged);

                // Both flags are valid on a Guard, never on one event.
                // Set only the two side bits in otherwise legal bytes.
                bytes[offset]|=0xc0;
                damaged[quiet.Length+code+(item.IsRepair ? 0 : row)]|=0xc0;
                RejectRecording(()=>game.ReadArchiveEvent(bytes),"both archived brace sides in one event");
                Refuse(damaged);
            }
            void Reject(BattleEvent invalid)
            {
                invalid.Serial=hit.Serial;
                RejectRecording(()=>game.WriteArchiveEvents(invalid),"malformed archived brace consequence");
                RejectRecording(()=>SeatPacket(staged.WithEvents(new[]{invalid})),"malformed private brace consequence");
            }
            var bad=hit; bad.Brace=GuardBrace.Both; Reject(bad);
            bad=hit; bad.Brace=(GuardBrace)4; Reject(bad);
            bad=hit; bad.Target=worker.Id; Reject(bad);
            bad=hit; bad.Damage=1; Reject(bad);
            bad=repair; bad.Brace=GuardBrace.Both; Reject(bad);
            bad=repair; bad.Repaired=1; Reject(bad);
            bad=repair; bad.Source=id; Reject(bad);
            bad=repair; bad.Source=staged.Units.First(c=>c.Seat!=0 && c.Kind==Hull.Worker).Id; Reject(bad);
            bad=repair; bad.Source=staged.Units.First(c=>c.Seat==0 && c.Kind==Hull.Base).Id; Reject(bad);

            foreach(var c in staged.Units)
                if(!staged.Reports(c))
                {
                    c.Sighting=current.ReportedContact(c.Id)!.Sighting;
                    c.SeenFrom=game.Tick;
                    c.SeenAfter=retired;
                }
            TransitDelivery(staged,rows,map,speed);
            // A resumed loopback seat retains condition without receiving
            // events from the checkpoint a second time.
            using var stream=new MemoryStream();
            var resumed=new DuelHost.ViewWriter();
            resumed.Resume(staged.EventSerial);
            resumed.Start(stream);
            try { Require(resumed.Send(staged),"Resume refused Braced report"); }
            finally { resumed.Complete(); }
            using var restart=new DuelTransport.Receiver();
            using var input=new BinaryReader(new MemoryStream(stream.ToArray(),false));
            Require(input.ReadByte()==DuelTransport.Report,"Braced resume marker");
            var restored=restart.Read(input,null,out _,bounded:true);
            Require(restored.Events.Length==0 && restored.EventSerial==staged.EventSerial &&
                restored.ReportedContact(id)!.Detail.DamagedBraces==GuardBrace.Port,
                "Resume lost Braced condition or replayed retired cues");
            game.StageArchivedBraces(id,GuardBrace.None);
            var cleared=Deliver(publish(game.Participants.All));
            Require(SeatPacket(cleared).SequenceEqual(quiet) && current.ReportedContact(id)!.Detail.DamagedBraces==GuardBrace.Port,
                "Repair did not clear the current posture or changed retained damage");
        }

        private static void TransitDelivery(DuelView staged,BattleEvent[] rows,int map,int speed)
        {
            using var output=new MemoryStream();
            var writer=new DuelHost.ViewWriter();
            writer.Resume(staged.EffectsThrough);
            writer.Start(output);
            try { Require(writer.Send(staged),"Transit event queue rejected a resumed cursor"); }
            finally { writer.Complete(); }
            using var receiver=new DuelTransport.Receiver();
            DuelView Receive(byte[] packet,DuelView? prior)
            {
                using var reader=new BinaryReader(new MemoryStream(packet,false));
                Require(reader.ReadByte()==DuelTransport.Report,"expected uncompressed seat report");
                return receiver.Read(reader,prior,out _,bounded:true);
            }
            var current=Receive(output.ToArray(),null);
            NetworkChecks.PrivateView(current);
            Require(current.Events.SequenceEqual(rows) && current.Units.Any(c=>!current.Reports(c) &&
                c.SeenAfter==staged.EffectsThrough && c.SeenAfter>uint.MaxValue),"lost wide foreign sighting mark");
            var retry=staged.WithEvents(Array.Empty<BattleEvent>());
            var none=Array.Empty<(long,RidgeOrderResult)>();
            using var frame=new MemoryStream();
            using var w=new BinaryWriter(frame);
            DuelTransport.WriteReport(w,writer.Epoch,2,retry,Array.Empty<BattleEvent>(),0,none);
            var valid=frame.ToArray();
            var stale=(byte[])valid.Clone();
            // Between the two brace profiles even a fully valid payload
            // cannot justify changing contact rules within a session.
            bool braced=staged.CombatRules is RidgeCombatRules.Braced or RidgeCombatRules.Grounded;
            var alternateFit=staged.CombatRules==RidgeCombatRules.Grounded ?
                RidgeCombatRules.Braced : RidgeCombatRules.Grounded;
            ReplaceGeometry(stale,staged.CombatRules,alternateFit);
            RejectRecording(()=>Receive(stale,current),"changed live geometry with the same profile");
            if(!braced) stale=(byte[])valid.Clone();
            stale[TransitReportHeader+map]^=(byte)(braced ? 0x10|0x08 : 0x20);
            RejectRecording(()=>Receive(stale,current),"changed live combat tag");
            var change=(byte[])valid.Clone();
            var speedField=Duel.GuardProjectileSpeed;
            int alternate=retry.GuardSpeedMmPerSecond==speedField.Min ? speedField.Max : speedField.Min;
            BinaryPrimitives.WriteInt32LittleEndian(change.AsSpan(TransitReportHeader+speed),alternate);
            RejectRecording(()=>Receive(change,current),"changed live speed");
            Require(receiver.Revision==1 && Receive(valid,current).Events.Length==0 && receiver.Revision==2,
                "rejected report consumed the live receiver");
            using var body=new DuelTransport.ReportBody();
            body.Build(writer.Epoch,1,staged,rows,0,none,0);
            if(braced)
            {
                retry.CombatRules=staged.CombatRules==RidgeCombatRules.Braced ?
                    RidgeCombatRules.Grounded : RidgeCombatRules.Braced;
                RejectRecording(()=>body.Build(writer.Epoch,2,retry,Array.Empty<BattleEvent>(),0,none,0),
                    "sender switched contact rules");
                retry.CombatRules=staged.CombatRules;
            }
            retry.GuardSpeedMmPerSecond=alternate;
            RejectRecording(()=>body.Build(writer.Epoch,2,retry,Array.Empty<BattleEvent>(),0,none,0),
                "sender changed projectile speed");
            Console.WriteLine($"PASS {NetworkChecks.WireLabel} {staged.CombatRules} stages, launch-only bore, hidden endpoints, wide seat and sighting cursors, stable profile");
        }
    }
}
