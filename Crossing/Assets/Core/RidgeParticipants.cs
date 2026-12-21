#nullable enable
using System;

namespace Crossing
{
    public enum RidgeController : byte { Human, Computer }

    // A declaration belongs to the host. Grants name whose eyes or units
    // the participant can use. They never grant another treasury or queue.
    public readonly struct RidgeParticipant
    {
        public readonly int Id, Team, Bank;
        public readonly Side Faction;
        public readonly RidgeController Controller;
        public readonly int Neutral, Sight, Control;

        public RidgeParticipant(int id, int team, Side faction, RidgeController controller, int bank,
            int neutral=0, int sight=0, int control=0)
        {
            Id=id; Team=team; Faction=faction; Controller=controller; Bank=bank;
            Neutral=neutral; Sight=sight; Control=control;
        }
    }

    public sealed class RidgeRoster
    {
        private readonly RidgeParticipant[] players;
        private readonly int[] teammates;
        public int Count => players.Length;
        public int All => (1<<Count)-1;
        public bool Paired { get; }
        public bool Contains(int seat) => (uint)seat<(uint)Count;
        public RidgeParticipant this[int seat] => Contains(seat) ? players[seat] :
            throw new ArgumentOutOfRangeException(nameof(seat));

        internal static RidgeParticipant PairedParticipant(int seat,Side faction,bool solo)
        {
            if((uint)seat>=RidgeCapacity.PairedSeats) throw new ArgumentOutOfRangeException(nameof(seat));
            bool computer=solo && seat==1;
            return new RidgeParticipant(seat,seat,faction,
                computer ? RidgeController.Computer : RidgeController.Human,seat);
        }
        public static RidgeRoster Pair(Side first,Side second,bool solo) =>
            new RidgeRoster(new[] {PairedParticipant(0,first,solo),PairedParticipant(1,second,solo)},true);

        // Only the two-bank lobby assigns a guest the opposite faction if
        // both players requested the same one. Private reports may be mixed.
        public static bool PairedLobby(DuelView v,Side requested,bool solo)
        {
            if(v.PublicAudience || !v.Paired || v.SeatCount!=RidgeCapacity.PairedSeats || !v.Player(v.Seat) ||
                v.Solo!=solo || solo && v.Seat!=0 || v.Own!=v.FactionOf(v.Seat) ||
                v.FactionOf(0)>Side.FarShore || v.FactionOf(1)!=RidgeSeats.OtherFaction(v.FactionOf(0)) ||
                v.Seat==0 && v.Own!=requested) return false;
            for(int seat=0;seat<v.SeatCount;seat++)
            {
                var row=v.Participants[seat];
                var expected=RidgeRoster.PairedParticipant(seat,row.Faction,solo);
                if(row.Team!=expected.Team || row.Bank!=expected.Bank || row.Controller!=expected.Controller)
                    return false;
            }
            int active=v.InPlay(v.Seat) ? v.ActiveMask : 0, self=1<<v.Seat;
            return v.FriendlyMask==self && v.HostileMask==(active & ~self) &&
                v.SightMask==(active & self) && v.ControlMask==(active & self);
        }

        public RidgeRoster(params RidgeParticipant[] declarations) : this(declarations,false) { }
        private RidgeRoster(RidgeParticipant[] declarations,bool paired)
        {
            if(declarations==null || declarations.Length<RidgeCapacity.PairedSeats ||
                declarations.Length>RidgeCapacity.Participants)
                throw new ArgumentOutOfRangeException(nameof(declarations));
            Paired=paired;
            players=(RidgeParticipant[])declarations.Clone();
            teammates=new int[Count];
            for(int i=0;i<Count;i++)
            {
                var row=players[i];
                if(row.Id!=i || (uint)row.Team>=Count || (uint)row.Bank>=RidgeMap.Banks ||
                    row.Faction>Side.FarShore || row.Controller>RidgeController.Computer)
                    throw new ArgumentException("Invalid participant identity, team, geography or controller.");
                for(int j=0;j<Count;j++)
                {
                    if(players[j].Team==row.Team) teammates[i]|=1<<j;
                    if(((row.Neutral>>j)&1)!=((players[j].Neutral>>i)&1))
                        throw new ArgumentException("Neutrality must be mutual.");
                }
                if((row.Neutral & (~All | teammates[i]))!=0 ||
                    ((row.Sight | row.Control) & (~teammates[i] | (1<<i)))!=0)
                    throw new ArgumentException("Invalid participant permissions.");
            }
            if(teammates[0]==All) throw new ArgumentException("A contest needs opposing teams.");
        }

        public int FriendlyMask(int seat) => teammates[this[seat].Id];
        public int HostileMask(int seat) => All & ~(FriendlyMask(seat)|this[seat].Neutral);
        public int SightMask(int seat) => this[seat].Sight | (1<<seat);
        public int ControlMask(int seat) => this[seat].Control | (1<<seat);
        internal bool SameAs(RidgeRoster other)
        {
            if(Paired!=other.Paired || Count!=other.Count) return false;
            for(int i=0;i<Count;i++) if(!players[i].Equals(other.players[i])) return false;
            return true;
        }
    }

