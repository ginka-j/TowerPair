using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using SpireHost.Driver;
using Tool=MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame.CrystalSphereToolType;

namespace TowerPair.Local;
internal sealed partial class PairSession
{
    private BundleContext? bundle;
    private IReadOnlyList<RelicModel>? relics,ownerRelics;
    private CardReward? selectingCard;

    [HarmonyPatch(typeof(RelicSelectCmd),nameof(RelicSelectCmd.FromChooseARelicScreen))]
    private static class RelicChoices
    {
        static void Prefix(Player __0,IReadOnlyList<RelicModel> __1)
        {
            if(Entry.Current is not {} pair || !pair.Bound)return;
            if(__0==pair.Left)pair.ownerRelics=__1;
            else if(Entry.BotFor(__0) is {} bot)bot.relics=__1;
        }
        static void Postfix(Player __0,Task<RelicModel> __result)
        {
            if(__result.IsCompleted && Entry.BotFor(__0) is {} pair)pair.relics=null;
        }
    }
    [HarmonyPatch(typeof(CardReward),"OnSelect")]
    private static class CardChoices
    {
        static void Prefix(CardReward __instance)
        {
            if(Entry.BotFor(__instance.Player) is {} pair)
                pair.selectingCard=__instance;
        }
        static void Postfix(CardReward __instance)
        {
            if(Entry.BotFor(__instance.Player) is {} pair && pair.selectingCard==__instance)pair.selectingCard=null;
        }
    }
    private CrystalSphereMinigame? humanSphere,botSphere;
    private Task? dig;
    private bool lastCell;
    private void ResetExtras()
    {
        ownerRelics=null;bundle=null;humanSphere=botSphere=null;dig=null;lastCell=false;
    }
    [HarmonyPatch(typeof(CardSelectCmd),nameof(CardSelectCmd.FromChooseABundleScreen))]
    private static class Pack
    {
        static void Prefix(Player __0,IReadOnlyList<IReadOnlyList<CardModel>> __1,object[] __args)
        {
            bool canSkip=__args.Length>2 && __args[2] is true;
            if(Entry.BotFor(__0) is not {} pair)return;
            pair.bundle=__1.Count==0?null:new BundleContext{Player=__0,Bundles=__1,CanSkip=canSkip};
        }
        static void Postfix(Player __0,Task<IEnumerable<CardModel>> __result)
        {
            if(Entry.BotFor(__0) is {} pair && __result.IsCompleted)pair.bundle=null;
        }
    }
    [HarmonyPatch(typeof(CrystalSphereMinigame),nameof(CrystalSphereMinigame.PlayMinigame))]
    private static class Spheres
    {
        static void Prefix(CrystalSphereMinigame __instance)
        {
            if(Entry.Current is not {} pair || !pair.Bound)return;
            var owner=__instance._owner;
            if(Entry.BotFor(owner) is {} bot)bot.botSphere=__instance;
            else if(owner==pair.Left)pair.humanSphere=__instance;
        }
    }
    private static Decision BundleOptions(int seat,BundleContext pack)
    {
        var d=new Decision(DecisionKind.Bundle,null,seat,context:pack);
        for(int i=0;i<pack.Bundles.Count;i++)
            d.Add(Verb.ChooseOption,seat,GameRef.OfBundle(pack.Bundles[i],i));
        if(pack.CanSkip)d.Add(Verb.Skip,seat);
        return d;
    }
    private bool BundleReply(Pending q)
    {
        if(q.Pack==null || q.Prompt!=null)return false;
        var d=BundleOptions(PartnerSeat,q.Pack);
        if(!Choose(d,out var a))return true;
        q.Pack=null;Reply(q,PlayerChoiceResult.FromIndex(a.Verb==Verb.Skip?-1:a.Source.Index));
        State(a.Verb==Verb.Skip?"跳过卡包":$"拿了第 {a.Source.Index+1} 组");return true;
    }
    private static Decision SphereOptions(int seat,CrystalSphereMinigame sphere)
    {
        var ctx=new CrystalContext{Minigame=sphere};
        ctx.FillPublicView();
        var d=new Decision(DecisionKind.Crystal,null,seat,context:ctx);
        var board=sphere.cells;
        int width=board.GetLength(0),height=board.GetLength(1);
        for(int y=0;y<height;y++)for(int x=0;x<width;x++)
        {
            var cell=board[x,y];if(!cell.IsHidden)continue;
            var source=GameRef.OfCrystalCell(cell,y*width+x);
            d.Add(Verb.CrystalClick,seat,source,aux:(int)Tool.Small);
            d.Add(Verb.CrystalClick,seat,source,aux:(int)Tool.Big);
        }
        return d;
    }
    private bool ExtraAdvice()
    {
        if(ownerRelics is {Count:>0} && NOverlayStack.Instance?.Peek() is MegaCrit.Sts2.Core.Nodes.Screens.NChooseARelicSelection)
        {
            ClearTip("固定选择 · "+ownerRelics[0].Title.GetFormattedText());
            return true;
        }
        if(NOverlayStack.Instance?.Peek() is NChooseABundleSelectionScreen screen && screen._bundles?.Count>0)
        {
            Advise(BundleOptions(LocalSeat,new BundleContext{Player=Left,Bundles=screen._bundles,
                CanSkip=!GameApi.Classic && GameApi.Skippable(screen)}));
            return true;
        }
        if(humanSphere is {DivinationCount:>0,IsFinished:false} m && m.cells!=null)
        {Advise(SphereOptions(LocalSeat,m));return true;}
        return false;
    }
    private bool ResolveSphere(ulong now)
    {
        if(botSphere is not {} m)return false;
        if(dig!=null)
        {
            if(!dig.IsCompleted)return true;
            if(dig.IsFaulted)Entry.Log("Crystal failed "+dig.Exception?.GetBaseException());
            dig=null;
            if(lastCell || m.DivinationCount==0)
            {
                botSphere=null;lastCell=false;
                var end=new CrystalSphereRewardsMessage{Location=Manager.RunLocationTargetedBuffer.CurrentLocation};
                foreach(var i in m._revealed)end.rewards.Add(i.ToSerializable());
                Link.Receive(Run,Right.NetId,end);State("占卜完成");return true;
            }
        }
        if(m.cells==null || m.DivinationCount<=0)return true;
        var d=SphereOptions(PartnerSeat,m);
        if(!Choose(d,out var a) || a.Source.Object is not CrystalSphereCell {IsHidden:true} cell)return true;
        if(m.CrystalSphereTool!=(Tool)a.Aux)m.SetTool((Tool)a.Aux);
        lastCell=m.DivinationCount==1;
        dig=m.CellClicked(cell);next=now+180;
        return true;
    }
    private static string? ExtraLabel(LegalAction a)
    {
        if(a.Source.Object is CrystalSphereCell cell)return $"{((Tool)a.Aux==Tool.Big?"大":"小")} · {cell.Y+1}行 {cell.X+1}列";
        if(a.Source.Object is IReadOnlyList<CardModel> cards && cards.Count!=0)
            return $"第 {a.Source.Index+1} 组 · "+cards[0].Title;
        return null;
    }
}
