using System;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using static TowerPair.Inference.BoardFrame;
using static TowerPair.Inference.PolicyData;

namespace TowerPair.Inference;

// The two seats can share immutable tensors but never this state. An unaccepted
// suggestion cannot close a loop, consume a reward, or commit a selection.
internal sealed class History
{
    private sealed class State
    {
        internal List<(string Key,int Row)> Path=new();
        internal Dictionary<string,List<int>> Bans=new();
        internal HashSet<string> Rewards=new();
        internal HashSet<(string Key,int Row)> Openers=new();
        internal State Fork()=>new()
        {
            Path=new(Path),Bans=Bans.ToDictionary(x=>x.Key,x=>new List<int>(x.Value)),
            Rewards=new(Rewards),Openers=new(Openers)
        };
    }
    private State committed=new();
    private State? pending;
    private string? pendingKey;
    private int[] dialogue=Array.Empty<int>();
    private (int episode,int act,int floor,int row,int col,int room)? place;

    // Only equality between local states matters. The unpadded rows and padded
    // relation/mask tensors are equivalent here because a single frame is encoded.
    private static string Key(Dictionary<string,T> b)
    {
        using var h=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var (name,v) in b)
        {
            if(name=="history")continue;
            h.AppendData(MemoryMarshal.AsBytes(v.S.AsSpan()));
            h.AppendData(MemoryMarshal.AsBytes(v.L.AsSpan(0,v.Count)));
        }
        return Convert.ToHexString(h.GetHashAndReset());
    }

    internal void Observe(BoardFrame f,ModelInfo spec,Dictionary<string,T> data,int accepted)
    {
        var here=(f.Episode,f.Global(G.ACT_INDEX),f.Global(G.TOTAL_FLOOR),f.Global(G.CUR_ROW),f.Global(G.CUR_COL),f.Global(G.ROOM_TYPE));
        if(place!=here){committed=new();place=here;}
        else if(accepted>=0 && pending!=null)
        {
            committed=pending;
            if(dialogue.Contains(accepted))committed.Path.Clear();
            else if(pendingKey!=null)committed.Path.Add((pendingKey,accepted));
        }
        pendingKey=null;
        dialogue=Array.Empty<int>();
        var state=pending=committed.Fork();
        var slots=data["history"].L;
        const int start=HistoryWidth-BanSlots;
        var discards=spec.NoWaste?PotionDiscards(f):new List<int>();
        if(f.Global(G.IN_COMBAT)!=0 || !MenuKinds.Contains(f.Mode))
        {
            state.Path.Clear();
            for(int i=0;i<Math.Min(BanSlots,discards.Count);i++)slots[start+i]=discards[i]+1;
            return;
        }
        string key=pendingKey=Key(data);
        if(f.Mode==Kind.EVENT && f.Global(G.EVENT_ID)==Architect)
            dialogue=Choices(f,Verb.CHOOSE_OPTION).Where(a=>f.Act(a,ActionCol.SRC_TABLE)==Options &&
                f.At(Options,f.Act(a,ActionCol.SRC_ROW),OptionCol.KIND)==OptionKind.EVENT_OPTION &&
                f.At(Options,f.Act(a,ActionCol.SRC_ROW),OptionCol.KEY_ID)==Dialogue).ToArray();

        if(f.Mode==Kind.CARD_REWARD)
        {
            if(state.Path.Count!=0)state.Openers.Add(state.Path[^1]);
            if(state.Rewards.Add(key) && state.Rewards.Count>=2)
                foreach(var (k,action) in state.Openers)
                    if(state.Bans.TryGetValue(k,out var old))old.Remove(action);
        }
        int index=state.Path.FindIndex(x=>x.Key==key);
        if(index>=0)
        {
            int row=state.Path[index].Row;
            if(!state.Bans.TryGetValue(key,out var list))state.Bans[key]=list=new();
            if(list.Count<BanSlots && !list.Contains(row))list.Add(row);
            state.Path.RemoveRange(index,state.Path.Count-index);
        }
        var banned=state.Bans.GetValueOrDefault(key)??new List<int>();
        if(f.Mode==Kind.CARD_SELECT && f.Global(G.KIND_SUB)==CardSelectSub.DECK_REMOVAL && f.Global(G.SEL_MAX)<5)
        {
            int pick=RemovalChoice(f);
            if(pick>=0 && !banned.Contains(pick))
            {
                slots[start]=-pick-1;
                int n=1;
                foreach(int i in banned.Concat(discards))
                    if(i!=pick && n<BanSlots)slots[start+n++]=i+1;
                return;
            }
        }
        var blocked=CancelRows(f);
        foreach(int row in banned)
            if(blocked.Count<BanSlots && !blocked.Contains(row))blocked.Add(row);
        if(blocked.Count>=f.Count)return;
        if(spec.RelicFirst && f.Mode==Kind.REWARD && f.Count-blocked.Count>1)
        {
            var reward=RewardOrder(f,blocked);
            if(blocked.Count+reward.Count<f.Count)
                blocked.AddRange(reward.Take(BanSlots-blocked.Count));
        }
        foreach(int i in discards)
            if(blocked.Count<Math.Min(f.Count-1,BanSlots) && !blocked.Contains(i))blocked.Add(i);
        for(int i=0;i<Math.Min(blocked.Count,BanSlots);i++)slots[start+i]=blocked[i]+1;
    }

    private static List<int> Choices(BoardFrame f,int verb)
    {
        var list=new List<int>();
        for(int i=0;i<f.Count;i++)if(f.Act(i,ActionCol.VERB)==verb)list.Add(i);
        return list;
    }
    private static List<int> CancelRows(BoardFrame f)
    {
        int sub=f.Global(G.KIND_SUB);
        if(f.Mode!=Kind.CARD_SELECT || sub is not (CardSelectSub.DECK_UPGRADE or CardSelectSub.DECK_ENCHANT))return new();
        var cancel=Choices(f,Verb.CANCEL);
        if(sub==CardSelectSub.DECK_ENCHANT && f.Global(G.SEL_MAX)>1 && f.Global(G.SEL_COUNT)<f.Global(G.SEL_MAX))
        {
            bool positive=Careful.Contains(f.Global(G.SEL_ENCHANT_ID));
            for(int i=0;!positive && i<f.N[Cards];i++)
                positive=f.At(Cards,i,CardCol.ZONE)==Zone.PREVIEW && Careful.Contains(f.At(Cards,i,CardCol.ENCHANT_ID));
            if(positive)
            {
                var end=Choices(f,Verb.CONFIRM_SELECTION);
                if(cancel.Count+end.Count<f.Count)cancel.AddRange(end);
            }
        }
        return cancel.Count<f.Count?cancel:new();
    }
    private static int RemovalChoice(BoardFrame f)
    {
        var picks=Choices(f,Verb.SELECT_CARD);
        if(f.Global(G.SEL_COUNT)>=f.Global(G.SEL_MAX) || picks.Count==0)
            return Choices(f,Verb.CONFIRM_SELECTION).FirstOrDefault(-1);
        int character=0;
        for(int i=0;i<f.N[Seats];i++)
            if(f.At(Seats,i,SeatCol.SEAT)==f.Seat)character=f.At(Seats,i,SeatCol.CHARACTER_ID);
        if(!CardRanks.TryGetValue(character,out var rank))return -1;
        return picks.MinBy(row=>
        {
            int r=f.Act(row,ActionCol.SRC_ROW),id=f.At(Cards,r,CardCol.CARD_ID);
            int group=rank[id],score=group==3?Ratings[id]:0,up=group==0?0:f.At(Cards,r,CardCol.UPGRADE_LEVEL);
            return (group,score,up,id,row);
        });
    }
    private static HashSet<int> Owned(BoardFrame f)
    {
        var set=new HashSet<int>();
        for(int i=0;i<f.N[Relics];i++)
            if(f.At(Relics,i,RelicCol.SEAT)==f.Seat && f.At(Relics,i,RelicCol.ZONE)==ItemZone.OWNED)
                set.Add(f.At(Relics,i,RelicCol.RELIC_ID));
        return set;
    }
    private static List<int> RewardOrder(BoardFrame f,List<int> ignored)
    {
        var card=new List<int>();var gold=new List<int>();
        bool beforeCard=false,beforeGold=false,canTake=!Owned(f).Contains(Ectoplasm);
        for(int i=0;i<f.Count;i++)
        {
            if(ignored.Contains(i) || f.Act(i,ActionCol.VERB)!=Verb.CHOOSE_OPTION || f.Act(i,ActionCol.SRC_TABLE)!=Options)continue;
            int r=f.Act(i,ActionCol.SRC_ROW);
            if((uint)r>=(uint)f.N[Options])continue;
            var o=f.Row(Options,r);
            if(o[OptionCol.KIND]!=OptionKind.REWARD_ITEM || (o[OptionCol.FLAGS]&(OptionFlag.LOCKED|OptionFlag.WAS_CHOSEN))!=0)continue;
            int key=o[OptionCol.KEY_ID];
            if(CardKeys.Contains(key))card.Add(i);
            else if(canTake && key==GoldKey)gold.Add(i);
            else if(key==RelicKey && o[OptionCol.REF_TABLE]==Relics)
            {
                int rr=o[OptionCol.REF_ROW];
                if((uint)rr>=(uint)f.N[Relics] || f.At(Relics,rr,RelicCol.ZONE)!=ItemZone.OFFER)continue;
                int id=f.At(Relics,rr,RelicCol.RELIC_ID);
                beforeCard|=CardRelics.Contains(id);
                beforeGold|=canTake && GoldRelics.Contains(id);
            }
        }
        if(!beforeCard)card.Clear();
        if(beforeGold)card.AddRange(gold);
        return card;
    }
    private static List<int> PotionDiscards(BoardFrame f)
    {
        var rows=Choices(f,Verb.DISCARD_POTION);
        if(rows.Count==0 || rows.Count>=f.Count)return new();
        bool fight=f.Mode==Kind.COMBAT;
        var owned=Owned(f);
        if(owned.Overlaps(ExceptAll) || (f.Mode==Kind.REST && owned.Overlaps(ExceptRest)) ||
            owned.Overlaps(fight?ExceptCombat:ExceptCalm))return new();
        int slots=f.At(Seats,Math.Clamp(f.Seat,0,f.N[Seats]-1),SeatCol.POTION_SLOTS);
        int count=0;bool offer=false;
        for(int i=0;i<f.N[Potions];i++)
        {
            int zone=f.At(Potions,i,PotionCol.ZONE);
            if(zone==ItemZone.OWNED && f.At(Potions,i,PotionCol.SEAT)==f.Seat)count++;
            if(zone==ItemZone.OFFER)offer=true;
        }
        if(count>=slots)
        {
            if(fight || f.Mode==Kind.EVENT || owned.Overlaps(ExceptFull))return new();
            if(f.Mode is Kind.REWARD or Kind.SHOP)
            {
                if(offer)return new();
                for(int i=0;i<f.N[Options];i++)if(f.At(Options,i,OptionCol.REF_TABLE)==Potions)return new();
            }
        }
        var brews=new HashSet<int>();
        foreach(int i in Choices(f,Verb.USE_POTION))
        {
            int r=f.Act(i,ActionCol.SRC_ROW);
            if(r>=0 && f.Act(i,ActionCol.SRC_TABLE)==Potions && f.At(Potions,r,PotionCol.POTION_ID)==Entropic)brews.Add(r);
        }
        if(brews.Count>1)return new();
        if(brews.Count==1)
            rows.RemoveAll(i=>f.Act(i,ActionCol.SRC_TABLE)!=Potions || !brews.Contains(f.Act(i,ActionCol.SRC_ROW)));
        return rows;
    }
}
