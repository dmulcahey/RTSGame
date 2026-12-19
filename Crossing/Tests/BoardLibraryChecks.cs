#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Crossing
{
    public static partial class DuelChecks
    {
        public static void BoardLibraryChecks()
        {
            var root=Directory.CreateTempSubdirectory("RidgeBoardLibrary-");
            try
            {
                var host=new RidgePresets(root.FullName);
                var guest=new RidgePresets(Path.Combine(root.FullName,"guest"));
                var initial=RidgeConfig.Default;
                Require(!host.TryOpenBoard(0,initial,out int empty,out _,out string error) &&
                    empty==0 && error.Length>0,"Empty map history");
                var draft=initial.ToArray();
                for(int i=0;i<draft.Length;i++)
                {
                    var field=RidgeConfig.Setting(i);
                    if(field.Group is "Deposits" or "Density" or "Coastal ore")
                        draft[i]=field.Initial==field.Min ? field.Max : field.Min;
                }
                Require(RidgeConfig.TryCreate(draft,out var ore),"Map-specific deposit setup");
                Require(initial.TrySet(0,initial[0]+RidgeConfig.Setting(0).Step,out var local) &&
                    host.TrySetDefault(local,out _),"Other draft setup");
                Require(RidgeMap.TryRollBoard(68231,false,ore.CoverCount,null,out var coast) &&
                    coast.Coastal,"Roll a coastal board");
                var a=coast.WithCapacity(5);
                Require(a.TryShore(false,out var inland) && !inland.Coastal &&
                    inland.TryShore(true,out var returned) && returned.Blueprint()==a.Blueprint(),
                    "Changing the shore moved the original survey");
                Require(RidgeMap.TryRollBoard(615,true,initial.CoverCount,inland,out var b) &&
                    !b.Coastal && b.Expanded==a.Expanded && b.Rich==a.Rich && b.Capacity==a.Capacity &&
                    b.CoverCount==initial.CoverCount && b.Width!=a.Width && b.Code!=a.Code,
                    "Roll lost the selected inland profile");
                Require(!RidgeMap.TryRollBoard(0,true,0,b,out var kept) && kept==b,
                    "Invalid roll replaced the current map");
                foreach(string invalid in new[]{"","  ","/","..","A\nB"," Port","North ",new string('x',RidgePresets.NameLength+1)})
                    Require(!host.TrySaveBoard(invalid,a,null,out int slot,out string why) &&
                        slot==0 && why.Length>0,"Invalid map name "+invalid);
                const string title="Meridian bay 1";
                Require(host.TrySaveBoard(title,a,ore,out int first,out error) && first==1,
                    "Cannot name a board "+error);
                string path=Path.Combine(root.FullName,"Boards");
                string Slot(int n)=>Path.Combine(path,n.ToString("D8",CultureInfo.InvariantCulture)+".txt");
                string record=File.ReadAllText(Slot(1));
                Require(!record.Contains("startAlloy") && !record.Contains("thinkTicks") &&
                    !record.Contains("attackStrength") && !record.Contains("fog") && !a.Blueprint().Contains(title),
                    "Map contains unrelated local preferences or title is public");
                Require(host.TrySaveBoard(title,b,null,out int second,out _) && second==2 &&
                    host.TrySaveBoard("Renamed on land",b,null,out int third,out _) && third==3 &&
                    File.ReadAllText(Slot(1))==record,"Reuse of a name overwrote a map");
                var reopened=new RidgePresets(root.FullName);
                Require(reopened.TryOpenBoard(0,local,out int last,out var renamed,out _) &&
                    last==3 && renamed.Slot==3 && !renamed.HasDeposits && renamed.Setup.Equals(local) &&
                    renamed.Title=="Renamed on land" && renamed.Map.Blueprint()==b.Blueprint(),
                    "Latest lost a name or changed the current rules");
                Require(reopened.TryOpenBoard(2,local,out _,out var loadedB,out _) &&
                    loadedB.Title==title && loadedB.Map.Code==renamed.Map.Code &&
                    loadedB.Map.Agreement(local)==renamed.Map.Agreement(local),
                    "Private name changed agreement");
                Require(reopened.TryOpenBoard(1,local,out _,out var loadedA,out _) &&
                    loadedA.Title==title && loadedA.HasDeposits,"Missing named survey");
                draft[0]=local[0];
                Require(loadedA.Setup.ToArray().SequenceEqual(draft) &&
                    loadedA.Map.Blueprint()==a.Blueprint() && loadedA.Map.Code==a.Code &&
                    reopened.TryBoot(out var personal,out _) && personal.Equals(local) &&
                    !guest.TryOpenBoard(1,initial,out _,out _,out _),
                    "Saved deposits altered rules, local default or guest files");
                for(int seat=0;seat<2;seat++)
                {
                    Require(a.Roads(seat).SequenceEqual(loadedA.Map.Roads(seat)) &&
                        a.Dress(seat)==loadedA.Map.Dress(seat) &&
                        Enumerable.Range(0,a.GroveCount).All(i=>a.Grove(seat,i)==loadedA.Map.Grove(seat,i)) &&
                        Enumerable.Range(0,a.SiteTotal).All(i=>a.Site(i)==loadedA.Map.Site(i)),
                        "A after B changed the public roads, terrain, cover or sites");
                    var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,loadedA.Setup,false,loadedA.Map,0);
                    var other=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,loadedA.Setup,false,loadedA.Map,
                        seat==0 ? 1 : RidgeMap.StartsPerBank);
                    Require(game.View(seat).HomePad!=other.View(seat).HomePad &&
                        game.View(1-seat).RivalHomePad<0 &&
                        SeatPacket(game.View(1-seat)).SequenceEqual(SeatPacket(other.View(1-seat))) &&
                        game.BoardAgreement==other.BoardAgreement,
                        "Map fixed a private opening or exposed a change to the enemy");
                }
                var original=RidgeMap.Generate(615,false,extended:false).WithGap(RidgeMap.DefaultGapMetres);
                Require(!original.TryShore(true,out var old) && old==original &&
                    host.TrySaveBoard(original,out int oldSlot,out _) && oldSlot==4 &&
                    reopened.TryBoard(4,out _,out var legacy,out _) && legacy.Code==original.Code,
                    "Legacy terrain changed on load");
                // A valid checksum is insufficient. Exercise the old and new
                // record readers with internally consistent damaged payloads.
                void WriteChecked(int slot,string body)
                {
                    var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
                    File.WriteAllText(Slot(slot),"# SHA256 "+hash+"\n"+body);
                }
                WriteChecked(4,"# Local revision 00000004\n# Name Ridge "+original.LegacyCode+"\n"+original.Blueprint(true)+"\n");
                Require(reopened.TryOpenBoard(4,local,out _,out var v4,out _) && v4.Map.Code==original.Code &&
                    !v4.HasDeposits && v4.Map.Capacity==RidgeMap.MaxStarts,"Stored v4 layout migration");
                string body=record.Substring(record.IndexOf('\n')+1).Replace("00000001\n","00000005\n");
                void Rejected()
                {
                    Require(!reopened.TryOpenBoard(0,local,out int count,out _,out string reason) &&
                        count==5 && reason.Length>0 && reopened.TryOpenBoard(1,local,out _,out var intact,out _) &&
                        intact.Map.Code==a.Code && intact.Setup.Equals(loadedA.Setup),"Invalid latest replaced a good copy");
                }
                WriteChecked(5,body);
                Require(reopened.TryOpenBoard(5,local,out _,out _,out _),"Control for damaged cases");
                string[] terms=body.Split('\n');
                foreach(string changed in new[]{body.Replace(title,"/bad"),body.Replace("# Board 1","# Board 2"),
                    body.Replace(a.Blueprint(),"1,2"),body.Replace(terms[4],terms[5]),
                    body.Replace(terms[4],"west.home=101"),body.Replace(terms[4]+"\n",""),
                    body.Replace(terms[4],"thinkTicks=3"),body.Replace("# Board 1 "+a.Code,"# Board 1 00000000")})
                {
                    Require(body!=changed,"Damaged control has not changed");
                    WriteChecked(5,changed);
                    Rejected();
                }
                File.WriteAllText(Slot(5),record.Replace(title,"Other"));
                Rejected();
                File.WriteAllBytes(Slot(5),new byte[]{255,254,250});
                Rejected();
                File.WriteAllText(Slot(5),new string('x',RidgeConfig.MaxTextLength+1));
                Rejected();
                Console.WriteLine($"PASS named maps {a.Code} coast / {b.Code} inland, optional ore, A after B, " +
                    "private starts on both banks, preserved v4/v5 slots, 11 malformed latest copies rejected");
            }
            finally { root.Delete(true); }
        }
    }
}
