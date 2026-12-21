#nullable enable
using System.Collections.Generic;
using Subject = Crossing.RidgeSelection.Subject;
using Target = Crossing.RidgeSelection.Target;

namespace Crossing
{
    internal static partial class RidgeOrders
    {
        internal static bool AtRamp(DuelView v,Contact ferry) => AtRamp(v,ferry,out _);

        // A dock berth is a service stop. Only a landing can take passengers.
        internal static bool AtRamp(DuelView v,Contact ferry,out ShoreSite site)
        {
            site=default;
            return ferry.Kind==Hull.Ferry && ferry.State==Work.Idle &&
                RidgeFleet.TryRamp(v.Layout,ferry.X,ferry.Y,out site);
        }

        // Count only this seat's passengers and inbound orders. A passenger
        // retains their identity while hidden inside the host.
        internal static int FerryLoad(DuelView v,int ferry,out int aboard,out int inbound)
        {
            aboard=inbound=0;
            int load=0;
            foreach (var r in v.Residents)
                if (r.Host==ferry) { aboard++; load+=RidgeFleet.Weight(r.Kind); }
            foreach (var u in v.Units)
                if (u.Seat==v.Seat && u.BoardingId==ferry)
                { inbound++; load+=RidgeFleet.Weight(u.Kind); }
            return load;
        }

        internal static bool CanBoard(DuelView v,Contact u,Contact ferry) =>
            ferry.Seat==v.Seat && u.Seat==v.Seat && RidgeShelter.CanBoard(u.Kind,ferry.Kind) &&
            u.BoardingId!=ferry.Id && AtRamp(v,ferry) &&
            FerryLoad(v,ferry.Id,out _,out _)+RidgeFleet.Weight(u.Kind)<=v.Config.FerryCapacity;

        // Hover and actual dispatch take passengers in the same roster order.
        // An oversized passenger must not prevent a lighter one from fitting.
        private static int Board(DuelView v,IReadOnlyCollection<int> ids,Contact ferry,
            System.Func<Directive,bool>? send=null)
        {
            int room=v.Config.FerryCapacity-FerryLoad(v,ferry.Id,out _,out _);
            int count=0;
            foreach (var u in v.Units)
            {
                if (!Selected(v,ids,u) || !RidgeShelter.CanBoard(u.Kind,ferry.Kind) || u.BoardingId==ferry.Id) continue;
                int cost=RidgeFleet.Weight(u.Kind);
                if (cost>room) continue;
                if (send!=null && !send(new Directive(Maneuver.Shelter,u.Id,ferry.Id))) break;
                room-=cost;
                count++;
            }
            return count;
        }

        private static Order? FriendlyShore(DuelView v,IReadOnlyCollection<int> ids,Target target,Contact host)
        {
            if (host.Kind==Hull.Dock)
            {
                Contact? craft=null;
                foreach (var u in v.Units)
                {
                    if (!Commandable(v,ids,u) || !RidgeStats.Marine(u.Kind)) continue;
                    if (craft!=null) return new Order("Select one vessel to enter the berth.");
                    craft=u;
                }
                if (craft==null) return null;
                var coast=v.Layout.Coast;
                if (coast==null || !coast.TryDock(host.X,host.Y,out var dock,heading:v.Layout.WorldScale ? host.Heading : (int?)null) ||
                    !RidgeFleet.Navigable(v.Layout,dock.Berth.X,dock.Berth.Y,v.Seat))
                    return new Order("Choose a working dock with a clear berth.");
                return new Order(target,Maneuver.March,dock.Berth.X,dock.Berth.Y,1,
                    $"Berth {Name(craft.Kind)} #{craft.Id} at dock #{host.Id}",craft.Id);
            }
            if (host.Kind!=Hull.Ferry) return null;
            foreach (var u in v.Units)
            {
                if (!Selected(v,ids,u) || !RidgeShelter.CanBoard(u.Kind,host.Kind)) continue;
                if (!AtRamp(v,host))
                    return host.Health<host.Maximum ? null : new Order("Land the ferry on a clear shore before boarding.");
                int count=Board(v,ids,host);
                return count>0 ? new Order(target,Maneuver.Shelter,host.Id,0,count,
                    $"Board ferry #{host.Id}   ·   {count} can board   ·   Heavy units take {RidgeFleet.Weight(Hull.Heavy)} spaces") :
                    new Order("Already boarding or no room for these units.");
            }
            return null;
        }

        private static Order Land(DuelView v,IReadOnlyCollection<int> ids,Target target)
        {
            if (target.What!=Subject.Shore) return new Order("Point at a clear shoreline with room for the ramp.");
            if (!RidgeFleet.TryLanding(v.Layout,target.X,target.Y,out _))
                return new Order("The ramp or approach is blocked. Choose another stretch of shore.");
            if (ids.Count==1)
                foreach (var u in v.Units)
                    if (Selected(v,ids,u) && u.Kind==Hull.Ferry)
                    {
                        FerryLoad(v,u.Id,out int aboard,out _);
                        string task=aboard>0 ? $"Disembark {aboard} if clear" : "Park for boarding";
                        return new Order(target,Maneuver.Land,target.X,target.Y,1,
                            $"Ferry #{u.Id}   ·   {task}   ·   Esc cancels",u.Id,v.ConfigRevision);
                    }
            return new Order("Select one ferry.");
        }

        internal static bool HasLastLoad(DuelView v,Contact u,int site) =>
            u.Seat==v.Seat && u.Health>0 && u.Kind==Hull.Skimmer && u.Cargo>0 &&
            u.NodeId==site && v.Layout.WetNode(site);

        private static Order Water(DuelView v,IReadOnlyCollection<int> ids,Target target)
        {
            int owners=MarchOwners(v,target.X,target.Y,true);
            int ships=0,eligible=0,docks=0;
            foreach (var u in v.Units)
            {
                if (!Commandable(v,ids,u)) continue;
                if (RidgeStats.Marine(u.Kind))
                {
                    ships++;
                    if ((owners&(1<<u.Seat))!=0) eligible++;
                }
                if (u.Seat==v.Seat && u.Kind==Hull.Dock) docks++;
            }
            if (ships+docks==0) return new Order("Choose a vessel to sail or a dock to set a rally.");
            if (ships>0 ? eligible==0 : (owners&(1<<v.Seat))==0)
                return new Order("Point at clear water, or use Choose landing for a ferry ramp.");
            return ships>0 ? new Order(target,Maneuver.March,target.X,target.Y,eligible,
                eligible==1 ? "Sail" : $"Sail   ·   {eligible} vessels") :
                new Order(target,Maneuver.Rally,target.X,target.Y,docks,"Set a launch rally in open water");
        }
    }
}
