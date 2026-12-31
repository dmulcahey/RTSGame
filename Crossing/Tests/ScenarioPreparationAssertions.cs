#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    internal sealed partial class Scenario
    {
        internal sealed partial class Situation
        {
            // Actual already-evaluated assertions from the original suffix.
            // No operands are repeated and no result can excuse a failed test.
            private sealed record AssertionObservation(string File, string Member, int Line,
                string? Predicate, bool Passed, string? Failure);
            private static readonly AsyncLocal<AssertionTraceScope?> preparationAssertions = new();

            internal static IDisposable? PreparationAssertions(string? id)
            {
                if (id == null || Environment.GetEnvironmentVariable("CROSSING_PREPARATION_ASSERTIONS") != "1")
                    return null;
                if (!OwnsRecordingRoot(Home) || !Known(id))
                    throw new InvalidDataException("Assertion observation requires a case-owned preparation.");
                return new AssertionTraceScope(id);
            }

            internal static void ObservePreparationAssertion(bool passed, string? predicate, string message,
                string file, string member, int line)
            {
                if (preparationAssertions.Value is AssertionTraceScope active)
                    active.Events.Add(new AssertionObservation(Path.GetFileName(file),member,line,predicate,passed,
                        passed ? null : message));
            }

            private sealed class AssertionTraceScope : IDisposable
            {
                private readonly string id;
                private readonly AssertionTraceScope? parent;
                internal readonly List<AssertionObservation> Events = new();
                private bool disposed;
                internal AssertionTraceScope(string id)
                {
                    this.id=id;
                    parent=preparationAssertions.Value;
                    preparationAssertions.Value=this;
                }

                public void Dispose()
                {
                    if (disposed) return;
                    disposed=true;
                    // Never replace the original assertion or exception when
                    // unwinding its suffix. Missing observations fail the
                    // independent qualification gate instead.
                    try
                    {
                        if (preparationAssertions.Value!=this)
                            throw new InvalidDataException("Assertion trace lost its scope.");
                        string folder=DirectoryFor(Path.Combine(Home,"preparation-assertions"));
                        Write(folder,id+".json",Events);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        Console.Error.WriteLine("Could not retain preparation assertions: "+error.Message);
                    }
                    finally { preparationAssertions.Value=parent; }
                }
            }

            internal static void VerifyPreparationAssertions(string id, string originalRecords, string restoredRecords, bool allowEmpty = false)
            {
                if (!ResolveRecipe(id).AssertionTrace) return;
                byte[] ReadTrace(string root)
                {
                    var directory=new DirectoryInfo(Path.Combine(root,"preparation-assertions"));
                    ScenarioCase.RequireUnlinked(directory);
                    string path=Path.Combine(directory.FullName,id+".json");
                    if ((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                        throw new InvalidDataException("Linked preparation assertion evidence.");
                    return Read(path);
                }
                var oldTrace=ReadTrace(originalRecords);
                var newTrace=ReadTrace(restoredRecords);
                var rows=JsonSerializer.Deserialize<AssertionObservation[]>(oldTrace) ??
                    throw new InvalidDataException("Missing original assertion events.");
                if (!allowEmpty && rows.Length==0 || rows.Any(row => row==null || string.IsNullOrWhiteSpace(row.File) ||
                    string.IsNullOrWhiteSpace(row.Member) || row.Line<=0 ||
                    row.Passed && row.Failure!=null || !row.Passed && row.Failure==null) ||
                    !oldTrace.SequenceEqual(newTrace))
                    throw new InvalidDataException("Changed original assertion sequence, identity or outcome.");
            }
        }
    }
}
