#if UNITY_INCLUDE_TESTS
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using MarchPhase=Crossing.RidgeIntent.Phase;

namespace Crossing.Editor
{
    public sealed class RidgeIntentTests
    {
        private static Contact Actor(int id=1,int x=10,int seat=0,long sighting=1) =>
            new Contact { Id=id,Seat=seat,Health=30,Kind=Hull.Worker,Sighting=sighting,
                X=x,Y=20,TargetX=x,TargetY=20 };
        private static DuelView View(params Contact[] units) =>
            new DuelView { Seat=0,Tick=10,Map=Arena.Ridge,Plan=1,Units=units }.PairedView();
        private static Directive March(int id=1,int x=40)=>new Directive(Maneuver.March,id,x,20);
        private static RidgeOrderResult Decision(RidgeOrderStage stage,int id=1,int tick=11,int seat=0) =>
            new RidgeOrderResult(tick,seat,id,stage);
        private static readonly Vector3 Moved=new Vector3(0,0,.2f);
        private static readonly (int X,int Y)[] Compass=
            { (1,0),(0,1),(-1,0),(0,-1),(1,1),(-1,1),(1,-1),(-1,-1) };

        private static RidgeSelection.Target LocalMarchTarget(RidgeMap map,(int X,int Y) near,int spacing,
            Func<int,int,bool> fits)
        {
            foreach(int distance in new[]{4,2,6,8,12})
            foreach(var direction in Compass)
            {
                int x=near.X+direction.X*distance*spacing,y=near.Y+direction.Y*distance*spacing;
                if(!map.Blocked(x,y) && fits(x,y))
                    return new RidgeSelection.Target(RidgeSelection.Subject.Ground,-1,x,y);
            }
            throw new InvalidOperationException($"No local command ground on {map.Code} near {near}.");
        }

        // A delayed HUD hit must not change recipients after a split, a
        // reacquired sighting, a viewer switch or a step back in the replay.
        [Test]
        public void WoodlandScopePinsTheViewerCrewAndSightings()
        {
            var a=Actor(); var b=Actor(2);
            a.Speed=b.Speed=2400;
            var v=View(a,b);
            var ids=new HashSet<int>{2,1};
            var group=new RidgeOrders.WoodlandGroup(v,ids);
            Assert.True(group.Matches(v,ids));
            Assert.AreEqual(1,group.Cutter);
            Assert.False(group.Matches(v,new HashSet<int>{1}));
            Assert.False(group.Matches(View(a,Actor(2,sighting:2)),ids));
            var changed=View(a,b);
            changed.ConfigRevision++;
            Assert.False(group.Matches(changed,ids));
            v.Tick--;
            Assert.False(group.Matches(v,ids));
            v.Tick++;
            v.SwitchPairedViewer(1);
            Assert.False(group.Matches(v,ids));
        }

        [Test]
        public void MarksAndRedrawsNeverAuthorizeAStaleOrHalfCut()
        {
            var hand=Actor(); hand.Speed=2400;
            var ids=new HashSet<int>{hand.Id};
            var v=View(hand);
            var group=new RidgeOrders.WoodlandGroup(v,ids);
            var p=new RidgeOrders.WoodlandPlan(group,RidgeOrders.WoodlandTool.Lane,OrderFlags.None,
                RidgeFelling.MinWidth);
            var start=new RidgeSelection.Target(RidgeSelection.Subject.Ground,-1,hand.X,hand.Y);
            p.Mark(start);
            Assert.False(p.Marked);
            Assert.False(p.Allowed);
            int revision=p.Revision;
            p.Mark(new RidgeSelection.Target(RidgeSelection.Subject.Unit,hand.Id));
            Assert.AreEqual(revision,p.Revision);
            p.Mark(start);
            Assert.True(p.Marked);
            p.Quote(v,ids);
            Assert.False(p.Allowed,"A zero-length lane cannot be sent");
            Assert.IsNotEmpty(p.Reason);
            var prior=new FieldHud.HudTarget(7,1,p.Worker,revision:p.Revision);
            p.Mark(start);
            Assert.False(p.Marked);
            Assert.False(p.Allowed);
            Assert.False(prior.Same(new FieldHud.HudTarget(7,1,p.Worker,revision:p.Revision)));
            var march=new RidgeOrders.WoodlandPlan(group,RidgeOrders.WoodlandTool.March,OrderFlags.None);
            Assert.AreEqual(RidgeFormation.RouteChoice.Fastest,march.Route);
            march.Mark(start);
            Assert.True(march.Marked);
            Assert.False(march.Allowed,"Marking a destination is not a reviewed route");
            CollectionAssert.AreEquivalent(new[]{hand.Id},ids);
        }

