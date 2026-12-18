#nullable enable
using UnityEngine;

namespace Crossing
{
    // Atlas 1.0. Each mobile or stationary design is assembled once in
    // local metres on grade, with the entrance facing -Z. The editable
    // masters, LOD groups and glass live in Resources/Valley/Kits.
    internal static class RidgeCampusArt
    {
        private const float Kerb=.18f;
        private const float Turn=2*Mathf.PI;
        private static Vector3 V(float x,float y,float z)=>new Vector3(x,y,z);
        private static Transform Child(Transform root,string name,Vector3 position=default,float yaw=0)
        {
            var t=new GameObject(name){layer=8}.transform;
            t.SetParent(root,false);
            t.SetLocalPositionAndRotation(position,Quaternion.Euler(0,yaw,0));
            return t;
        }

        // FS-U01. Six mounts stay radial. Only the lower track turns about
        // the standing brass bearing. The tracks can drive in either
        // direction, so reversing course never spins a mount.
        internal sealed class RunningGear
        {
            internal const int Count=6;
            internal const float Radius=RidgeMap.FoldedDiameter*.0005f-2.459f;
            private readonly Transform[] mounts=new Transform[Count], bearings=new Transform[Count];
            private int bound;
            private Vector3 lastCourse;
            private (int X,int Y)? observed;
            private float lastFraction=-1;
            private int brakeTick=-1,observer=-2,lastTick=-1;
            private bool rolling;
            internal void Bind(int i,Transform mount)
            {
                var pivot=mount.Find("Steering");
                if(!pivot)throw new System.InvalidOperationException("CampusBogie missing steering bearing");
                mounts[i]=mount;
                bearings[i]=pivot;
                bound++;
            }

            // A moving report can be the first sight of the shop. Wait for
            // a second visible position before steering. Owners and rivals
            // use the same evidence, including on Stop and anchor orders.
            internal void Observe(int tick,int pov,SitePhase phase,(int X,int Y) point)
            {
                var course=Vector3.zero;
                if(observed is { } prior && pov==observer && tick>=lastTick)
                {
                    course=lastCourse;
                    if(tick>lastTick && phase==SitePhase.Moving && prior!=point)
                    {
                        var step=new Vector3(point.X-prior.X,0,prior.Y-point.Y);
                        if(Vector3.Dot(step,course)<0)step=-step;
                        course=step.normalized;
                    }
                }
                Report(tick,pov,phase,course);
                if(phase!=SitePhase.None)observed=point;
            }

            internal void Report(int tick,int pov,SitePhase phase,Vector3 course)
            {
                // Align at the first moving report. While stopped, let the
                // unloaded bearing settle over six simulation ticks. Never
                // interpolate through concealment, rewinds or a POV switch.
                observed=null;
                if(phase==SitePhase.None || pov!=observer || tick<lastTick)
                {
                    rolling=false;
                    brakeTick=-1;
                }
                observer=pov;
                lastTick=tick;
                bool moving=phase==SitePhase.Moving && course!=Vector3.zero;
                if(!moving && rolling)brakeTick=tick;
                if(moving || phase==SitePhase.Disabled)brakeTick=-1;
                rolling=moving;
                float amount=moving?1f:brakeTick<0?0f:1f-(tick-brakeTick)/6f;
                Pose(course,amount);
            }

            internal void Pose(Vector3 course,float fraction)
            {
                if(bound!=Count)return;
                fraction=Mathf.Clamp01(fraction);
                if(lastFraction==fraction && (fraction==0 || course==lastCourse))return;
                lastFraction=fraction;
                lastCourse=fraction>0?course:Vector3.zero;
                for(int i=0;i<Count;i++)
                {
                    var mount=mounts[i];
                    var local=Quaternion.Inverse(mount.localRotation)*course;
                    // Forward and reverse use the same undirected axle.
                    // At a right angle the millimetre rounding of successive
                    // steps can alternate signs. Stay on the nearer bearing
                    // through that narrow band instead of flipping 180°.
                    var reference=Mathf.Abs(local.x)<.1f*Mathf.Abs(local.z)
                        ?bearings[i].localRotation*Vector3.right:Vector3.right;
                    float along=Vector3.Dot(reference,local);
                    if(along<0 || along==0 && local.z<0)local=-local;
                    float angle=fraction*Mathf.Atan2(-local.z,local.x);
                    // The outside cleat reaches r=13.0852 m around 16°.
                    // Slide the rigid support into its socket before that
                    // corner sweeps out. No scaling or change to the pivot.
                    float retreat=Mathf.Min(.10f,.81f*Mathf.Abs(Mathf.Sin(angle)));
                    mount.localPosition=(mount.localRotation*Vector3.right)*(Radius-retreat);
                    bearings[i].localRotation=Quaternion.Euler(0,angle*Mathf.Rad2Deg,0);
                }
            }
        }

