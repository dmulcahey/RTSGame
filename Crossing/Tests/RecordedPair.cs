#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crossing;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Only test assemblies can observe construction of the default.
        internal static bool ReferenceCreated => reference.IsValueCreated;
    }

    public static partial class Battlefield
    {
        private sealed class ScoutTrailTrace
        {
            internal readonly RidgeMap Land;
            internal readonly (int X,int Y) Start,Goal;
            internal int CachedCuts,CachedStops;
            internal ScoutTrailTrace(RidgeMap land,(int X,int Y) start,(int X,int Y) goal)
            { Land=land; Start=start; Goal=goal; }
        }

        [ThreadStatic] private static ScoutTrailTrace? scoutTrail;

        internal static void DescribeScoutTrail(RidgeMap land,(int X,int Y) start,(int X,int Y) goal,Action test)
        {
            var previous=scoutTrail;
            var trace=new ScoutTrailTrace(land,start,goal);
            scoutTrail=trace;
            try { test(); }
            finally
            {
                scoutTrail=previous;
                Console.WriteLine($"SCOUT search reused lattice cuts={trace.CachedCuts}, terminal stops={trace.CachedStops}");
            }
        }

        private static bool TracedTrail(double sx,double sy,double tx,double ty,bool reverse=false) =>
            scoutTrail is { } trace && (sx,sy)==(reverse ? trace.Goal : trace.Start) &&
            (tx,ty)==(reverse ? trace.Start : trace.Goal);

        static partial void RepeatedStop() { if(scoutTrail is { } trace) trace.CachedStops++; }

        static partial void LatticeCut(bool reverse,bool paired,bool reused)
        {
            if(reused && scoutTrail is { } trace) trace.CachedCuts++;
        }

        static partial void TrailFrontier(double sx,double sy,double tx,double ty,bool reverse,int pitch,int limit,
            TrailPoint[] points,int count,bool full,bool closed)
        {
            if(!TracedTrail(sx,sy,tx,ty,reverse)) return;
            int left=points[0].X,right=left,top=points[0].Y,bottom=top,closest=0;
            double nearest=double.PositiveInfinity;
            for(int i=0;i<count;i++)
            {
                ref var p=ref points[i];
                left=Math.Min(left,p.X); right=Math.Max(right,p.X);
                top=Math.Min(top,p.Y); bottom=Math.Max(bottom,p.Y);
                double distance=Length(tx-p.X,ty-p.Y);
                if(distance<nearest) { nearest=distance; closest=i; }
            }
            Console.WriteLine($"SCOUT frontier reverse={reverse} pitch={pitch} cells={count}/{limit} full={full} closedEnd={closed} " +
                $"bounds={left},{top}..{right},{bottom} closest={points[closest].X},{points[closest].Y} remainingMm={nearest:F0}");
            if(pitch==RidgeMap.AccessPitch && limit==2*TrailSide)
            {
                var land=scoutTrail!.Land;
                var portals=land.ConvoyWalls(Hull.Scout).Portals;
                if(portals!=null)
                    foreach(ref readonly var leg in portals.Forward)
                        if(leg.Turns) Console.WriteLine($"SCOUT landing reverse={reverse} span={leg.Span} " +
                            $"{leg.From.Turn} tie={Tie(leg.From.Turn)} {leg.To.Turn} tie={Tie(leg.To.Turn)}");

                (int X,int Y)? Tie((int X,int Y) turn)
                {
                    const int reach=1<<RidgeTileRanges.Shift;
                    (int X,int Y)? tie=null;
                    double best=double.PositiveInfinity;
                    for(int i=1;i<count;i++)
                    {
                        ref var p=ref points[i];
                        int dx=turn.X-p.X,dy=turn.Y-p.Y;
                        if(Math.Abs(dx)>reach || Math.Abs(dy)>reach) continue;
                        double distance=Length(dx,dy);
                        if(distance>=best) continue;
                        bool clear=reverse ? RidgeConvoy.Clear(land,Hull.Scout,turn.X,turn.Y,p.X,p.Y) :
                            RidgeConvoy.Clear(land,Hull.Scout,p.X,p.Y,turn.X,turn.Y);
                        if(clear) { tie=(p.X,p.Y); best=distance; }
                    }
                    return tie;
                }
            }
        }

        static partial void TrailJoined(double sx,double sy,double tx,double ty,bool found,bool full,int matched)
        {
            if(TracedTrail(sx,sy,tx,ty)) Console.WriteLine($"SCOUT opposing join found={found} reverseFull={full} match={matched}");
        }

        static partial void TrailPortal(double sx,double sy,int tx,int ty,int span,(int X,int Y) from,
            (int X,int Y) to,bool deck,RouteResolution? entry,RouteResolution? exit)
        {
            if(TracedTrail(sx,sy,tx,ty))
                Console.WriteLine($"SCOUT portal {span} {from}->{to} deckClear={deck} entry={entry} exit={exit}");
        }
    }

    public static partial class DuelChecks
    {
        // Cover a disjoint travel band, a remote harbour district and a
        // service approach that used to cut the district off from both
        // decks. On 1801307233 the east Patrol blocked the folded
        // shop. Start with the host's actual roll, never a second draw.
        internal static void PrivateSurveyAdmission()
        {
            foreach(int seed in new[]{2084856628,1408601680,2134721695,1801307233}) CheckAdmission(seed);
        }

        internal static void AuthoredScoutApproach()
        {
            const int seed=2084856628,draw=0,seat=0,exit=0;
            var rules=RidgeConfig.Standard;
            Require(RidgeMap.TryRollBoard(seed,false,rules.CoverCount,null,out var survey) &&
                survey.MatchesDraw(seed,false,rules.CoverCount) && survey.Playable(rules),
                "Authored Scout approach lost its public survey");
            // Realize the public deposit proposals through the authority's
            // validator. No coordinates or yields come from a private draw.
            var deposits=Enumerable.Range(0,survey.SiteTotal).Select(id=>
            {
                var site=survey.Site(id);
                return (Id:id,site.X,site.Y);
            }).ToArray();
            var authority=survey.WithDeposits(deposits,host:true,yields:new ushort[deposits.Length]);
            var roster=RidgeRoster.Pair(Side.FarShore,Side.Custodians,false);
            var deployment=RidgeDeployment.CreatePair(roster,authority,rules,draw);
            Require(deployment.AssignedDraw==draw && deployment.DrawChange.Length==0,
                "Authored Scout approach changed its paired assignment");
            var land=OccupiedPair(deployment);
            var from=RidgeConvoy.Door(deployment.Home(seat).Site,Hull.Scout,exit);
            var target=deployment.Home(1-seat).Pickup;
            Require(RidgeConvoy.Fits(land,Hull.Scout,from.X,from.Y) &&
                RidgeConvoy.Fits(land,Hull.Scout,target.X,target.Y), "Authored Scout approach lost a fitting endpoint");

            // A known body occupying the same pickup must be refused before
            // route search. Clear the overlay for the real terrain check.
            int half=checked(2*land.Scale.Wall(Hull.Scout));
            var occupied=new List<(int L,int T,int R,int B)>
                { (target.X-half,target.Y-half,target.X+half,target.Y+half) };
            var blocked=RidgeConvoy.PlanLeg(null,land,Hull.Scout,from.X,from.Y,target.X,target.Y,occupied);
            Require(blocked.Resolution==Battlefield.RouteResolution.Unreachable && blocked.AsStack()==null,
                "A known occupied Scout pickup was accepted or left incomplete");

            var checkpoint=new Duel(deployment).CaptureCheckpoint();
            Battlefield.DescribeScoutTrail(land,from,target,()=>
            {
                int paths=0;
                ScoutApproach(land,deployment,seat,seed,$"authored seed {seed} draw {draw} seat {seat}",ref paths,checkpoint,exit);
            });
            Console.WriteLine($"PASS authored Scout approach on {land.Code} from exit {exit} and known occupied pickup refusal");
        }

        private static void CheckAdmission(int seed)
        {
            var rules=RidgeConfig.Standard;
            Require(RidgeMap.TryRollBoard(seed,false,rules.CoverCount,null,out var board) &&
                board.SourceSeed==seed && board.Playable(rules),$"Rejected fresh private survey {seed}");
            var fields=RidgeMap.DrawSurvey(seed,false,rules.CoverCount,true,true,0);
            Require(Enumerable.Range(0,RidgeMap.Fields).All(i=>board[i]==fields[i]),"Changed private survey draw");
            int paths=0;
            double minSpacing=double.MaxValue,longest=0;
            bool curved=false;
            CheckSurveyPairs(board.WithPrivateDeposits(),seed,ref paths,ref minSpacing,ref longest,ref curved,
                retainFailedApproach:true);
            Console.WriteLine($"PASS fresh private survey {seed} board={board.Code} scoutRoutes={paths}");
        }
    }

}

