#nullable enable
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void DigestChecks()
        {
            var game=CapacityGame();
            CapacityStart(game);
            var crew=game.CapacityFixture(0,Hull.Worker,30);
            var original=Digest.Capture(game);
            void Same(Duel other,string phase)
            {
                var now=Digest.Capture(other);
                var drift=now.FirstOrDefault(kv=>!original.TryGetValue(kv.Key,out var old) || old!=kv.Value);
                Require(original.Count==now.Count && drift.Key==null,$"{phase} changed digest {drift.Key}");
            }
            var saved=game.SaveState();
            Same(game,"Writing a save");
            Require(game.ActorMembership.Indexed>0 && original.ContainsKey("units[0].Health"),
                "Missing actor-level digest on indexed roster");
            game.UseActorScan();
            game.OrderChanged+=_=>{};
            game.PhaseChanged+=_=>{};
            game.InvalidateDerived();
            game.View(0);
            game.View(1);
            Same(game,"Roster lookup, observers or previews");
            Same(Duel.RestoreState(saved),"Restore");
            game.DamagePost(crew[0],1);
            var changed=Digest.Capture(game).Where(kv=>original[kv.Key]!=kv.Value).ToArray();
            Require(changed.Length==1 && changed[0].Key.EndsWith(".Health",System.StringComparison.Ordinal),
                "Actor damage missing from diagnostic state");
            var scale=RidgeScale.Default;
            var wider=scale.With(new RidgeScaleEdit("CU-Base",width:scale.For(Side.Custodians,Hull.Base).Width+10));
            Require(Digest.Capture(AuthorityMatch(scale))["layout"]!=Digest.Capture(AuthorityMatch(wider))["layout"],
                "Different physical scale produced the same layout digest");
        }
    }
}
