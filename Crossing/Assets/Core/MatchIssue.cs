#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static System.FormattableString;

namespace Crossing
{
    // Match data never travels over a player link. The helper stages a private
    // .rcm. The local desk adds the report and optional scenario before publish.
    public sealed partial class MatchLibrary
    {
        public const string IssueFolder = "RidgeIssues";

        private string IssuePath(string id)
        {
            if (!ValidId(id)) throw new InvalidDataException("Invalid capture identifier.");
            string parent = Path.GetDirectoryName(Folder) ?? throw new DirectoryNotFoundException();
            return Path.Combine(parent, IssueFolder, id);
        }

        internal string StageIssue(RecordedMatch source)
        {
            if (source.Staged || source.Scale.PhysicalRevision != scale.PhysicalRevision)
                throw new InvalidDataException("A capture requires a played match.");
            string id = Guid.NewGuid().ToString("N");
            string folder = IssuePath(id) + ".partial";
            // Reuse the private-library ancestor checks, owner-only creation
            // and append-only commit. A failed staging write is never a save.
            var parent = new DirectoryInfo(Path.GetDirectoryName(folder)!);
            if (!Exists(parent)) new MatchLibrary(parent.FullName, scale, freeSpace).CreateFolder();
            var destination = new MatchLibrary(folder, scale, freeSpace);
            var directory = new DirectoryInfo(folder);
            if (Exists(directory)) throw new IOException("Capture already exists.");
            destination.CreateFolder();
            if (!Exists(directory)) throw new DirectoryNotFoundException();
            using var data=source.Compress();
            WriteNew(Path.Combine(folder, "match.rcm"), data.Length, freeSpace(folder),data.Drain);
            return id;
        }

        public void FinishIssue(string id, MatchIssue issue, Func<MatchIssue,string> serialize)
        {
            string final = IssuePath(id), folder = final + ".partial";
            if (!Exists(new DirectoryInfo(folder))) throw new DirectoryNotFoundException();
            using (var reader = Open(Path.Combine(folder, "match.rcm")))
            {
                long size = reader.BaseStream.Length;
                if (size < 1 || size > RecordedMatch.FileLimit) throw new InvalidDataException();
                byte[] data = reader.ReadBytes((int)size);
                var source = RecordedMatch.Decode(data, scale);
                issue.Bind(source, RecordedMatch.Hex(MatchRecording.Fingerprint(data)).ToLowerInvariant());
            }
            void Write(string filename, string text)
            {
                byte[] bytes = Utf8.GetBytes(text);
                WriteNew(Path.Combine(folder, filename), bytes.Length, freeSpace(folder), w => w.Write(bytes));
            }
            if (issue.Test != IssueTest.None) Write("steps.json", issue.Steps());
            Write("issue.json", serialize(issue));
            Directory.Move(folder, final);
        }
    }

    public sealed partial class RidgeWatch
    {
        // This hold belongs to the local observer. It neither grants replay
        // transport to a running game nor records a player's Pause command.
        public bool CanCaptureLiveIssue(MatchRecording? owner) =>
            live != null && !Reviewing && !ReviewPending && Tick > 0 && !Finished && !live.StagedSource &&
            owner != null && owner == live.Recording && RecordingError == null;

        public bool PauseForIssue(MatchRecording? owner)
        {
            if (paused || !CanCaptureLiveIssue(owner)) return false;
            paused = true;
            return true;
        }

        public void ResumeAfterIssue()
        {
            if (live != null) paused = false;
        }

        public bool CanCaptureReplayIssue => archive is { Staged:false };
        // The sidecar describes the independent .rcm written beside it.
        public int RecordingApplied => cursor?.Applied ?? shown?.LocalApplied ?? live?.Recording?.InputCount ?? 0;
        public (int Tick,long Applied) RecordingOrigin =>
            (archive?.StartTick ?? (shown is { } display ? display.History?.StartTick : live?.Recording?.SegmentStartTick) ?? 0,
                Applied-RecordingApplied);

