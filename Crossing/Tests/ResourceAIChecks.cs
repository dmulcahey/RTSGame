#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Keep the original immutable controller cut while another cut is
        // prepared and the human report changes. Do not plan on a host map.
        internal DuelView HeldResourceCut(int seat,bool patrol=false)
        {
            var selection=new ControllerSelection();
            var held=ControllerView(seat,selection:selection).Retain();
            selection.End();
            var legal=View(seat);
            if(held.Patrol!=patrol || !SameController(held,legal) ||
                !held.Rules.Layout.SameDeposits(legal.Layout))
                throw new Exception("Economic controller received a different cut from its seat.");
            return held.Rules;
        }

        internal static (int X,int Y)? ChartTarget(DuelView view,int node) =>
            RidgeOpponent.ChartTarget(view,node);

        private sealed partial class RidgeOpponent
        {
            internal static (int X,int Y)? ChartTarget(DuelView view,int node)
            {
                if(!view.Layout.WetNode(node)) return SurveyGoal(view,node,out var p) ? p : null;
                foreach(var bar in WaterGoals(view)) if(bar.Id==node) return (bar.X,bar.Y);
                return null;
            }
        }
    }

    public static partial class DuelChecks
    {
        // A single first planning cut, a real patrol cut and two staged
        // observers. Hidden input changes must affect neither accepted nor
        // refused orders, public search goals or serialized opponent memory.
        internal static void ResourceAIKnowledge()
        {
            const int seat=0;
            var config=CapacityRules(("reactionTicks",15));
            var survey=RidgeMap.Reference;
            var host=survey.WithPrivateDeposits();
            Duel Open(RidgeMap map)
            {
                var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,config,survey:map);
                CommitRoster(game);
                return game;
            }
            var left=Open(host);
            var first=left.HeldResourceCut(seat);
            var ids=Enumerable.Range(0,host.SiteTotal);
            // Different draws can each be legal while a transplanted row
            // collides with a retained neighbour. Move one hidden frontage
            // at a time and revalidate the whole host after each change.
            var rows=ids.Select(i=>(Id:i,host.Site(i).X,host.Site(i).Y)).ToArray();
            var yields=ids.Select(host.DepositYield).ToArray();
            (int Id,RidgeMap Map) MoveHidden(bool water)
            {
                foreach(int id in ids)
                {
                    var p=host.Site(id);
                    if(first.KnownSeam(id) || !first.TryProspect(id,out _) || !Duel.ChartTarget(first,id).HasValue) continue;
                    if(water ? !host.WetNode(id) || !RidgeFleet.Navigable(first.Layout,p.X,p.Y,seat)
                        : host.CoastNode(id) || IsRare(p.Type)) continue;
                    // Try a one-lane change first, then the nearest distinct
                    // millimetre on a tight shelf. Keep other rows unchanged.
                    foreach(int gap in new[]{Clearance,1})
                    foreach(int dx in new[]{-gap,0,gap})
                    foreach(int dy in new[]{-gap,0,gap})
                    {
                        if(dx==0 && dy==0) continue;
                        rows[id]=(id,p.X+dx,p.Y+dy);
                        try { return (id,survey.WithDeposits(rows,true,yields)); }
                        catch(ArgumentException e) when(e.ParamName=="rows") { rows[id]=(id,p.X,p.Y); }
                    }
                }
                throw new InvalidOperationException($"Missing jointly valid hidden {(water ? "shoal" : "inland")} contrast.");
            }
            var (dry,_)=MoveHidden(false);
            var (wet,twin)=MoveHidden(true);
            Require(ids.All(i=>(host.Site(i)!=twin.Site(i))==(i==dry || i==wet)) &&
                ids.All(i=>host.DepositYield(i)==twin.DepositYield(i)),"Hidden twin changed unintended inputs");
            var right=Open(twin);
            right.HarvestRemainder(dry,1);
            right.HarvestRemainder(wet,1);
            var second=right.HeldResourceCut(seat);
            Require(SeatPacket(left.View(seat)).SequenceEqual(SeatPacket(right.View(seat))),
                "Different hidden deposits changed a public observation");
            void Concealed(DuelView report)
            {
                Require(!report.Layout.HasPrivateDeposits,"Host yield table escaped into AI");
                foreach(int id in new[]{dry,wet})
                {
                    var target=Duel.ChartTarget(report,id);
                    Require(!report.KnownSeam(id) && !report.Observed(id) && report.SurveyTick(id)<0 &&
                        report.Remaining[id]<0 && !report.Layout.TrySite(id,out _) &&
                        report.TryProspect(id,out var area) && target.HasValue &&
                        report.ProspectArea(target.Value.X,target.Value.Y)==area &&
                        target==Duel.ChartTarget(second,id),"AI used a hidden location, yield or stock");
                }
            }
            Concealed(first);
            Concealed(second);
            MatchInputs Think(Duel d,MatchRecording recording)
            {
                d.ThinkSelectedControllers(new[]{seat});
                var match=recording.Capture();
                var orders=match.Inputs.Where(i=>i.Origin==InputOrigin.Controller).ToArray();
                Require(orders.Any(i=>i.Accepted) &&
                    !orders.Any(i=>i.Order.Action is Maneuver.Gather or Maneuver.RallyNode &&
                        (i.Order.X==dry || i.Order.X==wet)),"Missing decisions or a hidden harvest attempt");
                return match.Inputs;
            }
            using var west=Scenario.Record(left,watch:true);
            using var changed=Scenario.Record(right,watch:true);
            var a=Think(left,west);
            var b=Think(right,changed);
            Require(a.Length==b.Length && a.Zip(b,(x,y)=>SameReceipt(x,y)).All(x=>x) &&
                left.OpponentBytes(seat).SequenceEqual(right.OpponentBytes(seat)),
                "Hidden coordinates or stock changed orders, receipts or controller memory");

            int worker=Own(left,seat,Hull.Worker).Id;
            Require(!left.Apply(seat,new Directive(Maneuver.Gather,worker,dry)),
                "Accepted undiscovered inland ore");
            // Stage a receiver at a physically valid berth from the same
            // public chart. No deployment identity constrains the search.
            var hand=first.Units.Single(c=>c.Id==worker);
            var pier=DockCandidates(first,hand).First(p=>
            {
                var far=p.At(35000);
                return first.Layout.Coast.Clear(p.Exit.X,p.Exit.Y,far.X,far.Y);
            });
            left.StageEstuaryDock(seat,pier);
            var bar=host.Site(wet);
            int ship=left.StageEstuary(seat,Hull.Skimmer,(bar.X,bar.Y));
            left.SetObserverFixture(worker,host.PickupAt(dry,SlotCount/2));
            var found=left.HeldResourceCut(seat);
            foreach(int id in new[]{dry,wet})
            {
                var p=host.Site(id);
                Require(found.KnownSeam(id) && found.Observed(id) && found.Remaining[id]>1 &&
                    found.SurveyTick(id)==left.Tick && Duel.ChartTarget(found,id)==(p.X,p.Y),
                    $"AI failed to act on a real survey of {id}");
            }
            bool gathered=false;
            Duel.PlanHarbour(found,false,(s,order)=>
            {
                bool accepted=left.Apply(s,order);
                if(accepted && order.Action==Maneuver.Gather && order.Unit==ship && order.X==wet)
                    gathered=true;
                return accepted;
            });
            Require(gathered && Actor(left,seat,ship).NodeId==wet,"Measured shoal never received a fleet order");
            Order(left,seat,Maneuver.Gather,worker,dry);
            Advance(left,config.ReactionTicks);
            var patrol=left.HeldResourceCut(seat,patrol:true);
            var legal=left.View(seat);
            Require(!patrol.Layout.HasPrivateDeposits && patrol.Remaining.Length==0 &&
                patrol.Layout.TrySite(dry,out var obstacle) && obstacle==host.Site(dry) &&
                ids.Any(i=>!legal.KnownSeam(i)) &&
                ids.All(i=>patrol.Layout.TrySite(i,out _)==legal.KnownSeam(i)),
                "Patrol lost a known obstruction or acquired a private deposit");
            Concealed(first);
            Require(found.Observed(wet) && found.SurveyTick(wet)==found.Tick &&
                found.Layout.TrySite(wet,out var held) && held==bar,"A held survey changed on the next cut");
            Console.WriteLine($"PASS AI hidden inland and shoal twins, {a.Length} matching inputs, surveyed fleet pickup and retained patrol isolation");
        }
    }
}
