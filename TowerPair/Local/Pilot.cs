using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;
using SpireHost.Driver;
using SpireHost.Driver.Combat;

namespace TowerPair.Local;

internal sealed partial class PairSession
{
    // One optional input producer for the owner's seat. It consumes the same row as the suggestion.
    // The teammate stays a separate seat. One arbiter serializes combat submissions from either side.
    private bool pilot;
    private int cursor;
    private int hintRow=-1, issued, repeat;
    private ulong ownerAfter,shownAt,jointAfter;
    private Decision? liveMenu;
    private Task? ownerTask;
    private object? visit;
    private bool ownerOpened,ownerFinished;
    private int ownerVotes=int.MinValue;
    private ulong ownerIdle;
    private void SetPilot(bool on)
    {
        if(on==pilot)return;
        pilot=on;paused=false;ownerSkipped.Clear();
        InvalidateParty();ClearTip("等局面稳定");
        issued=repeat=0;liveMenu=null;
        ownerIdle=ownerAfter=jointAfter=Time.GetTicksMsec()+430;
        cursor=LocalSeat;
        Entry.Log("Owner control "+(on?"AUTO":"MANUAL"));
    }
    private void GiveBack(string cause)
    {
        if(!pilot)return;
        SetPilot(false);
        State(cause);Entry.Log("Owner handback "+cause);
        notice=cause;noticeUntil=Time.GetTicksMsec()+3900;
    }
    private ulong noticeUntil;
    private string notice="";
    private void RegisterTip(Decision d,int index)
    {
        hintRow=index;liveMenu=d;shownAt=Time.GetTicksMsec();
    }
    private bool OwnerReady()=>Left.Creature.IsAlive && !Fight.IsPlayerReadyToEndTurn(Left)
        && CombatReadiness.Seat(Fight,Manager,Left,true)==NotReady.Ready;
    // One combat producer at a time. Walk the actual seats in order, skipping
    // seats that are dead, have ended, or have no turn. In a human room the
    // only candidate is our own player, regardless of their position.
    private int NextCombatSeat()
    {
        if(!HasBot)return OwnerReady()?LocalSeat:-1;
        for(int n=0;n<count;n++)
        {
            int s=(cursor+n)%count;
            var p=Run.Players[s];
            if(!p.Creature.IsAlive || Fight.IsPlayerReadyToEndTurn(p))continue;
            if(CombatReadiness.Seat(Fight,Manager,p,s==LocalSeat)==NotReady.Ready)return s;
        }
        return -1;
    }
    private void Committed(int seat,ulong after)
    {
        if(!Fight.IsInProgress)return;
        cursor=(seat+1)%count;
        jointAfter=after;
        ownerIdle=Time.GetTicksMsec();
        InvalidateParty();ClearTip("等结算");liveMenu=null;
    }
    private bool DriveOwner(ulong now)
    {
        if(!pilot)return false;
        if(!ReferenceEquals(visit,entered))
        {
            visit=entered;ownerOpened=ownerFinished=false;
            ownerChest=null;ownerOption=null;ownerCamp=null;
            ownerVotes=int.MinValue;issued=repeat=0;
            ownerAfter=now+460;ownerIdle=now;
        }
        if(paused || NModalContainer.Instance?.OpenModal!=null)
        {ownerIdle=now;return true;}
        if(actor.Waiting){ownerIdle=now;return true;}
        if(!actor.HasPolicy){GiveBack("模型未连接，已交还操作");return false;}
        if(ownerTask!=null && ownerTask.IsCompleted)
        {
            if(ownerTask.IsFaulted)
            {
                Entry.Log("Owner task error "+ownerTask.Exception?.GetBaseException());
                ownerTask=null;GiveBack("需要你处理这一步");return false;
            }
            ownerTask=null;
        }
        if(Fight.IsInProgress && now<jointAfter)return true;
        bool leftOnly=liveMenu?.Kind is DecisionKind.CardSelect or DecisionKind.Bundle or DecisionKind.CardReward;
        if(Fight.IsInProgress && !leftOnly)
        {
            // The owner can only be idle while able to act. Long enemy turns
            // and effect resolution must not consume the 16 s handback timer.
            if(CombatReadiness.Engine(Fight,Manager,out _)!=NotReady.Ready ||
               NextCombatSeat()!=LocalSeat)
            {
                ownerIdle=now;
                return false;
            }
        }
        if(now<ownerAfter)return Fight.IsInProgress && !leftOnly;
        if(liveMenu is {} d && displayed && hintRow>=0 && hintRow<d.Actions.Count &&
           d.ActingSeat==LocalSeat && d.Actions[hintRow].Seat==LocalSeat && Stamp(d)==coachTicket)
        {
            if(now<shownAt+320)return Fight.IsInProgress && !leftOnly;
            var move=d.Actions[hintRow];
            if(!Bound || Manager.IsGameOver || !pilot)return false;
            string labelBeforeAction=suggestion;
            if(Dispatch(d,move))
            {
                if(issued==coachTicket)repeat++;else repeat=0;
                issued=coachTicket;
                actor.Accepted(hintRow,LocalSeat);
                Entry.Log($"Owner AUTO {d.Kind} {move.Verb} {labelBeforeAction}");
                ownerIdle=now;ownerAfter=now+(d.Kind==DecisionKind.Combat?350UL:640UL);
                Committed(LocalSeat,now+330);
                if(repeat>=3)GiveBack("请确认当前选择");
                return true;
            }
        }
        if(!Fight.IsInProgress && Navigate())
        {
            ownerAfter=now+700;ownerIdle=now;liveMenu=null;ClearTip("等界面刷新");return true;
        }
        bool waitingPartner=Manager.MapSelectionSynchronizer?.GetVote(Left)!=null ||
            (!Fight.IsInProgress && entered is EventRoom && Manager.EventSynchronizer is {IsShared:true} vote && vote.GetPlayerVote(Left)!=null) ||
            (!Fight.IsInProgress && entered is TreasureRoom && Manager.TreasureRoomRelicSynchronizer?.GetPlayerVote(Left)?.voteReceived==true);
        if(waitingPartner)ownerIdle=now;
        else if(now>ownerIdle+16000 && (!Fight.IsInProgress || leftOnly || OwnerReady()))
            GiveBack("这一步请你选择");
        return Fight.IsInProgress && !leftOnly && OwnerReady();
    }
    private bool ExecuteLocal(LegalAction a)
    {
        if(!Fight.IsInProgress || !OwnerReady() || NOverlayStack.Instance?.Peek()!=null ||
            NMapScreen.Instance?.IsOpen==true)return false;
        var foe=a.Target.Object as Creature;
        switch(a.Verb)
        {
            case Verb.PlayCard when a.Source.Object is CardModel card && card.Owner==Left &&
                 Left.PlayerCombatState!.Hand.Cards.Contains(card) && card.CanPlayTargeting(foe):
                return card.TryManualPlay(foe);
            case Verb.EndTurn:
                Manager.ActionQueueSynchronizer.RequestEnqueue(
                    new EndPlayerTurnAction(Left,Left.PlayerCombatState!.TurnNumber));return true;
            case Verb.UsePotion when Left.GetPotionAtSlotIndex(a.Source.Index) is {} pot && !pot.IsQueued:
                var target=pot.TargetType==TargetType.Self?Left.Creature:foe;
                if(target!=null && !pot.IsValidTarget(target))return false;
                pot.EnqueueManualUse(target);return true;
            case Verb.DiscardPotion when Left.GetPotionAtSlotIndex(a.Source.Index)!=null:
                Manager.ActionQueueSynchronizer.RequestEnqueue(new DiscardPotionGameAction(Left,(uint)a.Source.Index,true));return true;
        }
        return false;
    }
}
