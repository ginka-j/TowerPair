using System.Linq;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using SpireHost.Driver;

namespace TowerPair.Local;

internal sealed partial class PairSession
{
    private bool SelectOwnerCard(object? screen, LegalAction a)
    {
        if(humanPrompts.LastOrDefault() is not {} prompt || prompt.Player!=Left ||
           prompt.Task?.IsCompleted!=false)return false;
        var card=a.Source.Object as CardModel;
        bool skip=a.Verb is Verb.Skip or Verb.Cancel;
        if(screen is NChooseACardSelectionScreen offer && offer._completionSource?.Task.IsCompleted==false)
        {
            if(skip && offer._canSkip && offer._skipButton.IsEnabled)
            {offer.OnSkipButtonReleased(offer._skipButton);return true;}
            if(card==null || a.Verb!=Verb.SelectCard)return false;
            var holder=offer._cardRow.GetChildren().OfType<NCardHolder>()
                .FirstOrDefault(h=>h.CardNode?.Model==card);
            holder??=offer._cardRow.FindChildren("*","Control",true,false).OfType<NCardHolder>()
                .FirstOrDefault(h=>h.CardNode?.Model==card);
            if(holder==null)return false;
            offer.SelectHolder(holder);return true;
        }
        if(screen is NCardGridSelectionScreen grid && grid._completionSource?.Task.IsCompleted==false)
        {
            if(a.Verb==Verb.SelectCard && card!=null && grid._grid.CurrentlyDisplayedCards.Contains(card))
            {grid.OnCardClicked(card);return true;}
            if(a.Verb!=Verb.ConfirmSelection && !skip)return false;
            // CancelSelection backs out of an active card preview and expects a
            // selected card. With zero picks only the optional close button is valid.
            if(skip)
            {
                var close=grid switch
                {
                    NDeckUpgradeSelectScreen up when up._selectedCards.Count==0=>up._closeButton,
                    NDeckCardSelectScreen del when del._selectedCards.Count==0=>del._closeButton,
                    NDeckTransformSelectScreen trans when trans._selectedCards.Count==0=>trans._closeButton,
                    NDeckEnchantSelectScreen ench when ench._selectedCards.Count==0=>ench._closeButton,
                    _=>null
                };
                if(grid is NDeckUpgradeSelectScreen or NDeckCardSelectScreen or NDeckTransformSelectScreen or NDeckEnchantSelectScreen)
                {
                    if(close is not {IsEnabled:true} || !close.IsVisibleInTree())return false;
                    close.ForceClick();
                    return true;
                }
            }
            switch(grid)
            {
                case NCombatPileCardSelectScreen pile: pile.CompleteSelection();return true;
                case NSimpleCardSelectScreen simple: simple.CompleteSelection();return true;
                case NDeckUpgradeSelectScreen up:
                    up.ConfirmSelection(null!);return true;
                case NDeckCardSelectScreen del:
                    del.ConfirmSelection(del._previewConfirmButton);return true;
                case NDeckTransformSelectScreen trans:
                    trans.CompleteSelection(trans._previewConfirmButton);return true;
                case NDeckEnchantSelectScreen ench:
                    ench.ConfirmSelection(ench._singlePreviewConfirmButton);return true;
            }
            return false;
        }
        if(screen!=null || NPlayerHand.Instance is not {IsInCardSelection:true} hand ||
           hand._selectionCompletionSource?.Task.IsCompleted!=false)return false;
        if(a.Verb==Verb.ConfirmSelection || skip)
        {
            if(!hand._selectModeConfirmButton.IsEnabled)return false;
            hand.OnSelectModeConfirmButtonPressed(hand._selectModeConfirmButton);return true;
        }
        if(a.Verb!=Verb.SelectCard || card?.Owner!=Left || !(hand._currentSelectionFilter?.Invoke(card)??true))return false;
        var chosen=hand.ActiveHolders.FirstOrDefault(h=>h.CardNode?.Model==card);
        if(chosen==null)return false;
        switch(hand.CurrentMode)
        {
            case NPlayerHand.Mode.SimpleSelect:
                hand.SelectCardInSimpleMode(chosen);
                if(hand._selectionCompletionSource?.Task.IsCompleted==false)hand.CheckIfSelectionComplete();
                return true;
            case NPlayerHand.Mode.UpgradeSelect: hand.SelectCardInUpgradeMode(chosen);return true;
            default:return false;
        }
    }
}
