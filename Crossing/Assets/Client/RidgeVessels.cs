#nullable enable
using System;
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
                return item.Fire(ground,aim,time);
            string key=Kit(Hull.Cutter,faction==Side.FarShore);
            var bearing=RidgeKit.RequirePrefab(key).transform.Find("Bearing").localPosition;
            var muzzle=RidgeKit.RequirePrefab(key+"Gun").transform.Find("Muzzle").localPosition;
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

        private sealed class Display
        {
            internal readonly Hull Kind;
            internal readonly Side Side;
            internal readonly Transform Root;
            internal int Owner { get; private set; }
            internal bool ShowCrew { get; private set; }
            internal bool Deployed { get; private set; }
            private readonly Transform shell;
            private readonly Transform? commissioning, personnel;
            private readonly RidgeWaterfront? staff;
            private readonly Light? lamp;
            private readonly Vector3 loadFoot;
            private readonly Transform? hinge, cargo, wetLoad, mouth, discharge, bearing, gun, left, right;
            private readonly Transform[] seats=Array.Empty<Transform>();
            private readonly int[] aboard=Array.Empty<int>();
            private readonly Wake? wake;
            private readonly Bounds rampBounds;
            private readonly CrossingStep[] crossing=Array.Empty<CrossingStep>();
            private float clock=-1,drain=-1,shot=-1;
            private Vector3 lastPosition;
            private int previousLoad;
            private bool alternate;

            internal Display(Transform root,Material works,Material spray,Hull kind,Side faction)
            {
                Kind=kind;
                Side=faction;
                bool fs=faction==Crossing.Side.FarShore;
                string key=Kit(kind,fs);
                Root=Child(root,key+" | observed");
                Show(Root,false);
                shell=RidgeKit.Place(Root,key,kind==Hull.Dock ? Vector3.back*Offset : Vector3.zero,works);
                // Separate linked LOD groups, with identical reference bounds
                // on the exported opaque shell and its actual transparent panes.
                if(!fs) RidgeGlass.Place(shell,kind==Hull.Dock ? "DockGlassCU" : key+"Glass");
                if(kind==Hull.Dock)
                {
                    commissioning=Child(Root,"Quay delivery");
                    commissioning.localPosition=Vector3.back*Offset;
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
                        RidgeWaterfront.Attendant(shift,new Vector3(-3.83f,.762f,-1.65f),true,false,1.15f);
                        RidgeWaterfront.Attendant(shift,new Vector3(3.83f,.762f,-1.65f),true,true,-1.32f);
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
                    rampBounds=hinge.GetComponentInChildren<MeshFilter>(true).sharedMesh.bounds;
                    seats=new Transform[4];
                    aboard=new int[seats.Length];
                    crossing=new CrossingStep[seats.Length];
                    for(int i=0;i<seats.Length;i++) seats[i]=Socket(shell,"Seat"+i);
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
                wake=new Wake(shell,spray,kind,fs);
            }

            internal void Hide()
            {
                wake?.Clear();
                Show(Root,false);
                clock=shot=drain=-1;
                alternate=Deployed=ShowCrew=false;
                Array.Clear(crossing,0,crossing.Length);
                previousLoad=0;
                Array.Clear(aboard,0,aboard.Length);
            }

            internal void Present(DuelView v,Contact c,RidgeMotion motion,DuelView? previous)
            {
                Owner=c.Seat;
                ShowCrew=v.Reports(c);
                ref readonly var pose=ref motion[c.Id];
                Root.SetPositionAndRotation(pose.Position,pose.Rotation);
                if(Kind==Hull.Dock)
                {
                    bool complete=c.BuildTicks==0;
                    bool assembled=Assembled(v,c);
                    Show(commissioning!,!assembled);
                    Show(shell,assembled);
                    if(lamp!=null) lamp.enabled=complete;
                    if(personnel!=null) Show(personnel,complete);
                    if(staff!=null) staff.enabled=complete && !v.Paused;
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
                    if(ShowCrew) SeatCrew(v,c.Id,previous,clock<0 || v.Paused || v.Winner>=0 ? 0 : dt);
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
                    int target=c.FiringAt>0 ? c.FiringAt : c.AttackId;
                    bool locked=target>0 && motion.Visible(target);
                    if(locked) Traverse(motion[target].Position-pose.Position);
                    else if(shot<0 || now-shot>.16f) bearing!.localRotation=Quaternion.identity;
                    float kick=shot<0 ? 0 : Mathf.Clamp01(1-(now-shot)/.16f);
                    gun!.localPosition=Vector3.back*(.11f*kick*kick);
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
                var local=new Ray(part.InverseTransformPoint(ray.origin),part.InverseTransformDirection(ray.direction));
                // The air between the guards is open. A single tall box
                // registers a hit before a ray even reaches the steel.
                float nearest=float.PositiveInfinity;
                void Test(Vector3 lo,Vector3 hi)
                {
                    Bounds span=default;
                    span.SetMinMax(lo,hi);
                    if(span.IntersectRay(local,out float t))nearest=Mathf.Min(nearest,Mathf.Max(0,t));
                }
                Vector3 a=rampBounds.min,b=rampBounds.max;
                Test(a,new Vector3(b.x,.12f,b.z));
                Test(a,new Vector3(-2,b.y,b.z));
                Test(new Vector3(2,a.y,a.z),b);
                depth=nearest;
                return !float.IsPositiveInfinity(nearest);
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
                        dock.Health<=0 || !coast.TryDock(dock.X,dock.Y,out var site)) continue;
                    var p=site.Berth;
                    int dx=boat.X-p.X, dy=boat.Y-p.Y;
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

            internal Vector3 Fire(Vector3 ground,Vector3 aim,float time)
            {
                Traverse(aim);
                shot=time;
                gun!.localPosition=Vector3.zero;
                var muzzle=alternate && right!=null ? right : left!;
                alternate=!alternate;
                // Use the awarded shot position, even if the incoming frame
                // delivered several separate events between visual samples.
                Vector3 result=ground+(muzzle.position-Root.position);
                gun.localPosition=Vector3.back*.11f;
                return result;
            }

            // Only an admission witnessed at a lowered ramp starts a walk.
            // A first observation, a missed assignment or an immediate sailing
            // order shows the rider at the socket. Never replay a hidden trip.
            private struct CrossingStep
            {
                internal float Speed, Distance, Turn;
                internal int Swaps;
                internal Vector4 Contact, Flight;
                internal Vector3 Position;
                internal float Yaw;
            }

            private const float Landing=(RidgeCoast.FerryDistance+RidgeCoast.StepDistance)*.001f;

            private void SeatCrew(DuelView v,int host,DuelView? prior,float dt)
            {
                for(int i=0;i<aboard.Length;i++)
                {
                    if(aboard[i]==0) continue;
                    bool keep=false;
                    foreach(var r in v.Residents)
                        if(r.Host==host && r.Id==aboard[i] && r.Health>0) { keep=true; break; }
                    if(!keep) aboard[i]=0;
                    if(!keep || !Deployed) crossing[i]=default;
                }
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
                            crossing[slot]=new CrossingStep { Speed=c.Speed*.001f,
                                Position=new Vector3(0,Deck,Landing), Yaw=180 };
                            break;
                        }
                        continue;
                    }
                    ref var step=ref crossing[slot];
                    if(step.Speed<=0 || dt<=0) continue;
                    Vector3 end=seats[slot].localPosition;
                    float length=Landing-end.z;
                    Vector3 last=step.Position;
                    float before=step.Yaw;
                    if(step.Distance<length)
                    {
                        step.Distance=Mathf.Min(length,step.Distance+dt*step.Speed);
                        // Span the dry lip, divide into files before the hinge
                        // and clear the raised tread on the way down the deck.
                        float heel=hinge!.parent.localPosition.z;
                        float t=Mathf.Clamp01(step.Distance/(Landing-heel));
                        float z=Landing-step.Distance;
                        // Follow the 44 mm grip bars between the rolled heel
                        // and the bevel. Both ramps meet the deck at this socket.
                        float lip=heel+rampBounds.max.z;
                        float tread=.044f*Mathf.Clamp01((z-heel+.18f)/.26f)*Mathf.Clamp01((lip-z+.15f)/.45f);
                        step.Position=new Vector3(end.x*t*t*(3-2*t),Deck+tread,z);
                        Vector3 delta=step.Position-last;
                        step.Yaw=Mathf.Atan2(delta.x,delta.z)*Mathf.Rad2Deg;
                    }
                    else
                    {
                        step.Turn=Mathf.MoveTowards(step.Turn,1,dt*2);
                        step.Yaw=180*(1-step.Turn);
                        if(step.Turn>=1) { step=default; continue; }
                    }
                    if(RidgeCompany.Armoured(r.Kind,Side))
                        RidgeMotion.Plant(ref step.Contact,ref step.Flight,ref step.Swaps,
                            step.Position-last,before,step.Yaw,dt,r.Id);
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
                    Transform mount=seats[slot];
                    bool walking=step.Speed>0;
                    Vector3 position=walking ? shell.TransformPoint(step.Position) : mount.position;
                    Quaternion heading=walking ? shell.rotation*Quaternion.Euler(0,step.Yaw,0) : mount.rotation;
                    float weight=walking && step.Turn==0 ? 1 : 0;
                    company.Add(r.Id,Side,position,heading,step.Distance,weight,
                        RidgeCompany.Armoured(r.Kind,Side),step.Contact,step.Flight);
                    roles.Aboard(r,Side,position,heading,step.Distance,weight);
                }
            }
        }
    }
}
