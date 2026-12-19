using System;
using System.Linq;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Combat;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using SpireHost.Driver;
using SpireHost.Driver.Combat;

namespace TowerPair.Local;
internal sealed partial class PairSession
{
    [HarmonyPatch(typeof(GenericHookGameAction),nameof(GenericHookGameAction.SetChoiceContext))]
    private static class Hooks
    {
        static void Postfix(GenericHookGameAction __instance)
        {
            var sender=__instance.OwnerId;
            if(!Entry.Here(out var link,out var run) || !link.Controls(run,sender))return;
            var msg=new RequestEnqueueHookActionMessage{
                hookActionId=__instance.HookId,gameActionType=__instance.ActionType,
                location=Manager.RunLocationTargetedBuffer.CurrentLocation};
            link.Later(()=>{ if(link.Owns(run))link.Receive(run,sender,msg); });
        }
    }
    private static void Continue(GameAction? action)
    {
        if(action?.Id is not uint id || !Entry.Here(out var link,out var run) || !link.Controls(run,action.OwnerId))return;
        var sender=action.OwnerId;
        var msg=new RequestResumeActionAfterPlayerChoiceMessage{
            actionId=id,location=Manager.RunLocationTargetedBuffer.CurrentLocation};
        link.Later(()=>{
            if(!link.Owns(run))return;
            link.Receive(run,sender,msg);
            Entry.Log($"Resume choice action {id}");
        });
    }
    [HarmonyPatch(typeof(GameActionPlayerChoiceContext),nameof(GameActionPlayerChoiceContext.SignalPlayerChoiceEnded))]
    private static class Played
    {
        static void Prefix(GameActionPlayerChoiceContext __instance)=>Continue(__instance.Action);
    }
    [HarmonyPatch(typeof(HookPlayerChoiceContext),nameof(HookPlayerChoiceContext.SignalPlayerChoiceEnded))]
    private static class Triggered
    {
        static void Prefix(HookPlayerChoiceContext __instance)=>Continue(__instance.GameAction);
    }
    private void Select(Pending q)
    {
        var p=q.Prompt!;
        if(p.Player!=Right)return;
        var raw=RemoteCandidates.Rebuild(p);
        if(raw==null){State("等待候选牌");return;}
        var rule=SelectionRules.Compute(p,raw.Count);
        var grid=q.Grid;
        if(grid==null || !grid.Options.SequenceEqual(raw))
        {
            if(grid!=null)Invalidate();
            grid=q.Grid=MakeGrid(p,raw,rule);
            Entry.Log($"Selecting {p.Kind} {raw.Count} pick {rule.EffMin}-{rule.EffMax}");
        }
        var selected=grid.Picked;
        var d=GridActions(grid,rule,PartnerSeat);
        if(d.Actions.Count!=0)
        {
            if(!Choose(d,out var choice))return;
            if(choice.Verb==Verb.SelectCard)
            {
                int i=choice.Source.Index;
                selected.Add(raw[i]);grid.PickedOrdinals.Add(i);grid.OptionPicked[i]++;
                State("选了"+raw[i].Title);
                if(selected.Count<rule.EffMax || rule.NeedConfirm)return;
            }
            if(choice.Verb==Verb.Cancel)selected.Clear();
        }
        if(!rule.Allows(selected.Count) && !rule.OnlyCancel && raw.Count>0)
        {State("等待选牌");return;}
        Reply(q,RemoteCandidates.Encode(p,raw,selected));
    }

