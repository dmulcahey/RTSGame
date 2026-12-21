#nullable enable
using System;
using System.Linq;
namespace Crossing
{
    public sealed partial class Duel
    {
        internal void StageReach(int actorId,(int X,int Y) p)
        {
            using var edit = new Scenario.Edit(this);
            var a=Find(actorId)!;
            if(!RidgeOpen(a,p.X,p.Y)) throw new Exception($"Reach staging obstructed id {actorId} at {p}");
            ReleaseTask(a);a.X=p.X;a.Y=p.Y;RidgeStop(a);
        }
        internal int ReachSiege(int id)
        {
            using var edit = new Scenario.Edit(this);
            var target=Find(id)!;
            foreach(int dy in new[]{8500,-8500,7000,-7000})
            {
                int x=Round(target.X),y=Round(target.Y)+dy;
                if(RidgeOpen(target,x,y) && layout.FireLine(x,y,x,Round(target.Y)))
                    return RidgeAdd(1-target.Seat,Hull.Heavy,(x,y)).Id;
            }
            throw new Exception("No clear north/south siege staging");
        }
        internal void AskToFound(int seat)=>RidgeThink(ControllerView(seat));
    }
    public static partial class DuelChecks
    {
        // Independent expectations from the shipped command format, including
        // distinct interpretations of 2 and integers wider than a byte.
        private static void WorksPacketShape()
        {
            int[] unassigned={1,2,3,7}, assigned={2,4,5,6};
            foreach(int actor in new[]{-1,0,23})
            foreach(int action in new[]{int.MinValue,-1,0,1,2,3,4,5,6,7,8,257,int.MaxValue})
            foreach(int y in new[]{-1,0,1})
            {
                bool allowed=y==0 && actor>=0 && (actor==0 ? unassigned : assigned).Contains(action);
                Require(RidgeStanding.Valid(Maneuver.Found,actor,action,y)==allowed,
                    $"works format mismatch for actor={actor}, action={action}, y={y}");
            }
            Console.WriteLine("PASS works orders on all seven wire codes, actor and argument validation");
        }

        internal static void ReachChecks()
        {
            for(int seed=0;seed<16;seed++)
            {
                var m=RidgeMap.Generate(671+seed,seed%2==1,2+seed%3).WithCapacity(2+seed%5);
                Require(m.Extended && m.Height==278 && m.Top==-233000 && m.Bottom==45000,"survey depth");
                Require(m.Playable() && RidgeMap.TryBlueprint(m.Blueprint(),out var r) && r.Code==m.Code,"public board");
                foreach(var side in new[]{0,1})
                {
                    Require(m.Roads(side).Any(),"roads");
                    var w=m.SurveyPoint(side,183000,201000);
                    Require(m.Blocked(w.X,w.Y),"spinal strip");
                    var gate=m.SurveyPoint(side,183000,88000);
                    Require(!m.Blocked(gate.X,gate.Y) && m.Grade(gate.X,gate.Y)==4875,"feeder height");
                }
            }
            Console.WriteLine("PASS 16 Extended survey and road checks, saved geometry and mirrored landings");
            ReachClearance();
            WorksRecoveryEdges();
            WorksPacketShape();
            ReachOrders();
            WatchParity();
            FrontierArea(); FrontierRoutes(); WatchPressure();
            TrailChecks();
            CommandOpening();
            CommandService();
            LiveOpening();
            RidgeAdminV2();
        }

        // Exercise the same public orders in the small terrain run and the
        // packaged helper suite, including both banks of the escorted trip.
        internal static void TrailChecks()
        {
            BridgePermits(); RecruitmentChecks();
            WildChecks(); PlayerSpan(); FreeTerrain(); NorthConvoy();
            CrewThrough(); CrewThrough(true);
            ConvoyDecision();
        }
    }
}