internal static class RecordedPair
{
    internal static void Run(string executable)
    {
        string[] keys = { "CROSSING_RECORD_DIR", "CROSSING_RECORD_SNAPSHOT", "CROSSING_RECORD_FINGERPRINT", "CROSSING_RECORD_KEEP" };
        var saved = keys.Select(Environment.GetEnvironmentVariable).ToArray();
        var root = Directory.CreateTempSubdirectory("crossing-pair-");
        try
        {
            Environment.SetEnvironmentVariable(keys[0], root.FullName);
            Environment.SetEnvironmentVariable(keys[1], "4");
            Environment.SetEnvironmentVariable(keys[2], "3");
            Environment.SetEnvironmentVariable(keys[3], "2");
            CheckAdmissionStatus();
            DuelChecks.PrivateSurveyAdmission();
            CheckStorage(root.FullName);
            NetworkChecks.RecordedRounds(executable, root.FullName);
            Environment.SetEnvironmentVariable(keys[0], null);
            Environment.SetEnvironmentVariable(keys[1], "-1");
            Environment.SetEnvironmentVariable(keys[2], "0");
            Environment.SetEnvironmentVariable(keys[3], "123456789012345");
            using var disabled = HostRecordings.Start(new Duel(Arena.Ridge, Side.Custodians, Side.FarShore));
            if (disabled != null || HostRecordings.SnapshotEvery != MatchRecording.DefaultSnapshotEvery ||
                HostRecordings.FingerprintEvery != MatchRecording.DefaultFingerprintEvery || HostRecordings.Keep <= 0)
                throw new InvalidOperationException("Invalid capture defaults");
        }
        catch
        {
            Scenario.AttachHostEvidence(root.FullName);
            Scenario.AttachHostEvidence(Path.Combine(root.FullName, "controls"));
            Console.Error.WriteLine("Preserved failed pair at " + root.FullName);
            throw;
        }
        finally
        {
            for (int i = 0; i < keys.Length; ++i) Environment.SetEnvironmentVariable(keys[i], saved[i]);
        }
        if (Environment.GetEnvironmentVariable("CROSSING_KEEP_RECORDED_PAIR") == "1")
            Console.WriteLine("Retained pair in " + root.FullName);
        else root.Delete(true);
    }

