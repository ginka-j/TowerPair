using System;
using System.Linq;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Rewards;
using SpireHost.Driver;
using SpireHost.Driver.Combat;

namespace TowerPair.Observations;

// Compact, deterministic strategy for a completely offline installation without the larger model pack.
// Only looks at the current legal menu, visible stats, hand and monster intents.
internal sealed class TablePlay
{
    private readonly int[] played=new int[4];
    private readonly int[] turn={-1,-1,-1,-1};
    private readonly bool[] combat=new bool[4];
    private static int V(CardModel c,string key)=>c.DynamicVars.TryGetValue(key,out var v)?v.IntValue:0;
    private static double Health(Player p)=>p.Creature.CurrentHp/(double)Math.Max(1,p.Creature.MaxHp);
    private static bool Starter(CardModel c)=>c.Id.Entry.StartsWith("STRIKE_")||c.Id.Entry.StartsWith("DEFEND_");
    private static int Worth(CardModel c)
    {
        if(c.Type is CardType.Curse or CardType.Status)return -60;
        if(Starter(c))return c.IsUpgraded?7:1;
        int rank=c.Rarity switch {CardRarity.Rare=>20,CardRarity.Uncommon=>12,CardRarity.Basic=>7,_=>6};
        if(c.Type==CardType.Power)rank+=4;
        if(c.IsUpgraded)rank+=5;
        if(c.EnergyCost.Canonical==0)rank+=3;
        return rank+Math.Clamp(V(c,"Cards"),0,4)*4+Math.Clamp(V(c,"Vulnerable"),0,3)*3;
    }
    private static int Threat(Creature c,Player p)
    {
        if(!c.IsAlive || c.Monster?.NextMove is not {} move)return 0;
        int total=0;
        foreach(var intent in move.Intents.OfType<AttackIntent>())
        {
            try{total+=intent.GetTotalDamage(new[]{p.Creature},c);}
            catch(InvalidOperationException){total+=6;}
        }
        return total;
    }
    private static double FightScore(LegalAction a,Player me,Player other,Dictionary<Creature,int> attacks,int gap,int count)
    {
        if(a.Verb==Verb.EndTurn)return 1;
        if(count>20)return -1000;
        var target=a.Target.Object as Creature;
        int hp=target==null?99999:target.CurrentHp+target.Block;
        int threat=target!=null && attacks.TryGetValue(target,out int hit)?hit:0;
        if(a.Verb==Verb.UsePotion)
        {
            if(me.GetPotionAtSlotIndex(a.Source.Index) is not {} pot)return -100;
            string id=pot.Id.Entry;
            if(target!=null && attacks.ContainsKey(target))
            {
                if(id=="FIRE_POTION" && hp<=20 && (threat>0 || Health(me)<.32))return 160;
                if(id.Contains("WEAK") && threat>14 && gap>9)return 92;
                return -5;
            }
            if(id.Contains("BLOCK") && gap>=10)return 118;
            if(id.Contains("ENERGY") && gap>=me.Creature.CurrentHp && me.PlayerCombatState!.Energy==0)return 105;
            return -10;
        }
        if(a.Verb!=Verb.PlayCard || a.Source.Object is not CardModel card)return -100;
        string idc=card.Id.Entry;
        int cost=Math.Max(0,card.EnergyCost.GetAmountToSpend());
        int damage=Math.Max(0,V(card,"Damage")), block=Math.Max(0,V(card,"Block"));
        bool attack=card.Type==CardType.Attack;
        bool setup=V(card,"Vulnerable")>0 || idc is "BASH" or "BEAM_CELL" or "SHOCKWAVE" or "THUNDERCLAP" or "FLANKING" or "TAG_TEAM";
        if(damage>0 && damage>=hp)return 230+Math.Min(40,threat)-cost;
        if(idc is "OFFERING" or "BLOODLETTING" or "HEMOKINESIS" && me.Creature.CurrentHp<=8)return -50;
        if(idc is "NORMALITY" or "REGRET" || card.Type==CardType.Curse)return -40;
        if(setup && (target==null || !target.Powers.Any(p=>p.Id.Entry.Contains("VULNERABLE"))))
            return 107+(cost==0?22:0)+Math.Min(15,damage);
        if(idc is "ADRENALINE" or "BATTLE_TRANCE" or "TURBO" or "ENERGY_GENERATION")return 115-count*4;
        if(block>0 && gap>0)
        {
            int need=target==other.Creature?Math.Max(0,attacks.Values.Sum()-other.Creature.Block):gap;
            return (need>=me.Creature.CurrentHp?156:need>3?84:43)+Math.Min(block,need)*1.8/(cost+.6);
        }
        if(attack)
        {
            double focus=target==null?0:24.0/(1+hp/12.0);
            double aoe=card.TargetType.ToString().Contains("All")?Math.Max(0,attacks.Count-1)*8:0;
            return 47+focus+aoe+(cost==0?15:0)+Math.Min(36,damage)/(cost+.45)+Math.Min(threat,16)*.65;
        }
        if(card.Type==CardType.Power)return me.PlayerCombatState?.TurnNumber<=2?77:45;
        if(V(card,"Cards")>0 || idc is "SHRUG_IT_OFF" or "BACKFLIP" or "ACROBATICS")
            return (cost==0?92:63)-count*1.25;
        if(block>0)return 3;
        if(card.Type==CardType.Status)return -20;
        return (cost==0?57:24)+Math.Min(Worth(card),30)*.5;
    }

