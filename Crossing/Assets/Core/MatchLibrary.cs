#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
#define CROSSING_MAC_FILE
#endif
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Crossing
{
    // A menu row, never an authority for entering play. Read checks the actual
    // recording again before returning it to the offline owner.
    public sealed class MatchEntry
    {
        public string Id { get; }
        public string Title { get; }
        public string Board { get; }
        public string Error { get; } = "";
        public DateTime CreatedUtc { get; }
        public Side West { get; }
        public int StartTick { get; }
        public int EndTick { get; }
        public int Winner { get; } = -1;
        public bool Solo { get; }
        public int SeatCount { get; }
        public bool Paired { get; }
        public int GuardSpeedMmPerSecond { get; }
        // Every eligible recording supports the seat reports. Only a
        // recorder with audience history can supply the combined view.
        public bool CanWatch => Error.Length == 0;
        public bool CanWatchAll { get; }
        public bool CanResume => Error.Length == 0 && Solo && Winner == -1 && EndTick>0;
        public IReadOnlyList<PlanRow> Draft { get; } = Array.Empty<PlanRow>();

        internal MatchEntry(string id, string error)
        {
            Id = id;
            Error = error;
            Title = "Unavailable match";
            Board = "";
        }

        internal MatchEntry(string id, string title, DateTime created, string board, Side west,
            int start, int end, int winner, bool solo, bool audience, IReadOnlyList<PlanRow>? draft, int seats, bool paired,int speed)
        {
            MatchStream.Check(west is Side.Custodians or Side.FarShore && start >= 0 && end >= start &&
                seats >= RidgeCapacity.PairedSeats && seats <= RidgeCapacity.Participants &&
                (!paired || seats == RidgeCapacity.PairedSeats) && (!solo || paired) &&
                (winner == RidgeOutcome.Draw || (uint)winner < seats || solo && winner == RidgeOutcome.Playing),
                "Invalid match summary.");
            Id = id;
            Title = title;
            CreatedUtc = created;
            Board = board;
            West = west;
            StartTick = start;
            EndTick = end;
            Winner = winner;
            Solo = solo;
            SeatCount = seats;
            Paired = paired;
            GuardSpeedMmPerSecond=speed;
            CanWatchAll = audience;
            if (draft != null && draft.Count>0)
            {
                MatchStream.Check(CanResume, "Only an unfinished solo game can include a plan.");
                Draft = draft;
            }
        }
    }

    // Private, append-only storage for one local player. Menu reads stop at
    // the independently checked header. The body is a sealed chain of bounded match segments.
    public sealed partial class MatchLibrary
    {
        public const int FormatVersion = 5;
        public const int TitleLimit = 80;
        private const string Extension = ".crossing-match";
        private const int Magic = 0x314C4352, HeaderLimit = 512 + PlanRow.MaximumBytes, DigestSize = 32;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public string Folder { get; }
        internal bool PressureFixture { get; }
        // A diagnostic archive must stay unreadable as a player save even
        // when someone copies it out of the offscreen run directory.
        private int StorageMagic => PressureFixture ? 0x31504643 : Magic; // CFP1

#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS || CROSSING_FIELD_FIXTURE
        public static MatchLibrary FieldPreparation(string folder) =>
            new MatchLibrary(folder, Available);

        internal MatchLibrary(string folder, Func<string,long?> freeSpace)
            : this(folder, RidgeScale.Default, freeSpace)
        {
            if (Path.GetFileName(Folder)!="PressureFixture")
                throw new InvalidDataException("Field preparations require their own directory.");
            PressureFixture=true;
        }
#endif

        private void RequireOrigin(bool staged) =>
            MatchStream.Check(staged==PressureFixture,"Recording origin differs from the library.");

        private readonly RidgeScaleSnapshot scale;
        private readonly Func<string,long?> freeSpace;

        public MatchLibrary(string folder) : this(folder, RidgeScale.Default) { }

        public MatchLibrary(string folder, RidgeScaleSnapshot scale) : this(folder, scale, Available) { }

        internal MatchLibrary(string folder, RidgeScaleSnapshot scale, Func<string,long?> freeSpace)
        {
            this.freeSpace = freeSpace;
            this.scale = scale ?? throw new ArgumentNullException(nameof(scale));
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
                throw new ArgumentException("Choose an absolute local match folder.", nameof(folder));
            Folder = new DirectoryInfo(folder).FullName;
        }

        private static bool ValidId(string id) =>
            id != null && id.Length == 32 && Guid.TryParseExact(id, "N", out var value) && value.ToString("N") == id;

        private static bool ValidTitle(string title) =>
            !string.IsNullOrWhiteSpace(title) && title.Length <= TitleLimit && title == title.Trim() &&
            !title.Any(c => char.IsControl(c) || c is '<' or '>' or '\u2028' or '\u2029' ||
                char.GetUnicodeCategory(c) == UnicodeCategory.Format);

        private static void CheckPath(string path, bool directory)
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                directory != ((attributes & FileAttributes.Directory) != 0))
                throw new IOException("Choose a local folder and regular match files without links.");
        }

        // Check existing parents before creating a child, including when the
        // library has been replaced by a link since the menu last opened.
        private static bool Exists(DirectoryInfo directory)
        {
            if (directory.Parent != null && !Exists(directory.Parent)) return false;
            try { CheckPath(directory.FullName, true); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        internal static void CheckRecordingPath(string path)
        {
            if(!Path.IsPathFullyQualified(path) || !Exists(new DirectoryInfo(Path.GetDirectoryName(path)!)))
                throw new IOException("Choose an existing local recording path.");
            CheckPath(path,false);
        }

        private MatchEntry Describe(string id,string title,DateTime created,Duel end,
            int startTick,IReadOnlyList<PlanRow>? draft)
        {
            RequireOrigin(end.StagedSource);
            MatchStream.Check(end.Map == Arena.Ridge && end.AllActiveSeatsReady, "All participants must have deployed on Ridge.");
            MatchStream.Check(end.Solo || end.Winner >= 0, "A multiplayer match must finish before it can be saved.");
            if (draft != null && draft.Count>0)
                MatchStream.Check(end.Paused && draft.Sum(row=>row.Orders.Count) <= end.Scale.Profile.PlanBudget &&
                    draft.All(row=>row.Revision==end.ConfigRevision && row.Orders.All(DirectiveCodec.ValidExtension)),
                    "Save the plan on its original paused rules.");
            return new MatchEntry(id, title, created, end.BoardCode, end.West, startTick, end.Tick,
                end.Winner, end.Solo, end.CanWatch, draft, end.SeatCount, end.Participants.Paired,
                end.GuardSpeedMmPerSecond);
        }

        private byte[] Header(MatchEntry entry,PreparedMatchChain body,RecordedMatch match)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            writer.Write(StorageMagic);
            writer.Write(FormatVersion);
            writer.Write(RecordedMatch.GameRevision);
            writer.Write(MatchChain.Version);
            writer.Write(Duel.SimulationVersion);
            writer.Write(match.StateVersion);
            writer.Write(RidgeConfig.Version);
            writer.Write(RidgeMap.Version);
            writer.Write(Duel.Rate);
            var io = new MatchStream(writer);
            io.Physical(match.Scale);
            Duel.TransitProfile(io,match.Scale,match.GuardSpeedMmPerSecond);
            writer.Write(entry.Paired);
            writer.Write(entry.SeatCount);
            writer.Write(new Guid(entry.Id).ToByteArray());
            writer.Write(entry.CreatedUtc.Ticks);
            writer.Write(body.Length);
            writer.Write(body.Seal);
            writer.Write((byte)entry.West);
            writer.Write(entry.Solo);
            writer.Write(entry.CanWatchAll);
            writer.Write(entry.StartTick);
            writer.Write(entry.EndTick);
            Duel.SavedWinner(io, entry.Winner, entry.SeatCount);
            writer.Write(uint.Parse(entry.Board, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            writer.Write(PlanRow.Encode(entry.Draft));
            writer.Write(Utf8.GetBytes(entry.Title));
            MatchStream.Check(buffer.Length <= HeaderLimit, "Match summary too large.");
            return buffer.ToArray();
        }

        // A save contains both banks' private history. Set permissions only
        // on new storage. The Unity Mac runtime targets .NET Standard 2.1.
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
        [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "mkdir")]
        private static extern int MakePrivateDirectory(string path, ushort mode);
#if UNITY_EDITOR_OSX
        [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "fchmod")]
        private static extern int RestrictFile(int descriptor, ushort mode);
#endif
#endif
        private void CreateFolder()
        {
#if NET7_0_OR_GREATER
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return;
            }
#elif UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            Directory.CreateDirectory(Path.GetDirectoryName(Folder)!);
            if (MakePrivateDirectory(Folder, 0x1c0) != 0 && !Exists(new DirectoryInfo(Folder)))
                throw new IOException("Could not create the private match library.");
            return;
#endif
#if NET7_0_OR_GREATER || !(UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX)
            Directory.CreateDirectory(Folder);
#endif
        }

