#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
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

    public sealed partial class RidgeMap
    {
        // A closed-cell witness fits inside every Scout centre represented
        // by that cell or shared edge. Keep possible deck support open.
        internal bool BlocksScoutWitness(int x,int y,int hx,int hy,int radius)
        {
            if(Coast.WaterIndex.Contains(x,y) || !Coast.CutsClear(x,y,x,y,hx,hy) ||
                !RiverClear(x,y,x,y,radius,radius) || !TimberClear(x,y,x,y,radius,radius)) return true;
            bool wet=TidalBank(x,y,hx,hy) && !DryTidalSweep(x,y,x,y,hx,hy);
            int grade=TurnGrade(Hull.Scout);
            if(!wet && Supported(new Footing(x,y,x,y,hx,hy,grade,grade))) return false;
            foreach(ref readonly var deck in TidalSpans)
                if(deck.Overlap(x-hx-ReliefPitch,y-hy-ReliefPitch,x+hx+ReliefPitch,y+hy+ReliefPitch))
                    return false;
            return true;
        }
    }

    public sealed partial class Duel
    {
        internal RidgeMap ScoutMarchChart(int id)
        {
            var scout=Find(id);
            if(scout==null || scout.Kind!=Hull.Scout) throw new InvalidOperationException("Expected a live Scout.");
            return PassagePlan(scout,scout.X,scout.Y);
        }
    }

    public static partial class Battlefield
    {
        // This is an independent exhaustive negative control, not a route
        // planner. Storage is proportional to the component explored.
        internal static (bool Occupied,bool Authorized) ScoutSeparation(RidgeMap occupied,RidgeMap authorized,
            (int X,int Y) start,(int X,int Y) goal,IReadOnlyList<(int X,int Y)>? connectedCourse=null)
        {
            if(!occupied.SameSurvey(authorized))
                throw new InvalidOperationException("Scout control charts use different surveys.");
            bool physical=Closed(occupied);
            bool disclosed=ReferenceEquals(occupied,authorized) ? physical : Closed(authorized);
            if(connectedCourse!=null && (physical || disclosed))
                throw new InvalidOperationException("The separator rejected a real connected Scout course.");
            return (physical,disclosed);

            bool Closed(RidgeMap map)
            {
                const Hull hull=Hull.Scout;
                const int pitch=RidgeMap.ReliefPitch/2, offset=pitch/2;
                int wall=map.Scale.Wall(hull)-1;
                int inside=wall-offset;
                int disc=wall-(int)Math.Ceiling(Math.Sqrt(2)*offset);
                var layer=map.ConvoyWalls(hull);
                var portals=map.LandPortals(layer.Boxes,layer.HalfX,layer.HalfY,layer);
                if(disc<=0 || RidgeConvoy.Large(hull) || layer.HalfX!=wall+1 ||
                    layer.HalfY!=layer.HalfX || portals==null ||
                    !RidgeConvoy.Fits(map,hull,start.X,start.Y) || !RidgeConvoy.Fits(map,hull,goal.X,goal.Y))
                    throw new InvalidOperationException("Scout separator requires two fitting endpoints on the installed square layer.");

                int left=RidgeLayout.OriginX-map.Margin, top=map.Top;
                int columns=(2*map.Margin-1)/pitch+1, rows=(map.Bottom-top-1)/pitch+1;
                int Column(int x)=>Math.Min(columns-1,(x-left)/pitch);
                int Row(int y)=>Math.Min(rows-1,(y-top)/pitch);
                (int X,int Y) Centre(int column,int row)=>(left+column*pitch+offset,top+row*pitch+offset);
                bool Block(int x,int y,int hx,int hy,int radius)=>
                    map.Contains(x,y) && map.BlocksScoutWitness(x,y,hx,hy,radius);
                bool CellBlocked((int X,int Y) p)=>Block(p.X,p.Y,inside,inside,disc);
                bool EdgeBlocked((int X,int Y) a,(int X,int Y) b)
                {
                    bool diagonal=a.X!=b.X && a.Y!=b.Y;
                    return Block((a.X+b.X)/2,(a.Y+b.Y)/2,a.X==b.X ? inside : wall,
                        a.Y==b.Y ? inside : wall,diagonal ? wall : inside);
                }
                bool Sweep((int X,int Y) a,(int X,int Y) b)=>RidgeConvoy.Clear(map,hull,a.X,a.Y,b.X,b.Y);

                void VerifySweep((int X,int Y) a,(int X,int Y) b)
                {
                    int c0=Column(Math.Min(a.X,b.X)),c1=Column(Math.Max(a.X,b.X));
                    int r0=Row(Math.Min(a.Y,b.Y)),r1=Row(Math.Max(a.Y,b.Y));
                    for(int r=r0;r<=r1;r++)
                    for(int c=c0;c<=c1;c++)
                    {
                        int x=left+c*pitch,y=top+r*pitch;
                        if(Crosses(x,y,x+pitch,y+pitch) && CellBlocked(Centre(c,r)) ||
                            c<c1 && Crosses(x+pitch,y,x+pitch,y+pitch) && EdgeBlocked(Centre(c,r),Centre(c+1,r)) ||
                            r<r1 && Crosses(x,y+pitch,x+pitch,y+pitch) && EdgeBlocked(Centre(c,r),Centre(c,r+1)) ||
                            c<c1 && r<r1 && Crosses(x+pitch,y+pitch,x+pitch,y+pitch) &&
                                EdgeBlocked(Centre(c,r),Centre(c+1,r+1)))
                            throw new InvalidOperationException($"Scout separator excludes a legal sweep {a} to {b}.");
                    }

                    bool Crosses(int l,int t,int r,int bottom)
                    {
                        double enter=0,leave=1;
                        return Clip(a.X,b.X-a.X,l,r,ref enter,ref leave) &&
                            Clip(a.Y,b.Y-a.Y,t,bottom,ref enter,ref leave);
                    }
                }

                int deckSweeps=0;
                foreach(ref readonly var deck in portals.Forward)
                {
                    var a=deck.From.Turn;
                    var b=deck.To.Turn;
                    if(!deck.Turns || !Sweep(a,b)) continue;
                    VerifySweep(a,b);
                    deckSweeps++;
                }
                if(deckSweeps==0)
                    throw new InvalidOperationException("Scout separator lost every legal deck control.");
                if(connectedCourse!=null)
                {
                    var prior=start;
                    foreach(var point in connectedCourse)
                    {
                        if(!RidgeConvoy.Fits(map,hull,point.X,point.Y) || !Sweep(prior,point))
                            throw new InvalidOperationException("Connected Scout control includes an illegal sweep.");
                        VerifySweep(prior,point);
                        prior=point;
                    }
                    if(connectedCourse.Count==0 || prior!=goal)
                        throw new InvalidOperationException("Connected Scout control did not reach its goal.");
                }

                int first=Row(start.Y)*columns+Column(start.X);
                int last=Row(goal.Y)*columns+Column(goal.X);
                if(CellBlocked(Centre(first%columns,first/columns)) ||
                    CellBlocked(Centre(last%columns,last/columns)))
                    throw new InvalidOperationException("Scout separator excludes a fitting endpoint.");

                var visited=new HashSet<int>{first};
                var sealedCells=new HashSet<int>();
                var queue=new Queue<int>();
                queue.Enqueue(first);
                while(queue.TryDequeue(out int index))
                {
                    if(index==last) return false;
                    int col=index%columns,row=index/columns;
                    var at=Centre(col,row);
                    for(int r=Math.Max(0,row-1);r<=Math.Min(rows-1,row+1);r++)
                    for(int c=Math.Max(0,col-1);c<=Math.Min(columns-1,col+1);c++)
                    {
                        int next=r*columns+c;
                        if(visited.Contains(next) || sealedCells.Contains(next)) continue;
                        var target=Centre(c,r);
                        if(CellBlocked(target)) { sealedCells.Add(next); continue; }
                        if(EdgeBlocked(at,target)) continue;
                        visited.Add(next);
                        queue.Enqueue(next);
                    }
                }
                return true;
            }
        }
    }

    public static partial class DuelChecks
    {
        internal static void AuthoredScoutApproach()
        {
            Check(68231,3,false);
            Check(2084856628,0,true);

            static void Check(int seed,int draw,bool separated)
            {
                const int seat=0,exit=0;
                var rules=RidgeConfig.Standard;
                Require(RidgeMap.TryRollBoard(seed,false,rules.CoverCount,null,out var survey) &&
                    survey.MatchesDraw(seed,false,rules.CoverCount) && survey.Playable(rules),
                    "Authored Scout approach lost its public survey");
                // This is an authored coordinate, available from the
                // advertised draw before we create either private home.
                int advertised=survey.PairedHomes(draw).Second;
                var proposal=RidgeHomestead.Opening(survey.ForDeployment(),1-seat,advertised,rules);
                Require(proposal.Allowed,"The public approach to the selected district disappeared");
                var target=proposal.Pickup;
                var authority=Scenario.Situation.Proposals(survey);
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,rules,
                    survey:authority,deployments:draw);
                var deployment=game.Deployment!;
                Require(deployment.AssignedDraw==draw && deployment.DrawChange.Length==0 &&
                    deployment.RequestedDraw==draw,"Authored Scout approach changed its paired assignment");
                var land=game.OccupiedFixtureGround;
                var home=deployment.Home(seat);
                // A functioning local departure is independent of the
                // remote objective. Obstruct only the real launch doors.
                Require(CheckScoutEgress(land,deployment,seat,"authored departure",true)>0,
                    "No measured local Scout departure");
                int last=land.Structures.Max(s=>s.Id);
                var barriers=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>
                {
                    var p=RidgeConvoy.Door(home.Site,Hull.Scout,i);
                    return new RidgeSite(last+1+i,seat,Hull.Tower,p.X,p.Y,1,1,scale:land.Scale);
                });
                var shut=land.WithSites(land.Structures.Concat(barriers).ToArray(),land.Supports);
                Require(CheckScoutEgress(shut,deployment,seat,"blocked departure",false)==null,
                    "A Scout was routed from a fully obstructed headquarters");
                var from=RidgeConvoy.Door(home.Site,Hull.Scout,exit);
                Require(target==deployment.Home(1-seat).Pickup && advertised==deployment[1-seat].Pad,
                    $"The controlled public approach {target} diverged from the occupied pickup {deployment.Home(1-seat).Pickup}");
                Require(RidgeConvoy.Fits(land,Hull.Scout,from.X,from.Y) &&
                    RidgeConvoy.Fits(land,Hull.Scout,target.X,target.Y),
                    "Authored Scout approach lost a fitting endpoint");
                int half=checked(2*land.Scale.Wall(Hull.Scout));
                var occupied=new List<(int L,int T,int R,int B)>
                    { (target.X-half,target.Y-half,target.X+half,target.Y+half) };
                var blocked=RidgeConvoy.PlanLeg(null,land,Hull.Scout,from.X,from.Y,target.X,target.Y,occupied);
                Require(blocked.Resolution==Battlefield.RouteResolution.Unreachable && blocked.AsStack()==null,
                    "A known occupied Scout pickup was accepted or left incomplete");
                var leg=RidgeConvoy.PlanLeg(null,land,Hull.Scout,from.X,from.Y,target.X,target.Y);
                var path=leg.AsStack();
                CapacityStart(game);
                var post=Own(game,seat,Hull.Base);
                if(new Duel.ScenarioPoll(game,seat).OwnCount(Hull.Scout)==0)
                {
                    var train=new Directive(Maneuver.Train,post.Id,(int)Hull.Scout);
                    bool paid=game.Apply(seat,train,out var training);
                    Require(paid && training.Stage==RidgeOrderStage.Reserved && training.Ticket>0 &&
                        training.Alloy==rules.Price(Hull.Scout) && training.Rare==rules.RareCost(Hull.Scout),
                        "The opening did not accept ordinary paid Scout training");
                    Scenario.Until(game,rules.Duration(Hull.Scout)+rules.DeployTicks+Duel.Rate,
                        ()=>new Duel.ScenarioPoll(game,seat).OwnCount(Hull.Scout)>0,
                        "Paid Scout did not launch from the occupied opening");
                }
                var scout=Own(game,seat,Hull.Scout);
                var actual=(scout.X,scout.Y);
                var owner=game.View(seat);
                var authorized=game.ScoutMarchChart(scout.Id);
                Require(actual==from && owner.HomeFor(1-seat)<0 && !owner.KnownSeam(HomeNode(advertised)) &&
                    owner.Units.All(c=>c.Seat==seat || c.Kind!=Hull.Base),
                    "Wrong Scout launch or private home disclosed at launch");
                // A new Scout may be following its existing deployment route.
                // A refused command must leave that route intact.
                var existing=game.OrderedNorth(scout.Id);
                var before=(scout.State,scout.TargetX,scout.TargetY,scout.RouteHeld);
                var signals=new List<RidgeRouteSignal>();
                void Observe(int id,RidgeRouteSignal signal)
                {
                    if(id==scout.Id) signals.Add(signal);
                }
                bool accepted;
                RidgeOrderResult result;
                game.RouteObserved+=Observe;
                try
                {
                    accepted=game.Apply(seat,new Directive(Maneuver.March,scout.Id,target.X,target.Y),out result);
                }
                finally { game.RouteObserved-=Observe; }
                var live=Actor(game,seat,scout.Id);
                var turns=game.OrderedNorth(scout.Id);
                var proof=Battlefield.ScoutSeparation(game.OccupiedFixtureGround,authorized,from,target,path?.ToArray());
                Console.WriteLine($"SCOUT {seed} draw {draw} {from}->{target} separation {proof}, " +
                    $"plan {leg.Resolution}, March {result.Stage}/{result.Reason}, turns {existing.Length}->{turns.Length}");
                Require(game.View(seat).HomeFor(1-seat)<0 && !game.View(seat).KnownSeam(HomeNode(advertised)),
                    "A coordinate order disclosed an opposing home or resource");
                Require(proof==(separated,separated),"Wrong physical or authorized Scout separator");
                if(separated)
                {
                    Require(path==null && leg.Resolution==Battlefield.RouteResolution.Incomplete,
                        "The bounded search did not report the incomplete approach");
                    Require(!accepted && existing.SequenceEqual(turns) && actual==(live.X,live.Y) &&
                        (live.State,live.TargetX,live.TargetY,live.RouteHeld)==before &&
                        result.Stage==RidgeOrderStage.Refused && result.Reason==RidgeReason.SearchIncomplete &&
                        signals.Contains(RidgeRouteSignal.SearchIncomplete),
                        "A bounded failure either installed an order or claimed proven unreachability");
                    return;
                }
                Require(leg.Resolution==Battlefield.RouteResolution.Found && path!=null,
                    "The connected Scout approach lost its planned route");
                CheckScoutCourse(land,deployment,seat,from,target,path!,"occupied Scout course");
                Require(accepted && result.Stage==RidgeOrderStage.Accepted && live.State==Work.Move && !live.RouteHeld &&
                    (live.TargetX,live.TargetY)==target && turns.Length>0 && turns[^1]==target,
                    "The paid Scout did not install its ordinary March");
                CheckSurveySegments(authorized,new Stack<(int X,int Y)>(turns.Reverse()),actual,target,Hull.Scout,"Scout March ");
                game.Step();
                var moved=Actor(game,seat,scout.Id);
                Require(!At(moved,actual) && RidgeConvoy.Clear(game.OccupiedFixtureGround,Hull.Scout,actual.X,actual.Y,moved.X,moved.Y),
                    "The accepted Scout order did not take a supported step");
            }
        }

        // Cover a disjoint travel band, a remote harbour district and a
        // service approach that used to cut the district off from both
        // decks. On 1801307233 the east Patrol blocked the folded
        // shop. Start with the host's actual roll, never a second draw.
        internal static void PrivateSurveyAdmission(int seed)
        {
            Console.WriteLine($"ADMISSION {seed} roll");
            var rules=RidgeConfig.Standard;
            Require(RidgeMap.TryRollBoard(seed,false,rules.CoverCount,null,out var board) &&
                board.SourceSeed==seed && board.Playable(rules),$"Rejected fresh private survey {seed}");
            var fields=RidgeMap.DrawSurvey(seed,false,rules.CoverCount,true,true,0);
            Require(Enumerable.Range(0,RidgeMap.Fields).All(i=>board[i]==fields[i]),"Changed private survey draw");
            int paths=0;
            double minSpacing=double.MaxValue,longest=0;
            bool curved=false;
            Console.WriteLine($"ADMISSION {seed} board={board.Code} occupied starts");
            CheckSurveyPairs(board.WithPrivateDeposits(),seed,ref paths,ref minSpacing,ref longest,ref curved,
                progress:phase=>Console.WriteLine($"ADMISSION {seed} {phase}"));
            Console.WriteLine($"PASS fresh private survey {seed} board={board.Code} scoutExits={paths}");
        }
    }

}

