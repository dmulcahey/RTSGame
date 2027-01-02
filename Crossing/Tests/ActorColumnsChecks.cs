#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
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
                if(!knowledge) Check(hot.OwnerWrites.SequenceEqual(full),"missing private write");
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
                // Report ranges clear both the normal and owner subsets.
                Check(clear==read*(knowledge ? 1 : 2) && (sparse ? read<bytes : read==bytes),
                    "unexpected byte balance");
                Check(words.SequenceEqual(full) && (knowledge || hot.OwnerWrites.SequenceEqual(full)),
                    "stale bit after clear");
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
                hot.At(tail).Heading++;
                Check(hot.OwnerWrites[tail>>5]==0,"pose dirtied a private tail");
                hot.At(tail).TargetX++;
                hot.At(tail).FaceX++;
                Check(hot.OwnerWrites[tail>>5]==1,"later pose cleared an owner write");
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
                // After a clear, remove an interior actor. Earlier rows stay
                // in order while later ranks and the moved tail must remap.
                for(int i=1;i<width;i++) roster.Add(Worker(i+1));
                var actors=roster.ToArray();
                int cut=actors.Length/2;
                Check(roster.Remove(actors[cut]),"interior actor missing");
                for(int i=0;i<roster.Count;i++)
                {
                    var expected=actors[i<cut ? i : i+1];
                    Check(roster[i]==expected && hot.Rank(expected.Row)==i,"interior rank after clear");
                }
                Console.WriteLine($"PASS dirty word coverage bound={bind} visited={hot.DirtyBytesVisited} cleared={hot.DirtyBytesCleared}");
            }
            finally { hot.Close(); }
            Check(allocator.Live==0,"retained native columns");
            Scenario.ObserveDirectOutcome("ACTOR_COLUMNS",bind ? "dirty-groups-bound" : "dirty-groups-managed",
                new { Bound=bind, Live=allocator.Live });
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

        // Identify the two leased maps by their contents, independent of
        // allocation order. A short replacement must leave both maps live.
        private sealed class RankAllocator : IActorAllocator
        {
            internal readonly GridAllocator Store=new();
            internal readonly List<IActorColumn<int>> Columns=new();
            internal readonly List<IActorColumn<uint>> Masks=new();
            internal int ShortAt=-1,ShortMaskAt=-1;
            public IActorList<T> AllocateList<T>(int capacity) where T:unmanaged =>
                Store.AllocateList<T>(capacity);
            public IActorColumn<T> Allocate<T>(int length,bool bits=false) where T:unmanaged
            {
                if(typeof(T)==typeof(int) && Columns.Count==ShortAt) length--;
                if(typeof(T)==typeof(uint) && Masks.Count==ShortMaskAt) length--;
                var column=Store.Allocate<T>(length,bits);
                if(column is IActorColumn<uint> words) Masks.Add(words);
                if(column is IActorColumn<int> integers) Columns.Add(integers);
                return column;
            }
        }

        private void CheckRankLease(Unit[] retained,Action checkEscorts)
        {
            var hot=units.Hot;
            var storage=new RankAllocator();
            var order=retained.Select(actor=>actor.Row).ToArray();
            var rank=new int[order.Length];
            for(int i=0;i<order.Length;i++) rank[order[i]]=i;
            if(order.SequenceEqual(rank)) throw new Exception("Expected distinct rank maps.");
            var keys=retained.Select(actor=>actor.Key).ToArray();
            var membership=units.MembershipVersion;
            void Verify()
            {
                if(units.MembershipVersion!=membership || !units.SequenceEqual(retained))
                    throw new Exception("Storage changed roster membership.");
                for(int i=0;i<order.Length;i++)
                    if(hot.RosterRow(i)!=order[i] || hot.Rank(i)!=rank[i] || hot.Resolve(keys[i])!=retained[i])
                        throw new Exception("Storage changed rank or generation.");
                try { hot.RosterRow(order.Length); throw new Exception("Spare rank visible."); }
                catch(ArgumentOutOfRangeException) { }
                try { hot.Rank(order.Length); throw new Exception("Spare row visible."); }
                catch(ArgumentOutOfRangeException) { }
            }
            ActorKey liveKey;
            int Map(int[] expected)
            {
                int slot=storage.Columns.FindIndex(c=>c.Span.Slice(0,expected.Length).SequenceEqual(expected));
                if(slot<0) throw new Exception("Ordered actor maps bypassed leased storage.");
                return slot;
            }
            storage.Store.ShortMask=true;
            try { using var failed=OwnActorColumns(storage); throw new Exception("Accepted a short initial store."); }
            catch(InvalidOperationException e) when(e.Message=="Invalid actor column capacity.") { }
            if(storage.Store.Live!=0) throw new Exception("Failed attachment leaked columns.");
            Verify();
            storage.Columns.Clear();
            storage.Masks.Clear();
            using(var lease=OwnActorColumns(storage))
            {
                Verify();
                int forward=Map(order),inverse=Map(rank);
                var old=storage.Columns[forward];
                int size=old.Span.Length,issued=storage.Store.Issued,live=storage.Store.Live;
                if(size<=order.Length || storage.Columns[inverse].Span.Length!=size)
                    throw new Exception("Expected equal actor maps with spare rows.");
                // A transient marker outside the live prefix must not migrate.
                old.Span[order.Length]=storage.Columns[inverse].Span[rank.Length]=-1;
                hot.Reserve(size);
                if(storage.Store.Issued!=issued) throw new Exception("Warm reservation replaced actor maps.");
                int owner=storage.Masks.FindIndex(c=>hot.OwnerWrites.Overlaps(c.Span));
                if(owner<0) throw new Exception("Private changes bypassed leased storage.");
                var mask=storage.Masks[owner];
                int intent=storage.Masks.FindIndex(c=>hot.IntentRanks.Overlaps(c.Span));
                if(intent<0 || intent==owner) throw new Exception("Missing independent leased intent ranks.");
                var intentMask=storage.Masks[intent];
                int escort=storage.Masks.FindIndex(c=>hot.EscortRanks.Overlaps(c.Span));
                if(escort<0 || escort==owner || escort==intent) throw new Exception("Missing independent leased escort ranks.");
                var escortMask=storage.Masks[escort];
                int firstIntent=hot.NextIntent(0);
                intentMask.Span[0]^=1;
                if(hot.NextIntent(0)==firstIntent) throw new Exception("Stale intent rank went undetected.");
                hot.IntentChanged(retained[0]);
                if(hot.NextIntent(0)!=firstIntent) throw new Exception("Intent repair failed.");
                storage.Masks.Clear();
                storage.ShortMaskAt=owner;
                try { hot.Reserve(size+1); throw new Exception("Accepted a short owner mask."); }
                catch(InvalidOperationException e) when(e.Message=="Invalid actor column capacity.") { }
                if(storage.Store.Live!=live || !hot.OwnerWrites.Overlaps(mask.Span))
                    throw new Exception("Short owner mask replaced the writer or leaked storage.");
                storage.Masks.Clear();
                storage.ShortMaskAt=intent;
                try { hot.Reserve(size+1); throw new Exception("Accepted a short intent mask."); }
                catch(InvalidOperationException e) when(e.Message=="Invalid actor column capacity.") { }
                if(storage.Store.Live!=live || !hot.IntentRanks.Overlaps(intentMask.Span))
                    throw new Exception("Short intent mask replaced the writer or leaked storage.");
                storage.Masks.Clear();
                storage.ShortMaskAt=escort;
                try { hot.Reserve(size+1); throw new Exception("Accepted a short escort mask."); }
                catch(InvalidOperationException e) when(e.Message=="Invalid actor column capacity.") { }
                if(storage.Store.Live!=live || !hot.EscortRanks.Overlaps(escortMask.Span))
                    throw new Exception("Short escort mask replaced the writer or leaked storage.");
                storage.ShortMaskAt=-1;
                storage.Columns.Clear();
                storage.ShortAt=Math.Max(forward,inverse);
                try { hot.Reserve(size+1); throw new Exception("Accepted a short actor map."); }
                catch(InvalidOperationException e) when(e.Message=="Invalid actor column capacity.") { }
                if(storage.Store.Live!=live || !old.Span.Slice(0,order.Length).SequenceEqual(order))
                    throw new Exception("Failed growth leaked or retired actor maps.");
                Verify();
                storage.Columns.Clear();
                storage.ShortAt=-1;
                hot.Reserve(size+1);
                Verify();
                var newOrder=storage.Columns[Map(order)];
                var newRank=storage.Columns[Map(rank)];
                if(storage.Store.Live!=live || newOrder.Span.Length<=size || newRank.Span.Length!=newOrder.Span.Length ||
                    newOrder.Span[order.Length]==-1 || newRank.Span[rank.Length]==-1)
                    throw new Exception("Incomplete actor map growth or spare prefix copied.");
                try { _=old.Span.Length; throw new Exception("Superseded actor map still live."); }
                catch(ObjectDisposedException) { }
                var first=retained[0];
                if(!units.Remove(first) || hot.Resolve(keys[0])!=null) throw new Exception("Old actor key survived.");
                units.Add(first);
                var changed=retained.Skip(1).Append(first).ToArray();
                if(!units.SequenceEqual(changed) || hot.Resolve(keys[0])!=null ||
                    hot.Resolve(first.Key)!=first) throw new Exception("Lease lost order or reused a stale key.");
                for(int i=0;i<changed.Length;i++)
                    if(newOrder.Span[i]!=changed[i].Row || newRank.Span[changed[i].Row]!=i)
                        throw new Exception("Roster mutations bypassed leased maps.");
                if(hot.Resolve(keys[1])!=retained[1]) throw new Exception("Lease invalidated a retained actor.");
                checkEscorts();
                liveKey=units[0].Key;
                if(hot.Resolve(liveKey)!=units[0]) throw new Exception("No live key before lease retirement.");
            }
            if(storage.Store.Live!=0 || hot.Resolve(keys[1])!=null || hot.Resolve(liveKey)!=null)
                throw new Exception("Retired actor maps or keys still live.");
        }

        // Staged last-row, relocation and partial writes. A repeated
        // invalidation may reuse its bit, never its change number.
        internal static void CheckPoseWrites(bool bind)
        {
            var roster=new ActorRoster(2);
            var hot=roster.Hot;
            var meter=new TravelMeter();
            int n=CandidateGrid.MinRoster+1;
            Unit Scout(int id) => new Unit(id,0,Hull.Scout,0,0,Side.Custodians) { Health=1 };
            void Require(bool ok,string reason)
            {
                if(!ok) throw new InvalidOperationException("Pose writes: "+reason);
            }
            void Reject(Action call,string expected)
            {
                try { call(); throw new Exception("Accepted "+expected); }
                catch(InvalidOperationException e) when(e.Message==expected) { }
            }
            void Short<T>(ReadOnlySpan<T> values,Action call) where T:unmanaged
            {
                var block=meter.Find(values);
                block.Short=values.Length-1;
                try { call(); throw new Exception("Accepted short pose column"); }
                catch(IndexOutOfRangeException) { }
                finally { block.Short=0; }
            }
            try
            {
                for(int i=0;i<n;i++) roster.Add(Scout(i+1));
                if(bind) hot.Bind(meter);
                var tail=hot.At(n-1);
                var report=bind ? meter.Find(hot.ReportDirty) : null;
                var scan=bind ? meter.Find(hot.KnowledgeDirty) : null;
                tail.SetJamming(roster,true);
                tail.Stalled=3; tail.Turn=-1; tail.AvoidId=2;
                void Move(double x,double y,int fx,int fy,bool owned=false)
                {
                    hot.ClearReportDirty(); hot.ClearKnowledgeDirty();
                    if(owned) ++tail.TargetX;
                    ulong r=hot.ReportVersion,k=hot.KnowledgeVersion,p=hot.PositionVersion,s=roster.SignalVersion;
                    int shift=(tail.X!=x ? 1 : 0)+(tail.Y!=y ? 1 : 0);
                    int aim=(tail.FaceX!=fx ? 1 : 0)+(tail.FaceY!=fy ? 1 : 0);
                    int grid=(Math.Round(tail.X)!=Math.Round(x) ? 1 : 0)+(Math.Round(tail.Y)!=Math.Round(y) ? 1 : 0);
                    int reset=(tail.AvoidId!=0 ? 1 : 0)+(tail.Turn!=0 ? 1 : 0)+(tail.Stalled!=0 ? 1 : 0);
                    int nr=report?.Reads??0,nk=scan?.Reads??0;
                    tail.CompleteStride(x,y);
                    tail.SetFacing(fx,fy);
                    if(bind)
                        Require(report!.Reads-nr==(shift+reset>0 ? 1 : 0)+(aim>0 ? 1 : 0) &&
                            scan!.Reads-nk==(grid>0 ? 1 : 0)+(aim>0 ? 1 : 0),"duplicate dirty word access");
                    Require(hot.ReportVersion-r==(ulong)(shift+reset+aim) && hot.KnowledgeVersion-k==(ulong)(grid+aim) &&
                        hot.PositionVersion-p==(ulong)shift && roster.SignalVersion-s==(ulong)shift,"lost field update");
                    Require(tail.X==x && tail.Y==y && tail.FaceX==fx && tail.FaceY==fy && tail.Stalled==0 &&
                        tail.Turn==0 && tail.AvoidId==0 && tail.Emitting,"incorrect values");
                    for(int word=0;word<hot.ReportDirty.Length;word++)
                    {
                        uint bit=word==tail.Row>>5 ? 1u<<(tail.Row&31) : 0u;
                        Require(hot.ReportDirty[word]==(owned || shift+reset+aim>0 ? bit : 0u) &&
                            hot.OwnerWrites[word]==(owned ? bit : 0u) &&
                            hot.KnowledgeDirty[word]==(grid+aim>0 ? bit : 0u),"wrong mask");
                    }
                }
                Move(1.75,-1.75,4,-5);
                Move(1.75,-1.75,4,-5);
                Move(2.125,-2.125,4,-5);
                Move(-2.5,2.5,-3,7,true);
                Move(-0.0,0.0,-3,7);
                Move(0.0,-0.0,-3,7);
                Require(BitConverter.DoubleToInt64Bits(tail.Y)==long.MinValue,"dropped signed zero");
                if(bind)
                {
                    Short(hot.X,()=>tail.CompleteStride(1,2));
                    Require(tail.X==0 && tail.Y==0,"failed X changed pose");
                    Short(hot.Y,()=>tail.CompleteStride(1,2));
                    Require(tail.X==1 && tail.Y==0,"failed Y lost earlier X");
                    tail.Stalled=7; tail.Turn=1; tail.AvoidId=3;
                    Short(hot.AvoidId,()=>tail.CompleteStride(2,3));
                    Require(tail.X==2 && tail.Y==3 && tail.AvoidId==3 && tail.Turn==1 && tail.Stalled==7,"short avoidance");
                    Short(hot.Turn,()=>tail.CompleteStride(2,3));
                    Require(tail.AvoidId==0 && tail.Turn==1 && tail.Stalled==7,"reset order");
                    Short(hot.Stalled,()=>tail.CompleteStride(2,3));
                    Require(tail.Turn==0 && tail.Stalled==7,"short stall");
                    Short(hot.FaceX,()=>tail.SetFacing(8,9));
                    Require(tail.FaceX==-3 && tail.FaceY==7,"short facing");
                    Short(hot.FaceY,()=>tail.SetFacing(8,9));
                    Require(tail.FaceX==8 && tail.FaceY==7,"facing order");
                }
                var first=hot.At(0);
                var firstKey=first.Key;
                Require(roster.Remove(first) && tail.Row==0,"missing relocation");
                Move(7,8,3,2,true);
                first.CompleteStride(5,6); first.SetFacing(1,3);
                Require(first.Detached && first.X==5 && first.FaceY==3 && tail.X==7,"detached authority");
                var foreign=new ActorRoster(2);
                try
                {
                    var other=Scout(first.Id+1);
                    foreign.Add(other);
                    ulong version=foreign.MembershipVersion, sourceVersion=roster.MembershipVersion;
                    Reject(()=>foreign.Add(first),"Wrong actor origin.");
                    Require(foreign.Count==1 && foreign.MembershipVersion==version && foreign[0]==other &&
                        foreign.Lookup(first.Id)==null && roster.MembershipVersion==sourceVersion &&
                        first.Detached && hot.Resolve(firstKey)==null,"refusal changed membership");
                    Reject(()=>hot.CompleteStride(other,9,9),"Wrong actor owner.");
                    Reject(()=>hot.SetFacing(other,9,9),"Wrong actor owner.");
                    Require(tail.X==7 && tail.FaceY==2,"foreign write");
                    roster.Add(first);
                    Require(roster.Lookup(first.Id)==first && hot.Resolve(first.Key)==first &&
                        hot.Resolve(firstKey)==null && first.X==5 && first.FaceY==3,"same-origin return lost actor state");
                }
                finally { foreign.Hot.Close(); }
                long bytes=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<n;i++)
                {
                    tail.CompleteStride(i,-i); tail.SetFacing(-i,i);
                }
                Require(GC.GetAllocatedBytesForCurrentThread()==bytes,"warm allocation");
                tail.Health=0;
                Require(roster.RetireDead()==1,"casualty");
                Reject(()=>tail.CompleteStride(3,4),"Retired actor.");
                Reject(()=>tail.SetFacing(2,1),"Retired actor.");
            }
            finally { hot.Close(); }
            Require(meter.Host.Live==0,"lease leak");
            Scenario.ObserveDirectOutcome("ACTOR_COLUMNS",bind ? "pose-writes-bound" : "pose-writes-managed",
                new { Bound=bind, Live=meter.Host.Live, Actors=n });
            Console.WriteLine($"Pose writes bound={bind} tail={n-1} short={(bind?7:0)}");
        }

        // The actor-table prefix is a signed row count and first definition.
        // Change just that word before a real decode. The receiver must not
        // replace the live owner, even if the forged number is otherwise legal.
        internal void CheckActorIdentityArchive()
        {
            var bytes=ActorBytes();
            var current=units[0];
            var key=current.Key;
            var version=units.MembershipVersion;
            using(var r=new BinaryReader(new MemoryStream(bytes)))
                if(r.ReadInt32()!=units.Count || r.ReadInt32()!=current.Id)
                    throw new InvalidOperationException("Actor archive prefix changed.");
            foreach(int id in nextId.Append(0).Append(int.MaxValue-nextId.Length+1))
            {
                var corrupt=(byte[])bytes.Clone();
                using(var w=new BinaryWriter(new MemoryStream(corrupt)))
                {
                    w.BaseStream.Position=sizeof(int);
                    w.Write(id);
                }
                try { ReadActorBytes(corrupt); throw new InvalidOperationException("Accepted forged actor "+id); }
                catch(InvalidDataException e) when(e.Message==(id==0 ? "Invalid actor definition." : "Unissued actor identity.")) { }
                if(units.MembershipVersion!=version || units.Hot.Resolve(key)!=current || !ActorBytes().SequenceEqual(bytes))
                    throw new InvalidOperationException("Rejected archive changed the actor owner.");
            }
        }

        // Codec-only staged identities. No operating order or gameplay result
        // is inferred from overlapping actors. All live IDs come from RidgeAdd.
        internal (int Ward,int Mover,int Shop) StageIdentityPayloads()
        {
            var anchor=units[0];
            var p=(anchor.MapX,anchor.MapY);
            var ward=RidgeAdd(0,Hull.Ward,p);
            ward.FieldLoad=1;
            var mover=RidgeAdd(1,Hull.Mover,p);
            var shop=RidgeAdd(1,Hull.Workshop,p);
            houseLifts.Add(new HouseLift(mover,shop));
            if(!units.Remove(shop)) throw new InvalidOperationException("Failed to stage packed building.");
            RefreshBuildings();
            mover.FieldLoad=shop.Id;
            mover.FieldPayload=shop.Kind;
            mover.FieldHealth=shop.Health;
            mover.FieldMaximum=shop.Maximum;
            return (ward.Id,mover.Id,shop.Id);
        }

        internal void CheckPackedActorArchiveRefusals(int moverId,int shopId)
        {
            var mover=Find(moverId)!;
            var lift=houseLifts.Single(x=>x.Mover==mover);
            var original=ActorBytes();

            void Refuse(string expected)
            {
                try { ActorBytes(); }
                catch(InvalidDataException e) when(e.Message==expected) { return; }
                throw new InvalidOperationException("Accepted impossible saved lift: "+expected);
            }

            houseLifts.Remove(lift);
            Refuse("Packed mover has no saved lift.");
            houseLifts.Add(lift);
            units.Add(lift.Lot);
            Refuse("Invalid actor reference.");
            if(!units.Remove(lift.Lot))
                throw new InvalidOperationException("Failed to detach the test lot.");
            mover.FieldLoad=mover.Id;
            Refuse("Invalid saved lift payload.");
            mover.FieldLoad=shopId;
            if(!original.SequenceEqual(ActorBytes()))
                throw new InvalidOperationException("Lift controls did not recover the original actor table.");
        }

        internal void CheckActorColumns()
        {
            void Check(bool value,string message)
            {
                if(!value) throw new InvalidOperationException("Actor columns: "+message);
            }
            var hot=units.Hot;
            // Deliberately staged links test only membership. The oracle
            // reads the actual assignments in roster order after each change.
            void VerifyEscorts()
            {
                var cursor=units.GetEnumerator();
                foreach(var guard in units)
                    if(guard.EscortId!=0)
                        Check(cursor.MoveNextEscort() && cursor.Current==guard,"missing or reordered escort");
                Check(!cursor.MoveNextEscort(),"stale escort rank");
            }
            void Verify()
            {
                VerifyEscorts();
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
            Check(hot.Resolve(new ActorKey(hot,-1,first.Generation))==null &&
                hot.Resolve(new ActorKey(hot,int.MaxValue,first.Generation))==null &&
                hot.Resolve(new ActorKey(hot,first.Slot,0))==null && hot.Resolve(first)==actor,
                "invalid key resolved or displaced a live actor");
            var initial=SaveState();
            var fork=RestoreState(initial,Scale);
            bool foreignHandle=fork.units.Hot.Resolve(first)!=null;
            bool coldRestore=fork.SaveState().SequenceEqual(initial);
            Check(!foreignHandle && coldRestore,"cross-world handle or cold restore");
            fork.CheckActorIdentityArchive();
            fork.CheckPhaseList(this);
            Scenario.ObserveDirectOutcome("ACTOR_COLUMNS","packed-roster-origin",
                new { ForeignHandle=foreignHandle, ColdRestore=coldRestore, Rows=hot.Count });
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
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
            // A quiet field must not fetch every actor just to find no guards.
            // Count ordered reads on the writer, independent of the rank mask.
            long QuietEscorts(bool scan)
            {
                CountDueWork(scan);
                using var reads=new OrderReads(this);
                EscortStep();
                return reads.Rows;
            }
            Check(units.All(u=>u.EscortId==0),"expected no assigned guards");
            long scanned=QuietEscorts(true),quiet=QuietEscorts(false);
            Check(scanned==units.Count && quiet==0,$"empty escort pass read {quiet} rows versus {scanned} scanned");
#endif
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
            Check(hot.ReportVersion!=mark && hot.ReportDirty[row>>5]==(1u<<(row&31)) &&
                hot.OwnerWrites[row>>5]==0,"missed or over-invalidated subcell motion");
            tail.BuildTicks++;
            Check(hot.PositionVersion==at+1 && hot.VitalVersion==condition+1 &&
                hot.X[row]==tail.X && hot.BuildTicks[row]==tail.BuildTicks,"write-through or revision");
            Check(hot.KnowledgeVersion>knowledge && hot.KnowledgeDirty[row>>5]==(1u<<(row&31)),"completion edge did not dirty sight");
            hot.ClearKnowledgeDirty();
            Check(hot.ReportDirty[row>>5]!=0 && hot.OwnerWrites[row>>5]==(1u<<(row&31)) &&
                hot.ClearedReportVersion==mark,"knowledge consumed publication");
            hot.ClearReportDirty();
            mark=hot.ReportVersion;
            knowledge=hot.KnowledgeVersion;
            tail.Y=hot.Y[row]; tail.Health=hot.Health[row];
            Check(hot.PositionVersion==at+1 && hot.VitalVersion==condition+1,"no-op changes a revision");
            Check(mark==hot.ReportVersion && hot.ReportDirty[row>>5]==0,"no-op dirtied presentation");
            tail.TargetX++; tail.GatherLoad++; tail.EscortId=actor.Id;
            VerifyEscorts();
            Check(hot.NextEscort(0)==units.Count-1 && hot.NextEscort(units.Count)==units.Count,
                "last active escort rank");
            try { _=hot.EscortRanks[hot.EscortRanks.Length]; throw new Exception("Spare escort word exposed."); }
            catch(IndexOutOfRangeException) { }
            Check(knowledge==hot.KnowledgeVersion,"unrelated orders dirtied observation");
            Check(hot.ReportDirty[row>>5]==(1u<<(row&31)),"private update skipped publication");
            hot.ClearReportDirty();
            tail.Heading++;
            tail.FiringAt=actor.Id; tail.Cooldown++; tail.Pending++; tail.Maximum++;
            tail.Turn++; tail.Stalled++; tail.AvoidId++; tail.Retry++; tail.PursueAt++;
            tail.GatherLoad++; tail.ServiceAt++;
            Check(hot.KnowledgeDirty[row>>5]==(1u<<(row&31)) && hot.OwnerWrites[row>>5]==0 &&
                hot.ReportDirty[row>>5]==(1u<<(row&31)),"incorrect presentation dependency");
            tail.GatherLoad--;
            tail.State=Work.Build;
            Check(Builders()==builders+1,"dispatched builder missing");
            var iter=units.GetEnumerator();
            Check(iter.MoveNext(),"empty roster");
            Check(units.Remove(actor) && units.MembershipVersion!=version && hot.Resolve(first)==null,"removed key survived");
            VerifyEscorts();
            try { iter.MoveNextEscort(); throw new Exception("stale escort iterator"); }
            catch(InvalidOperationException) { }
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
            // Save the moved, compacted survivor after a different actor
            // reused and retired the vacated slot. Only the persistent ID
            // crosses the archive. Every earlier key stays in its own world.
            tail.CompleteStride(tail.X+0.5,tail.Y-0.5);
            var pose=(tail.Id,tail.Seat,tail.Kind,tail.X,tail.Y);
            var saved=SaveState();
            var restored=RestoreState(saved,Scale);
            var rhot=restored.units.Hot;
            var copy=restored.Find(tail.Id) ?? throw new InvalidOperationException("Actor columns: moved ID missing after restore");
            Check(copy!=tail && (copy.Id,copy.Seat,copy.Kind,copy.X,copy.Y)==pose &&
                copy.Key.Owner==rhot && copy.Generation>0 && rhot.Resolve(copy.Key)==copy &&
                restored.units.Select(a=>a.Id).SequenceEqual(units.Select(a=>a.Id)) &&
                restored.SaveState().SequenceEqual(saved),"moved identity lost across saved round trip");
            Check(rhot.Resolve(previous)==null && rhot.Resolve(first)==null && rhot.Resolve(retired)==null &&
                rhot.Resolve(new ActorKey(hot,copy.Key.Slot,copy.Generation))==null &&
                rhot.Resolve(new ActorKey(rhot,copy.Key.Slot,copy.Generation+1))==null &&
                restored.Find(replacement.Id)==null,"old, foreign or retired identity resolved after restore");
            bool sequence=restored.nextId.SequenceEqual(nextId);
            var issued=restored.RidgeAdd(tail.Seat,Hull.Worker,(tail.MapX,tail.MapY));
            Check(sequence && issued.Id!=replacement.Id && Find(issued.Id)==null,
                "restored world reused a retired actor ID");
            // Cross a word boundary with active rows on either side of a
            // removal, then rebuild the logical suffix after bulk retirement.
            for(int i=0;i<units.Count;i++)
                if(i%2==0) units[i].EscortId=actor.Id;
            VerifyEscorts();
            var retained=units.Where((a,i)=>i%3!=0).ToArray();
            int atRank=0;
            units.RemoveAll(_=>atRank++%3==0);
            Check(units.SequenceEqual(retained),"bulk retirement reordered survivors");
            Verify();
            CheckRankLease(retained,() =>
            {
                VerifyEscorts();
                var firstGuard=units.First(u=>u.EscortId!=0);
                units.Remove(firstGuard);
                VerifyEscorts();
                units.Add(firstGuard);
                VerifyEscorts();
                var lastGuard=units[units.Count-1];
                lastGuard.EscortId=0;
                VerifyEscorts();
                lastGuard.EscortId=actor.Id;
                units[0].Health=0;
                units.RetireDead();
                VerifyEscorts();
                var other=units.First(u=>u!=lastGuard && u!=actor);
                lastGuard.EscortId=other.Id;
                var standby=lastGuard.Standby;
                Check(units.Any(u=>u.EscortId==actor.Id),"expected at least one matched cancellation");
                EscortLost(actor.Id);
                Check(units.All(u=>u.EscortId==(u==lastGuard ? other.Id : 0)) && lastGuard.Standby==standby,
                    "escort cancellation changed an unrelated guard or missed the target");
                VerifyEscorts();
                units.Clear();
                VerifyEscorts();
                units.Add(lastGuard);
                Check(lastGuard.EscortId==other.Id,"lost escort on reattachment");
                VerifyEscorts();
            });
        }
    }

    public static partial class DuelChecks
    {
        private static (int Owner,int Observer,int Full,int ObserverLoad) CheckActorIdentityPackets(RidgeMap survey)
        {
            var staged=CapacityGame(CapacityRules(("fog",0)),solo:false,survey:survey);
            CapacityStart(staged);
            Scenario.Audience(staged);
            var ids=staged.StageIdentityPayloads();
            var original=staged.SaveState();
            var restored=Duel.RestoreState(original,staged.Scale);
            Require(restored.SaveState().SequenceEqual(original),"Packed identity changed across restore");
            restored.CheckPackedActorArchiveRefusals(ids.Mover,ids.Shop);
            var bytes=SeatPacket(staged.View(1),out var own);
            Require(bytes.SequenceEqual(SeatPacket(restored.View(1))),"Restored owner packet drift");
            SeatPacket(staged.View(0),out var other);
            var ward=other.ReportedContact(ids.Ward)!;
            var observed=other.ReportedContact(ids.Mover)!;
            var mover=own.ReportedContact(ids.Mover)!;
            Require(ids.Shop>1 && own.PackedBuildingId(mover)==ids.Shop && observed.Detail.Load==1 &&
                other.PackedBuildingId(observed)==0 && own.PackedBuildingId(observed)==0 &&
                ward.Detail.Load==1 && other.PackedBuildingId(ward)==0 &&
                own.ReportedContact(ids.Ward)!.Detail.Load==0,"Role or perspective changed the cargo identity");

            var lens=new RidgeWatch.Lens();
            var full=lens.Read(staged,RidgeWatch.All);
            var fullMover=full.ReportedContact(ids.Mover)!;
            var filtered=lens.Read(staged,0);
            var filteredMover=filtered.ReportedContact(ids.Mover)!;
            Require(full.IsAllSeatsObserver && fullMover.Seat!=full.Seat &&
                full.PackedBuildingId(fullMover)==ids.Shop && !filtered.IsAllSeatsObserver &&
                filteredMover.Detail.Load==1 && filtered.PackedBuildingId(filteredMover)==0 &&
                filtered.PackedBuildingId(fullMover)==0 && full.PackedBuildingId(mover)==0 &&
                full.PackedBuildingId(full.ReportedContact(ids.Ward))==0,
                "Watch perspective conflated a packed identity, public payload or Ward count");

            // Mutate a decoded, private test copy. The packet must reach the
            // decoder and fail at the intended field, never a later parse.
            void Reject(string expected)
            {
                try { SeatPacket(own); }
                catch(InvalidDataException e) when(e.Message==expected) { return; }
                throw new InvalidOperationException("Accepted malformed packet: "+expected);
            }
            var worker=own.Units.First(c=>c.Seat==1 && c.Kind==Hull.Worker);
            var saved=worker.Detail;
            worker.Detail=new FieldDetail { Load=1 };
            Reject("Invalid owned field load.");
            worker.Detail=saved;
            var load=mover.Detail;
            var wrong=load;
            wrong.Load=worker.Id;
            mover.Detail=wrong;
            Reject("Invalid packed actor identity.");
            wrong.Load=int.MaxValue-1;
            mover.Detail=wrong;
            Reject("Invalid packed actor identity.");
            mover.Detail=load;
            int id=worker.Id;
            const int last=int.MaxValue-2; // two creation streams
            worker.Id=last;
            var legal=SeatPacket(own,out var limit);
            Require(limit.ReportedContact(last)?.Kind==Hull.Worker,"Last representable actor ID lost");
            // The writer now refuses illegal IDs too. Alter an independently
            // located ID after encoding to exercise the reader on its own.
            Span<byte> needle=stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(needle,last);
            int offset=legal.AsSpan().IndexOf(needle);
            Require(offset>0 && offset==legal.AsSpan().LastIndexOf(needle),"Missing or ambiguous boundary ID.");
            foreach(int bad in new[]{last+1,0,-1})
            {
                worker.Id=bad;
                Reject("Invalid contact identity.");
                BinaryPrimitives.WriteInt32LittleEndian(legal.AsSpan(offset),bad);
                using var reader=new BinaryReader(new MemoryStream(legal,false));
                Require(reader.ReadByte()==DuelWire.Playing,"Missing contact report.");
                try { DuelWire.ReadView(reader,scale:own.Layout.Scale,preparedSurvey:limit.Layout.Survey); }
                catch(InvalidDataException e) when(e.Message=="Invalid contact identity.") { continue; }
                throw new InvalidOperationException("Decoder accepted an invalid contact ID.");
            }
            worker.Id=id;
            Require(bytes.SequenceEqual(SeatPacket(staged.View(1))),"Malformed packet changed the source");
            return (own.PackedBuildingId(mover),other.PackedBuildingId(observed),
                full.PackedBuildingId(fullMover),filteredMover.Detail.Load);
        }

        internal static void ActorColumnsChecks()
        {
            var game=CapacityGame(solo:false);
            CapacityStart(game);
            (int Owner,int Observer,int Full,int ObserverLoad) packet=default;
            Scenario.Isolated(()=>packet=CheckActorIdentityPackets(game.View(0).Layout.Survey));
            Scenario.ObserveDirectOutcome("ACTOR_COLUMNS","actor-identity-packets",
                new { packet.Owner, packet.Observer, packet.Full, packet.ObserverLoad });
            game.CheckActorColumns();
            Duel.CheckDirtyGroups(false);
            Duel.CheckDirtyGroups(true);
            Duel.CheckPoseWrites(false);
            Duel.CheckPoseWrites(true);
            Console.WriteLine("PASS packed actor authority, stable identity, compaction, release, stale writes and restore");
        }
    }
}
