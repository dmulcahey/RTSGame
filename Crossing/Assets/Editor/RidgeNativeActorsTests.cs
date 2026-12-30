#nullable enable
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Crossing.Editor
{
    public static class RidgeNativeActorsTests
    {
        private static void Check(bool value,string issue)
        {
            if(!value) throw new InvalidOperationException(issue);
        }

        private static void Reject<T>(Action action) where T:Exception
        {
            try { action(); }
            catch(T) { return; }
            throw new InvalidOperationException("Unexpected actor ownership transition.");
        }

        private sealed class ShortColumn : IActorAllocator
        {
            internal readonly RidgeNativeActors Storage=new();
            public IActorList<T> AllocateList<T>(int capacity) where T:unmanaged =>
                Storage.AllocateList<T>(capacity);
            public IActorColumn<T> Allocate<T>(int length,bool bits=false) where T:unmanaged =>
                Storage.Allocate<T>(typeof(T)==typeof(int) ? length-1 : length,bits);
        }

        private static void Released(RidgeNativeActors rows) =>
            Check(rows.Allocations>0 && rows.Allocations==rows.Releases && rows.LiveBytes==0 &&
                rows.PeakBytes>0,"Unbalanced native actor ownership.");

        private static void NativeColumnStride(RidgeNativeActors pool)
        {
            const int marker=unchecked((int)0x89abcdef);
            var ids=pool.Allocate<int>(2);
            using(ids)
            using(var positions=pool.Allocate<double>(2))
            {
                ids.Span[1]=marker;
                positions.Span[1]=-3.5;
                var idBytes=MemoryMarshal.AsBytes(ids.Span);
                var positionBytes=MemoryMarshal.AsBytes(positions.Span);
                Check(idBytes.Length==8 && BinaryPrimitives.ReadInt32LittleEndian(idBytes.Slice(4))==marker &&
                    positionBytes.Length==16 && BinaryPrimitives.ReadInt64LittleEndian(positionBytes.Slice(8))==
                    BitConverter.DoubleToInt64Bits(-3.5),"The native ID or position column has the wrong byte stride.");
            }
            Reject<ObjectDisposedException>(()=>{ _=ids.Span.Length; });
        }

        private static RecordedMatch Solo(Duel game,bool native)
        {
            var storage=new RidgeNativeActors();
            if(native)
            {
                var failure=new ShortColumn();
                Reject<InvalidOperationException>(()=>game.OwnActorColumns(failure));
                Released(failure.Storage);
            }
            using var lease=native ? game.OwnActorColumns(storage) : null;
            if(native) Reject<InvalidOperationException>(()=>game.OwnActorColumns(storage));
            using var history=game.Record(snapshotEvery:1,watch:true);
            var commit=new Directive(Maneuver.Commit,1);
            Check(game.Apply(0,commit) && game.Apply(1,commit) && game.AllActiveSeatsReady,
                "Failed solo commitment.");
            game.Step();
            game.Step();
            var saved=history.Capture();
            Check(saved.EndTick==2 && saved.InputCount==2,"The solo journal did not advance through both steps.");
            if(lease!=null)
            {
                history.Dispose();
                lease.Dispose();
                lease.Dispose();
                Check(storage.BitSets>0,"Actor enrollment used no native membership.");
                Released(storage);
                Check(lease.Rows>0 && lease.Worlds==1,"Empty native game.");
                Reject<ObjectDisposedException>(()=>game.OwnActorColumns(storage));
            }
            return saved;
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Run()
        {
            var pool=new RidgeNativeActors();
            NativeColumnStride(pool);
            using(var words=pool.Allocate<uint>(3,true))
            using(var wide=pool.Allocate<ulong>(3,true))
            {
                Reject<ArgumentException>(()=>pool.Allocate<int>(1,true));
                Check(words.Span.Length==3 && wide.Span.Length==3 && words.Span[2]==0 &&
                    wide.Span[2]==0 && pool.BitSets==2,"Bad native bit storage.");
                words.Span[2]=uint.MaxValue;
                wide.Span[2]=1UL<<63;
                Check(words.Span[2]==uint.MaxValue && wide.Span[2]==1UL<<63,"Lost membership at the final word.");
            }
            using(var list=pool.AllocateList<int>(2))
            {
                list.Add(2); list.Add(7);
                Reject<InvalidOperationException>(()=>list.Add(0));
                Check(list.Count==2 && list.Rows[1]==7,"List overflow changed a committed row.");
                list.Clear();
                list.Add(5);
                Check(list.Rows.Length==1 && list.Rows[0]==5 && pool.Appends==3,"Stale native list prefix.");
            }
            Released(pool);
            var managedGame=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true);
            var opening=managedGame.Deployment ?? throw new InvalidOperationException("Missing paired deployment.");
            // A fresh public survey can draw different private deposits. Give
            // both independent worlds the same realized authority inputs.
            var nativeGame=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,opening.Config,
                solo:true,survey:opening.Map);
            Check(nativeGame.Deployment is { } nativeOpening && opening.Map.SameSurvey(nativeOpening.Map) &&
                opening.Map.SameDeposits(nativeOpening.Map) && opening.Config.Equals(nativeOpening.Config),
                "The parity worlds have different authority inputs.");
            var control=Solo(managedGame,false);
            var native=Solo(nativeGame,true);
            Check(native.Encode().SequenceEqual(control.Encode()),"Native and managed journals differ.");
            native.Verify();
            var playback=new RidgeWatch(native);
            using var owner=new RidgeWatchActors();
            owner.Replace(playback);
            var replay=owner.Storage!;
            playback.Seek(native.EndTick);
            int tick=playback.Tick;
            long releases=replay.Releases;
            playback.VerifyEditorActorKeysAfterRewind(native.StartTick);
            Check(replay.Releases>releases && replay.LiveBytes>0,"Rewind retained the prior world's columns.");
            playback.Seek(tick);
            Check(playback.Tick==tick,"Failed to restore native checkpoint.");
            var live=new RidgeWatch(Side.FarShore,RidgeConfig.Standard,RidgeMap.Generate(68231),0);
            owner.Replace(live);
            Released(replay);
            var rows=owner.Storage!;
            owner.Replace(live);
            Check(rows==owner.Storage && rows.LiveBytes>0,"Duplicate enrollment replaced a live owner.");
            using(var collision=new RidgeWatchActors())
            {
                Reject<InvalidOperationException>(()=>collision.Replace(live));
                Check(collision.Current==null && owner.Current==live,"Failed enrollment stole a live owner.");
            }
            const int micros=(1000000+Duel.Rate-1)/Duel.Rate;
            live.Advance(micros);
            live.PollLive(micros);
            var published=live.Observe(RidgeWatch.All);
            int issued=published.Tick;
            Reject<InvalidOperationException>(()=>live.OwnActorColumns(new RidgeNativeActors()));
            owner.Replace(null);
            Released(rows);
            Check(owner.Current==null && published.Tick==issued && published.Units.Length>0,
                "A detached publication depended on retired columns.");
            Debug.Log("Native actor ownership, rewind keys, column strides, worker drain and journals passed.");
        }
    }
}
