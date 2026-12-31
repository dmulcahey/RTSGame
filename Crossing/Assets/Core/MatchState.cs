#nullable enable
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Crossing
{
    // The two high bits of a typed outcome carry the affected side(s).
    // Check the independent fields before packing. On read ValidPayload
    // binds both to the event phase. A launch is the widest row.
    internal static class BattleOutcomeCode
    {
        private const int Shift=6, Mask=(1<<Shift)-1;
        internal static byte Encode(in BattleEvent item)
        {
            MatchStream.Check((byte)item.Outcome<=Mask && (item.Brace & ~GuardBrace.Both)==0,
                "Invalid combat outcome flags.");
            return (byte)((byte)item.Outcome | ((int)item.Brace<<Shift));
        }

        internal static void Decode(byte code,ref BattleEvent item)
        {
            item.Outcome=(RidgeImpactOutcome)(code & Mask);
            item.Brace=(GuardBrace)(code>>Shift);
        }

        // A historical event can outlive either endpoint. Check the
        // immutable facts still known to this reader. A repair belongs to
        // the serviced seat and the local Full audience only.
        internal static bool BraceEndpoints(in BattleEvent item,int viewer,Hull? patient,int? seat,
            Hull? provider,int? owner)
        {
            if(patient.HasValue && patient!=Hull.Patrol) return false;
            if(!item.IsRepair) return true;
            return item.Source!=item.Target && (!provider.HasValue || RidgeCombatProfile.BraceService(provider.Value)) &&
                (!seat.HasValue || !owner.HasValue || seat==owner) &&
                (viewer<0 || (!seat.HasValue || seat==viewer) && (!owner.HasValue || owner==viewer));
        }
    }

    public sealed partial class Duel
    {
        // Changing the field contract and changing the simulation have separate
        // compatibility gates. Network reports are never a source of checkpoints.
        internal const int StateFormat = 10;
        public const int SimulationVersion = 11;

        // Physical dimensions, fitted bores and launch speed all affect the
        // simulation and must be checked before restoring any gameplay state.
        internal static int TransitProfile(MatchStream io, RidgeScaleSnapshot scale, int speed=0)
        {
            MatchStream.Check(TransitMounts(scale),"Missing Patrol mount geometry.");
            MatchStream.Check(io.Number(RidgeMountGeometry.AimRevision)==RidgeMountGeometry.AimRevision,
                "Incompatible Patrol aim revision.");
            foreach(char c in RidgeMountGeometry.Identity())
                MatchStream.Check(io.Byte((byte)c)==c,"Incompatible Patrol mount geometry.");
            speed=io.Number(speed);
            MatchStream.Check(GuardProjectileSpeed.Accepts(speed),"Invalid Guard projectile speed.");
            return speed;
        }

        // The original 64 MiB envelope already admitted 1,000 mobile queues.
        // This is a fixed accounting baseline, never a limit on current play.
        // Only checkpoints grow. Keep plans, AI records and knowledge bounded.
        private const int BlockMiB = 64;
        internal const int BlockLimit = BlockMiB * 1024 * 1024;
        internal const int IncludedQueues = 1_000;
        private const int ExtraQueues = RidgeCapacity.Walkers > IncludedQueues ? RidgeCapacity.Walkers - IncludedQueues : 0;
        internal const int ExtraOrders = checked(ExtraQueues * DirectiveCodec.QueueLimit);
        internal const int StateLimit = checked(BlockLimit + ExtraQueues * sizeof(int) + ExtraOrders * DirectiveCodec.Size);

        private static int Header(MatchStream io, Duel? source, RidgeScaleSnapshot scale, out Arena arena, out int speed)
        {
            MatchStream.Check(io.Number(0x31545352) == 0x31545352, "Unknown simulation checkpoint.");
            int version = io.Number(StateFormat);
            MatchStream.Check(version == StateFormat && io.Number(SimulationVersion) == SimulationVersion &&
                io.Number(RidgeConfig.Version) == RidgeConfig.Version &&
                io.Number(RidgeMap.Version) == RidgeMap.Version, "Incompatible simulation checkpoint.");
            io.Scale = scale;
            io.Physical(scale);
            speed=TransitProfile(io,scale,source?.GuardSpeedMmPerSecond??0);
            arena = source?.map ?? default;
            io.Field(ref arena);
            MatchStream.Check(arena == Arena.Ridge, "Invalid checkpoint arena.");
            return version;
        }

        // Check the envelope and opening rules before constructing a game.
        // Other marks can legally have different rules after a paused edit.
        internal static int CheckpointFormat(byte[] checkpoint, RidgeScaleSnapshot scale, RidgeConfig? expectedRules = null)
        {
            CheckpointIdentity opening=default;
            return InspectCheckpoint(checkpoint,scale,expectedRules,ref opening);
        }

        internal struct CheckpointIdentity
        {
            internal RidgeDeployment? Deployment;
            internal RidgeRoster? Roster;
            internal RidgeMap.Layers.Origin? Terrain;
            // A pair has no fixed deployment. Keep the decoded private layer,
            // never the caller's occupied map, when its survey is reused.
            internal RidgeMap? PairedTerrain;
            internal int Speed, PairedDraw;
        }

        // A seek may bypass all earlier marks. Bind every checkpoint and fixture
        // to the opening roster, grants, starts and survey before allowing a seek.
        internal static int InspectCheckpoint(byte[] checkpoint, RidgeScaleSnapshot scale, RidgeConfig? expectedRules,
            ref CheckpointIdentity opening)
        {
            using var input = new BinaryReader(new MemoryStream(checkpoint, false));
            return InspectCheckpoint(input,scale,expectedRules,ref opening);
        }

        internal static int InspectCheckpoint(BinaryReader input,RidgeScaleSnapshot scale,
            RidgeConfig? expectedRules,ref CheckpointIdentity opening,RidgeMap? openingTerrain=null)
        {
            var io = new MatchStream(input);
            int version = Header(io,null,scale,out _,out int speed);
            var rules = Setup(io, null, out var roster, out var starts, out _);
            MatchStream.Check(expectedRules == null || rules.Equals(expectedRules), "Incompatible opening rule digest.");
            var originalRoster = opening.Roster;
            if (originalRoster == null)
            {
                opening.Roster=roster;
                opening.Speed=speed;
                opening.Terrain=new RidgeMap.Layers.Origin(io,openingTerrain);
                if(roster.Paired)
                {
                    opening.PairedDraw=io.Number();
                    MatchStream.Check((uint)opening.PairedDraw<RidgeMap.MaxHomelands*(RidgeMap.MaxHomelands-1),
                        "Invalid paired opening index.");
                }
            }
            else
            {
                MatchStream.Check(opening.Speed==speed, "Projectile speed changed during replay.");
                MatchStream.Check(roster.SameAs(originalRoster), "Participant roster changed during replay.");
                opening.Terrain!.Check(io);
                if(roster.Paired) MatchStream.Check(io.Number()==opening.PairedDraw,
                    "Paired opening changed during replay.");
                if(starts!=null)
                {
                    var deployment=opening.Deployment!;
                    for(int seat=0;seat<roster.Count;++seat)
                        MatchStream.Check(starts[seat].Equals(deployment[seat]), "Deployment changed during replay.");
                }
            }
            // An explicit roster's clock and outcome can be checked before
            // compiling its opening terrain. A pair stores mutable home
            // layout before the clock.
            if(!roster.Paired) ClockState(io,null,roster);
            if(originalRoster==null && starts!=null)
                opening.Deployment=DeploymentFor(roster,opening.Terrain!.Restore(scale,openingTerrain),rules,starts);
            else if(originalRoster==null && openingTerrain!=null)
                opening.PairedTerrain=opening.Terrain!.Restore(scale,openingTerrain);
            return version;
        }

        // Local continuations need the same origin as journal restores.
        // Keep it outside the simulation bytes and their replay fingerprint.
        internal readonly struct RecordingCheckpoint
        {
            private readonly byte[] state;
            private readonly RidgeScaleSnapshot scale;
            private readonly RidgeMap terrain;
            private readonly bool staged;
            private readonly int? seed;
            internal ReadOnlySpan<byte> State => state;

            internal RecordingCheckpoint(Duel source)
            {
                staged=source.StagedSource;
                // An imported blueprint may have a seed annotation on its
                // active recorder without changing the blueprint itself.
                seed=source.Recording?.SourceSeed ?? source.SourceSeed;
                scale=source.Scale;
                state=source.SaveState();
                // Retain the survey and private deposit rows, without pinning
                // the occupied terrain, passage changes or wrecks.
                terrain=source.CheckpointTerrain.DepositGround();
            }

            internal Duel Restore() => state!=null ? RestoreState(state,scale,state.Length,staged,seed,terrain) :
                throw new InvalidOperationException("Missing recording checkpoint.");
        }

        internal RecordingCheckpoint CaptureCheckpoint() => new(this);

        internal RidgeMap CheckpointSurvey => layout.Survey;
        internal RidgeMap CheckpointTerrain => layout;

        internal static Duel RestoreState(MatchMark mark,RidgeScaleSnapshot scale,RidgeMap? survey=null)
        {
            using var input=mark.Open();
            return RestoreState(input,scale,mark.StateBytes,null,null,survey);
        }

        internal static Duel RestoreCheckpoint(MatchTimeline history,int at,RidgeMap? survey)
        {
            var mark=history.Marks[at];
            using var input=mark.Open();
            return RestoreState(input,history.Scale,mark.StateBytes,history.Staged,history.Seed,survey);
        }

        internal byte[] SaveState()
        {
            using var pages=new RecordedMatch.ArchiveBuffer(checkpoint:true);
            WriteState(pages);
            return pages.Own();
        }

        // Only MatchStream and DirectiveCodec write here. Keep their field
        // order, but encode straight into one private page instead of a
        // stream call per field. Never hand an unused tail to the sink.
        private sealed class CheckpointWriter : BinaryWriter
        {
            private readonly byte[] page;
            private int used;
            internal CheckpointWriter(Stream sink,byte[] page)
                : base(sink,System.Text.Encoding.UTF8,leaveOpen:true) => this.page=page;

            internal void Drain()
            {
                if(used==0) return;
                OutStream.Write(page,0,used);
                used=0;
            }

            private Span<byte> Take(int size)
            {
                if(used>RecordedMatch.ArchiveBuffer.PageSize-size) Drain();
                int start=used;
                used+=size;
                return page.AsSpan(start,size);
            }

            public override void Write(byte value) => Take(1)[0]=value;
            public override void Write(short value) => BinaryPrimitives.WriteInt16LittleEndian(Take(sizeof(short)),value);
            public override void Write(int value) => BinaryPrimitives.WriteInt32LittleEndian(Take(sizeof(int)),value);
            public override void Write(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Take(sizeof(ulong)),value);
            public override void Write(double value) =>
                BinaryPrimitives.WriteInt64LittleEndian(Take(sizeof(double)),BitConverter.DoubleToInt64Bits(value));
        }

        // The fingerprint covers the complete checkpoint, including Header.
        internal void WriteState(Stream destination)
        {
            RequireAuthority();
            WriteStateRows(destination);
        }

        private void WriteStateRows(Stream destination)
        {
            var page=ArrayPool<byte>.Shared.Rent(RecordedMatch.ArchiveBuffer.PageSize);
            try
            {
                using var writer=new CheckpointWriter(destination,page);
                Transfer(new MatchStream(writer),this,Scale);
                writer.Drain();
            }
            finally { ArrayPool<byte>.Shared.Return(page,clearArray:true); }
        }

        internal static void CheckStateSize(long bytes) =>
            MatchStream.Check(bytes >= 0 && bytes <= StateLimit, "Checkpoint too large.");

        internal static Duel RestoreState(byte[] checkpoint) => RestoreState(checkpoint, RidgeScale.Default);

        internal static Duel RestoreState(byte[] checkpoint, RidgeScaleSnapshot scale, RidgeMap? survey = null) =>
            RestoreState(checkpoint,scale,checkpoint.Length,null,null,survey);

        private static Duel RestoreState(byte[] checkpoint,RidgeScaleSnapshot scale,int length,bool? staged,int? seed,
            RidgeMap? survey=null)
        {
            CheckStateSize(checkpoint.Length);
            using var input = new BinaryReader(new MemoryStream(checkpoint,0,length,false));
            return RestoreState(input,scale,length,staged,seed,survey);
        }

        private static Duel RestoreState(BinaryReader input,RidgeScaleSnapshot scale,int length,bool? staged,int? seed,
            RidgeMap? survey)
        {
            var game = Transfer(new MatchStream(input), null, scale, survey);
            MatchStream.Check(input.BaseStream.Position == length, "Unexpected data after checkpoint.");
            game.stagedSource=staged;
            game.recordedSeed=seed;
            return game;
        }

        private static RidgeRoster RosterState(MatchStream io, Duel? source, out RidgeStart[]? starts)
        {
            int count = io.Count(source?.SeatCount ?? 0, RidgeCapacity.Participants);
            MatchStream.Check(count >= RidgeCapacity.PairedSeats, "Incomplete participant roster.");
            var rows = io.Reading ? new RidgeParticipant[count] : null;
            starts = io.Reading ? new RidgeStart[count] : null;
            try
            {
                for (int i = 0; i < count; ++i)
                {
                    var row = source?.Participants[i] ?? default;
                    int id = io.Number(row.Id), team = io.Number(row.Team);
                    var faction = row.Faction;
                    var controller = row.Controller;
                    io.Field(ref faction);
                    io.Field(ref controller);
                    int neutral = io.Number(row.Neutral), sight = io.Number(row.Sight), control = io.Number(row.Control);
                    var start = source?.Deployment![i] ?? default;
                    int pad = io.Number(start.Pad);
                    int x = io.Number(start.X), y = io.Number(start.Y), heading = io.Number(start.Heading);
                    if (io.Reading)
                    {
                        rows![i] = new RidgeParticipant(id, team, faction, controller, neutral, sight, control);
                        starts![i] = new RidgeStart(pad, x, y, heading);
                    }
                }
                return source?.Participants ?? new RidgeRoster(rows!);
            }
            catch (ArgumentException e) { throw new InvalidDataException("Invalid saved roster.", e); }
        }

        private static RidgeDeployment DeploymentFor(RidgeRoster roster, RidgeMap survey, RidgeConfig rules, RidgeStart[] starts)
        {
            try
            {
                var deployment=RidgeDeployment.Restore(roster,survey,rules,starts);
                // The journal verified this exact generated survey before
                // reading occupancy. A restore must never resize it.
                MatchStream.Check(deployment.Map.SameSurvey(survey) && deployment.Map.SameDeposits(survey),
                    "Restored deployment changed the survey or private deposits.");
                return deployment;
            }
            catch (ArgumentException e) { throw new InvalidDataException("Invalid saved deployment.", e); }
        }

        private static RidgeConfig Setup(MatchStream io, Duel? source,
            out RidgeRoster roster, out RidgeStart[]? starts, out bool solo)
        {
            if (!io.Flag(source?.Participants.Paired ?? false))
            {
                roster = RosterState(io, source, out starts);
                solo = false;
            }
            else
            {
                var west = source?.Participants[0].Faction ?? default;
                var east = source?.Participants[1].Faction ?? default;
                io.Field(ref west);
                io.Field(ref east);
                solo = io.Flag(source?.Solo ?? false);
                roster = source?.Participants ?? RidgeRoster.Pair(west, east, solo);
                MatchStream.Check(roster.Paired && west!=east, "Incompatible paired factions.");
                starts = null;
            }
            var rules = io.Rules(source?.Config) ?? throw new InvalidDataException("Missing match rules.");
            MatchStream.Check(io.Number(rules.Hash) == rules.Hash, "Incompatible checkpoint rule digest.");
            return rules;
        }

        private static Duel Transfer(MatchStream io, Duel? source, RidgeScaleSnapshot scale, RidgeMap? survey=null)
        {
            Header(io,source,scale,out var arena,out int speed);
            return TransferWorld(io,source,scale,arena,speed,survey);
        }

        // Both current checkpoint restoration and the simulator's authored
        // situations construct the world through the same validated rows.
        private static Duel TransferWorld(MatchStream io,Duel? source,RidgeScaleSnapshot scale,
            Arena arena,int speed,RidgeMap? survey)
        {
            var rules = Setup(io, source, out var roster, out var starts, out bool solo);
            var layers = new RidgeMap.Layers(io, source?.layout, scale, roster, survey);
            MatchStream.Check(layers.Survey.AcceptsRoster(roster.Count),"Incompatible roster and survey.");
            // The private origin fixes the assigned pair across checkpoints.
            // The occupied state below stores the actual pads independently.
            int assigned=roster.Paired ? io.Number(source?.StartDraw??0) : -1;
            if(roster.Paired)
                MatchStream.Check((uint)assigned<layers.Survey.PairedDrawCount,
                    "Unknown paired opening for the recorded survey.");
            var board = roster.Paired ? layers.Transfer(source?.layout) ??
                throw new InvalidDataException("Missing match layout.") : layers.Survey;
            var game = source ?? (roster.Paired ?
                new Duel(arena, roster[0].Faction, roster[1].Faction, rules, solo, board,
                    assigned, freePlacement:board.FreePlacement, deployment:null, guardProjectileSpeed:speed, restoring:true) :
                new Duel(DeploymentFor(roster, board, rules, starts!),speed));
            if (io.Reading)
                MatchStream.Check(game.Participants.SameAs(roster) && game.Solo == solo, "Invalid match setup.");
            if (!roster.Paired) layers.RegisterDeployment(game.layout);
            game.MatchState(io, layers);
            if(io.Reading && roster.Paired)
                MatchStream.Check(game.StartDraw==assigned,"Saved home pads disagree with assigned opening.");
            if(io.Reading)
            {
                // Construction used the opening roster. Never inherit that
                // rehearsal on a restored checkpoint or another seat's cut.
                game.sightings=null;
                game.PrepareKnowledge();
            }
            return game;
        }

        internal static int SavedWinner(MatchStream io, int value, int count)
        {
            int stored = io.Number(value);
            MatchStream.Check(stored == RidgeOutcome.Playing || stored == RidgeOutcome.Draw || (uint)stored < count,
                "Invalid match winner.");
            return stored;
        }

        private static void ClockState(MatchStream io, Duel? game, RidgeRoster roster)
        {
            int tick = io.Number(game?.Tick ?? 0);
            int winner = SavedWinner(io, game?.Winner ?? default, roster.Count);
            int revision = io.Number(game?.ConfigRevision ?? 0);
            bool paused = io.Flag(game?.Paused ?? false);
            var future = io.Rules(game?.futureStats);
            bool dead = io.Flag(game?.deadPosition ?? false);
            int active = io.Number(game?.ActiveMask ?? 0);
            MatchStream.Check(RidgeOutcome.Valid(roster, roster.Paired, roster.Count, active, winner, dead),
                "Match result disagrees with active participants.");
            MatchStream.Check(tick >= 0 && revision >= 0, "Invalid simulation clock.");
            if (io.Reading && game != null)
            {
                game.Tick = tick;
                game.Winner = winner;
                game.ConfigRevision = revision;
                game.Paused = paused;
                game.futureStats = future;
                game.deadPosition = dead;
                game.ActiveMask = active;
            }
        }

        private void MatchState(MatchStream io, RidgeMap.Layers layers)
        {
            ClockState(io, this, Participants);
            io.Field(ref RidgeWillStep);
            io.Field(ref searches);
            io.Fixed(plans); io.Fixed(homePads); io.Fixed(nextId); io.Fixed(lastJobId);
            for(int i=0;i<nextId.Length;i++)
                MatchStream.Check(nextId[i]>0 && (nextId[i]-1)%nextId.Length==i,"Invalid actor sequence.");
            for(int seat=0;seat<SeatCount;++seat)
            {
                MatchStream.Check(ValidDeploymentCommitment(plans[seat]),
                    "Invalid deployment commitment in match state.");
                MatchStream.Check(layout.AcceptsHome(homePads[seat]),
                    "Home pad outside the recorded survey.");
                if(!Participants.Paired)
                    MatchStream.Check(homePads[seat]==Deployment![seat].Pad,
                        "Home pad disagrees with deployment.");
            }
            io.Field(ref deploymentConflict);
            MatchStream.Check(!deploymentConflict || Tick==0 && !AllActiveSeatsReady, "Invalid deployment conflict.");
            io.Fixed(stock); io.Fixed(rare); io.Fixed(remaining); io.Fixed(mined);
            // A rule change can lower today's budget below past extraction.
            // Bind spendable stock to this exact private origin on recovery.
            if(io.Reading)
                for(int i=0;i<mined.Length;i++)
                    MatchStream.Check((uint)mined[i]<=RidgeConfig.MaxDeposit &&
                        remaining[i]==Math.Max(0,InitialDeposit(layout,Config,i,SeatCount)-mined[i]),
                        "Private deposit yield and remaining stock disagree.");
            // Dated private readings survive a cold restore or seek even
            // when that seat no longer sees the site. Never reconstruct a
            // past amount from the present mine or a new Admin budget.
            for(int seat=0;seat<SeatCount;seat++)
                for(int node=0;node<layout.SiteTotal;node++)
                {
                    var reading=seamHistory[seat,node];
                    int seen=io.Number(reading.Tick), amount=io.Number(reading.Amount);
                    MatchStream.Check(seen==-1 ? amount==-1 :
                        (uint)seen<=(uint)Tick && amount>=-1 && amount<=RidgeConfig.MaxDeposit,
                        "Invalid private resource survey.");
                    if(io.Reading) seamHistory[seat,node]=new SeamReading(amount,seen);
                }
            // Fixed-width state follows the recorded survey's capacity.
            for(int i=0;i<layout.ResourceSlots;i++) io.Field(ref renewal[i]);
            io.Fixed(alloyFraction); io.Fixed(rareFraction); io.Fixed(keepAlloy); io.Fixed(keepRare);
            io.Fixed(salvaged); io.Fixed(driveCarry); io.Fixed(reserveSpent); io.Fixed(reserveSurveyorSpent);
            io.Fixed(lostCrew); io.Fixed(evacuated); io.Fixed(gridPriority); io.Fixed(freeCooling);
            io.Fixed(worksSponsor); io.Fixed(worksVolley); io.Fixed(basisHP); io.Fixed(basisMax); io.Fixed(lastHP);
            io.Fixed(discovered); io.Fixed(witnessed);
            for(int seat=0;seat<SeatCount;seat++)
            {
                var breaks=io.Passages(layout.SpanCount,sawBreak[seat]);
                if(io.Reading) sawBreak[seat]=breaks;
            }
            io.Fixed(siteHits); io.Fixed(siteVolley);
            io.Fixed(spanVolley); io.Fixed(damageToSpan); io.Fixed(fallAt);
            EventCursors(io,shotSerial); EventCursors(io,retiredEffects);
            var actual = layers.Transfer(physicalSpans,activeRules:Config);
            var prior = layers.Transfer(wreckPassages);
            if (io.Reading)
            {
                physicalSpans = actual;
                wreckPassages = prior;
                ulong lost=0;
                for(int id=0;id<RidgeFeature.Limit;id++)
                {
                    int limit=HasFeature(id) ? RidgeFeature.Strength(Config,id) : 0;
                    MatchStream.Check((uint)siteHits[id]<=(uint)limit,"Invalid feature damage.");
                    if(limit>0 && siteHits[id]==limit) lost|=RidgeFeature.CrownBit(layout,id);
                }
                MatchStream.Check(CurrentPassages.ClearedMask==lost,"Saved crowns disagree with feature damage.");
            }

            TransferWrecks(io);
            ActorState(io);
            if(io.Reading) MatchStream.Check(CurrentPassages.WithWrecks(wrecks)==CurrentPassages,
                "Saved chassis occupancy differs from the salvage ledger.");
            TransferFelling(io);
            for (int seat = 0; seat < SeatCount; ++seat)
            {
                var view = layers.Transfer(reports[seat],observed:true);
                // Settlement and capture never recycle an actor's ID.
                // Validate against the creator stream, not today's roster:
                // an unresolved memory can legally outlive its subject.
                if (view!=null)
                    foreach (var site in view.Structures)
                        MatchStream.Check(RidgeCapacity.Issued(site.Id,nextId),"Unissued saved building identity.");
                if (io.Reading)
                {
                    reports[seat] = view;
                    RefreshTravelDeposits(seat);
                    ulong learned=0;
                    for(int id=0;id<RidgeFeature.Limit;id++)
                    {
                        MatchStream.Check((uint)witnessed[seat,id]<=(uint)siteHits[id],"Invalid remembered damage.");
                        if(witnessed[seat,id]==RidgeFeature.Strength(Config,id)) learned|=RidgeFeature.CrownBit(layout,id);
                    }
                    MatchStream.Check(((view?.ClearedMask??0)&~learned)==0,"Unobserved woodland loss.");
                }
                for (int span = 0; span < lastSpan.GetLength(1); span++)
                {
                    var observed = lastSpan[seat, span];
                    if (io.Flag(observed.HasValue))
                    {
                        var entry = observed.GetValueOrDefault();
                        io.Field(ref entry.Seen); io.Field(ref entry.Open); io.Field(ref entry.Built); io.Field(ref entry.Cable);
                        io.Field(ref entry.Y); io.Field(ref entry.Health); io.Field(ref entry.Maximum); io.Field(ref entry.Warning);
                        io.Field(ref entry.FarY);
                        io.Field(ref entry.Left); io.Field(ref entry.Total); io.Field(ref entry.Builder);
                        io.Field(ref entry.Side); io.Field(ref entry.LastSeen);
                        MatchStream.Check(entry.Side==-1 && entry.Builder==0 && entry.Left==0 && entry.Total==0 &&
                            entry.Seen && (!entry.Open || entry.Built) && (entry.Built || !layout.PublicSpan(span)) &&
                            (!entry.Cable || entry.Built && layout.IsField(span) && layout.FreePlacement),
                            "Invalid saved crossing or private work in an observation.");
                        // A sighting can predate a breach or an installation.
                        // Compare it to this seat's knowledge, never to hidden
                        // current works. Retired seats have no live route.
                        var known=view??layout;
                        MatchStream.Check((uint)entry.LastSeen<=(uint)Tick && (!InPlay(seat) ||
                            entry.Built==known.BuiltMask.Contains(span) && entry.Open==known.Open(span) &&
                            entry.Cable==known.Cable(span) && entry.Y==known.SpanNearY(span) &&
                            entry.FarY==known.SpanFarY(span)), "Invalid saved crossing observation.");
                        if (io.Reading) lastSpan[seat, span] = entry;
                    }
                    else if (io.Reading) lastSpan[seat, span] = null;
                }
                IndustryState(io, seat);
                OpponentState(io, seat);
                EventState(io, recentShots[seat], BattleEvent.HistoryLimit);
                var history=recentShots[seat];
                MatchStream.Check(retiredEffects[seat]<=shotSerial[seat] &&
                    (history.Count==0 || history[history.Count-1].Serial==shotSerial[seat]),"Invalid event cursor.");
            }
            long full=EventCursor(io,audienceSerial);
            if(io.Reading) audienceSerial=full;
            if (io.Flag(audience != null))
            {
                if (io.Reading) OpenAudience();
                MatchStream.Check(audience!.Length == SeatCount + 1, "Invalid audience streams.");
                foreach (var stream in audience!) EventState(io,stream,BattleEvent.NetworkLimit);
                for(int i=0;i<audience!.Length;i++)
                {
                    var log=audience[i];
                    long end=i==0 ? audienceSerial : shotSerial[i-1];
                    MatchStream.Check(end>=0 && (log.Count==0 || log[log.Count-1].Serial==end),
                        "Invalid watch event cursor.");
                }
            }
            // Launch links are local to the restored seat and Full cursors.
            FlightState(io);
        }

        private void TransferWrecks(MatchStream io)
        {
            const int rowBytes=5*sizeof(int)+sizeof(byte);
            int count=io.FixedRows(wrecks.Count,MatchStream.CollectionBudget,rowBytes);
            var identities=io.Reading && count!=0 ? new HashSet<int>() : null;
            if(io.Reading) wrecks.Clear();
            for(int i=0;i<count;i++)
            {
                var item=io.Reading ? default : wrecks[i];
                io.Field(ref item.Id); io.Field(ref item.X); io.Field(ref item.Y); io.Field(ref item.Amount);
                io.Field(ref item.Kind); io.Field(ref item.Reusable);
                if(io.Reading)
                {
                    MatchStream.Check(RidgeCapacity.Issued(item.Id,nextId) && identities!.Add(item.Id) &&
                        layout.Contains(item.X,item.Y) && item.Amount>=0 && (item.Amount!=0 || item.Reusable) &&
                        (item.Kind is Hull.Patrol or Hull.Heavy), "Invalid saved wreck.");
                    wrecks.Add(item);
                }
            }
        }

        private void IndustryState(MatchStream io, int seat)
        {
            var power = grid[seat];
            io.Field(ref power.PowerDemand); io.Field(ref power.PowerSupply); io.Field(ref power.PowerUsed);
            io.Field(ref power.ComputeDemand); io.Field(ref power.ComputeSupply); io.Field(ref power.ComputeUsed);
            io.Table(power.Held, io.Byte);
            var lab = study[seat];
            io.Field(ref lab.Branch); io.Field(ref lab.Delivered); io.Field(ref lab.Fit); io.Field(ref lab.Id);
            io.Field(ref lab.Left); io.Field(ref lab.Linked); io.Field(ref lab.Paid); io.Field(ref lab.PaidRare);
            io.Field(ref lab.Rare); io.Field(ref lab.Siege); io.Field(ref lab.Site); io.Field(ref lab.Total);
            if(io.Reading) CheckSavedStudy(seat);

            io.Field(ref previousWorks[seat]);
            ref var yard = ref works[seat];
            io.Field(ref yard.Arrears); io.Field(ref yard.Builder); io.Field(ref yard.Committed);
            io.Field(ref yard.Health); io.Field(ref yard.Independent); io.Field(ref yard.Left); io.Field(ref yard.Max);
            io.Field(ref yard.Pending); io.Field(ref yard.Phase); io.Field(ref yard.Quote); io.Field(ref yard.Rack);
            io.Field(ref yard.Radial); io.Field(ref yard.TargetX); io.Field(ref yard.TargetY);
            io.Field(ref yard.Total); io.Field(ref yard.X); io.Field(ref yard.Y);
            io.Field(ref yard.Heading); io.Field(ref yard.TargetHeading);
            MatchStream.Check(DirectiveCodec.Bearing(yard.Heading) && DirectiveCodec.Bearing(yard.TargetHeading),
                "Invalid support orientation.");
            if (io.Reading) yard.Scale = Scale;
            var trip = shopTrips[seat];
            if (io.Flag(trip != null))
            {
                int x = io.Number(trip?.StartX ?? 0), y = io.Number(trip?.StartY ?? 0);
                var route = io.Path(trip?.Turns) ?? throw new InvalidDataException("Missing workshop route.");
                double px = io.Real(trip?.X ?? 0), py = io.Real(trip?.Y ?? 0);
                if (io.Reading) shopTrips[seat] = new ShopTrip(x, y, route) { X = px, Y = py };
            }
            else if (io.Reading) shopTrips[seat] = null;
        }

        // Seat, Full and contact continuity cursors share one grammar.
        private static long EventCursor(MatchStream io,long cursor)
        {
            ulong wide=io.Bits(unchecked((ulong)cursor));
            MatchStream.Check(wide<=long.MaxValue,"Negative event cursor.");
            return (long)wide;
        }

        private void EventCursors(MatchStream io,long[] cursors)
        {
            for(int i=0;i<cursors.Length;i++)
            {
                long value=EventCursor(io,cursors[i]);
                if(io.Reading) cursors[i]=value;
            }
        }

        private bool ValidBraceEvent(in BattleEvent item,BattleHistory queue)
        {
            bool Issued(int id) => RidgeCapacity.Issued(id,nextId);
            if(!Issued(item.Target) || item.IsRepair && !Issued(item.Source)) return false;
            var patient=Find(item.Target);
            var provider=item.IsRepair ? Find(item.Source) : null;
            int viewer=-1;
            if(item.IsRepair)
            {
                viewer=Array.IndexOf(recentShots,queue);
                if(viewer<0 && audience!=null) viewer=Array.IndexOf(audience,queue)-1;
            }
            return BattleOutcomeCode.BraceEndpoints(item,viewer,patient?.Kind,patient?.Seat,provider?.Kind,provider?.Seat);
        }

        // The simulation clock owns expiry. A stale item here is a broken
        // checkpoint, even when no client requested an observation.
        private void EventState(MatchStream io, BattleHistory queue, int limit)
        {
            int size=io.Count(queue.Count,limit);
            if(io.Reading) queue.Clear();
            using var slots=new RidgeCapacity.Scratch<byte>(size);
            var links=new BattleEvent.FlightLinks(slots.Items);
            long prior=0;
            int when=0;
            for(int i=0;i<size;i++)
            {
                var item=io.Reading ? default : queue[i];
                item.Serial=EventCursor(io,item.Serial);
                io.Field(ref item.Tick); io.Field(ref item.Source); io.Field(ref item.Target);
                io.Field(ref item.X); io.Field(ref item.Y); io.Field(ref item.TX); io.Field(ref item.TY);
                io.Field(ref item.Damage); io.Field(ref item.Repaired); io.Field(ref item.Lethal);
                if(io.Reading) BattleOutcomeCode.Decode(io.Byte(),ref item);
                else io.Byte(BattleOutcomeCode.Encode(item));
                item.Phase=(RidgeEventPhase)io.Byte((byte)item.Phase);
                item.LaunchSerial=EventCursor(io,item.LaunchSerial);
                io.Field(ref item.Z); io.Field(ref item.TZ);
                if(item.Phase==RidgeEventPhase.Launch)
                {
                    io.Field(ref item.BoreX); io.Field(ref item.BoreY); io.Field(ref item.BoreZ);
                }
                MatchStream.Check(item.LaunchSerial>=0 && item.LaunchSerial<=item.Serial &&
                    item.ValidPayload(),"Invalid event consequence.");
                if(item.Brace!=GuardBrace.None)
                    MatchStream.Check(ValidBraceEvent(item,queue),"Invalid brace event endpoints.");
                MatchStream.Check(item.Tick <= Tick && item.Tick >= 0 && Tick - item.Tick < BattleEvent.RetentionTicks,
                    "Invalid event window.");
                MatchStream.Check(item.Serial>0 && (i==0 || item.Serial-1==prior) && item.Tick>=when,
                    "Invalid event sequence.");
                MatchStream.Check(links.Accept(i,item),"Invalid retained flight link.");
                prior=item.Serial;
                when=item.Tick;
                if(io.Reading) queue.Enqueue(item,limit);
            }
        }
    }
}