internal static class RecordedPair
{
    private sealed record Admission(int Seed)
    {
        public void Run() => DuelChecks.PrivateSurveyAdmission(Seed);
    }

    // Each roll is independent. Rematch, publication, interruption and
    // rotation must all run in one owner with its own host and directory.
    internal static IEnumerable<Checks.Family> Families(Action rounds)
    {
        foreach (int seed in new[] { 2084856628, 1408601680, 2134721695, 1801307233 })
            yield return new($"Admission.{seed}", new Admission(seed).Run);
        yield return new("RecordedRounds", rounds, HostEvidence: true);
    }

    internal static void Validate(Checks.Family[] cases, Action rounds)
    {
        var remaining = new HashSet<int> { 2084856628, 1408601680, 2134721695, 1801307233 };
        bool lifecycle = false;
        foreach (var item in cases)
        {
            if (item.Test == rounds && item.HostEvidence && item.Name == "RecordedRounds" && !lifecycle)
                lifecycle = true;
            else if (item.Test.Target is not Admission draw || item.Test != draw.Run || item.HostEvidence ||
                item.Name != $"Admission.{draw.Seed}" || !remaining.Remove(draw.Seed))
                throw new InvalidDataException("Substituted private survey or recording lifecycle.");
        }
        if (!lifecycle || remaining.Count != 0)
            throw new InvalidDataException("A private survey or recording lifecycle is missing.");
    }

