#nullable enable
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Crossing
{
    public sealed partial class RecordedMatch
    {
        // Version 2 identifies the game revision and carries fixture origin
        // through a second recording of a fork. V1 had no inherited origin.
        // V3 uses oriented commands and v2 state. Keep the original bytes
        // for existing recordings, including v1 histories without provenance.
        internal const int LegacyFileVersion = 2;
        public const int FileVersion = 3; // Stable writer for the original scaled profile.
        public const int ProfileFileVersion = 4;

        // Archive IDs describe the command layout and state codec. Never
        // infer geometry from equality with the newest supported version.
        internal static int ArchiveState(int archive) => archive switch
        {
            1 or LegacyFileVersion => Duel.LegacyStateFormat,
            FileVersion => Duel.StateFormat,
            ProfileFileVersion => Duel.ProfileStateFormat,
            _ => throw new InvalidDataException("Incompatible match. Open it with its original version of The Crossing.")
        };
        public const int GameRevision = 1;
        private const int Magic = 0x314D4352;
        private const int HashLength = 32;
        // Uncompressed sizes under WriteBody, shared by admission and the
        // reader. Include the block length even for absent data.
        internal const int InputBytes = 3 * sizeof(int) + 2;
        internal const int MarkBytes = 3 * sizeof(int) + HashLength;
        internal static int BodyBytes(int? seed) => 5 * sizeof(int) + 2 + (seed.HasValue ? sizeof(int) : 0);
        private const int Header = 8 * sizeof(int);
        internal const int FileLimit = MaximumBytes + 1024 * 1024;

        private static byte[] Exact(BinaryReader reader, int size)
        {
            MatchStream.Check(size >= 0 && size <= Duel.StateLimit &&
                size <= reader.BaseStream.Length - reader.BaseStream.Position, "Truncated match data.");
            byte[] bytes = reader.ReadBytes(size);
            MatchStream.Check(bytes.Length == size, "Incomplete match data.");
            return bytes;
        }

        private static void Block(BinaryWriter writer, byte[]? bytes)
        {
            writer.Write(bytes?.Length ?? 0);
            if (bytes != null) writer.Write(bytes);
        }

        private static byte[]? Block(BinaryReader reader)
        {
            int size = reader.ReadInt32();
            return size == 0 ? null : Exact(reader, size);
        }

        private void WriteBody(BinaryWriter writer)
        {
            if (SourceVersion >= 2)
            {
                writer.Write(GameRevision);
                writer.Write(StagedAtStart);
            }
            writer.Write(SnapshotEvery);
            writer.Write(FingerprintEvery);
            writer.Write(Seed.HasValue);
            if (Seed.HasValue) writer.Write(Seed.Value);
            writer.Write(Inputs.Length);
            foreach (var i in Inputs)
            {
                writer.Write(i.Tick);
                writer.Write((byte)i.Origin);
                writer.Write(i.Seat);
                DirectiveCodec.Write(writer, i.Order, WorldScale);
                writer.Write(i.Accepted);
                Block(writer, i.Data);
            }
            writer.Write(Marks.Length);
            foreach (var mark in Marks)
            {
                writer.Write(mark.Tick);
                writer.Write(mark.Applied);
                writer.Write(mark.Hash);
                Block(writer, mark.State);
            }
        }

        public byte[] Encode()
        {
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            writer.Write(Magic);
            writer.Write(SourceVersion);
            writer.Write(Duel.SimulationVersion);
            writer.Write(StateVersion);
            writer.Write(RidgeConfig.Version);
            writer.Write(RidgeMap.Version);
            writer.Write(Duel.Rate);
            using var body = new MemoryStream();
            using (var data = new BinaryWriter(body, System.Text.Encoding.UTF8, true)) WriteBody(data);
            MatchStream.Check(body.Length <= MaximumBytes, "Match is too large.");
            writer.Write((int)body.Length);
            using (var compressed = new DeflateStream(output, CompressionLevel.Fastest, true))
            {
                body.Position = 0;
                body.CopyTo(compressed);
            }
            writer.Write(MatchRecording.Fingerprint(output.ToArray()));
            MatchStream.Check(output.Length <= FileLimit, "Compressed match is too large.");
            return output.ToArray();
        }

        public static RecordedMatch Decode(byte[] file) => Decode(file, RidgeScale.Default);

        public static RecordedMatch Decode(byte[] file, RidgeScaleSnapshot scale, RidgeConfig? expectedRules = null)
        {
            var recording = Read(file, scale, expectedRules);
            MatchStream.Check(!recording.Staged, "Development fixtures cannot be loaded as player matches.");
            return recording;
        }

        internal static RecordedMatch Read(byte[] file) => Read(file, RidgeScale.Default);

        internal static RecordedMatch Read(byte[] file, RidgeScaleSnapshot scale, RidgeConfig? expectedRules = null)
        {
            if (scale == null) throw new ArgumentNullException(nameof(scale));
            MatchStream.Check(file.Length > Header + HashLength && file.Length <= FileLimit, "Invalid match length.");
            int end = file.Length - HashLength;
            using var reader = new BinaryReader(new MemoryStream(file, 0, end, false));
            MatchStream.Check(reader.ReadInt32() == Magic, "Unknown match format.");
            int version = reader.ReadInt32();
            int stateVersion = ArchiveState(version);
            bool scaled = stateVersion != Duel.LegacyStateFormat;
            MatchStream.Check(stateVersion == Duel.StateFor(scaled, scale), "Incompatible match physical profile.");
            MatchStream.Check(reader.ReadInt32() == Duel.SimulationVersion &&
                reader.ReadInt32() == stateVersion && reader.ReadInt32() == RidgeConfig.Version &&
                reader.ReadInt32() == RidgeMap.Version && reader.ReadInt32() == Duel.Rate,
                "Incompatible match. Open it with its original version of The Crossing.");
            using (var hasher = System.Security.Cryptography.SHA256.Create())
                MatchStream.Check(hasher.ComputeHash(file, 0, end).SequenceEqual(file.Skip(end)), "Damaged match file.");
            int length = reader.ReadInt32();
            MatchStream.Check(length > 0 && length <= MaximumBytes, "Invalid match content size.");
            byte[] raw = new byte[length];
            using (var deflate = new DeflateStream(reader.BaseStream, CompressionMode.Decompress))
            {
                int pos = 0;
                while (pos < length)
                {
                    int n = deflate.Read(raw, pos, length - pos);
                    MatchStream.Check(n > 0, "Incomplete match file.");
                    pos += n;
                }
                MatchStream.Check(deflate.ReadByte() == -1, "Extra data after match.");
            }
            using var input = new BinaryReader(new MemoryStream(raw, false));
            var io = new MatchStream(input);
            if (version >= 2) MatchStream.Check(io.Number() == GameRevision, "Incompatible game revision.");
            bool staged = version >= 2 && io.Flag();
            int snapshot = io.Number(), frequency = io.Number();
            MatchStream.Check(snapshot > 0 && frequency > 0, "Invalid recording intervals.");
            int? seed = io.Flag() ? io.Number() : null;
            int orderSize = scaled ? DirectiveCodec.Size : DirectiveCodec.LegacySize;
            int count = io.Count(0, Math.Min(MaximumEntries, length / (InputBytes + orderSize)));
            var events = new MatchInput[count];
            int prior = 0;
            for (int i = 0; i < events.Length; ++i)
            {
                int tick = io.Number();
                var kind = (InputOrigin)io.Byte();
                int seat = io.Number();
                var action = DirectiveCodec.Read(input, scaled);
                bool ok = io.Flag();
                var payload = Block(input);
                MatchStream.Check(tick >= prior, "Unordered input history.");
                events[i] = new MatchInput(tick, seat, action, kind, ok, payload);
                events[i].Validate(i);
                if (kind == InputOrigin.Fixture)
                    MatchStream.Check(Duel.CheckpointFormat(payload!, scale) == stateVersion, "Fixture scale changed during replay.");
                prior = tick;
            }
            count = io.Count(0, Math.Min(MaximumEntries - count, length / MarkBytes));
            MatchStream.Check(count > 0, "No opening checkpoint.");
            var marks = new MatchMark[count];
            int lastTick = 0, lastPosition = 0;
            for (int i = 0; i < marks.Length; ++i)
            {
                int tick = io.Number(), applied = io.Number();
                MatchStream.Check(tick >= lastTick && applied >= lastPosition && applied <= events.Length &&
                    (applied == 0 || events[applied - 1].Tick <= tick) &&
                    (applied == events.Length || events[applied].Tick >= tick), "Invalid checkpoint index.");
                var hash = Exact(input, HashLength);
                var state = Block(input);
                if (state != null) MatchStream.Check(MatchRecording.Fingerprint(state).SequenceEqual(hash) &&
                    Duel.CheckpointFormat(state, scale, i == 0 ? expectedRules : null) == stateVersion, "Damaged or incompatible checkpoint.");
                marks[i] = new MatchMark(tick, applied, hash, state);
                lastTick = tick;
                lastPosition = applied;
            }
            MatchStream.Check(marks[0].Applied == 0 && marks[0].State != null && lastPosition == events.Length &&
                input.BaseStream.Position == input.BaseStream.Length, "Incomplete match history.");
            return new RecordedMatch(events, marks, snapshot, frequency, seed, staged, version, scale);
        }
    }
}
