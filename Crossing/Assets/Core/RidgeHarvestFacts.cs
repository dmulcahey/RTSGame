#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // One quote, one seat. For an existing report read its contacts in place.
    // Inside the simulation copy only destination claims, operating receivers,
    // the requested carrier and visible guns. No claim survives the quote.
    internal readonly struct RidgeHarvestFacts
    {
        internal readonly struct Stand
        {
            internal readonly int Id, X, Y, Heading;
            internal readonly Hull Kind;
            internal Stand(int id,Hull kind,int x,int y,int heading=0)
            { Id=id; Kind=kind; X=x; Y=y; Heading=heading; }
            internal static bool Receiver(Hull kind,int ticks,int health) =>
                ticks==0 && health>0 && RidgeStanding.Producer(kind);
            internal static bool Reserves(Hull kind) => RidgeStats.Mobile(kind) && !RidgeStats.Marine(kind);
        }

        internal readonly RidgeMap Layout;
        internal readonly RidgeConfig Config;
        internal readonly Side Own;
        internal readonly int Seat, Bank, HomePad, Amount, Warnings;
        internal readonly bool Observed, Closed;
        private readonly DuelView.ContactList contacts;
        private readonly Stand[]? stands;
        private readonly int count, hostiles;
        private readonly Contact? carrier;

        internal RidgeHarvestFacts(DuelView report,int node=-1)
        {
            Seat=report.Seat; Bank=report.BankOf(Seat); Own=report.Own; Layout=report.Layout; Config=report.Config;
            HomePad=report.HomePad; Closed=RidgeActions.KilnClosed(report.HomeWorks);
            Observed=report.Observed(node);
            Amount=(uint)node<report.Remaining.Length ? report.Remaining[node] : -1;
            hostiles=report.HostileMask;
            contacts=report.Units; count=contacts.Length; stands=null; carrier=null;
            Warnings=0;
            for(int i=0;i<report.Passages.Length;i++)
                if(report.Passages[i].Warning>0) Warnings|=1<<i;
        }

        internal RidgeHarvestFacts(int seat,int bank,int hostileMask,Side own,RidgeMap layout,RidgeConfig config,int pad,
            bool closed,int warnings,bool observed,int amount,Stand[] positions,int used,Contact? target,Contact[] threats)
        {
            hostiles=hostileMask;
            Seat=seat; Bank=bank; Own=own; Layout=layout; Config=config; HomePad=pad; Closed=closed;
            Warnings=warnings; Observed=observed; Amount=amount;
            stands=positions; count=used; carrier=target; contacts=threats;
        }

        internal Contact? Carrier(int id)
        {
            if(stands!=null) return carrier?.Id==id ? carrier : null;
            foreach(var c in contacts)
                if(c.Id==id && c.Seat==Seat && c.Kind==Hull.Thimble && c.Health>0) return c;
            return null;
        }

        internal bool Safe(int speed,int x,int y,Stack<(int X,int Y)> path) =>
            FrontierCampus.Safe(Layout,Config,hostiles,contacts,speed,x,y,path);

        internal int Count => count;
        internal bool Receiver(int index,out RidgeSite site)
        {
            site=default;
            if(stands!=null)
            {
                var s=stands[index];
                if(!RidgeStanding.Producer(s.Kind)) return false;
                site=new RidgeSite(Layout.WorldScale,s.Id,Seat,s.Kind,s.X,s.Y,s.Heading,Layout.Scale,bank:Bank);
            }
            else
            {
                var c=contacts[index];
                if(c.Seat!=Seat || !Stand.Receiver(c.Kind,c.BuildTicks,c.Health)) return false;
                site=new RidgeSite(c,bank:Bank);
            }
            return true;
        }

        internal bool Taken(Contact mover,Contact? source,int x,int y)
        {
            for(int i=0;i<count;i++)
            {
                Stand s;
                if(stands!=null) s=stands[i];
                else
                {
                    var c=contacts[i];
                    if(c.Seat!=Seat) continue;
                    s=new Stand(c.Id,c.Kind,c.TargetX,c.TargetY);
                }
                if(s.Id==mover.Id || !Stand.Reserves(s.Kind) || Layout.WorldScale && s.Id==source?.Id) continue;
                long gap=Layout.WorldScale ? Layout.Scale.Gap(mover.Kind,s.Kind) : Duel.Gap(mover.Kind,s.Kind,Layout.Scale);
                long dx=s.X-x,dy=s.Y-y;
                if(dx*dx+dy*dy<gap*gap) return true;
            }
            return false;
        }
    }

    public sealed partial class Duel
    {
        // Match the owner fields used by HarvestQuote and CargoQuote. A
        // loaded carrier without a standing assignment has no reported seam.
        private Contact HarvestContact(Unit u) => new Contact
        {
            Id=u.Id, Seat=u.Seat, Kind=u.Kind, Health=u.Health, BuildTicks=u.BuildTicks,
            X=u.MapX, Y=u.MapY, Heading=u.Heading, WorldScale=layout.WorldScale, Scale=Scale,
            Detail=u.Detail, State=u.State, Speed=u.Speed, Cargo=u.Cargo,
            NodeId=u.DropOnly ? -1 : u.NodeId, Flags=layout.WorldScale ? u.Flags : OrderFlags.None
        };

        // Harvest and formation reservations must agree with the reported
        // destination even after a paused sight change hides a repair or wreck.
        private (int X,int Y) ReportedDestination(Unit u,bool opening)
        {
            bool idle=u.RepairId>=0 && (Find(u.RepairId) is not Unit repair ||
                    opening && repair.Seat!=u.Seat || !RidgeVisible(u.Seat,repair)) ||
                u.State==Work.Salvage && VisibleWreck(u.Seat,u.WreckId)<0;
            return idle ? (u.MapX,u.MapY) : (u.TargetX,u.TargetY);
        }

        internal RidgeHarvestFacts HarvestFacts(int seat,int node=-1,int carrier=0)
        {
            bool opening=layout.FreePlacement && !BothReady;
            bool observed=false;
            int amount=(uint)node<remaining.Length ? ReportedSeam(seat,node,opening,false,out observed) : -1;
            var roads=ReportedPassages(seat,false,null,null,out int warnings);
            var stands=new RidgeHarvestFacts.Stand[units.Count];
            int count=0;
            Contact? target=null;
            List<Contact>? threats=null;
            foreach(var u in units)
            {
                if(u.Health<=0) continue;
                if(u.Seat!=seat)
                {
                    if(Hostile(seat,u.Seat) && !opening && roads.Frontier && u.BuildTicks==0 && Config.Damage(u.Kind)>0 && RidgeVisible(seat,u))
                        (threats??=new List<Contact>()).Add(new Contact
                        {
                            Seat=u.Seat, Kind=u.Kind, X=u.MapX, Y=u.MapY, Health=u.Health,
                            WorldScale=layout.WorldScale, Scale=Scale, Heading=u.Heading, Faction=sides[u.Seat],
                            FaceX=u.FaceX, FaceY=u.FaceY
                        });
                    continue;
                }
                if(u.Id==carrier && u.Kind==Hull.Thimble) target=HarvestContact(u);
                if(RidgeHarvestFacts.Stand.Receiver(u.Kind,u.BuildTicks,u.Health))
                    stands[count++]=new RidgeHarvestFacts.Stand(u.Id,u.Kind,u.MapX,u.MapY,u.Heading);
                else if(RidgeHarvestFacts.Stand.Reserves(u.Kind))
                {
                    var claim=ReportedDestination(u,opening);
                    stands[count++]=new RidgeHarvestFacts.Stand(u.Id,u.Kind,
                        claim.X,claim.Y);
                }
            }
            return new RidgeHarvestFacts(seat,BankOf(seat),HostileMask(seat),sides[seat],roads,Config,homePads[seat],
                RidgeActions.KilnClosed(works[seat]),warnings,observed,amount,stands,count,target,
                threats?.ToArray() ?? Array.Empty<Contact>());
        }
    }
}
