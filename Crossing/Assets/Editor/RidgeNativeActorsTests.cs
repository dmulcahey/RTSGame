#nullable enable
using System;
using System.Linq;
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
            public IActorColumn<T> Allocate<T>(int length) where T:unmanaged =>
                Storage.Allocate<T>(typeof(T)==typeof(int) ? length-1 : length);
        }

        private static void Released(RidgeNativeActors rows) =>
            Check(rows.Allocations>0 && rows.Allocations==rows.Releases && rows.LiveBytes==0 &&
                rows.PeakBytes>0,"Unbalanced native actor ownership.");

        private static RecordedMatch Solo(bool native)
        {
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true);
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
            Check(game.Apply(0,commit) && game.Apply(1,commit),"Failed solo commitment.");
            game.Step();
            game.Step();
            var saved=history.Capture();
            if(lease!=null)
            {
                history.Dispose();
                lease.Dispose();
                lease.Dispose();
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
            var control=Solo(false);
            var native=Solo(true);
            Check(native.Encode().SequenceEqual(control.Encode()),"Native and managed journals differ.");
            native.Verify();
            var playback=new RidgeWatch(native);
            using var owner=new RidgeWatchActors();
            owner.Replace(playback);
            var replay=owner.Storage!;
            playback.Seek(native.EndTick);
            int tick=playback.Tick;
            long releases=replay.Releases;
            playback.Seek(native.StartTick);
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
            Debug.Log("Native actor ownership, failed enrollment, playback, worker drain and journals passed.");
        }
    }
}
