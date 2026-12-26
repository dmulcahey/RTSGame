#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // One quote, one seat. For an existing report read its contacts in place.
    // A simulation quote borrows current destination claims until it returns.
    // Snapshot receivers and sensitive repair/salvage positions on the same
    // cut. Hidden targets must reserve the reported point, not the true one.
    internal readonly partial struct RidgeHarvestFacts
    {
        internal readonly struct Stand
        {
            internal readonly int Id, X, Y, Heading;
            internal readonly Hull Kind;
            internal Stand(int id,Hull kind,int x,int y,int heading=0)
            { Id=id; Kind=kind; X=x; Y=y; Heading=heading; }
            internal static bool Receiver(Hull kind,int ticks,int health) =>
                ticks==0 && health>0 && RidgeStanding.Producer(kind);
            internal static bool Reserves(Hull kind) => RidgeStats.Mobile(kind) && !RidgeStats.Marine(kind);
        }

        internal readonly RidgeMap Layout;
        internal readonly RidgeConfig Config;
        internal readonly Side Own;
        internal readonly int Seat, Bank, HomePad, Amount, Warnings;
        internal readonly bool Observed, Closed;
        private readonly DuelView.ContactList contacts;
        private readonly Duel? live;
        private readonly List<Stand>? stands;
        private readonly int count, hostiles, firstClaim;
        private readonly Contact? carrier;

        internal RidgeHarvestFacts(DuelView report,int node=-1)
        {
            Seat=report.Seat; Bank=report.BankOf(Seat); Own=report.Own; Layout=report.Layout; Config=report.Config;
            HomePad=report.HomePad; Closed=RidgeActions.KilnClosed(report.HomeWorks);
            Observed=report.Observed(node);
            Amount=(uint)node<report.Remaining.Length ? report.Remaining[node] : -1;
            hostiles=report.HostileMask;
            contacts=report.Units; count=contacts.Length; firstClaim=0; stands=null; carrier=null; live=null;
            Warnings=0;
            for(int i=0;i<report.Passages.Length;i++)
                if(report.Passages[i].Warning>0) Warnings|=1<<i;
        }

        internal RidgeHarvestFacts(int seat,int bank,int hostileMask,Side own,RidgeMap layout,RidgeConfig config,int pad,
            bool closed,int warnings,bool observed,int amount,List<Stand>? positions,int firstClaim,Duel game,Contact? target)
        {
            hostiles=hostileMask;
            this.firstClaim=firstClaim;
            Seat=seat; Bank=bank; Own=own; Layout=layout; Config=config; HomePad=pad; Closed=closed;
            Warnings=warnings; Observed=observed; Amount=amount;
            stands=positions; count=positions?.Count ?? 0; live=game; carrier=target; contacts=default;
        }

        internal Contact? Carrier(int id)
        {
            if(live!=null) return carrier?.Id==id ? carrier : null;
            foreach(var c in contacts)
                if(c.Id==id && c.Seat==Seat && c.Kind==Hull.Thimble && c.Health>0) return c;
            return null;
        }

        // Failed jobs and direct trips need no weapon projection. Live
        // quotes borrow the same authorized cut as other route consumers.
        internal bool Safe(int speed,int x,int y,Stack<(int X,int Y)> path) =>
            live!=null ? live.HarvestSafe(Seat,Layout,speed,x,y,path) :
                FrontierCampus.Safe(Layout,Config,hostiles,contacts,speed,x,y,path);

        internal Stack<(int X,int Y)>? Approach(RidgeMap board,Contact mover,Contact? source,int x,int y,
            List<(int L,int T,int R,int B)>? traffic)
        {
            if(board.WorldScale && source!=null && (mover.X,mover.Y)!=(x,y))
                return RidgeActions.ToChute(live,board,new RidgeSite(source,bank:Bank),mover.Kind,
                    mover.X,mover.Y,x,y,mover.Heading,null);
            return RidgeConvoy.Plan(live,board,mover.Kind,mover.X,mover.Y,x,y,traffic,
                board.WorldScale ? mover.Heading : -1);
        }

        internal int Count => count;
        internal bool Receiver(int index,out RidgeSite site)
        {
            site=default;
            if(stands!=null)
            {
                var s=stands[index];
                if(!RidgeStanding.Producer(s.Kind)) return false;
                site=new RidgeSite(Layout.WorldScale,s.Id,Seat,s.Kind,s.X,s.Y,s.Heading,Layout.Scale,bank:Bank);
            }
            else
            {
                var c=contacts[index];
                if(c.Seat!=Seat || !Stand.Receiver(c.Kind,c.BuildTicks,c.Health)) return false;
                site=new RidgeSite(c,bank:Bank);
            }
            return true;
        }

        internal static bool Blocks(RidgeMap layout,Contact mover,Contact? source,int x,int y,Stand s)
        {
            if(s.Id==mover.Id || !Stand.Reserves(s.Kind) || layout.WorldScale && s.Id==source?.Id) return false;
            long gap=layout.WorldScale ? layout.Scale.Gap(mover.Kind,s.Kind) : Duel.Gap(mover.Kind,s.Kind,layout.Scale);
            long dx=s.X-x,dy=s.Y-y;
            return dx*dx+dy*dy<gap*gap;
        }

        partial void StandVisited();

        internal bool Taken(Contact mover,Contact? source,int x,int y)
        {
            if(live!=null && live.DeliveryReserved(Seat,mover,source,x,y)) return true;
            for(int i=firstClaim;i<count;i++)
            {
                StandVisited();
                Stand s;
                if(stands!=null) s=stands[i];
                else
                {
                    var c=contacts[i];
                    if(c.Seat!=Seat) continue;
                    s=new Stand(c.Id,c.Kind,c.TargetX,c.TargetY);
                }
                if(Blocks(Layout,mover,source,x,y,s)) return true;
            }
            return false;
        }
    }

    public sealed partial class Duel
    {
        // Match the owner fields used by HarvestQuote and CargoQuote. A
        // loaded carrier without a standing assignment has no reported seam.
        private Contact HarvestContact(Unit u) => new Contact
        {
            Id=u.Id, Seat=u.Seat, Kind=u.Kind, Health=u.Health, BuildTicks=u.BuildTicks,
            X=u.MapX, Y=u.MapY, Heading=u.Heading, WorldScale=layout.WorldScale, Scale=Scale,
            Detail=u.Detail, State=u.State, Speed=u.Speed, Cargo=u.Cargo,
            NodeId=u.DropOnly ? -1 : u.NodeId, Flags=layout.WorldScale ? u.Flags : OrderFlags.None
        };

        // Harvest and formation reservations must agree with the reported
        // destination even after a paused sight change hides a repair or wreck.
        private (int X,int Y) ReportedDestination(Unit u,bool opening)
        {
            bool idle=u.RepairId>=0 && (Find(u.RepairId) is not Unit repair ||
                    opening && repair.Seat!=u.Seat || !RidgeVisible(u.Seat,repair)) ||
                u.State==Work.Salvage && VisibleWreck(u.Seat,u.WreckId)<0;
            return idle ? (u.MapX,u.MapY) : (u.TargetX,u.TargetY);
        }

        private static bool SensitiveDestination(Unit actor) =>
            actor.RepairId>=0 || actor.State==Work.Salvage;

        internal bool DeliveryReserved(int seat,Contact mover,Contact? source,int x,int y)
        {
            bool Blocks(Unit actor) =>
                actor.Health>0 && !SensitiveDestination(actor) &&
                RidgeHarvestFacts.Blocks(layout,mover,source,x,y,
                    new RidgeHarvestFacts.Stand(actor.Id,actor.Kind,actor.TargetX,actor.TargetY));
            bool Scan()
            {
                foreach(var u in units.ForSeat(seat).Actors) if(Blocks(u)) return true;
                return false;
            }

            var lanes=PreparedLanes();
            if(lanes==null) return Scan();
            var rows=lanes.Near(seat,x,y);
            bool answer=false;
            for(var u=rows.Next();u!=null;u=rows.Next())
                if(Blocks(u)) { answer=true; break; }
#if CROSSING_SPATIAL_SHADOW
            if(answer!=Scan()) throw new InvalidOperationException($"Receiver mismatch for {mover.Id} at {Tick}.");
#endif
            return answer;
        }

        partial void CountSupplyRows(int stands,int sources);

        // Only seat, producer kind and roster order are stable. Read completion,
        // power, stock, payment, reservations and paths at the original caller.
        private List<Unit> SupplySites(int seat)
        {
            var sites=candidates?.Blockers==false ? units.Sites : units.ForSeat(seat).Producers;
            CountSupplyRows(0,sites.Count);
            return sites;
        }

        internal RidgeHarvestFacts HarvestFacts(int seat,int node=-1,int carrier=0)
        {
            bool opening=layout.FreePlacement && !BothReady;
            bool observed=false;
            int amount=(uint)node<remaining.Length ? ReportedSeam(seat,node,opening,false,out observed) : -1;
            var roads=ReportedPassages(seat,false,null,null,out int warnings);
            List<RidgeHarvestFacts.Stand>? stands=null;
            Contact? target=null;
            var team=units.ForSeat(seat);
            int firstClaim=0;
            void Consider(Unit u)
            {
                if(u.Health<=0) return;
                if(RidgeHarvestFacts.Stand.Receiver(u.Kind,u.BuildTicks,u.Health))
                    (stands??=new()).Add(new RidgeHarvestFacts.Stand(u.Id,u.Kind,u.MapX,u.MapY,u.Heading));
                else if(SensitiveDestination(u) && RidgeHarvestFacts.Stand.Reserves(u.Kind))
                {
                    var claim=ReportedDestination(u,opening);
                    (stands??=new()).Add(new RidgeHarvestFacts.Stand(u.Id,u.Kind,claim.X,claim.Y));
                }
            }
            if(candidates?.Blockers==false)
            {
                CountSupplyRows(team.Actors.Count,0);
                foreach(var u in team.Actors)
                {
                    if(u.Id==carrier && u.Kind==Hull.Thimble && u.Health>0) target=HarvestContact(u);
                    Consider(u);
                }
            }
            else
            {
                CountSupplyRows(team.Producers.Count+team.Sensitive.Count,0);
                if(carrier>0 && Find(carrier) is Unit u && u.Seat==seat && u.Health>0 && u.Kind==Hull.Thimble)
                    target=HarvestContact(u);
                foreach(var site in team.Producers) Consider(site);
                // Skip the stationary prefix once per quote. Otherwise every
                // face of every producer would recheck every other building.
                while(stands!=null && firstClaim<stands.Count && !RidgeHarvestFacts.Stand.Reserves(stands[firstClaim].Kind))
                    firstClaim++;
                foreach(var actor in team.Sensitive) Consider(actor);
            }
            return new RidgeHarvestFacts(seat,BankOf(seat),HostileMask(seat),sides[seat],roads,Config,homePads[seat],
                RidgeActions.KilnClosed(works[seat]),warnings,observed,amount,
                stands,firstClaim,this,target);
        }
    }
}
