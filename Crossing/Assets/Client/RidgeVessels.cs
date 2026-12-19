#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgeFleetView
    {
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
            var faction=c.Seat==v.Seat ? v.Own : v.Rival;
            if(live.TryGetValue(c.Id,out var item) && item.Kind==Hull.Cutter && item.Side==faction)
                return item.Fire(ground,aim,time,v.Tick);
            string key=Kit(Hull.Cutter,faction==Side.FarShore);
            var bearing=RidgeKit.RequirePrefab(key).transform.Find("Bearing").localPosition;
            var muzzle=RidgeKit.RequirePrefab(key+"Gun").transform.Find("Muzzle").localPosition;
            if(v.Layout.WorldScale)
            {
                var factor=RidgeKit.Factor(RidgeScale.For(faction,Hull.Cutter));
                bearing=Vector3.Scale(bearing,factor);
                muzzle=Vector3.Scale(muzzle,factor);
            }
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
        private const float PlateTop=.12f;
        private readonly Dictionary<Mesh,Vector3[]> guards=new();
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
            internal float Speed, Distance, Turn;
            internal int Swaps,FromTick,ToTick,FromProgress,ToProgress;
            internal Vector4 Contact, Flight;
            internal Vector3 Position;
            internal float Yaw, Weight;
            internal bool Ready;
        }


        // The same station, tread height and clock serve all five rider
        // rigs. A seek or first report starts at the observed distance.
        private static void WalkStored(ref CrossingStep step,DuelView v,Resident rider,Side side,
            RidgeMotion motion,bool fresh,float heel,float lip,float dt,float lintelStride)
        {
            fresh|=step.ToTick>v.Tick || motion.NewSession;
            if(fresh)
            {
                step=new CrossingStep { Ready=true,FromTick=v.Tick,ToTick=v.Tick,
                    FromProgress=rider.Ramp,ToProgress=rider.Ramp };
            }
            else if(step.ToTick!=v.Tick)
            {
                step.FromTick=step.ToTick;
                step.FromProgress=step.ToProgress;
                step.ToTick=v.Tick;
                step.ToProgress=rider.Ramp;
            }
            float blend=step.FromTick==step.ToTick || v.Paused || v.Winner>=0 ? 1 :
                Mathf.InverseLerp(step.FromTick,step.ToTick,motion.Seconds*Duel.Rate);
            int distance=Mathf.RoundToInt(Mathf.Lerp(step.FromProgress,step.ToProgress,blend));
            var p=RidgeGangway.Point(side,rider.DeckSlot-1,distance);
            float z=p.Z*.001f;
            float tread=.044f*Mathf.Clamp01((z-heel+.18f)/.26f)*Mathf.Clamp01((lip-z+.15f)/.45f);
            var next=new Vector3(p.X*.001f,Deck+tread,z);
            if(!fresh && dt>0 && !v.Paused && v.Winner<0)
            {
                Vector3 delta=next-step.Position;
                step.Distance+=delta.z;
                step.Weight=delta.sqrMagnitude>.000001f ? 1 : 0;
                var rig=rider.Kind==Hull.Lead ?
                    (side==Side.FarShore ? RidgeMotion.Rig.Lintel : RidgeMotion.Rig.Carrier) :
                    RidgeCompany.Armoured(rider.Kind,side) ? RidgeMotion.Rig.Heavy : RidgeMotion.Rig.Light;
                RidgeMotion.Plant(ref step.Contact,ref step.Flight,ref step.Swaps,delta,0,0,dt,
                    rider.Id,rig,lintelStride,kind:rider.Kind,side:side,worldScale:true);
            }
            step.Position=next;
        }

        private struct LeadRider
        {
            internal int Id,Host;
            internal CrossingStep Step;
        }

        private readonly LeadRider[] leads=new LeadRider[RidgeMap.Players];

        // The lead uses its existing articulated rig before the hull pass.
        // Only a current owner or Watch manifest can expose that rig.
        internal bool LeadPose(DuelView v,RidgeMotion motion,int seat,float dt,float lintelStride,
            out RidgeMotion.Pose pose)
        {
            ref var cached=ref leads[seat];
            int walking=motion.Lead(seat);
            if(walking!=0)
            {
                cached=default;
                pose=motion[walking];
                return true;
            }
            if(v.Layout.WorldScale)
                foreach(var rider in v.Residents)
                {
                    if(rider.Kind!=Hull.Lead || rider.Health<=0 || rider.DeckSlot<=0 ||
                        !motion.Visible(rider.Host)) continue;
                    ref readonly var ship=ref motion[rider.Host];
                    if(ship.Kind!=Hull.Ferry || ship.Seat!=seat) continue;
                    var size=RidgeScale.For(ship.Faction,Hull.Ferry);
                    float heel=(size.SourceDepth*.0005f-RidgeGangway.Inset*.001f)*size.ScaleZ;
                    bool fresh=cached.Id!=rider.Id || cached.Host!=rider.Host;
                    float lip=heel+RidgeGangway.PlateLength*.001f*size.ScaleZ;
                    WalkStored(ref cached.Step,v,rider,ship.Faction,motion,fresh,heel,lip,dt,lintelStride);
                    cached.Id=rider.Id;
                    cached.Host=rider.Host;
                    ref var step=ref cached.Step;
                    pose=new RidgeMotion.Pose {
                        Position=ship.Position+ship.Rotation*step.Position,
                        Heading=ship.Heading,Seat=seat,Kind=Hull.Lead,Faction=ship.Faction,
                        Travel=step.Distance,Weight=step.Weight,ContactPlane=step.Contact,Flight=step.Flight,
                        Damage=RidgeCondition.Loss(rider.Health,rider.Maximum)
                    };
                    return true;
                }
            cached=default;
            pose=default;
            return false;
        }

        private sealed class Display
        {
            internal readonly Hull Kind;
            internal readonly Side Side;
            internal readonly bool WorldScale;
            internal readonly Transform Root;
            internal Vector3 DamagePoint => condition.Point;
            internal int Owner { get; private set; }
            internal bool ShowCrew { get; private set; }
            internal bool Deployed { get; private set; }
            private readonly Transform shell;
            private readonly RidgeCondition condition;
            private readonly Transform? commissioning, personnel;
            private readonly RidgeWaterfront? staff;
            private readonly Light? lamp;
            private readonly Vector3 loadFoot;
            private readonly Transform? hinge, cargo, wetLoad, mouth, discharge, bearing, gun, left, right;
            private readonly Transform[] seats=Array.Empty<Transform>();
            private readonly int[] aboard=Array.Empty<int>();
            private readonly Wake? wake;
            private readonly Bounds rampBounds;
            private readonly Vector3[] guardFaces=Array.Empty<Vector3>();
            private readonly CrossingStep[] crossing=Array.Empty<CrossingStep>();
            private readonly Exit[] exits=Array.Empty<Exit>();
            private float clock=-1,drain=-1,shot=-1;
            private Vector3 lastPosition;
            private int previousLoad,shotTick=-1;
            private bool alternate;

            internal Display(RidgeFleetView fleet,Hull kind,Side faction,bool worldScale)
            {
                Kind=kind;
                Side=faction;
                WorldScale=worldScale;
                var works=fleet.works;
                bool fs=faction==Crossing.Side.FarShore;
                string key=Kit(kind,fs);
                Root=Child(fleet.root,key+" | observed");
                Show(Root,false);
                float offset=kind==Hull.Dock ? .001f*RidgePier.For(worldScale).Offset : 0;
                shell=RidgeKit.Place(Root,key,Vector3.back*offset,works);
                if(worldScale)
                {
                    var size=RidgeScale.For(faction,kind);
                    shell.localScale=Vector3.Scale(shell.localScale,RidgeKit.Factor(size));
                    if(kind==Hull.Ferry) shell.localPosition+=Vector3.up*(Deck*(1-size.ScaleY));
                }
                condition=new RidgeCondition(shell,faction);
                // Separate linked LOD groups, with identical reference bounds
                // on the exported opaque shell and its actual transparent panes.
                if(!fs) RidgeGlass.Place(shell,kind==Hull.Dock ? "DockGlassCU" : key+"Glass");
                if(kind==Hull.Dock)
                {
                    commissioning=Child(Root,"Quay delivery");
                    commissioning.localPosition=shell.localPosition;
                    if(worldScale) commissioning.localScale=RidgeKit.Factor(RidgeScale.For(faction,kind));
                    // Leave the central loading lane clear while building.
                    for(int sign=-1;sign<=1;sign+=2)
                    {
                        var rack=RidgeKit.Place(commissioning,"FreightRack",Rack(sign),works);
                        var frame=rack.GetComponentInChildren<MeshFilter>(true);
                        rack.localPosition-=Vector3.up*frame.sharedMesh.bounds.min.y;
                    }
                    if(!fs)
                    {
                        // CU-N01 threshold clerks. FS-N01 is an unattended
                        // machine shop. Never put a human shift on its apron.
                        personnel=Child(shell,"Checking the transfer");
                        var shift=new ValleyMesh();
                        RidgeWaterfront.LandingShift(shift);
                        shift.PlaceChildren(personnel,works);
                        staff=personnel.GetComponent<RidgeWaterfront>();
                    }
                    var lampPost=Socket(shell,"WorkLight");
                    lampPost.localRotation=Quaternion.Euler(83,0,0);
                    lamp=lampPost.gameObject.AddComponent<Light>();
                    lamp.type=LightType.Spot;
                    lamp.spotAngle=109;
                    lamp.innerSpotAngle=60;
                    lamp.range=4.85f;
                    lamp.intensity=9.8f;
                    lamp.color=new Color(1,.69f,.38f);
                    lamp.shadows=LightShadows.None;
                    return;
                }
                if(kind==Hull.Ferry)
                {
                    hinge=RidgeKit.Place(Socket(shell,"Ramp"),key+"Ramp",Vector3.zero,works);
                    var mesh=hinge.GetComponentInChildren<MeshFilter>(true).sharedMesh;
                    rampBounds=mesh.bounds;
                    guardFaces=fleet.GuardFaces(mesh);
                    const int authored=4;
                    seats=new Transform[worldScale ? RidgeGangway.Stations : authored];
                    aboard=new int[seats.Length];
                    crossing=new CrossingStep[aboard.Length];
                    exits=new Exit[seats.Length];
                    for(int i=0;i<seats.Length;i++)
                    {
                        seats[i]=i<authored ? Socket(shell,"Seat"+i) : Child(shell,"Seat"+i);
                        if(worldScale)
                        {
                            // The four hand-authored sockets and the two
                            // auxiliary rows share the simulation's layout.
                            // Express world mm once in the scaled shell.
                            var point=RidgeGangway.Station(faction,i);
                            seats[i].localPosition=new Vector3(.001f*point.X/shell.localScale.x,
                                Deck,.001f*point.Z/shell.localScale.z);
                        }
                        exits[i]=new Exit();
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
                wake=new Wake(shell,fleet.spray,kind,fs,worldScale);
            }

            internal void Hide()
            {
                condition.Clear();
                wake?.Clear();
                Show(Root,false);
                clock=shot=drain=-1;
                shotTick=-1;
                alternate=Deployed=ShowCrew=false;
                Array.Clear(crossing,0,crossing.Length);
                foreach(var exit in exits) exit.Id=0;
                previousLoad=0;
                Array.Clear(aboard,0,aboard.Length);
            }

            internal void Present(DuelView v,Contact c,RidgeMotion motion,DuelView? previous)
            {
                Owner=c.Seat;
                ShowCrew=v.Reports(c);
                ref readonly var pose=ref motion[c.Id];
                Root.SetPositionAndRotation(pose.Position,pose.Rotation);
                condition.Show(c);
                if(Kind==Hull.Dock)
                {
                    bool complete=c.BuildTicks==0;
                    bool assembled=Assembled(v,c);
                    Show(commissioning!,!assembled);
                    Show(shell,assembled);
                    if(lamp!=null) lamp.enabled=complete;
                    if(personnel!=null) Show(personnel,complete);
                    if(staff!=null) staff.enabled=complete;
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
                    if(ShowCrew)
                    {
                        float elapsed=clock<0 || v.Paused || v.Winner>=0 ? 0 : dt;
                        if(WorldScale) StoredCrew(v,c,motion,elapsed);
                        else SeatCrew(v,c,previous,motion,elapsed);
                    }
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
                        float fill=Mathf.Clamp01(amount/(float)RidgeConfig.Default.SkimmerLoad);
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
            internal bool RampHit(Ray ray,out float depth)
            {
                var part=hinge!;
                Vector3 direction=part.InverseTransformVector(ray.direction);
                var local=new Ray(part.InverseTransformPoint(ray.origin),direction);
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

            private static bool Receiving(DuelView v,Contact boat)
            {
                // A receipt and the first step clear of the slip may be in
                // one snapshot. Use a short tolerance on the occupied axis,
                // never an order, a rig animation or a remembered structure.
                if(v.Layout.Coast is not RidgeCoast coast) return false;
                foreach(var dock in v.Units)
                {
                    if(dock.Kind!=Hull.Dock || dock.Seat!=boat.Seat || dock.BuildTicks!=0 ||
                        dock.Health<=0 || !coast.TryDock(dock.X,dock.Y,out var site,heading:dock.Heading)) continue;
                    var p=site.Berth;
                    int dx=boat.X-p.X, dy=boat.Y-p.Y;
                    if(site.WorldScale)
                    {
                        if(Math.Abs(site.Across(boat.X,boat.Y))<=2 &&
                           Math.Abs(site.Along(boat.X,boat.Y)-site.Pier.BerthDistance)<=1001) return true;
                        continue;
                    }
                    if(Math.Abs(dx*site.DY-dy*site.DX)<=1 &&
                        Math.Abs(dx*site.DX+dy*site.DY)<=1000) return true;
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

            private sealed class Exit
            {
                internal int Id, Tick, Health, TargetX, TargetY;
                internal Hull Kind;
                internal CrossingStep Step;
                internal readonly RidgeMotion.Passenger Passenger=new();
            }

            private const float Landing=(RidgeCoast.FerryDistance+RidgeCoast.StepDistance)*.001f;

            // Use the same heel, grip bars and bevel for both directions.
            private Vector3 OnRamp(int slot,float z)
            {
                float heel=hinge!.parent.localPosition.z;
                float lip=heel+rampBounds.max.z;
                float t=Mathf.Clamp01((Landing-z)/(Landing-heel));
                float tread=.044f*Mathf.Clamp01((z-heel+.18f)/.26f)*Mathf.Clamp01((lip-z+.15f)/.45f);
                return new Vector3(seats[slot].localPosition.x*t*t*(3-2*t),Deck+tread,z);
            }

            private void Plant(ref CrossingStep step,Vector3 delta,float before,float dt,Hull kind,int id)
            {
                var rig=RidgeCompany.Armoured(kind,Side) ? RidgeMotion.Rig.Heavy : RidgeMotion.Rig.Light;
                RidgeMotion.Plant(ref step.Contact,ref step.Flight,ref step.Swaps,delta,before,step.Yaw,dt,id,rig,
                    kind:kind,side:Side,worldScale:WorldScale);
            }

            // A scaled match already owns the transfer. Interpolate the two
            // presented distances only. A pause, first observation or seek
            // adopts the reported position without reconstructing old orders.
            private void StoredCrew(DuelView v,Contact ship,RidgeMotion motion,float dt)
            {
                int occupied=0;
                foreach(var rider in v.Residents)
                {
                    int slot=rider.DeckSlot-1;
                    if(rider.Host!=ship.Id || rider.Health<=0 || (uint)slot>=aboard.Length ||
                       rider.Kind is not (Hull.Worker or Hull.Patrol or Hull.Heavy or Hull.Scout)) continue;
                    occupied|=1<<slot;
                    ref var step=ref crossing[slot];
                    float heel=hinge!.parent.localPosition.z*shell.localScale.z;
                    float lip=heel+rampBounds.max.z*shell.localScale.z;
                    WalkStored(ref step,v,rider,Side,motion,aboard[slot]!=rider.Id,heel,lip,dt,0);
                    aboard[slot]=rider.Id;
                }
                for(int i=0;i<aboard.Length;i++)
                    if((occupied & (1<<i))==0) { aboard[i]=0; crossing[i]=default; }
            }

            private void Walk(ref CrossingStep step,Vector3 next,float dt,Hull kind,int id)
            {
                if(dt<=0) return;
                var delta=next-step.Position;
                float before=step.Yaw;
                step.Weight=delta.sqrMagnitude>.000001f ? 1 : 0;
                if(step.Weight>0) step.Yaw=Mathf.Atan2(delta.x,delta.z)*Mathf.Rad2Deg;
                step.Position=next;
                step.Distance+=delta.magnitude;
                Plant(ref step,delta,before,dt,kind,id);
            }

            private void Release(DuelView v,Contact ship,int slot,DuelView? prior)
            {
                // The resident is gone. Only the *same* healthy, authorized
                // actor at this landing can inherit its last displayed pose.
                if(prior==null || !RidgeOrders.AtRamp(v,ship,out var shore)) return;
                int id=aboard[slot];
                foreach(var r in prior.Residents)
                {
                    if(r.Id!=id || r.Host!=ship.Id) continue;
                    foreach(var unit in v.Units)
                    {
                        if(unit.Id!=id || unit.Kind!=r.Kind || unit.Seat!=Owner || unit.Health!=r.Health) continue;
                        var p=shore.Landing;
                        int dx=unit.TargetX-p.X,dy=unit.TargetY-p.Y;
                        // Accept the short automatic clearance, never follow
                        // a new march order as if it were part of the ramp.
                        int clearance=Duel.Gap(Hull.Lead,r.Kind)+2;
                        if(dx*shore.DX+dy*shore.DY>0 || (long)dx*dx+(long)dy*dy>(long)clearance*clearance) return;
                        var exit=exits[slot];
                        exit.Id=id;
                        exit.Tick=v.Tick;
                        exit.Kind=r.Kind;
                        exit.Health=r.Health;
                        exit.TargetX=unit.TargetX;
                        exit.TargetY=unit.TargetY;
                        exit.Step=crossing[slot];
                        if(!exit.Step.Ready && exit.Step.Speed==0) exit.Step.Position=seats[slot].localPosition;
                        return;
                    }
                }
            }

            private void Discharge(DuelView v,Contact ship,RidgeMotion motion,float dt)
            {
                for(int slot=0;slot<exits.Length;slot++)
                {
                    var exit=exits[slot];
                    int id=exit.Id;
                    if(id==0) continue;
                    // Any cut, interruption, new target, death or host
                    // departure hands control straight back to field motion.
                    exit.Id=0;
                    if(!RidgeOrders.AtRamp(v,ship) || !motion.Visible(id)) continue;
                    foreach(var unit in v.Units)
                    {
                        if(unit.Id!=id) continue;
                        if(unit.Health!=exit.Health || unit.Health<=0 || unit.Kind!=exit.Kind || unit.Seat!=Owner ||
                           unit.State is not (Work.Move or Work.Idle) || unit.FiringAt>0 || unit.AttackId>0 ||
                           unit.TargetX!=exit.TargetX || unit.TargetY!=exit.TargetY) break;
                        ref var step=ref exit.Step;
                        ref var pose=ref exit.Passenger.Pose;
                        pose=motion[id];
                        var ground=shell.InverseTransformPoint(pose.Position);
                        // The actor starts at its real station. It can approach
                        // the hinge while it lowers, never cross it in the air.
                        float end=Deployed ? Landing : hinge!.parent.localPosition.z-1;
                        float stride=dt*Mathf.Max(4.5f,unit.Speed*.001f);
                        var next=step.Position.z<end
                            ? OnRamp(slot,Mathf.Min(end,step.Position.z+stride))
                            : Deployed ? Vector3.MoveTowards(step.Position,ground,stride) : step.Position;
                        // Both files converge on the same shore point. The
                        // later release cannot use time the first rider spent
                        // waiting on the heel to overtake it at the bevel.
                        if(step.Position.z<Landing)
                            foreach(var lead in exits)
                            {
                                if(lead.Id==0 || lead.Tick>=exit.Tick) continue;
                                float limit=lead.Step.Position.z-(Duel.Gap(lead.Kind,unit.Kind)+2)*.001f;
                                if(next.z>limit) next=limit<=step.Position.z ? step.Position : OnRamp(slot,limit);
                            }
                        if(Deployed && (next-ground).sqrMagnitude<.000001f) break;
                        Walk(ref step,next,dt,unit.Kind,id);
                        pose.Position=shell.TransformPoint(step.Position);
                        pose.Heading=shell.eulerAngles.y+step.Yaw;
                        pose.Travel=step.Distance;
                        pose.Weight=step.Weight;
                        pose.ContactPlane=step.Contact;
                        pose.Flight=step.Flight;
                        exit.Id=id;
                        motion.Disembark(id,exit.Passenger);
                        break;
                    }
                }
            }

            private void SeatCrew(DuelView v,Contact ship,DuelView? prior,RidgeMotion motion,float dt)
            {
                int host=ship.Id;
                for(int i=0;i<aboard.Length;i++)
                {
                    if(aboard[i]==0) continue;
                    bool keep=false;
                    foreach(var r in v.Residents)
                        if(r.Host==host && r.Id==aboard[i] && r.Health>0) { keep=true; break; }
                    if(!keep)
                    {
                        Release(v,ship,i,prior);
                        aboard[i]=0;
                        crossing[i]=default;
                    }
                }
                Discharge(v,ship,motion,dt);
                float dx=ship.TargetX-ship.X,dy=ship.TargetY-ship.Y;
                bool approach=ship.State==Work.Land && dx*dx+dy*dy<=25f*ship.Speed*ship.Speed;
                // Preserve occupied sockets on partial unloading. The lead and
                // passengers beyond the four stations remain inside the cabin.
                foreach(var r in v.Residents)
                {
                    if(r.Host!=host || r.Health<=0 ||
                       r.Kind is not (Hull.Worker or Hull.Patrol or Hull.Heavy or Hull.Scout)) continue;
                    int slot=Array.IndexOf(aboard,r.Id);
                    if(slot<0)
                    {
                        slot=Array.IndexOf(aboard,0);
                        if(slot<0) continue;
                        aboard[slot]=r.Id;
                        if(!Deployed || prior==null || prior.Seat!=v.Seat || prior.PublicAudience!=v.PublicAudience || clock<0 ||
                           slot<2 && aboard[slot+2]!=0) continue;
                        foreach(var c in prior.Units)
                        {
                            if(c.Id!=r.Id || c.Seat!=Owner || c.BoardingId!=host || c.State!=Work.Board) continue;
                            // A single narrow entry feeds both files. Coalesced
                            // admissions cannot start in the same doorway.
                            for(int i=0;i<crossing.Length;i++)
                                if(crossing[i].Speed>0 && (crossing[i].Distance<2 || i%2==slot%2))
                                    crossing[i]=default;
                            crossing[slot]=new CrossingStep { Speed=c.Speed*.001f, Weight=1,
                                Position=new Vector3(0,Deck,Landing), Yaw=180 };
                            break;
                        }
                        continue;
                    }
                    ref var step=ref crossing[slot];
                    if(dt<=0) continue;
                    if(step.Speed<=0 && (approach || r.Leaving || step.Ready))
                    {
                        // Prepare on the final approach. A denied exit waits
                        // inside the ship with the plate and rail sweep clear.
                        var target=seats[slot].localPosition;
                        if(!step.Ready) { step.Position=target; step.Ready=true; }
                        if(approach || r.Leaving)
                            target.z=hinge!.parent.localPosition.z-1-(slot<2 && aboard[slot+2]!=0 ? 3 : 0);
                        float speed=v.Config.Speed(r.Kind,Side)*.001f;
                        Walk(ref step,Vector3.MoveTowards(step.Position,target,dt*speed),dt,r.Kind,r.Id);
                        continue;
                    }
                    if(step.Speed<=0) continue;
                    if(!Deployed && step.Position.z>hinge!.parent.localPosition.z)
                    {
                        // An immediate sailing order supersedes the walk.
                        step=default;
                        continue;
                    }
                    Vector3 end=seats[slot].localPosition;
                    float length=Landing-end.z;
                    Vector3 last=step.Position;
                    float before=step.Yaw;
                    if(step.Distance<length)
                    {
                        step.Distance=Mathf.Min(length,step.Distance+dt*step.Speed);
                        // Span the dry lip, divide into files before the hinge
                        // and clear the raised tread on the way down the deck.
                        step.Position=OnRamp(slot,Landing-step.Distance);
                        Vector3 delta=step.Position-last;
                        step.Yaw=Mathf.Atan2(delta.x,delta.z)*Mathf.Rad2Deg;
                    }
                    else
                    {
                        step.Turn=Mathf.MoveTowards(step.Turn,1,dt*2);
                        step.Weight=0;
                        step.Yaw=180*(1-step.Turn);
                        if(step.Turn>=1) { step=default; continue; }
                    }
                    Plant(ref step,step.Position-last,before,dt,r.Kind,r.Id);
                }
            }

            internal void Board(DuelView v,int host,RidgeCompany company,RidgeRoles roles)
            {
                foreach(var r in v.Residents)
                {
                    if(r.Host!=host || r.Health<=0) continue;
                    int slot=Array.IndexOf(aboard,r.Id);
                    if(slot<0) continue;
                    ref readonly var step=ref crossing[slot];
                    bool walking=step.Speed>0 || step.Ready;
                    Vector3 position=WorldScale ? Root.TransformPoint(step.Position) :
                        walking ? shell.TransformPoint(step.Position) : seats[slot].position;
                    Quaternion heading=walking ? shell.rotation*Quaternion.Euler(0,step.Yaw,0) : seats[slot].rotation;
                    float weight=step.Weight;
                    company.Add(r.Id,Side,position,heading,step.Distance,weight,
                        RidgeCompany.Armoured(r.Kind,Side),step.Contact,step.Flight,
                        loss:RidgeCondition.Loss(r.Health,r.Maximum),kind:r.Kind,worldScale:v.Layout.WorldScale);
                    roles.Aboard(r,Side,position,heading,step.Distance,weight,worldScale:v.Layout.WorldScale);
                }
            }
        }
    }
}
