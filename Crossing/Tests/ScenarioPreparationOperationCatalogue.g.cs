// Generated from Crossing/Tools/preparation_operations.json; do not edit.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using System.Linq;

namespace Crossing
{
    internal sealed partial class Scenario
    {
        [JsonPolymorphic(TypeDiscriminatorPropertyName = "$op", IgnoreUnrecognizedTypeDiscriminators = false)]
        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        [JsonDerivedType(typeof(CharterPreparation), "charter")]
        [JsonDerivedType(typeof(ActorPreparation), "actor")]
        [JsonDerivedType(typeof(StageReachPreparation), "stage-reach")]
        [JsonDerivedType(typeof(StrikeSitePreparation), "strike-site")]
        [JsonDerivedType(typeof(DamagePostPreparation), "damage-post")]
        [JsonDerivedType(typeof(SetObserverFixturePreparation), "set-observer-fixture")]
        [JsonDerivedType(typeof(StageCrossingActorPreparation), "stage-crossing-actor")]
        [JsonDerivedType(typeof(StageScaleActorPreparation), "stage-scale-actor")]
        [JsonDerivedType(typeof(CivicFixturePreparation), "civic-fixture")]
        [JsonDerivedType(typeof(FleetActorPreparation), "fleet-actor")]
        [JsonDerivedType(typeof(StageBeyondBridgePreparation), "stage-beyond-bridge")]
        [JsonDerivedType(typeof(StageServiceSitePreparation), "stage-service-site")]
        [JsonDerivedType(typeof(StageFarDeparturePreparation), "stage-far-departure")]
        [JsonDerivedType(typeof(HarvestRemainderPreparation), "harvest-remainder")]
        [JsonDerivedType(typeof(FundSiteBidPreparation), "fund-site-bid")]
        [JsonDerivedType(typeof(CutPublicSpansPreparation), "cut-public-spans")]
        [JsonDerivedType(typeof(FieldDeliveryPreparation), "field-delivery")]
        [JsonDerivedType(typeof(FieldPickupPreparation), "field-pickup")]
        [JsonDerivedType(typeof(StageScaleDuelPreparation), "stage-scale-duel")]
        [JsonDerivedType(typeof(StageDoorPreparation), "stage-door")]
        [JsonDerivedType(typeof(StageFatalHitPreparation), "stage-fatal-hit")]
        [JsonDerivedType(typeof(PatchSitePreparation), "patch-site")]
        [JsonDerivedType(typeof(PlugDoorsPreparation), "plug-doors")]
        [JsonDerivedType(typeof(CapacityFixturePreparation), "capacity-fixture")]
        [JsonDerivedType(typeof(StageExcessTicketPreparation), "stage-excess-ticket")]
        [JsonDerivedType(typeof(StageEstuaryPreparation), "stage-estuary")]
        [JsonDerivedType(typeof(StageSiegePreparation), "stage-siege")]
        [JsonDerivedType(typeof(FrontierDepotPreparation), "frontier-depot")]
        [JsonDerivedType(typeof(StageEstuaryDockPreparation), "stage-estuary-dock")]
        [JsonDerivedType(typeof(StageConvoyPreparation), "stage-convoy")]
        [JsonDerivedType(typeof(AtScreenPreparation), "at-screen")]
        [JsonDerivedType(typeof(WatchEdgePreparation), "watch-edge")]
        internal abstract record PreparationOperation(int Tick, int InputIndex, string FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record CharterPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, int Branch) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record ActorPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, Hull Kind, int X, int Y, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageReachPreparation(int Tick, int InputIndex, string FixtureSha256,
            int ActorId, int X, int Y) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StrikeSitePreparation(int Tick, int InputIndex, string FixtureSha256,
            int Id) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record DamagePostPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Id, int Hp) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record SetObserverFixturePreparation(int Tick, int InputIndex, string FixtureSha256,
            int Id, int X, int Y) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageCrossingActorPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, Hull Kind, int X, int Y, bool Ore, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageScaleActorPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, Hull Kind, int X, int Y, int Heading, bool Hold, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record CivicFixturePreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, Hull Kind, int X, int Y, int Hits, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record FleetActorPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, Hull Kind, int X, int Y, int Hp, bool Loaded, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageBeyondBridgePreparation(int Tick, int InputIndex, string FixtureSha256,
            int Id, int Span, int End) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageServiceSitePreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, global::Crossing.Hull Kind, int PointX, int PointY, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageFarDeparturePreparation(int Tick, int InputIndex, string FixtureSha256,
            int Id) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record HarvestRemainderPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Node, int Raw) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record FundSiteBidPreparation(int Tick, int InputIndex, string FixtureSha256) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record CutPublicSpansPreparation(int Tick, int InputIndex, string FixtureSha256) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record FieldDeliveryPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, int Depot, bool Mineral, int Amount) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record FieldPickupPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Worker, int Node) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageScaleDuelPreparation(int Tick, int InputIndex, string FixtureSha256) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageDoorPreparation(int Tick, int InputIndex, string FixtureSha256,
            int SiteId, int ActorId, int Slot, bool Loaded) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageFatalHitPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Id) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record PatchSitePreparation(int Tick, int InputIndex, string FixtureSha256,
            int Worker, int Target) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record PlugDoorsPreparation(int Tick, int InputIndex, string FixtureSha256,
            int SiteId, bool GuardsOnly, int[] ActorIds) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record CapacityFixturePreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, global::Crossing.Hull Role, int Count, int[] ActorIds) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageExcessTicketPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Host) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageEstuaryPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Owner, global::Crossing.Hull Hull, int PX, int PY, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageSiegePreparation(int Tick, int InputIndex, string FixtureSha256,
            int SiteId, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record FrontierDepotPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, int ResultId, int ResultSeat, global::Crossing.Hull ResultKind, int ResultX, int ResultY, int ResultHeading, int ResultHalfX, int ResultHalfY, int ResultLocalHalfX, int ResultLocalHalfY) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageEstuaryDockPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Owner, PreparationShoreSite Shore, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record StageConvoyPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, global::Crossing.Hull Kind, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record AtScreenPreparation(int Tick, int InputIndex, string FixtureSha256,
            int Bank, int Owner, global::Crossing.Hull Kind, int Dx, int Dy, bool Relay, PreparationWoodlandFace? Lane, int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record WatchEdgePreparation(int Tick, int InputIndex, string FixtureSha256,
            int Seat, int Hidden, int Emitter, int Eye, int Guard) : PreparationOperation(Tick, InputIndex, FixtureSha256);

        // These codecs are explicit immutable geometry values, never
        // object-graph serialization. The game owns the scale authority.
        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record PreparationShoreSite(int X, int Y, int DX, int DY, int Region, int Heading)
        {
            internal static PreparationShoreSite From(ShoreSite site,RidgeScaleSnapshot scale)
            {
                if (site.Scale.PhysicalRevision != scale.PhysicalRevision)
                    throw new InvalidDataException("Changed semantic shore scale authority.");
                return new(site.X,site.Y,site.DX,site.DY,site.Region,site.Heading);
            }
            internal ShoreSite Restore(RidgeScaleSnapshot scale) =>
                new ShoreSite(X,Y,DX,DY,Region,Heading,scale);
        }

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record PreparationWoodlandFace(int Id,int X,int Y,int Normal,int Tangent,bool AlongY)
        {
            internal static PreparationWoodlandFace? From(Duel.WoodlandFace? source)
            {
                if (!source.HasValue) return null;
                var face=source.Value;
                var origin=face.At(0);
                var normal=face.Bearing(1,0);
                var tangent=face.Bearing(0,1);
                bool alongY=normal.Y!=0;
                return new(face.Id,origin.X,origin.Y,alongY?normal.Y:normal.X,alongY?tangent.X:tangent.Y,alongY);
            }
            internal Duel.WoodlandFace Restore() => new Duel.WoodlandFace(Id,X,Y,Normal,Tangent,AlongY);
        }

        internal static partial class SemanticSetup
        {
            private static bool ValidActorIds(int[]? ids,bool nonempty)
            {
                if (ids==null || nonempty && ids.Length==0) return false;
                var distinct=new HashSet<int>();
                foreach(int id in ids) if(id<=0 || !distinct.Add(id)) return false;
                return true;
            }

            private static void ValidatePayload(PreparationOperation operation,int seats)
            {
                switch(operation)
                {
                    case CharterPreparation op when (uint)op.Seat < (uint)seats && op.Branch is 1 or 2:
                        return;
                    case ActorPreparation op when (uint)op.Seat < (uint)seats && Enum.IsDefined(op.Kind) && op.ActorId > 0:
                        return;
                    case StageReachPreparation op when op.ActorId > 0:
                        return;
                    case StrikeSitePreparation op when op.Id > 0:
                        return;
                    case DamagePostPreparation op when op.Id > 0:
                        return;
                    case SetObserverFixturePreparation op when op.Id > 0:
                        return;
                    case StageCrossingActorPreparation op when (uint)op.Seat < (uint)seats && Enum.IsDefined(op.Kind) && op.ActorId > 0:
                        return;
                    case StageScaleActorPreparation op when (uint)op.Seat < (uint)seats && Enum.IsDefined(op.Kind) && op.ActorId > 0:
                        return;
                    case CivicFixturePreparation op when (uint)op.Seat < (uint)seats && Enum.IsDefined(op.Kind) && op.ActorId > 0:
                        return;
                    case FleetActorPreparation op when (uint)op.Seat < (uint)seats && Enum.IsDefined(op.Kind) && op.ActorId > 0:
                        return;
                    case StageBeyondBridgePreparation:
                        return;
                    case StageServiceSitePreparation op when Enum.IsDefined(op.Kind) && op.ActorId > 0 && (uint)op.Seat < (uint)seats:
                        return;
                    case StageFarDeparturePreparation:
                        return;
                    case HarvestRemainderPreparation:
                        return;
                    case FundSiteBidPreparation:
                        return;
                    case CutPublicSpansPreparation:
                        return;
                    case FieldDeliveryPreparation op when (uint)op.Seat < (uint)seats:
                        return;
                    case FieldPickupPreparation:
                        return;
                    case StageScaleDuelPreparation:
                        return;
                    case StageDoorPreparation:
                        return;
                    case StageFatalHitPreparation:
                        return;
                    case PatchSitePreparation:
                        return;
                    case PlugDoorsPreparation op when op.SiteId > 0 && ValidActorIds(op.ActorIds, true):
                        return;
                    case CapacityFixturePreparation op when (uint)op.Seat < (uint)seats && Enum.IsDefined(op.Role) && op.Count >= 0 && ValidActorIds(op.ActorIds, false) && op.ActorIds != null && op.ActorIds.Length == op.Count:
                        return;
                    case StageExcessTicketPreparation op when op.Host > 0:
                        return;
                    case StageEstuaryPreparation op when (uint)op.Owner < (uint)seats && Enum.IsDefined(op.Hull) && op.ActorId > 0:
                        return;
                    case StageSiegePreparation op when op.SiteId > 0 && op.ActorId > 0:
                        return;
                    case FrontierDepotPreparation op when (uint)op.Seat < (uint)seats && op.ResultId > 0 && (uint)op.ResultSeat < (uint)seats && Enum.IsDefined(op.ResultKind):
                        return;
                    case StageEstuaryDockPreparation op when (uint)op.Owner < (uint)seats && op.ActorId > 0 && op.Shore != null:
                        return;
                    case StageConvoyPreparation op when (uint)op.Seat < (uint)seats && Enum.IsDefined(op.Kind) && op.ActorId > 0:
                        return;
                    case AtScreenPreparation op when (uint)op.Bank < (uint)seats && (uint)op.Owner < (uint)seats && Enum.IsDefined(op.Kind) && op.ActorId > 0:
                        return;
                    case WatchEdgePreparation op when (uint)op.Seat < (uint)seats && op.Hidden > 0 && op.Emitter > 0 && op.Eye > 0 && op.Guard > 0:
                        return;
                    default: throw new InvalidDataException("Unsupported semantic fixture operation.");
                }
            }

            private static void ReplayPayload(Duel game,PreparationOperation operation)
            {
                switch(operation)
                {
                    case CharterPreparation op:
                        game.StageProjectCharter(op.Seat, op.Branch);
                        break;
                    case ActorPreparation op:
                        if (game.StageLandmarkActor(op.Seat, op.Kind, op.X, op.Y) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case StageReachPreparation op:
                        game.StageReach(op.ActorId, (op.X, op.Y));
                        break;
                    case StrikeSitePreparation op:
                        game.StrikeSite(op.Id);
                        break;
                    case DamagePostPreparation op:
                        game.DamagePost(op.Id, op.Hp);
                        break;
                    case SetObserverFixturePreparation op:
                        game.SetObserverFixture(op.Id, (op.X, op.Y));
                        break;
                    case StageCrossingActorPreparation op:
                        if (game.StageCrossingActor(op.Seat, op.Kind, op.X, op.Y, op.Ore) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case StageScaleActorPreparation op:
                        if (game.StageScaleActor(op.Seat, op.Kind, (op.X, op.Y), op.Heading, op.Hold) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case CivicFixturePreparation op:
                        if (game.CivicFixture(op.Seat, op.Kind, op.X, op.Y, op.Hits) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case FleetActorPreparation op:
                        if (game.FleetActor(op.Seat, op.Kind, (op.X, op.Y), op.Hp, op.Loaded) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case StageBeyondBridgePreparation op:
                        game.StageBeyondBridge(op.Id, op.Span, op.End);
                        break;
                    case StageServiceSitePreparation op:
                        if (game.StageServiceSite(op.Seat, op.Kind, (op.PointX, op.PointY)) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case StageFarDeparturePreparation op:
                        game.StageFarDeparture(op.Id);
                        break;
                    case HarvestRemainderPreparation op:
                        game.HarvestRemainder(op.Node, op.Raw);
                        break;
                    case FundSiteBidPreparation op:
                        game.FundSiteBid();
                        break;
                    case CutPublicSpansPreparation op:
                        game.CutPublicSpans();
                        break;
                    case FieldDeliveryPreparation op:
                        game.FieldDelivery(op.Seat, op.Depot, op.Mineral, op.Amount);
                        break;
                    case FieldPickupPreparation op:
                        game.FieldPickup(op.Worker, op.Node);
                        break;
                    case StageScaleDuelPreparation op:
                        game.StageScaleDuel();
                        break;
                    case StageDoorPreparation op:
                        game.StageDoor(op.SiteId, op.ActorId, op.Slot, op.Loaded);
                        break;
                    case StageFatalHitPreparation op:
                        game.StageFatalHit(op.Id);
                        break;
                    case PatchSitePreparation op:
                        game.PatchSite(op.Worker, op.Target);
                        break;
                    case PlugDoorsPreparation op:
                        if (!game.PlugDoors(op.SiteId, op.GuardsOnly).SequenceEqual(op.ActorIds))
                            throw new InvalidDataException("Changed semantic placement actor identities.");
                        break;
                    case CapacityFixturePreparation op:
                        if (!game.CapacityFixture(op.Seat, op.Role, op.Count).SequenceEqual(op.ActorIds))
                            throw new InvalidDataException("Changed semantic placement actor identities.");
                        break;
                    case StageExcessTicketPreparation op:
                        game.StageExcessTicket(op.Host);
                        break;
                    case StageEstuaryPreparation op:
                        if (game.StageEstuary(op.Owner, op.Hull, (op.PX, op.PY)) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case StageSiegePreparation op:
                        if (game.StageSiege(op.SiteId) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case FrontierDepotPreparation op:
                    {
                        var actual=game.FrontierDepot(op.Seat);
                        if (actual.Scale.PhysicalRevision!=game.Scale.PhysicalRevision ||
                            actual.Id!=op.ResultId ||
                            actual.Seat!=op.ResultSeat ||
                            actual.Kind!=op.ResultKind ||
                            actual.X!=op.ResultX ||
                            actual.Y!=op.ResultY ||
                            actual.Heading!=op.ResultHeading ||
                            actual.HalfX!=op.ResultHalfX ||
                            actual.HalfY!=op.ResultHalfY ||
                            actual.LocalHalfX!=op.ResultLocalHalfX ||
                            actual.LocalHalfY!=op.ResultLocalHalfY)
                            throw new InvalidDataException("Changed semantic placement site.");
                        break;
                    }
                    case StageEstuaryDockPreparation op:
                        if (game.StageEstuaryDock(op.Owner, op.Shore.Restore(game.Scale)) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case StageConvoyPreparation op:
                        if (game.StageConvoy(op.Seat, op.Kind, null) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case AtScreenPreparation op:
                        if (game.AtScreen(op.Bank, op.Owner, op.Kind, op.Dx, op.Dy, op.Relay, op.Lane?.Restore()) != op.ActorId)
                            throw new InvalidDataException("Changed semantic placement actor identity.");
                        break;
                    case WatchEdgePreparation op:
                        if (game.WatchEdge(op.Seat) != (op.Hidden, op.Emitter, op.Eye, op.Guard))
                            throw new InvalidDataException("Changed semantic placement actor tuple.");
                        break;
                    default: throw new InvalidDataException("Unsupported semantic fixture operation.");
                }
            }
        }
    }
}
