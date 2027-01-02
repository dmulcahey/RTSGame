#nullable enable
using System;

namespace Crossing
{
    public enum RidgeController : byte { Human, Computer }

    // A validated directory index, never an observer or a geographic ordinal.
    // Keep seat zero distinct from an uninitialized value, even in native code.
    internal readonly struct SeatId
    {
        private readonly int ordinal;
        private SeatId(int index) => ordinal=index+1;
        internal int Index => ordinal!=0 ? ordinal-1 : throw new InvalidOperationException("Missing seat.");
        internal int Bit => 1<<Index;

        internal static bool TryCreate(int index,int count,out SeatId seat)
        {
            if(count<RidgeCapacity.PairedSeats || count>RidgeCapacity.Participants || (uint)index>=count)
            {
                seat=default;
                return false;
            }
            seat=new SeatId(index);
            return true;
        }
    }

    // A declaration belongs to the host. Grants name whose eyes or units
    // the participant can use. They never grant another treasury or queue.
    public readonly struct RidgeParticipant
    {
        public readonly int Id;
        internal readonly RidgeIdentity Identity;
        public int Team => Identity.Team;
        public Side Faction => Identity.Faction;
        public RidgeController Controller => Identity.Controller;
        public readonly int Neutral, Sight, Control;

        public RidgeParticipant(int id, int team, Side faction, RidgeController controller,
            int neutral=0, int sight=0, int control=0)
        {
            Id=id; Identity=new RidgeIdentity(team,faction,controller);
            Neutral=neutral; Sight=sight; Control=control;
        }
    }

    // A private report exposes team identities, never the host's other grants.
    // Both directories can answer which seats share a survivor's team.
    internal interface IRidgeTeams
    {
        int FriendlyMask(int seat);
    }

    public sealed class RidgeRoster : IRidgeTeams
    {
        private readonly RidgeParticipant[] players;
        private readonly int[] teammates;
        public int Count => players.Length;
        public int All => (1<<Count)-1;
        public bool Paired { get; }
        public bool Contains(int seat) => (uint)seat<(uint)Count;
        internal SeatId Seat(int seat) => SeatId.TryCreate(seat,Count,out var id) ? id :
            throw new ArgumentOutOfRangeException(nameof(seat));
        public RidgeParticipant this[int seat] => players[Seat(seat).Index];

        internal static RidgeParticipant PairedParticipant(int seat,Side faction,bool solo)
        {
            if((uint)seat>=RidgeCapacity.PairedSeats) throw new ArgumentOutOfRangeException(nameof(seat));
            bool computer=solo && seat==1;
            return new RidgeParticipant(seat,seat,faction,
                computer ? RidgeController.Computer : RidgeController.Human);
        }
        public static RidgeRoster Pair(Side first,Side second,bool solo) =>
            new RidgeRoster(new[] {PairedParticipant(0,first,solo),PairedParticipant(1,second,solo)},true);

        // Only the paired lobby assigns a guest the opposite faction if
        // both players requested the same one. Private reports may be mixed.
        public static bool PairedLobby(DuelView v,Side requested,bool solo) =>
            PairedReport(v) && v.Solo==solo && (!solo || v.Seat==0) &&
            (v.Seat!=0 || v.Own==requested);

