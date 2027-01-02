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

        private readonly Duel.RuleSurface surface;
        private readonly RidgeMap? published;
        private readonly RidgeConfig config;
        private readonly Side own;
        private readonly int seat;
        private readonly Duel.SeamObservation reading;
        private readonly PassageSet warnings;
        private readonly bool closed;
        private readonly DuelView.ContactList contacts;
        private readonly List<Stand>? stands;
        private readonly int count, hostiles, firstClaim;
        private readonly Contact? carrier;

        // Even a refusal can be decided from a copied value before any
        // route is queried. Only a published report owns a lasting copy.
        private Duel? live => published==null ? surface.Writer : null;
        private T Read<T>(T value) { _=live; return value; }
        internal RidgeMap Layout => published ?? surface.Ground;
        internal RidgeConfig Config => Read(config);
        internal Side Own => Read(own);
        internal int Seat => Read(seat);
        internal Duel.SeamObservation Reading => Read(reading);
        internal PassageSet Warnings => Read(warnings);
        internal bool Closed => Read(closed);
        internal int Count => Read(count);

        internal RidgeHarvestFacts(DuelView report,int node=-1)
        {
            surface=default;
            seat=report.Seat; own=report.Own; published=report.Layout; config=report.Config;
            closed=RidgeActions.KilnClosed(report.HomeWorks);
            reading=Duel.SeamObservation.From(report,node);
            hostiles=report.HostileMask;
            contacts=report.Units; count=contacts.Length; firstClaim=0; stands=null; carrier=null;
            warnings=default;
            for(int i=0;i<report.Passages.Length;i++)
                if(report.Passages[i].Warning>0) warnings=warnings.With(i);
        }

        internal RidgeHarvestFacts(in Duel.RuleSurface surface,int hostileMask,Side own,bool closed,
            Duel.SeamObservation reading,List<Stand>? positions,int firstClaim,Contact? target)
        {
            this.surface=surface;
            published=null;
            hostiles=hostileMask;
            this.firstClaim=firstClaim;
            seat=surface.Seat.Index; this.own=own; config=surface.Writer.Config; this.closed=closed;
            warnings=surface.Warnings; this.reading=reading;
            stands=positions; count=positions?.Count ?? 0; carrier=target; contacts=default;
        }

        internal Contact? Carrier(int id)
        {
            if(live!=null) return carrier?.Id==id ? carrier : null;
            foreach(var c in contacts)
                if(c.Id==id && c.Seat==seat && c.Kind==Hull.Thimble && c.Health>0) return c;
            return null;
        }

        // Failed jobs and direct trips need no weapon projection. Live
        // quotes borrow the same authorized cut as other route consumers.
        internal bool Safe(int speed,int x,int y,Stack<(int X,int Y)> path) =>
            live is Duel game ? game.HarvestSafe(seat,Layout,speed,x,y,path) :
                FrontierCampus.Safe(Layout,config,hostiles,contacts,speed,x,y,path);

        internal Stack<(int X,int Y)>? Approach(RidgeMap board,Contact mover,Contact? source,RidgeSite? departure,int x,int y)
        {
            if(source!=null && (mover.X,mover.Y)!=(x,y))
                return RidgeActions.ToChute(live,board,new RidgeSite(source),mover.Kind,
                    mover.X,mover.Y,x,y,mover.Heading,null);
            if(departure is RidgeSite rig)
                return RidgeActions.FromChute(live,board,rig,mover.X,mover.Y,mover.Heading,x,y);
            return board.PickupApproach(live,mover.Kind,mover.X,mover.Y,x,y,mover.Heading);
        }

        internal RidgeSite? Departure(Contact mover)
        {
            var game=live;
            if(mover.Kind!=Hull.Thimble || mover.Cargo<=0) return null;
            if(game!=null) return game.HarvestChute(seat,mover.Detail.Partner,mover.X,mover.Y);
            RidgeSite? fallback=null;
            foreach(var c in contacts)
            {
                if(c.Seat!=seat || c.Kind!=Hull.Sifter || c.Health<=0) continue;
                var rig=new RidgeSite(c);
                if(!RidgeActions.InsideChute(Layout,rig,mover.X,mover.Y)) continue;
                if(c.Id==mover.Detail.Partner) return rig;
                fallback??=rig;
            }
            return fallback;
        }

        internal bool Receiver(int index,out RidgeSite site)
        {
            var ground=Layout;
            site=default;
            if(stands!=null)
            {
                var s=stands[index];
                if(!RidgeStanding.Producer(s.Kind)) return false;
                site=new RidgeSite(s.Id,seat,s.Kind,s.X,s.Y,s.Heading,ground.Scale);
            }
            else
            {
                var c=contacts[index];
                if(c.Seat!=seat || !Stand.Receiver(c.Kind,c.BuildTicks,c.Health)) return false;
                site=new RidgeSite(c);
            }
            return true;
        }

        internal static bool Blocks(RidgeMap layout,Contact mover,Contact? source,int x,int y,Stand s)
        {
            if(s.Id==mover.Id || !Stand.Reserves(s.Kind) || s.Id==source?.Id) return false;
            long gap=layout.Scale.Gap(mover.Kind,s.Kind);
            long dx=s.X-x,dy=s.Y-y;
            return dx*dx+dy*dy<gap*gap;
        }

        partial void StandVisited();

        internal bool Taken(Contact mover,Contact? source,int x,int y)
        {
            if(live is Duel game && game.DeliveryReserved(seat,mover,source,x,y)) return true;
            for(int i=firstClaim;i<count;i++)
            {
                StandVisited();
                Stand s;
                if(stands!=null) s=stands[i];
                else
                {
                    var c=contacts[i];
                    if(c.Seat!=seat) continue;
                    s=new Stand(c.Id,c.Kind,c.TargetX,c.TargetY);
                }
                if(Blocks(Layout,mover,source,x,y,s)) return true;
            }
            return false;
        }
    }

    public sealed partial class Duel
    {
        internal RidgeSite? HarvestChute(int seat,int partner,double x,double y) => HarvestChute(seat,partner,x,y,null);

        private RidgeSite? HarvestChute(int seat,int partner,double x,double y,CandidateGrid? grid)
        {
            RidgeSite? Behind(Unit rig)
            {
                if(rig.Seat!=seat || rig.Kind!=Hull.Sifter || rig.Health<=0) return null;
                var site=SiteOf(rig);
                return RidgeActions.InsideChute(layout,site,x,y) ? site : null;
            }
            if(partner>0 && Find(partner) is Unit original && Behind(original) is RidgeSite source) return source;
            // Consuming the last source load releases both partner IDs.
            // The own rig still occupies its real rear aisle during retries.
            grid??=PositionCandidates();
            if(grid==null)
            {
                foreach(var actor in units.ForSeat(seat).Industrial)
                    if(Behind(actor) is RidgeSite fallback) return fallback;
                return null;
            }
            // Quotes can run inside another candidate scan. Keep the query's
            // roster-sized rows local to this call, off the thread stack.
            using var scratch=new RidgeCapacity.Scratch<uint>(grid.Words);
            var rows=scratch.Items;
            grid.Targets(rows,Round(x),Round(y),Scale.Gap(Hull.Thimble,Hull.Sifter)+1);
            var scan=new CandidateRows(rows,units.Count);
            for(int i=scan.Next();i>=0;i=scan.Next())
                if(Behind(units[i]) is RidgeSite fallback) return fallback;
            return null;
        }

        // Match the owner fields used by HarvestQuote and CargoQuote. A
        // loaded carrier without a standing assignment has no reported seam.
        private Contact HarvestContact(Unit u) => new Contact
        {
            Id=u.Id, Seat=u.Seat, Kind=u.Kind, Health=u.Health, BuildTicks=u.BuildTicks,
            X=u.MapX, Y=u.MapY, Heading=u.Heading, Scale=Scale,
            Detail=u.Detail, State=u.State, Speed=u.Speed, Cargo=u.Cargo,
            NodeId=u.DropOnly ? -1 : u.NodeId, Flags=u.Flags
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
            var surface=new RuleSurface(this,seat,node,out var reading);
            return HarvestFacts(surface,reading,carrier);
        }

        private RidgeHarvestFacts HarvestFacts(in RuleSurface surface,SeamObservation reading,int carrier)
        {
            int seat=surface.Seat.Index;
            bool opening=layout.FreePlacement && !AllActiveSeatsReady;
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
            return new RidgeHarvestFacts(surface,HostileMask(seat),sides[seat],
                RidgeActions.KilnClosed(works[seat]),reading,stands,firstClaim,target);
        }
    }
}
