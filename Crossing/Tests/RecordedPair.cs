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

            int paths=0;
            var checkpoint=new Duel(deployment).CaptureCheckpoint();
            try
            {
                ScoutApproach(land,deployment,seat,seed,$"authored seed {seed} draw {draw} seat {seat}",ref paths,checkpoint,exit);
            }
            catch(InvalidOperationException failure) when(failure.Data["Actual"]!=null)
            {
                // An independently swept continuation can explain a direct
                // search failure. It cannot pass the production assertion.
                try { CheckScoutTies(land,from,target,deployment[seat].Pad,deployment[1-seat].Pad); }
                catch(Exception evidence) when(HostRecordings.OptionalCaptureError(evidence))
                { Console.WriteLine($"SCOUT candidate witness rejected: {evidence.Message}"); }
                throw;
            }
            Console.WriteLine($"PASS authored Scout approach on {land.Code} from exit {exit} and known occupied pickup refusal");
        }

        private static void CheckScoutTies(RidgeMap land,(int X,int Y) from,(int X,int Y) goal,int home,int far)
        {
            const Hull hull=Hull.Scout;
            var portals=land.ConvoyWalls(hull).Portals;
            if(portals==null || !land.TryRegion(from.X,from.Y,out var origin) ||
                !land.TryRegion(goal.X,goal.Y,out var destination)) return;
            var spans=new HashSet<int>();
            var turns=new HashSet<(int X,int Y)>();
            var serviceOrder=new List<(int X,int Y)>();
            AddTurns(origin);
            if(!origin.Equals(destination)) AddTurns(destination);
            foreach(ref readonly var road in land.TravelApproaches)
            {
                if(!spans.Contains(road.Span)) continue;
                Add((road.X,road.Y));
                Add((road.TX,road.TY));
            }
            // Inspect two fixed transects through the middle first. A dry
            // tie is legal, and no nominated turn requires using its deck.
            int dx=goal.X-from.X,dy=goal.Y-from.Y;
            double length=Battlefield.Length(dx,dy);
            if(length==0 || turns.Count<4) return;
            var quoted=new Dictionary<((int X,int Y) From,(int X,int Y) To),Battlefield.Leg>();
            foreach(int side in new[]{-1,1})
            {
                double offset=side*Battlefield.CornerRows.District;
                var waypoints=new List<(int X,int Y)> { from };
                var unused=new HashSet<(int X,int Y)>(turns);
                foreach(double fraction in new[]{.35,.45,.55,.65})
                {
                    double x=from.X+fraction*dx-offset*dy/length;
                    double y=from.Y+fraction*dy+offset*dx/length;
                    var turn=unused.OrderBy(p=>Battlefield.Length(p.X-x,p.Y-y)).ThenBy(p=>p.X).ThenBy(p=>p.Y).First();
                    waypoints.Add(turn);
                    unused.Remove(turn);
                }
                waypoints.Add(goal);
                var routes=new Stack<(int X,int Y)>?[waypoints.Count-1];
                // Bound the diagnostic to three short interior queries per
                // transect, then ask for its two terminal legs only if viable.
                for(int i=1;i<routes.Length-1;i++) routes[i]=Quote(waypoints[i],waypoints[i+1]);
                if(routes.Skip(1).Take(routes.Length-2).Any(path=>path==null)) continue;
                routes[0]=Terminal(waypoints[0],waypoints[1],home);
                routes[^1]=Terminal(waypoints[^2],waypoints[^1],far);
                if(routes.Any(path=>path==null)) continue;
                var joined=new Stack<(int X,int Y)>(routes.SelectMany(path=>path!).Reverse());
                double metres=CheckSurveySegments(land,joined,from,goal,hull,"joined scout witness ")/1000;
                Console.WriteLine($"SCOUT verified joined witness lengthM={metres:F0} turns={joined.Count}");
                return;

                Stack<(int X,int Y)>? Terminal((int X,int Y) a,(int X,int Y) b,int pad)
                {
                    // Prefer an existing service turn near the midpoint.
                    // Its mainland label only ranks the query; both legs
                    // still need the actual Scout's directed sweep.
                    var split=ProgressTurn(a,b,pad);
                    if(split is not { } turn) return null;
                    var begin=Quote(a,turn);
                    var end=Quote(turn,b);
                    // If only one leg failed, split that leg once more.
                    if(begin==null && end!=null) begin=TrySplit(a,turn);
                    else if(begin!=null && end==null) end=TrySplit(turn,b);
                    return Join(begin,end);

                    Stack<(int X,int Y)>? TrySplit((int X,int Y) x,(int X,int Y) y) =>
                        ProgressTurn(x,y,pad) is { } pivot ? Join(Quote(x,pivot),Quote(pivot,y)) : null;
                }

                (int X,int Y)? ProgressTurn((int X,int Y) a,(int X,int Y) b,int pad)
                {
                    double vx=b.X-a.X,vy=b.Y-a.Y,range=vx*vx+vy*vy;
                    if(range==0) return null;
                    double xmid=a.X+vx/2,ymid=a.Y+vy/2;
                    return serviceOrder.Where(p=>!waypoints.Contains(p))
                        .Select(p=>(Point:p,Along:((p.X-a.X)*vx+(p.Y-a.Y)*vy)/range))
                        .Where(p=>p.Along>.15 && p.Along<.85)
                        .OrderByDescending(p=>land.MainlandAccess(pad,p.Point.X,p.Point.Y))
                        .ThenBy(p=>Battlefield.Length(p.Point.X-xmid,p.Point.Y-ymid))
                        .Select(p=>((int X,int Y)?)p.Point).FirstOrDefault();
                }

                Stack<(int X,int Y)>? Quote((int X,int Y) a,(int X,int Y) b)
                {
                    if(!quoted.TryGetValue((a,b),out var leg))
                    {
                        leg=RidgeConvoy.PlanLeg(null,land,hull,a.X,a.Y,b.X,b.Y);
                        quoted.Add((a,b),leg);
                    }
                    Console.WriteLine($"SCOUT tie {a} -> {b} {leg.Resolution}");
                    return leg.AsStack();
                }

                static Stack<(int X,int Y)>? Join(Stack<(int X,int Y)>? a,Stack<(int X,int Y)>? b) =>
                    a==null || b==null ? null : new Stack<(int X,int Y)>(a.Concat(b).Reverse());
            }
            Console.WriteLine("SCOUT no joined witness from the tested ties");

            void AddTurns(RidgeMap.LandRegion region)
            {
                foreach(ref readonly var leg in portals!.Outgoing(region))
                {
                    if(!leg.Turns || !RidgeConvoy.Clear(land,hull,leg.From.Turn.X,leg.From.Turn.Y,
                        leg.To.Turn.X,leg.To.Turn.Y)) continue;
                    spans.Add(leg.Span);
                    Add(leg.From.Turn);
                    Add(leg.To.Turn);
                }
            }

            void Add((int X,int Y) point)
            {
                if(point!=from && point!=goal && RidgeConvoy.Fits(land,hull,point.X,point.Y) && turns.Add(point))
                    serviceOrder.Add(point);
            }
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
        string[] Files() => Scenario.NativeCapture.PublishedHistories(root, "completed");
        RecordedMatch Bounded(string path)
        {
            // These short controls verify exact input history and cadence in
            // the bounded capture format, including the interrupted prefix.
            Require(!Scenario.NativeCapture.IsChain(path), "Short recorded pair unexpectedly rolled its recording");
            return RecordedMatch.Decode(ScenarioFiles.Read(path));
        }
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
            return VerifyRound(path, Bounded(path), rematch, rules, opening, final, loser);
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
        string failed = Scenario.NativeCapture.PublishedHistories(controls, "failed").Single();
        var first = ScenarioFiles.Read(failed);
        var prefix = Bounded(failed);
        prefix.Verify();
        Require(prefix.EndTick == 4 && prefix.InputCount == 2 && prefix.Fork(4).Winner == -1 &&
            File.Exists(Path.ChangeExtension(failed, ".txt")), "retained an incomplete tail");
        string oldest = HostRecordings.Store(controls, Bounded(Files()[0]), false);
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
        string fresh = Scenario.NativeCapture.PublishedHistories(controls, "completed").Single();
        var last = Bounded(fresh);
        last.Verify();
        var end = last.Input(last.InputCount - 1);
        Require(Files().Length == 2 && File.ReadAllText(unrelated) == "original" && first.SequenceEqual(ScenarioFiles.Read(failed)) &&
            end.Origin == InputOrigin.Host && end.Order.Action == Maneuver.Concede && end.Accepted &&
            last.Inputs.Any(i => i.Origin == InputOrigin.Controller && i.Accepted) && last.Fork(last.EndTick).Winner == 1,
            "recorded disconnect, AI, rotation or failure retention");
        Console.WriteLine("PASS recorded solo AI, host disconnect, bounded successes and retained interrupted evidence");
    }

    private static string VerifyRound(string path, RecordedMatch match, bool rematch, RidgeConfig rules,
        DuelView[] opening, DuelView[] final, int loser)
    {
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