    internal static void Run(string executable)
    {
        string output = ScenarioFiles.Home;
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
            CheckStorage(root.FullName);
            NetworkChecks.RecordedRounds(executable, root.FullName);
            NetworkChecks.OpeningPreparation();
            Scenario.NativeCapture.PublishPrivateRounds(output, root.FullName);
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
            var east = rematch ? Side.Custodians : Side.FarShore;
            var clock = Stopwatch.StartNew();
            using var host = new DuelSession(executable, west, Arena.Ridge, false, "127.0.0.1", rules, board);
            ObserveOpening("lobby", () => WaitForLobby(host, "recorded pair lobby"));
            using var guest = DuelSession.Join(east, host.Invite);
            var links = new[] { host.Link!, guest.Link! };
            DuelView[] Views() => links.Select(l => l.Latest!).ToArray();

            void ObserveOpening(string phase, Action wait, DuelLink? guestLink = null)
            {
                long began = clock.ElapsedMilliseconds;
                try { wait(); }
                catch
                {
                    // This test's stderr is retained with its case output. Read
                    // link state before disposal closes both connections.
                    long elapsed = clock.ElapsedMilliseconds;
                    Console.Error.WriteLine($"RECORDED_PAIR_OPENING round={(rematch ? "rematch" : "default")} " +
                        $"phase={phase} roundMs={elapsed} phaseMs={elapsed - began}");
                    Describe("host", west, host.Link);
                    Describe("guest", east, guestLink);
                    throw;
                }

                static void Describe(string role, Side requested, DuelLink? link) =>
                    Console.Error.WriteLine($"RECORDED_PAIR_OPENING role={role} requested={requested} " +
                        $"status={link?.Status ?? "not connected"} closed={link?.Closed} " +
                        $"published={link?.Latest != null} localSurveyMs={link?.OpeningSurveyMs}");
            }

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
            ObserveOpening("first-report", () => WaitForOpenings("recorded opening", links), guest.Link);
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
        Scenario.ObserveOutcome(rematch ? "RecordedRounds/paired-rematch" : "RecordedRounds/paired-default", new
        {
            Board = start.BoardCode,
            match.Seed,
            StartTick = opening[0].Tick,
            FinalTick = final[0].Tick,
            RecordedTick = match.EndTick,
            match.CheckpointCount,
            match.InputCount,
            Winner = result.Winner,
            Loser = loser,
            AlternativeWinner = alternative.Winner,
            Fingerprint = match.FinalFingerprint
        }, casePrefix:"RECORDED_PAIR.RecordedRounds");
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