#if CROSSING_MAC_FILE
        // A Unity player handle can be an opaque runtime object, not a POSIX
        // descriptor. Create and protect the file in the same exclusive open.
        private sealed class PrivateFile : Stream
        {
            [System.Runtime.InteropServices.DllImport("CrossingWindow")]
            private static extern int CrossingPrivateOpen(string path);
            [System.Runtime.InteropServices.DllImport("CrossingWindow")]
            private static extern int CrossingPrivateWrite(int fd,byte[] data,int offset,int count);
            [System.Runtime.InteropServices.DllImport("CrossingWindow")]
            private static extern int CrossingPrivateClose(int fd,long expected);
            [System.Runtime.InteropServices.DllImport("CrossingWindow")]
            private static extern int CrossingPrivateSync(int fd,long expected);
            private int fd;
            private long written;

            internal PrivateFile(string path)
            {
                fd=CrossingPrivateOpen(path);
                if(fd<0) throw new IOException("Cannot create a private recording.");
            }

            public override void Write(byte[] buffer,int offset,int count)
            {
                if(fd<0) throw new ObjectDisposedException(nameof(PrivateFile));
                if(buffer==null) throw new ArgumentNullException(nameof(buffer));
                if(offset<0 || count<0 || offset>buffer.Length-count) throw new ArgumentOutOfRangeException();
                if(count!=0 && CrossingPrivateWrite(fd,buffer,offset,count)!=0)
                    throw new IOException("Cannot write the private recording.");
                written+=count;
            }

            protected override void Dispose(bool disposing)
            {
                int file=fd;
                fd=-1;
                base.Dispose(disposing);
                if(file>=0 && CrossingPrivateClose(file,written)!=0)
                    throw new IOException("Cannot finish the private recording.");
            }

            public override bool CanRead=>false;
            public override bool CanSeek=>false;
            public override bool CanWrite=>fd>=0;
            public override long Length=>written;
            public override long Position { get=>written; set=>throw new NotSupportedException(); }
            public override void Flush() { } // Unbuffered. The native close verifies length and syncs before publication.
            internal void SyncRecording()
            {
                if(fd<0 || CrossingPrivateSync(fd,written)!=0)
                    throw new IOException("Cannot seal the private recording.");
            }
            public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
            public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
            public override void SetLength(long value)=>throw new NotSupportedException();
        }

        private static PrivateFile CreateFile(string path,FileShare share=FileShare.None)=>new PrivateFile(path);
