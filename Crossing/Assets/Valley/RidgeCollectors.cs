#nullable enable
using UnityEngine;

namespace Crossing
{
    // Atlas CU-U06, FS-U07. Parked, unladen yard equipment. A support report
    // owns every renderer, including the inspection glass. These are neither
    // combatants nor substitute workers. No roster information enters the kit.
    internal static class RidgeCollectors
    {
        internal const string Sluice="SluiceCU", Axle="SluiceAxleCU", Bowl="SluiceBowlCU",
            Canopy="SluiceGlassCU", HopperLoad="SluiceLoadCU", Bite="SluiceBiteCU",
            Sifter="SifterFS", Step="SifterStepFS", Rake="SifterRakeFS",
            Screen="SifterScreenFS", Lift="SifterLiftFS", Bin="SifterBinFS", BinLoad="SifterLoadFS";

        private static Transform Mount(Transform parent,string socket,string key,Material surface)
        {
            Transform at=parent.Find(socket);
            if(!at)throw new System.InvalidOperationException(parent.name+" missing "+socket);
            return RidgeKit.Place(at,key,Vector3.zero,surface);
        }

        // Chassis stays at one-to-one scale. The broad edge turns up against
        // the shell. The same axle asset appears at all three sprung bearings.
        internal static Transform ParkSluice(Transform yard,Material works,bool civic)
        {
            var body=RidgeKit.Place(yard,Sluice,
                civic?new Vector3(6.75f,.18f,-5.89f):new Vector3(1.2f,.18f,-4.15f),works);
            body.localRotation=Quaternion.Euler(0,180,0);
            RidgeGlass.Place(body,Canopy);
            Mount(body,"FrontAxle",Axle,works);
            Mount(body,"CentreAxle",Axle,works);
            Mount(body,"RearAxle",Axle,works);
            Mount(body,"BowlPivot",Bowl,works).localRotation=Quaternion.Euler(-97,0,0);
            return body;
        }

        // Tangent on the 35 m seat, between the low drum and rail. The
        // triangular hopper rests on its two rockers. No carrier is implied.
        internal static Transform ParkSifter(Transform ring,Material works)
        {
            var body=RidgeKit.Place(ring,Sifter,new Vector3(-8.184f,.18f,-10.912f),works);
            body.localRotation=Quaternion.LookRotation(new Vector3(-.8f,0,.6f));
            Mount(body,"LeftBeam",Step,works).localRotation=Quaternion.Euler(0,-90,0);
            Mount(body,"RightBeam",Step,works).localRotation=Quaternion.Euler(0,90,0);
            Mount(body,"RearBeam",Step,works).localRotation=Quaternion.Euler(0,180,0);
            Mount(body,"CrescentPivot",Rake,works);
            Mount(body,"ScreenPivot",Screen,works);
            var lift=Mount(body,"LiftPivot",Lift,works);
            Mount(lift,"TipPivot",Bin,works);
            return body;
        }
    }
}
