#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Short responses to observed work only. The site and cargo models own
    // persistent progress, including stacks, shutters, stopped jobs and loads.
    internal sealed partial class RidgeEffects
    {
        private readonly Dictionary<int,(Signal Status,long Sighting)> signals=new();
        private readonly Dictionary<int,(Signal Status,long Sighting)> litSignals=new();
        private ParticleSystem? instruments;
        private ParticleSystem.Particle[]? lensParticles;

        private enum Signal { Listen, Sweep, Sheltered, Interference, Broadcast }

        partial void ClearWorkCues()
        {
            signals.Clear();
            litSignals.Clear();
        }

        // A listening scout can identify an already visible broadcaster.
        // Its report never grants survey, concealment or position data for
        // another scout. Full Watch already receives each emitter directly.
        private static Contact? EmitterInSight(DuelView view,Contact u)
        {
            var jammer=u.JammerId>0 && !u.Jamming ? RidgeSelection.Find(view,u.JammerId) : null;
            return jammer!=null && jammer.Seat!=u.Seat && jammer.Kind==Hull.Scout ? jammer : null;
        }

        partial void CullWorkCues(DuelView view, WorkSet work)
        {
            signals.Clear();
            foreach (var u in work.Scouts)
            {
                var jammer=EmitterInSight(view,u);
                // Both ends of interference depend on this observation of
                // the broadcaster. Its ID and mode can survive a sight cut.
                if (jammer!=null && !view.PublicAudience) signals[jammer.Id]=(Signal.Broadcast,jammer.Sighting);
                var status=u.Jamming ? Signal.Broadcast : jammer!=null ? Signal.Interference :
                    u.Concealed ? Signal.Sheltered : u.Detail.Deployed ? Signal.Sweep : Signal.Listen;
                signals[u.Id]=(status,jammer?.Sighting ?? u.Sighting);
            }

            // The seed tags the physical lens. Remove only its rays on a
            // same-tick sight cut, departure or state change, even when paused.
            if (instruments==null || litSignals.Count==0) return;
            if (instruments.particleCount==0) { litSignals.Clear(); return; }
            foreach (var old in litSignals)
            {
                if (signals.TryGetValue(old.Key,out var status) && status==old.Value) continue;
                var list=lensParticles ??= new ParticleSystem.Particle[BurstCapacity];
                int count=instruments.GetParticles(list), live=0;
                for (int i=0;i<count;i++)
                {
                    int id=(int)list[i].randomSeed;
                    if (signals.TryGetValue(id,out var current) && litSignals.TryGetValue(id,out var prior) &&
                        prior==current) list[live++]=list[i];
                }
                instruments.SetParticles(list,live);
                litSignals.Clear();
                for (int i=0;i<live;i++)
                {
                    int id=(int)list[i].randomSeed;
                    litSignals[id]=signals[id];
                }
                break;
            }
        }

        private static bool Beat(DuelView before,DuelView view,int id,int period) =>
            (before.Tick+(long)id)/period!=(view.Tick+(long)id)/period;

        private void Instrument(DuelView before,DuelView view,Contact old,Contact unit)
        {
            if (!signals.TryGetValue(unit.Id,out var signal)) return;
            var status=signal.Status;
            bool broadcast=status==Signal.Broadcast;
            bool jammed=status==Signal.Interference;
            int period=broadcast || jammed ? 10 : status==Signal.Sweep ? 15 : Duel.Rate;
            bool changed=view.Reports(unit) && before.Reports(old) &&
                (old.Jamming!=unit.Jamming || old.State!=unit.State || old.Concealed!=unit.Concealed ||
                 jammed!=(EmitterInSight(before,old)!=null) || old.Detail.Deployed!=unit.Detail.Deployed);
            if (!changed && !Beat(before,view,unit.Id,period)) return;
            var port=field.SurveySocket(view,unit,((view.Tick/period+unit.Id)&1)==0);
            if (!port.HasValue) return;
            var socket=port.Value;
            var lamp=instruments ??= Emitter("Field instruments",arc:0,duration:.2f,speed:0,size:.075f,
                gravity:0,stretch:0,screenLimit:.025f);
            var pulse=broadcast || jammed ? Jamming : Listening;
            bool sheltered=status==Signal.Sheltered;
            int count=Math.Min(BurstCapacity-lamp.particleCount,Quantity(sheltered ? 1 : jammed ? 4 : pulse.Count));
            if (count<=0) return;
            litSignals[unit.Id]=signal;
            for (int i=0;i<count;i++)
            {
                // Transmit from the lens. When reception is interrupted the
                // amber side lights close inwards instead of radiating out.
                float fan=i==0 ? 0 : ((i&1)==0 ? -1 : 1)*((i+1)/2);
                var offset=socket.right*(fan*.052f);
                lamp.Emit(new ParticleSystem.EmitParams
                {
                    randomSeed=(uint)unit.Id, position=socket.position+(jammed ? offset : Vector3.zero),
                    velocity=jammed ? -offset*5 : offset*6+socket.forward*(broadcast ? .55f : .1f),
                    startColor=i==0 ? pulse.Contact : pulse.Ejecta, startLifetime=sheltered ? .08f : .18f,
                    startSize=Apparent(socket.position,pulse.Diameter*(sheltered ? .65f : i==0 ? 1.45f : .69f))
                },1);
            }
        }

        partial void WorkCues(DuelView before,DuelView view,WorkSet work)
        {
            var credit = new DeliveryCredit(before, view);
            bool ready = field.HasReceipts;
            foreach (var u in work.Actions(credit, ready))
            {
                if (RidgeSelection.Find(before,u.Id) is not { } old || !u.SameSighting(old)) continue;
                if (u.Kind==Hull.Scout) { Instrument(before,view,old,u); continue; }
                if (!before.Reports(old)) continue;
                // RidgeVessels already owns the skimmer's moving mouth and discharge.
                if (u.Kind is Hull.Worker or Hull.Sluice or Hull.Sifter or Hull.Thimble)
                {
                    if (ready && u.Kind==Hull.Worker && u.Cargo==0 && field.TakeReceipt(view,u) is { } contact &&
                        CanCatch(view,u,contact.Site))
                        Catch(contact.Shoe,contact.Rare ? Brass : Arc,8,true,facing:contact.Facing);
                    if (old.State==Work.Return && old.Cargo>0 && u.Cargo==0)
                    {
                        if (credit.For(old,u)) Receive(before,view,old,u);
                    }
                    else if (u.Kind==Hull.Worker && old.State==Work.Gather && old.Cargo==0 &&
                        u.State==Work.Return && u.Cargo>0 && u.Scrap==0) SeatLoad(before,view,old,u);
                    else if (u.WorkTicks>0 && u.WorkTicks<old.WorkTicks && u.State==old.State &&
                        u.Cargo==0 && old.Cargo==0 && Beat(before,view,u.Id,level==2 ? 4 : 8))
                        Extraction(before,view,old,u);
                }
                if (!RidgeStats.Mobile(u.Kind)) SiteActivity(before,view,old,u);
            }
        }

        // Only release a bundle from an observed pile. A final debit can
        // empty the last tray, in which case there is no live launch point.
        private void SeatLoad(DuelView before,DuelView view,Contact old,Contact u)
        {
            int node=old.NodeId;
            if (node!=u.NodeId || !before.Observed(node) || !view.Observed(node) ||
                !RidgeSelection.KnownNode(before,node) || !RidgeSelection.KnownNode(view,node) ||
                view.Remaining[node]<0 || before.Remaining[node]-view.Remaining[node]<u.Cargo) return;
            bool rare=RidgeLayout.IsRare(view.Layout.Site(node).Type);
            if (rare!=(u.CargoKind==1)) return;
            var point=field.OrePoint(node,field.Member(u));
            if (!point.HasValue) return;
            Vector3 top=point.Value;
            field.Handoff(view,u,top,rare);
            int count=Math.Min(Quantity(6),BurstCapacity-impact.particleCount);
            if (count<=0) return;
            struck.Add(u.Id);
            uint owner=(uint)u.Id;
            Element(impact,top,Vector3.up*.79f,rare ? Chalk : Grit,Apparent(top,.225f),.152f,source:owner);
            for (int i=1;i<count;i++)
            {
                float angle=2.4f*i;
                var jump=new Vector3(.53f*Mathf.Sin(angle),.65f+.105f*i,.53f*Mathf.Cos(angle));
                Color chip=rare ? (i%2==0 ? Brass : Ember) : (i%2==0 ? Graphite : Steel);
                Element(impact,top,jump,chip,Apparent(top,.047f+.004f*i),.109f+.017f*i,373-122*i,owner);
            }
        }

        private void Extraction(DuelView before,DuelView view,Contact old,Contact u)
        {
            bool right=((view.Tick/4+u.Id)&1)==0;
            if (u.State==Work.Salvage && !old.Capturing && !u.Capturing && u.WreckId>0 && u.WreckId==old.WreckId)
            {
                // Recommissioning has its own coupling in FieldService.
                var wire=field.CablePoint(view,u.WreckId);
                if (wire.HasValue) Cuttings(wire.Value,Vector3.up,Steel,Brass);
                return;
            }
            int node=u.NodeId;
            if (u.State!=Work.Gather || old.NodeId!=node || !view.Observed(node) || !before.Observed(node) ||
                !RidgeSelection.KnownNode(view,node) || !RidgeSelection.KnownNode(before,node) ||
                view.Remaining[node]<=0 || before.Remaining[node]<=0) return;
            bool rare=RidgeLayout.IsRare(view.Layout.Site(node).Type);
            Vector3? at;
            Vector3 axis=Vector3.up;
            if (u.Kind is Hull.Sluice or Hull.Sifter)
            {
                var tip=field.CuttingPoint(u,right);
                if (!tip.HasValue) return;
                at=tip.Value.position;
                axis=tip.Value.up;
            }
            else at=field.OrePoint(node,field.Member(u));
            if (at.HasValue) Cuttings(at.Value,axis,rare ? Brass : Steel,rare ? Ember : Graphite);
        }

        private void Cuttings(Vector3 at,Vector3 axis,Color edge,Color ore)
        {
            int count=Math.Min(Quantity(7),BurstCapacity-impact.particleCount);
            if (count<=0) return;
            var along=Across(axis);
            var cross=Vector3.Cross(axis,along);
            Element(impact,at+axis*.04f,axis*.87f,Grit,Apparent(at,.285f),.195f);
            for (int i=1;i<count;i++)
            {
                float t=i*2.4f;
                var v=axis*(1.02f+.15f*i)+(Mathf.Sin(t)*along+Mathf.Cos(t)*cross)*(.51f+.085f*i);
                Element(impact,at+axis*.035f,v,i%3==1 ? edge : ore,
                    Apparent(at,i%2==0 ? .073f : .10f),.14f+i*.019f,310-i*104);
            }
        }

        // Match the received position to a real service face. The report
        // has no receiver ID, so ambiguous or missing matches stay silent.
        private static bool AtDoor(DuelView view,Contact host,Hull kind,(int X,int Y) at,bool receipt)
        {
            var map=view.Layout;
            if (host.Kind==Hull.Dock)
                return RidgeStats.Marine(kind) && map.Coast!=null &&
                    map.Coast.TryDock(host.X,host.Y,out var dock,heading:host.WorldScale ? host.Heading : null) && dock.Berth==at;
            if (RidgeStats.Marine(kind)) return false;
            var site=new RidgeSite(host,bank:view.BankOf(host.Seat));
            if (receipt && kind==Hull.Worker)
            {
                for (int i=0;i<RidgeLayout.SlotCount;i++)
                {
                    if (map.FreePlacement)
                    {
                        if (site.Delivery(i,true)==at || site.Delivery(i,false)==at) return true;
                    }
                    else if (host.Pad>=0 && (map.DeliveryAt(host.Pad,i,true)==at ||
                        map.DeliveryAt(host.Pad,i,false)==at)) return true;
                }
                if (map.FreePlacement)
                    for (int i=0;i<RidgeSite.Faces;i++) if (site.Approach(i)==at) return true;
                return false;
            }
            if (!receipt && host.Bay!=0 && host.Bay<=RidgeSite.ExitCount)
                return RidgeFabrication.Location(host)==at;
            int doors=map.FreePlacement ? RidgeSite.ExitCount : RidgeLayout.SlotCount;
            for (int i=0;i<doors;i++)
            {
                if (map.FreePlacement && RidgeConvoy.Door(site,kind,i)==at) return true;
                if (!map.FreePlacement && host.Pad>=0 && map.ExitAt(host.Pad,i)==at) return true;
            }
            return false;
        }

        // A queued receipt only identifies the former clamp. The current
        // publication must still authorize a completed receiving site.
        internal static bool CanCatch(DuelView view, Contact hand, int id) =>
            RidgeSelection.Find(view, id) is { BuildTicks: 0 } site &&
            site.Seat == hand.Seat && view.Reports(site);

        // Full Watch's economic totals also refer to view.Seat only.
        internal readonly struct DeliveryCredit
        {
            private readonly int seat;
            private readonly bool salvage, rare, alloy;
            internal bool Any => salvage || rare || alloy;

            internal DeliveryCredit(DuelView before, DuelView view)
            {
                seat = view.Seat;
                salvage = view.Salvaged > before.Salvaged;
                rare = view.DeliveredRare > before.DeliveredRare || view.RareFraction > before.RareFraction;
                alloy = view.Delivered > before.Delivered || view.AlloyFraction > before.AlloyFraction;
            }

            internal bool For(Contact load, Contact empty) =>
                empty.Seat == seat && (load.Scrap > 0 ? salvage : load.CargoKind == 1 ? rare : alloy);
        }

        private void Receive(DuelView before,DuelView view,Contact load,Contact empty)
        {
            Contact? receiver=null;
            foreach (var host in view.Contacts)
            {
                if (host.Health<=0 || host.BuildTicks!=0 || host.Seat!=load.Seat ||
                    !(host.Kind==Hull.Dock || RidgeStanding.Producer(host.Kind)) ||
                    RidgeSelection.Find(before,host.Id) is not { } old || !host.SameSighting(old) ||
                    old.BuildTicks!=0 || !AtDoor(view,host,load.Kind,(empty.X,empty.Y),true)) continue;
                if (receiver!=null) return;
                receiver=host;
            }
            if (receiver==null) return;
            Color tone=load.Scrap>0 ? Steel : load.CargoKind==1 ? Brass : Arc;
            var center=field.Member(receiver);
            var from=field.Member(empty)-center;
            if (load.Kind==Hull.Worker && receiver.WorldScale && receiver.Kind is Hull.Base or Hull.Depot)
            {
                // One clamp for this delivery lane. The common work light can
                // be a storey above it and several carriers may arrive together.
                var shoe=RidgeIndustry.ServicePoint(receiver,view.FactionOf(receiver.Seat),center,from,out var facing,true,view.BankOf(receiver.Seat));
                if (load.Scrap!=0 || !field.Handoff(view,empty,shoe,load.CargoKind==1,receiver.Id,facing))
                    Catch(shoe,tone,8,true,facing:facing);
                return;
            }
            var port=Station(view,receiver,false,from);
            if (port.HasValue) Catch(port.Value,tone,8,true);
        }

        private bool Released(DuelView before,DuelView view,Contact old,out Vector3 direction)
        {
            direction=default;
            var job=old.Jobs[0];
            if (job.Returning || (old.Seat==view.Seat && view.Cancelled.Id==job.Id)) return false;
            foreach (var child in view.Contacts)
                if (child.Seat==old.Seat && child.Health>0 && child.Kind==job.Kind &&
                    RidgeSelection.Find(before,child.Id)==null && AtDoor(view,old,child.Kind,(child.X,child.Y),false))
                {
                    direction=field.Member(child)-field.Member(old);
                    return true;
                }
            return false;
        }

        private Vector3? Station(DuelView view,Contact u,bool network,Vector3 from)
        {
            if (u.Kind==Hull.Dock) return field.FleetHitPoint(view,u,field.Member(u),from);
            return field.WorkPoint(u,network);
        }

        private static bool StudyEarned(DuelView old,DuelView view,int subject) => subject switch
        {
            1 or 2 => view.Doctrine==subject && old.Doctrine!=view.Doctrine,
            3 => view.Siege && !old.Siege,
            RidgeAdvance.Optics or RidgeAdvance.Tools => view.Fit==subject && old.Fit!=view.Fit,
            RidgeAdvance.Network => view.NetworkBuilt && !old.NetworkBuilt && view.NetworkActive,
            _ => false
        };

        private void SiteActivity(DuelView before,DuelView view,Contact old,Contact u)
        {
            bool build=old.BuildTicks>0 && old.BuildTotal>0 && u.BuildTicks<old.BuildTicks;
            bool progress=Beat(before,view,u.Id,level==2 ? 5 : 9);
            bool cu=Finish(view,u)==FinishKind.Ceramic;
            var tone=cu ? Arc : Brass;
            var front=Vector3.back;
            if (old.BuildTicks>0 || u.BuildTicks>0)
            {
                // The real foundation exists only once paid. No silhouette
                // or flare for a free-placement ghost or an approach.
                if (!build || !progress && u.BuildTicks>0) return;
                var tool=Station(view,u,false,front);
                if (!tool.HasValue) return;
                Catch(tool.Value,tone,u.BuildTicks==0 ? 9 : 5,u.BuildTicks==0);
                return;
            }
            bool own=view.Seat==u.Seat;
            var earlier=RidgeAdvance.StudyAt(before,old);
            var current=RidgeAdvance.StudyAt(view,u);
            bool lab=own && earlier.Id>0;
            bool study=lab && current.Id==earlier.Id;
            bool queued=old.Jobs.Length>0 && !old.Jobs[0].Returning;
            bool same=queued && u.Jobs.Length>0 && !u.Jobs[0].Returning && u.Jobs[0].Id==old.Jobs[0].Id;
            bool online=!u.Detail.Offline && u.GridHeld==0;
            bool grid=own && (same || study || u.Kind is Hull.Tower or Hull.Clinic);
            bool switched=grid && (u.GridHeld!=old.GridHeld || u.Detail.Offline!=old.Detail.Offline ||
                u.GridMode!=old.GridMode);
            bool priority=grid && (u.GridMode==1 && old.GridMode!=1 ||
                before.GridPriority!=view.GridPriority && view.GridPriority==
                    (study ? RidgeGrid.Research : same ? RidgeGrid.Production : RidgeGrid.Defence));
            bool link=u.Kind==Hull.Depot && u.FieldStage!=old.FieldStage && u.FieldStage!=0;
            if (switched || link || priority)
            {
                bool running=online && u.FieldStage is not (2 or 4);
                var point=Station(view,u,u.FieldStage!=0,front);
                if (point.HasValue)
                    Catch(point.Value,running ? (priority ? Spark : tone) : Ember,priority ? 5 : 8,running);
                return;
            }
            if (!online) return;
            bool earned=lab && StudyEarned(before,view,earlier.Id);
            if (earned || study && progress && current.Left>0 && current.Left<earlier.Left)
            {
                var fitting=Station(view,u,u.FieldStage==1,front);
                if (fitting.HasValue) Catch(fitting.Value,tone,earned ? 10 : 4,earned);
                return;
            }
            if (!queued) return;
            if (!same)
            {
                if (Released(before,view,old,out var to))
                {
                    var port=Station(view,u,false,to);
                    if (port.HasValue) Catch(port.Value,tone,10,true);
                }
                return;
            }
            if (!progress || u.State!=Work.Train ||
                u.QueueTicks>=old.QueueTicks && u.DeployTicks>=old.DeployTicks) return;
            var join=u.Bay!=0 ? field.AssemblyPoint(u,view.Tick/5) : Station(view,u,false,front);
            if (join.HasValue) Catch(join.Value,tone,6,u.QueueTicks==0,u.Kind is Hull.Hall or Hull.Workshop);
        }

        // Local working stroke, or a pair of opposed catches drawing in to
        // seat a receipt. Short, gravity-bound flecks share the service pool.
        private void Catch(Vector3 at,Color tone,int full,bool closing,bool hanging=false,Quaternion? facing=null)
        {
            int count=Math.Min(Quantity(full),BurstCapacity-weld.particleCount);
            if (count<=0) return;
            Element(weld,at,hanging ? Vector3.back*.49f : Vector3.up*.27f,tone,
                Apparent(at,closing ? .205f : .152f),.126f);
            for (int i=1;i<count;i++)
            {
                float x=((i&1)==0 ? 1 : -1)*(.045f+.032f*((i+1)/2));
                // The front rail on both travelling hoists faces -Z. Shed
                // the hot fragments down and out over its lower lip. Sending
                // these upwards drives the whole stroke back into the beam.
                if (hanging && !closing)
                {
                    var lip=at+new Vector3(x*.35f,-.056f,-.029f);
                    Element(weld,lip,new Vector3(x*9,-1.09f-.12f*i,-.62f-.09f*i),
                        i%3==0 ? Spark : tone,Apparent(at,.083f),.176f+i*.004f);
                    continue;
                }
                var arm=new Vector3(x,.10f+.018f*i,.033f*(i%3-1));
                if (facing.HasValue)
                    arm=facing.Value*new Vector3(arm.x,arm.y,.08f+arm.z);
                Element(weld,closing ? at+arm : at,closing ? -arm*5 : arm*8,
                    i%3==0 ? Spark : tone,Apparent(at,.064f),.145f+i*.004f);
            }
        }
    }
}
