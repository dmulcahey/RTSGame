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
        // Exercise the real envelope, including any physical profile, before
        // changing just the arena field. Do not hard-code a byte offset.
        internal static void ReplaceArena(byte[] state, byte code)
        {
            using var buffer = new MemoryStream(state, true);
            using var reader = new BinaryReader(buffer);
            Header(new MatchStream(reader), null, RidgeScale.Default, out _,out _);
            buffer.Position -= sizeof(int);
            using var writer = new BinaryWriter(buffer);
            writer.Write((int)code);
        }

        internal static int DepositHeader(byte[] state,RidgeScaleSnapshot scale)
        {
            using var input=new BinaryReader(new MemoryStream(state,false));
            var io=new MatchStream(input);
            Header(io,null,scale,out _,out _);
            Setup(io,null,out _,out _,out _);
            return checked((int)input.BaseStream.Position+RidgeMap.Fields*sizeof(int)+sizeof(ulong));
        }
    }

    public static partial class DuelChecks
    {
        // These public layers are regenerated. Matching save bytes alone
        // cannot detect a missing turn, shifted shore or displaced deposit.
        private static void CheckSurveyRestore(RidgeMap original, RidgeMap restored)
        {
            var hints=original.TravelApproaches.ToArray();
            var roads=hints.Where(r=>!r.Natural).ToArray();
            Require(original.SurveyStamp==restored.SurveyStamp && hints.SequenceEqual(restored.TravelApproaches.ToArray()) &&
                (original.NorthOutletHalf,original.SouthOutletHalf)==(restored.NorthOutletHalf,restored.SouthOutletHalf) &&
                original.Homelands.SequenceEqual(restored.Homelands) &&
                original.PairedDrawCount==restored.PairedDrawCount &&
                Enumerable.Range(0,original.PairedDrawCount).All(i=>original.PairedHomes(i)==restored.PairedHomes(i)) &&
                original.Spans.ToArray().SequenceEqual(restored.Spans.ToArray()) &&
                (original.PublicCount,original.OpenMask,original.BuiltMask,original.CableMask)==
                    (restored.PublicCount,restored.OpenMask,restored.BuiltMask,restored.CableMask) &&
                Enumerable.Range(0,original.SpanCount).All(i=>
                    original.BridgeAnchor(i,0)==restored.BridgeAnchor(i,0) &&
                    original.BridgeAnchor(i,1)==restored.BridgeAnchor(i,1)) &&
                original.TidalSpans.ToArray().SequenceEqual(restored.TidalSpans.ToArray()) &&
                roads.SequenceEqual(original.CrossingApproaches.ToArray()) &&
                roads.SequenceEqual(restored.CrossingApproaches.ToArray()) &&
                original.Coast.Cuts.ToArray().SequenceEqual(restored.Coast.Cuts.ToArray()) &&
                original.Coast.Fans.SequenceEqual(restored.Coast.Fans) &&
                original.SiteTotal==restored.SiteTotal &&
                original.HighlandForest().SequenceEqual(restored.HighlandForest()) &&
                Enumerable.Range(0,original.SiteTotal).All(i=>original.Site(i)==restored.Site(i)),
                $"Restored crossing, tidal span, shore, forest or resource geometry changed on {original.Code}");
        }

        // The archive grows at 64-slot boundaries, independently of the
        // seat packet. Exercise the production codec at the representable
        // limit without manufacturing a larger match or extra terrain.
        private static void CheckPassageWords()
        {
            static byte[] Write(int slots,PassageSet value)
            {
                using var stream=new MemoryStream();
                using var writer=new BinaryWriter(stream);
                Require(new MatchStream(writer).Passages(slots,value)==value,"Writer changed a crossing set");
                return stream.ToArray();
            }
            static PassageSet Read(int slots,byte[] bytes)
            {
                using var reader=new BinaryReader(new MemoryStream(bytes,false));
                var value=new MatchStream(reader).Passages(slots);
                Require(reader.BaseStream.Position==bytes.Length,"Crossing word count disagrees with the survey");
                return value;
            }
            static void CheckEncoding(int count,PassageSet set,byte[] expected)
            {
                var encoded=Write(count,set);
                Require(encoded.SequenceEqual(expected) && Read(count,expected)==set,
                    $"Lost or aliased crossing in a {count}-slot survey");
                if(count>0)
                    RejectRecording(()=>Read(count,encoded[..^1]),"truncated crossing set");
                if(count%64==0) return;
                expected[count/8]|=(byte)(1<<(count%8));
                RejectRecording(()=>Read(count,expected),"crossing padding bit");
            }

            foreach(int count in new[]{0,1,31,32,33,63,64,65,127,128,129,191,192,193,255,256,257})
            {
                var expected=new byte[((count+63)/64)*sizeof(ulong)];
                PassageSet set=default;
                for(int id=0;id<count;id++)
                    if(id==count-1 || id%11==3)
                    {
                        expected[id/8]|=(byte)(1<<(id%8));
                        set=set.With(id);
                    }
                var order=new List<int>();
                foreach(int id in set) order.Add(id);
                var wanted=Enumerable.Range(0,count).Where(id=>id==count-1 || id%11==3).ToArray();
                var all=PassageSet.Prefix(count);
                Require(order.SequenceEqual(wanted) && set.Count==wanted.Length &&
                    all.Count==count && !all.Contains(-1) && !all.Contains(count) &&
                    set.IsSubsetOf(all) && set.Fits(count) && all.Except(set).Count==count-wanted.Length,
                    $"Crossing enumeration or prefix disagrees with {count} surveyed slots");
                foreach(int id in new[]{0,31,32,63,64,127,128,191,192,254,255,256})
                {
                    if(id>=count) continue;
                    var one=PassageSet.Only(id);
                    var without=all.Without(id);
                    Require(one.Contains(id) && one.Count==1 && !without.Contains(id) &&
                        without.Count==count-1 && without.With(id)==all && !one.Overlaps(without),
                        $"Crossing {id} changed its neighbour on a {count}-slot survey");
                }
                var wider=set.With(count);
                Require(!wider.Fits(count) && wider.Fits(count+1) && !set.Contains(count) &&
                    wider.Without(count)==set,"Crossing edit mutated a prior survey or escaped its width");
                RejectRecording(()=>Write(count,wider),"crossing beyond a narrow survey");
                CheckEncoding(count,set,expected);
            }

            // Exercise the geometry limit through a sparse mask and the codec,
            // without constructing a dense prefix or an oversized world.
            const int maximum=RidgeMap.MaxPassages,last=maximum-1;
            var final=PassageSet.Only(last);
            var expectedMaximum=new byte[((maximum+63)/64)*sizeof(ulong)];
            expectedMaximum[last/8]=(byte)(1<<(last%8));
            Require(final.Count==1 && final.Contains(last) && !final.Contains(maximum) &&
                !final.Fits(last) && final.Without(last).IsEmpty,"Invalid last surveyed crossing");
            RejectRecording(()=>Write(last,final),"last crossing beyond a shorter survey");
            CheckEncoding(maximum,final,expectedMaximum);
            RejectRecording(()=>Write(maximum+1,default),"oversized crossing count");
            var oversized=new byte[((maximum+64)/64)*sizeof(ulong)];
            RejectRecording(()=>Read(maximum+1,oversized),"oversized saved survey");
        }

        // Exercise the same layer reader as save, seek and checkpoint restore.
        // An unrelated clearing forces validation without an explicit deck array.
        internal static void CheckCrossingHistory(Duel live)
        {
            var host=live.CheckpointTerrain;
            var field=host.ForDeployment();
            ulong cleared=Enumerable.Range(0,RidgeFeature.Limit).Where(RidgeFeature.IsGrove)
                .Select(id=>RidgeFeature.CrownBit(field,id)).FirstOrDefault(bit=>bit!=0);
            var open=field.OpenMask;
            if(field.PublicCount>0) open=open.Without(field.PublicCount-1);
            var changed=field.WithPassages(open).WithClearings(cleared);
            using var buffer=new MemoryStream();
            using var output=new BinaryWriter(buffer);
            var writer=new RidgeMap.Layers(new MatchStream(output),host,live.Scale,live.Participants);
            int layer=checked((int)buffer.Position);
            writer.Transfer(changed);
            output.Flush();
            byte[] data=buffer.ToArray();
            RidgeMap Read(byte[] bytes)
            {
                using var input=new BinaryReader(new MemoryStream(bytes,false));
                var reader=new RidgeMap.Layers(new MatchStream(input),null,live.Scale,live.Participants,host);
                var value=reader.Transfer(null);
                Require(value!=null && input.BaseStream.Position==bytes.Length,"Incomplete crossing layer");
                return value!;
            }
            var restored=Read(data);
            Require(changed.SameDeposits(restored) && changed.ClearedMask==restored.ClearedMask &&
                changed.OpenMask==restored.OpenMask && changed.BuiltMask==restored.BuiltMask &&
                changed.CableMask==restored.CableMask &&
                changed.TidalSpans.ToArray().SequenceEqual(restored.TidalSpans.ToArray()) &&
                Enumerable.Range(0,changed.SpanCount).All(i=>
                    changed.BridgeAnchor(i,0)==restored.BridgeAnchor(i,0) &&
                    changed.BridgeAnchor(i,1)==restored.BridgeAnchor(i,1)),
                $"Bridge ends, public breach or private terrain changed on {host.Code}");
            // Layer presence and reference precede the three masks.
            int start=layer+sizeof(byte)+sizeof(int);
            int words=(field.SpanCount+63)/64;
            void Reject(int slot,int id,PassageSet before,string reason)
            {
                var bytes=(byte[])data.Clone();
                int index=id/64;
                var word=bytes.AsSpan(start+(slot*words+index)*sizeof(ulong),sizeof(ulong));
                ulong prior=BinaryPrimitives.ReadUInt64LittleEndian(word);
                Require(index<words && prior==before.Word(index),$"Wrong mask in crossing control {reason}");
                BinaryPrimitives.WriteUInt64LittleEndian(word,prior^(1UL<<(id%64)));
                RejectRecording(()=>Read(bytes),reason);
            }
            if(field.SpanCount%64!=0)
                Reject(1,field.SpanCount,field.BuiltMask,"unsurveyed crossing");
            if(field.PublicCount>0)
            {
                int id=field.PublicCount-1;
                Reject(1,id,field.BuiltMask,"missing public footings at breach");
                Reject(2,id,field.CableMask,"public crossing with cable");
            }
            if(field.FieldCount>0) Reject(0,field.SpanCount-1,open,"unbuilt field crossing open");
        }

        // A public crossing may meet two naturally usable banks without
        // needing an engineered approach or a supplementary viaduct.
        private const string CoastApproachWitness="698B5489ADBE590815DA69E294CA2BD66F1C9F5DAEB18E234BE3C4286429F23F";

        private static void ApproachReplay()
        {
            var mainland=ReplayApproaches(-1241888511,"B7AC4086B124805087768205ACC69D6B245AFD99E25A360AF38EF6DA7651C93F");
            var shelf=ReplayApproaches(RidgeMap.ShelfVariants-1,WideSurveyWitness);
            var coast=ReplayApproaches(68231,CoastApproachWitness);
            var controls=new[]{mainland,shelf,coast};
            Require(controls.Any(HasNaturalGround),
                "No two-way dry approaches at both ends of an installed crossing");
            bool wheel=false;
            foreach(var survey in controls)
            {
                var field=survey.ForDeployment();
                if(!field.TidalSpans.IsEmpty) ApproachCover(field);
                if(!wheel) wheel=field.TidalSpans.ToArray().Any(deck=>CheckTidalWheel(field,deck));
            }
            Require(wheel,"Replay controls lost the wet tidal wheel-width regression");
        }

        private static RidgeMap ReplayApproaches(int seed,string expected)
        {
            var config=RidgeConfig.Standard;
            Require(RidgeMap.TryRollBoard(seed,false,config.CoverCount,null,out var survey) &&
                survey.SourceSeed==(seed&int.MaxValue),$"Changed replay draw {seed}");
            if(survey.SourceSeed is 905595137 or 68231)
                Require(DuelView.AdmittedLandscape(survey,seed&int.MaxValue),
                    $"Wide Watch landscape drifted from the admitted survey for draw {seed}");
            Require(survey.CrossingApproaches.ToArray().SequenceEqual(
                    survey.TravelApproaches.ToArray().Where(r=>!r.Natural)),
                $"Lost an engineered approach for draw {seed}");
            CheckTidalSpans(survey);
            string witness=SurveyWitness(survey);
            Require(witness==expected,
                $"Crossing survey changed for v{RidgeMap.Version} {survey.Code}: {witness}");
            var live=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,config,survey:survey);
            CheckCrossingHistory(live);
            using var journal=Scenario.Record(live,1,1,watch:true);
            live.WatchTick();
            var match=RecordedMatch.Decode(journal.Capture().Encode());
            var reader=match.Open(live.Tick);
            var rebuilt=reader.Game.CheckpointSurvey;
            Require(!ReferenceEquals(rebuilt,live.CheckpointSurvey),"Cold replay shared live survey");
            CheckSurveyRestore(survey,rebuilt);
            reader.Seek(match.StartTick,0);
            reader.Seek(live.Tick);
            Require(ReferenceEquals(rebuilt,reader.Game.CheckpointSurvey) &&
                reader.Game.SaveState().SequenceEqual(live.SaveState()),"Rewind changed the crossing survey or state");
            CheckSurveyRestore(survey,reader.Game.CheckpointSurvey);
            return survey;
        }

        // Pin the realized geology when comparing a different scale or
        // testing authored yields. A public seed is not a match identity.
        private static RidgeMap FixtureDeposits(RidgeMap source,RidgeMap target,ushort[]? yields=null)
        {
            var ids=Enumerable.Range(0,source.SiteTotal);
            var rows=ids.Select(id=>(id,source.Site(id).X,source.Site(id).Y)).ToArray();
            return target.WithDeposits(rows,true,yields ?? ids.Select(source.DepositYield).ToArray());
        }

        // The largest asymmetric production survey reaches the second
        // resource word. Supply the full extra row so rejection cannot
        // succeed merely because the stream runs out of bytes.
        private static void PrivateDepositLimit()
        {
            var owners=Enumerable.Range(0,RidgeCapacity.Participants).Select(i=>
                new RidgeParticipant(i,i,Side.Custodians,RidgeController.Human)).ToArray();
            var roster=new RidgeRoster(owners);
            var source=RidgeMap.Reference.WithCapacity(RidgeMap.MaxHomelands).ForRoster(roster).WithPrivateDeposits();
            Require(source.SiteTotal==RidgeLayout.MaxSites,"Missing largest private survey");
            using var data=new MemoryStream();
            using var output=new BinaryWriter(data);
            _=new RidgeMap.Layers(new MatchStream(output),source,source.Scale,roster);
            output.Flush();
            data.Position=0;
            using var input=new BinaryReader(data);
            var restored=new RidgeMap.Layers(new MatchStream(input),null,source.Scale,roster).Survey;
            int last=source.SiteTotal-1;
            Require(data.Position==data.Length && source.SameDeposits(restored) &&
                restored.Site(last)==source.Site(last) && restored.DepositYield(last)==source.DepositYield(last),
                "Final private deposit changed in the checkpoint");
            output.Write(last+1);
            output.Write(source.Site(last).X);
            output.Write(source.Site(last).Y);
            output.Write((int)source.DepositYield(last));
            data.Position=RidgeMap.Fields*sizeof(int)+sizeof(ulong)+sizeof(int);
            output.Write(source.SiteTotal+1);
            output.Flush();
            data.Position=0;
            RejectRecording(()=>new RidgeMap.Layers.Origin(new MatchStream(input)),
                "one extra complete private deposit");
        }

        internal static void PrivateDepositHistory()
        {
            PrivateDepositLimit();
            var ground=RidgeMap.Reference;
            Duel Open(RidgeMap map)=>new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:map);
            var live=Open(ground);
            var host=live.CheckpointTerrain;
            var ids=Enumerable.Range(0,host.SiteTotal);
            var held=live.View(0);
            var knowledge=live.CaptureKnowledge();
            var opening=live.SaveState();
            // Independent simulation controls must receive the realized
            // deposit field. The public seed alone leaves this draw open.
            var paired=Open(host.DepositGround());
            Require(paired.StartDraw==live.StartDraw && paired.CheckpointTerrain.SameDeposits(host) &&
                paired.SaveState().SequenceEqual(opening), "Reusing private terrain changed the opening");
            var loaded=Duel.RestoreState(opening);
            Require(!ReferenceEquals(live.CheckpointSurvey,loaded.CheckpointSurvey),
                "Cold state restore shared the live survey");
            CheckSurveyRestore(live.CheckpointSurvey,loaded.CheckpointSurvey);
            CheckCrossingHistory(loaded);
            int header=Duel.DepositHeader(opening,live.Scale);
            int count=header+sizeof(int), first=count+sizeof(int);
            Require(BinaryPrimitives.ReadInt32LittleEndian(opening.AsSpan(header))==RidgeMap.DepositVersion &&
                BinaryPrimitives.ReadInt32LittleEndian(opening.AsSpan(count))==host.SiteTotal &&
                BinaryPrimitives.ReadInt32LittleEndian(opening.AsSpan(first+sizeof(int)))==host.Site(0).X,
                "Missing private deposit input at the recorded survey boundary");
            foreach(var (at,invalid) in new[]{(header,RidgeMap.DepositVersion-1),(count,0),
                (count,RidgeLayout.MaxSites+1),(first,1),(first+sizeof(int),int.MaxValue),
                (first+3*sizeof(int),ushort.MaxValue+1)})
            {
                var malformed=opening.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(malformed.AsSpan(at),invalid);
                RejectRecording(()=>Duel.CheckpointFormat(malformed,live.Scale),"malformed private deposit header");
                RejectRecording(()=>Duel.RestoreState(malformed,live.Scale),"malformed private deposit restore");
            }
            int pair=checked(first+host.SiteTotal*4*sizeof(int));
            Require(BinaryPrimitives.ReadInt32LittleEndian(opening.AsSpan(pair))==live.StartDraw,
                "Missing assigned opening in private terrain origin");
            foreach(int invalid in new[]{-1,host.PairedDrawCount})
            {
                var outside=opening.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(outside.AsSpan(pair),invalid);
                RejectRecording(()=>Duel.RestoreState(outside,live.Scale),"unoffered paired opening");
            }
            Require(host.PairedDrawCount>1,"Missing alternate opening control");
            var switched=opening.ToArray();
            int otherPair=(live.StartDraw+1)%host.PairedDrawCount;
            BinaryPrimitives.WriteInt32LittleEndian(switched.AsSpan(pair),otherPair);
            Duel.CheckpointIdentity pairIdentity=default;
            Duel.InspectCheckpoint(opening,live.Scale,null,ref pairIdentity);
            RejectRecording(()=>Duel.InspectCheckpoint(switched,live.Scale,null,ref pairIdentity),
                "different legal pair at a later checkpoint");
            RejectRecording(()=>Duel.RestoreState(switched,live.Scale),
                "changed assignment with original occupied pads");
            var checkpoint=live.CaptureCheckpoint();
            var restored=checkpoint.Restore();
            var sibling=checkpoint.Restore();
            Require(ReferenceEquals(live.CheckpointSurvey,restored.CheckpointSurvey) &&
                ReferenceEquals(restored.CheckpointSurvey,sibling.CheckpointSurvey) &&
                !ReferenceEquals(restored.CheckpointTerrain,sibling.CheckpointTerrain) &&
                opening.SequenceEqual(sibling.SaveState()),
                "Checkpoint lost the shared survey or reused an occupied layer");
            var wrongTerrain=RidgeMap.Generate(68231,compact:true).WithPrivateDeposits();
            Require(!host.SameSurvey(wrongTerrain),"Wrong checkpoint terrain control matched the source");
            var mark=new MatchMark(live.Tick,0,MatchRecording.Fingerprint(opening),opening);
            try
            {
                Duel.RestoreState(mark,live.Scale,wrongTerrain);
                throw new InvalidOperationException("A different survey entered the warm checkpoint reader");
            }
            catch(InvalidDataException error) when(error.Message=="Deployment survey changed during replay.") { }
            void Same(Duel game)
            {
                var map=game.CheckpointTerrain;
                Require(game.StartDraw==live.StartDraw && map.HasPrivateDeposits && !map.Survey.HasPrivateDeposits &&
                    ids.All(id=>map.Site(id)==host.Site(id) && map.DepositYield(id)==host.DepositYield(id)),
                    "Restore regenerated a hidden position or yield");
            }
            Same(restored);
            restored.RestoreKnowledge(knowledge);
            Require(opening.SequenceEqual(restored.SaveState()) && live.SameFixture(restored),
                "Restored private checkpoint drifted");
            var heldPacket=SeatPacket(restored.View(0));
            Require(sibling.Apply(0,Ready) && sibling.Apply(1,Ready),"Independent checkpoint fork could not deploy");
            var siblingView=sibling.View(0);
            int homeNode=RidgeLayout.HomeNode(siblingView.HomePad);
            Require(siblingView.Units.Any(worker=>worker.Seat==0 && worker.Kind==Hull.Worker &&
                sibling.Apply(0,new Directive(Maneuver.Gather,worker.Id,homeNode))),
                "Independent checkpoint fork could not order a legal mining approach");
            sibling.Step();
            Require(sibling.Tick==live.Tick+1 && !opening.SequenceEqual(sibling.SaveState()) &&
                opening.SequenceEqual(restored.SaveState()) && opening.SequenceEqual(live.SaveState()) &&
                heldPacket.SequenceEqual(SeatPacket(restored.View(0))),
                "A live checkpoint fork changed its source or sibling observations");
            // Founding a match is an argument check on the survey supplied to
            // deployment. A failure later in the simulation is not this refusal.
            void RejectSeatMap(RidgeMap report)
            {
                Require(!report.HasPrivateDeposits && !report.DepositProposal,
                    "Expected a disclosed player map at the founding boundary");
                try { Open(report); }
                catch(ArgumentException error) when(error.ParamName=="map") { return; }
                throw new InvalidOperationException("A player report founded a match.");
            }
            RejectSeatMap(held.Layout);
            RejectSeatMap(host.WithDisclosedDeposits(default));
            var codes=ids.Select(host.DepositYield).ToArray();
            Require(codes.All(y=>y!=0),"Missing private yield code");
            var moved=FixtureDeposits(ground.WithPrivateDeposits(),ground,codes);
            Require(ids.Any(id=>moved.Site(id)!=host.Site(id)), "Public draw reconstructed the host locations");
            Array.Clear(codes,0,codes.Length); // Deliberately authored, unmodified amounts.
            var changed=FixtureDeposits(host,ground,codes);
            var authored=Open(changed);
            var owned=authored.CaptureCheckpoint().Restore();
            Require(owned.CheckpointTerrain.DepositYield(codes.Length-1)==0 &&
                owned.SaveState().SequenceEqual(authored.SaveState()),"Authored yield changed during restore");
            // Pick two starter fields from one actual yield pool. The old
            // amounts cannot survive an otherwise valid change to the draw.
            var stale=authored.SaveState();
            var pool=ids.Where(id=>host.DepositClass(id).Type==0 && host.Active(authored.Config,id))
                .GroupBy(id=>(host.DepositClass(id).Seat,host.Deposit(authored.Config,id,authored.SeatCount)))
                .First(g=>g.Count()>=2).Take(2).ToArray();
            void ChangeCode(int id,int value)=>
                BinaryPrimitives.WriteInt32LittleEndian(stale.AsSpan(first+(4*id+3)*sizeof(int)),value);
            ChangeCode(pool[0],1);
            ChangeCode(pool[1],ushort.MaxValue);
            RejectRecording(()=>Duel.RestoreState(stale,live.Scale),"private yield with stale amounts");
            Scenario.ObserveDirectOutcome("SURVEY_STORAGE","PrivateDepositHistory/occupied-sibling",
                new { Board=host.Code,Draw=live.StartDraw,OriginalTick=live.Tick,SiblingTick=sibling.Tick,
                    Sites=host.SiteTotal });
            Duel.CheckpointIdentity identity=default;
            Duel.InspectCheckpoint(opening,live.Scale,null,ref identity);
            using var journal=live.Record(1,1,watch:true);
            live.WatchTick();
            live.WatchTick();
            var match=RecordedMatch.Decode(journal.Capture().Encode());
            match.Verify();
            var cursor=match.Open(match.EndTick);
            Same(cursor.Game);
            var terrain=cursor.Game.CheckpointSurvey;
            cursor.Seek(match.StartTick,0);
            Same(cursor.Game);
            cursor.Seek(match.EndTick);
            Require(ReferenceEquals(terrain,cursor.Game.CheckpointSurvey) &&
                cursor.Game.SaveState().SequenceEqual(live.SaveState()),"Private replay cursor lost its origin");
            foreach(var other in new[]{Open(moved),authored})
            {
                var state=other.SaveState();
                Require(other.CheckpointSurvey.SameSurvey(ground) && !restored.SameFixture(other),
                    "A different deposit realization survived fixture comparison");
                RejectRecording(()=>Duel.InspectCheckpoint(state,other.Scale,null,ref identity),
                    "private deposits changed in skipped checkpoint");
                RejectRecording(()=>Duel.RestoreCheckpoint(match.Timeline,0,other.CheckpointTerrain),
                    "private deposits changed at warm seek");
                RejectAuthority(()=>other.RestoreKnowledge(knowledge),"mismatched knowledge snapshot");
                Require(state.SequenceEqual(other.SaveState()),"Rejected history changed active play");
            }
            Require(!held.Layout.HasPrivateDeposits && !held.Layout.Survey.HasPrivateDeposits,
                "Held seat received private deposits after replay");
            Scenario.ObserveDirectOutcome("SURVEY_STORAGE","PrivateDepositHistory/watch-recorded-seek",
                new { Start=match.StartTick,End=match.EndTick,Applied=match.InputCount,RestoredTick=cursor.Game.Tick });
            var folder=Directory.CreateTempSubdirectory("crossing-private-save-");
            try
            {
                string path=PhysicalFolder(folder);
                var solo=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,survey:host);
                using var save=solo.Record(1,1,watch:true);
                Require(solo.Apply(0,Ready) && solo.Apply(1,Ready),"Private Solo save deployment");
                solo.Step();
                var row=new MatchLibrary(path).Store("Private geology",save.Capture());
                var reopened=new MatchLibrary(path).Read(row.Id);
                reopened.Verify();
                var resumed=reopened.Fork(solo.Tick);
                Same(resumed);
                var resumedView=resumed.View(0);
                var packet=SeatPacket(resumedView);
                CheckShortCrossingReport(resumedView,packet);
                Require(resumed.SaveState().SequenceEqual(solo.SaveState()) &&
                    packet.SequenceEqual(SeatPacket(solo.View(0))),
                    "Stored match changed private host or Solo seat");
                Scenario.ObserveDirectOutcome("SURVEY_STORAGE","PrivateDepositHistory/solo-library-restore",
                    new { resumed.Solo,resumed.Tick,resumedView.Seat,Draw=resumed.StartDraw });
            }
            finally { folder.Delete(true); }
            var roster=MatchFixtures.Create(3);
            var after=roster.CaptureCheckpoint().Restore();
            Require(after.Deployment!.Map.SameDeposits(roster.Deployment!.Map) &&
                after.SaveState().SequenceEqual(roster.SaveState()),"Host deployment regenerated private deposits");
            Console.WriteLine("PASS private deposits, authored yields, held seat, Solo save, paired and roster recovery, seek and mismatch refusal");
        }

        // Locate the real opening span table independently of unrelated
        // packet sections. A one-byte short table must fail before row zero.
        private static void CheckShortCrossingReport(DuelView view,byte[] packet)
        {
            using var table=new MemoryStream();
            using(var writer=new BinaryWriter(table,System.Text.Encoding.UTF8,true))
            {
                for(int id=0;id<view.Passages.Length;id++)
                {
                    var p=view.Passages[id];
                    Require(p.Builder==0,"Opening crossing control already under construction");
                    writer.Write(view.Layout.SpanNearY(id)); writer.Write(view.Layout.SpanFarY(id));
                    writer.Write(p.Built); writer.Write(p.Cable); writer.Write(p.Seen); writer.Write(p.Open);
                    writer.Write(p.Health); writer.Write(p.Warning); writer.Write(p.LastSeen); writer.Write(p.Builder);
                }
            }
            var bytes=table.ToArray();
            int start=packet.AsSpan().IndexOf(bytes);
            Require(start>0 && bytes.Length>0 && start==packet.AsSpan().LastIndexOf(bytes),
                "Could not identify the complete opening crossing table");
            using var input=new MemoryStream(packet,0,start+bytes.Length-1,false);
            using var reader=new BinaryReader(input);
            Require(reader.ReadByte()==DuelWire.Playing,"Wrong seat report");
            try { DuelWire.ReadView(reader,scale:view.Layout.Scale,preparedSurvey:view.Layout.Survey); }
            catch(InvalidDataException) when(input.Position==start) { return; }
            throw new InvalidOperationException("Truncated crossing table entered the row decoder");
        }

        internal static void SurveyStorageChecks()
        {
            CheckPassageWords();
            NetworkChecks.CrossingOperationBounds();
            PrivateDepositHistory();
        }

        internal sealed record MatchStateContinuationPoint(int Target,int Tick,int Applied,int End,int EndApplied);
        internal sealed record MatchStateContinuationInputs(string Mode,int Tick,int Commands,int? Seed,ulong Survey,
            int Draw,MatchStateContinuationPoint[] Points);

        private static (string Label,int Seed,bool Compact,bool Solo,bool Watch,Side West,int Draw,int Last)
            MatchStateContinuationSpec(string mode) => mode switch
        {
            "watch" => ("Watch",68231,false,false,true,Side.FarShore,5,4100),
            "solo" => ("Solo",68231,false,true,false,Side.Custodians,7,5200),
            "compact" => ("Compact",68231,true,false,false,Side.FarShore,0,1000),
            "held-out" => ("Held-out survey",615,false,false,false,Side.Custodians,0,1000),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        private const int MatchStateContinuationTicks=63;

        private static int[] MatchStateTargets(int last) => new[]{0,1,31,301,911,last};

        private static void MoveMatchState(Duel game,bool watch)
        {
            if(watch) game.WatchTick();
            else { game.Think(0); game.Think(1); game.Step(); }
        }

        internal static (Duel Game,MatchStateContinuationInputs Inputs) AuthorMatchStateContinuation(string mode)
        {
            var spec=MatchStateContinuationSpec(mode);
            RidgeMap survey;
            if(spec.Watch || spec.Solo)
            {
                Require(RidgeMap.TryRollBoard(spec.Seed,false,RidgeConfig.Standard.CoverCount,null,out survey) &&
                    survey.SourceSeed==spec.Seed,"Changed played checkpoint survey");
            }
            else survey=RidgeMap.Generate(spec.Seed,spec.Compact);
            var game=new Duel(Arena.Ridge,spec.West,RidgeSeats.OtherFaction(spec.West),RidgeConfig.Standard,
                spec.Solo,Scenario.Situation.Proposals(survey),spec.Draw);
            if(spec.Watch) game.OpenAudience();
            var record=Scenario.Record(game);
            var points=new List<MatchStateContinuationPoint>();
            foreach(int target in MatchStateTargets(spec.Last))
            {
                while(game.Tick<target && game.Winner<0) MoveMatchState(game,spec.Watch);
                int tick=game.Tick,applied=record.InputCount;
                for(int n=0;n<MatchStateContinuationTicks && game.Winner<0;n++)
                    MoveMatchState(game,spec.Watch);
                points.Add(new MatchStateContinuationPoint(target,tick,applied,game.Tick,record.InputCount));
            }
            return (game,new MatchStateContinuationInputs(mode,game.Tick,record.InputCount,game.SourceSeed,
                game.CheckpointSurvey.SurveyStamp,game.StartDraw,points.ToArray()));
        }

        internal static bool AtMatchStateContinuationCut(Duel game,MatchStateContinuationInputs inputs,string mode)
        {
            var spec=MatchStateContinuationSpec(mode);
            return inputs.Mode==mode && game.Tick==inputs.Tick && inputs.Seed==spec.Seed &&
                game.SourceSeed==inputs.Seed && game.CheckpointSurvey.SurveyStamp==inputs.Survey &&
                game.CheckpointSurvey.MatchesDraw(spec.Seed,spec.Compact,RidgeConfig.Standard.CoverCount) &&
                game.StartDraw==inputs.Draw && game.Map==Arena.Ridge && !game.StagedSource &&
                game.Solo==spec.Solo && game.CanWatch==spec.Watch && game.Config.Equals(RidgeConfig.Standard) &&
                game.Participants.SameAs(RidgeRoster.Pair(spec.West,RidgeSeats.OtherFaction(spec.West),spec.Solo)) &&
                inputs.Points is {Length:6} &&
                inputs.Points.Select(p=>p.Target).SequenceEqual(MatchStateTargets(spec.Last)) &&
                inputs.Points[0] is {Tick:0,Applied:0} &&
                (inputs.Points[^1].End,inputs.Points[^1].EndApplied)==(inputs.Tick,inputs.Commands);
        }

        internal static void VerifyMatchStateContinuationHistory(Duel game,RecordedMatch cut)
        {
            Require(!cut.Staged && cut.StartTick==0 && cut.EndTick==game.Tick && cut.Seed==game.SourceSeed &&
                cut.Inputs.All(i=>i.Origin is InputOrigin.Controller or InputOrigin.Decision or InputOrigin.IdleStep),
                "Played checkpoint archive lost its original controller-driven chronology");
            for(int seat=0;seat<game.SeatCount;seat++)
                Require(cut.Inputs.Any(i=>i.Seat==seat && i.Tick>0 && i.Accepted && i.Origin==InputOrigin.Controller) &&
                    cut.Inputs.Any(i=>i.Seat==seat && i.Tick>0 && i.Accepted && i.Origin==InputOrigin.Decision),
                    $"Played checkpoint archive lost live controller progression for seat {seat}");
        }

        private static void MatchStateContinuations(string mode)
        {
            string id="match-state-"+mode;
            var (game,inputs)=Scenario.Situation.Load<MatchStateContinuationInputs>(id,startGameplay:false);
            var spec=MatchStateContinuationSpec(mode);
            if(spec.Watch || spec.Solo)
                Require(SurveyWitness(game.CheckpointSurvey)==CoastApproachWitness,
                    "Played checkpoint changed the independently verified coast survey");
            var ground=game.CheckpointTerrain.DepositGround();
            using var journal=game.Recording!;
            var (history,reader)=Scenario.ReplayExport(game,journal,ground);
            using(Scenario.TimingVerification())
                reader.Seek(0,0);

            RidgeMap? publicSurvey=null;
            byte[] CheckpointObservation(DuelView view)
            {
                // Solo's rival has an authorized local report, but no
                // human network channel. Keep the actual reader for human seats.
                if(view.Solo && view.Seat!=0) return ObservationBytes(view);
                var bytes=SeatPacket(view,out var decoded,preparedSurvey:publicSurvey);
                var geometry=decoded.Layout.Survey;
                Require(!ReferenceEquals(geometry,view.Layout.Survey) && geometry.DepositProposal &&
                    !geometry.HasPrivateDeposits && (publicSurvey==null || ReferenceEquals(geometry,publicSurvey)) &&
                    geometry.SameSurvey(view.Layout.Survey) && !ReferenceEquals(decoded.Layout,view.Layout) &&
                    !decoded.Layout.HasPrivateDeposits && decoded.Layout.SameDeposits(view.Layout),
                    "Independent checkpoint packet changed its public survey or reused occupied state");
                publicSurvey=geometry;
                return bytes;
            }

            int size=0,previousTick=0,previousApplied=0;
            foreach(var point in inputs.Points)
            {
                string branch=$"{id}-{point.Target}";
                Duel source,other;
                byte[] state;
                using(Scenario.TimingVerification())
                {
                    Require(point.Tick>=previousTick && point.Applied>=previousApplied &&
                        point.End-point.Tick is >=0 and <=MatchStateContinuationTicks &&
                        point.EndApplied>=point.Applied &&
                        point.Tick<=Math.Max(point.Target,previousTick),"Invalid checkpoint cursor sequence");
                    var start=history.Timeline.At(point.Tick,point.Applied);
                    var end=history.Timeline.At(point.End,point.EndApplied);
                    reader.Seek(start.Tick,start.Applied);
                    var live=reader.VerifiedGame;
                    Require(live.Tick==Math.Max(point.Target,previousTick) || live.Winner>=0,
                        "Played checkpoint archive skipped a scheduled live target");
                    var checkpoint=live.CaptureCheckpoint();
                    state=checkpoint.State.ToArray();
                    source=checkpoint.Restore();
                    source.RestoreKnowledge(live.CaptureKnowledge());
                    other=checkpoint.Restore();
                    CheckSurveyRestore(live.CheckpointSurvey,other.CheckpointSurvey);
                    Require(state.SequenceEqual(source.SaveState()) && state.SequenceEqual(other.SaveState()) &&
                        other.StagedSource==live.StagedSource && !ReferenceEquals(other,source),
                        $"Restore {spec.Label} tick {point.Tick}");
                    for(int seat=0;seat<live.SeatCount;seat++)
                        Require(CheckpointObservation(source.View(seat)).SequenceEqual(CheckpointObservation(live.View(seat))),
                            $"Source restore changed {spec.Label} seat {seat} knowledge at {point.Tick}");
                    reader.Advance(end.Tick,end.Applied);
                    previousTick=end.Tick;
                    previousApplied=end.Applied;
                }

                using var original=Scenario.Record(source,openingTerrain:ground);
                using var restored=Scenario.Record(other,openingTerrain:ground);
                Scenario.Situation.CompareBranch(id,source,branch+"-source");
                Scenario.Situation.CompareBranch(id,other,branch+"-restored");
                using(Scenario.TimedGameplay(other,branch+"-restored"))
                {
                    for(int n=0;n<MatchStateContinuationTicks && other.Winner<0;n++)
                    {
                        _=spec.Watch ? other.WatchReport(n%3-1) : other.View(n&1);
                        MoveMatchState(other,spec.Watch);
                    }
                }
                Require(state.SequenceEqual(source.SaveState()),"Restored graph mutated its source");
                using(Scenario.TimedGameplay(source,branch+"-source"))
                    while(source.Tick<other.Tick && source.Winner<0) MoveMatchState(source,spec.Watch);
                Require(source.Tick==point.End && source.SaveState().SequenceEqual(other.SaveState()) &&
                    source.SaveState().SequenceEqual(reader.VerifiedGame.SaveState()),
                    $"Continuation {spec.Label} tick {source.Tick}");
                Require(original.InputCount==point.EndApplied-point.Applied &&
                    restored.InputCount==original.InputCount,$"Continuation cursor {spec.Label} tick {source.Tick}");
                for(int i=0;i<original.InputCount;i++)
                {
                    var expected=history.Input(point.Applied+i);
                    Require(SameReceipt(original.Input(i),expected) && SameReceipt(restored.Input(i),expected),
                        $"Continuation attempt {i} changed {spec.Label} tick {source.Tick}");
                }
                size=Math.Max(size,state.Length);
            }
            Console.WriteLine($"PASS {spec.Label} {inputs.Points.Length} checkpoint continuations through {inputs.Tick}, peak {size} bytes");
        }

        internal static IEnumerable<Checks.Family> MatchStateFamilies()
        {
            const string scope="DuelChecks.MatchStateChecks.";
            yield return Checks.Family.Probe(()=>MatchStateContinuations("watch"),scope+"Watch");
            yield return Checks.Family.Probe(()=>MatchStateContinuations("solo"),scope+"Solo");
            yield return Checks.Family.Probe(()=>MatchStateContinuations("compact"),scope+"Compact");
            yield return Checks.Family.Probe(()=>MatchStateContinuations("held-out"),scope+"HeldOut");
            yield return Checks.Family.Probe(MatchStateIntegrity,scope+"Integrity");
        }

        private static void MatchStateIntegrity()
        {
            SurveyStorageChecks();
            ApproachReplay();

            Require((byte)Arena.Ridge == 2 && Enum.GetValues<Arena>().SequenceEqual(new[]{Arena.Ridge}),
                "Ridge archive identity changed");
            // Each malformed state changes one field of the same valid opening.
            var original = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians).SaveState();
            foreach (byte code in new byte[] { 0, 1, 3, byte.MaxValue })
            {
                try { _ = new Duel((Arena)code, Side.FarShore, Side.Custodians); throw new Exception("Invalid arena opened"); }
                catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "map") { }
                var state = original.ToArray();
                Duel.ReplaceArena(state, code);
                RejectRecording(()=>Duel.RestoreState(state), "invalid arena");
            }

            for (int version=0;version<Duel.StateFormat;++version)
            {
                var retired=original.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(retired.AsSpan(sizeof(int)),version);
                var retained=retired.ToArray();
                RejectRecording(()=>Duel.RestoreState(retired), $"retired checkpoint {version}");
                Require(retired.SequenceEqual(retained),"Rejected checkpoint changed");
            }
            foreach (var bytes in new[] {original[..^1], original.Concat(new byte[]{ 0 }).ToArray(), new byte[24]})
            {
                try { Duel.RestoreState(bytes); throw new Exception("Malformed checkpoint loaded"); }
                catch (InvalidDataException) { }
                catch (EndOfStreamException) { }
            }
            Console.WriteLine("PASS Checkpoint survey integrity, arena identity, retired formats and malformed state");
        }
    }
}
