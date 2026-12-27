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
        private static void FlankSurvey(RidgeMap survey)
        {
            var map=survey.AtScale().WithSites(Array.Empty<RidgeSite>());
            var sea=map.Coast!;
            int origin=RidgeLayout.OriginX;
            var old=survey.OriginalShelf().WithFrontier(map.Expanded,map.Rich).WithCoast();
            var inlet=old.Coast!;
            var stock=RidgeConfig.Standard;
            Require(old.SiteTotal==map.SiteTotal && Enumerable.Range(0,map.SiteTotal).All(i=>
                old.Site(i).Seat==map.Site(i).Seat && old.Site(i).Type==map.Site(i).Type &&
                old.Active(stock,i)==map.Active(stock,i) && old.Deposit(stock,i)==map.Deposit(stock,i) &&
                (i>=RidgeLayout.SiteCount || old.Site(i)==map.Site(i))),"Flank deposits changed starts or stock");
            Require(map.BoardVersion==(map.Bights?RidgeMap.BightVersion:RidgeMap.FlankVersion) &&
                map.Flanks && sea.Bottom==map.Bottom &&
                map.Width==RidgeMap.WidthMetres(map.Span!=0,true) && map.GroveCount<=RidgeFeature.GroveSlots &&
                !sea.Navigable(origin,map.MainY) && !RidgeMap.TryBlueprint("11"+map.Blueprint().Substring(2),out _),
                "Flank survey identity or river mouth");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                int sign=seat==0?-1:1;
                var seam=sea.Seams[RidgeCapacity.PairedSeats+seat];
                var shoal=sea.Shoals[RidgeCapacity.PairedSeats+seat];
                var high=Enumerable.Range(RidgeLayout.SiteCount,old.DrySites-RidgeLayout.SiteCount)
                    .Where(i=>!map.CoastNode(i) && map.Site(i).Seat==seat && map.Site(i)!=old.Site(i))
                    .Select(i=>map.Site(i)).ToArray();
                Require(high.Length==(map.Pairs>0?1:0) && high.All(p=>p.Type==3 &&
                    map.Grade(p.X,p.Y)==RidgeLayout.FirstRise+RidgeLayout.FinalRise),
                    "Missing high alloy or changed unrelated pockets");
                Require(sea.Seams[seat]==inlet.Seams[seat] && sea.Shoals[seat]==inlet.Shoals[seat] &&
                    (seam.X-origin)*sign>sea.SideEnd && map.Grade(seam.X,seam.Y)==RidgeCoast.BankHeight &&
                    (shoal.X-origin)*sign>sea.SideEnd && shoal.Y>RidgeLayout.SouthY-RidgeMap.ShelfEntry &&
                    sea.Navigable(shoal.X,shoal.Y),"Moved inlet sources or missing return resources");
                int lane=origin+sign*(map.Margin-30000);
                int approach=sea.BaseY-80000;
                // A diagonal edge can reach higher than every corner where
                // the two descents join. A wide plate can span the rear crest.
                int radius=(sea.SideStart+sea.SideEnd)/2;
                var joint=new RidgeSite(0,seat,Hull.Depot,origin+sign*radius,sea.ShelfTop-RidgeCoast.Slope/2,
                    5000,5000,450,true);
                var crest=new RidgeSite(0,seat,Hull.Base,origin+sign*((RidgeLayout.OuterCrest+sea.SideStart)/2),
                    map.MainY,(sea.SideStart-RidgeLayout.OuterCrest)/2+9000,4000,0,true);
                Require(joint.Grade(map).High>=map.Grade(joint.X-sign*3000,joint.Y+4000) &&
                    crest.Grade(map).High>=map.Grade(origin+sign*sea.SideStart,map.MainY) &&
                    !new RidgeSite(true,0,seat,Hull.Base,origin+sign*radius,map.MainY).Foundation(map).Supported,
                    "Underestimated the rear crest or approved a steep foundation");
                Require(sea.Clear(origin,approach,lane,approach) &&
                    sea.Clear(lane,approach,lane,map.Bottom-20000) && map.Blocked(lane,map.MainY) &&
                    DirectiveCodec.RidgeFrame(new Directive(Maneuver.March,1,lane,map.MainY),false,true),
                    "Disconnected return channel or invalid wire bounds");
                for(int i=0;i<RidgeMap.StartsPerBank;i++)
                {
                    int y=map.Pad(RidgeLayout.Candidate(seat,i)).Y;
                    var edge=sea.Shores.ToArray().Single(e=>e.Region==seat && e.DX==sign &&
                        (uint)((y-e.Y)*sign)<e.Length);
                    Require(RidgeFleet.TryLanding(map,edge.X,y,out var beach) &&
                        sea.Clear(lane,y,beach.LandingBerth.X,y) &&
                        RidgeFleet.TryRamp(map,beach.LandingBerth.X,y,out var ramp) && ramp.Landing==beach.Landing &&
                        sea.TryDock(edge.X,y,out var dock) && RidgeFleet.CanLaunch(map,dock,seat) &&
                        map.Fits(RidgeSiting.Site(map,0,seat,Hull.Dock,edge.X,y,dock.Heading)) &&
                        map.Grade(dock.Service.X,y)==RidgeCoast.BankHeight && map.Grade(lane,y)==RidgeCoast.Water,
                        $"Unusable rear beach {map.Code} bank {seat} basin {i}");
                }
                int sections=0;
                for(int i=0;i<map.GroveCount;i++)
                {
                    var g=map.Grove(seat,i);
                    if(Math.Abs(g.X-origin)<=map.LandMargin) continue;
                    int cut=RidgeFeature.Grove(seat,i);
                    var cleared=map.WithClearings(1UL<<cut);
                    var other=map.Grove(1-seat,i);
                    Require(map.Blocked(g.X,g.Y) && !cleared.Blocked(g.X,g.Y) &&
                        cleared.Blocked(other.X,other.Y) && !survey.Cleared(cut),"Shared flank clearing state");
                    sections++;
                }
                Require(sections==2,"Rear woodland lost a compartment");
            }
        }

        // The public extension selects terrain physics, including on a
        // restored private view. Keep this next to the named-board checks
        // whenever a new survey profile or scale transform is introduced.
        private static void ReliefSurveys()
        {
            foreach(bool compact in new[]{false,true})
            {
                var inland=RidgeMap.Generate(68231,compact).WithFrontier(true,true).WithWilds();
                var coast=inland.WithCoast().WithBights();
                Require(!coast.Relief && coast.Code==(compact?"83A0B02B":"58C578EC") &&
                    RidgeMap.TryBlueprint(coast.Blueprint(),out var saved) && saved.SameSurvey(coast) &&
                    coast.TryShore(false,out var plain) && plain.SameSurvey(inland) &&
                    RidgeMap.TryBlueprint(plain.Blueprint(),out var local) && !local.WithCoast().Flanks,
                    "Saved v13 identity or inland editor history changed");
                foreach(var old in new[]{inland,coast})
                {
                    var current=old.WithRelief();
                    Require(current.Relief && current.BoardVersion==RidgeMap.ReliefVersion &&
                        current.Bights==old.Bights && current.Flanks==old.Flanks && current.Coastal==old.Coastal &&
                        current.Width==old.Width && current.Code!=old.Code && !old.SameSurvey(current) &&
                        current.WithRelief()==current && current.WithFrontier(false,false).WithFrontier(true,true).SameSurvey(current) &&
                        RidgeMap.TryBlueprint(current.Blueprint(),out var reloaded) && reloaded.SameSurvey(current) &&
                        !RidgeMap.TryBlueprint(old.BoardVersion+current.Blueprint().Substring(2),out _) &&
                        !RidgeMap.TryBlueprint(RidgeMap.ReliefVersion+old.Blueprint().Substring(2),out _),
                        "Relief identity lost, aliased or accepted with the wrong generation");
                    var scaled=current.AtScale();
                    var worker=scaled.Scale.For(Side.FarShore,Hull.Worker);
                    var physical=scaled.Scale.With(new RidgeScaleEdit(worker.Key,width:3*scaled.Scale.Wall(Hull.Worker)));
                    var changed=scaled.WithScale(physical);
                    Require(changed.Relief && !scaled.SameSurvey(changed) &&
                        old.AtScale().WithScale(physical).WithRelief().SameSurvey(changed) &&
                        changed.WithScale(scaled.Scale).AtScale(false).SameSurvey(current),
                        "Scale change lost the survey or retained stale geometry");
                    if(!old.Coastal) continue;
                    var capes=current.WithCapes();
                    Require(!current.Capes && current.Code==(compact?"181574C6":"DDCAF301") &&
                        capes.Capes && capes.Relief && capes.Bights && capes.Flanks && capes.Coastal &&
                        capes.BoardVersion==RidgeMap.CapeVersion && !capes.SameSurvey(current) &&
                        capes.WithRelief()==capes && capes.WithBights()==capes && capes.WithCapes()==capes &&
                        capes.WithFrontier(false,false).WithFrontier(true,true).SameSurvey(capes) &&
                        changed.WithCapes().SameSurvey(capes.AtScale().WithScale(physical)) &&
                        RidgeMap.TryBlueprint(capes.Blueprint(),out var fresh) && fresh.SameSurvey(capes) &&
                        !RidgeMap.TryBlueprint(current.BoardVersion+capes.Blueprint().Substring(2),out _) &&
                        !RidgeMap.TryBlueprint(capes.BoardVersion+current.Blueprint().Substring(2),out _),
                        "Headland survey lost, aliased or accepted with the wrong generation");
                    Require(capes.TryShore(false,out var inner) && inner.SameSurvey(inland.WithRelief()) &&
                        inner.TryShore(true,out var restored) && restored.SameSurvey(capes) &&
                        RidgeMap.TryBlueprint(inner.Blueprint(),out var loaded) && loaded.WithCoast().SameSurvey(current),
                        "Coastal editor history lost or persisted in the inland survey");
                    var raised=capes.WithHeadlands();
                    Require(!capes.Headlands && capes.Code==(compact?"5AE243A9":"C2376D5A") &&
                        raised.Headlands && raised.BoardVersion==RidgeMap.HeadlandVersion &&
                        raised.Code==(compact?"D6C6EDB0":"43D6053B") &&
                        raised.Capes && raised.Relief && raised.Bights && raised.Flanks && raised.Coastal &&
                        !raised.SameSurvey(capes) && raised.WithCapes()==raised && raised.WithHeadlands()==raised &&
                        raised.WithFrontier(false,false).WithFrontier(true,true).SameSurvey(raised) &&
                        changed.WithHeadlands().SameSurvey(raised.AtScale().WithScale(physical)) &&
                        RidgeMap.TryBlueprint(raised.Blueprint(),out var ridge) && ridge.SameSurvey(raised) &&
                        !RidgeMap.TryBlueprint(capes.BoardVersion+raised.Blueprint().Substring(2),out _) &&
                        !RidgeMap.TryBlueprint(raised.BoardVersion+capes.Blueprint().Substring(2),out _),
                        "Raised headland lost its survey or replaced earlier terrain");
                    Require(raised.TryShore(false,out var dry) && dry.SameSurvey(inner) &&
                        dry.TryShore(true,out var back) && back.SameSurvey(raised) &&
                        RidgeMap.TryBlueprint(dry.Blueprint(),out var plainRelief) &&
                        plainRelief.WithCoast().SameSurvey(current),"Raised coast editor round trip");
                    var cut=raised.WithGullies();
                    Require(!raised.Gullies && cut.Gullies && cut.Headlands && cut.BoardVersion==RidgeMap.GullyVersion &&
                        cut.Code!=raised.Code && !cut.SameSurvey(raised) && cut.WithHeadlands()==cut &&
                        cut.WithGullies()==cut && cut.WithFrontier(false,false).WithFrontier(true,true).SameSurvey(cut) &&
                        changed.WithGullies().SameSurvey(cut.AtScale().WithScale(physical)) &&
                        RidgeMap.TryBlueprint(cut.Blueprint(),out var reopened) && reopened.SameSurvey(cut) &&
                        !RidgeMap.TryBlueprint(raised.BoardVersion+cut.Blueprint().Substring(2),out _) &&
                        !RidgeMap.TryBlueprint(cut.BoardVersion+raised.Blueprint().Substring(2),out _),
                        "Eroded headland lost its profile, physical scale or generation");
                    Require(cut.TryShore(false,out var inlandCut) && inlandCut.SameSurvey(inner) &&
                        inlandCut.TryShore(true,out var backCut) && backCut.SameSurvey(cut) &&
                        RidgeMap.TryBlueprint(inlandCut.Blueprint(),out var openCut) &&
                        openCut.WithCoast().SameSurvey(current),"Eroded coast editor round trip");
                    var beds=cut.WithOutcrops();
                    Require(!cut.Outcrops && cut.Code==(compact?"635CD563":"5B55F3AC") &&
                        beds.Outcrops && beds.Gullies && beds.BoardVersion==RidgeMap.OutcropVersion &&
                        beds.Code!=cut.Code && !beds.SameSurvey(cut) && beds.WithGullies()==beds &&
                        beds.WithOutcrops()==beds && beds.WithFrontier(false,false).WithFrontier(true,true).SameSurvey(beds) &&
                        changed.WithOutcrops().SameSurvey(beds.AtScale().WithScale(physical)) &&
                        RidgeMap.TryBlueprint(beds.Blueprint(),out var chart) && chart.SameSurvey(beds) &&
                        !RidgeMap.TryBlueprint(cut.BoardVersion+beds.Blueprint().Substring(2),out _) &&
                        !RidgeMap.TryBlueprint(beds.BoardVersion+cut.Blueprint().Substring(2),out _),
                        "Apron relief identity, scale or generation");
                    Require(beds.TryShore(false,out var dryBeds) && dryBeds.SameSurvey(inner) &&
                        dryBeds.TryShore(true,out var again) && again.SameSurvey(beds) &&
                        RidgeMap.TryBlueprint(dryBeds.Blueprint(),out var reopenedBeds) &&
                        reopenedBeds.WithCoast().SameSurvey(current),"Outcrop coast editor round trip");
                    var slope=beds.WithForeland();
                    Require(!beds.Foreland && (compact || beds.Code=="7EBDB17D") &&
                        slope.Foreland && slope.Outcrops && slope.BoardVersion==RidgeMap.ForelandVersion &&
                        !slope.SameSurvey(beds) && slope.Code!=beds.Code && slope.WithOutcrops()==slope &&
                        slope.WithFrontier(false,false).WithFrontier(true,true).SameSurvey(slope) &&
                        changed.WithForeland().SameSurvey(slope.AtScale().WithScale(physical)) &&
                        RidgeMap.TryBlueprint(slope.Blueprint(),out var reach) && reach.SameSurvey(slope) &&
                        !RidgeMap.TryBlueprint(beds.BoardVersion+slope.Blueprint().Substring(2),out _) &&
                        !RidgeMap.TryBlueprint(slope.BoardVersion+beds.Blueprint().Substring(2),out _) &&
                        slope.TryShore(false,out var plainSlope) && plainSlope.SameSurvey(inner) &&
                        plainSlope.TryShore(true,out var shoreSlope) && shoreSlope.SameSurvey(slope),
                        "Foreland profile, scale or previous survey changed");
                    var terrace=slope.WithTerraces();
                    var fold=terrace.WithFolds();
                    Require(!terrace.Folded && terrace.BoardVersion==RidgeMap.TerraceVersion &&
                        fold.Folded && fold.Terraces && fold.Foreland && fold.BoardVersion==RidgeMap.FoldVersion &&
                        terrace.Code!=fold.Code && fold.WithTerraces()==fold && fold.WithFolds()==fold &&
                        fold.WithFrontier(false,false).WithFrontier(true,true).SameSurvey(fold) &&
                        changed.WithFolds().SameSurvey(fold.AtScale().WithScale(physical)) &&
                        RidgeMap.TryBlueprint(fold.Blueprint(),out var broken) && broken.SameSurvey(fold) &&
                        !RidgeMap.TryBlueprint(terrace.BoardVersion+fold.Blueprint().Substring(2),out _) &&
                        !RidgeMap.TryBlueprint(fold.BoardVersion+terrace.Blueprint().Substring(2),out _) &&
                        fold.TryShore(false,out var dryFold) && dryFold.SameSurvey(inner) &&
                        dryFold.TryShore(true,out var restoredFold) && restoredFold.SameSurvey(fold),
                        "Folded terrace identity, editor round trip or scale changed");
                    var estuary=fold.WithEstuary();
                    Require(!fold.Estuary && estuary.Estuary && estuary.Folded && estuary.Coastal &&
                        estuary.BoardVersion==RidgeMap.EstuaryVersion && !estuary.SameSurvey(fold) &&
                        estuary.WithFolds()==estuary && estuary.WithEstuary()==estuary &&
                        estuary.WithFrontier(false,false).WithFrontier(true,true).SameSurvey(estuary) &&
                        changed.WithEstuary().SameSurvey(estuary.AtScale().WithScale(physical)) &&
                        RidgeMap.TryBlueprint(estuary.Blueprint(),out var estuaryCopy) && estuaryCopy.SameSurvey(estuary) &&
                        !RidgeMap.TryBlueprint(fold.BoardVersion+estuary.Blueprint().Substring(2),out _) &&
                        !RidgeMap.TryBlueprint(estuary.BoardVersion+fold.Blueprint().Substring(2),out _) &&
                        estuary.TryShore(false,out var dryEstuary) && dryEstuary.SameSurvey(inner) &&
                        dryEstuary.TryShore(true,out var restoredEstuary) && restoredEstuary.SameSurvey(estuary),
                        "Estuary identity, editor round trip or scale changed");
                }
            }
            // Keep both ends of every assigned survey family distinct.
            var prior=RidgeMap.Generate(RidgeMap.ShelfVariants-1).WithFrontier(true,true).WithCoast().WithRelief();
            var first=RidgeMap.Generate(615,true).WithFrontier(false,false).WithCoast().WithCapes();
            int extension=RidgeMap.Fields-1;
            Require(prior[extension]+1==first[extension] && first.BoardVersion==RidgeMap.CapeVersion,
                $"Expected adjacent survey extensions, got {prior[extension]} and {first[extension]}");
            Require(RidgeMap.TryBlueprint(prior.Blueprint(),out var previous) && previous.SameSurvey(prior),
                $"Final v14 survey {prior.Code} failed to reopen");
            Require(first.Playable() && RidgeMap.TryBlueprint(first.Blueprint(),out var next) && next.SameSurvey(first),
                $"First headland profile {first.Code} failed to reopen");
            // Generate certifies the original shelf. A new coast on the same
            // shelf still needs a playable survey before it can be loaded.
            var blocked=RidgeMap.Generate(0).WithFrontier(false,false).WithCoast().WithCapes();
            Require(blocked[extension]==first[extension] && !blocked.Playable() &&
                !RidgeMap.TryBlueprint(blocked.Blueprint(),out _),
                $"Invalid geometry accepted on assigned extension {blocked[extension]} ({blocked.Code})");
            var last=prior.WithCapes();
            var line=last.Blueprint();
            Require(RidgeMap.TryBlueprint(line,out var final) && last.SameSurvey(final),
                $"Final headland profile {last.Code} failed to reopen");
            var start=first.WithHeadlands();
            var end=last.WithHeadlands();
            // Both trials still exist on their sealed builds. No endpoint
            // of either retired family may decode as a current survey.
            var active=start.Blueprint();
            var header=active[..(active.LastIndexOf(',')+1)];
            int count=end[extension]-start[extension]+1;
            int lower=last[extension]+1;
            Require(start[extension]-lower==2*count,"Headland trial interval was reused or expanded");
            foreach(int field in new[]{lower,lower+count-1,lower+count,start[extension]-1})
            {
                Require(!RidgeMap.TryBlueprint(header+field,out _),"Retired blueprint accepted");
                int[] raw=Enumerable.Range(0,RidgeMap.Fields).Select(i=>start[i]).ToArray();
                raw[extension]=field;
                bool rejected=false;
                try { _=new RidgeMap(raw); }
                catch(ArgumentException) { rejected=true; }
                Require(rejected,"Retired wire survey accepted");
            }
            Require(start[extension]>last[extension] &&
                RidgeMap.TryBlueprint(start.Blueprint(),out var a) && a.SameSurvey(start) &&
                RidgeMap.TryBlueprint(end.Blueprint(),out var b) && b.SameSurvey(end),
                $"Headland profile range {start[extension]} to {end[extension]} did not reopen");
            var invalid=blocked.WithHeadlands();
            Require(invalid[extension]==start[extension] && !invalid.Playable() &&
                !RidgeMap.TryBlueprint(invalid.Blueprint(),out _),"Unplayable headlands accepted");
            line=end.Blueprint();
            Require(!RidgeMap.TryBlueprint(line[..(line.LastIndexOf(',')+1)]+(end[extension]+1),out _),
                $"Gullies read as v16 on extension {end[extension]+1}");

            // This is the first profile family that crosses the byte boundary.
            // Verify the actual public integers and canonical blueprint round trip.
            var g0=start.WithGullies();
            var g1=end.WithGullies();
            var narrow=g1.WithFrontier(false,true);
            var wide=g0.WithFrontier(true,false);
            Require(g0[extension]==end[extension]+1 && g1[extension]==end[extension]+count &&
                narrow[extension]==byte.MaxValue && wide[extension]==byte.MaxValue+1,
                "Unexpected erosion survey interval");
            foreach(var survey in new[]{g0,narrow,wide,g1})
            {
                var wire=new RidgeMap(Enumerable.Range(0,RidgeMap.Fields).Select(i=>survey[i]).ToArray());
                Require(wire.Gullies && wire.SameSurvey(survey) &&
                    RidgeMap.TryBlueprint(survey.Blueprint(),out var read) && read.SameSurvey(wire),
                    $"Eroded survey changed on extension {survey[extension]}");
            }
            var wrong=invalid.WithGullies();
            Require(!wrong.Playable() && !RidgeMap.TryBlueprint(wrong.Blueprint(),out _),
                "Unplayable eroded survey accepted");
            var apron=g0.WithOutcrops();
            var terminal=g1.WithOutcrops();
            Require(apron[extension]==g1[extension]+1 && terminal[extension]==g1[extension]+count &&
                RidgeMap.TryBlueprint(apron.Blueprint(),out var opener) && opener.SameSurvey(apron) &&
                RidgeMap.TryBlueprint(terminal.Blueprint(),out var closer) && closer.SameSurvey(terminal) &&
                !RidgeMap.TryBlueprint(wrong.WithOutcrops().Blueprint(),out _),"Outcrop profile bounds");
            var landward=apron.WithForeland();
            var seaward=terminal.WithForeland();
            Require(landward[extension]==terminal[extension]+1 && seaward[extension]==terminal[extension]+count &&
                RidgeMap.TryBlueprint(landward.Blueprint(),out var openLand) && openLand.SameSurvey(landward) &&
                RidgeMap.TryBlueprint(seaward.Blueprint(),out var openSea) && openSea.SameSurvey(seaward) &&
                !RidgeMap.TryBlueprint(wrong.WithForeland().Blueprint(),out _),"Foreland profile bounds");
            var firstShelf=landward.WithTerraces();
            var lastShelf=seaward.WithTerraces();
            Require(firstShelf[extension]==seaward[extension]+1 && lastShelf[extension]==seaward[extension]+count &&
                RidgeMap.TryBlueprint(firstShelf.Blueprint(),out var lowShelf) && lowShelf.SameSurvey(firstShelf) &&
                RidgeMap.TryBlueprint(lastShelf.Blueprint(),out var highShelf) && highShelf.SameSurvey(lastShelf) &&
                !RidgeMap.TryBlueprint(wrong.WithTerraces().Blueprint(),out _),"Terrace profile bounds");
            var firstFold=firstShelf.WithFolds();
            var lastFold=lastShelf.WithFolds();
            Require(firstFold[extension]==lastShelf[extension]+1 && lastFold[extension]==lastShelf[extension]+count &&
                RidgeMap.TryBlueprint(firstFold.Blueprint(),out var innerFold) && innerFold.SameSurvey(firstFold) &&
                RidgeMap.TryBlueprint(lastFold.Blueprint(),out var outerFold) && outerFold.SameSurvey(lastFold) &&
                !RidgeMap.TryBlueprint(wrong.WithFolds().Blueprint(),out _),"Folded profile bounds");
            var firstEstuary=firstFold.WithEstuary();
            var lastEstuary=lastFold.WithEstuary();
            Require(firstEstuary[extension]==lastFold[extension]+1 && lastEstuary[extension]==lastFold[extension]+count &&
                RidgeMap.TryBlueprint(firstEstuary.Blueprint(),out var innerEstuary) && innerEstuary.SameSurvey(firstEstuary) &&
                RidgeMap.TryBlueprint(lastEstuary.Blueprint(),out var outerEstuary) && outerEstuary.SameSurvey(lastEstuary),
                "Estuary profile bounds");
            var extra=Enumerable.Range(0,RidgeMap.Fields).Select(i=>lastEstuary[i]).ToArray();
            extra[extension]++;
            bool refused=false;
            try { _=new RidgeMap(extra); }
            catch(ArgumentException) { refused=true; }
            line=lastEstuary.Blueprint();
            Require(refused && !RidgeMap.TryBlueprint(line[..(line.LastIndexOf(',')+1)]+extra[extension],out _),
                $"Unassigned extension {extra[extension]} accepted");
        }

        // Menu draws are signed. Replay the accepted public seed independently
        // of the retries, then exercise the same cover edit made by Admin.
        private static void FreshCoasts()
        {
            int cover=RidgeConfig.Standard.CoverCount;
            var field=RidgeConfig.Setting(RidgeConfig.CoverIndex);
            int change=cover==field.Min ? field.Max : field.Min;
            int edits=0;
            foreach(int seed in new[]{int.MinValue,-76039,int.MaxValue})
            foreach(bool compact in new[]{false,true})
            {
                Require(RidgeMap.TryRollBoard(seed,compact,cover,null,out var map) &&
                    map.Estuary && map.Expanded && map.Rich && map.Capacity==RidgeMap.MaxStarts &&
                    map.Width==RidgeMap.WidthMetres(compact,true) && map.CoverCount==cover &&
                    map.SourceSeed is int accepted && map.SameSurvey(RidgeMap.Generate(accepted,compact,cover)
                        .WithFrontier(true,true).WithCoast().WithEstuary()),
                    $"Fresh roll seed={seed} compact={compact} returned v{map.BoardVersion} {map.Code}");
                if(map.Resite(map.Station,change,compact,out var edited))
                {
                    Require(edited.Estuary && edited.CoverCount==change && edited.SourceSeed==map.SourceSeed &&
                        RidgeMap.TryBlueprint(edited.Blueprint(),out var loaded) && loaded.SameSurvey(edited) &&
                        edited.Resite(map.Station,cover,compact,out var original) && original.SameSurvey(map),
                        $"Cover edit changed survey generation seed={seed} compact={compact} {map.Code}");
                    edits++;
                }
                else Require(edited==map,"Refused cover edit replaced the original survey");
                Require(!map.Resite(map.Station,field.Max+field.Step,compact,out var kept) && kept==map,
                    "Invalid cover edit replaced the original survey");
                Console.WriteLine($"ESTUARY draw={seed} compact={compact} seed={map.SourceSeed} board={map.Code}");
            }
            Require(edits>0,"No estuary accepted a legal cover edit");
        }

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
                ReliefSurveys();
                FreshCoasts();
                var basis=RidgeMap.Generate(68231,false,ore.CoverCount).WithFrontier(true,true).WithCoast();
                Require(RidgeMap.TryRollBoard(68231,false,ore.CoverCount,null,out var regular) &&
                    regular.BoardVersion==RidgeMap.EstuaryVersion && regular.Estuary &&
                    regular.SameSurvey(basis.WithEstuary()),"Fresh coastal roll lost the default estuary");
                Require(regular.TryShore(false,out var inlandDraft) &&
                    RidgeMap.TryRollBoard(615,true,ore.CoverCount,inlandDraft,out var nextDraft) &&
                    !nextDraft.Coastal && nextDraft.TryShore(true,out var restoredCoast) && restoredCoast.Estuary &&
                    restoredCoast.SameSurvey(RidgeMap.Generate(615,true,ore.CoverCount)
                        .WithFrontier(true,true).WithCoast().WithEstuary()),
                    "Rolling a new inland draft lost the chosen coast");
                Require(RidgeMap.TryRollBoard(68231,false,ore.CoverCount,null,out var coast,relief:true) &&
                    coast.BoardVersion==RidgeMap.ReliefVersion && coast.SameSurvey(basis.WithRelief()),
                    "Roll the explicit relief survey");
                foreach(var template in new[]{basis,basis.WithFlanks(),basis.WithBights(),coast,coast.WithCapes(),
                    coast.WithHeadlands(),coast.WithGullies(),coast.WithOutcrops(),coast.WithForeland(),
                    coast.WithTerraces(),coast.WithFolds(),regular})
                    Require(RidgeMap.TryRollBoard(68231,false,ore.CoverCount,template,out var rolled) &&
                        rolled.SameSurvey(template),"Reroll changed the selected coastal profile");
                FlankSurvey(RidgeMap.Generate(68231,false,ore.CoverCount).WithFrontier(true,true).WithCoast().WithBights());
                var previous=RidgeMap.Generate(615,true).WithFrontier(false,false).WithCoast().WithFlanks();
                FlankSurvey(previous);
                var bights=previous.WithBights();
                FlankSurvey(bights);
                Require(bights.Coast!.Land.Length>previous.Coast!.Land.Length &&
                    Enumerable.Range(0,previous.SiteTotal).All(i=>previous.Site(i)==bights.Site(i)),
                    "Missing physical shoulders or moved a surveyed deposit");
                // A dock fits at the basin centre even if the next cape
                // prevents the ferry from moving along the same beach.
                var bay=RidgeMap.Generate(68231,true).WithFrontier(true,true).WithCoast().WithBights()
                    .AtScale().WithSites(Array.Empty<RidgeSite>());
                int y=bay.Home(1).Y;
                var face=bay.Coast!.Shores.ToArray().Single(e=>e.Region==1 && e.DX==1 &&
                    (uint)(y-e.Y)<e.Length);
                Require(RidgeFleet.TryLanding(bay,face.X,y+5700,out _),"Lost the offset ferry landing");
                Require(!previous.Bights && previous.Code!=bights.Code &&
                    previous.TryShore(false,out var land) && land.TryShore(true,out var roundTrip) &&
                    roundTrip.Blueprint()==previous.Blueprint() &&
                    RidgeMap.TryBlueprint(previous.Blueprint(),out var saved) && saved.Code==previous.Code &&
                    !RidgeMap.TryBlueprint("12"+bights.Blueprint().Substring(2),out _) &&
                    !RidgeMap.TryBlueprint("13"+previous.Blueprint().Substring(2),out _),
                    "Shore profile changed across a saved or edited v12 survey");
                var a=coast.WithCapacity(5);
                Require(a.TryShore(false,out var inland) && inland.Relief && !inland.Coastal &&
                    inland.TryShore(true,out var returned) && returned.Blueprint()==a.Blueprint(),
                    "Changing the shore moved the original survey");
                Require(RidgeMap.TryBlueprint(inland.Blueprint(),out var savedInland) &&
                    savedInland.Blueprint()==inland.Blueprint() && savedInland.TryShore(true,out var freshCoast) &&
                    freshCoast.SameSurvey(a) && freshCoast.SameSurvey(inland.WithCoast()),
                    "Saved inland relief lost its coastal generation");
                Require(RidgeMap.TryRollBoard(615,true,initial.CoverCount,inland,out var b) &&
                    b.Relief && !b.Coastal && b.Expanded==a.Expanded && b.Rich==a.Rich && b.Capacity==a.Capacity &&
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
                    var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,loadedA.Setup,false,loadedA.Map,0);
                    var other=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,loadedA.Setup,false,loadedA.Map,
                        seat==0 ? 1 : RidgeMap.StartsPerBank);
                    Require(game.View(seat).HomePad!=other.View(seat).HomePad &&
                        game.View(1-seat).HomeFor(seat)<0 &&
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

                // A valid coastal survey can still strand a starting guard.
                // The west yard faces south and the fourth cover group reaches
                // into the first guard's deployment point on a compact map.
                var plan=new int[RidgeMap.Fields];
                plan[0]=RidgeMap.CompactInset;
                plan[12]=-3;   // west yard orientation
                plan[20]=-100; // west cover offset
                plan[^1]=1;    // first shelf shape
                var blocked=new RidgeMap(plan).WithFrontier(true,true).WithCoast();
                var exit=blocked.ExitAt(RidgeLayout.Candidate(0,0),0);
                var guard=blocked.GuardStart(0,0);
                bool Reachable(RidgeMap map)=>map.Route(exit.X,exit.Y,guard.X,guard.Y)!=null;
                Require(!blocked.Blocked(exit.X,exit.Y) && blocked.Blocked(guard.X,guard.Y) &&
                    !Reachable(blocked) && !blocked.Playable(),"Expected an inaccessible west guard");
                Require(blocked.Resite(blocked.Station,blocked.CoverCount-1,true,out var open) &&
                    open.GuardStart(0,0)==guard && open.ExitAt(RidgeLayout.Candidate(0,0),0)==exit && Reachable(open) &&
                    !open.Resite(open.Station,blocked.CoverCount,true,out var unchanged) && unchanged==open,
                    "Unreachable cover edit changed the playable survey");

                // Reuse the real named record and its ore profile. Change only
                // the slot and survey, including its public ID and file digest.
                Require(host.TrySaveBoard(title,open,ore,out int goodSlot,out error) && goodSlot==6,
                    "Save reachable control after failed copies "+error);
                Require(reopened.TryOpenBoard(0,local,out _,out var active,out _) && active.Slot==goodSlot && active.HasDeposits &&
                    active.Map.Blueprint()==open.Blueprint() && active.Setup.CoverCount==open.CoverCount,
                    "Cannot open reachable control");
                string good=File.ReadAllText(Slot(goodSlot));
                Require(!host.TrySaveBoard(title,blocked,ore,out int refused,out string saveError) &&
                    refused==0 && saveError.Contains("route",StringComparison.OrdinalIgnoreCase) && !File.Exists(Slot(7)),
                    "Saving unreachable terrain published a slot or missed the route warning");
                string bad=good.Substring(good.IndexOf('\n')+1)
                    .Replace("# Local revision 00000006\n","# Local revision 00000007\n")
                    .Replace(open.Blueprint(),blocked.Blueprint())
                    .Replace("# Board 1 "+open.Code,"# Board 1 "+blocked.Code);
                WriteChecked(7,bad);
                Require(!reopened.TryOpenBoard(0,active.Setup,out int latest,out var invalidMap,out string loadError),
                    "Unreachable named board accepted");
                Require(latest==7 && invalidMap.Slot==0 && !string.IsNullOrWhiteSpace(loadError),
                    "Missing slot or diagnostic for unreachable board");
                Require(File.ReadAllText(Slot(goodSlot))==good &&
                    reopened.TryOpenBoard(goodSlot,local,out _,out var restored,out _) && restored.Title==active.Title &&
                    restored.Map.Blueprint()==active.Map.Blueprint() && restored.Setup.Equals(active.Setup) &&
                    restored.Map.Agreement(restored.Setup)==active.Map.Agreement(active.Setup) && Reachable(restored.Map),
                    "Unreachable latest slot damaged the previous map or rules");
                Console.WriteLine($"PASS unreachable v{blocked.BoardVersion} {blocked.Code} guard {guard}, " +
                    $"kept {open.Code} rules {active.Setup.Digest}. Save returned '{saveError}' Load returned '{loadError}'");
                Console.WriteLine($"PASS named maps {a.Code} coast / {b.Code} inland, optional ore, A after B, " +
                    "private starts on both banks, preserved v4/v5 slots, 11 malformed latest copies rejected");
            }
            finally { root.Delete(true); }
        }
    }
}
