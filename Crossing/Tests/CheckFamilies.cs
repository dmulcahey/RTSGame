#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Crossing;

internal static partial class Checks
{
    // Serial runs and isolated tickets enumerate the same executable cases.
    // A family owns all steps sharing a duel, socket, recorder or replay.
    internal sealed record Family(string Name, Action Test, bool Nested = false, bool? Finish = null, string? ProbeTitle = null, string? Owner = null,
        bool HostEvidence = false)
    {
        internal static Family Probe(Action test, string? name = null) =>
            new(name ?? test.Method.Name, test, true);
        internal static Family Siege(Action<bool> siege, bool finish) =>
            new($"{siege.Method.Name}.{(finish ? "finished" : "unfinished")}", () => siege(finish), Finish: finish);

        internal void Run(string suite)
        {
            var watch = Stopwatch.StartNew();
            using var timing = Scenario.MeasureTiming(suite + "." + Name);
            bool passed = false;
            try
            {
                // Only split trials have repeatable selectors. Direct corpus
                // failures keep the enclosing suite as their reproduction.
                bool corpus = suite == "REACH" && (Test == DuelChecks.SurveyAccess || Test == DuelChecks.ReachClearance);
                if (corpus || !CanRecordCase(suite, Name) || !Scenario.RunCase(suite, this))
                {
                    if (Nested) Scenario.Probe(Test, ProbeTitle ?? Name);
                    else Test();
                }
                passed = true;
            }
            finally
            {
                timing.Report(passed);
                Console.WriteLine($"FAMILY {suite}.{Name} {(passed ? "passed" : "failed")} elapsed_us={watch.Elapsed.Ticks / 10}");
            }
        }
    }

    // Stage schedules the partitioned opening owner separately. The single
    // SCALE opening family can stand for matching evidence in reuse mode.
    private static readonly string[] Defaults = (ShardedSuites + " LAYOUT DRILL").Split(' ')
        .Where(s => s != "SCALE_OPENING").ToArray();
    private static readonly Action Deliveries = DuelChecks.OpeningDeliveries;
    private sealed record Job(string Suite, Family Case)
    {
        internal string Key => Suite + "." + Case.Name;
        // Prebuilt local simulations keep the whole suite's runtime admission.
        // NeedsHost independently says whether the game server must be present.
        internal string Resource => !official && Resolve(Suite).LocalFamilies ? "native"
            : Case.Test == DrillScenarios.Managed ? "managed" : Resolve(Suite).Execution;
        internal string? OpeningSurvey => OpeningSuite(Suite) ? DuelChecks.OpeningSurveyLabel(Case.Name) : null;
        internal bool IsDelivery => OpeningSurvey != null;
        internal bool Openings => IsDelivery || Suite == "SCALE" && Case.Test == Deliveries;
    }

    private static Job[] StageJobs(bool reuseOpenings) => Defaults
        .SelectMany(suite => Discover(suite).Select(family => new Job(suite, family)))
        .Where(job => reuseOpenings || !job.Openings).ToArray();

    private static Family[] ScenarioLimitFamilies() =>
        new Action[] { DuelChecks.ScenarioLimits, DuelChecks.MatchStorageLimits }
            .SelectMany(probe => FromProbe(probe, ProbeFamilies(new[] { probe }, originalTitle: true))).ToArray();

    private static IEnumerable<Family> LayoutFamilies()
    {
        yield return new(nameof(LayoutChecks), LayoutChecks.Run);
        yield return new(nameof(FilmChecks), FilmChecks.Run);
    }

    // Frozen delegates carry no socket, game or recording across cases.
    // Every network lifecycle keeps the same abbreviated-mode operations.
    private static Family[] FocusCases => LocalFocusCases.Value;
    private static readonly Lazy<Family[]> LocalFocusCases = new(() => FocusFamilies().ToArray());
    private static IEnumerable<Family> FocusFamilies()
    {
        foreach (Action test in new Action[] { Estuary, DuelChecks.SiteTrial, DuelChecks.ReachChecks, DuelChecks.RidgeFocus })
        {
            if (test == DuelChecks.SiteTrial)
            {
                // These are simulator cases. Only the network children below own native histories.
                foreach (var site in SiteCases) yield return site;
                continue;
            }
            string owner = test.Method.DeclaringType!.Name + "." + test.Method.Name;
            yield return new(owner, test, Nested: true, ProbeTitle: test.Method.Name, Owner: owner);
        }
        foreach (var child in FromProbe(NetworkChecks.Run, NetworkChecks.FocusProbes()))
            yield return child with
            {
                Name = child.Owner + "." + child.Name, Nested = true, ProbeTitle = nameof(NetworkChecks.Run),
                HostEvidence = child.Name is not ("Transport" or "Volley" or "RidgeAdmission")
            };
    }

    // Fog and open play share the host assertion. The area surveys each
    // retain all four resource profiles, independent of their neighbours.
    private static IEnumerable<Family> FrontierFamilies()
    {
        const string host = nameof(NetworkChecks) + "." + nameof(NetworkChecks.Frontier);
        yield return new(host, () => NetworkChecks.Frontier(Host), Owner: host, HostEvidence: true);
        foreach (var block in FromProbe(DuelChecks.FrontierArea,
            ProbeFamilies(DuelChecks.FrontierAreaBlocks(), originalTitle: true)))
            yield return block;
        foreach (var check in new Action[] { DuelChecks.FrontierRoutes, DuelChecks.WatchPressure, DuelChecks.WatchParity })
        {
            string name = nameof(DuelChecks) + "." + check.Method.Name;
            yield return new(name, check, Owner: name);
        }
    }