        // Stage the selection beside a real grove. A worker-sized lane must
        // not certify a wide vehicle or silently opt into a worker-only cut.
        [Test]
        public void NarrowLaneRequiresExplicitWorkerReviewAndResetsOnRedraw()
        {
            var hand=Actor();
            var vehicle=Actor(2); vehicle.Kind=Hull.Procession;
            var ids=new HashSet<int>{vehicle.Id,hand.Id};
            var v=View(hand,vehicle);
            hand.Speed=v.Config.Speed(hand.Kind,v.Own);
            vehicle.Speed=v.Config.Speed(vehicle.Kind,v.Own);
            var map=v.Layout;
            int narrow=RidgeFelling.GroupWidth(v,new[]{hand.Id});
            for(int i=0;i<map.GroveCount;i++)
            foreach(var body in map.GroveBodies(0,i))
            {
                int x=body.X,y=body.Y+body.Depth,stop=y-Math.Min(body.Depth,RidgeMap.ReliefPitch);
                hand.X=hand.TargetX=x;
                hand.Y=hand.TargetY=y+RidgeSite.Access;
                if(!RidgeConvoy.Fits(map,Hull.Worker,hand.X,hand.Y) ||
                    !RidgeFelling.PreviewLane(v,hand.Id,x,y,x,stop,narrow).Allowed) continue;
                var group=new RidgeOrders.WoodlandGroup(v,ids);
                var p=new RidgeOrders.WoodlandPlan(group,RidgeOrders.WoodlandTool.Lane,OrderFlags.None,
                    RidgeFelling.GroupWidth(v,ids));
                var start=new RidgeSelection.Target(RidgeSelection.Subject.Ground,-1,x,y);
                p.Mark(start);
                p.Mark(new RidgeSelection.Target(RidgeSelection.Subject.Ground,-1,x,stop));
                p.Quote(v,ids);
                Assert.True(p.AutoFit);
                Assert.AreEqual(p.FitWidth(v,ids),p.Width);
                Assert.That(p.Width,Is.InRange(map.Scale.Site(vehicle.Kind).Width,map.Scale.MaximumLaneWidth));
                p.Resize(narrow);
                p.Quote(v,ids);
                Assert.False(p.Allowed || p.CrewOnly || p.AutoFit);
                Assert.AreEqual(vehicle.Id,p.Lane.FirstBlockedId);
                StringAssert.Contains($"#{vehicle.Id}",DuelDesk.LaneScope(v,p));
                int blocked=p.Revision;
                p.CrewOnly=true;
                p.Invalidate();
                Assert.False(p.Allowed);
                p.Quote(v,ids);
                Assert.True(p.Allowed,p.Reason);
                Assert.Greater(p.Revision,blocked);
                Assert.AreEqual(hand.Id,p.Lane.Order.Unit);
                Assert.AreEqual(narrow,RidgeFelling.Width(p.Lane.Order));
                Assert.True(group.Matches(v,ids));
                p.Mark(start);
                Assert.False(p.CrewOnly || p.Marked || p.Allowed);
                p.Resize(0);
                p.Quote(v,ids);
                Assert.True(p.AutoFit);
                Assert.AreEqual(RidgeFelling.GroupWidth(v,ids),p.Width);
                return;
            }
            Assert.Fail("No worker-accessible woodland face on the reference survey.");
        }

        [Test]
        public void CoverDoesNotPromiseInvisibilityOrRevealUnreportedContacts()
        {
            var scout=Actor();
            scout.Kind=Hull.Scout;
            var v=View(scout);
            var ids=new HashSet<int>{scout.Id};
            Assert.AreEqual("",DuelDesk.WoodlandCue(v,ids,0,out int count));
            Assert.AreEqual(0,count);
            StringAssert.Contains("does not guarantee",DuelDesk.WoodlandExposure(scout,RidgeMap.Canopy.Continuous));
            StringAssert.Contains("Open",DuelDesk.WoodlandExposure(scout,RidgeMap.Canopy.Open));
            scout.Jamming=true;
            StringAssert.Contains("bearing",DuelDesk.WoodlandExposure(scout,RidgeMap.Canopy.Patchy));
            scout.Jamming=false;
            scout.FiringAt=991;
            var firing=DuelDesk.WoodlandExposure(scout,RidgeMap.Canopy.Patchy);
            StringAssert.Contains("Firing",firing);
            StringAssert.DoesNotContain("991",firing);
        }

        [Test]
        public void WoodlandRouteSendsOnlyScoutsAfterASeparateSplitChoice()
        {
            // Train actual scouts and use each controller's occupied opening survey.
            var d=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
            var deploy=new Directive(Maneuver.Commit,1);
            Assert.True(d.Apply(0,deploy) && d.Apply(1,deploy));
            d.Step();
            foreach(int seat in new[]{0,1})
            {
                var hq=d.View(seat).Units.Single(u=>u.Seat==seat && u.Kind==Hull.Base);
                Assert.True(d.Apply(seat,new Directive(Maneuver.Train,hq.Id,(int)Hull.Scout)));
            }
            int training=d.Config.Duration(Hull.Scout)+d.Config.DeployTicks+Duel.Rate;
            for(int tick=0;tick<training;tick++) d.Step();
            foreach(int seat in new[]{0,1})
            {
                var v=d.View(seat);
                var worker=v.Units.First(u=>u.Seat==seat && u.Kind==Hull.Worker);
                var scout=v.Units.Single(u=>u.Seat==seat && u.Kind==Hull.Scout);
                var ids=new HashSet<int>{worker.Id,scout.Id};
                var map=v.Layout;
                var target=LocalMarchTarget(map,(worker.X,worker.Y),map.Scale.Gap(Hull.Worker,Hull.Scout),(x,y)=>
                    RidgeConvoy.Fits(map,Hull.Worker,x,y) && RidgeConvoy.Fits(map,Hull.Scout,x,y) &&
                    RidgeConvoy.Plan(map,Hull.Worker,worker.X,worker.Y,x,y)!=null &&
                    RidgeConvoy.Plan(map,Hull.Scout,scout.X,scout.Y,x,y)!=null);
                var g=new RidgeOrders.WoodlandGroup(v,ids);
                var p=new RidgeOrders.WoodlandPlan(g,RidgeOrders.WoodlandTool.March,OrderFlags.Direct);
                p.Mark(target);
                p.Quote(v,ids);
                Assert.True(p.Allowed,p.Reason);
                Assert.True(p.March.CanScout);
                Assert.AreEqual(ids.Count,p.March.Moving);
                var issued=new List<Directive>();
                p.Route=RidgeFormation.RouteChoice.ScoutsAhead;
                p.Invalidate();
                Assert.False(p.Allowed);
                p.Quote(v,ids);
                Assert.True(p.Allowed,p.Reason);
                Assert.AreEqual(1,p.March.Moving);
                Assert.AreEqual(2,ids.Count);
                Assert.AreEqual(0,issued.Count);
                Assert.AreEqual(1,RidgeOrders.Issue(v,ids,p.Request,o=>{issued.Add(o);return true;},route:p.Route));
                Assert.AreEqual(scout.Id,issued[0].Unit);
                Assert.True(DirectiveCodec.RidgeFrame(issued[0],false));
                Assert.AreEqual(0,RidgeOrders.Issue(v,ids,p.Request.WithIntent(OrderFlags.Exact),
                    o=>{issued.Add(o);return true;},route:p.Route));
                Assert.AreEqual(1,issued.Count);
                Assert.True(g.Matches(v,ids));
                Assert.True(d.Apply(seat,issued[0]),"Authority refused the selected scout's order.");
            }
        }

