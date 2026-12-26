#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Exercise the actual packed directory with and without offset
        // native-style slices. Cross the first group fold and a partial tail.
        internal static void CheckDirtyGroups(bool bind)
        {
            const int width=sizeof(uint)*8,tail=width*width;
            var roster=new ActorRoster(2);
            var hot=roster.Hot;
            var allocator=new GridAllocator();
            Unit Worker(int id,int seat=0) => new Unit(id,seat,Hull.Worker,0,0,Side.Custodians);
            void Check(bool ok,string label)
            {
                if(!ok) throw new InvalidOperationException("Dirty groups: "+label);
            }
            void CheckRows(bool knowledge,bool sparse,params int[] expected)
            {
                var words=knowledge ? hot.KnowledgeDirty : hot.ReportDirty;
                var cursor=knowledge ? hot.KnowledgeWords : hot.ReportWords;
                var full=new uint[words.Length];
                foreach(int row in expected) full[row>>5]|=1u<<(row&31);
                Check(words.SequenceEqual(full),"stale physical bit");
                long read=hot.DirtyBytesVisited,clear=hot.DirtyBytesCleared;
                int last=-1;
                foreach(int word in cursor)
                {
                    Check(word>last && word<words.Length,"range order or bound");
                    last=word;
                    full[word]=0;
                }
                Check(full.All(x=>x==0),"missing dirty word");
                if(knowledge) hot.ClearKnowledgeDirty(); else hot.ClearReportDirty();
                read=hot.DirtyBytesVisited-read;
                clear=hot.DirtyBytesCleared-clear;
                int bytes=words.Length*sizeof(uint);
                Check(clear==read && (sparse ? clear<bytes : clear==bytes),"unexpected byte balance");
                Check(words.SequenceEqual(full),"stale bit after clear");
            }
            try
            {
                for(int i=0;i<=tail;i++) roster.Add(Worker(i+1));
                hot.DirtyKnowledge(0);
                hot.DirtyKnowledge(tail);
                if(bind) hot.Bind(allocator);
                CheckRows(false,false,Enumerable.Range(0,hot.Count).ToArray());
                CheckRows(true,true,0,tail);
                CheckRows(false,true);
                hot.DirtyReport(tail);
                hot.DirtyKnowledge(tail);
                if(bind)
                {
                    int live=allocator.Live;
                    allocator.ShortMask=true;
                    try { hot.Reserve(2*hot.Count+1); throw new Exception("Accepted a short dirty mask"); }
                    catch(InvalidOperationException e) when(e.Message=="Invalid actor column capacity.") { }
                    Check(allocator.Live==live && !allocator.ShortMask,"failed grow escaped its owner");
                }
                hot.Reserve(2*hot.Count+1);
                var moved=hot.At(tail);
                var retired=hot.At(0);
                roster.Remove(retired);
                Check(moved.Row==0,"tail did not move");
                roster.Add(Worker(retired.Id,1));
                CheckRows(true,true,0);
                CheckRows(false,true,0,tail);
                // Reverse the distribution and write each group twice.
                var rows=Enumerable.Range(0,tail/width+1).Select(i=>i*width).Reverse().ToArray();
                foreach(int row in rows)
                {
                    hot.DirtyKnowledge(row); hot.DirtyKnowledge(row);
                    hot.DirtyReport(row); hot.DirtyReport(row);
                }
                CheckRows(true,false,rows);
                CheckRows(false,false,rows);
                hot.DirtyReport(width);
                hot.DirtyKnowledge(tail);
                try { hot.DirtyKnowledge(hot.Count); throw new Exception("Stale dirty row accepted"); }
                catch(ArgumentOutOfRangeException) { }
                CheckRows(true,true,tail);
                CheckRows(false,true,width);
                hot.DirtyKnowledge(tail);
                roster.Clear();
                roster.Add(Worker(1));
                CheckRows(true,true);
                CheckRows(false,false,0);
                Console.WriteLine($"PASS dirty word coverage bound={bind} visited={hot.DirtyBytesVisited} cleared={hot.DirtyBytesCleared}");
            }
            finally { hot.Close(); }
            Check(allocator.Live==0,"retained native columns");
        }

        // Exercise the same phase list across host storage, late attachment
        // and a failed replacement. The sight allocator can return a short
        // retirement list without damaging any actor columns.
        private void CheckPhaseList(Duel other)
        {
            const int first=ActorRoster.IndexFrom;
            var allocator=new SightAllocator();
            var rows=new PhaseList<int>(ColumnUse.Knowledge);
            void Fill(int bound)
            {
                if(!rows.Rows.IsEmpty) throw new Exception("Previous phase prefix survived.");
                for(int i=0;i<bound;i++) rows.Add(i);
                try { rows.Add(-1); throw new Exception("Spare row escaped the phase bound."); }
                catch(InvalidOperationException e) when(e.Message=="Phase list exhausted.") { }
                if(!rows.Rows.SequenceEqual(Enumerable.Range(0,bound).ToArray()))
                    throw new Exception("Phase overflow changed the initialized rows.");
            }
            if(PhaseList<int>.Reservation(int.MaxValue,int.MaxValue-1)!=int.MaxValue ||
                PhaseList<int>.Reservation(3*first,first)!=3*first)
                throw new Exception("Large phase growth lost the requested capacity.");
            rows.Begin(this,2*first);
            Fill(2*first);
            using(var lease=OwnActorColumns(allocator))
            {
                int issued=allocator.Store.Issued;
                rows.Begin(this,first);
                Fill(first);
                if(allocator.Store.Issued!=issued+1) throw new Exception("Missed late list attachment.");
                int live=allocator.Store.Live;
                allocator.ShortRetirements=true;
                try { rows.Begin(this,first+1); throw new Exception("Accepted a short replacement."); }
                catch(InvalidOperationException e) when(e.Message=="Invalid phase list storage.") { }
                if(allocator.ShortRetirements || allocator.Store.Live!=live ||
                    !rows.Rows.SequenceEqual(Enumerable.Range(0,first).ToArray()))
                    throw new Exception("Failed growth lost the old batch or leaked storage.");
                rows.Begin(this,first+1);
                Fill(first+1);
                try { rows.Begin(other,first); throw new Exception("Foreign phase owner accepted."); }
                catch(InvalidOperationException e) when(e.Message=="Foreign phase list.") { }
                rows.Begin(this,0);
                Fill(0);
                rows.Begin(this,2*first);
                Fill(2*first);
                if(allocator.Store.Issued!=issued+3 || allocator.Store.Live!=live)
                    throw new Exception("Warm phase storage replaced or retained a live block.");
            }
            if(allocator.Store.Live!=0) throw new Exception("Retired phase list still allocated.");
            try { rows.Begin(this,first); throw new Exception("Retired phase list reused."); }
            catch(ObjectDisposedException) { }
        }

        internal void CheckActorColumns()
        {
            void Check(bool value,string message)
            {
                if(!value) throw new InvalidOperationException("Actor columns: "+message);
            }
            var hot=units.Hot;
            void Verify()
            {
                Check(hot.Count==units.Count,"packed length");
                var order=units.Select(a=>a.Id).ToArray();
                Check(order.Distinct().Count()==hot.Count && order.All(id=>Find(id)!=null),"duplicate or missing rank");
                for(int row=0;row<hot.Count;row++)
                {
                    var a=hot.At(row);
                    Check(units[hot.Rank(row)]==a,"inverse rank");
                    Check(a.Row==row && a.Generation>0 && Find(a.Id)==a && hot.Resolve(a.Key)==a,"stale or missing row");
                }
            }
            var actor=units[0];
            var first=actor.Key;
            var initial=SaveState();
            var fork=RestoreState(initial,Scale);
            Check(fork.units.Hot.Resolve(first)==null && fork.SaveState().SequenceEqual(initial),"cross-world handle or cold restore");
            fork.CheckPhaseList(this);
            while(units.Count<2*ActorRoster.IndexFrom) RidgeAdd(actor.Seat,Hull.Worker,(actor.MapX,actor.MapY));
            Verify();
            var tail=units[units.Count-1];
            int Builders()
            {
                int count=0,cursor=0;
                while(hot.NextBuilding(ref cursor) is Unit found)
                {
                    Check(found.State==Work.Build && found.Row==cursor-1,"stale builder row");
                    count++;
                }
                return count;
            }
            int builders=Builders();
            Check(builders==units.Count(x=>x.State==Work.Build),"initial construction selection");
            var previous=tail.Key;
            var priorOrder=units.Skip(1).Select(a=>a.Id).ToArray();
            int row=tail.Row;
            var version=units.MembershipVersion;
            ulong at=hot.PositionVersion,condition=hot.VitalVersion;
            hot.ClearKnowledgeDirty();
            hot.ClearReportDirty();
            var mark=hot.ClearedReportVersion;
            Check(mark==hot.ReportVersion && hot.ReportDirty[row>>5]==0,"stale presentation reader");
            ulong knowledge=hot.KnowledgeVersion;
            tail.X=tail.X+0.25;
            Check(hot.KnowledgeVersion==knowledge && hot.KnowledgeDirty[row>>5]==0,"sub-cell move dirtied rounded sight");
            Check(hot.ReportVersion!=mark && hot.ReportDirty[row>>5]==(1u<<(row&31)),"missed subcell motion");
            tail.BuildTicks++;
            Check(hot.PositionVersion==at+1 && hot.VitalVersion==condition+1 &&
                hot.X[row]==tail.X && hot.BuildTicks[row]==tail.BuildTicks,"write-through or revision");
            Check(hot.KnowledgeVersion>knowledge && hot.KnowledgeDirty[row>>5]==(1u<<(row&31)),"completion edge did not dirty sight");
            hot.ClearKnowledgeDirty();
            Check(hot.ReportDirty[row>>5]!=0 && hot.ClearedReportVersion==mark,"knowledge consumed publication");
            hot.ClearReportDirty();
            mark=hot.ReportVersion;
            knowledge=hot.KnowledgeVersion;
            tail.Y=hot.Y[row]; tail.Health=hot.Health[row];
            Check(hot.PositionVersion==at+1 && hot.VitalVersion==condition+1,"no-op changes a revision");
            Check(mark==hot.ReportVersion && hot.ReportDirty[row>>5]==0,"no-op dirtied presentation");
            tail.TargetX++; tail.GatherLoad++; tail.EscortId=actor.Id;
            Check(knowledge==hot.KnowledgeVersion,"unrelated orders dirtied observation");
            Check(hot.ReportDirty[row>>5]==(1u<<(row&31)),"private update skipped publication");
            hot.ClearReportDirty();
            tail.Heading++;
            Check(hot.KnowledgeDirty[row>>5]==(1u<<(row&31)),"heading change missed its reader");
            tail.State=Work.Build;
            Check(Builders()==builders+1,"dispatched builder missing");
            var iter=units.GetEnumerator();
            Check(iter.MoveNext(),"empty roster");
            Check(units.Remove(actor) && units.MembershipVersion!=version && hot.Resolve(first)==null,"removed key survived");
            try { iter.MoveNext(); throw new Exception("stale iterator"); }
            catch(InvalidOperationException) { }
            try { hot.SetTargetX(actor,0); throw new Exception("stale column access"); }
            catch(InvalidOperationException) { }
            Check(hot.Resolve(previous)==tail && tail.Row!=row && hot.TargetX[tail.Row]==tail.TargetX &&
                hot.GatherLoad[tail.Row]==1 && hot.EscortId[tail.Row]==actor.Id &&
                units.Select(a=>a.Id).SequenceEqual(priorOrder),"moved row changed order or payload");
            Check((hot.ReportDirty[tail.Row>>5]&(1u<<(tail.Row&31)))!=0,"moved row lost dirty state");
            try { hot.DirtyReport(hot.Count); throw new Exception("stale report row accepted"); }
            catch(ArgumentOutOfRangeException) { }
            var x=tail.X;
            var replacement=RidgeAdd(actor.Seat,Hull.Worker,(actor.MapX,actor.MapY));
            Check(replacement.Key.Slot==first.Slot && replacement.Generation!=first.Generation &&
                hot.Resolve(first)==null && replacement.EscortId==0 && replacement.GatherLoad==0,"slot reuse or stale seed");
            Check(Builders()==builders+1,"compaction or reuse duplicated worker");
            tail.State=Work.Idle;
            Check(Builders()==builders,"cancelled builder still reserved");
            actor.X++; actor.Health--;
            Check(hot.X[tail.Row]==x && replacement.Health==replacement.Maximum,"detached write reached a live row");
            units.Add(actor);
            Check(Find(actor.Id)==actor && actor.Generation!=first.Generation && hot.Resolve(first)==null,"ABA after return");
            var stable=units.MembershipVersion;
            try { units.Add(actor); throw new Exception("duplicate accepted"); }
            catch(InvalidOperationException) { }
            Check(units.MembershipVersion==stable && hot.Count==units.Count,"failed mutation published membership");
            var retired=replacement.Key;
            var impact=(replacement.X,replacement.Y);
            replacement.Health=0;
            Check(units.RetireDead()==1 && hot.Resolve(retired)==null,"casualty did not retire");
            Check(replacement.Health==0 && (replacement.X,replacement.Y)==impact,"lost impact after retirement");
            try { replacement.X++; throw new Exception("retired write accepted"); }
            catch(InvalidOperationException) { }
            try { units.Add(replacement); throw new Exception("dead actor reattached"); }
            catch(InvalidOperationException) { }
            Verify();
            var retained=units.Where((a,i)=>i%3!=0).ToArray();
            int atRank=0;
            units.RemoveAll(_=>atRank++%3==0);
            Check(units.SequenceEqual(retained),"bulk retirement reordered survivors");
            Verify();
        }
    }

    public static partial class DuelChecks
    {
        internal static void ActorColumnsChecks()
        {
            var game=CapacityGame(solo:false);
            CapacityStart(game);
            game.CheckActorColumns();
            Duel.CheckDirtyGroups(false);
            Duel.CheckDirtyGroups(true);
            Console.WriteLine("PASS packed actor authority, stable identity, compaction, release, stale writes and restore");
        }
    }
}