        // A private recording can include a solo bot's projection. The
        // lobby and incoming network stream still require a human viewer.
        public static bool PairedReport(DuelView v)
        {
            if(v.IsAllSeatsObserver || !v.Paired || v.SeatCount!=RidgeCapacity.PairedSeats || !v.IsParticipantSeat(v.Seat) ||
                v.Own!=v.FactionOf(v.Seat) || v.FactionOf(0)>Side.FarShore ||
                v.FactionOf(1)!=RidgeSeats.OtherFaction(v.FactionOf(0))) return false;
            for(int seat=0;seat<v.SeatCount;seat++)
            {
                var row=v.Participants[seat];
                var expected=PairedParticipant(seat,row.Faction,v.Solo);
                if(row.Team!=expected.Team || row.Controller!=expected.Controller)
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
                if(row.Id!=i || !row.Identity.ValidFor(Count))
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
            if(!HasHostilePair(All)) throw new ArgumentException("A contest needs at least one hostile pair.");
        }

        // Only the authority knows every truce. Hostility is mutual, so
        // each seat only needs to test the remaining active seats.
        internal bool HasHostilePair(int active)
        {
            uint seats=(uint)active;
            while(seats!=0)
            {
                int seat=RidgeBits.TakeBit(ref seats);
                if((HostileMask(seat)&(int)seats)!=0) return true;
            }
            return false;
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

        // Resolve the public team result in stable roster order. Only the
        // authority can check for an impasse among multiple surviving teams.
        internal static int Settlement(IRidgeTeams teams,int survivors)
        {
            if(survivors==0) return Draw;
            int first=0;
            while((survivors & (1<<first))==0) ++first;
            return (survivors & ~teams.FriendlyMask(first))==0 ? first : Playing;
        }

        internal static bool Valid(IRidgeTeams teams,bool paired,int count,int active,int winner,bool dead)
        {
            int all=(1<<count)-1;
            if((active & ~all)!=0 || dead && winner!=Draw) return false;
            // Paired settlement freezes both observation rights. Its mask
            // cannot distinguish a concession from a simultaneous defeat.
            if(paired) return active==all && (winner==Playing || winner==Draw || (uint)winner<count);
            int result=Settlement(teams,active);
            // An impasse requires multiple teams. A report cannot infer
            // other seats' private relationships or outstanding shots.
            return dead ? result==Playing : winner==result;
        }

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
        public readonly int Team;
        public readonly Side Faction;
        public readonly RidgeController Controller;
        private readonly bool declared;
        internal bool ValidFor(int count) => declared && (uint)Team<count &&
            Faction<=Side.FarShore && Controller<=RidgeController.Computer;
        public RidgeIdentity(int team,Side faction,RidgeController controller)
        {
            Team=team; Faction=faction; Controller=controller; declared=true;
        }
    }

    public sealed partial class DuelView : IRidgeTeams
    {
        private bool storedPaired;
        public bool Paired { get => storedPaired; set { RequireWriter(); storedPaired=value; } }
        private ReportRows<RidgeIdentity> storedParticipants=Array.Empty<RidgeIdentity>();
        public ReportRows<RidgeIdentity> Participants { get => storedParticipants; set { RequireWriter(); storedParticipants=value; } }
        public int SeatCount => Participants.Length;

        // A projected directory contains everyone's identity and only
        // this viewer's grants. Unseen locations start undisclosed.
        public DuelView WithRoster(RidgeRoster roster,int? active=null)
        {
            int live=active ?? roster.All;
            if(!SeatId.TryCreate(Seat,roster.Count,out var viewer) || (live & ~roster.All)!=0)
                throw new ArgumentOutOfRangeException(nameof(roster));
            Paired=roster.Paired;
            ActiveMask=live;
            Own=roster[viewer.Index].Faction;
            FriendlyMask=roster.FriendlyMask(viewer.Index);
            int visible=(live & viewer.Bit)!=0 ? live : 0;
            HostileMask=roster.HostileMask(viewer.Index)&visible;
            SightMask=roster.SightMask(viewer.Index)&visible;
            ControlMask=roster.ControlMask(viewer.Index)&visible;
            Participants=new RidgeIdentity[roster.Count];
            Campuses=new CampusReport[roster.Count];
            HomePads=new int[roster.Count];
            for(int i=0;i<roster.Count;i++) HomePads[i]=-1;
            for(int i=0;i<roster.Count;i++) Participants[i]=roster[i].Identity;
            HomePads[viewer.Index]=HomePad;
            Campuses[viewer.Index]=HomeWorks;
            return this;
        }

        private int storedActiveMask;
        public int ActiveMask { get => storedActiveMask; set { RequireWriter(); storedActiveMask=value; } }
        private int storedFriendlyMask;
        public int FriendlyMask { get => storedFriendlyMask; set { RequireWriter(); storedFriendlyMask=value; } }
        private int storedHostileMask;
        public int HostileMask { get => storedHostileMask; set { RequireWriter(); storedHostileMask=value; } }
        private int storedSightMask;
        public int SightMask { get => storedSightMask; set { RequireWriter(); storedSightMask=value; } }
        private int storedControlMask;
        public int ControlMask { get => storedControlMask; set { RequireWriter(); storedControlMask=value; } }
        private ReportRows<int> storedHomePads=Array.Empty<int>();
        public ReportRows<int> HomePads { get => storedHomePads; set { RequireWriter(); storedHomePads=value; } }
        private ReportRows<CampusReport> storedCampuses=Array.Empty<CampusReport>();
        public ReportRows<CampusReport> Campuses { get => storedCampuses; set { RequireWriter(); storedCampuses=value; } }
        public bool IsParticipantSeat(int seat) => (uint)seat<(uint)SeatCount;

        // Full Watch and the first controller both use ledger zero. Fog and
        // allied sight affect disclosed rows, never the kind of audience.
        internal void RequireControllerView()
        {
            if(IsAllSeatsObserver || !IsParticipantSeat(Seat))
                throw new InvalidOperationException("Expected a participant controller view.");
        }

        public bool InPlay(int seat) => IsParticipantSeat(seat) && (ActiveMask & (1<<seat))!=0;
        public bool Hostile(int seat) => InPlay(seat) && (HostileMask & (1<<seat))!=0;
        public bool Friendly(int seat) => InPlay(seat) && (FriendlyMask & (1<<seat))!=0;
        public bool Controls(int seat) => InPlay(seat) && (ControlMask & (1<<seat))!=0;
        public Side FactionOf(int seat) => Participants[seat].Faction;
        public CampusReport WorksFor(int seat) => Campuses[seat];
        public int HomeFor(int seat) => HomePads[seat];
        int IRidgeTeams.FriendlyMask(int seat)
        {
            int members=0;
            for(int i=0;i<SeatCount;++i)
                if(Participants[i].Team==Participants[seat].Team) members|=1<<i;
            return members;
        }
        public bool HasValidOutcome => RidgeOutcome.Valid(this,Paired,SeatCount,ActiveMask,Winner,DeadPosition);
        public RidgeOutcome Outcome => new RidgeOutcome(Winner,IsParticipantSeat(Winner) ? Participants[Winner].Team : -1);
    }

    public sealed partial class Duel
    {
        public RidgeRoster Participants { get; private set; }
        public int SeatCount => Participants.Count;
        public int ActiveMask { get; private set; }
        public bool IsParticipantSeat(int seat) => Participants.Contains(seat);
        public bool InPlay(int seat) => IsParticipantSeat(seat) && (ActiveMask & (1<<seat))!=0;
        public int HostileMask(int seat) => InPlay(seat) ? Participants.HostileMask(seat)&ActiveMask : 0;
        public int SightMask(int seat) => InPlay(seat) ? Participants.SightMask(seat)&ActiveMask : 0;
        public bool Hostile(int seat,int other) => IsParticipantSeat(other) && (HostileMask(seat)&(1<<other))!=0;
        public bool CanSeeThrough(int seat,int owner) => IsParticipantSeat(owner) && (SightMask(seat)&(1<<owner))!=0;
        public bool Controls(int seat,int owner) => InPlay(seat) && InPlay(owner) &&
            (Participants.ControlMask(seat)&(1<<owner))!=0;
        public RidgeOutcome Outcome => new RidgeOutcome(Winner,IsParticipantSeat(Winner) ? Participants[Winner].Team : -1);

        private (CampusReport Works,int Pad)[] KnownHomes(int seat,bool opening,bool all,MapSight sight)
        {
            var homes=new (CampusReport,int)[SeatCount];
            for(int i=0;i<SeatCount;++i)
            {
                if(i==seat) homes[i]=(ReportWorks(seat,seat),homePads[seat]);
                else homes[i]=(opening ? default : all ? works[i] : ReportWorks(seat,i,sight),
                    all || (!opening && !Config.Fog) ? homePads[i] : !opening && Participants.Paired ? discovered[seat] : -1);
            }
            return homes;
        }
    }
}
