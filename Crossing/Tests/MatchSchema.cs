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
            // Signed survey centres use nearest millimetre, ties to even.
            source.X=-1000.5; source.Y=1001.5;
            if(source.MapX!=-1000 || source.MapY!=1002 || source.X!=-1000.5 || source.Y!=1001.5)
                throw new InvalidOperationException("Changed a continuous position or its rounded query.");
            source.X=source.Y=0;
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
            if (owner == typeof(RidgeConfig) && field is "profiles" or "fieldTerms" or "sensors" or "frontierAlloy" or "frontierRare") return true;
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
            if (owner==typeof(Duel) && field is "travelDeposits" or "dueWork" or "controllerScratch" or "routeStorage" or "WorkVisits" or "StandingVisits" or "FarVisits" or
                "TerrainVisits" or "SpanVisits" or "BoardingVisits" or
                "dependencies" or "idleObstacles" or "repairCells" or "ammunitionCells" or "serviceCandidates" or
                "ReportConstructions" or "RuleRowsVisited" or "pendingThreat" or "threatRules" or "threatRadius" or "threatCandidates") return true;
            // Only the checks assembly implements these observation hooks.
            // They observe target lookups and collisions. The passing audit
            // rechecks existing sweeps and cannot change their outcome.
            if (owner == typeof(Duel) && field is "reusedRanks" or "resolvedRanks" or "RoundedExecuted" or "RoundedSkipped" or
                "AuditPassingGround" or "PassingProofs" or "PassingEscapes")
            {
                var kind = field switch
                {
                    "AuditPassingGround" => typeof(bool),
                    "RoundedExecuted" or "RoundedSkipped" => typeof(long),
                    _ => typeof(int)
                };
                return owner.GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.FieldType == kind;
            }
            // Cold attack counts only select when to build the observer index.
            // Both searches validate current sight and a restore starts cold.
            if (owner == typeof(Duel) && field is "attackTick" or "coldAttacks") return true;
            // A save or published view is only legal between completed writes.
            // Interrupted instances are terminal. Neither fence can survive a restore.
            if (owner == typeof(Duel) && field is "writingTurn" or "settlingPlan")
                return owner.GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.FieldType == typeof(bool);
            // The dirty bit exists only within a volley. Completed terrain,
            // visible wreck contacts and their remaining stock are persisted.
            if (owner == typeof(Duel) && field == "wreckChanged") return true;
            // Movement proposals, pursuit rays and target scratch are rebuilt before each
            // query or volley. The selected SIMD processor and its counters
            // belong to this process. A restore uses the current processor.
            if (owner == typeof(Duel)) return field is "stagedSource" or "recordedSeed" or "recording" or "intactEdge" or "siteBuffer" or
                "<CandidateKernel>k__BackingField" or
                "flightContacts" or "candidates" or "focusOrigins" or "travelOrigins" or "marchBatch" or "focusLines" or "impacts" or "movingEngines" or "discharges" or "engagements" or "sightings" or "observedIds" or
                "gridPreview" or "civicTeams" or "clinicForecast";
            // A volley publishes the completed wreck layer. Only the centres
            // are serialized. The tile index is rebuilt from that ordered list.
            if(owner.DeclaringType==typeof(RidgeMap) && owner.Name=="WreckLayer" && field=="Index") return true;
            // Proposals derive from public terrain. The last seat projection
            // is disposable. Realized private rows are counted below.
            if (owner == typeof(RidgeMap)) return field is "pads" or "homeOre" or "homeSites" or "available" or "disclosure" or "fieldSurvey" or
                "sourceSeed" or "coast" or "bridgeRuns" or
                "inlandTravel" or "coastalTravel" or "forestStems" or "trimmed" or "hints" or "surfaces" or "access" or
                "failedPickups" or "pickupCursor" or "failedFaces" or "faceCursor" or
                "reliefSurface" or "river" or "course" or "tributaries" or "tidal" or "tidalSpans" or "cliffs" or
                "spans" or "sections" or "bands" or "publicCount" or
                "woodland" or "woodShapes" or "woodIndex" or "woodOrder" or "succession" or "<GroveCount>k__BackingField" or
                "convoyWalls" or "terrain" or "footprints" or "walls" or
                "ground" or "terrainIndex" or "footprintIndex" or "movementIndex" or "lanes";
            // The controller clears and repopulates this list from the seat
            // report before it reads it, including after a cold restore.
            // Bridge reachability is memoized from a survey and an observed rig pose.
            if(owner.DeclaringType == typeof(Duel) && owner.Name == "RidgeOpponent")
            {
                // Whether reconnaissance has a separate supply scout is
                // recomputed from the current authorized decision's scouts.
                if(field=="separateProspector")
                    return owner.GetField(field,BindingFlags.NonPublic|BindingFlags.Instance)?.FieldType==typeof(bool);
                return field is "waitingCarriers" or "bridgeAccess" or "districts" or
                    "prospector" or "prospectTiles" or "inspections";
            }
            return owner.Name=="Observation" && owner.DeclaringType is { Name:"RidgeOpponent" } ai &&
                ai.DeclaringType==typeof(Duel) && field=="Prospect";
        }

        private static string Name(Type type)
        {
            if (type.IsArray) return Name(type.GetElementType()!) + "[" + new string(',',type.GetArrayRank()-1) + "]";
            if (type.IsGenericType)
                return type.GetGenericTypeDefinition().FullName + "<" + string.Join(",",type.GetGenericArguments().Select(Name)) + ">";
            return type.FullName!;
        }

        private static string EnumMembers(Type type) =>
            string.Join(",",Enum.GetNames(type).Select(n => n+"="+Enum.Format(type, Enum.Parse(type,n), "D")));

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
            Console.WriteLine($"PASS match schema {entries} entries, state v{Duel.StateFormat}, simulation v{Duel.SimulationVersion}");
        }

        // Excluding the outer cache must not silently exempt a new
        // decision-bearing member from persistence review.
        private static void CheckSurveyStorage()
        {
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            var map=typeof(RidgeMap);
            // Physical cuts travel with the map. The occupancy index holds a
            // read-only reference to them. Forecast cuts never replace it.
            var wood=map.GetNestedType("WoodCut",BindingFlags.NonPublic);
            if (wood?.GetField("Layer",fields) is not { IsInitOnly:true } layer ||
                layer.FieldType!=typeof(RidgeMap.CutLayer) || map.GetField("woodCut",fields)?.FieldType!=wood)
                throw new InvalidOperationException("Review woodland forecast ownership and lane persistence.");
            var ai=typeof(Duel).GetNestedType("RidgeOpponent",BindingFlags.NonPublic);
            // Survey and ChooseProspects rebuild these from the current seat
            // before Destination or Lookout. OpponentState.Transfer persists
            // ordered goals, observed ages and retries, never report-local bids.
            foreach(string name in new[]{"districts","prospectTiles","inspections"})
                if(ai?.GetField(name,fields) is not { IsPrivate:true, IsInitOnly:true } searchIndex ||
                    searchIndex.FieldType!=typeof(HashSet<(int,int)>))
                    throw new InvalidOperationException("Review opponent search index "+name);
            var observation=ai?.GetNestedType("Observation",BindingFlags.NonPublic);
            if(ai?.GetField("prospector",fields) is not { IsPrivate:true, IsInitOnly:false } scout ||
                scout.FieldType!=typeof(int) ||
                observation?.GetField("Prospect",fields) is not { IsAssembly:true, IsInitOnly:false } prospect ||
                prospect.FieldType!=typeof(bool))
                throw new InvalidOperationException("Review opponent prospect bids and observation memory.");
            var bridgeMemo=ai?.GetField("bridgeAccess",fields);
            if(bridgeMemo==null || !bridgeMemo.IsPrivate || !bridgeMemo.IsInitOnly ||
                !bridgeMemo.FieldType.IsSealed || !bridgeMemo.FieldType.IsNestedPrivate || bridgeMemo.FieldType.DeclaringType!=ai ||
                bridgeMemo.FieldType.GetFields(fields).Length!=3 ||
                bridgeMemo.FieldType.GetField("terrain",fields)?.FieldType!=typeof(WeakReference<RidgeMap>) ||
                bridgeMemo.FieldType.GetField("origin",fields)?.FieldType!=typeof((Hull,int,int,int,int)) ||
                bridgeMemo.FieldType.GetField("reached",fields) is not { IsInitOnly:true } reached ||
                reached.FieldType!=typeof(Dictionary<(int,int),bool>))
                throw new InvalidOperationException("Review bridge survey reachability and match persistence.");
            // The survey holds only positions derived from the catchment.
            // Deposit amounts come from the host rules. Remaining stock,
            // discoveries and claims belong to the persisted match.
            var survey=map.GetField("fieldSurvey",fields);
            if(survey==null || !survey.IsInitOnly || !survey.FieldType.IsSealed ||
                survey.FieldType.DeclaringType!=map || survey.FieldType.GetFields(fields).Length!=3 ||
                survey.FieldType.GetFields(fields).Any(f=>!f.IsInitOnly || f.FieldType!=typeof((int,int)[]) ||
                    f.Name is not ("Inland" or "Seams" or "Shoals")))
                throw new InvalidOperationException("Review derived mineral fields and match persistence.");
            // Succession caches grass and canopy at public survey nodes.
            // Forest clearing by players stays in the map's ClearedMask.
            var forest=map.GetField("succession",fields)?.FieldType;
            if(forest==null || !forest.IsSealed || forest.DeclaringType!=map || forest.GetFields(fields).Length!=6 ||
                forest.GetFields(fields).Any(f=>!f.IsInitOnly || (f.Name=="cells" ?
                    f.FieldType!=typeof((ushort,ushort)[]) : f.FieldType!=typeof(int) ||
                    f.Name is not ("left" or "top" or "right" or "bottom" or "columns"))))
                throw new InvalidOperationException("Review derived woodland storage and match persistence.");
            var relief=map.GetField("reliefSurface",fields)?.FieldType;
            var coast=map.GetField("coast",fields);
            // The range axis is a private, seed-derived value. A hidden
            // reference or new field would change its persistence review.
            var range=map.GetNestedType("RangeSurvey",BindingFlags.NonPublic);
            if(range==null || !range.IsValueType || !range.IsNestedPrivate ||
                range.GetFields(fields).Length!=24 || range.GetFields(fields).Any(f=>
                    !f.IsPrivate || !f.IsInitOnly || f.FieldType!=typeof(int) ||
                    f.Name is not ("handed" or "entry" or "run" or "turn" or "phase" or "slant" or
                        "span" or "bend" or "reach" or "split" or "divide" or "estuary" or
                        "leeMouth" or "foreMouth" or "leeShelf" or "foreShelf" or "lowPass" or "highPass" or
                        "throat" or "spur" or "amphitheatre" or "cirqueHead" or "hangingHead" or "rockBowl")))
                throw new InvalidOperationException("Review derived range storage and match persistence.");
            // All three measures are derived in millimetres. OutletSections
            // samples the uncut relief. Grading copies both outlet widths and
            // recomputes Maximum from the final heights before publication.
            bool PrivateMeasure(string name) =>
                relief?.GetProperty(name,fields) is { GetMethod:{ IsAssembly:true }, SetMethod:{ IsPrivate:true } } measure &&
                measure.PropertyType==typeof(int);
            if (coast?.FieldType!=typeof(RidgeCoast) ||
                relief==null || relief!=typeof(RidgeMap.ReliefGrid) || !relief.IsSealed ||
                typeof(RidgeMap.Bedrock).GetFields(fields).Length!=4 ||
                typeof(RidgeMap.Bedrock).GetFields(fields).Any(f=>!f.IsInitOnly || f.FieldType!=typeof(float) ||
                    f.Name is not ("East" or "North" or "Along" or "Across")) ||
                // Drowned shelf heights are derived once before the survey is published.
                !PrivateMeasure("Maximum") || !PrivateMeasure("NorthOutletHalf") || !PrivateMeasure("SouthOutletHalf") ||
                relief.GetFields(fields).Length!=14 ||
                relief.GetFields(fields).Any(f=>f.Name is "<Maximum>k__BackingField" or
                    "<NorthOutletHalf>k__BackingField" or "<SouthOutletHalf>k__BackingField" ?
                    !f.IsPrivate || f.FieldType!=typeof(int) :
                    f.Name=="south" ? f.FieldType!=typeof(int[]) :
                    !f.IsInitOnly || (f.Name switch {
                        "samples" => f.FieldType!=typeof(int[]),
                        "Rock" => f.FieldType!=typeof(RidgeMap.Bedrock),
                        "range" => !f.IsPrivate || f.FieldType!=range,
                        "Headland" => f.FieldType!=typeof(Func<int,int,int>),
                        "Left" or "Top" or "Right" or "Bottom" or "columns" or "drainageY" => f.FieldType!=typeof(int),
                        _ => true
                    })))
                throw new InvalidOperationException("Review derived relief storage and match persistence.");
            // Only static heights and root geometry are shared across seats.
            // A layout's pruning lookup comes from its own immutable site rows.
            var travel=map.GetField("inlandTravel",fields)?.FieldType;
            var stems=map.GetField("forestStems",fields)?.FieldType;
            if(travel==null || !travel.IsSealed || travel.DeclaringType!=map ||
                map.GetField("coastalTravel",fields)?.FieldType!=travel ||
                travel.GetFields(fields).Length!=9 || travel.GetFields(fields).Any(f=>!f.IsInitOnly ||
                    (f.Name switch {
                        "left" or "top" or "right" or "bottom" or "columns" or "rows" => f.FieldType!=typeof(int),
                        "land" => f.FieldType!=relief,
                        "coast" => f.FieldType!=typeof(RidgeCoast),
                        "steepest" => f.FieldType!=typeof(long[]),
                        _ => true
                    })) ||
                stems==null || !stems.IsSealed || stems.DeclaringType!=map ||
                stems.GetFields(fields).Length!=2 || stems.GetFields(fields).Any(f=>!f.IsInitOnly ||
                    (f.Name switch {
                        "Plants" => f.FieldType!=typeof((int,int,int,int)[]),
                        "Index" => f.FieldType!=typeof(RidgeTileRanges),
                        _ => true
                    })) ||
                map.GetField("trimmed",fields)?.FieldType!=typeof(HashSet<(int,int)>))
                throw new InvalidOperationException("Review derived slope and root storage in match persistence.");
            // Public grading, fixed works and connected sites are rebuilt
            // before publication. Persist actual stock, cut trees and live
            // occupations separately. No seat-private state goes here.
            // A miss key describes a static terrain search on this exact
            // report. It must never carry a threat, route, claim or actor.
            var failed=map.GetField("failedPickups",fields)?.FieldType;
            var miss=failed?.GetElementType();
            if(miss==null || failed!=miss.MakeArrayType() || miss.DeclaringType!=map || !miss.IsSealed ||
               map.GetField("pickupCursor",fields)?.FieldType!=typeof(int) ||
               map.GetField("failedFaces",fields)?.FieldType!=failed ||
               map.GetField("faceCursor",fields)?.FieldType!=typeof(int) ||
               miss.GetFields(fields).Length!=1 || miss.GetField("Trip",fields) is not { IsInitOnly:true } trip ||
               trip.FieldType!=typeof((Hull,int,double,double,int,int)))
                throw new InvalidOperationException("Review terrain-only pickup failures and persistence.");
            var approaches=typeof(RidgeMap.CrossingApproach).GetFields(fields);
            // Public route hints include natural legs. The physical roads
            // are their engineered subset. Both derive from the same plan.
            bool ApproachArray(string name)=>map.GetField(name,fields) is { IsPrivate:true } part &&
                part.FieldType==typeof(RidgeMap.CrossingApproach[]);
            if(!ApproachArray("hints") || !ApproachArray("surfaces") ||
               approaches.Length!=8 || approaches.Any(f=>!f.IsInitOnly || (f.Name switch {
                   "Span" or "Bank" or "X" or "Y" or "TX" or "TY" or "HalfWidth" => f.FieldType!=typeof(int),
                   "Natural" => f.FieldType!=typeof(bool),
                   _ => true
               })))
                throw new InvalidOperationException("Review public crossing geometry and match persistence.");
            // Terrain supplies the proposed crossings and public prefix.
            // Visible sections rebuild from the saved works and damage masks.
            var deck=typeof(RidgeMap.TidalSpan).GetFields(fields);
            if(map.GetField("tidalSpans",fields) is not { IsPrivate:true } spans ||
                spans.FieldType!=typeof(RidgeMap.TidalSpan[]) ||
                map.GetField("spans",fields) is not { IsPrivate:true } proposals || proposals.FieldType!=spans.FieldType ||
                map.GetField("sections",fields) is not { IsPrivate:true } sections || sections.FieldType!=spans.FieldType ||
                map.GetField("bands",fields)?.FieldType!=typeof((int,int)[]) ||
                map.GetField("publicCount",fields)?.FieldType!=typeof(int) ||
                map.GetProperty(nameof(RidgeMap.Spans),fields) is not { CanWrite:false, GetMethod:{ IsPublic:true } } sites ||
                sites.PropertyType!=typeof(ReadOnlySpan<RidgeMap.TidalSpan>) ||
                map.GetProperty(nameof(RidgeMap.TidalSpans),fields) is not { CanWrite:false, GetMethod:{ IsPublic:true } } view ||
                view.PropertyType!=typeof(ReadOnlySpan<RidgeMap.TidalSpan>) ||
                deck.Length!=7 || deck.Any(f=>!f.IsPublic || !f.IsInitOnly || f.FieldType!=typeof(int) ||
                    f.Name is not ("X" or "Y" or "TX" or "TY" or "HalfWidth" or "StartHeight" or "EndHeight")))
                throw new InvalidOperationException("Review public tidal spans and match persistence.");
            // Public access regions contain no actor, private start or
            // mutable orders. Pooled component rows are released after survey.
            var access=map.GetField("access",fields)?.FieldType;
            var region=access?.GetNestedType("Region",BindingFlags.NonPublic);
            // Frontage ranks public districts during generation. Only the
            // generated result survives, never a live dock or a seat's claim.
            var shore=access?.GetNestedType("ShoreAccess",BindingFlags.NonPublic);
            if(access==null || !access.IsNestedPrivate || !access.IsSealed || access.DeclaringType!=map ||
                shore==null || !shore.IsEnum || Enum.GetUnderlyingType(shore)!=typeof(byte) ||
                EnumMembers(shore)!="None=0,SharedFrontage=1,Separate=2" ||
                region==null || !region.IsValueType || region.GetFields(fields).Length!=5 ||
                region.GetFields(fields).Any(f=>!f.IsInitOnly || (f.Name switch {
                    "Id" or "Area" or "East" or "North" => f.FieldType!=typeof(int),
                    "Port" => f.FieldType!=shore,
                    _ => true
                })) ||
                access.GetFields(fields).Length!=11 || access.GetFields(fields).Any(f=>f.Name switch {
                    "works" => !f.IsInitOnly || f.FieldType!=typeof(RidgeSite[]),
                    "complete" => f.FieldType!=typeof(bool),
                    "map" => !f.IsInitOnly || f.FieldType!=map,
                    "obstacles" => !f.IsInitOnly || f.FieldType!=typeof(RidgeTileRanges),
                    "columns" or "rows" or "leftEdge" => !f.IsInitOnly || f.FieldType!=typeof(int),
                    "usable" => !f.IsInitOnly || f.FieldType!=typeof(System.Collections.BitArray),
                    "connected" => !f.IsInitOnly || f.FieldType!=typeof(Dictionary<int,System.Collections.BitArray>),
                    "selection" => !f.IsInitOnly || f.FieldType!=typeof(Dictionary<int,int>),
                    "graph" => f.IsInitOnly || f.FieldType!=typeof(ValueTuple<,>).MakeGenericType(
                        typeof(int[]),typeof(List<>).MakeGenericType(region)),
                    _ => true
                }))
                throw new InvalidOperationException("Review derived mainland access and match persistence.");
            var wreck=map.GetField("wreckLayer",fields)?.FieldType;
            if(wreck==null || !wreck.IsNestedPrivate || !wreck.IsSealed || wreck.DeclaringType!=map ||
                wreck.GetFields(fields).Length!=2 ||
                wreck.GetField("Centres",fields) is not { IsInitOnly:true } centres || centres.FieldType!=typeof((int,int)[]) ||
                wreck.GetField("Index",fields) is not { IsInitOnly:true } index || index.FieldType!=typeof(RidgeTileRanges) ||
                typeof(Duel).GetField("wreckChanged",fields)?.FieldType!=typeof(bool))
                throw new InvalidOperationException("Review wreck visibility and spatial storage.");
            var reach=typeof(RidgeMap.InletReach).GetFields(fields);
            var tiles=typeof(RidgeTileRanges).GetFields(fields);
            if(map.GetField("course",fields)?.FieldType!=typeof(int[]) ||
                map.GetField("tributaries",fields)?.FieldType!=typeof(RidgeMap.InletReach[]) ||
                map.GetField("tidal",fields)?.FieldType!=typeof(RidgeTileRanges) ||
                map.GetField("cliffs",fields)?.FieldType!=typeof(RidgeTileRanges) ||
                reach.Length!=4 || reach.Any(f=>!f.IsInitOnly || f.FieldType!=typeof(int) ||
                    f.Name is not ("X" or "Low" or "High" or "Group")) ||
                tiles.Length!=8 || tiles.Any(f=>!f.IsInitOnly || (f.Name switch {
                    "boxes" => f.FieldType!=typeof((int,int,int,int)[]),
                    "offsets" or "ids" => f.FieldType!=typeof(int[]),
                    "minX" or "minY" or "maxX" or "maxY" or "stride" => f.FieldType!=typeof(int),
                    _ => true
                })))
                throw new InvalidOperationException("Review derived drainage and tile indexes in match persistence.");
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
            var depositRoute=typeof(Duel).GetNestedType("TravelDeposits",BindingFlags.NonPublic);
            if(depositRoute==null || !depositRoute.IsSealed ||
                typeof(Duel).GetField("travelDeposits",fields)?.FieldType!=depositRoute.MakeArrayType() ||
                depositRoute.GetFields(fields).Length!=5 || depositRoute.GetFields(fields).Any(x=>!x.IsInitOnly) ||
                depositRoute.GetField("Rules",fields)?.FieldType!=typeof(RidgeConfig) ||
                depositRoute.GetField("Source",fields)?.FieldType!=map || depositRoute.GetField("Ground",fields)?.FieldType!=map ||
                depositRoute.GetField("Home",fields)?.FieldType!=typeof(int) || depositRoute.GetField("Ready",fields)?.FieldType!=typeof(bool))
                throw new InvalidOperationException("Review disclosed movement geometry and restore invalidation.");
            var origin=typeof(RidgeMap.Layers.Origin);
            if(!origin.IsSealed || origin.GetFields(fields).Length!=4 ||
                origin.GetFields(fields).Any(x=>!x.IsInitOnly) ||
                origin.GetField("stamp",fields)?.FieldType!=typeof(ulong) ||
                origin.GetField("values",fields)?.FieldType!=typeof(int[]) ||
                origin.GetField("rows",fields)?.FieldType!=typeof((int,int,int)[]) ||
                origin.GetField("yields",fields)?.FieldType!=typeof(ushort[]))
                throw new InvalidOperationException("Review private deposit input and save format.");
            var rows=map.GetField("resources",fields);
            var cache=rows?.FieldType;
            if(pads?.FieldType!=typeof((int,int)[]) || !pads.IsInitOnly ||
                map.GetField("homeOre",fields) is not { IsInitOnly:true } ore || ore.FieldType!=pads.FieldType ||
                map.GetField("homeSites",fields)?.FieldType!=typeof(int[]) ||
                map.GetField("available",fields)?.FieldType!=typeof(int) ||
                map.GetProperty(nameof(RidgeMap.Homelands),fields) is not { CanWrite:false, GetMethod:{ IsPublic:true } } homes ||
                homes.PropertyType!=typeof(ReadOnlySpan<int>) ||
                map.GetProperty(nameof(RidgeMap.SurveyStamp),fields)?.PropertyType!=typeof(ulong) ||
                cache==null || !rows!.IsInitOnly || !cache.IsSealed || cache.DeclaringType!=map ||
                cache.GetFields(fields).Length!=7 ||
                cache.GetField("Bodies",fields)?.FieldType!=typeof(SeamMask) ||
                map.GetField("disclosure",fields)?.FieldType!=map ||
                cache.GetField("Known",fields)?.FieldType!=typeof(SeamMask) ||
                cache.GetField("Yields",fields)?.FieldType!=typeof(ushort[]) ||
                cache.GetField("DryCount",fields)?.FieldType!=typeof(int) ||
                cache.GetFields(fields).Any(f=>f.Name!="Pickups" && !f.IsInitOnly) ||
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
            Fields(typeof(RidgeLaunchContext),(typeof(Hull),"Attacker"),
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
                    schema.Add(Name(type), Name(Enum.GetUnderlyingType(type)) + ":" + EnumMembers(type));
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
                    // RosterState still encodes Team, Faction and Controller
                    // directly on each participant. The declaration bit is
                    // established by construction, never a fourth packet field.
                    if(type==typeof(RidgeParticipant) && field.Name==nameof(RidgeParticipant.Identity))
                    {
                        var members=stored.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
                        if(stored!=typeof(RidgeIdentity) || !field.IsInitOnly || members.Length!=4 ||
                            members.Any(f=>!f.IsInitOnly || (f.IsPrivate ?
                                f.Name!="declared" || f.FieldType!=typeof(bool) :
                                !f.IsPublic || type.GetProperty(f.Name)?.PropertyType!=f.FieldType)))
                            throw new InvalidOperationException("Review the roster's public identity projection.");
                        foreach(var member in members.Where(f=>f.IsPublic))
                        {
                            schema.Add(Name(type)+"."+member.Name,Name(member.FieldType));
                            Visit(member.FieldType);
                        }
                        continue;
                    }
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
                    // The authority archives one ordered deposit table. Deposit
                    // classes follow the public plan. The row codec and
                    // malformed streams are covered by PrivateDepositHistory.
                    if(type==typeof(RidgeMap) && field.Name=="resources")
                        stored=typeof((int Id,int X,int Y,ushort Yield)[]);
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
            // Each checkpoint has one physical survey and launch model. The
            // independent event and flight byte oracles also check wire widths.
            string fields = string.Join("\n",schema.Select(k => $"{k.Key}:{k.Value}"));
            string actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fields)));
            // State 10 stores surveyed crossing words, an endpoint, pads and
            // the assigned draw. The district index and haul estimates rebuild
            // from the survey and deployment. Keep them in the drift review.
            // Guest.RampMm owns the existing Int32 at the work-progress
            // position for ferry guests. ProfileGangway checks both roles.
            // PassageSet.tail extends the immutable in-memory words. State 10
            // still writes exactly ceil(survey slots / 64) little-endian words.
            // CheckPassageWords independently constructs those bytes.
            // The review includes CutLayer's derived station bounds, search
            // reach and centre index. Only X, Y and width persist for a
            // completed station. LaneOrderGeometry checks the exact bytes.
            const string expected = "4FAEEED6771E7F344CBF0BD7277FC08B4BFBFCC0A8F0230827A90691354E38E1";
            if (actual != expected)
                throw new InvalidOperationException($"Match schema {actual} has {schema.Count} entries. Review new fields, compatibility and state coverage.");
            return schema.Count;
        }
    }
}
