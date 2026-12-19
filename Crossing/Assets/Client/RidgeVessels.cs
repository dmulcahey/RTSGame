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
                if(pair.Value.Kind==Hull.Ferry && pair.Value.Owner==v.Seat)
                    pair.Value.Board(v,pair.Key,company,roles);
        }

        private sealed class Display
        {
            internal readonly Hull Kind;
            internal readonly Side Side;
            internal readonly Transform Root;
            internal int Owner { get; private set; }
            internal bool Deployed { get; private set; }
            private readonly Transform shell;
            private readonly Transform? commissioning, personnel;
            private readonly RidgeWaterfront? staff;
            private readonly Light? lamp;
            private readonly Transform? hinge, cargo, mouth, discharge, bearing, gun, left, right;
            private readonly Transform[] seats=Array.Empty<Transform>();
            private readonly int[] aboard=Array.Empty<int>();
            private readonly Wake? wake;
            private const float Stowed=-84f, RampDegreesPerSecond=120f;
            private readonly Bounds rampBounds;
            private float rampPitch=Stowed;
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
                    if(!fs) rampBounds=hinge.GetComponentInChildren<MeshFilter>(true).sharedMesh.bounds;
                    seats=new Transform[4];
                    aboard=new int[seats.Length];
                    for(int i=0;i<seats.Length;i++) seats[i]=Socket(shell,"Seat"+i);
                }
                if(kind==Hull.Skimmer)
                {
                    hinge=RidgeKit.Place(Socket(shell,"Intake"),fs ? "BeachcombRake" : "RillArm",Vector3.zero,works);
                    mouth=Socket(hinge,"Mouth");
                    discharge=Socket(shell,"Discharge");
                    cargo=RidgeKit.Place(Socket(shell,"Cargo"),"MarineOre",Vector3.zero,works);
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
                alternate=Deployed=false;
                rampPitch=Stowed;
                previousLoad=0;
                Array.Clear(aboard,0,aboard.Length);
            }

            internal void Present(DuelView v,Contact c,RidgeMotion motion)
            {
                Owner=c.Seat;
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
                    // Weight records movement since the prior sample. A paused arrival
                    // can retain that weight even when the ferry is moored exactly.
                    bool landed=aligned && RidgeOrders.AtRamp(v,c,out var site) &&
                        Vector3.Dot(Root.forward,new Vector3(-site.DX,0,site.DY))>.999f;
                    float target=landed ? 0 : Stowed;
                    // First sight starts in the reported pose. Subsequent travel
                    // follows the observation clock, including a mid-swing reversal.
                    // The server owns passenger transfers independently of the rig.
                    if(clock<0 || Side!=Crossing.Side.Custodians) rampPitch=target;
                    else if(!v.Paused && v.Winner<0)
                        rampPitch=Mathf.MoveTowards(rampPitch,target,RampDegreesPerSecond*Mathf.Min(dt,.1f));
                    Deployed=landed && rampPitch==0;
                    hinge!.localRotation=Quaternion.Euler(rampPitch,0,0);
                }
                if(Kind==Hull.Skimmer)
                {
                    int amount=c.Seat==v.Seat ? c.Cargo : 0;
                    receipt=previousLoad>0 && amount==0 && c.Seat==v.Seat && Receiving(v,c);
                    digging=aligned && pose.Weight==0 && c.Seat==v.Seat && c.State==Work.Gather && c.WorkTicks>0;
                    if(clock>=0 && amount>previousLoad) drain=now;
                    draining=!digging && drain>=0 && now-drain<.58f;
                    float pitch=digging ? 24 : draining ? -10 : 0;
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
                        cargo.localPosition=Vector3.down*(.394f*(1-scale));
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
                    if(dock.Kind!=Hull.Dock || dock.Seat!=v.Seat || dock.BuildTicks!=0 ||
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

            internal void Board(DuelView v,int host,RidgeCompany company,RidgeRoles roles)
            {
                // Preserve occupied sockets when a different rider disembarks.
                // The lead and passengers beyond the four deck stations are
                // inside the cabin and do not acquire separate world targets.
                for(int i=0;i<aboard.Length;i++)
                {
                    if(aboard[i]==0) continue;
                    bool keep=false;
                    foreach(var r in v.Residents)
                        if(r.Host==host && r.Id==aboard[i] && r.Health>0) { keep=true; break; }
                    if(!keep) aboard[i]=0;
                }
                foreach(var r in v.Residents)
                {
                    if(r.Host!=host || r.Health<=0 ||
                       r.Kind is not (Hull.Worker or Hull.Patrol or Hull.Heavy or Hull.Scout)) continue;
                    int slot=Array.IndexOf(aboard,r.Id);
                    if(slot<0) slot=Array.IndexOf(aboard,0);
                    if(slot<0) continue;
                    aboard[slot]=r.Id;
                    Transform mount=seats[slot];
                    company.Add(r.Id,Side,mount.position,mount.rotation,0,0,r.Kind == Hull.Heavy);
                    roles.Aboard(r,Side,mount.position,mount.rotation);
                }
            }
        }
    }
}
