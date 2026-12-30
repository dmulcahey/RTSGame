#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Button=Crossing.RidgeInputAcquisition.Button;
using Chord=Crossing.RidgeInputAcquisition.Chord;

namespace Crossing.Editor
{
    public static class RidgeInputAcquisitionTests
    {
        private static void Require(bool ok,string what)
        {
            if (!ok) throw new InvalidOperationException("Ridge input failed at "+what);
        }

        // Protect the desk's active status across selection changes and delayed
        // replies. Keep malformed and staged replies separate from real orders.
        private static void MoveReceipts()
        {
            var v=new DuelView { Seat=0,Tick=10,Map=Arena.Ridge,Plan=1,Units=new[]
            {
                new Contact { Id=5,Seat=0,Health=30,Kind=Hull.Worker },
                new Contact { Id=7,Seat=0,Health=30,Kind=Hull.Worker },
                new Contact { Id=9,Seat=0,Health=30,Kind=Hull.Worker }
            }}.PairedView();
            var point=new RidgeSelection.Target(RidgeSelection.Subject.Ground,-1,10,20);
            RidgeOrders.Order Order(int n) => new RidgeOrders.Order(point,Maneuver.March,10,20,n,"");
            const long first=12;
            string message="Move requested";
            DuelDesk.MoveRequest Bind(int n) => DuelDesk.MoveRequest.Bind(v,Order(n),first-1,first-1+n,n,n,5,message)!;
            var request=Bind(1);
            void Reply(long seq,int id,RidgeOrderStage stage,int issuer=0)
            {
                var result=new RidgeOrderResult(11,issuer,id,stage,stage==RidgeOrderStage.Refused ?
                    RidgeReason.Route : RidgeReason.None);
                request.Observe(seq,new Directive(Maneuver.March,id,10,20),result,ref message);
            }
            Require(request.Pending(0)=="Move pending   ·   Worker #5" && request.Pending(1)==null,"seat-scoped pending move");
            Reply(first,5,RidgeOrderStage.Accepted,1);
            Require(request.Answer(0,first)==null && message.Length!=0,"other seat accepted move");
            Reply(first,5,RidgeOrderStage.Accepted);
            Require(request.Answer(0,first)=="Move accepted   ·   Worker #5" && message=="" &&
                request.Answer(1,first)==null && request.Pending(0)==null,"wrong actor or stale request");
            message="Move requested";
            request=Bind(3);
            message="Order cancelled";
            Reply(first,5,RidgeOrderStage.Accepted);
            Reply(first,5,RidgeOrderStage.Accepted);
            Require(request.Pending(0)=="Move   ·   1/3 accepted   ·   2 pending","duplicate decision or premature completion");
            Reply(first+1,7,RidgeOrderStage.Refused);
            Reply(first+2,9,RidgeOrderStage.Queued);
            Require(request.Answer(0,first+1)=="Move   ·   1/3 accepted   ·   1 queued   ·   1 refused" &&
                message=="Order cancelled" && request.Answer(0,first-1)==null,"mixed move outcomes or displaced cancellation");
            request=Bind(2);
            Reply(first,5,RidgeOrderStage.Accepted);
            Reply(first+1,7,RidgeOrderStage.Accepted);
            Require(request.Answer(0,first+1)=="Move   ·   2/2 accepted","complete formation receipt");
            request=Bind(1);
            Reply(first,7,RidgeOrderStage.Accepted);
            Require(request.Answer(0,first)==null,"wrong single recipient");
            request=Bind(3);
            Reply(first+1,7,RidgeOrderStage.Accepted);
            Require(request.Answer(0,first)==null && request.Answer(0,first+1)==null &&
                request.Pending(0)==null,"missing decision");
            message="Move requested";
            request=Bind(1);
            message=new string(message.ToCharArray());
            Reply(first,5,RidgeOrderStage.Queued);
            Require(request.Answer(0,first)=="Move queued   ·   Worker #5" && message=="Move requested",
                "new notice with repeated wording");
            Require(DuelDesk.MoveRequest.Bind(v,Order(2),0,1,1,2,5,message)?.Pending(0)==
                "Move   ·   0/2 accepted   ·   1 pending   ·   Worker #5   ·   1 unsent",
                "single recipient ID looked like a formation count after a partial send");
            Require(DuelDesk.MoveRequest.Bind(v,Order(3),0,2,2,3,5,message)?.Pending(0)?.Contains("1 unsent")==true,
                "partial send");
            Require(DuelDesk.MoveRequest.Bind(v,Order(2),0,2,2,3,5,message)?.Pending(0)?.Contains("1 ineligible")==true,
                "ineligible selection");
            Require(DuelDesk.MoveRequest.Bind(v,Order(2),0,1,2,3,5,message)==null,"missing submission");
            v.Paused=true;
            Require(DuelDesk.MoveRequest.Bind(v,Order(1),0,1,1,1,5,message)==null,"planned move counted as live");
            MoveFeedback();
        }