        // The full slot table is the independent oracle. Enumerating Active
        // must visit each occupied slot once, in paint order, across expiry and reuse.
        private static void CheckActive(RidgeIntent intents)
        {
            var actual=intents.Active.GetEnumerator();
            int count=0;
            for(int i=0;i<RidgeIntent.Limit;i++)
            {
                if(intents[i].Sequence==0) continue;
                if(!actual.MoveNext() || actual.Current!=i) Assert.Fail($"Missing or reordered preview slot {i}");
                count++;
            }
            Assert.IsFalse(actual.MoveNext());
            Assert.AreEqual(intents.Count,count);
        }

        [Test]
        public void EveryMobileCanKeepAPreviewWhenAnotherActorChangesItsOrder()
        {
            var units=new Contact[RidgeIntent.Limit];
            for(int i=0;i<units.Length;i++) units[i]=Actor(i+1);
            var view=View(units);
            var intents=new RidgeIntent();
            for(int id=1;id<=units.Length;id++) intents.Submit(view,id,March(id),100,default);
            intents.Submit(view,units.Length+1,March(units.Length,50),101,default);
            Assert.AreEqual(units.Length,intents.Count);
            intents.Decide(1,March(),Decision(RidgeOrderStage.Accepted),102);
            Assert.AreEqual(units.Length-1,intents.Pending);
            intents.Remove(2);
            intents.Submit(view,units.Length+2,March(2),103,default);
            Assert.AreEqual(units.Length,intents.Count);
            Assert.AreEqual(units.Length-1,intents.Pending);
            CheckActive(intents);
            // Leave a hole in every other slot, then a single tail bit.
            // The old sequence must never acknowledge the replacement.
            for(int id=1;id<units.Length;id+=2) intents.Remove(id);
            CheckActive(intents);
            for(int id=2;id<units.Length;id+=2) intents.Remove(id);
            CheckActive(intents);
            Assert.AreEqual(1,intents.Count);
            int last=units.Length-1;
            intents.PaintedSummary(104);
            Assert.AreEqual(104,intents[last].PreviewAt);
            intents.Decide(units.Length,March(units.Length,50),Decision(RidgeOrderStage.Accepted,units.Length),105);
            Assert.AreEqual(1,intents.Pending);
            intents.Decide(units.Length+1,March(units.Length,50),Decision(RidgeOrderStage.Refused,units.Length),106);
            Assert.AreEqual(MarchPhase.Refused,intents[last].Stage);
            Assert.AreEqual(0,intents[last].AcceptedAt);
            intents.Submit(view,units.Length+3,March(),107,default);
            CheckActive(intents);
            intents.Refresh(view,106+RidgeIntent.Lifetime);
            CheckActive(intents);
            Assert.AreEqual(1,intents.Count);
            Assert.AreEqual(0,intents[last].Sequence);
            intents.Clear();
            CheckActive(intents);
            intents.Submit(view,1,March(),108,default);
            CheckActive(intents);
            Assert.AreEqual(0,intents[0].PreviewAt);
            Assert.AreEqual(0,intents[0].DecisionAt);
        }

        private static RidgeRoster DelegatedRoster() => new RidgeRoster(
            new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,sight:1<<1,control:1<<1),
            new RidgeParticipant(1,0,Side.FarShore,RidgeController.Human),
            new RidgeParticipant(2,1,Side.FarShore,RidgeController.Human));

