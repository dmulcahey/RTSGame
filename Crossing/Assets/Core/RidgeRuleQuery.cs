#nullable enable
using System;

namespace Crossing
{
    // One synchronous rule invocation. Live queries borrow the current phase.
    // Never retain the query across a mutation or transfer it to a worker.
    internal readonly partial struct RuleQuery
    {
        private readonly Duel.RuleSurface surface;
        private readonly DuelView? view;
        private Duel? game => view==null ? surface.Writer : null;
        internal int Seat => view?.Seat ?? surface.Seat.Index;

        internal RuleQuery(Duel game,int seat)
        {
            view=null;
            surface=new Duel.RuleSurface(game,seat,-1,out _);
        }

        // Borrow the supplied report. The caller owns its publication,
        // session and audience checks. This constructor grants no access.
        internal RuleQuery(DuelView view)
        {
            surface=default;
            this.view=view;
        }

        internal RidgeConfig Config => game?.Config ?? view!.Config;
        internal RidgeMap Layout => view?.Layout ?? surface.Ground;
        internal Side Own => game!=null ? game.RuleSide(Seat) : view!.Own;
        internal Side FactionOf(int seat) => game!=null ? game.RuleSide(seat) : view!.FactionOf(seat);
        internal bool Hostile(int seat) => game!=null ? game.Hostile(Seat,seat) : view!.Hostile(seat);
        // Specialist operations belong to the owner. A command grant covers
        // March and Attack only, and an all-seats observer cannot issue orders.
        internal bool CanOrderSpecialist(Contact actor) =>
            actor.Seat==Seat && (game!=null ? game.InPlay(Seat) :
                RidgeActions.CanDirect(view!,actor) && ReferenceEquals(actor,view!.ReportedContact(actor.Id)));
        internal int SeatCount => game?.SeatCount ?? view!.SeatCount;
        internal int Tick => game?.Tick ?? view!.Tick;
        internal int Plan => game!=null ? game.RulePlan(Seat) : view!.Plan;
        internal int Stock => game!=null ? game.RuleStock(Seat) : view!.Stock;
        internal int Rare => game!=null ? game.RuleRare(Seat) : view!.Rare;
        internal int Doctrine => game!=null ? game.RuleDoctrine(Seat) : view!.Doctrine;
        internal CampusReport HomeWorks => game!=null ? game.RuleWorks(Seat) : view!.HomeWorks;
        internal ReportRows<Wreck> Wrecks => game!=null ? game.RuleWrecks(Seat) : view!.Wrecks;
        internal Contact? Contact(int id) => game!=null ? game.RuleContact(Seat,id) : view!.ReportedContact(id);

        internal bool RepairClaimed(int target)
        {
            if(game!=null) return game.VisibleRepairClaim(Seat,target);
            foreach(var c in OwnContacts)
                if(c.Seat==Seat && c.RepairId==target) return true;
            return false;
        }

        internal enum Selection : byte { Visible, Owned, Sites, Claims, Bays }
        internal Rows Construction => new Rows(this,Selection.Claims);
        internal Rows Bays => new Rows(this,Selection.Bays);
        internal Rows Visible => new Rows(this,Selection.Visible);
        internal Rows OwnContacts => new Rows(this,Selection.Owned);
        internal Rows OwnSites => new Rows(this,Selection.Sites);

        // The live owner path starts on the seat or structure index. The UI
        // can only iterate the already authorized contacts of its generation.
        internal struct Rows
        {
            private readonly RuleQuery query;
            private readonly Selection selection;
            private int position;
            private Contact? current;
            private bool budget;
            internal Rows(RuleQuery query,Selection selection)
            {
                this.query=query; this.selection=selection;
                current=null; position=0; budget=false;
            }
            public Rows GetEnumerator() => this;
            public Contact Current => current!;
            public bool MoveNext()
            {
                if(query.game is Duel writer)
                {
                    current=writer.NextRuleContact(query.Seat,selection,ref position,ref budget);
                    return current!=null;
                }
                var rows=query.view!.Contacts;
                while(position<rows.Length)
                {
                    var c=rows[position++];
                    if(selection==Selection.Bays)
                    {
                        if(c.Bay==0) continue;
                    }
                    else if(selection!=Selection.Visible && c.Seat!=query.Seat ||
                        selection==Selection.Sites && RidgeStats.Mobile(c.Kind) ||
                        selection==Selection.Claims && RidgeStats.Mobile(c.Kind) && !c.Placement) continue;
                    current=c;
                    return true;
                }
                current=null;
                return false;
            }
        }
    }