    internal int Choose(Decision d)
    {
        if(d.Actions.Count==0)return -1;
        var run=d.Episode.Run;
        int seat=d.ActingSeat;
        var me=run.Players[seat];var friend=run.Players.Where(p=>p!=me).OrderBy(p=>Health(p)).First();
        double hp=Health(me),weak=Math.Min(hp,Health(friend));
        var attacks=new Dictionary<Creature,int>();
        combat[seat]=d.Kind==DecisionKind.Combat;
        if(combat[seat] && CombatManager.Instance.DebugOnlyGetState() is {} state)
        {
            int round=me.PlayerCombatState?.TurnNumber??0;
            if(round!=turn[seat]){turn[seat]=round;played[seat]=0;}
            foreach(var e in state.Enemies.Where(c=>c.IsAlive))attacks[e]=Threat(e,me);
        }
        int gap=Math.Max(0,attacks.Values.Sum()-me.Creature.Block);
        double Rank(LegalAction a)
        {
            object? src=a.Source.Object;
            switch(d.Kind)
            {
                case DecisionKind.Combat:return FightScore(a,me,friend,attacks,gap,played[seat]);
                case DecisionKind.Map:
                    return a.Source.MapPoint.PointType switch{
                        MapPointType.Treasure=>110,MapPointType.RestSite=>weak<.67?115:75,
                        MapPointType.Shop=>me.Gold+friend.Gold>315?100:18,
                        MapPointType.Elite=>weak>.82 && me.Deck.Cards.Count>=14?84:5,
                        MapPointType.Unknown=>weak<.46?73:46,MapPointType.Monster=>60,_=>65};
                case DecisionKind.Rest:
                    if(src is HealRestSiteOption)return hp<.55?130:hp<.75?65:5;
                    if(src is MendRestSiteOption)return Health(friend)<.4?115:5;
                    if(src is SmithRestSiteOption)return 87;
                    return a.Verb==Verb.Proceed?0:45;
                case DecisionKind.Reward:
                    return src switch{GoldReward=>100,RelicReward=>90,CardReward=>75,PotionReward=>54,_=>a.Verb==Verb.Proceed?0:61};
                case DecisionKind.CardReward:
                    if(src is not CardModel offer)return me.Deck.Cards.Count>21?14:4;
                    int dup=me.Deck.Cards.Count(c=>c.Id==offer.Id);
                    return Worth(offer)-dup*3+(offer.Type==CardType.Attack && me.Deck.Cards.Count<14?8:0);
                case DecisionKind.CardSelect when d.Context is CardSelectContext ctx:
                    if(a.Verb==Verb.ConfirmSelection)return 40;
                    if(src is not CardModel pick)return a.Verb==Verb.Skip?-12:-100;
                    if(ctx.Kind is CardSelectKind.HandDiscard or CardSelectKind.DeckRemoval or CardSelectKind.DeckTransform)
                        return 16-Worth(pick)+(pick.Id.Entry.StartsWith("STRIKE_")?3:0);
                    return Worth(pick)+(pick.Type==CardType.Attack && ctx.Kind==CardSelectKind.DeckUpgrade?4:0);
                case DecisionKind.Shop:
                    if(src is MerchantCardRemovalEntry && me.Gold>=90 && me.Deck.Cards.Any(Starter))return 70;
                    if(src is MerchantRelicEntry && me.Gold>=145)return 57;
                    if(src is MerchantCardEntry shop && shop.CreationResult?.Card is {} card)return Worth(card)+(me.Gold>165?5:0);
                    return a.Verb==Verb.Proceed?16:0;
                case DecisionKind.Bundle:
                    return src is IReadOnlyList<CardModel> pack?pack.Sum(Worth):0;
                case DecisionKind.Crystal:
                    return a.Verb==Verb.CrystalClick?10:0;
                case DecisionKind.Event:
                    if(src is EventOption option && option.IsLocked)return -100;
                    return 8-a.Source.Index*.1;
                default:return a.Verb is Verb.Skip or Verb.Cancel or Verb.Proceed?-5:5;
            }
        }
        double high=double.NegativeInfinity;int pick=0;
        for(int i=0;i<d.Actions.Count;i++)
        {
            double v=Rank(d.Actions[i]);
            if(v>high){high=v;pick=i;}
        }
        return pick;
    }
    internal void Accepted(int row,int seat){if(combat[seat])played[seat]++;}
}
