#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace Crossing.Editor
{
    public sealed class RidgeIssueTests
    {
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void PausedReplayExportsOnlyTheVisibleCursor()
        {
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true);
            using var history=game.Record(watch:true);
            var commit=new Directive(Maneuver.Commit,1);
            if (!game.Apply(0,commit) || !game.Apply(1,commit)) throw new InvalidOperationException();
            game.Step();
            if (!game.Apply(0,new Directive(Maneuver.Pause,1))) throw new InvalidOperationException();
            var player=new RidgeWatch(history.Capture());
            player.Seek(game.Tick);
            var shown=player.Display(0);
            var subject=shown.Units.Find(u=>u.Seat==0 && u.Health>0)
                ?? throw new InvalidOperationException("Missing friendly control.");
            var issue=new MatchIssue(shown,0,new[]{subject.Id,int.MaxValue},subject.Id,IssueTest.Actor,player.RecordingApplied)
                { description="Depot \"smoke\" at the river",pose=new float[]{2,3,4,5,6,7} };
            string root=Path.GetFullPath(Path.Combine("Temp","Issue-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(root);
            var library=new MatchLibrary(Path.Combine(root,"RidgeMatches"));
            if (player.CaptureIssue(library,0,player.Tick,player.Applied-1).GetAwaiter().GetResult()!=null)
                throw new InvalidOperationException("Mismatched operation accepted.");
            string id=player.CaptureIssue(library,0,player.Tick,player.Applied).GetAwaiter().GetResult()
                ?? throw new InvalidOperationException("Paused capture refused.");
            Task.Run(()=>library.FinishIssue(id,issue,item=>JsonUtility.ToJson(item))).GetAwaiter().GetResult();
            string folder=Path.Combine(root,MatchLibrary.IssueFolder,id);
            var saved=JsonUtility.FromJson<MatchIssue>(File.ReadAllText(Path.Combine(folder,"issue.json")));
            if (saved.description!=issue.description || saved.applied!=player.RecordingApplied || saved.tick!=player.Tick ||
                saved.viewer!=0 || saved.selected.Length!=1 || saved.selected[0]!=subject.Id ||
                saved.contacts.Length!=shown.Units.Length || saved.pose.Length!=6 || saved.sourceSha256.Length!=64 ||
                !File.Exists(Path.Combine(folder,"match.rcm")) || !File.Exists(Path.Combine(folder,"steps.json")) ||
                Directory.Exists(library.Folder) || Directory.Exists(folder+".partial"))
                throw new InvalidOperationException("Wrong cursor, subject, serialization or folder at "+root);
            Directory.Delete(root,true);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void PrivateDescriptionsHoldBothKeyboardContexts()
        {
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true);
            using var history=game.Record(watch:true);
            var commit=new Directive(Maneuver.Commit,1);
            if (!game.Apply(0,commit) || !game.Apply(1,commit)) throw new InvalidOperationException();
            game.Step();
            if (!game.Apply(0,new Directive(Maneuver.Pause,1))) throw new InvalidOperationException();
            var watch=new RidgeWatch(history.Capture());
            watch.Seek(game.Tick);
            var keys=new RidgeBindings();
            foreach (var mode in new[]{RidgeFocus.Watch,RidgeFocus.Admin})
            {
                bool replay=mode==RidgeFocus.Watch;
                var player=replay ? watch : null;
                var shown=replay ? watch.Display(0) : game.View(0);
                var draft=new DuelDesk.IssueDraft(null,player,0,shown,0,replay);
                keys.Context=mode;
                if (!keys.Available(RidgeKey.Sound)) throw new InvalidOperationException("Missing hotkey control.");
                draft.Edit(keys,"move 12,3. \b");
                if (draft.Text!="move 12,3." || keys.Context!=RidgeFocus.Text ||
                    !keys.Available(RidgeKey.Cancel) || !keys.Available(RidgeKey.Confirm) ||
                    keys.Available(RidgeKey.Sound) || keys.Available(RidgeKey.Save) ||
                    keys.Available(RidgeKey.EastView) || keys.Available(RidgeKey.Play) ||
                    keys.Available(RidgeKey.Admin) || keys.Available(RidgeKey.North))
                    throw new InvalidOperationException("Typed text escaped the capture panel.");
                draft.Edit(keys,new string('x',300));
                if (draft.Text.Length!=160 || !draft.SamePosition(null,player,0,shown) ||
                    draft.SamePosition(null,player,1,shown) || draft.SamePosition(null,player,0,null))
                    throw new InvalidOperationException("Lost cursor or carried a private draft across viewers.");
                if (replay)
                {
                    watch.Seek(game.Tick,watch.Applied-1);
                    if (draft.SamePosition(null,watch,0,watch.Display(0)))
                        throw new InvalidOperationException("Same-tick rewind retained a later draft.");
                }
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ScenarioOptionsRequireVisibleSubjectsAndClockAuthority()
        {
            var own=new Contact { Id=9, Seat=0, Health=15, State=Work.Move };
            var rival=new Contact { Id=5, Seat=1, Health=10 };
            var v=new DuelView { Tick=10, Map=Arena.Ridge, Solo=true, Paused=true, Units=new[]{own,rival} }.PairedView();
            if (!MatchIssue.Allowed(IssueTest.Arrive,v,own) || MatchIssue.Allowed(IssueTest.Arrive,v,rival) ||
                MatchIssue.Allowed(IssueTest.Actor,v,null) || MatchIssue.Allowed(IssueTest.FinishQueue,v,own) ||
                !MatchIssue.Allowed(IssueTest.LoseSight,v,rival)) throw new InvalidOperationException("Wrong subject.");
            v.SwitchPairedViewer(1);
            if (MatchIssue.Allowed(IssueTest.LoseSight,v,own) || !MatchIssue.Allowed(IssueTest.Position,v,null))
                throw new InvalidOperationException("East gained a solo clock action or lost read access.");
        }
    }
}
