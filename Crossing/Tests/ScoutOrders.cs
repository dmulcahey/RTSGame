#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal ((int X,int Y) Point,int Tick)[] ScoutGoalDates(int seat) =>
            opponents[seat]!.ScoutGoalDates();

        internal ((int X,int Y) Point,int Tick,bool Prospect)[] ScoutSurvey(int seat) =>
            opponents[seat]!.ScoutSurvey();

        internal void ObserveScoutFixture(int seat) =>
            opponents[seat]!.ObserveScoutFixture(ControllerView(seat).Rules);

        internal readonly struct ScoutMarchProbe
        {
            internal readonly int Building,Last;
            internal readonly (int X,int Y) Goal;
            internal readonly bool District;
            internal readonly Directive Order;

            internal ScoutMarchProbe(int building,(int X,int Y) point,int last,bool district,Directive order)
            { Building=building; Goal=point; Last=last; District=district; Order=order; }
        }

        private static readonly ConditionalWeakTable<Duel,List<ScoutMarchProbe>> scoutObservers=new();

        partial void ScoutMarchSubmitted(int seat,int tick,int building,(int X,int Y) point,int last,
            bool district,Directive order,bool accepted,int input)
        {
            if(!accepted || !scoutObservers.TryGetValue(this,out var scoutMarches)) return;
            if(input>=0)
            {
                var recorded=recording!.Input(input);
                if(!recorded.Accepted || recorded.Origin!=InputOrigin.Controller || recorded.Tick!=tick ||
                    recorded.Seat!=seat || !recorded.Order.Same(order))
                    throw new InvalidOperationException($"Scout {order.Unit} did not commit its attributed march to the input stream");
            }
            scoutMarches.Add(new ScoutMarchProbe(building,point,last,district,order));
        }

        internal ScoutMarchProbe[] ThinkScoutOrders(int seat)
        {
            var scoutMarches=new List<ScoutMarchProbe>();
            if(!scoutObservers.TryAdd(this,scoutMarches)) throw new InvalidOperationException("Overlapping scout observations.");
            try
            {
                Think(seat);
                return scoutMarches.ToArray();
            }
            finally { scoutObservers.Remove(this); }
        }

        internal void CheckScoutPriority(DuelView report,(int X,int Y) first,(int X,int Y) second,(int X,int Y) recent) =>
            opponents[report.Seat]!.CheckScoutPriority(report,first,second,recent);

        private sealed partial class RidgeOpponent
        {
            internal ((int X,int Y) Point,int Tick)[] ScoutGoalDates() =>
                search.Where(goal=>goal.BuildingId==0).Select(goal=>(goal.Point,goal.Last)).ToArray();

            internal ((int X,int Y) Point,int Tick,bool Prospect)[] ScoutSurvey() =>
                search.Where(g=>g.BuildingId==0).Select(g=>(g.Point,g.Last,g.Prospect)).ToArray();

            internal void ObserveScoutFixture(DuelView report)
            {
                using var plan=new Decision(report,null);
                Survey(report,plan.Seen,plan);
            }

            internal void CheckScoutPriority(DuelView report,(int X,int Y) first,(int X,int Y) second,(int X,int Y) recent)
            {
                var choices=Enumerable.Range(0,search.Count).Where(i=>search[i].BuildingId==0 &&
                    (search[i].Point==first || search[i].Point==second || search[i].Point==recent)).ToArray();
                int Goal((int X,int Y) point)=>choices.Single(i=>search[i].Point==point);
                int older=Goal(first), other=Goal(second), newer=Goal(recent);
                var ranking=Enumerable.Range(0,search.Count).Where(i=>i!=older && i!=newer).ToHashSet();
                // Preserve the historical closer-newer contrast with the
                // first stale area. The other scout's claim still has to
                // independently reserve the second stale area.
                bool compete=search[newer].Last>Math.Max(search[older].Last,search[other].Last);
                var ignored=Enumerable.Range(0,search.Count).Where(i=>i!=older && i!=other && (!compete || i!=newer)).ToHashSet();
                var claimed=new HashSet<int>();
                foreach(var scout in report.Units.Where(c=>c.Seat==report.Seat && c.Kind==Hull.Scout))
                {
                    if(Destination(report,scout,unavailable:ranking)!=older)
                        throw new InvalidOperationException($"Scout {scout.Id} did not prefer older observation {first} over {recent}");
                    int goal=Destination(report,scout,claimed,ignored);
                    if(goal!=older && goal!=other || !claimed.Add(goal))
                        throw new InvalidOperationException($"Scout {scout.Id} did not claim a distinct stale observation");
                }
                if(!claimed.SetEquals(new[]{older,other}))
                    throw new InvalidOperationException("The scouts did not independently claim both stale districts.");
            }
        }
    }

    public static partial class DuelChecks
    {
        internal sealed record ScoutInputs(int Seat,int Span,int EntryEnd,int Enemy,int Recruited,int Eye,
            int Near,int Far,int Tick);
        internal sealed record ScoutReconInputs(int Seat,int Span,int First,int Second,int Tick);
        internal sealed record ScoutLandingInputs(int Seat,int Chosen,int EntryEnd,int Rig,int Hall,int Tick);
        internal sealed record ScoutPriorityInputs(int Seat,int Span,int EntryEnd,int Rig,int Enemy,int Recruited,int Eye,int Tick);
        internal sealed record ScoutDefendedInputs(ScoutLandingInputs Landing,int Tick,int RigX,int RigY,
            int GuardX,int GuardY,int Alternate,int West,int East);

        private sealed record ScoutLandingCut(Duel Game,int Seat,int Rig,int Enemy,int Span,int EntryEnd);

        private static RidgeMap ScoutBoard() => PassageBoard(m=>FieldSlot(m)==m.PublicCount && m.FieldCount>1,
            "alternative field sites");

        internal static (Duel Game,ScoutLandingInputs Inputs) AuthorScoutLanding(int seat)
        {
            if((uint)seat>=RidgeCapacity.PairedSeats) throw new ArgumentOutOfRangeException(nameof(seat));
            return PrepareScoutLanding(Scenario.Situation.Proposals(ScoutBoard()),seat);
        }

        internal static (Duel Game,ScoutPriorityInputs Inputs) AuthorScoutPriority(int seat)
        {
            var (d,inputs)=AuthorScoutLanding(seat);
            RefitScoutRig(d,inputs);
            var (_,landing)=ScoutLanding(d,inputs,-1);
            var field=OpenScoutShortcut(landing ?? throw new InvalidOperationException("Missing hidden landing."));
            var (_,_,rig,enemy,span,end)=field.Landing;
            return (d,new ScoutPriorityInputs(seat,span,end,rig,enemy,field.Recruited,field.Eye,d.Tick));
        }

        internal static (Duel Game,ScoutInputs Inputs) AuthorScout(int seat)
        {
            var (d,inputs)=AuthorScoutPriority(seat);
            return (d,AuthorDepotMemory(ScoutFieldAt(d,inputs)));
        }

        internal static (Duel Game,ScoutInputs Inputs) AuthorScoutLegacy(int seat)
        {
            var (d,inputs)=AuthorScoutPriority(seat);
            return (d,AuthorDepotMemory(ScoutFieldAt(d,inputs),legacy:true));
        }

        internal static IEnumerable<Checks.Family> ScoutOrderFamilies()
        {
            yield return Checks.Family.Probe(ScoutPrivateLanding,"DuelChecks.ScoutOrders.PrivateLanding");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                int owner=seat;
                yield return Checks.Family.Probe(()=>ScoutSavedRecon(owner),$"DuelChecks.ScoutOrders.Approaches.{owner}");
                yield return Checks.Family.Probe(()=>ScoutSavedLanding(owner,false),$"DuelChecks.ScoutOrders.Landing.{owner}");
                yield return Checks.Family.Probe(()=>ScoutSavedLanding(owner,true),$"DuelChecks.ScoutOrders.BlockedLanding.{owner}");
                yield return Checks.Family.Probe(()=>ScoutSavedDefended(owner),$"DuelChecks.ScoutOrders.Defended.{owner}");
                yield return Checks.Family.Probe(()=>ScoutSavedPriority(owner),$"DuelChecks.ScoutOrders.Priority.{owner}");
                yield return Checks.Family.Probe(()=>ScoutSavedMemory(owner),$"DuelChecks.ScoutOrders.Remembered.{owner}");
                yield return Checks.Family.Probe(()=>ScoutSavedMemory(owner,legacy:true),$"DuelChecks.ScoutOrders.LegacyRemembered.{owner}");
            }
        }

        private static void ScoutPrivateLanding()
        {
            // Each paired comparator uses one fresh, private realization.
            // The guarded alternate has its own supported landing geometry.
            var map=ScoutBoard().WithPrivateDeposits();
            var opposed=ScoutDefendedBoard().WithPrivateDeposits();
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var (fresh,freshInputs)=PrepareScoutLanding(map,seat);
                RefitScoutRig(fresh,freshInputs,$"fresh-{seat}-refit");
                var (empty,_)=ScoutLanding(ScoutComparison(fresh)(),freshInputs,0,timing:$"fresh-{seat}-empty");
                var (hidden,crossing)=ScoutLanding(fresh,freshInputs,-1,timing:$"fresh-{seat}-hidden");
                Require(empty.SequenceEqual(hidden),$"Seat {seat} changed fresh orders for an unseen patrol");
                Scenario.ObserveOutcome($"fresh-{seat}-matching-dispatch",new
                {
                    Seat=seat, ComparedBytes=empty.Length, Matches=empty.SequenceEqual(hidden)
                });
                using(Scenario.TimedGameplay(fresh,$"fresh-{seat}-remembered"))
                {
                    var field=OpenScoutShortcut(crossing ?? throw new InvalidOperationException("Missing fresh hidden landing."));
                    UseScoutShortcut(fresh,AuthorDepotMemory(field,legacy:true),$"fresh-{seat}-remembered",legacy:true);
                }
                var (defended,inputs)=PrepareScoutDefended(opposed,seat,$"fresh-{seat}-defended-refit");
                ScoutLanding(defended,inputs.Landing,1,(inputs.GuardX,inputs.GuardY),timing:$"fresh-{seat}-defended");
            }
            Console.WriteLine("PASS both seats on fresh private empty, hidden and defended scout crossings");
        }

        private static void ScoutSavedLanding(int seat,bool blocked)
        {
            string id=$"scout-landing-{seat}";
            var (landing,inputs)=Scenario.Situation.Load<ScoutLandingInputs>(id,startGameplay:false);
            Require(inputs.Seat==seat,"Saved scout landing belongs to another seat");
            RefitScoutRig(landing,inputs,"landing-refit");
            if(blocked)
            {
                ScoutLanding(landing,inputs,1,blocked:true,timing:"blocked-landing");
                Console.WriteLine($"PASS seat {seat} blocked scout landing retained its unspent stock");
                return;
            }
            var clear=ScoutComparison(landing)();
            Scenario.Situation.CompareBranch(id,clear,"empty-landing");
            var (empty,_)=ScoutLanding(clear,inputs,0,timing:"empty-landing");
            var (hidden,_)=ScoutLanding(landing,inputs,-1,timing:"hidden-landing");
            Require(empty.SequenceEqual(hidden),$"Seat {seat} changed orders for an unseen patrol");
            Scenario.ObserveOutcome("matching-dispatch",new
            {
                Seat=seat, ComparedBytes=empty.Length, Matches=empty.SequenceEqual(hidden)
            });
            Console.WriteLine($"PASS seat {seat} matched empty and unseen-patrol dispatch before the live crossing");
        }

        private static void ScoutSavedDefended(int seat)
        {
            string id=$"scout-defended-{seat}";
            var (defended,inputs)=Scenario.Situation.Load<ScoutDefendedInputs>(id,startGameplay:false);
            Require(AtScoutDefendedCut(defended,inputs,seat),"Saved opposed crossing lost its fitted and reachable rig");
            var branch=ScoutComparison(defended);
            var clear=branch();
            var manual=branch();
            Scenario.Situation.CompareBranch(id,clear,"empty-landing");
            Scenario.Situation.CompareBranch(id,manual,"manual-paid-landing");
            ScoutLanding(clear,inputs.Landing,0,timing:"empty-landing");
            CheckScoutDefendedPayment(manual,inputs,timing:"manual-paid-landing");
            ScoutLanding(defended,inputs.Landing,1,(inputs.GuardX,inputs.GuardY),timing:"defended-landing");
            Console.WriteLine($"PASS seat {seat} paid a legal alternate at the defended crossing");
        }

        private static void ScoutSavedPriority(int seat)
        {
            var (d,inputs)=Scenario.Situation.Load<ScoutPriorityInputs>($"scout-priority-{seat}",startGameplay:false);
            Require(inputs.Seat==seat,"Saved scout priority belongs to another seat");
            CheckScoutPublicPriority(ScoutFieldAt(d,inputs),$"scout-priority-{seat}");
            Console.WriteLine($"PASS seat {seat} prioritized unobserved public ground over remembered depots");
        }

        private static void ScoutSavedMemory(int seat,bool legacy=false)
        {
            var (d,inputs)=Scenario.Situation.Load<ScoutInputs>(legacy ? $"scout-legacy-{seat}" : $"scout-{seat}");
            Require(inputs.Seat==seat,"Saved scout situation belongs to another seat");
            UseScoutShortcut(d,inputs,legacy ? "legacy-remembered" : "remembered",legacy);
            Console.WriteLine($"PASS seat {seat} used a surveyed crossing, reacquired distinct depots and released its spotter");
        }

        private static Func<Duel> ScoutComparison(Duel source)
        {
            var seats=Enumerable.Range(0,source.SeatCount).ToArray();
            var packets=seats.Select(seat=>SeatPacket(source.View(seat))).ToArray();
            var checkpoint=source.CaptureCheckpoint();
            var knowledge=source.CaptureKnowledge();
            var opening=MatchRecording.Checkpoint(source,0);
            byte[] Window(Duel game,MatchMark mark)
            {
                using var bytes=new System.IO.MemoryStream();
                using var writer=new System.IO.BinaryWriter(bytes);
                MatchKnowledge.Window(game,mark).WriteWindow(writer);
                return bytes.ToArray();
            }
            var window=Window(source,opening);

            return () =>
            {
                var game=checkpoint.Restore();
                game.RestoreKnowledge(knowledge);
                var cut=MatchRecording.Checkpoint(game,0);
                Require(game.Tick==opening.Tick && cut.Hash.SequenceEqual(opening.Hash) &&
                    seats.All(seat=>SeatPacket(game.View(seat)).SequenceEqual(packets[seat])) &&
                    Window(game,cut).SequenceEqual(window),
                    "Scout comparison did not preserve the same state and full seat knowledge before staging");
                return Scenario.Staged(game);
            };
        }

        internal static (Duel Game,ScoutReconInputs Inputs) AuthorScoutRecon(int seat)
        {
            var cfg=Preset((GridField("fog"),1),(GridField("thinkTicks"),15),(GridField("startAlloy"),0));
            var occupied=Scenario.Situation.DepositSurvey(RidgeMap.Reference,$"scout-approach-{seat}",
                $"RIDGE_ROLES.DuelChecks.ScoutOrders.Approaches.{seat}");
            var (d,span)=DeployedFieldDeck("scout approaches",new[]
                { (Hull.Scout,-6000,0), (Hull.Scout,-3500,0), (Hull.Scout,3500,0), (Hull.Scout,6000,0) },
                cfg,occupiedSurvey:occupied);
            SurveyPendingScoutDeposits(d,seat);
            var opening=ShelterPacket(d,seat);
            var map=opening.Layout;
            var hq=Own(d,seat,Hull.Base);
            int direction=RidgeBridgePermit.EndOf(map,span,hq.X,hq.Y)==0 ? -1 : 1;
            int first=FieldDeckActor(d,seat,Hull.Scout,span,direction*3500);
            int second=FieldDeckActor(d,seat,Hull.Scout,span,direction*6000);
            // Ready and the deck edits have their own trace. The recon case
            // starts after those edits with an independent, empty input cursor.
            var isolated=d.CaptureCheckpoint().Restore();
            isolated.RestoreKnowledge(d.CaptureKnowledge());
            return (Scenario.Staged(isolated),new ScoutReconInputs(seat,span,first,second,d.Tick));
        }

        // Only the binding to the replay changes when the same geology is
        // authored under a new simulation. The recorded deposit draw is input.
        private static JsonElement ScoutDepositAuthority(Duel game,int seat)
        {
            string recipe=$"scout-approach-{seat}";
            var origin=Scenario.Situation.DepositSurvey(RidgeMap.Reference,recipe,
                $"RIDGE_ROLES.DuelChecks.ScoutOrders.Approaches.{seat}",out var evidence);
            if(!evidence.TryGetProperty("Source",out var source) || source.ValueKind!=JsonValueKind.String ||
                source.GetString()!=$"Tests/Fixtures/Situations/{recipe}/original.rcm" ||
                !origin.SameDeposits(game.TestPhysicalDeposits))
                throw new InvalidDataException($"Recorded private survey disagrees with {recipe}.");
            return evidence;
        }

        private static bool ScoutHistoryBinding(string name) => name is "HistorySha256" or "CheckpointSha256";

        internal static byte[] RebindScoutDepositHistory(Duel game,RecordedMatch cut,int seat)
        {
            var evidence=ScoutDepositAuthority(game,seat);
            if(!evidence.TryGetProperty("HistorySha256",out var history) || history.ValueKind!=JsonValueKind.String ||
                !evidence.TryGetProperty("CheckpointSha256",out var checkpoint) || checkpoint.ValueKind!=JsonValueKind.String)
                throw new InvalidDataException($"Missing scout approach {seat} history binding.");
            using var bytes=new MemoryStream();
            using(var writer=new Utf8JsonWriter(bytes,new JsonWriterOptions { Indented=true }))
            {
                writer.WriteStartObject();
                foreach(var property in evidence.EnumerateObject())
                {
                    if(property.NameEquals("HistorySha256"))
                        writer.WriteString(property.Name,ScenarioFiles.Hash(cut.Encode()).ToLowerInvariant());
                    else if(property.NameEquals("CheckpointSha256"))
                        writer.WriteString(property.Name,cut.FinalFingerprint.ToLowerInvariant());
                    else property.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            bytes.WriteByte((byte)'\n');
            return bytes.ToArray();
        }

        internal static void VerifyScoutDepositHistory(Duel game,RecordedMatch cut,int seat,byte[]? candidate=null)
        {
            var tracked=ScoutDepositAuthority(game,seat);
            using var companion=candidate==null ? null : JsonDocument.Parse(candidate);
            var evidence=companion?.RootElement ?? tracked;
            if(companion!=null)
            {
                var original=tracked.EnumerateObject().Where(p=>!ScoutHistoryBinding(p.Name))
                    .ToDictionary(p=>p.Name,p=>JsonSerializer.Serialize(p.Value),StringComparer.Ordinal);
                if(evidence.ValueKind!=JsonValueKind.Object)
                    throw new InvalidDataException($"Malformed scout approach {seat} geology companion.");
                var fields=new HashSet<string>(StringComparer.Ordinal);
                foreach(var property in evidence.EnumerateObject())
                    if(!fields.Add(property.Name) || !ScoutHistoryBinding(property.Name) &&
                        (!original.Remove(property.Name,out string? expected) ||
                            JsonSerializer.Serialize(property.Value)!=expected))
                        throw new InvalidDataException($"Changed scout approach {seat} geology companion.");
                if(original.Count!=0)
                    throw new InvalidDataException($"Incomplete scout approach {seat} geology companion.");
            }
            bool Matches(string key,string expected) => evidence.TryGetProperty(key,out var field) &&
                field.ValueKind==JsonValueKind.String && string.Equals(field.GetString(),expected,StringComparison.OrdinalIgnoreCase);
            if(!Matches("HistorySha256",ScenarioFiles.Hash(cut.Encode())) || !Matches("CheckpointSha256",cut.FinalFingerprint))
                throw new InvalidDataException($"Recorded private survey disagrees with scout-approach-{seat}.");
        }

        internal static bool AtScoutReconCut(Duel d,ScoutReconInputs inputs)
        {
            var (seat,span,first,second,tick)=inputs;
            if((uint)seat>=RidgeCapacity.PairedSeats || tick!=d.Tick || first==second || !d.Config.Fog ||
                d.Config.ThinkTicks!=15 || d.Config.StartAlloy!=0 || !d.AllActiveSeatsReady) return false;
            var view=d.View(seat);
            var map=view.Layout;
            if(!map.PublicSpan(span) || !map.Open(span) || view.HomeFor(1-seat)>=0 ||
                view.ReportedContact(Own(d,1-seat,Hull.Base).Id)!=null) return false;
            var hq=Own(d,seat,Hull.Base);
            int sign=RidgeBridgePermit.EndOf(map,span,hq.X,hq.Y)==0 ? -1 : 1;
            bool AtStand(int id,int dx)=>view.ReportedContact(id) is Contact scout && scout.Seat==seat &&
                scout.Kind==Hull.Scout && scout.State==Work.Idle &&
                (scout.X,scout.Y)==(map.SpanX(span)+sign*dx,map.SpanY(span));
            return AtStand(first,3500) && AtStand(second,6000);
        }

        private static void ScoutSavedRecon(int seat)
        {
            string id=$"scout-approach-{seat}";
            var (d,inputs)=Scenario.Situation.Load<ScoutReconInputs>(id,startGameplay:false);
            Require(inputs.Seat==seat && AtScoutReconCut(d,inputs),"Saved public reconnaissance lost its opening scouts");
            var publicOnly=ScoutComparison(d)();
            Scenario.Situation.CompareBranch(id,publicOnly,"public-only");
            SplitScoutOrders(d,inputs,publicOnly:false);
            SplitScoutOrders(publicOnly,inputs,publicOnly:true);
        }

        // Observe real public goals with two scouts on the deployed board. Read
        // the controller's dates, but let only a normal planning tick set them.
        private static void SplitScoutOrders(Duel d,ScoutReconInputs inputs,bool publicOnly)
        {
            var (seat,_,first,second,_)=inputs;
            var cfg=d.Config;
            var opening=ShelterPacket(d,seat);
            var map=opening.Layout;
            (int X,int Y) Point(int actor)
            {
                var contact=Actor(d,seat,actor);
                return (contact.X,contact.Y);
            }
            var start=Point(first);
            var next=Point(second);
            var rival=Own(d,1-seat,Hull.Base);
            Require(opening.HomeFor(1-seat)<0 && opening.ReportedContact(rival.Id)==null,
                $"Seat {seat} learned the rival headquarters before scouting");
            string branch=publicOnly ? "public-recon" : "observed-recon";
            bool Scope(DuelView report) => !publicOnly || !report.Layout.Structures.Any(s=>report.Hostile(s.Seat));

            void Elapse(string phase,int ticks)
            {
                using var timing=Scenario.TimedGameplay(d,$"{branch}-{phase}");
                Advance(d,ticks);
            }

            DuelView Plan(string phase)
            {
                using var timing=Scenario.TimedGameplay(d,$"{branch}-{phase}");
                Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Scout planning interval");
                var report=ShelterPacket(d,seat);
                d.Think(seat);
                return report;
            }
            Elapse("recon-opening-step",1);
            var initial=Plan("recon-first-plan");
            var goals=d.ScoutGoalDates(seat);
            var districts=map.Homelands.ToArray().Select(map.Survey.Pad)
                .Select(p=>initial.ProspectArea(p.X,p.Y)).Distinct().ToArray();
            Require(districts.All(p=>goals.Count(g=>g.Point==p)==1),
                $"Seat {seat} opening reconnaissance omitted or duplicated a public district");
            var pending=districts.Where(p=>goals.Any(g=>g.Point==p && g.Tick==0))
                .OrderByDescending(p=>Battlefield.Length(start.X-p.X,start.Y-p.Y)).ToArray();
            Require(pending.Length>=2,$"Seat {seat} needs two unseen public areas to compare");
            var stale=new[]{pending[0],pending[1]};

            IEnumerable<(int X,int Y)> Stations((int X,int Y) goal,int reach)
            {
                // Check all four phases of the half-relief-pitch grid. A
                // clear point can lie between the sampled centres of a cut.
                int half=RidgeMap.ReliefPitch/2;
                for(int y=0;y<=1;y++)
                for(int x=0;x<=1;x++)
                    foreach(var p in SurveyStands(map,(goal.X+x*half,goal.Y+y*half)).TakeWhile(p=>
                        Math.Max(Math.Abs(p.X-goal.X),Math.Abs(p.Y-goal.Y))<=reach+half))
                        if(Battlefield.Length(p.X-goal.X,p.Y-goal.Y)<=reach) yield return p;
            }

            bool TryStageScout(int scout,(int X,int Y) point,Func<Duel,DuelView,bool> check)
            {
                if(!RidgeConvoy.Fits(d.View(seat).Layout,Hull.Scout,point.X,point.Y)) return false;
                var probe=d.CaptureCheckpoint().Restore();
                probe.RestoreKnowledge(d.CaptureKnowledge());
                if(!probe.OpenForStage(scout,point.X,point.Y)) return false;
                probe.StageReach(scout,point);
                var observed=ShelterPacket(probe,seat);
                if(!Scope(observed) || !check(probe,observed)) return false;
                d.StageReach(scout,point);
                var committed=ShelterPacket(d,seat);
                Require(Scope(committed) && check(d,committed),
                    $"Seat {seat} failed to reproduce the authorized {branch} lookout at {point}");
                return true;
            }

            bool TryShow(int scout,(int X,int Y) goal,bool close=false,Func<(int X,int Y),bool>? admit=null)
            {
                var report=ShelterPacket(d,seat);
                RidgeAdvance.Sensor Optics(DuelView view,Contact eye)=>RidgeAdvance.Observe(view,eye) ??
                    throw new InvalidOperationException($"Seat {seat} does not own observing scout {scout}");
                var sensor=Optics(report,Actor(d,seat,scout));
                int limit=close ? Math.Min(cfg.CloseDetect,sensor.Range.Limit) : sensor.Range.Limit;
                bool warned=false;
                foreach(var p in Stations(goal,limit))
                {
                    if(admit?.Invoke(p)==false ||
                        !new RidgeVision.Source(scout,p.X,p.Y,sensor).Covers(report,goal.X,goal.Y)) continue;
                    if(TryStageScout(scout,p,(world,observed)=>
                    {
                        var eye=Actor(world,seat,scout);
                        bool scoutSight=new RidgeVision.Source(scout,eye.X,eye.Y,Optics(observed,eye))
                            .Covers(observed,goal.X,goal.Y);
                        bool observedNow=RidgeVision.Current(observed,goal.X,goal.Y);
                        if(!warned && (!scoutSight || !observedNow))
                        {
                            warned=true;
                            Console.WriteLine($"Scout seat {seat} {branch} rejected {p} for {goal}: scout sight={scoutSight}, " +
                                $"seat sight={observedNow}, line={observed.Layout.FireLine(eye.X,eye.Y,goal.X,goal.Y)}");
                        }
                        return scoutSight && observedNow;
                    })) return true;
                }
                return false;
            }

            // Put both previously unknown districts under live observation in
            // the same decision. The seat report independently proves sight.
            Elapse("recon-pair-approach",cfg.ThinkTicks);
            Require(TryShow(first,stale[0]) && TryShow(second,stale[1]),
                $"Seat {seat} has no legal sampled observations of both initially unknown districts");
            var seen=Plan("recon-pair-observation");
            Require(stale.All(p=>RidgeVision.Current(seen,p.X,p.Y)) &&
                stale.All(p=>d.ScoutGoalDates(seat).Any(g=>g.Point==p && g.Tick==seen.Tick+1)),
                $"Seat {seat} did not date two independently observed public areas together");
            int pass=0;
            foreach(var fresh in districts.Where(p=>!stale.Contains(p)))
            {
                Elapse($"recon-district-{pass}-approach",cfg.ThinkTicks);
                var prior=ShelterPacket(d,seat);
                bool prospect=RidgeConvoy.Fits(prior.Layout,Hull.Scout,fresh.X,fresh.Y) &&
                    Enumerable.Range(0,prior.Layout.DrySites).Any(id=>!prior.KnownSeam(id) &&
                        prior.TryProspect(id,out var area) && area==fresh);
                if(prospect)
                {
                    var home=Own(d,seat,Hull.Base);
                    double FromHome((int X,int Y) p)=>Battlefield.Length(p.X-home.X,p.Y-home.Y);
                    bool firstCloser=FromHome(Point(first))<=FromHome(Point(second));
                    int witness=firstCloser ? first : second;
                    int standby=firstCloser ? second : first;
                    // Author one close observation. The other scout stays
                    // farther from headquarters, so it has no supply duty.
                    bool ObserveProspect()
                    {
                        double standbyDistance=FromHome(Point(standby));
                        return TryShow(witness,fresh,close:true,admit:p=>FromHome(p)<standbyDistance);
                    }
                    if(!ObserveProspect())
                    {
                        double limit=FromHome(fresh)+cfg.CloseDetect;
                        bool parked=Stations(fresh,cfg.Sight(Hull.Scout)).Any(p=>FromHome(p)>limit &&
                            TryStageScout(standby,p,(_,_)=>true));
                        Require(parked && ObserveProspect(),
                            $"Seat {seat} has no legal close prospect witness at {fresh} with a farther standby scout");
                    }
                    Require(FromHome(Point(witness))<FromHome(Point(standby)),
                        $"Seat {seat} placed the close prospect scout farther from headquarters at {fresh}");
                }
                else Require(TryShow(first,fresh),$"Seat {seat} has no legal sampled observation of {fresh}");
                var reading=Plan($"recon-district-{pass++}-observation");
                bool visible=RidgeVision.Current(reading,fresh.X,fresh.Y);
                int date=d.ScoutGoalDates(seat).Single(g=>g.Point==fresh).Tick;
                Require(visible && date==reading.Tick+1,
                    $"Seat {seat} did not refresh public area {fresh} at tick {reading.Tick} " +
                    $"(current sight {visible}, prospect {prospect}, observation date {date})");
            }
            Elapse("recon-recall-approach",cfg.ThinkTicks);
            d.StageReach(first,start);
            d.StageReach(second,next);
            using var recall=Scenario.TimedGameplay(d,$"{branch}-recall-orders");
            var current=ShelterPacket(d,seat);
            var recalled=d.ScoutGoalDates(seat);
            Require(stale.All(p=>!RidgeVision.Current(current,p.X,p.Y) &&
                recalled.Any(g=>g.Point==p && g.Tick>=seen.Tick+1 && g.Tick<current.Tick+1)),
                $"Seat {seat} refreshed a stale public area after its scouts withdrew");
            double Range((int X,int Y) from,(int X,int Y) to)=>Battlefield.Length(from.X-to.X,from.Y-to.Y);
            int oldest=recalled.Single(p=>p.Point==stale[0]).Tick;
            var fresher=recalled.Where(g=>districts.Contains(g.Point) && !stale.Contains(g.Point) &&
                g.Tick>oldest && Range(start,g.Point)<Range(start,stale[0]) &&
                Range(next,g.Point)<Range(next,stale[0])).OrderByDescending(g=>g.Tick).FirstOrDefault();
            Require(fresher.Tick>oldest,$"Seat {seat} needs a newer public goal nearer to both recalled scouts");
            var expected=d.ThinkScoutOrders(seat);
            string assignments=string.Join(", ",expected.Select(g=>$"#{g.Order.Unit}: {g.Goal}, site {g.Building}"));
            Require(expected.Length==2 && expected.All(g=>g.Order.Action==Maneuver.March) &&
                expected[0].Goal!=expected[1].Goal,
                $"Seat {seat} {branch} did not issue two distinct goals: {assignments}");
            if(publicOnly)
                Require(Scope(current) && expected.All(g=>g.Building==0),
                    $"Seat {seat} public-only recall disclosed or assigned a hostile building: {assignments}");
            else
            {
                var remembered=current.KnownBuildings.ToArray();
                Require(expected.Where(g=>g.Building!=0).All(g=>remembered.Any(site=>site.Id==g.Building &&
                    current.Hostile(site.ObservedOwnerSeat) && (site.X,site.Y)==g.Goal)),
                    $"Seat {seat} assigned unreported hostile geometry: {assignments}");
                if(seat==1)
                    Require(current.ReportedContact(rival.Id)==null &&
                        expected.Count(g=>g.Building==rival.Id)==1 && expected.Count(g=>g.Building==0)==1,
                        $"Seat {seat} did not split the legally remembered HQ from public reconnaissance: {assignments}");
            }
            d.CheckScoutPriority(current,stale[0],stale[1],fresher.Point);
            var resolved=d.ScoutGoalDates(seat);
            Require(stale.All(p=>resolved.Single(g=>g.Point==p).Tick==recalled.Single(g=>g.Point==p).Tick),
                $"Seat {seat} gave a newer date to an out-of-sight public goal");
            var a=Actor(d,seat,first);
            var b=Actor(d,seat,second);
            bool Assigned(Contact scout)
            {
                var march=expected.Single(g=>g.Order.Unit==scout.Id).Order;
                return march.Action==Maneuver.March && scout.State==Work.Move &&
                    (scout.TargetX,scout.TargetY)==(march.X,march.Y);
            }
            Require(Assigned(a) && Assigned(b) && (a.TargetX,a.TargetY)!=(b.TargetX,b.TargetY),
                $"Seat {seat} tick {d.Tick} failed to split its scouts after the observation sweep: " +
                $"{a.State} {a.TargetX},{a.TargetY} and {b.State} {b.TargetX},{b.TargetY}");
            Scenario.ObserveOutcome(publicOnly ? "public-approaches" : "remembered-approaches",new
            {
                Seat=seat, PublicOnly=publicOnly, Board=map.Code, Survey=map.SurveyStamp, current.Tick,
                Scouts=new[]{a.Id,b.Id}, Targets=new[]{new[]{a.TargetX,a.TargetY},new[]{b.TargetX,b.TargetY}},
                BuildingGoals=expected.Count(g=>g.Building!=0),
                DatedBefore=stale.Select(p=>recalled.Single(g=>g.Point==p).Tick).ToArray(),
                DatedAfter=stale.Select(p=>resolved.Single(g=>g.Point==p).Tick).ToArray()
            });
            Console.WriteLine($"PASS seat {seat} split public scouting and preserved the out-of-sight observation dates");
        }

        private static void SurveyPendingScoutDeposits(Duel game,int seat)
        {
            var worker=Own(game,seat,Hull.Worker);
            var home=(worker.X,worker.Y);
            var ground=game.OccupiedFixtureGround;
            var surveyed=new System.Collections.Generic.HashSet<int>();
            var report=ShelterPacket(game,seat);
            void Walk((int X,int Y) target)
            {
                if(At(Actor(game,seat,worker.Id),target)) return;
                March(game,seat,worker.Id,target);
                int travel=OrderedTravelTicks(game,seat,worker.Id,target);
                Until(game,checked(travel+game.OrderedNorth(worker.Id).Length+2*Duel.Rate),
                    ()=>At(Actor(game,seat,worker.Id),target),$"Scout survey worker did not reach {target}");
            }
            while(true)
            {
                int node=Enumerable.Range(0,ground.DrySites).FirstOrDefault(id=>
                    report.KnownSeam(id) && report.Remaining[id]<0,-1);
                if(node<0) break;
                Require(surveyed.Add(node) && report.Layout.TrySite(node,out _) && !report.Observed(node) &&
                    !game.Apply(seat,new Directive(Maneuver.Gather,worker.Id,node)),
                    $"Seat {seat} could extract from unsurveyed deposit {node}");
                var deposit=report.Layout.Site(node);
                var from=Actor(game,seat,worker.Id);
                int reach=report.SeamSurveyRange(node);
                var stand=Enumerable.Range(0,SlotCount).Select(i=>ground.PickupAt(node,i))
                    .Where(p=>game.OpenForStage(worker.Id,p.X,p.Y) &&
                        Battlefield.Length(p.X-deposit.X,p.Y-deposit.Y)<=reach &&
                        report.Layout.FireLine(p.X,p.Y,deposit.X,deposit.Y) &&
                        Duel.FieldRoute(from.X,from.Y,p.X,p.Y,report.Layout,Hull.Worker)!=null)
                    .OrderBy(p=>Battlefield.Length(p.X-from.X,p.Y-from.Y))
                    .Select(p=>((int X,int Y)?)p).FirstOrDefault() ??
                    throw new InvalidOperationException($"Seat {seat} has no reachable survey stand for deposit {node}");
                Walk(stand);
                game.Step();
                report=ShelterPacket(game,seat);
                Require(report.KnownSeam(node) && report.Observed(node) && report.SurveyTick(node)==report.Tick &&
                    report.Remaining[node]>0 && RidgeStanding.SupplyReason(report,node).Length==0,
                    $"Seat {seat} did not earn a stocked observation at deposit {node}");
            }
            if(surveyed.Count==0) return;
            Walk(home);
            report=ShelterPacket(game,seat);
            Require(surveyed.All(id=>report.KnownSeam(id) && report.Remaining[id]>0),
                $"Seat {seat} lost a lawful survey after returning to the opening");
        }

        private static (Duel Game,ScoutLandingInputs Inputs) PrepareScoutLanding(RidgeMap map,int seat)
        {
            int chosen=FieldSlot(map);
            var cfg=RiverSettings();
            var d=Scenario.Open(Arena.Ridge,seat==0 ? Side.Custodians : Side.FarShore,
                seat==0 ? Side.FarShore : Side.Custodians,cfg,false,map,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Scout crossing readiness");
            SurveyPendingScoutDeposits(d,seat);
            var origin=Own(d,seat,Hull.Base);
            int end=RidgeBridgePermit.EndOf(map,chosen,origin.X,origin.Y);
            int sign=end==0 ? -1 : 1;
            var near=map.BridgeAnchor(chosen,end);
            (int X,int Y) Inland(int distance)=>(near.X+sign*distance,near.Y);
            int rig=d.FleetActor(seat,Hull.Cradle,Inland(13000));
            int hall=d.StageServiceSite(seat,Hull.Hall,Inland(33500));
            d.StageServiceSite(seat,Hull.Depot,Inland(52500));
            d.Step();
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"First plan after the opening survey");
            return (d,new ScoutLandingInputs(seat,chosen,end,rig,hall,d.Tick));
        }

        private static void RefitScoutRig(Duel d,ScoutLandingInputs inputs,string? timing=null)
        {
            using var live=timing==null ? default : Scenario.TimedGameplay(d,timing);
            var (seat,chosen,_,rig,hall,tick)=inputs;
            var cfg=d.Config;
            var before=ShelterPacket(d,seat);
            Require(d.Tick==tick && cfg.PlanDue(tick) && before.Layout.IsField(chosen) && !before.Layout.Open(chosen) &&
                before.ReportedContact(rig) is Contact cradle && cradle.Seat==seat && cradle.Kind==Hull.Cradle &&
                !cradle.Detail.Fitted && before.ReportedContact(hall) is Contact works && works.Seat==seat && works.Kind==Hull.Hall,
                "Saved landing lost the pre-refit rig, Hall or undispatched proposal");
            d.Think(seat);
            var kit=Actor(d,seat,rig).Detail;
            Require(kit.Mode==FieldOp.BridgeKit && kit.Target==hall,$"Seat {seat} skipped the Hall refit");
            Advance(d,cfg.RepairTicks);
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Next plan after the refit");
        }

        private static (int X,int Y)[] ScoutGuardStands(Duel d,DuelView report,int span,int end)
        {
            var map=report.Layout;
            var near=map.BridgeAnchor(span,end);
            int reach=d.Config.Reach(Hull.Patrol);
            return SurveyStands(map,near).TakeWhile(p=>Math.Max(Math.Abs(p.X-near.X),Math.Abs(p.Y-near.Y))<=reach)
                .Where(p=>RidgeBridgePermit.EndOf(map,span,p.X,p.Y)==end &&
                    Battlefield.Length(p.X-near.X,p.Y-near.Y)<=reach &&
                    d.OpenProjectStand(Hull.Patrol,p.X,p.Y) && RidgeVision.Current(report,p.X,p.Y) &&
                    map.FireLine(p.X,p.Y,near.X,near.Y)).ToArray();
        }

        internal static bool AtScoutDefendedCut(Duel d,ScoutDefendedInputs inputs,int seat)
        {
            var setup=inputs.Landing;
            var report=d.View(seat);
            var map=report.Layout;
            return setup.Seat==seat && d.Tick==inputs.Tick && d.Config.PlanDue(d.Tick) &&
                map.IsField(setup.Chosen) && !map.Open(setup.Chosen) && map.IsField(inputs.Alternate) &&
                report.ReportedContact(setup.Rig) is Contact rig && rig.Seat==seat && rig.Kind==Hull.Cradle &&
                rig.Detail.Fitted && rig.State==Work.Idle && rig.PaidAlloy==0 && At(rig,(inputs.RigX,inputs.RigY)) &&
                d.OpenProjectStand(Hull.Patrol,inputs.GuardX,inputs.GuardY) &&
                RidgeBridgePermit.Allows(report,RidgeBridgePermit.Place(map,rig.Id,inputs.Alternate,inputs.West,inputs.East));
        }

        private static IEnumerable<(int Span,int West,int East)> ScoutFieldProposals(
            RidgeMap map,(int X,int Y) front,int step)
        {
            var tested=new HashSet<(int Span,int West,int East)>();
            foreach(int span in Enumerable.Range(map.PublicCount,map.FieldCount))
            {
                int station=front.Y+(RidgeBridgePermit.EndOf(map,span,front.X,front.Y)==1 ?
                    map.SpanNearY(span)-map.SpanFarY(span) : 0);
                foreach(int offset in new[]{0,-step,step,-2*step,2*step})
                    if(map.TryBridgeSite(span,station+offset,out int west,out int east) &&
                        tested.Add((span,west,east))) yield return (span,west,east);
            }
        }

        private static RidgeMap ScoutDefendedBoard()
        {
            // Start with the compact field-relief seeds. Admit geometry only
            // when both ends have a physically supported Cradle departure.
            var cfg=RiverSettings();
            int reach=cfg.Reach(Hull.Patrol);
            return PassageBoard(survey=>
            {
                var map=survey.ForDeployment();
                int original=FieldSlot(map);
                if(original<0 || map.FieldCount<2) return false;
                var west=map.SpanNearY(original);
                var east=map.SpanFarY(original);
                bool SupportedEnd(int end)
                {
                    var shoe=map.BridgeAnchor(original,end);
                    int sign=end==0 ? -1 : 1;
                    var front=(X:shoe.X+sign*52500,Y:shoe.Y);
                    var proposals=ScoutFieldProposals(map,front,cfg.ScanRadius).ToArray();
                    if(proposals.Length==0 || proposals[0]!=(original,west,east)) return false;
                    var primary=RidgeBridgePermit.BridgeFace(map,original,end,west,east,Hull.Cradle,0);
                    foreach(var (span,y,farY) in proposals.Skip(1))
                    {
                        var a=(X:map.BridgeAnchor(span,0).X,Y:y);
                        var b=(X:map.BridgeAnchor(span,1).X,Y:farY);
                        if(Battlefield.Length(a.X-shoe.X,a.Y-shoe.Y)<=reach ||
                            Battlefield.Length(b.X-shoe.X,b.Y-shoe.Y)<=reach) continue;
                        var alternate=RidgeBridgePermit.BridgeFace(map,span,end,y,farY,Hull.Cradle,0);
                        var middle=(X:(primary.X+alternate.X)/2,Y:(primary.Y+alternate.Y)/2);
                        foreach(var origin in new[]{(X:shoe.X+sign*13000,Y:shoe.Y),primary,middle,alternate})
                            if(RidgeConvoy.Fits(map,Hull.Cradle,origin.X,origin.Y) &&
                                RidgeBridgePermit.EndOf(map,span,origin.X,origin.Y,y,farY)==end &&
                                RidgeConvoy.Clear(map,Hull.Cradle,origin.X,origin.Y,primary.X,primary.Y) &&
                                RidgeConvoy.Clear(map,Hull.Cradle,origin.X,origin.Y,alternate.X,alternate.Y)) return true;
                    }
                    return false;
                }
                return SupportedEnd(0) && SupportedEnd(1);
            },"original and alternate Cradle approaches",compact:true,firstSeed:119);
        }

        internal static (Duel Game,ScoutDefendedInputs Inputs) AuthorScoutDefended(int seat) =>
            PrepareScoutDefended(Scenario.Situation.Proposals(ScoutDefendedBoard()),seat);

        private static (Duel Game,ScoutDefendedInputs Inputs) PrepareScoutDefended(RidgeMap survey,int seat,string? timing=null)
        {
            var (d,landing)=PrepareScoutLanding(survey,seat);
            RefitScoutRig(d,landing,timing);
            var (_,chosen,end,rig,_,_)=landing;
            var report=ShelterPacket(d,seat);
            var map=report.Layout;
            var reel=Actor(d,seat,rig);
            var front=Own(d,seat,Hull.Depot);
            int reach=d.Config.Reach(Hull.Patrol), step=d.Config.ScanRadius;
            var guards=ScoutGuardStands(d,report,chosen,end);
            var primary=Faces(chosen,map.SpanNearY(chosen),map.SpanFarY(chosen));

            (int X,int Y)[] Faces(int span,int west,int east) => Enumerable.Range(0,RidgeBridgePermit.BridgeFaces)
                .Select(i=>RidgeBridgePermit.BridgeFace(map,span,end,west,east,reel.Kind,i)).ToArray();
            bool Outside((int X,int Y) guard,(int X,int Y) point)=>
                Battlefield.Length(guard.X-point.X,guard.Y-point.Y)>reach;
            bool Clear((int X,int Y) from,(int X,int Y) to)=>
                RidgeConvoy.Clear(map,reel.Kind,from.X,from.Y,to.X,to.Y,reel.Heading);

            // Check the real occupied approach and the guard's legal
            // visibility on this survey before saving either comparison.
            var proposals=ScoutFieldProposals(map,(front.X,front.Y),step).ToArray();
            foreach(var (span,west,east) in proposals)
            {
                if(span==chosen && west==map.SpanNearY(chosen) && east==map.SpanFarY(chosen) ||
                    !RidgeBridgePermit.Allows(report,RidgeBridgePermit.Place(map,rig,span,west,east))) continue;
                var a=(map.BridgeAnchor(span,0).X,west);
                var b=(map.BridgeAnchor(span,1).X,east);
                var safeGuards=guards.Where(p=>Outside(p,a) && Outside(p,b)).ToArray();
                if(safeGuards.Length==0) continue;
                var alternate=Faces(span,west,east);
                // A long hull can use an aligned face without enough
                // room to turn there. Only the authored origin must fit
                // at rest; the actual sweep owns each approach.
                var between=from first in primary from second in alternate
                    select (X:(first.X+second.X)/2,Y:(first.Y+second.Y)/2);
                foreach(var origin in new[]{(X:reel.X,Y:reel.Y)}.Concat(primary).Concat(alternate).Concat(between).Distinct())
                {
                    if(RidgeBridgePermit.EndOf(map,span,origin.X,origin.Y,west,east)!=end ||
                        !d.OpenForStage(rig,origin.X,origin.Y) || !primary.Any(p=>Clear(origin,p))) continue;
                    (int X,int Y)? firstReachable=alternate
                        .Where(p=>Clear(origin,p)).Select(p=>((int X,int Y)?)p).FirstOrDefault();
                    if(firstReachable is not { } stand) continue;
                    foreach(var guard in safeGuards.Where(p=>Outside(p,stand)))
                    {
                        d.StageReach(rig,origin);
                        var inputs=new ScoutDefendedInputs(landing,d.Tick,origin.X,origin.Y,guard.X,guard.Y,span,west,east);
                        Require(AtScoutDefendedCut(d,inputs,seat),"Authored opposed crossing lost a real permit");
                        var proof=d.CaptureCheckpoint().Restore();
                        proof.RestoreKnowledge(d.CaptureKnowledge());
                        CheckScoutDefendedPayment(proof,inputs);
                        return (d,inputs);
                    }
                }
            }
            throw new InvalidOperationException($"Seat {seat} has no common supported departure to the original and a safe alternate " +
                $"on {map.Code}; {primary.Length} original service faces, {proposals.Length} field proposals");
        }

        private static void CheckScoutDefendedPayment(Duel d,ScoutDefendedInputs inputs,string? timing=null)
        {
            int seat=inputs.Landing.Seat, rig=inputs.Landing.Rig;
            int guard=d.StageCrossingActor(1-seat,Hull.Patrol,inputs.GuardX,inputs.GuardY);
            var observed=ShelterPacket(d,seat);
            Require(observed.ReportedContact(guard)!=null,"Manual opposed control did not observe its real guard");
            var order=RidgeBridgePermit.Place(observed.Layout,rig,inputs.Alternate,inputs.West,inputs.East);
            using var live=timing==null ? default : Scenario.TimedGameplay(d,timing);
            Require(RidgeBridgePermit.Allows(observed,order) && d.Apply(seat,order),
                "The manual opposed control could not reserve its legal alternate");
            var paid=ShelterPacket(d,seat);
            var crew=Actor(d,seat,rig);
            int price=d.Config.BridgePrice(observed.Own,true);
            Require(paid.Passages[order.X].Builder==rig && crew.State==Work.Engineer && !crew.RouteHeld &&
                crew.PaidAlloy==price && paid.Stock==observed.Stock-price,
                "The manual opposed control did not reserve the paid alternate and a live approach");
            Scenario.ObserveOutcome("manual-paid-landing",new
            {
                Seat=seat, Board=observed.Layout.Code, Survey=observed.Layout.SurveyStamp,
                Span=order.X, Rig=rig, Builder=paid.Passages[order.X].Builder,
                Paid=crew.PaidAlloy, Debited=observed.Stock-paid.Stock, RouteHeld=crew.RouteHeld
            });
        }

        private static void CheckDeniedScoutAlternates(DuelView report,Contact rig,Contact guard,int chosen)
        {
            var map=report.Layout;
            var front=report.Units.Single(u=>u.Seat==report.Seat && u.Kind==Hull.Depot && u.BuildTicks==0);
            int reach=report.Config.Reach(Hull.Patrol), alternatives=0;
            bool Threatened(int x,int y)=>RidgeTargeting.Within(map,guard,x,y,reach);
            foreach(var (span,west,east) in ScoutFieldProposals(map,(front.X,front.Y),report.Config.ScanRadius))
            {
                if(span==chosen && west==map.SpanNearY(chosen) && east==map.SpanFarY(chosen)) continue;
                alternatives++;
                var order=RidgeBridgePermit.Place(map,rig.Id,span,west,east);
                if(!RidgeBridgePermit.Allows(report,order) || Threatened(map.BridgeAnchor(span,0).X,west) ||
                    Threatened(map.BridgeAnchor(span,1).X,east)) continue;
                for(int bank=0;bank<2;bank++)
                for(int face=0;face<RidgeBridgePermit.BridgeFaces;face++)
                {
                    var stand=RidgeBridgePermit.BridgeFace(map,span,bank,west,east,rig.Kind,face);
                    if(!RidgeConvoy.Fits(map,rig.Kind,stand.X,stand.Y) || Threatened(stand.X,stand.Y)) continue;
                    var leg=RidgeConvoy.PlanLeg(null,map,rig.Kind,rig.X,rig.Y,stand.X,stand.Y,heading:rig.Heading);
                    Require(leg.Resolution==Battlefield.RouteResolution.Unreachable,
                        $"Blocked landing {chosen} has an alternate at span {span} {west}/{east}, " +
                        $"bank {bank} face {face} {stand}: {leg.Resolution}");
                }
            }
            Require(alternatives>0,"Blocked landing has no distinct surveyed alternate to test");
        }

        // A visible threat can change an eligible landing or prevent any booking.
        private static (byte[] Packet,ScoutLandingCut? Landing) ScoutLanding(Duel d,ScoutLandingInputs inputs,int opposition,
            (int X,int Y)? guardStand=null,bool blocked=false,string? timing=null)
        {
            var (seat,chosen,end,rig,_,_)=inputs;
            int rival=1-seat;
            var cfg=d.Config;
            var map=d.View(seat).Layout.Survey;
            var near=map.BridgeAnchor(chosen,end);
            var far=map.BridgeAnchor(chosen,1-end);
            var clear=SeatPacket(d.View(seat));
            bool defended=opposition>0;
            var challenge=defended ? guardStand ?? ScoutGuardStands(d,ShelterPacket(d,seat),chosen,end).First() : far;
            int enemy=opposition==0 ? -1 :
                d.StageCrossingActor(rival,Hull.Patrol,challenge.X,challenge.Y);
            var report=ShelterPacket(d,seat);
            Require(map.PublicMask.IsSubsetOf(report.Layout.OpenMask) && !report.Layout.Open(chosen) &&
                report.Units.Any(u=>u.Id==enemy)==defended && clear.SequenceEqual(SeatPacket(report))!=defended,
                $"Seat {seat} incorrect landing report, defended {defended}");
            if(defended)
            {
                var guard=report.ReportedContact(enemy)!;
                var shot=RidgeTargeting.PointLine(guard,near.X,near.Y);
                Require(shot.Square<=(long)cfg.Reach(Hull.Patrol)*cfg.Reach(Hull.Patrol) &&
                    report.Layout.FireLine(shot.X,shot.Y,near.X,near.Y),
                    $"Seat {seat} visible guard does not actually threaten the original landing");
                if(blocked) CheckDeniedScoutAlternates(report,Actor(d,seat,rig),guard,chosen);
            }
            int input=d.Recording?.InputCount ?? 0;
            using(timing==null ? default(Scenario.TimingSegment) : Scenario.TimedGameplay(d,$"{timing}-dispatch"))
                d.Think(seat);
            var ordered=ShelterPacket(d,seat);
            var bookings=Enumerable.Range(map.PublicCount,map.FieldCount).Where(i=>ordered.Passages[i].Builder==rig).ToArray();
            var rigOrder=Actor(d,seat,rig);
            if(blocked)
            {
                var journal=d.Recording ?? throw new InvalidOperationException("Blocked landing did not record its AI orders");
                var issued=Enumerable.Range(input,journal.InputCount-input).Select(journal.Input)
                    .Where(i=>i.Accepted && i.Seat==seat && i.Origin==InputOrigin.Controller).ToArray();
                Require(defended && bookings.Length==0 && rigOrder.State!=Work.Engineer && rigOrder.PaidAlloy==0 &&
                    issued.All(i=>i.Order.Action is not (Maneuver.SiteBridge or Maneuver.Engineer)) &&
                    ordered.Stock==report.Stock && ordered.Rare==report.Rare,
                    $"Blocked landing changed treasury {report.Stock}/{report.Rare} to {ordered.Stock}/{ordered.Rare} " +
                    $"or admitted bridge work; accepted orders {string.Join(", ",issued.Select(i=>i.Order.Action))}");
                if(timing!=null)
                    Scenario.ObserveOutcome(timing,new
                    {
                        Seat=seat, Board=map.Code, Survey=map.SurveyStamp, GuardVisible=report.ReportedContact(enemy)!=null,
                        Bookings=bookings.Length, Paid=rigOrder.PaidAlloy, AlloyChange=ordered.Stock-report.Stock,
                        RareChange=ordered.Rare-report.Rare,
                        EngineeringOrders=issued.Count(i=>i.Order.Action is Maneuver.SiteBridge or Maneuver.Engineer)
                    });
                return (SeatPacket(ordered),null);
            }
            Require(bookings.Length==1,$"Seat {seat} tick {d.Tick} expected one bridge reservation for rig {rig}, " +
                $"found {bookings.Length}; defended {defended}, guard {challenge}, rig {rigOrder.State}/{rigOrder.Detail.Mode}");
            int span=bookings[0];
            var job=ordered.Passages[span];
            int y=job.Y,farY=job.FarY;
            long Threat(int side,int at)
            {
                long dx=map.BridgeAnchor(span,side).X-challenge.X,dy=at-challenge.Y;
                return dx*dx+dy*dy;
            }
            long reach=cfg.Reach(Hull.Patrol);
            bool changed=span!=chosen || y!=map.SpanNearY(chosen) || farY!=map.SpanFarY(chosen);
            Require(rigOrder.Detail.Fitted && rigOrder.State==Work.Engineer &&
                rigOrder.PaidAlloy==cfg.BridgePrice(report.Own,true) && changed==defended &&
                (!defended || Math.Min(Threat(0,y),Threat(1,farY))>reach*reach) &&
                RidgeBridgePermit.Allows(report,RidgeBridgePermit.Place(map,rig,span,y,farY)),
                $"Seat {seat} tick {d.Tick} span {span} anchors {y}/{farY}, defended {defended}, {rigOrder.State}, paid {rigOrder.PaidAlloy}");
            void ObserveLanding(int pausedAt,int openedAt)
            {
                if(timing!=null)
                    Scenario.ObserveOutcome(timing,new
                    {
                        Seat=seat, Board=map.Code, Survey=map.SurveyStamp, GuardVisible=report.ReportedContact(enemy)!=null,
                        Span=span, OriginalSpan=chosen, Alternate=changed, Paid=rigOrder.PaidAlloy,
                        DispatchTick=report.Tick, PauseTick=pausedAt, OpenTick=openedAt
                    });
            }
            if(opposition==0)
            {
                ObserveLanding(0,0);
                return (SeatPacket(ordered),null);
            }

            // The far patrol is invisible at dispatch but physically contests
            // the handoff. Move it away only after observing the live pause.
            using var transit=timing==null ? default : Scenario.TimedGameplay(d,$"{timing}-transit");
            int limit=d.Tick+30*Duel.Rate;
            int pausedAt=0;
            while(d.Tick<limit && d.Winner<0)
            {
                d.Step();
                d.Think(seat);
                var v=d.View(seat);
                if(v.Layout.Open(span)) break;
                var actor=v.Units.Single(u=>u.Id==rig);
                Require(actor.State==Work.Engineer && v.Passages[span].Builder==rig && v.Passages[span].Y==y && v.Passages[span].FarY==farY,
                    $"Seat {seat} tick {d.Tick} interrupted the accepted crossing at {y}");
                if(actor.Standby!=Standby.Unsafe || pausedAt>0) continue;
                Require(!defended && actor.PaidAlloy==rigOrder.PaidAlloy &&
                    v.Passages[span].Left==job.Total && v.Units.All(u=>u.Id!=enemy),
                    $"Seat {seat} tick {d.Tick} invalid disputed landing");
                pausedAt=d.Tick;
                d.StageReach(enemy,RemoteStand(d,rival));
            }
            var open=ShelterPacket(d,seat);
            Require((pausedAt==0)==defended && open.Layout.Open(span) && open.Layout.SpanNearY(span)==y && open.Layout.SpanFarY(span)==farY,
                $"Seat {seat} tick {d.Tick} deck {y}, {open.Passages[span].Left} work left, rig {Actor(d,seat,rig).State}");
            ObserveLanding(pausedAt,open.Tick);
            Console.WriteLine($"Scout seat {seat}, defended {defended}, site {y}, order {report.Tick}, " +
                $"pause {pausedAt}, open {open.Tick}");
            return (SeatPacket(ordered),defended ? null : new ScoutLandingCut(d,seat,rig,enemy,span,end));
        }

        private static (int X,int Y) RemoteStand(Duel game,int seat)
        {
            var home=new RidgeSite(Own(game,seat,Hull.Base));
            return Enumerable.Range(0,BerthCount).Select(home.Muster)
                .First(p=>game.OpenProjectStand(Hull.Patrol,p.X,p.Y));
        }

        private static void PrepareDepotRecon(Duel game,int seat,(int Id,(int X,int Y) Stand)[] scouts,
            (int X,int Y) near,(int X,int Y) far,bool protectDepots=false,bool legacy=false)
        {
            var cfg=game.Config;
            var original=game.ScoutSurvey(seat).Select(g=>g.Point).ToHashSet();
            var examined=new System.Collections.Generic.HashSet<(int X,int Y)>();
            var stockChecked=new HashSet<int>();
            int examinedLocal=0, observedGoals=0, measuredStock=0;
            int date=game.Tick+1;
            double Distance((int X,int Y) a,(int X,int Y) b)=>Battlefield.Length(a.X-b.X,a.Y-b.Y);
            bool Competes((int X,int Y) p)=>scouts.Any(s=>
                Distance(s.Stand,p)<=Math.Max(Distance(s.Stand,near),Distance(s.Stand,far)));
            int[] Dates((int X,int Y) point)=>game.ScoutSurvey(seat).Where(g=>g.Point==point).Select(g=>g.Tick).ToArray();
            bool SeesDepot(DuelView report,RidgeVision.Source eye)=>
                eye.Covers(report,near.X,near.Y) || eye.Covers(report,far.X,far.Y);
            bool DepotRemainsHidden(DuelView report)=>
                !RidgeVision.Current(report,near.X,near.Y) && !RidgeVision.Current(report,far.X,far.Y);

            IEnumerable<(int X,int Y)> Stands(RidgeMap map,(int X,int Y) point,int reach)
            {
                // The normal relief grid is enough for most positions. A
                // narrow legal seam frontage can fall between its samples.
                int half=protectDepots ? RidgeMap.ReliefPitch/2 : 0;
                for(int row=0;row<(protectDepots ? 2 : 1);row++)
                for(int column=0;column<(protectDepots ? 2 : 1);column++)
                {
                    var anchor=(X:point.X+column*half,Y:point.Y+row*half);
                    if(!map.Contains(anchor.X,anchor.Y)) continue;
                    foreach(var stand in SurveyStands(map,anchor).TakeWhile(p=>
                        Math.Max(Math.Abs(p.X-anchor.X),Math.Abs(p.Y-anchor.Y))<=reach+half))
                        if(Distance(stand,point)<=reach) yield return stand;
                }
            }

            bool MeasureStock(int node,DuelView report)
            {
                var map=report.Layout;
                Require(report.KnownSeam(node) && report.Remaining[node]<0 && map.TrySite(node,out _),
                    "The scout stock check requires a disclosed and unmeasured deposit");
                var ore=map.Site(node);
                int reach=report.SeamSurveyRange(node);
                var sensor=RidgeAdvance.Observe(cfg,report.Tick,report.Own,Hull.Scout,report.Fit,
                    report.NetworkActive,deployed:true);
                foreach(var scout in scouts)
                foreach(var stand in Stands(map,(ore.X,ore.Y),reach))
                {
                    var eye=new RidgeVision.Source(scout.Id,stand.X,stand.Y,sensor,deployed:true);
                    if(!eye.Covers(report,ore.X,ore.Y) || SeesDepot(report,eye) ||
                        !game.OpenForStage(scout.Id,stand.X,stand.Y)) continue;
                    using var edit=new Scenario.Edit(game);
                    game.StageReach(scout.Id,stand);
                    Order(game,seat,Maneuver.Operate,scout.Id,(int)FieldOp.Service);
                    var measured=ShelterPacket(game,seat);
                    Require(DepotRemainsHidden(measured) && measured.Tick==report.Tick &&
                        measured.Observed(node) && measured.Remaining[node]>=0 && measured.SurveyTick(node)==measured.Tick,
                        $"Scout {scout.Id} did not measure disclosed seam {node} without refreshing either depot from {stand}");
                    game.ObserveScoutFixture(seat);
                    Order(game,seat,Maneuver.Operate,scout.Id,(int)FieldOp.StandDown);
                    return true;
                }
                return false;
            }

            void UnseenStaysUndated(DuelView report,(int X,int Y) point)
            {
                if(legacy || RidgeVision.Current(report,point.X,point.Y)) return;
                var before=Dates(point);
                game.ObserveScoutFixture(seat);
                Require((protectDepots || before.Contains(0)) && before.SequenceEqual(Dates(point)),
                    $"Seat {seat} dated obstructed survey point {point} without legal sight");
            }

            bool TryObserve(int scout,(int X,int Y) point,bool close)
            {
                var report=ShelterPacket(game,seat);
                RidgeAdvance.Sensor Sensor(DuelView view,Contact actor) => RidgeAdvance.Observe(view,actor) ??
                    throw new InvalidOperationException($"Seat {seat} does not own observing scout {scout}");
                // StageReach releases any deployed optics before the new observation.
                var sensor=legacy ? Sensor(report,Actor(game,seat,scout)) :
                    RidgeAdvance.Observe(report.Config,report.Tick,report.Own,Hull.Scout,report.Fit,report.NetworkActive);
                int limit=close ? cfg.CloseDetect : sensor.Range.Limit;
                foreach(var stand in Stands(report.Layout,point,limit))
                {
                    var projected=new RidgeVision.Source(scout,stand.X,stand.Y,sensor);
                    if(!game.OpenForStage(scout,stand.X,stand.Y) || !projected.Covers(report,point.X,point.Y) ||
                        protectDepots && SeesDepot(report,projected)) continue;
                    game.StageReach(scout,stand);
                    if(legacy) return true;
                    // A new pose can disclose ground the earlier report did
                    // not contain. Require actual legal sight before dating it.
                    var observed=ShelterPacket(game,seat);
                    var actor=Actor(game,seat,scout);
                    Require(At(actor,stand),$"Scout {scout} did not occupy its staged survey stand {stand}");
                    if(protectDepots)
                        Require(DepotRemainsHidden(observed),
                            $"Seat {seat} refreshed a remembered depot from survey stand {stand}");
                    if(new RidgeVision.Source(scout,actor.X,actor.Y,Sensor(observed,actor)).Covers(observed,point.X,point.Y))
                    {
                        Require(RidgeVision.Current(observed,point.X,point.Y),
                            $"Seat {seat} omitted legal scout sight of {point} from {stand}");
                        return true;
                    }
                    Require(!observed.Layout.FireLine(stand.X,stand.Y,point.X,point.Y),
                        $"Scout {scout} lost predicted sight of {point} at {stand} without a disclosed obstruction");
                    UnseenStaysUndated(observed,point);
                    report=observed;
                    sensor=Sensor(observed,actor);
                }
                return false;
            }

            // The first survey retains its opening and local stock controls.
            // After withdrawal, consider all public goals older than the
            // current report: a distant unvisited district can compete too.
            // The planner may publish its broader sweep as observations arrive.
            while(true)
            {
                var survey=game.ScoutSurvey(seat);
                var pending=survey.Where(g=>!examined.Contains(g.Point) && (protectDepots ? g.Tick<date :
                    g.Tick==0 && (original.Contains(g.Point) || Competes(g.Point)))).ToArray();
                if(pending.Length==0)
                {
                    if(!protectDepots) break;
                    var stockReport=ShelterPacket(game,seat);
                    int node=Enumerable.Range(0,stockReport.Layout.DrySites).FirstOrDefault(id=>
                        stockReport.KnownSeam(id) && stockReport.Remaining[id]<0 && !stockChecked.Contains(id),-1);
                    if(node<0) break;
                    stockChecked.Add(node);
                    if(MeasureStock(node,stockReport)) measuredStock++;
                    continue;
                }
                int localCount=pending.Count(g=>!original.Contains(g.Point));
                if(!protectDepots)
                    Require(localCount+examinedLocal<=original.Count,$"Seat {seat} needs {localCount} more survey areas " +
                        $"before the two depots become competitive; the opening contains {original.Count}");
                var goal=pending[0];
                examined.Add(goal.Point);
                if(!original.Contains(goal.Point)) examinedLocal++;
                var report=ShelterPacket(game,seat);
                bool close=goal.Prospect && RidgeConvoy.Fits(report.Layout,Hull.Scout,goal.Point.X,goal.Point.Y);
                using var placement=new Scenario.Edit(game);
                if(!TryObserve(scouts[0].Id,goal.Point,close) || close && !TryObserve(scouts[1].Id,goal.Point,true))
                {
                    UnseenStaysUndated(ShelterPacket(game,seat),goal.Point);
                    continue;
                }
                report=ShelterPacket(game,seat);
                Require(RidgeVision.Current(report,goal.Point.X,goal.Point.Y),
                    $"Seat {seat} lost its published observation of {goal.Point} after placing its scouts");
                var before=Dates(goal.Point);
                bool pendingStock=Enumerable.Range(0,report.Layout.DrySites).Any(id=>report.KnownSeam(id) &&
                    report.Remaining[id]<0 && report.Layout.TrySite(id,out var site) && (site.X,site.Y)==goal.Point);
                game.ObserveScoutFixture(seat);
                var after=Dates(goal.Point);
                if(pendingStock)
                    Require(after.Length>0 && after[0]==0,
                        $"Seat {seat} treated optical contact at {goal.Point} as a stock survey");
                else
                {
                    Require(after.Count(t=>t==report.Tick+1)>before.Count(t=>t==report.Tick+1),
                        $"Seat {seat} failed to date its legal observation of {goal.Point}");
                    observedGoals++;
                }
            }
            if(!protectDepots) SurveyPendingScoutDeposits(game,seat);
            foreach(var scout in scouts) game.StageReach(scout.Id,scout.Stand);
            if(protectDepots)
            {
                var remaining=game.ScoutSurvey(seat);
                Require(game.Tick+1==date,"Public reconnaissance changed the remembered-depot decision tick");
                Console.WriteLine($"Scout seat {seat} tick {game.Tick} public sweep checked {examined.Count}, dated {observedGoals}, " +
                    $"measured stock {measuredStock}/{stockChecked.Count}, new public points {remaining.Count(g=>!original.Contains(g.Point))}, " +
                    $"still older {string.Join(", ",remaining.Where(g=>g.Tick<date).Select(g=>$"{g.Point}@{g.Tick}"))}");
            }
        }

        private sealed record ScoutField(ScoutLandingCut Landing,int Recruited,int Eye,
            (int X,int Y) FarStand,(int X,int Y) Waiting,(int X,int Y) NearLot,(int X,int Y) FarLot);

        private static ScoutField OpenScoutShortcut(ScoutLandingCut landing)
        {
            var (d,seat,rig,_,span,end)=landing;
            int sign=end==0 ? -1 : 1;
            var map=d.View(seat).Layout;
            var origin=map.BridgeAnchor(span,end);
            var exit=map.BridgeAnchor(span,1-end);
            // The real bridge and AI-trained scout have already been proved
            // by the paired landing controls. No depot has been staged yet.
            d.StageReach(rig,(origin.X+sign*13000,origin.Y));
            int recruited=Own(d,seat,Hull.Scout).Id;
            int eye=d.FleetActor(seat,Hull.Scout,(exit.X-sign*5500,exit.Y));
            return ScoutFieldAt(d,new ScoutPriorityInputs(seat,span,end,rig,landing.Enemy,recruited,eye,d.Tick));
        }

        private static ScoutField ScoutFieldAt(Duel d,ScoutPriorityInputs inputs)
        {
            var (seat,span,end,rig,enemy,recruited,eye,tick)=inputs;
            int sign=end==0 ? -1 : 1;
            var report=ShelterPacket(d,seat);
            var map=report.Layout;
            Require(d.Tick==tick && map.IsField(span) && map.Open(span) && recruited!=eye &&
                report.Units.Count(u=>(u.Id==recruited || u.Id==eye) && u.Kind==Hull.Scout && u.Seat==seat)==2 &&
                report.ReportedContact(rig) is Contact cradle && cradle.Kind==Hull.Cradle && cradle.Seat==seat,
                "Saved priority situation lost the secured crossing, rig or scouts");
            var origin=map.BridgeAnchor(span,end);
            var exit=map.BridgeAnchor(span,1-end);
            (int X,int Y) Beyond(int distance,int dy=0)=>(exit.X-sign*distance,exit.Y+dy);
            return new ScoutField(new ScoutLandingCut(d,seat,rig,enemy,span,end),recruited,eye,Beyond(5500),
                (origin.X+sign*1500,origin.Y+2000),Beyond(21500,10000),Beyond(21500,-10000));
        }

        private static (int Near,int Far,DuelView Report) RevealAndWithdraw(ScoutField field,Duel branch,bool observerReady=false)
        {
            int seat=field.Landing.Seat, rival=1-seat, eye=field.Eye;
            if(observerReady)
            {
                // The priority cut already placed this idle eye. Repeating
                // the placement would journal a redundant fixture after a restore.
                var ready=Actor(branch,seat,eye);
                Require(At(ready,field.FarStand) && ready.State==Work.Idle && !ready.Detail.Deployed &&
                    !ready.RouteHeld,"The priority cut lost its idle forward observer");
            }
            else branch.StageReach(eye,field.FarStand);
            int first=branch.StageServiceSite(rival,Hull.Depot,field.NearLot);
            int second=branch.StageServiceSite(rival,Hull.Depot,field.FarLot);
            if(observerReady)
            {
                using var live=Scenario.TimedGameplay(branch,"priority-reveal");
                branch.Step();
            }
            else branch.Step();
            var disclosed=ShelterPacket(branch,seat);
            var observer=Actor(branch,seat,eye);
            var sight=new RidgeVision.Source(eye,observer.X,observer.Y,RidgeAdvance.Observe(disclosed,observer));
            Require(disclosed.Units.Where(u=>u.Id==first || u.Id==second)
                .Count(u=>sight.Covers(disclosed,u.X,u.Y))==2,"Missing live depot reports from the forward scout");
            branch.StageReach(eye,field.Waiting);
            var cfg=branch.Config;
            if(observerReady)
            {
                using var live=Scenario.TimedGameplay(branch,"priority-withdrawal");
                Until(branch,cfg.ThinkTicks,()=>cfg.PlanDue(branch.Tick),"Next plan after withdrawal");
            }
            else Until(branch,cfg.ThinkTicks,()=>cfg.PlanDue(branch.Tick),"Next plan after withdrawal");
            var stale=ShelterPacket(branch,seat);
            Require(stale.Layout.Structures.Count(s=>s.Id==first || s.Id==second)==2 &&
                stale.Units.All(u=>u.Id!=first && u.Id!=second),$"Seat {seat} missing or live stale reports");
            return (first,second,stale);
        }

        private static void CheckScoutPublicPriority(ScoutField field,string id)
        {
            int seat=field.Landing.Seat, eye=field.Eye;
            var priority=field.Landing.Game;
            var absent=ScoutComparison(priority)();
            Scenario.Situation.CompareBranch(id,absent,"without-depots");
            var (earlyNear,earlyFar,early)=RevealAndWithdraw(field,priority,observerReady:true);
            var publicDistricts=early.Layout.Homelands.ToArray().Select(early.Layout.Survey.Pad)
                .Select(p=>early.ProspectArea(p.X,p.Y)).ToHashSet();
            int unmappedGoals;
            using(Scenario.TimedGameplay(priority,"priority-with-depots"))
            {
                var earlyMarches=priority.ThinkScoutOrders(seat);
                unmappedGoals=earlyMarches.Count(g=>g.Building==0 && g.District && g.Last==0 &&
                    publicDistricts.Contains(g.Goal) && !RidgeVision.Current(early,g.Goal.X,g.Goal.Y));
                Require(unmappedGoals>0,
                    $"Seat {seat} did not pursue unmapped public ground while two old depot reports were available");
            }
            absent.StageReach(eye,field.Waiting);
            using var control=Scenario.TimedGameplay(absent,"priority-without-depots");
            Advance(absent,priority.Tick-absent.Tick);
            var noReports=ShelterPacket(absent,seat);
            var noDepotOrders=absent.ThinkScoutOrders(seat);
            Require(noReports.Layout.Structures.All(s=>s.Id!=earlyNear && s.Id!=earlyFar) &&
                noDepotOrders.All(g=>g.Building!=earlyNear && g.Building!=earlyFar),
                "Absent depots produced a remembered survey objective");
            Scenario.ObserveOutcome("public-priority",new
            {
                Seat=seat, Board=early.Layout.Code, Survey=early.Layout.SurveyStamp, UnmappedGoals=unmappedGoals,
                Near=earlyNear, Far=earlyFar,
                AbsentReports=noReports.Layout.Structures.Count(s=>s.Id==earlyNear || s.Id==earlyFar),
                AbsentOrders=noDepotOrders.Count(g=>g.Building==earlyNear || g.Building==earlyFar)
            });
        }

        private static ScoutInputs AuthorDepotMemory(ScoutField field,bool legacy=false)
        {
            var (d,seat,_,_,span,end)=field.Landing;
            var (waiting,nearLot,farLot)=(field.Waiting,field.NearLot,field.FarLot);
            int recruited=field.Recruited, eye=field.Eye;
            var cfg=d.Config;
            var map=d.View(seat).Layout;
            // The same scouts make genuine observations of the nearer
            // competing fields, before either depot exists or can be seen.
            var arrival=ShelterPacket(d,seat);
            var recruit=Actor(d,seat,recruited);
            var optics=RidgeAdvance.Observe(arrival,recruit) ??
                throw new InvalidOperationException($"Seat {seat} does not own recruited scout {recruited}");
            int radius=cfg.Sight(Hull.Scout);
            int gap=map.Scale.Gap(Hull.Scout,Hull.Scout);
            bool SupportsPair((int X,int Y) point)
            {
                double distance=Battlefield.Length(point.X-waiting.Item1,point.Y-waiting.Item2);
                if(distance<=gap || distance>radius || RidgeBridgePermit.EndOf(map,span,point.X,point.Y)!=end ||
                    !d.OpenForStage(recruited,point.X,point.Y) ||
                    !RidgeConvoy.Clear(arrival.Layout,Hull.Scout,point.X,point.Y,waiting.Item1,waiting.Item2)) return false;
                var source=new RidgeVision.Source(recruited,point.X,point.Y,optics);
                return !source.Covers(arrival,nearLot.Item1,nearLot.Item2) &&
                    !source.Covers(arrival,farLot.Item1,farLot.Item2);
            }
            var secondStand=SurveyStands(arrival.Layout,waiting).TakeWhile(p=>
                Math.Max(Math.Abs(p.X-waiting.Item1),Math.Abs(p.Y-waiting.Item2))<=radius)
                .Where(SupportsPair).Select(p=>((int X,int Y)?)p).FirstOrDefault() ??
                throw new InvalidOperationException($"No clear and concealed pair of scout stands on {map.Code} span {span}");
            d.StageReach(recruited,secondStand);
            PrepareDepotRecon(d,seat,new[]{(recruited,secondStand),(eye,waiting)},nearLot,farLot,legacy:legacy);
            var (near,far,stale)=RevealAndWithdraw(field,d);
            if(legacy) return new ScoutInputs(seat,span,end,field.Landing.Enemy,recruited,eye,near,far,stale.Tick);
            PrepareDepotRecon(d,seat,new[]{(recruited,secondStand),(eye,waiting)},nearLot,farLot,protectDepots:true);
            var ready=ShelterPacket(d,seat);
            bool IsDepot(RidgeSite site)=>site.Id==near || site.Id==far;
            Require(ready.Tick==stale.Tick && ready.Units.All(u=>u.Id!=near && u.Id!=far) &&
                ready.Layout.Structures.Where(IsDepot).SequenceEqual(stale.Layout.Structures.Where(IsDepot)),
                "Public reconnaissance changed the stale depot witness or decision tick");
            return new ScoutInputs(seat,span,end,field.Landing.Enemy,recruited,eye,near,far,stale.Tick);
        }

        private static void UseScoutShortcut(Duel d,ScoutInputs inputs,string observation,bool legacy)
        {
            var (seat,span,end,enemy,recruited,eye,near,far,tick)=inputs;
            int sign=end==0 ? -1 : 1,rival=1-seat;
            var cfg=d.Config;
            var stale=ShelterPacket(d,seat);
            var map=stale.Layout;
            Require(d.Tick==tick && cfg.PlanDue(tick) && map.IsField(span) && map.Open(span) &&
                near!=far && recruited!=eye && stale.Units.All(u=>u.Id!=near && u.Id!=far && u.Id!=enemy) &&
                stale.Layout.Structures.Count(s=>(s.Id==near || s.Id==far) && s.Kind==Hull.Depot && s.Seat==rival)==2 &&
                stale.Units.Count(u=>(u.Id==recruited || u.Id==eye) && u.Kind==Hull.Scout && u.Seat==seat)==2,
                "Saved scout situation lost the pre-decision bridge, observers or private depot memories");
            bool Depot(int id)=>id==near || id==far;
            var remembered=stale.Layout.Structures.Where(s=>Depot(s.Id)).ToArray();
            var assigned=new System.Collections.Generic.Dictionary<int,Duel.ScoutMarchProbe>();
            var accepted=new System.Collections.Generic.Dictionary<int,Duel.ScoutMarchProbe>();
            var preceding=new Dictionary<int,Duel.ScoutMarchProbe>();
            var reversals=new HashSet<int>();
            var reacquired=new System.Collections.Generic.HashSet<(int Scout,int Depot)>();
            var ordered=new HashSet<(int Scout,int Depot)>();
            var reported=new HashSet<int>();
            bool overlap=false;
            bool Reacquired(Duel.ScoutMarchProbe order)=>reacquired.Contains((order.Order.Unit,order.Building));
            static (int X,int Y) Waypoint(Duel.ScoutMarchProbe order)=>(order.Order.X,order.Order.Y);
            bool ScoutSees(DuelView report,int id,Contact target)
            {
                var scout=report.ReportedContact(id);
                if(scout==null) return false;
                var sensor=RidgeAdvance.Observe(report,scout);
                return new RidgeVision.Source(id,scout.X,scout.Y,sensor).Covers(report,target.X,target.Y);
            }
            void CollectOrders(DuelView before)
            {
                foreach(var order in d.ThinkScoutOrders(seat))
                {
                    int scout=order.Order.Unit;
                    if(scout!=recruited && scout!=eye) continue;
                    if(accepted.TryGetValue(scout,out var last))
                    {
                        if(preceding.TryGetValue(scout,out var first) && Waypoint(first)==Waypoint(order) &&
                            Waypoint(last)!=Waypoint(order) && reversals.Add(scout))
                            Console.WriteLine($"Scout seat {seat} tick {d.Tick}: #{scout} reversed " +
                                $"{Waypoint(first)} → {Waypoint(last)} → {Waypoint(order)}; " +
                                $"objectives {first.Goal}@{first.Last}, {last.Goal}@{last.Last}, {order.Goal}@{order.Last}");
                        if(Depot(last.Building) && order.Building!=last.Building)
                        {
                            var contact=before.ReportedContact(last.Building);
                            var memory=before.KnownBuildings.ToArray().FirstOrDefault(b=>b.Id==last.Building);
                            int other=scout==eye ? recruited : eye;
                            string seen=contact==null ? "no current contact" :
                                $"current contact, assigned scout sight={ScoutSees(before,scout,contact)}, " +
                                $"other scout sight={ScoutSees(before,other,contact)}";
                            int resource=Enumerable.Range(0,before.Layout.DrySites).FirstOrDefault(i=>
                                before.KnownSeam(i) && before.Remaining[i]<0 &&
                                before.Layout.TrySite(i,out var site) && (site.X,site.Y)==order.Goal,-1);
                            string date=memory.Id==last.Building ? memory.LastSeenTick.ToString() : "missing";
                            Console.WriteLine($"Scout seat {seat} tick {d.Tick}: #{scout} left depot {last.Building} " +
                                $"(last seen {date}, {seen}) for {order.Goal} " +
                                $"(building {order.Building}, dated {order.Last}, unmeasured resource {resource})");
                        }
                        preceding[scout]=last;
                    }
                    accepted[scout]=order;
                    if(!Depot(order.Building))
                    {
                        if(assigned.TryGetValue(order.Order.Unit,out var prior) && !Reacquired(prior))
                            assigned.Remove(order.Order.Unit);
                        continue;
                    }
                    Require(remembered.Any(s=>s.Id==order.Building && (s.X,s.Y)==order.Goal),
                        $"Scout {order.Order.Unit} marched to a depot position absent from its legal report");
                    if(ordered.Add((scout,order.Building)))
                        Console.WriteLine($"Scout seat {seat} tick {d.Tick}: #{scout} took depot {order.Building} " +
                            $"at {order.Goal} via {Waypoint(order)}");
                    if(!assigned.TryGetValue(order.Order.Unit,out var previous) || !Reacquired(previous))
                        assigned[order.Order.Unit]=order;
                }
                if(!overlap && accepted.TryGetValue(recruited,out var firstScout) &&
                    accepted.TryGetValue(eye,out var secondScout) &&
                    firstScout.Building==secondScout.Building && firstScout.Goal==secondScout.Goal)
                {
                    bool Moving(Duel.ScoutMarchProbe order)
                    {
                        var scout=Actor(d,seat,order.Order.Unit);
                        return scout.State==Work.Move && !scout.RouteHeld && (scout.TargetX,scout.TargetY)==Waypoint(order);
                    }
                    if(Moving(firstScout) && Moving(secondScout))
                    {
                        overlap=true;
                        Console.WriteLine($"Scout seat {seat} tick {d.Tick}: #{recruited} and #{eye} " +
                            $"are simultaneously moving for {firstScout.Goal} (building {firstScout.Building}) " +
                            $"via {Waypoint(firstScout)} and {Waypoint(secondScout)}");
                        if(assigned.TryGetValue(recruited,out var firstTask) &&
                            assigned.TryGetValue(eye,out var secondTask) && firstTask.Building!=secondTask.Building)
                        {
                            bool firstAbandoned=Reacquired(firstTask) && !Reacquired(secondTask) &&
                                firstScout.Building==secondTask.Building;
                            bool secondAbandoned=Reacquired(secondTask) && !Reacquired(firstTask) &&
                                secondScout.Building==firstTask.Building;
                            Require(!firstAbandoned && !secondAbandoned,
                                $"Seat {seat} doubled an unfinished depot observation at tick {d.Tick} " +
                                $"while its assigned scout still had an active accepted route");
                        }
                    }
                }
            }
            int JourneyTicks(Contact scout)
            {
                var sensor=RidgeAdvance.Observe(stale,scout) ??
                    throw new InvalidOperationException($"Missing scout optics for {scout.Id}");
                int Travel(RidgeSite site)
                {
                    var target=(site.X,site.Y);
                    var bounds=SurveyStands(stale.Layout,target).TakeWhile(p=>
                        Math.Max(Math.Abs(p.X-site.X),Math.Abs(p.Y-site.Y))<=sensor.Range.Limit);
                    foreach(var p in bounds)
                    {
                        if(!RidgeConvoy.Fits(stale.Layout,Hull.Scout,p.X,p.Y) ||
                            !new RidgeVision.Source(scout.Id,p.X,p.Y,sensor).Covers(stale,site.X,site.Y)) continue;
                        var route=Duel.FieldRoute(scout.X,scout.Y,p.X,p.Y,stale.Layout,Hull.Scout);
                        if(route==null) continue;
                        double length=RidgeStanding.RouteLength(scout.X,scout.Y,route);
                        int travel=(int)Math.Ceiling(length*Duel.Rate/scout.Speed);
                        int decisions=(int)Math.Ceiling(length/cfg.Sight(Hull.Scout));
                        return checked(travel+route.Count+cfg.ThinkTicks*(decisions+2));
                    }
                    throw new InvalidOperationException($"Scout {scout.Id} has no authorized observation route to depot {site.Id}");
                }
                Require(scout.Speed>0,$"Scout {scout.Id} cannot travel");
                return remembered.Max(Travel);
            }
            var scouts=new[]{Actor(d,seat,recruited),Actor(d,seat,eye)};
            int limit=checked(d.Tick+scouts.Max(JourneyTicks));
            var progress=scouts.ToDictionary(s=>s.Id,s=>(s.X,s.Y,d.Tick));
            string Evidence(Contact scout)
            {
                string objective=accepted.TryGetValue(scout.Id,out var prior)
                    ? $"{prior.Goal} (building {prior.Building}, observed {prior.Last}, district {prior.District})" : "no accepted objective";
                bool clear=RidgeConvoy.Clear(d.View(seat).Layout,Hull.Scout,scout.X,scout.Y,scout.TargetX,scout.TargetY);
                return $"scout {scout.Id}, objective {objective}, {scout.State} at {scout.X}/{scout.Y}, " +
                    $"target {scout.TargetX}/{scout.TargetY}, known clear {clear}, held {scout.RouteHeld}";
            }
            CollectOrders(stale);
            var b=Actor(d,seat,eye);
            int middle=map.SpanX(span);
            var deck=map.Deck(span);
            double centre=deck.Along(middle,map.SpanYAt(span,middle));
            var landing=map.BridgeAnchor(span,1-end);
            var cut=map.WithPassages(map.OpenMask.Without(span));
            var hull=map.ConvoyWalls(Hull.Scout);
            bool entered=false, usedDeck=false;
            bool Dry(RidgeMap ground,int x,int y,int tx,int ty) =>
                !ground.CrossesWake(x,y,tx,ty,hull.HalfX,hull.HalfY) &&
                ground.DryTidalSweep(x,y,tx,ty,hull.HalfX,hull.HalfY);
            DuelView ObserveDepots()
            {
                var report=ShelterPacket(d,seat);
                foreach(var site in remembered)
                    if(!reported.Contains(site.Id) && report.ReportedContact(site.Id) is Contact depotContact &&
                        (depotContact.X,depotContact.Y)==(site.X,site.Y))
                    {
                        reported.Add(site.Id);
                        Console.WriteLine($"Scout seat {seat} tick {d.Tick}: depot {site.Id} first reacquired by seat; " +
                            $"scout {recruited} sight={ScoutSees(report,recruited,depotContact)}, " +
                            $"scout {eye} sight={ScoutSees(report,eye,depotContact)}");
                    }
                foreach(var assignment in assigned.Values)
                {
                    if(Reacquired(assignment)) continue;
                    var scout=Actor(d,seat,assignment.Order.Unit);
                    var sensor=RidgeAdvance.Observe(report,scout);
                    if(report.ReportedContact(assignment.Building) is Contact target &&
                        (target.X,target.Y)==assignment.Goal &&
                        new RidgeVision.Source(scout.Id,scout.X,scout.Y,sensor).Covers(report,target.X,target.Y))
                        reacquired.Add((scout.Id,assignment.Building));
                }
                return report;
            }
            int arrived=0;
            while((arrived==0 || reacquired.Count<2) && d.Tick<limit && d.Winner<0)
            {
                d.Step();
                var report=ObserveDepots();
                if(cfg.PlanDue(d.Tick))
                {
                    foreach(var started in scouts)
                    {
                        var scout=Actor(d,seat,started.Id);
                        if(assigned.TryGetValue(scout.Id,out var assignment) && Reacquired(assignment)) continue;
                        var prior=progress[scout.Id];
                        if((scout.X,scout.Y)!=(prior.X,prior.Y) || scout.State!=Work.Move)
                            progress[scout.Id]=(scout.X,scout.Y,d.Tick);
                        else if(d.Tick-prior.Tick>2*cfg.ThinkTicks)
                            throw new InvalidOperationException(
                                $"Scout failed to advance across two planning intervals at tick {d.Tick}: {Evidence(scout)}");
                    }
                    CollectOrders(report);
                }
                if(arrived!=0) continue;
                if(!assigned.ContainsKey(eye) || !report.Layout.Open(span))
                {
                    entered=usedDeck=false;
                    continue;
                }
                b=Actor(d,seat,eye);
                bool beyondMidpoint=sign*(deck.Along(b.X,b.Y)-centre)<0;
                bool inAperture=map.OnFailedSection(span,b.X,b.Y);
                if(inAperture && !beyondMidpoint) entered=true;
                if(!entered) continue;
                // Prove this deck supplied support over water. Its break plate
                // need not coincide with where travel can step onto dry ground.
                if(inAperture && !usedDeck && deck.Contains(b.X,b.Y) && !Dry(report.Layout,b.X,b.Y,b.X,b.Y) &&
                    !cut.TidalSupport(b.X,b.Y,out _))
                {
                    usedDeck=true;
                    Console.WriteLine($"Scout seat {seat} tick {d.Tick}: span {span} supplies wet tread at ({b.X}, {b.Y})");
                }
                if(usedDeck && beyondMidpoint && Dry(report.Layout,b.X,b.Y,landing.X,landing.Y) &&
                    RidgeConvoy.Clear(report.Layout,Hull.Scout,b.X,b.Y,landing.X,landing.Y))
                {
                    arrived=d.Tick;
                    Console.WriteLine($"Scout seat {seat} tick {d.Tick}: span {span} reached dry bank at ({b.X}, {b.Y}) " +
                        $"with a clear ground leg to {landing}");
                }
                else if(!inAperture && (!usedDeck || !beyondMidpoint || !Dry(report.Layout,b.X,b.Y,b.X,b.Y)))
                    entered=usedDeck=false;
            }
            if(assigned.Count!=2 || !assigned.Values.Select(a=>a.Building).OrderBy(id=>id)
                .SequenceEqual(new[]{near,far}.OrderBy(id=>id)) || reacquired.Count!=2)
                throw new InvalidOperationException(
                    $"Seat {seat} tick {d.Tick} did not send two scouts to reacquire the two remembered depots: " +
                    string.Join("; ",scouts.Select(s=>Evidence(Actor(d,seat,s.Id)))));
            Require(arrived!=0,$"Scout {eye} tick {d.Tick} failed to cross surveyed span {span}, {b.State} at {b.X},{b.Y}");
            var (deployed,released)=CheckScoutDeckWatch(d,inputs);
            Scenario.ObserveOutcome(observation,new
            {
                Seat=seat, Legacy=legacy, Board=map.Code, Survey=map.SurveyStamp, Span=span, BeforeTick=stale.Tick,
                ArriveTick=arrived, DeployTick=deployed, ReleaseTick=released, Holding=Actor(d,seat,eye).Detail.Deployed,
                Depots=reacquired.Select(p=>p.Depot).OrderBy(id=>id).ToArray()
            });
            Console.WriteLine($"Scout seat {seat}, stale depots split {stale.Tick}, crossed {arrived}, " +
                $"deployed {deployed}, released {released}");
        }

        internal static (int Deployed,int Released) CheckScoutDeckWatch(Duel d,ScoutInputs inputs)
        {
            int seat=inputs.Seat,span=inputs.Span,eye=inputs.Eye,enemy=inputs.Enemy,rival=1-seat;
            int sign=inputs.EntryEnd==0 ? -1 : 1;
            var cfg=d.Config;
            // Keep the open deck visible while only its hostile traffic leaves
            // sight. An old sighting must not hold the spotter in service.
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Next plan after crossing");
            var before=ShelterPacket(d,seat);
            var map=before.Layout;
            Require(map.IsField(span) && map.Open(span),"Spotter fixture lost the selected open deck");
            var deck=map.Deck(span);
            var traffic=(X:map.SpanX(span),Y:map.SpanY(span));
            Require(map.OnFailedSection(span,traffic.X,traffic.Y) && d.OpenForStage(enemy,traffic.X,traffic.Y),
                "No fitted hostile traffic position on the selected deck");
            d.StageReach(enemy,traffic);
            var staged=ShelterPacket(d,seat);
            var observer=Actor(d,seat,eye);
            var target=Actor(d,rival,enemy);
            var sensor=RidgeAdvance.Observe(staged,observer) ??
                throw new InvalidOperationException($"Seat {seat} has no scout optics");
            bool Threatens(Contact gun,int x,int y)=>cfg.Damage(gun.Kind)>0 &&
                RidgeTargeting.Within(map,gun,x,y,cfg.Reach(gun.Kind));
            // A long oblique deck can have no sight from either bank.
            // Author a lawful stationary viewpoint near the actual traffic.
            var station=SurveyStands(map,traffic)
                .TakeWhile(p=>Math.Max(Math.Abs(p.X-traffic.X),Math.Abs(p.Y-traffic.Y))<=sensor.Range.Limit)
                .Where(p=>sign*(deck.Along(p.X,p.Y)-deck.Length/2)>0 && d.OpenForStage(eye,p.X,p.Y) &&
                    !Threatens(target,p.X,p.Y) && !staged.Units.Any(c=>staged.Hostile(c.Seat) && Threatens(c,p.X,p.Y)) &&
                    map.FireLine(p.X,p.Y,traffic.X,traffic.Y) &&
                    new RidgeVision.Source(eye,p.X,p.Y,sensor).Covers(staged,traffic.X,traffic.Y))
                .Select(p=>((int X,int Y)?)p).FirstOrDefault() ??
                throw new InvalidOperationException($"No fitted lookout in sight of safe deck traffic on span {span}");
            d.StageReach(eye,station);
            var live=ShelterPacket(d,seat);
            var watch=Actor(d,seat,eye);
            Require(live.Passages[span].Seen && live.Units.Any(u=>u.Id==enemy) &&
                new RidgeVision.Source(eye,watch.X,watch.Y,RidgeAdvance.Observe(live,watch))
                    .Covers(live,traffic.X,traffic.Y),"Missing deck traffic in the staged scout’s view");
            Require(!live.Units.Any(c=>live.Hostile(c.Seat) && Threatens(c,station.X,station.Y)),
                "Staged lookout is exposed to a hostile gun");
            d.Think(seat);
            Require(Actor(d,seat,eye).Detail.Deployed,"No spotter over the occupied crossing");
            d.StageReach(enemy,RemoteStand(d,rival));
            Advance(d,cfg.ThinkTicks);
            var lost=ShelterPacket(d,seat);
            Require(lost.Passages[span].Seen && lost.Layout.Open(span) && lost.Units.All(u=>u.Id!=enemy) &&
                Actor(d,seat,eye).Detail.Deployed,"Expected only the hostile traffic to leave sight");
            d.Think(seat);
            Require(!Actor(d,seat,eye).Detail.Deployed,$"Seat {seat} kept an obsolete spotter at tick {d.Tick}");
            return (live.Tick,lost.Tick);
        }
    }
}
