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
    }

    public sealed partial class Duel
    {
        private readonly Queue<CrewInfo>[] honourRoll =
            { new Queue<CrewInfo>(CrewInfo.RollLimit), new Queue<CrewInfo>(CrewInfo.RollLimit) };

        // Reading, including a paused view or AI query, cannot create a
        // record or take casualties. Only actual simulation events do so.
        private static CrewInfo CrewStatus(Unit u)
        {
            int size = CrewInfo.Complement(u.Kind);
            if (size == 0) return default;
            return u.Crew?.Info ?? new CrewInfo
            {
                Lineage = u.Id, Members = size, Originals = size,
                Rank = u.Veteran, Honours = u.Veteran
            };
        }

        private static CrewRecord Roster(Unit u) =>
            u.Crew ??= new CrewRecord(CrewStatus(u), u.Service);

        private static void CrewRank(Unit u, CrewRecord crew)
        {
            int sum = 0, service = 0;
            for (int i = 0; i < crew.Info.Members; i++)
            {
                var station = crew.Station(i);
                sum += station.Rank;
                service = Math.Max(service, station.Service);
            }
            // The full complement sets the denominator. A trained survivor
            // retains a first-rank contribution. Vacancies and new hands
            // cannot carry the old crew's full specialist bonus.
            int rank = sum == 0 ? 0 : Math.Max(1, (sum + crew.Capacity / 2) / crew.Capacity);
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
            var crew = Roster(u);
            crew.Lose(crew.Info.Members - count);
            CrewRank(u, crew);
        }

        // Called after a paid, positive repair pulse or completed equipment
        // refit only. Neither a health edit nor a queued job can fill a seat.
        private static void CrewRepair(Unit u)
        {
            if (!RidgeStats.Mobile(u.Kind) || u.Health <= 0 || u.Crew == null) return;
            var crew = u.Crew;
            int count = Staffed(u);
            if (crew.Info.Members == 0 || count <= crew.Info.Members) return;
            crew.Info.Replacements += count - crew.Info.Members;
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
            var crew = Roster(u);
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
            var crew = Roster(donor);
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
            var crew = Roster(u);
            if (crew.Info.Members == 0) return;
            crew.Info.Members = crew.Info.Originals = crew.Info.Rank = 0;
            var history = honourRoll[u.Seat];
            if (history.Count == CrewInfo.RollLimit) history.Dequeue();
            history.Enqueue(crew.Info);
        }

        private void CrewHistory(DuelView v)
        {
            var history = honourRoll[v.Seat];
            v.HonourRoll = history.Count == 0 ? Array.Empty<CrewInfo>() : history.ToArray();
        }
    }
}
