using System.Collections.Generic;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace SpireHost.Engine
{
    public sealed class EpisodeCounters
    {
        public int CombatsWon, ElitesWon, BossesWon, LastWonRoomType = -1, LastWonTotalFloor;
    }
}
namespace SpireHost.Driver
{
    public sealed class RunContext(RunState run,int local=0,int partner=1)
    {
        public RunState Run => run;
        public RunManager RunManager => RunManager.Instance;
        public Player LocalPlayer => run.Players[local];
        public IReadOnlyList<Player> Seats => run.Players;
        public DriverSettings Options { get; } = new();
        public Engine.EpisodeCounters Counters { get; } = new();
        public DrawPileKnowledge DrawKnowledge { get; } = new();
        public bool IntentPerformed(Creature c) => false;
        public bool IsPotionQueued(PotionModel p) => p.IsQueued;
        public int ActVote=-1;
        public bool PartnerCampDone;
        private bool ReadyForAct(int seat)=>seat==local && ActVote==run.CurrentActIndex;
        private bool Voted(int seat)
        {
            var sync=RunManager.MapSelectionSynchronizer;
            return sync?.GetVote(Seats[seat]) is {} vote && vote.mapGenerationCount==sync.MapGenerationCount;
        }
        private bool AtMap(int seat)=>run.CurrentRoom is MapRoom || Voted(seat) ||
            (seat==local && NMapScreen.Instance is {IsOpen:true,IsTravelEnabled:true});
        public DecisionKind SeatScreen(int seat)
        {
            if(CombatManager.Instance.IsInProgress)return DecisionKind.Combat;
            if(RunManager.RewardsSetSynchronizer?.GetRewardStateForPlayer(Seats[seat]).rewardsStack.Count>0)
                return DecisionKind.Reward;
            if(ReadyForAct(seat))return DecisionKind.None;
            if(AtMap(seat))return DecisionKind.Map;
            return run.CurrentRoom switch{
                EventRoom=>DecisionKind.Event,MerchantRoom=>DecisionKind.Shop,RestSiteRoom=>DecisionKind.Rest,
                TreasureRoom=>DecisionKind.Treasure,_=>DecisionKind.None
            };
        }
        public int SeatStatusBits(int seat)
        {
            var p=Seats[seat];
            SeatStatus s=AtMap(seat)?SeatStatus.Proceeded:SeatStatus.None;
            if(Voted(seat))s|=SeatStatus.VotedMap;
            if(ReadyForAct(seat))s|=SeatStatus.ActReady;
            if(run.CurrentRoom is EventRoom && RunManager.EventSynchronizer is {IsShared:true} ev &&
                    ev.GetPlayerVote(p)!=null)s|=SeatStatus.VotedSharedPage;
            if(run.CurrentRoom is TreasureRoom && RunManager.TreasureRoomRelicSynchronizer is {CurrentRelics.Count:>0} loot &&
                    loot.GetPlayerVote(p)?.voteReceived==true)s|=SeatStatus.VotedTreasure;
            if(seat==partner && PartnerCampDone && run.CurrentRoom is RestSiteRoom)s|=SeatStatus.RestDone;
            return (int)s;
        }
        public void TrackRooms(bool justWon)
        {
            var v=Counters;
            v.CombatsWon=v.ElitesWon=v.BossesWon=v.LastWonTotalFloor=0;v.LastWonRoomType=-1;
            int depth=0;
            foreach(var act in run.MapPointHistory)foreach(var point in act)
            {
                depth++;
                if(!justWon && run.CurrentRoom is CombatRoom && point==run.CurrentMapPointHistoryEntry)continue;
                foreach(var spot in point.Rooms)
                {
                    if(spot.RoomType is not (RoomType.Monster or RoomType.Elite or RoomType.Boss))continue;
                    v.CombatsWon++;
                    if(spot.RoomType==RoomType.Elite)v.ElitesWon++;
                    if(spot.RoomType==RoomType.Boss)v.BossesWon++;
                    v.LastWonRoomType=(int)spot.RoomType;v.LastWonTotalFloor=depth;
                }
            }
        }
    }
    public sealed class DriverSettings
    {
        public bool OfferUndoEndTurn => false;
    }
}