        internal static Transform Foundry(Transform root,Material works,bool seated,RunningGear? gear=null)
        {
            var t=Child(root,seated?"FS-K02 · Anchor ring":"FS-U01 · Travelling foundry");
            if(seated)
            {
                RidgeKit.Place(t,"CampusRing",Vector3.zero,works);
                RidgeKit.Place(t,"DockCanopyFS",V(0,.18f,-12.08f),works);
                RidgeKit.Place(t,"FreightRack",V(-.26f,.165f,-11.58f),works);
                RidgeKit.Place(t,"AssayTray",V(.6f,.18f,-13.43f),works);
                RidgeKit.Place(t,"QuayReel",V(3.38f,.69f,-12.24f),works);
                RidgeCollectors.ParkSifter(t,works);
            }
            else
            {
                RidgeKit.Place(t,"CampusTower",Vector3.zero,works);
                string kit="CampusBogie";
#if UNITY_EDITOR
                // The original baked shoe remains available during the
                // isolated import, before the split has been exported.
                if(RidgeKit.FindPrefab(kit)==null)kit="CampusShoe";
#endif
                for(int i=0;i<RunningGear.Count;i++)
                {
                    var d=ValleyMesh.Radial(i*Turn/RunningGear.Count);
                    var shoe=RidgeKit.Place(t,kit,d*RunningGear.Radius,works);
                    shoe.localRotation=Quaternion.Euler(0,-360f*i/RunningGear.Count,0);
                    if(kit=="CampusBogie")gear?.Bind(i,shoe);
                }
                // Lateral cassettes are separate from the folded entrance.
                for(int side=-1;side<=1;side+=2)
                {
                    var berth=Child(t,side<0?"Sealed founding kit":"Survey berth",
                        V(side*3.13f,2.72f,-6.94f),-side*23);
                    RidgeKit.Place(berth,"FreightRack",V(0,-.015f,0),works);
                    if(side<0) RidgeKit.Place(berth,"QuayReel",V(0,1.89f,0),works);
                    else RidgeKit.Place(berth,"AssayTray",V(0,1.38f,0),works);
                }
            }
            return t;
        }

        // CU-K01/02. Keep the lift car and its original glass under the
        // same landing transform. Its two fixed guides stay with the shaft.
        private static void LiftBay(Transform root, Material works,float x,float z)
        {
            var sill=Child(root,"Public lift sill",V(x,Kerb,z));
            RidgeKit.Place(sill,"CampusShaft",Vector3.zero,works);
            RidgeGlass.Place(sill,"CampusGlazing");
            var car=RidgeKit.Place(sill,"PublicLift",Vector3.zero,works);
            RidgeGlass.Place(car,RidgeGlass.PublicCar);
        }

        private static Transform Kit(Transform t,string key,Material works,float x,float y,float z,float yaw=0)
        {
            var p=RidgeKit.Place(t,key,V(x,y,z),works);
            p.localRotation=Quaternion.Euler(0,yaw,0);
            return p;
        }

        private static void Desk(Transform root,Material works,float x,float z)
        {
            var bay=Kit(root,"EastWeighBay",works,x,Kerb-.006f,z,180);
            RidgeGlass.Place(bay,"EastShopGlass");
        }

        internal static Transform Terrace(Transform root, Material works)
        {
            var t=Child(root,"CU-K02 · Occupied terrace");
            RidgeKit.Place(t,"CampusTerrace",Vector3.zero,works);
            LiftBay(t,works,0,-6.29f);
            // The artist-authored threshold has an open street face at +Z.
            // Retain its per-slot materials, including all five glass panes.
            RidgeKit.PlaceMarketRow(t,V(-15,Kerb,-4.42f),Quaternion.Euler(0,180,0),useLiveLayer:true);
            Kit(t,"DockCanopyCU",works,17.4f,Kerb,-6.47f);
            Desk(t,works,10.4f,-4.56f);
            Kit(t,"FreightRack",works,17.4f,Kerb-.015f,-5.17f);
            Kit(t,"FreightRack",works,24.4f,Kerb-.015f,-4.11f);
            Kit(t,"QuayTrough",works,-27,Kerb,-6.8f,27);
            Kit(t,"GardenWell",works,27.7f,Kerb+.005f,-5.8f);
            Kit(t,"GardenWell",works,-5.6f,Kerb+.005f,-6.3f);
            Kit(t,"QuayDolly",works,23.6f,Kerb,-6.77f,-17);
            return t;
        }

        // CU-K01. The low feeder elbow connects the desk's public circuit
        // to the lift independently of the wide receiving shutter on the right.
        internal static Transform Service(Transform root,Material works)
        {
            var t=Child(root,"CU-K01 · Service depot");
            RidgeKit.Place(t,"CampusService",Vector3.zero,works);
            LiftBay(t,works,-9.65f,-4.04f);
            Desk(t,works,-5.15f,-4.58f);
            Kit(t,"CommandArchCU",works,-.42f,Kerb,-5.15f);
            Kit(t,"FreightRack",works,10.55f,Kerb-.015f,-4.99f);
            // Keep the small transfer cart beside the shutter, clear of
            // the collector wheels and the existing public entrance.
            Kit(t,"QuayDolly",works,3.57f,Kerb,-4.9f,90);
            RidgeCollectors.ParkSluice(t,works,true);
            Kit(t,"GardenWell",works,-11.79f,Kerb+.005f,-6.49f);
            return t;
        }

        // CU-K03. Receiving surface between two blind return walls. The
        // sorting platform, two dry racks and separate trolley sit at grade.
        internal static Transform Plant(Transform root,Material works)
        {
            var t=Child(root,"CU-K03 · Isolated works");
            RidgeKit.Place(t,"CampusPlant",Vector3.zero,works);
            Kit(t,"DockCanopyCU",works,-4.27f,Kerb,-4.24f);
            Kit(t,"FreightRack",works,5.56f,Kerb-.015f,-3.35f);
            Kit(t,"FreightRack",works,5.56f,Kerb-.015f,-5.6f);
            Kit(t,"QuayReel",works,5.43f,Kerb+.51f,-7.45f,90);
            Kit(t,"QuayDolly",works,.66f,Kerb,-7.43f,21);
            Kit(t,"AssayTray",works,-4.46f,Kerb,-6.18f);
            RidgeCollectors.ParkSluice(t,works,false);
            return t;
        }
    }
}
