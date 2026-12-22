#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using Object=UnityEngine.Object;

namespace Crossing
{
    // Match RidgeWalkerRow in WalkerPose.hlsl. Float4 rows avoid native matrix
    // packing differences. Only the current transform needs a normal matrix.
    // The shader's serial is cosmetic. The CPU owns the full actor key and
    // admits only a matching previous primary draw on the same mesh.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct RidgeMetalPose
    {
        internal const int Bytes=18*4*sizeof(float);
        internal readonly Vector4 WorldX, WorldY, WorldZ;
        internal readonly Vector4 NormalX, NormalY, NormalZ;
        internal readonly Vector4 State, Deck, Plant, Swing;
        internal readonly Vector4 PreviousX, PreviousY, PreviousZ;
        internal readonly Vector4 PreviousGait, PreviousDeck, PreviousPlant, PreviousSwing, PreviousSupport;

        // The inverse linear block of an affine matrix depends only on
        // its basis. Require every bit, including the sign of zero.
        private static bool SameBasis(in Vector4 a,in Vector4 b) =>
            BitConverter.SingleToInt32Bits(a.x)==BitConverter.SingleToInt32Bits(b.x) &&
            BitConverter.SingleToInt32Bits(a.y)==BitConverter.SingleToInt32Bits(b.y) &&
            BitConverter.SingleToInt32Bits(a.z)==BitConverter.SingleToInt32Bits(b.z);

        internal RidgeMetalPose(Matrix4x4 pose,float serial,float stride,float weight,float loss,
            Vector4 deck,Vector4 plant,Vector4 swing,
            Matrix4x4 previousPose,Vector4 previousGait,Vector4 previousDeck,
            Vector4 previousPlant,Vector4 previousSwing,Vector4 previousSupport,in RidgeMotion.Interval interpolation,
            in RidgeMetalPose cached,bool sameSlot,out bool reused)
        {
            WorldX=pose.GetRow(0);
            WorldY=pose.GetRow(1);
            WorldZ=pose.GetRow(2);
            // Use Unity's affine inverse, as for resident vegetation. Scaling
            // is independent on each axis, including on the articulated legs.
            reused=sameSlot && SameBasis(WorldX,cached.WorldX) &&
                SameBasis(WorldY,cached.WorldY) && SameBasis(WorldZ,cached.WorldZ);
            if (reused)
            {
                NormalX=cached.NormalX;
                NormalY=cached.NormalY;
                NormalZ=cached.NormalZ;
            }
            else
            {
                Matrix4x4 inverse=default;
                if(!Matrix4x4.Inverse3DAffine(pose,ref inverse))
                    throw new ArgumentException("Singular walker transform.",nameof(pose));
                NormalX=inverse.GetRow(0);
                NormalY=inverse.GetRow(1);
                NormalZ=inverse.GetRow(2);
            }
            // Normals use only the linear inverse. Reuse its three unused
            // translation words for the far endpoint and clock fraction.
            // The near endpoint occupies XZ translation until Classify runs.
            // Height is the terrain sample, and previous matrices stay intact.
            NormalY.w=interpolation.Fraction;
            NormalX.w=interpolation.To.x;
            NormalZ.w=interpolation.To.y;
            if(interpolation.Fraction!=0)
            {
                if(!(interpolation.Fraction>0 && interpolation.Fraction<1))
                    throw new ArgumentException("Unbounded walker interpolation.",nameof(interpolation));
                WorldX.w=interpolation.From.x;
                WorldZ.w=interpolation.From.y;
            }
            State=new Vector4(stride,weight,loss,serial);
            Deck=deck;
            Plant=plant;
            Swing=swing;
            // A cut must remove the outgoing data from the actual upload,
            // even on a reused slot or a draw without a motion pass.
            bool valid=previousGait.w>=0;
            PreviousX=valid ? previousPose.GetRow(0) : default;
            PreviousY=valid ? previousPose.GetRow(1) : default;
            PreviousZ=valid ? previousPose.GetRow(2) : default;
            // Keep only per-actor validity here. The prior clock travels with the draw.
            PreviousGait=valid ? new Vector4(previousGait.x,previousGait.y,previousGait.z,0) : new Vector4(0,0,0,-1);
            PreviousDeck=valid ? previousDeck : default;
            PreviousPlant=valid ? previousPlant : default;
            PreviousSwing=valid ? previousSwing : default;
            // A primary CPU draw on a ramp can precede an indirect draw.
            PreviousSupport=valid ? previousSupport : default;
        }
    }

    // Materials are immutable after creation. The submission owner retires
    // these copies with the last GPU readers of the indirect argument buffers.
    internal sealed class RidgeMetalMaterials : IDisposable
    {
        internal const string Keyword="CROSSING_WALKER_INDIRECT";
        private static readonly int Poses=Shader.PropertyToID("_RidgeWalkerPoses");
        private static readonly int Visible=Shader.PropertyToID("_RidgeWalkerVisible");
        private static readonly int First=Shader.PropertyToID("_RidgeWalkerFirst");
        private static readonly int Positions=Shader.PropertyToID("_RidgeWalkerPositions");
        private static readonly int PreviousTime=Shader.PropertyToID("_RidgeWalkerPreviousTime");
        private static readonly int MotionClass=Shader.PropertyToID("_RidgeWalkerMotionClass");
        private readonly Dictionary<Material,Material> copies=new();
        private bool disposed;

        internal Material For(Material source)
        {
            if(disposed) throw new ObjectDisposedException(nameof(RidgeMetalMaterials));
            if(copies.TryGetValue(source,out var material)) return material;
            material=new Material(source) { hideFlags=HideFlags.HideAndDontSave };
            material.EnableKeyword(Keyword);
            copies.Add(source,material);
            return material;
        }

        internal static void Bind(MaterialPropertyBlock block,GraphicsBuffer poses,GraphicsBuffer visible,
            int offset,int motionClass,int count,float previousTime)
        {
            if((uint)motionClass>2) throw new ArgumentOutOfRangeException(nameof(motionClass));
            int positions=RidgeWalkerCompute.PositionBase(visible.count,count);
            if(count>poses.count || offset<0 || offset>visible.count-RidgeWalkerCompute.ScratchCount(count)-count)
                throw new ArgumentOutOfRangeException(nameof(offset));
            if(poses.stride!=RidgeMetalPose.Bytes || visible.stride!=sizeof(uint))
                throw new ArgumentException("Incorrect walker pose or visibility stride.");
            block.SetBuffer(Poses,poses);
            block.SetBuffer(Visible,visible);
            block.SetInteger(First,offset);
            block.SetInteger(Positions,positions);
            block.SetInteger(MotionClass,motionClass);
            block.SetFloat(PreviousTime,previousTime);
        }

        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
            foreach(var material in copies.Values)
            {
                if(Application.isPlaying) Object.Destroy(material);
                else Object.DestroyImmediate(material);
            }
            copies.Clear();
        }
    }
}
