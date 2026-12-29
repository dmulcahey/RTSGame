#nullable enable
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Args = UnityEngine.GraphicsBuffer.IndirectDrawIndexedArgs;
using Pass = Crossing.RidgeProjectionJobs.Pass;

namespace Crossing
{
    // One dispatch set per walker mesh family and camera. Draw ownership, pose
    // lifetime and retirement remain with the caller's table generation.
    internal sealed class RidgeWalkerCompute
    {
        private const int Bits = sizeof(uint) * 8;
        internal const int MaxLevels = Bits / 2;
        private const string Resource = "RidgeWalkerVisibility";

        // Matches WalkerSweep. Mesh family zero is inactive, including
        // holes after an actor becomes ineligible or changes role.
        [StructLayout(LayoutKind.Sequential)]
        internal readonly struct Input
        {
            internal const int Stride = 4 * 4 * sizeof(uint);
            internal readonly Vector4 CenterBreadth, ExtentFamily;
            internal readonly int Id, Seat;
            internal readonly long Sighting;
            internal readonly uint Direct, Mirror, DirectMask, MirrorMask;
            internal Input(in RidgeActorKey actor,RidgeCompany.MeshFamily family,Bounds bounds,float breadth,int levels,int shadow,
                           int direct,int mirror,in RidgeProjectionJobs.Decision primary,
                           in RidgeProjectionJobs.Decision reflection,bool promoted)
            {
                var c = bounds.center;
                var e = bounds.extents;
                CenterBreadth = new Vector4(c.x,c.y,c.z,breadth);
                ExtentFamily = new Vector4(e.x,e.y,e.z,(int)family);
                Id = actor.Id;
                Seat = actor.Seat;
                Sighting = actor.Sighting;
                // The budget applies only to a primary inspection candidate.
                promoted &= primary.Pass == Pass.Inspection;
                Direct = Pack(direct,primary.Boundary,promoted);
                Mirror = Pack(mirror,reflection.Boundary,false);
                DirectMask = Mask(primary,levels,shadow,promoted);
                MirrorMask = Mask(reflection,levels,shadow,false);
            }

            private static uint Pack(int previous,bool boundary,bool promoted) =>
                (uint)(previous + 1) | (boundary ? 256u : 0) | (promoted ? 512u : 0);

            private static uint Mask(in RidgeProjectionJobs.Decision result,int levels,int shadow,bool promoted)
            {
                if (result.Pass == Pass.Hidden) return 0;
                int level = promoted ? 0 : result.Level;
                if (result.Pass == Pass.Shadow) return 1u << (levels + level);
                uint color = 1u << level;
                return level < shadow ? color | (1u << (levels + shadow)) : color;
            }
        }

        // Color and shadow-only bins share the same 32-bit mask. Each
        // scratch pair is one membership word and its exclusive prefix.
        // The final XZ pairs live until all draws, unlike scratch words
        // overwritten on each dispatch. Bind relative to allocated capacity
        // so a shorter roster can reuse a larger page without overlap.
        private static int Groups(int capacity) => checked((capacity + Bits - 1) / Bits);
        private static int PositionWords(int count) => checked(2*count);
        internal static int PositionBase(int visible,int count) =>
            count>0 && PositionWords(count)<=visible ? visible-PositionWords(count) :
                throw new ArgumentOutOfRangeException(nameof(count));
        internal static int ScratchCount(int capacity) => capacity > 0 ?
            checked(Groups(capacity) * 2 * 2 * RidgeLod.Maximum + PositionWords(capacity)) :
                throw new ArgumentOutOfRangeException(nameof(capacity));

        internal static bool Supported => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal &&
            SystemInfo.supportsComputeShaders && SystemInfo.supportsIndirectArgumentsBuffer &&
            Args.size == 5 * sizeof(uint) && RidgeLod.Maximum <= MaxLevels;

        private readonly ComputeShader shader;
        private readonly int classify, prefix, scatter, patchPose, patchSweep;
        internal enum Upload { Direct, Merge, Scatter }
        internal Upload Strategy { get;
#if UNITY_EDITOR
            set;
#endif
        }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            = Environment.GetEnvironmentVariable("CROSSING_WALKER_UPLOAD") switch
            {
                "direct" => Upload.Direct,
                "merge" => Upload.Merge,
                "scatter" or null or "" => Upload.Scatter,
                _ => throw new ArgumentException("Unknown walker upload control.")
            };
#else
            = Upload.Scatter;
#endif
        private readonly Vector4[] planes = new Vector4[6], cuts = new Vector4[MaxLevels];
        private readonly int[] geometry = new int[MaxLevels*4];
        internal long Dispatches { get; private set; }
        internal long Commands { get; private set; }
        internal long ConstantWrites { get; private set; }
        internal long Readbacks { get; private set; }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal long VerifiedPositions,PositionMismatches;
#endif

