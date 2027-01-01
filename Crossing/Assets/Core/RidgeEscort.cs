#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        partial void TraceEscort(Unit guard, Unit worker, string reason);

        // Escort is a private assignment layered on normal movement. It
        // neither owns the protected unit's orders nor assigns enemy targets.
        private static bool Escortable(Unit? target, int seat) =>
            target != null && target.Seat == seat && target.Health > 0 &&
            target.Kind != Hull.Patrol && RidgeStats.Mobile(target.Kind) && !RidgeStats.Marine(target.Kind);

        private bool EscortOrder(Unit guard, int id)
        {
            if (guard.Kind != Hull.Patrol || guard.Health <= 0 || id <= 0 ||
                !Escortable(Find(id), guard.Seat)) return false;
            if (guard.EscortId == id) return true;
            RidgeStop(guard);
            ReleaseTask(guard);
            guard.EscortId = id;
            guard.Duty = Duty.Off;
            guard.Standby = Standby.Ready;
            guard.CheckAt = Tick;
            return true;
        }

        // ReleaseTask runs AFTER a successfully plotted replacement March.
        // Do not clear that path or the player's independent fire policy.
        private static void LeaveEscort(Unit guard)
        {
            if (guard.Kind != Hull.Patrol) return;
            guard.EscortId = 0;
            guard.Standby = Standby.Ready;
            guard.CheckAt = 0;
        }

        private static void EscortHold(Unit guard, Standby reason)
        {
            RidgeStop(guard);
            guard.State = Work.Idle;
            guard.Standby = reason;
            if (reason == Standby.EscortEnded) guard.EscortId = 0;
        }

        // A donor can leave the roster in the order phase, before a tick.
        private void EscortLost(int id)
        {
            var cursor=units.GetEnumerator();
            while(NextEscort(ref cursor))
            {
                var guard=cursor.Current;
                if(guard.EscortId==id) EscortHold(guard,Standby.EscortEnded);
            }
        }

        private bool NextEscort(ref ActorRoster.Enumerator cursor)
        {
#if CROSSING_CHECKS
            if(dueWork.Scan) return cursor.MoveNext();
#endif
            return cursor.MoveNextEscort();
        }

        private void EscortStep()
        {
            var cursor=units.GetEnumerator();
            while(NextEscort(ref cursor))
            {
                var guard=cursor.Current;
                if (guard.EscortId == 0 || guard.Health <= 0) continue;
                var target = Find(guard.EscortId);
                if (!Escortable(target, guard.Seat))
                {
                    EscortHold(guard, Standby.EscortEnded);
                    continue;
                }
                FollowEscort(guard, target!);
            }
        }

        private static int EscortInterval => Math.Max(1, Rate / 5);

        private long EscortReach(Unit guard,Unit worker) =>
            Config.EscortGap + (guard.Speed + worker.Speed) * EscortInterval / Rate;

        // Reacquisition may span both units' motion. A travelling screen
        // only reserves one carrier update of slack. Once separated beyond
        // that, allow each writer to close the gap without widening it.
        private bool KeepsEscortSpacing(Unit guard,Unit worker,double gx,double gy,double wx,double wy)
            => KeepsEscortSpacing(worker,guard.X,guard.Y,worker.X,worker.Y,gx,gy,wx,wy);

        private bool KeepsEscortSpacing(Unit worker,double oldGX,double oldGY,double oldWX,double oldWY,
            double gx,double gy,double wx,double wy)
        {
            long reserve=Config.EscortGap+(long)worker.Speed*EscortInterval/Rate;
            double dx=oldGX-oldWX,dy=oldGY-oldWY;
            double max=Math.Max(reserve*reserve,dx*dx+dy*dy);
            dx=gx-wx;dy=gy-wy;
            return dx*dx+dy*dy<=max;
        }

        // A delegated haul can wait for its close escort, including a loaded
        // worker sent along a March leg with the escort still assigned.
        // A closed river crossing can force the same blind bends as a
        // frontier climb. Apply the rendezvous rule on either map.
        private static bool ConvoyLeg(Unit u) => u.Kind == Hull.Worker &&
            u.Duty == Duty.Off && u.Path?.Count > 0 && !u.RouteHeld &&
            (u.State is Work.Gather or Work.Return or Work.Commission || u.State == Work.Move && u.Cargo > 0);

        private static (int X,int Y) EscortStride(Unit worker)
        {
            var step=new Stride(worker.X,worker.Y,worker.Path!.Peek(),worker.Speed);
            return (Round(step.X),Round(step.Y));
        }

        // A single short waypoint can hide the next blind bend from the
        // escort. Preview the route in travel order, consuming each turn
        // once. The travel writer still checks the actual displacement.
        private static int EscortPreview(Unit worker,Span<(double X,double Y)> strides,out bool bends)
        {
            var turns=worker.Path!.GetEnumerator();
            bool active=turns.MoveNext();
            double x=worker.X,y=worker.Y;
            int count=0;
            bends=false;
            while(active && count<strides.Length)
            {
                var step=new Stride(x,y,turns.Current,worker.Speed);
                strides[count++]=(step.X,step.Y);
                x=step.X; y=step.Y;
                if(step.End)
                {
                    active=turns.MoveNext();
                    bends|=active && count<strides.Length;
                }
            }
            return count;
        }

        // A carrier can step onto the side of a raised deck while the
        // following guard is still below it. Once the channel deepens the
        // same turn can leave the guard with no screened way up. Give both
        // hulls room to reach the near lane before resuming the same order.
        private bool HoldForEscortEntrance(Unit guard,Unit worker,RidgeMap known,(int X,int Y) step,bool alternate)
        {
            int x=worker.MapX,y=worker.MapY;
            foreach(ref readonly var deck in known.TidalSpans)
            {
                if(!deck.Contains(step.X,step.Y)) continue;
                bool aboard=deck.Contains(x,y);
                int gx=guard.MapX,gy=guard.MapY;
                if(deck.Contains(gx,gy) || !aboard && known.TidalSupport(x,y,out _)) return false;
                double along=deck.Along(x,y);
                if(along<=0 || along>=deck.Length) return false;
                int wall=Math.Max(known.Scale.Wall(guard.Kind),known.Scale.Wall(worker.Kind));
                int ground=aboard ? known.SupportGrade(gx,gy) : known.Grade(x,y);
                if(deck.Height(step.X,step.Y)-ground<=RidgeTactics.SensorHeight) return false;
                // Reject an alternate side entry before the movement writer
                // cuts a corner. Only the ordinary stride may edit the route.
                if(alternate) return !aboard;
                var first=worker.Path!.Peek();
                int id=known.DeckSection(deck);
                if(id<0 || !known.Open(id) || !deck.Contains(first.X,first.Y)) return false;
                // A route already headed for that landing needs no insertion.
                int toward=along<=deck.Length*.5 ? -1 : 1;
                double end=toward<0 ? 0 : deck.Length;
                double next=deck.Along(first.X,first.Y);
                if(!aboard && TrySharedDeckTurn(guard,worker,deck,id,first,toward,along)) return true;
                if(toward*(next-along)>0 || known.FireLine(gx,gy,first.X,first.Y)) return false;
                return RouteEscortEntrance(guard,worker,deck,id,first,toward,end,wall,aboard);
            }
            return false;
        }

        private bool TrySharedDeckTurn(Unit guard,Unit worker,in RidgeMap.TidalSpan deck,int id,
            (int X,int Y) first,int toward,double along)
        {
            if(toward*(deck.Along(first.X,first.Y)-along)>=Config.EscortGap) return false;
            double at=Math.Clamp(along+toward*3d*Config.EscortGap,0,deck.Length);
            double side=Math.Sign(deck.Across(worker.X,worker.Y))*deck.HalfWidth*.5;
            var turn=(X:Round(deck.X+at*deck.Cos-side*deck.Sin),Y:Round(deck.Y+at*deck.Sin+side*deck.Cos));
            if(turn==first || Assigned(worker,turn.X,turn.Y,guard)) return false;
            var route=new RouteSteps(first,new[]{turn},2);
            bool Approaches(Unit actor)
            {
                var map=PassagePlan(actor,actor.X,actor.Y);
                return map.Open(id) &&
                    RidgeConvoy.Clear(map,actor.Kind,actor.X,actor.Y,turn.X,turn.Y) &&
                    RidgeConvoy.Clear(map,actor.Kind,turn.X,turn.Y,first.X,first.Y) &&
                    SafeTrip(actor,route,actor.MapX,actor.MapY);
            }
            if(!Approaches(worker) || !Approaches(guard)) return false;
            worker.Path!.Push(turn);
            guard.CheckAt=Tick;
            return true;
        }

        private bool RouteEscortEntrance(Unit guard,Unit worker,in RidgeMap.TidalSpan deck,int id,
            (int X,int Y) first,int toward,double end,int wall,bool aboard)
        {
            double inside=Math.Min(Config.EscortGap,deck.Length*.5);
            var landing=(X:Round(deck.X+(end+toward*(wall+2d))*deck.Cos),
                         Y:Round(deck.Y+(end+toward*(wall+2d))*deck.Sin));
            var gate=(X:Round(deck.X+(end-toward*inside)*deck.Cos),
                      Y:Round(deck.Y+(end-toward*inside)*deck.Sin));
            if(landing==first || Assigned(worker,landing.X,landing.Y,guard)) return false;
            var workerMap=PassagePlan(worker,worker.X,worker.Y);
            var guardMap=PassagePlan(guard,guard.X,guard.Y);
            if(!workerMap.Open(id) || !guardMap.Open(id) ||
                !RidgeConvoy.Clear(workerMap,worker.Kind,landing.X,landing.Y,gate.X,gate.Y) ||
                !RidgeConvoy.Clear(guardMap,guard.Kind,landing.X,landing.Y,gate.X,gate.Y) ||
                !RidgeConvoy.Clear(workerMap,worker.Kind,gate.X,gate.Y,first.X,first.Y)) return false;

            var approach=FieldRoute(worker,landing.X,landing.Y,workerMap);
            var escort=FieldRoute(guard,landing.X,landing.Y,guardMap);
            if(approach==null || escort==null || !LocalApproach(worker,approach) || !LocalApproach(guard,escort) ||
                !SafeTrip(worker,approach) || !SafeTrip(guard,escort)) return false;
            // Approach the ramp from outside. Sending the carrier onto
            // this deck first would repeat the same separation at its lip.
            if(!aboard)
            {
                double from=deck.Along(worker.X,worker.Y),across=deck.Across(worker.X,worker.Y);
                foreach(var point in approach)
                {
                    double to=deck.Along(point.X,point.Y),side=deck.Across(point.X,point.Y);
                    double enter=0,leave=1;
                    if(Battlefield.Clip(from,to-from,0,deck.Length,ref enter,ref leave) &&
                        Battlefield.Clip(across,side-across,-deck.HalfWidth,deck.HalfWidth,ref enter,ref leave))
                        return false;
                    from=to;
                    across=side;
                }
            }
            if(!SafeTrip(worker,new RouteSteps(first,new[]{gate},2),landing.X,landing.Y) ||
                !SafeTrip(guard,new RouteSteps(gate,null,1),landing.X,landing.Y)) return false;
            if(gate!=first) worker.Path!.Push(gate);
            var turns=approach.ToArray();
            for(int i=turns.Length-1;i>=0;i--) worker.Path!.Push(turns[i]);
            guard.CheckAt=Tick;
            TraceEscort(guard,worker,"escort reroutes the carrier to a shared deck entrance and requests a guard replan");
            return true;

            // This is a local ramp correction. A route around another
            // obstacle or across another crossing owes its own plan.
            bool LocalApproach(Unit actor,Stack<(int X,int Y)> route) =>
                RidgeStanding.RouteLength(actor.X,actor.Y,route) <=
                Battlefield.Length(landing.X-actor.X,landing.Y-actor.Y)+Config.EscortGap;
        }

        private bool EscortRegroup(Unit worker,(double X,double Y)? displacement=null)
        {
            if (Committed(worker) || !ConvoyLeg(worker)) return false;
            int link=units.Screen(worker.Id);
            while(link!=0)
            {
                var guard=units.TravelActor(ref link);
                if (guard.EscortId != worker.Id || guard.Health <= 0) continue;
                int x = worker.MapX, y = worker.MapY,sight=FieldSight(guard);
                long reach = Math.Min(EscortReach(guard,worker),sight);
                double distance = Distance2(guard, x, y);
                if (distance > reach*reach || !RidgeSees(guard, x, y,sight)) continue;
                var stride=displacement.HasValue ? default : new Stride(worker.X,worker.Y,worker.Path!.Peek(),worker.Speed);
                var proposed=displacement??(stride.X,stride.Y);
                var step=(X:Round(proposed.X),Y:Round(proposed.Y));
                bool waiting = guard.Standby is not (Standby.Ready or Standby.Stalled);
                double nextDistance=Distance2(guard,step.X,step.Y);
                // Yield one stride to a lead screen turning out of the
                // aisle. Use the same rounding allowance as movement.
                if (nextDistance<distance && guard.Path?.Count > 0)
                {
                    long separation = Gap(guard, worker) + 2;
                    if (nextDistance < separation * separation) return true;
                }
                // The configured gap sets the preferred guard position.
                // A screened turn can briefly use the existing movement
                // allowance, including when the guard has just stopped.
                var known=TravelFor(guard.Seat);
                if(!Committed(guard) && HoldForEscortEntrance(guard,worker,known,step,displacement.HasValue))
                    return true;
                if (nextDistance <= reach*reach && known.FireLine(guard.MapX,guard.MapY,step.X,step.Y))
                {
                    if(KeepsEscortSpacing(guard,worker,guard.X,guard.Y,proposed.X,proposed.Y)) continue;
                    TraceEscort(guard,worker,"carrier would widen the close escort");
                    if(!waiting && !(guard.Path?.Count>0)) guard.CheckAt=Tick;
                    return true;
                }
                // A guard can still screen from its actual position while
                // unsafe or unable to move. Its route status cannot release
                // a carrier into a blind stride.
                // The screen hold precedes RidgeMove. Give an invalid known
                // carrier leg the normal route retry while the pair stays
                // covered, even though no movement was attempted.
                if(!displacement.HasValue && worker.Speed>0 && worker.Retry<=Tick &&
                    !RidgeConvoy.Clear(PassagePlan(worker,worker.X,worker.Y),worker.Kind,
                        worker.X,worker.Y,proposed.X,proposed.Y) && Detour(worker))
                {
                    guard.CheckAt=Tick;
                    TraceEscort(guard,worker,"carrier replans an obstructed leg under the screen");
                    return true;
                }
                TraceEscort(guard,worker,guard.Stalled>0 ? "carrier holds behind a blocked screen" :
                    "carrier holds before a blind stride");
                if (!waiting && !(guard.Path?.Count > 0)) guard.CheckAt = Tick;
                return true;
            }
            return false;
        }

        // Traffic and ground fallback can choose an endpoint different
        // from the planned stride. Check the endpoint that the movement
        // writer is actually about to commit, against the other live pose.
        private bool EscortAllowsDisplacement(Unit actor,double x,double y,bool alternate)
        {
            if(actor.Kind==Hull.Worker) return !alternate || !EscortRegroup(actor,(x,y));
            if(actor.Kind!=Hull.Patrol || actor.EscortId==0 || Committed(actor)) return true;
            if(Find(actor.EscortId) is not {} worker || !Escortable(worker,actor.Seat) ||
                !ConvoyLeg(worker) || Committed(worker)) return true;
            int wx=worker.MapX,wy=worker.MapY,sight=FieldSight(actor);
            long reach=Math.Min(EscortReach(actor,worker),sight),reach2=reach*reach;
            if(Distance2(actor,wx,wy)>reach2 || !RidgeSees(actor,wx,wy,sight)) return true;
            // If the carrier already moved, this is its new position.
            // If it has yet to move, its stride will see the new guard pose.
            double dx=x-wx,dy=y-wy;
            if(dx*dx+dy*dy<=reach2 && TravelFor(actor.Seat).FireLine(Round(x),Round(y),wx,wy))
            {
                if(KeepsEscortSpacing(actor,worker,x,y,worker.X,worker.Y)) return true;
                TraceEscort(actor,worker,"guard would widen the close escort");
                actor.CheckAt=Tick;
                return false;
            }
            TraceEscort(actor,worker,"guard displacement would leave the current screen");
            actor.CheckAt=Tick;
            return false;
        }

        // When a straight point would run into the bank, look the same
        // distance along the carrier's next actual bend. Never send a guard
        // back through the carrier just to reach the other shoulder.
        private static bool BendPoint(Unit worker, int gap, out int px, out int py)
        {
            px = py = 0;
            double remaining = gap, x = worker.X, y = worker.Y;
            foreach (var corner in worker.Path!)
            {
                double dx = corner.X - x, dy = corner.Y - y;
                double length = Math.Sqrt(dx*dx + dy*dy);
                if (length >= remaining)
                {
                    if (remaining == gap) return false;
                    px = Round(x + dx*remaining/length);
                    py = Round(y + dy*remaining/length);
                    return true;
                }
                remaining -= length;
                x = corner.X;
                y = corner.Y;
            }
            return false;
        }

        // A near shoulder can require a long walk around an outcrop.
        // Check the actual turns while already screening a close worker.
        // A separated guard still needs its ordinary approach route.
        private static bool LeavesScreen(RouteSteps route, int x, int y, int px, int py, long reach2)
        {
            foreach (var turn in route)
                if (turn != (px,py) && RidgeSpan(x,y,turn.X,turn.Y) > reach2) return true;
            return false;
        }

        private bool ClearsWaitingCarrier(Unit guard,Unit worker,RouteSteps route)
        {
            int clearance=Gap(guard,worker)+2;
            double x=guard.X,y=guard.Y;
            foreach(var point in route)
            {
                if(RidgeFleet.Obstructs(worker.X,worker.Y,x,y,point.X,point.Y,clearance)) return false;
                x=point.X;
                y=point.Y;
            }
            return true;
        }

        // A shoulder that sees the next carrier stride is useful only if
        // this assigned guard route keeps screening the carrier on the way.
        private bool ScreenedWaitingApproach(Unit guard,Unit worker,RidgeMap map,RouteSteps route,long reach2,
            bool stationary=false)
        {
            if(guard.Speed<=0 || !ClearsWaitingCarrier(guard,worker,route)) return false;
            double x=guard.X,y=guard.Y;
            foreach(var turn in route)
            {
                Stride step;
                do
                {
                    step=new Stride(x,y,turn,guard.Speed);
                    if(stationary)
                    {
                        double dx=step.X-worker.X,dy=step.Y-worker.Y;
                        if(dx*dx+dy*dy>reach2 || !map.FireLine(Round(step.X),Round(step.Y),worker.MapX,worker.MapY)) return false;
                    }
                    else if(!EscortMoveKeepsScreen(guard,worker,map,step.X,step.Y,reach2)) return false;
                    x=step.X;
                    y=step.Y;
                } while(!step.End);
            }
            return true;
        }

        // The corner planner drops traffic squares containing its start so
        // a hull can leave them. A close escort still needs the exact body
        // sweep before choosing a shoulder through that square.
        private bool ClearsEscortTraffic(Unit guard,Unit worker,RouteSteps route)
        {
            var grid=PositionCandidates();
            Span<uint> rows=grid==null ? default : grid.Selection();
            grid?.Detours(rows,this,guard,TrafficX,TrafficY);
            var scan=new CandidateRows(rows,units.Count,grid==null ? default : grid.OtherMedium(false));
            for(int i=scan.Next();i>=0 && i<units.Count;i=scan.Next())
            {
                var body=units[i];
                if(body==guard || body==worker || body.Health<=0 || body.Speed<=0 ||
                    RidgeStats.Marine(body.Kind) || !HoldsPosition(guard,body)) continue;
                int gap=Gap(guard,body);
                if(Math.Abs(body.X-guard.X)>TrafficX+gap || Math.Abs(body.Y-guard.Y)>TrafficY+gap ||
                    body.Seat!=guard.Seat && !RidgeVisible(guard.Seat,body)) continue;
                RidgeSite? strip=null;
                double x=guard.X,y=guard.Y;
                foreach(var point in route)
                {
                    if(RidgeFleet.Obstructs(body.X,body.Y,x,y,point.X,point.Y,gap) ||
                        RidgeFleet.Obstructs(body.MapX,body.MapY,Round(x),Round(y),point.X,point.Y,gap))
                    {
                        if(!RidgeConvoy.Large(body.Kind)) return false;
                        strip??=RidgeConvoy.SweepBody(body.Kind,body.X,body.Y,body.X,body.Y,TravelHeading(body),Scale);
                        int wall=Scale.Wall(guard.Kind);
                        if(strip.Value.IntersectsPath(x,y,point.X,point.Y,wall,wall,false)) return false;
                    }
                    x=point.X;
                    y=point.Y;
                }
            }
            return true;
        }

        private Stack<(int X,int Y)>? GuardApproach(Unit guard,Unit worker,int x,int y,RidgeMap map,bool workerWaits,bool screened)
        {
            var route=FieldRoute(guard,x,y,map);
            if(route==null || !screened) return route;
            bool clear=!workerWaits || ClearsWaitingCarrier(guard,worker,route);
            bool trafficClear=ClearsEscortTraffic(guard,worker,route);
            if(clear && trafficClear && (!workerWaits || guard.Stalled==0)) return route;

            using var traffic=new DetourScratch(this);
            Parked(guard,guard.X,guard.Y,PositionCandidates(),traffic.Boxes,keepDestination:false);
            if(!clear)
            {
                int r=Gap(guard,worker)+2,wx=worker.MapX,wy=worker.MapY;
                // The planned square is conservative. A route starting
                // inside it must use a different, physically clear slot.
                if(Math.Abs(guard.X-wx)<=r && Math.Abs(guard.Y-wy)<=r) return null;
                traffic.Boxes.Add((wx-r,wy-r,wx+r,wy+r));
            }
            if(traffic.Boxes.Count==0) return clear && trafficClear ? route : null;
            var alternate=RidgeConvoy.Plan(this,map,guard.Kind,guard.X,guard.Y,x,y,traffic.Boxes);
            return alternate!=null && (!workerWaits || ClearsWaitingCarrier(guard,worker,alternate)) &&
                ClearsEscortTraffic(guard,worker,alternate) ? alternate : null;
        }

        private bool ClearEscortLanding(Unit guard,Unit worker,RidgeMap map,int sight)
        {
            if(!Stationary(worker)) return false;
            int wall=map.Scale.Wall(guard.Kind),workerWall=map.Scale.Wall(worker.Kind);
            long leash=Math.Min(Config.EscortGap,sight),reach2=leash*leash;
            foreach(var deck in map.TidalSpans)
            {
                if(!deck.Contains(guard.X,guard.Y,wall,wall) ||
                    deck.Contains(worker.X,worker.Y,workerWall,workerWall)) continue;
                int id=map.DeckSection(deck);
                if(id>=0 && !map.Open(id)) continue;
                double along=deck.Along(worker.X,worker.Y);
                if(along>=0 && along<=deck.Length) continue;
                double footprint=(Math.Abs(deck.Cos)+Math.Abs(deck.Sin))*wall;
                double over=along>deck.Length ? deck.Length+footprint+2 : -footprint-2;
                double edge=Math.Max(0,deck.HalfWidth-footprint);
                double lane=Math.Clamp(deck.Across(guard.X,guard.Y),-edge,edge);
                using var traffic=new DetourScratch(this);
                var boxes=traffic.Boxes;
                Parked(guard,guard.X,guard.Y,PositionCandidates(),boxes,keepDestination:false);
                return Try(lane) || edge>0 && (lane!=-edge && Try(-edge) || lane!=edge && Try(edge));

                bool Try(double across)
                {
                    int x=Round(deck.X+over*deck.Cos-across*deck.Sin),y=Round(deck.Y+over*deck.Sin+across*deck.Cos);
                    if(deck.Contains(x,y,wall,wall) || map.TidalSupport(x,y,out _) ||
                        RidgeSpan(worker.MapX,worker.MapY,x,y)>reach2 || Assigned(guard,x,y) ||
                        !RidgeConvoy.Fits(map,guard.Kind,x,y)) return false;
                    var route=RidgeConvoy.Plan(this,map,guard.Kind,guard.X,guard.Y,x,y,boxes);
                    if(route==null || !ScreenedWaitingApproach(guard,worker,map,route,reach2,stationary:true) ||
                        !SafeTrip(guard,route)) return false;
                    guard.SetPath(route);
                    guard.TargetX=x;
                    guard.TargetY=y;
                    guard.State=Work.Move;
                    guard.Standby=Standby.Ready;
                    TraceEscort(guard,worker,"escort clears the occupied bridge approach");
                    return true;
                }
            }
            return false;
        }

        private bool EscortMoveKeepsScreen(Unit guard,Unit worker,RidgeMap map,double gx,double gy,long reach2)
        {
            var next=new Stride(worker.X,worker.Y,worker.Path!.Peek(),worker.Speed);
            int nx=Round(next.X),ny=Round(next.Y);
            bool carrierCanMove=KeepsEscortSpacing(guard,worker,guard.X,guard.Y,next.X,next.Y) &&
                Screens(guard.X,guard.Y,nx,ny);
            // If today's guard cannot screen the next carrier stride, the
            // carrier waits. Otherwise either actor can move first. Use the
            // same continuous range and rounded ray as EscortRegroup.
            return KeepsEscortSpacing(guard,worker,gx,gy,worker.X,worker.Y) && Screens(gx,gy,worker.MapX,worker.MapY) &&
                (!carrierCanMove || Screens(gx,gy,nx,ny));

            bool Screens(double sx,double sy,int x,int y)
            {
                double dx=sx-x,dy=sy-y;
                return dx*dx+dy*dy<=reach2 && map.FireLine(Round(sx),Round(sy),x,y);
            }
        }

        // A carrier can wait while the guard takes a screened approach to
        // its next shoulder. Moving the guard there can take several
        // strides before the first new ray clears a relief edge.
        private bool TryNearEscort(Unit guard,Unit worker,RidgeMap map,int sight,
            ReadOnlySpan<(double X,double Y)> carrier,
            out (int X,int Y)? setup)
        {
            setup=null;
            if(guard.Speed<=0) return false;
            int interval=EscortInterval;
            var turn=worker.Path!.Peek();
            long reach=Math.Min(EscortReach(guard,worker),sight);
            long reach2=reach*reach;
            int separation=Gap(guard,worker)+2;
            int wx=worker.MapX,wy=worker.MapY;
            int gx=guard.MapX,gy=guard.MapY;

            int Covered(double x,double y,ReadOnlySpan<(double X,double Y)> strides)
            {
                double beforeX=worker.X,beforeY=worker.Y;
                int sx=Round(x),sy=Round(y),covered=0;
                foreach(var next in strides)
                {
                    int nx=Round(next.X),ny=Round(next.Y);
                    double dx=x-nx,dy=y-ny;
                    // Once the guard reaches this shoulder, each carrier
                    // stride starts from the new pair, with its own gap.
                    if(dx*dx+dy*dy>reach2 || !map.FireLine(sx,sy,nx,ny) ||
                        !KeepsEscortSpacing(worker,x,y,beforeX,beforeY,x,y,next.X,next.Y) ||
                        RidgeFleet.Obstructs(x,y,beforeX,beforeY,next.X,next.Y,separation)) break;
                    beforeX=next.X;
                    beforeY=next.Y;
                    covered++;
                }
                return covered;
            }

            int best=Covered(guard.X,guard.Y,carrier);
            if(best==carrier.Length) return false;
            (int X,int Y)? goal=null;
            double tx=turn.X-worker.X,ty=turn.Y-worker.Y;
            double heading=Math.Atan2(ty,tx),hx=Math.Cos(heading),hy=Math.Sin(heading);
            int side=(guard.X-worker.X)*hy-(guard.Y-worker.Y)*hx>0 ? -1 : 1;
            double across=Math.Max(separation,Config.EscortGap-(double)worker.Speed*interval/Rate);
            double lead=Math.Min(Math.Sqrt(tx*tx+ty*ty),separation);
            int shoulderX=Round(worker.X+lead*hx-side*across*hy);
            int shoulderY=Round(worker.Y+lead*hy+side*across*hx);
            long currentGap=RidgeSpan(gx,gy,wx,wy);
            bool tighten=currentGap>(long)Config.EscortGap*Config.EscortGap;
            long setupDistance=tighten ? currentGap : RidgeSpan(gx,gy,shoulderX,shoulderY);
            double stride=(double)guard.Speed/Rate;
            double bearing=Math.Atan2(guard.Y-worker.Y,guard.X-worker.X);
            const int directions=32;
            for(int distance=1;distance<=interval && best<carrier.Length;distance++)
            for(int direction=0;direction<directions && best<carrier.Length;direction++)
            {
                int slot=direction%2==0 ? direction/2 : -(direction+1)/2;
                double angle=bearing+slot*(2*Math.PI/directions);
                int x=Round(guard.X+distance*stride*Math.Cos(angle));
                int y=Round(guard.Y+distance*stride*Math.Sin(angle));
                if((x,y)==(gx,gy) || RidgeSpan(wx,wy,x,y)>reach2) continue;
                int covered=Covered(x,y,carrier);
                long setupGap=tighten ? RidgeSpan(x,y,wx,wy) : RidgeSpan(x,y,shoulderX,shoulderY);
                // Prefer a newly open stride. If no immediate advance is
                // possible, move toward the turn's shoulder and retry from
                // there. A still-blind candidate must not take up the exit.
                if(covered<best || covered==best && (best>0 || setupGap>=setupDistance ||
                    RidgeFleet.Obstructs(x,y,wx,wy,carrier[0].X,carrier[0].Y,separation))) continue;
                var approach=new RouteSteps((x,y),null,1);
                if(!map.FireLine(x,y,wx,wy) || Assigned(guard,x,y) ||
                    RidgeFleet.Obstructs(worker.X,worker.Y,guard.X,guard.Y,x,y,separation) ||
                    !RidgeConvoy.Clear(map,guard.Kind,guard.X,guard.Y,x,y) ||
                    !ClearsEscortTraffic(guard,worker,approach) || !SafeTrip(guard,approach,gx,gy)) continue;

                // Check each actual position on the approach. If the worker
                // can already take its first stride, either travel order
                // must preserve the open firing line.
                double dx=x-guard.X,dy=y-guard.Y;
                double length=Math.Sqrt(dx*dx+dy*dy);
                bool screened=true;
                for(double along=stride;along<length;along+=stride)
                {
                    double sx=guard.X+dx*along/length,sy=guard.Y+dy*along/length;
                    if(EscortMoveKeepsScreen(guard,worker,map,sx,sy,reach2)) continue;
                    screened=false;
                    break;
                }
                if(!screened || !EscortMoveKeepsScreen(guard,worker,map,x,y,reach2)) continue;
                best=covered;
                setupDistance=setupGap;
                goal=(x,y);
            }
            if(goal is not {} point) return false;
            if(best==0)
            {
                setup=point;
                return false;
            }
            EscortStepTo(guard,point);
            TraceEscort(guard,worker,"near escort opens the carrier's approach");
            return true;
        }

        private static void EscortStepTo(Unit guard,(int X,int Y) point)
        {
            guard.SetPreparedPath(stackalloc (int,int)[1] { point });
            guard.TargetX=point.X;
            guard.TargetY=point.Y;
            guard.State=Work.Move;
            guard.Standby=Standby.Ready;
        }

        // A route around a physical corner can still reach a blind lip. A
        // guard-only search cannot open every such approach. Try moving the
        // pair along a screened local bypass toward the carrier's next turn.
        private bool TryEscortDetour(Unit guard,Unit worker,RidgeMap map,int sight,int interval,
            (int X,int Y)? guardSetup)
        {
            if(guard.Speed<=0 || worker.Speed<=0) return false;
            var route=worker.Path!;
            var carrierMap=PassagePlan(worker.Seat,worker.X,worker.Y);
            var first=route.Peek();
            int gx=guard.MapX,gy=guard.MapY,wx=worker.MapX,wy=worker.MapY;
            long reach=Math.Min(EscortReach(guard,worker),sight),reach2=reach*reach;
            int gap=Gap(guard,worker)+2;
            double guardHeading=Math.Atan2(worker.Y-guard.Y,worker.X-guard.X);
            double spacing=Math.Sqrt(RidgeSpan(gx,gy,wx,wy));
            // Inside a blind bend, reserve one update of relative motion
            // around the actual hull clearance. The ordinary formation gap
            // remains the preferred spacing once the pair can advance.
            double turnGap=Math.Min(Config.EscortGap,gap+((double)worker.Speed+guard.Speed)*interval/Rate);
            bool mayRegroup=spacing>Math.Max(gap,turnGap);
            double closing=Math.Min(guard.Speed,worker.Speed)/(4.0*Rate);
            double regroupReach=Math.Max(gap,spacing-closing);
            double regroupReach2=regroupReach*regroupReach;
            const int directions=32;

            // Short turns inserted by a regroup are a way back to the
            // route, rather than a new intended direction. Look past local
            // corners only when the replacement can rejoin the retained leg.
            int trim=0;
            var start=(X:wx,Y:wy);
            var anchor=first;
            var turns=route.GetEnumerator();
            turns.MoveNext();
            while(RidgeSpan(wx,wy,anchor.X,anchor.Y)<=reach2 && turns.MoveNext())
            {
                start=anchor;
                anchor=turns.Current;
                trim++;
            }
            if(trim>0 && TryApproach(anchor,start,trim,advance:true) || TryApproach(first,(wx,wy),0,advance:true))
                return true;
            if(!mayRegroup) return false;

            // The same gap can be closed by the guard approaching or by
            // the carrier undoing its last steps. Use an already proved
            // guard approach before backing the carrier out of its turn.
            if(guardSetup is {} approach && RidgeSpan(approach.X,approach.Y,wx,wy)<=regroupReach2)
            {
                EscortStepTo(guard,approach);
                TraceEscort(guard,worker,"escort closes the gap without reversing the carrier");
                return true;
            }
            return trim>0 && TryApproach(anchor,start,trim,advance:false) || TryApproach(first,(wx,wy),0,advance:false);

            bool TryApproach((int X,int Y) corner,(int X,int Y) legStart,int replace,bool advance)
            {
                double heading=Math.Atan2(corner.Y-worker.Y,corner.X-worker.X);
                long remaining=RidgeSpan(wx,wy,corner.X,corner.Y);
                Span<(int X,int Y)> shoulders=stackalloc (int,int)[directions+1];
                ((int X,int Y) Bypass,(int X,int Y)? Join,(int X,int Y) Shoulder,int Replace)? fallback=null;
                double bestGain=double.NegativeInfinity;
                int bestContinuation=0;
                for(int duration=interval;duration>0;duration/=2)
                {
                    ((int X,int Y) Bypass,(int X,int Y)? Join,(int X,int Y) Shoulder,int Replace)? best=null;
                    double bestSpacing=regroupReach2;
                    shoulders[0]=(gx,gy);
                    int count=1;
                    for(int slot=0;slot<directions;slot++)
                    {
                        var point=End(guard,guardHeading,slot,duration);
                        if(point==(gx,gy) || !RidgeConvoy.Clear(map,guard.Kind,guard.X,guard.Y,point.X,point.Y)) continue;
                        shoulders[count++]=point;
                    }
                    for(int slot=0;slot<directions;slot++)
                    {
                        var bypass=End(worker,heading,slot,duration);
                        bool advances=RidgeSpan(bypass.X,bypass.Y,corner.X,corner.Y)<remaining;
                        // At the far edge of the screen it can take a lateral
                        // or backward stride to get both hulls onto the same
                        // shoulder. Such a move must close the pair's gap.
                        if(bypass==(wx,wy) || advances!=advance ||
                            !RidgeConvoy.Clear(carrierMap,worker.Kind,worker.X,worker.Y,bypass.X,bypass.Y)) continue;
                        (int X,int Y)? rejoin=null;
                        int replaceThrough=replace;
                        bool directJoin=(replace==0 || RidgeSpan(bypass.X,bypass.Y,corner.X,corner.Y)<=reach2) &&
                            RidgeConvoy.Clear(carrierMap,worker.Kind,bypass.X,bypass.Y,corner.X,corner.Y);
                        if(!directJoin)
                        {
                            rejoin=JoinLeg(bypass,legStart,corner);
                            if(rejoin==null && replace>0)
                            {
                                // A reachable downstream leg may start behind
                                // the furthest nearby corner. Retain the rest
                                // of that leg and every later original turn.
                                var from=(X:wx,Y:wy);
                                var earlier=route.GetEnumerator();
                                for(int skipped=0;skipped<replace && earlier.MoveNext();skipped++)
                                {
                                    var end=earlier.Current;
                                    if(JoinLeg(bypass,from,end) is {} local)
                                    {
                                        rejoin=local;
                                        replaceThrough=skipped;
                                    }
                                    from=end;
                                }
                            }
                            if(rejoin==null)
                            {
                                TraceEscort(guard,worker,"bypass cannot physically rejoin the original route");
                                continue;
                            }
                        }
                        for(int i=0;i<count;i++)
                        {
                            var shoulder=shoulders[i];
                            long candidateSpacing=RidgeSpan(shoulder.X,shoulder.Y,bypass.X,bypass.Y);
                            if(!advance && candidateSpacing>=bestSpacing) continue;
                            if(!Ray(shoulder.X,shoulder.Y,bypass.X,bypass.Y)) continue;
                            // An open first ray can lead straight back to
                            // an older corner. Measure the route remaining
                            // after a bounded screened continuation.
                            var (continuation,gain,recovers)=ScreenedReconnect(bypass,rejoin,shoulder,replaceThrough,
                                advance ? bestGain : 0);
                            if(advance && (gain<bestGain || gain==bestGain && continuation<=bestContinuation)) continue;
                            if(!advance && (!recovers || gain<=0)) continue;
                            if(!ScreenedApproach(bypass,shoulder,duration))
                            {
                                TraceEscort(guard,worker,"bypass fails ordered movement proof");
                                continue;
                            }
                            if(Assigned(worker,bypass.X,bypass.Y,guard) ||
                                !SafeTrip(worker,new RouteSteps(bypass,null,1),wx,wy))
                            {
                                TraceEscort(guard,worker,"bypass fails legal carrier trip");
                                break;
                            }
                            var guardApproach=new RouteSteps(shoulder,null,1);
                            if(i>0 && (Assigned(guard,shoulder.X,shoulder.Y,worker) ||
                                !ClearsEscortTraffic(guard,worker,guardApproach) || !SafeTrip(guard,guardApproach,gx,gy)))
                            {
                                TraceEscort(guard,worker,"bypass fails legal guard trip");
                                continue;
                            }

                            if(advance)
                            {
                                fallback=(bypass,rejoin,shoulder,replaceThrough);
                                bestGain=gain;
                                bestContinuation=continuation;
                                continue;
                            }
                            best=(bypass,rejoin,shoulder,replaceThrough);
                            bestSpacing=candidateSpacing;
                        }
                    }
                    if(best is {} regroup)
                    {
                        TakeApproach(regroup.Bypass,regroup.Join,regroup.Shoulder,regroup.Replace);
                        TraceEscort(guard,worker,"screened regroup closes the pair's gap");
                        return true;
                    }
                }
                if(fallback is {} partialApproach)
                {
                    TakeApproach(partialApproach.Bypass,partialApproach.Join,partialApproach.Shoulder,partialApproach.Replace);
                    TraceEscort(guard,worker,"screened bypass approaches the carrier turn");
                    if(bestGain>0 && bestContinuation==interval) TraceEscort(guard,worker,"screened reconnect remains open");
                    return true;
                }
                return false;
            }

            (int Steps,double Gain,bool Recovers) ScreenedReconnect((int X,int Y) bypass,(int X,int Y)? reconnect,
                (int X,int Y) shoulder,int replace,double gainFloor)
            {
                var rest=route.GetEnumerator();
                double oldLength=0,ox=worker.X,oy=worker.Y;
                for(int skipped=0;skipped<=replace;skipped++)
                {
                    rest.MoveNext();
                    var turn=rest.Current;
                    oldLength+=Battlefield.Length(turn.X-ox,turn.Y-oy);
                    ox=turn.X; oy=turn.Y;
                }
                var retained=rest.Current;
                var next=reconnect??retained;
                bool joining=next!=retained;
                double x=bypass.X,y=bypass.Y;
                double gain=oldLength-Battlefield.Length(next.X-x,next.Y-y);
                if(joining) gain-=Battlefield.Length(rest.Current.X-next.X,rest.Current.Y-next.Y);
                if(gain+(double)interval*worker.Speed/Rate<gainFloor) return (0,gain,false);
                // A shorter stack can still leave the carrier behind its
                // original position. A retreat needs a screened return past
                // that position toward the retained turn before it can win.
                double before=Battlefield.Length(retained.X-worker.X,retained.Y-worker.Y);
                double stride=(double)worker.Speed/Rate;
                bool recovers=false;
                int covered=0;
                for(;covered<interval;covered++)
                {
                    var step=new Stride(x,y,next,worker.Speed);
                    if(!Ray(shoulder.X,shoulder.Y,Round(step.X),Round(step.Y)) ||
                        !KeepsEscortSpacing(worker,shoulder.X,shoulder.Y,x,y,shoulder.X,shoulder.Y,step.X,step.Y) ||
                        RidgeFleet.Obstructs(shoulder.X,shoulder.Y,x,y,step.X,step.Y,gap) ||
                        !RidgeConvoy.Clear(carrierMap,worker.Kind,x,y,step.X,step.Y)) break;
                    gain+=Battlefield.Length(step.X-x,step.Y-y);
                    x=step.X; y=step.Y;
                    recovers|=step.End && next==retained ||
                        Battlefield.Length(retained.X-x,retained.Y-y)+stride<=before+.001;
                    if(!step.End) continue;
                    if(!joining && !rest.MoveNext()) return (interval,gain,recovers);
                    next=rest.Current;
                    joining=false;
                }
                return (covered,gain,recovers);
            }

            (int X,int Y)? JoinLeg((int X,int Y) bypass,(int X,int Y) from,(int X,int Y) end)
            {
                double dx=(double)end.X-from.X,dy=(double)end.Y-from.Y;
                double length=Math.Sqrt(dx*dx+dy*dy);
                long before=RidgeSpan(bypass.X,bypass.Y,end.X,end.Y);
                // Keep a clean ordinary-cadence connection when present.
                // A bend inside that first sample still deserves stride
                // resolution before the original leg is discarded.
                return TryOffsets(interval) ?? (interval>1 ? TryOffsets(1) : null);

                (int X,int Y)? TryOffsets(int firstTick)
                {
                    for(long ticks=firstTick;ticks*worker.Speed<=reach*Rate;ticks*=2)
                    {
                        double travel=(double)worker.Speed*ticks/Rate;
                        var along=travel>=length ? end :
                            (X:Round(from.X+dx*travel/length),Y:Round(from.Y+dy*travel/length));
                        if(RidgeSpan(wx,wy,along.X,along.Y)<=reach2 &&
                            RidgeSpan(bypass.X,bypass.Y,along.X,along.Y)<=reach2 &&
                            RidgeSpan(along.X,along.Y,end.X,end.Y)<before &&
                            RidgeConvoy.Clear(carrierMap,worker.Kind,bypass.X,bypass.Y,along.X,along.Y) &&
                            RidgeConvoy.Clear(carrierMap,worker.Kind,along.X,along.Y,end.X,end.Y))
                            return along;
                        if(travel>=length) break;
                    }
                    return null;
                }
            }

            void TakeApproach((int X,int Y) bypass,(int X,int Y)? rejoin,(int X,int Y) shoulder,int replace)
            {
                // Retain the original order and its remaining surveyed leg.
                for(int skipped=0;skipped<replace;skipped++) route.Pop();
                if(rejoin is {} join && join!=route.Peek()) route.Push(join);
                route.Push(bypass);
                if(shoulder==(gx,gy)) EscortHold(guard,Standby.Ready);
                else EscortStepTo(guard,shoulder);
            }

            (int X,int Y) End(Unit mover,double bearing,int slot,int ticks)
            {
                int offset=slot%2==0 ? slot/2 : -(slot+1)/2;
                double sector=2*Math.PI/directions;
                double angle=(Math.Round(bearing/sector)+offset)*sector;
                double length=(double)mover.Speed*ticks/Rate;
                return (Round(mover.X+length*Math.Cos(angle)),Round(mover.Y+length*Math.Sin(angle)));
            }

            bool Ray(int x,int y,int tx,int ty) =>
                RidgeSpan(x,y,tx,ty)<=reach2 && map.FireLine(x,y,tx,ty);

            bool ScreenedApproach((int X,int Y) bypass,(int X,int Y) shoulder,int duration)
            {
                var c=new Stride(worker.X,worker.Y,bypass,worker.Speed);
                // On the opening tick a carrier that travels first may
                // have to wait for its guard. Validate the delayed path
                // as well as the one that starts behind the moving guard.
                bool waits=!Ray(gx,gy,Round(c.X),Round(c.Y)) ||
                    !KeepsEscortSpacing(guard,worker,guard.X,guard.Y,c.X,c.Y);
                return Walk(bypass,shoulder,waits,false,duration) &&
                    (!waits || Walk(bypass,shoulder,false,true,duration));
            }

            bool Walk((int X,int Y) bypass,(int X,int Y) shoulder,bool wait,bool guardFirst,int duration)
            {
                double cx=worker.X,cy=worker.Y,sx=guard.X,sy=guard.Y;
                // Include rounding of both endpoints and a possible first
                // wait. The next native turn will recheck the original leg.
                for(int tick=0;tick<=duration+1;tick++)
                {
                    var c=new Stride(cx,cy,bypass,wait ? 0 : worker.Speed);
                    var s=new Stride(sx,sy,shoulder,guard.Speed);
                    int nx=Round(c.X),ny=Round(c.Y),px=Round(s.X),py=Round(s.Y);
                    if(!KeepsEscortSpacing(worker,sx,sy,cx,cy,s.X,s.Y,cx,cy) ||
                        !KeepsEscortSpacing(worker,s.X,s.Y,cx,cy,s.X,s.Y,c.X,c.Y) ||
                        !Ray(px,py,Round(cx),Round(cy)) || !Ray(px,py,nx,ny) ||
                        RidgeFleet.Obstructs(cx,cy,sx,sy,s.X,s.Y,gap) ||
                        RidgeFleet.Obstructs(s.X,s.Y,cx,cy,c.X,c.Y,gap)) return false;
                    if(!guardFirst && (!KeepsEscortSpacing(worker,sx,sy,cx,cy,sx,sy,c.X,c.Y) ||
                        !KeepsEscortSpacing(worker,sx,sy,c.X,c.Y,s.X,s.Y,c.X,c.Y) ||
                        !Ray(Round(sx),Round(sy),nx,ny) ||
                        RidgeFleet.Obstructs(sx,sy,cx,cy,c.X,c.Y,gap) ||
                        RidgeFleet.Obstructs(c.X,c.Y,sx,sy,s.X,s.Y,gap))) return false;
                    if(!wait && c.End) return true;
                    cx=c.X; cy=c.Y; sx=s.X; sy=s.Y;
                    wait=guardFirst=false;
                }
                return false;
            }
        }

        private void FollowEscort(Unit guard, Unit target)
        {
            int x = target.MapX, y = target.MapY;
            int sight = FieldSight(guard);
            // A committed guard can use the friendly roster to catch up.
            // The delegated screen stays within its own sight.
            bool direct = Committed(guard);
            if (!direct && !RidgeSees(guard, x, y, sight))
            {
                EscortHold(guard, Standby.Unsafe);
                return;
            }
            bool convoy = ConvoyLeg(target) && !Committed(target);
            long reach = Math.Min(EscortReach(guard,target),sight);
            long nextReach2=reach*reach;
            bool close = convoy && Distance2(guard,x,y) <= nextReach2;
            bool retain = false;
            RidgeMap? plan = null;
            if (!direct && close && guard.Path is { Count: >0 } screen)
            {
                plan = PassagePlan(guard, guard.X, guard.Y);
                var g = new Stride(guard.X,guard.Y,screen.Peek(),guard.Speed);
                // Guard locomotion is independent of the carrier's turn in
                // the travel order. A veto of its next waypoint leaves the
                // current position and its still-valid screen in place.
                if (!EscortMoveKeepsScreen(guard,target,plan,g.X,g.Y,nextReach2))
                {
                    EscortHold(guard,Standby.Ready);
                    TraceEscort(guard,target,"guard waits in existing screen");
                }
                else
                {
                    var a=screen.Peek();
                    var b=target.Path!.Peek();
                    long driftX=(long)a.X-b.X-guard.MapX+x,driftY=(long)a.Y-b.Y-guard.MapY+y;
                    long drift=(guard.Speed+target.Speed)*EscortInterval/Rate+2;
                    retain=guard.Stalled==0 && driftX*driftX+driftY*driftY<=drift*drift;
                    if(!retain && guard.CheckAt<=Tick)
                    {
                        var carrierStride=new Stride(target.X,target.Y,target.Path!.Peek(),target.Speed);
                        var next=(X:Round(carrierStride.X),Y:Round(carrierStride.Y));
                        // A carrier waiting at a blind bend has no forward
                        // displacement to match. Keep a still-useful guard
                        // route to a shoulder that covers the blocked stride.
                        bool waiting=Distance2(guard,next.X,next.Y)>nextReach2 ||
                            !plan.FireLine(guard.MapX,guard.MapY,next.X,next.Y) ||
                            !KeepsEscortSpacing(guard,target,guard.X,guard.Y,carrierStride.X,carrierStride.Y);
                        bool opens=waiting && guard.Stalled==0 && RidgeSpan(guard.TargetX,guard.TargetY,x,y)<=nextReach2 &&
                            RidgeSpan(guard.TargetX,guard.TargetY,next.X,next.Y)<=nextReach2 &&
                            plan.FireLine(guard.TargetX,guard.TargetY,x,y) &&
                            plan.FireLine(guard.TargetX,guard.TargetY,next.X,next.Y) &&
                            KeepsEscortSpacing(guard,target,guard.TargetX,guard.TargetY,carrierStride.X,carrierStride.Y) &&
                            !RidgeFleet.Obstructs(guard.TargetX,guard.TargetY,x,y,next.X,next.Y,Gap(guard,target)+2);
                        retain=opens && ScreenedWaitingApproach(guard,target,plan,screen.GetEnumerator(),nextReach2);
                        if(retain) TraceEscort(guard,target,"keep the guarded approach to the open shoulder");
                        else if(opens) TraceEscort(guard,target,"shoulder approach would lose the held screen");
                    }
                }
            }
            if (guard.CheckAt > Tick) return;
            int interval = EscortInterval;
            guard.CheckAt = Tick + interval;
            if (!direct && (Threat(guard.Seat, guard.MapX, guard.MapY) || Threat(guard.Seat, x, y)))
            {
                EscortHold(guard, Standby.Unsafe);
                return;
            }
            if (guard.Stalled >= Rate / 2)
            {
                EscortHold(guard, Standby.Stalled);
                return;
            }
            if (retain) return;

            // Reserve one update of motion inside the configured leash. Use
            // the real mixed-hull gap, including the wider lead clearance.
            int stride = (target.Speed * interval + Rate - 1) / Rate;
            int leash = convoy ? Config.EscortGap - stride : Config.EscortGap;
            int radius = Math.Max(Gap(guard, target) + 2, leash - stride);
            double dx = guard.X - x, dy = guard.Y - y;
            double bearing = Math.Atan2(dy, dx);
            double heading = 0;
            bool ahead = false;
            if (target.Path != null && target.Path.Count > 0)
            {
                var next = target.Path.Peek();
                double vx = next.X - target.X, vy = next.Y - target.Y;
                heading = Math.Atan2(vy, vx);
                // Clear the aisle when the protected actor turns back.
                if (dx * vx + dy * vy > 0 && Math.Abs(dx * vy - dy * vx) <
                    Gap(guard, target) * Math.Sqrt(vx * vx + vy * vy))
                {
                    ahead = true;
                    bearing = heading + (vx * dy >= vy * dx ? 1 : -1) * Math.PI / 2;
                }
            }
            plan ??= PassagePlan(guard, guard.X, guard.Y);
            Span<(double X,double Y)> previewStrides=stackalloc (double,double)[interval];
            bool bends=false;
            int previewCount=convoy ? EscortPreview(target,previewStrides,out bends) : 0;
            var last=previewCount>0 ? previewStrides[previewCount-1] : (X:(double)x,Y:(double)y);
            var preview=(X:Round(last.X),Y:Round(last.Y));
            bool blind=convoy && !plan.FireLine(guard.MapX,guard.MapY,preview.X,preview.Y);
            for(int i=0;bends && !blind && i<previewCount-1;i++)
            {
                var step=previewStrides[i];
                blind=!plan.FireLine(guard.MapX,guard.MapY,Round(step.X),Round(step.Y));
            }
            var nextMove=close ? new Stride(target.X,target.Y,target.Path!.Peek(),target.Speed) : default;
            var nextStride=(X:Round(nextMove.X),Y:Round(nextMove.Y));
            bool currentRay = close && Distance2(guard,nextStride.X,nextStride.Y)<=nextReach2 &&
                plan.FireLine(guard.MapX,guard.MapY,nextStride.X,nextStride.Y);
            bool currentScreen=currentRay && KeepsEscortSpacing(guard,target,guard.X,guard.Y,nextMove.X,nextMove.Y);
            (int X,int Y)? setup=null;
            if(!direct && close && (blind || !currentScreen))
            {
                if(TryNearEscort(guard,target,plan,sight,previewStrides.Slice(0,previewCount),out setup)) return;
                if(currentRay && !currentScreen && setup is {} closing)
                {
                    EscortStepTo(guard,closing);
                    TraceEscort(guard,target,"escort closes the gap without reversing the carrier");
                    return;
                }
                if(!currentScreen && TryEscortDetour(guard,target,plan,sight,interval,setup)) return;
            }
            if (!ahead && !blind && Distance2(guard, x, y) <= (long)leash * leash &&
                (convoy ? plan.FireLine(guard.MapX, guard.MapY, x, y) : plan.Clear(guard.X, guard.Y, x, y)))
            {
                if(!direct && !convoy && ClearEscortLanding(guard,target,plan,sight)) return;
                EscortHold(guard, Standby.Ready);
                return;
            }

            // Use the same alternating near-side ring as RidgeApproach.
            // No hidden blockers are queried in deciding a guard's slot.
            bool unsafeTrip = false;
            long reach2 = (long)Config.EscortGap * Config.EscortGap;
            bool screening = convoy && Distance2(guard, x, y) <= reach2;
            const int slots = 16;
            // At a turnaround in a one-wide loading aisle, take point
            // straight ahead, then around a bend before trying either side.
            int first = convoy && ahead && !blind ? -2 : 0;
            for (int slot = first; slot < slots + (convoy ? 1 : 0); slot++)
            {
                // A receiving lane can be narrower than the gap between
                // radial samples. Also try trailing the actual haul line.
                double angle = slot < 0 ? heading : slot == slots ? heading + Math.PI :
                    bearing + (slot % 2 == 0 ? slot / 2 : -(slot + 1) / 2) * (2 * Math.PI / slots);
                int offset = slot < 0 ? Config.EscortGap : radius;
                int px = x + Round(offset * Math.Cos(angle)), py = y + Round(offset * Math.Sin(angle));
                // At a blind bend choose the open shoulder, never a slot
                // in the worker's outgoing aisle or behind the next lip.
                if (convoy)
                {
                    double vx = preview.X - x, vy = preview.Y - y;
                    if (slot == -1 && (!BendPoint(target, offset, out px, out py) ||
                        RidgeSpan(x,y,px,py) < (long)Gap(guard,target)*Gap(guard,target))) continue;
                    if (slot >= 0 && (px-x)*vx + (py-y)*vy > 0 &&
                        Math.Abs((px-x)*vy - (py-y)*vx) < Gap(guard,target)*Math.Sqrt(vx*vx + vy*vy)) continue;
                    // Screen the carrier now and at the projected bend.
                    // Clearance is checked on the guard's own route below.
                    if (!plan.FireLine(px,py,x,y) || !plan.FireLine(px,py,preview.X,preview.Y)) continue;
                }
                if (plan.Blocked(px, py) || Assigned(guard, px, py) || !convoy && !plan.Clear(px, py, x, y) ||
                    !direct && !RidgeSees(guard, px, py, sight)) continue;
                var route = GuardApproach(guard,target,px,py,plan,!direct && close && !currentScreen,!direct && close);
                if (route == null) continue;
                if (screening && route.Count > 1 && LeavesScreen(route, x, y, px, py, reach2)) continue;
                if (!direct && close && route.Count>0)
                {
                    var step=new Stride(guard.X,guard.Y,route.Peek(),guard.Speed);
                    if (!EscortMoveKeepsScreen(guard,target,plan,step.X,step.Y,nextReach2)) continue;
                }
                if (!direct && !SafeTrip(guard, route))
                {
                    unsafeTrip = true;
                    continue;
                }
                // An open shoulder can still send the lead patrol
                // through the worker on its way to the first turn.
                if (screening && ahead && route.Count > 0)
                {
                    var turn = route.Peek();
                    if (RidgeFleet.Obstructs(target.X, target.Y, guard.X, guard.Y,
                        turn.X, turn.Y, Gap(guard, target))) continue;
                }
                guard.SetPath(route);
                guard.TargetX = px;
                guard.TargetY = py;
                guard.State = Work.Move;
                guard.Standby = Standby.Ready;
                return;
            }
            if(!unsafeTrip && setup is {} shoulder)
            {
                EscortStepTo(guard,shoulder);
                TraceEscort(guard,target,"escort reaches toward the blind turn's shoulder");
                return;
            }
            // Failure to find a farther shoulder is not failure of the
            // present screen. Keep it if the next carrier step is actually
            // usable while the guard waits for its ordinary retry cadence.
            if (!direct && !unsafeTrip && currentScreen &&
                RidgeConvoy.Clear(plan,target.Kind,target.X,target.Y,nextStride.X,nextStride.Y) &&
                !RidgeFleet.Obstructs(guard.X,guard.Y,target.X,target.Y,nextStride.X,nextStride.Y,Gap(guard,target)+2))
            {
                EscortHold(guard,Standby.Ready);
                TraceEscort(guard,target,"next stride remains screened");
                return;
            }
            EscortHold(guard, unsafeTrip ? Standby.Unsafe : Standby.NoLane);
        }
    }
}