        [Test]
        public void DelegatedClickIssuesAttackAndAppendsWithoutRevealingOrders()
        {
            var roster=DelegatedRoster();
            var rules=RidgeConfig.Standard;
            int limit=RidgeCapacity.MobilePerSeat(roster.Count,RidgeCapacity.Default,rules.SiteLimit);
            Assert.IsTrue(rules.TrySet(RidgeConfig.IndexOf("capacity"),Math.Min(rules.Capacity,limit),out var sized));
            Assert.IsTrue(sized.TrySet(RidgeConfig.IndexOf("fog"),0,out var open));
            var game=new Duel(new RidgeDeployment(roster,RidgeMap.Reference,open));
            for(int seat=0;seat<roster.Count;seat++)
                Assert.IsTrue(game.Apply(seat,new Directive(Maneuver.Commit,1)));
            game.Step();
            var report=game.View(0);
            var lead=report.Units.Find(c=>c.Seat==1 && c.Kind==Hull.Lead)!;
            var foe=report.Units.Find(c=>c.Seat==2 && c.Kind==Hull.Lead)!;
            var selected=new HashSet<int> { lead.Id };
            var target=new RidgeSelection.Target(RidgeSelection.Subject.Unit,foe.Id);
            var attack=RidgeOrders.Resolve(report,selected,target);
            Assert.IsTrue(lead.Damage==0 && lead.Reach==0 && RidgeSelection.CanSelect(report,lead) &&
                attack.Allowed && attack.Action==Maneuver.Attack && attack.Eligible==1);
            Assert.IsTrue(RidgeOrders.Issue(report,selected,attack,d=>game.Apply(report.Seat,d))==1);
            Assert.IsTrue(game.View(lead.Seat).ReportedContact(lead.Id)!.AttackId==foe.Id);
            report=game.View(0);
            var current=report.ReportedContact(lead.Id)!;
            Assert.IsTrue(!RidgeOrders.CanAppend(report,current,
                new Directive(Maneuver.Repair,lead.Id,foe.Id,flags:OrderFlags.Append)));
            bool Append(Directive d)
            {
                if(!RidgeOrders.CanAppend(report,current,d) || !game.Apply(report.Seat,d,out var result)) return false;
                return result.Stage==RidgeOrderStage.Accepted && result.Pending==0;
            }
            Assert.IsTrue(RidgeOrders.Issue(report,selected,attack.WithIntent(OrderFlags.Append),Append)==1);
            var point=new RidgeSelection.Target(RidgeSelection.Subject.Ground,-1,current.X,current.Y);
            var march=RidgeOrders.Resolve(report,selected,point);
            Assert.IsTrue(march.Allowed && march.Action==Maneuver.March &&
                RidgeOrders.Issue(report,selected,march.WithIntent(OrderFlags.Append),Append)==1);
            var owner=game.View(lead.Seat).ReportedContact(lead.Id)!;
            Assert.IsTrue(owner.Orders.Length==2 && owner.Orders[0].Action==Maneuver.Attack &&
                owner.Orders[1].Action==Maneuver.March && game.View(0).ReportedContact(lead.Id)!.Orders.Length==0);
            report.ControlMask&=~(1<<lead.Seat);
            Assert.IsTrue(!RidgeSelection.CanSelect(report,current) &&
                RidgeOrders.Issue(report,selected,attack,_=>true)==0 && RidgeOrders.Issue(report,selected,march,_=>true)==0);
        }

        [Test]
        public void DelegatedSailChecksTheOwnersBerth()
        {
            Assert.IsTrue(RidgeMap.TryRollBoard(68231,false,RidgeConfig.Standard.CoverCount,null,out var chart));
            var map=chart;
            var report=new DuelView { Seat=0,Tick=1,Map=Arena.Ridge }.WithRoster(DelegatedRoster());
            foreach(var edge in map.Coast!.Shores)
            {
                var mid=edge.At(edge.Length/2);
                if(!map.Coast.TryDock(mid.X,mid.Y,out var shore)) continue;
                var berth=shore.Berth;
                var dock=RidgeSiting.Site(map,1,1,Hull.Dock,shore.X,shore.Y,shore.Heading);
                report.Layout=map.WithSites(new[]{dock});
                if(!RidgeFleet.Navigable(report.Layout,berth.X,berth.Y,1) ||
                    RidgeFleet.Navigable(report.Layout,berth.X,berth.Y,0)) continue;
                var ship=new Contact { Id=2,Seat=1,Kind=Hull.Cutter,Health=1,X=shore.Exit.X,Y=shore.Exit.Y };
                var other=new Contact { Id=3,Seat=0,Kind=Hull.Cutter,Health=1,X=shore.Exit.X,Y=shore.Exit.Y };
                report.Units=new[]{ship,other};
                var ids=new HashSet<int> { ship.Id,other.Id };
                var target=new RidgeSelection.Target(RidgeSelection.Subject.Water,-1,berth.X,berth.Y);
                var order=RidgeOrders.Resolve(report,ids,target);
                Assert.IsTrue(order.Eligible==1 && order.Action==Maneuver.March &&
                    RidgeOrders.Issue(report,ids,order,d=>d.Unit==ship.Id)==1);
                return;
            }
            Assert.Fail("No owner-exclusive dock berth on the test survey.");
        }

        [Test]
        public void DelegatedPreviewBelongsToIssuerAndEndsWithGrant()
        {
            var v=View(Actor(seat:1),Actor(2,seat:2)).WithRoster(DelegatedRoster());
            var p=new RidgeIntent();
            p.Submit(v,1,March(),100,default);
            p.Submit(v,2,March(2),100,default);
            Assert.AreEqual(1,p.Count);
            p.Decide(1,March(),Decision(RidgeOrderStage.Accepted,seat:1),101);
            Assert.AreEqual(1,p.Pending);
            p.Decide(1,March(),Decision(RidgeOrderStage.Accepted),102);
            Assert.AreEqual(0,p.Pending);
            CheckActive(p);
            MatchIssue.FlightFrame timing=default;
            v.Solo=true;
            Assert.IsFalse(p.RecordTiming(v,ref timing));
            p.Refresh(v,102);
            Assert.AreEqual(1,p.Count);
            // This unpublished fixture can revoke authority in place.
            v.ControlMask&=~(1<<1);
            p.Refresh(v,103);
            Assert.AreEqual(0,p.Count);
            CheckActive(p);
            v.ControlMask|=1<<1;
            p.Refresh(v,104);
            p.PaintedSummary(105);
            CheckActive(p);
            Assert.AreEqual(0,p[0].Sequence);
            Assert.AreEqual(0,p[0].PreviewAt);
        }

