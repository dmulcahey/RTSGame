#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Crossing
{
    public sealed partial class Duel
    {
        // A write/read round trip could hide a changed FIFO grammar. Check
        // presence, length and each fixed-size directive independently.
        internal static void CheckActorOrderCodec()
        {
            var source=new Unit(1,0,Hull.Scout,0,0,Side.FarShore);
            var target=new Unit(1,0,Hull.Scout,0,0,Side.FarShore);
            Directive Leg(int index) => new Directive(Maneuver.March,source.Id,RidgeLayout.OriginX,0,
                index,OrderFlags.Append|OrderFlags.Cautious);
            byte[] Expected(Directive[]? legs)
            {
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                writer.Write(legs!=null);
                if(legs!=null)
                {
                    writer.Write(legs.Length);
                    foreach(var leg in legs) DirectiveCodec.Write(writer,leg);
                }
                return bytes.ToArray();
            }
            void Decode(byte[] bytes)
            {
                var row=target.ArchiveReport();
                using var input=new BinaryReader(new MemoryStream(bytes));
                Unit.PendingOrders.Transfer(new MatchStream(input),target,ref row);
                if(input.BaseStream.Position!=bytes.Length) throw new InvalidDataException("Unread actor orders.");
                target.RestoreReport(row);
            }
            void Check(Directive[]? legs)
            {
                var orders=legs==null ? null : new Unit.PendingOrders(source);
                if(legs!=null) foreach(var leg in legs) orders!.Enqueue(leg);
                source.Orders=orders;
                var row=source.ArchiveReport();
                using var bytes=new MemoryStream();
                using(var output=new BinaryWriter(bytes)) Unit.PendingOrders.Transfer(new MatchStream(output),source,ref row);
                var expected=Expected(legs);
                if(!expected.SequenceEqual(bytes.ToArray())) throw new InvalidOperationException("Changed actor order bytes.");
                Decode(expected);
                if(legs==null ? target.Orders!=null : target.Orders==null || !target.Orders.OwnedBy(target) ||
                    !target.Orders.ToArray().SequenceEqual(legs))
                    throw new InvalidOperationException("Lost actor order ownership or sequence.");
            }
            Check(null);
            Check(Array.Empty<Directive>());
            Check(new[]{Leg(0)});
            Check(Enumerable.Range(0,DirectiveCodec.QueueLimit).Select(Leg).ToArray());
            var held=target.Orders!;
            var copy=held.ToArray();
            copy[0]=default;
            if(!held.Peek().Same(Leg(0))) throw new InvalidOperationException("Actor orders leaked mutable storage.");
            foreach(var bytes in new[]{Expected(Enumerable.Repeat(Leg(0),DirectiveCodec.QueueLimit+1).ToArray()),
                Expected(new[]{Leg(0),new Directive(Maneuver.March,target.Id+1,RidgeLayout.OriginX,0,flags:OrderFlags.Append)})})
            {
                try { Decode(bytes); throw new InvalidOperationException("Accepted invalid actor orders."); }
                catch(InvalidDataException) { }
            }
            try { target.Orders=source.Orders; throw new Exception("Foreign pending orders accepted."); }
            catch(InvalidOperationException e) when(e.Message=="Foreign actor orders.") { }
            try { target.RestoreReport(source.ArchiveReport()); throw new Exception("Foreign archive orders accepted."); }
            catch(InvalidOperationException e) when(e.Message=="Foreign actor orders.") { }
            if(target.Orders!=held || held.Count!=DirectiveCodec.QueueLimit || !held.Peek().Same(Leg(0)))
                throw new InvalidOperationException("A rejected replacement changed pending orders.");
            target.Orders=null;
            held.Clear();
            if(held.Count!=0 || target.Orders!=null || source.Orders?.Count!=DirectiveCodec.QueueLimit)
                throw new InvalidOperationException("Detached queue cleanup affected the source.");
        }
    }

    // Reflection belongs to this drift test only. A new field (even in nested
    // collections), enum member, array rank or value type requires an explicit
    // decision about restoration, derived data and simulation compatibility.
    internal static class MatchSchema
    {
        internal static bool Derived(Type owner, string field)
        {
            // Rebuild role, sensor, protection and gathering terms from validated
            // values. Quotes derive from base and future rules. Paid jobs
            // serialize their own captured terms independently of both.
            if (owner == typeof(RidgeConfig) && field is "profiles" or "fieldTerms" or "sensors") return true;
            if (owner == typeof(Duel) && field == "quotes") return true;
            // Per-instance query epochs and observers have no archived identity.
            if (owner == typeof(Duel) && field is "<Phase>k__BackingField" or "<Operation>k__BackingField" or
                "<Revision>k__BackingField" or "PhaseChanged" or "OrderChanged" or "RouteObserved") return true;
            // A live workload sums new damage only after its opening cut.
            if (owner == typeof(Duel) && field is "<WatchDamage>k__BackingField" or "watchActivity") return true;
            // Attaching the room during restore sets its host backlink.
            if (owner.DeclaringType == typeof(Duel) && owner.Name == "Unit" &&
                field is "Room" or "last" or "retired" or "columns" or "parked" or "<Key>k__BackingField" or "<Row>k__BackingField") return true;
            // The verified profile is reconstructed on load. Site and works
            // references mirror that same immutable match definition.
            if (owner == typeof(RidgeMap) && field == "<Scale>k__BackingField") return true;
            if ((owner == typeof(RidgeSite) || owner == typeof(CampusReport)) && field == "scale") return true;
            // Per-phase selections, work counters, query stamps and borrowed
            // movement storage are reconstructed on the next consumer cut.
            if (owner==typeof(Duel) && field is "dueWork" or "controllerScratch" or "routeStorage" or "WorkVisits" or "StandingVisits" or "FarVisits" or
                "TerrainVisits" or "SpanVisits" or "BoardingVisits" or
                "dependencies" or "idleObstacles" or "repairCells" or "ammunitionCells" or "serviceCandidates" or
                "ReportConstructions" or "RuleRowsVisited" or "pendingThreat" or "threatRules" or "threatRadius" or "threatCandidates") return true;
            // Only the checks assembly implements these observation hooks.
            // They count live target lookups and rounded collision tests.
            if (owner == typeof(Duel) && field is "reusedRanks" or "resolvedRanks" or "RoundedExecuted" or "RoundedSkipped")
            {
                var kind = field is "reusedRanks" or "resolvedRanks" ? typeof(int) : typeof(long);
                return owner.GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.FieldType == kind;
            }
            // Cold attack counts only select when to build the observer index.
            // Both searches validate current sight and a restore starts cold.
            if (owner == typeof(Duel) && field is "attackTick" or "coldAttacks") return true;
            // Movement proposals, pursuit rays and target scratch are rebuilt before each
            // query or volley. The selected SIMD processor and its counters
            // belong to this process. A restore uses the current processor.
            if (owner == typeof(Duel)) return field is "stagedSource" or "recordedSeed" or "recording" or "intactEdge" or "siteBuffer" or
                "<CandidateKernel>k__BackingField" or
                "flightContacts" or "candidates" or "focusOrigins" or "travelOrigins" or "marchBatch" or "focusLines" or "impacts" or "engagements" or "sightings" or "observedIds" or
                "gridPreview" or "civicTeams" or "clinicForecast";
            // restoreCoast remembers an unsaved editor toggle. The board
            // version already encodes the deployed shoreline profile.
            // Public pads, deposits and pickup rows derive from that plan
            // and the installed scale. Stock and claims stay with the match.
            // The public profile selects all height samples and shore cuts.
            // TravelCuts aliases Coast on a relief survey. Both are rebuilt
            // before the first restored movement or sight query.
            if (owner == typeof(RidgeMap)) return field is "pads" or "resources" or
                "sourceSeed" or "restoreCoast" or "coast" or "bridgeRuns" or
                "reliefSurface" or "TravelCuts" or "river" or
                "woodland" or "woodShapes" or "woodIndex" or "woodOrder" or "<GroveCount>k__BackingField" or
                "shores" or "convoyWalls" or "valleyCuts" or "terrain" or "footprints" or "walls" or
                "ground" or "terrainIndex" or "footprintIndex" or "movementIndex" or "lanes";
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

        // Unit.Route owns the plan. Its actor backlink is reconstructed
        // during decoding. Only the ordered points cross the archive.
        private static Type CheckedRoute(Type unit,Type route,PropertyInfo? path)
        {
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            var stack=typeof(Stack<(int X,int Y)>);
            var owner=route.GetField("actor",fields);
            var goal=route.GetField("goal",fields);
            var turns=route.GetField("turns",fields);
            var count=route.GetField("count",fields);
            var pair=typeof((int,int));
            if(route.DeclaringType!=unit || route.Name!="Route" || !route.IsSealed ||
                path==null || !path.CanRead || path.CanWrite || path.PropertyType!=route ||
                route.GetFields(fields).Length!=4 ||
                owner==null || !owner.IsPrivate || !owner.IsInitOnly || owner.FieldType!=unit ||
                goal==null || !goal.IsPrivate || goal.FieldType!=pair ||
                turns==null || !turns.IsPrivate || turns.FieldType!=pair.MakeArrayType() ||
                count==null || !count.IsPrivate || count.FieldType!=typeof(int) ||
                route.GetMethods(fields|BindingFlags.Static).Any(m=>m.ReturnType==stack ||
                    m.ReturnType==typeof(Span<(int,int)>) || m.ReturnType==pair.MakeArrayType() && m.Name!="ToArray"))
                throw new InvalidOperationException("Review actor route ownership and persistence.");
            // CheckActorPathCodec compares the logical stack grammar byte for byte.
            return stack;
        }

        // The logical queue still crosses the archive in FIFO order.
        // Neither its reconstructed owner nor the publication token does.
        private static Type CheckedOrders(Type unit,Type queue,PropertyInfo? orders)
        {
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            var stored=typeof(Queue<Directive>);
            var owner=queue.GetField("actor",fields);
            var items=queue.GetField("items",fields);
            var key=queue.GetField("sequence",fields);
            if(queue.DeclaringType!=unit || queue.Name!="PendingOrders" || !queue.IsSealed ||
                orders==null || !orders.CanRead || !orders.CanWrite || orders.PropertyType!=queue ||
                queue.GetFields(fields).Length!=3 ||
                owner==null || !owner.IsPrivate || !owner.IsInitOnly || owner.FieldType!=unit ||
                items==null || !items.IsPrivate || !items.IsInitOnly || items.FieldType!=stored ||
                key==null || !key.IsPrivate || key.FieldType!=typeof(Contact.InspectionRows<Directive>.Sequence) ||
                key.FieldType.GetFields(fields).Length!=0 ||
                queue.GetMethods(fields|BindingFlags.Static).Any(m=>m.ReturnType==stored ||
                    m.ReturnType==typeof(Span<Directive>) || m.ReturnType==typeof(Directive[]) && m.Name!="ToArray"))
                throw new InvalidOperationException("Review actor order ownership and persistence.");
            return stored;
        }

        internal static void Check()
        {
            int entries=Verify();
            DuelChecks.CapacityBudgets();
            Console.WriteLine($"PASS match schema {entries} entries, paired state v{Duel.StateFormat}, combat v{(int)RidgeCombatRules.Original}/v{(int)RidgeCombatRules.District}/v{(int)RidgeCombatRules.Transit}/v{(int)RidgeCombatRules.Braced}/v{(int)RidgeCombatRules.Grounded}");
        }

        // Excluding the outer cache must not silently exempt a new
        // decision-bearing member from persistence review.
        private static void CheckSurveyStorage()
        {
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            var map=typeof(RidgeMap);
            var relief=map.GetField("reliefSurface",fields)?.FieldType;
            var travel=map.GetField("TravelCuts",fields);
            if (travel?.FieldType!=typeof(RidgeCoast) || !travel.IsInitOnly ||
                relief==null || relief!=typeof(RidgeMap.ReliefGrid) || !relief.IsSealed ||
                relief.GetFields(fields).Length!=7 ||
                relief.GetFields(fields).Any(f=>!f.IsInitOnly ||
                    (f.Name=="samples" ? f.FieldType!=typeof(short[]) :
                    f.FieldType!=typeof(int) || f.Name is not ("Left" or "Top" or "Right" or "Bottom" or "Maximum" or "columns"))))
                throw new InvalidOperationException("Review derived relief storage and match persistence.");
            // Both banks are interpolated from the public survey alone.
            // A changed edge or a mutable contact must be reviewed before
            // it can be excluded from persisted state and fingerprints.
            var bank=map.GetField("river",fields);
            var edge=typeof(RidgeMap.RiverEdge).GetFields(fields);
            if (bank?.FieldType!=typeof(RidgeMap.RiverEdge[]) || edge.Length!=4 ||
                edge.Any(f=>!f.IsInitOnly || f.FieldType!=typeof(float) ||
                    f.Name is not ("Dry" or "Toe" or "Wet" or "Blend")))
                throw new InvalidOperationException("Review derived river storage and match persistence.");
            var pads=map.GetField("pads",fields);
            var rows=map.GetField("resources",fields);
            var cache=rows?.FieldType;
            if(pads?.FieldType!=typeof((int,int)[]) || !pads.IsInitOnly ||
                cache==null || !rows!.IsInitOnly || !cache.IsSealed || cache.DeclaringType!=map ||
                cache.GetFields(fields).Length!=3 ||
                cache.GetField("Sites",fields)?.FieldType!=typeof((int,int,int,int)[]) ||
                cache.GetField("Dry",fields)?.FieldType!=typeof(int) ||
                cache.GetField("Pickups",fields)?.FieldType!=typeof((int,int)[]))
                throw new InvalidOperationException("Review derived survey storage and match persistence.");
        }

        // The flight codec stores the ledger prefix and frozen launch data.
        // Path length and step count are reconstructed from the clipped ray
        // and speed. Any new field needs its own persistence decision.
        private static void CheckFlightStorage(FieldInfo field)
        {
            const BindingFlags nested=BindingFlags.NonPublic;
            const BindingFlags local=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            static void Fields(Type type,params (Type Kind,string Names)[] groups)
            {
                var actual=type.GetFields(local).ToDictionary(f=>f.Name,f=>f.FieldType);
                foreach(var group in groups)
                    foreach(string name in group.Names.Split(','))
                        if(!actual.Remove(name,out var value) || value!=group.Kind)
                            throw new InvalidOperationException($"Review archived field {type.Name}.{name}.");
                if(actual.Count!=0)
                    throw new InvalidOperationException($"Unmapped {type.Name} fields: {string.Join(",",actual.Keys)}.");
            }
            var ledger=field.FieldType;
            var round=typeof(Duel).GetNestedType("GuardRound",nested);
            var links=typeof(Duel).GetNestedType("FlightLinks",nested);
            if(!field.IsPrivate || ledger.DeclaringType!=typeof(Duel) || ledger.Name!="FlightLedger" ||
                !ledger.IsSealed || round==null || !round.IsValueType || links==null || !links.IsValueType)
                throw new InvalidOperationException("Review persistent flight storage.");
            Fields(ledger,(round.MakeArrayType(),"rounds"),(typeof(int),"count"));
            Fields(round,(typeof(int),"Tick,Source,Seat,Fringe,StationX,StationY,Reach,FaceX,FaceY,AimX,AimY,AimZ"),
                (typeof(RidgeFlightPath),"Path"),(typeof(RidgeLaunchContext),"Launch"),(links,"Links"));
            Fields(links,(typeof(long),"All,A,B,C,D,E,F,G,H"));
            Fields(typeof(RidgeFlightPath),(typeof(RidgeFlightSweep.Segment),"Ray"),
                (typeof(int),"speed,Steps"),(typeof(double),"scaledLength"));
            Fields(typeof(RidgeFlightSweep.Segment),(typeof(int),"X,Y,Z,TX,TY,TZ"));
            Fields(typeof(RidgeLaunchContext),(typeof(Hull),"Attacker"),(typeof(RidgeCombatRules),"Rules"),
                (typeof(int),"Damage,special,structure"));
        }

        internal static int Verify()
        {
            CheckSurveyStorage();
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
                // Live columns and detached storage encode the same logical
                // actor. Verify both sets, element types and the actual row
                // accessors before crediting the original serialized fields.
                if(type.DeclaringType==typeof(Duel) && type.Name=="Unit")
                {
                    const BindingFlags local=BindingFlags.Instance|BindingFlags.NonPublic;
                    var hot=typeof(Duel).GetNestedType("ActorColumns",BindingFlags.NonPublic)!;
                    var parked=typeof(Duel).GetNestedType("ValuesRow",BindingFlags.NonPublic)!;
                    var fields=parked.GetFields(local);
                    var storage=hot.GetNestedType("Storage",BindingFlags.NonPublic)!;
                    // Membership, dirty words and both directions of the packed
                    // permutation are rebuilt from the archived roster order.
                    var words=new[]{"Knowledge","Report","OwnerWrites","Building","Escort","Intent"};
                    var maps=new[]{"Order","Rank"};
                    var column=hot.GetNestedType("Column`1",BindingFlags.NonPublic)!;
                    foreach(var name in words)
                        if(storage.GetField(name,local)?.FieldType!=column.MakeGenericType(typeof(uint)))
                            throw new InvalidOperationException($"Missing resident {name} words.");
                    foreach(var name in maps)
                        if(storage.GetField(name,local) is not { IsInitOnly:true } map ||
                            map.FieldType!=column.MakeGenericType(typeof(int)))
                            throw new InvalidOperationException($"Invalid derived actor map {name}.");
                    void CheckColumn(string name)
                    {
                        if(name!="owned" && !words.Contains(name) && !maps.Contains(name) &&
                            !fields.Any(f=>f.Name==name))
                            throw new InvalidOperationException($"Unmapped live actor column {name}.");
                    }
                    foreach(var array in storage.GetFields(local|BindingFlags.Public)) CheckColumn(array.Name);
                    // A similar name must still require a persistence decision.
                    try { CheckColumn("PreviousRank"); throw new Exception("Unknown actor column accepted."); }
                    catch(InvalidOperationException e) when(e.Message=="Unmapped live actor column PreviousRank.") { }
                    foreach(var field in fields)
                    {
                        var property=type.GetProperty(field.Name,local);
                        if(storage.GetField(field.Name,local)?.FieldType!=column.MakeGenericType(field.FieldType) ||
                           hot.GetProperty(field.Name,local)?.PropertyType!=typeof(ReadOnlySpan<>).MakeGenericType(field.FieldType) ||
                           property==null || property.PropertyType!=field.FieldType || !property.CanWrite)
                            throw new InvalidOperationException("Actor column disagrees with archive: "+field.Name);
                        schema.Add(Name(type)+"."+field.Name,Name(field.FieldType));
                        Visit(field.FieldType);
                    }
                }
                foreach (var field in type.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic))
                {
                    if (Derived(type,field.Name)) continue;
                    var stored = field.FieldType;
                    // Cold values are still serialized individually alongside
                    // the hot row. A wrapper cannot hide a changed field type.
                    if(type.DeclaringType==typeof(Duel) && type.Name=="Unit")
                    {
                        const BindingFlags local=BindingFlags.Instance|BindingFlags.NonPublic;
                        if(field.Name=="report" && stored.Name=="ReportValues" && stored.DeclaringType==type)
                        {
                            foreach(var part in stored.GetFields(local|BindingFlags.Public))
                            {
                                var property=type.GetProperty(part.Name,local);
                                var logical=part.FieldType;
                                if(part.Name=="Path") logical=CheckedRoute(type,logical,property);
                                else if(part.Name=="Orders") logical=CheckedOrders(type,logical,property);
                                else if(property==null || property.PropertyType!=logical || !property.CanWrite)
                                    throw new InvalidOperationException("Cold actor property mismatch: "+part.Name);
                                if(Derived(type,part.Name)) continue;
                                schema.Add(Name(type)+"."+part.Name,Name(logical));
                                Visit(logical);
                            }
                            continue;
                        }
                        if(field.Name=="training" && field.IsInitOnly)
                        {
                            schema.Add(Name(type)+".Training",Name(stored));
                            Visit(stored);
                            continue;
                        }
                    }
                    // FlightState writes the live prefix in launch order.
                    // Backing array capacity must never enter a fingerprint.
                    if(type==typeof(Duel) && field.Name=="flights")
                    {
                        CheckFlightStorage(field);
                        schema.Add(Name(type)+"."+field.Name,Name(stored));
                        continue;
                    }
                    // Only the logical queue goes into the checkpoint.
                    if(type==typeof(Duel) && field.Name is "recentShots" or "audience")
                    {
                        var ring=typeof(BattleHistory);
                        const BindingFlags local=BindingFlags.NonPublic|BindingFlags.Instance;
                        if(stored!=ring.MakeArrayType() || ring.GetFields(local).Length!=6 ||
                            ring.GetField("rows",local)?.FieldType!=typeof(BattleEvent[][]) ||
                            ring.GetField("frozen",local)?.FieldType!=typeof(BattleEvent[][]) ||
                            ring.GetField("work",local)?.FieldType!=typeof(EventHistoryWork) ||
                            ring.GetField("first",local)?.FieldType!=typeof(int) ||
                            ring.GetField("count",local)?.FieldType!=typeof(int) ||
                            ring.GetField("snapshot",local)?.FieldType!=typeof(ReportRows<BattleEvent>))
                            throw new InvalidOperationException("Review event history persistence.");
                        stored=typeof(Queue<BattleEvent>[]);
                    }
                    // The archive still encodes the ordered List<Unit> contract.
                    // ID, seat, crew and travel indexes are local. Any other field
                    // or a change to the row type must still trip drift.
                    if (type == typeof(Duel) && field.Name == "units" && stored.DeclaringType == type && stored.Name == "ActorRoster")
                    {
                        var rows = stored.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)
                            .Where(f => f.Name is not ("byId" or "scanOnly" or "screens" or "arrivals" or "links" or "teams" or "sites" or "bridgeCrews" or "grouped" or
                                "terrainOrders" or "spanOrders" or "Hot" or "Reservations" or "Services" or "Staging" or "MembershipVersion" or "SignalVersion")).ToArray();
                        var row=stored.GetProperty("Item")?.PropertyType;
                        var active=stored.GetNestedType("ActiveOrders",BindingFlags.NonPublic);
                        var links=type.GetNestedType("LaneReservations",BindingFlags.NonPublic);
                        if(links==null || stored.GetField("Reservations",BindingFlags.Instance|BindingFlags.NonPublic)?.FieldType!=links ||
                            stored.GetField("Services",BindingFlags.Instance|BindingFlags.NonPublic)?.FieldType!=links ||
                            rows.Length!=0 || row==null || row.Name!="Unit" || row.DeclaringType!=type ||
                            active==null || stored.GetField("terrainOrders",BindingFlags.Instance|BindingFlags.NonPublic)?.FieldType!=active ||
                            stored.GetField("spanOrders",BindingFlags.Instance|BindingFlags.NonPublic)?.FieldType!=active ||
                            stored.GetField("bridgeCrews",BindingFlags.Instance|BindingFlags.NonPublic)?.FieldType!=typeof(List<>).MakeGenericType(row) ||
                            stored.GetField("Hot",BindingFlags.Instance|BindingFlags.NonPublic)?.FieldType.Name!="ActorColumns")
                            throw new InvalidOperationException("Review the actor roster persistence contract.");
                        stored=typeof(List<>).MakeGenericType(row);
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
            Duel.CheckActorPathCodec();
            Duel.CheckActorOrderCodec();
            Visit(typeof(Duel));
            Visit(typeof(Directive));
            // Keep the entire historical graph pinned independently. These
            // additions are the reviewed combat delta. The
            // simulation word selects the event payload at each checkpoint.
            int storedCount=schema.Count;
            void Combat(string key,string contract)
            {
                if(!schema.TryGetValue(key,out var actual) || actual!=contract || !schema.Remove(key))
                    throw new InvalidOperationException($"Review combat state contract {key} ({actual}).");
            }
            Combat("Crossing.Duel.<CombatRules>k__BackingField","Crossing.RidgeCombatRules");
            Combat("Crossing.RidgeCombatRules","System.Byte:Original=1,District=2,Transit=3,Braced=4,Grounded=5");
            Combat("Crossing.Duel.<GuardSpeedMmPerSecond>k__BackingField","System.Int32");
            Combat("Crossing.Duel.flights","Crossing.Duel+FlightLedger");
            Combat("Crossing.BattleEvent.Outcome","Crossing.RidgeImpactOutcome");
            Combat("Crossing.RidgeImpactOutcome","System.Byte:None=0,ZeroHull=1,Hull=2,BraceHit=3,BraceRepair=4");
            Combat("Crossing.GuardBrace","System.Byte:None=0,Port=1,Starboard=2,Both=3");
            Combat("Crossing.FieldDetail.DamagedBraces","Crossing.GuardBrace");
            Combat("Crossing.BattleEvent.Brace","Crossing.GuardBrace");
            Combat("Crossing.BattleEvent.Phase","Crossing.RidgeEventPhase");
            Combat("Crossing.RidgeEventPhase","System.Byte:Instant=0,Launch=1,Segment=2,Impact=3,Expire=4");
            Combat("Crossing.BattleEvent.LaunchSerial","System.Int64");
            Combat("Crossing.BattleEvent.Z","System.Int32");
            Combat("Crossing.BattleEvent.TZ","System.Int32");
            Combat("Crossing.BattleEvent.BoreX","System.Int16");
            Combat("Crossing.BattleEvent.BoreY","System.Int16");
            Combat("Crossing.BattleEvent.BoreZ","System.Int16");
            // All in-memory event cursors are Int64. Preserve the exact
            // Original and District logical contract under the pinned digest.
            void Cursor(string key,bool array=false)
            {
                Combat(key,array ? "System.Int64[]" : "System.Int64");
                schema.Add(key,array ? "System.Int32[]" : "System.Int32");
            }
            Cursor("Crossing.BattleEvent.Serial");
            Cursor("Crossing.Duel.shotSerial",true);
            Cursor("Crossing.Duel.retiredEffects",true);
            Cursor("Crossing.Duel.audienceSerial");
            string fields = string.Join("\n",schema.Select(k => $"{k.Key}:{k.Value}"));
            string actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fields)));
            // V2 state carries local extents, bearings, bridge endpoints,
            // queued commands, labs and the private deployment outcome. Site
            // trigonometry and preset version derive from those inputs. The
            // legacy byte sequence is checked independently in ScaleWire.
            // Only brace profiles assign the prior reserved actor byte. The
            // retired site/owner arrays never contributed bytes on Ridge.
            // Explicit rosters persist participant declarations, permissions,
            // active seats and exact surveyed starts. Restore rebuilds home
            // geometry, site banks, team masks and the support scratch list.
            // Include those derived shapes here to flag contract drift.
            const string expected = "8AFCB91F34B96441157FA36A69656B8FF6926A9B4720FFB7DC3BC921FDAA9A5F";
            if (actual != expected)
                throw new InvalidOperationException($"Match schema {actual} has {schema.Count} entries. Review new fields, compatibility and state coverage.");
            return storedCount;
        }
    }
}
