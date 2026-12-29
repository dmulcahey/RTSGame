#nullable enable
using System;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Staged geometry from the obstructed 68231C East order. The survey
        // changed. Keep the original physical lip, work stand and ore box,
        // using a current dry type-3 ID rather than an old slot number.
        internal void CheckAngledFrontage()
        {
            int mineral=0;
            while(mineral<DrySites && DepositClass(mineral).Type!=3)mineral++;
            if(mineral==DrySites)throw new InvalidOperationException("Missing dry alloy class.");
            var box=new[]{(mineral,221905,-1136024)};
            var stand=(X:214289,Y:-1114071);
            var turn=(X:stand.X,Y:stand.Y+ReliefPitch);
            Quay Bearing(int heading)
            {
                var lip=new ShoreSite(207456,-1128443,-1,0,1,heading,Scale);
                var centre=lip.At(lip.Pier.Offset);
                var body=new RidgeSite(0,1,Hull.Dock,centre.X,centre.Y,heading,Scale);
                return new Quay(body,stand,turn);
            }
            var normal=Bearing(2883);
            var rotated=Bearing(2843);
            if(!normal.Clear(this,default) || normal.Clear(this,box) || !rotated.Clear(this,box) ||
               rotated.Clear(this,new[]{(mineral,turn.X,turn.Y)}))
                throw new InvalidOperationException("Dock body, angled alternative or loaded turn lost.");
        }
    }

    public static partial class DuelChecks
    {
        // Keep admissible physical service independent of nominal allocation.
        // The private draw may differ. Legal viewers see only disclosed rows.
        internal static void DepositAccessChecks()
        {
            var map=RidgeMap.Generate(68231,true);
            map.CheckAngledFrontage();
            foreach(int pad in map.Homelands)
            {
                var home=map.Pad(pad);
                Require(map.InHomeland(pad,home.X,home.Y),"Candidate disconnected from its own ground");
                Require(!map.InHomeland(pad,home.X,map.Top-RidgeLayout.Clearance),"Off-chart home accepted");
            }
            var first=map.WithPrivateDeposits();
            var second=map.WithPrivateDeposits();
            var a=first.WithDisclosedDeposits(default);
            var b=second.WithDisclosedDeposits(default);
            int changed=0;
            for(int i=0;i<map.SiteTotal;i++)
            {
                Require(!a.TrySite(i,out _) && !b.TrySite(i,out _),"Private ore visible before discovery");
                if(first.Site(i)==second.Site(i)) continue;
                ++changed;
                var reveal=default(SeamMask).With(i);
                Require(first.WithDisclosedDeposits(reveal).Site(i)==first.Site(i) &&
                    second.WithDisclosedDeposits(reveal).Site(i)==second.Site(i) &&
                    !a.TrySite(i,out _) && !b.TrySite(i,out _),"Wrong or retrospectively visible discovery");
            }
            Require(changed>0 && a.SameDeposits(b),"Private twins lost equal public ground");
            var rows=new (int Id,int X,int Y)[map.SiteTotal];
            var yields=new ushort[map.SiteTotal];
            var field=first.ForDeployment();
            for(int i=0;i<rows.Length;i++)
            {
                var p=first.Site(i);
                rows[i]=(i,p.X,p.Y);
                yields[i]=first.DepositYield(i);
                if(first.WetNode(i))continue;
                var left=first.PickupAt(i,0);
                var right=first.PickupAt(i,RidgeLayout.SlotCount-1);
                Require(map.ExtractionAccess(p.X,left.Y) &&
                    RidgeConvoy.Clear(field,Hull.Worker,left.X,left.Y,right.X,right.Y) &&
                    RidgeConvoy.Clear(field,Hull.Worker,right.X,right.Y,left.X,left.Y),
                    $"Physical loading row {i} has no reversible worker frontage.");
            }
            Require(first.SameDeposits(map.WithDeposits(rows,true,yields)),"Reconstructed authority lost private placement.");
            rows[0].Y=map.Top-RidgeLayout.Clearance;
            bool refused=false;
            try { _=map.WithDeposits(rows,true,yields); }
            catch(ArgumentException) { refused=true; }
            Require(refused,"Off-chart private placement accepted.");
            Console.WriteLine("PASS DEPOSIT_ACCESS twins 68231C hidden rows differ "+changed);
        }
    }
}