    public sealed partial class Duel
    {
        // The immutable map owns its survey stamp, physical profile, disclosed
        // deposits, passages and site geometry. Keep its reference, never a
        // second table or a truncated hash. Only this invocation may combine
        // that ground with live balances, contacts or destination claims.
        internal readonly struct RuleSurface
        {
            private readonly Duel owner;
            private readonly RidgeMap ground,reported;
            private readonly SensorStamp sensors;
            private readonly long revision;
            private readonly RidgePhase phase;
            private readonly ulong writes;
            internal readonly SeatId Seat;
            internal readonly PassageSet Warnings;

            internal RuleSurface(Duel game,int seat,int node,out SeamObservation reading)
            {
                if(!SeatId.TryCreate(seat,game.SeatCount,out Seat))
                    throw new ArgumentOutOfRangeException(nameof(seat));
                if(game.Phase==RidgePhase.Interrupted)
                    throw new InvalidOperationException("Interrupted match has no live rule surface.");
                owner=game;
                revision=game.Revision;
                phase=game.Phase;
                sensors=new SensorStamp(game);
                reported=game.HostRoute(seat);
                writes=game.units.Hot.ReportVersion;
                var sources=game.PrepareSensors(redirect:true);
                using var storage=new RidgeCapacity.Scratch<uint>(sources?.Words ?? 0);
                ground=game.RuleMap(seat,new MapSight(sources,storage.Items),node,out Warnings,out reading);
            }

            // A command can start and finish at the same tick. A body or
            // passage can also change before the current phase has ended.
            // Neither event invalidates the immutable map held by a reader.
            internal bool Current => owner!=null && owner.Revision==revision && owner.Phase==phase &&
                owner.units.Hot.ReportVersion==writes && owner.HostRoute(Seat.Index)==reported && sensors.Matches(owner);
            internal Duel Writer => Current ? owner :
                throw new InvalidOperationException("Expired live rule surface.");
            internal RidgeMap Ground { get { _=Writer; return ground; } }
            internal RidgeHarvestFacts CargoFacts(int carrier) => Writer.HarvestFacts(this,default,carrier);
        }

        internal RidgeMap RuleMap(int seat) => new RuleSurface(this,seat,-1,out _).Ground;

        private RidgeMap RuleMap(int seat,MapSight eyes) => RuleMap(seat,eyes,-1,out _,out _);

        private RidgeMap RuleMap(int seat,MapSight eyes,int node,out PassageSet warnings,out SeamObservation selected)
        {
            // Position checks may see only the same survey as a direct
            // player preview. A failed placement cannot probe hidden ore.
            SeamMask fields=default;
            selected=default;
            bool opening=layout.FreePlacement && !AllActiveSeatsReady;
            for(int id=0;id<layout.SiteTotal;id++)
            {
                var reading=ReportedReading(seat,id,opening,false,eyes);
                if(reading.Known) fields=fields.With(id);
                if(id==node) selected=reading;
            }
            return ReportedPassages(seat,false,null,null,out warnings,eyes).WithDisclosedDeposits(fields);
        }
        internal Side RuleSide(int seat) => sides[seat];
        internal int RuleStock(int seat) => stock[seat];
        internal int RuleRare(int seat) => rare[seat];
        internal int RulePlan(int seat) => plans[seat];
        internal int RuleDoctrine(int seat) => study[seat].Branch;
        internal CampusReport RuleWorks(int seat) => ReportWorks(seat,seat);
        internal ReportRows<Wreck> RuleWrecks(int seat) => VisibleWrecks(seat,false,default);

        private bool RuleVisible(int seat,Unit u) =>
            (!layout.FreePlacement || AllActiveSeatsReady || u.Seat==seat) && RidgeVisible(seat,u);

        internal Contact? RuleContact(int seat,int id)
        {
            var u=Find(id);
            bool budget=false;
            return u!=null && RuleVisible(seat,u) ? RuleRow(seat,u,ref budget) : null;
        }

        internal Contact? NextRuleContact(int seat,RuleQuery.Selection select,ref int index,ref bool budget)
        {
            // Test the producer and queue before performing foreign sight or
            // redaction. The producer and its door have separate disclosure.
            bool bays=select==RuleQuery.Selection.Bays;
            bool claims=select==RuleQuery.Selection.Claims;
            var source=select==RuleQuery.Selection.Owned ? units.ForSeat(seat).Actors :
                claims || select==RuleQuery.Selection.Sites ? units.ForSeat(seat).Sites :
                bays ? units.Sites : null;
            while(index<(source?.Count ?? units.Count))
            {
                var actor=source==null ? units[index++] : source[index++];
                if(bays && (RidgeFabrication.Product(actor.Kind)==default || actor.Training.Count==0 ||
                    actor.Training.Peek().Bay==0)) continue;
                if(!RuleVisible(seat,actor)) continue;
                var row=RuleRow(seat,actor,ref budget);
                if(!bays || row.Bay!=0) return row;
            }
            if(claims && layout.FreePlacement)
            {
                int cursor=index-source!.Count;
                while(units.Hot.NextBuilding(ref cursor) is Unit worker)
                {
                    index=source.Count+cursor;
                    if(worker.Seat==seat && worker.Kind==Hull.Worker && worker.Health>0)
                        return RuleRow(seat,worker,ref budget);
                }
            }
            return null;
        }

        partial void RuleRowVisited();
        private Contact RuleRow(int seat,Unit u,ref bool budget)
        {
            RuleRowVisited();
            var c=DescribeActor(u,seat);
            bool Missing(int id) => id>=0 && !(Find(id) is Unit target && RuleVisible(seat,target));
            if(c.FiringAt>=0 || c.AttackId>=0 || c.RepairId>=0)
                DuelView.RedactContact(c,Missing(c.FiringAt),Missing(c.AttackId),Missing(c.RepairId));
            if(u.Seat!=seat) return c;
            if(!RidgeStats.Mobile(u.Kind) || u.Kind==Hull.Procession)
            {
                if(!budget) { GridBudgetFor(seat,gridPreview); budget=true; }
                gridPreview.Held.TryGetValue(u.Id,out var held);
                c.GridHeld=held;
                if(u.Kind==Hull.Clinic)
                    foreach(var plan in clinicForecast)
                        if(plan.Site==u)
                        {
                            GridForecast.ClinicStatus(c,held,plan.Partner);
                            break;
                        }
            }
            if(c.State==Work.Salvage)
                GridForecast.SalvageStatus(c,u.WreckId,u.Capturing,RuleWrecks(seat));
            return c;
        }
    }
}