        [Test]
        public void PreviewLifetimeIsCapturedPerOrder()
        {
            var settings=new RidgeLocalSettings(Array.Empty<string>());
            var field=RidgeLocalSettings.Preview;
            Assert.IsTrue(settings.TrySet(field.Key,field.Min));
            var view=View(Actor(),Actor(2));
            var intents=new RidgeIntent();
            intents.Submit(view,1,March(),100,default,settings);
            Assert.IsTrue(settings.TrySet(field.Key,field.Max));
            intents.Submit(view,2,March(2),100,default,settings);
            long shortLife=field.Min*System.Diagnostics.Stopwatch.Frequency/1000;
            intents.Refresh(view,100+shortLife-1);
            Assert.AreEqual(2,intents.Count);
            intents.Refresh(view,100+shortLife);
            Assert.AreEqual(1,intents.Count);
            Assert.AreEqual(2,intents[1].Sequence);
        }

        [Test]
        public void FormationPreferencesAffectNewGesturesAndPreserveExactOrders()
        {
            var d=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
            var deploy=new Directive(Maneuver.Commit,1);
            Assert.IsTrue(d.Apply(0,deploy) && d.Apply(1,deploy));
            d.Step();
            var v=d.View(0);
            var workers=v.Units.Where(u=>u.Seat==v.Seat && u.Kind==Hull.Worker).ToArray();
            Assert.Greater(workers.Length,1);
            var crew=new HashSet<int>(workers.Select(u=>u.Id));
            int pitch=2*RidgeFormation.DefaultPitch;
            var map=v.Layout;
            bool DiamondFits(int x,int y)
            {
                foreach(var (dx,dy) in Compass.Take(4))
                {
                    int tx=x+dx*pitch,ty=y+dy*pitch;
                    if(map.Blocked(tx,ty) || !RidgeConvoy.Fits(map,Hull.Worker,tx,ty)) return false;
                }
                return RidgeConvoy.Fits(map,Hull.Worker,x,y) &&
                    workers.All(u=>RidgeConvoy.Plan(map,u.Kind,u.X,u.Y,x,y)!=null);
            }
            var target=LocalMarchTarget(map,(workers[0].X,workers[0].Y),pitch,DiamondFits);
            var order=RidgeOrders.Resolve(v,crew,target);
            Assert.Greater(order.Eligible,1,order.Hint);
            var prefs=new RidgeLocalSettings(Array.Empty<string>());
            var issued=new List<Directive>();
            RidgeFormation.Preview preview=default;
            int Send(RidgeOrders.Order request)
            {
                issued.Clear();
                return RidgeOrders.Issue(v,crew,request,cmd=>{issued.Add(cmd);return true;},
                    p=>preview=p,preferences:prefs);
            }
            Assert.IsTrue(prefs.TrySet("defaultPitch",pitch));
            Assert.IsTrue(prefs.TrySet("diamondRings",1));
            Assert.Greater(Send(order),1);
            Assert.IsFalse(preview.Regional);
            foreach(var cmd in issued)
            {
                int radius=Math.Abs(cmd.X-target.X)+Math.Abs(cmd.Y-target.Y);
                Assert.IsTrue(radius==0 || radius==prefs.DefaultPitch);
            }
            var issuedBefore=issued.ToArray();
            Assert.IsTrue(prefs.TrySet("regionalMinimum",2));
            Assert.IsTrue(prefs.TrySet("diamondRings",RidgeFormation.DiamondRings));
            Assert.Greater(Send(order),1);
            Assert.IsTrue(preview.Regional);
            Assert.AreEqual(crew.Count,Send(order.WithIntent(OrderFlags.Exact)));
            Assert.IsFalse(preview.Regional);
            foreach(var cmd in issued) Assert.AreEqual((target.X,target.Y),(cmd.X,cmd.Y));
            foreach(var command in issuedBefore) Assert.IsTrue(d.Apply(0,command));
        }

        // The synthetic report isolates the desk's membership and partial-send
        // bookkeeping. ROSTER_TEAMS covers live grants, transport and replay.
        [Test]
        public void DelegatedMarchRetainsTheOddMemberAndTheUnsentSuffix()
        {
            const int half=250;
            var map=RidgeMap.Reference;
            var target=LocalMarchTarget(map,map.Pad(RidgeLayout.HomelandPad(0)),map.Scale.Gap(Hull.Worker,Hull.Worker),
                (x,y)=>RidgeConvoy.Fits(map,Hull.Worker,x,y));
            var rows=new Contact[2*half+1];
            var crew=new HashSet<int>();
            for(int i=0;i<rows.Length;i++)
            {
                var row=Actor(i+1,x:target.X,seat:i%2);
                row.Y=row.TargetY=target.Y;
                rows[i]=row;
                crew.Add(i+1);
            }
            var v=View(rows).WithRoster(DelegatedRoster());
            v.Layout=map;
            var order=RidgeOrders.Resolve(v,crew,target);
            Assert.AreEqual(rows.Length,order.Eligible,order.Hint);
            RidgeFormation.Preview preview=default;
            var sent=new List<int>();
            int Send(int limit)
            {
                sent.Clear();
                return RidgeOrders.Issue(v,crew,order.WithIntent(OrderFlags.Exact),d=>
                {
                    if(sent.Count==limit) return false;
                    sent.Add(d.Unit);
                    return true;
                },p=>preview=p);
            }
            Assert.AreEqual(rows.Length-1,Send(rows.Length-1));
            Assert.AreEqual(rows.Length,preview.Eligible);
            Assert.AreEqual(rows.Length-1,preview.Sent);
            CollectionAssert.AreEqual(new[]{rows.Length},preview.Unsent);
            Assert.AreEqual(rows.Length,Send(rows.Length));
            CollectionAssert.AreEquivalent(crew,sent);
            // Recheck the click against a newer grant before issuing anything.
            v.ControlMask&=~(1<<1);
            Assert.AreEqual(half+1,Send(rows.Length));
            Assert.IsTrue(sent.TrueForAll(id=>rows[id-1].Seat==0));
        }

