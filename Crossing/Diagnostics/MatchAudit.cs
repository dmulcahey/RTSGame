#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    // One monitor per worker. No diagnostic state is part of Duel or either bot's inputs.
    internal sealed class MatchAudit
    {
        private const int RepeatedDecisions = 4;
        private sealed class Bank
        {
            public int decisions {get;set;}
            public int lastDecision {get;set;}
            public int accepted {get;set;}
            public int rejected {get;set;}
            public int workerSwitches {get;set;}
            public int workerReversals {get;set;}
            public int deliveries {get;set;}
            public int lastDelivery {get;set;}
            public long alloyHundredths {get;set;}
            public long rareHundredths {get;set;}
            public int lastVisibleEnemies {get;set;}
        }
        private readonly Bank[] banks={new(),new()};
        private readonly List<object> leads=new();
        private readonly Dictionary<(int seat,Maneuver action,int unit,int x,int y),(int tick,int count)> retries=new();
        private readonly Dictionary<int,((int seat,int x,int y,int node,int receiver,int cargo,bool held) state,
                                         int since,int seen,bool reported)> carriers=new();
        // Private diagnostics only. Keep plan details out of the gameplay
        // state, live reports, and the existing carrier alert allowance.
        private readonly Dictionary<(int seat,int actor),(int prior,int node,int tick)> lanes=new();
        private readonly List<object> decisions=new();
        private int total, decisionCount;
        private object? map;
        private string? failure;

        internal int[] Deliveries()=>new[]{banks[0].deliveries,banks[1].deliveries};

        internal void Decision(DuelView view)
        {
            view.RequireControllerView();
            var bank=banks[view.Seat];
            bank.decisions++;
            bank.lastDecision=view.Tick;
            bank.lastVisibleEnemies=view.Units.Count(c=>view.Hostile(c.Seat));
            foreach(var key in lanes.Keys.ToArray())
                if(key.seat==view.Seat && !view.Units.Any(c=>c.Seat==key.seat && c.Id==key.actor && c.Kind==Hull.Worker))
                    lanes.Remove(key);
            // Drop commands that didn't recur in the preceding decision.
            foreach(var key in retries.Keys.ToArray())
                if(key.seat==view.Seat && retries[key].tick<view.Tick-view.Config.ThinkTicks)
                    retries.Remove(key);
        }

        internal void Refusal(Directive order,RidgeOrderResult result)
        {
            decisionCount++;
            if(decisions.Count<64) decisions.Add(new {kind="refusal",tick=result.Tick,seat=result.Seat,
                actor=order.Unit,action=order.Action.ToString(),reason=result.Reason.ToString()});
        }

        internal void Assignment(int tick,int seat,int actor,int from,int node,string reason)
        {
            var key=(seat,actor);
            bool known=lanes.TryGetValue(key,out var previous);
            if(from<0 && known) from=previous.node;
            if(from==node) return;
            lanes[key]=(from,node,tick);
            if(from<0) return;
            bool back=known && previous.node==from && previous.prior==node;
            banks[seat].workerSwitches++;
            if(back) banks[seat].workerReversals++;
            decisionCount++;
            if(decisions.Count<64) decisions.Add(new {kind=back ? "worker-reversal" : "worker-reassignment",
                tick,seat,actor,from,node,reason,previousTick=known ? previous.tick : -1});
        }

        private void Lead(object evidence)
        {
            total++;
            if(leads.Count<64) leads.Add(evidence);
        }

        internal void ObserveOrder(int tick,int seat,Directive order,bool accepted)
        {
            var bank=banks[seat];
            var key=(seat,order.Action,order.Unit,order.X,order.Y);
            if(accepted) { bank.accepted++; retries.Remove(key); return; }
            bank.rejected++;
            // Count at most once per decision, even if the bot retries within a tick.
            if(retries.TryGetValue(key,out var prior) && prior.tick==tick) return;
            int count=prior.count+1;
            retries[key]=(tick,count);
            if(count!=RepeatedDecisions) return;
            Lead(new {kind="repeated-refusal",tick,seat,action=order.Action.ToString(),
                actor=order.Unit,x=order.X,y=order.Y,count,bank.lastVisibleEnemies});
        }

        internal void Receive(int tick,int seat,bool rare,int raw,RidgeConfig terms)
        {
            Coverage.Observe(rare ? "rareDelivery" : "delivery", tick);
            // Sum raw loads before division so independent totals include fractional carry.
            long hundredths=(long)raw*terms.RecoveryRate(rare);
            var bank=banks[seat];
            if(rare) bank.rareHundredths+=hundredths;
            else bank.alloyHundredths+=hundredths;
            bank.deliveries++; bank.lastDelivery=tick;
        }

        internal void ObserveBank(int tick,int seat,int alloy,int rare,int fraction,int rareFraction,
                                  int stock,int rareStock)
        {
            var bank=banks[seat];
            long a=100L*alloy+fraction, b=100L*rare+rareFraction;
            if(a!=bank.alloyHundredths || b!=bank.rareHundredths || stock<0 || rareStock<0)
            {
                // Hard failures must survive the advisory retention limit.
                total++;
                leads.Add(new {kind="ledger",tick,seat,stock,rareStock,actualAlloy=a,actualRare=b,
                    deltaAlloy=a-bank.alloyHundredths,
                    expectedAlloy=bank.alloyHundredths,expectedRare=bank.rareHundredths});
                failure??=$"seat {seat} delivery or stock invariant at tick {tick}";
            }
        }

        internal void Carrier(int tick,int id,int seat,int x,int y,int node,int receiver,
                              int cargo,bool held,string? reason,int window)
        {
            // Count uninterrupted time on the same return. A hold and its release each
            // begin a new interval, even if neither the target nor the position changes.
            var state=(seat,x:held?0:x,y:held?0:y,node,receiver,cargo,held);
            bool continuing=carriers.TryGetValue(id,out var last) && last.seen==tick-1 && last.state==state;
            int since=continuing ? last.since : tick;
            bool reported=continuing && last.reported;
            bool alert=!reported && (held || tick-since>=window);
            carriers[id]=(state,since,tick,reported || alert);
            if(alert)
                Lead(new {kind=held?"loaded-hold":"stationary-return",tick,since,seat,actor=id,x,y,node,receiver,cargo,reason});
        }

        internal string? Check(Duel game,RidgeMap[]? fields)
        {
            if(game.Tick==1)
            {
                (failure,map)=MapAudit.Check(game,fields ?? throw new ArgumentNullException(nameof(fields)));
                if(failure!=null) return failure;
            }
            game.AuditEconomy(this);
            if(game.Tick%Duel.Rate==0)
                foreach(int id in carriers.Keys.ToArray())
                    if(carriers[id].seen<game.Tick) carriers.Remove(id);
            return failure;
        }
        internal IEnumerable<object> CarrierLeads=>leads;
        internal object Report(int tick)=>new {tick,map,banks,leadCount=total,leads,
            omitted=total-leads.Count,decisions,omittedDecisions=decisionCount-decisions.Count,problem=failure};
    }

    public sealed partial class Duel
    {
        internal void AuditEconomy(MatchAudit audit)
        {
            for(int seat=0;seat<SeatCount;seat++)
                audit.ObserveBank(Tick,seat,study[seat].Delivered,study[seat].Rare,
                    alloyFraction[seat],rareFraction[seat],stock[seat],rare[seat]);
            AuditCarriers(audit);
        }

        internal void AuditCarriers(MatchAudit audit)
        {
            foreach(var u in units)
            {
                if(!(u.Returning || u.RouteHeld) || u.Cargo<=0 || u.Kind is not (Hull.Worker or Hull.Skimmer)) continue;
                bool held=u.RouteHeld || u.Receiver<0 || ColdShop(u.Seat);
                audit.Carrier(Tick,u.Id,u.Seat,u.MapX,u.MapY,u.LoadNode,u.Receiver,u.Cargo,held,
                    u.RouteHeld?"route":u.Receiver<0?"no receiver":held?"cold shop":null,
                    Math.Max(Config.GatherTicks,4*Config.ThinkTicks));
            }
        }
    }
}
