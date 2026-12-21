#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Changing the field contract and changing the simulation have separate
        // compatibility gates. Network reports are never a source of checkpoints.
        internal const int UnscaledStateFormat = 1, StateFormat = 2;
        internal const int SimulationVersion = 1;
        internal const int StateLimit = 64 * 1024 * 1024;
        internal bool ScaledMatch => layout.WorldScale;

        // V1 and V2 predate explicit physical identity. Pin their actual
        // catalogue, including the installed capacity envelope. Comparing to
        // today's default alone would silently reinterpret them after an edit.
        internal const int ProfileStateFormat = 3;
        private const string OriginalPhysical = "DC30BCF18D593523C526B3344B3FAEF69A5B0CD8337DB624F122379C7B8F2259";
        internal static int StateFor(bool scaled, RidgeScaleSnapshot scale)
        {
            if (scale.PhysicalRevision == OriginalPhysical) return scaled ? StateFormat : UnscaledStateFormat;
            MatchStream.Check(scaled, "Unscaled geometry requires its original physical profile.");
            return ProfileStateFormat;
        }

        private static int Header(MatchStream io, Duel? source, RidgeScaleSnapshot scale, out Arena arena)
        {
            MatchStream.Check(io.Number(0x31545352) == 0x31545352, "Unknown simulation checkpoint.");
            int version = io.Number(io.Reading ? 0 : StateFor(source!.ScaledMatch, scale));
            MatchStream.Check(version is UnscaledStateFormat or StateFormat or ProfileStateFormat &&
                io.Number(SimulationVersion) == SimulationVersion && io.Number(RidgeConfig.Version) == RidgeConfig.Version &&
                io.Number(RidgeMap.Version) == RidgeMap.Version, "Incompatible simulation checkpoint.");
            io.WorldRules = version != UnscaledStateFormat;
            io.Scale = scale;
            MatchStream.Check(version == StateFor(io.WorldRules, scale), "Incompatible checkpoint physical profile.");
            if (version == ProfileStateFormat) io.Physical(scale);
            // Check every checkpoint, even when seeking from a later mark.
            // The arena keeps its original position ahead of the seat data.
            arena = source?.map ?? default;
            io.Field(ref arena);
            return version;
        }

        // Check the envelope and opening rules before constructing a game.
        // Other marks can legally have different rules after a paused edit.
        internal static int CheckpointFormat(byte[] checkpoint, RidgeScaleSnapshot scale, RidgeConfig? expectedRules = null)
        {
            using var input = new BinaryReader(new MemoryStream(checkpoint, false));
            var io = new MatchStream(input);
            int version = Header(io, null, scale, out _);
            if (version == ProfileStateFormat || expectedRules != null)
            {
                var rules = Setup(io, null, version, out _, out _, out _);
                MatchStream.Check(expectedRules == null || rules.Equals(expectedRules), "Incompatible opening rule digest.");
            }
            return version;
        }

        internal byte[] SaveState()
        {
            using var buffer = new MemoryStream();
            WriteState(buffer);
            CheckStateSize(buffer.Length);
            return buffer.ToArray();
        }

        // The fingerprint covers the complete checkpoint, including Header.
        internal void WriteState(Stream destination)
        {
            using var writer = new BinaryWriter(destination, System.Text.Encoding.UTF8, leaveOpen:true);
            Transfer(new MatchStream(writer), this, Scale);
        }

        internal static void CheckStateSize(long bytes) =>
            MatchStream.Check(bytes <= StateLimit, "Checkpoint too large.");

        internal static Duel RestoreState(byte[] checkpoint) => RestoreState(checkpoint, RidgeScale.Default);

        internal static Duel RestoreState(byte[] checkpoint, RidgeScaleSnapshot scale)
        {
            CheckStateSize(checkpoint.Length);
            using var input = new BinaryReader(new MemoryStream(checkpoint, false));
            var game = Transfer(new MatchStream(input), null, scale);
            MatchStream.Check(input.BaseStream.Position == checkpoint.Length, "Unexpected data after checkpoint.");
            return game;
        }

        private static RidgeConfig Setup(MatchStream io, Duel? source, int version,
            out Side west, out Side east, out bool solo)
        {
            west = source?.sides[0] ?? default;
            east = source?.sides[1] ?? default;
            io.Field(ref west);
            io.Field(ref east);
            solo = io.Flag(source?.Solo ?? false);
            var rules = io.Rules(source?.Config) ?? throw new InvalidDataException("Missing match rules.");
            if (version == ProfileStateFormat)
                MatchStream.Check(io.Number(rules.Hash) == rules.Hash, "Incompatible checkpoint rule digest.");
            return rules;
        }

        private static Duel Transfer(MatchStream io, Duel? source, RidgeScaleSnapshot scale)
        {
            int version = Header(io, source, scale, out var arena);
            var rules = Setup(io, source, version, out var west, out var east, out bool solo);
            bool scaled = io.WorldRules;
            var layers = new RidgeMap.Layers(io, source?.layout, scaled, scale);
            var board = layers.Transfer(source?.layout) ?? throw new InvalidDataException("Missing match layout.");
            var game = source ?? new Duel(arena, west, east, rules, solo, board, freePlacement:false, worldScale:scaled);
            MatchStream.Check(game.sides[1] == east && game.Solo == solo, "Invalid match setup.");
            game.MatchState(io, layers);
            return game;
        }

        private void MatchState(MatchStream io, RidgeMap.Layers layers)
        {
            int tick = io.Number(Tick), winner = io.Number(Winner), revision = io.Number(ConfigRevision);
            bool paused = io.Flag(Paused);
            var future = io.Rules(futureStats);
            if (io.Reading)
            {
                MatchStream.Check(tick >= 0 && winner >= -1 && winner <= 2 && revision >= 0, "Invalid simulation clock.");
                Tick = tick;
                Winner = winner;
                ConfigRevision = revision;
                Paused = paused;
                futureStats = future;
            }
            io.Field(ref deadPosition);
            io.Field(ref RidgeWillStep);
            io.Field(ref searches);
            io.Fixed(plans); io.Fixed(homePads); io.Fixed(nextId); io.Fixed(lastJobId);
            if (ScaledMatch)
            {
                io.Field(ref deploymentConflict);
                MatchStream.Check(!deploymentConflict || Tick==0 && !BothReady, "Invalid deployment conflict.");
            }
            io.Fixed(stock); io.Fixed(rare); io.Fixed(remaining); io.Fixed(mined); io.Fixed(renewal);
            io.Fixed(alloyFraction); io.Fixed(rareFraction); io.Fixed(keepAlloy); io.Fixed(keepRare);
            io.Fixed(salvaged); io.Fixed(driveCarry); io.Fixed(reserveSpent); io.Fixed(reserveSurveyorSpent);
            io.Fixed(lostCrew); io.Fixed(evacuated); io.Fixed(gridPriority); io.Fixed(freeCooling);
            io.Fixed(worksSponsor); io.Fixed(worksVolley); io.Fixed(basisHP); io.Fixed(basisMax); io.Fixed(lastHP);
            io.Fixed(discovered); io.Fixed(witnessed); io.Fixed(sawBreak); io.Fixed(siteHits); io.Fixed(siteVolley);
            io.Fixed(spanVolley); io.Fixed(damageToSpan); io.Fixed(fallAt); io.Fixed(shotSerial); io.Fixed(retiredEffects);
            var actual = layers.Transfer(physicalSpans);
            var prior = layers.Transfer(wreckPassages);
            if (io.Reading) { physicalSpans = actual; wreckPassages = prior; }

            io.List(wrecks, item => {
                io.Field(ref item.Id); io.Field(ref item.X); io.Field(ref item.Y); io.Field(ref item.Amount);
                io.Field(ref item.Kind); io.Field(ref item.Reusable);
                return item;
            });
            ActorState(io);
            for (int seat = 0; seat < RidgeMap.Players; ++seat)
            {
                var view = layers.Transfer(reports[seat]);
                if (io.Reading) reports[seat] = view;
                for (int span = 0; span < lastSpan.GetLength(1); span++)
                {
                    var observed = lastSpan[seat, span];
                    if (io.Flag(observed.HasValue))
                    {
                        var entry = observed.GetValueOrDefault();
                        io.Field(ref entry.Seen); io.Field(ref entry.Open); io.Field(ref entry.Built); io.Field(ref entry.Cable);
                        io.Field(ref entry.Y); io.Field(ref entry.Health); io.Field(ref entry.Maximum); io.Field(ref entry.Warning);
                        if (ScaledMatch) io.Field(ref entry.FarY);
                        io.Field(ref entry.Left); io.Field(ref entry.Total); io.Field(ref entry.Builder);
                        io.Field(ref entry.Side); io.Field(ref entry.LastSeen);
                        if (io.Reading) lastSpan[seat, span] = entry;
                    }
                    else if (io.Reading) lastSpan[seat, span] = null;
                }
                IndustryState(io, seat);
                OpponentState(io, seat);
                EventState(io, recentShots[seat], BattleEvent.HistoryLimit(ScaledMatch));
            }
            io.Field(ref audienceSerial);
            if (io.Flag(audience != null))
            {
                if (io.Reading) OpenAudience();
                foreach (var stream in audience!) EventState(io, stream, BattleEvent.Backlog);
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

            io.Field(ref previousWorks[seat]);
            ref var yard = ref works[seat];
            io.Field(ref yard.Arrears); io.Field(ref yard.Builder); io.Field(ref yard.Committed);
            io.Field(ref yard.Health); io.Field(ref yard.Independent); io.Field(ref yard.Left); io.Field(ref yard.Max);
            io.Field(ref yard.Pending); io.Field(ref yard.Phase); io.Field(ref yard.Quote); io.Field(ref yard.Rack);
            io.Field(ref yard.Radial); io.Field(ref yard.Target); io.Field(ref yard.TargetX); io.Field(ref yard.TargetY);
            io.Field(ref yard.Total); io.Field(ref yard.X); io.Field(ref yard.Y);
            if (ScaledMatch)
            {
                io.Field(ref yard.Heading); io.Field(ref yard.TargetHeading);
                MatchStream.Check(DirectiveCodec.Bearing(yard.Heading) && DirectiveCodec.Bearing(yard.TargetHeading),
                    "Invalid support orientation.");
                if (io.Reading) { yard.WorldScale = yard.Phase != SitePhase.None; yard.Scale = Scale; }
            }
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

        // View reads may have trimmed the queue. Keep only the observable tail,
        // including the original redaction and serial, without touching the game.
        private void EventState(MatchStream io, Queue<BattleEvent> queue, int limit)
        {
            if (!io.Reading)
            {
                var active = new Queue<BattleEvent>();
                foreach (var hit in queue) if (Tick - hit.Tick < BattleEvent.Lifetime) active.Enqueue(hit);
                queue = active;
            }
            io.Queue(queue, item => {
                io.Field(ref item.Serial); io.Field(ref item.Tick); io.Field(ref item.Source); io.Field(ref item.Target);
                io.Field(ref item.X); io.Field(ref item.Y); io.Field(ref item.TX); io.Field(ref item.TY);
                io.Field(ref item.Damage); io.Field(ref item.Repaired); io.Field(ref item.Lethal);
                MatchStream.Check(item.Tick <= Tick && item.Tick >= 0 && Tick - item.Tick < BattleEvent.Lifetime,
                    "Invalid event window.");
                return item;
            }, limit);
        }
    }
}
