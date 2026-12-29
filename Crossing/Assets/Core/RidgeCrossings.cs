#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // A viewer can hold a different cut of the same survey. Store the words
    // inline so replacing one cut never mutates the host or another viewer.
    // Saved sets use WordCount(actual slots) with zero padding. Reports use one row per slot.
    public readonly struct PassageSet : IEquatable<PassageSet>
    {
        private readonly ulong a,b,c,d;

        private PassageSet(ulong a,ulong b,ulong c,ulong d)
        {
            this.a=a; this.b=b; this.c=c; this.d=d;
        }

        public static int WordCount(int slots)
        {
            if((uint)slots>RidgeMap.MaxPassages) throw new ArgumentOutOfRangeException(nameof(slots));
            return (slots+63)/64;
        }

        public ulong Word(int index) => index switch
        {
            0=>a, 1=>b, 2=>c, 3=>d,
            _=>throw new ArgumentOutOfRangeException(nameof(index))
        };

        public static PassageSet Read(ReadOnlySpan<ulong> words,int slots)
        {
            if(words.Length!=WordCount(slots)) throw new ArgumentException("Wrong crossing word count.",nameof(words));
            int tail=slots&63;
            if(tail!=0 && (words[words.Length-1]>>tail)!=0)
                throw new ArgumentException("Unknown crossing outside the survey.",nameof(words));
            return new PassageSet(words.Length>0 ? words[0] : 0,words.Length>1 ? words[1] : 0,
                words.Length>2 ? words[2] : 0,words.Length>3 ? words[3] : 0);
        }

        private static ulong Low(int n) => n<=0 ? 0 : n>=64 ? ulong.MaxValue : (1UL<<n)-1;
        public static PassageSet Prefix(int count)
        {
            if((uint)count>RidgeMap.MaxPassages) throw new ArgumentOutOfRangeException(nameof(count));
            return new PassageSet(Low(count),Low(count-64),Low(count-128),Low(count-192));
        }

        public static PassageSet Only(int id)
        {
            if((uint)id>=RidgeMap.MaxPassages) throw new ArgumentOutOfRangeException(nameof(id));
            ulong bit=1UL<<(id&63);
            return (id>>6) switch
            {
                0=>new PassageSet(bit,0,0,0),
                1=>new PassageSet(0,bit,0,0),
                2=>new PassageSet(0,0,bit,0),
                _=>new PassageSet(0,0,0,bit)
            };
        }

        public bool Contains(int id) => (uint)id<RidgeMap.MaxPassages && (Word(id>>6)&(1UL<<(id&63)))!=0;
        public bool IsEmpty => (a|b|c|d)==0;
        public PassageSet With(int id) => Union(Only(id));
        public PassageSet Without(int id) => Except(Only(id));
        public PassageSet Union(PassageSet other) => new(a|other.a,b|other.b,c|other.c,d|other.d);
        public PassageSet Intersect(PassageSet other) => new(a&other.a,b&other.b,c&other.c,d&other.d);
        public PassageSet Except(PassageSet other) => new(a&~other.a,b&~other.b,c&~other.c,d&~other.d);
        public bool IsSubsetOf(PassageSet other) => Except(other).IsEmpty;
        public bool Overlaps(PassageSet other) => !Intersect(other).IsEmpty;
        public bool Equals(PassageSet other) => a==other.a && b==other.b && c==other.c && d==other.d;
        public override bool Equals(object? value) => value is PassageSet other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(a,b,c,d);
        public override string ToString() => $"{d:X16}{c:X16}{b:X16}{a:X16}";
        public static bool operator ==(PassageSet x,PassageSet y) => x.Equals(y);
        public static bool operator !=(PassageSet x,PassageSet y) => !x.Equals(y);

        private static int Population(ulong bits)
        {
            int count=0;
            while(bits!=0) { bits&=bits-1; count++; }
            return count;
        }
        public int Count => Population(a)+Population(b)+Population(c)+Population(d);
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
                    if(offset>=RidgeMap.MaxPassages) return false;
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

        // The survey publishes stable ordered reaches, never placeholders.
        // The actor packet encodes Span+1 as a byte, reserving zero for
        // unassigned. This bound is independent of the field permit setting.
        public const int MaxPassages=byte.MaxValue;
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
            if(sites.Length!=SpanCount || !built.IsSubsetOf(PassageSet.Prefix(SpanCount)) ||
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
            Span<int> positions=stackalloc int[SpanCount];
            Span<int> other=stackalloc int[SpanCount];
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
