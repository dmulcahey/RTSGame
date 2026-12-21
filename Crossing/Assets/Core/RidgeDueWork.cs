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
            private const int WorkGroup=0, StandingGroup=1, FarGroups=2;
            private uint[] bits=Array.Empty<uint>();
            private int words, tick, count;
            private ulong version;
#if CROSSING_CHECKS
            internal bool Scan;
            internal int Rebuilds;
#endif

            internal void Begin(Duel game)
            {
                // The admitted field bounds all groups. Reserve one bit per
                // ordered row per group, reusing the pages on later ticks.
                words=(game.units.Count+31)>>5;
                int length=words*(FarGroups+game.SeatCount);
                if(bits.Length<length) bits=new uint[Math.Max(length,bits.Length*2)];
                else Array.Clear(bits,0,length);
                count=0;
                tick=game.Tick;
            }

            internal void Include(Duel game,Unit u)
            {
                int row=count++;
                int page=row>>5;
                uint bit=1u<<(row&31);
#if CROSSING_CHECKS
                // The reference executes the original full loops, including
                // idle workers, empty producers and posts not yet due.
                if(Scan)
                {
                    bits[WorkGroup*words+page]|=bit;
                    bits[StandingGroup*words+page]|=bit;
                    bits[(FarGroups+u.Seat)*words+page]|=bit;
                    return;
                }
#endif
                // Between casualty settlement and Work, earlier phases may
                // cancel jobs. New orders and standing assignments cannot
                // start until after Work. Recheck live state when dispatched.
                bool working=u.Kind switch
                {
                    Hull.Worker => u.NodeId>=0 || u.ResupplyId>0 ||
                        u.State is Work.Build or Work.Repair or Work.Salvage,
                    Hull.Skimmer => u.NodeId>=0,
                    _ => u.Training.Count!=0
                };
                if(working) bits[WorkGroup*words+page]|=bit;

                // Construction can complete this tick. Keep the deadline
                // even for a foundation and check readiness only at Standing.
                if((u.Duty!=Duty.Off || u.Maintain!=0) && tick>=u.CheckAt)
                    bits[StandingGroup*words+page]|=bit;

                // FarStep owns precise cooling, availability and operation
                // rules. Keep busy, cooling and reserve-bearing rows in the
                // same per-seat order as the live field.
                if(game.sides[u.Seat]==Side.FarShore && (u.Detail.Charge>0 ||
                    u.Detail.Mode!=FieldOp.None || u.Kind==Hull.Base && game.reserveSurveyorSpent[u.Seat]))
                    bits[(FarGroups+u.Seat)*words+page]|=bit;
            }

            // RetireDead compacts survivors without reordering them. A later
            // boarding, release, capture or spawn invalidates this cut, even
            // when a subsequent change restores the same population.
            internal void Seal(Duel game) => version=game.units.MembershipVersion;

            internal Rows Select(Duel game,RidgePhase phase,int seat=0)
            {
                if(tick!=game.Tick || count!=game.units.Count || version!=game.units.MembershipVersion ||
                    game.Phase!=phase)
                {
                    // Direct phase checks outside a step also need fresh rows.
                    Begin(game);
                    foreach(var actor in game.units) Include(game,actor);
                    Seal(game);
#if CROSSING_CHECKS
                    Rebuilds++;
#endif
                }
                int group=phase switch
                {
                    RidgePhase.Work => WorkGroup,
                    RidgePhase.Standing => StandingGroup,
                    RidgePhase.Economy => FarGroups+seat,
                    _ => throw new ArgumentOutOfRangeException(nameof(phase))
                };
                return new Rows(bits,group*words,words);
            }

            // The mask is frozen until the next phase, so a just-completed
            // production ticket cannot schedule its child into the same pass.
            internal struct Rows
            {
                private readonly uint[] bits;
                private readonly int start, words;
                private int page;
                private uint pending;
                internal Rows(uint[] bits,int start,int words)
                {
                    this.bits=bits; this.start=start; this.words=words;
                    page=-1;
                    pending=0;
                }

                internal int Next()
                {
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
