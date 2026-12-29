#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Exercise the real envelope, including any physical profile, before
        // changing just the arena field. Do not hard-code a byte offset.
        internal static void ReplaceArena(byte[] state, byte code)
        {
            using var buffer = new MemoryStream(state, true);
            using var reader = new BinaryReader(buffer);
            Header(new MatchStream(reader), null, RidgeScale.Default, out _,out _);
            buffer.Position -= sizeof(int);
            using var writer = new BinaryWriter(buffer);
            writer.Write((int)code);
        }
    }

    public static partial class DuelChecks
    {
        // These public layers are regenerated. Matching save bytes alone
        // cannot detect a missing turn, shifted shore or displaced deposit.
        private static void CheckSurveyRestore(RidgeMap original, RidgeMap restored)
        {
            var hints=original.TravelApproaches.ToArray();
            var roads=hints.Where(r=>!r.Natural).ToArray();
            Require(original.SurveyStamp==restored.SurveyStamp && hints.SequenceEqual(restored.TravelApproaches.ToArray()) &&
                original.UpstreamDeck.Equals(restored.UpstreamDeck) &&
                original.Open(RidgeMap.Upstream)==restored.Open(RidgeMap.Upstream) &&
                original.BridgeAnchor(RidgeMap.Upstream,0)==restored.BridgeAnchor(RidgeMap.Upstream,0) &&
                original.BridgeAnchor(RidgeMap.Upstream,1)==restored.BridgeAnchor(RidgeMap.Upstream,1) &&
                original.TidalSpans.ToArray().SequenceEqual(restored.TidalSpans.ToArray()) &&
                roads.SequenceEqual(original.CrossingApproaches.ToArray()) &&
                roads.SequenceEqual(restored.CrossingApproaches.ToArray()) &&
                original.Coast.Cuts.ToArray().SequenceEqual(restored.Coast.Cuts.ToArray()) &&
                original.Coast.Fans.SequenceEqual(restored.Coast.Fans) &&
                original.SiteTotal==restored.SiteTotal &&
                original.HighlandForest().SequenceEqual(restored.HighlandForest()) &&
                Enumerable.Range(0,original.SiteTotal).All(i=>original.Site(i)==restored.Site(i)),
                $"Restored crossing, tidal span, shore, forest or resource geometry changed on {original.Code}");
        }

        // Only dry natural legs exercise the meadow route. Fixed tidal
        // decks also carry ungraded hints and must not satisfy that control.
        private static RidgeMap ApproachReplay()
        {
            ReplayApproaches(-1241888511,false,"41253B50F7EE5A95551A3C532C8AF8AADAF432E59545B62374A8A2A757A2E2ED");
            ReplayApproaches(RidgeMap.ShelfVariants-1,true,WideSurveyWitness);
            return ReplayApproaches(68231,true,"FB73DD7FC48A920123C33934EBCCADAB8B5903EEB3651B7DAE052B1B195114D6");
        }

        private static RidgeMap ReplayApproaches(int seed,bool switchback,string expected)
        {
            var config=RidgeConfig.Standard;
            Require(RidgeMap.TryRollBoard(seed,false,config.CoverCount,null,out var survey) &&
                survey.SourceSeed==(seed&int.MaxValue) && !survey.CrossingApproaches.IsEmpty &&
                HasNaturalGround(survey),
                $"Changed natural and built approaches for draw {seed}");
            if(survey.SourceSeed is 905595137 or 68231)
                Require(DuelView.AdmittedLandscape(survey,seed&int.MaxValue),
                    $"Wide Watch landscape drifted from the admitted survey for draw {seed}");
            // The upstream bridge spans the actual channel. The engineered
            // approaches on the primary crossing and permanent switchbacks
            // are distinct witnesses and cannot stand in for one another.
            var roads=survey.CrossingApproaches.ToArray().Where(r=>r.Span==0).ToArray();
            var fixedDecks=survey.TidalSpans.ToArray().Where(s=>!s.Equals(survey.UpstreamDeck)).ToArray();
            Require(roads.Select(r=>r.Bank).Distinct().Count()==RidgeMap.Banks &&
                roads.SequenceEqual(survey.TravelApproaches.ToArray().Where(r=>r.Span==0 && !r.Natural)) &&
                (fixedDecks.Length>0)==switchback,
                $"Lost an engineered approach or changed fixed switchbacks for draw {seed}");
            CheckTidalSpans(survey);
            if(switchback)
            {
                var field=survey.ForDeployment();
                CheckTidalWheel(field,fixedDecks[0]);
                ApproachCover(field);
            }
            string witness=SurveyWitness(survey);
            Require(witness==expected,
                $"Crossing survey changed for v{RidgeMap.Version} {survey.Code}: {witness}");
            var live=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,config,survey:survey);
            using var journal=Scenario.Record(live,1,1,watch:true);
            live.WatchTick();
            var match=RecordedMatch.Decode(journal.Capture().Encode());
            var reader=match.Open(live.Tick);
            var rebuilt=reader.Game.CheckpointSurvey;
            Require(!ReferenceEquals(rebuilt,live.CheckpointSurvey),"Cold replay shared live survey");
            CheckSurveyRestore(survey,rebuilt);
            reader.Seek(match.StartTick,0);
            reader.Seek(live.Tick);
            Require(ReferenceEquals(rebuilt,reader.Game.CheckpointSurvey) &&
                reader.Game.SaveState().SequenceEqual(live.SaveState()),"Rewind changed the crossing survey or state");
            CheckSurveyRestore(survey,reader.Game.CheckpointSurvey);
            return survey;
        }

        internal static void MatchStateChecks()
        {
            var survey=ApproachReplay();
            void Test(Duel d, string label, int ticks, bool watch)
            {
                void Move(Duel game)
                {
                    if (watch) game.WatchTick();
                    else { game.Think(0); game.Think(1); game.Step(); }
                }

                if (watch) d.OpenAudience();
                using var source = Scenario.Record(d);
                int size = 0, checks = 0;
                foreach (int target in new[] {0, 1, 31, 301, 911, ticks})
                {
                    while (d.Tick < target && d.Winner < 0) Move(d);
                    var checkpoint = d.CaptureCheckpoint();
                    var state = checkpoint.State;
                    var other = checkpoint.Restore();
                    CheckSurveyRestore(d.CheckpointSurvey,other.CheckpointSurvey);
                    using var restored = Scenario.Record(other);
                    Require(state.SequenceEqual(other.SaveState()) && other.StagedSource==d.StagedSource, $"Restore {label} tick {d.Tick}");
                    size = Math.Max(size, state.Length);
                    for (int n = 0; n < 63 && other.Winner < 0; n++)
                    {
                        _ = watch ? other.WatchReport(n % 3 - 1) : other.View(n & 1);
                        Move(other);
                    }
                    Require(state.SequenceEqual(d.SaveState()), "Restored graph mutated its source");
                    while (d.Tick < other.Tick && d.Winner < 0) Move(d);
                    Require(d.SaveState().SequenceEqual(other.SaveState()), $"Continuation {label} tick {d.Tick}");
                    checks++;
                }
                Console.WriteLine($"PASS {label} {checks} checkpoint continuations through {d.Tick}, peak {size} bytes");
            }

            Test(new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, RidgeConfig.Standard, false,
                survey, 5), "Watch", 4100, true);
            Test(new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, RidgeConfig.Standard, true,
                survey, 7), "Solo", 5200, false);
            Test(new Duel(Arena.Ridge, Side.FarShore, Side.Custodians,
                survey:RidgeMap.Generate(68231,true)), "Compact", 1000, false);
            Test(new Duel(Arena.Ridge, Side.Custodians, Side.FarShore,
                survey:RidgeMap.Generate(615)), "Held-out survey", 1000, false);

            Require((byte)Arena.Ridge == 2 && Enum.GetValues<Arena>().SequenceEqual(new[]{Arena.Ridge}),
                "Ridge archive identity changed");
            foreach (byte code in new byte[] { 0, 1, 3, byte.MaxValue })
            {
                try { _ = new Duel((Arena)code, Side.FarShore, Side.Custodians); throw new Exception("Invalid arena opened"); }
                catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "map") { }
                var state = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians).SaveState();
                Duel.ReplaceArena(state, code);
                RejectRecording(()=>Duel.RestoreState(state), "invalid arena");
            }

            var original = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians).SaveState();
            for (int version=0;version<Duel.StateFormat;++version)
            {
                var retired=original.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(retired.AsSpan(sizeof(int)),version);
                var retained=retired.ToArray();
                RejectRecording(()=>Duel.RestoreState(retired), $"retired checkpoint {version}");
                Require(retired.SequenceEqual(retained),"Rejected checkpoint changed");
            }
            foreach (var bytes in new[] {original[..^1], original.Concat(new byte[]{ 0 }).ToArray(), new byte[24]})
            {
                try { Duel.RestoreState(bytes); throw new Exception("Malformed checkpoint loaded"); }
                catch (InvalidDataException) { }
                catch (EndOfStreamException) { }
            }
        }
    }
}
