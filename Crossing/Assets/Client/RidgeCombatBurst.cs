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
            Kernel.WindowProcessor? windows=null;
            try
            {
                if(BurstCompiler.IsEnabled)
                    windows=BurstCompiler.CompileFunctionPointer<Kernel.WindowProcessor>(Windows).Invoke;
            }
            catch(Exception error)
            {
                Debug.LogWarning("Sight window processor unavailable. " + error.Message);
            }
            bool ready=Kernel.BindPlayer(processor,windows);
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
        private static void Report()
        {
            Debug.Log(Kernel.Platform.ToString());
            Debug.Log(Kernel.Platform.BatchTrace());
            Debug.Log(Kernel.Platform.WindowTrace());
        }
#endif
        [BurstDiscard]
        private static void Managed(ref int compiled) => compiled=0;

        [BurstCompile(CompileSynchronously=true,FloatMode=FloatMode.Strict)]
        [AOT.MonoPInvokeCallback(typeof(Kernel.WindowProcessor))]
        private static int Windows(in Kernel.Column x,in Kernel.Column y,in Kernel.Column nextX,in Kernel.Column nextY,
            in Kernel.WindowGrid grid,int count,ref Kernel.WindowBlock output,ref Kernel.WindowBlock nextOutput)
        {
            int compiled=count;
            Managed(ref compiled);
            if(!IsNeonSupported || (compiled!=Kernel.Width && compiled!=2*Kernel.Width)) return 0;
            WindowWord(x,y,grid,ref output);
            if(compiled==2*Kernel.Width) WindowWord(nextX,nextY,grid,ref nextOutput);
            return compiled;
        }

        private static void WindowWord(in Kernel.Column x,in Kernel.Column y,in Kernel.WindowGrid grid,
            ref Kernel.WindowBlock output)
        {
            Project(x.A,y.A,grid,ref output.A);
            Project(x.B,y.B,grid,ref output.B);
            Project(x.C,y.C,grid,ref output.C);
            Project(x.D,y.D,grid,ref output.D);
            Project(x.E,y.E,grid,ref output.E);
            Project(x.F,y.F,grid,ref output.F);
            Project(x.G,y.G,grid,ref output.G);
            Project(x.H,y.H,grid,ref output.H);
        }

        private static v128 Cells(v128 p,int origin,int last,in Kernel.WindowGrid grid)
        {
            var start=new v128(origin);
            var d=vsubq_u32(vmaxq_s32(p,start),start);
            var multiplier=new v64(grid.Scale);
            var lo=vmull_u32(vget_low_u32(d),multiplier);
            var hi=vmull_u32(vget_high_u32(d),multiplier);
            var q=vcombine_u32(vshrn_n_u64(lo,32),vshrn_n_u64(hi,32));
            var pitch=new v128(grid.Pitch);
            var remainder=vsubq_u32(d,vmulq_u32(q,pitch));
            q=vsubq_u32(q,vcgeq_u32(remainder,pitch));
            return vminq_u32(q,new v128(last));
        }

        private static void Project(in Kernel.Quad x,in Kernel.Quad y,in Kernel.WindowGrid grid,
            ref Kernel.WindowQuad output)
        {
            var u=new v128(x.A,x.B,x.C,x.D);
            var v=new v128(y.A,y.B,y.C,y.D);
            var reach=new v128(grid.Sight);
            var c=Cells(u,grid.Left,grid.MaxC,grid);
            var r=Cells(v,grid.Top,grid.MaxR,grid);
            var a=Cells(vqsubq_s32(u,reach),grid.Left,grid.MaxC,grid);
            var b=Cells(vqaddq_s32(u,reach),grid.Left,grid.MaxC,grid);
            var first=Cells(vqsubq_s32(v,reach),grid.Top,grid.MaxR,grid);
            var last=Cells(vqaddq_s32(v,reach),grid.Top,grid.MaxR,grid);
            output.A=new Kernel.SightWindow(c.SInt0,r.SInt0,a.SInt0,b.SInt0,first.SInt0,last.SInt0);
            output.B=new Kernel.SightWindow(c.SInt1,r.SInt1,a.SInt1,b.SInt1,first.SInt1,last.SInt1);
            output.C=new Kernel.SightWindow(c.SInt2,r.SInt2,a.SInt2,b.SInt2,first.SInt2,last.SInt2);
            output.D=new Kernel.SightWindow(c.SInt3,r.SInt3,a.SInt3,b.SInt3,first.SInt3,last.SInt3);
        }

        [BurstCompile(CompileSynchronously=true,FloatMode=FloatMode.Strict)]
        [AOT.MonoPInvokeCallback(typeof(Kernel.Processor))]
        private static ulong Filter(in Kernel.Column x,in Kernel.Column y,in Kernel.Column nextX,
            in Kernel.Column nextY,in Kernel.Bounds b,ulong lanes,out int compiled)
        {
            bool pair=lanes>uint.MaxValue;
            compiled=pair ? 2 : 1;
            Managed(ref compiled);
            if(!IsNeonSupported) { compiled=0; return 0; }
            ulong first=Word(x,y,b,(uint)lanes);
            if(!pair) return first;
            return first|((ulong)Word(nextX,nextY,b,(uint)(lanes>>Kernel.Width))<<Kernel.Width);
        }

        private static uint Word(in Kernel.Column x,in Kernel.Column y,in Kernel.Bounds b,uint lanes)
        {
            uint keep=0;
            if((lanes&0x0000000Fu)!=0) keep|=Four(x.A,y.A,b);
            if((lanes&0x000000F0u)!=0) keep|=Four(x.B,y.B,b)<<4;
            if((lanes&0x00000F00u)!=0) keep|=Four(x.C,y.C,b)<<8;
            if((lanes&0x0000F000u)!=0) keep|=Four(x.D,y.D,b)<<12;
            if((lanes&0x000F0000u)!=0) keep|=Four(x.E,y.E,b)<<16;
            if((lanes&0x00F00000u)!=0) keep|=Four(x.F,y.F,b)<<20;
            if((lanes&0x0F000000u)!=0) keep|=Four(x.G,y.G,b)<<24;
            if((lanes&0xF0000000u)!=0) keep|=Four(x.H,y.H,b)<<28;
            return lanes&keep;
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
