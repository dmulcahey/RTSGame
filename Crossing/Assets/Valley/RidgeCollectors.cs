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
            Screen="SifterScreenFS", Lift="SifterLiftFS", Bin="SifterBinFS", BinLoad="SifterLoadFS",
            Spill="OreSpill";

#if UNITY_EDITOR
        // The same broken alloy passes from Sifter to Thimble. Match the
        // AssayAlloy fracture colours in RidgeCargoFinish without emission.
        internal static void AlloyChip(ValleyMesh m,Vector3 center,float radius,int index)
        {
            var turn=Quaternion.Euler(0,index*71,0);
            Vector3 Point(float x,float y,float z)=>center+turn*new Vector3(x,y,z)*radius;
            var tip=Point(.21f,1,-.18f);
            var root=Point(0,-1,0);
            var a=Point(1,.18f,0);
            var b=Point(.23f,-.09f,.94f);
            var c=Point(-.91f,.14f,.47f);
            var d=Point(-.72f,-.12f,-.62f);
            var e=Point(.48f,.24f,-.83f);
            void Face(Vector3 from,Vector3 to,uint fracture)
            {
                m.Triangle(tip,to,from,fracture);
                m.Triangle(root,from,to,0x414550);
            }
            Face(a,b,0x768b99);
            Face(b,c,index%3==0 ? 0xdde5e8u : 0xbdcdd7u);
            Face(c,d,0x768b99);
            Face(d,e,0x414550);
            Face(e,a,0xbdcdd7);
        }
#endif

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