        internal RidgeWalkerCompute()
        {
            if (!Supported) throw new NotSupportedException("Walker compute requires Metal indexed indirect support.");
            if (Marshal.SizeOf<Input>() != Input.Stride) throw new InvalidOperationException("Walker sweep layout changed.");
            shader = Resources.Load<ComputeShader>(Resource) ?? throw new InvalidOperationException("Missing " + Resource);
            int Kernel(string name)
            {
                int kernel = shader.FindKernel(name);
                shader.GetKernelThreadGroupSizes(kernel,out uint x,out uint y,out uint z);
                if (x != Bits || y != 1 || z != 1 || !shader.IsSupported(kernel))
                    throw new InvalidOperationException("Unsupported walker kernel " + name);
                return kernel;
            }
            classify = Kernel("Classify");
            prefix = Kernel("Prefix");
            scatter = Kernel("Scatter");
            patchPose = Kernel("PatchPoses");
            patchSweep = Kernel("PatchSweeps");
        }

        // Unique ascending slots address an exclusive completed page. Both
        // writes and later camera reads use Unity's ordered graphics queue.
        internal void Patch(GraphicsBuffer destination,GraphicsBuffer changes,GraphicsBuffer slots,int count,int capacity)
        {
            bool pose=destination.stride==RidgeMetalPose.Bytes;
            if (count<=0 || count>changes.count || count>slots.count || count>capacity ||
                capacity>destination.count || destination==changes || destination==slots || slots==changes ||
                slots.stride!=sizeof(uint) || changes.stride!=destination.stride || !pose && destination.stride!=Input.Stride)
                throw new ArgumentException("Invalid walker update buffers.");
            int kernel=pose ? patchPose : patchSweep;
            Scalar("_PatchCount",count);
            Scalar("_Capacity",capacity);
            shader.SetBuffer(kernel,"_PatchSlots",slots);
            shader.SetBuffer(kernel,pose ? "_PoseChanges" : "_SweepChanges",changes);
            shader.SetBuffer(kernel,pose ? "_PosePage" : "_SweepPage",destination);
            shader.Dispatch(kernel,Groups(count),1,1);
        }

        internal static void Validate(int capacity,int firstCommand,int levels,int inputs,int visible,int args)
        {
            // A retained Metal buffer can outlive its occupied rows. Its size
            // cannot authorize an index beyond the installed pose columns.
            long end=(long)firstCommand+2L*levels;
            if (capacity <= 0 || capacity > RidgeCapacity.Render.Walkers || capacity > inputs ||
                firstCommand < 0 || levels < 1 || levels > MaxLevels || end > args ||
                levels > RidgeLod.Maximum || end * capacity + ScratchCount(capacity) > visible)
                throw new ArgumentException("Walker source, bins or argument buffer cannot hold this dispatch.");
        }

        private void Scalar(string key,int value)
        {
            shader.SetInt(key,value);
            ++ConstantWrites;
        }

        private void Vector(string key,Vector4 value)
        {
            shader.SetVector(key,value);
            ++ConstantWrites;
        }

