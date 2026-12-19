using System;
using System.Linq;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using SpireHost.Driver;
using Tool=MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame.CrystalSphereToolType;

namespace TowerPair.Local;

internal sealed partial class PairSession
{
    private NTreasureRoom? ownerChest;
    private NTreasureRoom? ActiveChest()
    {
        if(Godot.GodotObject.IsInstanceValid(ownerChest) && ownerChest!.IsInsideTree())return ownerChest;
        return ownerChest=NGame.Instance!.GetTree().Root.FindChildren("*","Control",true,false)
            .OfType<NTreasureRoom>().FirstOrDefault(x=>x.IsVisibleInTree());
    }
    private EventOption? ownerOption;
    private RestSiteOption? ownerCamp;
    private bool Dispatch(Decision d,LegalAction a)
    {
        // Do not turn a stale recommendation into a local input after reconnect.
        if(!Bound || !pilot || paused || d.ActingSeat!=LocalSeat || a.Seat!=LocalSeat)return false;
        int i=a.Source.Index;
        var top=NOverlayStack.Instance?.Peek();
        var map=NMapScreen.Instance;
        if(d.Kind==DecisionKind.Map)
        {
            if(map is not {IsOpen:true,IsTravelEnabled:true,IsTraveling:false} ||
                Manager.MapSelectionSynchronizer.GetVote(Left)!=null || a.Verb!=Verb.Travel)return false;
            if(GameApi.Classic)
            {
                var vote=new MegaCrit.Sts2.Core.Multiplayer.Game.MapVote {
                    coord=a.Source.MapPoint.coord,mapGenerationCount=Manager.MapSelectionSynchronizer.MapGenerationCount};
                Manager.ActionQueueSynchronizer.RequestEnqueue(new MegaCrit.Sts2.Core.GameActions.VoteForMapCoordAction(Left,Run.MapLocation,vote));
            }
            else VoteHere(a);
            return true;
        }
        if(map?.IsOpen==true)return false;
        switch(d.Kind)
        {
            case DecisionKind.Combat:return ExecuteLocal(a);
            case DecisionKind.CardSelect:return SelectOwnerCard(top,a);
            case DecisionKind.Bundle when top is NChooseABundleSelectionScreen pack && pack._completionSource?.Task.IsCompleted==false:
                if(pack._selectedBundle!=null)
                {
                    if(!pack._previewConfirmButton.IsEnabled)return false;
                    pack.ConfirmSelection(pack._previewConfirmButton);return true;
                }
                if(a.Verb==Verb.Skip)return !GameApi.Classic && GameApi.SkipBundle(pack);
                if(i<0 || pack._bundleRow.GetChildren().OfType<NCardBundle>().ElementAtOrDefault(i) is not {} group)return false;
                pack.OnBundleClicked(group);return true;
            case DecisionKind.Crystal when top is NCrystalSphereScreen sphere:
                if(ownerTask is {IsCompleted:false} || sphere._entity!=humanSphere || sphere._entity.IsFinished)return false;
                var cell=sphere._cellContainer.GetChildren().OfType<NCrystalSphereCell>()
                    .FirstOrDefault(c=>c.Entity==a.Source.Object && c.Entity.IsHidden);
                if(cell==null)return false;
                if(sphere._entity.CrystalSphereTool!=(Tool)a.Aux)sphere._entity.SetTool((Tool)a.Aux);
                ownerTask=sphere.OnCellClicked(cell);return true;
            case DecisionKind.CardReward when top is NCardRewardSelectionScreen offer && offer._completionSource?.Task.IsCompleted==false:
                if(a.Verb==Verb.PickOfferCard && a.Source.Object is CardModel card &&
                    offer._options.Any(o=>o.Card==card) && offer.GetCardHolder(card) is {} holder)
                {offer.SelectCard(holder);return true;}
                if(a.Verb==Verb.ChooseOption && i>=0 && offer._extraOptions?.ElementAtOrDefault(i)==a.Source.Object)
                {
                    offer.OnAlternateRewardSelected(i);
                    if (a.Source.Object is CardRewardAlternative { OptionId: "Skip" }
                        && d.Context is CardRewardContext skipped)
                        ownerSkipped.Add(skipped.Reward);
                    return true;
                }
                return false;
            case DecisionKind.Reward when top is NRewardsScreen result:
                if(a.Verb==Verb.Proceed && result._proceedButton.IsEnabled)
                {result.OnProceedButtonPressed(result._proceedButton);return true;}
                var loot=result._rewardButtons.OfType<NRewardButton>()
                    .FirstOrDefault(b=>b.IsEnabled && b.Reward!=null && !b.Reward.SuccessfullySelected && b.Reward==a.Source.Object);
                if(loot==null)return false;
                loot.OnRelease();return true;
        }
        if(top!=null || Fight.IsInProgress || ownerFinished || (ownerTask is {IsCompleted:false} && d.Kind!=DecisionKind.Treasure))return false;
        switch(d.Kind)
        {
            case DecisionKind.Event when entered is EventRoom && NEventRoom.Instance is {} ev && a.Source.Object is EventOption o:
                var room=Manager.EventSynchronizer.GetEventForPlayer(Left);
                if(room==null || room.IsFinished || room.CurrentOptions.ElementAtOrDefault(i)!=o ||
                    o.IsLocked || o.IsProceed || (o.WillKillPlayer?.Invoke(Left)??false) || o==ownerOption ||
                    (room.IsShared && Manager.EventSynchronizer.GetPlayerVote(Left)!=null))return false;
                ev.OptionButtonClicked(o,i);ownerOption=o;return true;
            case DecisionKind.Rest when entered is RestSiteRoom && NRestSiteRoom.Instance is {} fire &&
                a.Source.Object is RestSiteOption rest && rest.IsEnabled && rest!=ownerCamp &&
                Manager.RestSiteSynchronizer.GetOptionsForPlayer(Left).Contains(rest):
                if(fire.GetButtonForOption(rest) is not {IsEnabled:true} button)return false;
                ownerCamp=rest;button.OnRelease();return true;
            case DecisionKind.Shop when entered is MerchantRoom && NMerchantRoom.Instance is {} store:
                if(!ownerOpened || !store.Inventory.IsOpen)return false;
                if(a.Verb==Verb.Proceed)
                {store.Inventory.Close();ownerFinished=true;return true;}
                if(a.Source.Object is not MerchantEntry {IsStocked:true,EnoughGold:true} entry)return false;
                ownerTask=GameApi.Buy(Run,Left,entry,true);return true;
            case DecisionKind.Treasure when entered is TreasureRoom:
                if(ActiveChest() is not {_isRelicCollectionOpen:true} open)return false;
                var board=Manager.TreasureRoomRelicSynchronizer;
                if(open._relicCollection._relicContainer.GetChildCount()<=i)return false;
                int round=GameApi.Round(board);
                if(board.CurrentRelics?.Count>i && i>=0 && board.GetPlayerVote(Left)?.voteReceived!=true && ownerVotes!=round)
                {ownerVotes=round;board.PickRelicLocally(i);return true;}
                return false;
        }
        return false;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void VoteHere(LegalAction action)=>Manager.MapSelectionSynchronizer.OnLocalPlayerVotedFor(action.Source.MapPoint.coord);

    // Advance only recognized room controls. Never accept a modal or abandon a save.
    private bool Navigate()
    {
        if(NMapScreen.Instance?.IsOpen==true || Manager.IsGameOver)return false;
        var top=NOverlayStack.Instance?.Peek();
        if(top is NChooseARelicSelection pick && !pick._screenComplete && !pick._relicSelected &&
            pick._completionSource?.Task.IsCompleted==false && ownerRelics!=null && pick._relics.SequenceEqual(ownerRelics))
        {
            var choice=pick._relicRow.GetChildren().OfType<NRelicBasicHolder>()
                .FirstOrDefault(h=>h.IsEnabled && h.IsVisibleInTree() && ownerRelics.Contains(h._model));
            if(choice==null)return false;
            Entry.Log("Owner rule: forced relic "+choice._model.Id.Entry);
            pick.SelectHolder(choice);ownerRelics=null;return true;
        }
        if(top is NCrystalSphereScreen sphere && (sphere._entity.IsFinished || sphere._entity.DivinationCount<=0) && sphere._proceedButton.IsEnabled)
        {sphere.OnProceedButtonPressed(sphere._proceedButton);return true;}
        if(top is NRewardsScreen result && result._proceedButton.IsEnabled)
        {
            var reward=Manager.RewardsSetSynchronizer;
            var stack=reward?.GetRewardStateForPlayer(Left).rewardsStack;
            if(stack is {Count:>0} && !reward!.IsRewardsSetCompleted(stack[^1].set))return false;
            result.OnProceedButtonPressed(result._proceedButton);return true;
        }
        if(top!=null || ownerTask is {IsCompleted:false})return false;
        if(entered is RestSiteRoom && ownerCamp is MendRestSiteOption && NRestSiteRoom.Instance is {} camp &&
            NTargetManager.Instance is {IsInSelection:true} targeting)
        {
            var mate=camp.FindChildren("*","Node2D",true,false).OfType<NRestSiteCharacter>()
                .Where(c=>c.Player!=Left && c.IsVisibleInTree() && targeting.AllowedToTargetNode(c))
                .OrderBy(c=>(double)c.Player.Creature.CurrentHp/Math.Max(1,c.Player.Creature.MaxHp)).FirstOrDefault();
            if(mate==null)return false;
            targeting.OnNodeHovered(mate);
            if(targeting.HoveredNode!=mate)return false;
            targeting.FinishTargeting(false);Entry.Log("Owner AUTO Mend teammate");return true;
        }
        switch(entered)
        {
            case EventRoom when !ownerFinished && NEventRoom.Instance!=null &&
                Manager.EventSynchronizer.GetEventForPlayer(Left) is {IsFinished:true}:
                ownerFinished=true;ownerTask=NEventRoom.Proceed();return true;
            case CombatRoom when !ownerFinished && NCombatRoom.Instance is {ProceedButton.IsEnabled:true} combat:
                ownerFinished=true;combat.OnProceedButtonPressed(combat.ProceedButton);return true;
            case RestSiteRoom when !ownerFinished && NRestSiteRoom.Instance is {ProceedButton.IsEnabled:true} fire &&
                (ownerCamp!=null || CampChoices(LocalSeat)==null):
                ownerFinished=true;fire.OnProceedButtonReleased(fire.ProceedButton);return true;
            case MerchantRoom when NMerchantRoom.Instance is {} store:
                if(!ownerOpened)
                {ownerOpened=true;if(!store.Inventory.IsOpen)store.OpenInventory();return true;}
                if(ownerFinished && store.ProceedButton?.IsEnabled==true)
                {GameApi.LeaveShop(store);return true;}
                break;
            case TreasureRoom when !ownerFinished:
                var chest=ActiveChest();
                if(chest==null)return false;
                if(!ownerOpened)
                {
                    ownerOpened=true;
                    if(!chest._isRelicCollectionOpen && chest._chestButton.MouseFilter!=Godot.Control.MouseFilterEnum.Ignore)
                        ownerTask=chest.OpenChest();
                    return true;
                }
                if(chest.ProceedButton?.IsEnabled==true)
                {ownerFinished=true;chest.OnProceedButtonReleased(chest.ProceedButton);return true;}
                break;
        }
        return false;
    }
}
