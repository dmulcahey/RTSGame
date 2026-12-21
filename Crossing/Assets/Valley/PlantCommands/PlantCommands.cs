#nullable enable
using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine.Rendering;

namespace Crossing
{
    // Unity owns all three TempJob arrays once they are published. Keep pointer
    // access and the unsafe compiler option confined to this assembly.
    public static class PlantCommands
    {
        private static unsafe T* Copy<T>(NativeArray<T> source,int count) where T:unmanaged
        {
            long bytes=(long)count*sizeof(T);
            var input=source.GetUnsafeReadOnlyPtr();
            var result=(T*)UnsafeUtility.Malloc(bytes,16,Allocator.TempJob);
            if(result==null) throw new OutOfMemoryException();
            UnsafeUtility.MemCpy(result,input,bytes);
            return result;
        }

        public static unsafe void Emit(BatchCullingOutput output,NativeArray<int> visible,int count,
            NativeArray<BatchDrawCommand> commands,NativeArray<BatchDrawRange> ranges,int draws)
        {
            if(output.drawCommands.Length!=1 || count<=0 || count>visible.Length ||
                draws<=0 || draws>count || draws>commands.Length || draws>ranges.Length)
                throw new ArgumentOutOfRangeException();
            int next=0;
            for(int i=0;i<draws;i++)
            {
                var command=commands[i];
                var range=ranges[i];
                if(command.visibleOffset!=next || command.visibleCount==0 || command.visibleCount>count-next ||
                    range.drawCommandsBegin!=i || range.drawCommandsCount!=1 ||
                    range.drawCommandsType!=BatchDrawCommandType.Direct)
                    throw new ArgumentException("Plant command outside its camera selection.");
                next+=(int)command.visibleCount;
            }
            if(next!=count) throw new ArgumentException("Unclaimed visible plant rows.");

            BatchCullingOutputDrawCommands result=default;
            try
            {
                result.visibleInstances=Copy(visible,count);
                result.drawCommands=Copy(commands,draws);
                result.drawRanges=Copy(ranges,draws);
                result.visibleInstanceCount=count;
                result.drawCommandCount=result.drawRangeCount=draws;
                output.drawCommands[0]=result;
            }
            catch
            {
                if(result.visibleInstances!=null) UnsafeUtility.Free(result.visibleInstances,Allocator.TempJob);
                if(result.drawCommands!=null) UnsafeUtility.Free(result.drawCommands,Allocator.TempJob);
                if(result.drawRanges!=null) UnsafeUtility.Free(result.drawRanges,Allocator.TempJob);
                throw;
            }
        }
    }
}