        // Take a value copy of the displayed cursor. Do not reopen a potentially
        // replaced menu file, read the mutable player on a worker or retain its future.
        public Task<string?> CaptureIssue(MatchLibrary library, int viewer, int tick, long applied)
        {
            var segment=archive;
            if (!PlaybackPaused || Tick != tick || Applied != applied || segment?.Staged == true ||
                segment == null && !CanCaptureLiveIssue(live?.Recording) ||
                !(game.IsParticipantSeat(viewer) || viewer == All && CanWatchAll))
                return Task.FromResult<string?>(null);
            int localApplied=RecordingApplied;
            // The player can close the draft and resume before disk I/O ends.
            // Freeze the owned history on this thread, leaving its recorder attached.
            try
            {
                if(segment!=null)
                    return Task.Run<string?>(() => library.StageIssue(
                        tick == segment.EndTick && localApplied == segment.InputCount ? segment :
                        segment.Window(segment.StartTick,tick,0,localApplied)));
                if(shown is { } display)
                {
                    // Pin the displayed prefix, even if a later batch is
                    // still running. Never wait for or copy that future.
                    var prefix=display.History;
                    if(prefix==null || prefix.End.Tick!=tick || prefix.End.Applied!=localApplied)
                        return Task.FromResult<string?>(null);
                    var chain=display.Chain;
                    return Task.Run<string?>(() => library.StageIssue(chain?.ExportTail()??prefix.Export()));
                }
                if(live?.Recording is MatchRecording owner)
                {
                    DrainLive();
                    var captured=owner.FreezeChain();
                    if(captured.EndTick!=tick || captured.EndApplied!=applied)
                        return Task.FromResult<string?>(null);
                    return Task.Run<string?>(()=>library.StageIssue(captured.ExportTail()));
                }
                return Task.FromResult<string?>(null);
            }
            catch (Exception e) { return Task.FromException<string?>(e); }
        }
    }

    public enum IssueTest { None, Position, Actor, Arrive, FinishQueue, LoseSight }

    // Plain serializable fields support the player's existing JSON serializer.
    // The private recording is authoritative. Everything displayed in the sidecar
    // uses only this viewer's filtered reports, order history and local diagnostics.
    [Serializable]
    public sealed class MatchIssue
    {
        public const int StepsVersion = 3;

        [Serializable] public struct Observation
        {
            public int id, seat, x, y, health;
            public byte damagedBraces;
            public string kind;
        }
        [Serializable] public struct Impact
        {
            public int tick, source, target, x, y, z, tx, ty, tz, damage, repaired;
            public long serial, launchSerial;
            public short boreX, boreY, boreZ;
            public bool lethal;
            public string outcome, phase;
            public byte brace;
        }
        [Serializable] public struct Action
        {
            public int tick, applied, unit, x, y, heading, flags, x2, y2, field, value, revision;
            public string action, scope;
            public bool accepted;
        }
        [Serializable] public struct Receipt
        {
            public long sequence;
            public int tick, unit, ticket;
            public string action, stage, reason;
        }
        // Local LateUpdate samples. Pointer queue time covers event to dispatch.
        // The other clocks measure submission to repaint, receipt and the first
        // visible pose submitted. None measure display latency.
        // A live seat has local sequence numbers but no private AI input cursor.
        [Serializable] public struct FlightFrame
        {
            public int frame, viewer, tick, applied, revision, contacts, events;
            public long eventSerial, effectsThrough;
            public int pendingOrders, collections;
            public long submitted, decided, march;
            public double pointerQueueMs, previewMs, decisionMs, acceptanceMs, movementMs;
            public int cpuLevel, gpuLevel, thermalLevel, reclaimLevel;
            public int pressureFrame, thermalState;
            public bool pressureSampled, memoryWarning, lowPower;
            public ulong metalAllocated, metalRecommended;
            public double wall;
            // Zero means no Watch clock, or no completed rate sample yet.
            // The requested rate can change within a retained stall window.
            public double requestedX, achievedX;
            public bool liveWatch;
            public float gapMs, x, y, z, distance, pitch, yaw;
            public bool paused;
        }
        public const int HistoryFrames=600, RecoveryFrames=60;
        public const int HitchMs=100;
        public FlightFrame[] flight=Array.Empty<FlightFrame>();
        public int hitchFrame=-1;

