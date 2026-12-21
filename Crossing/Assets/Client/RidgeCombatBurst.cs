#nullable enable
using System;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using UnityEngine;
using static Unity.Burst.Intrinsics.Arm.Neon;
using Kernel=Crossing.RidgeCandidateKernel;

namespace Crossing
{
    // Install once on Unity's main thread. Simulation and publication can
    // then invoke the pure pointer without scheduling a job from a worker.
    [BurstCompile]
    internal static class RidgeCombatBurst
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bind()
        {
            Kernel.Processor? processor=null;
            try
            {
                if(BurstCompiler.IsEnabled)
                    processor=BurstCompiler.CompileFunctionPointer<Kernel.Processor>(Filter).Invoke;
            }
            catch(Exception error)
            {
                Debug.LogWarning("Candidate processor unavailable. " + error.Message);
            }
            bool ready=Kernel.BindPlayer(processor);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if(Environment.GetEnvironmentVariable("CROSSING_CANDIDATE_TRACE")=="1")
            {
                Debug.Log($"Candidate processor Burst ready={ready}");
                Application.quitting-=Report;
                Application.quitting+=Report;
            }
#endif
        }

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        private static void Report() => Debug.Log(Kernel.Platform.ToString());
#endif
        [BurstDiscard]
        private static void Managed(ref int compiled) => compiled=0;

        [BurstCompile(CompileSynchronously=true,FloatMode=FloatMode.Strict)]
        [AOT.MonoPInvokeCallback(typeof(Kernel.Processor))]
        private static uint Filter(in Kernel.Column x,in Kernel.Column y,in Kernel.Bounds b,out int compiled)
        {
            compiled=1;
            Managed(ref compiled);
            if(!IsNeonSupported) { compiled=0; return 0; }
            return Four(x.A,y.A,b) | Four(x.B,y.B,b)<<4 | Four(x.C,y.C,b)<<8 | Four(x.D,y.D,b)<<12 |
                Four(x.E,y.E,b)<<16 | Four(x.F,y.F,b)<<20 | Four(x.G,y.G,b)<<24 | Four(x.H,y.H,b)<<28;
        }

        private static uint Four(in Kernel.Quad x,in Kernel.Quad y,in Kernel.Bounds b)
        {
            var a=new v128(x.A,x.B,x.C,x.D);
            var z=new v128(y.A,y.B,y.C,y.D);
            var horizontal=vandq_u32(vcgeq_s32(a,new v128(b.Left)),vcleq_s32(a,new v128(b.Right)));
            var vertical=vandq_u32(vcgeq_s32(z,new v128(b.Top)),vcleq_s32(z,new v128(b.Bottom)));
            return vaddvq_u32(vandq_u32(vandq_u32(horizontal,vertical),new v128(1,2,4,8)));
        }
    }
}
