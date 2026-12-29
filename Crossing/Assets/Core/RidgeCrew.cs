#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Crossing
{
    // A private seat summary. The vehicle ID may change during a refit.
    // Zero lineage is deliberately the absence of a disclosed record.
    public struct CrewInfo
    {
        public const int Size = 5, RollLimit = 8, TopRank = 2;
        public int Lineage, Members, Originals, Replacements, Credits, Honours, Rank;

        public static int Complement(Hull kind) => kind == Hull.Lead ? 1 : RidgeStats.Mobile(kind) ? Size : 0;

        // A surviving squad can be below complement. Only an entry on
        // the honour roll has no hull, no living members and no live rank.
        internal bool ValidFor(Hull? hull,int veteran)
        {
            if(Lineage<=0 || Members<0 || (uint)Originals>Members || Replacements<0 || Credits<0 ||
                (uint)Honours>TopRank || (uint)Rank>Honours) return false;
            return hull is Hull kind
                ? kind<=RidgeDesigns.Last && Members>0 && Members<=Complement(kind) &&
                    Replacements>=Members-Originals && Rank==veteran
                : Members==0 && Rank==0;
        }

        internal static bool ValidLosses(int lost,int evacuated) => lost>=0 && evacuated>=0;

        internal static CrewInfo Initial(int lineage,int size,int rank) => new CrewInfo
        {
            Lineage=lineage, Members=size, Originals=size, Rank=rank, Honours=rank
        };

        public string Name(Side side) => Lineage == 0 ? "" :
            (side == Side.Custodians ? "CU-" : "FS-") + Lineage.ToString("D3", CultureInfo.InvariantCulture);
    }

    internal sealed partial class CrewRecord
    {
        // Keep the casualty cursor across repairs and refits. New hands
        // join at the back so the last original also takes a turn.
        private readonly (int Rank, int Service)[] stations;
        private int first;
        internal CrewInfo Info;
        internal int Capacity => stations.Length;
        internal ref (int Rank, int Service) Station(int i) => ref stations[(first + i) % Capacity];

        internal CrewRecord(CrewInfo info, int service)
        {
            Info = info;
            stations = new (int, int)[info.Members];
            for (int i = 0; i < info.Members; i++)
                stations[i] = (info.Rank, service);
        }

        internal void Lose(int casualties)
        {
            for (int i = 0; i < casualties; i++) Station(i) = default;
            first = (first + casualties) % Capacity;
            Info.Members -= casualties;
            Info.Originals = Math.Max(0, Info.Originals - casualties);
        }

        // Use the full complement as denominator, even after casualties.
        // A trained survivor retains a first-rank contribution. Replacements
        // and vacant seats do not inherit the old specialist bonus.
        internal (int Rank,int Service) Rating()
        {
            int sum=0, service=0;
            for(int i=0;i<Info.Members;i++)
            {
                var station=Station(i);
                sum+=station.Rank;
                service=Math.Max(service,station.Service);
            }
            return (sum==0 ? 0 : Math.Max(1,(sum+Capacity/2)/Capacity),service);
        }
    }

    public sealed partial class Duel
    {
        private readonly Queue<CrewInfo>[] honourRoll;

        // Reading, including a paused view or AI query, cannot create a
        // record or take casualties. Only actual simulation events do so.
        private static CrewInfo CrewStatus(Unit u)
        {
            int size = CrewInfo.Complement(u.Kind);
            if (size == 0) return default;
            return u.Crew?.Info ?? CrewInfo.Initial(u.Id,size,u.Veteran);
        }

        private sealed partial class Unit
        {
            // In-place changes (including credits at top rank) can leave the
            // record identity and every other owner field unchanged. Mark the
            // owner before exposing a mutable roster, even after a pose write.
            internal CrewRecord EditCrew()
            {
                ReportChanged();
                return report.Crew ??= new CrewRecord(CrewStatus(this), Service);
            }
        }

        private static void CrewRank(Unit u, CrewRecord crew)
        {
            var (rank,service)=crew.Rating();
            crew.Info.Rank = u.Veteran = rank;
            crew.Info.Honours = Math.Max(crew.Info.Honours, rank);
            u.Service = service;
        }

        private static int Staffed(Unit u) =>
            (int)(((long)u.Health * CrewInfo.Complement(u.Kind) + u.Maximum - 1) / u.Maximum);

        // The volley resolves before the personnel change. A fatal loss
        // goes through CrewLost even if no shot was involved (e.g. collapse).
        private static void CrewDamage(Unit u)
        {
            if (!RidgeStats.Mobile(u.Kind) || u.Health <= 0) return;
            int count = Staffed(u);
            if (count >= CrewStatus(u).Members) return;
            var crew = u.EditCrew();
            crew.Lose(crew.Info.Members - count);
            CrewRank(u, crew);
        }

        // Called after a paid, positive repair pulse or completed equipment
        // refit only. Neither a health edit nor a queued job can fill a seat.
        private static void CrewRepair(Unit u)
        {
            if (!RidgeStats.Mobile(u.Kind) || u.Health <= 0 || u.Crew == null) return;
            int members = u.Crew.Info.Members, count = Staffed(u);
            if (members == 0 || count <= members) return;
            var crew = u.EditCrew();
            crew.Info.Replacements += count - members;
            crew.Info.Members = count;
            CrewRank(u, crew);
        }

        private int CrewThreshold(Hull kind) => kind is Hull.Worker or Hull.Skimmer ||
            RidgeDesigns.Added(kind) && !RidgeStanding.Armed(kind) ? Config.VeteranWork : Config.VeteranKills;

        // Only the existing first-lethal, completed delivery and paid work
        // paths call RidgeCredit. Each living member learns once per event.
        private void CrewCredit(Unit u)
        {
            if (!RidgeStats.Mobile(u.Kind) || u.Health <= 0) return;
            var crew = u.EditCrew();
            int required = CrewThreshold(u.Kind);
            crew.Info.Credits++;
            for (int i = 0; i < crew.Info.Members; i++)
            {
                ref var station = ref crew.Station(i);
                if (station.Rank == CrewInfo.TopRank || ++station.Service < required) continue;
                station.Service = 0;
                station.Rank++;
            }
            CrewRank(u, crew);
        }

        private void CrewTransfer(Unit donor, Unit child)
        {
            var crew = donor.EditCrew();
            int previous = CrewThreshold(donor.Kind), next = CrewThreshold(child.Kind);
            // Carry the fraction toward the next rank across different roles.
            // A retuned threshold never grants a promotion at the workbench.
            for (int i = 0; i < crew.Info.Members; i++)
            {
                ref var station = ref crew.Station(i);
                station.Service = Math.Min(next - 1, station.Service * next / previous);
            }
            donor.Crew = null;
            child.Crew = crew;
            CrewRank(child, crew);
            CrewRepair(child);
        }

        private void CrewLost(Unit u)
        {
            if (!RidgeStats.Mobile(u.Kind))
            {
                // A quoted emergency conversion owns its donor through a
                // blocked exit. Destruction retires the donor exactly once.
                foreach (var job in u.Training)
                    if (job.Donor != null) CrewLost(job.Donor);
                return;
            }
            if (CrewStatus(u).Members == 0) return;
            var crew = u.EditCrew();
            crew.Info.Members = crew.Info.Originals = crew.Info.Rank = 0;
            var history = honourRoll[u.Seat];
            if (history.Count == CrewInfo.RollLimit) history.Dequeue();
            history.Enqueue(crew.Info);
        }

        private CrewInfo[] CrewHistory(int seat)
        {
            var history = honourRoll[seat];
            return history.Count == 0 ? Array.Empty<CrewInfo>() : history.ToArray();
        }
    }
}
