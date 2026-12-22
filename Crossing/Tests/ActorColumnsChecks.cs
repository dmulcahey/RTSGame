#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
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
            Console.WriteLine("PASS packed actor authority, stable identity, compaction, release, stale writes and restore");
        }
    }
}
