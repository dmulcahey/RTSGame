#nullable enable
namespace Crossing
{
    internal readonly partial struct RuleQuery
    {
        internal RidgeRecruitment Recruitment =>
            game!=null ? game.Recruitment(Seat) : RidgeRecruitment.From(view!);

        internal RidgeHarvestFacts HarvestFacts(int carrier) =>
            game!=null ? game.HarvestFacts(Seat,carrier:carrier) : new RidgeHarvestFacts(view!);

        internal (int Power,int Compute) Supplies =>
            game!=null ? game.FieldSupplies(Seat) : (view!.PowerSupply,view!.ComputeSupply);

        // Permit and return-pad checks visit only mover payloads. Keep
        // public previews on the supplied, already authorized generation.
        internal bool NextMover(ref int index,out FieldDetail load)
        {
            if(game!=null) return game.NextMover(Seat,ref index,out load);
            var rows=view!.Contacts;
            while(index<rows.Length)
            {
                var c=rows[index++];
                if(c.Seat!=Seat || c.Kind!=Hull.Mover) continue;
                load=c.Detail;
                return true;
            }
            load=default;
            return false;
        }

        internal bool StandingGrove(int id)
        {
            if(!RidgeFeature.IsGrove(id) || !RidgeFeature.Exists(Layout,id)) return false;
            if(game!=null) return game.StandingGrove(Seat,id);
            return id<view!.Features.Length && view.Features[id].Seen && view.Features[id].Health>0;
        }

        internal bool HasResident(int host,bool waiting=false)
        {
            if(game!=null) return game.HasResident(Seat,host,waiting);
            var report=view!;
            foreach(var guest in report.Residents)
                if(guest.Host==host && (!waiting || !guest.Leaving) &&
                    RidgeShelter.HostedBySeat(report,guest)) return true;
            return false;
        }

        internal bool Sheltered(Hull kind)
        {
            if(game!=null) return game.Sheltered(Seat,kind);
            var report=view!;
            foreach(var guest in report.Residents)
                if(guest.Kind==kind && RidgeShelter.HostedBySeat(report,guest)) return true;
            return false;
        }
    }

    public sealed partial class Duel
    {
        internal (int Power,int Compute) FieldSupplies(int seat)
        {
            // Match a paused grid preview without touching simulation budgets.
            GridBudgetFor(seat,gridPreview);
            return (gridPreview.PowerSupply,gridPreview.ComputeSupply);
        }

        internal bool NextMover(int seat,ref int index,out FieldDetail load)
        {
            var rows=units.ForSeat(seat).Landmarks;
            while(index<rows.Count)
            {
                var actor=rows[index++];
                if(actor.Kind!=Hull.Mover || actor.Health<=0) continue;
                load=actor.Detail;
                return true;
            }
            load=default;
            return false;
        }

        internal bool StandingGrove(int seat,int id)
        {
            if(!HasFeature(id)) return false;
            var grove=ReportedFeature(seat,false,id,default);
            return grove.Seen && grove.Health>0;
        }

        internal bool HasResident(int seat,int host,bool waiting)
        {
            var site=Find(host);
            if(site==null || site.Seat!=seat || site.Health<=0 || site.Room is not Quarters room) return false;
            foreach(var guest in room.Guests) if(!waiting || !guest.Leaving) return true;
            return false;
        }

        internal bool Sheltered(int seat,Hull kind) => HousedCount(seat,kind)>0;
    }
}
