using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Entities.Rewards;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using SpireHost.Driver;
using SpireHost.Driver.Combat;
namespace TowerPair.Local;

internal sealed partial class PairSession
{
    // Advice only describes a row. The explicit auto switch controls any local action.
    // The game's Skip returns to the loot list without completing the reward.
    // Only filter this exact object from autopilot. Manual players can still reopen it.
    private readonly HashSet<Reward> ownerSkipped = new(ReferenceEqualityComparer.Instance);
    private int coachTicket;
    private Task<int>? tip;
    private bool displayed;
    private string suggestion="等待发牌";
    private string nextPlay="";
    private bool quiet,paused;
    private ulong retryAdvice;

    private void ClearTip(string value)
    {
        displayed=false;liveMenu=null;
        suggestion=value;
    }
    private string NameAction(LegalAction a,Player seat)
    {
        var flask=a.Verb is Verb.UsePotion or Verb.DiscardPotion ? seat.GetPotionAtSlotIndex(a.Source.Index) : null;
        var targeting=a.Verb==Verb.PlayCard && a.Source.Object is CardModel play ? play.TargetType :
            a.Verb==Verb.UsePotion ? flask?.TargetType : null;
        string target=targeting switch {
            TargetType.AllEnemies=>" → 全体敌人", TargetType.RandomEnemy=>" → 随机敌人",
            TargetType.AllAllies=>" → 全体队友", _=>""
        };
        if(target.Length==0 && a.Target.Object is Creature c && c!=seat.Creature)
        {
            int ally=Enumerable.Range(0,count).FirstOrDefault(i=>Run.Players[i].Creature==c,-1);
            string mark=ally==LocalSeat?"你":ally<0?c.Name:count==2?"队友":
                $"{ally+1}P {PairMenu.Short(Run.Players[ally].Character.Id.Entry)}";
            var live=Fight.DebugOnlyGetState()?.Enemies.Where(e=>e.IsAlive).ToList();
            if(live is {Count:>1} && live.Contains(c))
            {
                // Combat list order can differ from the on-screen formation.
                mark=$"{ScreenSide(c,live)}{c.CurrentHp}血 · {mark}";
            }
            target=" → "+mark;
        }
        string potion=flask?.Title.GetFormattedText()??"药水";
        return a.Verb switch{
            Verb.PlayCard when a.Source.Object is CardModel card => card.Title+target,
            Verb.EndTurn => "结束回合",
            Verb.UsePotion => "用"+potion+target,
            Verb.DiscardPotion => "丢掉"+potion,
            Verb.PickOfferCard when a.Source.Object is CardModel card => "拿"+card.Title,
            Verb.SelectCard when a.Source.Object is CardModel card => "选"+card.Title,
            Verb.ChooseOption when a.Source.Object is EventOption ev => ev.Title?.GetFormattedText()??$"第 {a.Source.Index+1} 项",
            Verb.ChooseOption when a.Source.Object is CardRewardAlternative alt => alt.Title?.GetFormattedText()??"跳过",
            Verb.ChooseOption when a.Source.Object is CardReward => "看卡牌奖励",
            Verb.ChooseOption when a.Source.Object is GoldReward => "拿金币",
            Verb.ChooseOption when a.Source.Object is RelicReward => "拿遗物",
            Verb.ChooseOption when a.Source.Object is PotionReward => "拿药水",
            Verb.ConfirmSelection => "确认选择",Verb.Cancel => "取消",Verb.Skip=>"跳过",
            Verb.Proceed => "继续前进", _=>OtherOption(a)
        };
    }
    private string OtherOption(LegalAction a)=>ExtraLabel(a)??WaypointName(a);
    private void Advise(Decision d)
    {
        d.Episode=episode;
        if(d.ActingSeat!=LocalSeat||d.Actions.Count==0||d.Actions.Any(a=>a.Seat!=LocalSeat)){ClearTip("等局面稳定");return;}
        d.Seal(false);
        if(d.Actions.Count==0){ClearTip("等局面稳定");return;}
        int state=Stamp(d);
        if(tip!=null)
        {
            if(!tip.IsCompleted)
            {
                if(coachTicket!=state)ClearTip("计算中…");
                return;
            }
            var answer=tip;tip=null;
            if(answer.IsFaulted||answer.IsCanceled)
            {
                actor.UseRules(answer.Exception?.GetBaseException()??new TimeoutException());
                ClearTip("模型未连接");return;
            }
            if(coachTicket==state && (uint)answer.Result<(uint)d.Actions.Count)
            {
                var a=d.Actions[answer.Result];
                suggestion=a.Verb==Verb.Travel ? RoadLabel(d,a.Source.MapPoint,answer.Result) : NameAction(a,Left);
                if(d.Context is CardSelectContext pick && a.Verb==Verb.SelectCard && a.Source.Object is CardModel selected)
                    suggestion=(pick.Kind switch{
                        CardSelectKind.HandDiscard=>"弃掉",CardSelectKind.DeckRemoval=>"删掉",
                        CardSelectKind.DeckTransform=>"变化",CardSelectKind.DeckUpgrade or CardSelectKind.HandUpgrade=>"升级",
                        _=>"选"
                    })+selected.Title;
                Cues(a);displayed=true;RegisterTip(d,answer.Result);
                Entry.Log($"Advice {d.Kind} S{LocalSeat+1} {a.Verb} {suggestion}");
                return;
            }
        }
        if(displayed && state==coachTicket){liveMenu=d;return;}
        coachTicket=state;
        ClearTip("计算中…");
        tip=actor.Ask(d);
    }
    private void CoachTick(ulong now)
    {
        if((!pilot && (quiet || collapsed)) || now<retryAdvice)return;
        if(pilot && Fight.IsInProgress && now<jointAfter){ClearTip("等结算");return;}
        try
        {
            if(actor.Waiting){ClearTip("加载双人模型");return;}
            if(!actor.HasPolicy){ClearTip("模型未连接");return;}
            if(SelectionAdvice()||ExtraAdvice())return;
            if(!Fight.IsInProgress && RouteHint())return;
            if(Fight.IsInProgress)
            {
                if(!Left.Creature.IsAlive){ClearTip("观战中");return;}
                if(Fight.IsPlayerReadyToEndTurn(Left)){ClearTip("已结束回合");return;}
                if(CombatReadiness.Engine(Fight,Manager,out _)!=NotReady.Ready ||
                    CombatReadiness.Seat(Fight,Manager,Left,true)!=NotReady.Ready)
                {ClearTip("等结算");return;}
                var ctx=new CombatContext();
                var d=new Decision(DecisionKind.Combat,null,LocalSeat,context:ctx);
                if(BoardMoves.Enumerate(Fight,Manager,Run.Players,Left,ctx,d,out _,episode)!=NotReady.Ready)
                {ClearTip("等结算");return;}
                d.Actions.RemoveAll(a=>a.Seat!=LocalSeat || a.Verb==Verb.UndoEndTurn);
                Advise(d);
                return;
            }
            var sync=Manager.RewardsSetSynchronizer;
            var stack=sync?.GetRewardStateForPlayer(Left).rewardsStack;
            if(sync!=null && stack is {Count:>0} && !sync.IsRewardsSetCompleted(stack[^1].set))
            {
                var set=stack[^1].set;
                if(NOverlayStack.Instance?.Peek() is NCardRewardSelectionScreen visible)
                {
                    var card=set.Rewards.OfType<CardReward>().FirstOrDefault(x=>!x.SuccessfullySelected &&
                        x._cards!=null && visible._options!=null && x._cards.Select(c=>c.Card).SequenceEqual(visible._options.Select(c=>c.Card)));
                    if(card?._cards is {Count:>0} offered)
                    {
                        var alt=visible._extraOptions??Array.Empty<CardRewardAlternative>();
                        var data=new CardRewardContext{Reward=card,Options=offered,Alternatives=alt};
                        var d=new Decision(DecisionKind.CardReward,null,LocalSeat,context:data);
                        for(int i=0;i<offered.Count;i++)d.Add(Verb.PickOfferCard,LocalSeat,GameRef.OfCard(offered[i].Card,i));
                        for(int i=0;i<alt.Count;i++)d.Add(Verb.ChooseOption,LocalSeat,GameRef.OfCardRewardAlt(alt[i],i));
                        Advise(d);return;
                    }
                }
                var menu=new Decision(DecisionKind.Reward,null,LocalSeat,context:new RewardContext{Set=set,Terminal=set.Room is CombatRoom});
                for(int i=0;i<set.Rewards.Count;i++)
                {
                    var r=set.Rewards[i];
                    if(pilot && ownerSkipped.Contains(r) && !set.DisallowSkipping)continue;
                    if(r.SuccessfullySelected || r.ParentRewardSet!=null || r is LinkedRewardSet || (r is PotionReward && !Left.HasOpenPotionSlots))continue;
                    menu.Add(Verb.ChooseOption,LocalSeat,GameRef.OfReward(r,i),flags:r is GoldReward?ActionFlags.AutoGold:ActionFlags.None);
                }
                if(!set.DisallowSkipping)menu.Add(Verb.Proceed,LocalSeat);
                Advise(menu);return;
            }
            if(VisitAdvice())return;
            ClearTip("路线由你选");
        }
        catch(Exception ex)
        {
            ClearTip("这一步暂无建议");retryAdvice=now+2200;
            Entry.Log("Advice unavailable "+ex);
        }
    }
}