        public string description = "", build = "", engine = "", quality = "", graphics = "";
        public float[] pose = Array.Empty<float>(), eye = Array.Empty<float>();
        public float fov, renderScale, lodBias;
        public int width, height, effects, vSync, targetFrameRate;
        public string localSettings="";

        public int version = 1, tick, applied, inputs, checkpoint, viewer, revision, simulation, stock, rare;
        public long eventSerial, effectsThrough;
        public int boardVersion, aimRevision, guardSpeedMmPerSecond;
        public string patrolGeometry = "";
        // "replay" indicates an exact archive input cursor, including a frozen
        // local Watch recording. "paused" describes the authority, not its viewer.
        public bool hasSeed, paused, replay;
        public int seed, inspected;
        public string board, surveyStamp, rules, settings, expectation, sourceSha256 = "", finalFingerprint = "";
        public int[] selected;
        public Observation[] contacts = Array.Empty<Observation>();
        public Impact[] events = Array.Empty<Impact>();
        public Action[] commands = Array.Empty<Action>(), admin = Array.Empty<Action>();
        public Receipt[] receipts = Array.Empty<Receipt>();
        public IssueTest Test { get; }
        private Contact? subject;
        private bool stepPending;

        // A public terrain stamp cannot identify a seat's discoveries.
        // Hold just its authorized facts until binding the private recording.
        // Neither this transient check nor its inputs enter issue.json.
        private readonly (int Viewer,int Active,int Sight,int Control) grants;
        private readonly (int X,int Y,int Amount,int Date,bool Current)[] readings;

        private static (int,int,int,int,bool)[] Deposits(DuelView v)
        {
            var map=v.Layout;
            if(map.HasPrivateDeposits || map.DepositProposal || map.SiteTotal!=v.Remaining.Length ||
                map.SiteTotal!=v.SurveyTicks.Length || map.DisclosedDeposits!=v.DisclosedSeams())
                throw new InvalidDataException("Invalid capture deposit projection.");
            var result=new (int,int,int,int,bool)[map.SiteTotal];
            for(int i=0;i<result.Length;i++)
            {
                if(!map.TrySite(i,out var point) && (v.Remaining[i]>=0 || v.SurveyTicks[i]>=0 || v.Observed(i)))
                    throw new InvalidDataException("Unpermitted deposit reading in capture.");
                result[i]=(point.X,point.Y,v.Remaining[i],v.SurveyTicks[i],v.Observed(i));
            }
            return result;
        }

        public MatchIssue(DuelView view, int viewer, int[] selected, int inspected, IssueTest test, int replayApplied = -1)
        {
            replay = replayApplied >= 0;
            if (view.Map != Arena.Ridge || replayApplied < -1 ||
                !(view.IsParticipantSeat(viewer) && !view.IsAllSeatsObserver && viewer == view.Seat ||
                  viewer == RidgeWatch.All && view.IsAllSeatsObserver && replay && test == IssueTest.None) ||
                !replay && (!view.Solo || viewer != 0 || view.Tick <= 0 || !view.Paused || view.Winner >= 0))
                throw new InvalidDataException("Unavailable capture perspective.");
            this.viewer = viewer;
            grants=(viewer,view.ActiveMask,view.SightMask,view.ControlMask);
            readings=Deposits(view);
            this.selected = selected;
            this.inspected = inspected;
            tick = view.Tick;
            applied = replayApplied;
            paused = view.Paused;
            revision = view.ConfigRevision;
            simulation = Duel.SimulationVersion;
            guardSpeedMmPerSecond=view.GuardSpeedMmPerSecond;
            aimRevision=RidgeMountGeometry.AimRevision;
            patrolGeometry=RidgeMountGeometry.Identity();
            board = view.Layout.Code;
            surveyStamp = Invariant($"{view.Layout.SurveyStamp:X16}");
            boardVersion=RidgeMap.Version;
            rules = view.Config.Digest;
            settings = view.Config.Encode();
            stock = view.Stock;
            rare = view.Rare;
            eventSerial = view.EventSerial;
            effectsThrough = view.EffectsThrough;
            Test = test;
            expectation = test.ToString();
        }