        [Test]
        public void FormationUsesRealMarchSubmissionsAndAuthoritativeDecisions()
        {
            var d=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
            using var history=d.Record(watch:true);
            var deploy=new Directive(Maneuver.Commit,1);
            Assert.IsTrue(d.Apply(0,deploy) && d.Apply(1,deploy));
            d.Step();
            var v=d.View(0);
            var crew=new HashSet<int>();
            foreach(var u in v.Units)
                if(u.Seat==v.Seat && u.Kind==Hull.Worker) crew.Add(u.Id);
            var p=new RidgeIntent();
            var orders=new List<Directive>();
            int opening=v.Stock;
            // Choose nearby land from the issued survey. A map origin can
            // fall in water or beyond the reach of the starting column.
            Assert.Greater(crew.Count,1);
            var start=v.ReportedContact(System.Linq.Enumerable.Min(crew))!;
            int stride=v.Layout.Scale.Gap(Hull.Worker,Hull.Worker);
            (int X,int Y) destination=default;
            bool found=false;
            foreach(var (dx,dy) in new[]{(1,0),(0,1),(-1,0),(0,-1),(1,1),(-1,1),(1,-1),(-1,-1)})
            {
                int x=start.X+dx*4*stride,y=start.Y+dy*4*stride;
                if(v.Layout.Blocked(x,y) || !RidgeConvoy.Fits(v.Layout,Hull.Worker,x,y) ||
                    RidgeConvoy.Plan(v.Layout,Hull.Worker,start.X,start.Y,x,y)==null) continue;
                destination=(x,y);
                found=true;
                break;
            }
            Assert.IsTrue(found,"No local command destination for the issued crew.");
            int sent=RidgeOrders.Write(v,crew,destination.X,destination.Y,order=>
            {
                orders.Add(order);
                p.Submit(v,orders.Count,order,100,default);
                return true;
            });
            Assert.Greater(sent,1,$"Selected {crew.Count} workers at {start.X},{start.Y} to {destination}");
            Assert.AreEqual(sent,p.Pending);
            Assert.AreEqual(opening,d.View(0).Stock);
            // A held, published report may repeat between socket drains.
            // Use a seat from this exact recording, never a mutable test view.
            RidgeWatch PublishedReports()
            {
                var replay=new RidgeWatch(history.Capture());
                replay.Seek(d.Tick);
                return replay;
            }
            var held=PublishedReports().Observe(0);
            Assert.IsTrue(held.IsPublished && held.Tick==d.Tick && !held.IsAllSeatsObserver);
            p.Refresh(held,101);
            p.Refresh(held,102);
            Assert.AreEqual(sent,p.RefreshVisits);
            // Only the first worker's own marker painted. The summary covers
            // the rest once, without changing that first timestamp.
            p.Painted(0,103);
            p.PaintedSummary(104);
            p.PaintedSummary(105);
            Assert.AreEqual(sent,p.SummaryVisits);
            for(int i=0;i<sent;i++)
            {
                var order=orders[i];
                Assert.AreEqual(Maneuver.March,order.Action);
                Assert.AreEqual(MarchPhase.Pending,p[i].Stage);
                Assert.AreEqual(0,p[i].AcceptedAt);
                p.Painted(i,110);
                Assert.AreEqual(i==0 ? 103 : 104,p[i].PreviewAt);
                Assert.IsTrue(d.Apply(0,order,out var result));
                p.Decide(i+1,order,result,120);
                Assert.AreEqual(MarchPhase.Accepted,p[i].Stage);
            }
            // A decision can arrive before the next published sample.
            p.Refresh(held,121);
            Assert.AreEqual(2*sent,p.RefreshVisits);
            d.Step();
            var reports=PublishedReports();
            held=reports.Observe(0);
            p.Refresh(held,130);
            Assert.AreEqual(3*sent,p.RefreshVisits);
            Assert.AreEqual(0,p.Pending);
            Assert.AreEqual(sent,p.Count);
            Assert.AreEqual(opening,d.View(0).Stock);
            var invalid=March(orders[0].Unit,int.MaxValue);
            p.Submit(held,sent+1,invalid,140,default);
            p.Refresh(held,141);
            Assert.AreEqual(4*sent,p.RefreshVisits);
            Assert.IsFalse(d.Apply(0,invalid,out var refusal));
            p.Decide(sent+1,invalid,refusal,150);
            Assert.AreEqual(sent,p.Count);
            Assert.AreEqual(sent+1,p[0].Sequence);
            Assert.AreEqual(MarchPhase.Refused,p[0].Stage);
            Assert.AreEqual(0,p[0].AcceptedAt);
            p.PaintedSummary(151);
            Assert.AreEqual(sent,p.SummaryVisits);
            Assert.AreEqual(0,p[0].PreviewAt);
            p.Refresh(held,151);
            p.Refresh(held,119+RidgeIntent.Lifetime);
            Assert.AreEqual(5*sent,p.RefreshVisits);
            p.Refresh(held,120+RidgeIntent.Lifetime);
            Assert.AreEqual(1,p.Count);
            Assert.AreEqual(MarchPhase.Refused,p[0].Stage);
            p.Refresh(held,149+RidgeIntent.Lifetime);
            Assert.AreEqual(6*sent,p.RefreshVisits);
            p.Refresh(held,150+RidgeIntent.Lifetime);
            Assert.AreEqual(0,p.Count);
            Assert.AreEqual(6*sent+1,p.RefreshVisits);

            // A cached West preview cannot survive a new East publication
            // at the same tick, even before the first decision or expiry.
            long now=151+RidgeIntent.Lifetime;
            p.Submit(held,sent+2,orders[0],now,default);
            p.Refresh(held,now+1);
            p.Refresh(held,now+2);
            Assert.AreEqual(6*sent+2,p.RefreshVisits);
            Assert.AreEqual(1,p.Pending);
            var other=reports.Observe(1);
            Assert.IsTrue(held.IsPublished && other.IsPublished && held.Tick==other.Tick &&
                held.Seat!=other.Seat && !held.IsAllSeatsObserver && !other.IsAllSeatsObserver);
            p.Refresh(other,now+3);
            Assert.AreEqual(0,p.Count);
            Assert.AreEqual(0,p.Pending);
            Assert.AreEqual(6*sent+3,p.RefreshVisits);
        }