#else
        private static FileStream CreateFile(string path,FileShare share=FileShare.None)
        {
#if NET7_0_OR_GREATER
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = share };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            return new FileStream(path, options);
#else
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, share);
#if UNITY_EDITOR_OSX
            if (RestrictFile(stream.SafeFileHandle.DangerousGetHandle().ToInt32(), 0x180) != 0)
            {
                stream.Dispose();
                File.Delete(path);
                throw new IOException("Could not protect this match file.");
            }
#endif
            return stream;
#endif
        }
#endif

        internal static void SyncRecording(Stream stream)
        {
#if CROSSING_MAC_FILE
            if(stream is PrivateFile native) native.SyncRecording();
#endif
            if(stream is FileStream file) file.Flush(flushToDisk:true);
        }

        internal MatchChainWriter NewRecordingChain()
        {
            string path=Path.Combine(Folder,".live-"+Guid.NewGuid().ToString("N")+".rcmc");
            return new MatchChainWriter(path,() =>
            {
                EnsureFolder();
                return CreateFile(path,FileShare.Read);
            },()=>freeSpace(Folder),this);
        }

        internal void RetireChain(MatchChainWriter chain)
        {
            if(!chain.OwnedBy(this)) throw new InvalidOperationException("Foreign recording spool.");
            chain.Dispose();
            if(chain.CreatedPath is not string path) return;
            CheckRecordingPath(path);
            File.Delete(path);
        }

        internal sealed class InsufficientSpace : IOException
        {
            internal InsufficientSpace() : base("Not enough space to save this match.") { }
        }

        internal static long? Available(string folder)
        {
            // Some filesystems cannot report free space. The checked write
            // remains authoritative even when a preflight succeeds.
            try { return new DriveInfo(folder).AvailableFreeSpace; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
                or ArgumentException or System.Security.SecurityException) { return null; }
        }

        // Save slots and developer recordings use one append-only commit.
        // A crash can leave a .partial. A caught failure is quarantined
        // beside it, outside menu and rotation patterns. Never replace an
        // existing path or clean up another writer's interrupted attempt.
        internal static void WriteNew(string path, long expected, long? available, Action<BinaryWriter> write)
        {
            if (available < expected) throw new InsufficientSpace();
            if (File.Exists(path)) throw new IOException("This recording already exists.");
            string pending = path + ".partial";
            var stream = CreateFile(pending);
            try
            {
                using (stream)
                using (var writer = new BinaryWriter(stream))
                {
                    write(writer);
                    writer.Flush();
                    if (stream.Length != expected) throw new IOException("Incomplete match write.");
#if !CROSSING_MAC_FILE
                    stream.Flush(true);
#endif
                }
#if CROSSING_MAC_FILE
                if(CrossingPrivatePublish(pending,path)!=0) throw new IOException("Cannot publish the private recording.");
#else
                File.Move(pending, path);
#endif
            }
            catch
            {
                try { File.Move(pending, path + ".failed-" + Guid.NewGuid().ToString("N")); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                { } // An unmovable partial still cannot be opened as a match.
                throw;
            }
        }

#if CROSSING_MAC_FILE
        [System.Runtime.InteropServices.DllImport("CrossingWindow")]
        private static extern int CrossingPrivatePublish(string pending,string path);
#endif

        public MatchEntry Store(string title,MatchTimeline frozen,IReadOnlyList<PlanRow>? draft=null) =>
            Store(title,(frozen??throw new ArgumentNullException(nameof(frozen))).Export(),draft);

        public MatchEntry Store(string title, RecordedMatch match, IReadOnlyList<PlanRow>? draft = null) =>
            Store(title,match,draft,null);

        internal MatchEntry Store(string title,FrozenMatchChain match,IReadOnlyList<PlanRow>? draft=null,
            RidgeMap? checkpointTerrain=null)
        {
            RequireOrigin(match.Tail.Staged);
            using var body=match.Prepare();
            return Store(title,body,match.StartTick,draft,checkpointTerrain);
        }

        // The local host captures the prefix and terrain together. Reuse
        // only the immutable survey and still reconstruct and verify the cut.
        internal MatchEntry StoreOwnerPrefix(string title, MatchTimeline frozen, IReadOnlyList<PlanRow>? draft,
            RidgeMap checkpointTerrain) => Store(title,frozen.Export(),draft,
                checkpointTerrain ?? throw new ArgumentNullException(nameof(checkpointTerrain)));

        private MatchEntry Store(string title, RecordedMatch match, IReadOnlyList<PlanRow>? draft, RidgeMap? checkpointTerrain)
        {
            if (match == null) throw new ArgumentNullException(nameof(match));
            RequireOrigin(match.Staged);
            using var body=new PreparedMatchChain(default,match);
            return Store(title,body,match.StartTick,draft,checkpointTerrain);
        }

        private MatchEntry Store(string title,PreparedMatchChain body,int startTick,
            IReadOnlyList<PlanRow>? draft,RidgeMap? checkpointTerrain)
        {
            var match=body.Tail;
            RequireOrigin(match.Staged);
            MatchStream.Check(match.Scale.PhysicalRevision == scale.PhysicalRevision, "Incompatible library physical profile.");
            if (!ValidTitle(title)) throw new ArgumentException("Choose a short, single-line match title.", nameof(title));
            // Describe seeks from the last checkpoint. Check the same headers
            // the file reader will require before writing an in-memory match.
            Duel.CheckpointIdentity opening=default;
            foreach (var mark in match.Marks)
                if (mark.HasState)
                    MatchStream.Check(mark.Inspect(scale,null,ref opening)==match.StateVersion &&
                        opening.Speed==match.GuardSpeedMmPerSecond,
                        "Incompatible checkpoint in match.");
            var end=match.Timeline.Open(match.Timeline.At(match.EndTick),checkpointTerrain).VerifiedGame;
            var entry = Describe(Guid.NewGuid().ToString("N"),title,DateTime.UtcNow,end,startTick,draft);
            byte[] header=Header(entry,body,match);
            EnsureFolder();
            string path = Path.Combine(Folder, entry.Id + Extension);
            WriteNew(path, checked(sizeof(int) + header.Length + DigestSize + body.Length), freeSpace(Folder), writer =>
            {
                writer.Write(header.Length);
                writer.Write(header);
                writer.Write(MatchRecording.Fingerprint(header));
                body.Write(writer);
            });
            return entry;
        }

        private void EnsureFolder()
        {
            var directory=new DirectoryInfo(Folder);
            if(Exists(directory)) return;
            CreateFolder();
            if(!Exists(directory)) throw new DirectoryNotFoundException();
        }

        private static byte[] SummaryBytes(BinaryReader file)
        {
            int size = file.ReadInt32();
            MatchStream.Check(size > 0 && size <= HeaderLimit, "Invalid library header length.");
            byte[] header = file.ReadBytes(size);
            MatchStream.Check(header.Length == size &&
                MatchRecording.Fingerprint(header).SequenceEqual(file.ReadBytes(DigestSize)), "Damaged match summary.");
            return header;
        }

        private MatchEntry ReadHeader(BinaryReader file, string id, out long length, out byte[] digest)
        {
            using var data = new BinaryReader(new MemoryStream(SummaryBytes(file), false));
            MatchStream.Check(data.ReadInt32() == StorageMagic, "Unknown match library format.");
            MatchStream.Check(data.ReadInt32() == FormatVersion, "Incompatible match. Open with its original game version.");
            int revision = data.ReadInt32();
            int archive = data.ReadInt32();
            MatchStream.Check(revision == RecordedMatch.GameRevision && archive == MatchChain.Version &&
                data.ReadInt32() == Duel.SimulationVersion && data.ReadInt32() == Duel.StateFormat &&
                data.ReadInt32() == RidgeConfig.Version && data.ReadInt32() == RidgeMap.Version &&
                data.ReadInt32() == Duel.Rate, "Incompatible saved match.");
            var io = new MatchStream(data);
            io.Physical(scale);
            int speed=Duel.TransitProfile(io,scale);
            bool paired = io.Flag();
            int seats = io.Count(0, RidgeCapacity.Participants);
            MatchStream.Check(data.ReadBytes(16).SequenceEqual(new Guid(id).ToByteArray()), "Incorrect match identifier.");
            long ticks = data.ReadInt64();
            MatchStream.Check(ticks > 0 && ticks <= DateTime.MaxValue.Ticks, "Invalid match date.");
            length = data.ReadInt64();
            MatchStream.Check(length > 0 &&
                file.BaseStream.Length - file.BaseStream.Position == length, "Invalid saved match length.");
            digest = data.ReadBytes(DigestSize);
            var west = (Side)io.Byte();
            bool solo = io.Flag(), audience = io.Flag();
            int start = io.Number(), end = io.Number(), winner = Duel.SavedWinner(io, default, seats);
            string board = data.ReadUInt32().ToString("X8", CultureInfo.InvariantCulture);
            var draft = PlanRow.Read(data);
            string title;
            try { title = Utf8.GetString(data.ReadBytes((int)(data.BaseStream.Length - data.BaseStream.Position))); }
            catch (DecoderFallbackException e) { throw new InvalidDataException("Invalid match title encoding.", e); }
            MatchStream.Check(ValidTitle(title), "Invalid match title.");
            return new MatchEntry(id, title, new DateTime(ticks, DateTimeKind.Utc), board, west, start, end, winner,
                solo, audience, draft, seats, paired,speed);
        }

        private static BinaryReader Open(string path)
        {
            CheckPath(path, false);
            return new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1));
        }

        public MatchEntry[] List()
        {
            if (!Exists(new DirectoryInfo(Folder))) return Array.Empty<MatchEntry>();
            var entries = new List<MatchEntry>();
            foreach (string path in Directory.EnumerateFiles(Folder, "*" + Extension))
            {
                string id = Path.GetFileNameWithoutExtension(path);
                if (!ValidId(id) || !path.EndsWith(Extension, StringComparison.Ordinal)) continue;
                try
                {
                    using var reader = Open(path);
                    entries.Add(ReadHeader(reader, id, out _, out _));
                }
                catch (InvalidDataException e) { entries.Add(new MatchEntry(id, e.Message)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                { entries.Add(new MatchEntry(id, "Cannot read the saved match summary.")); }
            }
            return entries.OrderByDescending(e => e.CreatedUtc).ThenBy(e => e.Id, StringComparer.Ordinal).ToArray();
        }

        public RecordedMatch Read(string id) => Read(id, out _);

        internal RecordedMatch Read(string id, out MatchCursor verified)
        {
            using var chain=OpenPlayback(id,atEnd:true);
            MatchStream.Check(chain.SegmentCount==1,"Use indexed playback for a multi-segment match.");
            verified=chain.SegmentCursor;
            return chain.CurrentSegment;
        }

        internal MatchChainPlayback OpenPlayback(string id,bool atEnd=false)
        {
            if (!ValidId(id)) throw new ArgumentException("Invalid match identifier.", nameof(id));
            if (!Exists(new DirectoryInfo(Folder))) throw new DirectoryNotFoundException();
            var file=Open(Path.Combine(Folder,id+Extension));
            try
            {
                var entry=ReadHeader(file,id,out _,out byte[] digest);
                var chain=new MatchChainPlayback(file.BaseStream,scale,atEnd:true,staged:PressureFixture);
                MatchStream.Check(chain.IsSealedFile && chain.Complete && chain.Seal.AsSpan().SequenceEqual(digest),"Damaged saved match.");
                var actual=Describe(id,entry.Title,entry.CreatedUtc,chain.Game,chain.StartTick,entry.Draft);
                MatchStream.Check(entry.StartTick==actual.StartTick && entry.EndTick==actual.EndTick &&
                    entry.Winner==actual.Winner && entry.Solo==actual.Solo && entry.CanWatchAll==actual.CanWatchAll &&
                    entry.SeatCount==actual.SeatCount && entry.Paired==actual.Paired &&
                    entry.GuardSpeedMmPerSecond==actual.GuardSpeedMmPerSecond &&
                    entry.Board==actual.Board && entry.West==actual.West,"Match summary disagrees with its recording.");
                if(!atEnd) chain.Seek(chain.StartTick);
                return chain;
            }
            catch { file.Dispose(); throw; }
        }
    }
}
