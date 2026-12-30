#nullable enable
using System;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Order belongs to the roster, never a physical slot or a potentially
        // sparse actor ID. Keep only row bits, never actor references, clocks,
        // queue entries or decisions. Every Duel (including a fork) owns its
        // scratch and the casualty pass replaces its inputs on every step.
        private readonly DueWork dueWork = new();
        partial void DueVisit(RidgePhase phase);

        private sealed class DueWork
        {
            private const int WorkGroup=0, StandingGroup=1, BoardingGroup=2, SurvivorGroup=3, FarGroups=4;
            private readonly PhaseColumn<uint> bits=new(ColumnUse.Due,bits:true);
            private int words, tick, count;
            private ulong version,scheduled;
            private bool committed,settling;
            private Duel? input;
            private readonly Action<int> prepare;
            private readonly Action discard;
            private readonly PhaseColumn<ulong> groups=new(ColumnUse.Due,bits:true);
            internal DueWork()
            {
                prepare=PrepareWord;
                discard=Discard;
            }
#if CROSSING_CHECKS
            internal bool Scan,FailIntactTail;
            internal bool LastWorkWordEmpty => bits.Span[(WorkGroup+1)*words-1]==0;
            internal int Rebuilds,StrengthBuilds,IntactPasses;
#endif

            internal void Begin(Duel game)
            {
                // The admitted field bounds all groups. Reserve one bit per
                // ordered row per group, reusing the pages on later ticks.
                committed=false;
                scheduled=0;
                words=CandidateWords(game.units.Count);
                int length=checked(words*(FarGroups+2*game.SeatCount));
                bits.Reserve(game,length).Clear();
                count=0;
                tick=game.Tick;
            }

            internal void Include(Duel game,Unit u) => scheduled|=Classify(game,u,count++,bits.Span);

            internal static bool Working(Unit u) => u.Kind switch
            {
                Hull.Worker => u.NodeId>=0 || u.ResupplyId>0 ||
                    u.State is Work.Build or Work.Repair or Work.Salvage,
                Hull.Skimmer => u.NodeId>=0,
                _ => u.Training.Count!=0
            };

            private ulong Classify(Duel game,Unit u,int row,Span<uint> output)
            {
                // Work, Standing, Boarding, survivors, then Far and harvest groups per
                // seat. The summary is only an empty-group shortcut. A bit
                // alias could only add a scan of a separate, empty mask.
                ulong ready=0;
                int page=row>>5;
                uint bit=1u<<(row&31);
#if CROSSING_CHECKS
                // The reference executes the original full loops, including
                // idle workers, empty producers and posts not yet due.
                if(Scan)
                {
                    output[WorkGroup*words+page]|=bit;
                    output[StandingGroup*words+page]|=bit;
                    output[(FarGroups+u.Seat)*words+page]|=bit;
                    return (1UL<<WorkGroup)|(1UL<<StandingGroup)|(1UL<<(FarGroups+u.Seat));
                }
#endif
                // Admission runs from the end of the settled roster. A
                // successful boarding removes only that row, so all lower
                // ranks are still valid. Reverse both page and bit to keep
                // one writer per word, including a partial last page.
                if(u.State==Work.Board)
                {
                    output[(BoardingGroup+1)*words-1-page]|=1u<<(31-(row&31));
                    ready|=1UL<<BoardingGroup;
                }

                // Between casualty settlement and Work, earlier phases may
                // cancel jobs. New orders and standing assignments cannot
                // start until after Work. Recheck live state when dispatched.
                if(Working(u))
                {
                    output[WorkGroup*words+page]|=bit;
                    ready|=1UL<<WorkGroup;
                }

                // Construction can complete this tick. Keep the deadline
                // even for a foundation and check readiness only at Standing.
                if((u.Duty!=Duty.Off || u.Maintain!=0) && tick>=u.CheckAt)
                {
                    output[StandingGroup*words+page]|=bit;
                    ready|=1UL<<StandingGroup;
                }

                // Only commands can initiate industrial work. Include both
                // ends of a transfer even when one is empty or still moving.
                // The handoff can change a later partner's action this tick.
                if(RidgeDesigns.Industrial(u.Kind) &&
                    (u.Detail.Mode==FieldOp.Transfer || u.Returning || u.State==Work.Gather))
                {
                    int group=FarGroups+game.SeatCount+u.Seat;
                    output[group*words+page]|=bit;
                    ready|=1UL<<group;
                }

                // FarStep owns precise cooling, availability and operation
                // rules. Keep busy, cooling and reserve-bearing rows in the
                // same per-seat order as the live field.
                if(game.sides[u.Seat]==Side.FarShore && (u.Detail.Charge>0 ||
                    u.Detail.Mode!=FieldOp.None || u.Kind==Hull.Base && game.reserveSurveyorSpent[u.Seat]))
                {
                    output[(FarGroups+u.Seat)*words+page]|=bit;
                    ready|=1UL<<(FarGroups+u.Seat);
                }
                return ready;
            }

            // RetireDead compacts survivors without reordering them. A later
            // boarding, release, capture or spawn invalidates this cut, even
            // when a subsequent change restores the same population.
            internal void Seal(Duel game)
            {
                version=game.units.MembershipVersion;
                committed=true;
            }

            // A dense health pass reads the complete live prefix, independent
            // of roster order and slot reuse. With no deaths there are no
            // callbacks or releases. The writer can prepare the exact same
            // due rows and seat mask together, then skip RetireDead entirely.
            internal bool TryPrepareIntact(Duel game,out int survivors)
            {
                survivors=0;
#if CROSSING_CHECKS
                if(Scan) return false;
#endif
                foreach(int health in game.units.Hot.Health)
                    if(health<=0) return false;
                survivors=Prepare(game,true);
#if CROSSING_CHECKS
                IntactPasses++;
#endif
                return true;
            }

            // Each job owns a complete word in every selection, including
            // the final short word. A new assignment cannot race a sibling.
            private void PrepareWord(int word)
            {
                var game=input!;
                var output=bits.Span;
                int end=Math.Min((word+1)<<5,count);
                ulong ready=0;
                uint survivors=0;
                for(int i=word<<5;i<end;i++)
                {
                    var u=game.units[i];
                    ready|=Classify(game,u,i,output);
                    if(settling && RidgeDesigns.Qualifies(u.Kind) && u.BuildTicks==0)
                        survivors|=1u<<u.Seat;
                }
                // The survival group has one seat mask per roster word.
                if(settling) output[SurvivorGroup*words+word]=survivors;
                groups[word]=ready;
#if CROSSING_CHECKS
                // The tail is written by just one worker. Verify the joined
                // discard before retry, including a stray due producer.
                if(settling && word==words-1 && FailIntactTail)
                {
                    FailIntactTail=false;
                    output[WorkGroup*words+word]=uint.MaxValue;
                    throw new InvalidOperationException("Interrupted survivor preparation");
                }
#endif
            }

            private void Discard()
            {
                bits.Span.Clear();
                groups.Span.Clear();
            }

            private int Prepare(Duel game,bool settle)
            {
                var roster=game.units.MembershipVersion;
                var vitals=game.units.Hot.VitalVersion;
                Begin(game);
                count=game.units.Count;
                var ready=groups.Reserve(game,words);
                input=game;
                settling=settle;
                try
                {
                    if(words>1 && !game.CandidateKernel.Serial) RidgePreparation.Run(words,prepare,discard);
                    else for(int word=0;word<words;word++) PrepareWord(word);
                }
                finally { input=null; settling=false; }
                if(tick!=game.Tick || roster!=game.units.MembershipVersion || settle && vitals!=game.units.Hot.VitalVersion)
                    throw new InvalidOperationException("Roster changed during due work.");
                uint survivors=0;
                var output=bits.Span;
                for(int i=0;i<words;i++)
                {
                    scheduled|=ready[i];
                    if(settle) survivors|=output[SurvivorGroup*words+i];
                }
                Seal(game);
#if CROSSING_CHECKS
                if(!settle) Rebuilds++;
#endif
                return unchecked((int)survivors);
            }

            internal Rows Select(Duel game,RidgePhase phase,int seat=0,bool harvest=false)
            {
                // Usually the casualty pass already supplied the mask. A
                // mutation between that pass and the first actual consumer
                // invalidates it, even if a replacement left count unchanged.
                if(!committed || tick!=game.Tick || count!=game.units.Count ||
                    version!=game.units.MembershipVersion || game.Phase!=phase) Prepare(game,false);
                int group=phase switch
                {
                    RidgePhase.Shelter => BoardingGroup,
                    RidgePhase.Work => WorkGroup,
                    RidgePhase.Standing => StandingGroup,
                    RidgePhase.Economy when game.IsParticipantSeat(seat) => FarGroups+seat+(harvest ? game.SeatCount : 0),
                    _ => throw new ArgumentOutOfRangeException(nameof(phase))
                };
                return new Rows(bits.Span,group*words,(scheduled&(1UL<<group))==0 ? 0 : words);
            }

            // Features and Engineering precede casualties. Reuse the same
            // scratch before Begin replaces it. Copy ranks, never references,
            // since settling a row can cancel it and compact the active set.
            // A cold roster keeps the original ordered pass.
            internal Rows Field(Duel game,bool spans)
            {
                var active=game.units.FieldOrders(spans);
#if CROSSING_CHECKS
                if(Scan) active=null;
#endif
                if(active==null || active.Count==game.units.Count) return Rows.All(game.units.Count);
                if(active.Count==0) return default;
                int pages=CandidateWords(game.units.Count);
                committed=false;
                var scratch=bits.Reserve(game,pages);
                scratch.Clear();
                foreach(var actor in active)
                {
                    int rank=game.units.Hot.Rank(actor.Row);
                    scratch[rank>>5]|=1u<<(rank&31);
                }
                return new Rows(scratch,0,pages);
            }

            // The mask is frozen until the next phase, so a just-completed
            // production ticket cannot schedule its child into the same pass.
            internal ref struct Rows
            {
                private readonly ReadOnlySpan<uint> bits;
                private readonly int start, words;
                private int page;
                private uint pending;
                internal Rows(ReadOnlySpan<uint> bits,int start,int words)
                {
                    this.bits=bits; this.start=start; this.words=words;
                    page=-1;
                    pending=0;
                }

                internal static Rows All(int count) => new(default,0,count);
                internal bool Empty => words==0;

                // Only groups encoded from the high end use this cursor.
                internal int Previous()
                {
                    int offset=Next();
                    return offset<0 ? -1 : (words<<5)-1-offset;
                }
                internal int Next()
                {
                    if(bits.IsEmpty) return ++page<words ? page : -1;
                    while(pending==0)
                    {
                        if(++page>=words) return -1;
                        pending=bits[start+page];
                    }
                    return (page<<5)+RidgeBits.TakeBit(ref pending);
                }
            }
        }
    }
}