        internal void Bind(RecordedMatch source, string sha)
        {
            if (viewer!=grants.Viewer || source.Staged || source.EndTick != tick || replay && source.InputCount != applied)
                throw new InvalidDataException("Capture cursor changed.");
            if (flight.Length>HistoryFrames+RecoveryFrames || flight.Any(f =>
                f.viewer!=viewer || f.tick<0 || f.tick>tick ||
                (replay ? f.tick<source.StartTick || f.applied<source.Position(f.tick,true) ||
                          f.applied>source.Position(f.tick)
                        : f.applied!=-1)))
                throw new InvalidDataException("Diagnostic window outside the captured perspective or cursor.");
            // Solo reports carry no recording ordinal. A rollover can leave
            // valid earlier samples in the local flight buffer, outside the
            // independently staged segment. Clip them at its verified start.
            if(!replay && flight.Any(f=>f.tick<source.StartTick))
            {
                flight=flight.Where(f=>f.tick>=source.StartTick).ToArray();
                if(!flight.Any(f=>f.frame==hitchFrame)) hitchFrame=-1;
            }
            applied = source.InputCount;
            inputs = applied - source.Position(tick, true);
            var cursor = source.Open(tick, applied);
            checkpoint = cursor.RestoredTick;
            var game = cursor.Game;
            stepPending = game.StepPending;
            if (!replay && (!game.Solo || viewer != 0 || !game.Paused || game.StepPending ||
                game.Winner >= 0 || !game.AllActiveSeatsReady) || !(game.IsParticipantSeat(viewer) || viewer == RidgeWatch.All && game.CanWatch))
                throw new InvalidDataException("Capture permission changed.");
            var v = cursor.Observe(viewer);
            if(grants!=(viewer,v.ActiveMask,v.SightMask,v.ControlMask) || !readings.SequenceEqual(Deposits(v)))
                throw new InvalidDataException("Capture grants or observed deposits changed.");
            if (v.Map != Arena.Ridge || v.Layout.Code != board || boardVersion!=RidgeMap.Version ||
                Invariant($"{v.Layout.SurveyStamp:X16}")!=surveyStamp || v.ConfigRevision != revision ||
                simulation != Duel.SimulationVersion ||
                v.GuardSpeedMmPerSecond!=guardSpeedMmPerSecond || guardSpeedMmPerSecond!=source.GuardSpeedMmPerSecond ||
                aimRevision!=RidgeMountGeometry.AimRevision ||
                patrolGeometry!=RidgeMountGeometry.Identity() ||
                v.Config.Encode() != settings || v.Paused != paused || v.Stock != stock || v.Rare != rare ||
                v.EventSerial != eventSerial)
                throw new InvalidDataException("The displayed report no longer matches the recording.");
            sourceSha256 = sha;
            finalFingerprint = source.FinalFingerprint;
            hasSeed = source.Seed.HasValue;
            seed = source.Seed.GetValueOrDefault();
            var selection = new HashSet<int>(selected);
            selected = v.Units.Where(c => c.Seat == viewer && selection.Contains(c.Id)).Select(c => c.Id).ToArray();
            subject = v.Units.Find(c => c.Id == inspected);
            inspected = subject?.Id ?? 0;
            contacts = v.Units.Select(c => new Observation { id=c.Id, seat=c.Seat, kind=c.Kind.ToString(),
                x=c.X, y=c.Y, health=c.Health, damagedBraces=(byte)c.Detail.DamagedBraces }).ToArray();
            // A seek suppresses playback of historic cues, but the seat's
            // authorized event journal remains inspectable. Respect the
            // authority's separate retirement boundary for narrowed sight.
            events = v.Events.Where(e => e.Serial > v.EffectsThrough && e.Serial <= eventSerial).Select(e =>
                new Impact { tick=e.Tick, serial=e.Serial, source=e.Source, target=e.Target, x=e.X, y=e.Y, z=e.Z,
                    tx=e.TX, ty=e.TY, tz=e.TZ, damage=e.Damage, repaired=e.Repaired, lethal=e.Lethal,
                    boreX=e.BoreX, boreY=e.BoreY, boreZ=e.BoreZ, brace=(byte)e.Brace,
                    outcome=e.Outcome.ToString(), phase=e.Phase.ToString(), launchSerial=e.LaunchSerial }).ToArray();
            var edits = new List<Action>();
            var recent = new Queue<Action>();
            for (int i=0; i<applied; i++)
            {
                var record = source.Input(i);
                if (record.Seat != viewer || record.Origin != InputOrigin.Player) continue;
                var d = record.Order;
                string scope = d.Action switch
                {
                    Maneuver.TuneActor => "Actor", Maneuver.TuneFuture => "Future",
                    Maneuver.Tune => RidgeScope.Supported(d.Unit) ? "Type" : "Global",
                    Maneuver.Step or Maneuver.Pause => "Clock", _ => ""
                };
                bool edit = d.Action is Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture;
                var item = new Action { tick=record.Tick, applied=i+1, unit=d.Unit, action=d.Action.ToString(),
                    x=d.X, y=d.Y, heading=d.Heading, flags=(int)d.Flags, x2=d.X2, y2=d.Y2,
                    field=d.Action==Maneuver.TuneActor ? RidgeScope.Index(d.X) : edit ? d.Unit : -1,
                    value=d.Action==Maneuver.TuneActor ? RidgeScope.Value(d.X) : edit ? d.X : 0,
                    revision=edit ? d.Y : -1,
                    scope=scope, accepted=record.Accepted };
                if (scope.Length != 0 && viewer == 0 && v.Solo) edits.Add(item);
                if (recent.Count == 64) recent.Dequeue();
                recent.Enqueue(item);
            }
            commands = recent.ToArray();
            admin = edits.ToArray();
            if (!Allowed(Test, v, subject)) throw new InvalidDataException("Unavailable scenario expectation.");
        }

