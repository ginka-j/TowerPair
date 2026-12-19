using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Rewards;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using SpireHost.Driver;
using SpireHost.Driver.Combat;

namespace TowerPair.Local;
internal sealed partial class PairSession
{
    private sealed record Pending(uint Id,Task<PlayerChoiceResult> Completion)
    {
        public bool Posted;
        public SelectionPrompt? Prompt;
        public CardSelectContext? Grid;
        public BundleContext? Pack;
        public CardReward? Card;
        public IReadOnlyList<MegaCrit.Sts2.Core.Models.RelicModel>? Relics;
        public IReadOnlyList<CardRewardAlternative>? Alternatives;
    }
    private readonly List<Pending> questions = new();
    private Reward? taking;
    private Task<bool>? pickup;
    private readonly HashSet<Reward> passed=new();

    [HarmonyPatch(typeof(PlayerChoiceSynchronizer),nameof(PlayerChoiceSynchronizer.WaitForRemoteChoice))]
    private static class Questions
    {
        static void Postfix(Player __0,uint __1,Task<PlayerChoiceResult> __result)
        {
            var me=Entry.BotFor(__0);
            if(me==null || !me.HasBot || me.Right!=__0 || !me.Link.Owns(me.Run) || __result.IsCompleted)return;
            me.Invalidate();
            var prompt=SelectionCapture.Current;
            if(prompt?.Player==__0 && !prompt.Asked) prompt.Asked=true;
            else prompt=null;
            var entry=new Pending(__1,__result){Prompt=prompt};
            if(prompt==null)
            {
                entry.Pack=me.bundle;
                entry.Card=me.selectingCard??me.taking as CardReward;
                entry.Relics=me.relics;
                me.bundle=null;me.relics=null;
            }
            me.questions.Add(entry);
            Entry.Log($"Asked {__1} reward={me.taking?.GetType().Name}");
        }
    }
    private void Reply(Pending q,PlayerChoiceResult choice)
    {
        if(q.Posted || q.Completion.IsCompleted)return;
        q.Posted=true;
        Link.Receive(Run,Right.NetId,new PlayerChoiceMessage{choiceId=q.Id,result=choice.ToNetData()});
        Entry.Log($"Answered {q.Id}");
    }
    private bool Prompt(ulong now)
    {
        questions.RemoveAll(q=>q.Completion.IsCompleted);
        if(questions.Count==0)return false;
        var question=questions[^1];
        if(question.Posted||BundleReply(question))return true;
        if(mend && question.Prompt==null)
        { Reply(question,PlayerChoiceResult.FromPlayerId(Run.Players[mendSeat].NetId));mend=false;return true; }
        if(question.Prompt!=null){Select(question);return true;}
        if(question.Relics is {Count:>0} relics)
        {
            // The pinned build has no policy head for this rare forced pick. The owner uses a separate, opt-in UI action.
            State("固定选择 · "+relics[0].Title.GetFormattedText());
            Entry.Log("Rule: forced relic pick, first available");
            Reply(question,PlayerChoiceResult.FromIndex(0));return true;
        }
        if(question.Card is CardReward reward)
        {
            var options=reward._cards;
            var alternatives=question.Alternatives??=CardRewardAlternative.Generate(reward);
            var ctx=new CardRewardContext{Reward=reward,Options=options,Alternatives=alternatives};
            var d=new Decision(DecisionKind.CardReward,null,PartnerSeat,context:ctx);
            for(int i=0;i<options.Count;i++)d.Add(Verb.PickOfferCard,PartnerSeat,GameRef.OfCard(options[i].Card,i));
            for(int i=0;i<alternatives.Count;i++)d.Add(Verb.ChooseOption,PartnerSeat,GameRef.OfCardRewardAlt(alternatives[i],i));
            if(!Choose(d,out var a))return true;
            int index=a.Source.Index;
            if(a.Verb==Verb.PickOfferCard)
            {
                State("拿了"+options[index].Card.Title);
                Entry.Log($"Card {options[index].Card.Id.Entry}");
            }
            else
            {
                State("选牌结束");
                Entry.Log($"Card alternative {alternatives[index].GetType().Name}");
                index+=options.Count;
            }
            Reply(question,PlayerChoiceResult.FromIndex(index));
            next=now+170;
            return true;
        }
        State("队友选牌中");return true;
    }
    private bool Collect(ulong now)
    {
        if(pickup!=null)
        {
            if(!pickup.IsCompleted)return true;
            if(pickup.IsFaulted)Entry.Log("Pickup failed "+pickup.Exception?.GetBaseException());
            if(pickup.Status!=TaskStatus.RanToCompletion || !pickup.Result)passed.Add(taking!);
            pickup=null;taking=null;
        }
        var sync=Manager.RewardsSetSynchronizer;
        if(sync==null)return false;
        var stack=sync.GetRewardStateForPlayer(Right).rewardsStack;
        if(stack.Count==0){passed.Clear();return false;}
        if(awaitingReward)episode.TrackRooms(true);
        awaitingReward=false;
        var top=stack[^1];
        var set=top.set;
        if(sync.IsRewardsSetCompleted(set))return false;
        var ctx=new RewardContext{Set=set,Terminal=set.Room is CombatRoom};
        var d=new Decision(DecisionKind.Reward,null,PartnerSeat,context:ctx);
        for(int i=0;i<set.Rewards.Count;i++)
        {
            var r=set.Rewards[i];
            if(r.SuccessfullySelected || passed.Contains(r) || r is LinkedRewardSet || r.ParentRewardSet!=null)continue;
            if(r is PotionReward && !Right.HasOpenPotionSlots)continue;
            if(r.GetType().Name=="CardUpgradeReward" && !Right.Deck.Cards.Any(c=>c.IsUpgradable))continue;
            d.Add(Verb.ChooseOption,PartnerSeat,GameRef.OfReward(r,i),flags:r is GoldReward?ActionFlags.AutoGold:ActionFlags.None);
        }
        if(!set.DisallowSkipping)d.Add(Verb.Proceed,PartnerSeat);
        if(!Choose(d,out var a))return true;
        next=now+160;
        if(a.Verb==Verb.Proceed)
        {
            Link.Receive(Run,Right.NetId,new RewardSetSkippedMessage{location=Manager.RunLocationTargetedBuffer.CurrentLocation,setId=set.Id});
            State("收好奖励");return true;
        }
        taking=set.Rewards[a.Source.Index];
        Entry.Log("Reward "+taking.GetType().Name);
        pickup=sync.SelectRewardForPlayer(top,taking);
        return true;
    }
}