    internal static void CheckAdmissionStatus()
    {
        static string Refusal(string? line)
        {
            try { DuelSession.ReadyPort(line,false); }
            catch(IOException failure) { return failure.Message; }
            throw new InvalidOperationException("Invalid host readiness was accepted");
        }
        string survey=Refusal("SURVEY_BLOCKED 2084856628");
        string bind=Refusal("ADDRESS_BLOCKED");
        string stopped=Refusal(null);
        if(DuelSession.ReadyPort("READY 65535",false)!=65535 || Refusal("READY 0")!=stopped ||
           Refusal("READY 65536")!=stopped || Refusal("SURVEY_BLOCKED private")!=stopped ||
           !survey.Contains("2084856628") || !bind.Contains("address") || stopped==bind || stopped==survey)
            throw new InvalidOperationException("Private startup confused a blocked survey, bind failure or interrupted host");
    }

    private static void CheckStorage(string root)
    {
        static void Reject(string path)
        {
            try { HostRecordings.PrivateDirectory(path); }
            catch (Exception e) when (e is ArgumentException or UnauthorizedAccessException) { return; }
            throw new InvalidOperationException("Unsafe recording path was accepted");
        }
        Reject("relative");
        string file = Path.Combine(root, "original");
        HostRecordings.WriteNew(file, new byte[] { 1 });
        try
        {
            HostRecordings.WriteNew(file, new byte[] { 2 });
            throw new InvalidOperationException("Capture replaced its source");
        }
        catch (IOException) { }
        if (File.ReadAllBytes(file).Single() != 1 || File.Exists(file + ".partial"))
            throw new InvalidOperationException("Capture damaged its source or left pending data");
        if (!OperatingSystem.IsWindows())
        {
            string shared = Path.Combine(root, "shared");
            Directory.CreateDirectory(shared);
            File.SetUnixFileMode(shared, File.GetUnixFileMode(shared) | UnixFileMode.GroupRead);
            Reject(shared);
            Directory.CreateSymbolicLink(Path.Combine(root, "alias"), shared);
            Reject(Path.Combine(root, "alias"));
        }
    }
}