        public static bool Allowed(IssueTest test, DuelView view, Contact? actor)
        {
            if (test == IssueTest.None) return true;
            if (view.IsAllSeatsObserver) return false;
            if (test == IssueTest.Position) return true;
            if (actor == null) return false;
            if (test == IssueTest.Actor) return true;
            if (view.Winner >= 0 || view.Paused && (!view.Solo || view.Seat != 0)) return false;
            if (actor.Seat != view.Seat) return test == IssueTest.LoseSight;
            return test == IssueTest.Arrive && actor.State == Work.Move ||
                test == IssueTest.FinishQueue && actor.Jobs.Length > 0;
        }

        // Only fixed names and integers enter the scenario grammar. Free
        // text never becomes an assertion, a directive or a filesystem path.
        internal string Steps()
        {
            string actor = "", extra = "", branch = "";
            if (Test != IssueTest.Position)
            {
                var c = subject ?? throw new InvalidDataException();
                actor = Invariant($@"""actors"":{{""subject"":{{""id"":{c.Id},""seat"":{c.Seat}}}}},");
                if (Test == IssueTest.Actor)
                    extra = Invariant($@",""subject.Health"":{c.Health},""subject.X"":{c.X},""subject.Y"":{c.Y}");
            }
            string expect = Invariant($@"{{""expect"":{{""view.Tick"":{tick},""view.ConfigRevision"":{revision},""view.Stock"":{stock},""view.Rare"":{rare}{extra}}}}}");
            if (Test is IssueTest.Arrive or IssueTest.FinishQueue or IssueTest.LoseSight)
            {
                // These predictions need time beyond the captured recording.
                branch = @"""ai"":[],";
                if (stepPending) expect += @", {""advance"":1}";
                if (paused) expect += @", {""order"":{""action"":""Pause"",""unit"":0}}";
                string goal = Test switch
                {
                    IssueTest.Arrive => Invariant($@"""subject.X"":{subject!.TargetX},""subject.Y"":{subject.TargetY}"),
                    IssueTest.FinishQueue => @"""subject.jobs"":0",
                    _ => @"""subject.visible"":false"
                };
                expect += Invariant($@", {{""waitUntil"":{{""expect"":{{{goal}}},""timeout"":{60*Duel.Rate}}}}}");
            }
            return Invariant($@"{{""version"":{StepsVersion},""tick"":{tick},""applied"":{applied},""perspective"":{viewer},{branch}{actor}""steps"":[{expect}]}}");
        }
    }
}