        [Test]
        public void PredictionAcceptanceAndVisibleMovementHaveDifferentClocks()
        {
            var p=new RidgeIntent();
            var v=View(Actor());
            p.Submit(v,1,March(),100,default);
            Assert.AreEqual(0,p[0].AcceptedAt);
            Assert.AreEqual(0,p[0].PreviewAt);
            p.Painted(0,109);
            p.Painted(0,110);
            Assert.AreEqual(109,p[0].PreviewAt);
            Assert.AreEqual(0,p[0].DecisionAt);
            var u=Actor(x:11);
            u.State=Work.Move;
            u.TargetX=35;
            var latest=View(u);
            latest.Tick=11;
            p.Movement(0,latest,u,Moved,true,115);
            Assert.AreEqual(0,p[0].MovementAt);
            p.Decide(1,March(),Decision(RidgeOrderStage.Accepted,tick:12),130);
            p.Refresh(latest,135);
            Assert.AreEqual(MarchPhase.Accepted,p[0].Stage);
            p.Movement(0,latest,u,Moved,true,136);
            Assert.AreEqual(0,p[0].MovementAt);
            latest.Tick=12;
            latest.Paused=true;
            p.Refresh(latest,140);
            p.Movement(0,latest,u,Moved,true,140);
            Assert.AreEqual(0,p[0].MovementAt);
            Assert.AreEqual(0,p.Adjusted);
            latest.Paused=false;
            p.Refresh(latest,150);
            Assert.AreEqual(1,p.Adjusted);
            Assert.AreEqual(35,p[0].X);
            Assert.AreEqual(130,p[0].AcceptedAt);
            p.Movement(0,latest,u,Moved,false,160);
            p.Movement(0,latest,u,new Vector3(0,9,0),true,170);
            Assert.AreEqual(0,p[0].MovementAt);
            p.Movement(0,latest,u,Moved,true,180);
            p.Movement(0,latest,u,Moved,true,190);
            Assert.AreEqual(180,p[0].MovementAt);
            Assert.AreEqual(100,p[0].InputAt);
            Assert.AreEqual(10,v.Units[0].X);
            Assert.AreEqual(35,u.TargetX);
            MatchIssue.FlightFrame sample=default;
            Assert.IsFalse(p.RecordTiming(latest,ref sample));
            latest.Solo=true;
            Assert.IsTrue(p.RecordTiming(latest,ref sample));
            double Milliseconds(int ticks)=>ticks*1000d/System.Diagnostics.Stopwatch.Frequency;
            Assert.AreEqual(1,sample.march);
            Assert.AreEqual(Milliseconds(9),sample.previewMs);
            Assert.AreEqual(Milliseconds(30),sample.acceptanceMs);
            Assert.AreEqual(Milliseconds(80),sample.movementMs);
            Assert.AreEqual(-1d,sample.pointerQueueMs);
            p.Submit(latest,2,March(),200,default,pointerQueueMs:2500);
            p.Decide(2,March(),Decision(RidgeOrderStage.Refused,tick:12),201);
            Assert.IsTrue(p.RecordTiming(latest,ref sample));
            Assert.AreEqual(2,sample.march);
            Assert.AreEqual(2500d,sample.pointerQueueMs);
            Assert.AreEqual(Milliseconds(1),sample.decisionMs);
            Assert.AreEqual(-1d,sample.previewMs);
            Assert.AreEqual(-1d,sample.acceptanceMs);
            Assert.AreEqual(-1d,sample.movementMs);
            latest.Units=new[]{Actor(sighting:2)};
            Assert.IsFalse(p.RecordTiming(latest,ref sample));
            p.Clear();
            Assert.IsFalse(p.RecordTiming(latest,ref sample));
        }