        // A stale seat report can permit a send just as the last queue slot
        // fills. Use the real sender and host for that race, then reselect
        // before each reply. No sockets, wall-clock sleeps or GUI are needed.
        private static void MoveFeedback()
        {
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
            using var recording=game.Record(watch:true);
            var deploy=new Directive(Maneuver.Commit,1);
            Require(game.Apply(0,deploy) && game.Apply(1,deploy),"receipt deployment");
            game.Step();
            var v=game.View(0);
            var workers=new List<int>();
            foreach (var actor in v.Units)
                if (actor.Seat==v.Seat && actor.Kind==Hull.Worker) workers.Add(actor.Id);
            Require(workers.Count>=3,"receipt crew");
            workers.Sort(); // Exact moves submit in ID order, regardless of report order.
            int first=workers[0],second=workers[1],other=workers[2];
            // No tick passes before the guard uses the same point. Keep one
            // unoccupied destination reachable on this seat's actual ground.
            var map=v.Layout;
            var lead=v.ReportedContact(first)!;
            var guard=v.Units.Find(u=>u.Seat==v.Seat && u.Kind==Hull.Patrol)!;
            var movers=new[]{lead,v.ReportedContact(second)!,v.ReportedContact(other)!,guard};
            bool Reachable(int x,int y)
            {
                foreach(var u in v.Units)
                {
                    if(!RidgeStats.Mobile(u.Kind)) continue;
                    long gap=Math.Max(map.Scale.Gap(u.Kind,Hull.Worker),map.Scale.Gap(u.Kind,guard.Kind));
                    long dx=(long)x-u.X,dy=(long)y-u.Y;
                    if(dx*dx+dy*dy<gap*gap) return false;
                }
                foreach(var u in movers)
                    if(!RidgeConvoy.Fits(map,u.Kind,x,y) ||
                        RidgeConvoy.Plan(map,u.Kind,u.X,u.Y,x,y)==null) return false;
                return true;
            }
            var target=RidgeEditorViews.LocalMarchTarget(map,(lead.X,lead.Y),
                map.Scale.Gap(lead.Kind,lead.Kind),Reachable);
            var selected=new HashSet<int>();
            var sent=new List<Directive>();
            var journal=new DuelDesk.OrderJournal();
            string message="";
            void Send(int limit,params int[] crew)
            {
                selected.Clear();
                selected.UnionWith(crew);
                var intent=RidgeOrders.Resolve(v,selected,target).WithIntent(OrderFlags.Append|OrderFlags.Exact);
                Require(intent.Action==Maneuver.March && intent.Eligible==crew.Length,"resolved move");
                long before=journal.Submitted;
                int count=RidgeOrders.Issue(v,selected,intent,d=>
                {
                    if (sent.Count-before==limit) return false;
                    sent.Add(d);
                    journal.Submit(sent.Count,d,sent.Count);
                    return true;
                },_=>{});
                Require(count==limit && sent.Count==before+count,"duplicate or missing move");
                message=$"Move requested   ·   {count} ordered";
                journal.BindMoveRequest(v,intent,before,count,selected.Count,message);
                selected.Clear();
                selected.Add(other);
            }
            // The link's envelope constructor is internal. Wrap the unedited
            // authority result with the original directive from this send.
            OrderReceipt Envelope(int seq,RidgeOrderResult result)=>(OrderReceipt)Activator.CreateInstance(
                typeof(OrderReceipt),System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,
                null,new object[] { (long)seq,sent[seq-1],(long)seq,result },null)!;
            void Decide(int seq,int unit,RidgeOrderStage expected,float now)
            {
                var d=sent[seq-1];
                Require(d.Unit==unit && d.X==target.X && d.Y==target.Y &&
                    d.Flags==(OrderFlags.Append|OrderFlags.Exact),"recipient, target or queue changed");
                bool ok=game.Apply(v.Seat,d,out var result);
                Require(ok==(expected!=RidgeOrderStage.Refused) && result.Stage==expected &&
                    result.Unit==unit && result.Seat==v.Seat,"wrong authority decision");
                var receipt=Envelope(seq,result);
                if(seq==1) Require(!journal.ReceiveOrder(game.View(1),receipt,now,ref message,out _) &&
                    journal.Count==0 && journal.Decided==0,"foreign seat consumed the decision");
                Require(journal.ReceiveOrder(v,receipt,now,ref message,out long at) && at==seq &&
                    !journal.ReceiveOrder(v,receipt,now,ref message,out _) && journal.Count==seq,
                    "receipt admission or duplicate history");
                Require(selected.SetEquals(new[]{other}),"receipt changed selection");
            }
            (string Top,string Bottom) Paint(float now,string? preview=null)
            {
                var summary=journal.OrderLine(v,now,0,0,out string remedy,out _,out _);
                Require(summary!=null,"receipt missing");
                return DuelDesk.OrderRows(summary!,remedy,preview,null,"Select a worker",remedy.Length!=0);
            }
            var move=new Directive(Maneuver.March,first,target.X,target.Y,flags:OrderFlags.Append|OrderFlags.Exact);
            Require(game.Apply(v.Seat,new Directive(Maneuver.March,first,target.X,target.Y),out var opening) &&
                opening.Stage==RidgeOrderStage.Accepted,"opening move");
            var hq=v.Units.Find(u=>u.Seat==v.Seat && u.Kind==Hull.Base)!;
            var occupied=new RidgeSelection.Target(RidgeSelection.Subject.Ground,-1,hq.X,hq.Y);
            Require(!RidgeOrders.Resolve(v,new[]{first},occupied).Allowed &&
                !game.Apply(v.Seat,new Directive(Maneuver.March,first,hq.X,hq.Y),out var denied) &&
                denied.Stage==RidgeOrderStage.Refused,"occupied headquarters admitted a move");
            var active=game.View(v.Seat).ReportedContact(first)!;
            Require(active.State==Work.Move && active.TargetX==target.X && active.TargetY==target.Y &&
                active.Orders.Length==0,"refused replacement changed the active move");
            for (int i=0;i<DirectiveCodec.QueueLimit;i++) Require(game.Apply(0,move),"fill route");
            Send(1,first);
            Decide(1,first,RidgeOrderStage.Refused,1);
            var rejected=Paint(1,"Choose a site");
            Require(rejected.Top.Contains("Exact move refused") && rejected.Top.Contains($"Worker #{first}") &&
                rejected.Top.Contains("Route queue full") && rejected.Bottom=="Choose a site","preview hid refusal");
            Require(!rejected.Top.Contains($"Unit #{first}"),"single refusal repeated its recipient");
            Require(game.Apply(0,new Directive(Maneuver.Stop,first)),"clear route");
            Send(1,first);
            Require(Paint(2).Top.Contains("Exact move pending"),"retry hidden during submission");
            Decide(2,first,RidgeOrderStage.Accepted,2);
            var retry=Paint(2,"Choose a target");
            Require(retry.Top==$"Exact move accepted   ·   Worker #{first}" && retry.Bottom=="Choose a target" &&
                message=="" && journal.Receipts[0].Result.Stage==RidgeOrderStage.Refused &&
                journal.Receipts[1].Result.Stage==RidgeOrderStage.Accepted,"stale refusal after recovery");
            Require(journal.OrderLine(v,5,0,0,out _,out _,out _)==null,"recovered warning returned");
            for (int i=0;i<DirectiveCodec.QueueLimit;i++) Require(game.Apply(0,move),"refill route");
            Send(2,first,second,other);
            int refused=sent[2].Unit==first ? 3 : 4;
            for (int seq=3;seq<=4;seq++)
                Decide(seq,sent[seq-1].Unit,seq==refused ? RidgeOrderStage.Refused : RidgeOrderStage.Accepted,6);
            var partial=Paint(6,"Choose a site");
            Require(partial.Top.Contains("1/3 accepted") && partial.Top.Contains("1 refused") &&
                partial.Top.Contains("1 unsent") && partial.Top.Contains($"Unit #{first}") &&
                partial.Bottom=="Choose a site","partial send or reselected denominator");
            Send(1,second);
            Decide(5,second,RidgeOrderStage.Queued,7);
            var unrelated=Paint(7);
            Require(unrelated.Top.Contains("queued") && unrelated.Top.Contains($"Worker #{second}") &&
                unrelated.Bottom.Contains("Earlier") && unrelated.Bottom.Contains($"unit #{first}") &&
                unrelated.Bottom.Contains("Refused"),"unrelated success dismissed warning");
            Require(journal.Count==sent.Count && journal.Decided==sent.Count && journal.Issued.Count==0 &&
                journal.Receipts[refused-1].Result.Reason==RidgeReason.QueueFull &&
                game.View(0).ReportedContact(first)!.Orders.Length==DirectiveCodec.QueueLimit &&
                game.View(0).ReportedContact(second)!.Orders.Length==1,"history or owner queue changed");
            // A second gesture can be issued before either decision arrives.
            // The first warning must not erase the second request or its answer.
            Send(1,first);
            Send(1,second);
            string fresh=message;
            Decide(6,first,RidgeOrderStage.Refused,8);
            var waiting=Paint(8);
            Require(ReferenceEquals(message,fresh) && waiting.Top.Contains($"pending   ·   Worker #{second}") &&
                waiting.Bottom.Contains("Earlier #6"),"delayed refusal stole a newer submission");
            Decide(7,second,RidgeOrderStage.Queued,9);
            Require(message=="" && Paint(9).Top.Contains($"queued   ·   Worker #{second}") &&
                journal.OrderLine(game.View(1),9,0,0,out _,out _,out _)==null,"stale answer or foreign seat");
            journal.Clear();
            Require(journal.Count==0 && journal.Submitted==0 &&
                journal.OrderLine(v,7,0,0,out _,out _,out _)==null,"closed link leaked an outcome");
            SparseOrders(game,game.View(0),first,target);
        }

