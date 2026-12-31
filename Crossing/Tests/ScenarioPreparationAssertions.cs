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
            [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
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
                var active=preparationAssertions.Value;
                var marker=markerCapture.Value;
                if (active == null && (marker == null || marker.Capturing)) return;
                var row=new AssertionObservation(Path.GetFileName(file),member,line,predicate,passed,
                    passed ? null : message);
                active?.Events.Add(row);
                if (marker is { Capturing:false }) marker.Assertions.Add(row);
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

            [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
            private sealed record AssertionRelocation(int Format,string File,string OriginalSource,string OriginalSha256,
                string CurrentSource,string CurrentSha256,int[][] Lines);

            private static (string File,Dictionary<int,int> Lines) ReadRelocation(string path)
            {
                var map=JsonSerializer.Deserialize<AssertionRelocation>(Read(path,1<<20)) ??
                    throw new InvalidDataException("Missing exact source relocation.");
                if (map.Format!=1 || string.IsNullOrWhiteSpace(map.File) || Path.GetFileName(map.File)!=map.File ||
                    !Path.IsPathFullyQualified(map.OriginalSource) || !Path.IsPathFullyQualified(map.CurrentSource) ||
                    Path.GetFileName(map.OriginalSource)!=map.File || Path.GetFileName(map.CurrentSource)!=map.File ||
                    map.Lines==null || map.Lines.Length==0)
                    throw new InvalidDataException("Invalid source relocation identity.");
                byte[] Source(string file,string hash)
                {
                    if ((File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                        throw new InvalidDataException("Linked relocated assertion source.");
                    var bytes=Read(file,1<<20);
                    if (Hash(bytes)!=hash) throw new InvalidDataException("Relocated assertion source changed.");
                    return bytes;
                }
                var before=Text(Source(map.OriginalSource,map.OriginalSha256)).Split('\n');
                var after=Text(Source(map.CurrentSource,map.CurrentSha256)).Split('\n');
                var lines=new Dictionary<int,int>();
                var destinations=new HashSet<int>();
                foreach (var pair in map.Lines)
                {
                    if (pair==null || pair.Length!=2 || pair[0]<=0 || pair[0]>before.Length ||
                        pair[1]<=0 || pair[1]>after.Length || before[pair[0]-1]!=after[pair[1]-1] ||
                        !lines.TryAdd(pair[0],pair[1]) || !destinations.Add(pair[1]))
                        throw new InvalidDataException("Changed or ambiguous exact relocated assertion line.");
                }
                return (map.File,lines);
            }

            internal static void VerifyPreparationAssertions(string id, string originalRecords, string restoredRecords,
                bool allowEmpty = false, string? relocation = null)
            {
                if (!ResolveRecipe(id).AssertionTrace)
                {
                    if (relocation!=null) throw new InvalidDataException("No original assertion trace to relocate.");
                    return;
                }
                byte[] ReadTrace(string root)
                {
                    var directory=new DirectoryInfo(Path.Combine(root,"preparation-assertions"));
                    ScenarioCase.RequireUnlinked(directory);
                    string path=Path.Combine(directory.FullName,id+".json");
                    if ((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                        throw new InvalidDataException("Linked preparation assertion evidence.");
                    return Read(path);
                }
                static AssertionObservation[] Events(byte[] trace,bool allowEmpty)
                {
                    var rows=JsonSerializer.Deserialize<AssertionObservation[]>(trace) ??
                        throw new InvalidDataException("Missing original assertion events.");
                    if (!allowEmpty && rows.Length==0 || rows.Any(row => row==null || string.IsNullOrWhiteSpace(row.File) ||
                        string.IsNullOrWhiteSpace(row.Member) || row.Line<=0 ||
                        row.Passed && row.Failure!=null || !row.Passed && row.Failure==null))
                        throw new InvalidDataException("Invalid actual assertion observation.");
                    return rows;
                }
                var oldTrace=ReadTrace(originalRecords);
                var newTrace=ReadTrace(restoredRecords);
                var rows=Events(oldTrace,allowEmpty);
                if (relocation==null)
                {
                    if (!oldTrace.SequenceEqual(newTrace))
                        throw new InvalidDataException("Changed original assertion sequence, identity or outcome.");
                    return;
                }
                var (file,lines)=ReadRelocation(relocation);
                var restored=Events(newTrace,allowEmpty);
                if (rows.Length!=restored.Length)
                    throw new InvalidDataException("Changed retired assertion count.");
                int moved=0;
                for (int i=0;i<rows.Length;++i)
                {
                    var row=rows[i];
                    int line=row.Line;
                    if (row.File==file)
                    {
                        if (!lines.TryGetValue(line,out line))
                            throw new InvalidDataException("Missing exact compiler assertion relocation.");
                        moved+=line==row.Line ? 0 : 1;
                    }
                    if ((row with { Line=line })!=restored[i])
                        throw new InvalidDataException($"Changed retired assertion identity or result at ordinal {i}.");
                }
                Console.WriteLine($"ASSERTION_RELOCATION {id} exact={rows.Length} relocated={moved}");
            }
        }
    }
}