        [Test]
        public void RepeatedReportsFollowTheCurrentDestinationAndIgnoreEarlierMotion()
        {
            var p=new RidgeIntent();
            var previous=Actor();
            previous.State=Work.Move;
            p.Submit(View(previous),1,March(),100,default);
            p.PaintedSummary(101);
            p.PaintedSummary(102);
            Assert.AreEqual(101,p[0].PreviewAt);
            p.Decide(1,March(),Decision(RidgeOrderStage.Accepted),120);
            int tick=11;
            foreach(int target in new[] { 35,35,38,40,40 })
            {
                var moving=Actor(x:tick);
                moving.State=Work.Move;
                moving.TargetX=target;
                var v=View(moving);
                v.Tick=tick++;
                p.Refresh(v,140+tick);
                p.Movement(0,v,moving,Moved,true,145+tick);
                Assert.AreEqual(target,p[0].X);
                Assert.AreEqual(target==40 ? 0 : 1,p.Adjusted);
                Assert.AreEqual(0,p[0].MovementAt);
            }
            p.Refresh(View(Actor()),120+RidgeIntent.Lifetime);
            Assert.AreEqual(0,p.Count);
        }

        [Test]
        public void RefusalAndQueuedLegNeverBorrowMovementOrLatePreview()
        {
            var p=new RidgeIntent();
            var v=View(Actor(),Actor(2));
            p.Submit(v,1,March(),100,default);
            var next=new Directive(Maneuver.March,2,40,20,flags:OrderFlags.Append);
            p.Submit(v,2,next,101,default);
            var accepted=Decision(RidgeOrderStage.Accepted);
            p.Decide(2,March(),accepted,105);
            p.Decide(1,March(),Decision(RidgeOrderStage.Accepted,seat:1),105);
            p.Decide(1,March(),Decision(RidgeOrderStage.Accepted,id:2),105);
            p.Decide(1,March(x:50),accepted,105);
            p.Decide(1,March(),Decision(RidgeOrderStage.Reserved),105);
            Assert.AreEqual(2,p.Pending);
            p.Decide(1,March(),Decision(RidgeOrderStage.Refused),106);
            p.Decide(1,March(),accepted,107);
            p.Decide(2,next,Decision(RidgeOrderStage.Queued,2),108);
            Assert.AreEqual(MarchPhase.Refused,p[0].Stage);
            Assert.AreEqual(0,p[0].AcceptedAt);
            Assert.AreEqual(MarchPhase.Queued,p[1].Stage);
            Assert.AreEqual(108,p[1].AcceptedAt);
            var fresh=View(Actor(x:40),Actor(2,40));
            fresh.Tick=11;
            p.Refresh(fresh,109);
            for(int i=0;i<2;i++)
            {
                p.Painted(i,110);
                p.Movement(i,fresh,fresh.Units[i],Moved,true,112);
                Assert.AreEqual(0,p[i].PreviewAt);
                Assert.AreEqual(0,p[i].MovementAt);
            }
        }

        [Test]
        public void MissingDeadForeignAndReacquiredContactsCannotCarryIntent()
        {
            var p=new RidgeIntent();
            var dead=Actor(3);
            dead.Health=0;
            var v=View(Actor(),Actor(2,seat:1),dead);
            p.Submit(v,1,new Directive(Maneuver.Train,1,(int)Hull.Worker),100,default);
            for(int id=2;id<=4;id++) p.Submit(v,id,March(id),100,default);
            Assert.AreEqual(0,p.Count);
            foreach(var changed in new[] { View(),View(Actor(seat:1)),View(Actor(sighting:2)),
                new DuelView { Seat=1,Tick=10,Units=v.Units }.PairedView(),
                new DuelView { Tick=9,Units=v.Units }.PairedView(),new DuelView { Tick=11,Winner=1,Units=v.Units }.PairedView() })
            {
                p.Submit(v,5,March(),110,default);
                Assert.AreEqual(1,p.Count);
                p.Refresh(changed,120);
                p.Refresh(v,130);
                Assert.AreEqual(0,p.Count);
            }
        }

        [Test]
        public void LargeBatchesSupersessionTimeoutAndLinkResetAreBounded()
        {
            const int total=RidgeIntent.Limit+1;
            var units=new Contact[total];
            for(int i=0;i<total;i++) units[i]=Actor(i+1);
            var v=View(units);
            var p=new RidgeIntent();
            for(int id=1;id<=total;id++) p.Submit(v,id,March(id),100,default);
            Assert.AreEqual(RidgeIntent.Limit,p.Count);
            CheckActive(p);
            Assert.AreEqual(total,p[0].Start.Id);
            Assert.AreEqual(p.Count,p.Pending);
            p.Decide(1,March(),Decision(RidgeOrderStage.Accepted),110);
            p.Submit(v,total+1,March(total,50),111,default);
            p.Decide(total,March(total),Decision(RidgeOrderStage.Accepted,total),112);
            Assert.AreEqual(p.Count,p.Pending);
            p.Remove(total);
            Assert.AreEqual(p.Count,p.Pending);
            v.Paused=true;
            p.Refresh(v,100+RidgeIntent.Lifetime);
            Assert.AreEqual(0,p.Count);
            CheckActive(p);
            p.Decide(total-1,March(total-1),Decision(RidgeOrderStage.Accepted,total-1),101+RidgeIntent.Lifetime);
            Assert.AreEqual(0,p.Count);
            for(int id=1;id<=total;id++) p.Submit(v,id,March(id),200,default);
            Assert.AreEqual(RidgeIntent.Limit,p.Count);
            p.Clear();
            Assert.AreEqual(0,p.Pending);
            CheckActive(p);
            for(int i=0;i<RidgeIntent.Limit;i++) Assert.AreEqual(0,p[i].Sequence);
            p.Submit(v,1,March(),300,default);
            Assert.AreEqual(1,p.Count);
            Assert.AreEqual(0,p[0].PreviewAt);
            p.Decide(1,March(),Decision(RidgeOrderStage.Accepted),300+RidgeIntent.Lifetime);
            Assert.AreEqual(0,p.Count);
        }
    }
}
#endif
