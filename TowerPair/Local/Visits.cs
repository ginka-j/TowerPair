using System;
using System.Linq;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Rooms;
using SpireHost.Driver;

namespace TowerPair.Local;
internal sealed partial class PairSession
{
    private EventOption? committed;
    private Decision? EventChoices(int seat)
    {
        var sync=Manager.EventSynchronizer;
        if(sync==null)return null;
        var p=Run.Players[seat];
        var ev=sync.GetEventForPlayer(p);
        if(ev==null || ev.IsFinished || ev.CurrentOptions.Count==0)return null;
        var ctx=new EventContext();
        ctx.BeginPage(ev);
        var d=new Decision(DecisionKind.Event,null,seat,context:ctx);
        for(int i=0;i<ev.CurrentOptions.Count;i++)
        {
            var o=ev.CurrentOptions[i];
            bool lethal=o.WillKillPlayer?.Invoke(p)??false;
            var view=ctx.AddOption(o,i,lethal);
            if(o.IsLocked || o.IsProceed || lethal)continue;
            view.Legal=true;
            d.Add(Verb.ChooseOption,seat,GameRef.OfEventOption(o,i));
        }
        foreach(var player in Run.Players)
        {
            var vote=ev.IsShared?sync.GetPlayerVote(player):null;
            ctx.SeatVotes.Add(vote.HasValue?(int)vote.Value:-1);
        }
        return d.Actions.Count==0?null:d;
    }
    private bool VisitAdvice()
    {
        var data=entered switch{
            EventRoom=>EventChoices(LocalSeat),MerchantRoom=>ShopChoices(LocalSeat),RestSiteRoom=>CampChoices(LocalSeat),TreasureRoom=>ChestChoices(LocalSeat),_=>null
        };
        if(data!=null){Advise(data);return true;}
        return false;
    }
    private bool EventPick(ulong now)
    {
        var sync=Manager.EventSynchronizer;
        var options=EventChoices(PartnerSeat);
        if(options==null)return false;
        var ev=sync.GetEventForPlayer(Right);
        if(committed!=null && ev.CurrentOptions.Contains(committed))return true;
        int index;
        if(ev.IsShared)
        {
            if(sync.GetPlayerVote(Right)!=null || sync.GetPlayerVote(Left) is not uint chosen)
            {State("等你投票");return true;}
            index=(int)chosen;
            if(!options.Actions.Any(a=>a.Source.Index==index))
            {
                if(!Choose(options,out var other))return true;
                index=other.Source.Index;
            }
        }
        else
        {
            if(!Choose(options,out var a))return true;
            index=a.Source.Index;
        }
        committed=ev.CurrentOptions[index];
        State(committed.Title?.GetFormattedText()??"已选择事件");
        Entry.Log("Event "+ev.Id.Entry+" #"+index);
        var loc=Manager.RunLocationTargetedBuffer.CurrentLocation;
        if(ev.IsShared)Link.Receive(Run,Right.NetId,new VotedForSharedEventOptionMessage
            {optionIndex=(uint)index,pageIndex=sync._pageIndex,location=loc});
        else Link.Receive(Run,Right.NetId,new OptionIndexChosenMessage
            {type=OptionIndexType.Event,optionIndex=(uint)index,location=loc});
        next=now+480;return true;
    }
    private bool Visits(ulong now)
    {
        if(ResolveSphere(now) || Collect(now))return true;
        if(entered is EventRoom)return EventPick(now);
        if(entered is MerchantRoom or RestSiteRoom)return Trade(now);
        if(entered is TreasureRoom)return Chest(now);
        return false;
    }
}
