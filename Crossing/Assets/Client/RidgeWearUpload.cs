#nullable enable
using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Slot zero is reserved for empty cells. Dirty slots include the full
    // gutter and both channels, even if only a single sample changed.
    internal sealed class RidgeWearUpload : IDisposable
    {
        internal const int Row=16, Pitch=RidgeSurfaceWear.Span+2, Size=Row*Pitch;
        private const int Channels=2, MaxRuns=16, LargestStage=6, MaxSparse=1<<LargestStage;
        private readonly int[] dirty=new int[Row];
        private readonly int[] cell=new int[Row*Row], touched=new int[Row*Row];
        private int allocated;
        internal bool Remapped { get; private set; }
        private readonly (int Slot,int Width,int Height,int Start)[] runs=new (int,int,int,int)[MaxRuns];
        private readonly Texture2D?[] stages=new Texture2D?[LargestStage+2]; // 1..64 slots and the full atlas
        internal int Count { get; private set; }
        internal int Runs { get; private set; }
        internal int Width { get; private set; }
        internal int Height { get; private set; }
        private int stage;
        internal static int Offset(int slot) => (slot%Row+slot/Row*Size)*Pitch*Channels;
        internal static bool Supported => (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic)!=0 &&
            SystemInfo.SupportsTextureFormat(TextureFormat.RG16);

        internal int Patch(int key,int tick,byte[] lookup,byte[] pixels)
        {
            int slot=lookup[key];
            if (slot==0)
            {
                if (allocated<cell.Length-1) slot=++allocated;
                else
                {
                    slot=1;
                    for (int i=2;i<cell.Length;i++)
                        if (touched[i]<touched[slot]) slot=i;
                    if (touched[slot]==tick) return -1;
                    lookup[cell[slot]]=0;
                    Mark(slot); // Even an empty replacement must erase the evicted patch.
                    int start=Offset(slot);
                    for (int j=0;j<Pitch;j++) Array.Clear(pixels,start+j*Size*2,Pitch*2);
                }
                cell[slot]=key;
                lookup[key]=(byte)slot;
                Remapped=true;
            }
            touched[slot]=tick;
            return slot;
        }

        internal void Mark(int slot)
        {
            int y=slot/Row, bit=1<<(slot%Row);
            if ((dirty[y]&bit)!=0) return;
            dirty[y]|=bit;
            Count++;
        }

        internal void Clear()
        {
            Array.Clear(dirty,0,dirty.Length);
            Count=Runs=0;
            Remapped=false;
        }

        // Coalesce horizontal neighbors and pack the strips into one upload.
        // A strip never crosses a staging row. Bound both upload and command
        // counts. A dense or fragmented report takes the one-copy full path.
        internal void Plan()
        {
            Runs=0;
            int slots=1;
            stage=0;
            while (slots<Count && slots<MaxSparse) { slots*=2; stage++; }
            int width=Math.Min(slots,Row), used=0;
            if (Count<=MaxSparse)
            {
                for (int y=0;y<Row;y++)
                {
                    int mask=dirty[y];
                    for (int x=0;mask!=0;)
                    {
                        while ((mask&1)==0) { mask>>=1; x++; }
                        int start=x;
                        while ((mask&1)!=0) { mask>>=1; x++; }
                        int length=x-start;
                        if (used%width+length>width) used+=width-used%width;
                        if (used+length>MaxSparse) { Full(); return; }
                        int slot=y*Row+start;
                        // Rows that line up in both textures form one rectangle.
                        int prior=Runs-1;
                        while (prior>=0)
                        {
                            var r=runs[prior];
                            if (r.Width==length && r.Slot+r.Height*Row==slot && r.Start+r.Height*width==used)
                                break;
                            prior--;
                        }
                        if (prior>=0) runs[prior].Height++;
                        else
                        {
                            if (Runs==MaxRuns) { Full(); return; }
                            runs[Runs++]=(slot,length,1,used);
                        }
                        used+=length;
                    }
                }
                while (used>slots) { slots*=2; stage++; }
                Width=width*Pitch;
                Height=slots/width*Pitch;
            }
            else Full();
        }

        private void Full()
        {
            Runs=0;
            Width=Height=Size;
            stage=stages.Length-1;
        }

        internal (int X,int Y,int SrcX,int SrcY,int Width,int Height) Region(int index)
        {
            var (slot,length,height,start)=runs[index];
            int sourceRow=Width/Pitch;
            return (slot%Row*Pitch,slot/Row*Pitch,start%sourceRow*Pitch,start/sourceRow*Pitch,
                length*Pitch,height*Pitch);
        }

        internal void Pack(ReadOnlySpan<byte> pixels,Span<byte> destination)
        {
            for (int i=0;i<Runs;i++)
            {
                var r=Region(i);
                for (int y=0;y<r.Height;y++)
                    pixels.Slice(((r.Y+y)*Size+r.X)*Channels,r.Width*Channels)
                        .CopyTo(destination.Slice(((r.SrcY+y)*Width+r.SrcX)*Channels));
            }
        }

        internal void Publish(Texture2D atlas,byte[] pixels,bool regions)
        {
            if (atlas.isReadable)
            {
                // A copy destination loses its CPU alias permanently here.
                // Devices without region copies keep the original direct path.
                atlas.SetPixelData(pixels,0);
                atlas.Apply(false,regions);
            }
            else if (Count>0)
            {
                Plan();
                var source=stages[stage]??=new Texture2D(Width,Height,TextureFormat.RG16,false,true)
                    { name="Ground wear transfer" };
                if (Runs==0) source.SetPixelData(pixels,0);
                else Pack(pixels,source.GetPixelData<byte>(0).AsSpan());
                source.Apply(false,false);
                if (Runs==0) Graphics.CopyTexture(source,atlas);
                for (int i=0;i<Runs;i++)
                {
                    var r=Region(i);
                    Graphics.CopyTexture(source,0,0,r.SrcX,r.SrcY,r.Width,r.Height,atlas,0,0,r.X,r.Y);
                }
            }
            Clear();
        }

        internal static void Release(Texture2D? texture)
        {
            if (texture==null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying) { Object.DestroyImmediate(texture); return; }
#endif
            Object.Destroy(texture);
        }

        public void Dispose()
        {
            Clear();
            allocated=0;
            for (int i=0;i<stages.Length;i++)
            {
                Release(stages[i]);
                stages[i]=null;
            }
        }
    }
}
