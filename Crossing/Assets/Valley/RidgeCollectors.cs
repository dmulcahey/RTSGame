#nullable enable
using UnityEngine;

namespace Crossing
{
    // CU-U06 and FS-U07. The editor transfer and the live assembly use the
    // same masters. A machine exists only under its own contact in the field.
    internal static class RidgeCollectors
    {
        internal const string Sluice="SluiceCU", Axle="SluiceAxleCU", Bowl="SluiceBowlCU",
            Canopy="SluiceGlassCU", HopperLoad="SluiceLoadCU", Bite="SluiceBiteCU",
            Sifter="SifterFS", Step="SifterStepFS", Rake="SifterRakeFS",
            Screen="SifterScreenFS", Lift="SifterLiftFS", Bin="SifterBinFS", BinLoad="SifterLoadFS";

        internal static Transform Socket(Transform parent,string socket)
        {
            Transform at=parent.Find(socket);
            if(!at)throw new System.InvalidOperationException(parent.name+" missing "+socket);
            return at;
        }

        internal static Transform Mount(Transform parent,string socket,string key,Material surface) =>
            RidgeKit.Place(Socket(parent,socket),key,Vector3.zero,surface);
    }
}
