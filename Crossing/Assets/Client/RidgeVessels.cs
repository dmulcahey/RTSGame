#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgeFleetView
    {
        internal void CollectLights(RidgeField.ObserverLights lights)
        {
            foreach(var vessel in live.Values)
            {
                foreach(var lamp in vessel.Lamps) lights.Add(lamp);
                vessel.HideWakeDuringSurvey(lights);
            }
        }

        private static string Kit(Hull kind,bool fs) => kind switch
        {
            Hull.Dock => fs ? "DockFS" : "DockCU",
            Hull.Skimmer => fs ? "Beachcomb" : "Rill",
            Hull.Cutter => fs ? "Sundog" : "Cutwater",
            Hull.Ferry => fs ? "Pilgrim" : "Blueway",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        // The actor can disappear in the very volley being displayed. In
        // that case use the event's position and the authorized last heading,
        // measuring the same sockets on the master without reviving the hull.
        internal Vector3 Fire(DuelView v,Contact c,Vector3 ground,Vector3 aim,float time)
        {
            ground.y=Water;
            aim.y=0;
            var faction=v.FactionOf(c.Seat);
            if(live.TryGetValue(c.Id,out var item) && c.SameSighting(item.Observed) && item.Kind==Hull.Cutter && item.Side==faction)
                return item.Fire(ground,aim,time,v.Tick);
            string key=Kit(Hull.Cutter,faction==Side.FarShore);
            var bearing=RidgeKit.RequirePrefab(key).transform.Find("Bearing").localPosition;
            var muzzle=RidgeKit.RequirePrefab(key+"Gun").transform.Find("Muzzle").localPosition;
            var factor=RidgeKit.Factor(v.Layout.Scale.For(faction,Hull.Cutter));
            bearing=Vector3.Scale(bearing,factor);
            muzzle=Vector3.Scale(muzzle,factor);
            var hull=Quaternion.Euler(0,Heading(v.Layout,c,0),0);
            var pivot=hull*bearing;
            aim-=pivot;
            aim.y=0;
            return ground+pivot+(aim.sqrMagnitude>.0001f ? Quaternion.LookRotation(aim) : hull)*muzzle;
        }

        internal void Riders(DuelView v,RidgeCompany company,RidgeRoles roles)
        {
            // A visible enemy hull never authorizes its guest list.
            foreach(var pair in live)
                if(pair.Value.Kind==Hull.Ferry && pair.Value.ShowCrew)
                    pair.Value.Board(v,pair.Key,company,roles);
        }

        // The plate is solid. Above it, only the authored handrails and
        // posts can occlude a passenger. Cache their triangles once per kit.
        internal static bool RampHit(Ray ray,Matrix4x4 inverse,Bounds rampBounds,Vector3[] guardFaces,out float depth)
        {
            Vector3 direction=inverse.MultiplyVector(ray.direction);
            var local=new Ray(inverse.MultiplyPoint3x4(ray.origin),direction);
            depth=float.PositiveInfinity;
            if(!rampBounds.IntersectRay(local)) return false;
            var plate=rampBounds;
            plate.max=new Vector3(plate.max.x,PlateTop,plate.max.z);
            if(plate.IntersectRay(local,out float hit)) depth=Mathf.Max(0,hit);
            // Two-sided ray / triangle test in the turning hinge frame.
            // A projected rider behind an open rail bay remains pickable.
            for(int i=0;i<guardFaces.Length;i+=3)
            {
                Vector3 u=guardFaces[i+1],v=guardFaces[i+2];
                var p=Vector3.Cross(local.direction,v);
                float det=Vector3.Dot(u,p);
                if(Mathf.Abs(det)<.0000001f) continue;
                var offset=local.origin-guardFaces[i];
                float a=Vector3.Dot(offset,p)/det;
                if(a<0 || a>1) continue;
                var q=Vector3.Cross(offset,u);
                float b=Vector3.Dot(local.direction,q)/det;
                if(b<0 || a+b>1) continue;
                float t=Vector3.Dot(v,q)/det;
                if(t>=0 && t<depth) depth=t;
            }
            if(float.IsPositiveInfinity(depth)) return false;
            depth/=direction.magnitude;
            return true;
        }

        private const float PlateTop=.12f;
        private readonly Dictionary<Mesh,Vector3[]> guards=new();
        private readonly Dictionary<(Mesh,Mesh,Vector3),RidgeRampSupport> receivers=new();

        private Vector3[] GuardFaces(Mesh mesh)
        {
            if(guards.TryGetValue(mesh,out var faces)) return faces;
            var vertices=mesh.vertices;
            var indices=mesh.triangles;
            var parts=new List<Vector3>();
            for(int i=0;i<indices.Length;i+=3)
            {
                var a=vertices[indices[i]];
                var b=vertices[indices[i+1]];
                var c=vertices[indices[i+2]];
                if(a.y<=PlateTop && b.y<=PlateTop && c.y<=PlateTop) continue;
                parts.Add(a);
                parts.Add(b-a);
                parts.Add(c-a);
            }
            return guards[mesh]=parts.ToArray();
        }

        // A first observation never replays an earlier boarding.
        private struct CrossingStep
        {
            internal float Distance;
            internal Vector4 Contact, Flight;
            internal Vector3 Position;
            internal float Yaw, Weight;
        }


        private (int Host,int Id)[] leads=Array.Empty<(int,int)>();

        private static bool AboardLead(RidgeMotion motion,int seat,int host,int id,out RidgeMotion.Pose pose)
        {
            if(!motion.Rider(host,id,out pose) || pose.Kind!=Hull.Lead || pose.Seat!=seat) return false;
            ref readonly var ship=ref motion[host];
            pose.Position=ship.Position+ship.Rotation*pose.Position;
            pose.Heading+=ship.Heading;
            return true;
        }

        // The lead uses its existing articulated rig before the hull pass.
        // The cached IDs are only lookup hints. Motion requires this report's
        // authorized rider and host on every frame, including an observer cut.
        internal bool LeadPose(DuelView v,RidgeMotion motion,int seat,out int id,out RidgeMotion.Pose pose)
        {
            if(leads.Length!=v.SeatCount) leads=new (int,int)[v.SeatCount];
            ref var cached=ref leads[seat];
            int walking=id=motion.Lead(seat);
            if(walking!=0)
            {
                cached=default;
                pose=motion[walking];
                return true;
            }
            if(cached.Id>0 && AboardLead(motion,seat,cached.Host,cached.Id,out pose)) { id=cached.Id; return true; }
            foreach(var rider in v.Residents)
                if(rider.Kind==Hull.Lead && AboardLead(motion,seat,rider.Host,rider.Id,out pose))
                {
                    cached=(rider.Host,rider.Id);
                    id=rider.Id;
                    return true;
                }
            cached=default;
            pose=default;
            return false;
        }

        private sealed partial class Display
        {
            internal readonly Hull Kind;
            internal readonly Side Side;
            private readonly RidgeScaleSnapshot scale;
            internal readonly Transform Root;
            internal Vector3 DamagePoint => condition.Point;
            internal Contact? Observed { get; private set; }
            internal bool ShowCrew { get; private set; }
            internal bool Deployed { get; private set; }
            private readonly Transform shell;
            private readonly TerminalLights? terminalLights;
            private readonly RidgeCondition condition;
            private readonly Transform? commissioning;
            internal Light[] Lamps { get; private set; }=Array.Empty<Light>();
            private readonly Vector3 loadFoot;
            private readonly Transform? hinge, cargo, wetLoad, mouth, discharge, bearing, gun, left, right;
            private readonly RidgeActorKey[] aboard=Array.Empty<RidgeActorKey>();
            private readonly Wake? wake;
            internal void HideWakeDuringSurvey(RidgeField.ObserverLights observer) =>
                wake?.Collect(observer);
            private readonly Bounds rampBounds;
            private readonly RidgeRampSupport.Deck? receiver;
            private readonly Vector3[] guardFaces=Array.Empty<Vector3>();
            private readonly CrossingStep[] crossing=Array.Empty<CrossingStep>();
            private float clock=-1,drain=-1,shot=-1;
            private Vector3 lastPosition;
            private int previousLoad,shotTick=-1;
            private bool alternate;

            internal Display(RidgeFleetView fleet,Hull kind,Side faction)
            {
                Kind=kind;
                Side=faction;
                scale=fleet.scale;
                var works=fleet.works;
                bool fs=faction==Crossing.Side.FarShore;
                string key=Kit(kind,fs);
                Root=Child(fleet.root,key+" | observed");
                Show(Root,false);
                float offset=kind==Hull.Dock ? .001f*RidgePier.For(scale).Offset : 0;
                shell=RidgeKit.Place(Root,key,Vector3.back*offset,
                    kind==Hull.Dock && !fs ? fleet.TerminalFinish() : works);
                var size=scale.For(faction,kind);
                shell.localScale=Vector3.Scale(shell.localScale,RidgeKit.Factor(size));
                if(kind==Hull.Ferry) shell.localPosition+=Vector3.up*(Deck*(1-size.ScaleY));
                condition=new RidgeCondition(shell,faction);
                if(kind==Hull.Dock && !fs) terminalLights=new TerminalLights(fleet,shell);
                // Separate linked LOD groups, with identical reference bounds
                // on the exported opaque shell and its actual transparent panes.
                if(!fs) RidgeGlass.Place(shell,kind==Hull.Dock ? "DockGlassCU" : key+"Glass");
                if(kind==Hull.Dock)
                {
                    commissioning=Child(Root,"Quay delivery");
                    commissioning.localPosition=shell.localPosition;
                    commissioning.localScale=RidgeKit.Factor(size);
                    // Leave the central loading lane clear while building.
                    for(int sign=-1;sign<=1;sign+=2)
                    {
                        var rack=RidgeKit.Place(commissioning,"FreightRack",Rack(sign),works);
                        var frame=rack.GetComponentInChildren<MeshFilter>(true);
                        rack.localPosition-=Vector3.up*frame.sharedMesh.bounds.min.y;
                    }
                    return;
                }
                if(kind==Hull.Ferry)
                {
                    hinge=RidgeKit.Place(Socket(shell,"Ramp"),key+"Ramp",Vector3.zero,works);
                    var mesh=hinge.GetComponentInChildren<MeshFilter>(true).sharedMesh;
                    rampBounds=mesh.bounds;
                    guardFaces=fleet.GuardFaces(mesh);
                    receiver=new RidgeRampSupport.Deck(shell,hinge,fleet.receivers);
                    const int authored=4;
                    aboard=new RidgeActorKey[RidgeGangway.Stations];
                    crossing=new CrossingStep[aboard.Length];
                    for(int i=0;i<aboard.Length;i++)
                    {
                        var seat=i<authored ? Socket(shell,"Seat"+i) : Child(shell,"Seat"+i);
                        // The four hand-authored sockets and the two
                        // auxiliary rows share the simulation's layout.
                        // Express world mm once in the scaled shell.
                        var point=RidgeGangway.Station(size,i);
                        seat.localPosition=new Vector3(.001f*point.X/shell.localScale.x,
                            Deck,.001f*point.Z/shell.localScale.z);
                    }
                }
                if(kind==Hull.Skimmer)
                {
                    hinge=RidgeKit.Place(Socket(shell,"Intake"),fs ? "BeachcombRake" : "RillArm",Vector3.zero,works);
                    mouth=Socket(hinge,"Mouth");
                    discharge=Socket(shell,"Discharge");
                    cargo=RidgeKit.Place(Socket(shell,"Cargo"),fs ? "BeachcombOre" : "MarineOre",Vector3.zero,works);
                    loadFoot=fs ? Socket(cargo,"Foot").localPosition : Vector3.down*.394f;
                    if(fs) wetLoad=RidgeKit.Place(hinge,"BeachcombCatch",Vector3.zero,works);
                }
                if(kind==Hull.Cutter)
                {
                    bearing=Socket(shell,"Bearing");
                    gun=RidgeKit.Place(bearing,key+"Gun",Vector3.zero,works);
                    left=Socket(gun,"Muzzle");
                    if(!fs) right=Socket(gun,"MuzzleB");
                }
                wake=new Wake(shell,fleet.spray,kind,fs,scale,fleet.settings);
            }

            // Capture the three opaque levels before the independent glass
            // is attached. Completion and pool return switch shared finishes
            // once, without replacing the damage property block.
            private sealed class TerminalLights
            {
                private readonly RidgeFleetView fleet;
                private readonly MeshRenderer[] skins;
                private bool lit;

                internal TerminalLights(RidgeFleetView fleet,Transform shell)
                {
                    this.fleet=fleet;
                    skins=shell.GetComponentsInChildren<MeshRenderer>(true);
                }

                internal void Set(bool on)
                {
                    if (lit==on) return;
                    lit=on;
                    var finish=fleet.TerminalFinish(on);
                    foreach (var skin in skins) skin.sharedMaterial=finish;
                }
            }

            private static Light Spot(Transform mount,Quaternion aim,float range,float intensity)
            {
                mount.localRotation=aim;
                var lamp=mount.gameObject.AddComponent<Light>();
                lamp.type=LightType.Spot;
                lamp.spotAngle=109;
                lamp.innerSpotAngle=60;
                lamp.range=range;
                lamp.intensity=intensity;
                lamp.color=new Color(1,.69f,.38f);
                lamp.shadows=LightShadows.None;
                return lamp;
            }

            private Light PierLamp(string name)
            {
                // Both kits put a white-hot drum over the apron. Aim its
                // short throw down and out across the wet lip to the slip.
                // The socket itself also locates hits and must not rotate.
                var post=Socket(shell,name);
                return Spot(Child(post,"Apron light"),
                    Quaternion.Euler(62,47*Mathf.Sign(post.localPosition.x),0),3.95f,
                    Side==Crossing.Side.Custodians ? 4.4f : 2.85f);
            }

            private Light HallStrip(Vector3 centre,float pitch,float range,float intensity)
            {
                var strip=Child(shell,"Terminal downlight");
                strip.localPosition=centre;
                return Spot(strip,Quaternion.Euler(pitch,180,0),range,intensity);
            }

            private Light RailLamp(int side,float station)
            {
                // Centre of the amber drum on the CU guardrail. Aim across
                // the walk even on a non-uniformly scaled pier. The short
                // spill stops above the tide, including the swell crest.
                var fitting=Child(shell,"Rail light");
                var lens=new Vector3(side*7.918f,1.82f,station);
                fitting.localPosition=lens;
                var toe=new Vector3(side*6.96f,Deck,station);
                var aim=Vector3.Scale(toe-lens,shell.localScale);
                float range=Mathf.Min(1.64f,(lens.y-.18f)*shell.localScale.y);
                return Spot(fitting,Quaternion.LookRotation(aim),range,4.4f);
            }

            private Light[] Install()
            {
                var door=Spot(Socket(shell,"WorkLight"),Quaternion.Euler(83,0,0),4.85f,
                    Side==Crossing.Side.Custodians ? 24f : 9.8f);
                var port=PierLamp("PortLamp");
                var starboard=PierLamp("StarboardLamp");
                if(Side!=Crossing.Side.Custodians) return new[] { door,port,starboard };

                // DockCU master metres. Each glazed waiting room has a lit
                // cove. The third transverse fitting faces the land entrance.
                // Neither the waterside lamps nor the sun can light that bay.
                Light Cove(int side) => HallStrip(new Vector3(side*6.42f,3.114f,-4.112f),65,4.03f,22f);
                return new[] { door,port,starboard,Cove(-1),Cove(1),
                    HallStrip(new Vector3(0,4.426f,-7.30f),73,5.85f,38),
                    RailLamp(-1,4.142f),RailLamp(1,4.142f),
                    RailLamp(-1,16.028f),RailLamp(1,16.028f) };
            }

            private void Illuminate(bool on)
            {
                // Install once on first completion. No loading, inventory
                // or power inference. Hide and survey use this same set.
                terminalLights?.Set(on);
                if(on && Lamps.Length==0) Lamps=Install();
                foreach(var lamp in Lamps) if(lamp.enabled!=on) lamp.enabled=on;
            }

            internal void Hide()
            {
                Observed=null;
                Illuminate(false);
                condition.Clear();
                wake?.Clear();
                Show(Root,false);
                lastPosition=default;
                clock=shot=drain=-1;
                shotTick=-1;
                if(bearing!=null)
                {
                    bearing.localRotation=Quaternion.identity;
                    gun!.localPosition=Vector3.zero;
                }
                alternate=Deployed=ShowCrew=false;
                Array.Clear(crossing,0,crossing.Length);
                previousLoad=0;
                Array.Clear(aboard,0,aboard.Length);
            }

            internal void Present(DuelView v,Contact c,RidgeMotion motion,DuelView? previous)
            {
                Observed=c;
                ShowCrew=v.Reports(c);
                ref readonly var pose=ref motion[c.Id];
                Root.SetPositionAndRotation(pose.Position,pose.Rotation);
                condition.Show(c);
                if(Kind==Hull.Dock)
                {
                    bool complete=c.BuildTicks==0;
                    bool assembled=Assembled(c);
                    Show(commissioning!,!assembled);
                    Show(shell,assembled);
                    Illuminate(complete);
                    Show(Root,true);
                    return;
                }
                float now=motion.Seconds;
                float dt=clock<0 ? 0 : Mathf.Max(0,now-clock);
                Vector3 delta=clock<0 ? Vector3.zero : pose.Position-lastPosition;
                bool aligned=(Centre(v.Layout,c)-pose.Position).sqrMagnitude<.000004f;
                bool digging=false,draining=false;
                bool receipt=false;
                if(Kind==Hull.Ferry)
                {
                    Deployed=pose.RampPitch==0 && Landed(v,c,pose.Position,pose.Rotation);
                    hinge!.localRotation=Quaternion.Euler(pose.RampPitch,0,0);
                    if(ShowCrew) StoredCrew(v,c,motion);
                }
                if(Kind==Hull.Skimmer)
                {
                    bool reported=v.Reports(c);
                    int amount=reported ? c.Cargo : 0;
                    receipt=reported && previousLoad>0 && amount==0 && Receiving(v,c);
                    digging=reported && aligned && pose.Weight==0 && c.State==Work.Gather && c.WorkTicks>0;
                    if(clock>=0 && amount>previousLoad) drain=now;
                    draining=!digging && amount>0 && drain>=0 && now-drain<.58f;
                    float pitch=digging ? 24 : draining ? (wetLoad!=null ? -2 : -10) : 0;
                    if(wetLoad!=null) Show(wetLoad,draining);
                    hinge!.localRotation=Quaternion.Euler(pitch,0,0);
                    Show(cargo!,amount>0);
                    // The authored heap is one standard load. A later yield
                    // tune cannot shrink a load already aboard. Keep its foot
                    // at the same depth inside the hopper for partial loads.
                    if(amount>0 && (clock<0 || amount!=previousLoad))
                    {
                        float fill=Mathf.Clamp01(amount/(float)RidgeConfig.Standard.SkimmerLoad);
                        float scale=Mathf.Lerp(.53f,1,fill);
                        cargo!.localScale=Vector3.one*scale;
                        cargo.localPosition=loadFoot*(1-scale);
                    }
                    previousLoad=amount;
                }
                if(Kind==Hull.Cutter)
                {
                    // The clock can catch up while the firing report is
                    // held. Keep both the sampled bearing and muzzle fixed.
                    if(shotTick==v.Tick) shot=now;
                    else if(shot>=0 && (v.Winner>=0 || v.Paused && previous?.Tick==v.Tick)) shot+=dt;
                    else
                    {
                        // A paused single-step advances the stroke by one tick.
                        // Discard any interpolation backlog paid on that step.
                        if(shot>=0 && v.Paused && previous!=null)
                            shot+=Mathf.Max(0,dt-(v.Tick-previous.Tick)/(float)Duel.Rate);
                        int target=c.FiringAt>0 ? c.FiringAt : c.AttackId;
                        if(target>0 && motion.Visible(target)) Traverse(motion[target].Position-pose.Position);
                        else if(shot<0 || now-shot>Recovery) bearing!.localRotation=Quaternion.identity;
                        gun!.localPosition=Vector3.back*Recoil(now-shot);
                    }
                }
                Show(Root,true);
                wake!.Advance(dt,delta,mouth,digging,draining);
                if(receipt) wake.Receipt(discharge!);
                clock=now;
                lastPosition=pose.Position;
            }

            // Test the moving plate in its own frame. Never retain a horizontal
            // pick volume across the water after the lip has left the bank.
            internal bool RampHit(Ray ray,out float depth,RidgeSelection.History? save)
            {
                var inverse=hinge!.worldToLocalMatrix;
                if(save==null) return RidgeFleetView.RampHit(ray,inverse,rampBounds,guardFaces,out depth);
                save.Ramp(inverse,rampBounds,guardFaces);
                depth=float.PositiveInfinity;
                return false;
            }

            private static bool Receiving(DuelView v,Contact boat)
            {
                // A receipt and the first step clear of the slip may be in
                // one snapshot. Use a short tolerance on the occupied axis,
                // never an order, a rig animation or a remembered structure.
                var coast=v.Layout.Coast;
                foreach(var dock in v.Contacts)
                {
                    if(dock.Kind!=Hull.Dock || dock.Seat!=boat.Seat || dock.BuildTicks!=0 ||
                        dock.Health<=0 || !coast.TryDock(dock.X,dock.Y,out var site,heading:dock.Heading)) continue;
                    if(Math.Abs(site.Across(boat.X,boat.Y))<=2 &&
                       Math.Abs(site.Along(boat.X,boat.Y)-site.Pier.BerthDistance)<=1001) return true;
                }
                return false;
            }

            private void Traverse(Vector3 direction)
            {
                direction-=bearing!.position-Root.position;
                direction.y=0;
                if(direction.sqrMagnitude>.0001f) bearing.rotation=Quaternion.LookRotation(direction);
            }

            private const float Recovery=.16f;
            private static float Recoil(float age)
            {
                const float peak=1f/Duel.Rate;
                float phase=age<peak ? age/peak : (Recovery-age)/(Recovery-peak);
                return Mathf.SmoothStep(0,.11f,phase);
            }

            internal Vector3 Fire(Vector3 ground,Vector3 aim,float time,int tick)
            {
                Traverse(aim);
                shot=time;
                shotTick=tick;
                gun!.localPosition=Vector3.zero;
                var muzzle=alternate && right!=null ? right : left!;
                alternate=!alternate;
                // Use the awarded shot position, even if the incoming frame
                // delivered several separate events between visual samples.
                return muzzle.position+(ground-Root.position);
            }

            // Carry the ordinary movement pose through boarding and release.
            private void StoredCrew(DuelView v,Contact ship,RidgeMotion motion)
            {
                Array.Clear(aboard,0,aboard.Length);
                foreach(var rider in v.Residents)
                {
                    int slot=rider.DeckSlot-1;
                    if(rider.Host!=ship.Id || rider.Kind==Hull.Lead || (uint)slot>=aboard.Length ||
                        !motion.Rider(ship.Id,rider.Id,out var pose)) continue;
                    aboard[slot]=RidgeActorKey.Passenger(v,rider);
                    crossing[slot]=new CrossingStep {
                        Position=pose.Position,Yaw=pose.Heading,Distance=pose.Travel,
                        Weight=pose.Weight,Contact=pose.ContactPlane,Flight=pose.Flight
                    };
                }
            }

            internal void Board(DuelView v,int host,RidgeCompany company,RidgeRoles roles)
            {
                foreach(var r in v.Residents)
                {
                    if(r.Host!=host || r.Health<=0) continue;
                    var key=RidgeActorKey.Passenger(v,r);
                    int slot=Array.IndexOf(aboard,key);
                    if(slot<0) continue;
                    ref readonly var step=ref crossing[slot];
                    Vector3 position=Root.TransformPoint(step.Position);
                    Quaternion heading=shell.rotation*Quaternion.Euler(0,step.Yaw,0);
                    float weight=step.Weight;
                    var deck = roles.Aboard(key,position,heading,step.Distance,weight);
                    company.Add(key,position,heading,step.Distance,weight,deck,
                        step.Contact,step.Flight,
                        loss:RidgeCondition.Loss(r.Health,r.Maximum),snapshot:scale);
                }
                if(receiver!=null && (Deployed || v.Residents.Length>0))
                    company.Ground(receiver,shell.worldToLocalMatrix,Deployed);
            }
        }
    }
}