internal static partial class NetworkChecks
{
    internal static void RecordedRounds(string executable, string root)
    {
        string completed = Path.Combine(root, "completed");
        string[] Files() => Directory.Exists(completed) ? Directory.GetFiles(completed, "*.rcm") : Array.Empty<string>();
        string Round(bool rematch)
        {
            var before = Files();
            bool defaultReady = RidgeMap.ReferenceCreated;
            var rules = rematch ? RoleRules(true) : RidgeConfig.Standard;
            var board = rematch ? RoleBoard() : null;
            var west = rematch ? Side.FarShore : Side.Custodians;
            using var host = new DuelSession(executable, west, Arena.Ridge, false, "127.0.0.1", rules, board);
            WaitForLobby(host, "recorded pair lobby");
            using var guest = DuelSession.Join(rematch ? Side.Custodians : Side.FarShore, host.Invite);
            var links = new[] { host.Link!, guest.Link! };
            DuelView[] Views() => links.Select(l => l.Latest!).ToArray();
            void Until(Func<DuelView, bool> test, string reason)
            {
                try { Wait(() => links.All(l => l.Latest != null && test(l.Latest)), reason); }
                catch (TimeoutException)
                {
                    foreach (var l in links)
                    {
                        var v = l.Latest;
                        Console.Error.WriteLine($"{reason} status={l.Status}, tick={v?.Tick}, seat={v?.Seat}, plan={v?.Plan}, " +
                            $"winner={v?.Winner}, stock={v?.Stock}, queue={v?.Units.FirstOrDefault(c=>c.Kind==Hull.Base && c.Seat==v.Seat)?.Queued}");
                    }
                    throw;
                }
            }
            WaitForOpenings("recorded opening",links);
            Require(links.All(l=>l.Latest!.Tick==0),"recorded opening moved before consent");
            // The first live packet supplies the complete board. Avoid
            // paying for the unrelated default landscape on this path.
            Require(rematch || RidgeMap.ReferenceCreated == defaultReady,
                "Opening a private pair generated an unrelated default survey");
            var opening = Views();
            RidgePair(opening[0], opening[1]);
            Require(opening[0].Own == west && opening.All(v => v.Plan == 0 && v.Stock == rules.StartAlloy &&
                v.HomeFor(1-v.Seat) < 0 && v.Units.All(u => u.Seat == v.Seat) && Headquarters(v).Queued == 0 &&
                v.Config.Equals(rules)), "recorded opening inherited private state or prior orders");
            Require(links.All(l => l.Send(new Directive(Maneuver.Commit, 1))), "recorded commits");
            Until(v => v.Tick > 0, "recorded start");
            foreach (var link in links)
            {
                int hq = Headquarters(link.Latest!).Id;
                Require(link.Send(new Directive(Maneuver.CancelJob, hq, 1)) &&
                    link.Send(new Directive(Maneuver.Train, hq, (int)Hull.Patrol)), "recorded orders");
            }
            Until(v => v.Tick >= 12 && Headquarters(v).Queued == 1, "recorded payment");
            Require(Files().SequenceEqual(before), "a live match was published");
            int loser = rematch ? 0 : 1;
            Require(links[loser].Send(new Directive(Maneuver.Concede)), "recorded concession");
            Until(v => v.Winner == 1 - loser, "recorded result");
            var final = Views();
            RidgePair(final[0], final[1]);
            // The terminal report is independent of compression and fsync.
            Wait(()=>Files().Except(before).Any(),"recorded private publication");
            host.Dispose();
            Require(host.CaptureState==DuelSession.WriteState.Confirmed && host.ReplayState==DuelSession.WriteState.None &&
                host.RetirementWarning=="" && guest.CaptureState==DuelSession.WriteState.None,
                "Developer status-only pipe missing or disclosed to guest");
            string path = Files().Except(before).Single();
            if (!OperatingSystem.IsWindows())
                Require(File.GetUnixFileMode(path) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "public recording");
            return VerifyRound(path, rematch, rules, opening, final, loser);
        }

        Require(Round(false) != Round(true) && Files().Length == 2, "missing independent rematch");
        // Exercise retention in a separate private directory so both halves
        // of the representative pair can be kept as replayable references.
        string controls = Path.Combine(root, "controls");
        Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", controls);
        Environment.SetEnvironmentVariable("CROSSING_RECORD_KEEP", "1");
        var interrupted = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
        using (HostRecordings.Start(interrupted))
        {
            Require(interrupted.Apply(0, new Directive(Maneuver.Commit, 1)) &&
                interrupted.Apply(1, new Directive(Maneuver.Commit, 1)), "interrupted ready");
            for (int i = 0; i < 5; i++) interrupted.Step();
            Require(interrupted.Apply(0, new Directive(Maneuver.Concede)), "interrupted finish");
            interrupted.Recording!.Dispose(); // Simulate recording failure after the last valid tick.
        }
        string failed = Directory.GetFiles(Path.Combine(controls, "failed"), "*.rcm").Single();
        var first = File.ReadAllBytes(failed);
        var prefix = RecordedMatch.Decode(first);
        prefix.Verify();
        Require(prefix.EndTick == 4 && prefix.InputCount == 2 && prefix.Fork(4).Winner == -1 &&
            File.Exists(Path.ChangeExtension(failed, ".txt")), "retained an incomplete tail");
        string oldest = HostRecordings.Store(controls, RecordedMatch.Decode(File.ReadAllBytes(Files()[0])), false);
        string rotated = Path.Combine(controls, "completed");
        string unrelated = Path.Combine(rotated, "host-original.rcm");
        File.WriteAllText(unrelated, "original");
        using (var solo = new DuelSession(executable, Side.Custodians, Arena.Ridge, true, "127.0.0.1"))
        {
            WaitForHost(solo, link => link.Latest != null, "recorded solo admission");
            Require(solo.Link!.Send(new Directive(Maneuver.Commit, 1)), "recorded solo ready");
            Wait(() => solo.Link.Latest!.Tick >= 6, "recorded solo play");
            solo.Link.Dispose();
            Wait(() => !File.Exists(oldest), "recorded disconnect and rotation");
        }
        string fresh = Directory.GetFiles(rotated, "*.rcm").Single(f => f != unrelated);
        var last = RecordedMatch.Decode(File.ReadAllBytes(fresh));
        last.Verify();
        var end = last.Input(last.InputCount - 1);
        Require(Files().Length == 2 && File.ReadAllText(unrelated) == "original" && first.SequenceEqual(File.ReadAllBytes(failed)) &&
            end.Origin == InputOrigin.Host && end.Order.Action == Maneuver.Concede && end.Accepted &&
            last.Inputs.Any(i => i.Origin == InputOrigin.Controller && i.Accepted) && last.Fork(last.EndTick).Winner == 1,
            "recorded disconnect, AI, rotation or failure retention");
        Console.WriteLine("PASS recorded solo AI, host disconnect, bounded successes and retained interrupted evidence");
    }

