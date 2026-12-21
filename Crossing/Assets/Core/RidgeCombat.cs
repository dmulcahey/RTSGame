#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // Ridge alone uses millimetres and millimetres per second. Period is in
    // simulation ticks. A heavy can engage a tower from outside its range.
    public static class RidgeStats
    {
        private static (int Hits, int Range, int Damage, int Period, int Speed) For(Hull kind) => kind switch
        {
            Hull.Lead   => (200, 10000,  7, 30,  450),
            Hull.Scout  => ( 65,     0,  0,  0, 2400),
            Hull.Worker => ( 75,     0,  0,  0, 1500),
            Hull.Patrol => (120,  9000,  5, 30, 1500),
            Hull.Heavy  => (180, 12500,  8, 36, 1000),
            Hull.Base   => (900, 12000, 22, 21,    0),
            Hull.Depot  => (480,     0,  0,  0,    0),
            Hull.Tower  => (360, 11500, 25, 18,    0),
            Hull.Dock   => (600,     0,  0,  0,    0),
            Hull.Skimmer=> (100,     0,  0,  0, 2400),
            Hull.Cutter => (175, 24000, 10, 30, 3000),
            Hull.Ferry  => (200,     0,  0,  0, 2200),
            _ => Specialist(RidgeDesigns.Get(kind))
        };

        private static (int,int,int,int,int) Specialist(RidgeDesign d) =>
            (d.Hits,d.Range,d.Damage,d.Period,d.Speed);

        public static int Hits(Hull kind) => For(kind).Hits;
        public static int Range(Hull kind) => For(kind).Range;
        public static int Damage(Hull kind) => For(kind).Damage;
        public static int Period(Hull kind) => For(kind).Period;
        public static int Speed(Hull kind) => For(kind).Speed;
        public static bool Mobile(Hull kind) => Speed(kind) > 0;
        public static bool Marine(Hull kind) => kind is Hull.Skimmer or Hull.Cutter or Hull.Ferry;
        public static int Sight(Hull kind) => kind switch
        {
            Hull.Scout => 26000, Hull.Cutter => 28000,
            Hull.Skimmer or Hull.Ferry => 24000, _ => 19000
        };
    }

    // The new vehicles need room to turn. Their swept clearance can be
    // wider than a weapon's reach, so fire at the actual near face instead
    // of the clearance circle or an inaccessible pivot. All dimensions
    // come from the same catalogue as siting, movement and the shroud.
    public static partial class RidgeTargeting
    {
        public static (int X,int Y) Point(Contact source,Contact target)
        {
            var p=Line(source,target);
            return (p.TX,p.TY);
        }

        internal static (int X,int Y) Point(Hull kind,int x,int y,int fx,int fy,int sx,int sy,RidgeScaleSnapshot? scale=null)
        {
            if(!RidgeDesigns.Added(kind)) return (x,y);
            var design=(scale??RidgeScale.Default).Site(kind);
            int halfWidth=design.Width/2, halfDepth=design.Depth/2;
            if(!RidgeConvoy.Large(kind))
                return (Math.Clamp(sx,x-halfWidth,x+halfWidth), Math.Clamp(sy,y-halfDepth,y+halfDepth));
            if(fx==0 && fy==0) fx=1;
            double length=Math.Sqrt((long)fx*fx+(long)fy*fy);
            double a=fx/length,b=fy/length;
            int dx=sx-x,dy=sy-y;
            double forward=Math.Clamp(dx*a+dy*b,-halfDepth,halfDepth);
            double side=Math.Clamp(dy*a-dx*b,-halfWidth,halfWidth);
            return (x+(int)Math.Round(forward*a-side*b),y+(int)Math.Round(forward*b+side*a));
        }

        // Only a mobile weapon may approach a visible target beyond reach.
        public static bool CanAttack(DuelView view,Contact source,Contact target)
        {
            if(source.Seat!=view.Seat || source.Seat==target.Seat || source.Health<=0 ||
                source.BuildTicks>0 || source.Reach<=0 || source.Damage<=0 || target.Health<=0) return false;
            if(source.Speed>0) return true;
            return Within(view.Layout,source,target,source.Reach);
        }
    }

    public sealed partial class Duel
    {
        // At most one shot or repair per live actor per tick. The history keeps a full
        // volley even at capacity so a writer observing each step can extract
        // every new serial before replacing an unsent state snapshot.
        private readonly Queue<BattleEvent>[] recentShots =
            { new Queue<BattleEvent>(BattleEvent.Limit), new Queue<BattleEvent>(BattleEvent.Limit) };
        private readonly int[] shotSerial = new int[2], retiredEffects = new int[2];

        private static long RidgeSpan(int x, int y, int tx, int ty)
        {
            long dx = (long)x - tx, dy = (long)y - ty;
            return dx * dx + dy * dy;
        }

        partial void CountSensorProbe();

        // Use the same rounded positions as the snapshots and pad footprints.
        private bool RidgeSees(Unit observer, int x, int y, int reach)
        {
            CountSensorProbe();
            if (Math.Abs(observer.X - x) > reach + 1 || Math.Abs(observer.Y - y) > reach + 1)
                return false;
            int ox = observer.MapX, oy = observer.MapY;
            return RidgeSpan(ox, oy, x, y) <= (long)reach * reach &&
                CurrentPassages.FireLine(ox, oy, x, y);
        }

        partial void CountGradeProbe();

        // The grade bonus is nonnegative and capped at one full rise.
        // Only points between the two radii need the terrain profile.
        private bool GroundSight(Unit o,int x,int y,int cap=int.MaxValue) =>
            GroundSight(new SensorOrigin(o.MapX,o.MapY,FieldSight(o)),x,y,cap);

        private bool GroundSight(SensorOrigin o,int x,int y,int cap=int.MaxValue)
        {
            CountSensorProbe();
            int ox=o.X,oy=o.Y;
            long distance=RidgeSpan(ox,oy,x,y);
            if(distance>(long)cap*cap) return false;
            var range=new RidgeTactics.SightRange(Config,o.Sight);
            bool within=range.Contains(layout,ox,oy,x,y,distance,out bool sampled);
            if(sampled) CountGradeProbe();
            return within && CurrentPassages.FireLine(ox,oy,x,y);
        }

        private bool SeesPoint(int seat,int x,int y,MapSight sight) =>
            RidgeVisible(seat,x,y,sight.Near((x,y,0)));

        private bool RidgeVisible(int seat,int x,int y,MapSight observers=default,int target=0)
        {
            if (!Config.Fog) return true;
            var scan=new ObserverScan(this,seat,observers);
            while(scan.Next(out var observer,out int i))
                if(GroundSight(observer,x,y))
                {
                    if(target>0) observers.Grid?.Suggest(target,i);
                    return true;
                }
            return ServiceSight(seat,x,y) || ShopSight(seat,x,y);
        }

        private bool RidgeVisible(int seat,Unit u,MapSight observers=default) =>
            u.Health > 0 && (u.Seat == seat || Detect(seat,u,observers));

        private bool Disclosed(int seat,Unit actor,MapSight eyes,int reportIndex=-1)
        {
            if(eyes.Grid==null || actor.Seat==seat || actor.Health<=0) return RidgeVisible(seat,actor);
            if(Phase==RidgePhase.Combat) eyes.Grid.VolleyOrigins(this);
            bool visible=eyes.Grid.LocalSight(this,seat,actor,reportIndex,eyes.Rows) || Detect(seat,actor,eyes);
#if CROSSING_SPATIAL_SHADOW
            if(visible!=RidgeVisible(seat,actor))
                throw new InvalidOperationException($"Disclosure mismatch for {actor.Id} at {Tick} during {Phase}.");
#endif
            return visible;
        }

        // The sensor remains at its own origin. Seeing from a wall instead
        // would leak a unit beyond the sensor or behind another building.
        private bool BodyVisible(int seat,RidgeSite site,MapSight sight)
        {
            // The dock's reach is measured from the shore anchor, which
            // need not coincide with the centre of its occupied lot.
            var body=site.Kind==Hull.Dock && RidgeSiting.TryShore(layout,site,out var shore)
                ? RidgeBody.From(site.Kind,shore.X,shore.Y,site.Heading,shore.DX,shore.DY,sides[site.Seat],Scale)
                : RidgeBody.From(site.Kind,site.X,site.Y,site.Heading,0,0,sides[site.Seat],Scale);
            return BodyVisible(seat,body,observers:sight.Near(SensorBounds(body.X,body.Y,site.Kind)));
        }

        private bool BodyVisible(int seat,RidgeBody body,bool fullDay=false,MapSight observers=default)
        {
            if(!Config.Fog) return true;
            var scan=new ObserverScan(this,seat,observers,fullDay);
            while(scan.Next(out var o,out _))
            {
                var p=body.Nearest(o.X,o.Y);
                if(GroundSight(o,p.X,p.Y)) return true;
            }
            var relay=layout.ServicePoint(seat);
            var edge=body.Nearest(relay.X,relay.Y);
            if(ServiceSight(seat,edge.X,edge.Y,fullDay)) return true;
            if(RidgeActions.ShopVision(sides[seat],works[seat],Config,fullDay?0:Tick)==0) return false;
            var shop=works[seat].Point(layout,seat);
            edge=body.Nearest(shop.X,shop.Y);
            return ShopSight(seat,edge.X,edge.Y,fullDay);
        }

        // Keep the same endpoint for acquiring a new site and remembering
        // its footprint. Workshops and relays also need an open sight line.
        private bool BodyVisible(int seat,Hull kind,int x,int y,int fx=0,int fy=0)
        {
            if(!Config.Fog) return true;
            foreach(var o in units.ForSeat(seat).Actors)
            {
                if(o.Health<=0 || o.BuildTicks!=0) continue;
                var p=RidgeTargeting.Point(kind,x,y,fx,fy,o.MapX,o.MapY,Scale);
                if(GroundSight(o,p.X,p.Y)) return true;
            }
            var relay=layout.ServicePoint(seat);
            var edge=RidgeTargeting.Point(kind,x,y,fx,fy,relay.X,relay.Y,Scale);
            if(ServiceSight(seat,edge.X,edge.Y)) return true;
            if(RidgeActions.ShopVision(sides[seat],works[seat],Config,Tick)==0) return false;
            var shop=works[seat].Point(layout,seat);
            edge=RidgeTargeting.Point(kind,x,y,fx,fy,shop.X,shop.Y,Scale);
            return ShopSight(seat,edge.X,edge.Y);
        }

        private (int X,int Y) AimCentre(Unit source,Unit other)
        {
            var shot=FiringLine(source,other);
            return (shot.TX,shot.TY);
        }

        private RidgeShotLine FiringLine(Unit source,Unit other)
        {
            if(layout.WorldScale) return CombatBody(source).To(CombatBody(other));
            int x=source.MapX,y=source.MapY;
            // Old recordings use the pier centre for boats and the shore
            // anchor for field weapons.
            if(other.Kind==Hull.Dock && RidgeStats.Marine(source.Kind))
            {
                var pier=SiteOf(other);
                return new RidgeShotLine(x,y,pier.X,pier.Y);
            }
            var p=RidgeTargeting.Point(other.Kind,other.MapX,other.MapY,other.FaceX,other.FaceY,x,y,Scale);
            return new RidgeShotLine(x,y,p.X,p.Y);
        }

        private bool InFireRange(Unit source,Unit target)
        {
            if(layout.WorldScale) return FiringLine(source,target).Within(CurrentPassages,LiveReach(source));
            var p=AimCentre(source,target);
            return RidgeSees(source,p.X,p.Y,LiveReach(source));
        }

        // Scouts may guide an approach. A shot still requires the firer's own
        // sightline. A building may focus in range without disturbing production.
        private bool RidgeAttack(Unit u, int targetId)
        {
            if (u.Health <= 0 || u.BuildTicks > 0 || u.Damage == 0 || targetId <= 0) return false;
            var target = Find(targetId);
            if (target == null || target.Seat == u.Seat || !RidgeVisible(u.Seat, target)) return false;
            if (u.Speed == 0 && !InFireRange(u,target)) return false;
            if (u.AttackId == targetId) return true;
            if (u.Speed > 0)
            {
                RidgeStop(u);
                // Validation precedes interruption. A rejected focus keeps
                // the current posture, paid order or sweep untouched.
                ReleaseTask(u);
                u.State = Work.Attack;
            }
            u.AttackId = targetId;
            u.PursueAt = 0;
            return true;
        }

        private static void RidgeEndAttack(Unit u)
        {
            u.AttackId = -1;
            if (u.Speed == 0 || u.State != Work.Attack) return;
            RidgeStop(u);
            u.State = Work.Idle;
        }

        // Only pursuit and the final review share a sighting among attackers.
        // Within each loop poses, observers and health are fixed. Ending an
        // attack can change a scout's concealment, so check those live.
        private bool FocusVisible(int seat,Unit target,ref CandidateGrid? focus)
        {
            if(target.Kind==Hull.Scout || target.Seat==seat || !Config.Fog ||
                Phase is not (RidgePhase.Pursuit or RidgePhase.Combat) ||
                units.Count<CandidateGrid.MinRoster || candidates?.Sensors==false)
                return RidgeVisible(seat,target);

            if(focus==null)
            {
                focus=candidates??=new CandidateGrid();
                focus.Focus.Clear();
            }
            // A hostile target has exactly one opposing seat on Ridge.
            if(!focus.Focus.TryGetValue(target.Id,out bool visible))
            {
                visible=RidgeVisible(seat,target);
                focus.Focus.Add(target.Id,visible);
            }
#if CROSSING_SPATIAL_SHADOW
            if(visible!=RidgeVisible(seat,target))
                throw new InvalidOperationException($"Focus mismatch for {target.Id} in {Phase}");
#endif
            return visible;
        }

        private void RidgePursuit()
        {
            CandidateGrid? focus=null,bookings=null;
            for(int i=0;i<units.Count;i++)
            {
                var u=units[i];
                if (u.AttackId <= 0) continue;
                int x=u.TargetX,y=u.TargetY;
                Pursue(u,ref focus,ref bookings);
                // Later attackers see every previous stop and replacement.
                if(bookings!=null && (x!=u.TargetX || y!=u.TargetY)) bookings.Book(this,i);
            }
        }

        private void Pursue(Unit u,ref CandidateGrid? focus,ref CandidateGrid? bookings)
        {
            var target = Find(u.AttackId);
            if (target == null || !FocusVisible(u.Seat,target,ref focus))
            {
                RidgeEndAttack(u);
                return;
            }
            int reach = LiveReach(u);
            if (InFireRange(u,target))
            {
                if (u.Path?.Count > 0) RidgeStop(u);
                return;
            }
            if (u.Speed == 0 || Tick < u.PursueAt) return;
            u.PursueAt = Tick + Rate / 2;
            // Keep a valid route while its endpoint still covers the target.
            if(layout.WorldScale)
            {
                if(u.Path?.Count>0 && CoversFrom(u,CombatBody(target),u.TargetX,u.TargetY,reach,TravelFor(u.Seat))) return;
                bookings??=PrepareBookings();
                ApproachSurface(u,target,reach,bookings);
                return;
            }
            if (u.Path?.Count > 0)
            {
                var (tx,ty)=AimCentre(u,target);
                if(RidgeDesigns.Added(target.Kind))
                    (tx,ty)=RidgeTargeting.Point(target.Kind,target.MapX,target.MapY,
                        target.FaceX,target.FaceY,u.TargetX,u.TargetY,Scale);
                if(RidgeSpan(u.TargetX,u.TargetY,tx,ty)<=(long)reach*reach &&
                    CurrentPassages.FireLine(u.TargetX,u.TargetY,tx,ty)) return;
            }
            RidgeApproach(u, target, reach);
        }

        // As in Siege, try near-side firing positions first, alternating sides
        // around a blocked lane. Only reserve known friendly destinations.
        private void RidgeApproach(Unit u, Unit target, int reach)
        {
            var (tx,ty)=AimCentre(u,target);
            bool body=RidgeDesigns.Added(target.Kind);
            if(body) (tx,ty)=(target.MapX,target.MapY);
            int clearance=Gap(u,target), gap=body?Scale.Radius(u.Kind):clearance;
            double bearing = Math.Atan2(u.Y - ty, u.X - tx);
            // At the shortest setting a half-metre inset would put the
            // near-side approach inside the HQ's reserved apron. At long
            // range allow closer rings when the outer one lies off the bank.
            int apron = RidgeLayout.PadHalfX + RidgeLayout.Clearance;
            int inset = Math.Min(500, Math.Max(0, (reach - apron) / 2));
            int spacing = Math.Max(2200, reach / 4);
            for (int radius = reach - inset; radius > gap; radius -= spacing)
            for (int slot = 0; slot < 16; slot++)
            {
                double angle = bearing + (slot % 2 == 0 ? slot / 2 : -(slot + 1) / 2) * Math.PI / 8;
                int x = tx + Round(radius * Math.Cos(angle));
                int y = ty + Round(radius * Math.Sin(angle));
                int ax=tx,ay=ty;
                if(body)
                {
                    var design=Scale.Site(target.Kind);
                    int extent=Math.Max(design.Width,design.Depth);
                    var p=RidgeTargeting.Point(target.Kind,tx,ty,target.FaceX,target.FaceY,
                        tx+Round(extent*Math.Cos(angle)),ty+Round(extent*Math.Sin(angle)),Scale);
                    x+=p.X-tx;
                    y+=p.Y-ty;
                    if(target.Speed>0 && !RidgeStats.Marine(u.Kind) &&
                        RidgeSpan(tx,ty,x,y)<=(long)clearance*clearance) continue;
                    (ax,ay)=RidgeTargeting.Point(target.Kind,tx,ty,target.FaceX,target.FaceY,x,y,Scale);
                    if(RidgeSpan(x,y,ax,ay)>(long)reach*reach) continue;
                }
                var known=TravelFor(u.Seat);
                if (RidgeStats.Marine(u.Kind) ? !RidgeFleet.Navigable(known,x,y,u.Seat) : known.Blocked(x,y)) continue;
                if (!known.FireLine(x,y,ax,ay)) continue;
                if (!Assigned(u, x, y) && RidgeRoute(u, x, y)) return;
            }
        }

        // Explicit focus wins. Otherwise defend against nearby armed threats
        // first. Automatic fire never replaces a march or starts a pursuit.
        private Unit? RidgeAim(Unit u,bool potential=false,int index=-1,MapSight eyes=default)
        {
            var grid = candidates?.Ready(this,RidgePhase.Combat)==true ? candidates : null;
            // Auto fire orders by threat, distance and ID. If the best
            // geometric candidate has a legal shot, no other can beat it.
            // Otherwise search again with every sight and terrain test.
            if(!potential && u.AttackId<=0 && u.Fire==FirePolicy.Hold) return null;
            bool rank=grid!=null && !potential && u.AttackId<=0;
            var target = AimRows(u,potential,grid,index,eyes,rank);
            if(rank && target!=null && !ShotPermitted(u,target,FiringLine(u,target),eyes))
                target=AimRows(u,potential,grid,index,eyes);
#if CROSSING_SPATIAL_SHADOW
            if (grid!=null && target!=AimRows(u,potential,null))
                throw new InvalidOperationException($"Aim mismatch for {u.Id} at {Tick}.");
#endif
            return target;
        }

        // The roster, health and weapon profile stay fixed until damage lands.
        [Flags] private enum AimClass : byte { Dead=0, Live=1, Armed=2, Point=4 }
        private static AimClass ClassifyAim(Unit unit) => unit.Health<=0 ? AimClass.Dead :
            AimClass.Live | (unit.Damage>0 && unit.BuildTicks==0 ? AimClass.Armed : 0) |
            (RidgeBody.IsPoint(unit.Kind) ? AimClass.Point : 0);

        private bool ShotPermitted(Unit u,Unit other,RidgeShotLine shot,MapSight eyes,bool potential=false)
        {
            if (!CurrentPassages.FireLine(shot.X,shot.Y,shot.TX,shot.TY)) return false;
            if (potential) return !layout.WorldScale || !Config.Fog || BodyVisible(u.Seat,CombatBody(other),true);
            // Reach already includes the sensor limit. Only a muzzle
            // off the pivot, a concealed scout or a ship firing at a dock
            // needs a separate friendly sighting.
            if (layout.WorldScale && (shot.X!=u.MapX || shot.Y!=u.MapY) || Concealed(other) ||
                other.Kind==Hull.Dock && RidgeStats.Marine(u.Kind)) return Disclosed(u.Seat,other,eyes);
            return true;
        }

        private Unit? AimRows(Unit u,bool potential,CandidateGrid? grid,int slot=-1,MapSight eyes=default,bool rank=false)
        {
            Unit? best = null;
            long nearest = long.MaxValue;
            bool danger = false;
            int x = u.MapX, y = u.MapY, reach = potential && Config.WeatherTicks>0 && Config.Fog
                ? Math.Min(u.Range,FieldSight(u,true)) : LiveReach(u);
            int search=layout.WorldScale ? reach+RidgeBody.Bound(u.Kind,Scale) : reach;
            if (grid!=null && grid.Deferred(slot,search)) return null;
            var gun=layout.WorldScale ? CombatBody(u) : default;
            bool pivot=grid!=null && RidgeBody.IsPoint(u.Kind);
            bool strict=layout.WorldScale && !potential && u.AttackId>0 &&
                (u.Speed==0 || (u.Flags&OrderFlags.Direct)!=0);
            Span<uint> rows=grid==null ? default : grid.Selection();
            grid?.Targets(rows,x,y,search);
            var scan = new CandidateRows(rows,units.Count,grid==null ? default : grid.Friendly(u.Seat));
            int first=scan.Next();
            if (first<0) grid?.EmptyAim(slot,x,y,search);
            for (int index=first; index>=0; index=scan.Next())
            {
                if (grid==null && units[index].Seat==u.Seat) continue;
                AimClass type = grid==null ? ClassifyAim(units[index]) : grid.Classification(index);
                if (type==AimClass.Dead) continue;
                bool focus = u.AttackId>0 && units[index].Id==u.AttackId;
                if(strict && !focus) continue;
                bool armed = (type&AimClass.Armed)!=0;
                if(!potential && !focus && (u.Fire==FirePolicy.Hold ||
                    u.Fire==FirePolicy.ArmedOnly && !armed)) continue;
                if (!focus && danger && !armed) continue;
                RidgeShotLine shot;
                if(pivot && (type&AimClass.Point)!=0)
                    shot=grid!.Line(x,y,index);
                else if(layout.WorldScale)
                {
                    var body=units[index];
                    long limit=(long)search+RidgeBody.Bound(body.Kind,Scale);
                    if(Math.Abs(x-body.MapX)>limit || Math.Abs(y-body.MapY)>limit) continue;
                    shot=gun.To(CombatBody(body));
                }
                else shot=FiringLine(u,units[index]);
                long d = shot.Square;
                if (d > (long)reach * reach) continue;
                if (!focus && armed == danger && best != null &&
                    (d > nearest || (d == nearest && units[index].Id > best.Id))) continue;
                var other=units[index];
                if(!rank && !ShotPermitted(u,other,shot,eyes,potential)) continue;
                if (focus) return other;
                danger = armed;
                nearest = d;
                best = other;
            }
            return best;
        }

        private void RidgeCombat()
        {
            PrepareCandidates(RidgePhase.Combat);
            int oldestWreck=0;
            // A sensor query can run inside the ordered target scan. Keep
            // its selection separate so a failed detection cannot lose a hit.
            var grid = Config.Fog && candidates?.Sensors==true && candidates.Ready(this,RidgePhase.Combat)
                ? candidates : null;
            var eyes = new MapSight(grid,stackalloc uint[grid?.Words ?? 0]);
            for (int slot=0;slot<units.Count;slot++)
            {
                var u=units[slot];
                u.FiringAt = -1;
                if (u.Health <= 0 || u.BuildTicks != 0 || u.Damage == 0) continue;
                if (u.Kind==Hull.Tower && !GridRuns(u)) continue;
                if (u.Cooldown > 0) u.Cooldown--;
                if(!HasRound(u)) continue;
                if(u.Kind==Hull.Eccentric && u.Detail.Charge>0) continue;
                if(FireOnWorks(u) || FireOnFeature(u) || BreachVolley(u)) continue;
                var target = u.Kind==Hull.Eccentric ? SweepAim(u,eyes) : RidgeAim(u,index:slot,eyes:eyes);
                if (target == null) continue;
                u.FiringAt = target.Id;
                if (u.Cooldown != 0) continue;
                SpendRound(u);
                int damage = PostDamage(target, Protection(u,target,Config.Shot(u.Kind, target.Kind, VeteranBonus(u, u.Damage))));
                bool lethal = target.Pending < target.Health && target.Pending + damage >= target.Health;
                target.Pending += damage;
                if (lethal) GridSalvage(u,target,eyes,ref oldestWreck);
                if (lethal && RidgeStats.Mobile(u.Kind)) RidgeCredit(u);
                u.Cooldown = u.Period;
                RidgeShot(u, target, damage, lethal, eyes);
            }

            // Every actor alive at the start of the volley can fire. One lethal
            // cue per victim, even when multiple shots land on that same tick.
            foreach (var u in units)
            {
                // A hit breaks planted equipment even when repairs have put
                // the chassis above the health it had on deployment.
                if (u.Pending > 0 && u.Detail.Deployed && u.Kind is Hull.Cradle or Hull.Bailiff)
                    CivicRelease(u);
                u.Health -= u.Pending;
                if(u.Health>0 && u.Pending>0 && RidgeStats.Mobile(u.Kind)) CrewDamage(u);
                u.Pending = 0;
            }

            RidgeReviewFire(false);
        }

        // Clear focus after a death or lost scout. A paused tune can also
        // change sight or range before the next simulation step. Do not
        // advance movement, shoot, or restart the current cooldown here.
        private void RidgeReviewFire(bool tuning = true)
        {
            CandidateGrid? focus=null;
            foreach (var u in units)
            {
                if (u.Health <= 0) continue;
                if (tuning && u.FiringAt > 0)
                {
                    var aimed = Find(u.FiringAt);
                    if (aimed == null || !Detect(u.Seat,aimed) || aimed.Health <= 0)
                        u.FiringAt = -1;
                    else if(!InFireRange(u,aimed)) u.FiringAt=-1;
                }
                if (u.AttackId <= 0) continue;
                var target = Find(u.AttackId);
                if (target == null || !FocusVisible(u.Seat,target,ref focus))
                    RidgeEndAttack(u);
                else if (tuning)
                {
                    if (u.Speed == 0 && !InFireRange(u,target))
                        RidgeEndAttack(u);
                    else u.PursueAt = 0;
                }
            }
        }

        // Keep paid service on the same ordered channel as impacts. A complete
        // three-tick job can fall between two ordinary state snapshots.
        private void RidgeServiceEvent(Unit worker, Unit target, int restored)
        {
            AudienceEvent(worker,target,0,false,restored);
            RidgeRecord(worker.Seat, new BattleEvent
            {
                Source = worker.Id, Target = target.Id,
                X = worker.MapX, Y = worker.MapY,
                TX = target.MapX, TY = target.MapY, Repaired = restored
            });
        }

        private void RidgeRecord(int seat, BattleEvent item)
        {
            var events = recentShots[seat];
            int window = BattleEvent.SeatWindow(layout.WorldScale, Config);
            item.Serial = ++shotSerial[seat];
            item.Tick = Tick;
            BattleEvent.Retain(events, item, window, BattleEvent.HistoryLimit(layout.WorldScale));
            WatchRecord(seat,item);
        }

        // Capture disclosure before casualties are removed. Later fog changes
        // cannot reveal a redacted shooter or alter a past position.
        private void RidgeShot(Unit source, Unit target, int damage, bool lethal,MapSight eyes)
        {
            AudienceEvent(source,target,damage,lethal,0);
            for (int seat = 0; seat < 2; seat++)
            {
                if (!Disclosed(seat,target,eyes)) continue;
                bool seen = Disclosed(seat,source,eyes);
                var (tx,ty)=AimCentre(source,target);
                // A nearest-face hit encodes the attacker's bearing. A
                // redacted impact must remain neutral even on a long hull.
                if(!seen && (layout.WorldScale || RidgeDesigns.Added(target.Kind)))
                    (tx,ty)=(target.MapX,target.MapY);
                RidgeRecord(seat, new BattleEvent
                {
                    Source = seen ? source.Id : -1, Target = target.Id,
                    X = seen ? source.MapX : tx, Y = seen ? source.MapY : ty,
                    TX = tx, TY = ty, Damage = damage, Lethal = lethal
                });
            }
        }

        // A local observer receives an independent array of value records.
        // Reading a view does not consume another observer's events or reset
        // the high-water mark when the most recent shot ages out.
        private BattleEvent[] RidgeEvents(int seat)
        {
            var events = recentShots[seat];
            while (events.Count != 0 && Tick - events.Peek().Tick >= BattleEvent.Lifetime)
                events.Dequeue();
            return events.Count == 0 ? Array.Empty<BattleEvent>() : events.ToArray();
        }
    }
}
