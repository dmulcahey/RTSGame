#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Same private request frame as DuelSession. Exercise the production
        // reader, freeze, writer, owner replies and teardown without a socket
        // or changing another test's console or filesystem settings.
        private static BinaryReader SaveRequest(string root, string title, long through = 0)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write(DuelSession.LibraryPipeVersion);
            writer.Write(root);
            writer.Write((byte)Side.Custodians);
            writer.Write("");
            writer.Write(-1);
            writer.Write(-1);
            writer.Write(through);
            writer.Write(title);
            writer.Write(PlanRow.Encode(null));
            return new BinaryReader(new MemoryStream(bytes.ToArray(), false));
        }

        private sealed class SaveReply : StringWriter
        {
            internal volatile bool Received;
            public override void WriteLine(string? value)
            {
                base.WriteLine(value);
                Received = true;
            }
        }

        private static Duel StorageGame() => new Duel(Arena.Ridge, Side.Custodians, Side.FarShore,
            RidgeConfig.Standard, true, RidgeMap.Generate(68231), 7);

        private static void OpenStorageGame(Duel game)
        {
            Require(game.Apply(0,Ready) && game.Apply(1,Ready), "Unable to start recorded solo game");
            game.Step();
        }

        internal static void MatchStorageChecks()
        {
            var temp = Directory.CreateTempSubdirectory("crossing-write-");
            try
            {
                string root = PhysicalFolder(temp), folder = Path.Combine(root,"library");
                var game = StorageGame();
                using var record = game.Record(30,10,true);
                OpenStorageGame(game);
                Order(game,0,Maneuver.Pause,1);
                var library = new MatchLibrary(folder);
                var first = library.Store("Original",record.Capture());
                string original = Directory.GetFiles(folder).Single();
                byte[] prior = File.ReadAllBytes(original);

                void Preserved()
                {
                    Require(prior.SequenceEqual(File.ReadAllBytes(original)) &&
                        library.List().Single().Id == first.Id, "Changed the last valid slot");
                    library.Read(first.Id).Verify();
                }

                string path = Path.Combine(folder,Guid.NewGuid().ToString("N")+".crossing-match");
                foreach (bool crash in new[]{true,false})
                {
                    try
                    {
                        MatchLibrary.WriteNew(path, prior.Length, prior.Length, writer => {
                            writer.Write(prior,0,64);
                            if (crash) throw new IOException("Interrupted write");
                        });
                        throw new InvalidOperationException("Published a short write");
                    }
                    catch (IOException) { }
                    Require(!File.Exists(path) && !File.Exists(path+".partial"), "Incomplete match exposed");
                    Preserved();
                }
                var failed = Directory.GetFiles(folder,"*.failed-*");
                Require(failed.Length == 2 && failed.All(f=>File.ReadAllBytes(f).SequenceEqual(prior.Take(64))),
                    "Lost failed attempts");
                File.WriteAllBytes(path+".partial",prior[..32]);
                try { HostRecordings.WriteNew(path,prior); throw new InvalidOperationException("Overwrote interrupted attempt"); }
                catch (IOException) { }
                Require(File.ReadAllBytes(path+".partial").SequenceEqual(prior.Take(32)), "Changed prior partial");
                Preserved();

                var responses = new SaveReply();
                var notices = new StringWriter();
                using (var source = SaveRequest(folder,"No room"))
                using (var owner = new HostLibrary(true,source,responses,notices,_=>0))
                {
                    owner.Observe(record);
                    Require(SpinWait.SpinUntil(() => {
                        owner.Poll(game,0);
                        return responses.Received;
                    },5000), "No owner reply after storage failure");
                }
                Require(responses.ToString().Trim() == "SPACE" && notices.ToString().Length == 0,
                    "Missing private low-storage reply");
                Preserved();

                // An unavailable player library must not suppress a completed
                // developer capture or prevent the ordinary terminal result.
                var completed = StorageGame();
                string developer = Path.Combine(root,"developer");
                bool attempted = false;
                using (var source = SaveRequest(folder,"Unused",long.MaxValue))
                using (var owner = new HostLibrary(true,source,new StringWriter(),notices,_=>{attempted=true;return 0;}))
                {
                    using (new HostRecordings(developer,completed,owner))
                    {
                        OpenStorageGame(completed);
                        Order(completed,0,Maneuver.Concede,0);
                    }
                    Require(!attempted && completed.View(0).Winner == 1, "Player write preceded terminal report");
                }
                string file = Directory.GetFiles(Path.Combine(developer,"completed"),"*.rcm").Single();
                var outcome = RecordedMatch.Decode(File.ReadAllBytes(file));
                outcome.Verify();
                Require(attempted && completed.Winner == 1 && outcome.Fork(outcome.EndTick).Winner == completed.Winner &&
                    notices.ToString().Trim() == DuelSession.ReplayUnavailable, "Failed write blocked completion");
                Preserved();

                // Hold an admitted write after the synchronous freeze. The
                // task must use the captured clock and private draft even
                // though the simulation can continue before it drains.
                using var writing = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                using var request = SaveRequest(folder,"After recovery",3);
                var reply = new SaveReply();
                var writerOwner = new HostLibrary(true,request,reply,notices,_ => {
                    writing.Set();
                    if (!release.Wait(10000)) throw new IOException("Delayed write timeout");
                    return long.MaxValue;
                });
                try
                {
                    writerOwner.Observe(record);
                    int frozen = record.CapturedBytes;
                    for (int i=0;i<2*3600*Duel.Rate;i++) writerOwner.Poll(game,2);
                    Require(game.Paused && game.Tick==1 && record.CapturedBytes==frozen && !writing.IsSet,
                        "Long pause grew the recording or crossed the pending order");
                    Require(SpinWait.SpinUntil(()=>{writerOwner.Poll(game,3);return writing.IsSet;},5000),
                        "Writer did not start");
                    Preserved();
                    Order(game,0,Maneuver.Pause,0);
                    game.Step();
                    Require(game.Tick==2 && !game.Paused && reply.ToString()=="", "Writer blocked simulation");
                }
                finally
                {
                    release.Set();
                    writerOwner.Dispose();
                }
                var slot = library.List().Single(row=>row.Id!=first.Id);
                var saved = library.Read(slot.Id);
                Require(reply.ToString().Trim()=="SAVED" && saved.EndTick==1 && saved.Fork(1).Paused &&
                    prior.SequenceEqual(File.ReadAllBytes(original)), "Pending write lost or used a later clock");
                Console.WriteLine("PASS storage refusal, interrupted and short writes, preserved prior and failed attempts, " +
                    "216000 held polls, failed library with independent completion, delayed save and teardown");
            }
            finally { temp.Delete(true); }
        }

        internal static void MatchStorageLimits()
        {
            var temp = Directory.CreateTempSubdirectory("crossing-size-");
            try
            {
                var game = StorageGame();
                using var record = game.Record(1,1,true);
                Require(record.ProjectedTicks == null, "Predicted unknown recording growth");
                OpenStorageGame(game);
                string folder = PhysicalFolder(temp);
                using var request = SaveRequest(folder,"Position after full",1);
                var reply = new SaveReply();
                var notices = new StringWriter();
                using var owner = new HostLibrary(true,request,reply,notices);
                owner.Observe(record);
                while (game.Recording != null && !record.NearLimit && game.Tick < 100000 && game.Winner == -1)
                {
                    if (game.Tick % 90 == 1)
                    {
                        var worker = Own(game,0,Hull.Worker);
                        Order(game,0,Maneuver.March,worker.Id,worker.X + (game.Tick%180==1 ? 1100 : -1100),worker.Y);
                    }
                    game.Step();
                }
                if (game.Recording == null || !record.NearLimit)
                    throw Scenario.Timeout(game, $"Expected warning before byte limit, {record.CapturedBytes} bytes, {record.Error}");
                owner.Poll(game,0);
                Require(notices.ToString().Trim()==DuelSession.RecordingLow && record.ProjectedTicks <= 3 &&
                    record.RemainingEntries > 500000, "Byte pressure misattributed to entry growth");
                var save = HostLibrary.Freeze(game);
                var original = owner.Library.Store("Near limit",save);
                var old = owner.Library.Read(original.Id);
                Require(old.FinalFingerprint == save.FinalFingerprint &&
                    old.Fork(old.EndTick).SaveState().SequenceEqual(game.SaveState()), "Pressure save drift");
                string stored = Directory.GetFiles(folder).Single();
                byte[] pin = MatchRecording.Fingerprint(File.ReadAllBytes(stored));
                for (int n=0; n<10 && game.Recording!=null; n++) game.Step();
                owner.Poll(game,0);
                Require(record.Error?.Contains("byte limit")==true && game.Recording==null &&
                    record.LastSealedTick==game.Tick-1 && record.LastCheckpoint==record.LastSealedTick &&
                    record.RemainingBytes < game.SaveState().Length + RecordedMatch.MarkBytes &&
                    record.RemainingEntries>500000 && record.ProjectedTicks==0 &&
                    notices.ToString().Contains(DuelSession.RecordingStopped), "Wrong exhaustion cause or prefix");
                var prefix = record.LastValid();
                prefix.Verify();
                Require(prefix.EndTick==record.LastSealedTick && prefix.InputCount==record.LastSealedInput,
                    "Unsealed operations survived exhaustion");
                int after = game.Tick;
                game.Step();
                Require(game.Tick==after+1, "Byte limit stopped play");
                Require(SpinWait.SpinUntil(()=>{owner.Poll(game,1);return reply.Received;},10000),
                    "Position save did not finish");
                owner.Dispose();
                var slot = owner.Library.List().Single(row=>row.Id!=original.Id);
                var current = owner.Library.Read(slot.Id);
                current.Verify();
                Require(reply.ToString().Trim()=="POSITION" && current.StartTick==game.Tick &&
                    current.EndTick==game.Tick && current.InputCount==0 && current.Fork(game.Tick).SaveState().SequenceEqual(game.SaveState()) &&
                    pin.SequenceEqual(MatchRecording.Fingerprint(File.ReadAllBytes(stored))), "Invented history or changed prior");
                Console.WriteLine($"PASS {RecordedMatch.MaximumBytes} byte limit, {record.CapturedBytes} captured bytes, " +
                    $"{record.RemainingBytes} spare after terminal reserve, sealed {prefix.EndTick}/{prefix.InputCount}, " +
                    $"current {current.StartTick}/0, pressure save and recovered position");
            }
            finally { temp.Delete(true); }
        }
    }
}