    public enum RidgeFinish : byte { Ongoing, Victory, Draw }

    public readonly struct RidgeOutcome
    {
        public const int Playing = -1, Draw = byte.MaxValue;
        public readonly RidgeFinish Finish;
        public readonly int Seat, Team;

        internal RidgeOutcome(int result,int team)
        {
            Finish=result==Playing ? RidgeFinish.Ongoing : result==Draw ? RidgeFinish.Draw : RidgeFinish.Victory;
            Seat=Finish==RidgeFinish.Victory ? result : -1;
            Team=Finish==RidgeFinish.Victory ? team : -1;
        }
    }

    // No assignments, other viewers' permissions or private knowledge cross
    // this boundary. The public directory can outlive a simulation tick.
    public readonly struct RidgeIdentity
    {
        public readonly int Team, Bank;
        public readonly Side Faction;
        public readonly RidgeController Controller;
        public RidgeIdentity(int team,int bank,Side faction,RidgeController controller)
        {
            Team=team; Bank=bank; Faction=faction; Controller=controller;
        }
    }

    public sealed partial class DuelView
    {
        public bool Paired;
        public RidgeIdentity[] Participants=Array.Empty<RidgeIdentity>();
        public int SeatCount => Participants.Length;
        public int ActiveMask, FriendlyMask, HostileMask, SightMask, ControlMask;
        public int[] HomePads=Array.Empty<int>();
        public CampusReport[] Campuses=Array.Empty<CampusReport>();
        public bool Player(int seat) => (uint)seat<(uint)SeatCount;
        public bool InPlay(int seat) => Player(seat) && (ActiveMask & (1<<seat))!=0;
        public bool Hostile(int seat) => InPlay(seat) && (HostileMask & (1<<seat))!=0;
        public bool Friendly(int seat) => InPlay(seat) && (FriendlyMask & (1<<seat))!=0;
        public bool Controls(int seat) => InPlay(seat) && (ControlMask & (1<<seat))!=0;
        public int BankOf(int seat) => Participants[seat].Bank;
        public Side FactionOf(int seat) => Participants[seat].Faction;
        public CampusReport WorksFor(int seat) => Campuses[seat];
        public int HomeFor(int seat) => HomePads[seat];
        public RidgeOutcome Outcome => new RidgeOutcome(Winner,Player(Winner) ? Participants[Winner].Team : -1);
    }

    public sealed partial class Duel
    {
        public RidgeRoster Participants { get; private set; }
        public int SeatCount => Participants.Count;
        public int ActiveMask { get; private set; }
        public bool Player(int seat) => Participants.Contains(seat);
        public bool InPlay(int seat) => Player(seat) && (ActiveMask & (1<<seat))!=0;
        public int BankOf(int seat) => Participants[seat].Bank;
        public int HostileMask(int seat) => InPlay(seat) ? Participants.HostileMask(seat)&ActiveMask : 0;
        public int SightMask(int seat) => InPlay(seat) ? Participants.SightMask(seat)&ActiveMask : 0;
        public bool Hostile(int seat,int other) => Player(other) && (HostileMask(seat)&(1<<other))!=0;
        public bool CanSeeThrough(int seat,int owner) => Player(owner) && (SightMask(seat)&(1<<owner))!=0;
        public bool Controls(int seat,int owner) => InPlay(seat) && InPlay(owner) &&
            (Participants.ControlMask(seat)&(1<<owner))!=0;
        public RidgeOutcome Outcome => new RidgeOutcome(Winner,Player(Winner) ? Participants[Winner].Team : -1);

        private void DescribeParticipants(DuelView view,bool opening,bool all,MapSight sight)
        {
            int seat=view.Seat;
            view.Participants=new RidgeIdentity[SeatCount];
            view.Paired=Participants.Paired;
            view.ActiveMask=ActiveMask;
            view.FriendlyMask=Participants.FriendlyMask(seat);
            view.HostileMask=HostileMask(seat);
            view.SightMask=SightMask(seat);
            view.ControlMask=InPlay(seat) ? Participants.ControlMask(seat)&ActiveMask : 0;
            view.Campuses=new CampusReport[SeatCount];
            view.HomePads=new int[SeatCount];
            for(int i=0;i<SeatCount;++i)
            {
                var p=Participants[i];
                view.Participants[i]=new RidgeIdentity(p.Team,p.Bank,p.Faction,p.Controller);
                view.Campuses[i]=i==seat ? view.HomeWorks : opening ? default :
                    all ? works[i] : ReportWorks(seat,i,sight);
                view.HomePads[i]=i==seat || all || (!opening && !Config.Fog) ? homePads[i] :
                    !opening && Participants.Paired ? discovered[seat] : -1;
            }
        }
    }
}
