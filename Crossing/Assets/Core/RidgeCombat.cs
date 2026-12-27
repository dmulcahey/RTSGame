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
        public static bool Mobile(Hull kind) => RidgeDesigns.Roles.Mobile(kind);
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
            if(!RidgeActions.CanDirect(view,source) || !view.Hostile(target.Seat) ||
                source.BuildTicks>0 || target.Health<=0) return false;
            // Weapon stats are owner-only. Preview a disclosed ally from public
            // hull rules and leave actual reach and both sight checks to the host.
            bool own=source.Seat==view.Seat;
            if(!own && !ReferenceEquals(target,view.ReportedContact(target.Id))) return false;
            int reach=own ? source.Reach : view.Config.Reach(source.Kind);
            if(reach<=0 || (own ? source.Damage : view.Config.Damage(source.Kind))<=0) return false;
            if(own ? source.Speed>0 : RidgeStats.Mobile(source.Kind)) return true;
            return Within(view.Layout,source,target,reach);
        }
    }

    public sealed partial class Duel
    {
        // At most one shot or repair per live actor per tick. The history keeps a full
        // volley even at capacity so a writer observing each step can extract
        // every new serial before replacing an unsent state snapshot.
        private readonly BattleHistory[] recentShots;
        private readonly long[] shotSerial, retiredEffects;

        private static long RidgeSpan(int x, int y, int tx, int ty)
        {
            long dx = (long)x - tx, dy = (long)y - ty;
            return dx * dx + dy * dy;
        }

        partial void CountSensorProbe();

#if CROSSING_SPATIAL_SHADOW
        // An ordered comparison reads the same match as the production
        // query. Keep its work out of every active query meter. A reference
        // aim can itself test disclosure. These scans are synchronous.
        private readonly ref struct SightReference
        {
            [ThreadStatic] private static int depth;
            internal static bool Active => depth!=0;
            internal static SightReference Begin() { depth++; return default; }
            public void Dispose() => depth--;
        }
#endif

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

        // A private rehearsal has just one set of eyes and one proposed
        // terrain layer. The physical map still checks simultaneous conflicts.
        // The last commit activates physical sight before the first step.
        private RidgeMap? ProposalTerrain(int seat) =>
            Tick==0 && layout.FreePlacement && !BothReady ? TravelFor(seat) : null;

        // The grade bonus is nonnegative and capped at one full rise.
        // Only points between the two radii need the terrain profile.
        private bool GroundSight(Unit o,int x,int y,int cap=int.MaxValue) =>
            GroundSight(new SensorOrigin(o.MapX,o.MapY,FieldSensor(o)),x,y,cap);

        private bool GroundSight(SensorOrigin o,int x,int y,int cap=int.MaxValue,RidgeMap? proposal=null) =>
            GroundSight(o,x,y,RidgeSpan(o.X,o.Y,x,y),cap,proposal);

        // A point search already compared these exact rounded endpoints.
        // Only its squared distance is reusable. Apply the same live rule.
        private bool GroundSight(SensorOrigin o,int x,int y,long distanceSquared,int cap=int.MaxValue,RidgeMap? proposal=null)
        {
            CountSensorProbe();
            bool visible=GroundLine(layout,proposal??CurrentPassages,o,x,y,cap,distanceSquared,out bool sampled);
            if(sampled) CountGradeProbe();
            return visible;
        }

        private static bool GroundLine(RidgeMap map,RidgeMap line,SensorOrigin o,
            int x,int y,int cap,out bool sampled) =>
            GroundLine(map,line,o,x,y,cap,RidgeSpan(o.X,o.Y,x,y),out sampled);

        private static bool GroundLine(RidgeMap map,RidgeMap line,SensorOrigin o,
            int x,int y,int cap,long distanceSquared,out bool sampled)
        {
            int ox=o.X,oy=o.Y;
#if CROSSING_CHECKS
            if(distanceSquared!=RidgeSpan(ox,oy,x,y))
                throw new InvalidOperationException("Sight distance does not match its endpoints.");
#endif
            sampled=false;
            if(distanceSquared>(long)cap*cap) return false;
            return o.Sensor.Range.Contains(map,ox,oy,x,y,distanceSquared,out sampled) && line.FireLine(ox,oy,x,y);
        }

        private bool SeesPoint(int seat,int x,int y,MapSight sight) =>
            RidgeVisible(seat,x,y,sight.Near((x,y,0)));

        private bool RidgeVisible(int seat,int x,int y,MapSight observers=default,int target=0)
        {
            if(!InPlay(seat)) return false;
            if (!Config.Fog) return true;
            var proposal=ProposalTerrain(seat);
            var scan=new ObserverScan(this,seat,observers,personal:proposal!=null);
            while(scan.Next(out var observer,out int i))
                if(GroundSight(observer,x,y,proposal:proposal))
                {
                    if(target>0) observers.Grid?.Suggest(target,i);
                    return true;
                }
            if(!Participants.Paired) return false;
            for(int owner=0;owner<SeatCount;owner++)
                if(CanSeeThrough(seat,owner) && (ServiceSight(owner,x,y) || ShopSight(owner,x,y))) return true;
            return false;
        }

        private bool RidgeVisible(int seat,Unit u,MapSight observers=default) =>
            u.Health>0 && (CanSeeThrough(seat,u.Seat) || Detect(seat,u,observers));

        private bool Disclosed(int seat,Unit actor,MapSight eyes,int reportIndex=-1,bool confirmMiss=false) =>
            new DisclosureQuery(this,actor,eyes).Visible(seat,reportIndex,confirmMiss);

        // A query belongs to one actor and its own scratch for one ordered
        // read. Its broad rows contain all nearby observers. Never share
        // grants, detection, concealment or a visibility decision.
        private ref struct DisclosureQuery
        {
            private readonly Duel game;
            private readonly Unit actor;
            private MapSight eyes;
            private bool bounded;

            internal DisclosureQuery(Duel game,Unit actor,MapSight eyes)
            {
                this.game=game;
                this.actor=actor;
                this.eyes=eyes;
                bounded=false;
            }

            internal bool Visible(int seat,int reportIndex=-1,bool confirmMiss=false)
            {
                var grid=eyes.Grid;
                if(grid==null || game.CanSeeThrough(seat,actor.Seat) || actor.Health<=0 || !game.InPlay(seat))
                    return game.RidgeVisible(seat,actor);
                if(game.Phase==RidgePhase.Combat) grid.VolleyOrigins(game);
                bool visible=grid.LocalSight(game,seat,actor,reportIndex,eyes.Rows,bounded);
                if(!visible)
                {
                    if(!bounded)
                    {
                        eyes=eyes.Bounded(game.SensorBounds(actor));
                        bounded=true;
                    }
                    visible=game.Detect(seat,actor,eyes);
                }
                if(!visible && confirmMiss) visible=game.RidgeVisible(seat,actor);
#if CROSSING_SPATIAL_SHADOW
                using var comparison=SightReference.Begin();
                if(visible!=game.RidgeVisible(seat,actor))
                    throw new InvalidOperationException($"Disclosure mismatch for {actor.Id} at {game.Tick} during {game.Phase}.");
#endif
                return visible;
            }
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
            if(!InPlay(seat)) return false;
            if(!Config.Fog) return true;
            var scan=new ObserverScan(this,seat,observers,fullDay);
            while(scan.Next(out var o,out _))
            {
                var p=body.Nearest(o.X,o.Y);
                if(GroundSight(o,p.X,p.Y)) return true;
            }
            if(!Participants.Paired) return false;
            for(int owner=0;owner<SeatCount;owner++)
            {
                if(!CanSeeThrough(seat,owner)) continue;
                int bank=BankOf(owner);
                var relay=layout.ServicePoint(bank);
                var edge=body.Nearest(relay.X,relay.Y);
                if(ServiceSight(owner,edge.X,edge.Y,fullDay)) return true;
                if(RidgeActions.ShopVision(sides[owner],works[owner],Config,fullDay?0:Tick)==0) continue;
                var shop=works[owner].Point(layout,bank);
                edge=body.Nearest(shop.X,shop.Y);
                if(ShopSight(owner,edge.X,edge.Y,fullDay)) return true;
            }
            return false;
        }

        // Keep the same endpoint for acquiring a new site and remembering
        // its footprint. Workshops and relays also need an open sight line.
        private bool BodyVisible(int seat,Hull kind,int x,int y,int fx=0,int fy=0)
        {
            if(!InPlay(seat)) return false;
            if(!Config.Fog) return true;
            var scan=new ObserverScan(this,seat,default);
            while(scan.Next(out var o,out _))
            {
                var p=RidgeTargeting.Point(kind,x,y,fx,fy,o.X,o.Y,Scale);
                if(GroundSight(o,p.X,p.Y)) return true;
            }
            if(!Participants.Paired) return false;
            for(int owner=0;owner<SeatCount;owner++)
            {
                if(!CanSeeThrough(seat,owner)) continue;
                int bank=BankOf(owner);
                var relay=layout.ServicePoint(bank);
                var edge=RidgeTargeting.Point(kind,x,y,fx,fy,relay.X,relay.Y,Scale);
                if(ServiceSight(owner,edge.X,edge.Y)) return true;
                if(RidgeActions.ShopVision(sides[owner],works[owner],Config,Tick)==0) continue;
                var shop=works[owner].Point(layout,bank);
                edge=RidgeTargeting.Point(kind,x,y,fx,fy,shop.X,shop.Y,Scale);
                if(ShopSight(owner,edge.X,edge.Y)) return true;
            }
            return false;
        }

        private (int X,int Y) AimCentre(Unit source,Unit other)
        {
            var shot=FiringLine(source,other);
            return (shot.TX,shot.TY);
        }

        private RidgeShotLine FiringLine(Unit source,Unit other)
        {
            if(layout.WorldScale) return AimSurface(source.Kind,CombatBody(source),other,CombatBody(other),out _);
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

        private sealed partial class CandidateGrid
        {
            // Borrow only current shared origins. A new command can change
            // a destination without moving an eye or altering its optics.
            internal bool CommandOrigins(Duel game) => sensorRevision>=0 && originStamp.Matches(game) &&
                !audience.HasValue && indexedOrigins==game.units.Count && originRoster==game.Participants &&
                originActive==game.ActiveMask && optics==game.ConfigRevision && ground==game.CurrentPassages;
        }

        private int attackTick,coldAttacks;

        private bool AttackVisible(int seat,Unit target)
        {
            if(Phase!=RidgePhase.Command || !layout.WorldScale || !Config.Fog ||
                units.Count<CandidateGrid.MinRoster || !FitsCandidateGrid(units.Count) ||
                candidates?.Sensors==false) return RidgeVisible(seat,target);

            var grid=candidates;
            if(grid==null || !grid.CommandOrigins(this))
            {
                // A single order should not pay to index an entire army.
                // The count only selects a search, never certifies a row.
                if(attackTick!=Tick) { attackTick=Tick; coldAttacks=0; }
                if(++coldAttacks<CandidateGrid.MinRoster) return RidgeVisible(seat,target);
                coldAttacks=0;
                grid=candidates??=new CandidateGrid();
                grid.BuildSensors(this,null);
            }
            // Every hit validates the live observer, pose and owner. An
            // observer newly eligible outside these rows can still see.
            return Disclosed(seat,target,new MapSight(grid,grid.Selection()),confirmMiss:true);
        }

        // Scouts may guide an approach. A shot still requires the firer's own
        // sightline. A building may focus in range without disturbing production.
        private bool RidgeAttack(Unit u, int targetId)
        {
            if (u.Health <= 0 || u.BuildTicks > 0 || u.Damage == 0 || targetId <= 0) return false;
            var target = Find(targetId);
            if (target == null || !Hostile(u.Seat,target.Seat) || !AttackVisible(u.Seat,target)) return false;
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

        // The last shared grid can still cover every eye before travel.
        // Pursuit uses the other grid for mutable bookings. Final review
        // takes a separate post-travel cut after the volley.
        private CandidateGrid? focusOrigins;

        // Visibility belongs to one viewer and one ordered pass. A scout
        // can stop in cover mid-pass, so always recheck its detection.
        private bool FocusVisible(int seat,Unit target,ref CandidateGrid? focus,bool review=false)
        {
            if(!Hostile(seat,target.Seat) || target.Health<=0) return false;
            bool scout=target.Kind==Hull.Scout;
            if(!Config.Fog || scout && !layout.WorldScale ||
                !review && Phase is not (RidgePhase.Pursuit or RidgePhase.Combat) ||
                units.Count<CandidateGrid.MinRoster ||
                !FitsCandidateGrid(units.Count) || candidates?.Sensors==false)
                return RidgeVisible(seat,target);

            if(focus==null)
            {
                if(!review && Phase==RidgePhase.Pursuit && layout.WorldScale &&
                    candidates is { } prior && prior.PreparePursuitOrigins(this)) focus=prior;
                else
                {
                    focus=focusOrigins??=new CandidateGrid();
                    if(layout.WorldScale) focus.BuildSensors(this,null);
                }
                focus.Focus.Clear();
            }
            // Attackers may share a target without sharing an observer.
            var key=(seat,target.Id);
            if(scout || !focus.Focus.TryGetValue(key,out bool visible))
            {
                visible=layout.WorldScale ? Disclosed(seat,target,new MapSight(focus,focus.Selection())) :
                    RidgeVisible(seat,target);
                if(!scout) focus.Focus.Add(key,visible);
            }
#if CROSSING_SPATIAL_SHADOW
            using var comparison=SightReference.Begin();
            if(visible!=RidgeVisible(seat,target))
                throw new InvalidOperationException($"Focus mismatch for {target.Id} in {Phase}");
#endif
            return visible;
        }

        // A clear point-to-point shot inside LiveReach is also inside
        // the shooter's ordinary sight radius. Check the observer and
        // hostility now. Never extend this proof to a surface, a scout
        // that could hide, or an observer using proposed terrain.
        private bool PointFocus(Unit gun,Unit target)
        {
            if(!Config.Fog || Tick==0 || candidates?.Sensors==false ||
                target.Kind==Hull.Scout || !RidgeBody.IsPoint(target.Kind) ||
                target.Health<=0 || !Hostile(gun.Seat,target.Seat) ||
                !ObserverEligible(gun) || !CanSeeThrough(gun.Seat,gun.Seat)) return false;
#if CROSSING_SPATIAL_SHADOW
            using var comparison=SightReference.Begin();
            if(!RidgeVisible(gun.Seat,target))
                throw new InvalidOperationException($"Missing point sight for {target.Id} in {Phase}.");
#endif
            return true;
        }

        // A line across fixed terrain is independent of observer rights,
        // booking order and movement. Reuse only matching oriented endpoints.
        // The authorizing sight check always runs at the ordered decision.
        private sealed partial class FocusLines
        {
            private readonly PhaseList<(int Slot,int Target,RidgeShotLine? Shot)> rays=new(ColumnUse.Combat);
            internal ReadOnlySpan<(int Slot,int Target,RidgeShotLine? Shot)> Orders => rays.Rows;
            private OriginLayout origins;
            private readonly PhaseColumn<byte> clear=new(ColumnUse.Combat);
            private RidgeMap? map;
            private ActorRoster? owner;
            private ulong members;
            private long operation;
            private int tick;
            private readonly Action<int,int> evaluate;
            private readonly Action discard;
            internal FocusLines() { evaluate=Evaluate; discard=Discard; }

            internal void Prepare(Duel game)
            {
                map=null;
                var roster=game.units;
                owner=roster; members=roster.MembershipVersion;
                operation=game.Operation; tick=game.Tick;
                origins=new OriginLayout(game);
                var hot=roster.Hot;
                rays.Begin(game,roster.Count);
                // No roster edits during this gather. Borrow the packed
                // order map and attack column once, including an empty pass.
                var rows=hot.RosterRows(out int prefix);
                var attacks=hot.AttackId;
                int local=0;
                for(int i=0;i<roster.Count;i++)
                {
                    int row=i<prefix ? i : rows[i],id=attacks[row];
                    if(id<=0) continue;
                    var gun=hot.At(row);
                    // Rank belongs to the order, even if this pair needs a
                    // body projection or starts outside the weapon's range.
                    var target=game.Find(id);
                    RidgeShotLine? ray=null;
                    if(target!=null && RidgeBody.IsPoint(gun.Kind) && RidgeBody.IsPoint(target.Kind))
                    {
                        var shot=new RidgeShotLine(gun.MapX,gun.MapY,target.MapX,target.MapY);
                        if(shot.Square<=SquaredReach(gun.Range)) { ++local; ray=shot; }
                    }
                    rays.Add((i,target==null ? -1 : hot.Rank(target.Row),ray));
                }
                if(local<CandidateGrid.MinRoster) return;
                clear.Reserve(game,rays.Count);
                map=game.CurrentPassages;
                int blocks=(rays.Count+CandidateGrid.MinRoster-1)/CandidateGrid.MinRoster;
                RidgePreparation.RunBlocks(blocks,game.CandidateKernel.Serial ? 1 : RidgePreparation.Lanes(blocks),
                    evaluate,discard);
            }

            partial void PreparedBlock(int block);

            private void Evaluate(int lane,int block)
            {
                var input=rays.Rows;
                var output=clear.Span;
                int first=block*CandidateGrid.MinRoster,end=Math.Min(first+CandidateGrid.MinRoster,input.Length);
                for(int i=first;i<end;i++)
                {
                    if(input[i].Shot is not RidgeShotLine shot) continue;
                    output[i]=(byte)(map!.FireLine(shot.X,shot.Y,shot.TX,shot.TY) ? 1 : 0);
                }
                PreparedBlock(block);
            }
            private void Discard() => clear.Span.Slice(0,rays.Count).Clear();
            // Both consumers already visit the compact order. After travel,
            // validate the actual oriented endpoints, even for a retained ID.
            internal bool? Known(int index,int slot,int at,RidgeMap terrain,in RidgeShotLine shot)
            {
                if(map!=terrain || tick!=at) return null;
                var input=rays.Rows;
                if((uint)index>=(uint)input.Length || input[index].Slot!=slot ||
                    input[index].Shot is not RidgeShotLine prior) return null;
                if(prior.X!=shot.X || prior.Y!=shot.Y || prior.TX!=shot.TX || prior.TY!=shot.TY) return null;
                return clear[index]!=0;
            }
            // No actor changes position during ordered pursuit. Before it
            // begins, reject even a same-tick move or a replaced roster.
            internal bool CurrentProjection(Duel game) => game.Phase==RidgePhase.Pursuit &&
                game.Tick==tick && game.Operation==operation && origins.Current(game);

            // Only commands can install focus. Through travel, volley and
            // damage, cleared orders leave a safe superset in roster order.
            // This lease includes empty orders and batches too small for rays.
            internal FocusLines? ForCombat(Duel game) =>
                game.Phase==RidgePhase.Combat && game.Tick==tick && game.Operation==operation &&
                game.units==owner && game.units.MembershipVersion==members ? this : null;

            internal void Release()
            {
                owner=null;
                origins=default;
                map=null;
                rays.Clear();
            }
        }

        private FocusLines? focusLines;

        private void RidgePursuit()
        {
            try
            {
                var lines=layout.WorldScale && units.Count>=CandidateGrid.MinRoster && candidates?.Shooters!=false
                    ? (focusLines??=new FocusLines()) : null;
                lines?.Prepare(this);
                CommitPursuit(lines);
            }
            catch { focusLines?.Release(); throw; }
        }

        partial void CountFocusRank(bool reused);

        // The caller borrows a current ordered roster. A changed order
        // still resolves its own live target, never the old occupant.
        private Unit? FocusTarget(int id,int rank,out bool reused)
        {
            var target=(uint)rank<(uint)units.Count ? units[rank] : null;
            reused=target!=null && target.Id==id;
            CountFocusRank(reused);
            return reused ? target : Find(id);
        }

        private void CommitPursuit(FocusLines? lines)
        {
            CandidateGrid? focus=null,bookings=null;
            // Pursuit can only stop or rebook the acting unit. The list
            // keeps original roster order and includes invalid targets.
            var orders=lines==null ? default : lines.Orders;
            int count=lines==null ? units.Count : orders.Length;
            bool current=lines?.CurrentProjection(this)==true;
            for(int at=0;at<count;at++)
            {
                int i=lines==null ? at : orders[at].Slot;
                int row=units.Hot.RosterRow(i);
                if(units.Hot.AttackId[row]<=0) continue;
                var u=units.Hot.At(row);
                int prior=lines==null ? -1 : orders[at].Target;
                var target=FocusTarget(u.AttackId,prior,out bool reused);
                var projected=current && reused ? orders[at].Shot : null;
                int x=u.TargetX,y=u.TargetY;
                Pursue(u,target,i,at,projected,ref focus,ref bookings);
                // Later attackers see every previous stop and replacement.
                if(bookings!=null && (x!=u.TargetX || y!=u.TargetY)) bookings.Book(this,i);
            }
        }

        private void Pursue(Unit u,Unit? target,int slot,int order,RidgeShotLine? projected,
            ref CandidateGrid? focus,ref CandidateGrid? bookings)
        {
            // Only a current pair of points brings a projected line.
            // An obstructed or distant gun may still have a friendly eye.
            int reach=projected.HasValue ? LiveReach(u) : 0;
            bool within=projected is RidgeShotLine ray && reach>0 && ray.Square<=SquaredReach(reach) &&
                (focusLines?.Known(order,slot,Tick,CurrentPassages,ray) ??
                    CurrentPassages.FireLine(ray.X,ray.Y,ray.TX,ray.TY));
            if (target==null || !(within && PointFocus(u,target)) && !FocusVisible(u.Seat,target,ref focus))
            {
                RidgeEndAttack(u);
                return;
            }
            if(!projected.HasValue)
            {
                reach=LiveReach(u);
                if(layout.WorldScale)
                {
                    var line=RidgeBody.IsPoint(u.Kind) && RidgeBody.IsPoint(target.Kind) ?
                        new RidgeShotLine(u.MapX,u.MapY,target.MapX,target.MapY) : FiringLine(u,target);
                    within=line.Within(CurrentPassages,reach);
                }
                else within=InFireRange(u,target);
            }
            if (within)
            {
                if (u.Path?.Count > 0) RidgeStop(u);
                return;
            }
            if (u.Speed == 0 || Tick < u.PursueAt) return;
            u.PursueAt = Tick + Rate / 2;
            // Keep a valid route while its endpoint still covers the target.
            if(layout.WorldScale)
            {
                if(u.Path?.Count>0 && CoversFrom(u,target,CombatBody(target),u.TargetX,u.TargetY,reach,TravelFor(u.Seat))) return;
                bookings??=PrepareBookings(focus);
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
        private Unit? RidgeAim(Unit u,bool potential=false,int index=-1,MapSight eyes=default,
            Engagements? prepared=null)
        {
            var grid = candidates?.Ready(this,RidgePhase.Combat)==true ? candidates : null;
            // Auto fire orders by threat, distance and ID. If the best
            // geometric candidate has a legal shot, no other can beat it.
            // Otherwise search again with every sight and terrain test.
            if(!potential && u.AttackId<=0 && u.Fire==FirePolicy.Hold) return null;
            bool rank=grid!=null && !potential && u.AttackId<=0;
            Unit? target;
            // A legal focus outranks every other actor. Resolve its ID once
            // before opening a broad search of a crowded firing arc.
            if(grid!=null && !potential && prepared!=null && prepared.Selection(index,out var pick) &&
                prepared.SameOrder(index,u))
            {
                // A stopped or newly direct order may no longer take an
                // alternate. Disclosure still belongs to the live writer.
                target=pick.Target<0 || pick.Alternate && FocusRequired(u) ? null : units[pick.Target];
                if(target!=null && (!pick.InRangeAndClear || !ShotDisclosed(u,target,pick.Shot,eyes)))
                    target=FocusRequired(u) ? null : AimRows(u,false,grid,u.AttackId>0 ? index : -1,eyes,
                        rejected:pick.Target);
            }
            else if(grid!=null && !potential && u.AttackId>0)
            {
                var focus=Find(u.AttackId);
                if(focus!=null && focus.Health>0 && Hostile(u.Seat,focus.Seat) && ClearFocus(u,focus,eyes))
                    target=focus;
                else target=FocusRequired(u) ? null : AimRows(u,false,grid,index,eyes,
                    rejected:focus==null ? -1 : units.Hot.Rank(focus.Row));
            }
            else
            {
                target=AimRows(u,potential,grid,index,eyes,rank);
                if(rank && target!=null && !ShotPermitted(u,target,FiringLine(u,target),eyes))
                    target=AimRows(u,potential,grid,index,eyes);
            }
#if CROSSING_SPATIAL_SHADOW
            using var comparison=SightReference.Begin();
            if (grid!=null && target!=AimRows(u,potential,null))
                throw new InvalidOperationException($"Aim mismatch for {u.Id} at {Tick}.");
#endif
            return target;
        }

        private bool ClearFocus(Unit u,Unit target,MapSight eyes)
        {
            var shot=FiringLine(u,target);
            return shot.Square<=SquaredReach(LiveReach(u)) && ShotPermitted(u,target,shot,eyes);
        }

        // The roster, health and weapon profile stay fixed until damage lands.
        [Flags] private enum AimClass : byte { Dead=0, Live=1, Armed=2, Point=4, PreparedGun=8 }
        private static AimClass ClassifyAim(Unit unit) => unit.Health<=0 ? AimClass.Dead :
            LiveAim(unit.Kind,unit.Damage>0 && unit.BuildTicks==0);
        private static AimClass LiveAim(Hull kind,bool armed) => AimClass.Live |
            (armed ? AimClass.Armed : 0) | (RidgeBody.IsPoint(kind) ? AimClass.Point : 0);

        private bool ShotPermitted(Unit u,Unit other,RidgeShotLine shot,MapSight eyes,bool potential=false)
        {
            if (!CurrentPassages.FireLine(shot.X,shot.Y,shot.TX,shot.TY)) return false;
            if (potential) return !layout.WorldScale || !Config.Fog || BodyVisible(u.Seat,CombatBody(other),true);
            return ShotDisclosed(u,other,shot,eyes);
        }

        private bool ShotDisclosed(Unit u,Unit other,RidgeShotLine shot,MapSight eyes)
        {
            // Reach already includes the sensor limit. Only a muzzle
            // off the pivot, a concealed scout or a ship firing at a dock
            // needs a separate friendly sighting.
            if (layout.WorldScale && (shot.X!=u.MapX || shot.Y!=u.MapY) || Concealed(other) ||
                other.Kind==Hull.Dock && RidgeStats.Marine(u.Kind)) return Disclosed(u.Seat,other,eyes);
            return true;
        }

        private static long SquaredReach(int reach) => (long)reach*reach;

        private static bool Outranks(bool armed,long distance,int id,bool danger,long nearest,int winner) =>
            armed!=danger ? armed : distance<nearest || distance==nearest && id<winner;

        // A rejected focus ends a direct, stationary or held order's search.
        // Decide on the writer, after the live order and disclosure checks.
        private bool FocusRequired(Unit u) => u.AttackId>0 && (u.Fire==FirePolicy.Hold ||
            layout.WorldScale && (u.Speed==0 || (u.Flags&OrderFlags.Direct)!=0));

        private Unit? AimRows(Unit u,bool potential,CandidateGrid? grid,int slot=-1,MapSight eyes=default,
            bool rank=false,int rejected=-1)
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
            bool strict=!potential && FocusRequired(u);
            Span<uint> rows=grid==null ? default : grid.Selection();
            if(grid!=null) grid.Targets(rows,x,y,search,grid.ExcludeNonHostile(u.Seat));
            var scan = new CandidateRows(rows,units.Count);
            int first=scan.Next();
            if (first<0) grid?.EmptyAim(slot,x,y,search);
            for (int index=first; index>=0; index=scan.Next())
            {
                if (index==rejected || grid==null && !Hostile(u.Seat,units[index].Seat)) continue;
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
                    shot=AimSurface(u.Kind,gun,body,CombatBody(body),out _);
                }
                else shot=FiringLine(u,units[index]);
                long d = shot.Square;
                if (d > (long)reach * reach) continue;
                if (!focus && best!=null && !Outranks(armed,d,units[index].Id,danger,nearest,best.Id)) continue;
                var other=units[index];
                if(!rank && !ShotPermitted(u,other,shot,eyes,potential)) continue;
                if (focus) return other;
                danger = armed;
                nearest = d;
                best = other;
            }
            return best;
        }

        // A building observation can expire the volley without replacing
        // its buckets. Bind shared geometry separately from shot authority.
        private readonly struct OriginLayout
        {
            private readonly object owner;
            private readonly ulong members,positions;
            private readonly int rules,active;
            private readonly RidgeMap terrain;
            internal OriginLayout(Duel game)
            {
                var roster=game.units;
                owner=roster.Hot.ReportIdentity;
                members=roster.MembershipVersion;
                positions=roster.Hot.PositionVersion;
                terrain=game.CurrentPassages;
                rules=game.ConfigRevision; active=game.ActiveMask;
            }
            internal bool Bound => owner!=null;
            internal bool Current(Duel game) => game.units.Hot.ReportIdentity==owner &&
                game.units.MembershipVersion==members && game.units.Hot.PositionVersion==positions &&
                game.CurrentPassages==terrain && game.ConfigRevision==rules && game.ActiveMask==active;
        }

        // Stamp the grid before indexing the first actor. Every change to
        // geometry, life, profile, orders or ammunition advances ReportVersion,
        // including a same-tick reversal. A rank can also be replaced in place.
        private readonly struct FiringStamp
        {
            internal readonly OriginLayout Layout;
            private readonly ulong writes,optics;
            private readonly int tick;
            internal FiringStamp(Duel game)
            {
                Layout=new OriginLayout(game);
                writes=game.units.Hot.ReportVersion;
                optics=game.dependencies.Optics; tick=game.Tick;
            }

            internal bool SameOrigins(Duel game) => Layout.Current(game) &&
                game.dependencies.Optics==optics && game.Tick==tick;
            internal bool Current(Duel game) => SameOrigins(game) && game.units.Hot.ReportVersion==writes;
        }

        private sealed partial class CandidateGrid
        {
            internal FiringStamp FiringInputs { get; private set; }
            // Deferred and EmptyAim advance the ordered expiry history.
            // Leave a rejected focus on that path while deadlines are live.
            internal bool TracksExpiry => tracking;
            private OriginLayout sharedLayout;

            // Post-seal additions are allowed for travel and bookings.
            // They cannot leave a shared combat or sensor cut reusable.
            private void ReopenOrigins()
            {
                if(!sharedLayout.Bound) return;
                sharedLayout=default;
                indexedOrigins=-1;
                revision=sensorRevision=preparedRevision=-1;
            }

            // Only a completed shared index can lend its buckets and owner
            // masks. Keep the final observation's eyes only if all inputs
            // still match. Consume the seal once, even on a refresh.
            internal bool PreparePursuitOrigins(Duel game)
            {
                if(audience.HasValue || indexedOrigins!=game.units.Count ||
                    originRoster!=game.Participants || originActive!=game.ActiveMask ||
                    !sharedLayout.Current(game)) return false;
                Enroll(game);
                bool current=CurrentSensors(game,null,pursuit:true);
                revision=sensorRevision=preparedRevision=-1;
                sharedLayout=default;
                if(current) SealOrigins(game);
                else FillOrigins(game,null,false,refreshEligibility:true);
                return true;
            }

            // Only ResolveVolley can lend these post-travel buckets. Every
            // footprint contains the observer centre. LiveObserver rejects
            // casualties. A broken deployment or lost depot can change live
            // ranges too, so force a fresh FillOrigins on the first query.
            internal CandidateGrid? ReviewOrigins(Duel game,bool refresh)
            {
                if(!Sensors || game.candidates!=this || !Ready(game,RidgePhase.Combat) ||
                    !FiringInputs.SameOrigins(game) || audience.HasValue ||
                    indexedOrigins!=game.units.Count || originRoster!=game.Participants) return null;
                if(refresh) sensorRevision=-1;
                Focus.Clear();
                return this;
            }

            // Bind volley membership to the post-travel grid, even when
            // too few weapons qualify for parallel target selection.
            private readonly PhaseList<int> volley=new(ColumnUse.Combat);
            private readonly PhaseColumn<uint> wounded=new(ColumnUse.Impacts,bits:true);
            internal ReadOnlySpan<int> Volley => volley.Rows;
            internal ReadOnlySpan<uint> Wounded => wounded.Span.Slice(0,CandidateWords(positionCount));

            private void StampFiringRows(Duel game)
            {
                FiringInputs=new FiringStamp(game);
                int n=game.units.Count,words=CandidateWords(n);
                volley.Begin(game,n);
                int capacity=words>wounded.Length ? Math.Max(words,wounded.Length*2) : wounded.Length;
                wounded.Reserve(game,capacity).Slice(0,words).Clear();
            }

            // Only the ordered combat gather borrows these packed columns.
            // Release them before any targeting, damage or membership edits.
            private readonly ref struct FiringColumns
            {
                internal readonly ReadOnlySpan<int> Damage,Cue,Pending;
                internal FiringColumns(ActorColumns hot)
                {
                    Damage=hot.Damage;
                    Cue=hot.FiringAt;
                    Pending=hot.Pending;
                }
            }

            private AimClass FiringClass(Duel game,Unit actor,int slot,in FiringColumns firing)
            {
                // IndexOrigin just read this slot. An eligible observer
                // is alive and complete. Other rows still distinguish
                // unfinished targets from casualties.
                // Removal can leave the packed row far from its roster slot.
                int row=actor.Row;
                var type=originTraits[slot].Eligible ? LiveAim(actor.Kind,firing.Damage[row]>0) :
                    ClassifyAim(actor);
                // Held, empty and cooling guns still advance their timers.
                // A retired weapon may also have a firing cue to clear.
                if((type&AimClass.Armed)!=0 || firing.Cue[row]!=-1) volley.Add(slot);
                // A restored cut can carry damage into combat even when
                // the victim has no weapon and takes no fresh hit.
                if(firing.Pending[row]!=0) MarkWounded(slot);
                const AimClass weapon=AimClass.Point|AimClass.Armed;
                return (type&weapon)==weapon && (actor.AttackId>0 || actor.Fire!=FirePolicy.Hold) &&
                    game.InPlay(actor.Seat) && HasRound(actor) ? type|AimClass.PreparedGun : type;
            }

            // Lend only the current, all-seat sensor keys to the firing
            // gather. SharedOrigins checks the roster, positions, health,
            // clock, optics and terrain. No observer rights travel with them.
            internal ReadOnlySpan<int> FiringSensors(Duel game) =>
                Sensors && game.Config.Fog && game.candidates==this && Ready(game,RidgePhase.Combat) &&
                sensorRevision==game.Revision && SharedOrigins(game) ?
                    sensorKeys.Span.Slice(0,positionCount) : default;

            // Prior damage and new hits share one bit per victim. The
            // ordered writer drains each marked rank once after the volley.
            internal void MarkWounded(int slot) => wounded[slot>>5]|=1u<<(slot&31);
        }

        // An indexed volley reads a fixed set of rounded poses. Workers
        // receive only numeric requests, precomputed surfaces and the
        // read-only spatial index. They never see private reports,
        // visibility hints, hit points or the mutable roster.
        private sealed partial class Engagements
        {
            // Identity, owner and position already belong to the grid.
            // Keep only the firing inputs needed to reject a stale selection.
            private readonly struct Pose
            {
                internal readonly int Surface,Parts;
                private readonly int range,attack,damage,veteran;
                internal readonly FirePolicy Policy;
                internal readonly Hull Kind;
                internal readonly bool CanRetarget;

                internal readonly Side Faction;
                internal readonly bool Building;
                internal Pose(int surface,int parts,Side faction,bool building)
                {
                    this=default;
                    Surface=surface; Parts=parts; Faction=faction; Building=building;
                }

                internal Pose(Unit actor,bool canRetarget)
                {
                    this=default;
                    Kind=actor.Kind; CanRetarget=canRetarget;
                    range=actor.Range;
                    attack=actor.AttackId; Policy=actor.Fire;
                    damage=actor.Damage; veteran=actor.Veteran;
                }

                internal bool Matches(Unit actor) => range==actor.Range && attack==actor.AttackId &&
                    Policy==actor.Fire && damage==actor.Damage && veteran==actor.Veteran && Kind==actor.Kind;
            }

            // Point weapons project against the exact oriented parts of a
            // target. Only a dock has off-centre parts. Keep the same tie
            // order as RidgeBody.To, including its neutral slip.
            private readonly struct Surface
            {
                internal readonly RidgeSite.Projection Face;
                private readonly int dx,dy,radius;
                internal Surface(in RidgeBody body,int x,int y)
                {
                    Face=new RidgeSite.Projection(body.Core);
                    dx=body.X-x; dy=body.Y-y; radius=body.Radius;
                }
                internal RidgeShotLine Project(int x,int y,int tx,int ty)
                {
                    var p=Face.Nearest(tx+dx,ty+dy,x,y);
                    var q=RidgeShotLine.Offset(p.X,p.Y,x,y,radius);
                    return new RidgeShotLine(x,y,q.X,q.Y);
                }
            }

            private static RidgeShotLine Line(ReadOnlySpan<Surface> bodies,ReadOnlySpan<Pose> poses,
                RidgeScaleSnapshot? transit,
                int slot,AimClass type,int x,int y,int tx,int ty)
            {
                // A point may have no pose in this cut, even as a live target.
                if((type&AimClass.Point)!=0) return new RidgeShotLine(x,y,tx,ty);
                ref readonly var target=ref poses[slot];
                // Only docks have multiple surfaces. All three share the
                // same rotation. Project the measured parts about the anchor,
                // not the centre of the first clearance rectangle.
                if(target.Parts>1 && transit!=null)
                    return transit.DockPlate(target.Faction,target.Building).Aim(
                        bodies[target.Surface].Face,tx,ty,x,y,out _);
                var best=bodies[target.Surface].Project(x,y,tx,ty);
                for(int i=1;i<target.Parts;i++)
                {
                    var other=bodies[target.Surface+i].Project(x,y,tx,ty);
                    if(other.Closer(best)) best=other;
                }
                return best;
            }

            internal readonly struct Pick
            {
                internal readonly int Target;
                internal readonly RidgeShotLine Shot;
                internal readonly bool Prepared,Empty,InRangeAndClear,Alternate,Valid;
                internal readonly int Raw;
                internal Pick(int target,bool empty=false)
                {
                    Target=target; Shot=default; Prepared=true; Empty=empty; InRangeAndClear=Alternate=Valid=false; Raw=0;
                }
                internal Pick(int target,RidgeShotLine shot,bool inRangeAndClear,int raw,bool alternate=false,bool valid=false)
                {
                    Target=target; Shot=shot; Prepared=true; Empty=false;
                    InRangeAndClear=inRangeAndClear; Raw=raw; Alternate=alternate; Valid=valid;
                }
            }

            private readonly struct Request
            {
                internal readonly int Slot,Reach,Search,Focus,Order,Damage;
                internal Request(int slot,int reach,int search,int focus,int order,int damage)
                { Slot=slot; Reach=reach; Search=search; Focus=focus; Order=order; Damage=damage; }
            }

            private readonly PhaseColumn<Pose> poses=new(ColumnUse.Combat);
            private readonly PhaseColumn<Pick> picks=new(ColumnUse.Combat);
            private readonly PhaseColumn<uint> scratch=new(ColumnUse.Combat,bits:true);
            private readonly PhaseList<Surface> surfaces=new(ColumnUse.Combat);
            private readonly PhaseList<Request> work=new(ColumnUse.Combat);
            internal FocusLines? Directed { get; private set; }
            private int lanes,blocks;
            private CandidateGrid grid=null!;
            private FiringStamp cut;
            private int count,tick;
            private long revision;
            private RidgeMap? terrain;
            private RidgeConfig config=null!;
            private RidgeCombatRules combatRules;
            private readonly Action<int,int> evaluate;
            private readonly Action discard;
            internal Engagements() { evaluate=Evaluate; discard=Discard; }

            // A prior armed point is only a geometric upper bound. Keep
            // equality for ID ties. A blocked winner reopens the full
            // ordered search, including unarmed contacts and other shapes.
            private static int Search(Duel game,Unit gun,int slot,int reach,ReadOnlySpan<int> x,
                ReadOnlySpan<int> y,ReadOnlySpan<AimClass> types)
            {
                if(gun.FiringAt<=0 || game.Find(gun.FiringAt) is not Unit last ||
                    !game.Hostile(gun.Seat,last.Seat)) return reach;
                int prior=game.units.Hot.Rank(last.Row);
                const AimClass armed=AimClass.Armed|AimClass.Point;
                if((types[prior]&armed)!=armed) return reach;
                long d=RidgeSpan(x[slot],y[slot],x[prior],y[prior]);
                return d<SquaredReach(reach) ? (int)Math.Ceiling(Math.Sqrt(d)) : reach;
            }

            internal bool Prepare(Duel game,CandidateGrid index,bool serial)
            {
                if(count!=0) Release();
                if(index.PreparedGuns<CandidateGrid.MinRoster) return false;
                try
                {
                    PrepareRows(game,index,serial);
                    return true;
                }
                catch { Release(); throw; }
            }

            private void PrepareRows(Duel game,CandidateGrid index,bool serial)
            {
                cut=index.FiringInputs;
                if(!cut.Current(game) || !index.Ready(game,RidgePhase.Combat))
                    throw new InvalidOperationException("Stale combat grid.");
                // Every column reserves independently, even if a previous
                // attempt acquired poses and failed while growing picks.
                int n=game.units.Count;
                int capacity=n>poses.Length ? Math.Max(n,poses.Length*2) : poses.Length;
                var pose=poses.Reserve(game,capacity);
                var results=picks.Reserve(game,capacity).Slice(0,n);
                work.Begin(game,index.PreparedGuns);
                surfaces.Begin(game,index.FiringParts);
                var xs=index.X;
                var ys=index.Y;
                var types=index.AimTypes;
                grid=index;
                tick=game.Tick;
                revision=game.Revision; terrain=game.CurrentPassages;
                combatRules=game.CombatRules; config=game.Config; Directed=game.focusLines?.ForCombat(game);
                var orders=Directed==null ? default : Directed.Orders;
                // The grid already owns point coordinates and hulls. Gather
                // only live surface targets and the disjoint point guns.
                // Complementing point words also admits dead and tail bits.
                var points=index.FiringParts==0 ? default : index.Points;
                for(int word=0;word<points.Length;word++)
                {
                    uint bodies=~points[word];
                    while(bodies!=0)
                    {
                        int i=(word<<5)+RidgeBits.TakeBit(ref bodies);
                        if(i>=n) break;
                        if(types[i]==AimClass.Dead) continue;
                        var actor=game.units[i];
                        int start=surfaces.Count;
                        var body=RidgeBody.From(actor.Kind,xs[i],ys[i],actor.Heading,actor.FaceX,actor.FaceY,
                            game.sides[actor.Seat],game.Scale);
                        for(int k=0;k<body.Parts;k++) surfaces.Add(new Surface(body.Part(k),xs[i],ys[i]));
                        pose[i]=new Pose(start,surfaces.Count-start,game.sides[actor.Seat],actor.BuildTicks!=0);
                        GatheredPose();
                    }
                }
                var sensors=index.FiringSensors(game);
                int at=0;
                foreach(int i in index.Volley)
                {
                    if((types[i]&AimClass.PreparedGun)==0) continue;
                    var actor=game.units[i];
                    bool alternate=actor.AttackId>0 && !index.TracksExpiry && !game.FocusRequired(actor);
                    pose[i]=new Pose(actor,alternate);
                    GatheredPose();
                    // Every prepared point gun is an active observer. Use
                    // its own ordinary radius, never elevated or allied sight.
                    int? sight=sensors.IsEmpty ? null : config.BoundSensor(sensors[i])?.Radius;
                    int reach=game.LiveReach(actor,sight:sight);
                    GatheredSight(i,sight);
                    int focus=-1,order=-1;
                    if(actor.AttackId>0)
                    {
                        // Cancellations and non-point guns may leave gaps.
                        while(at<orders.Length && orders[at].Slot<i) ++at;
                        int rank=at<orders.Length && orders[at].Slot==i ? orders[at].Target : -1;
                        if(game.FocusTarget(actor.AttackId,rank,out bool reused) is not Unit target ||
                            target.Health<=0 || !game.Hostile(actor.Seat,target.Seat)) { results[i]=default; continue; }
                        focus=reused ? rank : game.units.Hot.Rank(target.Row);
                        if(reused) order=at;
                    }
                    else if(grid.Deferred(i,reach)) { results[i]=new Pick(-1); continue; }
                    // A rejected focus cannot itself bound its replacement.
                    // A different armed point still bounds the ranked search.
                    int search=focus<0 || alternate && actor.FiringAt!=actor.AttackId ?
                        Search(game,actor,i,reach,xs,ys,types) : reach;
                    work.Add(new Request(i,reach,search,focus,order,actor.Cooldown>1 ? 0 :
                        game.VeteranBonus(actor,actor.Damage)));
                }

                // One disjoint selection span per concurrent lane. The writer
                // reserves before dispatch, never once per block or shooter.
                blocks=(work.Count+CandidateGrid.MinRoster-1)/CandidateGrid.MinRoster;
                lanes=serial ? Math.Min(1,blocks) : RidgePreparation.Lanes(blocks);
                scratch.Reserve(game,checked(lanes*grid.Words));
                if(blocks!=0) RidgePreparation.RunBlocks(blocks,lanes,evaluate,discard);

                // Publish only after every prepared gun has a writer decision
                // or a joined worker result. Other slots may hold old picks.
                count=n;
                if(!Current(game)) throw new InvalidOperationException("The firing roster changed during preparation.");
                foreach(var job in work.Rows)
                    if(results[job.Slot].Empty)
                        grid.EmptyAim(job.Slot,xs[job.Slot],ys[job.Slot],job.Reach);
            }

            partial void GatheredPose();
            partial void GatheredSight(int slot,int? sight);
            partial void BeginningPick(int index);

            private void Discard()
            {
                // Deferred picks are writer decisions. Only jobs in work
                // belong to the workers. Keep the same poses and deadlines.
                var results=picks.Span;
                foreach(var job in work.Rows) results[job.Slot]=default;
            }

            partial void PreparedBlock(int block);

            private void Evaluate(int lane,int block)
            {
                var rows=scratch.Span.Slice(lane*grid.Words,grid.Words);
                var jobs=work.Rows;
                var bodies=surfaces.Rows;
                var types=grid.AimTypes;
                var ids=grid.Ids;
                var xs=grid.X;
                var ys=grid.Y;
                ReadOnlySpan<Pose> pose=poses.Span;
                var results=picks.Span;
                int first=block*CandidateGrid.MinRoster;
                int end=Math.Min(jobs.Length,first+CandidateGrid.MinRoster);
                for(int i=first;i<end;i++)
                {
                    BeginningPick(i);
                    var job=jobs[i];
                    int x=xs[job.Slot],y=ys[job.Slot];
                    var transit=combatRules.Travels() && pose[job.Slot].Kind==Hull.Patrol
                        ? terrain!.Scale : null;
                    if(job.Focus>=0)
                    {
                        int target=job.Focus;
                        var line=Line(bodies,pose,transit,target,types[target],x,y,xs[target],ys[target]);
                        var primary=line.Square<=SquaredReach(job.Reach) ?
                            Contribution(job,pose,target,line) : new Pick(target,line,false,0);
                        // Only immutable range or terrain can reject a focus
                        // here. A clear line still needs live disclosure.
                        if(primary.InRangeAndClear || !pose[job.Slot].CanRetarget)
                        {
                            results[job.Slot]=primary;
                            continue;
                        }
                    }
                    grid.Targets(rows,x,y,job.Search,grid.ExcludeNonHostile(grid.FiringSeat(job.Slot)));
                    var bounds=new CandidateWindow(grid,x,y,job.Search,true);
                    var scan=new CandidateRows(rows,types.Length,window:bounds);
                    int slot=scan.Next(),best=-1;
                    bool empty=slot<0 && !scan.OccupiedCells,danger=false;
                    long nearest=long.MaxValue;
                    RidgeShotLine hit=default;
                    for(;slot>=0;slot=scan.Next())
                    {
                        if(slot==job.Focus) continue;
                        var type=types[slot];
                        if(type==AimClass.Dead) continue;
                        bool armed=(type&AimClass.Armed)!=0;
                        if(!armed && (danger || pose[job.Slot].Policy==FirePolicy.ArmedOnly)) continue;
                        var shot=Line(bodies,pose,transit,slot,type,x,y,xs[slot],ys[slot]);
                        long d=shot.Square;
                        if(d>SquaredReach(job.Search) || best>=0 &&
                            !Outranks(armed,d,ids[slot],danger,nearest,ids[best])) continue;
                        best=slot; danger=armed; nearest=d; hit=shot;
                    }
                    results[job.Slot]=best<0 ? new Pick(-1,empty && job.Search==job.Reach) :
                        Contribution(job,pose,best,hit);
                }
                PreparedBlock(block);
            }

            // Damage before cover and one oriented point of impact belong
            // to this shooter slot. Concealment, protection, pending HP,
            // disclosure and lethal credit stay on the ordered writer.
            private Pick Contribution(in Request job,ReadOnlySpan<Pose> pose,int target,in RidgeShotLine hit)
            {
                bool clear=(job.Focus==target ? Directed?.Known(job.Order,job.Slot,tick,terrain!,hit) : null) ??
                    terrain!.FireLine(hit.X,hit.Y,hit.TX,hit.TY);
                // A valid counter may round all the way to zero.
                bool valid=clear && job.Damage>0;
                int raw=valid ? config.Shot(pose[job.Slot].Kind,grid.FiringKind(target),job.Damage,combatRules) : 0;
                return new Pick(target,hit,clear,raw,alternate:job.Focus>=0 && job.Focus!=target,valid:valid);
            }

            // Validate the entire read-only interval once. After the writer
            // resumes, SameOrder and live disclosure guard individual picks.
            internal bool Current(Duel game) => terrain!=null && game.candidates==grid && game.Revision==revision &&
                cut.Current(game) && ReferenceEquals(game.Config,config) && game.CurrentPassages==terrain &&
                game.units.Count==count && grid.Ready(game,RidgePhase.Combat);

            internal bool SameOrder(int slot,Unit actor) => poses[slot].Matches(actor);
            internal bool Selection(int slot,out Pick pick)
            {
                pick=(uint)slot<(uint)count && (grid.Classification(slot)&AimClass.PreparedGun)!=0 ?
                    picks[slot] : default;
                return pick.Prepared;
            }

            internal void Release()
            {
                count=0;
                terrain=null;
                Directed=null; config=null!;
                grid=null!;
                cut=default;
                lanes=blocks=0;
                work.Clear();
                surfaces.Clear();
            }
        }

        private Engagements? engagements;
        partial void SerialEngagements(ref bool serial);

        private Engagements? PrepareEngagements()
        {
            var index=candidates;
            if(index==null || !index.Ready(this,RidgePhase.Combat)) return null;
            bool serial=CandidateKernel.Serial;
            SerialEngagements(ref serial);
            var batch=engagements??=new Engagements();
            return batch.Prepare(this,index,serial) ? batch : null;
        }

        private void RidgeCombat()
        {
            try
            {
                PrepareCandidates(RidgePhase.Combat);
                ResolveVolley(PrepareEngagements());
            }
            finally { impacts?.Release(); engagements?.Release(); focusLines?.Release(); }
        }

        partial void VisitingVolley(int slot,bool prepared);
        partial void ReviewingDamage(int slot);

        private Unit? VolleyTarget(Unit u,int slot,MapSight eyes,Engagements? prepared)
        {
            if(u.Health<=0 || u.BuildTicks!=0 || u.Damage==0 || !InPlay(u.Seat)) return null;
            if(u.Kind==Hull.Tower && !GridRuns(u)) return null;
            if(u.Cooldown>0) u.Cooldown--;
            if(!HasRound(u) || u.Kind==Hull.Eccentric && u.Detail.Charge>0) return null;
            if(FireOnWorks(u) || FireOnFeature(u) || BreachVolley(u)) return null;
            var target=u.Kind==Hull.Eccentric ? SweepAim(u,eyes) : RidgeAim(u,index:slot,eyes:eyes,prepared:prepared);
            return target!=null && Hostile(u.Seat,target.Seat) ? target : null;
        }

        partial void ReviewingImpact(int shooter,RidgeImpactResult result,bool reused);

        // These three installations accumulate damage by site. They have
        // no actor event or crew. Fire still spends a round at zero damage.
        private int SiteRound(Unit gun)
        {
            SpendRound(gun);
            int damage=Config.Shot(gun.Kind,Hull.Depot,VeteranBonus(gun,gun.Damage),CombatRules);
            gun.Cooldown=gun.Period;
            return damage;
        }

        private void ResolveVolley(Engagements? prepared)
        {
            int oldestWreck=0;
            var index=candidates?.Ready(this,RidgePhase.Combat)==true ? candidates : null;
            if(prepared!=null ? !prepared.Current(this) :
                index!=null && !index.FiringInputs.Current(this))
                throw new InvalidOperationException("Stale volley inputs.");
            var active=index==null ? default : index.Volley;
            int count=index==null ? units.Count : active.Length;
            // Acquire both columns before mutating authoritative state. The
            // compact ordinal has the same order as its full roster rank.
            ImpactBatch? shots=null;
            if(count!=0)
            {
                shots=impacts??=new ImpactBatch(this);
                if(index==null) shots.Begin(units.Count,BattleEvent.HistoryLimit(layout.WorldScale));
                else shots.Begin(units.Count,BattleEvent.HistoryLimit(layout.WorldScale),count);
            }
            // A sensor query can run inside the ordered target scan. Keep
            // its selection separate so a failed detection cannot lose a hit.
            var grid=Config.Fog && index?.Sensors==true ? index : null;
            var eyes = new MapSight(grid,stackalloc uint[grid?.Words ?? 0]);
            int changes=0;
            int flightCredits=flights is { count: >0 } ? ResolveFlights(index,eyes,ref oldestWreck,out changes) : 0;
            for (int i=0;i<count;i++)
            {
                int slot=index==null ? i : active[i];
                VisitingVolley(slot,prepared!=null);
                var u=units[slot];
                // The previous cue can bound a search, never decide it.
                // Publish the live result once, including a lost target.
                var target=VolleyTarget(u,slot,eyes,prepared);
                u.FiringAt=target?.Id ?? -1;
                if(target==null || u.Cooldown!=0) continue;
                if(CombatRules.Travels() && u.Kind==Hull.Patrol)
                {
                    if(LaunchGuard(u,target,eyes,out var launch))
                    {
                        SpendRound(u);
                        u.Cooldown=u.Period;
                        shots!.Put(i,launch);
                    }
                    else u.FiringAt=-1;
                    continue;
                }
                SpendRound(u);
                RidgeShotLine line;
                int raw;
                int targetSlot=index==null ? -1 : units.Hot.Rank(target.Row);
                bool reused=false;
                if(prepared!=null && prepared.Selection(slot,out var pick) && pick.Valid &&
                    pick.Target==targetSlot && prepared.SameOrder(slot,u))
                {
                    line=pick.Shot;
                    raw=pick.Raw; reused=true;
                }
                else
                {
                    line=FiringLine(u,target);
                    raw=Config.Shot(u.Kind,target.Kind,VeteranBonus(u,u.Damage),CombatRules);
                }
                var result=ResolveImpact(raw,target,line,-1,u);
                ReviewingImpact(u.Id,result,reused);
                int damage=result.HullDamage;
                bool lethal=false;
                if(result.Outcome==RidgeImpactOutcome.Hull)
                {
                    lethal=target.Pending<target.Health && target.Pending+damage>=target.Health;
                    target.Pending+=damage;
                    index?.MarkWounded(targetSlot);
                }
                if (lethal) GridSalvage(u.Seat,target,eyes,ref oldestWreck);
                if (lethal && RidgeStats.Mobile(u.Kind)) RidgeCredit(u);
                u.Cooldown = u.Period;
                shots!.Put(i,RidgeShot(u,target,result,lethal,eyes,line));
            }
            shots?.Commit(this);
            // All launches use the same pre-impact rank. Grant earlier
            // rounds' credit only after this volley has frozen its shots,
            // while every firing crew is still present for casualty review.
            if(flightCredits!=0) CommitFlightCredits(flightCredits);
            if(changes!=0) CommitBraceFailures(changes);

            // Every actor alive at the start of the volley can fire. One lethal
            // cue per victim, even when multiple shots land on that same tick.
            bool refresh=false;
            if(index==null)
            {
                for(int i=0;i<units.Count;i++)
                {
                    ReviewingDamage(i);
                    int row=units.Hot.RosterRow(i);
                    if(units.Hot.Pending[row]!=0) ApplyVolleyDamage(units.Hot.At(row));
                }
            }
            else
            {
                var wounded=index.Wounded;
                for(int word=0;word<wounded.Length;word++)
                {
                    uint bits=wounded[word];
                    while(bits!=0)
                    {
                        int slot=(word<<5)+RidgeBits.TakeBit(ref bits);
                        ReviewingDamage(slot);
                        refresh|=ApplyVolleyDamage(units[slot]);
                    }
                }
            }

            // Only an unchanged post-travel cut can lend a weapon's
            // range and clear line. Live casualties still need rejection.
            var review=index?.ReviewOrigins(this,refresh);
            RidgeReviewFire(false,prepared==null ? focusLines : prepared.Directed,review,
                refresh || review==null ? null : prepared);
        }

        private bool ApplyVolleyDamage(Unit u)
        {
            // A hit breaks planted equipment even when repairs have put
            // the chassis above the health it had on deployment.
            bool released=u.Pending>0 && u.Detail.Deployed && u.Kind is Hull.Cradle or Hull.Bailiff;
            if(released) CivicRelease(u);
            u.Health -= u.Pending;
            if(u.Health>0 && u.Pending>0 && RidgeStats.Mobile(u.Kind)) CrewDamage(u);
            u.Pending = 0;
            // Losing a linked depot changes the other depots' sensors.
            return released || u.Health<=0 && u.Kind==Hull.Depot;
        }

        // Clear focus after a death or lost scout. A paused tune can also
        // change sight or range before the next simulation step. Do not
        // advance movement, shoot, or restart the current cooldown here.
        private void RidgeReviewFire(bool tuning = true,FocusLines? directed=null,CandidateGrid? focus=null,
            Engagements? volley=null)
        {
            // Re-read every live order and decide disclosure again after
            // movement, damage and loss of observers.
            var lines=tuning ? null : directed?.ForCombat(this);
            var orders=lines==null ? default : lines.Orders;
            int count=lines==null ? units.Count : orders.Length;
            for(int i=0;i<count;i++)
            {
                var u=units[lines==null ? i : orders[i].Slot];
                if (u.Health <= 0) continue;
                if (tuning && u.FiringAt > 0)
                {
                    var aimed = Find(u.FiringAt);
                    if (aimed == null || !FocusVisible(u.Seat,aimed,ref focus,review:true))
                        u.FiringAt = -1;
                    else if(!InFireRange(u,aimed)) u.FiringAt=-1;
                }
                if (u.AttackId <= 0) continue;
                var target=FocusTarget(u.AttackId,lines==null ? -1 : orders[i].Target,out bool reused);
                if(volley!=null && lines!=null && reused && target!=null &&
                    volley.Selection(orders[i].Slot,out var pick) && pick.InRangeAndClear && !pick.Alternate &&
                    pick.Target==orders[i].Target && volley.SameOrder(orders[i].Slot,u) &&
                    PointFocus(u,target)) continue;
                if (target == null || !FocusVisible(u.Seat,target,ref focus,review:true))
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
        private void RidgeServiceEvent(Unit worker, Unit target, int restored, GuardBrace brace=GuardBrace.None)
        {
            int owner=1<<worker.Seat;
            new Impact(new BattleEvent
            {
                Source = worker.Id, Target = target.Id,
                X = worker.MapX, Y = worker.MapY,
                TX = target.MapX, TY = target.MapY, Repaired = restored, Brace = brace,
                Outcome = brace==GuardBrace.None ? RidgeImpactOutcome.None : RidgeImpactOutcome.BraceRepair
            },owner,owner,target.MapX,target.MapY).Publish(this);
        }

        private void RidgeRecord(int seat, BattleEvent item)
        {
            var events = recentShots[seat];
            int window = BattleEvent.SeatWindow(layout.WorldScale, Config, Participants);
            item.Serial = checked(shotSerial[seat]+1);
            if(item.Phase==RidgeEventPhase.Launch) item.LaunchSerial=item.Serial;
            item.Tick = Tick;
            BattleEvent.Retain(events, item, window, BattleEvent.HistoryLimit(layout.WorldScale,CombatRules));
            shotSerial[seat]=item.Serial;
            WatchRecord(seat,item);
        }

        // Capture disclosure before casualties are removed. Later fog changes
        // cannot reveal a redacted shooter or alter a past position.
        private Impact RidgeShot(Unit source,Unit target,in RidgeImpactResult result,bool lethal,MapSight eyes,in RidgeShotLine line)
        {
            // Aim has finished using the serial selection. Borrow it only
            // for this source. The target keeps ResolveVolley's separate
            // stack rows. No writer or later hit can inherit either query.
            var from=eyes.Grid is { } grid ? new MapSight(grid,grid.Selection()) : default;
            var struck=new DisclosureQuery(this,target,eyes);
            var shooter=new DisclosureQuery(this,source,from);
            int targets=0,sources=0;
            for(int seat=0;seat<SeatCount;seat++)
            {
                if(!InPlay(seat) || !struck.Visible(seat)) continue;
                targets|=1<<seat;
                if(shooter.Visible(seat)) sources|=1<<seat;
            }
            // A nearest-face impact can encode a hidden attacker's bearing.
            bool neutral=layout.WorldScale || RidgeDesigns.Added(target.Kind);
            var fact=new BattleEvent
            {
                Source=source.Id,Target=target.Id,X=source.MapX,Y=source.MapY,
                TX=line.TX,TY=line.TY,Damage=result.HullDamage,Lethal=lethal,
                Outcome=CombatRules!=RidgeCombatRules.Original ? result.Outcome : RidgeImpactOutcome.None
            };
            return new Impact(fact,targets,sources,neutral ? target.MapX : line.TX,neutral ? target.MapY : line.TY);
        }

        // A local observer receives an immutable range of value records.
        // Reading a view does not consume another observer's events or reset
        // the high-water mark when the most recent shot ages out.
        private ReportRows<BattleEvent> RidgeEvents(int seat) => recentShots[seat].Snapshot();
    }
}
