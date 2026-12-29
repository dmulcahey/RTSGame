#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;

namespace Crossing
{
    // A cut owns references to its pages, never to the recorder or live game.
    // Bounds are operation ordinals within this cut, even at the same tick.
    // Decision/fixture bytes are immutable owning blocks from the producer.
    internal readonly struct MatchInputs : IReadOnlyList<MatchInput>
    {
        private readonly MatchInput[][]? pages;
        private readonly int first;
        public int Count { get; }
        internal int Length => Count;
        internal bool IsEmpty => Count==0;

        internal MatchInputs(MatchInput[][] pages,int count)
        {
            this.pages=pages;
            first=0;
            Count=count;
        }

        private MatchInputs(MatchInputs source,int start,int count)
        {
            if((uint)start>(uint)source.Count) throw new ArgumentOutOfRangeException(nameof(start));
            if((uint)count>(uint)(source.Count-start)) throw new ArgumentOutOfRangeException(nameof(count));
            pages=source.pages;
            first=checked(source.first+start);
            Count=count;
        }

        internal MatchInputs Slice(int start,int count) => new MatchInputs(this,start,count);
        internal MatchInputs Slice(int start)
        {
            if((uint)start>(uint)Count) throw new ArgumentOutOfRangeException(nameof(start));
            return Slice(start,Count-start);
        }

        private ref MatchInput Row(int index)
        {
            if((uint)index>=(uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            int at=checked(first+index);
            return ref pages![at/MatchInputJournal.PageSize][at%MatchInputJournal.PageSize];
        }

        public MatchInput this[int index] => Row(index);
        public IEnumerator<MatchInput> GetEnumerator()
        {
            for(int i=0;i<Count;i++) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

#if CROSSING_CHECKS
        // Only deliberate corruption controls may mutate an already published cut.
        internal void SetForTest(int index,MatchInput item) => Row(index)=item;
        internal int FindIndex(Predicate<MatchInput> predicate)
        {
            for(int i=0;i<Count;i++) if(predicate(this[i])) return i;
            return -1;
        }

        public static implicit operator MatchInputs(MatchInput[] rows)
        {
            var journal=new MatchInputJournal();
            foreach(var row in rows) journal.Add(row);
            return journal.Prefix;
        }
#endif
    }

    // One writer. Only the page directory grows with the whole match. A full
    // page stays below the large-object threshold, even for long replays.
    // The recorder charges canonical byte budgets independently of row count.
    internal sealed class MatchInputJournal
    {
        internal const int PageSize=1024;
        private MatchInput[][] pages=Array.Empty<MatchInput[]>();
        private int published;
        internal int Count { get; private set; }
        internal MatchInput this[int index] => Current[index];

        // Borrow only during a synchronous producer operation. Hand-offs,
        // archives and recovery cuts must publish an immutable prefix.
        internal MatchInputs Current => new MatchInputs(pages,Count);
        internal MatchInputs Prefix
        {
            get
            {
                published=Count;
                return Current;
            }
        }

        internal void Add(MatchInput value)
        {
            int at=Count;
            if(at>=RecordedMatch.MaximumEntries) throw new InvalidDataException("Too many recorded inputs.");
            int page=at/PageSize, slot=at%PageSize;
            if(slot==0)
            {
                if(page==pages.Length) Array.Resize(ref pages,Math.Max(1,checked(page*2)));
                pages[page]=new MatchInput[page==0 ? 4 : PageSize];
            }
            else if(page==0 && slot==pages[0].Length)
            {
                // Small clips should not pay for a full page. Grow only this
                // first page, leaving the directory of any prior cut intact.
                var first=new MatchInput[checked(slot*2)];
                Array.Copy(pages[0],first,slot);
                pages=new[]{first};
            }
            pages[page][slot]=value;
            Count=checked(at+1);
        }

        internal void Amend(int index,MatchInput value)
        {
            if((uint)index>=(uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            int page=index/PageSize;
            if(index<published)
            {
                // A cut may have observed the first scout attempt before the
                // plan completed. Copy only its page and the directory.
                var copy=(MatchInput[][])pages.Clone();
                copy[page]=(MatchInput[])pages[page].Clone();
                pages=copy;
            }
            pages[page][index%PageSize]=value;
        }
    }
}