    private CardSelectContext MakeGrid(SelectionPrompt p,List<CardModel> raw,SelectionRules rule)
    {
        var grid=new CardSelectContext{
            Kind=p.Kind,Player=p.Player,Options=raw,MinSelect=rule.ContextMin,MaxSelect=rule.ContextMax,
            Cancelable=rule.Cancelable,CanSkip=rule.ZeroAllowed,RequireManualConfirmation=rule.NeedConfirm,
            Prefs=p.HasPrefs?p.Prefs:null,SourceModel=p.SourceModel,Pile=p.PileType,Entry=p.Entry,
            ContextKind=p.ContextKind,RawMin=p.ExpectMin,RawMax=p.ExpectMax,InstanceCount=raw.Count,
            OptionPicked=new int[raw.Count],Enchantment=p.Enchantment,EnchantmentAmount=p.EnchantmentAmount,
            CardToTransformation=p.CardToTransformation,InCombat=Fight.IsInProgress,
            DuringEnemyTurn=Fight.IsInProgress && Fight.DebugOnlyGetState()?.CurrentSide!=CombatSide.Player,
            OutsidePlayPhase=Fight.IsInProgress && p.Player.PlayerCombatState?.Phase!=PlayerTurnPhase.Play
        };
        if(p.HasPrefs)
        {
            grid.PromptTable=p.Prefs.Prompt?.LocTable??"";
            grid.PromptKey=p.Prefs.Prompt?.LocEntryKey??"";
        }
        else
        {
            grid.PromptTable="gameplay_ui";
            grid.PromptKey=p.Kind==CardSelectKind.ChooseACard?"CHOOSE_CARD_HEADER":"CHOOSE_CARD_UPGRADE_HEADER";
        }
        return grid;
    }
    private static Decision GridActions(CardSelectContext grid,SelectionRules rule,int seat)
    {
        var selected=grid.Picked;
        int k=selected.Count;
        var d=new Decision(DecisionKind.CardSelect,null,seat,subKind:(int)grid.Kind,context:grid);
        if(k<rule.EffMax&&!rule.OnlyCancel)
            for(int i=0;i<grid.Options.Count;i++)if(grid.OptionPicked[i]==0)
                d.Add(Verb.SelectCard,seat,GameRef.OfCard(grid.Options[i],i));
        if(k==0 && rule.ZeroAllowed)d.Add(Verb.Skip,seat);
        if(k>0 && k>=rule.EffMin && rule.NeedConfirm)d.Add(Verb.ConfirmSelection,seat);
        if(rule.Cancelable)d.Add(Verb.Cancel,seat);
        return d;
    }

    private readonly List<SelectionPrompt> humanPrompts=new();
    internal void ObserveChoice(SelectionPrompt p)
    {
        humanPrompts.Add(p);ClearTip("看候选牌…");
    }
    private bool SelectionAdvice()
    {
        humanPrompts.RemoveAll(c=>c.Task==null || c.Task.IsCompleted);
        if(humanPrompts.Count==0)return false;
        var p=humanPrompts[^1];
        var raw=RemoteCandidates.Rebuild(p);
        if(raw==null){ClearTip("等待候选牌");return true;}
        var rule=SelectionRules.Compute(p,raw.Count);
        var grid=MakeGrid(p,raw,rule);
        IEnumerable<CardModel>? chosen=NOverlayStack.Instance?.Peek() switch{
            NCombatPileCardSelectScreen pile=>pile._selectedCards,
            NSimpleCardSelectScreen simple=>simple._selectedCards,
            NDeckUpgradeSelectScreen smith=>smith._selectedCards,
            NDeckCardSelectScreen deck=>deck._selectedCards,
            NDeckTransformSelectScreen change=>change._selectedCards,
            NDeckEnchantSelectScreen enchant=>enchant._selectedCards,
            _=>NPlayerHand.Instance?.IsInCardSelection==true?NPlayerHand.Instance._selectedCards:null
        };
        if(chosen!=null)foreach(var card in chosen)
        {
            int index=raw.IndexOf(card);
            if(index<0)continue;
            grid.Picked.Add(card);grid.PickedOrdinals.Add(index);grid.OptionPicked[index]=1;
        }
        var d=GridActions(grid,rule,LocalSeat);
        if(grid.Picked.Count>0 && NOverlayStack.Instance?.Peek() is
           NDeckUpgradeSelectScreen or NDeckCardSelectScreen or NDeckTransformSelectScreen or NDeckEnchantSelectScreen)
            d.Actions.RemoveAll(a=>a.Verb is Verb.Cancel or Verb.Skip);
        if(grid.Picked.Count>0 && grid.Picked.Count>=rule.EffMax && rule.Allows(grid.Picked.Count))
        {
            d.Actions.Clear();d.Add(Verb.ConfirmSelection,LocalSeat);
        }
        if(d.Actions.Count>0)Advise(d);else ClearTip("确认选择");
        return true;
    }
}
