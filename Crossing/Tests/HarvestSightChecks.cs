#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The check reads the same pending boundary as the next command.
        internal bool HasSightGap(int seat) => sightings?[seat]?.Pending(this)==true;
    }

    public static partial class DuelChecks
    {
        internal static void HarvestSightChecks()
        {
            foreach(int fog in new[]{0,1})
            {
                Duel Start()
                {
                    var match=CapacityGame(CapacityRules(("fog",fog)),solo:false);
                    CapacityStart(match);
                    return match;
                }
                var fast=Start();
                var observed=Start();
                void Compare()
                {
                    Require(fast.SaveState().SequenceEqual(observed.SaveState()),"Gather changed authoritative state");
                    for(int seat=0;seat<fast.SeatCount;++seat)
                        Require(SeatPacket(fast.View(seat)).SequenceEqual(SeatPacket(observed.View(seat))),
                            $"Gather changed contact continuity for seat {seat} with fog {fog}");
                }
                Compare();
                for(int seat=0;seat<fast.SeatCount;++seat)
                {
                    var start=observed.View(seat);
                    int node=RidgeLayout.HomeNode(start.HomePad);
                    if(fog==0) Require(start.Units.Any(c=>c.Seat!=seat),"Sight test has no opposing contact");
                    int accepted=0;
                    foreach(var actor in start.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker))
                    {
                        var order=new Directive(Maneuver.Gather,actor.Id,node,flags:OrderFlags.Direct);
                        bool ok=fast.Apply(seat,order);
                        Require(observed.Apply(seat,order)==ok,"Observation changed harvest acceptance");
                        if(ok) ++accepted;
                        for(int viewer=0;viewer<fast.SeatCount;++viewer)
                        {
                            observed.View(viewer);
                            Require(!fast.HasSightGap(viewer),"Worker redirect discarded the committed observer origin");
                        }
                    }
                    Require(accepted>0,"No gather orders accepted");
                }
                Compare();
                long prior=fast.KnowledgeUpdates(0);
                fast.Step();
                observed.Step();
                for(int viewer=0;viewer<fast.SeatCount;++viewer)
                    Require(!fast.HasSightGap(viewer) && fast.KnowledgeUpdates(viewer)==prior+1 &&
                        fast.KnowledgeUpdates(viewer)==observed.KnowledgeUpdates(viewer),
                        "A tick failed to commit exactly once for each viewer");
                Compare();
            }
            Console.WriteLine("PASS worker redirects retain sight until movement, continuous versus omitted reports");
        }
    }
}