    // The draw count belongs to the reopened role survey. Listing a different
    // suite must not construct terrain for this one. Every job opens its own duel.
    private static readonly Lazy<Family[]> RoleCases = new(() =>
        FromProbe(NetworkChecks.RoleSurvey, RoleSurveyFamilies()).ToArray());
    private static IEnumerable<Family> RoleSurveyFamilies()
    {
        yield return new("OccupiedWorkshopApproach", NetworkChecks.OccupiedWorkshopApproach);
        yield return new("RotatedRamp", NetworkChecks.RoleSurveyRotatedRamp);
        int count = NetworkChecks.RoleSurveyDrawCount();
        if (count == 0) throw new InvalidDataException("Empty reopened workshop survey.");
        foreach (bool fog in new[] { false, true })
            foreach (int draw in Enumerable.Range(0, count))
                yield return new($"{(fog ? "Fog" : "Open")}.{draw}", () => NetworkChecks.RoleSurveyDraw(draw, fog));
    }

    private static readonly Family[] ExpeditionCases =
        FromProbe(DuelChecks.CoastExpedition, DuelChecks.CoastExpeditionFamilies()).ToArray();

    private static readonly Family[] CoastCases =
        FromProbe(DuelChecks.CoastOpening, DuelChecks.CoastOpeningCases()).ToArray();

    private static readonly Family[] OpposedCases =
        FromProbe(DuelChecks.OpposedCoast, OpposedCoastFamilies()).ToArray();
    private static IEnumerable<Family> OpposedCoastFamilies()
    {
        foreach (int seat in new[] { 0, 1 })
        {
            // Each probe gets the original seat-specific coast and preset.
            void Run(Action<RidgeMap, RidgeConfig, int> test)
            {
                var (map, config) = DuelChecks.OpposedCoastInputs(seat);
                test(map, config, seat);
            }
            if (seat == 1)
                yield return new("SharedBerth", () => DuelChecks.SharedBerth(DuelChecks.OpposedCoastInputs(seat).Map));
            yield return new($"Exchange.{seat}", () => Run(DuelChecks.Exchange));
            yield return new($"ChannelChoice.{seat}", () => Run(DuelChecks.ChannelChoice));
            yield return new($"PortRecovery.{seat}", () => Run(DuelChecks.PortRecovery));
            yield return new($"CoverCargo.{seat}", () => Run(DuelChecks.CoverCargo));
            foreach (var hull in new[] { Hull.Ferry, Hull.Worker, Hull.Heavy })
                yield return new($"Landing.{seat}.{hull}", () => Run((map, cfg, owner) =>
                    DuelChecks.ContestedLanding(map, cfg, owner, hull)));
        }
    }

    // Retain every map and every draw. A slow catchment may retry without
    // repeating the other maps. The joined result checks the corpus witnesses.
    private static readonly Lazy<Family[]> ReachCases = new(() =>
        FromProbe(DuelChecks.ReachChecks, ReachPartitions()).ToArray());

    private static IEnumerable<Family> ReachPartitions()
    {
        foreach (var item in ProbeFamilies(DuelChecks.ReachProbes(), originalTitle: true))
        {
            if (item.Test == DuelChecks.SurveyAccess)
            {
                foreach (int seed in DuelChecks.SurveyAccessSeeds)
                    yield return Family.Probe(() => DuelChecks.SurveyAccessSeed(seed), $"{item.Name}.{seed}");
            }
            else if (item.Test == DuelChecks.ReachClearance)
            {
                yield return Family.Probe(DuelChecks.ReachApproaches, $"{item.Name}.Approaches");
                foreach (var (seed, compact) in DuelChecks.ReachCharts)
                    yield return Family.Probe(() => DuelChecks.CheckReachMap(seed, compact),
                        $"{item.Name}.{(compact ? "Compact" : "Wide")}.{seed}");
            }
            else yield return item;
        }
    }

    private static IEnumerable<Family> ReachFamilies() => ReachCases.Value;

    private static readonly Family[] FlightContactCases =
        FromProbe(DuelChecks.FlightContacts, DuelChecks.FlightContactFamilies()).ToArray();

    private static readonly Family[] TrailCases =
        FromProbe(DuelChecks.RidgeAdminV2, new[] { Family.Probe(DuelChecks.RidgeAdminV2) })
            .Concat(FromProbe(DuelChecks.TrailChecks, DuelChecks.TrailFamilies())).ToArray();

    // A case keeps its original assertion owner when a suite is partitioned.
    // Resolve it from the actual producing delegate, independently of the label.
    internal static IEnumerable<Family> FromProbe(Action original, IEnumerable<Family> cases)
    {
        string owner = original.Method.DeclaringType!.Name + "." + original.Method.Name;
        foreach (var item in cases)
        {
            if (item.Owner != null) throw new InvalidDataException("Repeated assertion owner.");
            yield return item with { Owner = owner };
        }
    }

    private static readonly Lazy<Family[]> PassageCases =
        new(() => FromProbe(DuelChecks.PassageChecks, DuelChecks.PassageFamilies()).ToArray());

    private static Family[]? ProbePartition(Action probe) =>
        probe == DuelChecks.PassageChecks ? PassageCases.Value : DuelChecks.CompilerPartition(probe);

    private static Family[] Discover(string suite)
    {
        var entry = Resolve(suite);
        var families = (entry.Families ?? throw new InvalidDataException("No families for " + suite))().ToArray();
        ValidateFamilies(suite, families);
        return families;
    }

