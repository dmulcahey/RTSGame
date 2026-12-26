#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    // Compiled with the scenario tools only. Replay uses the production
    // decoder for every command, fixture, checkpoint and fingerprint.
    public sealed partial class RecordedMatch
    {
        internal static bool NeedsUpgrade(byte[] bytes) =>
            bytes.Length >= 8 && BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)) == 1;

        internal static RecordedMatch ReadScenario(byte[] bytes)
        {
            if (!NeedsUpgrade(bytes)) return Read(bytes);

            using var reader = OpenEnvelope(bytes);
            MatchStream.Check(reader.ReadInt32() == 1, "Expected original scenario archive.");
            // V1 predates the revision and inherited-fixture fields. Like
            // the original reader, retain every fixture in the input log.
            var scale = RidgeScale.Default;
            int state = ArchiveState(UnscaledFileVersion, scale);
            using var input = OpenBody(bytes, reader, state, out var combat);
            return ReadHistory(input, state, false, scale, null, combat);
        }
    }

    public sealed partial class MatchLibrary
    {
        internal const int SaveLimit = sizeof(int) + HeaderLimit + DigestSize + RecordedMatch.FileLimit;
        internal static bool IsSave(string file) => file.EndsWith(Extension, StringComparison.Ordinal);

        // Keep the exact saved identity, date, title, history and gestures.
        // The original menu summary predates drafts. Insert only an empty
        // gesture count after the board code, never infer orders from play.
        private static byte[] UpgradeSummary(byte[] bytes)
        {
            using var file = new BinaryReader(new MemoryStream(bytes, false));
            byte[] header = SummaryBytes(file);
            using var fields = new BinaryReader(new MemoryStream(header, false));
            MatchStream.Check(fields.ReadInt32() == Magic, "Unknown match library format.");
            int format = fields.ReadInt32();
            if (format == FormatVersion) return bytes;
            MatchStream.Check(format == 1, "Incompatible match library format.");
            fields.ReadInt32(); // Game revision. The current reader checks this and all identities below.
            int archive = fields.ReadInt32();
            MatchStream.Check(archive is RecordedMatch.UnscaledFileVersion or RecordedMatch.FileVersion,
                "Unexpected archive in original match library.");
            const int identity = 9 * sizeof(int) + 16 + sizeof(long); // versions, GUID and UTC ticks
            const int payload = sizeof(int) + DigestSize;
            const int slot = identity + payload + 3 + 4 * sizeof(int); // seat, flags, ticks, winner, board
            MatchStream.Check(header.Length > slot && header.Length < HeaderLimit, "Invalid original match summary.");
            byte[] current = new byte[header.Length + 1];
            header.AsSpan(0, slot).CopyTo(current);
            header.AsSpan(slot).CopyTo(current.AsSpan(slot + 1));
            BinaryPrimitives.WriteInt32LittleEndian(current.AsSpan(sizeof(int)), FormatVersion);
            using var output = new MemoryStream(bytes.Length + 1);
            using var writer = new BinaryWriter(output);
            writer.Write(current.Length);
            writer.Write(current);
            writer.Write(MatchRecording.Fingerprint(current));
            file.BaseStream.CopyTo(output);
            return output.ToArray();
        }

        internal RecordedMatch UpgradeCopy(string id, byte[] original, out byte[] copy)
        {
            MatchStream.Check(ValidId(id), "Keep the original match filename.");
            copy = UpgradeSummary(original);
            using var input = new BinaryReader(new MemoryStream(copy, false));
            var match = Read(input, id);
            match.Verify();
            return match;
        }
    }

    internal static class ScenarioArchive
    {
        // Reuse the verified source and its checkpoint knowledge. Only a
        // format conversion creates another input requiring a second replay.
        internal static RecordedMatch VerifiedCopy(byte[] original, out byte[] copy, string? bundle = null)
        {
            var match = OpenArchive(original, true, bundle);
            copy = original;
            if (!RecordedMatch.NeedsUpgrade(original)) return match;
            copy = match.Encode();
            var converted = RecordedMatch.Read(copy);
            converted.Verify();
            return converted;
        }

        internal static void Upgrade(string source, string destination)
        {
            string file = Path.GetFileName(source);
            bool save = MatchLibrary.IsSave(file);
            if (!save && !file.EndsWith(".rcm", StringComparison.Ordinal))
                throw new InvalidDataException("Choose a copied .crossing-match save or a .rcm recording.");
            byte[] original = Read(source, save ? MatchLibrary.SaveLimit : RecordedMatch.FileLimit);
            byte[] copy;
            RecordedMatch match;
            if (save)
            {
                var library = new MatchLibrary(Path.GetFullPath(destination));
                match = library.UpgradeCopy(Path.GetFileNameWithoutExtension(file), original, out copy);
            }
            else match = VerifiedCopy(original, out copy);
            string path = Path.Combine(NewFolder("upgraded", destination), file);
            Save(path, copy);
            Console.Write(Json(new { path, original = Hash(original), copy = Hash(copy), evidence = Summary(match) }));
        }
    }
}
