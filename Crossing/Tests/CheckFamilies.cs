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
    internal sealed record Family(string Name, Action Test, bool Nested = false, bool? Finish = null)
    {
        internal static Family Probe(Action test, string? name = null) =>
            new(name ?? test.Method.Name, test, true);
        internal static Family Siege(Action<bool> siege, bool finish) =>
            new($"{siege.Method.Name}.{(finish ? "finished" : "unfinished")}", () => siege(finish), Finish: finish);

        internal void Run(string suite)
        {
            var watch = Stopwatch.StartNew();
            bool passed = false;
            try
            {
                if (!Resolve(suite).LocalFamilies || !Scenario.RunCase(suite, Name, Test))
                {
                    if (Nested) Scenario.Probe(Test, Name);
                    else Test();
                }
                passed = true;
            }
            finally
            {
                Console.WriteLine($"FAMILY {suite}.{Name} {(passed ? "passed" : "failed")} elapsed_us={watch.Elapsed.Ticks / 10}");
            }
        }
    }

    private static readonly string[] Defaults = (ShardedSuites + " LAYOUT DRILL").Split(' ');
    private static readonly Action Deliveries = DuelChecks.OpeningDeliveries;
    private sealed record Job(string Suite, Family Case)
    {
        internal string Key => Suite + "." + Case.Name;
        // Prebuilt local simulations keep the whole suite's runtime admission.
        // NeedsHost independently says whether the game server must be present.
        internal string Resource => !official && Resolve(Suite).LocalFamilies ? "native"
            : Case.Test == DrillScenarios.Managed ? "managed" : Resolve(Suite).Execution;
        internal bool Openings => Suite == "SCALE" && Case.Test == Deliveries;
    }

    // The supplemental parser is part of Stage only. Run no production or
    // rendering work here. Direct LAYOUT continues to check the pointer alone.
    private static Family[] Discover(string suite)
    {
        var entry = Resolve(suite);
        var families = suite == "LAYOUT"
            ? new[] { new Family(nameof(LayoutChecks), entry.Test), new Family(nameof(FilmChecks), FilmChecks.Run) }
            : (entry.Families ?? throw new InvalidDataException("No families for " + suite))().ToArray();
        ValidateFamilies(suite, families);
        return families;
    }

    private static void ValidateFamilies(string suite, Family[] families)
    {
        if (families.Length == 0 || families.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != families.Length ||
            families.Any(f => f.Name.Length == 0 || f.Name.Length + suite.Length + 1 > 80 ||
                f.Name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or '-'))))
            throw new InvalidDataException("Empty, duplicate or invalid family in " + suite);
        // Check semantic arguments and delegates independently of display
        // names. A renamed case or a new independent test is legitimate.
        if (suite == "DUEL_MANAGED" && (families.Count(f => f.Finish == true) != 1 ||
            families.Count(f => f.Finish == false) != 1))
            throw new InvalidDataException("Both siege outcomes are required exactly once.");
        if (suite == "LAYOUT" && (families.Count(f => f.Test == LayoutChecks.Run) != 1 ||
            families.Count(f => f.Test == FilmChecks.Run) != 1))
            throw new InvalidDataException("Stage requires layout and its supplemental checks.");
        if (suite == "SCALE" && (families.Count(f => f.Test == Deliveries) != 1 ||
            families.Count(f => f.Test == DuelChecks.ScaleOpenings) != 1 || Resolve("SCALE_OPENING").Test != Deliveries))
            throw new InvalidDataException("Expected one shared opening probe.");
        if (suite == "ACTION_QUERY") DuelChecks.ValidateActionQueryCoverage(families);
    }

    // Run at schema admission and on job listings, including when a caller
    // selected the schema suite separately. No game or helper is started.
    private static void CheckFamilyDiscovery()
    {
        static void Reject(string suite, Family[] invalid)
        {
            try { ValidateFamilies(suite, invalid); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("Incomplete discovery accepted for " + suite);
        }
        foreach (string suite in Defaults.Concat(Suites.Where(s => s.LocalFamilies).Select(s => s.Key)))
        {
            var cases = Discover(suite);
            Reject(suite, cases.Append(cases[0]).ToArray());
            if (suite == "DUEL_MANAGED")
            {
                foreach (bool finish in new[] { false, true })
                    Reject(suite, cases.Where(f => f.Finish != finish).ToArray());
                ValidateFamilies(suite, cases.Select(f => f.Finish == true ? f with { Name = "Renamed" } : f)
                    .Append(new Family("Added", () => { })).ToArray());
            }
            if (suite == "LAYOUT") Reject(suite, cases.Where(f => f.Test != FilmChecks.Run).ToArray());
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
        }
    }

    // A single-use selection is consumed inside the registered suite,
    // preserving Scenario.Run's real delegate, policy and failure bundle.
    private static Job? selected;
    internal static void RepeatCase(string suite, string name)
    {
        if (!Resolve(suite).LocalFamilies)
            throw new InvalidDataException("No local case owner for " + suite);
        var item = Discover(suite).SingleOrDefault(f => f.Name == name)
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
        if (selected is Job job)
        {
            if (suite != job.Suite) throw new InvalidDataException("Wrong family owner.");
            selected = null;
            if (pairedScale && job.Case.Test == DuelChecks.ScaleOpenings)
                Console.WriteLine("OPENINGS shared " + OpeningControls());
            job.Case.Run(suite);
            return;
        }
        var cases = Discover(suite);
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

    private static void Dispatch(string[] args)
    {
        bool stage = args[0] == "--stage-defaults";
        if (!stage && (args.Length < 2 || !(official
            ? ShardedSuites.Split(' ').Contains(args[1]) : Resolve(args[1]).LocalFamilies)))
            throw new ArgumentException("Select a supported suite.");
        string[] suites = stage ? Defaults : new[] { args[1] };
        pairedScale = !stage && args.Length >= 3 && args[1] == "SCALE" && args[2] == "--paired";
        int index = stage ? 1 : pairedScale ? 3 : 2;
        if (args.Length == index) CheckFamilyDiscovery();
        var jobs = suites.SelectMany(s => Discover(s).Select(f => new Job(s, f)))
            .Where(j => !pairedScale || !j.Openings).ToArray();
        static string Hash(object data) => ScenarioFiles.Hash(Encoding.UTF8.GetBytes(ScenarioFiles.Json(data)));
        string Seal() => Hash(new { stage, official, pairedScale, build = typeof(Checks).Module.ModuleVersionId,
            controls = OpeningControls(), keep = HostRecordings.Keep, due = jobs.Select(j => new { j.Key, j.Resource, j.Openings }) });
        string seal = Seal();
        string Ticket(Job item) => Hash(new { seal, item.Key });
        if (args.Length == index)
        {
            Console.Write(ScenarioFiles.Json(jobs.Select(j => new { key = j.Key, suite = j.Suite,
                resource = j.Resource, openings = j.Openings, ticket = Ticket(j) })));
            return;
        }
        var job = jobs.SingleOrDefault(j => Ticket(j) == args[index]);
        bool reuse = args.Length == index + 2;
        if (job == null || !(args.Length == index + 1 || reuse && stage && job.Openings))
            throw new InvalidDataException("Unknown check or changed controls.");
        if (reuse)
        {
            if (args[index + 1] != OpeningControls()) throw new InvalidDataException("Changed opening controls.");
            Console.WriteLine("OPENINGS shared " + args[index + 1]);
        }
        else if (job.Suite == "LAYOUT")
        {
            if (job.Case.Test == Resolve(job.Suite).Test) Suite(job.Suite);
            else job.Case.Run(job.Suite);
        }
        else RunSelected(job);
        if (Seal() != seal) throw new InvalidDataException("Controls changed during checks.");
        Console.WriteLine("STAGE verified " + job.Key + " " + Ticket(job));
    }
}