        // The previous full strip consumed the whole lane. Reuse this
        // deployment and ground target, staging just the pointer pixel.
        // The desk submits hits, the ordinary resolver and host own orders.
        private static void SparseOrders(Duel game,DuelView v,int worker,RidgeSelection.Target target)
        {
            var guard=v.Units.Find(u=>u.Seat==v.Seat && u.Kind==Hull.Patrol)!;
            var owner=new GameObject("Operation palette hit test");
            owner.SetActive(false);
            try
            {
                var desk=owner.AddComponent<DuelDesk>();
                const int w=1920,h=1080;
                var hud=desk.InspectPalette(v,guard.Id,w,h);
                var hits=new List<FieldHud.HitKey>();
                hud.SaveHits(hits);
                Require(hits.Count==4,"unexpected operations hit list");
                var operations=hits[2].Pixels;
                var stop=hits[3].Pixels;
                var gap=(operations.max+stop.min)*.5f;
                Require(operations==hits[0].Pixels && stop==hits[1].Pixels &&
                    !hud.Hit(gap,false) && !hud.Hit(gap,true) &&
                    !hud.Hit(operations.max+new Vector2(.5f,-1),false) &&
                    !hud.Hit(stop.min+new Vector2(-.5f,1),false) &&
                    hud.Hit(operations.max-Vector2.one*.5f,false) && hud.Hit(stop.min+Vector2.one*.5f,false),
                    "operation gutter swallowed the field or released a control pixel");
                Require(hud.Traverse(1) && hud.Highlight(hits[2].Box) &&
                    hud.Traverse(1) && hud.Highlight(hits[3].Box),"operation focus or stop displaced");
                desk.InspectPalette(v,worker,w,h);
                Require(hud.Hit(gap,false) && !hud.SameHit(hits,gap),"stale field click reached construction");
                desk.InspectPalette(v,guard.Id,w,h);
                var selection=new HashSet<int>{guard.Id};
                int sent=0;
                bool March(Vector2 pointer)
                {
                    if(hud.Hit(pointer,false)) return false;
                    var intent=RidgeOrders.Resolve(v,selection,target);
                    return RidgeOrders.Issue(v,selection,intent,d=>
                    {
                        sent++;
                        return d.Action==Maneuver.March && d.Unit==guard.Id && d.X==target.X && d.Y==target.Y &&
                            game.Apply(v.Seat,d,out var result) && result.Stage==RidgeOrderStage.Accepted;
                    })==1;
                }
                Require(!March(operations.center) && !March(stop.center) && March(gap) && sent==1,
                    "guard order intercepted, duplicated or misdirected");
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        private sealed class Orders : FieldHud.IOrders
        {
            internal int Count;
            internal Directive Last;
            public void Issue(Directive order) { Count++; Last=order; }
        }

        // A visible plate intercepted actions in design points. At 720p its
        // last painted row reached the world. The first outside pixel must
        // remain clear and a retired press must not activate a new neighbor.
        private static void PhysicalEdges()
        {
            var hud=new FieldHud();
            var saved=new List<FieldHud.HitKey>();
            var plate=new Rect(360,642,800,152);
            int calls=0;
            var receiver=new Orders();
            var directive=new Directive(Maneuver.March,1);
            foreach (var (w,h) in new[]{(1280,720),(1440,810),(1920,1080),(2560,1440),(3440,1440),(3840,2160)})
            {
                float scale=FieldHud.LayoutScale(w,h);
                float left=Mathf.Round(360*scale), top=Mathf.Round(642*scale);
                float right=Mathf.Round(1160*scale), bottom=Mathf.Round(794*scale);
                var edge=new Vector2(left+12,bottom-1);
                var outside=new Vector2(left+12,bottom);
                if(w==1280)
                {
                    float oldBottom=top+Mathf.Ceil(plate.height*scale);
                    Require(oldBottom==707 && bottom==oldBottom-1 &&
                        !plate.Contains(outside/scale),"Missing 720p hit leak control");
                }
                hud.BeginLayout(w,h,edge);
                hud.Block(plate,()=>calls++);
                Require(hud.Hit(edge,false) && hud.Hit(new Vector2(right-1,top),false) &&
                    !hud.Hit(outside,true) && !hud.Hit(new Vector2(right,top),true) &&
                    !hud.Hit(new Vector2(left-1,top),true) && !hud.Hit(new Vector2(left,top-1),true) &&
                    hud.Over(plate) && hud.Traverse(1) && hud.Activate() && calls==1,"Paint and activation disagree");
                calls=0;
                hud.BeginLayout(w,h,outside);
                hud.OrderHit(plate,receiver,directive);
                saved.Clear();
                hud.SaveHits(saved);
                Require(hud.SameHit(saved,edge) && !hud.Over(plate) && hud.Hit(edge,false) && !hud.Hit(outside,false),
                    "Prior order lost its painted edge");
                hud.BeginLayout(w,h,outside);
                hud.Block(new Rect(plate.x,plate.yMax,plate.width,plate.height));
                Require(!hud.SameHit(saved,edge),"Retired order crossed the edge");
            }
        }

        // Client only. Keep the first press local to the tactical surface. An
        // inspector press and the tail of a discarded drag must do nothing.
        private static void TacticalControls()
        {
            var lens=new Rect(40,30,800,540);
            bool Wake(int display,Vector2 point,Button before,Button after) =>
                DuelDesk.WakeTactical(new RidgeInputAcquisition.Edge(1,2,point,display,1,before,after,Chord.None,1),0,lens);
            Require(Wake(0,lens.center,Button.None,Button.Right) && Wake(0,lens.min,Button.None,Button.Left) &&
                !Wake(1,lens.center,Button.None,Button.Left) && !Wake(0,lens.max,Button.None,Button.Right) &&
                !Wake(0,lens.center,Button.Left,Button.None),"Clean view captured an invalid wake edge");
            var pref=new RidgeBindings();
            string root=System.IO.Path.Combine(System.IO.Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            var dir=System.IO.Directory.CreateDirectory(root);
            try
            {
                pref.Load(root);
                Require(!pref.KeyHints && !pref.QuietAttacks,"Tactical preferences default");
                Require(pref.Key(RidgeKey.Focus)==KeyCode.Space && pref.Key(RidgeKey.Play)==KeyCode.Space &&
                    !pref.Assign(RidgeKey.Urgent,KeyCode.Space) &&
                    !pref.Assign(RidgeKey.NextIncident,pref.Key(RidgeKey.ReturnView)) &&
                    !pref.Assign(RidgeKey.Acknowledge,KeyCode.Alpha4),
                    "An incident binding replaced Follow, another field action or a player group");
                string config=System.IO.Path.Combine(root,"RidgeControls.v1");
                pref.Save();
                string plain=System.IO.File.ReadAllText(config);
                System.IO.File.WriteAllText(config,plain+"AttackMove=PageUp\n");
                pref.Load(root);
                Require(pref.Key(RidgeKey.AttackMove)==KeyCode.PageUp &&
                    pref.Key(RidgeKey.Urgent)!=KeyCode.PageUp && pref.Status=="",
                    "A new incident key destroyed a saved explicit attack shortcut");
                pref.Save();
                var fallback=pref.Key(RidgeKey.Urgent);
                pref.Load(root);
                Require(pref.Key(RidgeKey.Urgent)==fallback && pref.Key(RidgeKey.AttackMove)==KeyCode.PageUp,
                    "Resolved field key conflict did not survive local save");
                pref.Reset();
                pref.KeyHints=true;
                pref.QuietAttacks=true;
                pref.Motion=75;
                pref.TextSize=130;
                pref.Save();
                pref.Load(root);
                Require(pref.KeyHints && pref.QuietAttacks && pref.Motion==75 && pref.TextSize==130,"Tactical preference did not survive");
                var file=dir.GetFiles()[0].FullName;
                string valid=System.IO.File.ReadAllText(file);
                foreach(string invalid in new[]{valid+"KeyHints=False\n",valid.Replace("KeyHints=True","KeyHints=2"),
                    valid+"QuietAttacks=False\n",valid.Replace("QuietAttacks=True","QuietAttacks=2")})
                {
                    System.IO.File.WriteAllText(file,invalid);
                    pref.Load(root);
                    Require(!pref.KeyHints && !pref.QuietAttacks && pref.Motion==100 && pref.TextSize==100 && pref.Status.Length>0,
                        "Malformed tactical preferences partly applied");
                }
                pref.Save();
                pref.Load(root);
                Require(!pref.KeyHints && !pref.QuietAttacks && pref.Status=="","Default tactical settings");
            }
            finally { dir.Delete(true); }
        }

        // Reuse the submitted motion fixture. Drive the same presentation
        // switch and dispatch as the live desk without registering a device.
        // Stage each targeting mode solely to detect an invalid activation.
        internal static void TacticalWake(RidgeField field,DuelView report,Action<double> publish)
        {
            var owner=new GameObject("Tactical return input");
            owner.SetActive(false);
            var desk=owner.AddComponent<DuelDesk>();
            try { desk.CheckTacticalWake(field,report,publish,Require); }
            finally
            {
                UnityEngine.Object.DestroyImmediate(owner);
            }
        }

        // Repaint the same slot between event creation and delivery. This
        // exercises real HUD hit ordering with no GUI or render dependency.
        private static void RepaintedOrders()
        {
            var hud=new FieldHud();
            var saved=new List<FieldHud.HitKey>();
            var orders=new Orders();
            var slot=new Rect(30,336,258,28);
            const int width=720,height=405,host=17,a=3,b=4;
            var mouse=slot.center*FieldHud.LayoutScale(width,height);
            void Begin() => hud.BeginLayout(width,height,mouse);
            void Remember()
            {
                saved.Clear();
                hud.SaveHits(saved);
            }
            void Show(Directive order)
            {
                Begin();
                hud.OrderHit(slot,orders,order);
            }
            bool Deliver() => hud.SameHit(saved,mouse) && hud.Hit(mouse,true);

            Action Release(int id) => ()=>orders.Issue(new Directive(Maneuver.Evacuate,host,id));
            var first=Release(a);
            var next=Release(b);
            Require(first.Method==next.Method && !ReferenceEquals(first.Target,next.Target),"closure control");
            Begin();
            hud.Block(slot,first);
            Remember();
            Require(hud.Traverse(1),"unproved callback focus");
            Begin();
            hud.Block(slot,next);
            Require(!Deliver() && !hud.Activate() && orders.Count==0,"unproved callback rebound");

            var release=new Directive(Maneuver.Evacuate,host,a);
            Show(release);
            Remember();
            Require(hud.Traverse(1),"resident focus");
            Show(new Directive(Maneuver.Evacuate,host,b));
            Require(!Deliver() && !hud.Activate(),"resident replaced in focused or delayed slot");
            Show(new Directive(Maneuver.Evacuate,host+1,a));
            Require(!Deliver(),"resident moved to another host");
            Show(release);
            Require(Deliver() && orders.Count==1 && orders.Last.Action==Maneuver.Evacuate &&
                orders.Last.Unit==host && orders.Last.X==a,"stable resident release");
            hud.Block(slot);
            Require(!Deliver(),"covered resident control");
            var board=new Directive(Maneuver.Shelter,a,host);
            Show(board);
            Remember();
            Show(new Directive(Maneuver.Shelter,b,host));
            Require(!Deliver(),"different boarding crew");
            Show(new Directive(Maneuver.Shelter,a,host+1));
            Require(!Deliver(),"different boarding site");
            Show(board);
            Require(Deliver() && orders.Count==2,"stable boarding order");
            var hold=new Directive(Maneuver.HoldPost,host,1);
            Show(hold);
            Remember();
            Show(new Directive(Maneuver.HoldPost,host,0));
            Require(!Deliver(),"inverted hold order");
            Show(new Directive(Maneuver.HoldPost,host+1,1));
            Require(!Deliver(),"different hold site");
            Show(hold);
            Require(Deliver() && orders.Count==3,"stable hold order");
        }

        private static void RepaintedChoices()
        {
            var hud=new FieldHud { LayoutOnly=true };
            var saved=new List<FieldHud.HitKey>();
            var slot=new Rect(29,212,542,48);
            var mouse=slot.center*FieldHud.LayoutScale(720,405);
            const int lab=7,project=2,other=8;
            int issued=0;
            void Paint(FieldHud.HudTarget binding,int actor)
            {
                hud.BeginLayout(720,405,mouse);
                hud.Block(slot,()=>issued=actor,binding);
            }
            void Check(FieldHud.HudTarget shown,FieldHud.HudTarget current,bool valid)
            {
                issued=0;
                Paint(shown,lab);
                saved.Clear();
                hud.SaveHits(saved);
                Require(hud.Traverse(1),"choice focus");
                Paint(current,valid ? lab : other);
                hud.DrawFocus();
                Require(hud.Browsing==valid,"repaint retained wrong choice");
                Require(hud.SameHit(saved,mouse)==valid && hud.Activate()==valid &&
                    issued==(valid ? lab : 0),"keyboard and delayed target identity");
            }
            var research=new FieldHud.HudTarget(lab,project,revision:4,sighting:9);
            Check(research,new FieldHud.HudTarget(lab,project,revision:4,sighting:9),true);
            Check(research,new FieldHud.HudTarget(other,project,revision:4,sighting:9),false);
            Check(research,new FieldHud.HudTarget(lab,project+1,revision:4,sighting:9),false);
            Check(research,new FieldHud.HudTarget(lab,project,revision:4,sighting:10),false);
            var production=new FieldHud.HudTarget(lab,(int)Hull.Worker,other,(int)Maneuver.Train,4);
            Check(production,production,true);
            Check(production,new FieldHud.HudTarget(lab,(int)Hull.Worker,other+1,(int)Maneuver.Train,4),false);
            Check(production,new FieldHud.HudTarget(lab,(int)Hull.Worker,other,(int)Maneuver.Build,4),false);
            var inset=new FieldHud.HudTarget(0,0,123,1,4);
            Check(inset,inset,true);
            Check(inset,new FieldHud.HudTarget(0,0,124,1,4),false);
            Check(inset,new FieldHud.HudTarget(0,0,123,1,5),false);
            var row=new FieldHud.HudTarget(0,recording:"match-a");
            Check(row,new FieldHud.HudTarget(0,recording:"match-a"),true);
            Check(row,new FieldHud.HudTarget(0,recording:"match-b"),false);
            var seat=new FieldHud.HudTarget(1);
            Check(seat,seat,true);
            Check(seat,new FieldHud.HudTarget(0),false);
            var faster=new FieldHud.HudTarget(RidgeWatch.Scale,1);
            Check(faster,faster,true);
            Check(faster,new FieldHud.HudTarget(RidgeWatch.Scale,-1),false);
            Check(faster,new FieldHud.HudTarget(RidgeWatch.Scale+1,1),false);
        }

        // Use founding lots whose IDs differ from the controlling seats.
        // Stage disclosure transitions only. Exercise the real advice,
        // preview and revalidation paths with the same report.
        private static void OpeningResources()
        {
            var roster=new RidgeRoster(
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human),
                new RidgeParticipant(1,1,Side.FarShore,RidgeController.Human),
                new RidgeParticipant(2,2,Side.Custodians,RidgeController.Human));
            var map=RidgeMap.Reference;
            foreach(int seat in new[]{0,2})
            {
                int pad=map.Homelands[seat==0 ? 1 : 0],home=RidgeLayout.HomeNode(pad);
                var amounts=new int[map.SiteTotal];
                var dates=new int[map.SiteTotal];
                Array.Fill(amounts,-1);
                Array.Fill(dates,-1);
                var v=new DuelView { Map=Arena.Ridge,Layout=map,Seat=seat,Tick=9,HomePad=pad,
                    Units=new[]{new Contact { Id=1,Seat=seat,Kind=Hull.Worker,Health=1 },
                        new Contact { Id=2,Seat=seat,Kind=Hull.Base,Health=1 },
                        new Contact { Id=3,Seat=seat,Kind=Hull.Worker,Health=1,AmmoPack=1 },
                        new Contact { Id=4,Seat=seat,Kind=Hull.Worker,Health=1,Cargo=1 },
                        new Contact { Id=5,Seat=seat,Kind=Hull.Skimmer,Health=1 }} }.WithRoster(roster);
                void Publish() { v.Remaining=amounts; v.SurveyTicks=dates; }
                var crew=new[]{1};
                var hq=new[]{2};
                RidgeOrders.Order Offer(int[] ids,int id) =>
                    RidgeOrders.Resolve(v,ids,new RidgeSelection.Target(RidgeSelection.Subject.Node,id));
                amounts[home]=1;
                Publish();
                Require(DuelDesk.OpeningAlloy(v)==home && Offer(crew,home).Allowed &&
                    Offer(hq,home).Action==Maneuver.RallyNode,"undisclosed home advice");
                // Same lawful node, different cargo. Exercise the desk's
                // count, partial hint, dispatch and per-member queue gate.
                var blocked=Offer(new[]{3},home);
                Require(!blocked.Allowed && blocked.Hint.Contains("ammunition") &&
                    !Offer(new[]{3,2},home).Allowed &&
                    !RidgeOrders.CanAppend(v,v.ReportedContact(3)!,
                        new Directive(Maneuver.Gather,3,home,flags:OrderFlags.Append)),
                    "pack offered Gather or silently changed the HQ rally");
                var group=new[]{3,5,1,4};
                var mixed=Offer(group,home);
                Require(mixed.Action==Maneuver.Gather && mixed.Eligible==2 &&
                    mixed.Hint.Contains("ammunition") && mixed.Hint.Contains("1 skipped"),
                    "mixed group hides the ammunition refusal or excludes ore cargo");
                foreach(var flags in new[]{OrderFlags.None,OrderFlags.Append})
                {
                    var sent=new List<int>();
                    int issued=RidgeOrders.Issue(v,group,mixed.WithIntent(flags),d=>
                    {
                        Require(d.Action==Maneuver.Gather && d.X==home && d.Flags==flags &&
                            RidgeOrders.CanAppend(v,v.ReportedContact(d.Unit)!,d),"gather member or flags");
                        sent.Add(d.Unit);
                        return true;
                    });
                    Require(issued==2 && sent.Count==2 && sent[0]==1 && sent[1]==4,"gather mixed recipients");
                }
                var stale=Offer(crew,home);
                v.Units=new[]{new Contact { Id=1,Seat=seat,Kind=Hull.Worker,Health=1,AmmoPack=1 },
                    new Contact { Id=2,Seat=seat,Kind=Hull.Base,Health=1 }};
                Require(RidgeOrders.Issue(v,crew,stale,_=>throw new InvalidOperationException("Carrier sent"))==0,
                    "pack gained in same-tick report escaped revalidation");
                v.Units=new[]{new Contact { Id=1,Seat=seat,Kind=Hull.Worker,Health=1 },
                    new Contact { Id=2,Seat=seat,Kind=Hull.Base,Health=1 }};
                int next=-1;
                for(int i=0;i<map.DrySites;i++)
                {
                    var site=map.Site(i);
                    if(site.Type!=0 && !map.CoastNode(i) &&
                        !RidgeLayout.IsRare(site.Type) && map.Active(v.Config,i)) { next=i; break; }
                }
                Require(next>=0,"missing eligible inland seam");
                amounts[home]=0;
                dates[home]=v.Tick;
                Publish();
                Require(DuelDesk.OpeningAlloy(v)==-1 && !Offer(crew,next).Allowed &&
                    !Offer(hq,next).Allowed,"unseen reserve offered");
                dates[next]=v.Tick-2;
                Publish();
                Require(v.KnownSeam(next) && v.SurveyTick(next)==-1 && !Offer(crew,next).Allowed &&
                    !Offer(hq,next).Allowed && DuelDesk.OpeningAlloy(v)==-1,"distant discovery authorized extraction");
                amounts[next]=1;
                Publish();
                var order=Offer(crew,next);
                Require(DuelDesk.OpeningAlloy(v)==next && order.Allowed && order.Action==Maneuver.Gather &&
                    Offer(hq,next).Action==Maneuver.RallyNode,"known local fallback lost at assigned homeland");
                amounts[next]=-1;
                dates[next]=-1;
                Publish();
                Require(RidgeOrders.Issue(v,crew,order,_=>throw new InvalidOperationException("Hidden order issued"))==0,
                    "stale disclosure authorized an order");
            }
        }

        // Movement and bright terrain can wash out a price. Check the
        // native bounds and focus clearance here, and paint in Watch.
        private static void ProductionOffers()
        {
            // Staged counterexamples. Offscreen workers are still selected.
            // They can be issued commands while idle, loading or obstructed.
            var counts=new DuelDesk.CrewTasks();
            var worker=new Contact { Kind=Hull.Worker,Health=30,State=Work.Idle };
            counts.Include(worker);
            counts.Include(worker);
            Require(counts.Summary(2)=="2 idle" && counts.Summary(3)=="","selection idle vs mixed");
            counts.Include(new Contact { Kind=Hull.Worker,Health=30,State=Work.Blocked });
            Require(counts.Summary(3)=="1 blocked","obstruction takes precedence");
            counts=default;
            counts.Include(new Contact { Kind=Hull.Worker,Health=30,State=Work.Gather });
            counts.Include(new Contact { Kind=Hull.Worker,Health=30,State=Work.Gather });
            Require(counts.Summary(2)=="Gathering","empty cargo does not imply idle");
            Require(DuelDesk.GatherTask(true,false,true)=="Right-click an alloy deposit" &&
                DuelDesk.GatherTask(false,true,true)=="Select an idle worker to gather" &&
                DuelDesk.GatherTask(false,false,true)=="Select a worker to gather" &&
                DuelDesk.GatherTask(false,true,false)=="Select a worker to gather",
                "opening advice confused a field deposit with the balance or assumed a worker");
            Require(DuelDesk.SupplyGap(37)=="Works · Civic 0 alloy · Plant needs 37 more",
                "plant shortfall read as income or the full cost");

            Require(DuelDesk.OfferPrice(260,0,null,true)==("260",true) &&
                DuelDesk.OfferPrice(260,0,null,false)==("260 alloy",false) &&
                DuelDesk.OfferPrice(120,8,null,true)==("120 A + 8 R",false) &&
                DuelDesk.OfferPrice(120,8,"Needs Siege",true)==("Needs Siege",false) &&
                DuelDesk.OfferPrice(260,0,"Resume free",true)==("Resume free",false),
                "currency mark changed the quoted terms");
            var hud=new FieldHud { LayoutOnly=true,Display=new RidgeHudSettings() };
            hud.Begin(default);
            // Staged owner quote. A refit is priced per support from the
            // active rules even at full HP. Never read a foreign condition.
            var unit=new Contact { Id=19, Kind=Hull.Patrol, Seat=0, Health=1, Maximum=1,
                Detail=new FieldDetail { Deployed=true, DamagedBraces=GuardBrace.Port } };
            var report=new DuelView { Map=Arena.Ridge }.PairedView();
            int cost=report.Config.RepairCost+1;
            Require(report.Config.TrySet(RidgeConfig.IndexOf("repairCost"),cost,out var changed),"repair price edit");
            report.Config=changed;
            string repair=DuelDesk.OperationFee(report,unit);
            unit.Seat=1;
            Require(repair==$"Repair · {cost} alloy per brace" && DuelDesk.OperationFee(report,unit)=="",
                "stale or foreign repair price");
            unit.Seat=0;
            unit.Detail=default;
            Require(DuelDesk.OperationFee(report,unit)=="","repair price survived restoration");
            bool flag=false,plain=false;
            foreach(var (width,height) in new[]{(960,540),(1440,900),(1600,900),(1920,1080),(3840,2160)})
            foreach(int type in new[]{100,115,130,150})
            {
                hud.TextSize=type;
                hud.BeginLayout(width,height,default);
                var advice=new DuelDesk.HeaderControls(hud.W,false,hud.PixelScale).Advisory;
                Require(hud.LabelWidth(DuelDesk.SupplyGap(RidgeConfig.MaxPriceQuote),12,false)<=advice.width-222 &&
                    hud.LabelWidth(DuelDesk.GatherTask(true,false,true),13,true)<=advice.width-222,
                    $"opening supply advice clipped at {width}/{type}");
                var opRow=new DuelDesk.ActionPalette(hud,320,350,"Deployed","",false);
                var keyRow=new DuelDesk.ActionPalette(hud,320,350,"Deployed","",true);
                var service=new DuelDesk.ActionPalette(hud,320,350,"Deployed",repair,false);
                var offers=new DuelDesk.ActionPalette(hud,320,350,null,"",false);
                Require(opRow.Split && !offers.Split && !keyRow.Stacked && !service.Stacked &&
                    (type==100 || !opRow.Stacked) && opRow.Operations==service.Operations &&
                    keyRow.Operations==opRow.Operations && service.Stop==offers.Stop && opRow.Stop==offers.Stop &&
                    service.Commands.xMax<=service.Stop.x && !service.Status.Overlaps(service.Price) &&
                    hud.Actual(service.Price).width>=hud.LabelWidth(repair,15,false)*hud.PixelScale,
                    $"status, fee or keyboard target clipped at {width}/{type}");
                service.Block(hud);
                Require(hud.Hit(hud.Actual(service.Price).center,false) &&
                    !hud.Hit((hud.Actual(service.Commands).max+hud.Actual(service.Stop).min)*.5f,false),
                    "price let a press through or claimed the unused field");
                hud.BeginLayout(width,height,default);
                // The availability mark is paint over a single command.
                // A press while locked must never carry into an enabled frame.
                var probe=DuelDesk.OfferArea(320,400,4,0);
                var denied=new DuelDesk.OrderFace(hud,probe,"Build","260",0,RidgeCapacity.Sites,true);
                var depot=new DuelDesk.OrderFace(hud,probe,"Build","260",0,RidgeCapacity.Sites,true,
                    label:"Depot",buildColumn:0);
                var pointer=hud.Actual(depot.Lock(false)).center;
                int accepted=0;
                var submitted=new List<FieldHud.HitKey>();
                var target=new FieldHud.HudTarget(1,2);
                void Accept()=>accepted++;
                hud.Cell(probe,Accept,enabled:false,stacked:true,binding:target);
                hud.SaveHits(submitted);
                Require(hud.Hit(pointer,true) && accepted==0 && !hud.Traverse(1),"locked offer took input or clicked through");
                hud.BeginLayout(width,height,default);
                hud.Cell(probe,Accept,stacked:true,binding:target);
                Require(!hud.SameHit(submitted,pointer) && hud.Hit(pointer,true) && accepted==1,
                    "stale offer press survived unlock or new press missed");
                hud.BeginLayout(width,height,default);
                // The old exit target directly below Stop and the gutters
                // between lookup, selection and research must release input.
                var group=new DuelDesk.SelectionKeys(320,454);
                foreach(var key in new[]{group.Home,group.Workers,group.Army,group.Scouts,group.All,group.Tech})
                    hud.Cell(key,()=>{});
                bool Hits(float x)=>hud.Hit(new Vector2(x,group.Home.center.y)*hud.PixelScale,false);
                Require(!Hits((group.Home.xMax+group.Workers.x)*.5f) &&
                    !Hits((group.All.xMax+group.Tech.x)*.5f) && !Hits(1050) &&
                    Hits(group.Home.center.x) && Hits(group.Workers.center.x) && Hits(group.Tech.center.x),
                    "selection group claimed an empty gutter or retained the old surrender target");
                var ordinary=DuelDesk.GroupLabel(hud,group.Army,"Army","5");
                var crowded=DuelDesk.GroupLabel(hud,new Rect(0,0,48,32),"Workers","50000");
                Require(ordinary.Icon.width>0 && hud.Actual(ordinary.Icon).xMax<hud.Actual(ordinary.Text).x &&
                    crowded.Icon==default && crowded.Text.width==48,"optional icon displaced a selection count");
                void Pair(Rect box,string label,string value,bool centered)
                {
                    var pair=DuelDesk.CommandPair(hud,box,label,value,centered ? 17 : 16,centered ? 19 : 20,centered);
                    var first=hud.Actual(pair.Lead);
                    var last=hud.Actual(pair.Value);
                    var full=hud.Actual(box);
                    Require(first.x>=full.x && last.xMax<=full.xMax && first.xMax<last.x &&
                        hud.LabelWidth(label,13,false)<=pair.Lead.width && hud.LabelWidth(value,14,true)<=pair.Value.width,
                        $"command hierarchy {label} {value} at {width}/{type}");
                    // The fallback keeps the original word and value together.
                    box.width=hud.LabelWidth(value,14,true);
                    var tight=DuelDesk.CommandPair(hud,box,label,value,16,20,centered);
                    Require(tight.Lead==box && tight.Value==default,"clipped command pair");
                }
                var quick=DuelDesk.KeyText(new Rect(416,454,110,32),hud.PixelScale,0,false);
                Pair(quick.Name,"Workers","5",true);
                var exit=new Rect(980,454,140,32);
                var title=DuelDesk.KeyText(exit,hud.PixelScale,0,false).Name;
                var surrender=DuelDesk.SurrenderText(hud,exit,title,"Surrender",false);
                var bound=DuelDesk.SurrenderText(hud,exit,title,"Surrender",true);
                Require(bound.Flag==default && bound.Name==title,"flag stole Escape");
                if(surrender.Flag.width>0)
                {
                    flag=true;
                    Require(surrender.Flag.x>=exit.x+12 && surrender.Flag.xMax<surrender.Name.x &&
                        surrender.Name.xMax<=exit.xMax && hud.LabelWidth("Surrender",18,false)<=surrender.Name.width,
                        "flag covered caption or focus");
                }
                else { plain=true; Require(surrender.Name==title,"lost plain surrender label"); }
                foreach(int count in new[]{3,4})
                for(int slot=count-1;slot>=0;--slot)
                {
                    // Keep the failing rightmost 960px offer and vary the
                    // origin. A fractional split must fit every native slot.
                    var cell=DuelDesk.OfferArea(320,400,count,slot);
                    var offer=new DuelDesk.OrderFace(hud,cell,"Build","260 alloy",0,RidgeCapacity.Sites);
                    Pair(offer.Title,"Build","Depot",false);
                    Pair(offer.Title,"Train","Guard",false);
                    if(count==3) Pair(offer.Title,"Launch","Skimmer",false);
                    float pad=FieldHud.StackRail(hud.PixelScale)+1;
                    var area=hud.Actual(cell);
                    Require(hud.Actual(offer.Terms).x>=area.x+pad &&
                        hud.Actual(offer.Limit).xMax<=area.xMax-pad && hud.Actual(offer.Title).xMax<=area.xMax-pad,
                        "focus covered order terms");
                    void Check(string amount,int used,int limit,bool alloy=false,string label="")
                    {
                        var row=new DuelDesk.OrderFace(hud,cell,"Build",amount,used,limit,alloy,label:label);
                        var button=hud.Actual(cell);
                        var sign=hud.Actual(row.Emblem);
                        var name=hud.Actual(row.Title);
                        var fee=hud.Actual(row.Terms);
                        bool Fits(Rect box)=>box.x>=button.x && box.xMax<=button.xMax &&
                            box.y>=button.y && box.yMax<=button.yMax && box.width>0 && box.height>0;
                        Require(Fits(sign) && Fits(name) && Fits(fee) && !sign.Overlaps(name) &&
                            !sign.Overlaps(fee) && !name.Overlaps(fee),$"order face {width}/{type}");
                        var mark=hud.Actual(row.Currency);
                        var seal=hud.Actual(row.Lock(false));
                        // A separate verb is useful only if both it and the
                        // entire quote clear the sign, seal and focus rails.
                        if(row.Verb.width>0)
                        {
                            var verb=hud.Actual(row.Verb);
                            Require(Fits(verb) && !verb.Overlaps(sign) && !verb.Overlaps(seal) &&
                                !verb.Overlaps(name) && !verb.Overlaps(fee) && !verb.Overlaps(mark) &&
                                !verb.Overlaps(hud.Actual(row.Limit)) && verb.x>=button.x+pad &&
                                hud.LabelWidth("Build",13,false)*hud.PixelScale<=verb.width &&
                                (limit==0 || row.Amount.StartsWith("Sites ",StringComparison.Ordinal)),
                                $"command stamp displaced terms {width}/{type} slot {slot}/{count}");
                        }
                        bool Clear(Rect box)=>Fits(box) && (row.Verb.width>0 ?
                            box.x>=name.xMax && box.xMax<=button.xMax-pad && !box.Overlaps(sign) :
                            box.Overlaps(sign) && box.xMax<=name.x) &&
                            box.yMax<=fee.y && !box.Overlaps(mark) && !box.Overlaps(hud.Actual(row.Limit));
                        var shifted=seal;
                        shifted.x=name.x;
                        Require(row.Lock(true)==default && seal.width>=9 && seal.height>=9 &&
                            Clear(seal) && !Clear(shifted),$"availability cue {width}/{type} slot {slot}/{count}");
                        Require(alloy ? Fits(mark) && mark.x>=button.x+pad && mark.xMax<fee.x &&
                            !mark.Overlaps(sign) && !mark.Overlaps(name) : row.Currency==default,
                            $"currency mark {width}/{type} slot {slot}/{count}");
                        float need=hud.LabelWidth(amount,12,false);
                        Require(need<=row.Terms.width && need<=fee.width/hud.PixelScale,
                            $"price {amount} {width}/{type} slot {slot}/{count} needs {need:R} of {row.Terms.width:R} ({fee.width}px)");
                        if(limit==0)
                        {
                            Require(row.Limit==default && row.Amount=="","no fictitious slot count");
                            return;
                        }
                        var occupied=hud.Actual(row.Limit);
                        float sites=hud.LabelWidth(row.Amount,12,false);
                        Require(row.Amount.EndsWith($"{used}/{limit}",StringComparison.Ordinal) &&
                            Fits(occupied) && !occupied.Overlaps(fee) && !occupied.Overlaps(name) &&
                            sites<=row.Limit.width && sites<=occupied.width/hud.PixelScale,
                            $"site count {width}/{type} slot {slot}/{count} {amount} '{row.Amount}' needs {sites:R} of {row.Limit.width:R} ({occupied.width}px)");
                    }
                    // The compact row may share headings only when the
                    // building, price, occupied sites and lock fit the same
                    // old hit. Exercise every native edge, including the
                    // maximum quote, full site count and a forced overflow.
                    string role=slot switch { 0=>"Depot",1=>"Tower",2=>"HQ",_=>"Dock" };
                    var entry=new DuelDesk.OrderFace(hud,cell,"Build","500",RidgeCapacity.Sites,RidgeCapacity.Sites,
                        true,label:role,buildColumn:slot);
                    if(type>100 || width==960) Require(!entry.Grouped,"compact works replaced large type");
                    if(type==100 && width==1920)
                    {
                        var empty=new DuelDesk.OrderFace(hud,cell,"Build","500",0,RidgeCapacity.Sites,
                            true,label:role,buildColumn:slot);
                        var stock=new DuelDesk.OrderFace(hud,cell,"Build","500",RidgeConfig.InitialSites,
                            RidgeConfig.InitialSites,true,label:role,buildColumn:slot);
                        if(count==3 && slot==count-1)
                        {
                            float Need(string text,int size,bool bold=false)=>
                                Mathf.Ceil(hud.LabelWidth(text,size,bold)*hud.PixelScale);
                            string full=$"{RidgeCapacity.Sites}/{RidgeCapacity.Sites}";
                            Debug.Log($"Works ledger fit, layout only {width}x{height} Balanced, native pixels " +
                                $"cell={hud.Actual(probe)} rail={pad} grouped={depot.Grouped} " +
                                $"Build={Need("Build",13)} Depot={Need("Depot",16,true)} Sites={Need("Sites",13)} " +
                                $"full={Need(full,13)} " +
                                $"260={Need("260",16,true)} 500={Need("500",16,true)}");
                        }
                        Require(depot.Grouped,"shared Build and Sites headings lost at maximum depot capacity");
                        Require(stock.Grouped && stock.Amount==$"{RidgeConfig.InitialSites}/{RidgeConfig.InitialSites}",
                            $"ordinary works ledger missing in slot {slot}/{count}");
                        Require(entry.Grouped && empty.Grouped && empty.Amount==$"0/{RidgeCapacity.Sites}",
                            $"capacity works ledger in slot {slot}/{count} full={entry.Grouped} empty={empty.Grouped}");
                        Require(empty.Limit==entry.Limit && empty.Title==entry.Title && empty.Terms==entry.Terms &&
                            empty.Emblem==entry.Emblem && empty.Currency==entry.Currency,
                            $"works ledger moved as sites filled in slot {slot}/{count}");
                        if(count==4 && slot==0)
                        {
                            float Need(string text,int size,bool bold)=>hud.LabelWidth(text,size,bold)*hud.PixelScale;
                            Debug.Log($"Works ledger layout only {width}x{height} Balanced, native pixels " +
                                $"cell={area} stock={stock.Amount} empty={empty.Amount} full={entry.Amount} " +
                                $"sites={hud.Actual(entry.Limit)} need={Need(entry.Amount,13,false)} " +
                                $"alloy={hud.Actual(entry.Currency)} price={hud.Actual(entry.Terms)} need={Need("500",16,true)}");
                        }
                    }
                    if(entry.Grouped)
                    {
                        var bounds=new List<Rect>();
                        void CheckPart(Rect part,string word="",int size=13,bool bold=false)
                        {
                            var pixels=hud.Actual(part);
                            Require(pixels.x>=area.x+pad && pixels.xMax<=area.xMax-pad &&
                                pixels.y>=area.y && pixels.yMax<=area.yMax && pixels.height>0 && pixels.width>0 &&
                                !bounds.Exists(other=>pixels.Overlaps(other)) &&
                                (word.Length==0 || pixels.width>=hud.LabelWidth(word,size,bold)*hud.PixelScale),
                                $"works '{word}' {width}/{type} slot {slot}/{count} {pixels} in {area}");
                            bounds.Add(pixels);
                        }
                        if(slot==0)
                        {
                            CheckPart(entry.Verb,"Build");
                            CheckPart(entry.SiteHeading,"Sites");
                        }
                        else Require(entry.Verb==default && entry.SiteHeading==default,"repeated works key");
                        CheckPart(entry.Emblem);
                        CheckPart(entry.Title,role,16,true);
                        CheckPart(entry.Currency);
                        CheckPart(entry.Terms,"500",16,true);
                        CheckPart(entry.Limit,entry.Amount);
                        CheckPart(entry.Lock(false));
                        Require(entry.Lock(true)==default &&
                            entry.Amount==$"{RidgeCapacity.Sites}/{RidgeCapacity.Sites}","wrong works lock or capacity");
                    }
                    Check("260 alloy",0,64);
                    Check("140 alloy",1,64);
                    Check("500 alloy",RidgeCapacity.Sites,RidgeCapacity.Sites);
                    Check("Needs Siege",0,0);
                    if(DuelDesk.CompactStrip(hud))
                    {
                        Check("260",0,64,true);
                            Check("260",0,64,true,"Depot");
                            Check("180",1,64,true,"Dock");
                            Check("160",1,64,true,"Tower");
                            Check("140",1,64,true,"HQ");
                        Check("500",RidgeCapacity.Sites,RidgeCapacity.Sites,true);
                    }
                }
                if(width==1920 && type==100)
                {
                    var room=new DuelDesk.OrderFace(hud,probe,"Build","260",0,64,true,label:"Dock");
                    var overflow=new DuelDesk.OrderFace(hud,probe,"Build","260",0,64,true,
                        label:"Long structure name");
                    Require(room.Verb.yMax<=room.Terms.y && room.Currency.x==room.Emblem.x &&
                        room.Limit.width>=hud.LabelWidth("Sites 0/64",15,false) &&
                        overflow.Currency.x>overflow.Emblem.xMax && overflow.Verb.y>=overflow.Emblem.yMax,
                        "compact caption squeezed the cost or displaced a long name");
                    Require(!new DuelDesk.OrderFace(hud,probe,"Build","260",0,RidgeConfig.InitialSites,true,true,"Depot",0).Grouped,
                        "works grouping displaced a shortcut");
                    Require(!new DuelDesk.OrderFace(hud,probe,"Build","120 A + 8 R",0,RidgeConfig.InitialSites,label:"Depot",buildColumn:0).Grouped,
                        "works grouping hid a rare quote");
                    Require(!new DuelDesk.OrderFace(hud,probe,"Build","260",0,RidgeConfig.InitialSites,true,label:"Long structure name",buildColumn:0).Grouped,
                        "works grouping clipped a long name");
                    var shortCell=probe;
                    shortCell.width*=.75f;
                    Require(!new DuelDesk.OrderFace(hud,shortCell,"Build","500",RidgeCapacity.Sites,RidgeCapacity.Sites,
                        true,label:"Depot",buildColumn:0).Grouped,"works grouping overran a narrow cell");
                    var withKeys=new DuelDesk.OrderFace(hud,probe,"Build","260",0,64,true,true);
                    var crowdedOffer=new DuelDesk.OrderFace(hud,probe,"Build","260 alloy",64,64);
                    Require(denied.Verb.width>0 && denied.Amount==$"Sites 0/{RidgeCapacity.Sites}" &&
                        hud.Actual(denied.Terms).width>=hud.LabelWidth("260",12,false)*hud.PixelScale &&
                        hud.Actual(denied.Limit).width>=hud.LabelWidth(denied.Amount,12,false)*hud.PixelScale,
                        $"maximum site caption displaced the verb or price '{denied.Amount}'");
                    Require(withKeys.Verb==default,"shortcut displaced by a command stamp");
                    Require(crowdedOffer.Verb==default && crowdedOffer.Terms.width>=hud.LabelWidth("260 alloy",12,false) &&
                        crowdedOffer.Amount=="Sites 64/64","narrow quote displaced the price or the site count");
                }
                // At the Balanced 1:1 scale a half-pixel edge can lose one
                // of the measured pixels even though the logical width fits.
                if(width==1600 && type==100)
                {
                    var odd=new Rect(1.5f,0,3,1);
                    Require(hud.Actual(odd).width==odd.width-1,"missing inward rounding control");
                }
            }
            Require(flag && plain,"surrender flag did not yield to large type");
        }

        // F4/Tab runs during Update. The next repaint reconstructs the
        // guarded Admin / Device callbacks before Enter can run.
        private static void RepaintedSettings()
        {
            var hud=new FieldHud { LayoutOnly=true };
            var saved=new List<FieldHud.HitKey>();
            var slot=new Rect(24,72,200,40);
            var mouse=slot.center*FieldHud.LayoutScale(720,405);
            int epoch=1,owner=1,issued=0;
            Action Select(int id) => ()=>issued=id;
            Action Reset(int id) => ()=>issued=-id;
            void Paint(Action action,int control=2,int value=3,bool enabled=true)
            {
                int painted=epoch,source=owner;
                hud.BeginLayout(720,405,mouse);
                hud.Button(slot,"Setting",()=>
                {
                    if(painted==epoch && source==owner) action();
                },enabled:enabled,binding:new FieldHud.HudTarget(1,control,value,painted,guarded:action));
                hud.DrawFocus();
            }
            void Focus()
            {
                issued=0;
                Paint(Select(2));
                saved.Clear();
                hud.SaveHits(saved);
                Require(hud.Traverse(1),"settings focus");
            }
            void Rejected()
            {
                Require(!hud.Browsing && !hud.SameHit(saved,mouse) && !hud.Activate() && issued==0,
                    "replaced or unavailable setting activated");
            }
            Focus();
            Paint(Select(2));
            Paint(Select(2));
            Require(hud.Browsing && hud.SameHit(saved,mouse) && hud.Activate() && issued==2,"settings Enter after repaint");
            issued=0;
            Require(hud.Hit(mouse,true) && issued==2,"settings pointer");
            Focus(); Paint(Select(3),control:3); Rejected();
            Focus(); Paint(Select(2),value:4); Rejected();
            Focus(); Paint(Reset(2)); Rejected();
            Focus(); Paint(Select(2),enabled:false); Rejected();
            Focus(); epoch++; Paint(Select(2)); Rejected();
            Focus(); Paint(Select(2)); owner++;
            Require(hud.Activate() && issued==0,"owner changed before Enter");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Run()
        {
            PhysicalEdges();
            TacticalControls();
            MoveReceipts();
            RepaintedOrders();
            RepaintedChoices();
            RepaintedSettings();
            ProductionOffers();
            OpeningResources();
            var input=new RidgeInputAcquisition();
            var edge=new RidgeInputAcquisition.Edge(1,4,default,0,1,Button.None,Button.Right,Chord.None,0);
            Require(edge.DelayMs(6.5)==2500 && edge.DelayMs(3)==-1 && edge.DelayMs(double.NaN)==-1 &&
                edge.DelayMs(double.PositiveInfinity)==-1,"queue time independent of dispatch lifetime");
            void Send(int ms,int x,Button buttons,Chord keys=Chord.None,int device=1) =>
                input.Capture(device,ms*.001,new Vector2(x,x+1),1,2,buttons,keys);

            input.Submitted=new RidgeInputAcquisition.Submission(1,.001);
            Send(1,100,Button.Right);
            input.Submitted=new RidgeInputAcquisition.Submission(2,.002);
            Send(2,100,Button.None);
            Require(input.TryTake(out var press) && press.Submission==1 &&
                input.TryTake(out var release) && release.Submission==2,"capture frame retained through delayed drain");
            input.EndFrame();

            // Native delivery can be delayed beyond a later camera render.
            // A rejected edge still releases its physical button normally.
            Send(1,100,Button.Right);
            Send(3,100,Button.None);
            Require(input.TryTake(out press) && press.Submission==0 &&
                input.TryTake(out release) && release.Submission==2,"pre-submission event bound to a newer render");
            var third=new RidgeInputAcquisition.Submission(3,.004,input.Submitted);
            input.Submitted=third;
            Send(2,100,Button.Left);
            Send(3,100,Button.None);
            Require(input.TryTake(out press) && press.Submission==2 &&
                input.TryTake(out release) && release.Submission==2 &&
                third.For(.001)==0 && third.For(.004)==3,"between-poll click or half-open boundary");
            var fourth=new RidgeInputAcquisition.Submission(4,.005,third);
            Require(fourth.For(.003)==0 && fourth.For(.004)==3 &&
                new RidgeInputAcquisition.Submission(5,.005,third).For(.004)==0,"expired or skipped submission");
            foreach(double missing in new[]{-1d,0d,double.NaN,double.PositiveInfinity})
                Require(input.Submitted.For(missing)==0 &&
                    new RidgeInputAcquisition.Submission(1,missing).For(1)==0,"unknown input or render clock");
            input.EndFrame();

            Send(1,100,Button.Left);
            Send(5,151,Button.Left);
            Send(7,175,Button.Left);
            Send(10,208,Button.None);
            Send(10,227,Button.Right,Chord.Shift);
            Send(11,228,Button.None);
            Send(12,230,Button.Right,Chord.Alt|Chord.Attack);
            Send(13,235,Button.None);
            Send(46,880,Button.None);
            Require(input.Pressed && input.Count==6,"held samples never repeat a press");
            void Expect(int ms,int x,Button down,Button up,Chord keys=Chord.None)
            {
                Require(input.TryTake(out var e) && e.Time==ms*.001 && e.Device==1 && e.Display==1 && e.Clicks==2 &&
                    e.Pixel.Equals(new Vector2(x,x+1)) && e.Down==down && e.Up==up && e.Keys==keys,
                    "edge "+x);
            }
            Expect(1,100,Button.Left,Button.None);
            Expect(10,208,Button.None,Button.Left);
            Expect(10,227,Button.Right,Button.None,Chord.Shift);
            Expect(11,228,Button.None,Button.Right);
            Expect(12,230,Button.Right,Button.None,Chord.Alt|Chord.Attack);
            Expect(13,235,Button.None,Button.Right);
            Require(!input.TryTake(out _),"single delivery");
            input.EndFrame();

            Send(1,100,Button.Left);
            input.EndFrame();
            Send(2,101,Button.None,device:2);
            Require(input.LeftHeld && input.Count==0,"another mouse cannot finish the drag");
            input.Focus(false);
            Send(3,102,Button.Right);
            input.Focus(true);
            Send(4,103,Button.Left);
            Send(5,104,Button.None);
            Require(input.Interrupted && !input.LeftHeld && !input.Pressed && !input.TryTake(out _),"focus cancellation");
            input.EndFrame();
            Send(6,105,Button.Left);
            Require(input.LeftHeld && input.Pressed,"rearmed after release");
            input.ResetDevice(1);
            Require(input.Interrupted && input.Count==0 && !input.LeftHeld,"device reset without up");
            Send(7,106,Button.Right,device:2);
            Require(input.Pressed,"new device after removal");
            Send(8,107,Button.None,device:2);
            input.EndFrame();

            // Every event is an edge. Preserve the exact last slot, then reject
            // the first excess edge and its tail instead of replaying a prefix.
            const int burst=RidgeInputAcquisition.MaxPending;
            for(int i=0;i<burst;i++) Send(i,i,(i&1)==0 ? Button.Right : Button.None);
            Require(input.Count==burst && !input.Overflow,"stalled burst");
            for(int i=0;i<burst;i++)
                Expect(i,i,(i&1)==0 ? Button.Right : Button.None,(i&1)!=0 ? Button.Right : Button.None);
            input.EndFrame();
            for(int i=0;i<=burst;i++) Send(i,i,(i&1)==0 ? Button.Right : Button.None);
            Send(burst+1,0,Button.None);
            Require(input.Interrupted && input.Overflow && !input.Pressed && !input.TryTake(out _),"overflow");
            input.EndFrame();
            Send(0,100,Button.None);
            Send(1,101,Button.Right);
            Expect(1,101,Button.Right,Button.None);
            Require(!input.Overflow,"overflow recovery");
            input=new RidgeInputAcquisition(1);
            Send(1,100,Button.Left);
            Send(2,101,Button.None);
            Require(input.Overflow && input.Count==0,"undersized consumer");
            bool rejected=false;
            try { _=new RidgeInputAcquisition(0); }
            catch(ArgumentOutOfRangeException) { rejected=true; }
            Require(rejected,"invalid capacity");
        }
    }
}