    private static string VerifyRound(string path, bool rematch, RidgeConfig rules,
        DuelView[] opening, DuelView[] final, int loser)
    {
        var match = RecordedMatch.Decode(File.ReadAllBytes(path));
        match.Verify(); // Starts at the first checkpoint, in this process, separate from the native authority.
        Require(!match.Staged && match.StartTick == 0 && match.EndTick == final[0].Tick &&
            match.SnapshotEvery == 4 && match.FingerprintEvery == 3 && match.CheckpointCount >= 4 &&
            match.FingerprintCount > match.CheckpointCount && (rematch || match.Seed.HasValue), "capture metadata");
        var start = match.Fork(0, 0);
        var result = match.Fork(match.EndTick);
        try
        {
            RecordedPacket(start.WatchReport(-1));
            throw new InvalidOperationException("A spectator packet reached the player wire");
        }
        catch (InvalidDataException) { }
        Require(start.CanWatch && start.Winner == -1 && result.Winner == 1 - loser &&
            match.InputCount == 7 && match.Input(6).Origin == InputOrigin.Player &&
            match.Input(6).Order.Action == Maneuver.Concede && match.Input(6).Seat == loser, "recorded end");
        for (int seat = 0; seat < 2; seat++)
        {
            var inputs = match.Inputs.Where(i => i.Seat == seat).ToArray();
            Require(inputs[0].Origin == InputOrigin.Host && inputs[0].Tick == 0 &&
                inputs[0].Order.Action == Maneuver.Commit && inputs[0].Accepted && inputs[0].Order.X == 0 &&
                inputs[1].Order.Action == Maneuver.CancelJob && !inputs[1].Accepted &&
                inputs[2].Order.Action == Maneuver.Train && inputs[2].Accepted &&
                inputs.Skip(1).All(i => i.Origin == InputOrigin.Player), "recorded authority or input order");
            Require(RecordedPacket(opening[seat]).SequenceEqual(RecordedPacket(start.View(seat))) &&
                RecordedPacket(final[seat]).SequenceEqual(RecordedPacket(result.View(seat))), "recorded seat " + seat + " changed");
            var job = Headquarters(final[seat]).Jobs.Single();
            Require(job.Id == 1 && job.Kind == Hull.Patrol && job.Alloy == rules.Price(Hull.Patrol) &&
                job.Alloy > 0 && final[seat].Stock == opening[seat].Stock - job.Alloy, "wrong recorded ticket");
        }
        // At the same tick, just before the concession, cancel the exact
        // paid ticket instead. The other seat and original outcome stay intact.
        var alternative = match.Fork(match.EndTick, 6);
        var site = Headquarters(alternative.View(loser));
        var cancel = new Directive(Maneuver.CancelJob, site.Id, site.Jobs.Single().Id);
        Require(alternative.Winner == -1 && alternative.Apply(loser, cancel) && !alternative.Apply(loser, cancel) &&
            alternative.View(loser).Stock == rules.StartAlloy && Headquarters(alternative.View(loser)).Queued == 0 &&
            Headquarters(alternative.View(1 - loser)).Queued == 1 &&
            alternative.Apply(1 - loser, new Directive(Maneuver.Concede)) && alternative.Winner == loser &&
            match.Fork(match.EndTick).SaveState().SequenceEqual(result.SaveState()), "recorded branch leaked");
        Console.WriteLine($"PASS recorded {(rematch ? "rematch" : "match")} board={start.BoardCode} seed={match.Seed} " +
            $"draw={start.StartDraw} ticks={match.EndTick} checkpoints={match.CheckpointCount} winner={result.Winner} " +
            $"bytes={new FileInfo(path).Length} hash={match.FinalFingerprint}");
        return start.BoardCode;
    }

    private static byte[] RecordedPacket(DuelView view)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        DuelWire.WriteView(writer, view);
        return buffer.ToArray();
    }
}