        internal void Dispatch(RidgeProjectionJobs projection,RidgeCompany.Chassis body,Side side,bool reflection,
                               GraphicsBuffer inputs,GraphicsBuffer poses,GraphicsBuffer visible,GraphicsBuffer args,
                               int capacity,int firstCommand)
        {
            var profile = body.Policy;
            int levels = profile.Count;
            Validate(capacity,firstCommand,levels,inputs.count,visible.count,args.count);
            const GraphicsBuffer.Target indexed = GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.IndirectArguments;
            if (body.Faction!=side || !profile.Pixels || body.Levels.Length != levels || capacity > projection.Count ||
                poses.count < capacity || poses.stride != RidgeMetalPose.Bytes ||
                (poses.target & GraphicsBuffer.Target.Structured) == 0 ||
                inputs.stride != Input.Stride || visible.stride != sizeof(uint) || args.stride != Args.size ||
                (args.target & indexed) != indexed || (inputs.target & GraphicsBuffer.Target.Structured) == 0 ||
                (visible.target & GraphicsBuffer.Target.Structured) == 0)
                throw new ArgumentException("Incompatible walker compute bindings.");
            var lens = projection.GpuLens(reflection,planes);
            int groups = Groups(capacity);
            for (int i = 0; i < levels; ++i)
            {
                var mesh = body.Levels[i];
                geometry[i*4] = unchecked((int)mesh.GetIndexCount(0));
                geometry[i*4+1] = unchecked((int)mesh.GetIndexStart(0));
                geometry[i*4+2] = unchecked((int)mesh.GetBaseVertex(0));
                cuts[i] = new Vector4(profile.thresholds[i],profile.rise[i],profile.fall[i],0);
            }
            Scalar("_Capacity",capacity);
            Scalar("_Groups",groups);
            Scalar("_Scratch",visible.count - ScratchCount(capacity));
            Scalar("_Positions",PositionBase(visible.count,capacity));
            Scalar("_First",firstCommand);
            Scalar("_Family",(int)body.Family);
            Scalar("_Mirror",reflection ? 1 : 0);
            Scalar("_Levels",levels);
            Scalar("_Shadow",profile.shadow);
            Scalar("_Reflection",profile.reflection);
            Scalar("_Articulated",body.Articulated);
            shader.SetVectorArray("_Planes",planes);
            shader.SetVectorArray("_Cuts",cuts);
            shader.SetInts("_MeshInfo",geometry);
            ConstantWrites += 3; // plane, threshold and geometry arrays
            var eye = (Vector4)lens.Eye;
            eye.w = lens.Orthographic ? 1 : 0;
            var direction = (Vector4)lens.Forward;
            direction.w = lens.focalPixels;
            var padding = (Vector4)(.5f * RidgeProjection.ShadowPadding);
            padding.w = RidgeProjection.MinimumDepth;
            Vector("_EyeOrtho",eye);
            Vector("_DirectionFocal",direction);
            Vector("_PaddingMinimum",padding);
            // Sum the binary32 rounding intervals for two implementations
            // of depth, projection and threshold comparison (<=16 operations).
            const float unitRoundoff = 1f / (1 << 24);
            const float guard = 2 * (16 * unitRoundoff) / (1 - 16 * unitRoundoff);
            Vector("_Assist",new Vector4(lens.articulatedHeight,RidgeCompany.AssistHysteresis,guard,0));
            shader.SetBuffer(classify,"_Sweeps",inputs);
            shader.SetBuffer(classify,"_RidgeWalkerPoses",poses);
            shader.SetBuffer(classify,"_Visible",visible);
            shader.SetBuffer(prefix,"_Visible",visible);
            shader.SetBuffer(prefix,"_Commands",args);
            shader.SetBuffer(scatter,"_Visible",visible);
            shader.Dispatch(classify,groups,1,1);
            shader.Dispatch(prefix,1,1,1);
            shader.Dispatch(scatter,groups,2*levels,1);
            Dispatches += 3;
            Commands += 2*levels;
        }

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
#if UNITY_EDITOR
        // The offscreen control waits on its own two requests only.
        internal bool SynchronousInspection { get; set; }
#endif
        // Snapshot only expected command data and slot ordinals now. The
        // async callbacks cannot consult mutable cameras or a newer roster.
        internal void Verify(RidgeCompany.Chassis body,Side side,bool reflection,GraphicsBuffer visible,
                             GraphicsBuffer args,int capacity,int firstCommand,ReadOnlySpan<Input> expected,
                             Action<bool,int,int,long,bool> release,int omitted = -1,Vector2[]? positions=null)
        {
            int levels = body.Policy.Count;
            int bins = 2*levels;
            if (body.Faction!=side || capacity < 1 || expected.Length < capacity || firstCommand < 0 ||
                (positions!=null && (firstCommand!=0 || positions.Length!=capacity)) ||
                firstCommand > args.count - bins || ((long)firstCommand + bins)*capacity > visible.count)
            {
                release(true,-1,-1,0,false);
                return;
            }
            int count = checked(bins * capacity);
            var slots = new uint[count];
            var commands = new Args[bins];
            // An omitted row is proven only if each command and each
            // remaining ordinal agrees with this precise deletion.
            var removeAt = new int[bins];
            Array.Fill(removeAt,-1);
            bool deletion = false;
            for (int i = 0; i < bins; ++i)
            {
                var mesh = body.Levels[i % levels];
                commands[i] = new Args { indexCountPerInstance = mesh.GetIndexCount(0),
                    startIndex = mesh.GetIndexStart(0), baseVertexIndex = mesh.GetBaseVertex(0) };
            }
            for (int i = 0; i < capacity; ++i)
            {
                ref readonly var row = ref expected[i];
                if (row.ExtentFamily.w != (int)body.Family) continue;
                uint mask = reflection ? row.MirrorMask : row.DirectMask;
                for (int bin = 0; bin < bins; ++bin)
                {
                    if ((mask & (1u << bin)) == 0) continue;
                    int position = (int)commands[bin].instanceCount++;
                    if (i == omitted)
                    {
                        removeAt[bin] = position;
                        deletion = true;
                    }
                    slots[bin*capacity+position] = (uint)i;
                }
            }
            int pending = positions==null ? 2 : 3, color = 0, shadow = 0;
            long bytes = 0;
            bool error = false, mismatch = false, afterDeletionMismatch = false;
            void Finish(bool failed)
            {
                error |= failed;
                if (--pending == 0) release(error || mismatch,error ? -1 : color,error ? -1 : shadow,bytes,
                    !error && mismatch && deletion && !afterDeletionMismatch);
            }
            void Submit(GraphicsBuffer source,int size,int offset,Action<AsyncGPUReadbackRequest> verify)
            {
                void Receive(AsyncGPUReadbackRequest request)
                {
                    bool failed = !request.done || request.hasError;
                    try { if (!failed) verify(request); }
                    catch { failed = true; }
                    finally { Finish(failed); }
                }
                bytes += size;
#if UNITY_EDITOR
                if (SynchronousInspection)
                {
                    AsyncGPUReadbackRequest request;
                    try
                    {
                        request = AsyncGPUReadback.Request(source,size,offset);
                        ++Readbacks;
                        request.WaitForCompletion();
                    }
                    catch { Finish(true); return; }
                    Receive(request);
                    return;
                }
#endif
                try { new RidgePlantSubmission.Readback(Receive).Request(source,size,offset); ++Readbacks; }
                catch { bytes -= size; Finish(true); }
            }
            Submit(args,bins*Args.size,firstCommand*Args.size,request =>
            {
                var actual = request.GetData<Args>();
                for (int i = 0; i < bins; ++i)
                {
                    var a = actual[i];
                    var e = commands[i];
                    if (i < levels) color = checked(color+(int)a.instanceCount);
                    else shadow = checked(shadow+(int)a.instanceCount);
                    bool metadata = a.indexCountPerInstance != e.indexCountPerInstance ||
                        a.startIndex != e.startIndex || a.baseVertexIndex != e.baseVertexIndex || a.startInstance != 0;
                    mismatch |= metadata || a.instanceCount != e.instanceCount;
                    uint remaining = e.instanceCount - (removeAt[i] < 0 ? 0u : 1u);
                    afterDeletionMismatch |= metadata || a.instanceCount != remaining;
                }
            });
            Submit(visible,count*sizeof(uint),firstCommand*capacity*sizeof(uint),request =>
            {
                var actual = request.GetData<uint>();
                for (int i = 0; i < bins; ++i)
                {
                    int first = i*capacity;
                    for (int j = 0; j < commands[i].instanceCount; ++j)
                    {
                        uint slot = actual[first+j];
                        mismatch |= slot != slots[first+j];
                        int source = removeAt[i] >= 0 && j >= removeAt[i] ? j+1 : j;
                        if (source < commands[i].instanceCount) afterDeletionMismatch |= slot != slots[first+source];
                    }
                }
            });
            if (positions!=null)
                Submit(visible,PositionWords(capacity)*sizeof(uint),PositionBase(visible.count,capacity)*sizeof(uint),
                    request=>{
                        var actual=request.GetData<Vector2>();
                        for (int i=0;i<positions.Length;i++)
                        {
                            if (actual[i].Equals(positions[i])) VerifiedPositions++;
                            else
                            {
                                PositionMismatches++;
                                mismatch=afterDeletionMismatch=true;
                            }
                        }
                    });
        }
#endif
    }
}
