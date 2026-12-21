#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Crossing
{
    // Reflection belongs to this drift test only. A new field (even in nested
    // collections), enum member, array rank or value type requires an explicit
    // decision about restoration, derived data and simulation compatibility.
    internal static class MatchSchema
    {
        internal static bool Derived(Type owner, string field)
        {
            // Per-instance query epochs and observers have no archived identity.
            if (owner == typeof(Duel) && field is "<Phase>k__BackingField" or "<Operation>k__BackingField" or
                "<Revision>k__BackingField" or "PhaseChanged" or "OrderChanged" or "RouteObserved") return true;
            // A live workload sums new damage only after its opening cut.
            if (owner == typeof(Duel) && field == "<WatchDamage>k__BackingField") return true;
            // Attaching the room during restore sets its host backlink.
            if (owner.DeclaringType == typeof(Duel) && owner.Name == "Unit" && field == "Room") return true;
            // The verified profile is reconstructed on load. Site and works
            // references mirror that same immutable match definition.
            if (owner == typeof(RidgeMap) && field == "<Scale>k__BackingField") return true;
            if ((owner == typeof(RidgeSite) || owner == typeof(CampusReport)) && field == "scale") return true;
            // Target origin and engagement scratch are rebuilt before each
            // query or volley. The selected SIMD processor and its counters
            // belong to this process. A restore uses the current processor.
            if (owner == typeof(Duel)) return field is "stagedSource" or "recordedSeed" or "recording" or "intactEdge" or "siteBuffer" or
                "<CandidateKernel>k__BackingField" or
                "candidates" or "focusOrigins" or "engagements" or "sightings" or "observedIds" or
                "gridPreview" or "civicTeams" or "clinicForecast";
            // restoreCoast remembers an unsaved editor toggle. The board
            // version already encodes the deployed shoreline profile.
            if (owner == typeof(RidgeMap)) return field is "sourceSeed" or "restoreCoast" or "coast" or "bridgeRuns" or
                "woodland" or "woodIndex" or "woodOrder" or "<GroveCount>k__BackingField" or
                "shores" or "convoyWalls" or "valleyCuts" or "terrain" or "footprints" or "walls" or
                "terrainIndex" or "footprintIndex" or "movementIndex" or "lanes";
            // The controller clears and repopulates this list from the seat
            // report before it reads it, including after a cold restore.
            return owner.DeclaringType == typeof(Duel) && owner.Name == "RidgeOpponent" && field == "waitingCarriers";
        }

        private static string Name(Type type)
        {
            if (type.IsArray) return Name(type.GetElementType()!) + "[" + new string(',',type.GetArrayRank()-1) + "]";
            if (type.IsGenericType)
                return type.GetGenericTypeDefinition().FullName + "<" + string.Join(",",type.GetGenericArguments().Select(Name)) + ">";
            return type.FullName!;
        }

        internal static void Check()
        {
            var schema = new SortedDictionary<string,string>(StringComparer.Ordinal);
            var visited = new HashSet<Type>();
            void Visit(Type type)
            {
                if (!visited.Add(type)) return;
                if (type.IsArray) { Visit(type.GetElementType()!); return; }
                if (type.IsGenericType) { foreach (Type part in type.GetGenericArguments()) Visit(part); return; }
                if (type.Assembly != typeof(Duel).Assembly) return;
                if (type.IsEnum)
                {
                    schema.Add(Name(type), Name(Enum.GetUnderlyingType(type)) + ":" +
                        string.Join(",",Enum.GetNames(type).Select(n => n+"="+Enum.Format(type, Enum.Parse(type,n), "D"))));
                    return;
                }
                foreach (var field in type.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic))
                {
                    if (Derived(type,field.Name)) continue;
                    var stored = field.FieldType;
                    // A roster wraps the same ordered List<Unit> contract.
                    // Its ID, seat and travel indexes are local. Any other field
                    // or a change to the row type must still trip drift.
                    if (type == typeof(Duel) && field.Name == "units" && stored.DeclaringType == type && stored.Name == "ActorRoster")
                    {
                        var rows = stored.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)
                            .Where(f => f.Name is not ("byId" or "scanOnly" or "screens" or "arrivals" or "links" or "teams" or "sites" or "grouped")).ToArray();
                        if (rows.Length != 1 || rows[0].Name != "ordered")
                            throw new InvalidOperationException("Review the actor roster persistence contract.");
                        stored = rows[0].FieldType;
                    }
                    // Site lists still encode exactly one ordered RidgeSite array.
                    if (type == typeof(RidgeMap) && stored == typeof(RidgeMap.Rows<RidgeSite>))
                    {
                        var parts = stored.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
                        if (parts.Length != 1 || parts[0].FieldType != typeof(RidgeSite[]) ||
                            !parts[0].IsPrivate || !parts[0].IsInitOnly)
                            throw new InvalidOperationException("Review map site storage and persistence.");
                        stored = parts[0].FieldType;
                    }
                    schema.Add(Name(type)+"."+field.Name, Name(stored));
                    Visit(stored);
                }
            }
            Visit(typeof(Duel));
            Visit(typeof(Directive));
            string fields = string.Join("\n",schema.Select(k => $"{k.Key}:{k.Value}"));
            string actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fields)));
            // V2 state carries local extents, bearings, bridge endpoints,
            // queued commands, labs and the private deployment outcome. Site
            // trigonometry and preset version derive from those inputs. The
            // legacy byte sequence is checked independently in ScaleWire.
            // Ridge retains arena 2 and its reserved zero actor flag. The
            // retired site/owner arrays never contributed bytes on Ridge.
            // Explicit rosters persist participant declarations, permissions,
            // active seats and exact surveyed starts. Restore rebuilds home
            // geometry, site banks, team masks and the support scratch list.
            // Include those derived shapes here to flag contract drift.
            const string expected = "8AFCB91F34B96441157FA36A69656B8FF6926A9B4720FFB7DC3BC921FDAA9A5F";
            if (actual != expected)
                throw new InvalidOperationException($"Match schema {actual} has {schema.Count} entries. Review new fields, compatibility and state coverage.");
            Console.WriteLine($"PASS match schema {schema.Count} entries, state v{Duel.StateFormat}, simulation v{Duel.SimulationVersion}");
        }
    }
}