    private static void ValidateFamilies(string suite, Family[] families)
    {
        if (families.Length == 0 || families.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != families.Length ||
            families.Any(f => f.Name.Length == 0 || f.Name.Length + suite.Length + 1 > 80 ||
                f.Name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or '-'))))
            throw new InvalidDataException("Empty, duplicate or invalid family in " + suite);
        // A suite must dispatch its selected family. Calling the leaf directly
        // runs the test but leaves selection pending until after the expensive run.
        if (families.Any(f => f.Test == Resolve(suite).Test))
            throw new InvalidDataException("Suite bypasses its case dispatcher in " + suite);
        // Check semantic arguments and delegates independently of display
        // names. A renamed case or a new independent test is legitimate.
        if (suite == "DUEL_MANAGED" && (families.Count(f => f.Finish == true) != 1 ||
            families.Count(f => f.Finish == false) != 1))
            throw new InvalidDataException("Both siege outcomes are required exactly once.");
        if (suite == "LAYOUT" && (families.Count(f => f.Test == LayoutChecks.Run) != 1 ||
            families.Count(f => f.Test == FilmChecks.Run) != 1))
            throw new InvalidDataException("LAYOUT requires pointer and caption checks.");
        if (suite == "SCALE" && (families.Count(f => f.Test == Deliveries) != 1 ||
            families.Count(f => f.Test == DuelChecks.ScaleOpenings) != 1 || Resolve("SCALE_OPENING").Test != ScaleOpening))
            throw new InvalidDataException("Expected one shared opening probe.");
        if (suite is "DUEL_MANAGED" or "RETAKE" or "RIDGE_SCENARIOS" or "RIDGE_MANAGED") DuelChecks.ValidateRetakeCoverage(families);
        if (suite == "ACTION_QUERY") DuelChecks.ValidateActionQueryCoverage(families);
        if (suite == "HARVEST_LANES") DuelChecks.ValidateHarvestLaneCoverage(families);
        if (suite == "SHARED_ROUTE") SharedRouteChecks.ValidateCoverage(families);
        if (suite == "RECORDED_PAIR") RecordedPair.Validate(families, RecordedRounds);
        else if (suite == "RIDGE_FOCUS")
        {
            if (families.Length != FocusCases.Length || FocusCases.Any(f => !families.Contains(f)))
                throw new InvalidDataException("Missing or substituted Ridge Focus probe or native recording owner.");
        }
        else if (suite == "FRONTIER")
        {
            var expected = FrontierFamilies().ToArray();
            if (families.Length != expected.Length || expected.Any(f => !families.Contains(f)))
                throw new InvalidDataException("Missing or substituted Frontier host, area or live probe.");
        }
        else if (families.Any(f => f.HostEvidence))
            throw new InvalidDataException("Wrong owner for private host evidence.");
        if (suite == "REACH")
        {
            var expected = ReachFamilies().ToArray();
            if (families.Length != expected.Length || expected.Any(f => !families.Contains(f)))
                throw new InvalidDataException("A reach case lost or exchanged its original probe or investment decision.");
        }
        var required = suite switch
        {
            "ROLE_SURVEY" => RoleCases.Value,
            "COAST_OPENING" => CoastCases,
            "COAST_EXPEDITION" => ExpeditionCases,
            "RIDGE_OPENINGS" => ParameterizedCases(suite).ToArray(),
            "OPPOSED_COAST" => OpposedCases,
            "ACTIVE_ROSTER" => ActiveCases,
            "SCENARIO_LIMITS" => ScenarioLimitFamilies(),
            "FLIGHT_CONTACTS" => FlightContactCases,
            "TRAIL" => TrailCases,
            _ => null
        };
        if (required != null &&
            (families.Length != required.Length || required.Any(f => !families.Contains(f))))
            throw new InvalidDataException("A case in " + suite + " lost or exchanged its original probe.");
        if (suite is "RIDGE_ROLES" or "SCALE_HARVEST")
        {
            if (IndustrialCases.Any(expected => !families.Contains(expected)) ||
                (suite == "SCALE_HARVEST" && families.Length != IndustrialCases.Length))
                throw new InvalidDataException("A collector case lost or exchanged its source, hull or admission.");
        }
        IEnumerable<Action>? probes=suite switch
        {
            "SCENARIOS" => ScenarioProbes(),
            "RIDGE_ROLES" => RoleProbes(),
            "ESTUARY" => LocalEstuaryProbes(),
            "SITING" => SitingProbes(),
            "RIDGE_SCENARIOS" => RidgeScenarioProbes(),
            "RIDGE_MANAGED" => RidgeManagedProbes(),
            _ => null
        };
        if (probes!=null)
        {
            var regular=probes.Where(p=>ProbePartition(p)==null && p!=DuelChecks.RetakeChecks && p!=DuelChecks.StandingChecks && p!=DuelChecks.SiteTrial).ToArray();
            int recovery=suite is "RIDGE_SCENARIOS" or "RIDGE_MANAGED" ? DuelChecks.RetakeFamilies().Count() : 0;
            var branches = ParameterizedCases(suite)
                .Concat(probes.Contains((Action)DuelChecks.SiteTrial) ? SiteCases : Array.Empty<Family>())
                .Concat(probes.Contains((Action)DuelChecks.StandingChecks) ? StandingCases : Array.Empty<Family>())
                .Concat(probes.SelectMany(p=>ProbePartition(p) ?? Array.Empty<Family>())).ToArray();
            if (branches.Any(expected => !families.Contains(expected)))
                throw new InvalidDataException("A case lost or exchanged its seat, source or transition.");
            if (families.Length!=regular.Length+recovery+branches.Length || regular.Any(probe=>families.Count(f=>
                f.Nested && f.Test==probe && f.Name==$"{probe.Method.DeclaringType!.Name}.{probe.Method.Name}" &&
                f.ProbeTitle==(suite=="SCENARIOS" ? null : probe.Method.Name))!=1))
                throw new InvalidDataException("A recorded scenario lost or exchanged its scoped test.");
        }
    }

    // Run at schema admission and on job listings, including when a caller
    // selected the schema suite separately. No game or helper is started.
    private static void CheckFamilyDiscovery(bool inspectRoleBoard = true)
    {
        if (!official) CheckLocalNetworkRefusal();
        static void Reject(string suite, Family[] invalid)
        {
            try { ValidateFamilies(suite, invalid); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("Incomplete discovery accepted for " + suite);
        }
        foreach (string suite in Defaults.Concat(Suites.Where(s => s.LocalFamilies).Select(s => s.Key)).Distinct())
        {
            if (suite == "ROLE_SURVEY" && !inspectRoleBoard) continue;
            var cases = Discover(suite);
            if (suite is "COAST_OPENING" or "COAST_EXPEDITION" or "OPPOSED_COAST" or "ROLE_SURVEY")
            {
                Reject(suite, cases.Skip(1).ToArray());
                Reject(suite, cases.Select(f => f == cases[^1] ? f with { Test = cases[0].Test } : f).ToArray());
                Reject(suite, cases.Select(f => f == cases[0] ? f with { Owner = null } : f).ToArray());
            }
            Reject(suite, cases.Append(cases[0]).ToArray());
            if (suite == "SCENARIO_LIMITS")
            {
                Reject(suite, cases.Skip(1).ToArray());
                Reject(suite, cases.Select((item, index) => item with { Owner = cases[1 - index].Owner }).ToArray());
                Reject(suite, cases.Select((item, index) => item with { Test = cases[1 - index].Test }).ToArray());
            }
            if (suite == "RIDGE_FOCUS")
            {
                foreach (var item in cases)
                {
                    Reject(suite, cases.Where(c => c != item).ToArray());
                    Reject(suite, cases.Select(c => c == item ? c with { HostEvidence = !c.HostEvidence } : c).ToArray());
                    Reject(suite, cases.Select(c => c == item ? c with { Owner = null } : c).ToArray());
                }
                Reject(suite, cases.Select(c => c == cases[1] ? c with { Test = cases[0].Test } : c).ToArray());
                ValidateFamilies(suite, cases.Reverse().ToArray());
            }
            if (suite is "RECORDED_PAIR" or "FRONTIER")
            {
                var round = cases.Single(c => c.HostEvidence);
                var draws = cases.Where(c => !c.HostEvidence).ToArray();
                foreach (var item in cases)
                    Reject(suite, cases.Where(c => c != item).ToArray());
                Reject(suite, cases.Select(c => c == draws[1] ? c with { Test = draws[0].Test } : c).ToArray());
                Reject(suite, cases.Select(c => c == round ? c with { HostEvidence = false } : c).ToArray());
                ValidateFamilies(suite, cases.Reverse().ToArray());
            }
            if (suite == "ROSTER_COAST" || suite == "ROSTER_FFA")
            {
                Reject(suite, new[] { cases.Single() with { Test = Resolve(suite).Test } });
                ValidateFamilies(suite, new[] { cases.Single() with { Name = "Equivalent" } });
            }
            if (suite == "DUEL_MANAGED")
            {
                foreach (bool finish in new[] { false, true })
                    Reject(suite, cases.Where(f => f.Finish != finish).ToArray());
                ValidateFamilies(suite, cases.Select(f => f.Finish == true ? f with { Name = "Renamed" } : f)
                    .Append(new Family("Added", () => { })).ToArray());
            }
            if (suite is "RIDGE_ROLES" or "SCALE_HARVEST")
            {
                var open = cases.Single(c => c.Name == "industrial-west-sifter");
                var blocked = cases.Single(c => c.Name == "industrial-west-blocked-sifter");
                Reject(suite, cases.Where(c => c != open).ToArray());
                Reject(suite, cases.Select(c => c == open ? c with { Test = blocked.Test } : c).ToArray());
            }
            if (suite is "RIDGE_MANAGED" or "SITING")
            {
                var trialCase = SiteCases[0];
                Reject(suite, cases.Where(c => c != trialCase).ToArray());
                Reject(suite, cases.Select(c => c == trialCase ? c with { Test = SiteCases[1].Test } : c).ToArray());
                Reject(suite, cases.Select(c => c == trialCase ? c with { Owner = null } : c).ToArray());
            }
            if (suite is "RIDGE_SCENARIOS" or "RIDGE_MANAGED")
            {
                var assigned = cases.Single(c => c.Name == "DuelChecks.StandingChecks.SurveyedThreatAssigned");
                var reversed = cases.Single(c => c.Name == "DuelChecks.StandingChecks.SurveyedThreatReversed");
                Reject(suite, cases.Where(c => c != assigned).ToArray());
                Reject(suite, cases.Select(c => c == assigned ? c with { Test = reversed.Test } : c).ToArray());
                var first = cases.Single(c => c.Name == "DuelChecks.CheckAllDoctrines.Seat0.Doctrine1");
                var second = cases.Single(c => c.Name == "DuelChecks.CheckAllDoctrines.Seat1.Doctrine2");
                Reject(suite, cases.Where(c => c != second).ToArray());
                Reject(suite, cases.Select(c => c == first ? c with { Test = second.Test } : c).ToArray());
            }
            if (suite == "SCENARIOS")
            {
                var watch = cases.Single(c => c.Name == "DuelChecks.MatchStateChecks.Watch");
                var solo = cases.Single(c => c.Name == "DuelChecks.MatchStateChecks.Solo");
                Reject(suite, cases.Where(c => c != watch).ToArray());
                Reject(suite, cases.Select(c => c == watch ? c with { Test = solo.Test } : c).ToArray());
                var bunks = cases.Single(c => c.Name == "DuelChecks.ActorStateChecks.Bunks");
                var ferry = cases.Single(c => c.Name == "DuelChecks.ActorStateChecks.Ferry");
                Reject(suite, cases.Where(c => c != bunks).ToArray());
                Reject(suite, cases.Select(c => c == bunks ? c with { Test = ferry.Test } : c).ToArray());
            }
            if (suite == "RIDGE_ROLES")
            {
                var near = cases.Single(c => c.Name == "DuelChecks.ScoutOrders.Landing.0");
                var far = cases.Single(c => c.Name == "DuelChecks.ScoutOrders.Landing.1");
                Reject(suite, cases.Where(c => c != near).ToArray());
                Reject(suite, cases.Select(c => c == near ? c with { Test = far.Test } : c).ToArray());
            }
            if (suite == "REACH")
            {
                var far = cases.Single(c => c.Name == "DuelChecks.ReachChecks.LiveOpening.0.FarShore");
                var custodian = cases.Single(c => c.Name == "DuelChecks.ReachChecks.LiveOpening.1.Custodians");
                Reject(suite, cases.Where(c => c != far).ToArray());
                Reject(suite, cases.Select(c => c == far ? c with { Test = custodian.Test } : c).ToArray());
                Reject(suite, cases.Select(c => c == far ? c with { Owner = null } : c).ToArray());
                ValidateFamilies(suite, cases.Reverse().ToArray());
            }
            if (suite is "ACTIVE_ROSTER" or "FLIGHT_CONTACTS" or "TRAIL")
            {
                var (first, second) = suite switch
                {
                    "ACTIVE_ROSTER" => ("HarvestJourney.2", "HarvestJourney.8"),
                    "FLIGHT_CONTACTS" => ("dock-approach.seat-0.normal", "dock-approach.seat-0.canted"),
                    _ => ("DuelChecks.TrailChecks.NorthConvoy.Wide.0", "DuelChecks.TrailChecks.NorthConvoy.Compact.0")
                };
                var original = cases.Single(c => c.Name == first);
                var other = cases.Single(c => c.Name == second);
                Reject(suite, cases.Where(c => c != original).ToArray());
                Reject(suite, cases.Select(c => c == original ? c with { Test = other.Test } : c).ToArray());
                Reject(suite, cases.Select(c => c == original ? c with { Owner = null } : c).ToArray());
                ValidateFamilies(suite, cases.Reverse().ToArray());
            }
            if (suite == "LAYOUT")
            {
                Reject(suite, cases.Where(f => f.Test != LayoutChecks.Run).ToArray());
                Reject(suite, cases.Where(f => f.Test != FilmChecks.Run).ToArray());
            }
            if (suite is "DUEL_MANAGED" or "RETAKE" or "RIDGE_SCENARIOS" or "RIDGE_MANAGED")
            {
                var first = cases.Single(f => f.Name == "RetakeChecks.CONTEST_FIRST");
                var second = cases.Single(f => f.Name == "RetakeChecks.CONTEST_SECOND");
                Reject(suite, cases.Where(f => f != first).ToArray());
                Reject(suite, cases.Append(first with { Name = "Repeated.Retake.Body" }).ToArray());
                Reject(suite, cases.Append(Family.Probe(DuelChecks.RetakeChecks)).ToArray());
                Reject(suite, cases.Select(f => f == second ? f with { Test = first.Test } : f).ToArray());
                Reject(suite, cases.Select(f => f == first ? f with { Nested = false } : f).ToArray());
                Reject(suite, cases.Select(f => f == first ? f with { Test = second.Test } :
                    f == second ? f with { Test = first.Test } : f).ToArray());
                ValidateFamilies(suite, cases.Reverse().ToArray());
                if (suite == "DUEL_MANAGED" && (CanRecordCase(suite, first.Name) != official ||
                    CanRecordCase(suite, "RetakeChecks.UNKNOWN")))
                    throw new InvalidDataException("Wrong admission for a recovery retry.");
            }
            if (suite == "ACTION_QUERY")
            {
                static bool Formation(Family f) => f.Test == DuelChecks.FormationQuery;
                var west = cases.Single(f => DuelChecks.ActionQueryCourierSeat(f.Test) == 0);
                Reject(suite, cases.Where(f => !Formation(f)).ToArray());
                Reject(suite, cases.Append(cases.Single(Formation) with { Name = "Repeated.Body" }).ToArray());
                Reject(suite, cases.Select(f => Formation(f) ? f with { Test = () => { } } : f).ToArray());
                Reject(suite, cases.Select(f => DuelChecks.ActionQueryCourierSeat(f.Test) == 1 ?
                    f with { Test = west.Test } : f).ToArray());
                ValidateFamilies(suite, cases.Reverse().Select((f, i) => f with { Name = $"Equivalent.{i}" })
                    .Append(new Family("Added", () => { })).ToArray());
            }
            if (suite == "RIDGE_ROLES")
            {
                var delivery = cases.Single(c => c.Name == "DuelChecks.Endings.LastDelivery.0");
                var pier = cases.Single(c => c.Name == "DuelChecks.Endings.LastPier.1");
                Reject(suite, cases.Where(c => c != delivery).ToArray());
                Reject(suite, cases.Select(c => c == delivery ? c with { Test = pier.Test } : c).ToArray());
            }
            if (suite == "SHARED_ROUTE") SharedRouteChecks.CheckDiscoveryCoverage(cases);
            if (suite is "SCENARIOS" or "RIDGE_ROLES" or "RIDGE_OPENINGS")
            {
                var arms = ParameterizedCases(suite).ToArray();
                Reject(suite, cases.Where(f => f != arms[0]).ToArray());
                Reject(suite, cases.Select(f => f == arms[0] ? f with { Test = arms[1].Test } : f).ToArray());
            }
            if (suite is "SCENARIOS" or "RIDGE_ROLES" or "RIDGE_OPENINGS" or "RIDGE_SCENARIOS" or "RIDGE_MANAGED" or "ESTUARY")
            {
                Reject(suite,cases.Skip(1).ToArray());
                Reject(suite,cases.Select((f,i)=>i==0 ? f with { Test=cases[1].Test } : f).ToArray());
                Reject(suite,cases.Select((f,i)=>i==0 ? f with { Nested=false } : f).ToArray());
                Reject(suite,cases.Select((f,i)=>i==0 ? f with { ProbeTitle="Substituted" } : f).ToArray());
                ValidateFamilies(suite,cases.Reverse().ToArray());
            }
            if (suite == "HARVEST_LANES")
            {
                var paid = cases.Single(item => item.Name == "PaidSite");
                var west = cases.Single(item => item.Name == "DeliveryMisses.Seat0");
                var split = cases.Single(item => item.Name == "RareCrewSupply.SplitSeams");
                var fourthLot = cases.Single(item => item.Name == "ConstructionSupply.FourthLot");
                Reject(suite, cases.Where(item => item != paid).ToArray());
                Reject(suite, cases.Append(paid with { Name = "Repeated.Depot" }).ToArray());
                Reject(suite, cases.Select(item => item.Name == "DeliveryMisses.Seat1" ? item with { Test = west.Test } : item).ToArray());
                Reject(suite, cases.Select(item => item.Name == "RareCrewSupply.SingleSeam" ? item with { Test = split.Test } : item).ToArray());
                Reject(suite, cases.Select(item => item.Name == "ConstructionSupply.ThirdCrew" ? item with { Test = fourthLot.Test } : item).ToArray());
                Reject(suite, cases.Select(item => item == paid ? item with { Test = () => { } } : item).ToArray());
                ValidateFamilies(suite, cases.Reverse().Select((item, i) => item with { Name = $"Equivalent.{i}" })
                    .Append(new Family("Independent", () => { })).ToArray());
            }
        }
    }

    private static bool OpeningSuite(string key) => key is "SCALE" or "SCALE_OPENING";

    internal static bool CanRecordCase(string suite, string name) =>
        !string.IsNullOrEmpty(name) && (Resolve(suite).LocalFamilies ||
            official && OpeningSuite(suite) && DuelChecks.IsOpeningDeliveryFamily(name) ||
            official && suite == "DUEL_MANAGED" && DuelChecks.RetakeFamilies().Any(f => f.Name == name));

    // A single-use selection is consumed inside the registered suite,
    // preserving Scenario.Run's real delegate, policy and failure bundle.
    private static Job? selected;
    internal static void RepeatCase(string suite, string name, DuelChecks.OpeningDeliveryReplay? replay = null)
    {
        if (!CanRecordCase(suite, name))
            throw new InvalidDataException("No admitted case owner for " + suite);
        var item = replay != null && OpeningSuite(suite) ? DuelChecks.ReplayOpeningDelivery(replay, name)
            : (OpeningSuite(suite) ? DuelChecks.OpeningDeliveryFamilies(name) : Discover(suite))
                .SingleOrDefault(f => f.Name == name)
                ?? throw new InvalidDataException("Unknown case for " + suite);
        RunSelected(new Job(suite, item), recordedControls: true);
    }

    private static void RunSelected(Job job, bool recordedControls = false)
    {
        if (selected != null) throw new InvalidDataException("A family is already pending.");
        selected = job;
        try
        {
            Suite(job.Suite, recordedControls);
            if (selected != null) throw new InvalidDataException("Selected family never ran.");
        }
        finally { selected = null; }
    }

    internal static void RunFamilies(string suite)
    {
        RequireSuitePurpose(suite);
        if (selected is Job job)
        {
            if (suite != job.Suite) throw new InvalidDataException("Wrong family owner.");
            selected = null;
            if (pairedScale && job.Case.Test == DuelChecks.ScaleOpenings)
                Console.WriteLine("OPENINGS shared " + OpeningControls());
            job.Case.Run(suite);
            return;
        }
        // A direct, unpartitioned REACH call has no outer result join. Keep
        // the same per-map checks together for its in-process corpus assertions.
        var cases = suite == "REACH" ? ProbeFamilies(DuelChecks.ReachProbes(), originalTitle: true).ToArray()
                                     : Discover(suite);
        var failures = new List<Exception>();
        foreach (var family in cases)
        {
            try { family.Run(suite); }
            catch (Exception error) when (suite == "SCALE" || Resolve(suite).LocalFamilies)
            {
                Console.Error.WriteLine("FAILED " + family.Name + " " + error);
                failures.Add(error);
            }
        }
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    private static void CheckLocalNetworkRefusal()
    {
        // A sentinel keeps the adverse check inert even if the guard regresses.
        var probe = new Job("NETWORK", new Family("ScopeRefusal", () =>
            throw new InvalidDataException("A local call reached the official network worker.")));
        var prior = selected;
        selected = probe;
        try
        {
            RunFamilies("NETWORK");
        }
        catch (ArgumentException error) when (error.Message == "NETWORK requires explicit --purpose official." &&
            ReferenceEquals(selected, probe))
        {
            return;
        }
        finally { selected = prior; }
        throw new InvalidDataException("The local network call was not refused before dispatch.");
    }

    // The batch freezes membership once. A worker validates one exact
    // name against the compiled owner before realizing its occupied draw.
    private static Job[] OpeningJobs(string suite, bool paired, string? key)
    {
        if (!OpeningSuite(suite) || paired && suite != "SCALE")
            throw new InvalidDataException("Invalid opening owner.");
        string prefix = suite + ".";
        if (key != null && (!key.StartsWith(prefix, StringComparison.Ordinal) || key.Length <= prefix.Length))
            throw new InvalidDataException("Wrong opening ticket owner.");
        var name = key?[prefix.Length..];
        var jobs = new List<Job>();
        var regular = suite == "SCALE" ? Discover("SCALE") : new[] { Family.Probe(Deliveries) };
        foreach (var item in regular)
        {
            if (item.Test != Deliveries)
            {
                if (name == null || item.Name == name) jobs.Add(new Job(suite, item));
                continue;
            }
            if (paired || name != null && !DuelChecks.IsOpeningDeliveryFamily(name)) continue;
            foreach (var opening in DuelChecks.OpeningDeliveryFamilies(name))
            {
                var job = new Job(suite, opening);
                if (!job.IsDelivery || key != null && job.Key != key)
                    throw new InvalidDataException("Wrong generated opening.");
                jobs.Add(job);
            }
        }
        if (key != null && jobs.Count != 1 || key == null && !paired && !jobs.Any(j => j.IsDelivery))
            throw new InvalidDataException("Missing or ambiguous opening work.");
        ValidateFamilies("SCALE_OPENING", jobs.Select(j => j.Case).ToArray());
        return jobs.ToArray();
    }

    internal static void CheckOpeningPartition()
    {
        static void Must(bool valid, string message)
        {
            if (!valid) throw new InvalidDataException(message);
        }
        static void Refuses(string suite, bool paired, string key)
        {
            try { OpeningJobs(suite, paired, key); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("Unexpected owner for " + key);
        }
        const string alias = "SCALE", owner = "SCALE_OPENING";
        var paired = OpeningJobs(alias, true, null);
        Must(paired.Count(j => j.Case.Test == DuelChecks.ScaleOpenings) == 1 &&
            paired.All(j => !j.Openings), "Paired dispatch included independent deliveries.");
        var t = Stopwatch.StartNew();
        var scoped = OpeningJobs(owner, false, null);
        long elapsed = t.ElapsedMilliseconds;
        var standalone = OpeningJobs(alias, false, null);
        var names = scoped.Select(j => j.Case.Name).ToHashSet(StringComparer.Ordinal);
        Must(scoped.All(j => j.Openings) && names.Count == scoped.Length &&
            names.SetEquals(standalone.Where(j => j.IsDelivery).Select(j => j.Case.Name)) &&
            standalone.Length == paired.Length + scoped.Length &&
            paired.Select(j => j.Key).SequenceEqual(standalone.Where(j => !j.Openings).Select(j => j.Key)),
            "Alias lost, duplicated or substituted original work.");
        foreach (var j in scoped.Concat(standalone))
        {
            var one = OpeningJobs(j.Suite, false, j.Key).Single();
            Must(j.Openings == one.Openings && j.Resource == one.Resource && j.Key == one.Key,
                "A listed case has no exact owner.");
        }
        Refuses(owner, true, scoped[0].Key);
        Refuses(owner, false, paired[0].Key);
        Refuses(alias, true, alias + "." + scoped[0].Case.Name);
        Refuses(alias, false, alias + ".OpeningDeliveries");
        Refuses(owner, false, owner + ".OpeningDeliveries.delivery.68231W.request-00.slot-1");
        Must(!CanRecordCase(owner, scoped[0].Case.Name), "Unauthorised local playback could claim an official case.");
        var freshStage = StageJobs(false);
        var suppliedStage = StageJobs(true);
        Must(freshStage.All(j => !j.Openings) &&
            suppliedStage.Count(j => j.Openings && j.Suite == alias) == 1 &&
            freshStage.Select(j => j.Key).SequenceEqual(suppliedStage.Where(j => !j.Openings).Select(j => j.Key)),
            "Stage must choose fresh opening cases or one matching receipt without changing other obligations.");

        string Ticket(Job j) => ScenarioFiles.Hash(Encoding.UTF8.GetBytes(j.Key));
        var first = scoped[0];
        var sibling = scoped.First(j => j.Key != first.Key && j.OpeningSurvey == first.OpeningSurvey);
        var other = scoped.First(j => j.OpeningSurvey != first.OpeningSurvey);
        string[] Pairs(params Job[] packet) => packet.SelectMany(j => new[] { Ticket(j), j.Key }).ToArray();
        var exact = OpeningBatch(owner, false, Pairs(first, sibling), Ticket);
        Must(exact.Select(j => j.Key).SequenceEqual(new[] { first.Key, sibling.Key }) &&
            exact.All(j => j.OpeningSurvey != null), "Same-survey packet changed its case identities.");
        void RefusesBatch(bool pairedRun, string[] pairs)
        {
            try { OpeningBatch(owner, pairedRun, pairs, Ticket); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("Invalid opening packet was admitted.");
        }
        RefusesBatch(false, Pairs(first, other));
        RefusesBatch(false, Pairs(first, first));
        RefusesBatch(false, Pairs(first, paired[0]));
        RefusesBatch(true, Pairs(first, sibling));
        RefusesBatch(false, Pairs(first, sibling)[..^1]);
        RefusesBatch(false, Pairs(scoped.Where(j => j.OpeningSurvey == first.OpeningSurvey)
            .Take(OpeningBatchLimit+1).ToArray()));
        var swapped = Pairs(first, sibling);
        (swapped[0], swapped[2]) = (swapped[2], swapped[0]);
        RefusesBatch(false, swapped);
        Console.WriteLine($"PASS discovery and packet refusal. Witnesses {names.Count}, pairs {paired.Length}, catalogue {elapsed} ms");
        DuelChecks.CheckOpeningReplay();

        foreach (var job in scoped)
            Scenario.ObserveDirectOutcome("CHECK_PARTITION", "opening-census/ticket/" + job.Case.Name,
                new { Selector = job.Key, Board = job.OpeningSurvey });

        static void Survey(int seed, bool compact, string? profile)
        {
            var map = RidgeMap.Generate(seed, compact);
            string board = seed.ToString(System.Globalization.CultureInfo.InvariantCulture) + (compact ? "C" : "W");
            Scenario.ObserveDirectOutcome("CHECK_PARTITION", "opening-census/survey/" + board,
                new { Board = board, Seed = seed, Compact = compact, Draws = map.PairedDrawCount,
                    Homes = map.Homelands.ToArray(), Survey = map.SurveyStamp.ToString("X16"),
                    Scale = map.Scale.PhysicalRevision, Capacity = map.Scale.Profile.Identity,
                    Rules = RidgeConfig.Standard.Digest, Profile = profile });
        }

        foreach (var job in paired.Where(job => job.Case.Name.StartsWith("OpeningProfile.", StringComparison.Ordinal)))
        {
            var columns = job.Case.Name.Split('.');
            Must(columns.Length == 3 && columns[2] is ("compact" or "wide"), "Invalid compiled opening profile.");
            int seed = int.Parse(columns[1], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture);
            Survey(seed, columns[2] == "compact", job.Key);
        }
        // Standard scout membership depends only on the public ordered homes.
        Survey(613, compact: true, profile: null);
        Survey(613, compact: false, profile: null);
        Scenario.ObserveDirectOutcome("CHECK_PARTITION", "opening-census/standard",
            new { Seeds = DuelChecks.StandardSurveyCount });
        Scenario.ObserveDirectOutcome("CHECK_PARTITION", "opening-census/standard-first-returns",
            DuelChecks.StandardFoundingCensus());
    }
    private const int OpeningBatchLimit = 8;

    // Openings in one small packet amortize only the immutable public
    // survey. Verify all exact tickets before running the first case.
    private static Job[] OpeningBatch(string suite, bool paired, string[] pairs, Func<Job,string> ticket)
    {
        if (paired || pairs.Length % 2 != 0 || pairs.Length < 4 || pairs.Length > 2 * OpeningBatchLimit)
            throw new InvalidDataException("Expected two to eight independent unpaired opening tickets.");

        var jobs = new Job[pairs.Length / 2];
        var names = new HashSet<string>(StringComparer.Ordinal);
        string? survey = null;
        for (int i = 0; i < jobs.Length; i++)
        {
            var job = OpeningJobs(suite, false, pairs[2*i+1]).Single();
            if (job.OpeningSurvey == null || survey != null && job.OpeningSurvey != survey ||
                !names.Add(job.Key) || pairs[2*i] != ticket(job))
                throw new InvalidDataException("Changed, mixed or duplicate opening work.");
            survey = job.OpeningSurvey;
            jobs[i] = job;
        }
        if (jobs.Any(job => !DuelChecks.OpeningCaseExists(job.Case.Name)))
            throw new InvalidDataException("Opening packet contains an absent production draw.");
        return jobs;
    }

    private static void RunOpeningBatch(Job[] jobs, Func<Job,string> ticket, Action verifyControls)
    {
        const string variable = "CROSSING_RECORD_DIR";
        string? caseRoot = Environment.GetEnvironmentVariable(Scenario.CaseRecordingDirectory);
        string? root = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) || !Directory.Exists(root))
            throw new InvalidDataException("Expected an empty private opening recording directory.");
        ScenarioFiles.DirectoryFor(root);
        if (Directory.EnumerateFileSystemEntries(root).Any())
            throw new InvalidDataException("Opening recording directory is already in use.");

        for (int i = 0; i < jobs.Length; i++)
        {
            var job = jobs[i];
            string line = job.Key + " " + ticket(job);
            string folder = ScenarioFiles.DirectoryFor(Path.Combine(root,
                i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Environment.SetEnvironmentVariable(variable, folder);
            if (caseRoot == root)
                Environment.SetEnvironmentVariable(Scenario.CaseRecordingDirectory, folder);
            try
            {
                Console.WriteLine("STAGE started " + line);
                RunSelected(job);
                verifyControls();
                Console.WriteLine("STAGE verified " + line);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                Console.WriteLine("STAGE failed " + line);
                Environment.ExitCode = 1;
                return;
            }
            finally
            {
                Environment.SetEnvironmentVariable(variable, root);
                Environment.SetEnvironmentVariable(Scenario.CaseRecordingDirectory, caseRoot);
            }
        }
    }

    private static void Dispatch(string[] args)
    {
        bool stage = args[0] == "--stage-defaults";
        bool stageReuse = stage && args.Length >= 2 && args[1] == "--reuse-openings";
        if (!stage && (args.Length < 2 || !(official
            ? ShardedSuites.Split(' ').Contains(args[1]) : Resolve(args[1]).LocalFamilies)))
            throw new ArgumentException("Select a supported suite.");
        pairedScale = !stage && args.Length >= 3 && args[1] == "SCALE" && args[2] == "--paired";
        int index = stage ? (stageReuse ? 2 : 1) : pairedScale ? 3 : 2;
        bool listing = args.Length == index;
        if (listing) CheckFamilyDiscovery(inspectRoleBoard: !stage && args[1] == "ROLE_SURVEY");
        bool named = !stage && official && OpeningSuite(args[1]);
        int supplied = args.Length - index;
        bool batch = named && supplied > 2;
        if (named && !listing && !batch && supplied != 2)
            throw new InvalidDataException("Missing opening case or ticket.");
        var jobs = batch ? Array.Empty<Job>()
            : named ? OpeningJobs(args[1], pairedScale, listing ? null : args[index + 1])
            : stage ? StageJobs(stageReuse)
            : Discover(args[1]).Select(family => new Job(args[1], family)).ToArray();
        static string Hash(object data) => ScenarioFiles.Hash(Encoding.UTF8.GetBytes(ScenarioFiles.Json(data)));
        string Seal() => Hash(new { stage, stageReuse, official, pairedScale, build = typeof(Checks).Module.ModuleVersionId,
            controls = OpeningControls(), keep = HostRecordings.Keep,
            due = named ? null : jobs.Select(j => new { j.Key, j.Resource, j.Openings, j.Case.Owner, j.Case.HostEvidence }) });
        string seal = Seal();
        string Ticket(Job item) => Hash(new { seal, item.Key, item.Resource, item.Openings, item.Case.Owner });
        void VerifyControls()
        {
            if (Seal() != seal) throw new InvalidDataException("Controls changed during checks.");
        }
        if (batch)
        {
            var packet = OpeningBatch(args[1], pairedScale, args[index..], Ticket);
            RunOpeningBatch(packet, Ticket, VerifyControls);
            return;
        }
        if (args.Length == index)
        {
            Console.Write(ScenarioFiles.Json(jobs.Select(j => new { key = j.Key, suite = j.Suite, owner = j.Case.Owner,
                resource = j.Resource, openings = j.Openings, survey = j.OpeningSurvey, timing = true,
                hostEvidence = j.Case.HostEvidence, ticket = Ticket(j) })));
            return;
        }
        var job = jobs.SingleOrDefault(j => Ticket(j) == args[index]);
        bool reuse = stageReuse && job?.Openings == true;
        if (job == null || !(named || args.Length == index + (reuse ? 2 : 1)))
            throw new InvalidDataException("Unknown check or changed controls.");
        if (reuse)
        {
            if (args[index + 1] != OpeningControls()) throw new InvalidDataException("Changed opening controls.");
            Console.WriteLine("OPENINGS shared " + args[index + 1]);
        }
        else
        {
            try { RunSelected(job); }
            catch (Exception error) when (!official && !stage && (error is InvalidOperationException
                or InvalidDataException || error.GetType() == typeof(Exception)))
            {
                // A failed assertion ends this local process. Only the exact
                // ticket can release its independent siblings for scheduling.
                VerifyControls();
                Console.Error.WriteLine(error);
                Console.Error.WriteLine($"FAILED local case {job.Key} {Ticket(job)}");
                Environment.ExitCode = 1;
                return;
            }
        }
        VerifyControls();
        Console.WriteLine("STAGE verified " + job.Key + " " + Ticket(job));
    }
}
