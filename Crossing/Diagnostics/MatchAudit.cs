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
            public int deliveries {get;set;}
            public int lastDelivery {get;set;}
            public long alloyHundredths {get;set;}
            public long rareHundredths {get;set;}
            public int lastVisibleEnemies {get;set;}
        }
        private readonly Bank[] banks={new(),new()};
        private readonly List<object> leads=new();
        private readonly Dictionary<(int seat,Maneuver action,int unit,int x,int y),(int tick,int count)> retries=new();
        private readonly Dictionary<int,(int x,int y,int node,int since,int seen,bool held)> carriers=new();
        private int total;
        private readonly string fault;
        private object? map;
        private string? failure;
        private bool injected;

        internal MatchAudit(string fault)=>this.fault=fault;

        internal void Decision(DuelView view)
        {
            var bank=banks[view.Seat];
            bank.decisions++;
            bank.lastDecision=view.Tick;
            bank.lastVisibleEnemies=view.Units.Count(c=>c.Seat!=view.Seat);
            // Drop commands that didn't recur in the preceding decision.
            foreach(var key in retries.Keys.ToArray())
                if(key.seat==view.Seat && retries[key].tick<view.Tick-view.Config.ThinkTicks)
                    retries.Remove(key);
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
            if(fault=="loop" && order.Unit==int.MaxValue)
                failure=$"seat {seat} repeated rejected {order.Action} on {count} decisions";
        }

        internal void Receive(int tick,int seat,bool rare,int raw,RidgeConfig terms)
        {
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
                Lead(new {kind="ledger",tick,seat,stock,rareStock,actualAlloy=a,actualRare=b,
                    expectedAlloy=bank.alloyHundredths,expectedRare=bank.rareHundredths});
                failure??=$"seat {seat} delivery or stock invariant at tick {tick}";
            }
        }

        internal void Carrier(int tick,int id,int seat,int x,int y,int node,int receiver,
                              int cargo,bool held,string? reason,int window)
        {
            carriers.TryGetValue(id,out var last);
            int since=last.seen==tick-1 && last.x==x && last.y==y && last.node==node ? last.since : tick;
            carriers[id]=(x,y,node,since,tick,held);
            if(held ? (!last.held || last.seen!=tick-1) : tick-since==window)
                Lead(new {kind=held?"loaded-hold":"stationary-return",tick,since,seat,actor=id,x,y,node,receiver,cargo,reason});
        }

        internal void Before(Duel game)
        {
            if(fault=="loop" && game.Tick>0 && (game.Tick-1)%game.Config.ThinkTicks==0)
                game.Apply(0,new Directive(Maneuver.March,int.MaxValue));
        }

        internal string? Check(Duel game)
        {
            if(game.Tick==1)
            {
                (failure,map)=MapAudit.Check(game,fault=="map");
                if(failure!=null) return failure;
            }
            if(!injected && fault=="credit" && banks[0].deliveries>0)
            {
                injected=true;
                game.ExtraCredit();
            }
            game.AuditEconomy(this);
            if(game.Tick%Duel.Rate==0)
                foreach(int id in carriers.Keys.ToArray())
                    if(carriers[id].seen<game.Tick) carriers.Remove(id);
            return failure;
        }
        internal IEnumerable<object> CarrierLeads=>leads;
        internal object Report(int tick)=>new {tick,map,banks,leadCount=total,leads,
            omitted=total-leads.Count,problem=failure};
    }

    public sealed partial class Duel
    {
        internal void ExtraCredit()=>study[0].Delivered++;

        internal void AuditEconomy(MatchAudit audit)
        {
            for(int seat=0;seat<RidgeMap.Players;seat++)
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
                audit.Carrier(Tick,u.Id,u.Seat,Round(u.X),Round(u.Y),u.LoadNode,u.Receiver,u.Cargo,held,
                    u.RouteHeld?"route":u.Receiver<0?"no receiver":held?"cold shop":null,
                    Math.Max(Config.GatherTicks,4*Config.ThinkTicks));
            }
        }
    }
}
