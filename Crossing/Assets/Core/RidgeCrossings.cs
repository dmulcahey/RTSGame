#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Value snapshots share only immutable words. Keep the common survey
    // inline and grow storage from the actual last occupied slot.
    public readonly struct PassageSet : IEquatable<PassageSet>
    {
        private const int InlineWords=4;
        private const int MaxWords=(RidgeMap.MaxPassages+63)/64;
        private readonly ulong a,b,c,d;
        private readonly ulong[]? tail;

        private PassageSet(ulong a,ulong b,ulong c,ulong d,ulong[]? owned=null)
        {
            this.a=a; this.b=b; this.c=c; this.d=d;
            tail=owned;
        }

        public static int WordCount(int slots)
        {
            if((uint)slots>RidgeMap.MaxPassages) throw new ArgumentOutOfRangeException(nameof(slots));
            return (slots+63)/64;
        }

        private int TailCount => tail?.Length ?? 0;
        private int StoredWords => InlineWords+TailCount;

        public ulong Word(int index)
        {
            if((uint)index>=MaxWords)
                throw new ArgumentOutOfRangeException(nameof(index));
            return index switch
            {
                0=>a, 1=>b, 2=>c, 3=>d,
                _=>index<StoredWords ? tail![index-InlineWords] : 0
            };
        }

        public static PassageSet Read(ReadOnlySpan<ulong> words,int slots)
        {
            if(words.Length!=WordCount(slots)) throw new ArgumentException("Wrong crossing word count.",nameof(words));
            int last=slots&63;
            if(last!=0 && (words[words.Length-1]>>last)!=0)
                throw new ArgumentException("Unknown crossing outside the survey.",nameof(words));
            int end=words.Length;
            while(end>InlineWords && words[end-1]==0) end--;
            ulong[]? extra=end>InlineWords ? words.Slice(InlineWords,end-InlineWords).ToArray() : null;
            return new PassageSet(words.Length>0 ? words[0] : 0,words.Length>1 ? words[1] : 0,
                words.Length>2 ? words[2] : 0,words.Length>3 ? words[3] : 0,extra);
        }

        private static ulong Low(int n) => n<=0 ? 0 : n>=64 ? ulong.MaxValue : (1UL<<n)-1;
        public static PassageSet Prefix(int count)
        {
            int extra=WordCount(count)-InlineWords;
            ulong[]? words=null;
            if(extra>0)
            {
                words=new ulong[extra];
                Array.Fill(words,ulong.MaxValue);
                words[extra-1]=Low(count-(InlineWords+extra-1)*64);
            }
            return new PassageSet(Low(count),Low(count-64),Low(count-128),Low(count-192),words);
        }

        public static PassageSet Only(int id) => default(PassageSet).With(id);

        public bool Contains(int id) => (uint)id<RidgeMap.MaxPassages && (Word(id>>6)&(1UL<<(id&63)))!=0;
        public bool IsEmpty => (a|b|c|d)==0 && tail==null;
        public PassageSet With(int id) => Change(id,true);
        public PassageSet Without(int id) => Change(id,false);

        private PassageSet Change(int id,bool add)
        {
            if((uint)id>=RidgeMap.MaxPassages) throw new ArgumentOutOfRangeException(nameof(id));
            int index=id>>6;
            ulong bit=1UL<<(id&63), prior=Word(index), next=add ? prior|bit : prior&~bit;
            if(next==prior) return this;
            switch(index)
            {
                case 0: return new PassageSet(next,b,c,d,tail);
                case 1: return new PassageSet(a,next,c,d,tail);
                case 2: return new PassageSet(a,b,next,d,tail);
                case 3: return new PassageSet(a,b,c,next,tail);
            }
            int slot=index-InlineWords, length=Math.Max(TailCount,slot+1);
            if(next==0 && slot==length-1)
            {
                length--;
                while(length>0 && tail![length-1]==0) length--;
            }
            if(length==0) return new PassageSet(a,b,c,d);
            var extra=new ulong[length];
            if(tail!=null) Array.Copy(tail,extra,Math.Min(TailCount,length));
            if(slot<length) extra[slot]=next;
            return new PassageSet(a,b,c,d,extra);
        }

        private enum Operation { Union, Intersect, Except }

        private static ulong Combine(ulong x,ulong y,Operation op) => op switch
        {
            Operation.Union=>x|y, Operation.Intersect=>x&y, _=>x&~y
        };

        private PassageSet Combine(PassageSet other,Operation op)
        {
            int length=op switch
            {
                Operation.Union=>Math.Max(TailCount,other.TailCount),
                Operation.Intersect=>Math.Min(TailCount,other.TailCount),
                _=>TailCount
            };
            while(length>0 && Combine(Word(InlineWords+length-1),other.Word(InlineWords+length-1),op)==0) length--;
            ulong[]? extra=null;
            if(length>0)
            {
                extra=new ulong[length];
                for(int i=0;i<length;i++) extra[i]=Combine(Word(InlineWords+i),other.Word(InlineWords+i),op);
            }
            return new PassageSet(Combine(a,other.a,op),Combine(b,other.b,op),Combine(c,other.c,op),Combine(d,other.d,op),extra);
        }

        public PassageSet Union(PassageSet other) => other.IsEmpty ? this : IsEmpty ? other : Combine(other,Operation.Union);
        public PassageSet Intersect(PassageSet other) => IsEmpty || other.IsEmpty ? default : Combine(other,Operation.Intersect);
        public PassageSet Except(PassageSet other) => IsEmpty || other.IsEmpty ? this : Combine(other,Operation.Except);

        // Validate fit without materialising a prefix of every survey slot.
        public bool Fits(int slots)
        {
            int count=WordCount(slots), last=slots&63;
            for(int i=count;i<StoredWords;i++)
                if(Word(i)!=0) return false;
            return last==0 || Word(count-1)>>last==0;
        }

        public bool IsSubsetOf(PassageSet other)
        {
            for(int i=0;i<StoredWords;i++)
                if((Word(i)&~other.Word(i))!=0) return false;
            return true;
        }

        public bool Overlaps(PassageSet other)
        {
            int count=Math.Min(StoredWords,other.StoredWords);
            for(int i=0;i<count;i++)
                if((Word(i)&other.Word(i))!=0) return true;
            return false;
        }

        public bool Equals(PassageSet other) => a==other.a && b==other.b && c==other.c && d==other.d &&
            (ReferenceEquals(tail,other.tail) || (tail!=null && other.tail!=null && tail.AsSpan().SequenceEqual(other.tail)));
        public override bool Equals(object? value) => value is PassageSet other && Equals(other);
        public override int GetHashCode()
        {
            var hash=new HashCode();
            for(int i=0;i<StoredWords;i++) hash.Add(Word(i));
            return hash.ToHashCode();
        }
        public override string ToString()
        {
            var result=new System.Text.StringBuilder(16*StoredWords);
            for(int i=StoredWords-1;i>=0;i--) result.Append(Word(i).ToString("X16"));
            return result.ToString();
        }
        public static bool operator ==(PassageSet x,PassageSet y) => x.Equals(y);
        public static bool operator !=(PassageSet x,PassageSet y) => !x.Equals(y);

        private static int Population(ulong bits)
        {
            int count=0;
            while(bits!=0) { bits&=bits-1; count++; }
            return count;
        }
        public int Count
        {
            get
            {
                int count=Population(a)+Population(b)+Population(c)+Population(d);
                if(tail!=null) foreach(ulong word in tail) count+=Population(word);
                return count;
            }
        }
        public Enumerator GetEnumerator() => new(this);

        public struct Enumerator
        {
            private readonly PassageSet source;
            private int offset;
            private uint remaining;
            public int Current { get; private set; }

            internal Enumerator(PassageSet source)
            {
                this.source=source;
                offset=0;
                remaining=(uint)source.a;
                Current=-1;
            }

            public bool MoveNext()
            {
                while(remaining==0)
                {
                    offset+=32;
                    if(offset/64>=source.StoredWords) return false;
                    remaining=(uint)(source.Word(offset>>6)>>(offset&63));
                }
                Current=offset+RidgeBits.TakeBit(ref remaining);
                return true;
            }
        }
    }

    public sealed partial class RidgeMap
    {
        public readonly partial struct TidalSpan
        {
            internal bool Overlap(int l,int t,int r,int b) =>
                l<=Right && r>=Left && t<=Bottom && b>=Top;
        }

        public bool TidalSupport(int x,int y,out int height)
        {
            foreach(ref readonly var span in TidalSpans)
                if(span.Contains(x,y)) { height=span.Height(x,y); return true; }
            height=0;
            return false;
        }

        public int SupportGrade(int x,int y)=>TidalSupport(x,y,out int height) ? height : Grade(x,y);

        // Each surveyed lattice point offers at most one reach per heading.
        // The full rectangular lattice bounds storage without pruning landings.
        private const int CrossingHeadings=3;
        public const int MaxPassages=CrossingHeadings*(2*WidestLand/ReliefPitch+1)*(BasinDepth/ReliefPitch+1);
        private readonly RidgeMap? original;
        public RidgeMap Survey=>original??this;
        private TidalSpan[] spans=Array.Empty<TidalSpan>();
        private int publicCount;
        public ReadOnlySpan<TidalSpan> Spans=>Survey.spans;
        public int SpanCount=>Survey.spans.Length;
        public int PublicCount=>Survey.publicCount;
        public int FieldCount=>SpanCount-PublicCount;
        public PassageSet PublicMask=>PassageSet.Prefix(PublicCount);
        public bool PublicSpan(int i)=>(uint)i<PublicCount;
        public bool IsField(int i)=>i>=PublicCount && i<SpanCount;
        public int DeckSiteCount=>checked(SpanCount*2);
        public ulong ClearedMask { get; }
        public PassageSet BuiltMask { get; }
        public const int CableHalfWidth=1500;
        public PassageSet CableMask { get; }
        public bool Cable(int i)=>(uint)i<SpanCount && CableMask.Contains(i);
        public int LaneClearance(int i)=>Cable(i) ? CableHalfWidth : Spans[i].HalfWidth;
        public int FullHalfWidth(int i)=>Math.Max(BridgeHalfWidth,Spans[i].HalfWidth);
        private readonly int[]? deckSites;

        // The aperture and surviving shoe coordinates are measured along
        // X, exactly as the loss event and render cut. Oblique lengths are
        // converted by the deck axis before testing the physical footprint.
        public int GapHalf(int i)=>PublicSpan(i) ? BreakHalf :
            Math.Max(BreakHalf,SpanHalfLength(i)-FullHalfWidth(i));
        public TidalSpan Deck(int i)
        {
            if((uint)i>=SpanCount || !BuiltMask.Contains(i))
                throw new ArgumentOutOfRangeException(nameof(i),"No installed crossing.");
            return PublicSpan(i) ? Spans[i] : FieldDeck(i,SpanNearY(i),SpanFarY(i),LaneClearance(i));
        }

        private TidalSpan FieldDeck(int i,int y,int farY,int width)
        {
            ref readonly var site=ref Spans[i];
            return new TidalSpan(Survey,site.X,y,site.TX,farY,width);
        }

        // Only the immutable survey includes an initial prefix of complete
        // public decks. Rebuild a changed seat's visible support from its
        // own mask. Permanent viaducts on approach roads have no slot.
        private TidalSpan[]? sections;
        public ReadOnlySpan<TidalSpan> TidalSpans=>original==null ||
            BuiltMask==PublicMask && OpenMask==PublicMask ? Survey.tidalSpans :
            Volatile.Read(ref sections) ?? PublishGeometry(ref sections,ResolveSections());

        private TidalSpan[] ResolveSections()
        {
            var roads=Survey.tidalSpans;
            var result=new List<TidalSpan>(roads.Length+FieldCount);
            for(int i=0;i<SpanCount;i++)
            {
                if(!BuiltMask.Contains(i)) continue;
                var deck=Deck(i);
                if(Open(i)) result.Add(deck);
                else
                {
                    int mid=SpanX(i),lip=GapHalf(i)+1;
                    result.Add(new TidalSpan(deck,deck.X,mid-lip));
                    result.Add(new TidalSpan(deck,mid+lip,deck.TX));
                }
            }
            for(int i=PublicCount;i<roads.Length;i++) result.Add(roads[i]);
            return result.ToArray();
        }

        // A surviving section shares one actual survey endpoint with its
        // parent deck. Spur viaducts have no damage or sighting ledger.
        public int DeckSection(in TidalSpan section)
        {
            if(section.TX<=section.X) return -1;
            for(int i=0;i<SpanCount;i++)
            {
                if(!BuiltMask.Contains(i)) continue;
                ref readonly var site=ref Spans[i];
                bool start=section.X==site.X && section.Y==SpanNearY(i);
                bool end=section.TX==site.TX && section.TY==SpanFarY(i);
                if(!start && !end) continue;
                var deck=Deck(i);
                if(!Open(i))
                {
                    int mid=SpanX(i),lip=GapHalf(i)+1;
                    deck=start ? new TidalSpan(deck,deck.X,mid-lip) :
                        new TidalSpan(deck,mid+lip,deck.TX);
                }
                if(section.X==deck.X && section.Y==deck.Y && section.TX==deck.TX && section.TY==deck.TY &&
                    section.HalfWidth==deck.HalfWidth && section.StartHeight==deck.StartHeight &&
                    section.EndHeight==deck.EndHeight) return i;
            }
            return -1;
        }
        public bool PublicSection(in TidalSpan section)=>PublicSpan(DeckSection(section));

        private bool CrownLost(int id)=>(ClearedMask&(1UL<<id))!=0;
        public bool Cleared(int id)=>RidgeFeature.IsGrove(id) && CrownLost(id);

        // Positions are paired signed millimetres. An omitted second array
        // requests straight spans, never a fabricated endpoint for skew steel.
        public RidgeMap WithWorks(PassageSet mask, ReadOnlySpan<int> sites, PassageSet built, ulong cleared, PassageSet? cables=null,
            ReadOnlySpan<int> farSites=default)
        {
            PassageSet rating=cables??CableMask.Intersect(built);
            if(sites.Length!=SpanCount || !built.Fits(SpanCount) ||
                !mask.IsSubsetOf(built) || !PublicMask.IsSubsetOf(built) ||
                !rating.IsSubsetOf(built) || rating.Overlaps(PublicMask) || !rating.IsEmpty && !FreePlacement)
                throw new ArgumentException("Unknown crossing");
            if(!farSites.IsEmpty && farSites.Length!=SpanCount)
                throw new ArgumentException("Invalid second landing.");
            bool moved=ValidateAnchors(sites,farSites,built);
            if(!moved && mask==OpenMask && built==BuiltMask && cleared==ClearedMask && rating==CableMask) return this;
            ulong valid=0;
            foreach(int id in woodOrder) valid|=1UL<<id;
            if((cleared & ~valid)!=0) throw new ArgumentException("Unknown obstruction");
            int[]? next=deckSites;
            if(moved)
            {
                next=new int[DeckSiteCount];
                sites.CopyTo(next);
                (farSites.IsEmpty?sites:farSites).CopyTo(next.AsSpan(SpanCount));
            }
            return new RidgeMap(this,mask,next,built,cleared,cables:rating);
        }

        // A confirmed deck may predate an unseen change to a remembered
        // building. Prove the public geometry, keep the last legal contacts.
        internal RidgeMap WithReportedWorks(PassageSet mask,ReadOnlySpan<int> sites,PassageSet built,ulong cleared,PassageSet? cables=null,
            ReadOnlySpan<int> farSites=default)
        {
            if(built==BuiltMask || Structures.Length==0 && Supports.Length==0)
                return WithWorks(mask,sites,built,cleared,cables,farSites);
            var ground=WithSites(Array.Empty<RidgeSite>());
            return ground.WithWorks(mask,sites,built,cleared,cables,farSites).WithSites(Structures,Supports);
        }
        public RidgeMap WithClearings(ulong cleared)=>WithGround(OpenMask,-1,0,cleared);
        internal RidgeMap WithGround(PassageSet mask,int id,int y,ulong cleared,bool cable=false,int? farY=null)
        {
            if(id< -1 || id>=SpanCount || cable && id<0)
                throw new ArgumentOutOfRangeException(nameof(id));
            using var storage=new RidgeCapacity.Scratch<int>(DeckSiteCount);
            var positions=storage.Items.Slice(0,SpanCount);
            var other=storage.Items.Slice(SpanCount);
            for(int i=0;i<positions.Length;i++)
            {
                positions[i]=id==i?y:SpanNearY(i);
                other[i]=id==i?farY??y:SpanFarY(i);
            }
            return WithWorks(mask,positions,id>=0 ? BuiltMask.With(id) : BuiltMask,cleared,cable ? CableMask.With(id) : CableMask,other);
        }

        // The channel comes from the survey. Narrow-phase movement clips
        // the wet triangles and the disclosed installation independently.
        private (int,int,int,int)[] RiverWalls((int,int,int,int)[] inflated)
        {
            var tidal=TidalWalls;
            var list=new List<(int,int,int,int)>(terrain.Length+inflated.Length+tidal.Length);
            list.AddRange(terrain);list.AddRange(inflated);
            Coast.AddWaterWalls(list);
            foreach(var w in tidal) list.Add((w.L-Clearance,w.T-Clearance,w.R+Clearance,w.B+Clearance));
            return list.ToArray();
        }
    }
}
