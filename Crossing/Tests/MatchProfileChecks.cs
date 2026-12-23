#nullable enable
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void RejectRecording(Action attempt, string label)
        {
            try { attempt(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Accepted " + label);
        }

        internal static void MatchProfileChecks()
        {
            ProfileGangway();
            var baseline = RidgeScale.Default;
            var profile = RidgeCapacity.Resolve(80,45);
            var physical = baseline.With(new RidgeScaleEdit("CU-Base", width:16010)).WithProfile(profile);
            var fit = new RidgeScaleFit("CU-Base/gun", "Elevation", "Muzzle", RidgeFitPolicy.Battery, 300, null, null);
            var cosmetic = physical.WithFits(fit);
            Require(physical.PhysicalRevision == cosmetic.PhysicalRevision &&
                physical.PresentationRevision != cosmetic.PresentationRevision, "Cosmetics changed physical identity");
            var survey = RidgeMap.Generate(68231);
            Duel Start(RidgeScaleSnapshot scale, bool scaled = true) => new Duel(Arena.Ridge, Side.Custodians,
                Side.FarShore, scaled ? RidgeConfig.Standard : RidgeConfig.Default, true, survey.WithScale(scale), 7, worldScale:scaled);
            byte[] Original(bool scaled)
            {
                using var old = Start(baseline, scaled).Record();
                return old.Capture().Encode();
            }
            var v2 = Original(false);
            var v3 = Original(true);

            var game = Start(physical);
            using var record = game.Record(1, 1, watch:true);
            var opening = game.View(0);
            var hq = RidgeHomestead.FoundingHQ(opening,0)!;
            int heading = new[]{137,31,3599}.First(h => RidgeHomestead.Survey(opening,hq.X,hq.Y,h).Allowed);
            Require(game.Apply(0,new Directive(Maneuver.FoundHome,0,hq.X,hq.Y,heading)) &&
                game.Apply(0,Ready) && game.Apply(1,Ready), "Profile deployment");
            game.Step();
            var worker = game.View(0).Units.First(c => c.Seat == 0 && c.Kind == Hull.Worker);
            var march = new Directive(Maneuver.March,worker.Id,worker.X+2100,worker.Y,183,OrderFlags.Direct|OrderFlags.Exact);
            var tail = new Directive(Maneuver.March,worker.Id,worker.X,worker.Y,3599,OrderFlags.Cautious|OrderFlags.Append);
            Require(game.Apply(0,march) && game.Apply(0,tail), "Profile queue");
            Require(game.Apply(0,new Directive(Maneuver.Train,hq.Id,(int)Hull.Worker),out var paid) && paid.Ticket > 0,
                "Profile order identities");
            Order(game,0,Maneuver.Pause,1);
            int held = record.InputCount;
            var paused = record.Capture();
            Order(game,0,Maneuver.Step,0);
            byte[] state = game.SaveState();
            var bytes = record.Capture().Encode();
            var match = RecordedMatch.Decode(bytes,cosmetic,game.Config);
            Require(match.SourceVersion == 4 && match.StateVersion == 3 && match.WorldScale &&
                match.Encode().SequenceEqual(bytes) && match.InputCount == held+1, "Profile archive contract");
            match.Verify();
            var before = match.Fork(1,held);
            var after = match.Fork(1,held+1);
            Require(before.Paused && !before.StepPending && after.StepPending && after.Scale == cosmetic &&
                state.SequenceEqual(after.SaveState()) && after.Operation < game.Operation &&
                after.Config.Equals(game.Config) && after.Config.Capacity == profile.Mobile, "Paused applied boundary");
            var view = after.View(0);
            var site = view.Layout.Structures.Single(s => s.Id == hq.Id);
            Require(site.Scale == cosmetic && site.LocalHalfX == physical.Site(Hull.Base).HalfX &&
                site.LocalHalfY == physical.Site(Hull.Base).HalfY && site.Heading == heading &&
                view.Units.Single(c => c.Id == worker.Id).Orders.Single().Equals(tail) &&
                view.Units.Single(c => c.Id == hq.Id).Jobs.Single().Id == paid.Ticket, "Rotated footprint, job or queue changed");
            Require(SeatPacket(after.View(0)).SequenceEqual(SeatPacket(game.View(0))), "Solo seat mismatch");
            RejectRecording(() => SeatPacket(after.View(1)), "solo AI as a live seat");
            var watch = new RidgeWatch(match);
            watch.Seek(1,held);
            Require(!watch.WatchFixture.StepPending && watch.Display(RidgeWatch.All).PublicAudience, "Watch before step");
            watch.Seek(1,held+1);
            Require(watch.WatchFixture.StepPending && watch.WatchFixture.Scale == cosmetic, "Watch after step");
            using (var continuation = after.Continue(match))
            {
                after.Step();
                Require(after.Tick == 2 && after.Paused, "Lost pending step");
                continuation.Capture().Verify();
            }
            match.VerifiedPrefix().Verify();
            match.Window(1,1,held,held+1).Verify();

            var ai = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, RidgeConfig.Standard,
                false, survey.WithScale(physical), 7);
            using (var trace = ai.Record(12,5,true))
            {
                for (int i=0;i<90;i++) ai.WatchTick();
                var played = RecordedMatch.Decode(trace.Capture().Encode(),physical);
                var replay = new RidgeWatch(played);
                replay.Seek(played.EndTick);
                foreach (int seat in new[]{0,1})
                    Require(SeatPacket(replay.Observe(seat)).SequenceEqual(SeatPacket(ai.View(seat))), "Seat mismatch");
                foreach (string mode in new[]{"recorded","both"})
                {
                    var fork = ScenarioCommand.Branch(played,30,-1,60,mode);
                    fork.Verify();
                    Require(fork.FinalFingerprint == played.FinalFingerprint &&
                        fork.Scale == physical && fork.InputCount > 0, "Profile branch " + mode);
                }
            }
            var temp = Directory.CreateTempSubdirectory("crossing-profile-");
            try
            {
                string root = PhysicalFolder(temp);
                var saves = new MatchLibrary(root, physical);
                var draft = new PlanRow { Revision = game.ConfigRevision };
                draft.Orders.Add(march);
                var a = saves.Store("Before", paused, new[]{draft});
                draft.Orders[0] = tail;
                var b = saves.Store("After", match, new[]{draft});
                var reopened = new MatchLibrary(root, cosmetic);
                foreach (var row in reopened.List())
                {
                    var saved = reopened.Read(row.Id);
                    Require((row.Id == a.Id || row.Id == b.Id) &&
                        row.Draft.Single().Orders.Single().Equals(row.Id == a.Id ? march : tail) &&
                        saved.EndTick == 1 && saved.InputCount == (row.Id == a.Id ? held : held+1) &&
                        saved.Fork(1).StepPending == (row.Id == b.Id), "Draft crossed operation boundary");
                }
                var incompatible = new MatchLibrary(root);
                Require(incompatible.List().Length == 2 && incompatible.List().All(row => !row.CanResume && !row.CanWatch),
                    "Offered incompatible profile");
                RejectRecording(() => incompatible.Read(a.Id), "wrong save profile");
                RejectRecording(() => incompatible.Store("Wrong",match), "wrong storage profile");
                draft.Orders.Clear();
                draft.Orders.AddRange(Enumerable.Repeat(march,profile.PlanBudget+1));
                RejectRecording(() => saves.Store("Oversized",match,new[]{draft}), "oversized local draft");
                Require(saves.List().Length == 2 && saves.Read(b.Id).Encode().SequenceEqual(bytes), "Changed prior save");
            }
            finally { temp.Delete(true); }
            RejectRecording(() => Duel.RestoreState(state), "implicit physical profile");
            RejectRecording(() => RecordedMatch.Decode(bytes), "implicit archive profile");
            RejectRecording(() => RecordedMatch.Decode(bytes,baseline.WithProfile(profile)), "different dimensions");
            RejectRecording(() => RecordedMatch.Decode(bytes,physical.WithProfile(RidgeCapacity.Default)), "different capacity");
            RejectRecording(() => RecordedMatch.Decode(bytes,physical,RidgeConfig.Standard), "different opening rules");
            // Corrupt a later state and recompute its outer hashes. A valid
            // envelope must not allow a reader to skip a bad checkpoint.
            foreach (int offset in new[]{4, 5*sizeof(int), 5*sizeof(int)+physical.PhysicalRevision.Length+3*sizeof(int)+
                2+sizeof(int)+RidgeConfig.Count*sizeof(int)})
            {
                var fault = RecordedMatch.Decode(bytes,physical);
                int index = Array.FindLastIndex(fault.Marks,m=>m.State != null);
                var old = fault.Marks[index];
                var bad = old.State!.ToArray();
                bad[offset] ^= 1;
                fault.Marks[index] = new MatchMark(old.Tick,old.Applied,MatchRecording.Fingerprint(bad),bad);
                RejectRecording(() => RecordedMatch.Decode(fault.Encode(),physical), "incompatible later checkpoint at " + offset);
            }
            for (int version=2;version<=3;++version)
            {
                var original = version == 2 ? v2 : v3;
                RejectRecording(() => RecordedMatch.Decode(original,physical), "old bytes under new profile");
                var verified = RecordedMatch.Decode(original,baseline.WithFits(fit));
                verified.Verify();
                Require(verified.SourceVersion == version && verified.StateVersion == (version == 3 ? 2 : 1) &&
                    verified.WorldScale == (version == 3) && verified.Encode().SequenceEqual(original), "Profile writer changed");
            }
            OriginalArchiveChecks(v2);
            Console.WriteLine($"PASS offline v1 upgrade and current v2–v4, profile {physical.PhysicalRevision}, {profile.Identity}, " +
                $"rules {game.Config.Digest}, tick 1/{held}–{held+1}, ticket {paid.Ticket}, physical rollback");
        }

        private static void OriginalArchiveChecks(byte[] unscaled)
        {
            // Remove exactly the v2 revision and inherited-origin fields
            // from a fresh unscaled opening. Keep its original verification marks.
            const int header = 8 * sizeof(int), digest = 32, added = sizeof(int) + 1;
            using var source = new MemoryStream(unscaled, header, unscaled.Length - header - digest);
            using var raw = new MemoryStream();
            using (var expand = new DeflateStream(source, CompressionMode.Decompress)) expand.CopyTo(raw);
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            writer.Write(unscaled, 0, sizeof(int));
            writer.Write(1);
            writer.Write(unscaled, 2 * sizeof(int), header - 3 * sizeof(int));
            writer.Write((int)raw.Length - added);
            raw.Position = added;
            using (var compress = new DeflateStream(buffer, CompressionLevel.Fastest, true)) raw.CopyTo(compress);
            writer.Write(MatchRecording.Fingerprint(buffer.ToArray()));
            byte[] original = buffer.ToArray(), retained = original.ToArray();
            RejectRecording(() => RecordedMatch.Decode(original), "retired archive v1 at runtime");
            var imported = ScenarioArchive.VerifiedCopy(original, out var converted);
            Require(imported.SourceVersion == 2 && converted.SequenceEqual(unscaled) &&
                original.SequenceEqual(retained), "Original scenario history or marks changed");
            var current = ScenarioArchive.VerifiedCopy(converted, out var same);
            Require(ReferenceEquals(same, converted) && current.FinalFingerprint == imported.FinalFingerprint,
                "Rebuilt an unchanged source or lost its verified outcome");
            original[^1] ^= 1;
            RejectRecording(() => RecordedMatch.ReadScenario(original), "damaged historical archive");
            retained[4] = 9;
            RejectRecording(() => RecordedMatch.ReadScenario(retained), "undeclared archive conversion");
        }

        // Use the same staged harbor and production boarding operation as
        // ScaleSea. On this longer ferry the first berth lies beyond the old
        // maximum, so checking a restored passenger against Default would fail.
        private static void ProfileGangway()
        {
            var scale = RidgeScale.Resolve(new RidgeScaleEdit("FS-Ferry", depth:18000));
            var chart = RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds().WithCoast().WithScale(scale);
            var game = PortTrial(chart,0,4);
            var map = game.View(0).Layout;
            int x = RidgeLayout.OriginX - 18237;
            ShoreSite Beach()
            {
                foreach (var edge in map.Coast!.Shores)
                    if (edge.Region == 0 && edge.DY == -1 && x >= edge.X && x <= edge.X + edge.Length &&
                        RidgeFleet.TryLanding(map,x,edge.Y,out var location)) return location;
                throw new InvalidOperationException("Profile landing");
            }
            var beach = Beach();
            int ship = game.StageEstuary(0,Hull.Ferry,beach.LandingBerth);
            int actor = Own(game,0,Hull.Lead).Id;
            game.StageReach(actor,beach.At(-5000));
            Order(game,0,Maneuver.Shelter,actor,ship);
            Until(game,350,()=>game.View(0).Residents.Any(r=>r.Id==actor && r.Ramp>0),"Long profile ramp");
            var bytes = game.SaveState();
            var copy = Duel.RestoreState(bytes,scale);
            var restored = copy.View(0);
            int ramp = restored.Residents.Single(r=>r.Id==actor).Ramp;
            Require(ramp > RidgeGangway.Length(restored.Own,0) && ramp == RidgeGangway.Length(restored.Own,0,scale) &&
                restored.HomeWorks.Scale == scale && bytes.SequenceEqual(copy.SaveState()), "Saved berth, ramp or campus changed");
            game.Step();
            copy.Step();
            Require(copy.SaveState().SequenceEqual(game.SaveState()), "Profile boarding diverged");
        }

        private static string PhysicalFolder(DirectoryInfo folder) => folder.LinkTarget != null ?
            folder.ResolveLinkTarget(true)!.FullName : folder.Parent == null ? folder.FullName :
            Path.Combine(PhysicalFolder(folder.Parent),folder.Name);
    }
}
